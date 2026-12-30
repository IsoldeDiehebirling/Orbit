'use strict';
// Offline comparison layer. The primary route, map selection and WebGL
// resources stay with OrbitEarth. This object exists only while picking.
class OrbitDuet {
  // For up to three unit vectors the smallest enclosing spherical cap is
  // supported by one, two or three points. At exact antipodes include the
  // deterministic midpoint to keep the intended arc on the visible side.
  static center(vectors){
    let best=vectors[0],depth=-2,sum=-Infinity;
    const consider=p=>{
      if(Geo.norm(p)<1e-11)return;
      const u=Geo.unit(p);
      let near=1,total=0;
      for(const v of vectors){
        const d=Geo.dot(v,u);
        near=Math.min(near,d);total+=d;
      }
      if(near>depth+1e-10||Math.abs(near-depth)<=1e-10&&total>sum){
        best=u;depth=near;sum=total;
      }
    };
    for(let i=0;i<vectors.length;i++){
      const a=vectors[i],minus=Geo.scale(a,-1);
      consider(a);
      for(let j=i+1;j<vectors.length;j++){
        const b=vectors[j];
        consider(Geo.add(a,b));
        for(let k=j+1;k<vectors.length;k++){
          const n=Geo.cross(Geo.add(b,minus),Geo.add(vectors[k],minus));
          consider(n);consider(Geo.scale(n,-1));
        }
      }
    }
    return {best,depth};
  }
  static mapCamera(w,h,circles){
    // Keep both map edges for crossings of the 180° meridian. Shorter
    // regional routes can fill the panel using the same equirectangular image.
    let x0=1,x1=-1,y0=.5,y1=-.5;
    for(const circle of circles){
      let last=null;
      for(let i=0;i<=48;i++){
        const raw=circle.at(i/48),q=Geo.coords(raw);
        const x=q.lon===-180&&raw[0]>0?1:q.lon/180,y=-q.lat/180;
        if(last!==null&&Math.abs(x-last)>1){x0=-1;x1=1}
        x0=Math.min(x0,x);x1=Math.max(x1,x);
        y0=Math.min(y0,y);y1=Math.max(y1,y);last=x;
      }
    }
    const sx=x1-x0>1.88?Math.min(.10*w,Math.max(14,.035*w)):Math.max(.09*w,Math.min(27,.15*w));
    const sy=Math.min(55,h*.22);
    const r=Math.max(1,Math.min(
      (w-2*sx)/Math.max(.02,x1-x0),(h-2*sy)/Math.max(.02,y1-y0),
      Math.max(w*.53,Math.min(1540,Math.max(w,h)*1.88))));
    const aim=(size,span,a,b,margin)=>{
      const middle=size/2;
      const origin=span>=middle?Geo.clamp(middle-r*(a+b)*.5,size-span,span):middle;
      return Geo.clamp(origin,margin-r*a,size-margin-r*b);
    };
    return {r,cx:aim(w,r,x0,x1,sx),cy:aim(h,.5*r,y0,y1,sy)};
  }
  static camera(width,height,flat,circles){
    const w=Math.max(1,width),h=Math.max(1,height);
    if(flat)return OrbitDuet.mapCamera(w,h,circles);
    const vectors=[circles[0].s];
    for(const c of circles){
      if(c.km>.0001)vectors.push(c.d);
      if(Math.PI-c.angle<1e-9)vectors.push(c.middle);
    }
    const {best,depth}=OrbitDuet.center(vectors);
    const right=Geo.viewAt(Geo.coords(best)).right,north=Geo.cross(best,right);
    // A little horizon makes route height legible on short connections.
    // Keep all three locations facing the viewer, including near the limb.
    let tilt=.51;
    while(tilt>0){
      const look=Geo.sum(best,north,-tilt);
      if(vectors.every(p=>Geo.dot(p,look)>=Math.min(.36,.8*depth)-1e-9))break;
      tilt=Math.max(0,tilt-.03);
    }
    const frame={front:Geo.sum(best,north,-tilt),up:Geo.sum(north,best,tilt),right};
    let x0=2,x1=-2,y0=2,y1=-2;
    const extent=v=>{
      const x=Geo.dot(v,right),y=-Geo.dot(v,frame.up);
      x0=Math.min(x0,x);x1=Math.max(x1,x);
      y0=Math.min(y0,y);y1=Math.max(y1,y);
    };
    // Include raised arcs, not just endpoints. Both curves retain their
    // true latitude/longitude even when they share the same destination.
    for(const c of circles){
      const lift=OrbitDuet.lift(c,c!==circles[0]);
      for(let i=0;i<=32;i++){
        const t=i/32;
        extent(Geo.scale(c.at(t),1+lift*Math.sin(t*Math.PI)));
      }
    }
    const sx=Geo.clamp(w*.12,22,w*.2),sy=Geo.clamp(h*.16,25,h*.23);
    const far=Math.acos(Geo.clamp(depth,-1,1));
    const base=Math.min(w*.455,h*.534)*(1+.70*Math.pow(Math.max(0,1-far/1.25),1.33));
    const r=Math.max(1,Math.min(base,(w-2*sx)/Math.max(.02,x1-x0),(h-2*sy)/Math.max(.02,y1-y0)));
    const cx=Geo.clamp(w*.5-r*(x0+x1)*.42,sx-r*x0,w-sx-r*x1);
    const cy=Geo.clamp(h*.49-r*(y0+y1)*.5,sy-r*y0,h-sy-r*y1);
    return {...frame,cx,cy,r};
  }
  static lift(circle,alternate){
    return (alternate ? .194 : .126)*Math.min(1,Math.sqrt(circle.angle/1.18));
  }
  // Move the camera's look direction along a great circle first, then roll
  // about it. A location visible in both views stays on the front hemisphere.
  static between(a,b){
    if(!a.front||!b.front)return t=>({
      cx:a.cx+t*(b.cx-a.cx),cy:a.cy+t*(b.cy-a.cy),r:a.r+t*(b.r-a.r)
    });
    const c=Geo.cross(a.front,b.front),len=Geo.norm(c);
    if(len<1e-7)return Geo.between(a,b);
    const axis=Geo.unit(c),angle=Math.atan2(len,Geo.dot(a.front,b.front));
    const rotate=(v,t)=>{
      const s=Math.sin(t),z=Math.cos(t);
      return Geo.add(Geo.add(Geo.scale(v,z),Geo.scale(Geo.cross(axis,v),s)),
        Geo.scale(axis,(1-z)*Geo.dot(axis,v)));
    };
    const endRight=rotate(a.right,angle);
    const roll=Math.atan2(Geo.dot(Geo.cross(endRight,b.right),b.front),Geo.dot(endRight,b.right));
    return t=>{
      if(t<=0)return a;
      if(t>=1)return b;
      const front=rotate(a.front,t*angle);
      const right=Geo.sum(rotate(a.right,t*angle),rotate(a.up,t*angle),t*roll);
      return {front,right,up:Geo.cross(front,right),
        cx:a.cx+t*(b.cx-a.cx),cy:a.cy+t*(b.cy-a.cy),r:a.r*Math.pow(b.r/a.r,t)};
    };
  }
  // A visible route can still slide outside a shallow window while the globe
  // rolls. Reserve just its common portion during travel. No constraints are
  // imposed on points outside the old manual view or the new composition.
  static travel(a,b,w,h,curve,explore=false){
    if(!a.front||!b.front)return OrbitDuet.between(a,b);
    // A long turn eases back around the centre of the viewport, keeping
    // the common portion of both compositions on screen throughout.
    const arc=explore?Math.acos(Geo.clamp(Geo.dot(a.front,b.front),-1,1)):0;
    const pull=.16*Geo.clamp((arc-.54)/1.36,0,1);
    const widen=(view,t)=>{
      if(!pull||t<=0||t>=1)return view;
      const k=1-pull*(4*t*(1-t))**2;
      return {...view,cx:w*.5+(view.cx-w*.5)*k,cy:h*.5+(view.cy-h*.5)*k,r:view.r*k};
    };
    const shared=[];
    let mx=Math.min(42,w*.078),my=Math.min(48,h*.122);
    for(let i=0;i<curve.length;i+=10){
      const point=curve[i].pos;
      const from=Geo.project(point,a),to=Geo.project(point,b);
      const dx=Math.min(from.x,w-from.x,to.x,w-to.x),dy=Math.min(from.y,h-from.y,to.y,h-to.y);
      if(dx<0||dy<0||Math.min(from.z,to.z)<-1e-7)continue;
      mx=Math.min(mx,dx);my=Math.min(my,dy);
      shared.push(point);
    }
    let turn=OrbitDuet.between(a,b);
    if(!shared.length)return pull?t=>widen(turn(t),t):turn;
    if(Geo.dot(a.front,b.front)<0&&Geo.norm(Geo.cross(a.front,b.front))<1e-7){
      // Two antipodal cameras share an entire horizon. Travel through the
      // side containing the primary route, not the hidden half of the globe.
      const mid=shared[Math.floor(shared.length/2)];
      const front=Geo.unit(Geo.add(mid,Geo.scale(a.front,-Geo.dot(mid,a.front))));
      const lens={...turn(.5),...Geo.viewAt(Geo.coords(front))};
      const first=OrbitDuet.between(a,lens),last=OrbitDuet.between(lens,b);
      turn=t=>t<.5?first(t*2):last(t*2-1);
    }
    const cap=(v,max,k)=>{
      if(k<=0||v>=max+k)return Math.min(v,max);
      if(v<=max-k)return v;
      return max-(max+k-v)**2/(4*k);
    };
    return t=>{
      const view=widen(turn(t),t);
      if(t<=0||t>=1)return view;
      let x0=2,x1=-2,y0=2,y1=-2;
      for(const point of shared){
        const x=Geo.dot(point,view.right),y=-Geo.dot(point,view.up);
        x0=Math.min(x0,x);x1=Math.max(x1,x);
        y0=Math.min(y0,y);y1=Math.max(y1,y);
      }
      // Ease through the safe bounds, returning to the exact requested pose.
      const bend=Math.min(14,mx,my)*(4*t*(1-t))**2;
      const max=Math.min((w-2*mx)/Math.max(.0001,x1-x0),(h-2*my)/Math.max(.0001,y1-y0));
      const r=cap(view.r,max,Math.min(bend,max*.08));
      const pin=(v,lo,hi)=>{
        const k=Math.min(bend,(hi-lo)*.5);
        return cap(-cap(-v,-lo,k),hi,k);
      };
      return {...view,r,cx:pin(view.cx,mx-r*x0,w-mx-r*x1),cy:pin(view.cy,my-r*y0,h-my-r*y1)};
    };
  }
  constructor(planet){
    this.p=planet;
    this.initial={from:planet.start,to:planet.end,flat:planet.flat,
      w:planet.w,h:planet.h,view:planet.manual?{...(planet.flight?.dest||planet.view)}:null};
    this.point=null;
    this.curve=null;
    this.trace=0;
    this.labelsKey='';
    const svg=tag=>document.createElementNS('http://www.w3.org/2000/svg',tag);
    const html=(tag,cls)=>{
      const e=document.createElement(tag);e.className=cls;return e;
    };
    const layer=this.layer=html('div','duet-layer');
    layer.setAttribute('aria-hidden','true');
    const veil=svg('svg');
    veil.setAttribute('class','route-layer duet-paths');
    veil.setAttribute('width','100%');veil.setAttribute('height','100%');
    this.shadow=svg('path');this.shadow.setAttribute('class','duet-shadow');
    this.track=svg('path');this.track.setAttribute('class','duet-track');
    this.links=svg('path');this.links.setAttribute('class','duet-links');
    veil.append(this.shadow,this.track,this.links);layer.append(veil);
    this.marker=html('div','duet-mark');this.marker.hidden=true;
    this.marker.append(html('i','duet-diamond'));
    layer.append(this.marker);
    this.tags=['origin','active','target'].map(role=>{
      const el=html('div','duet-tag'),name=html('span','duet-name');
      el.dataset.role=role;el.append(name);layer.append(el);
      return {el,name,w:0,h:0,anchor:-1};
    });
    planet.root.append(layer);
  }
  static same(a,b){
    return a?.lat===b?.lat&&a?.lon===b?.lon;
  }
  set(candidate,motion){
    const p=this.p;
    const point=Geo.valid(candidate)?{lat:candidate.lat,lon:candidate.lon,
      name:String(candidate.name||'候选'),code:String(candidate.code||'')}:null;
    const changed=!OrbitDuet.same(point,this.point);
    const refresh=changed||point?.name!==this.point?.name||point?.code!==this.point?.code;
    this.point=point;
    if(!p.root.dataset.duet||changed)p.root.dataset.duet=point?'candidate':'single';
    if(changed){
      this.trace=0;
      this.rebuild();
      if(point&&motion&&this.canTrace())this.trace=performance.now();
      this.tags[2].anchor=-1;
    }else if(refresh)p.invalidate('overlay');
    return changed;
  }
  rebuild(){
    const p=this.p;
    this.origin=p.start;
    this.circle=this.point?Geo.circle(p.start,this.point):null;
    if(!this.circle||this.circle.km<=.1)this.trace=0;
    this.curve=this.circle?p.sampleRoute(this.circle,OrbitDuet.lift(this.circle,true)):null;
  }
  canTrace(){
    const p=this.p;
    return this.circle?.km>.1&&p.moving&&p.root.dataset.ready&&!p.suspended&&!document.hidden;
  }
  view(){
    const p=this.p;
    if(!OrbitDuet.same(this.origin,p.start))this.rebuild();
    return OrbitDuet.camera(p.w,p.h,p.flat,this.circle?[p.circle,this.circle]:[p.circle]);
  }
  restore(){
    const p=this.p,{view,from,to,w,h,flat}=this.initial;
    if(!view||!w||!h||flat!==p.flat||!OrbitDuet.same(from,p.start)||!OrbitDuet.same(to,p.end))return null;
    const x=p.w/w,y=p.h/h;
    return {...view,cx:view.cx*x,cy:view.cy*y,r:view.r*Math.min(x,y)};
  }
  remove(){
    this.trace=0;
    const p=this.p;
    delete p.root.dataset.duet;
    for(const el of p.markers){
      el.removeAttribute('data-compact');el.removeAttribute('data-joined');
    }
    this.layer.remove();
  }
  drawTrack(){
    const p=this.p;
    let d='';
    if(this.curve&&this.circle.km>.1){
      let t=1;
      if(this.trace){
        if(this.canTrace()){
          const duration=Math.max(310,(p.flight?.ms||0)-50);
          const fraction=Geo.clamp((performance.now()-this.trace)/duration,0,1);
          t=1-Math.pow(1-fraction,2.2);
        }
        if(t<1)p.invalidate('trace');else this.trace=0;
      }
      d=p.routePath(this.curve,t);
    }
    if(this.track.getAttribute('d')!==d){
      this.track.setAttribute('d',d);this.shadow.setAttribute('d',d);
    }
  }
  draw(points){
    const p=this.p;
    if(!OrbitDuet.same(this.origin,p.start))this.rebuild();
    this.drawTrack();
    const all=[...points,this.point?p.project(this.point):null];
    const visible=all.map(q=>!!(q?.visible&&q.x>=0&&q.x<=p.w&&q.y>=0&&q.y<=p.h));
    const pins=[...p.markers,this.marker];
    this.marker.hidden=!visible[2];
    if(visible[2])this.marker.style.transform='translate3d('+all[2].x.toFixed(2)+'px,'+all[2].y.toFixed(2)+'px,0)';
    for(let i=0;i<3;i++){
      const other=all.filter((q,j)=>visible[i]&&visible[j]&&i!==j);
      const gap=other.reduce((min,q)=>Math.min(min,Math.hypot(q.x-all[i].x,q.y-all[i].y)),Infinity);
      pins[i].toggleAttribute('data-compact',gap<23);
      pins[i].toggleAttribute('data-joined',gap<7);
    }
    this.caption(all,visible);
  }
  caption(all,visible){
    const p=this.p,w=p.w,h=p.h;
    const names=[String(p.start.name||'起点'),p.end?String(p.end.name||'当前'):'',this.point?.name||''];
    const key=JSON.stringify([w,h,...names]);
    if(this.labelsKey!==key){
      this.labelsKey=key;
      this.layer.toggleAttribute('data-small',w<300||h<185);
      this.tags.forEach((tag,i)=>{
        if(tag.name.textContent!==names[i])tag.name.textContent=names[i];
      });
      // Layout is read once per resize or name change, never on each frame.
      for(const tag of this.tags){tag.w=tag.el.offsetWidth;tag.h=tag.el.offsetHeight}
    }
    const pins=all.filter((q,i)=>visible[i]),placed=[],arcs=[];
    for(const curve of [p.curve,this.curve]){
      if(!curve)continue;
      for(let i=8;i<curve.length-1;i+=8){
        const pt=curve[i],q=p.flat?Geo.projectFlat(pt.loc,p.view):Geo.project(pt.pos,p.view);
        if(q.visible)arcs.push(q);
      }
    }
    const edge=Math.min(34,Math.max(6,h*.062));
    const plan=[];
    this.tags.forEach((tag,i)=>{
      const q=all[i];
      // At one shared location a repeated place name needs just one tag.
      const show=visible[i]&&!all.some((a,j)=>j<i&&visible[j]&&names[j]===names[i]&&
        Math.hypot(a.x-q.x,a.y-q.y)<2);
      tag.el.style.visibility=show?'visible':'hidden';
      if(!show){tag.rect=null;return}
      const {x,y}=q,a=tag.w,b=tag.h;
      const options=[];
      const trial=(u,v,id,penalty)=>{
        const left=Geo.clamp(u,5,w-a-5),top=Geo.clamp(v,edge,h-b-edge),right=left+a,bottom=top+b;
        let cost=penalty+.46*(Math.abs(left-u)+Math.abs(top-v));
        if(id===tag.anchor)cost-=7;
        const inside=(pt,k)=>pt.x>left-k&&pt.x<right+k&&pt.y>top-k&&pt.y<bottom+k;
        for(const pin of pins)if(inside(pin,12))cost+=1200;
        for(const pt of arcs)if(inside(pt,2))cost+=7;
        options.push({left,top,right,bottom,id,cost:Math.max(0,cost+7)});
      };
      const gap=h<145?13:17;
      for(let k=0;k<2;k++){
        const padding=gap+k*(b+5),base=k*34;
        trial(x-a*.5,y+padding,k*8,base+(i===2?9:0));
        trial(x-a*.5,y-b-padding,k*8+1,base+(i===2?0:9));
        trial(x+padding,y-b*.5,k*8+2,base+13);
        trial(x-a-padding,y-b*.5,k*8+3,base+13);
        for(let j=0;j<4;j++){
          trial(x+(j%2?13:-13-a),j<2?y+padding-5:y-b-padding+5,k*8+4+j,base+18);
        }
      }
      // The smallest phone layout may have three long names at one point.
      // Add edge positions so that the search can move the first two tags
      // out of the way for a third, without placing a tag over a pin.
      if(w<430||h<220){
        let id=16;
        for(const u of [5,(w-a)/2,w-a-5])for(const v of [edge,(h-b)/2,h-b-edge]){
          trial(u,v,id++,56+.28*Math.hypot(u+a*.5-x,v+b*.5-y));
        }
      }
      options.sort((a,b)=>a.cost-b.cost);
      plan.push({x,y,tag,options});
    });
    // Search at most three sorted lists. A low-cost solution immediately
    // prunes the rest. Each tag stays at its previous anchor when possible.
    let best=null,limit=Infinity;
    const solve=cost=>{
      const i=placed.length;
      if(i===plan.length){limit=cost;best=placed.slice();return}
      for(const box of plan[i].options){
        const score=cost+box.cost;
        if(score>=limit)break;
        if(placed.some(q=>q.left<box.right+5&&q.right>box.left-5&&q.top<box.bottom+5&&q.bottom>box.top-5))continue;
        placed.push(box);solve(score);placed.pop();
      }
    };
    solve(0);
    let leaders='';
    plan.forEach(({x,y,tag,options},i)=>{
      const winner=best?.[i]||options[0];
      const {left,top,right,bottom}=winner;
      tag.anchor=winner.id;
      tag.rect=winner;
      tag.el.style.transform='translate3d('+left.toFixed(2)+'px,'+top.toFixed(2)+'px,0)';
      const tx=Geo.clamp(x,left+2,right-2),ty=Geo.clamp(y,top+2,bottom-2);
      const gap=Math.hypot(tx-x,ty-y);
      if(gap>23){
        leaders+='M'+(x+10*(tx-x)/gap).toFixed(2)+' '+(y+10*(ty-y)/gap).toFixed(2)+'L'+
          tx.toFixed(2)+' '+ty.toFixed(2);
      }
    });
    if(this.links.getAttribute('d')!==leaders)this.links.setAttribute('d',leaders);
  }
}
