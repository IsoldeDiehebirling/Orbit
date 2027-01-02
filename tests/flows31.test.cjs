'use strict';
const {enterProfessional}=require('./scenario.cjs');
// Browser-host contract test. These addresses, nodes, quotas and updates are synthetic.
// Only the local application resources are served. No system proxy or real profiles.
const {chromium}=require('../build/qa/node_modules/playwright-core');
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const root=path.resolve(__dirname,'..'),dest=path.join(root,'build','artifacts','flows31');
fs.mkdirSync(dest,{recursive:true});
function host(theme){
  localStorage.setItem('orbit.prefs.v1',JSON.stringify({theme,animate:false}));
  const s={epoch:0,running:false,status:'stopped',port:0,mode:'global',profileId:'',selected:'',network:{dns:'system',port:0,rules:'',ipv6:false},
    choices:[],route:[],profiles:[],autoLimit:512,testing:false,busy:false,lease:'external'};
  const zones=[['US','美国'],['JP','日本'],['HK','香港'],['TW','台湾'],['SG','新加坡'],['DE','德国']];
  const nodes=Array.from({length:48},(_,i)=>({code:zones[i%6][0],name:'高级 '+zones[i%6][1]+' '+String(Math.floor(i/6)+1).padStart(2,'0'),protocol:['trojan','vless','vmess','ss'][i%4]}));
  const groups=[
    {name:'出口选择',type:'select',members:['美国线路','日本线路','全球低延迟','故障转移','均衡出口']},
    {name:'全球低延迟',type:'url-test',members:nodes.map(n=>n.name)},
    ...zones.map(([code,label])=>({name:label+'线路',type:'select',members:nodes.filter(n=>n.code===code).map(x=>x.name)})),
    {name:'故障转移',type:'fallback',members:['美国线路','日本线路','新加坡线路']},
    {name:'均衡出口',type:'load-balance',members:nodes.slice(0,16).map(n=>n.name)}
  ];
  const card={id:'A',name:'飞行线路 · 示例',selected:nodes[12].name,choices:[],updated:Date.now(),remote:true,revision:1,count:48,regions:6,external:true,interval:0,used:36*1024**3,total:200*1024**3,autoCount:3,autoChecks:67,groupCount:groups.length};
  const hooks=[],queue=[],tell=m=>hooks.forEach(fn=>fn({data:structuredClone(m)})),state=()=>tell({type:'clientState',state:s});
  const preview={...card,groupPreview:groups.map(g=>({name:g.name,type:g.type,count:g.members.length})),
    notes:['节点源 1 · 24 个可用','节点源 2 · 16 个可用','节点源 3 · 8 个可用','节点源 4 · 仅允许公开 HTTPS 地址'],
    protocols:[{kind:'trojan',count:12},{kind:'ss',count:12},{kind:'vmess',count:12},{kind:'vless',count:12}],
    skipped:0,reasons:[]};
  const items=[{id:'1',kind:'https',host:'us.example.org',label:'美国线路'},{id:'2',kind:'file',label:'备用线路'},{id:'3',kind:'inline'},{id:'4',kind:'blocked',reason:'仅允许公开 HTTPS 地址'}];
  let ticket=0;
  function receive(m){
    queue.push(m);
    if(m.type==='ready')return state();
    if(m.type!=='client')return;
    const reply=(ok=true,message='已完成')=>tell({type:'clientResult',action:m.action,ok,message,requestId:m.requestId,id:'A'});
    const {requestId}=m;
    const update=!!s.profiles.length;
    switch(m.action){
      case 'nodes':tell({type:'clientNodes',id:'A',requestId,nodes,groups,error:''});return;
      case 'discard':return;
      case 'import':case 'refreshProfile':
        if(m.source?.includes('LATE')){window.late=requestId;return}
        tell({type:'clientSources',id:'A',ticket:'scope-'+(++ticket),requestId,hasEmbedded:!m.source?.includes('noEmbedded'),name:card.name,update,remote:true,sources:items});reply();return;
      case 'resolveSources':
        if(m.ticket!=='scope-'+ticket||!m.confirmed||m.id!=='A')throw Error('bad scope');
        if(window.failRead){window.failRead=false;reply(false,'读取失败。');return}
        if(update)tell({...preview,type:'clientChanges',requestId,ticket:'update',rollback:false,selected:card.selected,previousRoute:s.route,plannedRoute:['出口选择','美国线路','高级 美国 03'],addedCount:2,removedCount:1,changedCount:1,
          added:['高级 美国 09','高级 日本 09'],removed:['高级 日本 07'],changed:['高级 美国 03'],
          groupAdded:['均衡出口'],groupRemoved:['备用线路'],groupChanged:['出口选择','美国线路']});
        else tell({...preview,type:'clientPreview',requestId,ticket:'A'});
        reply();return;
      case 'commitImport':if(!m.confirmed||m.ticket!=='A')throw Error('bad import');s.profiles=[card];break;
      case 'commitChanges':if(!m.confirmed||m.ticket!=='update')throw Error('bad update');card.revision++;card.updated+=10;break;
      case 'policy':{
        if(m.revision!==card.revision||m.previous!==card.selected||!m.confirmed)throw Error('bad policy');
        const choices=new Map(card.choices.map(c=>[c.group,c.member]));
        m.path.slice(1).forEach((name,i)=>choices.set(m.path[i],name));
        card.choices=[...choices].map(([group,member])=>({group,member}));
        card.selected=m.path[0];card.revision++;
        if(s.running)Object.assign(s,{selected:card.selected,choices:card.choices,route:m.path});
        break;
      }
      case 'start':
        if(m.revision!==card.revision||!m.confirmed)throw Error('bad start');
        Object.assign(s,{running:true,profileId:'A',selected:card.selected,choices:card.choices,status:'running',port:17897,
          automatic:m.automatic,route:['出口选择','美国线路','高级 美国 03'],epoch:s.epoch+1});break;
      case 'stop':Object.assign(s,{running:false,epoch:s.epoch+1,profileId:'',selected:'',port:0,status:'stopped',automatic:false});break;
      default:return;
    }
    state();reply();
    if(s.running){
      const leaf=s.route.at(-1);
      const data={Mode:s.mode,Error:'',Node:leaf,GlobalSelection:s.selected,ActiveDelay:87,MixedPort:s.port,Version:'v1.19.26',Tun:false,RuleSummary:'',
        Regions:zones.map(([Code])=>({Code,Error:'',Nodes:nodes.filter(n=>n.code===Code).map((n,i)=>({
          Name:n.name,Delay:40+i*12,Selected:n.name===leaf,CanSelect:true,At:'/Date('+Date.now()+')/'
        }))}))};
      tell({type:'snapshot',epoch:s.epoch,generation:1,data,route:{Kind:'Other',Port:0},port:s.port});
      tell({type:'probe',epoch:s.epoch,generation:1,probe:{Port:s.port,Status:'Up',Milliseconds:87,Detail:'本机测试'}});
    }
  }
  window.chrome=window.chrome||{};
  window.chrome.webview={addEventListener:(k,fn)=>hooks.push(fn),postMessage:m=>setTimeout(()=>receive(structuredClone(m)),0)};
  window.qa31={s,queue,items,tell,state};
}
async function run(browser,width,height,theme){
  const page=await browser.newPage({viewport:{width,height},deviceScaleFactor:1});
  const errors=[];
  page.setDefaultTimeout(4500);
  page.on('pageerror',e=>errors.push(e.message));
  page.on('console',m=>{if(m.type()==='error')errors.push(m.text())});
  const packaged=process.env.ORBIT_WEB_FIXTURE;
  const web=packaged?path.resolve(packaged):path.join(root,'web');
  await page.route('**/*',r=>{
    const url=new URL(r.request().url());
    if(url.origin!=='https://orbit.local'||!/^\/(earth\/)?[a-z][a-z0-9_-]*\.(css|jpg|html|js)$/.test(url.pathname)){
      errors.push('Network request outside fixture');return r.abort();
    }
    const p=!packaged&&url.pathname.startsWith('/earth/')?path.join(root,'assets'):web;
    return r.fulfill({path:path.join(p,url.pathname)});
  });
  await page.addInitScript(host,theme);
  const id=n=>page.locator('#'+n),click=n=>id(n).click();
  const count=action=>page.evaluate(a=>qa31.queue.filter(m=>m.action===a).length,action);
  const shot=async name=>{
    await page.waitForTimeout(150);
    await page.screenshot({path:path.join(dest,width+'-'+name+'.png')});
    assert.deepEqual(await page.evaluate(()=>[...document.querySelectorAll('#clientDialog,#policyDialog,#clDetail,#sourceRows,.cl-dialog-scroll,#profilesPage,#clNodeList,.cl-source-row')].filter(e=>e.clientWidth&&e.scrollWidth-e.clientWidth>4).map(e=>e.id||e.className)),[]);
  };
  const input=async text=>{
    await click('addProfile');await page.locator('[data-source=remote]').click();
    await id('importUrl').fill('https://example.org/sub?synthetic='+text);
    await click('clAccept');
  };
  try{
    await page.goto('https://orbit.local/index.html?v=7.8.32');await enterProfessional(page);
    await page.waitForSelector('.client-idle #launchHero');
    await page.waitForFunction(()=>document.querySelector('#earth')?.dataset.ready);
    await shot('00-home');
    await click('launchSample');await page.locator('#policyDialog[open]').waitFor();
    await page.locator('.pg-member').filter({hasText:'日本线路'}).first().click();
    await page.locator('.pg-member').filter({hasText:'高级 日本 02'}).first().click();
    await shot('00-demo');await page.locator('.pg-use').click();
    await page.waitForSelector('#policyDialog[open]');
    assert.match(await id('pgHint').textContent(),/退出后清空/);
    await page.keyboard.press('Escape');
    await click('profilesNav');await click('emptySample');
    assert.ok(!(await id('policyDialog').textContent()).includes('已更新演示线路'));
    assert.equal(await page.locator('#policyDialog .pg-use').getAttribute('title'),'出口选择 → 美国线路 → 高级 美国 03');
    await page.keyboard.press('Escape');
    for(const key of ['import','start','policy','resolveSources','commitImport'])assert.equal(await count(key),0);
    await input('LATE');await page.waitForFunction(()=>!!window.late);
    await click('clClose');
    await page.evaluate(()=>qa31.tell({type:'clientSources',requestId:late,ticket:'expired',id:'A',sources:qa31.items}));
    await page.waitForFunction(()=>qa31.queue.some(m=>m.action==='discard'&&m.ticket==='expired'));
    await input('first');
    await id('sourceRows').waitFor({state:'visible'});
    assert.equal(await page.locator('#sourceRows input:checked').count(),0);
    assert.equal(await count('resolveSources'),0);
    assert.equal(await id('importUrl').inputValue(),'');
    await click('clCancel');
    await page.waitForFunction(()=>qa31.queue.some(m=>m.action==='discard'&&m.ticket==='scope-1'));
    await input('noEmbedded');await id('sourceRows').waitFor({state:'visible'});
    assert.ok(await id('clAccept').isDisabled());await page.locator('[data-origin="1"]').check();
    assert.ok(await id('clAccept').isEnabled());await click('clClose');
    await input('failed');
    await id('sourceRows').waitFor({state:'visible'});
    await page.evaluate(()=>{window.failRead=true});
    await click('clAccept');await id('clDialogError').waitFor({state:'visible'});
    assert.ok(await id('clAccept').isDisabled());await click('clClose');
    await input('prepare');await id('sourceRows').waitFor({state:'visible'});
    await page.locator('[data-origin="1"]').check();
    const attach=async name=>page.locator('[data-origin="2"]').setInputFiles({name,mimeType:'text/plain',buffer:Buffer.from('proxies: []')});
    await attach('profiles.yaml');await click('clAccept');
    assert.match(await id('clDialogError').textContent(),/订阅索引/);
    await attach('local.yaml');
    assert.ok(await id('clDialogError').isHidden());
    await click('clAccept');await id('clInspect').waitFor({state:'visible'});
    assert.equal(await count('commitImport'),0);
    const resolution=await page.evaluate(()=>qa31.queue.filter(m=>m.action==='resolveSources').at(-1));
    assert.deepEqual(resolution.sources,[{id:'1'},{id:'2',text:'proxies: []'}]);
    assert.ok(!JSON.stringify(resolution).includes('example.org'));
    assert.match(await id('inspectPolicies').textContent(),/10 个策略组/);
    await id('clAccept').hover();await page.waitForTimeout(230);
    assert.ok(await id('clAccept').evaluate(b=>{
      const c=getComputedStyle(b),ref=document.createElement('span');
      ref.style.color='var(--accent-ink)';b.append(ref);
      const good=c.color===getComputedStyle(ref).color;ref.remove();return good;
    }));
    await page.mouse.move(12,36);
    await shot('02-preview');
    await click('clAccept');await id('clRoute').waitFor({state:'visible'});
    await click('manageProfile');assert.ok(await id('scheduleLabel').isHidden());await click('clClose');
    const member=name=>page.locator('.pg-member').filter({hasText:name}).first().click();
    await click('clRoute');await member('美国线路');await member('高级 美国 03');await page.locator('.pg-use').click();
    await page.waitForFunction(()=>qa31.s.profiles[0].selected==='出口选择');
    assert.match(await id('clRoutePath').textContent(),/出口选择.*美国线路.*美国 03/);
    await click('powerToggle');await id('clStart').waitFor();
    assert.equal(await id('autoPolicies').isChecked(),false);
    await shot('03-start');await click('clAccept');
    await page.waitForFunction(()=>qa31.s.running);
    await id('clRoute').waitFor();
    assert.equal(await page.evaluate(()=>qa31.s.automatic),false);
    await click('quickLocate');
    await page.mouse.move(12,36);await id('notice').waitFor({state:'hidden',timeout:5500});
    assert.ok(await id('clNodeList').evaluate(e=>{
      const row=parseFloat(e.style.getPropertyValue('--row-height'));
      return Math.abs(e.scrollTop-row*Math.round(e.scrollTop/row))<1.1;
    }));
    await shot('04-active');
    await click('clRoute');await member('美国线路');await member('高级 美国 06');
    await shot('05-route');
    await page.locator('.pg-use').click();await id('clConfirm').waitFor();
    assert.equal(await count('policy'),1);
    await click('clAccept');await page.waitForFunction(()=>qa31.s.route.at(-1)==='高级 美国 06');
    await click('quickLocate');
    await page.locator('#clNodeList .cl-current').waitFor();
    assert.match(await page.locator('#clNodeList .cl-current').textContent(),/美国 06/);
    await click('refreshProfile');await id('sourceRows').waitFor();
    await page.locator('[data-origin="1"]').check();
    await shot('01-sources');await click('clAccept');
    await id('changedPolicies').waitFor();
    assert.match(await id('changedPolicies').textContent(),/内容变更 2 组/);
    assert.match(await id('changePrevious').textContent(),/美国 06/);assert.match(await id('changeNode').textContent(),/美国 03/);
    await shot('06-changes');await click('clAccept');
    await page.waitForFunction(()=>qa31.queue.some(m=>m.action==='commitChanges'));
    await click('powerToggle');await click('clAccept');await page.waitForSelector('.client-idle');
    await click('powerToggle');await id('autoPolicies').check();await click('clAccept');
    await page.waitForFunction(()=>qa31.s.automatic);
    await id('clRoute').waitFor();
    await click('clRoute');await member('均衡出口');await shot('07-automatic');
    await page.locator('.pg-use').click();await click('clAccept');
    await page.waitForFunction(()=>qa31.s.route.at(-1)==='均衡出口');
    assert.match(await id('clRoutePath').textContent(),/按连接分配/);
    await click('clRoute');await page.keyboard.press('Escape');
    await page.waitForSelector('#policyDialog',{state:'hidden'});
    await page.evaluate(()=>{
      const good={...qa31.s,sequence:99,busy:false};qa31.tell({type:'clientState',state:good});
      qa31.tell({type:'clientState',state:{...good,busy:true,sequence:98}});
    });
    assert.ok(await id('powerToggle').isEnabled());
    assert.deepEqual(errors,[]);
    console.log('Passed',theme,width+'×'+height,'provider opt-in, stale and failed previews, policy routes, update and session consent');
  }catch(e){
    console.error(errors);await page.screenshot({path:path.join(dest,width+'-failure.png')});throw e;
  }finally{await page.close()}
}
(async()=>{
  const browser=await chromium.launch({executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',headless:true});
  try{for(const tuple of [[1440,920,'midnight'],[922,560,'glacier']])await run(browser,...tuple)}
  finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
