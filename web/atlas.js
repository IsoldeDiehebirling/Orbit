'use strict';
// The active path is drawn by OrbitEarth. All secondary arcs end at clearly
// marked regional reference points. They never indicate measured network hops.
class OrbitAtlas {
  constructor(map,{openNodes,post,pickSurface}){
    this.map=map;this.p=map.planet;this.groups=[];this.enabled=true;
    this.id=id=>document.getElementById(id);
    this.openNodes=openNodes;this.post=post;this.pickSurface=pickSurface;
    this.full=false;this.open=false;this.lines=true;this.plane=false;
    this.directory=innerWidth>=1080;
    this.staticCache='';this.highlight='';this.inspected=null;
    const $=this.id;
    this.p.onProject=pins=>this.project(pins);
    this.p.onDouble=()=>post({type:'window',action:'fullscreen'});
    $('atlasOrigin').onclick=()=>map.open();
    const focusPlace=point=>{
      if(!point)return;
      this.clearTip();
      if(this.plane||innerWidth<1080){this.directory=false;this.controls()}
      this.p.framePoint(point);
    };
    $('atlasFrom').onclick=()=>focusPlace(this.map.origin);
    $('atlasTo').onclick=()=>focusPlace(this.map.target);
    $('atlasList').onclick=()=>{
      this.clearTip();
      this.directory=!this.directory;this.controls();
      if(!this.p.manual&&!this.p.flat)this.p.home();
      this.p.overlay();
    };
    $('atlasList').setAttribute('aria-controls','atlasDirectory');
    $('atlasItems').addEventListener('keydown',e=>this.moveInDirectory(e));
    $('atlasCenter').onclick=()=>{this.clearTip();this.p.home()};
    $('atlasNorth').onclick=()=>this.p.northUp();
    $('atlasZoomIn').onclick=()=>this.p.zoom(1.35);
    $('atlasZoomOut').onclick=()=>this.p.zoom(1/1.35);
    $('atlasSphere').onclick=()=>this.projection(false);
    $('atlasPlane').onclick=()=>this.projection(true);
    $('atlasSurface').onchange=e=>pickSurface(e.target.value);
    $('atlasLines').onclick=()=>{this.lines=!this.lines;this.controls();this.p.overlay()};
    $('atlasNode').onclick=()=>this.openNodes(this.active||'all');
    $('atlasFull').onclick=()=>post({type:'window',action:this.full?'exitFullscreen':'fullscreen'});
    $('atlasPage').addEventListener('pointermove',()=>this.wake());
    $('atlasPage').addEventListener('focusin',()=>this.wake());
    document.addEventListener('keydown',()=>this.wake());
    $('earth').addEventListener('pointerdown',()=>this.clearTip());
    $('earth').addEventListener('wheel',()=>this.clearTip(),{passive:true});
    this.p.onUnavailable=()=>this.controls();
    this.controls();
  }
  controls(){
    const $=this.id,flat=this.p.flat||this.p.failed;
    $('atlasSphere').disabled=this.p.failed;
    $('atlasNorth').hidden=flat;
    $('atlasSphere').setAttribute('aria-pressed',String(!flat));
    $('atlasPlane').setAttribute('aria-pressed',String(flat));
    $('atlasList').setAttribute('aria-pressed',String(this.directory));
    $('atlasList').setAttribute('aria-expanded',String(this.directory));
    $('atlasLines').setAttribute('aria-pressed',String(this.lines));
    $('atlasDirectory').hidden=!this.directory;
    this.p.directory=this.directory;
    $('atlasFull').title=this.full?'退出全屏  Esc':'全屏  F11';
    $('atlasFull').setAttribute('aria-label',this.full?'退出全屏':'全屏');
    $('atlasFull').querySelector('use').setAttribute('href',this.full?'#ic-unscreen':'#ic-screen');
    $('atlasSurface').value=this.p.surface;
    for(const select of [$('atlasSurface'),$('surface')]){
      for(const option of select.options)option.disabled=this.p.failed&&!['night','day'].includes(option.value);
      if(this.p.failed)select.value=this.p.terrain?'day':'night';
    }
  }
  moveInDirectory(e){
    if(e.isComposing||e.altKey||e.ctrlKey||e.metaKey||e.shiftKey||
      !['ArrowUp','ArrowDown','ArrowLeft','ArrowRight','Home','End'].includes(e.key))return;
    const index=this.groups.findIndex(g=>g.row.contains(e.target));
    if(index<0)return;
    e.preventDefault();
    const last=this.groups.length-1;
    const next=e.key==='Home'?0:e.key==='End'?last:e.key==='ArrowUp'?Math.max(0,index-1):
      e.key==='ArrowDown'?Math.min(last,index+1):index;
    const peek=e.key==='ArrowRight'||(e.key!=='ArrowLeft'&&e.target===this.groups[index].peek);
    this.groups[next][peek?'peek':'locate'].focus();
  }
  wake(){
    const page=this.id('atlasPage');
    clearTimeout(this.sleepTimer);
    page.classList.remove('immersive');
    if(!this.full||!this.open)return;
    this.sleepTimer=setTimeout(()=>{
      if(!this.full||!this.open)return;
      if(this.map.isEditing||document.querySelector('dialog[open]')||page.querySelector('.atlas-ui:hover,.atlas-ui :focus-visible')){
        this.wake();return;
      }
      this.clearTip();page.classList.add('immersive');
    },4200);
  }
  setFull(on){
    this.full=on;document.body.classList.toggle('fullscreen',on);
    this.controls();this.wake();
  }
  visit(on){
    const $=this.id;this.clearTip();
    this.open=on;this.p.atlas=on;
    $(on?'atlasPage':'sky').prepend($('earth'));
    this.p.mode(false,on&&this.plane);
    this.p.home(false);this.controls();this.wake();
  }
  projection(flat){
    this.clearTip();
    if(flat&&!this.plane){this.wasOpen=this.directory;this.directory=false}
    if(!flat&&this.plane&&this.wasOpen!==undefined)this.directory=this.wasOpen;
    this.plane=flat;this.p.directory=this.directory;this.p.mode(false,flat);this.controls();
  }
  clearTip(source){
    const g=this.inspected;
    if(!g||source&&source!==g)return;
    this.id('atlasTip').hidden=true;this.tooltipSize=null;
    this.highlight='';this.inspected=null;
    g.hit.removeAttribute('aria-describedby');
    for(const el of [g.hit,g.shape,g.row])el.classList.remove('lit');
  }
  highlightRegion(g){
    if(this.inspected===g)return;
    this.clearTip();this.highlight=g.code;this.inspected=g;
    for(const el of [g.hit,g.shape,g.row])el.classList.add('lit');
  }
  placeTip({x,y}){
    const tip=this.id('atlasTip'),p=this.p,{w,h}=this.tooltipSize;
    // Reuse the label-collision rectangles, never read layout while rotating.
    const center=x-w/2,top=y-h-22,bottom=y+22;
    const candidates=[[center,top],[center,bottom],[x+12,top],[x+12,bottom],
      [x-w-12,top],[x-w-12,bottom],[center,top-38],[center,bottom+38]];
    const left=this.open?8:p.w*.38,low=this.open?68:8,high=p.h-h-(this.open?84:8);
    let best=Infinity;
    for(const [a,b] of candidates){
      const l=Geo.clamp(a,left,Math.max(left,p.w-w-8)),t=Geo.clamp(b,low,Math.max(low,high));
      let score=0;
      for(const [l0,t0,r0,b0] of this.occupied||[]){
        score+=Math.max(0,Math.min(l+w,r0+4)-Math.max(l,l0-4))*Math.max(0,Math.min(t+h,b0+4)-Math.max(t,t0-4));
      }
      if(score>=best)continue;
      best=score;tip.style.left=l+'px';tip.style.top=t+'px';
      if(!score)break;
    }
  }
  tip(g){
    if(this.map.isEditing)return;
    this.highlightRegion(g);
    const tip=this.id('atlasTip'),p=this.p;
    const add=(name,value)=>{const el=document.createElement(name);el.textContent=value;tip.append(el)};
    tip.replaceChildren();
    add('strong',g.name+' · '+g.total+' 个节点');
    add('span',g.active?'当前线路 · '+this.id('toPlace').textContent:'地区示意 · '+g.good+' 个测速成功');
    add('small',g.fastest?'最低 '+g.fastest+' ms  ·  点击查看节点':(g.timedOut?'近期均未测通':'暂无有效测速')+' · 点击查看');
    tip.hidden=false;g.hit.setAttribute('aria-describedby',tip.id);
    this.tooltipSize={w:tip.offsetWidth,h:tip.offsetHeight};this.placeTip(p.project(g.where));
  }
  describeGroup(g,group){
    const {name,active,hit,tag,shape,row,locate,time}=g;
    const valid=group.Nodes.filter(n=>n.Delay>0);
    const good=valid.length,total=group.Nodes.length,fastest=good?Math.min(...valid.map(n=>n.Delay)):0;
    const timedOut=total>0&&!good&&group.Nodes.every(n=>n.Delay===0);
    const status=active?'current':fastest?(fastest>=300?'slow':'good'):timedOut?'bad':'unknown';
    if(g.status===status&&g.total===total&&g.good===good&&g.fastest===fastest&&g.timedOut===timedOut)return;
    for(const el of [hit,shape,row]){
      if(g.status)el.classList.remove(g.status);
      el.classList.add(status);
    }
    Object.assign(g,{status,total,good,fastest,timedOut});
    tag.querySelector('b').textContent=total;
    hit.setAttribute('aria-label',name+'，'+total+' 个节点，'+(active?'当前线路':'地区示意')+'，查看节点');
    time.textContent=fastest?fastest+' ms':timedOut?'未测通':'待测';
    locate.title='定位到'+name+' · '+good+' / '+total+' 个测速成功';
    locate.setAttribute('aria-label',locate.title+' · '+time.textContent);
    if(this.inspected===g&&this.tooltipSize)this.tip(g);
  }
  update(snapshot,code){
    const $=this.id,origin=this.map.origin;
    this.active=code;
    const target=this.map.target;
    const list=(snapshot.Regions||[]).filter(g=>OrbitRegions[g.Code]&&g.Nodes.length);
    const sig=JSON.stringify([code,origin.lat,origin.lon,target?.lat,target?.lon,list.map(g=>g.Code)]);
    $('atlasName').textContent=$('nodeTitle').textContent;
    $('atlasDelay').textContent=snapshot.ActiveDelay>0?snapshot.ActiveDelay+' ms':snapshot.ActiveDelay===0?'未测通':'待测';
    $('atlasFrom').textContent=$('fromPlace').textContent;
    $('atlasTo').textContent=$('toPlace').textContent;
    $('atlasTo').disabled=!target;
    $('atlasTo').title=target?(target.estimated?'定位到出口地区示意点':'定位到出口估计位置'):'当前没有固定终点';
    $('atlasDistance').textContent=$('geoType').textContent+(target?'  ·  '+(Geo.distance(origin,target)<1?'< 1':Math.round(Geo.distance(origin,target)).toLocaleString('zh-CN'))+' km':'');
    const nodes=new Set(list.flatMap(g=>g.Nodes.map(n=>n.Name)));
    $('atlasTotal').textContent=String(nodes.size);
    // Latency snapshots update existing elements in place. Keep keyboard focus,
    // hover feedback, scroll position and the projected arcs intact.
    if(sig===this.staticCache){
      this.groups.forEach((g,index)=>this.describeGroup(g,list[index]));
      return;
    }
    const focused=document.activeElement,old=this.groups.find(g=>g.hit===focused||g.row.contains(focused));
    this.staticCache=sig;this.clearTip();
    const scroll=$('atlasItems').scrollTop;
    for(const id of ['atlasBranches','atlasMarkers','atlasItems'])$(id).replaceChildren();
    $('atlasCount').textContent=list.length+' 个地区';
    this.groups=list.map(group=>{
      const code=group.Code,[name,lat,lon]=OrbitRegions[code];
      const active=code===this.active,where=active&&target?target:{lat,lon};
      const circle=Geo.circle(origin,where);
      const bend=.078*Math.min(1,Math.sqrt(circle.angle/.7));
      const arc=Array.from({length:73},(_,i)=>{
        const at=i/72,v=circle.at(at);
        return {loc:Geo.coords(v),pos:Geo.scale(v,1+bend*Math.sin(at*Math.PI))};
      });
      const shape=document.createElementNS('http://www.w3.org/2000/svg','path');
      shape.setAttribute('class','other-line');
      const hit=document.createElement('button');hit.className='node-spot';
      hit.dataset.code=code;
      const dot=document.createElement('i'),tag=document.createElement('span'),num=document.createElement('b');
      tag.textContent=name;tag.append(num);hit.append(dot,tag);
      const row=document.createElement('div');row.className='atlas-region';row.dataset.code=code;
      const locate=document.createElement('button'),peek=document.createElement('button');
      const nick=document.createElement('b'),label=document.createElement('span'),time=document.createElement('strong');
      const g={where,code,name,active,shape,hit,arc,tag,circle,row,locate,peek,time};
      nick.textContent=code;label.textContent=name;locate.append(nick,label,time);
      this.describeGroup(g,group);
      hit.onpointerenter=hit.onfocus=()=>this.tip(g);
      hit.onpointerleave=hit.onblur=()=>this.clearTip(g);
      hit.onclick=e=>{e.stopPropagation();this.clearTip();this.openNodes(code)};
      row.onpointerenter=()=>this.highlightRegion(g);
      row.onpointerleave=()=>this.clearTip(g);
      row.addEventListener('focusin',()=>this.highlightRegion(g));
      row.addEventListener('focusout',e=>{if(!row.contains(e.relatedTarget))this.clearTip(g)});
      locate.onclick=()=>{
        this.p.framePoint(where);
        if(innerWidth<1080||this.plane){
          this.clearTip();this.directory=false;this.controls();$('atlasList').focus({preventScroll:true});
        }
      };
      peek.textContent='›';peek.title='查看'+name+'全部节点';peek.setAttribute('aria-label',peek.title);
      peek.onclick=()=>{this.clearTip();this.openNodes(code)};
      row.append(locate,peek);$('atlasItems').append(row);
      $('atlasBranches').append(shape);$('atlasMarkers').append(hit);
      return g;
    });
    if(!this.groups.length){
      const no=document.createElement('p');no.textContent='暂无可绘制的代理地区。';$('atlasItems').append(no);
    }
    $('atlasItems').scrollTop=scroll;
    this.p.overlay();
    if(old&&!this.map.isEditing){
      const g=this.groups.find(g=>g.code===old.code);
      const next=focused===old.hit?g?.hit:focused===old.peek?g?.peek:g?.locate;
      (next&&!next.hidden?next:this.open?$('atlasList'):$('earth')).focus({preventScroll:true});
    }
  }
  path(g){
    const p=this.p;
    if(g.active||g.circle.km<1)return '';
    let d='',last;
    for(const point of g.arc){
      const q=p.flat?Geo.projectFlat(point.loc,p.view):Geo.project(point.pos,p.view);
      if(!q.visible){last=null;continue}
      if(p.flat&&last&&Math.abs(q.x-last.x)>p.view.r){
        const x1=p.view.cx+(last.x>q.x?1:-1)*p.view.r,x2=2*p.view.cx-x1;
        const t=(x1-last.x)/(q.x+x1-x2-last.x);
        const y=last.y+(q.y-last.y)*(Number.isFinite(t)?t:.5);
        d+='L'+x1.toFixed(1)+','+y.toFixed(1)+'M'+x2.toFixed(1)+','+y.toFixed(1);
      }
      d+=(last?'L':'M')+q.x.toFixed(1)+','+q.y.toFixed(1);last=q;
    }
    return d;
  }
  project(points){
    const planet=this.p,$=this.id;
    if(!planet.view)return;
    const show=!planet.editor&&(this.open||this.enabled)&&planet.surface!=='clean';
    $('atlasMarkers').hidden=!show;
    $('atlasBranches').style.display=show&&(!this.open||this.lines)?'':'none';
    if(!show){this.clearTip();return}
    const w=planet.w,h=planet.h,flat=planet.flat;
    const occupied=points.filter(q=>q?.visible).map(q=>[q.x-15,q.y-14,q.x+15,q.y+14]);
    this.occupied=occupied;
    if(this.open&&this.directory)occupied.push([0,0,275,Math.min(h-106,190+44*this.groups.length)]);
    if(this.open&&!flat&&this.id('atlasNorth').firstElementChild)
      this.id('atlasNorth').firstElementChild.style.transform='rotate('+(Math.atan2(planet.view.right[1],planet.view.up[1])*Geo.RAD)+'deg)';
    const visible=[];
    const blocked=(l,t,r,b)=>occupied.some(([l0,t0,r0,b0])=>r>l0-5&&l<r0+5&&b>t0-4&&t<b0+4);
    for(const g of this.groups){
      const q=planet.project(g.where),{x,y}=q;
      if(this.lines||!this.open)g.shape.setAttribute('d',this.path(g));
      const inside=q.visible&&x>7&&x<w-7&&y>8&&y<h-8&&(this.open||x>w*.377);
      g.hit.hidden=!inside;
      if(!inside&&this.inspected===g&&this.tooltipSize)this.clearTip(g);
      if(!inside)continue;
      g.hit.style.transform='translate3d('+x.toFixed(1)+'px,'+y.toFixed(1)+'px,0)';
      g.tag.hidden=true;
      if(g.active)continue;
      occupied.push([x-7,y-7,x+7,y+7]);
      visible.push({g,x,y});
    }
    // Choose the clear side of each endpoint after the region dots are known.
    // Avoid measuring the DOM during a drag or inertial animation.
    points.forEach((q,i)=>{
      if(!q?.visible)return;
      const pin=planet.markers[i];
      const size=Math.min(142,21+Array.from(pin.querySelector('span').textContent)
        .reduce((a,c)=>a+(c.charCodeAt(0)>255?14:8),0));
      const fraction=q.x>w-80 ? .9 : q.x<80 ? .1 : .5;
      const left=q.x-size*fraction,right=left+size;
      const above=pin.classList.contains('above');
      const top=sign=>q.y+(sign?-49:19);
      const clear=sign=>top(sign)>4&&top(sign)+30<h-4&&!blocked(left,top(sign),right,top(sign)+30);
      const chosen=clear(above)||!clear(!above)?above:!above;
      pin.classList.toggle('above',chosen);
      occupied.push([left,top(chosen),right,top(chosen)+30]);
    });
    // Give the actual two endpoints first priority. A leader line ties each
    // displaced region label to the exact reference coordinate.
    if(this.open)for(const {g,x,y} of visible){
      const width=Math.min(142,Math.max(62,43+g.name.length*12));
      let placed=false;
      for(const [dx,dy] of [[16,0],[-16,0],[12,-30],[12,30],[-12,-30],[-12,30],[12,-62],[-12,62],[36,52],[-32,-60],[72,0],[-72,0],[35,86],[-35,86],[64,-65],[-64,-65],[96,36],[-96,36]]){
        const l=x+dx-(dx<0?width:0),r=l+width,t=y+dy-13,b=t+26;
        if(l<10||r>w-10||t<70||b>h-83)continue;
        if(blocked(l,t,r,b))continue;
        g.tag.style.width=width+'px';g.tag.style.left=l-x+9+'px';g.tag.style.top=dy-4+'px';
        g.hit.style.setProperty('--trail',Math.hypot(dx,dy)+'px');
        g.hit.style.setProperty('--tilt',Math.atan2(dy,dx)+'rad');
        occupied.push([l,t,r,b]);g.tag.hidden=false;placed=true;break;
      }
      g.hit.classList.toggle('with-tag',placed);
    }
    if(this.tooltipSize)this.placeTip(planet.project(this.inspected.where));
  }
}
