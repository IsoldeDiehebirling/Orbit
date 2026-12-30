'use strict';
// Authored with the offline host fixture. No real library, proxy or network.
const assert=require('node:assert/strict');
const {start,setup}=require('./scenario.cjs');
const state=p=>p.evaluate(()=>({
  id:document.activeElement.id,name:document.activeElement.dataset?.name,
  tag:document.activeElement.className,settings:document.getElementById('settingsPage').scrollTop,
  segment:document.querySelector('#settingsRail [aria-current]')?.textContent
}));
const count=p=>p.evaluate(()=>sim.queue.filter(m=>m.type==='select').length);
async function verify(page,loc){
  const valid=await loc.evaluate(e=>{
    const r=e.getBoundingClientRect();
    const x=(r.left+r.right)/2,y=(r.top+r.bottom)/2;
    return r.width>0&&r.height>0&&r.top>=-.5&&r.bottom<innerHeight+.5&&r.left>=-.5&&r.right<innerWidth+.5&&
      e.contains(document.elementFromPoint(x,y));
  });
  assert(valid,'offscreen or covered: '+String(loc)+' '+JSON.stringify(await loc.boundingBox()));
}
async function settings(browser,opts){
  const {page:p,click,key,id,done}=await setup(browser,{...opts,manual:true,globe:opts.reducedMotion!=='reduce',seed:2});
  const pick=p.locator('#themePicker button'),rail=p.locator('#settingsRail button');
  const theme=()=>p.evaluate(()=>document.body.dataset.theme);
  await key('Control+,');assert(await id('settingsPage').isVisible());
  await p.waitForTimeout(275);
  assert(!await id('orbitHint').isVisible(),'opening a panel does not announce the close button');
  const checkHeader=async(required)=>{
    await id('dismiss').hover();
    if(required)await p.waitForSelector('#orbitHint',{timeout:2000});else await p.waitForTimeout(565);
    assert(await p.evaluate(()=>{
      const tip=document.getElementById('orbitHint')?.getBoundingClientRect();
      return !tip||[...document.querySelectorAll('#settingsRail,#notice:not([hidden]),#drawerTitle,#dismiss')]
        .every(n=>{const r=n.getBoundingClientRect();return tip.bottom<=r.top||tip.top>=r.bottom||tip.right<=r.left||tip.left>=r.right});
    }),'header hint keeps the rail and any active undo clear');
  };
  await checkHeader(true);
  await rail.first().focus();await key('ArrowRight');
  assert.equal((await state(p)).segment,'地球');
  await verify(p,id('surface'));
  await key('End');assert.equal((await state(p)).segment,'数据');
  await verify(p,id('settingsData'));await click('keyboardGuide');
  assert(await id('keysPage').isVisible());await key('Escape');assert.equal((await state(p)).id,'keyboardGuide');
  await rail.last().focus();await key('Home');
  await verify(p,pick.first());
  const next=opts.theme==='aurora'?'space':'aurora';
  const chosen=p.locator('#themePicker .theme-'+next);
  await chosen.click();assert.equal(await theme(),next);
  const note=id('notice');
  assert(await note.isVisible());await verify(p,note.locator('button'));
  await checkHeader(false);await verify(p,note.locator('button'));
  assert.equal(await note.locator('button').getAttribute('aria-keyshortcuts'),'Control+z');
  await p.evaluate(()=>sim.send({type:'clientResult',action:'state',ok:true,message:'自动更新成功'}));
  assert.match(await note.textContent(),/撤销/);
  const motion=opts.reducedMotion!=='reduce';
  if(motion){
    await note.hover();
    assert(await note.evaluate(n=>n.hasAttribute('data-paused')));
    const bar=note.locator('i.notice-time');
    const time=()=>bar.evaluate(e=>e.getAnimations()[0]?.currentTime);
    const before=await time();await p.waitForTimeout(145);
    assert(Math.abs((await time())-before)<3,'hover pauses remaining time');
    await note.locator('button').focus();await p.mouse.move(5,110);
    assert(await note.evaluate(n=>n.hasAttribute('data-paused')),'leaving does not unpause a focused notice');
  }else assert.equal(await note.locator('.notice-time').count(),0);
  await key('Control+z');assert.equal(await theme(),opts.theme);assert.match(await note.textContent(),/恢复/);
  await rail.nth(2).click();
  const start=await state(p);assert.equal(start.segment,'检测');
  await click('settingsAlerts');assert.equal((await state(p)).id,'drawerBack');
  assert.equal(await id('drawerBack').getAttribute('aria-label'),'返回设置');
  await key('Alt+ArrowLeft');let back=await state(p);
  assert.equal(back.id,'settingsAlerts');assert.equal(start.settings,back.settings);
  assert.equal(back.segment,'检测');
  await click('settingsServices');await key('Escape');
  back=await state(p);assert.equal(back.id,'settingsServices');assert.equal(back.settings,start.settings);
  assert(await id('drawer').isVisible());
  await click('settingsServices');await click('dismiss');assert(await id('drawer').isHidden());
  await key('Control+/');assert(await id('keysPage').isVisible());await key('Escape');
  assert(await id('drawer').isHidden());
  const existing=await p.evaluate(()=>localStorage.getItem('orbit.prefs.v1'));
  for(const [word,expected] of [['后台省内存','backgroundMemory'],['节能','quality'],['云层','clouds'],['出口城市','locate'],['管理本机历史','settingsData']]){
    await key('Control+k');await id('commandQuery').fill(word);await key('Enter');
    if(await id(expected).isDisabled()){
      assert.equal(expected,'clouds');
      assert(await id(expected).evaluate(el=>el.parentNode===document.activeElement&&el.parentNode.title.includes('三维')));
    }else assert.equal((await state(p)).id,expected,word);
    await verify(p,id(expected));
    assert.equal(await p.evaluate(()=>localStorage.getItem('orbit.prefs.v1')),existing,'search never edits preferences');
    await key('Escape');
  }
  await click('options');
  await p.evaluate(()=>{
    const put=Storage.prototype.setItem;
    Storage.prototype.setItem=function(name,value){
      if(name==='orbit.prefs.v1')throw new Error('synthetic quota');
      return put.call(this,name,value);
    };
  });
  await chosen.click();
  assert.equal(await note.getAttribute('data-tone'),'warn');
  assert.equal(await note.locator('button').count(),0);assert.match(await note.textContent(),/仅对本次运行/);
  await key('Escape');
  await id('options').hover();await p.waitForSelector('#orbitHint');
  assert.match(await id('orbitHint').textContent(),/设置Ctrl ,/);
  await p.locator('#top [data-win="close"]').hover();await p.waitForFunction(()=>document.getElementById('orbitHint')?.textContent==='退出');
  assert(await id('orbitHint').evaluate(e=>e.getBoundingClientRect().right<=innerWidth-7));
  await p.mouse.move(45,230);await p.waitForSelector('#orbitHint',{state:'hidden'});
  assert.equal(await id('options').getAttribute('title'),'设置');
  assert.equal(await count(p),0);
  await done();console.log('PASS settings, back stack, scoped shortcuts, hover/focus pause, theme undo and storage denial',opts.theme);
}
async function routes(browser,opts){
  const {page:p,click,key,id,done,shot}=await setup(browser,{...opts,manual:true,gate:true,profile:false,run:false});
  const get=()=>id('sampleTitle').textContent();
  const origin=()=>p.evaluate(()=>localStorage.getItem('orbit.origin.v1'));
  const controls=p.locator('#sampleStops button');
  await id('earth').focus();
  await id('earth').evaluate(e=>{
    for(const extra of [{isComposing:true},{keyCode:229},{repeat:true},{altKey:true}]){
      e.dispatchEvent(new KeyboardEvent('keydown',{bubbles:true,key:'Enter',...extra}));
    }
  });
  assert(await id('mapEditor').isHidden(),'composition and modified Enter do not set a point');
  await verify(p,id('launchPath'));await click('launchPath');assert.equal(await get(),'美国 03');
  await verify(p,id('nextSample'));await verify(p,id('pickSample'));await verify(p,id('launchOrigin'));
  assert.equal(await controls.count(),10);assert.equal((await state(p)).id,'nextSample');
  await controls.nth(2).hover();await p.waitForSelector('#orbitHint');
  assert(await id('orbitHint').evaluate(t=>t.getBoundingClientRect().left>=document.getElementById('sampleStops').getBoundingClientRect().right));
  await key('ArrowRight');assert.equal(await get(),'日本 02');
  await key('ArrowLeft');await key('ArrowLeft');assert.equal(await get(),'香港 07');
  await controls.nth(3).click();assert.equal(await get(),'新加坡 03');await key('Home');
  assert.equal(await get(),'美国 03');await key('End');assert.equal(await get(),'香港 07');
  await key('ArrowRight');assert.equal(await get(),'美国 03');
  for(let i=0;i<7;i++)await key('ArrowRight');
  assert.equal(await get(),'新加坡 05');
  await controls.first().click();
  assert.equal(await origin(),null);
  const before=await id('sampleDistance').textContent();
  await click('launchOrigin');await id('city').fill('青岛');await key('ArrowDown');await key('Enter');
  await id('pointName').fill('青岛海岸');await click('saveOrigin');
  assert.match(await id('launchOrigin').textContent(),/青岛/);assert.match(await id('sampleDistance').textContent(),/青岛/);
  assert.match(await origin(),/青岛/);
  assert(await id('notice').evaluate(e=>e.getBoundingClientRect().bottom<document.querySelector('#samplePath .launch-kicker').getBoundingClientRect().top));
  await shot('origin-undo');
  assert.equal(await p.locator('#notice button').getAttribute('aria-keyshortcuts'),'Control+z');
  await key('Control+z');assert.equal(await origin(),null);
  assert.equal(await id('sampleDistance').textContent(),before);
  assert.match(await id('launchOrigin').textContent(),/上海.*示例/);
  await key('Escape');assert(await id('samplePath').isHidden());assert.equal((await state(p)).id,'launchPath');
  await click('launchPath');await click('pickSample');await key('Escape');
  assert(await id('samplePath').isVisible());await click('endSample');
  assert(await id('launchPath').isVisible());
  const attempts=await p.evaluate(()=>sim.queue.filter(m=>!['ready','window'].includes(m.type)).map(m=>m.action||m.type));
  assert.deepEqual(attempts,[],'no engine, library, observer or remote requests');
  await done();console.log('PASS ten offline routes, rapid interruptions, map origin undo, no live calls',opts.theme);
}
async function nodes(browser,opts){
  const {page:p,id,click,key,done}=await setup(browser,{...opts,manual:true,size:205,seed:2,globe:false});
  const q=id('nodeQuery'),rows=p.locator('#nodeList .node-row'),fav=p.locator('#nodeList .node-fav');
  const pageNo=()=>p.locator('.node-pager span').textContent();
  await click('pickNode');await key('/');assert.equal((await state(p)).id,'nodeQuery');
  await q.evaluate(el=>{
    el.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true}));
    el.value='に';el.dispatchEvent(new InputEvent('input',{isComposing:true,bubbles:true}));
    el.dispatchEvent(new KeyboardEvent('keydown',{code:'Enter',key:'Enter',bubbles:true}));
    sim.snap();
  });
  assert.equal(await rows.count(),80);
  await q.evaluate(el=>{el.value='ＪＰ０２';el.dispatchEvent(new CompositionEvent('compositionend',{bubbles:true}))});
  assert.equal(await rows.count(),1);await key('Enter');
  assert.match(await id('applyNode').textContent(),/日本 02/);
  await verify(p,id('cancelChoice'));await click('cancelChoice');
  assert.equal(await id('applyNode').isEnabled(),false);
  await click('nodeClear');assert.equal(await q.inputValue(),'');assert.equal((await state(p)).id,'nodeQuery');
  await key('ArrowDown');await key('End');const end=(await state(p)).name;
  assert.equal(end,await rows.last().getAttribute('data-name'));
  await key('ArrowDown');assert.equal(await pageNo(),'2 / 3 页');
  await verify(p,p.locator('#nodeList .node-row:focus'));await key('ArrowUp');
  assert.equal(await pageNo(),'1 / 3 页');assert.equal((await state(p)).name,end);
  await key('PageDown');await key('PageDown');assert.equal(await pageNo(),'3 / 3 页');
  await key('ArrowRight');assert.match((await state(p)).tag,/node-profile/);
  await key('ArrowRight');assert.match((await state(p)).tag,/node-fav/);
  await key('PageUp');assert.match((await state(p)).tag,/node-fav/);
  assert.equal(await pageNo(),'2 / 3 页');await key('Enter');
  const star=p.locator('.node-fav:focus');
  assert.equal(await star.getAttribute('aria-pressed'),'true');
  assert(await id('noticeSlot').locator('button').isVisible());
  assert(await id('noticeSlot').evaluate(el=>el.getBoundingClientRect().bottom<=document.querySelector('#nodeList').getBoundingClientRect().top));
  await key('Control+z');assert.equal(await star.getAttribute('aria-pressed'),'false');
  await key('Control+f');await q.fill('日本 02');await fav.first().click();await q.focus();
  await key('Control+z');
  assert.equal(await p.evaluate(()=>JSON.parse(localStorage.getItem('orbit.favoriteNodes.v3.synth')).includes('[高级] 日本 02')),true);
  await q.fill('日本 02');await rows.first().click();await click('nodesFailover');await key('Escape');
  assert.equal((await state(p)).id,'nodesFailover');assert.equal(await q.inputValue(),'日本 02');
  assert.equal(await id('applyNode').isEnabled(),true);await click('nodesFailover');
  await p.evaluate(()=>{sim.state.selected=sim.rows[0].name;sim.snap()});
  await click('drawerBack');
  assert(await id('applyNode').isDisabled());assert.match(await id('notice').textContent(),/已改变/);
  await click('nodeClear');await id('nodeOrder').selectOption('delay');
  await rows.first().hover();
  const old=await rows.first().getAttribute('data-name');
  await p.evaluate(()=>{
    window.firstRow=document.querySelector('.node-row');
    sim.rows[2].delay=800;sim.snap();
  });
  assert.equal(await rows.first().getAttribute('data-name'),old);
  assert(await rows.first().evaluate(b=>b===window.firstRow));
  assert.match(await rows.first().textContent(),/800 ms/);
  assert.match(await id('candidateHint').textContent(),/排序/);
  await q.hover();
  await p.waitForFunction(()=>!document.querySelector('#candidateHint').hasAttribute('data-held'));
  assert.notEqual(await rows.first().getAttribute('data-name'),old);
  await fav.first().click();await p.evaluate(()=>sim.send({type:'warning',text:'优先显示的警告'}));
  assert.equal(await id('notice').getAttribute('data-tone'),'warn');
  assert.equal(await p.locator('#notice button').count(),0);
  await fav.first().click();await p.evaluate(()=>sim.window(true));
  assert(await id('notice').isHidden());await p.evaluate(()=>sim.window(false));
  assert.equal(await count(p),0);
  await done();console.log('PASS IME, normalized search, paging, ranking hold, stale selection and focus',opts.theme);
}
(async()=>{
  const b=await start();
  const subset=process.argv[2];
  try{
    for(const o of [{width:922,height:560,theme:'midnight'},{width:1480,height:928,theme:'glacier',reducedMotion:'reduce'}]){
      for(const f of [settings,routes,nodes])if(!subset||subset===f.name)await f(b,o);
    }
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
