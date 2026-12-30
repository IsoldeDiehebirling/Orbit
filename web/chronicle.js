'use strict';

// One authorized session, one short, in-memory strip. A marker records when a
// change was observed. Nothing here can request traffic or change the route.
const OrbitChronicle=(()=>{
  const limit=900,span=15*60*1000,gap=2500;
  const formatter=new Intl.DateTimeFormat('zh-CN',{hour:'2-digit',minute:'2-digit',second:'2-digit',hourCycle:'h23'});
  const clock=at=>formatter.format(at);
  const rate=n=>TrafficChart.format(n).join(' ').trim();
  const changed=(a,b)=>a.mode!==b.mode||a.active!==b.active||a.label!==b.label;
  const clamp=(x,lo,hi)=>Math.max(lo,Math.min(x,hi));
  const put=(node,s)=>{if(node.textContent!==s)node.textContent=s};
  const element=(tag,cls,...kids)=>{
    const el=document.createElement(tag);
    el.className=cls;
    el.append(...kids);
    return el;
  };
  const svg=(tag,attrs)=>{
    const el=document.createElementNS('http://www.w3.org/2000/svg',tag);
    for(const [k,v] of Object.entries(attrs))el.setAttribute(k,v);
    return el;
  };
  const icon=path=>{
    const el=svg('svg',{viewBox:'0 0 20 20','aria-hidden':'true'});
    el.append(svg('path',{d:path}));
    return el;
  };
  const button=(cls,text,click,...kids)=>{
    const el=element('button',cls,...kids);
    el.type='button';el.title=text;el.setAttribute('aria-label',text);el.onclick=click;
    return el;
  };
  const play='M6 4.5 15 10 6 15.5Z',pause='M7 5V15 M13 5V15';
  const stamp=(frame)=>clock(frame.at)+'，'+frame.label+'，'+(frame.down==null?'暂无流量采样':
    '下载 '+rate(frame.down)+'，上传 '+rate(frame.up));

  return class OrbitChronicle{
    constructor({onSeek}={}){
      this.onSeek=onSeek;
      this.frames=[];
      this.events=[];
      this.current=null;
      this.speed=1;
      this.expanded=false;
      this.fold=button('oc-fold','展开航线回放',()=>this.expand(!this.expanded),
        icon('M3 4v5h5M3 9a7 7 0 1 1 1.6 5M10 6.5V10l2.5 1.5'),
        element('span','','航线回放'),icon('M5 12.5 10 7.5 15 12.5'));
      this.fold.setAttribute('aria-expanded','false');
      this.prev=button('oc-prev','上一条线路',()=>this.jump(-1),icon('M5 5v10 M15 5 8 10 15 15Z'));
      this.play=button('oc-play','播放航线回放',()=>this.toggle(),icon(play));
      this.next=button('oc-next','下一条线路',()=>this.jump(1),icon('M15 5v10 M5 5 12 10 5 15Z'));
      this.pace=button('oc-pace','调整播放速度，当前 1 倍',()=>{
        this.speed=this.speed===1?4:this.speed===4?16:1;
        put(this.pace,this.speed+'×');
        this.pace.title='调整播放速度，当前 '+this.speed+' 倍';
        this.pace.setAttribute('aria-label',this.pace.title);
        if(this.playing)this.schedule();
      },'1×');
      const controls=element('div','oc-actions',this.prev,this.play,this.next,this.pace);
      const plot=svg('svg',{class:'oc-plot',viewBox:'0 0 1000 28',preserveAspectRatio:'none','aria-hidden':'true'});
      this.paths=['break','area','down','up','event'].map(k=>svg('path',{'class':'oc-path-'+k,'vector-effect':'non-scaling-stroke'}));
      plot.append(...this.paths);
      this.head=element('i','oc-head');
      this.aim=element('i','oc-aim');
      this.aim.hidden=true;
      this.field=element('div','oc-field',plot,this.head,this.aim);
      this.field.tabIndex=0;
      this.field.setAttribute('role','slider');
      this.field.setAttribute('aria-label','航线与流量时间轴');
      this.field.setAttribute('aria-valuemin','1');
      this.field.setAttribute('aria-description','左右键逐点查看，翻页键跳转线路，空格播放或暂停，Esc 返回实时。仅保留本次监控最近 15 分钟内的 900 个时刻。');
      this.field.onkeydown=e=>this.key(e);
      this.field.onpointerdown=e=>{
        if(!e.isPrimary||e.button!==0||!this.frames.length)return;
        e.preventDefault();
        this.field.focus({preventScroll:true});
        this.field.setPointerCapture(e.pointerId);
        this.pointer=e.pointerId;
        this.scrub(e);
      };
      this.field.onpointermove=e=>{
        if(e.isPrimary&&(this.pointer===e.pointerId||e.pointerType!=='touch'))this.scrub(e);
      };
      this.field.onpointerup=this.field.onpointercancel=this.field.onlostpointercapture=e=>{
        if(this.pointer===e.pointerId){this.pointer=null;this.unhover()}
      };
      this.field.onpointerleave=this.field.onblur=()=>{if(this.pointer==null)this.unhover()};
      this.tip=element('div','oc-tip',element('strong',''),element('span',''));
      this.tip.setAttribute('aria-hidden','true');this.tip.hidden=true;
      this.now=button('oc-now','实时监控',()=>{if(this.current)this.live()},
        icon('M5 7h8a4 4 0 1 1 0 8h-3 M8 3 4 7 8 11'),element('span','','实时'));
      this.time=element('time','oc-time');
      this.state=element('span','oc-state');
      const current=element('div','oc-current',this.state,this.time,this.now);
      this.name=element('b','oc-name');
      this.down=element('span','oc-down');
      this.up=element('span','oc-up');
      this.window=element('span','oc-window');
      this.switches=element('span','oc-switches');
      this.gaps=element('span','oc-gaps');
      const detail=element('div','oc-detail',this.name,this.down,this.up,this.window,this.switches,this.gaps);
      this.root=element('section','oc-rail',
        element('div','oc-main',this.fold,controls,this.field,current),detail,this.tip);
      this.root.setAttribute('aria-label','本次监控的航线回放');
      this.root.onkeydown=e=>{
        if(e.key==='Escape'&&!e.isComposing&&(this.current||!this.tip.hidden)){
          e.preventDefault();e.stopPropagation();
          if(this.current)this.live();else this.unhover();
        }
      };
      this.draw();
    }
    expand(value){
      if(this.disposed)return;
      this.expanded=!!value;
      this.root.toggleAttribute('data-open',this.expanded);
      this.fold.setAttribute('aria-expanded',String(this.expanded));
      this.fold.title=this.expanded?'收起航线回放':'展开航线回放';
      this.fold.setAttribute('aria-label',this.fold.title);
    }
    facts(model){
      if(!['global','direct','rule'].includes(model?.mode))return null;
      const {mode}=model,active=mode==='global'&&typeof model.active==='string'?model.active.slice(0,160):'';
      const row=active?model.by?.get?.(active):null,point=active&&model.destination;
      const label=active||(mode==='rule'?'按目标分流':mode==='direct'?'直接连接':
        typeof model.label==='string'&&model.label?model.label.slice(0,160):'无固定出口');
      const destination=point&&Number.isFinite(point.lat)&&Number.isFinite(point.lon)&&Math.abs(point.lat)<=90&&Math.abs(point.lon)<=180?
        Object.freeze({name:String(point.name||'').slice(0,80),code:String(point.code||'').slice(0,8),lat:point.lat,lon:point.lon,estimated:true}):null;
      // Copy just the public values. In particular do not retain the node map.
      return {active,label,mode,destination,ms:Number.isInteger(row?.ms)&&row.ms>=0&&row.ms<=65535?row.ms:-1,
        guessed:!!model.guessed,stamp:typeof row?.time==='string'?row.time.slice(0,16):''};
    }
    // The offline tour can begin with a populated, fictional strip without
    // replacing the real clocks or communicating with a controller.
    seed(rows){
      if(this.disposed||this.frames.length||!Array.isArray(rows))return;
      const when=performance.now(),at=Date.now();
      const recent=rows.filter(r=>Number.isFinite(r?.ago)&&r.ago>=0&&r.ago<=span)
        .sort((a,b)=>b.ago-a.ago).slice(-limit);
      for(const {model,ago,down,up} of recent){
        const facts=this.facts(model);
        if(!facts)continue;
        if(!(down==null&&up==null)&&(!Number.isSafeInteger(down)||down<0||!Number.isSafeInteger(up)||up<0))continue;
        this.route=facts;
        this.append(when-ago,down??null,up??null,at-ago);
      }
      this.flush();
    }
    status(model){
      if(this.disposed)return;
      const route=this.facts(model);
      if(!route)return;
      const when=performance.now(),last=this.frames.at(-1);
      this.route=route;
      // A newly observed selection has no attributable speed until a sample
      // arrives. On a quiet stream keep observing gaps at the status cadence.
      if(!last||changed(route,last)||when-last.t>gap)this.append(when,null,null);
    }
    sample(down,up){
      if(this.disposed||!this.route||!Number.isSafeInteger(down)||down<0||!Number.isSafeInteger(up)||up<0)return;
      this.append(performance.now(),down,up);
    }
    append(t,down,up,at=Date.now()){
      const all=this.frames,frame=Object.freeze({...this.route,at,t,down,up});
      // An offline feed may restart its clock. Never connect an older batch
      // to the end of a newer trace or expose negative chart coordinates.
      if(all.length&&t<all.at(-1).t)all.length=0;
      all.push(frame);
      while(all.length>limit||t-all[0].t>span)all.shift();
      if(this.current&&!all.includes(this.current)){
        // At 1×, the live feed may evict the oldest sample a few milliseconds
        // before its playback timer fires. Continue at the retained edge.
        if(this.playing&&all.includes(this.horizon)){
          this.current=all[0];
          this.onSeek?.(this.current);
          this.schedule();
        }else this.live();
      }
      if(this.disposed)return;
      if(!this.pending)this.pending=requestAnimationFrame(()=>{this.pending=0;this.draw()});
    }
    // Measure time with the monotonic clock; wall-clock adjustments cannot
    // reorder a replay. A sample gap is about availability, not a zero rate.
    draw(){
      const a=this.frames,n=a.length,first=a[0],last=a.at(-1);
      const scale=1000/((last?.t-first?.t)||1);
      this.events=[];
      this.x=[];
      this.holes=[];
      let peak=1;
      for(const f of a)peak=Math.max(peak,f.down||0,f.up||0);
      const paths=['','','','',''];
      let start='',point='',prev=-1;
      const end=()=>{if(start)paths[1]+='L'+point+',27L'+start+',27Z';start=''};
      const hole=(left,right)=>{
        if(a[right].t-a[left].t<=gap)return;
        const x=this.x[left].toFixed(2),y=this.x[right].toFixed(2);
        paths[0]+='M'+x+',2H'+y+'V27H'+x+'Z';
        this.holes.push({left,right});
      };
      for(let i=0;i<n;i++){
        const f=a[i],x=(last.t===first.t?(n===1?1000:i*1000/(n-1)):(f.t-first.t)*scale);
        this.x.push(x);
        const u=x.toFixed(2);
        if(i&&changed(f,a[i-1])){
          this.events.push(i);
          paths[4]+='M'+u+',3V26';
        }
        if(f.down==null)continue;
        if(prev<0||f.t-a[prev].t>gap){
          hole(prev<0?0:prev,i);end();
        }
        const cmd=(start?'L':'M')+u+',';
        if(!start)start=u;
        const down=cmd+(26-22*f.down/peak).toFixed(1);
        paths[1]+=down;paths[2]+=down;
        paths[3]+=cmd+(26-22*f.up/peak).toFixed(1);
        point=u;prev=i;
      }
      if(prev>=0)hole(prev,n-1);
      end();
      this.paths.forEach((el,i)=>{if(el.getAttribute('d')!==paths[i])el.setAttribute('d',paths[i])});
      put(this.window,first?clock(first.at)+' – '+clock(last.at):'等待采样');
      put(this.switches,this.events.length+' 次切换');
      this.switches.title='以本机观察到模式或线路变化的时刻为准';
      put(this.gaps,this.holes.length+' 处采样间断');
      this.gaps.hidden=!this.holes.length;
      this.root.toggleAttribute('data-gap',this.holes.length>0);
      this.field.setAttribute('aria-valuemax',String(n||1));
      this.field.setAttribute('aria-disabled',String(!n));
      this.update();
      if(this.preview){
        const index=a.indexOf(this.preview);
        if(index<0)this.unhover();else this.hint(index,this.inHole);
      }
    }
    flush(){
      if(this.pending){cancelAnimationFrame(this.pending);this.pending=0;this.draw()}
    }
    index(){return this.current?this.frames.indexOf(this.current):this.frames.length-1}
    segment(index){return this.events.findLastIndex(i=>i<=index)}
    update(){
      const i=this.index(),frame=this.frames[i],viewing=!!this.current;
      this.root.toggleAttribute('data-replay',viewing);
      this.root.toggleAttribute('data-playing',!!this.playing);
      this.head.hidden=!frame;
      this.head.style.left=(this.x?.[i]??1000)/10+'%';
      const ix=this.segment(i);
      this.prev.disabled=ix<0;
      this.next.disabled=ix+1>=this.events.length;
      this.play.disabled=this.frames.length<2;
      const title=this.playing?'暂停回放':'播放航线回放';
      if(this.play.title!==title){
        this.play.title=title;this.play.setAttribute('aria-label',title);
        this.play.querySelector('path').setAttribute('d',this.playing?pause:play);
      }
      this.now.disabled=!viewing;
      this.now.title=viewing?'返回实时':'正在显示实时状态';
      this.now.setAttribute('aria-label',this.now.title);
      put(this.now.lastChild,viewing?'返回实时':'实时');
      put(this.state,this.playing?'播放中':viewing?'回看':'');
      put(this.time,frame?clock(frame.at):'--:--:--');
      put(this.name,frame?.label||'等待线路');
      this.name.title=this.name.textContent;
      put(this.down,frame?.down==null?(viewing?'该时刻无流量采样':'等待采样'):'↓ '+rate(frame.down));
      put(this.up,frame?.up==null?'':'↑ '+rate(frame.up));
      this.field.setAttribute('aria-valuenow',String(Math.max(i+1,1)));
      this.field.setAttribute('aria-valuetext',frame?(viewing?'回看':'实时')+'，'+stamp(frame):'等待采样');
    }
    scrub(e){
      this.flush();
      const box=this.field.getBoundingClientRect();
      if(!box.width||!this.frames.length)return;
      const position=clamp((e.clientX-box.left)/box.width,0,1)*1000;
      const near=(set)=>set.reduce((i,j)=>Math.abs(this.x[j]-position)<Math.abs(this.x[i]-position)?j:i);
      const marker=this.events.length?near(this.events):-1;
      const i=position<=0?0:position>=1000?this.x.length-1:
        marker>=0&&Math.abs(this.x[marker]-position)*box.width<5000?marker:
        this.x.reduce((k,x,j)=>Math.abs(x-position)<Math.abs(this.x[k]-position)?j:k,0);
      if(this.pointer===e.pointerId)this.select(i);
      if(this.disposed)return;
      const hole=this.holes.some(({left,right})=>position>this.x[left]&&position<this.x[right]);
      this.hint(i,hole,box);
    }
    hint(i,hole,box=this.field.getBoundingClientRect()){
      const frame=this.preview=this.frames[i];
      this.inHole=hole;
      this.aim.hidden=this.pointer!=null;
      this.aim.style.left=this.x[i]/10+'%';
      put(this.tip.firstChild,(hole?'采样间断，最近记录 · ':this.events.includes(i)?'线路变化 · ':'')+frame.label);
      put(this.tip.lastChild,clock(frame.at)+(frame.down==null?' · 此时无采样':'  ↓ '+rate(frame.down)+'  ↑ '+rate(frame.up)));
      this.tip.style.setProperty('--oc-x',(box.left-this.root.getBoundingClientRect().left+this.x[i]*box.width/1000)+'px');
      this.tip.hidden=false;
    }
    unhover(){this.preview=null;this.aim.hidden=true;this.tip.hidden=true}
    key(e){
      if(e.isComposing||e.altKey||e.metaKey||e.ctrlKey)return;
      this.flush();
      if(!this.frames.length)return;
      const i=this.index();
      switch(e.key){
        case 'ArrowDown':case 'ArrowLeft':this.select(i-1);break;
        case 'ArrowUp':case 'ArrowRight':this.select(i+1);break;
        case 'Home':this.select(0);break;
        case 'End':this.live();break;
        case 'PageUp':this.jump(-1);break;
        case 'PageDown':this.jump(1);break;
        case ' ':case 'Enter':if(!e.repeat)this.toggle();break;
        default:return;
      }
      e.stopPropagation();e.preventDefault();
    }
    jump(step){
      this.flush();
      const next=this.segment(this.index())+step;
      if(next>=-1&&next<this.events.length)this.select(next<0?0:this.events[next]);
    }
    select(index,playing=false){
      if(this.disposed||!this.frames.length)return;
      this.unhover();
      if(!playing)this.stop();
      const target=this.frames[clamp(index,0,this.frames.length-1)],changed=this.current!==target;
      this.current=target;
      this.update();
      if(changed)this.onSeek?.(target);
    }
    stop(){
      clearTimeout(this.timer);this.timer=0;
      this.playing=false;this.horizon=null;
    }
    toggle(){
      this.flush();
      if(this.playing){this.stop();this.update();return}
      if(this.frames.length<2)return;
      // Stop at the sample that was newest at play time. A continuously
      // arriving feed must never turn a replay into an endless live chase.
      this.horizon=this.frames.at(-1);
      this.playing=true;
      this.select(!this.current||this.current===this.horizon?0:this.index(),true);
      this.schedule();
    }
    schedule(){
      clearTimeout(this.timer);
      if(!this.playing||this.disposed)return;
      const next=this.frames[this.index()+1];
      if(!next||this.current===this.horizon){this.stop();this.update();return}
      this.timer=setTimeout(()=>{
        if(!this.playing||this.disposed)return;
        this.flush();
        this.select(this.index()+1,true);
        this.schedule();
      },clamp((next.t-this.current.t)/this.speed,30,1500));
    }
    live(){
      if(this.disposed)return;
      this.stop();this.unhover();
      this.current=null;
      this.update();
      this.onSeek?.(null);
    }
    destroy(){
      if(this.disposed)return;
      this.disposed=true;
      this.stop();cancelAnimationFrame(this.pending);this.pending=0;
      this.current=this.route=this.onSeek=this.preview=null;
      this.frames.length=this.events.length=this.holes.length=this.x.length=0;
      for(const key of ['keydown','pointerdown','pointermove','pointerup','pointercancel','lostpointercapture','pointerleave','blur'])
        this.field['on'+key]=null;
      if(this.pointer!=null&&this.field.hasPointerCapture(this.pointer))this.field.releasePointerCapture(this.pointer);
      for(const b of this.root.querySelectorAll('button'))b.onclick=null;
      this.root.remove();
      this.root.replaceChildren();
      this.root.onkeydown=null;
      // The owner may retain a disposed instance briefly while changing views.
      // Do not keep detached controls, route names, or closures reachable.
      for(const key of Object.keys(this))if(this[key] instanceof Node&&key!=='root')this[key]=null;
      this.paths=[];
    }
  };
})();
