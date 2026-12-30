'use strict';
// No network or installed application. The synthetic bridge never invokes a native check.
const {launch,open,click,shot,assert}=require('./prism-host.cjs');
let checks=0;
const ok=(a,m)=>{assert.ok(a,m);checks++},eq=(a,b,m)=>{assert.deepEqual(a,b,m);checks++};
const frame=p=>p.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))));
const text=(p,x)=>p.locator(x).innerText(),tap=(p,x)=>p.locator(x).first().click();
const present=p=>p.locator('.pm-compare[open]').isVisible();
const send=async(p,m)=>{await p.evaluate(v=>qa.send(v),m);await frame(p)};
const state=(p,extra={})=>send(p,{type:'windowState',lineCheck:true,appUpdates:true,localCheck:true,hidden:false,compact:false,fullscreen:false,...extra});
const calls=(p,type='lineCheck')=>p.evaluate(k=>qa.calls.filter(m=>m.type===k),type);
const changes=async p=>(await calls(p,'client')).filter(m=>!['nodes','state'].includes(m.action));
const started=async p=>{
  await tap(p,'.pc-primary');
  const m=(await calls(p)).at(-1);eq(m?.action,'run','started with explicit button');
  eq(await p.locator('.pm-compare').getAttribute('data-phase'),'confirm','wait for native dialog');
  return {type:'lineCheckResult',ticket:m.ticket,epoch:m.epoch};
};
const pass=delay=>({phase:'ok',status:204,timeout:false,delay});
const fail=(phase,timeout=false,status=0)=>({phase,status,timeout,delay:0});
const result=(slot,google,cloudflare=null)=>({slot,google,cloudflare});
const four=[
 result(0,pass(126),pass(148)),
 result(1,pass(45),fail('tls',true)),
 result(2,pass(59),pass(67)),
 result(3,fail('status',false,403),pass(93))
];
const finish=async(p,token,rows,best,extra={})=>send(p,{...token,phase:'done',rows,best,at:await p.evaluate(()=>Date.now()),...extra});
async function fits(p,where){
 const sizes=await p.locator('.pm-compare').evaluate(el=>{
  const b=el.getBoundingClientRect();
  const bad=[...el.querySelectorAll('.pc-list,.pc-bar,.pc-result,.pc-foot,.pc-columns,.pc-option,.pc-summary,.pc-tray,.pc-head,.pc-copy,.pc-note,.pc-status,.pc-value,.pc-primary,.pc-pill,.pc-board,.pc-sites,.pc-rounds,.pc-reveal,.pc-record,.pc-measure,.pc-rate,.pc-table,.pc-detail')].filter(x=>x.offsetWidth&&x.clientWidth+2<x.scrollWidth);
  return {width:b.width,height:b.height,ok:b.left>=0&&b.top>=0&&b.bottom<=innerHeight+1&&b.right<=innerWidth+1&&el.scrollHeight<=el.clientHeight+1&&el.scrollWidth<=el.clientWidth+1,over:bad.map(x=>x.className)};
 });
 ok(sizes.ok,where+' modal fit '+JSON.stringify(sizes));eq(sizes.over,[],where+' no truncated buttons or values');
}
async function page(p,key){
 if(await p.locator('.pm-showbar').isVisible())await click(p,'showbar');
 await click(p,key);await frame(p);
}
async function setup(b,options={}){
 const p=await open(b,{width:1152,height:712,transports:true,write:true,freeze:true,count:50,...options});
 await page(p,'routes');
 ok(!await p.locator('.pm-line-entry').isVisible(),'requires native signal');
 await state(p);await p.waitForSelector('.pm-line-entry:visible');return p;
}
const seq=(...values)=>values.map(v=>typeof v==='number'?pass(v):v);
const series=[
 result(0,seq(106,fail('tls',true),125),seq(140,151,160)),
 result(1,seq(31,210,33),seq(40,52,46)),
 result(2,seq(60,58,59),seq(62,63,64)),
 result(3,seq(60,53,64),seq(62,63,72)),
 result(4,seq(fail('auth'),fail('handshake'),fail('status',false,403)),seq(fail('tunnel'),fail('tls'),fail('connect',true))),
 result(5,seq(178,171,175),seq(169,170,171))
];
const chooseThree=async p=>tap(p,'.pc-round[data-rounds="3"]');
async function checkSeries(b){
 const p=await setup(b,{width:1463,height:914});
 await click(p,'lineCheck');await chooseThree(p);
 eq(await p.locator('.pc-round[aria-pressed=true]').getAttribute('data-rounds'),'3');
 for(let i=1;i<=3;i++)await tap(p,'.pc-option[data-n="'+i+'"]');
 await tap(p,'.pc-expand');
 eq(await text(p,'.pc-count'),'已选 4 / 6','explicit expansion never selects another line');
 for(let i=4;i<=5;i++)await tap(p,'.pc-option[data-n="'+i+'"]');
 eq(await p.locator('.pc-option:enabled').count(),6);eq(await calls(p),[],'selecting rounds or capacity grants nothing');
 ok((await text(p,'.pc-note')).includes('36 次 HTTPS 请求 · 限时 97 秒'));
 await p.mouse.move(5,5);await fits(p,'six choices');await shot(p,'60-lines-plan');
 let token=await started(p),req=(await calls(p)).at(-1);
 eq(req.rounds,3);eq(req.sites,'both');eq(req.lines.length,6);
 eq(Object.keys(req).sort(),['action','epoch','lines','rounds','sites','ticket','type'],'no open-ended parameters');
 await send(p,{...token,phase:'start'});
 eq(await p.locator('.pc-progress').getAttribute('max'),'36');
 await send(p,{...token,phase:'progress',row:result(0,seq(106),[])});
 for(const invalid of [result(0,seq(126),seq(140)),result(0,seq(106,110),[]),result(0,pass(106)),result(0,seq(106),seq(140,151))])
   await send(p,{...token,phase:'progress',row:invalid});
 eq(await text(p,'.pc-pass'),'1 / 36','partial sequence cannot be rewritten or skip a site');
 for(const r of series)await send(p,{...token,phase:'progress',row:result(r.slot,r.google.slice(0,1),r.cloudflare.slice(0,1))});
 eq(await text(p,'.pc-pass'),'12 / 36');eq(await text(p,'.pc-summary-title'),'第 2 / 3 轮');
 for(const r of series.slice(0,2))await send(p,{...token,phase:'progress',row:result(r.slot,r.google.slice(0,2),r.cloudflare.slice(0,2))});
 await send(p,{...token,phase:'progress',row:result(0,seq(106),[])});
 eq(await text(p,'.pc-pass'),'16 / 36');await fits(p,'progress');await shot(p,'60-lines-progress');
 await finish(p,token,series,2);
 eq(await text(p,'.pc-pass'),'4 / 6 条通过');ok((await text(p,'.pc-summary')).includes('日本 02'));
 eq(await p.locator('.pc-result').evaluateAll(all=>all.map(b=>+b.dataset.n)),[2,3,5,1,0,4],'consistent, variable, partial, unavailable');
 eq(await p.locator('button.pc-result').count(),4);
 ok((await text(p,'.pc-result[data-n="0"]')).includes('83%'));ok((await text(p,'.pc-result[data-n="0"]')).includes('115.5'));
 ok((await text(p,'.pc-result[data-n="1"]')).includes('波动较大'));
 ok((await text(p,'.pc-result[data-n="2"]')).includes('59'));ok((await text(p,'.pc-result[data-n="2"]')).includes('波动 2 ms'));
 await fits(p,'series ranking');await shot(p,'60-lines-results');
 const show=p.locator('.pc-result[data-n="0"] + .pc-reveal');
 await show.focus();await p.keyboard.press('Enter');
 eq(await show.getAttribute('aria-expanded'),'true');
 ok((await text(p,'.pc-detail:visible')).includes('TLS 握手超时'));
 eq(await p.locator('.pc-result[aria-pressed=true]').getAttribute('data-n'),'2','disclosure is independent of manual choice');
 await fits(p,'series details');await shot(p,'60-lines-detail');
 await p.setViewportSize({width:1120,height:700});await fits(p,'medium results');
 await p.keyboard.press('Space');eq(await show.getAttribute('aria-expanded'),'false');
 await tap(p,'.pc-result[data-n="1"]');ok((await text(p,'.pc-note')).includes('波动较大'));
 eq(await changes(p),[],'nothing switched during inspection');
 await tap(p,'.pc-again');const next=(await calls(p)).at(-1);
 eq(next.rounds,3);eq(next.lines,req.lines);ok(next.ticket>req.ticket);
 token.ticket=next.ticket;await send(p,{...token,phase:'start'});await tap(p,'.pc-primary');
 eq((await calls(p)).at(-1).action,'cancel');await finish(p,token,series,2);
 eq(await p.locator('.pc-result').count(),0,'discard cancelled series');
 await tap(p,'.pc-round[data-rounds="1"]');token=await started(p);req=(await calls(p)).at(-1);
 eq(req.rounds,1);eq(req.lines.length,6);await send(p,{...token,phase:'start'});
 await finish(p,token,series.map(r=>result(r.slot,r.google[0],r.cloudflare[0])),1);
 eq(await text(p,'.pc-pass'),'5 / 6 条通过');await fits(p,'extended single round');
 await p.keyboard.press('Escape');await click(p,'lineCheck');
 eq(await text(p,'.pc-count'),'已选 1 / 4');eq(await p.locator('.pc-round[aria-pressed=true]').getAttribute('data-rounds'),'1');
 eq(p.errors,[]);await p.close();

 const d=await setup(b,{width:760,height:510,dark:true});
 await click(d,'lineCheck');await chooseThree(d);await tap(d,'.pc-option[data-n="1"]');
 await fits(d,'small dark plan');
 for(const [rows,index] of [[four.slice(0,2),0],[series.slice(0,2),1],
   [[result(0,seq(51),seq(80)),series[1]],-1],[[series[0],result(1,seq(1,2,3,4),seq(20,30,40))],-1]]){
   token=await started(d);await send(d,{...token,phase:'start'});await finish(d,token,rows,index);
   ok((await text(d,'.pc-note')).includes('完整结果'),'reject short, oversized, scalar and unstable recommendations');
 }
 token=await started(d);await send(d,{...token,phase:'start'});await finish(d,token,series.slice(0,2),-1);
 ok((await text(d,'.pc-summary')).includes('波动较大'));eq(await pCount(d),0,'no default for a volatile line');
 eq(await text(d,'.pc-primary'),'完成');await tap(d,'.pc-reveal');await d.mouse.move(3,3);
 await fits(d,'small dark details');await shot(d,'60-lines-dark');
 await tap(d,'.pc-edit');await tap(d,'.pc-site[data-pc-site=cloudflare]');
 ok((await text(d,'.pc-note')).includes('6 次 HTTPS 请求 · 限时 31 秒'));
 token=await started(d);await send(d,{...token,phase:'start'});
 const single=[result(0,[],seq(50,15,95)),result(1,[],seq(21,110,22))];
 await finish(d,token,single,0);eq(await text(d,'.pc-primary'),'完成');eq(await pCount(d),1,'80ms threshold included');
 await tap(d,'.pc-reveal');eq(await d.locator('.pc-detail:visible tbody tr').count(),1);await fits(d,'one station');
 await d.emulateMedia({forcedColors:'active',reducedMotion:'reduce'});await fits(d,'high contrast');
 await d.setViewportSize({width:560,height:510});await fits(d,'narrow details');await tap(d,'.pc-edit');await fits(d,'narrow choices');
 eq(await changes(d),[]);eq(d.errors,[]);await d.close();
}
const pCount=p=>p.locator('.pc-result[aria-pressed=true]').count();
async function run(){
 const b=await launch();
 try{
  let p=await setup(b);await shot(p,'52-routes');
  await click(p,'lineCheck');ok(await present(p),'dialog open');eq(await calls(p),[],'no probes on open');
  eq(await text(p,'.pc-count'),'已选 1 / 4','only active node preselected');
  eq(await p.evaluate(()=>document.activeElement.className),'pc-input','opens ready to search');
  await p.fill('.pc-input','US03');eq(await p.locator('.pc-option').count(),2,'same labels in separate profiles');
  await tap(p,'.pc-option[aria-pressed=false]');eq(await p.locator('.pc-pill').count(),2);
  await p.keyboard.press('Escape');ok(!await present(p),'escape closes outside of search');
  eq(await p.evaluate(()=>document.activeElement.dataset.act),'lineCheck','focus restored');
  await p.fill('.pm-searchbox input','US03');await click(p,'lineCheck');
  eq(await p.inputValue('.pc-input'),'US03','preserve main search');
  await p.keyboard.press('Escape');eq(await p.inputValue('.pc-input'),'','clear search first');ok(await present(p));
  await p.fill('.pc-input','<img src=bad>');eq(await p.locator('.pc-option').count(),1);
  eq(await p.locator('img[src=bad]').count(),0,'labels rendered as text');await p.keyboard.press('Enter');
  eq(await p.locator('.pc-pill').count(),2);await tap(p,'.pc-pill:nth-child(2)');
  await p.fill('.pc-input','type=vless 日本');eq(await p.locator('.pc-option').count(),0);
  await p.fill('.pc-input','');await p.keyboard.press('ArrowDown');eq(await p.evaluate(()=>document.activeElement.dataset.n),'0');
  await p.keyboard.press('ArrowDown');await p.keyboard.press('Space');
  await tap(p,'.pc-option[data-n="2"]');await tap(p,'.pc-option[data-n="3"]');
  eq(await p.locator('.pc-option:enabled').count(),4,'at most four');
  eq(await text(p,'.pc-count'),'已选 4 / 4');await fits(p,'selection');await shot(p,'52-choose');
  let token=await started(p),request=(await calls(p)).at(-1);
  eq(request,{type:'lineCheck',action:'run',epoch:token.epoch,ticket:token.ticket,sites:'both',
   lines:['美国 03','香港 01','日本 02','新加坡 01'].map(n=>({node:'[高级] '+n,id:'qa0',revision:113}))},'no URL, credentials or settings in request');
  await finish(p,token,four,2);eq(await p.locator('.pm-compare').getAttribute('data-phase'),'confirm','no result before native grant');
  await send(p,{...token,phase:'start',epoch:55});await send(p,{...token,phase:'start',ticket:999});
  eq(await p.locator('.pm-compare').getAttribute('data-phase'),'confirm','stale messages inert');
  await send(p,{...token,phase:'start'});await send(p,{...token,phase:'progress',row:result(0,pass(126))});
  eq(await text(p,'.pc-pass'),'1 / 8');await send(p,{...token,phase:'progress',row:four[0]});
  eq(await text(p,'.pc-pass'),'2 / 8');await send(p,{...token,phase:'progress',row:result(0,pass(250))});
  eq(await text(p,'.pc-pass'),'2 / 8','older progress cannot erase second site');
  await send(p,{...token,phase:'progress',row:four[1]});await shot(p,'52-progress');
  await finish(p,token,four,2);await fits(p,'results');
  eq(await text(p,'.pc-pass'),'2 / 4 条通过');ok((await text(p,'.pc-summary')).includes('日本 02'));
  ok((await text(p,'.pc-board')).includes('TLS 握手超时'));ok((await text(p,'.pc-board')).includes('HTTP 403'));
  eq(await p.locator('button.pc-result').count(),2,'only passing rows can be selected');
  eq(await text(p,'.pc-primary'),'切换线路');eq(await changes(p),[],'no automatic switching');
  await shot(p,'52-compare');await tap(p,'.pc-result[data-n="0"]');eq(await text(p,'.pc-primary'),'完成');
  await tap(p,'.pc-result[data-n="2"]');await tap(p,'.pc-primary');ok(!await present(p));
  ok(await p.locator('#clientDialog[open]').isVisible(),'normal switch confirmation');
  eq(await changes(p),[],'waiting for confirmation');await tap(p,'#clCancel');
  eq(await p.inputValue('.pm-searchbox input'),'US03','original search retained');
  await click(p,'lineCheck');await tap(p,'.pc-option[aria-pressed=false]');await tap(p,'[data-pc-site=google].pc-site');
  token=await started(p);request=(await calls(p)).at(-1);eq(request.sites,'google');eq(request.lines.map(r=>r.id),['qa0','qa1']);
  eq(request.lines[0].node,request.lines[1].node);eq(request.lines[1].revision,114);
  await send(p,{...token,phase:'start'});await finish(p,token,[result(0,pass(171)),result(1,pass(101))],1);
  eq(await text(p,'.pc-primary'),'为订阅预选');ok((await text(p,'.pc-note')).includes('当前连接不变'));
  await tap(p,'.pc-primary');ok((await text(p,'#clQuestion')).includes('当前运行的配置保持不变'));
  await tap(p,'#clAccept');await frame(p);
  eq((await changes(p)).map(m=>[m.action,m.id]),[['pick','qa1']]);eq(await p.evaluate(()=>qa.s.profileId),'qa0');
  await p.evaluate(()=>{qa.s.mode='rule';qa.s.defaultTarget='策略';qa.s.defaultPath=['策略','DIRECT'];qa.s.applied.useProvider=true;qa.update()});await frame(p);
  await p.fill('.pm-searchbox input','');await click(p,'lineCheck');
  eq(await p.locator('.pc-pill').count(),0,'direct policy route does not fake an active row');
  await tap(p,'.pc-option[data-n="0"]');await tap(p,'.pc-option[data-n="1"]');
  token=await started(p);await send(p,{...token,phase:'start'});
  await finish(p,token,[result(0,pass(100),pass(90)),result(1,pass(49),pass(51))],1);
  eq(await text(p,'.pc-primary'),'切换线路');ok((await text(p,'.pc-note')).includes('订阅策略'));
  await tap(p,'.pc-result[data-n="0"]');eq(await text(p,'.pc-primary'),'完成');ok((await text(p,'.pc-note')).includes('默认代理'));
  await p.keyboard.press('Escape');await p.evaluate(()=>{qa.s.mode='direct';qa.update()});await frame(p);
  await click(p,'lineCheck');await tap(p,'.pc-option[data-n="1"]');token=await started(p);
  await send(p,{...token,phase:'start'});await finish(p,token,[result(0,pass(41),pass(43))],0);
  eq(await text(p,'.pc-primary'),'预选线路');ok((await text(p,'.pc-note')).includes('保持直连模式'));
  eq(p.errors,[]);await p.close();
  p=await setup(b,{dark:true,state:'idle',width:810,height:510});
  await click(p,'lineCheck');await tap(p,'.pc-option[data-n="1"]');await tap(p,'.pc-option[data-n="2"]');await tap(p,'.pc-option[data-n="3"]');
  await fits(p,'small dark selection');token=await started(p);
  await send(p,{...token,phase:'start'});await finish(p,token,four,2);
  await fits(p,'small dark results');eq(await text(p,'.pc-primary'),'预选线路');await p.mouse.move(4,4);await shot(p,'52-small-dark');
  await p.setViewportSize({width:1152,height:712});await shot(p,'52-compare-dark');
  await tap(p,'.pc-again');const retry=(await calls(p)).at(-1);ok(retry.ticket>token.ticket&&retry.lines.length===4);
  await send(p,{...token,phase:'cancel'});eq(await p.locator('.pm-compare').getAttribute('data-phase'),'confirm');
  token.ticket=retry.ticket;await send(p,{...token,phase:'cancel'});ok((await text(p,'.pc-note')).includes('已取消'));
  token=await started(p);await send(p,{...token,phase:'start'});await tap(p,'.pc-primary');
  eq((await calls(p)).at(-1),{type:'lineCheck',action:'cancel',epoch:token.epoch,ticket:token.ticket});
  await finish(p,token,four,2);eq(await p.locator('.pc-result').count(),0,'cancelled data discarded');
  for(const reason of ['network','window','changed','busy','timeout','unavailable','<img src=bad>']){
    token=await started(p);await send(p,{...token,phase:'error',reason});
    eq(await p.locator('.pm-compare').getAttribute('data-phase'),'choose');ok(!(await text(p,'.pc-note')).includes('src=bad'));
  }
  token=await started(p);await send(p,{...token,phase:'start'});await finish(p,token,four,0);
  ok((await text(p,'.pc-note')).includes('完整结果'),'mismatched recommendation rejected');
  for(const rows of [[],[...four.slice(0,3),four[0]],[{...four[0],google:pass(90000)},...four.slice(1)],
     [{...four[0],google:{...pass(120),status:403}},...four.slice(1)],
     [{...four[0],google:fail('<img src=bad>')},...four.slice(1)]]){
    token=await started(p);await send(p,{...token,phase:'start'});await finish(p,token,rows,2);
    ok((await text(p,'.pc-note')).includes('完整结果'),'malformed rows rejected');
  }
  token=await started(p);await send(p,{...token,phase:'start'});await finish(p,token,four,2,{at:await p.evaluate(()=>Date.now()-301000)});
  ok((await text(p,'.pc-note')).includes('过期'),'reject old result');
  token=await started(p);await send(p,{...token,phase:'start'});await finish(p,token,four,2);await p.evaluate(()=>qa.tick(310000));
  await tap(p,'.pc-primary');ok((await text(p,'.pc-note')).includes('过期'));eq(await changes(p),[]);
  await tap(p,'.pc-site[data-pc-site=cloudflare]');token=await started(p);eq((await calls(p)).at(-1).sites,'cloudflare');
  await send(p,{...token,phase:'start'});await finish(p,token,['worker','response','send','connect'].map((phase,i)=>result(i,null,fail(phase,true))),-1);
  eq(await p.locator('button.pc-result').count(),0);eq(await text(p,'.pc-primary'),'完成');ok((await text(p,'.pc-summary')).includes('暂无推荐'));
  await fits(p,'failures');await tap(p,'.pc-edit');
  for(const fields of [['tunnel','auth','handshake','proxyTls'],['upgrade','tls','failed','connect']]){
    token=await started(p);await send(p,{...token,phase:'start'});
    await finish(p,token,fields.map((phase,i)=>result(i,null,fail(phase))),-1);
    eq(await p.locator('.pc-value[data-tone=wait]').count(),4);await fits(p,'proxy failures');await tap(p,'.pc-edit');
  }
  for(let i=0;i<4;i++)await tap(p,'.pc-pill');ok(await p.locator('.pc-primary').isDisabled(),'empty not submitted');
  await tap(p,'.pc-option[data-n="2"]');token=await started(p);await send(p,{...token,phase:'start'});
  await finish(p,token,[result(0,null,pass(50))],0);eq(await text(p,'.pc-primary'),'预选线路');await tap(p,'.pc-primary');
  await frame(p);eq((await changes(p)).map(m=>m.action),['pick']);ok(!await p.evaluate(()=>qa.s.running));
  eq(p.errors,[]);await p.close();
  p=await setup(b,{count:5000,width:768,height:470});
  await click(p,'lineCheck');await fits(p,'smallest selection');
  eq(await p.locator('.pc-option').count(),48,'bounded initial allocation');await tap(p,'.pc-more');eq(await p.locator('.pc-option').count(),96);
  await p.fill('.pc-input','家庭 线路 4997');eq(await p.locator('.pc-option').count(),1,'filter searches beyond first page');
  await tap(p,'.pc-option');token=await started(p);await send(p,{...token,phase:'start'});await p.evaluate(()=>{qa.s.epoch++;qa.update()});await frame(p);
  ok(!await present(p));eq((await calls(p)).at(-1),{type:'lineCheck',action:'cancel',epoch:token.epoch,ticket:token.ticket},'cancel uses original epoch');
  await state(p);await click(p,'lineCheck');token=await started(p);await send(p,{...token,phase:'start'});
  await p.evaluate(()=>{qa.profiles[0].revision++;qa.update()});await frame(p);ok(!await present(p),'revision invalidates draft');
  await click(p,'lineCheck');token=await started(p);await send(p,{...token,phase:'start'});
  await finish(p,token,[result(0,pass(51),pass(60))],0);
  await p.evaluate(()=>{qa.s.networkRecovery={generation:5,phase:'steady'};qa.update()});await frame(p);
  ok(!await present(p),'network change revokes a completed result');
  await click(p,'lineCheck');token=await started(p);await state(p,{hidden:true});ok(!await present(p),'hide closes');
  eq((await calls(p)).at(-1).action,'cancel');await state(p);
  await click(p,'lineCheck');token=await started(p);await state(p,{fullscreen:true});
  ok(!await present(p),'full-screen map revokes draft');eq((await calls(p)).at(-1).action,'cancel');await state(p);await page(p,'settings');
  await click(p,'lineCheck');ok(await present(p),'entry in Settings');await p.keyboard.press('Escape');ok(!await present(p));
  await page(p,'routes');
  for(const extra of [{tun:{active:true,phase:'running'}},{tun:{active:false,phase:'off'},changedProfile:true},{changedProfile:false,uncertain:true}]){
    await p.evaluate(x=>{Object.assign(qa.s,x);qa.update()},extra);await frame(p);await click(p,'lineCheck');ok(!await present(p));
  }
  await state(p,{lineCheck:false});ok(!await p.locator('.pm-line-entry').isVisible());
  await p.evaluate(()=>{qa.s.uncertain=false;qa.s.testing=true;qa.update()});await state(p);
  ok(!await p.locator('.pm-line-entry').isVisible(),'test-only environment excluded');
  eq(await changes(p),[]);eq(p.errors,[]);await p.close();
  await checkSeries(b);
  console.log('PASS line comparison '+checks+' assertions');
 }finally{await b.close()}
}
run().catch(err=>{console.error(err);process.exitCode=1});
