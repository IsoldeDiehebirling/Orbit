'use strict';
const assert=require('node:assert/strict'),{start,setup}=require('./scenario.cjs');
(async()=>{
 const browser=await start();
 try{
   for(const opts of [{size:2048,seed:1,width:922,height:560,theme:'glacier',globe:false},{size:40,width:1450,height:918}]){
     const {page:p,click,key,shot,id,done}=await setup(browser,opts);
     await click('profilesNav');
     const buttons=p.locator('.cl-pin');
     await buttons.first().waitFor();
     const first=buttons.nth(2);
     await first.focus();await key('Enter');
     assert.equal(await first.getAttribute('aria-pressed'),'true');
     assert.equal(await first.evaluate(e=>document.activeElement===e),true);
     const call=await p.evaluate(()=>sim.queue.find(m=>m.action==='pin'));
     assert.deepEqual(Object.keys(call).sort(),['action','confirmed','epoch','id','node','pinned','requestId','revision','type']);
     assert.equal(call.epoch,2);assert.equal(call.revision,1);assert.equal(call.pinned,true);
     await first.click();assert.equal(await first.getAttribute('aria-pressed'),'false');
     for(let i of [2,1,3,0,4,5])await buttons.nth(i).click();
     assert.equal(await buttons.nth(6).isEnabled(),false);assert.match(await buttons.nth(6).getAttribute('title'),/6/);
     assert.match(await id('clVisibleCount').textContent(),/6\/6/);
     await id('quickSort').selectOption('pinned');
     assert.deepEqual(await p.evaluate(()=>[...document.querySelectorAll('.cl-pin')].slice(0,6).map(el=>el.dataset.name)),await p.evaluate(()=>sim.card.pins));
     await shot('pinned-first');
     await buttons.first().click();
     assert.match(await id('clVisibleCount').textContent(),/5\/6/);
     assert.equal((await p.evaluate(()=>sim.queue.filter(r=>['pick','nodeTest','policy','start','takeover'].includes(r.action)||r.type==='select'))).length,0);
     await p.evaluate(()=>{sim.card.pinError='订阅已变更，暂不支持修改';sim.update()});
     assert.match(await id('clHint').textContent(),/订阅已变更/);assert.equal(await buttons.first().isEnabled(),false);
     await p.evaluate(()=>{sim.state.pinsSupported=false;sim.update()});
     assert.equal(await buttons.count(),0);assert.equal(await id('quickSort').inputValue(),'source');
     await done();
   }
   const {page:p,click,done}=await setup(browser,{manual:true,run:false});
   await click('profilesNav');const btn=p.locator('.cl-pin').first();
   await btn.click();assert.equal(await btn.isEnabled(),false);
   await p.evaluate(()=>{const job=sim.queue.find(r=>r.action==='pin');sim.send({...job,type:'clientResult',requestId:job.requestId+1,ok:true,message:'wrong'})});
   assert.equal(await btn.isEnabled(),false);
   await p.evaluate(()=>{const job=sim.queue.find(r=>r.action==='pin');sim.send({...job,type:'clientResult',ok:false,message:'更新失败'})});
   assert.equal(await btn.isEnabled(),true);assert.equal(await btn.getAttribute('aria-pressed'),'false');
   assert.equal(await p.locator('#notice').getAttribute('data-tone'),'error');
   await btn.click();await p.evaluate(()=>{sim.state.epoch++;sim.update()});
   assert.equal(await btn.isEnabled(),true);
   await done();
   console.log('Tray pin UI passed: 2048 virtual rows, limit, order, no route change, keyboard, stale result and legacy host.');
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
