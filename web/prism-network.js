'use strict';
// In-memory view of the same native traffic samples as the detailed monitor.
// Missing samples stay missing, including when the window was asleep.
window.PrismNetwork=function({chart,client,read,root,make,btn,icon,label,format,view,go,notify,motion,schedule}){
  const $=s=>root.querySelector(s);
  const verge=window.PrismVergeTraffic;
  const titles=['下载','上传','延迟'],glyphs=['download','upload','gauge'];
  let stamp='',serial=-1,history=[],kind=0,period=60,cursor=null,pageRoot=null,signature='',lastFrame=0;
  let pinnedAt=null,plottedAt=0,plottedLimit=1,plotted=null,archive=null;
  // A local link change invalidates latency estimates, not recorded byte counts.
  // Redraw from the bridge's existing evidence. Never initiate a network test here.
  let linkAt=0,latencyStamp='';
  function linkChanged(){linkAt=Date.now();window.PrismDiagnostics?.linkChanged(linkAt);schedule?.('localLink')}
  window.addEventListener('offline',linkChanged);
  window.addEventListener('online',linkChanged);
  function since(s){
    const n=s?.networkRecovery;
    if(navigator.onLine===false||['checking','waiting'].includes(n?.phase))return Infinity;
    return Math.max(linkAt,n?.generation>0&&Number.isSafeInteger(n.updatedAt)?n.updatedAt:0);
  }
  const round=n=>Number(n.toFixed(1)),pad=n=>String(n).padStart(2,'0');
  const time=verge?.formatTrafficName||(t=>{const d=new Date(t);return [d.getHours(),d.getMinutes(),d.getSeconds()].map(pad).join(':')});
  function axisTime(t){
    if(!verge)return time(t);
    return period>300?verge.formatTrafficHourMinute(t):verge.formatTrafficMinuteSecond(t);
  }
  function fmt(n,i){
    if(n==null)return ['—',''];
    if(i===2)return [Math.round(n)+'','ms'];
    if(verge?.formatRate)return verge.formatRate(n);
    const [value,unit]=format(n);
    return [value.replace(/(\.\d*?[1-9])0+$|\.0+$/,'$1'),unit];
  }
  function timeOf(v){
    if(typeof v==='number')return v;
    if(typeof v!=='string'||v.length>50)return NaN;
    const m=/^\/Date\((-?\d+)(?:[+-]\d{4})?\)\/$/.exec(v);
    return m?Number(m[1]):/^\d{4}-\d\d-\d\dT/.test(v)?Date.parse(v):NaN;
  }
  // Region tests and independent site checks use different targets. Keep their
  // source visible and never project a reading into a second subscription.
  function readings(s,shot,now){
    const result=new Map();
    if(!s?.running||s.uncertain||shot.Error||shot.Mode!==s.mode)return result;
    const cutoff=since(s);
    if(cutoff>now)return result;
    for(const g of shot.Regions||[])if(!g.Error)for(const n of g.Nodes||[]){
      const t=timeOf(n.At);
      if(!Number.isSafeInteger(t)||t>now||t<now-600000||t<s.startedAt||t<cutoff||!n.Name||
         !Number.isInteger(n.Delay)||n.Delay<0||n.Delay>65535)continue;
      if((result.get(n.Name)?.time||0)<t)result.set(n.Name,{time:t,ms:n.Delay||null});
    }
    return result;
  }
  function decorate(rows){
    const state=client.state;if(!state?.running)return;
    const baseline=readings(state,read().snapshot,Date.now());
    const site=document.getElementById('testSite'),cutoff=since(state);
    const target=site.selectedOptions[0]?.textContent||'独立测速';
    for(const r of rows)if(r.id===state.profileId&&r.available){
      if(r.ms&&cutoff&&(client.siteReading?.(r.name,site.value||'cloudflare')?.at||0)<cutoff)r.ms=null;
      if(r.ms){r.measure=target;continue}
      const known=baseline.get(r.name);if(known?.ms){r.ms=known.ms;r.measure='评分基准'}
      else if(known&&known.ms===null)r.baselineTimeout=true;
    }
  }
  function healthReading(m){
    const s=client.state,r=m?.active,shot=read().snapshot,now=Date.now();
    if(!r||!s||s!==m.s||!s.running||!s.startedAt||s.pending||s.changedProfile||s.uncertain||
       s.balanced||s.mode==='direct'||client.private||s.private||r.id!==s.profileId||!r.available||
       !shot||shot.Error||shot.Mode!==s.mode||s.mode==='global'&&shot.Node!==r.name)return null;
    const change=s.networkRecovery;
    if(change?.generation&&(!change.updatedAt||change.updatedAt>now||['waiting','checking','paused'].includes(change.phase)))return null;
    const point=readings(s,shot,now).get(r.name);
    if(!point||!point.ms||change?.updatedAt&&point.time<change.updatedAt)return null;
    return {at:point.time,ms:point.ms};
  }
  const metrics=titles.map((name,i)=>{
    const b=btn('pm-meter','activity',name+'详情');b.dataset.kind=String(i===2?1:0);
    b.innerHTML='<span class="pm-metric"><span class="pm-meter-label"><i>'+icon(glyphs[i],15)+'</i>'+name+'</span><span class="pm-val"><b>—</b><span></span></span></span><svg viewBox="0 0 108 48" class="pm-spark" preserveAspectRatio="none" aria-hidden="true"></svg>';
    $('.pm-stats').append(b);return {b,value:b.querySelector('b'),unit:b.querySelector('.pm-val span'),spark:b.querySelector('svg.pm-spark'),last:''};
  });
  // Point inspection uses the exact bucket drawn in the miniature chart,
  // independent of the live value. A missing observation is never a zero.
  const canPeek=matchMedia('(min-width:990px) and (min-height:600px)');
  let inspector=null;
  function mirror(i,when){
    if(i>1)return '';
    const j=1-i,other=metrics[j],svg=other.spark,plot=other.plot;
    let dot=svg.querySelector('.c4-peer');
    const sample=when!=null&&plot?.id===stamp?plot.list.find(p=>p.time===when):null;
    const value=sample?.values[j];
    if(!Number.isFinite(value)||!svg.clientWidth){dot?.remove();return ''}
    if(!dot){
      dot=document.createElementNS('http://www.w3.org/2000/svg','g');dot.classList.add('c4-peer');
      dot.innerHTML='<path d="M0 1V46" stroke="currentColor" stroke-opacity=".5" stroke-dasharray="2 2"/><circle r="3.25" fill="currentColor" stroke="var(--pm-surface)" stroke-width="1.2"/>';
      svg.append(dot);
    }
    const x=round(106*(1-(plot.now-when)/(plot.seconds*1000)));
    dot.setAttribute('transform','translate('+x+' 0)');
    dot.lastChild.setAttribute('cy',round(43-Math.min(1,value/plot.peak)*38));
    return (i===0?'↑ ':'↓ ')+fmt(value,j).join(' ');
  }
  for(const [i,m] of metrics.entries()){
    const peek=make('span','pc-peek'),clock=make('span'),reading=make('strong');
    peek.hidden=true;peek.setAttribute('aria-hidden','true');
    const paired=make('span','c4-pair');paired.hidden=true;
    peek.append(clock,reading,paired);m.b.append(peek);
    let at=null,pointer=null;
    const close=()=>{
      if(inspector===m){inspector=null;mirror(i,null)}
      at=pointer=null;peek.hidden=true;
      m.spark.querySelector('.pc-cursor')?.remove();
      if(m.hint&&m.b.title!==m.hint)m.b.title=m.hint;
      m.b.removeAttribute('aria-description');
    };
    function draw(){
      const plot=m.plot;
      if(!plot||!canPeek.matches||view()!=='home'||document.hidden||!plot.list.length||
         plot.id!==stamp||!client.state?.running||document.querySelector('dialog[open]'))return close();
      const {list,now,seconds,peak,lone}=plot;
      if(pointer!=null){
        const pos=m.spark.getBoundingClientRect();
        if(!pos.width||pointer<pos.left-1||pointer>pos.right+1)return close();
        at=now+((pointer-pos.left)*108/pos.width/106-1)*seconds*1000;
      }
      const sample=list[nearest(list,at)],value=sample?.values[i];
      if(value==null||!Number.isFinite(value))return close();
      const x=round(106*(1-(now-sample.time)/(seconds*1000)));
      const y=lone?31:round(43-Math.min(1,value/peak)*38);
      const stampText=time(sample.time),unit=fmt(value,i).join(' ');
      if(inspector&&inspector!==m)inspector.dismiss();
      inspector=m;
      const peer=mirror(i,sample.time);
      label(clock,stampText);label(reading,unit);label(paired,peer);paired.hidden=!peer;
      if(peek.hidden)peek.hidden=false;
      if(m.b.hasAttribute('title'))m.b.removeAttribute('title');
      const desc=stampText+' · '+unit+(peer?' · '+titles[1-i]+' '+peer.slice(2):'');
      if(m.b.getAttribute('aria-description')!==desc)m.b.setAttribute('aria-description',desc);
      let cursor=m.spark.querySelector('.pc-cursor');
      if(!cursor){
        cursor=document.createElementNS('http://www.w3.org/2000/svg','g');cursor.classList.add('pc-cursor');
        cursor.innerHTML='<path d="M0 1V46" stroke="currentColor" stroke-opacity=".58" stroke-dasharray="2 2"/><circle r="3.25" fill="currentColor" stroke="var(--pm-surface)" stroke-width="1.2"/>';
        m.spark.append(cursor);
      }
      cursor.setAttribute('transform','translate('+(lone?Math.max(5,Math.min(103,x)):x)+' 0)');
      cursor.lastChild.setAttribute('cy',y);
    }
    m.spark.addEventListener('pointermove',e=>{
      if(e.pointerType==='touch'||!canPeek.matches)return;
      pointer=e.clientX;draw();
    });
    m.spark.addEventListener('pointerleave',close);
    m.b.addEventListener('blur',close);m.b.addEventListener('click',close);
    m.b.addEventListener('keydown',e=>{
      if(e.key==='Escape'&&!peek.hidden){e.stopPropagation();close();return}
      if(e.ctrlKey||e.metaKey||e.altKey||!canPeek.matches||!['ArrowLeft','ArrowRight'].includes(e.key))return;
      const list=m.plot?.list;if(!list?.length||!m.spark.clientWidth)return;
      const step=e.key==='ArrowLeft'?-1:1;
      let index=at==null?(step<0?list.length-1:0):nearest(list,at)+step;
      while(list[index]&&list[index].values[i]==null)index+=step;
      if(!list[index])return;
      e.stopPropagation();e.preventDefault();pointer=null;at=list[index].time;draw();
    });
    m.dismiss=close;m.refresh=()=>{if(!peek.hidden)draw()};m.clear=()=>{m.plot=null;m.last='';if(!peek.hidden)close()};
  }
  function sample(){
    const {snapshot:s,serial:seq,shellHidden}=read(),state=client.state;
    const cutoff=since(state);
    const id=[state?.epoch,state?.profileId,!!state?.running,state?.mode,state?.selected,s.Node].join('|');
    if(id!==stamp){for(const m of metrics)m.clear();history=[];stamp=id;cursor=pinnedAt=null;signature='';serial=-1;archive=plotted=null}
    const net=[state?.networkRecovery?.generation,cutoff].join('|');
    if(net!==latencyStamp){
      metrics[2].clear();latencyStamp=net;history=[];serial=-1;metrics[2].last='';
      if(kind){cursor=pinnedAt=null;signature='';plotted=null}
    }
    // The canonical raw log stays with TrafficChart. Drop this view's extra
    // buckets and hover references in the tray, miniature and expert views.
    if(shellHidden||document.hidden||root.hidden){
      for(const m of metrics)if(m.plot)m.clear();
      archive=plotted=null;cursor=pinnedAt=null;signature='';
    }
    if(serial===seq||!state?.running)return;
    serial=seq;
    if(!s.Mode)return;
    const now=Date.now(),leaf=state.mode==='rule'&&state.defaultTarget?state.defaultPath?.at(-1)||state.defaultTarget:state.route?.at(-1)||state.selected;
    if(history.length&&history.at(-1).time>now)history=[];
    const observation=readings(state,s,now).get(leaf);
    const valid=!s.Error&&!state.uncertain&&s.Mode===state.mode&&state.mode!=='direct'&&leaf!=='DIRECT'&&(s.Mode!=='global'||s.Node===leaf);
    // ActiveDelay has no timestamp and may have come from the previous network.
    if(cutoff&&!observation)return;
    const v=!valid?null:observation?observation.ms:s.Node===leaf&&s.ActiveDelay>0&&s.ActiveDelay<65536?s.ActiveDelay:null;
    const t=observation&&valid?observation.time:now;
    if(history.length&&(history.at(-1).time>=t||!observation&&history.at(-1).values[2]===v))return;
    history.push({time:t,values:[null,null,v],leaf});
    if(history.length>400)history.shift();
  }
  function lines(rows,i,end,seconds,w,h,max,gap,paint,id,thick=1.8){
    const start=end-seconds*1000;let last=null,groups=[],seq=[],markup='';
    for(const p of rows){
      const v=p.values[i];
      if(p.time<start||p.time>end)continue;
      if(last!=null&&(p.from??p.time)-last>gap||v==null){if(seq.length)groups.push(seq);seq=[]}
      if(v==null){last=null;continue}
      const x=round((p.time-start)/(end-start)*w),y=round(h-3-Math.min(1,v/max)*(h-8));
      seq.push([x,y]);last=p.to??p.time;
    }
    if(seq.length)groups.push(seq);
    if(!groups.length)return '';
    markup='<defs><linearGradient id="'+id+'" x1="0" x2="0" y1="0" y2="1"><stop stop-color="'+paint+'" stop-opacity=".23"/><stop offset="1" stop-color="'+paint+'" stop-opacity=".015"/></linearGradient></defs>';
    for(const pts of groups){
      const [xf,yf]=pts[0],[xl,yl]=pts.at(-1);let d='M'+xf+' '+yf;
      if(pts.length>1){
        for(let k=1;k<pts.length;k++){
          const [x,y]=pts[k],[a,b]=pts[k-1],c=round((x-a)*.3);
          d+='C'+round(a+c)+' '+b+' '+round(x-c)+' '+y+' '+x+' '+y;
        }
        markup+='<path d="'+d+'V'+h+'H'+xf+'Z" fill="url(#'+id+')"/><path d="'+d+'" fill="none" stroke="'+paint+'" stroke-width="'+thick+'" stroke-linecap="round" stroke-linejoin="round" vector-effect="non-scaling-stroke"/>';
      }
      if(i===2||pts.length===1)markup+='<circle cx="'+xl+'" cy="'+yl+'" r="2.25" fill="'+paint+'"/>';
    }
    return markup;
  }
  function currentDelay(now){
    const last=history.at(-1);
    return client.state?.running&&last&&now>=last.time&&now-last.time<600000?last:null;
  }
  // Presentation only, never feed this into the scorer or a connection proof.
  function routeDelay(row){
    const state=client.state,last=currentDelay(Date.now()),ms=last?.values[2];
    if(!row||!row.active||row.id!==state?.profileId||row.name!==last?.leaf||
       !Number.isSafeInteger(ms)||ms<=0||ms>65535||state.uncertain||state.pending||
       state.changedProfile||state.mode==='direct'||state.balanced||last.time<since(state))return null;
    return {ms,until:last.time+600000};
  }
  function data(now,seconds=60,latencyOnly=false){
    const s=client.state,lag=[],zero=Math.max(now-seconds*1000,s?.startedAt||0);
    let rows=[];
    if(s?.running){
      if(!latencyOnly&&seconds>300&&verge?.ActivityHistory){
        archive??=new verge.ActivityHistory();
        rows=archive.read(chart.samples,s.startedAt||0,now,seconds);
      }else if(!latencyOnly){
        for(let i=chart.samples.length-1;i>=0;i--){const p=chart.samples[i];if(p.time<zero)break;if(p.time<=now)rows.push(p)}
        rows.reverse();
      }
      for(const p of history)if(p.time>=zero&&p.time<=now)lag.push(p);
    }
    const rate=rows.at(-1),speed=rate&&now-rate.time<3200?rate.values:[null,null];
    const ttl=Math.min(600000,Math.max(90000,(read().prefs.interval||60)*2200));
    const ms=currentDelay(now)?.values[2]??null;
    return {rows,lag,values:[...speed,ms],ttl};
  }
  function tick(force=false){
    const now=Date.now();
    if(!force&&now>=lastFrame&&now-lastFrame<330)return;
    lastFrame=now;
    const state=client.state,t=$('.pm-time'),start=state?.startedAt;
    if(view()==='home'&&state?.running&&start>0&&start<=now){
      const sec=Math.floor((now-start)/1000);
      label(t,[Math.floor(sec/3600),Math.floor(sec/60)%60,sec%60].map(pad).join(':'));if(t.hidden)t.hidden=false;
    }else if(!t.hidden)t.hidden=true;
    if(inspector&&view()!=='home')inspector.dismiss();
    if(view()==='activity')return plot(now);
    if(plotted||archive){archive=plotted=null;cursor=pinnedAt=null;signature=''}
    if(view()!=='home')return;
    const {rows,lag,values,ttl}=data(now,300);
    for(const [i,m] of metrics.entries()){
      const [v,u]=fmt(values[i],i);if(motion)motion.value(m.value,v,u,m.unit.textContent);else label(m.value,v);label(m.unit,u);
      const hint=values[i]==null?(!state?.running?'内核已停止':i===2?(since(state)?'等待当前网络的延迟样本':'暂无节点延迟样本'):'正在等待本机流量样本'):i===2?'最近一次节点延迟  ·  '+time(history.at(-1).time):'星轨内核实时速率';
      if(m.hint!==hint){m.hint=hint;if(!m.b.hasAttribute('aria-description'))m.b.title=hint}
      const accessible=titles[i]+'  '+v+' '+u+'，打开网络活动';
      if(m.b.getAttribute('aria-label')!==accessible)m.b.setAttribute('aria-label',accessible);
      const seconds=i===2?300:45,list=(i===2?lag:rows).filter(p=>p.time>=now-seconds*1000),peak=Math.max(1,...list.map(p=>p.values[i]||0));
      const key=[stamp,list.length,list.at(-1)?.time,values[i],peak,list.length?Math.floor(now/(i===2?4000:1000)):0].join('|');
      if(m.last===key)continue;m.last=key;
      const lone=i===2&&list.filter(point=>point.values[i]!=null).length===1;
      m.plot={list,now,seconds,peak,lone,id:stamp};
      const guide='<path d="M3 31H104" stroke="currentColor" stroke-linecap="round" stroke-dasharray="2 5" stroke-width="1.6" opacity=".42" fill="none"/>';
      if(lone){
        // A single reading has a time, but there is no trend to interpolate.
        const point=list.find(p=>p.values[i]!=null),x=Math.min(103,Math.max(5,round(106*(1-(now-point.time)/(seconds*1000)))));
        m.spark.innerHTML=guide+'<circle cx="'+x+'" cy="31" r="5.6" fill="currentColor" opacity=".17"/><circle cx="'+x+'" cy="31" r="2.9" fill="currentColor"/>';
      }else{
        m.spark.innerHTML=lines(list,i,now,seconds,106,46,peak,i===2?ttl:3200,'currentColor','pmSP'+i,1.65)||guide;
      }
    }
    // Redraw after both charts so their cursors always refer to one sample.
    inspector?.refresh();
  }
  function nearest(points,t){
    let lo=0,hi=points.length-1;
    while(lo<hi){
      const mid=(lo+hi)>>>1;
      if(points[mid].time<t)lo=mid+1;
      else hi=mid;
    }
    return lo&&Math.abs(points[lo-1].time-t)<Math.abs(points[lo].time-t)?lo-1:lo;
  }
  function entry(name,act,g,detail){
    const b=btn('pm-listrow pm-subrow',act,name);b.innerHTML='<span class="pm-glyphbox">'+icon(g,21)+'</span><span class="pm-colum"><b>'+name+'</b><small>'+detail+'</small></span>'+icon('chevron',16);
    b.disabled=!!client.state?.parallel&&act!=='log';
    return b;
  }
  function appEntry(target,show){
    const group=target.querySelector('.pm-netactions');if(!group)return;
    const button=group.querySelector('[data-act=appTraffic]');
    if(!show){button?.remove();return}
    if(!button){
      const b=entry('应用流量','appTraffic','appgraph','本次运行中各应用的速率、用量与连接');
      b.setAttribute('aria-haspopup','dialog');group.prepend(b);
    }
  }
  function activity(target,selection,appUsage=false){
    if(selection!=null)kind=+selection?1:0;
    pageRoot=target;cursor=pinnedAt=null;signature='';plotted=null;
    const longer=verge?.ActivityHistory?'<button data-sec="900">15 分钟</button><button data-sec="3600">1 小时</button>':'';
    target.innerHTML='<div class="pm-scroll pm-info-scroll"><section class="pm-group pm-graph-card">'+
      '<div class="pm-graph-header"><div class="pm-kinds" role="group" aria-label="图表内容"><button data-kind="0">传输速率</button><button data-kind="1">节点延迟</button></div><div class="pm-choice pm-duration" role="group" aria-label="时间范围"><button data-sec="60">1 分钟</button><button data-sec="300">5 分钟</button>'+longer+'</div></div>'+
      '<div class="pm-graph-legend"><span class="pm-dl"></span><span class="pm-up"></span><span class="pm-at"></span></div>'+
      '<div class="pm-sample"><svg role="img" tabindex="0" class="pm-graph" viewBox="0 0 716 212" width="100%" aria-label="最近的网络样本，使用左右方向键查看"></svg><span class="pm-graph-empty" hidden></span></div>'+
      '<div class="pm-inspect"><div class="pm-extrema"></div><span class="pm-inspect-tip">点击图表固定读数</span><button class="pm-resume" hidden>'+icon('repeat',14)+'返回实时</button></div></section>'+
      '<div class="pm-section-title">连接与统计</div><div class="pm-group pm-netactions"></div></div>';
    const group=target.querySelector('.pm-netactions');
    for(const bar of target.querySelectorAll('.pm-graph-header,.pm-graph-legend')){
      bar.style.flexWrap='wrap';bar.style.rowGap='7px';
    }
    for(const row of target.querySelectorAll('.pm-graph-header [role="group"]')){
      row.onkeydown=e=>{
        if(!['ArrowRight','ArrowLeft','Home','End'].includes(e.key)||e.target.tagName!=='BUTTON')return;
        e.preventDefault();e.stopPropagation();
        const opts=Array.from(row.children),i=opts.indexOf(e.target);
        const next=opts[e.key==='Home'?0:e.key==='End'?opts.length-1:(i+(e.key==='ArrowRight'?1:-1)+opts.length)%opts.length];
        next.focus();next.click();
      };
    }
    for(const [name,act,g,detail] of [['实时连接','connections','pulse','查看当前连接与进程'],['流量分析','analytics','gauge','查看历史用量和线路质量'],['监控记录','log','clock','查看运行事件']]){
      group.append(entry(name,act,g,detail));
    }
    appEntry(target,appUsage);
    const graph=target.querySelector('.pm-graph');
    // The enclosing sample already draws the keyboard ring in current WebView.
    if(CSS.supports('selector(:has(:focus-visible))'))graph.style.outline='none';
    target.querySelectorAll('[data-kind],[data-sec]').forEach(b=>b.onclick=()=>{if(b.dataset.sec)period=+b.dataset.sec;else kind=+b.dataset.kind;cursor=pinnedAt=null;signature='';tick(true)});
    // Hover follows the pointer, while tapping or pressing an arrow locks to an
    // actual sample timestamp. New samples must not move a pinned reading.
    let bounds=null;
    function inspect(e){
      if(!bounds){bounds=graph.getBoundingClientRect();requestAnimationFrame(()=>{bounds=null})}
      if(!bounds.width||!plotted?.sample.length)return;
      const x=(e.clientX-bounds.left)/bounds.width;
      cursor=Math.min(1,Math.max(0,(plotted.width*x-5)/plotted.span));
      plot(Date.now(),true);
    }
    function resume(){bounds=null;cursor=pinnedAt=null;plot(Date.now(),true)}
    graph.onpointermove=e=>{if(pinnedAt==null&&e.pointerType!=='touch')inspect(e)};
    graph.onpointerleave=graph.onpointercancel=graph.onblur=()=>{if(pinnedAt==null&&cursor!=null)resume()};
    graph.onclick=e=>{
      if(!plotted?.sample.length)return;
      const prior=pinnedAt;pinnedAt=null;inspect(e);
      const chosen=graph.querySelector('[data-marker]').dataset.marker;
      if(!chosen||prior===Number(chosen))return resume();
      pinnedAt=Number(chosen);cursor=null;plot(Date.now(),true);
    };
    target.querySelector('.pm-resume').onclick=e=>{e.stopPropagation();resume();graph.focus({preventScroll:true})};
    graph.onkeydown=e=>{
      if(!['ArrowLeft','ArrowRight','End','Home','Escape'].includes(e.key))return;
      if(e.key==='Escape'&&pinnedAt==null&&cursor==null)return;
      e.preventDefault();e.stopPropagation();
      if(e.key==='Escape')return resume();
      const points=plotted?.sample;
      if(!points?.length)return;
      const index=nearest(points,pinnedAt??(plottedAt-(1-(cursor??1))*period*1000));
      const next=e.key==='Home'?0:e.key==='End'?points.length-1:index+(e.key==='ArrowRight'?1:-1);
      pinnedAt=points[Math.min(points.length-1,Math.max(0,next))].time;
      cursor=null;plot(Date.now(),true);
    };
    tick(true);
  }
  // One unit per vertical axis, including zero. Choose a rounded ceiling
  // above all displayed values. The underlying measurements stay unchanged.
  function axis(peak){
    const order=kind?0:peak?Math.max(0,Math.min(8,Math.floor(Math.log2(peak)/10))):1;
    const scale=1024**order,unit=kind?'ms':['B','KB','MB','GB','TB','PB','EB','ZB','YB'][order]+'/s';
    const raw=Math.max(kind||!order?1:.25,peak/scale/4);
    const magnitude=10**Math.floor(Math.log10(raw));
    const step=([1,1.25,1.5,2,2.5,3,4,5,6,7,8,9,10].find(x=>x*magnitude>=raw)||10)*magnitude;
    const increment=kind||!order?Math.ceil(step):step;
    return {limit:increment*scale*4,text:i=>Number((i*increment).toFixed(3))+' '+unit};
  }
  function plot(now,moved=false){
    if(!pageRoot||!pageRoot.isConnected||view()!=='activity')return;
    const get=s=>pageRoot.querySelector(s),graph=get('.pm-graph');
    if(!graph)return;
    const source=(kind?history:chart.samples).at(-1);
    // Keep axis labels readable when the sidebar or window changes size.
    // Never query layout while the pointer is scrubbing the existing paths.
    const px=moved&&plotted?plotted.px:graph.clientWidth||716;
    const key=[Math.floor(now/1000),stamp,kind,period,client.state?.startedAt,px].join('|');
    const redraw=!plotted||plotted.source!==source||key!==signature||now<plottedAt;
    if(!redraw&&!moved)return;
    // Pointer and keyboard scrubbing move only the marker. Preserve the
    // underlying paths and anchor the marker to their exact time scale.
    if(redraw){
      if(kind||period<=300||!client.state?.running)archive=null;
      const {rows,lag,values,ttl}=data(now,period,!!kind),list=kind?lag:rows,indices=kind?[2]:[0,1];
      const sample=list.filter(p=>indices.some(i=>p.values[i]!=null));
      const paint=['light-dark(#087dc6,#58dbf7)','light-dark(#7754d3,#a69dff)','light-dark(#ad5a0c,#ffcb7a)'];
      const width=Math.max(225,Math.round(Math.min(px,px*.78+160))),span=width-(px<470?76:92);
      if(kind&&!sample.length)values[2]=null;
      if(plotted?.width!==width)graph.setAttribute('viewBox','0 0 '+width+' 212');
      plotted={source,sample,values,indices,paint,px,width,span,averaged:sample.some(p=>p.samples>1)};
      signature=key;plottedAt=now;
      const {averaged}=plotted;
      let max=0,min=Infinity;
      const peaks=[null,null,null];
      for(const p of sample)for(const i of indices){
        const val=p.values[i];if(val==null)continue;
        peaks[i]=Math.max(peaks[i]??0,val);max=Math.max(max,val);min=Math.min(min,val);
      }
      const scale=axis(max);
      plottedLimit=scale.limit;
      const stats=get('.pm-extrema');
      const brief=(n,value,i)=>{const el=make('span');el.append(n,make('b','',i===-1?value:fmt(value,i).join(' ').trim()));return el};
      const keyStats=[kind,...peaks,kind?min:'',averaged,kind&&sample.length===1?sample[0].time:''].join('|');
      if(stats.dataset.last!==keyStats){
        stats.dataset.last=keyStats;
        if(!sample.length)stats.replaceChildren();
        else if(kind)stats.replaceChildren(...(sample.length===1?[brief('实测时间',time(sample[0].time),-1)]:
          [brief('最低',min,2),brief('最高',max,2)]));
        else stats.replaceChildren(brief(averaged?'图中下载峰值':'下载峰值',peaks[0],0),brief(averaged?'图中上传峰值':'上传峰值',peaks[1],1));
      }
      get('.pm-inspect').hidden=!sample.length;
      const empty=get('.pm-graph-empty');
      empty.hidden=!!sample.length;
      label(empty,!client.state?.running?'启动内核后，这里会显示网络活动':kind?'这段时间没有节点延迟样本':'正在等待流量样本');
      for(const b of pageRoot.querySelectorAll('[data-kind]'))b.setAttribute('aria-pressed',String(+b.dataset.kind===kind));
      for(const b of pageRoot.querySelectorAll('[data-sec]'))b.setAttribute('aria-pressed',String(+b.dataset.sec===period));
      let html='<g transform="translate(5,8)">';
      for(let k=0;k<=4;k++){
        const y=181-(176*k/4);
        html+='<path stroke="var(--pm-hair)" stroke-dasharray="'+(k?'3 4':'none')+'" d="M0 '+y+'H'+span+'"/><text x="'+(width-9)+'" y="'+(y+4)+'" text-anchor="end">'+(sample.length?scale.text(k):'')+'</text>';
      }
      for(let k=0;k<=4;k+=span<260?2:1)html+='<text x="'+(span*k/4)+'" y="201" text-anchor="'+(k===0?'start':k===4?'end':'middle')+'">'+axisTime(now-(4-k)*period*250)+'</text>';
      html+='<text class="pm-clock-unit" transform="translate('+(width-9)+' 201)" text-anchor="end">'+(period>300?'时:分':'分:秒')+'</text>';
      for(const i of indices)html+=lines(list,i,now,period,span,184,plottedLimit,kind?ttl:3200,paint[i],'pmG'+i,2);
      if(kind&&sample.length===1){
        const x=round((1-(plottedAt-sample[0].time)/(period*1000))*span),y=round(181-176*sample[0].values[2]/plottedLimit);
        html+='<circle cx="'+x+'" cy="'+y+'" r="8" fill="'+paint[2]+'" opacity=".16"/><circle cx="'+x+'" cy="'+y+'" r="4" fill="'+paint[2]+'" stroke="var(--pm-raised)" stroke-width="1.5"/>';
      }
      graph.innerHTML=html+'<g data-marker=""></g></g>';
      get('.pm-up').hidden=!!kind;
    }
    const {sample,values,indices,paint,averaged}=plotted;
    const marker=graph.querySelector('[data-marker]');
    let point=null,gap=false;
    if(pinnedAt!=null){
      const same=sample.length&&sample[nearest(sample,pinnedAt)];
      if(same&&same.time===pinnedAt)point=same;
      else pinnedAt=null; // The window rolled past it, or raw samples were compacted.
    }
    if(cursor!=null&&sample.length){
      const t=plottedAt-(1-cursor)*period*1000;
      const candidate=sample[nearest(sample,t)],distance=Math.max((candidate.from??candidate.time)-t,t-(candidate.to??candidate.time),0);
      // Never present a distant reading as if it were in a gap. Allow a
      // small hit radius for isolated points and coarse pointer positions.
      const radius=Math.max(1600,Math.min(kind?25000:6500,period*1000*8/plotted.span));
      if(distance<=radius)point=candidate;else gap=true;
    }
    const pinned=pinnedAt!=null,at=point?String(point.time):'';
    const stampKey=at+'|'+pinned+'|'+gap;
    if(!redraw&&marker.dataset.display===stampKey)return;
    marker.dataset.display=stampKey;
    marker.dataset.marker=at;
    graph.toggleAttribute('data-scrubbing',pinned||cursor!=null);
    graph.toggleAttribute('data-pinned',pinned);
    const back=get('.pm-resume'),tip=get('.pm-inspect-tip');
    if(back.hidden===pinned)back.hidden=!pinned;
    if(tip.hidden!==pinned)tip.hidden=pinned;
    const legend=get('.pm-graph-legend');
    const state=pinned?'locked':gap?'missing':point?'history':!sample.length?'empty':indices.every(i=>values[i]==null)?'stale':'live';
    if(legend.dataset.inspection!==state)legend.dataset.inspection=state;
    if(!marker.childElementCount&&sample.length){
      marker.innerHTML='<path d="M0 3V181" stroke="var(--pm-sub)" opacity=".65" stroke-dasharray="3 3"/>'+
        indices.map(i=>'<circle r="4.5" fill="'+paint[i]+'" stroke="var(--pm-raised)" stroke-width="2"/>').join('');
    }
    marker.style.visibility=point?'visible':'hidden';
    if(point){
      const x=round((1-(plottedAt-point.time)/(period*1000))*plotted.span);
      marker.setAttribute('transform','translate('+x+' 0)');
      for(const [j,i] of indices.entries()){
        const dot=marker.children[j+1],v=point.values[i];
        dot.style.display=v==null?'none':'';
        if(v!=null)dot.setAttribute('cy',round(181-176*v/plottedLimit));
      }
    }
    for(const i of indices){
      const el=get(i===1?'.pm-up':'.pm-dl'),[v,u]=fmt(gap?null:(point?point.values:values)[i],i);
      if(redraw){
        el.style.color=paint[i];el.replaceChildren(titles[i],make('b','',v),u);
      }else{
        label(el.firstElementChild,v);
        if(el.lastChild.nodeValue!==u)el.lastChild.nodeValue=u;
      }
    }
    const atLabel=get('.pm-at');
    const clock=gap?'此处没有样本':point?time(point.time)+(point.samples>1?' · '+point.samples+' 次均值':''):
      kind?period===3600?'近 1 小时实测':'近 '+(period/60)+' 分钟实测':state==='stale'?'正在等待新样本':averaged?'当前速率 · 5 分钟前为均值':'当前速率';
    label(atLabel,clock);
    atLabel.title=point?.samples>1?time(point.from)+' 至 '+time(point.to)+' 的平均速率':
      averaged?'最近 5 分钟保留原始样本，更早的连续样本每 10 次取均值。断线处留空。':'';
    const accessible=gap?clock:point?(pinned?'已固定，':'')+clock+'，'+indices.map(i=>get(i===1?'.pm-up':'.pm-dl').textContent).join('，'):
      (kind?'节点延迟':'传输速率')+'，'+(period===3600?'最近 1 小时':'最近 '+period/60+' 分钟');
    graph.setAttribute('aria-label',(sample.length?accessible+'。左右方向键逐点查看，Esc 返回实时。':get('.pm-graph-empty').textContent));
  }
  function latest(){
    const now=Date.now(),entry=chart.samples.at(-1),state=client.state;
    const speed=state?.running&&entry&&entry.time>=(state.startedAt||0)&&entry.time<=now&&now-entry.time<3200?
      entry.values:[null,null];
    return [0,1].map(i=>fmt(Number.isFinite(speed[i])&&speed[i]>=0?speed[i]:null,i));
  }
  return {sample,decorate,tick,activity,appEntry,latest,healthReading,routeDelay};
};

