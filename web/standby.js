'use strict';

// Candidate lists are short-lived, revision-bound reads. Only the native
// window can authorise a session or save an opt-in. Never persist choices here.
window.OrbitStandby=(()=>{
  const pageSize=32;
  const stages={off:'未开启',armed:'已开启',checking:'检查中',switching:'切换中',verifying:'复核中',switched:'已切换',cooldown:'冷却中',paused:'已暂停',error:'需检查'};
  const why={
    idle:'启动内核后可设置备用线路。',
    changed:'线路或配置发生变化。请先确认主线及已应用的设置。',
    mode:'如需在这里设置备用顺序，请切到全局模式并手动指定主线。规则模式可在「智能连接」中设置智能守护。',
    dns:'使用系统 DNS 时，可在「智能连接 → 自动切换」设置同订阅备线。跨订阅备用需使用内置加密 DNS。',
    proxy:'请先关闭其他系统代理，或由星轨接管系统代理。',
    tun:'使用备用线路前，请先关闭 TUN 并结束自检。',
    lan:'请先在「设置 → 检测」中停止局域网共享。',
    busy:'当前操作结束后可继续设置。',
    protected:'正在保护应用，自动恢复已暂停。',cooldown:'上次换线后正在观察，请稍后再试。',
    private:'隐私模式已隐藏线路。退出隐私模式后可选择节点。'
  };
  const paths={
    route:'M6 9v6m3 3h5a4 4 0 0 0 4-4V6m-4 4 4-4 4 4M6 3a3 3 0 1 1 0 6 3 3 0 0 1 0-6Zm0 12a3 3 0 1 1 0 6 3 3 0 0 1 0-6Z',
    add:'M12 5v14M5 12h14',close:'M6 6l12 12M18 6 6 18',back:'M20 12H4m7-7-7 7 7 7',
    next:'m9 6 6 6-6 6',swap:'M7 4v15m-4-4 4 4 4-4M17 20V5m-4 4 4-4 4 4',
    search:'M17 17l4 4M3 10.5a7.5 7.5 0 1 1 15 0 7.5 7.5 0 0 1-15 0Z',
    check:'m5 12 4 4 10-10',info:'M12 11v5m0-9v.3M3 12a9 9 0 1 1 18 0 9 9 0 1 1-18 0Z'
  };
  function icon(name){
    const ns='http://www.w3.org/2000/svg',svg=document.createElementNS(ns,'svg'),p=document.createElementNS(ns,'path');
    svg.setAttribute('viewBox','0 0 24 24');svg.setAttribute('aria-hidden','true');
    p.setAttribute('d',paths[name]);svg.append(p);return svg;
  }
  const el=(tag,cls,...children)=>{
    const node=document.createElement(tag);
    if(cls)node.className=cls;
    node.append(...children);return node;
  };
  const span=(cls,...children)=>el('span',cls,...children);
  const set=(node,text)=>{if(node.textContent!==text)node.textContent=text};
  const button=(cls,label,click,...children)=>{
    const b=el('button',cls,...children);
    b.type='button';b.onclick=click;
    if(label){b.setAttribute('aria-label',label);b.title=label}
    return b;
  };
  const valid=(id)=>typeof id==='string'&&/^[a-zA-Z0-9_-]{1,64}$/.test(id);
  const revision=n=>Number.isSafeInteger(n)&&n>=0;
  const eligible=p=>p&&valid(p.id)&&revision(p.revision)&&p.revision>0&&!p.error;
  const named=(s,fallback='')=>typeof s==='string'&&s.length&&s.trim()===s&&s.length<=512&&
    !/[\u0000-\u001f\u007f-\u009f\u061c\u200e\u200f\u2028-\u202e\u2066-\u2069]|:\/\/|(?:token|secret|password|uuid)\s*[=:]|[a-z\d_-]{42}/i.test(s.normalize('NFKC'))?s:fallback;
  const searchText=s=>s.normalize('NFKC').toLowerCase().replace(/\s+/g,'');
  const slotNames=['首选备用','第二备用'];
  const owner=s=>JSON.stringify([s.epoch,s.profileId,s.selected,s.mode,s.applied?.dns,s.applied?.revision,s.lease,s.networkRecovery?.generation,
    supports(s.standby),saved(s.standby),s.standby?.rememberActive,s.standby?.rememberPaused,s.standby?.rememberManualPause,s.standby?.orderOnly,
    s.profiles.map(p=>[p.id,p.revision])]);
  const phase=x=>Object.hasOwn(stages,x.phase)?x.phase:x.enabled?'armed':'off';
  const enabled=x=>x.enabled===true;
  const smart=x=>enabled(x)&&x.smart===true;
  const supports=x=>typeof x?.recoveryReason==='string';
  const saved=x=>supports(x)&&x.remembered===true;
  const pendingGrant=x=>saved(x)&&!enabled(x);
  const pauseSupported=x=>typeof x?.rememberPaused==='boolean';
  const canSave=s=>s.lease==='owned'&&supports(s.standby)&&s.standby.rememberAvailable===true&&
    s.standby.remembered===false&&s.standby.rememberActive===false;
  const recovering=x=>enabled(x)&&x.recovery===true&&!smart(x);
  const classic=s=>s.mode==='global'&&['alidns','cloudflare'].includes(s.applied?.dns);
  const guarding=x=>enabled(x)&&x.continuous===true;
  const cooling=x=>enabled(x)&&(x.cooling===true||phase(x)==='cooldown');
  const retry=x=>recovering(x)&&phase(x)!=='checking'&&phase(x)!=='switching'&&phase(x)!=='verifying'&&
    revision(x.retryMs)&&x.retryMs>0&&!cooling(x);
  const copy=x=>phase(x)==='error'?(enabled(x)?'已开启 · 异常':'已关闭 · 异常'):
    smart(x)&&phase(x)==='armed'?'智能守护':guarding(x)&&phase(x)==='armed'?'守护中':stages[phase(x)];
  const time=value=>revision(value)&&value>0&&value<8.64e15?new Date(value).toLocaleTimeString('zh-CN',{hour12:false,hour:'2-digit',minute:'2-digit',second:'2-digit'}):'';
  const resumeHint='重启或换网后，仅在星轨接管网络且配置一致时自动开启。';
  const sites=['Google','Cloudflare','GitHub'];
  const freshness=600000;
  function age(at){
    const minutes=Math.floor((Date.now()-at)/60000);
    return minutes>0?minutes+' 分钟前':'刚刚';
  }
  function recent(s,at){
    const n=s.networkRecovery,now=Date.now();
    return revision(at)&&at>0&&at<=now&&now-at<freshness&&
      (!revision(s.startedAt)||at>=s.startedAt)&&(!revision(n?.updatedAt)||at>=n.updatedAt)&&
      (!revision(s.readiness?.generation)||!revision(n?.generation)||s.readiness.generation===n.generation);
  }
  // A preflight is only a hint. It never marks a route active, authorises a
  // switch or supplies the result of the independent post-switch check.
  function preflight(s){
    const x=s.standby;
    if(x.warmEnabled!==true||s.lease!=='owned'||x.phase!=='armed'||x.remembered&&x.rememberActive!==true||
      x.recoverySlot===1&&x.choices.length===1)return null;
    if(x.warmBusy===true)return {busy:true,caption:'正在预检备用线路'};
    if(x.warmIncomplete===true)return {caption:'本轮预检未完成，等待重试'};
    const fresh=x.warmBusy===false&&recent(s,x.warmAt)&&Array.isArray(x.warmMasks)&&Array.isArray(x.warmCross)&&
      x.choices.every((item,i)=>item&&valid(item.profileId)&&named(item.node)&&x.warmCross[i]===(item.profileId!==s.profileId));
    if(!fresh)return {caption:x.warmAt?'上次预检已失效，等待复查':'等待备线预检'};
    const masks=x.choices.map((_,i)=>revision(x.warmMasks[i])&&x.warmMasks[i]<=7?x.warmMasks[i]:-1);
    if(!masks.some((value,i)=>value>=0&&x.recoverySlot!==i+1))return {caption:'本轮预检未取得有效结果'};
    const elapsed=masks.map((mask,i)=>mask>=0&&Array.isArray(x.warmMs)&&revision(x.warmMs[i])?x.warmMs[i]:0);
    return {masks,elapsed,at:x.warmAt,caption:'备线预检 · '+age(x.warmAt)+' · 结果有效，换线前会复查'};
  }
  function quota(p){
    if(p?.remote!==true||!revision(p.total)||!p.total||!revision(p.used)||p.used/p.total<.9)return '';
    const left=100*(p.total-p.used)/p.total;
    return left<=0?'流量已用完':left<1?'流量不足 1%':'流量剩 '+Math.floor(left)+'%';
  }
  function observation(s){
    const x=s.standby;
    const count=Array.isArray(x.choices)?x.choices.length:0;
    const trial=x.phase==='verifying';
    const routed=trial?x.recoveryCandidateSlot:x.recoveryActiveSlot;
    const valid=revision(x.recoverySlot)&&x.recoverySlot<=count&&count>0&&count<=2&&
      (routed===undefined||routed===x.recoverySlot);
    const fresh=valid&&recent(s,x.checkedAt);
    // Old controllers may expose the prior, incomplete round during a trial.
    // A pending candidate must never inherit a green result from its predecessor.
    const show=fresh&&revision(x.recoveryMask)&&x.recoveryMask<=7&&
      !['checking','switching','paused'].includes(x.phase)&&
      !(trial&&(routed!==undefined||x.recoveryMask===7))&&!(x.phase==='error'&&x.recoveryMask===7);
    return {valid,slot:valid?x.recoverySlot:0,mask:show?x.recoveryMask:-1,
      verified:show&&x.recoveryMask===7&&['armed','cooldown'].includes(x.phase)};
  }
  function proxyHint(s){
    if(s.lease==='owned')return '';
    if(s.lease==='off'||s.manualOff)return '系统代理已关闭，这不会触发换线。请回到概览，点「'+(s.manualOff?'重新连接':'连接')+'」。';
    if(s.lease==='external')return '电脑正使用其他代理。请回到概览连接星轨。';
    return '请先回到概览核对系统代理。';
  }
  // One projection for the compact entry and the sheet. A slot is a trial
  // route until the controller reports a completed three-site check.
  function overview(s){
    const x=s?.standby;
    if(!supports(x)||s.private)return null;
    const p=phase(x),active=recovering(x),remembered=saved(x);
    const state=(tag,detail,tone='quiet')=>({tag,detail,tone});
    if(!enabled(x)){
      if(remembered){
        if(x.orderOnly===true)return state('待核对',proxyHint(s)||named(x.rememberDetail,'请核对已保存的备用顺序。'),'warn');
        const paused=x.rememberManualPause===true&&s.lease==='owned';
        return state(paused?'已暂停':'已保存',proxyHint(s)||named(x.rememberDetail,
          paused?'备用顺序仍保留，恢复守护后才会自动换线。':'等待星轨核对已保存的备用顺序。'),paused?'warn':'info');
      }
      if(pauseSupported(x)&&s.running&&(s.lease==='off'||s.manualOff))return state('未开启',proxyHint(s));
      if(p==='error')return state(x.recoveryFailed?'已停止':'未开启','上次未能完成自动恢复，查看原因并重新选择备用线路。','warn');
      const whyOff={idle:'先连接星轨，再选择备用线路。',proxy:'电脑正在使用其他代理。连接星轨后可设置备用线路。',
        mode:'选择日常上网或统一线路，再选一条固定线路。',cooldown:'上次换线后正在观察，稍后可重新设置。',
        tun:'关闭虚拟网卡后可设置备用线路。',lan:'停止局域网共享后可设置备用线路。'};
      return state('未开启',x.recoveryReason==='ready'?'选好一到两条备用线路。确认断线后，星轨会按顺序尝试。':
        Object.hasOwn(whyOff,x.recoveryReason)?whyOff[x.recoveryReason]:'当前暂时无法设置备用线路，点此查看原因。');
    }
    if(!active)return state(copy(x),'查看或停止已开启的备用线路。','info');
    if(p==='paused'||x.recoveryReason==='protected'||!s.running||!['owned','off'].includes(s.lease)||
       remembered&&(x.rememberActive!==true||x.rememberPaused===true||s.lease!=='owned')||
       !['rule','global'].includes(s.mode)||s.pending||s.uncertain||s.changedProfile)
      return state('已暂停','目前不会自动换线，点此查看原因或停用。','warn');
    const {slot,valid,mask,verified}=observation(s);
    if(p==='checking')return state('检查中','正在检查当前线路，尚未换线。','info');
    if(p==='switching')return state('尝试中','正在寻找可用线路，尚未确认恢复。','info');
    if(p==='verifying')return state('复核中','正在试用'+(!valid?'候选线路':slot?'备用 '+slot:'原线路')+'，复核失败会撤回。','info');
    if(p==='error')return state('未能恢复','本次未能完成换线，点此查看结果或停用。','warn');
    if(!valid)return state('待核对','暂时无法确认正在使用的备用线路。','warn');
    if(mask>=0&&mask<7)
      return state(mask?'部分不通':'三站未通过','最近检查未全部通过，暂未换线。','warn');
    if(slot&&verified)
      return state('备用 '+slot+' 接替','仅接替出问题的新连接。'+(cooling(x)?'正在冷却，稍后继续观察。':'其他线路保持不变。'),'good');
    if(slot)return state('备线待检查','备用 '+slot+' 正在接替，请重新检查能否访问常用网站。','warn');
    if(verified&&cooling(x))return state('已用原线路','原线路通过三站复核，正在冷却。','good');
    if(cooling(x))return state('冷却中','正在观察换线效果，稍后可重新检查。','info');
    const count=Array.isArray(x.choices)&&[1,2].includes(x.choices.length)?x.choices.length+' 条备线 · ':'';
    return state('已开启',count+(remembered&&x.rememberActive===true?'下次自动开启':'仅本次')+'，点此查看或停用。','info');
  }

  function attach(c){
    const anchor=document.getElementById('proxyWatch4')||document.getElementById('openVault4');
    if(!anchor)return;
    const value=span('');value.setAttribute('aria-live','polite');
    const entry=button('','',()=>open(),span('','备用线路'),value);
    entry.id='standby4';entry.hidden=true;entry.setAttribute('aria-haspopup','dialog');anchor.before(entry);
    let v=null;
    const masked=()=>!!(c.private||c.state?.private);
    const present=()=>{
      const s=c.state;
      return !!(s?.standby&&s.engine==='native'&&!s.parallel&&!s.testing&&!s.fault&&
        !s.libraryClosed&&!s.runtimeMissing&&Array.isArray(s.profiles)&&revision(s.epoch));
    };
    // The simple view opens the same sheet in place. A detached launcher
    // must never keep a stale candidate list or pending confirmation alive.
    const visible=(launcher=v?.launcher)=>c.visible&&!document.hidden&&(launcher?
      c.page==='overview'&&launcher.isConnected&&!!launcher.closest('#o5prism:not([hidden])[data-visible="1"] .pm-window[data-page="plans"]'):
      c.page==='profiles');
    const recovery=x=>enabled(x)?recovering(x):supports(x)&&!!v?.recovery;
    const current=()=>v&&visible()&&present()&&v.dialog.open&&v.owner===owner(c.state)&&v.masked===masked();
    const mayRemember=()=>current()&&!v.picker&&!v.pending&&!enabled(c.state.standby)&&
      recovery(c.state.standby)&&canSave(c.state)&&!blocked();
    const profile=id=>c.state.profiles.find(p=>p.id===id);
    function profileName(id){
      const all=c.state.profiles,i=all.findIndex(p=>p.id===id);
      if(i<0)return '配置已变化';
      const label=named(all[i].name);
      if(!label)return '配置 '+(i+1);
      return all.some((p,j)=>i!==j&&p.name===label)?label+' · '+(i+1):label;
    }
    function blocked(recover=recovery(c.state.standby),resuming=false){
      const s=c.state,x=s.standby;
      if(masked())return 'private';
      if(pendingGrant(x)&&!resuming)return 'remembered';
      if(saved(x)&&enabled(x)&&pauseSupported(x)&&(s.lease!=='owned'||x.rememberActive!==true||x.rememberPaused))return 'changed';
      if(!s.running)return 'idle';
      // Smart standby also works in rule mode. The controller owns eligibility.
      if(smart(x))return x.smartReason==='ready'?'':Object.hasOwn(why,x.smartReason)||x.smartReason==='cooldown'?x.smartReason:'changed';
      if(s.uncertain||s.pending||s.changedProfile||!eligible(profile(s.profileId))||!named(s.selected)||s.selected.length>160)return 'changed';
      if(s.busy||c.inFlight)return 'busy';
      if(s.automatic||s.mode!=='global'&&(!recover||s.mode!=='rule'))return 'mode';
      if(s.tun?.active||s.tun?.trialBusy)return 'tun';
      if(s.lanShare?.enabled)return 'lan';
      if(!['alidns','cloudflare'].includes(s.applied?.dns)&&!(recover&&s.applied?.dns==='system'))return 'dns';
      if(!['owned','off'].includes(s.lease))return 'proxy';
      if(x.reason==='protected'||x.smartReason==='protected'||x.recoveryReason==='protected'||window.OrbitPrivacy?.guarded?.())return 'protected';
      const state=recover?x.recoveryReason:x.reason;
      return state==='ready'?'':Object.hasOwn(why,state)?state:'changed';
    }
    function canResume(s){
      const x=s.standby;
      return pendingGrant(x)&&x.rememberPaused===true&&x.rememberCanResume===true&&
        s.lease==='owned'&&!blocked(true,true);
    }
    function dropPicker(){
      if(!v?.picker)return;
      clearTimeout(v.picker.timer);
      v.picker=null;
    }
    function done(){
      if(!v)return;
      dropPicker();clearTimeout(v.timer);clearTimeout(v.countdown);clearTimeout(v.expiry);
      const {dialog,launcher}=v;v=null;
      if(dialog.open)dialog.close();
      dialog.remove();
      if(launcher&&visible(launcher))launcher.focus({preventScroll:true});
      else if(!entry.hidden&&visible())entry.focus({preventScroll:true});
    }
    function open(launcher=null){
      if(v||!present()||!visible(launcher)||document.querySelector('dialog[open]'))return;
      const dialog=el('dialog');
      dialog.id='standbyDialog';dialog.setAttribute('aria-labelledby','sbTitle');
      const title=el('h2','','备用线路');title.id='sbTitle';
      const badge=span('sb-badge');badge.setAttribute('role','status');
      const close=button('sb-icon','关闭备用线路面板',done,icon('close'));
      const back=button('sb-icon','返回备用顺序',()=>summary(true),icon('back'));
      const brand=span('sb-brand',icon('route'));
      const head=el('header','sb-head',brand,back,title,badge,close);
      const body=el('div','sb-body'),notice=el('p','sb-notice'),foot=el('footer','sb-foot');
      notice.setAttribute('role','status');notice.setAttribute('aria-live','polite');
      v={dialog,title,badge,back,brand,close,body,notice,foot,launcher,owner:owner(c.state),masked:masked(),
        picks:[],continuous:false,recovery:supports(c.state.standby),remember:false,remembered:saved(c.state.standby),pending:null,picker:null};
      dialog.oncancel=e=>{e.preventDefault();if(v?.forgetting)forgetPrompt(false);else if(v?.picker)summary(true);else done()};
      dialog.onclose=()=>{if(v?.dialog===dialog)done()};
      dialog.append(head,body,notice,foot);document.body.append(dialog);
      dialog.showModal();sync();
      (dialog.querySelector('.sb-slot:enabled')||dialog.querySelector('.sb-try:enabled')||close).focus({preventScroll:true});
    }
    function note(message=''){
      set(v.notice,message);v.notice.hidden=!message;
    }
    function frame(){
      const x=c.state.standby,status=!masked()&&(recovering(x)||pendingGrant(x))?overview(c.state):null;
      v.dialog.dataset.phase=phase(x);
      v.dialog.dataset.tone=status?.tone||'';
      v.badge.hidden=!!v.picker;
      set(v.badge,status?.tag||copy(x));
      v.back.hidden=!v.picker;v.brand.hidden=!!v.picker;
      v.dialog.dataset.recovery=String(recovery(x));
      set(v.title,v.picker?'选择'+slotNames[v.picker.index]:recovery(x)?'断线时自动恢复':'备用线路');
      v.dialog.setAttribute('aria-busy',String(!!v.pending));
    }
    function sync(){
      entry.hidden=!present();if(entry.hidden){done();return}
      const s=c.state,x=s.standby;
      const status=!masked()&&(recovering(x)||pendingGrant(x))?overview(s):null;
      set(value,status?.tag||copy(x));entry.dataset.phase=phase(x);entry.dataset.tone=status?.tone||'';
      entry.title=status?.detail||(smart(x)?'查看或停止本次智能守护':enabled(x)?'查看本次备用顺序与检查结果，或停用备用线路':'指定最多两条备用线路，仅在确认后生效');
      if(!v)return;
      if(!visible()||!v.dialog.open){done();return}
      if(v.warned&&v.warned!==s){v.warned=null;v.warning=''}
      if(v.remembered&&x.remembered===false&&!masked())v.receipt=named(x.rememberDetail,'已忘记备用线路。');
      else if(masked()||saved(x)||enabled(x)||v.receipt!==named(x.rememberDetail))v.receipt='';
      v.remembered=saved(x);
      const changed=v.owner!==owner(s)||v.masked!==masked();
      if(changed){
        const editing=!!(v.picker||v.picks.length||v.pending?.action==='arm');
        v.owner=owner(s);v.masked=masked();v.picks=[];v.primaryCode='';v.continuous=false;v.recovery=supports(x);v.remember=false;v.forgetting=false;dropPicker();
        v.warning=!editing||phase(x)==='switched'||masked()||saved(x)?'':'网络或配置已变化，请重新选择备用线路。';
      }
      if(v.pending&&s!==v.pending.state){
        v.pending=null;clearTimeout(v.timer);
      }
      if(enabled(x)){v.picks=[];v.continuous=false;v.recovery=supports(x)}
      if(v.remember&&(enabled(x)||!canSave(s)||!recovery(x)||blocked()))v.remember=false;
      if(!v.warned&&enabled(x))v.warning='';
      if(v.picker&&(enabled(x)||blocked()))dropPicker();
      frame();
      if(!v.picker)summary();
    }
    function submit(action){
      const revoke=action==='stop'||action==='forget'||action==='pause';
      if(!current()||v.picker||v.pending&&!(revoke&&v.pending.action==='try'))return;
      const s=c.state,x=s.standby;
      if(!revoke&&action!=='resume'&&(smart(x)||blocked()))return;
      const request={type:'standby',action,epoch:s.epoch};
      if(action==='forget'){
        if(!saved(x)||masked()||pauseSupported(x)&&!v.forgetting)return;
        v.forgetting=false;
      }else if(action==='pause'){
        if(!saved(x)||!recovering(x)||!pauseSupported(x)||masked())return;
      }else if(action==='resume'){
        if(!canResume(s))return;
        if(x.orderOnly===true)request.reviewOrder=true;
      }else if(action==='stop'&&saved(x)&&pauseSupported(x)){
        return; // Older stop also removes a receipt. Never use it for pause.
      }else if(action==='arm'){
        if(enabled(x)||saved(x)||!v.picks[0]||v.remember&&!mayRemember())return;
        const [a,b]=v.picks;
        if(v.picks.some(item=>profile(item.profileId)?.revision!==item.revision||
          item.profileId===s.profileId&&item.node===s.selected)||a.profileId===b?.profileId&&a.node===b.node)return;
        Object.assign(request,{firstProfile:a.profileId,firstNode:a.node,firstRevision:a.revision,
          secondProfile:b?.profileId||'',secondNode:b?.node||'',secondRevision:b?.revision||0});
        if(recovery(x)){
          request.recovery=true;
          if(v.remember)request.remember=true;
        }
        else if(v.continuous)request.continuous=true;
      }else if(!enabled(x)||action==='try'&&(cooling(x)||retry(x)||['checking','switching','verifying','paused'].includes(phase(x))))return;
      const currentView=v;
      clearTimeout(v.timer);v.pending={state:s,action};v.warning='';
      v.timer=setTimeout(()=>{
        if(v!==currentView||!v.pending)return;
        v.pending=null;v.warned=c.state;v.warning='尚未收到星轨确认，请重新核对授权状态。';sync();
      },action==='resume'?120000:30000);
      sync();
      c.post(request);
    }
    function forgetPrompt(open){
      if(!current()||!saved(c.state.standby)||masked()||v.pending)return;
      v.forgetting=open;summary();
      v.foot.querySelector(open?'#sbKeep':'#sbForget')?.focus({preventScroll:true});
    }
    // A link to the existing connection decision, never a proxy command.
    function overviewButton(){
      const go=button('sb-action sb-primary','',()=>{
        if(!go.isConnected||!current()||masked()||v.pending)return;
        const back=v.launcher?.closest('.pl75-page')?.querySelector('.pl75-back');
        done();
        if(back)back.click();else c.navigate('overview');
      },'回到概览');
      go.id='sbHome';go.disabled=!!v.pending;
      go.title='仅返回概览，由你确认是否连接星轨';
      return go;
    }
    function savedActions(s,held){
      const x=s.standby,pending=v.pending?.action;
      if(v.forgetting){
        const keep=button('sb-action','',()=>{if(keep.isConnected)forgetPrompt(false)},'取消');
        const remove=button('sb-action sb-stop','',()=>{if(remove.isConnected)submit('forget')},'确认忘记');
        keep.id='sbKeep';remove.id='sbConfirmForget';
        v.foot.append(keep,remove);return;
      }
      const forget=button('sb-link sb-forget','',()=>{if(forget.isConnected)forgetPrompt(true)},'忘记设置');
      forget.id='sbForget';forget.disabled=!!pending;
      forget.title='删除本机保存的备用顺序和自动恢复授权';
      v.foot.append(forget);
      if(!held){
        const pause=button('sb-action','',()=>{if(pause.isConnected)submit('pause')},'暂停守护');
        pause.id='sbPause';pause.disabled=!!pending&&pending!=='try';
        pause.title='保留备用顺序，需手动恢复守护';
        v.foot.append(pause);
      }else if(s.lease!=='owned')v.foot.append(overviewButton());
      else if(x.rememberManualPause===true||x.rememberCanResume===true){
        const resume=button('sb-action sb-primary','',()=>{if(resume.isConnected)submit('resume')},x.orderOnly===true?'重新核对':'恢复守护');
        resume.id='sbResume';resume.disabled=!!pending||!canResume(s);
        resume.setAttribute('aria-haspopup','dialog');resume.title='在本机窗口核对已保存的线路';
        v.foot.append(resume);
      }else v.foot.append(button('sb-action','',done,'关闭'));
    }
    function routeLabel(profileId,node,low=''){
      const name=named(node,'名称已隐藏');
      const main=el('bdi','sb-node',name);
      const source=el('bdi','sb-source',profileName(profileId));
      main.title=name;source.title=source.textContent;
      const desc=span('sb-description',main,source);
      if(low){
        const warning=span('sb-quota',low);
        warning.title='订阅上次上报的流量信息';
        desc.append(span('sb-supply',source,warning));
      }
      return desc;
    }
    function warmBadge(warm,index){
      const mask=warm.masks?.[index]??-1;
      const passed=sites.filter((_,i)=>mask>=0&&mask&(1<<i));
      const label=mask<0?(warm.busy?'预检中':'未验证'):mask===7?'三站通过':passed.length+'/3 通过';
      const badge=span('sb-warm',label);
      badge.dataset.result=mask<0?'waiting':mask===7?'pass':'partial';
      badge.title='备线预检 · '+(mask<0?label:sites.map((site,i)=>site+(mask&(1<<i)?' 通过':' 未通过')).join('，'));
      if(warm.elapsed?.[index])badge.title+=' · 三站检查共用时 '+warm.elapsed[index]+' ms';
      badge.setAttribute('aria-label',badge.title);badge.setAttribute('role','img');
      return badge;
    }
    function modePicker(){
      const s=c.state,x=s.standby;
      if(supports(x)&&!classic(s))return span('','备用顺序');
      const group=el('div','sb-modes');
      group.setAttribute('role','group');group.setAttribute('aria-label','备用线路的切换方式');
      const modes=[['sbOnce','切换一次'],['sbContinuous','持续守护']];
      if(supports(x))modes.unshift(['sbRecovery','自动恢复']);
      for(const [id,name] of modes){
        const recover=id==='sbRecovery',continuous=id==='sbContinuous';
        const option=button('sb-mode','',()=>{
          if(!current()||blocked(recover)||v.pending||v.picker||enabled(c.state.standby)||!option.isConnected)return;
          if(v.recovery!==recover)v.remember=false;
          v.recovery=recover;v.continuous=continuous;summary();
        },name);
        option.id=id;
        option.setAttribute('aria-pressed',String(recovery(x)===recover&&v.continuous===continuous));
        option.disabled=!!v.pending||!!blocked(recover);group.append(option);
      }
      return group;
    }
    function readings(mask){
      const row=el('div','sb-sites');
      row.setAttribute('role','group');row.setAttribute('aria-label','最近一次三站检查');
      row.append(span('sb-site-title','最近检查'));
      for(const [i,site] of sites.entries()){
        const ok=!!(mask&(1<<i));
        const item=span('sb-site',icon(ok?'check':'close'),site);
        item.dataset.ok=String(ok);item.setAttribute('role','img');
        item.title=site+(ok?' 通过':' 未通过');item.setAttribute('aria-label',item.title);
        row.append(item);
      }
      return row;
    }
    function rememberOption(x){
      const title=el('strong','','下次自动开启'),detail=span('sb-sub');
      title.id='sbRememberLabel';detail.id='sbRememberHint';
      const track=span('sb-track');track.setAttribute('aria-hidden','true');
      const option=button('sb-remember','',()=>{
        if(!option.isConnected||!mayRemember())return;
        // Local draft only. Native confirmation follows “核对并开启”.
        v.remember=!v.remember;
        option.setAttribute('aria-checked',String(v.remember));
        set(v.foot.querySelector('.sb-scope'),v.remember?'确认后保存备用顺序':'仅本次，换网或退出后停止');
      },span('sb-copy',title,detail),track);
      option.id='sbRemember';
      option.setAttribute('role','switch');
      option.setAttribute('aria-labelledby',title.id);
      option.setAttribute('aria-describedby',detail.id);
      option.setAttribute('aria-checked',String(v.remember));
      option.disabled=!mayRemember();
      set(detail,canSave(c.state)?resumeHint:named(x.rememberDetail,'由星轨接管网络后，才可保存备用顺序。'));
      return option;
    }
    function explain(expanded){
      const title=el('summary','','如何判断断线',icon('next'));title.id='sbExplain';
      const text='多次连接失败或长时间无响应时，星轨会检查 Google、Cloudflare 和 GitHub。至少两个相同网站连续两次打不开，才会尝试备用线路。备线通过三站检查后试用，切换后再次检查。最后一条备线只差一站时可再测一轮，仍未全部通过就撤回。';
      const details=el('details','sb-explain',title,el('p','',text),
        el('p','','只接替故障分组的新连接（TCP）。原有规则、直连和 UDP 不变。'));
      if(typeof c.state.standby.warmEnabled==='boolean')
        details.append(el('p','','星轨接管网络后，可在本机确认本次预检。约 30 秒后首次检查，之后约每 10 分钟检查一次。会消耗所选订阅的少量流量，切换前仍会重新验证。'));
      details.open=expanded;
      return details;
    }
    // Display only. No requests, background timer or client-side unlock.
    // The controller revalidates the session before enabling another check.
    function countdown(check,remaining,prefix='冷却'){
      if(!revision(remaining)||remaining>120000)return;
      // Age labels may re-render the same snapshot. Do not restart cooldown.
      const view=v,source=c.state.standby;
      const until=view.cooldown?.source===source?view.cooldown.until:performance.now()+remaining;
      view.cooldown={source,until};
      const tick=()=>{
        if(v!==view||!check.isConnected||!visible())return;
        const seconds=Math.max(0,Math.ceil((until-performance.now())/1000));
        set(check,seconds?prefix+' '+Math.floor(seconds/60)+':'+String(seconds%60).padStart(2,'0'):'等待就绪');
        if(seconds)view.countdown=setTimeout(tick,1000);
      };
      tick();
    }
    function summary(force=false){
      if(!v)return;
      const previous=v.picker?.index;
      dropPicker();frame();
      const s=c.state,x=s.standby,on=enabled(x),guard=blocked(),isSmart=smart(x),verifying=isSmart&&phase(x)==='verifying';
      const recover=recovery(x),held=pendingGrant(x)&&!masked(),remembered=saved(x)&&!masked();
      const controls=remembered&&pauseSupported(x)&&(held||recover);
      const unlocked=controls&&held&&canResume(s);
      const homeHint=held&&pauseSupported(x)?proxyHint(s):'';
      const automatic=remembered&&on&&recover&&x.rememberActive===true;
      const allowOptIn=recover&&!on&&!guard&&typeof x.rememberAvailable==='boolean'&&x.remembered===false;
      const list=on?(Array.isArray(x.choices)?x.choices.slice(0,2):[]):v.picks;
      const observe=recover&&on&&!masked()&&phase(x)!=='paused'&&(!guard||['busy','cooldown'].includes(guard));
      const {slot,mask,valid:coherent,verified}=observe?observation(s):{slot:0,mask:-1};
      const warm=observe&&coherent&&!guard?preflight(s):null;
      const lastAge=mask>=0?age(x.checkedAt):'';
      const low=recover&&!masked()&&!held?[s.profileId,...list.map(item=>item?.profileId)].map(id=>quota(profile(id))):[];
      const pending=v.pending?.action;
      const stale=observe&&mask<0&&['armed','cooldown'].includes(x.phase)&&revision(x.checkedAt)&&x.checkedAt>0;
      const last=masked()?'':x.recoveryFailed?named(x.detail,on?'本次未能恢复，请检查当前线路。':'自动恢复已停止，请检查当前线路。'):
        stale?'上次结果已失效，请重新检查。':v.receipt||named(x.detail);
      const repeat=on?guarding(x):v.continuous;
      const transfers=repeat&&revision(x.transfers)?x.transfers:0;
      const key=JSON.stringify([v.owner,v.masked,guard,on,isSmart,recover,slot,mask,coherent,x.reason,x.recoveryReason,
        phase(x),repeat,transfers,cooling(x),retry(x),pending,last,x.checkedAt,list,v.warning,
        x.rememberAvailable,remembered,automatic,named(x.rememberDetail),warm,low,x.warmEnabled,lastAge,
        controls,unlocked,homeHint,v.forgetting]);
      if(!force&&v.rendered===key)return;
      clearTimeout(v.countdown);clearTimeout(v.expiry);
      const evidence=[warm?.at,mask>=0?x.checkedAt:null].filter(Boolean);
      if(evidence.length){
        const view=v;
        const now=Date.now(),tick=Math.min(...evidence.map(at=>at+Math.min(freshness,
          (Math.floor((now-at)/60000)+1)*60000)));
        v.expiry=setTimeout(()=>{if(v===view&&!v.picker&&current())summary(true)},Math.max(1,tick-now));
      }
      v.rendered=key;
      const active=document.activeElement,focus=active?.id;
      const mayRestore=v.body.contains(active)||v.foot.contains(active);
      const scroll=previous==null?v.body.scrollTop:0;
      const expanded=v.body.querySelector('.sb-explain')?.open===true;
      v.body.replaceChildren();v.foot.replaceChildren();v.body.scrollTop=0;
      const info=el('div','sb-caption');
      const stamp=!masked()&&time(x.checkedAt);
      const progress=recover&&on&&!masked()&&['checking','switching','verifying'].includes(phase(x));
      const mode=on?span('',recover?(automatic?'下次自动开启':remembered?'已保存备用顺序':'换网或退出后停止'):isSmart?(repeat?'智能守护 · 持续':'智能守护 · 仅一次'):repeat?'本次持续守护':'单次切换'):
        !masked()&&s.running?modePicker():span('','切换顺序');
      const waiting=warm&&!slot?'默认线路待检查':'等待检查';
      const checked=lastAge?(slot?'备用 '+slot+' 检查':'最近检查')+' · '+lastAge:(!recover&&stamp?'上次检查 '+stamp:'');
      const recentCheck=span('',progress?'尚未确认恢复':checked||(recover?(on?waiting:allowOptIn?'最多两条':'换网或退出后停止'):'仅本次会话'));
      if(lastAge)recentCheck.title='最近一次线路检查 '+stamp;
      info.append(mode,recentCheck);
      if(!on&&list.length===2&&!guard&&!pending){
        const swap=button('sb-link','互换两条备用线路的顺序',()=>{
          if(!current()||blocked()||enabled(c.state.standby)||v.pending||v.picks.length!==2)return;
          v.picks.reverse();summary();
        },icon('swap'),'互换顺序');
        swap.id='sbSwap';info.lastChild.replaceWith(swap);
      }
      if(held){
        const paused=controls&&x.rememberManualPause===true;
        const headline=x.orderOnly===true?'守护已暂停，备用顺序待核对':paused?'手动暂停':'已保存备用顺序';
        const detail=named(x.rememberDetail,paused?'恢复守护后才会自动换线。':'等待星轨接管并核对配置。');
        const savedRow=el('div','sb-saved',span('sb-brand',icon('route')),span('sb-copy',
          el('strong','',headline),span('sb-sub',detail)));
        v.body.append(savedRow);
        if(homeHint)v.body.append(el('p','sb-hint sb-proxy-hint',icon('info'),span('',homeHint)));
        if(x.orderOnly===true&&phase(x)==='error')v.body.append(el('p','sb-hint','线路可能已移除或与主线相同。请先忘记设置，再重新选择备用线路。'));
        else if(!controls)v.body.append(el('p','sb-hint','需要更换备用线路时，请先忘记这次设置。'));
      }else v.body.append(info);
      if(!masked()&&s.running&&!held){
        const stack=el('div','sb-stack');
        const main=el('div','sb-line sb-main',span('sb-index',el('i')),span('sb-kind',recover?'默认线路':verifying?'当前线路':'主用线路'),routeLabel(s.profileId,s.selected,low[0]));
        if(coherent&&x.recoverySlot===0&&phase(x)==='verifying'){
          main.dataset.tone='info';main.append(span('sb-active','复核中'));
        }
        stack.append(main);
        for(let index=0;index<2;index++){
          const item=list[index];
          if(on&&!item)continue;
          if(verifying&&item.profileId===s.profileId&&item.node===s.selected)continue;
          const order=span('sb-index',String(index+1));
          const kind=span('sb-kind',slotNames[index]);
          const row=el('div','sb-line',order);
          const label=item?routeLabel(item.profileId,item.node,low[index+1]):span('sb-empty',index===0?'选择一条线路':'可选');
          if(on){
            row.append(kind,label);
            if(slot===index+1){
              row.dataset.active='true';
              const trial=['checking','switching','verifying'].includes(phase(x));
              row.dataset.tone=verified?'good':trial?'info':'warn';
              row.append(span('sb-active',verified?'使用中':trial?stages[phase(x)]:'待检查'));
            }else if(warm)row.append(warmBadge(warm,index));
          }
          else{
            const choose=button('sb-slot','',()=>pick(index),kind,label,icon(item?'next':'add'));
            choose.id='sbSlot'+index;
            choose.disabled=!!guard||!!pending||index===1&&!list[0];
            row.append(choose);
            if(item){
              const clear=button('sb-icon sb-clear','移除'+slotNames[index],()=>{
                if(!current()||enabled(c.state.standby)||v.pending)return;
                v.picks.splice(index,1);summary();
                document.getElementById('sbSlot'+Math.min(index,v.picks.length))?.focus();
              },icon('close'));
              clear.disabled=!!pending;
              row.append(clear);
            }
          }
          stack.append(row);
        }
        v.body.append(stack);
        if(warm){
          const status=el('div','sb-warm-info',icon('info'),span('',warm.caption));
          if(warm.at)status.title='最近预检 '+time(warm.at)+' · 10 分钟内有效';
          status.setAttribute('role','status');v.body.append(status);
        }
      }
      const cross=!masked()&&list.some(r=>r?.profileId!==s.profileId);
      if(mask>=0)v.body.append(readings(mask));
      if(allowOptIn)v.body.append(rememberOption(x));
      const text=recover?(on?(slot?'停用会恢复原来的安排，正在使用备用线路的连接可能中断。':automatic&&!last?resumeHint:'只接替故障线路上的新连接，其他线路保持不变。'):
          '星轨会先检查，再按顺序尝试备用线路。只接替出问题的新连接。'):
        verifying?'已切换，正在复核新线路。此时停止复核将保留新线路。':
        isSmart?'主线连续两轮均无法访问两个检测站点，且同一订阅的备用线路通过双站验证后，才会切换默认出口。其他分流规则保持不变，已有 TCP 连接尽量保留，相关 UDP 连接需重建。'+
          (repeat?'本次最多切换 3 次。稳定后冷却 2 分钟。首条备线与原线都失效时，可继续验证第二条。':''):
        on&&repeat&&transfers?'再次出现故障时，仍按上方顺序验证备用线路。原主线移到末尾，不主动切回。':
        'TCP 连接连续失败或手动检查时，星轨会验证两个 HTTPS 目标。仅在两轮检查均无目标可达时，才切到首条验证通过的备用线路。'+
        (repeat?'每次切换后冷却 2 分钟，原主线排到末尾。仅在本次会话内生效。':'切换一次后自动停止。');
      const report=progress?overview(s)?.detail:last;
      if(report&&!held&&!masked())v.body.append(el('p','sb-report',report));
      if(!guard||on)v.body.append(el('p','sb-hint',text));
      if(!held&&recover&&!masked()&&pauseSupported(x)&&s.running&&(s.lease==='off'||s.manualOff))
        v.body.append(el('p','sb-warm-info',icon('info'),span('',proxyHint(s))));
      if(recover&&!guard&&typeof x.warmEnabled==='boolean'){
        if(!on&&s.lease==='owned')v.body.append(el('p','sb-warm-info','本次授权如包含定时预检，约每 10 分钟检查一次，会消耗少量流量。'));
        if(on&&!x.warmEnabled)v.body.append(el('p','sb-warm-info','本次未启用定时预检，换线前仍会验证。'));
      }
      if(cross&&!masked())v.body.append(el('p','sb-cross',icon('info'),span('',recover?'使用其他订阅的备用线路会消耗该订阅的流量。':'备用包含其他配置。若跨机场切换，请核对对应订阅的额度和倍率。')));
      if(recover&&!masked()&&(!guard||on))v.body.append(explain(expanded));
      const checking=on&&['checking','switching','verifying'].includes(phase(x));
      const hint=recover&&guard==='mode'?'请使用星轨原生转发，在「日常上网」或「统一线路」中选一条固定线路。':
        recover&&guard==='proxy'?'电脑当前使用其他代理。连接星轨后再设置自动恢复。':
        isSmart&&guard==='mode'?'智能守护需要规则或全局模式下的固定线路。':
        isSmart&&guard==='cooldown'?'冷却中，请稍后再试。':why[guard];
      note(v.forgetting?(held?'将删除已保存的备用顺序和授权。':'将停止守护并删除已保存的备用顺序和授权。'):
        checking&&(guard==='busy'||isSmart&&guard!=='private')?v.warning||'':hint||v.warning||'');
      const status=pending?({arm:'等待窗口确认…',try:'正在请求检查…',stop:'正在停用…',forget:'正在忘记设置…',
        pause:'正在暂停…',resume:'等待窗口确认…'})[pending]:
        controls?(v.forgetting?'':held?'暂不换线':'暂停会保留设置'):held?'当前未开启':verifying?'停止后保留新线路':on?repeat&&transfers?'本次已切换 '+transfers+' 次':'关闭面板后继续生效':
        allowOptIn?v.remember?'确认后保存备用顺序':'仅本次，换网或退出后停止':'需在星轨窗口确认';
      const footnote=span('sb-scope',status);
      v.foot.append(footnote);
      if(on||held){
        if(controls)savedActions(s,held);
        else if(!(saved(x)&&pauseSupported(x))){
          if(held)v.foot.append(button('sb-action','',done,'关闭'));
          const stop=button('sb-action sb-stop','',()=>{if(stop.isConnected)submit(remembered?'forget':'stop')},
            held?'忘记设置':saved(x)?'停用并忘记':recover?'停止自动恢复':verifying?'停止复核':isSmart||repeat?'停止守护':'停用备用');
          stop.id=held?'sbForget':'sbStop';stop.disabled=!!pending&&pending!=='try';
          v.foot.append(stop);
        }
        if(!isSmart&&on&&!v.forgetting){
          const check=button('sb-action sb-try','',()=>{if(check.isConnected)submit('try')},cooling(x)?'冷却中':checking?'检查中…':recover?'立即检查':'立即检查主线');
          check.id='sbTry';
          check.title=cooling(x)?'冷却结束后可再次检查':recover?'复查故障线路、在用的备用线路或默认线路。确认故障后会自动尝试备用。':'检查主线是否正常，达到故障条件时会自动尝试备用';
          check.disabled=!!guard||!!pending||checking||phase(x)==='paused'||cooling(x)||retry(x);
          v.foot.append(check);
          if(cooling(x)&&!masked())countdown(check,x.remainingMs);
          if(retry(x)&&!masked()){
            countdown(check,x.retryMs,'等待');check.title='稍后可重新检查，以免频繁消耗流量。';
          }
        }
      }else{
        const cancel=button('sb-action','',done,'取消');
        const arm=button('sb-action sb-primary','',()=>{if(arm.isConnected)submit('arm')},recover?'核对并开启':repeat?'开启守护':'确认并开启');
        arm.id='sbArm';arm.disabled=!!pending||!!guard||!list[0];
        arm.setAttribute('aria-haspopup','dialog');
        v.foot.append(cancel,arm);
      }
      v.body.scrollTop=scroll;
      if(previous!=null||mayRestore){
        const target=document.getElementById(previous!=null?'sbSlot'+previous:focus);
        (target&&v.dialog.contains(target)&&!target.disabled?target:v.close).focus();
      }
    }
    function pick(index){
      if(!current()||blocked()||v.pending||enabled(c.state.standby)||index===1&&!v.picks[0])return;
      v.warning='';v.receipt='';v.rendered='';
      const profiles=c.state.profiles.filter(eligible);
      if(!profiles.length){note('没有可选的配置，请检查配置库。');return}
      const sel=el('select');sel.id='sbProfiles';sel.setAttribute('aria-label','备用配置');
      for(const p of profiles){
        const opt=el('option','',profileName(p.id)+(p.id===c.state.profileId?' · 当前':''));
        opt.value=p.id;sel.append(opt);
      }
      const preferred=v.picks[index]?.profileId||c.state.profileId;
      if(profiles.some(p=>p.id===preferred))sel.value=preferred;
      const filter=el('input');filter.id='sbFilter';filter.type='search';filter.autocomplete='off';
      filter.placeholder='搜索节点、地区或协议';filter.setAttribute('aria-label',filter.placeholder);filter.maxLength=120;
      const fields=el('div','sb-fields',sel,el('label','sb-search',icon('search'),filter));
      const advice=el('div','sb-advice');advice.hidden=true;
      const list=el('div','sb-results');
      list.id='sbNodes';list.setAttribute('role','group');list.setAttribute('aria-label','节点列表');
      const count=span('sb-count');count.setAttribute('role','status');
      const prev=button('sb-action','',()=>page(-1),'上一页');
      const next=button('sb-action','',()=>page(1),'下一页');
      const picker=v.picker={index,sel,filter,advice,list,count,prev,next,page:0,rows:[],filtered:[],waiting:false};
      frame();note();
      v.body.replaceChildren(fields,advice,list);v.body.scrollTop=0;
      v.foot.replaceChildren(count,prev,next);
      sel.onchange=load;
      let composing=false;
      filter.oncompositionstart=()=>{composing=true};
      filter.oncompositionend=()=>{composing=false;search()};
      filter.oninput=()=>{if(!composing)search()};
      filter.onkeydown=e=>{
        if(composing||e.isComposing||e.keyCode===229||e.repeat)return;
        if(e.key==='Escape'&&filter.value){e.preventDefault();filter.value='';search()}
        if(e.key==='ArrowDown'||e.key==='Enter'){
          e.preventDefault();
          const first=list.querySelector('button:enabled');
          if(first&&e.key==='Enter'&&picker.filtered.length===1&&filter.value.trim())first.click();
          else first?.focus();
        }
      };
      list.onkeydown=e=>{
        if(e.altKey||e.ctrlKey||e.shiftKey||e.metaKey||e.isComposing)return;
        const items=[...list.querySelectorAll('button:enabled')],position=items.indexOf(e.target);
        if(position<0)return;
        const at={ArrowUp:position-1,ArrowDown:position+1,Home:0,End:items.length-1}[e.key];
        if(Number.isInteger(at)){
          e.preventDefault();
          if(at<0)filter.focus();
          else items[Math.min(at,items.length-1)].focus();
        }
        if(['PageDown','PageUp'].includes(e.key)){e.preventDefault();page(e.key==='PageDown'?1:-1)}
      };
      filter.focus({preventScroll:true});load();
    }
    function browsing(){
      return current()&&!!v.picker&&!blocked()&&!enabled(c.state.standby);
    }
    function load(){
      if(!browsing())return;
      const p=v.picker,source=profile(p.sel.value);
      if(!eligible(source))return;
      clearTimeout(p.timer);
      p.page=0;p.rows=[];p.filtered=[];p.source=source;p.waiting=true;p.failed=false;
      p.nearby=false;p.recommended=false;p.advice.replaceChildren();p.advice.hidden=true;
      p.prev.disabled=p.next.disabled=true;
      p.list.replaceChildren(el('p','sb-message','正在读取本机节点…'));set(p.count,'读取中');
      p.list.setAttribute('aria-busy','true');
      const requestId=p.requestId=++c.serial;
      p.timer=setTimeout(()=>{
        if(browsing()&&v.picker===p&&p.requestId===requestId&&p.waiting)failed('读取超时，请重试。');
      },10000);
      c.post({type:'standby',action:'list',epoch:c.state.epoch,id:source.id,revision:source.revision,requestId});
    }
    function failed(message){
      const p=v.picker;
      clearTimeout(p.timer);p.waiting=false;p.requestId=0;p.failed=true;
      p.list.setAttribute('aria-busy','false');set(p.count,'未读取');
      p.list.replaceChildren(el('div','sb-message',el('p','',message),button('sb-link','',load,'重新读取')));
    }
    // Only use metadata from the current revision-bound list. A region is a
    // provider label, not an IP check. No extra subscriptions are opened.
    function suggest(p,nodes){
      const s=c.state;
      if(!recovery(s.standby)||typeof s.standby.warmEnabled!=='boolean')return;
      const own=p.source.id===s.profileId;
      if(own){
        const main=nodes.filter(n=>n?.name===s.selected);
        const code=main.length===1&&main[0].available===true?p.rows.find(r=>r.name===s.selected)?.code:'';
        v.primaryCode=code&&code!=='ZZ'&&typeof OrbitRegions!=='undefined'&&Object.hasOwn(OrbitRegions,code)?code:'';
      }
      const low=quota(p.source);
      if(low)p.advice.append(span('sb-quota','订阅上报 · '+low));
      if(v.primaryCode){
        const region=OrbitRegions[v.primaryCode][0];
        const usable=source=>eligible(source)&&source.available!==0&&!source.review&&
          !(source.expire>0&&source.expire<=Date.now())&&!quota(source);
        const other=source=>source.remote===true&&source.id!==s.profileId&&source.id!==v.picks[0]?.profileId&&usable(source);
        const first=p.index===0;
        const canMix=!first&&profile(s.profileId)?.remote===true&&s.profiles.some(other);
        const match=first?own&&usable(p.source):canMix&&other(p.source);
        const count=p.rows.filter(row=>!row.label&&row.code===v.primaryCode).length;
        p.recommended=match&&count>0;
        if(!low){
          if(p.recommended)p.advice.append(span('',first?'优先同'+(p.source.remote?'订阅':'配置')+' · '+region:'其他订阅 · 同地区 · '+region));
          else if(canMix&&own)p.advice.append(span('','可换个订阅，优先选'+region+'线路'));
          else if(count)p.advice.append(span('','与默认线路同地区 · '+region));
        }
        if(count){
          const toggle=button('sb-nearby','',()=>{
            if(!browsing()||v.picker!==p||!toggle.isConnected||p.waiting)return;
            p.nearby=!p.nearby;toggle.setAttribute('aria-pressed',String(p.nearby));
            search();
          },'只看同地区 '+count);
          toggle.id='sbNearby';toggle.setAttribute('aria-pressed','false');p.advice.append(toggle);
        }
      }
      p.advice.hidden=!p.advice.childElementCount;
    }
    function receive(m){
      if(m.type!=='standbyNodes')return false;
      if(!browsing())return true;
      const p=v.picker,source=p.source;
      if(!p.waiting||!source||m.id!==source.id||m.requestId!==p.requestId||m.epoch!==c.state.epoch||
        m.revision!==source.revision||p.sel.value!==source.id)return true;
      clearTimeout(p.timer);p.waiting=false;p.requestId=0;
      p.list.setAttribute('aria-busy','false');
      if(m.error||!Array.isArray(m.nodes)){failed(named(m.error,'无法读取这份配置，请重试。'));return true}
      const all=new Set();
      const different=v.picks[1-p.index],chosen=v.picks[p.index];
      for(const n of m.nodes){
        const name=named(n?.name);
        if(!name||name.length>160||all.has(name))continue;
        all.add(name);
        const code=typeof n.code==='string'&&/^[A-Za-z]{2,3}$/.test(n.code)?n.code.toUpperCase():'';
        const region=typeof OrbitRegions==='undefined'?'':OrbitRegions[code]?.[0]||'其他';
        const transport=typeof n.protocol==='string'&&/^[a-zA-Z\d-]{1,16}$/.test(n.protocol)?n.protocol.toUpperCase():'';
        const capability=n.available===true?(n.udp===true?'TCP + UDP':'TCP'):'';
        const protocol=[transport,capability].filter(Boolean).join(' · ');
        const same=(x)=>x?.profileId===source.id&&x.node===name;
        const label=c.state.profileId===source.id&&c.state.selected===name?'主用线路':
          same(different)?'已选备用':n.available!==true?'不可用':'';
        const reason=label==='不可用'?named(n.reason):'';
        p.rows.push({name,code,protocol,chosen:same(chosen),label,reason,
          search:searchText([name,code,protocol,region].join(' '))});
      }
      suggest(p,m.nodes);
      search();return true;
    }
    function search(){
      if(!browsing()||v.picker.waiting||v.picker.requestId!==0)return;
      const p=v.picker;
      if(p.failed)return;
      const terms=p.filter.value.split(/\s+/).filter(Boolean).map(searchText);
      p.filtered=terms.length?p.rows.filter(n=>terms.every(t=>n.search.includes(t))):p.rows;
      if(p.nearby)p.filtered=p.filtered.filter(row=>!row.label&&row.code===v.primaryCode);
      p.page=0;renderNodes();
    }
    function page(delta){
      if(!browsing())return;
      const p=v.picker;
      if(p.waiting||p.page+delta<0||(p.page+delta)*pageSize>=p.filtered.length)return;
      p.page+=delta;renderNodes();
      const items=p.list.querySelectorAll('button:enabled');
      (items[delta>0?0:items.length-1]||p.filter).focus();
    }
    function renderNodes(){
      const p=v.picker,start=p.page*pageSize,n=p.filtered.length;
      const fragment=document.createDocumentFragment();
      for(const row of p.filtered.slice(start,start+pageSize)){
        const select=button('sb-pick','',()=>{
          if(!browsing()||v.picker!==p||p.waiting||row.label||!select.isConnected||
            profile(p.source.id)?.revision!==p.source.revision||p.sel.value!==p.source.id)return;
          v.picks[p.index]={profileId:p.source.id,node:row.name,revision:p.source.revision};
          summary(true);
        },span('sb-code',row.code||'—'),span('sb-description',el('bdi','sb-node',row.name),span('sb-source',row.reason||row.protocol)),
          row.label?span('sb-meta',row.label):row.chosen?icon('check'):icon('next'));
        select.disabled=!!row.label;
        if(p.recommended&&!row.label&&row.code===v.primaryCode)select.lastChild.before(span('sb-recommend','推荐'));
        if(row.chosen)select.setAttribute('aria-current','true');
        select.title=row.reason?row.name+' · '+row.reason:row.name;
        if(!select.disabled&&fragment.querySelector('button:enabled'))select.tabIndex=-1;
        fragment.append(select);
      }
      if(!n)fragment.append(el('p','sb-message',p.rows.length?'未找到匹配节点，请更换关键词。':'这份配置没有可供选择的节点。'));
      p.list.replaceChildren(fragment);p.list.scrollTop=0;
      set(p.count,n>pageSize?(start+1)+'–'+Math.min(start+pageSize,n)+' / '+n+' 个节点':n+' 个节点');
      p.prev.disabled=start===0;p.next.disabled=start+pageSize>=n;
    }
    document.addEventListener('visibilitychange',()=>{if(document.hidden)done()});
    sync();
    function openPlans(launcher){
      if(launcher?.matches?.('button.pl75-smart:enabled:not([hidden])')&&!masked()&&supports(c.state?.standby))open(launcher);
    }
    return {sync,receive,openPlans,overview:()=>present()&&!masked()?overview(c.state):null};
  }
  return {attach};
})();
