'use strict';
// Exercise the same selector against two isolated data sources: in-app
// practice routes and a local synthetic host. No network or proxy is needed.
const assert=require('node:assert/strict');
const {start,setup}=require('./scenario.cjs');
const row=name=>'.node-row[data-name$="'+name+'"]';
const chip=code=>'#linkSpace .oc-chip[data-code="'+code+'"]';
const writes=p=>p.evaluate(()=>sim.queue.filter(m=>m.type==='select'||m.type==='observer'||
  m.type==='client'&&['start','switch','apply','openLibrary','pin','nodeTest'].includes(m.action)));
const settled=async p=>{
  await p.waitForFunction(()=>!document.getElementById('earth').dataset.flying);
  await p.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))));
};

async function practice(browser,globe){
  const h=await setup(browser,{width:1360,height:840,globe,gate:true,manual:true,
    theme:globe?'midnight':'glacier',motion:'reduce'});
  const {page:p,id,click,key,done}=h;
  const el=s=>p.locator(s);
  const pressed=name=>id(name).getAttribute('aria-pressed');
  try{
    const before=await p.evaluate(()=>{
      window.earthBefore=document.getElementById('earth');
      return [earthBefore.tabIndex,earthBefore.getAttribute('aria-label'),JSON.stringify(localStorage)];
    });
    await click('launchLink');
    await settled(p);
    assert.equal(await id('earth').getAttribute('data-explore'),'');
    assert.equal(await id('linkSpace').getAttribute('aria-hidden'),null);
    assert.equal(await pressed('linkFollow'),'true');
    assert.equal(await pressed('linkRegions'),'false');
    await click('linkRegions');
    await el(chip('JP')).waitFor();
    assert.equal(await el('.oc-chip').count(),5);
    assert.equal(await el(chip('JP')+' .oc-count').innerText(),'2');
    await el(chip('JP')).hover();
    await el('.oc-pop').waitFor();
    assert.equal(await el('#nodeTabs [data-region-hover]').getAttribute('data-code'),'JP');
    assert.equal(await el('.node-row[data-region-hover]').count(),2);
    await el(chip('JP')).click();
    await settled(p);
    assert.equal(await el('#nodeTabs .selected').getAttribute('data-code'),'JP');
    assert.equal(await el('.node-row').count(),2);
    assert.equal(await el('.node-row[aria-pressed=true]').count(),0);
    assert.equal(await pressed('linkFollow'),'false');
    await el('#nodeTabs button[data-code=all]').click();
    assert.equal(await pressed('linkFollow'),'true');
    await el('#nodeTabs button[data-code=JP]').click();
    await settled(p);
    assert.equal(await pressed('linkFollow'),'false');
    assert.match(await id('linkHint').textContent(),/双击空白恢复跟随/);
    // Manual view changes survive list hover even when the active route is
    // outside the frame. Changing the list never implicitly confirms a choice.
    const point=()=>el(chip('JP')).evaluate(b=>b.style.transform);
    const camera=await point();
    await el(row('日本 02')).hover();
    await p.waitForFunction(()=>document.getElementById('linkName').innerText==='日本 02');
    assert.equal(await pressed('linkFollow'),'false');
    const manual=await point();
    assert.ok(camera&&manual);
    await el(row('日本 02')).focus();
    await key('s');
    assert.equal(await el('.node-fav[aria-pressed=true]').count(),1);
    assert.equal(await el(chip('JP')).getAttribute('data-star'),'');
    assert(await id('applyNode').isDisabled());
    await key('s');
    assert.equal(await el(chip('JP')).getAttribute('data-star'),null);
    await key('Enter');
    assert(await id('applyNode').isEnabled());
    assert.equal(await el(chip('JP')).getAttribute('data-pin'),'');
    await click('linkFollow');
    assert.equal(await pressed('linkFollow'),'true');
    await click('linkWorld');await settled(p);
    assert.equal(await pressed('linkFollow'),'false');
    assert.equal(await el('.node-row[aria-pressed=true]').count(),1);
    await id('earth').focus();await key('Home');
    assert.equal(await pressed('linkFollow'),'true');
    await key('ArrowRight');
    assert.equal(await pressed('linkFollow'),'false');
    await click('linkFollow');await click('linkRegions');
    assert.equal(await el('.oc-globe').count(),0);
    await click('cancelChoice');
    // Explicitly hiding the overlay survives a subsequent drag.
    const box=await id('earth').boundingBox(),x=box.x+box.width*.54,y=box.y+box.height*.59;
    await p.mouse.move(x,y);await p.mouse.down();
    await p.mouse.move(x-55,y+21,{steps:5});await p.mouse.up();
    assert.equal(await pressed('linkFollow'),'false');
    assert.equal(await el('.oc-globe').count(),0);
    await click('linkWorld');await settled(p);
    assert.equal(await pressed('linkRegions'),'true');
    await id('nodeQuery').fill('ｊｐ０２');
    assert.equal(await el('.node-row').count(),1);
    assert.equal(await el('.node-row strong').innerText(),'日本 02');
    assert.equal((await el('.node-row mark').allTextContents()).join(''),'日本02');
    await id('nodeQuery').fill('02');
    assert.equal((await el('.node-row mark').allTextContents()).join(''),'02');
    await id('nodeQuery').fill('不存在的节点');
    assert.equal(await el('.node-row').count(),0);
    await click('linkFollow');await settled(p);
    await el(chip('JP')).focus();await key('Enter');
    assert.equal(await id('nodeQuery').inputValue(),'');
    assert.equal(await el('.node-row').count(),2);
    await el(row('日本 02')).click();await id('sampleFailure').check();await click('applyNode');
    assert.equal(await id('linkSpace').getAttribute('inert'),'');
    assert(await id('linkWorld').isDisabled());
    assert.equal(await el('.oc-globe').count(),0);
    await el('#linkStage[data-state=failed]').waitFor();
    assert.equal(await id('linkActive').textContent(),'美国 03');
    assert.equal(await el('.node-row[aria-pressed=true]').count(),0);
    assert.equal(await el('.oc-globe').count(),1);
    await el('#nodeDiff .retry-node').click();await click('applyNode');
    await el('#linkStage[data-state=done]').waitFor();
    assert.equal(await id('linkActive').textContent(),'日本 02');
    assert.equal(await el(chip('JP')).getAttribute('data-tone'),'live');
    assert.equal(await id('linkSpace').getAttribute('inert'),null);
    assert.equal(await p.evaluate(()=>document.getElementById('linkStage').getAnimations({subtree:true}).length),0);
    await click('dismiss');await settled(p);
    assert.deepEqual(await writes(p),[]);
    assert.equal(await el('.oc-globe,#earth[data-explore],#earth[data-duet],.duet-layer').count(),0);
    assert.deepEqual(await p.evaluate(()=>[earthBefore.tabIndex,earthBefore.getAttribute('aria-label'),JSON.stringify(localStorage)]),before);
    assert(await p.evaluate(()=>earthBefore===document.getElementById('earth')));
    console.log('PASS',globe?'3D':'flat','region hover/filter, free lens, keys, stars, normalized search, retry, reduced motion and teardown');
  }finally{await done()}
}

async function hosted(browser){
  const h=await setup(browser,{width:1280,height:790,manual:true,globe:false,size:2048,seed:3});
  const {page:p,id,click,done}=h;
  try{
    await p.evaluate(()=>{sim.state.selectionIds=true;sim.update()});
    await click('pickNode');await click('linkRegions');await settled(p);
    assert.equal(await p.locator(chip('JP')+' .oc-count').textContent(),'410');
    await p.locator(chip('JP')).click();
    assert.equal(await p.locator('#nodeTabs [aria-pressed=true]').getAttribute('data-code'),'JP');
    assert.equal(await p.locator('.node-line').count(),80);
    await id('nodeQuery').fill('JP02');
    const picked=p.locator(row('日本 02'));
    await picked.click();await click('linkFollow');
    await p.evaluate(()=>sim.window(true));
    assert.equal(await p.locator('#earth .oc-globe').count(),0);
    await p.evaluate(()=>sim.window(false));await settled(p);
    assert.equal(await p.locator('#earth .oc-globe').count(),1);
    assert.equal(await picked.getAttribute('aria-pressed'),'true');
    assert.deepEqual(await writes(p),[]);
    await click('applyNode');
    const [ticket]=await writes(p);
    assert.match(ticket.target,/日本 02$/);
    await p.evaluate(()=>sim.finish(true));
    assert.equal(await id('linkStage').getAttribute('data-state'),'pending');
    assert.equal(await id('linkStage').getAttribute('data-verifying'),'');
    assert.equal(await picked.locator('.marker').textContent(),'核对中');
    await p.evaluate(ticket=>sim.send({type:'selection',epoch:sim.state.epoch,target:ticket.target,requestId:ticket.requestId,error:''}),ticket);
    assert.equal(await id('drawer').isVisible(),false);
    assert.equal((await writes(p)).length,1);
    assert.equal(await p.locator('.oc-globe,#earth[data-explore],.duet-layer').count(),0);
    await p.evaluate(()=>{
      const id=n=>document.getElementById(n);
      for(let i=0;i<20;i++){
        id('pickNode').click();id('linkWorld').click();
        if(document.querySelectorAll('#earth .oc-globe').length!==1)throw Error('region layer not unique');
        id('dismiss').click();
        if(document.querySelectorAll('.oc-globe,#earth[data-explore],.duet-layer').length)throw Error('stale region layer');
      }
    });
    assert.equal((await writes(p)).length,1);
    console.log('PASS 2,048 synthetic nodes, suspend, verified acknowledgment, one request, 20 mounts');
  }finally{await done()}
}

async function layouts(browser){
  const h=await setup(browser,{gate:true,manual:true,globe:false,motion:'reduce',hasTouch:true,deviceScaleFactor:1.5});
  const {page:p,click,done}=h;
  try{
    await click('launchLink');await click('linkWorld');
    const sizes=[[320,500],[360,640],[390,840],[431,740],[501,825],[739,500],[740,440],
      [768,440],[899,620],[900,560],[1010,720],[1120,700],[1440,900],[1920,1080]];
    for(const [width,height] of sizes){
      await p.setViewportSize({width,height});
      await settled(p);
      if(width===740){
        await p.locator('#linkRegions').waitFor();
        await p.locator('#linkSpace .oc-globe').waitFor();
      }
      const overflow=await p.evaluate(()=>{
        const b=document.querySelector('#linkStage').getBoundingClientRect(),results=[];
        for(const el of document.querySelectorAll('.link-heading,.link-tools,.link-tools button,#linkEdit,#linkOrigin,#linkReadout,.link-kicker')){
          const r=el.getBoundingClientRect();
          if(!r.width||!r.height)continue;
          if(r.right>b.right+1||r.bottom>b.bottom+1||r.left<b.left-1||r.top<b.top-1||el.scrollWidth>el.clientWidth+1&&el.id!=='linkOrigin')
            results.push([el.id||el.className,el.scrollWidth,el.clientWidth]);
        }
        return results;
      });
      assert.deepEqual(overflow,[],width+'×'+height+' '+JSON.stringify(overflow));
      if(width===739){
        await click('linkPeek');
        assert.equal(await p.locator('.oc-globe').count(),0);
        assert.equal(await p.locator('#linkRegions').isVisible(),false);
      }
    }
    await click('dismiss');
    assert.deepEqual(await writes(p),[]);
    console.log('PASS',sizes.length,'high-DPI region layouts');
  }finally{await done()}
}

// Optional, deterministic retention check in a synthetic browser process.
// The measurements below are live objects after GC, not working-set MiB.
async function retained(browser,globe){
  const h=await setup(browser,{width:1280,height:760,globe,manual:true,motion:'reduce',size:2048,seed:1});
  const {page:p,done}=h,dev=await p.context().newCDPSession(p);
  const marks=[];
  try{
    await p.evaluate(()=>{window.mountRefs=[]});
    for(const count of [4,25,25]){
      await p.evaluate(async rounds=>{
        const id=n=>document.getElementById(n),frame=()=>new Promise(r=>requestAnimationFrame(r));
        for(let i=0;i<rounds;i++){
          id('pickNode').click();id('linkWorld').click();await frame();
          const chip=document.querySelector('.oc-chip:not([hidden])');
          if(!chip)throw Error('No visible region');
          mountRefs.push(new WeakRef(chip.closest('.oc-globe')));
          chip.click();
          id('nodeTabs').querySelector('[data-code=all]').click();
          id('linkFollow').click();document.querySelector('.node-row:enabled').click();
          id('cancelChoice').click();
          if(i%4===3){sim.window(true);sim.window(false)}
          id('dismiss').click();await frame();
        }
      },count);
      await p.waitForTimeout(650);
      for(let i=0;i<2;i++)await dev.send('HeapProfiler.collectGarbage');
      const memory=await dev.send('Memory.getDOMCounters');
      const result=await p.evaluate(()=>({
        created:mountRefs.length,stale:mountRefs.filter(ref=>ref.deref()).length,
        residual:document.querySelectorAll('.oc-globe,[data-explore],.duet-layer,#drawer[open]').length,
        planets:document.querySelectorAll('#earth canvas.earth-render').length
      }));
      assert.deepEqual([result.stale,result.residual,result.planets],[0,0,1]);
      assert.deepEqual(await writes(p),[]);
      marks.push(memory);
      console.log(globe?'3D':'flat',JSON.stringify({...memory,...result}));
    }
    assert.equal(marks[1].documents,marks[2].documents);
    assert.equal(marks[1].jsEventListeners,marks[2].jsEventListeners);
    // A clock tick or transient hint can replace text nodes in the host.
    assert(marks[2].nodes<=marks[1].nodes+4);
  }finally{await dev.detach();await done()}
}

(async()=>{
  const browser=await start();
  try{
    if(process.argv.includes('--memory')){
      for(const globe of [false,true])await retained(browser,globe);
      return;
    }
    for(const globe of [true,false])await practice(browser,globe);
    await hosted(browser);
    await layouts(browser);
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
