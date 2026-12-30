'use strict';

// The host owns the controller, credentials and polling.
// The consent dialog owns the ticket. Its first accepted result becomes a
// normal workspace in the main window. The offline lesson never has a ticket.
const OrbitObserver=(()=>{
  const make=(tag,cls,...children)=>{
    const el=document.createElement(tag);
    if(cls)el.className=cls;
    el.append(...children);
    return el;
  };
  const vector=(tag,attrs={})=>{
    const el=document.createElementNS('http://www.w3.org/2000/svg',tag);
    for(const [key,value] of Object.entries(attrs))el.setAttribute(key,value);
    return el;
  };
  const icon=name=>{
    const el=vector('svg',{'aria-hidden':'true'});
    el.append(vector('use',{href:'#ic-'+name}));
    return el;
  };
  const button=(cls,label,handler,symbol)=>{
    const el=make('button',cls);
    el.type='button';
    if(symbol)el.append(icon(symbol));
    el.append(label);
    el.onclick=handler;
    return el;
  };
  const put=(el,value)=>{
    if(el.textContent!==value)el.textContent=value;
  };
  const clock=date=>date.toLocaleTimeString('zh-CN',{hour12:false});
  const rate=value=>TrafficChart.format(value).join(' ').trim();
  const safeText=value=>typeof value==='string'?value.trim():'';
  // Draw on traffic messages only. Break the traces across missing samples.
  class RatePlot {
    constructor(){
      this.samples=[];
      this.heading=make('span','ob-period','最近 30 秒');
      this.values=['下载','上传'].map(name=>make('div','ob-rate',
        make('span','',icon('arrow'),name),make('b','','—'),make('small')));
      this.svg=vector('svg',{class:'ob-graph',viewBox:'0 0 500 120',preserveAspectRatio:'none','aria-hidden':'true'});
      const defs=vector('defs');
      this.svg.append(defs);
      this.traces=['down','up'].map(name=>{
        const id='ob-'+name;
        const gradient=vector('linearGradient',{id,x1:0,y1:0,x2:0,y2:1});
        const color='var(--'+(name==='down'?'cyan':'purple')+')';
        for(const [offset,opacity] of [[0,.26],[1,.01]])
          gradient.append(vector('stop',{offset,'stop-color':color,'stop-opacity':opacity}));
        defs.append(gradient);
        const area=vector('path',{fill:'url(#'+id+')',stroke:'none'});
        const line=vector('path',{stroke:color,'vector-effect':'non-scaling-stroke'});
        const point=vector('circle',{fill:color,r:3,stroke:'none'});
        this.svg.append(area,line,point);
        return {area,line,point};
      });
      this.hint=make('span','ob-placeholder','等待内核上报流量');
      this.peak=make('span','ob-peak');
      this.cursor=make('span','ob-cursor');
      this.cursor.hidden=true;
      this.svg.style.visibility='hidden';
      this.field=make('div','ob-field',this.svg,this.peak,this.cursor,this.hint);
      this.field.tabIndex=0;
      this.field.setAttribute('role','group');
      this.field.setAttribute('aria-label','最近 30 秒的下载和上传速率。用左右键查看各次采样，按 End 返回实时数据。');
      const readout=make('span','ob-readout');
      readout.setAttribute('role','status');
      this.field.append(readout);
      this.field.onpointermove=e=>{
        const box=this.field.getBoundingClientRect(),last=this.samples.at(-1);
        if(!last||!box.width)return;
        const t=last.t-30000*(1-(e.clientX-box.left)/box.width);
        const near=this.samples.reduce((a,b)=>Math.abs(b.t-t)<Math.abs(a.t-t)?b:a);
        this.inspect(Math.abs(near.t-t)<1500?near:null);
      };
      this.field.onpointerleave=()=>this.inspect(null);
      this.field.onblur=()=>this.inspect(null);
      this.field.onkeydown=e=>{
        if(!['ArrowLeft','ArrowRight','End','Home'].includes(e.key))return;
        e.preventDefault();
        const list=this.samples,idx=this.focus?list.indexOf(this.focus):list.length;
        if(e.key==='Home')this.inspect(list[0]);
        else if(e.key==='End')this.inspect(null);
        else this.inspect(list[Math.max(0,idx+(e.key==='ArrowLeft'?-1:1))]);
        const selected=this.focus||list.at(-1);
        put(readout,selected?clock(selected.date)+'，下载 '+rate(selected.values[0])+'，上传 '+rate(selected.values[1]):'暂无采样');
      };
      this.root=make('div','ob-panel ob-traffic',
        make('div','ob-caption',icon('signal'),make('h3','','实时流量'),this.heading),
        make('div','ob-rates',...this.values),this.field,
        make('div','ob-axis',make('span','','30 秒前'),make('span','','15 秒前'),make('span','','现在')));
    }
    inspect(point){
      this.focus=point||null;
      this.cursor.hidden=!point;
      const latest=this.samples.at(-1);
      if(point)this.cursor.style.left=(100-(latest.t-point.t)/300)+'%';
      put(this.heading,point?'采样于 '+clock(point.date):'最近 30 秒');
      const show=point||latest;
      this.values.forEach((el,i)=>{
        const [n,unit]=TrafficChart.format(show?.values[i]);
        put(el.children[1],n);
        put(el.children[2],unit);
      });
    }
    sample(down,up){
      if(![down,up].every(v=>Number.isSafeInteger(v)&&v>=0))return;
      const t=performance.now(),list=this.samples;
      list.push({t,date:new Date(),values:[down,up]});
      while(t-list[0].t>30000||list.length>128)list.shift();
      clearTimeout(this.timeout);
      this.timeout=setTimeout(()=>{
        this.samples=[];
        this.inspect(null);
        this.svg.style.visibility='hidden';
        put(this.peak,'');
        put(this.hint,'流量上报暂停，等待新数据');
        this.hint.hidden=false;
      },5000);
      this.hint.hidden=true;
      this.svg.style.visibility='visible';
      this.inspect(list.includes(this.focus)?this.focus:null);
      const peak=list.reduce((max,p)=>Math.max(max,...p.values),0);
      put(this.peak,'峰值 '+rate(peak));
      this.traces.forEach(({area,line,point},i)=>{
        let path='',fill='',start='',last='',y;
        for(let k=0;k<list.length;k++){
          const p=list[k],x=(498-(t-p.t)*496/30000).toFixed(1);
          y=(117-100*p.values[i]/(peak||1)).toFixed(1);
          if(!k||p.t-list[k-1].t>2500){
            if(k)fill+='L'+last+',120L'+start+',120Z';
            path+='M';fill+='M';start=x;
          }else{path+='L';fill+='L'}
          path+=x+','+y;fill+=x+','+y;last=x;
        }
        area.setAttribute('d',fill+'L'+last+',120L'+start+',120Z');
        line.setAttribute('d',path);
        point.setAttribute('cx',last);
        point.setAttribute('cy',y);
      });
    }
    dispose(){
      clearTimeout(this.timeout);
      this.samples=[];
      this.focus=null;
    }
  }

  return class OrbitObserver {
    constructor({post,notify,origin,earth,restore,allowed,pipe=false,demo=false,owner=null}){
      this.post=post;
      this.ownFeed=owner;
      this.owned=null;
      this.canPipe=pipe;
      this.usePipe=pipe;
      this.demo=demo;
      this.notify=notify;
      this.origin=origin;
      this.earth=earth;
      this.restore=restore;
      this.allowed=allowed;
      this.nextId=0;
      this.requestId=0;
      this.hide=()=>{if(document.hidden)this.close()};
      this.leave=()=>this.close();
    }
    get isOpen(){return !this.clearing&&!!this.dialog&&(this.dialog.open||this.dialog.isConnected&&this.dialog.dataset.stage==='live')}
    permitted(){return !document.hidden&&(this.owned?this.owned.valid():this.allowed())}
    // The observer ticket always stays zero in an owned session. There is
    // no second controller or polling loop and closing cannot stop the core.
    openOwned(where='home'){
      if(this.demo||this.training||this.dialog||this.requestId||this.owned||!this.ownFeed||
         document.hidden||document.querySelector('dialog[open]'))return false;
      const owned=new OrbitStudio.Owned(this,this.ownFeed);
      if(!owned.valid())return false;
      this.owned=owned;
      this.focusBefore=document.activeElement;
      document.addEventListener('visibilitychange',this.hide);
      window.addEventListener('pagehide',this.leave);
      this.dashboard();
      owned.launch(where);
      return true;
    }
    syncOwned(){this.owned?.sync()}
    practice(){
      if(this.dialog||document.querySelector('dialog[open]'))return false;
      this.training=true;
      if(!this.permitted()){this.training=false;return false}
      this.demo=true;
      this.focusBefore=document.activeElement;
      document.addEventListener('visibilitychange',this.hide);
      window.addEventListener('pagehide',this.leave);
      this.dashboard();
      this.studio.lesson.prime();
      return true;
    }
    open(){
      if(this.dialog||!this.permitted()||document.querySelector('dialog[open]'))return false;
      this.focusBefore=document.activeElement;
      this.prompt();
      document.addEventListener('visibilitychange',this.hide);
      window.addEventListener('pagehide',this.leave);
      return true;
    }
    prompt(error=''){
      const dialog=make('dialog');
      dialog.id='observerDialog';
      dialog.setAttribute('aria-labelledby','ob-title');
      this.dialog=dialog;
      if(!error)this.usePipe=this.canPipe;
      dialog.oncancel=e=>{e.preventDefault();this.close()};
      dialog.onclose=()=>{if(this.dialog===dialog)this.close()};
      dialog.onkeydown=e=>{
        e.stopPropagation();
        if(e.defaultPrevented||e.isComposing||e.keyCode===229)return;
        if(e.key==='F5')e.preventDefault();
      };
      dialog.onclick=e=>{
        if(e.target!==dialog)return;
        const box=dialog.getBoundingClientRect();
        if(e.clientX<box.left||e.clientX>box.right||e.clientY<box.top||e.clientY>box.bottom)this.close();
      };
      document.getElementById('shell').append(dialog);
      this.ask(error);
      dialog.showModal();
    }
    discard(){
      const view=this.dialog;
      if(!view)return;
      view.oncancel=view.onclose=view.onkeydown=view.onclick=null;
      if(view.open)view.close();
      view.remove();view.replaceChildren();this.dialog=null;
    }
    workspace(){
      this.discard();
      const root=make('main','st-main');
      root.id='observerDialog';
      root.dataset.stage='live';
      root.dataset.integrated='';
      root.toggleAttribute('data-lesson',!!this.training);
      root.toggleAttribute('data-owned',!!this.owned);
      root.setAttribute('aria-label',this.owned?'星轨独立代理星图':this.training?'离线星图体验':'只读监控 Clash Verge');
      root.onkeydown=e=>{
        e.stopPropagation();
        if(e.defaultPrevented||e.isComposing||e.keyCode===229)return;
        if(e.repeat&&['Escape','i','I','F5'].includes(e.key)){e.preventDefault();return}
        if(this.studio?.key(e)){e.preventDefault();return}
        if(e.key==='/'&&this.watch&&!e.altKey&&!e.metaKey&&!e.ctrlKey&&
           !e.target.closest('input,select,textarea')){
          e.preventDefault();if(this.chronicle?.current)this.chronicle.live();
          if(this.studio?.full)this.watch.drawer(true);
          if(this.watch.picker)this.watch.picker.query.focus();else this.watch.list.focus();
          return;
        }
        if(e.key==='F5'){e.preventDefault();this.refresh()}
      };
      this.dialog=root;
      document.getElementById('shell').append(root);
    }
    ask(error=''){
      const title=make('h2','','查看 Clash Verge 运行状态');
      title.id='ob-title';
      const intro=make('p');
      const channel=make('div','ob-channels');
      channel.hidden=!this.canPipe;
      channel.setAttribute('role','group');
      channel.setAttribute('aria-label','选择一种本次读取方式');
      const pipe=button('ob-pipe','Windows 管道',()=>choose(true),'signal');
      const http=button('ob-http','本机 HTTP',()=>choose(false),'world');
      const choose=usePipe=>{
        if(this.requestId)return;
        this.usePipe=usePipe;
        pipe.setAttribute('aria-pressed',String(usePipe));
        http.setAttribute('aria-pressed',String(!usePipe));
        put(intro,usePipe?'通过已运行的 Clash Verge 本机管道读取节点、模式、已有测速和实时流量。无需读取配置文件或开启 HTTP。':
          '从 Clash Verge 运行配置中读取本机控制器地址和认证字段，用于查看节点、模式、已有测速和实时流量。');
      };
      channel.append(pipe,http);
      choose(this.canPipe&&this.usePipe);
      intro.id='ob-scope';
      const reason=make('div','ob-error',error);
      reason.hidden=!error;
      reason.setAttribute('role','alert');
      const cancel=button('secondary','取消',this.leave);
      cancel.autofocus=true;
      const allow=button('primary',error?'重新允许本次读取':'仅本次允许',e=>this.start(e.currentTarget),'arrow');
      const note=make('div','ob-note',
        make('div','',icon('shield'),make('div','',make('strong','','仅访问本机'),
          make('p','','不导入订阅、不测速、不切换节点，也不修改系统代理。'))),
        make('div','',icon('close'),make('div','',make('strong','','关闭或隐藏即停止'),
          make('p','','数据仅在此窗口内展示，不写入星轨历史。'))));
      this.dialog.dataset.stage='ask';
      this.dialog.removeAttribute('data-exploring');
      this.dialog.setAttribute('aria-describedby','ob-scope');
      this.dialog.replaceChildren(
        make('div','ob-head',make('span','ob-badge',icon('signal')),'只读监控',make('span','ob-tag','仅限本次')),
        make('div','ob-consent',title,channel,intro,note,reason),
        make('div','ob-actions',cancel,allow));
      this.ui={allow,cancel,channel};
      if(this.isOpen)cancel.focus({preventScroll:true});
    }
    start(control){
      if(!this.isOpen||this.requestId||!control||this.ui.allow!==control)return;
      if(!this.permitted()){this.close();return}
      const id=this.requestId=++this.nextId;
      const {allow,cancel}=this.ui;
      allow.disabled=true;
      for(const el of this.ui.channel.children)el.disabled=true;
      allow.setAttribute('aria-busy','true');
      allow.textContent='正在读取…';
      cancel.focus({preventScroll:true});
      this.arm();
      try{this.post({type:'observer',action:this.usePipe?'startPipe':'start',requestId:id,confirmed:true})}
      catch{this.fail('无法访问本机控制器，请稍后再试。')}
    }
    arm(){
      clearTimeout(this.watchdog);
      this.watchdog=setTimeout(()=>this.fail('本机控制器没有及时回复，已停止监控。'),20000);
    }
    refresh(){
      if(this.owned){this.owned.refresh();return}
      if(this.training){
        if(this.studio?.lesson&&this.permitted())this.studio.lesson.refresh();
        return;
      }
      if(!this.isOpen||!this.requestId||!this.plot||this.ui.refresh.disabled)return;
      if(!this.permitted()){this.close();return}
      this.ui.refresh.disabled=true;
      this.ui.refresh.setAttribute('aria-busy','true');
      put(this.ui.time,'正在更新…');
      try{this.post({type:'observer',action:'refresh',requestId:this.requestId})}
      catch{this.fail('无法刷新本机控制器状态，已停止监控。')}
    }
    receive(m){
      if(m?.type!=='observerState'&&m?.type!=='observerTraffic')return false;
      if(!this.isOpen||!this.requestId||m.requestId!==this.requestId)return true;
      if(!this.permitted()){this.close();return true}
      if(m.type==='observerTraffic'){
        this.traffic(m.down,m.up);
        return true;
      }
      if(m.active===false){
        this.fail(safeText(m.error)||'本次监控已停止。',false);
        return true;
      }
      const d=m.data;
      if(m.active!==true||!d||d.Error||m.error||!Array.isArray(d.Regions)||!['global','rule','direct'].includes(d.Mode)){
        this.fail('控制器返回的数据不完整，已停止监控。');
        return true;
      }
      this.arm();
      if(!this.plot)this.dashboard();
      this.render(d);
      return true;
    }
    traffic(down,up){
      if(!this.plot||![down,up].every(v=>Number.isSafeInteger(v)&&v>=0))return;
      this.plot.sample(down,up);
      if(!this.owned||this.owned.fresh)this.chronicle?.sample(down,up);
      this.studio?.rate(down,up);
    }
    dashboard(){
      if(this.workspace)this.workspace();
      const title=make('h2','','Clash Verge');
      title.id='ob-title';
      const stop=button('ob-stop',this.demo?'退出演示':'结束监控',this.leave,'close');
      const explore=button('ob-explore','节点地图',()=>this.watch?this.back():this.explore(''),'world');
      explore.setAttribute('aria-expanded','false');
      const refresh=button('ob-refresh','刷新',()=>this.refresh(),'refresh');
      refresh.title='仅读取最新状态，不发起测速';
      const time=make('time');
      const head=make('div','ob-head',make('span','ob-badge',icon('signal')),title,
        make('span','ob-tag',this.demo?'离线模拟':this.usePipe?'管道只读':'HTTP 只读'),time,explore,refresh,stop);
      const sky=make('div','ob-sky');
      sky.inert=true;
      sky.setAttribute('aria-hidden','true');
      const mode=make('span','ob-mode'),node=make('h3'),route=make('p','ob-route');
      const label=make('span'),more=make('summary','','查看完整信息');
      const longName=make('b'),longRoute=make('p');
      const detail=make('div','ob-detail',longName,longRoute);
      detail.tabIndex=0;
      const full=make('details','ob-full',more,make('div','ob-overlay',detail,button('ob-fold','收起',()=>this.collapse(),'close')));
      full.ontoggle=()=>{if(full.open)detail.focus({preventScroll:true})};
      const latency=make('b'),tun=make('b'),port=make('b');
      const stats=make('div','ob-stats',
        make('div','',make('span','','上次测速'),latency),
        make('div','',make('span','','混合端口'),port),
        make('div','',make('span','','TUN'),tun));
      const hero=make('div','ob-hero',sky,make('div','ob-summary',
        make('div','ob-mode-line',mode,label,full),node,route,stats));
      const count=make('span'),list=make('div','ob-list');
      list.tabIndex=0;
      list.setAttribute('role','region');
      list.setAttribute('aria-label','地区分组的已有测速记录');
      const labels=make('div','ob-cols',make('span','','地区示意'),make('span','','有延迟 / 总数'),make('span','','最低记录'));
      const groups=make('div','ob-panel ob-groups',
        make('div','ob-caption',icon('world'),make('h3','','节点地区'),count),labels,list);
      const core=make('span','ob-core');
      const info=make('span');
      const foot=make('div','ob-foot',icon('shield'),info,core);
      this.plot=new RatePlot();
      this.ui={head,stop,refresh,time,explore,info,sky,mode,node,route,label,full,longName,longRoute,latency,tun,port,count,labels,list,core};
      this.stars=new Set();
      this.pulse=new OrbitPulse();
      this.chronicle=new OrbitChronicle({onSeek:f=>this.seek(f)});
      this.dialog.dataset.stage='live';
      this.dialog.removeAttribute('aria-describedby');
      this.dialog.replaceChildren(head,hero,make('div','ob-bottom',this.plot.root,groups),this.chronicle.root,foot);
      if(this.dialog.hasAttribute('data-integrated'))this.studio=new OrbitStudio(this);
      this.size=new ResizeObserver(()=>this.overflow());
      this.size.observe(node);
      (this.studio?.home||stop).focus({preventScroll:true});
    }
    startPoint(){return this.sessionOrigin||this.origin()}
    explore(code=''){
      if(this.watch||!this.model||!this.saved||!this.isOpen||!this.permitted()||!this.ui?.sky)return;
      if(this.ui.full.open)this.collapse();
      this.dialog.dataset.exploring='';
      const b=this.ui.explore;
      b.setAttribute('aria-expanded','true');
      if(!this.studio)b.replaceChildren(icon('undo'),'流量概况');
      b.focus({preventScroll:true});
      this.watch=new OrbitWatchMap({parent:this.dialog,earth:this.earth,origin:this.startPoint(),
        original:this.origin(),onOrigin:point=>{
          this.sessionOrigin=point;this.mapReturn=null;this.present(this.chronicle.current);
        },
        animate:this.saved.animate,home:this.ui.sky,model:this.model,code,resume:this.mapReturn,
        stars:this.stars,pulse:this.pulse,frame:this.chronicle.current,
        history:this.chronicle,exitReview:()=>this.chronicle.live(),onCinema:this.studio?()=>this.studio.go('immersive'):null,
        onCompare:this.owned?()=>this.owned?.update():null});
      this.owned?.bind(this.watch);
      this.mapReturn=null;
      this.studio?.navState();this.studio?.flow();
    }
    back(closing=false){
      if(!this.watch)return;
      const w=this.watch;this.watch=null;
      this.owned?.unbind();
      const b=this.ui.explore;
      this.dialog?.removeAttribute('data-exploring');
      if(!closing)this.mapReturn=w.bookmark();
      w.destroy();
      if(closing)return;
      if(!this.studio)b.replaceChildren(icon('world'),'节点地图');
      b.setAttribute('aria-expanded','false');
      this.studio?.immerse(false);
      const f=this.chronicle?.current;
      this.map(this.startPoint(),f?f.destination:this.model.destination);
      this.owned?.update();
      this.studio?.flow();
      b.focus({preventScroll:true});
      this.overflow();
    }
    seek(frame){
      if(!this.ui?.node||!this.model)return;
      this.present(frame);
      if(this.watch)this.watch.review(frame);
      else this.map(this.startPoint(),frame?frame.destination:this.model.destination);
      this.studio?.label(frame);
      this.owned?.update();
    }
    collapse(){
      const full=this.ui.full;
      full.open=false;
      full.firstElementChild.focus({preventScroll:true});
    }
    overflow(){
      const ui=this.ui;
      if(!ui?.full)return;
      ui.full.hidden=ui.node.scrollWidth<=ui.node.clientWidth&&ui.route.scrollWidth<=ui.route.clientWidth;
      if(ui.full.hidden)ui.full.open=false;
    }
    render(data){
      const ui=this.ui;
      put(ui.time,'更新于 '+clock(new Date()));
      if(!this.owned&&ui.refresh.getAttribute('aria-busy')){
        ui.refresh.removeAttribute('aria-busy');
        this.cooldown=setTimeout(()=>{ui.refresh.disabled=false},1000);
      }
      const model=this.model=OrbitWatchMap.snapshot(data,this.model);
      this.pulse.sample(model);
      for(const name of this.stars)if(!model.by.has(name))this.stars.delete(name);
      this.chronicle.status(model);
      this.summaryData={rule:safeText(data.RuleSummary),raw:data.Node,delay:data.ActiveDelay};
      // A comparison cancelled by an intervening snapshot cannot reappear
      // when a deleted node is recreated with the same display name.
      const pin=this.mapReturn?.pinned;
      if(pin&&(pin===model.active||!model.by.has(pin)))this.mapReturn.pinned='';
      const f=this.chronicle.current;
      this.actualStats={tun:data.Tun?'已开启':'已关闭',
        port:Number.isInteger(data.MixedPort)&&data.MixedPort>0&&data.MixedPort<=65535?String(data.MixedPort):'—'};
      if(!f)this.present(null);
      put(ui.core,this.training?'示例数据':data.Version?(this.owned?'星轨内置引擎 ':'Mihomo ')+data.Version:'');
      if(!this.owned)put(ui.info,(model.truncated?'仅显示部分节点。':'')+(this.demo?'节点、测速和流量均为模拟数据。':
        '只读监控 · 地区为示意，测速目标可能不同。'));
      ui.explore.setAttribute('aria-description','查看 '+model.rows.length+' 个节点的地区和近期记录');
      this.regions(model.groups);
      if(this.watch)this.watch.sync(model);else if(!f||!this.saved)this.map(this.startPoint(),f?f.destination:model.destination);
      this.studio?.label(f);
    }
    present(frame){
      const ui=this.ui,model=frame||this.model;
      const {destination,stamp,guessed,active:leaf,label:active}=model;
      const global=model.mode==='global',rule=model.mode==='rule';
      const direct=model.mode==='direct'||global&&(frame?active==='直接连接':this.summaryData.raw==='DIRECT');
      put(ui.mode,global?'全局模式':rule?'规则模式':'直连模式');
      put(ui.label,frame?'回看 · '+clock(new Date(frame.at)):leaf?'当前节点':'当前策略');
      put(ui.node,active);
      ui.node.title=active;
      const origin=this.startPoint();
      const from=origin?.name?(origin.name+(origin.example?'（示例）':this.sessionOrigin?'（本次）':'')):'我的起点';
      const detail=rule?(!frame&&this.summaryData.rule&&this.summaryData.rule!=='按目标分流'?this.summaryData.rule:'不同目标可能使用不同出口'):
        direct?'不经过代理节点':!leaf?'没有可显示的单一代理出口':
        destination&&Geo.valid(origin)?from+' → '+destination.name+(guessed?' · 按名称推测':' · 地区示意'):'无法确定唯一出口地区';
      put(ui.route,detail);
      ui.route.title=detail;
      put(ui.longName,active);
      put(ui.longRoute,detail);
      this.overflow();
      const delay=frame?frame.ms:this.summaryData.delay;
      const value=leaf&&Number.isInteger(delay)&&delay>0&&delay<=65535?delay+' ms':leaf&&delay===0?'未成功':'—';
      put(ui.latency,value);
      ui.latency.title=stamp?'内核记录于 '+stamp:leaf?'仅展示内核已有的近期记录':'没有单一代理节点';
      setStat(ui.port,frame?'下载':'混合端口',frame?.down);
      setStat(ui.tun,frame?'上传':'TUN',frame?.up);
      function setStat(el,label,n){
        put(el.previousElementSibling,label);
        if(frame)put(el,n==null?'—':rate(n));
      }
      if(!frame&&this.actualStats){put(ui.port,this.actualStats.port);put(ui.tun,this.actualStats.tun)}
    }
    regionButton(code,name){
      const bar=make('i'),amount=make('span'),best=make('b'),status=make('small','','当前');
      const region=make('div','ob-region',make('span','ob-code',code),make('span','',name));
      const stat=make('div','ob-stat',make('span','ob-bar',bar),amount);
      const row=make('button','ob-row',region,stat,best);
      row.type='button';row.dataset.code=code;
      row.onclick=()=>{
        // A removed or re-added region cannot inherit a previous press.
        if(!row.isConnected||this.ui?.regionRows?.get(code)?.row!==row)return;
        if(this.chronicle.current)this.chronicle.live();
        this.explore(code);
      };
      return {row,bar,amount,best,status,region};
    }
    regions(groups){
      const {count,labels,list}=this.ui;
      const key=groups.map(g=>[g.code,g.total,g.measured,g.best,+g.current].join('/')).join('|');
      if(this.ui.groupKey===key)return;
      this.ui.groupKey=key;
      labels.hidden=!groups.length;
      put(count,groups.length?this.model.rows.length+' 个节点':'');
      const focused=list.contains(document.activeElement)?document.activeElement.dataset.code:null;
      const cache=this.ui.regionRows||(this.ui.regionRows=new Map());
      if(!groups.length){
        cache.clear();
        list.replaceChildren(make('p','ob-empty','未发现可识别的地区分组'));
        if(focused)list.focus({preventScroll:true});
        return;
      }
      // Updating a reading must not replace a focused or pressed control.
      // Keep exactly one button per current region, scoped to this session.
      const top=list.scrollTop,active=new Set(groups.map(g=>g.code));
      if(!cache.size)list.replaceChildren();
      for(const [code,entry] of cache)if(!active.has(code)){
        entry.row.remove();cache.delete(code);
      }
      let cursor=list.firstElementChild;
      for(const g of groups){
        if(!cache.has(g.code))cache.set(g.code,this.regionButton(g.code,g.name));
        const item=cache.get(g.code),{row,bar,amount,best,status,region}=item;
        if(item.measured!==g.measured||item.total!==g.total){
          item.measured=g.measured;item.total=g.total;
          bar.style.width=100*g.measured/g.total+'%';
          put(amount,g.measured+' / '+g.total);
          row.title='在地图中浏览 '+g.name+' · '+g.total+' 个节点，'+g.measured+' 个有近期延迟记录';
        }
        if(item.lowest!==g.best){item.lowest=g.best;put(best,g.measured?g.best+' ms':'—')}
        if(item.current!==g.current){
          item.current=g.current;
          if(g.current)region.append(status);else status.remove();
          row.toggleAttribute('data-current',!!g.current);
        }
        if(cursor!==row){
          if(list.moveBefore&&row.parentElement===list)list.moveBefore(row,cursor);
          else list.insertBefore(row,cursor);
        }
        cursor=row.nextElementSibling;
      }
      if(focused){
        const target=cache.get(focused)?.row||list;
        if(document.activeElement!==target)target.focus({preventScroll:true});
      }
      if(list.scrollTop!==top)list.scrollTop=top;
    }
    map(origin,destination){
      const p=this.earth;
      if(!p?.root||p.editor||p.atlas||p.lowMemory||!Geo.valid(origin)){this.release();return}
      // Reuse the single WebGL context, including its existing 2-D fallback.
      // The compact dashboard is inert. Only its local map subview accepts
      // pointer and keyboard input, without a host bridge.
      if(!this.saved){
        const {root,paused,animate,start,end,manual,onProject}=p;
        p.setPaused(true);
        this.saved={parent:root.parentNode,next:root.nextSibling,paused,animate,start,end,
          manual,view:p.view,w:p.w,h:p.h,flat:p.flat,onProject,tab:root.getAttribute('tabindex'),
          aria:root.getAttribute('aria-label'),health:root.getAttribute('data-health')};
        root.removeAttribute('tabindex');
        root.removeAttribute('data-health');
        root.setAttribute('aria-label',this.owned?'星轨节点地图':'只读节点地图');
        p.animate=false;
        p.onProject=null;
        this.ui.sky.append(root);
        p.manual=false;
        p.setRoute(origin,destination,true);
        p.setPaused(false);
      }else p.setRoute(origin,destination,false,true);
      p.animate=this.saved.animate;
      this.ui.sky.classList.toggle('ob-no-route',!destination);
    }
    release(){
      const state=this.saved;
      if(!state)return;
      this.saved=null;
      const p=this.earth;
      p.setPaused(true);
      state.parent.insertBefore(p.root,state.next?.parentNode===state.parent?state.next:null);
      for(const [key,value] of [['tabindex',state.tab],['aria-label',state.aria],['data-health',state.health]]){
        if(value===null)p.root.removeAttribute(key);else p.root.setAttribute(key,value);
      }
      p.setRoute(state.start,state.end,true);
      if(state.manual&&state.flat===p.flat&&state.view&&state.w&&state.h){
        // On the profiles page the original panel measures 0 × 0. Restore its
        // last camera dimensions so the next visible resize scales exactly once.
        p.w=state.w;p.h=state.h;p.view=state.view;p.manual=true;
      }
      p.resize();
      p.animate=state.animate;
      p.onProject=state.onProject;
      p.setPaused(state.paused);
      if(state.paused)p.track.removeAttribute('d');
      else p.overlay();
      this.restore();
    }
    clear(stop){
      this.clearing=true;
      const id=this.requestId;
      this.requestId=0;
      clearTimeout(this.watchdog);
      clearTimeout(this.cooldown);
      this.size?.disconnect();
      this.size=null;
      this.owned?.dispose();this.owned=null;
      this.back(true);this.model=null;this.mapReturn=null;
      this.chronicle?.destroy();this.chronicle=null;
      this.pulse?.destroy();this.pulse=null;
      this.stars?.clear();this.stars=null;
      this.summaryData=this.actualStats=this.sessionOrigin=null;
      this.studio?.destroy();this.studio=null;
      this.plot?.dispose();
      this.plot=null;
      this.ui=null;
      if(stop&&id){
        try{this.post({type:'observer',action:'stop',requestId:id})}
        catch{this.notify?.('未能向星轨发送停止监控的请求。','error')}
      }
      this.release();
      this.clearing=false;
    }
    fail(error,stop=true){
      if(!this.isOpen)return;
      this.clear(stop);
      this.discard();this.prompt(error);
    }
    close(){
      const dialog=this.dialog;
      if(!dialog)return;
      document.removeEventListener('visibilitychange',this.hide);
      window.removeEventListener('pagehide',this.leave);
      this.clear(true);
      this.discard();
      if(this.training){this.training=false;this.demo=false}
      const before=this.focusBefore;this.focusBefore=null;
      if(before?.isConnected&&!document.hidden)before.focus({preventScroll:true});
    }
  };
})();
