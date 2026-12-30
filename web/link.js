'use strict';
// A single globe is lent to the selector. Candidate coordinates are always local
// region references, kept separate from the session's actual exit and origin.
const OrbitLink=(()=>{
  const $=id=>document.getElementById(id);
  const put=(id,s)=>{const el=$(id);if(el.textContent!==s)el.textContent=s};
  const describe=(id,s,detail=s)=>{
    put(id,s);
    if($(id).title!==detail)$(id).title=detail;
  };
  const regional=row=>{
    const list=[...new Set(row?.regions||[])];
    if(list.length!==1||!Object.hasOwn(OrbitRegions,list[0]))return null;
    const code=list[0],[name,lat,lon]=OrbitRegions[code];
    return {lat,lon,name,code,estimated:true,source:'地区示意'};
  };
  const km=(a,b)=>Math.round(Geo.distance(a,b)).toLocaleString('zh-CN')+' km';
  const age=ms=>ms<0||!Number.isFinite(ms)?'':ms<60000?'刚刚测速':ms<3600000?Math.floor(ms/60000)+' 分钟前测速':ms<86400000?Math.floor(ms/3600000)+' 小时前测速':'超过 1 天';
  const summary=(candidate,origin,point,demo)=>{
    if(!point)return '无法确定唯一地区，保留现有地图';
    const info=[km(origin,point)+' · 地区示意'];
    const metric=candidate.metrics;
    if(metric?.samples>=3){
      if(Number.isFinite(metric.jitter))info.push('波动 '+Math.round(metric.jitter)+' ms');
      if(Number.isFinite(metric.success))info.push('成功 '+Math.round(metric.success)+'%');
    }else if(!demo)info.push('稳定性样本不足');
    if(!demo&&metric?.samples&&age(metric.ageMs))info.push(age(metric.ageMs));
    return info.join('　');
  };
  // Build the region overlay from an unfiltered view. Searching or changing
  // tabs must never make a multi-region node look geographically certain.
  const regionsFor=model=>{
    const rows=[],groups=new Map(),by=new Map(),active=model.active?.name||'';
    for(const n of model.allRows()){
      const place=regional(n);
      if(!place||by.has(n.Name))continue;
      const {code,name}=place;
      const ms=Number.isFinite(n.Delay)&&n.Delay>=0?n.Delay:-1;
      const row={name:n.Name,place:name,code,ms};
      by.set(n.Name,row);rows.push(row);
      if(!groups.has(code))groups.set(code,{code,name,current:false,total:0,measured:0,best:Infinity});
      const group=groups.get(code);
      ++group.total;
      if(row.name===active)group.current=true;
      if(ms>0){++group.measured;group.best=Math.min(ms,group.best)}
    }
    return {by,rows,groups:Array.from(groups.values()),active,destination:model.active?.point||null};
  };
  function mapTool(id,glyph,label,hint,fn){
    const button=document.createElement('button'),text=document.createElement('span');
    button.type='button';button.id=id;button.title=hint;button.onclick=fn;
    button.setAttribute('aria-controls','earth');
    button.setAttribute('aria-label',hint);
    const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');
    svg.setAttribute('aria-hidden','true');
    const icon=document.createElementNS(svg.namespaceURI,'use');
    icon.setAttribute('href','#ic-'+glyph);
    svg.append(icon);text.textContent=label;
    button.append(svg,text);
    return button;
  }
  return class OrbitLink{
    constructor({map,full,nice,latency,recall,reveal,edit,filterRegion}){
      this.map=map;this.globe=map.planet;
      this.full=full;this.nice=nice;this.ms=latency;
      this.box=$('linkStage');this.el=$('earth');this.drawer=$('drawer');
      this.ticket=0;this.open=false;this.hidden=false;this.marker=null;this.preview='';
      this.group='';
      this.filterRegion=filterRegion;
      this.setupMapTools();
      this.hold=()=>{
        if(!this.open||this.model?.pending)return;
        if(this.nextSource==='leave'){
          clearTimeout(this.timer);this.timer=0;this.nextSource='';
        }
      };
      // The visual tags and accessible route cards perform the same action.
      // This module never sends a request; it can only ask the picker to focus.
      const follow=role=>{
        if(this.inactive||this.model?.pending||!this.model)return;
        if(role==='origin'){edit();return}
        const name=role==='active'?this.model.active?.name:this.model.selected||this.preview;
        if(name)reveal(name,role);
        else if(role==='target')$('nodeQuery').focus({preventScroll:true});
      };
      $('linkCurrent').onclick=()=>follow('active');
      $('linkNext').onclick=()=>follow('target');
      $('linkEdit').onclick=()=>follow('origin');
      // Pressing an SVG pin must not blur a keyboard-previewed node before
      // the matching click can resolve its name.
      $('linkSpace').addEventListener('mousedown',e=>{
        if(e.button===0&&e.target.closest('.duet-tag,.duet-mark,.start-mark,.end-mark'))e.preventDefault();
      });
      $('linkSpace').addEventListener('click',e=>{
        const pin=e.target.closest('.duet-tag,.duet-mark,.start-mark,.end-mark');
        if(!pin||!this.el.contains(pin))return;
        const role=pin.dataset.role||(pin.classList.contains('start-mark')?'origin':pin.classList.contains('end-mark')?'active':'target');
        follow(role);
      });
      this.box.addEventListener('pointerenter',this.hold);
      this.box.addEventListener('pointerleave',e=>{
        if(e.pointerType==='mouse'&&this.source==='hover'&&!this.model?.selected)this.inspect('','leave');
      });
      $('linkRecall').onclick=()=>{
        if(this.open&&!this.hidden&&this.prev&&!this.model?.pending)recall(this.prev);
      };
      const list=$('nodeList');
      const samplePointer=e=>{
        if(e.pointerType==='touch'||!this.open)return;
        const now=e.timeStamp,step=now-this.lastMove;
        if(step>0&&step<110&&Math.abs(e.clientY-this.lastY)>Math.max(9,.83*step))this.rapidUntil=now+95;
        this.lastY=e.clientY;this.lastMove=now;
      };
      list.addEventListener('pointermove',samplePointer,{passive:true,capture:true});
      list.addEventListener('pointerover',samplePointer,{passive:true,capture:true});
      list.addEventListener('scroll',()=>{
        if(this.source==='hover'||this.nextSource==='hover'){
          this.clear();
          if(this.open)this.paint();
        }
      },{passive:true});
      document.addEventListener('visibilitychange',()=>this.suspend(this.hidden));
      const fold=small=>{
        this.box.toggleAttribute('data-collapsed',small);
        $('linkPeek').setAttribute('aria-expanded',String(!small));
        $('linkPeek').title=small?'展开航线对比':'收起航线对比';
        this.tools.hidden=small||!this.exploring;
        if(small)this.dropRegions();
        else this.paint();
      };
      $('linkPeek').onclick=()=>fold(!this.box.hasAttribute('data-collapsed'));
      // A desktop-width window has no fold button. Never strand the map
      // tools when a phone-sized preview grows into the two-column layout.
      matchMedia('(max-width:739px)').addEventListener('change',event=>{
        if(!event.matches&&this.open&&this.box.hasAttribute('data-collapsed'))fold(false);
      });
    }
    static point(row){return regional(row)}
    setupMapTools(){
      const tools=this.tools=document.createElement('div');
      tools.className='link-tools';tools.hidden=true;
      tools.setAttribute('role','group');tools.setAttribute('aria-label','地球视角');
      const place=mapTool('linkRegions','stack','地区','显示各地区的节点数量，点击数字筛选列表',()=>{
        if(this.locked())return;
        this.grid=!this.grid;this.gridOff=!this.grid;
        this.paint();
      });
      const globe=mapTool('linkWorld','world','全球','查看全球分布，可拖动地球或滚轮缩放',()=>{
        if(this.locked())return;
        this.grid=true;this.gridOff=false;
        this.globe.showWorld();
        if(!this.layer)this.mapControls();
      });
      const follow=mapTool('linkFollow','target','跟随','恢复跟随当前与对照航线',()=>{
        if(this.locked())return;
        this.globe.resumeFollow();
      });
      tools.append(place,globe,follow);
      $('linkEdit').before(tools);
      // In distribution mode the region tabs and the globe work in both
      // directions. Changing keyboard focus alone never moves the lens.
      $('nodeTabs').addEventListener('click',e=>{
        if(!this.layer||this.locked())return;
        const tab=e.target.closest('button[data-code]:enabled:not([hidden])');
        if(!tab||this.model.region!==tab.dataset.code)return;
        if(tab.dataset.code==='all')this.globe.resumeFollow();
        else this.focusArea(tab.dataset.code);
      });
    }
    locked(){return this.inactive||!this.model||this.model.pending||!this.drawer.open}
    openMap(){
      if(!this.globe.setExploration)return;
      this.exploring=true;this.grid=false;this.gridOff=false;this.manual=false;
      this.tools.hidden=false;
      this.canPlot=typeof OrbitConstellation==='function'&&!!this.filterRegion;
      $('linkRegions').hidden=!this.canPlot;
      $('linkSpace').removeAttribute('aria-hidden');
      this.globe.setExploration(true,manual=>{
        if(!this.exploring||this.inactive)return;
        this.manual=manual;
        // A free lens reveals the geography automatically. Once explicitly
        // hidden, the overlay stays hidden until the user asks for it.
        if(manual&&!this.gridOff)this.grid=true;
        this.mapControls();
        this.mapHint();
      });
    }
    focusArea(code){
      if(!this.areas?.groups.some(g=>g.code===code))return;
      const [name,lat,lon]=OrbitRegions[code];
      this.globe.focusRegion({name,lat,lon});
    }
    mapHint(){
      if(!this.hint)return;
      const manual=this.manual&&this.box.dataset.state==='idle';
      describe('linkHint',manual?(this.grid&&this.canPlot?'点数字筛选地区，双击空白恢复跟随':'自由视角 · 双击空白恢复跟随'):this.hint);
    }
    closeMap(){
      this.dropRegions();
      if(!this.exploring)return;
      this.exploring=false;
      this.globe.setExploration(false);
      this.tools.hidden=true;this.manual=this.grid=false;
      this.hint='';
      $('linkSpace').inert=false;
      $('linkSpace').setAttribute('aria-hidden','true');
      delete this.box.dataset.manual;
      delete this.box.dataset.verifying;
    }
    markRegion(code){
      if(this.hoverCode===code&&(!code||this.lastLine===$('nodeList').lastElementChild))return;
      this.hoverCode=code;
      this.lastLine=code?$('nodeList').lastElementChild:null;
      const by=this.areas?.by;
      for(const el of $('nodeTabs').children)el.toggleAttribute('data-region-hover',!!code&&el.dataset.code===code);
      for(const el of $('nodeList').querySelectorAll('.node-row')){
        el.toggleAttribute('data-region-hover',!!code&&by?.get(el.dataset.name)?.code===code);
      }
    }
    dropRegions(){
      if(!this.layer)return;
      this.markRegion('');
      if(this.globe.afterOverlay===this.drawArea)this.globe.afterOverlay=this.priorOverlay;
      this.layer.destroy();
      this.drawArea=this.priorOverlay=this.layer=this.areas=this.viewFrame=null;
    }
    mapControls(point){
      if(!this.exploring||!this.model||this.inactive)return;
      const m=this.model,busy=!!m.pending;
      const visible=this.canPlot&&this.grid&&!busy&&!this.box.hasAttribute('data-collapsed');
      for(const el of this.tools.children)if(el.disabled!==busy)el.disabled=busy;
      if($('linkSpace').inert!==busy)$('linkSpace').inert=busy;
      this.box.toggleAttribute('data-manual',this.manual);
      for(const [id,on] of [['linkFollow',!this.manual],['linkRegions',!!visible]]){
        const el=$(id);
        if(el.getAttribute('aria-pressed')!==String(on))el.setAttribute('aria-pressed',String(on));
      }
      if(!visible||!m.allRows){this.dropRegions();return}
      if(!this.layer){
        const layer=this.layer=new OrbitConstellation({earth:this.globe,
          onSelect:code=>{
            if(this.locked()||layer!==this.layer||!this.areas.groups.some(g=>g.code===code))return;
            this.markRegion('');
            this.filterRegion(code);
            if(this.locked()||layer!==this.layer||this.model.region!==code)return;
            this.focusArea(code);
            OrbitMotion.change($('nodeList'),5);
          },
          onHover:code=>{if(this.layer===layer)this.markRegion(code)}
        });
        const saved=this.priorOverlay=this.globe.afterOverlay;
        this.drawArea=this.globe.afterOverlay=()=>{
          saved?.call(this.globe);layer.draw();
        };
      }
      if(!this.areas||this.viewFrame!==m.view?.frame||this.areas.active!==(m.active?.name||'')){
        this.areas=regionsFor(m);this.viewFrame=m.view?.frame;
      }
      const code=point?.code||this.marker||'';
      this.layer.sync(this.areas,{visible:true,filter:m.region==='all'?'':m.region,
        hover:m.selected?'':code,pin:m.selected?code:'',stars:m.stars});
      if(this.hoverCode)this.markRegion(this.hoverCode);
    }
    // Called only after a matching confirmation and a fresh host readback.
    // Keep the node title's geometry stable while acknowledging the change.
    confirmed(){
      if(this.hidden||document.hidden||this.open)return;
      const el=$('nodeTitle');
      if(!el?.getClientRects().length)return;
      OrbitMotion.play(el,[{opacity:.7,translate:'0 5px',color:'var(--mint)'},
        {opacity:1,translate:'0 0',color:'var(--mint)',offset:.38},{}],520);
    }
    mount(demo){
      if(this.open)return;
      this.open=true;this.ticket++;this.group='';
      this.drawer.dataset.link=demo?'sample':'live';
      this.box.hidden=false;this.box.dataset.state='idle';
      this.box.removeAttribute('data-collapsed');
      $('linkPeek').setAttribute('aria-expanded','true');$('linkPeek').title='收起航线对比';
      $('linkPeek').hidden=false;
      this.saved={parent:this.el.parentNode,next:this.el.nextSibling,tab:this.el.getAttribute('tabindex')};
      this.el.removeAttribute('tabindex');
      $('linkSpace').append(this.el);
      this.globe.setDuet(null,true);
      this.marker='';this.wasCandidate='';this.first=true;
      this.lastMove=this.rapidUntil=0;
      this.openMap();
      this.suspend(this.hidden);
    }
    release(){
      if(!this.open)return;
      this.open=false;this.ticket++;
      this.clear();
      this.closeMap();
      this.model=null;this.prev='';this.marker=null;
      const {parent,next,tab}=this.saved;
      parent.insertBefore(this.el,next?.parentNode===parent?next:null);
      if(tab===null)this.el.removeAttribute('tabindex');else this.el.setAttribute('tabindex',tab);
      this.saved=null;
      this.drawer.removeAttribute('data-link');this.box.hidden=true;
      this.box.removeAttribute('data-state');
      this.box.removeAttribute('data-locked');
      this.globe.leaveDuet(true);
      this.box.removeAttribute('data-collapsed');
      for(const id of ['linkName','linkActive','linkMs','linkPlace','linkActivePlace','linkActiveMs','linkOrigin','linkHint']){
        const el=$(id);el.textContent='';el.removeAttribute('title');
      }
      for(const id of ['linkCurrent','linkNext','linkEdit']){
        const el=$(id);el.removeAttribute('aria-label');el.removeAttribute('title');
      }
      $('linkRecall').hidden=true;
      $('linkRecall').querySelector('span').textContent='';
      $('linkRecall').removeAttribute('title');
    }
    suspend(hidden){
      this.hidden=hidden;
      if(!this.open)return;
      if(hidden||document.hidden){
        this.clear();this.marker=null;
        this.dropRegions();
        // The host always rebuilds the visible panel from its latest snapshot
        // on wake. Drop derived scores and references while minimized.
        if(hidden)this.model=null;
      }else if(this.model)this.paint();
    }
    get inactive(){return !this.open||this.hidden||document.hidden}
    clear(){
      clearTimeout(this.timer);
      this.timer=0;this.nextSource='';this.next='';this.preview='';this.source='';
      if(this.row){this.row.removeAttribute('data-observed');this.row=null}
    }
    inspect(name,source='focus'){
      if(this.inactive||!this.model||this.model.pending||this.model.selected)return;
      if(!name||source==='leave'){
        if(!this.preview&&!this.timer)return;
        clearTimeout(this.timer);this.nextSource='leave';this.next='';
        const apply=()=>{this.clear();if(!this.inactive)this.paint()};
        // Moving through gaps in one row should not send the camera home.
        if(this.source==='hover')this.timer=setTimeout(apply,155);else apply();
        return;
      }
      if(name===this.preview){
        clearTimeout(this.timer);this.timer=0;this.next='';this.source=source;
        this.nextSource='';
        return;
      }
      if(this.next===name&&this.nextSource===source&&this.timer)return;
      clearTimeout(this.timer);this.next=name;this.nextSource=source;
      const apply=()=>{
        this.next='';this.nextSource='';this.timer=0;
        if(this.inactive||!this.model||this.model.pending||this.model.selected)return;
        if(!this.model.rows.some(n=>n.Name===name))return;
        this.source=source;this.preview=name;this.paint();
      };
      if(source==='hover'){
        // A sweep across many rows changes the row cue instantly, but only
        // the final pause should move the globe. Keyboard previews stay instant.
        const fast=performance.now()<this.rapidUntil;
        this.timer=setTimeout(apply,fast?146:78);
      }
      else apply();
    }
    sync(model){
      if(!this.open)return;
      if(model.group!==this.group||model.selected||model.pending||model.problem!==this.model?.problem||
         (this.preview&&!model.rows.some(n=>n.Name===this.preview))){
        this.clear();
      }
      this.group=model.group;this.model=model;
      if(!this.inactive)this.paint();
    }
    paint(){
      const m=this.model;
      if(!m||this.inactive)return;
      const {origin}=this.map,active=m.active;
      const requested=m.selected||m.pending||this.preview;
      const candidate=requested?m.rows.find(n=>n.Name===requested):null;
      const comparing=candidate&&!candidate.Selected;
      const locked=!!m.pending;
      const verifying=locked&&m.pending===active?.name;
      this.box.toggleAttribute('data-verifying',verifying);
      const control=(id,label,unavailable)=>{
        const el=$(id);
        if(el.getAttribute('aria-label')!==label){el.setAttribute('aria-label',label);el.title=label}
        if(el.disabled!==!!unavailable)el.disabled=!!unavailable;
      };
      control('linkEdit','更改本机地图起点 · '+origin.name,locked);
      control('linkCurrent',active?.name?'在列表中定位 '+this.full(active.name):'当前无固定节点',locked||!active?.name);
      control('linkNext',comparing?(m.selected?'定位已预选节点 ':'预选 ')+this.full(candidate.Name):'搜索候选节点',locked);
      this.box.toggleAttribute('data-locked',locked);
      const point=comparing?regional(candidate):null;
      const state=m.pending?'pending':m.problem?'failed':m.selected?'selected':comparing?'hover':m.done?'done':'idle';
      if(this.box.dataset.state!==state)this.box.dataset.state=state;
      const marker=point?point.code:'';
      if(this.marker!==marker){
        this.globe.setDuet(point,!this.first);
        this.marker=marker;
      }
      this.mapControls(point);
      const inspected=comparing&&!m.selected&&!m.pending?candidate.Name:'';
      if(!this.row?.isConnected||this.row?.dataset.name!==inspected){
        this.row?.removeAttribute('data-observed');
        this.row=inspected?Array.from($('nodeList').querySelectorAll('.node-row')).find(el=>el.dataset.name===inspected):null;
        if(this.row)this.row.dataset.observed='true';
      }
      const tag=m.demo?'离线示例':m.global?'全局模式':m.mode==='rule'?'规则模式':m.mode==='direct'?'直连模式':'仅查看';
      put('linkTag',tag);
      describe('linkOrigin',origin.name+(origin.example?' · 示例':''),'起点 · '+origin.name+(origin.example?'（初始示例）':''));
      put('linkCurrentLabel',verifying?'回读核对中':m.demo?'当前示例':active?.name?'当前线路':'当前模式');
      describe('linkActive',this.nice(active?.name)||m.summary,this.full(active?.name)||m.summary);
      const p=active?.point;
      const label=p?.name||'未确定出口';
      describe('linkActivePlace',p?label+(p.estimated?' · 示意':' · 估计'):active?.name?label:'无固定出口',
        p?label+' · '+(p.estimated?'地区示意':'出口估计')+' · '+km(origin,p):'未确定单一出口');
      put('linkActiveMs',active?.name?this.ms(active.delay):'');
      const title=m.pending?'等待确认':m.selected?'已预选':comparing?(this.source==='initial'?'候选示例':this.source==='hover'?'悬停预览':'候选预览'):
        state==='failed'?'切换未确认':state==='done'?'模拟结果':'候选线路';
      put('linkLabel',this.source==='focus'&&comparing&&!m.selected&&!m.pending?'焦点预览':title);
      const mark=comparing?candidate.Name:'';
      describe('linkName',comparing?this.nice(mark):m.pending?'核对中…':state==='done'?'已更新':
        state==='failed'?'重新选择':'选择节点',comparing?this.full(mark):'');
      const place=comparing?point?.name||'地区未知':m.pending?'等待操作结果':state==='done'?'模拟操作已完成':
        state==='failed'?'查看列表提示':'悬停或按 ↑ ↓ 预览';
      describe('linkPlace',place,point?point.name+' · 地区示意':place);
      put('linkMs',comparing?this.ms(candidate.Delay):'');
      const detail=comparing?summary(candidate,origin,point,m.demo):'';
      const hint=m.pending?(m.slow?'等待时间较长，仍在核对状态':'正在核对线路，完成前请勿重复提交'):
        m.problem?'未确认切换，请查看列表提示':
        state==='done'?'只切换了示例线路，系统代理不变':
        detail||(m.demo?'仅演示选线，系统代理保持不变':m.global?'预览不会切换节点，确认后才会提交':'此模式支持查看各地区的参考位置');
      this.hint=hint;this.mapHint();
      this.prev=m.previous;
      const back=$('linkRecall');
      back.hidden=!this.prev||!!m.pending;
      if(!back.hidden){
        back.title='重新预选 '+this.full(this.prev)+'，确认后才会切换';
        const name='上次 · '+this.nice(this.prev);
        const span=back.querySelector('span');if(span.textContent!==name)span.textContent=name;
      }
      if(this.first){
        if(this.drawer.open)OrbitMotion.play($('linkReadout'),[{opacity:.2,transform:'translateY(9px)'},{opacity:1,transform:'translateY(0)'}],245);
      }else if(this.wasCandidate!==mark){
        OrbitMotion.change($('linkNext'),6);
      }
      this.first=false;this.wasCandidate=mark;
    }
  };
})();
