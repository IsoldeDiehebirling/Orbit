'use strict';

// A draft exists only while the native dialog is open. The controller receives
// exactly one path, never a set of changes to groups the user only explored.
const OrbitPolicies = (() => {
  const PAGE = 40, DEPTH = 12;
  const DEMO_HINT='选择成员预览，确认仅更新示例。';
  const types = new Map([
    ['select','手动选择'], ['url-test','自动测速'], ['fallback','故障转移'], ['load-balance','负载均衡']
  ]);
  // These are terminal actions. They have no location, protocol or latency.
  const actions=new Map([
    ['DIRECT',['直连','不经过代理节点，直接访问目标。','arrow']],
    ['REJECT',['拒绝连接','拒绝匹配到此组的连接。','close']],
    ['REJECT-DROP',['丢弃连接','丢弃匹配到此组的连接，应用可能等待超时。','close']]
  ]);
  const explain = new Map([
    ['url-test','内核按延迟选择出口，组内成员只读。'],
    ['fallback','内核按顺序选择可用出口，组内成员只读。'],
    ['load-balance','内核为不同连接分配出口，组内成员只读。']
  ]);
  const icons = {
    select:'M3 7h17l-4-4M21 17H4l4 4',
    'url-test':'M2 13h5l3-9 5 16 3-7h4',
    fallback:'M5 4h4v4H5zM5 16h4v4H5zM9 6h5q5 0 5 5v7m-4-4 4 4 4-4M9 18h2',
    'load-balance':'M3 12h3c6 0 5-7 10-7h5l-3-3m0 6 3-3M6 12c6 0 5 7 10 7h5l-3-3m0 6 3-3',
    stack:'m12 3 10 5-10 5L2 8ZM2 12l10 5 10-5M2 16l10 5 10-5',
    close:'M5 5l14 14M5 19 19 5',
    find:'M17 10a7 7 0 1 1-14 0 7 7 0 1 1 14 0Zm-2 5 6 6',
    left:'m15 6-6 6 6 6', right:'m9 6 6 6-6 6',
    check:'m4 12 5 5L20 6', arrow:'M3 12h18l-5-5m0 10 5-5',
    undo:'M3 5v6h6m-6 0 4-4a8 8 0 1 1-1 11',
    target:'M12 1v5m0 12v5M1 12h5m12 0h5M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M14 12a2 2 0 1 1-4 0 2 2 0 1 1 4 0',
    detail:'M4 5h16M4 12h16M4 19h10M18 17l2 2 2-2'
  };
  function icon(key) {
    const ns='http://www.w3.org/2000/svg';
    const svg=document.createElementNS(ns,'svg'), line=document.createElementNS(ns,'path');
    line.setAttribute('d',icons[key]);
    if(key==='check')line.setAttribute('pathLength','1');
    svg.setAttribute('viewBox','0 0 24 24');
    svg.setAttribute('aria-hidden','true');
    svg.append(line);
    return svg;
  }
  function el(tag,cls,...children) {
    const node=document.createElement(tag);
    if(cls)node.className=cls;
    node.append(...children);
    return node;
  }
  const span=(cls,...children)=>el('span',cls,...children);
  const label=(node,text)=>{node.setAttribute('aria-label',text);return node};
  function button(cls,caption,action,...content) {
    const b=el('button',cls,...content);
    b.type='button';
    if(caption){label(b,caption);b.title=caption}
    b.onclick=action;
    return b;
  }
  function search(placeholder,oninput) {
    const input=label(el('input'),placeholder);
    input.type='search';input.placeholder=placeholder;
    input.autocomplete='off';input.spellcheck=false;input.maxLength=160;
    input.oninput=oninput;
    return input;
  }
  function searchBox(input,clear,caption) {
    const reset=button('pg-icon pg-clear',caption,clear,icon('close'));
    return el('div','pg-search',icon('find'),input,reset);
  }
  function noResults(text,reset,caption) {
    const message=el('p','',text);
    message.setAttribute('role','status');
    const empty=el('div','pg-none',message);
    if(reset)empty.append(button('pg-link',caption,reset,'显示全部'));
    return empty;
  }
  const same=(a,b)=>a.length===b.length&&a.every((v,i)=>v===b[i]);
  const validName=s=>typeof s==='string'&&s.length>0&&s.length<=160;
  const fold=s=>s.normalize('NFKC').trim().toLowerCase();
  const isAuto=state=>!!(state.active&&state.automatic);
  const noOutlet='此组没有可用出口，请选择其他组。';
  const autoBlocked='此组没有可用出口。请检查成员或调整手动子组的选择。';
  function unavailable(node) {
    if(node.available!==false)return '';
    const text=typeof node.reason==='string'?node.reason.trim():'';
    return text.slice(0,320)||'当前引擎暂不支持此节点。';
  }

  // Walk backwards from usable leaves once per level, even in a graph with
  // shared subgroups. An automatic group can use any compatible member, but
  // a manual group inside it follows the saved choice. The draft only sends
  // the path down to the first automatic group, never unrelated edits.
  function reachable(v,saved=false,trail=[]) {
    const parents=new Map(),ready=new Set(),queue=[];
    const add=name=>{if(!ready.has(name)){ready.add(name);queue.push(name)}};
    for(const g of v.groups.values()){
      if(trail.includes(g.name))continue;
      const automatic=v.automatic&&g.type!=='select';
      if(automatic&&!saved){
        if(v.savedReady.has(g.name))add(g.name);
        continue;
      }
      const members=saved&&!automatic?[v.original.get(g.name)||g.members[0]]:g.members;
      for(const name of members){
        if(actions.has(name)||v.nodes.get(name)?.available){add(g.name);break}
        if(!v.groups.has(name))continue;
        if(!parents.has(name))parents.set(name,[]);
        parents.get(name).push(g.name);
      }
    }
    let head=0;
    for(let depth=trail.length+1;head<queue.length&&depth<DEPTH;depth++){
      const stop=queue.length;
      while(head<stop)for(const name of parents.get(queue[head++])||[])add(name);
    }
    return ready;
  }
  function list(labelText) {
    const panel=label(el('div','pg-list'),labelText);
    panel.setAttribute('role','group');
    panel.addEventListener('focusin',e=>{
      if(!e.target.matches('.pg-group,.pg-member'))return;
      const old=panel.querySelector('[tabindex="0"]');
      if(old)old.tabIndex=-1;
      e.target.tabIndex=0;
    });
    return panel;
  }
  function selectedRow(panel) {
    return panel.querySelector('[aria-pressed="true"], [aria-current="true"], [data-blocked-choice]')||panel.querySelector('.pg-group,.pg-member');
  }
  // Keep complete rows at both ends of the list even when the window changes
  // size. No scroll listener, timer or background work is needed.
  function fit(panel) {
    const first=panel.querySelector('.pg-group,.pg-member'),height=panel.clientHeight;
    if(!height||!first)return;
    panel.style.removeProperty('--pg-height');
    const gap=first.classList.contains('pg-group')?4:0;
    const nominal=first.getBoundingClientRect().height;
    const count=Math.max(1,Math.min(Math.round((height+gap)/(nominal+gap)),Math.floor(height/47)));
    panel.style.setProperty('--pg-height',((height+gap)/count-gap)+'px');
  }
  function reveal(panel,focus=false) {
    const item=selectedRow(panel);
    if(!item)return;
    item.tabIndex=0;
    item.scrollIntoView({block:'nearest',inline:'nearest'});
    if(focus)item.focus({preventScroll:true});
  }
  function summary(text,values,original,reason='') {
    const line=el('div','pg-route',span('pg-caption',text));
    if(reason||!values.length){
      line.title=reason||'无法解析这条线路';
      line.append(span('pg-missing pg-clip',line.title));
      return line;
    }
    const visible=values.length>5?[values[0],values[1],'+ '+(values.length-4)+' 级',...values.slice(-2)]:values;
    for(const [i,value] of visible.entries()){
      if(i)line.append(icon('arrow'));
      const folded=values.length>5&&i===2;
      const segment=el('bdi',folded?'pg-fold':'pg-clip',value);
      if(original){
        const changed=folded?!same(values.slice(2,-2),original.slice(2,-2)):
          value!==original[values.length>5&&i>2?values.length-5+i:i];
        if(changed)segment.classList.add('pg-changed');
      }
      line.append(segment);
    }
    line.title=values.join(' → ');
    label(line,text+' '+line.title);
    return line;
  }

  return class OrbitPolicies {
    constructor({apply}) {
      this.apply=apply;
      this.dialog=label(el('dialog'),'策略组');
      this.dialog.id='policyDialog';
      this.dialog.oncancel=e=>{e.preventDefault();this.close()};
      this.dialog.onclose=()=>{if(!this.dialog.open)this.clear()};
      this.dialog.onkeydown=e=>this.key(e);
      (document.getElementById('shell')||document.body).append(this.dialog);
    }

    open(model) {
      this.close();
      if(!model||!Array.isArray(model.groups)||!model.groups.length||model.groups.length>128||
         !Array.isArray(model.nodes)||model.nodes.length>2048||
         model.choices!=null&&!Array.isArray(model.choices))return false;
      const groups=new Map(),nodes=new Map(),choices=new Map(),children=new Set();
      for(const n of model.nodes){
        if(!n||!validName(n.name)||nodes.has(n.name)||actions.has(n.name))return false;
        const code=/^[A-Z]{2}$/.test(n.code)&&n.code!=='ZZ'?n.code:'··';
        const protocol=typeof n.protocol==='string'?n.protocol.toUpperCase().slice(0,32):'';
        nodes.set(n.name,{code,protocol,available:n.available!==false,reason:unavailable(n)});
      }
      let total=0;
      for(const g of model.groups){
        if(!g||!validName(g.name)||!types.has(g.type)||groups.has(g.name)||nodes.has(g.name)||actions.has(g.name)||
           !Array.isArray(g.members)||g.members.length>2179||!g.members.every(validName))return false;
        total+=g.members.length;
        if(total>16384)return false;
        groups.set(g.name,{name:g.name,type:g.type,members:g.members.slice()});
        for(const item of g.members)if(!nodes.has(item)&&!actions.has(item))children.add(item);
      }
      for(const c of model.choices||[])if(c&&groups.get(c.group)?.members.includes(c.member))
        choices.set(c.group,c.member);
      const root=groups.get(model.focusGroup)||groups.get(model.choice)||[...groups.values()].find(g=>!children.has(g.name))||groups.values().next().value;
      this.view={groups,nodes,choices,original:new Map(choices),trail:[root.name],frames:[],start:root.name,page:0,details:false,
        id:model.id,demo:model.demo===true,active:!!model.active,automatic:isAuto(model),mode:model.mode,choice:model.choice,
        busy:!!model.busy,profile:String(model.name||'')};
      if(this.view.automatic)this.view.savedReady=reachable(this.view,true);
      this.view.ready=reachable(this.view);
      this.view.live=this.current(model);
      this.build();
      this.drawGroups();
      this.drawLevel();
      this.dialog.showModal();
      this.sizer=new ResizeObserver(items=>items.forEach(item=>fit(item.target)));
      this.sizer.observe(this.ui.groups);this.sizer.observe(this.ui.members);
      fit(this.ui.groups);fit(this.ui.members);
      reveal(this.ui.groups);reveal(this.ui.members);
      // On touch screens the virtual keyboard would obscure most of the list.
      const first=matchMedia('(pointer: coarse)').matches?selectedRow(this.ui.groups):this.ui.groupSearch;
      first?.focus({preventScroll:true});
      return true;
    }
    current(model) {
      if(Array.isArray(model.route)&&model.route.length&&model.route.length<=16&&model.route.every(validName))
        return model.route.slice();
      if(!validName(model.choice))return [];
      if(!model.active&&this.view.groups.has(model.choice))
        return this.resolve(model.choice,this.view.original).route;
      return [model.choice];
    }
    update(model) {
      const v=this.view;
      if(!this.dialog.open||!v)return;
      // Never apply a preview to a different session, a changed selection or a
      // silently replaced group with the same display name.
      if(!model||model.id!==v.id||!!model.active!==v.active||isAuto(model)!==v.automatic||
         !Array.isArray(model.groups)||!Array.isArray(model.nodes)||model.choices!=null&&!Array.isArray(model.choices)||
         model.mode!==v.mode||model.choice!==v.choice||model.groups?.length!==v.groups.size||
         model.nodes?.length!==v.nodes.size||model.nodes.some(n=>!n||v.nodes.get(n.name)?.reason!==unavailable(n))||
         model.groups.some(g=>!g||!Array.isArray(g.members)||!v.groups.has(g.name)||
          g.type!==v.groups.get(g.name).type||!same(g.members,v.groups.get(g.name).members))){
        this.close();return;
      }
      const incoming=new Map((model.choices||[]).filter(Boolean).map(c=>[c.group,c.member]));
      for(const g of v.groups.values())if(!this.locked(g)&&
         (incoming.get(g.name)||g.members[0])!==(v.original.get(g.name)||g.members[0])){
        this.close();return;
      }
      const live=this.current(model),name=String(model.name||'');
      if(v.profile!==name){v.profile=name;this.ui.profile.textContent=this.ui.profile.title=name}
      if(v.busy===!!model.busy&&same(v.live,live))return;
      v.busy=!!model.busy;v.live=live;
      this.drawRoute();
      this.markMembers();
    }
    close() {
      if(this.dialog.open)this.dialog.close();
      this.clear();
    }
    clear() {
      this.sizer?.disconnect();this.sizer=null;
      this.dialog.replaceChildren();
      this.view=this.ui=null;
    }
    commit() {
      if(!this.dialog.open||!this.view||this.view.busy)return;
      const path=this.path();
      if(!path.length)return;
      if(this.view.demo){
        const v=this.view;v.live=path;v.start=v.choice=path[0];v.original=new Map(v.choices);
        this.drawGroups();this.drawRoute();this.markMembers();
        this.ui.help.textContent='已更新演示线路。退出后清空，不会连接网络。';
        return;
      }
      this.close();
      this.apply(path);
    }
    locked(group) {return this.view.automatic&&group.type!=='select'}
    group() {return this.view.groups.get(this.view.trail.at(-1))}
    selection(group) {return this.view.choices.get(group.name)||group.members[0]}
    blocked(name) {
      const v=this.view,child=v.groups.get(name);
      if(!child)return v.nodes.get(name)?.reason??(actions.has(name)?'':'找不到此成员。');
      if(v.trail.includes(name))return '此组会形成循环线路。';
      if(v.trail.length>=DEPTH)return '此组超出线路层级限制。';
      if(v.options.has(name))return '';
      if(this.locked(child))return autoBlocked;
      return this.locked(this.group())&&v.ready.has(name)?'此组当前的选择不可用，请先在入口组中调整。':noOutlet;
    }
    resolve(name=this.view.trail[0],choices=this.view.choices) {
      const {groups,nodes,savedReady}=this.view,route=[];
      while(groups.has(name)){
        if(route.includes(name)||route.length>=DEPTH)return {route,reason:'线路存在循环或层级过深。'};
        const g=groups.get(name);
        route.push(name);
        if(!g.members.length)return {route,reason:'此组暂无成员。'};
        if(this.locked(g))return {route,reason:savedReady.has(name)?'':autoBlocked};
        name=choices.get(name)||g.members[0];
        if(!g.members.includes(name))return {route,reason:'找不到此成员。'};
      }
      if(!nodes.has(name)&&!(route.length&&actions.has(name)))return {route,reason:'找不到此成员。'};
      route.push(name);
      const reason=nodes.get(name)?.reason;
      return {route,reason:reason?'请改选其他成员 · '+name+' · '+reason:''};
    }
    path(name,choices) {
      const {route,reason}=this.resolve(name,choices);
      return reason?[]:route;
    }
    build() {
      const v=this.view,u=this.ui={};
      const close=button('pg-icon','关闭策略组',()=>this.close(),icon('close'));
      u.profile=span('pg-profile pg-clip',v.profile);u.profile.title=v.profile;
      const title=el('div','pg-heading',icon('stack'),el('h2','','策略组'),u.profile);
      const hasAuto=[...v.groups.values()].some(g=>g.type!=='select');
      const automatic=span('pg-state',v.demo?'示例数据 · 不联网':v.automatic?'自动策略已启用':v.active&&hasAuto?'自动策略已关闭':v.active?'手动选择':'启动预选');
      automatic.classList.toggle('pg-on',v.automatic);
      u.reset=button('pg-link pg-reset','重置预览',()=>this.reset(),icon('undo'),span('','重置预览'));
      u.reset.hidden=true;
      const header=el('div','pg-head',title,u.reset,automatic,close);

      u.groupSearch=search('搜索策略组',()=>this.drawGroups());
      u.type=label(el('select','pg-type'),'筛选策略类型');
      u.type.append(new Option('全部类型',''),...[...types].map(([key,name])=>new Option(name,key)));
      u.type.onchange=()=>this.drawGroups();
      u.groupCount=span('pg-count');
      const sideHead=el('div','pg-tools',el('h3','','入口组',u.groupCount),u.type);
      u.groups=list('选择入口组');
      const side=el('div','pg-side',sideHead,searchBox(u.groupSearch,()=>this.clearSearch(true),'清空策略组搜索'),u.groups);

      u.parent=span('pg-clip');
      u.back=button('pg-icon pg-back','返回上一级',()=>this.up(),icon('left'),u.parent);
      u.back.setAttribute('aria-keyshortcuts','Alt+ArrowLeft');
      u.name=el('h3','pg-clip');
      u.count=span('pg-count');
      u.kind=span('pg-kind');
      u.promote=button('pg-link','将当前组设为入口',()=>this.root(this.group().name,true),icon('target'),'设为入口');
      const top=el('div','pg-tools',u.back,u.name,u.count,u.kind,u.promote);
      u.search=search('搜索组内节点、子组或协议',()=>this.filterMembers(!fold(u.search.value)));
      u.help=el('p','pg-hint');
      u.members=list('组内成员');
      u.members.setAttribute('aria-describedby','pgHint');
      u.members.onanimationend=e=>{if(e.target===u.members&&e.animationName==='pg-turn')delete u.members.dataset.step};
      u.help.id='pgHint';
      u.reason=el('p','pg-reason');
      const guide=el('div','pg-guide',u.help,u.reason);
      const inspect=e=>{
        const row=e.target.closest('.pg-member');
        if(!row||row.contains(e.relatedTarget))return;
        const next=e.type.endsWith('out')?
          u.members.querySelector(e.type==='pointerout'?'.pg-member:focus':'.pg-member:hover'):row;
        this.explainMember(next);
      };
      for(const event of ['focusin','focusout','pointerover','pointerout'])u.members.addEventListener(event,inspect);
      u.prev=button('pg-icon','上一页',()=>this.step(-1),icon('left'));
      u.next=button('pg-icon','下一页',()=>this.step(1),icon('right'));
      u.jump=label(el('select'),'跳转至成员页');
      u.jump.onchange=()=>this.page(+u.jump.value);
      u.pager=el('div','pg-pager',u.prev,u.jump,u.next);
      u.main=el('div','pg-main',top,searchBox(u.search,()=>this.clearSearch(false),'清空成员搜索'),u.members,el('div','pg-note',guide,u.pager));
      u.full=el('div','pg-main pg-full');u.full.hidden=true;
      const body=el('div','pg-body',side,u.main,u.full);

      u.routes=el('div','pg-routes');u.routes.setAttribute('aria-live','polite');
      u.details=button('pg-icon pg-expand','查看完整线路',()=>this.details(!v.details),icon('detail'),span('','详情'));
      u.details.setAttribute('aria-expanded','false');
      const cancel=button('cl-btn','',()=>this.close(),v.demo?'退出演示':'取消');
      u.apply=button('cl-cta pg-use','',()=>this.commit());
      const footer=el('div','pg-foot',u.routes,u.details,cancel,u.apply);
      this.dialog.replaceChildren(header,body,footer);
    }

    clearSearch(side,all=false) {
      const u=this.ui,input=side?u.groupSearch:u.search;
      if(side&&all)u.type.value='';
      input.value='';
      input.oninput();
      input.focus({preventScroll:true});
    }
    reset() {
      // Restore just this dialog's draft. No command reaches the running session.
      const v=this.view;
      v.choices=new Map(v.original);
      this.root(v.start,true);
    }
    drawGroups() {
      const u=this.ui,v=this.view,query=fold(u.groupSearch.value);
      const items=[];
      for(const group of v.groups.values()){
        const {name,type,members}=group,kind=types.get(type);
        if(u.type.value&&type!==u.type.value||query&&!fold([name,type,kind].join(' ')).includes(query))continue;
        const ready=v.ready.has(name);
        const detail=ready?kind+' · '+members.length+' 项':'无可用出口 · '+kind;
        const info=span('pg-info',el('bdi','pg-clip',name),el('small','pg-clip',detail));
        const row=button('pg-group','',()=>this.root(name),span('pg-symbol',icon(type)),info);
        row.dataset.kind=type;
        row.title=name;row.tabIndex=-1;
        // Keep the group browsable so its blocked members can be inspected.
        if(!ready){row.dataset.blocked='';row.setAttribute('aria-description','查看不可用的成员和原因。')}
        row.setAttribute('aria-pressed',String(v.trail[0]===name));
        if(name===v.choice)row.append(span('pg-live',v.demo?'示例':v.active&&v.mode!=='direct'?'当前':'已预选'));
        items.push(row);
      }
      u.groupCount.textContent=String(items.length);
      u.groups.replaceChildren(...(items.length?items:[noResults('未找到策略组',()=>this.clearSearch(true,true),'显示全部策略组')]));
      u.groups.scrollTop=0;
      fit(u.groups);reveal(u.groups);
    }

    root(name,promote=false) {
      const v=this.view,u=this.ui;
      v.trail=[name];v.frames.length=0;
      this.details(false);
      if(promote){
        u.groupSearch.value=u.type.value='';
        this.drawGroups();
      }else{
        for(const b of u.groups.querySelectorAll('.pg-group')){
          const chosen=b.title===name;
          b.setAttribute('aria-pressed',String(chosen));
          b.tabIndex=chosen?0:-1;
        }
      }
      this.drawLevel(promote,'root');
    }
    up() {
      if(this.view.trail.length<2)return;
      this.view.trail.pop();
      this.drawLevel(true,'back',this.view.frames.pop());
    }
    choose(member) {
      const v=this.view,g=this.group();
      if(this.locked(g)||!g.members.includes(member)||this.blocked(member))return;
      if(v.groups.has(member)){
        v.choices.set(g.name,member);
        v.frames.push({query:this.ui.search.value,top:this.ui.members.scrollTop});
        v.trail.push(member);
        this.drawLevel(true,'child');
      }else if(v.nodes.has(member)||actions.has(member)){
        v.choices.set(g.name,member);
        this.markMembers();
        this.drawRoute();
        if(v.demo)this.ui.help.textContent=DEMO_HINT;
      }
    }
    drawLevel(focus=false,step='',frame=null) {
      const u=this.ui,v=this.view,g=this.group();
      v.options=this.locked(g)?v.savedReady:g.members.some(n=>v.groups.has(n))?reachable(v,false,v.trail):v.ready;
      delete u.members.dataset.step;
      u.name.textContent=u.name.title=g.name;
      u.kind.textContent=types.get(g.type);
      u.kind.dataset.kind=g.type;
      u.back.hidden=u.promote.hidden=v.trail.length===1;
      u.parent.textContent=v.trail.at(-2)||'';
      u.back.title='返回上一级 · '+u.parent.textContent;
      u.search.value=frame?.query||'';
      label(u.members,g.name+'的组内成员');
      u.help.textContent=!v.ready.has(g.name)?(this.locked(g)?autoBlocked:noOutlet):
        v.demo?DEMO_HINT:this.locked(g)?explain.get(g.type):g.type!=='select'?
        (v.active?'本次按手动选择。下次启动可开启自动策略。':'当前按手动预选。启动时可开启自动策略。'):
        g.members.some(n=>v.groups.has(n))?'点击子组继续选择，确认前线路不变。':'选择组内节点，确认前线路不变。';
      this.filterMembers(true,focus);
      if(frame){
        u.members.scrollTop=frame.top;
        selectedRow(u.members)?.scrollIntoView({block:'nearest',inline:'nearest'});
      }
      this.drawRoute();
      if(step&&document.documentElement.dataset.motion!=='reduce'&&!matchMedia('(prefers-reduced-motion: reduce)').matches)
        u.members.dataset.step=step;
    }
    filterMembers(keep,focus=false) {
      const u=this.ui,v=this.view,g=this.group(),q=fold(u.search.value);
      v.filtered=q?g.members.filter(n=>{
        const child=v.groups.get(n),node=v.nodes.get(n);
        return fold([n,child?.type,types.get(child?.type),node?.code,node?.protocol,actions.get(n)?.[0],this.blocked(n)?'不可用':'',node?.reason].join(' ')).includes(q);
      }):g.members;
      u.count.textContent=(q?v.filtered.length+' / ':'')+g.members.length+' 项';
      const current=this.locked(g)?this.now(g):this.selection(g);
      const pages=Math.ceil(v.filtered.length/PAGE);
      u.pager.hidden=pages<2;
      u.jump.replaceChildren(...Array.from({length:pages},(_,i)=>new Option((i+1)+' / '+pages,String(i))));
      this.page(keep?Math.max(0,Math.floor(v.filtered.indexOf(current)/PAGE)):0,focus);
    }
    step(delta) {this.page(this.view.page+delta,true)}
    explainMember(row) {
      const hint=this.ui.reason,text=row?.hasAttribute('data-blocked')?row.getAttribute('aria-description'):'';
      if(hint.textContent===text)return;
      hint.textContent=hint.title=text;
      hint.scrollTop=0;
    }
    page(index,focus=false) {
      const u=this.ui,v=this.view,g=this.group(),auto=this.locked(g);
      if(index<0||index>0&&index*PAGE>=v.filtered.length)return;
      v.page=index;
      u.jump.value=String(index);
      u.prev.disabled=index===0;
      u.next.disabled=(index+1)*PAGE>=v.filtered.length;
      const entries=v.filtered.slice(index*PAGE,(index+1)*PAGE);
      const rows=entries.map(name=>{
        const child=v.groups.get(name),node=v.nodes.get(name);
        const action=actions.get(name),reason=this.blocked(name),disabled=auto||!!reason;
        const detail=reason?(node?.protocol?node.protocol+' · ':'')+reason:
          child?'子组 · '+types.get(child.type)+' · '+child.members.length+' 项':action?'内置动作 · '+action[0]:node?.protocol||'节点';
        const mark=child?icon(child.type):action?icon(action[2]):node?.code||'··';
        const row=button('pg-member','',()=>this.choose(name),
          span('pg-symbol',mark),span('pg-info',el('bdi','pg-clip',name),el('small','pg-clip',detail)),
          span('pg-status'),span('pg-next',child&&!disabled?icon('right'):''));
        row.title=name;row.tabIndex=-1;
        if(child)row.dataset.kind=child.type;
        if(action){row.dataset.kind='builtin';row.setAttribute('aria-description',action[1])}
        if(reason){
          row.dataset.blocked='';
          row.setAttribute('aria-description',reason);
          row.querySelector('.pg-info').title=detail;
        }
        if(disabled){row.setAttribute('aria-disabled','true');row.onclick=null}
        return row;
      });
      const empty=()=>g.members.length?noResults('没有匹配的成员',()=>this.clearSearch(false),'显示全部组内成员'):noResults('此组暂无成员');
      this.explainMember();
      u.members.replaceChildren(...(rows.length?rows:[empty()]));
      u.members.scrollTop=0;
      this.markMembers();
      fit(u.members);reveal(u.members,focus);
      if(!rows.length&&focus)u.search.focus();
    }
    now(group) {
      const live=this.view.live,i=live.indexOf(group.name);
      return i<0?'':live[i+1]||'';
    }
    markMembers() {
      const v=this.view,g=this.group(),auto=this.locked(g),actual=this.now(g),draft=auto?actual:this.selection(g);
      const label=v.demo?'示例':v.active&&v.mode!=='direct'?'当前':'已预选';
      for(const row of this.ui.members.querySelectorAll('.pg-member')){
        const blocked=row.hasAttribute('data-blocked'),yes=!blocked&&draft===row.title,live=actual===row.title;
        // Reveal a stale choice on its original page without showing a check.
        if(blocked)row.toggleAttribute('data-blocked-choice',draft===row.title);
        const state=row.querySelector('.pg-status');
        const key=blocked?'blocked':live?(yes?'both':'current'):yes?'draft':'none';
        if(state.dataset.state===key)continue;
        row.setAttribute(auto?'aria-current':'aria-pressed',String(yes));
        state.dataset.state=key;
        if(blocked)state.textContent='不可用';
        else if(yes)state.replaceChildren(icon('check'),live?label:'已选');
        else state.textContent=live?label:'';
      }
    }

    details(open,restore=false) {
      const v=this.view,u=this.ui;
      if(open===v.details)return;
      v.details=open;
      if(open)v.beforeDetails=u.members.scrollTop;
      u.full.hidden=!open;u.main.hidden=open;
      const caption=open?'返回组内成员':'查看完整线路';
      label(u.details,caption);u.details.title=caption;
      u.details.setAttribute('aria-expanded',String(open));
      if(open){
        u.return=button('pg-link','',()=>this.details(false,true),icon('left'),'返回组内');
        u.timeline=el('div','pg-timeline');
        u.timeline.tabIndex=0;
        u.full.replaceChildren(el('div','pg-tools',el('h3','','线路详情'),u.return),u.timeline);
        this.drawRoute();
        u.return.focus();
      }else{
        u.full.replaceChildren();
        u.timeline=u.return=null;
        u.members.scrollTop=v.beforeDetails;
        if(restore){
          // If the user scrolled away from the last focused row, preserve that
          // position and give keyboard control to the first visible row.
          let target=u.members.querySelector('.pg-member[tabindex="0"]');
          if(target){
            const bounds=u.members.getBoundingClientRect(),row=target.getBoundingClientRect();
            if(row.bottom<=bounds.top+1||row.top>=bounds.bottom-1)
              target=u.members.children[Math.round(u.members.scrollTop/Math.max(1,row.height))]||target;
          }
          (target||u.search).focus({preventScroll:true});
        }
      }
    }
    drawRoute() {
      const v=this.view,u=this.ui,{route:path,reason}=this.resolve(),routing=v.active&&v.mode!=='direct';
      const target=!reason&&v.groups.get(path.at(-1));
      const current=v.demo?'示例线路':routing?'当前线路':v.mode==='direct'?'直连预选':'现有预选';
      const preview=v.demo?'线路预览':routing?'线路预览':'新的预选';
      const live=v.automatic&&v.groups.get(v.live.at(-1))?.type==='load-balance'?v.live.concat('按连接分配'):v.live;
      const shown=target?path.concat(target.type==='load-balance'?'按连接分配':'内核自动选择'):path;
      // Keep periodic busy/automatic updates from repeating announcements and
      // restarting the choice animation when the preview hasn't changed.
      const prior=v.drawn;
      const changed=!same(path,this.resolve(v.start,v.original).route);
      u.reset.hidden=!changed;
      const liveChanged=!prior||!same(live,prior.live);
      const previewChanged=!prior||!same(shown,prior.shown)||prior.changed!==changed||prior.reason!==reason;
      if(liveChanged){
        const first=summary(current,live);
        if(prior)u.routes.firstElementChild.replaceWith(first);else u.routes.append(first);
      }
      if(previewChanged){
        const second=summary(preview,shown,changed?live:null,reason);
        second.classList.toggle('pg-draft',changed);
        if(prior)u.routes.lastElementChild.replaceWith(second);else u.routes.append(second);
      }
      v.drawn={live,shown,changed,reason};
      const action=actions.get(path.at(-1));
      u.apply.textContent=v.demo?'应用到示例':v.busy?'处理中…':routing?(action?'使用'+action[0]:'使用此线路'):v.active?'预选线路':'设为启动线路';
      u.apply.disabled=v.busy||!!reason||!path.length;
      u.apply.title=reason||(v.mode==='direct'?'保持直连，仅更新预选线路':shown.join(' → ')+(action?' · '+action[1]:''));
      if(v.details&&(!u.timeline.childElementCount||liveChanged||previewChanged)){
        const block=(title,chain,issue='')=>{
          const box=el('div','pg-chain',el('h4','',title));
          if(!chain.length)box.append(el('p','pg-missing','无法解析这条线路'));
          for(const name of chain)box.append(el('bdi','',name));
          if(issue)box.append(el('p','pg-missing',issue));
          return box;
        };
        u.timeline.replaceChildren(block(current,live),block(preview,shown,reason));
      }
    }

    key(e) {
      // Let the platform handle Tab and dialog cancellation. Prevent the host
      // shortcuts underneath this modal (including Escape) from also firing.
      e.stopPropagation();
      if(!this.view||e.isComposing||e.defaultPrevented)return;
      const v=this.view,u=this.ui,t=e.target;
      if(e.ctrlKey&&!e.altKey&&e.code==='KeyF'){
        e.preventDefault();
        const field=t.closest('.pg-side')||v.details?u.groupSearch:u.search;
        field.focus();field.select();return;
      }
      if(e.altKey&&e.key==='ArrowLeft'){
        e.preventDefault();
        if(v.details)this.details(false,true);else this.up();
        return;
      }
      if(e.key==='F5'||e.key==='F11'||e.ctrlKey&&e.code==='KeyM'){e.preventDefault();return}
      if(e.ctrlKey||e.altKey||e.metaKey)return;
      if(t===u.groupSearch||t===u.search){
        if(e.key==='Escape'&&t.value){e.preventDefault();this.clearSearch(t===u.groupSearch);return}
        if(e.key==='ArrowDown'||e.key==='Enter'){
          e.preventDefault();
          const first=selectedRow(t===u.groupSearch?u.groups:u.members);
          if(first){first.focus();if(e.key==='Enter')first.click()}
        }
        return;
      }
      const members=t.classList.contains('pg-member');
      if(!members&&!t.classList.contains('pg-group'))return;
      const area=members?u.members:u.groups,items=area.children;
      const index=Array.prototype.indexOf.call(items,t);
      if(index<0)return;
      if(e.key==='ArrowRight'){
        e.preventDefault();
        if(!members){this.root(t.title);reveal(u.members,true)}
        else if(v.groups.has(t.title))t.click();
        return;
      }
      if(e.key==='ArrowLeft'&&members){
        e.preventDefault();
        if(v.trail.length>1)this.up();
        else (selectedRow(u.groups)||u.groupSearch).focus();
        return;
      }
      const count=members?v.filtered.length:items.length;
      const at=members?v.page*PAGE+index:index;
      const jump=Math.max(1,Math.floor(area.clientHeight/t.offsetHeight));
      const next={ArrowDown:at+1,ArrowUp:at-1,PageUp:at-jump,PageDown:at+jump,Home:0,End:count-1};
      if(!Object.hasOwn(next,e.key))return;
      e.preventDefault();
      const dst=Math.max(0,Math.min(count-1,next[e.key]));
      if(members&&Math.floor(dst/PAGE)!==v.page)this.page(Math.floor(dst/PAGE));
      const item=items[members?dst%PAGE:dst];
      item?.focus();
      item?.scrollIntoView({block:'nearest',inline:'nearest'});
    }
  };
})();
