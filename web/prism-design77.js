'use strict';
// Orbit 7.7 — presentation only. Route, ownership, recovery and subscription
// actions still pass through the production Prism and native controllers.
window.PrismDesign77=function(env){
  const {root,view,go,model,client,showing,blocked,make,btn,attr,label,icon,overlay}=env;
  const get=selector=>root.querySelector(selector),win=get('.pm-window'),main=get('.pm-main');
  const caption=get('.pm-caption'),node=get('.pm-node'),delay=get('.pm-delay77');
  const tools=get('.pm-tools'),plan=get('.c4-plan'),mainActions=get('.pm-route-actions');
  const more=get('.pm-connect-options'),tabs=get('.pm-tabs');
  const split=matchMedia('(min-width:920px) and (min-height:600px)');
  const isSplit=()=>split.matches&&win.dataset.layout==='split';
  const stats=window.PrismStats77({...env,host:get('.pm-stats77')});
  const cities=window.PrismCities77({...env,host:get('.pm-cities77')});
  const bell=btn('pm-circle o77-inbox','inbox77','消息中心');
  bell.innerHTML='<svg class="pm-icon" width="21" height="21" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M18.5 9a6.5 6.5 0 0 0-13 0c0 4.9-2.3 5.2-2.3 7 0 .8.5 1.2 1.6 1.2h14.4c1.1 0 1.6-.4 1.6-1.2 0-1.8-2.3-2.1-2.3-7ZM9.5 20a2.9 2.9 0 0 0 5 0"/></svg>';
  const inbox=get('.pm-tabs [data-act=inbox]');
  if(inbox){
    get('.pm-theme').before(bell);
    const reflect=()=>{
      const name=inbox.getAttribute('aria-label')||'消息中心';
      attr(bell,'title',name);attr(bell,'aria-label',name);
      bell.toggleAttribute('data-unread',!!inbox.querySelector('em:not([hidden])'));
    };
    new MutationObserver(reflect).observe(inbox,{subtree:true,attributes:true,attributeFilter:['hidden','aria-label']});
    reflect();
  }
  const line=make('div','o77-route');
  const place=make('span','o77-place');place.innerHTML=icon('place',20);
  node.before(line);line.append(node,delay);node.prepend(place);
  const recoveryText=make('span'),recoveryLink=btn('o77-recovery','recovery77','自动恢复');
  recoveryLink.innerHTML=icon('shield',18);recoveryLink.append(recoveryText);recoveryLink.insertAdjacentHTML('beforeend',icon('chevron',14));
  const navRecovery=btn('pm-navrow o77-rescue','recovery77','自动恢复');
  navRecovery.innerHTML=icon('repair',21);navRecovery.append('自动恢复');
  tabs.querySelector('.pm-tools-group').after(navRecovery);
  caption.append(recoveryLink);
  const sky=make('canvas','o77-sky');sky.setAttribute('aria-hidden','true');main.prepend(sky);
  let painted='',frame=0;
  function paintSky(){
    frame=0;
    if(document.hidden||root.hidden||root.dataset.visible==='0'||view()!=='home'||!showing())return;
    const w=sky.clientWidth,h=sky.clientHeight,d=Math.min(1.5,devicePixelRatio,2210/Math.max(1,w));
    if(!w||!h)return;
    const stamp=[w,h,d].join(',');
    if(stamp===painted)return;
    painted=stamp;sky.width=Math.round(w*d);sky.height=Math.round(h*d);
    const g=sky.getContext('2d');if(!g)return;
    g.scale(d,d);let seed=77;
    const rand=()=>((seed=Math.imul(seed,1664525)+1013904223>>>0)/4294967296);
    g.fillStyle='#ebf6ff';
    for(let i=0;i<Math.min(1420,w*h/1620);i++){
      const x=rand()*w,y=rand()*h,r=rand()**3+.24;
      g.globalAlpha=rand()*.63+.08;
      g.beginPath();g.arc(x,y,r,0,2*Math.PI);g.fill();
      if(i%43===0){
        g.globalAlpha=.41;g.beginPath();g.moveTo(x-4,y);g.lineTo(x-.65,y-.56);g.lineTo(x,y-4.9);g.lineTo(x+.65,y-.56);
        g.lineTo(x+4,y);g.lineTo(x+.65,y+.56);g.lineTo(x,y+4.9);g.lineTo(x-.65,y+.56);g.fill();
      }
    }
  }
  function redraw(){
    if(!frame&&view()==='home')frame=requestAnimationFrame(paintSky);
  }
  new ResizeObserver(redraw).observe(sky);
  // Offer Undo only for a live, confirmed switch. Do not retain profile data
  // outside the existing short-lived notification, or send a command directly.
  client.pickUndo=({id,node,previous,epoch},receipt)=>{
    const s=client.state,p=s?.profiles?.find(x=>x.id===id);
    const eligible=t=>t?.running&&t.profileId===id&&t.epoch===epoch&&t.selected===node&&
      !t.parallel&&!t.libraryClosed&&!t.readOnly&&!t.fault&&!t.uncertain&&!t.private&&!client.private&&
      !t.changedProfile&&!t.trial?.active&&!t.standby?.recoveryActiveSlot&&t.mode!=='direct';
    if(!showing()||document.hidden||!previous||previous===node||!eligible(s)||!p||p.error||
       (receipt.id&&receipt.id!==id)||!Number.isSafeInteger(p.revision))return null;
    const revision=p.revision,mode=s.mode,lease=s.lease;
    return {label:'撤销',run:()=>{
      const t=client.state,current=t?.profiles?.find(x=>x.id===id);
      if(document.hidden||!showing()||blocked()||overlay())return;
      const match=eligible(t)&&!t.busy&&!t.operation&&t.mode===mode&&t.lease===lease&&current&&
        !current.error&&current.revision===revision&&env.cat.rows().find(row=>
          row.id===id&&row.available&&row.name===previous&&row.revision===revision);
      if(!match)return env.notify('线路或配置已变化，请重新选择。','warn');
      env.cat.choose(match.key);
    }};
  };
  const linkSlot=make('div','o77-links');
  function arrangement(m){
    const inline=isSplit()&&!m.empty&&!m.locked&&!m.parallel&&!m.s?.fault&&!m.s?.runtimeMissing;
    if(inline&&plan.parentElement!==mainActions)mainActions.insertBefore(plan,more);
    else if(!inline&&plan.parentElement!==tools)tools.prepend(plan);
    caption.toggleAttribute('data-oneline',inline);
    if(!painted)redraw();
  }
  function recovery(){
    const m=model();
    if(!m||blocked()||overlay()||!showing()||m.parallel||m.locked||m.s!==client.state||document.hidden)return;
    // Start from the real plans view so the native consent flow can re-check
    // the current owner, selection and version at the time of each action.
    go('plans');
    const entry=get('.pm-screen .pl75-smart:not([hidden]):enabled');
    if(entry&&view()==='plans'&&!blocked()&&m.s===client.state&&client.standby?.overview?.())entry.click();
  }
  function sync(m){
    const s=m.s,review=client.standby?.overview?.();
    const visible=!!(s&&m.has&&!m.parallel&&!m.locked&&!s.runtimeMissing&&!s.fault&&!s.private&&!client.private&&!s.testing);
    if(navRecovery.hidden===visible)navRecovery.hidden=!visible;
    if(view()!=='home')return;
    if(!linkSlot.isConnected){caption.append(linkSlot);linkSlot.append(recoveryLink,get('.pc-shortcuts'))}
    arrangement(m);
    const active=visible&&!!review&&s.engine==='native';
    if(recoveryLink.hidden===active)recoveryLink.hidden=!active;
    if(active){
      const text=(s.standby?.enabled&&!s.standby.recovery?'备用线路':'自动恢复')+' · '+review.tag;
      label(recoveryText,text);attr(recoveryLink,'aria-label',text);attr(recoveryLink,'title',review.detail||text);
      attr(recoveryLink,'data-tone',review.tone||'quiet');attr(navRecovery,'title',text);
    }else attr(navRecovery,'title','上网方案与自动恢复');
    const signal=get('.pm-indicator');
    attr(caption,'data-signal',signal.dataset.kind||'idle');
    const total=[...get('.pm-status').textContent].length;
    attr(caption,'data-wide-status',String(total>5));
    attr(caption,'data-dense-status',String(total>=8||total>=5&&(!get('.pm-check-link').hidden||!get('.pm-inspect-entry').hidden)));
    attr(caption,'data-owner',s?.lease||'none');
    attr(caption,'data-has-route',m.has&&!m.intro?'1':'0');
    attr(caption,'data-introduction',m.intro?'1':'0');
    if(recoveryLink.disabled!==!!m.busy)recoveryLink.disabled=!!m.busy;
    stats.sync(m);cities.sync(m);
  }
  split.addEventListener('change',()=>{const m=model();if(m&&view()==='home')arrangement(m)});
  function tick(){if(view()==='home'&&model()&&showing()){stats.tick();cities.tick()}}
  return {sync,recovery,tick};
};

