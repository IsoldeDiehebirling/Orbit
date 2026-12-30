'use strict';
// Presentation only. A studio uses the existing title bar, one earth, and one
// observer's ephemeral data. It owns no network, storage or host channel.
const OrbitStudio=(()=>{
  const make=(tag,cls,...children)=>{
    const el=document.createElement(tag);el.className=cls;el.append(...children);return el;
  };
  const symbol=name=>{
    const ns='http://www.w3.org/2000/svg',s=document.createElementNS(ns,'svg'),u=document.createElementNS(ns,'use');
    u.setAttribute('href','#ic-'+name);s.setAttribute('aria-hidden','true');s.append(u);return s;
  };
  const button=(cls,name,icon,cb)=>{
    const b=make('button',cls,...(icon?[symbol(icon)]:[]),make('span','',name));
    b.type='button';b.onclick=cb;b.title=name;b.setAttribute('aria-label',name);return b;
  };
  const set=(el,str)=>{if(el.textContent!==str)el.textContent=str};
  const speed=n=>n==null?'—':TrafficChart.format(n).join(' ').trim();

  // Both streaks reference the live, clipped path. No second geometry, GPU
  // surface or per-frame JS. After the last sample the two streaks time out.
  class Light{
    constructor(earth){
      this.earth=earth;this.node=earth.root;
      const target=this.node.querySelector('use.filament')?.parentNode;
      this.lanes=[];
      if(!target)return;
      for(const kind of ['down','up']){
        const lane=document.createElementNS('http://www.w3.org/2000/svg','use');
        lane.setAttribute('href','#route');lane.setAttribute('class','st-light st-'+kind);
        lane.setAttribute('aria-hidden','true');target.append(lane);this.lanes.push(lane);
      }
    }
    update(active,down,up){
      const can=active&&!OrbitMotion.reduced&&!document.hidden&&this.earth.animate&&
        !this.earth.lowMemory&&!this.earth.paused&&!this.earth.flat&&this.earth.quality!=='eco';
      this.lanes.forEach((lane,i)=>{
        const bytes=i?up:down;
        const level=can&&bytes>0?Math.min(4,1+Math.floor(Math.log2(1+bytes/4096)/3)):0;
        if(lane.dataset.tier!==String(level))lane.dataset.tier=level;
      });
    }
    destroy(){for(const lane of this.lanes)lane.remove();this.lanes=[]}
  }

  // The lesson is explicitly selected, never a fallback after a failed
  // authorization. Its samples are generated locally and never leave the view.
  class Lesson{
    constructor(studio){
      this.studio=studio;this.owner=studio.owner;
      this.names=['美国 03','日本 02','新加坡 03','规则分流'];
      this.which=0;this.tick=0;
      this.panel=make('div','st-lesson');
      this.panel.setAttribute('role','group');this.panel.setAttribute('aria-label','模拟原客户端的选线');
      this.panel.append(make('span','','模拟换线'));
      this.buttons=this.names.map((name,i)=>{
        const b=make('button','',name);b.type='button';b.onclick=()=>{
          if(i===this.which&&!this.owner.chronicle.current)return;
          this.owner.chronicle.live();this.which=i;this.refresh();
        };
        this.panel.append(b);return b;
      });
    }
    snapshot(idx,seconds){
      const labels=[['US',[156,160,149,0]],['JP',[68,59,71,78]],['SG',[84,86,76]],['HK',[42,38,47,0]],
        ['TW',[72,83,-1]],['FR',[221,213]],['DE',[184,193]],['GB',[212,201]],['AU',[132,140]],
        ['KR',[62,58,51]],['CA',[142,153]],['BR',[259]],['IN',[96,111]],['ZA',[-1]],['NL',[191,197]]];
      const current=idx<3?this.names[idx]:'',stamp=Date.now()+Math.min(0,seconds)*1000;
      let ActiveDelay=-1;
      const Regions=labels.map(([Code,values],k)=>({Code,Nodes:values.map((v,j)=>{
        const Name=OrbitRegions[Code][0]+' '+String(j+1).padStart(2,'0');
        const Delay=v>0?v+Math.round(4*Math.sin(seconds*.6+j+k)):v;
        if(Name===current)ActiveDelay=Delay;
        return {Name,Delay,At:v<0?0:stamp-(k*80+j*550+600),Selected:current===Name,CanSelect:false};
      })}));
      return {Mode:current?'global':'rule',Node:current,ActiveDelay,Regions,ObservedOthers:[
        {Name:'香港 · 新加坡 中转',Delay:120,At:stamp-12000},{Name:'备用线路',Delay:-1,At:0}],
        MixedPort:7897,Tun:false,Version:'',RuleSummary:'不同目标可能使用不同出口'};
    }
    traffic(t){
      const x=(t%31+31)%31,peak=(a,w)=>Math.exp(-(((x-a)/w)**2));
      return [1.42+.64*Math.sin(.69*t)+.41*Math.cos(1.6*t)+4.2*peak(10,2.3)+6.8*peak(19,2.5)+2.2*peak(27,1.7),
        .35+.19*Math.cos(t*1.27)+1.31*peak(6,1.6)+1.56*peak(18,1.85)+.9*peak(27,3)]
        .map(x=>Math.round(x*1048576));
    }
    prime(){
      const o=this.owner,history=[],stamp=Date.now(),start=performance.now();
      for(let i=-30;i<0;i++){
        const d=this.snapshot(i<-22?1:i<-12?2:0,i),model=OrbitWatchMap.snapshot(d);
        const values=this.traffic(i);
        history.push({model,ago:-1000*i,down:values[0],up:values[1]});
        if(i%5===0)o.pulse.sample(model);
        o.plot.samples.push({t:start+1000*i,date:new Date(stamp+1000*i),values});
      }
      o.chronicle.seed?.(history);
      this.refresh();
      this.timer=setInterval(()=>{
        if(!this.owner||document.hidden)return;
        this.tick++;
        if(this.tick%5===0)this.refresh();else this.owner.traffic(...this.traffic(this.tick));
      },1000);
    }
    refresh(){
      this.buttons.forEach((b,i)=>b.setAttribute('aria-pressed',String(this.which===i)));
      this.owner.render(this.snapshot(this.which,this.tick));
      this.owner.traffic(...this.traffic(this.tick));
    }
    destroy(){clearInterval(this.timer);this.owner=null;this.studio=null;this.panel.remove()}
  }

  // This adapter is only created for the active, independent desktop session.
  // It borrows the normal selection transaction. There is no controller API,
  // polling interval, persistent history or permission token in the studio.
  class Owned {
    constructor(owner,feed){
      this.owner=owner;
      this.feed=feed;
      const s=feed.read()?.state;
      this.epoch=s?.epoch;
      this.profile=s?.profileId;
      this.serial=-1;
      this.viewId=0;
      this.fresh=false;
    }
    valid(data=this.feed?.read()){
      const s=data?.state;
      return !!(this.owner&&!document.hidden&&data?.visible===true&&s?.running===true&&
        s.status==='running'&&s.testing===false&&!s.parallel&&!s.runtimeMissing&&!s.libraryClosed&&
        Number.isSafeInteger(s.epoch)&&s.epoch>0&&s.epoch===this.epoch&&
        typeof s.profileId==='string'&&s.profileId&&s.profileId===this.profile);
    }
    launch(where){
      const o=this.owner;
      this.where=where;
      o.ui.info.setAttribute('role','status');
      o.ui.info.setAttribute('aria-live','polite');
      o.ui.info.setAttribute('aria-atomic','true');
      o.ui.info.classList.add('ow-status');
      this.retry=button('ow-retry','重新读取','refresh',()=>this.refresh());
      o.studio.goBar.append(this.retry);
      this.sync();
    }
    refresh(){
      const data=this.feed.read();
      if(!this.valid(data)){this.owner.close();return}
      if(this.pending||this.sheet||data.busy||data.selecting||data.state.busy)return;
      this.feed.refresh();
      this.sync();
    }
    bind(view){
      this.viewId++;
      view.list.list.setAttribute('aria-label','节点列表，按上下键预览，回车锁定对照，S 切换本次星标。切换真实线路需另外确认。');
      const caption=make('small',''),title=make('strong','');
      const confirm=button('ow-open','切换节点','switch',()=>this.offer());
      confirm.setAttribute('aria-haspopup','dialog');
      const row=make('div','ow-bar',make('div','ow-label',caption,title),confirm);
      view.panel.append(row);
      view.panel.classList.add('ow-list');
      this.ui={caption,title,confirm,row};
      this.update();
    }
    unbind(){
      this.closeSheet(false);
      this.ui=null;
    }
    dispose(){
      clearTimeout(this.timer);
      this.unbind();
      this.owner=this.feed=this.pending=this.notice=this.retry=null;
    }
    sync(){
      const data=this.feed.read(),o=this.owner;
      if(!this.valid(data)){o.close();return}
      const {state:s,snapshot:d,gen,serial,identity}=data;
      const ui=o.ui;
      const good=!!(d&&!d.Error&&Array.isArray(d.Regions)&&['global','rule','direct'].includes(d.Mode)&&
        Number.isSafeInteger(gen)&&gen>=0&&Number.isSafeInteger(serial)&&serial>0);
      const consistent=good&&d.Mode===s.mode&&Number.isInteger(s.port)&&s.port>0&&s.port<=65535&&s.port===d.MixedPort&&
        (d.Mode!=='global'||!!d.GlobalSelection&&s.selected===d.GlobalSelection);
      this.fresh=consistent&&!s.uncertain;
      if(this.notice?.tone==='ok'&&(!this.fresh||d.Mode!=='global'||d.Node!==this.notice.name||this.identity!==identity))
        this.clearNotice();
      // A snapshot and its client-state message may arrive in either order.
      // Hold the last verified route until both views describe this session.
      if(this.fresh&&serial!==this.serial){
        this.serial=serial;
        o.render(d);
        this.updatedAt=ui.time.textContent;
      }
      if(this.identity!==undefined&&identity!==this.identity){
        o.watch?.reset();
        if(o.mapReturn)o.mapReturn.pinned='';
      }
      this.identity=identity;
      o.dialog.toggleAttribute('data-unverified',!this.fresh);
      const label=s.uncertain?'正在核对内核':data.busy?'正在更新…':
        !good?d?.Error?'读取失败 · 等待更新':'等待内核状态':!consistent?'正在核对线路':'';
      if(label){
        set(ui.time,label);
        if(!o.model){
          if(!o.saved)o.map(o.startPoint(),null);
          ui.full.hidden=ui.labels.hidden=true;
          const failed=!!d?.Error&&!data.busy;
          if(!ui.list.firstElementChild)ui.list.append(make('p','ob-empty'));
          set(ui.list.firstElementChild,failed?'未读到地区信息':'正在获取节点分布…');
          set(ui.node,failed?'暂未读到线路':'正在获取线路');
          set(ui.route,failed?'内核仍在运行，可刷新重试。':'收到内核状态后将显示当前线路。');
          set(ui.mode,failed?'读取失败':'连接内核');
          for(const el of [ui.latency,ui.port,ui.tun])set(el,'—');
        }
      }else set(ui.time,this.updatedAt);
      ui.refresh.disabled=!!(data.busy||s.busy||data.selecting||this.pending);
      ui.refresh.setAttribute('aria-busy',String(!!data.busy));
      const available=!!(o.saved&&o.model);
      for(const b of [ui.explore,o.studio.immersive])b.disabled=!available;
      for(const b of [o.studio.skyTap,...o.studio.goBar.children])if(b!==this.retry)b.hidden=b.disabled=!available;
      if(available&&document.activeElement===this.retry)o.studio.home.focus({preventScroll:true});
      this.retry.hidden=available;
      this.retry.disabled=ui.refresh.disabled;
      set(this.retry.lastElementChild,data.busy?'正在读取…':'重新读取');
      if(this.where&&o.saved&&o.model){
        const where=this.where;this.where=null;
        if(where==='map'||where==='immersive')o.studio.go(where);
      }
      this.update();
    }
    // Never use the geographically inferred or search-normalized name as a
    // controller target. Only one exact, writable entry may issue a request.
    choice(data,name){
      if(!name||!this.valid(data)||!this.fresh||!this.owner.watch||this.pending||
         this.owner.chronicle.current||this.owner.watch.picker||
         this.owner.watch.pinned!==name||data.busy||data.selecting||!data.ready||
         data.serial!==this.serial||!Number.isSafeInteger(data.identity)||this.identity!==data.identity)return null;
      const s=data.state,d=data.snapshot;
      if(s.selectionIds!==true||s.uncertain||s.busy||s.mode!=='global'||!d||d.Error||
         d.Mode!=='global'||d.MixedPort!==s.port||!d.GlobalSelection||d.GlobalSelection!==s.selected||
         name===d.GlobalSelection||name===d.Node||!this.owner.model?.by.has(name))return null;
      const target=this.target(d,name,false);
      if(!target)return null;
      // Latency-only refreshes preserve a confirmation. Any routing change
      // invalidates it permanently, even if a later snapshot reuses the name.
      const key=JSON.stringify([s.epoch,s.profileId,data.gen,data.identity,d.MixedPort,
        s.lease,!!s.automatic,!!s.changedProfile,d.Tun,d.Mode,d.Node,d.GlobalSelection,name,target.group]);
      return {node:target.node,name,key,serial:data.serial};
    }
    target(d,name,selected){
      if(!Array.isArray(d.Regions)||d.ObservedTruncated)return null;
      let found=null;
      for(const g of d.Regions){
        if(!Array.isArray(g?.Nodes))continue;
        for(const node of g.Nodes){
          if(node?.Name!==name)continue;
          if(found||g.Error||(!selected&&node.CanSelect!==true)||node.Selected!==selected)return null;
          found={node,group:g.Code};
        }
      }
      return d.ObservedOthers?.some(node=>node?.Name===name)?null:found;
    }
    invalidate(){
      const sheet=this.sheet;
      if(!sheet||sheet.expired)return;
      sheet.expired=true;
      sheet.apply.disabled=true;
      sheet.box.dataset.expired='';
      set(sheet.warning,'线路信息已变化，请返回列表重新核对。');
      set(sheet.cancel.lastElementChild,'返回列表');
      sheet.cancel.title='返回列表';
      sheet.cancel.setAttribute('aria-label','返回列表');
      sheet.cancel.focus({preventScroll:true});
    }
    update(){
      const o=this.owner;
      if(!o?.ui)return;
      const data=this.feed.read();
      if(!this.valid(data))return;
      const watch=o.watch,s=data.state,m=o.model;
      const pin=watch?.pinned||'';
      const pick=this.choice(data,pin);
      if(this.sheet&&this.sheet.key!==pick?.key)this.invalidate();
      const seen=!!o.chronicle.current;
      const pending=this.pending;
      const status=s.mode==='global'?'全局模式 · 锁定对照后可切换节点':
        s.mode==='rule'&&s.defaultTarget?'按规则分流 · 兜底出口 '+(s.defaultPath?.at(-1)||s.defaultTarget):'在代理页使用全局模式后可单独选线';
      const mark=this.notice;
      const info=pending?'正在核对新线路 · '+pending.name:mark?.tone==='error'?mark.text:
        !this.fresh?(m?'线路未核实，暂时保留上一次读数。':data.busy?'正在刷新线路信息…':'等待内核更新 · 可手动刷新'):
        seen?'正在回看历史记录，返回实时后可操作。':
        mark?mark.text:
        (m?.truncated?'仅显示部分节点。':'')+(s.lease==='owned'?'已接管系统代理':'本机代理运行中')+' · '+status;
      const el=o.ui.info;
      el.dataset.tone=pending?'pending':!this.fresh&&mark?.tone!=='error'?'wait':seen&&mark?.tone==='ok'?'':mark?.tone||'';
      set(el,info);el.title=info;
      const parts=this.ui;
      if(!parts)return;
      const {caption,title,confirm,row}=parts;
      row.hidden=!!(watch.picker||seen);
      const node=pending?.name||pin,mode=s.mode==='global';
      const detail=!this.fresh?'正在核对线路':pending?'等待内核确认':data.selecting?'有切换正在进行':
        !mode?'当前仅可对照':!pin?'选择节点':pick?'目标节点':
        data.busy||s.busy?'正在更新':'该节点暂不可切换';
      const label=node||(mode?'点击列表锁定对照':'全局模式可切换节点');
      if(title.textContent&&node&&title.textContent!==label)OrbitMotion.change(title,4);
      set(caption,detail);set(title,label);title.title=label;
      confirm.disabled=!pick;
      confirm.setAttribute('aria-busy',String(!!pending));
      set(confirm.lastElementChild,pending?'核对中':'切换节点');
      confirm.title=pick?'确认后切换至 '+node:detail;
      confirm.setAttribute('aria-label',pick?'切换节点 · '+node:pending?'正在核对线路':'切换节点 · '+detail);
      row.toggleAttribute('data-target',!!pick);
    }
    offer(){
      if(!this.ui||this.sheet||this.pending||document.querySelector('dialog[open]'))return;
      const data=this.feed.read(),o=this.owner;
      const ticket=this.choice(data,o.watch?.pinned);
      if(!ticket){this.update();return}
      const box=make('dialog','ow-sheet');
      box.setAttribute('aria-labelledby','ow-title');
      box.setAttribute('aria-describedby','ow-description');
      const heading=make('h3','','切换全局节点？');heading.id='ow-title';
      const d=data.snapshot;
      const warning=make('p','','新连接将使用所选节点，已有连接可能继续使用原线路。手动选线会关闭已启用的故障转移。'+
        (data.state.changedProfile?'本次使用运行中的配置，重启后请再次核对。':''));
      warning.id='ow-description';warning.setAttribute('role','status');
      const route=(label,name,group)=>{
        const item=o.model.by.get(name);
        const value=item?.ms>0?item.ms+' ms':item?.ms===0?'上次未成功':'暂无测速';
        const node=make('div','ow-name',make('b','',name));
        if(group)node.append(make('small','','当前策略组 · ',group));
        return make('div','ow-route',make('span','',label),node,make('small','',value));
      };
      const cancel=button('ow-cancel','取消','',()=>this.closeSheet());
      const apply=button('ow-apply','确认切换','switch',()=>this.commit(ticket));
      cancel.autofocus=true;
      const sheet=this.sheet={key:ticket.key,ticket,box,apply,cancel,warning};
      box.append(make('div','ow-heading',symbol('switch'),heading,make('small','','星轨 · 独立代理')),
        make('div','ow-routes',route('当前',o.model.label,d.GlobalSelection!==d.Node?d.GlobalSelection:''),route('切换至',ticket.name)),
        warning,make('div','ow-actions',cancel,apply));
      box.oncancel=e=>{e.preventDefault();this.closeSheet()};
      box.onclose=()=>{if(this.sheet===sheet)this.closeSheet()};
      box.onkeydown=e=>{e.stopPropagation();if(e.key==='F5')e.preventDefault()};
      o.dialog.append(box);
      box.showModal();
      cancel.focus({preventScroll:true});
      OrbitMotion.play(box,[{opacity:.4,translate:'0 5px'},{opacity:1,translate:'0 0'}],160);
    }
    closeSheet(focus=true){
      const sheet=this.sheet;
      if(!sheet)return;
      this.sheet=null;
      const {box}=sheet;
      box.oncancel=box.onclose=box.onkeydown=null;
      if(box.open)box.close();
      box.remove();
      if(!focus)return;
      if(this.ui?.confirm.isConnected&&!this.ui.confirm.disabled)this.ui.confirm.focus({preventScroll:true});
      else this.owner?.watch?.right.root.focus({preventScroll:true});
    }
    position(){
      const view=this.owner.watch;
      return view&&!view.picker&&!view.reviewing&&(!view.full||view.drawerOpen)?
        JSON.stringify([this.viewId,view.full,view.list.bookmark()]):'';
    }
    commit(ticket){
      const gate=this.sheet;
      if(!gate||gate.ticket!==ticket||gate.expired||!gate.box.open||gate.apply.disabled)return;
      const data=this.feed.read(),pick=this.choice(data,ticket.name);
      if(!pick||pick.key!==ticket.key){this.invalidate();return}
      this.pending=pick;
      const at=this.position();
      this.closeSheet(false);
      this.clearNotice();
      this.sync();
      this.owner.watch?.right.root.focus({preventScroll:true});
      const done=error=>{
        if(!this.owner||this.pending!==pick)return false;
        this.pending=null;
        if(!this.valid()){this.owner.close();return false}
        const data=this.feed.read(),snap=data.snapshot,s=data.state;
        const ok=!error&&data.serial>pick.serial&&snap&&!snap.Error&&snap.Mode==='global'&&
          !s.uncertain&&s.mode==='global'&&s.selected===pick.name&&s.port===snap.MixedPort&&
          snap.GlobalSelection===pick.name&&snap.Node===pick.name&&
          !!this.target(snap,pick.name,true);
        const txt=ok?'已切换 · '+pick.name:
          (typeof error==='string'&&error.trim()?error.trim().slice(0,140):'未能核实新线路，请刷新后重新确认。');
        this.show(txt,ok?'ok':'error',pick.name);
        this.sync();
        const view=this.owner?.watch;
        if(ok&&view&&!view.reviewing&&!view.picker){
          // Reveal a formerly off-screen target without cancelling a new
          // comparison or taking the user back from a different search.
          if(at&&at===this.position()&&!view.pinned&&view.list.index.has(pick.name))
            view.list.reveal(pick.name,false);
          OrbitMotion.accent(view.left.root);
        }
        return true;
      };
      try{if(!this.feed.submit(pick.node,done))done('线路状态已变化，请重新选择节点。')}
      catch{done('未能提交切换，请刷新核对当前线路。')}
    }
    clearNotice(){
      clearTimeout(this.timer);
      this.notice=null;
    }
    show(text,tone,name){
      this.clearNotice();
      this.notice={text,tone,name};
      this.timer=setTimeout(()=>{this.notice=null;this.update()},tone==='ok'?4200:7600);
    }
  }

  return class OrbitStudio{
    static Light=Light;
    static Owned=Owned;
    constructor(owner){
      this.owner=owner;
      const ui=owner.ui,root=this.root=owner.dialog;
      this.top=document.getElementById('top');this.shell=document.getElementById('shell');
      this.previous=this.top.nextSibling;
      this.shell.dataset.monitor='';
      // Adopt the original controls and drag region, so maximize, tray and
      // restore still belong to the same native window during observation.
      root.prepend(this.top);
      const head=ui.head;
      this.top.querySelector('.title-buttons').before(head);
      this.home=button('st-home','概览','signal',()=>this.go('home'));
      this.immersive=button('st-immersive','沉浸','screen',()=>this.go('immersive'));
      this.immersive.title='沉浸星图 · I';
      this.nav=make('div','st-nav',this.home,ui.explore,this.immersive);
      this.nav.setAttribute('role','navigation');this.nav.setAttribute('aria-label','监控导航');
      head.querySelector('.ob-tag').after(this.nav);
      ui.explore.replaceChildren(symbol('world'),make('span','','节点地图'));
      ui.explore.onclick=()=>this.go(this.owner.watch&&!this.full?'home':'map');
      ui.refresh.title=owner.owned?'刷新线路与检测状态 · F5':owner.training?'更新示例读数':'读取最新状态 · F5';
      ui.refresh.setAttribute('aria-label','刷新');
      ui.refresh.replaceChildren(symbol('refresh'));
      ui.stop.replaceChildren(symbol(owner.owned?'undo':'close'),make('span','',owner.owned?'返回主页':owner.training?'退出体验':'结束监控'));
      this.hint=make('span','st-source',owner.owned?'独立代理':owner.training?'离线模拟':owner.usePipe?'管道只读':'HTTP 只读');
      this.hint.title=owner.owned?'星轨自己的代理内核':owner.training?'虚构节点和流量，不会切换真实线路':'本次只读监控 Clash Verge';
      if(owner.owned){
        set(head.querySelector('h2'),'星轨独立代理');
        ui.stop.title='返回星轨主页，代理继续运行';
      }
      head.querySelector('.ob-tag').replaceChildren(this.hint);
      const enter=button('st-into','查看节点','list',()=>this.go('map'));
      const fit=button('st-fit','沉浸星图','expand',()=>this.go('immersive'));
      this.goBar=make('div','st-gobar',enter,fit);
      root.querySelector('.ob-summary').append(this.goBar);
      this.time=make('span','st-record');
      this.areaTitle=root.querySelector('.ob-groups .ob-caption h3');
      this.chartTitle=root.querySelector('.ob-bottom .ob-caption h3');
      ui.latency.parentNode.append(this.time);
      this.skyTap=button('st-globe','进入节点地图','expand',()=>this.go('map'));
      this.skyTap.title='点击地球查看节点分布';
      root.querySelector('.ob-hero').append(this.skyTap);
      this.rates=make('div','st-rates',make('span','','↓ —'),make('span','','↑ —'));
      this.rates.setAttribute('aria-label','最近上报的下载和上传速率');
      ui.time.before(this.rates);
      this.aura=new Light(owner.earth);
      this.value=[null,null];
      if(owner.training){
        this.lesson=new Lesson(this);
        root.querySelector('.ob-foot').prepend(this.lesson.panel);
      }
      this.navState();
      this.identity=null;
    }
    go(where){
      const owner=this.owner,was=!!owner.watch;
      if(where==='home'){
        if(was)owner.back();
        else this.home.focus({preventScroll:true});
      }else{
        if(!was)owner.explore();
        if(owner.watch)this.immerse(where==='immersive'&&!(was&&this.full));
      }
      this.navState();
    }
    immerse(on){
      this.full=!!on;
      this.root.toggleAttribute('data-cinema',this.full);
      this.owner.watch?.immerse(this.full);
      this.navState();
    }
    navState(){
      const watch=this.owner.watch,now=watch?(this.full?this.immersive:this.owner.ui.explore):this.home;
      this.nav.querySelectorAll('button').forEach(el=>{
        if(now===el)el.setAttribute('aria-current','page');else el.removeAttribute('aria-current');
      });
      if(now!==this.current){
        if(this.current)OrbitMotion.change(now.firstElementChild,4);
        this.current=now;
      }
      this.owner.ui.explore.title=now===this.owner.ui.explore?'返回概览':'节点地图';
      this.immersive.title=this.full?'退出沉浸 · Esc':'沉浸星图 · I';
      this.immersive.setAttribute('aria-pressed',String(!!this.full));
    }
    key(e){
      if(e.key==='Escape'){
        if(this.owner.watch?.picker)this.owner.watch.finishPoint(false);
        else if(this.owner.chronicle?.current)this.owner.chronicle.live();
        else if(this.owner.ui?.full?.open)this.owner.collapse();
        else if(this.owner.watch?.drawerOpen)this.owner.watch.drawer(false,true);
        else if(this.full)this.immerse(false);
        else if(this.owner.watch?.pinned)this.owner.watch.reset();
        else if(this.owner.watch)this.owner.back();
        else this.owner.close();
        return true;
      }
      if(e.ctrlKey||e.metaKey||e.altKey||e.target.closest('input,textarea,select,[contenteditable]'))return false;
      if(e.key==='i'||e.key==='I'){this.go('immersive');return true}
      if(e.key==='/'&&!this.owner.watch){
        if(this.owner.chronicle.current)this.owner.chronicle.live();
        this.go('map');this.owner.watch?.list.focus();return true;
      }
      return false;
    }
    label(frame){
      const ui=this.owner.ui,src=this.owner.model;
      const model=frame||src;
      if(!model)return;
      const name=model.label;
      if(name!==this.identity){
        if(this.identity!==null)OrbitMotion.change(ui.node,-8);
        this.identity=name;
      }
      set(this.time,model.stamp?model.stamp:'');
      this.time.title=model.stamp?'测速记录于 '+model.stamp:'没有可用的测速时间';
      this.root.toggleAttribute('data-replay',!!frame);
      set(this.areaTitle,frame?'当前地区 · 点击回到实时':'节点地区');
      set(this.chartTitle,frame?'实时流量 · 仍在更新':'实时流量');
      this.flow();
    }
    rate(down,up){
      this.value=[down,up];
      clearTimeout(this.stale);
      this.stale=setTimeout(()=>{this.value=[null,null];this.flow()},5000);
      this.flow();
    }
    flow(){
      const f=this.owner.chronicle?.current;
      const [d,u]=f?[f.down,f.up]:this.value;
      set(this.rates.children[0],'↓ '+speed(d));set(this.rates.children[1],'↑ '+speed(u));
      this.aura.update(!f&&!!this.owner.model?.destination,d,u);
      this.owner.watch?.speed(f?f.down:d,f?f.up:u);
    }
    destroy(){
      clearTimeout(this.stale);this.aura.destroy();this.lesson?.destroy();
      this.owner.ui.head.remove();
      this.shell.insertBefore(this.top,this.previous?.parentNode===this.shell?this.previous:this.shell.firstChild);
      delete this.shell.dataset.monitor;
      this.owner=null;
    }
  };
})();
