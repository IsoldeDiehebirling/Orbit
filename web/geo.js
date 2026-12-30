// Orthographic earth: east to the right, north up, (0°,0°) points toward +Z.
'use strict';
const Geo = (() => {
  const DEG=Math.PI/180, RAD=1/DEG;
  const clamp=(x,min,max)=>Math.max(min,Math.min(max,x));
  const wrap=x=>((x+180)%360+360)%360-180;
  const norm=v=>Math.hypot(...v);
  const dot=(a,b)=>a[0]*b[0]+a[1]*b[1]+a[2]*b[2];
  const scale=(v,k)=>v.map(x=>x*k);
  const add=(a,b)=>a.map((x,i)=>x+b[i]);
  const unit=v=>scale(v,1/(norm(v)||1));
  const cross=(a,b)=>[a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]];
  const sum=(a,b,t)=>add(scale(a,Math.cos(t)),scale(b,Math.sin(t)));
  const valid=p=>!!p&&Number.isFinite(p.lat)&&Number.isFinite(p.lon)&&Math.abs(p.lat)<=90&&Math.abs(p.lon)<=180;
  function vector(p){
    const a=p.lon*DEG,b=p.lat*DEG;
    return [Math.sin(a)*Math.cos(b),Math.sin(b),Math.cos(a)*Math.cos(b)];
  }
  function coords(v){return {lat:Math.asin(clamp(unit(v)[1],-1,1))*RAD,lon:wrap(Math.atan2(v[0],v[2])*RAD)}}
  function distance(a,b){
    const x=vector(a), y=vector(b);
    return 6371.0088*Math.atan2(norm(cross(x,y)),clamp(dot(x,y),-1,1));
  }
  function stableEast(p){
    return unit(cross(Math.abs(p[1])<.99999?[0,1,0]:[0,0,1],p));
  }
  function circle(a,b){
    const s=vector(a),d=vector(b),n=cross(s,d),length=norm(n);
    const angle=Math.atan2(length,clamp(dot(s,d),-1,1));
    // Exact antipodes have multiple shortest arcs. Pick a deterministic tangent.
    const tangent=length>1e-10?unit(cross(n,s)):stableEast(s);
    const at=t=>t<=0?s:t>=1?d:unit(sum(s,tangent,angle*t));
    const middle=at(.5), along=sum(tangent,scale(s,-1),angle*.5);
    return {s,d,angle,at,middle,along,km:angle*6371.0088};
  }
  function viewAt(p){
    const front=vector(p),right=stableEast(front);
    return {front,right,up:cross(front,right)};
  }
  function orthogonalize(front,up) {
    const z=unit(front),x=unit(cross(up,z));
    return {front:z,right:x,up:cross(z,x)};
  }
  function fit(c,w,h,editor=false){
    const half=c.angle*.5, sine=Math.sin(half),cosine=Math.cos(half);
    let right=c.along;
    let north=unit(cross(c.middle,right));
    // Orient north up when the connection goes east or west. Near meridional
    // routes keep a stable direction on the screen instead of flipping poles.
    if (north[1]<-.055 || (Math.abs(north[1])<=.055 && dot(right,stableEast(c.middle))<0)){
      right=scale(right,-1);north=scale(north,-1);
    }
    if(editor){
      const radius=Math.min(w,h)*.439;
      const tilt=clamp(.21+cosine*.30,.21,.51);
      return {...orthogonalize(sum(c.middle,north,-tilt),sum(north,c.middle,tilt)),cx:w*.5,cy:h*.515,r:radius};
    }
    const width=Math.min(w*.233/Math.max(.235,sine), w*.9);
    const r=Math.max(1,Math.min(width,.56*h/Math.max(.12,1-.865*cosine)));
    const peak=.105*h;
    const depth=clamp((1-.515*h/r)/Math.max(.001,cosine),.40,.88);
    const tilt=Math.asin(depth),roll=.085;
    const up=sum(north,c.middle,tilt);
    let f=orthogonalize(sum(c.middle,north,-tilt),sum(up,right,roll));
    return {...f,cx:w*.655,cy:peak+r,r};
  }
  function project(p,view){
    const dx=dot(p,view.right),dy=dot(p,view.up),z=dot(p,view.front);
    return {x:view.cx+view.r*dx,y:view.cy-view.r*dy,visible:z>=-1e-7 || dx*dx+dy*dy>1.0000001,z};
  }
  function pick(x,y,view){
    const rx=(x-view.cx)/view.r,uy=(view.cy-y)/view.r,d=1-rx*rx-uy*uy;
    if(d< -1e-8)return null;
    return coords(add(add(scale(view.right,rx),scale(view.up,uy)),scale(view.front,Math.sqrt(Math.max(0,d)))));
  }
  // Apply the inverse of the cursor's arcball rotation to the camera basis.
  function drag(view,x0,y0,x1,y1){
    function ball(x,y){
      const vx=(x-view.cx)/view.r,vy=(view.cy-y)/view.r;
      return unit([vx,vy,Math.sqrt(Math.max(.002,1-vx*vx-vy*vy))]);
    }
    const a=ball(x0,y0),b=ball(x1,y1),v=cross(b,a),s=norm(v);
    if(s<1e-8)return view;
    const axis=scale(v,1/s),cos=clamp(dot(a,b),-1,1);
    const basis=p=>add(add(scale(p,cos),scale(cross(axis,p),s)),scale(axis,dot(axis,p)*(1-cos)));
    const world=p=>add(add(scale(view.right,p[0]),scale(view.up,p[1])),scale(view.front,p[2]));
    return {...view,...orthogonalize(world(basis([0,0,1])),world(basis([0,1,0])))};
  }
  function turn(view,yaw,pitch){
    const f=sum(view.front,view.right,yaw),up=sum(view.up,f,-pitch);
    return {...view,...orthogonalize(sum(f,view.up,pitch),up)};
  }
  // Shortest rotation between two camera frames. Extract the largest quaternion
  // component first so that an exact 180 degree turn also has a stable axis.
  function between(a,b){
    const mix=t=>({cx:a.cx+(b.cx-a.cx)*t,cy:a.cy+(b.cy-a.cy)*t,r:a.r*Math.pow(b.r/a.r,t)});
    if(!a.front||!b.front)return mix;
    const m=[0,1,2].map(i=>[0,1,2].map(j=>b.right[i]*a.right[j]+b.up[i]*a.up[j]+b.front[i]*a.front[j]));
    const [[xx,xy,xz],[yx,yy,yz],[zx,zy,zz]]=m;
    const components=[1+xx-yy-zz,1+yy-xx-zz,1+zz-xx-yy,1+xx+yy+zz];
    const k=components.indexOf(Math.max(...components)),n=components[k];
    const q=[
      [n,xy+yx,xz+zx,zy-yz],
      [xy+yx,n,yz+zy,xz-zx],
      [xz+zx,yz+zy,n,yx-xy],
      [zy-yz,xz-zx,yx-xy,n]
    ][k];
    const v=q.slice(0,3),axis=scale(unit(v),q[3]<0?-1:1),angle=2*Math.atan2(norm(v),Math.abs(q[3]));
    return t=>{
      if(t<=0)return a;
      if(t>=1)return b;
      const c=Math.cos(t*angle),s=Math.sin(t*angle);
      const rotate=p=>add(add(scale(p,c),scale(cross(axis,p),s)),scale(axis,(1-c)*dot(axis,p)));
      return {...mix(t),right:rotate(a.right),up:rotate(a.up),front:rotate(a.front)};
    };
  }
  function mapRect(w,h){
    const r=Math.min(w*.478,h*.85);
    return {cx:w*.5,cy:h*.512,r};
  }
  function projectFlat(p,v){
    return {x:v.cx+v.r*p.lon/180,y:v.cy-v.r*p.lat/180,visible:true};
  }
  function pickFlat(x,y,v){
    const p={lon:(x-v.cx)/v.r*180,lat:(v.cy-y)/v.r*180};
    if(Math.abs(p.lat)>90+1e-9||Math.abs(p.lon)>180+1e-9)return null;
    return {lat:clamp(p.lat,-90,90),lon:clamp(p.lon,-180,180)};
  }
  return {DEG,RAD,clamp,wrap,valid,vector,coords,distance,unit,norm,dot,cross,scale,add,sum,
    circle,fit,project,pick,drag,turn,viewAt,orthogonalize,between,mapRect,projectFlat,pickFlat};
})();
if(typeof module!=='undefined')module.exports=Geo;
