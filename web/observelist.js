'use strict';

// Only the current observer owns these display rows. No controller, history,
// persistent preferences or global keyboard handlers are needed here.
const OrbitObserveList=(()=>{
  const make=(tag,cls,...content)=>{
    const el=document.createElement(tag);
    el.className=cls;
    el.append(...content);
    return el;
  };
  const button=(cls,...content)=>{
    const node=make('button',cls,...content);
    node.type='button';
    return node;
  };
  const icon=name=>{
    const ns='http://www.w3.org/2000/svg',svg=document.createElementNS(ns,'svg'),use=document.createElementNS(ns,'use');
    if(name==='clear-filter'){
      const path=document.createElementNS(ns,'path');
      svg.setAttribute('viewBox','0 0 24 24');
      path.setAttribute('d','M3 4h18l-7 8v2m-4-2L3 4m7 8v8l2-1m4-4 6 6m0-6-6 6');
      svg.append(path);
    }else{
      use.setAttribute('href','#ic-'+name);
      svg.append(use);
    }
    svg.setAttribute('aria-hidden','true');
    return svg;
  };
  const put=(node,s)=>{if(node.textContent!==s)node.textContent=s};
  const compact=s=>s.normalize('NFKC').toLowerCase().replace(/[\s._·|/\\–—-]+/gu,'');
  const region=code=>typeof code==='string'&&/^[a-z]{2}$/i.test(code)?code.toUpperCase():'ZZ';
  const label=row=>row.place||(row.conflict?'地区有冲突':'地区未知');
  // Fold only search keys. Names which differ by spaces or full-width
  // characters can legitimately refer to different targets.
  function searchable(row){
    const name=compact(row.name),area=compact(label(row)),code=row.code.toLowerCase();
    const digits=name.match(/[0-9]+/g)||[];
    const numbers=new Set(digits.flatMap(n=>[n,n.replace(/^0+(?=\d)/,'')]));
    return [name,area,code,code==='zz'?'未定位':'',...Array.from(numbers).flatMap(n=>[code+n,area+n])];
  }
  // Never interpret a server's display name as markup. Map the folded match
  // back to whole original graphemes, including full-width digits, combining
  // accents and joined emoji. This runs only for the few rows in the viewport.
  let segmenter;
  function paintMatch(el,value,query){
    const folded=query&&compact(value),start=query?folded.indexOf(query):-1;
    if(start<0){
      if(el.firstElementChild||el.textContent!==value)el.textContent=value;
      return;
    }
    let a=start,b=start+query.length;
    if(folded.length!==value.length||/[^\x00-\x7f]/.test(value)){
      let offset=0;
      if(!segmenter)segmenter=new Intl.Segmenter('zh-CN',{granularity:'grapheme'});
      for(const {index,segment} of segmenter.segment(value)){
        const next=offset+compact(segment).length;
        if(offset<=start&&next>start)a=index;
        if(next>=start+query.length){b=index+segment.length;break}
        offset=next;
      }
    }
    el.replaceChildren(value.slice(0,a),make('mark','obl-match',value.slice(a,b)),value.slice(b));
  }
  function paintName(view,row,detail,q){
    if(view.search===q&&view.detail===detail&&view.region===row.code)return;
    view.search=q;view.detail=detail;view.region=row.code;
    const code=row.code==='ZZ'?'?':row.code;
    let token=q,area='',country='';
    if(q&&!row.keys[0].includes(q)){
      // HK7, 香港７ and HK07 can all select a row named 香港 07.
      const tail=q.match(/[0-9]+$/)?.[0]||'';
      const head=q.slice(0,q.length-tail.length);
      if(head&&row.keys[2].includes(head))country=head;
      else if(head&&row.keys[1].includes(head))area=head;
      else if(head&&row.keys[3].includes(head))area=row.keys[1];
      token=tail;
    }
    paintMatch(view.title,row.name,token);
    paintMatch(view.area,detail,area);
    paintMatch(view.code,code,country);
  }
  const setFlag=(el,key,on)=>{if(el.hasAttribute(key)!==!!on)el.toggleAttribute(key,!!on)};
  const stop=e=>{e.preventDefault();e.stopPropagation()};
  const idle=()=>{};
  return class OrbitObserveList{
    constructor({root,onInspect=idle,onLeave=idle,onPin=idle,onReset=idle,stars,onStars=idle,onFilter=idle}){
      this.events={onInspect,onLeave,onPin,onReset,onStars,onFilter};
      this.stars=stars||new Set();
      this.localStars=!stars;
      this.starred=false;
      this.area=this.regionGlow='';
      this.panel=make('section','obl-panel');
      this.panel.setAttribute('aria-label','节点对照');
      this.query=make('input','obl-query');
      this.query.placeholder='搜索名称或地区';
      this.query.setAttribute('aria-label','搜索节点名称或地区');
      this.query.autocomplete='off';
      this.query.spellcheck=false;
      this.query.enterKeyHint='search';
      this.clear=button('obl-clear',icon('close'));
      this.clear.setAttribute('aria-label','清除搜索');
      this.slash=make('kbd','obl-key','/');
      const field=make('div','obl-field',icon('search'),this.query,this.slash,this.clear);
      this.select=make('select','obl-region',new Option('全部地区',''));
      this.select.setAttribute('aria-label','按地区筛选节点');
      const area=make('label','obl-area',this.select,icon('right'));
      this.count=make('span','obl-count');
      this.count.setAttribute('role','status');
      this.starCount=make('span','obl-star-count');
      this.only=button('obl-stars',icon('star'),this.starCount);
      this.only.setAttribute('aria-label','仅显示本次监控的星标节点');
      this.clearFilters=button('obl-clear-filters',icon('clear-filter'),make('span','','清除筛选'));
      this.clearFilters.title='清除全部筛选';
      this.clearFilters.setAttribute('aria-label',this.clearFilters.title);
      this.locate=button('obl-locate',icon('target'),make('span','','当前'));
      this.locate.setAttribute('aria-label','定位当前节点');
      this.reset=button('obl-reset',icon('close'),make('span','','取消锁定'));
      this.reset.title='取消锁定对照';
      this.reset.setAttribute('aria-label',this.reset.title);
      this.hint=make('span','obl-tip','点选锁定对照');
      this.info=make('div','obl-info',this.only,this.count,this.locate,this.clearFilters,this.hint,this.reset);
      this.items=make('div','obl-items');
      this.blank=make('p','obl-none');
      this.all=button('obl-all','清除筛选');
      this.empty=make('div','obl-empty',this.blank,this.all);
      this.list=make('div','obl-scroll',this.items,this.empty);
      this.list.setAttribute('role','group');
      this.list.setAttribute('aria-label','只读节点，按上下键预览，回车锁定对照，S 切换本次星标');
      this.tip=make('bdi','obl-full-name');
      this.tip.setAttribute('aria-hidden','true');
      this.tip.hidden=true;
      this.panel.append(make('div','obl-tools',field,area),this.info,this.list,this.tip);
      root.append(this.panel);
      this.rows=new Map();
      this.rendered=new Map();
      this.index=new Map();
      this.visible=[];
      this.status={};
      this.rowHeight=54;
      this.abort=new AbortController();
      this.bind();
      this.sync([],{});
      this.size=new ResizeObserver(()=>this.resize());
      this.size.observe(this.list);
      this.resize();
    }
    bind(){
      const on=(el,type,fn)=>el.addEventListener(type,fn,{signal:this.abort.signal});
      const start=()=>{this.composing=true};
      const input=e=>{
        if(e.isComposing||this.composing)return;
        if(this.term!==this.query.value)this.apply();
      };
      on(this.query,'compositionstart',start);
      on(this.query,'compositionend',()=>{this.composing=false;input({})});
      on(this.query,'input',input);
      on(this.clear,'click',()=>this.clearSearch());
      on(this.select,'change',()=>this.apply());
      const clearAll=()=>{this.filter('');this.focus()};
      on(this.all,'click',clearAll);
      on(this.clearFilters,'click',clearAll);
      on(this.only,'click',()=>{
        this.starred=!this.starred;
        this.apply();
      });
      on(this.locate,'click',()=>{
        const name=this.status.active;
        if(!this.rows.has(name))return;
        this.leave();
        this.reveal(name,true);
      });
      on(this.reset,'click',()=>{
        const pinned=this.status.pin;
        if(!pinned)return;
        // Unlocking a hidden comparison must not clear a newer filter.
        const y=this.index.get(pinned)*this.rowHeight-this.list.scrollTop;
        if(y>=-1&&y+this.rowHeight<=this.list.clientHeight+1)this.reveal(pinned,true);
        else this.focus();
        this.events.onReset();
      });
      on(this.panel,'keydown',e=>this.key(e));
      on(this.list,'focusin',e=>{
        const row=this.row(e.target);
        if(!row||this.silent)return;
        this.tab(row.name);
        if(!this.press&&row.el.matches(':focus-visible')){
          this.inspect(row.name,'focus');this.showName(row);
        }
      });
      on(this.list,'focusout',e=>{
        this.hideName();
        if(!this.silent&&this.source==='focus'&&!this.row(e.relatedTarget))this.leave();
      });
      on(this.list,'pointermove',e=>{
        if(e.pointerType==='touch'||e.buttons)return;
        if(e.clientX===this.x&&e.clientY===this.y)return;
        this.x=e.clientX;this.y=e.clientY;
        const row=this.row(e.target);
        if(row&&!e.target.closest('.obl-star')){
          this.inspect(row.name,'hover');this.showName(row);
        }else{
          this.hideName();
          if(this.source==='hover')this.leave();
        }
      });
      on(this.list,'pointerleave',e=>{
        // A touch dispatches pointerleave between pointerup and click.
        this.x=this.y=undefined;
        this.hideName();
        if(e.buttons&&e.pointerType==='mouse')this.press=null;
        if(this.source==='hover')this.leave();
      });
      on(this.list,'pointerdown',e=>{
        const row=this.row(e.target);
        if(!row||e.button!==0||e.isPrimary===false)return;
        this.hideName();
        this.press={row,star:!!e.target.closest('.obl-star'),id:e.pointerId,x:e.clientX,y:e.clientY,scroll:this.list.scrollTop,role:this.role(row.name)};
      });
      on(this.list,'pointercancel',()=>{this.press=null});
      on(this.list,'contextmenu',()=>{this.press=null});
      on(this.list,'click',e=>{
        const row=this.row(e.target),press=this.press;
        this.press=null;
        if(!row)return;
        // A release after scrolling, replacing a row or touching a different
        // target must never pin whatever now happens to occupy that slot.
        const star=!!e.target.closest('.obl-star');
        if(e.detail>0&&(!press||press.row!==row||star!==press.star||
            (e.pointerId>0&&e.pointerId!==press.id)||
            Math.abs(this.list.scrollTop-press.scroll)>2||
            Math.hypot(e.clientX-press.x,e.clientY-press.y)>9))return;
        if(star)this.toggleStar(row);
        else this.toggle(row.name);
      });
      on(this.list,'scroll',()=>{
        this.hideName();
        if(this.source==='hover'&&!this.silent)this.leave();
        if(!this.frame)this.frame=requestAnimationFrame(()=>{this.frame=0;this.paint()});
      });
    }
    row(target){
      const el=target?.closest?.('.obl-node,.obl-star');
      if(!el)return;
      const view=this.rendered.get(el.dataset.name);
      if((view?.el===el||view?.star===el)&&this.index.has(view.name))return view;
    }
    hideName(){
      if(!this.detailRow)return;
      clearTimeout(this.detailTimer);
      if(!this.tip.hidden){
        this.tip.hidden=true;
        this.tip.textContent='';
        this.detailRow.el.title=this.detailRow.hint;
      }
      this.detailRow=null;
    }
    showName(view){
      if(view===this.detailRow)return;
      this.hideName();
      this.detailRow=view;
      // A normal scan stays layout-free. Only measure a deliberate stop.
      this.detailTimer=setTimeout(()=>{
        const {title,el}=view;
        if(!this.panel||this.detailRow!==view||!el.isConnected||!title.clientWidth||
            title.scrollWidth<=title.clientWidth+1||!this.index.has(view.name))return;
        const panel=this.panel.getBoundingClientRect(),box=el.getBoundingClientRect();
        const above=box.top-panel.top,below=panel.bottom-box.bottom;
        const top=above>below;
        this.tip.textContent=view.name;
        this.tip.style.top=top?'auto':box.bottom-panel.top+2+'px';
        this.tip.style.bottom=top?panel.bottom-box.top+2+'px':'auto';
        this.tip.style.maxHeight=Math.max(0,Math.max(above,below)-4)+'px';
        el.removeAttribute('title');
        this.tip.hidden=false;
        if(this.tip.scrollHeight>this.tip.clientHeight+1){
          // A very long unbroken name can require both sides of the row.
          this.tip.style.maxHeight=Math.max(0,panel.height-8)+'px';
          this.tip.style.top=top?'4px':'auto';this.tip.style.bottom=top?'auto':'4px';
          if(this.tip.scrollHeight>this.tip.clientHeight+1)this.hideName();
        }
      },380);
    }
    inspect(name,source){
      if(this.inspected===name&&this.source===source)return;
      this.inspected=name;this.source=source;
      this.events.onInspect(name,source);
    }
    leave(){
      if(!this.source)return;
      this.inspected=this.source='';
      this.events.onLeave();
    }
    role(name){
      return JSON.stringify([this.rows.get(name)?.code,this.status.active===name,this.status.pin===name,this.stars.has(name)]);
    }
    toggle(name){
      if(this.status.pin===name)this.events.onReset();
      else this.events.onPin(name);
    }
    toggleStar(view){
      this.hideName();
      const {name,star}=view,added=!this.stars.has(name);
      if(!this.index.has(name))return;
      if(added)this.stars.add(name);
      else this.stars.delete(name);
      if(this.starred&&!added){
        const i=this.index.get(name),fromStar=document.activeElement===star;
        const next=this.visible[i+1]||this.visible[i-1];
        this.apply(this.bookmark());
        if(next){
          this.jump(next.name,true);
          if(fromStar)this.rendered.get(next.name)?.star.focus({preventScroll:true});
        }else this.only.focus({preventScroll:true});
      }else{
        this.highlight(view);this.header();
        if(typeof OrbitMotion!=='undefined')OrbitMotion.star(star.firstElementChild,added);
      }
      this.events.onStars();
    }
    key(e){
      if(e.isComposing||e.keyCode===229||this.composing){if(e.key==='Escape')e.stopPropagation();return}
      if(e.defaultPrevented||e.ctrlKey||e.metaKey||e.altKey)return;
      if(e.key==='Escape'){
        if(this.query.value){stop(e);this.clearSearch()}
        else if(this.select.value){stop(e);this.select.value='';this.apply()}
        else if(this.starred){stop(e);this.starred=false;this.apply()}
        return;
      }
      if(e.key==='/'&&e.target!==this.query){stop(e);this.focus();return}
      const current=this.row(e.target);
      if(!current&&e.target!==this.query)return;
      this.press=null;
      if(current&&(e.key==='s'||e.key==='S'||(e.target===current.star&&['Enter',' '].includes(e.key)))){
        stop(e);
        if(!e.repeat)this.toggleStar(current);
        return;
      }
      if(current&&(e.key==='ArrowLeft'||e.key==='ArrowRight')){
        stop(e);
        (e.key==='ArrowRight'?current.star:current.el).focus({preventScroll:true});
        return;
      }
      if(current&&['Enter',' '].includes(e.key)){
        stop(e);
        if(!e.repeat)this.toggle(current.name);
        return;
      }
      const last=this.visible.length-1;
      if(last<0)return;
      let next=current?this.index.get(current.name):null;
      if(!current){
        if(e.key==='ArrowDown'||e.key==='Enter')next=0;
        else if(e.key==='ArrowUp')next=last;
        else return;
      }else{
        const page=Math.max(1,Math.round(this.list.clientHeight/this.rowHeight)-1);
        switch(e.key){
          case 'ArrowUp':next--;break;
          case 'ArrowDown':next++;break;
          case 'PageUp':next-=page;break;
          case 'PageDown':next+=page;break;
          case 'Home':next=0;break;
          case 'End':next=last;break;
          default:return;
        }
      }
      stop(e);
      const name=this.visible[Math.max(0,Math.min(next,last))].name;
      const stars=current&&e.target===current.star;
      this.jump(name,!stars);
      const row=this.rendered.get(name);
      if(stars){
        this.leave();row?.star.focus({preventScroll:true});
      }else{
        this.inspect(name,'focus');
        if(row)this.showName(row);
      }
    }
    clearSearch(){
      this.query.value='';
      this.apply();
      this.focus();
    }
    focus(){
      this.query.focus({preventScroll:true});
      this.query.select();
    }
    filter(code){
      if(!this.panel)return;
      const requested=code?region(code):'';
      this.query.value='';this.composing=false;this.starred=false;
      this.select.value=requested;
      if(requested&&this.select.selectedIndex<0){
        this.select.add(new Option(requested==='ZZ'?'未定位':requested,requested));
        this.select.value=requested;
        this.areaKey=null;
      }
      this.apply();
    }
    highlightRegion(code){
      const next=code?region(code):'';
      if(!this.panel||next===this.regionGlow)return;
      this.regionGlow=next;
      for(const v of this.rendered.values())setFlag(v.el,'data-glow',v.region===next);
    }
    // Keep only enough data to recreate this view, never parked DOM nodes.
    bookmark(){
      const top=this.list.scrollTop,i=Math.floor((top+.5)/this.rowHeight);
      return {query:this.term||'',area:this.select.value,starred:this.starred,anchor:this.visible[i]?.name||'',
        offset:i*this.rowHeight-top,top};
    }
    restore(position){
      if(!position||!this.panel)return;
      this.query.value=position.query;
      this.starred=!!position.starred;
      this.select.value=position.area;
      if(this.select.selectedIndex<0)this.select.value='';
      this.apply(position);
    }
    // In the common case only the metrics and current selection changed.
    // Confirm the entire order and all searchable fields before reusing
    // filtered rows. Never carry a search result into a different group.
    metrics(rows,state){
      if(!Array.isArray(rows)||!rows.length||rows.length!==this.rows.size)return false;
      let i=0;
      for(const r of this.rows.values()){
        const incoming=rows[i++];
        if(!incoming||incoming.name!==r.name||region(incoming.code)!==r.code||
            incoming.place!==r.place||incoming.source!==r.source||incoming.conflict!==r.conflict)return false;
      }
      i=0;
      this.status=state;
      for(const r of this.rows.values()){
        const incoming=rows[i++];
        if(r.at===incoming.at&&r.ms===incoming.ms&&r.time===incoming.time)continue;
        r.ms=incoming.ms;r.time=incoming.time;r.at=incoming.at;
        const view=this.rendered.get(r.name);
        if(view){view.item=null;this.update(view,r,this.index.get(r.name))}
      }
      this.mark(state);
      return true;
    }
    // Rebuild just the search index on snapshot updates. Preserve the row
    // under keyboard focus, or the top row and its fractional scroll offset.
    sync(rows,state={}){
      if(!this.panel||this.metrics(rows,state))return;
      const focus=this.row(document.activeElement)?.name;
      const top=this.list.scrollTop;
      const onScreen=name=>{
        const y=this.index.get(name)*this.rowHeight;
        return y>=top-1&&y+this.rowHeight<=top+this.list.clientHeight+1;
      };
      const anchor=onScreen(focus)?focus:onScreen(this.inspected)?this.inspected:this.visible[Math.floor((top+.5)/this.rowHeight)]?.name;
      const offset=anchor?this.index.get(anchor)*this.rowHeight-top:0;
      const before=this.rows,byName=new Map(),areas=new Map();
      for(const row of rows){
        if(!row?.name||byName.has(row.name))continue;
        const code=region(row.code),old=before.get(row.name);
        const cached=old?.code===code&&old.place===row.place&&old.conflict===row.conflict;
        const item={...row,code};
        item.keys=cached?old.keys:searchable(item);
        byName.set(row.name,item);
        if(!areas.has(code))areas.set(code,code==='ZZ'?'未定位':label(item));
      }
      this.rows=byName;
      if(this.localStars)for(const name of this.stars)if(!byName.has(name))this.stars.delete(name);
      const selected=this.select.value;
      if(selected&&!areas.has(selected))areas.set(selected,this.select.selectedOptions[0].text);
      const entries=[...areas].sort(([a],[b])=>a>b?1:a<b?-1:0);
      const key=JSON.stringify(entries);
      if(this.areaKey!==key){
        this.areaKey=key;
        this.select.replaceChildren(new Option('全部地区',''),...entries.map(([code,name])=>new Option(name,code)));
        this.select.value=selected;
      }
      this.status=state;
      this.apply({anchor,offset,top,focus});
    }
    apply(previous){
      this.silent=true;
      this.hideName();
      if(!previous)this.pending=null;
      if(!this.composing)this.term=this.query.value;
      this.clear.hidden=!this.term;
      this.slash.hidden=!!this.term;
      const query=this.search=compact(this.term||''),area=this.select.value,filtered=!!(area||query||this.starred);
      this.select.dataset.filtered=String(!!area);
      this.visible=[];this.index.clear();
      for(const row of this.rows.values()){
        if(this.starred&&!this.stars.has(row.name)||area&&row.code!==area||query&&!row.keys.some(k=>k.includes(query)))continue;
        this.index.set(row.name,this.visible.length);
        this.visible.push(row);
      }
      const n=this.visible.length;
      put(this.count,(filtered?n+' / ':'')+this.rows.size+' 个节点');
      this.count.dataset.short=n+' 个';
      this.count.title=this.count.textContent;
      this.empty.hidden=!!n;
      this.items.hidden=!n;
      this.all.hidden=!filtered;
      this.clearFilters.hidden=!filtered;
      if(!n)put(this.blank,this.starred&&!this.stars.size?'暂无星标，点节点旁的星号添加':filtered?'没有符合条件的节点':'暂无可显示的节点');
      this.items.style.height=n*this.rowHeight+'px';
      this.list.scrollTop=previous?(this.index.has(previous.anchor)?this.index.get(previous.anchor)*this.rowHeight-previous.offset:previous.top):0;
      if(previous?.focus&&!this.index.has(previous.focus))this.focus();
      this.paint();
      this.silent=false;
      if(!previous||!this.index.has(this.inspected))this.leave();
      if(area!==this.area){this.area=area;this.events.onFilter(area)}
    }
    resize(){
      if(!this.panel||!this.list.clientHeight)return;
      this.hideName();
      const focused=this.row(document.activeElement)?.name;
      const index=this.index.get(focused);
      const keepFocus=index>=this.first&&index<this.end;
      // Fit whole rows at rest. Keep a single fractional step for all
      // positions instead of accumulating rounded pixels down the list.
      const target=parseFloat(getComputedStyle(this.list).getPropertyValue('--obl-row'))||54;
      const min=matchMedia('(pointer:coarse)').matches?44:40,height=this.list.clientHeight;
      const count=Math.max(1,Math.min(Math.round(height/target),Math.floor(height/min)));
      const h=height/count,ratio=this.list.scrollTop/this.rowHeight;
      this.rowHeight=h;this.viewport=height;
      this.items.style.setProperty('--obl-row',h+'px');
      this.items.style.height=this.visible.length*h+'px';
      this.list.scrollTop=ratio*h;
      if(this.pending){
        const {name,focus}=this.pending;
        this.pending=null;
        if(this.index.has(name)){this.jump(name,focus,true);return}
      }
      // Keep the previously visible keyboard row on screen even when the
      // pane crosses a compact layout threshold during a resize.
      if(keepFocus)this.jump(focused,false,true);
      else this.paint();
    }
    reveal(name,focus=true){
      if(!this.panel||!this.rows.has(name))return false;
      // Scrolling dispatches a later event. Drop the old hover source
      // first so that locating a globe marker never emits a leave/reset.
      this.hideName();this.inspected=this.source='';this.press=null;
      if(!this.index.has(name)){
        this.filter('');
      }
      if(!this.list.clientHeight)this.pending={name,focus};
      else{this.pending=null;this.jump(name,focus,true)}
      return true;
    }
    jump(name,focus,center=false){
      const top=this.index.get(name)*this.rowHeight;
      const y=top-this.list.scrollTop,height=this.list.clientHeight;
      if(y< -1||y+this.rowHeight>height+1){
        // A map jump leaves context around its target. Arrow navigation
        // moves only far enough to bring the next complete row into view.
        const fit=Math.max(1,Math.round(height/this.rowHeight));
        const above=center?Math.floor(fit/2):y<0?0:fit-1;
        this.list.scrollTop=Math.max(0,top-above*this.rowHeight);
      }
      this.silent=true;
      this.paint();
      const view=this.rendered.get(name);
      if(view){
        this.tab(name);
        if(focus)view.el.focus({preventScroll:true});
        // Cue only deliberate map/return jumps. Scrolling and arrow keys
        // should never pulse every badge under the pointer.
        if(center&&focus&&typeof OrbitMotion!=='undefined')OrbitMotion.play(view.code,
          [{scale:'.83',opacity:.58},{scale:'1.08',opacity:1,offset:.56},{scale:'1',opacity:1}],270);
      }
      this.silent=false;
    }
    tab(name){
      this.tabName=name;
      for(const view of this.rendered.values()){
        const value=view.name===name?0:-1;
        if(view.el.tabIndex!==value)view.el.tabIndex=value;
      }
    }
    create(name){
      const code=make('span','obl-code');
      const area=make('span','obl-place');
      const tag=make('small','obl-tag');
      const delay=make('b','obl-ms');
      const time=make('small','obl-time');
      const title=make('bdi','obl-title',name);
      const el=button('obl-node',code,make('span','obl-main',title,make('span','obl-detail',tag,area)),
        make('span','obl-measure',delay,time));
      el.setAttribute('aria-keyshortcuts','S ArrowRight');
      const star=button('obl-star',icon('star'));
      star.setAttribute('aria-label','本次监控星标 · '+name);
      const entry=make('div','obl-entry',el,star);
      entry.dataset.name=star.dataset.name=el.dataset.name=name;
      star.tabIndex=el.tabIndex=-1;
      this.items.append(entry);
      const view={name,entry,el,code,title,area,tag,delay,time,star};
      this.rendered.set(name,view);
      return view;
    }
    update(view,row,i){
      const {entry,el,delay,time}=view;
      const top=i*this.rowHeight+'px';
      if(entry.style.top!==top)entry.style.top=top;
      if(view.item===row&&view.search===this.search)return;
      view.item=row;
      const place=label(row);
      const labelText=place+(row.source&&row.source!=='地区分组'?' · '+row.source:'');
      const ms=row.ms>0?row.ms+' ms':row.ms===0?'未成功':'暂无记录';
      const at=row.ms>=0&&row.time||'';
      paintName(view,row,labelText,this.search);
      if(delay.textContent&&delay.textContent!==ms&&i>=this.first&&i<this.end&&
         typeof OrbitMotion!=='undefined'&&!this.silent){
        OrbitMotion.play(delay,[{opacity:.58,translate:'0 2px'},{opacity:1,translate:'0 0'}],210);
      }
      put(delay,ms);
      put(time,at);
      setFlag(el,'data-conflict',row.conflict);
      setFlag(el,'data-failed',row.ms===0);
      setFlag(el,'data-missing',!(row.ms>=0));
      const title=view.hint=[row.name,labelText,ms,at].filter(Boolean).join(' · ');
      if(el.title!==title&&(this.detailRow!==view||this.tip.hidden))el.title=title;
      this.highlight(view);
    }
    highlight(view){
      const {name,el,tag,star}=view;
      const active=this.status.active===name,pin=this.status.pin===name,peek=this.status.peek===name;
      setFlag(el,'data-glow',view.region===this.regionGlow);
      setFlag(el,'data-current',active);
      setFlag(el,'data-preview',peek&&!pin&&!active);
      if(el.ariaPressed!==String(pin))el.ariaPressed=String(pin);
      const saved=this.stars.has(name);
      if(star.ariaPressed!==String(saved)){
        star.ariaPressed=String(saved);
        star.title=(saved?'取消星标':'添加星标')+' · 仅本次监控 (S)';
      }
      put(tag,active?'当前':pin?'已锁定':'');
    }
    header(){
      if(this.press&&this.press.role!==this.role(this.press.row.name))this.press=null;
      const active=this.status.active,i=this.index.get(active);
      const locate=!!active&&this.rows.has(active)&&!(i>=this.wholeFirst&&i<this.wholeEnd);
      if(locate&&this.locate.dataset.name!==active){
        this.locate.title='定位当前节点 · '+active;
        this.locate.dataset.name=active;
      }else if(!locate&&this.locate.dataset.name){
        this.locate.title='';delete this.locate.dataset.name;
      }
      setFlag(this.locate,'hidden',!locate);
      put(this.starCount,this.stars.size?String(this.stars.size):'星标');
      if(this.only.ariaPressed!==String(this.starred))this.only.ariaPressed=String(this.starred);
      const summary='本次监控已标记 '+this.stars.size+' 个节点 · '+(this.starred?'退出星标筛选':'仅看星标');
      if(this.only.title!==summary)this.only.title=summary;
      setFlag(this.hint,'hidden',!!this.status.pin||locate||!this.clearFilters.hidden);
      setFlag(this.reset,'hidden',!this.status.pin);
    }
    mark(state){
      if(!this.panel)return;
      this.status=state;
      this.header();
      for(const v of this.rendered.values())this.highlight(v);
    }
    paint(){
      if(!this.panel)return;
      // Keep just the visible window, a four-row buffer at each edge and
      // at most one extra row retaining genuine keyboard focus.
      const first=Math.floor((this.list.scrollTop+.5)/this.rowHeight);
      const end=Math.ceil((this.list.scrollTop+this.list.clientHeight-.5)/this.rowHeight);
      this.wholeFirst=Math.ceil((this.list.scrollTop-1)/this.rowHeight);
      this.wholeEnd=Math.floor((this.list.scrollTop+this.list.clientHeight+1)/this.rowHeight);
      // A scroll frame may run before ResizeObserver delivers the new
      // height. Keep the prior viewport until its row step is updated.
      if(this.viewport===this.list.clientHeight){this.first=first;this.end=end}
      const last=Math.min(this.visible.length,end+4);
      const keep=new Set(),focused=this.row(document.activeElement)?.name;
      for(let i=Math.max(0,first-4);i<last;i++)keep.add(this.visible[i].name);
      if(focused)keep.add(focused);
      for(const [name,v] of this.rendered)if(!keep.has(name)){
        if(v===this.press?.row)this.press=null;
        if(v===this.detailRow)this.hideName();
        v.entry.remove();
        this.rendered.delete(name);
      }
      // Keep reading order consistent with visual order. Reorder siblings
      // around the focused element, never remove and reinsert it.
      const ordered=[...keep].sort((a,b)=>this.index.get(a)-this.index.get(b));
      const pivot=ordered.indexOf(focused);
      for(const name of ordered){
        const view=this.rendered.get(name)||this.create(name);
        this.update(view,this.rows.get(name),this.index.get(name));
      }
      const at=i=>this.rendered.get(ordered[i]).entry;
      for(let i=pivot-1;i>=0;i--)if(at(i).nextSibling!==at(i+1))this.items.insertBefore(at(i),at(i+1));
      for(let i=pivot+1;i<ordered.length;i++){
        const next=i===0?this.items.firstChild:at(i-1).nextSibling;
        if(next!==at(i))this.items.insertBefore(at(i),next);
      }
      const tabIndex=this.index.get(this.tabName);
      if(!(tabIndex>=first&&tabIndex<end))this.tabName=this.visible[first]?.name;
      this.tab(this.tabName);
      this.header();
    }
    destroy(){
      if(!this.panel)return;
      this.abort.abort();
      this.size.disconnect();
      cancelAnimationFrame(this.frame);
      this.hideName();
      this.query.value='';
      this.locate.title='';delete this.locate.dataset.name;
      this.panel.remove();
      this.items.replaceChildren();
      this.select.replaceChildren();
      this.rows.clear();this.index.clear();this.rendered.clear();
      this.visible=[];
      this.events=this.press=this.status=this.pending=this.panel=this.stars=null;
      this.term=this.tabName=this.source=this.inspected=this.areaKey=this.regionGlow=this.area=this.search='';
    }
  };
})();
