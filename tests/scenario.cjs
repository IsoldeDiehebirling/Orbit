'use strict';
// Local fixtures for authoring, interaction tests and the release screenshots.
// A request cannot leave the test renderer. These names and readings are fictional.
const {chromium}=require('../build/qa/node_modules/playwright-core'),path=require('node:path'),fs=require('node:fs');
const {strict:assert}=require('node:assert');
const root=path.resolve(__dirname,'..'),dest=path.join(root,'build','artifacts','interaction340');
fs.mkdirSync(dest,{recursive:true});
function fixture({theme='midnight',size=40,profile=true,run=true,motion='system',seed=8,manual=false,globe=true,hostOnly=false,gate=false,parallel=false}){
  if(!globe){
    const get=HTMLCanvasElement.prototype.getContext;
    HTMLCanvasElement.prototype.getContext=function(n,...args){return n==='webgl2'?null:get.call(this,n,...args)};
  }
  localStorage.setItem('orbit.prefs.v1',JSON.stringify({theme,motion,locate:true,autoMeasure:false,animate:true}));
  const country=[['US','美国','Los Angeles',34.05,-118.24],['JP','日本','Osaka',34.69,135.5],['HK','香港','Hong Kong',22.32,114.16],['TW','台湾','Taipei',25.03,121.56],['SG','新加坡','Singapore',1.29,103.85]];
  const nums=[149,67,42,84,93];
  const rows=Array.from({length:size},(_,index)=>{
    const r=index%country.length,n=Math.floor(index/country.length)+1;
    const [code,area]=country[r];
    return {name:'[高级] '+area+' '+String(n).padStart(2,'0'),code,protocol:['ss','vless','trojan','vmess'][index%4],r,n,
      delay:nums[r]+(n-1)*7-(index===10?14:index===6?13:0),key:(index+10).toString(16).padStart(32,'0')};
  });
  const first=rows[10]||rows[0],card={id:'synth',name:'星轨 · 示例线路',remote:true,revision:1,updated:Date.now()-7200000,used:56*1073741824,total:180*1073741824,expire:Date.now()+28*86400000,
    groups:[],autoCount:0,groupCount:0,count:rows.length,regions:country.length,selected:first.name,interval:0,pins:[],pinError:''};
  const state={epoch:2,sequence:1,preferred:card.id,profiles:profile?[card]:[],running:profile&&run,mode:'global',network:{port:0,ipv6:false,dns:'system',rules:''},applied:{dns:'system'},
    busy:false,port:17897,profileId:profile&&run?card.id:'',lease:'external',testing:false,pinsSupported:true,qualityScoped:true,selected:first.name,status:run?'running':'stopped'};
  if(hostOnly)Object.assign(state,{preferred:'',profiles:[],running:false,profileId:'',selected:'',runtimeMissing:true,fault:'未安装独立内核。',status:'stopped'});
  if(gate)Object.assign(state,{preferred:'',profiles:[],running:false,profileId:'',selected:'',runtimeMissing:false,libraryClosed:true,fault:'配置库尚未打开，未检查订阅更新。',status:'stopped'});
  if(parallel)Object.assign(state,{parallel:true,lease:'parallel',port:0,preferred:'',profiles:[],running:false,profileId:'',selected:'',runtimeMissing:true,libraryClosed:false,fault:'并行只读',status:'stopped'});
  const hooks=[],queue=[];
  const send=m=>hooks.forEach(f=>f({data:structuredClone(m)}));
  const update=()=>send({type:'clientState',state:{...state,sequence:state.sequence++}});
  let gen=1;
  const actual=()=>rows.find(n=>n.name===state.selected)||rows[0];
  function snap(t=Date.now(),index=0){
    const current=actual(),geo=country[current.r];
    const data={Mode:state.mode,Node:state.selected,GlobalSelection:state.selected,Error:'',RuleSummary:'',MixedPort:state.port,
      ActiveDelay:current.delay,Tun:false,Version:'v1.19.26',Regions:country.map(([Code])=>({Code,Error:'',Nodes:rows.filter(it=>it.code===Code).map(n=>({
        Name:n.name,CanSelect:true,Selected:n.name===state.selected,At:'/Date('+t+')/',
        Delay:n.delay<=0?n.delay:n.n===8&&index===0?0:n.n===7?-1:
          (n.r===2&&n.n===1&&index%4===2)?0:Math.max(1,Math.round(n.delay+Math.sin(index*3.2+n.r)*Math.min(index,1)*(n.n===1&&n.r===2?34:n.r===1&&n.n===2?2:11)))
      }))}))};
    send({type:'snapshot',epoch:state.epoch,generation:gen,enabled:true,port:state.port,data,route:{Kind:'Other',Port:0}});
    send({type:'exit',epoch:state.epoch,generation:gen,result:{Valid:true,City:geo[2],Lat:geo[3],Lon:geo[4],Country:geo[0]}});
  }
  function probe(Status='Up'){
    send({type:'probe',epoch:state.epoch,generation:gen,probe:{Port:state.port,Status,Milliseconds:132,Detail:'匿名测试'}});
  }
  function finish(ok=true){
    const req=queue.filter(m=>m.type==='select').at(-1);
    if(ok){state.selected=card.selected=req.target;gen++;update();snap();probe()}
    send({type:'selection',epoch:state.epoch,error:ok?'':'内核尚未确认，线路未核实'});
  }
  function receive(m){
    queue.push(m);
    if(m.type==='ready'){
      update();
      if(state.running){
        send({type:'qualityKeys',epoch:state.epoch,id:card.id,entries:rows.map(({name,key})=>({name,key}))});
        const now=Date.now()-100;
        for(let i=seed-1;i>=0;i--)snap(now-i*840000,i);
        send({type:'probing',epoch:state.epoch,generation:gen});probe();
        send({type:'traffic',epoch:state.epoch,down:1500772,up:142635});
      }
    }
    if(m.type==='select'&&!manual)setTimeout(()=>finish(),180);
    if(m.type!=='client')return;
    if(m.action==='nodes'&&!window.deferNodes)send({type:'clientNodes',id:m.id,requestId:m.requestId,nodes:rows.map(({code,name,protocol})=>({code,name,protocol})),groups:[],error:''});
    if(m.action==='state')update();
    if(m.action==='openLibrary'&&state.libraryClosed&&!manual&&m.confirmed){
      Object.assign(state,{libraryClosed:false,fault:'',profiles:[card],preferred:card.id});update();
      send({type:'clientResult',action:'openLibrary',ok:true,message:'已打开本机代理库'});
    }
    if(m.action==='pin'&&!manual){
      if(m.pinned)card.pins.push(m.node);else card.pins=card.pins.filter(n=>n!==m.node);
      update();send({type:'clientResult',action:'pin',id:m.id,requestId:m.requestId,ok:true,message:m.pinned?'已固定到托盘':'已取消固定'});
    }
    if(m.action==='nodeTest'&&!manual)setTimeout(()=>send({type:'nodeTest',id:m.id,site:m.site,node:m.node,epoch:m.epoch,requestId:m.requestId,delay:81,error:''}),180);
  }
  window.chrome=window.chrome||{};
  window.chrome.webview={addEventListener:(k,f)=>hooks.push(f),postMessage:m=>receive(structuredClone(m))};
  window.sim={rows,queue,send,snap,state,card,update,finish,probe,window:(hidden,compact=false)=>send({type:'windowState',hidden,compact,lowMemory:hidden})};
}
const start=()=>chromium.launch({executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',headless:true});
async function enterProfessional(page){
  // These suites exercise the professional console and its own 3D viewer.
  // Enter it using the same menu as a desktop user. The 5.0 shell also has
  // independent regression tests that start in the new overview.
  if(await page.locator('#o5prism').isVisible()){
    const show=page.locator('#o5prism .pm-showbar');
    if(await show.isVisible())await show.click();
    await page.locator('#o5prism [data-act=extras]').click();
    await page.locator('#o5prism .pm-menu [data-act=advanced]').click();
  }
}
async function setup(browser,options={}){
  const {width=1440,height=920,reducedMotion='no-preference',theme='midnight',deviceScaleFactor=1,hasTouch=false}=options;
  const page=await browser.newPage({viewport:{width,height},deviceScaleFactor,hasTouch,locale:'zh-CN',reducedMotion,serviceWorkers:'block'});
  const issues=[];
  page.on('pageerror',e=>issues.push(e.message));page.on('console',m=>{if(m.type()==='error')issues.push(m.text())});
  page.setDefaultTimeout(8000);
  await page.route('**/*',r=>{
    const url=new URL(r.request().url());
    if(url.origin!=='https://orbit.local'||!/^\/(?:earth\/)?[a-z][a-z0-9_-]*\.(?:css|jpg|js|html)$/.test(url.pathname)){issues.push('External or unexpected resource');return r.abort()}
    return r.fulfill({path:path.join(root,url.pathname.startsWith('/earth/')?'assets':'web',url.pathname)});
  });
  await page.addInitScript(fixture,options);
  await page.goto('https://orbit.local/index.html?v=6.9.10');
  await page.waitForSelector('body.has-client');
  await enterProfessional(page);
  await page.waitForSelector('#earth[data-ready]');
  const id=n=>page.locator('#'+n),click=n=>id(n).click(),key=n=>page.keyboard.press(n);
  const shot=async name=>{
    await page.waitForFunction(()=>!document.getElementById('earth').dataset.flying);
    await page.waitForTimeout(260);
    await page.screenshot({path:path.join(dest,theme+'-'+width+'-'+name+'.png'),animations:'disabled'});
  };
  const done=async()=>{await page.close();assert.deepEqual(issues,[])};
  return {page,issues,id,click,key,shot,done};
}
module.exports={start,setup,enterProfessional,root,dest,fixture};
