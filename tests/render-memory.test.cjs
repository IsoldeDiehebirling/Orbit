'use strict';
// Isolated component test. No shell bridge, proxy controller or external requests.
const path=require('node:path');
const assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'), origin='https://orbit-render.invalid';
const html=`<!doctype html><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'self'; connect-src 'none'; style-src 'unsafe-inline'">
<label><input id="grid"></label><label><input id="clouds"></label>
<div id="earth" tabindex="0" style="width:800px;height:480px;position:relative;overflow:hidden">
<canvas class="earth-render"></canvas><img class="earth-fallback" src="earth/night.jpg" hidden>
<canvas class="earth-places" hidden></canvas><svg><path class="earth-line"/></svg>
<div class="start-mark"><span></span></div><div class="end-mark"><span></span></div></div>
<script src="geo.js"></script><script src="cities.js"></script>
<script src="render.js"></script><script src="earth.js"></script>`;

async function exercise(mode){
  const check=(value,message)=>{if(!value)throw new Error(mode+': '+message)};
  const frame=()=>new Promise(resolve=>requestAnimationFrame(resolve));
  async function wait(test,label){
    const until=performance.now()+12000;
    while(!test()){
      check(performance.now()<until,'timeout waiting for '+label);
      await frame();
    }
  }
  const stats={mode,contexts:0,uploads:0,deleted:0,programs:0,disposed:0,draws:0,fallbacks:0,restores:[]};
  const images=[],scratch=[],host=document.getElementById('earth');
  const ctx=HTMLCanvasElement.prototype.getContext;
  HTMLCanvasElement.prototype.getContext=function(name,...args){
    if(name==='webgl2'){
      stats.contexts++;
      if(mode==='unavailable')return null;
    }
    if(name==='2d'&&!this.isConnected)scratch.push(this);
    return ctx.call(this,name,...args);
  };
  const proto=WebGL2RenderingContext.prototype;
  for(const [method,key] of Object.entries({texImage2D:'uploads',deleteTexture:'deleted',
    createProgram:'programs',deleteProgram:'disposed',drawArrays:'draws'})){
    const original=proto[method];
    proto[method]=function(...args){stats[key]++;return original.apply(this,args)};
  }
  if(mode==='limited'){
    const query=proto.getParameter,extension=proto.getExtension;
    proto.getParameter=function(p){return p===this.MAX_TEXTURE_SIZE?2048:query.call(this,p)};
    proto.getExtension=function(n){return n==='WEBGL_lose_context'?null:extension.call(this,n)};
  }
  // Delay an already decoded bitmap to force late success and late rejection.
  let hold=false,gate;
  const decode=HTMLImageElement.prototype.decode;
  HTMLImageElement.prototype.decode=async function(){
    images.push(this);
    await decode.call(this);
    if(this.src.endsWith('/day.jpg')){
      if(mode==='decode-error')throw new Error('Simulated bad bitmap');
      if(hold){hold=false;await new Promise((resolve,reject)=>{gate={resolve,reject}})}
    }
  };
  Date.now=()=>Date.UTC(2026,2,20,6);
  const earth=new OrbitEarth(host,{onFallback(){stats.fallbacks++},onHover(){},onPick(){}});
  // Decoders are detached. An empty src releases the selected texture and
  // avoids the orphaned image fallback trees caused by removing the attribute.
  const cleared=i=>i.getAttribute('src')===''&&!i.currentSrc&&i.naturalWidth===0;
  const idle=()=>earth.gpu===null&&earth.loading===null&&!earth.queued&&!earth.textureTimer;
  const released=()=>{
    check(idle()&&!host.dataset.ready,'renderer or scheduled frame survived');
    check([earth.canvas,earth.places].every(c=>c.width===1&&c.height===1),'large canvas survived');
    check(!earth.fallback.hasAttribute('src')&&images.every(cleared),'source image retained');
    check(scratch.every(c=>c.width===1&&c.height===1),'resampling surface retained');
    images.length=0;scratch.length=0;
  };
  const ready=()=>wait(()=>host.dataset.ready==='globe'&&earth.gpu&&!earth.canvas.hidden,'first globe frame');
  const flat=()=>wait(()=>host.dataset.ready==='flat'&&!earth.fallback.hidden&&earth.fallback.naturalWidth>0,'fallback image');
  const state=()=>JSON.stringify([earth.view,earth.start,earth.end,earth.aimPoint(),earth.editor,earth.flat,earth.aim,
    earth.manual,earth.atlas,earth.showPlaces,earth.grid,earth.clouds,earth.cloudOffset,earth.terrain,
    earth.surface,earth.theme,earth.quality,earth.track.getAttribute('d')]);
  function sample(){
    const gl=earth.gpu.gl,bytes=new Uint8Array(16*16*4);
    gl.readPixels(gl.drawingBufferWidth/2,gl.drawingBufferHeight/2,16,16,gl.RGBA,gl.UNSIGNED_BYTE,bytes);
    check(gl.getError()===gl.NO_ERROR&&bytes[3]===255&&bytes[2]>5,'missing WebGL image');
    return bytes.join(',');
  }
  if(mode==='unavailable'||mode==='decode-error'){
    await flat();
    check(stats.fallbacks===1&&earth.failed&&earth.flat,'expected working fallback');
    check(stats.uploads===stats.deleted&&stats.programs===stats.disposed,'partial load was not freed');
    earth.setLowMemory(true);released();earth.setLowMemory(false);await flat();
    check(stats.fallbacks===1&&stats.contexts===1,'retried a failed GPU');
    return stats;
  }
  earth.setLowMemory(true);released();
  earth.setLowMemory(false);await ready();
  check(stats.draws>0&&stats.uploads===3&&stats.contexts===1,'initial load race');
  const driver=earth.gpu.gl.getExtension('WEBGL_debug_renderer_info');
  if(driver)stats.driver=earth.gpu.gl.getParameter(driver.UNMASKED_RENDERER_WEBGL);
  check(images.every(cleared)&&!earth.fallback.hasAttribute('src'),'decoded image still referenced');
  check(earth.textureTimer>0,'animation not scheduled');
  earth.animate=false;earth.cloudOffset=17.5;earth.aim=true;earth.grid=true;
  earth.theme='aurora';earth.surface='solar';earth.quality='high';earth.clouds=.44;
  earth.setRoute({lat:31.23,lon:121.47,name:'上海'},{lat:34.05,lon:-118.24,name:'洛杉矶'});
  for(const projection of [false,true]){
    earth.mode(true,projection);earth.framePoint(earth.start,false);
    host.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowRight',shiftKey:true}));
    check(Math.abs(earth.project(earth.start).x-earth.w/2+1)<.01,'Shift+Right did not move one pixel');
    await frame();
    const before=state(),pixels=sample(),draws=stats.draws,uploads=stats.uploads;
    const old=earth.canvas,gl=earth.gpu.gl,program=earth.gpu.program,textures=[...earth.gpu.textures];
    check(textures.length===3&&textures.every(t=>gl.isTexture(t)),'missing textures');
    check(earth.places.width===earth.canvas.width&&earth.places.width>1,'no labels buffer');
    earth.setPaused(true);earth.setLowMemory(true);earth.setLowMemory(true);
    earth.resize();earth.overlay();earth.invalidate();await frame();released();
    check(old.width===1&&old.height===1&&!old.isConnected,'old canvas retained');
    check(!gl.isProgram(program)&&textures.every(t=>!gl.isTexture(t)),'GPU objects retained');
    check(stats.deleted===uploads&&stats.disposed===stats.programs,'resources not deleted explicitly');
    if(mode==='limited')check(!gl.isContextLost(),'unexpected loss without extension');
    else check(gl.isContextLost(),'context not retired');
    earth.setLowMemory(false);earth.setLowMemory(false);await frame();
    check(idle()&&stats.uploads===uploads&&stats.draws===draws,'resumed on a paused page');
    const start=performance.now();
    earth.setPaused(false);earth.setPaused(false);
    old.dispatchEvent(new Event('webglcontextlost',{cancelable:true}));
    await ready();stats.restores.push(Math.round(performance.now()-start));
    check(stats.uploads===uploads+3&&stats.draws>draws,'duplicate or missing reload');
    check(state()===before&&sample()===pixels,'camera, route or texture changed');
    check(!earth.failed&&!stats.fallbacks&&earth.townRects.length>0,'incorrect fallback or missing labels');
  }
  if(mode==='limited'){
    earth.setLowMemory(true);released();
    check(stats.deleted===stats.uploads&&stats.disposed===stats.programs,'resource leak without extension');
    return stats;
  }
  // A native window can reappear before its content has a nonzero client rect.
  earth.setLowMemory(true);host.style.display='none';earth.setLowMemory(false);
  await wait(()=>earth.gpu,'textures while hidden');await frame();
  check(!host.dataset.ready&&earth.canvas.width===1,'announced a placeholder frame');
  host.style.display='block';await ready();sample();
  for(const outcome of ['resolve','reject']){
    earth.setLowMemory(true);hold=true;gate=null;earth.setLowMemory(false);
    await wait(()=>gate,'delayed image');
    check(earth.loading.renderer.textures.length===1,'expected a partial upload');
    earth.setLowMemory(true);released();
    check(stats.uploads===stats.deleted&&stats.programs===stats.disposed,'partial upload leak');
    earth.setLowMemory(false);await ready();
    const current=earth.gpu;
    gate[outcome]();await frame();
    check(earth.gpu===current&&!earth.failed&&!stats.fallbacks,'stale load affected new frame');
  }
  earth.setLowMemory(true);host.style.width='720px';earth.resize();released();
  for(let i=0;i<20;i++){earth.setLowMemory(false);earth.setLowMemory(true)}
  await frame();released();earth.setLowMemory(false);await ready();
  check(earth.canvas.width===Math.round(720*earth.scale)&&earth.places.width===earth.canvas.width,'resize lost');
  earth.mode(true,false);earth.terrain=true;
  const lost=earth.gpu.gl,existing=[...earth.gpu.textures],program=earth.gpu.program;
  lost.getExtension('WEBGL_lose_context').loseContext();
  await flat();check(earth.failed&&earth.flat&&stats.fallbacks===1,'real context loss was ignored');
  check(lost.isContextLost()&&!lost.isProgram(program)&&existing.every(t=>!lost.isTexture(t)),'lost context still owns GPU objects');
  stats.invalidatedTextures=existing.length;stats.invalidatedPrograms=1;
  check(stats.deleted+existing.length===stats.uploads&&stats.disposed+1===stats.programs,'unaccounted GPU allocations');
  earth.framePoint(earth.start,false);await frame();
  const fallbackState=state();
  earth.setLowMemory(true);released();earth.setLowMemory(false);await flat();
  check(state()===fallbackState&&earth.fallback.src.endsWith('/day.jpg')&&stats.fallbacks===1,'fallback reset');
  return stats;
}

(async()=>{
  const flags=process.argv.includes('--cpu')?['--enable-unsafe-swiftshader','--use-angle=swiftshader']:['--enable-gpu','--use-angle=d3d11'];
  const browser=await chromium.launch({headless:true,executablePath:process.env.ORBIT_CHROME||'C:/Program Files/Google/Chrome/Application/chrome.exe',
    args:[...flags,'--disable-background-networking','--host-resolver-rules=MAP * ~NOTFOUND']});
  const errors=[];
  try{
    for(const mode of ['normal','limited','decode-error','unavailable']){
      const page=await browser.newPage({viewport:{width:880,height:560},deviceScaleFactor:1.25,reducedMotion:'no-preference'});
      page.on('pageerror',e=>errors.push(e.message));
      await page.route('**/*',r=>{
        const url=new URL(r.request().url());
        if(url.origin!==origin)return r.abort();
        if(url.pathname==='/')return r.fulfill({contentType:'text/html; charset=utf-8',body:html});
        if(/^\/(geo|cities|render|earth)\.js$/.test(url.pathname))return r.fulfill({path:path.join(root,'web',url.pathname)});
        if(/^\/earth\/(night|day|clouds)\.jpg$/.test(url.pathname))return r.fulfill({path:path.join(root,'assets',url.pathname)});
        return r.abort();
      });
      await page.goto(origin);
      console.log(await page.evaluate(exercise,mode));
      await page.close();
    }
    assert.deepEqual(errors,[]);
    console.log('Render memory OK');
  }finally{await browser.close()}
})().catch(error=>{console.error(error);process.exitCode=1});
