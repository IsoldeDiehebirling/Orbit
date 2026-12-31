'use strict';
// All paths, file identities, revalidation and the final confirmation live in
// the native host. The page sends only a one-use scan token and an opaque ID.
window.PrismStorage=({root,post,icon,make,art,dark,schedule})=>{
  const sheet=make('dialog','pm-storage');
  sheet.setAttribute('aria-labelledby','psv-title');
  sheet.innerHTML=`
    <header class="psv-head">
      <h2 id="psv-title" tabindex="-1" autofocus>版本与存储</h2>
      <button type="button" class="psv-refresh" aria-label="重新扫描">${icon('repeat',16)}<span>重新扫描</span></button>
      <button type="button" class="psv-close" aria-label="关闭版本与存储">${icon('close',16)}</button>
    </header>
    <div class="psv-scroll">
      <div class="psv-status" role="status" aria-atomic="true"></div>
      <div class="psv-announcement" role="status" aria-atomic="true"></div>
      <div class="psv-report" hidden>
        <div class="psv-overview">
          <img class="psv-logo" data-brand alt="" draggable="false">
          <div class="psv-app"><strong></strong><span></span></div>
          <div class="psv-total"><strong></strong><span>已统计占用</span></div>
        </div>
        <div class="psv-bar" aria-hidden="true"></div>
        <div class="psv-legend"></div>
        <section aria-labelledby="psv-versions">
          <div class="psv-toolbar">
            <div class="psv-heading">
              <h3 id="psv-versions">其他版本</h3>
              <span class="psv-estimate" aria-live="polite"></span>
            </div>
            <button type="button" role="switch" class="psv-keep" aria-checked="true">
              保留上个版本<span class="pm-switch" aria-hidden="true" aria-checked="true"></span>
            </button>
          </div>
          <div class="psv-list psv-rows"></div>
        </section>
        <section aria-labelledby="psv-caches">
          <div class="psv-toolbar">
            <h3 id="psv-caches">更新缓存</h3>
            <button type="button" class="psv-details" aria-controls="psv-policy" aria-expanded="false">清理范围与备份</button>
          </div>
          <div class="psv-list psv-cache"></div>
          <div id="psv-policy" hidden>
            <p class="psv-package-scope"></p>
            <p class="psv-reserved"></p>
            <p class="psv-backup">安装时备份的桌面快捷方式保存在这里，清理缓存会保留这些备份。</p>
            <code>%LOCALAPPDATA%\\Orbit5Shortcuts\\Previous</code>
          </div>
        </section>
        <p class="psv-note"></p>
      </div>
      <div class="psv-review" hidden>
        <span class="psv-mark"></span>
        <h3 id="psv-question"></h3>
        <p id="psv-scope"></p>
        <p id="psv-effect"></p>
        <div class="psv-actions">
          <button type="button" class="psv-cancel">取消</button>
          <button type="button" class="psv-confirm"></button>
        </div>
      </div>
    </div>`;
  root.append(sheet);
  const find=s=>sheet.querySelector(s),heading=find('h2'),scroll=find('.psv-scroll'),
    report=find('.psv-report'),review=find('.psv-review'),status=find('.psv-status'),
    refresh=find('.psv-refresh'),keep=find('.psv-keep'),rows=find('.psv-rows'),cache=find('.psv-cache'),
    details=find('.psv-details'),policy=find('#psv-policy'),
    confirm=find('.psv-confirm'),cancel=find('.psv-cancel'),bar=find('.psv-bar'),legend=find('.psv-legend');
  const trash='<svg class="pm-icon" width="27" height="27" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linejoin="round" stroke-linecap="round" aria-hidden="true"><path d="M3.5 6h17M9 5.5V4a1.5 1.5 0 0 1 1.5-1.5h3A1.5 1.5 0 0 1 15 4v1.5M5.5 6l1.2 13.5a2.1 2.1 0 0 0 2.2 2h6.2a2.1 2.1 0 0 0 2.2-2L18.5 6M10 10v7m4-7v7"/></svg>';
  const reason={running:'正在运行',login:'登录时启动',unknown:'版本未核实',changed:'文件有变化',
    newer:'较新版本',busy:'正在使用',protected:'受保护',portable:'便携版'};
  const desktop={current:'桌面「星轨」指向此版本',versioned:'带版本号的桌面备用入口指向此版本',other:'桌面「星轨」指向其他位置',
    missing:'未找到桌面「星轨」入口',unknown:'暂时无法核对桌面入口'};
  const errors={busy:'请回到主窗口，等其他操作完成后重新扫描。',protected:'此项目受保护，请重新扫描。',
    window:'请回到星轨主窗口后重新扫描。',
    stale:'本次扫描已过期，请重新扫描。',changed:'本机文件已有变化，请重新扫描。',
    cancelled:'操作已取消。重新扫描后可继续管理。',empty:'没有可清理的更新缓存。请重新扫描。',
    invalid:'无法核对扫描结果，请重新扫描。',unavailable:'暂时无法读取版本信息，请在主窗口重新扫描。',
    failed:'未能完成操作。请确认文件未被占用，再重新扫描。'};
  const iconBox=(g,size=18)=>{const s=make('span','psv-symbol');s.innerHTML=icon(g,size);return s};
  const count=n=>Number.isSafeInteger(n)&&n>=0;
  const token=s=>typeof s==='string'&&/^[0-9a-f]{32}$/.test(s);
  const version=s=>typeof s==='string'&&s.length<=17&&/^[1-9]\d{0,4}(?:\.(?:0|[1-9]\d{0,4})){2}$/.test(s)&&
    s.split('.').every((n,i)=>Number(n)<65535&&(i!==0||Number(n)>=5));
  // The two historical archives remain separate. All later signed releases
  // share the stable7 archive, including versions with multiple major digits.
  const channel=v=>Math.min(7,Number(v.split('.')[0]));
  const order=v=>v.split('.').reduce((n,x)=>n*65536+Number(x),0);
  const versionList=(values,max)=>Array.isArray(values)&&values.length<=max&&
    values.every(version)&&new Set(values).size===values.length;
  const lookup=(map,key,otherwise)=>typeof key==='string'&&Object.hasOwn(map,key)?map[key]:otherwise;
  const size=n=>{
    if(!n)return '0 B';
    const i=Math.min(Math.floor(Math.log(n)/Math.log(1024)),5);
    return Number((n/1024**i).toFixed(2))+' '+['B','KiB','MiB','GiB','TiB','PiB'][i];
  };
  function valid(d){
    if(!d||!token(d.snapshot)||!count(d.expiresAt)||!version(d.current)||!Array.isArray(d.versions)||
      d.versions.length>128||!d.versions.every(v=>v&&token(v.id)&&version(v.version)&&count(v.bytes)&&
        typeof v.current==='boolean'&&typeof v.previous==='boolean'&&typeof v.verified==='boolean'&&typeof v.canUninstall==='boolean'&&
        v.current===(v.version===d.current)&&!(v.previous&&v.current)&&
        (!(v.canUninstall||v.previous)||v.verified&&order(v.version)<order(d.current))&&
        (!v.canUninstall||v.reason===''))||
      d.versions.filter(v=>v.current).length!==1||d.versions.filter(v=>v.previous).length>1||
      (d.desktopVersion!=null&&!d.versions.some(v=>v.version===d.desktopVersion&&v.verified&&!v.canUninstall))||
      new Set(d.versions.map(v=>v.id)).size!==d.versions.length||
      new Set(d.versions.map(v=>v.version)).size!==d.versions.length)return false;
    const c=d.cache;
    // 5.3 snapshots only included totals. Newer hosts also report verified
    // local channel heads and the distinct candidate versions, never paths.
    if(!c||![c.count,c.bytes,c.archived,c.staged,c.archivedBytes,c.stagedBytes,c.skipped].every(count)||c.count>16)return false;
    if(c.channels!==undefined&&(!versionList(c.channels,3)||new Set(c.channels.map(channel)).size!==c.channels.length))return false;
    if(c.unavailable!==undefined&&(!Array.isArray(c.unavailable)||c.unavailable.length>3||
      new Set(c.unavailable).size!==c.unavailable.length||
      c.unavailable.some(n=>![5,6,7].includes(n)||c.channels?.some(v=>channel(v)===n))))return false;
    if(c.versions!==undefined&&(!versionList(c.versions,c.count)||!!c.versions.length!==!!c.count||
      c.versions.some(v=>order(v)>=order(d.current)||d.versions.some(r=>r.version===v&&(r.previous||!r.canUninstall))||
        c.unavailable?.includes(channel(v))||c.channels?.some(head=>channel(head)===channel(v)&&order(v)>=order(head)))))return false;
    return (
      c.archived+c.staged===c.count&&c.archivedBytes+c.stagedBytes===c.bytes&&
      !!c.archived===!!c.archivedBytes&&!!c.staged===!!c.stagedBytes&&
      count(d.versions.reduce((n,v)=>n+v.bytes,c.bytes)));
  }
  let capable=false,foreground=false,visible=false,request=0,waiting=null,timer=0,expiry=0;
  let data=null,choice=null,keepLast=true,restore=null;
  const active=()=>visible&&capable&&foreground&&!root.hidden&&!document.hidden&&sheet.open;
  const fresh=()=>data&&Date.now()<data.expiresAt;
  const allowed=v=>v&&v.canUninstall&&v.verified&&!v.current&&v.reason===''&&!(v.previous&&keepLast);
  function message(tone,title,detail=''){
    status.replaceChildren();status.dataset.tone=tone;
    if(!title)return;
    const text=make('div');text.append(make('b','',title));
    if(detail)text.append(make('p','',detail));
    status.append(iconBox(tone==='busy'?'repeat':tone==='good'?'tick':'info'),text);
  }
  function showReview(on){
    review.hidden=!on;report.hidden=on||!data;refresh.hidden=status.hidden=on;
    sheet.setAttribute('aria-labelledby',on?'psv-question':'psv-title');
    if(on)sheet.setAttribute('aria-describedby','psv-scope psv-effect');
    else sheet.removeAttribute('aria-describedby');
    sheet.dataset.review=on?'1':'0';
  }
  function discard(){
    clearTimeout(timer);clearTimeout(expiry);waiting=choice=data=null;keepLast=true;
    policy.hidden=true;details.setAttribute('aria-expanded','false');
    showReview(false);refresh.disabled=false;sheet.removeAttribute('aria-busy');
    for(const n of [bar,legend,rows,cache,status,find('.psv-announcement'),find('.psv-mark')])n.replaceChildren();
    for(const n of ['.psv-app strong','.psv-app span','.psv-total strong','.psv-note','.psv-estimate','.psv-package-scope','.psv-reserved',
      '#psv-question','#psv-scope','#psv-effect'])find(n).textContent='';
  }
  function problem(code){
    discard();scroll.scrollTop=0;
    message(code==='cancelled'?'neutral':'warn',lookup(errors,code,errors.failed));
    refresh.focus({preventScroll:true});
  }
  function segment(key,label,n,total,measured=true){
    if(n){
      const segment=make('span','psv-'+key);
      segment.style.flexGrow=String(n/total);bar.append(segment);
    }
    const entry=make('div','psv-'+key);
    entry.append(make('span','',label),make('b','',measured?size(n):'未计入'));legend.append(entry);
  }
  function drawVersions(){
    keep.setAttribute('aria-checked',String(keepLast));keep.firstElementChild.setAttribute('aria-checked',String(keepLast));
    const other=data.versions.filter(v=>!v.current);
    keep.hidden=!other.some(v=>v.previous&&v.canUninstall&&v.verified&&!v.reason);
    const removable=other.filter(allowed).reduce((n,v)=>n+v.bytes,0);
    find('.psv-estimate').textContent=removable?'可卸载 '+size(removable):'';
    const partial=data.limited||data.cache.skipped||data.versions.some(v=>!v.bytes);
    const unavailable=data.cache.unavailable;
    find('.psv-note').textContent=(!keepLast?'重新扫描后会恢复上个版本的保护。':'')+
      (unavailable?.length?unavailable.map(n=>n===7?'7 及后续版本':n+' 系列').join('、')+'更新文件未能核实，已保留。':partial?'部分文件未计入。':'')+
      '仅统计程序和可清缓存。卸载或清理会保留订阅和配置。';
    rows.replaceChildren();
    if(!other.length)rows.append(make('p','psv-empty','未发现其他安装版本'));
    for(const v of other){
      const r=make('div','psv-row'),identity=make('div','psv-identity');
      identity.append(iconBox('clock'),make('b','','星轨 '+v.version));
      r.append(identity,make('span','psv-amount',v.bytes?size(v.bytes):'未计入'));
      if(allowed(v)){
        const b=make('button','psv-action','卸载…');b.type='button';
        b.setAttribute('aria-label','卸载星轨 '+v.version);
        b.onclick=()=>ask('uninstall',b,v);r.append(b);
      }else{
        const protectedLast=v.previous&&keepLast&&v.canUninstall&&v.verified&&!v.reason;
        r.append(make('span',protectedLast?'psv-retained':'psv-reason',
          protectedLast?'已保留':lookup(reason,v.reason,'不可卸载')));
      }
      rows.append(r);
    }
  }
  function cacheInfo(c){
    return [c.archived&&c.archived+' 个旧版安装包',c.staged&&c.staged+' 个超过 24 小时的暂存文件'].filter(Boolean).join('和 ');
  }
  function drawCache(c){
    cache.replaceChildren();
    const scope=c.count?(c.versions?.length?'本次涉及 '+c.versions.join('、')+'。':'')+
      '仅清理已被替换的安装包和超过 24 小时的完整下载暂存。':'未发现符合清理条件的旧安装包或下载暂存。';
    find('.psv-package-scope').textContent=scope+(c.skipped?'另有 '+c.skipped+' 项未计入清理范围。':'');
    find('.psv-reserved').textContent='保留各频道最新安装包'+
      (c.channels?.length?'（'+c.channels.join('、')+'）':'')+'和回退版本的安装包。';
    if(!c.count){cache.append(make('p','psv-empty','暂无可清理的更新缓存'));return}
    const r=make('div','psv-row'),desc=make('div','psv-breakdown'),b=make('button','psv-action','清理…');
    if(c.archived)desc.append(make('span','',c.archived+' 个旧版安装包 · '+size(c.archivedBytes)));
    if(c.staged)desc.append(make('span','',c.staged+' 个过期下载暂存文件 · '+size(c.stagedBytes)));
    b.type='button';b.setAttribute('aria-label','清理更新缓存 '+size(c.bytes));b.onclick=()=>ask('clean',b);
    r.append(iconBox('download'),desc,b);cache.append(r);
  }
  function draw(d){
    data=d;keepLast=true;
    if(!fresh()){problem('stale');return}
    const current=d.versions.find(v=>v.current),others=d.versions.filter(v=>!v.current);
    const newer=others.some(v=>v.reason==='newer'),old=others.reduce((n,v)=>n+v.bytes,0),total=current.bytes+old+d.cache.bytes;
    find('.psv-logo').src=art.logo(dark());
    find('.psv-app strong').textContent='星轨 '+d.current+(current.reason==='portable'?' · 便携版':'');
    find('.psv-app span').textContent=d.desktopVersion&&d.desktopVersion!==d.current?
      '桌面「星轨」指向 '+d.desktopVersion+(d.desktop==='versioned'?'，备用入口指向此版本':''):
      lookup(desktop,d.desktop,desktop.unknown);
    find('.psv-app span').classList.toggle('psv-attention',d.desktop!=='current');
    find('.psv-total strong').textContent=total?size(total):'—';
    bar.hidden=!total;
    segment('live','当前版本',current.bytes,total,!!current.bytes);
    segment('old',newer?'其他版本':'旧版本',old,total,!others.length||!!old);
    segment('free','可清缓存',d.cache.bytes,total);
    find('#psv-versions').textContent=newer?'其他版本':'旧版本';
    drawVersions();drawCache(d.cache);
    if(!status.childElementCount)find('.psv-announcement').textContent='扫描完成。'+
      (total?'已统计占用 '+size(total)+'。':'')+(d.cache.count?'可清理 '+size(d.cache.bytes)+' 缓存。':'暂无可清理的缓存。');
    report.hidden=false;scroll.scrollTop=0;
    expiry=setTimeout(()=>{if(sheet.open&&data===d)problem('stale')},Math.max(1,Math.min(300000,d.expiresAt-Date.now())));
  }
  function ask(action,button,v){
    if(!active()||waiting||choice||button.disabled||!sheet.contains(button))return;
    if(!fresh()){problem('stale');return}
    const clean=action==='clean',c=data.cache;
    if(clean?!c.count:!data.versions.includes(v)||!allowed(v))return;
    choice={action,button,v,top:scroll.scrollTop};
    showReview(true);scroll.scrollTop=0;
    find('.psv-mark').innerHTML=clean?trash:icon('stack',27);
    find('#psv-question').textContent=clean?'清理 '+size(c.bytes)+' 更新缓存？':'卸载星轨 '+v.version+'？';
    find('#psv-scope').textContent=clean?'将删除 '+cacheInfo(c)+'。'+(c.versions?.length?'涉及 '+c.versions.join('、')+'。':'')+
      (c.archived?'离线重装需另备安装包。':'此操作无法撤销。'):
      '此版本占用 '+size(v.bytes)+'。'+(v.previous?'这是上一个可回退版本，卸载后需重新安装才能使用。':'卸载器会请你再次确认。');
    find('#psv-effect').textContent=clean?'保留已安装的程序、订阅和配置。各频道最新安装包和回退版本的安装包也会保留。':
      '保留当前版本、订阅和配置。配套的 TUN 服务需单独管理。';
    confirm.textContent=clean?'确认清理':'打开卸载器';
    cancel.focus({preventScroll:true});
  }
  function back(){
    const target=choice;choice=null;showReview(false);
    scroll.scrollTop=target.top;target.button.focus({preventScroll:true});
  }
  function submit(){
    if(!choice||waiting||!active())return;
    const {action,v}=choice;
    if(!fresh()){problem('stale');return}
    const payload={snapshot:data.snapshot,confirmed:true};
    if(action==='uninstall'){
      if(!data.versions.includes(v)||!allowed(v))return;
      payload.id=v.id;payload.keepPrevious=keepLast;
    }else if(!data.cache.count)return;
    send(action,payload);
  }
  function send(action,extra={}){
    if(waiting||!active())return;
    discard();scroll.scrollTop=0;heading.focus({preventScroll:true});
    const requestId=++request,scan=action==='scan';
    waiting={requestId,action};refresh.disabled=true;sheet.setAttribute('aria-busy','true');
    message('busy',scan?'正在扫描本机版本和更新缓存…':action==='clean'?'正在核对更新缓存…':'正在核对卸载程序…',
      scan?'只读取本机状态，不会自动删除文件。':'关闭页面不会取消已确认的操作。');
    timer=setTimeout(()=>{
      if(!sheet.open||waiting?.requestId!==requestId)return;
      discard();message('warn',scan?'扫描超时，请重新扫描。':'暂未收到操作结果。请检查确认窗口，再重新扫描。');
      refresh.focus({preventScroll:true});
    },scan?30000:120000);
    post({type:'storage',action,requestId,...extra});
  }
  function handle(m){
    if(m?.type==='windowState'){
      capable=m.storage===true;foreground=!m.hidden&&!m.compact&&!m.fullscreen;
      if(sheet.open&&(!capable||!foreground))dismiss(false);
      return false;
    }
    if(m?.type!=='storageResult')return false;
    if(!active()||!waiting||waiting.requestId!==m.requestId||waiting.action!==m.action)return true;
    const {action}=waiting;discard();
    if(action==='uninstall'&&m.ok===true&&m.launched===true){
      message('neutral','已打开卸载器','请在卸载器中完成或取消操作，再重新扫描查看结果。');
      refresh.focus({preventScroll:true});return true;
    }
    if(action==='uninstall'||(m.ok!==true&&!(action==='clean'&&m.code==='partial'))){
      problem(m.code);return true;
    }
    if(action==='clean'){
      if(!count(m.freedBytes)){problem('invalid');return true}
      const partial=m.code==='partial';
      message(partial?'warn':'good','已清理 '+size(m.freedBytes),
        (partial?'有部分文件未清理。':'')+(!m.data?'重新扫描可查看最新占用。':''));
      if(!m.data){refresh.focus({preventScroll:true});return true}
    }
    if(!valid(m.data))problem('invalid');else draw(m.data);
    return true;
  }
  function dismiss(backToButton=true){
    if(sheet.open)sheet.close();
    discard();
    if(backToButton)(restore?.isConnected?restore:root.querySelector('.pm-screen [data-act=storage]'))?.focus({preventScroll:true});
    restore=null;schedule('storage');
  }
  function open(){
    if(!visible||!capable||!foreground||document.hidden||root.hidden||document.querySelector('dialog[open]'))return;
    restore=document.activeElement;sheet.showModal();send('scan');schedule('storage');
  }
  function sync(allowed){
    visible=allowed;
    if(sheet.open&&!active())dismiss(false);
    else if(sheet.open&&data&&!fresh())problem('stale');
  }
  function escape(e){
    e.preventDefault();
    if(e.repeat)return;
    if(choice)back();else dismiss();
  }
  // WebView can make repeated native dialog cancellations non-cancelable.
  // Handle Escape on the dialog itself so the first press returns to the list.
  sheet.addEventListener('keydown',e=>{if(e.key==='Escape'&&!e.isComposing)escape(e)});
  sheet.addEventListener('cancel',escape);
  sheet.addEventListener('close',()=>{if(!sheet.open&&restore)dismiss(false)});
  sheet.addEventListener('click',e=>{
    e.stopPropagation();
    if(e.target!==sheet)return;
    const r=sheet.getBoundingClientRect();
    if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom){if(choice)back();else dismiss()}
  });
  keep.onclick=()=>{
    if(!active()||choice||waiting||keep.hidden)return;
    if(!fresh()){problem('stale');return}
    keepLast=!keepLast;drawVersions();
  };
  details.onclick=()=>{
    if(!active()||choice||waiting)return;
    if(!fresh()){problem('stale');return}
    policy.hidden=!policy.hidden;details.setAttribute('aria-expanded',String(!policy.hidden));
    if(!policy.hidden)scroll.scrollTop=scroll.scrollHeight;
  };
  find('.psv-close').onclick=()=>dismiss();
  refresh.onclick=()=>{if(!choice)send('scan')};
  confirm.onclick=e=>{if(e.detail<2)submit()};
  cancel.onclick=()=>{if(choice)back()};
  return {open,sync,handle,available:()=>capable};
};
