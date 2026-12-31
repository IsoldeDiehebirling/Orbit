'use strict';
// Previewing a plan is local. Only the host can change the routing mode.
window.PrismPlans=({root,screen,icon,make,btn,choose,back,smart})=>{
  const plans=[
    {id:'rule',title:'日常上网',hint:'按网站自动选择连接方式',
      detail:'按已有设置自动分配。有些网站用订阅线路，有些直接访问，少数可能被拦截。',
      compare:['浏览、工作和影音混用','仅用线路的部分计入','平时不用来回切换','设置不合适时，个别网站可能打不开']},
    {id:'global',title:'统一线路',hint:'让应用尽量用同一条线路',
      detail:'交给星轨的新连接都走你选的线路。线路失效时，这些应用可能一起断网。',
      compare:['多个应用想用同一条线路','通常用得更多','方便排查哪条线路有问题','本地服务可能变慢，更依赖主线路']},
    {id:'direct',title:'直接上网',hint:'只用电脑本来的网络',
      detail:'不使用订阅线路。网站可能看到你本地网络的地址，星轨仍会保持运行。',
      compare:['访问本地服务，或排查网络','不用订阅流量','不受订阅线路故障影响','部分网站可能打不开']}
  ];
  const plan=id=>plans.find(p=>p.id===id);
  const el=(tag,key,text)=>make(tag,'pl75-'+key,text);
  const set=(element,value)=>{if(element.textContent!==value)element.textContent=value};
  const glyph=(name,size)=>{const n=el('span','icon');n.setAttribute('aria-hidden','true');n.innerHTML=icon(name,size);return n};
  let ui=null,state=null,preview=plans[0],signature='';
  // Three miniature route diagrams, with no user data or network requests.
  function diagram(id){
    const node=el('span','diagram');
    node.setAttribute('aria-hidden','true');
    const fork=id==='rule',direct=id==='direct',y=fork?11:23;
    const wire=fork?'M10 23H30C43 23 43 11 56 11H113':'M10 23H113';
    node.innerHTML='<svg width="124" height="46" viewBox="0 0 124 46" fill="none" stroke="currentColor" stroke-linecap="round">'+
      '<path d="'+wire+'" stroke-width="6" opacity=".09"/><path d="'+wire+'" stroke-width="2.2"/>'+
      (fork?'<path d="M30 23C43 23 43 36 56 36H113" stroke-width="2.2" stroke-dasharray="2 4"/><circle cx="113" cy="36" r="4" fill="currentColor"/>':'')+
      '<circle cx="10" cy="23" r="9" fill="currentColor" stroke="none" opacity=".14"/><circle cx="10" cy="23" r="4.5" fill="currentColor"/>'+
      (direct?'':'<g transform="translate(70 '+y+')"><rect x="-10" y="-10" height="20" width="20" rx="7" fill="currentColor" stroke="none"/><path d="M-4 0H4M1 -3L4 0 1 3" stroke="white" stroke-width="1.8" stroke-linejoin="round"/></g>')+
      '<circle cx="113" cy="'+y+'" r="5" fill="var(--pl-paper)" stroke-width="2.4"/></svg>';
    return node;
  }
  function button(key,title,run){
    const b=btn('pl75-'+key,null,title);
    b.onclick=e=>{
      e.stopPropagation();
      if(!e.defaultPrevented&&ui&&ui.page.contains(b)&&screen.contains(ui.page)&&root.contains(screen)&&!b.disabled&&!b.hidden)run();
    };
    return b;
  }
  function mount(){
    const page=el('section','page'),wrap=el('div','wrap'),head=el('header','head');
    page.setAttribute('aria-label','星轨推荐方案');
    const home=button('back','返回概览',back),current=el('span','current');
    home.append(glyph('back',18));current.setAttribute('role','status');
    head.append(home,el('h2','title','星轨推荐方案'),current);
    const group=el('div','choices');
    group.setAttribute('role','group');group.setAttribute('aria-label','选择方案预览，应用后生效');
    const cards=plans.map(p=>{
      const card=button('choice',null,()=>{if(!state.attempt){preview=p;paint()}});
      card.dataset.plan=p.id;
      const top=el('span','top'),name=el('strong','name',p.title),check=el('span','check');
      check.append(glyph('tick',13));top.append(name);
      if(p.id==='rule')top.append(el('span','badge','官方推荐'));
      top.append(check);card.append(diagram(p.id),top,el('span','hint',p.hint));
      group.append(card);return card;
    });
    group.onkeydown=e=>{
      if(e.altKey||e.ctrlKey||e.metaKey||e.shiftKey||e.isComposing||state?.attempt)return;
      const i=cards.indexOf(e.target);
      if(i<0)return;
      const next={ArrowLeft:i-1,ArrowRight:i+1,ArrowUp:i-1,ArrowDown:i+1,Home:0,End:cards.length-1}[e.key];
      if(!Number.isInteger(next))return;
      e.preventDefault();
      const card=cards[(next+cards.length)%cards.length];card.focus();card.click();
    };
    const action=el('div','action'),copy=el('div','copy'),selected=el('strong','selected'),detail=el('p','detail');
    const apply=button('apply',null,()=>{if(canApply())choose(preview.id)});
    const reason=el('p','reason');reason.setAttribute('role','status');
    copy.append(selected,detail);action.append(copy,apply,reason);
    const table=el('table','table'),thead=make('thead'),tbody=make('tbody'),row=make('tr');
    table.setAttribute('aria-label','三种上网方案对比');
    for(const name of ['方案对比',...plans.map(p=>p.title)]){
      const cell=make('th',null,name);cell.scope='col';row.append(cell);
    }
    thead.append(row);
    ['适合场景','订阅用量','好处','需要留意'].forEach((label,i)=>{
      const tr=make('tr'),h=make('th',null,label);h.scope='row';tr.append(h);
      for(const p of plans){
        const td=make('td');td.dataset.title=p.title;td.append(el('span','value',p.compare[i]));tr.append(td);
      }
      tbody.append(tr);
    });
    table.append(thead,tbody);
    const note=el('p','note','方案只影响交给星轨的连接。线路需自行添加，订阅用量以服务商统计为准。');
    const backup=button('smart',null,()=>{if(canReview())smart(backup)});
    const text=el('span','copy'),suggest=el('strong','suggest'),about=el('span','detail');
    const title=el('span','top'),tag=el('span','status');
    tag.setAttribute('role','status');tag.setAttribute('aria-atomic','true');
    backup.setAttribute('aria-haspopup','dialog');
    title.append(suggest,tag);text.append(title,about);
    backup.append(glyph('branches',20),text,glyph('chevron',15));
    wrap.append(head,group,action,backup,table,note);page.append(wrap);
    screen.replaceChildren(page);
    ui={page,current,cards,apply,selected,detail,reason,backup,suggest,about,tag};
  }
  const canApply=()=>state.allowed&&!state.busy&&!state.attempt&&preview.id!==state.mode;
  const canReview=()=>state.smart&&!state.guard&&(!state.busy||state.recovery==='active')&&!state.attempt;
  function paint(){
    const {mode,busy,reason,allowed,running,has,attempt,guard}=state;
    const chosen=plan(mode),pending=plan(attempt),same=mode===preview.id;
    ui.page.dataset.preview=preview.id;
    ui.cards.forEach((card,i)=>{
      card.setAttribute('aria-pressed',String(plans[i]===preview));
      card.setAttribute('aria-disabled',String(!!attempt));
    });
    set(ui.current,chosen?(running?'当前 · ':'已设置 · ')+chosen.title:has?'当前模式待确认':'尚未配置');
    set(ui.selected,'预览 · '+preview.title);
    set(ui.detail,preview.detail);
    set(ui.apply,pending?'正在应用'+pending.title:same?(running?'当前方案':'已设置'):'应用此方案');
    ui.apply.dataset.plan=preview.id;
    ui.apply.disabled=!canApply();
    ui.apply.setAttribute('aria-busy',String(!!attempt));
    const why=attempt?'':reason||(!allowed?(!has?'请先添加你自己的配置。':'暂时无法切换模式。'):busy?'请等待当前操作完成。':'');
    set(ui.reason,why);ui.reason.hidden=!why;
    const {recovery,review}=state;
    set(ui.suggest,recovery==='existing'?'备用线路':recovery?'断线时自动恢复':'搭配备用线路');
    ui.backup.dataset.tone=review?.tone||'quiet';
    ui.tag.hidden=!review?.tag;set(ui.tag,review?.tag||'');
    set(ui.about,review?.detail||(recovery?'查看备用线路，确认后才会开启。':'前往智能选线，另行选择并确认后才会开启。'));
    ui.backup.hidden=!state.smart||guard;
    ui.backup.disabled=!canReview();
  }
  function sync(snapshot){
    const key=JSON.stringify([snapshot.mode,snapshot.busy,snapshot.allowed,snapshot.reason,snapshot.has,snapshot.running,snapshot.smart,snapshot.recovery,snapshot.review,snapshot.attempt,snapshot.guard]);
    if(!ui||ui.page.parentNode!==screen){preview=plan(snapshot.mode)||plans[0];mount();signature=''}
    if(key===signature)return;
    state={...snapshot};signature=key;
    if(plan(state.attempt))preview=plan(state.attempt);
    paint();
  }
  function release(){ui=state=null;signature='';preview=plans[0]}
  return {sync,release};
};
