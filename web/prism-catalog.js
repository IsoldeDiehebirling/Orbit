'use strict';
// Read local profile labels through the existing bridge. Never open the library,
// fetch a subscription, probe a node or change the running profile here.
window.PrismCatalog = function PrismCatalog({client,notify,changed}) {
  const entries=new Map(), requests=new Set();
  let enabled=false, pending=null, nextKey=0, startChoice=null, answeredLegacy=0, confirmation=null;

  function accessible(s) {
    return !!s && Number.isSafeInteger(s.epoch) && s.epoch>=0 && Array.isArray(s.profiles) &&
      !s.parallel && !s.libraryClosed && !s.runtimeMissing && !s.fault;
  }
  const ready=p=>p?.id && !p.error && p.count!==0;
  const running=(s,p)=>!!s.running && s.profileId===p.id;
  const selection=(s,p)=>(running(s,p)?s.selected:p.selected)||'';
  const version=(s,p)=>JSON.stringify([s.epoch,!!s.running,s.profileId,p.revision,p.updated,p.count,
    running(s,p)&&!!s.changedProfile]);
  const legacy=()=>client.page==='profiles'||(!!client.nodeRequest && client.nodeRequest!==answeredLegacy);
  function current(s,p) {
    const entry=entries.get(p.id);
    return entry && ready(p) && entry.version===version(s,p) ? entry : null;
  }

  // StandaloneController has one latestNodeRead for the entire window. Let
  // OrbitClient's own nodeRequest win, including reads started by rule dialogs.
  function retire() {
    if(!pending)return;
    clearTimeout(pending.timer);
    pending=null;
  }
  function confirmStamp(s,p) {
    return JSON.stringify([version(s,p),selection(s,p),s.mode,s.applied?.useProvider]);
  }
  function checkConfirmation(s) {
    const job=confirmation;
    if(!job)return;
    // Only dismiss our own unsent prompt. An update can replace nodes while
    // keeping the same epoch, profile id and even the previous node name.
    if(!client.dialog?.open || client.callback!==job.callback || client.inFlight) {
      confirmation=null;return;
    }
    const p=accessible(s)&&s.profiles.find(p=>p.id===job.id);
    if(ready(p) && !s.uncertain && !s.readOnly && confirmStamp(s,p)===job.stamp)return;
    confirmation=null;
    client.close();
    notify('配置或运行状态已变化，请重新选择线路。','warn');
  }
  function sync(on) {
    const resume=!!on&&!enabled, s=client.state;
    enabled=!!on;
    checkConfirmation(s);
    if(!accessible(s)) {
      retire();entries.clear();startChoice=null;return;
    }
    if(startChoice && (s.running || startChoice.epoch!==s.epoch))startChoice=null;
    const keep=new Set();
    for(const p of s.profiles) {
      if(!ready(p))continue;
      keep.add(p.id);
      const entry=current(s,p);
      if(!entry || (resume && entry.failed))
        entries.set(p.id,{id:p.id,version:version(s,p),nodes:null});
    }
    for(const id of entries.keys())if(!keep.has(id))entries.delete(id);
    if(pending && (entries.get(pending.entry.id)!==pending.entry || !enabled || legacy()))retire();
    pump();
  }
  function pump() {
    const s=client.state;
    if(!enabled || pending || !accessible(s) || legacy() || s.busy)return;
    // Prioritize the active profile (or the startup choice), preserving the
    // original subscription order in rows regardless of reply order.
    const first=s.running?s.profileId:client.id;
    const target=p=>current(s,p)?.nodes===null;
    const p=s.profiles.find(p=>p.id===first && target(p))||s.profiles.find(target);
    if(!p)return;
    const entry=entries.get(p.id), requestId=++client.serial;
    // Some superseded reads never reply. Retain a bounded history to consume
    // late replies without ever touching the legacy list or its request id.
    requests.add(requestId);
    if(requests.size>64)requests.delete(requests.values().next().value);
    const job=pending={entry,requestId};
    job.timer=setTimeout(()=>finish(job,null),15000);
    client.send('nodes',{id:p.id,requestId});
  }
  function finish(job,m) {
    if(job!==pending)return;
    retire();
    const s=client.state, entry=job.entry;
    const p=accessible(s)&&s.profiles.find(item=>item.id===entry.id);
    if(p && current(s,p)===entry && !legacy()) {
      if(!m || m.error || !Array.isArray(m.nodes)) {
        entry.nodes=[];entry.failed=true;
        notify('暂时无法读取「'+p.name+'」的线路。重新打开线路列表可重试。','warn');
      } else {
        // Only retain public labels. A key expires along with this revision.
        entry.nodes=m.nodes.filter(n=>typeof n?.name==='string'&&n.name).map(n=>({
          key:'line-'+(++nextKey).toString(36),name:n.name,code:n.code||'',protocol:n.protocol||'',
          transport:['REALITY','WebSocket','HTTPUpgrade','gRPC','HTTP/2','HTTP','Vision'].includes(n.transport)?n.transport:'',
          available:n.available!==false,reason:n.reason||''
        }));
      }
    }
    pump();
    if(enabled)changed();
  }
  function receive(m) {
    if(m?.type==='clientNodes') {
      if(requests.has(m.requestId)) {
        if(pending?.requestId===m.requestId && pending.entry.id!==m.id)return true;
        requests.delete(m.requestId);
        if(pending?.requestId===m.requestId)finish(pending,m);
        return true;
      }
      if(m.requestId && m.requestId===client.nodeRequest) {
        retire();
        // The legacy client clears its request after this hook, except if its
        // profile was removed in the meantime. Neither case needs a new wait.
        answeredLegacy=m.requestId;
        queueMicrotask(()=>{if(enabled){sync(true);changed()}});
      }
    } else if(m?.type==='clientResult' && m.action==='pick' && startChoice &&
              m.id===startChoice.id && m.requestId===startChoice.requestId) {
      const job=startChoice, s=client.state;
      startChoice=null;
      // Native state precedes clientResult. Changing the startup focus before
      // success could launch another subscription after a failed selection.
      if(m.ok && accessible(s) && !s.running && s.epoch===job.epoch && client.id===job.from &&
         s.profiles.some(p=>p.id===job.id && p.selected===job.node && ready(p)) && !legacy())
        focusProfile(job.id);
    } else if(m?.type==='nodeTest' || (m?.type==='clientResult' && m.action==='pin')) {
      // Keep the original client responsible for validation, messages and jobs.
      queueMicrotask(()=>{if(enabled)changed()});
    }
    return false;
  }
  function rows() {
    const s=client.state, result=[];
    if(!accessible(s))return result;
    const now=Date.now(), site=window.document?.getElementById('testSite')?.value||'cloudflare';
    // A provider's fallback can be a different group, DIRECT, or a dynamic
    // selector with no observable leaf. Never invent a leaf in those cases.
    const outlet=s.mode==='rule' && s.defaultTarget ? s.defaultPath?.at(-1)||s.defaultTarget :
      s.route?.[0]===s.selected?s.route?.at(-1):s.selected;
    for(const p of s.profiles) {
      const nodes=current(s,p)?.nodes;
      if(!nodes?.length)continue;
      const live=running(s,p), picked=selection(s,p), pins=p.pins||[];
      // siteReading builds a profile/site/name key. With no observations
      // the lookup can only miss. Check afresh for each projection so the
      // first probe, expiry, and site changes remain immediately visible.
      const measured=live&&client.observedAt?.size!==0;
      for(const n of nodes) {
        const sample=measured&&n.available&&client.siteReading?.(n.name,site);
        const ms=sample && Number.isSafeInteger(sample.delay) && sample.delay>0 && sample.delay<=65535 &&
          sample.at<=now && now-sample.at<600000 ? sample.delay : null;
        result.push({...n,id:p.id,source:p.name,revision:p.revision,ms,
          selected:picked===n.name,active:live&&!s.uncertain&&s.mode!=='direct'&&outlet===n.name,
          pinned:pins.includes(n.name)});
      }
    }
    return result;
  }
  function loading() {
    const s=client.state;
    return enabled && accessible(s) && client.page!=='profiles' &&
      s.profiles.some(p=>current(s,p)?.nodes===null);
  }

  function warn(message) {notify(message,'warn');return 'blocked'}
  function find(key) {
    const s=client.state;
    if(!enabled || !accessible(s) || s.readOnly || client.page==='profiles')
      return warn('当前无法修改线路，请在已打开配置库的主窗口操作。');
    if(s.busy || s.uncertain || client.inFlight || client.pinJob || startChoice || legacy() ||
       client.dialog?.open || window.document?.querySelector('dialog[open]'))
      return warn(s.uncertain?'当前出口尚未确认，请先检查内核运行状态。':'请等待当前操作完成后重试。');
    for(const p of s.profiles) {
      const n=current(s,p)?.nodes?.find(n=>n.key===key);
      if(n)return {s,p,n};
    }
    return warn('线路列表已变化，请重新选择。');
  }
  function focusProfile(id) {
    if(client.id!==id) {
      client.id=id;
      client.draw();
      changed();
    }
  }
  function choose(key) {
    const item=find(key);
    if(item==='blocked')return item;
    const {s,p,n}=item;
    if(!n.available)return warn(n.reason||'当前引擎暂不支持这条线路。');
    const live=running(s,p), previous=selection(s,p);
    const apply='如需启用，请在代理页选择「'+p.name+'」，再确认切换配置。';
    if(previous===n.name) {
      if(!s.running)focusProfile(p.id);
      notify(live&&s.mode==='rule'&&s.defaultTarget?'这条线路已选定。命中订阅策略的连接仍按策略分流。':
        live&&s.mode!=='direct'?'已选用这条线路。':
        '「'+p.name+'」已预选此线路。'+(s.running&&!live?apply:live?'当前仍为直连。':'启动内核后生效。'),'');
      return 'same';
    }
    const request={node:n.name,id:p.id,previous};
    if(live && s.mode!=='direct') {
      const body=s.mode==='rule'&&s.applied?.useProvider?
        '将默认出口设为“'+n.name+'”。订阅规则指定的策略组和节点继续按原选择转发。要更改这部分流量，请在策略组中选线。':
        (s.mode==='rule'?'命中默认代理的连接':'新建的代理连接')+'将使用“'+n.name+'”。已建立的连接可能继续使用原线路。';
      client.ask('切换到这条线路？',body,'确认切换','pick',request);
    } else if(s.running && !live) {
      client.ask('为「'+p.name+'」预选线路？','仅保存“'+n.name+'”为启动线路，当前运行的配置保持不变。\n\n'+apply,
        '确认预选','pick',request);
    } else {
      if(!s.running && client.id!==p.id) {
        request.requestId=++client.serial;
        startChoice={...request,from:client.id,epoch:s.epoch};
      }
      client.send('pick',request);
      return 'action';
    }
    confirmation={id:p.id,callback:client.callback,stamp:confirmStamp(s,p)};
    return 'action';
  }
  function pin(key) {
    const item=find(key);
    if(item==='blocked')return item;
    const {s,p,n}=item;
    if(s.pinsSupported!==true || p.pinError || !Number.isSafeInteger(p.revision))
      return warn(p.pinError||'此配置暂时无法更新托盘固定线路。');
    const pins=p.pins||[], pinned=!pins.includes(n.name);
    if(pinned && !n.available)return warn(n.reason||'此线路不能固定到托盘。');
    if(pinned && pins.length>=6)return warn('这份配置已固定 6 条线路，请先取消固定一条。');
    const request={id:p.id,node:n.name,revision:p.revision,pinned,confirmed:true,requestId:++client.serial};
    client.pinJob=request;
    client.send('pin',request);
    changed();
    return 'action';
  }
  return {sync,receive,rows,loading,choose,pin};
};
