/* Session controls request a native confirmation. They cannot grant it. */
(()=>{
  'use strict';
  const watch={
    ready:['未开启','本次接管期间监听系统代理设置变化，尝试恢复一次被关闭的开关'],
    handoff:['退出保护中','仅在 3 分钟内确认原 Clash Verge 和内核退出后尝试恢复一次。点击可取消'],
    armed:['已开启','关闭单次守护，保持当前系统代理'],
    repaired:['已恢复一次','本次守护已结束。点击可重新确认'],
    stopped:['已停止','设置或网络状态已变化，请先核对系统代理']
  };
  const rescue={
    ready:['未开启','本次接管期间，星轨异常退出时尝试恢复接管前的代理设置'],
    armed:['已开启','关闭崩溃恢复并退出本次辅助进程，保持当前系统代理'],
    previous:['需确认','接管前已有代理。请先核对原代理的退出方式'],
    stopped:['已停止','辅助进程已结束。点击可重新确认']
  };
  function attach(c){
    const anchor=document.getElementById('openVault4');
    if(!anchor)return;
    function control(action,name,copy){
      const button=document.createElement('button'),label=document.createElement('span'),value=document.createElement('span');
      button.type='button';button.id=action+'4';button.hidden=true;
      label.textContent=name;
      value.setAttribute('aria-live','polite');
      button.append(label,value);anchor.before(button);
      function sync(){
        const s=c.state,k=s?.[action],active=k==='armed'||k==='handoff';
        const show=!!(s?.running&&s.engine==='native'&&s.lease==='owned'&&!s.parallel&&!s.testing&&
          Object.hasOwn(copy,k)&&((!s.uncertain&&!s.fault)||(active&&copy===rescue)));
        button.hidden=!show;
        if(!show){button.disabled=true;return}
        button.disabled=!active&&(s.busy||s.tun?.active||s.tun?.trialBusy);
        button.dataset.stage=k;
        button.setAttribute('aria-pressed',String(active));
        button.setAttribute('aria-haspopup',active||k==='previous'?'false':'dialog');
        const [status,help]=copy[k];
        button.title=help;
        if(value.textContent!==status)value.textContent=status;
      }
      button.onclick=()=>{
        sync();
        if(button.hidden||button.disabled||!c.visible||c.page!=='profiles')return;
        const s=c.state;
        if(s[action]==='previous'){
          c.notify(typeof s.localExitTicket==='string'&&s.localExitTicket.length===32&&!/\s/.test(s.localExitTicket)?
            '接管前已有本机代理。如需停用旧代理，请在「恢复原代理」中选择「退出时停用旧代理」，并单独确认。':
            '接管前已有代理。为保留原设置，只有接管前已关闭手动代理时才能开启崩溃恢复。','warn');
          return;
        }
        c.send(action,{id:s.profileId,enable:s[action]!=='armed'&&s[action]!=='handoff',requestId:++c.serial});
      };
      return sync;
    }
    const guard=control('proxyWatch','单次守护',watch),restore=control('proxyRescue','崩溃恢复',rescue);
    function sync(){guard();restore()}
    sync();
    return {sync};
  }
  window.OrbitProxyWatch={attach};
})();
