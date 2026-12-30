'use strict';
// Drive the actual picker against an in-memory host. All external requests
// are blocked by scenario.cjs. Nothing in this file starts a proxy core.
const assert=require('node:assert/strict');
const {enterProfessional,start,setup}=require('./scenario.cjs');
async function scene(browser,options={}){
  const ui=await setup(browser,{width:1280,height:828,manual:true,motion:'reduced',...options});
  const {page:p,id,click}=ui;
  await p.evaluate(()=>{
    const earth=document.getElementById('earth');
    window.original={earth,canvas:earth.querySelector('.earth-render'),tab:earth.getAttribute('tabindex'),parent:earth.parentNode};
  });
  const state=()=>id('linkStage').getAttribute('data-state');
  const wait=next=>p.waitForSelector('#linkStage[data-state="'+next+'"]');
  const row=name=>p.locator('.node-row[data-name$="'+name+'"]');
  const label=name=>id(name).innerText();
  const writes=()=>p.evaluate(()=>sim.queue.filter(m=>m.type==='select'));
  const picked=()=>p.locator('.node-row[aria-pressed=true]').count();
  const same=async linked=>{
    assert.deepEqual(await p.evaluate(()=>{
      const {earth,canvas,parent,tab}=window.original;
      return [
        earth===document.getElementById('earth'),!!canvas&&earth.querySelector('.earth-render')===canvas,
        document.querySelectorAll('#earth').length,
        parent===earth.parentNode&&earth.getAttribute('tabindex')===tab,!!earth.closest('#linkSpace')
      ];
    }),[true,true,1,!linked,linked]);
  };
  const ready=async()=>{
    await p.evaluate(()=>{sim.state.selectionIds=true;sim.update()});
    await click('pickNode');await same(true);
  };
  const reply=async(delta={})=>p.evaluate(delta=>{
    const q=sim.queue.filter(m=>m.type==='select').at(-1);
    sim.send({type:'selection',automatic:false,epoch:sim.state.epoch,requestId:q.requestId,target:q.target,error:'',...delta});
  },delta);
  return {...ui,p,state,wait,row,label,writes,picked,same,ready,reply};
}
async function practice(b,globe){
  const {p,id,key,click,row,label,wait,writes,picked,same,done}=await scene(b,{gate:true,globe});
  const original=await p.evaluate(()=>sim.queue.length);
  await click('launchLink');await wait('hover');await same(true);
  assert.equal(await label('linkTag'),'离线示例');
  assert.equal(await label('linkActive'),'美国 03');assert.equal(await label('linkName'),'日本 02');
  assert.equal(await picked(),0);assert.ok(await id('applyNode').isDisabled());
  assert.equal(await p.locator('.node-spark').count(),8);
  await id('nodeQuery').focus();await key('ArrowDown');await key('ArrowDown');
  const focus=await p.evaluate(()=>document.activeElement.dataset.name);
  assert.ok(focus);assert.equal(await label('linkName'),focus);
  await click('linkNext');await wait('selected');assert.equal(await picked(),1);
  assert.equal(await label('linkName'),focus);
  await click('linkCurrent');await wait('idle');assert.equal(await picked(),0);
  await row('日本 02').hover();await wait('hover');
  const pin=role=>p.locator('#earth .duet-tag[data-role='+role+']');
  await pin('target').click();
  await wait('selected');assert.equal(await label('linkName'),'日本 02');
  await row('新加坡 03').hover();await p.waitForTimeout(195);
  assert.equal(await label('linkName'),'日本 02');
  await pin('active').click();assert.equal(await picked(),0);
  assert.ok(await p.evaluate(()=>document.activeElement.closest('.node-line')?.textContent.includes('美国 03')));
  await id('nodeQuery').fill('日本 02');await row('日本 02').click();
  await pin('origin').click();await id('mapEditor').waitFor({state:'visible'});
  await p.locator('#preset button').nth(1).click();await click('saveOrigin');await wait('selected');await same(true);
  assert.equal(await id('nodeQuery').inputValue(),'日本 02');
  assert.equal(await label('linkName'),'日本 02');
  assert.ok(!(await label('linkOrigin')).includes('上海'));
  await key('Control+z');assert.match(await label('linkOrigin'),/上海/);
  await click('linkEdit');await key('Escape');await wait('selected');
  assert.equal(await id('nodeQuery').inputValue(),'日本 02');
  await id('sampleFailure').check();await click('applyNode');
  assert.ok(await id('applyNode').isDisabled());assert.ok(await id('linkEdit').isDisabled());
  await wait('failed');assert.equal(await label('linkActive'),'美国 03');
  assert.ok(await id('applyNode').isDisabled());assert.equal(await picked(),0);
  await p.locator('#nodeDiff button').click();await wait('selected');assert.equal(await label('linkName'),'日本 02');
  await click('applyNode');await wait('done');
  assert.equal(await label('linkActive'),'日本 02');assert.equal(await picked(),0);
  await click('linkRecall');await wait('selected');
  assert.equal(await label('linkName'),'美国 03');assert.equal(await label('linkActive'),'日本 02');
  await click('applyNode');await click('dismiss');
  await same(false);await p.waitForTimeout(700);
  assert.equal(await p.locator('#drawer[open]').count(),0);
  await click('launchLink');await wait('hover');assert.equal(await label('linkActive'),'美国 03');
  await click('dismiss');await same(false);
  assert.deepEqual(await writes(),[]);
  assert.deepEqual(await p.evaluate(n=>sim.queue.slice(n).filter(m=>m.type!=='window').map(m=>m.type),original),[]);
  await done();
  console.log('PASS '+(globe?'3D':'flat')+' practice, one renderer, pins and cards, origin save/cancel/undo, retry, recall, interrupt and no host requests');
}
async function confirmations(b){
  const {p,id,click,row,label,state,wait,writes,ready,reply,same,picked,done}=await scene(b);
  await ready();
  assert.ok(await p.locator('.node-spark').count()>0);
  await id('nodeQuery').fill('日本 02');await row('日本 02').click();
  assert.equal(await state(),'selected');assert.deepEqual(await writes(),[]);
  await click('applyNode');await wait('pending');
  const [q]=await writes();
  assert.equal(typeof q.requestId,'number');assert.ok(q.requestId>0);
  assert.match(q.target,/日本 02$/);assert.match(q.previous,/美国 03$/);
  await p.evaluate(()=>{document.getElementById('applyNode').click();sim.finish(false)});
  for(const m of [{epoch:0},{requestId:q.requestId+1},{target:'other'},{automatic:true,error:'另一流程的回执'}]){
    await reply(m);assert.equal(await state(),'pending');
  }
  assert.equal((await writes()).length,1);
  // Even a matching positive reply is insufficient without a new host snapshot.
  await reply();await wait('failed');assert.equal(await picked(),0);
  assert.match(await label('nodeDiff'),/核实/);assert.match(await label('linkActive'),/美国 03/);
  await p.locator('#nodeDiff button').click();await wait('selected');
  assert.equal((await writes()).length,1);
  await click('applyNode');await wait('pending');
  const q2=(await writes())[1];assert.ok(q2.requestId>q.requestId);
  await reply({requestId:q.requestId,error:'过时'});assert.equal(await state(),'pending');
  await p.evaluate(()=>sim.finish(true));assert.equal(await state(),'pending');
  await reply();await same(false);assert.equal(await id('drawer').isVisible(),false);
  await click('pickNode');
  assert.match(await label('linkActive'),/日本 02/);
  assert.match(await label('linkRecall'),/美国 03/);
  await id('nodeOrder').selectOption('recent');
  assert.deepEqual(await p.locator('.node-row').evaluateAll(all=>all.slice(0,2).map(el=>el.dataset.name)),[q.target,q.previous]);
  await click('linkRecall');await wait('selected');
  assert.match(await label('linkName'),/美国 03/);assert.equal((await writes()).length,2);
  await click('applyNode');await click('dismiss');
  await click('pickNode');assert.ok(await id('applyNode').isDisabled());
  await p.evaluate(()=>sim.finish(true));await reply();
  assert.ok(await id('drawer').isVisible());assert.match(await label('linkActive'),/美国 03/);
  await same(true);assert.equal(await picked(),0);assert.equal((await writes()).length,3);
  await reply({error:'duplicate'});assert.notEqual(await state(),'failed');
  await click('dismiss');await same(false);await done();
  console.log('PASS request IDs, generation and host readback, duplicate actions, late events, recents and reopen');
}
async function changes(b){
  const {p,id,key,click,row,label,state,wait,writes,ready,same,picked,done}=await scene(b,{size:505,globe:false});
  await ready();await id('nodeQuery').fill('日本 02');await row('日本 02').click();
  await click('linkEdit');await id('mapEditor').waitFor({state:'visible'});
  await p.evaluate(()=>{sim.state.selected=sim.rows[4].name;sim.update();sim.snap()});
  await click('cancelMap');await same(true);
  assert.equal(await picked(),0);assert.match(await label('linkActive'),/新加坡 01/);
  assert.match(await label('notice'),/已改变/);assert.ok(await id('applyNode').isDisabled());
  await row('日本 02').click();await click('linkCurrent');
  assert.equal(await id('nodeQuery').inputValue(),'');
  assert.equal(await picked(),0);
  assert.ok(await p.evaluate(()=>document.activeElement.closest('.node-line')?.textContent.includes('新加坡 01')));
  await id('nodeQuery').fill('日本 02');await row('日本 02').click();
  await p.evaluate(()=>sim.window(true));await p.evaluate(()=>sim.window(false));
  await wait('selected');assert.match(await label('linkName'),/日本 02/);
  await p.evaluate(()=>{sim.window(true);sim.state.selected=sim.rows[2].name;sim.snap();sim.window(false)});
  assert.equal(await picked(),0);assert.match(await label('linkActive'),/香港 01/);
  await row('日本 02').click();
  await p.evaluate(()=>sim.send({type:'qualityKeys',epoch:sim.state.epoch,id:sim.card.id,entries:sim.rows.map(({name,key},i)=>({name,key:i===6?'d'.repeat(32):key}))}));
  assert.equal(await picked(),0);assert.ok(!(await id('linkRecall').isVisible()));
  await row('日本 02').click();
  await p.evaluate(()=>{sim.state.mode='rule';sim.update();sim.snap()});
  assert.equal(await picked(),0);assert.ok(await id('applyNode').isDisabled());
  assert.equal(await label('linkActive'),'规则分流');
  await p.evaluate(()=>{sim.state.mode='global';sim.update();sim.snap()});
  assert.equal(await picked(),0);
  await p.evaluate(()=>{sim.state.epoch++;sim.update()});
  assert.equal(await id('drawer').isVisible(),false);await same(false);
  assert.deepEqual(await writes(),[]);await done();
  console.log('PASS filter reset and cross-page return, origin editing, background, node identities, mode and session invalidation');
}
async function timeout(b){
  const {p,id,click,label,row,wait,ready,writes,reply,done}=await scene(b,{globe:false});
  await ready();
  await id('nodeQuery').fill('日本 02');await row('日本 02').click();
  // Run both host-delay callbacks deterministically. Do not accelerate unrelated
  // browser timers (focus, tooltips, motion, chart redraws or measurements).
  await p.evaluate(()=>{
    const schedule=window.setTimeout;
    window.deadlines=new Map();
    window.setTimeout=(f,ms,...a)=>{
      if(ms===8500||ms===60000){window.deadlines.set(ms,f);return 0}
      return schedule(f,ms,...a);
    };
    document.getElementById('applyNode').click();
    window.setTimeout=schedule;
  });
  await wait('pending');await p.evaluate(()=>deadlines.get(8500)());
  assert.match(await label('linkHint'),/较长/);
  await p.evaluate(()=>deadlines.get(60000)());await wait('failed');
  assert.equal((await writes()).length,1);assert.ok(await id('applyNode').isDisabled());
  assert.ok(await row('日本 02').isDisabled());assert.equal(await p.locator('#nodeDiff button').count(),0);
  assert.equal(await p.evaluate(()=>sim.queue.filter(m=>m.type==='refresh').length),1);
  await reply();assert.equal(await id('drawer').isVisible(),true);
  await p.evaluate(()=>sim.snap());assert.ok(await row('日本 02').isEnabled());
  assert.ok(await id('applyNode').isDisabled());assert.equal((await writes()).length,1);
  await click('dismiss');await done();
  console.log('PASS slow and missing confirmations request one read-only refresh, never a second selection');
}
async function locations(b){
  const {p,id,click,row,label,wait,ready,writes,done}=await scene(b,{globe:false});
  await ready();
  await p.evaluate(()=>{
    const item=(i,Selected=false)=>({Name:sim.rows[i].name,CanSelect:true,Selected,Delay:80});
    sim.send({type:'snapshot',generation:2,epoch:sim.state.epoch,enabled:false,port:17897,route:{Kind:'Other',Port:0},
      data:{Node:sim.state.selected,GlobalSelection:sim.state.selected,Mode:'global',ActiveDelay:90,MixedPort:17897,Error:'',
        Regions:[{Code:'US',Error:'',Nodes:[item(10,true)]},
          {Code:'JP',Error:'',Nodes:[item(6)]},{Code:'HK',Error:'',Nodes:[item(6)]}]}});
  });
  for(const code of ['all','JP','HK']){
    if(code!=='all')await p.locator('#nodeTabs [data-code='+code+']').click();
    await row('日本 02').hover();await wait('hover');
    assert.equal(await label('linkPlace'),'地区未知');assert.notEqual(await id('earth').getAttribute('data-duet'),'candidate');
    assert.match(await label('linkHint'),/唯一地区/);
  }
  assert.deepEqual(await writes(),[]);
  await click('dismiss');await done();
  console.log('PASS duplicate node memberships never invent a location, even with a region filter');
}
async function panels(b){
  const {p,id,click,key,wait,ready,row,writes,same,done}=await scene(b,{globe:false});
  await ready();await click('dismiss');
  await click('profilesNav');await click('nodesNav');await same(true);
  await id('nodeQuery').fill('日本 02');await row('日本 02').click();
  await click('linkEdit');await id('mapEditor').waitFor({state:'visible'});
  assert.ok(await id('city').isVisible());await click('cancelMap');await wait('selected');
  await click('dismiss');await same(false);assert.ok(await id('profilesPage').isVisible());
  await click('overview');await enterProfessional(p);await click('pickNode');await id('nodeQuery').fill('日本 02');
  await row('日本 02').click();await key('Control+/');await id('keysPage').waitFor({state:'visible'});
  await key('Escape');await wait('selected');await same(true);
  await click('dismiss');await same(false);
  assert.deepEqual(await writes(),[]);await done();
  console.log('PASS opening from other pages, nested shortcuts, focus return and globe restoration');
}
async function freshness(b){
  const {p,id,click,row,ready,writes,done}=await scene(b,{seed:0,globe:false});
  await p.evaluate(()=>{
    const sampleAt=Date.now()-15*60000+5000;
    window.mockTime=sampleAt+15*60000-5000;
    Date.now=()=>window.mockTime;
    sim.snap(sampleAt);
    const rank=OrbitQuality.rank;
    window.ranks=0;
    OrbitQuality.rank=(...args)=>{window.ranks++;return rank(...args)};
  });
  const times=()=>p.evaluate(()=>ranks);
  await ready();await id('nodeQuery').fill('日本 02');
  const initial=await times();
  assert.ok(await id('recommendation').isVisible());
  await row('日本 02').click();await click('cancelChoice');
  assert.equal(await times(),initial,'a radio change does not rerank the page');
  await p.evaluate(()=>{window.mockTime+=5000;sim.update()});
  assert.equal(await times(),initial);
  assert.ok(await id('recommendation').isVisible(),'last eligible millisecond');
  await p.evaluate(()=>{window.mockTime++;sim.update()});
  assert.ok(await times()>initial);
  assert.ok(await id('recommendation').isHidden(),'an expired rating is not reused');
  await p.evaluate(()=>{sim.rows[6].delay=160;sim.snap(Date.now()-6000)});
  assert.match(await row('日本 02').innerText(),/160 ms/);
  assert.ok(await id('recommendation').isVisible());
  const beforeHide=await times();
  await p.evaluate(()=>{sim.window(true);sim.window(false)});
  assert.ok(await times()>beforeHide);
  await p.locator('.node-fav').first().click();await click('nodesSaved');
  assert.ok(await row('日本 02').isVisible());
  await p.locator('.node-fav').first().click();
  assert.equal(await row('日本 02').count(),0);
  assert.deepEqual(await writes(),[]);await done();
  console.log('PASS reuse, inclusive 15-minute eligibility, expiry, latest sample, release on hide and favorites filter');
}
(async()=>{
  const b=await start();
  try{
    await practice(b,true);await practice(b,false);await confirmations(b);await changes(b);
    await timeout(b);await locations(b);await panels(b);await freshness(b);
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
