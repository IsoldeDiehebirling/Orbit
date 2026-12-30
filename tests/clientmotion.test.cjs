'use strict';
// Synthetic profiles and replies only. scenario.cjs routes every request to local assets.
const assert=require('node:assert/strict'),{start,setup}=require('./scenario.cjs');
async function run(browser,options){
  const {page:p,id,click,key,shot,done}=await setup(browser,{size:2048,seed:1,globe:false,manual:true,...options});
  const count=action=>p.evaluate(a=>sim.queue.filter(m=>m.action===a||m.type===a).length,action);
  const focused=()=>p.evaluate(()=>document.activeElement.id||document.activeElement.classList[0]);
  const pos=()=>p.evaluate(()=>Number(document.activeElement.closest('.cl-node')?.getAttribute('aria-posinset')));
  const fresh=()=>p.evaluate(()=>{for(let i=0;i<5;i++)sim.update()});
  const query=id('quickFilter'),view=id('clNodeList');
  const readings=p.locator('.cl-test'),pins=p.locator('.cl-pin');
  const finish=delay=>p.evaluate(delay=>{
    const job=sim.queue.filter(x=>x.action==='nodeTest').at(-1);
    sim.send({...job,type:'nodeTest',delay,error:''});
  },delay);
  try{
    if(options.eco){await click('options');await id('quality').selectOption('eco');await key('Escape')}
    await p.evaluate(()=>{window.deferNodes=true;sim.card.selected=sim.state.selected=sim.rows.at(-1).name;sim.update()});
    await click('profilesNav');
    assert.equal(await view.getAttribute('aria-busy'),'true');
    await key('Control+f');await query.fill('日本');
    await p.evaluate(()=>{
      const req=sim.queue.filter(x=>x.action==='nodes').at(-1);
      sim.send({...req,type:'clientNodes',nodes:sim.rows,error:''});
      sim.send({...req,type:'clientNodes',nodes:[],error:'重复的旧回复'});
    });
    assert.match(await id('clVisibleCount').textContent(),/^410 \/ 2048/);
    assert.equal(await view.getAttribute('aria-busy'),'false');
    await p.evaluate(()=>{
      const input=document.getElementById('quickFilter');
      input.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true}));
      input.value='ribenz';input.dispatchEvent(new InputEvent('input',{isComposing:true,bubbles:true}));
      for(const key of ['Escape','ArrowDown','Enter'])input.dispatchEvent(new KeyboardEvent('keydown',{key,bubbles:true,cancelable:true}));
      sim.update();
    });
    assert.equal(await focused(),'quickFilter');assert.equal(await query.inputValue(),'ribenz');
    assert.match(await id('clVisibleCount').textContent(),/^410 \/ 2048/);
    await p.evaluate(()=>{
      const input=document.getElementById('quickFilter');
      input.value='ＶＬＥＳＳ　日本';input.dispatchEvent(new CompositionEvent('compositionend',{bubbles:true}));
      input.dispatchEvent(new InputEvent('input',{bubbles:true}));
    });
    assert.match(await id('clVisibleCount').textContent(),/^103 \/ 2048/);
    await id('quickRegion').selectOption('JP');await click('quickClear');
    assert.equal(await focused(),'quickFilter');assert.equal(await id('quickRegion').inputValue(),'JP');
    assert.equal(await id('quickClear').isHidden(),true);
    await query.fill('欧洲备用');await key('ArrowDown');await fresh();
    assert.equal(await focused(),'cl-link');assert.ok(await id('profilesPage').isVisible());
    await id('notice').waitFor({state:'hidden'});
    await shot('proxy-clear');await key('Enter');
    assert.equal(await focused(),'quickFilter');assert.equal(await id('quickRegion').inputValue(),'');
    assert.equal(await query.inputValue(),'');assert.match(await id('clVisibleCount').textContent(),/^2048 \/ 2048/);
    await key('ArrowUp');assert.equal(await pos(),2048);
    assert.equal(await focused(),'cl-node','disabled current action must not select a different command');
    await key('Enter');await key('ArrowUp');assert.equal(await focused(),'cl-use');
    await key('ArrowLeft');assert.equal(await focused(),'cl-test');await key('ArrowLeft');assert.equal(await focused(),'cl-pin');
    await key('Home');assert.equal(await pos(),1);await key('ArrowUp');assert.equal(await focused(),'quickFilter');
    await query.fill('日本');await click('quickLocate');assert.equal(await pos(),2048);
    assert.equal(await query.inputValue(),'');assert.ok(await p.locator('.cl-current:focus').count());
    await p.evaluate(()=>{
      window.located=document.activeElement;
      const view=document.getElementById('clNodeList');
      window.stable=new MutationObserver(()=>{});stable.observe(view,{childList:true,subtree:true});
      for(let i=0;i<12;i++)sim.update();
      window.changes=stable.takeRecords().length;stable.disconnect();
    });
    assert.equal(await p.evaluate(()=>located===document.activeElement&&changes===0),true,'no row replacement during repeated refresh');
    await shot('proxy-locate');
    if(options.width===922){
      for(const [width,height] of [[1440,920],[1680,960],[922,560]]){
        await p.setViewportSize({width,height});
        await p.waitForFunction(()=>{
          const list=document.getElementById('clNodeList').getBoundingClientRect(),row=located.getBoundingClientRect();
          return located===document.activeElement&&row.top>=list.top-1&&row.bottom<=list.bottom+1;
        });
      }
    }
    assert.deepEqual(await Promise.all(['pick','pin','nodeTest','select','takeover','start'].map(count)),[0,0,0,0,0,0]);
    // Changing the mode under a held button must not turn an intended confirmation into a direct pick.
    await key('Home');const use=p.locator('.cl-use').first(),box=await use.boundingBox();
    await p.mouse.move(box.x+box.width/2,box.y+box.height/2);await p.mouse.down();
    await p.evaluate(()=>{sim.state.mode='direct';sim.update()});await p.mouse.up();
    assert.equal(await count('pick'),0);assert.equal(await id('clientDialog').isVisible(),false);
    await p.evaluate(()=>{sim.state.mode='global';sim.update()});
    await use.focus();await p.keyboard.down('Space');
    await p.evaluate(()=>{sim.state.mode='direct';sim.update()});await p.keyboard.up('Space');
    assert.equal(await count('pick'),0);assert.equal(await id('clientDialog').isVisible(),false);
    await p.evaluate(()=>{sim.state.mode='global';sim.update()});
    await id('quickSort').selectOption('latency');await readings.first().focus();await key('End');await key('ArrowUp');
    await p.evaluate(()=>{window.measured=document.activeElement});await key('Enter');await fresh();
    assert.equal(await count('nodeTest'),1);assert.equal(await focused(),'cl-node');
    assert.equal(await p.evaluate(()=>measured.getAttribute('aria-busy')),'true');
    await p.evaluate(()=>{
      const job=sim.queue.filter(x=>x.action==='nodeTest').at(-1);
      for(const wrong of [{site:'baseline'},{node:'其他节点'},{epoch:job.epoch-1},{id:'其他配置'}])
        sim.send({...job,type:'nodeTest',delay:1,...wrong});
    });
    assert.equal(await p.evaluate(()=>measured.disabled&&measured.textContent==='检测中'),true);
    if(options.eco||options.reducedMotion==='reduce'){
      assert.equal(await view.evaluate(e=>e.getAnimations({subtree:true}).length),0);
    }else assert.ok(await view.evaluate(e=>e.getAnimations({subtree:true}).some(a=>a.animationName==='cl-measure')));
    await shot('proxy-measuring');await finish(76);await fresh();
    assert.equal(await p.evaluate(()=>measured===document.activeElement),true);
    assert.equal(await pos(),1);assert.match(await id('clHint').textContent(),/76 ms/);
    assert.equal(await readings.first().textContent(),'76 ms');assert.equal(await id('clHint').getAttribute('data-tone'),'ok');
    await shot('proxy-result');
    await readings.nth(1).click();await query.focus();await finish(39);await fresh();
    assert.equal(await focused(),'quickFilter','a late result must not steal focus');
    await readings.nth(2).click();await id('testSite').selectOption('youtube');await finish(19);
    assert.doesNotMatch(await id('clHint').textContent(),/19 ms/);
    await readings.first().click();
    await p.evaluate(()=>{
      const {requestId,epoch}=sim.queue.filter(x=>x.action==='nodeTest').at(-1);
      sim.send({type:'nodeTest',requestId,epoch,error:'测试站未通',targetFailed:true});
    });
    await fresh();assert.match(await id('clHint').textContent(),/测试站未通/);
    await id('quickSort').selectOption('pinned');await pins.first().focus();await key('End');await key('Enter');
    await fresh();assert.equal(await count('pin'),1);assert.equal(await focused(),'cl-node');
    await p.evaluate(()=>{
      const job=sim.queue.find(x=>x.action==='pin');
      sim.card.pins=[job.node];sim.update();
      sim.send({...job,type:'clientResult',ok:true,message:'已固定到托盘'});
    });
    await fresh();assert.equal(await pos(),1);assert.equal(await focused(),'cl-pin');
    assert.equal(await pins.first().getAttribute('aria-pressed'),'true');
    assert.equal(await view.evaluate(e=>e.getAnimations({subtree:true}).some(a=>a.animationName==='cl-measure')),false);
    assert.equal(await p.locator('.cl-node').count()<40,true);
    assert.equal(await view.evaluate(e=>e.scrollWidth<=e.clientWidth+1),true);
    assert.deepEqual(await Promise.all(['pick','pin','nodeTest','select','takeover','start'].map(count)),[0,1,4,0,0,0]);
    console.log('PASS proxy: IME, late nodes, clear, 2048-row keys, stable refresh, held click, sorted pins and measurements',options.theme);
  }catch(error){await shot('proxy-failure');throw error}finally{await done()}
}
(async()=>{
  const browser=await start();
  try{
    await run(browser,{width:1440,height:920,theme:'midnight'});
    await run(browser,{width:922,height:560,theme:'glacier',reducedMotion:'reduce'});
    await run(browser,{width:1120,height:675,theme:'space',eco:true});
  }finally{await browser.close()}
})().catch(error=>{console.error(error);process.exitCode=1});
