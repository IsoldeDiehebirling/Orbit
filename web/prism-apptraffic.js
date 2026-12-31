'use strict';
// The host owns cumulative counters. Keep at most one minute of measured
// intervals plus an optional comparison baseline. Nothing is persisted.
window.PrismAppTraffic=({root,client,make,icon,label,post,schedule,action,canDiagnose})=>{
  const pane=make('dialog','pm-apptraffic');
  pane.setAttribute('aria-labelledby','at-title');
  const glyph=d=>'<svg aria-hidden="true" width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.85" stroke-linejoin="round" stroke-linecap="round"><path d="'+d+'"/></svg>';
  const eye=glyph('M2 12Q12-3 22 12Q12 27 2 12ZM15 12a3 3 0 1 0-6 0 3 3 0 1 0 6 0');
  const covered=glyph('M3 3l18 18M9 5.2C14 3 19 7 22 12l-3 3.5M5 7.7 2 12q6 10 14.5 5.7M9 9a4 4 0 0 0 6 6');
  const pause=glyph('M8.75 5v14H6.5V5zM17.5 5v14h-2.25V5z'),play=glyph('M6.5 4.5v15l12-7.5z');
  const inspectOld='<button type="button" class="at-old" hidden title="打开独立运行检查，只读核对本机启动项、Git 和代理环境变量">排查旧代理设置</button>';
  pane.innerHTML=`
    <header class="at-head">
      <h2 id="at-title" tabindex="-1" autofocus>应用流量</h2>
      <span class="at-status" role="status"></span>
      <div class="at-controls">
        <button type="button" class="at-switch" aria-controls="at-detail">应用体检</button>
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
      <section aria-label="本次会话 TCP 建连合计" class="at-qtotal" hidden>
        <div><span>本次 TCP 尝试</span><strong></strong></div>
        <div><span>建连成功率</span><strong></strong></div>
        <div><span>成功平均耗时</span><strong></strong></div>
        <div><span>建连失败</span><strong></strong></div>
      </section>
      <div class="at-panes">
        <section class="at-left" aria-label="按应用查看">
          <div class="at-filters" role="group" aria-label="按应用建连情况筛选" hidden>
            <button type="button" value="all" aria-pressed="true">全部<span></span></button>
            <button type="button" value="common" aria-pressed="false" title="本次尝试至少 3 次，按尝试次数取前 5 个已识别应用">常用<span></span></button>
            <button type="button" value="watch" aria-pressed="false" title="本次尝试至少 3 次，失败至少 2 次且占比不低于 20% 的已识别应用">需关注<span></span></button>
            <button type="button" value="recent" aria-pressed="false" title="按最近连续采样中新增的 TCP 建连失败次数排序，最多回看 60 秒，仅列已识别应用">新增失败<span></span></button>
          </div>
          <div class="at-tools">
            <label class="at-search">${icon('search',15)}<input type="search" maxlength="255" placeholder="搜索应用" aria-label="搜索应用" autocomplete="off" spellcheck="false"></label>
            <button type="button" class="at-active" aria-pressed="false" title="只看有活动连接的应用">仅活跃</button>
            <label class="at-order"><select aria-label="应用排序">
              <option value="total">流量最多</option><option value="speed">速率最高</option>
              <option value="down">下载最多</option><option value="up">上传最多</option>
              <option value="failed" hidden>失败最多</option><option value="attempts" hidden>尝试最多</option>
              <option value="live">连接最多</option><option value="name">应用名称</option>
            </select>${icon('down',12)}</label>
          </div>
          <div class="at-list" role="listbox" aria-label="应用流量列表" aria-controls="at-detail"></div>
          <div class="at-nomatch" hidden><p></p><button type="button">清除筛选</button></div>
        </section>
        <section class="at-card" id="at-detail" aria-labelledby="at-name">
          <header class="at-caption">
            <div><h3 id="at-name"></h3><span class="at-volume"></span></div>
            <button class="at-route" type="button" aria-controls="at-plan" aria-expanded="false" hidden>${icon('branches',15)}应用分流</button>
            <div class="at-share" aria-label="占本次流量"><span></span></div>
          </header>
          <section id="at-plan" aria-label="本地进程规则预览" hidden>
            <div class="at-rulehead"><strong>本地规则</strong><span></span></div>
            <div class="at-choices" role="group" aria-label="选择处理方式">
              <button type="button" value="PROXY">代理</button><button type="button" value="DIRECT">直连</button>
              <button type="button" value="REJECT">拒绝</button><button type="button" value="REJECT-DROP">丢弃</button>
            </div>
            <p class="at-impact" aria-live="polite"></p>
            <p class="at-caution" role="status"></p>
            <p>按文件名匹配所有同名程序。保存并应用后，仅影响规则模式下的新连接。本机和私网优先直连。</p>
            <button class="at-edit" type="button">在规则编辑器中核对 ${icon('arrow',15)}</button>
          </section>
          <section class="at-quality" aria-label="应用 TCP 建连质量" hidden>
            <div class="at-path">
              <div class="at-pathline">
                <div>
                  <strong class="at-path-title"></strong>
                  <span class="at-path-note"></span>
                </div>
                <button class="at-recheck" type="button" aria-controls="at-observation" aria-expanded="false" title="只对比星轨收到的新数据，不发起联网请求"></button>
              </div>
              <section id="at-observation" hidden aria-label="本次复测">
                <strong class="at-result" role="status"></strong>
                <span class="at-attempts"></span>
                <span class="at-delta"></span>
                <p class="at-tip"></p>
                <button class="at-checklink" type="button" hidden></button>
              </section>
            </div>
            <span class="at-window" hidden>本次会话累计</span>
            <div class="at-qstats"><span>成功次数<strong></strong></span><span>建连失败<strong></strong></span><span>成功平均耗时<strong></strong></span></div>
            <div class="at-reasons"></div>
            <section class="at-insight" aria-label="本次会话建连分析">
              <strong class="at-summary"></strong>
              <p class="at-advice"></p>
              <div class="at-recent" hidden></div>
              <button type="button" class="at-follow" hidden></button>
            </section>
          </section>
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
        <div class="at-pick" hidden>${icon('pulse',28)}<strong hidden>应用没有出现？</strong><p>选择应用查看速率和链路</p>
          <button class="at-guide" type="button" hidden>检查系统代理 ${icon('arrow',15)}</button>${inspectOld}</div>
      </div>
    </div>
    <div class="at-empty">
      <div class="at-orb">${icon('pulse',34)}</div>
      <strong role="status" aria-describedby="at-empty-note"></strong><p id="at-empty-note"></p>
      <button class="at-next" type="button" hidden><span></span>${icon('arrow',16)}</button>${inspectOld}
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
  const change=$('.at-switch'),trafficTotals=$('.at-total'),dialTotals=$('.at-qtotal'),dialPanel=$('.at-quality');
  const qNumbers=pane.querySelectorAll('.at-qstats strong'),qTotals=pane.querySelectorAll('.at-qtotal strong');
  const explanation=scope.textContent,baseNote=$('.at-footer span').textContent;
  const causes=[
    ['timeout','连接超时','先复测同一操作。若仍超时，核对分流和当前线路，历史失败无法定位到某个节点。'],
    ['unreachable','无法连接','在「网络健康」核对本地网络，再检查分流规则是否匹配预期出口。'],
    ['dns','DNS 解析','核对当前网络，再到「网络健康」检测 DNS 解析。'],
    ['tls','TLS 握手','核对系统时间、服务域名和证书有效期，再重试原操作。'],
    ['other','其他失败','现有分类无法细分。请重试后核对相应时间的连接记录。']
  ];
  const dialKeys=['opened','successMs','last',...causes.map(([key])=>key)];
  const filters=$('.at-filters'),segments=Array.from(filters.querySelectorAll('button'));
  let quality=false,group='all';
  function clearCounts(){
    for(const b of segments){
      label(b.firstElementChild,'');b.removeAttribute('data-new');b.removeAttribute('aria-label');
    }
  }
  function selectGroup(key){
    group=key;
    for(const b of segments)b.setAttribute('aria-pressed',String(b.value===key));
    if(quality){
      list.setAttribute('aria-label',key==='recent'?'近期新增失败的应用':'应用建连列表');
      label($('.at-footer span'),key==='recent'?'上方为会话合计，列表仅看近期新增失败。':'仅统计经过星轨的连接，同名程序合并。');
    }
  }
  function setQuality(on){
    quality=on;pane.dataset.quality=on?'1':'0';filters.hidden=!on;selectGroup('all');
    label($('#at-title'),on?'应用体检':'应用流量');label(change,on?'应用流量':'应用体检');
    $('.at-close').setAttribute('aria-label',on?'关闭应用体检':'关闭应用流量');
    if(!on)label($('.at-footer span'),baseNote);
    label(scope,on?'上方合计是本次内核会话的 TCP 出站尝试，排除选路前失败、规则拒绝和主动取消。平均耗时含成功建连的解析和握手。实际路径按采样时的 TCP 连接和 UDP 映射统计。常用取尝试至少 3 次的前 5 名。需关注指至少 3 次尝试、2 次失败且失败占比不低于 20%。新增失败只看最近连续采样的增量，最多 60 秒，暂停或切出窗口后重新计时。这三组仅列已识别应用。复测从点击前最后一次采样起算，包含切到应用期间的增量。建连记录无法说明页面加载或丢包。':explanation);
    resetObservation();
    main.setAttribute('aria-label',on?'TCP 建连总览和应用详情':'流量总览和应用详情');
    list.setAttribute('aria-label',on?'应用建连列表':'应用流量列表');
    trafficTotals.hidden=on;dialTotals.hidden=!on;dialPanel.hidden=!on;
    for(const el of pane.querySelectorAll('.at-speeds,.at-figure,.at-routes'))el.hidden=on;
    for(const option of order.options){
      if(['name','live'].includes(option.value))continue;
      option.hidden=['attempts','failed'].includes(option.value)!==on;
    }
    order.value=on?'failed':'total';
    scope.hidden=true;explain.setAttribute('aria-expanded','false');
  }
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
    let down=0,up=0,live=0,attempts=0,opened=0,successMs=0;
    for(const r of m.rows){
      if(!r||!uint(r.id)||r.id>129||rows.has(r.id)||(r.id<2?r.name!=='':!safeName(r.name))||
        !fields.every(k=>uint(r[k])))return null;
      const row={id:r.id,name:r.name};
      for(const key of fields)row[key]=r[key];
      const q=r.dials===undefined?Object.fromEntries(dialKeys.map(k=>[k,0])):r.dials;
      if(!q||!dialKeys.every(k=>uint(q[k]))||q.last>m.elapsed||q.successMs>q.opened*3600000)return null;
      row.dials=Object.fromEntries(dialKeys.map(k=>[k,q[k]]));
      row.failed=causes.reduce((sum,[key])=>sum+q[key],0);
      row.attempts=q.opened+row.failed;attempts+=row.attempts;opened+=q.opened;successMs+=q.successMs;
      if(!uint(attempts)||!uint(successMs))return null;
      row.down=r.directDown+r.proxyDown;row.up=r.directUp+r.proxyUp;row.total=row.down+row.up;
      row.live=r.directTcp+r.directUdp+r.proxyTcp+r.proxyUdp;
      if(row.viaSelect>row.live)return null;
      down+=row.down;up+=row.up;live+=row.live;
      rows.set(r.id,row);
    }
    if(!uint(down+up)||!uint(live))return null;
    return {elapsed:m.elapsed,rows,down,up,live,total:down+up,attempts,opened,successMs};
  }
  let enabled=false,canCenter=false,canInspect=false,front=false,visible=false,restore=null,epoch=0,started=0,mode='',
    serial=0,pending=0,timer=0,masked=false,paused=false,liveOnly=false,selected=null,
    snapshot=null,intervals=[],options=[],elements=new Map(),background=false,resuming=false,nextRead=0;
  const available=()=>enabled&&front&&!!client.state&&!client.state.testing&&!client.state.parallel&&
    !client.state.libraryClosed&&!client.state.runtimeMissing&&!client.state.fault&&!client.private&&!client.state.private;
  const shown=()=>visible&&available()&&!root.hidden&&!document.hidden;
  const display=row=>row.id===0?'未识别应用':row.id===1?'其他应用':masked?'应用 '+String(row.id-1).padStart(2,'0'):row.name;
  function add(next){
    const last=snapshot;
    if(last&&next.elapsed<=last.elapsed)return false;
    if(last){
      for(const before of last.rows.values()){
        const now=next.rows.get(before.id);
        if(!now){if(before.total||before.attempts)return false;continue}
        if(dialKeys.some(k=>now.dials[k]<before.dials[k]))return false;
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
        // Keep only the counters at each interval boundary, never its app name.
        rates.set(row.id,{down,up,base:previous?.dials});
      }
      intervals.push({start:last.elapsed,end:next.elapsed,rates});
      while(intervals[0].end<=next.elapsed-60000||intervals.length>36)intervals.shift();
    }else intervals=[];
    // The first plotted interval may straddle the 60 s cutoff. Do not
    // apportion its failures or estimate when a DNS/TLS error occurred.
    const first=intervals.find(step=>next.elapsed-step.start<=60000);
    next.span=first?next.elapsed-first.start:0;
    for(const row of next.rows.values())row.recent=recentCounts(row,next.elapsed);
    resuming=false;snapshot=next;return true;
  }
  function recentCounts(row,end){
    if(row.id<2)return null;
    let start=end,base;
    for(let i=intervals.length-1;i>=0;i--){
      const step=intervals[i],point=step.rates.get(row.id);
      if(!point||step.end!==start||end-step.start>60000)break;
      start=step.start;base=point.base;
    }
    if(start===end)return null;
    // The native ledger includes every row with nonzero counters. A new
    // program therefore starts at zero within this validated engine session.
    const dials={last:row.dials.last};
    for(const k of dialKeys)if(k!=='last')dials[k]=row.dials[k]-(base?.[k]||0);
    const failed=causes.reduce((total,[k])=>total+dials[k],0);
    return {dials,failed,attempts:dials.opened+failed,span:end-start};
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
  const mean=q=>!q.opened?'—':q.successMs<q.opened?'<1 ms':Math.round(q.successMs/q.opened)+' ms';
  const freshness=row=>{
    if(!row.attempts)return '本次会话暂无 TCP 建连记录';
    const age=Math.floor((snapshot.elapsed-row.dials.last)/1000);
    return '上次尝试距采样 '+(age<60?age+' 秒':age<3600?Math.floor(age/60)+' 分钟':Math.floor(age/3600)+' 小时');
  };
  // Session totals can include old failures and multiple routes. Describe
  // counts and categories only. Never attribute a failure to a specific node.
  const attention=r=>r.id>=2&&r.attempts>=3&&r.failed>=2&&r.failed/r.attempts>=.2;
  const period=span=>(paused||background?'采样末段 ':'最近 ')+Number((span/1000).toFixed(1))+' 秒';
  const failureKinds=q=>causes.filter(([k])=>q[k]>0).sort(([a],[b])=>q[b]-q[a]);
  function diagnosis(row,hits){
    if(row.id<2)return ['plain','合并统计','此处汇总了无法单独归属的连接。请从列表选择已识别的应用，分别核对。'];
    if(!row.attempts)return ['plain','暂无 TCP 样本',row.directUdp+row.proxyUdp?
      '已看到 UDP 活动，暂时无法判断 TCP 建连质量。可在应用中打开新页面后复测。':
      '请在应用中打开新页面。已有连接可能被复用，暂时无法判断 TCP 建连质量。'];
    const top=hits[0],low=row.attempts<3;
    if(!top)return low?['plain','样本较少','目前只有 '+row.attempts+' 次尝试，暂不判断连接稳定性。']:
      ['good','本次建连均成功','若加载仍然缓慢，可在「应用流量」查看上下行速率。'];
    const n=row.dials[top[0]],tied=hits.filter(([key])=>row.dials[key]===n);
    const tone=attention(row)||group==='recent'?'watch':'plain';
    if(low&&group!=='recent')return [tone,'样本较少 · '+row.failed+' 次失败','请重试常用操作，再对照新增尝试和失败次数。暂不判断连接稳定性。'];
    if(tied.length>1)return [tone,'多类失败并列',tied.map(v=>v[1]).join('、')+'各 '+n+' 次。重试后核对相应时间的连接记录，分别排查。'];
    if(group==='recent')return [tone,top[1]+' · 新增 '+n+' 次',top[2]];
    const title=row.failed===1?'1 次失败 · '+top[1]:
      top[1]+' · 占失败次数的 '+share(n/row.failed);
    return [tone,title,(row.failed===1?'先重试。若再次出现，':'')+top[2]];
  }
  function recentDials(row){
    const recent=$('.at-recent'),sample=row.recent;
    recent.hidden=!!baseline||!sample||group==='recent';
    label(recent,recent.hidden?'':period(sample.span)+' · '+
      (sample.attempts?'新增 '+sample.attempts+' 次尝试，失败 '+sample.failed+' 次':'无新增尝试'));
  }
  // This comparison is passive. Keep only a counter baseline for the selected
  // id, never a process name or a list of destinations. Unlike rate samples,
  // cumulative counters remain comparable when focus moves to the target app.
  const recheck=$('.at-recheck'),observation=$('#at-observation'),checkLink=$('.at-checklink');
  const evidenceFor=key=>key==='dns'?'dns':key==='unreachable'?'network':key==='timeout'?'https':'';
  const links={dns:'查看 DNS 排查依据',network:'查看本地网络依据',https:'核对当前线路',proxy:'检查系统代理'};
  function healthLink(button,id,target){
    button.hidden=!target||masked||id<2||!canDiagnose?.();
    label(button,button.hidden?'':links[target]+' ›');
    button.onclick=button.hidden?null:()=>{
      if(!quality||!canDiagnose?.()||liveTarget()?.id!==id)return;
      dismiss(false);action('health',{evidence:target});
    };
  }
  let baseline=null;
  function resetObservation(){
    baseline=null;observation.hidden=true;$('.at-window').hidden=true;
    $('.at-insight').hidden=false;checkLink.hidden=true;checkLink.onclick=null;
    recheck.setAttribute('aria-expanded','false');label(recheck,'复测');
    for(const item of observation.children)label(item,'');
  }
  function pathCounts(proxy,direct,format){
    return [proxy?'代理 '+format(proxy):'',direct?'直连 '+format(direct):''].filter(Boolean).join(' · ');
  }
  function drawPath(row){
    if(baseline&&(baseline.id!==row.id||masked||paused))resetObservation();
    const proxy=row.proxyTcp+row.proxyUdp,direct=row.directTcp+row.directUdp,mixed=proxy>0&&direct>0;
    const activePath=pathCounts(proxy,direct,n=>n+' 条');
    const history=pathCounts(row.proxyDown+row.proxyUp,row.directDown+row.directUp,amount);
    label($('.at-path-title'),(mixed?'混合路径 · ':'')+(activePath||'暂无活动连接'));
    label($('.at-path-note'),activePath?'经过星轨 · TCP '+(row.proxyTcp+row.directTcp)+' 条 · UDP '+(row.proxyUdp+row.directUdp)+' 条':
      history?'本次会话 · '+history:'未观测到传输流量，无法确认路径');
    recheck.hidden=row.id<2||masked;
    recheck.title=baseline?'结束本次复测':group==='all'&&!liveOnly?'只对比星轨收到的新数据，不发起联网请求':
      '返回全部并保留所选应用，切换窗口后仍可比较增量';
    recheck.disabled=paused||resuming;
    if(!baseline)return;
    const q=row.dials,base=baseline.dials,success=q.opened-base.opened;
    const failed=causes.filter(([key])=>q[key]>base[key]);
    const reasons=failed.map(([key,name])=>name+' '+(q[key]-base[key])+' 次').join('、');
    const delta=pathCounts(row.proxyDown+row.proxyUp-baseline.proxy,row.directDown+row.directUp-baseline.direct,amount);
    const seconds=Math.floor((snapshot.elapsed-baseline.elapsed)/1000);
    let title='请切到应用，重试刚才的操作',tip='回到星轨即可查看新增流量和建连结果。复测不会主动联网。',target='';
    if(reasons||success){
      title=reasons?'复测中出现建连失败':'本段新增建连均成功';
      tip=reasons?reasons+'。无法据此判断是哪条线路失败。':'若页面仍未加载，请检查应用或目标服务。';
      if(failed.length===1){
        target=evidenceFor(failed[0][0]);
        if(!target)tip=reasons+'。'+failed[0][2];
      }
    }else if(delta){
      title='已观察到新流量';tip='没有新增 TCP 尝试，可能复用了已有连接或使用了 UDP。';
    }else if(seconds>=4){
      title='暂未观察到新流量或 TCP 尝试';
      tip='尝试刷新未缓存的内容，并核对应用自己的代理设置。没有新增记录也可能是应用空闲。';
      if(!row.live)target='proxy';
    }
    healthLink(checkLink,row.id,target);
    label($('.at-result'),title);
    label($('.at-attempts'),reasons||success?'新增 TCP 成功 '+success+' 次 · 失败 '+(row.failed-baseline.failed)+' 次':'');
    label($('.at-delta'),snapshot.elapsed>baseline.elapsed?'已观察 '+seconds+' 秒 · '+(delta||'暂无新增流量'):'从上次采样开始对比');
    label($('.at-tip'),tip);
    observation.dataset.tone=reasons?'watch':success?'good':'plain';
  }
  recheck.onclick=()=>{
    const row=liveTarget();
    if(!quality||!row||paused||resuming)return;
    if(baseline){resetObservation();drawPath(row);recentDials(row);return}
    // Changing windows resets the rolling filter. Keep the selected app in
    // view for the explicit retest, even if its live connections disappear.
    if(group!=='all'||liveOnly){
      selectGroup('all');liveOnly=false;active.setAttribute('aria-pressed','false');
      drawList();elements.get(row.id)?.scrollIntoView({block:'nearest'});
    }
    baseline={id:row.id,elapsed:snapshot.elapsed,failed:row.failed,dials:row.dials,
      proxy:row.proxyDown+row.proxyUp,direct:row.directDown+row.directUp};
    observation.hidden=false;$('.at-window').hidden=false;$('.at-insight').hidden=true;
    label(recheck,'结束复测');recheck.setAttribute('aria-expanded','true');
    drawPath(row);observation.scrollIntoView({block:'nearest'});
  };
  function drawQuality(current){
    const recent=group==='recent',row=recent?{...current,...current.recent}:current;
    const q=row.dials,reasons=$('.at-reasons'),ratio=row.attempts?q.opened/row.attempts:null;
    const ring=$('.at-share');
    ring.dataset.watch=recent||attention(row)?'1':'0';
    label($('.at-volume'),recent?period(row.span)+' · '+row.attempts+' 次尝试':freshness(row));
    ring.title='TCP 建连成功率 '+share(ratio);ring.setAttribute('aria-label',ring.title);
    label(ring.firstElementChild,share(ratio));ring.style.setProperty('--at-arc',(ratio||0)*360+'deg');
    [q.opened,row.failed,mean(q)].forEach((v,i)=>label(qNumbers[i],v));
    drawPath(current);
    const hits=failureKinds(q);
    reasons.replaceChildren();
    for(const [key,title] of hits){
      const line=make('div','at-cause'),bar=make('span','at-causebar'),fill=make('i');
      fill.style.width=100*q[key]/row.failed+'%';bar.append(fill);
      line.append(make('span','',title),bar,make('b','',q[key]+' 次'));reasons.append(line);
    }
    const [tone,summary,advice]=diagnosis(row,hits);
    $('.at-insight').setAttribute('aria-label',recent?'近期新增失败分析':'本次会话建连分析');
    $('.at-insight').dataset.tone=tone;label($('.at-summary'),summary);
    label($('.at-advice'),advice);recentDials(row);
    const top=hits[0]?.[0],second=hits[1]?.[0];
    const clearLead=(recent||row.attempts>=3)&&(!second||q[top]!==q[second]);
    healthLink($('.at-follow'),row.id,clearLead?evidenceFor(top):!row.attempts&&!row.live?'proxy':'');
    const mixed=(row.proxyTcp||row.proxyUdp)&&(row.directTcp||row.directUdp);
    label($('.at-detail-note'),(row.id===0?'归属未核实。':row.id===1?'超过 128 个程序名，已合并。':'')+
      (mixed&&row.id>=2?'同一应用可同时走代理和直连，无法将建连失败归到其中一条路径。':
        '仅衡量 TCP 建连，不代表服务响应或页面加载成功。'));
  }
  const routeToggle=$('.at-route'),plan=$('#at-plan'),choices=plan.querySelectorAll('.at-choices button');
  let draft=null;
  function routeState(row,expanded=false,target){
    const allow=!!row&&row.id>=2&&!masked&&inSession();
    const review=allow?client.ruleEdit?.appPlan?.(row.name,target,!expanded):null;
    routeToggle.hidden=!review;
    draft=expanded&&review?review.seed:null;
    plan.hidden=!draft;routeToggle.setAttribute('aria-expanded',String(!!draft));
    label($('.at-rulehead span'),draft?review.summary:'');
    label($('.at-impact'),draft?review.impact+'  →  '+review.target:'');
    const note=$('.at-caution');label(note,draft?review.warnings:'');note.hidden=!note.textContent;
    for(const b of choices)b.setAttribute('aria-pressed',String(b.value===draft?.action));
  }
  function refreshPlan(row){
    if(draft&&row?.name===draft.name&&!masked&&client.ruleEdit?.validAppSeed(draft))return;
    routeState(row);
  }
  function liveTarget(){
    const row=snapshot?.rows.get(selected);
    if(row&&row.id>=2&&!masked&&inSession()&&!background)return row;
  }
  routeToggle.onclick=()=>{
    const row=liveTarget();routeState(row,!draft);
    if(draft){card.scrollTop=0;plan.scrollIntoView({block:'nearest'})}
  };
  for(const b of choices)b.onclick=()=>{
    const row=liveTarget();
    if(!row||row.name!==draft?.name||!client.ruleEdit?.validAppSeed(draft)){routeState(row);return}
    routeState(row,true,b.value);
  };
  $('.at-edit').onclick=()=>{
    const row=liveTarget(),appSeed=draft;
    if(!row||row.name!==appSeed?.name||!client.ruleEdit?.validAppSeed(appSeed)){routeState(row);return}
    dismiss(false);action('ruleEdit',{appSeed});
  };
  function drawDetail(row){
    refreshPlan(row);
    pick.hidden=!!row;card.hidden=!row;
    if(!row){
      resetObservation();label($('.at-path-title'),'');label($('.at-path-note'),'');
      label($('#at-name'),'');$('#at-name').removeAttribute('title');
      $('.at-follow').onclick=null;$('.at-follow').hidden=true;
      $('.at-reasons').replaceChildren();label($('.at-advice'),'');label($('.at-summary'),'');label($('.at-recent'),'');
      for(const el of qNumbers)label(el,'');
      series=[];inspecting=graphId=null;marker.hidden=true;
      graph.removeAttribute('aria-valuetext');
      return;
    }
    const ratio=snapshot.total?row.total/snapshot.total:null;
    const name=display(row),ring=$('.at-share');
    label($('#at-name'),name);$('#at-name').title=name;
    if(quality){drawQuality(row);return}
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
          <span class="at-qline" hidden></span>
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
    find('.at-line2').hidden=quality;find('.at-qline').hidden=!quality;
    if(quality){
      const recent=group==='recent',focus=recent||attention(row);
      el.dataset.watch=focus?'1':'0';
      const percent=share(row.attempts?row.dials.opened/row.attempts:null);
      label(find('strong'),percent);
      let details=row.attempts?row.attempts+' 次尝试 · '+row.failed+' 次失败 · '+mean(row.dials):'暂无 TCP 建连';
      if(recent){
        const kinds=failureKinds(row.dials);
        const kind=kinds.length===1?kinds[0][1]:kinds.length+' 类失败';
        details=period(row.span)+' · 新增失败 '+row.failed+' 次 · '+kind;
      }
      label(find('.at-qline'),details);el.setAttribute('aria-label',name+'，'+(!recent&&focus?'需关注，':'')+'建连成功率 '+percent+'，'+details);
      find('.at-track i').style.width=(row.attempts?row.dials.opened/row.attempts*100:0)+'%';
    }
    return el;
  }
  function missingAdvice(){
    const s=client.state;
    if(['starting','closing','stopping','attention'].includes(s.tun?.phase))return '请先核对 TUN 状态，待网络稳定后在应用中打开新页面。';
    if(s.tun?.active)return '星轨 TUN 已开启。请在应用里刷新页面，核对应用的独立代理设置和实际进程名。';
    if(s.lease==='external')return '系统正使用其他代理。请核对系统代理以及应用自己的代理设置，再打开新页面。';
    if(s.lease==='off')return '系统代理已关闭。请核对该应用是否单独指向星轨，再打开新页面。';
    if(s.lease==='owned')return '星轨已接管系统代理，部分应用会使用独立设置。请在应用中打开新页面，并核对实际进程名。';
    return '请核对系统代理和应用自己的代理设置，再打开新页面，按实际进程名查找。';
  }
  const guide=$('.at-guide');
  function drawPick(){
    const help=quality&&!masked&&!liveOnly&&group==='all'&&!!search.value.trim()&&!options.length;
    pick.dataset.guide=help?'1':'0';$('.at-pick strong').hidden=!help;
    guide.hidden=!help||!canDiagnose?.();
    $('.at-pick .at-old').hidden=!help||!canInspect;
    label($('.at-pick p'),help?(paused?'请先继续刷新。':missingAdvice())+' 未匹配的流量也可能归入「未识别应用」或「其他应用」。':
      group==='recent'?'只看最近连续采样的已识别应用，最多 60 秒。要切到别的窗口重试，请先在「全部」选中应用，点击「复测」。':
      quality?'选择应用查看建连详情':'选择应用查看速率和链路');
  }
  guide.onclick=()=>{
    if(!quality||!inSession()||masked||guide.hidden||pick.hidden||!canDiagnose?.())return;
    dismiss(false);action('health',{evidence:'proxy'});
  };
  for(const button of pane.querySelectorAll('.at-old'))button.onclick=()=>{
    if(!inSession()||!quality||masked||!canInspect||button.hidden||button.closest('[hidden]'))return;
    dismiss(false);action('independence');
  };
  function drawList(reset=false){
    if(!snapshot)return;
    const key=order.value,query=search.value.trim().toLowerCase();
    let pool=Array.from(snapshot.rows.values());
    if(quality){
      const recognized=pool.filter(r=>r.id>=2&&r.attempts>=3);
      const groups={all:pool,
        common:recognized.sort((a,b)=>b.attempts-a.attempts||a.id-b.id).slice(0,5),
        watch:recognized.filter(attention),
        recent:pool.filter(r=>r.recent?.failed).map(r=>({...r,...r.recent}))};
      for(const b of segments){
        const count=groups[b.value].length;
        label(b.firstElementChild,b.value==='recent'&&!snapshot.span?'—':String(count));
        b.toggleAttribute('data-new',b.value==='recent'&&count>0);
        if(b.value==='recent')b.setAttribute('aria-label','新增失败，'+
          (snapshot.span?period(snapshot.span)+'，'+count+' 个已识别应用':'等待连续采样'));
      }
      pool=groups[group];
    }
    options=pool.filter(r=>(!liveOnly||r.live)&&display(r).toLowerCase().includes(query));
    options.sort((a,b)=>key==='name'?byName.compare(display(a),display(b))||a.id-b.id:
      (b[key]??-1)-(a[key]??-1)||(quality?b.attempts-a.attempts:b.total-a.total)||a.id-b.id);
    if(!options.some(r=>r.id===selected))selected=options[0]?.id??null;
    const focused=list.contains(document.activeElement);
    const keep=new Set(options.map(r=>r.id));
    for(const [id,el] of elements)if(!keep.has(id)){el.remove();elements.delete(id)}
    for(let i=0;i<options.length;i++){
      const el=entry(options[i]);
      if(list.children[i]!==el)list.insertBefore(el,list.children[i]||null);
    }
    noMatch.hidden=!!options.length;list.hidden=!options.length;
    if(!options.length)label(noMatch.firstElementChild,group==='recent'&&!pool.length?
      (!snapshot.span?paused?'继续刷新后开始统计新增失败。':'等待下一次采样，历史失败不计入这里。':period(snapshot.span)+'，已识别的应用没有新增失败。'):
      group==='common'&&!pool.length?'尚无尝试达到 3 次的已识别应用。':
      group==='watch'&&!pool.length?'暂无已识别应用达到关注条件。可在统计说明中查看标准。':
      query&&(liveOnly||group!=='all')?'当前筛选范围内没有匹配的应用':query?'没有匹配的应用':'当前没有活动连接');
    drawPick();drawDetail(snapshot.rows.get(selected));
    if(reset)list.scrollTop=0;
    if(focused)(elements.get(selected)||search).focus({preventScroll:true});
  }
  function choose(id,focus){
    const el=elements.get(id);
    if(!el||!snapshot)return;
    const old=elements.get(selected);
    if(old){old.tabIndex=-1;old.setAttribute('aria-selected','false')}
    if(selected!==id)card.scrollTop=0;
    selected=id;el.tabIndex=0;el.setAttribute('aria-selected','true');
    drawDetail(snapshot.rows.get(id));
    if(focus){
      el.focus({preventScroll:true});
      el.scrollIntoView({block:'nearest',inline:'nearest'});
    }else if(innerWidth<680)card.scrollIntoView({block:'nearest'});
  }
  function showEmpty(title,note,target=''){
    main.hidden=true;empty.hidden=false;
    $('.at-empty .at-old').hidden=true;
    label(empty.querySelector('strong'),title);label(empty.querySelector('p'),note);
    next.hidden=!target;next.dataset.target=target;
    if(target)label(next.firstElementChild,target==='home'?'回到概览':target==='proxy'?'检查系统代理':'查看接管状态');
  }
  function statusText(text,state){
    status.dataset.state=state;label(status,text);
  }
  function drawNoRows(){
    if(quality){
      showEmpty('暂无建连记录',missingAdvice()+' 暂未看到经过星轨的应用流量，无法判断应用是否联网。',canDiagnose?.()?'proxy':'');
      $('.at-empty .at-old').hidden=masked||!canInspect;
      return;
    }
    const external=client.state?.lease==='external',off=client.state?.lease==='off';
    showEmpty('暂无应用流量',external?'系统正在使用其他代理。经过星轨的连接会显示在这里。':'应用通过星轨建立连接后，这里会自动更新。',
      canCenter&&(external||off)?'center':'');
  }
  function draw(){
    const any=!!snapshot?.rows.size;
    hold.disabled=!any;mask.disabled=false;
    statusText((paused||background?'已暂停 · ':'')+date.format(started)+' 起',paused||background?'paused':'live');
    if(!any){
      clearCounts();
      elements.clear();options=[];list.replaceChildren();drawDetail(null);selected=null;
      drawNoRows();
      return;
    }
    main.hidden=false;empty.hidden=true;
    [snapshot.attempts,share(snapshot.attempts?snapshot.opened/snapshot.attempts:null),mean(snapshot),snapshot.attempts-snapshot.opened].forEach((v,i)=>label(qTotals[i],v));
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
    clearCounts();
    for(const el of [...amounts,...qTotals,...speeds,...targets,$('.at-volume'),$('.at-range'),$('.at-peak'),$('.at-detail-note')])label(el,'');
    for(const path of plot.querySelectorAll('path:not(.at-grid)'))path.setAttribute('d','');
    plot.removeAttribute('aria-label');main.hidden=true;
    const share=$('.at-share');
    share.removeAttribute('title');share.removeAttribute('aria-label');share.removeAttribute('style');label(share.firstElementChild,'');
    hold.disabled=mask.disabled=true;
  }
  function reset(){
    clearData();epoch=started=0;mode='';order.value=quality?'failed':'total';search.value='';
    liveOnly=false;active.setAttribute('aria-pressed','false');freeze(false);selectGroup('all');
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
    if(mode===state&&(mode!=='live'||s.epoch===epoch&&s.startedAt===started)){
      if(snapshot&&!snapshot.rows.size)drawNoRows();
      else if(snapshot){
        refreshPlan(snapshot.rows.get(selected));
        if(!options.length)drawPick();
      }
      return;
    }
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
      enabled=m.appTraffic===true;canCenter=m.center===true;canInspect=m.localCheck===true;front=!m.hidden&&!m.compact&&!m.fullscreen;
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
    reset();privacy(false);background=false;setQuality(false);
    if(focus&&restore?.isConnected)restore.focus({preventScroll:true});
    restore=null;schedule('appTraffic');
  }
  function open(section){
    if(!shown()||document.querySelector('dialog[open]'))return;
    setQuality(section==='quality');restore=document.activeElement;pane.showModal();sync(visible);schedule('appTraffic');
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
    if(target==='proxy'&&quality&&canDiagnose?.()&&inSession()){
      dismiss(false);action('health',{evidence:'proxy'});return;
    }
    if(target==='home'&&mode==='idle'||target==='center'&&canCenter&&inSession()){
      dismiss();action(target);
    }
  };
  explain.onclick=()=>{scope.hidden=!scope.hidden;explain.setAttribute('aria-expanded',String(!scope.hidden))};
  change.onclick=()=>{
    setQuality(!quality);card.scrollTop=main.scrollTop=0;
    if(snapshot){draw();drawList(true)}
  };
  mask.onclick=()=>{privacy(!masked);if(snapshot&&!snapshot.rows.size)drawNoRows();else drawList()};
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
  for(const b of segments)b.onclick=()=>{
    if(!quality||!inSession()||group===b.value)return;
    if(baseline)resetObservation();
    selectGroup(b.value);selected=null;card.scrollTop=0;
    order.value=group==='common'?'attempts':'failed';drawList(true);
  };
  search.oninput=()=>drawList(true);
  order.onchange=()=>{selected=null;drawList(true)};
  active.onclick=()=>{liveOnly=!liveOnly;active.setAttribute('aria-pressed',String(liveOnly));drawList(true)};
  noMatch.querySelector('button').onclick=()=>{
    liveOnly=false;search.value='';selectGroup('all');active.setAttribute('aria-pressed','false');drawList(true);search.focus();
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
