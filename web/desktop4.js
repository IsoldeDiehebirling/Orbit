'use strict';
// Desktop-only preferences. No login state, shortcut or authorization is kept
// in localStorage. The UI edits a draft and only the native host can commit it.
(() => {
  const $=id=>document.getElementById(id),host=window.chrome?.webview;
  if(window.OrbitDesktop)return;
  const actions=[
    ['toggle','显示或隐藏星轨','expand','O'],
    ['search','快捷搜索','search','K'],
    ['profiles','代理与配置','stack','P'],
    ['connections','活动连接','list','J'],
    ['refresh','刷新当前线路','refresh','R']
  ];
  const switches=[
    ['connectOnOpen','打开星轨时自动连接','恢复上次配置，无需开机自启。已有代理或隧道时跳过。'],
    ['launch','登录后启动星轨','仅为当前 Windows 账户开启。'],
    ['startMinimized','登录后收进托盘','手动打开星轨时仍显示主窗口。'],
    ['resumeLast','恢复上次的独立内核','打开星轨时加载上次配置，沿用订阅更新设置。'],
    ['resumeProxy','登录时接管系统代理','全局及规则模式先检查 Cloudflare HTTPS，规则可能直连。'],
    ['closeToTray','关闭窗口时保留托盘','点关闭按钮后内核继续运行。要完全退出，请使用托盘菜单。']
  ];
  const combos=[[3,'Ctrl + Alt'],[6,'Ctrl + Shift'],[7,'Ctrl + Alt + Shift']];
  const make=(tag,cls,copy)=>{
    const el=document.createElement(tag);
    if(cls)el.className=cls;
    if(copy!=null)el.textContent=copy;
    return el;
  };
  function icon(name){
    const ns='http://www.w3.org/2000/svg',svg=document.createElementNS(ns,'svg');
    svg.setAttribute('aria-hidden','true');
    const use=document.createElementNS(ns,'use');
    use.setAttribute('href','#ic-'+name);svg.append(use);
    return svg;
  }
  const button=(id,copy,fn)=>{
    const el=make('button','',copy);el.type='button';el.id=id;el.onclick=fn;return el;
  };
  const blank=()=>({launch:false,startMinimized:false,resumeLast:false,resumeProxy:false,connectOnOpen:false,closeToTray:false,modifiers:3,
    toggle:'',search:'',profiles:'',connections:'',refresh:''});
  const valid=value=>value&&typeof value==='object'&&switches.every(([key])=>typeof value[key]==='boolean')&&
    combos.some(([x])=>x===value.modifiers)&&(!value.startMinimized||value.launch)&&
    (!value.resumeProxy||(value.launch&&value.resumeLast))&&(!value.connectOnOpen||value.resumeLast)&&
    actions.every(([key])=>typeof value[key]==='string'&&/^[A-Z]?$/.test(value[key]));
  const eventTargets=new Set();
  let panel,caller,status,live,summary,loginNote,blocked,footer,save,cancel,close,grid,reset,applyPreset,retry,mods;
  const fields={};
  let attached=false,record=null,draft=null,dirty=false,saving=false,loading=false,reveal=false;
  let sequence=0,pending=0,timer=0,parallel=false,testing=false,running=false,hidden=false,full=false;
  let activeEpoch=-1,stateId=-1,highlightOpen=false;
  function bind(el){
    if(!el||eventTargets.has(el))return;
    eventTargets.add(el);
    el.setAttribute('aria-haspopup','dialog');
    el.setAttribute('aria-controls','desktopDialog');
    if(el.id==='desktopSettings'&&!el.textContent.trim()){
      const info=make('span','dp-entry-text');
      info.append(make('strong','','桌面与快捷键'),make('small','','自动连接、登录启动、托盘与快捷键'));
      el.append(icon('screen'),info,icon('right'));
    }
    el.addEventListener('click',()=>open(el));
    el.hidden=!host||parallel||testing;
  }
  function mount(){
    if(attached)return;
    attached=true;
    let control=$('desktopSettings');
    if(!control&&$('settingsPage')){
      control=make('button');control.type='button';control.id='desktopSettings';
      const after=$('backgroundHelp');
      if(after)after.after(control);else $('settingsPage').append(control);
    }
    bind(control);
  }
  function build(){
    if(panel)return;
    panel=make('dialog');panel.id='desktopDialog';
    panel.setAttribute('aria-labelledby','dpTitle');
    panel.setAttribute('aria-describedby','dpIntro');
    const head=make('div','dp-head'),title=make('div'),badge=make('i','dp-badge'),h=make('h2','','桌面与快捷键');
    h.id='dpTitle';badge.append(icon('screen'));
    const intro=make('p','','只影响此 Windows 账户，保存后生效。');
    intro.id='dpIntro';title.append(h,intro);
    close=button('dpClose',null,discard);close.append(icon('close'));close.setAttribute('aria-label','关闭桌面与快捷键');
    head.append(badge,title,close);
    const viewport=make('div','dp-body');viewport.id='dpViewport';
    grid=make('fieldset','dp-grid');
    const left=make('section','dp-start'),right=make('section','dp-keys');
    left.setAttribute('aria-labelledby','dpWindows');
    right.setAttribute('aria-labelledby','dpGlobal');
    const leftTitle=make('h3','','启动与窗口');leftTitle.id='dpWindows';
    const rightTitle=make('h3','','全局快捷键');rightTitle.id='dpGlobal';
    summary=make('small','dp-total');rightTitle.append(summary);
    left.append(leftTitle);right.append(rightTitle);
    for(const [key,label,help] of switches){
      const row=make('label','dp-option'),copy=make('span'),input=make('input'),text=make('strong','',label),note=make('small','',help);
      input.type='checkbox';input.id='dp-'+key;input.setAttribute('role','switch');
      text.id='dpl-'+key;note.id='dph-'+key;
      input.setAttribute('aria-labelledby',text.id);input.setAttribute('aria-describedby',note.id);
      if(key==='launch')loginNote=note;
      fields[key]=input;copy.append(text,note);row.append(copy,input);left.append(row);
      input.onchange=()=>edit(key,input.checked);
    }
    const modifierRow=make('label','dp-field dp-mods');
    mods=make('select');mods.id='dp-modifiers';
    for(const [value,label] of combos)mods.add(new Option(label,String(value)));
    modifierRow.append(make('span','','组合键'),mods);right.append(modifierRow);
    mods.onchange=()=>edit('modifiers',Number(mods.value));
    const rows=make('div','dp-actions');
    for(const [key,label,mark] of actions){
      const row=make('label','dp-field'),name=make('span'),select=make('select');
      select.id='dp-'+key;fields[key]=select;
      name.append(icon(mark),document.createTextNode(label));row.append(name,select);
      select.add(new Option('停用',''));
      for(const letter of 'ABCDEFGHIJKLMNOPQRSTUVWXYZ')select.add(new Option(letter,letter));
      select.onchange=()=>edit(key,select.value);rows.append(row);
    }
    right.append(rows);
    const custom=make('div','dp-presets');
    applyPreset=button('dpSuggested','填入推荐键',()=>{
      for(const [key,,,letter] of actions)draft[key]=letter;
      sync();
    });
    reset=button('dpReset','全部停用',()=>{for(const [key] of actions)draft[key]='';sync()});
    custom.append(applyPreset,reset);right.append(custom);
    left.append(make('p','dp-footnote dp-login-help','带 --login 的桌面快捷方式沿用「登录时接管系统代理」设置。'));
    right.append(make('p','dp-footnote','星轨运行时可在其他应用中使用。刷新当前线路仅在独立内核运行时触发网络检测。'));
    grid.append(left,right);
    blocked=make('p','dp-alert');blocked.id='dpBlocked';
    viewport.append(blocked,grid);
    footer=make('div','dp-footer');live=make('div','dp-live');
    status=make('p');status.id='dpStatus';status.setAttribute('role','status');status.setAttribute('aria-live','polite');
    live.append(status);
    cancel=button('dpCancel','取消',discard);
    retry=button('dpRetry','重新读取',read);
    save=button('dpSave','保存设置',submit);
    footer.append(live,retry,cancel,save);
    panel.append(head,viewport,footer);document.body.append(panel);
    // Keep local shortcut handlers and the underlying drawer from acting on
    // the same key. Native dialog navigation continues to handle Tab/Escape.
    const onkey=e=>{
      e.stopPropagation();
      if(e.isComposing||e.keyCode===229)return;
      if(e.key==='Escape'){e.preventDefault();discard()}
      if(e.ctrlKey&&e.code==='Enter'){e.preventDefault();if(!e.repeat&&!save.disabled)submit()}
    };
    panel.addEventListener('keydown',onkey);
    document.addEventListener('keydown',e=>{
      if(panel.open&&!panel.contains(e.target))onkey(e);
    },true);
    panel.addEventListener('cancel',e=>{e.preventDefault();discard()});
    panel.addEventListener('close',()=>{if(!panel.open)release()});
  }
  function tell(text,tone=''){
    status.textContent=text;status.dataset.tone=tone;
  }
  function setWorking(){
    grid.disabled=loading||saving||!record;
    save.disabled=grid.disabled||!dirty||reveal;
    close.disabled=cancel.disabled=saving;
    panel.setAttribute('aria-busy',String(loading||saving));
    save.textContent=saving?'等待确认…':record?.ruleConsentRequired&&draft?.resumeProxy&&!dirtyChanges()?'重新确认':record?.blocked.length&&!dirtyChanges()?'重新注册':'保存设置';
  }
  function dirtyChanges(){
    return !!record&&Object.keys(blank()).some(k=>draft[k]!==record.value[k]);
  }
  function synchronize(){
    if(!record||!draft)return;
    const errors=new Set(),byLetter=new Map();
    const readOnly=!['off','own'].includes(record.login);
    fields.launch.disabled=readOnly;
    fields.startMinimized.disabled=readOnly||!draft.launch;
    fields.resumeProxy.disabled=readOnly||!draft.launch||!draft.resumeLast;
    $('dph-resumeProxy').textContent=readOnly?'当前登录启动项无法使用。':
      !draft.launch||!draft.resumeLast?'先开启登录启动和恢复上次的独立内核。':switches.find(([k])=>k==='resumeProxy')[2];
    for(const [key] of switches)fields[key].checked=draft[key];
    loginNote.textContent=record.login==='other'?'已有同名启动项，星轨会保留它。':
      readOnly?'当前路径或账户无法管理登录启动。':switches.find(([k])=>k==='launch')[2];
    mods.value=String(draft.modifiers);
    const prefix=combos.find(([id])=>draft.modifiers===id)[1];
    let total=0,firstDuplicate='';
    for(const [key,label] of actions){
      const select=fields[key],value=draft[key];
      select.value=value;
      select.title=value?prefix+' + '+value:'停用';
      select.setAttribute('aria-label',label+(value?'，'+select.title:''));
      if(value){
        total++;
        if(byLetter.has(value)){
          errors.add(key);errors.add(byLetter.get(value));firstDuplicate||=value;
        }else byLetter.set(value,key);
      }
    }
    summary.textContent=total?total+' 项已选':'全部停用';
    reset.disabled=!total;
    applyPreset.disabled=actions.every(([k,,,v])=>draft[k]===v);
    const missed=[];
    for(const [key,label] of actions){
      const untouched=record.value.modifiers===draft.modifiers&&record.value[key]===draft[key];
      const unbound=untouched&&record.blocked.includes(key);
      if(unbound)missed.push(label);
      fields[key].setAttribute('aria-invalid',String(errors.has(key)));
      fields[key].closest('label').toggleAttribute('data-conflict',unbound);
    }
    const renew=record.ruleConsentRequired===true&&draft.resumeProxy;
    blocked.textContent=[
      renew?'旧版仅授权了规则模式的本机检查。重新确认前，登录时将跳过规则模式接管。':'',
      record.damaged?'无法读取原来的桌面偏好，保存时会请求确认替换。':'',
      missed.length?'以下快捷键未注册成功，请更改按键或重新注册。'+missed.join('、'):''
    ].filter(Boolean).join(' ');
    blocked.hidden=!blocked.textContent;
    dirty=dirtyChanges()||!!missed.length||record.damaged||renew;
    reveal=errors.size>0;
    setWorking();
    if(reveal)tell(prefix+' + '+firstDuplicate+' 分配给了多个操作。','error');
    else if(missed.length)tell('部分按键未生效。','error');
    else if(renew&&!dirtyChanges())tell('请确认登录时的 HTTPS 检查。','new');
    else if(dirty)tell('有未保存的更改。','new');
    else tell('与当前设置一致。');
  }
  function sync(){
    const active=document.activeElement;
    synchronize();
    if(dirty)cancel.textContent='取消';
    if(active===reset&&reset.disabled)applyPreset.focus({preventScroll:true});
    if(active===applyPreset&&applyPreset.disabled)reset.focus({preventScroll:true});
  }
  function edit(key,value){
    if(!record||loading||saving||!panel.open)return;
    draft[key]=value;
    if(key==='connectOnOpen'&&value)draft.resumeLast=true;
    if(!draft.resumeLast)draft.connectOnOpen=false;
    if(key==='launch'&&!value)draft.startMinimized=false;
    if(!draft.launch||!draft.resumeLast)draft.resumeProxy=false;
    sync();
  }
  function release(){
    clearTimeout(timer);pending=0;record=draft=null;dirty=loading=saving=reveal=false;
    const before=caller;caller=null;
    if(!hidden&&before?.isConnected&&!before.disabled)before.focus({preventScroll:true});
  }
  function discard(){
    if(saving||!panel?.open)return;
    panel.close();release();
  }
  function failed(text){
    clearTimeout(timer);pending=0;record=draft=null;dirty=loading=saving=reveal=false;
    $('dpViewport').removeAttribute('data-loading');
    grid.hidden=true;blocked.hidden=true;retry.hidden=false;save.hidden=true;
    setWorking();tell(text,'error');retry.focus({preventScroll:true});
  }
  function send(message){
    clearTimeout(timer);pending=++sequence;
    timer=setTimeout(()=>failed(saving?'尚未收到保存结果，请重新读取核对。':'桌面设置没有响应，请重试。'),saving?120000:5200);
    try{host.postMessage({type:'desktop',requestId:pending,...message})}
    catch{failed('无法连接星轨桌面窗口，请重试。')}
  }
  function read(){
    loading=true;record=draft=null;dirty=saving=reveal=false;
    $('dpViewport').setAttribute('data-loading','');
    save.hidden=false;retry.hidden=blocked.hidden=true;grid.hidden=false;
    setWorking();tell('正在读取桌面设置…');send({action:'read'});
  }
  function submit(){
    if(!record||saving||loading||!dirty||reveal||!panel.open||hidden||parallel||testing)return;
    saving=true;
    setWorking();tell('正在保存桌面设置…');
    send({action:'save',value:{...draft},ticket:record.ticket,confirmed:true});
  }
  function reply(m){
    if(!panel?.open||!pending||m.requestId!==pending)return;
    if(typeof m.ok!=='boolean'||!valid(m.value)||typeof m.ticket!=='string'||!/^[a-f0-9]{32}$/i.test(m.ticket)||
       !['off','own','other','unavailable'].includes(m.login)||!Array.isArray(m.blocked)) {
      failed('未能核对桌面设置，请重新读取。');return;
    }
    clearTimeout(timer);pending=0;
    const keeping=saving&&!m.ok&&draft,saved=saving&&m.ok;
    loading=saving=false;
    record=m;draft=keeping||{...record.value};
    if(keeping&&(m.target==='launch'||!['off','own'].includes(m.login))){
      draft.launch=m.value.launch;draft.startMinimized=m.value.startMinimized;
      draft.resumeProxy=m.value.resumeProxy&&draft.resumeLast;
    }
    $('dpViewport').removeAttribute('data-loading');
    grid.hidden=false;sync();
    if(!m.ok){
      tell(m.message||'设置未保存，请重新核对。','error');
      const control=Object.hasOwn(fields,m.target)?fields[m.target]:null;
      if(control&&!control.disabled)control.focus();
      else cancel.focus({preventScroll:true});
    }else if(saved){
      cancel.textContent='完成';tell('已保存，设置已生效。','ok');
      cancel.focus({preventScroll:true});
      if(typeof OrbitMotion!=='undefined')OrbitMotion.accent(cancel,'mint');
    }else{
      const control=highlightOpen?fields.connectOnOpen:fields.launch.disabled?fields.resumeLast:fields.launch;
      control.focus({preventScroll:true});
    }
  }
  function open(from,focusKey){
    if(!host||testing||parallel||hidden||full||panel?.open)return false;
    if(document.querySelector('dialog[open]:not(#drawer),#observerDialog'))return false;
    build();caller=from?.focus?from:document.activeElement;highlightOpen=focusKey==='connectOnOpen';
    panel.showModal();$('dpViewport').scrollTop=0;
    cancel.textContent='取消';read();
    if(typeof OrbitMotion!=='undefined')OrbitMotion.play(panel,[{opacity:.6,translate:'0 6px'},{opacity:1,translate:'0 0'}],180);
    return true;
  }
  function receive(message){
    if(!message||typeof message!=='object')return;
    if(message.type==='desktopState'){reply(message);return}
    if(message.type==='clientState'){
      const s=message.state;
      if(!s||!Number.isInteger(s.epoch)||s.epoch<activeEpoch||
        (activeEpoch===s.epoch&&Number.isSafeInteger(s.sequence)&&s.sequence<=stateId))return;
      activeEpoch=s.epoch;stateId=s.sequence??-1;
      parallel=s.parallel===true;testing=s.testing===true;running=s.running===true&&!s.busy;
      for(const t of eventTargets)t.hidden=parallel||testing||!host;
      if((testing||parallel)&&panel?.open){panel.close();release()}
    }
    if(message.type==='windowState'){
      hidden=!!message.hidden;full=!!message.fullscreen;
      if(full&&panel?.open){panel.close();release()}
    }
    if(message.type==='desktopHotKey'&&!testing&&!parallel&&!full&&!hidden&&
       !document.querySelector('dialog[open],#observerDialog')){
      if(message.action==='search')$('openCommands')?.click();
      if(message.action==='refresh'&&running)$('refresh')?.click();
    }
  }
  // The native window owns navigation to profiles/connections and tray
  // toggling. Search and refresh use the existing, guarded UI actions.
  host?.addEventListener?.('message',e=>receive(e.data));
  window.OrbitDesktop=Object.freeze({open,attach:bind,get isOpen(){return !!panel?.open}});
  if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',mount,{once:true});
  else mount();
})();
