'use strict';
// The host owns cumulative counters. Keep at most one minute of measured
// intervals in this sheet, and never persist application identities or rates.
window.PrismAppTraffic=({root,client,make,icon,label,post,schedule,action})=>{
  const pane=make('dialog','pm-apptraffic');
  pane.setAttribute('aria-labelledby','at-title');
  const glyph=d=>'<svg aria-hidden="true" width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.85" stroke-linejoin="round" stroke-linecap="round"><path d="'+d+'"/></svg>';
  const eye=glyph('M2 12Q12-3 22 12Q12 27 2 12ZM15 12a3 3 0 1 0-6 0 3 3 0 1 0 6 0');
  const covered=glyph('M3 3l18 18M9 5.2C14 3 19 7 22 12l-3 3.5M5 7.7 2 12q6 10 14.5 5.7M9 9a4 4 0 0 0 6 6');
  const pause=glyph('M8.75 5v14H6.5V5zM17.5 5v14h-2.25V5z'),play=glyph('M6.5 4.5v15l12-7.5z');
  pane.innerHTML=`
    <header class="at-head">
      <h2 id="at-title" tabindex="-1" autofocus>应用流量</h2>
      <span class="at-status" role="status"></span>
      <div class="at-controls">
        <button type="button" class="at-mask" title="隐藏应用名" aria-label="隐藏应用名" aria-pressed="false">${eye}</button>
        <button type="button" class="at-pause">${pause}<span>暂停刷新</span></button>
        <button type="button" class="at-close" aria-label="关闭应用流量">${icon('close',16)}</button>
      </div>
    </header>
    <div class="at-main" tabindex="0" role="region" aria-label="流量总览和应用详情" hidden>
      <section aria-label="本次会话合计" class="at-total">
        <div><span>本次流量</span><strong></strong></div>
        <div><span class="at-down">${icon('download',16)}下载</span><strong></strong></div>
        <div><span class="at-up">${icon('upload',16)}上传</span><strong></strong></div>
        <div><span>活动连接</span><strong></strong></div>
      </section>
      <div class="at-panes">
        <section class="at-left" aria-label="按应用查看">
          <div class="at-tools">
            <label class="at-search">${icon('search',15)}<input type="search" maxlength="255" placeholder="搜索应用" aria-label="搜索应用" autocomplete="off" spellcheck="false"></label>
            <button type="button" class="at-active" aria-pressed="false" title="只看有活动连接的应用">仅活跃</button>
            <label class="at-order"><select aria-label="应用排序">
              <option value="total">流量最多</option><option value="speed">速率最高</option>
              <option value="down">下载最多</option><option value="up">上传最多</option>
              <option value="live">连接最多</option><option value="name">应用名称</option>
            </select>${icon('down',12)}</label>
          </div>
          <div class="at-list" role="listbox" aria-label="应用流量列表" aria-controls="at-detail"></div>
          <div class="at-nomatch" hidden><p></p><button type="button">清除筛选</button></div>
        </section>
        <section class="at-card" id="at-detail" aria-labelledby="at-name">
          <header class="at-caption">
            <div><h3 id="at-name"></h3><span class="at-volume"></span></div>
            <div class="at-share" aria-label="占本次流量"><span></span></div>
          </header>
          <div class="at-speeds">
            <div><span class="at-down">${icon('download',15)}下载</span><strong></strong></div>
            <div><span class="at-up">${icon('upload',15)}上传</span><strong></strong></div>
          </div>
          <figure class="at-figure">
            <div class="at-graph">
              <svg class="at-plot" role="img" aria-label="下载与上传速率" viewBox="0 0 400 96" preserveAspectRatio="none">
                <defs>
                  <linearGradient id="at-blue" x2="0" y2="1"><stop stop-color="currentColor" stop-opacity=".24"/><stop offset="1" stop-color="currentColor" stop-opacity=".02"/></linearGradient>
                  <linearGradient id="at-green" x2="0" y2="1"><stop stop-color="currentColor" stop-opacity=".22"/><stop offset="1" stop-color="currentColor" stop-opacity=".02"/></linearGradient>
                </defs>
                <path class="at-grid" d="M0 1H400 M0 32H400 M0 64H400 M0 95H400"/>
                <path class="at-fill-down" fill="url(#at-blue)"/>
                <path class="at-fill-up" fill="url(#at-green)"/>
                <path class="at-line at-line-down" vector-effect="non-scaling-stroke"/>
                <path class="at-line at-line-up" vector-effect="non-scaling-stroke"/>
              </svg>
              <span class="at-cursor" hidden></span>
              <span class="at-wait"></span>
            </div>
            <figcaption><span class="at-range"></span><span class="at-peak"></span></figcaption>
          </figure>
          <table class="at-routes" aria-label="本次流量和当前活动连接">
            <thead><tr><th scope="col">实际链路</th><th scope="col">本次流量</th><th scope="col">TCP</th><th scope="col">UDP</th></tr></thead>
            <tbody><tr><th scope="row">代理</th><td></td><td></td><td></td></tr>
              <tr><th scope="row">直连</th><td></td><td></td><td></td></tr></tbody>
          </table>
          <p class="at-detail-note"></p>
        </section>
        <div class="at-pick" hidden>${icon('pulse',28)}<p>选择应用查看速率和链路</p></div>
      </div>
    </div>
    <div class="at-empty">
      <div class="at-orb">${icon('pulse',34)}</div>
      <strong role="status" aria-describedby="at-empty-note"></strong><p id="at-empty-note"></p>
      <button class="at-next" type="button" hidden><span></span>${icon('arrow',16)}</button>
    </div>
    <footer class="at-footer">
      <div>${icon('shield',15)}<span>仅统计经过星轨的流量，同名程序合并。</span>
      <button type="button" aria-expanded="false" aria-controls="at-scope">统计说明 ${icon('info',15)}</button></div>
      <p id="at-scope" hidden>累计量包含直连、代理和已结束连接，重启内核后清零。活动数含 TCP 连接和 UDP 映射，按建立时的链路统计。最多单列 128 个程序名。此页每 2 秒采样，暂停刷新不影响累计量。移动指针或按左右键可查看最近 60 秒内的采样。</p>
    </footer>`;
  root.append(pane);
  const $=s=>pane.querySelector(s),main=$('.at-main'),status=$('.at-status'),
    card=$('.at-card'),empty=$('.at-empty'),noMatch=$('.at-nomatch'),pick=$('.at-pick'),
    list=$('.at-list'),search=$('input'),order=$('select'),active=$('.at-active'),
    mask=$('.at-mask'),hold=$('.at-pause'),explain=$('.at-footer button'),scope=$('#at-scope'),
    amounts=pane.querySelectorAll('.at-total strong'),speeds=pane.querySelectorAll('.at-speeds strong'),
    targets=pane.querySelectorAll('.at-routes td'),plot=$('.at-plot'),wait=$('.at-wait'),
    graph=$('.at-graph'),marker=$('.at-cursor'),next=$('.at-next');
  const unit=['B','KiB','MiB','GiB','TiB','PiB'];
  const amount=n=>{
    if(n>0&&n<.01)return '<0.01 B';
    const i=n>=1?Math.min(5,Math.floor(Math.log2(n)/10)):0;
    const value=n/1024**i;
    return Number(value.toFixed(value>=100?1:2))+' '+unit[i];
  };
  const rate=value=>value==null?'—':amount(value)+'/s';
  const share=ratio=>ratio==null?'—':ratio>0&&ratio<.001?'<0.1%':
    ratio<1&&ratio>.999?'>99.9%':Number((ratio*100).toFixed(1))+'%';
  const date=new Intl.DateTimeFormat('zh-CN',{month:'long',day:'numeric',hour:'2-digit',minute:'2-digit',hourCycle:'h23'});
  const byName=new Intl.Collator('zh-CN',{numeric:true,sensitivity:'base'});
  const uint=n=>Number.isSafeInteger(n)&&n>=0;
  const fields=['directTcp','directUdp','proxyTcp','proxyUdp','viaSelect','directDown','directUp','proxyDown','proxyUp'];
  const safeName=name=>typeof name==='string'&&name.length<=255&&name.trim()&&name!=='.'&&name!=='..'&&
    !/[\\/:*?"<>|@%#=\p{Cc}\p{Cf}\p{Cs}\p{Zl}\p{Zp}]/u.test(name);
  function decode(m){
    if(m.ok!==true||!uint(m.elapsed)||!Array.isArray(m.rows)||m.rows.length>130)return null;
    const rows=new Map();
    let down=0,up=0,live=0;
    for(const r of m.rows){
      if(!r||!uint(r.id)||r.id>129||rows.has(r.id)||(r.id<2?r.name!=='':!safeName(r.name))||
        !fields.every(k=>uint(r[k])))return null;
      const row={id:r.id,name:r.name};
      for(const key of fields)row[key]=r[key];
      row.down=r.directDown+r.proxyDown;row.up=r.directUp+r.proxyUp;row.total=row.down+row.up;
      row.live=r.directTcp+r.directUdp+r.proxyTcp+r.proxyUdp;
      if(row.viaSelect>row.live)return null;
      down+=row.down;up+=row.up;live+=row.live;
      rows.set(r.id,row);
    }
    if(!uint(down+up)||!uint(live))return null;
    return {elapsed:m.elapsed,rows,down,up,live,total:down+up};
  }
  let enabled=false,canCenter=false,front=false,visible=false,restore=null,epoch=0,started=0,mode='',
    serial=0,pending=0,timer=0,masked=false,paused=false,liveOnly=false,selected=null,
    snapshot=null,intervals=[],options=[],elements=new Map(),background=false,resuming=false,nextRead=0;
  const available=()=>enabled&&front&&!!client.state&&!client.state.testing&&!client.state.parallel&&
    !client.state.libraryClosed&&!client.state.runtimeMissing&&!client.state.fault;
  const shown=()=>visible&&available()&&!root.hidden&&!document.hidden;
  const display=row=>row.id===0?'未识别应用':row.id===1?'其他应用':masked?'应用 '+String(row.id-1).padStart(2,'0'):row.name;
  function add(next){
    const last=snapshot;
    if(last&&next.elapsed<=last.elapsed)return false;
    if(last){
      for(const before of last.rows.values()){
        const now=next.rows.get(before.id);
        if(!now){if(before.total)return false;continue}
        if(now.name!==before.name||now.directDown<before.directDown||now.proxyDown<before.proxyDown||
           now.directUp<before.directUp||now.proxyUp<before.proxyUp)return false;
      }
    }
    const dt=last?next.elapsed-last.elapsed:0;
    if(!resuming&&dt>=500&&dt<=5000){
      const rates=new Map();
      for(const row of next.rows.values()){
        const previous=last.rows.get(row.id);
        const down=(row.down-(previous?.down||0))*1000/dt,up=(row.up-(previous?.up||0))*1000/dt;
        row.speed=down+up;
        rates.set(row.id,{down,up});
      }
      intervals.push({start:last.elapsed,end:next.elapsed,rates});
      while(intervals[0].end<=next.elapsed-60000||intervals.length>36)intervals.shift();
    }else intervals=[];
    resuming=false;snapshot=next;return true;
  }
  let series=[],inspecting=null,graphStart=0,graphEnd=0,graphId=null;
  function inspect(time){
    inspecting=time;
    const last=series.at(-1);
    if(!last){marker.hidden=true;return}
    const width=graphEnd-graphStart;
    const index=time==null?series.length-1:Math.max(0,series.findIndex(p=>p.end>=graphStart+width*time));
    const point=series[index];
    const lo=Math.max(graphStart,point.start),hi=point.end;
    const seconds=ms=>Number((ms/1000).toFixed(1));
    const stamp='−'+seconds(graphEnd-lo)+' 至 '+(graphEnd-hi?'−'+seconds(graphEnd-hi):'0')+' 秒';
    label(speeds[0],rate(point.down));label(speeds[1],rate(point.up));
    label($('.at-range'),time==null?(paused||background?'已采样 ':'最近 ')+seconds(width)+' 秒':stamp);
    graph.setAttribute('aria-valuenow',index+1);
    graph.setAttribute('aria-valuetext',stamp+'，下载 '+rate(point.down)+'，上传 '+rate(point.up));
    marker.hidden=time==null;
    marker.style.left=((lo-graphStart)*100/width)+'%';
    marker.style.width=((hi-lo)*100/width)+'%';
  }
  function drawPlot(row){
    const points=[];
    let peak=0;
    for(let index=intervals.length-1;index>=0;index--){
      const step=intervals[index],current=step.rates.get(row.id);
      if(!current)break;
      peak=Math.max(peak,current.down,current.up);
      points.unshift({start:step.start,end:step.end,...current});
    }
    const end=snapshot.elapsed,start=Math.max(points[0]?.start??end,end-60000);
    const recent=points.at(-1);
    series=points;graphStart=start;graphEnd=end;
    if(graphId!==row.id||!recent)inspecting=null;
    graphId=row.id;
    if(recent){
      graph.tabIndex=0;graph.setAttribute('role','slider');
      graph.setAttribute('aria-label','查看速率采样，时间相对末次采样');
      graph.setAttribute('aria-valuemin','1');graph.setAttribute('aria-valuemax',points.length);
      graph.title='移动指针或按左右键查看各次采样';
    }else{
      for(const attr of ['tabindex','role','aria-label','aria-valuemin','aria-valuemax','aria-valuenow','aria-valuetext','title'])graph.removeAttribute(attr);
    }
    label(speeds[0],rate(recent?.down));label(speeds[1],rate(recent?.up));
    label($('.at-range'),recent?'最近 '+Math.max(1,Math.round((end-start)/1000))+' 秒':'近 60 秒');
    label($('.at-peak'),recent?'单向峰值 '+rate(peak):'');
    wait.hidden=peak>0;
    label(wait,recent?'这段时间没有流量':paused?'已暂停刷新':'等待下一次采样…');
    plot.setAttribute('aria-label',recent?'本段下载 '+rate(recent.down)+'，上传 '+rate(recent.up)+'，单向峰值 '+rate(peak):wait.textContent);
    for(const key of ['down','up']){
      let line='';
      if(peak){
        for(const p of points){
          const x=(400*(p.end-start)/(end-start)).toFixed(1),y=(94-88*p[key]/peak).toFixed(1);
          line+=(line?'V'+y:'M0 '+y)+'H'+x;
        }
      }
      $('.at-line-'+key).setAttribute('d',line);
      $('.at-fill-'+key).setAttribute('d',line?line+'V96H0Z':'');
    }
    inspect(inspecting);
  }
  function drawDetail(row){
    pick.hidden=!!row;card.hidden=!row;
    if(!row){
      label($('#at-name'),'');$('#at-name').removeAttribute('title');
      series=[];inspecting=graphId=null;marker.hidden=true;
      graph.removeAttribute('aria-valuetext');
      return;
    }
    const ratio=snapshot.total?row.total/snapshot.total:null;
    const name=display(row),ring=$('.at-share');
    label($('#at-name'),name);$('#at-name').title=name;
    label($('.at-volume'),amount(row.total)+' · '+row.live+' 条活动连接');
    label(ring.firstElementChild,share(ratio));
    ring.style.setProperty('--at-arc',(ratio||0)*360+'deg');
    ring.title='占本次流量 '+share(ratio);
    ring.setAttribute('aria-label',ring.title);
    drawPlot(row);
    [amount(row.proxyDown+row.proxyUp),row.proxyTcp,row.proxyUdp,
      amount(row.directDown+row.directUp),row.directTcp,row.directUdp].forEach((v,i)=>label(targets[i],v));
    const route=row.live?(row.viaSelect?row.viaSelect+' 条活动连接经过手动策略组':'当前连接未经过可手动切换的策略组'):'已结束的连接仍计入本次流量';
    const notes=['归属未核实，可能来自多个程序。','超过 128 个程序名后，其余程序合并至此。'];
    label($('.at-detail-note'),row.id<2?notes[row.id]+(row.viaSelect?' '+route+'。':''):route);
  }
  function entry(row){
    const id=row.id;
    let el=elements.get(id);
    if(!el){
      el=make('button','at-entry');el.type='button';el.setAttribute('role','option');el.dataset.id=id;
      el.innerHTML=`
        <span class="at-badge" aria-hidden="true"></span>
        <span class="at-item">
          <span class="at-line1"><b></b><strong></strong></span>
          <span class="at-line2"><span class="at-down">${icon('download',13)}<span></span></span>
            <span class="at-up">${icon('upload',13)}<span></span></span><span class="at-live"></span></span>
          <span class="at-track" aria-hidden="true"><i></i></span>
        </span>`;
      elements.set(id,el);
    }
    const name=display(row),find=q=>el.querySelector(q),isChosen=selected===id;
    el.tabIndex=isChosen?0:-1;el.setAttribute('aria-selected',String(isChosen));
    el.setAttribute('aria-label',name+'，合计 '+amount(row.total)+'，下载 '+amount(row.down)+'，上传 '+amount(row.up)+'，'+row.live+' 条活动连接');
    el.title=name;el.dataset.tint=id<2?'other':String((id-2)%6);
    label(find('.at-badge'),id===0?'?':id===1?'…':masked?String(id-1):name.trim()[0].toUpperCase());
    label(find('b'),name);label(find('strong'),amount(row.total));
    label(find('.at-down span'),amount(row.down));label(find('.at-up span'),amount(row.up));
    label(find('.at-live'),order.value==='speed'?rate(row.speed):row.live?row.live+' 条连接':'无活动连接');
    find('.at-track i').style.width=(snapshot.total?row.total/snapshot.total*100:0)+'%';
    return el;
  }
  function drawList(reset=false){
    if(!snapshot)return;
    const key=order.value,query=search.value.trim().toLowerCase();
    options=Array.from(snapshot.rows.values()).filter(r=>(!liveOnly||r.live)&&display(r).toLowerCase().includes(query));
    options.sort((a,b)=>key==='name'?byName.compare(display(a),display(b))||a.id-b.id:
      (b[key]??-1)-(a[key]??-1)||b.total-a.total||a.id-b.id);
    if(!options.some(r=>r.id===selected))selected=options[0]?.id??null;
    const focused=list.contains(document.activeElement);
    const keep=new Set(options.map(r=>r.id));
    for(const [id,el] of elements)if(!keep.has(id)){el.remove();elements.delete(id)}
    for(let i=0;i<options.length;i++){
      const el=entry(options[i]);
      if(list.children[i]!==el)list.insertBefore(el,list.children[i]||null);
    }
    noMatch.hidden=!!options.length;list.hidden=!options.length;
    if(!options.length)label(noMatch.firstElementChild,query?'没有匹配的应用':'当前没有活动连接');
    drawDetail(snapshot.rows.get(selected));
    if(reset)list.scrollTop=0;
    if(focused)(elements.get(selected)||search).focus({preventScroll:true});
  }
  function choose(id,focus){
    const el=elements.get(id);
    if(!el||!snapshot)return;
    const old=elements.get(selected);
    if(old){old.tabIndex=-1;old.setAttribute('aria-selected','false')}
    selected=id;el.tabIndex=0;el.setAttribute('aria-selected','true');
    drawDetail(snapshot.rows.get(id));
    if(focus){
      el.focus({preventScroll:true});
      el.scrollIntoView({block:'nearest',inline:'nearest'});
    }else if(innerWidth<680)card.scrollIntoView({block:'nearest'});
  }
  function showEmpty(title,note,target=''){
    main.hidden=true;empty.hidden=false;
    label(empty.querySelector('strong'),title);label(empty.querySelector('p'),note);
    next.hidden=!target;next.dataset.target=target;
    if(target)label(next.firstElementChild,target==='home'?'回到概览':'查看接管状态');
  }
  function statusText(text,state){
    status.dataset.state=state;label(status,text);
  }
  function draw(){
    const any=!!snapshot?.rows.size;
    hold.disabled=!any;mask.disabled=false;
    statusText((paused||background?'已暂停 · ':'')+date.format(started)+' 起',paused||background?'paused':'live');
    if(!any){
      elements.clear();options=[];list.replaceChildren();drawDetail(null);selected=null;
      const external=client.state?.lease==='external',off=client.state?.lease==='off';
      showEmpty('暂无应用流量',external?'系统正在使用其他代理。经过星轨的连接会显示在这里。':'应用通过星轨建立连接后，这里会自动更新。',
        canCenter&&(external||off)?'center':'');
      return;
    }
    main.hidden=false;empty.hidden=true;
    [amount(snapshot.total),amount(snapshot.down),amount(snapshot.up),snapshot.live].forEach((v,i)=>label(amounts[i],v));
    drawList();
  }
  function cancelRead(){
    clearTimeout(timer);timer=pending=0;
  }
  function privacy(on){
    masked=on;mask.innerHTML=on?covered:eye;
    mask.title=on?'显示应用名':'隐藏应用名';mask.setAttribute('aria-label',mask.title);
    mask.setAttribute('aria-pressed',String(on));
    search.value='';search.placeholder=on?'搜索编号':'搜索应用';
    search.setAttribute('aria-label',search.placeholder);
  }
  function freeze(on){
    paused=on;
    hold.title=on?'继续刷新':'暂停刷新，内核继续累计';
    hold.setAttribute('aria-label',on?'继续刷新':'暂停刷新');
    hold.innerHTML=(on?play:pause)+'<span>'+(on?'继续刷新':'暂停刷新')+'</span>';
  }
  function clearData(){
    cancelRead();snapshot=null;intervals=[];options=[];selected=null;resuming=false;
    elements.clear();list.replaceChildren();drawDetail(null);
    for(const el of [...amounts,...speeds,...targets,$('.at-volume'),$('.at-range'),$('.at-peak'),$('.at-detail-note')])label(el,'');
    for(const path of plot.querySelectorAll('path:not(.at-grid)'))path.setAttribute('d','');
    plot.removeAttribute('aria-label');main.hidden=true;
    const share=$('.at-share');
    share.removeAttribute('title');share.removeAttribute('aria-label');share.removeAttribute('style');label(share.firstElementChild,'');
    hold.disabled=mask.disabled=true;
  }
  function reset(){
    clearData();epoch=started=0;mode='';order.value='total';search.value='';
    liveOnly=false;active.setAttribute('aria-pressed','false');freeze(false);
    scope.hidden=true;explain.setAttribute('aria-expanded','false');
    label(status,'');main.scrollTop=card.scrollTop=list.scrollTop=0;
  }
  function currentMode(s){
    if(!s?.running)return 'idle';
    if(s.uncertain||!uint(s.startedAt)||!s.startedAt||s.startedAt>8640000000000000||!uint(s.epoch)||!s.epoch)return 'busy';
    return 'live';
  }
  function inSession(){
    const s=client.state;
    return shown()&&pane.open&&mode==='live'&&currentMode(s)===mode&&s.epoch===epoch&&s.startedAt===started;
  }
  function unavailable(){
    clearData();statusText('等待刷新','paused');
    showEmpty('暂时无法读取流量','正在重试，不影响现有连接。');
    timer=setTimeout(request,2000);
  }
  function request(){
    if(!inSession()){sync(visible);return}
    if(pending||paused||background)return;
    const delay=nextRead-performance.now();
    if(delay>0){timer=setTimeout(request,Math.ceil(delay));return}
    nextRead=performance.now()+400;
    const requestId=pending=++serial;
    timer=setTimeout(()=>{
      if(pending!==requestId)return;
      if(inSession())unavailable();else sync(visible);
    },3500);
    post({type:'appTraffic',action:'snapshot',requestId,epoch});
  }
  function sync(allowed){
    visible=!!allowed;
    if(!pane.open)return;
    if(!shown()){dismiss(false);return}
    const s=client.state,state=currentMode(s);
    if(mode===state&&(mode!=='live'||s.epoch===epoch&&s.startedAt===started))return;
    reset();mode=state;
    if(mode==='idle'){
      statusText('内核未运行','paused');
      showEmpty('等待星轨启动','启动内核后，即可查看本次会话中各应用的流量。','home');
    }else if(mode==='busy'){
      statusText('正在核对','paused');
      showEmpty('正在核对当前会话','会话稳定后将自动更新。');
    }else{
      epoch=s.epoch;started=s.startedAt;mask.disabled=false;
      statusText('正在读取','paused');
      showEmpty('正在读取应用流量','仅在本机汇总。');request();
    }
  }
  function receive(m){
    if(m?.type==='windowState'){
      enabled=m.appTraffic===true;canCenter=m.center===true;front=!m.hidden&&!m.compact&&!m.fullscreen;
      if(pane.open&&!shown())dismiss(false);
      return false;
    }
    if(m?.type!=='appTrafficResult')return false;
    if(!pending||m.requestId!==pending||m.epoch!==epoch||m.action!=='snapshot'||m.startedAt!==started)return true;
    if(!inSession()){sync(visible);return true}
    cancelRead();
    const next=decode(m);
    if(!next||!add(next)){unavailable();return true}
    draw();timer=setTimeout(request,2000);
    return true;
  }
  function dismiss(focus=true){
    if(pane.open)pane.close();
    reset();privacy(false);background=false;
    if(focus&&restore?.isConnected)restore.focus({preventScroll:true});
    restore=null;schedule('appTraffic');
  }
  function open(){
    if(!shown()||document.querySelector('dialog[open]'))return;
    restore=document.activeElement;pane.showModal();sync(visible);schedule('appTraffic');
  }
  function resume(){
    if(!inSession()||paused||background)return;
    cancelRead();resuming=true;
    statusText('正在刷新','paused');
    request();
  }
  function escape(e){
    e.preventDefault();if(!e.repeat)dismiss();
  }
  pane.addEventListener('keydown',e=>{
    e.stopPropagation();
    if(e.isComposing)return;
    if(e.key==='Escape')escape(e);
    else if(!main.hidden&&(e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='f'){
      e.preventDefault();search.focus();search.select();
    }else if(e.target===search&&e.key==='ArrowDown'&&selected!=null){
      e.preventDefault();choose(selected,true);
    }
  });
  pane.addEventListener('cancel',escape);
  pane.addEventListener('close',()=>{if(!pane.open&&restore)dismiss(false)});
  window.addEventListener('blur',()=>{
    if(!pane.open)return;
    background=true;cancelRead();
    if(mode==='live')statusText('已暂停刷新','paused');
  });
  window.addEventListener('focus',()=>{
    if(!pane.open||!background)return;
    background=false;resume();
  });
  pane.addEventListener('click',e=>{
    e.stopPropagation();
    if(e.target!==pane)return;
    const box=pane.getBoundingClientRect();
    if(e.clientX<box.left||e.clientX>box.right||e.clientY<box.top||e.clientY>box.bottom)dismiss();
  });
  $('.at-close').onclick=()=>dismiss();
  next.onclick=()=>{
    if(!pane.open||!shown()||empty.hidden||next.hidden)return;
    const target=next.dataset.target;
    if(target==='home'&&mode==='idle'||target==='center'&&canCenter&&inSession()){
      dismiss();action(target);
    }
  };
  explain.onclick=()=>{scope.hidden=!scope.hidden;explain.setAttribute('aria-expanded',String(!scope.hidden))};
  mask.onclick=()=>{privacy(!masked);drawList()};
  hold.onclick=()=>{
    if(!snapshot||!inSession())return;
    cancelRead();freeze(!paused);
    // Exclude the paused interval even if the user returns immediately.
    if(paused)draw();else resume();
  };
  graph.addEventListener('pointermove',e=>{
    if(!series.length)return;
    const box=graph.getBoundingClientRect();
    inspect(Math.max(0,Math.min(1,(e.clientX-box.left)/box.width)));
  });
  graph.addEventListener('pointerleave',()=>inspect(null));
  graph.addEventListener('focus',()=>{if(series.length&&inspecting==null)inspect(1)});
  graph.addEventListener('blur',()=>inspect(null));
  graph.addEventListener('keydown',e=>{
    if(!series.length)return;
    let index=Number(graph.getAttribute('aria-valuenow'))-1;
    if(e.key==='ArrowLeft'||e.key==='ArrowDown')index--;
    else if(e.key==='ArrowRight'||e.key==='ArrowUp')index++;
    else if(e.key==='Home')index=0;
    else if(e.key==='End')index=series.length-1;
    else return;
    e.preventDefault();
    const p=series[Math.max(0,Math.min(index,series.length-1))];
    inspect(((Math.max(graphStart,p.start)+p.end)/2-graphStart)/(graphEnd-graphStart));
  });
  search.oninput=()=>drawList(true);
  order.onchange=()=>{selected=null;drawList(true)};
  active.onclick=()=>{liveOnly=!liveOnly;active.setAttribute('aria-pressed',String(liveOnly));drawList(true)};
  noMatch.querySelector('button').onclick=()=>{
    liveOnly=false;search.value='';active.setAttribute('aria-pressed','false');drawList(true);search.focus();
  };
  list.addEventListener('click',e=>{
    const row=e.target.closest('.at-entry');
    if(row)choose(Number(row.dataset.id),false);
  });
  list.addEventListener('keydown',e=>{
    let index=options.findIndex(r=>r.id===selected);
    if(e.key==='ArrowDown')index++;
    else if(e.key==='ArrowUp')index--;
    else if(e.key==='Home')index=0;
    else if(e.key==='End')index=options.length-1;
    else return;
    e.preventDefault();
    choose(options[Math.max(0,Math.min(index,options.length-1))].id,true);
  });
  return Object.freeze({open,sync,receive,available});
};
