'use strict';
// The foreground meter sends at most twelve leaf summaries. The overview never
// requests the connection table, resolves addresses, or starts another paint loop.
window.OrbitLiveEarth=(()=>{
  const svg=(tag,cls,attrs={})=>{
    const el=document.createElementNS('http://www.w3.org/2000/svg',tag);
    el.setAttribute('class',cls);
    for(const [key,value] of Object.entries(attrs))el.setAttribute(key,value);
    return el;
  };
  const make=(tag,cls,text='')=>{
    const el=document.createElement(tag);
    el.className=cls;
    if(tag==='button')el.type='button';
    if(text)el.textContent=text;
    return el;
  };
  const put=(el,text)=>{if(el.textContent!==text)el.textContent=text};
  const attr=(el,key,value)=>{if(el.getAttribute(key)!==value)el.setAttribute(key,value)};
  const number=n=>Number.isSafeInteger(n)&&n>0?n:0;
  function speed(n){
    let unit=0;
    while(n>=1024&&unit<3){unit++;n/=1024}
    return n.toFixed(unit&&n<10?1:0)+' '+['B','KB','MB','GB'][unit]+'/s';
  }
  const label=r=>r.name==='DIRECT'?'直连':r.name;
  const status=r=>!r.count?'刚结束':r.delay===0?'探测失败':r.delay>0?r.delay+' ms':'';
  const health=r=>!r.count?'ended':r.delay===0?'fail':r.delay>=400?'slow':r.down+r.up?'busy':'idle';
  const lanes=r=>r.count?r.count+' 连接'+(r.udp?' · '+r.udp+' UDP':''):'刚结束';
  function rates(){
    const el=make('span','le-rates');
    el.append(make('span','le-down'),make('span','le-up'));
    return el;
  }
  function paintRates(el,row){
    put(el.firstChild,'↓ '+speed(row.down));
    put(el.lastChild,'↑ '+speed(row.up));
  }
  function point(r,selected,p){
    if(r.name==='DIRECT')return {place:'本地直连'};
    if(r.name===selected&&p.end&&Geo.valid(p.end)){
      const target=p.end;
      return {target,place:target.name+' · '+(target.estimated?'地区示意':'出口估计')};
    }
    const region=OrbitRegions[r.code];
    if(!Array.isArray(region))return {place:'地区未知'};
    return {target:{name:region[0],lat:region[1],lon:region[2]},place:region[0]+' · 名称推断'};
  }
  function segment(g,dir,n){
    const line=g[dir],power=n?Math.min(5,1+Math.floor(Math.log2(1+n/2048)/3)):0;
    if(line.power===power)return;
    line.power=power;
    if(!power){line.style.display='none';return}
    line.style.removeProperty('display');
    line.style.animationDuration=(4.6-power*.58).toFixed(2)+'s';
    line.style.strokeWidth=2+power*.55;
    line.style.strokeDasharray=(6+power*5)+' '+(994-power*5);
  }
  class LiveEarth{
    constructor(planet,options){
      this.p=planet;
      Object.assign(this,options);
      this.root=planet.root;
      this.hero=document.getElementById('hero');
      this.groups=new Map();
      this.rows=new Map();
      this.hits=new WeakMap();
      this.serial=0;
      this.epoch=0;
      this.expiry=0;
      this.mode='';
      this.frame=null;
      this.hold=null;
    }
    mount(){
      const layer=this.layer=svg('svg','route-layer le-net',{width:'100%',height:'100%','aria-hidden':'true'});
      this.root.insertBefore(layer,this.p.markers[0]);
      const action=this.action=make('button','le-toggle');
      action.id='liveEarth';
      action.setAttribute('aria-controls','liveRoutes');
      action.setAttribute('aria-expanded','false');
      action.title='查看当前连接的实际出口与速率';
      action.append(make('span','le-light'),make('span','le-caption'),make('span','le-chevron'));
      document.getElementById('routeBadge').prepend(action);
      const panel=this.panel=make('section','le-card');
      panel.id='liveRoutes';
      panel.hidden=true;
      panel.setAttribute('aria-label','实际出口');
      const header=make('div','le-header');
      const closer=make('button','le-close','×');
      closer.setAttribute('aria-label','关闭实际出口');
      header.append(this.head=make('strong',''),this.chosen=make('span',''),closer);
      panel.append(header,this.list=make('div','le-list'),this.note=make('div','le-note'));
      const hint=this.hint=make('div','le-card');
      hint.id='liveRouteHint';
      hint.hidden=true;
      hint.setAttribute('role','tooltip');
      hint.append(make('strong',''),make('div','le-desc'),rates());
      this.hero.append(panel,hint);
      action.addEventListener('click',()=>panel.hidden?this.show():this.close());
      closer.addEventListener('click',()=>this.close(true));
      document.addEventListener('pointerdown',e=>{
        if(!panel.hidden&&!panel.contains(e.target)&&!action.contains(e.target))this.close();
      },true);
      document.addEventListener('focusin',e=>{
        if(!panel.hidden&&!panel.contains(e.target)&&!action.contains(e.target))this.close();
      });
      document.addEventListener('keydown',e=>{
        if(e.key==='Escape'&&!panel.hidden){
          e.preventDefault();e.stopPropagation();this.close(true);
        }
      },true);
      window.addEventListener('blur',()=>{this.unhover();this.close()});
    }
    get framing(){return !!this.frame&&!this.p.duet&&!this.p.editor&&!this.p.explorer&&!this.p.atlas}
    eligible(){
      const p=this.p,s=this.client.state;
      if(document.hidden||p.suspended||p.duet||p.editor||p.explorer||p.atlas||
         !s?.running||s.engine!=='native'||s.testing!==false||s.parallel||s.uncertain||
         s.libraryClosed||s.runtimeMissing||!s.profileId||!number(s.epoch)||this.client.private||
         s.status==='stopped'||s.status==='starting')return false;
      const view=this.read();
      return !view.shellHidden&&!view.blocked&&!view.showPage&&view.mainPage==='overview'&&
        this.root.parentElement?.id==='sky'&&view;
    }
    sync(){
      const view=this.eligible();
      if(!view||this.epoch&&this.epoch!==this.client.state.epoch){
        this.stop();return false;
      }
      return view;
    }
    stop(){
      if(!this.frame)return;
      this.unhover();this.close();
      clearTimeout(this.expiry);this.epoch=this.expiry=0;
      this.layer.replaceChildren();
      this.groups.clear();
      this.frame=this.hold=null;
      this.action.hidden=true;
      this.hint.firstChild.textContent=this.hint.children[1].textContent='';
      this.root.removeAttribute('data-live-earth');
    }
    sample(message){
      const view=this.sync(),data=message?.liveMap;
      if(!view||message?.epoch!==this.client.state.epoch||!Array.isArray(data?.routes))return;
      if(!this.layer)this.mount();
      clearTimeout(this.expiry);
      this.expiry=setTimeout(()=>this.stop(),4200);
      this.epoch=message.epoch;
      const routes=[];
      for(const r of data.routes.slice(0,12)){
        if(!r||typeof r.name!=='string'||!r.name.trim()||routes.some(x=>x.name===r.name))continue;
        const count=number(r.count),down=number(r.down),up=number(r.up);
        if(!count&&!down&&!up)continue;
        // Only an absent key denotes a legacy sample. A malformed key
        // must never turn into a broader name-based search.
        const key=r.routeKey;
        const routeKey=key===undefined||typeof key==='string'&&/^[a-f0-9]{32}$/.test(key)?key:null;
        routes.push({name:r.name,routeKey,code:r.code,count,down,up,udp:Math.min(count,number(r.udp)),
          delay:r.delay===0?0:number(r.delay)||-1});
      }
      this.frame={routes,leaves:number(data.leaves),active:number(data.active)};
      this.refresh(view);
    }
    refresh(view){
      const p=this.p,f=this.frame,s=view.snapshot;
      this.mode=s?.Mode||this.client.state.mode;
      this.selected=this.mode==='global'&&!s?.Error?s?.Node:'';
      const byPoint=new Map();
      for(const r of f.routes){
        Object.assign(r,point(r,this.selected,p));
        if(!r.target||view.prefs?.routes===false&&r.name!==this.selected)continue;
        const key=[r.target.lat,r.target.lon].join(',');
        if(!byPoint.has(key)&&byPoint.size>=6)continue;
        if(!byPoint.has(key))byPoint.set(key,[]);
        byPoint.get(key).push(r);
      }
      const busy=f.routes.some(r=>r.up+r.down);
      const badge=busy?'busy':f.active?'idle':'empty';
      attr(this.root,'data-live-earth',badge);
      this.action.hidden=false;
      attr(this.action,'data-state',badge);
      const caption=f.active?f.leaves+' 个出口'+(busy?'':' · 空闲'):busy?'刚结束':'暂无连接';
      put(this.action.children[1],caption);
      attr(this.action,'aria-label','实际出口，'+caption+'，'+f.active+' 个连接');
      for(const [key,g] of this.groups)if(!byPoint.has(key)){
        if(g===this.hold)this.unhover();
        this.groups.delete(key);g.el.remove();
      }
      for(const [key,rows] of byPoint){
        let g=this.groups.get(key);
        if(!g){
          g=this.createGroup(rows[0].target);
          this.groups.set(key,g);
        }
        const sums={down:0,up:0,udp:0,count:0};
        for(const row of rows)for(const k in sums)sums[k]+=row[k];
        const delay=rows.some(r=>r.count&&r.delay===0)?0:Math.max(...rows.filter(r=>r.count).map(r=>r.delay));
        g.stats={...sums,delay};
        g.rows=rows;
        attr(g.el,'data-state',health(g.stats));
        segment(g,'down',sums.down);segment(g,'up',sums.up);
        if(g===this.hold)this.paintHint(g);
      }
      if(!this.panel.hidden)this.paintList();
      this.project(true);
    }
    createGroup(target){
      const el=svg('g','le-link'),id='lePath'+ ++this.serial;
      const defs=svg('defs',''),base=svg('path','le-curve',{id,pathLength:1000});
      defs.append(base);
      const thread=svg('use','le-base',{href:'#'+id});
      const down=svg('use','le-moving le-down',{href:'#'+id});
      const up=svg('use','le-moving le-up',{href:'#'+id});
      const hit=svg('use','le-hit',{href:'#'+id});
      const ring=svg('g','le-ring');
      ring.append(svg('circle','le-edge',{r:7}),svg('circle','le-dot',{r:3}));
      el.append(defs,thread,down,up,hit,ring);
      this.layer.append(el);
      const group={el,target,base,down,up,ring};
      this.hits.set(hit,group);this.hits.set(ring,group);
      return group;
    }
    project(changesOnly=false){
      if(!this.frame)return;
      const p=this.p;
      if(!changesOnly&&!this.sync()||!p.view)return;
      this.layer.classList.toggle('le-still',!p.moving);
      for(const g of this.groups.values()){
        const start=p.start;
        if(!g.origin||g.origin.lat!==start.lat||g.origin.lon!==start.lon){
          g.origin={lat:start.lat,lon:start.lon};
          const circle=Geo.circle(start,g.target);
          g.curve=circle.km>.1?p.sampleRoute(circle):[];
        }else if(changesOnly)continue;
        attr(g.base,'d',p.routePath(g.curve));
        const pos=p.project(g.target);
        const visible=pos.visible&&pos.x>0&&pos.x<p.w&&pos.y>0&&pos.y<p.h;
        if(visible)attr(g.ring,'transform','translate('+pos.x.toFixed(2)+' '+pos.y.toFixed(2)+')');
        attr(g.ring,'display',visible?'inline':'none');
      }
    }
    hit(e){return this.hits.get(e.target.closest?.('.le-hit,.le-ring'))}
    press(e){
      this.unhover();
      return this.frame&&this.hit(e);
    }
    hover(e,pos){
      if(!this.frame)return false;
      const g=this.hit(e);
      if(!g||!this.panel.hidden||this.p.atOrigin(pos)){this.unhover();return false}
      if(g!==this.hold){
        this.unhover();this.hold=g;g.el.classList.add('le-focus');
        this.paintHint(g);
        this.hint.hidden=false;
        const root=this.root.getBoundingClientRect(),hero=this.hero.getBoundingClientRect();
        this.hintX=root.left-hero.left;this.hintY=root.top-hero.top;
        this.hintWidth=this.hint.offsetWidth;this.hintHeight=this.hint.offsetHeight;
      }
      const x=pos.x+this.hintWidth+26>this.p.w?pos.x-this.hintWidth-14:pos.x+14;
      const y=pos.y-this.hintHeight-14<64?pos.y+14:pos.y-this.hintHeight-14;
      this.hint.style.transform='translate('+Math.round(this.hintX+Geo.clamp(x,8,this.p.w-this.hintWidth-8))+
        'px,'+Math.round(this.hintY+Geo.clamp(y,8,this.p.h-this.hintHeight-8))+'px)';
      return true;
    }
    unhover(){
      if(!this.hold)return;
      this.hold.el.classList.remove('le-focus');
      this.hold=null;this.hint.hidden=true;
    }
    paintHint(g){
      const r=g.rows[0],many=g.rows.length>1;
      put(this.hint.firstChild,many?r.target.name+' · '+g.rows.length+' 条线路':label(r));
      const details=[many?'同地区合并示意':r.place,lanes(g.stats)];
      if(!many&&r.count&&status(r))details.push(status(r));
      put(this.hint.children[1],details.join(' · '));
      paintRates(this.hint.lastChild,g.stats);
    }
    show(group){
      if(!this.sync()||!this.frame)return;
      this.unhover();
      this.panel.hidden=false;this.action.setAttribute('aria-expanded','true');
      this.paintList();
      const row=group&&this.rows.get(group.rows[0]?.name);
      (row?.el||this.panel.querySelector('.le-close')).focus({preventScroll:true});
      if(row)row.el.scrollIntoView({block:'nearest'});
    }
    close(focus=false){
      if(this.panel.hidden)return;
      this.panel.hidden=true;this.action.setAttribute('aria-expanded','false');
      this.list.replaceChildren();this.rows.clear();this.chosen.textContent=this.chosen.title='';
      if(focus)this.action.focus({preventScroll:true});
    }
    choose(g){
      if(!this.frame||!this.sync()||![...this.groups.values()].includes(g))return;
      if(g.rows.length===1&&g.rows[0].count)this.openConnections(g.rows[0].name);
      else this.show(g);
    }
    openConnections(name){
      if(!this.sync())return;
      const route=this.frame?.routes.find(r=>r.name===name&&r.count);
      if(!route)return;
      const epoch=this.epoch,cn=this.client.connections;
      this.close();
      this.navigate('connections');
      if(cn?.visible&&cn.running&&!cn.private&&cn.epoch===epoch){
        cn.filterOutlet(route.name,route.routeKey);
      }
    }
    paintList(){
      const {routes,leaves,active}=this.frame;
      put(this.head,'实际出口 · '+leaves);
      const choice=this.mode==='rule'?'规则分流':this.mode==='direct'||this.selected==='DIRECT'?'直连模式':
        this.selected?'已选 '+this.selected:'自动策略';
      put(this.chosen,choice);this.chosen.title=choice;
      for(const [name,row] of this.rows)if(!routes.some(r=>r.name===name)){
        if(row.el===document.activeElement)this.panel.querySelector('.le-close').focus({preventScroll:true});
        row.el.remove();this.rows.delete(name);
      }
      // Keep the host's activity and rate order, even when every leaf
      // survives a new sample. Reuse buttons so click and keyboard focus
      // continue to belong to the same outlet, never to a changing index.
      const focused=this.list.contains(document.activeElement)?document.activeElement:null;
      let index=0;
      for(const r of routes){
        const name=r.name;
        let row=this.rows.get(name);
        if(!row){
          const el=make('button','le-row');
          const line=make('div','le-row-title');
          row={el,desc:make('div','le-desc'),rates:rates(),delay:make('span','le-delay')};
          line.append(make('b','',label(r)),row.delay);
          el.append(line,row.desc,row.rates);
          el.addEventListener('click',()=>this.openConnections(name));
          this.rows.set(name,row);
        }
        const next=this.list.children[index++]||null;
        if(row.el!==next){
          if(row.el.parentNode===this.list&&this.list.moveBefore)this.list.moveBefore(row.el,next);
          else this.list.insertBefore(row.el,next);
        }
        attr(row.el,'data-state',health(r));
        attr(row.el,'aria-disabled',String(!r.count));
        row.el.title=label(r)+(r.count?' · 只看这个出口的连接':' · 本次采样内已结束');
        put(row.delay,status(r));
        put(row.desc,[r.name===this.selected?'已选':'',r.place,r.count?lanes(r):''].filter(Boolean).join(' · '));
        paintRates(row.rates,r);
      }
      if(focused&&document.activeElement!==focused)focused.focus({preventScroll:true});
      put(this.note,active?active+' 个连接'+(leaves>routes.length?' · 显示前 '+routes.length+' 个出口':'')+' · 点选查看应用与规则':
        routes.length?'传输已结束，速率为上一采样间隔的均值':'有连接时，这里会显示实际经过的出口');
    }
  }
  return {attach(p,options){return p.liveEarth||=new LiveEarth(p,options)}};
})();
