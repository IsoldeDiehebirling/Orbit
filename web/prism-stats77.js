'use strict';
// Live rates and node latency keep PrismNetwork's sample clock, keyboard
// inspection, gap handling, transition policy and activity-page actions.
window.PrismStats77=function({root,host,client,model,read,view,make,btn,icon}){
  const delay=root.querySelector('.pm-caption .pm-delay77');
  const [down,up,latency]=host.querySelectorAll('.pm-meter');
  const set=(el,text)=>{if(el.textContent!==text)el.textContent=text};
  const attr=(el,key,value)=>{if(el.getAttribute(key)!==value)el.setAttribute(key,value)};
  host.classList.add('pm-stats77');
  if(delay&&latency){
    delay.append(latency);
    latency.querySelector('.pm-meter-label').innerHTML=icon('signal',16);
    latency.querySelector('.pm-meter-label').setAttribute('aria-hidden','true');
  }
  const delayValue=latency?.querySelector('.pm-val b');
  const usageIcon='<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M9 3a9.3 9.3 0 1 0 12 12H9ZM13 2v9h9a10 10 0 0 0-9-9Z"/></svg>';
  function add(id,title,glyph,hint){
    const button=btn('pm-meter pm-'+id+'77','activity',title+'详情');
    button.dataset.kind='0';button.title=hint;
    const wrap=make('span','pm-metric'),head=make('span','pm-meter-label'),mark=make('i');
    mark.innerHTML=glyph;mark.setAttribute('aria-hidden','true');head.append(mark,title);
    const value=make('span','pm-val'),number=make('b','','—'),unit=make('span');
    value.append(number,unit);wrap.append(head,value);button.append(wrap);host.append(button);
    return (amount,units='')=>{
      set(number,amount);set(unit,units);
      attr(button,'aria-label',title+' '+(amount==='—'?'暂无读数':amount+(units?' '+units:''))+'，打开网络活动');
    };
  }
  const volume=add('volume','今日用量',usageIcon,'当前配置今天的下载与上传之和，仅计入有流量采样的时段');
  const uptime=add('elapsed','运行时长',icon('clock',18),'星轨本机内核的运行时长，与系统代理的接手时间分开计算');
  const pad=n=>String(n).padStart(2,'0');
  let lastScope='',lastAt=-1;
  function refresh(m){
    if(!m||view()!=='home'||document.hidden||root.hidden)return;
    const s=client.state,now=Date.now();
    const ok=!!(s&&s===m.s&&!s.private&&!client.private&&!s.parallel&&!s.libraryClosed&&!s.runtimeMissing&&!s.fault);
    const running=ok&&s.running;
    const quiet=!ok;
    const welcome=host.classList.contains('pm-welcome');
    if(host.hasAttribute('data-conceal')!==quiet)host.toggleAttribute('data-conceal',quiet);
    if(quiet){
      attr(down,'aria-label','下载，暂无读数');
      attr(up,'aria-label','上传，暂无读数');
      down.removeAttribute('aria-description');
      up.removeAttribute('aria-description');
    }
    if(delay){
      const hide=!running||welcome||m.direct||m.intro||s.uncertain||!m.current;
      if(delay.hidden!==!!hide)delay.hidden=!!hide;
      const ms=Number(delayValue?.textContent);
      const tone=!Number.isFinite(ms)||ms<=0?'none':ms>=300?'slow':ms>=140?'mid':'ok';
      attr(delay,'data-tone',tone);
    }
    // Native usage.Started marks engine start, not Windows proxy takeover.
    const start=s?.startedAt;
    if(running&&Number.isSafeInteger(start)&&start>0&&start<=now){
      const sec=Math.floor((now-start)/1000);
      const hours=Math.floor(sec/3600);
      uptime(hours>=1000?Math.floor(hours/24)+' 天 '+pad(hours%24)+':'+pad(Math.floor(sec/60)%60):
        [hours,Math.floor(sec/60)%60,sec%60].map(pad).join(':'));
    }else uptime('—');
    const id=m.profile?.id,owner=running?s.profileId:client.profile?.id;
    const scope=ok&&id&&id===owner?id:'';
    // The history object tracks a single profile. Refuse stale totals while
    // switching. Reuse the existing display tick rather than adding a poller.
    if(!scope||welcome){lastScope='';lastAt=-1;volume('—');return}
    const key=scope+'|'+s.epoch+'|'+new Date(now).setHours(0,0,0,0);
    if(lastScope===key&&now>=lastAt&&now-lastAt<5000)return;
    lastScope=key;lastAt=now;
    const row=read().todayVolume?.();
    if(!row||!(row.ms>0)||!Number.isFinite(row.down)||!Number.isFinite(row.up)||row.down<0||row.up<0){
      volume('—');lastAt=now-4000;return;
    }
    const units=['B','KB','MB','GB','TB','PB','EB'];
    let bytes=row.down+row.up,i=0;
    while(bytes>=1024&&i<units.length-1){bytes/=1024;i++}
    volume(bytes.toFixed(!i||bytes>=100?0:bytes>=10?1:2),units[i]);
  }
  return {sync:refresh,tick:()=>refresh(model())};
};
