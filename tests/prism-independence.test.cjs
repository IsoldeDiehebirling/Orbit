'use strict';
// No Windows or public network calls. The host is a local message fixture.
const {launch,open,shot,click,assert}=require('./prism-host.cjs');
let checks=0;
const ok=(a,m)=>{assert.ok(a,m);checks++},eq=(a,b,m)=>{assert.deepEqual(a,b,m);checks++};
const frame=p=>p.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(()=>r()))));
const set=async(p,extra={})=>{await p.evaluate(extra=>{
  qa.s.network.dnsFilter='';qa.s.standby={enabled:false,phase:'off',transfers:0};
  qa.s.profiles[0].refresh={status:'retry',at:Date.now()-30000,failures:2,nextAt:Date.now()+1800000};
  qa.update();qa.send({type:'windowState',localCheck:true,appUpdates:true,hidden:false,compact:false,fullscreen:false,...extra});
},extra);await frame(p)};
const msg=async(p,data)=>{await p.evaluate(x=>qa.send(x),data);await frame(p)};
const calls=(p,action='inspectMigration')=>p.evaluate(act=>qa.calls.filter(m=>m.action===act),action);
const current=async p=>(await calls(p)).at(-1);
const read=async(p,sel='.pi-sum strong')=>p.locator(sel).innerText();
const ordinary={running:true,port:17897,listener:true,listenerKnown:true,stale:false,desktopOnly:false,
 proxyOn:true,pac:false,autoDetect:false,managed:false,vergeRunning:true,mihomoRunning:true,lease:'owned',
 owner:'orbit',systemPort:17897,clientCount:16,previousPort:7897,previousOwner:'verge',previousSource:'lease',
 previousCount:0,previousNew:-1,previousKept:-1,login:'own',loginVersion:'7.8.31',tun:false,upstreamCount:0,dnsPath:'other'};
const show=async(p,s={},canInspectApps=true)=>{
 await p.waitForFunction(()=>qa.calls.filter(m=>m.type==='independence').at(-1)?.ticket>0&&document.querySelector('.pm-inspector[aria-busy]'));
 const req=await current(p);
 eq(req,{type:'independence',action:'inspectMigration',ticket:req.ticket},'explicit migration check has no configuration or mutation');
 await msg(p,{type:'independenceResult',ticket:req.ticket,canInspectApps,state:{checkedAt:Date.now(),...ordinary,...s}});
 ok(await p.locator('.pm-inspector[open]').isVisible(),'inspection dialog visible');
};
const reload=async(p,s={},canInspectApps=true)=>{
 const last=(await current(p)).ticket;
 await p.locator('.pi-again').click();
 await p.waitForFunction(n=>qa.calls.filter(m=>m.type==='independence').at(-1)?.ticket>n,last);
 await show(p,s,canInspectApps);
};
const noOverflow=async(p,name)=>{
 const crop=await p.locator('.pm-inspector').evaluate(d=>{
  const b=d.getBoundingClientRect();
  const child=[...d.querySelectorAll('.pi-row,.pi-head,.pi-data,.pi-first,.pi-next,.pi-again,.pi-scroll,.pi-migration summary,.pi-check,.pi-port-guide')];
  return b.top>=0&&b.left>=0&&b.bottom<=innerHeight+.1&&b.right<=innerWidth+.1&&child.every(x=>x.scrollWidth<=x.clientWidth+1)&&d.scrollHeight<=d.clientHeight+1;
 });
 ok(crop,'fit '+name);
};
const askApps=async p=>{
 const initial=(await current(p)).ticket;
 const field=p.locator('.pi-app-open');
 ok(await field.isVisible(),'verified app request available');
 await field.focus();await p.keyboard.press('Enter');await frame(p);
 const req=(await calls(p,'applications')).at(-1);
 eq(req,{type:'independence',action:'applications',ticket:req.ticket,sourceTicket:initial},'no app names, endpoint or PID in request');
 ok(initial<req.ticket&&await field.isDisabled()&&await p.locator('.pi-again').isDisabled(),'one request per confirmation');
 return req.ticket;
};
const emitApps=(p,ticket,sourceAt,overrides={})=>msg(p,{type:'independenceAppsResult',ticket,state:{
 sourceAt,checkedAt:sourceAt+1200,total:18,omitted:1,rows:[
  {name:'Arc',count:10,newlySeen:1},{name:'Code',count:6,newlySeen:2},{name:'示例播放器',count:1,newlySeen:0}
 ],...overrides}});
async function associations(b){
 for(const [width,height,dark,lease] of [[1463,914,false,'owned'],[1120,700,true,'external'],[760,510,true,'owned'],[390,594,false,'owned']]){
  const p=await open(b,{width,height,dark,lease,freeze:true,write:true});
  await set(p);
  if(width===390)await p.emulateMedia({forcedColors:'active',reducedMotion:'reduce'});
  await msg(p,{type:'clientNavigate',page:'independence'});
  const sourceAt=Date.now(),details=lease==='owned'?{}:{lease,owner:'verge',systemPort:7897,previousSource:'current'};
  await show(p,{checkedAt:sourceAt,previousCount:14,...details});
  eq((await calls(p,'applications')).length,0,'ordinary check never requests app list');
  const app=await askApps(p);
  await emitApps(p,app+100,sourceAt);
  eq(await p.locator('.pi-app-name').count(),0,'late reply ignored');
  await emitApps(p,app,sourceAt);
  eq(await p.locator('.pi-app-name').allTextContents(),['Arc','Code','示例播放器'],'application grouping');
  ok((await read(p,'.pi-app-result')).includes('新见 2')&&(await read(p,'.pi-app-result')).includes('1 条未核实'),'counts');
  ok(await p.locator('.pi-app-open').evaluate(el=>el.getAttribute('aria-expanded')==='true'&&document.activeElement===el),'expanded focus');
  ok(await p.locator('.pi-apps').evaluate(el=>el.scrollWidth<=el.clientWidth+1&&el.parentNode.scrollWidth<=el.parentNode.clientWidth+1),'application panel fit');
  ok(await p.evaluate(()=>![localStorage,sessionStorage,qa.calls].some(v=>JSON.stringify(v).includes('示例播放器'))),'no storage or echo');
  await noOverflow(p,'app inspection '+width);
  await shot(p,'60-independence-apps-'+width);
  if(width===1463)await p.locator('.pi-app-open').click();
  else if(width===1120)await msg(p,{type:'windowState',hidden:true,localCheck:true,fullscreen:false,compact:false});
  else if(width===760){await p.evaluate(()=>{qa.s.epoch++;qa.update()});await frame(p)}
  else{await p.keyboard.press('Escape');await frame(p)}
  eq(await p.locator('.pi-app-name').count(),0,'cleared on collapse, hide, drift or dismissal');
  await emitApps(p,app,sourceAt);
  ok(!await p.evaluate(()=>document.documentElement.textContent.includes('示例播放器')),'old reply cannot repopulate');
  eq(p.errors,[],'inspection errors '+width);await p.close();
 }
 const p=await open(b,{freeze:true,write:true});
 await set(p);await click(p,'independence');
 let at=Date.now();
 await show(p,{checkedAt:at,previousCount:2,previousSource:'vergeDefault'});
 ok(!await p.locator('.pi-app-open').isVisible(),'known port alone cannot identify apps');
 await reload(p,{previousCount:2,previousSource:'observed'});
 ok(!await p.locator('.pi-app-open').isVisible(),'historical port cannot identify apps');
 await reload(p,{previousCount:2,previousOwner:'unknown'});
 ok(!await p.locator('.pi-app-open').isVisible(),'unverified listener');
 await reload(p,{previousCount:2},false);
 ok(!await p.locator('.pi-app-open').isVisible(),'native grant required even with verified counter');
 await reload(p,{previousCount:2,checkedAt:at});
 const cancelled=await askApps(p);
 await msg(p,{type:'independenceAppsResult',ticket:cancelled,error:'已取消查看。'});
 ok(!await p.locator('.pi-app-result').isVisible()&&(await read(p,'.pi-app-label')).includes('已取消'),'cancel leaves no names');
 const bad=await askApps(p);
 await emitApps(p,bad,at,{rows:[{name:'<img src=x/onerror=alert(1)>',count:17,newlySeen:0}]});
 eq(await p.locator('.pi-apps img,.pi-app-name').count(),0,'reject markup');
 ok((await read(p,'.pi-app-label')).includes('无法核实'),'no untrusted server text');
 await reload(p,{previousCount:2,checkedAt:at});
 const stale=await askApps(p);
 await emitApps(p,stale,at+10000);
 eq(await p.locator('.pi-app-name').count(),0,'source time mismatch');
 await reload(p,{previousCount:2,checkedAt:at});
 const hidden=await askApps(p);
 await msg(p,{type:'windowState',hidden:false,fullscreen:true,localCheck:true});
 await emitApps(p,hidden,at);
 eq(await p.locator('.pi-app-name').count(),0,'cancel on fullscreen');
 eq(p.errors,[],'app validation');await p.close();
}
async function dependencies(b){
 const p=await open(b,{width:390,height:594,dark:true,freeze:true,write:true});
 await set(p);await click(p,'independence');
 const now=Date.now(),unchanged={checkedAt:now,comparedAt:now-25000,previousCount:2,previousKept:2,previousNew:0};
 await show(p,unchanged);
 ok((await read(p)).includes('未发现新连接'),'unchanged connections can be retained without Orbit using them');
 ok((await read(p,'[data-field=upstream]')).includes('未见 TCP 连接'),'dedicated upstream status');
 await reload(p,{...unchanged,upstreamCount:1});
 ok((await read(p)).includes('星轨与另一代理端口有连接'),'a direct upstream socket overrides the old-socket hint');
 ok((await read(p,'[data-field=upstream]')).includes('1 条连接'),'upstream count independent of application count');
 eq(await read(p,'.pi-next'),'查看星轨连接','inspect Orbit connection');
 await noOverflow(p,'linked 390');await shot(p,'6710-upstream');
 await reload(p,{previousOwner:'missing',upstreamCount:-1});
 ok((await read(p)).includes('停止监听'),'missing rollback target is distinct from missing traffic');
 eq(await read(p,'.pi-next'),'迁移助手','review exit preference without restoring a dead listener');
 await reload(p,{previousCount:2,upstreamCount:3,dnsPath:'<img src=bad>'});
 ok((await read(p,'[data-field=upstream]')).includes('尚未核实'),'reject inconsistent host count');
 ok((await read(p,'[data-field=dns]')).includes('尚未核实')&&await p.locator('.pi-data img').count()===0,'unknown DNS evidence stays unknown');
 await reload(p,{dnsPath:'benchmark'});
 ok((await read(p,'[data-field=dns]')).includes('测试网段')&&(await read(p)).includes('DNS'),'potential virtual DNS address');
 await reload(p,{...unchanged,dnsPath:'loopback'});
 ok((await read(p)).includes('DNS')&&(await read(p,'[data-field=dns]')).includes('回环'),'loopback DNS outranks lingering connections');
 await noOverflow(p,'resolver 390');await shot(p,'6710-dns');
 eq(await read(p,'.pi-next'),'网络与规则','offer the DNS editor only for applied system DNS');
 await p.locator('.pi-next').click();await p.waitForSelector('#clientDns:visible');
 eq((await calls(p,'network')).length,0,'opening the DNS editor cannot change any settings');
 eq(p.errors,[],'upstream display');await p.close();
 const q=await open(b,{lease:'off',freeze:true,write:true});
 await set(q);await click(q,'independence');
 await show(q,{owner:'off',lease:'off',proxyOn:false,systemPort:0,previousPort:0,previousSource:'none'});
 ok((await read(q,'.pi-sum p')).includes('无需先开启其他代理'),'connect without starting another client');
 eq(await read(q,'.pi-next'),'回到概览','return to main connect button');
 eq(await q.locator('[data-field=upstream]').count(),0,'no old endpoint to compare');
 await q.locator('.pi-next').click();await frame(q);
 eq((await calls(q,'takeover')).length,0,'no implicit handoff');
 const last=(await current(q)).ticket;
 await q.evaluate(()=>{Object.assign(qa.s,{lease:'conflict',manualOff:true,archiveTicket:'c'.repeat(32)});qa.update()});
 await frame(q);await click(q,'independence');
 await q.waitForFunction(n=>qa.calls.filter(m=>m.type==='independence').at(-1)?.ticket>n,last);
 await show(q,{lease:'conflict',owner:'off',systemPort:0,proxyOn:false,previousPort:0,previousSource:'none'});
 ok((await read(q,'.pi-sum p')).includes('重新连接'),'explain the fresh confirmation path after manual disable');
 eq((await calls(q,'archiveProxy')).length,0,'inspection leaves previous lease untouched');
 eq(q.errors,[],'off state');await q.close();
}
async function migrationHints(b){
 const clean={verge:'disabled',watchdog:'disabled',git:'other',github:'missing',http:'missing',https:'other',all:'missing'};
 const conflict={verge:'enabled',watchdog:'enabled',git:'old',github:'old',http:'old',https:'old',all:'old'};
 for(const [width,height,dark] of [[1152,764,false],[390,594,true],[320,548,false]]){
  const p=await open(b,{width,height,dark,freeze:true,write:true});
  await set(p);
  eq((await calls(p)).length,0,'no settings scan at launch');
  await msg(p,{type:'clientNavigate',page:'independence'});
  await show(p,{migration:conflict});
  const panel=p.locator('.pi-migration');
  ok(await panel.evaluate(d=>d.open),'review items are visible first');
  eq(await read(p,'.pi-check-status'),'5 项需核对','findings by setting');
  ok((await read(p,'.pi-sum p')).includes('7897'),'old app ports visible in summary');
  ok((await read(p,'.pi-sum p')).includes('GitHub 专用代理'),'specific setting takes priority');
  eq(await panel.locator('.pi-check').evaluateAll(els=>els.slice(0,3).map(e=>e.dataset.check)),
    ['github','git','env'],'separate URL, Git-wide and environment hints');
  ok((await read(p,'[data-check=github]')).includes('可能覆盖全局代理'),'explain GitHub override without asserting actual use');
  ok((await read(p,'.pi-port-guide')).includes('17897'),'live listener shown only for reference');
  ok((await read(p,'[data-check=watchdog]')).includes('任务计划程序'),'watchdog remediation');
  const names=await read(p,'[data-check=env]');
  ok(['HTTP_PROXY','HTTPS_PROXY','ALL_PROXY'].every(s=>names.includes(s)),'which variable needs review');
  await noOverflow(p,'migration conflicts '+width);
  await shot(p,'68-migration-'+width);
  if(width===320)await p.emulateMedia({forcedColors:'active',reducedMotion:'reduce'});
  await p.locator('.pi-migration summary').focus();
  ok(await p.locator('.pi-migration summary').evaluate(el=>document.activeElement===el&&getComputedStyle(el).outlineWidth!=='0px'),'visible keyboard focus');
  if(width===320)await noOverflow(p,'forced colors and reduced motion');
  await p.keyboard.press('Enter');
  ok(await panel.evaluate(d=>!d.open),'keyboard disclosure');
  eq((await calls(p)).length,1,'details do not reread settings');
  await reload(p,{migration:clean});
  eq(await read(p,'.pi-check-status'),'未发现冲突','disabled tasks are benign');
  ok(await panel.evaluate(d=>!d.open),'clean details collapse');
  await p.locator('.pi-migration summary').click();
  eq(await read(p,'[data-check=watchdog] b'),'已停用','disabled task distinct from missing task');
  await noOverflow(p,'clean migration '+width);
  if(width===390){
   await reload(p,{migration:{...clean,verge:'missing',watchdog:'https://never.example/private',github:'<script>',all:'unknown'}});
   eq(await read(p,'.pi-check-status'),'3 项未核实','incomplete settings not shown as clear');
   await p.locator('.pi-migration summary').click();
   eq(await read(p,'[data-check=verge] b'),'未发现','absent task distinct from disabled task');
   ok(!(await read(p,'.pm-inspector')).includes('never.example'),'unrecognized values hidden');
   eq(await panel.locator('.pi-port-guide').count(),0,'incomplete settings do not warrant proxy advice');
   await reload(p,{migration:{...clean,github:'old'},port:22334,systemPort:22334});
   eq(await read(p,'.pi-check-status'),'1 项需核对','GitHub-only conflict with another global proxy');
   ok((await read(p,'.pi-sum p')).includes('GitHub 专用代理')&&(await read(p,'.pi-port-guide')).includes('22334'),'website works but Git may not use system proxy');
   eq(await panel.locator('.pi-check').first().getAttribute('data-check'),'github','specific setting first');
   await noOverflow(p,'GitHub-only hint');await shot(p,'69-github-proxy');
   await reload(p,{migration:{...clean,git:'old',https:'old',github:'other'}});
   ok((await read(p,'.pi-sum p')).startsWith('Git 全局代理'),'global hint when GitHub is not pointing at old port');
   eq(await panel.locator('.pi-check').first().getAttribute('data-check'),'git','action first');
   await reload(p,{migration:{...clean,https:'old'}});
   ok((await read(p,'.pi-sum p')).startsWith('代理环境变量'),'env alone is not a Git finding');
   const env=await read(p,'[data-check=env]');
   ok(env.includes('HTTPS_PROXY')&&!env.includes('HTTP_PROXY')&&!env.includes('ALL_PROXY'),'show only matching variable');
   await reload(p,{migration:{...clean,github:'old'},listenerKnown:false});
   eq(await panel.locator('.pi-port-guide').count(),0,'unverified listener not recommended');
   await reload(p,{migration:{...clean,git:'old'},port:7897,systemPort:7897,previousPort:0});
   eq(await read(p,'.pi-check-status'),'未发现冲突','Orbit using 7897 is not a conflict');
   eq(await panel.locator('.pi-port-guide').count(),0,'no suggestion to edit same port');
   await reload(p,{migration:{...clean,watchdog:'enabled'}});
   ok((await read(p,'.pi-sum p')).includes('自动启动'),'watchdog-only risk explained');
   await reload(p,{migration:conflict,upstreamCount:1,previousCount:2});
   eq(await read(p),'星轨与另一代理端口有连接','observed dependency takes precedence');
   await reload(p,{migration:conflict,stale:true});
   eq(await panel.count(),0,'stale migration details discarded');
  }
  await p.locator('.pi-close').click();
  eq(await panel.count(),0,'dismissed check discards settings hints');
  eq(await p.evaluate(()=>qa.calls.filter(x=>x.type==='independence'&&x.action!=='inspectMigration').length),0,'only anonymous settings requests');
  eq(p.errors,[],'migration errors '+width);
  await p.close();
 }
}
async function run(){
 const b=await launch();
 try{
  const p=await open(b,{freeze:true,write:true,details:true,transports:true});
  ok(!await p.locator('.pm-inspect-entry').isVisible(),'unsupported host');
  await set(p);ok(await p.locator('.pm-inspect-entry').isVisible(),'real window only');
  eq((await calls(p)).length,0,'no background inspection');
  await shot(p,'51-home');
  ok((await read(p,'.pm-source')).includes('REALITY'),'selected transport shown');
  await click(p,'quick');await p.fill('.pm-command','美国 03 ws');
  eq(await p.locator('.pm-keymatch').count(),1,'distinguish identical names by transport');
  ok((await read(p,'.pm-keymatch')).includes('WebSocket'),'transport shown on results');
  await shot(p,'51-search');await p.keyboard.press('Escape');await frame(p);
  await click(p,'independence');
  const first=await current(p);ok(first.ticket>0,'valid ticket');
  await msg(p,{type:'independenceResult',ticket:first.ticket+1,state:{...ordinary}});
  ok((await read(p)).includes('正在检查'),'out of order answer ignored');
  await show(p);eq(await read(p),'系统代理已由星轨接管','ownership');
  ok((await read(p,'[data-field=dns]')).includes('未见回环'),'no DNS risk signal does not imply internet reachability');
  await noOverflow(p,'normal');await shot(p,'51-check');
  const now=Date.now();
  await reload(p,{previousCount:3,previousKept:2,previousNew:1,checkedAt:now,comparedAt:now-64000});
  ok((await read(p)).includes('部分连接'),'lingering');
  ok((await read(p,'.pi-sum p')).includes('新发现 1 条'),'identify newly observed app sockets separately');
  ok((await read(p,'[data-field=previous]')).includes('延续 2，新见 1'),'new vs existing');
  await shot(p,'51-compare');
  await reload(p,{owner:'verge',systemPort:7897,lease:'external',previousSource:'current',previousCount:19,login:'old',loginVersion:'5.0.1'});
  ok((await read(p)).includes('Clash Verge'),'external owner');
  ok((await read(p,'[data-field=login]')).includes('旧版 5.0.1'),'login version');
  await shot(p,'51-verge');
  await reload(p,{autoDetect:true,owner:'auto'});
  ok((await read(p)).includes('使用自动配置'),'auto');
  await reload(p,{lease:'conflict',loginVersion:'<img src=x onerror=bad()>'});
  ok((await read(p)).includes('变化'),'lease drift');eq(await p.locator('.pi-data img').count(),0,'no markup');
  await reload(p,{listener:false,listenerKnown:true});ok((await read(p)).includes('端口未就绪'),'lost listener');
  await reload(p,{stale:true});ok((await read(p)).includes('已变化'),'stale');
  await reload(p);await p.evaluate(()=>{qa.s.epoch++;qa.update()});await frame(p);
  ok((await read(p)).includes('已变化'),'live session revision');
  await p.keyboard.press('Escape');await frame(p);
  ok(!await p.locator('.pm-inspector').isVisible(),'dismissed');
  ok(await p.evaluate(()=>document.activeElement.matches('.pm-inspect-entry')),'focus restored');
  eq(await p.locator('.pi-row').count(),0,'dismissal clears results');
  eq(await p.evaluate(()=>qa.calls.filter(m=>['takeover','restore','recover','network','login','start','stop','proxyRescue'].includes(m.action)).length),0,'check is read only');
  await click(p,'extras');await p.locator('.pm-menu [data-act=independence]').click();await frame(p);
  await msg(p,{type:'windowState',hidden:true,compact:false,localCheck:true,appUpdates:true});
  ok(!await p.locator('.pm-inspector').isVisible(),'closed when hidden');
  await set(p);
  await click(p,'subs');
  ok((await read(p,'.pm-refresh')).includes('连续 2 次更新失败'),'retry');
  await shot(p,'51-refresh');
  await p.evaluate(()=>{Object.assign(qa.s.profiles[0],{review:true,refresh:{status:'review',at:Date.now(),nextAt:0}});qa.update()});await frame(p);
  ok((await read(p,'.pm-refresh')).includes('手动检查'),'needs review');
  await p.evaluate(()=>{Object.assign(qa.s.profiles[0],{review:false,refresh:{status:'unchanged',at:Date.now(),nextAt:Date.now()+43200000}});qa.update()});await frame(p);
  ok((await read(p,'.pm-refresh')).includes('内容未变'),'same content');
  await click(p,'settings');
  await p.locator('.pm-screen [data-act=independence]').scrollIntoViewIfNeeded();
  await shot(p,'51-settings');
  await p.locator('.pm-screen [data-act=independence]').click();
  await p.waitForFunction(()=>document.querySelector('.pm-inspector[aria-busy]')&&qa.calls.filter(m=>m.type==='independence').length>=9);
  await msg(p,{type:'independenceResult',ticket:(await current(p)).ticket,error:'https://never.example/key',state:ordinary});
  ok(!(await read(p,'.pm-inspector')).includes('never.example'),'only fixed error text');
  await p.locator('.pi-close').click();
  await click(p,'editNetwork');
  await p.locator('#dnsFilterPanel summary').click();
  await p.locator('#clientDnsFilter').fill('+.example.net\nprinter.lan 192.168.1.20');
  ok((await read(p,'#dnsFilterCount')).includes('2 条 · 未生效'),'system DNS');
  await p.selectOption('#clientDns','cloudflare');
  eq(await read(p,'#dnsFilterCount'),'2 条','encrypted DNS');
  eq((await calls(p,'preview')).filter(v=>v.type==='dnsPreview').length,0,'no automatic DNS read');
  await p.click('#dnsPreview');
  const dnsRequest=(await calls(p,'preview')).at(-1);
  eq(dnsRequest,{type:'dnsPreview',action:'preview',ticket:dnsRequest.ticket,confirmed:true},'fixed DNS preview');
  const preview={patterns:['time.*.com','+.example.net','*.media.example.org'],total:5,skipped:1,duplicates:1,status:'ok'};
  await msg(p,{type:'dnsPreviewResult',ticket:dnsRequest.ticket+1,state:preview});
  ok(!await p.locator('#dnsMerge').isVisible(),'reject stale DNS preview');
  await msg(p,{type:'dnsPreviewResult',ticket:dnsRequest.ticket,state:preview});
  ok((await read(p,'#dnsReport')).includes('可合并 3 条'),'DNS visibility');
  eq(await p.locator('#clientDnsFilter').inputValue(),'+.example.net\nprinter.lan 192.168.1.20','preview does not alter draft');
  await p.locator('#dnsPatterns').scrollIntoViewIfNeeded();await shot(p,'51-dns');
  await p.click('#dnsMerge');
  eq(await p.locator('#clientDnsFilter').inputValue(),'+.example.net\nprinter.lan 192.168.1.20\ntime.*.com\n*.media.example.org','merge preserves and deduplicates');
  eq((await calls(p,'network')).length,0,'merge does not save');
  ok(!await p.locator('#dnsMerge').isVisible(),'cleared review');
  await p.click('#clAccept');await frame(p);
  const saved=(await calls(p,'network')).at(-1);
  eq(saved.dnsFilter,'+.example.net\nprinter.lan 192.168.1.20\ntime.*.com\n*.media.example.org','saved via existing network command');
  eq(saved.dns,'cloudflare','encrypted selection');
  eq(p.errors,[],'host errors');await p.close();
  for(const [width,height,dark,name] of [[1152,712,true,'51-night'],[790,540,false,'51-small'],[768,470,true,'51-mini-check']]){
    const q=await open(b,{width,height,dark,freeze:true,write:true});
    await set(q);await click(q,'independence');await show(q,{previousCount:3,previousNew:0,previousKept:3,comparedAt:Date.now()-23000});
    await noOverflow(q,name);await shot(q,name);
    await q.locator('.pi-next').click();await frame(q);
    ok(!await q.locator('.pm-inspector').isVisible(),'next closes');
    ok(await q.locator('#connectionsPage').isVisible(),'connections page');
    eq(q.errors,[],'errors '+name);await q.close();
  }
  const r=await open(b,{freeze:true,write:true});await set(r);await click(r,'settings');
  await click(r,'standby');await r.locator('#standbyDialog').waitFor({state:'visible'});
  ok(await r.locator('#standbyDialog').isVisible(),'standby shortcut');eq(r.errors,[],'standby errors');
  await r.close();
  const idle=await open(b,{freeze:true,write:true,state:'idle'});
  await set(idle);
  await msg(idle,{type:'clientNavigate',page:'independence'});
  await idle.locator('.pm-inspector[open]').waitFor();
  await show(idle,{running:false,port:0,listener:false,lease:'off',owner:'off',systemPort:0});
  ok((await read(idle)).includes('尚未启动'),'tray inspection before start');
  await idle.locator('.pi-close').click();
  await msg(idle,{type:'clientNavigate',page:'startCore'});
  await idle.locator('#clientDialog[open]').waitFor();
  eq((await calls(idle,'start')).length,0,'tray only prompts');
  eq(await read(idle,'#clAccept'),'启动内核','tray start');
  await idle.evaluate(()=>{qa.s.profiles[0].revision++;qa.update()});await frame(idle);
  await idle.locator('#clAccept').click();
  eq((await calls(idle,'start')).length,0,'revision change blocks start');
  await idle.locator('#clCancel').click();
  await msg(idle,{type:'clientNavigate',page:'startCore'});
  await idle.locator('#clAccept').click();await frame(idle);
  const started=await calls(idle,'start');
  eq(started.length,1,'single confirmed start');
  eq(started[0].revision,114,'pinned revision');
  eq((await calls(idle,'takeover')).length,0,'tray start never takes over');
  eq(idle.errors,[],'tray errors');await idle.close();
  for(const state of ['live','empty']){
   const migration=await open(b,{freeze:true,write:true,state});
   await click(migration,'subs');await click(migration,'verge');await frame(migration);
   ok(await migration.locator('#transferVergeDialog[open]').isVisible(),'Verge transfer shortcut '+state);
   eq((await calls(migration,'scanVerge')).length,0,'migration waits for user action');
   await migration.keyboard.press('Escape');await frame(migration);
   eq(migration.errors,[],'migration errors');await migration.close();
  }
  await migrationHints(b);
  await dependencies(b);
  await associations(b);
  console.log('PASS independence, subscription, DNS and standby UI',checks,'checks');
 }finally{await b.close()}
}
run().catch(e=>{console.error(e);process.exitCode=1});

