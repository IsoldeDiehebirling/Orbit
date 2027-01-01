'use strict';
// Read-only interpretation of the same bounded evidence as Readiness and
// Independence. No requests, timers, DOM, paths, user names or raw log text.
// A passing observation describes only what that specific check measured.
window.PrismDiagnostics=(()=>{
  const groupNames={
    system:{proxy:'系统代理',listener:'本机端口',legacy:'其他代理端口'},
    route:{profile:'配置兼容性',route:'分流方式',network:'网络出口',dns:'DNS 解析',https:'HTTPS 连通性',udp:'UDP 通信'},
    protection:{tun:'TUN 虚拟网卡',rescue:'崩溃恢复',login:'登录时启动'}
  };
  const labels={independence:'独立检查',readiness:'接管检查',profiles:'查看代理',routes:'查看线路',network:'网络设置',
    connections:'实时连接',recovery:'网络恢复',settings:'查看设置',lineCheck:'线路优选',verge:'导入配置'};
  const localWindow=60000,routeWindow=600000;
  const count=v=>Number.isSafeInteger(v)&&v>=0;
  // Counts come from C# collection sizes. Keep invalid numbers, including
  // sentinel -1 for unknown, out of both summaries and comparisons.
  const size=v=>count(v)&&v<=2147483647;
  const port=v=>count(v)&&v>0&&v<=65535;
  const get=(table,key)=>typeof key==='string'&&Object.hasOwn(table,key)?table[key]:'';
  const targets={pass:'通过',fail:'未通过',timeout:'超时',refused:'被拒绝',unavailable:'通道失败',invalid:'回包异常',cancelled:'已取消'};
  const carriers={wlan:'无线网络',ethernet:'以太网',wifiDirect:'Wi-Fi Direct',other:'其他接口'};
  const ownerNames={verge:'Clash Verge',mihomo:'Mihomo',other:'其他代理'};
  const dnsNames={system:'系统 DNS',cloudflare:'Cloudflare 加密 DNS',alidns:'阿里加密 DNS'};
  const action=(tone,detail,key='',label=labels[key]||'')=>({tone,detail,action:key,label});
  const info=(...args)=>action('info',...args),warn=(...args)=>action('warn',...args),
    good=(...args)=>action('good',...args),unknown=(...args)=>action('unknown',...args),bad=(...args)=>action('bad',...args);

  // A WebView snapshot can age between native updates. Handle both the
  // still-visible old sample and the explicit history-only native fields.
  let linkChangedAt=0;
  const standbyEvidence=(s,now)=>window.PrismHealthModel?.standbyEvidence?.(s,now,linkChangedAt);
  const ruleObservation='Cloudflare 按规则可达，可能直连。尚未验证代理线路。';
  // Older hosts only supplied webAt and webMode. Once either scope field
  // arrives, never downgrade an incomplete or conflicting pair to that format.
  // The caller additionally checks the timestamp, link generation and session.
  function webProof(r,mode,lease){
    if(!r||r.webExpired||r.webFailedAt||r.webMode!==mode||
       !(mode==='global'||mode==='rule'&&r.ruleReady===true))return false;
    if(!Object.hasOwn(r,'webScope')&&!Object.hasOwn(r,'proxyVerified'))return true;
    return count(r.revision)&&Object.hasOwn(r,'webScope')&&Object.hasOwn(r,'proxyVerified')&&
      (mode==='global'?lease==='owned'&&r.webScope==='proxy'&&r.proxyVerified===true:r.webScope==='rule'&&r.proxyVerified===false);
  }
  // A lease can survive a temporary leaf replacement. A check of the
  // configured route must not stand in for a check of the active relay.
  const borrowed=s=>s?.lease==='owned'&&s.standby?.enabled===true&&s.standby.recovery===true&&
    (s.standby.recoverySlot>0||s.standby.recoveryActiveSlot>0);
  const superseded=(s,standby)=>s.mode==='global'&&standby?.tone==='good'&&
    s.standby.checkedAt>s.readiness.webFailedAt;
  function previousHttps(s,now){
    const n=s?.networkRecovery,r=s?.readiness;
    if(!s?.running||s.lease!=='owned'||s.pending||s.changedProfile||s.uncertain||s.trial?.active||
       s.tun?.active||s.tun?.trialBusy||s.tun?.phase==='attention'||s.operation||s.testing||borrowed(s)||
       !r||r.ruleTicket||r.webFailedAt||!count(n?.generation)||n.generation!==r.generation||!count(r.revision)||
       ['paused','waiting','checking','attention'].includes(n.phase)||
       s.worker?.available&&['attention','retry','recovering'].includes(s.worker.phase))return '';
    const at=r.webExpired?r.previousWebAt:r.webAt,mode=r.webExpired?r.previousWebMode:r.webMode;
    if(!r.webExpired&&!webProof(r,s.mode,s.lease)||mode!==s.mode||!(mode==='global'||mode==='rule'&&r.ruleReady===true)||
       !count(at)||!at||at<linkChangedAt||!count(now)||now-at<routeWindow||now-at>=86400000||
       count(s.startedAt)&&at<s.startedAt)return '';
    const minutes=Math.floor((now-at)/60000);
    return minutes<60?minutes+' 分钟前':Math.floor(minutes/60)+' 小时前';
  }

  // An enabled Windows proxy proves routing ownership, not reachability. Use
  // only native proof for the same mode, route revision and network generation.
  // The provider's catch-all is not necessarily the selected main line.
  // Prefer the resolved terminal, including nested selector choices.
  function fallbackKind(s){
    if(!s?.running||s.mode!=='rule'||s.uncertain)return '';
    const path=s.defaultTarget?s.defaultPath:s.route;
    const leaf=Array.isArray(path)&&path.length?path.at(-1):s.defaultTarget;
    return leaf==='DIRECT'?'直连':leaf==='REJECT'||leaf==='REJECT-DROP'?'拒绝':'';
  }
  function connection(s,now,online){
    const r=s?.readiness,n=s?.networkRecovery;
    const fresh=t=>Number.isSafeInteger(t)&&t>0&&t>=linkChangedAt&&count(now)&&now>=t&&now-t<600000&&
      (!Number.isSafeInteger(s.startedAt)||t>=s.startedAt);
    const mark=(status,tone,proof='',recheck=false,previous='')=>({status,tone,proof,recheck,previous});
    if(!s)return mark('正在读取本机状态','wait');
    if(s.parallel||s.readOnly)return mark('并行只读','idle','请在主窗口查看当前连接。');
    if(s.runtimeMissing||s.fault||s.libraryClosed)return mark('配置待核对','warn');
    if(!s.running)return mark('未连接','idle','本机内核未启动。');
    if(s.tun?.phase==='attention')return mark('虚拟网卡待检查','warn','请核对 TUN 的关闭与恢复状态。',true);
    if(s.tun?.active)return mark('TUN 已启用','idle','请通过 TUN 自检确认当前出口。');
    if(s.lease!=='owned'){
      if(s.lease==='off')return mark('系统代理已关闭','idle','内核仍在运行，仅接受指定本机端口的连接。');
      if(s.lease==='external')return mark('其他代理生效','warn','Windows 当前没有使用星轨。');
      if(s.lease==='recoverable')return mark('代理待恢复','warn');
      return mark(s.lease==='conflict'?'系统代理已变化':'系统代理待核对','warn');
    }
    if(s.trial?.active)return mark('系统代理试运行中','wait');
    if(s.uncertain)return mark('出口待确认','warn');
    if(s.operation&&['stop','pick','mode','policy','applyProfile','restore','tun'].includes(s.operation))return mark('正在切换','wait');
    if(online===false)return mark('本机可能离线','warn','检查 Wi-Fi 或网线，联网后可复核当前线路。',true);
    if(s.pending||s.changedProfile)return mark('配置待应用','warn','请先核对配置更改，再复核联网状态。');
    if(n?.phase==='paused'&&n.reason==='suspend')return mark('等待网络唤醒','wait','唤醒后会重新核对当前网络。');
    if(n?.phase==='waiting'||n?.phase==='checking'||r?.ruleTicket>0)
      return mark(n?.phase==='waiting'?'等待网络稳定':'正在检查网络','wait',window.PrismHealthModel?.recoveryStep(n)||'');
    if(s.worker?.available&&['retry','recovering'].includes(s.worker.phase))return mark('转发组件恢复中','wait','正在恢复转发组件，请稍后复核。');
    if(s.worker?.available&&s.worker.phase==='attention')
      return mark('转发组件待检查','warn','请在运行详情中核对转发组件和当前线路。',true);
    const standby=standbyEvidence(s,now);
    if(!standby&&n?.phase==='attention'&&(!linkChangedAt||n.updatedAt>=linkChangedAt)){
      const listener=n.detail==='本机混合端口未响应，请检查内核。';
      const verified=webProof(r,s.mode,s.lease)&&r.generation===n.generation&&fresh(r.webAt)&&r.webAt>n.updatedAt;
      if(!verified||listener)return mark('网络待检查','warn',n.carried?'上次检查未通过。网络已稳定，请重新核对。':listener?'本机端口未响应，请检查内核。':'当前网络或线路需要检查。',true);
    }
    if(s.mode==='direct')return mark('系统代理 · 直连','idle','直连模式只检查本机端口。');
    const current=r&&Number.isSafeInteger(n?.generation)&&r.generation===n.generation&&
      Number.isSafeInteger(r.revision)&&r.revision>=0&&!s.tun?.active&&!s.tun?.trialBusy;
    if(current&&r.current===true&&r.listener===false&&fresh(r.checkedAt)&&now-r.checkedAt<60000)
      return mark('本机端口未响应','warn','请复核本机端口和内核状态。',true);
    if(standby&&!(standby.tone==='good'&&current&&!r.webExpired&&r.webMode===s.mode&&fresh(r.webFailedAt)&&!superseded(s,standby)))
      return mark(standby.status,standby.tone==='good'?'ok':standby.tone==='info'?'wait':'warn',standby.detail,standby.tone==='warn');
    if(s.operation==='standby')return mark('正在复核线路','wait','等待线路切换和验证完成。');
    const fallback=fallbackKind(s);
    if(fallback&&!fresh(r?.webFailedAt))
      return mark('系统代理 · 规则分流','idle','未命中规则的请求默认'+fallback+'。可在分流实验室核对网站出口。');
    if(current&&!r.webExpired&&r.webMode===s.mode&&(s.mode==='global'||s.mode==='rule'&&r.ruleReady===true)){
      if(fresh(r.webFailedAt))return mark('联网检查未通过','warn','Cloudflare HTTPS 未通过。可重新检查，或切换线路。',true);
      if(borrowed(s))return mark('备用线路待检查','idle','暂无当前备用线路的三站复核结果，可在自动恢复中重新检查。',true);
      if(webProof(r,s.mode,s.lease)&&fresh(r.webAt))return s.mode==='rule'?
        mark('系统代理 · 规则分流','idle','已按当前规则访问 Cloudflare，可能直连。请核对常用网站的实际线路。'):
        mark('已连接 · 系统代理','ok','当前全局线路已通过 Cloudflare HTTPS 检查。其他网站仍需单独确认。');
    }
    const previous=current&&previousHttps(s,now);
    if(previous)return mark('系统代理已开启','idle',previous+'通过了 HTTPS 检查。结果已过期，可重新验证。',true,previous);
    return mark('系统代理已开启','idle','Windows 正在使用星轨。可复核当前线路的 HTTPS 连通性。',true);
  }

  function inspect(input){
    const {state:s,local:q,now}=input||{};
    const live=s?.running===true,valid=typeof s?.running==='boolean'&&!s.testing&&!s.parallel&&!s.readOnly;
    const t=s?.tun||{},n=s?.networkRecovery||{},r=s?.readiness||{},u=s?.udpCheck||{},trial=s?.trial||{},w=s?.worker||{};
    const profileList=Array.isArray(s?.profiles)?s.profiles:[];
    const selected=live?s.profileId:s?.preferred;
    const p=(selected&&profileList.find(item=>item?.id===selected))||(!live&&profileList.length===1?profileList[0]:null);
    const fresh=(at,window)=>count(now)&&count(at)&&at>0&&now>=at&&now-at<window&&
      (!live||!count(s.startedAt)||at>=s.startedAt);
    const vpn=t.active===true||['starting','closing','stopping','on','attention'].includes(t.phase);
    // Replacing the affected route never changes Windows proxy ownership,
    // the port or the listener. Keep their independent observations visible.
    const guard=valid&&live&&standbyEvidence(s,now);
    const leafOnly=s?.operation==='standby'&&guard?.tone==='info';
    const moving=!leafOnly&&['start','stop','restore','recover','takeover','retireLocal','archiveProxy','trialStart','trialKeep',
      'trialEnd','applyProfile','network','mode','pick','policy','standby','tun','backupApply'].includes(s?.operation);
    const sampled=q&&valid&&!q.stale&&!q.desktopOnly&&fresh(q.checkedAt,localWindow)&&!moving&&!s.uncertain&&
      q.running===live&&q.port===(live?s.port:0)&&(!live||port(q.port))&&q.tun===vpn&&
      (q.epoch==null||q.epoch===s.epoch);
    const drift=sampled&&q.lease!==s.lease&&q.lease!=='unknown';
    const local=sampled&&!drift?q:null;
    const conflict=drift||trial.phase==='conflict'||s?.lease==='conflict';
    const owner=get(ownerNames,local?.owner);
    const owned=live&&local?.listenerKnown===true&&local.listener===true&&local.owner==='orbit'&&
      s.lease==='owned'&&local.lease==='owned'&&local.proxyOn===true&&local.systemPort===s.port&&
      local.pac===false&&local.autoDetect===false&&local.managed===false;
    const coherent=live&&port(s.port)&&!moving&&!s.pending&&!s.uncertain&&!s.changedProfile&&!s.runtimeMissing&&
      count(n.generation)&&n.generation===r.generation;
    const checked=coherent&&r.current===true&&fresh(r.checkedAt,localWindow);
    const busy=n.phase==='waiting'||n.phase==='checking',paused=n.reason==='suspend'&&n.phase==='paused';
    const changing=w.available===true&&['retry','recovering'].includes(w.phase)||s?.operation==='refreshWorkers';
    const clean=coherent&&!busy&&!paused&&!vpn&&!t.trialBusy&&!changing;
    const attention=n.phase==='attention',recentIssue=attention&&fresh(n.updatedAt,routeWindow);
    const listenerIssue=recentIssue&&n.detail==='本机混合端口未响应，请检查内核。'&&
      !(checked&&r.listener===true&&r.checkedAt>n.updatedAt);
    const rule=s?.mode==='rule',global=s?.mode==='global',direct=s?.mode==='direct';
    const app=live?s.applied:s?.network;
    const canCompare=live&&p&&!s.fault&&!s.libraryClosed&&!s.runtimeMissing&&!s.busy&&!s.operation&&clean;
    const canEdit=!s?.runtimeMissing&&!s?.fault&&!s?.libraryClosed&&!s?.busy;
    const check=live?'readiness':'profiles',network=canEdit?'network':'settings';
    const rows={
      proxy(){
        if(moving)return info('正在切换，请在操作完成后重新检查。');
        if(s.lease==='conflict'||trial.phase==='conflict')return warn('当前设置和接管记录不符，请先核对归属。','recovery');
        if(s.lease==='recoverable')return warn('发现上次接管留下的设置，请核对后再恢复。','recovery');
        if(drift)return warn('两次检查的代理归属不同，请重新核对。','independence');
        if(local?.managed===true||local?.owner==='managed')return info('Windows 策略正在管理代理，请保留现有设置。','independence');
        if(local?.pac===true||local?.autoDetect===true||local?.owner==='auto')return info('Windows 正在自动配置代理，不同网站的出口可能不同。','independence');
        if(local?.owner==='missing')return bad('系统代理指向的本机端口无人监听，请先核对原客户端。','recovery');
        if(s.lease==='unsupported')return warn('Windows 代理设置受限或暂时无法确认。','independence');
        if(trial.phase==='review'&&trial.active)return warn('试运行恢复条件有变化，请先核对原代理。','recovery');
        if(owned)return good(trial.active?'试运行中，系统代理指向星轨。':'系统代理和星轨的监听端口一致。');
        if(s.lease==='owned'&&owner)return bad('系统代理指向'+owner+'，与星轨的接管记录不符。','recovery');
        if(s.lease==='owned'&&local?.proxyOn===false)
          return warn('手动代理已关闭，与接管记录不符。请重新核对。','independence');
        if(s.lease==='external'){
          if(local?.owner==='orbit'&&local.systemPort===s.port&&local.listenerKnown&&local.listener)
            return info('系统代理指向星轨，但本次没有接管记录。','independence');
          return info(owner?'Windows 仍指向'+owner+'，星轨只统计自身流量。':'Windows 使用其他代理，归属需重新核实。','independence');
        }
        if(s.lease==='off')return info(vpn?'手动代理已关闭，请另看 TUN 状态。':'手动代理未开启，应用仍可单独设置代理。','independence');
        if(s.lease==='owned'&&local?.owner==='orbit'&&local.systemPort!==s.port)
          return warn('Windows 指向的端口与当前星轨端口不一致。','independence');
        return unknown('尚未同时确认接管记录、系统设置和监听进程。','independence');
      },
      listener(){
        if(s.runtimeMissing)return bad('本机运行组件缺失，请检查安装目录。','settings');
        if(!live)return info('内核未启动，尚无运行端口。','profiles');
        if(local?.listenerKnown===true&&local.listener===false)
          return bad('端口 '+s.port+' 未由当前星轨进程监听，请检查端口占用。',network);
        if(listenerIssue)return warn('网络恢复检查时端口未响应，请重新核对。','readiness');
        if(checked&&r.listener===false)return warn('本机端口未通过握手，请检查内核或重新检测。','readiness');
        if(local?.listenerKnown===true&&local.listener===true)
          return good('星轨正在监听 '+s.port+(checked&&r.listener===true?'，本机握手已通过。':'，仅确认本机监听。'));
        if(checked&&r.listener===true)return info('本机握手已通过，监听进程仍需核对。','independence');
        return unknown('缺少近期的本机监听记录，请重新检查。','independence');
      },
      legacy(){
        const prior=local&&port(local.previousPort)&&local.previousPort!==s.port&&(
          local.previousSource==='current'&&local.previousPort===local.systemPort||
          local.previousSource==='lease'&&s.lease==='owned'||
          local.previousSource==='observed'||
          local.previousSource==='vergeDefault'&&local.previousOwner==='verge'&&local.previousPort===7897);
        const fallback=!prior&&!conflict&&s.lease==='owned'&&checked&&port(r.previousPort)&&r.previousPort!==s.port;
        if(!prior&&!fallback)return unknown('没有可对比的本机端口，无法判断应用是否另设代理。','independence');
        const oldPort=prior?local.previousPort:r.previousPort,total=prior?local.previousCount:r.previousCount;
        if(prior&&local.previousOwner==='missing'&&local.previousSource==='lease'&&!s.localRetired)
          return warn('接管前的端口 '+oldPort+' 无人监听，请先确认原代理可用。','recovery');
        if(!size(total))return unknown('当前无法读取对照端口的 TCP 连接数。','independence');
        if(!total)return info('端口 '+oldPort+' 暂无本机 TCP 连接，未统计 UDP。');
        const compared=prior&&get(ownerNames,local.previousOwner)&&size(local.previousNew)&&size(local.previousKept)&&
          local.previousNew+local.previousKept===total&&count(local.comparedAt)&&local.comparedAt>0&&
          local.checkedAt>local.comparedAt&&local.checkedAt-local.comparedAt<routeWindow;
        const text='端口 '+oldPort+' 有 '+total+' 条本机 TCP 连接';
        if(compared&&local.previousNew>0)
          return (owned?warn:info)(text+'，新见 '+local.previousNew+' 条。可核对应用代理。','independence');
        if(compared)return info(text+'，两次对比未见新增。','independence');
        return info(text+'，再次检查可对比。','independence');
      },
      profile(){
        if(s.libraryClosed)return info('代理库尚未打开，未检查配置。','profiles','打开代理库');
        if(s.fault||p?.error)return bad('配置未能完整读取，请核对来源和格式。','profiles');
        if(!p)return !live&&Array.isArray(s.profiles)&&!profileList.length&&!s.runtimeMissing?
          info('尚未添加配置，可从 Clash Verge 预览导入。','verge'):unknown('没有已确认的当前配置。','profiles');
        if(s.changedProfile)return warn('配置已更新，当前内核仍在使用旧内容。','profiles');
        if(p.review)return warn('订阅更新需要复核，请查看内容变化。','profiles');
        if(!size(p.available)||!size(p.count)||p.available>p.count)return unknown('尚未获得节点兼容性统计。','profiles');
        if(!p.available)return bad('这份配置没有受支持的节点，请核对协议。','profiles');
        const note=p.available+' / '+p.count+' 个节点受支持';
        if(size(p.skipped)&&p.skipped>0)return warn(note+'，另跳过 '+p.skipped+' 个条目。','profiles');
        if(p.available<p.count)return warn(note+'，可在节点列表查看限制。','profiles');
        return good(note+'，实际连通性需单独检测。');
      },
      route(){
        if(!live)return info('启动内核后可查看实际分流方式。','profiles');
        if(s.pending||s.changedProfile||s.uncertain)return warn('当前配置与运行状态尚未对齐，请核对生效设置。','profiles');
        if(direct)return info('直连模式，星轨不通过代理节点转发。','connections');
        if(global)return info(s.balanced?'负载均衡可能为新连接分配不同出口。':'全局模式，已建立的连接可能沿用原线路。','connections');
        if(!rule)return unknown('尚未确认运行中的分流模式。','profiles');
        if(p?.routeInfo?.usable===false&&size(p.routeInfo.total)&&p.routeInfo.total>0)
          return warn(app?.useProvider===false?'订阅规则不完整，目前只使用本地规则。':'订阅规则不完整，请核对实际生效的分流设置。',
            canEdit?'network':'profiles',canEdit?'核对规则':'查看代理');
        const fallback=fallbackKind(s);
        if(fallback)return info('规则模式默认'+fallback+'。匹配到其他规则的请求仍按各自策略转发。','connections');
        if(typeof app?.useProvider!=='boolean')return unknown('正在按规则分流，规则来源待核对。','connections');
        return info((app.useProvider?'本地和订阅规则':'本地规则')+'分流，同一应用的连接可能使用不同出口。','connections');
      },
      network(){
        if(!live)return unknown('启动内核后可核对默认网络出口。','profiles');
        if(busy)return info((n.reason==='resume'?'唤醒后':n.reason==='network'?'网络变化后':'')+
          (n.phase==='waiting'?'正在等待默认出口稳定。':'正在复核本机端口和线路。'));
        if(paused)return info('电脑进入过睡眠，等待唤醒后的出口检查。','readiness');
        if(attention&&!guard){
          if(n.detail==='未能确认稳定的默认出口。请检查本地网络或稍后重试。')
            return warn('尚未确认默认出口稳定，请检查网卡和网关。','readiness');
          return warn('最近的网络恢复检查未通过，请核对端口和线路。','readiness');
        }
        const carrier=get(carriers,r.carrier);
        if(checked&&carrier)return info('IPv4 默认出口使用'+carrier+'，仅反映本机网卡。');
        if(n.phase==='paused')return info('自动复核暂停，可手动检查默认出口。','readiness');
        return unknown('尚无近期的 IPv4 默认出口记录。','readiness');
      },
      dns(){
        const name=get(dnsNames,app?.dns);
        if(!live)return info(name?'已保存'+name+'，内核尚未启动。':'内核未启动，暂未核对解析设置。',network);
        if(!name)return unknown('无法确认当前生效的 DNS 设置。',network);
        if(s.pending&&get(dnsNames,s.network?.dns)&&app.dns!==s.network.dns)
          return info('当前仍使用'+name+'，新保存的 DNS 设置尚未生效。','profiles');
        if(checked&&size(r.dnsCount)){
          if(r.dnsCount===0&&app.dns==='system')return warn('系统出口未列出 DNS 地址，请核对网卡配置。',network);
          return info('使用'+name+'，网卡列出 '+r.dnsCount+' 个地址。未验证解析。',network);
        }
        return info('使用'+name+'，暂未核实出口 DNS 地址。','readiness');
      },
      https(){
        if(!live)return unknown('内核未启动，尚未验证目标连通性。','profiles');
        if(direct)return info('直连模式不检查代理节点。');
        if(n.phase==='checking'||count(r.ruleTicket)&&r.ruleTicket>0||trial.phase==='checking')return info('正在验证 HTTPS 目标，请等候结果。');
        if(vpn||t.trialBusy)return info('隧道使用期间请查看 TUN 自检结果。','readiness');
        if(changing)return info('转发组件正在恢复，完成后请重新核对线路。','profiles');
        if(clean&&trial.active&&size(trial.failures)&&trial.failures>0&&fresh(trial.checkedAt,routeWindow))
          return warn('试运行中有 '+trial.failures+' 次连续检查未通过，请核对线路。','readiness');
        const scoped=clean&&!r.webExpired&&(rule&&r.webMode==='rule'&&r.ruleReady===true||global&&r.webMode==='global');
        const verified=scoped&&webProof(r,s.mode,s.lease)&&r.webAt>=linkChangedAt&&fresh(r.webAt,routeWindow);
        const retry=canCompare?'lineCheck':'readiness';
        if(w.available===true&&w.phase==='attention')
          return warn('部分转发组件或节点地址需核对，请查看代理页。','profiles');
        if(listenerIssue||checked&&r.listener===false||local?.listenerKnown===true&&local.listener===false)
          return unknown('本机端口状态异常，请先核对监听再验证线路。','readiness');
        const standby=clean&&guard;
        if(standby&&standby.tone!=='good')
          return action(standby.tone,standby.detail,standby.tone==='info'?'':rule?'connections':retry);
        if(scoped&&r.webFailedAt>=linkChangedAt&&fresh(r.webFailedAt,routeWindow)&&!superseded(s,standby))return warn(rule?'Cloudflare 目标未通过，请核对分流规则或稍后重试。':'当前线路未通过目标检查，请复核线路。',rule?'connections':retry);
        if(!standby&&clean&&global&&recentIssue&&n.detail==='当前线路未通过 HTTPS 检查。可重新检查或选择备用节点。'&&
          !(verified&&r.webAt>n.updatedAt))
          return warn('当前线路未通过 HTTPS 复核，可对比其他线路。',retry);
        if(!standby&&attention&&(!recentIssue||!verified||n.updatedAt>=r.webAt))
          return unknown('网络恢复尚未确认，请重新验证目标。','readiness');
        if(standby)return good(standby.detail,'connections');
        if(borrowed(s))return unknown('暂无当前备用线路的三站复核结果。可在自动恢复中重新检查。','connections');
        if(verified)
          return rule?info(ruleObservation,'connections'):good('当前线路通过了 Cloudflare 目标检查。');
        const previous=clean&&previousHttps(s,now);
        if(previous)return unknown(previous+'通过了 HTTPS 检查。结果已过期，可重新验证。','readiness');
        if(r.webExpired||r.webAt||r.webFailedAt)return unknown('网络、配置或检测时间已变化，请重新验证。','readiness');
        if(global&&!n.retry&&canCompare)return unknown('当前没有 HTTPS 结果，可先比较候选线路。','lineCheck');
        return unknown('尚未验证当前出口，可在接管检查中复核。','readiness');
      },
      udp(){
        if(!live)return unknown('内核未启动，暂无 UDP 检测结果。','profiles');
        if(u.running||t.trialBusy)return info('正在检测，请等候本次结果。');
        if(u.reason==='pending'||s.pending||s.uncertain)return info('先核对当前生效的配置，再进行 UDP 检测。','profiles');
        if(vpn||u.reason==='tun')return info('隧道使用期间不单独检测 UDP。','readiness');
        if(!global&&!rule&&!direct)return unknown('尚未确认分流方式，暂不判断 UDP 状态。','profiles');
        if(!global||u.reason==='global')return info('独立检测需要全局模式和固定节点。');
        if(u.reason==='lan')return info('局域网共享期间暂停独立检测。','profiles');
        if(u.reason==='dns')return info('独立检测需要启用加密 DNS。',network);
        if(u.reason==='fixed')return info('需选择支持 UDP 的固定节点。','routes');
        const ntp=get(targets,u.ntp),stun=get(targets,u.stun);
        if(!clean||u.expired||u.reason!=='ready'||u.generation!==n.generation||!fresh(u.checkedAt,routeWindow)||!ntp||!stun)
          return unknown(u.expired||u.checkedAt?'上次检测已失效，请重新检测。':'尚未检测 NTP 和 STUN 目标。','readiness');
        if(u.ntp==='cancelled'||u.stun==='cancelled')return unknown('检测已取消，无法确认两个目标。','readiness');
        if(u.ntp==='pass'&&u.stun==='pass')return good('NTP 和 STUN 两个目标均已通过。');
        return warn('NTP '+ntp+'，STUN '+stun+'。单项结果不代表所有 UDP。','readiness');
      },
      tun(){
        if(t.phase==='attention')return bad('尚未确认虚拟网卡和路由已恢复，请核对。','recovery');
        if(t.trialBusy)return info('双栈自检进行中，请等候回收结果。');
        if(t.phase==='starting')return info('正在启用虚拟网卡。');
        if(['closing','stopping'].includes(t.phase))return info('正在关闭虚拟网卡并核对路由。');
        if(t.active===false&&t.phase==='on'||t.active===true&&t.phase==='off')
          return unknown('虚拟网卡状态有变化，请重新检查。',check);
        if(vpn)return info('虚拟网卡已启用，具体转发能力需另行核对。',check);
        const z=t.trial;
        if(clean&&global&&t.trialCurrent===true&&z&&count(z.epoch)&&z.epoch===s.epoch&&
           count(z.requestId)&&z.requestId>0&&fresh(t.lastCheckedAt,routeWindow)){
          if(z.closed==='fail')return bad('未能确认测试网卡已关闭，请检查 TUN 状态。','recovery');
          if(z.proxy==='fail')return bad('自检前后的系统代理未核对一致，请确认归属。','recovery');
          if(z.routes==='fail'||z.dns==='fail')return bad('自检后路由或 DNS 与原设置不一致，请核对。','recovery');
          if(z.closed!=='pass')return warn('未收到测试网卡已关闭的确认。','recovery');
          if(z.stage==='declined')return info('已取消授权，本次未启用 TUN。','readiness');
          if(z.stage==='capture')return unknown('未能记录原网络状态，本次未启用 TUN。','readiness');
          if(z.stage==='preflight')return warn('线路未通过 HTTPS 预检，未接管路由。','readiness');
          if(z.stage==='authorization'||z.stage==='service')
            return warn('测试网卡未能启动，请检查授权或服务状态。','profiles');
          if(z.routes!=='pass'||z.dns!=='pass')return warn('网卡已关闭，路由与 DNS 恢复情况仍需核对。','recovery');
          if(z.ok===true&&(!z.proxy||z.proxy==='pass')&&['tcp4','tcp6','udp4','udp6','routes','dns','closed'].every(k=>z[k]==='pass'))
            return good('最近双栈自检通过，测试网卡已关闭。');
          return warn('最近双栈自检未完全通过，请查看各项结果。','readiness');
        }
        if(t.phase==='off'||t.active===false)return info(z?'当前已关闭，旧自检结果需复核。':'当前已关闭，使用普通系统代理无需开启。',live&&t.integrated?'readiness':'');
        return unknown('尚未收到虚拟网卡状态。',check);
      },
      rescue(){
        if(conflict||s.lease==='recoverable'||s.lease==='owned'&&local&&!owned)
          return unknown('先核对系统代理归属和恢复记录。','recovery');
        if(!live||s.lease!=='owned')return info('只在星轨接管系统代理期间适用。');
        if(trial.active===true)return info('试运行不启用崩溃恢复，正式接管后可核对。');
        if(moving||s.uncertain)return unknown('切换结束后请重新核对恢复状态。','profiles');
        if(s.proxyRescue==='armed')return good('本次已开启，异常退出后仍须核对归属才能恢复。');
        if(s.proxyRescue==='stopped')return warn('恢复助手已停止，请检查本次接管设置。','profiles');
        if(s.proxyRescue==='previous')return info('接管前已有代理，需先核对原代理的退出方式。','profiles');
        if(s.proxyRescue==='ready')return info('本次未开启，可按需在代理页单独授权。','profiles');
        return unknown('当前会话暂未确认崩溃恢复状态。','profiles');
      },
      login(){
        if(local?.login==='own')return good('登录启动项指向当前版本。');
        if(local?.login==='old')return warn('登录启动项仍指向旧版本，请核对启动路径。','settings');
        if(local?.login==='missing')return warn('登录启动项指向的程序已找不到。','settings');
        if(local?.login==='other')return warn('检测到其他启动配置，请核对后再更改。','settings');
        if(local?.login==='disabled')return info('Windows 已禁用此启动项。','settings');
        if(local?.login==='off')return info('未开启登录时自动启动。','settings');
        return unknown('尚未核实登录启动项。','independence');
      }
    };
    const result=[];
    for(const [group,titles] of Object.entries(groupNames)){
      for(const [id,title] of Object.entries(titles)){
        const fields=valid?rows[id]():unknown('请回到星轨主窗口后重新检查。');
        result.push({id,group,title,...fields});
      }
    }
    return result;
  }
  inspect.previousHttps=previousHttps;
  inspect.borrowed=borrowed;
  inspect.webProof=webProof;
  inspect.ruleObservation=ruleObservation;
  inspect.connection=connection;
  inspect.fallbackKind=fallbackKind;
  inspect.linkChanged=at=>{if(count(at))linkChangedAt=at};
  inspect.afterLink=at=>!linkChangedAt||count(at)&&at>=linkChangedAt;
  return inspect;
})();

// No user-controlled text may enter a copyable summary. All headings, labels
// and status phrases are fixed here. Even a diagnostic detail can contain a
// destination, listener port, error string or another application's name.
window.PrismHandoffSummary=(()=>{
  const descriptors=[
    ['proxy','Windows 系统代理'],['listener','星轨监听'],['legacy','原代理端口'],
    ['profile','配置兼容性'],['route','分流方式'],['network','网络出口'],
    ['dns','DNS 解析'],['https','HTTPS 检查'],['udp','UDP 通信'],
    ['tun','TUN 虚拟网卡'],['rescue','崩溃恢复'],['login','登录启动']
  ];
  const tones=new Map([['good','已核实'],['warn','需核对'],['bad','异常'],['info','请查看诊断'],['unknown','待验证']]);
  return function(state,rows,local,now){
    const s=state||{},list=Array.isArray(rows)?rows:[];
    const get=id=>{
      const match=list.filter(r=>r?.id===id);
      return match.length===1&&tones.has(match[0].tone)?match[0].tone:'unknown';
    };
    const recent=Number.isSafeInteger(local?.checkedAt)&&local.checkedAt>0&&Number.isSafeInteger(now)&&
      now>=local.checkedAt&&now-local.checkedAt<60000;
    const live=!!(recent&&!s.parallel&&!s.testing&&!s.readOnly&&!local.stale&&!local.desktopOnly&&
      local.running===s.running&&local.port===(s.running?s.port:0)&&local.lease===s.lease&&
      (local.epoch==null||local.epoch===s.epoch)&&!s.operation&&!s.uncertain&&!s.busy&&!s.runtimeMissing&&!s.fault);
    const manual=live&&local.managed===false&&local.pac===false&&local.autoDetect===false;
    const own=!!(manual&&s.running===true&&s.lease==='owned'&&local.proxyOn===true&&
      Number.isSafeInteger(s.port)&&s.port>0&&s.port<=65535&&local.systemPort===s.port&&
      local.owner==='orbit'&&local.listenerKnown===true&&local.listener===true&&get('proxy')==='good');
    const previous=!!(live&&Number.isInteger(local.previousPort)&&local.previousPort>0&&local.previousPort<=65535&&
      local.previousPort!==s.port&&((local.previousSource==='lease'&&s.lease==='owned')||
        (local.previousSource==='current'&&s.lease==='external'&&local.previousPort===local.systemPort))&&
      Number.isSafeInteger(local.previousCount)&&local.previousCount>=0);
    const other=manual&&s.lease==='external'&&local.proxyOn===true&&['verge','mihomo','other'].includes(local.owner);
    const off=manual&&s.lease==='off'&&local.proxyOn===false&&local.owner==='off';
    const trial=s.trial||{};
    const mode=new Map([['rule','规则分流'],['global','全局代理'],['direct','直连']]).get(s.mode);
    const caution=key=>['warn','bad'].includes(get(key));
    const guard=own&&window.PrismHealthModel?.standbyEvidence?.(s,now);
    const https=list.find(x=>x?.id==='https');
    const checkedSites=guard&&guard.tone===get('https')&&https?.detail===guard.detail;
    const ruleTarget=live&&s.mode==='rule'&&get('https')==='info'&&https?.detail===window.PrismDiagnostics.ruleObservation;
    const details=new Map();
    const issue=trial.phase==='review'||s.lease==='recoverable'||s.lease==='conflict'||trial.phase==='conflict';
    let conclusion='等待本机确认',reason='重新检查系统代理和星轨端口，再核对需要的应用。',tone='info';
    if(issue){
      conclusion='先核对恢复条件';reason='代理归属或恢复记录需要复核。请保留当前可用的客户端。';tone='warn';
    }else if(!live){
      reason='当前检查未完成、已过期或状态有变化。请刷新后再核对。';
    }else if(!s.running){
      conclusion='星轨内核未启动';reason='可先核对配置和受支持的线路，再启动本机内核。';
    }else if(caution('proxy')||caution('listener')){
      conclusion='请先核对本机代理';reason='监听或代理归属存在异常，请打开诊断查看原因。';tone='warn';
    }else if(other){
      conclusion='系统仍使用其他代理';reason='星轨还没有接管。保留原客户端，验证线路后可选择限时试运行。';
    }else if(!manual){
      conclusion='系统代理配置待核实';reason='请检查自动配置与设备策略。不同应用实际使用的设置可能不同。';
    }else if(off){
      conclusion='Windows 手动代理已关闭';reason='请单独核对应用内代理和 TUN。系统代理未指向星轨。';
    }else if(own){
      const testing=trial.active===true;
      conclusion=testing?'系统代理正在试运行':'系统代理已指向星轨';
      if(testing)reason='请验证平时使用的应用。试运行结束时将尝试恢复原代理。';
      else if(s.pending||s.changedProfile||caution('profile')||caution('route'))reason='运行配置仍需核对。请在代理页确认生效的规则和线路。';
      else if(previous&&local.previousCount>0)reason='原代理端口仍有本机 TCP 连接。请在独立运行检查中核对关联应用。';
      else if(s.tun?.active)reason='TUN 需单独检查。请核对依赖虚拟网卡的应用。';
      else if(s.mode==='direct')reason='直连模式未使用代理线路，请按实际用途验证。';
      else if(checkedSites)reason=guard.tone==='good'?'受检线路的三个测试目标可达，其他应用需分别核对。':
        guard.tone==='info'?'线路复核中，请稍后查看。':'线路复核未完全通过，请查看网络健康。';
      else if(ruleTarget||s.mode==='rule'&&get('https')==='good')reason='检测目标可达，规则可能选择直连。请分别核对常用应用的实际出口。';
      else if(get('https')!=='good')reason='当前线路尚无可用的 HTTPS 验证结果。可打开接管检查单独验证。';
      else reason='检测目标可达。应用内代理、UDP 与虚拟网卡仍需按需核对。';
      tone=testing?'info':caution('https')?'warn':get('https')==='good'&&(s.mode!=='rule'||checkedSites)?'good':'info';
    }
    if(own)details.set('proxy',trial.active?'试运行中':'指向星轨');
    else if(off)details.set('proxy','手动代理已关闭');
    else if(other)details.set('proxy','使用其他代理');
    else if(!caution('proxy'))details.set('proxy','待核实');
    if(!live)details.set('listener','待核实');
    else if(!s.running)details.set('listener','未启动');
    if(!caution('legacy'))details.set('legacy',previous?(local.previousCount>0?'仍有本机 TCP 连接':'未见本机 TCP 连接'):'没有可核实的对照');
    if(!caution('route'))details.set('route',live&&s.running&&['rule','global','direct'].includes(s.mode)&&!s.pending&&!s.changedProfile?mode:'待核实');
    if(checkedSites)details.set('https',guard.text);
    else if(get('https')==='good')details.set('https',!live?'待核实':s.mode==='rule'?'目标可达，可能直连':'目标可达');
    if(get('dns')==='info')details.set('dns','本次未实测');
    if(get('network')==='info')details.set('network',s.networkRecovery?.phase==='checking'?'复核中':'仅本机信息');
    if(get('udp')==='info')details.set('udp',s.udpCheck?.running?'检测中':s.mode!=='global'?'需全局固定线路':'未完成实测');
    if(get('rescue')==='info')details.set('rescue',!own?'当前不适用':trial.active?'试运行期间停用':'未开启');
    if(get('https')==='info'&&!checkedSites)details.set('https',ruleTarget?'目标可达，可能直连':s.mode==='direct'?'直连模式':s.tun?.active?'请核对 TUN':'待完成');
    if(get('profile')==='info'&&s.libraryClosed)details.set('profile','未打开代理库');
    if(get('login')==='info'&&live)details.set('login',local.login==='disabled'?'已禁用':'未开启');
    if(get('tun')==='info'&&s.tun?.phase==='off'&&!s.tun.active)details.set('tun','未启用');
    if(get('tun')==='info'&&s.tun?.active)details.set('tun','已启用，需另行检查');
    if(get('login')==='good')details.set('login',live?'当前版本':'待核实');
    const items=descriptors.map(([id,title])=>{
      const style=get(id);
      const text=!live&&style==='good'?'待核实':details.get(id)||tones.get(style);
      return {id,title,text,tone:style};
    });
    const text=['星轨 7.8.31 · 诊断摘要',conclusion,reason,'',...items.map(x=>x.title+'　'+x.text),'',
      '仅反映检查时的状态，未验证所有应用的实际出口。'].join('\n');
    return {title:conclusion,reason,items,tone,text,live};
  };
})();
