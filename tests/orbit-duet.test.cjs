// Run under Node with playwright-core and a local Chrome. Uses in-memory peers only.
'use strict'
const {chromium}=require('playwright-core'),assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path')
const web=path.resolve(__dirname,'../web'),art=path.resolve(__dirname,'../assets/earth')
const out=process.env.ORBIT_DUET_SHOTS
if(out)fs.mkdirSync(out,{recursive:true})
async function check(browser,mobile,width,height){
 const phone=mobile&&process.env.ORBIT_ANDROID_ASSETS
 const role=mobile?'phone':'desk',other=mobile?'desk':'phone',errors=[]
 const p=await browser.newPage({viewport:{width,height},isMobile:mobile,hasTouch:mobile})
 p.setDefaultTimeout(9000)
 p.on('pageerror',e=>{errors.push(e.message);console.error(e)})
 await p.route('**/*',route=>{
  const url=new URL(route.request().url()),name=path.basename(url.pathname)
  if(url.origin!=='https://local.test')return route.abort()
  if(url.pathname==='/')return route.fulfill({contentType:'text/html',body:'<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">'+(mobile?'':'<script src="prism-cities77.js"></script>')+'<script src="duet-sky.js"></script><script src="'+(phone?'duet':'orbit-duet')+'.js"></script><body></body>'})
  const file=phone?path.join(phone,name):path.join(name.endsWith('.jpg')?art:web,name==='duet.css'?'orbit-duet.css':name)
  if(!fs.existsSync(file))return route.fulfill({status:404,body:''})
  return route.fulfill({path:file})
 })
 await p.addInitScript(m=>{
  window.actions=[]
  if(m)window.OrbitBridge={duet:s=>actions.push(JSON.parse(s))}
  else window.chrome.webview={postMessage:s=>actions.push(s),addEventListener:(n,cb)=>window.receipt=cb}
 },mobile)
 await p.goto('https://local.test/')
 await p.evaluate(()=>orbitDuetOpen())
 const take=async suffix=>{if(out)await p.screenshot({path:path.join(out,role+width+suffix+'.png')})}
 const routes=(base,regions,active)=>{const rows=regions.map((region,i)=>({id:(base+i).toString(16).padStart(16,'0'),region,ms:i===2?21:34+i}))
  return {current:rows[active].id,ready:true,rows}}
 const s={type:'duet',bound:true,enabled:false,online:false,peerEnabled:false,event:null,view:null,local:routes(10,['jp','hk','hk','sg','us','tw','gb','other'],0),peer:routes(100,['hk','jp','jp','sg','us','tw','fr','other'],0)}
 const receive=patch=>p.evaluate(v=>window.receipt?window.receipt({data:v}):orbitDuetChanged(v),Object.assign(s,patch))
 const ops=op=>p.evaluate(k=>actions.filter(a=>a.op===k),op)
 const l=q=>p.locator(q),click=async q=>mobile?l(q).tap():l(q).click()
 const wait=(ms=330)=>p.waitForTimeout(ms)
 await receive({})
 await l('.duetHost.ready').waitFor({state:'attached'})
 await wait(800);await take('-grant')
 assert.ok(await l('#enable').isVisible());assert.ok(await l('#permission h2').isVisible());await click('#enable');assert.equal((await ops('enable')).length,1)
 await receive({enabled:true})
 assert.ok(await l('#send').isDisabled())
 await receive({online:true,peerEnabled:true})
 await wait(550);await take('')
 assert.equal(await l('#city').textContent(),'日本')
 assert.ok(await l('#permission').isHidden())
 assert.equal((await ops('switch')).length,0)
 for(const sel of ['#catalog','#choose-desk','#choose-phone','#send','#back','#options','#reel']){
  const b=await l(sel).boundingBox()
  assert.ok(b&&b.x>=-1&&b.y>=-1&&b.x+b.width<width+2&&b.y+b.height<height+2,sel+' '+JSON.stringify(b))
 }
 await click('#choose-'+other);assert.equal(await l('#city').textContent(),'香港')
 await click('#catalog');await wait();assert.equal(await l('.od-row').count(),8)
 await receive({online:false});assert.equal(await l('#panel').getAttribute('inert'),'')
 assert.equal(await l('#city').textContent(),'日本')
 await receive({online:true});await click('#choose-'+other)
 await wait(400)
 await click('[data-region="jp"]')
 const cmd={type:'duet',op:'switch',to:other,route:s.peer.rows[2].id}
 assert.deepEqual((await ops('switch')).at(-1),cmd)
 const event={from:role,to:other,id:'1234123412341234',route:cmd.route,code:'pending'}
 await receive({event});await wait()
 assert.equal(await l('#city').textContent(),'香港')
 await receive({event:{...event,code:'failed'}});await wait()
 assert.equal(await l('#city').textContent(),'香港')
 await receive({event:{...event,code:'ok'},peer:{...s.peer,current:cmd.route}});await wait()
 assert.equal(await l('#city').textContent(),'日本')
 await click('#catalog');await wait(500)
 await l('.od-row').first().click()
 assert.equal((await ops('switch')).at(-1).route,s.peer.rows[1].id)
 await wait(960)
 await click('#choose-'+role);await wait(670)
 const a=await l('[data-region="hk"]').boundingBox(),x=a.x+a.width/2,y=a.y+a.height/2
 await p.mouse.move(x,y);await p.mouse.down();await p.mouse.move(x,y-105,{steps:6});await p.mouse.up()
 assert.equal((await ops('switch')).at(-1).route,s.peer.rows[0].id)
 const initial=await ops('switch')
 const svc={allow:false,available:true,github:{policy:'base',route:''},claude:{policy:'base',route:''},epoch:'abcdef1234567890',ack:'',code:''}
 await receive({mode:'solo',peerMode:'solo',syncReady:true,services:svc})
 await click('#apps');await wait(470)
 if(mobile){assert.ok(await l('#allowService').isHidden());assert.ok(await l('#policyBody').isHidden())}
 else {await click('#allowService');assert.equal((await ops('allowService')).at(-1).allow,true)}
 svc.allow=true;await receive({services:svc});await wait(460);await take('-services')
 await click('[data-service=claude]');await click('[data-policy=global]')
 assert.deepEqual((await ops('service')).at(-1),{type:'duet',op:'service',app:'claude',policy:'global',route:'',epoch:svc.epoch})
 assert.equal(await l('[data-policy=global]').getAttribute('aria-pressed'),'false')
 svc.claude.policy='global';svc.ack='1123456789abcdef';svc.code='ok';await receive({services:svc})
 assert.equal(await l('[data-policy=global]').getAttribute('aria-pressed'),'true')
 await click('[data-service=github]');await click('[data-policy=pin]');await wait()
 assert.ok(await l('#pickRows').isVisible())
 await l('#pickRows button').first().click()
 const pin=(await ops('service')).at(-1)
 assert.equal(pin.app,'github');assert.equal(pin.policy,'pin')
 assert.ok((mobile?s.peer:s.local).rows.some(r=>r.id===pin.route))
 svc.ack='2123456789abcdef';svc.code='stale';await receive({services:svc})
 assert.match(await l('#policyFeedback').textContent(),/变化/)
 await click('#close');await wait(420)
 await click('#options');await wait(550)
 await click('[data-mode=follow]');assert.equal((await ops('mode')).at(-1).mode,'follow')
 await receive({mode:'follow',autoReason:'waiting'})
 assert.match(await l('#modeNote').textContent(),/还需/)
 await receive({peerMode:'follow'});await wait();await take('-prefs')
 assert.match(await l('#modeNote').textContent(),/双方/)
 assert.deepEqual(await ops('switch'),initial)
 await click('#styles button:last-child');assert.equal((await ops('view')).at(-1).style,'moons')
 await wait(500);await click('#options');await wait(510);await click('#disable')
 assert.equal((await ops('disable')).length,1);await receive({enabled:false})
 assert.ok(await l('#enable').isVisible())
 await click('#back');assert.equal((await ops('close')).length,1)
 assert.equal(await l('#orbitContinuity').count(),0)
 if(!mobile){
  await p.evaluate(()=>{
   window.coldAttempts=0
   DuetSky.init=async()=>{if(++coldAttempts===1)throw Error('cold start');return ()=>true}
   orbitDuetOpen()
  })
  await l('#stage.flat').waitFor({state:'attached'})
  await l('#stage:not(.flat)').waitFor({state:'attached'})
  assert.equal(await p.evaluate(()=>coldAttempts),2)
  await click('#back')
  await p.evaluate(()=>{window.coldAttempts=0;orbitDuetOpen()})
  await l('#stage.flat').waitFor({state:'attached'})
  await p.evaluate(()=>orbitDuetBack())
  await wait(1050)
  assert.equal(await p.evaluate(()=>coldAttempts),1)
 }
 assert.deepEqual(errors,[])
 console.log('PASS',role,width,height)
 await p.close()
}
;(async()=>{
 const browser=await chromium.launch({executablePath:process.env.CHROME_PATH||'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',headless:true,args:['--enable-unsafe-swiftshader']})
 try{
  const cases=await Promise.allSettled([[false,1440,900],[true,393,873],[true,873,393]].map(v=>check(browser,...v)))
  for(const c of cases)if(c.status==='rejected'){console.error(c.reason);process.exitCode=1}
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1})

