'use strict';
// 澄境 · 接管与诊断。The native controller owns the lease and the trial deadline.
// The document shows observations. It never infers authority from a countdown.
window.PrismCenter=({root,client,post,make,btn,icon,label,model,action,notify,schedule,healthReading,canUse})=>{
  let capable=false,canDns=false,visible=false,foreground=false,section='transfer',origin=null;
  let interval=0,deadline=0,watchdog=0,dnsTimeout=0,retry=0,serial=530000000;
  let requested=0,unlockAt=0,refreshNeeded=false,stamp='',local=null,waiting=null,dnsJob=null,dnsOutcome=null;
  let selection=10,issuesOnly=false,brief=false,trialTick=0,trialStamp='',trackedTrial='',error='',feedback='',feedbackTone='',bodyKey='',lastFrame='',lastSession='';
  const mom=()=>Date.now(),mono=()=>performance.now(),status=()=>client.state||{},next=()=>serial=serial<999999999?serial+1:530000001;
  const scope=s=>[s.epoch,s.profileId,s.running,s.port,s.lease,s.tun?.active,s.tun?.phase,s.networkRecovery?.generation].join('/');
  const route=s=>[scope(s),s.selected,s.mode,s.applied?.dns,s.applied?.ipv6,s.readiness?.revision,
    s.standby?.recovery?s.standby.recoverySlot:0,s.standby?.recovery?s.standby.transfers:0].join('/');
  const alive=(time,ttl=60000)=>Number.isSafeInteger(time)&&time>0&&time<=mom()&&mom()-time<ttl;
  const formatTime=x=>x?new Date(x).toLocaleTimeString('zh-CN',{hour12:false,hour:'2-digit',minute:'2-digit',second:'2-digit'}):'';
  const duration=ms=>{const n=Math.max(0,Math.ceil(ms/1000));return String(Math.floor(n/60)).padStart(2,'0')+':'+String(n%60).padStart(2,'0')};
  const link=(cls,text,method,g='',size=17)=>{
    const b=btn(cls,null,text);
    if(g)b.innerHTML=icon(g,size);
    if(text)b.append(make('span','',text));
    b.addEventListener('click',method);
    return b;
  };
  const glyph=(g,px=18)=>{const e=make('span','xc-symbol');e.setAttribute('aria-hidden','true');e.innerHTML=icon(g,px);return e};
  const entry=btn('pm-center-entry','center','接管与诊断');
  entry.setAttribute('aria-haspopup','dialog');entry.hidden=true;entry.title='接管与诊断';
  const entryTitle=make('span','','接管与诊断');
  entry.append(glyph('shield',15),entryTitle);
  (root.querySelector('.pm-route-actions')||root.querySelector('.pm-detail')).append(entry);
  const sheet=make('dialog','pm-center');
  sheet.id='pmCenter';sheet.setAttribute('aria-labelledby','xcTitle');
  const header=make('header','xc-head'),title=make('h2','','接管与诊断');
  title.id='xcTitle';title.tabIndex=-1;
  const nav=make('div','xc-switch');nav.setAttribute('role','tablist');nav.setAttribute('aria-label','接管与诊断');
  const tabs={transfer:'接管与迁移',diagnostics:'智能诊断',health:'健康概览',repair:'网络恢复'},buttons={};
  const healthEntry=btn('pm-navrow pm-health-entry','health','网络健康中心');
  healthEntry.setAttribute('aria-haspopup','dialog');healthEntry.hidden=true;
  healthEntry.innerHTML=icon('signal',21);healthEntry.append('网络健康');
  for(const [id,t] of Object.entries(tabs)){
    const tab=link('xc-tab',t,()=>switchTab(id));
    tab.id='xcTab-'+id;tab.dataset.section=id;
    tab.setAttribute('role','tab');tab.setAttribute('aria-controls','xcBody');
    buttons[id]=tab;nav.append(tab);
  }
  const close=link('xc-round','',()=>dismiss(),'close',15);close.setAttribute('aria-label','关闭接管与诊断');close.title='关闭';
  const refresh=link('xc-round','',()=>inspect(),'repeat',17);
  refresh.setAttribute('aria-label','重新检查');refresh.title='重新检查本机状态';
  const tools=make('div','xc-tools');tools.append(refresh,close);
  header.append(title,nav,tools);
  const content=make('div','xc-scroll');content.id='xcBody';content.setAttribute('role','tabpanel');content.tabIndex=0;
  const alert=make('div','xc-note');alert.hidden=true;alert.setAttribute('role','status');alert.setAttribute('aria-live','polite');
  const footer=make('footer','xc-foot');sheet.append(header,alert,content,footer);root.append(sheet);
  const health=window.PrismHealth({make,link,glyph,content,footerInfo,cta,inspect,go,canUse,
    change:()=>{bodyKey='';draw()},probe:()=>requestDns('probe'),
    cancel:()=>{cancelDns();tell('已取消 DNS 检测。');draw()}});
  let lastHealthTick=0;
  const migration=window.PrismMigration({make,link,glyph,content,cta,footerInfo,go,
    sample:()=>{if(unlockAt>mono()||requested||!working()||hold())return false;inspect(true,true);return !!requested},redraw:()=>{bodyKey='';draw()}});
  const assistant=link('xm-start','迁移助手',e=>{e.stopPropagation();action('migration')},'branches',16);
  assistant.dataset.act='migration';assistant.setAttribute('aria-haspopup','dialog');
  assistant.hidden=true;
  root.querySelector('.pm-route-actions')?.append(assistant);
  const returnLink=link('xm-return','网络健康',()=>switchTab('health',true),'pulse',16);
  returnLink.hidden=true;header.insertBefore(returnLink,nav);
  const ownerNames={orbit:'星轨',verge:'Clash Verge',mihomo:'Mihomo',other:'其他代理',off:'未启用',auto:'自动配置',managed:'系统策略',missing:'端口未监听'};
  const modes={rule:'规则',global:'全局',direct:'直连'};
  const fresh=s=>local&&stamp===scope(s)&&alive(local.checkedAt)&&!local.stale&&!local.desktopOnly&&
    local.running===s.running&&local.port===(s.running?s.port:0)&&!!local.tun===!!s.tun?.active?local:null;
  const active=t=>!!t&&(t.active||t.phase==='review');
  // Keep a single set of native-backed controls. This view never simulates a
  // switch or starts the adapter. The host rechecks each operation on demand.
  let ways=null;
  function mountWays(box){
    if(ways)return;
    const system=box.querySelector('.pm-system'),engine=box.querySelector('.pm-engine');
    const toggle=system.querySelector('.pm-switch'),proxy=system.querySelector('.pm-system-label');
    const card=(id,g,name,control,frame=make('div'))=>{
      frame.classList.add('xc-way');frame.dataset.way=id;
      const copy=make('div','xc-way-copy'),heading=make('div','xc-way-heading'),state=make('span','xc-way-state');
      const title=typeof name==='string'?make('strong','',name):name,detail=make('small');
      detail.id='xcWay-'+id;control.setAttribute('aria-describedby',detail.id);
      heading.append(title,state);copy.append(heading,detail);
      frame.replaceChildren(glyph(g,19),copy,control);
      return {frame,control,state,title,detail};
    };
    const sys=card('system','globe',proxy,toggle,system);
    proxy.setAttribute('aria-describedby',sys.detail.id);
    const start=btn('xc-way-action','connect','启动内核并确认系统代理');
    start.textContent='启动并确认';start.hidden=true;start.setAttribute('aria-describedby',sys.detail.id);system.append(start);
    const manage=btn('xc-way-action','tunOptions','查看增强模式（TUN）');
    manage.setAttribute('aria-haspopup','dialog');manage.textContent='查看';
    const tun=card('tun','shield','增强模式 · TUN',manage);
    const core=card('core','power','仅启动内核',engine);
    const setup=btn('xc-way-action','profiles');
    setup.setAttribute('aria-describedby',core.detail.id);core.frame.append(setup);
    box.classList.add('xc-ways');box.prepend(system,tun.frame,core.frame);
    ways={sys,start,tun,core,setup};
  }
  function syncWays(s){
    if(!ways||!s)return;
    const {sys,start,tun,core,setup}=ways,t=s.tun||{},main=root.querySelector('.pm-connect');
    const owned=s.lease==='owned',external=s.lease==='external',trial=active(s.trial);
    const busy=!!(s.busy||s.operation||s.parallel||s.testing||client.inFlight);
    const set=(item,text,badge='',tone='')=>{
      label(item.detail,text);label(item.state,badge);
      if(item.frame.dataset.tone!==tone)item.frame.dataset.tone=tone;
    };
    const blocked=s.libraryClosed?'请先打开配置库。':s.fault||s.runtimeMissing?'请先核对配置和内核组件。':'';
    const canStart=!s.running&&!busy&&!blocked&&!t.active&&main?.dataset.command==='start'&&!main.disabled;
    start.toggleAttribute('hidden',!canStart);sys.control.toggleAttribute('hidden',canStart);
    const issue={conflict:'请核对代理设置和上次恢复记录。',recoverable:'上次退出时未完成恢复，请先核对。',unsupported:'请检查自动配置或系统管理策略。'}[s.lease];
    set(sys,issue||(t.trialBusy?'正在自检虚拟网卡，请等待本次检查完成。':
      t.active?'请先关闭本次 TUN，再使用系统代理。':
      canStart?'先启动内核，再确认接管系统代理。':
      !s.running?'启动内核后，可接管 Windows 系统代理。':
      trial?'可结束试运行，或确认继续使用星轨。':
      external?'确认后从当前代理切换到星轨，原设置会保留。':
      '适合浏览器和遵循 Windows 代理设置的应用。'),
      issue?'待核对':trial?'试运行':owned?'使用中':!t.active?'日常推荐':'',issue?'warn':owned?'on':'');
    const missing=s.engine==='native'&&t.integrated===false;
    const review=t.phase==='attention',checking=t.trialBusy||['starting','stopping','closing'].includes(t.phase);
    const ready=t.active&&t.phase==='on'&&!checking;
    const tunHelp=s.lease!=='off'?'持续开启前需关闭系统代理。':t.admin?'会临时修改路由和网卡 DNS。':
      t.broker?t.service?'可用按需服务。':'需按次授权。':'需管理员权限。';
    set(tun,!s.tun||!client.tun?'此窗口没有可用的虚拟网卡控制。':
      review?'请核对网卡、路由和 DNS 的恢复状态。':
      checking?'正在核对网卡和路由，请稍候。':
      ready?'本次接入'+(s.applied?.ipv6?' IPv4 和 IPv6':' IPv4')+'，停止内核时关闭。':
      t.active?'请在网卡面板核实当前状态。':
      blocked||(missing?'缺少网卡组件，请检查完整安装目录。':'适合不走系统代理的应用。'+tunHelp),
      review?'待恢复':checking?'核对中':ready?'使用中':missing?'缺少组件':'',review||missing?'warn':ready?'on':'');
    const tunAction=t.active?'管理':'查看';
    if(tun.control.textContent!==tunAction){
      label(tun.control,tunAction);tun.control.setAttribute('aria-label',tunAction+'增强模式（TUN）');
    }
    const disabled=!s.tun||busy||!client.tun||!!blocked;
    if(tun.control.disabled!==disabled)tun.control.disabled=disabled;
    const local=s.running&&['off','external'].includes(s.lease)&&!t.active;
    setup.toggleAttribute('hidden',!core.control.hidden);
    if(setup.disabled!==busy)setup.disabled=busy;
    label(setup,s.libraryClosed?'打开配置库':blocked?'查看详情':'管理配置');
    label(core.title,s.running?'本机内核':'仅启动内核');
    set(core,!s.running?s.libraryClosed?'只开放本机端口，配置保存在本机。':
      blocked||(!model()?.profile?'添加订阅或本地配置后即可启动。':'只开放本机端口，保留 Windows 代理设置。'):
      t.active?'停止内核会同时关闭本次 TUN。':
      owned?'只保留本机端口时，请关闭上方系统代理。':
      '可在应用中手动填写本机端口，停止后连接会中断。',
      local?'仅本机':s.running?'运行中':'',local?'on':'');
  }
  const hold=()=>!!(waiting||dnsJob||client.inFlight||status().busy||status().operation);
  const working=()=>capable&&visible&&foreground&&sheet.open&&!document.hidden&&!status().parallel&&!status().testing;
  const softBusy=s=>!!s.uncertain||!!s.pending||!!s.changedProfile||!!s.tun?.trialBusy||s.tun?.phase==='attention';
  function tell(text,tone='info'){
    feedback=text||'';feedbackTone=tone;
    const line=feedback||error;
    label(alert,line);alert.hidden=!line;alert.dataset.tone=feedback?feedbackTone:'warn';
    if(line)alert.title=line;else alert.removeAttribute('title');
  }
  function clock(s){
    const t=s.trial||{},key=[s.epoch,t.ticket,t.expiresAt,t.phase,t.remainingMs].join('.');
    if(key!==trialStamp){
      trialStamp=key;
      const n=Number.isFinite(t.remainingMs)?t.remainingMs:0;
      trialTick=mono()+Math.max(0,Math.min(n,3600000));
    }
    const remaining=Math.max(0,Math.min(trialTick-mono(),Number.isSafeInteger(t.expiresAt)&&t.expiresAt>0?t.expiresAt-mom():Infinity));
    const display=duration(remaining),review=t.phase==='review';
    const text=review?'待复核':active(t)?(remaining?'试运行 '+display:'正在复核'):'接管与诊断';
    label(entryTitle,text);entry.dataset.phase=review?'review':active(t)?'trial':'idle';
    const entryName=active(t)?'接管与诊断，'+text:'接管与诊断';
    if(entry.getAttribute('aria-label')!==entryName)entry.setAttribute('aria-label',entryName);
    if(!sheet.open)return;
    const timer=content.querySelector('.xc-counter');
    if(timer){label(timer,display);timer.parentElement.style.setProperty('--xc-progress',Math.min(1,remaining/(Math.max(1,t.minutes||10)*60000))*360+'deg')}
    refresh.disabled=!!requested||mono()<unlockAt||!!waiting||!!dnsJob||migration.running();
    const repeat=footer.querySelector('[data-key="healthRefresh"]');
    if(repeat)repeat.disabled=refresh.disabled||hold();
    const when=content.querySelector('.xc-update');
    if(when)label(when,requested?'正在检查…':fresh(s)?'本机检查 · '+formatTime(local.checkedAt):local?'状态已变化，需刷新':'等待本机检查');
  }
  function tick(){
    const s=status();
    if(sheet.open){
      if(refreshNeeded&&!hold()&&!requested&&mono()>=unlockAt)inspect(true);
      if(dnsOutcome&&!alive(dnsOutcome.checkedAt)){
        if(feedback===dnsOutcome.summary)tell('');
        dnsOutcome=null;bodyKey='';draw();
      }
      const evidence=[!!fresh(s),alive(s.readiness?.checkedAt),alive(s.readiness?.webAt,600000),
        alive(s.readiness?.webFailedAt,600000),alive(s.trial?.checkedAt,600000),alive(s.networkRecovery?.updatedAt,600000),
        alive(s.standby?.checkedAt,s.standby?.smart?90000:600000),alive(s.standby?.recoveryFailedAt,600000),
        alive(s.udpCheck?.checkedAt,600000),alive(s.tun?.lastCheckedAt,600000),alive(dnsOutcome?.checkedAt)].join('.');
      if(section==='migration')migration.tick(mono(),working()&&!hold()&&!requested);
      if(lastFrame!==evidence||['health','migration'].includes(section)&&mono()-lastHealthTick>=2500){lastFrame=evidence;draw()}
    }
    clock(s);
  }
  function animation(){
    const run=visible&&capable&&foreground&&!document.hidden&&(sheet.open||active(status().trial));
    if(!run&&interval){clearInterval(interval);interval=0}
    if(run&&!interval)interval=setInterval(tick,500);
  }
  function abandonRead(){
    requested=0;clearTimeout(deadline);clearTimeout(retry);sheet.removeAttribute('aria-busy');
  }
  function inspect(second=false,sampling=false){
    if(!working()||requested||waiting||dnsJob)return;
    clearTimeout(retry);
    if(unlockAt>mono()){
      if(sampling)return;
      retry=setTimeout(()=>inspect(second),Math.ceil(unlockAt-mono())+15);return;
    }
    const s=status();
    if(!sampling){migration.end();local=null}
    stamp=scope(s);error='';refreshNeeded=false;
    if(!second)tell('');
    unlockAt=mono()+1350;requested=next();sheet.setAttribute('aria-busy','true');
    deadline=setTimeout(()=>{
      if(requested&&sheet.open){abandonRead();migration.end();error='本机检查未响应，请回到主窗口重试。';tell(feedback,feedbackTone);draw()}
    },8000);
    post({type:'independence',action:'inspect',ticket:requested});
    if(!sampling&&s.running&&!hold()&&!s.uncertain&&s.engine==='native'){
      client.send('inspectHandoff',{requestId:Math.max(next(),(s.readiness?.requestId||0)%2000000000+1)});
    }
    draw();
  }
  function switchTab(id,focus=false){
    const journey=id==='migration';
    if(!journey&&!Object.hasOwn(tabs,id))return;
    if(section!==id)migration.reset();
    if(section!==id)issuesOnly=false;
    brief=false;
    if(section!==id)health.reset();
    section=id;bodyKey='';content.scrollTop=0;
    nav.hidden=journey;returnLink.hidden=!journey;
    const heading=journey?'迁移助手':id==='health'?'网络健康中心':'接管与诊断';
    label(title,heading);close.setAttribute('aria-label','关闭'+heading);nav.setAttribute('aria-label',heading);
    for(const [k,b] of Object.entries(buttons)){
      b.tabIndex=k===id?0:-1;b.setAttribute('aria-selected',String(k===id));
    }
    content.setAttribute('role',journey?'region':'tabpanel');
    content.setAttribute('aria-labelledby',journey?title.id:buttons[id].id);
    if(focus)(journey?returnLink:buttons[id]).focus({preventScroll:true});
    draw();
  }
  function cancelDns(){
    if(!dnsJob)return;
    const {requestId,epoch}=dnsJob;
    post({type:'localDns',action:'cancel',requestId,epoch});clearTimeout(dnsTimeout);dnsJob=null;
  }
  function cancelStart(){
    if(waiting?.action!=='trialStart'||waiting.stopping)return;
    waiting.stopping=true;
    client.send('cancelTakeover',{requestId:waiting.requestId,epoch:waiting.epoch});
    tell('正在取消接管前检查，请稍候。');draw();
  }
  function dismiss(restore=true){
    if(!sheet.open)return;
    if(waiting?.action==='trialStart')cancelStart();
    abandonRead();cancelDns();sheet.close();local=null;dnsOutcome=null;lastSession='';bodyKey='';
    health.reset();migration.reset();content.replaceChildren();footer.replaceChildren();tell('');
    if(restore&&origin?.isConnected)origin.focus({preventScroll:true});
    origin=null;animation();schedule('center');
  }
  function open(id='transfer',evidence=''){
    if(!visible||!foreground||!capable||document.hidden||document.querySelector('dialog[open]'))return;
    const s=status();if(s.testing||s.parallel)return;
    origin=document.activeElement;selection=10;issuesOnly=false;error='';refreshNeeded=false;tell('');
    trackedTrial=active(s.trial)?s.trial.ticket||'':'';
    const showReport=id==='report';if(showReport)id='diagnostics';
    lastSession=route(s);sheet.showModal();switchTab(id,true);
    if(id==='health'&&['dns','network','proxy','https','listener'].includes(evidence)){
      health.select(evidence);bodyKey='';draw();
      content.querySelector('.xh-evidence')?.scrollIntoView({block:'nearest'});
    }
    if(showReport)setBrief(true);
    animation();inspect();schedule('center');
  }
  function migrationPlan(s,f,rows){
    const state={...s,private:!!(client.private||s.private),preferred:client.profile?.id||s.preferred};
    return window.PrismMigrationModel({state,local:f,rows,now:mom(),trialReady:canTry(s)});
  }
  function go(target){
    if(!working())return;
    if(target==='refresh'){inspect();return}
    if(target==='health'||target==='migration'||target==='recovery'||target==='diagnostics'||target==='transfer'){switchTab(target==='recovery'?'repair':target,true);return}
    if(waiting||dnsJob)return;
    const s=status();
    if(target==='migrationConnect'||target==='migrationRetire'){
      if(section!=='migration'||hold()||requested||error||migration.running()||client.dialog?.open)return;
      // A link in the checklist grants nothing. Re-evaluate the current
      // session on click, then use the original confirmation and its checks.
      if(migrationPlan(s,fresh(s),report(s)).shortcut?.action!==target){
        tell('当前状态已变化，请重新检查。','warn');draw();return;
      }
      dismiss();
      if(target==='migrationConnect'){action('migrationConnect');return}
      client.proxyAction();
      client.confirmLocalExit();
      if(client.dialog?.open&&client.callback?.action!=='retireLocal'){
        client.close();notify('本次退出设置已变化，请重新检查。','warn');
      }
      return;
    }
    if(target==='proxy'){
      if(s.trial?.active||active(s.trial)){switchTab('repair',true);return}
      if(hold())return;
      dismiss();client.proxyAction();return;
    }
    const fromMigration=section==='migration'&&target==='verge';
    dismiss();
    if(fromMigration){
      if(hold()||client.private||s.private||!client.transfer?.allowed()||!client.transfer.open()){
        notify('请在主窗口核对配置库和隐私状态后再导入。','warn');return;
      }
      const dialog=client.transfer.dialog;
      const resume=()=>{
        if(client.returnToMigration!==resume||client.transfer.dialog||!foreground||!visible||document.hidden)return false;
        client.returnToMigration=null;
        queueMicrotask(()=>{
          if(!visible||document.hidden||document.querySelector('dialog[open]'))return;
          open('migration');
          if(sheet.open)tell('配置已保存。请核对选线和分流，系统代理保持原状。','good');
        });
        return true;
      };
      client.returnToMigration=resume;
      dialog.addEventListener('close',()=>{if(client.returnToMigration===resume)client.returnToMigration=null},{once:true});
      return;
    }
    if(target==='start'){client.offerStart();return}
    if(target==='settings'){action('preferences');return}
    if(target==='network'){action('editNetwork');return}
    if(target==='verge'&&s.libraryClosed){action('library');return}
    if(['smart','ruleLab','appQuality','profiles','routes','independence','readiness','lineCheck','connections','storage','standby','verge','subs','library','quick'].includes(target))action(target);
  }
  function sendTrial(kind){
    if(!working()||hold())return;
    const s=status(),t=s.trial||{},requestId=next();
    if(!Number.isInteger(s.epoch)||s.epoch<0)return;
    const body={requestId,confirmed:true};
    if(kind==='trialStart'){
      if(!canTry(s)||![10,30,60].includes(selection))return;
      Object.assign(body,{minutes:selection,lease:s.lease,mode:s.mode,previous:s.selected||'',takeoverKey:s.takeoverKey});
    }else{
      if(!active(t)||!validTicket(t.ticket)||!(kind==='trialKeep'?t.canKeep:kind==='trialEnd'&&t.canEnd))return;
      body.ticket=t.ticket;
    }
    dispatch(kind,body);
  }
  function dispatch(kind,body){
    const epoch=status().epoch;
    waiting={action:kind,requestId:body.requestId,epoch,stopping:false};
    abandonRead();tell(kind==='trialStart'?'请在星轨确认窗口核对时长和检测范围。':'请在星轨确认窗口核对本次操作。');
    clearTimeout(watchdog);
    watchdog=setTimeout(()=>{
      if(!waiting||waiting.requestId!==body.requestId)return;
      if(waiting.action==='trialStart')cancelStart();
      waiting=null;client.send('state');
      if(sheet.open){tell('没有收到最终结果，请重新确认系统代理和试运行状态。','warn');draw()}
    },180000);
    client.send(kind,body);draw();
  }
  function requestDns(kind){
    if(!working()||!canDns||hold()||!dnsReady(status()))return;
    const s=status(),epoch=s.epoch,requestId=next();
    dnsJob={action:kind,requestId,epoch,scope:route(s)};dnsOutcome=null;
    tell(kind==='probe'?'确认后将使用当前 DNS 查询 example.com。':'只会清除星轨内核缓存，系统设置保持原样。');
    post({type:'localDns',action:kind,requestId,epoch});
    clearTimeout(dnsTimeout);dnsTimeout=setTimeout(()=>{
      if(!dnsJob||dnsJob.requestId!==requestId)return;
      cancelDns();tell('本次 DNS 操作未返回结果，请稍后重试。','warn');draw();
    },120000);
    draw();
  }
  function endTun(){
    const s=status();
    if(!working()||hold()||!s.running||!s.tun?.active||s.tun?.trialBusy)return;
    dispatch('tun',{requestId:next(),id:s.profileId,enable:false,confirmed:true,previous:s.selected||'',mode:s.mode||''});
  }
  function validTicket(v){return typeof v==='string'&&/^[a-f0-9]{32}$/i.test(v)}
  function prepared(s){
    const localState=fresh(s);
    return !!(localState&&localState.lease===s.lease&&localState.listenerKnown&&localState.listener&&
      !localState.managed&&!localState.autoDetect&&!localState.pac&&
      s.running&&['off','external'].includes(s.lease)&&validTicket(s.takeoverKey)&&
      !s.tun?.active&&!s.tun?.trialBusy&&!s.uncertain&&s.engine==='native'&&!requested);
  }
  function trialOriginReady(s,f){
    return !!f&&(s.lease==='off'&&f.owner==='off'&&!f.proxyOn||
      s.lease==='external'&&f.proxyOn&&['verge','mihomo','other'].includes(f.owner)&&
      Number.isInteger(f.systemPort)&&f.systemPort>0&&f.systemPort<=65535&&s.port!==f.systemPort);
  }
  function canTry(s){
    return prepared(s)&&trialOriginReady(s,fresh(s))&&!softBusy(s)&&!active(s.trial)&&
      s.trial?.canStart===true&&['rule','global'].includes(s.mode);
  }
  function dnsReady(s){return s.running&&!s.tun?.active&&!s.tun?.trialBusy&&!s.uncertain&&s.engine==='native'&&s.tun?.phase!=='attention'}
  function sectionLabel(title){
    const row=make('div','xc-grouphead');
    row.append(make('h3','',title));return row;
  }
  function row(parent,g,title,detail,tone='info',label='',method=null,disabled=false,id=''){
    const line=make('div','xc-row'),copy=make('div','xc-row-copy');
    line.dataset.tone=tone;if(id)line.dataset.check=id;
    const inner=make('strong','',title);
    copy.append(inner,make('small','',detail));line.append(glyph(g),copy);
    if(label&&method){
      const control=link('xc-textbutton',label,method);
      control.disabled=!!disabled;control.dataset.key=id||title;line.append(control);
    }
    parent.append(line);return line;
  }
  function cta(text,method,primary=false,disabled=false,id='',g=''){
    const b=link('xc-button'+(primary?' xc-primary':''),text,method,g);
    b.disabled=!!disabled;b.dataset.key=id||text;footer.append(b);return b;
  }
  function footerInfo(text){
    const info=make('div','xc-footnote',text);footer.append(info);return info;
  }
  function report(s){
    const rows=window.PrismDiagnostics({state:s,local:stamp===scope(s)?local:null,now:mom()});
    const dns=rows.find(r=>r.id==='dns');
    if(dns&&dnsOutcome&&route(s)===dnsOutcome.scope&&alive(dnsOutcome.checkedAt)){
      dns.detail=dnsOutcome.message;
      dns.tone=dnsOutcome.ok?'good':'warn';
    }
    return rows;
  }
  function banner(tone,title,copy,g='shield',timed=false,sub=''){
    const panel=make('div','xc-hero'),headline=make('div','xc-intro'),dial=make('div','xc-dial');
    panel.dataset.tone=tone;
    const meta=make('div','xc-meta');
    meta.append(make('span','xc-live'),make('span','',sub||'系统代理'),make('span','xc-update'));
    if(section==='transfer'){
      const b=link('xm-shortcut','迁移助手',()=>go('migration'),'branches',14);
      b.dataset.key='migrationGuide';b.disabled=!!waiting||!!dnsJob;meta.append(b);
    }
    headline.append(meta,make('h3','',title),make('p','',copy));
    if(timed){
      panel.classList.add('xc-timed');dial.append(make('strong','xc-counter','00:00'));
      dial.setAttribute('role','timer');dial.setAttribute('aria-label','试运行剩余时间');
    }else dial.append(glyph(g,37));
    panel.append(headline,dial);content.append(panel);
  }
  function head(s,f,t){
    const limited=!!t.active||t.phase==='review';
    const mode=modes[s.mode]||'待确认',sub=mode+'模式';
    if(t.phase==='review')return banner('warn','需要核对原代理',t.message||'无法确认原代理仍在运行，星轨暂时保留现有接管。','info',false,'试运行待处理');
    if(limited)return banner(t.failures?'warn':'good',t.phase==='checking'?'正在复核线路':'星轨正在试运行',
      t.failures?'最近一次 HTTPS 复核未通过。连续两次未通过时会尝试恢复原代理。':
      '约每分钟复核一次 HTTPS。到期尝试恢复，也可以提前转为正式使用。','clock',true,(t.minutes||selection)+' 分钟 · '+sub);
    if(t.phase==='starting'||waiting?.action==='trialStart'||s.operation==='trialStart')
      return banner('info','正在准备试运行','核对当前线路、系统代理和回退条件。检查通过后才会开始计时。','clock',false,sub);
    if(s.lease==='conflict'||s.lease==='recoverable')return banner('warn',s.lease==='conflict'?'代理设置已发生变化':'有一份待恢复的代理记录',
      '请先核对网络恢复选项。星轨会保留其他应用或你手动更改的设置。','repair',false,sub);
    if(s.tun?.active||s.tun?.trialBusy)return banner('info','虚拟网卡正在使用','系统代理和 TUN 分开管理。切换系统代理前，请先确认本次虚拟网卡已关闭。','globe',false,sub);
    if(!s.running)return banner('info',s.libraryClosed?'打开本机代理库':!s.profiles?.length?'先添加一份配置':'星轨内核尚未启动',
      s.libraryClosed?'代理库在这台电脑上加密保存。打开后可以核对配置和可用线路。':
      !s.profiles?.length?'可从 Clash Verge 导入本机配置，预览并确认后再保存。原客户端保持不变。':
      '启动后可先验证本机端口和可用线路。Windows 系统代理保持原样。','power',false,'准备工作');
    if(!f)return banner('info',requested?'正在核对本机状态':'请重新检查当前状态',
      '核对 Windows 设置、星轨端口和登录启动项。检查本身不改动网络。','pulse',false,sub);
    if(f.lease!==s.lease||f.managed||f.pac||f.autoDetect||s.lease==='unsupported')
      return banner('warn','请先核对系统设置','检测到自动配置、管理策略或代理归属变化。暂时保留当前设置。','info',false,sub);
    if(!f.listenerKnown||!f.listener)return banner('warn','星轨端口尚未确认','请核对内核监听状态和端口占用。暂时不会切换系统代理。','info',false,sub);
    if(s.lease==='owned'&&f.owner==='orbit'&&f.proxyOn&&f.systemPort===s.port)
      return banner('good','系统代理已由星轨管理',f.previousCount>0?
        '其他端口仍有本机连接。请复查新建连接，部分应用可能使用独立代理。':
        '系统代理与星轨的监听端口一致。应用内单独设置的代理仍需分别核对。','shield',false,sub);
    if(s.lease==='external')return banner(f.owner==='missing'?'warn':'info',f.owner==='missing'?'原代理端口无人监听':
      '系统代理指向'+(['verge','mihomo'].includes(f.owner)?' ':'')+(ownerNames[f.owner]||'其他代理'),
      s.mode==='direct'?'直连模式无法验证代理线路。请在概览切换到规则或全局模式后再试运行。':
      f.owner==='missing'?'请先启动原代理，确认端口恢复后再试运行。':
      '试运行时请保持原代理运行，并暂停它的代理守护。','shield',false,sub);
    if(s.lease==='off'&&f.owner==='off')return banner('info','星轨已就绪，系统代理未开启',
      '可以先试运行。切换只影响使用 Windows 系统代理的连接。','shield',false,sub);
    banner('warn','当前归属尚未确认','本机检查与接管记录暂时不一致，请稍后重试。','info',false,sub);
  }
  function summary(s,f){
    const group=make('div','xc-stats');
    function stat(g,title,value,caption,target){
      const b=link('xc-stat','',()=>go(target)),v=make('span','xc-statname');
      v.append(glyph(g,16),make('span','',title));b.append(v,make('b','',value),make('small','',caption));
      b.title=title+' · '+value+'，'+caption;group.append(b);
    }
    const p=s.profiles?.find(p=>p.id===(s.running?s.profileId:s.preferred))||model()?.profile;
    const counted=n=>Number.isSafeInteger(n)&&n>=0;
    stat('globe','系统代理',ownerNames[f?.owner]||'待核实',f?.systemPort>0?'端口 '+f.systemPort:'查看本机状态','independence');
    stat('pulse','星轨端口',s.running?String(s.port):'未启动',f?.listenerKnown?(f.listener?'正在监听':'未监听'):'尚未核实',s.running?'readiness':'profiles');
    stat('link','其他端口连接',counted(f?.previousCount)?f.previousCount+' 条':'—',
      counted(f?.previousNew)?'其中新增 '+f.previousNew+' 条':f?.previousPort>0?'本机 TCP · '+f.previousPort:'无对照数据','independence');
    stat('stack','当前配置',p&&counted(p.available)&&counted(p.count)?p.available+' / '+p.count:p?'已选择':'未选择',
      p?'兼容线路 / 总数':'管理订阅','subs');
    content.append(group);
  }
  function transfer(s,f,t){
    head(s,f,t);summary(s,f);
    const frame=make('div','xc-card'),busy=hold();
    const failed=['failed','restored','kept','conflict'].includes(t.phase)&&!!t.message;
    const start=t.phase==='starting'||s.operation==='trialStart'||waiting?.action==='trialStart';
    const handle=active(t);
    if(start){
      row(frame,'clock','准备切换',waiting?.stopping?'正在取消检查。':'验证本机监听、线路和接管前的系统设置。检查期间可取消。');
      footerInfo('确认通过后开始计时。');
      cta('取消检查',cancelStart,true,!waiting||waiting.stopping,'cancelStart');
    }else if(handle){
      const review=t.phase==='review';
      row(frame,'clock',review?'恢复暂未完成':'本次试运行',
        review?'请核对原代理是否仍由同一进程监听。重启后身份会变化。若决定保留星轨，可转为正式使用，再在「恢复原代理」中选择退出时停用旧代理。':
          (t.checkedAt?'上次复核 '+formatTime(t.checkedAt)+'。':'')+'关闭窗口并收入托盘后继续计时。退出星轨时会尝试恢复。',
        review?'warn':'good','查看诊断',()=>go('diagnostics'),false,'inspectTrial');
      footerInfo(review?'原设置保持受保护状态。':'正式使用将结束倒计时。');
      cta(review?'重试恢复':'提前结束并恢复',()=>sendTrial('trialEnd'),false,!t.canEnd||busy,'trialEnd');
      cta('转为正式使用',()=>sendTrial('trialKeep'),true,!t.canKeep||busy,'trialKeep');
    }else if(s.lease==='conflict'||s.lease==='recoverable'||s.tun?.active||s.tun?.trialBusy){
      row(frame,'repair','先核对现有接管','仅撤销星轨拥有的设置。来自其他程序的代理和虚拟网卡将保留。','warn');
      footerInfo('没有更改 Windows 设置。');cta('智能诊断',()=>go('diagnostics'));
      cta('打开网络恢复',()=>go('recovery'),true,busy,'review');
    }else if(!s.running||s.libraryClosed){
      const lib=s.libraryClosed,empty=!s.profiles?.length,broken=s.fault||s.runtimeMissing;
      row(frame,'stack','本机配置',lib?'请先打开本机配置库。':empty?'添加订阅、从文件导入，或从 Clash Verge 迁移。':'只会使用已保存的配置启动内核，系统代理需要另外确认。',
        'info',lib?'打开代理库':'管理订阅',()=>go(lib?'library':'subs'),busy);
      footerInfo('启动内核后可试运行。');
      if(!lib)cta('从 Clash Verge 导入',()=>go('verge'),false,busy||broken,'migrate','stack');
      cta(broken?'查看代理':lib?'打开代理库':empty?'添加订阅':'启动内核',()=>go(broken?'profiles':lib?'library':empty?'subs':'start'),true,busy,'ready');
    }else if(s.lease==='owned'){
      row(frame,'shield','确认独立运行','打开常用应用，再重新检查其他端口是否出现新连接。旧连接可能需要一段时间才会结束。','info',
        '独立运行检查',()=>go('independence'),busy);
      footerInfo('仅能核对本机可见的连接。');cta('网络恢复',()=>go('recovery'));
      cta('查看诊断',()=>go('diagnostics'),true);
    }else{
      const trialRow=make('div','xc-preferences'),left=make('div','xc-row-copy');
      const eligible=canTry(s),msg=eligible?'约每分钟复核 Cloudflare HTTPS，到期尝试恢复。':
        t.reason||(!f?'请先完成本机检查。':!trialOriginReady(s,f)?'暂时无法核实本机回退端口，请先检查原代理。':softBusy(s)?'请先应用待处理的网络或订阅更改。':'暂时无法试运行，请查看智能诊断。');
      left.append(make('strong','','试运行时长'),make('small','',msg));
      const group=make('div','xc-time-choice');group.setAttribute('role','group');group.setAttribute('aria-label','试运行时长');
      for(const minutes of [10,30,60]){
        const b=link('xc-time',minutes===60?'1 小时':minutes+' 分钟',()=>{
          if(b.disabled)return;selection=minutes;
          for(const n of group.children)n.setAttribute('aria-pressed',String(n===b));
        });
        b.dataset.key='minutes'+minutes;b.setAttribute('aria-pressed',String(selection===minutes));
        b.disabled=busy||!eligible;group.append(b);
      }
      trialRow.append(left,group);frame.append(trialRow);
      if(eligible&&s.mode==='rule')frame.append(make('p','xc-rule','规则模式下，检测请求可能按规则直连。'));
      const canSwitch=prepared(s)&&!softBusy(s);
      const entry=cta('从 Clash Verge 导入',()=>go('verge'),false,busy||s.fault||s.libraryClosed,'migrate','stack');
      entry.classList.add('xc-minor');
      cta('正式切换',()=>{if(prepared(status())&&!softBusy(status()))go('proxy')},false,busy||!canSwitch,'switch');
      if(eligible||requested||!f)cta('试运行星轨',()=>sendTrial('trialStart'),true,busy||!eligible,'trialStart','clock');
      else cta('查看诊断',()=>go('diagnostics'),true);
    }
    content.append(frame);
    if(failed&&!handle&&!start&&!feedback)content.append(make('p','xc-history',t.message));
  }
  function preview(s,rows){
    const localState=stamp===scope(s)?local:null;
    const check=window.PrismHandoffSummary(s,rows,localState,mom());
    const title=sectionLabel('诊断摘要'),top=make('div','xc-card xc-proof'),fields=make('dl','xc-brief'),
      legend=make('p','xc-hint','摘要仅列出状态，不包含地址、端口、账号、进程名、订阅或节点名称。');
    title.classList.add('xc-guide');title.append(make('small','xc-update'));
    const badge=make('div','xc-proof-head'),intro=make('div','xc-proof-label');
    const mark=glyph(check.tone==='good'?'shield':check.tone==='warn'?'info':'pulse',21);
    intro.append(make('h3','',check.title),make('p','',check.reason));badge.append(mark,intro);
    top.dataset.tone=check.tone;top.append(badge);
    for(const {id,title,text,tone} of check.items){
      const pair=make('div','xc-brief-pair');
      pair.dataset.item=id;pair.dataset.tone=tone;
      pair.append(make('dt','',title),make('dd','',text));
      fields.append(pair);
    }
    top.append(fields,make('p','xc-limit','仅反映检查时的状态，未验证所有应用的实际出口。'));
    const manual=make('textarea','xc-share-text');
    manual.readOnly=true;manual.hidden=true;manual.spellcheck=false;manual.setAttribute('aria-label','脱敏摘要文本');
    content.append(title,top,legend,manual);
    footerInfo('仅在点复制后写入剪贴板。');
    cta('返回诊断',()=>setBrief(false),false,false,'backDiagnostics');
    const copy=cta('复制脱敏摘要',async()=>{
      if(!working()||!brief||!copy.isConnected||!check.live||hold()||requested)return;
      const current=status(),now=window.PrismHandoffSummary(current,report(current),
        stamp===scope(current)?local:null,mom());
      if(!now.live||now.text!==check.text){tell('状态有变化，核对更新后的摘要再复制。','warn');draw();return}
      copy.disabled=true;
      const here=()=>working()&&brief&&copy.isConnected;
      try{
        await navigator.clipboard.writeText(now.text);
        if(here())label(legend,'脱敏摘要已复制。分享前可以先检查剪贴板内容。');
      }catch{
        if(here()){
          manual.value=now.text;manual.hidden=false;manual.focus();manual.select();
          label(legend,'系统未允许直接复制。已选中脱敏摘要，可按 Ctrl+C。');
        }
      }finally{if(here())copy.disabled=false}
    },true,hold()||!!requested||!check.live,'copyBrief');
    if(!check.live&&!requested)label(legend,'本机状态未核实，复制已暂停。请点击右上角刷新按钮。');
  }
  function setBrief(on){
    if(section!=='diagnostics'||(on&&(dnsJob||waiting)))return;
    brief=on;bodyKey='';content.scrollTop=0;draw();
    const target=sheet.querySelector(on?'[data-key=backDiagnostics]':'[data-key=showBrief]');
    target?.focus({preventScroll:true});
  }
  function diagnostic(s,rows){
    if(brief){preview(s,rows);return}
    const todo=rows.filter(r=>r.tone==='warn'||r.tone==='bad'),unknown=rows.filter(r=>r.tone==='unknown');
    const heading=sectionLabel(todo.length?todo.length+' 项建议核对':unknown.length?'还有 '+unknown.length+' 项待验证':'本机检查未见明确异常');
    if(!todo.length)issuesOnly=false;
    heading.classList.add('xc-guide');
    heading.append(make('small','xc-update'));
    if(todo.length){
      const b=link('xc-filter',issuesOnly?'全部 '+rows.length+' 项':'只看建议',()=>{
        issuesOnly=!issuesOnly;bodyKey='';content.scrollTop=0;draw();
      });
      b.dataset.key='issuesOnly';b.setAttribute('aria-pressed',String(issuesOnly));heading.append(b);
    }
    const view=link('xc-summary','查看摘要',()=>setBrief(true));
    view.dataset.key='showBrief';view.disabled=!!waiting||!!dnsJob;heading.append(view);
    content.append(heading);
    const groups={system:'系统与端口',route:'配置与网络',protection:'保护与启动'};
    const icons={good:'tick',info:'info',warn:'info',bad:'close',unknown:'clock'};
    for(const [name,title] of Object.entries(groups)){
      const group=(issuesOnly?todo:rows).filter(r=>r.group===name);
      if(!group.length)continue;
      const frame=make('div','xc-card xc-results');content.append(sectionLabel(title),frame);
      for(const r of group){
        const dns=r.id==='dns'&&canDns&&dnsReady(s);
        let label=dns?'实测 DNS':r.label,goTo=r.action;
        if(goTo==='lineCheck'&&!model()?.has){goTo='routes';label='查看线路'}
        const noCheck=(goTo==='readiness'&&!s.running)||(goTo==='standby'&&!s.standby);
        const fn=dns?()=>requestDns('probe'):()=>go(goTo);
        const line=row(frame,icons[r.tone],r.title,r.detail,r.tone,label,label?fn:null,
          hold()||(!dns&&noCheck),r.id);
        line.querySelector('.xc-symbol').title=({good:'正常',warn:'建议核对',bad:'异常',unknown:'待验证',info:'说明'})[r.tone];
        line.querySelector('strong').prepend(make('span','xc-sr',line.querySelector('.xc-symbol').title+'，'));
      }
    }
    footerInfo('本机检查不联网。在线检测需单独确认。');
    if(dnsJob)cta('取消检测',()=>{cancelDns();tell('已取消 DNS 检测。');draw()},true,false,'cancelDns');
    else{
      cta('网络恢复',()=>go('recovery'));
      if(s.running)cta('接管检查',()=>go('readiness'),true,hold(),'readiness','pulse');
      else cta('配置与迁移',()=>go('transfer'),true);
    }
  }
  // The preview describes a single existing action. It grants no permission
  // and never starts a probe, clears caches or changes a lease on its own.
  function repairPreview(s,f,p){
    const plan=make('section','xc-card xc-plan');
    plan.setAttribute('aria-label','恢复操作预览');
    const explain=(kind,impact,after)=>{
      plan.dataset.plan=kind;
      for(const [name,value] of [['影响范围',impact],['后续操作',after]]){
        const cell=make('div','xc-plan-item');
        cell.append(make('strong','',name),make('p','',value));plan.append(cell);
      }
      content.append(plan);
    };
    if(p.trial)return explain('trial','结束本次试运行，核对原代理与备份。恢复时连接可能中断。',
      '进程变化时先打开原代理，再重试恢复。再次试运行需重新确认。');
    if(p.tun)return explain('tun','撤销星轨的临时路由和网卡 DNS。隧道连接可能断开，内核继续运行。',
      '回到代理页检查网卡状态。需要隧道时可重新开启 TUN。');
    if(s.lease==='conflict'&&s.manualOff&&s.archiveTicket)
      return explain('archive','Windows 已关闭手动代理。归档旧记录会保留开关、地址和例外。','归档后可在概览点「连接」，无需重新开启旧客户端。');
    if(s.lease==='conflict')return s.archiveTicket?
      explain('archive','下一步可归档旧备份，保留当前 Windows 代理。','归档后不会自动还原旧代理。仍需旧配置时先取消，核对当前代理。'):
      explain('conflict','仅核对当前代理和监听端口，不覆盖其他程序的设置。','先确认由哪个客户端管理代理，再回来重新检查。');
    if(s.lease==='owned'&&s.localRetired)return explain('retire','关闭 Windows 手动代理，保留地址和例外列表。部分应用会改为直连。',
      '需要恢复代理时，重新打开原客户端的系统代理开关，或再次确认由星轨接管。');
    if(p.originalGone)return explain('missing','上次的本机代理端口未监听。恢复到该地址可能使应用无法联网。',
      '先启动原代理并重新检查。若已停用旧代理，请在确认窗口核对退出选项。');
    if(s.lease==='owned'||s.lease==='recoverable')return explain('proxy','核对当前设置后尝试恢复备份中的系统代理。使用代理的应用可能需要重连。',
      '恢复后核对原代理是否可用。需要切回时，再由星轨发起接管。');
    if(p.attention)return explain('adapter','本次只读取本机状态，不会删除网卡或重置路由。','先到代理页检查 TUN 回收状态，再重新检查网络。');
    if(p.missing)return explain('external','其他代理的本机端口未监听，星轨不会覆盖它的设置。','先打开对应客户端或核对其系统代理开关，再重新检查。');
    if(p.noListener)return explain('listener','只检查本机状态，不会重启内核，也不会修改系统代理。','请到代理页检查运行状态和端口占用，处理后再核对。');
    if(p.waiting)return explain('waiting','网络出口正在变化，本次只读取本机状态。','等网络稳定后重新检查，无需重置 Windows 网络。');
    if(p.clear)return explain('dns','仅清除星轨内核的 DNS 缓存。已有连接会保留，下一次解析可能稍慢。',
      '缓存会随访问重新建立。可在诊断页再次验证解析结果。');
    if(p.uplink)return explain('uplink','检查本机状态。若需联网复核，接管检查会另行确认。',
      '先核对默认出口。若没有可用网络，请重新连接 Wi-Fi 或网线。');
    const owner=f?.proxyOn&&s.lease==='external'&&!f.pac&&!f.managed&&!f.autoDetect&&['verge','mihomo','other'].includes(f.owner)?ownerNames[f.owner]:'';
    explain('inspect',owner?'系统代理由 '+owner+' 管理。仅核对本机状态，保留当前设置。':
      '仅核对本机端口、代理和网卡状态，不发起外部连通性检测。',
      '无需撤销。若仍无法访问，请在诊断页查看 DNS 和线路结果。');
  }
  function repair(s,f,t){
    const trial=active(t),tun=!!s.tun?.active,lease=s.lease;
    const owned=lease==='owned',record=lease==='recoverable',conflict=lease==='conflict',blocked=s.tun?.trialBusy||['opening','closing','starting','stopping'].includes(s.tun?.phase);
    const change=owned||record||tun||trial||conflict;
    const attention=s.tun?.phase==='attention',unverified=!f||f.lease!==s.lease||f.pac||f.managed||f.autoDetect||
      (lease==='off'?f.owner!=='off'||f.proxyOn:lease!=='external'||!f.proxyOn||!['verge','mihomo','other','missing'].includes(f.owner));
    const reviewOnly=!change&&(attention||blocked||unverified);
    const originalGone=owned&&!s.localRetired&&f?.lease===lease&&f.previousSource==='lease'&&f.previousPort>0&&f.previousOwner==='missing';
    const missing=!reviewOnly&&!change&&lease==='external'&&f?.proxyOn&&f.owner==='missing';
    const noListener=!reviewOnly&&!change&&s.running&&f?.listenerKnown===true&&f.listener===false;
    const network=s.networkRecovery,waitingLink=!change&&s.running&&['waiting','checking'].includes(network?.phase);
    const uplink=!change&&!reviewOnly&&s.running&&network?.phase==='attention'&&alive(network.updatedAt,600000);
    const clear=!change&&!reviewOnly&&!missing&&!noListener&&!waitingLink&&!uplink&&canDns&&dnsReady(s)&&
      dnsOutcome?.ok===false&&route(s)===dnsOutcome.scope&&alive(dnsOutcome.checkedAt);
    const fix=trial?'结束试运行并恢复':tun?'关闭星轨 TUN':owned||record?(s.localRetired?'结束接管':'恢复原代理'):conflict?'核对冲突':clear?'清除星轨 DNS 缓存':'重新检查';
    banner(change||attention||missing||noListener||uplink||clear?'warn':reviewOnly||waitingLink?'info':'good',change?'只恢复星轨管理的设置':
      attention?'需要核对网卡状态':missing?'当前代理端口未监听':noListener?'需核对星轨端口':waitingLink?'等待网络出口稳定':
      uplink?'网络出口需要复核':clear?'DNS 检测未通过':reviewOnly?(requested?'正在核对网络设置':'请先核对网络状态'):'没有需要撤销的接管',
      change?'恢复可能中断现有连接。提交前会再次核对设置，保留其他程序的改动。':
      attention?'星轨尚未确认上次虚拟网卡已清理。请在代理页核对本次状态。':
      missing?'依赖此端口的应用可能无法联网，请先核对当前代理。':
      noListener?'内核显示正在运行，但该端口未由当前星轨进程监听。':
      waitingLink?window.PrismHealthModel.recoveryStep(network)||'请等待本机网络检查完成，再决定是否需要恢复。':
      uplink?'上次复核未通过，建议先排查本机连接和当前出口。':
      clear?'可尝试清理星轨的解析缓存。清理不会修改 Windows DNS 设置，也不能保证解决线路问题。':
      reviewOnly?'当前状态尚未核实。请检查本机设置，星轨会保留其他应用的改动。':
      '系统代理和虚拟网卡均未由星轨接管。其他应用的设置会保留。','repair',false,'网络恢复');
    repairPreview(s,f?.lease===lease?f:null,{trial,tun,originalGone,attention,missing,noListener,waiting:waitingLink,clear,uplink});
    const frame=make('div','xc-card xc-results');
    if(uplink)row(frame,'pulse','默认网络出口','可打开接管检查，查看出口与线路状态。','warn','接管检查',()=>go('readiness'),hold(),'reviewNetwork');
    row(frame,'shield','Windows 系统代理',trial?'结束试运行后，核对原代理进程与接管记录，再尝试恢复。':
      conflict?'系统设置或备份已发生变化。请核对当前设置，星轨不会强制覆盖。':
      record?'检测到上次遗留的备份，将先核对当前 Windows 设置。':
      originalGone?'原端口未在监听。请先打开原代理，或确认退出时停用旧代理。':
      owned?(s.localRetired?'已选择退出时停用旧代理，本次不重新开启旧地址。':'由星轨接管。可恢复接管前的系统代理和例外配置。'):
      unverified?'系统代理归属尚未核实，保留原状。':'当前不由星轨管理，保持原状。',change&&!tun?'warn':'info','查看归属',()=>go('independence'),hold(),'owned');
    row(frame,'globe','虚拟网卡与路由',tun?'关闭本次星轨 TUN，撤销临时路由和网卡 DNS。本机端口继续运行。':
      s.tun?.phase==='attention'?'上次网卡清理尚未确认，请到代理页核对，不会删除其他网卡。':
      '本次未启用星轨 TUN，不会清除系统路由。',tun||s.tun?.phase==='attention'?'warn':'info',
      s.running?'查看代理':'',()=>go('profiles'),hold(),'tun');
    row(frame,'stack','星轨 DNS 缓存',dnsReady(s)?'只清除内核缓存，保留已有连接和系统设置。下次访问时会重新解析。':
      '内核运行且 TUN 已关闭时可单独清理。','info',canDns?'清除缓存':'',()=>requestDns('clear'),hold()||!dnsReady(s),'clearDns');
    content.append(frame);
    footerInfo((change&&(!conflict||s.archiveTicket))||clear?'需要你在下一步确认。':'无需重置 Windows 网络。');
    cta('查看诊断',()=>go('diagnostics'));
    const handle=()=>{
      if(!working()||section!=='repair'||hold()||status()!==s&&!samePlan(s,status()))return;
      if(clear){
        if(dnsOutcome?.ok===false&&dnsOutcome.scope===route(status())&&alive(dnsOutcome.checkedAt))requestDns('clear');
        else draw();
        return;
      }
      if(trial)sendTrial('trialEnd');else if(tun)endTun();
      else if(conflict&&!s.archiveTicket)go('independence');
      else if(change)go('proxy');else inspect();
    };
    cta(fix,handle,true,hold()||blocked||trial&&!t.canEnd||(!change&&!!requested),'restore','repair');
  }
  function samePlan(a,b){
    return scope(a)===scope(b)&&a.trial?.ticket===b.trial?.ticket&&a.archiveTicket===b.archiveTicket&&
      a.localRetired===b.localRetired&&a.tun?.trialBusy===b.tun?.trialBusy;
  }
  function draw(){
    if(!sheet.open)return;
    const s=status(),t=s.trial||{},f=fresh(s),rows=['diagnostics','health','migration'].includes(section)?report(s):null;
    const journey=section==='migration'?migrationPlan(s,f,rows):null;
    const healthData=section==='health'?window.PrismHealthModel({state:s,rows,now:mom(),local:f,
      connection:window.PrismDiagnostics.connection(s,mom(),navigator.onLine),
      latency:healthReading?.(model()),canDns:canDns&&dnsReady(s),
      dnsOutcome:dnsOutcome?.scope===route(s)?dnsOutcome:null}):null;
    if(healthData||journey)lastHealthTick=mono();
    const fingerprint=JSON.stringify([section,issuesOnly,brief,scope(s),route(s),s.operation,hold(),s.profileId,s.preferred,s.localRetired,
      s.libraryClosed,s.pending,s.changedProfile,s.fault,s.runtimeMissing,s.uncertain,s.archiveTicket,!!s.takeoverKey,
      s.tun?.trialBusy,t.ticket,t.phase,t.active,t.reason,t.message,t.canStart,t.canKeep,t.canEnd,t.checkedAt,t.failures,
      s.profiles?.length,model()?.profile?.available,model()?.profile?.count,!!requested,!!feedback,f,waiting?.stopping,
      journey,journey&&[migration.signature(),client.private,s.private,error],!!dnsJob,canDns,rows,healthData,healthData&&[canUse?.('appTraffic'),canUse?.('ruleLab'),client.private,!!error],
      section==='repair'?[s.networkRecovery?.phase,s.networkRecovery?.stage,s.networkRecovery?.attempt,s.networkRecovery?.updatedAt,alive(s.networkRecovery?.updatedAt,600000),dnsOutcome]:null]);
    if(fingerprint!==bodyKey){
      bodyKey=fingerprint;
      const focused=document.activeElement,restore=focused?.dataset?.key,top=content.scrollTop;
      content.replaceChildren();footer.replaceChildren();sheet.dataset.section=section;
      if(section==='transfer')transfer(s,f,t);
      else if(section==='diagnostics')diagnostic(s,rows);
      else if(journey)migration.render(journey,{s,f,hold:hold(),loading:!!requested,error,privateMode:client.private||s.private});
      else if(section==='health')health.render(healthData,{s,loading:!!requested,error,hold:hold(),dnsJob,privateMode:client.private||s.private});
      else repair(s,f,t);
      content.scrollTop=top;
      if(restore&&!focused.isConnected){
        const replacement=Array.from(sheet.querySelectorAll('[data-key]')).find(b=>b.dataset.key===restore&&!b.disabled);
        (replacement||buttons[section]||returnLink).focus({preventScroll:true});
      }
    }
    clock(s);
  }
  function sync(allowed){
    visible=!!allowed&&capable;
    entry.toggleAttribute('hidden',!visible);healthEntry.toggleAttribute('hidden',!visible);
    const current=status(),canMigrate=current.lease==='external'||current.lease==='off'&&current.profiles?.length||
      current.lease==='owned'&&!current.localRetired&&validTicket(current.localExitTicket);
    assistant.toggleAttribute('hidden',!visible||!canMigrate||client.private||current.private||current.parallel||current.testing||
      current.readOnly||active(current.trial)||current.trial?.phase==='starting');
    if(!visible||!foreground||document.hidden){
      if(sheet.open)dismiss(false);animation();return;
    }
    const s=status();
    if(sheet.open){
      if(lastSession!==route(s)){
        migration.reset();
        if(dnsJob||dnsOutcome)tell('线路或网络已变化，请重新检测。');
        lastSession=route(s);dnsOutcome=null;cancelDns();
        if(stamp!==scope(s)){
          abandonRead();local=null;
          refreshNeeded=true;
        }
      }
      const currentTrial=active(s.trial)?s.trial.ticket||'':'';
      if(trackedTrial&&!currentTrial&&!waiting&&s.trial?.message)
        tell(s.trial.message,['kept','restored'].includes(s.trial.phase)?'good':'warn');
      if(currentTrial&&s.trial?.phase==='review'&&!waiting&&s.trial.message&&feedbackTone!=='warn')
        tell(s.trial.message,'warn');
      trackedTrial=currentTrial;
      if(refreshNeeded&&!hold()&&!requested&&mono()>=unlockAt)inspect(true);
      draw();
    }
    clock(s);animation();
  }
  function receive(m){
    if(!m)return false;
    if(m.type==='windowState'){
      capable=m.center===true;canDns=m.localDns===true;
      foreground=!m.hidden&&!m.fullscreen;
      if(sheet.open&&(!capable||!foreground))dismiss(false);
      return false;
    }
    if(m.type==='independenceResult'&&m.ticket===requested&&requested){
      abandonRead();
      if(!working()||stamp!==scope(status()))return true;
      if(m.error||!m.state||m.state.stale){
        local=null;error='未能确认本机状态。请回到主窗口，稍后重新检查。';
      }else{local=m.state;error=''}
      if(section==='migration')migration.observe(fresh(status()),mono());
      tell(feedback,feedbackTone);draw();return true;
    }
    if(m.type==='localDnsResult'){
      const job=dnsJob;
      if(!job||job.requestId!==m.requestId||job.epoch!==m.epoch||job.action!==m.action||!working())return true;
      if(m.phase==='running'){
        tell(m.action==='probe'?'正在实测 DNS 解析…':'正在清理星轨内核缓存…');return true;
      }
      clearTimeout(dnsTimeout);dnsJob=null;
      if(job.scope!==route(status())){tell('线路或网络已变化，请重新检测。','warn');draw();return true}
      const elapsed=Number.isInteger(m.elapsedMs)&&m.elapsedMs>=0&&m.elapsedMs<120000?' · '+m.elapsedMs+' ms':'';
      if(m.action==='probe'&&alive(m.checkedAt)&&['done','error'].includes(m.phase))
        dnsOutcome={message:String(m.message||'')+elapsed,summary:m.message||'DNS 检查已结束。',ok:m.ok===true,scope:job.scope,checkedAt:m.checkedAt};
      tell(m.message||'DNS 检查已结束。',m.ok?'good':m.phase==='cancel'?'info':'warn');draw();return true;
    }
    if(m.type==='clientResult'&&waiting&&m.action===waiting.action&&m.requestId===waiting.requestId){
      clearTimeout(watchdog);waiting=null;
      if(!sheet.open){if(!document.hidden)notify(m.message||'请核对接管状态。',m.ok?'ok':'warn');return true}
      tell(m.message||'请核对接管状态。',m.ok?'good':'warn');
      if(m.ok){local=null;draw();inspect(true)}else draw();
      return true;
    }
    return false;
  }
  sheet.addEventListener('keydown',e=>{
    if(e.key==='Escape'&&!e.isComposing){
      e.preventDefault();e.stopPropagation();if(brief&&section==='diagnostics')setBrief(false);else dismiss()
    }
  });
  sheet.addEventListener('cancel',e=>{e.preventDefault();dismiss()});
  sheet.addEventListener('click',e=>{
    e.stopPropagation();
    if(e.target!==sheet)return;
    const r=sheet.getBoundingClientRect();
    if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)dismiss();
  });
  nav.addEventListener('keydown',e=>{
    if(e.ctrlKey||e.altKey||e.metaKey||!['ArrowLeft','ArrowRight','Home','End'].includes(e.key))return;
    e.preventDefault();e.stopPropagation();
    const ids=Object.keys(tabs);let k=ids.indexOf(section);
    k=e.key==='Home'?0:e.key==='End'?ids.length-1:(k+(e.key==='ArrowRight'?1:-1)+ids.length)%ids.length;
    switchTab(ids[k],true);
  });
  return {open,sync,receive,healthEntry,mountWays,syncWays,available:()=>capable};
};
