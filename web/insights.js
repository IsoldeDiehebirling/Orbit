'use strict';
// This view works with a local snapshot. It cannot issue tests or switch a node.
const OrbitInsights=(()=>{
  const make=(tag,cls,...nodes)=>{
    const el=document.createElement(tag);
    if(cls)el.className=cls;
    el.append(...nodes);return el;
  };
  const b=(cls,label,run)=>{
    const el=make('button',cls,label);el.type='button';el.onclick=run;return el;
  };
  const number=n=>Number.isFinite(n)?String(Math.round(n*10)/10):'—';
  const ms=n=>Number.isFinite(n)?Math.round(n)+' ms':'—';
  const score=n=>Number.isFinite(n)?n.toFixed(1):'—';
  const fmtAge=n=>!Number.isFinite(n)||n<0?'暂无测速':n<60000?'1 分钟内':n<3600000?Math.floor(n/60000)+' 分钟前':Math.floor(n/3600000)+' 小时前';
  const range=h=>h===24?'24 小时':h/24+' 天';
  const svg=(type,args)=>{
    const n=document.createElementNS('http://www.w3.org/2000/svg',type);
    for(const [key,val] of Object.entries(args))n.setAttribute(key,val);return n;
  };
  const q=OrbitQuality;
  const blank='—';
  function sampleRows(hours,mode,at){
    // Intentionally synthetic. The preview never joins the user's history.
    const entries=[
      ['US','美国 03',149,155,186,98,10,8,153,121,104],
      ['JP','日本 02',66,69,81,100,4,10,112,68,94],
      ['HK','香港 01',42,55,164,81,31,6,45,0,null],
      ['SG','新加坡 03',81,83,95,100,3,9,79,94,92],
      ['TW','台湾 02',71,82,120,97,12,11,null,null,73],
      ['JP','日本 01',59,62,76,96,6,7,82,null,76],
      ['US','美国 01',137,146,244,92,27,12,120,147,151],
      ['SG','新加坡 05',92,92,92,100,0,2,null,null,null],
      ['TW','台湾 06',0,101,162,71,19,6,null,null,null],
      ['HK','香港 07',-1,0,0,0,0,0,null,null,null]
    ];
    const site=q.scenes[mode].site;
    return entries.map(([code,name,Delay,median,p95,success,jitter,units,ai,video,download],i)=>{
      const ageMs=(i+1)*57000;
      const samples=units<3?units:units*(hours===24?5:hours===168?19:63);
      const ok=Math.round(samples*success/100);
      const siteMs={ai,video,download}[mode],typical=median+((i+hours)%4)*2;
      return {Name:name,Delay,Selected:i===0,CanSelect:true,scoped:true,regions:[code],
        reading:Number.isFinite(siteMs)?{site,at:at-75000,delay:siteMs}:null,
        metrics:{samples,ok,success:samples?100*ok/samples:null,mean:samples?Math.round(.8*typical+.2*p95):null,median:samples?typical:null,
          latest:Delay>0?Delay:null,p95:samples?Math.max(p95,typical):null,jitter:samples?jitter:null,ageMs:samples?ageMs:null,
          firstAt:samples?at-Math.min(hours*3300000,Math.max(samples*1800000,ageMs)):null,lastAt:samples?at-ageMs:null}};
    });
  }
  return class OrbitInsights{
    static practiceRows(){
      // These short, synthetic series belong only to the offline picker.
      const traces=[
        [163,148,155,180,154,152,161,158,149],
        [71,68,74,65,66,69,73,67,66],
        [52,139,65,0,53,46,106,0,42],
        [86,82,85,79,86,86,83,82,81],
        [82,73,90,117,80,71,83,85,71],
        [60,61,69,61,57,74,64,61,59],
        [140,164,237,0,167,184,134,146,137],
        [],[98,91,0,128,0,107,144,82,0],[]
      ];
      return sampleRows(24,'quality',Date.now()).map((n,i)=>({...n,trend:traces[i]}));
    }
    static sampleRoutes(){return sampleRows(24,'quality',0).map(({Name,regions})=>({Name,regions}))}
    constructor({data,choose,preview,onChange,full}={}){
      this.data=data;this.choose=choose;this.preview=preview;this.onChange=onChange;
      this.full=full||String;this.hours=24;this.mode='quality';this.limit=12;
    }
    get isOpen(){return !!this.dialog?.open}
    open({demo=false,mode='quality',hours=24,name=''}={}){
      if(this.isOpen)return;
      this.demo=demo;this.mode=Object.hasOwn(q.scenes,mode)?mode:'quality';
      this.hours=[24,168,720].includes(hours)?hours:24;this.selected=name;this.page=0;
      this.previous=document.activeElement;
      const d=this.dialog=make('dialog','iq');d.id='insightsDialog';d.setAttribute('aria-labelledby','iqTitle');
      const header=make('header','iq-head');
      const icon=svg('svg',{viewBox:'0 0 32 32','aria-hidden':'true'});
      icon.append(svg('path',{d:'M4 25V14 M12 25V6 M20 25V16 M28 25V10','stroke-width':3,'stroke-linecap':'round'}));
      const title=make('h2','','线路评分');title.id='iqTitle';
      const close=b('iq-close','×',()=>this.close());close.setAttribute('aria-label','关闭线路评分');
      const help=this.help=b('iq-help','评分怎么算',()=>this.explain(!this.info.open));
      help.setAttribute('aria-expanded','false');help.setAttribute('aria-controls','iqFormula');
      this.tag=make('span','iq-tag');
      header.append(icon,title,this.tag,help,close);
      const controls=make('div','iq-controls');
      this.modes=make('div','iq-scenes');this.modes.setAttribute('role','group');this.modes.setAttribute('aria-label','用途');
      this.ranges=make('div','iq-ranges');this.ranges.setAttribute('role','group');this.ranges.setAttribute('aria-label','回顾时间');
      for(const [k,item] of Object.entries(q.scenes)){
        const el=b('iq-scene',item.label,()=>{
          if(k===this.mode)return;this.mode=k;this.pickBest();
        });el.dataset.mode=k;this.modes.append(el);
      }
      for(const h of [24,168,720]){
        const el=b('iq-range',range(h),()=>{
          if(h===this.hours)return;this.hours=h;this.pickBest();
        });el.dataset.hours=h;this.ranges.append(el);
      }
      for(const group of [this.modes,this.ranges]){
        group.style.setProperty('--iq-count',group.children.length);
        group.setAttribute('aria-description','左右方向键切换，向下键查看线路');
        group.onkeydown=e=>this.segmentKey(e,group);
        for(const button of group.children)button.title=button.textContent+' · ← → 切换，↓ 查看线路';
      }
      const guide=make('span','iq-guide',make('kbd','','← →'),'切换选项',make('kbd','','↑ ↓'),'浏览线路');
      guide.setAttribute('aria-hidden','true');
      controls.append(this.modes,guide,this.ranges);
      this.main=make('div','iq-main');
      this.summary=make('section','iq-detail');this.summary.setAttribute('aria-label','评分依据');
      this.summary.setAttribute('aria-live','polite');
      this.count=make('b');this.position=make('span');
      this.prev=b('iq-page','‹',()=>this.turn(-1));this.prev.setAttribute('aria-label','上一页');
      this.next=b('iq-page','›',()=>this.turn(1));this.next.setAttribute('aria-label','下一页');
      this.prev.title='上一页 · Page Up';this.next.title='下一页 · Page Down';
      const pages=make('div','iq-pager',this.prev,this.position,this.next);
      pages.onkeydown=e=>this.key(e);
      this.legend=make('span','iq-legend','最近 · 评分');
      const top=make('div','iq-list-head',this.count,this.legend,pages);
      this.list=make('div','iq-list');
      this.list.setAttribute('role','group');this.list.setAttribute('aria-label','线路');
      this.list.setAttribute('aria-description','上下方向键查看，Page Up 和 Page Down 翻页，Home 和 End 跳到首尾');
      this.list.onkeydown=e=>this.key(e);
      this.main.append(this.summary,make('section','iq-rank',top,this.list));
      this.info=make('dialog','iq-sheet');this.info.id='iqFormula';
      this.info.setAttribute('aria-label','评分怎么算');
      this.info.oncancel=e=>{e.preventDefault();this.explain(false)};
      this.note=make('p','iq-note');this.note.setAttribute('role','status');
      this.action=b('iq-action','预选此节点',()=>this.submit());this.action.id='iqChoose';
      const footer=make('footer','iq-foot',this.note,this.action);
      d.append(header,controls,this.main,footer,this.info);
      d.oncancel=e=>{e.preventDefault();this.close()};
      d.onclose=()=>{if(this.dialog===d)this.close()};
      const outside=e=>{const r=d.getBoundingClientRect();return e.target===d&&(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)};
      d.onpointerdown=e=>{this.outside=outside(e)};
      d.onclick=e=>{if(this.outside&&outside(e))this.close()};
      d.onkeydown=e=>{if(e.key==='Escape'&&!e.isComposing){e.preventDefault();e.stopPropagation();if(this.info.open)this.explain(false);else this.close()}};
      document.body.append(d);d.showModal();this.onChange?.(true);
      this.fit();this.refresh(true);
      this.sizer=new ResizeObserver(()=>this.fit());this.sizer.observe(this.list);
      this.modes.querySelector('[aria-pressed=true]').focus({preventScroll:true});
    }
    close(){
      const d=this.dialog;if(!d)return;
      this.sizer?.disconnect();this.sizer=null;this.legend=this.meters=null;
      const old=this.previous;this.dialog=null;
      if(this.info.open)this.info.close();if(d.open)d.close();
      d.remove();d.replaceChildren();
      this.model=this.current=this.rated=this.previous=this.selected=this.signature=this.scopeKey=null;
      for(const k of ['help','tag','modes','ranges','main','summary','count','position','prev','next','list','info','note','action'])this[k]=null;
      if(old?.isConnected&&document.activeElement===document.body)old.focus({preventScroll:true});
      this.onChange?.(false);
    }
    modelAt(at){
      return this.demo?{rows:sampleRows(this.hours,this.mode,at),scope:'离线示例',key:'demo',allow:true}:
        this.data(this.hours,this.mode);
    }
    pickBest(){this.selected='';this.page=0;this.refresh(true)}
    segment(group,key,value){
      const buttons=Array.from(group.children),index=buttons.findIndex(el=>el.dataset[key]===String(value));
      buttons.forEach((button,i)=>{
        button.setAttribute('aria-pressed',String(i===index));button.tabIndex=i===index?0:-1;
      });
      group.style.setProperty('--iq-index',index);
    }
    segmentKey(e,group){
      if(e.ctrlKey||e.altKey||e.shiftKey||e.metaKey||e.isComposing)return;
      if(e.key==='ArrowDown'){
        const row=this.list.querySelector('[aria-pressed=true]');
        if(row){e.preventDefault();this.focusChoice(row)}
        return;
      }
      const buttons=Array.from(group.children),i=buttons.indexOf(e.target),len=buttons.length;
      const index=({ArrowLeft:(i+len-1)%len,ArrowRight:(i+1)%len,Home:0,End:len-1})[e.key];
      if(i<0||index===undefined)return;
      e.preventDefault();
      buttons[index].focus({preventScroll:true});buttons[index].click();
    }
    fit(){
      if(!this.isOpen)return;
      const narrow=innerWidth<=780,box=getComputedStyle(this.list);
      const height=narrow?270:this.list.clientHeight-parseFloat(box.paddingTop)-parseFloat(box.paddingBottom);
      const nominal=Math.min(54,Math.max(40,parseFloat(box.fontSize)*3.32));
      const count=Math.max(1,Math.min(14,Math.floor(height/nominal)));
      this.list.style.setProperty('--iq-row-height',Math.max(39,Math.floor(height/count*10)/10)+'px');
      if(this.limit===count)return;
      this.limit=count;
      if(this.rated){
        this.page=Math.floor(this.index/count);this.renderList(this.list.contains(document.activeElement));
      }
    }
    refresh(force=false){
      if(!this.isOpen)return;
      const at=Date.now(),model=this.modelAt(at);
      // A changed profile or newly selected route invalidates the old preview.
      if(this.scopeKey!=null&&model.key!==this.scopeKey){this.close();return}
      this.scopeKey=model.key;
      const rated=q.rank(model.rows,this.mode,at);
      const key=JSON.stringify([model.note,model.scope,model.allow,model.coverage,this.hours,this.mode,
        rated.map(({node:n,rating:r})=>[n.Name,n.Selected,n.Delay,r.reason,r.site,r.score,n.metrics?.samples,n.metrics?.lastAt,n.reading?.at])]);
      if(!force&&key===this.signature){this.freshness(at);return}
      this.signature=key;this.model=model;this.rated=rated;
      const best=rated.find(v=>v.rating.eligible);
      this.best=best?.node?.Name||'';
      const index=rated.findIndex(v=>v.node.Name===this.selected);
      this.index=index<0?0:index;
      this.selected=rated[this.index]?.node.Name||'';
      this.page=Math.floor(this.index/this.limit);
      this.segment(this.ranges,'hours',this.hours);this.segment(this.modes,'mode',this.mode);
      this.tag.textContent=model.scope||'当前线路';this.tag.title=this.tag.textContent;
      this.count.textContent='可推荐 '+rated.filter(v=>v.rating.eligible).length+' / '+rated.length;
      this.legend.textContent=q.scenes[this.mode].site?(this.demo?'单站优先 · 评分':'实测优先 · 评分'):'最近延迟 · 评分';
      this.renderList(this.list.contains(document.activeElement));
      this.detail();
    }
    freshness(at){
      const m=this.current?.node.metrics,el=this.summary?.querySelector('.iq-age');
      if(el&&m?.samples)el.textContent=fmtAge(m.lastAt?at-m.lastAt:m.ageMs);
    }
    renderList(focus=false){
      const pages=Math.max(1,Math.ceil(this.rated.length/this.limit));
      const pager=document.activeElement;
      this.position.textContent=(this.page+1)+' / '+pages;this.prev.disabled=!this.page;this.next.disabled=this.page+1>=pages;
      this.position.parentElement.hidden=pages===1;
      if((pager===this.prev||pager===this.next)&&pager.disabled)focus=true;
      const before=this.list.scrollTop;this.list.replaceChildren();
      const first=this.page*this.limit;
      this.rated.slice(first,first+this.limit).forEach(({node:n,rating:r},j)=>{
        const i=j+first,active=i===this.index;
        const el=b('iq-row','',()=>this.select(i,true));el.dataset.index=i;
        el.setAttribute('aria-pressed',String(active));el.tabIndex=active?0:-1;
        el.dataset.eligible=String(r.eligible);
        const index=make('small','iq-number',String(i+1).padStart(2,'0'));
        const label=make('span','iq-label',make('strong','',this.full(n.Name)));
        if(n.Selected)label.append(make('small','iq-now','当前'));
        if(r.site==='ok')label.append(make('small','iq-match',this.demo?'单站':'实测'));
        el.title=this.full(n.Name)+' · '+(r.reason||q.detail(n,this.hours));
        const val=make('b','iq-value',score(r.score));
        const latency=r.eligible?ms(n.Delay):n.Delay===0?'未成功':n.Delay<0?'待测':r.site==='failed'?'未测通':r.reason.includes('成功率')?'低成功率':'待核对';
        el.append(index,label,make('span','iq-last',latency),val);
        this.list.append(el);
      });
      if(!this.rated.length)this.list.append(make('p','iq-none','暂无符合筛选条件的线路'));
      this.list.scrollTop=before;
      const active=this.list.querySelector('[aria-pressed=true]');
      if(focus)this.focusChoice(active);
      else active?.scrollIntoView({block:'nearest',inline:'nearest'});
    }
    focusChoice(active=this.list.querySelector('[aria-pressed=true]')){
      const el=active||this.modes.querySelector('[aria-pressed=true]');
      el.focus({preventScroll:true});el.scrollIntoView({block:'nearest',inline:'nearest'});
    }
    select(i,focus){
      if(!this.rated[i])return;
      const changed=this.index!==i;
      this.index=i;this.selected=this.rated[i].node.Name;
      if(this.page!==Math.floor(i/this.limit)){
        this.page=Math.floor(i/this.limit);this.renderList(focus);
      }else{
        const active=this.list.children[i-this.page*this.limit];
        if(changed){
          const old=this.list.querySelector('[aria-pressed=true]');
          old.setAttribute('aria-pressed','false');old.tabIndex=-1;
          active.setAttribute('aria-pressed','true');active.tabIndex=0;
        }
        if(focus)this.focusChoice(active);
      }
      if(changed)this.detail();
    }
    turn(delta){this.select((this.page+delta)*this.limit,true)}
    key(e){
      if(e.ctrlKey||e.altKey||e.shiftKey||e.metaKey||e.isComposing)return;
      const from=Number(e.target.closest('.iq-row')?.dataset.index??this.index);
      const index=({ArrowDown:from+1,ArrowUp:from-1,PageDown:from+this.limit,PageUp:from-this.limit,Home:0,End:this.rated.length-1})[e.key];
      if(index===undefined)return;
      e.preventDefault();this.select(Math.max(0,Math.min(index,this.rated.length-1)),true);
    }
    // Keep the actual gauges mounted. CSS retargets their in-flight values,
    // while the labels, weights and underlying styles change synchronously.
    mountMeters(){
      const v=svg('svg',{viewBox:'0 0 108 108','aria-hidden':'true'});
      for(const [cls,rad] of [['iq-marks',52],['iq-track',45],['iq-arc',45]]){
        v.append(svg('circle',{class:cls,cx:54,cy:54,r:rad,pathLength:100,fill:'none'}));
      }
      const total=make('strong'),caption=make('small'),heading=make('div','iq-heading');
      const overview=make('div','iq-overview',make('div','iq-ring',v,total,caption),heading);
      const signals=make('div','iq-signals'),explain=make('div','iq-explain');
      const bars=['延迟','成功率','波动','P95 延迟'].map(label=>{
        const value=make('strong'),fill=make('i'),weight=make('small');
        const line=make('div','iq-measure',make('span','',label),value,make('span','iq-bar',fill),weight);
        signals.append(line);return {line,value,fill,weight};
      });
      this.summary.replaceChildren(overview,signals,explain);
      return {arc:v.querySelector('.iq-arc'),total,caption,heading,bars,explain};
    }
    detail(){
      const row=this.current=this.rated[this.index],scene=q.scenes[this.mode];
      const onAction=document.activeElement===this.action;
      if(!row){
        this.meters=null;this.action.disabled=true;
        this.summary.replaceChildren(make('h3','iq-empty','还没有可比较的线路'),make('p','iq-text','返回节点页，清空搜索或切换到全部地区后再试。'));
        if(onAction)this.focusChoice();
        this.note.textContent='不会自动测速或切换。';this.action.textContent='预选此节点';return;
      }
      const {node:n,rating:r}=row,m=n.metrics||{};
      const {arc,total,caption,heading,bars,explain}=this.meters??=this.mountMeters();
      const rated=Number.isFinite(r.score)&&!!r.points;
      this.summary.toggleAttribute('data-unrated',!rated);
      arc.style.strokeDashoffset=String(rated?100-r.score:100);
      total.textContent=score(r.score);
      caption.textContent=rated?scene.label+'分':'待评估';
      const title=make('h3','',this.full(n.Name));title.title=title.textContent;
      const verdict=!r.eligible?'暂不推荐':n.Name===this.best?(n.Selected?'当前优选':'优先考虑'):n.Selected?'正在使用':'候选线路';
      const badge=make('div','iq-verdict',make('b','',verdict),make('span','',r.reason||r.confidence));
      badge.dataset.ready=String(r.eligible);
      const sampleCount=!m.samples?'暂无样本':Number.isFinite(m.ok)?m.ok+'/'+m.samples+' 次成功':m.samples+' 次测速';
      const readings=make('div','iq-readings',make('span','',range(this.hours)+' · '+sampleCount),make('span','iq-age',''));
      heading.replaceChildren(badge,title,readings);
      const active=this.rated.find(x=>x.node.Selected)?.node;
      if(!n.Selected&&active?.Delay>0&&n.Delay>0){
        const diff=Math.round(n.Delay-active.Delay);
        const text=diff?'较当前线路'+(diff<0?'低 ':'高 ')+Math.abs(diff)+' ms':'与当前线路延迟相同';
        const el=make('p','iq-delta',text);
        el.dataset.better=String(diff<0);el.title=this.full(active.Name)+' · 最近 '+ms(active.Delay);
        heading.append(el);
      }
      this.freshness(Date.now());
      const values=[ms(n.Delay>0?n.Delay:null),Number.isFinite(m.success)?number(m.success)+'%':blank,ms(m.jitter),ms(m.p95)];
      const hasMedian=Number.isFinite(m.median),hasMean=Number.isFinite(m.mean);
      const tips=['最近延迟占四成，成功样本的'+(hasMedian||!hasMean?'中位数':'平均值')+'占六成','成功次数 ÷ 总次数','所有成功延迟的标准差',
        rated&&!Number.isFinite(m.p95)?'缺少 P95，评分采用平均延迟':'95% 的成功样本不高于这个值'];
      bars.forEach(({line,value,fill,weight},i)=>{
        const point=rated?r.points[i]:0;
        value.textContent=values[i];weight.textContent=scene.weights[i]+'%';
        fill.style.transform='scaleX('+point/100+')';
        line.title=tips[i]+' · 权重 '+scene.weights[i]+'%'+(rated?' · 单项 '+number(point)+' 分':' · 暂无评分');
      });
      const middle=hasMedian?'中位延迟 '+ms(m.median):hasMean?'平均延迟 '+ms(m.mean):'暂无成功样本';
      const target=r.site==='ok'?scene.target+' · '+ms(n.reading.delay):r.site==='failed'?scene.target+' · 未成功':
        scene.target?scene.target+' · 近 10 分钟未测':middle;
      explain.replaceChildren(make('b','',target),make('p','',r.eligible&&r.score===null?'至少 3 次成功才评分。当前仅供参考。':scene.note));
      explain.classList.toggle('is-failed',r.site==='failed');
      this.action.textContent=this.demo?'在地图上预览':n.Selected?'正在使用':'预选此节点';
      this.action.disabled=this.demo?!this.preview:(!this.model.allow||!r.eligible||n.Selected);
      if(onAction&&this.action.disabled)this.focusChoice();
      const note=this.demo?'示例数据仅用于体验，不会连接或切换代理。':
        (!this.model.allow?'当前无法预选线路，评分仅供查看。':
          r.eligible?'预选后，仍需在节点页确认切换。':'只推荐 15 分钟内同一节点上测速成功的线路。');
      const site=scene.site?scene.target+(this.demo?' 单站模拟记录优先。':' 单站实测优先。'):'';
      this.note.textContent=[site,note,m.sessionOnly?'该名称仅在本次运行评分，最多 12 次。':this.model.note,this.model.coverage?'部分样本超出容量。':''].filter(Boolean).join(' ');
    }
    explain(open){
      const sheet=this.info;
      this.help.setAttribute('aria-expanded',String(open));
      if(!open){if(sheet.open)sheet.close();this.help.focus({preventScroll:true});return}
      const scene=q.scenes[this.mode],w=scene.weights;
      const dismiss=b('iq-close','×',()=>this.explain(false));dismiss.setAttribute('aria-label','返回线路评分');
      const cap=make('div','iq-head',make('h2','','评分怎么算'),dismiss);
      const el=make('div','iq-instructions');
      const section=(title,text)=>el.append(make('h3','',title),make('p','',text));
      section('哪些数据能参加','仅比较同一配置、同一节点参数到 gstatic 的测速（地区测速或单测「评分基准」）。最近一次需在 15 分钟内成功。旧版混合记录和同名替换节点的旧数据只在历史页保留。');
      section('怎么算 100 分','延迟 '+w[0]+'%，成功率 '+w[1]+'%，波动 '+w[2]+'%，P95 延迟 '+w[3]+'%。图中横条表示单项得分，右侧百分比表示权重。');
      section('怎样看四个指标','成功率按百分制计分。其余三项使用 100 ÷ (1 + 数值 ÷ 参考值)，参考值依次是 180、30、350 毫秒。延迟取最近一次的 40% 和中位数的 60%。波动取标准差，P95 描述较慢的那部分响应。');
      section('样本少的时候','至少 3 次成功才给分。已有 3 次测速且成功率低于 50% 时暂不推荐。成功 8 次且整个样本跨度达到 1 小时，标作跨时段样本。先看已评分线路，再看样本不足的线路。');
      section('怎样补样本','代理页选择「评分基准」，即可单测任意地区的一个节点。部分含符号的名称不写入历史，只在本次运行保留最近 12 次。');
      section('视频、下载与 AI','分别参考 YouTube、GitHub、ChatGPT。只看本次运行中近 10 分钟的手动单站测速，测通的优先，未测可参考地区成绩，未测通的暂不推荐。单站结果不计入总分，无法说明带宽、登录或内容权限。');
      section('由你决定','这里不会启动测速、写入配置或直接切换。离线示例使用模拟数据。');
      sheet.replaceChildren(cap,el);sheet.showModal();el.scrollTop=0;dismiss.focus({preventScroll:true});
    }
    submit(){
      if(!this.isOpen||this.action.disabled||!this.current)return;
      const name=this.selected,was=this.current.node;
      if(this.demo){this.close();this.preview?.(was);return}
      const at=Date.now(),model=this.modelAt(at),live=model.rows.find(n=>n.Name===name);
      if(model.key!==this.scopeKey||!live||!model.allow||live.Selected||!q.assess(live,this.mode,at).eligible){
        this.refresh(true);
        if(this.note)this.note.textContent='线路或样本已变化，请重新确认。';
        return;
      }
      this.close();this.choose(name);
    }
  };
})();
