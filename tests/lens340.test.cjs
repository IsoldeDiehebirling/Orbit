'use strict';
// A standalone stage with the production camera and a synthetic itinerary.
// It has no native host or network access, and every edit callback is a failure.
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'),origin='https://orbit-lens.invalid';
const read=name=>fs.readFileSync(path.join(root,'web',name),'utf8');
const pageSource=read('index.html');
const earth=pageSource.slice(pageSource.indexOf('<div id="earth"'),pageSource.indexOf('<div class="crosshair">'));
assert(earth.includes('class="earth-render"')&&earth.includes('class="start-mark pin"'));
const html=`<!doctype html><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'self'; connect-src 'none'; style-src 'self' 'unsafe-inline'">
<meta name="viewport" content="width=device-width,initial-scale=1">
<link rel="stylesheet" href="style.css"><link rel="stylesheet" href="duet.css">
<style>
body{margin:0}
#stage{position:absolute;left:0;top:0;width:720px;height:440px;overflow:hidden}
#earth[data-explore]{pointer-events:auto;touch-action:none}
#earth .duet-tag,#earth .duet-mark,#earth .pin{pointer-events:auto}
#earth .marker{position:absolute;left:18px;top:18px;width:72px;height:34px;z-index:8}
</style>
<label hidden><input id="grid"></label><label hidden><input id="clouds"></label>
<div id="stage">${earth}<button class="marker">节点</button><div class="crosshair"></div></div></div>
<script src="geo.js"></script><script src="cities.js"></script>
<script src="render.js"></script><script src="duet.js"></script><script src="earth.js"></script>`;

function cameraMath(){
  const Geo=require('../web/geo.js');
  const Dual=vm.runInNewContext(read('duet.js')+'\nOrbitDuet',{Geo});
  const camera=vm.runInNewContext(read('earth.js')+'\nObject.create(OrbitEarth.prototype)',{Geo});
  Object.assign(camera,{root:{dataset:{ready:'globe'}},explorer:{},flight:{}});
  for(const hz of [30,50,59.94,60,75,90,120,144,165,240]){
    camera.nextStep=0;
    let draws=0;
    for(let i=0;i<Math.round(hz*10);i++)if(!camera.deferStep(1000*i/hz))draws++;
    assert(Math.abs(Math.min(hz,60)*10-draws)<2,'incorrect frame budget at '+hz+' Hz');
  }
  camera.flight=null;
  assert(!camera.deferStep(10000)&&!camera.nextStep,'idle work deferred');
  const start={lat:24,lon:112};
  let wide=0,near=0;
  for(let i=0;i<180;i++){
    const first=Geo.circle(start,{lat:-24,lon:Geo.wrap(i*7)}),end=Geo.circle(start,{lat:66,lon:Geo.wrap(i*19)});
    const w=200+i*3,h=134+i*2;
    const a=Dual.camera(w,h,false,[first]),b=Dual.camera(w,h,false,[first,end]);
    const curve=Array.from({length:161},(_,j)=>({pos:Geo.scale(first.at(j/160),1+Dual.lift(first,false)*Math.sin(Math.PI*j/160))}));
    const basic=Dual.travel(a,b,w,h,curve),move=Dual.travel(a,b,w,h,curve,true);
    for(const t of [0,.18,.5,.75,.87,1]){
      const v=move(t);
      if(t===0||t===1)assert.deepEqual(v,t===0?a:b);
      assert(Math.abs(Geo.dot(Geo.cross(v.right,v.up),v.front)-1)<1e-7);
      for(const {pos} of curve){
        const p=Geo.project(pos,v);
        assert(p.visible&&p.x>0&&p.x<w&&p.y>0&&p.y<h,'primary route lost while widening the lens');
      }
    }
    if(Geo.dot(a.front,b.front)>Math.cos(.54)){
      assert.deepEqual(basic(.5),move(.5));near++;
    }else if(move(.5).r<basic(.5).r-.25)wide++;
  }
  assert(near>20&&wide>20);
  console.log('PASS 180 lens paths, '+near+' close turns, '+wide+' widened turns, common routes in frame');
}

async function stage(flat){
  if(flat){
    const get=HTMLCanvasElement.prototype.getContext;
    HTMLCanvasElement.prototype.getContext=function(kind,...args){return kind==='webgl2'?null:get.call(this,kind,...args)};
  }
  const host=document.getElementById('earth'),pane=document.getElementById('stage');
  const check=(v,message)=>{if(!v)throw Error((flat?'flat':'globe')+' '+message)};
  const idle=()=>!g.flight&&!g.queued&&!g.inertia&&!g.duet?.trace;
  const settled=async()=>{
    const cap=performance.now()+10000;
    do{await new Promise(done=>requestAnimationFrame(done));check(performance.now()<cap,'camera did not settle')}
    while(!host.dataset.ready||!idle());
  };
  const edit=()=>{throw Error('read-only view entered an editor callback')};
  const g=new OrbitEarth(host,{onFallback(){},onHover:edit,onPick:edit,onMiss:edit,onCenterPick:edit,onMoveOrigin:edit,onTown:edit});
  const start={lat:31.23,lon:121.47,name:'上海'},us={lat:37.1,lon:-95.7,name:'美国',estimated:true};
  const jp={lat:36.2,lon:138.3,name:'日本'},sg={lat:1.29,lon:103.8,name:'新加坡'};
  const seed=()=>g.setRoute(start,us,true);
  const view=()=>JSON.stringify(g.view);
  const input=[],paint=[];
  const oldName=host.getAttribute('aria-label');
  host.removeAttribute('tabindex');
  seed();g.setDuet(jp,false);
  g.setExploration(true,value=>input.push(value));
  g.afterOverlay=()=>{
    check(g.duet.tags.every(t=>Boolean(t.rect)===(t.el.style.visibility==='visible')),'caption bounds were stale at overlay completion');
    paint.push(g.duet.point?.name||'');
  };
  await settled();
  check(g.flat===flat&&g.explorer&&host.tabIndex===0,'read-only camera missing');
  check(!g.focusRegion({lat:91,lon:0})&&!g.manual,'invalid focus changed state');
  check(paint.at(-1)==='日本','overlay never ran');
  const before=paint.length;
  g.overlay();check(paint.length===before+1,'overlay callback count');
  const changes=new MutationObserver(()=>{});
  changes.observe(host,{attributes:true,childList:true,subtree:true,characterData:true});
  for(let i=0;i<1000;i++){
    g.setRoute({...start},{...us});g.setDuet({...jp});
  }
  check(changes.takeRecords().length===0&&idle(),'identical route snapshots rewrote the map');
  changes.disconnect();
  check(g.showWorld(false)&&g.manual&&host.hasAttribute('data-manual'),'global framing missing');
  await settled();
  const old=g.view;
  check(old.r<=g.w/2&&old.r<=(flat?g.h:g.h/2),'global framing cropped');
  g.focusRegion(sg,false);await settled();
  const center=g.project(sg);
  check(center.visible&&Math.hypot(center.x-g.w/2,center.y-g.h/2)<.01,'focus drifted');
  const draws={texture:0,path:0};
  const texture=g.paintTexture,stroke=g.duet.drawTrack;
  g.paintTexture=function(){draws.texture++;return texture.call(g)};
  g.duet.drawTrack=function(){draws.path++;return stroke.call(g.duet)};
  g.clouds=0;g.invalidate();await settled();
  draws.texture=draws.path=0;
  const captions=paint.length;
  const initial=view();
  g.setRoute(start,jp,true,true);g.setDuet(sg);
  await settled();
  check(view()===initial&&paint.at(-1)==='新加坡','live refresh stole a manual lens');
  check(!draws.texture&&draws.path>=1&&paint.length===captions+1,'stationary route trace redrew scene or labels');
  g.invalidate('trace');g.invalidate('overlay');g.invalidate();g.invalidate('trace');await settled();
  check(draws.texture===1&&paint.length===captions+2,'queued trace suppressed a full update');
  g.paintTexture=texture;g.duet.drawTrack=stroke;g.clouds=.67;
  check(input.join()==='true','duplicate manual notifications');
  for(const [w,h] of [[385,620],[300,190],[950,440],[720,440]]){
    pane.style.width=w+'px';pane.style.height=h+'px';g.resize();await settled();
  }
  const restored=g.project(sg);
  check(Math.abs(g.view.r-JSON.parse(initial).r)<1e-5&&Math.hypot(restored.x-center.x,restored.y-center.y)<.01,'resize drift');
  g.resumeFollow(false);await settled();
  check(!g.manual&&!host.hasAttribute('data-manual')&&input.join()==='true,false','follow not restored');
  const beforeSwitch=view();
  seed();check(g.flight&&beforeSwitch===view(),'camera jumped before first frame');
  const running=g.flight;
  g.setDuet(us);g.setDuet(jp);
  check(g.flight!==running&&beforeSwitch===view(),'did not cut over from visible pose');
  await settled();
  g.setRoute(start,{...us,name:'另一个美国节点'});g.setDuet({...jp,name:'另一个日本节点'});
  check(!g.flight&&!g.duet.trace,'same location restarted a flight');
  await settled();
  g.focusRegion(sg,false);g.zoom(1.28,g.w*.32,g.h*.6);await settled();
  const mark=g.bookmark(),centre=g.aimPoint();
  g.resumeFollow(false);
  pane.style.width='320px';pane.style.height='600px';g.resize();
  g.restoreBookmark(mark);await settled();
  check(g.manual&&Geo.distance(g.aimPoint(),centre)<.001,'restoring in a narrower window changed the centre');
  pane.style.width='720px';pane.style.height='440px';g.resize();await settled();
  check(Math.abs(g.view.r-mark.view.r)<.001,'returning to the original aspect changed the zoom');
  g.showWorld(false);await settled();input.length=0;
  window.qa={g,host,pane,oldName,seed,sg,jp,us,start,idle,settled,view,input,check,paint};
}

async function gestures(p){
  const snap=()=>p.evaluate(()=>qa.view());
  const settle=()=>p.evaluate(()=>qa.settled());
  const first=await snap();
  await p.locator('.marker').dblclick();
  await p.mouse.wheel(0,-180);await settle();
  assert.equal(first,await snap(),'a marker click or wheel took over the camera');
  await p.evaluate(()=>{
    for(const e of qa.host.querySelectorAll('.duet-tag,.duet-mark,.pin')){
      e.dispatchEvent(new MouseEvent('dblclick',{button:0,bubbles:true,cancelable:true}));
      e.dispatchEvent(new WheelEvent('wheel',{deltaY:110,bubbles:true,cancelable:true}));
    }
  });
  await settle();assert.equal(first,await snap(),'clicking a label changed the camera');
  await p.evaluate(()=>{
    qa.points=[];
    qa.g.explorer.pick=point=>qa.points.push(point);
  });
  await p.mouse.dblclick(126,424);
  await p.touchscreen.tap(360,150);
  await settle();
  await p.evaluate(()=>{
    const {g,points,check}=qa;
    check(points.length===3&&points[0]===null&&points[1]===null&&g.manual,'sky double-click restored follow');
    check(Geo.distance(points[2],g.pick(360,150))<.01,'temporary origin did not match the tapped pixel');
    delete g.explorer.pick;
  });
  await p.mouse.dblclick(140,386);await settle();
  assert.deepEqual(await p.evaluate(()=>qa.input),[false]);
  await p.mouse.move(300,195);await p.mouse.down();
  await p.mouse.move(421,241,{steps:8});
  assert(await p.evaluate(()=>qa.g.manual&&qa.host.classList.contains('dragging')));
  await p.mouse.up();await settle();
  assert(await p.evaluate(()=>!qa.g.pointer&&!qa.g.inertia&&!qa.host.classList.contains('dragging')));
  const saved=await snap();
  await p.evaluate(()=>{qa.g.setRoute(qa.start,qa.sg);qa.g.setDuet(qa.us)});
  await settle();assert.equal(saved,await snap());
  await p.mouse.move(135,110);await p.mouse.wheel(0,-160);
  await p.waitForFunction(r=>qa.g.view.r>r,JSON.parse(saved).r);
  await settle();
  await p.locator('#earth').focus();
  const beforeKey=await snap();
  await p.keyboard.press('Enter');await p.keyboard.press('ArrowRight');await settle();
  assert.notEqual(await snap(),beforeKey);
  await p.keyboard.press('Home');await settle();
  assert.deepEqual(await p.evaluate(()=>qa.input),[false,true,false]);
  await p.evaluate(()=>qa.g.showWorld(false));await settle();
  const cdp=await p.context().newCDPSession(p);
  const contact=(id,x,y)=>({id,x,y,radiusX:2,radiusY:2,force:1});
  const touch=(type,...touchPoints)=>cdp.send('Input.dispatchTouchEvent',{type,touchPoints});
  const a=contact(1,267,195),b=contact(2,451,195);
  const old=JSON.parse(await snap());
  await touch('touchStart',a);await touch('touchStart',a,b);
  await touch('touchMove',contact(1,210,195),contact(2,508,195));
  await touch('touchEnd');await settle();
  const now=JSON.parse(await snap());
  assert(Math.abs(now.r/old.r-298/184)<.015,'pinch zoom ratio');
  assert(Math.hypot(now.cx-old.cx,now.cy-(195+(old.cy-195)*298/184))<2,'pinch midpoint drift');
  assert(await p.evaluate(()=>!qa.g.pointer&&!qa.g.inertia),'pinch produced a fling');
  await p.touchscreen.tap(137,382);await p.touchscreen.tap(138,381);await settle();
  assert.equal(await p.evaluate(()=>qa.g.manual),false,'double tap did not restore follow');
  await touch('touchStart',a);await touch('touchStart',a,b);
  await p.evaluate(()=>qa.g.setPaused(true));
  await touch('touchCancel');await cdp.detach();
  assert(await p.evaluate(()=>!qa.g.pointer&&!qa.g.queued&&!qa.g.pendingTap&&!qa.g.textureTimer));
  await p.evaluate(()=>qa.g.setPaused(false));await settle();
}

async function lifecycle(){
  const {g,host,oldName,settled,idle,view,sg,us,check}=qa;
  g.focusRegion(sg);g.setDuet(us);
  window.dispatchEvent(new Event('blur'));await settled();
  check(!g.textureTimer&&!g.effects.size&&idle()&&!g.moving,'blur left timers or camera');
  window.dispatchEvent(new Event('focus'));await settled();
  check(g.moving&&(g.flat||g.textureTimer>0),'focus did not resume');
  if(!g.flat){
    // Verify a real, unmodified idle window, including the final cloud tick.
    let calls=0;
    const paint=g.paintTexture;
    g.paintTexture=function(){calls++;return paint.call(g)};
    await new Promise(ok=>setTimeout(ok,5200));
    check(calls>0&&calls<=8,'idle texture redraw budget exceeded');
    g.paintTexture=paint;
  }
  check(!g.textureTimer&&!g.queued,'static night globe kept a clock');
  g.resumeFollow();
  document.documentElement.dataset.motion='reduce';
  await settled();
  g.focusRegion(us);g.setDuet(sg);
  check(!g.flight&&!g.duet.trace&&!g.moving,'reduced motion generated a flight');
  await settled();
  const saved=view();
  g.setLowMemory(true);
  check(!g.gpu&&!g.queued&&!g.effects.size&&!g.textureTimer&&!g.loading,'tray work survived');
  g.setDuet(null);g.setLowMemory(false);
  await settled();check(view()===saved&&g.manual,'restore changed manual camera');
  g.afterOverlay=null;
  g.setExploration(false);
  check(!host.hasAttribute('data-manual')&&!host.hasAttribute('data-explore')&&!host.hasAttribute('tabindex')&&
    host.getAttribute('aria-label')===oldName,'old attributes lost');
  check(!g.focusRegion(us)&&!g.showWorld()&&!g.resumeFollow(),'controls survived teardown');
  host.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowLeft'}));
  host.dispatchEvent(new WheelEvent('wheel',{deltaY:-110}));
  check(!g.manual&&view()===saved,'regular comparison became interactive');
  g.leaveDuet(false);g.setPaused(true);g.setLowMemory(true);
  check(!g.duet&&!g.explorer&&!g.queued&&!g.textureTimer,'teardown leaked state');
}

async function trial(browser,flat){
  const p=await browser.newPage({viewport:{width:896,height:640},hasTouch:true,serviceWorkers:'block'});
  const errors=[];
  p.on('pageerror',e=>errors.push(e.message));
  p.on('console',m=>{if(m.type()==='error')errors.push(m.text())});
  p.setDefaultTimeout(10000);
  await p.route('**/*',r=>{
    const url=new URL(r.request().url()),file=url.pathname;
    if(url.origin===origin){
      if(file==='/')return r.fulfill({contentType:'text/html; charset=utf-8',body:html});
      if(/^\/(?:(?:duet|earth|geo|cities|render)\.js|(?:duet|style)\.css)$/.test(file))
        return r.fulfill({path:path.join(root,'web',file)});
      if(/^\/earth\/(?:night|day|clouds)\.jpg$/.test(file))return r.fulfill({path:path.join(root,'assets',file)});
    }
    errors.push('request rejected '+file);return r.abort();
  });
  try{
    await p.goto(origin);await p.evaluate(stage,flat);
    await gestures(p);await p.evaluate(lifecycle);
    assert.deepEqual(errors,[]);
    console.log('PASS '+(flat?'2D':'3D')+' drag, pinch, wheel, keys, double tap, focus, manual framing, blur, tray teardown, no outside requests or edit callbacks');
  }catch(e){if(errors.length)console.error(errors);throw e}
  finally{await p.close()}
}
(async()=>{
  cameraMath();
  if(process.argv.includes('--math'))return;
  const browser=await chromium.launch({headless:true,executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe'});
  try{
    await trial(browser,false);
    await trial(browser,true);
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
