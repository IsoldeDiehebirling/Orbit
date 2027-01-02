'use strict';
const {enterProfessional}=require('./scenario.cjs');
// Browser-only UI fixture. Every link and every node is synthetic. No real
// controller, clipboard, personal files, or remote assets participate.
const {chromium}=require('../build/qa/node_modules/playwright-core');
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const root=path.resolve(__dirname,'..'), dest=path.join(root,'build','native-ui');
fs.mkdirSync(dest,{recursive:true});
function bridge(theme){
  localStorage.setItem('orbit.prefs.v1',JSON.stringify({theme,animate:false,motion:'reduce'}));
  const listeners=[],queue=[];
  const send=data=>listeners.forEach(fn=>fn({data:structuredClone(data)}));
  const s={sequence:0,epoch:0,running:false,tun:{phase:'off',admin:false,integrated:true},testing:false,busy:false,profileId:'',preferred:'',selected:'',port:0,
    engine:'native',version:'7.8.32',mode:'global',lease:'external',profiles:[],network:{dns:'system',port:0,ipv6:false,rules:''},operation:'',pinsSupported:true,selectionIds:true};
  const update=()=>{s.sequence++;send({type:'clientState',state:s})};
  const regions=[['US','美国'],['JP','日本'],['HK','香港'],['SG','新加坡'],['DE','德国'],['TW','台湾'],['FR','法国']];
  const rows=Array.from({length:84},(_,i)=>{
    const [code,label]=regions[i%regions.length];
    return {name:label+' '+String(1+Math.floor(i/regions.length)).padStart(2,'0'),code,protocol:['ss','trojan','vmess','vless','http','socks5'][i%6],
      udp:i%13!==3&&i%6<4&&i!==14,available:i%13!==3,reason:i%13===3?'未支持的传输方式。':''};
  });
  const selected=rows[14].name;
  const setup=()=>{
    s.profiles=['A','B'].map((id,i)=>({
      id,revision:i+17,name:i?'工作线路 · 示例':'主力线路 · 示例',count:rows.length,selected,updated:Date.now(),
      regions:regions.length,remote:true,available:rows.filter(n=>n.available).length,used:5*2**30,total:100*2**30,
      pins:[selected],autoCount:0,skipped:0,choices:[],useProvider:false,routeInfo:i?
      {usable:false,total:1800,skipped:12,warnings:['存在不支持的分流条件','第 19 条没有有效出口']}:
      {usable:true,total:2634,expanded:5027,geo:true,skipped:0,warnings:[]}
    }));update();
  };
  const live=()=>{
    Object.assign(s,{running:true,profileId:'A',selected,status:'running',epoch:1,port:17897,route:[selected],choices:[],startedAt:Date.now()-8e4,applied:{dns:'system'}});
    update();
  };
  function recv(m){
    if(m.type==='ready'){update();return}
    if(m.type==='localDashboard'){
      assertDashboard(m);
      queue.push(m);s.dashboard={enabled:m.action!=='close',port:m.action==='close'?0:24683};update();return;
    }
    if(m.type!=='client')return;
    queue.push(m);
    const answer=(ok,message)=>send({type:'clientResult',action:m.action,ok,message,requestId:m.requestId,id:m.id||''});
    switch(m.action){
      case 'state':update();break;
      case 'repairRules':answer(false,'离线样本未匹配');break;
      case 'refreshProfile':
        send({type:'clientSources',requestId:m.requestId,id:m.id,update:true,canRemember:true,hasEmbedded:false,ticket:'isolated-fixture',name:'课堂示例线路',
          sources:[{id:'1',kind:'https',role:'proxy',label:'订阅节点',host:'alpha.example.org',remembered:true},
            {id:'2',kind:'https',role:'rule',label:'分流规则',host:'very-long-regional-list.example.org'},
            {id:'3',kind:'https',role:'rule',label:'地区规则',host:'beta.example.org'},
            {id:'4',kind:'file',role:'rule',label:'本地规则集',binary:true}]});break;
      case 'resolveSources':answer(false,'模拟未保存');break;
      case 'archiveProxy':answer(true,'模拟保留当前设置');break;
      case 'revokeSources':answer(true,'模拟撤销');break;
      case 'selfCheck':answer(true,'本机自检通过。HTTP CONNECT、SOCKS5 TCP 和 UDP 多回包正常，分流和两份地理库已核对。未访问外部网络。');break;
      case 'import':answer(false,'在本机测试中停止于预览');break;
      case 'routeBook':send({type:'routeBook',id:m.id,revision:m.revision,requestId:m.requestId,error:'',page:{count:2,total:2,offset:0,rows:[
        {line:1,sub:0,kind:'DOMAIN-SUFFIX',condition:m.privacy?'':'example.test',action:'DIRECT'},
        {line:2,sub:0,kind:'MATCH',condition:'',action:selected}
      ]}});break;
      case 'nodes':send({type:'clientNodes',id:m.id,requestId:m.requestId,nodes:rows,groups:[],error:''});break;
      case 'preview':send({type:'rulePreview',requestId:m.requestId,reply:{match:'订阅第 24 条 · 域名后缀',action:'美国 03',certain:true}});break;
      case 'network':if(m.id)s.profiles.find(v=>v.id===m.id).useProvider=m.useProvider;
        s.network.rules=m.rules; s.pending=s.running; update();answer(true,'设置已保存');break;
      case 'applyProfile':s.profileId=m.id;s.epoch++;s.pending=false;update();answer(true,'已切换配置');break;
    }
  }
  window.chrome=window.chrome||{};
  chrome.webview={addEventListener:(k,f)=>listeners.push(f),postMessage:m=>setTimeout(()=>recv(structuredClone(m)),0)};
  function assertDashboard(m){
    if(m.epoch!==s.epoch||!s.running||Object.keys(m).length!==3||!['open','close','show'].includes(m.action))throw Error('unexpected dashboard request');
  }
  window.test4={queue,update,send,s,setup,live};
}
async function run(browser,width,height,theme){
  const page=await browser.newPage({viewport:{width,height},deviceScaleFactor:1});
  page.setDefaultTimeout(5800);
  const errors=[],external=[];
  page.on('pageerror',e=>errors.push(e.message));
  await page.route('**/*',r=>{
    const u=new URL(r.request().url());
    if(u.origin!=='https://orbit.local'||!/^\/(earth\/)?[a-z][a-z0-9_-]*\.(css|jpg|html|js)$/.test(u.pathname)){
      external.push(u.origin);return r.abort();
    }
    return r.fulfill({path:path.join(root,u.pathname.startsWith('/earth/')?'assets':'web',u.pathname)});
  });
  const click=n=>page.locator('#'+n).click(), by=n=>page.locator('#'+n);
  const last=action=>page.evaluate(a=>test4.queue.filter(x=>x.action===a).at(-1),action);
  const shot=async name=>{await page.waitForTimeout(250);await page.screenshot({path:path.join(dest,theme+'-'+name+'.png')})};
  const bounds=async()=>assert.deepEqual(await page.evaluate(()=>{
    const selectors=['#clientDialog[open] .cl-dialog-scroll','#clientDialog[open] .cl-dialog-foot','#profileDetails',
      '#profilesPage:not([hidden]) .cl-actions','#sourceRouting','#nativeHealth','#ruleOutput','.native-test-inputs'];
    return Array.from(document.querySelectorAll(selectors.join(','))).filter(el=>{
      const r=el.getBoundingClientRect();
      if(!r.width||!r.height||getComputedStyle(el).visibility==='hidden'||el.matches('#profileDetails'))return false;
      return r.left<-.75||r.right>innerWidth+.75||el.scrollWidth>el.clientWidth+3;
    }).map(el=>[el.id||el.className,el.clientWidth,el.scrollWidth]);
  }),[]);
  try{
    await page.addInitScript(bridge,theme);
    await page.goto('https://orbit.local/index.html?v=7.8.32');await enterProfessional(page);
    await page.waitForSelector('.client-idle #launchHero');
    await page.waitForFunction(()=>!!document.querySelector('#earth')?.dataset.ready);
    if(width===1280)await shot('home');
    await click('options');await click('selfCheck');
    await page.waitForSelector('#nativeResult[data-result=ok]');
    assert.equal((await last('selfCheck')).confirmed,true);await bounds();await shot('selfcheck');
    await click('dismiss');
    const drop=async file=>page.evaluate(name=>{
      const t=new DataTransfer();t.items.add(new File(['proxies: []'],name,{type:'text/plain'}));
      for(const k of ['dragenter','dragover','drop'])document.body.dispatchEvent(new DragEvent(k,{bubbles:true,cancelable:true,dataTransfer:t}));
    },file);
    await drop('profiles.yaml');assert.equal(await by('clientDialog').isVisible(),false);
    await drop('sample.yaml');await page.waitForSelector('#clientDialog[open] #fileLabel');
    assert.equal(await by('importFile').evaluate(el=>el.files[0]?.name),'sample.yaml');
    assert.equal(await last('import'),undefined);await click('clCancel');
    await click('launchMain');
    const u='https://fixture.invalid/profiles/synthetic?version=2&example=1';
    for(const bad of ['clash://install-config?url=http%3A%2F%2Flocal.invalid','clash://install-config?url=a&url=b','clash://install-config?url=https%3A%2F%2Fedge.invalid&foo=a']){
      await by('importUrl').fill(bad);await click('clAccept');assert.equal(await last('import'),undefined);
    }
    await by('importUrl').fill('clash://install-config?url='+encodeURIComponent(u)+'&name=Example');
    await click('clAccept');await page.waitForFunction(()=>test4.queue.some(x=>x.action==='import'));
    assert.equal((await last('import')).source,u);
    await click('clCancel');await page.evaluate(()=>test4.setup());await click('profilesNav');
    await page.waitForSelector('.cl-node.is-unsupported');
    await click('refreshProfile');await page.waitForSelector('#sourceRows select.cl-grant');
    const grants=page.locator('#sourceRows select.cl-grant'),checks=page.locator('#sourceRows input[type=checkbox]');
    assert.equal(await grants.nth(0).inputValue(),'allow');assert.ok(await checks.nth(0).isChecked());
    assert.equal(await grants.nth(1).inputValue(),'once');assert.ok(await grants.nth(1).isDisabled());
    await checks.nth(0).uncheck();assert.ok(await by('clAccept').isDisabled());
    await checks.nth(0).check();assert.equal(await grants.nth(0).inputValue(),'once');
    await checks.nth(1).check();await grants.nth(1).selectOption('allow');await bounds();
    assert.ok((await by('sourceStatus').textContent()).includes('允许更新 1'));
    await shot('consent');await click('clAccept');
    await page.waitForFunction(()=>test4.queue.some(x=>x.action==='resolveSources'));
    assert.deepEqual((await last('resolveSources')).sources,[{id:'1'},{id:'2',remember:true}]);
    await click('clCancel');await page.evaluate(()=>{Object.assign(test4.s.profiles[0],{sourceCount:2,canSchedule:true,external:true,interval:6});test4.update()});
    await click('manageProfile');await page.waitForSelector('#revokeSources');
    assert.equal(await by('intervalProfile').inputValue(),'6');
    await click('revokeSources');assert.equal(await last('revokeSources'),undefined);await click('clCancel');
    await click('manageProfile');await click('revokeSources');await click('clAccept');
    await page.waitForFunction(()=>test4.queue.some(x=>x.action==='revokeSources'));
    const revoke=await last('revokeSources');assert.deepEqual([revoke.id,revoke.revision,revoke.confirmed],['A',17,true]);
    await page.waitForSelector('#clientDialog',{state:'hidden'});
    await page.evaluate(()=>{Object.assign(test4.s,{lease:'conflict',archiveTicket:'first-ticket'});test4.update()});
    await click('systemProxy');assert.equal(await last('archiveProxy'),undefined);
    await page.evaluate(()=>{test4.s.archiveTicket='different';test4.update()});
    await click('clAccept');
    assert.equal(await by('clAccept').isDisabled(),true);
    assert.match(await by('clientDialog').innerText(),/代理设置已变化/);
    assert.equal(await last('archiveProxy'),undefined);
    await click('clCancel');
    await click('systemProxy');
    assert.equal(await by('clAccept').isEnabled(),true);
    await click('clAccept');await page.waitForFunction(()=>test4.queue.some(x=>x.action==='archiveProxy'));
    assert.deepEqual(await page.evaluate(()=>test4.queue.filter(x=>x.action==='archiveProxy').map(x=>x.ticket)),['different']);
    await page.waitForSelector('#clientDialog',{state:'hidden'});
    await page.evaluate(()=>{Object.assign(test4.s,{lease:'external',archiveTicket:''});test4.update()});
    await by('quickSort').selectOption('blocked');
    assert.equal(await page.locator('.cl-node:not(.is-unsupported)').count(),0);
    await page.locator('.cl-node.is-unsupported .cl-use').first().click();
    assert.equal(await last('pick'),undefined);
    await by('quickSort').selectOption('udp');
    assert.ok((await page.locator('.cl-node-label small').allTextContents()).every(x=>x.includes('TCP + UDP')));
    assert.ok(await page.locator('.cl-node-label small').count());
    await click('quickLocate');assert.equal(await by('quickSort').inputValue(),'source');
    await click('editNetwork');
    await by('clientRoutes').check();
    await click('browseRoutes');
    await page.waitForFunction(()=>document.querySelector('#routeBookDialog')?.textContent.includes('example.test'));
    assert.equal((await last('routeBook')).revision,17);
    await page.keyboard.press('Escape');await page.waitForSelector('#routeBookDialog[open]',{state:'hidden'});
    assert.equal(await by('clientRoutes').isChecked(),true);
    assert.match(await by('nativeSourceHelp').textContent(),/2634.*5027/);assert.deepEqual(await page.evaluate(()=>Array.from(document.querySelectorAll('[id]'),e=>e.id).filter((s,i,all)=>all.indexOf(s)!==i)),[]);await by('rulePort').fill('443');await by('ruleNetwork').selectOption('TCP');
    await by('ruleProcess').fill('chrome.exe');await by('previewHost').fill('test.example.org');
    await click('previewRule');await page.waitForFunction(()=>document.querySelector('#ruleOutput').textContent.includes('美国'));
    const r=await last('preview');assert.equal(r.id,'A');assert.equal(r.port,443);assert.equal(r.network,'TCP');
    assert.equal(r.process,'chrome.exe');assert.equal(r.useProvider,true);
    await bounds();await shot('rules');await click('clAccept');await page.waitForFunction(()=>test4.s.profiles[0].useProvider);
    const n=await last('network');assert.equal(n.confirmed,true); assert.equal(n.revision,17);
    await page.evaluate(()=>test4.live());await page.locator('[data-id="B"].cl-library-item').click();
    await page.waitForSelector('#applyProfile');await bounds();await shot('profiles');
    await click('manageProfile');await click('repairRules');
    await page.waitForFunction(()=>test4.queue.some(m=>m.action==='repairRules'&&m.id==='B'&&m.revision===18&&m.confirmed));
    await click('clCancel');assert.equal(await last('commitChanges'),undefined);
    await click('editNetwork');assert.equal(await by('clientRoutes').isDisabled(),true);
    await page.locator('#routeProblems summary').click();await bounds();await click('clCancel');
    await click('applyProfile');assert.equal(await last('applyProfile'),undefined);await click('clCancel');
    assert.equal(await last('applyProfile'),undefined);await click('applyProfile');await click('clAccept');
    await page.waitForFunction(()=>test4.s.profileId==='B');
    const q=await last('applyProfile');
    assert.equal(q.epoch,1);assert.equal(q.previousId,'A');assert.equal(q.id,'B');assert.equal(q.revision,18);assert.equal(q.confirmed,true);
    await page.evaluate(()=>{test4.s.dashboard={enabled:false,port:0};test4.update()});
    await click('options');await click('panelAccess');
    await page.waitForFunction(()=>test4.s.dashboard.enabled&&document.querySelector('#panelState').textContent.includes('24683'));
    await bounds();await click('panelAccess');await page.waitForFunction(()=>test4.queue.some(x=>x.type==='localDashboard'&&x.action==='show'));
    await click('panelEnd');await page.waitForFunction(()=>!test4.s.dashboard.enabled);await click('dismiss');
    assert.deepEqual(external,[]);assert.deepEqual(errors,[]);
    console.log('PASS native UI',theme,width,height,'self check, file drop, link, consent, conflict, compatibility, per-profile rules and safe switch');
  } catch(e) {await shot('failure');console.error(errors);throw e}finally{await page.close()}
}
(async()=>{
  const browser=await chromium.launch({executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',headless:true});
  try{for(const x of [[1280,844,'midnight'],[980,560,'glacier'],[768,470,'tactical'],[1512,945,'aurora'],[1920,1080,'space']])await run(browser,...x)}
  finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
