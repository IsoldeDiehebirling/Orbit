'use strict';

// Candidate lists are short-lived, revision-bound reads. Only the native
// window can authorise this session, and only a state update acknowledges it.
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
  const owner=s=>JSON.stringify([s.epoch,s.profileId,s.selected,s.profiles.map(p=>[p.id,p.revision])]);
  const phase=x=>Object.hasOwn(stages,x.phase)?x.phase:x.enabled?'armed':'off';
  const enabled=x=>x.enabled===true;
  const smart=x=>enabled(x)&&x.smart===true;
  const guarding=x=>enabled(x)&&x.continuous===true;
  const cooling=x=>enabled(x)&&(x.cooling===true||phase(x)==='cooldown');
  const copy=x=>phase(x)==='error'?(enabled(x)?'已开启 · 异常':'已关闭 · 异常'):
    smart(x)&&phase(x)==='armed'?'智能守护':guarding(x)&&phase(x)==='armed'?'守护中':stages[phase(x)];
  const time=value=>revision(value)&&value>0&&value<8.64e15?new Date(value).toLocaleTimeString('zh-CN',{hour12:false,hour:'2-digit',minute:'2-digit',second:'2-digit'}):'';

  function attach(c){
    const anchor=document.getElementById('proxyWatch4')||document.getElementById('openVault4');
    if(!anchor)return;
    const value=span('');value.setAttribute('aria-live','polite');
    const entry=button('','',open,span('','备用线路'),value);
    entry.id='standby4';entry.hidden=true;entry.setAttribute('aria-haspopup','dialog');anchor.before(entry);
    let v=null;
    const masked=()=>!!(c.private||c.state?.private);
    const present=()=>{
      const s=c.state;
      return !!(s?.standby&&s.engine==='native'&&!s.parallel&&!s.testing&&!s.fault&&
        !s.libraryClosed&&!s.runtimeMissing&&Array.isArray(s.profiles)&&revision(s.epoch));
    };
    const visible=()=>c.visible&&c.page==='profiles'&&!document.hidden;
    const current=()=>v&&visible()&&present()&&v.dialog.open&&v.owner===owner(c.state)&&v.masked===masked();
    const profile=id=>c.state.profiles.find(p=>p.id===id);
    function profileName(id){
      const all=c.state.profiles,i=all.findIndex(p=>p.id===id);
      if(i<0)return '配置已变化';
      const label=named(all[i].name);
      if(!label)return '配置 '+(i+1);
      return all.some((p,j)=>i!==j&&p.name===label)?label+' · '+(i+1):label;
    }
    function blocked(){
      const s=c.state,x=s.standby;
      if(masked())return 'private';
      if(!s.running)return 'idle';
      // Smart standby also works in rule mode. The controller owns eligibility.
      if(smart(x))return x.smartReason==='ready'?'':Object.hasOwn(why,x.smartReason)||x.smartReason==='cooldown'?x.smartReason:'changed';
      if(s.uncertain||s.pending||s.changedProfile||!eligible(profile(s.profileId))||!named(s.selected)||s.selected.length>160)return 'changed';
      if(s.busy||c.inFlight)return 'busy';
      if(s.mode!=='global'||s.automatic)return 'mode';
      if(s.tun?.active||s.tun?.trialBusy)return 'tun';
      if(s.lanShare?.enabled)return 'lan';
      if(!['alidns','cloudflare'].includes(s.applied?.dns))return 'dns';
      if(!['owned','off'].includes(s.lease))return 'proxy';
      return x.reason==='ready'?'':Object.hasOwn(why,x.reason)?x.reason:'changed';
    }
    function dropPicker(){
      if(!v?.picker)return;
      clearTimeout(v.picker.timer);
      v.picker=null;
    }
    function done(){
      if(!v)return;
      dropPicker();clearTimeout(v.timer);clearTimeout(v.countdown);
      const {dialog}=v;v=null;
      if(dialog.open)dialog.close();
      dialog.remove();
      if(!entry.hidden&&visible())entry.focus({preventScroll:true});
    }
    function open(){
      if(v||!present()||!visible()||document.querySelector('dialog[open]'))return;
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
      v={dialog,title,badge,back,brand,close,body,notice,foot,owner:owner(c.state),masked:masked(),picks:[],continuous:false,pending:null,picker:null};
      dialog.oncancel=e=>{e.preventDefault();if(v?.picker)summary(true);else done()};
      dialog.onclose=()=>{if(v?.dialog===dialog)done()};
      dialog.append(head,body,notice,foot);document.body.append(dialog);
      dialog.showModal();sync();
      (dialog.querySelector('.sb-slot:enabled')||dialog.querySelector('.sb-try:enabled')||close).focus({preventScroll:true});
    }
    function note(message=''){
      set(v.notice,message);v.notice.hidden=!message;
    }
    function frame(){
      const x=c.state.standby;
      v.dialog.dataset.phase=phase(x);
      v.badge.hidden=!!v.picker;
      set(v.badge,copy(x));
      v.back.hidden=!v.picker;v.brand.hidden=!!v.picker;
      set(v.title,v.picker?'选择'+slotNames[v.picker.index]:'备用线路');
      v.dialog.setAttribute('aria-busy',String(!!v.pending));
    }
    function sync(){
      entry.hidden=!present();if(entry.hidden){done();return}
      const s=c.state,x=s.standby;
      set(value,copy(x));entry.dataset.phase=phase(x);
      entry.title=smart(x)?'查看或停止本次智能守护':enabled(x)?'查看本次备用顺序与检查结果，或停用备用线路':'指定最多两条备用线路，仅在确认后生效';
      if(!v)return;
      if(!visible()||!v.dialog.open){done();return}
      if(v.warned&&v.warned!==s){v.warned=null;v.warning=''}
      const changed=v.owner!==owner(s)||v.masked!==masked();
      if(changed){
        v.owner=owner(s);v.masked=masked();v.picks=[];v.continuous=false;dropPicker();
        v.warning=phase(x)==='switched'||masked()?'':'主线或配置已变化，请重新选择备用线路。';
      }
      if(v.pending&&s!==v.pending.state){
        v.pending=null;clearTimeout(v.timer);
      }
      if(enabled(x)){v.picks=[];v.continuous=false}
      if(!v.warned&&enabled(x))v.warning='';
      if(v.picker&&(enabled(x)||blocked()))dropPicker();
      frame();
      if(!v.picker)summary();
    }
    function submit(action){
      if(!current()||v.picker||v.pending&&!(action==='stop'&&v.pending.action==='try'))return;
      const s=c.state,x=s.standby;
      if(action!=='stop'&&(smart(x)||blocked()))return;
      const request={type:'standby',action,epoch:s.epoch};
      if(action==='arm'){
        if(enabled(x)||!v.picks[0])return;
        const [a,b]=v.picks;
        if(v.picks.some(item=>profile(item.profileId)?.revision!==item.revision||
          item.profileId===s.profileId&&item.node===s.selected)||a.profileId===b?.profileId&&a.node===b.node)return;
        Object.assign(request,{firstProfile:a.profileId,firstNode:a.node,firstRevision:a.revision,
          secondProfile:b?.profileId||'',secondNode:b?.node||'',secondRevision:b?.revision||0});
        if(v.continuous)request.continuous=true;
      }else if(!enabled(x)||action==='try'&&(cooling(x)||['checking','switching'].includes(phase(x))))return;
      const currentView=v;
      clearTimeout(v.timer);v.pending={state:s,action};v.warning='';
      v.timer=setTimeout(()=>{
        if(v!==currentView||!v.pending)return;
        v.pending=null;v.warned=c.state;v.warning='尚未收到星轨确认，请重新核对授权状态。';sync();
      },30000);
      sync();
      c.post(request);
    }
    function routeLabel(profileId,node){
      const name=named(node,'名称已隐藏');
      const main=el('bdi','sb-node',name);
      const source=el('bdi','sb-source',profileName(profileId));
      main.title=name;source.title=source.textContent;
      return span('sb-description',main,source);
    }
    function modePicker(disabled){
      const group=el('div','sb-modes');
      group.setAttribute('role','group');group.setAttribute('aria-label','本次会话的切换方式');
      for(const continuous of [false,true]){
        const option=button('sb-mode','',()=>{
          if(!current()||blocked()||v.pending||v.picker||enabled(c.state.standby)||!option.isConnected)return;
          v.continuous=continuous;summary();
        },continuous?'持续守护':'切换一次');
        option.id=continuous?'sbContinuous':'sbOnce';
        option.setAttribute('aria-pressed',String(v.continuous===continuous));
        option.disabled=disabled;group.append(option);
      }
      return group;
    }
    // Display only. No requests, background timer or client-side unlock.
    // The controller revalidates the session before enabling another check.
    function countdown(check,remaining){
      if(!revision(remaining)||remaining>120000)return;
      const view=v,until=performance.now()+remaining;
      const tick=()=>{
        if(v!==view||!check.isConnected||!visible())return;
        const seconds=Math.max(0,Math.ceil((until-performance.now())/1000));
        set(check,seconds?'冷却 '+Math.floor(seconds/60)+':'+String(seconds%60).padStart(2,'0'):'等待就绪');
        if(seconds)view.countdown=setTimeout(tick,1000);
      };
      tick();
    }
    function summary(force=false){
      if(!v)return;
      const previous=v.picker?.index;
      dropPicker();frame();
      const s=c.state,x=s.standby,on=enabled(x),guard=blocked(),isSmart=smart(x),verifying=isSmart&&phase(x)==='verifying';
      const list=on?(Array.isArray(x.choices)?x.choices.slice(0,2):[]):v.picks;
      const pending=v.pending?.action;
      const last=masked()?'':named(x.detail);
      const repeat=on?guarding(x):v.continuous;
      const transfers=repeat&&revision(x.transfers)?x.transfers:0;
      const key=JSON.stringify([v.owner,v.masked,guard,on,isSmart,phase(x),repeat,transfers,cooling(x),pending,last,x.checkedAt,list,v.warning]);
      if(!force&&v.rendered===key)return;
      clearTimeout(v.countdown);
      v.rendered=key;
      const active=document.activeElement,focus=active?.id;
      const mayRestore=v.body.contains(active)||v.foot.contains(active);
      v.body.replaceChildren();v.foot.replaceChildren();v.body.scrollTop=0;
      const info=el('div','sb-caption');
      const stamp=time(x.checkedAt);
      const mode=on?span('',isSmart?(repeat?'智能守护 · 持续':'智能守护 · 仅一次'):repeat?'本次持续守护':'单次切换'):
        !masked()&&s.running?modePicker(!!guard||!!pending):span('','切换顺序');
      info.append(mode,span('',stamp?'上次检查 '+stamp:'仅本次会话'));
      if(!on&&list.length===2&&!guard&&!pending){
        const swap=button('sb-link','互换两条备用线路的顺序',()=>{
          if(!current()||blocked()||enabled(c.state.standby)||v.pending||v.picks.length!==2)return;
          v.picks.reverse();summary();
        },icon('swap'),'互换顺序');
        swap.id='sbSwap';info.lastChild.replaceWith(swap);
      }
      v.body.append(info);
      if(!masked()&&s.running){
        const stack=el('div','sb-stack');
        stack.append(el('div','sb-line sb-main',span('sb-index',el('i')),span('sb-kind',verifying?'当前线路':'主用线路'),routeLabel(s.profileId,s.selected)));
        for(let index=0;index<2;index++){
          const item=list[index];
          if(on&&!item)continue;
          if(verifying&&item.profileId===s.profileId&&item.node===s.selected)continue;
          const order=span('sb-index',String(index+1));
          const kind=span('sb-kind',slotNames[index]);
          const row=el('div','sb-line',order);
          const label=item?routeLabel(item.profileId,item.node):span('sb-empty',index===0?'选择一条线路':'可选');
          if(on)row.append(kind,label);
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
      }
      const cross=!masked()&&list.some(r=>r?.profileId!==s.profileId);
      const text=verifying?'已切换，正在复核新线路。此时停止复核将保留新线路。':
        isSmart?'主线连续两轮均无法访问两个检测站点，且同一订阅的备用线路通过双站验证后，才会切换默认出口。其他分流规则保持不变，已有 TCP 连接尽量保留，相关 UDP 连接需重建。'+
          (repeat?'本次最多切换 3 次。稳定后冷却 2 分钟。首条备线与原线都失效时，可继续验证第二条。':''):
        on&&repeat&&transfers?'再次出现故障时，仍按上方顺序验证备用线路。原主线移到末尾，不主动切回。':
        'TCP 连接连续失败或手动检查时，星轨会验证两个 HTTPS 目标。仅在两轮检查均无目标可达时，才切到首条验证通过的备用线路。'+
        (repeat?'每次切换后冷却 2 分钟，原主线排到末尾。仅在本次会话内生效。':'切换一次后自动停止。');
      if(!guard||on)v.body.append(el('p','sb-hint',text));
      if(cross)v.body.append(el('p','sb-cross',icon('info'),span('','备用包含其他配置。若跨机场切换，请核对对应订阅的额度和倍率。')));
      if(last)v.body.append(el('p','sb-report',last));
      const checking=on&&['checking','switching','verifying'].includes(phase(x));
      const hint=isSmart&&guard==='mode'?'智能守护需要规则或全局模式下的固定线路。':
        isSmart&&guard==='cooldown'?'冷却中，请稍后再试。':why[guard];
      note(checking&&(guard==='busy'||isSmart&&guard!=='private')?v.warning||'':hint||v.warning||'');
      const status=pending?({arm:'等待窗口确认…',try:'正在请求检查…',stop:'正在停用…'})[pending]:
        verifying?'停止后保留新线路':on?repeat&&transfers?'本次已切换 '+transfers+' 次':'关闭面板后继续生效':'需在星轨窗口确认';
      const footnote=span('sb-scope',status);
      v.foot.append(footnote);
      if(on){
        const stop=button('sb-action sb-stop','',()=>{if(stop.isConnected)submit('stop')},verifying?'停止复核':isSmart||repeat?'停止守护':'停用备用');
        stop.id='sbStop';stop.disabled=!!pending&&pending!=='try';
        v.foot.append(stop);
        if(!isSmart){
          const check=button('sb-action sb-try','',()=>submit('try'),cooling(x)?'冷却中':phase(x)==='checking'?'检查中…':'立即检查主线');
          check.id='sbTry';
          check.title=cooling(x)?'冷却结束后可再次检查':'检查主线是否正常，达到故障条件时会自动尝试备用';
          check.disabled=!!guard||!!pending||checking||cooling(x);
          v.foot.append(check);
          if(cooling(x)&&!masked())countdown(check,x.remainingMs);
        }
      }else{
        const cancel=button('sb-action','',done,'取消');
        const arm=button('sb-action sb-primary','',()=>submit('arm'),repeat?'开启守护':'确认并开启');
        arm.id='sbArm';arm.disabled=!!pending||!!guard||!list[0];
        arm.setAttribute('aria-haspopup','dialog');
        v.foot.append(cancel,arm);
      }
      if(previous!=null||mayRestore){
        const target=document.getElementById(previous!=null?'sbSlot'+previous:focus);
        (target&&v.dialog.contains(target)&&!target.disabled?target:v.close).focus({preventScroll:true});
      }
    }
    function pick(index){
      if(!current()||blocked()||v.pending||enabled(c.state.standby)||index===1&&!v.picks[0])return;
      v.warning='';v.rendered='';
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
      const list=el('div','sb-results');
      list.id='sbNodes';list.setAttribute('role','group');list.setAttribute('aria-label','节点列表');
      const count=span('sb-count');count.setAttribute('role','status');
      const prev=button('sb-action','',()=>page(-1),'上一页');
      const next=button('sb-action','',()=>page(1),'下一页');
      const picker=v.picker={index,sel,filter,list,count,prev,next,page:0,rows:[],filtered:[],waiting:false};
      frame();note();
      v.body.replaceChildren(fields,list);v.body.scrollTop=0;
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
      search();return true;
    }
    function search(){
      if(!browsing()||v.picker.waiting||v.picker.requestId!==0)return;
      const p=v.picker;
      if(p.failed)return;
      const terms=p.filter.value.split(/\s+/).filter(Boolean).map(searchText);
      p.filtered=terms.length?p.rows.filter(n=>terms.every(t=>n.search.includes(t))):p.rows;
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
    return {sync,receive};
  }
  return {attach};
})();
