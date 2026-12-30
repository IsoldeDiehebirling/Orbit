'use strict';
// Compact integration checks. All host messages and virtual-host resources are synthetic or local.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {chromium}=require('../../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'../..'),out=path.join(root,'build','miniQA'),legacy=process.argv.includes('--snapshot');
const web=legacy?path.join(out,'web'):path.join(root,'web');
const errors=[],events=[];
function host(){
  localStorage.setItem('orbit.prefs.v1',JSON.stringify({locate:true,autoMeasure:false}));
  let compact=false,pinned=false,hidden=false,time=Date.now(),generation=0;
  Date.now=()=>time;
  const calls=[],handlers=[];
  function send(data){handlers.forEach(cb=>cb({data:structuredClone(data)}))}
  const routes=[['US','[高级] 美国 03','Los Angeles',34.05223,-118.24368],['JP','[高级] 日本 02','Tokyo',35.68,139.74]];
  const profile={id:'widget',name:'窗口测试',revision:1,selected:routes[0][1],pins:[],count:2,available:2,groups:[],groupCount:0,
    regions:2,remote:false,updated:time,skipped:0,autoCount:0,choices:[]};
  const client={epoch:1,sequence:0,running:true,status:'running',engine:'native',mode:'global',port:17897,lease:'owned',
    profileId:profile.id,preferred:profile.id,selected:profile.selected,route:[profile.selected],profiles:[profile],choices:[],
    testing:false,operation:'',busy:false,pinsSupported:true,startedAt:time-100000,
    tun:{phase:'off',admin:false,integrated:true},network:{dns:'system',port:0,ipv6:false,rules:''},applied:{dns:'system'}};
  function update(){client.sequence++;send({type:'clientState',state:client})}
  function stop(){Object.assign(client,{epoch:2,status:'stopped',running:false,port:0,profileId:'',selected:'',route:[],lease:'off'});update()}
  function state(){
    send({type:'windowState',compact,pinned,hidden,maximized:false,fullscreen:false,lowMemory:true});
  }
  function snapshot(index=0,lag=128){
    const [Country,Node,City,Lat,Lon]=routes[index],Regions=routes.map(([Code,Name],i)=>({Code,Error:'',Nodes:[{Name,Delay:lag,Selected:i===index,CanSelect:true,At:'/Date('+time+')/'}]}));
    profile.selected=client.selected=Node;client.route=[Node];update();
    send({type:'snapshot',epoch:client.epoch,generation:++generation,port:17897,enabled:true,route:{Kind:'Local',Port:17897},data:{Node,GlobalSelection:Node,Mode:'global',Error:'',Version:'5.2',MixedPort:17897,Regions,Tun:false,ActiveDelay:lag}});
    send({type:'probe',generation,probe:{Port:17897,Status:'Up',Detail:'正常',Milliseconds:100}});
    send({type:'exit',generation,result:{Valid:true,City,Lat,Lon,Country}});
  }
  function traffic(down,up){send({type:'traffic',epoch:client.epoch,down,up})}
  function consume(msg){
    if(msg.type==='ready'){snapshot();traffic(131072,1048576)}
    if(msg.type==='client'&&msg.action==='nodes')send({type:'clientNodes',id:msg.id,requestId:msg.requestId,nodes:routes.map(([code,name])=>({code,name,available:true,protocol:'vless'})),groups:[],error:''});
    if(msg.type!=='window')return;
    if(msg.action==='compact'||msg.action==='compactKey'){compact=!compact;pinned=false}
    if(msg.action==='pin'&&compact)pinned=!pinned;
    if(msg.action==='minimize'){hidden=true}
    if(['compact','compactKey','pin','minimize'].includes(msg.action))state();
  }
  window.chrome=window.chrome||{};
  Object.defineProperty(window.chrome,'webview',{value:{addEventListener(type,cb){if(type==='message')handlers.push(cb)},postMessage(msg){calls.push(msg);queueMicrotask(()=>consume(msg))}}});
  window.mockMini={calls,tick:ms=>time+=ms,send,state,snapshot,traffic,stop,show:()=>{hidden=false;state()}};
}
(async()=>{
 fs.mkdirSync(out,{recursive:true});
 const b=await chromium.launch({headless:true,executablePath:process.env.BROWSER_EXE||'C:/Program Files/Google/Chrome/Application/chrome.exe',args:['--disable-background-networking','--disable-component-update','--disable-default-apps','--no-first-run','--no-default-browser-check','--enable-unsafe-swiftshader','--force-color-profile=srgb']});
 try{
 const p=await b.newPage({viewport:{width:1152,height:712},deviceScaleFactor:1.5,locale:'zh-CN'});
 p.setDefaultTimeout(5500);
 p.on('pageerror',e=>errors.push(e.stack));
 p.on('console',m=>{if(m.type()==='error')errors.push(m.text().slice(0,300))});
 await p.route('**/*',r=>{
   const u=new URL(r.request().url());
   if(u.origin!=='https://orbit.local'||!/^\/(earth\/)?[a-z0-9_-]+\.(css|jpe?g|html|js|png|svg)$/.test(u.pathname)){errors.push('Unexpected URL '+u);return r.abort()}
   let file=path.join(u.pathname.startsWith('/earth/')?path.join(root,'assets'):web,u.pathname);
   if(legacy&&u.pathname==='/index.html'){
     const body=fs.readFileSync(file,'utf8').replace('</head>','<link rel="stylesheet" href="prism-mini.css"></head>').replace('<script src="ui.js','<script src="prism-art.js"></script><script src="ui.js');
     return r.fulfill({contentType:'text/html; charset=utf-8',body});
   }
   if(!fs.existsSync(file)){errors.push('Missing '+file);return r.abort()}
   return r.fulfill({path:file});
 });
 await p.addInitScript(host);
 await p.goto('https://orbit.local/index.html');
 const item=id=>p.locator('#'+id),value=async id=>(await item(id).textContent()).trim(),expect=async (id,t)=>assert.equal(await value(id),t,id);
 await p.waitForFunction(()=>document.getElementById('nodeTitle').textContent==='美国 03');
 if(legacy)await p.evaluate(()=>{document.body.classList.add('prism-ready');document.body.dataset.prismTheme='light'});
 const enter=async()=>{
   await p.keyboard.press('Control+m');await item('mini').waitFor({state:'visible'});await p.setViewportSize({width:408,height:176});
   await p.evaluate(()=>document.fonts.ready);await p.waitForTimeout(125);
   assert.ok(await item('shell').isHidden(),'advanced tools hidden in compact');
   assert.ok(await p.evaluate(()=>document.body.classList.contains('prism-ready')&&!!document.querySelector('#mini [data-prism-logo]')),'compact artwork loaded');
   assert.ok(await item('miniPin').isVisible(),'pin visible');
   assert.equal(await item('miniPin').getAttribute('aria-pressed'),'false','pin off on entry');
 };
 await enter();events.push('Ctrl+M');
 assert.equal(await p.evaluate(()=>document.activeElement.id),'mini');
 await expect('miniNode','美国 03');await expect('miniFrom','上海 · 示例');await expect('miniTo','约在洛杉矶');
 await expect('miniDown','128.0KB/s');await expect('miniUp','1.00MB/s');await expect('miniLatency','128ms');
 await item('miniPin').click();assert.equal(await item('miniPin').getAttribute('aria-pressed'),'true');
 await item('miniPin').press('Enter');assert.equal(await item('miniPin').getAttribute('aria-pressed'),'false');events.push('pin toggles');
 const draw=()=>p.evaluate(()=>{const el=document.querySelector('#miniDown canvas');return el.toDataURL()});
 await p.evaluate(()=>{for(let i=0;i<30;i++){mockMini.tick(1000);mockMini.traffic((9+3*Math.sin(.71*i)+2*Math.cos(2*i))*1048576,(1.2+.4*Math.sin(.62*i)+.19*Math.cos(2.31*i))*1048576)}});
 const first=await draw();
 await p.screenshot({path:path.join(out,(legacy?'snapshot':'v5')+'-live.png'),animations:'disabled'});
 await p.locator('#mini [data-win=minimize]').click();
 await p.evaluate(()=>{mockMini.tick(1000);mockMini.snapshot(1,44);mockMini.traffic(1048576*3,11264)});
 await expect('miniNode','美国 03');
 await p.evaluate(()=>mockMini.show());await expect('miniNode','日本 02');await expect('miniTo','约在东京');
 await expect('miniDown','3.00MB/s');await expect('miniUp','11.00KB/s');await expect('miniLatency','44ms');
 assert.notEqual(await draw(),first);events.push('minimize, hidden traffic, resume');
 await p.evaluate(()=>{mockMini.tick(2300);mockMini.state()});
 await expect('miniDown','—');await expect('miniUp','—');
 await p.evaluate(()=>{mockMini.tick(-3000);mockMini.state()});
 await expect('miniDown','—');await expect('miniUp','—');events.push('stale and backward-clock safeguards');
 await p.evaluate(()=>{mockMini.snapshot(0,0);mockMini.traffic(0,0)});
 await expect('miniLatency','未测通');await expect('miniDown','0.00KB/s');await expect('miniUp','0.00KB/s');
 await p.keyboard.press('Escape');await item('mini').waitFor({state:'hidden'});await p.setViewportSize({width:1152,height:712});events.push('Esc');
 await enter();await item('miniRestore').click();await item('mini').waitFor({state:'hidden'});await p.setViewportSize({width:1152,height:712});events.push('restore');
 await enter();await p.evaluate(()=>{mockMini.stop();mockMini.send({type:'traffic',epoch:1,down:131072,up:1048576})});
 await p.waitForFunction(()=>document.getElementById('miniNode').textContent==='内核已停止');
 await expect('miniDown','—');await expect('miniUp','—');await expect('miniLatency','暂无延迟');events.push('stop, stale-session traffic ignored');
 await p.locator('#mini [data-win=close]').click();
 const calls=await p.evaluate(()=>mockMini.calls.filter(m=>m.type==='window').map(m=>m.action));
 assert.ok(calls.includes('close'));events.push('close sent to mock');
 assert.deepEqual(errors,[]);
 }finally{
   console.log(JSON.stringify({legacy,events,errors},null,2));
   fs.writeFileSync(path.join(out,(legacy?'snapshot':'v5')+'-bridge.json'),JSON.stringify({legacy,events,errors},null,2));
   await b.close();
 }
})().catch(e=>{console.error(e);process.exitCode=1});

