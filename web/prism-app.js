'use strict';
window.OrbitPrism=Object.freeze({mount(env){
  const {host,client,map,chart,mini,post,notify,nice,read,navigate,show,format,pauseRender,openObserver,openCommands}=env;
  const root=document.getElementById('o5prism'),$=s=>root.querySelector(s),id=s=>document.getElementById(s);
  const art=window.PrismArt,icon=window.PrismIcon,win=$('.pm-window'),rail=$('.pm-rail'),main=$('.pm-main'),screen=$('.pm-screen');
  const system=matchMedia('(prefers-color-scheme: dark)'),names={home:'概览',routes:'全部线路',subs:'订阅',activity:'网络活动',hub:'控制中心',settings:'设置'};
  const navIcons={home:'home',routes:'globe',subs:'stack',activity:'pulse',advanced:'gauge',hub:'hub'};
  const proLabel='专业视图';
  const modes=['rule','global','direct'],colors={light:'浅色',dark:'深色',system:'跟随系统'};
  const defaults={theme:'light',fold:false,grid:true,path:true,plane:true,light:true};
  let prefs={...defaults},page='home',overlayName='',focusReturn=null,legacy=false,hidden=false,modelValue=null,queued=false,animTimer=0;
  let paneKey='',lastLight=null,waitingMigration=false,expertHome=false,inSync=false,timer=0;
  const make=(tag,cls,value)=>{const el=document.createElement(tag);if(cls)el.className=cls;if(value!=null)el.textContent=value;return el};
  const label=(el,value)=>{const s=value==null?'':String(value);if(el&&el.textContent!==s)el.textContent=s};
  const btn=(cls,act,name)=>{const b=make('button',cls);b.type='button';if(act)b.dataset.act=act;if(name)b.setAttribute('aria-label',name);return b};
  const settingKey='orbit.prism.preferences.5';
  try{const p=JSON.parse(localStorage.getItem(settingKey)||'{}');
    if(Object.hasOwn(colors,p.theme))prefs.theme=p.theme;
    for(const k of Object.keys(defaults))if(typeof defaults[k]==='boolean'&&typeof p[k]==='boolean')prefs[k]=p[k];
  }catch{}
  function save(){try{localStorage.setItem(settingKey,JSON.stringify(prefs))}catch{notify('本次更改仅在当前窗口有效。','warn')}}
  const model=()=>modelValue,view=()=>page,overlay=()=>overlayName;
  const dark=()=>prefs.theme==='system'?system.matches:prefs.theme==='dark';
  const blocked=()=>!!document.querySelector('dialog[open]');
  function showing(){
    const v=read();
    return !expertHome&&v.mainPage==='overview'&&!v.editing&&!v.practice&&!v.sample&&!v.observer&&!v.link&&!v.mini;
  }
  const cat=window.PrismCatalog({client,notify,changed:()=>schedule('catalog')});
  const tools={root,cat,client,chart,art,model,btn,make,icon,label,nice,view,go,action,popup,overlay,notify,read,format};
  const metrics=window.PrismNetwork(tools),routes=window.PrismRoutes(tools);
  const updates=window.PrismUpdates({root,post,icon,make,art,dark,notify,schedule});
  const storage=window.PrismStorage({root,post,icon,make,art,dark,notify,schedule});
  const center=window.PrismCenter({...tools,post,dark,schedule});
  const independence=window.PrismIndependence({root,post,icon,make,model,action,schedule});
  const lineCheck=window.PrismLineCheck({...tools,post,schedule,search:routes.search});
  const desktopTools={...tools,post,dark,schedule};
  const panels={ruleLab:window.PrismRuleLab(desktopTools),profileCompare:window.PrismProfileCompare(desktopTools),
    appTraffic:window.PrismAppTraffic(desktopTools)};
  const workspace=Object.values(panels);
  const enabled=(name,m=modelValue)=>!!panels[name]?.available()&&!!m?.s&&!m.parallel&&
    !m.locked&&!m.s.fault&&!m.s.runtimeMissing&&!m.s.testing;
  const available=(name,m=modelValue)=>Object.hasOwn(panels,name)?enabled(name,m):
    name==='lineCheck'?lineCheck.available(m):name==='independence'?independence.available():
    name==='storage'?storage.available():name==='center'?center.available():name==='softwareUpdate'?updates.available():
    name==='ruleEdit'?!!client.ruleEdit&&!client.private:false;
  const hub=window.PrismHub({...tools,available,metrics});
  const globe=window.PrismGlobe($('.pm-world'),{badge:art.badge,clock:art.clock,origin:()=>action('origin'),city:()=>action('city')});
  for(const a of root.querySelectorAll('[data-icon]')){const [n,s]=a.dataset.icon.split(':');a.innerHTML=icon(n,Number(s)||20)}
  for(const [key,g] of Object.entries(navIcons)){
    const title=key==='advanced'?proLabel:names[key];
    const b=btn('pm-navrow',key,title);b.innerHTML=icon(g,21);b.append(title);
    if(key==='routes'||key==='subs')b.append(make('em'));
    const shortcut=Object.keys(navIcons).indexOf(key)+1;
    b.setAttribute('aria-keyshortcuts','Control+'+shortcut);b.title=title+'　Ctrl+'+shortcut;
    $('.pm-tabs').append(b);
  }
  const brand=make('img','prism-pro-logo');brand.alt='';brand.draggable=false;document.querySelector('#top .brand').prepend(brand);
  const professional=window.PrismProfessional({art,icon,chart,map,read,openCenter,openHub,
    openOverview:()=>navigate('overview',false,true),
    toggleTheme:()=>{if(!blocked()){prefs.theme=dark()?'light':'dark';save();sync()}}});
  // The connection page may hand off a single target already revealed by the
  // user. Never retain a pending target across an async callback or reload.
  function canUseConnectionLab(){
    const s=client.state,v=read();
    return !!(s?.running&&s.engine==='native'&&!s.pending&&!s.uncertain&&!s.fault&&
      !s.runtimeMissing&&!s.libraryClosed&&!client.private&&!s.busy&&!client.inFlight&&
      v.mainPage==='connections'&&!v.mini&&!v.observer&&!v.sample&&!v.editing&&!v.shellHidden&&
      !document.hidden&&panels.ruleLab?.available());
  }
  if(client.connections)client.connections.labLink={
    available:canUseConnectionLab,
    open(seed){
      if(!canUseConnectionLab()||blocked()||!seed?.host)return false;
      const {epoch,profileId}=client.state;
      navigate('overview');sync();
      if(!showing()||!enabled('ruleLab')||epoch!==client.state?.epoch||profileId!==client.state?.profileId)return false;
      panels.ruleLab.open(seed);return !!id('pmRuleLab')?.open;
    }
  };
  function openHub(){
    if(!hub||blocked()||hidden||document.hidden||read().mini||read().editing)return;
    if(!showing()){navigate('overview');sync()}
    if(showing())go('hub');
  }
  function workspaceCommands(){
    // The professional view pauses home rendering. Evaluate the current
    // client state instead of an old home projection while searching.
    const s=client.state,v=read();
    if(!s||s.parallel||s.testing||s.runtimeMissing||hidden||document.hidden||v.shellHidden||
       v.mini||v.editing||v.observer||v.practice||v.sample||v.link||client.private)return [];
    const current={s,parallel:false,locked:!!s.libraryClosed,empty:!s.profiles?.length,busy:!!(s.busy||client.inFlight)};
    return hub.commands(current,openCommand);
  }
  function openCommand(name){
    if(blocked()||!workspaceCommands().some(item=>item.id==='workspace:'+name))return;
    if(name==='hub'){openHub();return}
    if(!showing()){navigate('overview');sync()}
    else sync();
    if(!showing()||blocked()||!workspaceCommands().some(item=>item.id==='workspace:'+name))return;
    action(name);
  }
  function openCenter(section='transfer'){
    if(blocked()||!center.available()||client.state?.parallel||client.state?.testing)return;
    if(!showing()){navigate('overview');sync()}
    if(showing())center.open(section);
  }
  function theme(){
    const night=dark(),name=night?'dark':'light';
    if(lastLight!==night){
      lastLight=night;post({type:'window',action:'appearance',dark:night});root.dataset.dark=night?'1':'0';
      document.body.dataset.prismTheme=name;document.body.style.colorScheme=name;
      const logo=art.logo(night);brand.src=logo;
      for(const img of root.querySelectorAll('[data-brand]'))img.src=logo;
      const b=$('.pm-theme');b.innerHTML=icon(night?'sun':'moon',21);
      b.title=night?'切换为浅色外观':'切换为深色外观';b.setAttribute('aria-label',b.title);
      paneKey='';
    }
    root.dataset.steady=read().reduced?'1':'0';
  }
  function updateModel(){
    const v=read(),s=client.state,rows=cat.rows(),running=!!s?.running,parallel=!!s?.parallel;
    metrics.decorate(rows);
    for(const r of rows){
      if(r.protocol)r.protocol=({vmess:'VMess',vless:'VLESS',trojan:'Trojan',http:'HTTP',https:'HTTPS',socks:'SOCKS',socks5:'SOCKS5',ss:'SS',hysteria2:'Hysteria 2',anytls:'AnyTLS',tuic:'TUIC'})[r.protocol.toLowerCase()]||r.protocol;
    }
    const profile=running?s.profiles.find(p=>p.id===s.profileId):client.profile;
    const has=!!profile,locked=!!s?.libraryClosed,empty=!s?.profiles?.length;
    const busy=!s||!!(s.busy||client.inFlight||s.operation==='start'||s.operation==='stop');
    const idleRow=has?rows.find(r=>r.id===profile.id&&r.selected):null;
    const path=running?(s.mode==='rule'&&s.defaultTarget?s.defaultPath:s.route):null;
    const direct=running&&(s.mode==='direct'||path?.at(-1)==='DIRECT');
    const selected=running?(s.mode==='rule'&&s.defaultTarget?path?.at(-1)||s.defaultTarget:path?.at(-1)||s.selected):profile?.selected;
    let active=rows.find(r=>r.active)||null,current=running?active:idleRow;
    if(!current&&has&&selected&&!s.uncertain&&!direct&&!s.balanced&&!profile.groupCount)current={name:selected,source:profile.name,id:profile.id};
    if(running&&(!active&&s.balanced||direct||s.uncertain))current=null;
    const snap=v.snapshot,located=running&&snap.Mode==='global'&&s.mode==='global'&&!snap.Error&&
      snap.Node&&current&&current.name===snap.Node&&v.exit&&map.target&&!map.target.estimated?map.target:null;
    const origin=art.origin(map.origin),dest=current?art.destination(current,located):null;
    const duplicates=new Set(),seen=new Set();
    for(const r of rows){const n=nice(r.name);if(seen.has(n))duplicates.add(n);seen.add(n)}
    const activePath=!!(running&&!direct&&current&&!s.uncertain&&(active||located)&&!snap.Error);
    let cta='quick',hero='',status='',source='',tone='idle',intro=false,canHero=true;
    if(!s){hero=host?'星轨':'请从星轨应用打开';status=host?'正在读取本机状态':'浏览器无法访问本机内核';cta='';canHero=false}
    else if(parallel){hero='并行只读';status='主窗口正在运行';source='不读取配置';cta='advanced'}
    else if(s.runtimeMissing){hero='离线体验';status='运行组件不完整';source='仅查看地图';cta='advanced'}
    else if(s.fault){hero='检查本机配置';status='配置读取异常';source='查看详情';cta='profiles';tone='warn'}
    else if(locked){hero='打开代理库';status='配置库尚未打开';source='系统代理保持原状';intro=true;cta='library';canHero=!busy}
    else if(empty){hero=s.canImportOrbit4?'导入星轨 4 配置':'添加订阅';status=s.canImportOrbit4?'已有本机配置可导入':'还没有线路';source='内核未启动';intro=true;cta=s.canImportOrbit4?'migrate':'add';canHero=!busy}
    else {
      hero=direct?'直连模式':s.uncertain?'正在核对线路':nice(current?.name||selected||'')||profile?.name||'选择线路';
      source=[current?.transport,profile?.name].filter(Boolean).join(' · ');tone=running?'ok':'idle';
      status=!running?'未启动':s.lease==='owned'?'系统代理已接管':s.tun?.active?'TUN 已启用':'内核运行中';
      if(running&&s.lease==='external'&&!s.tun?.active){status='其他代理生效';tone='warn'}
      if(running&&s.trial?.active&&s.lease==='owned'){status='系统代理试运行中';tone='ok'}
      if(running&&s.mode==='rule'&&!direct)source='默认出口 · '+source;
      if(!running&&has&&profile.available===0){tone='warn';status='暂无支持的线路';cta='profiles'}
      if(s.uncertain){status='出口待确认';tone='warn'}
      if(running&&snap.Error){status='内核状态待核对';tone='warn'}
    }
    if(s?.operation){const name={start:'正在启动',stop:'正在停止',takeover:'正在检查系统代理',restore:'正在恢复原代理',pick:'正在切换',importOrbit4:'正在导入本机配置',openLibrary:'正在打开代理库'}[s.operation];if(name){status=name;tone='wait'}}
    if(s?.lease==='conflict'||s?.lease==='recoverable'){status=s.lease==='conflict'?'系统代理已变化':'有代理设置待恢复';tone='warn'}
    if(s?.testing&&!running&&!has&&!locked&&!s?.fault&&!s?.runtimeMissing)source='隔离测试环境';
    const profiles=s?.profiles||[],loading=cat.loading();
    return {s,rows,profile,profiles,has,locked,parallel,empty,running,direct,busy,active,current,selected,duplicates,dark:dark(),origin,dest,activePath,
      cta,hero,status,source,tone,intro,canHero,loading};
  }
  function nav(){
    const {s,profiles,rows,loading,parallel}=model(),short=innerWidth<830;
    const collapsed=prefs.fold||short&&!win.classList.contains('pm-force-rail');
    win.classList.toggle('pm-compact',collapsed);win.dataset.page=page;
    rail.inert=collapsed||['quick','menu','origin'].includes(overlayName);
    for(const b of rail.querySelectorAll('.pm-navrow')){
      const key=b.dataset.act;if(key===page)b.setAttribute('aria-current','page');else b.removeAttribute('aria-current');
      if(key==='routes'||key==='subs'){
        const number=key==='subs'?profiles.length:profiles.reduce((sum,p)=>sum+(Number.isFinite(p.count)?p.count:0),0)||rows.length;
        label(b.querySelector('em'),s&&!s.libraryClosed&&!parallel?String(number):'');
      }
    }
    const h=$('.pm-page-title');h.hidden=page==='home';label(h,names[page]);
    $('.pm-hub-toggle').hidden=!hub||!collapsed||page==='hub';
    $('.pm-system').hidden=page!=='home';$('.pm-segments').hidden=page!=='home';
    $('.pm-overview').hidden=page!=='home';screen.hidden=page==='home';
    $('[data-act=mini]').disabled=parallel;$('[data-act=mini]').title=parallel?'并行窗口不支持迷你监控':'迷你监控  Ctrl+M';
    const close=$('[data-act=close]'),original=document.querySelector('[data-win=close]');
    close.title=original?.title||'关闭窗口';close.setAttribute('aria-label',close.title);
    const max=$('[data-act=expand]');max.title=document.querySelector('[data-win=maximize]')?.title||'最大化';max.setAttribute('aria-label',max.title);
    $('.pm-find').title='快速切换线路  Ctrl+K';$('.pm-find').setAttribute('aria-busy',String(loading));
  }
  function hero(){
    const m=model(),{s,profile,busy,running,parallel,locked}=m;
    const engine=$('.pm-engine'),on=s?.lease==='owned',toggle=$('.pm-switch'),sys=id('systemProxy');
    toggle.setAttribute('aria-checked',String(on));toggle.setAttribute('aria-busy',sys.getAttribute('aria-busy')||'false');
    for(const b of root.querySelectorAll('[data-act="toggle"]')){
      b.disabled=!s||parallel||(!on&&locked)||sys.disabled;
      b.title=parallel?'并行只读窗口保持原系统设置':s?.trial?.active?'打开试运行，选择恢复原设置或正式使用':s?.lease==='external'?'Windows 正在使用其他代理，星轨未接管':sys.title||'启动内核后可选择接管 Windows 系统代理';
    }
    const actionName={conflict:'检查代理',recoverable:'恢复代理',unsupported:'系统代理受限'}[s?.lease]||'系统代理';
    label($('.pm-system-label'),actionName);
    engine.hidden=page!=='home'||!m.has||parallel||!!s?.runtimeMissing||!!s?.fault;
    const engineTitle=running?'停止内核':'启动内核';
    engine.disabled=!!id('powerToggle').disabled||!s;
    if(engine.dataset.engineAction!==engineTitle){
      engine.dataset.engineAction=engineTitle;engine.innerHTML=icon('power',15);engine.append(make('span','',engineTitle));engine.setAttribute('aria-label',engineTitle);
    }
    engine.dataset.running=running?'1':'0';engine.title=running?'停止星轨内核  ·  本机端口 '+s.port:'仅启动本机内核，系统代理保持原状';
    const idx=modes.indexOf(s?.mode||'rule'),seg=$('.pm-segments');seg.style.setProperty('--pm-mode',String(Math.max(0,idx)));
    $('.pm-moving').hidden=!!s?.uncertain;
    for(const b of seg.querySelectorAll('[data-mode]')){
      const i=+b.dataset.mode,legacyControl=document.querySelector('[data-client-mode="'+modes[i]+'"]');
      b.setAttribute('aria-pressed',String(i===idx&&!s?.uncertain));
      b.disabled=!s||busy||locked||parallel||!!s.fault||!!s.runtimeMissing||!!legacyControl?.disabled;
      if(s?.trial?.active||s?.trial?.phase==='starting')b.title='试运行期间保留当前分流模式';
      else if(b.title==='试运行期间保留当前分流模式')b.removeAttribute('title');
    }
    const name=$('.pm-node'),status=$('.pm-status'),source=$('.pm-source'),tip=m.current?.name||m.hero;
    label(name.querySelector('strong'),m.hero);name.title=m.cta==='quick'?tip+'  ·  选择线路':m.hero;
    name.setAttribute('aria-label',name.title);name.disabled=!m.canHero;name.dataset.intro=m.intro?'1':'0';
    if(name.dataset.iconUsed!==m.cta){name.querySelector('span').innerHTML=icon(m.cta==='quick'?'down':m.intro?'arrow':'chevron',17);name.dataset.iconUsed=m.cta}
    name.querySelector('span').hidden=!m.cta;
    label(status,m.status);$('.pm-caption').dataset.tone=m.tone;
    label(source,m.source);source.title=m.source;source.hidden=!m.source;$('.pm-detail i').hidden=!m.source;
    $('.pm-detail').title=m.dest?[m.dest.hint,m.origin?.hint,s?.mode==='rule'?'每条连接按规则决定实际出口':''].filter(Boolean).join(' · '):m.status;
  }
  function globeState(){
    const m=model(),v=read(),paused=hidden||document.hidden||!showing()||page!=='home'||blocked()||['quick','menu','origin'].includes(overlayName);
    if(paused){globe.pause(true);return}
    globe.update({origin:m.origin?.approx?{...m.origin,name:m.origin.name+' · 示例'}:m.origin,destination:m.dest,dark:m.dark,steady:v.reduced||!v.prefs.animate,active:m.activePath,grid:prefs.grid,showPath:prefs.path,showLight:prefs.light,plane:prefs.plane,detail:overlayName==='city'&&innerWidth>=1010});
    globe.pause(false);
  }
  function section(body,title){
    if(title)body.append(make('h3','pm-section-title',title));
    const g=make('div','pm-group');body.append(g);return g;
  }
  function item(group,g,title,act,sub='',tone=''){
    const b=btn('pm-listrow '+(sub?'pm-subrow':'pm-prefrow'),act,title),ico=make('span','pm-preficon '+(tone?'pm-pref-'+tone:''));
    ico.innerHTML=icon(g,17);b.append(ico);const col=make('span','pm-colum');col.append(make('b','pm-ell',title));if(sub)col.append(make('small','pm-ell',sub));b.append(col);
    b.insertAdjacentHTML('beforeend',icon('chevron',15));group.append(b);return b;
  }
  function infoPane(hash){
    if(paneKey===hash)return null;paneKey=hash;
    const top=screen.firstElementChild?.scrollTop||0,body=make('div','pm-scroll pm-info-scroll');
    screen.replaceChildren(body);queueMicrotask(()=>{if(body.isConnected)body.scrollTop=top});return body;
  }
  function subs(){
    const {s,profiles,profile,running,locked,parallel,busy}=model();
    const body=infoPane(JSON.stringify(['subs',s?.canImportOrbit4,enabled('profileCompare'),profiles.map(p=>[p.id,p.updated,p.name,p.count,p.available,p.selected,p.review,p.interval,p.expire,p.total,p.used,p.refresh]),running,profile?.id,parallel,locked,s?.testing,s?.runtimeMissing,s?.fault,busy]));
    if(!body)return;
    const group=section(body,profiles.length?'我的配置':'本机配置库');
    if(!s||parallel||s.fault||s.runtimeMissing||locked){
      item(group,'stack',!s?'正在读取本机状态':parallel?'并行只读':s.fault?'配置读取异常':s.runtimeMissing?'组件不完整':'打开本机代理库',locked?'library':'advanced',locked?'确认后在本机打开加密的配置库':'查看运行状态和可用工具').disabled=!s||busy;return;
    }
    if(!profiles.length){
      if(s.canImportOrbit4)item(group,'download','从星轨 4 导入','migrate','本机复制并重新加密，不会启动内核或接管系统代理','purple').disabled=busy;
      item(group,'plus','添加订阅或文件','add','支持订阅地址、本地文件或粘贴配置').disabled=busy;
      if(!s.testing)item(group,'stack','从 Clash Verge 导入','verge','选择配置与订阅来源，或只导入当前运行配置','teal').disabled=busy;
    }
    for(const p of profiles){
      const details=[p.remote?'订阅':'本地',p.count+' 条线路',p.groupCount?p.groupCount+' 个策略组':'',p.review?'待检查':p.interval?'每 '+p.interval+' 小时更新':'',p.expire>0?new Date(p.expire).toLocaleDateString('zh-CN')+(p.expire<Date.now()?' 已过期':' 到期'):''].filter(Boolean);
      const b=item(group,p.remote?'link':'stack',p.name,'profile',details.join(' · '),p.remote?'':'teal');b.dataset.id=p.id;b.title=p.name;
      if(p.id===profile?.id)b.insertBefore(make('span','pm-stamp',running?'运行中':'已选'),b.lastChild);
      const status=client.refreshLabel(p);
      if(status){
        const wrap=make('span','pm-refresh');wrap.dataset.tone=status.warn?'wait':'ok';
        wrap.append(make('span','',status.label));wrap.title=status.label;
        b.querySelector('.pm-colum').append(wrap);b.setAttribute('aria-label',p.name+'，'+status.label);
      }
      if(p.total>0&&p.used>=0&&Number.isFinite(p.used)&&Number.isFinite(p.total)){
        const info=make('span','pm-quota'),bar=make('progress');
        bar.max=p.total;bar.value=Math.min(p.total,p.used);bar.dataset.low=p.used/p.total>=.9?'1':'0';
        bar.setAttribute('aria-label','订阅流量已用 '+Math.round(p.used/p.total*100)+'%');
        const bytes=n=>{const scale=Math.min(4,Math.floor(Math.log2(Math.max(1,n))/10));return +(n/(1024**scale)).toFixed(1)+' '+['B','KB','MB','GB','TB'][scale]};
        info.append(bar,bytes(p.used)+' / '+bytes(p.total));b.querySelector('.pm-colum').append(info);
      }
    }
    const admin=section(body,'管理');
    if(profiles.length){
      if(enabled('profileCompare'))item(admin,'compare','配置对比','profileCompare','比较两份配置，或查看同一订阅的历史版本','purple').setAttribute('aria-haspopup','dialog');
      item(admin,'plus','添加订阅或文件','add').disabled=busy;
      if(!s.testing)item(admin,'stack','从 Clash Verge 导入','verge','选择配置与订阅来源，或只导入当前运行配置','teal').disabled=busy;
    }
    item(admin,'stack','代理、规则与策略组','profiles','管理配置、更新订阅、测速或切换当前配置','purple');
    if(!running&&!s.testing)item(admin,'pulse','只读监控 Clash Verge','observer','单独授权查看现有线路与流量','teal').disabled=busy;
    body.append(make('p','pm-endnote','配置和订阅地址加密保存在本机。点击配置可进入管理页面。'));
  }
  function settings(){
    const {s,parallel,locked,busy}=model();
    const canCheck=independence.available()&&!parallel,canCompare=lineCheck.available();
    const canStore=storage.available()&&!parallel,canManage=center.available()&&!parallel;
    const canEdit=s&&!parallel&&!locked&&!s.fault&&!s.runtimeMissing;
    const backup=canEdit&&s.standby&&s.engine==='native'&&!s.testing?s.standby:null;
    const body=infoPane(JSON.stringify(['settings',parallel,canCheck,canCompare,canStore,canManage,enabled('ruleLab'),enabled('appTraffic'),enabled('profileCompare'),!!canEdit,!!backup,backup?.phase,backup?.continuous,backup?.transfers]));
    if(body){
      const look=section(body,'澄境外观'),style=make('div','pm-listrow pm-prefrow'),ico=make('span','pm-preficon pm-pref-purple');
      ico.innerHTML=icon('paint',17);style.append(ico,'外观');
      const choice=make('div','pm-choice');for(const [key,n] of Object.entries(colors)){const b=btn('','color',n);b.textContent=n;b.dataset.color=key;choice.append(b)}
      style.append(choice);look.append(style);
      for(const [key,text,g,color] of [['grid','经纬网','globe',''],['path','线路轨迹','pulse','teal'],['plane','航线飞机','plane','purple'],['light','夜间城市灯光','moon','gold']]){
        const b=item(look,g,text,'preference','',color);b.dataset.pref=key;b.setAttribute('role','switch');b.lastChild.remove();b.append(make('span','pm-switch'));
      }
      if(canCheck||canEdit||canManage){
        const network=section(body,'连接');
        if(canManage){
          item(network,'shield','接管与诊断','center','迁移配置、试运行或正式切换系统代理').setAttribute('aria-haspopup','dialog');
          item(network,'repair','网络恢复','repair','恢复原代理、检查临时网卡和清理星轨 DNS 缓存','teal').setAttribute('aria-haspopup','dialog');
        }
        if(canCheck)item(network,'pulse','独立运行检查','independence','核对系统代理、其他端口的连接和登录启动项','teal').setAttribute('aria-haspopup','dialog');
        if(canCompare)item(network,'plane','线路优选','lineCheck','最多六条线路，单轮快测或三轮比对','purple').setAttribute('aria-haspopup','dialog');
        if(canEdit)item(network,'globe','网络与规则','editNetwork','本机端口、DNS、TUN 例外与分流');
        if(enabled('ruleLab'))item(network,'branches','分流实验室','ruleLab','在本机预演分流，比较规则草稿','purple').setAttribute('aria-haspopup','dialog');
        if(enabled('appTraffic'))item(network,'appgraph','应用流量','appTraffic','查看每个应用的速率与用量','teal').setAttribute('aria-haspopup','dialog');
        if(enabled('profileCompare'))item(network,'compare','配置对比','profileCompare','比较订阅和历史版本','gold').setAttribute('aria-haspopup','dialog');
        if(backup){
          const note=backup.continuous&&backup.enabled&&['armed','checking','cooldown','switching'].includes(backup.phase)?
            (backup.phase==='cooldown'?'持续守护 · 冷却中':'持续守护中')+(backup.transfers?' · 已切换 '+backup.transfers+' 次':''):'设置备用顺序，选择切换一次或持续守护';
          item(network,'repeat','备用线路','standby',note,'purple');
        }
      }
      const system=section(body,'星轨');
      item(system,'origin','地图起点','origin');
      item(system,'mini','迷你监控','mini','','teal').disabled=model().parallel;
      updates.settings(item(system,'download','软件更新','softwareUpdate'));
      if(canStore)item(system,'disk','版本与存储','storage','管理已安装的版本、桌面入口和更新缓存','teal').setAttribute('aria-haspopup','dialog');
      item(system,'cog','更多设置','preferences','启动、托盘、热键、监测与进阶地图','purple');
      item(system,navIcons.advanced,proLabel,'advanced','查看完整的监控台和所有工具');
      body.append(make('p','pm-endnote','星轨 6.0.0  ·  澄境'));
    }
    for(const b of screen.querySelectorAll('[data-color]'))b.setAttribute('aria-pressed',String(prefs.theme===b.dataset.color));
    for(const b of screen.querySelectorAll('[data-pref]')){const k=b.dataset.pref,on=String(prefs[k]);b.setAttribute('aria-checked',on);b.lastChild.setAttribute('aria-checked',on);b.disabled=k==='plane'&&!prefs.path}
    for(const a of ['editNetwork','standby']){
      const b=screen.querySelector('[data-act="'+a+'"]');if(b)b.disabled=!!busy||!!id(a==='editNetwork'?'editNetwork':'standby4')?.disabled;
    }
    const last=screen.querySelector('[data-act=origin]');if(last){
      let val=last.querySelector('.pm-settingval');if(!val){val=make('span','pm-settingval pm-ell');last.insertBefore(val,last.lastChild)}
      label(val,client.getOrigin());
    }
  }

  function go(name,seed){
    if(!Object.hasOwn(names,name))return;
    if(page==='hub')hub?.leave();
    const prev=page;popup('',false);page=name;paneKey='';screen.replaceChildren();
    if(innerWidth<830)win.classList.remove('pm-force-rail');
    if(page==='home'&&prev==='home')globe.center();
    sync();
    if(name==='routes'){routes.listStart(screen,seed);lineCheck.sync(showing()&&!hidden&&!document.hidden)}
    if(name==='activity')metrics.activity(screen,seed,enabled('appTraffic'));
    if(prev!==page&&!read().reduced){
      const el=name==='home'?$('.pm-overview'):screen;
      el.animate?.([{opacity:.5,transform:'translateY(6px)'},{opacity:1,transform:'none'}],{duration:210,easing:'cubic-bezier(.2,.75,.24,1)'});
    }
  }
  function popup(next='',restore=true){
    const prev=overlayName;
    if(prev===next)return;
    if(!prev&&next)focusReturn=document.activeElement;
    overlayName=next;
    if(prev==='quick')routes.clearQuick();
    const tight=innerWidth<1010;
    $('.pm-origin-shade').hidden=next!=='origin';$('.pm-menu-shield').hidden=next!=='menu';$('.pm-switcher').hidden=next!=='quick';
    $('.pm-veil').hidden=!(next==='city'&&tight);
    $('.pm-map-card').hidden=next!=='city';win.dataset.city=next==='city'?'1':'0';
    for(const b of [$('.pm-node'),$('.pm-find')])b.setAttribute('aria-expanded',String(next==='quick'));
    $('[data-act=extras]').setAttribute('aria-expanded',String(next==='menu'));
    main.inert=next==='menu'||next==='quick'||next==='origin';
    rail.inert=main.inert||win.classList.contains('pm-compact');
    $('.pm-traffic').inert=main.inert;
    if(!next&&prev){if(restore&&focusReturn?.isConnected&&root.contains(focusReturn))focusReturn.focus({preventScroll:true});focusReturn=null}
    if(modelValue){
      globeState();
      updates.sync(showing()&&!hidden&&!document.hidden&&!modelValue.parallel,page==='home'&&!!modelValue.s&&!overlayName);
    }
  }
  function coord(point){
    const fmt=(v,a,b)=>Math.abs(v).toFixed(3)+'°'+(v<0?b:a);
    return fmt(point.lat,'N','S')+'   '+fmt(point.lon,'E','W');
  }
  const cityInput=$('.pm-place-search input'),cityList=$('.pm-cities-list');
  function showCities(){
    const input=cityInput.value,choices=map.originOptions(input);
    $('.pm-place-search .pm-xinput').hidden=!input;
    cityList.replaceChildren();cityList.scrollTop=0;
    cityList.classList.toggle('pm-coordinates',!!input.trim());
    for(const pt of choices){
      const current=!map.origin.example&&pt.name===map.origin.name&&Math.abs(pt.lat-map.origin.lat)<.000005&&Math.abs(pt.lon-map.origin.lon)<.000005;
      const b=btn('pm-city-choice','',pt.name+'，设为地图起点');
      b.setAttribute('aria-pressed',String(current));b.title=pt.name+'  ·  '+coord(pt);
      const info=make('span','pm-colum'),title=make('b','pm-ell',pt.name);info.append(title);
      if(input.trim())info.append(make('small','pm-ell',coord(pt)));
      const place=art.origin(pt);b.append(art.badge(place,input.trim()?35:30,dark()),info);
      if(current)b.insertAdjacentHTML('beforeend',icon('tick',14));
      b.onclick=()=>{popup('');if(!current)map.chooseOrigin(pt);schedule('origin')};
      cityList.append(b);
    }
    if(!choices.length){
      cityList.append(make('span','pm-no-city','没有找到城市。可输入纬度和经度，或在地图上选点。'));
    }
  }
  function originSheet(){
    const p=art.origin(map.origin);if(!p)return;
    const copy=make('span','pm-colum'),title=make('b','pm-ell',p.name);
    copy.append(title,make('small','pm-ell',p.hint+' · '+coord(p)));
    $('.pm-currentplace').replaceChildren(art.badge(p,46,dark()),copy);
    cityInput.value='';showCities();popup('origin');cityInput.focus({preventScroll:true});
  }
  cityInput.oninput=showCities;
  cityInput.onkeydown=e=>{
    if(e.isComposing||e.keyCode===229||e.altKey||e.ctrlKey)return;
    if(e.key==='Enter'||e.key==='ArrowDown'){
      e.preventDefault();const b=cityList.querySelector('button');if(!b)return;
      if(e.key==='Enter'&&cityInput.value.trim())b.click();else b.focus();
    }
  };
  cityList.onkeydown=e=>{
    const buttons=[...cityList.querySelectorAll('button')],at=buttons.indexOf(document.activeElement);
    if(at<0||!['ArrowRight','ArrowLeft','ArrowDown','ArrowUp'].includes(e.key))return;
    e.preventDefault();const count=cityInput.value.trim()?2:3,step={ArrowLeft:-1,ArrowRight:1,ArrowDown:count,ArrowUp:-count}[e.key];
    if(at+step<0)cityInput.focus();else buttons[Math.min(buttons.length-1,at+step)].focus();
  };
  function extras(){
    const menu=$('.pm-menu'),m=model();
    menu.replaceChildren();
    const entries=[
      ...(center.available()&&!m.parallel?[['接管与诊断','center','shield']]:[]),
      ['代理管理','profiles','stack',m.parallel||m.locked],
      ...(independence.available()&&!m.parallel?[['独立运行检查','independence','pulse']]:[]),
      ['接管检查','readiness','tick',!m.running||m.s?.testing||m.parallel],
      ['世界地图','atlas','globe'],['监控记录','log','clock'],['快捷搜索','commands','search'],
      [proLabel,'advanced',navIcons.advanced],['迷你监控','mini','mini',m.parallel],['最小化到托盘','minimize','tray']];
    for(const [title,a,g,disabled] of entries){
      const b=btn('pm-menurow',a,title);b.setAttribute('role','menuitem');b.innerHTML=icon(g,18);b.append(title);b.disabled=!!disabled;menu.append(b);
    }
    popup('menu');menu.querySelector('button:not(:disabled)')?.focus();
  }
  function action(a,b){
    if(!a||!modelValue||blocked())return;
    const {s,profile,parallel,running,locked,busy}=model();
    if(overlayName==='menu')popup('');
    if(overlayName==='city'&&a!=='pin'&&a!=='city')popup('');
    if(overlayName==='quick'&&['library','subs','advanced','settings'].includes(a))popup('');
    if(a==='hubButton'){openHub();return}
    if(Object.hasOwn(panels,a)){
      if(enabled(a))panels[a].open(a==='profileCompare'?b?.dataset?.id||profile?.id:undefined);
      else notify('当前窗口无法使用这个工具，请返回主窗口检查代理库。','warn');
      return;
    }
    if(routes.handle(a,b))return;
    if(Object.hasOwn(names,a)){go(a,b?.dataset?.kind);return}
    const windows={close:'close',mini:'compact',expand:'maximize',minimize:'minimize'};
    if(Object.hasOwn(windows,a)){if(a==='mini'&&parallel)return;post({type:'window',action:windows[a]});return}
    switch(a){
      case 'hero':if(model().canHero)action(model().cta,b);return;
      case 'hidebar':case 'showbar':{
        const fold=a==='hidebar';prefs.fold=fold;save();
        win.classList.toggle('pm-force-rail',!fold&&innerWidth<830);nav();
        $(fold?'.pm-showbar':'.pm-titlebar .pm-sidebar-key').focus({preventScroll:true});return
      }
      case 'extras':extras();return;
      case 'origin':originSheet();return;
      case 'mapOrigin':popup('');map.open();schedule('origin');return;
      case 'cancelOrigin':popup('');return;
      case 'clearOrigin':cityInput.value='';showCities();cityInput.focus();return;
      case 'theme':case 'color':prefs.theme=a==='theme'?(dark()?'light':'dark'):b.dataset.color;save();sync();return;
      case 'preference':if(Object.hasOwn(defaults,b.dataset.pref)){const key=b.dataset.pref;prefs[key]=!prefs[key];save();sync()}return;
      case 'commands':openCommands();schedule('commands');return;
      case 'softwareUpdate':updates.open();return;
      case 'storage':if(!parallel)storage.open();return;
      case 'center':case 'repair':case 'diagnostics':case 'report':openCenter(a==='center'?'transfer':a);return;
      case 'independence':if(!parallel)independence.open();return;
      case 'lineCheck':if(!parallel)lineCheck.open();return;
      case 'ruleEdit':case 'editNetwork':case 'standby':{
        if(!s||parallel||locked||busy||s.fault||s.runtimeMissing)return;
        const key=a==='standby'?'standby4':'editNetwork';
        navigate('profiles');
        requestAnimationFrame(()=>{
          const trigger=id(key);
          if(read().mainPage!=='profiles'||blocked())return;
          if(!trigger||trigger.hidden||trigger.disabled){notify('当前状态下暂时无法打开，请稍后重试。','warn');return}
          trigger.click();
          if(a==='ruleEdit'&&!client.ruleEdit?.open())notify('请在网络与规则中检查本地规则草稿。','warn');
        });return;
      }
      case 'preferences':show('settings');return;
      case 'advanced':expertHome=true;popup('',false);sync();id('shell').focus({preventScroll:true});return;
      case 'log':show('log');return;
      case 'observer':if(!running&&!s?.testing){openObserver();schedule('observer')}return;
      case 'atlas':case 'connections':case 'analytics':case 'profiles':
        if(parallel&&a!=='atlas'){notify('并行只读窗口不读取主窗口的配置或记录。');return}
        if(a==='profiles'&&locked){client.library();return}
        navigate(a);return;
      case 'profile':{
        if(!s||busy||parallel||locked||!s.profiles.some(p=>p.id===b.dataset.id))return;
        client.id=b.dataset.id;client.draw();navigate('profiles');return
      }
      case 'readiness':if(running&&!s.testing&&!parallel)window.OrbitReadiness?.open();return;
      case 'toggle':
        if(s&&!parallel&&!id('systemProxy').disabled){
          if(s.trial?.active&&center.available())openCenter();else client.proxyAction();
        }
        return;
      case 'power':if(s&&profile&&!parallel&&!id('powerToggle').disabled)client.power();return;
    }
    if(!s||busy||parallel||s.fault||s.runtimeMissing)return;
    if(a==='library'){client.library();return}
    if(locked)return;
    if(a==='migrate'&&s.canImportOrbit4&&!running&&!s.profiles.length){
      client.ask('从星轨 4 导入配置？','星轨 6 会在本机复制当前配置、订阅地址、线路选择和用量，并重新加密保存。历史记录、定时更新和外部来源授权不随配置导入。星轨 4 的数据、系统代理和 TUN 保持原状。','导入配置','importOrbit4',{});return;
    }
    if(a==='verge'&&!s.testing&&client.transfer?.allowed()){client.transfer.open();return}
    if(a==='add'||a==='verge'&&!s.testing)client.add(a==='verge'?'verge':'remote');
  }
  function updatePause(){
    const paused=hidden||document.hidden||!showing();
    if(paused||!modelValue)globe.pause(true,paused);else globeState();
    if(paused&&timer){clearInterval(timer);timer=0}
    if(!paused&&!timer)timer=setInterval(()=>{
      if(document.hidden||hidden||!showing())return;
      metrics.tick();
      if(overlayName==='city'||overlayName==='quick'||modelValue?.rows?.some(r=>r.ms!=null||r.baselineTimeout)&&Date.now()-lastCheck>=15000){
        const now=Date.now();if(now-lastCheck>=15000){lastCheck=now;schedule('clock')}
      }
    },1000);
  }
  let lastCheck=0;
  function sync(){
    if(inSync)return;
    inSync=true;
    try{
      theme();
      const v=read(),on=showing(),switched=legacy===on||!document.body.classList.contains('prism-ready');
      hidden=v.shellHidden;legacy=!on;
      if(!on||hidden||v.mini){popup('',false);if(v.mini||hidden)win.classList.remove('pm-force-rail')}
      document.body.toggleAttribute('data-prism-expert',!!(expertHome&&!v.editing));
      professional.sync(!on&&!v.mini,dark(),center.available()&&!client.state?.parallel&&!client.state?.testing,!!hub);
      if(switched){
        root.hidden=!on;document.body.dataset.prismHome=on?'1':'0';
        document.body.classList.add('prism-ready');
        pauseRender();
        if(!on&&!v.mini&&!v.editing&&v.mainPage==='overview'){
          map.planet.resize();map.planet.invalidate();chart.draw();
        }
      }
      root.dataset.visible=hidden||document.hidden?'0':'1';
      cat.sync(on&&!hidden&&!document.hidden);
      metrics.sample();
      if(on&&!hidden&&!document.hidden){
        const last=modelValue;modelValue=updateModel();
        if(last?.profiles.length&&!modelValue.profiles.length){routes.release();popup('',false)}
        if(last?.s?.epoch!==modelValue.s?.epoch&&overlayName==='city')popup('',false);
        nav();hero();routes.refresh();
        if(page==='subs')subs();if(page==='settings')settings();
        if(page==='hub')hub?.sync(screen);
        if(page==='activity')metrics.appEntry(screen,enabled('appTraffic'));
        metrics.tick(true);
      }
      independence.sync(on&&!hidden&&!document.hidden&&!modelValue?.parallel&&!!modelValue?.s);
      lineCheck.sync(on&&!hidden&&!document.hidden);
      storage.sync(on&&!hidden&&!document.hidden&&!modelValue?.parallel&&!!modelValue?.s);
      const active=on&&!hidden&&!document.hidden&&!modelValue?.parallel&&!!modelValue?.s&&!modelValue.s.testing;
      for(const panel of workspace)panel.sync(active);
      client.connections?.syncLab?.();
      center.sync(active);
      updates.sync(on&&!hidden&&!document.hidden&&!modelValue?.parallel, page==='home'&&!!modelValue?.s&&!overlayName);
      updatePause();
    }finally{inSync=false}
  }
  function schedule(type,m){
    if(type==='traffic'){
      if(!hidden&&showing()&&!document.hidden){metrics.tick();if(page==='hub')hub?.tick()}
      return;
    }
    if(type==='clientResult'&&m?.action==='importOrbit4'&&m.ok)waitingMigration=true;
    if(type==='clientState'&&m?.state===client.state&&mini.active)mini.refresh();
    if(queued)return;queued=true;
    queueMicrotask(()=>{
      queued=false;sync();
      if(waitingMigration&&client.state?.profiles?.length&&!blocked()){
        waitingMigration=false;
        if(showing())go('subs');
        notify('已导入星轨 4 配置。请先核对线路，内核尚未启动。','ok');
      }
    });
  }
  function onNavigate(name,expert=false){
    expertHome=name==='overview'&&expert;
    professional.collapse();
    if(page==='hub')hub?.leave();
    if(name==='overview'){page='home';paneKey='';screen.replaceChildren()}
    popup('',false);schedule('navigation');
  }
  root.addEventListener('click',e=>{
    if(e.defaultPrevented||blocked())return;
    if(e.target===$('.pm-switcher')||e.target===$('.pm-origin-shade')||e.target===$('.pm-menu-shield')){popup('');return}
    const b=e.target.closest('button');if(!b||b.disabled)return;
    if(b.matches('.pm-segments [data-mode]')){
      const key=modes[+b.dataset.mode],s=client.state;
      if(key&&s&&!s.parallel&&!s.libraryClosed&&!s.busy&&!s.uncertain&&
         !document.querySelector('[data-client-mode="'+key+'"]')?.disabled)client.changeMode(key);
      return;
    }
    action(b.dataset.act,b);
  });
  const seg=$('.pm-segments');
  let gesture=null,skipClick=false;
  seg.addEventListener('pointerdown',e=>{
    if(e.button!==0||!e.isPrimary||e.target.closest('button')?.disabled||!client.state)return;
    gesture={x:e.clientX,id:e.pointerId,drag:false};
  });
  seg.addEventListener('pointermove',e=>{
    if(!gesture||e.pointerId!==gesture.id||!(e.buttons&1))return;
    const distance=e.clientX-gesture.x;if(!gesture.drag&&Math.abs(distance)<6)return;
    if(!gesture.drag){gesture.drag=true;seg.setPointerCapture(e.pointerId);seg.classList.add('pm-dragging')}
    const r=seg.getBoundingClientRect(),i=Math.max(0,Math.min(2,3*(e.clientX-r.left-3)/(r.width-6)-.5));
    seg.style.setProperty('--pm-mode',String(i));gesture.i=Math.round(i);
  });
  function finish(e,revert){
    if(!gesture||e.pointerId!==gesture.id)return;
    const g=gesture;gesture=null;if(!g.drag)return;
    seg.classList.remove('pm-dragging');seg.style.setProperty('--pm-mode',String(Math.max(0,modes.indexOf(client.state?.mode))));
    if(!revert){const b=seg.querySelector('[data-mode="'+g.i+'"]');if(b&&!b.disabled)b.click();skipClick=true;setTimeout(()=>skipClick=false,0)}
  }
  seg.addEventListener('click',e=>{if(skipClick){e.preventDefault();e.stopPropagation()}},true);
  window.addEventListener('pointerup',e=>finish(e,false));window.addEventListener('pointercancel',e=>finish(e,true));
  const keyNav=e=>{
    if(!showing()||hidden||document.hidden||blocked()||e.isComposing||e.keyCode===229)return;
    const plain=!e.altKey&&!e.metaKey&&!e.ctrlKey,editing=e.target.closest?.('input,textarea,select,[contenteditable]');
    const use=()=>{e.preventDefault();e.stopImmediatePropagation()};
    if(overlayName){
      if(e.key==='Escape'){use();popup('');return}
      if(e.key==='Tab'||overlayName==='menu'&&['ArrowDown','ArrowUp'].includes(e.key)){
        const target=overlayName==='origin'?$('.pm-originbox'):overlayName==='menu'?$('.pm-menu'):overlayName==='city'?$('.pm-map-card'):$('.pm-palette');
        const controls=Array.from(target.querySelectorAll('input,button:not(:disabled):not([tabindex="-1"])')).filter(n=>n.getClientRects().length);
        if(controls.length){
          use();const index=controls.indexOf(document.activeElement),step=e.key==='ArrowUp'||e.shiftKey?-1:1;
          controls[(index+step+controls.length)%controls.length].focus();
        }
        return;
      }
      if(editing&&e.ctrlKey&&['KeyA','KeyC','KeyV','KeyX','KeyZ','KeyY','Backspace','Delete','ArrowLeft','ArrowRight'].includes(e.code))return;
      if(e.ctrlKey||e.key==='F11'||e.key==='F5'||e.key==='?'&&!editing){use();if(e.ctrlKey&&e.code==='KeyK'&&overlayName==='quick')$('.pm-command').focus();return}
      return;
    }
    if(page==='hub'&&hub?.key(e)){use();return}
    if(e.key==='Escape'&&(editing&&e.target.value||e.target.matches('.pm-graph[data-scrubbing]')))return;
    if(e.key==='Escape'&&page!=='home'){use();go('home');return}
    if(!e.altKey&&!e.shiftKey&&((e.ctrlKey||e.metaKey)&&e.code==='KeyK'||plain&&!editing&&e.key==='/')){
      use();if(!e.repeat)action('quick');return;
    }
    if(e.ctrlKey&&e.code==='Comma'&&!e.altKey&&!e.shiftKey){use();go('settings');return}
    if(e.ctrlKey&&e.code==='KeyK'&&e.shiftKey&&!e.altKey){use();openCommands();return}
    if(e.ctrlKey&&!e.altKey&&!e.shiftKey&&/^Digit[1-6]$/.test(e.code)){
      use();if(!e.repeat)action(Object.keys(navIcons)[Number(e.code.at(-1))-1]);return;
    }
  };
  document.addEventListener('keydown',keyNav,true);
  document.addEventListener('visibilitychange',()=>schedule('visibility'));
  document.addEventListener('close',()=>schedule('dialog'),true);
  system.addEventListener('change',()=>schedule('theme'));
  const dialogs=new MutationObserver(entries=>{
    if(entries.some(r=>r.target.matches('dialog')||r.target===id('mapEditor')))schedule('dialog');
  });
  dialogs.observe(document.body,{subtree:true,attributes:true,attributeFilter:['open','hidden']});
  window.addEventListener('resize',()=>{
    if(animTimer)return;
    animTimer=requestAnimationFrame(()=>{animTimer=0;if(overlayName==='city')$('.pm-veil').hidden=innerWidth>=1010;if(!hidden&&showing())sync()});
  });
  return {receive:m=>workspace.some(panel=>panel.receive(m))||center.receive(m)||storage.handle(m)||lineCheck.receive(m)||independence.receive(m)||updates.receive(m)||cat.receive(m),
    schedule,sync,navigate:onNavigate,showing,expert:()=>expertHome,inspect:()=>independence.open(),openCenter,openHub,workspaceCommands};
}});

