'use strict';
const {enterProfessional}=require('./scenario.cjs');
// Source-only WebView2 simulation. No installed app, real settings, proxy or network.
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const OrbitHistory=require('../web/history.js');
const root=path.resolve(__dirname,'..'),shots=path.join(root,'build','backgroundqa');
const url='https://orbit.local/index.html';
const errors=[],unexpected=[];
fs.mkdirSync(shots,{recursive:true});

function simulatedHost(noGL){
  if(!localStorage.getItem('orbit.prefs.v1'))localStorage.setItem('orbit.prefs.v1',JSON.stringify({locate:true,autoMeasure:true}));
  const handlers=[],sent=[],draws={globe:0,programs:0,textures:0};
  const routes=[
    ['US','[高级] 🇺🇸 美国 03','Los Angeles',34.05223,-118.24368],
    ['JP','[高级] 🇯🇵 日本 02','Tokyo',35.68,139.74]
  ];
  // Advance sample time explicitly, without slowing down animation frames or native timers.
  let now=Date.UTC(2026,7,21,12,20),epoch=0,current=-1;
  Date.now=()=>now;
  const emit=data=>handlers.forEach(fn=>fn({data:structuredClone(data)}));
  function snapshot(index=0,delays=[205,87]){
    if(current!==index){current=index;epoch++}
    const [Country,Node,City,Lat,Lon]=routes[index];
    const Regions=routes.map(([Code,Name],i)=>({Code,Error:'',Nodes:[{
      Name,Delay:delays[i],Selected:i===index,CanSelect:true,At:'/Date('+(now-100)+')/'
    }]}));
    emit({type:'snapshot',port:7897,generation:epoch,enabled:true,route:{Kind:'Local',Port:7897},
      data:{Error:'',MixedPort:7897,Node,GlobalSelection:Node,Regions,ActiveDelay:delays[index],Mode:'global',Tun:false}});
    emit({type:'exit',generation:epoch,result:{Valid:true,City,Lat,Lon,Country}});
  }
  const state=(hidden,lowMemory,compact=false)=>emit({type:'windowState',hidden,lowMemory,maximized:false,
    compact,pinned:false,fullscreen:false});
  const probe=(Status,restored=false,generation=epoch)=>emit({type:'probe',generation,restored,
    probe:{Port:7897,Status,Detail:Status==='Up'?'正常':'请求超时',Milliseconds:Status==='Up'?200:5000}});
  const tick=(ms=1000)=>{now+=ms};
  const traffic=(down,up)=>emit({type:'traffic',down,up});
  window.bg={state,sent,tick,probe,traffic,snapshot,draws,emit,get epoch(){return epoch}};
  window.chrome=window.chrome||{};
  Object.defineProperty(window.chrome,'webview',{value:{
    addEventListener:(type,cb)=>{if(type==='message')handlers.push(cb)},
    postMessage:msg=>{sent.push(structuredClone(msg));if(msg.type==='ready')queueMicrotask(()=>snapshot())}
  }});
  if(noGL){
    const original=HTMLCanvasElement.prototype.getContext;
    HTMLCanvasElement.prototype.getContext=function(type,...rest){
      return type==='webgl2'||type==='webgl'?null:original.call(this,type,...rest);
    };
  }else if(window.WebGL2RenderingContext){
    const gl=WebGL2RenderingContext.prototype,draw=gl.drawArrays;
    // Counters only. Retaining context or texture references here would change
    // the behaviour that this regression is intended to observe.
    for(const [fn,field,step] of [['createTexture','textures',1],['deleteTexture','textures',-1],
      ['createProgram','programs',1],['deleteProgram','programs',-1]]){
      const original=gl[fn];
      gl[fn]=function(...args){
        const result=original.apply(this,args);
        if(this.canvas.classList.contains('earth-render')&&(step>0?result:args[0]))draws[field]+=step;
        return result;
      };
    }
    gl.drawArrays=function(...args){
      const v=draw.apply(this,args);
      if(this.canvas.classList.contains('earth-render')&&!this.isContextLost())draws.globe++;
      return v;
    };
  }
}

// Reopen a detached copy of the UI's own storage. Reading it cannot flush
// pending UI data or mutate the original store and hide a persistence error.
async function history(page){
  const {values,time}=await page.evaluate(()=>({values:Object.entries(localStorage),time:Date.now()}));
  const rows=new Map(values);
  assert.ok([...rows.keys()].some(key=>key.startsWith('orbit.history.v2.hour.')),'no persisted samples');
  const storage={get length(){return rows.size},key:i=>[...rows.keys()][i],getItem:k=>rows.get(k)??null,
    setItem:(k,v)=>rows.set(k,v),removeItem:k=>rows.delete(k)};
  return new OrbitHistory({storage,now:()=>time}).summary(24);
}

async function run(browser,width,height,mode){
  const flat=mode==='flat';
  const context=await browser.newContext({offline:true,serviceWorkers:'block',
    viewport:{width,height},deviceScaleFactor:1,reducedMotion:'reduce'});
  await context.route('**/*',route=>{
    const req=route.request(),u=new URL(req.url());
    if(req.method()!=='GET'||u.origin!=='https://orbit.local'||
       !/^\/(?:[a-z][a-z0-9-]*\.(?:html|css|js)|earth\/(?:night|day|clouds)\.jpg)$/.test(u.pathname)){
      unexpected.push(u.pathname);return route.abort();
    }
    return route.fulfill({path:path.join(root,u.pathname.startsWith('/earth/')?'assets':'web',u.pathname)});
  });
  await context.addInitScript(simulatedHost,flat);
  const p=await context.newPage();
  p.setDefaultTimeout(9500);
  p.on('pageerror',e=>errors.push(e.message));
  p.on('console',m=>{if(m.type()==='error')errors.push(m.text())});
  const id=name=>p.locator('#'+name),click=name=>id(name).click(),value=name=>id(name).inputValue();
  const text=async name=>(await id(name).textContent()).trim();
  const shot=name=>p.screenshot({path:path.join(shots,mode+'-'+name+'.png'),animations:'disabled'});
  const memoryPosts=()=>p.evaluate(()=>bg.sent.filter(m=>m.action==='backgroundMemory'));
  const alertKinds=()=>p.evaluate(()=>bg.sent.filter(m=>m.type==='window'&&m.action==='alert').map(m=>m.kind));
  const preference=()=>p.evaluate(()=>JSON.parse(localStorage.getItem('orbit.prefs.v1')).backgroundMemory);
  const message=enabled=>({type:'window',action:'backgroundMemory',enabled});
  const ready=async enabled=>{
    await p.waitForFunction(()=>document.getElementById('earth').dataset.ready&&
      document.getElementById('nodeTitle').textContent==='美国 03');
    assert.equal(await p.evaluate(()=>navigator.onLine),false);
    assert.equal(await id('earth').getAttribute('data-ready'),mode);
    assert.equal(await text('toPlace'),'约在洛杉矶');
    const sent=await p.evaluate(()=>bg.sent);
    const start=sent.findIndex(m=>m.type==='ready');
    assert.ok(start>=0&&sent.findIndex(m=>m.action==='backgroundMemory')>start,'post preference after ready');
    assert.deepEqual(await memoryPosts(),[message(enabled)]);
  };
  const retiredEarth=async()=>{
    const surfaces=await id('earth').evaluate(e=>({
      ready:e.dataset.ready||'',
      canvas:Array.from(e.querySelectorAll('canvas'),c=>[c.width,c.height]),
      hasBitmap:e.querySelector('.earth-fallback').hasAttribute('src'),
      programs:bg.draws.programs,textures:bg.draws.textures
    }));
    assert.equal(surfaces.ready,'','renderer suspended');
    assert.ok(surfaces.canvas.length===2&&surfaces.canvas.every(([w,h])=>w<=1&&h<=1),'backing stores released');
    assert.equal(surfaces.hasBitmap,false,'bitmap released');
    assert.equal(surfaces.programs,0,'no retained program');
    assert.equal(surfaces.textures,0,'no retained textures');
  };
  const windowState=async(hidden,low,expected=hidden&&low,compact=false)=>{
    await p.evaluate(args=>bg.state(...args),[hidden,low,compact]);
    await p.waitForFunction(on=>document.getElementById('shell').classList.contains('low-memory')===on,expected);
    if(hidden)assert.ok(await id('shell').evaluate(e=>e.classList.contains('paused')),'Earth paused while hidden');
    if(expected){
      await retiredEarth();
      const charts=await p.locator('#mini canvas,#chart,#profileChart').evaluateAll(
        elements=>elements.map(c=>[c.width,c.height]));
      assert.equal(charts.length,4);
      assert.ok(charts.every(([w,h])=>w<=1&&h<=1),'mini, traffic and profile charts released');
    }
  };
  const frames=()=>p.evaluate(()=>bg.draws.globe);
  const waitEarth=async (since=-1)=>{
    await p.waitForFunction(({mode,since})=>{
      const planet=document.getElementById('earth'),shell=document.getElementById('shell');
      if(shell.classList.contains('low-memory')||shell.classList.contains('paused')||
        planet.dataset.ready!==mode||planet.dataset.flying||planet.clientWidth<100||planet.clientHeight<100)return false;
      if(mode==='flat'){
        const img=planet.querySelector('.earth-fallback');
        return img&&!img.hidden&&img.complete&&img.naturalWidth>0&&img.getBoundingClientRect().width>50;
      }
      const canvas=planet.querySelector('.earth-render');
      return canvas&&!canvas.hidden&&canvas.width>100&&canvas.height>100&&bg.draws.globe>Math.max(since,0);
    },{mode,since});
    assert.equal(await p.locator('#earth').count(),1,'single map host');
    assert.ok(await id('earth').isVisible());
    const counts=await p.evaluate(()=>[bg.draws.programs,bg.draws.textures]);
    assert.deepEqual(counts,flat?[0,0]:[1,3],'exactly one working renderer after restoration');
  };
  const checkVisible=async (node,where)=>{
    assert.equal(await text('nodeTitle'),node);
    assert.equal(await text('toPlace'),'约在'+where);
    assert.equal(await p.locator('.end-mark span').textContent(),where);
    assert.match(await id('route').getAttribute('d'),/^M.*L/);
  };
  const cycle=async()=>{
    const since=await frames();
    await windowState(true,false);await windowState(true,true);
    await windowState(false,false);await waitEarth(since);
  };

  try{
    await p.goto(url);await enterProfessional(p);await ready(true);await waitEarth();
    await click('options');
    assert.equal(await id('backgroundMemory').count(),1,'missing background memory preference');
    assert.ok(await id('backgroundMemory').isChecked());
    await id('backgroundMemory').uncheck();
    assert.deepEqual(await memoryPosts(),[message(true),message(false)]);
    assert.equal(await preference(),false);
    await p.reload();await enterProfessional(p);await ready(false);await waitEarth();
    await click('options');assert.ok(!await id('backgroundMemory').isChecked());await click('dismiss');
    const noRelease=await frames();
    await windowState(true,false);await windowState(true,true,false);
    assert.equal(await id('earth').getAttribute('data-ready'),mode,'opt-out preserves the renderer');
    await windowState(false,false);await waitEarth(noRelease);
    await click('options');await id('backgroundMemory').check();
    assert.deepEqual(await memoryPosts(),[message(false),message(true)]);
    assert.equal(await preference(),true);
    await click('settingsAlerts');await id('desktopNotify').check();
    await id('failThreshold').selectOption('2');await click('dismiss');
    await p.reload();await enterProfessional(p);await ready(true);await waitEarth();
    await checkVisible('美国 03','洛杉矶');
    console.log(mode,'Default, off, on, persisted state and ready order passed');

    await windowState(true,false);
    assert.equal(await id('earth').getAttribute('data-ready'),mode,'short hide preserves renderer');
    const before=await frames();
    await windowState(true,true);await windowState(true,true);
    await p.evaluate(()=>{
      bg.tick();bg.snapshot(1,[212,98]);
      bg.traffic(2*1048576,524288);bg.probe('Down');
      bg.tick();bg.traffic(4*1048576,1048576);bg.probe('Down');
      bg.tick();bg.traffic(6*1048576,1572864);bg.probe('Up');
      // Late samples and native-state replay must not inflate historical totals.
      bg.probe('Down',false,bg.epoch-1);
      bg.probe('Up',true);
      bg.emit({type:'exit',generation:bg.epoch-1,result:{Valid:true,Country:'US',City:'Los Angeles',Lat:34,Lon:-118}});
    });
    assert.deepEqual(await alertKinds(),['offline','recovered'],'background alerts');
    const totals=await history(p);
    assert.deepEqual(totals.traffic,{down:8388608,up:2097152,ms:2000},'trapezoidal traffic in background');
    assert.equal(totals.probes.samples,3);assert.equal(totals.probes.ok,1);assert.equal(totals.outages.count,1);
    assert.ok(totals.switches.some(e=>e.reason==='外部切换'&&e.name.includes('日本 02')));
    assert.equal(await frames(),before,'no hidden WebGL rendering');
    await windowState(false,false);await waitEarth(before);
    await checkVisible('日本 02','东京');
    assert.equal(await text('delay'),'98');assert.equal(await text('checkSuccess'),'33');
    assert.equal(await text('down'),'6.00');assert.equal(await text('up'),'1.50');
    assert.equal(await text('downUnit'),'MB/s');assert.equal(await text('upUnit'),'MB/s');
    assert.ok(await id('emptyChart').isHidden());
    assert.ok(await id('chart').evaluate(c=>c.width>100&&c.height>20),'traffic canvas rebuilt');
    await shot('resumed');
    assert.deepEqual((await history(p)).probes,totals.probes);
    assert.deepEqual((await history(p)).traffic,totals.traffic);
    console.log(mode,'Hidden route tracking, traffic, probes, offline/recovery alerts and restored rates passed');

    await click('openCompare');await id('profileDialog').waitFor({state:'visible'});
    const left=await value('profileA'),right=await value('profileB');
    assert.match(left,/日本 02/);assert.match(right,/美国 03/);
    const sampleCount=async selector=>parseInt(await p.locator(selector+' .cp-big b').textContent(),10);
    const a=await sampleCount('.cp-a'),b=await sampleCount('.cp-b');
    assert.ok(a>0&&b>0);
    await windowState(true,false);await windowState(true,true);
    await p.evaluate(()=>{
      bg.tick(4000);bg.snapshot(1,[231,119]);
      bg.tick(4000);bg.snapshot(1,[284,121]);
    });
    await windowState(false,false);
    await id('profileDialog').waitFor({state:'visible'});
    await p.waitForFunction(n=>parseInt(document.querySelector('.cp-a .cp-big b').textContent,10)===n,a+2);
    assert.equal(await value('profileA'),left);assert.equal(await value('profileB'),right);
    assert.equal(await sampleCount('.cp-b'),b+2);
    assert.match(await text('profileReadA'),/121 ms/);assert.match(await text('profileReadB'),/284 ms/);
    assert.ok(await id('profileChart').evaluate(c=>c.width>100&&c.height>30));
    await shot('comparison');await retiredEarth();
    await click('closeProfile');await waitEarth();
    await checkVisible('日本 02','东京');

    await click('pickOrigin');
    await id('city').fill('36.09191,120.32814');await id('city').press('Enter');
    await id('pointName').fill('离线起点草稿');await id('pointName').blur();
    const draft=()=>Promise.all(['lat','lon','pointName'].map(value));
    const expected=['36.09191','120.32814','离线起点草稿'];
    assert.deepEqual(await draft(),expected);
    const editorBefore=await frames();
    await windowState(true,false);await windowState(true,true);
    await p.evaluate(()=>{bg.tick(4000);bg.snapshot(0,[206,96])});
    await windowState(false,false);await waitEarth(editorBefore);
    assert.ok(await id('mapEditor').isVisible());assert.deepEqual(await draft(),expected);
    assert.equal(await text('destName'),'洛杉矶');assert.match(await text('destNode'),/美国 03/);
    assert.equal(await p.evaluate(()=>localStorage.getItem('orbit.origin.v1')),null);
    await shot('draft');
    await click('pointUndo');assert.notDeepEqual(await draft(),expected);
    await click('pointRedo');assert.deepEqual(await draft(),expected);
    await click('cancelMap');await waitEarth();
    assert.equal(await text('fromPlace'),'上海 · 示例');
    assert.equal(await p.evaluate(()=>localStorage.getItem('orbit.origin.v1')),null);
    console.log(mode,'Open comparison received two samples; draft, undo/redo and exit update survived');

    await click('analyticsNav');await id('analyticsPage').waitFor({state:'visible'});
    await windowState(true,false);await windowState(true,true);await windowState(false,false);
    assert.ok(await id('analyticsPage').isVisible());
    await retiredEarth();await click('overview');await enterProfessional(p);await waitEarth();
    await windowState(false,false,false,true);await id('mini').waitFor({state:'visible'});
    await windowState(true,false,false,true);await windowState(true,true,true,true);
    await p.evaluate(()=>{bg.tick();bg.snapshot(1,[214,95]);bg.traffic(3*1048576,1048576)});
    await windowState(false,false,false,true);
    assert.equal(await text('miniNode'),'日本 02');assert.equal(await text('miniTo'),'约在东京');
    assert.equal(await p.locator('#miniDown strong').textContent(),'3.00');
    assert.ok(await p.locator('#mini canvas').evaluateAll(cs=>cs.length===2&&cs.every(c=>c.width>10&&c.height>2)));
    await retiredEarth();await windowState(false,false);await waitEarth();
    await checkVisible('日本 02','东京');
    await p.evaluate(()=>{bg.tick();bg.snapshot(0,[205,99])});
    await checkVisible('美国 03','洛杉矶');
    console.log(mode,'Analysis and mini view resumed with the map still released');

    if(!flat){
      // Stall one image decode after the first GPU upload and invalidate the
      // incomplete renderer. A late decode must not poison its successor.
      await windowState(true,true);
      await p.evaluate(()=>{
        const proto=HTMLImageElement.prototype,decode=proto.decode;
        proto.decode=async function(...args){
          const waiting=this.src.endsWith('/earth/day.jpg');
          await decode.apply(this,args);
          if(!waiting)return;
          proto.decode=decode;
          await new Promise(resolve=>{bg.releaseDecode=resolve});
        };
      });
      const initial=await frames();
      await windowState(false,false);
      await p.waitForFunction(()=>typeof bg.releaseDecode==='function');
      assert.deepEqual(await p.evaluate(()=>[bg.draws.programs,bg.draws.textures]),[1,1]);
      await windowState(true,true);
      await windowState(false,false);await waitEarth(initial);
      await p.evaluate(()=>bg.releaseDecode());
      await waitEarth(initial);await checkVisible('美国 03','洛杉矶');
      console.log(mode,'In-flight decode interrupted and resumed without stale renderer');
    }

    await cycle();await cycle();
    const rapid=await frames();
    await p.evaluate(()=>{
      for(let k=0;k<4;k++){
        bg.state(true,false);bg.state(true,true);bg.state(false,false);
      }
    });
    await waitEarth(rapid);await checkVisible('美国 03','洛杉矶');
    await shot('repeated');
    assert.deepEqual(await memoryPosts(),[message(true)]);
    assert.deepEqual(await alertKinds(),['offline','recovered']);
    const queue=await p.evaluate(()=>bg.sent);
    assert.deepEqual(queue.filter(m=>['service','measure','select','failover'].includes(m.type)),[]);
    for(const privateLabel of expected)assert.ok(!JSON.stringify(queue).includes(privateLabel),'draft stayed local');
    assert.equal((await history(p)).probes.samples,3);
    console.log(mode,'Repeated hide/show, fast return and no side effects passed');
  }catch(error){
    await shot('failure').catch(()=>{});
    console.error('Failure state',await p.evaluate(()=>({classes:document.getElementById('shell')?.className,
      earth:document.getElementById('earth')?.dataset.ready,frames:window.bg?.draws,actions:window.bg?.sent})).catch(()=>null));
    throw error;
  }finally{await context.close()}
}

(async()=>{
  const browser=await chromium.launch({headless:true,
    executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',
    args:['--disable-background-networking','--disable-component-update','--no-proxy-server','--host-resolver-rules=MAP * ~NOTFOUND']});
  try{
    await run(browser,1272,836,'globe');
    await run(browser,922,662,'flat');
    assert.deepEqual(errors,[]);assert.deepEqual(unexpected,[]);
    console.log('Background QA passed with no external requests');
  }finally{if(errors.length||unexpected.length)console.error({errors,unexpected});await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
