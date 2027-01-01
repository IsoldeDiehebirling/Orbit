'use strict';
// Actual OrbitClient, settings dialog, rule merge and process editor, with synthetic state.
// No scripts from the shell or native bridge are loaded. All network requests are blocked.
const {launch,assert,fs,path}=require('./prism-host.cjs');
const web=process.env.ORBIT_WEB||path.resolve(__dirname,'..','web');
const output=path.resolve(__dirname,'..','build','qa-ruleedit60');
const read=file=>fs.readFileSync(path.join(web,file),'utf8');
const sample=['# local rules','\tExample.org  DIRECT   # site',' =api.example.org PROXY',
  ' PROCESS-NAME , Music App.exe , PROXY \t# app','DST-PORT,8080-8090/443,REJECT',
  'IP-CIDR,203.0.113.0/24,PROXY,no-resolve','GEOIP,CN,DIRECT',''].join('\n');
const scripts=['prism-icons.js','rule-merge.js','rule-link.js','process-rules.js','prism-ruleedit.js','client.js'];
async function setup(browser){
  const template=read('index.html').replace(/<meta [^>]*Content-Security-Policy[^>]*>/gi,'')
    .replace(/<script[^>]*>[\s\S]*?<\/script>/g,'')
    .replace(/<link[^>]*href="([\w.-]+\.css)[^"]*"[^>]*>/g,(link,file)=>'<style'+(link.match(/\smedia\s*=\s*(?:"[^"]*"|'[^']*')/i)?.[0]||'')+'>'+read(file)+'</style>')
    .replace(/<link[^>]*>/g,'');
  const p=await browser.newPage({offline:true,viewport:{width:1120,height:700},locale:'zh-CN',reducedMotion:'reduce'});
  p.setDefaultTimeout(4000);
  const faults=[];p.on('pageerror',e=>faults.push(e.stack));p.errors=faults;
  await p.route('**/*',route=>route.abort());
  await p.setContent(template);
  assert(template.includes('#prismRuleEditOpen'),'missing prism-ruleedit.css');
  assert(read('index.html').includes('src="prism-ruleedit.js'),'missing prism-ruleedit.js');
  for(const file of scripts)await p.addScriptTag({content:read(file)});
  await p.evaluate(initial=>{
    document.body.classList.add('prism-ready');
    document.body.dataset.prismTheme='light';document.body.style.colorScheme='light';
    window.OrbitRegions={};window.OrbitMotion={change(){},accent(){}};
    window.OrbitPolicies=class {constructor(){this.dialog={open:false}}};
    window.OrbitConnections=class {setVisible(){}update(){}};
    const posted=[],events=[];
    const c=new OrbitClient({post:m=>posted.push(m),notify(){},record(){},navigate(){},
      getOrigin:()=>'',onProfile(){},onSession(){}});
    const state={running:false,engine:'native',epoch:1,sequence:1,profiles:[],mode:'rule',selected:'',
      profileId:'',lease:'off',testing:false,parallel:false,busy:false,operation:'',
      network:{port:0,ipv6:true,closeOld:false,dns:'system',rules:initial}};
    c.receive({type:'clientState',state});c.settings();
    for(const name of ['input','change'])c.dialog.addEventListener(name,e=>{
      if(e.target.id==='clientRules')events.push(name);
    });
    window.fixture={posted,c,state,events};
  },sample);
  return p;
}
async function run(p){
  const by=id=>p.locator('#'+id),click=id=>by(id).click(),field=by('preValue'),modal=by('prismRuleEdit');
  const list=p.locator('#preList [role=option]'),text=()=>by('clientRules').inputValue();
  const open=async()=>{await click('prismRuleEditOpen');await modal.waitFor()};
  const shot=async name=>{
    fs.mkdirSync(output,{recursive:true});
    await p.screenshot({path:path.join(output,name+'.png'),animations:'disabled'});
  };
  const theme=async dark=>p.evaluate(t=>{
    document.body.dataset.prismTheme=t;
    document.body.style.colorScheme=t;
  },dark?'dark':'light');
  const windowSize=async (width,height)=>p.setViewportSize({width,height});
  const checkLayout=async()=>{
    const issues=await p.evaluate(()=>{
      const failures=[];
      for(const el of document.querySelectorAll('#prismRuleEdit, #prismRuleEdit *')){
        if(!el.getClientRects().length||!el.clientWidth||el.matches('input,svg,*:is(svg *)'))continue;
        if(el.scrollWidth>el.clientWidth+2)failures.push([el.id||el.className,el.scrollWidth,el.clientWidth]);
      }
      const frame=document.querySelector('#prismRuleEdit').getBoundingClientRect();
      if(frame.left<0||frame.right>innerWidth||frame.top<0||frame.bottom>innerHeight)failures.push('frame');
      return failures;
    });
    assert.deepEqual(issues,[]);
  };
  const readEvents=()=>p.evaluate(()=>fixture.events.slice());
  const type=async(k,v,a)=>{
    await by('preKind').selectOption(k);
    if(k==='NETWORK')await by('preNetwork').selectOption(v);
    else await field.fill(v);
    if(a)await p.locator('#preActions input[value="'+a+'"]').check();
  };
  const add=async(k,v,a)=>{
    if(await by('preNew').isEnabled())await click('preNew');
    await type(k,v,a);assert(await by('preStage').isEnabled(),await by('preFeedback').innerText());
    await click('preStage');
  };
  const write=async s=>p.evaluate(value=>{
    document.querySelector('#clientRules').value=value;fixture.events.length=0;
  },s);
  const commit=async()=>{
    await click('preFinish');assert(await modal.isHidden());
    assert.deepEqual(await readEvents(),['input','change']);
    assert(await by('clientDialog').isVisible());
    assert.equal(await p.evaluate(()=>fixture.posted.filter(m=>m.action==='network').length),0);
  };
  assert.deepEqual(p.errors,[]);
  assert(await by('prismRuleEditOpen').isEnabled());
  await by('prismRuleEditOpen').scrollIntoViewIfNeeded();await shot('entry');
  const appText='# preserve\nPROCESS-NAME,chrome.exe,REJECT\nPROCESS-NAME-WILDCARD,Blocked*.exe,REJECT\n';
  const pickFile=name=>by('preAppFile').setInputFiles({name,mimeType:'application/octet-stream',buffer:Buffer.from('stub')});
  const policy=name=>p.locator('#preAppActions [data-policy="'+name+'"]');
  await write(appText);await open();await click('preApps');
  assert(await by('preAppRead').isDisabled());
  assert(await by('preFinish').isDisabled());
  await by('preAppSelect').selectOption('chrome.exe');
  assert.match(await by('preAppReview').innerText(),/保留/);
  assert(await policy('DIRECT').isDisabled());
  await click('preAppStage');assert.equal(await field.inputValue(),'chrome.exe');
  await click('preApps');await pickFile('BlockedGame.exe');
  assert.match(await by('preAppReview').innerText(),/通配/);
  assert.equal(await by('preAppStage').innerText(),'定位原规则');
  assert(await policy('PROXY').isDisabled());
  await pickFile('app,BAD.exe');assert(await by('preAppStage').isDisabled());
  await pickFile('乐曲 App.exe');
  assert.equal(await by('preAppSelect').inputValue(),'乐曲 App.exe');
  assert.equal(await by('preAppFile').inputValue(),'');
  await policy('PROXY').click();assert.match(await by('preAppReview').innerText(),/主线未确认/);
  await policy('DIRECT').click();await checkLayout();await shot('apps-light');
  await theme(true);await windowSize(640,520);await checkLayout();await shot('apps-dark');
  await windowSize(1120,700);await theme(false);await click('preAppStage');
  assert.equal(await list.count(),3);assert.equal(await text(),appText);
  await click('preUndo');assert.equal(await list.count(),2);
  await click('preRedo');await commit();
  assert.equal(await text(),appText+'PROCESS-NAME,乐曲 App.exe,DIRECT\n');
  const preserved='# site\n=github.com REJECT\nDOMAIN-SUFFIX,githubusercontent.com,DIRECT\n';
  await write(preserved);await open();await click('prePreset');
  assert.equal(await list.count(),7);assert.equal(await text(),preserved);
  assert.match(await by('preHelp').innerText(),/MATCH,DIRECT/);
  assert.match(await by('preFeedback').innerText(),/未开启订阅分流/);
  await checkLayout();await shot('fallback');
  await click('prePreset');assert.equal(await list.count(),7);
  await click('preUndo');assert.equal(await list.count(),2);
  await click('preRedo');assert.equal(await list.count(),7);
  await windowSize(760,510);await checkLayout();
  await windowSize(520,580);await checkLayout();
  await windowSize(1120,700);await commit();
  const staged=await text();
  assert(staged.startsWith(preserved));
  assert(!staged.includes('DOMAIN,github.com,'));
  assert(staged.includes('DOMAIN,release-assets.githubusercontent.com,FALLBACK-PROXY'));
  assert(!staged.includes('DOMAIN-SUFFIX,githubusercontent.com,FALLBACK-PROXY'));
  await write(sample);
  await open();
  assert.equal(await list.count(),6);
  assert(await by('preFinish').isDisabled());
  assert.match(await list.nth(1).innerText(),/第 1 条/);
  assert.match(await list.nth(5).innerText(),/保留原文/);
  await checkLayout();await shot('light');
  await click('preWarnings');
  assert.equal(await field.inputValue(),'api.example.org');
  await p.keyboard.press('Alt+ArrowUp');
  assert.equal(await by('preWarnings').isHidden(),true);
  assert.equal(await text(),sample);
  await p.keyboard.press('Control+z');
  assert.equal(await by('preWarnings').isVisible(),true);
  await p.keyboard.press('Control+y');
  assert.equal(await by('preWarnings').isHidden(),true);
  await click('preUndo');
  assert.equal(await by('preFinish').isDisabled(),true);
  await theme(true);await windowSize(760,510);
  await list.nth(4).click();
  assert(await by('preNoResolve').isChecked());
  await checkLayout();await shot('narrow-dark');
  await windowSize(1463,914);await checkLayout();await shot('dark');
  await theme(false);await windowSize(760,510);
  await click('preNew');
  await type('PROCESS-NAME','Stream.exe','DIRECT');
  await checkLayout();await shot('narrow-light');
  await field.press('Enter');
  assert.equal(await list.count(),7);
  await windowSize(520,580);await checkLayout();
  await p.keyboard.press('Escape');
  assert(await modal.isHidden());
  assert.equal(await text(),sample);assert.deepEqual(await readEvents(),[]);
  assert(await by('clientDialog').isVisible());
  await windowSize(1120,700);

  // A return to the text editor is explicit. Preserve whitespace, comments,
  // # lines, an opaque rule and the final newline, even after a reordering.
  assert(await p.evaluate(()=>fixture.c.ruleEdit.open()));
  await list.nth(2).click();
  await p.locator('#preActions input[value="DIRECT"]').check();
  assert(await by('preFinish').isDisabled());
  await list.nth(0).click();
  assert.equal(await field.inputValue(),'Music App.exe');
  await click('preStage');
  await list.first().click();
  await p.locator('#preActions input[value="REJECT"]').check();
  await click('preStage');
  await list.nth(1).click();await click('preUp');
  await list.nth(5).click();
  assert(await by('preDelete').isDisabled());assert(await by('preOpaque').isVisible());
  await add('PROCESS-NAME','Stream.exe','REJECT-DROP');
  await by('prePosition').selectOption('4');
  await commit();
  const reordered=['# local rules',' =api.example.org PROXY','\tExample.org  REJECT   # site',
    ' PROCESS-NAME , Music App.exe , DIRECT \t# app','DST-PORT,8080-8090/443,REJECT',
    'PROCESS-NAME,Stream.exe,REJECT-DROP','IP-CIDR,203.0.113.0/24,PROXY,no-resolve','GEOIP,CN,DIRECT',''].join('\n');
  assert.equal(await text(),reordered);
  await write(reordered);await open();await list.nth(1).click();await p.keyboard.press('Delete');
  assert.equal(await list.count(),6);
  await click('preUndo');assert.equal(await list.count(),7);
  await click('preRedo');await commit();
  assert.equal(await text(),reordered.replace('Example.org  REJECT',''));

  // Explicitly preserve content that only the full text editor understands.
  const opaque='  # heading\n\nAND,((NETWORK,TCP),(DST-PORT,53)),REJECT\n<img src=bad>\n'+
    'IP-CIDR,203.0.113.0/24,DIRECT,src\nCUSTOM,token=do-not-render,secret\n';
  await write(opaque);await open();
  assert.equal(await list.count(),4);
  assert.equal(await modal.locator('img').count(),0);
  assert(!/do-not-render/.test(await modal.textContent()));
  await add('DOMAIN','demo.test','DIRECT');
  await commit();
  assert.equal(await text(),opaque+'DOMAIN,demo.test,DIRECT\n');

  await write('');await open();assert(await by('preEmpty').isVisible());
  await shot('empty');
  await add('DOMAIN-SUFFIX','example.org','PROXY');
  await add('DOMAIN','api.example.org','DIRECT');
  await add('DOMAIN','notexample.org','DIRECT');
  await add('DST-PORT','443/8000-8080','DIRECT');
  await add('DST-PORT','8030-8040','REJECT');
  await add('SRC-PORT','443','REJECT');
  await add('IN-PORT','65535','REJECT');
  await add('NETWORK','UDP','PROXY');
  await add('IP-CIDR','203.0.113.0/24','DIRECT');
  await add('IP-CIDR','203.0.113.128/25','REJECT');
  await add('IP-CIDR6','2001:db8::/32','PROXY');
  await add('IP-CIDR6','2001:db8:1::/48','DIRECT');
  await add('IP-CIDR','192.168.1.0/24','DIRECT');
  await add('PROCESS-NAME-WILDCARD','Media*.exe','DIRECT');
  await add('PROCESS-NAME','media.exe','REJECT');
  await add('DOMAIN-KEYWORD','static','REJECT');
  await add('DOMAIN','static.test','DIRECT');
  await add('DOMAIN-WILDCARD','*.wild.test','REJECT');
  await add('DOMAIN','cdn.wild.test','PROXY');
  assert.equal(await by('preWarnings').innerText(),'8 处提醒');
  for(const [a,b] of [[2,1],[5,4],[10,9],[12,11],[15,14],[17,16],[19,18]]){
    assert((await list.nth(a-1).innerText()).includes('第 '+b+' 条'));
  }
  assert.equal(await list.nth(2).locator('.pre-note').count(),0);
  assert.match(await list.nth(12).innerText(),/内置/);
  await click('preNew');
  for(const [k,v] of [
    ['DOMAIN-SUFFIX','EXAMPLE.ORG'],['IP-CIDR6','2001:0db8:0:0:0:0:0:0/32'],
    ['DST-PORT','8030-8040']
  ]){
    await type(k,v);assert(await by('preStage').isDisabled());
    assert.match(await by('preFeedback').innerText(),/重复/);
  }
  for(const [k,v] of [
    ['DOMAIN','https://example.org/'],['DOMAIN','192.0.2.1'],['DOMAIN','x.local'],['DOMAIN','localHost'],
    ['DOMAIN','api\u202etest.example'],['DOMAIN','a,REJECT'],['DOMAIN','x..org'],
    ['PROCESS-NAME','C:\\Temp\\Editor.exe'],['PROCESS-NAME','*.exe'],['PROCESS-NAME','long'.repeat(70)],
    ['PROCESS-NAME','secret=abc'],['IP-CIDR','192.168.000.1/24'],['IP-CIDR','192.168.1.0/33'],
    ['IP-CIDR','192.168.1.1'],['IP-CIDR6','::ffff:192.0.2.1/128'],['IP-CIDR6','::/129'],
    ['IP-CIDR6','::1::/120'],['IP-CIDR6','2001:db8::/1/1'],
    ['DST-PORT','0008'],['DST-PORT','0'],['DST-PORT','443/'],['DST-PORT','8080-8000'],
    ['DST-PORT','1-65536'],['DST-PORT',Array(29).fill('80').join('/')]
  ]){
    await type(k,v);assert(await by('preStage').isDisabled(),'must reject '+v);
    assert(await by('preFinish').isDisabled());
  }
  await click('preReset');await commit();
  assert.match(await text(),/IP-CIDR6,2001:db8::\/32,PROXY/);
  assert.match(await text(),/NETWORK,UDP,PROXY/);

  await write('demo.org DIRECT\nDOMAIN-SUFFIX,DEMO.org,PROXY');
  await open();await add('DOMAIN','one.test','PROXY');
  assert(await by('preFinish').isDisabled());
  await click('preWarnings');await click('preDelete');
  await commit();assert.equal(await text(),'demo.org DIRECT\nDOMAIN,one.test,PROXY');

  await write('IP-CIDR6,2001:db8::/32,PROXY,resolve # preserve');
  await open();await list.first().click();await by('preNoResolve').check();
  await click('preStage');await commit();
  assert.equal(await text(),'IP-CIDR6,2001:db8::/32,PROXY,no-resolve # preserve');
  await write('');await open();await type('IP-CIDR','203.0.113.0/24','PROXY');
  await by('preNoResolve').check();await click('preStage');await commit();
  assert.equal(await text(),'IP-CIDR,203.0.113.0/24,PROXY,no-resolve');
  await write('');await open();await add('DOMAIN','示例.中国','DIRECT');
  await click('preNew');await type('DOMAIN','xn--fsq092h.xn--fiqs8s');
  assert.match(await by('preFeedback').innerText(),/重复/);
  await click('preReset');await commit();assert.equal(await text(),'DOMAIN,示例.中国,DIRECT');

  for(const [s,cap] of [
    [Array.from({length:256},(_,i)=>'site'+i+'.org DIRECT').join('\n'),'256'],
    ['#\n'.repeat(512),'512'],
    [('#'+'x'.repeat(510)+'\n').repeat(64),'32768']
  ]){
    await write(s);await open();await type('DOMAIN','other.org');
    assert(await by('preStage').isDisabled());
    assert((await by('preFeedback').innerText()).includes(cap));
    await click('preCancel');assert.equal(await text(),s);
  }


  // Search keeps all ordinal positions intact, including opaque rows.
  await write(['network , tcp , direct # keep case','GEOIP,CN,DIRECT',...Array.from({length:23},(_,i)=>'node'+i+'.example DIRECT')].join('\n'));
  await open();await list.first().click();
  assert.equal(await by('preNetwork').inputValue(),'TCP');
  assert(await by('preDown').isEnabled());assert(await by('preFinish').isDisabled());
  await p.keyboard.press('Control+f');
  assert.equal(await p.evaluate(()=>document.activeElement.id),'preQuery');
  await by('preQuery').fill('node1');
  assert.equal(await by('preMatches').innerText(),'1 / 11');
  assert.equal(await field.inputValue(),'node1.example');
  await p.keyboard.press('Enter');assert.equal(await field.inputValue(),'node10.example');
  await p.keyboard.press('Shift+Enter');assert.equal(await field.inputValue(),'node1.example');
  await click('prePrevious');assert.equal(await field.inputValue(),'node19.example');
  await windowSize(760,510);await checkLayout();await shot('search');
  await by('preQuery').fill('not-present');assert(await by('preNext').isDisabled());
  await by('preQuery').fill('');await list.nth(2).click();
  await p.keyboard.press('End');assert.equal(await field.inputValue(),'node22.example');
  await p.keyboard.press('Enter');assert.equal(await p.evaluate(()=>document.activeElement.id),'preValue');
  await field.fill('changed.example');await field.press('Enter');
  await p.keyboard.press('Insert');assert.equal(await field.inputValue(),'');
  await click('preCancel');
  await p.emulateMedia({forcedColors:'active'});
  await write('');await open();await p.locator('#preEmpty [data-kind="IP-CIDR"]').click();
  assert.equal(await by('preKind').inputValue(),'IP-CIDR');
  await checkLayout();await shot('contrast');await click('preCancel');await p.emulateMedia({forcedColors:'none'});
  await windowSize(1120,700);

  // Ignore delayed apply attempts after the source editor has changed.
  await write(sample);await open();await add('DOMAIN','draft.test','PROXY');
  await p.evaluate(()=>{
    const source=document.querySelector('#clientRules');
    source.value='manual.org DIRECT';
    source.dispatchEvent(new Event('input',{bubbles:true}));
  });
  assert(await modal.isHidden());assert.equal(await text(),'manual.org DIRECT');
  await write('x\n'.repeat(513));
  assert.equal(await p.evaluate(()=>fixture.c.ruleEdit.open()),false);
  await write(sample);await p.evaluate(()=>fixture.c.ruleEdit.sync());

  // In-flight and stale context must never leak a draft to another editor.
  for(const key of ['epoch','profileId','selectedId','routeOwner','rules','private','testing','parallel','readOnly','inFlight','libraryClosed','hidden','page','editor','source','samePanel']){
    await write(sample);await open();await add('DOMAIN','fresh.org','PROXY');
    await p.evaluate(key=>{
      const {c,state}=fixture;
      switch(key){
        case 'epoch':state.epoch++;break;
        case 'profileId':state.profileId='other';break;
        case 'selectedId':c.id='other';break;
        case 'routeOwner':c.routeProfile={id:'other',revision:3};break;
        case 'rules':state.network.rules='changed.example DIRECT';break;
        case 'private':c.connections.private=true;break;
        case 'testing':state.testing=true;break;
        case 'parallel':state.parallel=true;break;
        case 'readOnly':state.readOnly=true;break;
        case 'inFlight':c.inFlight='network';break;
        case 'libraryClosed':state.libraryClosed=true;break;
        case 'hidden':c.visibility(c.page,false);break;
        case 'page':c.visibility('profiles',true);break;
        case 'editor':c.open('clImport','导入','下一步');break;
        case 'source':document.getElementById('clientRules').value='different.example PROXY';break;
        case 'samePanel':c.settings();break;
      }
      document.querySelector('#preFinish').click();
    },key);
    assert(await modal.isHidden(),key);
    assert.equal(await text(),key==='source'?'different.example PROXY':sample,key);
    assert.deepEqual(await readEvents(),[],key);
    assert.equal(await list.count(),0);assert.equal(await field.inputValue(),'');
    await p.evaluate(initial=>{
      const {state,c}=fixture;
      state.profileId='';state.network.rules=initial;
      c.id='';c.connections.private=false;state.testing=state.parallel=state.libraryClosed=state.readOnly=false;c.inFlight='';
      c.visibility('overview',true);c.settings();
    },sample);
  }
  await write(sample);await open();await add('DOMAIN','fresh.org','PROXY');
  await p.evaluate(()=>fixture.c.close());
  assert(await modal.isHidden());assert.equal(await list.count(),0);
  assert.equal(await text(),'');assert.deepEqual(await readEvents(),[]);
  assert.equal(await p.evaluate(()=>fixture.c.ruleEdit.open()),false);
  // Navigation may only prefill an editor in the same session.
  const checks=await p.evaluate(()=>{
    const {state:s,c}=fixture,editor=c.ruleEdit;
    Object.assign(s,{running:true,startedAt:300,profileId:'test',mode:'rule'});
    s.network.rules='';c.settings();
    const plan=editor.appPlan('应用 01.exe','DIRECT');
    if(!plan)return [];
    const checks=[editor.validAppSeed(plan.seed)];
    for(const bad of ['',null,'*','ghost*.exe','../browser.exe',' x.exe','x\u202e.exe','abc@.exe','cmd']){
      checks.push(!editor.appPlan(bad));
    }
    for(const [k,v] of Object.entries({startedAt:301,profileId:'another',mode:'global',epoch:s.epoch+1,testing:true,parallel:true,private:true,readOnly:true,uncertain:true})){
      const old=s[k];s[k]=v;checks.push(!editor.validAppSeed(plan.seed));s[k]=old;
    }
    s.network.rules='PROCESS-NAME,x.exe,REJECT';
    checks.push(!editor.validAppSeed(plan.seed));s.network.rules='';
    checks.push(editor.open(plan.seed));
    return checks;
  });
  assert.equal(checks.length,21);assert(checks.every(Boolean));
  assert.equal(await field.inputValue(),'应用 01.exe');
  assert.equal(await p.locator('#preActions :checked').inputValue(),'DIRECT');
  assert.equal(await text(),'');await click('preCancel');assert.equal(await text(),'');
  assert.deepEqual(await p.evaluate(()=>fixture.posted.filter(m=>m.type==='client'&&m.action!=='state')),[]);

  assert.deepEqual(p.errors,[]);
}
async function appPicker(browser){
  const host=require('./prism-host.cjs'),p=await host.open(browser,{mode:'rule',count:12,width:1120,height:700});
  p.setDefaultTimeout(4500);
  const by=id=>p.locator('#'+id);
  const read=async()=>{
    await by('preAppRead').click();
    const request=await p.evaluate(()=>qa.calls.findLast(x=>x.type==='appTraffic'));
    assert.deepEqual(Object.keys(request).sort(),['action','epoch','requestId','type']);
    assert.equal(request.action,'snapshot');return request;
  };
  const reply=(request,extra={})=>p.evaluate(({request,extra})=>qa.send({...request,type:'appTrafficResult',
    startedAt:qa.s.startedAt,ok:true,rows:[{id:2,name:'Sample.exe'},{id:3,name:'C:\\hidden.exe'},
      {id:4,name:'sample.EXE'},{id:0,name:'Unknown.exe'},{id:5,name:'bad,PROXY.exe'}],...extra}),{request,extra});
  try{
    await p.evaluate(()=>qa.send({type:'windowState',appTraffic:true,hidden:false,compact:false,fullscreen:false}));
    await host.click(p,'settings');await host.click(p,'appRules');
    await by('preAppPane').waitFor();
    assert.equal(await p.evaluate(()=>qa.calls.filter(x=>x.type==='appTraffic').length),0);
    const a=await read();await reply(a,{epoch:a.epoch+1});
    assert.match(await by('preAppSource').innerText(),/会话已变化/);
    const b=await read();await reply(b,{rows:Array.from({length:131},()=>({name:'x.exe',id:12}))});
    assert.match(await by('preAppSource').innerText(),/会话已变化/);
    const c=await read();await reply(a);assert(await by('preAppRead').isDisabled());
    await reply(c);
    const observed=by('preAppSelect').locator('optgroup[label="本次联网"] option');
    assert.equal(await observed.count(),1);
    assert.match(await observed.first().innerText(),/^sample\.exe$/i);
    await by('preAppSelect').selectOption(await observed.first().getAttribute('value'));
    await p.locator('#preAppActions [data-policy=REJECT]').click();
    assert.match(await by('preAppReview').innerText(),/sample\.exe → 拒绝/i);
    await p.screenshot({path:path.join(output,'apps-main.png')});
    await by('preAppStage').click();assert.equal(await by('clientRules').inputValue(),'');
    await by('preApps').click();const d=await read();
    await p.evaluate(()=>{qa.s.epoch++;qa.s.startedAt+=100;qa.update()});
    await reply(d);assert.equal(await observed.count(),0);
    assert.equal(await p.evaluate(()=>qa.calls.filter(x=>x.action==='network').length),0);
    assert.deepEqual(p.errors,[]);
  }catch(e){await p.screenshot({path:path.join(output,'apps-failure.png')});throw e}
  finally{await p.close()}
}
(async()=>{
  const b=await launch();
  try{
    const p=await setup(b);
    try{await run(p)}catch(error){
      console.error(p.errors);
      if(!p.isClosed())await p.screenshot({path:path.join(output,'failure.png')});
      throw error;
    }
    await appPicker(b);
    console.log('prism-ruleedit · application picker, local draft, validation, editor lifecycle and layout passed');
  }finally{await b.close()}
})().catch(err=>{console.error(err);process.exitCode=1});
