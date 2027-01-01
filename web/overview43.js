'use strict';
// Only consumes already-authorized client snapshots. No extra probes, history,
// connection enumeration or subscription-owned markup on the overview.
window.OrbitOverview43=(()=>{
  const $=id=>document.getElementById(id);
  const make=(name,cls,value)=>{
    const el=document.createElement(name);
    if(cls)el.className=cls;
    if(value!==undefined)el.textContent=value;
    return el;
  };
  const text=(el,value)=>{if(el.textContent!==value)el.textContent=value};
  function icon(path){
    const ns='http://www.w3.org/2000/svg',el=document.createElementNS(ns,'svg');
    el.setAttribute('viewBox','0 0 24 24');el.setAttribute('aria-hidden','true');
    const p=document.createElementNS(ns,'path');p.setAttribute('d',path);
    el.append(p);return el;
  }
  const dnsNames={alidns:'阿里 DNS',cloudflare:'Cloudflare DNS',system:'系统 DNS'};
  const tunNames={on:'已开',off:'已关',starting:'启动中',stopping:'关闭中',closing:'回收中',attention:'需检查'};
  const summaryNames={ok:'本次检查正常',attention:'有项目需核对',stale:'结果已过期',unknown:'查看网络状态'};
  const checkIcons={
    unknown:'M3 12h4l2-5 4 10 2-5h6M4 7a9.5 9.5 0 0 1 16 0M4 17a9.5 9.5 0 0 0 16 0',
    ok:'M7.5 12l3 3 6-6M21.5 12a9.5 9.5 0 1 1-19 0a9.5 9.5 0 1 1 19 0',
    stale:'M12 6.5V12l4 2.5M21.5 12a9.5 9.5 0 1 1-19 0a9.5 9.5 0 1 1 19 0',
    attention:'M12 8v5m0 3.5v.3M10.4 4.1 2.1 18.3A1.8 1.8 0 0 0 3.7 21h16.6a1.8 1.8 0 0 0 1.6-2.7L13.6 4.1a1.85 1.85 0 0 0-3.2 0Z'
  };
  const samples=new Set(['pass','timeout','invalid','refused','unavailable','cancelled']);
  const localWindow=60000,routeWindow=600000,flowWindow=4200;
  let ui,active=false,epoch=null,profile,selected,mode;
  let lastSample=null,context=null,nextChange=Infinity,lastCheck=0;
  function install(){
    const hero=$('hero'),info=hero?.querySelector('.hero-info');
    const main=$('pickNode'),stats=info?.querySelector('.hero-stats');
    if(!info||!main||!stats||!$('successStat')||!$('connectionsNav'))return;
    const check=make('button','secondary');
    check.id='overviewCheck';check.type='button';check.setAttribute('aria-haspopup','dialog');
    const mark=icon(checkIcons.unknown);
    check.append(mark,make('span','','接管检查'));
    check.onclick=()=>{if(active&&!$('observerDialog'))window.OrbitReadiness?.open()};
    main.after(check);
    const origin=$('pickOrigin');
    if(origin){
      origin.setAttribute('aria-label','选择起点');
      if(!origin.title)origin.title='选择起点';
    }
    const flows=make('div','overview-flows'),button=make('button');
    button.type='button';button.id='overviewConnections';
    const count=make('strong','','—'),label=make('span','','活跃连接');
    count.id='overviewCount';
    label.append(icon('m9 5 7 7-7 7'));
    button.append(count,label);
    button.title='打开连接页，数量包含当前的 UDP 映射';
    button.onclick=()=>{if(active&&!$('observerDialog'))$('connectionsNav').click()};
    flows.append(button);$('successStat').after(flows);
    const strip=make('div','overview-details');
    strip.id='overviewDetails';
    const tun=make('span'),ipv6=make('span'),dns=make('span'),udp=make('span');
    const summary=make('span','overview-summary');
    strip.append(tun,ipv6,dns,udp,summary);
    info.append(strip);
    ui={hero,check,mark,flows,count,strip,tun,ipv6,dns,udp,summary};
  }
  function clearSample(){
    lastSample=null;
    if(ui){
      text(ui.count,'—');
      ui.count.removeAttribute('data-wide');
      ui.count.removeAttribute('title');
    }
  }
  function traffic(m){
    if(!active||!ui||m?.epoch!==epoch||document.hidden||$('observerDialog'))return;
    const n=m.liveMap?.active;
    if(!Number.isSafeInteger(n)||n<0){clearSample();return}
    text(ui.count,String(n));
    ui.count.toggleAttribute('data-wide',n>=10000);
    if(n>=100000)ui.count.title=String(n);
    else ui.count.removeAttribute('title');
    lastSample=performance.now();
  }
  document.addEventListener('visibilitychange',()=>{if(document.hidden)clearSample()});
  // Preserve the complete, exact node text for screen readers, the map and
  // compact mode. A provider's optional note is visually subordinate.
  function separateNote(snapshot){
    const h=$('nodeTitle');
    if(!h||h.firstElementChild)return;
    const name=h.textContent;
    const global=snapshot?.Mode==='global'&&!snapshot.Error;
    // Short aliases with digits often fit at headline size even when the
    // legacy character count puts them in the long-name size category.
    const short=global&&name.length>7&&name.length<=16&&
      Array.from(name).reduce((width,c)=>width+(c.charCodeAt(0)>255?1:.62),0)<=8.1;
    h.toggleAttribute('data-overview-short',short);
    if(!global)return;
    if(name.length<=12||name.length>512)return;
    const parts=/^(.{2,18}?)(\s*[|｜]\s*.+)$/u.exec(name);
    if(!parts)return;
    h.replaceChildren(make('span','overview-name',parts[1]),make('span','overview-note',parts[2]));
  }
  function setStatus(el,value,tone){
    text(el,value);
    if(el.dataset.tone!==tone)el.dataset.tone=tone;
  }
  function sync({client:s,observer,snapshot,probe,mainPage,hidden}={}){
    const eligible=!!s?.running&&s.engine==='native'&&Number.isSafeInteger(s.epoch)&&!s.testing&&!s.parallel;
    // The observer temporarily borrows the globe and may close between host
    // messages. Do not leave the navigation disabled until the next snapshot.
    const show=eligible&&!hidden&&(!mainPage||mainPage==='overview');
    if(show&&!ui)install();
    if(!ui)return;
    const changed=epoch!==s?.epoch||profile!==s?.profileId||selected!==s?.selected||mode!==s?.mode;
    if(!show||changed||observer)clearSample();
    const animate=active&&show&&!observer&&!changed&&!document.hidden;
    active=show;epoch=s?.epoch;profile=s?.profileId;selected=s?.selected;mode=s?.mode;
    // Keep the dimensions of the live hero while an unrelated window is on
    // top. Never leave the controls in demo, stopped or read-only surfaces.
    if(!eligible&&ui.hero.hasAttribute('data-native-overview')){
      const h=$('nodeTitle');
      if(h?.firstElementChild?.classList.contains('overview-name'))h.textContent=h.textContent;
      h?.removeAttribute('data-overview-short');
    }
    ui.hero.toggleAttribute('data-native-overview',eligible);
    ui.flows.hidden=ui.strip.hidden=!eligible;
    ui.check.hidden=!eligible||typeof window.OrbitReadiness?.open!=='function';
    if(!show){context=null;return}
    separateNote(snapshot);
    const rec=s.networkRecovery,config=s.applied,t=s.tun?.phase;
    const rescue=rec?.phase==='waiting'||rec?.phase==='checking';
    const leaseText=({conflict:'代理归属冲突',recoverable:'待恢复代理',unsupported:'代理设置受限',external:'其他代理生效',off:'仅本机端口'})[s.lease];
    const ownership=t==='on'&&s.lease==='off'?'':leaseText||'';
    const attention=rec?.phase==='attention'||s.uncertain||t==='attention'||snapshot?.Error||
      probe?.Status==='Down'||['unsupported','conflict','recoverable'].includes(s.lease);
    const ipv=typeof config?.ipv6==='boolean'?config.ipv6?'已开':'已关':'待确认';
    setStatus(ui.tun,'TUN '+(Object.hasOwn(tunNames,t)?tunNames[t]:'待确认'),t==='on'?'on':t==='attention'?'warn':'');
    setStatus(ui.ipv6,'IPv6 '+ipv,config?.ipv6===true?'on':'');
    text(ui.dns,Object.hasOwn(dnsNames,config?.dns)?dnsNames[config.dns]:'DNS 待确认');
    context={rescue,ownership,lease:s.lease,borrowed:window.PrismDiagnostics?.borrowed?.(s),
      attention:!!attention,uncertain:s.uncertain||s.pending||s.changedProfile,readiness:s.readiness,
      generation:rec?.generation??0,d:s.udpCheck,tun:s.tun};
    renderChecks(Date.now(),animate);
  }
  function renderChecks(now,animate){
    const {rescue,ownership,lease,borrowed,attention,uncertain,readiness:r,generation,d,tun}=context;
    nextChange=Infinity;
    lastCheck=now;
    const fresh=(at,limit)=>{
      if(!Number.isSafeInteger(at)||at<=0||at>now||now-at>=limit)return false;
      nextChange=Math.min(nextChange,at+limit);
      return true;
    };
    let summary=Object.hasOwn(summaryNames,r?.summary)?r.summary:'unknown';
    if((summary==='ok'||summary==='attention')&&
      (!fresh(r.checkedAt,localWindow)||r.current===false||uncertain||
        r.generation!=null&&r.generation!==generation||summary==='ok'&&r.webAt!=null&&!fresh(r.webAt,routeWindow)))
      summary='stale';
    if(summary==='ok'&&(Object.hasOwn(r,'webScope')||Object.hasOwn(r,'proxyVerified'))&&
       (borrowed||r.listener!==true||!fresh(r.webAt,routeWindow)||window.PrismDiagnostics?.afterLink?.(r.webAt)!==true||
        window.PrismDiagnostics?.webProof?.(r,mode,lease)!==true))summary='unknown';
    const state=attention?'attention':rescue?'checking':ownership?'unknown':summary;
    const detail=ownership||(state==='checking'?'正在核对网络':
      state==='unknown'&&borrowed?'备用线路请查看自动恢复中的三站检查':
      state==='ok'&&mode==='rule'&&r.webScope==='rule'?'检查目标按规则可达，可能直连':summaryNames[state]);
    // UDP samples represent the last two specific endpoints, not a guarantee
    // of general connectivity or the capability flag of the selected node.
    const fixed=mode==='global'&&d?.reason==='ready'&&!uncertain&&Number.isSafeInteger(d.generation)&&
      d.generation===generation&&samples.has(d.ntp)&&samples.has(d.stun);
    let udp='UDP 未测',tone='';
    if(tun?.trialBusy)udp='双栈自检中';
    else if(d?.running)udp='UDP 检测中';
    else if(fixed&&!fresh(d.checkedAt,routeWindow))udp='UDP 需复测';
    else if(fixed){
      const both=d.ntp==='pass'&&d.stun==='pass';
      if(both){udp='NTP 与 STUN 通过';tone='on'}
      else if([d.ntp,d.stun].includes('cancelled'))udp='UDP 已取消';
      else{
        udp=d.ntp==='pass'?'STUN 未通过':d.stun==='pass'?'NTP 未通过':'UDP 需检查';
        tone='warn';
      }
    }else if(!uncertain&&mode==='global'&&tun?.trialCurrent&&tun.trial?.epoch===epoch&&fresh(tun.lastCheckedAt,routeWindow)){
      const trial=tun.trial;
      const pass=trial.ok===true&&(!trial.proxy||trial.proxy==='pass')&&
        ['tcp4','tcp6','udp4','udp6','dns','routes','closed'].every(k=>trial[k]==='pass');
      udp=pass?'双栈自检通过':'双栈需复核';
      tone=pass?'on':'warn';
    }
    if(udp==='UDP 未测'&&d?.expired&&d.reason==='ready')udp='UDP 需复测';
    setStatus(ui.udp,udp,tone);
    const prior=ui.check.dataset.state;
    if(prior!==state){
      ui.check.dataset.state=state;
      ui.mark.firstElementChild.setAttribute('d',checkIcons[state]||checkIcons.unknown);
      if(animate&&prior&&typeof OrbitMotion!=='undefined')
        OrbitMotion.play(ui.mark,[{opacity:.5,scale:'.88'},{opacity:1,scale:'1'}],180);
    }
    setStatus(ui.summary,detail,state==='attention'?'warn':'');
    ui.summary.hidden=!!ownership||!['attention','checking','stale'].includes(state);
    const caption=ownership||'接管检查';
    text(ui.check.lastElementChild,caption);
    ui.check.setAttribute('aria-label',ownership?ownership+'，打开接管检查':'接管检查');
    const hint=[detail,ui.tun.textContent,ui.ipv6.textContent,ui.dns.textContent,udp].join(' · ');
    if(ui.check.title!==hint){
      ui.check.title=hint;
      ui.check.setAttribute('aria-description',hint);
    }
  }
  // Reuse the overview clock. No per-sample timeout, poll, or frame loop.
  function tick(){
    if(!active||!context||document.hidden||$('observerDialog'))return;
    if(lastSample!==null&&performance.now()-lastSample>=flowWindow)clearSample();
    const now=Date.now();
    if(now>=nextChange||now<lastCheck)renderChecks(now,true);
  }
  return {sync,traffic,tick};
})();
