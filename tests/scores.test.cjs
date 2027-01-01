'use strict';
// Entirely synthetic, including the native bridge, identities and request times.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const q=require('../web/quality.js');
const root=path.resolve(__dirname,'..'),dest=path.join(root,'build','day432','score');
fs.mkdirSync(dest,{recursive:true});

function regression(){
  for(const [name,value] of [
    ['美国03-0.1倍',.1],['美国 03-０．１倍',.1],['倍率：1.25',1.25],['东京 [0.8x]',.8],
    ['2×',2],['倍率 0',0],['1.5倍 1.50x',1.5],['倍率2倍',2],['0.3倍率',.3]
  ])assert.equal(q.multiplier(name),value,name);
  for(const name of [null,'美国03','20Mbps','x2','1.2.3.4','1080x720','2倍速','0.1-0.8倍',
    '1.2× 1.5倍','1e-3倍','-3倍','0.1.2倍','1111倍','5x4','1.0/1.5倍','倍率0.1-0.5',' '.repeat(257)+'2倍'])
    assert.equal(q.multiplier(name),null,name);
  const now=Date.now(),m={samples:4,ok:4,firstAt:now-500000,lastAt:now-4000,latest:60,median:65,
    mean:70,p95:100,success:100,jitter:11};
  const node={name:'示例03-0.1倍',available:true,udp:true};
  const test=(diff={},scene='quality',signals={},item=node)=>q.proxyRating(item,{...m,...diff},scene,now,signals);
  const stable=test({},'stable'),day=test();
  assert.notEqual(day.score,stable.score);
  for(const mode of Object.keys(q.scenes)){
    assert.equal(test({},mode).score,q.assess({CanSelect:true,Delay:m.latest,scoped:true,metrics:m},mode,now).score);
  }
  assert.equal(day.status,'scored');
  assert.equal(test({latest:null,success:75,ok:3}).status,'failed');
  assert.equal(test({ok:1,success:25}).status,'failed');
  assert.equal(test({samples:1,ok:1}).status,'collecting');
  assert.equal(test({lastAt:now-q.baseLifetime-1}).status,'expired');
  assert.equal(test({lastAt:now-q.baseLifetime}).status,'scored');
  assert.equal(test({lastAt:now+1}).status,'expired');
  assert.equal(test({samples:0}).status,'missing');
  assert.equal(test({latest:null}).status,'missing');
  assert.equal(test({},'quality',{paused:'尚未启用'}).score,null);
  assert.equal(test({},'meeting',{},{...node,udp:false}).status,'noUdp');
  assert.equal(test({},'quality',{},{...node,available:false}).status,'blocked');
  const baseline={site:'baseline',delay:0,at:now-1};
  assert.equal(test({},'quality',{baseline}).status,'failed');
  assert.equal(test({},'quality',{baseline:{...baseline,delay:42}}).status,'pending');
  assert.equal(test({},'quality',{baseline:{...baseline,at:now-5000}}).score,day.score);
  const ai=(delay,age)=>test({},'ai',{reading:{site:'chatgpt',delay,at:now-age}});
  assert.equal(ai(0,1).status,'failed');
  assert.equal(ai(0,q.siteLifetime).status,'scored');
  assert.equal(ai(0,-1).priority,1);
  assert.ok(q.compareProxy(ai(60,1),test({},'ai'))<0);
  const meeting=stun=>test({},'meeting',{udp:stun?{ntp:'pass',stun}:null});
  assert.ok(q.compareProxy(meeting('pass'),meeting())<0);
  assert.ok(q.compareProxy(meeting(),meeting('timeout'))<0);
  assert.equal(meeting('unavailable').priority,meeting().priority);
  assert.equal(meeting('pass').score,meeting('timeout').score);
  const pricey=test({},'quality',{},{...node,name:'贵 3x'});
  assert.ok(q.compareProxy(day,pricey,true)<0);
  assert.ok(q.compareProxy(pricey,test({latest:null,ok:3}),true)<0);
  assert.ok(q.compareProxy(pricey,test({},'quality',{},{...node,name:'无标注'}),true)<0);
}

function fixture({theme,size}){
  localStorage.setItem('orbit.prefs.v1',JSON.stringify({theme,motion:'reduce',animate:false,autoMeasure:false}));
  const listeners=[],queue=[],send=data=>listeners.forEach(f=>f({data:structuredClone(data)}));
  const labels=['美国03-0.1倍','东京 [倍率 1.5]','旧线路','未检查','失败 0.01倍','基准采样中','仅 TCP','受限'];
  const rows=Array.from({length:size},(_,i)=>({name:labels[i]||'示例线路 '+i,code:i===1?'JP':'US',
    protocol:i===0?'hysteria2':'vless',available:i!==7,udp:i!==6,reason:i===7?'测试受限':'',
    key:(i+10).toString(16).padStart(32,'0')}));
  const selected=rows[0].name,now=Date.now()-100;
  const card={id:'synthetic',name:'示例订阅',revision:1,count:size,selected,updated:now,regions:2,pins:[selected],choices:[],remote:false};
  const s={epoch:1,sequence:0,preferred:card.id,profiles:[card],profileId:card.id,running:true,
    engine:'native',version:'7.8.31',mode:'global',operation:'',lease:'owned',tun:{phase:'off',integrated:true},
    network:{dns:'system',port:0,ipv6:true,rules:''},applied:{dns:'system',ipv6:true},route:[selected],
    busy:false,testing:false,port:17897,pinsSupported:true,selectionIds:true,qualityScoped:true,status:'running',selected,
    networkRecovery:{generation:3},udpCheck:{reason:'ready',generation:3,checkedAt:now,running:false,ntp:'pass',stun:'timeout'}};
  const update=()=>{s.sequence++;send({type:'clientState',state:s})};
  const keys=()=>send({type:'qualityKeys',id:card.id,epoch:s.epoch,entries:rows.map(({name,key})=>({name,key}))});
  function sample(i){
    const t=now-i*90000;
    const Regions=['US','JP'].map(Code=>({Code,Error:'',Nodes:rows.slice(0,8).flatMap((n,j)=>{
      if(n.code!==Code)return [];
      const Delay=[70+i*3,i===2?0:120,51,-1,0,i?-1:91,140,-1][j];
      return [{Name:n.name,CanSelect:n.available,Selected:n.name===selected,At:'/Date('+(t-(j===2?960000:0))+')/',Delay}];
    })}));
    const data={Mode:'global',Node:selected,GlobalSelection:selected,ActiveDelay:70,Tun:false,MixedPort:s.port,Error:'',Regions};
    send({type:'snapshot',epoch:s.epoch,generation:1,enabled:true,port:s.port,data,route:{Kind:'Other',Port:0}});
  }
  function receive(m){
    queue.push(m);
    if(m.type==='ready'){update();keys();for(let i=3;i>=0;i--)sample(i)}
    if(m.type==='client'&&m.action==='nodes')
      send({type:'clientNodes',id:m.id,requestId:m.requestId,nodes:rows,groups:[],error:''});
    if(m.type==='client'&&m.action==='state')update();
  }
  window.chrome=window.chrome||{};
  chrome.webview={addEventListener:(k,f)=>listeners.push(f),postMessage:m=>setTimeout(()=>receive(structuredClone(m)),0)};
  window.sim={s,keys,queue,rows,update};
}

async function screen(browser,width,height,theme,size=24){
  const page=await browser.newPage({viewport:{width,height},deviceScaleFactor:1,serviceWorkers:'block'});
  const errors=[],external=[];
  page.on('pageerror',e=>{errors.push(e.message);console.error(e.message)});
  page.setDefaultTimeout(4800);
  await page.route('**/*',r=>{
    const u=new URL(r.request().url());
    if(u.origin!=='https://orbit.local'||!/^\/(earth\/)?[a-z][a-z0-9_-]*\.(css|jpg|html|js)$/.test(u.pathname)){
      external.push(u.origin);return r.abort();
    }
    const file=path.join(root,u.pathname.startsWith('/earth/')?'assets':'web',u.pathname);
    if(process.env.ORBIT_SCORE_ISOLATED==='1'&&!fs.existsSync(file)&&/^\/(readiness|live-earth|overview43)\.(js|css)$/.test(u.pathname))
      return r.fulfill({body:'',contentType:file.endsWith('.css')?'text/css':'text/javascript'});
    return r.fulfill({path:file});
  });
  const sort=mode=>page.locator('#quickSort').selectOption(mode);
  const row=name=>page.locator('#clNodeList .cl-node[data-name="'+name+'"]');
  const chip=name=>row(name).locator('button.qs-chip');
  const shot=label=>page.screenshot({path:path.join(dest,theme+'-'+label+'.png')});
  const chosen='美国03-0.1倍';
  await page.addInitScript(fixture,{theme,size});
  await page.goto('https://orbit.local/index.html');
  const reveal=page.locator('.pm-showbar');
  if(await reveal.isVisible())await reveal.click();
  await page.locator('.pm-tabs [data-act=routes]').click();
  await page.locator('.pm-filterbar [data-act=profiles]').click();
  await row(chosen).waitFor();
  assert.equal(await row(chosen).locator('span.qs-rate').textContent(),'0.1×');
  assert.equal(await page.locator('#quickSort optgroup option').count(),7);
  await sort('qs-day');
  await shot('list');
  assert.match(await chip(chosen).locator('b').textContent(),/^\d+\.\d$/);
  assert.equal(await chip('旧线路').locator('b').textContent(),'已过期');
  assert.equal(await chip('未检查').locator('b').textContent(),'待测');
  assert.equal(await chip('基准采样中').locator('b').textContent(),'积累中');
  await chip(chosen).click();
  const sheet=page.locator('#clScoreSheet[open]');
  await sheet.waitFor();
  await shot('sheet');
  assert.match(await sheet.textContent(),/共 4 次请求，0 次失败/);
  assert.match(await sheet.textContent(),/0.1×/);
  assert.equal(await sheet.locator('.qs-metric').count(),4);
  assert.equal(await sheet.evaluate(d=>d.scrollWidth>d.clientWidth+1||d.getBoundingClientRect().bottom>innerHeight),false);
  await page.keyboard.press('Escape');
  await sheet.waitFor({state:'hidden'});
  await sort('qs-cost');
  assert.equal(await page.locator('#clNodeList .cl-node').first().getAttribute('data-name'),chosen);
  await page.locator('#quickFilter').fill('失败');
  assert.equal(await chip('失败 0.01倍').locator('span').textContent(),'未通过');
  await page.locator('#quickFilter').fill('');
  await page.locator('#quickRegion').selectOption('JP');
  await page.locator('#clNodeList .cl-node[data-name="东京 [倍率 1.5]"] button.qs-chip').click();
  assert.match(await sheet.textContent(),/共 4 次请求，1 次失败/);
  await sheet.locator('.qs-close').click();
  await page.locator('#quickRegion').selectOption('');
  await sort('qs-voice');
  await page.locator('#quickFilter').fill('仅 TCP');
  assert.equal(await chip('仅 TCP').locator('b').textContent(),'无 UDP');
  await page.locator('#quickFilter').fill('');
  await chip(chosen).focus();await page.keyboard.press('Enter');
  assert.match(await sheet.textContent(),/NTP 通过 · STUN 超时/);
  await page.evaluate(()=>{sim.s.networkRecovery.generation++;sim.update()});
  await page.waitForFunction(()=>document.querySelector('#clScoreSheet')?.textContent.includes('暂无近期实测'));
  for(const patch of [{checkedAt:0},{checkedAt:Date.now()-600000},{checkedAt:Date.now()+10000},{running:true},{reason:'idle'},{generation:null}]){
    await page.evaluate(patch=>{
      Object.assign(sim.s.udpCheck,{generation:4,reason:'ready',running:false,checkedAt:Date.now()},patch);sim.update();
    },patch);
    assert.match(await sheet.textContent(),/暂无近期实测/);
  }
  await page.evaluate(()=>{Object.assign(sim.s.udpCheck,{generation:4,stun:'pass'});sim.update()});
  await page.waitForFunction(()=>document.querySelector('#clScoreSheet')?.textContent.includes('NTP 和 STUN 均通过'));
  await page.evaluate(()=>{sim.s.uncertain=true;sim.update()});
  await sheet.waitFor({state:'hidden'});
  assert.equal(await chip(chosen).locator('b').textContent(),'已暂停');
  await page.evaluate(()=>{sim.s.uncertain=false;sim.update()});
  assert.match(await chip(chosen).locator('b').textContent(),/^\d+\.\d$/);
  await page.evaluate(()=>{sim.rows[0].key='f'.repeat(32);sim.keys()});
  await page.waitForFunction(name=>document.querySelector('[data-name="'+name+'"] .qs-chip b')?.textContent==='待测',chosen);
  await sort('source');
  assert.equal(await page.locator('button.qs-chip').count(),0);
  assert.equal(await page.evaluate(()=>sim.queue.filter(m=>m.type==='select'||m.type==='client'&&!['state','nodes'].includes(m.action)).map(m=>m.action||m.type).join()),'');
  assert.deepEqual(external,[]);assert.deepEqual(errors,[]);
  await page.close();
  console.log(theme,width,height,size,'synthetic nodes passed');
}

(async()=>{
  regression();
  const browser=await chromium.launch({executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',headless:true,
    args:['--disable-background-networking','--disable-component-update']});
  try{
    for(const view of [[1280,844,'midnight',2048],[922,560,'glacier'],[768,470,'tactical']])await screen(browser,...view);
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
