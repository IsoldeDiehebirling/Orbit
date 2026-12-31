'use strict';
// Offline comparison. ORBIT_GL_REFERENCE may point to an earlier approved web
// folder. Measure explicit image buffers and texture formats, not process RSS.
const {chromium}=require('../build/qa/node_modules/playwright-core');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path');
const root=path.resolve(__dirname,'..'),origin='https://orbit-pixels.invalid';
const out=path.join(root,'build/memory70');
fs.mkdirSync(out,{recursive:true});

async function measure(fallback){
  const digest=async data=>Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',data)),x=>x.toString(16).padStart(2,'0')).join('');
  const images=await Promise.all(['night','day','clouds'].map(async n=>{
    const i=new Image();i.src='/earth/'+n+'.jpg';await i.decode();return i
  }));
  const screen=document.createElement('canvas');
  screen.width=688;screen.height=460;
  const proto=WebGL2RenderingContext.prototype,original=proto.texImage2D,uploads=[];
  proto.texImage2D=function(...args){
    const map=args[5];
    uploads.push({channels:args[2]===this.R8?1:3,w:map.width,h:map.height});
    if(fallback&&args[2]===this.R8){
      this.pixelStorei(this.UNPACK_ALIGNMENT,3); // deliberately invalid, no state change
      return
    }
    return original.apply(this,args)
  };
  let pro=[];
  const renderer=new EarthRenderer(screen,images),gl=renderer.gl;
  proto.texImage2D=original;
  const view={cx:344,cy:230,r:207,right:[1,0,0],up:[0,1,0],front:[0,0,1]};
  let writes=0;
  const updates=[];
  for(const name of ['uniform1i','uniform1f','uniform2f','uniform3fv']){
    const method=gl[name];
    gl[name]=function(...args){writes++;return method.apply(this,args)}
  }
  // The second frame changes the sky only. Then mutate, rather than replace,
  // the camera vectors. Changing projection, size and quality must invalidate
  // the corresponding cached uniforms without changing a single pixel.
  const frames=[[false,'night','balanced'],[false,'night','balanced'],[false,'night','balanced'],
    [false,'day','high'],[true,'solar','eco'],[false,'solar','high'],[false,'network','high'],[false,'clean','eco']];
  for(const [flat,surface,quality] of frames){
    if(pro.length===2){view.right.splice(0,3,0,0,-1);view.front.splice(0,3,1,0,0)}
    if(pro.length===6){screen.width=790;view.r=238;view.cx=395}
    writes=0;
    renderer.draw(view,flat,.7,1,false,true,{surface,quality,utc:1798704000000+pro.length*60000,cloudOffset:18+pro.length,motion:true});
    updates.push(writes);
    const data=new Uint8Array(screen.width*screen.height*4);
    gl.readPixels(0,0,screen.width,screen.height,gl.RGBA,gl.UNSIGNED_BYTE,data);
    if(gl.getError()!==gl.NO_ERROR||!data.some(x=>x))throw Error('invalid map');
    pro.push(await digest(data))
  }
  renderer.dispose();
  if(fallback)return {pro,uploads};
  const can=document.createElement('canvas'),clouds=document.createElement('canvas');
  const [land,night,deck]=await Promise.all([orb.texture(orb.LAND,()=>false),orb.texture(orb.NIGHT,()=>false),orb.cloudDeck(()=>false)]);
  const engine=orb.makeSphere(can,land,night,clouds);
  const ctx=can.getContext('2d'),create=ctx.createImageData;
  let extra=0;
  ctx.createImageData=function(w,h){extra+=w*h*4;return create.call(this,w,h)};
  let home=[];
  for(const w of [648,864,1008,360,360,648]){
    for(const dark of [false,true]){
      extra=0;
      engine(.33+w*.0001,dark?.18:-.21,.08,dark,w,true,true,EarthRenderer.solar(1798704000000),deck);
      const data=ctx.getImageData(0,0,w,w).data;
      if(data[(Math.floor(w*w/2)+w/2)*4+3]!==255)throw Error('empty globe');
      const sky=clouds.getContext('2d').getImageData(0,0,clouds.width,clouds.height).data;
      home.push({w,dark,extra,scene:await digest(data),cloud:await digest(sky)})
    }
  }
  const materialBytes=engine.materialBytes();
  engine.release();return {pro,uploads,home,updates,materialBytes};
}

async function check(browser,web,fallback=false){
  const p=await browser.newPage();
  try{
    await p.route('**/*',r=>{
      const url=new URL(r.request().url());
      if(url.origin!==origin)return r.abort();
      if(url.pathname==='/')return r.fulfill({contentType:'text/html',body:'<!doctype html><meta charset="utf-8"><title>Orbit QA</title>'});
      if(/^\/earth\/(night|day|clouds)\.jpg$/.test(url.pathname))return r.fulfill({path:path.join(root,'assets',url.pathname)});
      return r.abort()
    });
    await p.goto(origin);
    await p.addScriptTag({path:path.join(web,'render.js')});
    const src=fs.readFileSync(path.join(web,'prism-globe.js'),'utf8')
      .replace('return render;',`render.materialBytes=()=>active.sea.byteLength+active.land.byteLength+
        (active.front?.byteLength||0)+(typeof cityLight==="undefined"?0:cityLight.byteLength);
        return render;`)
      .replace(/}\)\(\);\s*$/,'window.orb={makeSphere,texture,cloudDeck,LAND,NIGHT};})();');
    await p.addScriptTag({content:src});
    return await p.evaluate(measure,fallback)
  }finally{await p.close()}
}

(async()=>{
  const flags=process.argv.includes('--cpu')?['--enable-unsafe-swiftshader','--use-angle=swiftshader']:['--enable-gpu','--use-angle=d3d11'];
  const browser=await chromium.launch({executablePath:process.env.ORBIT_CHROME||'C:/Program Files/Google/Chrome/Application/chrome.exe',headless:true,
   args:[...flags,'--disable-background-networking','--host-resolver-rules=MAP * ~NOTFOUND']});
  try{
    const web=path.join(root,'web'),ref=process.env.ORBIT_GL_REFERENCE;
    const before=ref?await check(browser,path.resolve(ref)):null;
    const after=await check(browser,web),fallback=await check(browser,web,true);
    fs.writeFileSync(path.join(out,process.argv.includes('--cpu')?'pixels-cpu.json':'pixels.json'),JSON.stringify({before,after,fallback},null,2));
    assert.deepEqual(after.uploads.map(u=>u.channels),[3,3,1]);
    assert.deepEqual(fallback.uploads.map(u=>u.channels),[3,3,1,3]);
    assert.deepEqual(after.pro,fallback.pro);
    assert.equal(after.updates[1],2,'only upload drift and phase for an unchanged night camera');
    assert.equal(after.materialBytes,360*360*8+256*8,'idle material including light lookup');
    assert.ok(after.home.filter(x=>x.w>360).every(x=>!x.extra));
    if(before){
      assert.deepEqual(before.pro,after.pro);
      for(let i=0;i<after.home.length;i++){
        const {extra,...a}=after.home[i],{extra:old,...b}=before.home[i];
        assert.deepEqual(a,b);
        if(a.w!==360&&old)assert.equal(old-extra,4*a.w*(a.w>648?144:a.w))
      }
      console.log('PASS 12 identical globe and cloud pairs across all render sizes, 8 identical professional frames');
      console.log('Stationary material bytes',before.materialBytes,'->',after.materialBytes,
        'cloud-only frame uniform writes',before.updates[1],'->',after.updates[1]);
    }
    console.log('PASS R8 and simulated unsupported R8 fallback; no full-detail output strip allocated');
  } finally {await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
