'use strict';
// Run the local synthetic bridge. Measurements are per-page JS backing
// storage, not browser RSS. Do not force GC on engines with buffer transfer.
const {launch,open,click,assert,fs,path}=require('./prism-host.cjs');
const {gunzipSync}=require('node:zlib');
const {createHash}=require('node:crypto');
const dir=path.resolve(__dirname,'../build/qa52-memory');
// Reference digests cover every original coastline and city light sample
// after the exact red-channel and brightness conversions from 5.1.
function verifyTextures(){
 const web=process.env.ORBIT_WEB||path.resolve(__dirname,'../web');
 const js=fs.readFileSync(path.join(web,'prism-globe.js'),'utf8');
 for(const [name,w,h,tile,expected] of [
  ['LAND',4096,2048,16,'946fe2f08d63bde11b5e79678731b6d668531697fd1ae0f11a9d13cef859d93b'],
  ['NIGHT',3600,1800,8,'a387242cf10d3acb801cab16bc21d2ba0ca1f8924e26835a999cb6eed745aab8']
 ]){
  const text=js.split("const "+name+"='")[1]?.split("'")[0];
  assert.ok(text,name+' embedded');
  const bytes=gunzipSync(Buffer.from(text,'base64'),{maxOutputLength:2*1024*1024});
  const start=2*w*h/(tile*tile),row=Buffer.alloc(w),digest=createHash('sha256');
  for(let y=0;y<h;y++){
   for(let x=0;x<w;x+=tile){
    const page=bytes.readUInt16LE(2*(Math.floor(y/tile)*w+x)/tile);
    if(page<256)row.fill(page,x,x+tile);
    else{
     const offset=start+((page-256)*tile+y%tile)*tile;
     assert.ok(offset+tile<=bytes.length,'Mixed tile in range');
     bytes.copy(row,x,offset,offset+tile);
    }
   }
   digest.update(row);
  }
  assert.equal(digest.digest('hex'),expected,name+' exact source texels');
  console.log('PASS '+name+' '+w*h+' texels, '+bytes.length+' packed bytes');
 }
}
const canvas='.pm-orb canvas[tabindex]';
const mib=1024*1024;
const ready=p=>p.waitForFunction(()=>document.querySelector('.pm-world').dataset.ready==='1'&&
  document.querySelector('.pm-orb canvas[tabindex]').width>=648);
const state=(p,fields)=>p.evaluate(async fields=>{
  qa.send({type:'windowState',hidden:false,compact:false,lowMemory:false,...fields});
  await Promise.resolve();
  const c=document.querySelector('.pm-orb canvas[tabindex]');
  return [c.width,c.height];
},fields);
async function pixels(p){
  return p.locator(canvas).evaluate(async c=>{
    const data=c.getContext('2d').getImageData(0,0,c.width,c.height).data;
    const digest=await crypto.subtle.digest('SHA-256',data);
    data.buffer.transfer?.(0);
    return Array.from(new Uint8Array(digest),v=>v.toString(16).padStart(2,'0')).join('');
  });
}
async function restored(p,expected,from){
  await ready(p);
  // Check the finished frame after theme or window changes settle.
  for(let n=0;n<20;n++){
    if(await pixels(p)===expected)return;
    await p.waitForTimeout(125);
  }
  assert.fail('Globe pixels changed after '+from);
}
async function globe(browser,dark){
  const p=await open(browser,{write:true,freeze:true,dark,count:101,timeout:8500});
  try{
    const cdp=await p.context().newCDPSession(p);
    const transfer=await p.evaluate(()=>typeof ArrayBuffer.prototype.transfer==='function');
    async function storage(){
      if(!transfer)await cdp.send('HeapProfiler.collectGarbage');
      return (await cdp.send('Runtime.getHeapUsage')).backingStorageSize;
    }
    await ready(p);
    await p.waitForTimeout(300);
    const active=await storage();
    await p.waitForTimeout(1800);
    const idle=await storage();
    // Final-paint scratch storage is released synchronously. A full-size
    // secondary rendering surface must not persist for a later timer.
    assert.ok(active-idle<3*mib,'Full-size scratch buffers left behind after paint');
    await pixels(p); // Prime the canvas readback path before comparing pixels.
    const expected=await pixels(p);
    await click(p,'quick');await p.waitForTimeout(6400);
    assert.equal(await pixels(p),expected,'A long-lived translucent panel must keep the globe visible');
    const panel=await storage();
    const budget=(dark?6:4.5)*mib;
    assert.ok(Math.max(active,idle)-panel<budget,'Globe exceeded its active tile and gesture budget');
    assert.ok(idle-panel>1*mib,'A paused panel only needs its final pixels');
    await p.keyboard.press('Escape');await restored(p,expected,'palette');
    await click(p,'quick');
    assert.deepEqual(await state(p,{hidden:true}),[1,1],'Tray release must precede WebView suspension');
    const tray=await storage();
    assert.ok(idle-tray>1*mib&&Math.abs(tray-panel)<1.5*mib,'Tray should release map textures');
    await state(p,{});await restored(p,expected,'tray');
    assert.deepEqual(await state(p,{hidden:true,lowMemory:true}),[1,1],'Low-memory mode should not keep the globe');
    const lowMemory=await storage();
    assert.ok(idle-lowMemory>1*mib&&Math.abs(lowMemory-panel)<1.5*mib,'Low-memory mode should release map textures');
    await state(p,{});await restored(p,expected,'lowMemory');
    // Re-hide while texture promises from the previous restore are pending.
    await state(p,{hidden:true});await state(p,{});await state(p,{hidden:true});
    await p.waitForTimeout(450);
    assert.equal(await p.locator(canvas).evaluate(c=>c.width),1);
    await state(p,{});await restored(p,expected,'rapid re-hide');
    const stable=await storage();
    await p.evaluate(async()=>{
      const send=hidden=>qa.send({type:'windowState',hidden,compact:false,lowMemory:false});
      for(let i=0;i<8;i++){
        send(true);send(false);
        // Interrupt the pending stream after the first decode microtask.
        await Promise.resolve();
      }
    });
    await restored(p,expected,'repeated interrupted texture reads');
    const resumed=await storage();
    assert.ok(resumed-stable<1.5*mib,'Interrupted reads retained compressed input or queued tiles');
    await click(p,'routes');
    await p.waitForFunction(()=>document.querySelector('.pm-orb canvas[tabindex]').width===1,null,{timeout:4500});
    const routes=await storage();
    await click(p,'home');await restored(p,expected,'routes');
    await click(p,'extras');await p.locator('.pm-menu [data-act=advanced]').click();
    await p.locator('#overviewBody').waitFor();
    assert.equal(await p.locator(canvas).evaluate(c=>c.width),1,'Expert view should release the globe');
    await p.click('#profilesNav');await p.click('#overview');await restored(p,expected,'expert view');
    await p.waitForTimeout(1700);
    await p.locator(canvas).press('ArrowRight');await p.waitForTimeout(400);await ready(p);
    assert.notEqual(await pixels(p),expected,'Rotation must work after idle release');
    await p.locator(canvas).press('Home');await restored(p,expected,'camera reset');
    assert.deepEqual(p.errors,[]);
    return {dark,transfer,active,idle,panel,tray,lowMemory,stable,resumed,routes,pixelSHA256:expected};
  }finally{await p.close()}
}
async function graph(browser){
  const p=await open(browser,{write:true,freeze:true,count:5000,timeout:8500});
  try{
    await click(p,'activity');
    await p.evaluate(()=>{for(let i=0;i<6;i++)qa.feed()});
    await p.click('.pm-duration [data-sec="300"]');
    const perf=await p.locator('.pm-graph').evaluate(g=>{
      const r=g.getBoundingClientRect(),base=g.querySelector('path'),start=performance.now();
      let dot;
      for(let i=0;i<120;i++){
        g.dispatchEvent(new PointerEvent('pointermove',{clientX:r.left+r.width*.85*i/119,clientY:r.top+5}));
        if(!i)dot=g.querySelector('[data-marker] circle');
      }
      return {elapsedMs:performance.now()-start,stablePaths:g.querySelector('path')===base,
        stableDot:!!dot&&dot===g.querySelector('[data-marker] circle'),time:g.querySelector('[data-marker]').dataset.marker};
    });
    assert.ok(perf.stablePaths&&perf.stableDot&&perf.time,'Scrubbing should reuse the graph and marker');
    await p.locator('.pm-graph').press('ArrowLeft');
    assert.notEqual(await p.locator('.pm-graph [data-marker]').getAttribute('data-marker'),perf.time);
    await p.keyboard.press('Escape');
    assert.equal(await p.locator('.pm-at').textContent(),'当前速率');
    await p.evaluate(()=>{qa.tick(1000);qa.traffic(0,0);qa.update()});
    await p.waitForFunction(()=>document.querySelector('.pm-graph-legend .pm-dl b').textContent==='0');
    await click(p,'quick');await p.fill('.pm-command','us');await p.keyboard.press('Escape');
    const filter=p.getByRole('searchbox',{name:'筛选线路'});
    await click(p,'routes');await filter.fill('jp');
    assert.ok(await p.locator('.pm-lineitem').count()>0);
    await click(p,'activity');await click(p,'routes');
    assert.equal(await filter.inputValue(),'');
    assert.deepEqual(p.errors,[]);
    return perf;
  }finally{await p.close()}
}
(async()=>{
  verifyTextures();
  const browser=await launch();
  try{
    const results={};
    for(const dark of [false,true]){
      const key=dark?'dark':'light';
      results[key]=await globe(browser,dark);
      console.log('PASS globe '+key,JSON.stringify(results[key]));
    }
    results.graph=await graph(browser);
    console.log('PASS graph and search',JSON.stringify(results.graph));
    fs.mkdirSync(dir,{recursive:true});
    fs.writeFileSync(path.join(dir,'memory.json'),JSON.stringify(results,null,2));
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
