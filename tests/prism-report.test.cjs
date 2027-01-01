'use strict';
// Offline contract tests include an in-memory clipboard. Never write to the OS.
const {launch,open,assert,path,fs,qa}=require('./prism-host.cjs');
const vm=require('node:vm'),sandbox={window:{}};
const web=process.env.ORBIT_WEB||path.join(__dirname,'../web');
vm.runInNewContext(fs.readFileSync(path.join(web,'prism-diagnostics.js'),'utf8'),sandbox);
const diagnose=sandbox.window.PrismDiagnostics,brief=sandbox.window.PrismHandoffSummary;
const now=1701000000000,secret='credential_secret_9348';
let n=0;
const ok=(v,k)=>{assert.ok(v,k);n++},eq=(v,w,k)=>{assert.deepEqual(v,w,k);n++};
const base={lease:'owned',running:true,port:17897,epoch:4,mode:'global',engine:'native',
  profileId:secret,profiles:[{id:secret,name:secret,count:43,available:43}],selected:secret,
  networkRecovery:{generation:8,phase:'idle'},applied:{dns:'system',useProvider:true},tun:{phase:'off'},
  readiness:{current:true,checkedAt:now-40,webAt:now-1200,webMode:'global',generation:8,listener:true}};
const observed={lease:'owned',running:true,port:17897,epoch:4,owner:'orbit',listener:true,listenerKnown:true,
  proxyOn:true,managed:false,autoDetect:false,pac:false,systemPort:17897,checkedAt:now-1000,tun:false,login:'own',
  previousPort:7897,previousCount:1,previousOwner:'verge',previousSource:'lease'};
function run(change={},obs={},clock=now){
  const s={...base,...change},local={...observed,...obs};
  const r=diagnose({state:s,local,now:clock}),o=brief(s,r,local,clock);
  eq(o.items.length,12);ok(![secret,'17897','7897','43 / 43','user:pw','file:','https://'].some(word=>o.text.includes(word)));
  return o;
}
const summary=run();eq(summary.live,true);eq(summary.title,'系统代理已指向星轨');ok(summary.reason.includes('TCP'));
eq(run({trial:{phase:'active',active:true}}).title,'系统代理正在试运行');
eq(run({trial:{phase:'review',active:true}}).tone,'warn');
eq(run({lease:'external'},{lease:'external',owner:'verge',systemPort:7897}).title,'系统仍使用其他代理');
eq(run({lease:'off'},{lease:'off',owner:'off',proxyOn:false}).title,'Windows 手动代理已关闭');
for(const o of [{stale:true},{epoch:7},{port:17898},{lease:'external'},{running:false},{desktopOnly:true},
  {checkedAt:now+1},{checkedAt:now-60000},{checkedAt:NaN},{checkedAt:0}]){
  const b=run({},o);ok(!b.live&&b.title!=='系统代理已指向星轨');
}
for(const o of [{pac:true},{managed:true},{autoDetect:true},{listener:false},{owner:'missing'},
  {proxyOn:false},{listenerKnown:false},{systemPort:7897},{owner:'other'}])ok(run({},o).title!=='系统代理已指向星轨');
for(const s of [{operation:'pick'},{busy:true},{testing:true},{fault:secret},{runtimeMissing:true},{parallel:true},{readOnly:true},{uncertain:true}])ok(!run(s).live);
const poisoned=summary.items.map(r=>({id:r.id,title:secret,tone:r.tone,detail:'https://user:pw@example.org',label:secret}));
for(const bad of [secret,'__proto__','constructor','toString','valueOf','good\n'+secret,null,{},[secret]]){
  const r=poisoned.map(el=>({...el,tone:bad}));
  const text=brief({...base,mode:bad},r,{...observed,owner:bad},now).text;
  ok(!text.includes(secret)&&!text.includes('user:pw')&&!text.includes('17897')&&!text.includes('7897'),'only fixed vocabulary');
}
eq(brief(base,[...poisoned,poisoned[0]],observed,now).items[0].text,'待核实');
const output=path.resolve(qa,'../qa-report60');
const shot=async(p,name)=>{
  if(!process.argv.includes('--shots'))return;
  fs.mkdirSync(output,{recursive:true});await p.waitForTimeout(480);await p.screenshot({path:path.join(output,name+'.png')})
};
async function ui(){
 const b=await launch();
 try{
  const p=await open(b,{width:1463,height:914,freeze:true,lease:'external',mode:'rule'});
  await p.evaluate(secret=>{
    window.testClipboard=[];window.rejectWrite=false;
    Object.defineProperty(navigator,'clipboard',{configurable:true,value:{async writeText(text){
      if(window.rejectWrite)throw Error('fake denial');window.testClipboard.push(text);
    }}});
    qa.send({type:'windowState',compact:false,hidden:false,fullscreen:false,center:true,appUpdates:true,localCheck:true,localDns:true,
      lineCheck:true,storage:true,profileCompare:true,appTraffic:true,ruleLab:true});
    Object.assign(qa.profiles[0],{name:secret});qa.s.applied={dns:'system',useProvider:true};
    qa.update()
  },secret);
  const click=k=>p.locator('#pmCenter [data-key="'+k+'"]').click(),copy=p.locator('[data-key=copyBrief]');
  await p.keyboard.press('Control+6');
  await p.locator('.ph-bucket [data-tool=report] button.ph-launch').click();
  await p.locator('#pmCenter[open] .xc-brief').waitFor();
  ok(await copy.isDisabled(),'disabled while pending');
  await p.evaluate(()=>{
    const q=qa.calls.findLast(m=>m.type==='independence');
    qa.send({type:'independenceResult',ticket:q.ticket,state:{running:true,port:qa.s.port,epoch:qa.s.epoch,
      systemPort:7897,lease:'external',checkedAt:Date.now(),owner:'verge',listenerKnown:true,listener:true,proxyOn:true,
      managed:false,autoDetect:false,pac:false,tun:false,previousSource:'current',previousPort:7897,previousCount:4,previousOwner:'verge'}});
  });
  await p.waitForFunction(()=>document.querySelector('[data-key=copyBrief]')?.disabled===false);
  eq(await p.locator('.xc-brief-pair').count(),12);eq(await p.locator('.xc-proof h3').innerText(),'系统仍使用其他代理');
  eq(await p.evaluate(()=>testClipboard.length),0,'no automatic copy');
  await shot(p,'report');
  await copy.click();await p.waitForFunction(()=>testClipboard.length===1);
  const sent=await p.evaluate(()=>testClipboard[0]);
  ok(sent.startsWith('星轨 7.8.31 · 诊断摘要\n系统仍使用其他代理'));
  ok(!sent.includes(secret)&&!sent.includes('7897')&&!sent.includes('17897'));
  await p.keyboard.press('Escape');ok(await p.locator('#pmCenter [data-key=showBrief]').isVisible(),'escape returns to diagnostic rows');
  await click('showBrief');await p.evaluate(()=>{window.rejectWrite=true});await copy.click();
  const fallback=p.locator('.xc-share-text');ok(await fallback.isVisible());eq(await fallback.inputValue(),sent);
  eq(await fallback.evaluate(e=>e.selectionEnd-e.selectionStart),sent.length,'manual copy selected');
  await click('backDiagnostics');await p.setViewportSize({width:390,height:660});
  const fit=()=>p.evaluate(()=>[...document.querySelectorAll('#pmCenter[open],#pmCenter .xc-scroll,#pmCenter .xc-guide,#pmCenter .xc-foot,#pmCenter .xc-brief')]
    .every(e=>e.scrollWidth<=e.clientWidth+1));
  await p.waitForTimeout(540);ok(await fit(),'narrow diagnostic heading');
  await click('showBrief');ok(await fit(),'narrow preview');await shot(p,'report-390');
  await p.evaluate(()=>{qa.tick(61000);qa.update()});
  await p.waitForFunction(()=>document.querySelector('[data-key=copyBrief]')?.disabled===true);
  ok(await copy.isDisabled(),'stale preview cannot be copied');
  await p.evaluate(()=>qa.send({type:'windowState',hidden:true,compact:false,center:true}));
  eq(await p.locator('.xc-brief').count(),0,'no hidden report');eq(await p.evaluate(()=>testClipboard.length),1);
  eq(await p.evaluate(()=>qa.calls.filter(m=>
    m.type==='localDns'||m.type==='lineCheck'||m.type==='independence'&&m.action==='applications'||
    m.type==='client'&&!['nodes','inspectHandoff','state'].includes(m.action)).map(m=>m.action)),[],'no external check or write');
  eq(p.errors,[],'no browser errors');
  console.log('Private handoff summary PASS '+n+' checks, simulated clipboard.');
 }finally{await b.close()}
}
ui().catch(e=>{console.error(e);process.exitCode=1});
