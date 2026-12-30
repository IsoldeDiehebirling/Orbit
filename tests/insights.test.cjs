'use strict';
const assert=require('node:assert/strict'),{enterProfessional,start,setup}=require('./scenario.cjs');
const payload=async p=>p.evaluate(()=>sim.queue.filter(m=>m.type!=='window'&&m.type!=='ready'&&m.action!=='state'));
const trim=async p=>p.evaluate(()=>[...document.querySelectorAll('#insightsDialog,.iq-foot,.iq-controls,.iq-detail,.iq-row,.iq-rank,.iq-list-head,.title-buttons,#top,.launch-actions,.launch-links,#launchStatusBar,#clEmpty')].filter(el=>el.clientWidth&&(el.scrollWidth>el.clientWidth+2||el.scrollHeight>el.clientHeight+2)).map(el=>[el.className||el.id,el.clientWidth,el.scrollWidth,el.clientHeight,el.scrollHeight]));
async function onBoard(browser,opts){
 const {page:p,id,click,key,done,shot,issues}=await setup(browser,opts);
 try{
  const dialog=id('insightsDialog');
  assert.deepEqual(await payload(p),[]);
  await shot('welcome');assert.deepEqual(await trim(p),[]);
  await click('hostInsights');assert.equal(await dialog.isVisible(),true);
  const arc=p.locator('.iq-ring svg');
  assert((await arc.boundingBox()).width>80);
  assert.equal(await p.locator('.iq-scenes button').count(),6);
  for(const mode of ['quality','stable','meeting','video','download','ai']){
    await p.locator('.iq-scene[data-mode="'+mode+'"]').click();
    assert(await p.locator('.iq-row[aria-pressed=true]').isVisible());
    assert.deepEqual(await trim(p),[],mode);
    assert.equal((await p.locator('.iq-bar').count()),4);
    assert(!(await dialog.textContent()).match(/Infinity|undefined|NaN|null/));
  }
  for(const hours of [168,720,24]){
    await p.locator('.iq-range[data-hours="'+hours+'"]').click();
    assert.equal(await p.locator('.iq-range[aria-pressed=true]').getAttribute('data-hours'),String(hours));
  }
  await p.locator('.iq-help').click();assert(await id('iqFormula').isVisible());
  await shot('formula');
  await key('Escape');assert(!(await id('iqFormula').isVisible()));assert(await dialog.isVisible());
  await p.locator('.iq-scene[data-mode=quality]').click();await shot('evidence');
  await p.locator('.iq-row').first().focus();await key('End');
  assert.equal(await p.locator('.iq-row[aria-pressed=true]').getAttribute('data-index'),'9');
  await key('Home');await p.locator('.iq-row').filter({hasText:'美国 03'}).click();await click('iqChoose');
  assert.equal(await id('sampleTitle').textContent(),'美国 03');assert.match(await id('sampleDistance').textContent(),/上海.*美国/);
  await shot('sample03');
  await click('pickSample');assert.match(await p.locator('.iq-heading h3').textContent(),/美国 03/);
  await key('Escape');await click('endSample');assert.equal(await id('samplePath').isVisible(),false);
  await key('Control+k');await id('commandQuery').fill('评分示例');await key('Enter');
  assert(await dialog.isVisible());await key('Escape');
  assert.deepEqual(await payload(p),[]);
  await click('launchObserver');assert(await id('observerDialog').isVisible());await key('Escape');
  assert.deepEqual(await payload(p),[]);
  await click('profilesNav');assert.deepEqual(await trim(p),[]);
  await click('emptyObserver');assert.equal(await p.locator('.ob-pipe').getAttribute('aria-pressed'),'true');
  await p.locator('.ob-http').click();
  await p.locator('.ob-actions .primary').click();
  const commands=await payload(p);
  const allow=commands.find(m=>m.type==='observer'&&m.action==='start');
  assert.deepEqual(allow,{type:'observer',action:'start',confirmed:true,requestId:allow.requestId});
  await p.evaluate(requestId=>{
    const n=sim.rows[10],data={Node:n.name,Mode:'global',MixedPort:7897,Tun:false,Version:'v1.19.26',ActiveDelay:133,Regions:[{Code:'US',Nodes:[{Name:n.name,Delay:133,At:'/Date('+Date.now()+')/',Selected:true}]}]};
    sim.send({type:'observerState',requestId,active:true,error:'',data});
    sim.send({type:'observerTraffic',requestId,down:384000,up:1500});
  },allow.requestId);
  await p.locator('#observerDialog[data-stage=live] .ob-sky #earth').waitFor();
  await p.evaluate(()=>sim.window(true));assert(!await id('observerDialog').isVisible());
  assert.equal(await p.locator('#sky #earth').count(),1);
  assert.deepEqual((await payload(p)).filter(m=>m.type==='observer').at(-1),{type:'observer',action:'stop',requestId:allow.requestId});
  await p.evaluate(()=>sim.window(false));assert(!await id('observerDialog').isVisible());
  await click('overview');await enterProfessional(p);
  assert.deepEqual((await payload(p)).filter(m=>m.type!=='observer'),[]);
  if(opts.gate){
   await click('launchMain');await id('clConfirm').waitFor();assert.deepEqual((await payload(p)).filter(m=>m.type==='client'),[]);
   await shot('gate');
   await key('Escape');await click('profilesNav');await click('openLibrary');await click('clAccept');
   assert.deepEqual((await payload(p)).find(r=>r.action==='openLibrary'),{type:'client',action:'openLibrary',confirmed:true,epoch:2});
   assert(await id('clDetail').isVisible());
   assert.deepEqual((await payload(p)).filter(r=>r.type!=='observer'&&['select','start','refreshProfile','import','nodeTest','takeover','policy'].includes(r.action||r.type)),[]);
  }
  console.log('PASS welcome, 6 scenarios, scope changes, preview, observer gate, idle restore',opts.width,opts.theme);
 }catch(error){console.error('page issues',issues);throw error}
 finally{await done()}
}

async function continuity(browser){
 const {page:p,key,click,done,shot}=await setup(browser,{width:922,height:560,hostOnly:true,globe:false,theme:'glacier'});
 const focused=selector=>p.evaluate(s=>document.activeElement.matches(s),selector);
 const selected=()=>p.locator('.iq-row[aria-pressed=true]').getAttribute('data-index');
 try{
  await click('hostInsights');
  // Seek to an exact intermediate frame. No wall-clock tolerance or sleeps
  // are needed to catch a reset to zero, a stale target or a detached gauge.
  const frames=await p.evaluate(()=>{
   const get=s=>document.querySelector(s),gauges=[...document.querySelectorAll('.iq-arc,.iq-bar i')];
   const snapshot=()=>gauges.map((el,i)=>i?new DOMMatrix(getComputedStyle(el).transform).a:parseFloat(getComputedStyle(el).strokeDashoffset));
   const change=selector=>{
    const before=snapshot();get(selector).click();const after=snapshot();
    const motions=gauges.flatMap(el=>el.getAnimations());
    const total=get('.iq-ring strong').textContent,row=get('.iq-row[aria-pressed=true] .iq-value').textContent;
    const target=Number(gauges[0].style.strokeDashoffset);
    for(const motion of motions)motion.currentTime=motion.effect.getTiming().duration*.18;
    return {before,after,total,row,target,moving:motions.length,partial:snapshot(),connected:gauges.every(el=>el.isConnected)};
   };
   return ['.iq-row[data-index="4"]','.iq-row[data-index="1"]','.iq-scene[data-mode=stable]','.iq-range[data-hours="168"]'].map(change);
  });
  assert.equal(frames[0].moving,5);
  assert(frames[0].partial.every((x,i)=>x!==frames[0].before[i]));
  for(const {connected,before,after,total,row,target} of frames){
   assert(connected);assert.equal(total,row);assert(Math.abs(100-target-Number(total))<.051);
   assert(before.every((x,i)=>Math.abs(x-after[i])<.001),'each interrupted gauge starts at its visible position');
  }
  await p.locator('.iq-scene[aria-pressed=true]').focus();
  await key('End');assert(await focused('.iq-scene[data-mode=ai][aria-pressed=true]'));
  await key('ArrowRight');assert(await focused('.iq-scene[data-mode=quality][aria-pressed=true]'));
  await key('Tab');assert(await focused('.iq-range[data-hours="168"]'));
  await key('ArrowLeft');assert(await focused('.iq-range[data-hours="24"][aria-pressed=true]'));
  await key('ArrowDown');assert(await focused('.iq-row[aria-pressed=true]'));
  await key('ArrowDown');await key('PageDown');assert(await focused('.iq-row[aria-pressed=true]'));
  await key('PageUp');assert.equal(await selected(),'1');
  await p.locator('.iq-page').last().focus();await key('PageDown');
  assert(await focused('.iq-row[aria-pressed=true]'));
  await key('End');assert.equal(await selected(),'9');
  assert.equal(await p.locator('.iq-ring strong').textContent(),'—');
  assert.equal(await p.locator('.iq-arc:visible,.iq-bar i:visible').count(),0);
  await shot('score-unrated');
  await key('Home');assert.equal(await p.locator('.iq-arc:visible,.iq-bar i:visible').count(),5);
  await shot('score-keyboard');
  const stopped=await p.evaluate(()=>{
   const dialog=document.querySelector('#insightsDialog'),rows=dialog.querySelectorAll('.iq-row');
   const animations=()=>dialog.getAnimations({subtree:true}).length;
   rows[4].click();const moving=animations();
   OrbitMotion.suspend(true);const background=animations();
   rows[0].click();const hidden=animations();
   OrbitMotion.suspend(false);OrbitMotion.configure('system','eco');
   rows[4].click();const eco=animations();
   OrbitMotion.configure('system','balanced');
   rows[1].click();const resumed=animations();
   dialog.querySelector('.iq-close').click();
   return {moving,background,hidden,eco,resumed,closed:animations()};
  });
  assert(stopped.moving>0&&stopped.resumed>0);
  for(const key of ['background','hidden','eco','closed'])assert.equal(stopped[key],0,key);
  assert(await focused('#hostInsights'));
  const sparse=await p.evaluate(()=>{
   const list=OrbitInsights.sampleRoutes(),node={...list[0],CanSelect:true,Delay:50,metrics:{samples:4,mean:50,success:100,jitter:2}};
   let rows=[node];
   const panel=new OrbitInsights({data:()=>({rows,key:'local',allow:true})});
   panel.open();
   const history=panel.summary.innerText;panel.action.focus();
   rows=[{...node,Delay:-1,metrics:{samples:0}}];panel.refresh();
   const noSamples=panel.summary.innerText,rowFocused=document.activeElement.matches('.iq-row[aria-pressed=true]');
   rows=[];panel.refresh();
   const empty=panel.action.disabled&&!panel.summary.querySelector('.iq-ring,.iq-bar')&&document.activeElement.matches('.iq-scene[aria-pressed=true]');
   panel.close();return {history,noSamples,rowFocused,empty};
  });
  assert.match(sparse.history,/4 次测速/);assert.match(sparse.history,/平均延迟 50 ms/);
  assert.match(sparse.noSamples,/暂无样本/);assert.doesNotMatch(sparse.noSamples,/0\/0/);
  assert(sparse.rowFocused&&sparse.empty);
  assert.deepEqual(await payload(p),[]);
  console.log('PASS interrupted score transitions, immediate labels, segmented controls, keyboard paging, unrated and suspended views');
 }finally{await done()}
}

async function bound(browser){
 const {page:p,id,click,key,shot,done}=await setup(browser,{width:1320,height:868});
 try{
  const scene=mode=>p.locator('.iq-scene[data-mode='+mode+']').click();
  // The 5.0 home page reads the active subscription once, before any interaction.
  const initial=await payload(p);
  assert.deepEqual(initial,[{type:'client',action:'nodes',id:'synth',requestId:1,epoch:2}]);
  await key('Control+k');await id('commandQuery').fill('JP02');await key('Enter');
  assert.equal(await id('applyNode').isEnabled(),true);assert.match(await id('applyNode').textContent(),/日本 02/);
  await key('Escape');
  await click('pickNode');await click('openInsights');
  assert.match(await p.locator('.iq-readings').textContent(),/8\/8/);
  assert.match(await p.locator('.iq-heading h3').textContent(),/日本 02/);
  await shot('live-quality');
  await scene('video');assert.match(await p.locator('.iq-explain').textContent(),/近 10 分钟未测/);
  assert.deepEqual(await payload(p),initial);
  await click('iqChoose');assert(await id('applyNode').isEnabled());assert.deepEqual(await payload(p),initial);
  await key('Escape');await click('profilesNav');
  await id('testSite').selectOption('youtube');await p.locator('.cl-test').nth(4).click();
  await p.waitForFunction(()=>document.querySelector('#clHint').textContent.includes('81 ms'));
  await click('overview');await enterProfessional(p);await click('pickNode');await click('openInsights');await scene('video');
  assert.match(await p.locator('.iq-heading h3').textContent(),/新加坡 01/);
  assert.match(await p.locator('.iq-explain').textContent(),/YouTube · 81 ms/);
  await scene('ai');assert.match(await p.locator('.iq-explain').textContent(),/近 10 分钟未测/);
  await scene('quality');await p.locator('.iq-row').first().focus();await key('End');
  assert.equal(await id('iqChoose').isEnabled(),false);
  await key('Home');
  await p.evaluate(()=>sim.send({type:'qualityKeys',id:'synth',epoch:1,entries:[]}));
  await scene('meeting');assert(await id('iqChoose').isEnabled(),'wrong epoch ignored');
  await p.evaluate(()=>sim.send({type:'qualityKeys',id:'other',epoch:2,entries:[]}));
  await scene('stable');assert(await id('iqChoose').isEnabled(),'unrelated profile ignored');
  await p.evaluate(()=>sim.send({type:'qualityKeys',id:'synth',epoch:2,entries:[]}));
  // Validation is repeated on submit even if data changed immediately before a click.
  await p.evaluate(()=>document.getElementById('iqChoose')?.click());
  assert.equal(await id('applyNode').isEnabled(),false);
  assert.equal(await id('iqChoose').isEnabled(),false);
  assert.equal((await payload(p)).filter(x=>x.type==='select').length,0);
  await p.evaluate(()=>{sim.state.epoch++;sim.state.running=false;sim.state.profileId='';sim.update()});
  assert.equal(await id('insightsDialog').isVisible(),false);
  assert.equal(await id('drawer').isVisible(),false);
  console.log('PASS live scoring, explicit single-site evidence, stale scope, consent boundaries and local-only commands');
 }finally{await done()}
}
async function large(browser){
 const {page:p,key,click,done}=await setup(browser,{size:2048,seed:1,width:922,height:560,globe:false,motion:'reduce'});
 try{
  await click('pickNode');await click('openInsights');
  assert.match(await p.locator('.iq-list-head').textContent(),/2048/);
  assert.match(await p.locator('.iq-note').textContent(),/超出容量/);
  assert.equal(await p.locator('.iq-ring strong').textContent(),'—');
  assert.match(await p.locator('.iq-verdict').textContent(),/样本不足/);
  await p.locator('.iq-row').first().focus();await key('End');
  assert.equal(await p.locator('.iq-row[aria-pressed=true]').getAttribute('data-index'),'2047');
  assert(await p.locator('.iq-row').count()<16);
  assert.deepEqual(await trim(p),[]);
  await key('Home');await key('PageDown');
  const selected=await p.locator('.iq-heading h3').textContent();
  await p.setViewportSize({width:1490,height:956});
  await p.waitForTimeout(150);
  assert.equal(await p.locator('.iq-row[aria-pressed=true] strong').textContent(),selected);
  assert.deepEqual(await trim(p),[]);
  assert.equal(await p.evaluate(()=>document.getAnimations().filter(a=>a.playState==='running').length),0);
  await key('Escape');await key('Escape');await key('Control+k');await p.locator('#commandQuery').fill('美国03');
  await key('Enter');assert(await p.locator('#profileDialog[open],#compareDialog[open]').count()>0);
  assert.equal((await payload(p)).filter(x=>x.type==='select').length,0);
  console.log('PASS 2048-node clipping, pagination, resize, Ctrl+K current route and reduced motion');
 }finally{await done()}
}
(async()=>{
 const browser=await start();
 try{
   for(const opts of [{gate:true,width:1456,height:926,theme:'midnight'},
          {gate:true,width:922,height:560,theme:'aurora',globe:false},
          {hostOnly:true,width:922,height:560,theme:'glacier',globe:false},
          {hostOnly:true,width:1200,height:800,theme:'tactical',motion:'reduce'},
          {hostOnly:true,width:1340,height:864,theme:'space'}])
     await onBoard(browser,opts);
   await continuity(browser);await bound(browser);await large(browser);
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
