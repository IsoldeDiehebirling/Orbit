'use strict';
// Entirely isolated: the host is a synthetic JS bridge and all requests are fulfilled from local files.
const {launch,open,click,connectionOption,qa,assert,fs,path}=require('./prism-host.cjs');
const shots=process.argv.includes('--shots'),out=path.resolve(qa,'../qa-center53');
let checks=0;
const ok=(v,k)=>{assert.ok(v,k);checks++},eq=(a,b,k)=>{assert.deepEqual(a,b,k);checks++};
const frame=p=>p.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(()=>r()))));
const flags={type:'windowState',compact:false,hidden:false,fullscreen:false,center:true,localDns:true,lineCheck:true,localCheck:true,appUpdates:true,storage:true};
const event=async(p,data)=>{await p.evaluate(data=>qa.send(data),data);await frame(p)};
const set=async(p,data,init=false)=>{
  await p.evaluate(({data,init})=>{
    if(init)Object.assign(qa.s,{lease:'external',mode:'rule',takeoverKey:'a'.repeat(32),trial:{phase:'idle',active:false,canStart:true},
      standby:{enabled:false,phase:'off',transfers:0},networkRecovery:{generation:1,phase:'ready',updatedAt:Date.now()}});
    Object.assign(qa.s,data);qa.update();
  },{data,init});
  if(init)await event(p,flags);else await frame(p);
};
const find=(p,k)=>p.locator('#pmCenter [data-key="'+k+'"]');
const calls=(p,action)=>p.evaluate(x=>qa.calls.filter(m=>m.action===x),action);
const last=async(p,a)=>(await calls(p,a)).at(-1);
const ready=async(p,extra={})=>{
  await p.waitForFunction(()=>!!document.querySelector('#pmCenter[open][aria-busy]')&&qa.calls.some(m=>m.type==='independence'&&m.action==='inspect'));
  const request=await last(p,'inspect');
  eq(request.type,'independence','local request type');
  await p.evaluate(({ticket,extra})=>{
    const s=qa.s,owned=s.lease==='owned',off=s.lease==='off';
    const state={checkedAt:Date.now(),running:s.running,port:s.port,listener:s.running,listenerKnown:s.running,lease:s.lease,stale:false,desktopOnly:false,
      proxyOn:!off,managed:false,autoDetect:false,pac:false,owner:owned?'orbit':off?'off':'verge',systemPort:owned?s.port:off?0:7897,
      tun:!!s.tun?.active,login:'own',loginVersion:'7.8.32',vergeRunning:true,mihomoRunning:true,previousOwner:'verge',clientCount:6,
      previousPort:7897,previousSource:owned?'lease':'current',previousCount:12,previousNew:0,previousKept:12,...extra};
    qa.send({type:'independenceResult',ticket,state});
  },{ticket:request.ticket,extra});
  await frame(p);ok(await p.locator('#pmCenter[open]').isVisible(),'sheet still open');
};
const start=async(p,state={})=>{await connectionOption(p,'.pm-center-entry');await ready(p,state)};
const pic=async(p,n,full=false)=>{
  if(!shots)return;
  fs.mkdirSync(out,{recursive:true});await p.waitForTimeout(255);
  const opt={path:path.join(out,n+'.png'),animations:'disabled'};
  if(full)await p.screenshot(opt);else await p.locator('#pmCenter').screenshot(opt);
};
const tab=(p,key)=>p.locator('#xcTab-'+key).click();
const body=p=>p.locator('#xcBody').innerText();
const fit=async(p,label)=>{
  const bad=await p.locator('#pmCenter').evaluate(d=>{
    const r=d.getBoundingClientRect(),errors=[];
    if(r.top<0||r.left<0||r.bottom>innerHeight+.5||r.right>innerWidth+.5||d.scrollHeight>d.clientHeight+1)errors.push('viewport');
    for(const e of d.querySelectorAll('.xc-head,.xc-foot,.xc-scroll,.xc-preferences,.xc-stat,.xc-button,.xc-row,.xc-time,.xc-tab,.xc-row-copy,.xc-intro,.xc-textbutton,.xc-grouphead,.xc-plan,.xc-plan-item')){
      if(e.scrollWidth>e.clientWidth+2)errors.push(e.className+' '+e.scrollWidth+'>'+e.clientWidth);
    }
    return errors;
  });
  eq(bad,[],'fits '+label+' '+bad);
};
const active=(minute=10)=>({phase:'running',ticket:'b'.repeat(32),active:true,minutes:minute,remainingMs:minute*42000,canKeep:true,canEnd:true});
const end=async p=>{eq(p.errors,[],'no errors or outside traffic');await p.close()};

async function overview(b,dark){
  const p=await open(b,{width:1463,height:914,dark,freeze:true});
  const file=key=>pic(p,key+(dark?'-dark':''));
  ok(await p.locator('.pm-center-entry').evaluate(el=>el.hidden),'unadvertised feature hidden');
  await set(p,{},true);
  await pic(p,dark?'home-dark':'home',true);
  eq(await p.locator('.pm-center-entry').getAttribute('aria-haspopup'),'dialog','overview entry');
  await start(p);
  await fit(p,'transfer');await file('transfer');
  await pic(p,dark?'overview-dark':'overview',true);
  ok((await body(p)).includes('Clash Verge'),'current owner');
  eq(await find(p,'minutes10').getAttribute('aria-pressed'),'true','start at ten minutes');
  eq(await p.locator('.xc-stat').count(),4,'four observations');
  eq((await calls(p,'inspectHandoff')).length,1,'request local evidence');
  ok(await find(p,'trialStart').isEnabled(),'supported trial');
  ok(await find(p,'switch').isEnabled(),'formal switch available');
  const inspect=await last(p,'inspect');
  await event(p,{type:'independenceResult',ticket:inspect.ticket-1,state:{owner:'off',checkedAt:Date.now()}});
  ok((await body(p)).includes('Clash Verge'),'stale response ignored');
  await p.locator('#xcTab-transfer').focus();await p.keyboard.press('ArrowRight');
  eq(await p.locator('#pmCenter').getAttribute('data-section'),'diagnostics','right key opens diagnostics');
  eq(await p.locator('.xc-results .xc-row').count(),12,'12 checks');
  eq(await p.locator('.xc-results').count(),3,'3 diagnostic groups');
  await fit(p,'diagnostics');await file('diagnostics');
  await find(p,'issuesOnly').click();await file('recommendations');
  eq(await p.locator('.xc-row').count(),1,'filter shows just one incompatible profile');
  eq(await p.locator('.xc-row').getAttribute('data-check'),'profile','jump directly to actionable issue');
  await find(p,'issuesOnly').click();
  eq(await p.locator('.xc-results .xc-row').count(),12,'all observations recover');
  await p.locator('#xcTab-diagnostics').focus();
  await p.keyboard.press('End');
  eq(await p.locator('#pmCenter').getAttribute('data-section'),'repair','end key opens repair');
  eq(await find(p,'restore').innerText(),'重新检查','no reset without ownership');
  eq(await p.locator('.xc-plan').getAttribute('data-plan'),'inspect','external proxy is read-only');
  ok((await p.locator('.xc-plan').innerText()).includes('Clash Verge'),'known proxy is named in the preview');
  await fit(p,'repair');await file('repair');
  await p.keyboard.press('Home');
  eq(await p.locator('#pmCenter').getAttribute('data-section'),'transfer','home opens migration');
  const actions=await p.evaluate(()=>qa.calls.filter(m=>['takeover','trialStart','trialKeep','trialEnd','restore','recover','probe','tun','clear','pick','start','checkRuleHttps','mode'].includes(m.action)));
  eq(actions,[],'opening panels only inspects, no changes or online requests');
  await find(p,'minutes30').click();await find(p,'trialStart').click();
  const req=await last(p,'trialStart');
  eq(req,{type:'client',action:'trialStart',requestId:req.requestId,epoch:1,confirmed:true,minutes:30,previous:'[高级] 美国 03',mode:'rule',lease:'external',takeoverKey:'a'.repeat(32)},'native trial request has no extra fields');
  ok((await body(p)).includes('正在准备'),'waiting for native approval');
  await event(p,{type:'clientResult',action:'trialStart',requestId:req.requestId-1,ok:true});
  ok(await find(p,'cancelStart').isVisible(),'old client receipt has no authority');
  await find(p,'cancelStart').click();
  eq((await last(p,'cancelTakeover')).requestId,req.requestId,'cancels only own check');
  ok(await find(p,'cancelStart').isDisabled(),'no duplicate cancel');
  await event(p,{type:'clientResult',action:'trialStart',requestId:req.requestId,ok:false,message:'已取消'});
  ok(await find(p,'trialStart').isEnabled(),'recovered from user cancellation');
  await find(p,'minutes60').click();await find(p,'trialStart').click();
  const actual=await last(p,'trialStart');
  eq(actual.minutes,60,'one hour');ok(actual.requestId!==req.requestId,'unique request');
  await set(p,{lease:'owned',trial:active(60),takeoverKey:''});
  await event(p,{type:'clientResult',action:'trialStart',requestId:actual.requestId,ok:true,message:'试运行已开始。'});
  await ready(p);
  ok((await body(p)).includes('正在试运行'),'active trial status');
  ok(/^4[12]:/.test(await p.locator('.xc-counter').innerText()),'remaining time');
  ok((await p.locator('.pm-center-entry').textContent()).includes('试运行'),'overview timer');
  await fit(p,'active');await file('active');
  await find(p,'trialKeep').click();
  const keep=await last(p,'trialKeep');
  eq(keep,{type:'client',action:'trialKeep',epoch:1,requestId:keep.requestId,confirmed:true,ticket:'b'.repeat(32)},'keep bound to original trial');
  await event(p,{type:'clientResult',action:'trialKeep',requestId:keep.requestId,ok:false,message:'已取消'});
  await p.keyboard.press('Escape');ok(!await p.locator('#pmCenter').isVisible(),'escape closes');
  eq((await calls(p,'trialEnd')).length,0,'closing the panel keeps a live trial');
  await pic(p,dark?'running-dark':'running',true);
  ok(await p.locator('.pm-segments [data-mode="1"]').isDisabled(),'trial mode is stable');
  await connectionOption(p,'.pm-system .pm-switch');await ready(p);
  ok(await find(p,'trialEnd').isVisible(),'system proxy control brings up live trial');
  await find(p,'trialEnd').click();const stop=await last(p,'trialEnd');
  eq(stop.ticket,'b'.repeat(32),'restore limited to live ticket');
  await set(p,{trial:{...active(),phase:'review',message:'无法核对原代理进程，请先检查当前代理。'}});
  await event(p,{type:'clientResult',action:'trialEnd',requestId:stop.requestId,ok:false,message:'原代理进程已变化。'});
  ok((await body(p)).includes('需要核对原代理'),'changed origin review');
  eq(await find(p,'trialEnd').innerText(),'重试恢复','no claim of successful rollback');
  await file('review');await tab(p,'repair');
  eq(await p.locator('.xc-plan').getAttribute('data-plan'),'trial','preview reflects trial scope');
  eq(await find(p,'restore').innerText(),'结束试运行并恢复','trial-specific recovery');await file('repair-live');
  await p.keyboard.press('Escape');await end(p);
}

async function proof(b){
  const p=await open(b,{width:1090,height:684,freeze:true});
  await set(p,{},true);await start(p,{owner:'missing',previousOwner:'missing'});
  ok(!await find(p,'trialStart').isVisible()||await find(p,'trialStart').isDisabled(),'do not offer a trial if old listener is missing');
  ok((await body(p)).includes('原代理'),'explains reachability');
  await tab(p,'repair');
  eq(await p.locator('.xc-plan').getAttribute('data-plan'),'external','missing external listener is highlighted');
  eq(await find(p,'restore').innerText(),'重新检查','external owner cannot be overwritten');
  await tab(p,'diagnostics');
  eq(await p.locator('[data-check=proxy]').getAttribute('data-tone'),'bad','missing listener is actionable');
  await find(p,'dns').click();
  const probe=await last(p,'probe');
  eq(probe,{type:'localDns',action:'probe',epoch:1,requestId:probe.requestId},'DNS uses host-fixed target');
  await event(p,{...probe,type:'localDnsResult',phase:'running'});
  await event(p,{...probe,type:'localDnsResult',phase:'done',epoch:4,ok:true,message:'错误的旧响应'});
  ok(!(await p.locator('#pmCenter').innerText()).includes('错误的旧响应'),'ignore stale DNS response');
  const receipt=(r)=>p.evaluate(req=>qa.send({...req,type:'localDnsResult',phase:'done',ok:true,checkedAt:Date.now(),elapsedMs:32,message:'固定目标解析成功'}),r);
  await receipt(probe);
  ok((await p.locator('[data-check=dns]').innerText()).includes('32 ms'),'DNS evidence shown');
  await pic(p,'dns');
  await p.evaluate(()=>qa.tick(65000));await p.waitForTimeout(570);
  ok(!(await p.locator('[data-check=dns]').innerText()).includes('32 ms'),'stale DNS evidence discarded');
  ok(!(await p.locator('#pmCenter').innerText()).includes('固定目标解析成功'),'stale DNS receipt also withdrawn');
  await tab(p,'transfer');
  ok(await find(p,'trialStart').isDisabled()&&await find(p,'switch').isDisabled(),'stale evidence disables switching');
  await p.locator('[aria-label="重新检查"]').click();await ready(p);
  await tab(p,'diagnostics');await find(p,'dns').click();
  const second=await last(p,'probe');await find(p,'cancelDns').click();
  eq((await last(p,'cancel')).requestId,second.requestId,'operation-specific DNS cancellation');
  await receipt(second);ok(!(await p.locator('[data-check=dns]').innerText()).includes('32 ms'),'ignored late DNS result');
  await find(p,'dns').click();const third=await last(p,'probe');
  await set(p,{networkRecovery:{generation:2,phase:'changed'},busy:true});
  eq((await last(p,'cancel')).requestId,third.requestId,'network change cancels probe');
  await set(p,{busy:false});await ready(p);
  await receipt(third);
  ok(!(await p.locator('[data-check=dns]').innerText()).includes('32 ms'),'post-network stale response discarded');
  await tab(p,'repair');await find(p,'clearDns').click();
  const clear=await last(p,'clear');
  eq(clear,{type:'localDns',action:'clear',requestId:clear.requestId,epoch:1},'flush limited to native resolver');
  await event(p,{...clear,type:'localDnsResult',phase:'cancel',message:'已取消'});
  ok(await find(p,'clearDns').isEnabled(),'can retry after declining DNS clear');
  await tab(p,'diagnostics');await find(p,'dns').click();
  const failed=await last(p,'probe');
  await p.evaluate(req=>qa.send({...req,type:'localDnsResult',phase:'done',ok:false,checkedAt:Date.now(),message:'解析未通过'}),failed);
  await frame(p);await tab(p,'repair');
  eq(await p.locator('.xc-plan').getAttribute('data-plan'),'dns','failed DNS probe offers cache-only repair');
  eq((await calls(p,'clear')).length,1,'failed probe never triggers a clear');
  await find(p,'restore').click();
  const fix=await last(p,'clear');
  eq(fix,{type:'localDns',action:'clear',requestId:fix.requestId,epoch:1},'repair calls native confirmation');
  ok(fix.requestId!==clear.requestId,'repair requests use fresh IDs');
  await event(p,{...fix,type:'localDnsResult',phase:'cancel',message:'已取消'});
  await tab(p,'diagnostics');await find(p,'dns').click();
  const expiring=await last(p,'probe');
  await p.evaluate(req=>qa.send({...req,type:'localDnsResult',phase:'done',ok:false,checkedAt:Date.now(),message:'解析未通过'}),expiring);
  await frame(p);await tab(p,'repair');await p.evaluate(()=>qa.tick(61000));await p.waitForTimeout(610);
  eq(await find(p,'restore').innerText(),'重新检查','expired samples withdraw DNS repair');
  await set(p,{tun:{phase:'active',active:true,trialBusy:false}});
  ok(await find(p,'clearDns').isDisabled(),'TUN blocks DNS changes');
  eq(await find(p,'restore').innerText(),'关闭星轨 TUN','no implied global reset');
  eq(await p.locator('.xc-plan').getAttribute('data-plan'),'tun','preview lists virtual adapter scope');
  await find(p,'restore').click();const tun=await last(p,'tun');
  eq(tun,{type:'client',action:'tun',requestId:tun.requestId,epoch:1,id:'qa0',previous:'[高级] 美国 03',mode:'rule',confirmed:true,enable:false},'only asks to disable the active TUN');
  await event(p,{type:'clientResult',action:'tun',requestId:tun.requestId,ok:false,message:'已取消'});
  await set(p,{tun:{phase:'off',active:false},lease:'conflict',archiveTicket:''});
  eq(await find(p,'restore').innerText(),'核对冲突','conflict is read only');
  eq(await p.locator('.xc-plan').getAttribute('data-plan'),'conflict','no blind archive');
  await set(p,{archiveTicket:'c'.repeat(32)});
  eq(await p.locator('.xc-plan').getAttribute('data-plan'),'archive','archive review keeps current proxy');
  eq((await calls(p,'archiveProxy')).length,0,'archive preview cannot alter the records');
  await set(p,{lease:'external',archiveTicket:'',tun:{phase:'attention',active:false}});
  ok((await body(p)).includes('需要核对网卡状态'),'unverified cleanup is never green');
  eq((await calls(p,'restore')).length,0,'never restored another program');
  await event(p,{...flags,hidden:true});ok(!await p.locator('#pmCenter').isVisible(),'hidden app dismisses dialog');
  await event(p,flags);await set(p,{lease:'external',trial:{phase:'idle',canStart:true}});
  await start(p);ok(await find(p,'switch').isDisabled(),'unresolved adapter blocks takeover');
  await p.keyboard.press('Escape');await set(p,{tun:{phase:'off',active:false}});
  await start(p,{listener:false,listenerKnown:true});await tab(p,'repair');
  eq(await p.locator('.xc-plan').getAttribute('data-plan'),'listener','missing local listener is distinct from an external port');
  await p.keyboard.press('Escape');
  await start(p,{managed:true});ok(await find(p,'switch').isDisabled(),'managed mode prevents switching');
  await p.keyboard.press('Escape');await start(p);await find(p,'switch').click();
  ok(await p.locator('#clientDialog[open]').isVisible(),'formal switch opens original confirmation');
  eq((await calls(p,'takeover')).length,0,'has not switched');await p.keyboard.press('Escape');
  await event(p,{type:'clientNavigate',page:'repair'});await ready(p);
  eq(await p.locator('#pmCenter').getAttribute('data-section'),'repair','tray opens repair');
  await p.keyboard.press('Escape');await event(p,{type:'clientNavigate',page:'center'});await ready(p);
  eq(await p.locator('#pmCenter').getAttribute('data-section'),'transfer','tray opens transfer');
  await find(p,'trialStart').click();const req=await last(p,'trialStart');
  eq(req.minutes,10,'default ten minute request');
  await p.keyboard.press('Escape');
  eq((await last(p,'cancelTakeover')).requestId,req.requestId,'closing pending check cancels');
  await event(p,{type:'clientResult',action:'trialStart',requestId:req.requestId,ok:false,message:'已取消检查'});
  await click(p,'advanced');await p.locator('#ppCenter').click();await ready(p);
  ok(await p.locator('#pmCenter').isVisible(),'professional shortcut');
  await event(p,{...flags,fullscreen:true});ok(!await p.locator('#pmCenter').isVisible(),'fullscreen hides sheet');
  await event(p,flags);await set(p,{parallel:true});ok(await p.locator('.pm-center-entry').evaluate(el=>el.hidden),'secondary window has no access');
  await end(p);
}

async function layout(b){
  const p=await open(b,{width:1120,height:700,dark:true,freeze:true});
  await set(p,{lease:'off'},true);await start(p);
  ok(await find(p,'trialStart').isEnabled(),'trial when system proxy was off');
  for(const [width,height] of [[1100,657],[920,600],[760,510],[680,495],[525,460],[390,640],[340,480]]){
    await p.setViewportSize({width,height});
    await frame(p);
    for(const key of ['transfer','diagnostics','repair']){
      await tab(p,key);await fit(p,key+width);
      if(width===760||width===390)await pic(p,key+'-'+width);
    }
  }
  await p.setViewportSize({width:952,height:656});
  await p.emulateMedia({forcedColors:'active',reducedMotion:'reduce'});await tab(p,'transfer');
  await fit(p,'high contrast');await pic(p,'contrast');
  await set(p,{testing:true});ok(!await p.locator('#pmCenter').isVisible(),'test mode cannot use center');
  await end(p);
}
async function paths(b){
  const p=await open(b,{width:1020,height:680,freeze:true});
  await set(p,{mode:'direct'},true);await start(p);
  await tab(p,'repair');
  const now=await p.evaluate(()=>Date.now());
  await set(p,{networkRecovery:{generation:1,phase:'waiting',updatedAt:now}});
  eq(await p.locator('.xc-plan').getAttribute('data-plan'),'waiting','no retry while a network is settling');
  await set(p,{networkRecovery:{generation:1,phase:'waiting',stage:'dhcp',attempt:2,waitMs:8000,updatedAt:now}});
  ok((await body(p)).includes('第 2/3 次重试，本轮间隔 8 秒'),'delayed network address');
  await set(p,{networkRecovery:{generation:1,phase:'checking',stage:'renew',updatedAt:now}});
  ok((await body(p)).includes('正在刷新当前转发组件'),'component renewal');
  await set(p,{networkRecovery:{generation:1,phase:'attention',updatedAt:now}});
  eq(await p.locator('.xc-plan').getAttribute('data-plan'),'uplink','current network evidence directs to local review');
  eq((await calls(p,'retryNetworkRecovery')).length,0,'uplink preview never initiates an online request');
  await set(p,{networkRecovery:{generation:1,phase:'ready',updatedAt:now}});await tab(p,'transfer');
  ok(!await find(p,'trialStart').isVisible(),'direct cannot verify a proxy line');
  await set(p,{mode:'global',pending:true});
  ok(await find(p,'switch').isDisabled(),'no switching with pending settings');
  await set(p,{pending:false});ok(await find(p,'trialStart').isEnabled(),'global mode trial');
  await set(p,{lease:'recoverable'});await find(p,'review').click();
  eq(await find(p,'restore').innerText(),'恢复原代理','pending record');
  await find(p,'restore').click();ok(await p.locator('#clientDialog[open]').isVisible(),'recovery confirmation');
  eq((await calls(p,'recover')).length,0,'no automatic recovery');await p.keyboard.press('Escape');
  await set(p,{lease:'external',running:false,profileId:'',selected:'',port:0,trial:{canStart:false},profiles:[]});
  // No empty connection menu in a fresh library. Diagnostics remain in Settings.
  ok(!await p.locator('.pm-connect-options').isVisible(),'empty library has no secondary connect action');
  await click(p,'settings');
  await p.locator('.pm-screen .pa-scope[data-scope="network"]').click();
  await p.locator('.pm-screen [data-act="center"]').click();
  await ready(p);ok((await body(p)).includes('先添加一份配置'),'no configuration guidance');
  await find(p,'migrate').click();ok(await p.locator('dialog[open]:visible').count()===1,'migration opens existing wizard');
  eq((await calls(p,'start')).length,0,'no starts from preview');
  await end(p);
}
(async()=>{
 const b=await launch();
 try{
   await overview(b,false);await overview(b,true);await proof(b);await layout(b);await paths(b);
   console.log('PASS prism center '+checks+' local UI checks; no live changes');
 }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
