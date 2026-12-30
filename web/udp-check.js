'use strict';
window.OrbitUdpCheck=(()=>{
  const hints={
    idle:'先启动内核，再选择一条支持 UDP 的固定线路。',
    global:'仅检测全局模式下的固定节点。',
    fixed:'请直接选择支持 UDP 的单个节点，不能使用策略组。',
    pending:'请先应用已保存的设置并核对当前线路。',
    tun:'请先关闭 TUN。双栈网卡测试可在代理页单独运行。',
    lan:'请先停止局域网共享。',
    dns:'请先启用加密 DNS 并应用。',
    ready:'Cloudflare NTP 发一次。Twilio STUN 无匹配应答时最多补发两次。通过这两项不能保证游戏可用。'
  };
  const values={pass:'通过',timeout:'超时',unavailable:'通道失败',invalid:'无效回包',refused:'服务拒绝',cancelled:'已取消'};
  function attach(c){
    const root=document.getElementById('nativeHealth');
    if(!root)return;
    function make(tag,id,text=''){
      const node=document.createElement(tag);node.id=id;node.textContent=text;return node;
    }
    const bar=make('div','udpControls'),label=make('strong','udpTitle','UDP 诊断');
    const run=make('button','udpRun'),result=make('span','udpResult'),hint=make('p','udpHelp');
    bar.hidden=hint.hidden=true;
    run.className='secondary';run.type='button';run.setAttribute('aria-describedby','udpHelp');
    result.setAttribute('role','status');result.setAttribute('aria-atomic','true');
    hint.className='muted';
    bar.append(label,result,run);root.append(bar,hint);
    const available=s=>s?.engine==='native'&&s.udpCheck&&!s.parallel&&!s.testing;
    run.onclick=()=>{
      const s=c.state;
      if(!available(s)||document.hidden||!c.visible||!s.running||!Number.isInteger(s.epoch))return;
      const x=s.udpCheck,cancel=x.running===true;
      if(!cancel&&(c.inFlight||s.busy||s.uncertain||x.reason!=='ready'))return;
      c.post({type:'udpCheck',action:cancel?'cancel':'run',epoch:s.epoch});
    };
    return {sync(){
      const s=c.state,x=s?.udpCheck;
      bar.hidden=hint.hidden=!available(s);
      if(bar.hidden)return;
      const reason=!s.running?'idle':s.uncertain?'pending':x.reason,ready=reason==='ready',active=x.running===true;
      run.disabled=!active&&(!ready||!!s.busy);
      run.textContent=active?'取消诊断':'检测一次';
      run.setAttribute('aria-haspopup',active?'false':'dialog');
      const done=ready&&Object.hasOwn(values,x.ntp)&&Object.hasOwn(values,x.stun);
      const status=active?'等待回包 · 最多 8 秒':done?
        'NTP '+values[x.ntp]+' · STUN '+values[x.stun]:ready?'未检测':'待就绪';
      if(result.textContent!==status)result.textContent=status;
      result.dataset.result=active?'working':done&&x.ntp==='pass'&&x.stun==='pass'?'ok':'';
      hint.textContent=active?'仅比较这两个目标的应答。不会保存映射地址或更改时间。':
        done&&x.ntp==='pass'&&x.stun==='timeout'?'时间服务已回包，STUN 超时。无法单凭这一结果判断节点协议有问题。':
        Object.hasOwn(hints,reason)?hints[reason]:'请先核对线路状态。';
    }};
  }
  return {attach};
})();
