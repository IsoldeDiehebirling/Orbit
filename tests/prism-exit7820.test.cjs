'use strict';
const {launch,open,connectionOption,assert,path,qa}=require('./prism-host.cjs');
(async()=>{
  const b=await launch();
  try{
    const p=await open(b,{width:1160,height:708,lease:'external',mode:'global',write:false,dark:true,timeout:6000});
    const state=x=>p.evaluate(o=>{Object.assign(qa.s,o);qa.update()},x);
    const review={name:'Clash Verge',port:7897,local:true,ready:true,canWaitExit:true,reason:''};
    const external={lease:'external',exitReview:null,proxyReview:review,takeoverKey:'a'.repeat(32)};
    const off={lease:'off',proxyReview:{ready:true,port:0,name:'',local:false,reason:''},takeoverKey:'b'.repeat(32)};
    const result=async(requestId,phase)=>{
      const receipt={requestId,exitTicket:'e'.repeat(32),offKey:off.takeoverKey,remainingMs:118000};
      await p.evaluate(m=>qa.send(m),{type:'clashExitResult',phase,...receipt});
      if(phase==='ready')await state({exitReview:receipt});
    };
    const start=async()=>{
      await state(external);
      await connectionOption(p,'.pm-system .pm-switch');
      await p.locator('#clientDialog[open][data-handoff]').waitFor();
      await p.locator('.cl-wait-exit').click();
      const msg=await p.evaluate(()=>qa.calls.filter(m=>m.type==='clashExit'&&m.action==='prepare').at(-1));
      assert.equal(msg.takeoverKey,external.takeoverKey);
      assert.equal(Object.keys(msg).length,5);
      return msg.requestId;
    };
    const yes=p.locator('#clAccept'),no=p.locator('#clCancel');
    const switches=()=>p.evaluate(()=>qa.calls.filter(m=>m.action==='takeover'));
    const shot=async tag=>{
      await p.waitForTimeout(340);await p.locator('#clientDialog').screenshot({path:path.join(qa,'exit-'+tag+'.png')});
      assert(!await p.locator('#clQuestion').evaluate(e=>e.scrollWidth>e.clientWidth+1));
    };
    for(const failure of ['changed','unavailable','cancelled','expired']){
      let id=await start();
      assert(await yes.isDisabled());
      await result(id,failure);assert(await yes.isDisabled());
      await result(id,'ready');assert(await yes.isDisabled());
      await no.click();assert.equal((await switches()).length,0);
      assert(await p.evaluate(id=>qa.calls.some(m=>m.type==='clashExit'&&m.action==='cancel'&&m.requestId===id),id));
    }
    let id=await start();await result(id,'waiting');await shot('waiting');
    await state(off);assert(await yes.isDisabled());await result(id-1,'ready');assert(await yes.isDisabled());
    await result(id,'ready');assert(await yes.isEnabled());await shot('ready');
    await state(external);assert(await yes.isDisabled());await no.click();
    id=await start();await result(id,'waiting');await state({...off,epoch:7});
    await result(id,'ready');assert.equal(await p.locator('#clientDialog[open]').count(),0);
    assert.equal((await switches()).length,0);
    await p.setViewportSize({width:820,height:535});
    id=await start();await result(id,'waiting');await state(off);await result(id,'ready');
    assert(await yes.isEnabled());await shot('small');
    assert.equal((await switches()).length,0);await yes.click();
    const mutations=await switches();assert.equal(mutations.length,1);
    assert.equal(mutations[0].exitTicket,'e'.repeat(32));assert.equal(mutations[0].takeoverKey,off.takeoverKey);
    assert.equal(mutations[0].lease,'off');assert.equal(Object.keys(mutations[0]).length,10);
    console.log('PASS prepared exit, cancellation, change, timeout, delayed replies, fresh confirmation, two sizes');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
