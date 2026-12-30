'use strict';
// Desktop touch and scaling regression. Dimensions are the WebView's CSS viewport.
const assert=require('node:assert/strict'),{start,setup}=require('./scenario.cjs');
(async()=>{const b=await start();try{
for (const gate of [true,false]){
 const {page:p,id,click,done}=await setup(b,{width:922,height:560,gate,profile:!gate,run:!gate,manual:true,globe:false,seed:1,size:166,hasTouch:true,deviceScaleFactor:1.5,reducedMotion:'reduce'});
 if(gate){
   await id('launchPath').tap();await id('nextSample').tap();await p.locator('#sampleStops button').nth(3).tap();await click('launchOrigin');await id('pointName').fill('临时起点的名称共计超长二十二个字母的测试');await click('saveOrigin');
 }else{
   await p.evaluate(()=>{sim.rows[2].name='[一线专供] 非常非常长的节点名字 · 日本东京通信高速海外 18 · 固定 · VIP专用线路 · 世界';sim.snap()});
   await click('nodesNav');await id('nodeOrder').selectOption('delay');
   await p.locator('.node-line .node-row:enabled').first().tap();await p.locator('.node-line .node-fav').first().tap();
 }
 for(const [width,height] of [[1280,844],[1600,900],[1024,684],[922,560],[910,520],[852,490],[800,458],[768,440],[1380,492],[1920,540],[2400,1250]]){
   await p.setViewportSize({width,height});await p.evaluate(()=>new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(done))));
   const m=await p.evaluate(g=>{
      const $=id=>document.getElementById(id),box=id=>$(id).getBoundingClientRect();
      const probe=id=>{if(!$(id)||!$(id).getClientRects().length)return ['missing-'+id];const r=box(id);const at=document.elementFromPoint((r.left+r.right)/2,(r.top+r.bottom)/2);return r.x<0||r.right>innerWidth+1||r.top<-.5||r.bottom>innerHeight+1||!$(id).contains(at)?[id+'@'+Math.round(r.bottom)]:[]};
      const bad=(g?['pickSample','endSample','launchOrigin','prevSample','nextSample','sampleStops','hostMap','hostShortcuts','hostInsights']:['nodeQuery','nodeOrder','nodesSaved','openInsights','nodeList','applyNode','cancelChoice']).flatMap(probe);
      if(g&&(box('notice').height&&box('notice').bottom>$('samplePath').getBoundingClientRect().top))bad.push('notice-overlap');
      if(g&&box('launchOrigin').bottom>box('launchStatusBar').top)bad.push('launch-overlap');
      if(!g&&box('nodeList').height<84)bad.push('small-list');
      if($('top').scrollWidth>innerWidth)bad.push('nav-overflow');
      if(!g&&$('nodeConfirm').scrollWidth>$('nodeConfirm').clientWidth+3)bad.push('confirm-overflow');
      return bad;
   },gate);
   assert.deepEqual(m,[],(gate?'routes':'nodes')+' '+width+'x'+height+' '+m.join(' / '));
 }
 if(gate){
   assert.equal(await id('sampleArrival').evaluate(n=>n.scrollWidth<=n.clientWidth+1),true);
   await id('endSample').tap();
 }else{
   await id('nodeQuery').fill('VIP');
   const match=p.locator('.node-line .node-row:enabled').first();
   await match.tap();assert.match(await id('applyNode').textContent(),/VIP/);
   assert.equal(await p.evaluate(()=>sim.queue.some(m=>m.type==='select')),false);
 }
 await done();console.log('PASS 11 touch viewports at 150%, 768x440 to 2400x1250',gate?'routes and long origin':'node drawer and long label');
}
}finally{await b.close()}})().catch(e=>{console.error(e);process.exitCode=1});
