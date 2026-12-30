'use strict';
// Synthetic bridge only. No network requests or native actions.
const {launch,open,click,assert,path,fs}=require('./prism-host.cjs');
// Count allocations made by the app, never retain GPU or canvas references.
// Source texels are a repeatable workload measure, not a process RAM estimate.
async function residency(browser){
 const p=await open({async newPage(options){
  const page=await browser.newPage(options);
  await page.addInitScript(()=>{
   const stats=window.renderStats={contexts:0,uploads:0,texels:0,released:0,draws:0,projections:0};
   const canvas=HTMLCanvasElement.prototype,ctx=canvas.getContext;
   canvas.getContext=function(type,...opts){
    if(type==='webgl2'&&this.classList.contains('earth-render'))stats.contexts++;
    return ctx.call(this,type,...opts);
   };
   const gl=WebGL2RenderingContext.prototype;
   for(const key of ['texImage2D','deleteTexture','drawArrays']){
    const original=gl[key];
    gl[key]=function(...args){
     if(this.canvas.classList.contains('earth-render')){
      if(key==='texImage2D'){
       stats.uploads++;stats.texels+=args[5].width*args[5].height;
      }else if(key==='deleteTexture')stats.released++;
      else stats.draws++;
     }
     return original.apply(this,args);
    };
   }
   const flat=CanvasRenderingContext2D.prototype,write=flat.putImageData;
   flat.putImageData=function(...args){
    if(args[2]===0&&this.canvas.matches('.pm-orb canvas[tabindex]'))stats.projections++;
    return write.apply(this,args);
   };
  });
  return page;
 }},{write:true,dark:true,mode:'global',freeze:true,timeout:9500});
 const stats=()=>p.evaluate(()=>({...renderStats,earth:document.querySelector('.earth-render').width,
  home:document.querySelector('.pm-orb canvas').width}));
 const map=async()=>{
  if(await p.locator('#o5prism').isVisible()){
   await click(p,'extras');await p.locator('.pm-menu [data-act=advanced]').click();
  }
  await p.waitForSelector('#earth[data-ready=globe]');
 };
 const home=async()=>{
  await p.click('#profilesNav');await p.click('#overview');
  await p.waitForFunction(()=>document.querySelector('.pm-world').dataset.ready==='1');
 };
 const compact=value=>p.evaluate(compact=>qa.send({type:'windowState',hidden:false,lowMemory:false,compact}),value);
 try{
  const start=await stats();
  assert.deepEqual([start.contexts,start.uploads,start.earth],[0,0,1],'unused professional globe on cold start');
  await p.evaluate(()=>{for(let i=0;i<25;i++){qa.snap();qa.traffic(i*100,i*200)}});
  assert.equal((await stats()).projections,start.projections,'telemetry reprojected a static camera');
  await map();
  const first=await stats();
  assert.deepEqual([first.home,first.contexts,first.uploads],[1,1,3]);
  await home();await map();
  assert.equal((await stats()).contexts,1,'quick page round trip must reuse the map');
  await compact(true);
  await p.waitForFunction(()=>document.querySelector('.earth-render').width===1);
  const mini=await stats();
  assert.deepEqual([mini.home,mini.earth,mini.released],[1,1,first.uploads]);
  await compact(false);await map();
  const restored=await stats();
  assert.equal(restored.contexts,2,'map did not restore exactly once');
  await home();
  const homeAgain=await stats();
  await p.waitForFunction(()=>document.querySelector('.earth-render').width===1);
  const rested=await stats();
  assert.equal(rested.released,rested.uploads,'WebGL textures survived a long stay at home');
  assert.equal(rested.draws,homeAgain.draws,'hidden map drew after switching home');
  assert.equal(rested.projections,homeAgain.projections,'idle home projection repeated');
  assert.deepEqual(p.errors,[]);
  console.log('PASS globe residency',JSON.stringify({start,first,mini,rested}));
 }finally{await p.close()}
}
(async()=>{
 const b=await launch();
 try{
  const p=await open(b,{width:1460,height:902,mode:'global',write:true,dark:true,timeout:7000});
  const $=s=>p.locator(s);
  const w=$('.pm-world');
  const shot=async name=>{
   if(!process.env.ORBIT_GLOBE_SHOTS)return;
   const dir=path.resolve(__dirname,'../build/ops67');fs.mkdirSync(dir,{recursive:true});
   await p.screenshot({path:path.join(dir,'globe-'+name+'.png')});
  };
  const change=index=>p.evaluate(i=>{
    const r=qa.rows[0][i];qa.s.selected=r.name;qa.s.route=[r.name];qa.s.mode='global';qa.update();qa.snap();
  },index);
  const idle=()=>p.waitForFunction(()=>!document.querySelector('.pm-world').dataset.orbitPhase&&document.querySelector('.pm-orb canvas').width>=648);
  const visibleTip=()=>p.waitForFunction(()=>{
    const e=document.querySelector('.pm-trace-tip');
    return e&&e.style.display!=='none'&&Number(e.getAttribute('opacity'))>.6;
  });
  await idle();
  // Camera changes under a normal app selection, then a rapid retarget.
  await change(1);await visibleTip();await shot('flight');
  await change(4);await change(2);await idle();await shot('arrival');
  assert.ok((await w.getAttribute('aria-label')).includes('东京'));
  assert.equal(await $('.pm-trace-tip').isVisible(),false);
  assert.equal(await $('.pm-route-main').evaluate(e=>e.style.strokeDasharray),'');
  await $('.pm-orb canvas[tabindex]').press('ArrowRight');
  await $('button.pm-center').waitFor();await $('.pm-orb canvas[tabindex]').press('Home');await idle();
  assert.equal(await $('button.pm-center').isVisible(),false);
  // Direct test of public renderer lifecycle with arbitrary test coordinates.
  await p.evaluate(()=>{
    const host=document.createElement('div');host.className='prism5';
    const el=document.createElement('div');el.id='test67';el.style.cssText='position:fixed;top:0;left:0;width:720px;height:520px;z-index:120';
    host.append(el);document.body.append(host);
    const model={origin:{name:'A',lon:179,lat:24},destination:{name:'B',lon:-155,lat:11},dark:true,showLight:true,active:true,routeKey:'one'};
    const globe=PrismGlobe(el);globe.update(model);window.scene67={globe,el,model,set:extra=>globe.update(Object.assign(model,extra))};
  });
  const ready=()=>p.waitForFunction(()=>!scene67.el.dataset.orbitPhase&&scene67.el.querySelector('canvas').width>=648);
  await ready();
  const update=change=>p.evaluate(c=>scene67.set(c),change);
  await p.evaluate(()=>{scene67.globe.pause(true);scene67.set({routeKey:'two'});scene67.globe.pause(false)});
  await p.waitForFunction(()=>scene67.el.dataset.orbitPhase==='trace');
  await update({grid:false});await ready();
  await update({destination:{name:'C',lon:-60,lat:79}});
  await update({dark:false});
  await update({destination:{name:'D',lon:130,lat:-58}});
  await update({destination:null});
  await ready();
  assert.equal(await $('#test67 .pm-path').isVisible(),false);
  assert.equal(await $('#test67 .pm-pin.pm-end').isVisible(),false);
  assert.equal(await $('#test67 .pm-place.pm-end').isVisible(),false);
  await update({destination:{name:'E',lon:-60,lat:-80}});
  await update({steady:true});await ready();
  assert.equal(await $('#test67 .pm-trace-tip').isVisible(),false);
  assert.equal(await $('#test67').evaluate(el=>el.getAnimations({subtree:true}).length),0);
  await update({steady:false,destination:{name:'F',lon:-1,lat:-24}});
  await p.evaluate(()=>scene67.globe.pause(true,true));
  assert.equal(await $('#test67 canvas').first().evaluate(c=>c.width),1);
  assert.equal(await $('#test67').getAttribute('data-orbit-phase'),null);
  await p.evaluate(()=>scene67.globe.pause(false));await ready();
  assert.equal(await $('#test67').evaluate(el=>[...el.querySelectorAll('path')].some(e=>/NaN|Infinity/.test(e.getAttribute('d')))),false);
  // A deactivated window is still visible. Route data stays current while
  // decorative motion is asleep and no stale trace plays on focus.
  await update({destination:{name:'G',lon:139,lat:35}});
  await p.evaluate(()=>window.dispatchEvent(new Event('blur')));
  await update({destination:{name:'H',lon:85,lat:20}});
  await ready();
  assert.ok((await $('#test67').getAttribute('aria-label')).includes('H'));
  assert.equal(await $('#test67').evaluate(el=>el.getAnimations({subtree:true}).length),0);
  await p.evaluate(()=>window.dispatchEvent(new Event('focus')));
  assert.equal(await $('#test67').getAttribute('data-orbit-phase'),null);
  await update({routeKey:'focused'});
  await p.waitForFunction(()=>scene67.el.dataset.orbitPhase==='trace');await ready();
  // A temporary canvas allocation failure must not permanently latch loading.
  await p.evaluate(()=>{
    const {globe,el}=scene67;
    globe.pause(true,true);
    const canvas=el.querySelector('canvas[tabindex]');
    canvas.getContext=()=>{delete canvas.getContext;throw new Error('Synthetic canvas allocation failure')};
    globe.pause(false);
  });
  await p.waitForFunction(()=>scene67.el.dataset.ready==='error');
  assert.equal(await $('#test67 .pm-map-error').isVisible(),true);
  await p.evaluate(()=>{scene67.globe.pause(true);scene67.globe.pause(false)});await ready();
  assert.equal(await $('#test67 .pm-map-error').isVisible(),false);
  await update({showPath:false});assert.equal(await $('#test67 .pm-path').isVisible(),false);
  await p.evaluate(()=>scene67.globe.destroy());
  assert.equal(await $('#test67').evaluate(el=>el.childElementCount),0);
  assert.deepEqual(p.errors,[]);
  console.log('PASS globe retarget, arrival, controls, paused picker, same-city switch, theme, fixed exit removal, reduced motion, antipodes, suspend and cleanup');
  await p.close();await residency(b);
 }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
