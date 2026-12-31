'use strict';
(() => {
  const $=id=>document.getElementById(id);
  const all=selector=>Array.from(document.querySelectorAll(selector));
  const text=(id,value)=>{if($(id).textContent!==String(value))$(id).textContent=value};
  const host=window.chrome?.webview;
  let client=null,sample=null,practice=null,keysReady=false,liveEarth=null,prism=null;
  const qualityCache=new Map();
  const parallel=()=>client?.state?.parallel===true;
  const post=m=>{
    if(parallel()&&(!['window','ready','observer'].includes(m.type)||['alert','compact','compactKey'].includes(m.action)))return;
    host?.postMessage(client?.state&&!['client','ready','settings','window','observer','appUpdate','independence','lineCheck','dnsPreview','storage','localDns','appTraffic','ruleLab','profileCompare','trayPrivacy'].includes(m.type)?{...m,epoch:client.state.epoch}:m);
  };
  const make=(tag,cls,label)=>{
    const el=document.createElement(tag);if(cls)el.className=cls;
    if(label!==undefined)el.textContent=label;
    return el;
  };
  const now=()=>new Date().toLocaleTimeString('zh-CN',{hour12:false});
  const themes={midnight:'夜航',aurora:'极光',space:'星云',glacier:'冰川',tactical:'琥珀'};
  const surfaces={night:'夜间灯光',day:'自然地貌',solar:'实时昼夜',network:'数字网格',clean:'纯净地球'};
  const options={interval:[30,60,120,300],failThreshold:[2,3,5],surface:Object.keys(surfaces),
    quality:['balanced','eco','high'],theme:Object.keys(themes),motion:['system','reduce']};
  const prefs={interval:60,locate:false,autoMeasure:false,clouds:true,animate:true,labels:true,terrain:false,grid:false,
    theme:'midnight',surface:'night',quality:'balanced',motion:'system',routes:true,backgroundMemory:true,failThreshold:3,inAppNotify:true,desktopNotify:false};
  const favorites=new Set();
  let starKey='orbit.favoriteNodes.v1';
  try{
    const saved=JSON.parse(localStorage.getItem('orbit.prefs.v1'));
    if(saved)for(const k in prefs)if(options[k]?options[k].includes(saved[k]):typeof saved[k]==='boolean')prefs[k]=saved[k];
    if(!options.surface.includes(saved?.surface)&&prefs.terrain)prefs.surface='day';
    const stars=JSON.parse(localStorage.getItem('orbit.favoriteNodes.v1'));
    if(Array.isArray(stars))for(const name of stars)if(typeof name==='string')favorites.add(name);
  }catch{}
  const colors={Up:'up',Idle:'idle',Down:'down',Unknown:'wait'};
  const names=Object.fromEntries(Object.entries(OrbitRegions).map(([code,r])=>[code,r[0]]));
  names.ZZ='其他';
  const baseCodes=['HK','JP','SG','TW','US'];
  let codes=baseCodes,onlySaved=false,nodeError=null;
  const grade=name=>name?.match(/^[\[【](.+?)[\]】]/u)?.[1]||'';
  const nice=name=>(name||'').replace(/^[\[【].*?[\]】]/u,'').replace(/[\u{1F1E6}-\u{1F1FF}]/gu,'').replace(/\s+/g,' ').trim();
  const full=name=>[grade(name),nice(name)].filter(Boolean).join(' ');
  const latency=ms=>ms>0?ms+' ms':ms===0?'未成功':'待测';
  let snapshot={Mode:'',Node:'',GlobalSelection:'',Error:'',Regions:[],ActiveDelay:-1};
  let route={Kind:'Unknown',Port:0},port=7897,gen=-1,exit=null,geoPending=false;
  let probes={},nextCheck=0,showPage='',isBusy=false,measuring=false,selecting=false;
  // Per-drawer text only. All eligibility and timing still come from the latest host event.
  const searchText=new Map();
  let region='US',selected='',openedOn='',openedLeaf='',openedGeneration=-1,lastNode='';
  let started=Date.now(),log=[],failures={},historyByPort={},lastTick=0;
  let mainPage='overview',priorFull='overview',priorExpert=false,shellHidden=false,lastActual='',automaticTarget='',manualTarget='';
  let statsTime=0,today=null;
  const feedback=OrbitRefine.notices(()=>shellHidden);
  const {notify,clear:clearNotice}=feedback;
  const settingsNav=OrbitRefine.settings(),hints=OrbitRefine.hints();
  function record(message){
    if(log[0]?.message===message)return;
    log.unshift({time:now(),message});if(log.length>80)log.length=80;
    if(showPage==='log')renderLog();
  }
  for(const [key,label] of Object.entries(surfaces)){
    for(const id of ['surface','atlasSurface'])$(id).add(new Option(label,key));
  }
  for(const [key,label] of Object.entries(themes)){
    const b=make('button','theme-'+key);b.dataset.theme=key;
    b.append(make('i'),make('span','',label));
    b.onclick=()=>{if(prefs.theme!==key)setAppearance('theme',key)};
    $('themePicker').append(b);
  }
  const map=new LocationUI(notify);
  const chart=new TrafficChart();
  const mini=new MiniMonitor(chart,()=>({state:client?.state,private:!!client?.private,practice:!!practice||!!sample}));
  const timeline=new OrbitHistory({notify});
  const comparison=new OrbitComparison(timeline,{full,choose:chooseCompared,measurements,onClose:()=>{pauseRender();atlas.wake()}});
  const analytics=new OrbitAnalytics($('analyticsPage'),timeline,{notify:message=>{
    statsTime=0;qualityCache.clear();todayStats();notify(message);
  },openNodes:()=>openNodes(),openProfile});
  const checks=new OrbitChecks({post,notify,record,full,show,prefs,save});
  const atlas=new OrbitAtlas(map,{openNodes,post,pickSurface});
  const observer=new OrbitObserver({post,notify,pipe:true,origin:()=>map.origin,earth:map.planet,
    owner:{read:()=>({state:client?.state,snapshot,gen,identity:identityRevision,serial:snapshotSerial,
      visible:!!host&&!shellHidden&&!mini.active&&!atlas.full&&!map.isEditing&&!practice,
      busy:isBusy,selecting,ready:!!host&&manualAllowed()&&!selecting}),
      refresh:()=>refresh(),submit:(candidate,done)=>{
        if(!host||shellHidden||!observer.owned||selecting||!manualAllowed()||client?.state?.parallel||client?.state?.testing)return false;
        rememberPicker();submitNode(candidate,done);return true;
      }},
    allowed:()=>!!client?.idle&&(!client.state.testing||observer.training)&&client.state.operation!=='start'&&!shellHidden&&!mini.active&&!atlas.full&&!map.isEditing,
    restore:()=>{prism?.schedule('observer');pauseRender();resolve();map.planet.resize();map.planet.invalidate();atlas.wake()}});
  const overlay=()=>{pauseRender();atlas.wake()};
  const insights=new OrbitInsights({full,data:insightModel,preview:sampleRoute,
    choose:name=>showPage==='nodes'?previewNode(name):chooseCompared(name),onChange:overlay});
  const commands=new OrbitCommands({items:paletteItems,onChange:overlay});
  map.beforeEdit=()=>{clearNotice();hints.hide();if(!linkEdit&&!['overview','atlas'].includes(mainPage))navigate('overview');atlas.clearTip();prism?.schedule('editor')};
  map.afterEdit=()=>{
    prism?.schedule('editor');pauseRender();atlas.controls();
    if(client)$('launchOrigin').querySelector('span').textContent='起点  ·  '+client.getOrigin();
    if(sample)resolve();else atlas.update(snapshot,getCurrentRegion());
    atlas.wake();
    if(linkEdit)resumeLinkEditor();else if(link.open)renderList(true);
  };
  // The selector never changes the active proxy or origin while inspecting.
  // Practice is a local view over synthetic rows; its selection, stars, and
  // recent choices are deliberately kept outside the real profile and history.
  const polish=new OrbitPolish();
  const link=new OrbitLink({map,full,nice,latency,recall:recallNode,reveal:revealNode,edit:editLinkOrigin,filterRegion});
  const used=[];
  let locatedNotice=null;
  let selection=null,linkEdit=null,snapshotSerial=0,identityRevision=0,awaitSnapshot=false;
  let requestNumber=1+Math.floor(Math.random()*2147483645);
  function syncPolish(){
    window.OrbitOverview43?.sync({client:client?.state,observer:observer.isOpen,probe:probes[port],snapshot,port,route,hidden:shellHidden,mini:mini.active,mainPage});
    polish.sync({client:client?.state,observer:observer.isOpen,probe:probes[port],
      snapshot,port,route,hidden:shellHidden,mini:mini.active,mainPage});
  }
  function ownedAvailable(){
    const s=client?.state;
    return !!s?.running&&!s.parallel&&!s.testing;
  }
  function openOwned(view){
    if(!ownedAvailable()||shellHidden||mini.active||practice||map.isEditing||observer.isOpen||client.dialog.open)return;
    if(mainPage!=='overview'||atlas.full)navigate('overview');
    observer.openOwned(view==='map'?'map':undefined);prism?.schedule('observer');
  }
  function syncLaunch(){
    for(const id of ['ownedStarMap','ownedFromProfile'])if($(id)){
      $(id).hidden=!ownedAvailable();$(id).disabled=!!client?.state?.busy;
    }
    $('launchLink').hidden=!client?.idle||!!client?.state?.busy||client?.state?.operation==='start';
  }
  const savedNodes=()=>practice?practice.stars:favorites;
  const viewed=()=>practice?practice.recent:used;
  const pickerKey=()=>practice?'sample:'+practice.turn:JSON.stringify([
    client?.state?.epoch,client?.state?.profileId,gen,identityRevision,snapshot.Mode,snapshot.GlobalSelection,snapshot.Node,
    !!snapshot.Error,!!client?.state?.uncertain,!!client?.state?.busy,!!selecting]);
  const manualAllowed=()=>!!(snapshot.Mode==='global'&&!snapshot.Error&&snapshot.GlobalSelection&&!awaitSnapshot&&
    (!client?.state||client.state.running&&!client.state.uncertain&&!client.state.busy&&
      (!client.state.mode||client.state.mode==='global')));
  function rememberPicker(){
    openedOn=snapshot.GlobalSelection;openedLeaf=snapshot.Node;openedGeneration=gen;
  }
  const pickerChanged=()=>openedGeneration!==gen||openedOn!==snapshot.GlobalSelection||openedLeaf!==snapshot.Node;
  function rememberUsed(name){
    if(!name||used[0]===name)return;
    const pos=used.indexOf(name);if(pos>=0)used.splice(pos,1);
    used.unshift(name);if(used.length>16)used.pop();
  }
  function previousNode(){
    const list=viewed();
    if(list.length<2||selecting)return '';
    if(practice)return list.find(n=>n!==practice.active&&practice.rows.some(x=>x.Name===n))||'';
    if(!manualAllowed())return '';
    return list.find(n=>n!==snapshot.Node&&snapshot.Regions.some(g=>!g.Error&&
      g.Nodes.some(x=>x.Name===n&&!x.Selected&&x.CanSelect)))||'';
  }
  function recallNode(name){
    if(name!==previousNode()||!link.open||showPage!=='nodes'||shellHidden)return;
    choices.reset();region='all';onlySaved=false;nodeError=null;selected='';
    $('nodeList').scrollTop=0;$('nodeTabs').scrollLeft=0;renderList(true);
    previewNode(name);
  }
  function revealNode(name,role){
    if(!link.open||showPage!=='nodes'||selecting||shellHidden||!name)return;
    const current=practice?practice.active:snapshot.Node;
    if(role==='active'&&name!==current)return;
    if(role==='target'&&name!==(link.model?.selected||link.preview))return;
    const value=link.model?.rows?.find(n=>n.Name===name);
    if(role==='target'&&value&&!value.Selected&&value.CanSelect&&(practice||manualAllowed())){
      previewNode(name);
      return;
    }
    const reset=!value;
    if(reset&&role!=='active')return;
    const hadSelection=!!selected;
    if(reset){
      choices.reset();region='all';onlySaved=false;
      $('nodeTabs').scrollLeft=0;
    }
    selected='';nodeError=null;link.clear();
    renderList(true,name);
    const entry=choices.rows.get(name);
    if(!entry){notify('找不到这条线路，请刷新列表。','warn');return}
    const item=entry.b;
    // The active row is intentionally disabled for selection. Make the
    // enclosing row momentarily focusable without activating a side button.
    const focus=item.disabled?item.parentElement:item;
    if(item.disabled){
      focus.tabIndex=-1;
      focus.setAttribute('aria-label',full(name)+(name===current?' · 正在使用':''));
    }
    focus.focus({preventScroll:true});item.scrollIntoView({block:'center'});
    OrbitMotion.accent(item.parentElement,'mint');
    if(hadSelection)locatedNotice=notify('已定位当前线路，原预选已取消');
  }
  function editLinkOrigin(){
    if(!link.open||showPage!=='nodes'||selecting||shellHidden||map.isEditing||linkEdit)return;
    linkEdit={context:pickerKey(),hover:link.preview,scroll:$('nodeList').scrollTop,
      pane:$('nodePage').scrollTop,tabs:$('nodeTabs').scrollLeft};
    choices.closeMenu();hints.hide();clearNotice();
    link.release();$('drawer').close();showPage='';
    if($('noticeSlot').contains($('notice')))$('shell').append($('notice'));
    map.open();
    pauseRender();
  }
  function resumeLinkEditor(){
    if(!linkEdit)return;
    const mark=linkEdit;linkEdit=null;
    if(mini.active||observer.isOpen||$('drawer').open){dismiss();return}
    const changed=mark.context!==pickerKey();
    if(changed){
      selected='';nodeError=null;rememberPicker();
    }
    showPage='nodes';navHighlight();
    $('drawer').showModal();link.mount(!!practice);
    if(!$('notice').hidden)$('noticeSlot').append($('notice'));
    pauseRender();renderList(true);
    $('nodeList').scrollTop=mark.scroll;$('nodePage').scrollTop=mark.pane;
    $('nodeTabs').scrollLeft=mark.tabs;
    $('linkEdit').focus({preventScroll:true});
    if(changed)notify('线路状态已改变，请重新选择节点','warn');
    else if(!selected&&mark.hover)link.inspect(mark.hover,'initial');
  }
  function abandonPractice(){
    if(!practice)return;
    clearTimeout(practice.timer);
    practice=null;selecting=false;selected='';nodeError=null;
    $('sampleFailure').checked=false;$('nodeSampleFlag').hidden=true;
    $('sampleFailure').disabled=false;
    // Restore the previous view even when an overlay interrupts practice.
    if(!map.isEditing)map.planet.setRoute(map.origin,map.target||null,false,false);
  }
  function openPractice(){
    if(practice||!client?.idle||client.state.busy||client.state.operation==='start'||shellHidden||
       mini.active||observer.isOpen||map.isEditing||selecting||$('drawer').open)return;
    if(mainPage!=='overview')navigate('overview');
    const rows=OrbitInsights.practiceRows();
    const active=sample?.Name||rows[0].Name;
    for(const n of rows)n.Selected=n.Name===active;
    practice={active,rows,recent:[active],stars:new Set(),turn:0,timer:0,done:false};
    region='all';selected='';onlySaved=false;nodeError=null;
    choices.reset();searchText.clear();
    $('sampleFailure').checked=false;
    show('nodes');$('nodeList').scrollTop=0;$('nodeTabs').scrollLeft=0;
    renderList(true);
    const other=rows.find(n=>!n.Selected&&n.regions[0]!==rows.find(x=>x.Selected)?.regions[0]);
    if(other)link.inspect(other.Name,'initial');
  }
  function simulateSelection(candidate){
    const p=practice;
    if(!p||!candidate||candidate.Selected||!candidate.CanSelect||selecting)return;
    const fail=$('sampleFailure').checked;
    $('sampleFailure').checked=false;p.done=false;selecting=true;nodeError=null;
    clearNotice();renderList(true);
    p.timer=setTimeout(()=>{
      if(p!==practice)return;
      p.timer=0;selecting=false;selected='';
      if(fail){
        nodeError={message:'模拟失败，仍使用原示例线路',name:candidate.Name,generation:gen};
      }else{
        p.active=candidate.Name;p.turn++;p.done=true;
        p.recent=[p.active,...p.recent.filter(n=>n!==p.active)];
        for(const n of p.rows)n.Selected=n.Name===p.active;
      }
      if(showPage!=='nodes'||shellHidden)return;
      renderList(true);
      if(fail){
        OrbitMotion.accent($('nodeDiff'),'red');$('nodeDiff').querySelector('button')?.focus({preventScroll:true});
      }else{
        OrbitMotion.accent($('linkReadout'),'mint');
        notify('已切换示例 · '+p.active,'ok');
        $('nodeQuery').focus({preventScroll:true});
      }
    },650);
  }
  function clearSelection(){
    if(selection){clearTimeout(selection.timer);clearTimeout(selection.deadline)}
    selection=null;selecting=false;manualTarget='';
  }
  function submitNode(candidate,done){
    const identified=client?.state?.selectionIds===true;
    const request={type:'select',target:candidate.Name,previous:openedOn,generation:gen};
    if(identified){requestNumber=requestNumber%2147483647+1;request.requestId=requestNumber}
    const id=selection={done,target:candidate.Name,ticket:link.ticket,requestId:request.requestId,at:snapshotSerial,
      epoch:client?.state?.epoch,profile:client?.state?.profileId,slow:false};
    clearNotice();selecting=true;nodeError=null;manualTarget=candidate.Name;renderList(true);
    id.timer=setTimeout(()=>{
      if(selection!==id)return;
      id.slow=true;renderList(true);
    },8500);
    id.deadline=setTimeout(()=>{
      if(selection!==id)return;
      clearSelection();awaitSnapshot=true;selected='';
      const message='尚未收到切换确认，正在重新读取状态';
      id.done?.(message);
      if(showPage==='nodes'&&id.ticket===link.ticket)nodeError={message,generation:gen};
      record(message);renderList(true);
      if(!shellHidden)notify(message,'warn');
      // Read-only refresh. A timed-out write is never repeated.
      refresh();
      if(observer.owned)observer.syncOwned();
    },60000);
    post(request);
  }
  function selectionReply(m){
    const id=selection;
    if(!id||id.epoch!==client?.state?.epoch||id.profile!==client?.state?.profileId||
      (id.requestId!==undefined&&(m.requestId!==id.requestId||m.target!==id.target||m.epoch!==id.epoch))||
      (id.requestId===undefined&&(m.requestId!==undefined||m.target!==undefined&&m.target!==id.target)))return;
    const here=showPage==='nodes'&&id.ticket===link.ticket;
    const target=id.target;
    clearSelection();
    const match=!m.error&&snapshotSerial>id.at&&!snapshot.Error&&!client?.state?.uncertain&&snapshot.Mode==='global'&&
      (!client?.state?.mode||client.state.mode==='global')&&
      snapshot.GlobalSelection===target&&snapshot.Node===target&&snapshot.Regions.some(g=>!g.Error&&g.Nodes.some(n=>n.Selected&&n.Name===target));
    const failure=m.error||(!match?'仍未核实目标线路，请查看当前状态。':'');
    if(id.done&&id.done(failure)){if(failure)record(failure);return}
    if(!here){
      if(showPage==='nodes'){
        if(pickerChanged()){selected='';nodeError=null}
        rememberPicker();renderList(true);
      }
      if(failure)record(failure);
      if(!shellHidden)notify(failure||('已切换到 '+currentName()),failure?'warn':'ok');
      return;
    }
    if(failure){
      nodeError={message:failure,name:target,generation:openedGeneration};
      selected='';rememberPicker();record(failure);renderList(true);
      if(!shellHidden){OrbitMotion.accent($('nodeDiff'),'red');$('nodeDiff').querySelector('button')?.focus({preventScroll:true})}
    }else{
      nodeError=null;dismiss();
      if(!shellHidden&&mainPage==='overview')link.confirmed?.();
      if(!shellHidden)notify('已切换到 '+currentName()+(geoPending&&prefs.locate?'，正在核对出口':''),'ok');
    }
  }
  const choices=new OrbitChoices({
    make,grade,nice,full,latency,preview:previewNode,profile:openProfile,star:toggleFavorite,
    busy:()=>selecting,visible:()=>showPage==='nodes',saved:name=>savedNodes().has(name),
    inspect:(name,source)=>link.inspect(name,source),notify,
    trend:name=>practice?practice.rows.find(n=>n.Name===name)?.trend:qualityCache.get(24)?.rows.get(name)?.trend,
    contextKey:pickerKey,demo:()=>!!practice,
    update:()=>renderList(false),
    page:()=>{selected='';nodeError=null;renderList(true)},
    search:()=>{nodeError=null;$('nodeList').scrollTop=0;renderList(true)},
    clear:()=>{
      choices.reset();region='all';selected='';onlySaved=false;nodeError=null;
      renderList(true);$('nodeTabs').scrollLeft=0;$('nodeQuery').focus();
    }
  });
  const regionRows=new Map();
  const regionData=code=>snapshot.Regions.find(r=>r.Code===code)||{Code:code,Nodes:[],Error:'未读取到该地区'};
  const getCurrentRegion=()=>{
    if(snapshot.Mode!=='global'||snapshot.Error||!snapshot.Node||snapshot.Node==='DIRECT')return '';
    const found=new Set(snapshot.Regions.filter(g=>!g.Error&&g.Nodes.some(n=>n.Selected&&n.Name===snapshot.Node)).map(g=>g.Code));
    if(found.size)return found.size===1?[...found][0]:'';
    return codes.find(code=>snapshot.Node.includes(names[code]))||'';
  };
  const currentName=()=>parallel()?'并行只读':client?.idle?'内核已停止':snapshot.Error?'内核未连接':snapshot.Mode==='rule'?'规则分流':snapshot.Mode==='direct'||snapshot.Node==='DIRECT'?'直连模式':nice(snapshot.Node)||(client?.state?.balanced?'负载均衡':snapshot.Mode?'自动策略':'正在连接');
  function controls(kind){
    return {type:kind,interval:prefs.interval,autoMeasure:prefs.autoMeasure,locate:prefs.locate};
  }
  function sendMemoryPreference(){
    post({type:'window',action:'backgroundMemory',enabled:prefs.backgroundMemory});
  }
  // The native engine can serve traffic without a document. Returning to
  // profiles and resuming a map edit both require explicit host support.
  let transientSettings=false,hiddenProfile=null;
  function canRetire(offer){
    const s=client?.state;
    const empty=client?.idle&&(s.runtimeMissing||s.engine==='native')&&!$('launchHero').hidden;
    const nativeRunning=s?.running&&s.engine==='native'&&!s.uncertain&&timeline.persistent!==false&&
      !client.inFlight&&!client.tests.size&&!client.connRequest;
    return (empty||nativeRunning)&&!(s.busy||s.operation||showPage||sample||practice||linkEdit||link.open||selection||
      isBusy||measuring||selecting||observer.isOpen||mini.active||atlas.full||offer.compact||offer.fullscreen||
      transientSettings||!map.originStored||document.querySelector('dialog[open]'));
  }
  function checkHiddenProfile(offer,wasHidden){
    if(!offer.hidden||mainPage!=='profiles'||wasHidden&&hiddenProfile===null){hiddenProfile=null;return}
    // Hiding can dismiss private dialogs and editors. Check before that
    // cleanup, and refuse later offers throughout the same hidden interval.
    try{
      if(!host||parallel()||map.isEditing||map.planet.manual||atlas.open||comparison.isOpen||insights.isOpen||
        commands.isOpen||!timeline.persistent||!canRetire(offer)||!client.canReopenProfiles()||
        wasHidden&&(hiddenProfile.epoch!==client.state.epoch||hiddenProfile.key!==client.key)){
        hiddenProfile=null;return;
      }
      if(!wasHidden)hiddenProfile={epoch:client.state.epoch,key:client.key};
    }catch{hiddenProfile=null}
  }
  function retirement(offer){
    const s=client?.state,hold={canPark:false};
    if(!canRetire(offer))return hold;
    if(mainPage==='profiles'){
      if(!hiddenProfile||offer.profileRest!==true||offer.sleepToken>2147483647)return hold;
      return {canPark:false,profileRest:'profiles'};
    }
    if(!map.isEditing)return {canPark:mainPage==='overview'&&!map.planet.manual};
    if(offer.mapRest!==true||parallel()||s.testing||s.engine!=='native'||!['overview','atlas'].includes(mainPage)||
       !client||client.inFlight||client.tests.size||client.connRequest||atlas.open!==(mainPage==='atlas'))return hold;
    // canPark stays false: legacy hosts must never dispose a draft.
    const mapDraft=map.sleepDraft(atlas);
    return mapDraft?{canPark:false,mapDraft}:hold;
  }
  let restoredMapToken=0;
  function resumeMap(m){
    if(!host||parallel()||!Number.isInteger(m.sleepToken)||m.sleepToken<=0||m.sleepToken>2147483647)return;
    if(m.sleepToken!==restoredMapToken){
      if(map.isEditing||document.querySelector('dialog[open]'))return;
      const draft=LocationUI.readDraft(m.mapDraft);
      if(!draft)throw new Error('invalid draft');
      atlas.lines=draft.lines;atlas.plane=draft.plane;atlas.directory=draft.directory;atlas.wasOpen=draft.wasOpen;
      if(draft.atlas)navigate('atlas');
      map.resumeDraft(draft);
      restoredMapToken=m.sleepToken;
    }
    post({type:'window',action:'mapRestored',sleepToken:m.sleepToken});
  }
  function windowResources(m){
    const low=shellHidden&&prefs.backgroundMemory&&!!m.lowMemory;
    $('shell').classList.toggle('low-memory',low);
    chart.setHidden(shellHidden,low);
    comparison.setHidden(shellHidden,low);
    if(shellHidden)searchText.clear();
    if(low){
      qualityCache.clear();
      map.planet.setPaused(true);
      for(const entry of mini.lines)entry.canvas.width=entry.canvas.height=1;
    }
    map.planet.setLowMemory(low);
  }
  function save(){
    try{localStorage.setItem('orbit.prefs.v1',JSON.stringify(prefs));transientSettings=false;return true}
    catch{transientSettings=true;notify('设置仅对本次运行有效，未能保存在本机','warn');return false}
  }
  const appearance={theme:'配色',surface:'底图',motion:'界面动效',quality:'渲染质量',clouds:'云层',animate:'航线动效',grid:'经纬网',labels:'地名',routes:'其他航线'};
  function setAppearance(key,value,restore=false){
    const prior=prefs[key];
    if(value===prior)return;
    prefs[key]=value;prefs.terrain=prefs.surface==='day';
    const saved=save();configure();
    if(key==='theme')OrbitMotion.change($('themePicker').querySelector('[aria-pressed=true] i'));
    if(!saved||showPage!=='settings')return;
    const label=key==='theme'?themes[value]:key==='surface'?surfaces[value]:
      typeof value==='boolean'?(value?'已开启':'已关闭'):$(key).selectedOptions[0]?.textContent;
    const message=appearance[key]+' · '+label;
    if(restore){notify('已恢复'+message,'ok');return}
    notify(message,'ok',{label:'撤销',run:()=>{
      if(showPage!=='settings'||prefs[key]!==value)return;
      setAppearance(key,prior,true);
    }});
  }
  function pickSurface(key){
    if(options.surface.includes(key))setAppearance('surface',key);
  }
  function configure(){
    prefs.terrain=prefs.surface==='day';
    OrbitMotion.configure(prefs.motion,prefs.quality);prism?.schedule('prefs');
    text('motionNote',prefs.quality==='eco'?'节能模式已暂停界面和地图动效。':OrbitMotion.reduced?
      (prefs.motion==='reduce'?'已停用界面转场、地图惯性和动态云层。':'Windows 已开启减少动效。'):'跟随 Windows 动画设置。减少动效会同时停止地图转场、惯性和云层漂移。');
    for(const k in prefs){
      if(k==='theme')continue;
      if(options[k])$(k).value=String(prefs[k]);else $(k).checked=prefs[k];
    }
    document.documentElement.dataset.theme=document.body.dataset.theme=prefs.theme;
    for(const b of all('#themePicker button'))b.setAttribute('aria-pressed',String(b.dataset.theme===prefs.theme));
    $('shell').classList.toggle('no-motion',!prefs.animate||OrbitMotion.reduced);
    $('shell').classList.toggle('no-labels',!prefs.labels);
    $('toggleSurface').setAttribute('aria-pressed',String(prefs.terrain));
    map.planet.terrain=prefs.terrain;map.planet.grid=prefs.grid;
    map.planet.animate=prefs.animate&&!OrbitMotion.reduced;map.planet.theme=prefs.theme;
    map.planet.surface=prefs.surface;map.planet.quality=prefs.quality;
    map.planet.clouds=prefs.clouds ? .63 : 0;
    atlas.enabled=prefs.routes;atlas.controls();
    map.planet.resize();map.planet.overlay();map.planet.invalidate();chart.draw();
    if(mainPage==='analytics')analytics.refresh(true);
  }
  function resolve(travel=false){
    if(observer.isOpen||practice&&link.open)return;
    if(sample&&client?.idle&&mainPage==='overview'){
      map.resolve(null,sample.regions[0],sample.Name+' · 示例',false,travel);
      text('sampleOrigin',map.origin.name);$('sampleOrigin').title=map.origin.name;
      text('sampleArrival',' → '+(map.target?.name||'地区示意')+' · '+$('distance').textContent);
      return;
    }
    const code=getCurrentRegion();
    const pinned=snapshot.Mode==='global'&&!snapshot.Error&&snapshot.Node&&snapshot.Node!=='DIRECT';
    map.resolve(prefs.locate&&pinned?exit:null,code,currentName(),pinned&&geoPending,travel);
    atlas.update(snapshot,code);
  }
  function setStatus(id,key){
    const el=$(id);
    el.className='status '+(colors[key]||'wait');
  }
  function renderConnection(){
    syncPolish();
    if(client?.idle){
      $('earth').dataset.health='idle';
      text('nodeTitle',currentName());$('nodeTier').hidden=true;
      $('connection').querySelector('span').textContent=parallel()?'仅查看':'待启动';setStatus('connection','Idle');
      text('mainPort','');text('mainState',parallel()?'并行只读':'未启动');text('systemAlert','');
      $('tempState').hidden=true;setStatus('clashState','Idle');return;
    }
    const main=probes[port],other=probes[7899];
    let state=main?.Status||'Unknown';
    let link={Up:'端口可用',Idle:'未启用',Down:'端口异常',Unknown:'待确认'}[state];
    if(!main)link='检测中';
    if(snapshot.Error){state='Down';link='控制器离线'}
    else if(snapshot.Mode==='direct'||snapshot.Node==='DIRECT'){link='正在直连';state='Idle'}
    else if(gen>=0&&!(snapshot.MixedPort>0)){state='Unknown';link='未设置混合端口'}
    else if(!client?.state&&route.Port===7899&&port!==7899){link='已用临时通道';state='Unknown'}
    else if(route.Port!==port&&!snapshot.Tun&&state==='Up'){link='端口可用';state='Up'}
    setStatus('connection',state);$('connection').querySelector('span').textContent=link;
    $('earth').dataset.health=colors[state]||'wait';
    $('connection').title=snapshot.Error||main?.Detail||'正在检测 本机代理';
    $('mode').textContent=snapshot.Error?'检查独立内核':({global:'全局模式',rule:'规则模式',direct:'直连模式'})[snapshot.Mode]||'读取状态中';
    const describe=(p,n)=>{
      if(!p)return '检测中';
      if(p.Status==='Up')return route.Port===n?'使用中':n===port&&snapshot.Tun?'TUN 已开':'可用';
      return {Idle:'未启用',Down:'不通',Unknown:'待确认'}[p.Status];
    };
    const known=snapshot.MixedPort>0&&!snapshot.Error;
    text('mainPort',known?port:'—');text('mainState',known?describe(main,port):gen<0?'检测中':snapshot.Error?'待重连':'未配置');
    text('auxState',describe(other,7899));$('tempState').hidden=!!client?.state||port===7899;
    setStatus('clashState',main?.Status);setStatus('tempState',other?.Status);
    text('systemAlert',client?.state?'':route.Kind==='Off'?(snapshot.Tun?'TUN 模式':'系统代理已关闭'):route.Kind==='PAC'?'系统使用 PAC':route.Kind==='Other'?'系统使用其他代理':'');
    if(showPage==='network')renderNetwork();
  }
  function renderHero(){
    const title=currentName();
    const changed=$('nodeTitle').textContent!==title;
    text('nodeTitle',title);$('nodeTitle').title=title;
    if(changed&&!shellHidden&&mainPage==='overview'&&!mini.active&&!client?.idle)OrbitMotion.change($('nodeTitle'));
    $('nodeTitle').style.fontSize=title.length>12?'23px':title.length>7?'30px':'';
    const tier=grade(snapshot.Node);text('nodeTier',tier);$('nodeTier').hidden=!tier;
    text('delay',snapshot.ActiveDelay>0?snapshot.ActiveDelay:'—');
    text('delayLabel',snapshot.ActiveDelay===0?'测速未成功':snapshot.ActiveDelay<0?'暂无节点延迟':'节点延迟');
    $('latencyStat').title=OrbitQuality.detail(measurements([{Name:snapshot.Node}])[0]);
    $('pickNode').lastChild.nodeValue=snapshot.Mode==='global'?'切换节点':'查看节点';
    renderConnection();resolve();
  }
  function addTab(code,label){
      const tab=make('button','',label);tab.dataset.code=code;
      tab.onclick=()=>{
        if(selecting||region===code)return;
        const prev=$('nodeTabs').querySelector('.selected');
        region=code;selected='';nodeError=null;$('nodeList').scrollTop=0;renderList(true);
        OrbitMotion.indicator(prev,tab);
        tab.scrollIntoView({block:'nearest',inline:'nearest'});
      };
      $('nodeTabs').append(tab);
  }
  function syncGroups(){
    const next=[...new Set([...baseCodes,...snapshot.Regions.filter(g=>g.Nodes.length&&names[g.Code]).map(g=>g.Code)])];
    if(next.join()===codes.join())return;
    codes=next;
    if(region!=='all'&&!codes.includes(region)){region='all';selected=''}
    $('nodeTabs').replaceChildren();addTab('all','全部');
    for(const code of codes)addTab(code,names[code]);
  }
  function buildRegions(){
    addTab('all','全部');
    for(const code of baseCodes){
      const item=make('button','region-row');
      const codeTag=make('span','code',code),name=make('span','region-name',names[code]);
      const track=make('span','track'),count=make('span','ms','待测');
      const bar=make('i');track.append(bar);
      const end=make('span','right-hint','›');
      const ratio=make('span','ratio','—');
      item.append(codeTag,name,ratio,track,count,end);item.onclick=()=>openNodes(code);
      $('regionRows').append(item);regionRows.set(code,{item,bar,count,ratio});
      addTab(code,names[code]);
    }
  }
  function renderRegions(){
    const active=getCurrentRegion();
    const valid=baseCodes.map(code=>{
      const group=regionData(code);
      const fastest=group.Nodes.filter(n=>n.Delay>0).sort((a,b)=>a.Delay-b.Delay);
      return {group,fastest};
    });
    const scale=Math.max(300,...valid.map(v=>v.fastest[0]?.Delay||0))*1.08;
    valid.forEach(({group,fastest})=>{
      const {item,count,bar,ratio}=regionRows.get(group.Code),first=fastest[0];
      const display=group.Error?'不可用':first?latency(first.Delay):group.Nodes.length&&group.Nodes.every(n=>n.Delay===0)?'均未成功':measuring?'测速中':'待测';
      count.textContent=display;count.classList.toggle('na',!first);
      const tested=group.Nodes.filter(n=>n.Delay>=0).length;
      ratio.textContent=tested&&!group.Error?fastest.length+' / '+group.Nodes.length:'—';
      ratio.title='测速成功 / 全部节点'+(tested<group.Nodes.length?' · '+(group.Nodes.length-tested)+' 个待测':'');
      bar.style.width=first?Math.max(1,100*first.Delay/scale)+'%':'0';
      item.classList.toggle('current',group.Code===active);
      const title=(group.Error||(!first?'暂无有效结果':'最快 '+full(first.Name)+' · '+display))+
        '  |  '+fastest.length+'/'+group.Nodes.length+' 测速成功'+(group.Code===active?'  |  当前地区':'');
      item.title=title;item.setAttribute('aria-label',names[group.Code]+'  '+title);
    });
  }
  function renderNetwork(){
    const root=$('channelCards');
    const sig=JSON.stringify([snapshot.Error,snapshot.MixedPort,snapshot.Version,snapshot.RuleSummary,snapshot.Tun,route,port,probes,historyByPort]);
    if(root._state===sig)return;
    root._state=sig;root.replaceChildren();
    const detail=(left,right)=>{
      const r=make('div','setting');r.append(make('span','',left),make('span','',right));root.append(r);
    };
    for(const p of new Set(client?.state?[port]:[port,7899])){
      const result=probes[p],history=historyByPort[p]||[];
      const card=make('div','channel-card');
      const header=make('div','channel-title'),badge=make('span','status '+(colors[result?.Status]||'wait'));
      badge.append(make('i'),make('span','',result?.Detail||'检测中'));
      const validPort=p!==port||(!snapshot.Error&&snapshot.MixedPort>0);
      header.append(make('strong','',(p===port?'本机代理':'临时通道')+' · '+(validPort?p:'—')),badge);
      if(!validPort)badge.lastChild.textContent=snapshot.Error?'控制器离线':'混合端口未配置';
      card.append(header);
      if(history.length){
        const details=make('div','probe-data'),strip=make('div','probe-strip');
        const metric=(label,value)=>{
          const box=make('div');box.append(make('span','',label),make('strong','',value));details.append(box);
        };
        metric('HTTPS 耗时',result?.Milliseconds>0?result.Milliseconds+' ms':'—');
        metric('连续失败',(failures[p]||0)+' 次');
        metric('最近检测',history.at(-1).time);
        const good=history.filter(x=>x.status==='Up').length;
        const summary=make('div','probe-key');
        summary.append(make('span','','本线路近 '+history.length+' 次 · '+good+' 次正常'),make('span','','最新 →'));
        strip.setAttribute('role','img');
        strip.setAttribute('aria-label','最近 '+history.length+' 次检测，正常 '+good+' 次，最多保留 30 次');
        for(let i=history.length-30;i<history.length;i++){
          const sample=history[i],marker=make('i');
          if(sample){
            marker.className=colors[sample.status]||'wait';
            marker.title=sample.time+' · '+sample.detail+(sample.ms>0?' · '+sample.ms+' ms':'');
          }
          strip.append(marker);
        }
        card.append(details,strip,summary);
      }
      root.append(card);
    }
    detail('系统 HTTPS 代理',route.Kind==='Local'?'127.0.0.1:'+route.Port:({Unknown:'无法读取',Off:'已关闭',PAC:'自动配置',Other:'其他代理'}[route.Kind]||'未知'));
    detail(client?.state?.engine==='native'?'星轨内置引擎':'内核版本',snapshot.Version||snapshot.Error||'—');
    detail('TUN',snapshot.Tun?'已开启':'已关闭');
    text('ruleNote',snapshot.RuleSummary?((snapshot.RuleSummary.startsWith('按目标分流')?'':'按目标分流。')+snapshot.RuleSummary):'节点延迟取自 内核的最近测速记录。HTTPS 检测耗时还包含建连和网站响应时间。');
  }
  function renderLog(){
    const root=$('events');root.replaceChildren();
    for(const event of log){
      const row=make('div','event');row.append(make('time','',event.time),make('span','',event.message));root.append(row);
    }
  }
  function navHighlight(){
    const active=['nodes','log'].includes(showPage)?showPage:mainPage;
    const old=document.querySelector('#top nav .active');
    for(const tab of all('#top nav button')){
      const on=tab.id===active||tab.id===active+'Nav'||(tab.id==='ppOverview'&&active==='overview');
      tab.classList.toggle('active',on);
      if(on)tab.setAttribute('aria-current','page');else tab.removeAttribute('aria-current');
    }
    polish.indicate(old,document.querySelector('#top nav .active'));
    syncPolish();
  }
  function pauseRender(){
    if(observer.isOpen)return;
    const blocked=mini.active||shellHidden||comparison.isOpen||insights.isOpen||commands.isOpen;
    const paused=blocked||!!prism?.showing()||(!link.open&&!['overview','atlas'].includes(mainPage)&&!map.isEditing);
    client?.visibility(mainPage,!blocked&&!map.isEditing);
    if(paused!==map.planet.paused)map.planet.setPaused(paused);
    $('shell').classList.toggle('paused',paused);
    liveEarth?.sync();window.OrbitReadiness?.sync();
  }
  function navigate(name,keepEdit=false,expert=false){
    if(parallel()&&['analytics','connections'].includes(name))return;
    commands.close();observer.close();insights.close();hints.hide();
    if(sample&&name!=='overview')sampleRoute(null);
    const previous=mainPage;
    dismiss(true);
    if(client?.dialog.open)client.close();
    if(map.isEditing&&!keepEdit)map.close(false);
    mainPage=name;prism?.navigate(name,expert);
    for(const [page,id] of [['overview','overviewBody'],['atlas','atlasPage'],['analytics','analyticsPage'],['profiles','profilesPage'],['connections','connectionsPage']])$(id).hidden=name!==page;
    if(atlas.open!==(name==='atlas')){
      if(map.isEditing){
        atlas.open=map.planet.atlas=name==='atlas';
        map.previousFlat=atlas.open&&atlas.plane;
      }else atlas.visit(name==='atlas');
    }
    pauseRender();navHighlight();
    if(name==='analytics')analytics.refresh(true);
    else if(!map.planet.paused){
      map.planet.resize();map.planet.invalidate();atlas.update(snapshot,getCurrentRegion());
      if(name==='overview')chart.draw();
    }
    if(!map.isEditing){
      const focused=document.activeElement.closest?.('#top nav');
      if(!focused)$('shell').focus({preventScroll:true});
      if(previous!==name&&!mini.active){
        const element={overview:client?.idle?'#launchHero':'.hero-info',atlas:'.atlas-head',analytics:'.an-heading',profiles:'.cl-head',connections:'.cn-head'}[name];
        OrbitMotion.change(document.querySelector(element));
      }
    }
  }
  const drawerTitles={nodes:'切换节点',log:'监控记录',network:'通道状态',settings:'设置',services:'服务检测',alerts:'故障提醒与转移',keys:'快捷键'};
  const drawerSection=name=>$(name==='nodes'?'nodePage':name+'Page');
  let returnTo=null;
  function show(name,via=null){
    if(parallel()&&['services','alerts','network'].includes(name))return;
    const drawer=$('drawer'),nested=drawer.open;
    if(nested&&showPage===name&&!via)return;
    const child=nested&&!via&&['alerts','services','keys'].includes(name)&&['nodes','network','settings'].includes(showPage);
    returnTo=child?{name:showPage,title:$('drawerTitle').textContent,focus:document.activeElement,
      drawerTop:drawer.scrollTop,top:drawerSection(showPage).scrollTop,listTop:$('nodeList').scrollTop,index:settingsNav.index}:null;
    if(child||via)checks.cancel();
    if(link.open&&name!=='nodes'){choices.closeMenu();link.release();pauseRender()}
    hints.hide();clearNotice();
    showPage=name;
    $('drawerBack').hidden=!returnTo;
    if(returnTo)$('drawerBack').setAttribute('aria-label','返回'+returnTo.title);
    $('settingsRail').hidden=name!=='settings';
    text('drawerTitle',name==='nodes'?(practice?'地球选线':snapshot.Mode!=='global'?'节点详情':drawerTitles.nodes):drawerTitles[name]);
    for(const page of all('#drawer > section')){
      page.hidden=page.id!==(name==='nodes'?'node':name)+'Page';
      if(!page.hidden)page.scrollTop=0;
    }
    navHighlight();
    if(name==='log')renderLog();
    if(name==='network')renderNetwork();
    if(name==='keys')OrbitRefine.shortcutList(parallel());
    if(name==='alerts')checks.backup();
    if(name==='services')checks.services();
    if(name==='settings')text('retentionNote',parallel()?
      '地图起点与外观只保存在这个窗口的独立目录中。观察到的线路和流量只在本次监控中显示。':timeline.retention&&timeline.persistent?
      '历史统计只保存在本机，当前保留 '+timeline.retention+' 天。可在分析页修改保留期或清空数据。':
      timeline.retention?'本机存储暂不可用，新记录仅在内存中保留。':'分析记录仅保留到本次运行结束。可在分析页更改保留时间。');
    if(!nested)drawer.showModal();
    syncTrace();
    if(name==='nodes'){
      if(!link.open){link.mount(!!practice);pauseRender()}
      $('nodeSampleFlag').hidden=!practice;
    }
    if(name==='settings')settingsNav.go(via?.index??0,{restore:via?.top,animate:false});
    if(via){
      if(name==='nodes'){
        const changed=!practice&&pickerChanged();
        if(changed){
          selected='';nodeError=null;rememberPicker();
          notify('线路状态已改变，请重新选择节点','warn');
        }
        renderList(false);$('nodeList').scrollTop=via.listTop;
      }
      drawerSection(name).scrollTop=via.top;
      (via.focus?.isConnected&&!via.focus.disabled&&via.focus.getClientRects().length?via.focus:$('dismiss')).focus({preventScroll:true});
    }else if(child)$('drawerBack').focus({preventScroll:true});
    // Opening a drawer can set keyboard focus without an explicit Tab.
    if(document.activeElement===$('dismiss')||document.activeElement===$('drawerBack'))hints.hide();
    drawer.scrollTop=via?.drawerTop??0;
    if(nested){
      OrbitMotion.change($('drawerTitle'),via?-12:12);
      OrbitMotion.play(drawerSection(name),[{opacity:.63},{opacity:1}],155);
    }
  }
  function drawerBack(){
    const page=returnTo;
    if(page)show(page.name,page);else dismiss();
  }
  function dismiss(changingPage=false){
    locatedNotice?.();locatedNotice=null;
    insights.close();
    comparison.close();
    checks.cancel();
    if(analytics.dialog.open)analytics.dialog.close();
    const hadEdit=!!linkEdit;linkEdit=null;
    const hadLink=link.open;
    const wasPractice=!!practice;
    if(hadLink)choices.closeMenu();
    if(wasPractice)abandonPractice();
    if($('drawer').open)$('drawer').close();
    if(hadLink)link.release();
    if(hadLink||wasPractice){pauseRender();if(wasPractice)resolve()}
    if($('noticeSlot').contains($('notice'))){clearNotice();$('shell').append($('notice'))}
    if(hadEdit||showPage==='nodes'||returnTo?.name==='nodes'){
      searchText.clear();choices.reset();
      $('recommendation').onclick=null;
    }
    returnTo=null;showPage='';syncTrace();hints.hide();if(changingPage!==true)navHighlight();atlas.wake();
  }
  function openNodes(code){
    if(parallel()){openPractice();return}
    if(client?.idle||client?.state?.mode==='rule'&&!code||client?.state?.mode==='direct'&&!code){navigate('profiles');return}
    region=code||'all';selected='';nodeError=null;rememberPicker();onlySaved=false;
    choices.reset();show('nodes');$('nodeList').scrollTop=0;renderList(true);
    $('nodeTabs').querySelector('.selected')?.scrollIntoView({block:'nearest',inline:'nearest'});
  }
  function openProfile(raw='',hours=24){
    if(practice||comparison.isOpen||selecting||mini.active||map.isEditing)return;
    comparison.update(snapshot,selecting);comparison.open(raw,hours);pauseRender();
  }
  function chooseCompared(name){
    const target=snapshot.Regions.find(g=>!g.Error&&g.Nodes.some(n=>n.Name===name&&!n.Selected&&n.CanSelect));
    if(!target||selecting||snapshot.Error||snapshot.Mode!=='global')return;
    openNodes(target.Code);selected=name;renderList(true);
    const row=$('nodeList').querySelector('.node-row[aria-pressed=true]');
    row?.scrollIntoView({block:'nearest'});row?.focus({preventScroll:true});
  }
  function filterRegion(code){
    if(!link.open||showPage!=='nodes'||selecting||shellHidden||!$('drawer').open||
       !/^(all|[A-Z]{2})$/.test(code)||!$('nodeTabs').querySelector('button[data-code="'+code+'"]:not([hidden])'))return;
    choices.reset();region=code;onlySaved=false;nodeError=null;selected='';link.clear();
    $('nodeList').scrollTop=0;renderList(true);
    $('nodeTabs').querySelector('button.selected')?.scrollIntoView({block:'nearest',inline:'nearest'});
  }
  function listedNodes(area=region){
    if(practice)return practice.rows.filter(n=>area==='all'||n.regions.includes(area));
    // A filter narrows membership only. It must never turn a node with
    // conflicting location information into a single map pin.
    const groups=codes.map(regionData);
    const unique=new Map();
    for(const g of groups)for(const node of g.Nodes){
      if(!unique.has(node.Name))unique.set(node.Name,{Name:node.Name,Delay:node.Delay,At:node.At,
        Selected:node.Selected,CanSelect:node.CanSelect,regions:[]});
      unique.get(node.Name).regions.push(g.Code);
    }
    const rows=Array.from(unique.values());
    return area==='all'?rows:rows.filter(n=>n.regions.includes(area));
  }
  function toggleFavorite(name,undo=false){
    if(selecting)return;
    const savedSet=savedNodes(),saved=!savedSet.has(name),key=starKey,keep=onlySaved;
    if(saved)savedSet.add(name);else savedSet.delete(name);
    let stored=true;
    if(!practice)try{localStorage.setItem(key,JSON.stringify([...favorites]))}catch{stored=false}
    renderList(false);
    const btn=all('#nodeList .node-fav').find(b=>b.dataset.name===name);
    if(btn)OrbitMotion.star(btn.firstElementChild,saved);
    else if(keep)($('nodeList').querySelector('.node-fav')||$('nodesSaved')).focus({preventScroll:true});
    if(!stored)notify('收藏更改仅对本次运行有效','warn');
    else if(undo)notify(saved?'已恢复收藏':'已撤销收藏','ok');
    else notify(saved?'已收藏 '+full(name):'已取消收藏 '+full(name),'ok',{label:'撤销',run:()=>{
      if(key===starKey&&savedSet===savedNodes()&&savedSet.has(name)===saved&&!selecting)toggleFavorite(name,true);
      else notify('列表状态已改变，请重新确认收藏。','warn');
    }});
  }
  function previewNode(name){
    if(selecting)return;
    locatedNotice?.();locatedNotice=null;
    nodeError=null;
    if(practice)practice.done=false;
    selected=name;renderList(false);
    const row=$('nodeList').querySelector('.node-row[aria-pressed=true]');
    if(!row)return;
    row.scrollIntoView({block:'nearest'});row.focus({preventScroll:true});
    OrbitMotion.star(row.querySelector('.radio'),true);
    OrbitMotion.change($('nodeDiff'));
  }
  function measurements(rows,hours=24,mode='quality'){
    const scoped=client?.state?.qualityScoped===true,names=rows.map(n=>n.Name),at=Date.now();
    let found=null;
    if(scoped){
      let prior=qualityCache.get(hours);
      if(!prior||at<prior.at||at-prior.at>=30000||names.some(name=>!prior.rows.has(name))){
        prior={at,rows:timeline.assess(names,hours,true,hours===24)};
        qualityCache.set(hours,prior);
      }
      found=prior.rows;
    }
    const site=OrbitQuality.scenes[mode]?.site;
    return rows.map(n=>({Name:n.Name,Delay:n.Delay,At:n.At,Selected:n.Selected,CanSelect:n.CanSelect,
      regions:n.regions,scoped,metrics:found?found.get(n.Name):timeline.stats(n.Name,hours),
      reading:site?client?.siteReading(n.Name,site):null}));
  }
  function insightModel(hours,mode){
    const filtered=showPage==='nodes',pool=filtered?filteredNodes():allCandidates();
    const source=filtered&&region!=='all'?names[region]||region:'所有地区';
    const note=!timeline.persistent?'统计仅限本次运行。':timeline.retention*24<hours?'当前最多保留 '+timeline.retention+' 天。':'';
    return {rows:measurements(pool,hours,mode),
      scope:source+' · '+pool.length+' 条',key:JSON.stringify([client?.state?.epoch,gen,snapshot.GlobalSelection,snapshot.Mode]),
      allow:!!(snapshot.Mode==='global'&&!snapshot.Error&&snapshot.GlobalSelection&&!selecting&&!client?.state?.uncertain&&!client?.state?.busy),
      note:client?.state?.qualityScoped&&!keysReady?'身份信息暂不可用，评分已暂停。':note,coverage:timeline.coverageLimit};
  }
  function openInsights(){
    if(practice||selecting||map.isEditing||mini.active||shellHidden||observer.isOpen)return;
    const demo=!!client?.idle;
    insights.open({demo,mode:showPage==='nodes'?$('nodeOrder').value:'quality',name:demo?sample?.Name||'':''});
  }
  const sampleRoutes=OrbitInsights.sampleRoutes();
  const sampleStops=sampleRoutes.map((node,i)=>{
    const stop=make('button');stop.setAttribute('aria-label',node.Name+' · 示例航线 '+(i+1));
    stop.onclick=()=>{if(node!==sample)sampleRoute(node,Math.sign(i-sampleRoutes.indexOf(sample)))};
    $('sampleStops').append(stop);
    return stop;
  });
  let priorView=null,priorLaunch=null;
  function sampleRoute(node,direction=0){
    if(!client?.idle||node&&(client.state.operation==='start'||map.isEditing))return;
    if(node&&mainPage!=='overview')navigate('overview');
    const entering=!sample&&!!node;
    if(entering){
      priorLaunch=document.activeElement===$('launchPath')?$('launchPath'):$('hostInsights');
      priorView=map.planet.bookmark();
    }
    const index=node?sampleRoutes.findIndex(n=>n.Name===node.Name):-1;
    sample=sampleRoutes[index]||null;
    $('samplePath').hidden=!sample;
    $('launchHero').classList.toggle('previewing',!!sample);
    $('launchPath').hidden=!!sample;
    if(sample){
      const oldStop=$('sampleStops').querySelector('[aria-current]');
      for(const [i,stop] of sampleStops.entries()){
        stop.tabIndex=i===index?0:-1;
        if(i===index)stop.setAttribute('aria-current','step');else stop.removeAttribute('aria-current');
      }
      if(!entering)OrbitMotion.indicator(oldStop,sampleStops[index]);
      if($('sampleStops').contains(document.activeElement))sampleStops[index].focus({preventScroll:true});
      text('sampleTitle',sample.Name);
      text('sampleIndex',String(index+1).padStart(2,'0')+' / '+sampleRoutes.length);
    }
    resolve(true);
    if(!sample){
      map.planet.restoreBookmark(priorView);
      priorView=null;
      OrbitMotion.change($('launchHero'));
    }else if(entering){
      $('nextSample').focus({preventScroll:true});
      OrbitMotion.change($('samplePath'));
    }else{
      OrbitMotion.change($('sampleTitle'),direction*12);
      OrbitMotion.change($('sampleDistance'),direction*7);
      OrbitMotion.accent($('sampleIndex'));
    }
  }
  function endSample(){
    if(!sample)return;
    sampleRoute(null);
    (priorLaunch?.getClientRects().length?priorLaunch:$('launchPath')).focus({preventScroll:true});
    priorLaunch=null;
  }
  function stepSample(offset){
    if(!sample)return;
    const at=sampleRoutes.indexOf(sample),len=sampleRoutes.length;
    sampleRoute(sampleRoutes[(at+len+offset)%len],offset);
  }
  function allCandidates(){
    const items=new Map();
    for(const g of snapshot.Regions)if(!g.Error)for(const n of g.Nodes){
      if(!items.has(n.Name))items.set(n.Name,{...n,regions:[]});
      items.get(n.Name).regions.push(g.Code);
    }
    return [...items.values()];
  }
  function paletteItems(){
    const actions=[];
    const add=(id,label,caption,keywords,icon,run,group='功能')=>actions.push({id,label,caption,keywords,icon,run,group});
    const idle=client?.idle;
    if(ownedAvailable())add('owned-map','打开星轨实时星图','查看本次代理的流量、轨迹并从地球切换线路','监控 节点地图 回放 线路','world',()=>openOwned('map'));
    if(!parallel()&&window.OrbitDesktop)add('desktop4','桌面与启动','托盘、快捷键与启动选项','热键 启动 登录','settings',()=>window.OrbitDesktop.open());
    const visit=p=>()=>navigate(p);
    add('origin','选择地图起点',map.origin.name+' · 地图取点或输入经纬度','地址 定位 城市 出发点 位置 origin','location',()=>map.open());
    if(idle)add('preview','预览示例航线','用左右方向键查看十条离线示例','地图 地球 预览航线 体验','world',()=>sampleRoute(sample||sampleRoutes[0]));
    add('quality',idle?'线路评分示例':'线路评分',idle?'体验六个用途的示例推荐':'查看依据，手动预选','线路质量 推荐 稳定 视频 下载 会议 AI 节点','bars',openInsights);
    if(idle&&!client.state.busy)add('sample-duet','离线体验地球选线','并排比较两条航线，模拟切换','候选 模拟 地球选线 双线','switch',openPractice);
    if(idle&&client.state.libraryClosed&&!client.state.busy)
      add('library','打开本机代理库','查看说明后再决定是否打开','配置 导入 策略 订阅 管理','stack',()=>client.library());
    if(idle&&!client.state.testing&&!client.state.busy)
      add('observer','只读监控 Clash Verge','节点地图与实时流量，按次授权','流量 只读 观察 网络 状态','signal',openObserver);
    if(idle&&!client.profile)add('sample','离线体验策略组','试选 40 个示例节点','代理 切换 演示','stack',()=>client.example());
    if(idle&&!client.state.busy&&!sample&&$('launchStars')&&!$('launchStars').hidden)
      add('starmap','离线体验星图','旋转地球、对照线路、回看流量','地图 地球 模拟 体验 航线','world',rehearseStars);
    if(!idle&&snapshot.Mode==='global'){
      add('nodes','选择节点','筛选、排序和预选','代理','switch',()=>openNodes());
      add('stars','收藏的节点',favorites.size+' 个收藏','星标 常用','star',()=>{openNodes();if(showPage==='nodes'&&!onlySaved)$('nodesSaved').click()});
      add('compare','线路对比','按名称回顾两条线路的历史','比较','compare',()=>openProfile());
    }
    add('overview','回到概览','地球与当前状态','首页 home','compass',visit('overview'));
    add('profiles',parallel()?'只读监控与示例':'代理与配置',client?.state?.runtimeMissing?'策略组示例和只读监控':'订阅、策略组、固定到托盘','内核 代理库 DNS 导入 更新 订阅 规则 节点 托盘','stack',visit('profiles'));
    add('atlas','航线地图','地球与平面切换','地图 航线 世界 可视化 地形','world',visit('atlas'));
    add('settings','设置',parallel()?'外观、地球和只读说明 · Ctrl + ,':'外观、地球、检测与数据 · Ctrl + ,','偏好 隐私','settings',()=>show('settings'));
    add('keyboard','快捷键','查看键盘操作 · Ctrl + /','帮助 键盘 按键 快捷键 快捷操作 使用说明','list',()=>show('keys'));
    const settings=[
      [0,'themePicker','配色主题','外观 颜色 夜航 极光 星云 冰川 琥珀 浅色 深色'],
      [0,'motion','界面动效','外观 减少动效 动画 跟随系统'],
      [0,'quality','渲染质量','外观 节能 高画质 能耗 均衡 性能'],
      [0,'backgroundMemory','后台省内存','后台 释放内存 托盘 省电 资源'],
      [1,'surface','地球底图','地图 地貌 昼夜 网格 卫星 夜间灯光'],
      [1,'routes','其他地区航线','地图 概览 显示航线'],
      [1,'grid','选点经纬网','地图 网格 经度 纬度'],
      [1,'clouds','显示云层','地球 云朵 天气'],
      [1,'animate','航线与镜头动效','地球 动画 转场'],
      [1,'labels','显示起点和终点名称','地名 标注 标签'],
      [2,'interval','通道检测间隔','频率 检测 周期 秒'],
      [2,'autoMeasure','定时地区测速','自动测速 每10分钟'],
      [2,'locate','查询出口城市','出口定位 IP 代理查询'],
      [3,'settingsData','管理本机历史','数据 隐私 清空 保留期限']
    ];
    for(const [index,id,label,keywords] of settings)if(!parallel()||index<2)
      add('setting-'+id,label,'定位到'+['外观','地球','检测','数据'][index]+'设置',keywords,'settings',()=>{
        show('settings');settingsNav.go(index,{target:id});
      },'设置');
    if(!idle){
      add('connections','连接','当前应用、目标和命中规则','请求 流量 进程 来源','list',visit('connections'));
      add('analytics','网络分析','回顾流量与质量趋势','保留 历史 统计 数据','bars',visit('analytics'));
      add('alerts','故障提醒与转移','查看并设置提醒','告警 通知 备用','shield',()=>show('alerts'));
      add('services','服务检测','打开检测面板','ChatGPT Google YouTube 连通性 测速','target',()=>show('services'));
    }
    add('log','监控记录','本次运行中的事件','日志 变化','list',()=>show('log'));
    if(prism?.workspaceCommands)actions.push(...prism.workspaceCommands());
    if(!idle&&snapshot.Mode==='global'&&!snapshot.Error&&!client?.state?.uncertain){
      const items=allCandidates(),pins=client?.state?.profiles?.find(p=>p.id===client?.state?.profileId)?.pins||[];
      const priority=n=>favorites.has(n.Name)?0:pins.includes(n.Name)?1:n.Selected?2:3;
      items.sort((a,b)=>priority(a)-priority(b));
      for(const n of items){
        if(!n.CanSelect&&!n.Selected)continue;
        const number=nice(n.Name).match(/\d+/)?.[0]||'',codes=n.regions.map(code=>code+number).join(' '),saved=favorites.has(n.Name),pin=pins.includes(n.Name);
        const flags=[n.Selected?'当前线路':'仅预选',saved?'已收藏':'',pin?'托盘固定':'',latency(n.Delay)].filter(Boolean).join(' · ');
        const key=JSON.stringify([client?.state?.epoch,gen,n.Name,n.Selected]);
        add(key,full(n.Name),flags,n.Name+' '+codes+' '+n.regions.join(' '),saved?'star':pin?'pin':'signal',
          ()=>n.Selected?openProfile(n.Name):chooseCompared(n.Name),saved?'收藏':pin?'托盘节点':'节点');
      }
    }
    return actions;
  }
  function openCommands(){
    if(shellHidden||mini.active||atlas.full||map.isEditing||selecting||document.querySelector('dialog[open]'))return;
    clearNotice();commands.open();
  }
  function openObserver(){
    if(mainPage==='atlas')navigate('overview');
    observer.open();prism?.schedule('observer');
  }
  function rehearseStars(){
    if(!client?.idle||client.state.busy||sample||shellHidden||observer.isOpen||!$('launchStars'))return;
    if(mainPage!=='overview')navigate('overview');
    observer.practice();prism?.schedule('observer');
  }
  function tokensFor(node){
    const name=node.Name,zones=node.regions.join(' ');
    let words=searchText.get(name);
    if(words?.zones===zones)return words;
    const label=nice(name),clean=label.normalize('NFKC').toLowerCase().replace(/\s+/g,'');
    const number=clean.match(/\d+/)?.[0]||'',codes=node.regions.map(c=>c.toLowerCase()+number);
    const phrase=(name+' '+(grade(name)+label).replace(/\s+/g,'')+' '+
      node.regions.map((c,i)=>c+' '+names[c]+' '+codes[i]).join(' ')).normalize('NFKC').toLowerCase();
    words={zones,phrase,clean,codes};
    if(!shellHidden&&showPage==='nodes')searchText.set(name,words);
    return words;
  }
  function filteredNodes(values=listedNodes()){
    const terms=choices.query.split(/\s+/).filter(Boolean);
    const saved=savedNodes();
    if(!terms.length)return onlySaved?values.filter(n=>saved.has(n.Name)):values;
    return values.filter(n=>{
      if(onlySaved&&!saved.has(n.Name))return false;
      const words=tokensFor(n);
      return terms.every(t=>words.phrase.includes(t));
    });
  }
  // Reuse only this open panel's last result. A new snapshot, score table,
  // identity, filter, active favorites filter or eligibility boundary must
  // invalidate it. No second full list or cross-session cache is retained.
  let listRevision=0;
  function rankedView(q,order,filter){
    const at=Date.now(),prior=link.model?.view,quality=qualityCache.get(24);
    if(!practice&&!onlySaved&&client?.state?.qualityScoped&&quality&&
       prior?.quality===quality&&link.model.group===filter&&prior.frame===snapshotSerial&&
       at>=prior.at&&at<prior.until)return prior;
    const values=listedNodes(),items=filteredNodes(values),measured=practice?items:measurements(items);
    const recent=order==='recent',ranked=OrbitQuality.rank(measured,recent?'quality':order,at);
    const matched=order==='tier'?measured:ranked.map(x=>x.node);
    if(recent){
      const seen=new Map(viewed().map((n,i)=>[n,i]));
      matched.sort((a,b)=>(seen.get(a.Name)??100)-(seen.get(b.Name)??100));
    }
    if(q&&order!=='tier'&&matched.length>1){
      const key=q.replace(/\s+/g,''),exact=new Set();
      for(const n of matched){
        const words=tokensFor(n);
        if(words.clean===key||words.codes.includes(key))exact.add(n.Name);
      }
      if(exact.size)matched.sort((a,b)=>Number(exact.has(b.Name))-Number(exact.has(a.Name)));
    }
    let successful=0,best=null;
    for(const n of matched)if(n.Delay>0){
      successful++;if(!best||n.Delay<best.Delay)best=n;
    }
    const scores=qualityCache.get(24);
    let until=scores?scores.at+30000:at;
    for(const n of matched){
      const t=n.metrics?.lastAt;
      if(!Number.isFinite(t))continue;
      // Samples become usable at their timestamp and cease to be eligible
      // one millisecond past the inclusive age limit.
      const change=t>at?t:t+OrbitQuality.baseLifetime+1;
      if(change>at&&change<until)until=change;
    }
    return {at,until,quality:scores,frame:snapshotSerial,revision:++listRevision,
      matched,best,successful,suggestion:recent?null:OrbitQuality.choice(ranked,order)};
  }
  function renderList(force,locate=''){
    if(shellHidden||showPage!=='nodes')return;
    const q=choices.query,order=$('nodeOrder').value;
    const filter=JSON.stringify([region,q,order,onlySaved,gen,practice?.turn]);
    const view=rankedView(q,order,filter);
    const {matched,best,successful,revision}=view;
    const recent=order==='recent';
    const sampleNode=practice?.rows.find(n=>n.Selected);
    const delay=practice?sampleNode?.Delay:snapshot.ActiveDelay;
    const liveName=practice?practice.active:snapshot.Node;
    const global=!!practice||snapshot.Mode==='global'&&(!client?.state?.mode||client.state.mode==='global');
    const allowed=!!practice||manualAllowed();
    if(!practice&&!selecting&&(snapshot.Error||snapshot.Mode!=='global'||
       client?.state?.mode&&client.state.mode!=='global'||client?.state?.uncertain)){
      if(selected||nodeError&&!awaitSnapshot){
        selected='';if(!awaitSnapshot)nodeError=null;
        link.clear();
      }
    }
    const suggestion=allowed?view.suggestion:null;
    $('recommendation').hidden=!suggestion;
    if(suggestion){
      const {tag,node,reason}=suggestion;
      text('suggestTag',tag);text('suggestName',full(node.Name));text('suggestReason',reason);
      $('recommendation').disabled=selecting||node.Selected;
      $('recommendation').title=OrbitQuality.detail(node)+(node.Selected?' · 正在使用':' · 仅选中此建议，点击下方按钮才会切换');
      $('recommendation').onclick=()=>previewNode(node.Name);
    }
    const error=region==='all'||practice?'':regionData(region).Error;
    text('activeName',global&&(practice||!snapshot.Error)?full(liveName)||currentName():currentName());
    text('activeDelay',global?latency(delay):'');
    $('nodesFailover').disabled=selecting;
    all('#nodeTabs button').forEach(b=>{
      b.hidden=!!practice&&b.dataset.code!=='all'&&!baseCodes.includes(b.dataset.code);
      b.classList.toggle('selected',b.dataset.code===region);
      b.setAttribute('aria-pressed',String(b.dataset.code===region));b.disabled=selecting;
    });
    $('nodeQuery').disabled=selecting;$('nodeOrder').disabled=selecting;$('nodesSaved').disabled=selecting;
    $('compareChoice').disabled=selecting;
    $('openInsights').disabled=selecting||!matched.length;
    $('nodesSaved').setAttribute('aria-pressed',String(onlySaved));
    const current=matched.find(n=>n.Name===selected&&n.CanSelect&&!n.Selected);
    if(!current&&!selecting)selected='';
    const empty=onlySaved?'未找到收藏的节点。点亮节点右侧的星标即可收藏。':q?
      (region==='all'?'没有匹配的节点。':'该地区没有匹配的节点，试试切换到「全部」。'):(error||'当前分组没有可用信息。');
    choices.render({matched,revision,order,filter,selected,best,allowed,empty,locate,canClear:!!(onlySaved||q||region!=='all')});
    const samplePoint=sampleNode?OrbitLink.point(sampleNode):null;
    if(sampleNode)map.planet.setRoute(map.origin,samplePoint,false,true);
    const actual=global&&(practice||!snapshot.Error)&&liveName&&liveName!=='DIRECT'?
      {name:liveName,delay,point:samplePoint||map.target}:null;
    link.sync({rows:matched,view,region,stars:savedNodes(),allRows:()=>listedNodes('all'),
      selected:current?.Name||'',pending:selecting?(manualTarget||selected):'',
      group:filter,demo:!!practice,done:practice?.done,global,mode:snapshot.Mode,slow:selection?.slow,
      problem:nodeError,active:actual,summary:currentName(),previous:previousNode()});
    $('sampleFailure').disabled=selecting;
    const status=practice?(matched.length+' 个示例 · 仅离线模拟'):snapshot.Error||
      (!global?'全局模式下可手动切换':!allowed?(client?.state?.uncertain?'正在核对内核状态':'等待状态更新'):error||(
      choices.pending?'已更新延迟 · 移开鼠标后排序':recent?'最近使用优先 · 本次会话':successful+' / '+matched.length+' 个测速成功'));
    text('candidateHint',status);$('candidateHint').title=status;
    $('candidateHint').toggleAttribute('data-held',choices.pending);
    $('cancelChoice').hidden=!current||selecting;
    const diff=$('nodeDiff');
    $('applyNode').disabled=!current||!allowed||selecting;
    $('applyNode').setAttribute('aria-busy',String(selecting));
    const verb=practice?'模拟切换到 ':'切换到 ';
    text('applyNode',selecting?(practice?'正在模拟…':selection?.slow?'等待内核确认…':'正在切换…'):current?verb+full(current.Name):'请选择节点');
    $('applyNode').title=current?verb+full(current.Name):'';
    const diffKey=JSON.stringify([current?.Name,current?.Delay,delay,selecting,nodeError,gen,order,filter,allowed]);
    if(diff._key===diffKey&&!force)return;
    diff._key=diffKey;diff.replaceChildren();diff.toggleAttribute('data-error',!!nodeError);
    if(nodeError){
      const {message,name,generation}=nodeError;
      diff.append(make('span','',message));
      if(name&&allowed&&generation===gen&&matched.some(n=>n.Name===name&&n.CanSelect&&!n.Selected)){
        const retry=make('button','retry-node','重新预选');retry.title='重新预选 '+full(name)+'，确认后才切换';
        retry.onclick=()=>{if(generation===gen)previewNode(name)};diff.append(retry);
      }
    }else if(selecting){
      diff.append(make('span','',practice?'正在更新示例航线…':'已提交，等待内核确认…'));
    }else if(current&&current.Delay>0&&delay>0){
      const delta=current.Delay-delay;
      diff.append(make('span','',(practice?'示例延迟':'最近延迟')+'　'+delay+' ms → '+current.Delay+' ms'),
        make('strong',delta>0?'worse':'',delta===0?'延迟相同':(delta>0?'↑ ':'↓ ')+Math.abs(delta)+' ms'));
    }else{
      diff.append(make('span','',current?(current.Delay===0?'最近一次测速未成功，切换后可能无法连接。':full(current.Name)+' · '+latency(current.Delay)):practice?'点选节点后可模拟切换，不会更改系统代理。':allowed?'选定后，点击下方按钮确认切换。':'只能查看节点，当前无法手动切换。'));
    }
  }
  function singleOnly(){
    return !!client?.state?.running&&!snapshot.Error&&snapshot.Regions.some(g=>g.Nodes.length)&&
      !snapshot.Regions.some(g=>baseCodes.includes(g.Code)&&g.Nodes.length);
  }
  function measure(){
    if(client?.idle){notify('请先启动独立内核');return}
    if(measuring)return;
    if(singleOnly()){
      if(selecting)return;
      client.id=client.state.profileId;
      $('testSite').value='baseline';navigate('profiles');client.draw();
      $('testSite').focus({preventScroll:true});OrbitMotion.accent($('testSite'));
      notify('已选评分基准，点击想测的节点旁的测速按钮。');return;
    }
    setMeasuring(true);post({type:'measure'});
  }
  function setMeasuring(value){
    measuring=!!value;
    if(shellHidden)return;
    for(const b of all('.measure')){
      b.classList.toggle('busy',measuring);b.disabled=measuring||!!snapshot.Error||!host;
      b.setAttribute('aria-busy',String(measuring));
      b.querySelector('span').textContent=measuring?'正在测速':singleOnly()?'代理页单测':'地区测速';
      b.title=singleOnly()?'当前节点不在五个批量测速地区内，可在代理页逐个进行评分基准测速':'对五个常用地区组测速';
    }
    renderRegions();
  }
  function refresh(){
    if(client?.idle){client.send("state");return}
    if(isBusy||!host)return;
    isBusy=true;$('refresh').classList.add('busy');post({type:'refresh'});
  }
  function recentSuccess(){
    const history=(historyByPort[port]||[]).filter(r=>r.status==='Up'||r.status==='Down');
    const good=history.filter(r=>r.status==='Up').length,total=history.length;
    text('checkSuccess',total?Math.round(good*100/total):'—');
    $('checkPercent').hidden=!total;
    $('successStat').title=total?'主代理最近 '+total+' 次明确的 HTTPS 检测 · 成功 '+good+' 次':'正在等待主代理 HTTPS 检测结果';
  }
  function graphStats(){
    const cutoff=Date.now()-1000*Number(chart.span.value);
    const samples=chart.samples.filter(s=>s.time>=cutoff&&Number.isFinite(s.values[0]));
    if(!samples.length){text('peakRate','');return}
    const rates=samples.map(s=>s.values[0]);
    const avg=rates.reduce((a,b)=>a+b,0)/rates.length;
    const peak=TrafficChart.format(Math.max(...rates)).join(' ');
    text('peakRate','峰值 '+peak);
    $('peakRate').title='下载峰值 '+peak+' · 平均 '+TrafficChart.format(avg).join(' ')+' · '+rates.length+' 个采样';
  }
  function todayStats(){
    if(Date.now()-statsTime>=5000||!today||!statsTime){
      today=timeline.todayVolume();statsTime=Date.now();
      const volume=today.ms?TrafficChart.format(today.down+today.up).join(' ').replace('/s',''):'—';
      const tag=$('todayTraffic').querySelector('span');
      if(tag.textContent!=='今日流量 '+volume)tag.textContent='今日流量 '+volume;
    }
  }
  let clockInterval=0;
  function syncClock(){
    const visible=!shellHidden&&!document.hidden;
    if(!visible&&clockInterval){clearInterval(clockInterval);clockInterval=0}
    if(visible&&!clockInterval)clockInterval=setInterval(updateClock,1000);
  }
  document.addEventListener('visibilitychange',()=>{syncClock();if(clockInterval)updateClock()});
  function updateClock(){
    if(lastTick&&Date.now()-lastTick>10000){lastTick=0;chart.sample(-1,-1)}
    if(shellHidden)return;
    let secs=Math.floor((Date.now()-started)/1000);
    text('uptime',[Math.floor(secs/3600),Math.floor(secs/60)%60,secs%60].map(n=>String(n).padStart(2,'0')).join(':'));
    const left=Math.max(0,Math.ceil((nextCheck-Date.now())/1000));
    text('countdown',!host?'未连接宿主':isBusy?'刷新中':snapshot.Error?'正在重连':gen>=0&&!snapshot.MixedPort?'刷新状态':left?left+' 秒后检测':'检测中');
    mini.refresh();
    if(mini.active)return;
    if(client?.expireReadings()&&insights.isOpen&&!insights.demo)insights.refresh();
    client?.scores?.tick();
    window.OrbitOverview43?.tick();window.OrbitReadiness?.tick();
    if(mainPage==='analytics')analytics.refresh();
    if(mainPage==='overview'&&!prism?.showing())graphStats();
    if(showPage==='services')checks.services();
    todayStats();
  }
  function parallelSettings(){
    if(!$('parallelScope').hidden)return;
    const heading=$('checkHeading');
    text('checkHeading','只读监控');
    $('settingsRail').querySelector('[aria-controls=checkHeading]').textContent='监控';
    text('dataHeading','独立数据');
    for(let el=heading.nextElementSibling;el&&el.id!=='dataHeading';el=el.nextElementSibling){
      el.hidden=el.id!=='parallelScope';
    }
    $('settingsData').hidden=true;
    $('quality').closest('label').nextElementSibling.textContent='节能模式停用转场、动态云层和惯性。最小化时地球暂停渲染。';
    text('backgroundHelp','收起后结束只读监控。开启后，12 秒释放地球和图表，空闲首页约 3 分钟后卸载。并行只读窗口保留起点编辑界面。');
    $('shortcutList').replaceChildren();
  }
  function resetSession(s){
    clearSelection();used.length=0;awaitSnapshot=false;
    searchText.clear();
    observer.close();commands.close();insights.close();clearNotice();hints.hide();
    sample=priorView=priorLaunch=null;$('launchHero').classList.remove('previewing');$('samplePath').hidden=true;
    keysReady=false;qualityCache.clear();timeline.setIdentities(s.qualityScoped?[]:null);
    if(linkEdit||['nodes','alerts','services','network'].includes(showPage)||returnTo?.name==='nodes')dismiss();
    gen=-1;exit=null;geoPending=false;isBusy=measuring=selecting=false;started=Number.isSafeInteger(s.startedAt)&&s.startedAt>0&&s.startedAt<=Date.now()?s.startedAt:Date.now();nodeError=null;
    probes={};failures={};historyByPort={};nextCheck=lastTick=0;
    lastActual=automaticTarget=manualTarget=lastNode=selected='';
    port=s.port||0;route={Kind:'Unknown',Port:0};
    snapshot={Mode:'',Node:'',GlobalSelection:'',Error:s.running?'':s.parallel?'并行只读':'内核已停止',Regions:[],ActiveDelay:-1};
    chart.samples.length=0;chart.startedAt=null;chart.sample(-1,-1);timeline.onSnapshot(null);
    checks.snapshotChanged(snapshot,route,gen);
    syncGroups();renderHero();recentSuccess();setMeasuring(false);$('refresh').classList.remove('busy');
    record(s.parallel?'并行只读窗口已打开':s.running?'已启动独立内核':'内核待启动');
    requestAnimationFrame(()=>{if(!map.planet.paused){map.planet.resize();map.planet.invalidate();chart.draw()}});
  }
  let previousLibrary=null;
  function setProfile(profile,profiles){
    const id=profile?.id||'',ids=profiles.map(p=>p.id),library=ids.join('|');
    const switched=timeline.useProfile(id,ids);
    if(library!==previousLibrary){
      previousLibrary=library;
      try{
        for(const key of Object.keys(localStorage)){
          const m=/^orbit\.favoriteNodes\.v3\.([a-z0-9-]{1,64})$/i.exec(key);
          if(m&&!ids.includes(m[1]))localStorage.removeItem(key);
        }
      }catch{}
    }
    const name=profile?.name||'暂无配置';
    $('todayTraffic').title=name+' · 仅统计本配置的有效流量样本';
    const title=$('analyticsPage').querySelector('.an-heading h2');
    if(title){title.title='当前配置 · '+name;title.textContent=profile?'分析 · '+name:'网络分析'}
    if(!switched)return;
    used.length=0;
    if(selection)clearSelection();
    clearNotice();
    keysReady=false;qualityCache.clear();timeline.setIdentities(client?.state?.qualityScoped?[]:null);
    starKey='orbit.favoriteNodes.v3.'+id;favorites.clear();onlySaved=false;
    try{
      const items=JSON.parse(localStorage.getItem(starKey));
      if(Array.isArray(items))for(const x of items)if(typeof x==='string')favorites.add(x);
    }catch{}
    statsTime=0;today=null;todayStats();
    analytics.resetPeriod();
    if(mainPage==='analytics')analytics.refresh(true);
  }
  client=new OrbitClient({post,notify,record,navigate,origin:()=>map.open(),getOrigin:()=>map.origin.name+(map.origin.example?' · 示例':''),onSession:resetSession,onProfile:setProfile});
  client.scores=window.OrbitScores?.attach(client,{read:names=>timeline.assess(names,24,true,false),frame:()=>[keysReady,identityRevision,snapshotSerial]});
  liveEarth=window.OrbitLiveEarth?.attach(map.planet,{client,read:()=>({snapshot,prefs,mainPage,shellHidden,showPage,blocked:!!prism?.showing()||mini.active||map.isEditing||observer.isOpen||!!practice}),navigate});
  window.OrbitReadiness?.attach(client,{post,notify,navigate,read:()=>({shellHidden,mainPage,blocked:mini.active||map.isEditing||observer.isOpen||!!practice})});
  const trace=window.OrbitTrace?.attach(client);
  function syncTrace(){trace?.sync(showPage==='log'&&$('drawer').open&&!shellHidden&&!mini.active)}
  $('ownedStarMap')?.addEventListener('click',()=>openOwned());
  $('ownedFromProfile')?.addEventListener('click',()=>openOwned('map'));
  function receive(m){
    if(prism?.receive(m))return;
    try{return receiveOrbit(m)}
    finally{prism?.schedule(m?.type,m)}
  }
  function receiveOrbit(m){
    if(!m||typeof m!=='object')return;
    if(m.type==='mapRest'){
      try{resumeMap(m)}catch{
        post({type:'window',action:'mapRestFailed',sleepToken:m.sleepToken});
        notify('起点草稿未完整恢复，已保留临时副本。','warn');
      }
      return;
    }
    if(m.type==='clientNavigate'&&map.isEditing){
      notify('请先保存或取消起点选择，再切换页面。');return;
    }
    if(m.type==='clientNavigate'&&['home','quick','startCore','independence','center','repair','hub'].includes(m.page)){
      const s=client?.state,start=m.page==='startCore';
      if(!s||s.testing||s.parallel||!client.localCheck||shellHidden||mini.active||observer.isOpen||practice||
        sample||map.isEditing||document.querySelector('dialog[open]')){
        notify('请先回到主窗口，再从托盘打开。');return;
      }
      if(m.page==='home'||m.page==='quick'){prism?.fromTray(m.page);return}
      if(start&&(s.running||s.busy||s.operation||client.inFlight)){notify(s.running?'内核已在运行。':'正在处理其他操作，请稍后重试。');return}
      navigate('overview');prism?.sync();
      if(start)client.offerStart();
      else if(m.page==='hub')prism?.openHub();
      else if(m.page==='independence')prism?.inspect();
      else prism?.openCenter(m.page==='repair'?'repair':'transfer');
      return;
    }
    if(m.type==='clientNavigate'&&m.page==='readiness'){
      if(shellHidden||mini.active||observer.isOpen||practice||document.querySelector('dialog[open]')){
        notify('请先关闭当前面板，再打开接管检查。');return;
      }
      const s=client?.state;
      if(!s?.running||s.testing||s.parallel||s.engine!=='native'){
        notify('启动星轨内核后可检查接管状态。');return;
      }
      if(mainPage!=='overview')navigate('overview');
      $('overviewCheck')?.focus({preventScroll:true});
      window.OrbitReadiness?.open();return;
    }
    if(m.type==='traceRows'){trace?.receive(m);return}
    if(observer.receive(m))return;
    if(client.receive(m)){
      if(m.type==='clientState'&&client.state===m.state){
        window.OrbitReadiness?.sync();liveEarth?.sync();
        syncTrace();
        if(parallel())parallelSettings();
        if(observer.owned)observer.syncOwned();else if(client.state.running||client.state.operation==='start')observer.close();
        $('launchPath').hidden=!!sample||!client.idle||client.state.operation==='start';
        syncLaunch();syncPolish();
        if(practice&&(!client.idle||client.state.busy))dismiss();
        if(!practice&&showPage==='nodes')renderList(false);
        if(commands.isOpen)commands.refresh();
      }
      if(!shellHidden&&insights.isOpen&&!insights.demo&&['clientState','nodeTest'].includes(m.type))insights.refresh();
      return;
    }
    if(m.epoch!==undefined&&client.state&&(!client.state.running||m.epoch!==client.state.epoch))return;
    if(m.type!=='snapshot'&&m.generation!==undefined&&m.generation!==gen)return;
    switch(m.type){
      case 'qualityKeys':
        if(!client?.state?.running||!client.state.qualityScoped||m.epoch!==client.state.epoch||m.id!==client.state.profileId)break;
        identityRevision++;
        if(keysReady){
          used.length=0;
          if(showPage==='nodes'&&!selecting&&selected){
            selected='';nodeError=null;link.clear();notify('节点信息已更新，请重新选择。','warn');
          }
        }
        timeline.setIdentities(Array.isArray(m.entries)?m.entries:[]);
        keysReady=Array.isArray(m.entries)&&m.entries.length>0;qualityCache.clear();
        if(observer.owned)observer.syncOwned();
        if(!shellHidden){renderList(false);if(insights.isOpen)insights.refresh()}
        break;
      case 'traffic':liveEarth?.sample(m);window.OrbitOverview43?.traffic(m);client.connections.traffic?.(m.down,m.up,m.epoch);if(observer.owned)observer.traffic(m.down,m.up);lastTick=Date.now();chart.sample(m.down,m.up);if(Array.isArray(m.volumes))timeline.onNativeUsage(m.volumes);else timeline.onTraffic(m.down,m.up);break;
      case 'snapshot':{
        if(m.generation<gen)return;
        if(gen!==m.generation){
          gen=m.generation;exit=null;geoPending=!!m.enabled;probes={};failures={};historyByPort={};
        }
        searchText.clear();
        snapshot=m.data;route=m.route;port=m.port;snapshotSerial++;
        if(!snapshot.Error&&awaitSnapshot){awaitSnapshot=false;nodeError=null}
        if(observer.owned)observer.syncOwned();
        syncGroups();timeline.onSnapshot(client?.state?.qualityScoped&&!keysReady?{...snapshot,Regions:[]}:snapshot);
        qualityCache.clear();checks.snapshotChanged(snapshot,route,gen);
        if(!shellHidden)updateClock();
        if(!snapshot.Error){
          const actual=snapshot.Mode==='global'&&snapshot.Regions.some(g=>g.Nodes.some(n=>n.Selected&&n.Name===snapshot.Node))?snapshot.Node:'';
          if(actual&&lastActual&&lastActual!==actual)
            timeline.onSwitch(actual,actual===automaticTarget?'auto':actual===manualTarget?'manual':'external');
          if(actual)rememberUsed(actual);
          lastActual=actual;
        }
        if(!m.enabled){geoPending=false;exit=null}
        const newLeaf=snapshot.Mode==='global'?full(snapshot.Node):currentName();
        if(newLeaf!==lastNode){
          lastNode=newLeaf;record(snapshot.Error||'当前线路 · '+(newLeaf||'无单一节点'));
        }
        if(!practice&&showPage==='nodes'&&!selecting&&pickerChanged()){
          if(selected)notify('线路状态已改变，请重新选择节点');
          if(openedOn!==snapshot.GlobalSelection)record('节点已在外部更改');
          selected='';nodeError=null;rememberPicker();
        }
        if(!shellHidden){
          if(comparison.isOpen)comparison.update(snapshot,selecting);
          if(insights.isOpen)insights.refresh();
          if(commands.isOpen)commands.refresh();
          renderHero();recentSuccess();setMeasuring(measuring);renderList(false);
        }
        if(m.measured){record('已更新地区测速记录')}
        break;
      }
      case 'probing':{
        const wait=m.restored&&Number.isFinite(m.remaining)?Math.max(0,m.remaining):prefs.interval;
        nextCheck=Date.now()+wait*1000;updateClock();break;
      }
      case 'locating':geoPending=true;if(!shellHidden)resolve();break;
      case 'exit':{
        if(!prefs.locate||snapshot.Error||snapshot.Mode!=='global')break;
        geoPending=false;exit=m.result?.Valid?m.result:null;resolve();
        if(showPage==='nodes'&&!shellHidden)renderList(false);
        if(!exit||!map.target||map.target.estimated)record('出口城市暂不可用 · '+(m.result?.Error||'未取得结果'));
        else record('出口估计 · '+map.target.name);
        break;
      }
      case 'probe':{
        const r=m.probe,p=r.Port,before=probes[p]?.Status;
        if(m.restored){probes[p]=r;if(!shellHidden)renderConnection();break}
        if(r.Status==='Up'){
          if(failures[p]>0){record('端口 '+p+' 已恢复');if(p!==port&&prefs.inAppNotify)notify('端口 '+p+' 已恢复')}
          failures[p]=0;
        }else if(r.Status==='Down'){
          failures[p]=(failures[p]||0)+1;if(before!=='Down')record('端口 '+p+' · '+r.Detail);
        }else{
          failures[p]=0;
          if(r.Status!=='Idle'&&before!=='Unknown')record('端口 '+p+' 检测待确认 · '+r.Detail);
        }
        if(r.Status!=='Idle'&&!snapshot.Error&&snapshot.MixedPort>0){
          const history=historyByPort[p]||(historyByPort[p]=[]);
          history.push({status:r.Status,time:now(),detail:r.Detail,ms:r.Milliseconds});
          if(history.length>30)history.shift();
        }
        if(p===port){
          const observation=snapshot.Error||snapshot.MixedPort<=0?{Port:p,Status:'Unknown'}:r;
          timeline.onProbe(observation,prefs.interval);checks.onProbe(observation,m.failoverCount);if(!shellHidden)recentSuccess();
        }
        probes[p]=r;if(!shellHidden)renderConnection();break;
      }
      case 'service':checks.onResult(m);break;
      case 'failover':
        if(m.attempting)automaticTarget=checks.armed?.target||'';
        checks.onPlan(m);break;
      case 'busy':
        if(m.action==='measure')setMeasuring(m.active);
        else{isBusy=m.active;$('refresh').classList.toggle('busy',isBusy)}
        if(observer.owned)observer.syncOwned();
        break;
      case 'selection':{
        if(m.automatic){
          automaticTarget='';
          const message=m.error?'自动切换未确认 · '+m.error:'已切换至备用节点 · '+currentName();
          record(message);checks.alert(m.error?'failed':'changed',message);renderList(true);break;
        }
        selectionReply(m);
        if(observer.owned)observer.syncOwned();
        break;
      }
      case 'warning':record(m.text);notify(m.text,'warn');break;
      case 'windowState':{
        client.localCheck=m.localCheck===true;
        if(m.hidden||m.compact||m.fullscreen||!client.localCheck)client.discardDnsPreview();
        for(const b of all('[data-win=close]')){
          b.title=m.closeToTray?'关闭到托盘':'退出';b.setAttribute('aria-label',b.title);
        }
        const wasCompact=mini.active,wasHidden=shellHidden;
        checkHiddenProfile(m,wasHidden);
        if(m.hidden||m.fullscreen||m.compact){observer.close();commands.close()}
        if(m.compact){
          if(client.dialog.open)client.close();
          if(client.policies.dialog.open)client.policies.close();
          dismiss();
        }
        shellHidden=!!m.hidden;syncClock();
        link.suspend(shellHidden);
        OrbitMotion.suspend(shellHidden||m.compact);
        if(shellHidden||m.compact){clearNotice();hints.hide()}
        windowResources(m);
        if(m.hidden&&m.lowMemory&&Number.isSafeInteger(m.sleepToken)&&m.sleepToken>0&&$('shell').classList.contains('low-memory')){
          let reply={canPark:false};
          try{
            reply=retirement(m);
            if(reply.canPark||reply.mapDraft||reply.profileRest)timeline.flush();
            if(reply.profileRest&&!timeline.persistent)reply={canPark:false};
            if(reply.mapDraft&&client?.state?.running&&timeline.persistent===false)reply={canPark:false};
          }catch{reply={canPark:false}}
          post({type:'window',action:'sleepReady',sleepToken:m.sleepToken,...reply});
        }
        mini.state(m);syncPolish();syncTrace();
        if(atlas.full!==!!m.fullscreen){
          if(m.fullscreen){priorFull=mainPage;priorExpert=!!prism?.expert?.()}
          atlas.setFull(!!m.fullscreen);
          navigate(m.fullscreen?'atlas':priorFull,true,!m.fullscreen&&priorExpert);
        }
        pauseRender();
        if(wasHidden&&!shellHidden){
          if(comparison.isOpen)comparison.update(snapshot,selecting);
          if(insights.isOpen)insights.refresh();
          renderHero();recentSuccess();setMeasuring(measuring);renderList(true);
          statsTime=0;updateClock();mini.refresh(true);
        }
        const sizeControl=document.querySelector('[data-win=maximize]');
        sizeControl.title=m.maximized?'还原窗口':'最大化';
        sizeControl.setAttribute('aria-label',sizeControl.title);
        sizeControl.querySelector('rect').setAttribute('visibility',m.maximized?'hidden':'visible');
        sizeControl.querySelector('path').setAttribute('visibility',m.maximized?'visible':'hidden');
        if(!map.planet.paused){map.planet.resize();map.planet.invalidate();chart.draw()}
        if(mainPage==='analytics'&&!mini.active&&!shellHidden)analytics.refresh();
        if(wasCompact!==mini.active)$(mini.active?'mini':'shell').focus({preventScroll:true});
        break;
      }
    }
    if(mini.active&&m.type!=='windowState')mini.refresh();
  }
  $('applyNode').onclick=()=>{
    const candidate=listedNodes().find(n=>n.Name===selected);
    if(showPage!=='nodes'||!$('drawer').open||$('applyNode').disabled||selecting||shellHidden||
       !link.open||!candidate?.CanSelect||candidate.Selected)return;
    if(practice){simulateSelection(candidate);return}
    if(!host||!manualAllowed()||pickerChanged()||
       !snapshot.Regions.some(g=>!g.Error&&g.Nodes.some(n=>n.Name===candidate.Name&&n.CanSelect&&!n.Selected)))return;
    submitNode(candidate);
  };
  for(const k in prefs)if(k!=='theme')$(k).onchange=()=>{
    if(k==='terrain'){pickSurface($('terrain').checked?'day':'night');return}
    if(k==='surface'){pickSurface($('surface').value);return}
    const value=typeof prefs[k]==='boolean'?$(k).checked:typeof prefs[k]==='number'?Number($(k).value):$(k).value;
    if(Object.hasOwn(appearance,k)){setAppearance(k,value);return}
    prefs[k]=value;
    const stored=save();configure();
    if(stored&&['settings','alerts'].includes(showPage))notify('已保存到本机','ok');
    if(k==='locate'){exit=null;geoPending=prefs.locate;resolve()}
    if(k==='backgroundMemory')sendMemoryPreference();
    if(['interval','locate','autoMeasure'].includes(k))post(controls('settings'));
    if(k==='interval')nextCheck=Date.now()+prefs.interval*1000;
    if(k==='failThreshold')checks.backup();
  };
  $('overview').onclick=()=>{if(!prism&&mainPage==='overview'&&!map.isEditing)map.planet.home();else navigate('overview')};
  $('atlasNav').onclick=$('openAtlas').onclick=()=>navigate('atlas');
  $('analyticsNav').onclick=$('todayTraffic').onclick=()=>navigate('analytics');
  $('settingsData').onclick=()=>{
    navigate('analytics');
    analytics.storage?.scrollIntoView({block:'nearest'});
  };
  $('openFull').onclick=()=>post({type:'window',action:'fullscreen'});
  $('openCompare').onclick=()=>openProfile();
  $('compareChoice').onclick=()=>openProfile(selected);
  for(const id of ['launchObserver','idleObserver','emptyObserver'])$(id).onclick=openObserver;
  if($('launchStars'))$('launchStars').onclick=rehearseStars;
  $('openCommands').onclick=$('hostShortcuts').onclick=openCommands;
  $('openInsights').onclick=$('hostInsights').onclick=$('pickSample').onclick=openInsights;
  $('hostMap').onclick=()=>navigate('atlas');
  $('launchPath').onclick=()=>sampleRoute(sampleRoutes[0]);
  $('launchLink').onclick=openPractice;
  $('endSample').onclick=endSample;
  $('prevSample').onclick=()=>stepSample(-1);
  $('nextSample').onclick=()=>stepSample(1);
  $('samplePath').addEventListener('keydown',e=>{
    if(e.isComposing||e.defaultPrevented||e.altKey||e.metaKey||e.ctrlKey||e.shiftKey)return;
    if($('sampleStops').contains(e.target)&&['Home','End'].includes(e.key)){
      e.preventDefault();sampleStops[e.key==='Home'?0:sampleStops.length-1].click();return;
    }
    if(e.key==='ArrowLeft'||e.key==='ArrowRight'){
      e.preventDefault();if(!e.repeat)stepSample(e.key==='ArrowLeft'?-1:1);
    }
  });
  $('toggleSurface').onclick=()=>pickSurface(prefs.terrain?'night':'day');
  $('nodesSaved').onclick=()=>{onlySaved=!onlySaved;nodeError=null;$('nodeList').scrollTop=0;renderList(true);OrbitMotion.star($('nodesSaved').firstElementChild,onlySaved)};
  $('nodeTabs').onwheel=e=>{
    const tabs=$('nodeTabs');
    if(tabs.scrollWidth>tabs.clientWidth&&e.deltaY){e.preventDefault();tabs.scrollLeft+=e.deltaY}
  };
  $('span').addEventListener('change',graphStats);
  $('cancelChoice').onclick=()=>{
    if(!selected||selecting)return;
    const b=$('nodeList').querySelector('.node-row[aria-pressed=true]');
    selected='';nodeError=null;link.clear();renderList(false);
    const target=b?.isConnected&&!b.disabled?b:$('nodeQuery');
    target.focus({preventScroll:true});target.scrollIntoView({block:'nearest'});
    link.clear();link.paint();
    OrbitMotion.star(b?.querySelector('.radio'),false);OrbitMotion.change($('nodeDiff'));
  };
  $('pickNode').onclick=$('nodesNav').onclick=()=>openNodes();
  $('logNav').onclick=()=>show('log');
  $('channelDetail').onclick=()=>client.idle?navigate('profiles'):show('network');
  $('options').onclick=()=>show('settings');
  $('keyboardGuide').onclick=()=>show('keys');
  $('editLocation').onclick=()=>{dismiss();map.open()};
  $('dismiss').onclick=()=>dismiss();
  $('drawerBack').onclick=drawerBack;
  $('drawer').addEventListener('keydown',e=>{
    if(e.isComposing||e.keyCode===229||e.defaultPrevented||e.metaKey||e.ctrlKey||e.shiftKey)return;
    if(e.altKey&&e.key==='ArrowLeft'&&returnTo){
      e.preventDefault();if(!e.repeat)drawerBack();
    }else if(e.key==='Escape'&&e.repeat)e.preventDefault();
  });
  $('drawer').addEventListener('cancel',e=>{e.preventDefault();drawerBack()});
  $('drawer').addEventListener('click',e=>{if(e.target===$('drawer')&&e.clientX<$('drawer').getBoundingClientRect().left)dismiss()});
  $('refresh').onclick=refresh;
  $('retryNetwork').onclick=()=>{dismiss();refresh()};
  all('.measure').forEach(b=>b.onclick=measure);
  all('[data-win]').forEach(b=>{b.onclick=()=>post({type:'window',action:b.dataset.win})});
  document.addEventListener('keydown',e=>{
    if(e.isComposing||e.keyCode===229||e.defaultPrevented||document.querySelector('dialog[open]:not(#drawer)')||client.dialog.open||client.connections.dialog?.open||observer.isOpen||commands.isOpen||insights.isOpen||client.policies.dialog.open)return;
    if(e.ctrlKey&&!e.altKey&&!e.shiftKey&&e.code==='KeyK'){
      e.preventDefault();if(!e.repeat)openCommands();return;
    }
    if(e.key==='F11'){
      e.preventDefault();if(!e.repeat)post({type:'window',action:'fullscreenKey'});return;
    }
    if($('confirmAction').open||analytics.dialog.open||comparison.isOpen)return;
    if(feedback.shortcut(e))return;
    if(!e.altKey&&!e.metaKey&&((e.ctrlKey&&!e.shiftKey&&e.code==='Slash')||
       (!e.ctrlKey&&e.key==='?'&&!e.target.isContentEditable&&!e.target.closest('input,textarea,select')))){
      if(!shellHidden&&!mini.active&&!atlas.full&&!map.isEditing&&!selecting&&
        (!showPage||showPage==='keys'||['settings','nodes'].includes(showPage))){
        e.preventDefault();if(!e.repeat){if(showPage==='keys')drawerBack();else show('keys')}
      }
      return;
    }
    if(e.ctrlKey&&!e.altKey&&!e.metaKey&&!e.shiftKey&&e.code==='Comma'){
      e.preventDefault();
      if(!e.repeat&&!shellHidden&&!mini.active&&!atlas.full&&!map.isEditing&&!selecting&&!$('drawer').open)show('settings');
      return;
    }
    if((e.ctrlKey&&!e.altKey&&!e.shiftKey&&e.code==='KeyM')||(e.key==='Escape'&&mini.active)){
      e.preventDefault();if(!e.repeat)post({type:'window',action:e.key==='Escape'?'compact':'compactKey'});return;
    }
    if(e.key==='Escape'&&!$('drawer').open){
      if(map.isEditing){e.preventDefault();if(map.planet.aim)map.setAim(false);else map.close(false)}
      else if(atlas.full){e.preventDefault();post({type:'window',action:'exitFullscreen'})}
      else if(sample){e.preventDefault();if(!e.repeat)endSample()}
      else if(mainPage!=='overview'){e.preventDefault();navigate('overview')}
    }
    if(e.key==='F5'&&(practice||parallel())){e.preventDefault();return}
    if(e.key==='F5'){e.preventDefault();if(mainPage==='profiles')client.send('state');else if(mainPage!=='connections')refresh()}
  });
  matchMedia('(prefers-reduced-motion: reduce)').addEventListener('change',configure);
  buildRegions();configure();updateClock();syncClock();record('星轨已启动');
  if(window.OrbitPrism){
    try{
      prism=window.OrbitPrism.mount({client,map,chart,mini,prefs,notify,post,navigate,show,openCommands,openObserver,
        pauseRender,nice,host:!!host,format:value=>TrafficChart.format(value),
        read:()=>({mainPage,snapshot,serial:snapshotSerial,exit,route,shellHidden,prefs,measuring,mini:mini.active,
          trendRevision:identityRevision,
          trendRead:(name,hours)=>keysReady&&client?.state?.qualityScoped===true&&!client.private&&
            !client.state.private&&[1,6,24].includes(hours)?{metrics:timeline.assess([name],hours,true,'timeline').get(name),
            limited:timeline.coverageLimit,retention:timeline.retention,identityRevision}:null,
          qualityRead:names=>keysReady?timeline.assess(names,24,true,false):null,
          editing:map.isEditing,practice:!!practice,sample:!!sample,observer:observer.isOpen,link:!!link.open,
          reduced:!!OrbitMotion.reduced,showPage,overlay:comparison.isOpen||insights.isOpen||commands.isOpen})});
      prism.sync();
    }catch(error){
      console.error('星轨主界面初始化失败',error);prism=null;
      document.body.classList.remove('prism-ready');$('o5prism').hidden=true;pauseRender();
      notify('澄境暂时无法显示，可继续在专业视图操作。','warn');
    }
  }
  if(host){
    host.addEventListener('message',e=>receive(e.data));
    post(controls('ready'));
    sendMemoryPreference();
  }else{
    snapshot.Error='请使用星轨 6 程序打开';checks.snapshotChanged(snapshot,route,gen);renderHero();setMeasuring(false);
    $('pickNode').disabled=true;$('refresh').disabled=true;
  }
})();

