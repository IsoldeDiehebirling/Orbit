'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {start,setup,root,enterProfessional}=require('./scenario.cjs');
const out=path.join(root,'build','artifacts','watch340');
fs.mkdirSync(out,{recursive:true});
const source=require('./watchfeed.cjs');
const q='.obl-query',exp='.ob-explore',live='.wm-live b',other='.wm-candidate b',fixed='.wm-candidate[data-chosen]',tag=r=>'.wm-frame .duet-tag[data-role='+r+']';
const row=name=>'.obl-node[data-name="'+name+'"]';
const commands=p=>p.evaluate(()=>sim.queue.filter(m=>m.type!=='ready'&&m.type!=='window'&&m.action!=='state'));
async function fixture(browser,options={}){
  const h=await setup(browser,{width:1280,height:800,...options,hostOnly:true,profile:false,run:false,seed:0});
  const p=h.page;
  await p.evaluate(source);
  const $=s=>p.locator(s);
  const shot=async name=>{
    await settle();
    await p.screenshot({path:path.join(out,name+'.png'),animations:'disabled'});
  };
  const settle=async()=>{await p.waitForFunction(()=>!document.getElementById('earth').dataset.flying);await p.waitForTimeout(110)};
  const enter=async(count=0)=>{
    await h.click('launchObserver');
    await $('.ob-pipe').waitFor();
    assert.equal(await $('.ob-pipe').getAttribute('aria-pressed'),'true');
    await $('.ob-actions .primary').click();
    await p.evaluate(n=>ref.init(n),count);
    await $(exp).waitFor();
  };
  return {...h,p,$,enter,settle,shot};
}
const layout=(p)=>p.evaluate(()=>{
  const outer=document.querySelector('#observerDialog');
  const overflow=[],rect=outer.getBoundingClientRect();
  const inside=(r,b)=>r.top>=b.top-1.5&&r.left>=b.left-1.5&&r.bottom<=b.bottom+1.5&&r.right<=b.right+1.5;
  if(!inside(rect,{top:0,left:0,right:innerWidth,bottom:innerHeight}))overflow.push(['dialog bounds',rect]);
  for(const el of document.querySelectorAll('#observerDialog,.ob-head,.ob-panel,.ob-stat,.ob-foot,.ob-summary,.ob-actions,.ob-note,.ob-channels,.ob-error,.wm-view,.wm-map,.wm-strip,.wm-card,.wm-key,.wm-frame,.wm-dock,.wm-list,.obl-panel,.obl-tools,.obl-info,.obl-region,.obl-field')){
    const r=el.getBoundingClientRect();
    if(!r.width||!r.height)continue;
    const ok=el.closest('.ob-list')?r.left>=rect.left&&r.right<=rect.right:inside(r,rect);
    if(!ok||el.scrollWidth>el.clientWidth+2||el.scrollHeight>el.clientHeight+2)
      overflow.push([el.id||el.className,el.scrollWidth,el.clientWidth,el.scrollHeight,el.clientHeight]);
  }
  return overflow;
});
async function core(browser,globe){
  const {p,$,key,click,settle,shot,done,issues}=await fixture(browser,{globe,theme:globe?'midnight':'glacier'});
  try{
    const mode=globe?'3d':'flat',keys=[live,other];
    const labels=()=>p.evaluate(keys=>keys.map(s=>document.querySelector(s)?.textContent),keys);
    const before=await p.evaluate(()=>{window.theEarth=document.querySelector('#earth');return [theEarth.tabIndex,theEarth.getAttribute('aria-label'),theEarth.dataset.health,JSON.stringify(localStorage)]});
    await click('launchObserver');
    assert.deepEqual(await commands(p),[]);
    await $('.ob-http').click();
    assert.match(await $('#ob-scope').innerText(),/认证字段/);
    await $('.ob-pipe').click();
    assert.match(await $('#ob-scope').innerText(),/无需读取配置/);
    assert.deepEqual(await commands(p),[]);
    await shot(mode+'-permission');
    await $('.ob-actions .primary').click();
    assert.deepEqual(await commands(p),[{type:'observer',action:'startPipe',requestId:1,confirmed:true}]);
    await p.evaluate(()=>ref.init());
    assert.equal(await $('.ob-summary h3').innerText(),'美国 03');
    assert.equal(await $('.ob-row[data-code="ZZ"]').count(),1);
    await shot(mode+'-summary');
    await $('.ob-row[data-code=JP]').click();
    assert.deepEqual(await labels(),['美国 03','浏览节点']);
    assert.equal(await $('.obl-region').inputValue(),'JP');
    assert(await $('.wm-frame #earth').evaluate(el=>window.theEarth===el));
    await $(row('日本 02')).hover();
    await p.waitForFunction(()=>document.querySelector('.wm-candidate b').textContent==='日本 02');
    await settle();
    assert.equal(await $(tag('target')).innerText(),'日本');
    assert.equal(await $(tag('active')).innerText(),'美国');
    assert(await $('.wm-frame .duet-track').getAttribute('d'));
    await $(tag('target')).click();
    assert(await $(fixed).isVisible());
    await $(row('JP-01')).hover();await p.waitForTimeout(140);
    assert.deepEqual(await labels(),['美国 03','日本 02']);
    await $(tag('active')).click();
    assert.equal(await $('.obl-region').inputValue(),'');
    assert.equal(await p.evaluate(()=>document.activeElement.dataset.name),'美国 03');
    assert.deepEqual(await labels(),['美国 03','日本 02']);
    await p.evaluate(()=>ref.next('新加坡 03'));
    await settle();
    assert.deepEqual(await labels(),['新加坡 03','日本 02']);
    assert.equal(await $(tag('active')).innerText(),'新加坡');
    assert.equal(await $(tag('target')).innerText(),'日本');
    await shot(mode+'-follow');
    await $('.wm-recent').click();assert.deepEqual(await labels(),['新加坡 03','美国 03']);
    await p.evaluate(()=>ref.next('美国 03'));await settle();
    assert.deepEqual(await labels(),['美国 03','浏览节点']);
    assert.equal(await $(fixed).count(),0);
    await $(row('美国 03 ')).click();
    assert.equal(await $(other).textContent(),'美国 03 ');
    await p.evaluate(()=>{
      const d=ref.last;
      d.ObservedOthers=d.ObservedOthers.filter(n=>n.Name!=='美国 03 ');
      ref.update(d);
    });
    assert.equal(await $(fixed).count(),0);
    assert.match(await $('.wm-note').innerText(),/已移出/);
    await $(q).fill('ｓｇ ０３');
    await $(q).focus();await key('ArrowDown');await key('Enter');
    assert.deepEqual(await labels(),['美国 03','新加坡 03']);
    assert.equal(await $(fixed).count(),1);
    await p.evaluate(()=>ref.next('', 'rule'));await settle();
    assert.deepEqual(await labels(),['按目标分流','新加坡 03']);
    assert.equal(await $(tag('active')).isVisible(),false);
    assert.equal(await $(tag('target')).innerText(),'新加坡');
    assert.equal(await $('.wm-frame .end-mark').isVisible(),false);
    assert(await $('.wm-frame .duet-track').getAttribute('d'));
    await shot(mode+'-rules');
    await key('Escape');assert.equal(await $(q).inputValue(),'');assert.equal(await $(fixed).count(),1);
    await key('Escape');assert.equal(await $(fixed).count(),0);
    await key('Escape');assert.equal(await $('.wm-view').count(),0);
    assert(await $('.ob-sky #earth').evaluate(el=>el===window.theEarth));
    await $(exp).click();
    await $(q).fill('美国');await key('ArrowDown');
    await $(tag('target')).waitFor();
    await $('.wm-candidate').click();assert.equal(await $(fixed).count(),1);
    await p.evaluate(()=>{
      const d=ref.last;d.Regions.push({Code:'DE',Nodes:[d.Regions[0].Nodes[0]]});ref.update(d);
    });
    assert.match(await $('.wm-candidate .wm-meta').innerText(),/冲突/);
    await settle();assert.equal(await $(tag('target')).isVisible(),false);
    await p.evaluate(()=>{ref.last.Regions.pop();ref.next('日本 02')});
    await settle();assert.equal(await $(tag('target')).innerText(),'美国');
    await p.evaluate(()=>{const d=ref.last;d.Regions[0].Nodes[0].Delay=0;ref.update(d)});
    assert.equal(await $('.wm-candidate strong').innerText(),'未成功');
    await p.evaluate(()=>{const d=ref.last;d.Regions[0].Nodes[0].Delay=-1;ref.update(d)});
    assert.equal(await $('.wm-candidate strong').innerText(),'暂无记录');
    await key('F5');await key('F5');assert.equal((await commands(p)).filter(m=>m.action==='refresh').length,1);
    await p.evaluate(()=>ref.update());
    await p.evaluate(()=>sim.window(true));
    assert.equal(await $('#observerDialog').count(),0);
    assert.equal(await $('.duet-layer').count(),0);
    await p.evaluate(()=>sim.window(false));
    assert.deepEqual(await p.evaluate(()=>[theEarth.tabIndex,theEarth.getAttribute('aria-label'),theEarth.dataset.health,JSON.stringify(localStorage)]),before);
    await click('launchObserver');await $('.ob-actions .primary').click();
    await p.evaluate(()=>ref.update(ref.data(),1));
    assert.equal(await $('#observerDialog').getAttribute('data-stage'),'ask');
    await p.evaluate(()=>ref.init());await $(exp).click();await $(row('日本 02')).hover();
    await p.evaluate(()=>sim.send({type:'observerState',active:false,requestId:2,error:'连接已结束'}));
    await p.waitForTimeout(220);
    assert.equal(await $('.wm-view,.obl-node,.duet-layer').count(),0);
    assert.equal(await $('#sky #earth').count(),1);
    assert.equal(await $('.ob-pipe').getAttribute('aria-pressed'),'true');
    assert(!/美国 03|新加坡 03/.test(await $('#observerDialog').innerText()));
    await key('Escape');
    assert.deepEqual((await commands(p)).map(x=>[x.action,x.requestId]),[['startPipe',1],['refresh',1],['stop',1],['startPipe',2]]);
    assert.deepEqual(issues,[]);
    console.log('PASS',mode,'permission, IPC ticket, hover, region and reverse reveal, current changes, previous, stale pin, rule mode, empty and failed delays, refresh, suspension, old result isolation');
  }catch(e){console.error(issues);await p.screenshot({path:path.join(out,'issue.png')});throw e}
  finally{await done()}
}

async function screens(browser){
 const {p,$,enter,click,shot,done,key}=await fixture(browser,{width:922,height:560,theme:'glacier',globe:false,motion:'reduce',deviceScaleFactor:1.5});
 try{
   const sizes=[[768,440],[800,500],[922,560],[960,608],[1100,620],[1152,680],[1280,720],[1430,825],[1600,900],[1920,1080],[2350,1240]];
   const skipped=[];
   const check=async name=>{
     const els=await layout(p);
     if(els.length)skipped.push([name,els]);
   };
   await click('launchObserver');
   for(const [width,height] of sizes.slice(0,4)){
     await p.setViewportSize({width,height});await check('access'+width);
     await $('.ob-http').click();await check('http'+width);await $('.ob-pipe').click();
   }
   await $('.ob-actions .primary').click();
   await p.evaluate(()=>ref.init(2048));
   for(const [width,height] of sizes){
     await p.setViewportSize({width,height});await check('summary'+width);
     if(width===768)await shot('small-summary');
     await $(exp).click();await p.waitForTimeout(50);await check('map'+width);
     await $(row('新加坡 03')).click();
     await p.evaluate(()=>{
       const d=ref.last;const n=d.ObservedOthers.find(n=>n.Name==='日本 02');
       const long='较长的节点名称'.repeat(19)+' 日本';
       if(n)n.Name=long;
       ref.next(long);
     });
     await p.waitForTimeout(120);await check('long'+width);
     const count=await $('.obl-node').count();
     assert(count>1&&count<40,'virtual render '+count);
     assert.equal(await p.locator('html').getAttribute('data-motion'),'reduce');
     assert.equal(await p.evaluate(()=>document.querySelector('.wm-view').getAnimations({subtree:true}).length),0);
     if([768,1152,1600].includes(width))await shot('small-'+width);
     await $(exp).click();await check('back'+width);
     await p.evaluate(()=>ref.init(2048));
   }
   for(const [width,height] of [...sizes].reverse()){
     await p.setViewportSize({width,height});
     await $(exp).click();
     await check('resize'+width);await $(exp).click();
   }
   await key('Escape');assert.equal(await $('#observerDialog').count(),0);
   assert.deepEqual((await commands(p)).map(x=>x.action),['startPipe','stop']);
   assert.deepEqual(skipped,[]);
   console.log('PASS 11 high-DPI layouts, 22 observer map round trips, 2,048 nodes, long names, reduced motion');
 }finally{await done()}
}
async function stress(browser){
 const {p,$,enter,key,done}=await fixture(browser,{width:1160,height:690,globe:true,motion:'reduce'});
 try{
   await enter(2048);
   await $(exp).click();
   const report=await p.evaluate(()=>{
      const $=q=>document.querySelector(q),listeners=document.querySelectorAll('.obl-node').length;
      const theEarth=$('#earth'),theCanvas=$('#earth canvas');
      const require=(v,k)=>{if(!v)throw Error(k)};
      const entry=$('.obl-node[data-name="新加坡 03"]');
      entry.click();entry.focus();
      const area=$('.obl-scroll');
      const start=performance.now();
      let total=0,maximum=0;
      for(let i=0;i<72;i++){
        const state=ref.last;
        state.Regions[1].Nodes[0].Delay=i+77;
        state.ObservedOthers.forEach((n,j)=>n.Delay=42+((i*3+j)%170));
        const now=performance.now();
        ref.next(i%2?'日本 02':'美国 03');
        void area.offsetHeight;
        const t=performance.now()-now;
        total+=t;maximum=Math.max(maximum,t);
        require($('.wm-live b').textContent===state.Node,'active');
        require($('.wm-candidate strong').textContent===(i+77)+' ms','pinned metric');
        require(document.activeElement===entry,'focus moved');
        require($('#earth')===theEarth&&$('#earth canvas')===theCanvas,'duplicate map');
        require(document.querySelectorAll('.obl-node').length<=28,'unbounded list');
      }
      for(let i=0;i<32;i++){
        $('.ob-explore').click();
        require(!$('.wm-map')&&!$('.duet-layer')&&!$('.obl-panel'),'retained lists');
        $('.ob-explore').click();
        require($('#earth')===theEarth&&$('#earth canvas')===theCanvas&&document.querySelectorAll('.duet-layer').length===1,'map');
        if(i%4===0)ref.next('新加坡 03');
      }
      return {elapsed:performance.now()-start,mean:total/72,max:maximum,visible:listeners};
   });
   await $('.ob-stop').click();
   assert.deepEqual((await commands(p)).map(x=>x.action),['startPipe','stop']);
   assert.equal(await $('.wm-view,.duet-layer,.obl-node').count(),0);
   assert.equal(await $('#sky #earth').count(),1);
   console.log('PASS 72 changes with a pinned and focused node, 32 remounts, one globe and no additional host requests',JSON.stringify(report));
 }finally{await done()}
}
async function returnToHome(browser,width,height){
  const {p,$,click,key,done}=await fixture(browser,{width,height});
  try{
    const home=$('#o5prism'),watch=$('#o5prism [data-act=observer]:visible').first();
    async function openWatch(){
      // This host-only fixture has no runtime or subscription library. The
      // rail may hide its shortcuts, but global search also offers Observer.
      await home.locator('.pm-quick [data-act=observer]').waitFor({state:'attached'});
      if(await watch.isVisible()){await watch.click();return}
      console.log('Observer via global search',width,height,await home.locator('.pm-quick').evaluate(el=>({
        height:el.clientHeight,visibility:getComputedStyle(el.querySelector('.pm-faves')).visibility
      })));
      await home.locator('[data-act=extras]').click();
      await home.locator('.pm-menu [data-act=commands]').click();
      await $('#commandQuery').fill('只读监控');
      await $('#commandResults [role=option]').filter({hasText:'只读监控 Clash Verge'}).click();
    }
    await click('overview');await home.waitFor();
    await openWatch();await $('#observerDialog .ob-pipe').waitFor();
    assert.deepEqual(await commands(p),[]);
    await key('Escape');await home.waitFor();
    assert.equal(await $('#observerDialog').count(),0);
    assert.deepEqual(await commands(p),[]);
    await openWatch();await $('.ob-actions .primary').click();
    await p.evaluate(()=>ref.init());await $('#observerDialog .ob-summary h3').waitFor();
    assert.equal(await home.isVisible(),false);
    assert.equal(await $('.ob-summary h3').innerText(),'美国 03');
    await key('Escape');await home.waitFor();
    assert.equal(await $('#observerDialog').count(),0);
    assert.deepEqual((await commands(p)).map(m=>[m.type,m.action]),[['observer','startPipe'],['observer','stop']]);
    await enterProfessional(p);await $('#launchObserver').waitFor();
    assert.equal(await $('#sky #earth').count(),1);
    console.log('PASS',width,height,'home, consent cancellation, live observer, stop and return to professional view');
  }finally{await done()}
}
async function returnToMap(browser){
 const {p,$,enter,done,click}=await fixture(browser,{width:1252,height:786,globe:true,motion:'reduce',parallel:true});
 try{
   await enter(2048);
   await p.evaluate(()=>ref.next('日本 02'));
   await $(exp).click();
   assert.match(await $('.wm-recent').getAttribute('title'),/美国 03/);
   await $('.obl-region').selectOption('JP');
   await $(q).fill('备用');
   const y=()=>$('.obl-scroll').evaluate(el=>el.scrollTop);
   await $('.obl-scroll').evaluate(el=>el.scrollTop=13075);
   const before=await y();
   assert(Math.abs(before-13075)<2);
   const hit=await p.waitForFunction(()=>{
      const box=document.querySelector('.obl-scroll').getBoundingClientRect();
      return Array.from(document.querySelectorAll('.obl-node')).find(n=>{
         const y=n.getBoundingClientRect();return y.top>box.top+1&&y.bottom<box.bottom;
      })?.dataset.name;
   });
   const item=await hit.jsonValue();await hit.dispose();
   assert(item);await $(row(item)).click();
   await $(exp).click();assert.equal(await $('.wm-view,.duet-layer,.obl-node').count(),0);
   await p.evaluate(name=>{
     ref.next('新加坡 03');
     const n=ref.last.ObservedOthers.find(r=>r.Name===name);
     n.Delay=293;n.At=Date.now()-67000;ref.update();
   },item);
   await $(exp).click();
   assert.equal(await $(q).inputValue(),'备用');assert.equal(await $('.obl-region').inputValue(),'JP');
   assert.equal(await $(other).textContent(),item);
   assert.equal(await $('.wm-candidate strong').innerText(),'293 ms');
   assert.match(await $('.wm-recent').getAttribute('title'),/日本 02/);
   assert(Math.abs((await y())-before)<=2,'lost scroll offset');
   const left=$(row(item));
   const oldTime=await left.locator('.obl-time').textContent();
   await p.evaluate(name=>{
     const n=ref.last.ObservedOthers.find(r=>r.Name===name);
     n.Delay=0;n.At=Date.now();ref.update();
   },item);
   assert.equal(await left.locator('.obl-ms').textContent(),'未成功');
   assert.notEqual(await left.locator('.obl-time').textContent(),oldTime);
   await p.evaluate(name=>{
     const n=ref.last.ObservedOthers.find(r=>r.Name===name);
     n.Delay=-1;n.At=0;ref.update();
   },item);
   assert.equal(await left.locator('.obl-ms').textContent(),'暂无记录');
   assert.equal(await left.locator('.obl-time').textContent(),'');
   await $(exp).click();
   await p.evaluate(name=>{ref.next(name);ref.next('美国 03')},item);
   await $('.ob-row[data-code="SG"]').click();
   assert.equal(await $('.obl-region').inputValue(),'SG');
   assert.equal(await $(q).inputValue(),'');assert.equal(await $(fixed).count(),0);
   await $(row('新加坡 03')).click();await $(exp).click();
   await p.evaluate(()=>{
     const removed=ref.last.Regions.pop();ref.update();
     ref.last.Regions.push(removed);ref.update();
   });
   await $(exp).click();
   assert.equal(await $(fixed).count(),0);
   await $(row('新加坡 03')).click();await $(q).fill('新加坡');
   await $(exp).click();await $('.ob-stop').click();
   await enter(2048);await $(exp).click();
   assert.equal(await $(q).inputValue(),'');assert.equal(await $('.obl-region').inputValue(),'');
   assert.equal(await y(),0);assert.equal(await $(fixed).count(),0);
   assert.equal(await $('.wm-recent').isVisible(),false);
   await $('.ob-stop').click();
   assert.deepEqual((await commands(p)).map(x=>x.action),['startPipe','stop','startPipe','stop']);
   console.log('PASS in-session return to pinned map, updated delay and time, prior client route, filter and scroll, explicit region, no stale pin or data crossing consent');
 } finally{await done()}
}
async function touch(browser){
 const {p,$,enter,done}=await fixture(browser,{width:922,height:560,globe:false,hasTouch:true});
 try{
   await enter();
   await $(exp).tap();await $(row('日本 02')).tap();
   assert.equal(await $(fixed).count(),1);
   await $('.obl-reset').tap();
   assert.equal(await $(fixed).count(),0);
   await $(row('新加坡 03')).tap();
   await p.waitForTimeout(100);await $(tag('target')).tap();
   assert.equal(await p.evaluate(()=>document.activeElement.dataset.name),'新加坡 03');
   await $(exp).tap();await $('.ob-stop').tap();
   assert.deepEqual((await commands(p)).map(x=>x.action),['startPipe','stop']);
   console.log('PASS touch emulation, lock and reset, geographic recall and stop');
 }finally{await done()}
}
(async()=>{
 const b=await start(),which=process.argv[2]||'all';
 try{
   if(which==='all'||which==='core'){await core(b,true);await core(b,false)}
   if(which==='all'||which==='home'){await returnToHome(b,888,592);await returnToHome(b,1152,712)}
   if(which==='all'||which==='resume')await returnToMap(b);
   if(which==='all'||which==='touch')await touch(b);
   if(which==='all'||which==='stress')await stress(b);
   if(which==='all'||which==='sizes')await screens(b);
 }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
