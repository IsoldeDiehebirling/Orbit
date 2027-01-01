'use strict';
// Passive on the overview. A new local snapshot is requested only on open
// or refresh. The three network actions have separate, explicit entry points.
window.OrbitReadiness=(()=>{
  const carriers={wlan:'物理 WLAN',wifiDirect:'Wi-Fi Direct',ethernet:'以太网',other:'其他接口'};
  const leases={owned:'星轨管理',off:'已关闭',external:'由其他应用管理',unsupported:'设置不兼容',conflict:'归属冲突',recoverable:'有待恢复的设置'};
  const values={pass:'通过',fail:'未通过',timeout:'超时',refused:'服务拒绝',unavailable:'通道失败',invalid:'回包异常',cancelled:'已取消'};
  const leaseAdvice={
    external:'Windows 正在使用其他代理。星轨的节点和流量只代表经过星轨的连接。',
    conflict:'Windows 代理与接管记录不一致。请先核对当前代理，星轨会保留现有设置。',
    recoverable:'上次接管尚未结束。请在代理页核对记录，再决定是否恢复。',
    unsupported:'检测到自动配置或不支持的设置。请先核对 Windows 代理选项。',
    off:'Windows 系统代理已关闭。应用仍可单独使用星轨的本机端口。'
  };
  const reasons={global:'需使用全局模式',dns:'请先在代理页选择加密 DNS',fixed:'需选择支持 UDP 的固定节点',
    tun:'TUN 运行中，请使用双栈自检结果',lan:'局域网共享期间暂停检测',pending:'请先应用网络设置',idle:'需先启动内核'};
  const phases={off:'已停用',watching:'正在守护',waiting:'等待网络稳定',checking:'正在复核',restored:'线路已验证',attention:'需核对',paused:'已暂停'};
  const inWindow=(t,now,limit)=>Number.isSafeInteger(t)&&t>0&&now>=t&&now-t<limit;
  const clock=t=>new Date(t).toLocaleTimeString('zh-CN',{hour12:false});
  const name=(dict,k,def)=>Object.hasOwn(dict,k)?dict[k]:def;
  const put=(el,text,tone='')=>{if(el.textContent!==text)el.textContent=text;if(el.dataset.tone!==tone)el.dataset.tone=tone};
  const counted=n=>Number.isSafeInteger(n)&&n>=0;
  const node=(tag,cls,text)=>{
    const n=document.createElement(tag);
    n.className=cls;
    if(text)n.textContent=text;
    return n;
  };
  let c,env,d,ui,seq=0,pending=0,confirmKey='',lastRead=0,deadline=0,retryUntil=0,error='';
  function button(id,caption,action){
    const n=node('button','rd-button',caption);n.type='button';n.id='rd'+id;n.onclick=action;return n;
  }
  function actionKey(s){
    return JSON.stringify([s.epoch,s.profileId,s.mode,s.selected,s.lease,s.port,s.networkRecovery?.generation,
      s.readiness?.revision,s.networkRecovery?.retry,s.readiness?.globalKey]);
  }
  function cancelConfirm(){
    confirmKey='';ui.confirm.hidden=true;ui.online.setAttribute('aria-expanded','false');
  }
  function close(){
    if(!d?.open)return;
    cancelConfirm();resetCopy();pending=0;error='';d.close();
  }
  function eligible(s){
    const ctx=env?.read();
    return !!ctx&&!ctx.shellHidden&&!ctx.blocked&&ctx.mainPage==='overview'&&s?.running&&
      s.engine==='native'&&!s.parallel&&!s.testing&&Number.isSafeInteger(s.epoch);
  }
  function usable(s){return !s.uncertain&&!s.pending&&!s.operation&&!s.busy&&!c.inFlight}
  function make(){
    d=node('dialog','rd-panel');d.id='readinessPanel';
    d.setAttribute('aria-labelledby','rdTitle');
    const header=node('header','rd-header'),title=node('h2','rd-title','接管检查');
    title.id='rdTitle';
    const badge=node('span','rd-badge'),x=button('Close','×',close);
    badge.setAttribute('role','status');x.setAttribute('aria-label','关闭接管检查');
    header.append(title,badge,x);
    const body=node('div','rd-body'),items={};
    function section(title,action){
      const card=node('section','rd-section'),row=node('div','rd-line');
      row.append(node('h3','rd-subtitle',title),action);card.append(row);
      body.append(card);return card;
    }
    function strip(card,rows){
      const grid=node('dl','rd-grid');
      for(const [key,title] of rows){
        const g=node('div','rd-cell'),v=node('dd','rd-value');
        v.id='rd-'+key;items[key]=v;
        g.append(node('dt','rd-label',title),v);grid.append(g);
      }
      card.append(grid);
    }
    const refresh=button('Refresh','重新检查本机',inspect);
    const local=section('01　系统代理与出口',refresh);
    strip(local,[['lease','系统代理'],['listener','本机端口'],['carrier','IPv4 出口'],['dns','出口 DNS']]);
    const note=node('p','rd-note');note.id='rdLocalNote';local.append(note);
    const advice=node('div','rd-advice'),hint=node('p','rd-note');
    const manage=button('Manage','查看代理设置',()=>{
      if(!d.open||!eligible(c.state)||advice.hidden)return;
      close();env.navigate('profiles');
      requestAnimationFrame(()=>{
        const b=document.getElementById('systemProxy');
        if(!b?.isConnected||!b.getClientRects().length)return;
        b.scrollIntoView({block:'nearest'});
        if(!b.disabled)b.focus({preventScroll:true});
      });
    });
    advice.append(hint,manage);advice.hidden=true;local.append(advice);
    const online=button('Retry','复核 HTTPS',review);
    const line=section('02　当前线路',online);
    strip(line,[['watch','网络恢复'],['web','HTTPS'],['ntp','UDP · NTP'],['stun','UDP · STUN']]);
    const explain=node('div','rd-explain'),detail=node('p','rd-note'),udp=button('Udp','检测 UDP',sendUdp);
    explain.append(detail,udp);line.append(explain);
    const reason=node('p','rd-note rd-reason');reason.id='rdReason';line.append(reason);
    udp.setAttribute('aria-describedby',reason.id);online.setAttribute('aria-describedby',reason.id);
    const confirm=node('div','rd-confirm');confirm.hidden=true;confirm.id='rdConfirm';
    const accept=button('Accept','开始复核',recover);
    const back=button('Cancel','取消',()=>{cancelConfirm();online.focus()});
    online.setAttribute('aria-controls',confirm.id);online.setAttribute('aria-expanded','false');
    const prompt=node('p','rd-note');
    confirm.append(prompt,back,accept);
    line.append(confirm);
    const tun=button('Tun','打开 TUN 面板',()=>{
      if(!d.open||!eligible(c.state)||tun.disabled)return;
      close();env.navigate('profiles');c.tun?.open();
    });
    const t=section('03　双栈 TUN 自检',tun);
    strip(t,[['tcp4','IPv4 · TCP'],['udp4','IPv4 · UDP'],['tcp6','IPv6 · TCP'],['udp6','IPv6 · UDP']]);
    const rest=node('div','rd-rest'),when=node('span','rd-note');rest.append(when);
    for(const [key,label] of [['closed','网卡'],['routes','路由'],['dns','DNS'],['proxy','代理']]){
      const v=node('span','rd-result',label);items['test'+key]=v;rest.append(v);
    }
    t.append(rest);
    const footer=node('footer','rd-footer');
    const legend=node('span','rd-note','本机状态保留 1 分钟，线路结果保留 10 分钟。换网或换节点后需复测。');
    const copy=button('Copy','复制检查摘要',copySummary);
    copy.title='只复制检查结果，不含节点名称、订阅、网络地址或端口';
    const feedback=node('span','rd-feedback');feedback.setAttribute('role','status');
    footer.append(legend,feedback,copy);
    d.append(header,body,footer);document.body.append(d);
    ui={x,badge,body,items,note,detail,when,online,refresh,confirm,prompt,accept,udp,tun,advice,hint,reason,copy,feedback,legend};
    d.addEventListener('cancel',e=>{
      e.preventDefault();if(confirmKey){cancelConfirm();online.focus()}else close();
    });
    d.addEventListener('close',()=>{if(!d.open){cancelConfirm();pending=0}});
  }
  let copySeq=0,copyTimer=0;
  function resetCopy(){
    clearTimeout(copyTimer);copySeq++;
    put(ui.feedback,'');ui.feedback.hidden=true;ui.legend.hidden=false;
    ui.copy.dataset.busy='false';ui.copy.disabled=!!pending;put(ui.copy,'复制检查摘要');
  }
  async function copySummary(){
    if(!d.open||!eligible(c.state)||pending||ui.copy.disabled)return;
    sync();
    if(!d.open)return;
    const ticket=++copySeq;
    const items=ui.items;
    // Use only local labels and normalized, bounded results. No raw controller strings.
    const lines=['星轨 · 接管检查  '+clock(Date.now()),ui.badge.textContent];
    for(const key of ['lease','carrier','dns','watch','web','ntp','stun','tcp4','udp4','tcp6','udp6']){
      const el=items[key];lines.push(el.previousElementSibling.textContent+'　'+el.textContent);
    }
    if(c.state.mode==='rule')lines.push('HTTPS 仅检查当前规则下的 Cloudflare 目标，可能直连，不能据此判断固定节点。');
    lines.push('本机端口　'+(items.listener.dataset.tone==='ok'?'正常':items.listener.dataset.tone==='warn'?'未响应':'待核实'));
    if(ui.note.dataset.tone==='warn')lines.push('旧端口仍有连接');
    for(const key of ['closed','routes','dns','proxy']){
      const result=items['test'+key];if(!result.hidden)lines.push(result.textContent);
    }
    ui.copy.dataset.busy='true';ui.copy.disabled=true;
    let success=false;
    try{await navigator.clipboard.writeText(lines.join('\r\n'));success=true}catch{}
    if(!d.open||ticket!==copySeq)return;
    put(ui.feedback,success?'已复制检查结果，未包含节点名称、地址或端口。':'无法写入剪贴板，请核对系统权限。',success?'ok':'warn');
    ui.legend.hidden=true;ui.feedback.hidden=false;ui.copy.dataset.busy='false';ui.copy.disabled=!!pending;
    put(ui.copy,success?'已复制':'重试复制');
    if(typeof OrbitMotion!=='undefined')OrbitMotion.change(ui.feedback);
    copyTimer=setTimeout(resetCopy,2600);
  }
  function inspect(){
    const s=c.state,now=Date.now();
    if(!d.open||!eligible(s)||!usable(s)||pending||now>=lastRead&&now-lastRead<900)return;
    cancelConfirm();lastRead=now;deadline=now+5500;error='';
    seq=Math.max(seq,s.readiness?.requestId||0)%2000000000+1;
    pending=seq;
    c.send('inspectHandoff',{requestId:seq});sync();
  }
  function singleGlobal(s){
    const r=s?.readiness;
    return s?.mode==='global'&&s.lease==='owned'&&s.networkRecovery?.retry===false&&
      r?.globalReady===true&&typeof r.globalKey==='string'&&/^[0-9a-f]{32}$/.test(r.globalKey)&&
      !c.private&&!s.private&&!s.lanShare?.enabled;
  }
  function canRetry(s){
    const r=s?.readiness,n=s?.networkRecovery;
    const manual=s?.mode==='rule'?r?.ruleReady===true&&['off','owned','external'].includes(s.lease):singleGlobal(s);
    const allowed=manual?!r.ruleTicket&&Number.isSafeInteger(r.revision)&&r.revision>=0&&
      Number.isSafeInteger(n?.generation)&&n.generation>=0&&r.generation===n.generation&&!['waiting','checking'].includes(n.phase):
      s?.mode==='global'&&s.lease==='owned'&&n?.retry===true;
    return eligible(s)&&usable(s)&&!pending&&s.profileId&&allowed&&!document.hidden&&!s.trial?.active&&
      !s.tun?.active&&!s.tun?.trialBusy&&!s.udpCheck?.running&&Date.now()>=retryUntil;
  }
  function review(){
    const s=c.state,ticket=s?.readiness?.ruleTicket;
    if(d.open&&eligible(s)&&Number.isSafeInteger(ticket)&&ticket>0){
      cancelConfirm();c.send(s.mode==='global'?'cancelGlobalHttps':'cancelRuleHttps',{requestId:ticket});return;
    }
    if(!d.open||!canRetry(c.state))return;
    if(confirmKey){cancelConfirm();return}
    put(ui.prompt,s.mode==='rule'?
      '星轨将通过本机端口访问 cloudflare-dns.com，查询 example.com。按当前规则可能直连，Cloudflare 会看到所用出口地址。只测一次，最长 10 秒。':
      singleGlobal(s)?'星轨会通过本机端口和当前全局线路访问 cloudflare-dns.com，查询 example.com。Cloudflare 会看到出口地址。只测一次，最长 10 秒，不切换线路或重启组件。':
      '星轨将通过当前节点访问 Cloudflare，查询 example.com。连续两次失败时，可能会刷新当前转发组件，保留原节点。');
    confirmKey=actionKey(c.state);ui.confirm.hidden=false;ui.online.setAttribute('aria-expanded','true');
    ui.accept.focus();ui.confirm.scrollIntoView({block:'nearest'});
  }
  function recover(){
    const s=c.state;
    if(!d.open||!canRetry(s)||confirmKey!==actionKey(s)){cancelConfirm();return}
    cancelConfirm();retryUntil=Date.now()+1800;
    if(s.mode==='rule'||singleGlobal(s)){
      seq=seq%2000000000+1;
      const fields={id:s.profileId,confirmed:true,requestId:seq,
        generation:s.readiness.generation,revision:s.readiness.revision};
      if(s.mode==='global')fields.globalKey=s.readiness.globalKey;
      c.send(s.mode==='global'?'checkGlobalHttps':'checkRuleHttps',fields);
    }else c.send('retryNetworkRecovery',{id:s.profileId,confirmed:true});
    sync();
  }
  function sendUdp(){
    const s=c.state;if(!d.open||!eligible(s)||ui.udp.disabled)return;
    const running=s.udpCheck?.running===true;
    if(!running&&(!usable(s)||s.udpCheck?.reason!=='ready'))return;
    cancelConfirm();c.post({type:'udpCheck',action:running?'cancel':'run',epoch:s.epoch});
  }
  function sync(){
    if(!d?.open)return;
    const s=c.state;if(!eligible(s)){close();return}
    const now=Date.now(),r=s.readiness||{},n=s.networkRecovery||{},u=s.udpCheck||{},t=s.tun||{};
    if(pending&&r.requestId===pending){pending=0;error='';if(typeof OrbitMotion!=='undefined')OrbitMotion.change(ui.note)}
    if(pending&&(now>deadline||now<lastRead)){pending=0;error='本机状态有变化，请重新检查'}
    if(confirmKey&&(actionKey(s)!==confirmKey||!canRetry(s)))cancelConfirm();
    const coherent=!s.uncertain&&!s.pending&&!s.changedProfile&&r.generation===n.generation&&Number.isSafeInteger(n.generation);
    const local=coherent&&!pending&&!error&&r.current===true&&inWindow(r.checkedAt,now,60000);
    const rule=s.mode==='rule',ruleBusy=Number.isSafeInteger(r.ruleTicket)&&r.ruleTicket>0;
    const afterLink=at=>window.PrismDiagnostics?.afterLink?.(at)!==false;
    const scope=coherent&&!r.webExpired&&!t.active&&!t.trialBusy&&!ruleBusy&&navigator.onLine!==false&&
      !['waiting','checking'].includes(n.phase)&&!(n.phase==='paused'&&n.reason==='suspend')&&
      (rule?r.webMode==='rule'&&r.ruleReady===true:s.mode==='global'&&(!r.webMode||r.webMode==='global'));
    const webFailed=scope&&afterLink(r.webFailedAt)&&inWindow(r.webFailedAt,now,600000);
    const legacy=!Object.hasOwn(r,'webScope')&&!Object.hasOwn(r,'proxyVerified');
    const borrowed=window.PrismDiagnostics?.borrowed?.(s)===true;
    const web=scope&&!r.webFailedAt&&afterLink(r.webAt)&&inWindow(r.webAt,now,600000)&&
      (legacy||window.PrismDiagnostics?.webProof?.(r,s.mode,s.lease)===true);
    const udp=coherent&&s.mode==='global'&&!t.active&&u.reason==='ready'&&u.generation===n.generation&&inWindow(u.checkedAt,now,600000);
    const report=t.trial;
    const trial=coherent&&s.mode==='global'&&t.trialCurrent===true&&report?.epoch===s.epoch&&report?.requestId>0&&
      !t.trialBusy&&!t.active&&inWindow(t.lastCheckedAt,now,600000);
    const hasIssue=webFailed||n.phase==='attention'||t.phase==='attention'||s.uncertain||['conflict','recoverable','unsupported'].includes(s.lease)||
      local&&r.summary==='attention'||trial&&!report.ok;
    const ok=local&&r.summary==='ok'&&web&&!hasIssue&&s.lease==='owned'&&r.listener===true&&r.dnsCount>0;
    const expired=!!r.checkedAt&&!local;
    ui.body.setAttribute('aria-busy',String(!!pending));
    put(ui.badge,pending?'检查本机中':hasIssue?'有项目需核对':expired?'请重新检查':ok&&!borrowed?(rule?'本机正常，目标可达':'本机与 HTTPS 正常'):local?'已检查本机':'等待检查',
      hasIssue?'warn':ok&&!borrowed?'ok':'');
    const item=(key,text,tone)=>put(ui.items[key],text,tone);
    item('lease',name(leases,s.lease,'待核实'),s.lease==='owned'?'ok':s.lease==='off'?'':'warn');
    item('listener',local?(r.listener?'端口 '+s.port:'未响应'):'待核实',local?(r.listener?'ok':'warn'):'');
    item('carrier',local?name(carriers,r.carrier,'待核实'):'待核实');
    item('dns',local&&counted(r.dnsCount)?r.dnsCount+' 个地址':'待核实');
    const previous=r.previousPort>0?'　·　原端口 '+r.previousPort+(counted(r.previousCount)?' 连接 '+r.previousCount:' 待核实'):'';
    put(ui.note,pending?'正在核对本机监听、连接数和默认出口…':error||(!local?
      s.pending||s.uncertain?'配置或线路有变化，请先在代理页核对。':expired?'本机结果已过期。重新检查只访问本机。':'本机状态尚未检查。':
      clock(r.checkedAt)+'　·　当前端口连接 '+(counted(r.clientCount)?r.clientCount:'未知')+previous+
      (r.previousCount>0?'，部分应用仍在使用旧端口。':'')),local&&r.previousCount>0?'warn':'');
    const how=s.pending||s.uncertain?'当前配置和运行中的线路不一致，请先核对代理设置。':
      t.active&&s.lease==='off'?'':name(leaseAdvice,s.lease,'')||
      (local&&r.previousCount>0?'旧连接可能仍在传输。请检查应用的手动代理设置，必要时重新连接。':
       local&&!r.listener?'本机端口未响应，请在代理页确认内核状态。':
       local&&r.dnsCount===0?'当前出口没有可见的 DNS 地址，请核对网卡设置。':'');
    ui.advice.hidden=!how;put(ui.hint,how);
    ui.copy.disabled=!!pending||ui.copy.dataset.busy==='true';
    ui.refresh.setAttribute('aria-busy',String(!!pending));
    put(ui.refresh,pending?'正在检查…':'重新检查本机');
    ui.refresh.disabled=!usable(s)||!!pending||now>=lastRead&&now-lastRead<900;
    item('watch',borrowed&&n.phase==='restored'?'查看自动恢复':(rule||singleGlobal(s))&&!['attention','waiting'].includes(n.phase)?'仅监测出口':
      n.phase==='restored'&&!web?'等待复核':name(phases,n.phase,'不可用'),n.phase==='attention'?'warn':!rule&&n.phase==='restored'&&web?'ok':'');
    item('web',ruleBusy?'复核中':webFailed?'未通过 '+clock(r.webFailedAt):web?(rule||borrowed?'目标可达 ':'通过 ')+clock(r.webAt):
      r.webAt||r.webFailedAt||r.webExpired?'需复核':'尚未验证',web&&!borrowed?'ok':webFailed?'warn':'');
    function test(key,valid,outcome,busy,expired=false){
      const good=valid&&outcome==='pass',bad=valid&&!good&&Object.hasOwn(values,outcome)&&outcome!=='cancelled';
      item(key,busy?'检测中':valid?name(values,outcome,'未测'):expired?'需复测':'未测',good?'ok':bad?'warn':'');
    }
    for(const k of ['ntp','stun'])test(k,udp,u[k],u.running,u.expired===true);
    put(ui.detail,borrowed?'单站结果无法确认备用线路。'+(rule?'按规则可能直连。':'')+'请在自动恢复中查看三站检查。':
      rule?'仅检查星轨本机端口按当前规则访问 Cloudflare 的结果。可能直连，无法据此判断固定节点。':
      singleGlobal(s)?'当前线路可手动复核 HTTPS。检查只通过星轨的本机端口访问 Cloudflare，不会修改代理或 DNS。':
      n.phase==='restored'&&!web?'之前的 HTTPS 结果已过期，请重新复核。':n.detail||'UDP 仅检测 Cloudflare NTP 与 Twilio STUN，两个目标独立判定。');
    const why=[];
    const checking=ruleBusy||['checking','waiting'].includes(n.phase);
    if(rule&&webFailed)why.push('可稍后重试，或检查目标域名命中的分流规则');
    if(singleGlobal(s)&&webFailed)why.push('未能通过星轨访问检查目标，可重试或换一条线路');
    if(rule&&!checking&&!r.ruleReady&&!t.active&&!s.pending&&!s.uncertain){
      why.push(u.reason==='lan'||s.lanShare?.enabled?'局域网共享期间暂停 HTTPS 复核':
        ['conflict','recoverable','unsupported'].includes(s.lease)?'请先核对系统代理状态':'请等待默认出口稳定后再复核 HTTPS');
    }
    if(!rule&&!checking&&!n.retry&&!singleGlobal(s)&&!t.active){
      if(s.lease!=='owned')why.push('HTTPS 复核需先由星轨接管系统代理');
      else if(s.mode!=='global')why.push('HTTPS 复核需使用规则或全局模式');
      else if(s.trial?.active)why.push('试运行结束后可手动复核 HTTPS');
      else if(c.private||s.private)why.push('隐私模式下暂停手动复核全局线路');
      else if(s.lanShare?.enabled)why.push('局域网共享期间暂停 HTTPS 复核');
      else why.push('请先确认网络稳定且全局线路使用代理节点');
    }
    if(!u.running&&u.reason!=='ready'&&Object.hasOwn(reasons,u.reason))why.push('UDP 检测'+(u.reason==='fixed'?'需使用支持 UDP 的固定节点':'暂不可用，'+reasons[u.reason]));
    if(udp&&!u.running&&u.ntp==='pass'&&u.stun!=='pass'&&u.stun!=='cancelled')why.push('时间服务可达，STUN 未通过。单个目标失败不能说明所有 UDP 都不可用');
    ui.reason.hidden=!why.length;put(ui.reason,why.join('。')+(why.length?'。':''));
    ui.online.disabled=!ruleBusy&&!canRetry(s);
    put(ui.online,ruleBusy?'取消复核':n.phase==='checking'?'复核中…':n.phase==='waiting'?'等待网络…':'复核 HTTPS');
    ui.online.setAttribute('aria-busy',String(checking));
    ui.udp.disabled=!u.running&&(!usable(s)||u.reason!=='ready'||!!pending||['checking','waiting'].includes(n.phase));
    put(ui.udp,u.running?'取消 UDP':udp?'复测 UDP':'检测 UDP');
    ui.udp.title=ui.udp.disabled&&Object.hasOwn(reasons,u.reason)?reasons[u.reason]:'使用当前固定节点，分别检测 Cloudflare NTP 和 Twilio STUN';
    ui.tun.disabled=!c.tun||!t.integrated||!!s.busy||!!c.inFlight;
    for(const k of ['tcp4','udp4','tcp6','udp6'])test(k,trial,report?.[k],t.trialBusy);
    put(ui.when,t.trialBusy?'正在自检':t.active?'TUN 运行中':trial?clock(t.lastCheckedAt)+' 关闭后':report?'上次结果已过期':'当前线路暂无自检记录');
    for(const [k,label] of [['closed','网卡'],['routes','路由'],['dns','DNS'],['proxy','代理']]){
      const p=trial&&report[k],v=ui.items['test'+k];v.hidden=!trial||k==='proxy'&&!p;
      put(v,label+(p==='pass'?(k==='closed'?'已关闭':k==='proxy'?'未变':'已恢复'):'待核实'),p==='pass'?'ok':'warn');
    }
  }
  function open(){
    if(!c||!eligible(c.state)||document.querySelector('dialog[open]'))return;
    if(!d)make();
    resetCopy();
    d.showModal();ui.body.scrollTop=0;ui.x.focus();sync();inspect();
  }
  function attach(client,context){c=client;env=context}
  return {attach,open,sync,tick:sync};
})();
