'use strict';
const LocationUI = (() => {
  const id=name=>document.getElementById(name);
  const {normal,clean,same}=OrbitPlaces;
  const searchIndex=OrbitPlaces.index(OrbitCities);
  const city=p=>({name:p[0],lat:p[1],lon:p[2]});
  const example=()=>({...city(OrbitCities[0]),example:true});
  const formatPoint=point=>Math.abs(point.lat).toFixed(3)+'°'+(point.lat<0?'S':'N')+'  '+Math.abs(point.lon).toFixed(3)+'°'+(point.lon<0?'W':'E');
  const key='orbit.origin.v1',placesKey='orbit.places.v1';
  const writeOrigin=value=>value===null?localStorage.removeItem(key):localStorage.setItem(key,value);
  const sameDraft=(a,b)=>same(a,b)&&a.name===b.name&&!!a.example===!!b.example;
  const openerIds=['','atlasOrigin','changeOrigin','pickOrigin','launchOrigin','expandMap','earth'];
  const copyPoint=p=>({name:p.name,lat:p.lat,lon:p.lon,example:!!p.example});
  const isPoint=p=>Geo.valid(p)&&typeof p.name==='string'&&p.name.length>0&&p.name.length<=64&&
    !/[\r\n]/.test(p.name)&&(p.example===undefined||typeof p.example==='boolean');
  const isStack=a=>Array.isArray(a)&&a.length<=32&&a.every(isPoint);
  const fieldText=s=>typeof s==='string'&&s.length<=64&&!/[\r\n]/.test(s);
  const numberText=(s,n)=>fieldText(s)&&/^-?(?:\d+|\d*\.\d+)(?:e[+-]?\d+)?$/i.test(s)&&Math.abs(+s-n)<=.00000501;
  const setText=(name,value)=>{const el=id(name);if(el.textContent!==value)el.textContent=value};
  function savedPlaces(){
    try{
      const raw=JSON.parse(localStorage.getItem(placesKey));
      if(Array.isArray(raw))return raw.filter(p=>Geo.valid(p)&&typeof p.name==='string'&&clean(p.name))
        .map(p=>({lat:p.lat,lon:p.lon,name:clean(p.name)}));
    }catch{}
    return [];
  }
  const load=()=>{
    try{
      const p=JSON.parse(localStorage.getItem(key));
      if(Geo.valid(p))return {name:clean(p.name)||'我的起点',lat:p.lat,lon:p.lon};
    }catch{}
    return example();
  };
  const regional=OrbitRegions;
  function geoPoint(result){
    if(!result?.Valid)return null;
    const coord={lat:result.Lat,lon:result.Lon};
    if(!Geo.valid(coord))return null;
    const mapped=OrbitPlaces.find(searchIndex,result.City).find(c=>
      (normal(c[3])===normal(result.City)||normal(c[0])===normal(result.City)||
        (c[4]||'').split(' ').some(a=>a.length>=4&&normal(a)===normal(result.City)))&&Geo.distance(city(c),coord)<220);
    let name=mapped?.[0]||clean(result.City)||regional[result.Country]?.[0]||result.Country;
    return {...coord,name,estimated:false,source:result.City?'出口城市估计':'出口位置估计'};
  }
  function fallback(code){
    return regional[code]?{...city(regional[code]),estimated:true,source:'地区示意'}:null;
  }
  class LocationPanel{
    static suggestions(query,limit=8){return OrbitPlaces.find(searchIndex,query,limit)}
    constructor(notify){
      this.notify=notify;
      this.places=savedPlaces();this.history=[];this.redoStack=[];this.menuMode='';this.menuIndex=-1;
      this.origin=load();this.edit=null;this.target=null;this.isEditing=false;this.dirty=false;
      this.planet=new OrbitEarth(id('earth'),{
        onPick:p=>this.pick(p),
        onAim:p=>this.centerLabel(p),
        onCenterPick:()=>this.takeCenter(),
        onMoveOrigin:(p,first)=>this.pick(p,!first,true),
        onMiss:()=>this.notify('请点击地球表面，或拖动地球调整视角'),
        onTown:p=>this.editPoint(p),
        onHover:p=>{if(this.isEditing)id('cursorPosition').textContent=p&&!this.planet.aim?((p.name?p.name+' · ':'')+formatPoint(p)):this.hint()},
        onFallback:()=>{id('globeMode').disabled=true;this.plane(true);this.notify('三维加速不可用，已使用可选点的平面地图')}
      });
      this.register();
      this.refresh(true);
    }
    get start(){return this.isEditing?this.edit:this.origin}
    get originStored(){return sameDraft(this.origin,load())}
    // A draft can only cross the trusted window bridge. The same validator
    // runs before releasing the document and before touching a fresh form.
    static readDraft(body){
      if(typeof body!=='string'||body.length>12288)return null;
      let d;
      try{d=JSON.parse(body)}catch{return null}
      return d?.v===1&&isPoint(d.edit)&&isStack(d.history)&&isStack(d.redo)&&
        d.history.length+d.redo.length<=32&&fieldText(d.name)&&fieldText(d.query)&&
        numberText(d.lat,d.edit.lat)&&numberText(d.lon,d.edit.lon)&&openerIds.includes(d.opener)&&
        ['','pointName','city','earth'].includes(d.focus)&&
        Number.isInteger(d.start)&&Number.isInteger(d.end)&&d.start>=0&&d.end>=d.start&&d.end<=64&&
        ['none','forward','backward'].includes(d.direction)&&
        ['scroll','results'].every(k=>Number.isFinite(d[k])&&d[k]>=0&&d[k]<1e7)&&
        ['recorded','cityMenu','previousFlat','aim','cities','atlas','lines','plane','directory']
          .every(k=>typeof d[k]==='boolean')&&(!d.cityMenu||!!d.query.trim())&&
        (d.wasOpen===undefined||typeof d.wasOpen==='boolean')&&OrbitEarth.validEditorLens(d.lens)?d:null;
    }
    sleepDraft(atlas){
      const p=this.planet,a=document.activeElement;
      // Number inputs can display a half-typed decimal which .value cannot
      // represent. An active IME and a selected suggestion also stay intact in
      // the existing document rather than committing or guessing their text.
      if(!this.isEditing||this.composing||!p.lowMemory||!p.paused||!this.originStored||
        id('saveOrigin').disabled||this.menuMode==='places'||this.menuIndex!==-1||
        ['lat','lon'].some(k=>id(k)===a||!id(k).validity.valid))return '';
      const focus=['city','pointName','earth'].includes(a?.id)?a.id:'';
      const input=focus==='city'||focus==='pointName'?a:null;
      const body=JSON.stringify({
        v:1,edit:copyPoint(this.edit),history:this.history.map(copyPoint),redo:this.redoStack.map(copyPoint),
        name:id('pointName').value,lat:id('lat').value,lon:id('lon').value,query:id('city').value,
        focus,start:input?.selectionStart??0,end:input?.selectionEnd??0,direction:input?.selectionDirection||'none',
        recorded:focus==='pointName'&&!!this.recorded,cityMenu:this.menuMode==='city',
        scroll:id('mapEditor').querySelector('.origin-panel').scrollTop,results:id('cityList').scrollTop,
        opener:this.opener?.id||'',previousFlat:this.previousFlat,aim:p.aim,cities:p.showPlaces,lens:p.editorLens(),
        atlas:atlas.open,lines:atlas.lines,plane:atlas.plane,directory:atlas.directory,wasOpen:atlas.wasOpen
      });
      return LocationPanel.readDraft(body)?body:'';
    }
    resumeDraft(d){
      this.open();
      this.previousFlat=d.previousFlat;this.opener=d.opener?id(d.opener):null;
      this.edit=d.edit;this.history=d.history;this.redoStack=d.redo;
      this.fields();this.plane(d.lens.flat);this.refresh(true);
      const p=this.planet;
      p.showPlaces=d.cities;id('showCities').setAttribute('aria-pressed',String(d.cities));
      if(d.aim)this.setAim(true);
      p.resumeEditorLens(d.lens);
      if(d.aim)this.centerLabel(p.aimPoint());
      // Preserve exactly what was typed, including leading spaces and trailing
      // zeroes. No save, history entry, click, or subscription action runs here.
      id('pointName').value=d.name;id('lat').value=d.lat;id('lon').value=d.lon;
      id('city').value=d.query;id('clearCity').hidden=!d.query;
      if(d.focus)id(d.focus).focus({preventScroll:true});
      if(d.cityMenu){this.lookup();id('cityList').scrollTop=d.results}
      if(['city','pointName'].includes(d.focus))id(d.focus).setSelectionRange(d.start,d.end,d.direction);
      this.recorded=d.recorded;
      id('mapEditor').querySelector('.origin-panel').scrollTop=d.scroll;
      this.placeButtons();p.overlay();
    }
    feedback(message,tone,action){
      this.dismissFeedback=this.notify(message,tone,action);
    }
    clearFeedback(){
      this.dismissFeedback?.();this.dismissFeedback=null;
    }
    resolve(result,code,title,locating,travel=false){
      const t=geoPoint(result)||fallback(code);
      const changed=this.target?.lat!==t?.lat||this.target?.lon!==t?.lon;
      this.target=t;this.title=title;this.locating=locating;
      this.refresh(changed&&!this.isEditing,travel);
    }
    hint(){return this.planet.aim?'拖动对准 · 回车取点':this.planet.flat?'拖动绿点选址 · 拖动地图平移':'拖动绿点选址 · 滚轮缩放地球'}
    centerLabel(p){
      const coord=v=>Math.abs(v).toFixed(5)+'°';
      id('takeCenter').disabled=!p;
      id('centerPoint').textContent=p?coord(p.lat)+(p.lat<0?'S':'N')+'  '+coord(p.lon)+(p.lon<0?'W':'E'):'请把地球移到准星下方';
    }
    setAim(on){
      const p=this.planet;
      p.stopFlight();p.aim=on;
      id('mapSpace').classList.toggle('aim',on);
      id('aimToggle').setAttribute('aria-pressed',String(on));
      id('saveOrigin').textContent=on?'选取中心':'设为起点';
      id('centerPoint').hidden=id('takeCenter').hidden=!on;
      id('cursorPosition').textContent=this.hint();
      if(on){
        this.clearFeedback();this.clearSearch();
        const point=p.aimPoint();
        if(!point)p.aimAt(this.edit);
        this.centerLabel(point);
        id('earth').focus({preventScroll:true});
      }
      this.previewState();p.overlay();
    }
    takeCenter(){
      if(!this.isEditing||!this.planet.aim)return;
      this.planet.stopFlight();
      const point=this.planet.aimPoint();
      if(!point){this.centerLabel(null);return}
      const city=this.planet.nearest(point,.002);
      this.setAim(false);
      if(!same(this.edit,point)||this.edit.example||id('saveOrigin').disabled){
        if(city&&same(city,point))this.editPoint(city);
        else this.pick(point);
      }
      id('earth').focus({preventScroll:true});
      this.feedback('已选中地图中心，点击「设为起点」保存','ok');
    }
    refresh(reset=false,travel=false){
      const t=this.target,p=this.start;
      const source=t?.estimated?(this.locating?'定位中 · 地区示意':t.source):t?.source||'无单一出口';
      const km=t?Geo.distance(p,t):0;
      const distance=t?(km<1?'< 1 km':Math.round(km).toLocaleString('zh-CN')+' km'):'—';
      id('fromPlace').textContent=this.origin.name+(this.origin.example?' · 示例':'');
      id('changeOrigin').title='选择起点  '+formatPoint(this.origin);
      id('toPlace').textContent=t?(t.estimated?t.name+' · 示意':'约在'+t.name):'无固定终点';
      id('toPlace').title=t?source+'  '+formatPoint(t):'当前线路没有唯一可定位的代理出口';
      id('geoType').textContent=source;
      id('distance').textContent=distance;
      id('editDistance').textContent=t?'球面距离  '+distance:'暂无航线';
      id('destName').textContent=t?.name||'暂无固定终点';
      id('destNode').textContent=this.title||'';
      id('destSource').textContent=t?source+'  ·  '+formatPoint(t):'当前没有可确定的单一出口。仍可保存起点。';
      this.planet.setRoute(p,t,reset,travel);
    }
    fields(){
      const p=this.edit;
      id('lat').value=Number(p.lat.toFixed(5));
      id('lon').value=Number(p.lon.toFixed(5));
      id('pointName').value=p.name;
      this.validateCoordinates(p);
      this.placeButtons();
    }
    validateCoordinates({lat,lon}){
      const a=Number.isFinite(lat)&&Math.abs(lat)<=90,b=Number.isFinite(lon)&&Math.abs(lon)<=180;
      id('lat').setAttribute('aria-invalid',String(!a));
      id('lon').setAttribute('aria-invalid',String(!b));
      const warning=id('coordWarning');
      if(!a||!b)setText('coordWarning',!a&&!b?'纬度范围为 ±90°，经度范围为 ±180°。':
        !a?'请输入 −90° 到 90° 之间的纬度。':'请输入 −180° 到 180° 之间的经度。');
      warning.hidden=a&&b;id('saveOrigin').disabled=!warning.hidden;
      return a&&b;
    }
    previewState(){
      if(!this.isEditing)return;
      const invalid=id('saveOrigin').disabled;
      this.dirty=invalid||!sameDraft(this.edit,this.origin);
      const state=this.planet.aim?'aim':invalid?'invalid':this.dirty?'draft':this.origin.example?'example':'current';
      const badge=id('originState');
      if(badge.dataset.state!==state){
        badge.dataset.state=state;
        setText('originState',({aim:'取点中',invalid:'检查坐标',draft:'待确认',example:'示例起点',current:'当前起点'})[state]);
        setText('originHelp',state==='aim'?'拖动地图对准中心，Shift 加方向键可微调。按回车预览，再确认保存。':
          state==='invalid'?'地图显示上次有效位置。修正坐标或点「撤销」后即可保存。':
          state==='draft'?'点击「设为起点」保存。取消将保留原起点，单独收藏的地点仍会保留。':
          '点击地图或拖动绿点预览起点。起点和收藏只保存在本机，连线表示两地间的球面距离。');
      }
      for(const [index,button] of [...id('preset').children].entries()){
        const selected=String(!invalid&&same(this.edit,city(OrbitCities[index])));
        if(button.getAttribute('aria-pressed')!==selected)button.setAttribute('aria-pressed',selected);
      }
    }
    placeButtons(){
      const p=this.edit,existing=this.places.find(place=>same(place,p));
      const used=!!existing&&existing.name===p.name&&!id('saveOrigin').disabled;
      const b=id('savePlace');b.disabled=id('saveOrigin').disabled;
      b.setAttribute('aria-pressed',String(used));
      b.querySelector('span').textContent=used?'已收藏':existing&&!b.disabled?'更新名称':'收藏';
      b.title=used?'从常用起点中移除':existing?'更新常用起点的名称':'收藏到常用起点，仅保存在本机';
      id('savedPlaces').title='常用起点 · '+this.places.length+' 个';
      id('pointUndo').disabled=!this.history.length&&!id('saveOrigin').disabled;
      id('pointRedo').disabled=!this.redoStack.length||id('saveOrigin').disabled;
      id('frameOrigin').disabled=id('saveOrigin').disabled;
      this.previewState();
    }
    togglePlace(){
      if(!this.isEditing||id('saveOrigin').disabled||this.pendingSearch())return;
      const p={name:clean(this.edit.name)||'我的起点',lat:this.edit.lat,lon:this.edit.lon};
      const previous=this.places,list=previous.slice(),index=list.findIndex(place=>same(place,p));
      const exists=index!==-1,remove=exists&&list[index].name===p.name;
      if(exists)list.splice(index,1);
      if(!remove)list.unshift(p);
      if(!this.writePlaces(list))return;
      if(typeof OrbitMotion!=='undefined')OrbitMotion.star(id('savePlace').querySelector('svg'),!remove);
      this.notify((remove?'已移除收藏 · ':exists?'已更新收藏 · ':'已收藏 · ')+p.name,'ok',{
        label:'撤销',run:()=>{
          if(this.places===list&&this.writePlaces(previous))this.notify('已撤销收藏更改','ok');
        }
      });
    }
    writePlaces(list){
      try{
        if(list.length)localStorage.setItem(placesKey,JSON.stringify(list));
        else localStorage.removeItem(placesKey);
      }catch{this.notify('未能写入本机收藏，常用起点保持不变','error');return false}
      this.places=list;if(this.isEditing)this.placeButtons();
      return true;
    }
    remember(){
      if(!this.edit)return;
      this.redoStack=[];
      const last=this.history.at(-1);
      if(last&&sameDraft(this.edit,last))return;
      this.history.push({...this.edit});if(this.history.length>32)this.history.shift();
    }
    undo(){
      if(id('saveOrigin').disabled){this.fields();return}
      const previous=this.history.pop();
      if(previous){this.redoStack.push({...this.edit});this.editPoint(previous,true,true)}
    }
    redo(){
      if(!this.isEditing||id('saveOrigin').disabled)return;
      const next=this.redoStack.pop();
      if(next){this.history.push({...this.edit});this.editPoint(next,true,true)}
    }
    editPoint(point,center=false,skipHistory=false){
      if(this.planet.aim)this.setAim(false);
      if(!skipHistory&&!sameDraft(this.edit,point))this.remember();
      this.clearFeedback();this.clearSearch();
      this.edit={...point};
      if(center)this.planet.manual=true;
      this.fields();this.refresh();
      if(center)this.planet.framePoint(point);
    }
    pick(p,skipHistory=false,draggingPin=false){
      const point={lat:+p.lat.toFixed(5),lon:+p.lon.toFixed(5),name:'自选起点'};
      const named=draggingPin&&this.edit&&!this.edit.example&&!this.edit.name.endsWith('附近')&&
        !['自选起点','我的起点'].includes(this.edit.name)&&!OrbitCities.some(c=>c[0]===this.edit.name);
      const nearby=named?null:this.planet.nearest(point,18);
      if(named)point.name=this.edit.name;
      else if(nearby)point.name=nearby.name+'附近';
      if(!this.isEditing)this.open(point);
      else {
        // Keep the map under the pointer until the user asks to reframe the route.
        this.planet.manual=true;this.editPoint(point,false,skipHistory);
      }
    }
    open(point=null){
      if(this.isEditing)return;
      this.clearFeedback();
      this.opener=document.activeElement?.closest('#atlasOrigin,#changeOrigin,#pickOrigin,#launchOrigin,#expandMap,#earth');
      this.beforeEdit?.();
      this.previousFlat=this.planet.flat;
      this.isEditing=true;
      this.edit={...(point||this.origin)};
      this.history=point?[{...this.origin}]:[];
      const panel=id('mapEditor');panel.hidden=false;
      this.redoStack=[];panel.querySelector('.origin-panel').scrollTop=0;
      this.clearSearch();
      id('mapSpace').prepend(id('earth'));
      id('overviewBody').inert=true;id('bottom').inert=true;
      id('atlasPage').inert=true;
      this.fields();
      this.plane(false);
      this.refresh(true);
      if(point)this.planet.framePoint(point);
      id('city').focus({preventScroll:true});
    }
    originOptions(query=''){
      const q=String(query).trim().slice(0,64),term=normal(q);
      const coord=q?OrbitPlaces.parse(q):null;
      if(coord)return [coord];
      const places=this.places.filter(p=>!term||normal(p.name).includes(term)).slice(0,12);
      const featured=['青岛','北京','上海','深圳','成都','广州','杭州','武汉','西安','长沙','南京','大连'];
      const cities=(q?OrbitPlaces.find(searchIndex,q,16):featured.map(name=>OrbitCities.find(p=>p[0]===name)).filter(Boolean)).map(city);
      return [...places,...cities.filter(p=>!places.some(f=>same(f,p)))].slice(0,24);
    }
    chooseOrigin(point){
      if(this.isEditing||!isPoint(point))return false;
      this.clearFeedback();
      const next={lat:point.lat,lon:point.lon,name:clean(point.name)||'我的起点'};
      if(!this.commitOrigin(next,document.activeElement))return false;
      this.refresh(true);this.planet.confirmOrigin?.();this.afterEdit?.();return true;
    }
    saveOrigin(){
      const p=this.edit;
      const next=p.example?example():{lat:p.lat,lon:p.lon,name:clean(id('pointName').value)||'我的起点'};
      return this.commitOrigin(next,this.opener);
    }
    commitOrigin(next,opener){
      const previous=this.origin;
      if(sameDraft(previous,next))return false;
      const value=next.example?null:JSON.stringify(next);
      // Preserve the exact stored value, even if the previous edit only lived in memory.
      let before,stored=false;
      try{
        before=localStorage.getItem(key);
        writeOrigin(value);stored=true;
      }catch{}
      this.origin=next;
      const message=next.example?'已恢复上海示例起点':'已保存起点 · '+next.name;
      this.feedback(stored?message:'无法写入本机存储，本次运行仍可使用此起点',stored?'ok':'warn',{
        label:'撤销',shortcut:true,focus:opener,run:()=>{
          if(this.isEditing||this.origin!==next)return;
          if(stored){
            try{
              if(localStorage.getItem(key)!==value){
                this.feedback('本机起点已更改，未撤销','warn');return;
              }
              writeOrigin(before);
            }catch{this.feedback('无法写入本机存储，起点保持不变','error');return}
          }
          this.origin=previous;
          this.refresh();this.planet.confirmOrigin?.();this.afterEdit?.();
          this.feedback(previous.example?'已恢复上海示例起点':'已恢复起点 · '+previous.name,'ok');
        }
      });
      return true;
    }
    close(save){
      if(!this.isEditing)return;
      this.clearFeedback();
      if(save&&(id('saveOrigin').disabled||this.pendingSearch()))return;
      const changed=save&&this.saveOrigin();
      if(!save&&this.dirty)this.feedback('已取消，起点仍为'+this.origin.name+(this.origin.example?' · 示例':''));
      if(this.planet.aim)this.setAim(false);
      this.edit=null;this.isEditing=false;this.dirty=false;this.redoStack=[];
      this.clearSearch();this.history=[];
      id(this.planet.atlas?'atlasPage':'sky').prepend(id('earth'));
      id('mapEditor').hidden=true;
      id('overviewBody').inert=false;id('bottom').inert=false;
      id('atlasPage').inert=false;
      this.planet.mode(false,this.planet.atlas&&this.previousFlat);this.refresh(true);
      if(changed)this.planet.confirmOrigin?.();
      id('earth').classList.remove('at-city','at-origin');
      const opener=[this.opener,id(this.planet.atlas?'atlasOrigin':'pickOrigin'),id('launchOrigin'),id('earth')]
        .find(el=>el?.isConnected&&!el.disabled&&el.getClientRects().length);
      opener?.focus({preventScroll:true});this.opener=null;
      this.afterEdit?.();
    }
    plane(flat){
      const f=flat||this.planet.failed;
      this.planet.mode(this.isEditing,f);
      id('northUp').hidden=f;
      id('globeMode').setAttribute('aria-pressed',String(!f));id('flatMode').setAttribute('aria-pressed',String(f));
      id('cursorPosition').textContent=this.hint();
    }
    hideMenu(){
      if(!this.menuMode)return;
      this.menuMode='';this.menuIndex=-1;id('cityResults').hidden=true;
      id('city').removeAttribute('aria-activedescendant');
      id('cityList').replaceChildren();
      id('savedPlaces').setAttribute('aria-expanded','false');id('city').setAttribute('aria-expanded','false');
    }
    clearSearch(){
      this.hideMenu();
      id('city').value='';id('clearCity').hidden=true;
    }
    pendingSearch(){
      // A search is still a query. Never save a previous draft by accident.
      if(!id('city').value.trim())return false;
      id('city').focus();this.lookup();
      this.feedback('请先选中搜索结果，或清空搜索后继续','warn');
      return true;
    }
    activateResult(index){
      const results=id('cityList').children,next=results[index];
      if(!next)return;
      results[this.menuIndex]?.setAttribute('aria-selected','false');
      this.menuIndex=index;next.setAttribute('aria-selected','true');
      if(this.menuMode==='places')next.focus({preventScroll:true});
      else id('city').setAttribute('aria-activedescendant',next.id);
      next.scrollIntoView({block:'nearest',inline:'nearest',behavior:'instant'});
    }
    lookup(placesOnly=false){
      this.clearFeedback();
      const q=id('city').value.trim(),menu=id('cityList');
      id('clearCity').hidden=!id('city').value;
      if(!q&&!placesOnly){this.hideMenu();return}
      const coord=placesOnly?null:OrbitPlaces.parse(q),term=normal(q);
      this.menuMode=placesOnly?'places':'city';this.menuIndex=-1;
      id('city').removeAttribute('aria-activedescendant');
      id('cityResults').hidden=false;menu.replaceChildren();
      id('savedPlaces').setAttribute('aria-expanded',String(placesOnly));id('city').setAttribute('aria-expanded',String(!placesOnly));
      const add=(point,detail,cls)=>{
        const b=document.createElement('button'),s=document.createElement('span'),name=document.createElement('strong');
        b.className=cls;b.title=point.name+' · '+formatPoint(point);
        b.id='cityChoice'+menu.childElementCount;b.tabIndex=-1;
        b.setAttribute('role','option');b.setAttribute('aria-selected','false');
        name.textContent=point.name;s.textContent=detail;b.append(name,s);
        b.onclick=()=>{
          this.editPoint(point,true);
          id('city').focus({preventScroll:true});
        };
        menu.append(b);
      };
      if(coord)add(coord,formatPoint(coord),'coordinates');
      const saved=this.places.filter(p=>placesOnly||(!coord&&term&&normal(p.name).includes(term)));
      for(const p of saved)add(p,formatPoint(p),'saved');
      if(!placesOnly&&!coord){
        for(const c of OrbitPlaces.find(searchIndex,q)){
          const p=city(c);
          if(!saved.some(place=>same(place,p)&&place.name===p.name))add(p,c[3],'city-match');
        }
      }
      const count=menu.childElementCount,summary=id('citySummary');
      menu.hidden=!count;id('cityGuide').hidden=!count;
      summary.textContent=count?(placesOnly?'常用起点':coord?'坐标':'搜索结果')+' · '+count:
        placesOnly?'还没有常用起点。选好位置后，点击起点旁的「收藏」。':
        /\d/.test(q)?'请按「纬度, 经度」输入，例如 31.23, 121.47。':'没有匹配的城市，可直接点击地图选点。';
      menu.scrollTop=0;
    }
    choose(c){
      this.editPoint(city(c),true);
    }
    registerSearch(){
      const input=id('city'),saved=id('savedPlaces'),menu=id('cityResults'),wrap=input.closest('.search-wrap');
      const clear=document.createElement('button');
      clear.id='clearCity';clear.type='button';clear.title='清空搜索';
      clear.setAttribute('aria-label',clear.title);clear.hidden=true;
      clear.append(id('cancelMap').querySelector('svg').cloneNode(true));
      clear.onclick=()=>{this.clearFeedback();this.clearSearch();input.focus({preventScroll:true})};
      wrap.append(clear);
      const head=document.createElement('div'),summary=document.createElement('span'),guide=document.createElement('span'),list=document.createElement('div');
      head.className='city-heading';summary.id='citySummary';summary.setAttribute('role','status');
      guide.id='cityGuide';guide.textContent='↑↓ 浏览　Enter 预览';
      head.append(summary,guide);
      list.id='cityList';list.setAttribute('role','listbox');list.setAttribute('aria-label','地点列表');
      menu.append(head,list);
      input.setAttribute('role','combobox');input.setAttribute('aria-autocomplete','list');
      for(const el of [input,saved]){
        el.setAttribute('aria-haspopup','listbox');el.setAttribute('aria-controls',list.id);
      }
      input.addEventListener('compositionstart',()=>this.hideMenu());
      input.addEventListener('compositionend',()=>{if(this.isEditing&&document.activeElement===input)this.lookup()});
      input.addEventListener('input',e=>{if(!e.isComposing)this.lookup()});
      input.addEventListener('click',()=>this.lookup());
      saved.onclick=()=>this.menuMode==='places'?this.hideMenu():this.lookup(true);
      wrap.addEventListener('keydown',e=>{
        if(e.isComposing||e.keyCode===229||!this.isEditing||e.defaultPrevented)return;
        if(e.key==='Tab'){this.hideMenu();return}
        if(e.key==='Escape'&&this.menuMode){
          e.preventDefault();e.stopPropagation();
          const trigger=this.menuMode==='places'?saved:input;
          this.hideMenu();trigger.focus({preventScroll:true});return;
        }
        if(e.ctrlKey||e.metaKey||e.altKey||e.shiftKey||e.target===clear)return;
        const arrow=e.key==='ArrowDown'||e.key==='ArrowUp';
        if(arrow&&!this.menuMode)this.lookup(e.target===saved);
        if(e.key==='Enter'&&e.target===input){
          e.preventDefault();
          if(!this.menuMode)this.lookup();
          if(!e.repeat&&this.menuMode==='city')list.children[Math.max(0,this.menuIndex)]?.click();
          return;
        }
        if(!this.menuMode||!list.childElementCount)return;
        const n=list.childElementCount,i=this.menuIndex;
        // Keep the caret in the search field while navigating suggestions.
        if(arrow){
          e.preventDefault();
          this.activateResult(e.key==='ArrowDown'?(i+1)%n:i<=0?n-1:i-1);
        }else if(i!==-1&&(e.key==='Home'||e.key==='End')){
          e.preventDefault();this.activateResult(e.key==='Home'?0:n-1);
        }
      });
      document.addEventListener('pointerdown',e=>{if(!wrap.contains(e.target))this.hideMenu()});
      document.addEventListener('focusin',e=>{if(!wrap.contains(e.target))this.hideMenu()});
    }
    register(){
      const state=document.createElement('span');state.id='originState';state.setAttribute('role','status');
      id('cancelMap').before(state);id('cancelMap').title='取消选择  Esc';
      for(const axis of ['lat','lon'])id(axis).setAttribute('aria-errormessage','coordWarning');
      id('pointUndo').title='撤销上次选点  Ctrl+Z';
      id('pointRedo').title='恢复撤销的选点  Ctrl+Y';
      for(const action of ['changeOrigin','pickOrigin','expandMap'])id(action).onclick=()=>this.open();
      id('recenter').onclick=()=>this.planet.home();
      id('cancelMap').onclick=()=>this.close(false);
      id('saveOrigin').onclick=()=>this.planet.aim?this.takeCenter():this.close(true);
      id('savePlace').onclick=()=>this.togglePlace();
      id('pointUndo').onclick=()=>this.undo();
      id('pointRedo').onclick=()=>this.redo();
      id('aimToggle').onclick=()=>this.setAim(!this.planet.aim);
      id('takeCenter').onclick=()=>this.takeCenter();
      id('frameOrigin').onclick=()=>this.planet.framePoint(this.edit);
      id('mapEditor').addEventListener('keydown',e=>{
        if(e.isComposing||e.keyCode===229||e.metaKey||!this.isEditing||e.defaultPrevented||
          e.target.isContentEditable||e.target.closest('input,select,textarea'))return;
        if(e.ctrlKey&&!e.altKey&&(e.code==='KeyZ'||e.code==='KeyY')){
          e.preventDefault();e.stopPropagation();
          if(e.code==='KeyY'||e.shiftKey)this.redo();else this.undo();
        }
      });
      id('resetOrigin').onclick=()=>{this.editPoint(example());this.planet.home()};
      id('globeMode').onclick=()=>this.plane(false);
      id('flatMode').onclick=()=>this.plane(true);
      id('showCities').onclick=()=>{
        const show=!this.planet.showPlaces;this.planet.showPlaces=show;
        id('showCities').setAttribute('aria-pressed',String(show));
        this.planet.overlay();
      };
      id('zoomIn').onclick=()=>this.planet.zoom(1.35);
      id('zoomOut').onclick=()=>this.planet.zoom(1/1.35);
      id('routeView').onclick=()=>this.planet.home();
      id('northUp').onclick=()=>this.planet.northUp();
      this.registerSearch();
      for(const c of OrbitCities.slice(0,6)){
        const b=document.createElement('button');b.textContent=c[0];b.onclick=()=>this.choose(c);id('preset').append(b);
      }
      id('preset').addEventListener('keydown',e=>{
        if(e.altKey||e.ctrlKey||e.metaKey||e.shiftKey||!['ArrowRight','ArrowLeft','Home','End'].includes(e.key))return;
        const buttons=Array.from(id('preset').children),i=buttons.indexOf(e.target),n=buttons.length;
        if(i<0)return;
        e.preventDefault();
        buttons[e.key==='Home'?0:e.key==='End'?n-1:(i+(e.key==='ArrowRight'?1:-1)+n)%n].focus();
      });
      this.recorded=false;this.composing=false;
      id('mapEditor').addEventListener('compositionstart',()=>{this.composing=true},true);
      id('mapEditor').addEventListener('compositionend',()=>{this.composing=false},true);
      const markInput=()=>{
        if(this.planet.aim)this.setAim(false);
        this.clearFeedback();this.clearSearch();
        if(!this.recorded)this.remember();
        this.recorded=true;
      };
      for(const field of ['pointName','lat','lon']){
        id(field).onfocus=()=>{this.recorded=false};
        id(field).onblur=()=>{this.recorded=false};
      }
      id('pointName').oninput=()=>{
        markInput();
        this.edit.example=false;this.edit.name=clean(id('pointName').value)||'我的起点';
        this.placeButtons();this.refresh();
      };
      const adjust=()=>{
        this.clearFeedback();
        const p={lat:id('lat').valueAsNumber,lon:id('lon').valueAsNumber};
        const ok=this.validateCoordinates(p);
        if(ok){
          markInput();
          if(this.edit.example||this.edit.name.includes('附近')||OrbitCities.some(c=>c[0]===this.edit.name)){
            id('pointName').value='自选起点';
          }
          this.edit={...p,name:clean(id('pointName').value)||'我的起点'};
          this.planet.manual=true;this.refresh();this.planet.framePoint(p,false);
        }
        this.placeButtons();
      };
      id('lat').oninput=adjust;id('lon').oninput=adjust;
    }
  }
  return LocationPanel;
})();
