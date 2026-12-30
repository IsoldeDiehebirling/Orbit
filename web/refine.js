'use strict';
// Transient feedback belongs to the active surface. No polling or document-wide
// mutation observer, and no state change ever waits for a transition.
const OrbitRefine=(()=>{
  const $=id=>document.getElementById(id);
  const el=(tag,cls,text)=>{
    const element=document.createElement(tag);
    if(cls)element.className=cls;
    if(text!==undefined)element.textContent=text;
    return element;
  };
  function notices(isHidden){
    const note=$('notice'),drawer=$('drawer'),slot=$('noticeSlot');
    let live=null,pending=null;
    const paths={ok:'m6.6 12.3 3.4 3.4 7.6-7.4',info:'M12 11v5m0-9v.3',error:'m8.4 8.4 7.2 7.2m0-7.2-7.2 7.2',warn:'M12 7v6m0 3v.35'};
    const icon=tone=>{
      const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');
      svg.setAttribute('viewBox','0 0 24 24');svg.setAttribute('aria-hidden','true');
      const path=(d,cls='')=>{const p=document.createElementNS(svg.namespaceURI,'path');p.setAttribute('d',d);p.setAttribute('class',cls);svg.append(p)};
      path('M21.5 12a9.5 9.5 0 1 0-19 0 9.5 9.5 0 1 0 19 0');
      path(paths[tone]||paths.info,'tick');
      return svg;
    };
    function clear(){
      const last=live;
      pending=live=null;
      if(last){
        clearTimeout(last.timer);last.progress?.cancel();last.fade?.cancel();
        last.listeners?.abort();
      }
      note.hidden=true;note.removeAttribute('data-action');note.removeAttribute('data-paused');
      note.replaceChildren();
    }
    function advance(){
      const queued=pending;
      clear();
      if(queued&&performance.now()-queued.at<8000&&queued.parent===(drawer.open?slot:$('shell')))present(queued);
    }
    function perform(){
      const item=live;
      if(!item?.action||item.closing||item.ran||isHidden()||document.hidden)return false;
      item.ran=true;
      const back=note.contains(document.activeElement)?item.focus:null;
      clear();
      item.action.run();
      if(back?.isConnected&&!back.disabled&&back.getClientRects().length&&
        (!document.activeElement||document.activeElement===document.body||document.activeElement===drawer)){
        back.focus({preventScroll:true});
      }
      return true;
    }
    function present(item){
      if(isHidden()||document.hidden)return;
      clear();
      const {parent,message,tone,action}=item;
      live=item;
      if(note.parentElement!==parent)parent.append(note);
      const label=el('span','',message);
      label.title=message;
      note.dataset.tone=tone;
      note.append(icon(tone),label);
      const duration=action?6500:tone==='error'?4800:3400;
      let remaining=duration,started=0,paused=false;
      const expire=()=>{
        if(live!==item)return;
        item.closing=true;
        if(OrbitMotion.reduced||document.hidden){advance();return}
        item.fade=OrbitMotion.play(note,[{opacity:1},{opacity:0,translate:'0 3px'}],135,{easing:'ease-in'});
        item.timer=setTimeout(advance,132);
      };
      function resume(){
        started=performance.now();
        item.timer=setTimeout(expire,remaining);
      }
      function pause(on){
        if(live!==item||item.closing||on===paused)return;
        paused=on;note.toggleAttribute('data-paused',on);
        if(on){
          remaining=Math.max(0,remaining-(performance.now()-started));
          clearTimeout(item.timer);
          item.progress?.pause();
        }else{
          // Leave enough time to reach the shortcut after the pointer leaves.
          const grace=Math.max(0,1350-remaining);remaining+=grace;
          if(item.progress?.playState==='paused'){
            if(grace)item.progress.currentTime=duration-remaining;
            item.progress.play();
          }
          resume();
        }
      }
      if(action){
        const undo=el('button','',action.label);
        undo.type='button';undo.onclick=perform;
        // The location editor reserves Ctrl+Z for its own point history.
        if(action.label==='撤销'&&(action.shortcut||$('mapEditor').hidden)){
          item.shortcut=true;undo.setAttribute('aria-keyshortcuts','Control+z');
          const key=el('kbd','','Ctrl Z');key.setAttribute('aria-hidden','true');undo.append(key);
        }
        note.dataset.action='';note.append(undo);
        let over=false,focus=false;
        item.listeners=new AbortController();
        const options={signal:item.listeners.signal};
        note.addEventListener('pointerenter',e=>{if(e.pointerType!=='touch'){over=true;pause(true)}},options);
        note.addEventListener('pointerleave',()=>{over=false;pause(focus)},options);
        note.addEventListener('focusin',()=>{focus=true;pause(true)},options);
        note.addEventListener('focusout',()=>{focus=false;pause(over)},options);
      }
      note.hidden=false;
      OrbitMotion.play(note,[{opacity:.2,translate:'0 5px'},{opacity:1,translate:'0 0'}],185);
      if(action&&!OrbitMotion.reduced){
        const bar=el('i','notice-time');bar.setAttribute('aria-hidden','true');note.append(bar);
        item.progress=OrbitMotion.play(bar,[{transform:'scaleX(1)'},{transform:'scaleX(0)'}],duration,{easing:'linear'});
      }
      resume();
    }
    function notify(message,tone='info',action=null){
      if(!message||isHidden()||document.hidden)return;
      const item={message,tone,action,at:performance.now(),focus:action?.focus||document.activeElement,parent:drawer.open?slot:$('shell')};
      // Background success messages can coalesce. A new action or warning wins.
      if(live?.action&&!action&&tone!=='error'&&tone!=='warn'&&live.parent===item.parent)pending=item;
      else present(item);
      return ()=>{if(live===item)advance();else if(pending===item)pending=null};
    }
    function shortcut(e){
      if(!live?.shortcut||!e.ctrlKey||e.code!=='KeyZ'||e.altKey||e.shiftKey||e.metaKey||
        e.isComposing||e.keyCode===229||e.target?.isContentEditable||
        e.target?.closest?.('input:not([type=checkbox]):not([type=radio]),textarea,[role=textbox]')||!$('mapEditor').hidden||
        drawer.open!==slot.contains(note)||document.querySelector('dialog[open]:not(#drawer)'))return false;
      e.preventDefault();
      if(!e.repeat)perform();
      return true;
    }
    document.addEventListener('visibilitychange',()=>{if(document.hidden)clear()});
    return {notify,clear,shortcut};
  }

  // An anchor bar keeps all sections in one scroll view. The selected anchor
  // remains explicit when two neighbouring headings share the last scroll stop.
  function settings(){
    const page=$('settingsPage'),rail=$('settingsRail');
    const tabs=Array.from(rail.querySelectorAll('button'));
    const heads=tabs.map(tab=>$(tab.getAttribute('aria-controls')));
    let selected=0,lock=null;
    const top=node=>node.getBoundingClientRect().top-page.getBoundingClientRect().top+page.scrollTop;
    function select(index,animate=true){
      const from=tabs[selected],to=tabs[index];
      selected=index;
      for(const b of tabs){
        b.tabIndex=b===to?0:-1;
        if(b===to)b.setAttribute('aria-current','location');
        else b.removeAttribute('aria-current');
      }
      if(animate)OrbitMotion.indicator(from,to);
    }
    function follow(){
      if(page.hidden||!$('drawer').open)return;
      const y=page.scrollTop;
      if(lock!==null&&Math.abs(lock-y)<2)return;
      lock=null;
      const bottom=y>2&&y+page.clientHeight>=page.scrollHeight-2;
      let at=0;
      if(bottom)at=heads.length-1;
      else for(let n=1;n<heads.length;n++)if(top(heads[n])<=y+36)at=n;
      if(at!==selected)select(at);
    }
    function go(index,{target,keyboard=false,restore,animate=true}={}){
      if(page.hidden||!$('drawer').open)return;
      const old=page.scrollTop;
      let y=top(heads[index])-6;
      const control=target==='themePicker'?$('themePicker').querySelector('[aria-pressed=true]'):$(target);
      const row=control?.closest('.setting,#themePicker')||control;
      if(row){
        y=Math.max(y,top(row)-Math.max(15,(page.clientHeight-row.offsetHeight)*.4));
      }
      page.scrollTop=restore??y;
      lock=page.scrollTop;
      select(index,animate);
      if(row){
        if(control.disabled&&row!==control){
          row.tabIndex=-1;row.setAttribute('aria-disabled','true');
          row.focus({preventScroll:true});
        }else control.focus({preventScroll:true});
        OrbitMotion.accent(row);
      }else if(keyboard)tabs[index].focus({preventScroll:true});
      if(animate&&!row&&Math.abs(page.scrollTop-old)<=25)OrbitMotion.accent(heads[index]);
      if(animate&&Math.abs(page.scrollTop-old)>25)
        OrbitMotion.play(heads[index],[{opacity:.58,translate:'0 '+(page.scrollTop>old?5:-5)+'px'},{opacity:1,translate:'0 0'}],170);
    }
    tabs.forEach((tab,index)=>tab.onclick=()=>go(index));
    rail.addEventListener('keydown',e=>{
      if(e.isComposing||e.defaultPrevented||e.altKey||e.metaKey||e.ctrlKey||e.shiftKey)return;
      const key=e.key;
      if(!['ArrowRight','ArrowLeft','Home','End'].includes(key))return;
      const at=tabs.indexOf(e.target);if(at<0)return;
      e.preventDefault();
      go(key==='Home'?0:key==='End'?tabs.length-1:(at+tabs.length+(key==='ArrowRight'?1:-1))%tabs.length,{keyboard:true});
    });
    page.addEventListener('scroll',follow,{passive:true});
    window.addEventListener('resize',follow,{passive:true});
    return {go,get index(){return selected}};
  }

  function hints(){
    const tips={
      openCommands:['快捷搜索','Ctrl K'],options:['设置','Ctrl ,'],compactToggle:['迷你监控','Ctrl M'],
      openAtlas:['查看代理地区'],recenter:['回到航线'],expandMap:['在地图上选起点'],
      openFull:['全屏地球','F11'],atlasFull:[null,'F11'],refresh:['刷新通道状态','F5'],
      atlasCenter:['回到航线'],atlasNorth:['正北朝上'],atlasZoomIn:['放大'],atlasZoomOut:['缩小'],
      zoomIn:['放大'],zoomOut:['缩小'],northUp:['正北朝上'],frameOrigin:['放大到所选起点'],
      openCompare:['对比两条线路的历史测速'],nodeClear:['清空搜索','Esc'],cancelChoice:['取消预选'],
      drawerBack:[null,'Alt ←'],dismiss:['关闭面板'],nodesSaved:[null],
      prevSample:['上一条示例航线','←'],nextSample:['下一条示例航线','→']
    };
    const tip=el('div','orbit-hint');
    tip.id='orbitHint';tip.hidden=true;tip.setAttribute('role','tooltip');
    const topLayer=typeof tip.showPopover==='function';
    if(topLayer)tip.setAttribute('popover','manual');
    const resize=typeof ResizeObserver==='function'?new ResizeObserver(()=>{if(current&&!current.getClientRects().length)hide()}):null;
    // A delayed status can claim the empty title area while a hint is open.
    const titleChange=new MutationObserver(()=>hide());
    let current=null,oldTitle='',timer=0,last=-Infinity,mode='';
    function hide(){
      clearTimeout(timer);
      if(!current)return;
      resize?.disconnect();
      titleChange.disconnect();
      if(oldTitle&&!current.hasAttribute('title'))current.title=oldTitle;
      current=null;oldTitle='';
      if(!tip.hidden){
        if(topLayer&&tip.matches(':popover-open'))tip.hidePopover();
        tip.hidden=true;last=performance.now();tip.remove();
      }
    }
    function suspended(){return document.hidden||document.documentElement.hasAttribute('data-suspended')}
    function enter(e,source){
      if(suspended()||e.pointerType==='touch'||e.buttons)return;
      const b=e.target.closest?.('button');
      if(!b||b.disabled||source==='keys'&&!b.matches(':focus-visible'))return;
      let entry=tips[b.id];
      if(!entry){
        if(b.matches('#top [data-win],#top nav button,#overview,#ppSidebar,#ppTheme,#sampleStops button'))entry=[null];
        else if(b.matches('.node-fav'))entry=[b.getAttribute('aria-pressed')==='true'?'取消收藏':'收藏节点'];
        else if(b.matches('.node-profile'))entry=['查看线路对比'];
        else return;
      }
      if(current===b)return;
      hide();
      current=b;mode=source;
      oldTitle=b.title;
      if(oldTitle)b.removeAttribute('title');
      const delay=source==='keys'?180:performance.now()-last<650?95:455;
      timer=setTimeout(()=>{
        if(suspended()||b!==current||b.disabled||!b.isConnected||!b.getClientRects().length||
          (source==='keys'?document.activeElement!==b:!b.matches(':hover'))){hide();return}
        const name=b.id==='nodesSaved'?(b.getAttribute('aria-pressed')==='true'?'显示全部节点':'只看收藏的节点'):
          entry[0]||b.getAttribute('aria-label')||oldTitle;
        if(!name){hide();return}
        const target=b.getBoundingClientRect();
        tip.replaceChildren(el('span','',name));
        if(entry[1])tip.append(el('kbd','',entry[1]));
        (b.closest('dialog')||document.body).append(tip);
        tip.hidden=false;
        if(topLayer)tip.showPopover();
        if(source==='keys'&&document.activeElement!==b){hide();return}
        const rect=tip.getBoundingClientRect(),below=target.bottom+9+rect.height<innerHeight-6;
        const stops=b.closest('#sampleStops')?.getBoundingClientRect();
        const row=b.closest('.node-line')?.querySelector('.node-profile')?.getBoundingClientRect();
        // Keep the next star and the buttons below the route selector exposed.
        let x=target.left+(target.width-rect.width)/2,y=below?target.bottom+9:target.top-rect.height-9;
        let offset=below?'0 -3px':'0 3px';
        if(b.id==='dismiss'||b.id==='drawerBack'){
          // The strip directly under the title bar is interactive. Use the
          // empty title area, never a segment, close target or inline undo.
          const slot=$('noticeSlot'),space=slot.getBoundingClientRect();
          const notice=slot.querySelector('#notice:not([hidden])');
          const end=notice?notice.getBoundingClientRect().left-7:space.right;
          const outside=b.id==='drawerBack'&&target.left>rect.width+20;
          if(!outside&&end-space.left<rect.width+4){hide();return}
          x=outside?target.left-rect.width-11:b.id==='drawerBack'?space.left+2:end-rect.width-2;
          y=target.top+(target.height-rect.height)/2;offset=outside||b.id==='dismiss'?'3px 0':'-3px 0';
          titleChange.observe(slot,{childList:true,attributes:true,attributeFilter:['hidden'],subtree:true});
        }else if(stops&&stops.right+rect.width+20<innerWidth){
          x=stops.right+10;y=target.top+(target.height-rect.height)/2;offset='-3px 0';
        }else if(row){
          x=row.left-rect.width-6;y=target.top+(target.height-rect.height)/2;offset='3px 0';
        }
        tip.style.left=Math.round(Math.max(8,Math.min(innerWidth-rect.width-8,x)))+'px';
        tip.style.top=Math.round(Math.max(6,Math.min(innerHeight-rect.height-6,y)))+'px';
        OrbitMotion.play(tip,[{opacity:.2,translate:offset},{opacity:1,translate:'0 0'}],125);
        resize?.observe(b);
      },delay);
    }
    document.addEventListener('pointerover',e=>enter(e,'pointer'),true);
    document.addEventListener('pointerout',e=>{if(current&&mode==='pointer'&&current.contains(e.target)&&!current.contains(e.relatedTarget))hide()},true);
    document.addEventListener('focusin',e=>enter(e,'keys'),true);
    document.addEventListener('focusout',e=>{if(current&&mode==='keys'&&current===e.target)hide()},true);
    for(const name of ['pointerdown','pointercancel','keydown','scroll','close','visibilitychange'])
      document.addEventListener(name,hide,{capture:true,passive:true});
    window.addEventListener('blur',hide);
    window.addEventListener('resize',hide,{passive:true});
    return {hide};
  }
  function shortcutList(parallel=false){
    const list=$('shortcutList');if(list.childElementCount)return;
    const sections=[
      [document.body.classList.contains('prism-ready')?'专业视图':'主窗口',[
        ['快捷搜索功能、设置或节点','Ctrl','K'],['打开设置','Ctrl',','],['显示快捷键','Ctrl','/'],
        ['全屏地图','F11'],['切换迷你监控','Ctrl','M'],['撤销提示中的操作','Ctrl','Z'],
        ['返回上一级面板','Alt','←']
      ]],
      ['节点列表',[
        ['聚焦搜索框','Ctrl','F'],['上下浏览节点','↑','↓'],['在预选、对比和收藏间移动','←','→'],
        ['预选焦点所在的节点','Enter'],['打开节点操作菜单','Shift','F10'],
        ['前后翻页','PgUp','PgDn'],['清空搜索，再按一次关闭','Esc']
      ]],
      ['地图与起点',[
        ['切换离线示例航线','←','→'],['移动已聚焦的地图','←','↑','↓','→'],
        ['在选点时取地图中心','Enter'],['撤销上一次选点','Ctrl','Z'],['重做选点','Ctrl','Y']
      ]],
      ['流量与对比图',[
        ['逐个查看采样点','←','→'],['定位首尾读数','Home','End'],['锁定或释放读数','Enter'],['返回最新读数','Esc']
      ]]
    ];
    if(document.body.classList.contains('prism-ready')&&!parallel)sections.splice(1,0,['澄境主界面',[
      ['快速选线','Ctrl','K'],['搜索全部工具与操作','Ctrl','Shift','K'],
      ['打开专业视图','Ctrl','5'],['打开控制中心','Ctrl','6'],
      ['在控制中心搜索工具','Ctrl','F'],['在分流实验室开始推演','Ctrl','Enter']
    ]]);
    for(const [title,items] of sections){
      const group=el('dl');
      for(const [description,...values] of items){
        if(parallel&&description==='切换迷你监控')continue;
        const name=el('dt','',description),keys=el('dd');
        for(const key of values)keys.append(el('kbd','',key));
        group.append(name,keys);
      }
      list.append(el('h3','',title),group);
    }
  }
  return {notices,settings,hints,shortcutList};
})();
