'use strict';
// Isolated UI exercise. All observations come from in-process fixtures.
const assert=require('node:assert/strict'),path=require('node:path'),fs=require('node:fs');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'),out=path.join(root,'build','chronicle340');
const web=name=>path.join(root,'web',name);
fs.mkdirSync(out,{recursive:true});

async function make(browser,touch=false){
  const page=await browser.newPage({viewport:{width:1220,height:270},locale:'zh-CN',hasTouch:touch,
    reducedMotion:touch?'reduce':'no-preference',serviceWorkers:'block'});
  const errors=[];
  page.setDefaultTimeout(4000);
  page.on('pageerror',err=>errors.push(String(err)));
  page.on('console',msg=>{if(msg.type()==='error')errors.push(msg.text())});
  await page.route('**/*',r=>{errors.push('Unexpected request');return r.abort()});
  await page.setContent('<!doctype html><meta charset="utf-8"><main id="shell"><div id="fixture"></div></main>');
  for(const file of ['style','deep','motion','observer','watchmap','chronicle'])await page.addStyleTag({path:web(file+'.css')});
  await page.addStyleTag({content:'#shell{display:block;position:static;width:100%;height:100%;padding:120px 10px 0} #fixture{width:100%;margin:auto}'});
  await page.addScriptTag({path:web('traffic.js')});
  await page.addScriptTag({path:web('chronicle.js')});
  await page.evaluate(()=>{
    const model=(name='美国 03',mode='global',ms=116)=>({
      mode,label:name,active:name,by:new Map([[name,{ms,time:'15:20:41'}]]),
      destination:{name:'美国',code:'US',lat:38,lon:-96,estimated:true,secret:'not-for-display'},
      groups:[{code:'US',total:80}],spare:{secret:'not-for-display'}
    });
    const init=()=>{
      window.rail?.destroy();window.seeks=[];
      window.rail=new OrbitChronicle({onSeek:frame=>seeks.push(frame)});
      document.getElementById('fixture').append(rail.root);
    };
    const populate=()=>{
      init();
      const series=Array.from({length:38},(_,i)=>({
        model:i<6?model():i<13?model('日本 02','global',61):i<23?model('test','rule'):
          i<34?model('test','direct'):model('美国 02','global',88),
        ago:(37-i)*1000,down:Math.floor(1024*(801+270*Math.sin(i)+190*Math.sin(9*i))),up:4096*(i%61)
      })).filter(r=>r.ago<8000||r.ago>13000);
      rail.seed(series.reverse());
    };
    Object.assign(window,{init,model,populate});init();
  });
  return {p:page,check:async()=>{await page.close();assert.deepEqual(errors,[])}};
}

async function data(browser){
  const {p,check}=await make(browser);
  const counts=await p.evaluate(()=>{
    const sizes=[];
    rail.sample(4,5);rail.status({mode:'wrong'});sizes.push(rail.frames.length);
    rail.status(model());rail.status(model());rail.sample(-1,2);rail.sample(2,4.5);
    rail.sample(2**53,0);rail.sample(0,NaN);sizes.push(rail.frames.length);
    rail.sample(0,0);rail.status(model('日本 03'));rail.status(model('test','rule'));
    rail.status(model('test','direct'));rail.status({...model(''),label:'直接连接'});
    rail.status({...model(''),label:'继续匹配规则'});rail.flush();
    return {sizes,switches:rail.events.length,frames:rail.frames,leaks:JSON.stringify(rail.frames).includes('not-for-display')};
  });
  assert.deepEqual(counts.sizes,[0,1]);assert.equal(counts.leaks,false);
  assert.equal(counts.switches,5);assert.equal(counts.frames.length,7);
  assert.equal(counts.frames[0].down,null);assert.equal(counts.frames[0].ms,116);
  assert.equal(counts.frames[1].down,0);assert.equal(counts.frames[1].up,0);
  assert.equal(counts.frames[2].label,'日本 03');
  for(const f of counts.frames.slice(3)){
    assert.equal(f.active,'');assert.equal(f.destination,null);assert.equal(f.ms,-1);
  }
  assert.equal(counts.frames[3].label,'按目标分流');assert.equal(counts.frames[4].label,'直接连接');
  const bounds=await p.evaluate(()=>{
    init();
    const m=model();
    rail.seed([{ago:900001,model:m},{ago:-1,model:m},{ago:2,model:m,down:-1,up:0},{ago:0,model:m,down:0}]);
    const zero=rail.frames.length;
    rail.seed(Array.from({length:1200},(_,i)=>({model:m,ago:i*650,down:i,up:i+1})));
    rail.seed([{model:m,ago:2000}]);
    const before=[rail.frames.length,rail.frames[0].down,rail.frames.at(-1).up,seeks.length];
    rail.select(200);const chosen=rail.current;
    rail.sample(80,44);rail.flush();
    const retained=chosen===rail.current&&seeks.length===1;
    for(let i=0;i<906;i++)rail.sample(0,0);
    rail.flush();
    const after=[rail.frames.length,rail.current,seeks.length,seeks.at(-1)];
    init();const missing={...m,destination:{lat:-91,lon:120}};
    rail.status(missing);rail.flush();
    const invalid=rail.frames[0].destination;
    init();
    rail.seed([{model:m,ago:1800,down:510,up:234}]);m.destination.lat=55;
    return {zero,before,retained,after,invalid,lat:rail.frames[0].destination.lat,
      single:rail.play.disabled&&rail.prev.disabled&&rail.next.disabled};
  });
  assert.deepEqual(bounds,{zero:0,before:[900,899,1,0],retained:true,after:[900,null,2,null],invalid:null,lat:38,single:true});
  await check();
}

async function interaction(browser,touch){
  const {p,check}=await make(browser,touch);
  await p.evaluate(()=>populate());
  const field=p.locator('.oc-field'),info=()=>p.evaluate(()=>[rail.current?.label??null,seeks.length]);
  assert.deepEqual(await info(),[null,0]);
  assert.equal(await p.locator('.oc-now svg').isVisible(),false);
  assert.equal(await p.locator('.oc-switches').textContent(),'4 次切换');
  assert.equal(await p.locator('.oc-gaps').textContent(),'1 处采样间断');
  const pathCount=await p.locator('.oc-path-down').getAttribute('d');
  assert.equal(pathCount.match(/M/g).length,2);
  assert.equal(await p.locator('.oc-rail').evaluate(el=>el.offsetHeight),38);
  await p.locator('.oc-fold').click();
  assert.equal(await p.locator('.oc-rail').evaluate(el=>el.offsetHeight),74);
  await field.focus();
  await p.keyboard.press('Home');assert.deepEqual(await info(),['美国 03',1]);
  assert.equal(await p.locator('.oc-now svg').isVisible(),true);
  await p.keyboard.press('PageDown');assert.deepEqual(await info(),['日本 02',2]);
  await p.keyboard.press('ArrowRight');assert.deepEqual(await info(),['日本 02',3]);
  await p.keyboard.press('ArrowLeft');assert.deepEqual(await info(),['日本 02',4]);
  await p.keyboard.press('PageDown');assert.deepEqual(await info(),['按目标分流',5]);
  await p.keyboard.press('PageDown');assert.deepEqual(await info(),['直接连接',6]);
  await p.keyboard.press('PageUp');assert.deepEqual(await info(),['按目标分流',7]);
  await p.keyboard.press('Escape');assert.deepEqual(await info(),[null,8]);
  await p.locator('.oc-prev').click();assert.deepEqual(await info(),['直接连接',9]);
  await p.locator('.oc-next').click();assert.deepEqual(await info(),['美国 02',10]);
  await p.locator('.oc-now').click();assert.deepEqual(await info(),[null,11]);
  const {x,y,width,height}=await field.boundingBox();
  if(touch){
    await p.touchscreen.tap(x+width*.49,y+12);assert.deepEqual(await info(),['按目标分流',12]);
    await p.touchscreen.tap(x+width*.05,y+12);assert.deepEqual(await info(),['美国 03',13]);
    await p.locator('.oc-now').tap();assert.deepEqual(await info(),[null,14]);
  }else{
    await p.mouse.move(x+width*.15,y+height/2);
    assert.equal(await p.locator('.oc-tip').isVisible(),true);assert.deepEqual(await info(),[null,11]);
    await p.mouse.down();
    await p.mouse.move(x+width*.78,y+height/2,{steps:8});await p.mouse.up();
    assert.equal((await info())[0],'直接连接');
    await p.evaluate(()=>{rail.status(model('新加坡 01'));rail.sample(4819,41)});
    assert.equal((await info())[0],'直接连接');
    await p.keyboard.press('End');assert.equal((await info())[0],null);
    await p.locator('.oc-pace').click();assert.equal(await p.locator('.oc-pace').textContent(),'4×');
    await p.locator('.oc-play').click();assert.equal((await info())[0],'美国 03');
    await p.locator('.oc-play').click();assert.equal(await p.evaluate(()=>rail.playing),false);
  }
  await p.evaluate(()=>{init();rail.seed([100,50,0].map((ago,i)=>({ago,model:model('示例'+i),down:i,up:i})));rail.toggle();
    rail.status(model('回放之后'));rail.sample(1,2)});
  await p.waitForFunction(()=>!rail.playing&&rail.current?.label==='示例2');
  assert.equal((await info())[0],'示例2');
  const cleanup=await p.evaluate(()=>{
    populate();rail.toggle();rail.sample(1,1);rail.destroy();rail.destroy();
    rail.sample(1,1);rail.status(model());rail.live();rail.expand(true);
    return [rail.pending,rail.timer,rail.frames.length,rail.current,rail.route,rail.root.isConnected,rail.root.textContent,seeks.length];
  });
  assert.deepEqual(cleanup,[0,0,0,null,null,false,'',1]);
  await p.waitForTimeout(90);assert.equal((await info())[1],1);
  await check();
}

async function sizes(browser){
  const {p,check}=await make(browser);
  await p.evaluate(()=>{populate();rail.expand(true);rail.jump(-1)});
  for(const [theme,width] of [['midnight',1680],['glacier',1040],['space',740],['aurora',700],['tactical',655],['midnight',541],['midnight',390],['glacier',320]]){
    await p.setViewportSize({width:width+20,height:235});
    const overflow=await p.evaluate(theme=>{
      document.documentElement.dataset.theme=document.body.dataset.theme=theme;
      const box=rail.root.getBoundingClientRect(),errors=[];
      for(const el of rail.root.querySelectorAll('button,.oc-main,.oc-detail,.oc-field,.oc-state,.oc-now,.oc-current')){
        const r=el.getBoundingClientRect();
        if(!r.width||!r.height)continue;
        if(r.left<box.left||r.right>box.right+1||r.top<box.top||r.bottom>box.bottom+1||
          el.scrollWidth>el.clientWidth+1||el.scrollHeight>el.clientHeight+1)
          errors.push([el.className,r.x,r.width,el.scrollWidth,r.height,el.scrollHeight]);
      }
      return errors;
    },theme);
    assert.deepEqual(overflow,[],theme+' '+width+' '+JSON.stringify(overflow));
    const box=await p.locator('.oc-field').boundingBox();
    await p.mouse.move(box.x+2,box.y+8);
    const tip=await p.locator('.oc-tip').boundingBox();
    assert(tip&&tip.x>=0&&tip.x+tip.width<width+20);
    const graph=await p.locator('.oc-plot').boundingBox();
    assert.equal(graph.width,box.width);
    await p.screenshot({path:path.join(out,theme+'-'+width+'.png'),animations:'disabled'});
  }
  await check();
}

async function lifecycle(browser){
  const {p,check}=await make(browser);
  // Accelerated input, not a 24-hour wall-clock endurance claim. Exercise
  // trimming, the relative-time window and periodic redraw independently.
  const results=await p.evaluate(()=>{
    const start=Date.now()-86400000;
    const country=i=>'线路 '+(Math.floor(i/120)%8);
    for(let i=0;i<86400;i++){
      if(i%120===0)rail.route=rail.facts(model(country(i)));
      rail.append(i*1000,i*23,i*11,start+i*1000);
      if(i%900===899)rail.flush();
    }
    const count=rail.frames.length,first=rail.frames[0],last=rail.frames.at(-1);
    const nodes=rail.root.querySelectorAll('*').length;
    rail.select(128);
    rail.append(last.t+900001,0,0);rail.flush();
    const expired=rail.frames.length===1&&rail.current===null&&seeks.at(-1)===null;
    init();
    const item=model();
    window.modelRef=new WeakRef(item);
    window.entryRef=new WeakRef(item.by.values().next().value);
    rail.status(item);rail.sample(0,0);rail.flush();
    return {count,old:first.down,last:last.up,span:last.t-first.t,expired,nodes};
  });
  assert.equal(results.count,900);
  assert.equal(results.old,85500*23);assert.equal(results.last,86399*11);
  assert.equal(results.span,899000);assert(results.expired);assert(results.nodes<80);
  const client=await p.context().newCDPSession(p);
  const collect=async()=>{
    await client.send('HeapProfiler.collectGarbage');await p.waitForTimeout(70);
    await client.send('HeapProfiler.collectGarbage');
  };
  await collect();
  assert(await p.evaluate(()=>!modelRef.deref()&&!entryRef.deref()));
  const rolling=await p.evaluate(()=>{
    init();const m=model();
    rail.seed(Array.from({length:900},(_,i)=>({model:m,ago:i*1000,down:i,up:0})));
    rail.toggle();rail.sample(400,200);rail.flush();
    const current=[rail.playing,rail.current?.down,rail.frames.length,seeks.some(v=>v===null)];
    init();
    return current;
  });
  assert.deepEqual(rolling,[true,898,900,false]);
  await p.evaluate(()=>{
    window.retired=[];
    for(let i=0;i<100;i++){
      populate();rail.toggle();rail.sample(3,14);
      retired.push(...[rail,rail.root,rail.field,rail.route,rail.current].map(value=>new WeakRef(value)));
      rail.destroy();
    }
    window.seeks=[];window.rail=null;
  });
  await collect();
  const retained=await p.evaluate(()=>retired.filter(r=>r.deref()).length);
  assert.equal(retained,0);
  await client.detach();await check();
  console.log('PASS 86,400 accelerated samples, 900 stored, 100 teardown cycles, 0 of 500 tracked objects retained after GC');
}

(async()=>{
  const browser=await chromium.launch({executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',headless:true});
  try{
    await data(browser);await interaction(browser,false);await interaction(browser,true);await sizes(browser);await lifecycle(browser);
    console.log('PASS chronicle • bounded telemetry, route changes, sample gaps, scrub, keyboard, touch, playback, cleanup, 8 sizes and 5 themes');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
