'use strict';
// 澄境 4.0. All connection decisions stay in the native client.
// Keep presentation separate from the technical state and from persisted choices.
window.PrismClarity=function({root,screen,btn,make,icon,art,client,view,go,action,model,overlay,blocked,smartReady}){
  const get=s=>root.querySelector(s),caption=get('.pm-caption'),node=get('.pm-node');
  const names=Object.freeze({rule:'日常上网',global:'统一线路',direct:'直接上网'});
  const copy=new Map(Object.entries({
    '已连接 · 系统代理':'已连接','系统代理已开启':'星轨已开启','系统代理 · 直连':'直接上网',
    '部分网站未通过':'部分不通','三站均未通过':'三站未通过','备用线路已验证':'已用备用线路',
    '正在尝试备用':'正在找备线','正在验证备用':'备线复核中','正在验证原线路':'原线路复核中',
    '自动恢复未完成':'未能恢复','原线路已恢复':'已用原线路','备用线路待检查':'备线待检查',
    '系统代理 · 规则分流':'按需用线路','其他代理生效':'其他代理生效','系统代理已关闭':'未连接',
    '仅本机端口':'尚未接入','TUN 已启用':'虚拟网卡已开启','系统代理试运行中':'正在试用',
    '系统代理已变化':'连接设置已变化','有代理设置待恢复':'需要恢复设置','待恢复代理':'需要恢复设置',
    '内核状态待核对':'需要检查连接','转发组件待检查':'需要检查连接','出口待确认':'正在核对线路',
    '正在检查系统代理':'正在连接','本机端口未响应':'连接未响应','内核已停止':'未连接',
    '本机可能离线':'检查电脑网络','配置待应用':'设置尚未应用','正在读取本机状态':'正在准备',
    '正在恢复原代理':'正在恢复','暂无支持的线路':'暂无可用线路','并行只读':'仅供查看',
    '代理待恢复':'需要恢复设置','代理设置已变化':'连接设置已变化','系统代理待核对':'需要检查连接',
    '正在启动':'正在连接','正在停止':'正在断开','网络待检查':'需要检查网络','虚拟网卡待检查':'检查虚拟网卡'
  }));
  const plan=btn('c4-plan','plans','星轨推荐方案'),planTitle=make('span');
  plan.innerHTML=icon('switches',17);plan.append(planTitle);
  plan.insertAdjacentHTML('beforeend',icon('down',14));
  get('.pm-tools').prepend(plan);
  const mark=make('i','c4-badge');
  mark.setAttribute('aria-hidden','true');node.prepend(mark);
  const help=make('div','c4-help');
  caption.append(help);help.hidden=true;
  const details=btn('c4-options-plan','plans','比较星轨推荐方案');
  details.innerHTML=icon('switches',18);details.append('比较上网方案');
  get('.pm-connect-sheet')?.append(details);
  let lastBadge='',pending='',panels=null;
  const put=(el,v)=>{if(el.textContent!==v)el.textContent=v};
  function describe(m,simple){
    const s=m.s;
    const headline=simple?(copy.get(m.status)||m.status):m.status;
    if(!s||!simple||!m.has||m.intro||m.locked||m.parallel||s.fault||s.runtimeMissing||s.testing)
      return {headline,basic:false,tip:''};
    const slot=s.standby?.recoveryActiveSlot;
    const backup=[1,2].includes(slot)?'备用 '+slot:'备用线路';
    const tips={
      '系统代理已开启':'点「检查」核对当前连接。',
      '已连接 · 系统代理':'只测过一个网站，其他网站可能不同。',
      '部分网站未通过':'有的网站能打开，有的没通过检查。',
      '三站均未通过':'测试的三个网站都没能打开。',
      '线路待复核':'连接有变化，请再检查一次。',
      '三站检查通过':'这条线路能打开三个测试网站。',
      '备用线路已验证':s.mode==='rule'?backup+'只接替出问题的新连接。':'备用线路通过了三个网站的检查。',
      '正在尝试备用':'正在寻找可用线路，还没有确认恢复。',
      '正在验证备用':'正在试用备用线路，复核失败会撤回。',
      '正在验证原线路':'正在试用原线路，复核失败会撤回。',
      '自动恢复未完成':'点开上网方案，查看检查结果和备用线路。',
      '原线路已恢复':'原线路通过了三个网站的复核。',
      '备用线路待检查':backup+'正在接替，点开上网方案重新检查。',
      '正在复核线路':'正在确认能否打开三个测试网站。',
      '其他代理生效':'电脑正在用其他代理，连接后可切到星轨。',
      '系统代理 · 规则分流':m.hero==='默认拒绝'?'没匹配到规则的网站将被拦截。':'部分网站会直接访问，不经过线路。',
      '系统代理 · 直连':'当前不使用代理线路。',
      '本机可能离线':'请先检查 Wi-Fi 或网线。',
      '系统代理已关闭':'','TUN 已启用':'需要另行检查实际使用的线路。',
      '内核状态待核对':'暂时无法确认线路是否可用。'
    };
    return {headline,basic:true,tip:tips[m.status]||''};
  }
  function snapshot(){
    const m=model()||{},s=client.state;
    const guard=!!window.OrbitPrivacy?.guarded?.();
    const current=s&&!s.uncertain&&Object.hasOwn(names,s.mode)?s.mode:'';
    const busy=!!(s?.operation||client.inFlight||s?.busy);
    const trial=s?.trial?.active||['starting','review'].includes(s?.trial?.phase);
    let reason='',checking=false;
    if(!s||!current||s.fault||s.runtimeMissing)reason='等星轨确认当前连接后再选择。';
    else if(s.testing||s.parallel||s.private||client.private||s.readOnly||s.libraryClosed)reason='请在可用的主窗口中选择方案。';
    else if(guard)reason='正在保护应用，暂时保留原方案。';
    else if(trial||s.tun?.trialBusy||s.tun?.phase==='attention')reason='请先完成当前连接检查。';
    else if(s.lease==='recoverable'||s.lease==='conflict')reason='先回到首页检查电脑的连接设置。';
    else if(busy){
      checking=s.operation==='standby'&&s.standby?.enabled&&s.standby.recovery===true;
      reason=checking?'正在复核线路，暂时无法更换方案。':'正在处理，请稍候。';
    }
    else if(s.pending||s.changedProfile)reason='请先处理还没生效的修改。';
    if(!busy||pending===current)pending='';
    const standby=s?.standby;
    // Keep Stop reachable during the backup trial, while mode writes stay locked.
    const recovery=(!reason||checking)&&(m.has||standby?.remembered===true)&&s?.engine==='native'&&typeof standby?.recoveryReason==='string'&&client.standby?.openPlans
      ? (standby.enabled?standby.recovery?'active':'existing':standby.recoveryReason):'';
    const review=recovery?client.standby.overview?.():null;
    return {mode:current,busy,allowed:!reason,reason,has:!!m.has,running:!!s?.running,smart:!!recovery||!reason&&!!m.has&&smartReady(),recovery,review,attempt:pending,guard};
  }
  function safe(){return view()==='plans'&&!root.hidden&&root.dataset.visible!=='0'&&!screen.hidden&&!screen.closest('[inert]')&&!overlay()&&!blocked()&&!document.hidden}
  function back(){
    if(!safe())return;
    go('home');
    if(plan.isConnected&&!plan.hidden)plan.focus({preventScroll:true});
  }
  function planStamp(s){
    return JSON.stringify([s?.epoch,s?.profileId,s?.selected,s?.mode,s?.running,s?.lease,
      s?.networkRecovery?.generation,s?.rulePath,s?.applied?.revision,s?.tun?.phase,
      s?.standby?.enabled,s?.standby?.remembered,s?.standby?.rememberActive]);
  }
  function choose(mode){
    if(!safe()||!Object.hasOwn(names,mode))return;
    const live=snapshot(),target=document.querySelector('[data-client-mode="'+mode+'"]');
    if(!live.allowed||live.mode===mode||!target||target.disabled)return;
    const before=planStamp(client.state);
    pending=mode;
    client.changeMode(mode,true);
    // A consent dialog can outlive the decision it displays. Re-read live state
    // for both native mode confirmation and the subscription fallback review.
    if(client.dialog?.open&&client.callback?.action==='mode'){
      client.callback.checkPlan=()=>view()==='plans'&&!root.hidden&&root.dataset.visible!=='0'&&
        !document.hidden&&!screen.hidden&&snapshot().allowed&&before===planStamp(client.state)&&
        target.isConnected&&!target.disabled;
    }
    if(safe())panels.sync(snapshot());
  }
  function smart(trigger){
    if(!safe())return;
    const live=snapshot();
    if(!live.smart)return;
    if(live.recovery){client.standby.openPlans(trigger);return}
    go('home');action('smart');
  }
  function sync(m,simple,plain){
    const s=m.s,visible=view()==='home';
    const current=s&&!s.uncertain&&Object.hasOwn(names,s.mode)?names[s.mode]:'选方案';
    const on=visible&&simple;
    if(plan.hidden===on)plan.hidden=!on;
    if(details.hidden!==simple)details.hidden=simple;
    put(planTitle,current);
    const recovery=on&&s?.standby&&(s.standby.recovery||s.standby.remembered)?client.standby?.overview?.():null;
    const planHint=current+' · 比较星轨推荐方案'+(recovery?' · 自动恢复'+recovery.tag:'');
    if(plan.dataset.recovery!==(recovery?.tone||''))plan.dataset.recovery=recovery?.tone||'';
    if(plan.title!==planHint){
      plan.title=planHint;
      plan.setAttribute('aria-label','上网方案，'+plan.title);
    }
    if(plain.basic!==caption.hasAttribute('data-basic'))caption.toggleAttribute('data-basic',plain.basic);
    const large=plain.headline.length<=5;
    if(large!==caption.hasAttribute('data-short'))caption.toggleAttribute('data-short',large);
    const show=!!(plain.basic&&m.dest&&m.current&&!m.direct&&!s?.uncertain&&!m.intro);
    const badge=show?JSON.stringify([m.hero,m.dest.name,m.dest.code,m.dark]):'';
    if(badge!==lastBadge){
      lastBadge=badge;mark.replaceChildren();
      if(show)mark.append(art.badge(m.dest,30,m.dark));
    }
    if(mark.hidden===show)mark.hidden=!show;
    if(help.hidden===!!plain.tip)help.hidden=!plain.tip;
    put(help,plain.tip);
    if(root.hidden||root.dataset.visible==='0'||blocked())hideHints();
    if(view()==='plans'){
      if(!panels)panels=window.PrismPlans({root,screen,icon,make,btn,choose,back,smart});
      panels.sync(snapshot());
    }
  }
  function release(){if(panels)panels.release();pending=''}
  // Hold Ctrl to learn existing shortcuts without opening a pop-up.
  const shortcuts=[['home','1'],['routes','2'],['subs','3'],['activity','4'],['advanced','5'],['hub','6'],['settings',',']];
  for(const [a,key] of shortcuts){
    const target=get('.pm-rail [data-act="'+a+'"]');
    if(target)target.dataset.c4Key=key;
  }
  let timer=0;
  function hideHints(){
    if(timer)clearTimeout(timer);timer=0;root.removeAttribute('data-c4-keys');
  }
  function hintable(){
    return !document.hidden&&!blocked()&&!root.hidden&&root.dataset.visible!=='0'&&!overlay()&&
      !get('.pm-rail').inert&&!document.activeElement?.closest('input,textarea,[contenteditable],select');
  }
  window.addEventListener('keydown',e=>{
    if(e.key!=='Control'||e.altKey||e.metaKey||e.shiftKey){hideHints();return}
    if(!timer&&!e.repeat&&hintable())timer=setTimeout(()=>{timer=0;if(hintable())root.setAttribute('data-c4-keys','')},400);
  },true);
  for(const type of ['keyup','blur','pointerdown'])window.addEventListener(type,hideHints,true);
  document.addEventListener('visibilitychange',hideHints);
  return {describe,sync,release,back,hideHints};
};

