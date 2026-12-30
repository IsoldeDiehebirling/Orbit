'use strict';
// Keep one copy of each existing control. Handlers, pause logic, app commands
// and the native window bridge continue to be owned by Orbit's controller.
window.PrismProfessional=function({art,icon,chart,map,read,openOverview,toggleTheme,openCenter,openHub}){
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
  brand.append(word,edition);brand.title='星轨 '+version+' · 澄境';
  brand.setAttribute('aria-label',brand.title);rail.id='ppRail';rail.setAttribute('aria-label','专业视图侧栏');
  nav.setAttribute('aria-label','专业视图导航');toggle.setAttribute('aria-controls','ppRail');toggle.innerHTML=icon('side',21);
  shade.hidden=true;shade.tabIndex=-1;
  // The old #overview is the explicit return path used by existing shortcuts.
  // The dedicated professional overview is also reachable from every other tab.
  back.classList.remove('active');back.removeAttribute('aria-current');back.classList.add('pp-back');
  glyph(back,'chevron','返回澄境',15);
  main.onclick=()=>openOverview();nav.prepend(main);
  const tabs=[
    [main,'home','专业概览'],[id('profilesNav'),'stack','代理','代理与订阅'],
    [id('atlasNav'),'globe','地图','全球节点地图'],[id('nodesNav'),'plane','节点','查看与切换节点'],
    [id('connectionsNav'),'link','连接','实时连接'],[id('analyticsNav'),'pulse','分析','网络分析'],
    [id('logNav'),'clock','记录','监控记录']
  ];
  for(const [b,g,t,title] of tabs)glyph(b,g,t,21,title);
  main.classList.add('active');main.setAttribute('aria-current','page');
  const win=kind=>header.querySelector('[data-win="'+kind+'"]');
  controls.setAttribute('role','group');controls.setAttribute('aria-label','窗口控制');
  const close=win('close'),compact=win('compact'),maximize=win('maximize'),minimize=win('minimize');
  controls.append(close,compact,maximize);
  const settings=id('options');glyph(settings,'cog','设置',20);
  const search=id('openCommands');glyph(search,'search','快捷搜索',19,'搜索工具与操作　Ctrl+K');
  const shortcut=make('kbd','pp-hotkey');shortcut.textContent='Ctrl K';shortcut.setAttribute('aria-hidden','true');search.append(shortcut);
  bottom.append(settings,minimize);
  rail.append(brand,nav,bottom);
  const handoff=key('ppCenter','pp-round','接管与诊断');handoff.hidden=true;
  glyph(handoff,'shield','接管与诊断',19);handoff.onclick=()=>openCenter('transfer');
  const hub=key('ppHub','pp-round','控制中心');hub.hidden=true;
  glyph(hub,'hub','控制中心',19);hub.onclick=()=>openHub();
  bar.replaceChildren(search,hub,handoff,night);header.replaceChildren(shade,rail,controls,toggle,back,heading,bar);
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
    if(next===mode)return;
    mode=next;
    const open=mode==='wide'||mode==='popup'||mode==='float';
    if(mode)body.dataset.proRail=mode;else delete body.dataset.proRail;
    shade.hidden=!(mode==='popup'||mode==='float');
    name(toggle,open?'收起侧栏':'展开侧栏');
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
  document.addEventListener('keydown',e=>{
    if(!enabled||e.defaultPrevented||e.isComposing)return;
    if(expanded&&e.key==='Escape'){
      e.preventDefault();e.stopImmediatePropagation();collapse(true);return;
    }
    if(!nav.contains(e.target)||e.ctrlKey||e.altKey||e.metaKey||e.shiftKey)return;
    if(e.key!=='ArrowDown'&&e.key!=='ArrowUp')return;
    const rows=Array.from(nav.querySelectorAll('button:enabled:not([hidden])')).filter(x=>x.getClientRects().length);
    const at=rows.indexOf(e.target);if(at<0)return;
    e.preventDefault();const dest=rows[(at+rows.length+(e.key==='ArrowDown'?1:-1))%rows.length];
    dest.focus({preventScroll:true});dest.scrollIntoView({block:'nearest',inline:'nearest'});
  },true);
  window.addEventListener('resize',()=>{
    if(!enabled)return;
    expanded=false;setLayout();
  });
  night.onclick=()=>toggleTheme();
  return {
    sync(visible,dark,canManage,canOpenHub){
      hub.hidden=!canOpenHub||!!read().editing;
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
      setLayout();
    },
    collapse
  };
};

