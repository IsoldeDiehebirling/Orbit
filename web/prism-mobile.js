'use strict';
// Both desktop views share one sheet. The native process owns the device,
// transfer and permission record. This page keeps only the current UI projection.
window.PrismMobile=({make,btn,icon,post,client,schedule,host})=>{
  const glyphs={
    wifi:'<path d="M2 8a15.8 15.8 0 0 1 20 0M5.3 11.6a10.6 10.6 0 0 1 13.4 0M8.6 15.3a5.5 5.5 0 0 1 6.8 0" stroke-width="2.1"/><circle cx="12" cy="19" r="1.55" fill="currentColor" stroke="none"/>',
    devices:'<path d="M12 16.7H4.1a2.3 2.3 0 0 1-2.3-2.3V6.3A2.3 2.3 0 0 1 4.1 4h12.6A2.3 2.3 0 0 1 19 6.3M5.8 20h6m-2.7-3.1v3"/><rect x="14.6" y="8.8" width="7.8" height="12.2" rx="2"/><path d="M18 18.7h1"/>',
    scan:'<path d="M3 8V5a2 2 0 0 1 2-2h3m8 0h3a2 2 0 0 1 2 2v3M3 16v3a2 2 0 0 0 2 2h3m8 0h3a2 2 0 0 0 2-2v-3M2.5 12h19M8 8h8M8 16h8"/>',
    cable:'<path d="M6 7h12v5a3 3 0 0 1-3 3H9a3 3 0 0 1-3-3ZM7.5 7V3h9v4M12 15v7m-3-7v3h6v-3"/>',
    remote:'<rect x="2" y="3.8" width="20" height="13.6" rx="2.6"/><path d="M8 21h8m-4-3.5V21M8.6 12.4l3.4-3.2 3.4 3.2"/>',
    pause:'<rect x="5" y="3" width="5" height="18" rx="2" stroke="none" fill="currentColor"/><rect x="14" y="3" width="5" height="18" rx="2" stroke="none" fill="currentColor"/>',
    play:'<path d="M5 4.5a1.6 1.6 0 0 1 2.4-1.4L20 10.6a1.6 1.6 0 0 1 0 2.8L7.4 20.9A1.6 1.6 0 0 1 5 19.5Z" fill="currentColor" stroke="none"/>'
  };
  const glyph=(size=20,name='devices')=>'<svg class="pm-icon" width="'+size+'" height="'+size+'" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round">'+glyphs[name]+'</svg>';
  const mark=(name,size=18)=>Object.hasOwn(glyphs,name)?glyph(size,name):icon(name,size);
  const art=`<svg class="ml-art" aria-hidden="true" viewBox="0 0 238 162" fill="none">
  <defs>
    <linearGradient id="ml-chrome" x2=".75" y2="1"><stop stop-color="#ffffff"/><stop offset=".18" stop-color="#adbfda"/><stop offset=".41" stop-color="#637eae"/><stop offset=".62" stop-color="#eaf4ff"/><stop offset=".96" stop-color="#6c84aa"/></linearGradient>
    <linearGradient id="ml-base"><stop stop-color="#8699b7"/><stop offset=".08" stop-color="#f2f8ff"/><stop offset=".47" stop-color="#b5c6dd"/><stop offset=".78" stop-color="#eff8ff"/><stop offset=".98" stop-color="#798eab"/></linearGradient>
    <radialGradient id="ml-world" cx=".2" cy=".17" r=".91"><stop stop-color="#fff"/><stop offset=".21" stop-color="#a9f8ff"/><stop offset=".54" stop-color="#4fa9ff"/><stop offset=".79" stop-color="#236bdc"/><stop offset=".98" stop-color="#0c2968"/><stop offset="1" stop-color="#4482fc"/></radialGradient>
    <radialGradient id="ml-space" cx=".58" cy=".78" r=".79"><stop stop-color="#4ebbec"/><stop offset=".38" stop-color="#1b4b97"/><stop offset=".78" stop-color="#0b2451"/><stop offset="1" stop-color="#071a38"/></radialGradient>
    <linearGradient id="ml-phone" x1=".08" y1=".02" x2=".66" y2="1"><stop stop-color="#83f1ff"/><stop offset=".42" stop-color="#389bff"/><stop offset="1" stop-color="#143584"/></linearGradient>
    <linearGradient id="ml-streak" x1=".07" y1=".13" x2=".6" y2="1"><stop stop-color="#17b1fb" stop-opacity=".2"/><stop offset=".52" stop-color="#e9ffff"/><stop offset="1" stop-color="#6fffe4"/></linearGradient>
  </defs>
  <g transform="rotate(-18 123 82)" stroke="#76b9fc" stroke-width=".9">
    <ellipse cx="122" cy="82" rx="113" ry="60" opacity=".37"/><ellipse cx="122" cy="82" rx="109" ry="42" opacity=".45"/>
    <circle cx="49" cy="36.2" r="2.6" fill="#6aa9ff"/><circle cx="203" cy="40.1" r="3" fill="#7bd5ff"/>
  </g>
  <rect x="27" y="33" width="155" height="101" rx="9" fill="#081120" stroke="url(#ml-chrome)" stroke-width="2.2"/>
  <rect x="31.2" y="37.6" width="146.6" height="91.5" rx="5" fill="url(#ml-space)"/>
  <path fill="#001329" d="M93 37h23v3q0 2-2 2H95q-2 0-2-2z"/>
  <g fill="#bdeeff"><circle cx="48" cy="54" r=".8"/><circle cx="76" cy="117" r=".9"/><circle cx="65" cy="75" r=".75"/><circle cx="158" cy="93" r="1.1"/><circle cx="139" cy="46" r=".7"/><circle cx="118" cy="114" r=".65"/><circle cx="144" cy="82" r=".7"/></g>
  <circle cx="104.5" cy="83" r="24.5" fill="url(#ml-world)"/>
  <path d="M81 84C44 121 153 69 138 61Q135 60 125 64" stroke="url(#ml-streak)" stroke-linecap="round" stroke-width="2.4"/>
  <path d="M123 50q.9 7 8 8-7 1-8 8-1-7-8-8 7-1 8-8Z" fill="#fff"/>
  <path d="M13 131h183v3q-3 5-14 5H27q-10 0-14-5Z" fill="url(#ml-base)"/><path d="M87 131h35q-1 4-5 4H92q-4 0-5-4" fill="#8596aa"/>
  <g transform="translate(157 65)">
    <rect x="-5" y="1" width="47" height="84" rx="12.5" fill="#102e5c" opacity=".34"/>
    <rect width="45" height="86" rx="11" fill="#020c22" stroke="url(#ml-chrome)" stroke-width="2"/>
    <rect x="2.4" y="2.5" width="40.2" height="81" rx="9" fill="url(#ml-phone)"/>
    <rect x="15.2" y="5" width="14.6" height="3.8" rx="2" fill="#000b1f"/>
    <path d="M16 80.2h13" stroke="#fff" stroke-width="1.4" stroke-linecap="round"/>
    <circle cx="22.5" cy="42" r="11.5" fill="#f5ffff"/>
    <g fill="none" stroke="#1472df" stroke-width="2.05" stroke-linecap="round" stroke-linejoin="round">
      <path class="ml-check" d="m17 42 3.8 3.7 7.2-7.4"/><path class="ml-idle" d="M17 42h11m-5.5-5.5v11"/>
      <path class="ml-rest" d="M19.7 38v8m5.6-8v8"/>
    </g>
  </g>
  <g stroke="currentColor" stroke-linecap="round" stroke-width="2" class="ml-waves">
   <path d="M194 53q5 0 5 5"/><path opacity=".8" d="M194 47q11 0 11 11"/><path opacity=".53" d="M194 41q17 0 17 17"/>
  </g>
  </svg>`;
  const entry=btn('pm-navrow ml-open','mobileLink','星轨互联');
  const compact=btn('pm-circle ml-open ml-compact','mobileLink','星轨互联');
  for(const el of [entry,compact]){
    el.setAttribute('aria-haspopup','dialog');el.title='星轨互联';el.innerHTML=glyph(21);
  }
  entry.append('星轨互联');
  const sheet=make('dialog','ml-sheet');
  sheet.id='mlDialog';sheet.setAttribute('aria-labelledby','mlTitle');
  const button=(name,title,cls='',symbol='')=>{
    const b=make('button','ml-btn '+cls);b.type='button';b.dataset.ml=name;
    if(symbol)b.innerHTML=mark(symbol,16);
    if(title)b.append(title);
    return b
  };
  const head=make('header','ml-head'),title=make('h2','','星轨互联'),timer=make('span','ml-timer');
  title.id='mlTitle';title.tabIndex=-1;title.autofocus=true;
  const close=button('close','','ml-close','close'),refresh=button('state','','ml-refresh','repeat');
  for(const [b,label] of [[close,'关闭星轨互联'],[refresh,'刷新互联状态']]){
    b.title=label;b.setAttribute('aria-label',label)
  }
  head.append(title,timer,refresh,close);
  const body=make('div','ml-body'),foot=make('footer','ml-foot'),announcement=make('span','ml-announce');
  announcement.setAttribute('role','status');
  sheet.append(head,body,foot,announcement);document.body.append(sheet);
  let capable=false,shown=false,foreground=true,current=null,choice=false,restore=null,key='',pending='',expiresAt=0,clock=0,watchdog=0;
  const temporary=['waiting','qr','verify','confirm'];
  const known=new Set(['loading','empty',...temporary,'online','paused','offline','expired','invalid','error']);
  const available=()=>!client.state?.parallel&&!client.state?.testing;
  const active=()=>shown&&foreground&&available()&&!document.hidden;
  const clean=(value,limit=140)=>typeof value==='string'?value.replace(/[\x00-\x1f\x7f\u202a-\u202e\u2066-\u2069]/g,' ').trim().slice(0,limit):'';
  const asCount=(n,max)=>Number.isInteger(n)&&n>=0&&n<=max?n:0;
  const isTransient=s=>temporary.includes(s?.state);
  const expires=ms=>Number.isSafeInteger(ms)&&ms>0&&ms<=8640000000000000?new Date(ms).toLocaleDateString('zh-CN',{year:'numeric',month:'long',day:'numeric'}):'未提供';
  function projection(m){
    if(!known.has(m.state))return null;
    const s={state:m.state,bound:m.bound===true,usb:m.usb===true,count:asCount(m.count,16),control:m.control===true,
      wireless:m.wireless===true,lanReady:m.lanReady===true,route:['lan','usb'].includes(m.route)?m.route:'',
      expires:m.expires,last:clean(m.last,90),message:clean(m.message),seconds:asCount(m.seconds,120),more:m.more===true};
    if(m.state==='qr'){
      if(typeof m.qr!=='string'||m.qr.length>200000||!/^data:image\/png;base64,iVBORw0KGgo[A-Za-z0-9+/]+={0,2}$/.test(m.qr))return null;
      s.qr=m.qr;
    }
    if(m.state==='verify'){
      if(typeof m.code!=='string'||!/^\d{6}$/.test(m.code)||!Array.isArray(m.sources)||m.sources.length>16)return null;
      s.code=m.code;s.sources=[];
      for(const [i,r] of m.sources.entries()){
        if(!r||r.id!==i||!Number.isInteger(r.count)||r.count<0||r.count>100000||typeof r.active!=='boolean')return null;
        s.sources.push({id:i,count:r.count,active:r.active===true});
      }
    }
    return s
  }
  function group(){const g=make('div','ml-group');body.append(g);return g}
  function row(g,name,symbol,shade,value='',detail='',asButton=''){
    const r=asButton?button(asButton,'','ml-row'):make('div','ml-row');
    const badge=make('i','ml-symbol ml-'+shade);badge.innerHTML=mark(symbol,19);
    const sub=make('span','ml-copy');sub.append(make('strong','',name));
    if(detail)sub.append(make('small','',detail));
    r.append(badge,sub);
    if(value)r.append(make('span','ml-value',value));
    if(asButton)r.insertAdjacentHTML('beforeend',icon('chevron',16));
    g.append(r);return r;
  }
  function hero(label,heading,note,style='idle'){
    const h=make('section','ml-hero'),copy=make('div','ml-copy');
    copy.append(make('span','ml-eyebrow',label),make('h3','',heading));
    if(note)copy.append(make('p','',note));
    h.dataset.mode=style;h.append(copy);h.insertAdjacentHTML('beforeend',art);
    body.append(h);announcement.textContent=heading;
  }
  const canChangeWireless=s=>s.bound&&(s.state==='online'||s.state==='offline');
  function wirelessRow(g,s){
    const caption=s.state==='paused'?'恢复互联后可更改':s.state==='expired'?'绑定到期，请重新配对':
      s.wireless?(s.lanReady?'无线已就绪':'无线尚未就绪')+' · 仅同网段的已绑定手机可自动发现':
      s.usb?'仅允许同网段的已绑定手机自动发现这台电脑':'保留扫码地址，开启后同网段的已绑定手机可跨网卡自动发现';
    const b=toggle(g,'无线互联','wireless',caption);
    const badge=make('i','ml-symbol ml-wifi');badge.innerHTML=mark('wifi',20);
    b.prepend(badge);b.classList.add('ml-row','ml-wireless');
    b.setAttribute('aria-checked',String(s.wireless));b.disabled=!canChangeWireless(s);
    b.querySelector('small').id='mlWirelessInfo';b.setAttribute('aria-describedby','mlWirelessInfo');
  }
  function dashboard(s){
    const paused=s.state==='paused',waiting=s.state==='offline',invalid=s.state==='invalid',expired=s.state==='expired';
    const usable=!expired&&!invalid;
    // Binding method, discovery availability and last successful transport are independent.
    const label=s.route==='lan'?'最近通信 · 无线局域网':s.route==='usb'?'最近通信 · USB 数据线':
      s.usb?'USB 配对':'扫码配对';
    const short=paused?'互联已暂停':waiting?'等待重新连接':invalid?'无法读取绑定':expired?'绑定已到期':'手机已绑定';
    const notice=paused?'已保留设备和权限，恢复后即可继续。':
      s.usb&&!s.wireless&&s.route==='lan'?'无线互联已关闭，已保留手机绑定。':
      waiting?(s.wireless?'请让手机与电脑接入同一局域网。':
        s.usb?'请接回原来的手机，并允许 USB 调试。':'请让两台设备回到配对时的局域网。'):
      invalid?'解除后可以重新连接手机。':expired?'请先解除旧绑定，再重新配对。':
      s.wireless?(s.lanReady?'接入同一局域网后，手机即可访问。':'等待局域网就绪。'):
      s.usb?'保持数据线连接，即可与手机互联。':'可通过扫码配对时的地址连接。';
    const staleCable=(s.route==='lan'||s.wireless&&s.lanReady)&&/^(请|正在等待|等待|保持|接回|连接|重新连接).*(USB|数据线|接线)/i.test(s.message);
    hero(invalid?'需要处理':label,short,usable&&s.message&&!staleCable?s.message:notice,paused||waiting?'paused':usable?'online':'alert');
    if(usable){
      const g=group();
      if(s.bound)wirelessRow(g,s);
      const canOpenDuet=s.bound&&s.control&&window.orbitDuetOpen&&!paused;
      row(g,'订阅同步','subscription','blue',s.count?'已授权 '+s.count+' 份':'未授权',s.count?'自动同步由手机控制':'');
      row(g,'手机遥控','remote','violet',canOpenDuet?'进入共轨':s.control?'已授权':'未授权',
          canOpenDuet?'已授权遥控，可在共轨中双向选线':s.control?'显示窗口、最小化和检测联网':'',canOpenDuet?'duet':'');
      row(g,'有效期至','calendar','mint',expires(s.expires));
      const log=make('div','ml-log');
      log.innerHTML=icon('clock',16);log.append(make('span','',s.last||'暂无手机操作'));
      log.setAttribute('aria-label','最近活动');log.setAttribute('role','status');body.append(log);
    }else{
      if(expired&&s.bound)wirelessRow(group(),s);
      if(s.message&&s.message!==notice)body.append(make('p','ml-note',s.message));
    }
    foot.append(button('forget','解除绑定…','ml-danger'));
    if(usable)foot.append(button(paused?'resume':'pause',paused?'恢复互联':'暂停互联','ml-primary',paused?'play':'pause'));
  }
  function toggle(parent,name,id,detail='',tick=false){
    const b=button(id,'',tick?'ml-checkrow':'ml-switchrow');b.setAttribute('role',tick?'checkbox':'switch');
    b.setAttribute('aria-checked','false');b.setAttribute('aria-label',name);
    const dot=make('i',tick?'ml-box':'ml-switch');dot.setAttribute('aria-hidden','true');
    if(tick)dot.innerHTML=icon('tick',15);
    const label=make('span','ml-copy');label.append(make('strong','',name));
    if(detail)label.append(make('small','',detail));
    b.append(label,dot);parent.append(b);return b
  }
  const find=name=>sheet.querySelector('[data-ml="'+name+'"]');
  const checked=name=>find(name)?.getAttribute('aria-checked')==='true';
  const selected=()=>current.sources.filter(x=>checked('source'+x.id)).map(x=>x.id);
  function refreshConsent(){
    const remember=checked('remember');
    find('control').disabled=!remember;
    if(!remember)find('control').setAttribute('aria-checked','false');
    const count=selected().length;
    const label=remember?'允许绑定'+(count&&checked('control')?'、同步和遥控':checked('control')?'并遥控':count?'并同步':''):
      count?'允许发送 '+count+' 份订阅':'仅允许查看摘要';
    find('approve').textContent=label;
    sheet.querySelector('.ml-grant-note').textContent=count?(remember?'手机可同步所选的 '+count+' 份订阅。':'仅发送一次所选的 '+count+' 份订阅。'):'不发送订阅内容。';
  }
  function consent(s){
    const proof=make('div','ml-code');
    const t=make('div','ml-copy');
    t.append(make('h3','','核对配对码'),make('p','','与手机数字一致后再允许。'));
    const digits=make('b','',s.code.slice(0,3)+' '+s.code.slice(3));
    digits.setAttribute('aria-label',s.code.split('').join(' '));
    proof.append(t,digits);body.append(proof);
    if(s.sources.length){
      body.append(make('h4','','选择允许分享的订阅'));
      const g=group();g.classList.add('ml-sources');
      for(const r of s.sources){
        const b=toggle(g,'订阅 '+(r.id+1),'source'+r.id,'',true);
        b.querySelector('strong').append(make('span','',r.count+' 条线路'+(r.active?' · 上次选用':'')));
        b.setAttribute('aria-label',b.innerText.replace(/\s+/g,' '));
      }
    }else body.append(make('p','ml-note','当前没有可以分享的订阅。'));
    const g=group();
    toggle(g,'记住这部手机','remember','绑定最长有效 365 天');
    toggle(g,'允许手机遥控','control','显示窗口、最小化和检测联网');
    body.append(make('p','ml-grant-note'));
    foot.append(button('cancel','取消','ml-secondary'),button('approve','允许','ml-primary'));
    refreshConsent()
  }
  function updateTimer(){
    if(!sheet.open||!isTransient(current))return;
    const left=Math.max(0,Math.ceil((expiresAt-performance.now())/1000));
    timer.textContent=String(Math.floor(left/60)).padStart(2,'0')+':'+String(left%60).padStart(2,'0');
    if(left===0){
      post({type:'mobileLink',op:'cancel'});
      render({state:'error',message:'本次配对已过期，请重新连接。',expired:true})
    }
  }
  function draw(s){
    switch(s.state){
      case 'empty':{
        const result=s.message&&s.message!=='请选择连接方式。'?s.message:'';
        hero('手机与电脑','连接你的手机',result||'打开手机上的星轨，进入「星轨互联」。');
        if(result)announcement.textContent=result;
        const g=group();
        row(g,'扫码连接','scan','blue','','手机和电脑接入同一局域网','qr');
        row(g,'使用数据线','cable','violet','','手机需已授权这台电脑进行 USB 调试','usb');
        body.append(make('p','ml-note','配对后可选择只查看状态、同步订阅或遥控电脑。'));
        break
      }
      case 'qr':{
        const intro=make('div','ml-intro');intro.append(make('h3','','用手机扫一扫'),make('p','','两台设备连接同一局域网，在手机上打开「星轨互联」。'));
        const code=make('img','ml-qr');code.alt='本次互联配对二维码';code.draggable=false;code.src=s.qr;
        intro.append(code,make('p','',s.message||'二维码仅本次有效，请勿转发。'));body.append(intro);
        foot.append(button('cancel','取消配对','ml-secondary'));if(s.more)foot.append(button('next','切换网络','ml-primary','repeat'));
        break
      }
      case 'waiting':case 'confirm':{
        const accepted=s.state==='confirm';
        hero(s.usb?'USB 数据线':'局域网',accepted?'等待手机确认':'正在连接手机',accepted?'请在手机上核对分享范围。':'请用数据线连接手机，打开手机上的星轨互联。');
        if(s.message)body.append(make('p','ml-note',s.message));
        foot.append(button('cancel','取消配对','ml-secondary'));
        break
      }
      case 'verify':consent(s);break;
      case 'loading':hero('星轨','正在读取状态','稍候即可查看手机的连接情况。');break;
      case 'error':
        hero('星轨','互联暂不可用',s.message||'请稍后重试。','alert');
        if(capable)foot.append(s.expired?button('state','重新连接','ml-primary'):button('retry','重试','ml-primary','repeat'));
        break;
      default:dashboard(s)
    }
  }
  function reset(){
    clearTimeout(watchdog);clearInterval(clock);watchdog=clock=0;
    choice=false;pending='';current=null;expiresAt=0;key='';
    timer.hidden=true;announcement.textContent='';
    body.replaceChildren();foot.replaceChildren();
  }
  function render(s){
    if(!sheet.open)return;
    const identity=JSON.stringify([s.state,s.bound,s.usb,s.wireless,s.lanReady,s.route,s.code,s.sources,s.qr,s.count,s.control,s.expires,s.more,
      s.state==='verify'?'':s.message]);
    if(isTransient(s)){
      const end=performance.now()+s.seconds*1000;
      expiresAt=identity===key?Math.min(expiresAt,end):end;
      if(!clock)clock=setInterval(updateTimer,500);
    }else{
      clearInterval(clock);clock=0;expiresAt=0;
    }
    if(identity===key){
      current=s;
      const log=body.querySelector('.ml-log span');
      const last=s.last||'暂无手机操作';
      if(log&&log.textContent!==last)log.textContent=last;
      updateTimer();return;
    }
    const refocus=document.activeElement===find('wireless');
    current=s;key=identity;choice=false;
    timer.hidden=!isTransient(s);refresh.hidden=isTransient(s)||s.state==='loading'||!capable;
    body.replaceChildren();foot.replaceChildren();
    draw(s);body.scrollTop=0;foot.hidden=!foot.childElementCount;
    if(refocus)find('wireless')?.focus({preventScroll:true});
    if(!sheet.contains(document.activeElement))title.focus({preventScroll:true});
    updateTimer();
  }
  function waitForReply(op){
    clearTimeout(watchdog);
    pending=op;sheet.setAttribute('aria-busy','true');
    watchdog=setTimeout(()=>{
      if(!pending)return;
      if(isTransient(current)||['usb','qr','next','approve'].includes(pending))post({type:'mobileLink',op:'cancel'});
      pending='';sheet.removeAttribute('aria-busy');
      render({state:'error',message:'没有收到互联服务的回复，请重试。'})
    },16000)
  }
  function send(op,params){
    if(!capable||!active()||!sheet.open||pending)return;
    waitForReply(op);post({type:'mobileLink',op,...params});
  }
  function askForget(){
    choice=true;clearInterval(clock);body.replaceChildren();foot.replaceChildren();refresh.hidden=true;
    hero('管理设备','解除与手机的绑定？','手机将无法继续同步或遥控。两端已保存的订阅会保留。','alert');
    body.append(make('p','ml-note','手机离线时，也请在手机上解除绑定。再次连接需要重新配对。'));
    foot.append(button('back','取消','ml-secondary'),button('revoke','解除绑定','ml-destructive'));
    find('back').focus({preventScroll:true});
  }
  function dismiss(focus=true){
    if(!current&&!sheet.open&&!restore)return;
    const cancel=(isTransient(current)||['usb','qr','next','approve'].includes(pending))&&pending!=='cancel';
    if(sheet.open)sheet.close();
    if(cancel)post({type:'mobileLink',op:'cancel'});
    reset();sheet.removeAttribute('aria-busy');
    if(focus&&restore?.isConnected)restore.focus({preventScroll:true});
    restore=null;schedule('mobileLink')
  }
  function open(){
    if(!active()||document.querySelector('dialog[open]'))return;
    restore=document.activeElement;
    sheet.showModal();
    if(capable){
      render({state:'loading'});send('state')
    }else render({state:'error',message:host?'请在支持手机互联的星轨主窗口中使用。':'在电脑版星轨中打开互联，即可绑定手机。'});
    title.focus({preventScroll:true});schedule('mobileLink')
  }
  function receive(m){
    if(m?.type==='windowState'){
      capable=m.mobileLink===true;
      foreground=!m.hidden&&!m.fullscreen;
      if(sheet.open&&(!capable||!foreground))dismiss(false);
      return false
    }
    if(m?.type!=='mobileLink')return false;
    if(!sheet.open||!active()||!capable)return true;
    const s=projection(m);
    if(!s){
      if(temporary.includes(m.state))post({type:'mobileLink',op:'cancel'});
      clearTimeout(watchdog);pending='';sheet.removeAttribute('aria-busy');
      render({state:'error',message:'未能核对互联信息，请重新连接。'});return true
    }
    // A status heartbeat can cross an outgoing command. Do not turn the
    // submit button back on while still looking at that same approval code.
    if(pending==='approve'&&s.state==='verify'&&current?.code===s.code)return true;
    if(pending==='cancel'&&isTransient(s))return true;
    if(s.state==='loading'){render(s);if(!pending)waitForReply('state');return true}
    clearTimeout(watchdog);pending='';sheet.removeAttribute('aria-busy');
    render(s);return true
  }
  function sync(visible){
    shown=visible;
    const hidden=!available();
    if(entry.hidden!==hidden)entry.hidden=compact.hidden=hidden;
    if(sheet.open&&!active())dismiss(false)
  }
  function back(){
    if(choice&&!pending){
      choice=false;key='';render(current);find('forget')?.focus({preventScroll:true})
    }else dismiss()
  }
  sheet.addEventListener('keydown',e=>{
    if(e.key==='Escape'&&!e.isComposing){e.preventDefault();if(!e.repeat)back()}
  });
  sheet.addEventListener('cancel',e=>{e.preventDefault();back()});
  sheet.addEventListener('close',()=>{if(!sheet.open&&restore)dismiss(false)});
  sheet.addEventListener('click',e=>{
    e.stopPropagation();
    if(e.target===sheet){
      const r=sheet.getBoundingClientRect();
      if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)back();
      return
    }
    const b=e.target.closest('button[data-ml]');if(!b||b.disabled)return;
    const op=b.dataset.ml;
    if(op==='close'){dismiss();return}
    if(op==='duet'){dismiss();window.orbitDuetOpen?.();return}
    if(op==='back'){back();return}
    if(!active()||!capable||!current||pending||e.detail>1)return;
    if(op==='state'&&!isTransient(current)){send(op);return}
    if(choice){if(op==='revoke')send('revoke');return}
    if(isTransient(current)&&(!expiresAt||performance.now()>=expiresAt)){updateTimer();return}
    if(current.state==='verify'){
      if(b.hasAttribute('aria-checked')){
        b.setAttribute('aria-checked',String(!checked(op)));refreshConsent();return
      }
      if(op==='approve'){
        const remember=checked('remember');
        send(op,{ids:selected(),remember,control:remember&&checked('control')});return
      }
    }
    if(op==='wireless'&&canChangeWireless(current)){send(current.wireless?'lanOff':'lanOn');return}
    if(op==='forget'&&['online','paused','offline','expired','invalid'].includes(current.state)){askForget();return}
    if(op==='cancel'&&isTransient(current)||op==='qr'&&current.state==='empty'||op==='usb'&&current.state==='empty'||
       op==='next'&&current.state==='qr'&&current.more||op==='retry'&&current.state==='error'||
       op==='pause'&&['online','offline'].includes(current.state)||op==='resume'&&current.state==='paused')send(op)
  });
  return {open,sync,receive,available,entry,compact,glyph}
};
