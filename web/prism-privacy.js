'use strict';
// Privacy and inbox pages are rendered in the main Prism router. No separate window or timer.
window.OrbitPrivacy=(()=>{
  let env,data=null,signature='',page='',filter='all',awaiting='',navBadge,navInbox,navPrivacy;
  const pages={privacy:'隐私中心',inbox:'消息中心'};
  const categories={all:'全部',unread:'未读',privacy:'隐私',network:'网络',update:'更新',system:'系统'};
  const phases={off:'出口监测已关闭',checking:'正在复核出口',first:'确认初始出口',ok:'出口与记录一致',changed:'出口或路径有变化',unknown:'暂时无法确认',blocked:'连接已受限',error:'保护需要检查'};
  const glyph=(name,size=18)=>{
    const span=el('span','pv-glyph');
    span.setAttribute('aria-hidden','true');
    span.innerHTML=name==='chat'?'<svg class="pm-icon" viewBox="0 0 24 24" width="21" height="21" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round" stroke-linecap="round"><path d="M21.5 11.4c0 4.7-4.2 8.3-9.5 8.3-1.2 0-2.6-.2-3.8-.65L3.3 21l1.2-4.6a7.6 7.6 0 0 1-2-5C2.5 6.7 6.7 3 12 3s9.5 3.7 9.5 8.4Z"/><path d="M8 9.5h8m-8 4h4.5"/></svg>':window.PrismIcon(name,size);
    return span;
  };
  function el(tag,cls,text){
    const o=document.createElement(tag);if(cls)o.className=cls;
    if(text!=null)o.textContent=text;
    return o;
  }
  function row(cls,...children){const n=el('div',cls);n.append(...children.filter(Boolean));return n}
  function button(key,text,callback,cls='pv-link',icon){
    const b=el('button',cls);b.type='button';b.dataset.pv=key;
    if(icon)b.append(glyph(icon,16));
    b.append(text);b.addEventListener('click',e=>{e.stopPropagation();if(!b.disabled&&b.isConnected&&!env.blocked())callback(b)});
    return b;
  }
  function send(action,id=''){
    if(!data||!env||env.blocked()||!env.showing()||env.read().shellHidden||document.hidden)return;
    window.chrome?.webview?.postMessage({type:'privacy73',action,id:String(id)});
  }
  function toggle(name,value,action){
    const b=button(action,'',()=>send(action),'pv-toggle');
    b.setAttribute('role','switch');b.setAttribute('aria-label',name);b.setAttribute('aria-checked',String(value));
    return b;
  }
  const fmt=(ms,opts)=>Number.isFinite(ms)&&ms>0&&ms<=8640000000000000?new Date(ms).toLocaleString('zh-CN',opts):'—';
  const clock=ms=>fmt(ms,{hour:'2-digit',minute:'2-digit',hourCycle:'h23'});
  const fullTime=ms=>fmt(ms,{dateStyle:'medium',timeStyle:'medium'});
  function timestamp(ms){
    const t=el('time','',clock(ms));
    if(Number.isFinite(ms)&&ms>0&&!isNaN(+new Date(ms))){t.dateTime=new Date(ms).toISOString();t.title=fullTime(ms);t.setAttribute('aria-label',t.title)}
    return t;
  }
  function date(ms){
    const opts={year:'numeric',month:'numeric',day:'numeric'},day=fmt(ms,opts),now=new Date(Date.now());
    if(day===fmt(+now,opts))return '今天';
    now.setDate(now.getDate()-1);
    return day===fmt(+now,opts)?'昨天':day;
  }
  function mount(host){
    env=host;Object.assign(host.names,pages);
    for(const [key,name] of Object.entries(pages)){
      const b=el('button','pm-navrow');b.type='button';b.dataset.act=key;b.title=name;
      b.append(glyph(key==='privacy'?'shield':'chat',21),name);
      if(key==='inbox'){navInbox=b;navBadge=el('em','pv-count');b.append(navBadge)}
      else {navPrivacy=b;b.append(el('em','pv-brief'))}
      host.root.querySelector('.pm-tabs').append(b);
    }
    badge();
    if(awaiting)queueMicrotask(()=>open(awaiting));
  }
  function badge(){
    if(!navInbox)return;
    const n=data?.messages.filter(m=>!m.read).length||0;
    navBadge.hidden=!n;navBadge.textContent=n>99?'99+':String(n);
    navInbox.setAttribute('aria-label',n?'消息中心，'+n+' 条未读':'消息中心');
    const unavailable=data?.phase==='error'||['failed','permission'].includes(data?.startup);
    const status=data?.restoring?'核验中':unavailable?'需检查':data?.paused?'已暂停':
      data?.armed&&data?.phase==='ok'?data.apps.length+' 项保护':data?.enabled?'监测中':'';
    const brief=navPrivacy.querySelector('.pv-brief');
    brief.textContent=status;brief.hidden=!status;
    navPrivacy.classList.toggle('pv-hold',!!data?.paused||unavailable);
    navPrivacy.title=unavailable?'启动或保护需要检查':status||'隐私中心';
    navPrivacy.setAttribute('aria-label','隐私中心'+(status?'，'+status:''));
  }
  function open(name){
    if(!Object.hasOwn(pages,name))return false;
    if(!env||document.hidden||env.read().shellHidden){awaiting=name;return false}
    const v=env.read();awaiting='';
    if(env.blocked()||v.editing||v.link||v.practice||v.sample||v.observer||env.overlay())return false;
    if(!env.showing()){env.navigate('overview');env.sync()}
    if(!env.showing())return false;
    filter='all';env.go(name);return true;
  }
  function sync(input){
    if(!input||typeof input!=='object'||!Array.isArray(input.messages)||!Array.isArray(input.apps))return;
    const next=JSON.stringify(input);
    if(signature===next)return;
    signature=next;data=input;badge();
    if(env&&env.showing()&&!document.hidden&&!env.read().shellHidden)draw(page,true);
  }
  function draw(name,refresh=false){
    if(awaiting&&!document.hidden&&!env.read().shellHidden){const next=awaiting;awaiting='';queueMicrotask(()=>open(next))}
    if(page!==name){page=name;filter='all';moreIncidents=false}
    if(!Object.hasOwn(pages,page))return;
    const {screen}=env,prev=screen.querySelector('.pv-view');
    if(!refresh&&prev)return;
    const same=prev?.dataset.section===page,focused=same&&prev.contains(document.activeElement);
    const focus=focused?document.activeElement.dataset.pv:null;
    const movement=same&&!matchMedia('(prefers-reduced-motion: reduce)').matches&&env.root.dataset.steady!=='1';
    const selected=movement&&prev.querySelector('.pv-choice[aria-pressed=true]');
    const origin=selected&&selected.getBoundingClientRect();
    const oldUnread=movement&&page==='inbox'?new Set(Array.from(prev.querySelectorAll('.pv-message[data-unread=true] [data-pv^="go-"]'),b=>b.dataset.pv)):null;
    const scroller=el('div','pv-view pm-scroll');scroller.tabIndex=0;
    scroller.role='region';scroller.setAttribute('aria-label',pages[page]);scroller.dataset.section=page;
    const body=el('div','pv-body');scroller.append(body);
    if(!data)body.append(empty('info','当前窗口未连接隐私服务','请从星轨主窗口打开。'));
    else if(page==='privacy')privacy(body);
    else inbox(body);
    const pos=same?prev.scrollTop:0;
    screen.replaceChildren(scroller);scroller.scrollTop=pos;
    if(selected){
      const current=scroller.querySelector('.pv-choice[aria-pressed=true]');
      if(current&&selected.dataset.pv!==current.dataset.pv){
        const target=current.getBoundingClientRect(),dx=origin.left-target.left;
        if(Math.abs(dx)>1&&Math.abs(dx)<scroller.clientWidth&&Math.abs(origin.top-target.top)<2){
          current.style.setProperty('--pv-origin',dx+'px');current.classList.add('pv-slide');
        }
      }
    }
    if(oldUnread?.size)for(const jump of scroller.querySelectorAll('.pv-message[data-unread=false] [data-pv^="go-"]'))
      if(oldUnread.has(jump.dataset.pv))jump.closest('.pv-message').classList.add('pv-marked');
    if(focused){
      const controls=[...scroller.querySelectorAll('[data-pv]:enabled')];
      const aliases={enable:'disable',disable:'enable',saveApps:'forgetApps',forgetApps:'saveApps'};
      const pick=k=>controls.find(b=>b.dataset.pv===k);
      const next=pick(focus)||pick(aliases[focus])||(focus?.startsWith('read-')&&pick('go-'+focus.slice(5)))||pick('filter-'+filter);
      (next||scroller).focus({preventScroll:true});
      if(next){const a=next.getBoundingClientRect(),bounds=scroller.getBoundingClientRect();
        if(a.top<bounds.top||a.bottom>bounds.bottom)next.scrollIntoView({block:'nearest',behavior:'instant'});}
    }
  }
  function empty(name,title,note){
    return row('pv-empty pv-panel',glyph(name,34),el('h3','',title),el('p','',note));
  }
  function withText(title,note){
    return row('pv-copy',el('strong','',title),note&&el('p','',note));
  }
  function privacy(body){
    const d=data,isOn=d.enabled,phase=isOn?d.phase:'off',approve=isOn&&(phase==='first'||phase==='changed')&&!!d.current&&!!d.revision;
    const issue=d.startup==='permission'||d.startup==='failed';
    const heading=d.restoring?'正在核验启动授权':issue?'启动保护未生效':d.paused&&d.armed?'已暂停应用新连接':(phases[phase]||'等待核对');
    const accent=issue||d.paused||['changed','error','blocked'].includes(phase)?'hold':phase==='ok'?'ok':'watch';
    const mark=row('pv-seal',glyph(accent==='ok'?'shield':accent==='hold'?'info':'verify',42));
    const copy=row('pv-lead',el('div','pv-kicker','出口 IP 监测'),el('h3','',heading));
    copy.setAttribute('role','status');
    const hero=el('section','pv-panel pv-hero');hero.dataset.accent=accent;
    const desc=d.restoring?'核验完成前无法确认保护状态。':d.startup==='permission'?'请退出星轨，再用同一账户以管理员身份打开。当前未限制应用。':
      d.startup==='failed'?'已保存的应用或系统规则无法核实。请检查程序是否更新，撤销启动授权后重新添加。':
      d.startup==='held'&&phase==='first'?'所选应用已暂停。确认本次出口后才能恢复。':d.detail||(isOn?'正在核对本次会话的代理出口。':'仅监测星轨原生固定主线。开启后可确认初始出口。');
    const control=toggle('出口 IP 监测',!!isOn,isOn?'disable':'enable');
    const caption=el('p','pv-detail',desc);caption.id='pv-description';control.setAttribute('aria-describedby',caption.id);
    copy.append(caption);
    const head=row('pv-top',mark,copy,control);hero.append(head);
    hero.dataset.monitor=isOn?'on':'off';
    if(isOn){
      const checks=row('pv-checks',withText(d.baseline||'未确认','已确认出口'),withText(d.current||'—','最近检测'),withText(clock(d.checkedAt),'检测时间'));
      checks.lastChild.title=fullTime(d.checkedAt);
      checks.lastChild.firstChild.replaceChildren(timestamp(d.checkedAt));
      if(phase==='changed')checks.children[1].classList.add('pv-changed');
      hero.append(checks);
      const actions=row('pv-actions');
      if(approve)actions.append(button('accept',phase==='first'?'确认初始出口':'确认新路径与出口',()=>send('accept',d.revision),'pv-primary','tick'));
      const probe=button('probe',phase==='checking'?'正在检测':'重新检测',()=>send('probe'),'pv-quiet','repeat');
      probe.disabled=phase==='checking';actions.append(probe);
      actions.append(button('messages','查看消息',()=>open('inbox'),'pv-link','chat'));
      hero.append(actions);
    }
    body.append(hero);
    const add=button('add','添加应用',()=>send('add'),'pv-quiet','plus');
    add.disabled=!d.admin||!isOn||d.apps.length>=16||!!d.saved||!!d.restoring;
    const status=!d.admin?'请以管理员身份打开星轨后添加应用。普通权限可监测出口。':
      !isOn?'先开启出口监测，再选择需要保护的 Windows 程序。':
      !d.apps.length?'出口异常时，暂停所选程序的新连接。':
      !d.armed?'目前没有对所选应用实施网络限制。':phase==='first'?'请先确认本次出口。后续只有原路径和原出口可自动恢复。':d.paused?'原路径和原出口恢复后自动放行。新路径或新出口需确认。':'原路径和原出口可自动恢复。发生变化时需你确认。';
    const appList=el('section','pv-panel pv-apps');
    const appHead=withText('应用连接保护',status);
    const permission=el('span','pv-permission',d.admin?'管理员权限':'普通权限');
    appHead.firstChild.append(permission);
    if(add.disabled)add.title=d.saved?'请先关闭启动时恢复保护':d.apps.length>=16?'最多添加 16 个应用':status;
    appList.append(row('pv-row pv-tools',appHead,add));
    for(const app of d.apps){
      const state=!d.armed?'未保护':d.paused?'已暂停':'限制直连';
      const flag=el('span','pv-appstate',state);flag.dataset.tone=!d.armed?'quiet':d.paused?'hold':'active';
      const remove=button('remove-'+app.id,'移除',()=>send('remove',app.id));
      remove.setAttribute('aria-label','移除 '+app.name+(d.saved?'，同时撤销整份启动授权':''));
      if(d.saved)remove.title='移除会同时撤销整份启动授权';
      const name=el('span','pv-appname',app.name);
      name.dir='auto';name.title=app.name;
      appList.append(row('pv-row pv-app',glyph('appgraph',19),name,flag,remove));
    }
    if(d.saved||d.apps.length){
      const saved=toggle('启动时恢复保护',!!d.saved,d.saved?'forgetApps':'saveApps');
      saved.disabled=!!d.restoring||(!d.saved&&(!d.admin||!d.armed||phase==='error'));
      const note=d.saved?'已保存。关闭后可重新设置应用、间隔和通知，不影响本次保护。':'下次以管理员身份启动时先暂停新连接，确认出口后再放行。';
      appList.append(row('pv-row pv-startup',glyph('shield',19),withText('启动时恢复保护',note),saved));
    }
    appList.append(el('p','pv-foot','保护覆盖所选程序的所有标签页。启用后停止自动换线，退出星轨即解除本次限制。'));
    const opts=el('section','pv-panel pv-options');
    const timers=choices('pv-segments');timers.role='group';timers.setAttribute('aria-label','检测间隔');
    for(const [s,label] of [[30,'30 秒'],[180,'3 分钟'],[600,'10 分钟']]){
      const b=button('interval-'+s,label,()=>{if(s!==d.interval)send('interval',s)},'pv-choice');
      b.disabled=!!d.saved;b.setAttribute('aria-pressed',String(d.interval===s));timers.append(b);
    }
    opts.append(row('pv-row pv-wrap',glyph('clock',19),withText('检测间隔','定期通过代理访问 Cloudflare'),timers));
    const notify=toggle('系统通知',!!d.notice,'notice');notify.disabled=!!d.saved;
    opts.append(row('pv-row',glyph('chat',19),withText('系统通知','关闭后仍可在消息中心查看记录。'),notify));
    const note=el('p','pv-foot','Cloudflare 可看到检测请求的出口 IP。检测只反映当前探测路径，不能证明每个应用都使用同一出口。');
    opts.append(note);
    body.append(appList,opts);
    if(d.restoring)body.querySelectorAll('button').forEach(b=>b.disabled=true);
  }
  // Arrow keys move focus; only an explicit click/Space/Enter sends a choice.
  function choices(cls){
    const box=row(cls);
    box.addEventListener('keydown',e=>{
      if(e.altKey||e.ctrlKey||e.metaKey||e.shiftKey||e.isComposing||env.blocked())return;
      const items=[...box.querySelectorAll('button:enabled')],index=items.indexOf(e.target);
      if(index<0)return;
      const target={ArrowRight:(index+1)%items.length,ArrowLeft:(index+items.length-1)%items.length,Home:0,End:items.length-1}[e.key];
      if(!Number.isInteger(target))return;
      e.preventDefault();e.stopPropagation();items[target].focus();
    });
    return box;
  }
  let moreIncidents=false;
  function incidentPanel(body,items,tab){
    if(filter==='all'&&items.length){
      const recent=items[0],copy=row('pv-copy',el('strong','',recent.title),
        el('p','',date(recent.time)+' '+clock(recent.time)+' · 最近一次记录'));
      body.append(row('pv-panel pv-row cm-brief',glyph('pulse',20),copy,
        button('networkHistory','连接记录',()=>tab.click(),'pv-link')));
    }
    if(filter!=='network')return;
    const panel=el('section','pv-panel cm-events');
    const clear=button('clearNetwork','清空记录',()=>send('clearNetwork'),'pv-danger');
    clear.disabled=!items.length;
    panel.append(row('pv-row pv-header',glyph('pulse',20),el('strong','','连接记录'),clear));
    panel.append(el('p','cm-caption',data.incidentMemory?'本地存储不可用，记录仅在本次运行中显示。':'仅保存在这台电脑上，最多保留 30 天内的 80 条记录。不记录网址、IP 或订阅内容。'));
    if(!items.length)panel.append(el('p','cm-no-events','暂时没有新的连接记录。'));
    const list=el('ol','cm-times');
    for(const item of items.slice(0,moreIncidents?80:4)){
      const li=el('li','cm-event'),t=timestamp(item.time);
      t.textContent=date(item.time)+' '+fmt(item.time,{hour:'2-digit',minute:'2-digit',second:'2-digit',hourCycle:'h23'});
      const copy=row('pv-copy',el('strong','',item.title),el('p','',item.body));
      li.append(t,copy);list.append(li);
    }
    panel.append(list);
    if(items.length>4){
      const more=button('moreNetwork',moreIncidents?'收起记录':'查看全部 '+items.length+' 条',()=>{
        moreIncidents=!moreIncidents;draw(page,true);
        if(!moreIncidents)env.screen.querySelector('.cm-events')?.scrollIntoView({block:'start'});
      });
      more.setAttribute('aria-expanded',String(moreIncidents));panel.append(more);
    }
    body.append(panel);
  }
  function inbox(body){
    const messages=data.messages.slice().sort((x,y)=>y.time-x.time);
    const unread=messages.filter(m=>!m.read).length;
    const all=button('readAll','全部标为已读',()=>send('readAll'),'pv-link','tick');all.disabled=!unread;
    const clear=button('clear','清空',()=>send('clear'),'pv-danger');
    clear.title='清空所有类别的消息';clear.setAttribute('aria-label',clear.title);all.title='将所有类别的消息标为已读';
    clear.disabled=!messages.length;
    const summary=el('strong','pv-summary',unread?unread+' 条未读':'没有未读消息');
    summary.setAttribute('role','status');
    const bar=row('pv-row pv-header',glyph('chat',20),summary,all,clear);
    const toolbar=row('pv-panel pv-toolbar',bar);body.append(toolbar);
    if(data.memoryOnly)body.append(el('p','pv-foot','存储不可写，当前消息更改仅在内存生效。'));
    const tabs=choices('pv-filter');tabs.role='group';tabs.setAttribute('aria-label','消息类型');
    for(const [id,label] of Object.entries(categories)){
      const b=button('filter-'+id,label,()=>{if(filter!==id){filter=id;draw(page,true);env.screen.querySelector('.pv-view').scrollTop=0}},'pv-choice');
      const count=id==='all'?messages.length:id==='unread'?unread:messages.filter(m=>m.kind===id).length;
      const history=id==='network'&&Array.isArray(data.incidents);
      b.setAttribute('aria-label',label+'，'+count+' 条'+(history?'消息，'+data.incidents.length+' 条连接记录':''));
      if(!history||count)b.append(el('span','pv-total',count));
      b.setAttribute('aria-pressed',String(id===filter));tabs.append(b);
    }
    toolbar.append(tabs);
    const hasRecords=Array.isArray(data.incidents);
    if(hasRecords)incidentPanel(body,data.incidents,tabs.querySelector('[data-pv="filter-network"]'));
    const shown=messages.filter(m=>filter==='all'||(filter==='unread'?!m.read:m.kind===filter));
    if(!shown.length&&!(hasRecords&&(filter==='network'||filter==='all'&&data.incidents.length)))body.append(empty('chat',filter==='all'?'还没有消息':filter==='unread'?'消息都读完了':'暂无'+categories[filter]+'消息',filter==='unread'?'选择「全部」查看已读记录。':'新的提醒会显示在这里。'));
    let when='',group;
    for(const m of shown){
      const day=date(m.time);
      if(day!==when){
        when=day;group=el('section','pv-panel pv-list');group.setAttribute('aria-label',day);
        body.append(el('h3','pv-day',day),group);
      }
      const kind=['privacy','network','update','system'].includes(m.kind)?m.kind:'system';
      const entry=el('article','pv-message');entry.dataset.kind=kind;entry.dataset.unread=String(!m.read);
      const avatar=row('pv-avatar',glyph(({privacy:'shield',network:'pulse',update:'download',system:'cog'})[kind],22));
      const title=row('pv-meta',el('span','',categories[kind]),timestamp(m.time));
      if(!m.read)title.prepend(el('span','pv-unread','未读'));
      const info=row('pv-copy',title,el('h3','',m.title),el('p','',m.body));
      const ops=row('pv-actions');
      const jump=()=>{
        if(!m.read)send('read',m.id);
        if(kind==='privacy')open('privacy');
        if(kind==='network')env.go('activity');
        if(kind==='update')env.action('softwareUpdate');
        if(kind==='system')env.go('settings');
      };
      ops.append(button('go-'+m.id,({privacy:'查看保护状态',network:'查看网络活动',update:'查看更新',system:'打开设置'})[kind],jump,'pv-link','arrow'));
      if(!m.read){const mark=button('read-'+m.id,'标为已读',()=>send('read',m.id),'pv-subtle','tick');mark.setAttribute('aria-label','标为已读，'+m.title);ops.append(mark);}
      info.append(ops);entry.append(avatar,info);group.append(entry);
    }
  }
  window.chrome?.webview?.addEventListener('message',({data:m})=>{
    if(m?.type!=='privacy73')return;
    if(m.data)sync(m.data);
    if(m.page)open(m.page);
  });
  document.addEventListener('visibilitychange',()=>{if(awaiting&&!document.hidden)open(awaiting)});
  // Only expose the restriction flag. No program names leave this view.
  const guarded=()=>!!(data?.apps?.length||data?.armed||data?.paused||data?.startup==='held');
  return Object.freeze({mount,draw,open,sync,guarded});
})();
