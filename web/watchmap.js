'use strict';
// An in-memory projection of a single, explicitly authorized observation.
// Never receives a command bridge, a controller address, or a history object.
const OrbitWatchMap=(()=>{
  const regions=OrbitRegions;
  const regionNames=new Map(Object.entries(regions).map(([code,[name]])=>[name,code]));
  const names=new RegExp([...regionNames.keys()].sort((a,b)=>b.length-a.length)
    .map(s=>s.replace(/[.*+?^$()|[\]\\]/g,'\\$&')).join('|'),'gu');
  const known=code=>Object.hasOwn(regions,code);
  const guess=name=>{
    if(!name||name.length>160)return '';
    const label=name.normalize('NFKC').replaceAll('美國','美国').replaceAll('臺灣','台湾')
      .replaceAll('台灣','台湾').replaceAll('韓國','韩国').replaceAll('英國','英国')
      .replaceAll('澳門','澳门').replaceAll('中國','中国').replace(/中国(香港|澳门|台湾)/g,'$1');
    const seen=new Set();
    for(const [area] of label.matchAll(names))seen.add(regionNames.get(area));
    for(const [,code] of label.matchAll(/(?:^|[^a-zA-Z])([A-Z]{2})(?![a-zA-Z])/g)){
      if(known(code))seen.add(code);
    }
    for(const [flag] of label.matchAll(/[\u{1F1E6}-\u{1F1FF}]{2}/gu)){
      const code=String.fromCharCode(...Array.from(flag,c=>65+c.codePointAt(0)-0x1f1e6));
      if(known(code))seen.add(code);
    }
    return seen.size===1?[...seen][0]:seen.size>1?null:'';
  };
  const tick=x=>{
    if(typeof x==='number')return Number.isFinite(x)&&x>0&&x<=8640000000000000?x:0;
    const v=typeof x==='string'&&/^\/Date\((\d+)\)\/$/.exec(x);
    const ms=new Date(v?Number(v[1]):x).getTime();
    return Number.isFinite(ms)&&ms>0?ms:0;
  };
  const fmt=new Intl.DateTimeFormat('zh-CN',{hour:'2-digit',minute:'2-digit',second:'2-digit',hour12:false});
  const valid=ms=>Number.isInteger(ms)&&ms>=0&&ms<=65535?ms:-1;
  const metric=ms=>ms>0?ms+' ms':ms===0?'未成功':'暂无记录';
  const point=row=>{
    const code=row?.code;
    if(!code||!known(code))return null;
    const [name,lat,lon]=regions[code];
    return {code,name,lat,lon,estimated:true};
  };
  const modeName=mode=>mode==='rule'?'规则模式':mode==='direct'?'直连模式':'全局模式';
  const validName=s=>typeof s==='string'&&s.trim().length>0;
  // Identity is always the exact public leaf name. Search and geography
  // may normalize the text, but no two entries are merged on that basis.
  function snapshot(data,previous){
    const raw=data.Node,mode=data.Mode;
    const active=mode==='global'&&validName(raw)&&!['DIRECT','REJECT','REJECT-DROP','PASS'].includes(raw)?raw:'';
    const label=active||(mode==='rule'?'按目标分流':mode==='direct'||raw==='DIRECT'?'直接连接':
      raw==='REJECT'||raw==='REJECT-DROP'?'拒绝连接':raw==='PASS'?'继续匹配规则':'无固定出口');
    const by=new Map(),areas=new Map();
    let truncated=data.ObservedTruncated===true,seen=0;
    const add=(node,code)=>{
      const name=node?.Name;
      if(!validName(name)||name.length>160)return;
      if(++seen>2048){truncated=true;return}
      let row=by.get(name);
      const at=tick(node.At),ms=valid(node.Delay);
      if(!row){
        row={name,code:'',place:'',ms,at,time:'',source:'',conflict:false};
        by.set(name,row);
      }
      if(code&&known(code)){
        if(row.code&&row.code!==code)row.conflict=true;
        row.code=code;
      }
      if(at>row.at){row.at=at;row.ms=ms}
    };
    for(const g of data.Regions){
      if(!Array.isArray(g?.Nodes)||!g.Nodes.length)continue;
      const code=typeof g.Code==='string'?g.Code:'';
      for(const node of g.Nodes)add(node,code);
    }
    if(Array.isArray(data.ObservedOthers))for(const n of data.ObservedOthers)add(n,'');
    if(active&&!by.has(active)&&seen<2048)add({Name:active,Delay:data.ActiveDelay},'');
    const rows=[...by.values()];
    for(const row of rows){
      // Reuse only pure name inference and identical formatted timestamps.
      // Always recompute conflicts, placement and freshness from the new rows.
      const before=previous?.by.get(row.name);
      const inferred=row.inferred=before?before.inferred:guess(row.name);
      if(row.conflict||inferred===null||(inferred&&row.code&&inferred!==row.code)){
        row.code='';row.conflict=true;
      }else{
        row.source=row.code?'地区分组':inferred?'按名称推测':'';
        row.code=row.code||inferred;
      }
      if(row.code)row.place=regions[row.code][0];
      if(active===row.name&&row.ms!==valid(data.ActiveDelay)){
        row.ms=valid(data.ActiveDelay);row.at=0;
      }
      if(row.ms>=0&&row.at)row.time=before?.at===row.at&&before.time?before.time:fmt.format(row.at);
      const code=row.code||'ZZ';
      if(!areas.has(code))areas.set(code,{code,name:row.place||'未定位',total:0,measured:0,best:Infinity,current:false});
      const g=areas.get(code);
      ++g.total;
      if(row.ms>0){g.measured++;g.best=Math.min(g.best,row.ms)}
      if(active===row.name)g.current=true;
    }
    const current=by.get(active);
    const last=previous?.active&&previous.active!==active?previous.active:previous?.last;
    return {by,rows,groups:[...areas.values()],active,label,mode,destination:point(current),
      last:last&&last!==active&&by.has(last)?last:'',
      guessed:current?.source==='按名称推测',stamp:current?.time||'',truncated};
  }

  const el=(tag,cls,...kids)=>{
    const node=document.createElement(tag);
    if(cls)node.className=cls;
    node.append(...kids);
    return node;
  };
  const write=(node,text)=>{if(node.textContent!==text)node.textContent=text};
  const action=(cls,cb,...kids)=>{
    const node=el('button',cls,...kids);node.type='button';node.onclick=cb;return node;
  };
  function card(role,fn){
    const tag=el('span','wm-key'),name=el('b'),place=el('span'),ms=el('strong');
    const root=action('wm-card wm-'+role,fn,tag,name,el('span','wm-meta',place,ms));
    return {root,tag,name,place,ms};
  }
  function update(card,tag,name,place,ms,title){
    write(card.tag,tag);write(card.name,name);write(card.place,place);write(card.ms,ms);
    card.root.title=title;card.root.setAttribute('aria-label',tag+'，'+title);
  }
  const info=row=>row?.place||(!row?'':row.conflict?'地区有冲突':'地区未知');
  const detail=row=>[row.name,info(row),row.source,metric(row.ms),row.time&&('记录于 '+row.time)].filter(Boolean).join(' · ');
  const target='.duet-tag,.duet-mark,.start-mark,.end-mark';
  function tool(cls,name,title,pic,fn){
    const n=action('wm-tool '+cls,fn);
    const ns='http://www.w3.org/2000/svg',s=document.createElementNS(ns,'svg'),use=document.createElementNS(ns,'use');
    s.setAttribute('aria-hidden','true');use.setAttribute('href','#ic-'+pic);s.append(use);
    n.append(s,el('span','',name));n.title=title;n.setAttribute('aria-label',title);
    return n;
  }
  const flow=n=>n==null?'—':TrafficChart.format(n).join(' ').trim();
  const showTime=t=>fmt.format(new Date(t));
  const asLocation=([name,lat,lon])=>({name,lat,lon});
  const coordinate=q=>q.lat.toFixed(4)+'°, '+q.lon.toFixed(4)+'°';
  const startName=origin=>origin.name+(origin.example?' · 示例':origin.temporary?' · 本次':'');
  // This small editor lives in the node pane. Neither a click nor a save
  // touches the persistent home location or sends a message to the host.
  class SessionPoint{
    constructor(view){
      this.view=view;
      this.prior=view.earth.bookmark();
      this.draft=view.origin;
      this.title=el('b');
      this.coord=el('span');
      this.query=el('input','wm-city');
      this.query.type='search';this.query.maxLength=76;
      this.query.placeholder='城市、拼音或纬度和经度';
      this.query.setAttribute('aria-label',this.query.placeholder);
      this.query.autocomplete='off';this.query.spellcheck=false;
      this.close=action('wm-cancel',()=>view.finishPoint(false),'取消');
      this.save=action('wm-save',()=>view.finishPoint(true),'设为本次起点');
      this.save.title='确认使用本次起点 · Ctrl + Enter';
      const original=action('wm-original',()=>this.choose(view.original,true),'恢复原起点');
      this.here=action('wm-here',()=>{
        const e=this.view.earth;
        this.pick(e.pick(e.w/2,e.h/2));
      },'选取地图中心');
      this.selected=el('div','wm-picked',this.title,this.coord);
      this.selected.setAttribute('role','status');
      this.results=el('div','wm-cities');
      this.box=el('section','wm-point',
        el('div','wm-point-head',el('h3','','选择本次起点'),this.close),
        this.query,this.results,this.selected,el('div','wm-point-links',original,this.here),
        el('p','','点地球或搜索选点。仅本次有效，结束后沿用主页起点。'),this.save);
      this.box.setAttribute('aria-label','本次地图起点');
      this.query.oninput=e=>{if(!e.isComposing&&!this.composing)this.search()};
      this.query.oncompositionstart=()=>{this.composing=true;this.save.disabled=true};
      this.query.oncompositionend=()=>{this.composing=false;this.search()};
      this.box.onkeydown=e=>{
        if(e.isComposing||e.keyCode===229||this.composing){e.stopPropagation();return}
        if(e.key==='Escape'){e.stopPropagation();e.preventDefault();view.finishPoint(false);return}
        if(e.key==='Enter'&&e.ctrlKey){e.preventDefault();if(!this.save.disabled)this.save.click();return}
        const list=Array.from(this.results.querySelectorAll('button'));
        if(e.target===this.query&&e.key==='Enter'){e.preventDefault();list[0]?.click();return}
        if(['ArrowDown','ArrowUp'].includes(e.key)&&(e.target===this.query||list.includes(e.target))){
          e.preventDefault();
          const index=list.indexOf(e.target)+(e.key==='ArrowDown'?1:-1);
          (list[Math.min(index,list.length-1)]||this.query).focus();
        }
      };
      view.panel.append(this.box);
      this.search();this.display();this.query.focus({preventScroll:true});
      OrbitMotion.play(this.box,[{opacity:.48,translate:'8px 0'},{opacity:1,translate:'0 0'}],184);
    }
    search(){
      const text=this.query.value.trim(),coord=text?OrbitPlaces.parse(text):null;
      let options;
      if(coord)options=[coord];
      else if(!text)options=OrbitCities.slice(0,6).map(asLocation);
      else{
        const rows=typeof LocationUI!=='undefined'&&LocationUI.suggestions?
          LocationUI.suggestions(text,10):OrbitPlaces.find(this.idx??=OrbitPlaces.index(OrbitCities),text,10);
        options=rows.map(asLocation);
      }
      this.save.disabled=!!text;
      this.results.replaceChildren(...options.map(q=>{
        const item=action('wm-place',()=>this.choose(q,true),el('span','',q.name),el('span','',coordinate(q)));
        item.title=q.name+' · '+coordinate(q);return item;
      }));
      if(!options.length)this.results.append(el('p','','未找到匹配项。可输入纬度、经度，例如 36.09, 120.38。'));
    }
    pick(q){
      if(!Geo.valid(q)){this.view.flash('请点在地球表面，或先拖动地球');return}
      const point={lat:+q.lat.toFixed(5),lon:+q.lon.toFixed(5),name:'自选起点'};
      this.choose(point,false);
    }
    display(){
      write(this.title,this.draft.name);write(this.coord,coordinate(this.draft));
    }
    choose(q,focus){
      const v=this.view;if(!v||v.disposed)return;
      this.query.value='';this.search();this.draft=q;this.display();
      if(!focus)v.earth.markManual(true);
      v.earth.setRoute(q,v.model.destination,false,true);
      if(focus)v.earth.resumeFollow();
      v.flash('预览起点 · '+q.name+' · 确认后本次生效');
      OrbitMotion.accent(this.selected);
      if(focus)this.save.focus({preventScroll:true});
    }
    destroy(){this.box.remove();this.idx=this.view=null}
  }
  return class OrbitWatchMap{
    static snapshot(data,previous){return snapshot(data,previous)}
    constructor({parent,earth,origin,original,onOrigin,animate,home,model,code,resume,stars,pulse,frame,history,exitReview,onCinema,onCompare}){
      this.earth=earth;this.home=home;this.origin=origin;
      this.onCompare=onCompare;
      this.stars=stars||new Set();this.pulse=pulse;this.reviewing=frame;
      this.exitReview=exitReview;this.distribution=resume?.distribution??true;
      this.peek='';this.pinned=resume?.pinned||'';this.previous='';this.disposed=false;
      this.frame=el('div','wm-frame');
      this.left=card('live',()=>this.locate('active'));
      this.right=card('candidate',()=>this.locate('target'));
      this.recent=action('wm-recent',()=>{
        if(!this.previous)return;
        this.pin(this.previous);this.list.reveal(this.previous,true);
      },'上条线路');
      this.recent.hidden=true;
      this.mode=el('span','wm-mode');
      this.note=el('span','wm-note');
      this.note.setAttribute('role','status');
      this.original=original||origin;this.onOrigin=onOrigin;
      this.originButton=action('wm-from',()=>this.onOrigin?this.beginPoint():this.locate('origin'),startName(origin));
      this.originButton.title=onOrigin?'选择本次地图起点 · '+origin.name:'沿用地图起点 · '+origin.name+'，点此重新取景';
      if(onOrigin)this.originButton.setAttribute('aria-expanded','false');
      this.dots=tool('wm-dots','地区','显示或隐藏地区节点数量','stack',()=>this.toggleDots());
      this.dots.setAttribute('aria-pressed',String(this.distribution));
      this.world=tool('wm-world','全球','缩小到全球视野，拖动查看各个地区','world',()=>{
        this.toggleDots(true);earth.showWorld();this.flash('自由浏览 · 拖动地球，双击空白恢复跟随');
      });
      this.follow=tool('wm-follow','跟随','回到当前线路并恢复跟随 · Home','target',()=>{
        earth.resumeFollow();this.flash(this.reviewing?'已回到回看线路':'已恢复跟随');
      });
      this.follow.setAttribute('aria-pressed','true');
      this.showList=tool('wm-pop','节点','展开或收起节点列表 · /','list',()=>this.drawer(!this.drawerOpen,true));
      this.showList.hidden=true;
      const toggles=el('div','wm-tools',this.dots,this.world,this.follow,this.showList);
      const strip=el('div','wm-strip',this.mode,this.originButton,this.recent,toggles);
      const dock=el('div','wm-dock',this.left.root,this.right.root);
      this.pulse?.bind(this.left.root,this.right.root);
      const map=el('div','wm-map',strip,this.frame,dock,this.note);
      const panel=this.panel=el('section','wm-list');
      panel.setAttribute('aria-label',onCompare?'独立代理节点列表':'只读节点列表');
      this.box=el('div','wm-view',map,panel);
      this.hud=el('div','wm-hud',el('b'),el('span'),el('span'));
      map.append(this.hud);this.hud.hidden=true;
      if(onCinema){
        const exit=tool('wm-return','退出沉浸','退出沉浸 · Esc','unscreen',onCinema);
        this.hud.append(exit);
      }
      parent.append(this.box);
      this.box.onpointermove=e=>{
        if(!this.full)return;
        this.moved=!!this.sleep;this.awake();
        if(e.pointerType==='mouse'&&!e.buttons&&!this.drawerOpen&&!this.picker&&!this.reviewing&&
          e.target.closest('.wm-frame')&&e.clientX>=this.box.getBoundingClientRect().right-12){
          if(!this.edge)this.edge=setTimeout(()=>{
            this.edge=0;
            if(this.full&&!this.disposed&&!this.picker&&!this.reviewing&&!this.earth.pointer)this.drawer(true);
          },230);
        }else this.cancelEdge();
      };
      this.box.onpointerleave=()=>this.cancelEdge();
      this.box.onfocusin=()=>this.awake();
      this.frame.addEventListener('pointerdown',e=>{
        if(this.full&&this.drawerOpen&&!this.picker&&!e.target.closest(target+',button,.oc-menu'))this.drawer(false);
      });
      this.box.onpointerenter=()=>this.hold();
      map.onpointerenter=()=>this.hold();
      map.onpointerleave=e=>{if(e.pointerType==='mouse'&&this.source==='hover')this.leave()};
      map.onmousedown=e=>{if(e.button===0&&e.target.closest(target+',.wm-card'))e.preventDefault()};
      map.onclick=e=>{
        const pin=e.target.closest(target);
        if(!pin||!this.frame.contains(pin))return;
        this.locate(pin.dataset.role||(pin.classList.contains('start-mark')?'origin':
          pin.classList.contains('end-mark')?'active':'target'));
      };
      this.list=new OrbitObserveList({root:panel,onInspect:(n,s)=>this.inspect(n,s),stars:this.stars,
        onFilter:area=>{
          this.area=area;if(this.model&&this.layer&&!this.syncing)this.clusters();
        },
        onStars:()=>this.clusters(),onLeave:()=>this.leave(),onPin:n=>this.pin(n),onReset:()=>this.reset()});
      this.history=history;
      this.returnNow=action('wm-return-live',()=>this.exitReview?.(),'返回实时节点');
      this.jumps=el('div','wm-jumps');this.jumps.setAttribute('aria-label','可回看的线路变化');
      this.total=el('span');
      this.shield=el('section','wm-log',
        el('div','wm-loghead',el('h3','','线路变化'),this.total,this.returnNow),
        this.jumps,el('p','','时间以星轨观察到变化的时刻为准'));
      this.shield.hidden=true;this.panel.append(this.shield);
      const p=this.earth;
      p.setPaused(true);
      this.frame.append(p.root);
      p.animate=animate;p.manual=false;p.setDuet(null,false);
      p.setExploration(true,manual=>{
        this.follow.setAttribute('aria-pressed',String(!manual));
        this.follow.title=manual?'恢复跟随 · 双击空白或按 Home':'跟随当前线路';
        this.box.toggleAttribute('data-manual',manual);
        if(!manual&&this.model&&!this.picker)this.flash(this.reviewing?'已回到回看线路':'已恢复跟随');
      });
      this.layer=new OrbitConstellation({earth:p,onSelect:area=>this.chooseArea(area),
        onHover:area=>this.list?.highlightRegion(area)});
      this.beforeOverlay=p.afterOverlay;
      p.afterOverlay=()=>{this.beforeOverlay?.();this.layer?.draw()};
      p.setPaused(false);p.resize();
      this.sync(model);
      // A direct change of region is a request to visit it. Restoring a list
      // or revealing a row from a map label must never steal a manual camera.
      this.list.select.addEventListener('change',()=>{
        const code=this.list.select.value;
        if(known(code))this.visit(code);
        else if(this.earth.explorer?.region)this.earth.resumeFollow();
      },{signal:this.list.abort.signal});
      if(code){
        this.list.filter(code);
        if(known(code)&&!frame)this.visit(code);
      }
      else if(resume){
        this.list.restore(resume.list);
        if(frame)this.priorLens=resume.lens||null;
        else if(resume.lens)p.restoreBookmark(resume.lens);
      }
      if(this.reviewing)this.review(this.reviewing);
      OrbitMotion.play(this.box,[{opacity:.4,translate:'0 5px'},{opacity:1,translate:'0 0'}],200);
    }
    bookmark(){
      return {pinned:this.pinned,list:this.list.bookmark(),distribution:this.distribution,
        lens:this.reviewing?this.priorLens:this.picker?this.picker.prior:this.earth.bookmark()};
    }
    beginPoint(){
      if(this.disposed||this.reviewing)return;
      if(this.picker){this.finishPoint(false);return}
      if(this.full)this.drawer(true);
      this.cancel();this.peek='';this.paint();
      this.originButton.setAttribute('aria-expanded','true');
      this.box.dataset.picking='';
      this.list.panel.inert=true;
      this.dots.disabled=true;
      this.picker=new SessionPoint(this);
      this.onCompare?.();
      this.earth.explorer.pick=q=>this.picker?.pick(q);
      this.clusters();
      this.flash('在地球上单击选点，拖动旋转 · Esc 取消');
    }
    finishPoint(save,focus=true){
      const editor=this.picker;
      if(!editor||save&&editor.save.disabled)return;
      this.picker=null;
      delete this.earth.explorer.pick;delete this.box.dataset.picking;
      this.list.panel.inert=false;this.dots.disabled=false;
      this.originButton.setAttribute('aria-expanded','false');
      editor.destroy();
      if(save){
        const draft=editor.draft;
        const same=OrbitPlaces.same(draft,this.original)&&draft.name===this.original.name;
        this.origin=same?this.original:{...draft,temporary:true};
        this.onOrigin(same?null:this.origin);
        write(this.originButton,startName(this.origin));
        this.originButton.title='选择本次地图起点 · '+this.origin.name;
      }
      this.earth.setRoute(this.origin,this.model.destination,false,true);
      if(!save&&editor.prior)this.earth.restoreBookmark(editor.prior);
      else this.earth.resumeFollow();
      this.paint();
      this.onCompare?.();
      if(focus)this.originButton.focus({preventScroll:true});
      this.flash(save?'本次起点 · '+this.origin.name:'已取消，起点仍为'+this.origin.name);
    }
    toggleDots(on=!this.distribution){
      this.distribution=on;
      this.dots.setAttribute('aria-pressed',String(on));
      if(this.reviewing)this.clusters();else this.paint(false);
    }
    clusters(){
      if(this.disposed||!this.layer)return;
      const m=this.model;
      const inset=this.full?{right:this.drawerOpen?this.panel.offsetWidth+21:0,top:43}:undefined;
      this.layer.sync(m,{visible:this.distribution&&!this.reviewing&&!this.picker,stars:this.stars,filter:this.area||'',inset,
        hover:m.by.get(this.peek)?.code||'',pin:m.by.get(this.pinned)?.code||''});
    }
    chooseArea(area){
      if(this.disposed||this.reviewing||!known(area))return;
      this.cancel();this.peek='';this.source='';
      if(this.full)this.drawer(true);
      this.list.filter(area);
      this.visit(area);
    }
    visit(area){
      if(this.disposed||this.picker||this.reviewing||!known(area))return;
      const [name,lat,lon]=regions[area];
      this.earth.focusRegion({name,lat,lon});
      this.paint(false);
      const group=this.model.groups.find(g=>g.code===area);
      this.flash(name+' · '+(group?.total||0)+' 个节点 · 已筛选，点「跟随」回到航线');
      OrbitMotion.accent(this.list.select);
    }
    speed(down,up){
      write(this.hud.children[1],'↓ '+flow(down));write(this.hud.children[2],'↑ '+flow(up));
    }
    cancelEdge(){clearTimeout(this.edge);this.edge=0}
    awake(){
      if(!this.full||this.disposed)return;
      delete this.box.dataset.quiet;
      if(this.sleep)return;
      this.sleep=setTimeout(()=>{
        this.sleep=0;
        if(!this.full||this.disposed)return;
        if(this.drawerOpen||this.box.querySelector('.wm-tool:hover,.wm-card:hover,.wm-strip:hover,:focus-visible'))return;
        if(this.moved){this.moved=false;this.awake();return}
        this.box.dataset.quiet='';
      },2850);
    }
    immerse(on){
      if(!!this.full===on)return;
      if(this.picker)this.finishPoint(false,false);
      this.full=on;this.showList.hidden=this.hud.hidden=!on;
      this.box.toggleAttribute('data-full',on);
      clearTimeout(this.sleep);this.sleep=0;delete this.box.dataset.quiet;
      this.drawer(false);
      this.earth.resize();
      if(on)this.awake();
      OrbitMotion.change(this.frame);
    }
    drawer(on,focus=false){
      if(this.disposed)return;
      this.cancelEdge();
      if(this.picker&&!on)this.finishPoint(false,focus);
      this.drawerOpen=this.full&&!!on;
      this.box.toggleAttribute('data-panel',!!this.drawerOpen);
      this.showList.setAttribute('aria-expanded',String(!!this.drawerOpen));
      this.panel.inert=!!this.full&&!this.drawerOpen;
      if(this.drawerOpen){
        this.awake();
        OrbitMotion.play(this.panel,[{translate:'14px 0',opacity:.48},{translate:'0 0',opacity:1}],200);
        if(focus){if(this.reviewing)this.returnNow.focus({preventScroll:true});else this.list.focus()}
      }else if(this.full&&(focus||this.panel.contains(document.activeElement)))this.showList.focus({preventScroll:true});
      this.clusters();
    }
    tripLog(){
      const h=this.history;
      if(!h||!h.current||!h.frames.length)return;
      // Reuse rows while moving inside a segment. Only materialize the
      // neighbourhood of a very busy period, never 900 simultaneous buttons.
      h.flush();
      const all=h.frames,index=h.index(),keys=[0,...h.events],segment=h.segment(index)+1;
      const total=keys.length,first=Math.max(0,Math.min(total-17,segment-8)),last=Math.min(total,first+17);
      write(this.total,(total-1)+' 次切换');
      const token=[total,first,all[0].t,all[keys.at(-1)]?.t].join('|');
      if(this.segments!==token){
        this.segments=token;
        const focus=this.jumps.contains(document.activeElement)?document.activeElement.dataset.when:null;
        const rows=[];
        for(let k=first;k<last;k++){
          const start=all[keys[k]],end=keys[k+1]??all.length;
          const name=el('b','',start.label);
          const title=start.active?(start.destination?.name||'地区未确定'):modeName(start.mode);
          const item=action('wm-segment',()=>{
            const i=h.frames.indexOf(start);
            if(i>=0){h.flush();h.select(i)}
          },el('span','wm-when',showTime(start.at)),
            el('span','wm-leg',name,el('span','',modeName(start.mode)+(start.active?' · '+title:''))),
            el('span','wm-leg-delay',start.active&&start.ms>0?metric(start.ms):'—'));
          item.dataset.when=String(start.t);item.dataset.leg=String(k);
          item.title=showTime(start.at)+' · '+start.label+' · '+title+
            (end<all.length?' · 至 '+showTime(all[end].at):'');
          item.setAttribute('aria-label','跳到 '+item.title);
          rows.push(item);
        }
        this.jumps.replaceChildren(...rows);
        if(focus!=null)(rows.find(r=>r.dataset.when===focus)||rows[segment-first])?.focus({preventScroll:true});
        this.leg=null;
      }
      if(this.leg!==segment){
        this.leg=segment;
        const item=this.jumps.children[segment-first];
        this.jumps.querySelector('[aria-current]')?.removeAttribute('aria-current');
        item?.setAttribute('aria-current','step');
        item?.scrollIntoView({block:'nearest',inline:'nearest'});
      }
    }
    review(frame){
      if(this.picker)this.finishPoint(false,false);
      const before=this.reviewing;
      if(frame&&!before){
        this.priorLens=this.earth.bookmark();
        if(this.priorLens)this.earth.resumeFollow();
      }
      this.cancel();this.quiet();this.peek='';this.reviewing=frame;
      this.shield.hidden=!frame;
      for(const child of this.panel.children)if(child!==this.shield)child.inert=!!frame;
      this.box.toggleAttribute('data-review',!!frame);
      this.dots.disabled=!!frame;
      this.originButton.disabled=!!frame;
      this.earth.setRoute(this.origin,frame?frame.destination:this.model.destination,false,true);
      this.paint();
      if(frame)this.tripLog();
      else{
        this.jumps.replaceChildren();this.segments=null;
        if(before&&this.priorLens)this.earth.restoreBookmark(this.priorLens);
        this.priorLens=null;
      }
    }
    marks(){
      return {active:this.model.active,pin:this.pinned,peek:this.peek};
    }
    sync(model){
      if(this.disposed)return;
      const old=this.model;
      this.model=model;
      let message='';
      if(old&&(old.active!==model.active||old.mode!==model.mode)){
        this.cancel();this.peek='';
        message=model.active?(this.earth.manual?'线路已更新 · 视角保持不变':'已跟随当前线路'):'已更新为'+modeName(model.mode);
        if(!this.reviewing)OrbitMotion.change(this.left.root,-5);
      }
      this.previous=model.last||'';
      if(this.pinned&&(!model.by.has(this.pinned)||model.active===this.pinned)){
        message=model.active===this.pinned?'对照节点已成为当前线路':'对照节点已移出列表';
        this.pinned='';
      }
      if(this.peek&&!model.by.has(this.peek)){this.cancel();this.peek=''}
      if(this.next&&!model.by.has(this.next))this.cancel();
      this.syncing=true;this.list.sync(model.rows,this.marks());this.syncing=false;
      if(this.reviewing){
        if(!old)this.earth.setRoute(this.origin,this.reviewing.destination,false,false);
        else this.tripLog();
        return;
      }
      this.earth.setRoute(this.picker?.draft||this.origin,model.destination,false,!!old);
      this.paint(!!old);
      if(message)this.flash(message);
    }
    flash(message){
      clearTimeout(this.cue);
      this.toast=message;write(this.note,message);
      this.note.dataset.event='';
      this.cue=setTimeout(()=>this.quiet(),2300);
    }
    quiet(){
      clearTimeout(this.cue);
      this.toast='';
      delete this.note.dataset.event;
      write(this.note,this.hint||'');
    }
    cancel(){
      clearTimeout(this.timer);this.timer=0;this.leaving=false;this.next='';
    }
    hold(){if(this.leaving)this.cancel()}
    inspect(name,source){
      if(this.disposed||this.reviewing||this.pinned||!this.model?.by.has(name))return;
      this.cancel();
      if(name===this.peek){this.source=source;return}
      const apply=()=>{
        this.cancel();
        if(this.disposed||this.pinned||!this.model.by.has(name))return;
        this.source=source;this.peek=name;
        this.quiet();this.paint();
      };
      if(source==='hover'){
        const now=performance.now(),rushing=now-(this.lastHover??-Infinity)<94;
        this.lastHover=now;this.next=name;this.timer=setTimeout(apply,rushing?153:83);
      }else apply();
    }
    leave(){
      if(this.disposed||this.pinned)return;
      this.cancel();
      if(!this.peek)return;
      // A pointer or focus may move directly from the list to a map pin.
      this.leaving=true;
      this.timer=setTimeout(()=>{
        this.cancel();
        if(!this.disposed&&!this.pinned){this.peek='';this.paint()}
      },165);
    }
    pin(name){
      if(this.disposed||this.reviewing||!this.model.by.has(name))return;
      if(name===this.model.active){
        this.reset();this.flash('这是当前线路');return;
      }
      this.cancel();this.quiet();this.peek='';this.pinned=name;
      this.paint();OrbitMotion.accent(this.right.root);
      this.onCompare?.();
    }
    reset(){
      if(this.disposed)return;
      this.cancel();this.quiet();this.pinned=this.peek='';this.source='';
      this.paint();
      this.onCompare?.();
    }
    locate(role){
      if(this.disposed)return;
      if(this.picker){this.picker.query.focus({preventScroll:true});return}
      this.hold();
      if(role==='origin'){
        this.earth.home(true);
        this.flash('起点沿用地图设置 · '+this.origin.name);
        return;
      }
      if(this.reviewing){this.exitReview?.();return}
      if(this.full)this.drawer(true);
      const name=role==='active'?this.model.active:this.pinned||this.peek;
      if(!name||!this.model.by.has(name)){this.list.focus();return}
      if(role==='target'&&name!==this.model.active)this.pin(name);
      if(this.list.reveal(name,true)!==false)OrbitMotion.accent(role==='active'?this.left.root:this.right.root);
    }
    paint(smooth=true){
      const m=this.model,proposed=this.pinned||this.peek;
      const frame=this.reviewing;
      write(this.hud.children[0],(frame?'回看 · ':'')+(frame||m).label);
      if(frame){
        this.earth.setDuet(null,smooth);this.marker='';
        this.recent.hidden=true;write(this.mode,'回看 · '+modeName(frame.mode));
        update(this.left,'回看 · '+showTime(frame.at),frame.label,
          frame.destination?.name||(frame.active?'地区未知':'无固定出口'),frame.active?metric(frame.ms):'','返回实时');
        this.left.root.disabled=false;
        update(this.right,'当时流量','↓ '+flow(frame.down),'↑ '+flow(frame.up),'','返回实时');
        this.right.root.removeAttribute('data-chosen');
        this.pulse?.show('','');this.clusters();
        write(this.note,'回看本次记录 · 选择右侧线路跳转，按 Esc 返回实时');this.note.title=this.note.textContent;
        return;
      }
      const active=m.by.get(m.active),other=proposed!==m.active?m.by.get(proposed):null;
      const dest=point(other);
      this.list.mark(this.marks());
      if((dest?.code||'')!==(this.marker||'')){
        this.earth.setDuet(dest,smooth);
        this.marker=dest?.code||'';
      }
      if(dest&&this.earth.explorer?.region&&smooth&&!this.picker&&this.shown!==other?.name)
        this.earth.resumeFollow();
      write(this.mode,modeName(m.mode));
      const prev=m.by.get(this.previous);
      this.recent.hidden=!prev;
      this.recent.title=prev?'对照上条线路 · '+prev.name:'';
      this.recent.setAttribute('aria-label',this.recent.title||'上条线路');
      update(this.left,active?'当前线路':'当前策略',m.label,
        active?info(active):'无固定出口',active?metric(active.ms):'',
        active?detail(active)+' · 在列表中定位':m.label);
      this.left.root.disabled=!active;
      update(this.right,this.pinned?'已锁定对照':other?'正在预览':'对照线路',
        other?.name||'浏览节点',other?info(other):'悬停或按 ↑ ↓ 预览',
        other?metric(other.ms):'',other?detail(other)+' · 在列表中定位':'搜索节点');
      this.right.root.toggleAttribute('data-chosen',!!this.pinned);
      this.pulse?.show(active?.name||'',other?.name||'');
      for(const [card,row] of [[this.left,active],[this.right,other]]){
        const text=row&&this.pulse?.summary(row.name);
        if(text)card.root.title+=' · '+text;
      }
      this.clusters();
      const dist=dest?Math.round(Geo.distance(this.origin,dest)).toLocaleString('zh-CN')+' km':'';
      this.hint=other?(dest?dist+' · '+(other.source==='按名称推测'?'按名称推测':'地区示意'):
          other.conflict?'地区信息冲突，未绘制对照线':'地区未知，未绘制对照线')+
          (this.pinned?this.onCompare?' · 点击卡片定位':' · 仅供对照':' · 点击锁定'):
        m.truncated?'部分节点超出显示上限':
        !m.rows.length?'暂无可显示的节点':
        active&&!m.destination?'当前节点地区不确定，可预览其他线路':
        !active?'当前没有固定出口，可预览地区航线':this.distribution?'点数字筛选地区 · 悬停预览，点击锁定对照':'点击地名定位节点，点击列表锁定对照';
      if(!this.toast)write(this.note,this.hint);
      this.note.title=this.hint;
      if(smooth&&this.shown!==(other?.name||''))OrbitMotion.change(this.right.root,5);
      this.shown=other?.name||'';
    }
    destroy(){
      if(this.disposed)return;
      this.disposed=true;
      this.cancel();this.cancelEdge();clearTimeout(this.cue);clearTimeout(this.sleep);
      const p=this.earth;
      p.afterOverlay=this.beforeOverlay;
      this.picker?.destroy();this.picker=null;
      p.setExploration(false);
      this.layer?.destroy();this.layer=null;
      this.pulse?.unbind();
      this.list.destroy();
      p.setPaused(true);p.animate=false;
      this.home.append(p.root);
      p.leaveDuet(false);p.setPaused(false);p.resize();
      this.box.remove();
      this.history=this.reviewing=this.priorLens=this.model=this.list=null;
      this.onCompare=null;
      this.next=this.source=this.pinned=this.peek=this.previous=this.shown='';
    }
  };
})();
