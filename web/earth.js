'use strict';
// The same orthographic camera drives the GPU, geographic markers and pointer picking.
class OrbitEarth{
  constructor(root,events) {
    this.root=root;this.events=events;
    this.canvas=root.querySelector('.earth-render');
    this.places=root.querySelector('.earth-places');
    this.compass=document.querySelector('#northUp svg');
    this.reduced=globalThis.matchMedia?.('(prefers-reduced-motion: reduce)')||{matches:false};
    this.cue=null;this.effects=new Set();
    this.animate=true;this.flight=null;this.paused=false;this.inertia=null;
    this.atlas=false;this.theme='midnight';this.surface='night';this.quality='balanced';
    this.aim=false;
    this.cloudOffset=0;this.lastFrame=0;this.textureTimer=0;this.retireTimer=0;this.pendingTap=0;
    this.explorer=null;this.awakeUntil=0;this.nextStep=0;this.unfocused=false;
    this.showPlaces=true;
    const priority='北京 上海 广州 成都 东京 香港 新加坡 首尔 台北 西雅图 洛杉矶 纽约 旧金山 檀香山 悉尼 奥克兰 伦敦 巴黎 开罗 孟买 圣保罗 温哥华 迪拜 莫斯科 约翰内斯堡 拉萨 墨西哥城 阿皮亚 布宜诺斯艾利斯';
    const priorityOrder=priority.split(' ');
    const rank=city=>{const i=priorityOrder.indexOf(city[0]);return i<0?100:i};
    this.towns=[...OrbitCities].sort((a,b)=>rank(a)-rank(b)).map(([name,lat,lon])=>({
      town:{name,lat,lon},vector:Geo.vector({lat,lon})
    }));
    this.townRects=[];
    this.fallback=root.querySelector('.earth-fallback');
    // The fallback must not pin a second decoded copy of the night map.
    this.fallback.removeAttribute('src');
    this.track=root.querySelector('.earth-line');
    this.mover=root.querySelector('.route-layer .mover');
    this.markers=[root.querySelector('.start-mark'),root.querySelector('.end-mark')];
    this.flat=false;this.editor=false;this.clouds=.67;
    this.manual=false;this.queued=0;this.gpu=null;this.loading=null;this.failed=false;this.lowMemory=false;
    this.contextLost=e=>{
      if(e.currentTarget!==this.canvas||this.lowMemory||this.failed)return;
      e.preventDefault();this.useFallback();
    };
    this.pointer=null;this.lastTap=null;
    this.start={lat:31.2304,lon:121.4737,name:'上海'};
    this.setRoute(this.start,null);
    this.resize();
    this.observer=new ResizeObserver(()=>this.resize());
    this.observer.observe(root);
    this.attach();
    document.addEventListener('visibilitychange',()=>document.hidden?this.stopDrawing():this.resumeDrawing());
    // An uncovered but inactive window may keep receiving live snapshots.
    // Draw their final state and retire any decorative motion until focus returns.
    window.addEventListener('blur',()=>{
      this.unfocused=true;this.root.dataset.unfocused='';
      this.endGesture();this.cancelTap();
      clearTimeout(this.textureTimer);this.textureTimer=0;
      if(this.flight||this.inertia||this.effects.size||this.duet?.trace)this.invalidate();
    });
    window.addEventListener('focus',()=>{
      if(!this.unfocused)return;
      this.unfocused=false;delete this.root.dataset.unfocused;this.lastFrame=0;this.invalidate();
    });
    this.reduced.addEventListener?.('change',()=>this.invalidate());
    // A preference can also change while a camera flight or landing is in progress.
    if(globalThis.MutationObserver&&document.documentElement){
      new MutationObserver(()=>this.invalidate()).observe(document.documentElement,
        {attributes:true,attributeFilter:['data-motion']});
    }
    this.load();
  }
  get suspended(){return this.paused||this.lowMemory||!!this.duet?.folded}
  get moving(){
    return this.animate&&!this.unfocused&&!this.reduced?.matches&&this.quality!=='eco'&&
      globalThis.document?.documentElement?.dataset?.motion!=='reduce';
  }
  clearCue(){
    this.cue=null;
    for(const effect of this.effects){
      effect.onfinish=effect.oncancel=null;
      effect.cancel();
    }
    this.effects.clear();
  }
  cueAt(point){
    this.clearCue();
    if(!this.moving||!this.root.dataset.ready||this.lowMemory||this.duet?.folded||document.hidden||this.pointer)return;
    // The standalone demo commits a choice immediately before closing its dialog.
    // Queue that single landing for the first visible frame. Ignore background data.
    if(this.paused&&!(this.editor&&document.querySelector('dialog[open]')))return;
    this.cue=point;
  }
  confirmOrigin(){
    this.cueAt('origin');
    if(this.cue&&!this.queued&&!this.paused)this.playCue();
  }
  playCue(){
    if(!this.cue||this.flight||this.inertia||this.paused)return;
    const exit=this.cue==='exit';
    this.cue=null;
    if(!this.moving||document.hidden||this.lowMemory||this.pointer)return;
    const same=this.end&&this.circle.km<=.1;
    const marker=this.markers[exit||same?1:0];
    if(marker.hidden)return;
    const play=(element,frames,options)=>{
      if(!element?.animate)return false;
      try{
        const effect=element.animate(frames,options);
        // Engines which ignore the pseudoElement option would move the pin itself.
        if(options.pseudoElement&&effect.effect?.pseudoElement!==options.pseudoElement){
          effect.cancel();return false;
        }
        this.effects.add(effect);
        effect.onfinish=effect.oncancel=()=>this.effects.delete(effect);
        return true;
      }catch{return false}
    };
    let delay=0;
    if(exit&&!same&&!this.end.estimated&&!this.markers[0].hidden&&this.mover){
      // A dash starts over at every SVG moveto. On a split antimeridian
      // or occluded path only mark the destination, never draw a second signal.
      const d=this.track.getAttribute('d');
      if(d&&!d.includes('M',1)){
        const a=this.project(this.start),b=this.project(this.end);
        const span=Math.hypot(b.x-a.x,b.y-a.y);
        if(span>32){
          const duration=Math.round(Geo.clamp(260+.34*span,280,530));
          const started=play(this.mover,[
            {strokeDashoffset:'0',strokeDasharray:'2 1100',opacity:0},
            {strokeDashoffset:'-130',strokeDasharray:'37 1100',opacity:1,offset:.13},
            {strokeDashoffset:'-825',strokeDasharray:'49 1100',opacity:1,offset:.825},
            {strokeDashoffset:'-1000',strokeDasharray:'2 1100',opacity:0}
          ],{duration,easing:'cubic-bezier(.3,.1,.35,1)'});
          if(started)delay=duration-80;
        }
      }
    }
    // Only the surrounding ring changes. The pin and its hit area stay fixed.
    play(marker.querySelector('i'),[
      {transform:'translate(-50%,-50%) scale(.54)',opacity:.96},
      {transform:'translate(-50%,-50%) scale(1.48)',opacity:0}
    ],{pseudoElement:'::after',duration:430,delay,easing:'cubic-bezier(.13,.48,.29,1)'});
  }
  cancelTap(){
    clearTimeout(this.pendingTap);this.pendingTap=0;this.lastTap=null;
  }
  setPaused(value){
    this.paused=!!value;
    if(this.paused){
      this.stopDrawing();
      this.checkOffstage();
    }
    else this.resumeDrawing();
  }
  // The professional map shares a document with the lightweight home globe.
  // A covered map must retain the last frame under a translucent dialog.
  // An absent map needs no GPU or labels except during a quick tab round trip.
  checkOffstage(){
    if(!this.paused||this.lowMemory||this.root.clientWidth&&this.root.clientHeight)return;
    if(!this.root.dataset.ready||document.body.classList.contains('compact')){
      this.retireSurface();return;
    }
    if(!this.retireTimer)this.retireTimer=setTimeout(()=>{
      this.retireTimer=0;
      if(this.paused&&(!this.root.clientWidth||!this.root.clientHeight))this.retireSurface();
    },2400);
  }
  endGesture(){
    const a=this.pointer;
    if(!a)return;
    this.pointer=null;
    for(const id of a.pair?[a.id,a.pair.id]:[a.id]){
      if(this.root.hasPointerCapture?.(id))this.root.releasePointerCapture(id);
    }
    this.root.classList.remove('dragging');
  }
  stopDrawing(){
    this.liveEarth?.stop();
    if(this.duet)this.duet.trace=0;
    this.dropWire();this.clearCue();this.focusTown(null);
    // A window can be hidden while a touch or pin drag still owns capture.
    this.endGesture();
    this.root.classList.remove('dragging','at-origin');
    this.cancelTap();this.stopFlight(true);this.lastFrame=0;
    clearTimeout(this.textureTimer);this.textureTimer=0;
    if(this.queued)cancelAnimationFrame(this.queued);
    this.queued=0;this.queuedLayer='';this.nextStep=0;
  }
  resumeDrawing(){
    if(this.lowMemory||this.paused||document.hidden)return;
    clearTimeout(this.retireTimer);this.retireTimer=0;
    this.resize();
    this.ensureTexture();
  }
  ensureTexture(){
    if(this.suspended||document.hidden)return;
    if(this.failed)this.fallback.hidden=false;
    else if(!this.gpu&&!this.loading)this.load();
    this.invalidate();
  }
  // Pausing is cheap and reversible. A longer stay in the tray also
  // retires the GPU context, without changing the projection or selection.
  setLowMemory(value){
    if(this.lowMemory===!!value)return;
    this.lowMemory=!!value;
    if(!this.lowMemory){this.resumeDrawing();return}
    this.stopDrawing();
    this.retireSurface();
  }
  retireSurface(){
    clearTimeout(this.retireTimer);this.retireTimer=0;
    this.releaseRenderer();
    delete this.root.dataset.ready;
    this.places.width=this.places.height=1;
    this.places.hidden=true;this.townRects=[];
    this.fallback.hidden=true;this.fallback.removeAttribute('src');
  }
  releaseRenderer(){
    this.dropWire();
    const task=this.loading,renderer=this.gpu||task?.renderer;
    this.loading=this.gpu=null;
    // These off-DOM decoders are one-shot. Clearing the source to the empty
    // string cancels decoding without retaining Blink's broken-image subtree.
    if(task?.image)task.image.src='';
    const old=this.canvas;
    old.removeEventListener('webglcontextlost',this.contextLost);
    old.hidden=true;old.width=old.height=1;
    if(renderer){
      renderer.dispose();
      // A fresh canvas cannot receive a delayed loss event from this context.
      if(!this.failed){
        this.canvas=old.cloneNode(false);
        old.replaceWith(this.canvas);
      }
    }
  }
  async load(){
    const task=this.loading={};
    try{
      // Finish construction of the owning UI before a possible fallback.
      await Promise.resolve();
      if(this.loading!==task)return;
      // The home screen can pause us in the very same turn as construction.
      // Delay even creating a context until the first genuine map visit.
      if(this.suspended||document.hidden){this.loading=null;return}
      this.canvas.addEventListener('webglcontextlost',this.contextLost);
      task.renderer=new EarthRenderer(this.canvas);
      for(const name of ['night','day','clouds']){
        const image=task.image=new Image();
        try{
          image.src='earth/'+name+'.jpg';
          await image.decode();
          if(this.loading!==task)return;
          task.renderer.upload(image);
        }finally{
          if(task.image&&image.getAttribute('src'))image.src='';
          task.image=null;
        }
      }
      this.gpu=task.renderer;this.loading=null;
      this.invalidate();
    }catch(e){
      // Removing an image src may reject an earlier, deliberately cancelled decode.
      if(this.loading===task)this.useFallback();
    }
  }
  useFallback(){
    if(this.failed||this.lowMemory)return;
    this.failed=true;this.flat=true;
    this.releaseRenderer();this.root.dataset.ready='flat';
    for(const key of ['grid','clouds']){
      const field=document.getElementById(key);
      field.disabled=true;field.parentElement.title='需要三维图形加速';
    }
    this.canvas.hidden=true;this.fallback.hidden=false;
    this.home(false);
    this.events.onFallback();
    this.onUnavailable?.();
  }
  sampleRoute(circle,lift=.126*Math.min(1,Math.sqrt(circle.angle/1.18))){
    return Array.from({length:161},(_,i)=>{
      const t=i/160,p=circle.at(t);
      const loc=Geo.coords(p);
      if(loc.lon===-180&&p[0]>0)loc.lon=180;
      return {loc,pos:Geo.scale(p,1+lift*Math.sin(t*Math.PI))};
    });
  }
  // The UI reparents this same element before entering or leaving the picker.
  // Only the extra route and the temporary camera are owned by OrbitDuet.
  setDuet(candidate,smooth=true){
    const entering=!this.duet;
    if(entering){
      this.duet=new OrbitDuet(this);
      this.cancelTap();this.clearCue();this.focusTown(null);this.stopFlight();
      this.endGesture();
      this.root.classList.remove('dragging','at-origin');
      this.markManual(false);this.places.hidden=true;this.townRects=[];
      this.resize(true);
    }
    const changed=this.duet.set(candidate,smooth);
    if(!smooth)this.duet.trace=0;
    if((entering||changed||!smooth&&this.flight)&&this.w&&this.h){
      if(this.explorer&&this.manual)this.invalidate('overlay');
      else this.home(smooth);
    }
  }
  leaveDuet(smooth=true){
    if(!this.duet)return;
    this.setExploration(false);
    const pendingExit=this.cue==='exit';
    this.cancelTap();this.stopFlight();this.clearCue();
    const old=this.duet;
    this.duet=null;
    old.remove();
    this.resize(true);
    if(old.folded&&this.root.clientWidth)this.ensureTexture();
    if(!this.w||!this.h)return;
    if(pendingExit&&smooth&&this.end)this.cueAt('exit');
    const view=old.restore();
    if(view){this.manual=true;this.go(view,smooth)}
    else this.home(smooth);
  }
  setRoute(from,to,reset=false,travel=false){
    const old=this.start,prev=this.end;
    this.start=from;this.end=to;
    const originChanged=!old||old.lat!==from.lat||old.lon!==from.lon;
    const exitChanged=prev?.lat!==to?.lat||prev?.lon!==to?.lon;
    const changed=originChanged||exitChanged;
    if(changed||!this.circle){
      this.circle=Geo.circle(from,to||from);
      this.curve=this.sampleRoute(this.circle);
    }
    // Most live snapshots only update metrics. Keep the existing pin nodes
    // and text in that case, including while the canvas is paused.
    const fromName=String(from.name||''),toName=String(to?.name||'');
    const fromLabel=this.markers[0].dataset.name!==fromName;
    const toLabel=this.markers[1].dataset.name!==toName;
    if(fromLabel){
      this.markers[0].dataset.name=fromName;
      this.markers[0].querySelector('span').textContent=fromName||'我的起点';
    }
    if(toLabel){
      this.markers[1].dataset.name=toName;
      this.markers[1].querySelector('span').textContent=toName||'出口';
    }
    this.root.classList.toggle('estimated',!!to?.estimated);
    this.root.classList.toggle('empty-exit',!to);
    if(!this.w)return;
    if(exitChanged||!!prev?.estimated!==!!to?.estimated){
      if(to)this.cueAt('exit');else this.clearCue();
    }else if(originChanged){
      if(this.editor&&!document.activeElement?.matches?.('input[type="number"]'))this.cueAt('origin');
      else this.clearCue();
    }
    const keepView=this.manual&&(this.explorer||(!originChanged&&this.liveEarth?.framing));
    if((reset&&!keepView)||(!this.manual&&changed))this.home(travel||!!prev&&!!to&&changed);
    else if(changed||this.cue)this.invalidate('overlay');
    else if(fromLabel||toLabel)this.overlay();
  }
  resize(preserve=false){
    if(this.lowMemory)return;
    const w=this.root.clientWidth,h=this.root.clientHeight;
    // A collapsed comparison on narrow windows has no visible pixels.
    // Keep the current lens and route but stop both RAF and the texture timer.
    if(w<1||h<1){
      if(this.duet&&!this.duet.folded){this.duet.folded=true;this.stopDrawing()}
      if(this.paused)this.checkOffstage();
      return;
    }
    if(this.duet?.folded){this.duet.folded=false;this.duet.labelsKey='';this.ensureTexture()}
    const scale=Math.min(window.devicePixelRatio||1,this.quality==='eco'?1:this.quality==='high'?2.5:1.6,
      Math.sqrt((this.quality==='eco'?1800000:this.quality==='high'?8000000:4400000)/(w*h)));
    const lastW=this.w,lastH=this.h;
    // The logical size can stay unchanged while the backing store was released.
    let allocated=false;
    if(!this.failed&&(!this.paused||this.gpu||this.loading)){
      const width=Math.round(w*scale),height=Math.round(h*scale);
      allocated=this.canvas.width!==width||this.canvas.height!==height;
      if(this.canvas.width!==width)this.canvas.width=width;
      if(this.canvas.height!==height)this.canvas.height=height;
    }
    if(lastW===w&&lastH===h&&this.scale===scale){
      if(allocated)this.invalidate();
      return;
    }
    this.stopFlight(true);
    this.w=w;this.h=h;this.scale=scale;
    if((!this.manual&&!preserve)||!this.view||!lastW)this.home(false);
    else{
      // A restored editor can receive the final host bounds after its first
      // layout. Preserve the point under the crosshair across that resize.
      this.resizeLens(this.view,lastW,lastH,(this.explorer||this.editor)&&this.manual);
      this.invalidate();
    }
  }
  resizeLens(view,lastW,lastH,fixed){
    const {w,h}=this;
    if(fixed){
      // Responsive panes can open and close repeatedly. A projection-relative
      // zoom keeps the centre point stable through aspect ratio flips, even
      // if the window changed size while this lens was bookmarked.
      const k=this.flat?Geo.mapRect(w,h).r/Geo.mapRect(lastW,lastH).r:Math.min(w,h)/Math.min(lastW,lastH);
      view.cx=w*.5+(view.cx-lastW*.5)*k;
      view.cy=h*.5+(view.cy-lastH*.5)*k;
      view.r*=k;
    }else{
      view.cx*=w/lastW;view.cy*=h/lastH;view.r*=Math.min(w/lastW,h/lastH);
    }
  }
  stopFlight(finish=false){
    this.inertia=null;
    if(!this.flight)return;
    if(finish)this.view=this.flight.dest;
    this.flight=null;delete this.root.dataset.flying;
  }
  go(dest,smooth=true){
    this.stopFlight();
    if(smooth&&this.moving&&this.view&&!this.suspended&&
        !!this.view.front===!!dest.front&&!document.hidden&&this.root.dataset.ready){
      const d=this.flat?0:Math.acos(Geo.clamp(Geo.dot(this.view.front,dest.front),-1,1));
      const roll=this.flat?0:Math.acos(Geo.clamp(Geo.dot(this.view.up,dest.up),-1,1));
      const length=Math.hypot(this.view.cx-dest.cx,this.view.cy-dest.cy,this.view.r-dest.r);
      if(Math.max(d,roll)>.002||length>.5){
        const at=this.duet?OrbitDuet.travel(this.view,dest,this.w,this.h,this.curve,!!this.explorer):Geo.between(this.view,dest);
        const angle=Math.max(d,roll);
        const ms=this.explorer?Geo.clamp(285+angle*235+130*(1-Math.exp(-length/310)),285,1040):
          Geo.clamp(265+angle*145+length*.075,270,720);
        this.flight={dest,at,start:performance.now(),ms};
        this.root.dataset.flying='true';
      }
    }
    if(!this.flight)this.view=dest;
    this.invalidate();
  }
  // Preserve a manually framed globe while a temporary offline route is shown.
  bookmark(){
    if(!this.manual||!this.view||!this.w||!this.h||!this.start)return null;
    return {view:{...this.view},flat:this.flat,w:this.w,h:this.h,lat:this.start.lat,lon:this.start.lon};
  }
  restoreBookmark(mark){
    if(!mark||mark.flat!==this.flat||this.editor||this.atlas||!this.w||!this.h||
       mark.lat!==this.start?.lat||mark.lon!==this.start?.lon)return;
    const view={...mark.view};
    this.resizeLens(view,mark.w,mark.h,this.explorer);
    this.markManual(true);this.go(view);
  }
  // Keep only the projection. The old destination/route belongs to the live
  // session and is deliberately absent from a sleeping editor.
  editorLens(){
    if(!this.editor||this.explorer||this.duet||this.pointer||this.flight||this.inertia||this.pendingTap)return null;
    const {w,h,flat,manual,view}=this;
    if(!view)return null;
    const {cx,cy,r,front,up,right}=view;
    return {w,h,flat,manual,view:flat?{cx,cy,r}:{cx,cy,r,front,up,right}};
  }
  static validEditorLens(mark){
    if(!mark?.view||typeof mark.flat!=='boolean'||typeof mark.manual!=='boolean')return false;
    const {cx,cy,r,front,up,right}=mark.view;
    if(![cx,cy,r,mark.w,mark.h].every(n=>Number.isFinite(n)&&Math.abs(n)<1e8)||
       r<=0||mark.w<1||mark.h<1)return false;
    if(mark.flat)return !front&&!up&&!right;
    return [front,up,right].every(v=>Array.isArray(v)&&v.length===3&&v.every(Number.isFinite)&&
      Math.abs(Geo.norm(v)-1)<1e-5)&&Geo.dot(Geo.cross(front,right),up)>.99999;
  }
  resumeEditorLens(mark){
    if(!this.editor||this.flat!==mark.flat||!this.w||!this.h||(!mark.manual&&!this.aim))return;
    const view={...mark.view};
    this.resizeLens(view,mark.w,mark.h,true);
    this.markManual(true);this.go(view,false);
  }
  // Lend camera control to a comparison pane. It can inspect positions only.
  // The editor's pick, drag-origin and location callbacks stay disconnected.
  setExploration(enabled,onManualChange){
    const root=this.root;
    if(enabled){
      if(!this.explorer){
        this.explorer={tab:root.getAttribute('tabindex'),aria:root.getAttribute('aria-label')};
        this.cancelTap();this.endGesture();
        root.dataset.explore='';
        root.tabIndex=0;
        root.setAttribute('aria-label','节点地图，拖动旋转，滚轮或双指缩放。方向键移动，加减键缩放，双击空白或按 Home 恢复跟随');
        root.toggleAttribute('data-manual',this.manual);
      }
      this.explorer.notify=typeof onManualChange==='function'?onManualChange:null;
    }else if(this.explorer){
      this.cancelTap();this.endGesture();this.stopFlight();
      for(const [key,value] of [['tabindex',this.explorer.tab],['aria-label',this.explorer.aria]]){
        if(value===null)root.removeAttribute(key);else root.setAttribute(key,value);
      }
      delete root.dataset.explore;delete root.dataset.manual;
      this.explorer=null;this.manual=false;
    }
  }
  markManual(value){
    if(this.explorer)this.explorer.region=false;
    if(value===this.manual)return;
    this.manual=value;
    if(!this.explorer)return;
    this.root.toggleAttribute('data-manual',value);
    this.explorer.notify?.(value);
  }
  resumeFollow(smooth=true){
    if(!this.explorer||!this.duet)return false;
    this.home(smooth);
    return true;
  }
  focusRegion(point,smooth=true){
    if(!this.explorer||!this.duet||!this.w||!this.h||!Geo.valid(point))return false;
    this.cancelTap();this.endGesture();this.clearCue();
    this.framePoint(point,smooth);
    this.explorer.region=true;
    return true;
  }
  showWorld(smooth=true){
    if(!this.explorer||!this.duet||!this.w||!this.h||!this.view)return false;
    this.cancelTap();this.endGesture();this.clearCue();
    const cx=this.w*.5,cy=this.h*.5;
    const pose=this.flat?{...Geo.mapRect(this.w,this.h),cy}:
      {...Geo.viewAt(this.pick(cx,cy)||Geo.coords(this.view.front)),cx,cy,r:Math.min(this.w,this.h)*.434};
    this.markManual(true);
    this.go(pose,smooth);
    return true;
  }
  home(smooth=true){
    if(this.explorer){this.cancelTap();this.endGesture()}
    this.markManual(false);
    if(this.duet){this.go(this.duet.view(),smooth);return}
    const circle=this.liveEarth?.autoCircle||this.circle;
    const v=this.flat?Geo.mapRect(this.w,this.h):Geo.fit(circle,this.w,this.h,this.editor||this.atlas);
    if(this.atlas&&!this.editor){
      if(this.flat){v.r=Math.min(this.w*.454,this.h*.72);v.cy=this.h*.49}
      else{
        v.r=Math.min(this.w*.401,this.h*.404);v.cy=this.h*.488;
        if(this.directory)v.cx=Math.min(this.w-v.r-68,Math.max(v.cx,284+v.r));
      }
    }else if(this.flat&&!this.editor){
      v.r=Math.min(this.w*.32,this.h*.91);v.cx=this.w*.66;
    }
    this.go(v,smooth);
  }
  northUp(){
    if(this.flat)return;
    const cx=this.w*.5,cy=this.h*.5;
    const p=this.pick(cx,cy)||Geo.coords(this.view.front);
    this.markManual(true);
    this.go({...Geo.viewAt(p),cx,cy,r:this.view.r});
  }
  mode(editor,flat){
    this.clearCue();this.focusTown(null);
    this.cancelTap();
    this.stopFlight(true);
    this.editor=editor;
    this.flat=!!flat||this.failed;
    this.root.classList.toggle('is-flat',this.flat);
    this.markManual(false);this.places.hidden=!editor;this.resize();this.home(false);
  }
  framePoint(point,smooth=true){
    this.markManual(true);
    if(this.flat){
      const r=Geo.mapRect(this.w,this.h).r*2.4;
      this.go({cx:this.w*.5-r*point.lon/180,cy:this.h*.5+r*point.lat/180,r},smooth);
      return;
    }
    const r=Math.min(this.w,this.h)*.84;
    this.go({...Geo.viewAt(point),cx:this.w/2,cy:this.h/2,r},smooth);
  }
  aimAt(point){
    if(!point||!this.view)return;
    this.markManual(true);
    const cx=this.w*.5,cy=this.h*.5,r=this.view.r;
    if(this.flat)this.go({cx:cx-r*point.lon/180,cy:cy+r*point.lat/180,r});
    else this.go({...Geo.viewAt(point),cx,cy,r});
  }
  aimPoint(){return this.view?this.pick(this.w*.5,this.h*.5):null}
  glide(time){
    const a=this.inertia;
    if(!a||!this.moving||this.pointer){this.inertia=null;return}
    const dt=Geo.clamp(time-a.last,0,38);a.last=time;
    const tau=this.explorer?86:150;
    const decay=Math.exp(-dt/tau),step=tau*(1-decay),dx=a.x*step,dy=a.y*step;
    a.x*=decay;a.y*=decay;
    if(this.flat){
      this.view.cx+=dx;this.view.cy+=dy;this.limit();
    }else if(this.explorer){
      // Continue the arcball tangent at the release point, including rolls
      // near the horizon. Restarting at the centre would change the spin axis.
      this.view=Geo.drag(this.view,a.px,a.py,a.px+dx,a.py+dy);
      a.px+=dx;a.py+=dy;
    }else{
      const {cx,cy}=this.view;
      this.view=Geo.drag(this.view,cx,cy,cx+dx,cy+dy);
    }
    if(Math.hypot(a.x,a.y)<.018||time-a.start>(this.explorer?400:680))this.inertia=null;
    else this.invalidate();
  }
  deferStep(time){
    // Pace ongoing movement against the refresh clock. Carry the fractional
    // frame forward, so a 144 Hz display approaches 60 fps instead of 48.
    if(!this.explorer||!this.root.dataset.ready||this.unfocused||
       !(this.flight||this.inertia||this.pointer?.moved||this.duet?.trace)){
      this.nextStep=0;
      return false;
    }
    const step=1000/60,delta=time-this.nextStep;
    if(delta<-.8&&delta>=-step-1)return true;
    this.nextStep=(Math.abs(delta)<step?this.nextStep:time)+step;
    return false;
  }
  invalidate(layer='scene'){
    // Coalesce to the most expensive requested update. With a fixed camera
    // an SVG trace must never redraw a full-resolution WebGL texture or
    // measure all the captions again. Movement and restore always win.
    if(this.flight||this.inertia||!this.duet||!this.root.dataset.ready)layer='scene';
    if(layer==='scene'){clearTimeout(this.textureTimer);this.textureTimer=0}
    if(!this.moving){this.stopFlight(true);this.clearCue()}
    if(this.suspended||document.hidden){this.stopFlight(true);this.lastFrame=0;return}
    if(this.queued){
      if(layer==='scene'||this.queuedLayer==='trace')this.queuedLayer=layer;
      return;
    }
    this.queuedLayer=layer;
    const tick=time=>{
      if(!this.suspended&&!document.hidden&&this.deferStep(time)){
        this.queued=requestAnimationFrame(tick);return;
      }
      const work=this.queuedLayer;
      this.queued=0;this.queuedLayer='';
      if(this.suspended||document.hidden){this.stopFlight(true);this.lastFrame=0;return}
      if(!this.w||!this.h)return;
      if(work==='trace'&&this.duet){this.duet.drawTrack();return}
      if(work==='overlay'){this.overlay();return}
      if(this.flight){
        const t=Geo.clamp((time-this.flight.start)/this.flight.ms,0,1);
        if(t>=1||!this.moving)this.stopFlight(true);
        else{this.view=this.flight.at(t*t*(3-2*t));this.invalidate()}
      }else if(this.inertia)this.glide(time);
      this.draw();
    };
    this.queued=requestAnimationFrame(tick);
  }
  // Use the same camera during decode and after the first textured frame.
  // Keep no thumbnail, extra canvas, polling loop or animation in the tray.
  dropWire(){
    const layer=this.wire;
    if(!layer)return;
    this.wire=null;
    if(layer.fade){
      layer.fade.onfinish=layer.fade.oncancel=null;
      layer.fade.cancel();
    }
    layer.element.remove();this.root.removeAttribute('aria-busy');
  }
  finishWire(){
    const layer=this.wire;
    if(!layer)return;
    this.root.removeAttribute('aria-busy');
    if(!this.shownOnce||!this.moving||this.pointer||!layer.element.animate||performance.now()-layer.at<85){
      this.dropWire();return;
    }
    try{
      const a=layer.fade=layer.element.animate([{opacity:.56},{opacity:0}],
        {duration:155,easing:'cubic-bezier(.22,.68,.28,1)',fill:'forwards'});
      a.onfinish=a.oncancel=()=>{if(this.wire===layer)this.dropWire()};
    }catch{this.dropWire()}
  }
  drawWire(){
    if(this.flat||this.failed||!this.view||!this.loading||this.suspended||document.hidden||this.root.dataset.ready)return;
    const v=this.view;
    if(!v.front||!(v.r>0))return;
    const ns='http://www.w3.org/2000/svg';
    let layer=this.wire;
    if(!layer){
      const element=document.createElementNS(ns,'svg');
      element.setAttribute('aria-hidden','true');element.setAttribute('class','earth-wire');
      element.setAttribute('width','100%');element.setAttribute('height','100%');
      const grid=document.createElementNS(ns,'path'),rim=document.createElementNS(ns,'circle');
      element.append(grid,rim);this.canvas.after(element);
      this.root.setAttribute('aria-busy','true');
      layer=this.wire={element,grid,rim,at:performance.now()};
    }
    const key=[v.cx,v.cy,v.r,...v.right,...v.up].join(',');
    if(layer.key===key)return;
    layer.key=key;
    const {element,grid,rim}=layer;
    for(const [name,n] of [['cx',v.cx],['cy',v.cy],['r',v.r]]){
      rim.setAttribute(name,n);element.style.setProperty('--'+name,n+'px');
    }
    // Sample only the visible hemisphere. No archived location or stale
    // route is painted into this temporary wireframe.
    let d='';
    const arc=(start,end,lat,lon)=>{
      let pen=false;
      for(let a=start;a<=end;a+=3){
        const p=this.project({lat:lat??a,lon:lon??a});
        if(!p.visible){pen=false;continue}
        d+=(pen?'L':'M')+p.x.toFixed(1)+' '+p.y.toFixed(1);pen=true;
      }
    };
    for(let lon=-180;lon<180;lon+=20)arc(-90,90,null,lon);
    for(let lat=-80;lat<=80;lat+=20)arc(-180,180,lat,null);
    grid.setAttribute('d',d);
  }
  paintTexture(){
    clearTimeout(this.textureTimer);this.textureTimer=0;
    if(!this.gpu||this.suspended||document.hidden||!this.view||
       this.canvas.width<=1||this.canvas.height<=1)return;
    const time=performance.now();
    const motion=this.moving&&!!this.clouds&&this.surface!=='network'&&this.surface!=='clean';
    if(this.lastFrame&&motion)this.cloudOffset=(this.cloudOffset+Math.min(2000,time-this.lastFrame)*.00016)%360;
    this.lastFrame=time;
    try{
      this.gpu.draw(this.view,this.flat,this.clouds,this.scale,this.terrain,this.editor&&this.grid,{
        surface:this.surface,theme:this.theme,quality:this.quality,utc:Date.now(),motion,cloudOffset:this.cloudOffset,
        prismLight:this.root.parentElement?.id==='sky'&&document.body?.dataset?.proUi==='1'&&document.body.dataset.prismTheme==='light'
      });
    }catch{this.useFallback();return}
    if(!this.root.dataset.ready){
      if(this.gpu.gl.isContextLost()){this.useFallback();return}
      this.canvas.hidden=false;this.root.dataset.ready='globe';this.finishWire();this.shownOnce=true;
    }
    // The sun is updated even with animation disabled. Avoid reprojecting
    // labels and routes during a texture-only refresh.
    // A short cloud drift settles after interaction. A static night globe
    // requires no idle GPU wakeups, and a hidden or blurred window has no clock.
    const delay=this.unfocused?0:motion&&time<this.awakeUntil?
      (this.quality==='high'?180:610):this.surface==='solar'?30000:0;
    if(delay&&this.queuedLayer!=='scene')this.textureTimer=setTimeout(()=>this.paintTexture(),delay);
  }
  draw(){
    if(this.suspended)return;
    this.awakeUntil=performance.now()+4200;
    if(this.wire&&(this.flat||this.wire.fade&&(!this.moving||this.pointer||this.flight)))this.dropWire();
    if(!this.gpu&&!this.failed)this.drawWire();
    this.paintTexture();
    if(this.failed){
      const {cx,cy,r}=this.view;
      const src=this.terrain?'earth/day.jpg':'earth/night.jpg';
      if(this.fallback.getAttribute('src')!==src)this.fallback.src=src;
      Object.assign(this.fallback.style,{left:(cx-r)+'px',top:(cy-r/2)+'px',width:r*2+'px',height:r+'px'});
      if(!this.root.dataset.ready)this.root.dataset.ready='flat';
    }
    this.overlay();
  }
  project(point){
    return this.flat?Geo.projectFlat(point,this.view):Geo.project(Geo.vector(point),this.view);
  }
  pick(x,y){
    return this.flat?Geo.pickFlat(x,y,this.view):Geo.pick(x,y,this.view);
  }
  routePath(curve,progress=1){
    let d='',last;
    const count=1+Math.round((curve.length-1)*progress);
    for(let i=0;i<count;i++){
      const pt=curve[i];
      const p=this.flat?Geo.projectFlat(pt.loc,this.view):Geo.project(pt.pos,this.view);
      if(!p.visible){last=null;continue}
      if(this.flat&&last&&Math.abs(last.x-p.x)>this.view.r){
        // Split at ±180°, joining both edges instead of crossing the entire map.
        const x1=this.view.cx+(last.x>p.x?1:-1)*this.view.r;
        const x2=this.view.cx*2-x1;
        const ratio=(x1-last.x)/(p.x+2*(x1-this.view.cx)-last.x);
        const y=last.y+(p.y-last.y)*(Number.isFinite(ratio)?ratio:.5);
        d+='L'+x1.toFixed(2)+','+y.toFixed(2)+'M'+x2.toFixed(2)+','+y.toFixed(2);
      }
      d+=(last?'L':'M')+p.x.toFixed(2)+','+p.y.toFixed(2);
      last=p;
    }
    return d;
  }
  overlay(){
    if(!this.view||this.suspended)return;
    this.focusTown(null);
    if(this.editor&&!this.flat&&this.compass){
      const angle=Math.atan2(this.view.right[1],this.view.up[1])*Geo.RAD;
      this.compass.style.transform='rotate('+angle.toFixed(2)+'deg)';
    }
    const points=[this.project(this.start),this.end?this.project(this.end):null];
    const d=this.end&&this.circle.km>0.1?this.routePath(this.curve):'';
    if(this.track.getAttribute('d')!==d)this.track.setAttribute('d',d);
    const both=points[0]&&points[1]&&points[0].visible&&points[1].visible;
    const close=both&&Math.abs(points[0].x-points[1].x)<140&&Math.abs(points[0].y-points[1].y)<64;
    points.forEach((p,i)=>{
      const el=this.markers[i];
      const visible=p&&p.visible&&p.x>0&&p.x<this.w&&p.y>0&&p.y<this.h;
      el.hidden=!visible;
      if(!visible)return;
      el.style.transform='translate3d('+p.x.toFixed(2)+'px,'+p.y.toFixed(2)+'px,0)';
      el.classList.toggle('above',p.y>this.h-56||(close&&i===0&&p.y>48));
      el.classList.toggle('label-left',p.x>this.w-80);
      el.classList.toggle('label-right',p.x<80);
    });
    this.root.classList.toggle('same-point',!!both&&this.circle.km<=.1);
    this.playCue();
    if(this.duet)this.duet.draw(points);
    else{
      this.drawPlaces(points);
      if(this.editor&&this.aim)this.events.onAim?.(this.aimPoint());
      this.onProject?.(points);
    }
    this.afterOverlay?.();
    this.liveEarth?.project();
  }
  drawPlaces(pins){
    this.townRects=[];
    this.places.hidden=!this.editor||!this.showPlaces;
    if(this.places.hidden)return;
    const canvas=this.places;
    const width=Math.round(this.w*this.scale),height=Math.round(this.h*this.scale);
    if(canvas.width!==width||canvas.height!==height){
      canvas.width=width;canvas.height=height;
    }
    const ctx=canvas.getContext('2d');
    ctx.setTransform(this.scale,0,0,this.scale,0,0);ctx.clearRect(0,0,this.w,this.h);
    ctx.font='12px "Microsoft YaHei UI", sans-serif';ctx.textBaseline='middle';
    ctx.lineJoin='round';ctx.lineWidth=3;
    const occupied=pins.filter(p=>p&&p.visible).map(p=>[p.x-72,p.y-39,p.x+72,p.y+55]);
    if(this.aim)occupied.push([this.w*.5-26,this.h*.5-26,this.w*.5+26,this.h*.5+26]);
    const v=this.view;
    const budget=Math.min(42,Math.max(12,Math.floor(this.w*this.h/25500)));
    for(const {town,vector} of this.towns){
      const p=this.flat?Geo.projectFlat(town,this.view):Geo.project(vector,this.view);
      if(!p.visible||p.z<.20||p.x<14||p.x>this.w-40||p.y<66||p.y>this.h-50)continue;
      if(p.y>this.h-106&&Math.abs(p.x-this.w*.5)<(this.aim?240:96))continue;
      if(!this.flat&&Math.hypot(p.x-v.cx,p.y-v.cy)>v.r*.971)continue;
      if(p.x>this.w-105&&Math.abs(p.y-this.h/2)<85)continue;
      const w=town.name.length*12+11;
      if(p.x+w>=this.w-8)continue;
      const x=p.x,y=p.y;
      if(occupied.some(([a,b,c,d])=>x+w+11>a&&x-12<c&&y+15>b&&y-15<d))continue;
      occupied.push([x-8,y-14,x+w+9,y+14]);
      this.townRects.push({x,y,w,town});
      ctx.beginPath();ctx.arc(x,y,2,0,2*Math.PI);
      ctx.strokeStyle='rgba(2,12,24,.82)';ctx.stroke();ctx.fillStyle='#cbe7fc';ctx.fill();
      ctx.strokeText(town.name,x+6,y);ctx.fillStyle='#d1e6f6';ctx.fillText(town.name,x+6,y);
      if(occupied.length>=budget)break;
    }
  }
  townAt(p){
    if(!this.editor||!this.showPlaces)return null;
    return this.townRects.find(({x,y,w})=>p.x>=x-4&&p.x<=x+w&&Math.abs(p.y-y)<=8)?.town;
  }
  focusTown(town){
    if(this.focusedTown===town)return;
    this.focusedTown=town;
    this.root.classList.toggle('at-city',!!town);
    if(!town){if(this.townFocus)this.townFocus.hidden=true;return}
    if(!this.townFocus){
      this.townFocus=document.createElement('i');
      this.townFocus.className='earth-town-focus';
      this.townFocus.setAttribute('aria-hidden','true');
      this.root.append(this.townFocus);
    }
    // Labels' hit rectangles include text. Mark the actual point the click will use.
    const {x,y}=this.project(town);
    this.townFocus.style.transform='translate3d('+x+'px,'+y+'px,0) translate(-50%,-50%)';
    this.townFocus.hidden=false;
  }
  nearest(point,km){
    const unit=Geo.vector(point);
    let best=null,limit=Math.cos(km/6371.0088);
    for(const {town,vector} of this.towns){
      const dot=Geo.dot(unit,vector);
      if(dot>limit){best=town;limit=dot}
    }
    return best;
  }
  atOrigin(p){
    if(!this.editor||this.aim||this.markers[0].hidden)return false;
    const a=this.project(this.start);
    return a.visible&&Math.hypot(p.x-a.x,p.y-a.y)<=16;
  }
  position(e){
    const b=this.root.getBoundingClientRect();return {x:e.clientX-b.left,y:e.clientY-b.top};
  }
  zoom(amount,x=this.w*.5,y=this.h*.5,tx=x,ty=y){
    this.stopFlight();
    const v=this.view;
    const base=this.flat?Geo.mapRect(this.w,this.h).r:Math.min(this.w,this.h)*.43;
    const r=Geo.clamp(v.r*amount,base*.74,base*(this.flat?14:15));
    v.cx=tx+(v.cx-x)*r/v.r;v.cy=ty+(v.cy-y)*r/v.r;v.r=r;
    this.limit();this.markManual(true);this.invalidate();
  }
  limit(){
    const v=this.view;
    const edge=this.flat?v.r*.5:v.r;
    const limit=this.flat&&(this.explorer||this.aim)?1:.93;
    v.cx=Geo.clamp(v.cx,this.w*.5-v.r*limit,this.w*.5+v.r*limit);
    v.cy=Geo.clamp(v.cy,this.h*.5-edge*limit,this.h*.5+edge*limit);
  }
  attach(){
    const root=this.root;
    const locked=()=>this.suspended||document.hidden||!this.view||this.duet&&!this.explorer;
    const control=e=>e.target.closest('button,[role=button],a,input,select,textarea,.duet-tag,.duet-mark,.pin');
    root.addEventListener('contextmenu',e=>e.preventDefault());
    root.addEventListener('pointerdown',e=>{
      if(locked()||e.button!==0||(this.explorer?control(e):e.target.closest('button')))return;
      if(this.pointer){
        const a=this.pointer;
        if(!this.explorer||a.pair||!a.touch||e.pointerType!=='touch'||e.pointerId===a.id)return;
        this.cancelTap();this.stopFlight();
        root.setPointerCapture(e.pointerId);
        a.pair={...this.position(e),id:e.pointerId};
        a.moved=true;a.vx=a.vy=0;
        root.classList.add('dragging');
        return;
      }
      this.clearCue();this.focusTown(null);
      // A click in open space should not strand a half-finished camera.
      if(!this.explorer)this.stopFlight();else this.inertia=null;
      const p=this.position(e);
      root.setPointerCapture(e.pointerId);
      this.pointer={...p,ox:p.x,oy:p.y,id:e.pointerId,moved:false,touch:e.pointerType==='touch',
        origin:!this.explorer&&this.atOrigin(p),
        livePath:this.liveEarth?.press(e),
        stamp:e.timeStamp,vx:0,vy:0};
    });
    root.addEventListener('pointermove',e=>{
      if(locked()||(this.explorer&&!this.pointer))return;
      const p=this.position(e),a=this.pointer;
      if(!a){
        root.classList.toggle('at-origin',this.atOrigin(p));
        if(this.liveEarth?.hover(e,p)){this.focusTown(null);return}
        const town=this.townAt(p);
        this.focusTown(town);
        this.events.onHover(town||this.pick(p.x,p.y));return;
      }
      if(a.pair){
        const b=a.pair;
        if(e.pointerId!==a.id&&e.pointerId!==b.id)return;
        // Anchor the point under the previous midpoint to the new midpoint.
        // Moving both fingertips together pans without a separate gesture mode.
        const x=(a.x+b.x)/2,y=(a.y+b.y)/2,d=Math.max(10,Math.hypot(a.x-b.x,a.y-b.y));
        Object.assign(e.pointerId===a.id?a:b,p);
        const span=Math.max(10,Math.hypot(a.x-b.x,a.y-b.y));
        this.zoom(span/d,x,y,(a.x+b.x)/2,(a.y+b.y)/2);
        return;
      }
      if(e.pointerId!==a.id)return;
      if(!a.moved&&Math.hypot(p.x-a.ox,p.y-a.oy)<5)return;
      if(!a.moved){this.cancelTap();this.stopFlight()}
      a.moved=true;root.classList.add('dragging');
      if(a.origin){
        const picked=this.pick(p.x,p.y);
        if(picked){this.events.onMoveOrigin(picked,!a.movedPin);a.movedPin=true}
        this.events.onHover(picked);return;
      }
      if(this.flat){
        this.view.cx+=p.x-a.x;this.view.cy+=p.y-a.y;this.limit();
      }else{
        this.view=Geo.drag(this.view,a.x,a.y,p.x,p.y);
      }
      const elapsed=Math.max(8,e.timeStamp-a.stamp);
      a.vx=.42*a.vx+.58*(p.x-a.x)/elapsed;a.vy=.42*a.vy+.58*(p.y-a.y)/elapsed;
      this.markManual(true);a.x=p.x;a.y=p.y;a.stamp=e.timeStamp;
      this.invalidate();
      if(!this.explorer)this.events.onHover(this.pick(p.x,p.y));
    });
    root.addEventListener('pointerleave',()=>{
      this.liveEarth?.unhover();
      if(this.duet||this.explorer)return;
      root.classList.remove('at-origin');this.focusTown(null);this.events.onHover(null);
    });
    const release=e=>{
      if(e&&e.pointerId!==this.pointer?.id&&e.pointerId!==this.pointer?.pair?.id)return;
      this.endGesture();
    };
    root.addEventListener('pointerup',e=>{
      const a=this.pointer;if(!a||(e.pointerId!==a.id&&e.pointerId!==a.pair?.id))return;
      if(a.pair){
        if(e.pointerId===a.id)Object.assign(a,a.pair);
        a.pair=null;a.stamp=e.timeStamp;a.vx=a.vy=0;
        return;
      }
      const p=this.position(e);release();
      if(a.origin){
        const picked=this.pick(p.x,p.y);
        if(a.moved&&picked)this.events.onMoveOrigin(picked,!a.movedPin);
        if(a.moved&&(picked||a.movedPin))this.confirmOrigin();
        return;
      }
      if(a.moved&&(!this.aim||this.explorer)&&this.moving&&e.timeStamp-a.stamp<72&&Math.hypot(a.vx,a.vy)>.15){
        const {cx,cy,r}=this.view;
        const depth=this.explorer&&!this.flat?Math.sqrt(Math.max(.04,1-((a.x-cx)**2+(a.y-cy)**2)/(r*r))):1;
        const speed=this.explorer?Geo.clamp(r/360,.2,.85)*depth:1.25;
        const start=performance.now(),k=Math.min(1,speed/Math.hypot(a.vx,a.vy));
        this.inertia={start,last:start,x:a.vx*k,y:a.vy*k,px:a.x,py:a.y};this.invalidate();
      }
      if(!a.moved&&Math.hypot(p.x-a.ox,p.y-a.oy)<5){
        if(a.livePath){this.cancelTap();this.liveEarth?.choose(a.livePath);return}
        if(this.explorer){
          // An explicitly armed session picker owns taps until its caller
          // confirms or cancels. It never invokes the saved origin editor.
          if(this.explorer.pick){
            this.cancelTap();
            this.explorer.pick(this.pick(p.x,p.y));
            return;
          }
          if(a.touch){
            if(this.lastTap&&Math.hypot(p.x-this.lastTap.x,p.y-this.lastTap.y)<22)this.resumeFollow();
            else{
              this.cancelTap();this.lastTap=p;
              this.pendingTap=setTimeout(()=>this.cancelTap(),320);
            }
          }
          return;
        }
        const town=this.townAt(p);
        if(this.editor&&this.aim){
          const point=town||this.pick(p.x,p.y);
          if(point)this.aimAt(point);else this.events.onMiss();
          return;
        }
        if(town){this.manual=true;this.events.onTown({...town});return}
        const point=this.pick(p.x,p.y);
        if(this.editor){
          if(point)this.events.onPick(point);else this.events.onMiss();
        }else if(this.lastTap&&Math.hypot(p.x-this.lastTap.x,p.y-this.lastTap.y)<12){
          this.cancelTap();this.onDouble?.();
        }else{
          this.cancelTap();this.lastTap=p;
          this.pendingTap=setTimeout(()=>{
            this.cancelTap();
            if(this.paused||this.editor||document.querySelector('dialog[open]'))return;
            if(point)this.events.onPick(point);else this.events.onMiss();
          },290);
        }
      }
    });
    root.addEventListener('lostpointercapture',release);
    root.addEventListener('pointercancel',release);
    root.addEventListener('dblclick',e=>{
      if(this.explorer&&!this.explorer.pick&&!locked()&&!control(e)&&e.button===0){
        e.preventDefault();this.resumeFollow();
      }
    });
    root.addEventListener('wheel',e=>{
      if(locked()||!e.deltaY||this.explorer&&control(e))return;
      e.preventDefault();const p=this.position(e);
      const delta=e.deltaY*(e.deltaMode===1?16:e.deltaMode===2?this.h:1);
      const amount=Math.exp(-Geo.clamp(delta,-180,180)*.0019);
      if(this.aim&&!this.explorer)this.zoom(amount);else this.zoom(amount,p.x,p.y);
    },{passive:false});
    root.addEventListener('keydown',e=>{
      if(locked()||e.target!==root||e.isComposing||e.keyCode===229||e.defaultPrevented||e.altKey||e.metaKey||e.ctrlKey)return;
      const change={ArrowUp:[0,.09],ArrowDown:[0,-.09],ArrowLeft:[-.09,0],ArrowRight:[.09,0]}[e.key];
      if(change){
        e.preventDefault();
        this.stopFlight();
        // One CSS pixel at the current zoom, in either projection.
        if(this.aim&&!this.explorer&&e.shiftKey){
          for(let i=0;i<2;i++)change[i]=Math.sign(change[i])/Math.max(1,this.view.r);
        }
        if(this.flat){
          this.view.cx-=change[0]*this.view.r;this.view.cy+=change[1]*this.view.r;
          this.limit();
        }else this.view={...this.view,...Geo.turn(this.view,...change)};
        this.markManual(true);this.invalidate();
      }else if(e.key==='Home'){e.preventDefault();this.home()}
      else if(e.key==='Enter'&&!this.explorer){
        e.preventDefault();if(e.repeat)return;
        if(this.aim)this.events.onCenterPick();
        else{const p=this.aimPoint();if(p)this.events.onPick(p)}
      }
      else if(e.key==='+'||e.key==='='){e.preventDefault();this.zoom(1.24)}
      else if(e.key==='-'){e.preventDefault();this.zoom(1/1.24)}
    });
  }
}
