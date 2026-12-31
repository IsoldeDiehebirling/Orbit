'use strict';
// An isolated UI and fake message bridge. Never contacts a real provider.
const {launch,open,click,assert,shot}=require('./prism-host.cjs');
const enable=p=>p.evaluate(()=>qa.send({type:'windowState',lineCheck:true,hidden:false,compact:false,fullscreen:false}));
const pass=delay=>({phase:'ok',status:204,timeout:false,delay});
const picture=async(p,name)=>{if(process.env.ORBIT_RANK_SHOTS)await shot(p,'ranking-'+name)};
const changed=p=>p.evaluate(()=>qa.calls.filter(m=>m.type==='standby'||m.type==='lineCheck'||
  m.type==='client'&&['pick','pin','start','takeover'].includes(m.action)).length);
(async()=>{
 const b=await launch();
 try{
  const p=await open(b,{width:1152,height:756,write:true,freeze:true,count:38,timeout:7500});
  const tap=sel=>p.locator(sel).first().click(),close=()=>p.keyboard.press('Escape');
  const scope=p.locator('.sm-scope'),pref=p.locator('.pm-rank-settings'),list=p.locator('.pc-option');
  const fit=selector=>p.waitForFunction(s=>{
    const nodes=Array.from(document.querySelectorAll(s));
    return nodes.length&&nodes.every(n=>n.scrollWidth<=n.clientWidth+1&&n.getBoundingClientRect().right<=innerWidth+1);
  },selector);
  await enable(p);await click(p,'smart');
  await tap('.sm-mode:nth-child(2)');await scope.selectOption('JP');
  assert.equal(await p.locator('.sm-grade').count(),0);
  await picture(p,'empty');
  for(const width of [320,390,550,1110]){
    await p.setViewportSize({width,height:width<500?535:745});
    await fit('.sm-body,.sm-preferences,.sm-choices,.sm-range,.sm-foot');
    if(width===390)await picture(p,'phone');
  }
  assert.equal(await changed(p),0);
  await tap('.sm-primary');
  assert.equal(await p.locator('.pc-pill').count(),0,'out-of-scope current line must stay unselected');
  assert.ok(await list.count()>=2);assert.match(await p.locator('.pc-sub').textContent(),/日本/);
  assert.ok((await list.allTextContents()).every(name=>/日本|东京/.test(name)));
  await list.nth(0).click();await list.nth(1).click();
  assert.equal(await changed(p),0);await tap('.pc-primary');
  const request=await p.evaluate(()=>qa.calls.find(m=>m.type==='lineCheck'));
  assert.equal(request.rounds,3);assert.equal(request.lines.length,2);
  // The native latency winner is #0, but #1 has much lower jitter.
  const rows=[[19,45,71],[62,63,64]].map((series,slot)=>({slot,google:series.map(pass),cloudflare:series.map(n=>pass(n+3))}));
  await p.evaluate(({epoch,ticket,rows})=>{
    const base={type:'lineCheckResult',epoch,ticket};
    qa.send({...base,phase:'start'});qa.send({...base,phase:'done',rows,at:Date.now(),best:0});
  },{...request,rows});
  assert.match(await p.locator('.pc-summary-title').textContent(),/稳定推荐.*东京/);
  assert.equal(await p.locator('.pc-result[data-winner=true]').getAttribute('data-n'),'1');
  await tap('.pc-ranking');await p.locator('.sm-grade').waitFor();
  assert.match(await p.locator('.sm-name').textContent(),/东京/);
  assert.equal(await p.locator('.sm-points').count(),2);
  await picture(p,'scores');await scope.selectOption('SG');
  assert.equal(await p.locator('.sm-grade').count(),0);
  await scope.selectOption('favorites');
  assert.equal(await p.locator('.sm-points').count(),1);
  await close();await click(p,'routes');await tap('[data-scope=best]');
  assert.equal(await p.locator('.pm-lineitem[data-proof]').count(),1);
  assert.match(await pref.getAttribute('aria-label'),/稳定.*仅收藏/);
  for(const width of [320,390,830,1152]){
    await p.setViewportSize({width,height:740});await fit('.pm-find-tools,.pm-scopes,.pm-filterbar');
  }
  await picture(p,'routes');await pref.click();await scope.selectOption('JP');await close();
  await p.waitForFunction(()=>document.querySelectorAll('.pm-lineitem[data-proof]').length===2);
  await tap('[data-scope=all]');await tap('.pm-line-entry');
  assert.ok(await list.count()>20,'manual testing still covers other regions');
  await close();assert.equal(await changed(p),1);
  assert.deepEqual(await p.evaluate(()=>JSON.parse(localStorage.getItem('orbit.prism.ranking.1'))),{mode:'stable',scope:'JP'});
  await p.reload();await enable(p);await click(p,'smart');assert.equal(await scope.inputValue(),'JP');
  assert.equal(await p.locator('.sm-mode[aria-pressed=true]').textContent(),'稳定');
  assert.equal(await p.locator('.sm-grade').count(),0,'no persisted sample');
  await scope.selectOption('favorites');
  await p.evaluate(()=>{qa.profiles[0].pins=[];qa.update()});
  await p.locator('.sm-primary',{hasText:'去收藏线路'}).waitFor();
  await tap('.sm-primary');await p.locator('.pm-line-star').first().waitFor();
  assert.equal(await changed(p),0);assert.deepEqual(p.errors,[]);await p.close();
  const idle=await open(b,{state:'idle',width:1180,height:760,write:true,freeze:true,count:37});
  await enable(idle);await click(idle,'dailySuggest');
  const pills=idle.locator('.pc-pill');
  assert.equal(await pills.count(),3);
  assert.deepEqual((await pills.allTextContents()).map(s=>s.trim().slice(0,2)),['美国','香港','日本']);
  assert.equal(await idle.locator('.pc-round[aria-pressed=true]').getAttribute('data-rounds'),'3');
  await picture(idle,'starter');
  await idle.keyboard.press('Escape');await click(idle,'smart');
  await idle.locator('.sm-scope').selectOption('JP');await idle.keyboard.press('Escape');await click(idle,'dailySuggest');
  assert.equal(await pills.count(),3);
  assert.ok((await pills.allTextContents()).every(name=>/日本|东京/.test(name)));
  assert.equal(await changed(idle),0);assert.deepEqual(idle.errors,[]);
  await idle.close();
  // Only the current revision and an explicit foreground gesture may continue
  // from the measured winner to Start. Takeover always needs another review.
  for(const scenario of ['different','same','expired','changed','staleReply']){
   const z=await open(b,{state:'idle',width:1130,height:752,write:scenario!=='staleReply',freeze:true,lease:'off',count:37,timeout:6000});
   await enable(z);await click(z,'dailySuggest');await z.click('.pc-primary');
   const request=await z.evaluate(()=>qa.calls.find(m=>m.type==='lineCheck'));
   assert.equal(request.lines.length,3);const winner=scenario==='same'?0:1;
   const samples=request.lines.map((r,slot)=>{const seq=[0,1,2].map(i=>pass(slot===winner?35+i:150+slot+i));return {slot,google:seq,cloudflare:seq}});
   await z.evaluate(({request,winner,samples})=>{
     const {epoch,ticket}=request,base={type:'lineCheckResult',epoch,ticket};
     qa.send({...base,phase:'start'});qa.send({...base,phase:'done',at:Date.now(),rows:samples,best:winner});
   },{request,winner,samples});
   await z.locator('.pc-connect').waitFor({state:'visible',timeout:4000});
   if(scenario==='different'){
     await picture(z,'connect699');
     for(const width of [390,320,1130]){
       await z.setViewportSize({width,height:width<600?570:752});
       const good=await z.locator('.pc-connect').evaluate(e=>{const r=e.getBoundingClientRect();return r.left>=0&&r.right<=innerWidth+1&&r.bottom<=innerHeight+1});
       assert.ok(good,'visible action at '+width);if(width===390)await picture(z,'connect699-phone');
     }
   }
   if(scenario==='expired')await z.evaluate(()=>qa.tick(300001));
   if(scenario==='changed')await z.evaluate(()=>{qa.s.profiles[0].revision++;qa.update()});
   if(scenario!=='changed')await z.click('.pc-connect',{timeout:3000});
   if(scenario==='staleReply')await z.evaluate(()=>{
      const r=qa.calls.find(c=>c.action==='pick');qa.s.profiles[0].selected=r.node;qa.s.profiles[0].revision++;qa.update();
      qa.send({type:'clientResult',action:'pick',ok:true,id:r.id,requestId:r.requestId,linkRevision:r.revision});
   });
   if(scenario==='same'||scenario==='different'){
     await z.locator('#clientDialog[open] #clQuestion').waitFor({timeout:3500});
     const starts=await z.evaluate(()=>qa.calls.filter(c=>c.action==='start'));assert.equal(starts.length,1);
     assert.equal(await z.evaluate(()=>qa.s.selected),request.lines[winner].node);
     await z.keyboard.press('Escape');
   }else{await z.waitForTimeout(110);assert.equal(await z.evaluate(()=>qa.calls.some(c=>c.action==='start')),false)}
   assert.equal(await z.evaluate(()=>qa.calls.some(c=>c.action==='takeover')),false);assert.deepEqual(z.errors,[]);await z.close();
  }
  console.log('PASS measured startup, same/different, expiry, revision, cancel and stale reply');
  console.log('PASS saved recommendation scope, restricted probes, measured-only ranking, favorites, widths and editable starter');
 }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
