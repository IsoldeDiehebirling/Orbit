'use strict';
// Feedback is optional. State changes never depend on animation promises or timers.
const OrbitMotion=(()=>{
  const root=document.documentElement,os=matchMedia('(prefers-reduced-motion: reduce)');
  let preference='system',eco=false,hidden=false,reduced=os.matches;
  const playing=new Set(),last=new WeakMap();
  const ease='cubic-bezier(.2,.8,.2,1)';
  function stop(){
    for(const animation of playing)animation.cancel();
    playing.clear();
  }
  function update(){
    reduced=preference==='reduce'||os.matches||eco;
    root.dataset.motion=reduced?'reduce':'full';
    if(reduced)stop();
  }
  function configure(value,quality){
    preference=value;eco=quality==='eco';update();
  }
  function visible(){
    const back=hidden||document.hidden;
    root.toggleAttribute('data-suspended',back);
    if(back)stop();
  }
  os.addEventListener('change',update);
  document.addEventListener('visibilitychange',visible);
  window.addEventListener('pagehide',stop);
  update();visible();
  function play(el,frames,duration=190,options={}){
    if(!el||reduced||hidden||document.hidden||!el.isConnected||el.hidden||!el.animate)return;
    const prev=last.get(el);
    if(prev){playing.delete(prev);prev.cancel()}
    let animation;
    try{animation=el.animate(frames,{duration,easing:ease,...options})}catch{return}
    const done=()=>{playing.delete(animation);if(last.get(el)===animation)last.delete(el)};
    animation.onfinish=animation.oncancel=done;
    last.set(el,animation);playing.add(animation);
    return animation;
  }
  function change(el,dx=0){
    play(el,[{opacity:.52,translate:dx?dx+'px 0':'0 4px'},{opacity:1,translate:'0 0'}],190);
  }
  function star(el,saved){
    play(el,saved?[
      {scale:'.73',rotate:'-16deg'},{scale:'1.22',rotate:'6deg',offset:.47},{scale:'1',rotate:'0deg'}
    ]:[{scale:'1.05'},{scale:'.75',offset:.47},{scale:'1'}],saved?300:180);
  }
  function accent(el,kind='cyan'){
    if(!el||reduced||hidden||document.hidden)return;
    const color=getComputedStyle(el).getPropertyValue('--'+kind).trim()||'#8cdcff';
    play(el,[{backgroundColor:'color-mix(in srgb,'+color+' 21%,transparent)'},{}],520);
  }
  function indicator(from,to){
    if(!from||!to||to===from||reduced||hidden||document.hidden)return;
    const a=from.getBoundingClientRect(),b=to.getBoundingClientRect();
    if(!a.width||!b.width||Math.abs(a.left-b.left)>innerWidth)return;
    const delta=a.left-b.left+(a.width-b.width)/2;
    play(to,[{translate:delta+'px 0',scale:(a.width/b.width)+' 1',opacity:.66},
      {translate:delta*.36+'px 0',scale:'1.16 1',opacity:1,offset:.36},
      {translate:'0 0',scale:'1 1',opacity:1}],235,{pseudoElement:'::after'});
  }
  // Small, once-only pointer glint on action surfaces. No extra nodes or tracking on move.
  const actions='.primary,.secondary,.cl-cta,.cl-btn,.cl-use,.cl-test,.map-actions button,#allChoices,#shortcuts button';
  document.addEventListener('pointerdown',event=>{
    if(reduced||hidden||!event.isPrimary||event.button!==0)return;
    const target=event.target.closest?.(actions);
    if(!target||target.disabled)return;
    const box=target.getBoundingClientRect();
    target.style.setProperty('--touch-x',Math.round(event.clientX-box.left)+'px');
    target.style.setProperty('--touch-y',Math.round(event.clientY-box.top)+'px');
  },{capture:true,passive:true});
  document.addEventListener('keydown',event=>{
    if(event.isComposing||event.defaultPrevented||event.ctrlKey||event.altKey||event.metaKey||event.shiftKey)return;
    if(!['ArrowLeft','ArrowRight','End','Home'].includes(event.key))return;
    const parent=event.target.closest?.('#top nav,#nodeTabs,#themePicker,#modeSwitcher,#importTabs,#profileRanges');
    if(!parent||event.target.tagName!=='BUTTON')return;
    const rows=Array.from(parent.querySelectorAll('button:enabled:not([hidden])')).filter(x=>x.getClientRects().length);
    const at=rows.indexOf(event.target);
    if(at===-1)return;
    event.preventDefault();
    const index=event.key==='End'?rows.length-1:event.key==='Home'?0:(at+rows.length+(event.key==='ArrowRight'?1:-1))%rows.length;
    // These controls include modes and imports. Moving focus must never commit an action.
    rows[index].focus({preventScroll:true});
    if(parent.id==='nodeTabs')rows[index].scrollIntoView({block:'nearest',inline:'nearest'});
  });
  return {configure,play,change,star,accent,indicator,
    suspend(value){hidden=Boolean(value);visible()},
    get reduced(){return reduced}
  };
})();
