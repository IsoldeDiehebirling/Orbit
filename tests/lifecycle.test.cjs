'use strict';
const {enterProfessional,start,setup}=require('./scenario.cjs'),assert=require('node:assert/strict');
async function welcome(browser){
 const {page:p,id,click,key,done}=await setup(browser,{gate:true,globe:false,width:922,height:560});
 try{
   const calls=()=>p.evaluate(()=>sim.queue.filter(x=>x.action==='openLibrary'||x.action==='recover'));
   await click('launchMain');assert(await id('clientDialog').isVisible());
   await p.evaluate(()=>sim.window(false,true));
   assert.equal(await p.locator('dialog[open]').count(),0);
   assert.equal(await p.evaluate(()=>document.activeElement===document.getElementById('mini')),true);
   await p.evaluate(()=>{sim.window(false);sim.state.lease='recoverable';sim.update()});
   assert(await id('launchProxy').isVisible());assert(!await id('hostShortcuts').isVisible());
   await click('launchProxy');assert.match(await id('clQuestion').textContent(),/核对/);
   await key('Escape');await click('profilesNav');
   assert.match(await id('clientBanner').textContent(),/未正常结束/);assert.match(await id('systemProxy').getAttribute('title'),/恢复/);
   await p.evaluate(()=>{sim.state.lease='conflict';sim.update()});
   assert.match(await id('clientBanner').textContent(),/外部设置/);
   assert.deepEqual(await calls(),[]);
 }finally{await done()}
}
async function late(browser){
 const {page:p,id,click,key,done}=await setup(browser,{globe:false,manual:true});
 try{
  await p.evaluate(()=>window.deferNodes=true);
  await click('profilesNav');assert.equal(await p.locator('.cl-node').count(),0);
  await key('Control+k');
  await p.evaluate(()=>{
    const req=sim.queue.findLast(m=>m.action==='nodes');
    sim.send({type:'clientNodes',id:req.id,requestId:req.requestId,nodes:sim.rows,groups:[],error:''});
  });
  await key('Escape');assert(await p.locator('.cl-node').first().isVisible());
  await id('testSite').selectOption('youtube');
  async function test(data){
    await p.locator('.cl-test').first().click();
    await p.evaluate(d=>{
      const x=sim.queue.filter(m=>m.action==='nodeTest').at(-1);
      sim.send({requestId:x.requestId,type:'nodeTest',epoch:x.epoch,...(d.error?{}:{node:x.node,id:x.id,site:x.site}),...d});
    },data);
  }
  const label=()=>p.locator('.cl-test').first().textContent();
  await test({delay:41});assert.equal(await label(),'41 ms');
  await test({error:'测试站未通',targetFailed:true});assert.equal(await label(),'未测通');
  await click('overview');await enterProfessional(p);await click('pickNode');await id('nodeQuery').fill('美国 01');await click('openInsights');
  await p.locator('.iq-scene[data-mode=video]').click();
  assert.equal(await id('iqChoose').isEnabled(),false);assert.match(await p.locator('.iq-verdict').textContent(),/未测通/);
  await key('Escape');await key('Escape');await key('Escape');
  await click('profilesNav');
  await test({delay:67});assert.equal(await label(),'67 ms');
  await test({error:'控制器错误',targetFailed:false});assert.equal(await label(),'测速');
  await test({delay:83});
  await p.evaluate(()=>{const base=Date.now();Date.now=()=>base+600001});
  await id('quickFilter').fill('美国');assert.equal(await label(),'测速');
  // Simulate a library with no members in any of the five batch regions.
  await click('overview');await enterProfessional(p);
  await p.evaluate(()=>{
    const a=sim.rows[1];
    sim.send({type:'snapshot',epoch:sim.state.epoch,generation:3,enabled:false,route:{Kind:'Other',Port:0},port:17897,
      data:{Node:a.name,Mode:'global',GlobalSelection:a.name,Error:'',Regions:[{Code:'DE',Nodes:[{Name:a.name,CanSelect:true,Selected:true,Delay:-1}]}]}});
  });
  await p.locator('.measure:visible').first().click();assert.equal(await id('testSite').inputValue(),'baseline');
  assert.equal(await p.evaluate(()=>sim.queue.filter(x=>x.type==='measure'||x.site==='baseline').length),0);
 }finally{await done()}
}
(async()=>{const browser=await start();try{
 await welcome(browser);await late(browser);
 console.log('Lifecycle: consent cancellation, proxy recovery, late rows, timeout vs error, expiry and non-batch scoring passed');
}finally{await browser.close()}})().catch(e=>{console.error(e);process.exitCode=1});
