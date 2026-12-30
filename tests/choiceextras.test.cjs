'use strict';
// Real browser events in the local WebView fixture. No system clipboard is accessed.
const {setup,start,root}=require('./scenario.cjs');
const assert=require('node:assert/strict'),path=require('node:path'),fs=require('node:fs');
const output=path.join(root,'build','choices340');
fs.mkdirSync(output,{recursive:true});
const active=p=>p.evaluate(()=>[document.activeElement.dataset.name,document.activeElement.dataset.choice,document.activeElement.id]);
const noSwitch=async p=>assert.deepEqual(await p.evaluate(()=>sim.queue.filter(m=>m.type==='select'||m.type==='client'&&['start','openLibrary','switch','apply'].includes(m.action))),[]);
async function take(p,title){
 await p.waitForTimeout(210);
 await p.screenshot({path:path.join(output,title+'.png'),animations:'disabled'});
}
async function setupPicker(browser,options){
 const f=await setup(browser,{globe:false,manual:true,size:75,seed:8,...options});
 const {page:p,id,click}=f;
 await p.evaluate(()=>{
   window.copies=[];window.denyCopy=false;
   Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async s=>{
     if(window.denyCopy)throw Error('test denial');copies.push(s);
   }}});
 });
 await click('pickNode');await id('nodePage').waitFor({state:'visible'});
 await p.waitForTimeout(340);
 const menu=id('nodeMenu'),query=id('nodeQuery'),rows=p.locator('#nodeList .node-row'),choice=k=>menu.locator('[data-choice='+k+']');
 const bounds=async label=>{
   await menu.waitFor({state:'visible'});
   assert(await menu.evaluate(el=>{
     const r=el.getBoundingClientRect(),a=el.closest('dialog').getBoundingClientRect();
     return r.width>100&&r.left>=Math.max(a.left,0)&&r.right<=Math.min(a.right,innerWidth)+1&&r.top>=Math.max(a.top,0)&&r.bottom<=Math.min(a.bottom,innerHeight)+1&&el.scrollWidth<=el.clientWidth+1;
   }),label);
 };
 const right=async(row)=>{
   await row.click({button:'right',force:await row.isDisabled()});
   await bounds('menu fits');
 };
 const closed=async()=>assert.equal(await menu.count(),0,'no stale action surface');
 return {...f,p,menu,rows,query,choice,right,bounds,closed};
}
async function exercise(browser){
 const {p,id,key,click,done,menu,rows,query,choice,right,closed}=await setupPicker(browser,{width:1440,height:920});
 await query.fill('ＪＰ０２');assert.equal(await rows.count(),1);
 const row=rows.first(),name=await row.getAttribute('data-name');
 await right(row);assert.equal(await menu.locator('[role=menuitem]').count(),4);
 assert.equal((await active(p))[1],'preview');assert.equal(await id('applyNode').isDisabled(),true);
 await key('ArrowUp');assert.equal((await active(p))[1],'copy');
 await key('ArrowDown');assert.equal((await active(p))[1],'preview');
 await key('End');assert.equal((await active(p))[1],'copy');
 await key('Home');assert.equal((await active(p))[1],'preview');
 await key('Escape');await closed();
 assert.equal(await query.inputValue(),'ＪＰ０２');assert.equal((await active(p))[0],name);
 await key('Shift+F10');await choice('star').click();await closed();
 assert.equal(await p.locator('.node-fav').getAttribute('aria-pressed'),'true');
 assert.equal((await active(p))[0],name);await key('Control+z');
 assert.equal(await p.locator('.node-fav').getAttribute('aria-pressed'),'false');
 await key('Shift+F10');await key('Control+f');await closed();
 assert.equal((await active(p))[2],'nodeQuery');assert.equal(await query.inputValue(),'ＪＰ０２');
 await right(row);await choice('copy').click();await closed();
 assert.deepEqual(await p.evaluate(()=>copies),[name]);assert.match(await id('notice').textContent(),/已复制/);
 await p.evaluate(()=>{denyCopy=true});await right(row);await choice('copy').click();
 assert.deepEqual(await p.evaluate(()=>copies),[name]);assert.match(await id('notice').textContent(),/无法复制/);
 await right(row);await choice('profile').click();await closed();assert(await id('profileDialog').isVisible());
 await key('Escape');assert.equal(await id('profileDialog').isVisible(),false);
 await right(row);await choice('preview').click();await closed();
 assert(await id('applyNode').isEnabled());assert.equal(await row.getAttribute('aria-pressed'),'true');
 await right(row);
 // The first click outside the menu may land on the main confirmation button.
 // Dismiss the menu only, never forward this click to the button.
 const primary=await id('applyNode').boundingBox();
 await p.mouse.click(primary.x+primary.width-8,primary.y+primary.height/2);
 await closed();assert(await id('applyNode').isEnabled());await noSwitch(p);
 await click('cancelChoice');assert(await id('applyNode').isDisabled());
 await key('Escape');assert.equal(await query.inputValue(),'');
 await query.fill('美国03');assert(await rows.first().isDisabled());
 await right(rows.first());assert(await choice('preview').isDisabled());
 assert.equal((await active(p))[1],'profile');await key('Escape');await closed();
 await click('nodeClear');await id('nodeOrder').selectOption('delay');
 const before=await row.getAttribute('data-name');await right(row);
 await p.evaluate(()=>{sim.rows.find(r=>r.name===document.querySelector('.node-row').dataset.name).delay=980;sim.snap()});
 assert.equal(await row.getAttribute('data-name'),before);assert.match(await row.textContent(),/980 ms/);
 assert(await menu.isVisible());await take(p,'held-order');
 await key('Escape');await closed();await query.hover();
 await p.waitForFunction(old=>document.querySelector('.node-row').dataset.name!==old,before);
 await query.fill('日本 02');await right(row);
 await p.evaluate(()=>{window.detached=document.querySelector('[data-choice=star]');sim.state.selected=sim.rows[0].name;sim.snap()});
 await closed();await p.evaluate(()=>detached.click());
 assert.equal(await p.locator('.node-fav').getAttribute('aria-pressed'),'false');
 await right(row);await p.evaluate(()=>sim.window(true));await closed();
 await p.evaluate(()=>sim.window(false));await noSwitch(p);
 await right(row);await p.evaluate(()=>document.getElementById('dismiss').click());await closed();
 assert.equal(await rows.count(),0);
 await noSwitch(p);await done();
 console.log('PASS menu actions, disabled/current row, stale identity, held order, filtered search, focus, cancellation and mocked copy');
}
async function density(browser,width,height,theme){
 const {p,id,key,click,done,menu,rows,query,right,choice,closed}=await setupPicker(browser,{width,height,theme,size:2048,seed:2,motion:theme==='glacier'?'reduce':'system'});
 assert.equal(await rows.count(),80);
 const density=id('nodeDensity'),list=id('nodeList');
 assert(await density.isVisible());assert.equal(await density.getAttribute('aria-pressed'),'false');
 const before=(await rows.first().boundingBox()).height;
 const visible=async()=>p.evaluate(()=>{
   const root=document.getElementById('nodeList'),b=root.getBoundingClientRect(),bar=root.querySelector('.node-pager');
   return document.elementFromPoint(b.left+24,b.top+(bar?.offsetHeight||0)+8)?.closest('.node-line')?.querySelector('button')?.dataset.name;
 });
 await list.evaluate(el=>{el.scrollTop=620});
 await p.waitForTimeout(80);const top=await visible();assert(top);
 await density.click();
 assert.equal(await density.getAttribute('aria-pressed'),'true');
 assert.equal(await p.evaluate(()=>localStorage.getItem('orbit.nodeDensity.v1')),'compact');
 assert((await rows.first().boundingBox()).height<before);
 assert.equal(await visible(),top,'toggle should retain top item');
 await take(p,theme+'-'+width+'-compact');
 await list.evaluate(el=>{el.scrollTop=0});await density.click();assert.equal(await density.getAttribute('aria-pressed'),'false');
 const bad=await p.evaluate(()=>[...document.querySelectorAll('.node-search,.node-search .field,#nodeList,#nodeList .node-line,.node-row')].filter(el=>el.scrollWidth>el.clientWidth+1).map(el=>el.className));
 assert.deepEqual(bad,[]);
 assert(await rows.first().evaluate(el=>!el.querySelector('.node-spark[aria-hidden=false]')));
 const row=p.locator('#nodeList .node-row:enabled').first();
 await right(row);await take(p,theme+'-'+width+'-menu');
 if(theme==='glacier')assert.equal(await menu.evaluate(el=>el.getAnimations().filter(a=>a.playState==='running').length),0);
 await key('Escape');await closed();
 await row.focus();await key('End');await key('Shift+F10');
 await menu.waitFor();await key('Escape');await key('PageDown');
 assert.equal(await p.locator('.node-pager span').textContent(),'2 / 26 页');
 await key('Shift+F10');await menu.waitFor();
 await p.setViewportSize({width:width+10,height:height+8});await closed();
 await query.focus();await query.fill('日本 02');await right(rows.first());
 const gone=await rows.first().getAttribute('data-name');
 await p.evaluate(n=>{sim.rows.splice(sim.rows.findIndex(r=>r.name===n),1);sim.snap()},gone);await closed();
 assert(!await rows.evaluateAll((buttons,n)=>buttons.some(el=>el.dataset.name===n),gone));
 await click('nodeClear');await density.click();await click('dismiss');await click('pickNode');
 assert.equal(await density.getAttribute('aria-pressed'),'true');assert.equal(await menu.count(),0);
 await noSwitch(p);await done();
 console.log('PASS',theme,width,height,'density, paging, anchor, long list and cleanup');
}
async function globeAndTrends(browser){
 const {p,id,key,click,done,menu,rows,query,choice,right,closed}=await setupPicker(browser,{
    width:1340,height:810,theme:'space',seed:9,globe:true,size:70});
 const mark=p.locator('#nodeList [data-observed]');
 const enabled=p.locator('#nodeList .node-row:enabled');
 const first=enabled.first(),other=enabled.nth(2);
 const waitObserved=async row=>{
    const name=await row.getAttribute('data-name');
    await p.waitForFunction(n=>document.querySelector('#nodeList [data-observed]')?.dataset.name===n,name);
    assert.equal(await mark.count(),1);
    assert.equal(await id('linkName').innerText(),await row.locator('strong').innerText());
 };
 await first.hover();await waitObserved(first);
 await other.hover();await waitObserved(other);
 await query.focus();await key('ArrowDown');await waitObserved(first);
 await key('ArrowDown');await waitObserved(enabled.nth(1));
 await key('Shift+F10');assert(await menu.isVisible());await waitObserved(enabled.nth(1));
 await key('Escape');await closed();await waitObserved(enabled.nth(1));
 await key('Enter');assert(await id('applyNode').isEnabled());
 const fixed=await id('linkName').innerText();await other.hover();await p.waitForTimeout(185);
 assert.equal(await id('linkName').innerText(),fixed);assert.equal(await mark.count(),0);
 await click('cancelChoice');await query.fill('JP02');assert.equal(await rows.count(),1);
 const plotted=rows.first().locator('svg.node-spark');
 assert.equal(await plotted.count(),1);assert(await plotted.isVisible());
 const good=plotted.locator('path').first(),failed=plotted.locator('path').last();
 const track=await good.getAttribute('d');
 assert(!/NaN|undefined/.test(track));assert(track.includes('L'));
 await p.evaluate(()=>{sim.rows[6].delay=0;sim.snap()});
 assert.equal(await plotted.count(),1);assert.equal(await rows.first().locator('.n-time').innerText(),'未成功');
 const next=await good.getAttribute('d');assert.notEqual(next,track);
 assert.match(await failed.getAttribute('d'),/M52\.0 15/);
 await p.evaluate(()=>{sim.rows[6].delay=69;sim.snap(Date.now()+10)});
 assert.equal(await rows.first().locator('.n-time').innerText(),'69 ms');
 assert(!/NaN|undefined/.test(await good.getAttribute('d')));
 await click('nodeDensity');assert(!await plotted.isVisible());
 await click('nodeDensity');assert(await plotted.isVisible());
 await click('nodeClear');await p.locator('#nodeTabs button').filter({hasText:'日本'}).click();
 const current=p.locator('.node-row:enabled').first();await current.hover();await waitObserved(current);
 await p.waitForFunction(()=>!document.querySelector('#earth').dataset.flying);
 await right(current);await take(p,'globe-trend-menu');await key('Escape');
 await click('dismiss');await noSwitch(p);await done();
 console.log('PASS globe follows hover, keyboard, context and fixed preview; scoped sparkline including failures');
}
async function practice(browser){
 const {page:p,id,key,click,done}=await setup(browser,{gate:true,manual:true,globe:false,width:390,height:820,hasTouch:true});
 const stored=await p.evaluate(()=>localStorage.getItem('orbit.nodeDensity.v1'));
 await click('launchLink');
 const row=p.locator('#nodeList .node-row:enabled').first(),menu=id('nodeMenu');
 await row.waitFor();await p.waitForTimeout(265);await row.focus();await key('ArrowRight');
 assert(await p.evaluate(()=>document.activeElement.classList.contains('node-fav')));
 await key('Shift+F10');assert.deepEqual(await menu.locator('button').evaluateAll(els=>els.map(el=>el.dataset.choice)),['preview','star']);
 await menu.locator('[data-choice=star]').click();
 assert.equal(await p.locator('#nodeList .node-fav[aria-pressed=true]').count(),1);
 await click('nodeDensity');assert.equal(await id('nodeDensity').getAttribute('aria-pressed'),'true');
 await take(p,'mobile-sample');await click('dismiss');
 assert.equal(await p.evaluate(()=>localStorage.getItem('orbit.nodeDensity.v1')),stored);
 await click('launchLink');assert.equal(await id('nodeDensity').getAttribute('aria-pressed'),'false');
 assert.equal(await p.locator('#nodeList .node-fav[aria-pressed=true]').count(),0);
 await click('dismiss');await noSwitch(p);await done();
 console.log('PASS sample-only actions, arrow-key skip hidden detail, transient density and stars');
}
async function touch(browser){
 const {p,id,rows,menu,bounds,key,closed,done}=await setupPicker(browser,{hasTouch:true,width:960,height:640,theme:'space',seed:2});
 const c=await p.context().newCDPSession(p);
 const row=p.locator('.node-row:enabled').first();await row.scrollIntoViewIfNeeded();
 const r=await row.boundingBox(),point={x:r.x+r.width/2,y:r.y+r.height/2,id:1,radiusX:2,radiusY:2};
 const inject=(type,points)=>c.send('Input.dispatchTouchEvent',{type,touchPoints:points});
 await inject('touchStart',[point]);await p.waitForTimeout(680);
 await inject('touchEnd',[]);await p.waitForTimeout(80);
 await bounds('touch menu');assert(await id('applyNode').isDisabled());
 await key('Escape');await closed();
 await inject('touchStart',[point]);await inject('touchMove',[{...point,y:point.y-38}]);await p.waitForTimeout(650);
 await inject('touchEnd',[]);await p.waitForTimeout(60);await closed();
 assert(await id('applyNode').isDisabled());await noSwitch(p);
 await c.detach();await done();
 console.log('PASS touch long press, scroll cancellation, no implicit preselection');
}
(async()=>{
 const browser=await start();
 try{
  await exercise(browser);await globeAndTrends(browser);await practice(browser);
  for(const [w,h,t] of [[1440,920,'midnight'],[922,560,'glacier'],[1152,700,'aurora'],[768,440,'tactical']])await density(browser,w,h,t);
  await touch(browser);
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
