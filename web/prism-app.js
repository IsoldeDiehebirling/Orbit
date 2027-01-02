'use strict';
window.OrbitPrism=Object.freeze({mount(env){
  const {host,client,map,chart,post,notify,nice,read,navigate,show,format,pauseRender,openObserver,openCommands}=env;
  const root=document.getElementById('o5prism'),$=s=>root.querySelector(s),id=s=>document.getElementById(s);
  const art=window.PrismArt,icon=window.PrismIcon,win=$('.pm-window'),rail=$('.pm-rail'),main=$('.pm-main'),screen=$('.pm-screen');
  const system=matchMedia('(prefers-color-scheme: dark)'),names={plans:'上网方案',home:'概览',routes:'全部线路',subs:'订阅',activity:'网络活动',hub:'控制中心',settings:'设置'};
  const navIcons={home:'home',routes:'globe',subs:'stack',activity:'pulse',advanced:'gauge',hub:'hub'};
  const proLabel='专业视图';
  const modes=['rule','global','direct'],colors={light:'浅色',dark:'深色',system:'跟随系统'};
  const defaults={theme:'light',fold:false,details:false,split:true,micro:true,grid:true,path:true,plane:true,light:true,toolsOpen:false};
  let prefs={...defaults},page='home',overlayName='',focusReturn=null,legacy=false,hidden=false,modelValue=null,queued=false,animTimer=0;
  let paneKey='',lastLight=null,waitingMigration=false,expertHome=false,inSync=false,timer=0;
  const make=(tag,cls,value)=>{const el=document.createElement(tag);if(cls)el.className=cls;if(value!=null)el.textContent=value;return el};
  const attr=(el,key,value)=>{const v=String(value);if(el.getAttribute(key)!==v)el.setAttribute(key,v)};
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
  window.OrbitAppRouting?.attach(client);
  function showing(){
    const v=read();
    return !expertHome&&v.mainPage==='overview'&&!v.editing&&!v.practice&&!v.sample&&!v.observer&&!v.link;
  }
  const cat=window.PrismCatalog({client,notify,changed:()=>schedule('catalog')});
  const tools={root,cat,client,chart,art,model,btn,make,icon,label,nice,view,go,action,popup,overlay,notify,read,format,schedule};
  const motion=window.PrismMotion({root,view,read,blocked});
  tools.motion=motion;
  const metrics=window.PrismNetwork(tools),routes=window.PrismRoutes({...tools,getRanker:()=>ranker,canCompare:()=>lineCheck.available(),compareLines:()=>lineCheck.open(true)});
  const updates=window.PrismUpdates({root,post,icon,make,art,dark,notify,schedule});
  const storage=window.PrismStorage({root,post,icon,make,art,dark,notify,schedule});
  const center=window.PrismCenter({...tools,post,dark,schedule,healthReading:metrics.healthReading,canUse:key=>available(key)});
  const connectButton=btn('pm-connect','connect','连接'),moreButton=btn('pm-connect-options','connectOptions','更多连接选项');
  const connectLabel=make('span','','连接'),connectIcon=make('span','pm-connect-icon');
  const checkLink=btn('pm-check-link','readiness','复核当前网络连接');
  const signal=$('.pm-indicator');
  attr(signal,'aria-hidden',true);attr($('.pm-status'),'role','status');attr($('.pm-status'),'aria-atomic',true);
  const signalPaths={
    verified:'M5.7 10.1 8.6 13 14.4 7',
    active:'M10 9.9v.2',
    unverified:'M10 6v.1M10 9.4v4.8',
    idle:'M7 10h6',
    wait:'M10 5.7V10l2.8 1.6',
    warn:'M10 5.8v4.8M10 14v.1'
  };
  function drawSignal(m){
    // Only a fresh proxy check earns a checkmark. Local activity has its own symbol.
    const kind=m.tone==='ok'?(m.proof?'verified':'active'):
      m.tone==='idle'&&m.recheck?'unverified':m.tone;
    if(signal.dataset.kind===kind)return;
    signal.dataset.kind=kind;
    signal.innerHTML='<svg width="18" height="18" viewBox="0 0 20 20" stroke="currentColor" fill="none" stroke-linecap="round" stroke-linejoin="round" stroke-width="1.9"><circle cx="10" cy="10" r="8.2" stroke-width="1.6"/><path d="'+signalPaths[kind]+'"/></svg>';
  }
  checkLink.hidden=true;checkLink.textContent='检查';checkLink.setAttribute('aria-haspopup','dialog');
  $('.pm-state-line').insertBefore(checkLink,$('.pm-inspect-entry'));
  connectIcon.innerHTML=icon('power',20);connectButton.append(connectIcon,connectLabel);connectButton.dataset.state='ready';
  attr(moreButton,'aria-keyshortcuts','Alt+ArrowDown');
  moreButton.innerHTML=icon('more',20);moreButton.title='更多连接选项  Alt+↓';moreButton.setAttribute('aria-haspopup','dialog');
  const connectSheet=make('dialog','pm-connect-sheet'),connectHead=make('header'),connectNote=make('p','pm-connect-note');
  const closeOptions=btn('pm-options-close','','关闭连接选项'),extraControls=make('div','pm-connect-more');
  closeOptions.innerHTML=icon('close',17);connectSheet.setAttribute('aria-label','连接选项');
  connectHead.append(make('h2','','连接选项'),closeOptions);
  extraControls.append($('.pm-system'),$('.pm-engine'),$('.pm-center-entry'),$('.xm-start'));
  center.mountWays(extraControls);
  connectSheet.append(connectHead,connectNote,extraControls);root.append(connectSheet);
  $('.pm-route-actions').prepend(connectButton);$('.pm-route-actions').append(moreButton);
  connectSheet.addEventListener('click',e=>{
    if(e.target===connectSheet){
      const r=connectSheet.getBoundingClientRect();
      if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)connectSheet.close();
      return;
    }
    const b=e.target.closest('button');if(!b||b.disabled||b.hidden)return;
    e.stopPropagation();connectSheet.close();
    if(b.dataset.act)action(b.dataset.act,b);
  },true);
  const independence=window.PrismIndependence({root,post,icon,make,model,action,schedule});
  const ranker=window.PrismScore({client,model,read});
  const lineCheck=window.PrismLineCheck({...tools,post,schedule,search:routes.search,ranker,connectMeasured});
  const smart=window.PrismSmart({...tools,post,schedule,ranker,lineCheck});
  const desktopTools={...tools,post,dark,schedule};
  const mobile=window.PrismMobile({...desktopTools,host});
  const panels={ruleLab:window.PrismRuleLab(desktopTools),profileCompare:window.PrismProfileCompare(desktopTools),
    appTraffic:window.PrismAppTraffic({...desktopTools,canDiagnose:()=>center.available()})};
  const workspace=Object.values(panels);
  const enabled=(name,m=modelValue)=>!!panels[name]?.available()&&!!m?.s&&!m.parallel&&
    !m.locked&&!m.s.fault&&!m.s.runtimeMissing&&!m.s.testing;
  const available=(name,m=modelValue)=>Object.hasOwn(panels,name)?enabled(name,m):
    name==='lineCheck'?lineCheck.available(m):name==='independence'?independence.available():
    name==='storage'?storage.available():name==='center'?center.available():name==='softwareUpdate'?updates.available():
    name==='ruleEdit'?!!client.ruleEdit&&!client.private:false;
  const hub=window.PrismHub({...tools,available,metrics});
  const capsule=window.PrismCapsule({...tools,available});
  function syncCapsule(){
    const v=read();
    capsule.update(client.state,{page,hidden,paused:!showing()||document.hidden,
      overlay:overlayName||blocked(),profile:modelValue?.profile,selected:modelValue?.selected,
      hero:modelValue?.hero,flight:client.inFlight,fault:!!v.snapshot?.Error,measuring:!!v.measuring,
      reduced:root.dataset.steady==='1',theme:dark()?'dark':'light'});
  }
  const globe=window.PrismGlobe($('.pm-world'),{badge:art.badge,clock:art.clock,origin:()=>action('origin'),city:()=>action('city')});
  for(const a of root.querySelectorAll('[data-icon]')){const [n,s]=a.dataset.icon.split(':');a.innerHTML=icon(n,Number(s)||20)}
  const toolsToggle=btn('pm-navrow pm-tools-trigger','toolsToggle','连接工具');
  toolsToggle.innerHTML=icon('switches',21);toolsToggle.append('连接工具');
  const caret=make('span','pm-tools-caret');caret.innerHTML=icon('down',15);toolsToggle.append(caret);
  const toolsGroup=make('div','pm-tools-group');toolsGroup.id='pmConnectionTools';
  toolsGroup.setAttribute('role','group');toolsGroup.setAttribute('aria-label','连接工具');
  toolsToggle.setAttribute('aria-controls',toolsGroup.id);
  function drawTools(){
    const open=prefs.toolsOpen;
    if(toolsGroup.hidden===open)toolsGroup.hidden=!open;
    attr(toolsToggle,'aria-expanded',open);
    attr(toolsToggle,'title',open?'收起连接工具':'智能连接、控制中心和网络健康');
    toolsToggle.classList.toggle('pm-current-tool',!open&&page==='hub');
  }
  for(const [key,g] of Object.entries(navIcons)){
    const title=key==='advanced'?proLabel:names[key];
    const b=btn('pm-navrow',key,title);b.innerHTML=icon(g,21);b.append(title);
    if(key==='routes'||key==='subs')b.append(make('em'));
    const shortcut=Object.keys(navIcons).indexOf(key)+1;
    b.setAttribute('aria-keyshortcuts','Control+'+shortcut);b.title=title+'　Ctrl+'+shortcut;
    if(key==='hub'){
      toolsGroup.append(smart.entry,b,center.healthEntry);
      $('.pm-tabs').append(toolsToggle,toolsGroup);
    }else $('.pm-tabs').append(b);
  }
  toolsToggle.before(mobile.entry);
  if(window.orbitDuetOpen&&host){
    const duet=btn('pm-navrow pm-duet',null,'共轨');
    duet.innerHTML='<svg aria-hidden="true" viewBox="0 0 24 24" width="21" height="21" stroke="currentColor" fill="none" stroke-width="1.67"><circle cx="12" cy="12" r="6.1"/><path d="M5.9 12.3C-6 24 23 14 22 6Q22 4 18 4.8" stroke-linecap="round"/><circle cx="4" cy="18" r="1.36" fill="currentColor"/></svg>';
    duet.append('共轨');duet.title='共轨 · 和手机一起选线路';
    duet.addEventListener('click',e=>{e.stopPropagation();if(!model()?.parallel)window.orbitDuetOpen()});
    toolsToggle.before(duet);
  }
  $('.pm-find').before(mobile.compact);
  const clarity=window.PrismClarity({root,screen,btn,make,icon,art,client,view,go,action,model,overlay,blocked,
    smartReady:()=>!!(model()&&canSuggest(model())&&smart.entry&&!smart.entry.disabled)});
  const brand=make('img','prism-pro-logo');brand.alt='';brand.draggable=false;document.querySelector('#top .brand').prepend(brand);
  window.OrbitPrivacy?.mount({names,root,screen,go,action,navigate,showing,sync,blocked,read,overlay});
  const design77=window.PrismDesign77({...tools,showing,blocked,ranker,metrics,routes,post,prefs,attr});
  const professional=window.PrismProfessional({client,art,icon,chart,map,read,openCenter,openHub,mobile,
    openOverview:()=>navigate('overview',false,true),
    toggleTheme:()=>{if(!blocked()){prefs.theme=dark()?'light':'dark';save();sync()}}});
  // The connection page may hand off a single target already revealed by the
  // user. Never retain a pending target across an async callback or reload.
  function canUseConnectionLab(){
    const s=client.state,v=read();
    return !!(s?.running&&s.engine==='native'&&!s.pending&&!s.uncertain&&!s.fault&&
      !s.runtimeMissing&&!s.libraryClosed&&!client.private&&!s.busy&&!client.inFlight&&
      v.mainPage==='connections'&&!v.observer&&!v.sample&&!v.editing&&!v.shellHidden&&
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
    if(!hub||blocked()||hidden||document.hidden||read().editing)return;
    if(!showing()){navigate('overview');sync()}
    if(showing())go('hub');
  }
  function workspaceCommands(){
    // The professional view pauses home rendering. Evaluate the current
    // client state instead of an old home projection while searching.
    const s=client.state,v=read();
    if(!s||s.parallel||s.testing||s.runtimeMissing||hidden||document.hidden||v.shellHidden||
       v.editing||v.observer||v.practice||v.sample||v.link||client.private)return [];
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
  function openCenter(section='transfer',evidence=''){
    if(blocked()||!center.available()||client.state?.parallel||client.state?.testing)return;
    if(!showing()){navigate('overview');sync()}
    if(showing())center.open(section,evidence);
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
      if(page!=='settings')paneKey='';
    }
    const v=read(),steady=v.reduced||v.prefs.animate===false||!prefs.micro;
    if(root.dataset.steady!==(steady?'1':'0'))root.dataset.steady=steady?'1':'0';
    document.body.toggleAttribute('data-prism-still',steady);
  }
  const proxyHealth=s=>window.PrismDiagnostics.connection(s,Date.now(),navigator.onLine);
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
    const fallback=window.PrismDiagnostics.fallbackKind(s);
    const direct=running&&(s.mode==='direct'||path?.at(-1)==='DIRECT'||fallback==='直连');
    const selected=running?(s.mode==='rule'&&s.defaultTarget?path?.at(-1)||s.defaultTarget:path?.at(-1)||s.selected):profile?.selected;
    let active=rows.find(r=>r.active)||null,current=running?active:idleRow;
    if(!current&&has&&selected&&!s.uncertain&&!direct&&!s.balanced&&!profile.groupCount)current={name:selected,source:profile.name,id:profile.id};
    if(running&&(!active&&s.balanced||direct||fallback||s.uncertain))current=null;
    const snap=v.snapshot,located=running&&snap.Mode==='global'&&s.mode==='global'&&!snap.Error&&
      snap.Node&&current&&current.name===snap.Node&&v.exit&&map.target&&!map.target.estimated?map.target:null;
    const origin=art.origin(map.origin),dest=current?art.destination(current,located):null;
    const duplicates=new Set(),seen=new Set();
    for(const r of rows){const n=nice(r.name);if(seen.has(n))duplicates.add(n);seen.add(n)}
    const activePath=!!(running&&!direct&&current&&!s.uncertain&&(active||located)&&!snap.Error);
    let cta='quick',hero='',status='',source='',tone='idle',intro=false,canHero=true,proof='',recheck=false,previous='';
    if(!s){hero=host?'星轨':'请从星轨应用打开';status=host?'正在读取本机状态':'浏览器无法访问本机内核';cta='';canHero=false}
    else if(parallel){hero='并行只读';status='主窗口正在运行';source='不读取配置';cta='advanced'}
    else if(s.runtimeMissing){hero='离线体验';status='运行组件不完整';source='仅查看地图';cta='advanced'}
    else if(s.fault){hero='检查本机配置';status='配置读取异常';source='查看详情';cta='profiles';tone='warn'}
    else if(locked){hero='打开代理库';status='配置库尚未打开';source='系统代理保持原状';intro=true;cta='library';canHero=!busy}
    else if(empty){hero=s.canImportOrbit4?'导入星轨 4 配置':'欢迎使用星轨';status=s.canImportOrbit4?'发现本机配置':'首次使用';source=s.canImportOrbit4?'保留原配置，复制到星轨':'粘贴订阅链接，或选择本地文件';intro=true;cta=s.canImportOrbit4?'migrate':'add';canHero=!busy}
    else {
      hero=direct?'直连模式':s.uncertain?'正在核对线路':nice(current?.name||selected||'')||profile?.name||'选择线路';
      source=[current?.transport,profile?.name].filter(Boolean).join(' · ');tone=running&&s.tun?.active?'ok':'idle';
      status=!running?'未连接':s.tun?.active?'TUN 已启用':'仅本机端口';
      if(running&&s.lease==='owned'&&!s.tun?.active&&!s.trial?.active&&!s.uncertain&&!snap.Error)
        ({status,tone,proof,recheck,previous=''}=proxyHealth(s));
      if(running&&s.lease==='off'&&!s.tun?.active){
        status='系统代理已关闭';tone='idle';proof='本机内核已启动。点「连接」即可直接使用星轨。';
      }
      if(s.lease==='external'&&!s.tun?.active){status='其他代理生效';tone='warn'}
      if(running&&s.trial?.active&&s.lease==='owned'){status='系统代理试运行中';tone='wait'}
      if(running&&s.mode==='rule'&&!direct)source='默认出口 · '+source;
      if(fallback){
        hero='默认'+fallback;
        const preview=panels.ruleLab.available()&&!busy&&!s.private&&!client.private&&!s.testing;
        source=preview?'点此核对网站分流':'命中规则时按对应策略转发';
        cta=preview?'previewFallback':'quick';
      }
      if(!running&&has&&profile.available===0){tone='warn';status='暂无支持的线路';cta='profiles'}
      if(s.uncertain){status='出口待确认';tone='warn'}
      if(running&&snap.Error){status='内核状态待核对';tone='warn'}
    }
    if(s?.operation){const name={start:'正在启动',stop:'正在停止',takeover:'正在检查系统代理',restore:'正在恢复原代理',pick:'正在切换',importOrbit4:'正在导入本机配置',openLibrary:'正在打开代理库'}[s.operation];if(name){status=name;tone='wait';proof='';recheck=false;previous=''}}
    if(s?.lease==='conflict'||s?.lease==='recoverable'){
      status=s.lease==='conflict'?(s.manualOff?'系统代理已关闭':'系统代理已变化'):'有代理设置待恢复';tone='warn';
    }
    if(s?.testing&&!running&&!has&&!locked&&!s?.fault&&!s?.runtimeMissing)source='隔离测试环境';
    const profiles=s?.profiles||[],loading=cat.loading();
    return {s,rows,profile,profiles,has,locked,parallel,empty,running,direct,busy,active,current,selected,duplicates,dark:dark(),origin,dest,activePath,
      cta,hero,status,source,tone,proof,recheck,previous,intro,canHero,loading};
  }
  function nav(){
    const {s,profiles,rows,loading,parallel}=model(),short=innerWidth<830;
    const collapsed=prefs.fold||short&&!win.classList.contains('pm-force-rail');
    win.classList.toggle('pm-compact',collapsed);attr(win,'data-page',page);drawTools();
    attr(root,'data-simple',prefs.details?'0':'1');
    const arrangement=prefs.split?'split':'center';
    if(win.dataset.layout!==arrangement)win.dataset.layout=arrangement;
    const occluded=['quick','menu','origin'].includes(overlayName);
    rail.inert=collapsed||occluded;
    const drawer=short&&!collapsed;
    $('.pm-cover').hidden=!drawer||!!overlayName;
    main.inert=occluded||drawer;
    attr($('.pm-showbar'),'aria-expanded',!collapsed);
    for(const b of rail.querySelectorAll('.pm-navrow')){
      const key=b.dataset.act;if(key===page)attr(b,'aria-current','page');else b.removeAttribute('aria-current');
      if(key==='routes'||key==='subs'){
        const number=key==='subs'?profiles.length:profiles.reduce((sum,p)=>sum+(Number.isFinite(p.count)?p.count:0),0)||rows.length;
        label(b.querySelector('em'),s&&!s.libraryClosed&&!parallel?String(number):'');
      }
    }
    const h=$('.pm-page-title');h.toggleAttribute('hidden',false);label(h,names[page]);
    $('.pm-hub-toggle').toggleAttribute('hidden',!hub||!collapsed||page==='hub');
    $('.pm-system').toggleAttribute('hidden',page!=='home');$('.pm-segments').toggleAttribute('hidden',page!=='home'||!prefs.details);
    $('.pm-overview').toggleAttribute('hidden',page!=='home');screen.toggleAttribute('hidden',page==='home');
    const close=$('[data-act=close]'),original=document.querySelector('[data-win=close]');
    attr(close,'title',original?.title||'关闭窗口');attr(close,'aria-label',close.title);
    const max=$('[data-act=expand]');attr(max,'title',document.querySelector('[data-win=maximize]')?.title||'最大化');attr(max,'aria-label',max.title);
    const find=$('.pm-find');attr(find,'title','快速切换线路  Ctrl+K');attr(find,'aria-busy',loading);
  }
  // Measure only a changed label. CSS fits it to the route column on resize.
  const measureName=document.createElement('canvas').getContext('2d');
  function routeTitle(el,text){
    if(el.textContent===text&&el.style.getPropertyValue('--pm-title-em'))return;
    label(el,text);
    if(!measureName)return;
    measureName.font='695 100px '+getComputedStyle(el).fontFamily;
    const em=measureName.measureText(el.textContent).width/100;
    el.style.setProperty('--pm-title-em',String(Math.max(1,em)));
  }
  // Local start and Windows ownership remain independent. For an unclaimed proxy,
  // ask the native host once. A state notification cannot grant ownership.
  let pendingStart=null,selecting=null,connectionFailure=null;
  const trialInProgress=s=>s.trial?.active||['starting','review'].includes(s.trial?.phase);
  const sessionKey=s=>JSON.stringify([s.epoch,s.running,s.profileId,s.lease,s.mode,s.selected,s.tun?.active]);
  function primary(m){
    const {s,parallel,locked,running,profile}=m;
    const choice=(key,text,tip,state='ready',glyph='power')=>({key,text,tip,state,glyph});
    const wait=text=>choice('',text,'请等待当前操作完成','busy','clock');
    const inspect=(text,tip)=>choice('inspect',text,tip,'warn','shield');
    if(!s)return wait('读取中…');
    if(parallel)return choice('advanced','查看详情','并行只读，请在原窗口操作','warn','info');
    const work=s.operation||client.inFlight||(client.takeoverRequest?.overview?'takeover':'');
    if(selecting)return wait('预选中…');
    if(pendingStart||s.busy||work||s.tun?.trialBusy)return wait(pendingStart?'连接中…':
      ({start:'启动中…',stop:'断开中…',takeover:'连接中…',restore:'恢复中…',recover:'恢复中…',pick:'切换中…'})[work]||'处理中…');
    if(s.testing&&m.profiles.length)return choice('local',running?'停止内核':'启动内核','测试环境仅允许本机内核操作',running?'connected':'ready');
    if(trialInProgress(s))return choice('trial','查看试运行','选择恢复原设置或正式使用','warn','clock');
    if(s.lease==='recoverable')return choice('restore','恢复代理','核对并恢复之前的 Windows 代理','warn','repair');
    if(s.lease==='conflict'){
      if(s.archiveTicket&&!s.tun?.active&&!s.testing&&!s.uncertain)
        return choice('reviewChange',running&&s.manualOff?'重新连接':'检查代理',s.manualOff?
          '先确认保留关闭状态并归档旧记录，再单独确认连接':'核对当前代理并选择是否保留现状','warn','repair');
      return inspect('检查代理','代理设置已变化，请先核对恢复记录');
    }
    if(running&&(s.lease==='owned'||s.tun?.active))return choice('disconnect','断开连接',
      s.tun?.active?'确认停止本次 TUN 和星轨内核':'确认恢复系统代理并停止星轨内核','connected');
    if(s.fault||s.runtimeMissing)return choice('advanced','查看详情','查看运行环境和配置状态','warn','info');
    if(locked)return choice('library','打开代理库','读取本机加密保存的配置','ready','stack');
    if(!m.profiles.length)return choice(s.canImportOrbit4?'migrate':'add',s.canImportOrbit4?'导入配置':'添加订阅','添加订阅或本地配置','ready','plus');
    if(!profile||!profile.count||profile.available===0)return choice('subs','检查配置','检查订阅和支持的线路','warn','stack');
    if(s.lease==='unsupported')return inspect('检查代理','自动配置或管理策略限制了接管');
    if(!['external','off'].includes(s.lease)||s.uncertain)return inspect('检查网络','请先核实代理和出口状态');
    if(!running&&id('powerToggle').disabled||running&&id('systemProxy').disabled)return inspect('检查网络','当前状态暂时无法连接');
    const external=s.lease==='external',retry=connectionFailure===sessionKey(s);
    return choice(running?'review':'start',retry?'重新连接':'连接',
      (running?'':'先启动本机内核，')+(external?'确认后从当前代理切换到星轨':'确认后由星轨开启 Windows 系统代理'));
  }
  function drawPrimary(m){
    const a=primary(m),s=m.s;
    if(a.glyph!==connectIcon.dataset.glyph){connectIcon.dataset.glyph=a.glyph;connectIcon.innerHTML=icon(a.glyph,20)}
    label(connectLabel,a.text);
    if(connectButton.dataset.command!==a.key)connectButton.dataset.command=a.key;
    if(connectButton.dataset.state!==a.state)connectButton.dataset.state=a.state;
    if(connectButton.disabled!==!a.key)connectButton.disabled=!a.key;
    if(connectButton.title!==a.tip)connectButton.title=a.tip;
    if(connectButton.getAttribute('aria-label')!==a.text)connectButton.setAttribute('aria-label',a.text);
    attr(connectButton,'aria-busy',a.state==='busy');
    center.syncWays(s);
    moreButton.disabled=!s||m.parallel||!!pendingStart;
    moreButton.hidden=a.key==='add'||a.key==='migrate';
    const detail=s?.running?'本机端口 '+s.port:'本机内核未启动';
    const owner=s?.tun?.phase==='attention'?'TUN 待核对':s?.tun?.active?'TUN 已启用':({owned:'Windows 正在使用星轨',external:'Windows 正在使用其他代理',off:'Windows 系统代理未开启',
      conflict:'代理设置已变化',recoverable:'上次的代理设置待恢复',unsupported:'系统代理受限'})[s?.lease]||'系统代理状态待核实';
    const summary=s?.lease==='conflict'&&s.manualOff?'Windows 系统代理已关闭':owner;
    const check=s?.lease==='owned'&&m.proof?m.proof.replace(owner+'。',''):'';
    label(connectNote,summary+' · '+detail+(check?'\n'+check:''));
    checkLink.hidden=!m.recheck||!!(m.busy||m.parallel||s?.testing||s?.operation||s?.trial?.active);
    attr(checkLink,'title',m.proof||'复核当前网络连接');
    if(s&&connectionFailure&&connectionFailure!==sessionKey(s))connectionFailure=null;
  }
  function clearStart(){
    if(pendingStart)clearTimeout(pendingStart.timer);
    pendingStart=null;
  }
  function canContinue(){
    const v=read();
    return page==='home'&&showing()&&!document.hidden&&!v.shellHidden&&!overlayName;
  }
  // A single, foreground, measured pick may continue to the existing Start
  // review. No saved intent and no implicit permission to change Windows.
  function canStartMeasured(s,p){
    return !!(canContinue()&&!blocked()&&!pendingStart&&s&&p&&!s.running&&!s.libraryClosed&&!s.runtimeMissing&&
      !s.fault&&!s.testing&&!s.parallel&&!s.readOnly&&!s.busy&&!s.operation&&!s.private&&!client.private&&
      !client.inFlight&&!s.uncertain&&!s.pending&&!s.changedProfile&&!p.error&&!p.autoCount&&
      navigator.onLine!==false&&!s.tun?.active&&!s.tun?.trialBusy&&!trialInProgress(s)&&
      ['global','rule'].includes(s.mode)&&['external','off'].includes(s.lease)&&!id('powerToggle').disabled);
  }
  function cancelMeasured(){
    if(selecting){clearTimeout(selecting.timer);selecting=null;schedule('measured')}
  }
  function connectMeasured(row,at){
    const s=client.state,p=client.profile,best=ranker.rank().best;
    if(selecting||!canStartMeasured(s,p)||s!==model().s||p.id!==row.id||p.revision!==row.revision||
       !best?.eligible||best.at!==at||best.row.key!==row.key||best.row.name!==row.name||
       primary(model()).key!=='start')return notify('连接条件有变化，请返回概览核对。','warn');
    if(p.selected===row.name){runPrimary(row);return}
    const requestId=++client.serial;
    selecting={requestId,id:p.id,node:row.name,epoch:s.epoch,mode:s.mode,lease:s.lease,at,revision:p.revision,
      generation:s.networkRecovery?.generation,timer:setTimeout(()=>{
        cancelMeasured();if(canContinue())notify('预选超时，请核对启动线路。','warn');
      },12000)};
    schedule('measured');
    client.send('pick',{id:p.id,revision:p.revision,requestId,measuredPick:true,node:row.name,previous:p.selected});
  }
  function finishMeasured(reply){
    const job=selecting;
    if(!job||reply?.action!=='pick'||reply.requestId!==job.requestId)return;
    cancelMeasured();
    if(!reply.ok)return;
    queueMicrotask(()=>{
      const s=client.state,p=client.profile;
      if(!canStartMeasured(s,p)||selecting||reply.id!==job.id||p.id!==job.id||p.selected!==job.node||
        !Number.isSafeInteger(reply.linkRevision)||reply.linkRevision<=job.revision||p.revision!==reply.linkRevision||
        s.epoch!==job.epoch||s.mode!==job.mode||s.lease!==job.lease||s.networkRecovery?.generation!==job.generation||
        Date.now()<job.at-5000||Date.now()-job.at>=300000){
        if(canContinue()&&!blocked())notify('已预选。当前状态有变化，请确认线路后再连接。','warn');
        return;
      }
      sync();if(model().s===s&&primary(model()).key==='start')runPrimary({name:job.node,revision:p.revision,id:p.id});
    });
  }
  document.addEventListener('visibilitychange',()=>{if(document.hidden)cancelMeasured()});
  window.addEventListener('offline',cancelMeasured);
  // One explicit first-import action only. Keep ordinary save, manual connection,
  // automatic group consent, and the native Windows proxy prompt independent.
  client.firstConnect={
    available:s=>canContinue()&&s.nativeProxyPrompt===true&&s.lease==='off'&&
      !s.running&&!s.testing&&!s.parallel&&!s.libraryClosed&&!s.runtimeMissing&&!s.fault&&!s.uncertain&&
      !s.readOnly&&!s.private&&!client.private&&!s.pending&&!s.changedProfile&&!s.tun?.active&&
      !s.tun?.trialBusy&&!trialInProgress(s)&&navigator.onLine!==false&&['rule','global'].includes(s.mode),
    start(join,p){
      const s=client.state;
      if(!s||!this.available(s)||!canStartMeasured(s,p)||client.profile!==p||s.profiles.length!==1||
         s.epoch!==join.epoch||s.mode!==join.mode||p.id!==join.ticket||p.selected!==join.selected||
         p.count!==join.count||!p.remote||p.external||!(p.available>0)||!Number.isSafeInteger(p.revision)||
         (join.expire&&join.expire<=Date.now())||performance.now()-join.at>=15000)return;
      sync();
      if(model().s===s&&primary(model()).key==='start')runPrimary(null,join.selected);
    }
  };
  function runPrimary(expected=null,imported=''){
    const m=model(),s=client.state;
    if(!s||!canContinue()||s!==m.s||pendingStart||selecting)return;
    if(expected&&(!canStartMeasured(s,client.profile)||client.profile.selected!==expected.name||client.profile.revision!==expected.revision||client.profile.id!==expected.id))return;
    const a=primary(m);
    if(!a.key||a.key!==connectButton.dataset.command){schedule('connect');return}
    switch(a.key){
      case 'start':
        client.connectStart(ticket=>{
          const now=client.state;
          if(!canContinue()||pendingStart||now.epoch!==s.epoch||now.lease!==s.lease||now.mode!==s.mode||
             now.uncertain||now.tun?.active||trialInProgress(now)||now.fault||now.runtimeMissing||
             now.parallel||now.testing||now.operation||now.busy||client.profile?.id!==ticket.id||
             client.profile.revision!==ticket.revision||!Number.isSafeInteger(ticket.requestId))return false;
          connectionFailure=null;
          pendingStart={...ticket,reviewOnly:!!(expected||client.profile?.autoCount),measuredNode:expected?.name||imported,lease:now.lease,mode:now.mode,timer:setTimeout(()=>{
            clearStart();schedule('connect');
            if(canContinue())notify('等待启动结果超时。请核实当前状态后重试。','warn');
          },30000)};
          schedule('connect');return true;
        });return;
      case 'review':reviewConnection(s);return;
      case 'restore':client.proxyAction();return;
      case 'reviewChange':{
        const afterArchive=s.manualOff&&s.running?()=>{
          const now=client.state;
          // Only open a new review. A successful archive never grants
          // permission to change Windows or to start a different profile.
          if(!canContinue()||blocked()||!now?.running||now.lease!=='off'||now.epoch!==s.epoch||
             now.profileId!==s.profileId||now.mode!==s.mode||now.selected!==s.selected||
             now.port!==s.port||now.tun?.active||now.tun?.trialBusy||trialInProgress(now)||
             now.parallel||now.testing||now.busy||now.operation||now.uncertain||now.pending||now.fault||
             now.libraryClosed||now.runtimeMissing||client.inFlight||id('systemProxy').disabled)return;
          client.proxyAction();
        }:null;
        client.proxyAction(afterArchive);return;
      }
      case 'disconnect':client.disconnect();return;
      case 'trial':if(center.available())openCenter();else if(s.trial?.active&&s.lease==='owned')client.proxyAction();return;
      case 'inspect':if(center.available())openCenter(s.lease==='conflict'?'repair':'diagnostics');else action('profiles');return;
      case 'local':if(!id('powerToggle').disabled)client.power();return;
      default:action(a.key,connectButton);
    }
  }
  function connectionResult(reply){
    const t=pendingStart,s=client.state;
    if(!t||reply.action!=='start'||reply.requestId!==t.requestId)return;
    clearStart();
    if(!reply.ok){if(s)connectionFailure=sessionKey(s);return}
    if(!canContinue()||blocked()||!s||!s.running||s.epoch!==t.epoch+1||s.profileId!==t.id||
       (t.measuredNode&&s.selected!==t.measuredNode)||reply.id!==t.id||client.profile?.revision!==t.revision||s.lease!==t.lease||s.mode!==t.mode||
       s.busy||s.operation||s.tun?.active||s.tun?.trialBusy||trialInProgress(s)||s.testing||s.private||
       s.uncertain||s.parallel||s.fault||s.libraryClosed||s.runtimeMissing||id('systemProxy').disabled){
      if(canContinue()&&!blocked())notify('内核已启动。状态有变化，请在概览确认后继续。','warn');
      return;
    }
    if(t.reviewOnly)client.proxyAction();else reviewConnection(s);
  }
  function reviewConnection(s){
    const r=s.proxyReview;
    if(s.nativeProxyPrompt!==true||s.lease!=='off'||r?.ready!==true||r.local!==false||r.port!==0||
       !/^[a-f0-9]{32}$/i.test(s.takeoverKey)||s.pending||s.changedProfile||s.private||client.private||
       s.tun?.active||s.tun?.trialBusy||s.readOnly||s.testing||s.parallel||trialInProgress(s)){
      client.proxyAction();return;
    }
    if(!canContinue()||blocked()||!s.running||s!==client.state||client.inFlight||client.dialog.open||client.takeoverRequest)return;
    // The native window still verifies the lease, asks for confirmation, and
    // checks the live endpoint again before changing the current user settings.
    const requestId=++client.serial;
    client.takeoverRequest={requestId,epoch:s.epoch,stopping:false,overview:true};
    client.send('takeover',{requestId,lease:s.lease,mode:s.mode,previous:s.selected,takeoverKey:s.takeoverKey,confirmed:true});
    schedule('connect');
  }
  // Only the empty library needs import shortcuts. Normal sessions retain the live meters.
  const startWays=make('section','pm-first-ways'),stats=$('.pm-stats');
  startWays.setAttribute('aria-label','其他添加方式');startWays.hidden=true;
  const firstWay=(act,glyph,text,hint)=>{
    const b=btn('pm-first-way',act,text),copy=make('span');
    b.innerHTML=icon(glyph,23);b.title=hint;b.setAttribute('aria-haspopup','dialog');
    copy.append(make('b','',text),make('small','',hint));b.append(copy);startWays.append(b);return b;
  };
  const firstFile=firstWay('localFile','documentStack','本地文件','从电脑选择文件');
  const firstPaste=firstWay('pasteConfig','note','粘贴配置','粘贴已有的线路信息');
  const firstVerge=firstWay('verge','migrate','从 Clash Verge 导入','保留原有设置');
  const firstUrl=firstWay('add','link','订阅链接','手动输入订阅地址');
  stats.append(startWays);
  function firstRun(m){
    const {s}=m,empty=!!(s&&m.empty&&m.intro&&!m.locked&&!m.running&&!m.parallel&&!s.fault&&!s.runtimeMissing);
    if(startWays.hidden===empty){
      startWays.hidden=!empty;stats.classList.toggle('pm-welcome',empty);
      attr(stats,'aria-label',empty?'添加配置':'网络概况');
    }
    if(!empty)return;
    firstVerge.hidden=!!(s.testing||client.private||s.private);
    firstUrl.hidden=!s.canImportOrbit4;
    for(const b of [firstFile,firstPaste,firstUrl,firstVerge])b.disabled=!!m.busy;
  }
  // The first-use path only reflects foreground state. No automatic test,
  // switch or system proxy change takes place as a result of an import.
  const guide=make('ol','pc-guide'),dailyLine=make('div','pc-shortcuts');
  const suggest=btn('pc-suggest','dailySuggest'),health=btn('pc-health','dailyHealth');
  const suggestText=make('span'),healthText=make('span');
  let onboarding=false;
  for(const [i,title] of ['添加配置','选择线路','确认连接'].entries()){
    const li=make('li');
    li.append(make('b','',i+1),make('span','',title));guide.append(li);
  }
  guide.hidden=true;guide.setAttribute('aria-label','首次连接');
  suggest.innerHTML=icon('smartLine',17);suggest.append(suggestText);
  health.innerHTML=icon('pulse',17);health.append(healthText);
  for(const item of [suggest,health])item.setAttribute('aria-haspopup','dialog');
  dailyLine.append(suggest,health);dailyLine.hidden=true;
  $('.pm-caption').append(guide,dailyLine);
  function canSuggest(m){
    const {s}=m;
    return !!(m.has&&m.profile?.available>0&&!m.locked&&!m.parallel&&!m.busy&&!client.private&&
      !s.private&&!s.readOnly&&!s.fault&&!s.runtimeMissing&&!s.testing&&!trialInProgress(s));
  }
  function daily(m){
    const {s}=m;
    if(!s||page!=='home')return;
    const active=!m.parallel&&!m.locked&&!s.testing&&!s.runtimeMissing&&!s.fault;
    if(active&&m.empty)onboarding=true;
    if(s.lease==='owned'||s.tun?.active)onboarding=false;
    const step=m.empty?0:m.running?2:1;
    const welcome=active&&onboarding&&!s.canImportOrbit4;
    guide.hidden=!welcome;
    if(welcome&&guide.dataset.step!==String(step)){
      guide.dataset.step=String(step);
      for(const [i,li] of Array.from(guide.children).entries()){
        if(i===step)attr(li,'aria-current','step');else li.removeAttribute('aria-current');
        li.classList.toggle('pc-done',i<step);
        label(li.firstChild,i<step?'✓':i+1);
      }
    }
    const show=canSuggest(m),diagnose=active&&m.has&&m.running&&center.available()&&!m.busy&&!s.private&&!client.private;
    suggest.hidden=!show;health.hidden=!diagnose;dailyLine.hidden=!show&&!diagnose;
    if(show){
      // Live ranks may cover thousands of rows. Build them only on explicit
      // request or for a stopped profile with a completed local comparison.
      const rank=!m.running&&lineCheck.available()&&ranker.rank(),ready=rank?.best;
      const title=m.running?(s.standby?.smart&&s.standby.enabled?'智能守护中':'智能连接'):
        ready?'查看推荐线路':rank?.scopeCount?'帮我选线路':rank&&!m.loading?'调整选线范围':'智能连接';
      label(suggestText,!prefs.details&&title==='智能连接'?'帮我选线路':title);
      attr(suggest,'title',ready?'查看实测推荐 · '+nice(ready.row.name):title==='帮我选线路'?
        '预选最多三条候选线路。确认后再测试，保留当前选择。':'查看线路推荐、趋势和备用线路');
    }
    if(diagnose){
      const age=m.status==='已连接 · 系统代理'?Math.floor((Date.now()-s.readiness.webAt)/60000):-1;
      const n=s.networkRecovery;
      const hint=m.tone==='warn'?'排查原因':m.tone==='wait'&&n?.phase==='waiting'&&n.stage==='dhcp'&&[1,2,3].includes(n.attempt)?'等待地址 '+n.attempt+'/3':
        m.tone==='wait'&&['listenerWait','verifyWait'].includes(n?.stage)?'准备复核':'网络健康';
      label(healthText,age>=0?(age?age+' 分钟前验证':'刚刚验证'):m.previous?m.previous+'通过':hint);
      attr(health,'title',(m.proof?m.proof+' ':'')+'打开网络健康中心');
      attr(health,'aria-label',health.title);
    }
  }
  function hero(){
    const m=model(),{s,profile,busy,running,parallel,locked}=m;
    const engine=$('.pm-engine'),on=s?.lease==='owned',toggle=$('.pm-system .pm-switch'),sys=id('systemProxy');
    attr(toggle,'aria-checked',on);attr(toggle,'aria-busy',sys.getAttribute('aria-busy')||'false');
    for(const b of root.querySelectorAll('[data-act="toggle"]')){
      b.disabled=!s||parallel||(!on&&locked)||sys.disabled;
      attr(b,'title',parallel?'并行只读窗口保持原系统设置':s?.trial?.active?'打开试运行，选择恢复原设置或正式使用':s?.lease==='external'?'Windows 正在使用其他代理，星轨未接管':sys.title||'启动内核后可选择接管 Windows 系统代理');
    }
    const actionName={conflict:'检查代理',recoverable:'恢复代理',unsupported:'系统代理受限'}[s?.lease]||'系统代理';
    label($('.pm-system-label'),actionName);
    engine.hidden=page!=='home'||!m.has||parallel||!!s?.runtimeMissing||!!s?.fault;
    const engineTitle=running?'停止内核':'启动内核';
    engine.disabled=!!id('powerToggle').disabled||!s;
    if(engine.dataset.engineAction!==engineTitle){
      engine.dataset.engineAction=engineTitle;engine.innerHTML=icon('power',15);engine.append(make('span','',engineTitle));engine.setAttribute('aria-label',engineTitle);
    }
    attr(engine,'data-running',running?'1':'0');attr(engine,'title',running?'停止星轨内核  ·  本机端口 '+s.port:'仅启动本机内核，系统代理保持原状');
    const idx=modes.indexOf(s?.mode||'rule'),seg=$('.pm-segments');seg.style.setProperty('--pm-mode',String(Math.max(0,idx)));
    $('.pm-moving').hidden=!!s?.uncertain;
    for(const b of seg.querySelectorAll('[data-mode]')){
      const i=+b.dataset.mode,legacyControl=document.querySelector('[data-client-mode="'+modes[i]+'"]');
      attr(b,'aria-pressed',i===idx&&!s?.uncertain);
      b.disabled=!s||busy||locked||parallel||!!s.fault||!!s.runtimeMissing||!!legacyControl?.disabled;
      if(s?.trial?.active||s?.trial?.phase==='starting')b.title='试运行期间保留当前分流模式';
      else if(b.title==='试运行期间保留当前分流模式')b.removeAttribute('title');
    }
    const name=$('.pm-node'),status=$('.pm-status'),source=$('.pm-source'),tip=m.current?.name||m.hero;
    const title=!prefs.details&&m.direct&&m.hero==='直连模式'?'本地网络':m.hero;
    routeTitle(name.querySelector('strong'),title);attr(name,'title',m.cta==='quick'?tip+'  ·  切换线路  Ctrl+K':m.cta==='add'?'添加订阅或配置':m.hero);
    attr(name,'aria-label',name.title);name.disabled=!m.canHero;attr(name,'data-intro',m.intro?'1':'0');
    if(name.dataset.iconUsed!==m.cta){name.querySelector('span:not(.o77-place)').innerHTML=icon(m.cta==='quick'?'down':m.intro?'arrow':'chevron',17);name.dataset.iconUsed=m.cta}
    name.querySelector('span:not(.o77-place)').hidden=!m.cta||m.cta==='add';
    if(m.cta==='previewFallback'){
      attr(name,'title',m.hero+' · 打开分流实验室');attr(name,'aria-label',name.title);
      attr(name,'aria-haspopup','dialog');name.removeAttribute('aria-keyshortcuts');
    }else if(m.cta==='quick'){
      attr(name,'aria-haspopup','dialog');attr(name,'aria-keyshortcuts','Control+K');
    }else{
      name.removeAttribute('aria-haspopup');name.removeAttribute('aria-keyshortcuts');
    }
    drawPrimary(m);firstRun(m);daily(m);
    const plain=clarity.describe(m,!prefs.details);
    clarity.sync(m,!prefs.details,plain);
    drawSignal(m);label(status,plain.headline);attr(status,'title',m.proof||m.status);attr($('.pm-caption'),'data-tone',m.tone);
    const hint=!prefs.details&&m.empty&&m.intro&&!m.s?.canImportOrbit4?'添加自己的订阅，星轨帮你准备好线路。':m.source;
    label(source,hint);attr(source,'title',hint);source.toggleAttribute('hidden',!hint||plain.basic);
    $('.pm-detail i').toggleAttribute('hidden',!hint||plain.basic);
    attr($('.pm-detail'),'title',m.dest?[m.dest.hint,m.origin?.hint,s?.mode==='rule'?'每条连接按规则决定实际出口':''].filter(Boolean).join(' · '):m.status);
  }
  function globeState(){
    const m=model(),v=read(),paused=hidden||document.hidden||!showing()||page!=='home'||blocked()||['quick','menu','origin'].includes(overlayName);
    if(paused){globe.pause(true);return}
    globe.update({origin:m.origin?.approx?{...m.origin,name:m.origin.name+' · 示例'}:m.origin,destination:m.dest,dark:m.dark,steady:root.dataset.steady==='1',routeKey:m.s?.selected||'',active:m.activePath,grid:prefs.grid,showPath:prefs.path,showLight:prefs.light,plane:prefs.plane,detail:overlayName==='city'&&innerWidth>=1010});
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
    const top=screen.querySelector('.pm-info-scroll')?.scrollTop||0,body=make('div','pm-scroll pm-info-scroll');
    screen.replaceChildren(body);queueMicrotask(()=>{if(body.isConnected)body.scrollTop=top});return body;
  }
  // Build cards from the local summary only. Refreshing or filtering this shelf never downloads a profile.
  let nextExpiry=Infinity;
  const subBytes=n=>{
    const unit=Math.min(6,Math.floor(Math.log2(Math.max(1,n))/10));
    return +(n/1024**unit).toFixed(1)+' '+['B','KB','MB','GB','TB','PB','EB'][unit];
  };
  const subTime=stamp=>{
    if(!Number.isFinite(stamp)||stamp<=0||stamp>8640000000000000)return '';
    const d=new Date(stamp),two=n=>String(n).padStart(2,'0');
    return d.getFullYear()+'/'+two(d.getMonth()+1)+'/'+two(d.getDate())+' '+two(d.getHours())+':'+two(d.getMinutes());
  };
  function subQuota(p,body){
    const known=Number.isFinite(p.used)&&p.used>=0,limited=Number.isFinite(p.total)&&p.total>0;
    if(!known||!limited){
      if(!p.remote&&!limited&&!(known&&p.used>0))return;
      const missing=make('span','psb-unreported',known?'已用 '+subBytes(p.used)+' · 未提供总量':
        limited?'总量 '+subBytes(p.total)+' · 未提供已用流量':'未提供流量信息');
      body.append(missing);return;
    }
    const quota=make('span','psb-usage'),bar=make('progress','psb-progress'),left=p.total-p.used;
    const ratio=p.used/p.total;
    const pct=ratio>=1?'100%':ratio>0&&ratio<.01?'<1%':Math.floor(ratio*100)+'%';
    const rest=left>0?'剩余 '+subBytes(left):left<0?'超出 '+subBytes(-left):'流量已用完';
    const text=make('span','psb-summary');
    const used=make('span','psb-used','已用 '+subBytes(p.used)+' / '+subBytes(p.total));
    const amount=make('b','psb-rest',rest);
    text.append(used,amount);
    bar.max=p.total;bar.value=Math.min(p.total,p.used);bar.setAttribute('aria-label','已用流量');
    bar.setAttribute('aria-valuetext',used.textContent+'，'+rest);
    quota.dataset.level=left<=0?'full':ratio>=.9?'low':'ok';
    bar.title=left<0?rest:'已用 '+pct;
    quota.append(text,bar);body.append(quota);
  }
  function subCard(p,chosen,running,busy,now){
    const b=btn('pm-listrow pm-subrow psb-card','profile');
    b.dataset.id=p.id;b.title=p.name;b.disabled=busy;
    const head=make('span','psb-head'),glyph=make('span','psb-icon'),col=make('span','psb-caption');
    b.dataset.kind=p.remote?'remote':'local';
    glyph.innerHTML=icon(p.remote?'subscription':'documentStack',24);
    const type=p.remote?'远程订阅':'本地配置';
    const mode=p.review?'待检查':p.remote?(p.interval>0?'每 '+p.interval+' 小时更新':'手动更新'):'';
    col.append(make('b','psb-name',p.name),make('span','psb-kind',[type,mode].filter(Boolean).join(' · ')));
    head.append(glyph,col);
    if(chosen){
      const state=running?'运行中':'已选';
      head.append(make('span','pm-stamp',state));b.dataset.chosen='1';
    }
    head.insertAdjacentHTML('beforeend',icon('chevron',15));
    const metrics=make('span','psb-stats');
    for(const [key,title] of [['count','线路'],['regions','地区'],['groupCount','策略组']]){
      const cell=make('span','psb-cell'),v=p[key];
      cell.append(make('b','',Number.isSafeInteger(v)&&v>=0?v:'—'),make('span','',title));
      metrics.append(cell);
    }
    b.append(head,metrics);
    subQuota(p,b);
    const foot=make('span','psb-meta');
    const note=(g,text,cls='')=>{
      const tag=make('span','psb-note '+cls);tag.innerHTML=icon(g,15);tag.append(make('span','',text));foot.append(tag);
    };
    const expiry=subTime(p.expire),updated=subTime(p.updated);
    if(expiry){
      const expired=p.expire<=now;
      note('calendar',(expired?'已过期 · ':'到期 ')+expiry,expired?'psb-expired':'');
    }
    const status=client.refreshLabel(p);
    if(status){
      const wrap=make('span','pm-refresh');wrap.dataset.tone=status.warn?'wait':'ok';
      wrap.append(make('span','',status.label));wrap.title=status.label;foot.append(wrap);
    }else if(updated)note('clock','更新于 '+updated);
    if(foot.childElementCount)b.append(foot);
    b.setAttribute('aria-label',[p.name,type,chosen?(running?'运行中':'已选'):'',p.count+' 条线路','打开配置管理'].filter(Boolean).join('，'));
    b.setAttribute('aria-description',[mode,b.querySelector('.psb-summary')?.innerText,foot.innerText].filter(Boolean).join('，'));
    return b;
  }
  function subToolbar(body,profiles,busy){
    const tools=make('div','psb-tools'),title=make('h3','psb-title','我的配置');
    const find=make('div','psb-find'),q=make('input','psb-query'),clear=btn('psb-clear','','清空搜索');
    const add=btn('psb-add','add','添加订阅或文件');
    add.innerHTML=icon('plus',17);add.append('添加订阅或文件');add.disabled=busy;add.title='支持订阅地址、本地文件或粘贴配置';
    find.innerHTML=icon('search',17);q.type='search';q.maxLength=96;q.placeholder='搜索配置';q.autocomplete='off';q.spellcheck=false;
    q.setAttribute('aria-label','搜索配置');q.setAttribute('aria-keyshortcuts','Control+f');
    clear.innerHTML=icon('close',13);
    const count=make('span','psb-count',profiles.length);count.setAttribute('role','status');
    const shortcut=make('kbd','psb-shortcut','Ctrl + F');shortcut.setAttribute('aria-hidden','true');
    title.append(count);find.append(q,shortcut,clear);tools.append(title,find,add);body.before(tools);
    const list=body.querySelector('.psb-cards'),cards=[...list.children];
    const empty=make('div','psb-nomatch');empty.setAttribute('role','status');
    const reset=btn('psb-reset','','显示全部配置');reset.textContent='显示全部配置';
    empty.append(make('b','','没有找到匹配的配置'),reset);list.after(empty);
    const normalize=s=>s.normalize('NFKC').toLowerCase().replace(/\s+/g,'');
    const names=cards.map(b=>normalize(b.querySelector('.psb-head').textContent));
    const filter=()=>{
      const keys=q.value.trim().split(/\s+/).filter(Boolean).map(normalize);
      let hits=0;
      cards.forEach((b,i)=>{b.hidden=!keys.every(k=>names[i].includes(k));if(!b.hidden)hits++});
      count.textContent=keys.length?hits+' / '+cards.length:String(cards.length);
      list.hidden=!hits;empty.hidden=!!hits;clear.hidden=!q.value;shortcut.hidden=!!q.value;
      list.dataset.single=hits===1?'1':'0';
    };
    const resetList=()=>{q.value='';filter();body.scrollTop=0;q.focus()};
    q.oninput=()=>{filter();body.scrollTop=0};
    reset.onclick=clear.onclick=e=>{e.stopPropagation();resetList()};
    find.onclick=e=>{if(e.target!==q)q.focus()};
    q.onkeydown=e=>{
      if(e.isComposing||e.keyCode===229)return;
      if(e.key==='Escape'&&q.value){e.preventDefault();e.stopPropagation();resetList()}
      if(e.key==='ArrowDown'||e.key==='Enter'&&q.value.trim()){
        e.preventDefault();
        const first=list.querySelector('button:not([hidden]):enabled');
        if(first)first.focus();else if(!empty.hidden)reset.focus();
      }
    };
    return value=>{q.value=value;filter()};
  }
  function subs(){
    const {s,profiles,profile,running,locked,parallel,busy}=model(),now=Date.now();
    const restricted=!s||parallel||s.fault||s.runtimeMissing||locked;
    const rows=restricted?[]:profiles;
    nextExpiry=Infinity;
    for(const p of rows)if(Number.isFinite(p.expire)&&p.expire>now)nextExpiry=Math.min(nextExpiry,p.expire);
    const focus=document.activeElement,old=screen.querySelector('.psb-query');
    const body=infoPane(JSON.stringify(['subs',s?.canImportOrbit4,center.available(),enabled('profileCompare'),
      rows.map(p=>[p.id,p.updated,p.name,p.remote,p.count,p.regions,p.groupCount,p.review,p.interval,p.expire,p.expire<=now,p.total,p.used,p.refresh]),
      running,profile?.id,parallel,locked,s?.testing,s?.runtimeMissing,s?.fault,busy,!!s]));
    if(!body)return;
    if(restricted){
      const group=section(body,'本机配置库');
      item(group,'stack',!s?'正在读取本机状态':parallel?'并行只读':s.fault?'配置读取异常':s.runtimeMissing?'组件不完整':'打开本机代理库',locked?'library':'advanced',locked?'确认后在本机打开加密的配置库':'查看运行状态和可用工具').disabled=!s||busy;return;
    }
    if(!profiles.length){
      const welcome=make('div','psb-welcome'),mark=make('span','psb-icon');
      mark.innerHTML=icon('subscription',28);
      const add=btn('psb-add','add','添加订阅或文件');
      add.innerHTML=icon('plus',17);add.append('添加订阅或文件');add.disabled=busy;add.setAttribute('aria-haspopup','dialog');
      welcome.append(mark,make('b','','添加第一份配置'),add);
      body.append(welcome);
    }else{
      const list=make('div','psb-cards');body.append(list);
      const sorted=[...profiles].sort((a,b)=>Number(b.id===profile?.id)-Number(a.id===profile?.id));
      for(const p of sorted)list.append(subCard(p,p.id===profile?.id,running,busy,now));
      const restore=subToolbar(body,profiles,busy);restore(old?.value||'');
      if(old&&focus===old){
        const q=screen.querySelector('.psb-query');q.focus({preventScroll:true});q.setSelectionRange(old.selectionStart,old.selectionEnd);
      }else if(focus?.matches('.psb-card')){
        [...list.children].find(b=>!b.hidden&&b.dataset.id===focus.dataset.id)?.focus({preventScroll:true});
      }
    }
    const admin=section(body,profiles.length?'管理':'更多方式');
    if(!profiles.length){
      if(s.canImportOrbit4)item(admin,'download','从星轨 4 导入','migrate','本机复制并重新加密，不会启动内核或接管系统代理','purple').disabled=busy;
    }
    if(profiles.length&&enabled('profileCompare'))item(admin,'compare','配置对比','profileCompare','比较两份配置，或查看同一订阅的历史版本','purple').setAttribute('aria-haspopup','dialog');
    if(profiles.length)item(admin,'stack','代理、规则与策略组','profiles','管理配置、更新订阅、测速或切换当前配置','');
    if(!s.testing)item(admin,'download','从 Clash Verge 导入','verge','一键保留原订阅链接，自动跳过已有来源','teal').disabled=busy;
    if(center.available()&&!s.testing)item(admin,'migrate','迁移助手','migration','检查兼容性、试运行和原代理连接','purple').setAttribute('aria-haspopup','dialog');
    if(!running&&!s.testing)item(admin,'pulse','只读监控 Clash Verge','observer','单独授权查看现有线路与流量','teal').disabled=busy;
    if(!admin.childElementCount){admin.previousElementSibling?.remove();admin.remove()}
    const foot=make('p','pm-endnote psb-end');foot.innerHTML=icon('shield',14);foot.append('配置和订阅地址加密保存在本机。');
    body.append(foot);
  }
  // Small vector previews use only local, fixed artwork. No network lookups
  // or extra globe contexts, and no actual subscription labels on the cards.
  function previewArt(key){
    const scene=(night,tag)=>{
      const id='pc67'+key+tag;
      const [base,edge,rail,ink,sea,water,land,track,star]=night?
        ['#12223c','#263957','#203550','#d5e7ff','#244ea5','#0b1e52','#5673b2','#8cd7ff','#ffd89a']:
        ['#f6fbff','#d8ecff','#dceeff','#506b90','#6cbaff','#2d6bdf','#c1e7ff','#fff','#fff'];
      return `<defs>
       <linearGradient id="${id}bg" x2="1" y2="1"><stop stop-color="${base}"/><stop offset="1" stop-color="${edge}"/></linearGradient>
       <radialGradient id="${id}o" cx=".35" cy=".24" r=".78"><stop stop-color="${sea}"/><stop offset=".83" stop-color="${water}"/><stop offset="1" stop-color="${sea}"/></radialGradient>
       <clipPath id="${id}map"><circle cx="163" cy="60" r="42"/></clipPath>
       </defs>
       <path fill="url(#${id}bg)" d="M0 0h220v106H0z"/><path fill="${rail}" d="M0 0h46v106H0z"/>
       <circle cx="8" cy="8" r="2.2" fill="#ff6866"/><circle cx="15" cy="8" r="2.2" fill="#ffbf41"/><circle cx="22" cy="8" r="2.2" fill="#38cb73"/>
       <rect x="5" y="21" width="36" height="11" rx="4" fill="#1381fa"/>
       <path stroke="${ink}" stroke-opacity=".5" stroke-width="3" stroke-linecap="round" d="M9 41h20M9 52h26M9 63h17M9 74h23M9 96h13"/>
       <path stroke="${ink}" stroke-linecap="round" stroke-width="4" opacity=".45" d="M58 11h23M194 11h13M59 60h30"/>
       <path stroke="${ink}" stroke-linecap="round" stroke-width="7" d="M60 47h39"/>
       <rect x="56" y="72" width="32" height="11" rx="5" fill="#1887ff"/>
       <circle cx="163" cy="60" r="44" fill="#88ceff" opacity=".28"/>
       <circle cx="163" cy="60" r="42" stroke="#b0eaff" stroke-width=".9" fill="url(#${id}o)"/>
       <g clip-path="url(#${id}map)">
       <path fill="${land}" d="M118 30l18-12 32-3 16 8-7 7 6 4-14 4 4 6-6 4-6-6-4 6 6 9-9 8-8-7-5 8 6 9-5 3-5-13-8-7-8 1zm63 63 2-9-12-6-9 2-2 9 9-2 6 7zM212 33l-14 3-10 13 5 14 9 7 6-5z"/>
       <path class="pa-grid" d="M118 60h90M123 43q40-14 80 0M123 77q40 14 80 0M163 18v84M159 18q-37 40 0 84M167 18q37 40 0 84" fill="none" stroke="#e0f6ff" opacity=".4" stroke-width=".65"/>
       ${night?'<path class="pa-lights" d="M141 53h1m6 1h1m2-3h1m-6 7h1m-3-8h1m12 6h1m-4 3h1m-18-11h1m23-5h1m10-6h1m3 46h1m-40-28h1m9 7h1m10-15h1m-6 1h1m-7-3h1m13-6h1m31 13h1m6 6h1" stroke="#ffe5a5" stroke-linecap="round" stroke-width="1.6"/>':''}
       </g>
       <g class="pa-route"><path d="M137 62Q162 9 194 56" stroke="${track}" stroke-width="1.8" fill="none"/>
       <circle cx="137" cy="62" r="3.2" fill="#30ddab" stroke="white"/><circle cx="194" cy="56" r="3.2" stroke="white" fill="#ff825d"/>
       <path class="pa-plane" d="M157 35h4l-3-6h2l6 6h4q3 1 0 2h-4l-6 6h-2l3-6h-4l-2 2h-1l1-3-1-3h1z" fill="${star}" stroke="${water}" stroke-width=".6"/></g>`;
    };
    const both=key==='system';
    return '<svg aria-hidden="true" viewBox="0 0 220 106" preserveAspectRatio="xMidYMid meet">'+(both?
      '<defs><clipPath id="pc67split"><path d="M0 0H140L97 106H0Z"/></clipPath></defs>'+scene(true,'d')+'<g clip-path="url(#pc67split)">'+scene(false,'l')+'</g>':
      scene(key==='dark','p'))+'</svg>';
  }
  let searchSetting='',scopeSetting='all',beforeSearch=0;
  const settingsAliases={
    color:'浅色 深色 跟随系统 颜色 外观 主题 模式 澄境',
    genesis:'开屏 片头 启动动画 星启 静夜 晨曦 极光',
    mobileLink:'互联 同步 配对 遥控 订阅 手机 数据线 绑定 安卓 扫码 USB Android',autoOpen:'开机 自启 登录 双击 自动连接',preferences:'开机 自启 通知 快捷键 热键',micro:'动画 交互 减少动态效果',path:'航线 路径 飞机',plane:'飞机',
    appRouting:'程序 进程 应用组 固定 IP 地区 出口 全局 直连 推荐 exe',appRules:'程序 进程 路由 直连 拒绝 联网策略 exe',appTraffic:'应用体检 连接质量 进程 分流',smart:'节点 延迟 备线',health:'故障 诊断',storage:'清理 空间 旧版',
    origin:'位置 城市 定位',split:'布局 分屏',grid:'地图 网格',standby:'自动 故障转移',
    softwareUpdate:'升级 检查更新 版本',center:'接管 系统代理 试运行',repair:'还原 回退',
    editNetwork:'端口 虚拟网卡 DNS 代理',lineCheck:'测速 节点 延迟',migration:'导入 迁移',advanced:'专业模式'
  };
  function settingsToolbar(body){
    const tools=make('div','pa-tools'),scopes=make('div','pa-scopes'),find=make('div','pa-find');
    scopes.setAttribute('role','group');scopes.setAttribute('aria-label','设置分类');
    const glass=make('span','pa-glass'),input=make('input','pa-in'),clear=btn('pa-clear','','清除搜索');
    glass.innerHTML=icon('search',17);
    input.type='search';input.placeholder='搜索设置';input.setAttribute('aria-label','搜索设置');
    input.maxLength=60;input.autocomplete='off';input.value=searchSetting;
    input.setAttribute('aria-keyshortcuts','Control+f');
    const shortcut=make('kbd','pa-shortcut','Ctrl + F');shortcut.setAttribute('aria-hidden','true');
    const count=make('span','pa-count');count.setAttribute('role','status');
    clear.innerHTML=icon('close',14);
    const focusSearch=()=>input.focus({preventScroll:true});
    const filter=()=>{
      const prior=!!searchSetting.trim(),query=input.value.trim();
      if(!prior&&query)beforeSearch=body.scrollTop;
      filterSettings(body);
      body.scrollTop=query?0:beforeSearch;
    };
    clear.onclick=e=>{e.stopPropagation();input.value='';filter();focusSearch()};
    input.oninput=filter;
    find.onclick=e=>{if(!clear.contains(e.target)&&e.target!==input)focusSearch()};
    input.onkeydown=e=>{
      if(e.isComposing||e.keyCode===229)return;
      if(e.key==='Escape'&&input.value){e.preventDefault();e.stopPropagation();clear.click();return}
      // Move focus only. Searching must never apply a switch or start a network operation.
      if(e.key==='ArrowDown'||(e.key==='Enter'&&input.value.trim())){
        e.preventDefault();
        const first=body.querySelector('.pm-listrow:not([hidden]):enabled,.pa-picker:not([hidden]) [aria-pressed=true]');
        first?.focus();
      }
    };
    for(const [key,name] of Object.entries({all:'全部',appearance:'外观',network:'连接',general:'通用'})){
      if(key!=='all'&&!body.querySelector('[data-section="'+key+'"]'))continue;
      const b=btn('pa-scope','',name);b.dataset.scope=key;b.textContent=name;
      b.onclick=e=>{
        e.stopPropagation();
        if(scopeSetting===key&&!input.value)return;
        scopeSetting=key;input.value='';filterSettings(body);body.scrollTop=beforeSearch=0;
      };
      b.onkeydown=e=>{
        if(!['ArrowLeft','ArrowRight','Home','End'].includes(e.key))return;
        e.preventDefault();
        const list=[...scopes.children],i=list.indexOf(b);
        const next=list[e.key==='Home'?0:e.key==='End'?list.length-1:(i+(e.key==='ArrowRight'?1:-1)+list.length)%list.length];
        next.focus();next.click();
      };
      scopes.append(b);
    }
    if(!scopes.querySelector('[data-scope="'+scopeSetting+'"]'))scopeSetting='all';
    find.append(glass,input,shortcut,count,clear);tools.append(scopes,find);body.before(tools);
  }
  function settingsGroup(column,key,title){
    const block=make('section','pa-block');block.dataset.section=key;column.append(block);
    const g=section(block,title);g.classList.add('pa-group');return g;
  }
  function addAppearance(column){
    const group=settingsGroup(column,'appearance','外观'),head=group.previousElementSibling;
    group.classList.add('pa-look');head.append(make('span','pa-edition','澄境 4.0'));
    const style=make('div','pm-listrow pm-prefrow pa-picker'),choice=make('div','pm-choice pa-options');
    choice.setAttribute('role','group');choice.setAttribute('aria-label','外观');
    for(const [key,n] of Object.entries(colors)){
      const b=btn('pa-scheme','color',n),card=make('span','pa-image'),name=make('span','pa-caption',n),check=make('span','pa-check');
      b.dataset.color=key;
      b.onkeydown=e=>{
        if(!['ArrowRight','ArrowLeft'].includes(e.key))return;
        e.preventDefault();
        const options=[...choice.children],pos=options.indexOf(b);
        const next=options[(pos+(e.key==='ArrowRight'?1:-1)+options.length)%options.length];
        next.focus();next.click();
      };
      card.innerHTML=previewArt(key);check.innerHTML=icon('tick',13);
      name.prepend(check);b.append(card,name);choice.append(b);
    }
    style.append(choice);group.append(style);
    return group;
  }
  function filterSettings(body){
    const tools=screen.querySelector('.pa-tools'),input=tools.querySelector('.pa-in');
    searchSetting=input.value;
    const normalize=s=>s.normalize('NFKC').toLowerCase().replace(/\s+/g,'');
    const keys=searchSetting.trim().split(/\s+/).filter(Boolean).map(normalize);
    const searching=keys.length>0,scope=searching?'all':scopeSetting;
    tools.querySelector('.pa-clear').hidden=!searchSetting;
    tools.querySelector('.pa-shortcut').hidden=!!searchSetting;
    for(const b of tools.querySelectorAll('.pa-scope')){
      const on=b.dataset.scope===scope;b.setAttribute('aria-pressed',String(on));b.tabIndex=on?0:-1;
    }
    let count=0;
    for(const g of body.querySelectorAll('.pa-group')){
      const block=g.parentElement,heading=g.previousElementSibling,category=block.dataset.section;
      let matches=0;
      for(const r of g.querySelectorAll(':scope > .pm-listrow')){
        const name=r.dataset.pref||r.dataset.act||'color';
        const text=normalize([category==='network'?'连接':'',heading.textContent,r.textContent,settingsAliases[name]||''].join(' '));
        const filtered=scope!=='all'&&category!==scope||!keys.every(k=>text.includes(k));
        if(name==='softwareUpdate')r.toggleAttribute('data-filtered',filtered);
        r.hidden=filtered||(name==='softwareUpdate'&&!updates.available());
        if(!r.hidden)matches++;
      }
      block.hidden=!matches;count+=matches;
    }
    for(const column of body.querySelectorAll('.pa-column'))column.hidden=!column.querySelector('.pa-block:not([hidden])');
    const result=tools.querySelector('.pa-count');
    result.textContent=searching?count+' 项':'';result.hidden=!searching;
    body.dataset.search=searching?'1':'0';
    body.dataset.scope=scope;
    body.querySelector('.pa-none').hidden=!!count;
    body.querySelector('.pm-endnote').hidden=searching||scope!=='all';
  }
  window.addEventListener('orbit-engine-change',e=>{
    const {s,parallel,locked,busy}=model()||{};
    if(!s?.engineChoice||parallel||locked||busy||s.running||s.fault||s.runtimeMissing||s!==client.state||
       page!=='settings'||!['native','auto','mihomo'].includes(e.detail)||s.engineChoice===e.detail)return;
    client.send('engineChoice',{choice:e.detail,previous:s.engineChoice,confirmed:true});
  });
  function settings(){
    const {s,parallel,locked,busy}=model();
    const canCheck=independence.available()&&!parallel,canCompare=lineCheck.available();
    const canStore=storage.available()&&!parallel,canManage=center.available()&&!parallel;
    const canEdit=s&&!parallel&&!locked&&!s.fault&&!s.runtimeMissing;
    const canApps=!!(canEdit&&client.ruleEdit&&!client.private&&!s.testing&&!s.private&&!s.readOnly&&s.engine==='native');
    const backup=canEdit&&s.standby&&s.engine==='native'&&!s.testing?s.standby:null;
    const focused=document.activeElement,wasSearching=focused?.matches('.pa-in');
    const selection=wasSearching?[focused.selectionStart,focused.selectionEnd]:null;
    const body=infoPane(JSON.stringify(['settings',!!s?.engineChoice,updates.available(),parallel,mobile.available(),canCheck,canCompare,canStore,canManage,enabled('ruleLab'),enabled('appTraffic'),enabled('profileCompare'),!!canEdit,canApps,!!backup,backup?.phase,backup?.smart,backup?.enabled,backup?.continuous,backup?.transfers]));
    if(body){
      const layout=make('div','pa-layout'),personal=make('div','pa-column'),connection=make('div','pa-column');
      layout.append(personal,connection);body.append(layout);
      const look=addAppearance(personal);
      for(const [key,text,g,color] of [['details','首页显示连接细节','switches','teal'],['split','宽屏分栏概览','side',''],['micro','界面微动效','switches','teal'],['grid','经纬网','globe',''],['path','线路轨迹','orbitPath','teal'],['plane','航线飞机','plane','purple'],['light','夜间城市灯光','moon','gold']]){
        const b=item(look,g,text,'preference','',color);b.dataset.pref=key;b.setAttribute('role','switch');b.lastChild.remove();b.append(make('span','pm-switch'));
      }
      if(window.OrbitGenesis)window.OrbitGenesis.settings(settingsGroup(personal,'appearance','开屏动画'),notify,()=>go('home'));
      if(!parallel&&s?.engineChoice)window.PrismEngine?.mount(settingsGroup(connection,'network','转发内核'),s,{parallel,locked,busy});
      if(canCheck||canManage){
        const network=settingsGroup(connection,'network','接管与恢复');
        if(window.OrbitDesktop?.open&&s&&!s.testing&&!s.parallel)
          item(network,'power','启动时自动连接','autoOpen','分别设置打开星轨和登录 Windows 时的行为','teal').setAttribute('aria-haspopup','dialog');
        if(canManage){
          item(network,'migrate','迁移助手','migration','从 Clash Verge 导入配置，检查能否独立运行','purple').setAttribute('aria-haspopup','dialog');
          item(network,'pulse','网络健康中心','health','检查网络出口和应用连接质量','green').setAttribute('aria-haspopup','dialog');
          item(network,'shield','接管与诊断','center','试运行或切换 Windows 系统代理').setAttribute('aria-haspopup','dialog');
          item(network,'repair','网络恢复','repair','恢复原代理、检查临时网卡或清理 DNS 缓存','gold').setAttribute('aria-haspopup','dialog');
        }
        if(canCheck)item(network,'verify','独立运行检查','independence','核对代理、端口连接和登录启动项','teal').setAttribute('aria-haspopup','dialog');
      }
      if(canEdit||canCompare||enabled('ruleLab')||enabled('appTraffic')||enabled('profileCompare')){
        const network=settingsGroup(connection,'network','线路与分流');
        if(canEdit)item(network,'smartLine','智能连接','smart','查看评分与趋势，设置断线自动切换','teal').setAttribute('aria-haspopup','dialog');
        if(canCompare)item(network,'plane','线路优选','lineCheck','快测或对比最多六条线路','purple').setAttribute('aria-haspopup','dialog');
        if(canEdit&&!s.testing&&!s.private&&!s.readOnly&&!client.private&&window.OrbitAppRouting)
          item(network,'switches','应用分流','appRouting','官方推荐、应用组与固定 IP','teal').setAttribute('aria-haspopup','dialog');
        if(canApps)item(network,'note','进程规则','appRules','按进程名编辑本地规则草稿','purple').setAttribute('aria-haspopup','dialog');
        if(canEdit)item(network,'globe','网络与规则','editNetwork','本机端口、DNS、TUN 例外与分流');
        if(enabled('ruleLab'))item(network,'branches','分流实验室','ruleLab','在本机预演分流，比较规则草稿','purple').setAttribute('aria-haspopup','dialog');
        if(enabled('appTraffic'))item(network,'appgraph','应用流量','appTraffic','按应用看用量、做体检','teal').setAttribute('aria-haspopup','dialog');
        if(enabled('profileCompare'))item(network,'compare','配置对比','profileCompare','比较订阅和历史版本','gold').setAttribute('aria-haspopup','dialog');
        if(backup){
          const note=backup.enabled&&backup.recovery?(backup.rememberActive?'自动恢复已开启 · 已记住':'自动恢复已开启 · 仅本次'):
            backup.remembered&&!backup.enabled?'已记住备用线路 · 查看状态':backup.smart&&backup.enabled?'智能守护中 · 查看或停止':backup.continuous&&backup.enabled&&['armed','checking','cooldown','switching'].includes(backup.phase)?
            (backup.phase==='cooldown'?'持续守护 · 冷却中':'持续守护中')+(backup.transfers?' · 已切换 '+backup.transfers+' 次':''):'设置备用顺序，选择切换一次或持续守护';
          item(network,'repeat','备用线路','standby',note,'purple');
        }
      }
      const system=settingsGroup(personal,'general','通用');
      if(!parallel&&mobile.available()){
        const device=item(system,'link','星轨互联','mobileLink','绑定手机，同步订阅和管理遥控权限','teal');
        device.setAttribute('aria-haspopup','dialog');
        const mark=device.querySelector('.pm-icon');if(mark)mark.outerHTML=mobile.glyph(19);
      }
      item(system,'origin','地图起点','origin');
      updates.settings(item(system,'download','软件更新','softwareUpdate'));
      const teaser=item(system,'orbitPath','下个版本预告 · 星域','domainTeaser','一个标签，一个应用，一个独立空间','purple');
      const intro=make('div','pa-domain-intro');
      intro.id='pa-domain-intro';intro.hidden=true;
      teaser.setAttribute('aria-expanded','false');teaser.setAttribute('aria-controls',intro.id);
      intro.append(
        make('p','','星域是星轨正在开发的可选插件。每个标签只运行一个应用，分别保存配置和工作文件。'),
        make('p','','切换标签时，原来的应用可以继续在后台运行。关闭时，你可以保留空间供下次使用，也可以删除空间和其中的文件副本。'),
        make('p','','我们还计划让你为每个空间单独选择线路，断线时只暂停受影响空间的联网。'),
        make('strong','','目前仅作预告，暂不开放下载或体验。')
      );
      system.append(intro);
      if(canStore)item(system,'disk','版本与存储','storage','管理已安装的版本、桌面入口和更新缓存','teal').setAttribute('aria-haspopup','dialog');
      item(system,'cog','更多设置','preferences','启动、托盘、快捷键、监测与地图','purple');
      item(system,navIcons.advanced,proLabel,'advanced','打开完整监控台和工具');
      const empty=make('div','pa-none');empty.setAttribute('role','status');
      const glass=make('span','pa-empty-icon');glass.innerHTML=icon('search',32);
      const reset=btn('pa-reset','','清除关键词');reset.textContent='清除关键词';
      reset.onclick=e=>{e.stopPropagation();screen.querySelector('.pa-clear').click()};
      empty.append(glass,make('b','','没有找到相关设置'),make('span','','试试「更新」「测速」或「外观」'),reset);
      settingsToolbar(body);
      body.append(empty,make('p','pm-endnote','星轨 7.8.32  ·  澄境 4.0'));filterSettings(body);
      if(wasSearching){
        const input=screen.querySelector('.pa-in');input.focus({preventScroll:true});input.setSelectionRange(...selection);
      }
    }
    window.PrismEngine?.sync(screen,s,{parallel,locked,busy});
    screen.querySelector('.og-setting')?.refreshGenesis?.();
    const look=screen.querySelector('.pa-look');
    if(look)for(const k of ['grid','path','plane','light']){
      const value=prefs[k]?'1':'0';if(look.dataset[k]!==value)look.dataset[k]=value;
    }
    for(const b of screen.querySelectorAll('[data-color]')){
      const value=String(prefs.theme===b.dataset.color);if(b.getAttribute('aria-pressed')!==value)b.setAttribute('aria-pressed',value);
    }
    for(const b of screen.querySelectorAll('[data-pref]')){
      const k=b.dataset.pref,off=k==='plane'&&!prefs.path,on=String(!off&&prefs[k]);
      if(b.getAttribute('aria-checked')!==on){b.setAttribute('aria-checked',on);b.lastChild.setAttribute('aria-checked',on)}
      if(b.disabled!==off)b.disabled=off;
      if(k==='plane'||k==='micro'){
        const why=off?'先开启线路轨迹':k==='micro'&&prefs.micro&&root.dataset.steady==='1'?'已按系统或全局设置减少动效':'';
        let note=b.querySelector('.pa-reason');
        if(!note&&why){note=make('small','pa-reason');b.querySelector('.pm-colum').append(note)}
        if(note&&note.textContent!==why){label(note,why);note.hidden=!why}
        if(b.getAttribute('aria-description')!==why&&why)b.setAttribute('aria-description',why);
        if(!why&&b.hasAttribute('aria-description'))b.removeAttribute('aria-description');
      }
    }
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
    if(name!=='settings'){searchSetting='';scopeSetting='all';beforeSearch=0}
    if(page==='hub')hub?.leave();
    if(page==='plans')clarity.release();
    const prev=page;popup('',false);page=name;paneKey='';screen.replaceChildren();
    if(innerWidth<830)win.classList.remove('pm-force-rail');
    if(page==='home'&&prev==='home')globe.center();
    sync();
    if(name==='routes'){routes.listStart(screen,seed);lineCheck.sync(showing()&&!hidden&&!document.hidden)}
    if(name==='activity')metrics.activity(screen,seed,enabled('appTraffic'));
    if(prev!==page)motion.page(prev,page);
    if(page==='plans')screen.querySelector('.pl75-choice[aria-pressed=true],.pl75-back')?.focus({preventScroll:true});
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
    const layer=next==='menu'||next==='quick'||next==='origin',folded=win.classList.contains('pm-compact');
    const drawer=innerWidth<830&&!folded;
    $('.pm-cover').hidden=!drawer||!!next;
    main.inert=layer||drawer;
    rail.inert=layer||folded;
    $('.pm-traffic').inert=layer;
    if(!next&&prev){if(restore&&focusReturn?.isConnected&&root.contains(focusReturn))focusReturn.focus({preventScroll:true});focusReturn=null}
    if(modelValue){
      syncCapsule();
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
      [proLabel,'advanced',navIcons.advanced],['最小化到托盘','minimize','tray']];
    for(const [title,a,g,disabled] of entries){
      const b=btn('pm-menurow',a,title);b.setAttribute('role','menuitem');b.innerHTML=icon(g,18);b.append(title);b.disabled=!!disabled;menu.append(b);
    }
    popup('menu');menu.querySelector('button:not(:disabled)')?.focus();
  }
  function action(a,b){
    if(!a||!modelValue||blocked())return;
    if(selecting){cancelMeasured();if(a==='connect')return}
    const {s,profile,parallel,running,locked,busy}=model();
    if(overlayName==='menu')popup('');
    if(overlayName==='city'&&a!=='pin'&&a!=='city')popup('');
    if(overlayName==='quick'&&['library','subs','advanced','settings'].includes(a))popup('');
    if(a==='appRouting'){
      if(!parallel&&!locked&&s&&!s.testing&&!s.private&&!s.readOnly&&!client.private)window.OrbitAppRouting?.open(b);
      return;
    }
    if(a==='mobileLink'){if(!parallel)mobile.open();return}
    if(a==='hubButton'){openHub();return}
    if(a==='inbox77'){go('inbox');return}
    if(a==='recovery77'){design77.recovery(b);return}
    if(Object.hasOwn(panels,a)){
      if(enabled(a))panels[a].open(a==='profileCompare'?b?.dataset?.id||profile?.id:undefined);
      else notify('当前窗口无法使用这个工具，请返回主窗口检查代理库。','warn');
      return;
    }
    if(routes.handle(a,b))return;
    if(Object.hasOwn(names,a)){go(a,b?.dataset?.kind);return}
    const windows={close:'close',expand:'maximize',minimize:'minimize'};
    if(Object.hasOwn(windows,a)){post({type:'window',action:windows[a]});return}
    switch(a){
      case 'domainTeaser':{
        const intro=screen.querySelector('#pa-domain-intro');
        if(page!=='settings'||!intro||intro.previousElementSibling!==b)return;
        intro.hidden=!intro.hidden;b.setAttribute('aria-expanded',String(!intro.hidden));
        if(!intro.hidden)intro.scrollIntoView({block:'nearest'});
        return;
      }
      case 'toolsToggle':
        prefs.toolsOpen=!prefs.toolsOpen;save();drawTools();
        if(prefs.toolsOpen)toolsToggle.scrollIntoView({block:'nearest'});
        return;
      case 'connect':runPrimary();return;
      case 'migrationConnect':{
        if(s!==client.state||s?.lease!=='off'||busy||parallel||locked||s.tun?.active||trialInProgress(s))return;
        go('home');
        if(client.state===s&&model().s===s&&canContinue()&&!blocked()&&['start','review'].includes(primary(model()).key))
          runPrimary();
        return;
      }
      case 'connectOptions':connectSheet.showModal();return;
      case 'autoOpen':
        if(!s||parallel||s.testing||s!==client.state)return;
        if(!window.OrbitDesktop?.open(b,'connectOnOpen'))notify('请在星轨主窗口打开启动设置。','warn');
        return;
      case 'previewFallback':
        if(!canContinue()||s!==client.state||busy||client.private||s?.private||
           !window.PrismDiagnostics.fallbackKind(s)||!enabled('ruleLab'))return;
        panels.ruleLab.open({host:'github.com',port:443,network:'TCP'});return;
      case 'tunOptions':
        if(!s||s!==client.state||parallel||s.testing||busy||locked||s.runtimeMissing||s.fault)return;
        navigate('profiles');
        requestAnimationFrame(()=>{
          if(read().mainPage!=='profiles'||blocked())return;
          client.tun?.open();
          if(!client.tun?.dialog?.open)notify('请在代理页核对 TUN 组件和当前操作。','warn');
        });return;
      case 'dailySuggest':{
        if(!canContinue()||!canSuggest(model())||s!==client.state)return;
        const rank=!running&&lineCheck.available()&&ranker.rank();
        if(rank?.scopeCount&&!rank.best)lineCheck.open(true,true,true);
        else smart.open('rank');
        return;
      }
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
      case 'appQuality':
        if(enabled('appTraffic')&&!client.private)panels.appTraffic.open('quality');
        else notify('当前窗口暂时无法读取应用连接质量。','warn');
        return;
      case 'dailyHealth':{
        if(!canContinue()||health.hidden||s!==client.state)return;
        const value=proxyHealth(s);
        const evidence=value.status==='联网检查未通过'||value.previous?'https':value.status==='本机端口未响应'?'listener':
          value.status==='本机可能离线'||['waiting','checking','attention'].includes(s.networkRecovery?.phase)?'network':'';
        openCenter('health',evidence);return;
      }
      case 'health':openCenter('health',b?.evidence);return;
      case 'migration':case 'center':case 'repair':case 'diagnostics':case 'report':openCenter(a==='center'?'transfer':a);return;
      case 'independence':if(!parallel)independence.open();return;
      case 'trend':case 'smart':smart.open(a==='trend'?'trend':'rank');return;
      case 'lineCheck':if(!parallel)lineCheck.open();return;
      case 'appRules':case 'ruleEdit':case 'editNetwork':case 'standby':{
        if(!s||parallel||locked||busy||s.fault||s.runtimeMissing)return;
        const appSeed=a==='ruleEdit'?b?.appSeed:undefined;
        const key=a==='standby'?'standby4':'editNetwork';
        navigate('profiles');
        requestAnimationFrame(()=>{
          const trigger=id(key);
          if(read().mainPage!=='profiles'||blocked())return;
          if(!trigger||trigger.hidden||trigger.disabled){notify('当前状态下暂时无法打开，请稍后重试。','warn');return}
          if(appSeed&&!client.ruleEdit?.validAppSeed(appSeed)){notify('会话或规则已变化，请重新预览。','warn');return}
          trigger.click();
          if((a==='ruleEdit'||a==='appRules')&&!client.ruleEdit?.open(appSeed,a==='appRules'))notify('请在网络与规则中检查本地规则草稿。','warn');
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
      client.ask('从星轨 4 导入配置？','星轨 7 会在本机复制当前配置、订阅地址、线路选择和用量，并重新加密保存。历史记录、定时更新和外部来源授权不随配置导入。星轨 4 的数据、系统代理和 TUN 保持原状。','导入配置','importOrbit4',{});return;
    }
    if(a==='verge'&&(client.private||s.private)){notify('请先退出隐私模式再查看本机配置。','warn');return}
    if(a==='verge'&&!s.testing&&client.transfer?.allowed()){client.transfer.open();return}
    const tabs={add:'remote',localFile:'file',pasteConfig:'text',verge:'verge'};
    if(Object.hasOwn(tabs,a)&&!(a==='verge'&&s.testing))client.add(tabs[a],!s.profiles.length&&!s.running);
  }
  function updatePause(){
    const paused=hidden||document.hidden||!showing();
    if(paused||!modelValue)globe.pause(true,paused);else globeState();
    if(paused&&timer){clearInterval(timer);timer=0}
    if(!paused&&!timer)timer=setInterval(()=>{
      if(document.hidden||hidden||!showing())return;
      metrics.tick();design77.tick();
      if(page==='home'&&modelValue?.s?.lease==='owned'&&modelValue.proof){
        if(!health.hidden&&modelValue.status==='已连接 · 系统代理')daily(modelValue);
        const next=proxyHealth(modelValue.s);
        if((next.status!==modelValue.status||(next.previous||'')!==modelValue.previous)&&!modelValue.s.operation)schedule('proof');
      }
      if(page==='subs'&&Date.now()>=nextExpiry)schedule('expiry');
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
      if(pendingStart&&!canContinue())clearStart();
      if(selecting&&(!canContinue()||blocked()))cancelMeasured();
      if(connectSheet.open&&(!on||hidden||page!=='home'||document.hidden))connectSheet.close();
      if(!on||hidden){popup('',false);if(hidden)win.classList.remove('pm-force-rail')}
      document.body.toggleAttribute('data-prism-expert',!!(expertHome&&!v.editing));
      mobile.sync(!hidden&&!document.hidden&&!v.editing);
      professional.sync(!on,dark(),center.available()&&!client.state?.parallel&&!client.state?.testing,!!hub);
      if(switched){
        root.hidden=!on;document.body.dataset.prismHome=on?'1':'0';
        document.body.classList.add('prism-ready');
        pauseRender();
        if(!on&&!v.editing&&v.mainPage==='overview'){
          map.planet.resize();map.planet.invalidate();chart.draw();
        }
      }
      attr(root,'data-visible',hidden||document.hidden?'0':'1');
      cat.sync(on&&!hidden&&!document.hidden);
      metrics.sample();
      if(on&&!hidden&&!document.hidden){
        const last=modelValue;modelValue=updateModel();
        if(last?.profiles.length&&!modelValue.profiles.length){routes.release();popup('',false)}
        if(last?.s?.epoch!==modelValue.s?.epoch&&overlayName==='city')popup('',false);
        nav();hero();routes.refresh();
        if(page==='subs')subs();if(page==='settings')settings();
        if(page==='hub')hub?.sync(screen);
        window.OrbitPrivacy?.draw(page);
        if(page==='activity')metrics.appEntry(screen,enabled('appTraffic'));
        metrics.tick(true);design77.sync(modelValue);
      }
      independence.sync(on&&!hidden&&!document.hidden&&!modelValue?.parallel&&!!modelValue?.s);
      lineCheck.sync(on&&!hidden&&!document.hidden);
      ranker.sync();smart.sync(on&&!hidden&&!document.hidden);
      storage.sync(on&&!hidden&&!document.hidden&&!modelValue?.parallel&&!!modelValue?.s);
      const active=on&&!hidden&&!document.hidden&&!modelValue?.parallel&&!!modelValue?.s&&!modelValue.s.testing;
      for(const panel of workspace)panel.sync(active);
      client.connections?.syncLab?.();
      center.sync(active);
      updates.sync(on&&!hidden&&!document.hidden&&!modelValue?.parallel, page==='home'&&!!modelValue?.s&&!overlayName);
      syncCapsule();
      if(!on||hidden||document.hidden)clarity.hideHints();
      motion.sync(on&&!hidden&&!document.hidden,modelValue);
      updatePause();
    }finally{inSync=false}
  }
  function schedule(type,m){
    if(type==='clientResult'&&selecting)finishMeasured(m);
    if(type==='clientResult'&&pendingStart)connectionResult(m);
    if(type==='traffic'){
      if(!hidden&&showing()&&!document.hidden){metrics.tick();design77.tick();if(page==='hub')hub?.tick()}
      return;
    }
    if(type==='clientResult'&&m?.action==='importOrbit4'&&m.ok)waitingMigration=true;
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
  function fromTray(key){
    const v=read();
    if(blocked()||overlayName||v.editing||v.link||v.practice||v.sample||v.observer||v.shellHidden){
      notify('请先完成当前操作，再从托盘打开。','warn');return;
    }
    if(key==='quick'&&(client.private||client.state?.private||trialInProgress(client.state))){
      notify('请先结束隐私模式或试运行，再从托盘切换线路。','warn');return;
    }
    navigate('overview');sync();
    if(showing()&&key==='quick'&&!blocked())action('quick');
  }
  function onNavigate(name,expert=false){
    expertHome=name==='overview'&&expert;
    professional.collapse();
    if(page==='hub')hub?.leave();
    if(name==='overview'){page='home';paneKey=searchSetting='';scopeSetting='all';beforeSearch=0;screen.replaceChildren()}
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
    const keyCode=(!e.code||e.code==='Unidentified')&&!e.location?
      ({k:'KeyK',K:'KeyK',',':'Comma'})[e.key]:e.code;
    const plain=!e.altKey&&!e.metaKey&&!e.ctrlKey,editing=e.target.closest?.('input,textarea,select,[contenteditable]');
    const use=()=>{e.preventDefault();e.stopImmediatePropagation()};
    if(page==='plans'&&plain&&e.key==='Escape'&&!overlayName&&!editing&&!win.classList.contains('pm-force-rail')){
      use();clarity.back();return;
    }
    if(e.altKey&&!e.ctrlKey&&!e.metaKey&&!e.shiftKey&&e.key==='ArrowDown'&&
       (e.target===connectButton||e.target===moreButton)&&!moreButton.hidden&&!moreButton.disabled&&canContinue()){
      use();if(!e.repeat)action('connectOptions',moreButton);return;
    }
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
      if(overlayName==='quick'&&editing&&e.ctrlKey&&['Home','End'].includes(e.code))return;
      if(e.ctrlKey||e.key==='F11'||e.key==='F5'||e.key==='?'&&!editing){use();if(e.ctrlKey&&keyCode==='KeyK'&&overlayName==='quick')$('.pm-command').focus();return}
      return;
    }
    if(e.key==='Escape'&&innerWidth<830&&win.classList.contains('pm-force-rail')){use();action('hidebar');return}
    if(page==='hub'&&hub?.key(e)){use();return}
    if((page==='settings'||page==='routes'||page==='subs')&&e.ctrlKey&&!e.altKey&&!e.shiftKey&&e.code==='KeyF'){
      const input=screen.querySelector(page==='settings'?'.pa-in':page==='subs'?'.psb-query':'.pm-find-tools input');
      if(input){use();input.focus();input.select()}return;
    }
    if(e.key==='Escape'&&(editing&&e.target.value||e.target.matches('.pm-graph[data-scrubbing]')))return;
    if(e.key==='Escape'&&page!=='home'){use();go('home');return}
    if(!e.altKey&&!e.shiftKey&&((e.ctrlKey||e.metaKey)&&keyCode==='KeyK'||plain&&!editing&&e.key==='/')){
      use();if(!e.repeat)action('quick');return;
    }
    if(e.ctrlKey&&keyCode==='Comma'&&!e.altKey&&!e.shiftKey){use();go('settings');return}
    if(e.ctrlKey&&keyCode==='KeyK'&&e.shiftKey&&!e.altKey&&!e.metaKey){use();openCommands();return}
    // Some accessibility keyboards provide a key value without a scan code.
    const digit=/^Digit[1-6]$/.test(e.code)?e.code.slice(-1):
      ((!e.code||e.code==='Unidentified')&&!e.location&&/^[1-6]$/.test(e.key)?e.key:'');
    if(e.ctrlKey&&!e.altKey&&!e.shiftKey&&!e.metaKey&&digit){
      use();if(!e.repeat)action(Object.keys(navIcons)[Number(digit)-1]);return;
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
  return {receive:m=>mobile.receive(m)||client.ruleEdit?.receive?.(m)||workspace.some(panel=>panel.receive(m))||center.receive(m)||storage.handle(m)||lineCheck.receive(m)||independence.receive(m)||updates.receive(m)||cat.receive(m),
    schedule,sync,navigate:onNavigate,showing,expert:()=>expertHome,inspect:()=>independence.open(),openCenter,openHub,workspaceCommands,fromTray};
}});

