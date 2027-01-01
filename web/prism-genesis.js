'use strict';
// 星启 Ⅱ. This file runs first in <body>, before the dashboard is constructed.
// Only the native one-shot foreground ticket can start automatic playback.
window.OrbitGenesis=(()=>{
  const styles={midnight:'静夜',dawn:'晨曦',aurora:'极光',off:'关闭'};
  const key='orbit.genesis.style.1',version='7.8.31';
  const reduce=matchMedia('(prefers-reduced-motion: reduce)');
  const asset=(style,ext)=>'genesis/'+style+'.'+ext+'?v='+version;
  const get=k=>{try{return localStorage.getItem(k)}catch{return null}};
  const read=k=>{try{return JSON.parse(get(k))||{}}catch{return {}}};
  const choice=get(key);
  let selected=Object.hasOwn(styles,choice)?choice:'midnight',session=null,lastState=null;
  const reduced=()=>{
    const p=read('orbit.prefs.v1');
    return reduce.matches||p.motion==='reduce'||p.quality==='eco'||p.animate===false||
      read('orbit.prism.preferences.5').micro===false||document.body.hasAttribute('data-prism-still');
  };
  const node=(tag,cls,text)=>{
    const el=document.createElement(tag);el.className=cls;
    if(text!=null)el.textContent=text;
    if(tag==='button')el.type='button';
    return el;
  };
  function dismiss(){session?.finish(true)}
  function start(style,preview,notify,showHome){
    if(!Object.hasOwn(styles,style)||style==='off'||document.hidden||document.querySelector('dialog[open]'))return;
    if(!preview&&reduced())return;
    dismiss();
    const layer=node('div','og-scene');layer.id='orbit-genesis';layer.dataset.style=style;
    const sky=node('div','og-sky'),movie=node('video','og-movie'),skip=node('button','og-skip');
    sky.setAttribute('aria-hidden','true');layer.dataset.phase='sky';
    const drag=node('div','og-drag'),controls=node('div','og-traffic');
    skip.setAttribute('aria-label',preview?'结束开屏预览':'跳过开屏动画');
    skip.setAttribute('aria-keyshortcuts','Escape');
    movie.muted=true;movie.defaultMuted=true;movie.playsInline=true;movie.disablePictureInPicture=true;
    movie.disableRemotePlayback=true;movie.preload='auto';movie.setAttribute('aria-hidden','true');
    // The JPEG is only a settings thumbnail. Keep frame zero off screen
    // until the decoder actually advances; a network check is never awaited.
    const animations=[];
    const listeners=new AbortController(),signal=listeners.signal;
    let watchdog=0,fade=0,playing=false,disposed=false,frame=0,exposing=false,awaitGlobe=0;
    const on=(target,event,fn,opts={})=>target.addEventListener(event,fn,{...opts,signal});
    const alive=()=>!disposed&&session?.layer===layer;
    function clean(){
      if(!alive())return;
      disposed=true;session=null;observer.disconnect();listeners.abort();clearTimeout(watchdog);clearTimeout(fade);
      cancelAnimationFrame(awaitGlobe);
      if(frame)movie.cancelVideoFrameCallback?.(frame);
      for(const a of animations)a.cancel();
      layer.remove();movie.pause();movie.removeAttribute('src');movie.load();
    }
    function handoff(world){
      if(!alive()||fade)return;
      layer.dataset.phase='landing';
      clearTimeout(watchdog);
      // Both transforms share an origin in screen space and a common clock.
      // At every instant the two projected discs have identical bounds.
      const time=document.timeline.currentTime;
      function run(el,frames,ms,easing='linear'){
        const a=el.animate(frames,{duration:ms,easing,fill:'both'});
        animations.push(a);
        if(time!=null)a.startTime=time;
        return a;
      }
      const orb=world?.querySelector('.pm-orb'),b=orb?.getBoundingClientRect();
      const land=world?.dataset.ready==='1'&&b?.width>40&&b.height>40&&
        !world.closest('[hidden]')&&world.closest('.pm-window')?.dataset.page==='home';
      let duration=470;
      try{
        if(land){
          const stage=world.getBoundingClientRect(),view=layer.getBoundingClientRect();
          const unit=Math.max(view.width/1280,view.height/800);
          const x=view.width/2,y=view.height/2-50.6*unit,diameter=198.8*unit;
          const cx=b.left+b.width/2,cy=b.top+b.height/2,k=b.width/diameter;
          const dx=cx-view.left-x,dy=cy-view.top-y;
          const pose=(u,v,scale)=>'translate3d('+u+'px,'+v+'px,0) scale('+scale+')';
          const home=(cx-stage.left)+'px '+(cy-stage.top)+'px';
          duration=760;
          const curve='cubic-bezier(.36,0,.18,1)';
          movie.style.transformOrigin=x+'px '+y+'px';
          run(movie,[{transform:pose(0,0,1)},{transform:pose(dx,dy,k)}],duration,curve);
          run(world,[{transformOrigin:home,transform:pose(-dx,-dy,1/k)},
                     {transformOrigin:home,transform:pose(0,0,1)}],duration,curve);
          // Geographic text and controls enter only after the planet has landed.
          for(const el of world.querySelectorAll('.pm-place:not([hidden]),.pm-pin:not([hidden]),.pm-track,.pm-center:not([hidden])')){
            if(el.getClientRects().length)run(el,[{opacity:0},{opacity:0,offset:.55},
              {opacity:getComputedStyle(el).opacity}],duration,'ease-in-out');
          }
          layer.dataset.match='globe';
        }
        const blend=run(layer,[{opacity:1},{opacity:.97,offset:.12},{opacity:.57,offset:.45},
                  {opacity:.12,offset:.76},{opacity:0}],duration,'cubic-bezier(.32,0,.38,1)');
        fade=setTimeout(clean,duration+150);
        blend.finished.then(clean,()=>{});
      }catch{clean()}
    }
    function finish(now=false){
      if(!alive())return;
      if(now||document.hidden||reduce.matches){clean();return}
      if(fade||awaitGlobe)return;
      const deadline=performance.now()+230;
      function align(){
        if(!alive())return;
        const world=document.querySelector('#o5prism .pm-window[data-page=home] .pm-world');
        if(world&&!world.dataset.ready&&performance.now()<deadline){
          awaitGlobe=requestAnimationFrame(align);return
        }
        handoff(world)
      }
      align();
    }
    function unavailable(){
      if(!alive())return;
      clean();
      if(preview&&notify)notify('无法播放开屏动画，请检查本机视频支持。','warn');
    }
    function play(){
      if(!alive()||playing)return;
      if(document.hidden||document.querySelector('dialog[open]')||(!preview&&reduced())){clean();return}
      playing=true;clearTimeout(watchdog);
      watchdog=setTimeout(unavailable,3650);
      const bezel=document.querySelector('#o5prism .pm-traffic')?.getBoundingClientRect();
      if(bezel?.width){
        const box=layer.getBoundingClientRect();
        controls.style.left=bezel.left-box.left+'px';controls.style.top=bezel.top-box.top+'px';
      }
      function expose(){
        if(!alive()||exposing||fade)return;
        exposing=true;layer.dataset.phase='flight';movie.classList.add('og-ready');
      }
      if(movie.requestVideoFrameCallback){
        function advanced(t,f){
          if(!alive())return;
          if(f.mediaTime>0){frame=0;expose();return}
          frame=movie.requestVideoFrameCallback(advanced);
        }
        frame=movie.requestVideoFrameCallback(advanced);
      }else on(movie,'playing',expose);
      on(movie,'timeupdate',()=>{if(movie.currentTime>.02)expose()});
      // A cold GPU can signal canplay while its first composite is still
      // in flight. Present that surface invisibly, then advance on vsync.
      function primed(){
        if(!alive()||document.hidden){clean();return}
        try{movie.play().catch(unavailable)}catch{unavailable()}
      }
      let queued=false;
      function schedule(){
        if(queued||!alive())return;
        queued=true;requestAnimationFrame(()=>requestAnimationFrame(primed));
      }
      if(movie.readyState>=3)schedule();
      else on(movie,'canplay',schedule,{once:true});
    }
    function reflect(m){
      const close=controls.firstElementChild,max=controls.lastElementChild;
      close.title=m.closeToTray?'关闭到托盘':'退出星轨';
      max.title=m.maximized?'还原':'最大化';
      close.setAttribute('aria-label',close.title);max.setAttribute('aria-label',max.title);
      if(m.hidden||m.fullscreen||m.type==='clientNavigate'){clean();return}
      if(!playing&&!preview){
        if(m.genesis===true)play();else clean();
      }
    }
    session={layer,finish,reflect};
    for(const [action,label,symbol] of [['close','关闭','×'],['minimize','最小化','−'],['maximize','最大化','＋']]){
      const b=node('button','og-control');b.title=label;b.setAttribute('aria-label',label);
      b.append(node('span','',symbol));controls.append(b);
      on(b,'click',()=>{
        if(action!=='maximize')clean();
        document.querySelector('[data-win="'+action+'"]')?.click();
      });
    }
    layer.append(sky,movie,skip,drag,controls);
    on(skip,'click',clean);
    on(window,'keydown',e=>{
      if(['Shift','Alt','Control','Meta','CapsLock'].includes(e.key))return;
      if(!e.ctrlKey&&!e.altKey&&!e.metaKey&&['Escape','Enter',' '].includes(e.key)){
        e.preventDefault();e.stopImmediatePropagation();
      }
      clean();
    },{capture:true});
    on(document,'visibilitychange',()=>{if(document.hidden)clean()});
    on(window,'pagehide',clean);
    on(reduce,'change',()=>{if(reduce.matches)clean()});
    on(window,'resize',()=>{if(fade)clean()});
    on(movie,'ended',()=>finish());
    on(movie,'error',unavailable);
    const observer=new MutationObserver(()=>{
      if(document.querySelector('dialog[open]')||(!preview&&document.body.hasAttribute('data-prism-still')))clean();
    });
    observer.observe(document.body,{subtree:true,attributes:true,attributeFilter:['open','data-prism-still']});
    // Neither a missing codec nor a missing native message can strand the overlay.
    watchdog=setTimeout(clean,2400);
    document.body.append(layer);
    movie.src=asset(style,'mp4');
    if(preview){if(lastState)reflect(lastState);if(alive()){showHome?.();play()}}
  }
  function state(m){
    if(m.type==='windowState')lastState=m;
    if(session)try{session.reflect(m)}catch{dismiss()}
  }
  function settings(group,notify,showHome){
    const row=node('div','pm-listrow og-setting'),options=node('div','og-choice');
    row.dataset.act='genesis';options.setAttribute('role','group');options.setAttribute('aria-label','开屏动画');
    const foot=node('div','og-foot'),status=node('span','og-status'),replay=node('button','og-replay','重播到主页');
    replay.title='重播开屏动画并返回概览';replay.setAttribute('aria-label',replay.title);
    let last='';
    const render=()=>{
      const still=document.body.hasAttribute('data-prism-still')||reduce.matches,revision=selected+still;
      if(revision===last)return;
      last=revision;
      for(const b of options.children)b.setAttribute('aria-pressed',String(selected===b.dataset.style));
      replay.hidden=selected==='off';
      status.textContent=selected==='off'?'启动时直接进入主页':still?'已按动效偏好暂停自动播放':'星启 Ⅱ  ·  '+styles[selected];
    };
    for(const [style,text] of Object.entries(styles)){
      const b=node('button','og-option'),art=node('span','og-swatch');
      b.dataset.style=style;b.setAttribute('aria-label',text);
      if(style!=='off')art.style.backgroundImage='url("'+asset(style,'jpg')+'")';
      else art.append(node('i','og-off'));
      b.append(art,node('span','og-name',text));
      b.onclick=e=>{
        e.stopPropagation();selected=style;render();
        try{localStorage.setItem(key,style)}catch{notify('本次选择仅在当前窗口有效。','warn')}
      };
      options.append(b);
    }
    replay.onclick=e=>{e.stopPropagation();if(!replay.hidden)start(selected,true,notify,showHome)};
    foot.append(status,replay);row.append(options,foot);group.append(row);
    render();
    row.refreshGenesis=render;
  }
  if(window.__orbitGenesisBoot===true&&window.chrome?.webview){
    delete window.__orbitGenesisBoot;
    try{start(selected,false)}catch{dismiss()}
  }
  return Object.freeze({state,settings});
})();

