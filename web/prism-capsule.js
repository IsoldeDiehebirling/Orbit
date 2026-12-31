'use strict';
// Local, read-only summary. A listening engine does not imply a working route,
// and the configured default route is not proof of a connection's actual exit.
window.PrismCapsule=function({root,icon,action,available}){
  const make=(tag,cls,parent,value)=>{
    const el=document.createElement(tag);el.className=cls;
    if(value)el.textContent=value;
    if(tag==='button')el.type='button';
    parent.append(el);return el;
  };
  const text=(node,value)=>{if(node.textContent!==value)node.textContent=value};
  const glyph=(host,name,size)=>{host.innerHTML=icon(name,size)};
  const tools=root.querySelector('.pm-tools'),slot=document.createElement('div');
  slot.className='pc6-slot';slot.hidden=true;tools.before(slot);
  const control=make('button','pc6-control',slot);
  const sign=make('span','pc6-sign',control),label=make('span','pc6-label',control);
  const arrow=make('span','pc6-arrow',control);glyph(arrow,'down',14);
  const panel=make('div','pc6-sheet',slot);panel.id='pmStatusPanel';panel.hidden=true;
  panel.setAttribute('role','region');panel.setAttribute('aria-label','运行详情');
  control.setAttribute('aria-controls',panel.id);control.setAttribute('aria-expanded','false');
  const title=make('div','pc6-head',panel);
  glyph(make('span','pc6-badge',title),'pulse',20);
  const heading=make('div','pc6-copy',title);
  const headline=make('strong','',heading),detail=make('div','',heading);
  heading.setAttribute('aria-live','polite');heading.setAttribute('aria-atomic','true');
  let lastLinkChange=0;
  function changedLink(){lastLinkChange=Date.now()}
  window.addEventListener('online',changedLink);
  window.addEventListener('offline',changedLink);
  function field(name){
    const row=make('div','pc6-row',panel);
    make('span','',row,name);return make('b','',row);
  }
  const owner=field('系统代理'),port=field('本机端口'),route=field('默认出口');
  const next=make('button','pc6-next',panel);next.hidden=true;
  next.onclick=e=>{
    e.stopPropagation();
    if(!opened||!current?.canCheck||!current.help||held||overlay())return;
    const key=current.help;close(true);action(key,key==='health'?{evidence:'network'}:undefined);
  };
  const buttons=make('div','pc6-buttons',panel);
  function shortcut(key,name,symbol){
    const button=make('button','pc6-link',buttons);glyph(button,symbol,16);button.append(name);
    button.onclick=e=>{e.stopPropagation();close(true);action(key)};
    return button;
  }
  shortcut('activity','网络活动','appgraph');
  const diagnose=shortcut('center','接管与诊断','shield');
  const motions=matchMedia('(prefers-reduced-motion: reduce)');
  const calm=()=>motions.matches||root.dataset.steady==='1';
  const overlay=()=>document.querySelector('dialog[open]')||slot.closest('[inert]');
  let current=null,last=null,flash=null,expiry=0,opened=false,toneKey='',held=false,paused=true,page='';
  // Use real space between the left and right toolbar groups. Never shrink
  // the mode selector, system controls or text to make room for this view.
  const compact=()=>!control.offsetWidth;
  function close(restore=false){
    if(!opened)return;
    opened=false;control.setAttribute('aria-expanded','false');
    panel.hidden=true;
    if(restore&&!overlay())control.focus({preventScroll:true});
  }
  function place(){
    if(!opened)return;
    if(compact()||overlay()){close();return}
    const frame=slot.getBoundingClientRect(),width=panel.offsetWidth;
    const r=root.querySelector('.pm-main').getBoundingClientRect();
    const dx=frame.left+frame.width/2-width/2;
    const left=Math.max(r.left+10,Math.min(dx,r.right-width-10));
    panel.style.left=Math.round(left-frame.left)+'px';
    panel.style.maxHeight=Math.max(100,innerHeight-frame.bottom-24)+'px';
  }
  const observer=new ResizeObserver(place);
  observer.observe(slot);
  window.addEventListener('resize',place);
  function show(){
    if(paused||held||overlay()||compact()||!current)return;
    clearFlash();draw();opened=true;control.setAttribute('aria-expanded','true');
    panel.hidden=false;place();
  }
  control.onclick=e=>{e.stopPropagation();if(opened)close();else show()};
  document.addEventListener('pointerdown',e=>{if(opened&&!slot.contains(e.target))close()},true);
  document.addEventListener('focusin',e=>{if(opened&&!slot.contains(e.target))close()},true);
  document.addEventListener('keydown',e=>{
    if(opened&&e.key==='Escape'&&!e.isComposing&&!document.querySelector('dialog[open]')){
      e.preventDefault();e.stopImmediatePropagation();close(true);
    }else if(e.target===control&&e.key==='ArrowDown'&&!e.altKey&&!e.ctrlKey){
      e.preventDefault();if(!opened)show();if(opened)(next.hidden?buttons.firstChild:next).focus();
    }
  },true);
  function clearFlash(){
    if(expiry)clearTimeout(expiry);
    expiry=0;flash=null;
  }
  // Only animate confirmed changes. No implied latency, bandwidth or uptime.
  function draw(){
    if(!current||paused)return;
    const {status,kind,source,address,line,info,canCheck}=current;
    const display=flash||current,style=display.kind;
    const symbol=style==='wait'?'repair':style==='ok'?'shield':style==='warn'?'info':style==='idle'?'power':'pulse';
    if(toneKey!==symbol){glyph(sign,symbol,19);toneKey=symbol}
    const summary=root.dataset.simple==='1'?({'内核运行中':'连接详情','内核已停止':'连接详情','正在启动内核':'正在连接','正在停止内核':'正在断开','正在切换模式':'正在换方案','正在检查系统代理':'正在连接'})[display.status]||display.status:display.status;
    const changed=label.textContent!==summary;
    if(changed){
      text(label,summary);
      control.setAttribute('aria-label','运行详情，'+summary);
      if(!calm()&&last&&!held){
        label.getAnimations().forEach(a=>a.cancel());
        label.animate([{opacity:0,transform:'translateY(4px)'},{opacity:1,transform:'translateY(0)'}],
          {duration:205,easing:'cubic-bezier(.2,.65,.25,1)'});
      }
    }
    const state=flash?'flash':kind==='wait'?'wait':'default';
    if(slot.dataset.state!==state)slot.dataset.state=state;
    if(slot.dataset.tone!==style)slot.dataset.tone=style;
    text(headline,status);text(detail,info);
    const follow=canCheck&&current.help;
    if(!follow&&document.activeElement===next)control.focus({preventScroll:true});
    next.hidden=!follow;
    text(next,follow==='repair'?'查看网络恢复':follow==='health'?'查看本机网络状态':follow?'打开智能诊断':'');
    text(owner,source);text(port,address);text(route,line);
    if(route.title!==line)route.title=line;
    if(diagnose.hidden===canCheck){
      if(!canCheck&&document.activeElement===diagnose)control.focus({preventScroll:true});
      diagnose.hidden=!canCheck;
    }
  }
  const nativeNotice=document.getElementById('notice');
  function notice(message,kind='ok'){
    if(!current||!message||opened||paused||held||overlay()||compact()||
        (nativeNotice&&!nativeNotice.hidden)||current.kind==='wait'||current.kind==='warn')return false;
    clearFlash();
    flash={status:String(message).trim().slice(0,80),kind:kind==='warn'||kind==='error'?'warn':kind==='ok'?'ok':'live'};
    expiry=setTimeout(()=>{clearFlash();draw()},2200);
    draw();return true;
  }
  // Let the existing notification system retain warnings, undo buttons and
  // accessible live regions. Never show two independent success messages.
  if(nativeNotice)new MutationObserver(()=>{
    if(flash&&!nativeNotice.hidden){clearFlash();draw()}
  }).observe(nativeNotice,{attributes:true,attributeFilter:['hidden']});
  const jobs={start:'正在启动内核',stop:'正在停止内核',pick:'正在切换线路',mode:'正在切换模式',
    takeover:'正在检查系统代理',restore:'正在恢复原代理',refreshProfile:'正在更新订阅',
    applyProfile:'正在应用配置',validate:'正在校验节点',network:'正在核对网络设置',
    retryNetworkRecovery:'正在检查网络',openLibrary:'正在打开代理库',policy:'正在切换策略'};
  const ownership={external:'其他代理生效',owned:'星轨已接管',off:'未开启',recoverable:'待恢复',conflict:'设置已变化',unsupported:'暂不支持接管'};
  // Show only known, local advice. A webview reporting "online" cannot verify a route.
  function advice(n){
    if(n.carried===true)return '上次检查未通过。出口已稳定，请重新核对本机端口和线路。';
    if(n.detail==='未能确认稳定的默认出口。请检查本地网络或稍后重试。')
      return '未找到稳定的网络出口。请连接 Wi-Fi 或网线，网络变化后会重新核对。';
    if(n.detail==='本机混合端口未响应，请检查内核。')
      return '本机端口未响应。请先检查内核状态，暂时不要切换系统代理。';
    if(n.detail==='当前线路未通过 HTTPS 检查。可重新检查或选择备用节点。')
      return '当前线路的 HTTPS 检查未通过。请检查网络，必要时切换线路。';
    return '上次检查未能确认线路可用。请先核对本机网络和内核端口。';
  }
  function summary(s,o){
    const run=s.running,lease=s.lease,network=s.networkRecovery;
    const source=lease==='owned'&&s.trial?.active?'星轨试运行中':ownership[lease]||'待核实';
    const address=run&&Number.isInteger(s.port)&&s.port>0&&s.port<=65535?'127.0.0.1:'+s.port:'—';
    const line=run&&!s.uncertain&&!s.fault&&!o.fault&&!s.libraryClosed?(s.mode==='direct'?'直连':o.selected?o.hero||o.selected:'—'):'—';
    const canCheck=!!(available?.('center')&&!s.testing&&!s.libraryClosed&&!s.fault&&!s.runtimeMissing);
    let status=run?'内核运行中':'内核已停止',kind=run?'live':'idle',help='';
    let info=run?(s.tun?.active?'TUN 已启用':lease==='external'?'星轨尚未接管系统代理':lease==='owned'?'Windows 正在使用星轨':'系统代理状态与内核运行独立'):'启动内核后可使用本机端口';
    const work=jobs[s.operation]||jobs[o.flight]||(o.measuring?'正在测速':'');
    if(s.runtimeMissing||s.libraryClosed||s.fault){
      status=s.runtimeMissing?'离线体验':s.fault?'配置异常':'代理库未打开';
      info=s.runtimeMissing?'运行组件不完整':s.fault?'请检查本机配置':'配置暂未载入';
      kind=s.fault?'warn':'idle';
    }else if(lease==='conflict'||lease==='recoverable'){
      status=lease==='conflict'?'代理设置已变化':'代理待恢复';kind='warn';help='repair';
      info=lease==='conflict'?'Windows 代理已变化。请核对当前设置，再决定是否保留。':'发现上次的代理记录。请先核对原代理，确认后再恢复。';
      if(lease==='conflict'&&s.manualOff&&s.archiveTicket){
        status='系统代理已关闭';
        info=run?'概览点「重新连接」，先确认归档旧记录，再核对新的连接。':'在概览核对代理记录后，可直接点「连接」。';
      }
    }else if(work){status=work;kind='wait';info='等待操作结果'}
    else if(run&&navigator.onLine===false){
      status='本机可能离线';kind='warn';help='health';info='请检查 Wi-Fi 或网线。重新联网后，星轨会自动刷新状态。';
    }else if(run&&(s.uncertain||o.fault)){
      status='状态待核实';kind='warn';help='diagnostics';info='当前出口尚未确认。请检查内核和线路状态。';
    }else if(run&&network?.phase==='paused'&&network?.reason==='suspend'){
      status='等待网络唤醒';kind='wait';info='唤醒后会核对网络出口和本机端口。';
    }else if(run&&network?.available&&['checking','waiting','attention'].includes(network.phase)&&
      (network.phase!=='attention'||!lastLinkChange||network.updatedAt>=lastLinkChange)){
      const waiting=network.phase!=='attention';
      status=waiting?(network.phase==='checking'?'正在检查网络':'等待网络稳定'):'网络待检查';
      info=waiting?window.PrismHealthModel.recoveryStep(network)||'等待本机网络稳定后自动核对。':advice(network);
      kind=waiting?'wait':'warn';help=waiting?'':'health';
    }else if(run&&lease==='owned'&&s.trial?.active){status='代理试运行中'}
    const age=Date.now()-network?.updatedAt;
    const verified=kind==='live'&&!!network?.available&&network.phase==='restored'&&network.generation>0&&
      lease==='owned'&&!s.trial?.active&&s.mode==='global'&&network.updatedAt>=Math.max(s.startedAt,lastLinkChange)&&age>=0&&age<30000;
    if(verified)info='本次检查中，原线路 HTTPS 已通过。';
    return {status,kind,source,address,line,info,canCheck,run,profile:s.profileId,mode:s.mode,selected:s.selected,
      help,verified,epoch:s.epoch,phase:network?.phase,generation:network?.generation};
  }
  function reset(){
    paused=true;held=false;clearFlash();close();last=null;current=null;
    if(!slot.hidden){slot.hidden=true;text(route,'');route.removeAttribute('title');text(label,'');control.removeAttribute('aria-label')}
  }
  function update(s,o={}){
    if(!s||s.parallel||o.paused||o.hidden||document.hidden){reset();return}
    held=!!o.overlay;
    if(held||page!==o.page){close();clearFlash()}
    page=o.page;paused=false;if(slot.hidden)slot.hidden=false;
    current=summary(s,o);
    const c=current,p=last;
    if(p&&(c.status!==p.status||c.line!==p.line||c.mode!==p.mode||c.source!==p.source||
      c.epoch!==p.epoch||c.generation!==p.generation||c.phase!==p.phase||c.verified!==p.verified))clearFlash();
    draw();
    if(p&&c.run!==p.run&&c.run)notice('内核已启动');
    else if(c.verified&&p&&p.epoch===c.epoch&&p.generation===c.generation&&p.profile===c.profile&&
      p.selected===c.selected&&p.mode===c.mode&&p.source===c.source&&['checking','waiting'].includes(p.phase))
      notice('原线路 HTTPS 已通过');
    else if(p&&p.run&&c.run&&c.kind==='live'&&c.mode!=='direct'&&p.mode===c.mode&&p.profile===c.profile&&
      p.selected&&c.selected&&p.selected!==c.selected&&p.line!==c.line&&c.line!=='—')notice('已切换至 '+c.line);
    last=c;
  }
  document.addEventListener('visibilitychange',()=>{if(document.hidden)reset()});
  return {update,notice,reset};
};
