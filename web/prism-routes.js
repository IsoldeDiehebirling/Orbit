'use strict';
window.PrismRoutes=function({root,cat,client,art,model,btn,make,icon,label,nice,view,go,action,popup,overlay,notify,getRanker,canCompare,compareLines}){
  const $=s=>root.querySelector(s);
  const command=$('.pm-command'),pool=$('.pm-results'),palette=$('.pm-switcher'),preview=$('.pm-keypreview');
  const known={US:'美国 usa america',JP:'日本 日区 japan',HK:'香港 hongkong',TW:'台湾 taiwan',SG:'新加坡 singapore 狮城',KR:'韩国 korea',DE:'德国 germany',FR:'法国 france',CA:'加拿大 canada',GB:'英国 uk britain',AU:'澳大利亚 澳洲 australia',NL:'荷兰 netherlands'};
  const collator=new Intl.Collator('zh-CN',{numeric:true});
  const compareLabel=collator.compare;
  const verge=window.PrismVergeFilter;
  function searchHint(field,quick=false){
    if(!verge)return;
    field.placeholder=quick?'搜索线路或城市':'搜索线路或地区';
    field.title='可以搜索线路、地区或订阅，用空格组合条件，如 香港 type=vless delay<150。\n'+
      'delay<150 表示不超过 150 毫秒，delay>300 表示至少 300 毫秒。\n'+
      'delay=timeout 仅显示近 10 分钟测速超时或未测通的线路，未测速的线路不参与延迟筛选。';
    field.setAttribute('aria-description',field.title);
  }
  searchHint(command,true);
  const quickKeys=$('.pm-keyfoot div'),quickAction=make('span','pm-qaction');
  quickKeys.replaceChildren(make('span','','↑ ↓'),'选择',make('span','','↵'),quickAction);
  command.setAttribute('aria-keyshortcuts','ArrowUp ArrowDown PageUp PageDown Control+Home Control+End Enter');
  function quickState(r){
    const {s}=model();
    if(!r.available)return '';
    if(r.active)return '当前';
    return r.selected&&(!s?.running||s.mode==='direct'||r.id!==s.profileId)?'预选':'';
  }
  const trim=v=>String(v||'').normalize('NFKC').toLocaleLowerCase().replace(/[\s\-_:·｜|.／/()[\]【】]+/gu,'');
  const regionTerms=new Map(Object.entries(known).map(([code,text])=>[code,trim(text)]));
  const shown=r=>nice(r.name)||r.name;
  const pile=(...items)=>items.filter(Boolean).join(' · ');
  const tick=()=>{const e=make('span','pm-check');e.innerHTML=icon('tick',12);return e};
  let results=[],index=0,mode='all',query='',sort='default',focusKey='',lineRows=[],previous='',previousQuick='',previousCard='',prevList='',overId='',cached=new Map();
  const tokens=new Map(),quickBox=make('div','pm-keyrange');
  const painted=new WeakMap();
  let nameOrder=null,previewStamp='';
  let quickStart=0,lineStart=0,returnFilter=null;
  // Keep batch medians separate from the live baseline used in other views.
  let evidence=new Map(),source='',expires=0;
  const proof=item=>JSON.stringify([item.row.revision,item.at,item.score,item.delay,item.reason]);
  function clearEvidence(){
    evidence.clear();source='';clearTimeout(expires);expires=0;
  }
  function recommendations(){
    clearEvidence();
    const data=getRanker().rank();
    source=data.source;
    const now=Date.now();let deadline=Infinity;
    for(const item of data.rows)if(item.eligible){
      evidence.set(item.row.key,item);
      // Re-evaluate at both possible expiration boundaries. The scorer
      // decides which samples still qualify, independent of translated labels.
      deadline=Math.min(deadline,item.at+(now-item.at<300000?300000:900001));
    }
    if(evidence.size)expires=setTimeout(()=>updateList(),Math.max(100,deadline-Date.now()+1));
    return data;
  }
  const quickAt=i=>quickBox.querySelector('[data-index="'+i+'"]');
  const quickStep=62,lineStep=71;
  const current=r=>!!(r.active||!model().s?.running&&r.id===model().profile?.id&&r.selected);
  function geo(r){
    if(!r)return null;
    if(!cached.has(r.key))cached.set(r.key,art.destination(r));
    return cached.get(r.key);
  }
  function lineNumber(name){
    const n=name.match(/\d+(?!.*\d)/u)?.[0];
    return n==null?null:Number(n);
  }
  function match(r,parts){
    if(!parts.length)return true;
    const real=r.active&&model().dest;
    let record=tokens.get(r.key);
    if(!record||record.source!==r.source||record.live!==real?.name||record.region!==real?.region||
      record.code!==real?.code||record.hint!==real?.hint){
      // These exact country aliases are already part of the full text below.
      // A hit needs neither a map lookup nor a per-node index allocation.
      if(parts.length===1&&parts[0].id==null&&regionTerms.get(r.code)?.includes(parts[0].text))return true;
      const number=lineNumber(r.name);
      // A pasted JP02 can reject nearly every label by its number alone.
      // Leave city inference and full text indexing to ambiguous matches.
      if(parts.length===1&&parts[0].id!=null){
        const {region,id}=parts[0];
        if(number==null&&region)return false;
        if(number!=null){
          if(number!==id)return false;
          if(!region)return true;
          if(r.code){const c=trim(r.code);return !c||c===region}
        }
      }
      const pt=real||geo(r),c=r.code||pt?.region;
      const data=[r.name,shown(r),r.protocol,r.transport,r.transport==='WebSocket'?'ws':'',r.source,c,pt?.name,c&&known[c],pt?.hint!=='地区示意'&&pt?.code].filter(Boolean);
      const value=trim(data.join(' '));
      record={value,number,c:trim(c),source:r.source,
        live:real?.name,region:real?.region,code:real?.code,hint:real?.hint};tokens.set(r.key,record);
    }
    const {value,number,c}=record;
    for(const part of parts){
      if(part.region&&c&&part.region!==c)return false;
      if(part.id!=null&&number!=null){if(part.id!==number)return false}
      else if(part.region||!value.includes(part.text))return false;
    }
    return true;
  }
  // Parse JP02 / numeric suffixes once per input, not once per candidate.
  const terms=q=>q.trim().split(/\s+/u).map(trim).filter(Boolean).map(text=>{
    const id=/^([a-z]{2})?(\d+)$/.exec(text);
    return {text,region:id?.[1],id:id?Number(id[2]):null};
  });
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
  function routeTitle(name,title){
    // Retain the distinguishing number when a provider uses a long shared prefix.
    if(title.textContent.length<=12)return;
    const suffix=title.textContent.match(/[-\s·#_]*\d{1,6}$/u)?.[0];
    if(!suffix||suffix.length>9||suffix.length>=title.textContent.length)return;
    title.textContent=title.textContent.slice(0,-suffix.length);
    name.append(make('span','pm-route-id',suffix));
  }
  function copy(r,variant){
    const pt=r.active&&model().dest?model().dest:geo(r),large=variant==='line',quick=variant==='quick',copy=make('span',large?'pm-colum':'pm-favcopy');
    const name=make('b'),title=make('span','pm-ell',shown(r));name.append(title);
    if(large||quick)routeTitle(name,title);
    if(quick){
      const state=quickState(r);
      if(state)name.append(make('span','pm-qstate',state));
    }
    const duplicate=variant==='fav'&&model().duplicates.has(shown(r));
    const lane=r.transport==='WebSocket'&&variant==='fav'?'WS':r.transport;
    const place=pt?.name&&!shown(r).startsWith(pt.name)?pt.name:'';
    const text=!r.available?r.reason||'暂不支持':large?pile(place,r.source,r.protocol,lane):quick?pile(r.source,r.protocol,lane,place):duplicate?pile(lane,r.source):
      pile(pt?.name&&pt.name!==shown(r)?pt.name:'',lane,variant==='fav'?'':r.source,r.protocol);
    const plain=variant==='fav'&&root.dataset.simple==='1'&&r.available;
    const subtitle=plain?(duplicate?r.source:place||r.source):text;
    copy.append(name,make('small','pm-ell',subtitle||r.source||'本地配置'));
    if(large){
      const place=pt?.name!==shown(r)?pt?.name:'';
      const detail=r.available?pile(place,lane):r.reason||'暂不支持';
      if(detail)copy.append(make('small','pm-ell pm-line-detail',detail));
    }
    return copy;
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
    b.append(image(r,variant==='line'?40:36,variant==='fav'&&current(r)),copy(r,variant));
    if(variant==='line'){
      const item=evidence.get(r.key),delay=latency(r,'pm-ping');
      if(item){
        const detail=pile(source,item.reason,item.score+' 分');
        b.dataset.proof=proof(item);
        b.title=pile(b.title,detail);
        delay.title=detail;
        const note=b.querySelector('.pm-colum small');
        note.textContent=pile(item.ok+'/'+item.samples+' 通过',r.source);
        const large=b.querySelector('.pm-line-detail')||make('small','pm-ell pm-line-detail');
        large.textContent=pile(item.score+' 分','波动 '+item.jitter+' ms',r.protocol);
        if(!large.parentNode)b.querySelector('.pm-colum').append(large);
      }
      delay.dataset.reading=r.ms>0?'sample':r.ms===0?'timeout':'none';
      if(r.ms>0)delay.dataset.band=r.ms>=400?'slow':r.ms>150?'mid':'fast';
      else if(r.ms==null&&r.available)delay.textContent='未测';
      b.append(make('span','pm-line-source pm-ell',r.source||'本地配置'),
        make('span','pm-line-protocol pm-ell',item?item.ok+' / '+item.samples:r.protocol||'—'),delay);
    }else if(variant==='quick'){
      const delay=latency(r);
      delay.dataset.band=!r.available?'blocked':r.ms>0?r.ms>=400?'slow':r.ms>150?'mid':'fast':r.ms===0?'timeout':'none';
      if(!r.available){delay.textContent='不可用';delay.title=r.reason||'暂不支持'}
      else if(r.ms==null)delay.textContent='未测';
      if(r.active)b.setAttribute('aria-current','true');
      b.setAttribute('aria-label',pile(r.name,r.source,r.protocol,r.transport,quickState(r),delay.textContent,!r.available&&r.reason));
      b.append(delay);
    }else b.append(latency(r));
    return b;
  }
  function star(r,cls='pm-line-star'){
    const pinned=r.pinned,b=btn(cls,'pin',(pinned?'取消固定 ':'固定到常用线路与托盘 ')+r.name);
    b.dataset.key=r.key;b.title=b.getAttribute('aria-label');b.innerHTML=icon('star',18);
    b.setAttribute('aria-pressed',String(pinned));b.disabled=!!client.pinJob||!model().s?.pinsSupported||!!model().busy||!pinned&&!r.available;return b;
  }
  const rank=r=>Number(!!r.available)*20+Number(r.pinned)*8+Number(current(r))*4+Number(r.id===model().profile?.id)*2+Number(r.selected);
  // Catalog keys live for one profile revision. Cache only their original
  // sequence and permutation, never the rows or any latency/selection state.
  // A stable name sort commutes with filtering, even for duplicate labels.
  function sameOrder(rows){
    return nameOrder&&rows.length===nameOrder.keys.length&&rows.every((r,i)=>r.key===nameOrder.keys[i]);
  }
  function byName(rows){
    if(rows.length<2)return rows;
    if(!sameOrder(rows)){
      const labels=rows.map(shown),positions=Array.from(rows.keys());
      const compare=(a,b)=>compareLabel(labels[a],labels[b]);
      const sorted=verge?verge.sortProxies(positions,2,65536,undefined,compare):positions.sort(compare);
      nameOrder={keys:rows.map(r=>r.key),positions:sorted};
    }
    return nameOrder.positions.map(i=>rows[i]);
  }
  // Keep visible cells when only the query changes. The key covers immutable
  // node labels. Include all volatile fields used in text, actions and badges.
  function cellStamp(r,quick){
    const m=model(),item=!quick&&evidence.get(r.key);
    return JSON.stringify([r.key,m.dark,r.active&&m.dest,r.source,r.ms,r.measure,
      quick?quickState(r):[current(r),r.pinned,m.busy,!!client.pinJob,m.s?.pinsSupported,
        item&&[source,proof(item),item.ok,item.samples,item.jitter]]]);
  }
  function insertAt(box,el,index){
    let next=box.lastElementChild;
    while(next&&+next.dataset.index>index)next=next.previousElementSibling;
    box.insertBefore(el,next?next.nextElementSibling:box.firstElementChild);
  }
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
    const hash=JSON.stringify([dark,root.dataset.simple,loading,busy,model().dest,profile?.id,s?.canImportOrbit4,s?.testing,s?.parallel,s?.runtimeMissing,s?.libraryClosed,fav.map(r=>[r.key,current(r),r.pinned,r.ms,r.source])]);
    if(hash===previous)return;previous=hash;
    const focused=box.contains(document.activeElement)?document.activeElement.dataset.key:null,top=box.scrollTop;
    box.replaceChildren();
    label($('.pm-quick .pm-label'),fav.length?'快捷切换':loading?'读取线路中':profile?'管理线路':'快速开始');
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
    if(!side){
      const state=quickState(r),route=make('span','pm-qroute'),name=make('span','pm-ell',shown(r));
      route.append(name);routeTitle(route,name);route.title=r.name;area.append(route);
      // Only the blue highlight follows the cursor. The badge denotes the actual choice.
      if(state==='预选'){
        act.textContent='已预选';act.setAttribute('aria-label','已预选');
        act.insertAdjacentHTML('afterbegin',icon('tick',16));
      }
      act.dataset.chosen=String(!!state);
      quickAction.textContent=!r.available?'不可用':state?'确认':another||!s?.running||s.mode==='direct'?'预选':'切换';
    }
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
    const describe=r=>r&&[r.key,r.pinned,r.ms,r.measure,r.source,r.available,r.reason,r.transport,r.protocol,quickState(r)];
    const sig=JSON.stringify([q,m.dark,m.dest,m.origin,m.loading,m.busy,!!client.pinJob,m.s?.libraryClosed,m.s?.parallel,
      m.s?.profileId,m.s?.mode,m.s?.running,m.s?.pinsSupported,Math.floor(Date.now()/60000),results.length,describe(results[index]),results.slice(quickStart,quickStart+36).map(describe)]);
    if(sig===previousQuick&&!fromInput)return;previousQuick=sig;
    const inPool=pool.contains(document.activeElement),inPreview=preview.contains(document.activeElement);
    const top=pool.scrollTop;overId='';
    if(!results.length){
      pool.replaceChildren();quickBox.replaceChildren();previewStamp='';
      const box=make('div','pm-keyempty');
      const lens=make('span','pm-qlens');lens.innerHTML=icon(filter.active?'search':'globe',28);box.append(lens);
      box.append(make('strong','',m.loading?'正在读取线路':filter.hint||(filter.active?'没有找到匹配的线路':m.s?.libraryClosed?'代理库尚未打开':m.s?.parallel?'并行窗口不读取配置':'还没有可选线路')));
      if(!m.loading){
        if(filter.active&&!filter.hint)box.append(make('small','','试试地区、订阅名称或协议，如 type=vless'));
        const link=btn('pm-link',filter.active?'clearQuick':m.s?.libraryClosed?'library':m.s?.parallel?'advanced':'subs',filter.active?'清空搜索':m.s?.libraryClosed?'打开代理库':m.s?.parallel?'进入只读监控':'前往订阅');
        link.textContent=link.getAttribute('aria-label');box.append(link);
      }
      pool.append(box);preview.replaceChildren();command.removeAttribute('aria-activedescendant');
      focusKey='';if(inPool||inPreview)command.focus({preventScroll:true});return;
    }
    if(quickBox.parentElement!==pool)pool.replaceChildren(quickBox);
    quickBox.style.height=(quickStep*results.length-2)+'px';pool.scrollTop=fromInput?0:top;paintQuick(true);
    mark(index,fromInput,true);
    if(inPool||inPreview&&!preview.contains(document.activeElement))command.focus({preventScroll:true});
  }
  // A fixed-height virtual list allows direct first/last jumps without
  // creating every row between them. Keep the selected ARIA option alive.
  function paintQuick(refresh=false){
    if(!results.length||!quickBox.isConnected)return;
    const length=results.length,visible=Math.max(6,Math.ceil(pool.clientHeight/quickStep));
    quickStart=length<=36?0:Math.min(length-1,Math.max(0,Math.floor(pool.scrollTop/quickStep)-5));
    const last=length<=36?length:Math.min(length,quickStart+visible+11);
    const indices=new Set();for(let i=quickStart;i<last;i++)indices.add(i);
    if(index>=0&&index<length)indices.add(index);
    for(const el of Array.from(quickBox.children)){
      const i=+el.dataset.index;
      if(indices.has(i)&&el.dataset.key===results[i].key&&(!refresh||painted.get(el)===cellStamp(results[i],true))){
        indices.delete(i);
        if(refresh){
          if(el.getAttribute('aria-selected')!==String(i===index))el.setAttribute('aria-selected',String(i===index));
          if(el.getAttribute('aria-setsize')!==String(length))el.setAttribute('aria-setsize',String(length));
        }
      }else el.remove();
    }
    for(const j of indices){
      const b=button(results[j],'pm-keymatch','quick');
      b.setAttribute('role','option');b.id='pmMatch'+j;b.tabIndex=-1;
      b.setAttribute('aria-selected',String(j===index));b.dataset.index=j;
      b.setAttribute('aria-posinset',String(j+1));b.setAttribute('aria-setsize',String(length));
      b.style.top=(j*quickStep)+'px';
      b.onpointermove=e=>{if(e.pointerType!=='touch'&&(e.movementX||e.movementY))mark(j,false)};
      painted.set(b,cellStamp(results[j],true));
      insertAt(quickBox,b,j);
    }
  }
  function mark(i,reveal=true,force=false){
    if(!results.length)return;
    const n=(i+results.length)%results.length;
    if(!force&&index===n&&overId===results[n].key){
      if(reveal)quickAt(n)?.scrollIntoView({block:'nearest'});return;
    }
    quickAt(index)?.setAttribute('aria-selected','false');index=n;
    if(!quickAt(index)){pool.scrollTop=Math.max(0,index*quickStep-pool.clientHeight/2);paintQuick()}
    const row=results[n],el=quickAt(index);if(!el)return;
    focusKey=overId=row.key;el.setAttribute('aria-selected','true');command.setAttribute('aria-activedescendant',el.id);
    if(reveal)el.scrollIntoView({block:'nearest'});
    const m=model(),stamp=JSON.stringify([cellStamp(row,true),row.pinned,current(row),!!client.pinJob,
      m.origin,m.busy,m.s?.running,m.s?.profileId,m.s?.mode,m.s?.pinsSupported,Math.floor(Date.now()/60000)]);
    if(previewStamp===stamp&&preview.firstElementChild)return;
    previewStamp=stamp;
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
    if(e.ctrlKey&&!e.altKey&&!e.shiftKey&&['Home','End'].includes(e.key)){
      e.preventDefault();e.stopPropagation();mark(e.key==='Home'?0:results.length-1);return;
    }
    if(!['ArrowUp','ArrowDown','Enter','PageDown','PageUp'].includes(e.key))return;
    e.stopPropagation();e.preventDefault();
    if(e.key==='Enter'){if(!e.repeat&&results[index])action('pick',quickAt(index));return}
    if(e.key.startsWith('Page')){
      const page=Math.max(1,Math.floor(pool.clientHeight/quickStep));
      mark(Math.min(results.length-1,Math.max(0,index+(e.key==='PageUp'?-page:page))));
    }else mark(index+(e.key==='ArrowUp'?-1:1));
  };
  pool.onscroll=()=>{if(overlay()==='quick')paintQuick()};
  function listStart(target,seed){
    clearEvidence();lineStart=0;returnFilter=null;query=seed||'';mode='all';sort='default';prevList='';
    target.innerHTML='<div class="pm-find-tools"><label class="pm-searchbox">'+icon('search',20)+'<input type="search" autocomplete="off" spellcheck="false" placeholder="搜索线路" aria-label="筛选线路" aria-keyshortcuts="Control+f" maxlength="96"><kbd aria-hidden="true">Ctrl F</kbd><button class="pm-xinput" aria-label="清空搜索" hidden>'+icon('close',12)+'</button></label>'+
      '<button class="pm-rank-settings" data-act="smart" aria-haspopup="dialog" hidden>'+icon('switches',17)+'<span class="pm-ell"></span></button>'+
      '<button class="pm-line-entry" data-act="lineCheck" aria-haspopup="dialog" hidden>'+icon('pulse',18)+'<span>线路测速</span></button></div>'+
      '<div class="pm-filterbar"><div class="pm-scopes"></div><button class="pm-sort"></button><button class="pm-link" data-act="profiles">高级管理 '+icon('popout',14)+'</button></div>'+
      '<div class="pm-listtop"><div class="pm-listcount"><span aria-live="polite"></span><button type="button" class="pm-locate" hidden></button></div><em>配置来源</em><em class="pm-meta-kind">协议</em><em class="pm-meta-delay">延迟</em><em>固定</em></div>'+
      '<div class="pm-scroll pm-lines" tabindex="-1"><div class="pm-group pm-linesbox"></div></div>';
    const field=$('.pm-searchbox input'),clear=$('.pm-xinput'),scopes=$('.pm-scopes'),list=$('.pm-lines');
    searchHint(field);
    list.setAttribute('role','region');list.setAttribute('aria-label','线路列表，用上下方向键切换，Home 和 End 跳到首尾');
    const changed=()=>{returnFilter=null;updateList(true)};
    field.value=query;field.oninput=()=>{query=field.value;changed()};
    field.onkeydown=e=>{
      if(e.isComposing||e.keyCode===229)return;
      if(e.key==='Escape'&&field.value){e.stopPropagation();e.preventDefault();field.value='';field.oninput()}
      else if(e.key==='ArrowDown'||e.key==='Enter'){
        e.preventDefault();list.scrollTop=0;appendLines();$('.pm-lineitem')?.focus({preventScroll:true});
      }
    };
    clear.onclick=()=>{field.value='';field.oninput();field.focus()};
    $('.pm-locate').onclick=()=>{
      if(returnFilter){
        const saved=returnFilter;returnFilter=null;
        mode=saved.mode;field.value=query=saved.query;
        updateList(true);list.scrollTop=saved.top;appendLines();
        field.focus({preventScroll:true});return;
      }
      // This is navigation only. Locating a row must never select a proxy.
      const row=model().rows.find(current);if(!row)return;
      if(!lineRows.some(r=>r.key===row.key)){
        returnFilter={query,mode,top:list.scrollTop};
        mode='all';field.value=query='';updateList(true);
      }
      const index=lineRows.findIndex(r=>r.key===row.key);if(index<0)return;
      list.scrollTop=Math.max(0,index*lineStep-(list.clientHeight-lineStep)/2);
      appendLines();
      const hit=list.querySelector('[data-index="'+index+'"] .pm-lineitem');
      hit?.focus({preventScroll:true});
    };
    for(const [id,title] of [['all','全部'],['best','推荐'],['saved','已固定'],['profile','当前配置'],['available','可用']]){
      const b=make('button','pm-scope',title);b.dataset.scope=id;
      if(id==='best')b.title='按选线范围和评分偏好，比较实测成功率、延迟和波动';
      b.onclick=()=>{if(mode!==id){if(id==='best')sort='default';mode=id;changed()}};scopes.append(b);
    }
    $('.pm-sort').onclick=()=>{sort=sort==='default'?'ms':sort==='ms'?'name':'default';changed()};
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
  function describeLine(b,r,k,length){
    const measure=b.querySelector('.pm-ping');
    const text=pile('第 '+(k+1)+' 条，共 '+length+' 条线路',
      !r.available?r.reason:b.dataset.proof?measure.title:r.ms>0?'延迟 '+measure.textContent:measure.title);
    if(b.getAttribute('aria-description')!==text)b.setAttribute('aria-description',text);
  }
  function appendLines(refresh=false,firstHeight=0){
    const box=$('.pm-linesbox'),list=$('.pm-lines');if(!box||!lineRows.length)return;
    const length=lineRows.length,visible=Math.max(6,Math.ceil((firstHeight||list.clientHeight)/lineStep));
    lineStart=firstHeight||length<=76?0:Math.min(length-1,Math.max(0,Math.floor(list.scrollTop/lineStep)-6));
    const last=length<=76?length:Math.min(length,lineStart+visible+13);
    const remaining=new Set();for(let k=lineStart;k<last;k++)remaining.add(k);
    const slots=refresh?new Map():null;
    if(slots)for(const k of remaining)slots.set(lineRows[k].key,k);
    let shifted=false;
    for(const el of Array.from(box.children)){
      const old=+el.dataset.index,key=el.firstElementChild?.dataset.key;
      const k=refresh?slots.get(key):old;
      if(remaining.has(k)&&key===lineRows[k].key&&
        (!refresh||painted.get(el)===cellStamp(lineRows[k],false))){
        remaining.delete(k);
        if(k!==old){el.dataset.index=k;el.style.top=(k*lineStep)+'px';shifted=true}
        if(refresh)describeLine(el.firstElementChild,lineRows[k],k,length);
      }else if(refresh||!el.contains(document.activeElement))el.remove();
    }
    if(shifted){
      // Reuse cells across sorting and filtering. Match DOM order to their
      // new positions so native Tab navigation also follows the visual order.
      let at=box.firstElementChild;
      for(const el of Array.from(box.children).sort((a,b)=>a.dataset.index-b.dataset.index)){
        if(el===at)at=at.nextElementSibling;else box.insertBefore(el,at);
      }
    }
    for(const k of remaining){
      const r=lineRows[k],wrap=make('div','pm-listed'),b=button(r,'pm-listrow pm-lineitem','line');
      b.setAttribute('aria-pressed',String(current(r)));
      describeLine(b,r,k,length);
      wrap.dataset.index=k;wrap.style.top=(k*lineStep)+'px';
      if(current(r))b.append(tick());
      if(!r.available)wrap.dataset.blocked='1';
      wrap.append(b,star(r));
      painted.set(wrap,cellStamp(r,false));
      insertAt(box,wrap,k);
    }
  }
  window.addEventListener('resize',()=>{if(view()==='routes')appendLines();if(overlay()==='quick')paintQuick()});
  function updateList(reset=false){
    const list=$('.pm-lines');
    if(view()!=='routes'||!list)return;
    // Typing and sorting at the top need one layout. Measure before touching
    // the toolbar and avoid forcing layout again on the outgoing rows.
    const firstHeight=reset&&prevList&&!list.scrollTop?list.clientHeight:0;
    const m=model(),filter=search(query),best=mode==='best';
    const data=best?recommendations():null;
    if(!best)clearEvidence();
    const compare=best&&canCompare()&&!client.private&&!m.s?.private;
    const check=$('.pm-line-entry');
    const settings=$('.pm-rank-settings'),show=best&&!client.private&&!m.s?.private&&!m.s?.readOnly&&!!m.s?.profiles?.length;
    if(settings.hidden===show)settings.hidden=!show;
    if(show){
      const text=data.modeLabel+' · '+data.scopeLabel;
      label(settings.querySelector('span'),text);
      if(settings.title!=='推荐偏好 · '+text){
        settings.title='推荐偏好 · '+text;settings.setAttribute('aria-label',settings.title);
      }
    }
    const disabled=!!(compare&&(data.paused||!data.scopeCount));
    if(check.disabled!==disabled)check.disabled=disabled;
    label(check.querySelector('span'),compare?'三轮测速':'线路测速');
    const testHint=compare?'先选线路，再开始三轮对比。检测期间保持当前连接。':'先选线路，再开始测速。可快速检测或对比三轮。';
    if(check.title!==testHint)check.title=testHint;
    const action=compare?'compareRecommended':'lineCheck';
    if(check.dataset.act!==action)check.dataset.act=action;
    label($('.pm-meta-kind'),best?'检测通过':'协议');
    label($('.pm-meta-delay'),best?'中位延迟':'延迟');
    const candidates=best?Array.from(evidence.values(),item=>({...item.row,ms:item.delay})):m.rows;
    const accepts=r=>(best||mode==='all'||mode==='saved'&&r.pinned||mode==='profile'&&r.id===m.profile?.id||mode==='available'&&r.available)&&filter.accepts(r);
    if(sort==='name'&&sameOrder(candidates)){
      lineRows=[];
      for(const i of nameOrder.positions)if(accepts(candidates[i]))lineRows.push(candidates[i]);
    }else{
      lineRows=candidates.filter(accepts);
      if(sort==='name')lineRows=byName(lineRows);
      else if(sort==='ms')lineRows=verge?verge.sortProxies(lineRows,1,65536):lineRows.sort((a,b)=>(a.ms??Infinity)-(b.ms??Infinity));
    }
    for(const b of root.querySelectorAll('.pm-scopes [data-scope]')){
      const on=String(mode===b.dataset.scope);if(b.getAttribute('aria-pressed')!==on)b.setAttribute('aria-pressed',on);
    }
    const clear=$('.pm-xinput');if(clear.hidden!==!query)clear.hidden=!query;
    const sorting=$('.pm-sort'),order=({default:best?'推荐顺序':'原始顺序',ms:'延迟从低到高',name:'名称顺序'})[sort];
    if(sorting.dataset.order!==sort||sorting.textContent!==order){
      sorting.dataset.order=sort;sorting.innerHTML=order+icon('down',14);
      sorting.title='当前按'+order+'排列，点击循环切换排序';
    }
    const locate=$('.pm-locate'),marked=m.rows.find(current);
    const caption=returnFilter?'返回筛选':marked?.active?'定位当前':'定位预选';
    if(locate.hidden!==!(marked||returnFilter))locate.hidden=!(marked||returnFilter);
    if(!locate.hidden){
      if(locate.textContent!==caption)locate.innerHTML=icon(returnFilter?'back':'aim',15)+caption;
      const tip=returnFilter?'回到刚才的筛选结果和滚动位置':caption+'线路 · '+shown(marked)+(lineRows.some(r=>r.key===marked.key)?'':'（暂时显示全部线路）');
      if(locate.title!==tip)locate.title=tip;
    }
    const filtered=mode!=='all'||filter.active;
    label($('.pm-listcount span'),lineRows.length+(filtered&&!best?' / '+m.rows.length:'')+(best?' 条推荐':' 条线路')+filter.suffix+(m.loading?' · 读取中':''));
    if(reset)lineStart=0;
    const hash=JSON.stringify([m.dark,m.dest,m.s?.libraryClosed,m.s?.parallel,m.loading,m.busy,!!client.pinJob,m.s?.pinsSupported,query,sort,mode,source,data?.note,compare,lineRows.length,lineRows.slice(lineStart,lineStart+80).map(r=>cellStamp(r,false))]);
    if(hash===prevList&&!reset)return;prevList=hash;
    const box=$('.pm-linesbox'),focused=document.activeElement.closest('.pm-listed');
    const focus=focused&&box.contains(focused)?{...document.activeElement.dataset,index:+focused.dataset.index}:null;
    let top=reset?0:list.scrollTop;
    if(focus&&!reset){
      const next=lineRows.findIndex(r=>r.key===focus.key);
      if(next>=0&&focus.index*lineStep>=top-lineStep&&focus.index*lineStep<top+list.clientHeight)
        top+=(next-focus.index)*lineStep;
    }
    if(!lineRows.length||!box.classList.contains('pm-ranged'))box.replaceChildren();
    box.classList.toggle('pm-ranged',!!lineRows.length);
    box.style.height=lineRows.length?(lineRows.length*lineStep)+'px':'';
    if(!lineRows.length){
      const block=make('div','pm-empty'),symbol=make('div','pm-empty-symbol');
      const pinsOnly=mode==='saved'&&!query,needData=best&&!evidence.size&&m.rows.length>0;
      symbol.innerHTML=icon(m.loading?'clock':pinsOnly?'star':filter.active?'search':'globe',24);
      block.append(symbol,make('h3','',m.loading?'正在读取线路':m.s?.libraryClosed?'代理库尚未打开':!m.rows.length?'还没有线路':needData?'暂无可靠推荐':query?'没有匹配的线路':pinsOnly?'还没有固定线路':'没有符合条件的线路'));
      if(!m.loading){
        const hint=needData?data.note||'需要近期实测结果。':filter.hint||(pinsOnly?'点按线路右侧的星标，即可在这里快速找到它。':query?'试试地区、协议或订阅名，多个条件用空格分隔。':'');
        if(hint&&m.rows.length)block.append(make('p','',hint));
        if(needData&&compare&&!data.paused&&data.scopeCount){
          const test=btn('pm-link','compareRecommended','选择线路并对比三轮');
          test.textContent='选择线路并对比三轮';test.setAttribute('aria-haspopup','dialog');block.append(test);
        }
        const clearOnly=!!(query&&m.rows.length&&(mode==='all'||best&&!needData));
        const link=btn('pm-link',clearOnly?'clearRouteSearch':m.rows.length?'allRoutes':'subs',clearOnly?'清空搜索':m.rows.length?'显示全部线路':'前往订阅');link.textContent=link.getAttribute('aria-label');block.append(link);
      }
      box.append(block);
    }
    if(!firstHeight)list.scrollTop=top;
    appendLines(true,firstHeight);
    if(focus){
      const same=Array.from(box.querySelectorAll('button')).find(b=>b.dataset.key===focus.key&&b.dataset.act===focus.act);
      const fallback=box.querySelector('[data-index="'+Math.min(focus.index,lineRows.length-1)+'"] .pm-lineitem');
      (same&&!same.disabled?same:fallback||$('.pm-find-tools input')).focus({preventScroll:true});
    }
  }
  function refresh(){
    includeFailedProbes();
    // The virtual list is unmounted when leaving Routes. Drop the old row
    // objects too, including the search index built for large subscriptions.
    if(view()!=='routes'&&prevList){
      clearEvidence();lineRows=[];prevList=query='';lineStart=0;returnFilter=null;nameOrder=null;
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
      case 'compareRecommended':if(view()==='routes'&&mode==='best'&&canCompare())compareLines();break;
      case 'allRoutes':go('routes','');break;
      case 'clearRouteSearch':$('.pm-find-tools .pm-xinput')?.click();break;
      case 'pick':{
        const key=b?.dataset.key;if(!key)return true;
        const row=model().rows.find(r=>r.key===key);
        if(b.dataset.proof){
          const latest=getRanker().rank(),item=latest.rows.find(v=>v.eligible&&v.row.key===key);
          if(mode!=='best'||!item||proof(item)!==b.dataset.proof||source!==latest.source){
            updateList();notify('实测结果已变化，请重新选择线路。','warn');break;
          }
        }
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
    nameOrder=null;previewStamp='';
    clearEvidence();cached.clear();tokens.clear();quickBox.replaceChildren();results=[];lineRows=[];returnFilter=null;previous=previousQuick=previousCard=prevList='';command.value='';pool.replaceChildren();preview.replaceChildren();$('.pm-map-card').replaceChildren();
  }
  function clearQuick(){
    command.value='';focusKey=previousQuick=overId=previewStamp='';index=quickStart=0;results=[];
    if(view()!=='routes'||!query.trim()){tokens.clear();cached.clear()}
    quickBox.replaceChildren();pool.replaceChildren();preview.replaceChildren();command.removeAttribute('aria-activedescendant');
  }
  return {refresh,handle,listStart,release,clearQuick,search};
};

