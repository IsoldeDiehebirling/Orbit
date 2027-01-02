'use strict';
// The host alone decides trust, eligibility, dates and which package may run.
window.PrismUpdates=({root,post,icon,make,art,dark,notify,schedule})=>{
  const sheet=make('dialog','pm-updater'),prefs=root.querySelector('.pm-preferences');
  sheet.setAttribute('aria-labelledby','pm-up-title');
  sheet.setAttribute('aria-describedby','pm-up-detail');
  sheet.innerHTML=`
    <div class="pm-up-content">
      <button type="button" class="pm-up-x" data-up="close" aria-label="关闭软件更新">${icon('close',16)}</button>
      <div class="pm-up-sky" aria-hidden="true">
        <span class="pm-up-ring"></span><span class="pm-up-ring"></span>
        <img data-brand alt="" draggable="false">
      </div>
      <h2 id="pm-up-title" tabindex="-1" autofocus aria-live="polite" aria-atomic="true"></h2>
      <p id="pm-up-detail" class="pm-up-detail"></p>
      <div class="pm-up-notes" hidden><h3></h3><ul></ul></div>
      <div class="pm-up-source" hidden>
        <label for="pm-up-address">HTTPS 发布地址</label>
        <input id="pm-up-address" type="url" autocomplete="off" autocorrect="off" spellcheck="false" maxlength="1024" placeholder="留空使用本机更新" />
        <p>星轨官方源支持跨版本升级。自定义地址验证签名后才会保存。</p>
        <button type="button" data-up="official">使用 GitHub 官方源</button>
        <button type="button" data-up="local">使用本机更新</button>
      </div>
      <div class="pm-up-progress" hidden>
        <progress max="100" aria-label="软件更新进度"></progress>
        <div><span></span><b></b></div>
      </div>
      <p class="pm-up-message" role="status" aria-live="polite"></p>
      <div class="pm-up-actions">
        <button type="button" class="pm-up-primary" data-up="primary"></button>
        <button type="button" class="pm-up-later" data-up="later"></button>
      </div>
      <div class="pm-up-links">
        <button type="button" data-up="again">检查更新</button>
        <button type="button" data-up="source">更新来源</button>
      </div>
    </div>`;
  root.append(sheet);
  const pick=s=>sheet.querySelector(s),cmd=a=>pick('[data-up="'+a+'"]');
  const detail=pick('.pm-up-detail'),message=pick('.pm-up-message'),title=pick('h2'),box=pick('.pm-up-notes'),
    list=pick('ul'),source=pick('.pm-up-source'),address=pick('input'),progress=pick('.pm-up-progress'),
    bar=pick('progress'),primary=cmd('primary'),later=cmd('later'),links=pick('.pm-up-links');
  const titles={idle:'软件更新',current:'已是最新版本',available:'发现新版本',checking:'正在检查更新',
    downloading:'正在下载',verifying:'正在验证安装包',installing:'正在安装',installed:'新版已就绪',
    restarting:'正在重新打开',error:'更新未完成'};
  const stateBusy=phase=>['checking','downloading','verifying','installing','restarting'].includes(phase);
  let state={current:'7.8.32',phase:'idle'},capable=false,eligible=false,home=false,visited=false,requested=false;
  let row=null,sub=null,manual=false,editing=false,saving=false,waiting=false,seen='',notice='',operation='';
  let lastNotes='',frame=0,day='',ackFrame=0,pressed='';
  // Once the native journal has announced itself, offers are messages. Only
  // the desktop host can correlate an offered version with its actual entry.
  let inbox=false,delivered='',receipt='',lastReceipt='';
  const localDate=()=>new Date().toDateString();
  const text=(el,value)=>{if(el.textContent!==value)el.textContent=value};
  const send=(action,extra={})=>{if(capable)post({type:'appUpdate',action,...extra})};
  const size=n=>n<1048576?Math.max(1,Math.round(n/1024))+' KB':(n/1048576).toFixed(1)+' MB';
  const displayed=()=>eligible&&!document.hidden&&!root.hidden&&root.getClientRects().length>0;
  // The native host owns calendar dates, including timezone changes and sleep.
  const impression=()=>(state.offerDay||localDate())+' '+state.version;
  const pending=()=>state.offer&&state.phase==='available'&&state.version&&seen!==impression();
  // Version numbers come from the host. This affects copy only, never eligibility.
  const major=v=>String(v||'').split('.')[0];
  const transition=()=>state.current&&state.version&&major(state.current)!==major(state.version);
  const intent=()=>[operation,state.version,state.url].join('\n');
  const setText=(el,value)=>{el.hidden=!value;if(value)text(el,value)};
  function labels(){
    const {version,phase}=state;
    const has=capable&&!!version;
    prefs.classList.toggle('pm-update-dot',has);
    if(has)prefs.setAttribute('aria-label','设置，星轨 '+version+' '+(stateBusy(phase)?titles[phase]:
      phase==='error'?'更新未完成':phase==='installed'?'已安装，重新打开即可使用':'可更新'));
    else prefs.removeAttribute('aria-label');
    if(!row?.isConnected)return;
    row.hidden=!capable||row.hasAttribute('data-filtered');
    if(!capable)return;
    const summary=stateBusy(phase)?titles[phase]:phase==='error'?'更新未完成':has?
      (phase==='installed'?version+' 已就绪，重新打开':version+' 可更新'):phase==='current'?'已是最新版本':'星轨 '+state.current;
    text(sub,summary);sub.classList.toggle('pm-update-available',has);
    row.setAttribute('aria-label','软件更新，'+summary);
  }
  function settings(button){
    row=button;sub=make('span','pm-settingval pm-ell');row.insertBefore(sub,row.lastChild);
    row.setAttribute('aria-haspopup','dialog');labels();
  }
  function render(){
    labels();
    if(!sheet.open)return;
    const {phase,version,current,bytes,received,lastChecked,failedStep,saveFailed,url}=state;
    const busy=stateBusy(phase),canInstall=phase==='available'||(phase==='error'&&failedStep==='install'&&version);
    const downloading=phase==='downloading',done=phase==='installed',showNotes=!editing&&canInstall&&state.notes?.length;
    const error=phase==='error',upgrade=transition(),target=version&&(canInstall||done||busy&&phase!=='checking');
    const info=target?'星轨 '+(upgrade?current+' → ':'')+version+(bytes&&!done?'  ·  '+size(bytes):''):'星轨 '+current;
    sheet.dataset.phase=editing?'source':phase;
    text(title,editing?'更新来源':error&&failedStep==='check'?'未能检查更新':titles[phase]||'软件更新');
    const channel=url?(url===state.official?'GitHub 官方源':'在线更新'):'本机更新';
    text(detail,editing?'当前使用'+channel:info);
    detail.classList.toggle('pm-up-major',!!(target&&upgrade&&!editing));
    box.hidden=!showNotes;
    if(showNotes){
      text(pick('h3'),state.title||'本次更新');
      const id=JSON.stringify(state.notes);
      if(lastNotes!==id){
        lastNotes=id;list.replaceChildren();list.scrollTop=0;
        for(const note of state.notes){
          const li=make('li'),check=make('span');
          check.innerHTML=icon('tick',12);li.append(check,make('span','',String(note)));list.append(li);
        }
      }
    }
    source.hidden=!editing;
    address.disabled=saving;cmd('local').disabled=saving;
    cmd('official').hidden=!state.official;cmd('official').disabled=saving;
    progress.hidden=editing||!['downloading','verifying','installing'].includes(phase);
    if(!progress.hidden){
      const percent=bytes?Math.min(100,Math.max(0,Math.floor(100*(received||0)/bytes))):0;
      if(downloading)bar.value=percent;else bar.removeAttribute('value');
      text(pick('.pm-up-progress span'),downloading?(received?size(received):'0 KB')+' / '+size(bytes):
        phase==='verifying'?'正在核对文件和版本':'安装完成后不会自动重启');
      text(pick('.pm-up-progress b'),downloading?percent+'%':'');
    }
    let tip=editing?(saving?'正在验证更新来源…':error&&failedStep==='source'?state.message:''):state.message||'';
    if(!tip&&!editing){
      if(phase==='current'||phase==='idle')tip=channel+(lastChecked?'  ·  上次检查 '+lastChecked:'');
      else if(canInstall)tip=upgrade?'可直接升级，保留现有配置。安装后再选择何时重启星轨。':'保留当前配置，安装后可自行选择重启时间。';
      else if(downloading||phase==='verifying'||phase==='installing')tip='可继续使用星轨，在「设置 → 软件更新」查看进度。';
      else if(phase==='restarting')tip='正在安全关闭当前窗口…';
    }
    if(done&&!editing)tip=(tip==='新版已安装，重新打开即可使用。'?'':tip)+'重新打开星轨时，当前连接会短暂中断。';
    if(saveFailed&&!editing)tip+=' 无法保存更新记录，请检查本机写入权限。';
    setText(message,notice||tip);message.classList.toggle('pm-up-error',!!notice||error&&(!editing||failedStep==='source')||!!saveFailed);
    operation=editing?'source':downloading?'cancel':busy?'':done?'restart':canInstall?'install':'check';
    const main=editing?(saving?'正在验证…':'保存并检查'):downloading?(state.cancelling?'正在取消…':'取消下载'):
      busy?'':done?'重新打开新版':canInstall?(error?'重新安装':'立即更新'):error?'重新检查':'检查更新';
    const secondary=editing?'返回':busy?'在后台继续':done?'稍后打开':canInstall?(manual?'稍后更新':'稍后提醒'):'完成';
    setText(primary,main);primary.disabled=waiting||saving||!!state.cancelling||!operation;
    primary.classList.toggle('pm-up-cancel',downloading);
    setText(later,secondary);later.disabled=editing&&saving;
    links.hidden=!manual||editing||busy;
    cmd('again').disabled=cmd('source').disabled=waiting||saving;
    cmd('again').hidden=!canInstall&&!done;
    cmd('source').title=url?'已连接在线更新来源':'当前使用本机更新';
  }
  function markShown(){
    if(editing||!displayed()||!homeWindow||!pending())return;
    if(inbox){
      if(!receipt||receipt===lastReceipt||delivered!==state.version)return;
      if(!sheet.open&&(!home||document.querySelector('dialog[open]')))return;
      lastReceipt=receipt;
    }else if(!sheet.open)return;
    const key=impression();
    if(seen===key)return;
    seen=key;send('seen',{version:state.version});
  }
  function afterPaint(){
    if(ackFrame)return;
    ackFrame=requestAnimationFrame(()=>{ackFrame=requestAnimationFrame(()=>{ackFrame=0;markShown()})});
  }
  function dismiss(record=true){
    if(record)markShown();
    cancelAnimationFrame(ackFrame);ackFrame=0;
    if(sheet.open)sheet.close();
    editing=false;notice='';address.value='';pressed='';
  }
  function open(manually=true){
    if(!capable||!displayed()||sheet.open||document.querySelector('dialog[open]'))return;
    manual=manually;editing=false;notice='';
    pick('img').src=art.logo(dark());sheet.showModal();render();title.focus({preventScroll:true});sheet.scrollTop=0;list.scrollTop=0;
    // After two rendered frames the window is still visible and the sheet
    // has actually been painted. A hidden WebView never consumes the day.
    afterPaint();
    if(manual&&state.phase==='idle')send('check');
  }
  function sync(visible,overview){
    eligible=capable&&visible&&homeWindow;
    home=eligible&&overview;
    if(!eligible){visited=false;if(sheet.open)dismiss(false);return}
    if(!requested){requested=true;send('status')}
    if(!home){visited=false;return}
    if(sheet.open||document.querySelector('dialog[open]'))return;
    if(!visited){
      visited=true;day=localDate();send('appear');
    }
    if(pending()&&!frame)frame=requestAnimationFrame(()=>{
      frame=0;
      if(home&&displayed()&&pending()){
        if(inbox)afterPaint();else open(false);
      }
    });
  }
  function request(action,extra){
    if(waiting)return;
    notice='';waiting=true;render();send(action,extra);
  }
  function act(key){
    if(key==='close'){dismiss();return}
    if(key==='later'){
      if(editing){editing=false;notice='';address.value='';render();cmd('source').focus();afterPaint();return}
      dismiss();return;
    }
    if(key==='source'){
      notice='';editing=true;address.value=state.url||'';render();address.focus();return;
    }
    if(key==='official'||key==='local'){address.value=key==='official'?state.official:'';address.focus();return}
    if(key==='again'){request('check');return}
    if(key!=='primary'||waiting||primary.disabled)return;
    markShown();
    if(operation==='source'){
      saving=true;request('source',{url:address.value.trim(),confirmed:true});return;
    }
    if(operation==='install'||operation==='restart')request(operation,{version:state.version,confirmed:true});
    else if(operation)request(operation);
  }
  // A background result can change a button between pointerdown and click.
  // Never convert that click (or the second click of a double-click) into a
  // different permission, such as restarting after a fast local installation.
  sheet.addEventListener('pointerdown',e=>{pressed=primary.contains(e.target)?intent():''});
  sheet.addEventListener('pointercancel',()=>{pressed=''});
  sheet.addEventListener('keydown',e=>{
    if(e.target===primary&&(e.key==='Enter'||e.key===' ')){
      if(e.repeat)e.preventDefault();else pressed=intent();
    }else pressed='';
  });
  sheet.addEventListener('click',e=>{
    e.stopPropagation();
    const button=e.target.closest('button[data-up]');
    const stale=pressed&&pressed!==intent();pressed='';
    if(button===primary&&(stale||e.detail>1))return;
    if(button&&!button.disabled)act(button.dataset.up);
    if(e.target===sheet){
      const r=sheet.getBoundingClientRect();
      if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)dismiss();
    }
  });
  sheet.addEventListener('cancel',e=>{e.preventDefault();if(!editing||!saving)act('later')});
  address.addEventListener('keydown',e=>{if(e.key==='Enter'&&!e.isComposing){e.preventDefault();act('primary')}});
  window.addEventListener('focus',()=>{if(day!==localDate()){visited=false;schedule('updates')}});
  let homeWindow=false;
  function receive(m){
    if(m?.type==='privacy73'&&Array.isArray(m.data?.messages)&&Array.isArray(m.data.apps)){
      inbox=true;
      if(sheet.open&&!manual)dismiss(false);
      const {messages,updateOffer,updateMessageId}=m.data;
      delivered=typeof updateOffer==='string'?updateOffer:'';
      receipt=typeof updateMessageId==='string'&&updateMessageId&&
        messages.some(x=>x?.kind==='update'&&x.id===updateMessageId)?updateMessageId:'';
      if(pending()){
        if(sheet.open)afterPaint();else schedule('updates');
      }
      return false;
    }
    if(m?.type==='windowState'){
      capable=m.appUpdates===true;
      homeWindow=!m.hidden&&!m.fullscreen;
      if(!capable){requested=false;visited=false}
      labels();return false;
    }
    if(m?.type==='appUpdateBlocked'){
      waiting=false;saving=false;
      if(sheet.open){notice=m.message||'请回到主窗口再试。';render()}
      else if(displayed()&&manual)notify(m.message,'warn');
      return true;
    }
    if(m?.type!=='appUpdateState')return false;
    if(!capable||!m.state||!Object.hasOwn(titles,m.state.phase))return true;
    state=m.state;waiting=false;notice='';
    if(saving&&state.phase!=='checking'){
      saving=false;
      if(state.phase!=='error'){editing=false;address.value=''}
    }
    render();
    if(sheet.open&&pending())afterPaint();
    if(!sheet.open&&pending())schedule('updates');
    return true;
  }
  return {settings,sync,receive,open,available:()=>capable};
};

