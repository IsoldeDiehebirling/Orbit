'use strict';
// The renderer and every request are isolated by scenario.cjs. Only fictional
// host messages are sent. No proxy, service, native app or network is needed.
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path');
const {start,setup,enterProfessional,root}=require('./scenario.cjs');
const dest=path.join(root,'build','day432','overview');
const title='美国03-0.1倍 | 示例线路 · 西海岸';
const cases=[
  [1280,800,'midnight',1,'ok'],
  [922,615,'glacier',1.5,'attention'],
  [768,440,'space',1,'attention'],
  [1041,681,'aurora',1.25,'stale'],
  [1440,920,'tactical',1,'ok']
];

function native({name,status}){
  const {state,card,rows,send,update,snap,probe}=window.sim;
  const row=rows.find(x=>x.name===state.selected);
  row.name=card.selected=state.selected=name;
  const now=Date.now();
  const applied={...state.network,dns:status==='attention'?'cloudflare':'alidns',ipv6:true};
  Object.assign(state,{engine:'native',lease:'owned',network:applied,applied,
    networkRecovery:{generation:3,phase:'restored'},
    tun:{integrated:true,active:false,phase:'off'},
    readiness:{summary:status,current:status!=='stale',checkedAt:now,webAt:now,generation:3},
    udpCheck:{reason:'ready',generation:3,checkedAt:now,running:false,ntp:'pass',stun:status==='attention'?'timeout':'pass'}});
  update();snap();probe();
  window.sampleFlow=(active=38,epoch=state.epoch)=>{
    const liveMap=active===null?null:{active,leaves:active>0?1:0,routes:active>0?[
      {name:state.selected,code:'US',count:active,up:250068,down:3456789,delay:149,udp:1}]:[]};
    send({type:'traffic',epoch,down:3456789,up:250068,liveMap});
  };
  window.sampleFlow();
}

function layout(){
  const issues=[];
  const rect=el=>el.getBoundingClientRect(),one=sel=>document.querySelector(sel);
  const all=sel=>[...document.querySelectorAll(sel)].filter(e=>e.offsetWidth&&e.offsetHeight);
  const identity=e=>e.id||e.className||e.tagName;
  const overlap=(a,b)=>{
    const x=rect(a),y=rect(b);
    if(y.left<x.right-.75&&x.left<y.right-.75&&x.top<y.bottom-.75&&y.top<x.bottom-.75)
      issues.push(identity(a)+' covers '+identity(b));
  };
  const region=rect(one('#hero'));
  for(const item of all('.hero-info>*,.map-actions>.secondary,#overviewCheck,#overviewConnections,#ownedStarMap')){
    const r=rect(item);
    if(r.top<region.top-1||r.bottom>region.bottom+1||r.left<0||r.right>innerWidth)
      issues.push('clipped '+identity(item));
  }
  for(const item of all('.hero-stats>div,.hero-stats label,.hero-actions>button,.map-actions>button,.traffic .rates,.traffic .rate')){
    if(item.scrollWidth>item.clientWidth+2)issues.push('overflow '+identity(item)+' '+(item.scrollWidth-item.clientWidth));
  }
  const controls=all('.hero-actions>button,.map-actions>button,#overviewConnections,#changeOrigin');
  controls.forEach((item,index)=>{
    const b=rect(item);
    const hit=document.elementFromPoint(b.x+b.width/2,b.y+b.height/2);
    if(!item.contains(hit))issues.push('unreachable '+identity(item));
    for(const next of controls.slice(index+1))overlap(item,next);
  });
  for(const item of all('.hero-info>*'))for(const map of all('.map-actions,#routeBadge,#sky .pin span'))overlap(item,map);
  return issues;
}

async function interactions({page,id,key,click}){
  const count=()=>id('overviewCount').textContent();
  const state=()=>id('overviewCheck').getAttribute('data-state');
  const status=()=>id('overviewDetails').textContent();
  const inspections=()=>page.evaluate(()=>sim.queue.filter(m=>m.action==='inspectHandoff').length);
  assert.equal(await inspections(),0,'reading the overview never starts an inspection');
  await id('overviewCheck').focus();
  await key('Enter');
  assert.equal(await id('readinessPanel').isVisible(),true);
  assert.equal(await inspections(),1,'keyboard opens the readiness workflow once');
  await key('Escape');
  await id('readinessPanel').waitFor({state:'hidden'});
  assert.equal(await page.evaluate(()=>document.activeElement.id),'overviewCheck');
  // The map editor and the live star map borrow the existing globe. Closing
  // either one must immediately restore the overview without a new snapshot.
  await page.evaluate(()=>{window.firstEarth=document.getElementById('earth')});
  await click('pickOrigin');
  await id('mapEditor').waitFor({state:'visible'});
  await key('Escape');
  await id('mapEditor').waitFor({state:'hidden'});
  await click('ownedStarMap');
  await id('observerDialog').waitFor({state:'visible'});
  await page.evaluate(()=>{sim.update();sampleFlow(123)});
  assert.notEqual(await count(),'123');
  await key('Escape');
  await id('observerDialog').waitFor({state:'hidden'});
  assert.equal(await page.evaluate(()=>window.firstEarth===document.querySelector('#hero #sky>#earth')),true);
  await page.evaluate(()=>sampleFlow(11));
  assert.equal(await count(),'11');
  await click('overviewConnections');
  assert.equal(await id('connectionsPage').isVisible(),true);
  await click('overview');await enterProfessional(page);
  assert.equal(await count(),'—','no old active count on re-entry');
  await page.evaluate(()=>sampleFlow(0));assert.equal(await count(),'0');
  await page.evaluate(()=>sampleFlow(31,sim.state.epoch-1));assert.equal(await count(),'0');
  await page.evaluate(()=>sampleFlow(98765));assert.equal(await count(),'98765');
  await page.evaluate(()=>sampleFlow(-1));assert.equal(await count(),'—');
  await page.evaluate(()=>{sampleFlow(22);sampleFlow(null)});assert.equal(await count(),'—');
  await page.evaluate(()=>{sampleFlow(21);sim.window(true);sampleFlow(45);sim.window(false)});
  assert.equal(await count(),'—','hidden windows discard samples');
  await page.evaluate(()=>{sampleFlow(17);sim.state.selected=sim.rows[1].name;sim.update();sim.snap()});
  assert.equal(await count(),'—','selection changes invalidate samples');
  assert.equal(await id('nodeTitle').locator('.overview-name').count(),0,'provider note is cleared on a plain title');

  // Exercise expiration deterministically using the existing overview clock.
  await page.evaluate(()=>{
    const original=Date.now,base=Date.now();
    sampleFlow(9);
    try{
      Object.defineProperty(performance,'now',{configurable:true,value:()=>Number.MAX_SAFE_INTEGER});
      Date.now=()=>base+61000;
      window.OrbitOverview43.tick();
    }finally{delete performance.now;Date.now=original}
  });
  assert.equal(await count(),'—');
  assert.equal(await state(),'stale');
  assert.match(await status(),/NTP 与 STUN 通过/);
  await page.evaluate(()=>{sim.state.udpCheck.checkedAt=Date.now()-601000;sim.update()});
  assert.match(await status(),/UDP 需复测/);
  await page.evaluate(()=>{
    sim.state.udpCheck.checkedAt=Date.now();
    sim.state.networkRecovery.generation++;sim.update();
  });
  assert.doesNotMatch(await status(),/通过/);
  assert.equal(await state(),'stale');
  await page.evaluate(()=>{
    const s=sim.state;
    s.udpCheck.generation=s.readiness.generation=s.networkRecovery.generation;
    s.udpCheck.stun='timeout';s.readiness.summary='attention';
    sim.update();
  });
  assert.match(await status(),/STUN 未通过/);
  assert.equal(await state(),'attention');
  await page.evaluate(()=>{
    const s=sim.state;
    s.udpCheck.reason='tun';
    s.tun={phase:'off',trialCurrent:true,lastCheckedAt:Date.now(),trial:{ok:true,epoch:s.epoch,
      tcp4:'pass',udp4:'pass',tcp6:'pass',udp6:'pass',dns:'pass',routes:'pass',closed:'pass'}};
    sim.update();
  });
  assert.match(await status(),/双栈自检通过/);
  await page.evaluate(()=>{sim.state.tun.trial.dns='fail';sim.update()});
  assert.doesNotMatch(await status(),/双栈自检通过/);
  await page.evaluate(()=>{
    const row=sim.rows[1];
    row.name=sim.card.selected=sim.state.selected='🇺🇸 美国03-0.1倍｜<img src=X onerror=alert(1)>';
    sim.snap();
  });
  assert.equal(await id('nodeTitle').locator('img').count(),0);
  assert.match(await id('nodeTitle').textContent(),/<img/);
  await page.evaluate(()=>{sim.state.testing=true;sim.update();sampleFlow(33)});
  assert.equal(await id('overviewCheck').isVisible(),false);
  assert.equal(await id('overviewConnections').isVisible(),false);
  assert.equal(await id('nodeTitle').locator('.overview-name').count(),0);
  await page.evaluate(()=>{sim.state.testing=false;sim.state.running=false;sim.update()});
  assert.equal(await id('overviewCheck').isVisible(),false);
  assert.equal(await id('overviewDetails').isVisible(),false);
}

async function run(){
  fs.mkdirSync(dest,{recursive:true});
  const browser=await start();
  try{
    for(const [width,height,theme,deviceScaleFactor,status] of cases){
      const env=await setup(browser,{width,height,theme,deviceScaleFactor,run:true,seed:2,
        reducedMotion:theme==='tactical'?'no-preference':'reduce'});
      const {page,done,id}=env;
      try{
        assert.equal(await id('overviewCheck').isVisible(),false);
        assert.equal(await page.evaluate(()=>typeof window.OrbitReadiness?.open),'function');
        await page.evaluate(native,{name:title,status});
        await page.waitForFunction(()=>!document.getElementById('earth').dataset.flying);
        await page.evaluate(()=>document.fonts.ready);
        assert.equal(await id('nodeTitle').textContent(),title);
        assert.equal(await id('nodeTitle').getAttribute('title'),title);
        assert.equal(await id('overviewCheck').isVisible(),true);
        assert.equal(await id('overviewCheck').getAttribute('data-state'),status);
        assert.equal(await id('overviewCount').textContent(),'38');
        assert.equal(await id('overviewConnections').getByText('活跃连接').count(),1);
        assert.equal(await id('pickOrigin').getAttribute('aria-label'),'选择起点');
        assert.deepEqual(await page.evaluate(layout),[],theme+' '+width+'×'+height);
        await page.screenshot({path:path.join(dest,theme+'-'+width+'.png'),animations:'disabled',scale:'css'});
        for(const [lease,caption] of [['external','其他代理生效'],['conflict','代理归属冲突'],['recoverable','待恢复代理'],['off','仅本机端口']]){
          await page.evaluate(lease=>{sim.state.lease=lease;sim.update()},lease);
          assert.equal(await id('overviewCheck').textContent(),caption);
          assert.notEqual(await id('overviewCheck').getAttribute('data-state'),'ok');
          assert.deepEqual(await page.evaluate(layout),[],theme+' ownership '+lease);
          if(theme==='space'&&lease==='conflict')await page.screenshot({path:path.join(dest,'space-conflict.png'),animations:'disabled',scale:'css'});
        }
        await page.evaluate(()=>{sim.state.lease='owned';sim.update()});
        if(theme==='midnight')await interactions(env);
        if(theme==='space'){
          await page.evaluate(()=>{sim.rows[10].delay=-1;sim.snap()});
          assert.deepEqual(await page.evaluate(layout),[],'missing latency at minimum size');
        }
        if(theme==='tactical'){
          await page.evaluate(()=>sim.window(true));
          assert.equal(await page.evaluate(()=>document.documentElement.hasAttribute('data-suspended')),true);
        }
        console.log('PASS overview',theme,width,height,deviceScaleFactor);
      }finally{await done()}
    }
    const env=await setup(browser,{profile:false,parallel:true,globe:false,seed:0});
    try{
      assert.equal(await env.id('overviewCheck').isVisible(),false);
      assert.equal(await env.id('overviewConnections').isVisible(),false);
    }finally{await env.done()}
    console.log('PASS overview read-only isolation, freshness, keyboard and navigation');
  }finally{await browser.close()}
}
run().catch(e=>{console.error(e);process.exitCode=1});
