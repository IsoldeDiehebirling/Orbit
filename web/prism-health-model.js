'use strict';
// This projection consumes a current PrismDiagnostics report and bounded,
// caller-scoped observations. It can run without the desktop, a clock or I/O.
// Never echo controller strings, profile names, URLs or process identifiers.
(function(global){
  const titles={network:'本地网络',proxy:'系统代理',listener:'星轨内核',dns:'DNS 解析',https:'当前线路',route:'分流规则',udp:'UDP 通信',ipv6:'IPv6'};
  const actions={recovery:'网络恢复',transfer:'接管与迁移',independence:'独立检查',readiness:'接管检查',profiles:'查看配置',
    routes:'查看线路',network:'网络设置',connections:'实时连接',settings:'查看设置',lineCheck:'线路优选',
    dnsProbe:'检测解析',smart:'智能连接',ruleLab:'分流实验室'};
  const carriers={wlan:'无线网络',wifiDirect:'Wi-Fi Direct',ethernet:'以太网',other:'其他网卡'};
  const owners={verge:'Clash Verge',mihomo:'Mihomo',other:'其他代理'};
  const resolvers={system:'系统 DNS',alidns:'阿里加密 DNS',cloudflare:'Cloudflare 加密 DNS'};
  const get=(table,key)=>typeof key==='string'&&Object.hasOwn(table,key)?table[key]:'';
  const integer=n=>Number.isSafeInteger(n)&&n>=0;
  const port=n=>integer(n)&&n>0&&n<=65535;
  const field=(tone,text,detail,action='')=>({tone,text,detail,action,label:get(actions,action)});
  const status=(title,row)=>({title,leadId:row.id||'',detail:row.detail,tone:row.tone,action:row.action,label:row.label});
  const good=(...a)=>field('good',...a),info=(...a)=>field('info',...a),warn=(...a)=>field('warn',...a);
  const bad=(...a)=>field('bad',...a),unknown=(...a)=>field('unknown',...a);

  // A standby observation is about the tested leaf only. No names, URLs or
  // controller text enter the projection. Never borrow a different session's
  // observation or turn the results of an uncommitted candidate into a pass.
  function standbyEvidence(s,now,linkAt=0){
    const x=s?.standby,n=s?.networkRecovery,r=s?.readiness;
    if(!x||!n||!r)return null;
    const recovery=x.enabled===true&&x.recovery===true&&x.smart===false&&x.continuous===true;
    const stopped=x.enabled===false&&x.phase==='error'&&x.recoveryFailed===true;
    const progress=recovery&&['checking','switching','verifying'].includes(x.phase);
    // The separate global-mode watcher may pause on a stable link in rule
    // mode or with system DNS. The standby guard still has its own authority
    // and discards its evidence before the network generation changes.
    const watcherPaused=n.phase==='paused'&&n.reason!=='suspend'&&
      (recovery||stopped?x.recoveryReason==='ready':x.smart===true&&x.smartReason==='ready');
    // Only a newer observation of the same route can supersede an old
    // HTTPS failure. A gateway, listener or unknown fault still takes priority.
    const routeIssue=recovery&&s.mode==='global'&&n.phase==='attention'&&integer(n.updatedAt)&&
      n.detail==='当前线路未通过 HTTPS 检查。可重新检查或选择备用节点。';
    if((x.enabled!==true&&!stopped)||s.running!==true||s.engine!=='native'||s.lease!=='owned'||
       !['global','rule'].includes(s.mode)||s.private||s.testing||s.parallel||s.readOnly||
       s.uncertain||s.pending||s.changedProfile||s.fault||s.runtimeMissing||s.libraryClosed||
       s.trial?.active||s.tun?.active||s.tun?.trialBusy||['on','starting','closing','stopping','attention'].includes(s.tun?.phase)||
       s.operation&&!(progress&&s.operation==='standby')||r.ruleTicket>0||
       [x.reason,x.smartReason,x.recoveryReason].includes('protected')||
       !port(s.port)||!integer(n.generation)||n.generation!==r.generation||!integer(r.revision)||
       !watcherPaused&&!routeIssue&&!['watching','restored','ready'].includes(n.phase))return null;
    const fresh=at=>integer(now)&&integer(at)&&at>0&&at<=now&&now-at<600000&&at>=linkAt&&
      (!integer(s.startedAt)||at>=s.startedAt)&&(!integer(n.updatedAt)||at>=n.updatedAt)&&(!routeIssue||at>n.updatedAt);
    const error=(detail)=>({tone:'warn',status:'自动恢复未完成',text:'需要检查',detail,phase:'error'});
    if(stopped)return fresh(x.recoveryFailedAt)?
      error('自动恢复已停止。请检查当前线路，或换一条可用的备用线路。'):null;
    // During a trial, recoverySlot already points to the tentative route.
    // Distinguish that from the last committed choice. Never use a pre-trial
    // mask or infer that a candidate has passed from its index alone.
    const verifying=x.phase==='verifying';
    const limit=Array.isArray(x.choices)?x.choices.length:0;
    const slot=value=>integer(value)&&value<=limit;
    const candidate=x.recoveryCandidateSlot===undefined&&verifying?x.recoverySlot:x.recoveryCandidateSlot;
    const active=x.recoveryActiveSlot===undefined?(verifying?0:x.recoverySlot):x.recoveryActiveSlot;
    if(recovery&&(limit<1||limit>2||!slot(x.recoverySlot)||!slot(active)||
       (verifying?!slot(candidate)||candidate!==x.recoverySlot:active!==x.recoverySlot||candidate!==undefined&&candidate!==0)))return null;
    const line=active?'备用 '+active:'受检线路';
    if(progress){
      const pending=(status,text,detail)=>({tone:'info',phase:x.phase,status,text,detail});
      if(verifying)return candidate?
        pending('正在验证备用','复核备用 '+candidate,'正试用备用 '+candidate+'。三个网站全部通过后才会保留这次切换。'):
        pending('正在验证原线路','复核原线路','已临时切回原线路，正在重新检查三个网站。');
      if(x.phase==='switching')return pending('正在尝试备用','寻找可用线路',
        active?'备用 '+active+' 连续检查未通过，正在核对原线路和其他候选线路。':'受检线路连续检查未通过，正在按顺序检查备用线路。');
      return pending('正在复核线路','检查中','正在通过'+line+'访问三个网站，请等待本次结果。');
    }
    const mask=x.recoveryMask,backup=active>0;
    const failed=integer(mask)&&mask<=7?['Google','Cloudflare','GitHub'].filter((_,i)=>!(mask&(1<<i))):null;
    if(recovery&&x.phase==='error'&&fresh(x.recoveryFailedAt??x.checkedAt)){
      const next=failed?.length&&fresh(x.checkedAt)?failed.join('、')+' 检查未通过。':'请复测常用网站，必要时手动换线。';
      return error('自动恢复未完成，仍在使用'+(active?line:'原线路')+'。'+next);
    }
    if(!fresh(x.checkedAt))return null;
    if(x.smart===true&&!x.recovery&&x.phase==='armed'&&now-x.checkedAt<90000){
      const q=x.smartReview;
      if(q?.kind==='partial'&&(q.first===1&&q.second===-1||q.first===0&&q.second===1))
        return {tone:'warn',status:'部分网站未通过',text:'1 / 2 可达',detail:'主线只通过了两个网站中的一个。请检查打不开的网站走哪条线路。'};
      if(q?.kind==='uncertain')
        return {tone:'warn',status:'线路待复核',text:'结果待复核',detail:'检查期间连接记录有变化，暂时无法确认主线是否恢复。'};
    }
    if(!recovery||!['armed','cooldown','switched','partial'].includes(x.phase)||
       !failed||x.phase==='partial'&&mask===7)return null;
    if(!failed.length){
      const cooling=x.phase==='cooldown';
      const title=backup?'备用线路已验证':cooling?'原线路已恢复':'三站检查通过';
      const received=backup?'备用线路通过三站复核，正在使用备用 '+active+'。':
        cooling?'原线路通过三站复核，已切回。':'受检线路通过 Google、Cloudflare 和 GitHub 检查。';
      const scope=s.mode==='rule'?'只验证了这条线路，其他分流不变。':'其他网站仍需单独确认。';
      return {tone:'good',status:title,text:'3 / 3 可达',phase:x.phase,
        detail:received+scope+(cooling?'冷却期间暂停切换。':'')};
    }
    return {tone:'warn',status:mask?'部分网站未通过':'三站均未通过',text:(3-failed.length)+' / 3 可达',
      detail:line+'未通过 '+failed.join('、')+' 检查。'+(s.mode==='rule'?'请核对分流。':'请复测常用网站。')};
  }

  function health(input){
    const {state:s={},rows=[],now,local:q,latency:sample,dnsOutcome:dns,canDns=true}=input||{};
    const valid=typeof s?.running==='boolean'&&!s.testing&&!s.parallel&&!s.readOnly;
    const live=valid&&s.running;
    const report=new Map();
    if(Array.isArray(rows))for(const row of rows){
      if(!row||typeof row.id!=='string')continue;
      // A duplicate is ambiguous even if one of them says the check passed.
      report.set(row.id,report.has(row.id)?null:row);
    }
    const tone=id=>report.get(id)?.tone;
    const fault=id=>['bad','warn'].includes(tone(id));
    const n=s?.networkRecovery||{},r=s?.readiness||{},t=s?.tun||{},u=s?.udpCheck||{},a=s?.applied||{};
    const fresh=(at,ttl=60000)=>integer(at)&&at>0&&integer(now)&&now>=at&&now-at<ttl&&
      (!live||!integer(s.startedAt)||at>=s.startedAt);
    const scoped=live&&port(s.port)&&!s.uncertain&&!s.runtimeMissing&&!s.pending&&!s.changedProfile&&
      integer(n.generation)&&r.generation===n.generation;
    const suspended=n.phase==='paused'&&n.reason==='suspend';
    const settling=n.phase==='waiting'||n.phase==='checking'||suspended;
    const guard=live&&standbyEvidence(s,now);
    const leafOnly=s?.operation==='standby'&&guard?.tone==='info';
    const switching=!leafOnly&&['start','stop','restore','recover','takeover','retireLocal','archiveProxy','trialStart','trialKeep',
      'trialEnd','applyProfile','network','mode','pick','policy','standby','tun','backupApply','refreshWorkers'].includes(s?.operation);
    const checked=scoped&&!switching&&!settling&&r.current===true&&fresh(r.checkedAt);
    const tunnel=t.active===true||['attention','on','starting','closing','stopping'].includes(t.phase);
    const current=scoped&&!switching&&!settling&&!tunnel&&!t.trialBusy;
    const local=valid&&q&&!q.stale&&!q.desktopOnly&&fresh(q.checkedAt)&&q.running===live&&
      (q.epoch==null||q.epoch===s.epoch)&&q.tun===tunnel&&q.port===(live?s.port:0)&&(!live||port(q.port))&&
      !switching&&!s.uncertain&&q.lease===s.lease?q:null;
    const manual=local?.managed===false&&local.pac===false&&local.autoDetect===false;
    const listener=live&&local?.listenerKnown===true&&local.listener===true;
    const mode=live?s.mode:'',rule=mode==='rule',globalMode=mode==='global';
    const gw=n.phase==='attention'&&fresh(n.updatedAt,600000)&&n.detail==='未能确认稳定的默认出口。请检查本地网络或稍后重试。';
    const offline=input?.connection?.status==='本机可能离线';
    const down=offline||gw&&!(checked&&get(carriers,r.carrier)&&r.checkedAt>n.updatedAt);
    const measure=current&&!down&&!s.balanced&&(rule||globalMode)&&fresh(sample?.at,600000)&&port(sample.ms);
    const ms=measure?sample.ms+' ms':'';
    const probes=canDns&&live&&s.engine==='native'&&!s.uncertain&&!tunnel&&!t.trialBusy&&!settling&&!switching;
    const question=probes?'dnsProbe':live?'network':'profiles';
    const sample76=current&&!down&&guard;
    // The independent inspector can invalidate an observation earlier, e.g.
    // after a WebView offline event. Require both projections to agree.
    const proof=sample76&&tone('https')===sample76.tone&&report.get('https').detail===sample76.detail?sample76:null;

    function network(){
      if(!live)return unknown('待检查','启动内核后可核对本机 IPv4 默认出口。','profiles');
      if(offline)return warn('本机可能离线','检查 Wi-Fi 或网线。连上网络后再确认当前线路。','readiness');
      if(suspended)return info('等待唤醒','唤醒后重新获取出口，睡眠前的记录不再作为依据。');
      if(settling)return info(n.phase==='checking'?'正在复核':'等待网络',health.recoveryStep(n)||'正在等待网卡和默认出口稳定，请稍后查看。');
      if(!proof&&n.phase==='attention'&&n.carried===true&&fresh(n.updatedAt,600000)&&tone('https')!=='good')
        return warn('等待复核','网络已稳定，上次检查未通过。请核对当前本机端口和线路。','readiness');
      if(down)return warn('出口待恢复','未能确认稳定的默认出口。请先检查网线、无线网络和网关，再重新检查。','recovery');
      const name=checked&&get(carriers,r.carrier);
      if(name)return good(name,'本机已识别 IPv4 默认出口。能否访问外网仍需单独验证。','readiness');
      if(!proof&&n.phase==='attention'&&fresh(n.updatedAt,600000)&&!fault('listener')&&!fault('https'))
        return warn('复核未完成','网络恢复检查尚未确认，请核对本机端口和网络出口。','readiness');
      if(checked&&r.carrier==='unknown')return unknown('未识别出口','当前检查没有识别出 IPv4 网卡，仅凭此项无法确定断网。','readiness');
      return unknown('待检查','缺少近期的默认出口记录。重新检查本机，或打开接管检查。','readiness');
    }
    function proxy(){
      if(s.lease==='conflict'||s.lease==='recoverable'||s.trial?.phase==='conflict'||s.trial?.active&&s.trial.phase==='review')
        return warn('需要复核','保留可用的原代理，先核对当前设置与恢复记录。','recovery');
      if(switching)return info('切换中','操作完成后重新核对系统代理归属。');
      if(tone('proxy')==='bad'){
        if(local?.owner==='missing')return bad('端口未监听','系统代理所指的端口无人监听。先检查原客户端，再核对恢复方案。','recovery');
        return bad('归属不符','当前监听程序和接管记录不同，请先核对原代理。','recovery');
      }
      if(tone('proxy')==='warn')return warn('需要核对','系统设置受限或代理归属有变化，请保留设置并重新核对。','independence');
      if(local?.managed===true||local?.owner==='managed')return info('策略管理','系统策略管理代理。请保留当前设置。','independence');
      if(local?.pac===true||local?.autoDetect===true||local?.owner==='auto')return info('自动配置','代理可能随访问目标变化，请核对实际连接。','independence');
      if(s.lease==='external'){
        if(local?.owner==='orbit'&&listener&&local.systemPort===s.port)
          return info('未接管','系统指向星轨端口，但本次没有接管记录。请核对归属。','independence');
        const name=manual&&local.proxyOn===true&&get(owners,local.owner);
        const prior=s.proxyReview;
        if(checked&&manual&&local.proxyOn===true&&prior?.local===true&&port(prior.port)&&prior.port===local.systemPort){
          if(prior.ready===false)return warn(name||'核验待确认','原代理未通过接管前核验，请保留当前设置并重新检查。','transfer');
          if(prior.ready===true)return info(name||'其他代理','已核实 '+(name||'其他代理')+' 正在监听系统代理端口。接管前会再次确认。','transfer');
        }
        return info(name||'其他代理',name?'系统代理指向'+name+'。星轨只统计经过自身的连接。':'系统仍使用其他代理，星轨未接管。重新检查可核对归属。','transfer');
      }
      if(s.lease==='off')return info('已关闭',tunnel?'手动代理关闭，请另行核对 TUN。':'手动代理关闭。应用仍可单独设置代理。','transfer');
      if(tone('proxy')==='good'&&manual&&listener&&s.lease==='owned'&&local.proxyOn===true&&local.owner==='orbit'&&local.systemPort===s.port)
        return good(s.trial?.active?'试运行中':'星轨管理','接管记录、系统代理与星轨监听端口一致。','transfer');
      return unknown('待核实','需要同时核对接管记录、系统设置和端口归属。','independence');
    }
    function engine(){
      if(s.runtimeMissing)return bad('组件缺失','请核对安装文件和运行组件。','settings');
      if(s.operation==='start'||s.operation==='stop')return info(s.operation==='start'?'启动中':'停止中','等待内核操作完成后重新检查。');
      if(!live)return info('未启动','尚未启动本机内核。可在配置中确认线路和启动选项。','profiles');
      if(tone('listener')==='bad'||local?.listenerKnown===true&&local.listener===false)
        return bad('监听异常','星轨没有监听预期端口，请检查内核和端口占用。','network');
      if(fault('listener')||checked&&r.listener===false)return warn('握手待核对','本机端口检查未通过，请重新核对内核状态。','readiness');
      if(listener&&tone('listener')==='good')return good(checked&&r.listener===true?'握手通过':'监听中',
        checked&&r.listener===true?'已确认监听归属和本机握手。':'已确认星轨正在监听本机端口，尚未核对握手。','readiness');
      if(checked&&r.listener===true)return info('握手通过','本机握手正常，监听进程归属仍待核实。','independence');
      return info('运行中','内核已运行。重新检查可核对本机监听和握手。','independence');
    }
    function resolution(){
      if(!live)return info('未验证','内核未启动，暂时无法验证当前解析。','profiles');
      const name=get(resolvers,a.dns);
      if(name&&probes&&scoped&&fresh(dns?.checkedAt)){
        if(dns.ok===true&&tone('dns')==='good')return good('解析通过',name+' 取得了可用的公开地址，仅验证本次示例查询。',question);
        if(dns.ok===false&&tone('dns')==='warn')return warn('解析未通过','本次示例查询未获得可用结果，请核对网络和 DNS 服务后再试。','recovery');
      }
      if(checked&&a.dns==='system'&&r.dnsCount===0)return warn('地址待核对','网卡未列出系统 DNS 地址。请核对网络配置，或单独验证解析。',question);
      if(!name)return unknown('待核对','尚未确认生效的 DNS 设置。','network');
      return unknown('未实测','当前使用'+name+'。'+(probes?'经确认可单独检测示例域名。':'当前未验证解析结果。'),question);
    }
    function line(){
      if(!live)return unknown('未启动','启动内核后再验证当前出口。','profiles');
      if(mode==='direct')return info('直连模式','当前未使用代理节点。','connections');
      if(down||settling)return unknown('等待网络','请等待本机出口稳定后再验证当前线路。');
      if(tunnel||t.trialBusy)return info('请查看 TUN','当前需单独核对虚拟网卡的转发情况。','readiness');
      if(s.uncertain||s.pending||s.changedProfile)return unknown('配置待核对','请先核对当前生效的配置与线路。','profiles');
      if(proof&&!fault('listener'))return field(proof.tone,proof.text,proof.detail,
        proof.tone==='info'?'':proof.tone==='good'?'connections':rule?'ruleLab':'smart');
      if(tone('https')==='warn')return warn('验证未通过','最近的 HTTPS 或转发检查未通过。先查看检测详情，再比较候选线路。',rule?'ruleLab':'smart');
      if(fault('listener'))return unknown('等待内核','请先核对星轨内核与本机端口。','readiness');
      if(r.ruleTicket>0||s.trial?.phase==='checking')return info('验证中','正在验证本次 HTTPS 目标。');
      // This model also runs standalone. Do not elevate a stale diagnostic
      // row if the newer host evidence has been revoked or changed scope.
      const scoped=!Object.hasOwn(r,'webScope')&&!Object.hasOwn(r,'proxyVerified')||
        integer(r.revision)&&Object.hasOwn(r,'webScope')&&Object.hasOwn(r,'proxyVerified')&&
        (globalMode?s.lease==='owned'&&r.webScope==='proxy'&&r.proxyVerified===true:
          rule&&r.webScope==='rule'&&r.proxyVerified===false);
      const verified=current&&scoped&&!r.webExpired&&fresh(r.webAt,600000)&&!r.webFailedAt&&
        (globalMode&&r.webMode==='global'&&tone('https')==='good'||
         rule&&r.webMode==='rule'&&r.ruleReady===true&&tone('https')==='info'&&report.get('https').action==='connections');
      const extra=ms?' 线路基准延迟 '+ms+'。':'';
      if(verified&&rule)return info('仅目标可达','Cloudflare 按规则可达，可能直连。尚未验证代理线路。'+extra,'ruleLab');
      if(verified)return good(ms||'目标可达','当前线路通过了 Cloudflare 检查。其他网站仍需单独确认。'+extra,'readiness');
      if(s.lease==='owned'&&s.standby?.enabled&&s.standby.recovery&&(s.standby.recoverySlot>0||s.standby.recoveryActiveSlot>0))
        return unknown('备用待复核','缺少备用线路的近期验证结果。请在自动恢复中重新检查。','connections');
      const past=input?.connection?.previous;
      if(current&&s.lease==='owned'&&typeof past==='string'&&/^(?:[1-5][0-9] 分钟|(?:[1-9]|1[0-9]|2[0-3]) 小时)前$/.test(past))
        return unknown('需复核',past+'通过 HTTPS 目标检查。结果已过期，点「接管检查」复核。','readiness');
      if(ms)return info(ms,'这是该线路的基准测速。当前出口尚无有效的 HTTPS 验证结果。','readiness');
      return unknown('待验证','缺少近期的出口验证结果，可单独核对 HTTPS 或对比线路。','readiness');
    }
    function rules(){
      if(!live)return info('未运行','启动内核后查看实际分流方式。','profiles');
      if(tone('profile')==='bad')return bad('配置异常','当前配置读取失败或没有受支持的节点，请检查订阅。','profiles');
      if(s.pending||s.uncertain||s.changedProfile)return warn('配置待核对','已保存的配置与当前运行状态尚未对齐，请先核对生效内容。','profiles');
      if(fault('route'))return warn('规则待核对','订阅规则存在未支持的条目，请核对实际采用的规则。','network');
      if(mode==='direct')return info('全直连','当前使用直连模式。可在实时连接中核对实际去向。','connections');
      if(globalMode)return info('全局代理','全局模式下已有连接可能沿用原线路。','connections');
      if(rule&&typeof a.useProvider==='boolean')return info('规则模式',a.useProvider?'本地和订阅规则共同分流，可预览具体目标。':'当前按本地规则分流，可预览具体目标。','ruleLab');
      return unknown('待核对','尚未确认当前运行模式或规则来源。','profiles');
    }
    function datagram(){
      if(!live)return unknown('未检测','启动内核后再检查 UDP。','profiles');
      if(u.running||t.trialBusy)return info('检测中','请等待本次检查完成。');
      if(tunnel)return info('暂不适用','TUN 使用期间不单独检测 UDP。','readiness');
      if(!globalMode||u.reason==='global')return info('暂不适用','独立检测需要全局模式和固定节点。','readiness');
      if(u.reason==='dns')return info('需加密 DNS','当前暂不能单独检测 UDP。','network');
      if(u.reason==='fixed')return info('需固定节点','请选择支持 UDP 的固定节点。','routes');
      if(!current||down||u.expired||u.reason!=='ready'||u.generation!==n.generation||!fresh(u.checkedAt,600000))
        return unknown('未检测','没有当前网络下有效的 UDP 检测结果。','readiness');
      if(tone('udp')==='good'&&u.ntp==='pass'&&u.stun==='pass')return good('两项通过','NTP 和 STUN 两个目标均已通过，其他 UDP 应用需分别核对。','readiness');
      if(tone('udp')==='warn')return warn('需复核','NTP 或 STUN 未通过，结果仅适用于本次检测目标。','readiness');
      return unknown('待验证','检测未完成，暂时无法确认 UDP 通信。','readiness');
    }
    function ipv6(){
      if(!live)return info('未运行','内核未启动，暂时无法确认 IPv6 生效设置。','network');
      if(typeof a.ipv6!=='boolean')return unknown('待核对','当前内核没有提供 IPv6 生效设置。','network');
      if(!a.ipv6)return info('未启用','星轨内核未启用 IPv6。此项不代表系统网卡状态。','network');
      if(tone('tun')==='good'&&current&&globalMode&&t.trialCurrent===true&&t.trial?.epoch===s.epoch&&
         t.trial.tcp6==='pass'&&t.trial.udp6==='pass'&&fresh(t.lastCheckedAt,600000))
        return good('自检通过','最近一次 TUN 自检的 IPv6 TCP 与 UDP 目标均通过。仅限该次自检。','readiness');
      return info('已启用','当前内核已启用 IPv6，尚未验证 IPv6 目标。','network');
    }
    const checks={network,proxy,listener:engine,dns:resolution,https:line,route:rules,udp:datagram,ipv6};
    const items=Object.entries(titles).map(([id,title])=>({id,title,...(valid?checks[id]():unknown('待核对','请在主窗口重新检查。'))}));
    const counts={items,confirmed:items.filter(i=>i.tone==='good').length,issues:items.filter(i=>['bad','warn'].includes(i.tone)).length,
      unknown:items.filter(i=>i.tone==='unknown').length};
    const byId=Object.fromEntries(items.map(i=>[i.id,i]));
    const top=()=>{
      if(!valid)return status('等待主窗口',unknown('','请在星轨主窗口核对当前网络状态。'));
      if(tone('tun')==='bad'||t.phase==='attention')return status('请核对虚拟网卡',bad('','尚未确认 TUN 已正常关闭或网络设置已恢复，请先查看恢复方案。','recovery'));
      for(const id of ['proxy','listener'])if(['bad','warn'].includes(byId[id].tone))return status(byId[id].title+'需核对',byId[id]);
      if(!live)return status('内核未启动',byId.listener);
      if(settling||down)return status(offline?'本机可能离线':suspended?'等待网络唤醒':down?'本地出口待恢复':n.phase==='checking'?'正在检查网络':'等待网络稳定',byId.network);
      if(proof&&proof.tone===byId.https.tone&&(proof.tone==='info'||proof.phase==='error'))
        return status(proof.status,byId.https);
      for(const id of ['network','route','dns','https','udp'])if(['bad','warn'].includes(byId[id].tone))
        return status(byId[id].title+'需核对',byId[id]);
      if(switching)return status('正在更新状态',info('','请在当前操作完成后重新检查。'));
      if(s.lease==='external'){
        const label=byId.proxy.text;
        const title=['Clash Verge','Mihomo'].includes(label)?'系统使用 '+label:label==='未接管'?'星轨尚未接管':label==='其他代理'?'系统使用其他代理':'系统代理由其他设置管理';
        return status(title,byId.proxy);
      }
      if(s.lease==='off')return status('系统代理已关闭',byId.proxy);
      if(byId.proxy.tone!=='good')return status('系统代理待核实',byId.proxy);
      if(byId.listener.tone!=='good'||byId.network.tone!=='good')return status('本机信息待核实',byId.listener.tone!=='good'?byId.listener:byId.network);
      if(mode==='direct')return status('当前使用直连',byId.route);
      if(tunnel)return status('虚拟网卡已启用',byId.https);
      if(proof&&byId.https.tone===proof.tone)return status(proof.status,byId.https);
      if(byId.https.tone==='good'&&byId.dns.tone==='good')
        return status('关键检查通过',good('','星轨监听、系统代理、DNS 和指定 HTTPS 目标已核实。应用实际出口仍需分别确认。','connections'));
      if(byId.https.tone==='good')return status('目标可达，解析待测',byId.dns);
      return status('继续核对当前线路',byId.https);
    };
    const primary=top();
    // The same sanitized observations drive both the summary and its explanation.
    // Never turn a coincident signal, a missing observation or a success on one
    // destination into a root-cause claim about unrelated traffic.
    const finding=(impact,next,related=[])=>({impact,next,related});
    const issue=id=>['warn','bad'].includes(byId[id]?.tone);
    function explain(id){
      if(!valid)return finding('当前窗口缺少有效的运行状态。','回到主窗口，重新检查本机。');
      if(id==='tun')return finding('虚拟网卡可能仍接收部分流量。此时只核对系统代理无法判断出口。','先在网络恢复中核对虚拟网卡和恢复记录，再查看新连接。',['proxy','listener']);
      if(switching&&!issue(id))return finding('正在更新的配置可能改变本次结果。','操作结束后重新检查，再与新连接对照。');
      if(!live&&!(id==='proxy'&&issue(id)))return s.runtimeMissing?
        finding('运行组件不完整，暂时无法验证转发。','先核对程序文件和运行环境，再启动内核。',['listener']):
        finding('当前不能用星轨内核验证实际出口。其他应用可能仍在使用自己的代理。','检查所选配置和内核运行状态，再核对系统代理。',['listener','proxy']);
      const networkFirst=down||settling;
      if(networkFirst&&['network','dns','https','udp'].includes(id)){
        return finding('切换网络后，原网关和旧连接的检测结果可能不再适用。',down?
          '先核对网卡是否拿到地址和默认网关，恢复后再验证解析和出口。':
          '等待本机出口复核结束。若仍未确认，先检查网络地址，再判断线路。',['network','listener']);
      }
      switch(id){
        case 'network':
          return finding('默认出口只说明本机选择的网卡，不能确定网站是否可达。',issue(id)?
            '核对当前网卡和本机握手，只有两项都正常时再复核出口。':
            '若仅域名访问失败，先测 DNS。若只能打开部分网站，再核对分流。',['listener','dns','https']);
        case 'proxy':
          if(issue(id)&&local?.owner==='missing')return finding('系统端口没有监听程序，遵循 Windows 代理的应用可能无法连接。','先启动原代理并重新核对端口。若端口已改变，请检查恢复记录。',['listener','network']);
          if(issue(id))return finding('使用 Windows 代理的应用可能受影响。单独设置代理的应用可能走另一条路径。',
            '保留原客户端，核对系统端口与实际监听程序。归属确认前先不要切换代理。',['listener','network']);
          if(local?.managed||local?.pac||local?.autoDetect||['auto','managed'].includes(local?.owner))
            return finding('不同目标可能匹配不同系统策略。','用同一应用新建连接，核对实际使用的端口和出口。',['listener','route']);
          if(s.lease==='external'||s.lease==='off')
            return finding('星轨只统计经过自身的连接。流量为零不能说明应用离线。',
              '让应用发起一次新请求，再查星轨实时连接。若没有记录，核对应用自己的代理端口。',['listener','route']);
          return finding('系统代理只影响遵循这项设置的应用。TUN 和应用内代理需要另行核对。','核对接管记录与实际监听程序，再查看应用新连接的出口。',['listener','route']);
        case 'listener':
          return finding('本机端口负责接收应用连接。监听和握手都正常，也不能证明上游可达。',
            issue(id)?'先核对本机端口占用和内核运行状态，再复查握手。换线不能解决本机端口冲突。':
              '核实系统代理是否指向预期端口，再单独检查 HTTPS 目标。',['proxy','https']);
        case 'dns':
          return finding('使用域名的新请求可能依赖解析。已有连接和自行解析的应用表现可能不同。',
            issue(id)?'核对当前网卡和生效的 DNS，复测同一域名。若只有个别域名失败，再核对分流。':
              probes?'对照示例解析与实际失败的域名。示例通过只代表这一次查询。':'先确认当前解析设置和网络状态，再检查失败的域名。',['network','route']);
        case 'https':
          if(issue('listener')||issue('dns'))return finding('端口握手或域名解析异常都可能影响 HTTPS 检测，尚不能据此判断节点失效。',
            issue('listener')?'先核对星轨本机端口，握手通过后再复测目标。':'先复核 DNS，再用同一目标检查 HTTPS。',['listener','dns']);
          if(tunnel||t.trialBusy)return finding('虚拟网卡可能改变连接路径。','先核对 TUN 自检和实际流量走向。',['proxy','route']);
          if(issue('route'))return finding('配置和分流规则尚待核对，检测目标可能没有走预期线路。','先查看实际生效的配置，再核对目标匹配的规则和出口。',['route','proxy']);
          if(issue(id)&&s.worker?.available===true&&s.worker.phase==='attention')return finding('部分转发组件待复核，可能只影响使用该组件的线路。','先核对运行组件和节点地址，再检查同一出口。',['listener','route']);
          if(issue(id)&&s.trial?.active&&integer(s.trial.failures)&&s.trial.failures>0&&fresh(s.trial.checkedAt,600000))
            return finding('试运行的近期复核未通过。单个检测目标失败也可能触发恢复。','核对试运行状态、默认出口与原代理，确认恢复是否完成。',['proxy','network','route']);
          if(proof?.tone==='info')return finding('检查、尝试和复核是不同阶段。备用线路通过复核后才会保留。','等这次复核结束，再重试打不开的网站。',['route','proxy']);
          if(proof?.phase==='error')return finding('这次自动恢复未能确认新线路可用。已建立的连接和其他分流可能不受影响。','先复测常用网站，再检查备用线路是否可用。',['network','route','dns']);
          if(proof)return finding('本次检测只覆盖受检线路。个别应用可能使用其他线路或直接访问。',
            rule?'在分流实验室核对打不开的网站，再对照新连接的实际出口。':'对比主线与备用线路，再用常用应用复测。',['route','dns','proxy']);
          if(rule)return finding('规则模式可能让检测目标直连。单个目标的结果不能代表代理节点。',
            '在分流实验室核对目标匹配的规则，再对照应用新连接的实际出口。',['route','dns']);
          if(mode==='direct')return finding('直连结果无法评价代理线路。','从实时连接核对目标是否直连。',['route','network']);
          return finding('单个目标的 HTTPS 检查不代表所有服务，基准延迟也无法反映下载带宽。',
            '复核同一目标，再用三轮对比排查其他线路。若仅应用异常，查看其建连失败原因。',['network','listener','dns']);
        case 'route':
          return finding('规则顺序和当前模式会影响新连接，已有连接可能仍沿用旧出口。',
            issue(id)?'先检查已生效的配置和规则来源，再核对受影响的目标。':
              rule?'预览应用或域名的第一条匹配规则，再用实时连接核实实际去向。':'核对当前模式。应用分流需要规则模式，查看新连接时注意旧连接的影响。',['proxy','https']);
        case 'udp':
          return finding('语音、游戏等 UDP 流量与 TCP 建连使用不同的传输方式。','先核对检测前提和节点的 UDP 支持，再分别检查 NTP、STUN 与实际应用。',['network','https']);
        case 'ipv6':
          return finding('星轨的 IPv6 选项不能说明系统或应用是否能访问 IPv6 目标。','核实本机 IPv6 地址与默认路由，再单独验证实际目标。',['network','dns']);
        default:return finding('已核实的项目仅覆盖本次检测，个别应用可能走其他出口。','若只有一个应用异常，先查看该应用的建连质量和分流规则。',['proxy','dns','https']);
      }
    }
    for(const item of items){
      const guide=explain(item.id);
      item.guide={...guide,related:guide.related.filter(k=>k!==item.id)};
    }
    const lead=byId[primary.leadId];
    const guide=lead?{...lead.guide,related:[lead.id,...lead.guide.related].slice(0,3)}:
      explain(valid&&(tone('tun')==='bad'||t.phase==='attention')?'tun':'summary');
    // The highlight is a current stage, not a claim that all stages will run.
    const stage=proof?.tone==='info'&&primary.leadId==='https'?proof.phase:
      live&&settling&&!suspended&&!offline&&!switching&&!tunnel&&primary.leadId==='network'?
      (['settle','dhcp','cooldown'].includes(n.stage)?'gateway':['listenerWait','listener'].includes(n.stage)?'port':
        ['verify','verifyWait','renew','confirm'].includes(n.stage)?'route':''):'';
    return {...counts,...primary,guide,stage};
  }
  health.standbyEvidence=standbyEvidence;
  // Keep the stage description bounded and independent of the platform bridge.
  health.recoveryStep=function(n){
    if(!n)return '';
    const a=Number.isInteger(n.attempt)?n.attempt:0;
    if(n.phase==='waiting'){
      if(n.stage==='listenerWait'&&a===2)return '端口暂未响应，稍后会再检查一次本机端口。';
      if(n.stage==='verifyWait'&&a===2)return '首次验证未通过，正等待再次检查原线路。';
      if(n.stage==='settle')return '正在核对本机默认出口，连续两次一致后继续。';
      if(n.stage==='dhcp'&&a>=1&&a<=3&&n.waitMs===[4000,8000,16000][a-1])
        return '等待分配网络地址 · 第 '+a+'/3 次重试，本轮间隔 '+n.waitMs/1000+' 秒。';
      if(n.stage==='cooldown')return '刚刚切换了网络，等待出口稳定后再检查。';
    }
    if(n.phase==='checking'){
      if(n.stage==='listener')return a===2?'正在第二次核对本机端口。':'正在核对星轨本机端口。';
      if(n.stage==='verify'&&(a===1||a===2))return '正在复核固定出口的 HTTPS 连接 · 第 '+a+' 次。';
      if(n.stage==='renew')return '正在刷新当前转发组件，保持原有选线。';
      if(n.stage==='confirm')return '转发组件已刷新，正在复核 HTTPS 连接。';
    }
    return '';
  };
  if(typeof module!=='undefined'&&module.exports)module.exports=health;
  else global.PrismHealthModel=health;
})(globalThis);
