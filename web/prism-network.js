'use strict';
// In-memory view of the same native traffic samples as the detailed monitor.
// Missing samples stay missing, including when the window was asleep.
window.PrismNetwork=function({chart,client,read,root,make,btn,icon,label,format,view,go,notify}){
  const $=s=>root.querySelector(s);
  const verge=window.PrismVergeTraffic;
  const titles=['下载','上传','延迟'],glyphs=['download','upload','gauge'];
  let stamp='',serial=-1,history=[],kind=0,period=60,cursor=null,pageRoot=null,signature='',lastFrame=0;
  let plottedAt=0,plottedLimit=1,plotted=null,archive=null;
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
    for(const g of shot.Regions||[])if(!g.Error)for(const n of g.Nodes||[]){
      const t=timeOf(n.At);
      if(!Number.isSafeInteger(t)||t>now||t<now-600000||t<s.startedAt||!n.Name||
         !Number.isInteger(n.Delay)||n.Delay<0||n.Delay>65535)continue;
      if((result.get(n.Name)?.time||0)<t)result.set(n.Name,{time:t,ms:n.Delay||null});
    }
    return result;
  }
  function decorate(rows){
    const state=client.state;if(!state?.running)return;
    const baseline=readings(state,read().snapshot,Date.now());
    const target=document.getElementById('testSite').selectedOptions[0]?.textContent||'独立测速';
    for(const r of rows)if(r.id===state.profileId&&r.available){
      if(r.ms){r.measure=target;continue}
      const known=baseline.get(r.name);if(known?.ms){r.ms=known.ms;r.measure='评分基准'}
      else if(known&&known.ms===null)r.baselineTimeout=true;
    }
  }
  const metrics=titles.map((name,i)=>{
    const b=btn('pm-meter','activity',name+'详情');b.dataset.kind=String(i===2?1:0);
    b.innerHTML='<span class="pm-metric"><span class="pm-meter-label"><i>'+icon(glyphs[i],15)+'</i>'+name+'</span><span class="pm-val"><b>—</b><span></span></span></span><svg viewBox="0 0 108 48" class="pm-spark" preserveAspectRatio="none" aria-hidden="true"></svg>';
    $('.pm-stats').append(b);return {b,value:b.querySelector('b'),unit:b.querySelector('.pm-val span'),spark:b.querySelector('svg.pm-spark'),last:''};
  });
  function sample(){
    const {snapshot:s,serial:seq,shellHidden,mini}=read(),state=client.state;
    const id=[state?.epoch,state?.profileId,!!state?.running,state?.mode,state?.selected,s.Node].join('|');
    if(id!==stamp){history=[];stamp=id;cursor=null;signature='';serial=-1;archive=plotted=null}
    // The canonical raw log stays with TrafficChart. Drop this view's extra
    // buckets and hover references in the tray, miniature and expert views.
    if((plotted||archive)&&(shellHidden||mini||document.hidden||root.hidden)){
      archive=plotted=null;cursor=null;signature='';
    }
    if(serial===seq||!state?.running)return;
    serial=seq;
    if(!s.Mode)return;
    const now=Date.now(),leaf=state.mode==='rule'&&state.defaultTarget?state.defaultPath?.at(-1)||state.defaultTarget:state.route?.at(-1)||state.selected;
    if(history.length&&history.at(-1).time>now)history=[];
    const observation=readings(state,s,now).get(leaf);
    const valid=!s.Error&&!state.uncertain&&s.Mode===state.mode&&state.mode!=='direct'&&leaf!=='DIRECT'&&(s.Mode!=='global'||s.Node===leaf);
    const v=!valid?null:observation?observation.ms:s.Node===leaf&&s.ActiveDelay>0&&s.ActiveDelay<65536?s.ActiveDelay:null;
    const t=observation&&valid?observation.time:now;
    if(history.length&&(history.at(-1).time>=t||!observation&&history.at(-1).values[2]===v))return;
    history.push({time:t,values:[null,null,v]});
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
    const last=history.at(-1),ttl=Math.min(600000,Math.max(90000,(read().prefs.interval||60)*2200));
    const ms=s?.running&&last&&now>=last.time&&now-last.time<600000?last.values[2]:null;
    return {rows,lag,values:[...speed,ms],ttl};
  }
  function tick(force=false){
    const now=Date.now();
    if(!force&&now>=lastFrame&&now-lastFrame<330)return;
    lastFrame=now;
    const state=client.state,t=$('.pm-time'),start=state?.startedAt;
    if(state?.running&&start>0&&start<=now){
      const sec=Math.floor((now-start)/1000);
      label(t,[Math.floor(sec/3600),Math.floor(sec/60)%60,sec%60].map(pad).join(':'));t.hidden=false;
    }else t.hidden=true;
    if(view()==='activity')return plot(now);
    if(plotted||archive){archive=plotted=null;signature=''}
    if(view()!=='home')return;
    const {rows,lag,values,ttl}=data(now,300);
    for(const [i,m] of metrics.entries()){
      const [v,u]=fmt(values[i],i);label(m.value,v);label(m.unit,u);
      const hint=values[i]==null?(!state?.running?'内核已停止':i===2?'暂无节点延迟样本':'正在等待本机流量样本'):i===2?'最近一次节点延迟  ·  '+time(history.at(-1).time):'星轨内核实时速率';
      if(m.b.title!==hint)m.b.title=hint;
      const accessible=titles[i]+'  '+v+' '+u+'，打开网络活动';
      if(m.b.getAttribute('aria-label')!==accessible)m.b.setAttribute('aria-label',accessible);
      const seconds=i===2?300:45,list=(i===2?lag:rows).filter(p=>p.time>=now-seconds*1000),peak=Math.max(1,...list.map(p=>p.values[i]||0));
      const key=[stamp,list.length,list.at(-1)?.time,values[i],peak,list.length?Math.floor(now/(i===2?4000:1000)):0].join('|');
      if(m.last===key)continue;m.last=key;
      const lone=i===2&&list.filter(point=>point.values[i]!=null).length===1;
      const guide='<path d="M3 31H104" stroke="currentColor" stroke-linecap="round" stroke-dasharray="2 5" stroke-width="1.6" opacity=".42" fill="none"/>';
      if(lone){
        // A single reading has a time, but there is no trend to interpolate.
        const point=list.find(p=>p.values[i]!=null),x=Math.min(103,Math.max(5,round(106*(1-(now-point.time)/(seconds*1000)))));
        m.spark.innerHTML=guide+'<circle cx="'+x+'" cy="31" r="5.6" fill="currentColor" opacity=".17"/><circle cx="'+x+'" cy="31" r="2.9" fill="currentColor"/>';
      }else{
        m.spark.innerHTML=lines(list,i,now,seconds,106,46,peak,i===2?ttl:3200,'currentColor','pmSP'+i,1.65)||guide;
      }
    }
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
    pageRoot=target;cursor=null;signature='';plotted=null;
    const longer=verge?.ActivityHistory?'<button data-sec="900">15 分钟</button><button data-sec="3600">1 小时</button>':'';
    target.innerHTML='<div class="pm-scroll pm-info-scroll"><section class="pm-group pm-graph-card">'+
      '<div class="pm-graph-header"><div class="pm-kinds"><button data-kind="0">传输速率</button><button data-kind="1">节点延迟</button></div><div class="pm-choice pm-duration" role="group" aria-label="时间范围"><button data-sec="60">1 分钟</button><button data-sec="300">5 分钟</button>'+longer+'</div></div>'+
      '<div class="pm-graph-legend"><span class="pm-dl"></span><span class="pm-up"></span><span class="pm-at"></span></div>'+
      '<div class="pm-sample"><svg role="img" tabindex="0" class="pm-graph" viewBox="0 0 716 212" width="100%" aria-label="最近的网络样本，使用左右方向键查看"></svg><span class="pm-graph-empty" hidden></span></div></section>'+
      '<div class="pm-section-title">连接与统计</div><div class="pm-group pm-netactions"></div></div>';
    const group=target.querySelector('.pm-netactions');
    for(const bar of target.querySelectorAll('.pm-graph-header,.pm-graph-legend')){
      bar.style.flexWrap='wrap';bar.style.rowGap='7px';
    }
    for(const button of target.querySelectorAll('.pm-duration button'))button.style.paddingInline='clamp(7px,1vw,14px)';
    for(const [name,act,g,detail] of [['实时连接','connections','pulse','查看当前连接与进程'],['流量分析','analytics','gauge','查看历史用量和线路质量'],['监控记录','log','clock','查看运行事件']]){
      group.append(entry(name,act,g,detail));
    }
    appEntry(target,appUsage);
    const graph=target.querySelector('.pm-graph');
    // The enclosing sample already draws the keyboard ring in current WebView.
    if(CSS.supports('selector(:has(:focus-visible))'))graph.style.outline='none';
    target.querySelectorAll('[data-kind],[data-sec]').forEach(b=>b.onclick=()=>{if(b.dataset.sec)period=+b.dataset.sec;else kind=+b.dataset.kind;cursor=null;signature='';tick(true)});
    // Moving the marker also changes legend text. Read the horizontal bounds
    // at most once per animation frame instead of forcing layout per event.
    let bounds=null;
    graph.onpointermove=e=>{
      if(!bounds){bounds=graph.getBoundingClientRect();requestAnimationFrame(()=>{bounds=null})}
      if(!bounds.width)return;
      const x=(e.clientX-bounds.left)/bounds.width;
      cursor=Math.min(1,Math.max(0,(716*x-5)/620));plot(Date.now(),true);
    };
    graph.onpointerleave=graph.onblur=()=>{bounds=null;cursor=null;plot(Date.now(),true)};
    graph.onkeydown=e=>{
      if(!['ArrowLeft','ArrowRight','End','Home','Escape'].includes(e.key))return;
      if(e.key==='Escape'&&cursor==null)return;
      e.preventDefault();e.stopPropagation();
      if(e.key==='Home'||e.key==='End'||e.key==='Escape')cursor=e.key==='Home'?0:e.key==='End'?1:null;
      else if(plotted?.sample.length){
        // Step to a real neighbour, including across a gap or a compressed bucket.
        const points=plotted.sample;
        const index=nearest(points,plottedAt-(1-(cursor??1))*period*1000);
        const next=points[Math.min(points.length-1,Math.max(0,index+(e.key==='ArrowRight'?1:-1)))];
        cursor=1-(plottedAt-next.time)/(period*1000);
      }
      plot(Date.now(),true);
    };
    tick(true);
  }
  function plot(now,moved=false){
    if(!pageRoot||!pageRoot.isConnected||view()!=='activity')return;
    const get=s=>pageRoot.querySelector(s),graph=get('.pm-graph');
    if(!graph)return;
    const source=(kind?history:chart.samples).at(-1);
    const key=[Math.floor(now/1000),stamp,kind,period,client.state?.startedAt].join('|');
    const redraw=!plotted||plotted.source!==source||key!==signature||now<plottedAt;
    if(!redraw&&!moved)return;
    graph.toggleAttribute('data-scrubbing',cursor!=null);
    // Pointer and keyboard scrubbing move only the marker. Preserve the
    // underlying paths and anchor the marker to their exact time scale.
    if(redraw){
      if(kind||period<=300||!client.state?.running)archive=null;
      const {rows,lag,values,ttl}=data(now,period,!!kind),list=kind?lag:rows,indices=kind?[2]:[0,1];
      const sample=list.filter(p=>indices.some(i=>p.values[i]!=null));
      const paint=['var(--pm-blue)','light-dark(#00a48e,#4cddc7)','light-dark(#8542db,#ca9fff)'];
      plotted={source,sample,values,indices,paint,averaged:sample.some(p=>p.samples>1)};
      signature=key;plottedAt=now;
      let max=1;
      for(const p of sample)for(const i of indices)max=Math.max(max,p.values[i]||0);
      plottedLimit=max<=4?4:Math.ceil(max/4)*4;
      const empty=get('.pm-graph-empty');
      empty.hidden=!!sample.length;label(empty,!client.state?.running?'启动内核后，这里会显示网络活动':kind?'这段时间没有节点延迟样本':'正在等待流量样本');
      for(const b of pageRoot.querySelectorAll('[data-kind]'))b.setAttribute('aria-pressed',String(+b.dataset.kind===kind));
      for(const b of pageRoot.querySelectorAll('[data-sec]'))b.setAttribute('aria-pressed',String(+b.dataset.sec===period));
      let html='<g transform="translate(5,8)">';
      for(let k=0;k<=4;k++){
        const y=181-(173*k/4),parts=fmt(plottedLimit*k/4,kind?2:0);
        html+='<path stroke="var(--pm-hair)" stroke-dasharray="'+(k?'3 4':'none')+'" d="M0 '+y+'H620"/><text x="707" y="'+(y+4)+'" text-anchor="end">'+parts.join(' ')+'</text>';
      }
      for(let k=0;k<=4;k++)html+='<text x="'+(155*k)+'" y="201" text-anchor="'+(k===0?'start':k===4?'end':'middle')+'">'+axisTime(now-(4-k)*period*250)+'</text>';
      for(const i of indices)html+=lines(list,i,now,period,620,184,plottedLimit,kind?ttl:3200,paint[i],'pmG'+i,2);
      graph.innerHTML=html+'<g data-marker=""></g></g>';
      get('.pm-up').hidden=!!kind;
    }
    const {sample,values,indices,paint,averaged}=plotted;
    const marker=graph.querySelector('[data-marker]');
    let point=null;
    if(cursor!=null&&sample.length){
      const t=plottedAt-(1-cursor)*period*1000;
      point=sample[nearest(sample,t)];
    }
    const at=point?String(point.time):'';
    if(!redraw&&marker.dataset.marker===at)return;
    marker.dataset.marker=at;
    if(point){
      const x=round((1-(plottedAt-point.time)/(period*1000))*620);
      if(!marker.childElementCount){
        marker.innerHTML='<path d="M0 3V181" stroke="var(--pm-sub)" opacity=".65" stroke-dasharray="3 3"/>'+
          indices.map(i=>'<circle r="4.5" fill="'+paint[i]+'" stroke="var(--pm-raised)" stroke-width="2"/>').join('');
      }
      marker.setAttribute('transform','translate('+x+' 0)');
      for(const [j,i] of indices.entries()){
        const dot=marker.children[j+1],v=point.values[i];
        dot.style.display=v==null?'none':'';
        if(v!=null)dot.setAttribute('cy',round(181-176*v/plottedLimit));
      }
    }else marker.replaceChildren();
    for(const i of indices){
      const el=get(i===1?'.pm-up':'.pm-dl'),[v,u]=fmt((point?point.values:values)[i],i);
      if(redraw){
        el.style.color=paint[i];el.replaceChildren(titles[i],make('b','',v),u);
      }else{
        label(el.firstElementChild,v);
        if(el.lastChild.nodeValue!==u)el.lastChild.nodeValue=u;
      }
    }
    const atLabel=get('.pm-at');
    const clock=point?time(point.time)+(point.samples>1?' · '+point.samples+' 次均值':''):
      kind?period===3600?'近 1 小时实测':'近 '+(period/60)+' 分钟实测':averaged?'当前速率 · 5 分钟前为均值':'当前速率';
    label(atLabel,clock);
    atLabel.title=point?.samples>1?time(point.from)+' 至 '+time(point.to)+' 的平均速率':
      averaged?'最近 5 分钟保留原始样本，更早的连续样本每 10 次取均值。断线处留空。':'';
    const accessible=point?clock+'，'+indices.map(i=>get(i===1?'.pm-up':'.pm-dl').textContent).join('，'):
      (kind?'节点延迟':'传输速率')+'，'+(period===3600?'最近 1 小时':'最近 '+period/60+' 分钟');
    graph.setAttribute('aria-label',accessible+'。使用左右方向键查看样本。');
  }
  function latest(){
    const now=Date.now(),entry=chart.samples.at(-1),state=client.state;
    const speed=state?.running&&entry&&entry.time>=(state.startedAt||0)&&entry.time<=now&&now-entry.time<3200?
      entry.values:[null,null];
    return [0,1].map(i=>fmt(Number.isFinite(speed[i])&&speed[i]>=0?speed[i]:null,i));
  }
  return {sample,decorate,tick,activity,appEntry,latest};
};

