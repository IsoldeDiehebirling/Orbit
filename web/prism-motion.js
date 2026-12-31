'use strict';
// 澄境 4.0. Animations never delay a command or change its destination.
// Keep real values in the DOM, including during digit transitions.
window.PrismMotion=function({root,read,view,blocked}){
  const $=selector=>root.querySelector(selector),tabs=$('.pm-tabs');
  const ease='cubic-bezier(.17,.83,.24,1)',spring='cubic-bezier(.2,.84,.31,1.12)';
  const active=new Set(),slots=new WeakMap(),digits=new Set();
  let live=false,prior='',signal='',theme='',first=true,blurred=false,glideFrame=0;
  function allowed(){
    return !blurred&&!document.hidden&&root.dataset.visible!=='0'&&root.dataset.steady!=='1'&&
      !document.body.hasAttribute('data-prism-still');
  }
  function stop(){
    if(glideFrame)cancelAnimationFrame(glideFrame);
    glideFrame=0;
    for(const a of active)a.cancel();
    active.clear();
    // CSS fill:both would replay old traffic deltas after a minimize/restore.
    for(const digit of digits)digit.classList.remove('pc-d-up','pc-d-down');
    digits.clear();
  }
  root.addEventListener('animationend',event=>{
    if(event.animationName==='pcDigit'&&digits.delete(event.target))
      event.target.classList.remove('pc-d-up','pc-d-down');
  });
  function tween(el,frames,duration=260,easing=ease,extra={}){
    if(!el?.animate||!allowed())return;
    const last=slots.get(el);if(last)last.cancel();
    let a;
    try{a=el.animate(frames,{duration,easing,...extra})}catch{return}
    slots.set(el,a);active.add(a);
    a.oncancel=a.onfinish=()=>{active.delete(a);if(slots.get(el)===a)slots.delete(el)};
    return a;
  }
  function appear(el,y=8,duration=260,delay=0){
    tween(el,[{opacity:.24,transform:'translate3d(0,'+y+'px,0)'},{opacity:1,transform:'none'}],duration,ease,{delay,fill:'backwards'});
  }
  function indicate(from,to){
    if(!to||to===from||!allowed()||!from?.isConnected||from.parentElement!==to.parentElement||
       !to.offsetHeight||!from.offsetHeight)return;
    const dy=from.offsetTop-to.offsetTop;
    if(!dy||Math.abs(dy)>350)return;
    const glyph=to.querySelector('svg');
    tween(glyph,[{transform:'scale(.8)'},{transform:'scale(1.1)',offset:.6},{transform:'none'}],300);
    // One surface moves underneath the labels. Avoid measuring a transformed DOMRect.
    tween(to,[{transform:'translateY('+dy+'px) scale(.96,1)',opacity:.72},
      {transform:'translateY(0) scale(1.005,1.04)',opacity:1,offset:.84},{transform:'none',opacity:1}],281,ease,{pseudoElement:'::before'});
  }
  // The selected background travels independently of the button text and focus ring.
  const segment='.sm-tab,.xc-tab,.xc-time,.at-filters button,.sm-qt-range,.pa-scope';
  const chosen=':is([aria-selected=true],[aria-pressed=true])';
  root.addEventListener('click',event=>{
    const to=event.target.closest?.(segment);
    if(!to||!allowed()||to.disabled||to.matches(chosen)||matchMedia('(forced-colors: active)').matches)return;
    const from=to.parentElement.querySelector(':scope > button'+chosen);
    if(!from||!from.matches(segment))return;
    if(glideFrame)cancelAnimationFrame(glideFrame);
    glideFrame=requestAnimationFrame(()=>{
      glideFrame=0;
      if(!allowed()||!to.isConnected||!to.matches(chosen)||!to.closest('dialog[open],.pa-scopes'))return;
      // Measure both buttons after the dialog recenters. Animate within the shared track.
      const track=to.parentElement;
      if(!from.offsetWidth||!to.offsetWidth||from.offsetParent!==track||to.offsetParent!==track||
         Math.abs(from.offsetTop-to.offsetTop)>to.offsetHeight/2)return;
      // Intrinsic dialog width may change while the indicator is in flight.
      // Keep its geometry relative to the track so a shrink cannot push the
      // highlight, hit region or scrollbar beyond the last real tab.
      const extent=track.clientWidth;
      if(!extent)return;
      const frame=b=>({left:(100*b.offsetLeft/extent)+'%',top:b.offsetTop+'px',
        width:(100*Math.min(extent-b.offsetLeft,b.offsetWidth)/extent)+'%',height:b.offsetHeight+'px',borderRadius:getComputedStyle(b).borderRadius});
      const frames=[frame(from),frame(to)];
      track.classList.add('pc-glide');
      const anim=tween(track,frames,245,ease,{pseudoElement:'::before'});
      const done=()=>{if(!slots.has(track)||slots.get(track)===anim)track.classList.remove('pc-glide')};
      if(anim)anim.finished.then(done,done);else done();
    });
  },true);
  let lastPro;
  function observePro(){
  const pro=document.getElementById('ppRail');
  if(pro){
    lastPro=pro.querySelector('nav button.active');
    new MutationObserver(()=>{
      const next=pro.querySelector('nav button.active');
      if(next&&next!==lastPro&&document.body.dataset.proUi==='1')indicate(lastPro,next);
      if(next)lastPro=next;
    }).observe(pro,{attributes:true,subtree:true,attributeFilter:['class']});
  }
  }
  queueMicrotask(observePro);
  function enterCities(){
    const rail=$('.pm-cities77');
    if(rail&&!rail.hidden)appear(rail,6,285,72);
  }
  function page(prev,name){
    if(!live||!allowed())return;
    if(innerWidth>=830&&!$('.pm-window').classList.contains('pm-compact')){
      indicate(tabs.querySelector('[data-act="'+prev+'"]'),tabs.querySelector('[data-act="'+name+'"]'));
    }
    if(name==='home'){
      appear($('.pm-caption'),9);
      enterCities();
      $('.pm-stats').querySelectorAll('.pm-meter').forEach((el,i)=>appear(el,8,270,i*35));
    }else appear($('.pm-screen'),7,230);
  }
  function sync(visible,model){
    live=visible;
    const next=model?.hero||'',nextTheme=root.dataset.dark;
    if(!visible||!allowed()){
      if(active.size||glideFrame||digits.size)stop();
      prior=signal='';theme=nextTheme;return;
    }
    if(!blocked()&&view()==='home'){
      if(first&&next&&!model.loading){
        first=false;
        appear($('.pm-caption'),12,360,40);
        enterCities();
        $('.pm-stats').querySelectorAll('.pm-meter').forEach((el,i)=>appear(el,12,360,70+i*50));
      }else if(prior&&next&&prior!==next&&!model.loading){
        appear($('.pm-node strong'),7,275);
        const tag=$('.oc77-card[aria-pressed=true] .oc77-tag:not([hidden])');
        if(tag)tween(tag,[{scale:'.85',opacity:.45},{scale:'1',opacity:1}],255,spring);
        appear($('.pm-source'),4,230,38);
        tween($('.c4-badge:not([hidden])'),[{scale:'.84',opacity:.4},{scale:'1',opacity:1}],265,spring);
      }
      if(signal&&signal!==model?.status&&!model?.loading){
        tween($('.pm-indicator'),[{scale:'.68',opacity:.45},{scale:'1',opacity:1}],285,spring);
        appear($('.pm-status'),4,235);
      }
    }
    if(theme&&nextTheme!==theme){
      tween($('.pm-window-base'),[{opacity:.46},{opacity:1}],340);
      tween($('.pm-theme svg'),[{rotate:'-35deg',scale:'.75'},{rotate:'0deg',scale:'1'}],310,spring);
    }
    signal=!model?.loading&&view()==='home'&&!blocked()?model?.status:'';
    prior=!model?.loading&&view()==='home'?next:'';theme=nextTheme;
  }
  function value(el,next,unit,lastUnit){
    const text=String(next),before=el.textContent;
    if(before===text)return;
    for(const digit of el.children)digits.delete(digit);
    if(!live||!allowed()||view()!=='home'||before==='—'||text==='—'||blocked()||unit!==lastUnit||
       !/^[0-9.]{1,9}$/.test(text)||!/^[0-9.]{1,9}$/.test(before)){
      el.textContent=text;return;
    }
    const up=Number(text)>Number(before),fragment=document.createDocumentFragment();
    for(let j=0;j<text.length;j++){
      const old=before[j+before.length-text.length],digit=document.createElement('i');
      digit.textContent=text[j];
      if(old!==text[j]&&text[j]!=='.'){
        digit.className=up?'pc-d-up':'pc-d-down';
        digits.add(digit);
      }
      fragment.append(digit);
    }
    el.replaceChildren(fragment);
  }
  document.addEventListener('visibilitychange',()=>{if(document.hidden)stop()});
  window.addEventListener('blur',()=>{blurred=true;stop()});
  window.addEventListener('focus',()=>{blurred=false});
  return {sync,page,value};
};
