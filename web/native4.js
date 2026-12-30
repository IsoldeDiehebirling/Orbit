'use strict';
// Only a visible import dialog may turn a file or install link into a
// preview. No shell association, clipboard monitor, or automatic download.
window.OrbitNative=(()=>{
  const $=id=>document.getElementById(id);
  function unpack(input){
    if(!/^(clash|clash-verge):\/\//i.test(input))return input;
    let out;
    try{
      if(input.length>8192||/[\s\\\0-\x1F\x7f]/.test(input))throw Error();
      const a=new URL(input);
      if(a.hostname.toLowerCase()!=='install-config'||a.username||a.password||a.port||a.hash||
        (a.pathname&&a.pathname!=='/')||a.searchParams.getAll('url').length!==1||
        [...a.searchParams.keys()].some(k=>k!=='url'&&k!=='name'))throw Error();
      out=a.searchParams.get('url');
      if(!/^https:\/\//i.test(out)||/[\s\\\0-\x1F\x7f]/.test(out))throw Error();
      const b=new URL(out);
      if(!b.hostname||b.username||b.password||b.hash)throw Error();
      return out;
    }catch{throw Error('请粘贴只包含一个 HTTPS 订阅地址的安装链接，或直接使用 HTTPS 地址。')}
  }
  function attach(c){
    const lan=window.OrbitLanShare?.attach(c);
    const udp=window.OrbitUdpCheck?.attach(c);
    let entered=0,dead=0,mask,job=0,timeout=0;
    function reset(){
      entered=0;
      clearTimeout(dead);
      if(mask)mask.hidden=true;
    }
    function allowed(){
      const s=c.state;
      return !!(c.visible&&s?.engine==='native'&&!s.parallel&&!s.runtimeMissing&&!s.fault&&!s.busy&&!c.inFlight&&
        !document.hidden&&!document.body.classList.contains('compact')&&
        !document.querySelector('dialog[open]:not(#clientDialog)')&&
        (!c.dialog.open||c.panel==='clImport')&&['overview','profiles'].includes(c.page));
    }
    function files(e){return Array.from(e.dataTransfer?.types||[]).includes('Files')}
    document.addEventListener('dragenter',e=>{
      if(!files(e))return;
      e.preventDefault();
      if(!allowed())return;
      if(!mask){
        mask=document.createElement('div');mask.id='nativeDrop';mask.setAttribute('role','status');
        const heading=document.createElement('strong'),detail=document.createElement('span');
        heading.textContent='松开以选择配置';
        detail.textContent='单个 YAML、JSON 或 TXT 文件 · 最多 2 MiB · 确认后保存';
        mask.append(heading,detail);
      }
      const parent=c.dialog.open?c.dialog:document.body;
      if(mask.parentNode!==parent)parent.append(mask);
      mask.hidden=false;entered++;
    },true);
    document.addEventListener('dragover',e=>{
      if(!e.dataTransfer)return;
      if(!files(e)&&e.target.closest?.('input,textarea'))return;
      e.preventDefault();
      e.dataTransfer.dropEffect=files(e)&&allowed()?'copy':'none';
      clearTimeout(dead);dead=setTimeout(reset,1400);
    },true);
    document.addEventListener('dragleave',()=>{if(--entered<=0)reset()},true);
    document.addEventListener('dragend',reset,true);
    window.addEventListener('blur',reset);
    document.addEventListener('drop',e=>{
      if(!files(e)&&e.target.closest?.('input,textarea'))return;
      e.preventDefault();reset();
      if(!files(e)||!allowed())return;
      const list=e.dataTransfer.files,file=list?.[0];
      const reject=text=>c.dialog.open?c.error(text):c.notify(text,'warn');
      if(list?.length!==1||!file||!/\.(yaml|yml|json|txt)$/i.test(file.name)||/^profiles\.ya?ml$/i.test(file.name))
        return reject('请拖入单个 YAML、JSON 或 TXT 配置文件，不能使用订阅索引。');
      if(file.size<1||file.size>2097152)return reject('配置文件为空或超过 2 MiB。');
      if(c.dialog.open&&(($('importContent').value||$('importUrl').value||$('importFile').files.length)))
        return reject('已有待导入内容。请先清空或取消本次导入。');
      if(c.dialog.open)c.importTab('file');else c.add('file');
      try{
        $('importFile').files=list;
        if($('importFile').files.length!==1)throw Error();
        $('clAccept').focus();
      }catch{c.error('无法接收拖入的文件，请点击选择配置文件。','importFile')}
    },true);
    const button=$('selfCheck'),out=$('nativeResult');
    const armPanel=document.createElement('button');
    armPanel.id='panelOnce';armPanel.type='button';armPanel.className='secondary';
    armPanel.hidden=true;armPanel.setAttribute('aria-haspopup','dialog');
    armPanel.textContent='允许一次操作';
    $('panelEnd').before(armPanel);
    const panelLabel=$('panelControls').querySelector('strong');
    if(panelLabel)panelLabel.textContent='本机面板';
    function panel(stop,once=false){
      const s=c.state;
      if(!c.visible||document.hidden||s?.engine!=='native'||!s.running||!s.dashboard||s.parallel||s.testing||
        (!stop&&(s.busy||s.uncertain)))return;
      if(stop&&!s.dashboard.enabled)return;
      if(once&&(!s.dashboard.canArm||s.dashboard.enabled))return;
      const action=stop?'close':once?'allowOnce':s.dashboard.enabled?(s.dashboard.oneShot?'showOnce':'show'):'open';
      c.post({type:'localDashboard',action,epoch:s.epoch});
    }
    $('panelAccess').onclick=()=>panel(false);
    $('panelEnd').onclick=()=>panel(true);
    armPanel.onclick=()=>panel(false,true);
    function sync(){
      const s=c.state;
      $('nativeHealth').hidden=!s||s.engine!=='native'||!!s.parallel;
      button.disabled=!!job||!!s?.busy;
      button.setAttribute('aria-busy',String(!!job));
      button.textContent=job?'自检中…':'本机自检';
      const label=s?.version?'v'+s.version:'';
      if($('runtimeVersion').textContent!==label)$('runtimeVersion').textContent=label;
      const enabled=!!s?.dashboard?.enabled;
      $('panelControls').hidden=$('panelHelp').hidden=!s?.dashboard||!!s.testing||!!s.parallel;
      $('panelState').textContent=enabled?(s.dashboard.oneShot?'单次操作 · ':'只读 · ')+s.dashboard.port:s?.running?'已关闭':'需启动内核';
      $('panelState').classList.toggle('on',enabled);
      $('panelAccess').textContent=enabled?'查看令牌':'开启只读';
      $('panelAccess').disabled=!!(!s?.running||s.busy||s.uncertain);
      $('panelEnd').disabled=!enabled;
      $('panelEnd').hidden=!enabled;
      armPanel.hidden=enabled||!s?.dashboard?.canArm;
      armPanel.disabled=armPanel.hidden||$('panelAccess').disabled;
      $('panelHelp').textContent=enabled?(s.dashboard.oneShot?
        '仅限本机。开启后 5 分钟内可切换一次全局节点或关闭一条连接。操作后回到只读，关闭接口可撤销令牌。':
        '只提供匿名统计。停止内核或更换配置后关闭。需要单次操作时，请先关闭此接口。'):
        s?.dashboard?.canArm?'仅限本机。只读提供匿名统计。单次操作须另行确认，可切换全局节点或关闭一条连接。':
        '仅限本机。固定全局节点并应用网络设置后可另行授权一次操作。使用 TUN 或局域网共享时仅限只读。';
      lan?.sync();
      udp?.sync();
      if(!c.visible)reset();
    }
    function finish(text,ok){
      clearTimeout(timeout);job=0;
      out.textContent=text;out.dataset.result=ok?'ok':'error';
      sync();
    }
    button.onclick=()=>{
      const s=c.state;
      if(job||s?.engine!=='native'||s.busy||s.parallel||!c.visible||document.hidden)return;
      job=++c.serial;
      out.textContent='正在检查本机组件与回环端口…';out.dataset.result='working';sync();
      timeout=setTimeout(()=>finish('本机自检暂未收到结果，请稍后重试。',false),13000);
      c.send('selfCheck',{confirmed:true,requestId:job});
    };
    return {sync,reset,receive(m){
      if(m.type!=='clientResult'||m.action!=='selfCheck')return false;
      if(job&&m.requestId===job)finish(m.message,!!m.ok);
      return true;
    }};
  }
  return {attach,unpack};
})();
