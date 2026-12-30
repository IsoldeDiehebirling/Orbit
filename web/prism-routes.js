'use strict';
window.PrismRoutes=function({root,cat,client,art,model,btn,make,icon,label,nice,view,go,action,popup,overlay,notify}){
  const $=s=>root.querySelector(s);
  const command=$('.pm-command'),pool=$('.pm-results'),palette=$('.pm-switcher'),preview=$('.pm-keypreview');
  const known={US:'美国 usa america',JP:'日本 日区 japan',HK:'香港 hongkong',TW:'台湾 taiwan',SG:'新加坡 singapore 狮城',KR:'韩国 korea',DE:'德国 germany',FR:'法国 france',CA:'加拿大 canada',GB:'英国 uk britain',AU:'澳大利亚 澳洲 australia',NL:'荷兰 netherlands'};
  const collator=new Intl.Collator('zh-CN',{numeric:true});
  const verge=window.PrismVergeFilter;
  function searchHint(field,quick=false){
    if(!verge)return;
    field.placeholder=quick?'搜索线路或城市 · 如 type=vless':'搜索线路、地区或订阅 · 如 香港 type=vless delay<150';
    field.title='用空格组合地区、协议与延迟，如 香港 type=vless delay<150。\n'+
      'delay<150 表示不超过 150 毫秒，delay>300 表示至少 300 毫秒。\n'+
      'delay=timeout 仅显示近 10 分钟测速超时或未测通的线路，未测速的线路不参与延迟筛选。';
    field.setAttribute('aria-description',field.title);
  }
  searchHint(command,true);
  const trim=v=>String(v||'').normalize('NFKC').toLocaleLowerCase().replace(/[\s\-_:·｜|.／/()[\]【】]+/gu,'');
  const shown=r=>nice(r.name)||r.name;
  const pile=(...items)=>items.filter(Boolean).join(' · ');
  const tick=()=>{const e=make('span','pm-check');e.innerHTML=icon('tick',12);return e};
  let results=[],index=0,mode='all',query='',sort='default',focusKey='',lineRows=[],previous='',previousQuick='',previousCard='',prevList='',overId='',cached=new Map();
  const tokens=new Map(),quickBox=make('div','pm-keyrange');
  let quickStart=0,lineStart=0;
  const quickAt=i=>quickBox.querySelector('[data-index="'+i+'"]');
  const quickStep=62,lineStep=71;
  const current=r=>!!(r.active||!model().s?.running&&r.id===model().profile?.id&&r.selected);
  function geo(r){
    if(!r)return null;
    if(!cached.has(r.key))cached.set(r.key,art.destination(r));
    return cached.get(r.key);
  }
  function match(r,parts){
    if(!parts.length)return true;
    const real=r.active&&model().dest;
    let record=tokens.get(r.key);
    if(!record||record.source!==r.source||record.live!==(real?.name||'')){
      const pt=real||geo(r),c=r.code||pt?.region;
      const data=[r.name,shown(r),r.protocol,r.transport,r.transport==='WebSocket'?'ws':'',r.source,c,pt?.name,c&&known[c],pt?.hint!=='地区示意'&&pt?.code].filter(Boolean);
      const value=trim(data.join(' ')),number=String(r.name.match(/\d+(?!.*\d)/u)?.[0]||'');
      record={value,number,c:trim(c),source:r.source,live:real?.name||''};tokens.set(r.key,record);
    }
    const {value,number,c}=record;
    return parts.every(q=>{
      const id=/^([a-z]{2})?(\d+)$/.exec(q);
      if(!id)return value.includes(q);
      if(id[1]&&c&&id[1]!==c)return false;
      if(!number)return !id[1]&&value.includes(q);
      return Number(id[2])===Number(number);
    });
  }
  const terms=q=>q.trim().split(/\s+/u).map(trim).filter(Boolean);
  function search(text){
    const filter=verge?.compile(text),parts=terms(filter?.plain??text);
    return {active:!!(parts.length||filter?.test),hint:filter?.hint,suffix:filter?.summary?' · '+filter.summary:'',
      accepts:r=>(!filter?.test||filter.test(r))&&match(r,parts)};
  }
  function includeFailedProbes(){
    const {s,rows}=model();
    if(!verge||!s?.running||s.uncertain)return;
    const picker=document.getElementById('testSite'),site=picker?.value,now=Date.now();
    const independent=site&&client.delays?.size&&client.siteReading;
    // Keep a reported failure distinct from no sample. The selected test
    // site takes precedence over a successful regional baseline.
    for(const r of rows)if(r.id===s.profileId&&r.available){
      if(r.baselineTimeout){r.ms=0;r.measure='评分基准'}
      if(!independent||r.ms>0&&r.measure!=='评分基准')continue;
      const sample=client.siteReading(r.name,site);
      if(sample?.delay===0&&Number.isSafeInteger(sample.at)&&sample.at>=s.startedAt&&sample.at<=now&&now-sample.at<600000){
        r.ms=0;r.measure=picker.selectedOptions[0]?.textContent||'独立测速';
      }
    }
  }
  function copy(r,variant){
    const pt=r.active&&model().dest?model().dest:geo(r),large=variant==='line',quick=variant==='quick',copy=make('span',large?'pm-colum':'pm-favcopy');
    const name=make('b'),title=make('span','pm-ell',shown(r));name.append(title);
    if(quick&&current(r))name.append(tick());
    const duplicate=variant==='fav'&&model().duplicates.has(shown(r));
    const lane=r.transport==='WebSocket'&&variant==='fav'?'WS':r.transport;
    const text=!r.available?r.reason||'暂不支持':duplicate?pile(lane,r.source):
      pile(pt?.name&&pt.name!==shown(r)?pt.name:'',lane,variant==='fav'?'':r.source,r.protocol);
    copy.append(name,make('small','pm-ell',text||r.source||'本地配置'));return copy;
  }
  function image(r,size=36,marked=false){
    const slot=make('span','pm-favimage'),pic=make('span','pm-portrait');pic.style.width=pic.style.height=size+'px';
    pic.append(art.badge(r.active&&model().dest?model().dest:geo(r),size,model().dark));slot.append(pic);if(marked)slot.append(tick());return slot;
  }
  function latency(r,cls='pm-lat'){
    const t=make('small',cls,r.ms>0?r.ms+' ms':r.ms===0?'未测通':'—');
    t.title=r.ms!=null?(r.measure||'当前测速站点')+(r.ms===0?' · 近 10 分钟测速超时或未测通':' · 近 10 分钟实测'):'暂无近期测速';return t;
  }
  function button(r,cls,variant){
    const b=btn(cls,'pick',pile(r.name,r.source,r.protocol,r.transport));
    b.dataset.key=r.key;
    b.title=pile(r.name,r.source,r.protocol,r.transport,r.available?geo(r)?.hint:r.reason);
    b.setAttribute('aria-disabled',String(!r.available));
    b.append(image(r,variant==='line'?40:36,variant==='fav'&&current(r)),copy(r,variant),latency(r,variant==='line'?'pm-ping':'pm-lat'));
    return b;
  }
  function star(r,cls='pm-line-star'){
    const pinned=r.pinned,b=btn(cls,'pin',(pinned?'取消固定 ':'固定到常用线路与托盘 ')+r.name);
    b.dataset.key=r.key;b.title=b.getAttribute('aria-label');b.innerHTML=icon('star',18);
    b.setAttribute('aria-pressed',String(pinned));b.disabled=!!client.pinJob||!model().s?.pinsSupported||!!model().busy||!pinned&&!r.available;return b;
  }
  const rank=r=>Number(!!r.available)*20+Number(r.pinned)*8+Number(current(r))*4+Number(r.id===model().profile?.id)*2+Number(r.selected);
  function suggested(rows){
    const selected=[],extras=[];
    for(const r of rows){
      if(!r.available)continue;
      if(r.pinned||current(r))selected.push(r);
      else if(extras.length<4)extras.push(r);
    }
    selected.sort((a,b)=>rank(b)-rank(a));
    return selected.length>=4?selected:selected.concat(extras.slice(0,4-selected.length));
  }
  function saved(){
    const {rows,profile,s,dark,loading,busy}=model(),box=$('.pm-faves');
    // A switch only changes the check mark. Keep the user's pinned shortcuts
    // under the same pointer target, including across subscription changes.
    const choice=new Set(suggested(rows)),order=new Map();
    for(const p of model().profiles)order.set(p.id,{group:order.size,pins:p.pins||[]});
    const fav=rows.filter(r=>choice.has(r)).sort((a,b)=>{
      if(a.pinned!==b.pinned)return Number(b.pinned)-Number(a.pinned);
      if(!a.pinned)return 0;
      const x=order.get(a.id),y=order.get(b.id);if(!x||!y)return 0;
      return x.group-y.group||x.pins.indexOf(a.name)-y.pins.indexOf(b.name);
    });
    const hash=JSON.stringify([dark,loading,busy,model().dest,profile?.id,s?.canImportOrbit4,s?.testing,s?.parallel,s?.runtimeMissing,s?.libraryClosed,fav.map(r=>[r.key,current(r),r.pinned,r.ms,r.source])]);
    if(hash===previous)return;previous=hash;
    const focused=box.contains(document.activeElement)?document.activeElement.dataset.key:null,top=box.scrollTop;
    box.replaceChildren();
    label($('.pm-quick .pm-label'),fav.length?'常用线路':loading?'读取线路中':profile?'管理线路':'快速开始');
    if(fav.length){
      for(const r of fav){
        const b=button(r,'pm-favorite','fav');b.setAttribute('aria-current',String(current(r)));
        if(r.pinned)b.dataset.pinned='1';box.append(b);
      }
      box.scrollTop=top;
      if(focused)[...box.children].find(b=>b.dataset.key===focused)?.focus({preventScroll:true});
      return;
    }
    const add=(name,act,g)=>{
      const b=btn('pm-shortlink',act,name);b.innerHTML=icon(g,18);b.append(name);
      b.disabled=!!busy&&!['origin','settings','advanced'].includes(act);box.append(b);
    };
    if(loading)return;
    if(s?.canImportOrbit4&&!profile&&!s.libraryClosed)add('导入星轨 4 配置','migrate','download');
    if(s?.libraryClosed)add('打开本机代理库','library','stack');
    if(s&&!profile&&!s.parallel&&!s.libraryClosed&&!s.runtimeMissing&&!s.fault)add('添加订阅或文件','add','plus');
    if(profile)add('管理代理与策略组','profiles','stack');
    if(s&&!s.testing&&!s.running&&!profile)add('只读监控','observer','pulse');
    add('设置地图起点','origin','origin');
  }
  function distance(a,b){
    if(!a||!b||a.approx)return null;
    const rad=Math.PI/180,dlat=(b.lat-a.lat)*rad,dlon=(b.lon-a.lon)*rad;
    const h=Math.sin(dlat/2)**2+Math.cos(a.lat*rad)*Math.cos(b.lat*rad)*Math.sin(dlon/2)**2;
    return Math.round(12742*Math.asin(Math.min(1,Math.sqrt(h))));
  }
  function scene(r,point,side=false){
    const {origin,dark,s}=model(),box=side?$('.pm-map-card'):preview,img=make('img','pm-cityimg'),area=make('div',side?'pm-cityscene':'pm-keysky');
    img.alt='';img.draggable=false;img.src=art.poster(point,dark);area.append(img);
    if(side){const x=btn('pm-city-done','closeCity','关闭');x.innerHTML=icon('close',16);area.append(x)}
    const body=make('div',side?'pm-citybody':'pm-keyinner'),title=make('div',side?'pm-cityhead':'pm-keyname'),name=point?.name||'位置未知';
    title.append(make(side?'h3':'strong','pm-ell',name),make(side?'span':'small','pm-ell',point?.hint||'无位置数据'));
    if(r.key)title.append(star(r,side?'pm-bookmark':'pm-line-star'));
    const facts=make('div',side?'pm-citymetrics':'pm-keyfacts'),d=distance(origin,point),clock=art.clock(point),tag=side?'small':'span';
    for(const [i,v] of [[clock?'当地时间':'节点协议',clock||r.protocol||'—'],[d!=null?'距'+(origin.name||'起点')+'约':origin?.approx?'当前起点':'实测延迟',d!=null?d.toLocaleString('en-US'):origin?.approx?origin.name+' · 示例':r.ms>0?r.ms+' ms':'—']]){
      const part=make('div'),val=make('b','pm-ell',v);
      if(i.startsWith('距'))val.append(make('i','',' km'));
      part.append(make(tag,'pm-ell',i),val);facts.append(part);
    }
    const from=make('div',side?'pm-citysource':'pm-keyfrom');from.append(make('span','pm-ell',r.source||'本机'),make('span','pm-ell',side?shown(r):pile(r.protocol,r.transport)));
    const isLive=!!r.active,another=s?.running&&r.id!==s.profileId;
    const act=btn(side?'pm-morecity':'pm-keyuse',side?'quick':'pick',side?'选择其他线路':!r.available?'暂不支持':isLive?'当前线路':another?'为此订阅预选':!s?.running||s?.mode==='direct'?(current(r)?'已预选':'预选此线路'):'切换到这条线路');
    act.textContent=act.getAttribute('aria-label');
    if(!side){act.dataset.key=r.key;act.disabled=!r.available||model().busy;if(current(r))act.insertAdjacentHTML('afterbegin',icon('tick',16))}
    else act.insertAdjacentHTML('beforeend',icon('chevron',14));
    body.append(title,facts,from,act);box.replaceChildren(area,body);
  }
  function city(){
    const {current:r,dest,dark,origin,busy}=model();
    if(!r||!dest){if(overlay()==='city')popup('');return}
    const sig=JSON.stringify([r.key,r.name,r.ms,r.pinned,dark,origin,dest,busy,!!client.pinJob,Math.floor(Date.now()/60000)]);
    if(sig!==previousCard){previousCard=sig;const old=$('.pm-map-card').contains(document.activeElement)&&document.activeElement.dataset.act;scene(r,dest,true);if(old)$('.pm-map-card [data-act="'+old+'"]')?.focus({preventScroll:true})}
  }
  function quickList(fromInput=false){
    const m=model(),q=command.value,filter=search(q),rows=m.rows;
    results=filter.active?rows.filter(filter.accepts).sort((a,b)=>rank(b)-rank(a)):suggested(rows);
    if(!filter.active&&!results.length)results=rows.slice(0,36);
    const curr=fromInput?-1:results.findIndex(r=>r.key===focusKey);
    index=Math.max(0,curr);if(fromInput)quickStart=0;
    $('.pm-keyclear').hidden=!q;palette.dataset.empty=String(!results.length);
    label($('.pm-keycount'),filter.active?results.length+' 条匹配线路'+filter.suffix:results.some(r=>r.available)?'常用线路':'全部线路');
    const sig=JSON.stringify([q,m.dark,m.dest,m.origin,m.loading,m.busy,!!client.pinJob,m.s?.libraryClosed,m.s?.parallel,results.length,results.slice(quickStart,quickStart+36).map(r=>[r.key,r.pinned,r.ms,r.source,current(r)])]);
    if(sig===previousQuick&&!fromInput)return;previousQuick=sig;
    const top=pool.scrollTop;pool.replaceChildren();quickBox.replaceChildren();overId='';
    if(!results.length){
      const box=make('div','pm-keyempty');
      box.append(make('strong','',m.loading?'正在读取线路':filter.hint||(filter.active?'没有找到匹配的线路':m.s?.libraryClosed?'代理库尚未打开':m.s?.parallel?'并行窗口不读取配置':'还没有可选线路')));
      if(!m.loading){
        const link=btn('pm-link',filter.active?'clearQuick':m.s?.libraryClosed?'library':m.s?.parallel?'advanced':'subs',filter.active?'清空搜索':m.s?.libraryClosed?'打开代理库':m.s?.parallel?'进入只读监控':'前往订阅');
        link.textContent=link.getAttribute('aria-label');box.append(link);
      }
      pool.append(box);preview.replaceChildren();command.removeAttribute('aria-activedescendant');return;
    }
    pool.append(quickBox);quickBox.style.height=(quickStep*results.length-2)+'px';pool.scrollTop=fromInput?0:top;paintQuick();
    mark(index,fromInput,true);
  }
  // A fixed-height virtual list allows direct first/last jumps without
  // creating every row between them. Keep the selected ARIA option alive.
  function paintQuick(){
    if(!results.length||!quickBox.isConnected)return;
    const length=results.length,visible=Math.max(6,Math.ceil(pool.clientHeight/quickStep));
    quickStart=length<=36?0:Math.min(length-1,Math.max(0,Math.floor(pool.scrollTop/quickStep)-5));
    const last=length<=36?length:Math.min(length,quickStart+visible+11);
    const indices=new Set();for(let i=quickStart;i<last;i++)indices.add(i);
    if(index>=0&&index<length)indices.add(index);
    for(const el of Array.from(quickBox.children)){
      const i=+el.dataset.index;
      if(indices.has(i)&&el.dataset.key===results[i].key)indices.delete(i);else el.remove();
    }
    for(const j of indices){
      const b=button(results[j],'pm-keymatch','quick');
      b.setAttribute('role','option');b.id='pmMatch'+j;b.tabIndex=-1;
      b.setAttribute('aria-selected',String(j===index));b.dataset.index=j;
      b.setAttribute('aria-posinset',String(j+1));b.setAttribute('aria-setsize',String(length));
      b.style.top=(j*quickStep)+'px';
      b.onpointermove=e=>{if(e.pointerType!=='touch'&&(e.movementX||e.movementY))mark(j,false)};
      const next=Array.from(quickBox.children).find(el=>+el.dataset.index>j);
      quickBox.insertBefore(b,next||null);
    }
  }
  function mark(i,reveal=true,force=false){
    if(!results.length)return;
    const n=(i+results.length)%results.length;
    if(!force&&index===n&&overId===results[n].key)return;
    quickAt(index)?.setAttribute('aria-selected','false');index=n;
    if(!quickAt(index)){pool.scrollTop=Math.max(0,index*quickStep-pool.clientHeight/2);paintQuick()}
    const row=results[n],el=quickAt(index);if(!el)return;
    focusKey=overId=row.key;el.setAttribute('aria-selected','true');command.setAttribute('aria-activedescendant',el.id);
    if(reveal)el.scrollIntoView({block:'nearest'});
    const prior=preview.contains(document.activeElement)?document.activeElement.dataset.act:'';
    scene(row,row.active&&model().dest?model().dest:geo(row));
    if(prior)preview.querySelector('[data-act="'+prior+'"]')?.focus({preventScroll:true});
  }
  function openQuick(){
    if(overlay()==='quick'){command.focus();return}
    previousQuick='';focusKey='';command.value='';popup('quick');quickList(true);command.focus({preventScroll:true});
  }
  command.oninput=()=>quickList(true);
  command.onkeydown=e=>{
    if(e.isComposing||e.keyCode===229)return;
    if(!['ArrowUp','ArrowDown','Enter','PageDown','PageUp'].includes(e.key))return;
    e.stopPropagation();e.preventDefault();
    if(e.key==='Enter'){if(!e.repeat&&results[index])action('pick',quickAt(index));return}
    const delta={ArrowUp:-1,ArrowDown:1,PageUp:-5,PageDown:5}[e.key];if(results.length)mark(index+delta);
  };
  pool.onscroll=()=>{if(overlay()==='quick')paintQuick()};
  function listStart(target,seed){
    lineStart=0;query=seed||'';mode='all';sort='default';prevList='';
    target.innerHTML='<div class="pm-find-tools"><label class="pm-searchbox">'+icon('search',20)+'<input type="search" autocomplete="off" spellcheck="false" placeholder="搜索线路、地区、订阅或协议" aria-label="筛选线路" maxlength="96"><button class="pm-xinput" aria-label="清空搜索" hidden>'+icon('close',12)+'</button></label>'+
      '<button class="pm-line-entry" data-act="lineCheck" aria-haspopup="dialog" hidden>'+icon('pulse',18)+'线路优选</button></div>'+
      '<div class="pm-filterbar"><div class="pm-scopes"></div><button class="pm-link" data-act="profiles">管理与测速 '+icon('popout',14)+'</button></div>'+
      '<div class="pm-listtop"><span aria-live="polite"></span><button class="pm-sort"></button></div><div class="pm-scroll pm-lines" tabindex="-1"><div class="pm-group pm-linesbox"></div></div>';
    const field=$('.pm-searchbox input'),clear=$('.pm-xinput'),scopes=$('.pm-scopes'),list=$('.pm-lines');
    searchHint(field);
    list.setAttribute('role','region');list.setAttribute('aria-label','线路列表，用上下方向键切换，Home 和 End 跳到首尾');
    field.value=query;field.oninput=()=>{query=field.value;updateList(true)};
    field.onkeydown=e=>{
      if(e.isComposing||e.keyCode===229)return;
      if(e.key==='Escape'&&field.value){e.stopPropagation();e.preventDefault();field.value='';field.oninput()}
      else if(e.key==='ArrowDown'||e.key==='Enter'){
        e.preventDefault();list.scrollTop=0;appendLines();$('.pm-lineitem')?.focus({preventScroll:true});
      }
    };
    clear.onclick=()=>{field.value='';field.oninput();field.focus()};
    for(const [id,title] of [['all','全部'],['saved','已固定'],['profile','当前配置'],['available','可用']]){
      const b=make('button','pm-scope',title);b.dataset.scope=id;b.onclick=()=>{mode=id;updateList(true)};scopes.append(b);
    }
    $('.pm-sort').onclick=()=>{sort=sort==='default'?'ms':sort==='ms'?'name':'default';updateList(true)};
    list.onscroll=()=>appendLines();
    list.onkeydown=e=>{
      if(e.altKey||e.ctrlKey||e.metaKey||e.shiftKey||!['ArrowUp','ArrowDown','Home','End','PageUp','PageDown'].includes(e.key))return;
      const line=e.target.closest('.pm-listed');if(!line)return;
      const delta=Math.max(1,Math.floor(list.clientHeight/lineStep));
      const move={ArrowUp:-1,ArrowDown:1,PageUp:-delta,PageDown:delta};
      const next=e.key==='Home'?0:e.key==='End'?lineRows.length-1:Math.max(0,Math.min(lineRows.length-1,+line.dataset.index+move[e.key]));
      e.preventDefault();const before=next*lineStep+2,after=before+lineStep;
      if(before<list.scrollTop)list.scrollTop=before;
      else if(after>list.scrollTop+list.clientHeight-25)list.scrollTop=after-list.clientHeight+25;
      appendLines();
      const row=list.querySelector('[data-index="'+next+'"]');if(!row)return;
      const btn=e.target.dataset.act==='pin'?row.lastElementChild:row.firstElementChild;
      (btn.disabled?row.firstElementChild:btn).focus({preventScroll:true});
    };
    updateList(true);
  }
  function appendLines(){
    const box=$('.pm-linesbox'),list=$('.pm-lines');if(!box||!lineRows.length)return;
    const length=lineRows.length,visible=Math.max(6,Math.ceil(list.clientHeight/lineStep));
    lineStart=length<=76?0:Math.min(length-1,Math.max(0,Math.floor(list.scrollTop/lineStep)-6));
    const last=length<=76?length:Math.min(length,lineStart+visible+13);
    const remaining=new Set();for(let k=lineStart;k<last;k++)remaining.add(k);
    for(const el of Array.from(box.children)){
      const k=+el.dataset.index;
      if(remaining.has(k)&&el.firstElementChild?.dataset.key===lineRows[k].key)remaining.delete(k);
      else if(!el.contains(document.activeElement))el.remove();
    }
    for(const k of remaining){
      const r=lineRows[k],wrap=make('div','pm-listed'),b=button(r,'pm-listrow pm-lineitem','line');
      b.setAttribute('aria-pressed',String(current(r)));
      b.setAttribute('aria-description','第 '+(k+1)+' 条，共 '+length+' 条线路');
      wrap.dataset.index=k;wrap.style.top=(k*lineStep)+'px';
      if(current(r))b.append(tick());
      if(!r.available)wrap.dataset.blocked='1';
      wrap.append(b,star(r));
      const next=Array.from(box.children).find(el=>+el.dataset.index>k);
      box.insertBefore(wrap,next||null);
    }
  }
  window.addEventListener('resize',()=>{if(view()==='routes')appendLines();if(overlay()==='quick')paintQuick()});
  function updateList(reset=false){
    if(view()!=='routes'||!$('.pm-lines'))return;
    const m=model(),filter=search(query);
    lineRows=m.rows.filter(r=>(mode==='all'||mode==='saved'&&r.pinned||mode==='profile'&&r.id===m.profile?.id||mode==='available'&&r.available)&&filter.accepts(r));
    const compareName=(a,b)=>collator.compare(shown(a),shown(b));
    if(verge)lineRows=verge.sortProxies(lineRows,sort==='ms'?1:sort==='name'?2:0,65536,undefined,compareName);
    else if(sort==='ms')lineRows.sort((a,b)=>(a.ms??Infinity)-(b.ms??Infinity));
    else if(sort==='name')lineRows.sort(compareName);
    for(const b of root.querySelectorAll('[data-scope]'))b.setAttribute('aria-pressed',String(mode===b.dataset.scope));
    $('.pm-xinput').hidden=!query;
    const sorting=$('.pm-sort');sorting.innerHTML=({default:'原始顺序',ms:'延迟从低到高',name:'名称顺序'})[sort]+icon('down',14);
    label($('.pm-listtop span'),lineRows.length+' 条线路'+filter.suffix+(m.loading?' · 读取中':''));
    if(reset)lineStart=0;
    const hash=JSON.stringify([m.dark,m.dest,m.s?.libraryClosed,m.s?.parallel,m.loading,m.busy,!!client.pinJob,query,sort,mode,lineRows.length,lineRows.slice(lineStart,lineStart+80).map(r=>[r.key,current(r),r.source,r.pinned,r.ms])]);
    if(hash===prevList&&!reset)return;prevList=hash;
    const list=$('.pm-lines'),box=$('.pm-linesbox'),focus=box.contains(document.activeElement)?document.activeElement.dataset:null,top=list.scrollTop;
    box.replaceChildren();box.classList.toggle('pm-ranged',!!lineRows.length);
    box.style.height=lineRows.length?(lineRows.length*lineStep)+'px':'';
    if(!lineRows.length){
      const block=make('div','pm-empty');block.append(make('h3','',m.loading?'正在读取线路':filter.hint||(query?'没有匹配的线路':mode==='saved'?'还没有固定线路':m.s?.libraryClosed?'代理库尚未打开':m.rows.length?'没有符合条件的线路':'还没有线路')));
      if(!m.loading){
        const link=btn('pm-link',m.rows.length?'allRoutes':'subs',m.rows.length?'显示全部线路':'前往订阅');link.textContent=link.getAttribute('aria-label');block.append(link);
      }
      box.append(block);
    }
    list.scrollTop=reset?0:top;appendLines();if(focus)Array.from(box.querySelectorAll('button')).find(b=>b.dataset.key===focus.key&&b.dataset.act===focus.act)?.focus({preventScroll:true});
  }
  function refresh(){
    includeFailedProbes();
    // The virtual list is unmounted when leaving Routes. Drop the old row
    // objects too, including the search index built for large subscriptions.
    if(view()!=='routes'&&prevList){
      lineRows=[];prevList=query='';lineStart=0;
      if(overlay()!=='quick'){cached.clear();tokens.clear()}
    }
    if(cached.size>Math.max(100,model().rows.length*1.8)){cached.clear();tokens.clear()}
    saved();if(view()==='routes')updateList();if(overlay()==='quick')quickList();else if(overlay()==='city')city();
  }
  function handle(act,b){
    switch(act){
      case 'quick':openQuick();break;
      case 'clearQuick':command.value='';quickList(true);command.focus();break;
      case 'showAllQuick':{const q=command.value;popup('');go('routes',q);break}
      case 'cancelQuick':case 'closeCity':popup('');break;
      case 'city':previousCard='';popup('city');city();$('.pm-city-done')?.focus({preventScroll:true});break;
      case 'allRoutes':go('routes','');break;
      case 'pick':{
        const key=b?.dataset.key;if(!key)return true;
        const row=model().rows.find(r=>r.key===key);
        if(row&&!row.available){notify(row.reason||'这条线路暂不可用','warn');break}
        const close=overlay()==='quick';if(close)popup('');
        const res=cat.choose(key);
        if(res==='same'&&view()==='home'&&!close&&model().dest&&current(row||{}))handle('city');
        break
      }
      case 'pin':cat.pin(b.dataset.key);break;
      default:return false;
    }
    return true;
  }
  function release(){
    cached.clear();tokens.clear();quickBox.replaceChildren();results=[];lineRows=[];previous=previousQuick=previousCard=prevList='';command.value='';pool.replaceChildren();preview.replaceChildren();$('.pm-map-card').replaceChildren();
  }
  function clearQuick(){
    command.value='';focusKey=previousQuick=overId='';index=quickStart=0;results=[];
    if(view()!=='routes'||!query.trim()){tokens.clear();cached.clear()}
    quickBox.replaceChildren();pool.replaceChildren();preview.replaceChildren();command.removeAttribute('aria-activedescendant');
  }
  return {refresh,handle,listStart,release,clearQuick,search};
};

