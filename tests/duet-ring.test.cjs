'use strict'
const {chromium}=require('playwright-core'),assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path')
const local='https://ring.local.test',web=path.resolve(__dirname,'../web'),art=path.resolve(__dirname,'../assets/earth')
const mobileRoot=process.env.ORBIT_ANDROID_ASSETS,out=process.env.ORBIT_DUET_SHOTS
if(out)fs.mkdirSync(out,{recursive:true})
async function check(browser,phone,width,height){
 const p=await browser.newPage({viewport:{width,height},isMobile:phone,hasTouch:phone})
 const errors=[];p.on('pageerror',e=>{errors.push(e.message);console.error(e)})
 const wait=(ms=160)=>p.waitForTimeout(ms)
 p.setDefaultTimeout(10000)
 await p.route('**/*',route=>{
   const u=new URL(route.request().url()),n=path.basename(u.pathname)
   if(u.origin!==local)return route.abort()
   if(u.pathname==='/')return route.fulfill({contentType:'text/html',body:'<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">'+
   '<script src="duet-sky.js"></script><script src="'+(phone&&mobileRoot?'duet':'orbit-duet')+'.js"></script><body></body>'})
   const f=path.join(phone&&mobileRoot?mobileRoot:n.endsWith('.jpg')?art:web,phone&&!mobileRoot&&n==='duet.css'?'orbit-duet.css':n)
   if(!fs.existsSync(f))return route.fulfill({status:404,body:''})
   return route.fulfill({path:f})
 })
 await p.addInitScript(m=>{
  window.actions=[]
  if(m)window.OrbitBridge={duet:s=>actions.push(JSON.parse(s))}
  else window.chrome.webview={postMessage:s=>actions.push(s),addEventListener:(n,cb)=>window.receipt=cb}
 },phone)
 await p.goto(local)
 const initial={type:'duet',enabled:true,bound:true,online:true,peerEnabled:true,syncReady:true,mode:'solo',peerMode:'solo',event:null,view:null,
 local:{ready:true,current:'0000000000000001',rows:[{id:'0000000000000001',region:'jp',ms:83}]},
 peer:{ready:true,current:'0000000000000002',rows:[{id:'0000000000000002',region:'sg',ms:144}]}}
 await p.evaluate(s=>{
   const init=DuetSky.init
   DuetSky.init=async(...a)=>{
    const gl=await init(...a)
    return Object.assign(m=>{window.model=structuredClone(m);return gl(m)},{dispose:gl.dispose})
   }
   orbitDuetOpen();window.state=s;orbitDuetChanged(state)
 },initial)
 await p.waitForFunction(()=>window.model?.R>0)
 await wait(580)
 const sp=async name=>out&&p.screenshot({path:path.join(out,'ring-'+width+'-'+name+'.png')})
 const last=()=>p.evaluate(()=>actions.filter(a=>a.op==='view').at(-1))
 const total=()=>p.evaluate(()=>actions.filter(a=>a.op==='view').length)
 const meta=()=>p.evaluate(()=>model)
 const hit=async(id=0,phi=null)=>p.evaluate(({id,phi})=>{
   const m=window.model,r=m.rings[id],p=DuetSky.ell(r,phi===null?r[3]:phi)
   return [Math.round(m.x+p[0]*m.R),Math.round(m.y+p[1]*m.R)]
 },{id,phi})
 async function drag(pt,dx,dy,stop=false){
   await p.mouse.move(...pt);await p.mouse.down()
   await p.mouse.move(pt[0]+dx,pt[1]+dy,{steps:5})
   if(stop)await p.evaluate(()=>window.dispatchEvent(new Event('blur')))
   await p.mouse.up();await wait()
 }
 const tap=async pt=>phone?p.touchscreen.tap(...pt):p.mouse.click(...pt)
 const input=async patch=>p.evaluate(data=>{Object.assign(state,data);orbitDuetChanged(state)},patch)
 const m=await meta()
 for(const i of [0,1]){
   const [x,y]=await hit(i);assert.ok(x>6&&x<width-6&&y>10&&y<height-10)
 }
 const other=phone?0:1
 await tap(await hit(other));await wait()
 assert.equal((await last()).ring.hit,other+1)
 assert.equal(await p.locator('#choose-'+(other?'phone':'desk')).getAttribute('aria-pressed'),'true')
 await sp('pulse')
 const old=await last()
 await drag(await hit(0),0,-m.R*.31)
 const end=await last()
 assert.ok(end.ring.tilt< -510,JSON.stringify(end))
 assert.equal(end.ring.hit,0)
 assert.equal(end.x,old.x);assert.equal(end.y,old.y)
 await wait(350)
 const m2=await meta(),axis=m2.rings[0][0]
 await drag(await hit(0,1.57),-Math.sin(axis)*m.R*.19,Math.cos(axis)*m.R*.19)
 const front=await last();assert.ok(front.ring.open>end.ring.open,JSON.stringify(front))
 await sp('drag')
 const last0=await last()
 await drag(await hit(1),11,-26,true)
 assert.deepEqual((await last()).ring,last0.ring)
 await wait(350)
 await drag([m.x,m.y],30,11)
 const earth=await last();assert.notEqual(earth.x,old.x);assert.deepEqual(earth.ring,last0.ring)
 const count=await total()
 const foreign={id:'0000000000000123',style:'dust',x:233,y:79,ring:{hit:2,tilt:-166,open:485,phase:1109}}
 await input({view:foreign});await wait(300)
 assert.ok((await meta()).glint>0)
 await input({view:foreign});await wait(1150)
 assert.ok(Math.abs((await meta()).rings[0][0]+.166)<.034);assert.equal((await meta()).glint,0)
 assert.equal(count,await total())
 await sp('mirror')
 if(phone){
   await input({ringClockOffset:-2620})
   await wait(1500)
   const err=await p.evaluate(()=>{const a=((Date.now()-2620)*.001)%(Math.PI*2000);return Math.abs(a-model.time)})
   assert.ok(err<.48,'shared orbit clock '+err)
 }
 const a=await hit(1)
 await p.mouse.dblclick(...a,{delay:56});await wait()
 assert.deepEqual((await last()).ring,{tilt:-480,open:318,phase:0,hit:0})
 await wait(450)
 const b=await hit(other);await p.mouse.move(...b);await p.mouse.down();await wait(640);await p.mouse.up();await wait(220)
 assert.ok(await p.locator('#choices').isVisible())
 assert.equal(await p.locator('h3').innerText(),other?'手机的线路':'电脑的线路')
 await p.locator('#close').click();await wait(435)
 await p.locator('#pin-desk').focus();await p.keyboard.press('ArrowRight')
 assert.equal((await last()).ring.tilt,-440)
 await p.keyboard.press('Home')
 assert.equal((await last()).ring.tilt,-480)
 await p.evaluate(()=>orbitDuetAppearance(true,true))
 await wait(680)
 const frozen=await meta();assert.equal(frozen.time,0)
 await wait(210);assert.deepEqual(frozen.rings,(await meta()).rings)
 await input({view:null,online:false});await wait()
 const n=await total()
 await drag(await hit(+phone),0,21)
 assert.equal(await total(),n)
 await input({online:true,view:{id:'ff00ff00ff00ff00',x:400,y:90,style:'dust'}})
 await wait()
 assert.deepEqual(await p.evaluate(()=>actions.filter(x=>!['open','view'].includes(x.op))),[])
 assert.deepEqual(errors,[])
 await p.locator('#back').click()
 console.log('PASS ring / '+width+'x'+height+' on '+(phone?'phone':'desktop')+' / press, drag, pulse, camera, sync, cancel, reset, keyboard, no route writes')
 await p.close()
}
;(async()=>{
 const b=await chromium.launch({headless:true,executablePath:process.env.CHROME_PATH||'C:/Program Files/Google/Chrome/Application/chrome.exe',args:['--enable-unsafe-swiftshader']})
 try{for(const v of [[true,393,873],[false,1160,720],[true,873,393],[true,340,703]])await check(b,...v)}finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1})
