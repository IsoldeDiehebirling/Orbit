'use strict';
// TUN is only a temporary capability of an eligible, running local engine.
// The native host checks the lease, prompts and issues a one-use command.
window.OrbitTun=(()=>{
  const $=name=>document.getElementById(name);
  const el=(tag,name,text)=>{
    const node=document.createElement(tag);
    if(name)node.className=name;
    if(text)node.textContent=text;
    return node;
  };
  const icon=name=>{
    const ns='http://www.w3.org/2000/svg',svg=document.createElementNS(ns,'svg'),use=document.createElementNS(ns,'use');
    use.setAttribute('href','#ic-'+name);
    svg.append(use);svg.setAttribute('aria-hidden','true');return svg;
  };
  const button=(name,title)=>{
    const node=el('button',name,title);
    node.type='button';return node;
  };
  const label=(id,title,detail)=>{
    const row=el('div','t4-item'),value=el('b','',detail);
    value.id=id;row.append(el('span','',title),value);return row;
  };
  const dnsNames={alidns:'阿里公共 DNS',cloudflare:'Cloudflare'};
  const set=(node,text)=>{if(node.textContent!==text)node.textContent=text};
  // Identify the matching local installer only. The host exposes a cached
  // eligibility flag, not an inventory of installed services or their versions.
  function serviceGuide(release){
    const version=/^\d+\.\d+\.\d+$/.test(release)?release:document.title.match(/星轨\s+(\d+\.\d+\.\d+)\s*$/)?.[1];
    const panel=el('details','t4-service'),header=el('summary'),status=el('strong'),note=el('p');
    panel.id='tun4Service';
    header.append(status,el('span','','授权与安装'));
    const steps=el('ol');
    const file=version?'Orbit-'+version+'-TUN-Service-x64.msi':'与本版配套的 TUN 服务安装包（.msi）';
    steps.append(
      el('li','','经常使用 TUN 时，可选装按需服务。普通系统代理无需安装。请先关闭 TUN，在托盘退出星轨，现有连接会中断。'),
      el('li','','使用当前 Windows 账户安装同一批次的桌面程序，核对服务包的来源和校验值，确认后打开 '+file+'，按提示授权。'),
      el('li','','用同一账户在本机重新打开星轨，回到此处核对。旧版本、便携版或安装文件不匹配时，服务可能无法识别。')
    );
    panel.append(header,note,steps);
    panel.addEventListener('toggle',()=>{
      if(panel.open&&!panel.hidden&&panel.closest('dialog[open]'))panel.scrollIntoView({block:'nearest'});
    });
    return {panel,update(v,s,trial,working){
      const hidden=!v.integrated||v.active||working||trial.busy;
      panel.toggleAttribute('hidden',!!hidden);
      if(hidden)return;
      set(status,s.tun.admin?'当前已获管理员权限':v.service?'已识别本版按需服务':v.broker?'未识别本版服务':'按次授权不可用');
      set(note,s.tun.admin?'本次连接可直接使用当前权限。':
        v.service?'开启前仍需确认，若服务连接失败，请按下列步骤核对版本和账户。':
        v.broker?'也可选择按次授权。确认开启后，Windows 会请求管理员许可，取消则不会开启网卡。':
        '请按开启前检查的提示，核对本次启动权限。');
    }};
  }
  const protocols=['tcp4','udp4','tcp6','udp6'],cleanup=['closed','routes','dns'];
  // Only fixed host stages can select explanatory text. Do not surface a
  // worker's output, address, or an arbitrary message from a saved report.
  const stoppedBeforeActivation=r=>['capture','prepare','authorization','declined','preflight','service'].includes(r?.stage);
  const proxyIntact=r=>!r?.proxy||r.proxy==='pass';
  // This is a different operation from leaving TUN on. The host is the only
  // source of progress, success and teardown status. Never infer any of these
  // from an elapsed timer or from the disappearance of the virtual adapter.
  function trialView(s,v,pending){
    const t=s.tun;
    if(!v.integrated||t.trialSupported!==true||!s.running)return {};
    const busy=t.trialBusy===true||pending?.trial===true;
    const show=!busy&&!v.active&&t.phase==='off';
    const gate=s.pending?'自检需先应用最新配置。':s.mode!=='global'?'自检需先切换到全局模式。':
      !v.ipv6?'自检需先启用 IPv6 并应用设置。':
      t.trialStable!==true||!s.selected?'自检前请手动选定一条线路。':
      t.trialUdp!==true?'自检需选择支持 UDP 的节点。':'';
    const eligible=show&&!gate&&(!!v.action||v.keepReady)&&!!s.applied&&!!s.selected&&
      !s.pending&&!s.busy&&!s.operation&&!s.uncertain&&!s.fault&&!!s.profileId&&Number.isSafeInteger(s.epoch);
    const r=t.trial;
    const report=!busy&&(!v.active||t.phase==='attention')&&s.mode==='global'&&r&&
      Number.isSafeInteger(r.requestId)&&r.requestId>0&&r.epoch===s.epoch?r:null;
    return {busy,show,eligible,gate,report};
  }
  function draw(state,uplink){
    const t=state.tun||{},integrated=state.engine==='native'&&t.integrated===true,
      native=state.engine==='native'&&!integrated,active=!!t.active&&!native;
    const ready=active&&t.phase==='on';
    const broker=integrated&&t.admin!==true&&t.broker===true;
    const service=broker&&t.service===true;
    const keep=integrated&&state.running&&!active&&t.phase==='off'&&state.lease==='owned'&&
      t.trialSupported===true&&t.trialKeepProxy===true;
    const plan=state.running&&state.applied||state.network;
    const dns=plan?.dns,secured=Object.hasOwn(dnsNames,dns),ipv6=!!plan?.ipv6;
    const wifi=integrated&&uplink==='wifiDirect',needDual=wifi&&!ipv6;
    const pending=integrated&&state.running&&state.pending&&state.applied&&state.network&&
      (ipv6!==!!state.network.ipv6||dns!==state.network.dns);
    const checking=integrated&&!active&&uplink==='checking';
    let tone='idle',title='未开启',reason='',action='',changeDns=false,changeIp=false,keepReady=false;
    if(native){
      title=t.integrated===false?'找不到 TUN 组件':'内置引擎不提供 TUN';
      reason=t.integrated===false?'请使用完整的星轨安装目录，确认 tun 文件夹中有网卡组件和驱动。':'当前引擎支持本机端口和 Windows 系统代理。需要虚拟网卡的应用不会自动接入星轨。';
    }else if(integrated&&!active&&!t.admin&&!broker&&t.relaunch){
      title='需要管理员权限';tone='warn';
      reason=state.localRetired&&state.lease==='owned'?'请先关闭系统代理，再停止内核并以管理员身份重新打开星轨。':
        state.lease==='owned'||state.lease==='recoverable'?'请先恢复原来的系统代理，再停止内核并以管理员身份重新打开星轨。':
        state.running?'请先停止内核，再以管理员身份重新打开。停止内核会断开现有星轨连接。':
        !t.canRelaunch?'请先完成当前操作并核实系统代理状态，再重新打开星轨。':
        '重新打开时，Windows 会请求你的确认。之后还需要手动开启 TUN。';
    }else if(!state.running){
      title=integrated?'请先启动星轨':'未启动兼容内核';
      reason=integrated?'选择配置，启动内核后再开启 TUN。可在下方提前核对 DNS 和地址族。':'启动支持 TUN 的独立内核后，可按次启用虚拟网卡。只读监控和离线体验不会接管网络。';
    }else if(active){
      tone=ready?'on':'warn';
      title=ready?'本次已开启':t.phase==='attention'?'需要检查':'正在核实';
      reason=ready?(ipv6?'已接管 IPv4 与 IPv6。':'已接管 IPv4。')+'停止内核或退出时，会一并关闭本次虚拟网卡。'
        :t.detail||'正在核实本次会话的虚拟网卡和路由。';
      if((t.admin||integrated)&&(ready||!integrated&&t.phase==='attention'))action='关闭 TUN';
      if(integrated&&t.phase==='attention')action='重新核对回收状态';
    }else if(!t.admin&&!broker){
      title='需要管理员权限';
      reason='当前窗口无法创建虚拟网卡。若要使用 TUN，请先正常退出星轨，再手动选择“以管理员身份运行”。';
    }else if(integrated&&state.lanShare?.enabled===true){
      title='局域网共享已开启';
      reason='请先到设置的检测页停止局域网共享，再开启 TUN 或运行自检。';
    }else if(state.lease!=='off'&&!keep){
      title='请先关闭系统代理';
      reason=state.localRetired&&state.lease==='owned'?'请先关闭系统代理。旧本机代理的地址和例外设置将保留。':
        state.lease==='owned'||state.lease==='recoverable'?'先恢复原代理。如果恢复后由其他应用接管，请在对应应用中关闭系统代理。'
        :state.lease==='external'?'请在 Clash Verge 或其他接管网络的应用中关闭系统代理，然后重新检查。':'请先核实 Windows 代理设置和管理策略。';
    }else if(pending){
      title='网络设置尚未生效';tone='warn';
      reason='下方显示内核当前使用的设置。应用已保存的更改后，再打开 TUN。';
    }else if(!secured){
      title='需要启用加密 DNS';
      reason='在“网络与规则”中选择阿里公共 DNS 或 Cloudflare，保存并应用设置。';
      changeDns=true;
    }else if(needDual){
      tone='warn';title='Wi-Fi Direct 需要双栈';
      reason='在“网络与规则”中打开 IPv6，保存并应用最新设置。无需更换共享网络。';
      changeIp=true;
    }else if(checking){
      title='正在核对当前出口';
      reason='仅查看本机路由和网卡信息，不会发送网络请求。';
    }else if(state.uncertain){
      title='正在核对当前线路';
      reason='请等内核确认当前模式与节点后再试。';
    }else if(keep){
      title='星轨正在管理系统代理';
      reason='双栈自检可保留本次接管，检测请求经临时网卡发送。持续开启 TUN 前需先关闭系统代理。';
      keepReady=true;tone='ready';
    }else{
      title=integrated?(ipv6?'IPv4 与 IPv6 接入':'IPv4 接入'):'可以开启';
      reason='Windows 将创建 Wintun 虚拟网卡并更新路由与网卡 DNS，其他程序的连接也可能受影响。请先退出其他 VPN。';
      if(integrated)reason='首次使用可能安装 Wintun 驱动，关闭后驱动可能保留。临时更改路由和网卡 DNS 时，现有连接可能需要重连。';
      action='开启本次 TUN';tone='ready';
    }
    if(t.phase==='starting'||t.phase==='stopping'||t.phase==='closing')action='';
    if(broker&&!active&&(action||keepReady))reason+=service?' 确认后按需启动已安装的星轨服务。':' 网卡组件将单独请求 Windows 授权。';
    if(integrated&&!active&&t.detail){reason=t.detail+' '+reason;tone='warn'}
    return {title,reason,tone,active,ready,action,changeDns,changeIp,ipv6,native,integrated,secured,wifi,needDual,pending,checking,
      broker,service,keep,keepReady,
      dns:secured?dnsNames[dns]:'跟随系统',device:/^Orbit5-[0-9a-f]{8}$/.test(t.device)?t.device:'星轨虚拟网卡'};
  }
  class Panel{
    constructor(client,anchor){
      this.client=client;
      this.inspectSerial=0;
      const control=this.control=button('cl-btn','');
      control.hidden=true;control.id='tun4';
      control.append(el('i'),el('span','','TUN'));
      control.setAttribute('aria-haspopup','dialog');
      control.setAttribute('aria-expanded','false');
      control.addEventListener('click',()=>this.open());
      anchor.after(control);this.sync();
    }
    build(){
      const d=this.dialog=el('dialog');d.id='tun4Dialog';
      this.control.setAttribute('aria-controls',d.id);
      d.setAttribute('aria-labelledby','tun4Heading');
      d.setAttribute('aria-describedby','tun4Reason');
      const head=el('div','t4-head'),heading=el('h2','','增强模式 · TUN');
      heading.id='tun4Heading';
      const close=this.close=button('icon');close.setAttribute('aria-label','关闭虚拟网卡设置');close.append(icon('close'));
      const tag=this.badge=el('small','','仅本次');
      head.append(heading,tag,close);
      const area=el('div','t4-content'),band=el('div','t4-band');
      const path=this.path=el('div','t4-path');
      path.setAttribute('aria-label','虚拟网卡的工作路径示意');
      for(const [glyph,name] of [['world','应用'],['signal','虚拟网卡'],['shield','独立内核']]){
        const point=el('div','t4-point'),ring=el('span');
        ring.append(icon(glyph));point.append(ring,el('b','',name));
        if(path.childElementCount){const line=el('i');line.setAttribute('aria-hidden','true');path.append(line)}
        path.append(point);
      }
      const info=el('div','t4-info');
      this.title=el('h3');this.title.id='tun4Status';
      this.title.setAttribute('aria-live','polite');
      this.reason=el('p');this.reason.id='tun4Reason';
      info.append(this.title,this.reason);band.append(path,info);
      const details=this.details=el('div','t4-details');
      details.append(label('tun4Adapter','网卡'),label('tun4Stack','协议栈','混合'),label('tun4Dns','DNS'),label('tun4Ip','地址族'));
      const checks=this.checks=el('section','t4-checklist'),checkHead=el('div','t4-check-head');
      checks.setAttribute('aria-label','开启前检查');
      this.summary=el('b');
      this.reload=button('t4-link');this.reload.id='tun4Refresh';
      this.reload.append(icon('refresh'),el('span','','重新检查'));
      this.reload.onclick=()=>this.inspect();
      checkHead.append(this.summary,this.reload);checks.append(checkHead);
      this.rows={};
      for(const [id,title] of [['Admin','管理员权限'],['Engine','独立内核'],['Proxy','系统代理'],['Dns','加密 DNS'],['Uplink','网络出口']]){
        const row=el('div','t4-row'),value=el('span','t4-val'),fix=button('t4-link');
        row.id='tun4Check'+id;fix.id=id==='Admin'?'tun4Relaunch':'tun4Fix'+id;
        const dot=el('i');dot.setAttribute('aria-hidden','true');
        row.append(dot,el('span','t4-key',title),value,fix);
        fix.onclick=()=>this.repair(id);
        this.rows[id]={row,value,fix};checks.append(row);
      }
      this.hint=el('p','t4-hint');
      this.hint.id='tun4Hint';
      this.success=el('p','t4-success');this.success.setAttribute('role','status');this.success.hidden=true;
      this.error=el('p','t4-error');this.error.setAttribute('role','status');
      this.error.hidden=true;
      const trial=this.trial=el('section','t4-trial');trial.id='tun4Report';trial.hidden=true;
      const trialHead=el('div','t4-trial-head');
      this.trialTitle=el('b');this.trialTitle.id='tun4TrialHeading';
      this.trialCount=el('span');this.trialCount.id='tun4TrialSummary';
      this.trialCount.setAttribute('role','status');
      trial.setAttribute('aria-labelledby',this.trialTitle.id);
      trialHead.append(icon('signal'),this.trialTitle,this.trialCount);
      const table=el('table'),top=table.createTHead().insertRow(),body=table.createTBody();
      table.setAttribute('aria-label','双栈转发检查');
      for(const name of ['地址族','TCP · HTTPS','UDP · NTP']){
        const th=el('th','',name);th.scope='col';top.append(th);
      }
      this.trialItems={};
      const item=id=>{
        const cell=el('span','t4-result');cell.dataset.test=id;
        cell.append(el('i'),el('b'));
        cell.firstChild.setAttribute('aria-hidden','true');
        this.trialItems[id]=cell;return cell;
      };
      for(const family of [4,6]){
        const row=body.insertRow(),head=el('th','','IPv'+family);head.scope='row';row.append(head);
        for(const kind of ['tcp','udp'])row.insertCell().append(item(kind+family));
      }
      const recovery=el('dl','t4-recovery');recovery.setAttribute('aria-label','关闭后核对');
      for(const [i,name] of ['虚拟网卡','路由','DNS','系统代理'].entries()){
        const group=el('div'),value=el('dd');
        if(i===3){this.trialProxy=group;group.hidden=true}
        value.append(item(cleanup[i]||'proxy'));group.append(el('dt','',name),value);recovery.append(group);
      }
      trial.append(trialHead,table,recovery);
      this.guide=serviceGuide(this.client.state.version);
      area.append(band,this.success,this.error,trial,checks,this.guide.panel,details,this.hint);
      const actions=el('div','t4-actions');
      const back=this.back=button('cl-btn','返回'),apply=this.apply=button('cl-cta');
      apply.id='tun4Apply';
      const test=this.test=button('cl-btn');test.hidden=true;test.id='tun4Trial';
      test.append(icon('signal'),el('span','','8 秒双栈自检'));
      test.setAttribute('aria-describedby',this.hint.id);
      test.onclick=()=>this.submit(true);
      actions.append(test,back,apply);
      d.append(head,area,actions);
      document.body.append(d);
      close.onclick=back.onclick=()=>this.dismiss();
      apply.onclick=()=>this.submit();
      // Keep the host's Escape, palette and window commands outside this
      // dialog. An Escape here closes one layer and preserves the profile.
      d.addEventListener('keydown',e=>{
        e.stopPropagation();
        if(e.isComposing||e.keyCode===229)return;
        if(e.key==='Escape'){e.preventDefault();if(!e.repeat)this.dismiss();return}
        if(e.key==='F5'||e.key==='F11'||e.ctrlKey&&['KeyK','KeyM','Comma','Slash'].includes(e.code))e.preventDefault();
      });
      d.oncancel=e=>{e.preventDefault();this.dismiss()};
      d.onclose=()=>{if(!d.open)this.control.setAttribute('aria-expanded','false')};
    }
    get visible(){
      return this.client.visible&&this.client.page==='profiles'&&!document.hidden;
    }
    open(){
      if(!this.visible||this.control.hidden||this.dialog?.open||document.querySelector('dialog[open]'))return;
      const s=this.client.state;
      if(!s||s.testing||s.parallel)return;
      if(!this.dialog)this.build();
      this.context=[s.epoch,s.profileId,s.engine];
      this.error.hidden=this.success.hidden=true;this.successPhase=null;this.uplink='';
      this.control.setAttribute('aria-expanded','true');
      this.guide.panel.open=false;
      this.dialog.showModal();this.sync();this.close.focus();this.inspect();
      this.dialog.querySelector('.t4-content').scrollTop=0;
    }
    dismiss(){
      if(!this.dialog?.open)return;
      this.clearInspect();
      this.dialog.close();
      this.control.setAttribute('aria-expanded','false');
      if(this.visible&&!this.control.hidden)this.control.focus({preventScroll:true});
    }
    clearInspect(){
      if(this.inspectTimer)clearTimeout(this.inspectTimer);
      this.inspectTimer=null;this.reading=null;
    }
    inspect(){
      const c=this.client,s=c.state;
      if(!this.visible||!this.dialog?.open||!s||s.testing||s.parallel||s.engine!=='native'||
        !s.tun?.inspect||s.tun.active||s.tun.trialBusy||this.pending||this.reading||!Number.isSafeInteger(s.epoch))return;
      this.uplink='checking';
      const ticket=this.reading={requestId:++this.inspectSerial,epoch:s.epoch};
      this.sync();
      this.inspectTimer=setTimeout(()=>{
        if(this.reading!==ticket)return;
        this.clearInspect();this.uplink='unknown';this.sync();
      },3500);
      try{c.send('tunInspect',{requestId:ticket.requestId})}
      catch{this.clearInspect();this.uplink='unknown';this.sync()}
    }
    checklist(v,s,working){
      this.checks.hidden=!v.integrated||v.active||s.tun.trialBusy===true||!!this.pending?.trial;
      if(this.checks.hidden)return;
      const t=s.tun,c=this.client,canStart=!s.running&&!!c.profile&&!s.fault&&!s.runtimeMissing;
      const busy=!!s.busy||working,owned=['owned','recoverable'].includes(s.lease);
      const lease={owned:'星轨管理',recoverable:'待恢复',conflict:'需核对',external:'其他应用接管',off:'已关闭',unsupported:'策略限制'};
      let blocked=0;
      const row=(id,status,value,action='',disabled=false,hint='')=>{
        const r=this.rows[id];
        if(status==='fix')blocked++;
        if(r.row.dataset.state!==status)r.row.dataset.state=status;
        set(r.value,value);set(r.fix,action);
        r.fix.hidden=!action;r.fix.title=hint;r.fix.disabled=busy||disabled;
        r.fix.setAttribute('aria-label',action+(hint?'，'+hint:''));
      };
      const proxyAction=s.lease==='owned'&&s.localRetired?'关闭系统代理':'恢复原代理';
      const adminHelp=s.running?'先停止内核':owned?'先'+proxyAction:!t.canRelaunch?'请核实代理状态并完成当前操作':'需要 Windows 确认';
      if(v.service)row('Admin','ok','星轨按需服务');
      else if(v.broker)row('Admin','wait','Windows 按次授权');
      else row('Admin',t.admin?'ok':'fix',t.admin?'已获得':s.running?'先停内核':'待授权',
        !t.admin&&t.relaunch?'以管理员身份重新打开':'',!t.canRelaunch||s.running||!['off','external'].includes(s.lease),adminHelp);
      const stop=s.running&&!t.admin&&!v.broker&&t.relaunch,apply=v.pending&&!stop;
      row('Engine',!s.running||apply||stop?'fix':'ok',s.running?apply?'设置待应用':'已启动':s.libraryClosed?'配置库未打开':'未启动',
        stop?'停止内核':apply?c.active?'应用最新设置':'返回当前配置':s.running?'':s.libraryClosed?'打开配置库':canStart?'启动内核':'添加配置',
        !s.running&&!s.libraryClosed&&!!(s.fault||s.runtimeMissing));
      row('Proxy',s.lease==='off'||v.keep?'ok':'fix',v.keep?'自检时保留':lease[s.lease]||'待核实',owned?proxyAction:s.lease==='conflict'?'核实状态':'');
      row('Dns',v.secured?'ok':'fix',v.dns,!v.secured&&!v.changeDns?'选择 DNS':'');
      row('Uplink',v.needDual?'fix':v.checking||this.uplink!=='candidate'&&!v.wifi?'wait':'ok',
        v.checking?'本机检查中':v.wifi?'Wi-Fi Direct · '+(v.needDual?'需双栈':'双栈'):this.uplink==='candidate'?
          '已找到出口 · '+(v.ipv6?'双栈':'仅 IPv4'):'开启时进一步核实',
        v.needDual&&!v.changeIp?'设置 IPv6':'');
      const heading=v.keep?'双栈自检前检查':'开启前检查';
      set(this.summary,blocked?heading+' · '+blocked+' 项待处理':v.checking?'正在检查':heading);
      this.reload.hidden=!t.inspect;
      this.reload.disabled=busy||v.checking;
      this.reload.setAttribute('aria-busy',String(v.checking));
    }
    settings(ipv6){
      this.dismiss();this.client.settings();
      const item=$(ipv6?'clientIPv6':'clientDns');
      if(item?.closest('dialog[open]'))item.focus();
    }
    repair(id){
      this.sync();
      const c=this.client,s=c.state,row=this.rows[id];
      if(!this.dialog?.open||!this.visible||this.pending||this.checks.hidden||!row||row.fix.hidden||
          row.fix.disabled||!s||s.busy||s.testing||s.parallel||s.tun?.active)return;
      const v=draw(s,this.uplink);
      if(id==='Admin'){
        if(!s.tun?.canRelaunch||!s.tun.relaunch||s.tun.admin||v.broker||s.running||
            !['off','external'].includes(s.lease)||!Number.isSafeInteger(s.epoch))return;
        this.dismiss();
        try{c.post({type:'adminRelaunch',epoch:s.epoch})}
        catch{c.notify('无法请求重新打开，请正常退出星轨后以管理员身份运行。','error')}
      }else if(id==='Engine'){
        this.dismiss();
        if(!s.running){
          if(s.libraryClosed)c.library();
          else if(c.profile)c.power();
          else c.add();
        }else if(!s.tun.admin&&!v.broker&&s.tun.relaunch)c.power();
        else if(v.pending){
          if(c.active)c.applyProfile();
          else{c.id=s.profileId;c.draw()}
        }
      }else if(id==='Proxy'&&['owned','recoverable','conflict'].includes(s.lease)){
        this.dismiss();c.proxyAction();
      }else if(id==='Dns'||id==='Uplink')this.settings(id==='Uplink');
    }
    trialPanel(trial,phase,waiting,view){
      const {busy,report}=trial;
      this.trial.hidden=!busy&&!report;
      if(this.trial.hidden){this.trialOn=false;return}
      if(!busy)this.trialOn=false;
      else if(phase==='on')this.trialOn=true;
      const testing=busy&&phase==='on'&&!waiting;
      const restoring=busy&&!waiting&&!testing&&(this.trialOn||['closing','stopping','attention'].includes(phase));
      const passed=protocols.filter(key=>report?.[key]==='pass').length;
      const unstarted=stoppedBeforeActivation(report);
      const clean=cleanup.every(key=>report?.[key]==='pass')&&proxyIntact(report);
      const model=this.client.state.tun;
      const stale=!!report&&(model?.trialCurrent===false||model?.lastCheckedAt>0&&
        (Date.now()<model.lastCheckedAt||Date.now()-model.lastCheckedAt>=600000));
      const ok=!stale&&!unstarted&&clean&&passed===4&&report?.ok===true;
      this.trial.dataset.status=busy?'busy':ok?'ok':'warn';
      this.trial.setAttribute('aria-busy',String(!!busy));
      set(this.trialTitle,busy?'双栈自检':stale?'历史记录 · 需重新自检':'上次双栈自检');
      set(this.trialCount,busy?waiting?'等待确认':testing?'转发检测中':restoring?'核对中':'准备中':
        (unstarted?'未开始':passed+' / 4 通过')+(clean?unstarted?' · 已核对':' · 已恢复':' · 需核对'));
      const outcome=(key,state,caption)=>{
        const cell=this.trialItems[key];
        if(cell.dataset.state!==state)cell.dataset.state=state;
        set(cell.lastChild,caption);
      };
      for(const key of protocols){
        const value=report?.[key],known=['pass','fail','timeout'].includes(value);
        if(busy)outcome(key,testing?'busy':'unknown',testing?'检测中':restoring?'待核实':'等待');
        else outcome(key,known?value:'unknown',known?{pass:'通过',fail:'失败',timeout:'超时'}[value]:'未测');
      }
      for(const key of cleanup){
        const value=report?.[key],closed=key==='closed';
        if(busy)outcome(key,restoring?'busy':'unknown',restoring?'核对中':testing&&closed?'已接管':'等待');
        else if(value==='pass')outcome(key,'pass',unstarted?closed?'未开启':'未变':closed?'已关闭':'已恢复');
        else if(value==='fail')outcome(key,'fail',closed?'待核实':'有变化');
        else outcome(key,'unknown','未确认');
      }
      this.trialProxy.hidden=busy?!this.pending?.keepProxy&&this.client.state.tun?.trialKeepProxy!==true:!report?.proxy;
      if(!this.trialProxy.hidden){
        if(busy)outcome('proxy',restoring?'busy':'unknown',restoring?'核对中':'待核对');
        else outcome('proxy',report.proxy==='pass'?'pass':'fail',report.proxy==='pass'?'未变':'待核实');
      }
      if(busy){
        set(this.title,waiting?'等待本机确认':testing?'正在检测 IPv4 与 IPv6':restoring?'正在核对网络恢复':
          phase==='off'?'正在核对网络状态':'正在准备双栈自检');
        set(this.reason,waiting?'请在星轨的确认窗口中核对本次自检。确认前不会接管路由。':
          testing?'正在通过 TUN 检查 HTTPS 和 UDP。激活后最多测试 8 秒，随后自动关闭。':
          restoring?'正在回收临时虚拟网卡，核对路由与 DNS 是否恢复。':
          view.service?'正在连接星轨按需服务。网卡组件就绪后会核实出口并进行 HTTPS 预检。':
          view.broker?'请按 Windows 提示确认本次授权。网卡组件就绪后会先核实出口并进行 HTTPS 预检。':
          phase==='off'?'正在核实当前出口、系统路由和网卡 DNS。':
          '先经当前线路验证 Cloudflare 的 TLS 连接，再临时启用双栈 TUN。');
      }
    }
    sync(){
      const s=this.client.state;
      const hide=!s||!!s.parallel||!!s.testing||!s.tun;
      if(this.control.hidden!==hide)this.control.hidden=hide;
      if(hide){this.pending=null;this.dismiss();return}
      if(this.pending&&(this.pending.epoch!==s.epoch||this.pending.id!==s.profileId))this.pending=null;
      // Hidden windows receive state for other features. Skip even the view
      // calculation until the user actually returns to the proxy page.
      if(!this.client.visible||this.client.page!=='profiles'){this.dismiss();return}
      const view=draw(s,this.dialog?.open?this.uplink:'');
      const trial=trialView(s,view,this.pending);
      const caption='TUN 虚拟网卡 · '+(trial.busy?'双栈自检中':view.title);
      const working=!!this.pending||s.operation==='tun'||!!trial.busy;
      if(this.control.dataset.tone!==view.tone)this.control.dataset.tone=view.tone;
      if(this.control.title!==caption){
        this.control.title=caption;this.control.setAttribute('aria-label',caption);
      }
      if(this.control.getAttribute('aria-busy')!==String(working))this.control.setAttribute('aria-busy',String(working));
      if(!this.dialog?.open)return;
      if(!this.visible||this.context[0]!==s.epoch||this.context[1]!==s.profileId||this.context[2]!==s.engine){
        this.dismiss();return;
      }
      if(this.successPhase!==s.tun.phase||view.tone==='warn')this.success.hidden=true;
      this.dialog.dataset.tone=trial.busy?'trial':view.tone;
      this.dialog.dataset.integrated=String(view.integrated);
      this.dialog.dataset.working=String(working);
      this.dialog.dataset.retained=String(!!view.keepReady&&trial.eligible);
      const route=this.path.querySelectorAll('b');
      route[1].textContent=view.native?'本机端口':'虚拟网卡';
      route[2].textContent=view.native||view.integrated?'内置引擎':'独立内核';
      this.badge.textContent=trial.busy?'限时自检':view.integrated&&view.ipv6?'双栈 · 仅本次':'仅本次';
      this.path.setAttribute('aria-label',view.native?'内置引擎的工作路径示意':'虚拟网卡的工作路径示意');
      const enabling=this.pending?.enable??s.tun.phase==='starting';
      const waiting=working&&s.operation!=='tun'&&!s.busy&&!s.tun.trialBusy&&!!this.pending;
      const verifying=view.integrated&&s.mode==='global';
      if(trial.report&&(view.tone==='ready'||stoppedBeforeActivation(trial.report))&&!working&&!view.active){
        const result=trial.report;
        const closed=result.closed==='pass';
        const clean=closed&&result.routes==='pass'&&result.dns==='pass';
        const unstarted=stoppedBeforeActivation(result);
        const stoppedTitle=result.stage==='service'?'按需服务未就绪':result.stage==='declined'?'已取消 Windows 授权':result.stage==='authorization'?'网卡组件未获授权':
          result.stage==='preflight'?'线路预检未通过':result.stage==='capture'?'无法读取网络状态':'网卡准备未完成';
        set(this.title,!closed?'自检结束，网卡状态待核实':unstarted?stoppedTitle:'自检结束，TUN 已关闭');
        set(this.reason,!closed?'请确认临时虚拟网卡已关闭，并核对当前网络。':
          !proxyIntact(result)?'未能确认系统代理保持原状，请检查 Windows 代理设置。':
          unstarted&&result.stage==='service'?'未启用虚拟网卡。请核对版本和账户，从托盘退出后重开星轨。':
          unstarted?'未启用虚拟网卡，四项转发均未测试。'+(clean?'':'请核对当前路由与 DNS。'):
          !clean?'请检查路由和 DNS。确认网络恢复后再开启 TUN。':
          result.ok===true&&protocols.every(k=>result[k]==='pass')?
            '四项转发均通过，路由和 DNS 已恢复。'+(result.proxy==='pass'?'自检前后的星轨系统代理一致。':'如需持续接管，请开启本次 TUN。'):
            '路由和 DNS 已恢复。请核对下方结果，未测项目无法判断连通性。');
      }else if(!trial.busy){
        set(this.title,working?waiting?'等待本机确认':enabling?'正在开启 TUN':'正在回收虚拟网卡':view.title);
        set(this.reason,!working?view.reason:waiting?'请在星轨的确认窗口中核对本次操作。':
          enabling&&view.service?'已请求星轨按需服务，将核对出口并配置临时路由。':
          enabling&&view.broker?'请按 Windows 提示确认本次授权。网卡组件就绪后将核对出口并配置临时路由。':
          enabling?verifying?'先经当前出口检查 Cloudflare 的 TLS 连接，再配置路由和网卡 DNS。':'正在核对出口、准备虚拟网卡和路由。':
            '正在撤销临时路由和网卡 DNS，内核会继续运行。');
      }
      this.trialPanel(trial,s.tun.phase,waiting,view);
      this.checklist(view,s,working);
      this.guide.update(view,s,trial,working);
      this.details.hidden=view.native||!!trial.busy;
      $('tun4Adapter').textContent=view.active?view.device:'未开启';
      $('tun4Dns').textContent=view.dns;
      $('tun4Ip').textContent=view.ipv6?'IPv4 与 IPv6':'仅 IPv4';
      $('tun4Stack').textContent=view.integrated?'gVisor':'混合';
      this.hint.hidden=view.native;
      const hint=view.integrated?(view.ipv6?'双栈接管 IPv4 与 IPv6。IPv6 直连仍需可用的本地 IPv6 出口。':'仅接管 IPv4，IPv6 可能继续直连。Wi-Fi Direct 需要双栈。')+
        (view.active?'开启期间暂停订阅下载，关闭后不会自动重启。':verifying?'全局模式会先验证一次到 Cloudflare 的 TLS 连接。':'开启时会再次核实出口。'):
        (view.ipv6?'':'IPv6 流量可能继续直连。')+'仅当次授权，不会随登录或重启自动开启 TUN。';
      set(this.hint,trial.busy?'关闭此面板不会中止自检。可返回 TUN 面板查看本次结果。':
        trial.eligible?'先经当前线路验证 Cloudflare 的 TLS 连接。激活后最多测试 8 秒，随后自动关闭并核对路由与 DNS。'+
          (view.keep?'系统代理保持不动，已有连接可能重连。':''):
          hint+(trial.show&&trial.gate?' '+trial.gate:''));
      const available=view.action||view.changeDns||view.changeIp;
      if((document.activeElement===this.apply&&(s.busy||working||!available))||
          (document.activeElement===this.test&&(!trial.eligible||working))||
          this.checks.contains(document.activeElement)&&(this.checks.hidden||document.activeElement.hidden||document.activeElement.disabled))
        this.back.focus({preventScroll:true});
      this.test.hidden=!trial.show||working;
      this.test.disabled=!trial.eligible||working;
      this.test.title=trial.gate||(trial.eligible?view.keep?'保留星轨系统代理，临时开启 TUN，完成后自动关闭':'临时开启 TUN，完成后自动关闭':'请先完成开启前检查');
      this.apply.hidden=!!trial.busy||!available&&!working;
      this.apply.disabled=!!s.busy||working||view.checking;
      set(this.apply,working?waiting?'等待确认':enabling?'开启中':'回收中':view.changeDns?'网络与规则':view.changeIp?'设置 IPv6':view.action);
      this.apply.className=view.active?'cl-danger':'cl-cta';
      this.apply.setAttribute('aria-busy',String(working));
      this.back.textContent=trial.busy||trial.eligible?'返回':this.apply.hidden?'知道了':'返回';
    }
    submit(trial=false){
      this.sync();
      if(!this.dialog?.open||!this.visible||this.pending||(!trial&&(this.apply.disabled||this.apply.hidden)))return;
      const c=this.client,s=c.state,v=draw(s,this.uplink);
      if(s.parallel||s.testing||s.busy||v.native)return;
      if(trial&&(trial!==true||this.test.hidden||this.test.disabled||!trialView(s,v,null).eligible))return;
      if(v.changeDns||v.changeIp){this.settings(v.changeIp);return}
      if((!v.action&&!(trial&&v.keepReady))||!s.running||!s.profileId||!Number.isSafeInteger(s.epoch)||
        (!s.tun?.admin&&!v.broker&&!(v.integrated&&v.active)))return;
      this.error.hidden=this.success.hidden=true;
      this.pending={epoch:s.epoch,id:s.profileId,requestId:++c.serial,enable:!v.active};
      if(trial){
        this.pending.trial=true;
        if(v.keepReady)this.pending.keepProxy=true;
        this.trialOn=false;this.dialog.querySelector('.t4-content').scrollTop=0;
      }
      this.back.focus({preventScroll:true});
      this.sync();
      try {
        c.send('tun',{...this.pending,confirmed:true,previous:s.selected||'',mode:s.mode||''});
      } catch {
        this.pending=null;this.error.textContent='无法连接星轨，请重新打开代理页。';this.error.hidden=false;this.sync();
      }
    }
    receive(m){
      if(m?.type==='clientState'){queueMicrotask(()=>this.sync());return false}
      if(m?.type==='tunInspection'){
        if(!this.reading||!this.dialog?.open||!this.visible||m.epoch!==this.reading.epoch||
          m.requestId!==this.reading.requestId||m.epoch!==this.client.state?.epoch)return true;
        this.clearInspect();
        this.uplink=['candidate','wifiDirect'].includes(m.uplink)?m.uplink:'unknown';
        this.sync();return true;
      }
      if(m?.type!=='clientResult'||m.action!=='tun')return false;
      const job=this.pending;
      if(!job||job.id!==m.id||m.requestId!==job.requestId||job.epoch!==this.client.state?.epoch)return true;
      this.pending=null;
      this.sync();
      const message=m.message||'请核实当前内核与网卡状态。';
      this.client.record(message);
      if(this.dialog?.open){
        const report=this.client.state.tun?.trial;
        const explained=job.trial&&!this.trial.hidden&&report?.requestId===job.requestId&&report.epoch===job.epoch&&
          stoppedBeforeActivation(report)&&cleanup.every(k=>report[k]==='pass')&&proxyIntact(report);
        this.error.hidden=!!m.ok||!!explained||this.client.state.tun?.detail===message;
        this.error.textContent=this.error.hidden?'':message;
        this.successPhase=job.trial?'off':job.enable?'on':'off';
        this.success.hidden=!m.ok||job.trial===true||this.client.state.tun?.phase!==this.successPhase;this.success.textContent=m.ok?message:'';
        this.dialog.querySelector('.t4-content').scrollTop=0;
        if(m.ok&&!job.enable)this.inspect();
      }else if(this.visible)this.client.notify(message,m.ok?'ok':'error');
      return true;
    }
  }
  return Object.freeze({attach(client){const anchor=$('editNetwork');return anchor?new Panel(client,anchor):null}});
})();
