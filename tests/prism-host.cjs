'use strict';
// Synthetic bridge for local UI regression only. It cannot read or write the user's settings.
const {chromium}=require('../build/qa/node_modules/playwright-core'),fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const root=path.resolve(__dirname,'..'),qa=path.join(root,'build','qa'),web=process.env.ORBIT_WEB||path.join(root,'web');
fs.mkdirSync(qa,{recursive:true});
async function launch(){return chromium.launch({headless:true,executablePath:process.env.BROWSER_EXE||'C:/Program Files/Google/Chrome/Application/chrome.exe',args:['--disable-background-networking','--disable-component-update','--no-first-run','--disable-default-apps','--no-default-browser-check','--enable-unsafe-swiftshader','--force-color-profile=srgb','--disable-features=OptimizationHints,OptimizationHintsFetching,MediaRouter,Translate','--hide-scrollbars']})}
function host(opts){
  let t=Date.now(),gen=1,hidden=false,epoch=1;
  if(opts.genesis){
    window.__orbitGenesisBoot=true;
    if(opts.genesis!=='default')localStorage.setItem('orbit.genesis.style.1',opts.genesis);
    if(opts.failedVideo)HTMLMediaElement.prototype.play=()=>Promise.reject(new Error('unsupported media'));
  }
  const raw=Date.now,base=raw();Date.now=()=>t+(opts.freeze?0:raw()-base);
  if(!opts.first)localStorage.setItem('orbit.origin.v1',JSON.stringify({name:'青岛',lon:120.384,lat:36.067}));
  localStorage.setItem('orbit.prefs.v1',JSON.stringify({locate:!opts.unlocated,autoMeasure:false,grid:false,...(opts.prefs||{})}));
  if(opts.dark||opts.details)localStorage.setItem('orbit.prism.preferences.5',JSON.stringify({theme:opts.dark?'dark':'light',details:!!opts.details}));
  const calls=[],handlers=[],send=data=>handlers.forEach(cb=>cb({data:structuredClone(data)})),protocols=['VLESS','VLESS','Trojan','VLESS','Shadowsocks','VMess','Hysteria2','TUIC'];
  const areas=[['US','美国 03','Los Angeles',34.05223,-118.24368,128],['HK','香港 01','Hong Kong',22.3,114.17,32],['JP','日本 02','Tokyo',35.68,139.74,57],['SG','新加坡 01','Singapore',1.29,103.83,74],['FR','法国 02','Paris',48.86,2.32,173],['DE','德国 03','Berlin',52.52,13.405,192],['JP','东京 07','Tokyo',35.68,139.74,65],['US','西雅图 02','Seattle',47.6,-122.3,126]];
  const names=['远程配置 1','家庭线路'],prefix='[高级] ',amount=opts.count||101,rows=[[],[]];
  for(let i=0;i<amount;i++){
    const n=i===amount-1&&i>1?0:i%areas.length,[code,baseName,city,lat,lon,delay]=areas[n];
    let name=prefix+(i<areas.length?baseName:baseName.split(' ')[0]+' '+String(i+2).padStart(2,'0'));
    if(i===amount-1&&i>1)name=rows[0][0].name;
    if(i===amount-2&&i>10)name='<img src=bad> 超长线路名称 '.repeat(5)+' 🌟';
    rows[i<Math.ceil(amount*.65)?0:1].push({name,code,protocol:protocols[n],transport:opts.transports?(i===0?'REALITY':i===amount-1?'WebSocket':''):'',available:i!==12,reason:i===12?'此协议暂不支持':'',delay:delay+i,city,lat,lon});
  }
  const profiles=rows.map((rr,i)=>({id:'qa'+i,name:names[i],revision:113+i,selected:rr[0]?.name,pins:i===0?rr.slice(0,4).map(n=>n.name):[],count:rr.length,available:rr.filter(r=>r.available).length,groups:[],groupCount:0,regions:Math.min(7,rr.length),remote:!i,interval:i?0:12,updated:t,skipped:0,autoCount:0,choices:[],used:!i?56*1073741824:0,total:!i?180*1073741824:0,expire:!i?t+28*86400000:0})).filter(p=>p.count);
  const run=opts.state==='live'||!opts.state;
  const s={epoch,sequence:1,running:run,status:run?'running':'stopped',engine:'native',mode:opts.mode||'global',port:run?17897:0,lease:opts.lease||(run?'owned':'external'),profileId:run?profiles[0].id:'',preferred:profiles[0].id,selected:run?profiles[0].selected:'',route:run?[profiles[0].selected]:[],profiles:['live','idle',undefined].includes(opts.state)?profiles:[],choices:[],
    testing:false,operation:'',busy:false,pinsSupported:true,startedAt:run?t-6138000:0,
    tun:{phase:'off',admin:false,integrated:true},network:{dns:'system',port:0,ipv6:false,rules:''},applied:{dns:'system'},
    canImportOrbit4:opts.state==='migrate',libraryClosed:opts.state==='locked',parallel:opts.state==='parallel',runtimeMissing:opts.state==='missing'};
  function update(){s.sequence++;send({type:'clientState',state:s})}
  function state(){send({type:'windowState',hidden,maximized:false,fullscreen:false,lowMemory:false,genesis:!!opts.genesis&&!opts.skipLaunch})}
  function snap(){
    if(!s.running)return;
    const rr=rows[+s.profileId.slice(-1)],r=rr.find(n=>n.name===s.selected)||rr[0],Node=r.name;
    const Regions=Array.from(new Set(rr.slice(0,8).map(r=>r.code))).map(Code=>({Code,Error:'',Nodes:rr.slice(0,8).filter(n=>n.code===Code).map(n=>({Name:n.name,Selected:n===r,Delay:n.delay,CanSelect:true,At:'/Date('+t+')/'}))}));
    const data={Node,GlobalSelection:Node,Mode:s.mode,Error:'',Version:'7.8.31',MixedPort:17897,Regions,Tun:false,ActiveDelay:r.delay};
    send({type:'snapshot',epoch:s.epoch,generation:++gen,port:17897,enabled:true,route:{Kind:'Local',Port:17897},data});
    send({type:'probe',generation:gen,probe:{Port:17897,Status:'Up',Detail:'正常',Milliseconds:100}});
    if(!opts.unlocated)send({type:'exit',generation:gen,result:{Valid:true,City:r.city,Lat:r.lat,Lon:r.lon,Country:r.code}});
  }
  const traffic=(down,up)=>send({type:'traffic',epoch:s.epoch,down,up});
  function feed(){
    for(let i=0;i<=46;i++){t+=1000;const stream=1+Math.sin(i*.69)*.27+Math.cos(i*1.58)*.24+Math.sin(i*.2)*.36;
      traffic(Math.round((i===46?12.8:stream*9)*1048576),Math.round((i===46?1.24:1.2+Math.sin(i*.81)*.36+Math.cos(i*.37)*.37)*1048576))}
  }
  function result(m){update();send({type:'clientResult',action:m.action,requestId:m.requestId,id:m.id,epoch:s.epoch,ok:true,linkRevision:m.measuredPick?s.profiles.find(p=>p.id===m.id)?.revision:undefined,message:m.action==='pick'?'已切换节点，新连接使用所选线路。':'测试成功',node:m.node,pinned:m.pinned})}
  function consume(m){
    if(m.type==='ready'){update();state();snap();if(run&&opts.traffic!==false)feed();return}
    if(m.type==='client'){
      const p=profiles.find(p=>p.id===m.id);
      if(m.action==='nodes'){send({type:'clientNodes',id:m.id,requestId:m.requestId,nodes:rows[+m.id.at(-1)].map(({name,available,reason,code,protocol,transport})=>({name,available,reason,code,protocol,transport})),groups:[],error:''});return}
      if(m.action==='state'){update();return}
      if(!opts.write)return;
      switch(m.action){
        case 'openLibrary':s.libraryClosed=false;break;
        case 'importOrbit4':s.canImportOrbit4=false;s.profiles=profiles;break;
        case 'mode':s.mode=m.mode;break;
        case 'restore':case 'recover':s.lease='external';break;
        case 'takeover':s.lease='owned';break;
        case 'start':s.epoch++;s.running=true;s.startedAt=Date.now();s.port=17897;s.selected=p.selected;s.profileId=p.id;s.route=[s.selected];s.status='running';break;
        case 'stop':s.epoch++;s.running=false;s.port=0;s.selected='';s.profileId='';s.route=[];s.status='stopped';s.lease='external';break;
        case 'pick':if(m.measuredPick)p.revision+=10;p.selected=m.node;if(s.profileId===p.id){s.selected=p.selected;s.route=[s.selected]}break;
        case 'pin':p.pins=m.pinned?[...p.pins,m.node]:p.pins.filter(n=>n!==m.node);break;
        default:return;
      }
      result(m);snap();return;
    }
    if(m.type!=='window')return;
    if(m.action==='minimize'){hidden=true;state()}
  }
  window.chrome=window.chrome||{};
  Object.defineProperty(window.chrome,'webview',{value:{addEventListener(type,cb){if(type==='message')handlers.push(cb)},postMessage(m){calls.push(structuredClone(m));queueMicrotask(()=>consume(m))}}});
  window.qa={s,calls,rows,profiles,send,state,update,feed,snap,traffic,tick(ms){t+=ms},restore(){hidden=false;state()}};
}
async function open(b,opts={}){
 const p=await b.newPage({viewport:{width:opts.width||1152,height:opts.height||712},deviceScaleFactor:opts.dpr||1,locale:'zh-CN'});
 p.setDefaultTimeout(opts.timeout||5500);
 const errors=[];p.errors=errors;
 p.on('pageerror',e=>{if(errors.length<4)console.error('JS',e.stack?.slice(0,800));errors.push(e.stack)});
 p.on('console',m=>{if(m.type()==='error'){const t=m.text().slice(0,600);if(errors.length<4)console.error(t);errors.push(t)}});
 await p.route('**/*',r=>{
   const u=new URL(r.request().url());
   if(u.origin!=='https://orbit.local'||!/^\/(?:(?:earth\/)?[a-z0-9_-]+\.(?:css|jpe?g|html|js|png|svg)|genesis\/(?:midnight|dawn|aurora)\.(?:jpg|mp4))$/.test(u.pathname)){errors.push('Unexpected URL '+u);return r.abort()}
   const file=path.join(u.pathname.startsWith('/earth/')&&!process.env.ORBIT_WEB?path.join(root,'assets'):web,u.pathname);
   if(!fs.existsSync(file)){errors.push('Missing '+file);return r.abort()}
   return r.fulfill({path:file});
 });
 await p.addInitScript(host,opts);
 await p.goto('https://orbit.local/index.html');
 await p.waitForFunction(()=>document.body.classList.contains('prism-ready')&&document.querySelector('.pm-world').dataset.ready==='1',null,{timeout:7500}).catch(()=>console.log('NO READY'));
 await p.evaluate(()=>document.fonts.ready);
 return p;
}
async function shot(p,name,wait=370){
 await p.waitForTimeout(wait);
 await p.screenshot({path:path.join(qa,name+'.png'),animations:'allow'});
}
const click=async (p,act)=>{
  const target=p.locator('#o5prism [data-act="'+act+'"]:visible').first();
  if(['smart','health','hub'].includes(act)&&!await target.isVisible()){
    const toggle=p.locator('.pm-tabs .pm-tools-trigger[aria-expanded=false]:visible');
    if(await toggle.isVisible())await toggle.click();
  }
  await target.click();
};
async function connectionOption(p,selector){
 const sheet=p.locator('dialog.pm-connect-sheet');
 if(!await sheet.isVisible())await click(p,'connectOptions');
 await sheet.waitFor();
 if(!selector)return;
 await sheet.locator(selector).click();
 await sheet.waitFor({state:'hidden'});
}
module.exports={launch,open,shot,click,connectionOption,qa,assert,fs,path};
if(require.main===module)(async()=>{
 const b=await launch();
 try{const p=await open(b,{write:true});await shot(p,'initial');
 console.log(await p.evaluate(()=>[document.body.className,document.body.dataset.prismHome,document.querySelector('.pm-world').dataset.ready,document.querySelector('.pm-node').innerText,document.querySelectorAll('.pm-favorite').length,window.qa.calls.slice(0,10).map(c=>[c.type,c.action])]));
 if(p.errors.length)throw Error('errors '+p.errors.length);
 await click(p,'theme');await shot(p,'initial-dark',760);await click(p,'theme');await p.waitForTimeout(660);
 for(const key of ['quick','cancelQuick','routes','subs','activity','settings']){await click(p,key);if(key!=='cancelQuick')await shot(p,'initial-'+key)}
 console.log('errors',p.errors.length);
 }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});

