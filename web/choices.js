'use strict';
// Keep keyboard focus, pointer targets and committed search terms stable during
// asynchronous speed updates. This view can preselect a name, never switch it.
const OrbitChoices=(()=>{
  const $=id=>document.getElementById(id),size=80;
  const norm=s=>s.normalize('NFKC').trim().toLowerCase();
  const text=(el,value)=>{if(el.textContent!==value)el.textContent=value};
  const attr=(el,key,value)=>{if(el.getAttribute(key)!==String(value))el.setAttribute(key,String(value))};
  const action=b=>b?.matches('.node-profile')?'.node-profile':b?.matches('.node-fav')?'.node-fav':'.node-row';
  const densityKey='orbit.nodeDensity.v1';
  const copyName=name=>navigator.clipboard.writeText(name);
  // Keep node names as text. Map normalized search hits back to the actual
  // source characters, including full-width digits and surrogate pairs.
  function showLabel(el,label,query,node){
    if(!query){el.textContent=label;return}
    const offsets=[];
    let key='',at=0;
    for(const glyph of label){
      const s=norm(glyph);
      for(let i=0;i<s.length;i++)offsets.push([at,at+glyph.length]);
      key+=s;at+=glyph.length;
    }
    const hits=[];
    const add=token=>{
      if(!token)return;
      for(let start=key.indexOf(token);start>=0;start=key.indexOf(token,start+token.length)){
        hits.push([offsets[start][0],offsets[start+token.length-1][1]]);
      }
    };
    for(const term of query.split(/\s+/)){
      add(term);
      const alias=/^([a-z]{2})([0-9]*)$/.exec(term),code=alias?.[1].toUpperCase();
      if(code&&node.regions?.includes(code)&&Object.hasOwn(OrbitRegions,code)){
        add(OrbitRegions[code][0]);add(alias[2]);
      }
    }
    if(!hits.length){el.textContent=label;return}
    const parts=[];
    for(const pair of hits.sort((a,b)=>a[0]-b[0])){
      const prev=parts.at(-1);
      if(prev&&pair[0]<=prev[1])prev[1]=Math.max(prev[1],pair[1]);
      else parts.push(pair);
    }
    let end=0;
    for(const [a,b] of parts){
      const mark=document.createElement('mark');
      mark.textContent=label.slice(a,b);el.append(label.slice(end,a),mark);end=b;
    }
    el.append(label.slice(end));
  }
  const svg=tag=>document.createElementNS('http://www.w3.org/2000/svg',tag);
  function icon(name){
    const shape=svg('svg'),use=svg('use');
    shape.setAttribute('aria-hidden','true');
    if(name==='copy'){
      const path=svg('path');
      shape.setAttribute('viewBox','0 0 24 24');
      path.setAttribute('d','M9 8h10q2 0 2 2v9q0 2-2 2H9q-2 0-2-2v-9q0-2 2-2z M3 15V5q0-2 2-2h10');
      shape.append(path);
    }else{
      use.setAttribute('href','#ic-'+name);shape.append(use);
    }
    return shape;
  }
  // Only recent measurements from the current node identity. Break the line at
  // unsuccessful or missing tests so a gap can never look like a fast response.
  function spark(item,samples){
    if(!samples?.length&&!item.plot)return;
    const values=Array.isArray(samples)?samples.slice(-16):[];
    const valid=v=>Number.isFinite(v)&&v>0,usable=values.filter(valid);
    if(usable.length<3){
      if(item.plot){item.plot.remove();item.plot=null;item.points=''}
      return;
    }
    const key=values.join(',');
    if(item.points===key)return;
    item.points=key;
    if(!item.plot){
      const plot=svg('svg');
      plot.classList.add('node-spark');
      plot.setAttribute('viewBox','0 0 54 18');plot.setAttribute('aria-hidden','true');
      plot.append(svg('path'),svg('path'));item.time.before(plot);item.plot=plot;
    }
    const lo=Math.min(...usable),hi=Math.max(...usable),span=Math.max(40,hi-lo),mid=lo+(hi-lo)/2;
    item.range=' · 近期 '+usable.length+' 次成功测速，'+(lo===hi?lo:lo+'–'+hi)+' ms';
    let line='',miss='',pen=false;
    values.forEach((v,i)=>{
      const x=(2+i*50/(values.length-1)).toFixed(1);
      if(!valid(v)){
        if(v===0)miss+='M'+x+' 15v.2';
        pen=false;return;
      }
      const y=(9-13*(v-mid)/span).toFixed(1);
      line+=pen?'L'+x+' '+y:'M'+x+' '+y+'h.1';pen=true;
    });
    item.plot.firstChild.setAttribute('d',line);item.plot.lastChild.setAttribute('d',miss);
  }
  const focus=b=>{
    if(!b)return;
    b.focus({preventScroll:true});b.scrollIntoView({block:'nearest',inline:'nearest'});
  };
  return class OrbitChoices{
    constructor(api){
      this.api=api;this.root=$('nodeList');this.input=$('nodeQuery');this.reset();
      const {input}=this;
      this.setupDensity();
      this.setupInteractions();
      const searchHint=input.placeholder;
      input.setAttribute('aria-description',searchHint);
      new ResizeObserver(entries=>{
        const width=entries[0].contentRect.width;
        const next=width<156?'搜索节点':searchHint;
        if(width&&input.placeholder!==next)input.placeholder=next;
      }).observe(input);
      input.addEventListener('compositionstart',()=>{this.composing=true});
      input.addEventListener('compositionend',()=>{this.composing=false;this.search()});
      input.addEventListener('input',e=>{if(!e.isComposing&&!this.composing)this.search()});
      $('nodeClear').onclick=()=>this.clear();
      $('nodeOrder').onchange=()=>api.search();
      $('drawer').addEventListener('keydown',e=>this.key(e));
    }
    reset(){
      this.abortHold();this.closeMenu();this.inspect('','leave');
      this.restoreDensity?.();
      this.root.replaceChildren();this.root.removeAttribute('data-paged');
      this.last='';this.filter='';this.query='';this.tab='';this.order=null;this.pending=false;
      this.over=false;this.composing=false;this.page=0;this.pages=1;
      this.rows=new Map();this.input.value='';$('nodeClear').hidden=true;
    }
    setupDensity(){
      const b=this.density=this.api.make('button','node-density');
      b.type='button';b.id='nodeDensity';b.setAttribute('aria-controls','nodeList');
      b.setAttribute('aria-label','紧凑列表');b.append(icon('list'));
      $('nodesSaved').after(b);
      let compact=false;
      try{compact=localStorage.getItem(densityKey)==='compact'}catch{}
      let preferred=compact;
      const apply=()=>{
        this.root.toggleAttribute('data-compact',compact);
        attr(b,'aria-pressed',compact);b.title=compact?'使用详细列表':'使用紧凑列表';
      };
      apply();
      this.restoreDensity=()=>{
        if(!this.api.demo?.()&&compact!==preferred){compact=preferred;apply()}
      };
      b.onclick=()=>{
        if(this.api.busy()||!this.api.visible())return;
        const root=this.root,box=root.getBoundingClientRect(),bar=root.querySelector('.node-pager');
        const anchor=document.elementFromPoint(box.left+24,box.top+(bar?.offsetHeight||0)+8)?.closest('.node-line');
        const y=anchor?.getBoundingClientRect().top;
        compact=!compact;apply();
        if(anchor&&root.contains(anchor))root.scrollTop+=anchor.getBoundingClientRect().top-y;
        if(!this.api.demo?.()){
          preferred=compact;
          try{localStorage.setItem(densityKey,compact?'compact':'regular')}catch{
            this.api.notify?.('列表密度只在本次运行生效','warn');
          }
        }
        OrbitMotion.play(b.firstChild,[{scale:'1 .56'},{scale:'1 1'}],170);
      };
    }
    inspect(name,source){
      if((!name&&!this.inspected)||(name===this.inspected&&source===this.inspectionSource))return;
      this.inspected=name;this.inspectionSource=source;
      this.api.inspect?.(name,source);
    }
    resume(){
      this.over=false;this.abortHold();
      if(this.menu)return;
      if(this.inspectionSource!=='focus'||!this.root.contains(document.activeElement))this.inspect('','leave');
      if(this.pending){this.pending=false;this.api.update()}
    }
    setupInteractions(){
      const {root,api}=this;
      root.addEventListener('focusin',e=>{
        const name=e.target.dataset.name;
        if(!name)return;
        this.tabStop(name);
        if(!this.menu&&!api.busy()&&e.target.matches(':focus-visible'))this.inspect(name,'focus');
      });
      root.addEventListener('focusout',e=>{
        if(!this.menu&&this.inspectionSource==='focus'&&!e.relatedTarget?.closest?.('.node-line,#linkStage'))this.inspect('','leave');
      });
      document.getElementById('linkStage')?.addEventListener('focusout',e=>{
        if(this.inspectionSource==='focus'&&!e.relatedTarget?.closest?.('.node-line,#linkStage'))this.inspect('','leave');
      });
      root.addEventListener('pointerenter',e=>{this.over=e.pointerType!=='touch'});
      let lastX,lastY;
      const observePointer=e=>{
        if(this.menu||api.busy()||e.pointerType==='touch')return;
        // Chromium also sends pointerover for a row scrolled underneath a
        // stationary cursor. Keep keyboard previews in control until it moves.
        if(e.clientX===lastX&&e.clientY===lastY)return;
        lastX=e.clientX;lastY=e.clientY;
        const line=e.target.closest('.node-line');
        if(line)this.inspect(e.target.closest('button')?.dataset.name||line.querySelector('.node-row').dataset.name,'hover');
        else if(this.inspectionSource==='hover')this.inspect('','leave');
      };
      root.addEventListener('pointerover',observePointer);
      root.addEventListener('pointermove',observePointer,{passive:true});
      root.addEventListener('scroll',()=>{
        if(this.inspectionSource==='hover')this.inspect('','leave');
      },{passive:true});
      root.addEventListener('pointerleave',()=>{lastX=lastY=undefined;this.resume()});
      root.addEventListener('pointercancel',()=>this.resume());
      root.addEventListener('contextmenu',e=>{
        const line=e.target.closest('.node-line');
        if(!line)return;
        e.preventDefault();
        if(!this.menu)this.openMenu(line,e.target,e.clientX,e.clientY);
      });
      root.addEventListener('pointerdown',e=>{
        this.abortHold();
        const line=e.target.closest('.node-line');
        if(!line||e.pointerType!=='touch'||!e.isPrimary||e.button!==0)return;
        const {pointerId,clientX:x,clientY:y,target}=e;
        this.hold={pointerId,x,y,timer:setTimeout(()=>{
          if(this.hold&&line.isConnected)this.openMenu(line,target,x,y);
        },520)};
      },{passive:true});
      root.addEventListener('pointermove',e=>{
        const h=this.hold;
        if(h&&h.pointerId===e.pointerId&&Math.hypot(h.x-e.clientX,h.y-e.clientY)>9)this.abortHold();
      },{passive:true});
      root.addEventListener('pointerup',()=>this.abortHold(),{passive:true});
      root.addEventListener('touchend',e=>{
        // The browser may retarget a compatibility mouse event to the menu
        // that just appeared underneath the finger. A plain tap stays native.
        if(this.menu&&e.cancelable)e.preventDefault();
      },{passive:false});
      root.addEventListener('click',e=>{
        // A touch released after a long press can synthesize a click on the
        // original (implicitly captured) row. It must not change the selection.
        if(this.menu){e.preventDefault();e.stopImmediatePropagation()}
      },true);
      const hide=()=>{this.closeMenu();this.resume()};
      window.addEventListener('blur',hide);
      window.addEventListener('resize',()=>{this.abortHold();this.closeMenu(true)});
      document.addEventListener('visibilitychange',()=>{if(document.hidden)hide()});
      const drawer=$('drawer');
      drawer.addEventListener('close',()=>{if(!drawer.open)hide()});
      drawer.addEventListener('cancel',e=>{
        if(this.menu){e.preventDefault();e.stopImmediatePropagation();this.closeMenu(true)}
      },true);
      document.addEventListener('focusin',e=>{
        if(this.menu&&!this.menu.panel.contains(e.target))this.closeMenu();
      });
      const lifecycle=new MutationObserver(()=>{
        if(document.documentElement.hasAttribute('data-suspended')||$('nodePage').hidden)hide();
      });
      lifecycle.observe(document.documentElement,{attributeFilter:['data-suspended']});
      lifecycle.observe($('nodePage'),{attributeFilter:['hidden']});
    }
    abortHold(){
      if(this.hold){clearTimeout(this.hold.timer);this.hold=null}
    }
    menuValid(m){
      return this.menu===m&&this.api.visible()&&!this.api.busy()&&!document.hidden&&$('drawer').open&&
        !document.documentElement.hasAttribute('data-suspended')&&!$('nodePage').hidden&&
        m.key===this.api.contextKey?.()&&m.filter===this.filter&&m.item===this.rows.get(m.name)&&
        m.saved===this.api.saved(m.name)&&m.item.b.isConnected&&m.disabled===m.item.b.disabled;
    }
    closeMenu(restore=false){
      const m=this.menu;if(!m)return;
      const target=restore&&this.menuValid(m)&&m.trigger;
      this.menu=null;
      m.layer.remove();m.item.b.parentElement?.removeAttribute('data-menu');
      this.inspect('','leave');
      if(target&&!target.disabled)target.focus({preventScroll:true});
      if(this.pending)queueMicrotask(()=>{
        if(this.pending&&!this.menu&&!this.over&&this.api.visible()){this.pending=false;this.api.update()}
      });
    }
    openMenu(line,trigger,x,y){
      const {api}=this,{make}=api;
      this.abortHold();
      const name=line.querySelector('.node-row').dataset.name,item=this.rows.get(name);
      if(this.menu||api.busy()||!api.visible()||this.scope!==api.contextKey?.()||!item||item.b.parentElement!==line||
         !$('drawer').open||$('nodePage').hidden||document.hidden||document.documentElement.hasAttribute('data-suspended'))return;
      const pointer=Number.isFinite(x)&&Number.isFinite(y);
      const layer=make('div','node-menu-layer'),panel=make('div','node-menu');
      layer.id='nodeMenuLayer';panel.id='nodeMenu';panel.setAttribute('role','menu');
      const title=make('bdi','node-menu-title',api.full(name));title.id='nodeMenuTitle';
      panel.append(title);panel.setAttribute('aria-labelledby',title.id);
      const m=this.menu={name,item,panel,layer,filter:this.filter,key:api.contextKey?.(),
        saved:api.saved(name),disabled:item.b.disabled,
        trigger:trigger.closest('button:enabled')||item.controls.find(b=>!b.disabled)};
      const add=(id,label,symbol,disabled=false)=>{
        const button=make('button','');
        button.type='button';button.tabIndex=-1;button.dataset.choice=id;button.disabled=disabled;
        button.setAttribute('role','menuitem');button.append(icon(symbol),make('span','',label));
        button.onclick=e=>{
          // Validate the most recent profile, session and row identity again
          // at activation. A context menu can never submit a route switch.
          if(this.menu!==m)return;
          const valid=this.menuValid(m)&&!button.disabled;
          this.closeMenu(true);
          if(!valid)return;
          if(id==='preview')api.preview(name);
          if(id==='profile')api.profile(name);
          if(id==='star')api.star(name);
          if(id==='copy'&&e.isTrusted&&copyName&&!api.demo?.())this.copy(name,m.key);
        };
        panel.append(button);
      };
      add('preview',item.b.classList.contains('using')?'当前节点':'预选此节点','target',m.disabled);
      if(!api.demo?.())add('profile','查看历史与对比','compare');
      add('star',m.saved?'取消收藏':'添加收藏','star');
      if(copyName&&!api.demo?.())add('copy','复制节点名称','copy');
      const outside=e=>{e.preventDefault();this.closeMenu(true)};
      layer.onmousedown=e=>{if(e.target===layer)e.preventDefault()};
      layer.onclick=e=>{if(e.target===layer)outside(e)};
      layer.oncontextmenu=e=>e.preventDefault();
      layer.onwheel=e=>{if(!panel.contains(e.target))outside(e)};
      layer.append(panel);$('drawer').append(layer);
      line.setAttribute('data-menu','');
      this.inspect(name,'menu');
      const frame=layer.getBoundingClientRect(),r=panel.getBoundingClientRect(),row=line.getBoundingClientRect();
      if(!pointer){
        const box=m.trigger.getBoundingClientRect();
        x=box.left+Math.min(34,box.width/2);y=box.bottom;
      }
      // Keep the context menu in the available viewport, including the last row.
      const left=Math.max(8,-frame.left+8),top=Math.max(8,-frame.top+8);
      const right=Math.min(frame.right,innerWidth)-frame.left-8,bottom=Math.min(frame.bottom,innerHeight)-frame.top-8;
      const a=x-frame.left,b=y-frame.top;
      panel.style.left=Math.max(left,Math.min(right-r.width,a+r.width<=right?a:a-r.width))+'px';
      const below=row.bottom-frame.top+4,above=row.top-frame.top-r.height-4;
      const proposed=below+r.height<=bottom?below:above>=top?above:b-r.height/2;
      panel.style.top=Math.max(top,Math.min(bottom-r.height,proposed))+'px';
      const first=panel.querySelector('button:enabled');
      first.tabIndex=0;first.focus({preventScroll:true});
      OrbitMotion.play(panel,[{opacity:.45,translate:'0 3px'},{opacity:1,translate:'0 0'}],145);
    }
    async copy(name,key){
      let success=false;
      try{await copyName(name);success=true}catch{}
      if(this.api.visible()&&key===this.api.contextKey?.())this.api.notify?.(
        success?'已复制节点名称':'无法复制节点名称，请检查剪贴板权限',success?'ok':'warn');
    }
    menuKey(e){
      const m=this.menu,k=e.key;
      if(!this.menuValid(m)){e.preventDefault();this.closeMenu();return}
      if(k==='Escape'||k==='ContextMenu'||(e.shiftKey&&k==='F10')){
        e.preventDefault();e.stopPropagation();this.closeMenu(true);return;
      }
      if(k==='Tab'||k==='/'||e.ctrlKey||e.altKey||e.metaKey){
        this.closeMenu(true);return;
      }
      if(k==='Enter'||k===' '){
        if(e.repeat)e.preventDefault();
        return;
      }
      if(!['ArrowUp','ArrowDown','Home','End'].includes(k))return;
      e.preventDefault();
      const items=Array.from(m.panel.querySelectorAll('button:enabled')),at=items.indexOf(e.target);
      const target=k==='Home'?0:k==='End'?items.length-1:(at+items.length+(k==='ArrowUp'?-1:1))%items.length;
      items.forEach((b,i)=>b.tabIndex=i===target?0:-1);
      focus(items[target]);
    }
    search(){
      const value=norm(this.input.value);
      $('nodeClear').hidden=!this.input.value;
      if(value===this.query)return;
      this.query=value;this.api.search();
    }
    clear(){
      this.input.value='';this.search();this.input.focus({preventScroll:true});
    }
    tabStop(name){
      const set=(n,i)=>{const item=this.rows.get(n);if(item)for(const b of item.controls)b.tabIndex=i};
      if(this.tab&&this.tab!==name)set(this.tab,-1);
      this.tab=name;set(name,0);
    }
    pageBy(step,column='.node-row',end=false){
      if(this.api.busy()||this.page+step<0||this.page+step>=this.pages)return false;
      this.page+=step;this.root.scrollTop=0;this.jumping=true;
      try{this.api.page()}finally{this.jumping=false}
      const rows=this.root.querySelectorAll(column+':enabled');
      focus(rows[end?rows.length-1:0]||this.root.querySelector('.node-profile:enabled,.node-pager button:enabled'));
      OrbitMotion.change(this.root.querySelector('.node-pager span'),step*8);
      return true;
    }
    key(e){
      if(!this.api.visible()||this.api.busy()||e.defaultPrevented||e.altKey||e.metaKey||e.isComposing||e.keyCode===229||this.composing)return;
      const q=this.input,k=e.key;
      if(this.menu){
        this.menuKey(e);
        if(this.menu||e.defaultPrevented)return;
      }
      if(k==='ContextMenu'||(e.shiftKey&&k==='F10')){
        const line=e.target.closest('.node-line');
        if(line){e.preventDefault();if(!e.repeat)this.openMenu(line,e.target)}
        return;
      }
      if(e.ctrlKey&&!e.shiftKey&&e.code==='KeyF'||k==='/'&&!e.ctrlKey&&!e.target.closest('input,select,textarea')){
        e.preventDefault();q.focus();q.select();return;
      }
      if(e.ctrlKey||e.shiftKey)return;
      if(k==='Escape'&&q.value){e.preventDefault();this.clear();return}
      const row=e.target.closest('.node-line button'),column=action(row);
      if(k==='Enter'&&e.repeat){e.preventDefault();return}
      if(!row&&e.target!==q)return;
      if(row&&(k==='s'||k==='S')){
        e.preventDefault();
        const item=this.rows.get(row.dataset.name);
        if(!e.repeat&&item?.controls.includes(row)&&!item.fav.disabled)this.api.star(row.dataset.name);
        return;
      }
      if(k==='ArrowLeft'||k==='ArrowRight'){
        if(!row)return;
        const parts=Array.from(row.parentElement.querySelectorAll('button:enabled'));
        e.preventDefault();focus(parts[parts.indexOf(row)+(k==='ArrowRight'?1:-1)]);return;
      }
      if(k==='PageDown'||k==='PageUp'){
        const step=k==='PageDown'?1:-1;
        if(this.pages>1){e.preventDefault();this.pageBy(step,column,step===-1)}
        return;
      }
      const search=e.target===q;
      if(!['ArrowUp','ArrowDown'].includes(k)&&!(row&&['Home','End'].includes(k))&&!(search&&k==='Enter'))return;
      const rows=Array.from(this.root.querySelectorAll(column+':enabled'));
      if(!rows.length)return;
      e.preventDefault();
      if(search&&k==='Enter'){
        if(rows.length===1)this.api.preview(rows[0].dataset.name);
        else focus(rows[0]);
        return;
      }
      const current=rows.indexOf(row),step=k==='ArrowDown'?1:-1;
      const index=k==='End'?rows.length-1:k==='Home'?0:current<0?(step>0?0:rows.length-1):current+step;
      if(index>=0&&index<rows.length)focus(rows[index]);
      else if(!this.pageBy(step,column,step<0)&&step<0)q.focus();
    }
    stabilize(matched,filter){
      const names=matched.map(n=>n.Name);
      this.pending=false;
      if((this.over||this.menu)&&this.order&&this.filter===filter&&this.order.length===names.length&&this.order.some((n,i)=>names[i]!==n)){
        const byName=new Map(matched.map(n=>[n.Name,n]));
        // Never keep missing names or outdated health data in the UI.
        if(this.order.every(n=>byName.has(n))){
          this.pending=true;
          return this.order.map(n=>byName.get(n));
        }
      }
      this.order=names;
      return matched;
    }
    row(n,order){
      const {make,grade,nice,full,star,preview,profile}=this.api,name=n.Name;
      const wrap=make('div','node-line'),fav=make('button','node-fav'),b=make('button','node-row'),detail=make('button','node-profile');
      const time=make('span','n-time'),marker=make('span','marker'),controls=[b,detail,fav];
      for(const item of controls){item.dataset.name=name;item.tabIndex=-1;item.setAttribute('aria-keyshortcuts','Shift+F10 S')}
      fav.append($('nodesSaved').firstElementChild.cloneNode(true));
      fav.onclick=()=>star(name);
      const label=make('strong','');
      showLabel(label,nice(name),this.query,n);
      b.append(make('i','radio'),label);
      if(order!=='tier'&&grade(name))b.append(make('span','level',grade(name)));
      b.append(marker,time);b.onclick=()=>{if(!b.disabled)preview(name)};
      detail.title='对比 '+full(name)+' 的历史测速';
      detail.setAttribute('aria-label',detail.title);
      detail.append($('openCompare').firstElementChild.cloneNode(true));
      detail.onclick=()=>profile(name);
      wrap.append(...controls);
      this.rows.set(name,{b,fav,detail,marker,time,controls});
      return wrap;
    }
    render({matched,revision,order,filter,selected,best,allowed,empty,canClear,locate}){
      const {root,api}=this,{full,latency,make,grade}=api;
      const busy=api.busy(),demo=!!api.demo?.(),active=document.activeElement;
      const focused=root.contains(active)?active.dataset.name:null;
      const pager=active.closest?.('.node-pager')?active.dataset.page:null;
      const sameFilter=this.filter===filter;
      const list=this.stabilize(matched,filter);
      if(!sameFilter){this.filter=filter;this.page=0;this.tab=''}
      const follow=locate||selected||!this.jumping&&sameFilter&&focused;
      if(follow){
        const pos=list.findIndex(n=>n.Name===follow);
        if(pos>=0)this.page=Math.floor(pos/size);
      }
      this.pages=Math.max(1,Math.ceil(list.length/size));
      this.page=Math.max(0,Math.min(this.page,this.pages-1));
      const pageRows=list.slice(this.page*size,(this.page+1)*size);
      const sig=JSON.stringify([this.page,this.pages,order,this.query,pageRows.map(n=>n.Name),pageRows.length?'':empty,canClear]);
      const changed=this.last!==sig;
      const sameReadings=!changed&&revision!==undefined&&revision===this.readings;
      this.readings=revision;
      const scope=api.contextKey?.();
      if(changed||!sameFilter||busy||scope!==this.scope){
        this.abortHold();this.closeMenu();this.inspect('','leave');
      }
      this.scope=scope;this.density.disabled=busy;
      let scroll=0;
      const flash=[];
      if(changed){
        if(sameFilter&&!this.jumping)scroll=root.scrollTop;
        const content=document.createDocumentFragment();
        this.last=sig;this.rows.clear();
        root.toggleAttribute('data-paged',this.pages>1);
        if(this.pages>1){
          const bar=make('div','node-pager'),before=make('button','','上一页'),after=make('button','','下一页');
          before.dataset.page='prev';after.dataset.page='next';
          before.setAttribute('aria-keyshortcuts','PageUp');after.setAttribute('aria-keyshortcuts','PageDown');
          before.onclick=()=>this.pageBy(-1);after.onclick=()=>this.pageBy(1);
          bar.append(before,make('span','',String(this.page+1)+' / '+this.pages+' 页'),after);content.append(bar);
        }
        const groups=new Map();
        for(const n of pageRows){
          const label=order==='tier'?grade(n.Name)||'其他':'';
          if(!groups.has(label))groups.set(label,[]);
          groups.get(label).push(n);
        }
        for(const [title,nodes] of groups){
          if(title)content.append(make('h3','',title+'线路'));
          for(const n of nodes)content.append(this.row(n,order));
        }
        if(!list.length){
          content.append(make('p','muted',empty));
          if(canClear){
            const clear=make('button','node-clear','查看全部节点');
            clear.onclick=api.clear;content.append(clear);
          }
        }
        root.replaceChildren(content);
      }
      const buttons=root.querySelectorAll('.node-pager button');
      if(buttons.length){
        buttons[0].disabled=busy||this.page===0;buttons[1].disabled=busy||this.page===this.pages-1;
      }
      const clear=root.querySelector('.node-clear');if(clear)clear.disabled=busy;
      $('nodeClear').disabled=busy;
      for(const n of pageRows){
        const item=this.rows.get(n.Name),{fav,b,detail,marker,time}=item;
        const saved=api.saved(n.Name);
        if(fav.getAttribute('aria-pressed')!==String(saved)){
          fav.title=(saved?'取消收藏 ':'收藏 ')+full(n.Name);
          fav.setAttribute('aria-label',fav.title);fav.title+='  ·  S';attr(fav,'aria-pressed',saved);
        }
        const disabled=!allowed||!n.CanSelect||n.Selected||busy;
        if(b.disabled!==disabled)b.disabled=disabled;
        if(fav.disabled!==busy)fav.disabled=busy;
        if(detail.disabled!==(busy||demo))detail.disabled=busy||demo;
        attr(b,'aria-pressed',n.Name===selected);
        // A new snapshot can arrive before the matching operation receipt.
        // In that interval, label the observed target as being checked.
        const verifying=busy&&n.Selected&&n.Name===selected;
        if(sameReadings&&item.verifying===verifying)continue;
        item.verifying=verifying;
        b.classList.toggle('using',!!n.Selected);
        const value=latency(n.Delay);
        if(api.trend)spark(item,api.trend(n.Name));
        attr(b,'title',full(n.Name)+' · '+value+' · '+OrbitQuality.detail(n)+(item.plot?item.range:''));
        const badge=n.Selected?(verifying?'核对中':'使用中'):n===best?'最快':'';
        text(marker,badge);if(marker.hidden!==!badge)marker.hidden=!badge;
        if(time.textContent!==value){
          const old=time.textContent;text(time,value);
          if(old&&b.matches(':hover,:focus,[aria-pressed=true]'))flash.push(time);
        }
      }
      if(this.menu&&!this.menuValid(this.menu))this.closeMenu();
      // Do not force a synchronous layout between each of the 80 delay updates.
      if(flash.length&&root.clientHeight)for(const time of flash)OrbitMotion.accent(time);
      if(changed){
        if(scroll)root.scrollTop=scroll;
        const restore=focused&&this.rows.get(focused)?.controls.find(b=>b.matches(action(active))&&!b.disabled);
        const anchor=[focused,selected,this.tab,pageRows.find(n=>!this.rows.get(n.Name).b.disabled)?.Name,pageRows[0]?.Name].find(name=>this.rows.has(name));
        if(anchor)this.tabStop(anchor);
        if(restore){
          restore.focus({preventScroll:true});
          const row=restore.getBoundingClientRect(),box=root.getBoundingClientRect();
          if(row.bottom>box.bottom||row.top<box.top+(root.firstElementChild?.matches('.node-pager')?root.firstElementChild.offsetHeight:0))
            restore.scrollIntoView({block:'nearest'});
        }else if(pager)root.querySelector('[data-page="'+pager+'"]:enabled')?.focus({preventScroll:true});
        else if(focused&&!busy&&!this.jumping)this.input.focus({preventScroll:true});
      }
    }
  };
})();
