'use strict';
// Exercise a cold parallel-window launch with a simulated WebView2 host.
// Every resource is served from the project by scenario.cjs, including maps.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {enterProfessional,start,setup,root}=require('./scenario.cjs');
const dest=path.join(root,'build','parallel340');
fs.mkdirSync(dest,{recursive:true});
const incorrect=/内核未启动|内核已停止|系统代理已关闭|系统代理关闭|没有网络|未找到独立内核|未安装独立内核|内核待启动|恢复系统代理|当前无网络/;
async function layout(page,profiles=false){
  const problems=await page.evaluate(profile=>{
    const issues=[],find=s=>document.querySelector(s);
    const boxes=sel=>Array.from(document.querySelectorAll(sel)).filter(o=>o.getClientRects().length);
    const info=o=>o.id||o.className||o.tagName;
    for(const sel of ['#top nav','#top .title-buttons','#bottom',...(profile?
      ['.cl-parallel-guide','#clEmpty','#emptyObserver','#emptySample','.cl-orbit']:
      ['#launchTitle','#launchDescription','#routeOwnership','#launchMain','#launchObserver','#launchHero','.map-actions','#launchStatusBar'])]){
      const e=find(sel),r=e?.getBoundingClientRect();
      if(!r?.width||!r.height||r.left<-1||r.right>innerWidth+1||r.top<-1||r.bottom>innerHeight+1)
        issues.push(sel+' out of viewport');
      else if(sel!=='.cl-orbit'&&(e.scrollWidth>e.clientWidth+2||e.scrollHeight>e.clientHeight+2))issues.push(sel+' clipped');
    }
    for(const sel of ['#top .brand,#top nav,#top .title-buttons','#bottom>*',
      ...(profile?['#clEmpty>*','.cl-examples button']:['#launchHero,.map-actions','#launchHero>*','#launchStatusBar button','.launch-actions button'])]){
      const group=boxes(sel);
      for(const [i,e] of group.entries())for(const b of group.slice(i+1)){
        const a=e.getBoundingClientRect(),c=b.getBoundingClientRect();
        if(Math.min(a.right,c.right)-Math.max(a.left,c.left)>1.5&&Math.min(a.bottom,c.bottom)-Math.max(a.top,c.top)>1.5)
          issues.push(info(e)+' overlaps '+info(b));
      }
    }
    if(profile){
      const disc=find('.cl-orbit').getBoundingClientRect();
      if(Math.abs(disc.width-disc.height)>1)issues.push('distorted orbit');
      // The inclined ring extends outside the circular grid.
      const frame=find('#clEmpty').getBoundingClientRect();
      for(const ring of boxes('.cl-orbit i')){
        const r=ring.getBoundingClientRect();
        if(r.left<frame.left||r.right>frame.right||r.top<frame.top||r.bottom>frame.bottom)issues.push('cropped ring');
      }
    }
    return issues;
  },profiles);
  assert.deepEqual(problems,[],JSON.stringify(page.viewportSize())+' '+problems);
  assert.doesNotMatch(await page.locator('body').innerText(),incorrect);
}
async function parallel(browser,theme,[width,height],index){
  const {page:p,click,id,key,done}=await setup(browser,{theme,width,height,parallel:true,manual:true,
    motion:index===1?'reduce':'system',globe:index!==4,deviceScaleFactor:index===1?1.5:1,hasTouch:index===2});
  const screenshot=async name=>{
    await p.waitForTimeout(260);
    await p.screenshot({path:path.join(dest,theme+'-'+width+'-'+name+'.png'),animations:'disabled'});
  };
  const actions=()=>p.evaluate(()=>sim.queue.filter(q=>q.type==='observer').map(q=>q.action));
  assert(await p.locator('body[data-parallel]').count());
  assert.equal(await id('routeOwnership').getAttribute('data-lease'),'parallel');
  assert.match(await id('routeOwnership').innerText(),/未读取系统代理/);
  assert.equal(await id('launchStatus').textContent(),'并行只读');
  assert.match(await id('leaseStatus').innerText(),/并行只读/);
  assert.equal(await p.locator('.launch-actions button:visible').first().getAttribute('id'),'launchObserver');
  for(const name of ['compactToggle','connectionsNav','analyticsNav','channelDetail','todayTraffic','serviceOpen','refresh'])
    assert(await id(name).isHidden(),name);
  assert.deepEqual(await p.locator('#ppRail nav button:visible').evaluateAll(rows=>rows.map(r=>r.id)),
    ['ppOverview','profilesNav','atlasNav','nodesNav','logNav']);
  await id('nodesNav').focus();await key(width<940?'ArrowRight':'ArrowDown');
  assert.equal(await p.evaluate(()=>document.activeElement.id),'logNav');
  assert.equal(await id('ppOverview').getAttribute('aria-current'),'page');
  assert.equal(await id('drawer').isVisible(),false);
  await p.evaluate(()=>{sim.update();sim.update()});
  assert.equal(await p.locator('.cl-parallel-guide').count(),1);
  assert.equal(await p.locator('.cl-parallel-note').count(),1);
  await screenshot('overview');await layout(p);
  await click('launchObserver');
  assert.equal(await id('observerDialog').getAttribute('data-stage'),'ask');
  assert.equal(await p.locator('.ob-pipe').getAttribute('aria-pressed'),'true');
  assert.deepEqual(await actions(),[]);
  await key('Escape');assert(!await id('observerDialog').count());
  await click('launchMain');assert(await id('policyDialog').isVisible());await key('Escape');
  assert(await id('policyDialog').isHidden());
  await click('profilesNav');await screenshot('profiles');await layout(p,true);
  for(const name of ['systemProxy','powerToggle','addProfile','editNetwork','openLibrary']){
    assert(await id(name).isHidden(),name);assert(await id(name).isDisabled(),name);
  }
  assert.equal(await p.locator('.cl-examples button:visible').first().getAttribute('id'),'emptyObserver');
  await click('emptySample');assert(await id('policyDialog').isVisible());await key('Escape');
  await click('emptyObserver');assert.equal(await id('observerDialog').getAttribute('data-stage'),'ask');
  if(index===1)await p.locator('.ob-http').click();
  assert.deepEqual(await actions(),[]);
  await p.locator('.ob-actions .primary').click();
  const request=index===1?'start':'startPipe';
  assert.deepEqual(await actions(),[request]);
  await p.evaluate(()=>{
    const {requestId}=sim.queue.filter(m=>m.type==='observer').at(-1);
    const data={Mode:'global',Node:'日本 06',Version:'v1.19.26',MixedPort:7897,ActiveDelay:73,Regions:[
      {Code:'JP',Nodes:[{Name:'日本 06',Selected:true,CanSelect:false,Delay:73}]},
      {Code:'US',Nodes:[{Name:'美国 01',Selected:false,CanSelect:false,Delay:110}]}
    ]};
    sim.send({type:'observerState',active:true,error:'',requestId,data});
    sim.send({type:'observerTraffic',requestId,down:32166,up:1200});
  });
  await p.locator('#observerDialog[data-stage=live] .ob-sky #earth').waitFor();
  assert.equal(await p.locator('.ob-summary h3').textContent(),'日本 06');
  await p.evaluate(()=>sim.window(true));
  assert(!await id('observerDialog').count());
  await p.evaluate(()=>sim.window(false));
  assert.deepEqual(await actions(),[request,'stop']);
  assert.equal(await p.locator('#sky #earth').count(),1);
  await key('F5');await key('Control+m');await click('overview');await enterProfessional(p);
  await click('atlasNav');assert(await id('atlasPage').isVisible());
  assert.doesNotMatch(await p.locator('body').innerText(),incorrect);await key('Escape');
  await enterProfessional(p);
  await click('nodesNav');assert.equal(await id('drawer').getAttribute('data-link'),'sample');
  await key('Escape');await click('options');
  assert(await id('parallelScope').isVisible());
  for(const name of ['interval','autoMeasure','locate','settingsServices','settingsAlerts','settingsData'])
    assert(await id(name).isHidden(),name);
  await key('Escape');await click('logNav');
  assert.doesNotMatch(await id('events').innerText(),incorrect);await key('Escape');
  await p.evaluate(()=>sim.update());
  assert.equal(await p.locator('#earth').count(),1);
  assert.equal(await p.locator('#earth .duet-layer').count(),0);
  const unexpected=await p.evaluate(()=>sim.queue.filter(m=>!['ready','window','observer'].includes(m.type)||
    ['compactKey','compact','alert'].includes(m.action)).map(m=>[m.type,m.action]));
  assert.deepEqual(unexpected,[]);
  assert.deepEqual(await actions(),[request,'stop']);
  await done();
  console.log('PASS',theme,width,height,request);
}
async function normal(browser){
  const {page:p,id,click,done}=await setup(browser,{hostOnly:true,manual:true});
  assert(!await p.locator('body[data-parallel]').count());
  assert.equal(await id('routeOwnership').getAttribute('data-lease'),'external');
  assert.deepEqual(await p.locator('.launch-actions button:visible').evaluateAll(nodes=>nodes.map(n=>n.id)),['launchObserver','launchStars']);
  await click('launchMain');assert(await id('policyDialog').isVisible());await p.keyboard.press('Escape');
  assert(await id('connectionsNav').isVisible());assert(await id('compactToggle').isVisible());
  await click('profilesNav');assert(await id('emptyControls').isVisible());
  assert.equal(await p.locator('.cl-examples button:visible').first().getAttribute('id'),'emptySample');
  assert.match(await id('clientBanner').innerText(),/未安装独立内核/);
  await done();console.log('PASS normal host monitor, atlas and local policy entrances');
}
(async()=>{
  const browser=await start();
  try{
    const modes=['midnight','glacier','aurora','space','tactical'];
    const sizes=[[768,440],[922,560],[1200,710],[1920,1080],[1440,920]];
    for(const [i,theme] of modes.entries())await parallel(browser,theme,sizes[i],i);
    await normal(browser);
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
