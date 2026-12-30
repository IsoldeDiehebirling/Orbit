'use strict';
// Synthetic local results. No access to installed clients or user profiles.
const {launch,open,click,connectionOption,assert,path,fs}=require('./prism-host.cjs');
(async()=>{
 const b=await launch();
 try{
  const p=await open(b,{width:1590,height:962,lease:'external',mode:'rule',write:true,freeze:true,timeout:6000});
  const q=s=>p.locator(s),key=k=>q('#pmCenter [data-key="'+k+'"]');
  const shot=async n=>{
    if(!process.env.ORBIT_MIGRATION_SHOTS)return;
    const dir=path.join(__dirname,'..','build','ops64');fs.mkdirSync(dir,{recursive:true});
    await p.waitForTimeout(380);
    await (n==='home'?p:q('#pmCenter')).screenshot({path:path.join(dir,n+'.png')});
  };
  const tick=ms=>p.evaluate(ms=>{qa.tick(ms);window.jump+=ms},ms);
  await p.evaluate(()=>{
   const native=performance.now.bind(performance);window.jump=0;
   Object.defineProperty(performance,'now',{value:()=>native()+window.jump});
   Object.assign(qa.s,{trial:{canStart:true,phase:'idle',active:false},takeoverKey:'a'.repeat(32),
   networkRecovery:{generation:4,phase:'watching',updatedAt:Date.now()-99000},
   readiness:{generation:4,current:true,checkedAt:Date.now(),carrier:'wlan',dnsCount:2,listener:true,revision:3},
   tun:{active:false,phase:'off'},proxyReview:{local:true,port:7897,ready:true}});
   qa.update();qa.send({type:'windowState',center:true,appUpdates:true,localDns:true,localCheck:true,hidden:false,compact:false,fullscreen:false});
  });
  const reply=async(port=7897)=>{
    await q('#pmCenter[aria-busy]').waitFor();
    await p.evaluate(port=>{
      const s=qa.s,ticket=qa.calls.filter(x=>x.type==='independence').at(-1).ticket;
      const state={running:true,port:s.port,listener:true,listenerKnown:true,checkedAt:Date.now(),lease:s.lease,
        desktopOnly:false,proxyOn:true,managed:false,pac:false,autoDetect:false,owner:'verge',systemPort:port,tun:false,stale:false,
        previousOwner:'verge',previousPort:port,previousSource:'current',previousNew:1,previousKept:2,previousCount:3,comparedAt:window.lastAt||0,
        login:'own',loginVersion:'6.7.10',vergeRunning:true,clientCount:1};
      window.lastAt=state.checkedAt;
      qa.send({type:'independenceResult',ticket,state});
    },port);
    await q('#pmCenter[aria-busy]').waitFor({state:'hidden'});
  };
  const enter=async()=>{await connectionOption(p,'.xm-start');await reply();assert.equal(await q('.xm-step').count(),5)};
  assert.ok(await q('.pm-connect-options').evaluate(el=>['.pm-connect','.pm-route-change'].every(s=>Math.abs(el.getBoundingClientRect().top-el.parentElement.querySelector(s).getBoundingClientRect().top)<4)),'single-row actions');
  await shot('home');await enter();await shot('guide');
  for(const name of ['profile','route','trial','independence','rollback']){
    await key('migration-'+name).click();
    assert.equal(await key('migration-'+name).getAttribute('aria-pressed'),'true');
  }
  for(const [width,height] of [[1120,700],[800,560],[630,540],[390,844],[320,560]]){
    await p.setViewportSize({width,height});await key('migration-rollback').click();
    const bad=await q('#pmCenter').evaluate(d=>Array.from(d.querySelectorAll('.xc-head,.xc-scroll,.xm-layout,.xm-detail,.xm-watch,.xm-watchhead,.xc-foot,.xc-button,.xm-step')).filter(el=>el.clientWidth&&el.scrollWidth>el.clientWidth+2).map(el=>[el.className,el.scrollWidth,el.clientWidth]));
    if(width===390)await shot('narrow');
    assert.deepEqual(bad,[],'width '+width+' '+JSON.stringify(bad));
  }
  await p.setViewportSize({width:1590,height:962});
  await key('migration-independence').click();
  await tick(2100);await q('.xm-observe').click();await reply();
  for(let i=0;i<3;i++){await tick(10050);await reply()}
  assert.match(await q('.xm-hint').innerText(),/出现新连接/);
  assert.equal(await q('.xm-new').count(),3);await shot('observe');
  await tick(2050);await q('.xm-observe').click();await reply();
  await tick(10050);await reply(7999);
  assert.match(await q('.xm-hint').innerText(),/中断/);
  assert.equal(await q('.xm-total').count(),0);
  await tick(2100);await q('.xm-observe').click();await reply(7999);
  await p.evaluate(()=>{qa.s.networkRecovery.generation++;qa.update()});
  await q('.xm-clock').waitFor({state:'detached'});
  await p.keyboard.press('Escape');await q('#pmCenter').waitFor({state:'hidden'});
  await click(p,'theme');await p.waitForTimeout(650);
  await tick(3000);await enter();await shot('guide-dark');
  await q('#pmCenter :is([data-key=migrationImport],[data-key=migration-go-verge])').click();
  await q('#transferVergeDialog').waitFor();
  await q('#transferVergeDialog .tv-exit').first().click();
  await q('#transferVergeDialog').waitFor({state:'hidden'});
  assert.deepEqual(await p.evaluate(()=>qa.calls.filter(v=>['scanVerge','previewVerge','saveVerge','takeover','restore','trialStart','clear','probe','checkRuleHttps','pick','recover','tun'].includes(v.action))),[]);
  await tick(2000);await enter();
  await q('#pmCenter :is([data-key=migrationImport],[data-key=migration-go-verge])').click();
  const d=q('#transferVergeDialog'),ok=d.locator('.tv-accept');
  const send=async(action,type,rows,ticket)=>p.evaluate(({action,type,rows,ticket})=>{
   const request=qa.calls.filter(x=>x.action===action).at(-1);
   if(!request||!request.confirmed)throw Error('missing '+action);
   const requestId=request.requestId;
   qa.s.busy=true;qa.s.operation=action;qa.update();
   if(type)qa.send({type,requestId,epoch:qa.s.epoch,ticket,rows,capacity:16,skipped:0});
   qa.s.busy=false;qa.s.operation='';qa.update();
   qa.send({type:'clientResult',action,requestId,ok:true,message:'已完成本地校验'});
  },{action,type,rows,ticket});
  await ok.click();await send('scanVerge','vergeCatalog',[{name:'合成样例',key:'c'.repeat(32),remote:true,canKeep:true,active:true}],'a'.repeat(32));
  await d.locator('.tv-pick input').click();await ok.click();
  await send('previewVerge','vergePreview',[{name:'合成样例',count:40,groups:4,choices:1,link:false}],'b'.repeat(32));
  await ok.click();await send('saveVerge',null,[],null);
  await q('#pmCenter[open][data-section=migration]').waitFor();await reply();
  assert.equal(await p.evaluate(()=>qa.calls.filter(x=>x.action==='saveVerge').length),1);
  assert.deepEqual(p.errors,[]);await p.close();
  await shortcuts(b);
  console.log('PASS migration guide, narrow layouts, snapshot windows, source drift, network changes, import consent, connection from OFF and local exit consent');
 }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});

async function shortcuts(browser){
  const p=await open(browser,{state:'idle',lease:'off',mode:'rule',freeze:true,write:true,timeout:5700});
  const q=s=>p.locator(s),center=q('#pmCenter[open]'),dialog=q('#clientDialog[open]');
  const connect=q('[data-key=migration-connect]'),retire=q('[data-key=migration-retire]');
  const writes=()=>p.evaluate(()=>qa.calls.filter(v=>['start','takeover','restore','recover','retireLocal','trialStart','trialKeep','stop'].includes(v.action)).map(v=>v.action));
  const update=data=>p.evaluate(data=>{Object.assign(qa.s,data);qa.update()},data);
  await p.evaluate(()=>{
    const now=performance.now.bind(performance);window.jump=0;
    Object.defineProperty(performance,'now',{value:()=>now()+window.jump});
    Object.assign(qa.s,{trial:{phase:'idle',active:false,canStart:false},takeoverKey:'a'.repeat(32),applied:{dns:'system',useProvider:true},
      proxyReview:{local:false,ready:true,port:0,reason:'',name:''},networkRecovery:{generation:1,phase:'watching'}});
    qa.update();qa.send({type:'windowState',center:true,localDns:true,localCheck:true,hidden:false,compact:false,fullscreen:false});
  });
  async function enter(extra={},settings=false){
    await p.evaluate(()=>{window.jump+=2000;qa.tick(2000)});
    if(settings){await click(p,'settings');await click(p,'migration')}
    else await connectionOption(p,'.xm-start');
    await center.waitFor();await q('#pmCenter[aria-busy]').waitFor();
    await p.evaluate(extra=>{
      const {running,lease,port,epoch}=qa.s,owned=lease==='owned';
      const ticket=qa.calls.filter(x=>x.type==='independence').at(-1).ticket;
      qa.send({type:'independenceResult',ticket,state:{running,lease,epoch,port,listenerKnown:running,listener:running,
        checkedAt:Date.now(),managed:false,autoDetect:false,pac:false,tun:false,login:'own',dnsPath:'other',
        proxyOn:owned,owner:owned?'orbit':'off',systemPort:owned?port:0,previousPort:owned?7897:0,
        previousOwner:owned?'verge':'unknown',previousSource:owned?'lease':'none',previousCount:0,upstreamCount:0,...extra}});
    },extra);
    await q('#pmCenter[aria-busy]').waitFor({state:'hidden'});
  }
  const leave=async()=>{await p.keyboard.press('Escape');await center.waitFor({state:'hidden'})};
  const checkWidth=async name=>{
    await p.waitForFunction(()=>{
      const choice=document.querySelector('.xm-step[aria-pressed=true]')?.getBoundingClientRect();
      const rail=document.querySelector('.xm-steps')?.getBoundingClientRect();
      return choice&&rail&&choice.left>=rail.left-1&&choice.right<=rail.right+1;
    });
    assert.deepEqual(await center.evaluate(el=>[...el.querySelectorAll('.xc-scroll,.xm-top,.xm-guide,.xm-next,.xc-foot')].filter(x=>x.scrollWidth>x.clientWidth+2).map(x=>x.className)),[]);
    if(process.env.ORBIT_MIGRATION_SHORTCUT_SHOTS)await center.screenshot({path:path.join(__dirname,'..','build','qa',name+'.png')});
  };
  await enter({},true);
  assert.equal(await connect.innerText(),'连接');
  assert.match(await q('#xmGuide').innerText(),/无需先开启 Clash Verge/);
  await checkWidth('migration-idle');
  await connect.click();await dialog.waitFor();
  assert.match(await q('#clQuestion').innerText(),/系统代理关闭/);
  assert.deepEqual(await writes(),['start']);
  await q('#clCancel').click();await dialog.waitFor({state:'hidden'});
  assert.deepEqual(await p.evaluate(()=>[qa.s.running,qa.s.lease]),[true,'off']);
  await enter();
  await connect.evaluate(el=>{qa.tick(61000);el.click()});
  assert.ok(await center.isVisible());assert.equal(await connect.count(),0);
  await leave();await enter();
  await p.setViewportSize({width:320,height:560});await checkWidth('migration-off-narrow');
  await connect.click();await dialog.waitFor();
  assert.deepEqual(await writes(),['start']);
  await q('#clAccept').click();await dialog.waitFor({state:'hidden'});
  assert.deepEqual(await writes(),['start','takeover']);
  await update({trial:{phase:'kept',active:false},localExitTicket:'b'.repeat(32)});
  await enter({previousSource:'observed'});assert.equal(await retire.count(),0);await leave();
  await enter({upstreamCount:1,previousCount:1});assert.equal(await retire.count(),0);
  assert.match(await q('.xm-heading').innerText(),/仍在访问原端口/);await leave();
  await enter({previousOwner:'missing'});await checkWidth('migration-retire-narrow');
  await retire.click();await dialog.waitFor();
  assert.match(await q('#clDialogTitle').innerText(),/退出时停用旧代理/);
  assert.match(await q('#clQuestion').innerText(),/仅本次接管有效/);
  await q('#clCancel').click();await dialog.waitFor({state:'hidden'});
  assert.deepEqual(await writes(),['start','takeover']);
  await p.setViewportSize({width:1160,height:780});await enter();
  await checkWidth('migration-retire');
  await update({trial:{phase:'checking',active:true}});await retire.waitFor({state:'detached'});
  await update({trial:{phase:'kept',active:false}});await retire.click();await dialog.waitFor();
  await update({localExitTicket:'c'.repeat(32)});await dialog.waitFor({state:'hidden'});
  assert.deepEqual(await writes(),['start','takeover']);
  await enter();await retire.click();await q('#clAccept').click();
  assert.deepEqual(await writes(),['start','takeover','retireLocal']);
  assert.equal(await p.evaluate(()=>qa.calls.find(x=>x.action==='retireLocal').ticket),'c'.repeat(32));
  assert.deepEqual(p.errors,[]);await p.close();
}
