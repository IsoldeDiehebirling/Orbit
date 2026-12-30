'use strict';
// Keyboard navigation only dispatches local callbacks provided by the view.
// No command names, search terms or node labels are kept after dismissal.
const OrbitCommands=(()=>{
  const el=(tag,cls,label)=>{
    const item=document.createElement(tag);
    if(cls)item.className=cls;
    if(label!==undefined)item.textContent=label;
    return item;
  };
  const icon=name=>{
    const ns='http://www.w3.org/2000/svg',s=document.createElementNS(ns,'svg'),use=document.createElementNS(ns,'use');
    const safe=typeof name==='string'&&/^[a-z-]{1,32}$/.test(name)&&document.getElementById('ic-'+name)?.localName==='symbol';
    use.setAttribute('href','#ic-'+(safe?name:'compass'));
    s.setAttribute('aria-hidden','true');s.append(use);return s;
  };
  const button=(name,label,content)=>{
    const b=el('button','cmd-'+name);b.type='button';b.title=label;b.setAttribute('aria-label',label);b.append(content);return b;
  };
  const plain=value=>String(value??'').replace(/[\u0000-\u001f\u007f\u202a-\u202e\u2066-\u2069]/g,' ').trim();
  const fold=value=>value.normalize('NFKC').toLowerCase().replace(/\s+/g,'');
  function entries(items){
    const rows=[];
    for(const item of items){
      if(!item||typeof item.run!=='function')continue;
      const label=plain(item.label);if(!label)continue;
      const group=plain(item.group),caption=plain(item.caption),title=fold(label);
      const key=JSON.stringify([String(item.id??''),item.label,item.group]);
      rows.push({key,label,group,caption,title,icon:item.icon,run:item.run,
        index:[title,fold(group),fold(caption),fold(plain(item.keywords))]});
    }
    return rows;
  }
  function matches(rows,terms){
    if(!terms.length)return rows;
    // Prefer explicit names. Within a tier preserve the order from the current view.
    const buckets=[[],[],[],[],[]],phrase=terms.join('');
    for(const row of rows){
      const title=row.title;
      if(!terms.every(word=>row.index.some(part=>part.includes(word))))continue;
      const rank=title===phrase?0:title.startsWith(phrase)?1:title.includes(phrase)?2:
        terms.every(word=>title.includes(word))?3:4;
      buckets[rank].push(row);
    }
    return buckets.flat();
  }
  function highlight(label,words){
    const title=el('strong','',label);
    if(!words.length||label.length>512)return title;
    // "美国03" also highlights "美国 03". Keep offsets in the original UTF-16
    // string so a full-width digit or a two-unit flag character is never split.
    const positions=[],spans=[];
    let normalized='',at=0;
    for(const letter of label){
      const part=fold(letter),end=at+letter.length;
      for(let j=0;j<part.length;j++)positions.push([at,end]);
      normalized+=part;at=end;
    }
    for(const word of words){
      const i=normalized.indexOf(word);
      if(i!==-1)spans.push([positions[i][0],positions[i+word.length-1][1]]);
    }
    if(!spans.length)return title;
    const merged=[];
    for(const pair of spans.sort((a,b)=>a[0]-b[0])){
      const last=merged[merged.length-1];
      if(last&&pair[0]<=last[1])last[1]=Math.max(last[1],pair[1]);
      else merged.push(pair);
    }
    title.replaceChildren();at=0;
    for(const [start,end] of merged){
      if(start>at)title.append(label.slice(at,start));
      title.append(el('mark','',label.slice(start,end)));at=end;
    }
    title.append(label.slice(at));return title;
  }
  return class OrbitCommands{
    constructor({items,onChange}){
      this.items=items;this.changed=onChange||(()=>{});
      const dialog=this.dialog=el('dialog');dialog.id='commandsDialog';dialog.setAttribute('aria-label','快捷搜索');
      const field=el('div','cmd-field'),input=this.input=el('input');
      input.id='commandQuery';input.type='text';input.autofocus=true;input.maxLength=120;
      input.placeholder='搜索功能、节点或地区';input.spellcheck=false;input.autocomplete='off';
      input.setAttribute('aria-label',input.placeholder);input.setAttribute('role','combobox');
      input.setAttribute('aria-autocomplete','list');input.setAttribute('aria-controls','commandResults');
      input.setAttribute('aria-expanded','false');
      this.clear=button('clear','清空搜索',icon('close'));
      const exit=button('exit','关闭快捷搜索',el('kbd','','Esc'));
      field.append(icon('search'),input,this.clear,exit);
      const list=this.list=el('div');list.id='commandResults';list.setAttribute('role','listbox');
      list.setAttribute('aria-label','搜索结果');list.tabIndex=-1;
      const track=this.track=el('div','cmd-track');track.setAttribute('role','presentation');list.append(track);
      const empty=this.empty=el('div','cmd-empty');
      this.emptyTitle=el('strong');this.reset=button('reset','显示全部结果','显示全部');
      empty.append(icon('search'),this.emptyTitle,this.reset);
      const foot=el('div','cmd-foot'),keys=el('div','cmd-keys');
      keys.setAttribute('aria-hidden','true');
      keys.append(el('kbd','','↑'),el('kbd','','↓'),el('span','','选择'),el('kbd','','Enter'),el('span','','打开'));
      const status=this.status=el('span','cmd-status');status.setAttribute('role','status');
      status.setAttribute('aria-atomic','true');
      foot.append(keys,status);dialog.append(field,list,empty,foot);document.body.append(dialog);
      this.resizer=new ResizeObserver(()=>{
        if(this.isOpen&&this.results?.length){this.reveal();this.paint(true)}
      });
      this.clear.onclick=this.reset.onclick=()=>{
        this.input.value='';this.filter();this.input.focus({preventScroll:true});
        OrbitMotion.change(field.querySelector('svg'));
      };
      exit.onclick=()=>this.close();
      input.addEventListener('compositionstart',()=>{this.composing=true});
      input.addEventListener('compositionend',()=>{this.composing=false;this.filter()});
      input.oninput=e=>{if(!this.composing&&!e.isComposing)this.filter()};
      dialog.onkeydown=e=>this.keydown(e);
      dialog.oncancel=e=>{e.preventDefault();if(!this.composing)this.close()};
      dialog.onclose=()=>{if(!this.isOpen)this.release()};
      dialog.onpointerdown=e=>{this.outside=this.backdrop(e)};
      dialog.onclick=e=>{if(this.outside&&this.backdrop(e))this.close()};
      list.onscroll=()=>this.paint();
      list.onmousedown=e=>{if(e.target.closest('[role=option]'))e.preventDefault()};
      list.onpointermove=e=>{
        if(e.pointerType!=='mouse'||e.buttons||this.composing)return;
        if(this.pointerX===e.clientX&&this.pointerY===e.clientY)return;
        this.pointerX=e.clientX;this.pointerY=e.clientY;
        const row=e.target.closest('[role=option]');
        if(row)this.choose(+row.dataset.index,false);
      };
      list.onclick=e=>{
        const row=e.target.closest('[role=option]');
        if(row&&!this.composing)this.invoke(+row.dataset.index);
      };
    }
    get isOpen(){return this.dialog.open}
    backdrop(e){
      if(e.target!==this.dialog)return false;
      const b=this.dialog.getBoundingClientRect();
      return e.clientX<b.left||e.clientX>b.right||e.clientY<b.top||e.clientY>b.bottom;
    }
    open(){
      if(this.isOpen){this.input.focus({preventScroll:true});return}
      this.source=entries(this.items());this.previous=document.activeElement;this.live=true;
      this.outside=this.composing=false;this.pointerX=this.pointerY=null;
      this.input.value='';
      this.dialog.showModal();this.filter();this.input.focus({preventScroll:true});
      this.resizer.observe(this.list);this.changed(true);
    }
    close(){
      if(this.isOpen)this.dialog.close();
      this.release();
    }
    release(){
      if(!this.live)return;
      this.live=false;this.resizer.disconnect();
      this.input.setAttribute('aria-expanded','false');this.input.removeAttribute('aria-activedescendant');
      this.input.value='';this.track.replaceChildren();this.status.textContent='';
      this.source=this.results=this.terms=null;
      const trigger=this.previous;this.previous=null;
      if(trigger?.isConnected&&document.activeElement===document.body)trigger.focus({preventScroll:true});
      this.changed(false);
    }
    refresh(){
      if(!this.isOpen)return;
      const active=this.results[this.selected]?.key;
      this.source=entries(this.items());this.filter(active);
    }
    filter(keep){
      if(!this.isOpen)return;
      this.terms=this.input.value.normalize('NFKC').toLowerCase().trim().split(/\s+/).filter(Boolean);
      this.results=matches(this.source,this.terms);
      const n=this.results.length;
      this.clear.hidden=!this.input.value;
      this.list.hidden=!n;this.empty.hidden=!!n;
      this.input.setAttribute('aria-expanded',String(n>0));
      this.emptyTitle.textContent=this.terms.length?'没有找到相关结果':'暂时没有可用功能';
      this.reset.hidden=!this.terms.length||!this.source.length;
      this.status.textContent=this.summary=n?n+' 项'+(this.terms.length?'匹配':'可用'):this.source.length?'试试地区名或节点编号':'Esc 关闭';
      this.track.style.setProperty('--cmd-size',n);
      this.selected=n?Math.max(0,keep?this.results.findIndex(x=>x.key===keep):0):-1;
      if(!keep)this.list.scrollTop=0;
      if(!n){this.input.removeAttribute('aria-activedescendant');this.track.replaceChildren();return}
      this.reveal();this.paint(true);
    }
    rowHeight(){return this.track.offsetHeight/this.results.length}
    reveal(){
      const h=this.rowHeight(),top=this.selected*h,list=this.list;
      if(top<list.scrollTop)list.scrollTop=top;
      else if(top+h>list.scrollTop+list.clientHeight)list.scrollTop=Math.ceil(top+h-list.clientHeight);
    }
    makeRow(i,h){
      const item=this.results[i],row=el('div','cmd-option');
      row.id='commandOption'+i;row.dataset.index=i;row.style.top=i*h+'px';
      row.setAttribute('role','option');row.setAttribute('aria-selected',String(i===this.selected));
      row.setAttribute('aria-posinset',i+1);row.setAttribute('aria-setsize',this.results.length);
      const box=el('i','cmd-icon'),copy=el('span','cmd-copy'),group=el('span','cmd-group',item.group);
      copy.append(highlight(item.label,this.terms));box.append(icon(item.icon));
      if(item.caption)copy.append(el('small','',item.caption));
      row.title=[item.label,item.caption,item.group].filter(Boolean).join(' · ');
      row.append(box,copy,group,icon('arrow'));return row;
    }
    paint(force=false){
      if(!this.isOpen||!this.results?.length)return;
      const n=this.results.length,h=this.rowHeight(),top=this.list.scrollTop;
      if(!h)return;
      const start=Math.max(0,Math.floor(top/h)-3),end=Math.min(n,Math.ceil((top+this.list.clientHeight)/h)+3);
      if(!force&&start===this.first&&end===this.end&&h===this.height)return;
      this.first=start;this.end=end;this.height=h;
      const rows=document.createDocumentFragment();
      // Keep the combobox's active descendant in the accessibility tree after a wheel scroll.
      if(this.selected<start)rows.append(this.makeRow(this.selected,h));
      for(let i=start;i<end;i++)rows.append(this.makeRow(i,h));
      if(this.selected>=end)rows.append(this.makeRow(this.selected,h));
      this.track.replaceChildren(rows);
      this.input.setAttribute('aria-activedescendant','commandOption'+this.selected);
    }
    choose(i,scroll=true){
      if(!this.isOpen||!this.results[i])return;
      if(i===this.selected){if(scroll)this.reveal();return}
      const old=this.selected;
      this.selected=i;
      if(this.status.textContent!==this.summary)this.status.textContent=this.summary;
      if(scroll)this.reveal();
      if(old<this.first||old>=this.end||i<this.first||i>=this.end)this.paint(true);
      else{
        document.getElementById('commandOption'+old)?.setAttribute('aria-selected','false');
        document.getElementById('commandOption'+i)?.setAttribute('aria-selected','true');
        this.input.setAttribute('aria-activedescendant','commandOption'+i);
      }
      if(scroll)OrbitMotion.change(document.getElementById('commandOption'+i)?.querySelector('.cmd-icon'),-3);
    }
    invoke(i){
      if(!this.isOpen||this.composing||!this.results[i])return;
      // Sessions and favourites can change while the menu is open. Resolve the same
      // local command again and never silently substitute a neighbouring result.
      const wanted=this.results[i],fresh=entries(this.items()).filter(x=>x.key===wanted.key);
      if(fresh.length!==1||this.source.filter(x=>x.key===wanted.key).length!==1){
        this.refresh();this.status.textContent='结果已变化，请重新选择';return;
      }
      const run=fresh[0].run;
      this.close();run();
    }
    keydown(e){
      e.stopPropagation();
      if(!this.isOpen||e.defaultPrevented||this.composing||e.isComposing||e.keyCode===229)return;
      if(e.key==='Escape'||(e.ctrlKey&&!e.altKey&&!e.metaKey&&!e.shiftKey&&e.code==='KeyK')){
        e.preventDefault();if(!e.repeat)this.close();return;
      }
      if(e.ctrlKey||e.metaKey||e.altKey||e.shiftKey||e.target!==this.input)return;
      if(e.key==='Enter'){
        e.preventDefault();if(e.repeat||this.selected<0)return;
        const h=this.rowHeight(),y=this.selected*h-this.list.scrollTop;
        if(y+h<=0||y>=this.list.clientHeight){
          this.reveal();this.paint();this.status.textContent='已定位，再按 Enter 打开';return;
        }
        this.invoke(this.selected);return;
      }
      const count=this.results.length;
      if(!count||!['ArrowDown','ArrowUp','PageDown','PageUp','Home','End'].includes(e.key))return;
      e.preventDefault();
      const step=Math.max(1,Math.floor(this.list.clientHeight/this.rowHeight()));
      const next={ArrowUp:(this.selected+count-1)%count,ArrowDown:(this.selected+1)%count,
        PageDown:Math.min(count-1,this.selected+step),PageUp:Math.max(0,this.selected-step),
        Home:0,End:count-1};
      this.choose(next[e.key]);
    }
  };
})();
