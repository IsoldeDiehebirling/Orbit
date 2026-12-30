'use strict';
// Load the actual globe markup without the native bridge, profile data or network.
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'),origin='https://orbit-map-motion.invalid';
const read=name=>fs.readFileSync(path.join(root,'web',name),'utf8');
const index=read('index.html');
const earth=index.slice(index.indexOf('<div id="earth"'),index.indexOf('<div class="crosshair">'));
assert(earth.includes('class="mover"')&&earth.includes('class="start-mark pin"'));
const html=`<!doctype html><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'self'; connect-src 'none'; style-src 'self' 'unsafe-inline'">
<link rel="stylesheet" href="style.css"><link rel="stylesheet" href="panels.css">
<label hidden><input id="grid"></label><label hidden><input id="clouds"></label>
<dialog></dialog>${earth}<div class="crosshair"></div></div>
<script src="geo.js"></script><script src="cities.js"></script>
<script src="render.js"></script><script src="earth.js"></script>`;
const motion=vm.runInNewContext(read('earth.js')+'\nObject.create(OrbitEarth.prototype)');
motion.animate=true;motion.quality='balanced';assert.equal(motion.moving,true);
motion.quality='eco';assert.equal(motion.moving,false);

async function setup(flat){
  if(flat){
    const get=HTMLCanvasElement.prototype.getContext;
    HTMLCanvasElement.prototype.getContext=function(kind,...args){
      return kind==='webgl2'?null:get.call(this,kind,...args);
    };
  }
  const host=document.getElementById('earth');
  const from={name:'上海',lat:31.23,lon:121.47},near={name:'大阪',lat:34.69,lon:135.50};
  const far={name:'洛杉矶',lat:34.05,lon:-118.24},south={name:'新加坡',lat:1.287,lon:103.85};
  let total=0;
  const ok=(v,label)=>{if(!v)throw Error((flat?'flat':'globe')+' · '+label);++total};
  const frame=()=>new Promise(resolve=>requestAnimationFrame(resolve));
  async function wait(test,label){
    const limit=performance.now()+10000;
    while(!test()){
      if(performance.now()>limit)throw Error('timeout · '+label);
      await frame();
    }
  }
  const stats={drag:0,ring:0,sweep:0,draw:0};
  const choose=p=>{g.manual=true;g.setRoute({...p},g.end)};
  const g=new OrbitEarth(host,{
    onHover(){},onMiss(){},onFallback(){},
    onPick:choose,onTown:choose,onMoveOrigin(p){stats.drag++;choose(p)}
  });
  const original=Element.prototype.animate;
  Element.prototype.animate=function(...args){
    const effect=original.apply(this,args);
    if(this===g.mover)stats.sweep++;
    if(effect.effect.pseudoElement==='::after')stats.ring++;
    return effect;
  };
  const draw=g.draw.bind(g);
  g.draw=()=>{stats.draw++;draw()};
  g.showPlaces=false;g.clouds=0;g.mode(true,flat);g.setRoute(from,near,true);
  await wait(()=>host.dataset.ready===(flat?'flat':'globe'),'ready');
  const idle=()=>!g.effects.size&&!g.cue&&!g.flight&&!g.queued;
  const route=(to,start=from)=>{
    g.setRoute(start,to,true);g.stopFlight(true);g.overlay();
  };
  const animations=()=>[...g.effects];
  const ring=()=>animations().find(a=>a.effect.pseudoElement==='::after');
  const sweep=()=>animations().find(a=>a.effect.target===g.mover);
  const freeze=(a,t)=>{a.pause();a.currentTime=a.effect.getTiming().delay+a.effect.getTiming().duration*t};
  const state=()=>({total,stats});
  window.qa={g,host,from,near,far,south,ok,wait,frame,route,idle,ring,sweep,stats,state,freeze};
  ok(idle()&&!host.getAnimations({subtree:true}).length,'no initial or ambient effects');
  g.setRoute(from,south,true);
  if(!flat)ok(g.flight&&g.cue==='exit'&&!g.effects.size,'wait for camera to settle');
  await wait(()=>g.effects.size,'first landing');
  ok(!!sweep()&&!!ring()&&g.effects.size===2,'one sweep, one ring');
  const pin=g.markers[1].querySelector('i');
  const bounds=JSON.stringify(pin.getBoundingClientRect());
  const flight=sweep(),landing=ring();
  ok(landing.effect.target===pin,'destination correct');
  ok(landing.effect.getTiming().delay>0,'arrival follows sweep');
  ok([flight,landing].every(a=>a.effect.getTiming().iterations===1&&a.effect.getComputedTiming().endTime<1000),'finite feedback');
  freeze(flight,.5);freeze(landing,.32);
  const css=getComputedStyle(g.mover);
  ok(+css.opacity>.9&&parseFloat(css.strokeDashoffset)<-250&&parseFloat(css.strokeDashoffset)>-950,'visible moving dash');
  ok(+getComputedStyle(pin,'::after').opacity>.05,'visible arrival');
  ok(JSON.stringify(pin.getBoundingClientRect())===bounds,'unchanged hit area');
  g.setRoute({...from},{...south,name:'相同位置'});
  ok(ring()===landing&&sweep()===flight,'refresh does not replay a landing');
  g.setRoute(from,south);
  await wait(()=>!g.queued,'drawn');
}

async function exercise(){
  const {g,host,from,near,far,south,ok,wait,frame,route,idle,ring,sweep,stats}=window.qa;
  const draws=stats.draw;
  for(const effect of g.effects)effect.play();
  await wait(idle,'effects retired');
  ok(stats.draw===draws&&!host.getAnimations({subtree:true}).length,'no extra redraw or idle animation');
  const pin=g.markers[0].querySelector('i');
  pin.animate=undefined;g.confirmOrigin();ok(idle(),'no Web Animations support');
  pin.animate=()=>{throw new Error('unsupported')};
  g.confirmOrigin();ok(idle(),'unsupported motion is optional');
  pin.animate=(frames,{pseudoElement,...opts})=>Element.prototype.animate.call(pin,frames,opts);
  g.confirmOrigin();ok(idle()&&!pin.getAnimations().length,'never animate the hit area');
  delete pin.animate;
  const before=stats.ring;
  g.setRoute(from,south,true);await frame();
  ok(before===stats.ring&&idle(),'same selection stays quiet');
  route({...far,estimated:true});
  ok(!sweep()&&ring()&&host.classList.contains('estimated'),'regional reference keeps dashed styling');
  const marker=ring();
  route(far);
  ok(marker.playState==='idle'&&ring()&&!host.classList.contains('estimated'),'resolved reference replaces prior cue');
  if(g.flat){
    ok(g.track.getAttribute('d').split('M').length===3,'split at antimeridian');
    ok(!sweep(),'do not duplicate the sweep at a seam');
  }else ok(!!sweep(),'globe has a continuous transpacific route');
  route(from);
  ok(g.track.getAttribute('d')===''&&!sweep()&&ring(),'coincident endpoints have one landing');
  route(null);
  ok(!ring()&&!sweep()&&g.markers[1].hidden,'missing endpoint cancels effects');
  for(let i=0;i<48;i++){
    const previous=ring();route(i%2?south:near);
    ok((!previous||previous.playState==='idle')&&g.effects.size===2,'rapid choice bounded '+i);
  }
  ok(host.getAnimations({subtree:true}).length===2,'no accumulated tracks');
  g.setPaused(true);
  ok(idle()&&!host.getAnimations({subtree:true}).length,'pause clears all effects');
  route(near);g.setPaused(false);await frame();
  ok(idle(),'no replay of background change');
  const dialog=document.querySelector('dialog');
  dialog.showModal();g.setPaused(true);g.setRoute(from,south,true);
  ok(!g.effects.size&&!g.queued,'no work under demo dialog');
  dialog.close();g.setPaused(false);await frame();
  ok(ring()&&sweep(),'show applied demo route once on return');
  g.setPaused(false);await frame();
  const active=ring();await frame();ok(active===ring(),'resume does not replay');
  g.setLowMemory(true);
  ok(idle()&&!host.getAnimations({subtree:true}).length&&g.canvas.width===1,'release cancels animations');
  g.setRoute(from,near);g.setLowMemory(false);
  await wait(()=>host.dataset.ready&&idle(),'restored');
  ok(!ring()&&!sweep(),'no replay after release');
  route(south);Object.defineProperty(document,'hidden',{configurable:true,value:true});
  document.dispatchEvent(new Event('visibilitychange'));
  ok(idle()&&!host.getAnimations({subtree:true}).length,'hidden cancels all effects');
  delete document.hidden;document.dispatchEvent(new Event('visibilitychange'));await frame();
  ok(idle(),'unhide remains static');
  for(const option of ['eco','off']){
    g.quality=option==='eco'?'eco':'balanced';g.animate=option!=='off';
    g.setRoute(from,option==='eco'?near:south,true);await frame();
    ok(!g.moving&&idle()&&!g.textureTimer,'disabled '+option);
  }
  g.animate=true;g.setRoute(from,far,true);
  const expected=g.flight?.dest||g.view;
  document.documentElement.dataset.motion='reduce';
  await frame();
  ok(!g.moving&&idle()&&g.view===expected,'preference ends an in-flight camera at destination');
  g.confirmOrigin();ok(!ring(),'no origin pulse when reduced');
  delete document.documentElement.dataset.motion;await frame();
  route(near);
  ok(g.effects.size===2,'reenable on next action');
  document.documentElement.dataset.motion='reduce';await frame();
  ok(idle()&&!host.getAnimations({subtree:true}).length,'mid-sweep preference cancels instantly');
  delete document.documentElement.dataset.motion;await frame();
  route(south);
}

async function town(){
  const {g,ok,wait,frame,near,from,route,ring,idle,host}=qa;
  await wait(()=>!g.moving&&idle(),'system motion preference');
  route(near);await frame();ok(idle()&&!ring(),'system motion disables feedback');
  g.showPlaces=true;g.overlay();
  const hit=g.townRects.find(r=>Math.hypot(r.x-host.clientWidth/2,r.y-host.clientHeight/2)>60);
  ok(!!hit,'city available');
  qa.hit=hit;
  return {x:hit.x+hit.w*.7,y:hit.y};
}

async function verify(flat,browser){
  const blocked=[],errors=[];
  const page=await browser.newPage({viewport:{width:1120,height:720},deviceScaleFactor:1.25,
    reducedMotion:'no-preference',offline:true});
  page.on('pageerror',e=>errors.push(e.message));
  await page.route('**/*',r=>{
    const u=new URL(r.request().url());
    if(u.origin===origin){
      if(u.pathname==='/')return r.fulfill({contentType:'text/html; charset=utf-8',body:html});
      if(/^\/(?:(?:earth|geo|cities|render)\.js|(?:style|panels)\.css)$/.test(u.pathname))
        return r.fulfill({path:path.join(root,'web',u.pathname)});
      if(/^\/earth\/(?:night|day|clouds)\.jpg$/.test(u.pathname))return r.fulfill({path:path.join(root,'assets',u.pathname)});
    }
    blocked.push(u.pathname);return r.abort();
  });
  try{
    const proof=async suffix=>{
      if(!process.argv.includes('--proof'))return;
      const folder=path.join(root,'build','map-motion32');
      fs.mkdirSync(folder,{recursive:true});
      await page.screenshot({path:path.join(folder,(flat?'flat-':'globe-')+suffix+'.png')});
    };
    await page.goto(origin);
    await page.evaluate(setup,flat);
    await proof('route');
    await page.evaluate(exercise);
    await page.emulateMedia({reducedMotion:'reduce'});
    const hit=await page.evaluate(town);
    await page.mouse.move(hit.x,hit.y);
    await page.evaluate(()=>{
      const {g,hit,ok}=qa,rect=g.townFocus.getBoundingClientRect();
      ok(!g.townFocus.hidden&&rect.width>10,'accessible still hover');
      ok(Math.hypot(rect.x+rect.width/2-hit.x,rect.y+rect.height/2-hit.y)<.25,'city point, not label center');
      ok(getComputedStyle(g.townFocus).pointerEvents==='none','no interception');
    });
    await proof('city');
    await page.emulateMedia({reducedMotion:'no-preference'});
    await page.evaluate(()=>qa.wait(()=>qa.g.moving&&qa.idle(),'restore preference'));
    await page.mouse.click(hit.x,hit.y);
    const p=await page.evaluate(async()=>{
      const {hit,g,ring,ok,wait,sweep}=qa;
      await wait(()=>!!ring(),'picked town');
      ok(g.townFocus.hidden&&g.start.name===hit.town.name,'picked matching town');
      ok(!sweep()&&ring().effect.target===g.markers[0].querySelector('i'),'one green origin ring');
      return g.project(g.start);
    });
    await page.mouse.move(p.x,p.y);await page.mouse.down();
    const old=await page.evaluate(()=>qa.stats.ring);
    await page.mouse.move((p.x+560)/2,(p.y+360)/2,{steps:8});
    assert.equal(await page.evaluate(()=>qa.stats.ring),old,'no new ring while dragging');
    await page.mouse.up();
    const finalPoint=await page.evaluate(async previous=>{
      const {g,ok,stats,wait,ring}=qa;
      await wait(()=>stats.ring>previous,'drag release');
      ok(stats.drag>2&&stats.ring===previous+1&&ring(),'whole drag confirms once');
      return g.project(g.start);
    },old);
    await page.mouse.move(finalPoint.x,finalPoint.y);await page.mouse.down();
    await page.mouse.move(finalPoint.x+14,finalPoint.y-7,{steps:3});
    const result=await page.evaluate(()=>{
      const {g,host,ok,state}=qa;
      ok(g.pointer?.origin&&host.classList.contains('dragging'),'second drag captured');
      g.setPaused(true);ok(!host.getAnimations({subtree:true}).length,'clean at end');
      ok(!g.pointer&&!host.classList.contains('dragging'),'hide releases in-progress drag');
      ok(host.querySelectorAll('.earth-town-focus').length===1,'single city marker');
      return state();
    });
    await page.mouse.up();
    assert.deepEqual(blocked,[]);assert.deepEqual(errors,[]);
    console.log('PASS map motion',flat?'flat':'globe',result);
  }finally{await page.close()}
}

(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:process.env.ORBIT_CHROME||'C:/Program Files/Google/Chrome/Application/chrome.exe',
    args:['--enable-gpu','--use-angle=d3d11','--disable-background-networking','--host-resolver-rules=MAP * ~NOTFOUND']});
  try{
    for(const flat of [false,true])await verify(flat,browser);
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
