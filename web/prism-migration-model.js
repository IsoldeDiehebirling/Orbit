'use strict';
// A read-only checklist, not a grant. A trial or restore always requires the
// native controller to revalidate the current state and obtain confirmation.
// Never echo profile names, bridge messages, endpoint addresses or tokens.
(function(global){
  const titles={profile:'订阅与兼容性',route:'主线与分流',trial:'接管与试运行',independence:'独立运行',rollback:'保留与回退'};
  const labels={verge:'预览导入',library:'打开代理库',subs:'管理订阅',profiles:'查看配置',routes:'查看线路',
    transfer:'接管与迁移',health:'网络健康',recovery:'网络恢复',independence:'独立检查',readiness:'接管检查',
    network:'网络设置',settings:'查看设置',refresh:'重新检查'};
  const row=(tone,text,detail,action='')=>({tone,text,detail,action,label:labels[action]||''});
  const good=(...x)=>row('good',...x),info=(...x)=>row('info',...x),warn=(...x)=>row('warn',...x),
    bad=(...x)=>row('bad',...x),unknown=(...x)=>row('unknown',...x);
  const size=n=>Number.isSafeInteger(n)&&n>=0&&n<=2147483647;
  const port=n=>size(n)&&n>0&&n<=65535;
  const ticket=v=>typeof v==='string'&&/^[a-f0-9]{32}$/i.test(v);
  const foreign=v=>['verge','mihomo','other'].includes(v);
  const ownerName=v=>v==='verge'?'Clash Verge':v==='mihomo'?'Mihomo':'原代理';
  const named=v=>typeof v==='string'&&v.trim().length>0;
  const problem=r=>r.tone==='bad'||r.tone==='warn';
  function migration(input){
    const {state,local:q,now,rows,trialReady}=input||{},s=state||{};
    const active=s.running===true,valid=typeof s.running==='boolean'&&!s.testing&&!s.parallel&&!s.readOnly;
    const profiles=Array.isArray(s.profiles)?s.profiles.filter(p=>p&&named(p.id)):[];
    const id=active?s.profileId:s.preferred;
    const p=profiles.find(p=>p.id===id)||(!active&&profiles.length===1?profiles[0]:null);
    const t=s.trial||{},n=s.networkRecovery||{},v=s.tun||{};
    const tunnel=!!(v.active||v.trialBusy||['on','starting','closing','stopping','attention'].includes(v.phase));
    const liveTrial=t.active===true||['checking','active','review'].includes(t.phase);
    const conflict=['conflict','recoverable'].includes(s.lease)||t.phase==='conflict';
    const changing=s.busy||s.operation||n.phase==='waiting'||n.phase==='checking'||n.phase==='paused'&&n.reason==='suspend';
    const fresh=at=>Number.isSafeInteger(at)&&at>0&&Number.isSafeInteger(now)&&at<=now&&now-at<60000&&
      (!active||!s.startedAt||at>=s.startedAt);
    const f=valid&&q&&fresh(q.checkedAt)&&!q.desktopOnly&&!q.stale&&q.running===active&&q.tun===tunnel&&
      (q.epoch==null||q.epoch===s.epoch)&&q.port===(active?s.port:0)&&(!active||port(s.port))&&
      !changing&&!s.uncertain&&q.lease===s.lease?q:null;
    const manual=f&&f.managed===false&&f.autoDetect===false&&f.pac===false;
    const listening=active&&f?.listenerKnown===true&&f.listener===true;
    const owned=manual&&listening&&f.proxyOn===true&&f.owner==='orbit'&&s.lease==='owned'&&f.systemPort===s.port;
    const prior=f&&port(f.previousPort)&&f.previousPort!==s.port&&(
      f.previousSource==='lease'&&owned||f.previousSource==='observed'&&foreign(f.previousOwner)||
      f.previousSource==='vergeDefault'&&f.previousPort===7897&&f.previousOwner==='verge'||
      f.previousSource==='current'&&s.lease==='external'&&f.previousPort===f.systemPort&&f.previousOwner===f.owner);
    const originMissing=prior&&f.previousSource==='lease'&&f.previousOwner==='missing'&&!s.localRetired;
    const counts=prior&&foreign(f.previousOwner)&&size(f.previousCount);
    const upstream=active&&prior&&foreign(f.previousOwner)&&size(f.upstreamCount)&&f.upstreamCount>0;
    const dnsRisk=f&&['loopback','benchmark'].includes(f.dnsPath);
    const comparison=counts&&size(f.previousNew)&&size(f.previousKept)&&f.previousNew+f.previousKept===f.previousCount&&
      Number.isSafeInteger(f.comparedAt)&&f.comparedAt>0&&f.comparedAt<f.checkedAt&&f.checkedAt-f.comparedAt<600000;
    const risks=new Set();
    if(Array.isArray(rows))for(const r of rows)if(r&&problem(r))risks.add(r.id);
    const review=s.proxyReview;
    const external=manual&&s.lease==='external'&&f.proxyOn===true&&foreign(f.owner)&&port(f.systemPort)&&f.systemPort!==s.port;
    const off=manual&&s.lease==='off'&&f.owner==='off'&&f.proxyOn===false&&f.systemPort===0;
    const priorKnown=external&&review?.local===true&&review.port===f.systemPort&&review.ready===true;
    const mismatch=!!(s.pending||s.uncertain||s.changedProfile);
    const unavailable=()=>unknown('待核对','请在星轨主窗口打开迁移助手。');
    const refresh=()=>unknown('待检查','需要与当前会话一致的本机检查结果，请重新检查。','refresh');
    const reviewTrial=()=>warn('恢复待复核','原代理或恢复条件发生变化。核实后再决定是否重试恢复或保留星轨。','transfer');
    // Navigation only. An observed port (even a running Verge listener) is
    // never evidence that a previous proxy is part of the current lease.
    function shortcut(){
      if(!valid||!manual||!size(s.epoch)||s.private||s.fault||s.runtimeMissing||s.libraryClosed||upstream||owned&&dnsRisk||
         s.engine!=='native'||tunnel||changing||mismatch||conflict||t.active!==false||liveTrial||
         !['idle','kept','restored','failed'].includes(t.phase)||s.localRetired||!p||p.error||p.review)return null;
      if(off&&!['current','lease'].includes(f.previousSource)&&['rule','global'].includes(s.mode)&&
         size(p.available)&&p.available>0&&size(p.count)&&p.count>=p.available&&
         !risks.has('proxy')&&!risks.has('network')&&!risks.has('listener')&&!risks.has('https')&&
         (!active||listening&&named(s.selected)&&review?.ready===true&&review.local===false&&review.port===0&&ticket(s.takeoverKey))){
        return {action:'migrationConnect',label:'连接',title:'用星轨连接',
          detail:'无需先开启 Clash Verge。'+(active?'内核已启动，':'星轨会先启动内核，')+'确认后才会开启 Windows 系统代理。'};
      }
      if(owned&&prior&&f.previousSource==='lease'&&(foreign(f.previousOwner)||originMissing)&&
         ['idle','kept'].includes(t.phase)&&ticket(s.localExitTicket)&&s.proxyRescue!=='stopped'){
        return {action:'migrationRetire',label:'退出时停用旧代理',title:originMissing?'原代理端口未监听':'星轨已接管',
          detail:(originMissing?'需要回退时，请先启动原代理。':'断开或退出时会尝试恢复原代理。')+'不再使用它时，可改为关闭手动代理，仅本次有效。'};
      }
      return null;
    }
    function profile(){
      if(s.libraryClosed)return info('代理库未打开','先打开本机代理库，再核对已有订阅，避免重复导入。','library');
      if(s.fault||p?.error)return bad('读取异常','配置读取失败，请先核对本机配置和订阅来源。','profiles');
      if(!profiles.length&&Array.isArray(s.profiles)&&s.profiles.length===0&&!active)
        return info('待导入','预览 Clash Verge 的本机缓存，核对选线、策略组与规则后再保存。','verge');
      if(!p)return unknown('待选择','请选择要核对的配置。已有配置无需重复导入。','subs');
      if(s.changedProfile||p.review)return warn('更新待核对','请先核对订阅更新与当前实际应用的版本。','profiles');
      if(!size(p.available)||!size(p.count)||p.available>p.count)return unknown('待核对','暂时无法确认当前配置的兼容节点数量。','profiles');
      if(!p.available)return bad('无可用节点','当前配置没有支持的节点。请核对协议或选择其他订阅。','subs');
      const tally=p.available+' / '+p.count+' 个节点受支持';
      const extra=size(p.skipped)&&p.skipped>0?'，另跳过 '+p.skipped+' 项':'';
      const summary=tally+extra+(size(p.groupCount)&&p.groupCount>0?'，含 '+p.groupCount+' 个策略组':'');
      if(extra||p.available<p.count||risks.has('profile'))return warn('部分兼容',summary+'。请核对常用线路和策略组。','profiles');
      return good('已有配置',summary+'。原客户端的脚本和设置仍需分别核对。','subs');
    }
    function route(){
      if(s.runtimeMissing)return bad('组件缺失','运行组件不完整，请先核对本机安装。','settings');
      if(!active)return info('未启动',quick?.action==='migrationConnect'?'可以先核对配置和线路。取消接管时，系统代理保持关闭，已启动的星轨内核会继续运行。':'核对配置和主线路后启动内核，系统代理仍需单独确认。','profiles');
      if(mismatch)return warn('待应用','当前配置或出口尚未确认，请先核对生效设置。','profiles');
      if(s.mode==='direct')return warn('直连模式','回到概览选择规则或全局模式，再测试代理线路。','routes');
      if(!['global','rule'].includes(s.mode)||!named(s.selected))return unknown('待选线','请确认运行模式和当前主线路。','routes');
      if(risks.has('https'))return warn('线路待复核','近期目标检查未通过。请核对当前出口和实际分流。','health');
      const rule=s.mode==='rule',rules=p?.routeInfo;
      if(rule&&(risks.has('route')||rules?.usable===false&&rules.total>0||size(rules?.skipped)&&rules.skipped>0))
        return warn('规则有差异','部分订阅规则无法按原配置应用，请核对本地规则与订阅规则的生效范围。','network');
      if(rule&&typeof s.applied?.useProvider!=='boolean')return unknown('规则待确认','当前为规则模式，尚未确认生效的规则来源。','network');
      if(rule&&s.applied.useProvider===false&&size(rules?.total)&&rules.total>0)
        return info('仅本地规则','订阅含分流规则，本次仅应用本地规则。请核对分流差异。','network');
      if(s.balanced||s.automatic||s.ruleDynamic)return info('动态出口','策略组可能自动选线，无法保证与原客户端使用同一出口。','profiles');
      if(rule&&s.defaultTarget==='DIRECT')return info('默认直连','未匹配规则的流量将直连。请确认符合预期。','network');
      return good(rule?'规则模式':'全局模式',rule?(s.applied.useProvider?'本地和订阅规则共同生效。':'当前使用本地分流规则。')+
        '检查请求可能直连，建议核对常用应用。':'已选择全局线路。具体连通性还需单独检查。','routes');
    }
    function trial(){
      if(conflict)return warn('接管待处理','代理设置与记录不一致或存在待恢复记录，请先核对原设置。','recovery');
      if(t.phase==='review')return reviewTrial();
      if(t.phase==='starting'||s.operation==='trialStart')return info('正在准备','正在核对可用线路与恢复条件，可在接管页查看进度。','transfer');
      if(liveTrial){
        if(t.failures>0)return warn('试运行待复核','近期试运行检查未通过，请关注复核和回退状态。','transfer');
        if(!owned)return unknown('试运行待核实','试运行记录仍在，需再核对系统代理和监听进程。','transfer');
        return info(t.phase==='checking'?'正在复核':'试运行中','请保留原代理并使用常用应用。结束时会尝试恢复，或经确认转为正式使用。','transfer');
      }
      if(tunnel)return warn('TUN 待核对','先核对虚拟网卡及其路由，避免同时切换系统代理。','recovery');
      if(!active)return info('等待内核','启动内核后再检查监听端口与接管条件。','profiles');
      if(changing)return info('等待稳定','当前操作或网络切换尚未结束，稍后重新检查。','health');
      if(mismatch)return warn('配置变化','请核对线路与生效配置，再重新检查。','profiles');
      if(!f)return refresh();
      if(!manual||s.lease==='unsupported')return warn('系统设置受限','存在策略管理、自动配置或未确认的代理设置。请保留当前设置。','independence');
      if(f.owner==='missing')return bad('原端口未监听','请先检查原代理程序和系统端口，避免回退后断网。','recovery');
      if(!listening||risks.has('listener'))return warn('监听待核对','星轨监听或本机握手未通过核验，请先排查端口。','health');
      if(owned)return good('星轨已接管','已确认系统代理和星轨端口一致。请继续检查常用应用的实际出口。','independence');
      if(s.lease==='owned'||risks.has('proxy'))return warn('归属待核对','代理归属与接管记录尚未核实，请先检查本机设置。','independence');
      if(!off&&!external)return warn('原代理待核对','暂时无法确认原代理和回退端口。请保留原客户端。','independence');
      if(external&&!priorKnown)return warn('原代理待核对','尚未核实当前端口的原监听进程，接管前请检查原代理。','health');
      if(quick?.action==='migrationConnect')return info('等待确认','点「连接」并确认后，星轨会按当前模式检查线路。无需先试运行。'+
        (trialReady===true&&t.canStart===true?'也可以选择试运行，到期尝试恢复原设置。':'如果希望定时恢复原设置，可查看试运行条件。'),'transfer');
      if(s.standby?.enabled||s.lanShare?.enabled)return warn('功能占用','试运行前请先停止备用线路守护或局域网共享。','profiles');
      if(!['rule','global'].includes(s.mode)||!p||p.error||p.review||!size(p.available)||!p.available||!size(p.count)||p.available>p.count||s.fault||s.libraryClosed||
        s.runtimeMissing||s.engine!=='native'||!named(s.selected)||risks.has('network')||risks.has('https'))
        return unknown('待检查','请确认配置、主线路和本机出口后再试运行。','health');
      if(trialReady!==true||t.canStart!==true)return unknown('条件待确认','请在接管页查看尚未满足的试运行条件。','transfer');
      const context=external?'当前由 '+ownerName(f.owner)+' 管理。':'当前系统代理已关闭。';
      return info('可选试运行',context+'可先试用 10 分钟，确认后才切换，到期尝试恢复。','transfer');
    }
    function independence(){
      if(!f)return active?refresh():info('等待内核','尚未核对应用连接与登录启动项。','independence');
      const login={own:'登录启动指向本版',old:'登录启动仍指向旧版',off:'登录启动未开启',
        disabled:'登录启动已禁用',missing:'登录启动目标缺失',other:'登录启动项需核对'};
      const note=(Object.hasOwn(login,f.login)?login[f.login]:'登录启动状态未知')+'。';
      const staleLogin=['old','other','missing'].includes(f.login);
      if(upstream)return warn('仍在访问原端口','星轨或其转发组件与对照端口有 '+f.upstreamCount+' 条 TCP 连接。请保留原客户端，核对线路后再检查。','independence');
      if(dnsRisk)return warn('系统 DNS 待核对',f.dnsPath==='loopback'?'系统 DNS 指向本机。退出原客户端前，请先核对由哪个程序提供域名解析。':'系统 DNS 使用可能与虚拟网络有关的地址。请先核对解析来源，再决定是否退出原客户端。','independence');
      if(!owned)return row(staleLogin?'warn':'info',staleLogin?'启动项待核对':'尚待验证',note+'星轨接管后，再对比常用应用是否仍访问原端口。',staleLogin?'settings':'independence');
      if(originMissing)return warn('原端口未监听',note+'需要回退时，请先核实原代理是否可用。','recovery');
      if(counts&&f.previousCount>0){
        const traffic=comparison?(f.previousNew?'其中新见 '+f.previousNew+' 条，请检查应用代理。':'与上次对比未见新增。'):'请再检查一次以区分新旧连接。';
        return row(staleLogin||comparison&&f.previousNew?'warn':'info',comparison&&f.previousNew?'仍有新连接':'仍有连接',note+'对照端口有 '+f.previousCount+' 条本机 TCP 连接。'+traffic,'independence');
      }
      if(staleLogin)return warn('启动项待核对',note+'请检查登录启动设置，避免使用旧版入口。','settings');
      if(!counts)return unknown('缺少对照',note+'没有可核实的旧端口连接数。请核对常用应用的独立代理设置。','independence');
      if(!comparison)return info('待再次对比',note+'对照端口暂未发现本机 TCP 连接。打开常用应用后再次检查。','refresh');
      if(!['own','off','disabled'].includes(f.login))return unknown('启动项待确认','两次对比未见新连接。登录启动状态尚未核实。','independence');
      return good('未见新增',note+'对照端口两次对比未见新增，仅覆盖本机可识别的 TCP 连接。','independence');
    }
    function rollback(){
      if(conflict)return warn('先核对记录','打开网络恢复核对设置与备份。不会自动覆盖其他程序的修改。','recovery');
      if(t.phase==='review')return reviewTrial();
      if(originMissing)return bad('原端口未监听',quick?.action==='migrationRetire'?'若不再使用原代理，点「退出时停用旧代理」并确认，可保持当前连接。需要回退时，请先启动并核对原代理。':'请先启动并核对原代理，直接恢复原端口可能导致断网。','recovery');
      if(liveTrial)return info('保留原代理','到期会尝试恢复。可提前结束，或核对常用应用后再确认转为正式使用。','transfer');
      if(owned){
        if(s.localRetired)return info('停用旧代理','已选择结束接管时关闭手动代理。需要旧代理时，先检查原客户端。','recovery');
        if(s.proxyRescue==='stopped')return warn('恢复助手停止','请先检查恢复助手状态并核对原代理。','profiles');
        return info('保留回退路径',quick?.action==='migrationRetire'?'保留默认设置即可在断开或退出时尝试恢复原代理。若选择「退出时停用旧代理」，当前连接保持不变，结束接管时关闭手动代理并保留地址和例外列表。':'正常停止或退出时会尝试恢复原设置。请先确认原代理仍可用。','recovery');
      }
      if(s.lease==='owned')return unknown('记录待确认','需核对星轨接管记录及本机实际归属。','independence');
      if(t.phase==='restored'&&(external||off))return info('已结束试运行','已收到恢复结果。请确认原设置和常用应用可用。','independence');
      if(t.phase==='failed')return warn('试运行未完成','请核对接管记录和当前系统代理，保留原设置。','health');
      return info('保留原设置','迁移期间保留原配置与客户端。导入不会自动接管系统代理。','recovery');
    }
    const quick=shortcut();
    const checks={profile,route,trial,independence,rollback};
    const steps=Object.entries(titles).map(([id,title])=>({id,title,...(valid?checks[id]():unavailable())}));
    const [config,line,handoff,independent,back]=steps;
    const next=()=>{
      if(!valid)return config;
      if(conflict||t.phase==='review'||originMissing)return back;
      if(liveTrial||t.phase==='starting'||s.operation==='trialStart'||tunnel)return handoff;
      if(s.runtimeMissing)return line;
      if(!p||s.libraryClosed||s.fault||p.error||!p.available||config.tone==='unknown'||p.review||s.changedProfile)return config;
      if(upstream||owned&&dnsRisk)return independent;
      if(!active||problem(line)||line.tone==='unknown')return line;
      if(!owned||problem(handoff))return handoff;
      if(problem(back))return back;
      if(independent.tone!=='good')return independent;
      if(problem(config))return config;
      return back;
    };
    const focus=next();
    return {steps,shortcut:quick,confirmed:steps.filter(v=>v.tone==='good').length,issues:steps.filter(problem).length,
      focus:focus.id,title:focus.text,detail:focus.detail,tone:focus.tone,action:focus.action,label:focus.label};
  }
  if(typeof module!=='undefined'&&module.exports)module.exports=migration;
  else global.PrismMigrationModel=migration;
})(globalThis);
