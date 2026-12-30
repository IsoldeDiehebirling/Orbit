'use strict';
// Exercise the web renderer under an offline, synthetic origin. No native bridge.
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'),origin='https://orbit-duet.invalid';
const read=name=>fs.readFileSync(path.join(root,'web',name),'utf8');
const index=read('index.html');
const earth=index.slice(index.indexOf('<div id="earth"'),index.indexOf('<div class="crosshair">'));
assert(earth.includes('class="mover"')&&earth.includes('class="start-mark pin"'));
const html=`<!doctype html><meta charset="utf-8"><html lang="zh-CN">
<meta http-equiv="Content-Security-Policy" content="default-src 'self'; connect-src 'none'; style-src 'self' 'unsafe-inline'">
<link rel="stylesheet" href="style.css"><link rel="stylesheet" href="panels.css">
<link rel="stylesheet" href="client.css"><link rel="stylesheet" href="duet.css">
<label hidden><input id="grid"></label><label hidden><input id="clouds"></label>
<div id="sky" style="height:415px;width:970px">${earth}<div class="crosshair"></div></div></div>
<div id="linkSpace" style="position:relative;width:660px;height:500px;overflow:hidden"></div>
<script src="geo.js"></script><script src="cities.js"></script>
<script src="render.js"></script><script src="duet.js"></script><script src="earth.js"></script>`;
function math(){
  const Geo=require('../web/geo.js');
  const Duet=vm.runInNewContext(read('duet.js')+'\nOrbitDuet',{Geo});
  let seed=930166;
  const random=()=>((seed=Math.imul(1664525,seed)+1013904223>>>0)/4294967296);
  const point=()=>({lat:180*random()-90,lon:360*random()-180});
  const antipode=p=>({lat:-p.lat,lon:Geo.wrap(p.lon+180)});
  const clipped=(p,v,w,h)=>!p.visible||p.x<=0||p.x>=w||p.y<=0||p.y>=h;
  const verify=(v,label)=>{
    for(const k of ['front','up','right']){
      const n=Geo.norm(v[k]);assert(Math.abs(n-1)<1e-7,label+' unit '+k);
    }
    assert(Geo.dot(Geo.cross(v.right,v.up),v.front)>.9999999,label+' orientation');
  };
  for(let i=0;i<2048;i++){
    const from=point(),to=point(),via=point();
    if(i%13===0)Object.assign(to,antipode(from));
    if(i%31===0)Object.assign(via,antipode(from));
    if(i%17===0)Object.assign(via,from);
    if(i%19===0)Object.assign(to,via);
    if(i%41===0)from.lat=to.lat=via.lat=0;
    if(i%47===0)from.lat=90;
    if(i%53===0)via.lat=-90;
    if(i%23===0)via.lon=180;
    if(i%43===0)to.lon=-180;
    const W=150+random()*1000,H=120+random()*620;
    const c=[Geo.circle(from,to),Geo.circle(from,via)],v=Duet.camera(W,H,false,c);
    verify(v,'case '+i);
    for(const [j,arc] of c.entries()){
      const lift=Duet.lift(arc,j>0);
      for(let k=0;k<=80;k++){
        const t=k/80,ray=Geo.scale(arc.at(t),1+lift*Math.sin(t*Math.PI));
        const p=Geo.project(ray,v);
        if(clipped(p,v,W,H))throw Error('clipped '+JSON.stringify({i,j,k,from,to,via,p,W,H}));
      }
    }
    const map=Duet.camera(W,H,true,c);
    for(const spot of [from,to,via]){
      if(clipped(Geo.projectFlat(spot,map),map,W,H))throw Error('flat clipped '+JSON.stringify({i,from,to,via,spot,W,H,map}));
    }
    const u=Duet.camera(W,H,false,[c[0],Geo.circle(from,point())]);
    const curve=Array.from({length:161},(_,k)=>{
      const t=k/160;
      return {pos:Geo.scale(c[0].at(t),1+Duet.lift(c[0],false)*Math.sin(t*Math.PI))};
    });
    const f=Duet.travel(v,u,W,H,curve);
    for(const t of [0,.25,.5,.75,1]){
      const step=f(t);verify(step,'flight '+i);
      assert(Geo.project(c[0].s,step).visible&&Geo.project(c[0].d,step).visible,'shared pin occulted '+i);
      if(t===1)assert.deepEqual(step,u);
      for(let k=0;k<curve.length;k+=3){
        const p=Geo.project(curve[k].pos,step);
        if(clipped(p,step,W,H))throw Error('camera crop '+JSON.stringify({i,k,t,from,to,via,p,W,H}));
      }
    }
  }
  const east={...Geo.viewAt({lat:0,lon:90}),r:110,cx:210,cy:170};
  const west={...Geo.viewAt({lat:0,lon:-90}),r:110,cx:210,cy:170};
  const route=Geo.circle({lat:-50,lon:0},{lat:53,lon:0});
  const visibleSide=Duet.travel(east,west,420,340,Array.from({length:161},(_,i)=>({pos:route.at(i/160)})));
  for(const t of [.25,.5,.75])for(const v of [route.s,route.middle,route.d])assert(Geo.project(v,visibleSide(t)).visible);
  console.log('PASS 2,048 seeded triplets, both lifted geodesics, anti-meridian, pole and camera interpolation');
}
async function setup(flat){
  if(flat){
    const get=HTMLCanvasElement.prototype.getContext;
    HTMLCanvasElement.prototype.getContext=function(kind,...args){
      return kind==='webgl2'?null:get.call(this,kind,...args);
    };
  }
  const sh={name:'上海',lat:31.23,lon:121.47},jp={name:'日本',lat:36.2,lon:138.25},
    us={name:'洛杉矶',lat:34.05,lon:-118.24},sg={name:'新加坡',lat:1.287,lon:103.85},
    tw={name:'台湾',lat:23.71,lon:120.96},hk={name:'香港',lat:22.32,lon:114.17};
  const el=id=>document.getElementById(id),host=el('earth'),stage=el('linkSpace');
  let count=0;
  const check=(v,label)=>{if(!v)throw Error((flat?'flat':'globe')+' · '+label);++count};
  const frame=()=>new Promise(resolve=>requestAnimationFrame(resolve));
  async function wait(test,label){
    const limit=performance.now()+12000;
    while(!test()){
      if(performance.now()>limit)throw Error('timeout · '+label);
      await frame();
    }
  }
  const g=new OrbitEarth(host,{onHover(){},onMiss(){},onFallback(){},
    onPick(){throw Error('unexpected edit')},onMoveOrigin(){throw Error('unexpected edit')}});
  const idle=()=>!g.flight&&!g.queued&&!g.duet?.trace&&!g.cue&&!g.effects.size;
  const ready=()=>host.dataset.ready===(flat?'flat':'globe')&&idle();
  const leave=(smooth=false)=>{el('sky').prepend(host);g.leaveDuet(smooth)};
  const enter=(candidate,smooth=false)=>{stage.append(host);g.setDuet(candidate,smooth)};
  const size=(w,h)=>{stage.style.width=w+'px';stage.style.height=h+'px';g.resize()};
  const layout=label=>{
    check(g.duet!==null&&host.dataset.duet,'active '+label);
    const bounds=stage.getBoundingClientRect();
    const captions=[...host.querySelectorAll('.duet-tag')].filter(e=>getComputedStyle(e).visibility==='visible');
    const boxes=captions.map(tag=>tag.getBoundingClientRect());
    check(boxes.length>0,'captions '+label);
    for(const [i,r] of boxes.entries()){
      check(r.left>=bounds.left-.5&&r.right<=bounds.right+.5&&r.top>=bounds.top-.5&&r.bottom<=bounds.bottom+.5,'caption reaches edge '+label);
      check(boxes.every((b,j)=>i===j||r.left>=b.right||r.right<=b.left||r.top>=b.bottom||r.bottom<=b.top),'captions overlap '+label);
    }
    for(const point of [g.start,g.end,g.duet.point].filter(Boolean)){
      const p=g.project(point);
      check(p.visible&&p.x>=0&&p.y>=0&&p.x<=g.w&&p.y<=g.h,'pin clipped '+label);
    }
    for(const [track,c] of [[g.track,g.circle],[g.duet.track,g.duet.circle]]){
      const d=track.getAttribute('d')||'';
      check(!/NaN|Infinity/.test(d),'invalid coordinates '+label);
      check(!!d===!!(c?.km>.1),'unexpected track '+label);
    }
  };
  g.clouds=0;
  g.setRoute(sh,us,true);
  enter(jp);
  await wait(ready,'ready');
  check(!!g.gpu!==flat,'projection');
  check(host.querySelectorAll('.earth-render').length===1,'shared canvas');
  check(g.end===us&&g.start===sh,'active endpoints preserved');
  check(getComputedStyle(host.querySelector('.filament')).strokeDasharray==='none','solid current');
  check(getComputedStyle(g.duet.track).strokeDasharray!=='none','dashed candidate');
  layout('entry');
  window.qa={g,el,host,stage,sh,jp,us,sg,tw,hk,check,idle,ready,enter,leave,layout,size,frame,wait,count:()=>count};
}
async function region(params){
  const {g,host,sh,jp,us,sg,hk,tw,el,size,wait,ready,layout}=qa;
  const {theme,width,height,scenario}=params;
  document.body.dataset.theme=g.theme=theme;
  size(width,height);
  let a=sh,b=us,c=jp;
  if(scenario==='local'){b=hk;c=tw}
  if(scenario==='phone'){a={...sh,name:'青岛市市南区极长地名测试'};b=us;c=hk}
  if(scenario==='overlap'){b={...sh,name:'上海附近 · 示例当前节点'};c={...sh,name:'上海附近 · 示例预选节点'}}
  if(scenario==='west'){a={name:'东经 180',lat:-25,lon:180};b={name:'西经 175',lat:-15,lon:-175};c={name:'西经 165',lat:-22,lon:-165}}
  if(scenario==='transpacific'){b=hk;c=us}
  if(scenario==='dense'){b={...a,name:'上海 · 当前'};c={...a,name:'上海 · 预选'}}
  if(scenario==='same'){b=us;c={...us,name:'美国'}}
  if(scenario==='polar'){a={name:'北极',lat:90,lon:0};b={name:'南极',lat:-90,lon:0};c=sg}
  if(scenario==='split'){a={name:'阿皮亚',lat:-13.83,lon:-171.75};b=jp;c=hk}
  if(scenario==='reverse'){a={name:'圣保罗',lat:-23.55,lon:-46.63};b=us;c=jp}
  if(scenario==='empty'){b=null;c=null}
  if(scenario==='arctic'){a={name:'雷克雅未克',lat:64.1,lon:-21.95};b={name:'英国',lat:51.5,lon:-.1};c=hk}
  g.setRoute(a,b,true);
  g.setDuet(c,false);g.stopFlight(true);g.invalidate();
  await wait(ready,scenario);
  layout(scenario);
  return [...host.querySelectorAll('.duet-tag')].map(e=>[e.innerText,Math.round(e.getBoundingClientRect().x),Math.round(e.getBoundingClientRect().y)]);
}

async function exercise(flat){
  const {g,host,sh,jp,hk,us,tw,sg,size,wait,ready,idle,enter,leave,layout,check,frame}=qa;
  const still=(a,b,label)=>{
    for(const q of ['r','cx','cy'])check(Math.abs(a[q]-b[q])<1e-6,label+' '+q);
    if(a.front)check(Geo.dot(a.front,b.front)>.999999&&Geo.dot(a.up,b.up)>.999999,label+' orientation');
  };
  const count=()=>host.querySelectorAll('.duet-layer').length;
  size(615,483);
  g.setRoute(sh,us,true);g.setDuet(hk,false);
  await wait(ready,'settled');
  const active=g.end,arc=g.circle,renderer=g.gpu,canvas=g.canvas;
  const candidate={...jp,code:'JP'};
  g.setDuet(candidate);
  candidate.name='不可保留';candidate.lat=0;
  check(g.duet.point.name===jp.name&&g.duet.point.lat===jp.lat,'copy accepted fields');
  check(g.duet.trace>0,'flight reveal started');
  const previous=g.flight;
  const vision={...g.view};
  for(const point of [tw,sg,jp,hk,tw])g.setDuet(point);
  still(g.view,vision,'interrupt starts at visible camera');
  check(!previous||g.flight!==previous,'old camera interrupted');
  check(count()===1&&g.duet.point.name===tw.name,'only last request survives');
  check(g.start===sh&&g.end===active&&g.circle===arc&&g.gpu===renderer&&g.canvas===canvas,'picker never alters primary state');
  await wait(ready,'interrupt settle');
  layout('interrupt');
  const stage=qa.stage;
  g.clouds=.65;
  g.invalidate();await wait(ready,'clouds active');
  check(flat||g.textureTimer!==0,'animated globe before collapse');
  g.setDuet(hk);
  stage.style.display='none';
  await wait(()=>g.duet.folded,'resize observer collapse');
  check(!g.queued&&!g.textureTimer&&!g.flight&&!g.duet.trace,'collapse stops drawing and clock');
  const paints=g.paintTexture.bind(g);
  let foldedPaints=0;
  g.paintTexture=()=>{foldedPaints++;return paints()};
  g.setDuet(jp);g.setDuet(tw);g.setDuet(hk);
  await frame();await frame();
  check(!g.queued&&!g.textureTimer&&!g.flight&&!g.duet.trace&&!foldedPaints,'hidden comparisons do not paint');
  g.setLowMemory(true);g.setLowMemory(false);
  await frame();
  check(!g.gpu&&!g.loading&&!g.queued&&!foldedPaints&&g.canvas.width===1,'no hidden texture reload');
  stage.style.display='';
  await wait(()=>!g.duet.folded&&ready(),'unfold after tray');
  check(foldedPaints>0&&g.duet.point.name===hk.name,'unfold shows newest route');
  check(flat||g.textureTimer!==0,'cloud timer resumed');
  layout('unfold');
  stage.style.display='none';
  await wait(()=>g.duet.folded,'collapse before dismiss');
  g.setLowMemory(true);g.setLowMemory(false);
  leave();
  await wait(ready,'restore overview after folded dismissal');
  check(!g.duet&&!count()&&!!g.gpu!==flat,'unfold not required for dismissal');
  g.clouds=0;g.paintTexture=paints;
  stage.style.display='';
  enter(tw);await wait(ready,'return to picker');
  const tag=host.querySelector('.duet-tag[data-role=target]');
  check(tag.textContent===tw.name,'matching candidate location');
  const track=g.duet.track.getAttribute('d');
  g.setDuet({...tw,name:'同区第二条'});
  await wait(ready,'name only');
  check(g.duet.track.getAttribute('d')===track&&tag.textContent==='同区第二条','name-only update');
  check(!g.flight&&!g.duet.trace,'no same-location restart');
  g.setDuet({name:'invalid',lat:420,lon:NaN},false);
  await wait(ready,'invalid candidate');
  check(!g.duet.point&&!g.duet.track.getAttribute('d')&&g.duet.marker.hidden,'invalid coordinates clear candidate');
  check(g.end===us&&g.track.getAttribute('d'),'current path intact');
  check(host.dataset.duet==='single','no candidate');
  g.setDuet(jp);
  g.setRoute(sh,jp,true,true);
  g.setDuet(null);
  await wait(ready,'confirmed');
  check(g.end===jp&&g.track.getAttribute('d')&&!g.duet.track.getAttribute('d'),'confirm changes only real path');
  g.setDuet(hk);g.setPaused(true);
  check(!g.queued&&!g.textureTimer&&!g.flight&&!g.duet.trace&&!g.effects.size,'pause cancels motion');
  g.setDuet(us);check(!g.queued&&!g.flight&&!g.duet.trace,'no rendering hidden');
  g.setLowMemory(true);
  check(!g.gpu&&!g.loading&&g.canvas.width===1&&!g.wire,'renderer released');
  check(!g.fallback.getAttribute('src')&&g.places.hidden,'no fallback or town bitmap held');
  g.setRoute(sh,hk);g.setDuet(sg);
  g.setLowMemory(false);check(!g.gpu&&!g.loading,'remains paused');
  if(!flat){
    let resume;
    const decode=HTMLImageElement.prototype.decode;
    const gate=new Promise(done=>resume=done);
    HTMLImageElement.prototype.decode=function(){return gate.then(()=>decode.call(this))};
    try{
      g.setPaused(false);
      await wait(()=>!!g.wire,'projected wire during reload');
      g.setDuet(us);
      await wait(()=>!g.queued,'candidate during reload');
      layout('wire frame');
      check(!g.duet.trace&&!g.flight&&g.root.querySelectorAll('.earth-wire').length===1,'no second animation or wireframe');
      g.setLowMemory(true);
      check(!g.wire&&!g.loading&&!g.gpu&&!g.queued,'repeated tray during decode');
    }finally{HTMLImageElement.prototype.decode=decode;resume()}
    g.setLowMemory(false);
  }else g.setPaused(false);
  await wait(ready,'renderer restored');
  check(g.duet.point?.name===(flat?sg:us).name&&g.end===hk,'restore most recent routes');
  layout('restored');
  check(host.querySelectorAll('.earth-render').length===1,'canvas lifetime');
  leave();
  await wait(ready,'return to standard');
  check(!g.duet&&!host.dataset.duet&&!count(),'comparison DOM removed');
  check(!host.querySelector('[data-compact],[data-joined]'),'temporary marker flags removed');
  check(getComputedStyle(host.querySelector('.end-mark span')).display!=='none','normal label restored');
  g.mode(true,flat);
  g.framePoint(jp,false);
  await wait(ready,'manual editor');
  const manual={...g.view};
  enter(tw);
  await wait(ready,'temporary editor preview');
  check(g.places.hidden,'editor labels hidden while comparing');
  host.dispatchEvent(new WheelEvent('wheel',{deltaY:80,cancelable:true}));
  host.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowLeft',bubbles:true}));
  check(!g.manual,'no camera adjustment during fixed layout');
  leave();
  await wait(ready,'manual camera restored');
  check(g.manual,'manual camera flag restored');
  still(g.view,manual,'manual camera restore');
  check(!g.places.hidden,'editor label canvas restored');
  enter(us);
  g.setRoute(sh,us,true);
  leave();
  await wait(ready,'view after a new real connection');
  check(!g.manual&&g.end===us,'new route replaces manual camera');
  g.mode(false,flat);
  enter(tw);await wait(ready,'enter again');
  g.setDuet(sg);
  document.documentElement.dataset.motion='reduce';
  await wait(ready,'motion preference changed');
  check(!g.moving&&!g.duet.trace&&!g.flight,'immediate reduced-motion transition');
  g.setDuet(hk);
  check(!g.duet.trace&&!g.flight,'no reduced-motion flight');
  delete document.documentElement.dataset.motion;
  g.quality='eco';g.setDuet(sg);
  check(!g.duet.trace&&!g.flight,'no eco flight');
  g.quality='balanced';g.animate=false;
  g.setDuet(us);
  check(!g.duet.trace&&!g.flight,'no disabled motion flight');
  const stops=[
    [sh,hk,jp],[sh,hk,us],[sh,hk,tw],[us,sh,sg],[us,us,us],
    [{name:'南极',lat:-90,lon:-44},sh,sg],
    [{name:'北极',lat:90,lon:175.2},hk,sh]
  ];
  let seed=2176;
  const random=()=>((seed=Math.imul(seed,1664525)+1013904223>>>0)/4294967296);
  const point=()=>({lat:180*random()-90,lon:360*random()-180});
  for(let i=0;i<30;i++)stops.push([point(),point(),point()]);
  for(const [w,h] of [[184,104],[260,138],[350,238],[490,480],[1100,210]]){
    size(w,h);
    for(const [i,triple] of stops.entries()){
      const [a,b,c]=triple.map((p,j)=>({...p,name:['出发位置','当前线路','预选线路'][j]+(i%2?'关于演示的地名超出范围':'')}));
      g.setRoute(a,b);g.setDuet(c,false);g.overlay();
      layout('size '+w+' × '+h+' triplet '+i);
    }
  }
  await wait(ready,'layout sweep');
  check(g.w===1100&&g.h===210,'resize');
  for(let i=0;i<32;i++){
    leave();check(!count()&&!g.duet,'removed preview view '+i);
    enter(i%2?sg:jp);check(count()===1,'reused picker '+i);
  }
  g.animate=true;
  await wait(ready,'disposal loop');
  check(!g.textureTimer&&!g.queued&&!g.effects.size,'idle, static map');
  g.setPaused(true);
  g.setLowMemory(true);
  leave();
  check(!g.duet&&!count()&&!g.loading&&!g.queued,'dispose while hidden');
  g.setLowMemory(false);
  g.setPaused(false);
  await wait(ready,'restore after hidden close');
  check(!count()&&elParent()&&!g.manual,'main map restored');
  function elParent(){return host.parentElement===document.getElementById('sky')}
}

async function trial(browser,flat){
  const errors=[],requests=[];
  const page=await browser.newPage({viewport:{width:1190,height:820},
    deviceScaleFactor:1.25,reducedMotion:'no-preference',offline:true});
  page.on('pageerror',e=>errors.push(e.message));
  page.on('console',m=>{if(m.type()==='error')errors.push(m.text())});
  await page.route('**/*',r=>{
    const u=new URL(r.request().url());
    if(u.origin===origin){
      if(u.pathname==='/')return r.fulfill({contentType:'text/html; charset=utf-8',body:html});
      if(/^\/(?:(?:duet|earth|geo|cities|render)\.js|(?:duet|style|client|panels)\.css)$/.test(u.pathname))
        return r.fulfill({path:path.join(root,'web',u.pathname)});
      if(/^\/earth\/(?:night|day|clouds)\.jpg$/.test(u.pathname))
        return r.fulfill({path:path.join(root,'assets',u.pathname)});
    }
    requests.push(u.pathname);return r.abort();
  });
  try{
    await page.goto(origin);
    await page.evaluate(setup,flat);
    for(const [scenario,theme,width,height] of [
      ['shared','midnight',660,500],['local','aurora',542,411],['split','glacier',330,210],
      ['reverse','tactical',895,520],['polar','space',654,475],['same','glacier',440,400],
      ['arctic','glacier',1100,390],['dense','midnight',305,170],['transpacific','midnight',436,530],
      ['phone','aurora',185,106],['overlap','midnight',184,101],
      ['west','space',400,330],['empty','aurora',390,290]
    ]){
      await page.evaluate(region,{theme,width,height,scenario});
      if(process.argv.includes('--proof')){
        const folder=path.join(root,'build','camera340');
        fs.mkdirSync(folder,{recursive:true});
        await page.locator('#linkSpace').screenshot({path:path.join(folder,(flat?'flat-':'globe-')+scenario+'.png')});
      }
    }
    await page.evaluate(exercise,flat);
    assert.deepEqual(errors,[]);
    assert.deepEqual(requests,[]);
    console.log('PASS '+(flat?'flat':'3D')+' '+await page.evaluate(()=>qa.count())+' checks, no outside requests');
  }finally{await page.close()}
}
(async()=>{
  math();
  if(process.argv.includes('--math'))return;
  const browser=await chromium.launch({headless:true,executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe'});
  try{
    await trial(browser,false);
    await trial(browser,true);
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
