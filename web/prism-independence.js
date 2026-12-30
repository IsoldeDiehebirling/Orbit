'use strict';
// On-demand, read-only comparison. The ordinary check is anonymous.
// App names enter the sheet only after a separate local approval.
window.PrismIndependence=({root,post,icon,make,model,action,schedule})=>{
  const box=make('dialog','pm-inspector');
  box.setAttribute('aria-labelledby','pm-inspect-heading');
  const entry=root.querySelector('.pm-inspect-entry');
  let capable=false,visible=false,sequence=0,expected=0,fallback=0,delayed=0,
    releaseTimer=0,unlock=0,focus=null,link='',frameKey='';
  const glyph=(name,size)=>{const x=make('span','pi-symbol');x.innerHTML=icon(name,size);x.setAttribute('aria-hidden','true');return x};
  const button=(cls,text,call)=>{const b=make('button',cls,text);b.type='button';b.onclick=e=>{e.stopPropagation();call()};return b};
  const top=make('header','pi-head'),heading=make('h2','','独立运行检查'),time=make('time','pi-time');
  heading.id='pm-inspect-heading';heading.tabIndex=-1;
  const x=button('pi-close','',()=>dismiss());x.setAttribute('aria-label','关闭检查');x.append(glyph('close',16));
  top.append(heading,time,x);
  const scroll=make('div','pi-scroll'),hero=make('div','pi-summary'),mark=make('span','pi-mark'),
    sum=make('div','pi-sum'),title=make('strong'),detail=make('p'),list=make('div','pi-list'),notes=make('p','pi-note');
  sum.append(title,detail);sum.setAttribute('role','status');sum.setAttribute('aria-atomic','true');
  hero.append(mark,sum);scroll.append(hero,list,notes);
  const foot=make('footer','pi-footer'),again=button('pi-again','',request),
    go=button('pi-next','',()=>{const k=link;dismiss(false);if(k)action(k)});
  again.append(glyph('repeat',15),make('span','','重新检查'));foot.append(again,go);
  box.append(top,scroll,foot);root.append(box);
  const validPort=n=>Number.isInteger(n)&&n>0&&n<=65535;
  const validCount=n=>Number.isSafeInteger(n)&&n>=0;
  const count=n=>validCount(n)?n.toLocaleString('zh-CN')+' 条连接':'连接数未知';
  const clock=n=>Number.isSafeInteger(n)&&n>0&&n<8640000000000000?
    new Date(n).toLocaleTimeString('zh-CN',{hour12:false,hour:'2-digit',minute:'2-digit',second:'2-digit'}):'';
  const name=k=>({orbit:'星轨',verge:'Clash Verge',mihomo:'Mihomo',other:'其他代理',missing:'无人监听',
    auto:'自动配置',off:'未开启',managed:'系统策略'})[k]||'未确认';
  const current=()=>{const s=model()?.s;return [s?.epoch,s?.running,s?.lease,s?.port,s?.tun?.active,s?.testing,s?.parallel,s?.applied?.dns,
    s?.localRetired,s?.manualOff,s?.trial?.active,
    ['start','stop','restore','takeover','recover','retireLocal','archiveProxy','tun','network','applyProfile','trialStart','trialEnd','trialKeep'].includes(s?.operation)].join('/')};
  // The inspect route stays anonymous. Only an explicit second request,
  // bound to its source ticket and confirmed by the native window, can
  // return a short, same-user list. Never include it in state or settings.
  const appHero=make('div','pi-summary pi-app-hero'),apps=make('section','pi-apps'),peek=button('pi-app-open','',toggleApps),
    caption=make('b'),hint=make('small'),labels=make('span','pi-app-label'),
    result=make('div','pi-app-result');
  let source=null,appTicket=0,expiry=0;
  result.id='pi-app-result';result.hidden=apps.hidden=true;
  result.setAttribute('role','region');result.setAttribute('aria-label','关联应用的本机连接');
  peek.setAttribute('aria-expanded','false');peek.setAttribute('aria-controls',result.id);
  hint.setAttribute('role','status');labels.append(caption,hint);
  peek.append(glyph('appgraph',19),labels,glyph('down',14));apps.append(peek,result);
  scroll.insertBefore(appHero,notes);scroll.insertBefore(apps,notes);
  function clearApps(){
    if(source)time.textContent=clock(source.at);
    clearTimeout(expiry);appTicket=0;source=null;appHero.replaceChildren();
    box.removeAttribute('data-apps');
    apps.hidden=true;apps.removeAttribute('aria-busy');peek.disabled=false;
    peek.setAttribute('aria-expanded','false');caption.textContent=hint.textContent='';
    result.hidden=true;result.replaceChildren();unlockButton();
  }
  function offerApps(s,ticket,certain){
    const active=model()?.s;
    if(!active||active.testing||active.parallel||active.lease!==s.lease||active.running!==s.running||
       s.proxyOn!==true||s.pac!==false||s.managed!==false||s.autoDetect!==false||
       !validPort(s.previousPort)||s.previousPort===s.port||!validCount(s.previousCount)||!s.previousCount||
       !['verge','mihomo','other'].includes(s.previousOwner)||!clock(s.checkedAt))return;
    const currentPort=s.previousSource==='current'&&s.lease==='external'&&s.systemPort===s.previousPort&&s.owner===s.previousOwner;
    if(!currentPort&&!(s.previousSource==='lease'&&certain))return;
    source={ticket,at:s.checkedAt,port:s.previousPort,owner:name(s.previousOwner),currentPort,start:performance.now()};
    apps.hidden=false;caption.textContent='查看关联应用';hint.textContent='仅本次查看进程名和连接数，需确认';
    expiry=setTimeout(expireApps,120000);
  }
  function expireApps(){
    const focused=apps.contains(document.activeElement);
    clearApps();scroll.scrollTop=0;
    if(focused)again.focus({preventScroll:true});
  }
  function toggleApps(){
    if(!result.hidden){expireApps();return}
    if(!source||!visible||!capable||!box.open||appTicket||expected||document.hidden||
       current()!==frameKey||performance.now()-source.start>=120000)return;
    appTicket=++sequence;peek.disabled=true;again.disabled=true;
    apps.setAttribute('aria-busy','true');hint.textContent='请在星轨窗口确认本次查看';
    post({type:'independence',action:'applications',ticket:appTicket,sourceTicket:source.ticket});
  }
  function validApps(r){
    if(!r||r.sourceAt!==source.at||!clock(r.checkedAt)||r.checkedAt<source.at||
       r.checkedAt-source.at>=120000||!validCount(r.total)||r.total>65536||!validCount(r.omitted)||
       !Array.isArray(r.rows)||r.rows.length>16)return false;
    let sum=r.omitted;
    for(const row of r.rows){
      if(!row||typeof row.name!=='string'||row.name.length>64||!/\p{L}/u.test(row.name)||
         /[^\p{L}\p{Nd} _+().·（）-]/u.test(row.name)||/^\s|\s$|^\.|\.$|\.\.|[\ud800-\udfff]/.test(row.name)||
         !validCount(row.count)||row.count<1||!validCount(row.newlySeen)||row.newlySeen>row.count)return false;
      sum+=row.count;
    }
    return sum===r.total;
  }
  function showApps(m){
    if(!appTicket||appTicket!==m.ticket||!source)return;
    appTicket=0;apps.removeAttribute('aria-busy');unlockButton();
    if(!box.open||!capable||!visible||current()!==frameKey||document.hidden||
       performance.now()-source.start>=120000){clearApps();return}
    if(m.error==='已取消查看。'){
      hint.textContent='已取消，未查看关联应用';peek.disabled=false;
      peek.focus({preventScroll:true});return;
    }
    if(m.error||!validApps(m.state)){
      hint.textContent='无法核实原端口或应用，请重新检查';
      again.focus({preventScroll:true});return;
    }
    const r=m.state;
    const symbol=make('span','pi-mark'),identity=make('div','pi-sum');
    symbol.append(glyph('appgraph',27));
    identity.append(make('strong','',source.owner+' · '+(source.currentPort?'当前端口 ':'接管前端口 ')+source.port),
      make('p','','本次核对发现 '+r.total+' 条本机 TCP 连接。'));
    appHero.append(symbol,identity);time.textContent=clock(r.checkedAt);
    caption.textContent='关联应用';hint.textContent='收起并返回检查';
    for(const row of r.rows){
      const line=make('div','pi-app-row'),name=make('bdi','pi-app-name',row.name);
      name.title=row.name;
      line.append(name,make('span','pi-app-count',row.count+' 条'),make('span','pi-app-new','新见 '+row.newlySeen));
      result.append(line);
    }
    const message=!r.total?'核对时已没有连接。':!r.rows.length?'没有可确认归属的本机应用。':
      '当前用户的同名进程已合并。“新见”表示 '+clock(source.at)+' 检查时未观察到相同的连接。';
    result.append(make('p','',message+(r.omitted?'本次有 '+r.omitted+' 条未核实或未列出。':'')));
    peek.disabled=false;peek.setAttribute('aria-expanded','true');
    result.hidden=false;box.setAttribute('data-apps','');peek.focus({preventScroll:true});scroll.scrollTop=0;
  }
  function next(k='',str=''){link=k;go.hidden=!k;go.textContent=str;foot.dataset.single=k?'0':'1'}
  function summary(tone,kind,t,d){
    box.dataset.tone=tone;mark.replaceChildren(glyph(kind,27));title.textContent=t;detail.textContent=d;
  }
  function unavailable(t,d){
    clearApps();
    frameKey='';time.textContent='';list.replaceChildren();notes.textContent='';
    summary('wait','info',t,d);next('home','回到概览');
  }
  function row(id,g,label,text,info,tone=''){
    const r=make('div','pi-row'),a=make('div','pi-first'),q=make('div','pi-data');
    r.dataset.field=id;a.append(glyph(g,17),make('span','',label));
    const strong=make('b','',text);if(tone)strong.dataset.tone=tone;
    q.append(strong);if(info)q.append(make('small','',info));r.append(a,q);list.append(r);
  }
  function draw(s,ticket){
    if(!s||s.desktopOnly||s.stale||frameKey!==current()){
      unavailable('运行状态已变化','等切换完成后再检查，避免把两次状态混在一起。');return;
    }
    const live=s.running===true&&s.listener===true&&s.listenerKnown===true&&validPort(s.port);
    const certain=live&&s.owner==='orbit'&&s.lease==='owned'&&s.systemPort===s.port&&s.proxyOn===true&&
      s.pac===false&&s.autoDetect===false&&s.managed===false;
    const external=['verge','mihomo','other'].includes(s.owner);
    const prior=validPort(s.previousPort)&&(!live||s.previousPort!==s.port)&&['current','observed','lease','vergeDefault'].includes(s.previousSource);
    const same=prior&&validCount(s.previousNew)&&validCount(s.previousKept)&&s.previousNew+s.previousKept===s.previousCount&&
      s.comparedAt>0&&s.comparedAt<s.checkedAt&&s.checkedAt-s.comparedAt<600000;
    const retained=prior&&validCount(s.previousCount)&&s.previousCount>0,auto=s.pac===true||s.autoDetect===true||s.owner==='auto';
    const attributed=live&&prior&&['verge','mihomo','other'].includes(s.previousOwner)&&
      validCount(s.previousCount)&&s.previousCount<=65536&&validCount(s.upstreamCount)&&s.upstreamCount<=s.previousCount;
    const linked=attributed&&s.upstreamCount>0;
    const localDns=s.dnsPath==='loopback',virtualDns=s.dnsPath==='benchmark',dnsHint=localDns||virtualDns;
    const m=model(),systemDns=live&&m?.s?.applied?.dns==='system';
    const originMissing=certain&&prior&&s.previousSource==='lease'&&s.previousOwner==='missing'&&!m?.s?.localRetired;
    const problem=['conflict','recoverable'].includes(s.lease);
    const noAdmin=s.managed===true||s.owner==='managed';
    time.textContent=clock(s.checkedAt);
    if(linked&&!problem&&!noAdmin&&!auto){
      summary('wait','branches','星轨与另一代理端口有连接',
        '星轨或其兼容组件连到了端口 '+s.previousPort+'。请先核对线路和分流规则，再决定是否退出原代理。');
    }else if(originMissing){
      summary('wait','info','原代理端口已停止监听','Windows 仍指向星轨。需要恢复时请先启动原代理。若不再使用，可在迁移助手里核对退出设置。');
    }else if(certain&&dnsHint){
      summary('wait','globe','请核对出口网卡的 DNS',localDns?
        '网卡的 DNS 列表包含本机回环地址。请先确认解析服务是否由原代理提供。':
        '网卡的 DNS 列表包含测试网段地址，可能来自虚拟网卡。请核对原代理的 DNS 与 TUN 设置。');
    }else if(certain&&retained){
      if(same&&s.previousNew===0)summary('info','clock','旧连接仍在，未发现新连接',
        'Windows 已指向星轨。对照端口上的连接在上次检查时就已存在，可等它们结束后再检查。');
      else summary('wait','pulse','部分连接仍在使用其他端口',same?
        'Windows 已指向星轨。对照端口新发现 '+s.previousNew+' 条连接，建议核对相关应用的代理设置。':
        'Windows 已指向星轨。稍后点「重新检查」，看看是否出现了新连接。');
    }else if(certain){
      summary('good','tick','系统代理已由星轨接管',prior&&s.previousCount===0?
        '星轨端口正在监听，对照端口暂未发现本机 TCP 连接。':
        'Windows 指向当前星轨进程，监听端口和接管记录一致。');
    }else if(noAdmin)summary('wait','info','系统代理由策略管理','请保留现有策略。星轨只检查本机可见的设置。');
    else if(auto)summary('wait','info','Windows 在使用自动配置','自动检测或脚本可能为不同网站选择不同的代理。');
    else if(problem)summary('wait','info',s.lease==='recoverable'?'发现待恢复的代理记录':'代理设置发生过变化',
      s.lease==='conflict'&&s.owner==='off'&&m?.s?.manualOff&&m?.s?.archiveTicket&&live&&!s.tun?
        '手动代理现已关闭。回到概览点「重新连接」，先核对旧记录，再确认连接。':
        '请从概览核对恢复选项。检查不会覆盖现有设置。');
    else if(external)summary('info','link','系统代理仍指向'+(s.owner==='other'?'其他代理':' '+name(s.owner)),
      '在概览选好线路，点「连接」查看接管确认。确认前请保留当前代理。');
    else if(!s.running)summary('info','power','星轨内核尚未启动',s.owner==='off'?
      '在概览选好线路，点「连接」即可开始。无需先开启其他代理。':'选好线路并启动内核，再核对系统代理。');
    else if(s.listenerKnown===true&&!live)summary('wait','info','星轨监听端口未就绪','请先检查内核状态和端口占用，暂时保留原有代理。');
    else if(s.owner==='off'&&live)summary('info','globe','星轨已就绪，系统代理未开启',
      s.tun?'当前 TUN 已开启。使用虚拟网卡时，系统代理可以保持关闭。':'回到概览点「连接」，按提示启用星轨。无需先开启其他代理。');
    else summary('wait','info','暂时无法确认接管状态','端口和接管记录还未全部核实，请稍后重新检查。');
    list.replaceChildren();
    const special=[s.pac===true?'PAC 脚本':'',s.autoDetect===true?'自动检测':''].filter(Boolean).join(' · ');
    row('system','globe','系统代理',name(s.owner)+(validPort(s.systemPort)?'  ·  '+s.systemPort:''),
      special||(!validPort(s.systemPort)&&s.proxyOn===true?'已启用手动代理':''),
      certain?'good':problem||noAdmin||s.owner==='missing'?'wait':'');
    row('orbit','pulse','星轨端口',live?s.port+'  ·  '+count(s.clientCount):s.running?s.listenerKnown?'未在监听':'尚未核实':'未启动',
      s.tun?'TUN 已开启':'',live?'':'wait');
    if(prior){
      const what={current:'当前端口',lease:'接管前端口',observed:'上次端口',vergeDefault:'Verge 端口'}[s.previousSource];
      const label=s.previousSource==='vergeDefault'?'Clash Verge':name(s.previousOwner);
      const compare=same?(' · 延续 '+s.previousKept+'，新见 '+s.previousNew):retained?' · 再次检查可对比':'';
      row('previous','link',what,s.previousPort+'  ·  '+count(s.previousCount),label+compare,retained&&certain&&(!same||s.previousNew>0)?'wait':'');
      if(live)row('upstream','branches','星轨 → '+s.previousPort,
        attributed?(linked?count(s.upstreamCount):'未见 TCP 连接'):'尚未核实',linked?'含星轨兼容组件':'',linked?'wait':'');
    }
    row('dns','signal','出口网卡 DNS',localDns?'含本机回环地址':virtualDns?'含测试网段地址':
      s.dnsPath==='other'?'未见回环或测试网段':'尚未核实',
      dnsHint?(systemDns?'星轨当前使用系统 DNS':'请核对本机解析服务'):'',dnsHint?'wait':'');
    const login={own:'当前版本',old:'仍指向旧版',disabled:'已在系统中禁用',off:'未开启',other:'其他启动项',missing:'目标文件不存在'}[s.login]||'尚未核实';
    const ver=/^\d{1,4}(\.\d{1,4}){2}$/.test(s.loginVersion||'')?' '+s.loginVersion:'';
    row('login','power','登录时启动',login+(['own','old'].includes(s.login)?ver:''),'',['old','missing','other'].includes(s.login)?'wait':'');
    const run=v=>v===true?'运行中':v===false?'未发现':'未知';
    row('others','stack','其他进程','Verge '+run(s.vergeRunning)+' · Mihomo '+run(s.mihomoRunning),'');
    if(ticket>0)offerApps(s,ticket,certain);
    notes.textContent=(same?'与 '+clock(s.comparedAt)+' 对比。':'')+
      '仅核对本机 TCP 和 IPv4 出口网卡 DNS，无法据此确认原代理参与转发。';
    if(!m?.has&&!m?.locked&&!m?.parallel)next('subs','管理配置');
    else if(!live||problem)next('home','回到概览');
    else if(originMissing)next('migration','迁移助手');
    else if(linked)next('connections','查看星轨连接');
    else if(certain&&dnsHint&&systemDns&&!m?.busy&&!m?.parallel&&!m?.locked&&!m?.s?.testing&&!m?.s?.fault&&!m?.s?.runtimeMissing)
      next('editNetwork','网络与规则');
    else if(external||s.owner==='off'&&!s.tun)next('home','回到概览');
    else if(certain&&['old','other','missing'].includes(s.login))next('preferences','启动设置');
    else if(certain&&retained)next('connections','查看星轨连接');
    else if(m?.running&&!m.s?.testing&&!m?.parallel)next('readiness','接管检查');
    else next('home','回到概览');
  }
  function unlockButton(){
    clearTimeout(releaseTimer);const d=unlock-performance.now();
    again.disabled=!!expected||!!appTicket||d>0;
    if(d>0)releaseTimer=setTimeout(unlockButton,d+5);
  }
  function complete(){
    expected=0;clearTimeout(fallback);box.removeAttribute('aria-busy');unlockButton();
  }
  function request(){
    if(!box.open||!capable||!visible||expected||appTicket)return;
    clearApps();scroll.scrollTop=0;
    clearTimeout(delayed);const delay=unlock-performance.now();
    time.textContent='';list.replaceChildren();notes.textContent='';next();
    summary('info','repeat','正在检查本机状态','核对 Windows 系统代理、端口连接、网卡 DNS 和登录启动项。');
    again.disabled=true;box.setAttribute('aria-busy','true');
    if(delay>0){delayed=setTimeout(request,delay+10);return}
    expected=++sequence;frameKey=current();unlock=performance.now()+1350;
    fallback=setTimeout(()=>{if(expected){complete();unavailable('本次检查没有响应','请确认星轨在前台，然后重新检查。')}},7000);
    post({type:'independence',action:'inspect',ticket:expected});
  }
  function dismiss(restore=true){
    clearApps();
    clearTimeout(delayed);clearTimeout(fallback);clearTimeout(releaseTimer);expected=0;frameKey='';
    if(box.open)box.close();box.removeAttribute('aria-busy');list.replaceChildren();title.textContent='';detail.textContent='';notes.textContent='';time.textContent='';
    if(restore&&focus?.isConnected)focus.focus({preventScroll:true});focus=null;schedule('independence');
  }
  function open(){
    if(!capable||!visible||document.querySelector('dialog[open]'))return;
    focus=document.activeElement;box.showModal();heading.focus({preventScroll:true});scroll.scrollTop=0;request();schedule('independence');
  }
  function sync(allowed){
    visible=allowed&&capable;
    entry.toggleAttribute('hidden',!visible);
    if(!box.open)return;
    if(!visible){dismiss(false);return}
    if(frameKey&&frameKey!==current()){
      complete();unavailable('运行状态已变化','请重新检查，以当前的端口和代理设置为准。');
    }
  }
  function receive(m){
    if(m?.type==='windowState'){
      capable=m.localCheck===true;
      if(box.open&&(!capable||m.hidden||m.compact||m.fullscreen))dismiss(false);
      return false;
    }
    if(m?.type==='independenceAppsResult'){showApps(m);return true}
    if(m?.type!=='independenceResult')return false;
    if(box.open&&expected>0&&expected===m.ticket){
      complete();
      if(!m.state||m.error)unavailable('暂时无法读取本机状态','请回到星轨主窗口，稍后再试。');
      else draw(m.state,m.canInspectApps===true?m.ticket:0);
    }
    return true;
  }
  box.addEventListener('cancel',e=>{e.preventDefault();dismiss()});
  box.addEventListener('close',()=>{if(!box.open)clearApps()});
  document.addEventListener('visibilitychange',()=>{if(document.hidden&&source)clearApps()});
  window.addEventListener('blur',()=>{if(!result.hidden)clearApps()});
  return {open,receive,sync,available:()=>capable};
};

