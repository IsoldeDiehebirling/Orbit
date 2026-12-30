'use strict';

// A read-only page of the local subscription rules. No conditions, query
// history or group names survive the dialog. The host owns the settings draft.
window.OrbitRouteBook=(()=>{
  const PAGE=64,MAX_QUERY=96;
  const filters=[['all','全部'],['groups','策略组'],['blocked','不兼容']];
  const paths={
    book:'M5 5h14M5 12h8m-8 7h8m5-11v12m-4-4 4 4 4-4',
    search:'M17 10a7 7 0 1 1-14 0 7 7 0 1 1 14 0Zm-2 5 6 6',
    close:'M6 6l12 12M6 18 18 6',left:'m15 6-6 6 6 6',right:'m9 6 6 6-6 6',
    group:'m12 3 10 5-10 5L2 8ZM2 12l10 5 10-5M2 16l10 5 10-5',
    go:'M5 12h14m-5-5 5 5-5 5',node:'M12 2v4m0 12v4M2 12h4m12 0h4M12 4a8 8 0 1 1 0 16 8 8 0 1 1 0-16M12 10a2 2 0 1 1 0 4 2 2 0 1 1 0-4',
    block:'M12 3a9 9 0 1 0 0 18 9 9 0 1 0 0-18M6 6l12 12',
    hidden:'M3 3l18 18M10 5.5Q16 3 22 12q-1 2-3 4m-3 2q-8 3-14-6 1-3 4-5m3 3a4 4 0 0 0 5 5',
    issue:'M12 3 2 21h20ZM12 9v5m0 3v.5',
    external:'M6 18 18 6M8 6h10v10'
  };
  function icon(id){
    const ns='http://www.w3.org/2000/svg';
    const svg=document.createElementNS(ns,'svg'),p=document.createElementNS(ns,'path');
    p.setAttribute('d',paths[id]);svg.setAttribute('viewBox','0 0 24 24');
    svg.setAttribute('aria-hidden','true');svg.append(p);return svg;
  }
  function el(tag,cls,...content){
    const item=document.createElement(tag);
    if(cls)item.className=cls;
    item.append(...content);return item;
  }
  const span=(cls,...content)=>el('span',cls,...content);
  const label=(node,value)=>{node.setAttribute('aria-label',value);return node};
  const integer=n=>Number.isSafeInteger(n)&&n>=0;
  const text=(value,max=320)=>typeof value==='string'?value.slice(0,max):'';
  function button(cls,title,doClick,...content){
    const node=el('button',cls,...content);
    node.type='button';
    if(title){node.title=title;label(node,title)}
    if(doClick)node.onclick=doClick;
    return node;
  }
  function input(cls,caption){
    const node=label(el('input',cls),caption);
    node.autocomplete='off';node.spellcheck=false;node.autocapitalize='off';
    return node;
  }
  function normalized(row,masked){
    if(!row||!integer(row.line)||row.line===0||!integer(row.sub))return null;
    const {line,sub}=row;
    const series=row.kind==='SUB-RULE'?'子规则':'规则集';
    const title='第 '+line+' 条'+(sub?' · '+series+'第 '+sub+' 项':'');
    // Unsupported rows deliberately have no usable condition or destination.
    if(row.issue)return {title,line,sub,kind:'不兼容',action:'不可用',
      condition:masked?'此规则不兼容。':text(row.issue)||'无法使用此规则。',type:'issue'};
    const kind=text(row.kind,64),action=text(row.action,160);
    if(!kind||!action||action!==row.action)return null;
    const type=row.group===true?'group':action==='DIRECT'?'go':/^REJECT(?:-DROP)?$/.test(action)?'block':'node';
    const condition=kind==='MATCH'?'其余所有请求':masked?'条件已隐藏':text(row.condition,4096)||'—';
    return {title,line,sub,kind,action,condition,type,noResolve:row.noResolve===true};
  }
  function attach(client){
    let v=null,u=null;
    const dialog=el('dialog');
    dialog.id='routeBookDialog';
    dialog.setAttribute('aria-labelledby','rbTitle');
    (document.getElementById('shell')||document.body).append(dialog);
    const masked=()=>client.private===true||client.state?.private===true;
    const visible=()=>client.visible!==false&&!document.hidden&&!client.state?.parallel&&!client.state?.libraryClosed;
    function valid(){
      if(!v||!visible()||v.epoch!==client.state?.epoch||v.page!==client.page||
        (client.id!=null&&v.id!==client.id)||
        (v.overlay&&(!client.dialog?.open||client.panel!==v.panel)))return false;
      const profile=client.profile,profiles=client.state?.profiles;
      if(profile&&(v.id!==profile.id||v.revision!==profile.revision))return false;
      return !Array.isArray(profiles)||profiles.some(p=>p.id===v.id&&p.revision===v.revision);
    }
    function cancel(){
      clearTimeout(v.debounce);clearTimeout(v.timeout);
      v.debounce=v.timeout=v.ticket=0;
    }
    function dismiss(){
      if(!v)return;
      cancel();v.events.abort();v.sizer.disconnect();
      u.search.value=u.jump.value='';
      v=u=null;
      if(dialog.open)dialog.close();
      dialog.replaceChildren();
      dialog.removeAttribute('data-private');
    }
    function sync(){
      if(!v)return;
      if(!dialog.open||!valid()){dismiss();return}
      if(masked()!==v.masked){
        privacy();request(0);
      }
    }
    function privacy(){
      v.masked=masked();v.composing=false;v.query=u.search.value='';
      dialog.toggleAttribute('data-private',v.masked);
      u.search.disabled=v.masked;u.clear.hidden=true;
      u.search.placeholder=v.masked?'隐私模式已隐藏条件，搜索已停用':'搜索条件、出口或 #序号';
      label(u.search,u.search.placeholder);
      u.searchIcon.replaceChildren(icon(v.masked?'hidden':'search'));
    }
    function open(profile){
      dismiss();
      if(!profile?.id||!integer(profile.revision)||!visible())return false;
      v={id:profile.id,revision:profile.revision,epoch:client.state?.epoch,page:client.page,
        overlay:!!client.dialog?.open,panel:client.panel,filter:'all',ticket:0,rows:[],events:new AbortController()};
      if(!valid()){v=null;return false}
      build(text(profile.name,160));privacy();
      v.sizer=new ResizeObserver(fitRows);
      v.sizer.observe(u.list);
      const opts={signal:v.events.signal};
      window.addEventListener('blur',dismiss,opts);
      window.addEventListener('pagehide',dismiss,opts);
      document.addEventListener('visibilitychange',sync,opts);
      if(v.overlay)client.dialog.addEventListener('close',sync,opts);
      dialog.addEventListener('close',()=>{if(!dialog.open)dismiss()},opts);
      dialog.addEventListener('cancel',e=>{e.preventDefault();if(!v.composing)dismiss()},opts);
      dialog.addEventListener('keydown',key,opts);
      dialog.showModal();
      const target=v.masked||matchMedia('(pointer: coarse)').matches?u.filters.firstElementChild:u.search;
      target.focus({preventScroll:true});
      request(0);return true;
    }
    function build(name){
      u={};
      const title=el('h2','','分流清单');title.id='rbTitle';
      const profile=el('bdi','rb-profile rb-clip',name);profile.title=name;
      const close=button('rb-icon rb-close','关闭分流清单',dismiss,icon('close'));
      const head=el('header','rb-head',span('rb-logo',icon('book')),title,profile,span('rb-readonly','只读'),close);
      u.search=input('rb-query','搜索匹配条件或出口');
      u.search.type='search';u.search.maxLength=MAX_QUERY;
      u.search.setAttribute('aria-keyshortcuts','Control+f');
      u.search.oncompositionstart=e=>{if(e.target===u?.search&&!v.masked){v.composing=true;cancel()}};
      u.search.oncompositionend=e=>{if(e.target===u?.search){v.composing=false;search()}};
      u.search.oninput=e=>{if(e.target===u?.search&&!v.composing&&!e.isComposing)search()};
      u.clear=button('rb-icon rb-clear','清空搜索',()=>reset(false),icon('close'));
      u.searchIcon=span('rb-search-icon');
      const field=el('div','rb-field',u.searchIcon,u.search,u.clear,el('kbd','','Ctrl F'));
      u.filters=label(el('div','rb-filters'),'筛选规则');
      u.filters.setAttribute('role','group');
      for(const [value,caption] of filters){
        const b=button('rb-filter','',()=>filter(value),caption);
        b.dataset.filter=value;u.filters.append(b);
      }
      markFilters();
      const tools=el('div','rb-tools',field,u.filters);
      const numbers=span('rb-order','序号');
      numbers.title='主规则序号，点号后为规则集或子规则展开后的序号';
      const cols=el('div','rb-columns',numbers,span('rb-col-kind','规则类型'),span('','匹配条件'),span('','出口'));
      cols.setAttribute('aria-hidden','true');
      u.list=label(el('div','rb-list'),'订阅规则，按匹配顺序排列');
      u.list.setAttribute('role','list');u.list.tabIndex=-1;
      u.list.onclick=event=>{
        const item=event.target.closest('.rb-row');
        if(!item||!v)return;
        const index=Number(item.dataset.index);
        if(event.target.closest('.rb-group'))return visit(index);
        choose(index,true);
      };
      u.list.onfocusin=event=>{
        const item=event.target.closest('.rb-row');
        if(item)choose(Number(item.dataset.index),false);
      };
      u.detail=label(el('section','rb-detail'),'所选规则详情');
      u.message=el('div','rb-message');
      const content=el('div','rb-content',cols,u.list,u.message);
      u.count=span('rb-count rb-clip');u.count.setAttribute('role','status');
      u.prev=button('rb-icon rb-prev','上一页',()=>step(-1),icon('left'));
      u.next=button('rb-icon rb-next','下一页',()=>step(1),icon('right'));
      u.jump=input('rb-jump','跳转到页，输入页码后按回车');
      u.jump.maxLength=10;u.jump.inputMode='numeric';u.jump.setAttribute('aria-keyshortcuts','Control+g');
      u.jump.onfocus=()=>u.jump.select();
      u.jump.onblur=()=>{if(v)u.jump.value=String(v.pages?v.index+1:0)};
      u.pages=span('rb-pages');
      const pager=el('div','rb-pager',u.prev,u.jump,u.pages,u.next);
      const foot=el('footer','rb-foot',u.count,span('rb-help','↑ ↓ 选中规则　PgUp / PgDn 翻页'),pager);
      dialog.replaceChildren(head,tools,content,u.detail,foot);
    }
    function markFilters(){
      for(const b of u.filters.children){
        const on=b.dataset.filter===v.filter;
        b.setAttribute('aria-pressed',String(on));b.tabIndex=on?0:-1;
      }
    }
    function filter(value){
      if(v.filter===value||v.composing)return;
      v.filter=value;markFilters();request(0);
    }
    function reset(all){
      v.composing=false;u.search.value='';u.clear.hidden=true;
      if(all){v.filter='all';markFilters()}
      (v.masked?u.filters.firstElementChild:u.search).focus({preventScroll:true});
      request(0);
    }
    function search(){
      if(!v||v.masked||masked()){if(u)u.search.value='';sync();return}
      u.clear.hidden=!u.search.value;
      cancel();
      if(!u.search.value.trim()){request(0);return}
      clearPage('正在筛选…');
      v.debounce=setTimeout(()=>request(0),180);
    }
    function clearPage(status){
      v.rows=[];v.chosen=-1;v.pages=v.index=0;
      u.list.replaceChildren();u.list.setAttribute('aria-busy','true');
      u.message.hidden=false;u.message.replaceChildren(span('rb-status',status));
      u.detail.replaceChildren();u.detail.hidden=true;
      u.count.textContent=status;u.count.title='';
      u.jump.value='';u.pages.textContent='/ —';
      u.next.disabled=u.prev.disabled=u.jump.disabled=true;
    }
    function request(offset,focus=''){
      if(!valid()){dismiss();return}
      if(masked()!==v.masked){privacy();offset=0}
      cancel();
      v.offset=offset;v.focus=focus;
      if(focus)u.list.focus({preventScroll:true});
      v.query=v.masked?'':u.search.value.trim().slice(0,MAX_QUERY).replace(/[\ud800-\udbff]$/,'');
      clearPage('正在读取清单…');
      const requestId=v.ticket=++client.serial;
      v.timeout=setTimeout(()=>{if(v?.ticket===requestId)fail('读取超时，请重试。')},12000);
      try{
        client.send('routeBook',{id:v.id,revision:v.revision,requestId,query:v.query,filter:v.filter,offset,limit:PAGE,privacy:v.masked});
      }catch{if(v?.ticket===requestId)fail('暂时无法读取清单。')}
    }
    function fail(reason){
      cancel();u.list.setAttribute('aria-busy','false');
      u.message.replaceChildren(icon('issue'),el('p','',reason),button('rb-link','',()=>request(v.offset),'重新读取'));
      u.count.textContent='读取失败';
    }
    function receive(m){
      if(m?.type!=='routeBook')return false;
      sync();
      if(!v?.ticket||v.ticket!==m.requestId||m.id!==v.id||m.revision!==v.revision)return true;
      cancel();
      if(m.error){fail(v.masked?'暂时无法读取清单。':text(m.error)||'暂时无法读取清单。');return true}
      const p=m.page;
      if(!p||!integer(p.count)||!integer(p.total)||p.total<p.count||p.offset!==v.offset||
        !Array.isArray(p.rows)||p.rows.length!==Math.min(PAGE,p.count-v.offset)){
        fail('清单已变化，请重新读取。');return true;
      }
      const rows=p.rows.map(row=>normalized(row,v.masked));
      if(rows.some(r=>!r)){fail('无法识别这些规则，请重新读取。');return true}
      v.rows=rows;v.pages=Math.ceil(p.count/PAGE);v.index=Math.floor(v.offset/PAGE);
      render(p.count,p.total);
      return true;
    }
    function render(count,total){
      u.list.setAttribute('aria-busy','false');
      const filtered=v.filter!=='all'||v.query;
      const stats=filtered?count+' 条符合 · 共 '+total+' 条':total+' 条订阅规则';
      u.count.textContent=u.count.title=stats;
      u.prev.disabled=v.index===0;u.next.disabled=v.index+1>=v.pages;
      u.jump.value=String(v.pages?v.index+1:0);u.jump.disabled=v.pages<2;
      u.pages.textContent='/ '+v.pages+' 页';
      if(!count){
        const note=!total?'这份配置没有订阅规则':v.filter==='blocked'&&!v.query?'未发现不兼容的规则':'没有符合条件的规则';
        u.message.replaceChildren(icon('search'),el('p','',note));
        if(filtered)u.message.append(button('rb-link','',()=>reset(true),'显示全部规则'));
        return;
      }
      u.message.hidden=true;u.message.replaceChildren();u.detail.hidden=false;
      u.list.replaceChildren(...v.rows.map(rowElement));u.list.scrollTop=0;
      const focus=v.focus;v.focus='';
      choose(focus==='last'?v.rows.length-1:0,!!focus&&document.activeElement===u.list);
      fitRows();
    }
    function fitRows(){
      const list=u?.list,first=list?.firstElementChild;
      if(!first||!list.clientHeight)return;
      list.style.removeProperty('--rb-fit');
      const height=list.clientHeight,nominal=first.getBoundingClientRect().height;
      const count=Math.max(1,Math.round(height/nominal));
      list.style.setProperty('--rb-fit',height/count+'px');
      const focused=document.activeElement?.closest('.rb-row');
      if(focused&&list.contains(focused))focused.scrollIntoView({block:'nearest',inline:'nearest'});
    }
    function rowElement(r,i){
      const order=span('rb-order rb-clip',String(r.line));
      if(r.sub)order.append(span('rb-sub','.'+r.sub));
      const kind=span('rb-kind rb-clip',r.kind),condition=el('bdi','rb-condition rb-clip',r.condition);
      const main=button('rb-main','',null,order,kind,condition);
      main.title=r.title+' · '+r.kind+'\n'+r.condition;
      label(main,r.title+'，'+r.kind+'，'+r.condition+(r.type==='issue'?'':'，出口 '+r.action));
      main.setAttribute('aria-pressed','false');main.tabIndex=-1;
      const name=el('bdi','rb-clip',r.action);
      const link=r.type==='group'&&!v.masked;
      const action=link?button('rb-action rb-group','查看策略组 · '+r.action,null,icon('group'),name,icon('external')):
        span('rb-action',icon(r.type),name);
      if(link)action.tabIndex=-1;else action.title=r.action;
      const row=el('div','rb-row',main,action);
      row.setAttribute('role','listitem');
      row.dataset.index=i;row.dataset.type=r.type;
      return row;
    }
    function choose(index,focus){
      const r=v?.rows[index];if(!r)return;
      const row=u.list.children[index],main=row.firstElementChild;
      if(index!==v.chosen){
        v.chosen=index;
        for(let i=0;i<v.rows.length;i++){
          const item=u.list.children[i],on=i===index;
          item.toggleAttribute('data-related',!on&&v.rows[i].line===r.line);
          item.toggleAttribute('data-selected',on);
          item.firstElementChild.setAttribute('aria-pressed',String(on));
          item.firstElementChild.tabIndex=on?0:-1;
          if(item.lastElementChild.matches('button'))item.lastElementChild.tabIndex=on?0:-1;
        }
        const heading=el('div','rb-detail-title',span('rb-clip',r.title),span('rb-kind rb-clip',r.kind));
        if(r.type==='group'&&!v.masked)heading.append(button('rb-link rb-visit','',()=>visit(index),'查看策略组',icon('external')));
        const values=el('div','rb-values',el('bdi','',r.condition));
        if(r.noResolve)values.append(span('rb-no-resolve','不解析域名'));
        if(r.type!=='issue')values.append(icon('go'),el('bdi','rb-target',r.action));
        if(r.type==='group'&&v.masked)values.append(span('rb-private-note','退出隐私模式后可查看策略组'));
        values.tabIndex=0;
        u.detail.dataset.type=r.type;
        u.detail.replaceChildren(heading,values);
      }
      if(focus){
        main.focus({preventScroll:true});
        row.scrollIntoView({block:'nearest',inline:'nearest'});
      }
    }
    function visit(index){
      if(!valid()){dismiss();return}
      if(masked()!==v.masked){sync();return}
      const r=v.rows[index];
      if(v.masked||r?.type!=='group'||typeof client.routeGroup!=='function')return;
      dismiss();
      client.routeGroup(r.action);
    }
    function step(delta){
      const index=v.index+delta;
      if(index>=0&&index<v.pages)request(index*PAGE,'first');
    }
    function key(e){
      e.stopPropagation();
      if(!v||e.defaultPrevented)return;
      const t=e.target,k=e.key;
      if(e.isComposing||v.composing||e.keyCode===229){if(k==='Escape')e.preventDefault();return}
      if(k==='F5'||k==='F11'||e.ctrlKey&&e.code==='KeyM'){e.preventDefault();return}
      if(k==='Escape'){
        e.preventDefault();
        if(t===u.search&&t.value)reset(false);
        else if(t===u.jump&&t.value!==String(v.index+1)){t.value=String(v.index+1);t.select()}
        else dismiss();
        return;
      }
      if(e.altKey||e.metaKey)return;
      if(e.ctrlKey){
        if(e.code==='KeyF'||e.code==='KeyG'){
          e.preventDefault();
          const field=e.code==='KeyF'?u.search:u.jump;
          if(!field.disabled){field.focus();field.select()}
        }else if(t.closest('.rb-row')&&(k==='Home'||k==='End')){
          e.preventDefault();request(k==='Home'?0:(v.pages-1)*PAGE,k==='Home'?'first':'last');
        }
        return;
      }
      if(t===u.jump){
        if(k==='Enter'){
          e.preventDefault();
          const raw=t.value.normalize('NFKC').trim(),page=/^\d+$/.test(raw)?Number(raw):0;
          if(!page||page>v.pages){t.value=String(v.index+1);t.select();return}
          request((page-1)*PAGE,'first');
        }
        return;
      }
      if(t===u.search){
        if(k==='ArrowDown'||k==='Enter'){
          e.preventDefault();
          if(v.debounce||t.value.trim()!==v.query)request(0,'first');
          else if(v.ticket)v.focus='first';
          else choose(v.chosen,true);
        }
        return;
      }
      if(t.classList.contains('rb-filter')&&['ArrowLeft','ArrowRight','Home','End'].includes(k)){
        e.preventDefault();
        const i=filters.findIndex(([id])=>id===v.filter),n=filters.length;
        const next=k==='Home'?0:k==='End'?n-1:(i+(k==='ArrowLeft'?-1:1)+n)%n;
        u.filters.children[next].focus();filter(filters[next][0]);return;
      }
      if(!t.closest('.rb-row'))return;
      const row=u.list.children[v.chosen];
      if(k==='PageDown'||k==='PageUp'){e.preventDefault();step(k==='PageDown'?1:-1);return}
      if(k==='ArrowRight'||k==='ArrowLeft'){
        e.preventDefault();
        (k==='ArrowRight'?row.querySelector('.rb-group'):row.firstElementChild)?.focus();return;
      }
      const last=v.rows.length-1;
      const next={ArrowDown:v.chosen+1,ArrowUp:v.chosen-1,Home:0,End:last};
      if(!Object.hasOwn(next,k))return;
      e.preventDefault();
      if(next[k]<0&&v.index>0)request((v.index-1)*PAGE,'last');
      else if(next[k]>last&&v.index+1<v.pages)step(1);
      else choose(Math.max(0,Math.min(last,next[k])),true);
    }
    return {open,receive,sync,dismiss};
  }
  return {attach};
})();
