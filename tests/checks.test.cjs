'use strict';
const {enterProfessional}=require('./scenario.cjs');
// Isolated Chromium, intercepted local assets and a fully in-memory WebView2 bridge.
// No native host, operating-system proxy, external sites or real node changes.
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'), out=path.join(root,'build','checksqa');
const first='[高级] 美国 03',backup='[高级] 日本 01',other='[高级] 香港 01';
const custom='orbit-private-qa.example.org';
const file='https://orbit.local/index.html?v=7.8.32';
const errors=[],blocked=[];
fs.mkdirSync(out,{recursive:true});

function bridge(){
  const handlers=[],messages=[];
  const send=m=>handlers.forEach(f=>f({data:structuredClone(m)}));
  let gen=0;
  function snapshot({name='[高级] 美国 03',mode='global',kind='Local',port=7897,tun=false,
    global=name,error='',lost='',same=false,empty=false}={}){
    if(!same)gen++;
    const pairs=[['HK','香港'],['JP','日本'],['SG','新加坡'],['TW','台湾'],['US','美国']];
    const groups=pairs.map(([Code,cn],i)=>({
      Code,Error:'',Nodes:[0,1,2,3].map(j=>{
        const Name=(j<3?'[高级] ':'[基础] ')+cn+' 0'+(j===3?1:j+1);
        return {Name,CanSelect:!error&&j!==1,Selected:!error&&mode==='global'&&Name===name,
          Delay:empty||Name===lost?0:j===3?-1:i*32+45+j*7,At:Date.now()};
      })
    }));
    const data={Node:mode==='global'&&!error?name:'',GlobalSelection:global,Mode:mode,Error:error,
      Version:'v1.19',MixedPort:error?0:7897,Tun:tun,Regions:error?[]:groups,ActiveDelay:185};
    send({type:'snapshot',data,port:7897,generation:gen,enabled:false,route:{Kind:kind,Port:port}});
  }
  window.chrome=window.chrome||{};
  Object.defineProperty(window.chrome,'webview',{value:{
    addEventListener:(name,cb)=>{if(name==='message')handlers.push(cb)},
    postMessage:msg=>{messages.push(structuredClone(msg));if(msg.type==='ready')queueMicrotask(()=>snapshot())}
  }});
  window.qa={messages,send,snapshot,get gen(){return gen},
    probes(list,port=7897,generation=gen){
      for(const Status of list)send({type:'probe',generation,probe:{Port:port,Status,Milliseconds:53,Detail:Status}});
    }
  };
  // Rendering the static map suffices for these tests, including on machines without a GPU.
  const get=HTMLCanvasElement.prototype.getContext;
  HTMLCanvasElement.prototype.getContext=function(type,...rest){return type==='webgl2'?null:get.call(this,type,...rest)};
}

async function tests(browser,w,h){
  const context=await browser.newContext({viewport:{width:w,height:h},offline:true,serviceWorkers:'block'});
  await context.route('**/*',route=>{
    const req=route.request(),u=new URL(req.url());
    if(req.method()!=='GET'||u.origin!=='https://orbit.local'||!/^\/(earth\/)?[a-z][a-z0-9_-]*\.(css|html|js|jpg)$/.test(u.pathname)){
      blocked.push(u.pathname);return route.abort();
    }
    return route.fulfill({path:path.join(root,u.pathname.startsWith('/earth/')?'assets':'web',u.pathname)});
  });
  await context.addInitScript(bridge);
  const p=await context.newPage();
  p.setDefaultTimeout(4500);
  p.on('pageerror',e=>errors.push(e.message));
  p.on('console',m=>{if(m.type()==='error')errors.push(m.text())});
  const id=n=>p.locator('#'+n),text=async n=>(await id(n).textContent()).trim();
  const click=n=>id(n).click();
  const send=m=>p.evaluate(m=>window.qa.send(m),m);
  const gen=()=>p.evaluate(()=>window.qa.gen);
  const snapshot=opts=>p.evaluate(opts=>window.qa.snapshot(opts),opts);
  const probes=(list,port,generation)=>p.evaluate(a=>window.qa.probes(...a),[list,port,generation]);
  const messages=type=>p.evaluate(type=>window.qa.messages.filter(m=>m.type===type),type);
  const alerts=async()=> (await messages('window')).filter(m=>m.action==='alert');
  const modal=()=>id('confirmAction').isVisible();
  const plan=(enabled,target=backup)=>send({type:'failover',enabled,previous:enabled?first:'',
    target:enabled?target:'',threshold:2,attempting:false,text:enabled?'已启用一次故障转移':'已解除故障转移'});
  const result=async(id,Code,Status,generation,Detail='')=>send({type:'service',
    generation:generation??await gen(),id,result:{Id:id,Status,Code,Detail,Milliseconds:173}});
  const shot=async label=>{
    await p.screenshot({path:path.join(out,w+'-'+label+'.png'),animations:'disabled'});
    const issues=await p.evaluate(()=>[...document.querySelectorAll(
      '#drawer,#confirmAction,#servicesPage,#alertsPage,.site-check,.inline-actions,.domain-field,.safe-card,.service-summary,#backupTarget,#enableFailover')]
      .filter(e=>e.clientWidth>0&&e.scrollWidth>e.clientWidth+3).map(e=>[e.id||e.className,e.scrollWidth-e.clientWidth]));
    assert.deepEqual(issues,[],label+' overflow');
  };
  const privacy=async ()=>{
    const state=await p.evaluate(()=>{
      window.dispatchEvent(new Event('pagehide'));
      const buckets=Object.keys(localStorage).filter(k=>k.startsWith('orbit.history.v2.hour.'));
      return {saved:JSON.stringify([localStorage,sessionStorage,history.state]),buckets:buckets.length,
        events:buckets.flatMap(k=>JSON.parse(localStorage.getItem(k))[3])};
    });
    assert.ok(state.buckets>0,'history actually persisted');
    assert.ok(!state.saved.toLowerCase().includes('orbit-private-qa'),'custom sites are not stored');
    return state.events;
  };
  try{
    await p.goto(file);await enterProfessional(p);
    await p.waitForFunction(()=>document.querySelector('#nodeTitle')?.textContent==='美国 03');
    assert.equal(await p.evaluate(()=>navigator.onLine),false);
    assert.deepEqual(await messages('service'),[]);
    assert.deepEqual(await messages('select'),[]);
    assert.deepEqual(await messages('failover'),[]);
    await probes(['Up']);
    await click('serviceOpen');
    assert.equal(await text('drawerTitle'),'服务检测');
    assert.equal(await p.locator('.site-check').count(),6);
    assert.match(await text('serviceNode'),/美国 03/);
    await snapshot({mode:'rule'});assert.equal(await p.locator('[data-site]:enabled').count(),0);
    await snapshot({name:first});assert.equal(await p.locator('[data-site]:enabled').count(),6);
    assert.ok(await id('customCheck').isDisabled());
    const input=id('customDomain');
    for(const host of ['https://example.org','192.0.2.1','localhost','host.internal','host.lan',
      'test.example.org:443','test.example.org/path','abc@site.org','gate.local','foo.test','站点.com','xn--foo.com',
      'localhost.direct','preview.nip.io','dev.sslip.io','ip.localtest.me','127-0-0-1.example.org','127.0.0.1.example.org']){
      await input.fill(host);await click('customCheck');
      assert.ok(!await modal(),'invalid host: '+host);
      assert.match(await text('customResult'),/请填写|请输入/);
    }
    assert.deepEqual(await messages('service'),[]);
    const longHost=['a'.repeat(63),'b'.repeat(63),'c'.repeat(63),'d'.repeat(61)].join('.');
    await input.fill(longHost);await click('customCheck');
    assert.ok((await text('confirmBody')).includes(longHost));
    await shot('long-domain');await click('denyAction');
    await input.fill(custom.toUpperCase());await input.press('Enter');
    assert.ok(await modal());assert.ok((await text('confirmBody')).includes('https://'+custom+'/'));
    assert.match(await text('confirmBody'),/HEAD/);
    assert.equal(await p.evaluate(()=>document.activeElement.id),'denyAction');
    await shot('confirm-site');
    await p.keyboard.press('Escape');await id('confirmAction').waitFor({state:'hidden'});
    assert.ok(await id('servicesPage').isVisible());
    await click('customCheck');await click('denyAction');assert.deepEqual(await messages('service'),[]);
    await click('customCheck');await snapshot({name:other});
    assert.ok(!await modal());assert.equal(await input.inputValue(),'');
    assert.deepEqual(await messages('service'),[]);
    await input.fill(custom);await click('customCheck');await click('acceptAction');
    const body={type:'service',generation:await gen(),id:'custom',domain:custom,confirmed:true};
    assert.deepEqual(await messages('service'),[body]);
    assert.ok(await input.isDisabled());
    assert.equal(await p.locator('[data-site]:enabled').count(),0);
    await result('custom',200,'Up',body.generation-1);await result('github',200,'Up');
    assert.match(await text('customResult'),/等待响应/);
    await send({type:'service',generation:body.generation,id:'custom',error:'请求已取消'});
    assert.match(await text('customResult'),/请求已取消/);
    assert.ok(!await modal()&&await input.isEnabled());
    await click('customCheck');assert.ok(await modal());assert.equal((await messages('service')).length,1);
    await click('acceptAction');await result('custom',403,'Response');
    assert.equal(await text('customResult'),'HTTP 403 · 173 ms');
    assert.ok(await id('customCheck').isDisabled());
    assert.deepEqual(await messages('service'),[body,body]);
    await privacy();
    const fixtures=[['chatgpt',401,'Response'],['openai',403,'Response'],['google',204,'Up'],
      ['youtube',0,'Down'],['gemini',302,'Response'],['github',0,'Unknown']];
    for(const [site,status,kind] of fixtures){
      const button=p.locator('[data-site="'+site+'"]');
      await button.click();
      assert.deepEqual((await messages('service')).at(-1),{type:'service',id:site,generation:body.generation,domain:'',confirmed:false});
      assert.equal(await p.locator('[data-site]:enabled').count(),0);
      await result(site,status,kind,body.generation,status?'已收到 HTTP '+status:'请求超时');
      const answer=button.locator('..').locator('.site-answer');
      assert.equal(await answer.textContent(),(status?'HTTP '+status:'请求超时')+' · 173 ms');
      assert.match(await answer.getAttribute('class'),new RegExp(kind==='Up'?'green':kind==='Down'?'red':'amber'));
      assert.ok(await button.isDisabled());
    }
    assert.equal((await messages('service')).length,8);
    await shot('services');
    await input.fill('other.example.org');
    assert.equal(await id('customResult').getAttribute('title'),'');
    assert.ok(!(await text('customResult')).includes('403'));
    await snapshot({mode:'rule'});
    assert.equal(await input.inputValue(),'');
    assert.equal(await p.locator('[data-site]:enabled').count(),0);
    assert.equal(await p.locator('.site-check .site-answer').first().textContent(),'未检测');
    await result('chatgpt',200,'Up',body.generation);
    assert.equal(await p.locator('.site-check .site-answer').first().textContent(),'未检测');
    await snapshot({name:first});await click('dismiss');await click('logNav');
    assert.ok(!(await text('logPage')).toLowerCase().includes(custom));
    await click('dismiss');await privacy();
    console.log(w,'Service checks, confirmations, cancellation, result isolation and privacy OK');

    await click('options');await click('settingsAlerts');
    assert.equal(await text('failState'),'未开启');
    assert.ok(await id('failBadge').isHidden());
    assert.ok(await id('enableFailover').isDisabled());
    assert.equal(await id('failThreshold').inputValue(),'3');
    assert.ok(!await id('desktopNotify').isChecked());
    await id('failThreshold').selectOption('2');await id('desktopNotify').check();
    const options=await id('backupTarget').locator('option').evaluateAll(rows=>rows.map(row=>row.value));
    assert.equal(options[0],'');assert.equal(options[1],other);
    assert.ok(options.includes(backup)&&!options.includes(first));
    assert.ok(!options.includes('[基础] 日本 01')&&!options.includes('[高级] 日本 02'));
    await probes(['Down','Down'],7899);
    await probes(['Down','Down'],7897,(await gen())-1);
    await probes(['Down','Unknown','Down','Idle','Down']);
    assert.deepEqual(await alerts(),[]);
    await probes(['Down','Down','Down']);
    assert.deepEqual(await alerts(),[{type:'window',action:'alert',kind:'offline'}]);
    assert.match(await text('notice'),/连续 2 次/);
    await probes(['Up','Up']);
    assert.deepEqual((await alerts()).map(m=>m.kind),['offline','recovered']);
    assert.match(await text('notice'),/已有一个检测网站可以打开/);
    assert.deepEqual(await messages('select'),[]);
    assert.deepEqual(await messages('failover'),[]);
    await id('desktopNotify').uncheck();await probes(['Down','Down','Up']);
    assert.equal((await alerts()).length,2);
    await id('desktopNotify').check();
    await id('inAppNotify').uncheck();
    const beforeNotice=await text('notice');
    await probes(['Down','Down']);assert.equal(await text('notice'),beforeNotice);
    await probes(['Up']);assert.deepEqual((await alerts()).slice(-2).map(m=>m.kind),['offline','recovered']);
    await id('inAppNotify').check();
    const choose=async target=>{await id('backupTarget').selectOption(target);await click('enableFailover')};
    await choose(backup);
    assert.ok(await modal());
    const info=await text('confirmBody');
    assert.match(info,/美国 03/);assert.match(info,/日本 01/);assert.match(info,/2 次/);
    await shot('confirm-failover');
    await click('denyAction');assert.deepEqual(await messages('failover'),[]);
    await choose(backup);await snapshot({name:first,lost:backup,same:true});
    if(await modal())await click('acceptAction');
    assert.deepEqual(await messages('failover'),[],'stale candidate cannot be armed');
    await snapshot({name:first,same:true});
    const arm=async ()=>{
      await choose(backup);await click('acceptAction');
      assert.deepEqual((await messages('failover')).at(-1),{type:'failover',enabled:true,generation:await gen(),
        previous:first,target:backup,threshold:2});
      assert.ok(await id('enableFailover').isDisabled());
      await plan(true);assert.equal(await text('failState'),'已启用');
      assert.ok(await id('backupTarget').isDisabled()&&await id('failThreshold').isDisabled());
      assert.ok(await id('failBadge').isVisible());
    };
    await arm();await shot('armed');await click('dismiss');await click('failBadge');
    assert.ok(await id('alertsPage').isVisible());
    await click('enableFailover');
    assert.deepEqual((await messages('failover')).at(-1),{type:'failover',enabled:false});
    await plan(false);assert.equal(await text('failState'),'未开启');
    assert.ok(await id('failBadge').isHidden()&&await id('failThreshold').isEnabled());
    await choose(backup);await snapshot({name:other});
    assert.ok(!await modal()&&await id('failBadge').isHidden());
    assert.equal(await id('backupTarget').inputValue(),'');
    assert.equal((await messages('failover')).length,2);
    for(const opts of [{mode:'rule'},{mode:'direct'},{error:'控制器离线'},{kind:'Off',port:0},{port:7899},{global:'US'}]){
      await snapshot(opts);assert.ok(await id('backupTarget').isDisabled(),JSON.stringify(opts));
      assert.ok(await id('enableFailover').isDisabled());
    }
    await snapshot({port:0,kind:'Off',tun:true});assert.ok(await id('backupTarget').isEnabled());
    await snapshot({empty:true});assert.ok(await id('enableFailover').isDisabled());
    await snapshot({name:first});await arm();
    await probes(['Down','Down','Down']);
    assert.equal((await alerts()).at(-1).kind,'offline');
    assert.deepEqual(await messages('select'),[],'only host is authorized to execute failover');
    await send({type:'failover',enabled:false,attempting:true,target:'',text:'正在核对备用节点'});
    await snapshot({name:backup});await send({type:'selection',automatic:true,error:''});
    assert.ok(await id('failBadge').isHidden());assert.equal(await text('failState'),'未开启');
    assert.equal((await alerts()).at(-1).kind,'changed');assert.equal(await text('nodeTitle'),'日本 01');
    await probes(['Down','Down','Up']);
    assert.equal((await messages('failover')).length,3,'one-shot authorization was not reissued');
    assert.ok((await privacy()).some(row=>row[1]===backup&&row[2]==='自动切换'));
    await click('dismiss');await click('pickNode');
    const candidate=name=>p.locator('.node-row[data-name="'+name+'"]');
    await candidate(other).click();assert.ok(await id('applyNode').isEnabled());
    await snapshot({name:first});assert.ok(await id('applyNode').isDisabled());
    assert.deepEqual(await messages('select'),[]);
    await candidate(other).click();await snapshot({name:first,port:8888});
    assert.ok(await id('applyNode').isDisabled(),'port change invalidates an existing candidate');
    await snapshot({name:first});
    const manualGeneration=await gen();
    await candidate(other).click();await click('applyNode');
    assert.deepEqual(await messages('select'),[{type:'select',target:other,previous:first,generation:manualGeneration}]);
    await snapshot({name:other});await send({type:'selection',error:''});
    assert.equal(await text('nodeTitle'),'香港 01');assert.ok(await id('drawer').isHidden());
    assert.ok((await privacy()).some(row=>row[1]===other&&row[2]==='手动切换'));
    await click('pickNode');await click('nodesFailover');
    await snapshot({name:first});await arm();await snapshot({name:other});
    assert.ok(await id('failBadge').isHidden());assert.equal(await text('failState'),'未开启');
    assert.ok(await id('failThreshold').isEnabled()&&await id('enableFailover').isDisabled());
    assert.equal(await id('backupTarget').inputValue(),'');
    await snapshot({name:first});await arm();
    await probes(['Down','Down']);await send({type:'failover',enabled:false,attempting:true});
    await send({type:'selection',automatic:true,error:'未能核对切换结果'});
    assert.equal((await alerts()).at(-1).kind,'failed');
    assert.ok(await id('failBadge').isHidden()&&await id('failThreshold').isEnabled());
    assert.equal(await text('nodeTitle'),'美国 03');
    assert.deepEqual(await messages('select'),[{type:'select',target:other,previous:first,generation:manualGeneration}]);
    await click('dismiss');await click('logNav');
    assert.ok(!(await text('logPage')).toLowerCase().includes(custom));await privacy();
    await p.reload();await enterProfessional(p);await p.waitForFunction(()=>document.querySelector('#nodeTitle')?.textContent==='美国 03');
    await click('options');await click('settingsAlerts');
    assert.equal(await text('failState'),'未开启');
    assert.ok(await id('enableFailover').isDisabled()&&await id('failBadge').isHidden());
    assert.equal(await id('failThreshold').inputValue(),'2');
    assert.deepEqual(await messages('failover'),[]);assert.deepEqual(await messages('service'),[]);
    await click('dismiss');await click('options');await click('settingsServices');
    await input.fill(custom);await click('customCheck');await click('acceptAction');
    const inFlight=await gen();
    assert.deepEqual(await messages('service'),[{...body,generation:inFlight}]);
    await snapshot({name:backup});
    assert.equal(await input.inputValue(),'');assert.ok(await input.isEnabled());
    await result('custom',200,'Up',inFlight);
    assert.ok(!(await text('customResult')).includes('200'));
    await click('dismiss');await click('channelDetail');await click('checkServices');
    assert.match(await text('serviceNode'),/日本 01/);
    await privacy();
    console.log(w,'Alerts, threshold, one-shot arm/disarm, resets, selection and switch history OK');
  }catch(error){
    await p.screenshot({path:path.join(out,w+'-failure.png'),animations:'disabled'}).catch(()=>{});
    console.error('Browser errors',errors,'unexpected URLs',blocked);
    throw error;
  }finally{await context.close()}
}
(async()=>{
  const browser=await chromium.launch({executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',
    headless:true,args:['--disable-background-networking','--disable-component-update','--no-proxy-server','--host-resolver-rules=MAP * ~NOTFOUND']});
  try{
    for(const [width,height] of [[1272,836],[922,662]])await tests(browser,width,height);
    assert.deepEqual(errors,[]);assert.deepEqual(blocked,[]);
    console.log('WebView2 simulation passed without remote requests');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
