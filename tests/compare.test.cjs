'use strict';
const {enterProfessional}=require('./scenario.cjs');
// Offline comparison regression with precise sample timestamps. This harness
// never talks to a controller and deliberately has no selection handler.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.join(__dirname,'..');
const dest=path.join(root,'build','compareqa340');
fs.mkdirSync(dest,{recursive:true});
const url='https://orbit.local/index.html?v=7.8.31';
const us='[高级] 🇺🇸 美国 03',jp='[高级] 🇯🇵 日本 02';
const failures=[];
function stub(){
  const names=['[高级] 🇺🇸 美国 03','[高级] 🇯🇵 日本 02','[基础] 🇭🇰 香港 02','[高级] 法国 巴黎超长线路名称供窄窗口验证 06','[高级] 韩国 01'];
  const c=['US','JP','HK','FR','KR'];
  const actions=[],listeners=[];
  const emit=data=>listeners.forEach(fn=>fn({data:structuredClone(data)}));
  let gen=1;
  function snap(k=0,at=Date.now()-1300,{mode='global',raw=names[0],empty=false,lost=false,mixed=7897,skew=103}={}){
    const delays=[k%23===4?0:193+Math.round(18*Math.sin(k*.65)+13*Math.cos(k*2.8))+((k%17===3)?94:0),
      k===3?0:98+Math.round(12*Math.sin(k*.88)+11*Math.cos(k*.98)),0,190,-1];
    const regions=c.map((Code,i)=>({Code,Error:'',Nodes:[{Name:names[i],Delay:delays[i],
      At:'/Date('+(at+(i===1?skew:0))+')/',CanSelect:i!==2,Selected:names[i]===raw&&mode==='global'}]}));
    if(lost)regions.splice(1,1);
    const data={Node:mode==='global'?raw:'',Mode:mode,GlobalSelection:raw,MixedPort:mixed,ActiveDelay:delays[0],Tun:false,Error:'',Regions:empty?[]:regions};
    emit({type:'snapshot',generation:gen,enabled:false,port:mixed||7897,data,route:{Kind:'Local',Port:mixed}});
  }
  function history(){
    const now=Date.now()-3000;
    for(let k=0;k<60;k++)if(k<18||k>23)snap(k,now-(59-k)*600000);
  }
  window.qa={actions,snap,history,emit,next:args=>{gen++;snap(61,Date.now()-2000,args)},get gen(){return gen}};
  window.chrome=window.chrome||{};
  Object.defineProperty(window.chrome,'webview',{value:{
    addEventListener:(name,f)=>listeners.push(f),postMessage:m=>{actions.push(m);if(m.type==='ready')queueMicrotask(()=>snap(0,Date.now()-6*86400000,{skew:30001}))}
  }});
}
async function test(browser,w,h,theme){
  const ctx=await browser.newContext({offline:true,serviceWorkers:'block',viewport:{width:w,height:h},hasTouch:true});
  await ctx.route('**/*',r=>{
    const uri=new URL(r.request().url());
    if(uri.origin!=='https://orbit.local'||!/^\/(earth\/)?[a-z][a-z0-9_-]*\.(js|css|html|jpg)$/.test(uri.pathname)){
      failures.push('non-local request');return r.abort();
    }
    return r.fulfill({path:path.join(root,uri.pathname.startsWith('/earth/')?'assets':'web',uri.pathname)});
  });
  await ctx.addInitScript(stub);
  const p=await ctx.newPage();p.setDefaultTimeout(6500);
  p.on('pageerror',e=>failures.push(e.message));
  p.on('console',e=>{if(e.type()==='error')failures.push(e.text())});
  const id=s=>p.locator('#'+s),click=s=>id(s).click(),val=s=>id(s).inputValue();
  const shot=async label=>{
    await p.waitForTimeout(210);
    await p.screenshot({path:path.join(dest,w+'-'+theme+'-'+label+'.png'),animations:'disabled'});
    const defects=await p.evaluate(()=>[...document.querySelectorAll('#profileDialog,.cp-route,.cp-metrics,.cp-big,.cp-top,.cp-summary,.cp-pick,.cp-chart-title,.cp-read,#profileChartArea,#precision,.map-hint,.map-confirm,.point-tools')]
      .filter(el=>el.clientWidth&&el.scrollWidth-el.clientWidth>2).map(el=>el.id||el.className));
    assert.deepEqual(defects,[]);
    if(await id('profileDialog').isVisible()){
      assert.ok(await id('profileDialog').evaluate(d=>d.scrollHeight<=d.clientHeight+2),'comparison should fit');
    }
  };
  await p.goto(url);await enterProfessional(p);
  await p.waitForFunction(()=>document.querySelector('#earth').dataset.ready&&document.querySelector('#nodeTitle').textContent==='美国 03');
  if(theme!=='midnight'){
    await click('options');await p.locator('.theme-'+theme).click();await click('dismiss');
  }
  await click('openCompare');
  assert.equal(await val('profileA'),us);assert.equal(await val('profileB'),jp);
  assert.ok(await id('profileEmpty').isVisible());
  assert.ok(await id('profileProbeHint').isHidden());
  assert.ok(await id('profileResume').isHidden());
  assert.equal(await id('profileChart').getAttribute('tabindex'),'-1');
  await shot('empty');
  await p.keyboard.press('Escape');
  await p.evaluate(()=>qa.snap(1,Date.now()-11*3600000));
  await click('openCompare');
  assert.match(await id('profileConclusion').textContent(),/不足/);
  assert.match(await id('profileReadA').textContent(),/ms/);
  assert.match(await id('profileReadB').textContent(),/ms/);
  assert.notEqual(await id('profileReadA').getAttribute('title'),await id('profileReadB').getAttribute('title'));
  await shot('sparse');
  const canvas=id('profileChart'),when=()=>id('profileTime').textContent();
  const sparse=await canvas.boundingBox(),latest=await when();
  await p.touchscreen.tap(sparse.x+125,sparse.y+sparse.height*.25);
  assert.equal(await when(),await id('profileReadA').getAttribute('title'));
  assert.ok(await id('profileResume').isVisible());
  await p.keyboard.press('ArrowRight');assert.equal(await when(),latest);
  await p.keyboard.press('ArrowLeft');assert.notEqual(await when(),latest);
  await p.keyboard.press('Escape');assert.ok(await id('profileDialog').isVisible());
  assert.equal(await when(),latest);assert.ok(await id('profileResume').isHidden());
  await click('closeProfile');
  await p.evaluate(()=>qa.history());
  await click('nodesNav');
  await p.locator('.node-profile[data-name="'+jp+'"]').click();
  assert.equal(await val('profileB'),jp);
  assert.match(await id('profileConclusion').textContent(),/线路 B/);
  assert.match(await p.locator('.cp-a .cp-big b').textContent(),/55 次/);
  assert.match(await p.locator('.cp-b .cp-big b').textContent(),/55 次/);
  assert.match(await id('profileReadA').textContent(),/ms.*\d\d:\d\d:\d\d\.\d\d\d/);
  assert.match(await id('profileReadB').textContent(),/ms.*\d\d:\d\d:\d\d\.\d\d\d/);
  await shot('compare');
  // Read the two white marker centres in the chart bitmap. Both observations
  // fall on one pixel column but their actual timestamps are 103 ms apart.
  const markers=await canvas.evaluate(c=>{
    const box=c.getBoundingClientRect(),scale=c.width/box.width;
    const width=Math.ceil(20*scale),left=c.width-width;
    const data=c.getContext('2d').getImageData(left,0,width,c.height).data;
    const points=[];
    for(let y=0;y<c.height;y++){
      for(let x=0;x<width;x++){
        const n=(width*y+x)*4;
        if(data[n]===255&&data[n+1]===255&&data[n+2]===255&&data[n+3]===255){
          if(!points.length||points.at(-1).bottom<y-1)points.push({top:y});
          points.at(-1).bottom=y;break;
        }
      }
    }
    return points.map(({top,bottom})=>[box.right-10,box.y+(top+bottom+1)/2/scale]);
  });
  assert.equal(markers.length,2);
  for(const [i,marker] of markers.entries()){
    await p.mouse.move(...marker);
    assert.equal(await when(),await id(i?'profileReadB':'profileReadA').getAttribute('title'));
  }
  await p.mouse.click(...markers[1]);await p.mouse.click(...markers[0]);
  assert.equal(await when(),await id('profileReadA').getAttribute('title'));
  await p.mouse.click(...markers[0]);assert.ok(await id('profileResume').isHidden());
  const plot=await canvas.boundingBox(),px=plot.x+plot.width*.52,py=plot.y+plot.height*.4;
  const tail=await when();
  await p.mouse.move(px,py);
  const hover=await when();
  assert.notEqual(hover,tail);
  await p.mouse.move(8,8);assert.equal(await when(),tail);
  await p.mouse.click(px,py);assert.ok(await id('profileResume').isVisible());
  assert.equal(await when(),hover);
  await p.mouse.move(px+110,py);await p.mouse.move(8,8);assert.equal(await when(),hover);
  await p.keyboard.press('ArrowLeft');assert.notEqual(await when(),hover);
  await p.keyboard.press('ArrowRight');assert.equal(await when(),hover);
  assert.match(await canvas.getAttribute('aria-valuetext'),/已锁定/);
  await shot('pinned');
  await p.locator('#profileRanges [data-hours="168"]').click();
  assert.equal(await when(),hover,'range change keeps the pinned timestamp');
  await click('profileResume');assert.equal(await when(),tail);
  assert.equal(await p.evaluate(()=>document.activeElement.id),'profileChart');
  await p.keyboard.press('Home');await p.keyboard.press('Enter');
  assert.ok(await id('profileResume').isVisible());
  await p.locator('#profileRanges [data-hours="24"]').click();
  assert.ok(await id('profileResume').isHidden(),'expired sample resets lock');
  await p.locator('#profileRanges [data-hours="168"]').click();
  assert.match(await p.locator('.cp-a .cp-big b').textContent(),/56 次/);
  await p.locator('#profileRanges [data-hours="720"]').click();
  assert.match(await id('profileCoverage').textContent(),/仅保留 7 天/);
  await id('profileChart').focus();await p.keyboard.press('Home');
  const start=await id('profileTime').textContent();
  assert.match(await id('profileReadB').textContent(),/未采样/);
  assert.match(await id('profileReadA').textContent(),/ms/);
  await p.keyboard.press('End');assert.notEqual(start,await id('profileTime').textContent());
  await p.keyboard.press('Escape');assert.ok(await id('drawer').isVisible());
  assert.equal(await canvas.evaluate(c=>c.width),1);
  assert.equal(await when(),'');
  await p.locator('.node-profile[data-name="'+jp+'"]').click();
  await canvas.press('Home');await p.keyboard.press('Space');
  assert.ok(await id('profileResume').isVisible());
  await id('profileA').selectOption(jp);assert.equal(await val('profileB'),us);
  assert.ok(await id('profileResume').isHidden(),'changing a route removes the old pin');
  assert.match(await id('chooseProfile').textContent(),/线路 A/);
  await id('profileB').selectOption({label:'高级 法国 巴黎超长线路名称供窄窗口验证 06'});
  await shot('long');
  await id('profileB').selectOption({label:'基础 香港 02'});assert.ok(await id('chooseProfile').isDisabled());
  assert.match(await id('profileReadB').textContent(),/未测通/);
  assert.match(await id('profileConclusion').textContent(),/缺少成功样本/);
  await id('profileA').selectOption(us);await id('profileB').selectOption(jp);
  await click('chooseProfile');
  assert.ok(await id('applyNode').isEnabled());
  assert.match(await id('applyNode').textContent(),/日本 02/);
  assert.equal(await p.locator('.node-row[aria-pressed=true]').getAttribute('data-name'),jp);
  await p.evaluate(()=>qa.next({mixed:8888}));assert.ok(await id('applyNode').isDisabled());
  await click('dismiss');await click('analyticsNav');
  await p.locator('.an-profile').first().click();assert.ok(await id('profileDialog').isVisible());
  await p.keyboard.press('Escape');assert.ok(await id('analyticsPage').isVisible());
  await click('overview');await enterProfessional(p);await click('openCompare');
  await id('profileA').selectOption(us);await id('profileB').selectOption(jp);
  await p.emulateMedia({reducedMotion:'reduce'});
  await p.waitForFunction(()=>document.documentElement.dataset.motion==='reduce');
  await p.locator('#profileRanges [data-hours="168"]').click();
  await canvas.press('Home');await p.keyboard.press('Enter');
  const locked=await when();
  await p.evaluate(()=>qa.snap(76,Date.now()-800));
  assert.equal(await when(),locked,'a live poll must not move a pinned reading');
  assert.equal(await id('profileDialog').evaluate(d=>d.getAnimations({subtree:true}).length),0);
  for(const lowMemory of [false,true]){
    await canvas.press('Home');
    if(await id('profileResume').isHidden())await p.keyboard.press('Enter');
    await p.evaluate(lowMemory=>qa.emit({type:'windowState',hidden:true,lowMemory}),lowMemory);
    assert.equal(await when(),'');assert.ok(await id('profileResume').isHidden());
    if(lowMemory)assert.equal(await canvas.evaluate(c=>c.width),1);
    await p.evaluate(()=>qa.emit({type:'windowState',hidden:false,lowMemory:false}));
    assert.equal(await when(),await id('profileReadB').getAttribute('title'));
    assert.ok(await canvas.evaluate(c=>c.width>100));
  }
  await p.emulateMedia({reducedMotion:'no-preference'});
  await p.evaluate(()=>qa.next({lost:true}));assert.ok(await id('chooseProfile').isDisabled());
  await p.evaluate(()=>qa.next({mode:'rule'}));assert.ok(await id('chooseProfile').isDisabled());
  await click('closeProfile');
  await p.evaluate(()=>qa.next({mixed:0}));
  assert.equal(await id('mainPort').textContent(),'—');
  await p.waitForFunction(()=>document.getElementById('countdown').textContent==='刷新状态');
  await p.evaluate(()=>qa.next({}));
  await p.evaluate(()=>{
    const m={type:'probe',generation:qa.gen,restored:true,probe:{Port:7897,Status:'Down',Detail:'未连接'}};
    for(let i=0;i<5;i++)qa.emit(m);
    qa.emit({type:'probing',generation:qa.gen,restored:true,remaining:18});
  });
  assert.equal(await id('checkSuccess').textContent(),'—');
  assert.match(await id('countdown').textContent(),/1[78] 秒/);
  await click('pickOrigin');
  await click('flatMode');await click('aimToggle');
  assert.equal(await id('aimToggle').getAttribute('aria-pressed'),'true');
  const init=await val('lat'),earth=await id('earth').boundingBox();
  const x=earth.x+earth.width/2,y=earth.y+earth.height/2;
  await p.mouse.move(x,y);await p.mouse.down();await p.mouse.move(x+79,y+41,{steps:6});await p.mouse.up();
  await p.waitForTimeout(120);assert.equal(await val('lat'),init);
  const coords=await id('centerPoint').textContent();assert.match(coords,/°/);
  await p.mouse.move(x+137,y-83);await p.mouse.wheel(0,-160);await p.waitForTimeout(130);
  assert.equal(await id('centerPoint').textContent(),coords,'wheel keeps crosshair anchored');
  await shot('precision');await click('takeCenter');assert.notEqual(await val('lat'),init);
  const picked=await val('lat');
  await click('pointUndo');assert.equal(await val('lat'),init);
  await click('pointRedo');assert.equal(await val('lat'),picked);
  await click('aimToggle');await p.keyboard.press('Escape');
  assert.ok(await id('mapEditor').isVisible());assert.ok(await id('takeCenter').isHidden());
  await click('globeMode');await click('aimToggle');await shot('precision-globe');
  const notice=await id('notice').boundingBox(),aim=await id('precision').boundingBox();
  assert.ok(!notice||notice.y+notice.height<aim.y,'messages should not cover crosshair controls');
  const old=await id('centerPoint').textContent();
  await id('earth').press('Shift+ArrowLeft');
  await p.waitForFunction(s=>document.getElementById('centerPoint').textContent!==s,old);
  assert.equal(await val('lat'),picked,'fine tuning should not commit the origin');
  await id('earth').press('ArrowRight');await p.waitForTimeout(80);await id('earth').press('Enter');
  assert.ok(await id('takeCenter').isHidden());assert.ok(await id('mapEditor').isVisible());
  await click('cancelMap');
  assert.equal(await p.evaluate(()=>localStorage.getItem('orbit.origin.v1')),null);
  await click('atlasNav');await click('atlasFrom');
  await p.waitForFunction(()=>!document.getElementById('earth').dataset.flying);
  await click('atlasTo');await p.waitForFunction(()=>!document.getElementById('earth').dataset.flying);
  assert.deepEqual(await p.evaluate(()=>qa.actions.filter(m=>['measure','select','service','failover'].includes(m.type))),[]);
  assert.ok(!(await p.evaluate(()=>JSON.stringify(qa.actions))).includes(coords));
  await ctx.close();
  console.log(w,h,theme,'Comparison, selection safety, restored samples, precision picking and isolation passed');
}
(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe'});
  try{
    for(const row of [[1272,836,'midnight'],[922,560,'glacier'],[1560,960,'space']])await test(browser,...row);
    assert.deepEqual(failures,[]);
  }finally{console.log('Browser errors',failures);await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
