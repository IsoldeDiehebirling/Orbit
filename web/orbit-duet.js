// 星轨 · 共轨. Both clients render the same native, sanitised state. There are
// no service endpoints, credentials or subscription URLs in this component.
'use strict';
(()=>{
const mobile=!!window.OrbitBridge,role=mobile?'phone':'desk',other=id=>id==='desk'?'phone':'desk',remote=other(role);
const device={desk:'电脑',phone:'手机'},color={desk:'#71eaff',phone:'#c3a1ff'},tau=Math.PI*2,SK=window.DuetSky;
const css=mobile?'duet.css':'orbit-duet.css?v=7.8.32';
const countries=[
 ['jp','日本','JAPAN',139.7,35.68,'tokyo'],['hk','香港','HONG KONG',114.17,22.32,'hongkong'],
 ['sg','新加坡','SINGAPORE',103.85,1.29,'singapore'],['us','美国','UNITED STATES',-118.25,34.05,'losangeles'],
 ['tw','台湾','TAIWAN',121.56,25.03],['kr','韩国','KOREA',126.98,37.56],
 ['de','德国','GERMANY',8.68,50.11],['gb','英国','UNITED KINGDOM',-.12,51.51],
 ['fr','法国','FRANCE',2.35,48.86],['ca','加拿大','CANADA',-123.12,49.28],
 ['nl','荷兰','NETHERLANDS',4.89,52.37],['au','澳大利亚','AUSTRALIA',151.21,-33.87],
 ['in','印度','INDIA',77.21,28.64],['mo','澳门','MACAO',113.55,22.2],
 ['my','马来西亚','MALAYSIA',101.69,3.14],['th','泰国','THAILAND',100.50,13.75],
 ['tr','土耳其','TÜRKIYE',28.97,41.01],['ru','俄罗斯','RUSSIA',37.62,55.75],['other','其他地区','OTHER',121,23]
];
const cities=countries.map(([region,label,en,lon,lat,art],i)=>({region,label,en,lon,lat,art,i}));
const lookup=region=>cities.findIndex(c=>c.region===region);
const send=(op,fields={})=>{
 const obj={type:'duet',op,...fields};
 if(mobile)window.OrbitBridge.duet(JSON.stringify(obj));else window.chrome?.webview?.postMessage(obj)
};
const clamp=(n,lo=0,hi=1)=>Math.max(lo,Math.min(hi,n)),mix=(a,b,t)=>a+t*(b-a),sine=t=>.5-.5*Math.cos(Math.PI*clamp(t)),ease=t=>1-(1-clamp(t))**3;
const nearest=(dest,base)=>base+((dest-base+9000+180)%360)-180;
const now=()=>performance.now();
let live=null,systemReduced=window.matchMedia('(prefers-reduced-motion: reduce)').matches;
window.orbitDuetAppearance=(dark,reduce)=>{if(systemReduced!==!!reduce){systemReduced=!!reduce;live?.motion(systemReduced)}};
window.orbitDuetOpen=()=>{
 if(live)return;
 const dialog=document.createElement('dialog');
 dialog.id='orbitContinuity';
 dialog.setAttribute('aria-label','星轨共轨');
 dialog.style.cssText='position:fixed;inset:0;width:100vw;height:100vh;max-width:none;max-height:none;margin:0;padding:0;border:0;border-radius:0;overflow:hidden;background:#040918;color:#f4f9ff;box-shadow:none;-webkit-app-region:no-drag;transform:none;opacity:1;z-index:2147483500';
 const host=document.createElement('div');host.className='duetHost';dialog.append(host);
 const ui=host.attachShadow({mode:'open'}),sty=document.createElement('link');
 sty.rel='stylesheet';sty.href=css;
 const pre=document.createElement('style');
 pre.textContent=':host{display:block;position:absolute;inset:0}#stage{visibility:hidden}#cover{position:absolute;inset:0;display:grid;place-items:center;background:#050a18;color:#e2f5fe}';
 ui.append(pre);
 if(!mobile){const sheet=[...document.styleSheets].find(s=>s.href?.includes('orbit-duet.css'));if(sheet)try{const inline=document.createElement('style');inline.textContent=[...sheet.cssRules].map(r=>r.cssText).join('\n');if(inline.textContent.length>2000)ui.append(inline)}catch{}}
 const template=document.createElement('template');template.innerHTML=markup;
 if(!ui.querySelector('style + style'))ui.append(sty);
 ui.append(template.content.cloneNode(true));
 document.body.append(dialog);
 dialog.showModal();document.dispatchEvent(new CustomEvent('orbitDuetVisibility',{detail:true}));
 live=mount(dialog,host,ui);send('open');
};
window.orbitDuetBack=()=>{if(!live)return false;live.back();return true};
window.orbitDuetChanged=s=>{if(s?.type==='duet'&&live)live.receive(s)};
if(!mobile)window.chrome?.webview?.addEventListener('message',e=>window.orbitDuetChanged(e.data));
const markup=`<div id="stage">
 <canvas id="cosmos"></canvas>
 <div id="sky"><canvas id="planet"></canvas><div id="fallback"><i></i><i></i></div><canvas id="trails"></canvas></div>
 <div id="glass"></div>
 <div id="dragger" aria-label="拖动地球分享视角，拖动星环调整倾角和开合"></div>
 <div id="pins">
  <button id="pin-desk" aria-label="选择电脑"><i data-icon="desk"></i><span>电脑</span></button>
  <button id="pin-phone" aria-label="选择手机"><i data-icon="phone"></i><span>手机</span></button>
 </div>
 <header>
  <div class="brand"><button class="tool circle" id="back" title="返回星轨" aria-label="返回星轨"><i data-icon="right"></i></button>
   <svg class="logo" viewBox="0 0 54 50" fill="none" aria-hidden="true"><defs>
   <linearGradient id="a"><stop stop-color="#36c1ff"/><stop offset=".45" stop-color="#deffff"/><stop offset="1" stop-color="#55efff"/></linearGradient>
   <linearGradient id="b" x2="1" y2="1"><stop stop-color="#94a7ff"/><stop offset=".61" stop-color="#e7cbff"/><stop offset="1" stop-color="#9378ff"/></linearGradient>
   </defs><g transform="rotate(-32 27 25)"><circle cx="27" cy="25" r="14" stroke="url(#a)" stroke-width="1.98" stroke-dasharray="65 6 12 5"/><path d="M12 19C-13 26 16 36 39 31C54 28 55 22 42 19" stroke="url(#b)" stroke-width="2.2" stroke-linecap="round"/></g><circle cx="47.2" cy="11.5" r="3.45" fill="#88eeff"/><circle cx="6.8" cy="38.4" r="3" fill="#c6acff"/><path d="M26 15Q27 22 32 22Q27 23 26 28Q25 23 20 22Q25 21 26 15" fill="white"/></svg>
   <b>共轨<span class="chapter"><em>·</em>无界</span></b>
  </div>
  <div class="tools">
   <div class="status" id="status"><i></i><span id="presence">连接中</span></div>
   
   <button class="tool" id="apps" aria-label="电脑应用分流" hidden><i data-icon="grid"></i>应用分流</button>
   <button class="tool circle" id="options" aria-label="共轨设置" title="共轨设置"><i data-icon="sliders"></i></button>
  </div>
 </header>
 <main id="hero">
  <div class="segment" id="choose" role="group" aria-label="要操作的设备">
    <div class="cursor"></div>
    <button id="choose-desk"><i data-icon="desk"></i><span>电脑</span></button>
    <button id="choose-phone"><i data-icon="phone"></i><span>手机</span></button>
  </div>
  <section class="identity">
   <div class="name"><h1 id="city">选择线路</h1><span id="english"></span></div>
   <div class="latency"><i data-icon="bars"></i><b id="ms"></b><u></u><span id="feel"></span><span id="sequence"></span><span id="modeBadge" hidden></span></div>
  </section>
  <button id="send" class="send"><i data-icon="relay"></i><span>传给 手机</span></button>
 </main>
 <div class="bottom">
   <div id="caption" role="status">
    <span id="caption-icon" data-icon="link"></span><span id="caption-text"></span>
    <div id="meter"></div>
   </div>
   <div class="bar"><button id="catalog">全部线路 <i data-icon="right"></i></button><span id="instruction"><i data-icon="up"></i><span></span></span><span id="paging"><button id="prev" title="上一组"><i data-icon="right"></i></button><button id="next" title="下一组"><i data-icon="right"></i></button></span></div>
   <div id="reel" class="reel" role="group" aria-label="轻点切换线路，上滑传给另一台设备"></div>
 </div>
 
 <div id="lift"></div>
 <section id="permission" hidden>
   <h2>一起选线路</h2>
   <p>开启后，已绑定的手机和电脑可在同一局域网内互看线路地区和延迟，并为对方切换线路。</p>
   <button class="send" id="enable">开启共轨</button>
   <small id="why"></small>
 </section>
 <div id="veil"></div>
 <aside id="panel" inert>
  <div class="line"><h3>共轨设置</h3><button class="tool circle" id="close" aria-label="收起"><i data-icon="x"></i></button></div>
    <div id="services" hidden>
    <div class="od-device"><i data-icon="desk"></i><strong>这台电脑</strong><small id="serviceFlag"></small></div>
    <button id="allowService" class="setting" role="switch" aria-checked="false"><div><b>允许手机调整应用分流</b><small>仅本次运行，限已绑定的手机。关闭会清除应用分流。</small></div><span class="toggle"></span></button>
    <div id="serviceTip" role="status"></div>
    <div id="policyBody">
     <div class="services-nav" role="group" aria-label="选择服务">
      <button data-service="github"><svg viewBox="0 0 24 24"><circle cx="6" cy="5" r="2.6"/><circle cx="18" cy="5" r="2.6"/><circle cx="6" cy="19" r="2.6"/><path d="M6 8v8m0-1c0-6 12 0 12-7"/></svg><span>GitHub<small></small></span></button>
      <button data-service="claude"><svg viewBox="0 0 24 24"><path d="M12 1v22M1 12h22M3 6l18 12M6 3l12 18M3 18L21 6M6 21L18 3"/></svg><span>Claude<small></small></span></button>
     </div>
     <div id="strategies" role="group" aria-label="选择应用流量方式">
      <button data-policy="base"><i data-icon="desk"></i><span>跟随电脑<small>沿用电脑当前的上网方式</small></span></button>
      <button data-policy="rule"><i data-icon="sliders"></i><span>规则模式<small>按电脑已有的分流规则处理</small></span></button>
      <button data-policy="global"><i data-icon="globe"></i><span>全局模式<small>这个服务统一走电脑当前代理线路</small></span></button>
      <button data-policy="pin"><i data-icon="pin"></i><span>专属线路<small id="pinHint">单独指定线路，失效时不改为直连</small></span><i data-icon="right"></i></button>
      <button data-policy="pause"><i data-icon="pause"></i><span>暂停新连接<small>暂时阻止星轨识别到的新请求</small></span></button>
     </div>
     <div id="picks" hidden>
       <button id="pickBack"><i data-icon="right"></i><span>返回上网方式</span></button>
       <div id="pickRows"></div>
     </div>
     <div id="policyFeedback" aria-live="polite"></div>
     <p id="policyDetails"></p>
    </div>
  </div>
  <div id="preferences">
   <div id="pairSettings">
     <div class="setting-label">设备协作<small id="peerMode"></small></div>
     <div class="switches" id="modes" role="group" aria-label="设备协作方式">
       <button data-mode="solo">各自独立</button><button data-mode="follow">双端同行</button><button data-mode="smart">智能协同</button>
     </div>
     <div id="modeHelp"></div><div id="modeNote" aria-live="polite"></div>
     <div id="health"><div id="deskHealth"></div><div id="phoneHealth"></div></div>
     <button id="openServices" class="setting"><i data-icon="grid"></i><div><b>电脑应用分流</b><small>单独为 GitHub、Claude 选择上网方式</small></div><i data-icon="right"></i></button>
    </div>
    <div class="setting-label">星环样式<small>拖动调整 · 长按选线</small></div>
   <div class="switches" id="styles" aria-label="星环样式"><button class="on">星尘环</button><button>双月</button></div>
   <button class="setting" id="motion" role="switch" aria-checked="false"><i data-icon="wave"></i><div><b>减少动态效果</b></div><span class="toggle"></span></button>
   <button class="setting" id="home"><i data-icon="globe"></i><div><b>回到初始视角</b></div></button>
   <button class="setting" id="disable"><i data-icon="link"></i><div><b>关闭共轨</b><small>保留已有绑定和订阅同步</small></div></button>
   <p>青色是电脑，紫色是手机。轻点星环选设备，长按查看线路。拖动两侧调倾角，拖动前沿调开合，双击星环归位。</p>
   <p>轻点线路在所选设备上切换，上滑传递同地区线路。两端各自测速，地区相同也可能使用不同出口。切换电脑线路会结束原线路专属的备用守护。</p>
  </div>
  <div id="choices" hidden></div>
 </aside>
</div>
<div id="cover"><div class="arrival"><div class="sigil"><i></i><i></i><b></b></div><span>共轨</span></div></div>`;
const icons={
 grid:'<rect x="3" y="3" width="7" height="7" rx="2"/><rect x="14" y="3" width="7" height="7" rx="2"/><rect x="3" y="14" width="7" height="7" rx="2"/><path d="M14 17.5h7M17.5 14v7"/>',
 pin:'<circle cx="12" cy="10" r="2.45"/><path d="M19 10c0 5-7 11-7 11S5 15 5 10a7 7 0 1 1 14 0Z"/>',
 pause:'<circle cx="12" cy="12" r="9"/><path d="M9 9v6m6-6v6"/>',
 desk:'<rect x="2" y="3.7" width="20" height="13.9" rx="2.6"/><path d="M8.5 21h7M12 18v3"/>',
 phone:'<rect x="5.5" y="1.65" width="13" height="20.7" rx="3.3"/><path d="M10.5 19.4h3"/>',
 play:'<path d="M6.5 4.75q0-1.65 1.62-.8l12.2 7.12q1.6.93 0 1.86L8.12 20.05q-1.62.85-1.62-.8Z" fill="currentColor" stroke-width="1.2"/>',
 stop:'<rect x="5" y="5" width="14" height="14" fill="currentColor" rx="2.8"/>',
 bars:'<path d="M3 18.4v-2.7m5.7 2.7v-6.3m5.7 6.3v-10m5.7 10V4.8" stroke-width="3.15"/>',
 relay:'<rect x="3" y="8" width="13" height="13" rx="3"/><path d="M9.6 14.4 21 3m-7 0h7v7" stroke-width="4.7" stroke="var(--tint)"/><path d="M9.6 14.4 21 3m-7 0h7v7" stroke-width="2.05"/>',
 sliders:'<path d="M3 7h3m5 0h10M3 17h10m5 0h3"/><circle cx="8.5" cy="7" r="2.5"/><circle cx="15.5" cy="17" r="2.5"/>',
 up:'<path d="m6 10 6-6 6 6M12 4v12M6 20h12"/>',
 x:'<path d="m6 6 12 12M6 18 18 6"/>',right:'<path d="m9 6 6 6-6 6"/>',
 link:'<path d="m10 13.8 4-4m-3.8-3L12.5 4a5 5 0 0 1 7.2 7l-3.2 3M14 17l-2.6 2.6A5 5 0 0 1 4 12.8l3-3.2"/>',
 screens:'<rect x="2" y="4" width="20" height="16" rx="3"/><path d="M15 4v16"/>',
 pair:'<rect x="2" y="4" width="14" height="12" rx="2.4"/><rect x="14" y="7" width="8" height="14" rx="1.7" fill="#172744"/><path d="M6 20h5m-2-4v4"/>',
 broken:'<circle cx="12" cy="12" r="9.5"/><path d="M12 7.2v6m0 3v.3"/>',
 ok:'<path d="m4.2 12.2 5.1 5L20 6.65" stroke-width="2.44"/>',
 wave:'<path d="M2 12h4l3-7 5 14 3-7h5"/>',
 reset:'<path d="M3 10a9 9 0 1 1 1 7M3 4v6h6"/>',
 globe:'<circle cx="12" cy="12" r="9.7"/><ellipse cx="12" cy="12" rx="4.3" ry="9.7"/><path d="M2.5 12h19"/>',
 arrow:'<path d="M3 12h17m-7-7 7 7-7 7"/>'
};
const icon=(id)=>'<svg aria-hidden="true" xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.74" stroke-linecap="round" stroke-linejoin="round">'+(icons[id]||'')+'</svg>';
function put(el,id){el.dataset.icon=id;el.innerHTML=icon(id)}

function mount(dialog,host,ui){
const $=id=>ui.getElementById(id),stage=$('stage'),listeners=new AbortController();
const bind=(target,event,fn,capture=false)=>target.addEventListener(event,fn,{signal:listeners.signal,capture});
ui.querySelectorAll('[data-icon]').forEach(el=>put(el,el.dataset.icon));
stage.classList.toggle('mobile',mobile);
const sc={desk:-1,phone:-1,flight:null,returning:null};
let focus=role,less=systemReduced,angle=131,alt=24,realAngle=131,realAlt=24;
let gl,stopped=false,flat=false,W=0,H=0,k=1,d=1,portrait=false,small=false,hold=null,drag=null;
let focusAmount=mobile?0:1,alertText=null,dirty=1,originHit=0,style='dust',dustAmount=1,dustTarget=1;
let latest=0,lastAim=0,lastGl=0,raf=0,lastTick=0,scrollJob=0,resizeTimer=0,nextGesture=0;
let state={bound:false,enabled:false},announced=false,evt='',lastView='',lastSelection='',flightStatus=null,menuKind='',cards=[],catalogKey='',pendingSend=0;
let companion=0,amber=0,warningUntil=0;const online=()=>!!(state.enabled&&state.online&&state.peerEnabled);
const info=id=>id===role?state.local:online()?state.peer:null;
const current=id=>{let s=info(id);return s?.rows.find(r=>r.id===s.current)};
const order=row=>row.ms>0?row.ms:Infinity;
function match(id,i){
 const rows=info(id)?.rows||[];
 return rows.filter(r=>r.region===cities[i]?.region).sort((a,b)=>order(a)-order(b))
}
function number(id,row){
 if(!row)return '';
 return String(1+(info(id)?.rows.filter(r=>r.region===row.region).findIndex(r=>r.id===row.id)??-1)).padStart(2,'0')
}
function label(row){return cities[lookup(row?.region)]?.label||'线路'}
function pulse(ms=10){if(!mobile||less)return;try{if(window.OrbitBridge.pulse)window.OrbitBridge.pulse(ms);else navigator.vibrate?.(ms)}catch{}}
function note(text,id=focus,symbol='ok',ttl=2600){
 alertText={text,c:color[id],symbol,end:now()+ttl};
}
function jump(i){
 const c=cities[i];if(!c||c.region==='other')return;
 realAngle=nearest(c.lon+(c.lon<0?-12:c.lon<115?12:-11),angle);
 realAlt=clamp(c.lat*.62+6,-55,64);dirty=1
}
// Keep the visual orbit separate from the selected device and all routing.
// Units sent over Duet are milliradians and thousandths of the ellipse ratio.
const defaultBelt={tilt:-.48,open:.318,phase:0};
let belt={...defaultBelt},goal={...defaultBelt},spark=null,hover=null,lastTap=null;
let offsetMs=0,clockTarget=0;
function sampleClock(value){
 if(!mobile)return;
 clockTarget=online()&&Number.isInteger(value)&&Math.abs(value)<=43200000?value:0;
 if(!latest||document.hidden)offsetMs=clockTarget
}
const wrap=a=>Math.atan2(Math.sin(a),Math.cos(a));
const band=id=>id==='desk'?0:1;
function view(hit=0){
 if(!online())return;
 const ring={tilt:Math.round(goal.tilt*1000),open:Math.round(goal.open*1000),phase:Math.round(wrap(goal.phase)*1000),hit};
 send('view',{x:Math.round(((realAngle+9000+180)%360-180)*10),y:Math.round(realAlt*10),style,ring});
}
function flash(id){
 spark={id,at:now()};dirty=1
}
function mirror(b,first){
 if(!b||!Number.isInteger(b.tilt)||!Number.isInteger(b.open)||!Number.isInteger(b.phase)||
   b.tilt< -750||b.tilt> -160||b.open<220||b.open>500||Math.abs(b.phase)>3142)return;
 goal={tilt:b.tilt/1000,open:b.open/1000,phase:b.phase/1000};
 // On a fresh mount restore the orientation, never replay an old tap.
 if(!first&&(b.hit===1||b.hit===2))flash(b.hit===1?'desk':'phone')
}
function resetRing(announce=true){
 goal={...defaultBelt};spark=null;lastTap=null;dirty=1;
 if(announce){pulse(7);note('星环已归位',focus,'ok',1080);view()}
}
function ringAction(id,inspect=false){
 if(!state.enabled||menuKind||sc.flight||state.event?.code==='pending')return;
 if(id!==role&&!online()){note('另一台设备尚未开启共轨',id,'link');return}
 if(id===focus)pulse(8);
 select(id);flash(id);view(1+band(id));
 if(inspect){
  if(info(id)?.rows?.length)menu('list');
  else note(device[id]+'暂无线路可选，请先连接',id,'link',2000);
 }else{
  const r=current(id);
  note(device[id]+(r?' · '+label(r)+' '+number(id,r)+(r.ms?' · '+r.ms+' ms':''):' · 尚未选线'),id,id,1760)
 }
}
function finishTap(d,e){
 const p=lastTap;
 if(p&&now()-p.at<=318&&Math.hypot(e.clientX-p.x,e.clientY-p.y)<26){
  if(d.orbit)resetRing();else recenter();
  return
 }
 lastTap={x:e.clientX,y:e.clientY,at:now()};
 if(d.orbit)ringAction(d.orbit.id)
}
function endAim(discard=false){
 const held=drag;
 if(!held)return;
 clearTimeout(held.timer);drag=null;
 if(discard&&held.orbit&&held.moved){goal=held.start;view()}
 dirty=1;stage.classList.remove('turning')
}
function beginAim(e,pin=''){
 if(!e.isPrimary||e.button!==0||sc.flight||!state.enabled||hold||drag||menuKind||!M.R||state.event?.code==='pending')return;
 const orbit=pin?{id:pin,theta:M.rings[band(pin)][3]}:onRing(e.clientX,e.clientY,e.pointerType);
 e.currentTarget.setPointerCapture(e.pointerId);
 hover=null;
 const d=drag={id:e.pointerId,at:now(),x:e.clientX,y:e.clientY,a:realAngle,b:realAlt,orbit,moved:false,
   start:{...goal},radius:M.R,threshold:e.pointerType==='touch'?8:5};
 if(!orbit)return;
 dirty=1;
 d.timer=setTimeout(()=>{
   if(stopped||drag!==d||d.moved||document.hidden||menuKind||!state.enabled)return;
   d.long=true;lastTap=null;
   ringAction(orbit.id,true)
 },510)
}
function turnBelt(d,dx,dy){
 // Resolve the gesture on the plane of the projected orbit. At the ends a
 // vertical drag tilts the plane. Near its middle it opens the ellipse.
 const a=d.start.tilt,c=Math.cos(a),s=Math.sin(a);
 const h=(dx*c+dy*s)/d.radius,v=(dy*c-dx*s)/d.radius;
 const co=Math.cos(d.orbit.theta),si=Math.sin(d.orbit.theta);
 goal.tilt=clamp(a+(co*v-si*d.start.open*h)*.76,-.75,-.16);
 goal.open=clamp(d.start.open+si*si*si*v*.73,.22,.50);
 goal.phase=wrap(d.start.phase+(v*co*d.start.open-h*si)*1.15)
}
function menu(kind){
 menuKind=kind;showPicks(false);policyNote='';
 $('panel').classList.toggle('policy-view',kind==='services');
 $('panel').scrollTop=0;
 $('services').hidden=kind!=='services';
 if(kind==='services')servicePanel();
 if(kind==='options')modePanel();
 stage.classList.toggle('open',!!kind);$('panel').inert=!kind;
 $('options').setAttribute('aria-expanded',String(kind==='options'));
 $('choices').hidden=kind!=='list';$('preferences').hidden=kind!=='options';
 ui.querySelector('h3').textContent=kind==='list'?device[focus]+'的线路':kind==='services'?'电脑应用分流':'共轨设置';
 if(kind==='list'){renderRows();const pick=$('choices').querySelector('.active');$('choices').scrollTop=pick?Math.max(0,pick.offsetTop-$('choices').offsetTop-$('choices').clientHeight*.4):0}
}
function back(){
 if(picking){showPicks(false);return}if(menuKind){menu('');return}
 if(stopped)return;stopped=true;endAim();
 if(hold)clearTimeout(hold.timer);clearTimeout(scrollJob);clearTimeout(resizeTimer);cancelAnimationFrame(raf);listeners.abort();
 send('close');live=null;dialog.close();dialog.remove();
 clearTimeout(confirmTimer);SK.dispose?.($('planet'));gl=null
 document.dispatchEvent(new CustomEvent('orbitDuetVisibility',{detail:false}))
}
function centerCard(i,instant=false){
 const el=cards[i],reel=$('reel');
 if(!el||!el.isConnected||hold)return;
 const left=Math.max(0,el.offsetLeft-reel.offsetLeft-(reel.clientWidth-el.clientWidth)/2);
 clearTimeout(scrollJob);
 reel.scrollTo({left,behavior:less||instant?'instant':'smooth'});
 scrollJob=setTimeout(()=>{
  if(stopped||hold||!el.isConnected||!el.classList.contains('selected'))return;
  const b=el.getBoundingClientRect(),a=reel.getBoundingClientRect();
  if(b.right>a.right+1||b.left<a.left-1)reel.scrollTo({left:Math.max(0,el.offsetLeft-reel.offsetLeft),behavior:'instant'})
 },650);
}
function select(id){
 if(!state.enabled)return;
 if(id!==role&&!online()){note('另一台设备尚未开启共轨',id,'link');return}
 if(focus===id){centerCard(sc[id]);return}
 focus=id;lastSelection='';pulse();update();note('正在操作'+device[id],id,id,1350);
}
function pageInfo(){
 const el=$('reel');$('prev').disabled=el.scrollLeft<=3;$('next').disabled=el.scrollLeft+el.clientWidth>=el.scrollWidth-3;
 $('paging').hidden=el.scrollWidth<=el.clientWidth+2
}
function cardArt(city){
 const url=city.art&&(mobile?city.art+'.svg':window.OrbitDuetPictures?.[city.art]);
 if(url)return 'url("'+url+'")';
 const h=(city.i*69+11)%360;
 return 'radial-gradient(ellipse 80% 130% at 80% 150%,#0c1633 69%,#9ebaff 70%,transparent 73%),radial-gradient(circle at 68% 35%,#fff2d8 0 8%,transparent 9%),linear-gradient(145deg,hsl('+h+' 51% 29%),hsl('+(h+45)+' 66% 68%))'
}
function vignette(c){
 const rand=SK.prng(3101+c.i*43),a=[
 ['#3f4688','#45c5cf','#ffe3a0','#173e5a'],['#66488f','#fa9c9c','#ffe3c5','#31234c'],
 ['#1a3169','#526bcb','#ffc5b0','#131942'],['#472454','#d26089','#ffdfb4','#341a4a'],
 ['#074864','#32a6bd','#ffcc9d','#102e4f'],['#162951','#617cc1','#f6c8de','#13224d']
 ][c.i%6],key='sky'+c.i;
 let art='<svg viewBox="0 0 400 220" preserveAspectRatio="xMidYMid slice"><defs><linearGradient id="'+key+'" x2="0" y2="1"><stop stop-color="'+a[0]+'"/><stop offset=".55" stop-color="'+a[1]+'"/><stop offset=".81" stop-color="'+a[2]+'"/><stop offset="1" stop-color="'+a[1]+'"/></linearGradient></defs><rect width="400" height="220" fill="url(#'+key+')"/>';
 art+='<circle cx="'+(156+rand()*119)+'" cy="77" r="32" fill="#fff3da" opacity=".82"/>';
 for(let j=0;j<12;j++)art+='<rect x="'+(rand()*390-80)+'" y="'+(22+rand()*92)+'" width="'+(120*rand()+30)+'" height="'+(1+rand()*2)+'" fill="white" opacity=".16" rx="3"/>';
 for(let j=0;j<3;j++){
  let path='M0 200 ';
  for(let x=-10;x<436;x+=28)path+='L'+x+' '+(116+j*13+rand()*12-27*Math.cos(c.i+j+x*.017));
  art+='<path fill="'+a[3]+'" opacity="'+(.18+.11*j)+'" d="'+path+'L430 218H0Z"/>'
 }
 art+='<g fill="'+a[3]+'">';
 for(let x=0;x<415;x+=15){
  const y=110+rand()*45;
  art+='<rect x="'+x+'" y="'+y+'" width="17" height="'+(172-y)+'"/>';
  for(let l=0;l<7;l++)art+='<rect x="'+(x+rand()*12)+'" y="'+(y+rand()*(167-y))+'" width="3" height="2" fill="#ffe0ae" opacity=".56"/>'
 }
 if(c.region==='tw'){
  art+='<path d="M262 166L254 113H274L268 166ZM258 42L261 34H267L270 42ZM261 34L264 12L266 34Z"/>';
  for(let j=0;j<9;j++)art+='<path d="M251 '+(41+9*j)+'h26l-3 8h-20Z"/><path stroke="#9ddce0" stroke-width="1" d="M253 '+(42+9*j)+'h22"/>'
 }else if(c.region==='au'){
  art+='<path fill="#ffebd5" d="M224 159Q210 129 180 99Q241 107 259 159Q258 109 225 72Q307 87 317 159Q324 124 368 116L338 159Z"/><path fill="#425787" d="M219 159Q189 109 180 99Q239 127 238 159ZM242 159Q249 107 225 72Q280 117 270 159ZM304 159Q321 131 368 116L322 159Z"/><path fill="#d29d84" d="M167 159h192v7H167Z"/>'
 }else{
  art+='<path d="M262 135L266 74H259V62H266L269 29L272 62H280V74H273L281 135Z"/><path stroke="#ffbdad" stroke-width="2" d="M259 65H280M259 71H280"/>'
 }
 art+='</g><path d="M0 171H400" stroke="#faeac8" stroke-width="2"/>';
 for(let j=0;j<60;j++)art+='<path d="M'+Math.round(rand()*420-10)+' '+Math.round(174+rand()*46)+'h'+(3+Math.round(rand()*20))+'" stroke="#fcecd5" stroke-width="2" opacity=".58"/>';
 return art+'</svg>'
}
function renderCards(){
 const reel=$('reel'),s=info(focus),a=sc[focus];
 const visible=cities.filter(c=>s?.rows.some(r=>r.region===c.region));
 const key=focus+':'+visible.map(c=>c.region).join('.');
 if(key!==catalogKey&&!hold){
   catalogKey=key;reel.replaceChildren();cards=[];
   for(const city of visible){
     const i=city.i,el=document.createElement('button');el.className='route';el.type='button';
     el.style.setProperty('--art',cardArt(city));el.dataset.region=city.region;
     el.innerHTML='<span class="art"></span><strong>'+city.label+'</strong><small></small><div class="mini"></div>';
     if(!city.art)el.querySelector('.art').innerHTML=vignette(city);el.setAttribute('aria-label',city.label+'线路');
     el.addEventListener('pointerdown',e=>pickup(e,el,i));el.addEventListener('click',e=>{if(e.detail===0)cast(i,focus)});
     reel.append(el);cards[i]=el
   }
   if(!visible.length){const empty=document.createElement('div');empty.className='empty';empty.textContent=focus===role?'请先回到星轨，选择订阅并连接':'等待对方提供可用线路';reel.append(empty)}
 }
 cards.forEach((el,i)=>{
   el.classList.toggle('selected',a===i);el.setAttribute('aria-pressed',String(i===a));
   const options=match(focus,i),r=a===i?current(focus):options[0];
   el.querySelector('small').textContent=(r?.ms?r.ms+' ms  ·  ':'')+options.length+' 条线路';
   const html=['desk','phone'].filter(id=>sc[id]===i).map(id=>'<i class="'+(focus===id?'own':'')+'" data-icon="'+id+'">'+icon(id)+'</i>').join('');
   if(el.mark!==html){el.querySelector('.mini').innerHTML=html;el.mark=html}
 });
 if(menuKind==='list')renderRows();pageInfo()
}
function renderRows(){
 const box=$('choices'),s=info(focus),owner=focus,fragment=document.createDocumentFragment();
 const key=owner+':'+JSON.stringify(s);
 if(box.memo===key&&box.childNodes.length)return;
 box.memo=key;
 if(!s?.rows.length){box.textContent='还没有可选择的线路';return}
 for(const c of cities){
  const rows=s.rows.filter(r=>r.region===c.region);
  if(!rows.length)continue;
  const h=document.createElement('h4');h.textContent=c.label+' · '+rows.length;fragment.append(h);
  rows.forEach((row,k)=>{
   const el=document.createElement('button');el.className='od-row'+(s.current===row.id?' active':'');
   el.innerHTML='<i>'+icon(s.current===row.id?'ok':'globe')+'</i>'+c.label+' '+String(k+1).padStart(2,'0')+'<small>'+(row.ms?row.ms+' ms':s.current===row.id?'当前使用':'未测速')+'</small>';
   el.onclick=()=>{menu('');if(focus===owner)cast(c.i,owner,false,row.id)};fragment.append(el)
  })
 }
 const pos=box.scrollTop;box.replaceChildren(fragment);box.scrollTop=pos
}
function cast(i,to,forward=false,exact=''){
 const source=info(to);
 if(!state.enabled)return;
 if(expectPolicy||state.servicePending){note('正在确认应用分流',to,'wave');return}
 if(!source||to!==role&&!online()){note('请在另一台设备开启共轨',to,'link');return}
 if(state.event?.code==='pending'||now()<pendingSend){note('正在确认上次选择',to,'wave');return}
 if(!source.ready){note(device[to]+'暂时无法换线，请先在星轨连接',to,'broken');return}
 if(i<0||!cities[i]||i===cities.length-1&&!exact){
   if(to===focus)menu('list');else note('请点选对方设备，再选择具体线路',to,'link');
   return
 }
 const available=match(to,i);
 const row=exact?available.find(r=>r.id===exact):available[0];
 if(!row){note(device[to]+'没有这个地区的可用线路',to,'broken');return}
 if(row.id===source.current){note(device[to]+'已在使用这条线路',to);return}
 pendingSend=now()+840;
 note('正在联系'+device[to],to,'link',1450);send('switch',{to,route:row.id});pulse(11)
}
const modeNames={solo:'各自独立',follow:'双端同行',smart:'智能协同'};
const strategyNames={base:'跟随电脑',rule:'规则模式',global:'全局模式',pin:'专属线路',pause:'暂停新连接'};
const applications={github:'GitHub',claude:'Claude'};
let selectedApp='github',picking=false,expectPolicy=null,confirmTimer=0,policyNote='',cachedRows='';
const services=()=>state.enabled&&(!mobile||online()&&state.syncReady)?state.services:null;
function policyHint(value){
 if(value?.policy!=='pin')return strategyNames[value?.policy]||'跟随电脑';
 const row=info('desk')?.rows.find(r=>r.id===value.route);
 return row?label(row)+' '+number('desk',row):'专属线路不可用';
}
function modePanel(){
 const mode=state.mode||'solo',peerMode=state.peerMode||'solo',ready=online()&&state.syncReady;
 $('pairSettings').hidden=!state.enabled;
 $('apps').hidden=!state.enabled;
 $('pin-'+remote).style.visibility=online()?'visible':'hidden';
 $('pin-'+remote).disabled=!online();
 ui.querySelector('.od-device strong').textContent=mobile?'已绑定的电脑':'这台电脑';
 $('modeBadge').textContent=mode==='solo'?'':modeNames[mode];
 $('modeBadge').hidden=mode==='solo';$('apps').title='电脑应用分流 · GitHub 和 Claude';
 $('peerMode').textContent=ready?device[remote]+' · '+modeNames[peerMode]:online()?'对方需更新':'未连接';
 ui.querySelectorAll('[data-mode]').forEach(b=>{
   const chosen=b.dataset.mode===mode;
   b.classList.toggle('on',chosen);b.setAttribute('aria-pressed',String(chosen));
   b.disabled=b.dataset.mode!=='solo'&&!ready
 });
 $('modeHelp').textContent=mode==='follow'?'一端更换地区，另一端会试连同地区线路。出口 IP 可能不同。':mode==='smart'?'结合两端延迟，持续偏慢时先试连本机同地区的更快线路。':'两台设备各选各的线路。你也可以点选另一台设备，替它换线。';
 const reason={guard:'已保留手选线路或备用守护',weak:'正在观察延迟变化',missing:'本机没有合适的线路',pending:'正在试连新线路',ok:'已完成协作换线',failed:'试连未通过，已停止本次切换'};
 $('modeNote').textContent=mode==='solo'?(ready?'自动协作需两端选择相同模式，仅本次运行有效。':'连接并更新两端后可开启自动协作。'):!ready?'等待重新连接':peerMode!==mode?'还需在'+device[remote]+'选择「'+modeNames[mode]+'」':(reason[state.autoReason]||'双方已开启 · 手选优先，仅本次运行有效');
 for(const id of ['desk','phone']){
  const p=$(id+'Health'),row=current(id);
  p.textContent=device[id]+' · '+(row?label(row):'未选线')+'  '+(row?.ms?row.ms+' ms':row?'未测速':'');
 }
 $('health').hidden=!online()
}
function showPicks(active){
 picking=active;$('picks').hidden=!active;$('strategies').hidden=active;
 if(active){cachedRows='';$('pickRows').scrollTop=0}
}
function servicePanel(){
 const cfg=services(),can=!!(cfg?.available&&(!mobile||cfg.allow)),pending=!!(expectPolicy||state.servicePending);
 $('allowService').hidden=mobile||!cfg;
 $('allowService').setAttribute('aria-checked',String(!!cfg?.allow));
 $('allowService').disabled=pending;
 $('serviceFlag').textContent=cfg?.allow?'手机可调整':mobile?'待授权':'电脑本地';
 $('serviceTip').textContent=!cfg?(mobile?'请连接开启共轨的新版电脑。':'请先开启共轨。'):mobile&&!cfg.allow?'请在电脑的「共轨 → 应用分流」里允许手机调整。':!cfg.available?'请在电脑上连接星轨原生系统代理。启用守护或特殊保护时，此功能可能暂停。':'';
 $('serviceTip').hidden=!$('serviceTip').textContent;
 $('policyBody').hidden=!can;
 $('apps').classList.toggle('customized',!!cfg&&['github','claude'].some(k=>cfg[k]?.policy!=='base'));
 if(!can){showPicks(false);return}
 ui.querySelectorAll('[data-service]').forEach(b=>{
   b.setAttribute('aria-pressed',String(selectedApp===b.dataset.service));
   b.querySelector('small').textContent=policyHint(cfg[b.dataset.service]);b.disabled=pending;
 });
 const curr=cfg[selectedApp];
 ui.querySelectorAll('[data-policy]').forEach(b=>{
  b.disabled=pending;b.setAttribute('aria-pressed',String(curr?.policy===b.dataset.policy))
 });
 $('pinHint').textContent=curr?.policy==='pin'?policyHint(curr)+' · 失效时不直连':'单独指定线路，失效时不改为直连';
 $('policyFeedback').textContent=pending?'正在等待电脑确认…':policyNote;
 $('policyDetails').textContent='仅影响经过星轨且能识别为 '+applications[selectedApp]+' 的新连接。已建立的连接不会中断。重启或更换配置后请重新设置。';
 if(picking)renderPicks(cfg)
}
function renderPicks(cfg){
 const rows=info('desk')?.rows||[],box=$('pickRows'),key=selectedApp+cfg.epoch+JSON.stringify(rows);
 if(key===cachedRows)return;
 cachedRows=key;
 const frag=document.createDocumentFragment(),selected=cfg[selectedApp]?.route;
 for(const c of cities){
   const list=rows.filter(r=>r.region===c.region);if(!list.length)continue;
   const heading=document.createElement('h4');heading.textContent=c.label+' · '+list.length;frag.append(heading);
   list.forEach((row,i)=>{
    const b=document.createElement('button');b.className='od-row'+(row.id===selected?' active':'');
    b.innerHTML='<i>'+icon(row.id===selected?'ok':'globe')+'</i>'+c.label+' '+String(i+1).padStart(2,'0')+'<small>'+(row.ms?row.ms+' ms':'未测速')+'</small>';
    b.onclick=()=>{if(cfg.epoch===services()?.epoch&&picking)sendPolicy('pin',row.id)};
    frag.append(b)
   })
 }
 const top=box.scrollTop;box.replaceChildren(frag);box.scrollTop=top;
 if(!rows.length)box.textContent='当前没有可选线路'
}
function sendPolicy(policy,route=''){
 const cfg=services();if(expectPolicy||state.servicePending||!cfg?.available||mobile&&!cfg.allow)return;
 if(policy==='pin'&&!route){showPicks(true);servicePanel();return}
 if(cfg[selectedApp]?.policy===policy&&(policy!=='pin'||cfg[selectedApp]?.route===route)){showPicks(false);return}
 expectPolicy={policy,route,app:selectedApp,ack:cfg.ack};policyNote='';
 showPicks(false);servicePanel();
 clearTimeout(confirmTimer);
 confirmTimer=setTimeout(()=>{if(!stopped&&expectPolicy){expectPolicy=null;policyNote='尚未确认，请查看电脑的实际设置。';servicePanel()}},16000);
 send('service',{app:selectedApp,policy,route,epoch:cfg.epoch});pulse()
}
function policyReply(){
 const task=expectPolicy,cfg=services();if(!task)return;
 if(!cfg||!cfg.allow&&mobile){expectPolicy=null;clearTimeout(confirmTimer);policyNote='';return}
 if(cfg.ack===task.ack&&(!mobile||state.servicePending||!['unknown','stale','blocked','busy'].includes(state.serviceResult)))return;
 if(state.servicePending)return;
 const status=mobile&&state.serviceResult||cfg.code,answer=cfg[task.app];
 if(!status||status==='pending')return;
 const success=status==='ok'&&answer?.policy===task.policy&&(task.policy!=='pin'||answer.route===task.route);
 expectPolicy=null;clearTimeout(confirmTimer);
 policyNote=success?applications[task.app]+' 已设为'+policyHint(answer):({stale:'电脑状态已变化，请重新选择。',blocked:'电脑暂时不允许更改。',busy:'请稍后再试。'})[status]||'未能确认更改，请核对电脑。';
 pulse(success?12:18)
}
$('options').onclick=()=>menu('options');
$('apps').onclick=$('openServices').onclick=()=>menu('services');
$('allowService').onclick=()=>{if(!mobile&&services()){send('allowService',{allow:!services().allow});pulse()}};
$('pickBack').onclick=()=>showPicks(false);
for(const b of ui.querySelectorAll('[data-mode]'))b.onclick=()=>{pulse();send('mode',{mode:b.dataset.mode})};
for(const b of ui.querySelectorAll('[data-service]'))b.onclick=()=>{selectedApp=b.dataset.service;policyNote='';showPicks(false);servicePanel()};
for(const b of ui.querySelectorAll('[data-policy]'))b.onclick=()=>sendPolicy(b.dataset.policy);

function update(){
 dirty=1;modePanel();servicePanel();
 const on=online(),snap=info(focus),c=current(focus),i=lookup(c?.region);
 stage.dataset.focus=focus;stage.classList.toggle('less',less);
 stage.classList.toggle('disabled',!state.enabled);$('permission').hidden=!!state.enabled;
 $('status').className='status'+(on?' live':'');
 $('presence').textContent=on?(mobile?'已连电脑':'手机已连接'):state.enabled?'等待'+device[remote]:state.bound?'互联已绑定':'等待互联';
 $('enable').disabled=!state.bound;
 $('why').textContent=state.writeFailed?'无法保存设置，本次已关闭。重启前请检查存储并重试。':state.bound?(mobile?'仅对已绑定的电脑有效，可随时关闭。':'换线会结束与电脑旧线路绑定的备用守护。'):'请先在星轨互联中绑定设备，开启无线互联和遥控。';
 $('disable').hidden=!state.enabled;
 $('motion').setAttribute('aria-checked',String(less));
 [...$('styles').children].forEach((b,k)=>b.classList.toggle('on',k===+(style==='moons')));
 if(!state.enabled)return;
 for(const f of ['desk','phone']){
  sc[f]=lookup(current(f)?.region);
  for(const prefix of ['choose-','pin-'])$(prefix+f).setAttribute('aria-pressed',String(focus===f));
 }
 const target=device[other(focus)],city=cities[i],next=focus+'-'+(c?.id||'none');
 const changed=lastSelection!==next;
 $('send').querySelector('span').textContent='传给 '+target;
 $('send').disabled=!on||!city||!!(state.event?.code==='pending');
 $('catalog').disabled=!snap?.rows?.length;
 $('instruction').querySelector('span').textContent=on?(portrait?'上滑传给':'轻点切换，向上拖动卡片传给')+target:'在'+device[remote]+'上也开启共轨';
 $('city').classList.toggle('long',(city?.label||'等待连接').length>=4);$('city').textContent=city?.label||(snap?.ready?'选择线路':'等待连接');
 $('english').textContent=city?.en||'';
 $('ms').textContent=c?.ms?c.ms+' ms':c?'当前线路':'尚未选线';
 $('feel').textContent=snap?.ready?device[focus]+'使用中':'请先在'+device[focus]+'上连接';
 $('sequence').textContent=c?'·  '+number(focus,c):'';
 if(changed&&!less&&lastSelection)ui.querySelector('.identity').animate([{opacity:.14,transform:'translateY(5px)'},{opacity:1,transform:'none'}],{duration:430,easing:'cubic-bezier(.2,.75,.2,1)'});
 renderCards();
 if(changed){
  lastSelection=next;centerCard(i,!announced);
  if(!sc.flight&&!drag&&!state.view)jump(i);
 }
}
function receive(data){
 if(stopped||!data||data.type!=='duet')return;
 const old=state;state=data;sampleClock(data.ringClockOffset);policyReply();
 if(drag&&(!state.enabled||state.event?.code==='pending'||old.online!==state.online||old.peerEnabled!==state.peerEnabled)){endAim();hover=null;lastTap=null}
 if(!state.enabled){spark=null;hover=null;lastTap=null;goal={...defaultBelt}}
 if(hold&&(!data.enabled||online()!==!!(old.enabled&&old.online&&old.peerEnabled)||data.event?.code==='pending'))endDrag({pointerId:hold.id,clientX:hold.x,clientY:hold.y},true);
 if(focus!==role&&!online()){if(menuKind==='list')menu('');focus=role;alertText=null}
 if(!data.enabled){sc.returning=null;sc.flight=null;focus=role;sc.phone=sc.desk=-1;lastSelection='';$('reel').replaceChildren();$('choices').replaceChildren();catalogKey='';cards=[];alertText=null;lastView=''}
 if(announced&&old.enabled!==data.enabled)menu('');
 let v=state.view;
 if(v&&v.id!==lastView&&online()){
   lastView=v.id;
   if(!drag){hover=null;realAngle=nearest(v.x/10,angle);realAlt=v.y/10;style=v.style;mirror(v.ring,!announced||!old.online||!old.peerEnabled||document.hidden);dirty=1}
 }
 const ev=data.event,stamp=ev?ev.id+'-'+ev.code:'';
 if(ev&&stamp!==evt&&(announced||ev.code==='pending')&&data.enabled){
   const s=info(ev.to),row=s?.rows.find(r=>r.id===ev.route),i=lookup(row?.region),to=device[ev.to];
   if(ev.to===role&&focus!==role){if(menuKind==='list')menu('');focus=role;}
   if(ev.code==='pending'){
    sc.flight=i>=0?{...ev,i,at:now()-(ev.from!==role?380:0),duration:1850,fail:false}:null;
    alertText=null;jump(i);pulse(7)
   }else{
    const ok=ev.code==='ok'||ev.code==='same';
    const message=({ok:to+'已切换至'+label(row)+' '+number(ev.to,row),same:to+'已在使用这条线路',blocked:to+'暂时不允许换线',stale:'线路已变化，请重新选择',failed:'这次换线没有成功',busy:to+'正在操作，请稍后再试',offline:to+'当前不可用',unknown:'结果尚未确认，请查看'+to+'当前线路'})[ev.code]||'请检查当前线路';
    if(sc.flight?.id===ev.id)sc.flight.fail=!ok;
    if(ok&&ev.from!==ev.to&&ev.code==='ok')sc.returning={at:now(),to:ev.to};if(ok)jump(i);else{warningUntil=now()+2900;sc.flight=null;jump(lookup(current(focus)?.region))}
    note(message,ev.to,ok?'ok':'broken',ok?2900:4000);pulse(ok?13:18);
   }
 }
 evt=stamp;update();announced=true;
}
function title(t){
 let text='',mark='link',tint=color[focus];
 if(drag?.orbit&&drag.moved){
  text=online()?'共享星环 · 双击归位':'双击星环归位';mark='link';tint=color[drag.orbit.id]
 }else if(hold?.active){
  text='向上推出，传给'+device[other(focus)];mark='up'
 }else if(alertText&&t<alertText.end){
  text=alertText.text;mark=alertText.symbol;tint=mark==='broken'?'#ffc477':alertText.c
 }else if(state.event?.code==='pending'){
  const ev=state.event,r=info(ev.to)?.rows.find(row=>row.id===ev.route);
  text=device[ev.to]+'正在确认'+label(r)+'线路';tint=color[ev.to];mark='wave'
 }
 const el=$('caption');
 if(el.memo!==text+mark+tint){
   el.memo=text+mark+tint;el.classList.toggle('visible',!!text);
   if(text){el.style.setProperty('--signal',tint);$('caption-text').textContent=text;put($('caption-icon'),mark)}
 }
}
function recenter(){resetRing(false);realAngle=nearest(131,angle);realAlt=24;view();dirty=1}
$('back').onclick=back;$('close').onclick=$('veil').onclick=()=>menu('');
$('options').onclick=()=>menu('options');$('catalog').onclick=()=>menu('list');
$('enable').onclick=()=>{pulse();send('enable')};$('disable').onclick=()=>{pulse();send('disable')};
$('send').onclick=()=>cast(sc[focus],other(focus),true);
$('motion').onclick=()=>{less=!less;dirty=1;update()};
$('home').onclick=()=>{menu('');recenter()};
for(const f of ['desk','phone'])$('choose-'+f).onclick=()=>select(f);
[...$('styles').children].forEach((b,i)=>b.onclick=()=>{style=i?'moons':'dust';view();menu('');dirty=1;update()});
for(const id of ['prev','next'])$(id).onclick=()=>$('reel').scrollBy({left:$('reel').clientWidth*.76*(id==='next'?1:-1),behavior:less?'instant':'smooth'});
$('reel').onscroll=pageInfo;
dialog.addEventListener('cancel',e=>{e.preventDefault();back()});
bind(window,'keydown',e=>{
 if(e.key==='Escape'){e.preventDefault();e.stopImmediatePropagation();back()}
},true);
bind(document,'visibilitychange',()=>{if(!document.hidden&&!stopped){send('open');latest=0;dirty=1}});
function out(v){if(v.t==='aim')view();else if(v.t==='home')recenter()}
function pickup(e,el,i){
 clearTimeout(scrollJob);
 if(!e.isPrimary||e.button!==0||hold||drag||sc.flight||state.event?.code==='pending')return;
 el.setPointerCapture(e.pointerId);
 hold={el,i,focus,x:e.clientX,y:e.clientY,id:e.pointerId,top:el.getBoundingClientRect().top,active:false,at:performance.now()};
 hold.timer=setTimeout(()=>{if(hold&&hold.i===i&&!hold.active)engage(hold)},340);
}
function engage(h){
 if(h.active)return;
 h.active=true;h.el.classList.add('dragging');pulse(9);
 const clone=h.el.cloneNode(true);
 clone.classList.remove('dragging','cue');clone.style.width=h.el.offsetWidth+'px';clone.style.height=h.el.offsetHeight+'px';
 const liftEl=$('lift');liftEl.replaceChildren(clone);liftEl.style.opacity='1';liftEl.style.transition='none';
 moveClone(h.x,h.y,0);
}
function moveClone(x,y,dy){
 const t=clamp(dy/(H*.28));
 $('lift').style.transform='translate('+x+'px,'+(y-22)+'px) translate(-50%,-50%) rotate('+(-4+t*4)+'deg) scale('+(1.02-.75*t)+')'
}
const throwLine=()=>portrait?42:Math.max(38,H*.056);
function endDrag(e,discard=false){
 if(drag&&drag.id===e.pointerId){
   const d=drag;
   endAim(discard);
   if(!discard&&!d.long&&state.enabled){
    if(!d.moved&&Math.hypot(e.clientX-d.x,e.clientY-d.y)<=d.threshold)finishTap(d,e);
    else{lastTap=null;view()}
   }
 }
 if(!hold||hold.id!==e.pointerId)return;
 const h=hold;hold=null;
 clearTimeout(h.timer);const dy=h.y-e.clientY,dx=Math.abs(h.x-e.clientX);
 const sent=!discard&&dy>throwLine()&&dy>dx*.4;
 if(h.active){
   h.el.classList.remove('dragging');
   const el=$('lift');el.style.transition='opacity .15s,transform .3s cubic-bezier(.2,.8,.15,1)';el.style.opacity='0';
   if(sent)moveClone(e.clientX,e.clientY-23,H);
   else{const b=h.el.getBoundingClientRect();el.style.transform='translate('+b.left+'px,'+b.top+'px)'}
 }
 if(discard||h.focus!==focus)return;
 if(sent){originHit={x:e.clientX/W,y:e.clientY/H,at:now()};cast(h.i,other(focus),true)}
 else if(!h.active&&dx<12&&Math.abs(dy)<14){cast(h.i,focus)}
 else if(h.active)note('再往上推一点，传给'+device[other(focus)],focus,'up',1600);
}
bind(window,'pointermove',e=>{
 if(drag&&drag.id===e.pointerId){
   const dx=e.clientX-drag.x,dy=e.clientY-drag.y;
   if(drag.long)return;
   if(!drag.moved&&Math.hypot(dx,dy)<drag.threshold)return;
   drag.moved=true;clearTimeout(drag.timer);
   if(drag.orbit){
     turnBelt(drag,dx,dy);stage.classList.add('turning')
   }else{
     realAngle=clamp(drag.a-dx*66/drag.radius,-715,715);
     realAlt=clamp(drag.b+dy*55/drag.radius,-62,72)
   }
   if(now()-lastAim>112){lastAim=now();view()}
   dirty=1;
 }
 if(!hold||hold.id!==e.pointerId)return;
 const dy=hold.y-e.clientY,dx=Math.abs(hold.x-e.clientX);
 if(!hold.active&&dx>15&&dx>Math.abs(dy)*1.5){endDrag(e,true);return}
 if(!hold.active&&dy>8)engage(hold);
 if(hold.active)moveClone(e.clientX,e.clientY,dy)
});
bind(window,'pointerup',e=>endDrag(e));
bind(window,'pointercancel',e=>endDrag(e,true));
bind(window,'blur',()=>{endAim(true);if(hold)endDrag({pointerId:hold.id},true);hover=null;lastTap=null});
bind(document,'visibilitychange',()=>{if(document.hidden){endAim(true);lastTap=null;hover=null;spark=null}});
for(const f of ['desk','phone']){
 const pin=$('pin-'+f);
 pin.addEventListener('pointerdown',e=>beginAim(e,f));
 pin.addEventListener('lostpointercapture',e=>{if(drag?.id===e.pointerId)endAim(true)});
 pin.onclick=e=>{if(e.detail===0)ringAction(f)};
 pin.onkeydown=e=>{
   if(!state.enabled||menuKind||drag||!['ArrowLeft','ArrowRight','ArrowUp','ArrowDown','Home'].includes(e.key))return;
   e.stopPropagation();e.preventDefault();
   if(e.key==='Home'){resetRing();return}
   goal.tilt=clamp(goal.tilt+({'ArrowLeft':-.04,'ArrowRight':.04}[e.key]||0),-.75,-.16);
   goal.open=clamp(goal.open+({'ArrowUp':-.025,'ArrowDown':.025}[e.key]||0),.22,.5);
   dirty=1;view()
 }
}
$('dragger').addEventListener('pointerdown',e=>beginAim(e));
$('dragger').addEventListener('lostpointercapture',e=>{if(drag?.id===e.pointerId)endAim(true)});
$('dragger').addEventListener('pointermove',e=>{
 if(drag||hold||!M.R||!state.enabled||e.pointerType==='touch')return;
 hover=onRing(e.clientX,e.clientY,e.pointerType);dirty=1;
 $('dragger').classList.toggle('over-ring',!!hover)
});
$('dragger').addEventListener('pointerleave',()=>{hover=null;dirty=1});
bind(window,'contextmenu',e=>e.preventDefault());
const ctx=$('trails').getContext('2d'),M={},pins=[$('pin-desk'),$('pin-phone')];
const rnd=SK.prng(994);
const motes=Array.from({length:360},(_,i)=>({a:rnd()*tau,f:rnd(),r:(rnd()-.5)*(rnd()**3*.105+.023),size:.33+.91*rnd(),c:rnd()}));
function resize(){
 endAim(true);hover=null;lastTap=null;
 W=innerWidth;H=innerHeight;
 if(!W||!H)return;
 portrait=mobile&&H>=W;small=W/H<1.21;
 stage.classList.toggle('wide',mobile&&!portrait);
 d=Math.min(devicePixelRatio,portrait?2.6:2,Math.sqrt(5000000/(W*H)));
 k=Math.min(devicePixelRatio,mobile?1.95:2,Math.sqrt((mobile?1550000:4150000)/(W*H)));
 $('trails').width=Math.round(W*d);$('trails').height=Math.round(H*d);ctx.setTransform(d,0,0,d,0,0);
 SK.paintSpace($('cosmos'),W,H,Math.min(d,1.68));

 if(!portrait)$('reel').scrollLeft=0;else centerCard(sc[focus],true);
 dirty=1;update();
}
bind(window,'resize',()=>{clearTimeout(resizeTimer);resizeTimer=setTimeout(resize,80)});
function model(t,clock,dt){
 const f=sc.flight,q=f?clamp((t-f.at)/f.duration):0;
 const s=less?1:1-Math.exp(-dt*.0068);
 focusAmount=mix(focusAmount,+(focus==='desk'),s);

 const a=1-Math.exp(-dt*(drag ? .022 : .0046));
 angle=mix(angle,realAngle,less?1:a);alt=mix(alt,realAlt,less?1:a);
 let R=portrait?Math.min(.310*W,.163*H):Math.min(.286*H,.194*W),x=portrait?.5*W:(small?.691:.656)*W,y=portrait?.392*H:.411*H;
 if(mobile&&!portrait){R=Math.min(.272*H,.184*W);x=.654*W;y=.405*H}
 // Use the peer's animation clock only for visuals. No change to the phone
 // clock, timers, VPN, or connection timeouts. Blend small changes in time.
 if(mobile&&offsetMs!==clockTarget){
   const diff=clockTarget-offsetMs;
   offsetMs=Math.abs(diff)<1||Math.abs(diff)>8000?clockTarget:mix(offsetMs,clockTarget,1-Math.exp(-dt*.0028));
 }
 let anim=less?0:((Date.now()+offsetMs)*.001)%(Math.PI*2000);
 companion=mix(companion,+(online()||!state.enabled),less?1:1-Math.exp(-dt*.004));
 amber=mix(amber,+(t<warningUntil),less?1:1-Math.exp(-dt*.007));
 const amp=f&&!less?sine(Math.min(2*q,2-2*q)):0;
 
 const tracking=drag?.orbit&&drag.moved;
 const chase=less||tracking?1:1-Math.exp(-dt*.013);
 belt.tilt=mix(belt.tilt,goal.tilt,chase);
 belt.open=mix(belt.open,goal.open,chase);
 belt.phase=wrap(belt.phase+wrap(goal.phase-belt.phase)*chase);
 const incl=belt.tilt+.012*Math.sin(anim*.103);
 const opening=belt.open+.007*Math.cos(anim*.151);
 const rings=[
  [incl,1.408,opening,.195+.22*Math.sin(anim*.147+.08)+.15*Math.sin(belt.phase)],
  [incl,1.292,opening,2.86+.21*Math.sin(anim*.161+.41)+.14*Math.sin(belt.phase)]
 ];
 const age=spark?(t-spark.at)/(less?410:1280):2;
 if(age>=1)spark=null;
 const glint=spark?1-age:0;
 dustTarget=style==='dust'?1:0;
 dustAmount=mix(dustAmount,dustTarget,s);
 Object.assign(M,{W,H,k,x,y,R,deskLevel:mobile?companion:1,phoneLevel:mobile?1:companion,amber,yaw:angle+(less||flat?0:1.65*Math.sin(anim*.19)),pitch:alt+(less||flat?0:.57*Math.sin(anim*.23)),time:anim,rings,phase:belt.phase,glint,flashId:spark?band(spark.id):0,focus:focusAmount,q,fail:f?.fail?sine((q-.53)/.26):0,dust:dustAmount*(.96+.04*amp)});
}
const world=p=>[M.x+p[0]*M.R,M.y+p[1]*M.R,p[2]];
const cityP=i=>!cities[i]||cities[i].region==='other'?[M.x,M.y,-1]:world(SK.point(0,M.pitch,M.yaw,cities[i].lat,cities[i].lon));
const ringP=(id,a)=>world(SK.ell(M.rings[id],a));
function onRing(x,y,type='mouse'){
 if(!M.R||style!=='dust'||M.dust<.42)return null;
 const dx=(x-M.x)/M.R,dy=(y-M.y)/M.R;
 const [a,,v]=M.rings[0],s=Math.sin(a),c=Math.cos(a);
 const xx=dx*c+dy*s,yy=(dy*c-dx*s)/v;
 if(yy<0&&dx*dx+dy*dy<1)return null;
 const rr=Math.hypot(xx,yy);
 const theta=Math.atan2(yy,xx),u=Math.sin(theta);
 const extent=Math.hypot(Math.cos(theta),v*u);
 const slop=type==='touch'?10:5;
 if(rr<.96||Math.abs(rr-1.335)>.181+slop/(M.R*extent))return null;
 // Where the two lanes meet at phone scale, use the near satellite instead
 // of asking a finger to hit a hairline target.
 const id=(Math.abs(rr-1.35)*v*M.R < (type==='touch'?6:2)?xx>=0:rr>1.35)?'desk':'phone';
 return {id,theta}
}
const hex=(col,a)=>col+Math.round(clamp(a)*255).toString(16).padStart(2,'0');
function halo(x,y,c,r,alpha=1){
 if(r<.01||!Number.isFinite(x+y+r))return;
 const g=ctx.createRadialGradient(x,y,0,x,y,r);g.addColorStop(0,hex(c,alpha));g.addColorStop(.19,hex(c,alpha*.5));g.addColorStop(.52,hex(c,alpha*.16));g.addColorStop(1,hex(c,0));
 ctx.fillStyle=g;ctx.fillRect(x-r,y-r,2*r,2*r)
}
function dot(x,y,r,c){ctx.beginPath();ctx.arc(x,y,r,0,tau);ctx.fillStyle=c;ctx.fill()}
function circle(x,y,r,c,w=1){ctx.beginPath();ctx.arc(x,y,r,0,tau);ctx.lineWidth=w;ctx.strokeStyle=c;ctx.stroke()}
function star(x,y,c,r,a=1){
 halo(x,y,c,r*4,.56*a);halo(x,y,c,r*1.65,.94*a);
 ctx.beginPath();ctx.moveTo(x,y-r*1.32);
 for(let i=0;i<4;i++){
  const ang=i*Math.PI/2;ctx.quadraticCurveTo(x,y,x+Math.cos(ang)*r,y+Math.sin(ang)*r*1.32);
 }
 ctx.closePath();ctx.fillStyle=hex('#fdffff',a);ctx.fill();dot(x,y,r*.32,hex('#ffffff',a));
}
// A tap sends two small showers of dust around the orbit. Mask the far
// side against the planet exactly as the shader does, even during a drag.
function ringLight(t){
 const track=drag?.orbit||hover;
 if(!spark&&!track)return;
 const size=clamp(M.R/172,.7,1.75);
 function flare(index,theta,strength,head){
  if(!strength)return;
  const pos=ringP(index,theta);
  if(pos[2]<0&&Math.hypot(pos[0]-M.x,pos[1]-M.y)<M.R)return;
  const tone=index?color.phone:color.desk;
  halo(pos[0],pos[1],tone,26*size,strength*.54);
  if(!less&&head){
   for(let k=0;k<32;k++){
    const mote=motes[index*60+k],ang=theta+(mote.f-.5)*.32;
    const [px,py,z]=ringP(index,ang);
    if(z<0&&Math.hypot(px-M.x,py-M.y)<M.R)continue;
    const q=1+(mote.c-.5)*.074;
    dot(M.x+(px-M.x)*q,M.y+(py-M.y)*q,(k%6?1:1.65)*size,hex(k%4?tone:'#fff',strength*(.4+mote.c)))
   }
  }
  if(head)dot(pos[0],pos[1],2*size,hex('#f4fbff',strength))
 }
 if(track&&(!drag||!drag.long)){
   const i=band(track.id);
   flare(i,track.theta,drag ? .88 : .49,true);
   if(drag&&!drag.moved&&!drag.long&&!less){
     const pos=ringP(i,track.theta);
     ctx.beginPath();ctx.arc(pos[0],pos[1],15*size,-Math.PI*.5,-Math.PI*.5+tau*clamp((t-drag.at)/505));
     ctx.lineWidth=1.5*size;ctx.strokeStyle=hex(color[track.id],.76);ctx.stroke()
   }
 }
 if(spark){
   const i=band(spark.id),a=M.rings[i][3],q=M.glint;
   flare(i,a,q,false);
   if(!less&&style==='dust'){
     const spin=(1-q)*Math.PI;
     for(let direction of [-1,1])flare(i,a+direction*spin,Math.sin(Math.PI*q)**.74,true)
   }
 }
}
function drawOrbit(){
 const {x,y,R,time,rings,dust}=M;
 const v=clamp(R/255,.55,2.8);
 for(let i=0;i<2;i++){
  const c=i?color.phone:color.desk,r=rings[i],id=i?'phone':'desk',theta=r[3];
  const head=ringP(i,theta);
  const level=id===role?1:companion;
  const strength=(focus===id?.87:.61)*level;
  for(let j=i;j<motes.length;j+=2){
   const m=motes[j],a=m.a+M.phase+time*(.019+.021*m.f);
   const radius=r[1]+m.r*4.5;
   const ell=SK.ell(r,a),k=radius/r[1];
   if(ell[2]<0&&Math.hypot(ell[0]*k,ell[1]*k)<1)continue;
   const px=x+ell[0]*R*k,py=y+ell[1]*R*k;
   if(Math.hypot(px-head[0],py-head[1])<.127*R)continue;
   const fade=.47+.48*Math.cos(m.a*17+time*.22);
   const alpha=dust*(.35+.79*m.c)*fade;
   if(alpha>.04)dot(px,py,m.size*v*1.1,hex(m.f>.72?c:'#f3eee4',alpha));
  }
  // A short, irregular wake of separate stones. No outline or continuous glow.
  for(let j=0;j<72;j++){
   const m=motes[i*80+j],u=(j+.75*m.f)/72;
   const a=theta+(i===0?1:-1)*(.18+u*.81);
   const p=SK.ell(r,a),z=1+(m.f-.5)*(.045+.121*u);
   const px=x+p[0]*R*z,py=y+p[1]*R*z;
   if(p[2]<0&&Math.hypot(px-x,py-y)<R)continue;
   dot(px,py,v*(.34+m.size*1.23*(1-u)),hex(m.f>.4?'#f7fcff':c,(.21+.74*m.c)*strength*(1-u*.83)));
  }
  if(flat&&level>.38){
    let shine=ctx.createRadialGradient(head[0]-R*.04,head[1]-R*.06,.004*R,head[0],head[1],R*.11);
    shine.addColorStop(0,'white');shine.addColorStop(.45,c);shine.addColorStop(1,'#121527');dot(head[0],head[1],R*.102,shine)
  }
  pins[i].style.transform='translate3d('+head[0].toFixed(2)+'px,'+head[1].toFixed(2)+'px,0)';
 }
}
function bez(points,t){
 const [p0,p1,p2,p3]=points,v=1-t;
 return [0,1].map(i=>p0[i]*v*v*v+3*p1[i]*v*v*t+3*p2[i]*v*t*t+p3[i]*t*t*t)
}
function path(points,c,w=1){
 ctx.beginPath();ctx.moveTo(...points[0].slice(0,2));ctx.bezierCurveTo(...points.slice(1).flatMap(x=>x.slice(0,2)));
 ctx.strokeStyle=c;ctx.lineWidth=w;ctx.stroke()
}
function marks(){
 const a=cityP(sc.desk),b=cityP(sc.phone),v=clamp(M.R/252,.65,1.7);
 const one=sc.desk===sc.phone;
 if(!one&&a[2]>.06&&b[2]>.06){
  const dx=b[0]-a[0],dy=b[1]-a[1],pts=[a,[a[0]+dx*.19-dy*.35,a[1]+dy*.19+dx*.35],[a[0]+dx*.74-dy*.31,a[1]+dy*.74+dx*.31],b];
  let g=ctx.createLinearGradient(...a.slice(0,2),...b.slice(0,2));
  g.addColorStop(0,'#69f5ffe0');g.addColorStop(1,'#ccaaffcd');
  ctx.setLineDash([v*1.4,v*3.45]);path(pts,g,v*1.19);ctx.setLineDash([]);
  const bead=bez(pts,.5-.5*Math.cos(M.time*1.07));halo(...bead,'#b0edff',8*v,.84);dot(...bead,1.5*v,'white');
 }
 function pin(p,c,large){
  if(p[2]<0)return;
  const [x,y]=p;
  const sz=(large?1:.78)*v;
  const pulse=(M.time*.45)%1;
  ctx.save();ctx.globalAlpha=clamp(p[2]*12);
  halo(x,y,c,32*sz,.7);
  circle(x,y,sz*(10+14*pulse),hex(c,.64*(1-pulse)),sz*1.12);
  dot(x,y,sz*9.4,'#09264a85');circle(x,y,sz*9.4,hex(c,.91),sz*1.16);
  dot(x,y,sz*5.2,c);dot(x,y,sz*3.1,'white');
  if(one)circle(x,y,sz*13.1,color.phone,sz*1.52);
  ctx.restore()
 }
 if(!one)pin(b,color.phone,focus==='phone');
 pin(a,color.desk,focus==='desk'||one);
}
function stream(fn,p,c,tail,size,strength=1){
 ctx.save();ctx.globalCompositeOperation='lighter';ctx.globalAlpha=strength;
 const n=68;let prev;
 for(let j=n;j>=0;j--){
  const frac=1-j/n,xy=fn(Math.max(0,p-tail*j/n));
  if(prev){
   ctx.beginPath();ctx.moveTo(...prev);ctx.lineTo(xy[0],xy[1]);ctx.lineCap='round';
   ctx.strokeStyle=hex(c,frac*.16);ctx.lineWidth=size*(.29+.56*frac);ctx.stroke();
   ctx.strokeStyle=hex(c,.82*frac);ctx.lineWidth=size*(.052+.18*frac);ctx.stroke();
   const m=motes[j*3];if(j%2===0)dot(xy[0]+(m.f-.5)*size*2.2,xy[1]+(m.c-.5)*size*1.38,size*.108,hex(c,.9*frac))
  }
  prev=xy;
 }
 const p0=fn(p);star(...p0.slice(0,2),c,size);
 ctx.restore()
}
function entry(incoming){
 

 return [portrait?W*.5:mobile?W*.655:M.x,mobile?-14:H+14]
}
function flightArt(t){
 const f=sc.flight,q=M.q;
 if(!f||t<f.at||less)return;
 const own=f.from===role,local=f.from===f.to;
 const c=f.fail&&q>.68?'#ffbe6b':color[f.to],u=clamp(M.R/242,.73,2.);
 const v=f.from==='desk'?0:1,dest=f.to==='desk'?0:1;
 if(own&&q<(local?.31:.415)){
   const b=cards[f.i]?.getBoundingClientRect()||{left:M.x,width:0,y:M.y,height:0},start=originHit&&Math.abs(t-originHit.at)<1320?[originHit.x*W,originHit.y*H]:[clamp(b.left+b.width*.5,40,W-40),b.y+b.height*.5];
   const end=local?ringP(dest,2.82):entry(false);
   const pts=[start,[start[0]+M.R*.08,start[1]-M.R*.98],[end[0]-(mobile?-.46:.57)*M.R,end[1]+M.R*(mobile?.68:-.83)],end];
   const travel=clamp(q/(local?.31:.415));
   stream(x=>bez(pts,x),sine(travel),c,.36,11*u,sine(travel*7));
   if(!local)halo(end[0],end[1],c,M.R*.85,sine((travel-.6)/.4)*.74);
 }
 if(own&&!local&&q>.413){
   const e=entry(false);halo(e[0],e[1],c,M.R*.87,(1-clamp((q-.413)*4))*.72);
 }
 if(!own&&local)return;
 if(f.to===role){
   const ingress=local?.31:.409,start=local?ringP(dest,2.82):entry(true);
   const p=clamp((q-ingress)/(.797-ingress));
   const end=cityP(f.i),anchor=ringP(dest,local?2.82:mobile?3.36:2.47);
   const path1=[start,[start[0]+M.R*(mobile?.07:-.42),start[1]+M.R*(mobile?.46:-.65)],[anchor[0]+M.R*.17,anchor[1]+M.R*(mobile?-.24:.26)],anchor];
   const path2=[anchor,[anchor[0]+M.R*.33,anchor[1]+M.R*.04],[end[0]-.29*M.R,end[1]-.34*M.R],end];
   const trail=x=>local?bez(path2,x):x<.48?bez(path1,x/.48):bez(path2,(x-.48)/.52);
   if(q>ingress-.035&&!local)halo(start[0],start[1],c,M.R*.85,Math.max(0,1-p*3.4)*.72);
   if(q>=ingress&&q<.875)stream(trail,sine(p),c,.3*(1-clamp((p-.78)/.22)),10.5*u,1-clamp((q-.796)/.079));
   if(q>.765){
     const r=clamp((q-.765)/.235);
     circle(end[0],end[1],(5+ease(r)*46)*u,hex(c,1-r),2*u);
     halo(end[0],end[1],c,(16+40*r)*u,1-r)
   }
 }
}

function returnArt(t){
 const r=sc.returning;if(!r||less)return;
 const q=clamp((t-r.at)/980);if(q>=1){sc.returning=null;return}
 const p=ringP(r.to==='desk'?0:1,r.to==='desk'?M.rings[0][3]:M.rings[1][3]);
 const end=r.to===role?entry(false):[M.x,M.y+M.R*.39];
 const start=r.to===role?p:entry(true);
 const path=[start,[start[0]+M.R*.45,start[1]-M.R*.53],[end[0]-M.R*.22,end[1]-.26*M.R],end];
 const u=sine(q);stream(v=>bez(path,v),u,'#adfbe5',.22,clamp(M.R*.034,4,10),Math.sin(q*Math.PI));
 if(r.to!==role&&q>.53)circle(...end,3+M.R*.21*(q-.53),hex('#baffe7',1-q),1.3)
}
function warmth(){
 const tint=state.event?.code==='pending'?'#fff2a5':state.event?.code==='failed'?'#ffb76d':null;
 if(tint&&sc.flight){let p=ringP(sc.flight.to==='desk'?0:1,.29);halo(p[0],p[1],tint,M.R*.47,.26)}

}

function tick(p){
 if(stopped)return;
 raf=requestAnimationFrame(tick);
 if(document.hidden||!W)return;
 const t=now();
 if(sc.flight&&t>sc.flight.at+sc.flight.duration)sc.flight=null;if(sc.returning&&t>sc.returning.at+980)sc.returning=null;
 const moving=spark||Math.abs(belt.tilt-goal.tilt)>.0008||Math.abs(belt.open-goal.open)>.0008||Math.abs(wrap(belt.phase-goal.phase))>.001||sc.flight||sc.returning||Math.abs(companion-+(online()||!state.enabled))>.01||Math.abs(amber-+(t<warningUntil))>.01||drag||hold||Math.abs(angle-realAngle)>.07||Math.abs(alt-realAlt)>.07||Math.abs(dustAmount-+(style==='dust'))>.008;
 if(!dirty&&!moving&&p-lastTick<(less?200:menuKind?110:mobile?55:40))return;
 lastTick=p;
 const dt=latest?clamp(p-latest,1,82):16;
 latest=p;model(t,p,dt);
 if(gl&&!flat&&(!less||dirty||moving)){try{gl(M);lastGl=p}catch{fallback()}}
 dirty=0;
 if(flat)$('fallback').style.cssText='width:'+2*M.R+'px;height:'+2*M.R+'px;transform:translate('+(M.x-M.R)+'px,'+(M.y-M.R)+'px)';
 ctx.clearRect(0,0,W,H);
 drawOrbit();ringLight(t);warmth();marks();flightArt(t);returnArt(t);title(t);
}
function fallback(){
 flat=true;gl=null;stage.classList.add('flat');$('planet').style.opacity='0'
}
let loading=0,retryTimer=0,retryCount=0;
async function load(){
 const canvas=$('planet');
 let loaded=false;
 const unveil=()=>{
  if(stopped||loaded)return;loaded=true;
  host.classList.add('ready');dialog.scrollTop=0;dirty=1;
  if(!announced)send('open');
 };
 const start=async()=>{
  clearTimeout(retryTimer);
  if(stopped)return;
  const ticket=++loading;
  try{
   const renderer=await SK.init(canvas,{signal:listeners.signal});
   if(stopped||ticket!==loading){renderer.dispose?.();return}
   gl=renderer;flat=false;stage.classList.remove('flat');canvas.style.opacity='1';dirty=1;
  }catch{
   if(ticket===loading&&!stopped){
    fallback();
    // A busy desktop GPU or a cold WebView2 image cache can delay the
    // first upload. Keep the controls usable, then retry on the same
    // canvas. Never restart a closed or restored context from a timer.
    if(!mobile&&retryCount<2){
     retryTimer=setTimeout(()=>{
      if(!stopped&&ticket===loading&&!gl)start()
     },++retryCount===1?750:2400)
    }
   }
  }
  if(!stopped&&ticket===loading)requestAnimationFrame(unveil)
 };
 listeners.signal.addEventListener('abort',()=>clearTimeout(retryTimer),{once:true});
 bind(canvas,'webglcontextlost',e=>{e.preventDefault();clearTimeout(retryTimer);loading++;fallback();unveil()});
 bind(canvas,'webglcontextrestored',start);
 const style=ui.querySelector('link');
 if(style&&!style.sheet)await new Promise(resolve=>{
   const done=()=>{clearTimeout(timer);resolve()},timer=setTimeout(done,800);
   style.addEventListener('load',done,{once:true});style.addEventListener('error',done,{once:true});
 });
 if(stopped)return;
 resize();raf=requestAnimationFrame(tick);
 setTimeout(()=>{if(!loaded&&!stopped){if(!gl)fallback();unveil()}},460);
 start()
}
stage.classList.add('disabled');
load();
return {back,receive,motion(v){if(v||less!==v){less=v;update()}}}
}
})();

