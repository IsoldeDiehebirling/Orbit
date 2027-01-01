'use strict';
// The native controller owns application identities, recommendations and persistence.
// Only opaque IDs from the last snapshot may be posted. Discard cleanly on hide.
(()=>{
 const host=window.chrome?.webview,entry=document.getElementById('appRoutingEntry');
 if(!host||!entry)return;
 const modes={base:'跟随默认',global:'全局代理',rule:'规则分流',direct:'直接连接',pause:'暂停联网'};
 const exits={auto:'自动选择',stable:'稳定优先',region:'固定地区',node:'固定线路',ip:'固定 IP'};
 const tabs={all:'全部',running:'运行中',custom:'已自定义',fixed:'独立出口',groups:'应用组'};
 const max=512,chunk=80;
 const clean=s=>String(s??'').trim().toLowerCase(),own=(obj,key)=>Object.hasOwn(obj,key);
 const make=(tag,cls,text)=>{const e=document.createElement(tag);if(cls)e.className='ar-'+cls;if(text!=null)e.textContent=text;return e};
 const row=(cls,...children)=>{const e=make('div',cls);e.append(...children);return e};
 const glyph=(name,size=18)=>{const e=make('span','glyph');e.innerHTML=window.PrismIcon(name,size);return e};
 function button(text,cls,fn,ico,title){
   const e=make('button',cls);e.type='button';if(ico)e.append(glyph(ico));if(text)e.append(make('span','label',text));
   if(title){e.setAttribute('aria-label',title);e.title=title}
   e.onclick=()=>{if(!pending)fn(e)};return e;
 }
 function search(placeholder,value,change){
   const e=make('input','query');e.type='search';e.value=value;e.placeholder=placeholder;e.autocomplete='off';e.spellcheck=false;
   e.setAttribute('aria-label',placeholder);e.oninput=()=>change(e.value);return row('find',glyph('search'),e);
 }
 const nameOf=(item)=>item.name||item.exe||'未命名应用';
 const countryNames=new Intl.DisplayNames(['zh-CN'],{type:'region'});
 const regionName=c=>/^[A-Z]{2}$/.test(c)?countryNames.of(c)||c:'未指定地区';
 function policy(raw={}){
   const mode=own(modes,raw?.mode)?raw.mode:'base',exit=mode==='global'&&own(exits,raw?.exit)?raw.exit:'auto';
   return {mode,exit,route:['node','ip'].includes(exit)?raw.route||'':'',ip:exit==='ip'?String(raw.ip||'').trim():'',
     country:exit==='region'?String(raw.country||'').trim().toUpperCase():''};
 }
 const hasExit=p=>p?.mode==='global'&&p.exit&&p.exit!=='auto';
 const summary=p=>!p?'跟随默认':hasExit(p)?exits[p.exit]+(p.exit==='region'?' · '+regionName(p.country):''):modes[p.mode]||'跟随默认';
 // Only show known, local status labels. Never render a diagnostic payload or host error.
 const results=new Map([
   ['等待新连接',['quiet','应用发起新连接时，星轨会核对出口。']],
   ['正在核对出口',['quiet','']],
   ['上次连接验证通过',['ok','']],
   ['暂停联网',['quiet','']],
   ['待连接',['quiet','']],
   ['出口 IP 不匹配，已拦截',['blocked','检测到的出口与绑定的 IP 不同。请先核对所选线路。']],
   ['出口地区不匹配，已拦截',['blocked','检测到的出口地区与所选地区不同。请检查线路或地区设置。']],
   ['出口核验超时，已拦截',['retry','未及时收到核验结果，无法判断出口是否变化。请稍后重试。']],
   ['出口核验繁忙，已拦截',['retry','同时核验的连接较多。请稍后重试，无需更改绑定。']],
   ['出口核验失败，已拦截',['retry','这次未能核实出口。请检查线路后重试。']],
   ['出口核验已失效，已拦截',['retry','连接条件有变化，原核验结果已失效。新连接会重新核验。']],
   ['出口通过，目标连接失败',['retry','出口已核实，但未能连上目标服务。请在应用中重试。']],
   ['出口通过，目标连接超时',['retry','出口已核实，但未能及时连上目标服务。请在应用中重试。']],
   ['线路不可用',['retry','请检查订阅和所选线路。']],
   ['连接条件已变化',['retry','请使用当前设置重新连接。']],
   ['已拦截未验证连接',['retry','这次连接未通过核验，具体原因未知。']]
 ]);
 const shared=a=>a.group&&!a.custom;
 const observed=a=>a?.managed!==false&&a?.policy?.mode==='global'&&['region','ip'].includes(a.policy.exit);
 function readIssue(i,previous){
   if(!i||!['retry','blocked'].includes(results.get(i.reason)?.[0])||
      !Number.isInteger(i.elapsedMs)||i.elapsedMs<0||i.elapsedMs>600000||
      !Number.isInteger(i.ageSeconds)||i.ageSeconds<0||i.ageSeconds>600)return null;
   const at=performance.now()-i.ageSeconds*1000;
   // The native age is rounded to seconds. Don't move the displayed timestamp
   // or reschedule the expiry for every sample of the same failure.
   if(previous&&previous.reason===i.reason&&previous.elapsedMs===i.elapsedMs&&Math.abs(previous.at-at)<1000)return previous;
   return {reason:i.reason,elapsedMs:i.elapsedMs,at,when:Date.now()-i.ageSeconds*1000};
 }
 const remaining=a=>a?.lastIssue?Math.max(0,600000-(performance.now()-a.lastIssue.at)):null;
 const watchers=new Map(),period=4000,responseLimit=3500;
 let refreshTimer=0,sample=null;
 function clearDisplay(){
   clearInterval(refreshTimer);refreshTimer=0;sample=null;
   for(const w of watchers.values())clearTimeout(w.timer);
   watchers.clear();
 }
 function watch(a,paint){
   paint();
   if(!observed(a)||batch)return;
   const w={a,paint,timer:0};
   watchers.set(a.id,w);
   expiry(w);
   if(!refreshTimer)refreshTimer=setInterval(refresh,period);
 }
 function expiry(w){
   clearTimeout(w.timer);
   const ms=remaining(w.a);
   if(ms>0)w.timer=setTimeout(w.paint,Math.ceil(ms));
 }
 // A read-only sample has its own request slot. It cannot disable any controls,
 // trigger a scan, replace the inventory or acknowledge a user command.
 function canRefresh(){
   return pane.open&&!document.hidden&&allowed()&&snap&&!pending&&!batch&&!editor?.dirty&&!editor?.confirm&&watchers.size;
 }
 function refresh(){
   const now=performance.now();
   if(!canRefresh()||sample&&now-sample.at<responseLimit)return;
   const requestId=++serial,revision=snap.revision;
   sample={requestId,revision,at:now};
   try{host.postMessage({type:'appRouting',action:'diagnostics',requestId,revision})}
   catch{sample=null}
 }
 function updateResults(m){
   const req=sample;sample=null;
   if(!canRefresh()||performance.now()-req.at>=responseLimit||m.ok!==true||
      req.revision!==snap.revision||m.revision!==req.revision||!Array.isArray(m.diagnostics))return;
   for(const x of m.diagnostics){
     const w=watchers.get(x?.id);
     if(!w||!results.has(x.status))continue;
     const a=w.a,issue=readIssue(x.lastIssue,a.lastIssue);
     if((x.lastIssue!=null&&!issue)||(a.status===x.status&&a.lastIssue===issue))continue;
     a.status=x.status;a.lastIssue=issue;
     w.paint();expiry(w);
   }
 }
 function statusOf(a){
   if(a.lastIssue?.reason===a.status&&remaining(a)===0)return '等待新连接';
   if(!a.status)return observed(a)?'等待新连接':'';
   return results.has(a.status)?a.status:'状态暂不可用';
 }
 function issueOf(a){
   if(!remaining(a))return null;
   const i=a.lastIssue;
   const duration=i.elapsedMs<1000?i.elapsedMs+' 毫秒':Number((i.elapsedMs/1000).toFixed(2))+' 秒';
   const when=new Date(i.when).toLocaleTimeString('zh-CN',{hour12:false});
   return make('p','history',['最近异常',when,i.reason===statusOf(a)?'':i.reason,'耗时 '+duration].filter(Boolean).join(' · '));
 }
 function feedback(a){
   const status=statusOf(a),[tone='quiet',help]=results.get(status)||[];
   const issue=issueOf(a);
   const heading=make('strong','result',(shared(a)?'应用组 · ':'')+status);
   const copy=row('copy',heading);
   if(help)copy.append(make('p','advice',help));
   if(issue)copy.append(issue);
   if(shared(a))copy.append(make('p','advice','同组应用共享这条核验记录。'));
   const box=row('status',glyph(tone==='ok'?'shield':tone==='blocked'?'verify':'info'),copy);
   box.dataset.tone=tone;
   return box;
 }
 function avatar(item){
   const e=make('span','avatar');
   if(/^data:image\/png;base64,[a-zA-Z0-9+/]+=*$/.test(item.icon||'')){
     const img=make('img');img.src=item.icon;img.alt='';img.loading='lazy';img.decoding='async';e.append(img);
     img.onerror=()=>{e.replaceChildren();initial()};return e;
   }
   function initial(){
     const name=nameOf(item),h=Array.from(name).reduce((v,c)=>(v*31+c.codePointAt(0))%360,0);
     e.style.setProperty('--ar-hue',h);e.textContent=Array.from(name)[0].toUpperCase();e.classList.add('ar-initial');
   }
   initial();return e;
 }
 const pane=make('dialog','pane');pane.id='appRouting';pane.setAttribute('aria-labelledby','arHeading');
 const title=make('h2','title','应用分流');title.id='arHeading';title.tabIndex=-1;
 const back=button('','icon',()=>leave(false),'chevron','返回列表');
 const close=button('','icon',()=>leave(true),'close','关闭应用分流');
 const tools=row('tools'),header=row('header',back,title,tools,close);
 const scope=make('p','scope'),note=make('div','note');note.setAttribute('role','status');note.hidden=true;
 const surface=make('fieldset','surface');
 pane.append(header,surface,note,scope);document.body.append(pane);
 let client,snap,caller,editor,serial=0,pending=null,alarm=0,flash=0;
 let tab='all',query='',batch=false,helpers=false,checked=new Set(),scroll=0,limit=chunk;
 let list,filters,searchBox,bottom;
 const appById=id=>snap.items.find(x=>x.id===id);
 function allowed(){
   const s=client?.state;
   return !!(s&&!s.parallel&&!s.libraryClosed&&!s.testing&&!s.private&&!s.readOnly&&!s.fault&&!s.runtimeMissing&&!client.private);
 }
 function syncEntry(){
   entry.hidden=!allowed();if(entry.hidden&&pane.open)finish();
 }
 function tell(message='',warn=false){
   clearTimeout(flash);note.hidden=!message;note.classList.toggle('ar-warn',warn);note.textContent=message;
   if(message&&!warn)flash=setTimeout(()=>{note.hidden=true},3600);
 }
 function busy(value){
   clearTimeout(alarm);surface.disabled=value;surface.toggleAttribute('inert',value);
   for(const b of tools.querySelectorAll('button'))b.disabled=value;
   back.disabled=value;pane.setAttribute('aria-busy',String(value));
 }
 function finish(){
   clearDisplay();
   pending=null;busy(false);tell();snap=editor=list=filters=searchBox=bottom=null;checked.clear();
   if(pane.open)pane.close();surface.replaceChildren();tools.replaceChildren();scope.textContent='';
   if(caller?.isConnected)caller.focus({preventScroll:true});caller=null;
 }
 function leave(all){
   if(pending){if(['list','scan','probe'].includes(pending.action))finish();return}
   if(editor?.dirty&&!editor.warned){
     editor.warned=true;tell('有未保存的修改，再点一次返回或关闭即可放弃。',true);return;
   }
   if(!all&&editor){editor=null;showList(true);return}
   finish();
 }
 function error(msg){
   if(!snap){
     const retry=button('重试','primary',()=>send('list'));
     surface.replaceChildren(row('blank',make('strong','',msg),retry));
   }else tell(msg,true);
 }
 function send(action,args={}){
   if(pending||!pane.open||!allowed())return;
   sample=null;
   const requestId=++serial,revision=snap?.revision??0;
   pending={requestId,action,...args};busy(true);tell();
   if(action==='probe')tell('正在通过所选线路核对公网出口…');
   if(action==='scan')tell('正在查找这台电脑上的应用…');
   alarm=setTimeout(()=>{
     pending=null;busy(false);
     error('未收到结果，请重新打开应用分流核对设置。');
   },['list','scan','probe'].includes(action)?45000:150000);
   try{host.postMessage({type:'appRouting',action,requestId,revision,...args})}
   catch{pending=null;busy(false);error('未能连接星轨，请重新打开应用分流。')}
 }
 function receive(m){
   if(sample&&sample.requestId===m.requestId){updateResults(m);return}
   if(own(m,'diagnostics'))return;
   if(!pane.open||!pending||pending.requestId!==m.requestId)return;
   const req=pending;pending=null;busy(false);tell();
   if(!allowed()){finish();return}
   if(!m.ok){error(m.message||'未能完成操作，请重新打开后核对。');return}
   if(req.action==='probe'){
     const a=m.probe;
     if(!editor||!a?.ip||a.route!==req.route||editor.policy.route!==a.route){
       error('未能核实所选线路的出口，已保留原设置。');return;
     }
     editor.policy.ip=a.ip;editor.proof=a;edited();drawPolicy();return;
   }
   if(!Array.isArray(m.items)||!Number.isSafeInteger(m.revision)||m.revision<(snap?.revision||0)){
     error('应用列表已失效，请关闭后重新打开。');return;
   }
   const oldIds=req.action==='add'?new Set(snap.items.map(v=>v.id)):null;
   snap={...m,routes:m.routes||[],groups:m.groups||[]};
   for(const a of snap.items)a.lastIssue=readIssue(a.lastIssue);
   scope.textContent=m.scope||'仅对经星轨且能识别应用的连接生效。';
   scope.classList.toggle('ar-warning',!m.ready);
   if(editor||['reset','save'].includes(req.action)){editor=null;checked.clear();batch=false}
   if(req.action==='add'){
     const added=snap.items.find(v=>!oldIds.has(v.id)&&v.managed);
     if(added){tab='all';query='';helpers=!!added.helper;scroll=0;begin([added.id]);return}
   }
   showList(true);
   if(m.message)tell(m.message);
 }
 host.addEventListener('message',e=>{
   const m=e.data;
   if(m?.type==='appRouting'){receive(m);return}
   if((m?.type==='windowState'&&(m.hidden||m.compact))||(m?.type==='trayPrivacy'&&m.enabled)){
     if(pane.open)finish();return;
   }
   if(m?.type==='clientState'||m?.type==='trayPrivacy')queueMicrotask(syncEntry);
 });
 document.addEventListener('visibilitychange',()=>{if(document.hidden&&pane.open)finish()});
 pane.addEventListener('cancel',e=>{e.preventDefault();leave(false)});
 pane.addEventListener('keydown',e=>{
   if(e.isComposing||e.repeat||e.defaultPrevented)return;
   if(e.ctrlKey&&e.code==='KeyF'){e.preventDefault();const field=pane.querySelector('input[type=search]');field?.focus();field?.select()}
   if(e.key==='Escape'&&e.target.type==='search'&&e.target.value){e.preventDefault();e.target.value='';e.target.oninput?.()}
   if(e.altKey&&e.code==='ArrowLeft'&&editor){e.preventDefault();leave(false)}
 });
 function open(source){
   if(!allowed()||pane.open||document.hidden)return;
   caller=source||document.activeElement;tab='all';query='';batch=helpers=false;scroll=0;limit=chunk;
   back.hidden=true;title.textContent='应用分流';scope.textContent='应用清单仅在本机读取。';
   surface.replaceChildren(row('blank',make('span','','正在读取应用…')));
   pane.showModal();title.focus();send('list');
 }
 entry.onclick=()=>open(entry);
 window.OrbitAppRouting=Object.freeze({open,attach(c){
   client=c;syncEntry();
   new MutationObserver(syncEntry).observe(document.getElementById('settingsPage'),{attributes:true,attributeFilter:['hidden']});
 }});

 // List and application groups. The host supplies both effective and recommended policies.
 function changeTab(next){
   if(next===tab)return;
   tab=next;scroll=0;limit=chunk;query='';checked.clear();batch=false;showList();
   filters.querySelector('[aria-pressed=true]')?.focus({preventScroll:true});
 }
 function reviewRecommendations(){
   if(snap.enabled){send('recommend',{enabled:false});return}
   clearDisplay();
   scroll=list.scrollTop;editor={kind:'recommend'};tell();tools.replaceChildren();back.hidden=false;
   title.textContent='星轨官方推荐';
   const apps=snap.items.filter(a=>a.managed&&!a.custom&&!a.group&&a.recommended?.mode&&a.recommended.mode!=='base');
   const form=row('form',make('h3','caption','启用后会怎样？'),
     make('p','paragraph','只调整能识别且通过星轨的新连接。今后识别到的匹配应用也会使用推荐，应用组和单独设置保持不变。'),
     make('p','sub','规则分流可能直接连接。稳定优先可使用其他订阅的流量。'));
   if(!apps.length)form.append(make('p','helper','目前没有需要调整的应用。'));
   for(const a of apps)form.append(row('identity',avatar(a),row('copy',make('strong','name',nameOf(a)),make('span','sub',a.exe)),
     make('span','mode',summary(a.recommended))));
   bottom=row('bottom',make('span','count',apps.length+' 个应用将使用推荐'),button('取消','plain',()=>leave(false)),
     button('开启推荐','primary',()=>send('recommend',{enabled:true})));
   surface.replaceChildren(row('editor',form),bottom);title.focus({preventScroll:true});
 }
 function showList(restore=false){
   tell();back.hidden=true;title.textContent='应用分流';
   const groups=tab==='groups';tools.replaceChildren();
   if(groups)tools.append(button('新建应用组','primary',()=>beginGroup(),'plus'));
   else{
     const scan=button('','icon',()=>send('scan'),'repeat','重新扫描应用');
     const batchButton=button(batch?'取消':'多选','plain',()=>{
       scroll=list.scrollTop;batch=!batch;checked.clear();showList(true);
     });
     tools.append(scan,batchButton);
     if(!batch)tools.append(button('添加','primary',()=>send('add'),'plus','添加应用'));
   }
   const toggle=button('','toggle',reviewRecommendations,null,'星轨官方推荐');
   toggle.setAttribute('role','switch');toggle.setAttribute('aria-checked',String(!!snap.enabled));
   const count=snap.items.filter(v=>v.managed&&v.recommended&&v.recommended.mode!=='base').length;
   const intro=row('intro',row('orbit',make('i'),make('i'),make('i')),row('badge',glyph('smartLine',24)),row('copy',
     make('strong','','星轨官方推荐'),
     make('span','sub',count?'匹配 '+count+' 个应用，优先保留你的设置。':'自动匹配常用应用，保留你的设置。')),toggle);
   const switcher=row('tabs');switcher.setAttribute('role','group');switcher.setAttribute('aria-label','筛选应用');
   for(const [key,name] of Object.entries(tabs)){
     const b=button(name,'tab',()=>changeTab(key));b.dataset.tab=key;b.setAttribute('aria-pressed',String(tab===key));switcher.append(b);
   }
   searchBox=search(groups?'搜索应用组':'搜索应用或程序',query,value=>{query=value;limit=chunk;list.scrollTop=0;drawList()});
   filters=row('filters',switcher,searchBox);
   list=row('list');list.tabIndex=0;list.setAttribute('role','region');list.setAttribute('aria-label',groups?'应用组列表':'应用列表');
   bottom=row('bottom');surface.replaceChildren(intro,filters,list,bottom);drawList();
   list.scrollTop=restore?scroll:0;
   if(restore&&caller?.isConnected)list.focus({preventScroll:true});
 }
 function filtered(){
   const test=v=>!clean(query)||clean(v).includes(clean(query));
   if(tab==='groups')return snap.groups.filter(g=>test(g.name));
   return snap.items.filter(a=>{
     if(!helpers&&a.helper&&!query&&!a.custom&&!a.group)return false;
     if(tab==='running'&&!a.running||tab==='custom'&&!a.custom||tab==='fixed'&&!hasExit(a.policy))return false;
     return test(nameOf(a)+' '+a.exe);
   });
 }
 function choose(set,id,btn,after){
   const on=set.has(id);
   if(!on&&set.size>=max){tell('一次最多选择 512 个应用。',true);return}
   if(on)set.delete(id);else set.add(id);
   btn.setAttribute('aria-checked',String(!on));after();
 }
 function mark(b,selected){
   b.setAttribute('role','checkbox');b.setAttribute('aria-checked',String(selected));
   b.prepend(row('check',glyph('shield')));
 }
 function drawList(){
   clearDisplay();
   const data=filtered(),groups=tab==='groups',frag=document.createDocumentFragment();
   if(!data.length){
     const none=groups?'还没有应用组':'没有匹配的应用';
     frag.append(row('blank',glyph(groups?'stack':'search',32),make('strong','',query?'没有匹配结果':none),
       !query&&groups?button('新建应用组','plain',()=>beginGroup(),'plus'):make('span','sub',query?'试试应用名称或程序名。':'请尝试其他分类或添加应用。')));
   }
   for(const a of data.slice(0,limit)){
     const g=groups?a:snap.groups.find(g=>g.id===a.group);
     const b=button('','item',el=>{
       if(batch)choose(checked,a.id,el,()=>drawBottom(data));
       else{
         scroll=list.scrollTop;
         if(groups)beginGroup(g);else begin([a.id]);
       }
     });
     const source=groups?a.ids.length+' 个应用':a.custom?'自定义':g?g.name:
       snap.enabled&&a.recommended&&a.recommended.mode!=='base'?'官方推荐':'默认';
     const name=nameOf(a);
     const state=groups?'':statusOf(a),line=make('span','sub');
     const outlet=a.managed===false?'暂不支持':hasExit(a.policy)?summary(a.policy):groups?'':source;
     const extra=make('span','source',outlet);extra.title=[outlet,state].filter(Boolean).join(' · ');
     if(state){
       const result=make('span','result');
       watch(a,()=>{
         const current=statusOf(a);
         result.textContent=(shared(a)?'组内 · ':'')+current;
         result.dataset.tone=results.get(current)?.[0]||'quiet';
         extra.title=[outlet,current].filter(Boolean).join(' · ');
       });
       line.append(result);
       if(a.exe)line.append(' · '+a.exe);
     }else line.textContent=groups?source:a.exe||source;
     const copy=row('copy',make('strong','name',name),line);
     copy.title=groups?name:[name,a.exe].filter(Boolean).join('\n');
     const label=row('app',groups?row('avatar',glyph('stack',22)):avatar(a),copy);
     if(!groups&&a.running){const dot=make('i','dot');dot.title='运行中';dot.setAttribute('aria-label','运行中');label.firstChild.append(dot)}
     b.append(label);
     if(batch){b.disabled=!a.managed;mark(b,checked.has(a.id))}
     const mode=make('span','mode',a.managed===false?'仅查看':modes[a.policy?.mode]||modes.base);
     mode.dataset.mode=a.managed===false?'base':a.policy?.mode||'base';
     b.append(extra,mode);
     if(!batch)b.append(glyph('chevron',13));
     frag.append(b);
   }
   if(data.length>limit){
     const more=button('再显示 '+Math.min(chunk,data.length-limit)+' 项','more',()=>{
       const index=limit;limit+=chunk;drawList();list.children[index]?.focus();
     });frag.append(more);
   }
   list.replaceChildren(frag);drawBottom(data);
 }
 function drawBottom(data){
   bottom.replaceChildren();
   if(batch){
     const ids=data.filter(x=>x.managed).map(a=>a.id),all=ids.length&&ids.every(id=>checked.has(id));
     const toggle=button(all?'取消全选':'全选','plain',()=>{
       if(!all&&new Set([...checked,...ids]).size>max){tell('最多可选 512 个应用，请先缩小筛选范围。',true);return}
       ids.forEach(id=>all?checked.delete(id):checked.add(id));drawList();
     });
     toggle.disabled=!ids.length;
     const apply=button('批量设置','primary',()=>{scroll=list.scrollTop;begin([...checked])});
     const group=button('建组','plain',()=>{scroll=list.scrollTop;beginGroup(null,[...checked])});
     group.disabled=apply.disabled=!checked.size;
     bottom.append(toggle,make('span','count','已选 '+checked.size),group,apply);
   }else{
     const groups=tab==='groups';
     bottom.append(make('span','count',data.length+(groups?' 个应用组':' 个应用')));
     if(!groups){
       const b=button(helpers?'收起辅助程序':'显示辅助程序','plain',()=>{helpers=!helpers;limit=chunk;drawList()});
       b.setAttribute('aria-pressed',String(helpers));b.hidden=!snap.items.some(a=>a.helper);bottom.append(b);
     }else bottom.append(make('span','sub','应用单独设置优先于应用组'));
   }
 }
 function begin(ids){
   const solo=ids.length===1&&appById(ids[0]),initial=solo?.policy;
   const same=ids.length>1&&ids.every(id=>JSON.stringify(policy(appById(id)?.policy))===JSON.stringify(policy(appById(ids[0])?.policy)));
   editor={kind:'app',solo,ids:new Set(ids),policy:policy(same?appById(ids[0]).policy:initial),changed:!!solo||same,dirty:false};
   drawEditor();
 }
 function beginGroup(group,ids=[]){
   if(!group&&ids.some(id=>appById(id)?.group)){tell('部分应用已有分组，请先在原组中移除。',true);return}
   editor={kind:'group',id:group?.id||'',name:group?.name||'',ids:new Set(group?.ids||ids),policy:policy(group?.policy),
     dirty:!!ids.length,changed:true,filter:''};
   drawEditor();
 }
 function edited(){
   editor.dirty=true;editor.warned=false;editor.confirm=null;
   // The saved policy's result cannot be used as evidence for a pending edit.
   clearDisplay();editor.feedback?.remove();
   tell();buttons();
 }
 function drawEditor(){
   clearDisplay();
   const d=editor,group=d.kind==='group',a=d.solo;
   tell();tools.replaceChildren();back.hidden=false;
   title.textContent=group?(d.id?'编辑应用组':'新建应用组'):a?'应用设置':'批量设置';
   const titleText=a?nameOf(a):'已选 '+d.ids.size+' 个应用';
   const badge=group?row('avatar',glyph('stack',23)):a?avatar(a):row('avatar',glyph('switches',23));
   const identity=row('copy');
   const holder=row('identity',badge,identity);
   if(group){
     const text=make('input','text');text.value=d.name;text.placeholder='应用组名称';text.maxLength=32;text.autocomplete='off';
     text.setAttribute('aria-label','应用组名称');text.oninput=()=>{d.name=text.value;edited()};
     identity.append(text);
   }else{
     const sub=a?(a.exe||''):[...d.ids].slice(0,4).map(id=>nameOf(appById(id))).join('、')+(d.ids.size>4?'…':'');
     identity.append(make('strong','name',titleText),make('span','sub',sub));
     if(a?.running)holder.append(make('span','running','运行中'));
   }
   const form=row('form',holder);
   if(a&&(a.status||observed(a))){
     d.feedback=row('status');form.append(d.feedback);
     watch(a,()=>{
       if(editor!==d||d.dirty)return;
       const scroller=form.parentElement,top=scroller?.scrollTop;
       const fresh=feedback(a);d.feedback.replaceWith(fresh);d.feedback=fresh;
       if(scroller)scroller.scrollTop=top;
     });
   }
   if(group)form.append(members());
   if(a&&a.managed===false){
     form.append(make('p','warning','此应用暂时无法单独管理，保留当前网络行为。'));
   }else{
     d.controls=row('controls');form.append(d.controls);
   }
   const sheet=row('editor',form);bottom=row('bottom');
   surface.replaceChildren(sheet,bottom);
   if(d.controls)drawPolicy();buttons();title.focus({preventScroll:true});
 }
 function members(){
   const d=editor,box=make('details','members'),label=make('summary'),count=make('span','sub');
   const caption=()=>{count.textContent='已选 '+d.ids.size+' 个应用'};
   label.append(make('b','','组内应用'),count);caption();box.open=!d.ids.size;
   const groupList=row('people');
   function render(){
     groupList.replaceChildren();
     const missing=[...d.ids].filter(id=>!appById(id)).map(id=>({id,name:'暂未找到的应用'}));
     const items=snap.items.filter(a=>a.managed||d.ids.has(a.id)).concat(missing)
       .filter(a=>clean(nameOf(a)+' '+a.exe).includes(clean(d.filter)));
     items.sort((a,b)=>Number(d.ids.has(b.id))-Number(d.ids.has(a.id)));
     for(const a of items){
       const b=button('','person',el=>choose(d.ids,a.id,el,()=>{caption();edited()}));
       const other=a.group&&a.group!==d.id;
       b.disabled=!!other;mark(b,d.ids.has(a.id));
       b.append(make('span','name',nameOf(a)),make('span','sub',other?'已在其他组':a.custom?'保留单独设置':a.exe||''));
       groupList.append(b);
     }
     if(!items.length)groupList.append(make('p','sub','没有匹配的可选应用。'));
   }
   const query=search('搜索组内和可选应用',d.filter,v=>{d.filter=v;render()});
   box.append(label,query,groupList);render();return box;
 }


 const allRegions='AD AE AF AG AI AL AM AO AQ AR AS AT AU AW AX AZ BA BB BD BE BF BG BH BI BJ BL BM BN BO BQ BR BS BT BV BW BY BZ CA CC CD CF CG CH CI CK CL CM CN CO CR CU CV CW CX CY CZ DE DJ DK DM DO DZ EC EE EG EH ER ES ET FI FJ FK FM FO FR GA GB GD GE GF GG GH GI GL GM GN GP GQ GR GS GT GU GW GY HK HM HN HR HT HU ID IE IL IM IN IO IQ IR IS IT JE JM JO JP KE KG KH KI KM KN KP KR KW KY KZ LA LB LC LI LK LR LS LT LU LV LY MA MC MD ME MF MG MH MK ML MM MN MO MP MQ MR MS MT MU MV MW MX MY MZ NA NC NE NF NG NI NL NO NP NR NU NZ OM PA PE PF PG PH PK PL PM PN PR PS PT PW PY QA RE RO RS RU RW SA SB SC SD SE SG SH SI SJ SK SL SM SN SO SR SS ST SV SX SY SZ TC TD TF TG TH TJ TK TL TM TN TO TR TT TV TW TZ UA UG UM US UY UZ VA VC VE VG VI VN VU WF WS YE YT ZA ZM ZW'.split(' ');
 const countryOptions=[...new Set(['US','JP','SG','HK','TW','KR','DE','GB',...allRegions])].map(c=>[c,regionName(c)+' · '+c]);
 function dropdown(label,id,value,options,update){
   const holder=make('label','dropdown'),select=make('select','select');
   select.id='ar-'+id;select.setAttribute('aria-label',label);
   for(const [k,v] of options)select.add(new Option(v,k));
   select.value=value;select.onchange=()=>update(select.value);
   holder.append(make('span','option-name',label),select);return holder;
 }
 const explain={
   base:'随主界面切换，包括直接连接。',
   rule:'按目标网站选择线路，符合直连规则的请求会直接连接。',
   direct:'直接使用本地网络，服务可能看到你的真实公网 IP。',
   pause:'在星轨内拒绝此应用的新连接。绕开星轨的流量不受此设置控制。',
   auto:'使用当前主线路。线路不可用时不回退直连。',
   stable:'尽量沿用可用线路，故障时可能使用其他订阅的流量，IP 也可能变化。',
   region:'可使用其他订阅的流量。通过代理向 Cloudflare 核验出口地区，未匹配时暂停新连接。',
   node:'只用这一条线路。线路失效时暂停新连接，服务商仍可能改变出口 IP。',
   ip:'每次新建连接前，星轨都会通过指定线路向 Cloudflare 核对 IP。出口不符或无法核实时会拦截这次连接。'
 };
 function drawPolicy(focusId){
   const d=editor,p=d.policy,c=d.controls,group=d.kind==='group';
   const label=make('h3','caption','上网方式');
   if(d.solo?.recommended&&d.solo.recommended.mode!=='base')label.append(make('span','hint','推荐 · '+summary(d.solo.recommended)));
   const choices=row('modes');choices.setAttribute('role','group');choices.setAttribute('aria-label','上网方式');
   for(const [value,name] of Object.entries(modes)){
     const b=button(name,'choice',()=>{
       if(p.mode!==value)d.policy=policy({mode:value});
       d.changed=true;edited();drawPolicy('#ar-mode-'+value);
     });
     b.id='ar-mode-'+value;b.setAttribute('aria-pressed',String(d.changed&&p.mode===value));choices.append(b);
   }
   c.replaceChildren(label,choices);
   if(!d.changed)c.append(make('p','sub','已选应用的设置不同，请选择统一的上网方式。'));
   else if(p.mode!=='global')c.append(make('p',p.mode==='direct'?'warning':'sub',explain[p.mode]));
   else{
     const card=row('exits',dropdown('出口偏好','exit',p.exit,Object.entries(exits),exit=>{
       d.policy=policy({...p,exit});d.proof=null;edited();drawPolicy('#ar-exit');
     }));
     if(p.exit==='region')card.append(dropdown('使用地区','country',p.country,[['','请选择地区'],...countryOptions],country=>{
       p.country=country;edited();
     }));
     if(['node','ip'].includes(p.exit)){
       const found=snap.routes.some(r=>r.id===p.route);
       const options=[['',p.route&&!found?'原线路不可用，请重选':snap.routes.length?'请选择线路':'还没有可用线路']];
       for(const r of snap.routes)options.push([r.id,[r.profile,r.name,r.current?'当前':''].filter(Boolean).join(' · ')]);
       const picker=dropdown('指定线路','route',found?p.route:'',options,route=>{
         p.route=route;p.ip='';d.proof=null;edited();drawPolicy('#ar-route');
       });
       card.append(picker);
       if(options.length>17){
         const find=search('筛选线路或订阅','',q=>{
           const select=picker.querySelector('select');
           for(const o of select.options)o.hidden=!!(o.value&&o.value!==p.route&&!clean(o.label).includes(clean(q)));
         });
         card.insertBefore(find,picker);
       }
     }
     if(p.exit==='ip'){
       const ip=make('input','text');ip.id='ar-ip';ip.type='password';ip.autocomplete='new-password';ip.maxLength=45;
       ip.setAttribute('aria-label','固定公网 IP');ip.value=p.ip;ip.placeholder='填写公网 IP，或检测线路';
       const reveal=button('显示','plain',el=>{
         const masked=ip.type==='password';ip.type=masked?'text':'password';el.querySelector('span').textContent=masked?'隐藏':'显示';
       });
       const probe=button('检测并填入','plain',()=>send('probe',{route:p.route}));
       probe.disabled=!snap.routes.some(v=>v.id===p.route);
       const proof=make('p','helper',d.proof?'已填入当前出口'+(d.proof.country?' · '+regionName(d.proof.country):'')+'。保存后，新连接仍会逐次核验。':'检测会替换输入内容，保存后生效。线路的出口 IP 仍可能变化。');
       ip.oninput=()=>{p.ip=ip.value;d.proof=null;proof.textContent='保存时会再次检查地址格式。';edited()};
       card.append(row('ip',ip,reveal,probe),proof);
     }
     c.append(card,make('p','sub',explain[p.exit]));
     if(p.exit!=='auto')c.append(make('p','helper','独立出口适用于可识别的新建 TCP 连接，TUN 和 UDP 支持受限。'));
   }
   if(group)c.append(make('p','helper','应用已有单独设置时，优先使用单独设置。'));
   if(!snap.ready)c.append(make('p','warning','当前引擎未接管应用分流，请先确认生效范围。'));
   if(focusId)c.querySelector(focusId)?.focus({preventScroll:true});
 }
 function buttons(){
   const d=editor,a=d.solo,p=d.policy,group=d.kind==='group',ids=[...d.ids];
   if(d.confirm){
     const {message,title,send}=d.confirm;
     bottom.replaceChildren(make('span','count',message),button('取消','plain',()=>{d.confirm=null;buttons()}),button(title,'danger',send));
     return;
   }
   bottom.replaceChildren();
   if(a?.managed===false){bottom.append(button('返回','plain',()=>leave(false)));return}
   function confirm(message,title,fn){sample=null;d.confirm={message,title,send:fn};tell();buttons()}
   if(group&&d.id)bottom.append(button('移除组','destructive',()=>confirm('成员将按各自的设置联网。','确认移除',()=>send('removeGroup',{id:d.id}))));
   if(!group&&ids.some(id=>appById(id)?.custom)){
     const restore=a?.group?'跟随应用组':a&&snap.enabled&&a.recommended?.mode&&a.recommended.mode!=='base'?'恢复官方推荐':'撤销单独设置';
     bottom.append(button(restore,'plain',()=>confirm('移除所选应用的单独设置。','确认恢复',()=>send('reset',{ids}))));
   }
   const apply=button(group&&!d.id?'创建应用组':'保存','primary',()=>{
     const commit=()=>group?send('group',{id:d.id,name:d.name.trim(),ids,policy:policy(p)}):send('save',{ids,policy:policy(p)});
     if(p.mode==='direct')confirm('服务可能看到本机公网 IP。','确认直连',commit);
     else if(p.mode==='pause')confirm('星轨将拒绝所选应用的新连接。','确认暂停',commit);
     else commit();
   });
   apply.disabled=!ids.length||ids.length>max||!d.changed||group&&!d.name.trim()||
     p.exit==='region'&&!allRegions.includes(p.country)||
     ['ip','node'].includes(p.exit)&&!snap.routes.some(r=>r.id===p.route)||
     p.exit==='ip'&&!p.ip.trim();
   bottom.append(make('span','spacer'),button('取消','plain',()=>leave(false)),apply);
 }
})();

