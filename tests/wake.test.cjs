'use strict';
// Hold only local image decoding so the intermediate, interactive map can be
// checked deterministically. The page and desktop host use synthetic data.
const path=require('node:path'),fs=require('node:fs'),assert=require('node:assert/strict');
const {enterProfessional,start,fixture,root}=require('./scenario.cjs');
const out=path.join(root,'build/artifacts/wake340');
fs.mkdirSync(out,{recursive:true});
async function exercise(browser,options){
 const {theme,width,height,gate=false,globe=true,reducedMotion='no-preference'}=options;
 const p=await browser.newPage({offline:true,serviceWorkers:'block',locale:'zh-CN',viewport:{width,height},reducedMotion,deviceScaleFactor:1.25});
 p.setDefaultTimeout(6500);
 const errors=[];
 p.on('pageerror',e=>errors.push(e.message));
 p.on('console',m=>{if(m.type()==='error')errors.push(m.text())});
 await p.route('**/*',r=>{
  const u=new URL(r.request().url());
  if(u.origin!=='https://orbit.local'||!/^\/(?:earth\/)?[a-z][a-z0-9_-]*\.(?:css|jpg|js|html)$/.test(u.pathname)){errors.push('external request');return r.abort()}
  return r.fulfill({path:path.join(root,u.pathname.startsWith('/earth/')?'assets':'web',u.pathname)});
 });
 await p.addInitScript(fixture,{theme,gate,manual:true,run:!gate,profile:!gate,size:40,globe});
 await p.addInitScript(()=>{
  const decode=HTMLImageElement.prototype.decode;
  let resume=null;
  window.sleepTextures=()=>{window.heldTexture=new Promise(r=>resume=r)};
  window.wakeTextures=()=>{resume?.();window.heldTexture=null};
  HTMLImageElement.prototype.decode=async function(){
   await decode.call(this);
   if(this.src.endsWith('/night.jpg')&&window.heldTexture)await window.heldTexture;
  };
  window.sleepTextures();
 });
 await p.goto('https://orbit.local/index.html?v=7.8.32');
  await enterProfessional(p);
 const layer=p.locator('#earth .earth-wire');
 const state=async hidden=>p.evaluate(hidden=>sim.send({type:'windowState',hidden,lowMemory:hidden,maximized:false,compact:false,pinned:false,fullscreen:false}),hidden);
 const ready=async()=>{await p.waitForSelector('#earth[data-ready="'+(globe?'globe':'flat')+'"]');await p.waitForSelector('#earth:not([aria-busy])');await layer.waitFor({state:'detached'})};
 const testWire=async()=>{
  await layer.waitFor({state:'visible'});
  const r=await layer.evaluate(el=>{
   const path=el.querySelector('path').getAttribute('d');
   return {full:el.clientWidth===el.parentElement.clientWidth&&el.clientHeight===el.parentElement.clientHeight,paint:getComputedStyle(el).backgroundImage,pointer:getComputedStyle(el).pointerEvents,r:+el.querySelector('circle').getAttribute('r'),points:path.split('L').length,
     busy:el.parentElement.getAttribute('aria-busy'),invalid:/NaN|Infinity/.test(path),hidden:el.getAttribute('aria-hidden'),
     motion:el.getAnimations({subtree:true}).length};
  });
  assert(r.full,'wire occupies map, not toolbar icon size');assert.match(r.paint,/radial-gradient/);
  assert.equal(r.pointer,'none');assert.equal(r.busy,'true');assert.equal(r.hidden,'true');assert(!r.invalid&&r.r>25&&r.points>250);assert.equal(r.motion,0);
  assert.equal(await layer.count(),1);
 };
 if(!globe){
   await ready();await state(true);await state(false);await ready();
 }else{
   await testWire();
   if(gate){
     await p.locator('#launchPath').click();
     await p.keyboard.press('ArrowRight');
     assert.equal(await p.locator('#sampleTitle').textContent(),'日本 02');
   }
   await p.waitForTimeout(155);
   await p.screenshot({path:path.join(out,theme+'-loading.png')});
   const visible=()=>p.locator('#earth .earth-line').getAttribute('d');
   const original=await visible();
   assert(original&&original.length>12);
   await p.evaluate(()=>wakeTextures());await ready();
   assert.equal(await visible(),original,'first texture preserves route');
   await state(true);await p.waitForSelector('.low-memory');
   assert.equal(await layer.count(),0);
   await p.evaluate(()=>sleepTextures());await state(false);await testWire();
   assert.equal(await visible(),original,'same camera before textures');
   await p.keyboard.press('Control+k');await p.waitForSelector('#commandsDialog[open]');
   await p.keyboard.press('Escape');await testWire();
   await p.setViewportSize({width:width-89,height:height+35});await p.waitForTimeout(170);
   await testWire();
   const adjusted=await visible();
   assert(adjusted&&adjusted!==original,'resizes before textures');
   await state(true);assert.equal(await layer.count(),0);
   assert(!await p.locator('#earth').getAttribute('aria-busy'));
   await state(false);await testWire();
   await p.waitForTimeout(130);
   await p.evaluate(()=>{
     window.wireFade=[];
     const run=Element.prototype.animate;
     Element.prototype.animate=function(frames,options){
       if(this.classList.contains('earth-wire'))wireFade.push(options.duration);
       return run.apply(this,arguments);
     };
   });
   await p.evaluate(()=>wakeTextures());await ready();
   assert.deepEqual(await p.evaluate(()=>wireFade),reducedMotion==='reduce'?[]:[155]);
   assert.equal(await visible(),adjusted,'interrupted reload keeps the resized camera');
   await p.waitForTimeout(180);
   assert.equal(await layer.count(),0);
   assert.equal(await p.evaluate(()=>sim.queue.filter(m=>m.type==='select').length),0);
 }
 await p.close();assert.deepEqual(errors,[]);
 console.log('PASS wireframe loading, active input, interruption and cleanup',theme,globe?'globe':'flat',reducedMotion);
}
(async()=>{
 const browser=await start();
 try{
  for(const opts of [
   {theme:'midnight',width:1320,height:800},
   {theme:'aurora',width:1190,height:700,gate:true},
   {theme:'glacier',width:1030,height:605,gate:true,reducedMotion:'reduce'},
   {theme:'space',width:1030,height:600,gate:true,globe:false}
  ])await exercise(browser,opts);
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
