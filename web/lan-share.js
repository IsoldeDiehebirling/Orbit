'use strict';
// The page can request a native dialog, never an interface, a port or a key.
// No polling or local storage. The host owns both expiry and socket cleanup.
window.OrbitLanShare=(()=>{
  const reasons={
    idle:'请先启动内置引擎。',
    pending:'请先应用当前配置并确认线路状态。',
    mode:'请先在代理页切换到全局模式。',
    fixed:'请在全局模式下选择固定节点。',
    dns:'请先在「网络与规则」启用加密 DNS 并应用。',
    tun:'请先关闭 TUN。',
    ready:'仅同一子网，需密码。支持 HTTP 和 SOCKS5 的 TCP 连接。请只在可信网络使用。',
    on:'凭据在局域网内以明文传输。更换线路、网络变化或锁屏将停止共享。'
  };
  function attach(c){
    const root=document.getElementById('nativeHealth');
    if(!root)return;
    function make(tag,id,text=''){
      const n=document.createElement(tag);n.id=id;n.textContent=text;return n;
    }
    const bar=make('div','lanControls'),title=make('strong','lanTitle','临时局域网共享');
    const state=make('span','lanState'),help=make('p','lanHelp');
    const main=make('button','lanAccess'),end=make('button','lanEnd','停止共享');
    state.setAttribute('role','status');help.className='muted';
    for(const b of [main,end]){
      b.type='button';b.className='secondary';b.setAttribute('aria-describedby','lanHelp');
    }
    main.setAttribute('aria-haspopup','dialog');
    bar.hidden=help.hidden=true;
    bar.append(title,state,main,end);root.append(bar,help);

    const available=s=>s?.engine==='native'&&s.lanShare&&!s.parallel&&!s.testing;
    function send(stop){
      const s=c.state;
      if(!available(s)||!c.visible||document.hidden||!s.running||!Number.isInteger(s.epoch))return;
      const on=s.lanShare.enabled===true;
      if(stop&&!on)return;
      if(!on&&(s.busy||s.uncertain||c.inFlight||s.lanShare.reason!=='ready'))return;
      c.post({type:'lanShare',action:stop?'close':on?'show':'open',epoch:s.epoch});
    }
    main.onclick=()=>send(false);end.onclick=()=>send(true);
    return {sync(){
      const s=c.state,x=s?.lanShare;
      bar.hidden=help.hidden=!available(s);
      if(bar.hidden)return;
      const on=x.enabled===true;
      const reason=on?'on':!s.running?'idle':s.uncertain?'pending':x.reason;
      state.textContent=on?(/^\d\d:\d\d$/.test(x.ends)?x.ends+' 自动停止':'共享中'):'已关闭';
      state.classList.toggle('on',on);
      help.textContent=Object.prototype.hasOwnProperty.call(reasons,reason)?reasons[reason]:'请先核对线路状态。';
      main.textContent=on?'连接信息':'选择网卡';
      main.disabled=!s.running||(!on&&(!!s.busy||reason!=='ready'));
      end.hidden=!on;end.disabled=!on;
    }};
  }
  return {attach};
})();
