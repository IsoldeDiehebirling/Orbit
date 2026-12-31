'use strict';
// Offline host + fresh documents. No installed profile or external requests.
const {start,setup,enterProfessional}=require('./scenario.cjs');
const assert=require('node:assert/strict');

const native=p=>p.evaluate(()=>{sim.state.engine='native';sim.update()});
const offer=(p,token,options={})=>p.evaluate(({token,options})=>{
  const at=sim.queue.length;
  sim.send({type:'windowState',hidden:true,lowMemory:true,sleepToken:token,mapRest:true,...options});
  return sim.queue.slice(at).find(m=>m.action==='sleepReady');
},{token,options});
const wake=p=>p.evaluate(()=>sim.window(false));
const frame=p=>p.evaluate(()=>new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(done))));
const restore=(p,draft)=>p.evaluate(draft=>{
  const at=sim.queue.length;
  sim.send({type:'mapRest',sleepToken:draft.sleepToken,mapDraft:draft.mapDraft});
  // Recreate the controller's first session reset, current endpoint and traffic.
  sim.state.epoch++;sim.update();sim.snap();
  return sim.queue.slice(at).filter(m=>m.action==='mapRestored');
},draft);
async function reload(p,dimensions){
  await p.reload();await enterProfessional(p);
  await p.waitForSelector('body.has-client');
  await p.waitForSelector('#earth[data-ready]');
  await native(p);
  if(dimensions)await p.setViewportSize(dimensions);
}
async function denied(p,token,label,options={}){
  const m=await offer(p,token,options);
  assert.equal(m.canPark,false,label);assert.equal(m.mapDraft,undefined,label);
  await wake(p);
}
async function held(p,token){
  const m=await offer(p,token);
  assert.equal(m.canPark,false,'A legacy host must not dispose an editor');
  assert.equal(m.sleepToken,token);assert.equal(typeof m.mapDraft,'string');
  assert(m.mapDraft.length<12289);
  assert.deepEqual(Object.keys(m).sort(),['action','canPark','mapDraft','sleepToken','type']);
  return m;
}
const state=p=>p.evaluate(()=>{
  const $=n=>document.getElementById(n);
  return {
    fields:['city','lat','lon','pointName'].map(x=>$(x).value),
    flags:['pointUndo','pointRedo','saveOrigin'].map(x=>$(x).disabled),
    buttons:['flatMode','showCities','aimToggle'].map(x=>$(x).getAttribute('aria-pressed')),
    editor:!$('mapEditor').hidden,atlas:!$('atlasPage').hidden,badge:$('originState').dataset.state,
    menu:!$('cityResults').hidden,selection:[$('city').selectionStart,$('city').selectionEnd],
    name:localStorage.getItem('orbit.origin.v1')
  };
});
async function overview(browser){
  const {page:p,id,click,key,done}=await setup(browser,{globe:false,motion:'reduce',manual:true});
  await native(p);
  const home=await offer(p,1);
  assert(home.canPark&&!home.mapDraft);await wake(p);
  await click('pickOrigin');
  await id('pointName').fill('   临时 🛰 测试  ');
  await id('lat').fill('-12.1234500');await id('lon').fill('150.40000');
  await click('pointUndo');
  await id('city').fill('青岛');
  await id('city').evaluate(i=>i.setSelectionRange(0,1,'backward'));
  const before=await state(p);
  assert(before.menu&&before.editor&&!before.atlas&&!before.name);
  assert.deepEqual(before.flags,[false,false,false]);
  const draft=await held(p,2);
  assert.equal(JSON.parse(draft.mapDraft).query,'青岛');
  assert(!draft.mapDraft.includes('美国')&&!draft.mapDraft.includes('synth'));
  assert(await p.evaluate(()=>![...Object.values(localStorage),...Object.values(sessionStorage)]
    .some(x=>/临时|青岛|-12\.12345/.test(x))));
  await reload(p);
  const bad=JSON.parse(draft.mapDraft);bad.edit.lat=91;
  for(const body of [null,'{',JSON.stringify(bad),'x'.repeat(12289)]){
    assert.deepEqual(await restore(p,{...draft,mapDraft:body}),[]);
    assert(await id('mapEditor').isHidden());
  }
  assert.equal(await p.evaluate(()=>sim.queue.filter(m=>m.action==='mapRestFailed').length),4);
  const ack=await restore(p,draft);
  assert.deepEqual(ack,[{type:'window',action:'mapRestored',sleepToken:2}]);
  assert.deepEqual(await state(p),before);
  await key('Escape');await click('pointRedo');
  // Undo/redo re-renders a value just as it does before hiding the form.
  assert.equal(await id('lon').inputValue(),'150.4');
  assert.equal(await id('pointName').inputValue(),'临时 🛰 测试');
  await id('lon').fill('150.40000');
  await id('pointName').fill(' 新一轮编辑 ');
  await restore(p,draft);
  await p.evaluate(()=>sim.send({type:'clientNavigate',page:'profiles'}));
  assert.equal(await id('pointName').inputValue(),' 新一轮编辑 ');
  assert(await id('mapEditor').isVisible());
  const again=await held(p,3);
  await reload(p);await restore(p,again);
  assert.equal(await id('pointName').inputValue(),' 新一轮编辑 ');
  assert.equal(await id('lon').inputValue(),'150.40000');
  assert.equal((await state(p)).name,null);
  await click('saveOrigin');assert(await id('mapEditor').isHidden());
  assert.equal(JSON.parse((await state(p)).name).name,'新一轮编辑');
  await restore(p,again);assert(await id('mapEditor').isHidden());
  await done();console.log('PASS map editor draft, text, search, history, repeat wake, protected tray navigation and explicit save');
}
async function atlas(browser){
  const {page:p,id,click,key,done}=await setup(browser,{globe:true,motion:'reduce',manual:true});
  await native(p);await click('atlasNav');await click('atlasPlane');await click('atlasOrigin');
  await click('showCities');await click('aimToggle');await key('ArrowUp');await key('ArrowRight');
  await frame(p);
  const center=await id('centerPoint').textContent(),before=await state(p);
  const draft=await held(p,21),parsed=JSON.parse(draft.mapDraft);
  assert(parsed.atlas&&parsed.aim&&parsed.lens.manual&&parsed.previousFlat);
  await reload(p,{width:1310,height:840});
  await restore(p,draft);await frame(p);
  assert.deepEqual(await state(p),before);
  assert.equal(await id('centerPoint').textContent(),center);
  await p.setViewportSize({width:1512,height:800});await frame(p);await frame(p);
  assert.equal(await id('centerPoint').textContent(),center);
  await click('takeCenter');await click('cancelMap');
  assert(await id('mapEditor').isHidden());assert(await id('atlasPage').isVisible());
  assert.equal(await id('atlasPlane').getAttribute('aria-pressed'),'true');
  assert.equal((await state(p)).name,null);
  await done();console.log('PASS atlas return, projection, zoom, crosshair and city visibility after resize');
}
async function guards(browser){
  const {page:p,id,click,key,done}=await setup(browser,{globe:false,motion:'reduce',manual:true});
  await native(p);await click('pickOrigin');
  await denied(p,30,'older host',{mapRest:false});
  await denied(p,31,'fullscreen',{fullscreen:true});
  await id('lat').fill('91');await denied(p,32,'invalid value');
  await id('lat').fill('12.4');await denied(p,33,'editing number');
  await id('pointName').focus();
  await id('pointName').dispatchEvent('compositionstart');
  await denied(p,34,'unfinished IME');
  await id('pointName').dispatchEvent('compositionend');
  await id('city').fill('北京');await key('ArrowDown');
  await denied(p,35,'highlighted suggestion');
  await key('Escape');await click('cancelMap');
  await done();
  const viewer=await setup(browser,{hostOnly:true,parallel:true,run:false,profile:false,globe:false,manual:true});
  await viewer.click('launchOrigin');await viewer.id('pointName').fill('未保存');
  await denied(viewer.page,36,'read-only window');
  assert.equal(await viewer.id('pointName').inputValue(),'未保存');
  await viewer.done();console.log('PASS light-sleep fallback for incompatible hosts, incomplete fields, IME, choices and read-only window');
}
(async()=>{
  const b=await start();
  try{await overview(b);await atlas(b);await guards(b)}finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
