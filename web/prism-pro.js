'use strict';
// Keep one copy of each existing control. Handlers, pause logic, app commands
// and the native window bridge continue to be owned by Orbit's controller.
window.PrismProfessional=function({client,art,icon,chart,map,read,openOverview,toggleTheme,openCenter,openHub,mobile}){
  const id=name=>document.getElementById(name),body=document.body;
  const header=id('top'),nav=header.querySelector('nav'),brand=header.querySelector('.brand');
  const bar=header.querySelector('.title-buttons'),back=id('overview');
  const make=(tag,cls)=>{const el=document.createElement(tag);el.className=cls;return el};
  function name(el,text,help=text){
    el.setAttribute('aria-label',text);el.title=help;
  }
  function key(id,cls,label){
    const b=make('button',cls);b.type='button';b.id=id;name(b,label);return b;
  }
  function glyph(button,g,title,size=20,help=title){
    const label=make('span','pp-label');label.textContent=title;
    button.innerHTML=icon(g,size);button.append(label);name(button,title,help);
  }
  const rail=make('aside','pp-rail'),controls=make('div','pp-controls'),bottom=make('div','pp-bottom');
  const toggle=key('ppSidebar','pp-round','收起侧栏'),night=key('ppTheme','pp-round','切换外观');
  const main=key('ppOverview','pp-nav','专业概览'),shade=key('ppDismissRail','pp-shade','收起侧栏');
  const version=brand.querySelector('span').textContent.replace(/^星轨\s*/,'');
  const word=make('strong','pp-word'),edition=make('small','pp-edition'),heading=make('div','pp-caption');
  word.textContent='星轨';edition.textContent=version;heading.textContent='专业视图';
  brand.append(word,edition);brand.title='星轨 '+version+' · 澄境 4.0';
  brand.setAttribute('aria-label',brand.title);rail.id='ppRail';rail.setAttribute('aria-label','专业视图侧栏');
  nav.setAttribute('aria-label','专业视图导航');toggle.setAttribute('aria-controls','ppRail');toggle.innerHTML=icon('side',21);
  shade.hidden=true;shade.tabIndex=-1;
  // The old #overview is the explicit return path used by existing shortcuts.
  // The dedicated professional overview is also reachable from every other tab.
  back.classList.remove('active');back.removeAttribute('aria-current');back.classList.add('pp-back');
  glyph(back,'chevron','返回澄境',15);
  main.onclick=()=>openOverview();nav.prepend(main);
  const tabs=[
    [main,'home','专业概览','概览'],[id('profilesNav'),'stack','代理与订阅','代理'],
    [id('atlasNav'),'globe','节点地图','地图'],[id('nodesNav'),'plane','节点列表','节点','查看与切换节点'],
    [id('connectionsNav'),'link','实时连接','连接'],[id('analyticsNav'),'pulse','网络分析','分析'],
    [id('logNav'),'clock','监控记录','记录']
  ];
  for(const [b,g,t,short,title] of tabs){
    glyph(b,g,t,21,title);
    const compact=make('span','pp-short');compact.textContent=short;
    compact.setAttribute('aria-hidden','true');b.append(compact);
  }
  main.classList.add('active');main.setAttribute('aria-current','page');
  const win=kind=>header.querySelector('[data-win="'+kind+'"]');
  controls.setAttribute('role','group');controls.setAttribute('aria-label','窗口控制');
  const close=win('close'),maximize=win('maximize'),minimize=win('minimize');
  controls.append(close,minimize,maximize);
  const settings=id('options');glyph(settings,'cog','设置',20);
  const search=id('openCommands');glyph(search,'search','快捷搜索',19,'搜索工具与操作　Ctrl+K');
  const shortcut=make('kbd','pp-hotkey');shortcut.textContent='Ctrl K';shortcut.setAttribute('aria-hidden','true');search.append(shortcut);
  bottom.append(settings);
  rail.append(brand,nav,bottom);
  const handoff=key('ppCenter','pp-round','接管与诊断');handoff.hidden=true;
  glyph(handoff,'shield','接管与诊断',19);handoff.onclick=()=>openCenter('transfer');
  const hub=key('ppHub','pp-round','控制中心');hub.hidden=true;
  glyph(hub,'hub','控制中心',19);hub.onclick=()=>openHub();
  // Use one reading for all professional pages. The Windows lease and
  // local port controls keep their own labels and actions in the footer.
  const health=make('div','pp-health'),line=make('div','pp-health-line');
  const mark=make('span','pp-health-mark'),status=make('strong','pp-health-status');
  const note=make('span','pp-health-note'),proof=make('span','pp-health-proof');
  const details=key('ppHealthOpen','pp-health-open','打开网络健康中心');
  health.id='ppHealth';health.hidden=true;
  health.setAttribute('role','group');health.setAttribute('aria-label','网络状态');
  mark.setAttribute('aria-hidden','true');
  line.setAttribute('role','status');line.setAttribute('aria-atomic','true');
  status.id='ppHealthStatus';proof.id='ppHealthProof';
  details.innerHTML='<span>网络健康中心</span>'+icon('chevron',14);
  details.setAttribute('aria-describedby','ppHealthStatus ppHealthProof');
  details.setAttribute('aria-haspopup','dialog');
  details.onclick=()=>openCenter('health');
  line.append(mark,status,note);health.append(line,proof,details);
  const right=id('footRight');
  let ticker=0;
  function placeHealth(next){
    const side=next==='wide'&&innerHeight>=650;
    const anchor=side?bottom:right;
    if(health.nextSibling!==anchor){
      const focus=health.contains(document.activeElement);
      anchor.before(health);
      if(focus&&!health.hidden)(details.hidden?health:details).focus({preventScroll:true});
    }
    // In the compact footer, focus exposes the full evidence even when the
    // host does not provide the health centre.
    const focusable=!side&&details.hidden&&!!proof.textContent;
    if(health.hasAttribute('tabindex')!==focusable){
      if(focusable){
        health.tabIndex=0;health.setAttribute('aria-describedby','ppHealthStatus ppHealthProof');
      }else{
        health.removeAttribute('tabindex');health.removeAttribute('aria-describedby');
      }
    }
  }
  function refreshHealth(){
    if(health.hidden||document.hidden)return;
    const s=client.state;
    const result=s?.running&&read().snapshot?.Error?
      {status:'内核状态待核对',tone:'warn'}:
      window.PrismDiagnostics.connection(s,Date.now(),navigator.onLine);
    const {tone,previous,recheck}=result;
    if(health.dataset.tone!==tone){
      health.dataset.tone=tone;
      mark.innerHTML=icon(({ok:'tick',wait:'clock',warn:'info',idle:'pulse'})[tone],17);
    }
    const qualifier=previous?'验证过期':recheck&&tone==='idle'?'待验证':'';
    if(status.textContent!==result.status)status.textContent=result.status;
    if(note.textContent!==qualifier)note.textContent=qualifier;
    if(proof.textContent!==(result.proof||''))proof.textContent=result.proof||'';
  }
  function syncHealth(v,canManage){
    const hidden=!enabled||v.shellHidden||document.hidden||v.editing||v.observer||v.sample||v.practice||
      v.link||client.state?.testing||body.classList.contains('fullscreen');
    if(health.hidden!==!!hidden)health.hidden=!!hidden;
    // Evidence can expire while the WebView receives no new snapshots. Age
    // the same local reading as the home screen, never issue a network probe.
    const age=!hidden&&!!client.state?.readiness;
    if(!age&&ticker){clearInterval(ticker);ticker=0}
    if(age&&!ticker)ticker=setInterval(refreshHealth,1000);
    if(hidden)return;
    if(details.hidden!==!canManage)details.hidden=!canManage;
    refreshHealth();
  }
  window.addEventListener('online',refreshHealth);
  window.addEventListener('offline',refreshHealth);
  const tools=make('div','pp-tools');
  tools.setAttribute('role','group');tools.setAttribute('aria-label','专业工具与外观');
  const phone=key('ppMobile','pp-round','星轨互联');
  phone.setAttribute('aria-haspopup','dialog');phone.hidden=true;
  phone.innerHTML=mobile.glyph(19);const phoneText=make('span','pp-label');phoneText.textContent='星轨互联';
  phone.append(phoneText);phone.onclick=()=>mobile.open();
  tools.append(phone,hub,handoff,night);
  bar.replaceChildren(search,tools);header.replaceChildren(shade,rail,controls,toggle,back,heading,bar);
  const filter=id('quickFilter'),findHint=make('kbd','pp-find');
  findHint.textContent='/';findHint.setAttribute('aria-hidden','true');filter.after(findHint);
  filter.setAttribute('aria-keyshortcuts','Control+f /');
  filter.title='搜索节点、地区或协议　/ 或 Ctrl+F · ↑ ↓ 浏览结果';
  toggle.setAttribute('aria-keyshortcuts','Control+b');
  // The shortcut guide is created lazily and rebuilt when read-only mode
  // changes. Observe the section list only, not the key rows we add.
  const guide=id('shortcutList');
  function describeShortcuts(){
    const group=guide.querySelector('dl');
    if(!group||group.querySelector('.pp-shortcut'))return;
    const entries=[['展开或收起侧栏','Ctrl','B']];
    if(!body.hasAttribute('data-parallel')){
      entries.push(['搜索代理节点或实时连接','/'],['在累计和速率间移动焦点','←','→']);
    }
    for(const [title,...keys] of entries){
      const dt=make('dt','pp-shortcut'),dd=make('dd','pp-shortcut');dt.textContent=title;
      for(const key of keys){const kbd=make('kbd','');kbd.textContent=key;dd.append(kbd)}
      group.append(dt,dd);
    }
  }
  new MutationObserver(describeShortcuts).observe(guide,{childList:true});
  describeShortcuts();
  for(const [panel,g] of [['traffic','pulse'],['regions','globe']]){
    const label=id('dataPanels').querySelector('.'+panel+' .panel-title h2');
    if(label)label.insertAdjacentHTML('afterbegin',icon(g,20));
  }
  const icons=new Map();
  for(const node of id('regionRows').querySelectorAll('.code')){
    const code=node.textContent.trim();icons.set(node,art.destination({code,name:''}));
    node.title=code;
  }
  function pictures(dark){
    for(const [node,region] of icons){
      node.querySelector('img')?.remove();
      node.append(art.badge(region,28,dark));
    }
    for(const node of id('clNodeList').querySelectorAll('.cl-region')){
      const item=node.closest('.cl-node')?.item;if(!item||item.code==='ZZ')continue;
      node.querySelector('img')?.remove();node.append(art.badge(art.destination(item),34,dark));
    }
  }
  let mode='',enabled=false,expanded=false,folded=false,lastNight=null;
  function setLayout(){
    const size=innerWidth<940?'bar':innerWidth<1120?'icons':'wide';
    const next=!enabled?'':size==='wide'?(folded?'icons':'wide'):expanded?(size==='bar'?'popup':'float'):size;
    if(enabled&&!health.hidden)placeHealth(next);
    if(next===mode)return;
    mode=next;
    const open=mode==='wide'||mode==='popup'||mode==='float';
    if(mode)body.dataset.proRail=mode;else delete body.dataset.proRail;
    shade.hidden=!(mode==='popup'||mode==='float');
    const label=open?'收起侧栏':'展开侧栏';
    name(toggle,label,label+'　Ctrl+B');
    toggle.setAttribute('aria-expanded',String(open));
    if(enabled)nav.querySelector('.active')?.scrollIntoView({block:'nearest',inline:'nearest'});
  }
  function collapse(focus=false){
    if(!expanded)return;
    expanded=false;setLayout();
    if(focus)toggle.focus({preventScroll:true});
  }
  toggle.onclick=()=>{
    if(innerWidth>=1120)folded=!folded;else expanded=!expanded;
    setLayout();
    if(expanded)(nav.querySelector('.active')||main).focus({preventScroll:true});
  };
  shade.onclick=()=>collapse(true);
  header.addEventListener('click',e=>{
    if(e.target.closest('button')&& !e.target.closest('#ppSidebar,#ppDismissRail'))collapse();
  },true);
  header.addEventListener('focusout',e=>{
    if(!expanded||header.contains(e.relatedTarget))return;
    // Chromium may focus the next rail item after the previous item's blur.
    // Keep the target in place until the pointer/click sequence can complete.
    setTimeout(()=>{if(expanded&&!header.contains(document.activeElement))collapse()},0);
  });
  // A folded rail may scroll on a short display. Include Home, End and
  // horizontal keyboard moves handled by the shared motion controller.
  nav.addEventListener('focusin',e=>{
    if(enabled)e.target.scrollIntoView({block:'nearest',inline:'nearest'});
  });
  document.addEventListener('keydown',e=>{
    if(!enabled||e.defaultPrevented||e.isComposing||e.keyCode===229)return;
    if(expanded&&e.key==='Escape'&&!document.querySelector('dialog[open]')){
      e.preventDefault();e.stopImmediatePropagation();collapse(true);return;
    }
    if(e.altKey||e.metaKey||e.shiftKey)return;
    const side=e.ctrlKey&&e.code==='KeyB',find=!e.ctrlKey&&e.key==='/'&&body.dataset.proPage==='profiles';
    if(side||find){
      if(document.hidden||read().shellHidden||e.target.closest?.('input,textarea,select,[contenteditable]')||
        document.querySelector('dialog[open]')||!toggle.getClientRects().length)return;
      if(find&&(filter.disabled||!filter.getClientRects().length))return;
      e.preventDefault();
      if(e.repeat)return;
      if(side){toggle.click();if(!expanded)toggle.focus({preventScroll:true})}
      else {collapse();filter.focus();filter.select()}
      return;
    }
    if(e.ctrlKey)return;
    const group=nav.contains(e.target)?nav:e.target.closest?.('#connectionsPage .cn-view');
    if(!group)return;
    const keys=group===nav?['ArrowUp','ArrowDown']:['ArrowLeft','ArrowRight','Home','End'];
    if(!keys.includes(e.key))return;
    const rows=Array.from(group.querySelectorAll('button:enabled:not([hidden])')).filter(x=>x.getClientRects().length);
    const at=rows.indexOf(e.target);if(at<0)return;
    e.preventDefault();
    const next=e.key==='Home'?0:e.key==='End'?rows.length-1:(at+rows.length+(e.key===keys[1]?1:-1))%rows.length;
    rows[next].focus({preventScroll:true});
  },true);
  window.addEventListener('resize',()=>{
    if(!enabled)return;
    expanded=false;setLayout();
  });
  night.onclick=()=>toggleTheme();
  return {
    sync(visible,dark,canManage,canOpenHub){
      hub.hidden=!canOpenHub||!!read().editing;
      phone.hidden=!mobile.available()||!!read().editing;
      handoff.hidden=!canManage||!!read().editing;
      const v=read(),changed=visible!==enabled;
      enabled=visible;
      if(visible){
        if(changed)body.dataset.proUi='1';
        if(lastNight!==dark||changed){
          lastNight=dark;
          night.innerHTML=icon(dark?'sun':'moon',21);
          name(night,dark?'切换为浅色外观':'切换为深色外观');
          pictures(dark);
          if(!map.planet.paused){chart.draw();map.planet.invalidate()}
        }
        if(v.shellHidden||v.editing||body.classList.contains('fullscreen'))expanded=false;
        const kind=v.editing?'edit':v.mainPage;
        if(body.dataset.proPage!==kind)body.dataset.proPage=kind;
      }else if(changed){
        delete body.dataset.proUi;delete body.dataset.proPage;expanded=false;
      }
      syncHealth(v,canManage);setLayout();
    },
    collapse
  };
};

