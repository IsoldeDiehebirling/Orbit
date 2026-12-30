'use strict';
// Synthetic bridge only. No network requests or native actions.
const {launch,open,assert,path,fs}=require('./prism-host.cjs');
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
  await update({showPath:false});assert.equal(await $('#test67 .pm-path').isVisible(),false);
  await p.evaluate(()=>scene67.globe.destroy());
  assert.equal(await $('#test67').evaluate(el=>el.childElementCount),0);
  assert.deepEqual(p.errors,[]);
  console.log('PASS globe retarget, arrival, controls, paused picker, same-city switch, theme, fixed exit removal, reduced motion, antipodes, suspend and cleanup');
 }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
