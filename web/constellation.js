'use strict';
// Region positions are deliberately coarse. This view owns neither a camera
// nor a clock. It draws after the globe has placed its route and its labels.
class OrbitConstellation {
  constructor({earth,onSelect,onHover}){
    this.earth=earth;
    this.onSelect=onSelect;
    this.onHover=onHover;
    this.rows=new Map();
    this.order=[];
    this.showing=[];
    this.visible=false;
    this.hovering='';
    this.stop=new AbortController();
    const root=this.root=document.createElement('div');
    root.className='oc-globe';
    root.hidden=true;
    root.setAttribute('role','group');
    root.setAttribute('aria-label','节点地区示意，方向键浏览，回车筛选');
    const graphic=(name,cls)=>{
      const s=document.createElementNS('http://www.w3.org/2000/svg',name);
      s.setAttribute('class',cls);
      return s;
    };
    const radial=graphic('svg','oc-radials');
    radial.setAttribute('aria-hidden','true');
    this.beams=graphic('path','oc-beams');
    this.dots=graphic('path','oc-stars');
    this.night=graphic('path','oc-night');
    radial.append(this.beams,this.night,this.dots);
    const pop=this.pop=document.createElement('div');
    pop.className='oc-pop';
    pop.hidden=true;
    this.heading=document.createElement('b');
    this.stats=document.createElement('span');
    this.hint=document.createElement('small');
    pop.append(this.heading,this.stats,this.hint);
    // Each native button already has the complete accessible description.
    pop.setAttribute('aria-hidden','true');
    const menu=this.menu=document.createElement('div');
    menu.className='oc-menu';
    menu.setAttribute('role','group');
    menu.setAttribute('aria-label','选择要筛选的地区');
    menu.hidden=true;
    root.append(radial,pop,menu);
    earth.root.append(root);
    const listen=(target,key,handler,capture=false)=>target.addEventListener(key,handler,{signal:this.stop.signal,capture});
    const chip=e=>e.target.closest?.('.oc-chip');
    listen(root,'pointerdown',e=>e.stopPropagation());
    listen(root,'dblclick',e=>e.stopPropagation());
    const point=e=>{
      const el=chip(e);
      if(el&&e.pointerType!=='touch'&&!this.moving&&!this.opened&&el.dataset.code!==this.hovering){
        this.inspect(el.dataset.code);
      }
    };
    listen(root,'pointerover',point);
    listen(root,'pointermove',point);
    listen(root,'pointerout',e=>{
      const el=chip(e);
      if(el&&!el.contains(e.relatedTarget)&&this.hovering===el.dataset.code)this.inspect('');
    });
    listen(root,'focusin',e=>{
      const el=chip(e);
      if(!el)return;
      this.tab(this.rows.get(el.dataset.code));
      if(el.matches(':focus-visible')&&!this.opened)this.inspect(el.dataset.code);
    });
    listen(root,'focusout',e=>{
      if(chip(e))this.inspect('');
      if(this.opened&&!root.contains(e.relatedTarget))this.close();
    });
    listen(root,'click',e=>{
      e.stopPropagation();
      const el=e.target.closest?.('.oc-chip,.oc-choice');
      if(!el||el.hidden||!this.visible)return;
      const region=this.rows.get(el.dataset.code);
      if(!region)return;
      if(el===region.button){
        if(!region.placed)return;
        if(region.members.length>1){
          if(region===this.opened)this.close(true);
          else this.open(region);
          return;
        }
      }else if(!this.opened?.members.includes(region))return;
      this.close(e.detail===0);
      this.inspect('');
      this.onSelect?.(region.code);
    });
    listen(root,'keydown',e=>this.key(e));
    listen(menu,'wheel',e=>e.stopPropagation());
    listen(document,'pointerdown',e=>{
      if(this.opened&&!menu.contains(e.target)&&!this.opened.button.contains(e.target))this.close();
    },true);
  }

  // Keep the same native buttons through metric refreshes and camera travel.
  // This also preserves hover, keyboard focus and pointer capture.
  create(code){
    const [name,lat,lon]=OrbitRegions[code];
    const button=document.createElement('button');
    button.className='oc-chip';
    button.type='button';
    button.dataset.code=code;
    button.tabIndex=-1;
    button.hidden=true;
    const face=document.createElement('span');
    face.className='oc-face';
    const short=document.createElement('span');
    short.className='oc-code';
    short.textContent=code;
    const count=document.createElement('span');
    count.className='oc-count';
    face.append(short,count);
    button.append(face);
    this.root.insertBefore(button,this.pop);
    const region={code,name,point:{lat,lon},button,count,side:0,members:[],placed:false};
    this.rows.set(code,region);
    return region;
  }
  sync(model,{filter='',hover='',pin='',visible=true,inset={},stars}={}){
    if(!this.earth)return;
    this.inset=inset||{};
    this.visible=!!visible;
    if(!visible||!model?.groups?.length){
      // A disabled overlay or history replay owns no dormant region controls.
      this.root.hidden=true;
      this.close();
      this.inspect('');
      for(const r of this.rows.values())r.button.remove();
      this.rows.clear();
      this.tabCode='';
      this.order=this.showing=this.points=[];
      return;
    }
    const favorites=new Set(),failed=new Map(),inferred=new Set();
    for(const row of model?.rows||[]){
      if(stars?.has(row.name))favorites.add(row.code);
      if(row.ms===0)failed.set(row.code,(failed.get(row.code)||0)+1);
      if(row.source==='按名称推测')inferred.add(row.code);
    }
    const seen=new Set(),order=[];
    for(const group of model?.groups||[]){
      const {code,total,measured,best}=group;
      if(!Object.hasOwn(OrbitRegions,code)||seen.has(code)||!(total>0))continue;
      seen.add(code);
      const r=this.rows.get(code)||this.create(code);
      const current=!!group.current;
      r.total=total;
      r.stats=measured>0?measured+' / '+total+' 有延迟'+(Number.isFinite(best)&&best>0?' · 最低 '+best+' ms':''):
        failed.get(code)===total?'近期测速均未成功':'暂无成功记录';
      r.star=favorites.has(code);
      r.guess=inferred.has(code);
      r.live=current;
      r.pin=code===pin;
      r.filtered=code===filter;
      r.cue=code===hover;
      r.tone=current?'live':measured>0?'ready':failed.get(code)===total?'failure':'unread';
      r.priority=current?5:r.pin?4:r.filtered?3:r.cue?2:r.star?1:0;
      order.push(r);
    }
    for(const [code,r] of this.rows){
      if(seen.has(code))continue;
      if(this.opened?.members.includes(r))this.close();
      r.button.remove();
      if(this.tabCode===code)this.tabCode='';
      this.rows.delete(code);
    }
    this.order=order.sort((a,b)=>b.priority-a.priority||b.total-a.total||(a.code<b.code?-1:1));
    this.root.hidden=!order.length;
    if(this.root.hidden){
      this.showing=[];
      this.close();
      this.inspect('');
      return;
    }
    this.draw();
  }

  // Collect projected route markers and the rectangles already calculated by
  // OrbitDuet. No bounding box measurements or forced layout during a flight.
  obstacles(){
    const p=this.earth,duet=p.duet;
    this.blocks=[];
    this.labels=[];
    this.anchors=[];
    this.arcs=[];
    for(const curve of [p.end&&p.curve,duet?.curve]){
      if(!curve)continue;
      // Sample the two *visible* projected curves, never across a seam.
      for(let i=3;i<curve.length-1;i+=4){
        const pt=curve[i],q=p.flat?Geo.projectFlat(pt.loc,p.view):Geo.project(pt.pos,p.view);
        if(q.visible)this.arcs.push(q);
      }
    }
    [p.start,p.end,duet?.point].forEach((point,i)=>{
      if(!point)return;
      const q=p.project(point);
      if(!q.visible)return;
      this.anchors.push(q);
      const radius=this.micro?10:12;
      this.blocks.push({left:q.x-radius,top:q.y-radius,right:q.x+radius,bottom:q.y+radius});
      let b=duet?.tags[i]?.rect;
      if(!duet&&q.x>0&&q.x<p.w&&q.y>0&&q.y<p.h){
        const classes=p.markers?.[i]?.classList;
        const w=Math.min(142,26+14*(point.name?.length||3));
        const left=q.x-w*(classes?.contains('label-left') ? .9 : classes?.contains('label-right') ? .1 : .5);
        const top=q.y+(classes?.contains('above')?-46:19);
        b={left,right:left+w,top,bottom:top+27};
      }
      if(b){
        this.blocks.push(b);
        this.labels[i]=b;
      }
    });
  }

  // Keep a small gap around every label. Multiple overlapping regions are
  // combined only when there would not be enough room for separate controls.
  free(left,top,w,h){
    const a=this.bounds;
    if(left<a.left||top<a.top||left+w>a.right||top+h>a.bottom)return false;
    const gap=this.micro?1.5:3;
    for(const box of this.blocks){
      if(left+w+gap>box.left&&left-gap<box.right&&top+h+gap>box.top&&top-gap<box.bottom)return false;
    }
    return true;
  }
  place(r,compact){
    const {x,y}=r;
    const point=r.live?this.earth.end:this.earth.duet?.point;
    const close=point&&Math.abs(point.lat-r.point.lat)<.001&&Math.abs(point.lon-r.point.lon)<.001;
    const label=close&&this.labels[r.live?1:r.pin||r.cue?2:-1];
    const digits=String(r.sum).length;
    const w=compact?(r.many?Math.max(34,23+digits*8):Math.max(24,13+digits*8)):39+digits*8;
    const h=this.micro?22:26;
    // A count next to an existing destination caption reads as a single label.
    if(label&&Math.abs((label.left+label.right)/2-x)<115&&Math.abs((label.top+label.bottom)/2-y)<100){
      const top=(label.top+label.bottom-h)/2;
      for(const left of [label.right+5,label.left-5-w]){
        if(this.free(left,top,w,h)&&!this.crosses(left+w/2,top+h/2,w,h))return {left,top,w,h,joined:true};
      }
    }
    let best=null,cost=Infinity;
    for(let i=0;i<OrbitConstellation.directions.length;i++){
      const [dx,dy,d]=OrbitConstellation.directions[i];
      const spread=d+(dy&&dx?6:11);
      const cx=x+(w*.5+spread)*dx,cy=y+(h*.5+spread)*dy;
      const left=cx-w*.5,top=cy-h*.5;
      if(!this.free(left,top,w,h))continue;
      let score=d+.26*i;
      const hold=this.moving?28:5;
      if(d>0&&cost+hold<d)break;
      if(i===r.side)score-=hold;
      if(this.crosses(cx,cy,w,h))score+=46;
      if(d>0){
        // Do not route a long leader through another label if the opposite
        // side of the point is still available.
        for(const blocker of this.blocks){
          const px=.5*(x+cx),py=.5*(y+cy);
          if(px>blocker.left&&px<blocker.right&&py>blocker.top&&py<blocker.bottom){score+=31;break}
        }
      }
      // Avoid drawing over a nearby origin dot or hiding a close neighbour.
      for(const other of this.points){
        if(other!==r&&Math.abs(other.x-cx)<w*.5+5&&Math.abs(other.y-cy)<h*.5+5)score+=24;
      }
      if(score<cost){cost=score;best={left,top,w,h,side:i,score}}
    }
    return best;
  }
  crosses(x,y,w,h){
    for(const q of this.arcs){
      if(Math.abs(q.x-x)<w*.5+1&&Math.abs(q.y-y)<h*.5)return true;
    }
    return false;
  }
  // On the smallest screens the remaining space can be an irregular slot
  // between route labels. Try their edges before combining two controls.
  fitGap(r,thin=false){
    const b=this.bounds,h=this.micro?22:26;
    const w=thin?Math.max(21,7+String(r.sum).length*6):r.many?23+String(r.sum).length*8:Math.max(24,13+String(r.sum).length*8);
    const pad=this.micro?2:3.5;
    const xs=[b.left,b.right-w],ys=[b.top,b.bottom-h];
    for(const block of this.blocks){
      xs.push(block.left-w-pad,block.right+pad);
      ys.push(block.top-h-pad,block.bottom+pad);
    }
    let best,cost=Infinity;
    for(const left of xs)for(const top of ys){
      const dx=left+w*.5-r.x,dy=top+h*.5-r.y;
      const d=dx*dx+dy*dy;
      if(d>=cost||!this.free(left,top,w,h))continue;
      cost=d;
      best={left,top,w,h};
    }
    return best;
  }

  draw(){
    const p=this.earth;
    if(!p||this.root.hidden||p.suspended||!p.view||!p.w||!p.h)return;
    const {left=0,top=0,right=0,bottom=0}=this.inset;
    const edge=p.w<240||p.h<150?3:6;
    const b=this.bounds={left:left+edge,top:top+edge,right:p.w-right-edge,bottom:p.h-bottom-edge};
    const width=b.right-b.left,height=b.bottom-b.top;
    const micro=width<222||height<135;
    this.moving=!!(p.flight||p.inertia||p.pointer?.moved);
    if(this.micro!==micro){
      this.root.toggleAttribute('data-micro',micro);
      this.micro=micro;
    }
    this.obstacles();
    this.points=[];
    for(const r of this.order){
      r.placed=false;
      r.members.length=0;
      const q=p.project(r.point);
      if(!q.visible||q.x<left||q.x>=p.w-right||q.y<top||q.y>=p.h-bottom)continue;
      r.x=q.x;r.y=q.y;
      this.points.push(r);
    }
    const budget=Math.min(40,Math.max(8,Math.floor(width*height/8100)));
    const dense=this.points.length>budget||micro;
    const tight=width<465||height<225;
    const radius=dense?Math.min(micro?48:72,25+14*Math.sqrt(this.points.length/budget)):0;
    const groups=[];
    for(const r of this.points){
      // Keep destination controls distinct, even if two countries meet at
      // a coastline. Priority is stable under latency-only refreshes.
      if(dense&&r.priority<2){
        const near=groups.find(q=>q.priority<2&&Math.abs(q.x-r.x)<radius&&Math.abs(q.y-r.y)<radius*.85);
        if(near){near.members.push(r);near.sum+=r.total;continue}
      }
      r.members.push(r);
      r.sum=r.total;
      groups.push(r);
    }
    const shown=this.showing=[],waiting=[];
    let lines='',dots='';
    const path=n=>n.toFixed(1);
    for(const r of groups){
      r.many=r.members.length>1;
      let compact=tight||dense||r.many||r.live||r.pin||r.cue;
      let box=this.place(r,compact);
      if(!compact&&(!box||box.score>12)){
        const smaller=this.place(r,true);
        if(smaller&&(!box||smaller.score<box.score-5)){box=smaller;compact=true}
      }
      if(!box&&(r.priority>1||this.blocks.length<16)){
        compact=true;
        box=this.fitGap(r);
        if(!box&&micro)box=this.fitGap(r,true);
      }
      if(!box){
        waiting.push(r);
        continue;
      }
      const {left:x,top:y,w,h}=box;
      this.blocks.push({left:x,top:y,right:x+w,bottom:y+h});
      r.placed=true;
      r.compact=compact;
      r.side=box.side??r.side;
      r.box=box;
      shown.push(r);
      if(!box.joined){
        const spot=this.anchors.some(q=>Math.abs(q.x-r.x)<10&&Math.abs(q.y-r.y)<10);
        const cx=x+w*.5,cy=y+h*.5;
        const d=spot?Math.min(.8,12/Math.hypot(cx-r.x,cy-r.y)):0;
        const pt='M'+path(r.x+d*(cx-r.x))+' '+path(r.y+d*(cy-r.y));
        lines+=pt+'L'+path(cx)+' '+path(cy);
        if(!spot)dots+=pt+'h0';
      }
    }
    // Very small panes may have no room left near the point. Combine those
    // controls after placement, so active / candidate badges remain distinct.
    for(const r of waiting){
      let near,minimum=Infinity;
      for(const s of shown){
        const d=(s.x-r.x)**2+(s.y-r.y)**2+(s.priority>1?500000:0)+(s.box.w<36?50000:0);
        if(d<minimum){near=s;minimum=d}
      }
      if(near){
        near.members.push(...r.members);
        near.sum+=r.sum;
        near.many=true;
      }
    }
    if(lines!==this.lines){
      this.lines=lines;
      this.beams.setAttribute('d',lines);
    }
    if(dots!==this.dotPath){
      this.dotPath=dots;
      this.night.setAttribute('d',dots);
      this.dots.setAttribute('d',dots);
    }
    for(const r of this.order)if(!r.placed&&!r.button.hidden)r.button.hidden=true;
    for(const r of shown)this.paint(r);
    const focused=this.rows.get(document.activeElement?.dataset?.code);
    const anchor=this.rows.get(this.tabCode);
    const entry=focused?.placed&&focused.button===document.activeElement?focused:anchor?.placed?anchor:shown[0];
    this.tab(entry);
    if(this.opened&&(!this.opened.placed||this.opened.signature!==this.openKey))this.close();
    if(this.opened){
      this.opened.members.forEach((row,i)=>this.describe(this.menu.children[i],row));
      this.locate(this.menu,this.opened,true);
    }
    const hot=this.rows.get(this.hovering);
    if(hot?.placed&&!this.opened&&(!this.moving||document.activeElement===hot.button))this.inspect(hot.code);
    else if(this.hovering)this.inspect('');
  }
  paint(r){
    const {button:b,box,count}=r;
    const t='translate3d('+box.left.toFixed(2)+'px,'+box.top.toFixed(2)+'px,0)';
    if(t!==r.transform){r.transform=t;b.style.transform=t}
    if(r.width!==box.w){r.width=box.w;b.style.width=box.w+'px'}
    if(b.hidden)b.hidden=false;
    const star=r.star||r.many&&r.members.some(q=>q.star);
    const signature=r.many?r.members.map(q=>q.code).join(' '):r.code;
    const tone=!r.many?r.tone:r.members.every(q=>q.tone==='failure')?'failure':
      r.members.every(q=>q.tone==='unread')?'unread':'ready';
    const key=[r.sum,box.w,r.compact,signature,tone,r.pin,r.cue,r.filtered,star,r.stats,r.guess].join('/');
    if(key===r.key)return;
    r.key=key;
    r.signature=signature;
    count.textContent=String(r.sum);
    b.dataset.tone=tone;
    b.dataset.codes=signature;
    b.toggleAttribute('data-star',star);
    b.toggleAttribute('data-compact',r.compact);
    b.toggleAttribute('data-pin',r.pin&&!r.live&&!r.many);
    b.toggleAttribute('data-cue',r.cue&&!r.many);
    b.toggleAttribute('data-many',r.many);
    b.toggleAttribute('data-thin',r.many&&box.w<23+String(r.sum).length*8);
    if(r.many){
      const first=r.members.slice(0,4).map(q=>q.name).join('、');
      b.setAttribute('aria-expanded',String(this.opened===r));
      b.removeAttribute('aria-pressed');
      b.setAttribute('aria-label',first+(r.members.length>4?'等':'，共 ')+r.members.length+' 个地区，'+r.sum+' 个节点，展开选择地区');
    }else{
      b.removeAttribute('aria-expanded');
      b.setAttribute('aria-pressed',String(r.filtered));
      b.setAttribute('aria-label',[r.name,r.total+' 个节点',r.live?'当前线路':'',r.pin?'对照地区':'',star?'含收藏':'',
        r.stats,r.guess?'含名称推测':'地区示意','筛选地区'].filter(Boolean).join('，'));
    }
  }

  // Arrow keys navigate visually. Roving tabindex keeps a large atlas from
  // introducing dozens of stops between the map toolbar and the node list.
  tab(region){
    if(this.tabCode===region?.code)return;
    const previous=this.rows.get(this.tabCode);
    if(previous)previous.button.tabIndex=-1;
    if(region)region.button.tabIndex=0;
    this.tabCode=region?.code;
  }
  key(e){
    if(e.defaultPrevented||e.isComposing||e.ctrlKey||e.altKey||e.metaKey)return;
    const {key}=e;
    if(key==='Escape'&&this.opened){
      e.preventDefault();
      e.stopPropagation();
      this.close(true);
      return;
    }
    if(!['ArrowLeft','ArrowRight','ArrowUp','ArrowDown','Home','End'].includes(key))return;
    const next=key==='ArrowRight'||key==='ArrowDown';
    const end=key==='End',first=key==='Home';
    e.preventDefault();
    e.stopPropagation();
    if(this.opened){
      const list=[...this.menu.children],at=list.indexOf(e.target);
      const dest=list[first?0:end?list.length-1:(at+(next?1:-1)+list.length)%list.length];
      dest?.focus({preventScroll:true});
      dest?.scrollIntoView({block:'nearest'});
      return;
    }
    const row=this.rows.get(e.target.dataset.code);
    if(!row?.placed)return;
    const list=this.showing;
    let dest=first?list[0]:end?list.at(-1):null;
    if(key==='ArrowLeft'||key==='ArrowRight'){
      // A complete sweep must include every visible badge, including those
      // on the same meridian or behind another badge in a vertical column.
      const ordered=[...list].sort((a,b)=>a.box.left-b.box.left||a.box.top-b.box.top);
      dest=ordered[(ordered.indexOf(row)+(next?1:-1)+ordered.length)%ordered.length];
    }
    if(!dest){
      let nearest=Infinity;
      for(const q of list){
        if(q===row)continue;
        const dx=q.box.left+q.box.w/2-row.box.left-row.box.w/2,dy=q.box.top-row.box.top;
        const parallel=dy*(next?1:-1);
        const cost=parallel+1.9*Math.abs(dx)+(parallel>1?0:100000);
        if(cost<nearest){nearest=cost;dest=q}
      }
    }
    dest?.button.focus({preventScroll:true});
  }
  inspect(code){
    if(!code&&!this.hovering)return;
    const r=this.rows.get(code);
    this.hovering=r?.placed?code:'';
    if(this.hovering&&!this.opened)this.tooltip(r);
    else this.pop.hidden=true;
    const named=r&&!r.many&&this.hovering?code:'';
    if(named!==this.notified){
      this.notified=named;
      this.onHover?.(named);
    }
  }
  tooltip(r){
    const title=r.many?r.members.length+' 个地区 · '+r.sum+' 个节点':r.name+' · '+r.total+' 个节点';
    const stats=r.many?r.members.slice(0,3).map(q=>q.name).join('、')+(r.members.length>3?'…':''):r.stats;
    const hint=r.many?'展开选择地区':(r.guess?'含名称推测':'地区示意')+' · 筛选'+r.name;
    if(this.heading.textContent!==title)this.heading.textContent=title;
    if(this.stats.textContent!==stats)this.stats.textContent=stats;
    if(this.hint.textContent!==hint)this.hint.textContent=hint;
    this.locate(this.pop,r,false);
    if(this.pop.hidden)this.pop.hidden=false;
  }
  locate(node,r,menu){
    const {box}=r,b=this.bounds;
    const height=Math.min(b.bottom-b.top,menu?Math.min(214,r.members.length*33+10):this.micro?53:78);
    const width=Math.min(192,b.right-b.left);
    const x=box.left+(box.w-width)/2,y=box.top+(box.h-height)/2;
    const left=box.left-width-8,right=box.left+box.w+8;
    const above=box.top-height-8,below=box.top+box.h+8;
    let best,minimum=Infinity;
    for(const [u,v] of [[x,above],[x,below],[right,y],[left,y]]){
      const l=Math.max(b.left,Math.min(b.right-width,u)),t=Math.max(b.top,Math.min(b.bottom-height,v));
      let cost=Math.abs(l-u)+Math.abs(t-v);
      if(box.left+box.w>l&&box.left<l+width&&box.top+box.h>t&&box.top<t+height)cost+=1000;
      for(const rect of this.blocks){
        if(rect.right>l&&rect.left<l+width&&rect.bottom>t&&rect.top<t+height)cost+=rect.id!==undefined?120:14;
      }
      if(cost<minimum){best={l,t};minimum=cost}
    }
    const transform='translate3d('+Math.round(best.l)+'px, '+Math.round(best.t)+'px, 0px)';
    if(node.style.transform!==transform)node.style.transform=transform;
    if(node.style.width!==width+'px')node.style.width=width+'px';
    if(node.style.maxHeight!==height+'px')node.style.maxHeight=height+'px';
  }
  describe(button,r){
    const prefix=r.live?'当前 · ':r.pin?'对照 · ':'';
    const label=prefix+r.name+'，'+r.total+' 个节点，筛选地区';
    if(button.getAttribute('aria-label')===label)return;
    button.firstChild.textContent=prefix+r.name;
    button.lastChild.textContent=r.total+' 个';
    button.setAttribute('aria-label',label);
  }
  open(r){
    this.close();
    this.inspect('');
    this.opened=r;
    this.openKey=r.signature;
    r.button.setAttribute('aria-expanded','true');
    const buttons=r.members.map(q=>{
      const b=document.createElement('button'),area=document.createElement('span'),count=document.createElement('b');
      b.type='button';
      b.tabIndex=-1;
      b.dataset.code=q.code;
      b.className='oc-choice';
      b.append(area,count);
      this.describe(b,q);
      return b;
    });
    this.menu.replaceChildren(...buttons);
    this.locate(this.menu,r,true);
    this.menu.hidden=false;
    this.menu.scrollTop=0;
    buttons[0].focus({preventScroll:true});
  }
  close(restore=false){
    const r=this.opened;
    if(!r)return;
    this.opened=null;
    this.openKey='';
    if(r.many)r.button.setAttribute('aria-expanded','false');
    this.menu.hidden=true;
    this.menu.replaceChildren();
    if(restore&&r.placed)r.button.focus({preventScroll:true});
  }
  destroy(){
    if(!this.earth)return;
    this.stop.abort();
    this.close();
    this.root.remove();
    this.root.replaceChildren();
    this.rows.clear();
    this.opened=this.onHover=this.onSelect=this.earth=null;
    this.order=this.showing=this.points=this.labels=this.anchors=this.blocks=this.arcs=[];
  }
}
OrbitConstellation.directions=[0,22,45,70,101].flatMap(d=>
  [[1,0],[-1,0],[0,-1],[0,1],[1,-1],[-1,1],[1,1],[-1,-1]].map(([x,y])=>[x,y,d]));
