// Isolated, offline QA: a browser mock retains the native message shape. No Clash credentials or PUTs.
const {enterProfessional}=require('./scenario.cjs');
const fs=require('node:fs'),path=require('node:path');
const assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..');
const shots=path.join(root,'build','artifacts',process.argv[2]||'ui');
fs.mkdirSync(shots,{recursive:true});
const file='https://orbit.local/index.html?v=6.7.10';
const err=[];
function fakeClash(){
  // This fixture exercises the explicitly opted-in exit-city lookup workflow.
  if(!localStorage.getItem('orbit.prefs.v1'))localStorage.setItem('orbit.prefs.v1',JSON.stringify({locate:true,autoMeasure:true}));
  const hooks=[],queue=[];
  const send=data=>{for(const f of hooks)f({data})};
  const regions=['HK','JP','SG','TW','US'],names=['香港','日本','新加坡','台湾','美国'];
  const nodes=regions.map((Code,i)=>({Code,Error:'',Nodes:Array.from({length:6},(_,j)=>({
    Name:'['+(j<3?'高级':'基础')+'] '+names[i]+' 0'+(j%3+1),Selected:false,CanSelect:true,
    Delay:j>=3?(j===5?-1:0):[49,73,94,113,185][i]+[0,17,33][j],At:'/Date('+Date.now()+')/'
  }))}));
  let epoch=0,compact=false,pinned=false,fullscreen=false;
  const index={US:['Los Angeles',34.05223,-118.24368],JP:['Tokyo',35.68,139.74],SG:['Singapore',1.3,103.85],TW:['Taipei',25.04,121.53],HK:['Hong Kong',22.35,114.1]};
  function snapshot(leaf,lookup=true,mode='global',exit=true) {
    const code=nodes.find(g=>g.Nodes.some(n=>n.Name===leaf)).Code;
    for(const g of nodes)for(const n of g.Nodes)n.Selected=mode==='global'&&n.Name===leaf;
    const data={Node:mode==='global'?leaf:'',GlobalSelection:leaf,Mode:mode,Error:'',Version:'v1.19',MixedPort:7897,
       Regions:nodes,Tun:false,ActiveDelay:nodes.flatMap(g=>g.Nodes).find(n=>n.Name===leaf).Delay};
    const gen=++epoch;
    send({type:'snapshot',data,port:7897,generation:gen,enabled:lookup&&mode==='global',route:{Kind:'Local',Port:7897}});
    send({type:'probing',generation:gen});send({type:'probe',generation:gen,probe:{Port:7897,Status:'Up',Detail:'正常',Milliseconds:100}});
    send({type:'probe',generation:gen,probe:{Port:7899,Status:'Idle',Detail:'未启用'}});
    if(lookup&&mode==='global'&&exit){
      const [City,Lat,Lon]=index[code];
      send({type:'exit',result:{Valid:true,City,Lat,Lon,Country:code},generation:gen});
    }
  }
  function setup(m) {
    if(m.type==='ready'){
      snapshot('[高级] 美国 03',m.locate);
      send({type:'traffic',down:921006,up:128064});
      setInterval(()=>send({type:'traffic',down:10000+Math.round(Math.random()*5000),up:2345}),1000);
    }else if(m.type==='window'){
      if(m.action==='compact'||m.action==='compactKey'){compact=!compact;pinned=false;fullscreen=false}
      if(m.action==='fullscreen'||m.action==='fullscreenKey'){fullscreen=!fullscreen;compact=pinned=false}
      if(m.action==='exitFullscreen')fullscreen=false;
      if(m.action==='pin'&&compact)pinned=!pinned;
      send({type:'windowState',hidden:false,compact,pinned,maximized:false,fullscreen});
    }else if(m.type==='select'){
      snapshot(m.target);send({type:'selection',error:''});
    }else if(m.type==='settings'){
      snapshot(nodes.flatMap(g=>g.Nodes).find(n=>n.Selected)?.Name||'[高级] 美国 03',m.locate);
    }
  }
  window.chrome=window.chrome||{};
  Object.defineProperty(window.chrome,'webview',{value:{addEventListener:(n,f)=>hooks.push(f),postMessage:m=>{queue.push(m);setTimeout(()=>setup(m),1)}}});
  function disconnected(){
    const data={Node:'',GlobalSelection:'',Mode:'',Error:'无法读取 Clash 控制器',Version:'',MixedPort:0,Regions:[],Tun:false,ActiveDelay:-1};
    send({type:'snapshot',data,port:7897,generation:++epoch,enabled:false,route:{Kind:'Unknown',Port:0}});
    send({type:'probe',generation:epoch,probe:{Port:7897,Status:'Unknown',Detail:'等待控制器恢复',Milliseconds:0}});
  }
  window.offline={send,snapshot,queue,disconnected,nodes,probe:(Status,Detail,Milliseconds)=>
    send({type:'probe',generation:epoch,probe:{Port:7897,Status,Detail,Milliseconds}})};
}
async function workflow(browser,w,h,mode){
  const page=await browser.newPage({viewport:{width:w,height:h},deviceScaleFactor:1.0});
  page.setDefaultTimeout(9000);
  page.on('pageerror',e=>err.push(e.message));
  page.on('console',m=>{if(m.type()==='error')err.push(m.text())});
  await page.route('**/*',r=>{
    const url=new URL(r.request().url());
    if(url.origin!=='https://orbit.local'||!/^\/(earth\/)?[a-z][a-z0-9_-]*\.(css|jpg|html|js)$/.test(url.pathname))return r.abort();
    const source=url.pathname.startsWith('/earth/')?'assets':'web';
    return r.fulfill({path:path.join(root,source,url.pathname)});
  });
  await page.addInitScript(fakeClash);
  if(mode==='fallback')await page.addInitScript(()=>{let get=HTMLCanvasElement.prototype.getContext;HTMLCanvasElement.prototype.getContext=function(name,...args){return name==='webgl2'?null:get.call(this,name,...args)}});
  const id=str=>page.locator('#'+str);
  const text=async str=>(await id(str).textContent()).trim();
  const click=async str=>id(str).click();
  let count=0;
  const settle=()=>page.waitForFunction(()=>!document.getElementById('earth').dataset.flying);
  async function shot(name){
    await settle();
    await page.waitForTimeout(190);
    await page.screenshot({path:path.join(shots,w+'-'+mode+'-'+name+'.png'),animations:'disabled'});
    const over=await page.evaluate(()=>{
      return [...document.querySelectorAll('#shell, .hero-info, #mini, #mini header,.mini-rates,.mini-rates>div,.mini-route, #dataPanels, #mapEditor,.map-prefs,.edit-buttons,.title-buttons,#nodeConfirm,.coords,.map-confirm,.origin-panel,.point-tools,.search-wrap,.rate,.region-row,.primary,.secondary,#bottom,.map-hint,#nodeDiff')].filter(e=>e.clientWidth>0&&e.scrollWidth-e.clientWidth>2).map(e=>[e.className||e.id,e.scrollWidth-e.clientWidth])
    });
    assert.deepEqual(over,[]);count++;
  }
  await page.goto(file);await enterProfessional(page);
  await page.waitForFunction(()=>document.querySelector('#earth').dataset.ready && document.querySelector('#nodeTitle').textContent==='美国 03');
  assert.equal(await id('earth').getAttribute('data-ready'),mode==='fallback'?'flat':'globe');
  assert.equal(await text('toPlace'),'约在洛杉矶');
  await shot('main');
  assert.equal(await text('checkSuccess'),'100');
  await click('openAtlas');
  assert.ok(await id('atlasPage').isVisible());
  assert.equal(await text('atlasTotal'),'30');
  assert.equal(await page.locator('#atlasBranches .other-line').count(),5);
  assert.equal(await page.locator('#atlasMarkers .current').count(),1);
  await shot('atlas');
  if(mode==='normal'){
    const labelCollisions=await page.evaluate(()=>{
      const labels=Array.from(document.querySelectorAll('#earth .pin span,#earth .node-spot span')).filter(el=>el.offsetWidth);
      const dots=Array.from(document.querySelectorAll('#earth .node-spot i')).filter(el=>el.offsetWidth);
      return labels.filter(el=>{
        const rect=el.getBoundingClientRect();
        return dots.some(d=>{const {x,y,width,height}=d.getBoundingClientRect();
          return rect.right>x&&rect.left<x+width&&rect.top<y+height&&rect.bottom>y});
      }).map(el=>el.textContent);
    });
    assert.deepEqual(labelCollisions,[],'region dots clear of labels');
    const target=page.locator('#atlasMarkers button[data-code=JP]');
    await target.hover();assert.match(await text('atlasTip'),/日本/);
    await target.click();assert.equal(await page.locator('#nodeTabs .selected').getAttribute('data-code'),'JP');
    await click('dismiss');
    const globe=await id('earth').boundingBox();
    await page.mouse.dblclick(globe.x+globe.width*.5,globe.y+globe.height*.52,{delay:20});
    await page.waitForSelector('body.fullscreen');
    assert.ok(await id('mapEditor').isHidden(),'double click is distinct from selecting a point');
    if(w===1272){
      await page.waitForSelector('#atlasPage.immersive',{timeout:6800});
      await page.waitForTimeout(480);
      await shot('immersive');
      await page.mouse.move(w*.55,h*.55);
      await page.waitForSelector('#atlasPage:not(.immersive)');
    }
    await page.keyboard.press('Escape');await page.waitForSelector('body:not(.fullscreen)');
  }
  if(await id('atlasDirectory').isHidden())await click('atlasList');
  await page.locator('#atlasItems .atlas-region button').nth(1).click();
  assert.equal(await page.locator('#nodeTabs .selected').getAttribute('data-code'),'HK');
  assert.equal(await page.locator('.node-line').count(),6);
  await page.locator('.node-fav').first().click();await click('nodesSaved');
  assert.equal(await page.locator('.node-line').count(),1);
  assert.equal(await id('applyNode').isEnabled(),false);
  await click('recommendation');assert.ok(await id('applyNode').isEnabled());
  assert.equal(await page.evaluate(()=>offline.queue.filter(x=>x.type==='select').length),0);
  await click('dismiss');assert.ok(await id('atlasPage').isVisible());
  await click('atlasLines');assert.equal(await id('atlasBranches').isVisible(),false);
  await click('atlasLines');
  await click('atlasPlane');await shot('atlas-flat');
  if(mode!=='fallback'){
    await click('atlasSphere');await id('atlasSurface').selectOption('solar');
    assert.equal(await id('surface').inputValue(),'solar');
    await shot('atlas-solar');
    await id('atlasSurface').selectOption('network');await shot('network');
    await id('atlasSurface').selectOption('clean');
    assert.ok(await id('atlasMarkers').isHidden());
    await id('atlasSurface').selectOption('night');
  }else{
    assert.ok(await id('atlasSphere').isDisabled());
    assert.ok(await page.locator('#atlasSurface option[value=solar]').evaluate(o=>o.disabled));
  }
  await click('atlasOrigin');await id('pointName').fill('临时选点');
  await page.keyboard.press('F11');await page.waitForSelector('body.fullscreen');
  assert.equal(await id('pointName').inputValue(),'临时选点');
  await click('cancelMap');assert.equal(await text('atlasFrom'),'上海 · 示例');
  await page.keyboard.press('Escape');await page.waitForSelector('body:not(.fullscreen)');
  assert.ok(await id('atlasPage').isVisible());
  await page.keyboard.press('Escape');await enterProfessional(page);
  assert.ok(await id('overviewBody').isVisible());
  await click('openFull');await page.waitForSelector('body.fullscreen');
  assert.ok(await id('overviewBody').isHidden());
  await click('atlasFull');await page.waitForSelector('body:not(.fullscreen)');
  await enterProfessional(page);
  assert.ok(await id('overviewBody').isVisible());
  await click('analyticsNav');
  await shot('analytics');
  await page.locator('#analyticsPage .an-clear').click();
  await page.waitForSelector('#analyticsPage dialog[open]');await page.keyboard.press('Escape');
  await page.waitForSelector('#analyticsPage dialog[open]',{state:'hidden'});
  assert.ok(await id('analyticsPage').isVisible(),'Escape in a nested dialog leaves analysis open');
  await page.locator('.an-range [data-hours="720"]').click();
  assert.equal(await page.locator('.an-range [aria-pressed=true]').getAttribute('data-hours'),'720');
  await page.keyboard.press('F11');await page.waitForSelector('body.fullscreen');
  await page.keyboard.press('Escape');await page.waitForSelector('body:not(.fullscreen)');
  assert.ok(await id('analyticsPage').isVisible());
  await click('overview');await enterProfessional(page);
  await click('options');
  await click('settingsData');await page.waitForSelector('#analyticsPage:not([hidden])');
  assert.ok(await page.locator('#analyticsPage .an-storage').evaluate(e=>e.getBoundingClientRect().bottom<=innerHeight));
  await click('overview');await enterProfessional(page);await click('options');
  await id('quality').selectOption('eco');
  await id('routes').uncheck();assert.ok(await id('atlasMarkers').isHidden());
  await id('routes').check();
  await id('quality').selectOption('balanced');
  for(const theme of (w===1272?['space','tactical','aurora','glacier']:['glacier'])){
    await page.locator('#themePicker .theme-'+theme).click();
    await click('dismiss');await shot(theme);
    if(theme==='glacier'){
      await click('atlasNav');await shot('atlas-glacier');await click('overview');await enterProfessional(page);
      await click('pickNode');await click('nodesSaved');
      assert.equal(await page.locator('.node-line').count(),1);
      await shot('saved-node');await page.locator('.node-fav').first().click();
      assert.equal(await page.locator('.node-line').count(),0);
      await click('dismiss');
    }
    await click('options');
  }
  await page.locator('#themePicker .theme-midnight').click();
  await click('dismiss');
  await page.evaluate(()=>{
    offline.nodes.push({Code:'DE',Nodes:[{Name:'[高级] 德国 01',CanSelect:true,Delay:195,At:Date.now()}]});
    offline.snapshot('[高级] 美国 03');
  });
  assert.equal(await text('atlasTotal'),'31');
  await click('nodesNav');await page.locator('#nodeTabs [data-code=DE]').click();
  assert.equal(await page.locator('.node-line').count(),1);
  await click('dismiss');
  await page.evaluate(()=>{offline.nodes.pop();offline.snapshot('[高级] 美国 03')});
  assert.equal(await text('atlasTotal'),'30');
  if(w===922){
    await page.setViewportSize({width:922,height:560});
    await shot('short');await click('nodesNav');await shot('short-nodes');
    assert.ok(await id('applyNode').evaluate(e=>e.getBoundingClientRect().bottom<=innerHeight));
    await click('dismiss');await click('atlasNav');await shot('short-atlas');
    assert.ok(await id('atlasItems').evaluate(e=>e.scrollHeight<=e.clientHeight+1),'five regions fit in short view');
    await click('overview');await enterProfessional(page);
    await page.setViewportSize({width:w,height:h});
  }
  await click('pickOrigin');
  await shot('editor');
  await click('savedPlaces');
  assert.match(await text('cityResults'),/还没有常用/);
  await page.keyboard.press('Escape');assert.equal(await id('cityResults').isHidden(),true);
  assert.ok(await id('mapEditor').isVisible());
  await id('city').fill('ls');await id('city').press('ArrowDown');await page.keyboard.press('Enter');
  assert.equal(await id('pointName').inputValue(),'拉萨');
  await click('savePlace');assert.equal(await id('savePlace').getAttribute('aria-pressed'),'true');
  await id('city').fill('36.0919，120.3281');await id('city').press('Enter');
  assert.equal(await id('lat').inputValue(),'36.0919');
  assert.equal(await id('lon').inputValue(),'120.3281');
  await id('pointName').fill('出发点 1');await click('savePlace');
  await click('savedPlaces');assert.equal(await page.locator('#cityResults button').count(),2);
  await shot('saved');
  await page.locator('#cityResults button').last().click();assert.equal(await id('pointName').inputValue(),'拉萨');
  await click('pointUndo');assert.equal(await id('pointName').inputValue(),'出发点 1');
  await click('toggleSurface');
  assert.equal(await id('toggleSurface').getAttribute('aria-pressed'),'true');
  if(mode!=='fallback'){
    await click('northUp');await settle();
    assert.match(await page.locator('#northUp svg').evaluate(e=>e.style.transform),/rotate\(-?0(\.0+)?deg\)/);
  }
  await shot('terrain');
  await click('toggleSurface');
  await click('compactToggle');await id('mini').waitFor({state:'visible'});
  await page.setViewportSize({width:408,height:176});
  await click('miniPin');await page.waitForFunction(()=>document.getElementById('miniPin').getAttribute('aria-pressed')==='true');
  assert.equal(await text('miniFrom'),'上海 · 示例');assert.equal(await text('miniNode'),'美国 03');
  assert.equal(await text('miniTo'),'约在洛杉矶');
  await page.evaluate(()=>window.offline.send({type:'traffic',down:131072,up:1048576}));
  assert.match(await text('miniDown'),/128.0KB\/s/);
  assert.match(await text('miniUp'),/1.00MB\/s/);
  await shot('mini');
  await page.keyboard.press('Escape');await id('mini').waitFor({state:'hidden'});
  await page.setViewportSize({width:w,height:h});
  assert.equal(await id('pointName').inputValue(),'出发点 1','uncommitted draft survives mini mode');
  await page.keyboard.press('Control+m');await id('mini').waitFor({state:'visible'});
  assert.equal(await id('miniPin').getAttribute('aria-pressed'),'false');
  await click('miniRestore');await id('mini').waitFor({state:'hidden'});
  await click('routeView');await settle();
  await click('flatMode');
  await shot('flat');
  const r=await id('earth').boundingBox(),radius=Math.min(r.width*.478,r.height*.85);
  const a={x:r.width*.5+radius*15/180,y:r.height*.512-radius*11/180};
  await page.mouse.click(r.x+a.x,r.y+a.y);
  const values=await Promise.all(['lat','lon'].map(name=>id(name).inputValue().then(Number)));
  assert.ok(Math.abs(values[0]-11)<.55&&Math.abs(values[1]-15)<.55,JSON.stringify(values));
  await id('lat').fill('91');assert.equal(await id('saveOrigin').isDisabled(),true);
  assert.equal(await id('savePlace').isDisabled(),true);
  await id('lat').fill('45.125');await id('lon').fill('179.725');await id('pointName').fill('自选出发点');
  await click('saveOrigin');assert.equal(await text('fromPlace'),'自选出发点');
  await page.reload();await enterProfessional(page);await page.waitForFunction(()=>document.querySelector('#earth').dataset.ready&&document.querySelector('#nodeTitle').textContent==='美国 03');
  assert.equal(await text('fromPlace'),'自选出发点');
  await click('expandMap');
  assert.equal(await id('lat').inputValue(),'45.125');
  await click('savedPlaces');assert.equal(await page.locator('#cityResults button').count(),2);
  await page.locator('#cityResults button').first().click();
  await id('pointName').fill('改名');await click('savePlace');
  assert.equal(await page.evaluate(()=>JSON.parse(localStorage.getItem('orbit.places.v1')).length),2);
  await click('savePlace');assert.equal(await page.evaluate(()=>JSON.parse(localStorage.getItem('orbit.places.v1')).length),1);
  await id('city').fill('qingdao');await id('city').press('Enter');
  assert.equal(await id('pointName').inputValue(),'青岛');
  await settle();
  const pin=await page.locator('.start-mark i').boundingBox();
  assert.ok(pin&&pin.width>0);
  await page.mouse.move(pin.x+pin.width*.5,pin.y+pin.height*.5);await page.mouse.down();
  await page.mouse.move(pin.x+50,pin.y+40,{steps:8});await page.mouse.up();
  assert.notEqual(await id('lat').inputValue(),'36.0919');
  await click('pointUndo');assert.equal(await id('pointName').inputValue(),'青岛','one undo for an entire pin drag');
  await click('routeView');
  await click('saveOrigin');assert.equal(await text('fromPlace'),'青岛');
  await click('changeOrigin');
  if(mode!=='fallback'){
    const p={x:r.x+r.width/2,y:r.y+r.height*.515};
    await page.mouse.move(p.x,p.y);await page.mouse.down();await page.mouse.move(p.x+105,p.y-45,{steps:10});await page.mouse.up();
    assert.equal(await id('pointName').inputValue(),'青岛','drag must not change point');
    await page.mouse.click(p.x,p.y);
    assert.notEqual(await id('pointName').inputValue(),'青岛');
    await click('zoomIn');await click('zoomOut');await click('routeView');
    await shot('picked');
  }
  await click('cancelMap');assert.equal(await text('fromPlace'),'青岛');
  let changes=await page.evaluate(()=>window.offline.queue.filter(m=>m.type==='select'));assert.deepEqual(changes,[]);
  await click('pickNode');await shot('nodes');
  await id('nodeQuery').fill('高级 US 03');
  assert.equal(await page.locator('#nodeList .node-row').count(),1);
  await id('nodeQuery').fill('高级 US03');
  assert.equal(await page.locator('#nodeList .node-row').count(),1);
  assert.ok(await page.locator('#nodeList .node-row').first().isDisabled());
  await id('nodeQuery').fill('02');await id('nodeOrder').selectOption('delay');
  assert.equal(await page.locator('#nodeList .node-row').count(),10);
  assert.match(await page.locator('#nodeList .node-row').first().textContent(),/香港 02/);
  await page.locator('#nodeList .node-row').first().click();assert.equal(await id('applyNode').isEnabled(),true);
  await id('nodeQuery').fill('JP');assert.ok(await id('applyNode').isDisabled());
  await shot('filter');
  await id('nodeQuery').fill('');
  await page.locator('#nodeTabs button[data-code="JP"]').click();
  await page.locator('#nodeList .node-row').first().click();
  await shot('candidate');
  changes=await page.evaluate(()=>window.offline.queue.filter(m=>m.type==='select'));assert.deepEqual(changes,[]);
  await click('applyNode');
  await page.waitForFunction(()=>document.querySelector('#toPlace').textContent==='约在东京');
  assert.equal(await text('fromPlace'),'青岛');assert.equal(await text('nodeTitle'),'日本 01');
  await page.evaluate(()=>window.offline.send({type:'exit',result:{Valid:true,City:'Los Angeles',Lat:34,Lon:-118,Country:'US'},generation:1}));
  assert.equal(await text('toPlace'),'约在东京');
  await shot('jp');await click('options');
  assert.equal(await id('grid').isDisabled(),mode==='fallback');
  if(mode!=='fallback')await id('grid').check();
  await id('animate').uncheck();
  await id('locate').uncheck();await page.waitForFunction(()=>document.querySelector('#toPlace').textContent.includes('示意'));
  await shot('options');await click('dismiss');
  assert.equal(await text('toPlace'),'日本 · 示意');
  await click('pickOrigin');await id('city').fill('lax');await id('city').press('Enter');
  assert.equal(await id('earth').getAttribute('data-flying'),null);
  await shot('grid');await click('cancelMap');
  await page.evaluate(()=>{
    for(let i=0;i<28;i++)window.offline.probe('Up','正常',180+i);
    window.offline.probe('Down','请求超时',5000);window.offline.probe('Down','请求超时',5000);
    window.offline.probe('Unknown','待确认',2500);
  });
  await click('channelDetail');
  assert.equal(await page.locator('.probe-strip i[title]').count(),30);
  assert.equal(await page.locator('.probe-strip i.down').count(),2);
  assert.equal(await page.locator('.probe-strip i.wait').count(),1);
  await page.evaluate(()=>window.offline.probe('Up','正常',205));
  assert.match(await text('channelCards'),/连续失败0 次/);
  await shot('history');await click('dismiss');
  await page.evaluate(()=>window.offline.snapshot('[高级] 台湾 02',true,'rule'));
  assert.equal(await text('toPlace'),'无固定终点');assert.equal(await text('nodeTitle'),'规则分流');
  await click('channelDetail');assert.equal(await page.locator('.probe-strip i[title]').count(),1);
  await shot('channels');await click('dismiss');
  await page.evaluate(()=>window.offline.disconnected());
  assert.equal(await text('nodeTitle'),'内核未连接');
  assert.equal(await text('toPlace'),'无固定终点');
  await click('pickNode');assert.ok(await id('applyNode').isDisabled());await click('dismiss');
  await page.waitForFunction(()=>document.getElementById('countdown').textContent==='正在重连');
  await shot('offline');
  await page.evaluate(()=>window.offline.snapshot('[高级] 美国 03',false));
  assert.equal(await text('nodeTitle'),'美国 03');assert.equal(await text('fromPlace'),'青岛');
  await click('logNav');await shot('logs');await click('dismiss');
  const calls=await page.evaluate(()=>window.offline.queue);
  assert.equal(calls.filter(m=>m.type==='select').length,1);
  for(const token of ['179.725','青岛','出发点 1','36.0919','拉萨','改名'])assert(!JSON.stringify(calls).includes(token),'local-only: '+token);
  if(w===1272){
    // Simulate a 1.0 profile without touching the actual desktop profile.
    await page.goto(file.split('?')[0]);
    await page.evaluate(()=>{
      localStorage.setItem('orbit.prefs.v1',JSON.stringify({interval:120,clouds:false,labels:false,locate:false,animate:false,autoMeasure:false}));
      localStorage.setItem('orbit.origin.v1',JSON.stringify({name:'旧版起点',lat:31.12345,lon:91.12345}));
    });
    await page.goto(file);await enterProfessional(page);
    await page.waitForFunction(()=>document.getElementById('nodeTitle').textContent==='美国 03');
    assert.equal(await text('fromPlace'),'旧版起点');
    assert.equal(await text('toPlace'),'美国 · 示意');
    assert.equal(await id('interval').inputValue(),'120');
    for(const name of ['clouds','labels','locate','animate','autoMeasure','grid','terrain'])assert.ok(!(await id(name).isChecked()));
    assert.equal(await page.evaluate(()=>window.offline.queue.find(x=>x.type==='ready').locate),false);
    await click('pickOrigin');assert.equal(await id('lat').inputValue(),'31.12345');
    await click('cancelMap');
  }
  await page.close();
  console.log(w,h,mode,'Passed interactive cases and',count,'layout checks');
}
(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe'});
  try {
    await workflow(browser,1272,836,'normal');
    await workflow(browser,922,662,'normal');
    await workflow(browser,1120,790,'fallback');
    assert.deepEqual(err,[]);
  }finally{console.log('Browser errors:',err);await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
