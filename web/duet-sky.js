// Spherical orthographic ray tracing with real equirectangular Earth imagery.
// NASA Earth Observatory / GSFC. Full credits in earth/SOURCES.md.
'use strict';
(() => {
const RAD=Math.PI/180,TAU=Math.PI*2;
const vs='attribute vec2 pos;void main(){gl_Position=vec4(pos,0.,1.);}';
const fs=`precision highp float;
uniform sampler2D nightTex;
uniform sampler2D dayTex;
uniform sampler2D cloudTex;
uniform vec4 frame;
uniform vec4 cam;
uniform vec4 effect;
uniform vec4 basis; // projected orbital basis, inverse opening and depth factor
uniform vec3 connection;
uniform vec3 touchOrbit; // dust phase, short pulse intensity, lane
uniform vec4 moons; // projected companion centres, once per frame
uniform vec4 inclination; // sin/cos tilt and companion depth signs
const float PI=3.14159265;
float sat(float x){return clamp(x,0.0,1.0);}
float sq(float x){return x*x;}
float gauss(float d,float w){return exp(-sq(d/w));}
// Saturn-like scattering: one inclined plane, two populations either side of the gap.
// Disk radiance comes from sun direction, occlusion and particle density. No emissive lines.
float rnd(vec2 v){
 vec3 h=fract(vec3(v.xyx)*vec3(.1031,.1030,.0973));
 h+=dot(h,h.yzx+33.33);
 return fract((h.x+h.y)*h.z);
}
float n2(vec2 v){
 vec2 i=floor(v),b=fract(v); b=b*b*(3.-2.*b);
 return mix(mix(rnd(i),rnd(i+vec2(1.,0.)),b.x),mix(rnd(i+vec2(0.,1.)),rnd(i+vec2(1.)),b.x),b.y);
}
float belt(float x,float u,float v,float edge){return smoothstep(u-edge,u+edge,x)*(1.-smoothstep(v-edge,v+edge,x));}
vec4 ringDust(vec2 p,float mask){
 if(effect.w<.0005)return vec4(0.);
 vec2 ray=vec2(dot(p,basis.xy),dot(p,vec2(-basis.y,basis.x))*basis.z);
 float radius=length(ray);
 if(radius<1.08||radius>1.59||(ray.y<0.&&mask>=1.))return vec4(0.);
 float d=(radius-1.164)/.317;
 vec2 radial=ray/radius;
 float z=ray.y*basis.w;
 vec3 pos=vec3(p,z);
 vec3 sunDir=normalize(vec3(-.63,-.83,-.61));
 float occlusion=dot(pos,sunDir);
 float distance2=dot(pos,pos)-sq(min(0.,occlusion));
 float shade=mix(.22,1.,smoothstep(.74,1.08,distance2));
 float edgePx=clamp(cam.w*(3.6+4.8*abs(ray.y)),.009,.081);
 float grain=n2(vec2(d*45.,4.));
 float density=.103*belt(d,-.11,1.15,.19);
 density+=.28*belt(d,-.01,.224,.07)+.21*belt(d,.224,.56,.04)+.23*belt(d,.31,.54,.045);
 density+=.18*belt(d,.65,.99,.02)+.19*belt(d,.68,.896,.03);
 density*=1.-.93*belt(d,.561,.647,edgePx*.47);
 density*=1.-.86*belt(d,.203,.229,edgePx*.42);
 density*=1.-.89*belt(d,.871,.904,edgePx*.48);
 density*=.698+.217*grain+.197*n2(vec2(d*21.,1.65));
 // Rotate the radial vector directly, keeping the original Keplerian drift.
 float angular=touchOrbit.x+cam.z*.029*pow(1.15/radius,1.5);
 vec2 flow=radial*cos(angular)+vec2(radial.y,-radial.x)*sin(angular);
 float wake=n2(flow*18.+vec2(d*7.5));
 float crystal=n2(flow*92.+d*42.); 
 float speck=n2(flow*236.+d*75.);
 density*=.62+.24*wake+.26*crystal+.22*speck;
 float lean=smoothstep(-1.19,1.08,-p.x);
 float frost=smoothstep(.57,.68,d);
 float lit=(.36+.53*lean+.10*abs(radial.x)+.16*abs(ray.x))*shade;
 vec3 fine=mix(vec3(.79,.678,.694),vec3(.35,.62,.83),frost);
 vec3 tint=mix(fine,vec3(1.,.94,.92),.25+.29*grain);
 // A momentary change in the colour of the grains, not a luminous hoop.
 float lane=mix(frost,1.-frost,touchOrbit.z);
 vec3 ice=mix(vec3(.26,1.,1.),vec3(.82,.58,1.),touchOrbit.z);
 float glint=touchOrbit.y*lane*(.18+.67*crystal);
 tint=mix(tint,ice,glint)* (1.+.78*glint);
 tint=mix(tint,vec3(.71,.58,.42),.58*effect.z);
 float boost=sq(sq(sq(radial.x)));
 float particulate=pow(sat((speck+crystal)*.65),5.);
 tint*=.87+particulate*.29+.08*boost;
 tint*=mix(vec3(1.10,.99,.91),vec3(.73,.85,1.),smoothstep(-1.4,1.0,p.x));
 float alpha=sat(density*(.76+.32*boost))*((ray.y<0.)?1.-mask:1.);
 alpha*=effect.w;
 return vec4(tint*lit*alpha,alpha);
}
vec4 satellite(vec2 p,vec2 center,float which){

 float active=mix(effect.x,effect.y,which);
 float size=mix(.083,.09,which)*(.95+.18*active);
 vec2 v=(p-center)/size;
 float rad=length(v);
 if(rad>1.56)return vec4(0.);
 float edge=clamp(cam.w/size,.009,.26);
 float occ=1.-smoothstep(1.-edge,1.+edge,rad);
 float z=sqrt(max(0.,1.-dot(v,v)));
 vec3 n=vec3(v,z);
 vec3 incident=normalize(vec3(-.59,-.78,.28));
 float nl=dot(n,incident);
 vec2 uv=v+vec2(cam.z*.013*(1.-which*.5),which*5.+z*.34);
 float mineral=.43*n2(uv*4.)+.31*n2(uv*11.)+.26*n2(uv*23.);
 vec3 ice=mix(vec3(.18,.68,.92),vec3(.59,.42,.88),which);
 ice=mix(ice,vec3(1.,.59,.27),effect.z);
 vec3 land=mix(ice,vec3(.99,.97,.91),sat(mineral-.34)*.58);
 float rough=.63+mineral*.64;
 vec3 surface=land*rough*(.13+.83*smoothstep(-.21,.89,nl));
 surface+=.17*ice*sq(1.-z)+vec3(.7,.73,.84)*.60*pow(max(0.,nl),6.);
 surface+=ice*(.095+.13*active)*smoothstep(.2,.92,dot(n,vec3(-sign(center.x),.1,0.)));
 surface+=vec3(1.,1.,1.)*pow(1.-z,3.)*(.11+sat(nl)*.41);
 float alpha=occ+.19*gauss(rad,1.08)*(1.-occ);
 return vec4(surface*occ,alpha);
}
void main(){
 vec2 p=vec2(gl_FragCoord.x-frame.x,frame.w-gl_FragCoord.y-frame.y)/frame.z;
 float r=length(p);
 // Both the atmospheric skirt and lens flare are below one 8-bit step here.
 if(r>2.2){gl_FragColor=vec4(0.);return;}
 float aa=max(.0005,cam.w*.65);
 float a=1.-smoothstep(1.-aa,1.+aa,r);
 vec2 sun=vec2(-.542,-.840);
 vec3 sunTint=vec3(.25,.59,1.);
 vec3 violet=vec3(.31,.185,.96);
 float sunSide=sat(.5+.5*dot(p,sun)/max(r,.001));
 float rim=max(r-1.,0.);
 float g=exp(-rim*4.8);
 vec3 atmosphere=(mix(violet,sunTint,sunSide)*(.247*g+.32*exp(-rim*21.))+
   vec3(.18,.42,1.)*.34*exp(-rim*80.))*(.38+.62*sunSide);
 vec3 rgb=atmosphere*(1.-a);
 if(r<1.+aa){
  float z=sqrt(max(0.,1.-r*r));
  vec3 n=vec3(p.x,-p.y,z);
  float lat=asin(clamp(n.y*inclination.y+z*inclination.x,-.99999,.99999));
  float lon=atan(n.x,z*inclination.y-n.y*inclination.x)+cam.x;
  vec2 uv=vec2(lon/(2.*PI)+.5,.5-lat/PI);
  float pole=(1.-smoothstep(.0,.145,uv.y));
  vec3 ground=texture2D(dayTex,uv).rgb;
  ground=mix(ground,vec3(.38,.56,.72),pole);
  vec3 night=texture2D(nightTex,uv).rgb;
  float cloud=mix(texture2D(cloudTex,uv+vec2(.012+cam.z*.00008,0.)).r,.54,pole);
  float detail=texture2D(cloudTex,uv*vec2(3.0,2.)+vec2(cam.z*.00016,.08)).r;
  cloud=clamp(cloud*(.74+.54*detail),0.,1.);
  float light=dot(vec3(n.xy,z),vec3(-.508,.771,-.393));
  float land=smoothstep(-.016,.107,ground.g-ground.b*.72);
  float glint=pow(sat(light+.41),7.)*(1.-land);
  float dawn=smoothstep(-.26,.39,light);
  float lit=sat(light+.23);
  float edge=1.-z;
  vec3 seas=mix(vec3(.005,.045,.17),vec3(.03,.285,.615),lit);
  vec3 earth=mix(seas*(.52+.70*ground.b),vec3(.03,.14,.30)+ground*vec3(.39,.78,1.51),land);
  earth*=.42+.93*lit;
  vec3 ice=vec3(.008,.026,.078)+night.b*vec3(.096,.35,.76)+vec3(.02,.055,.086)*land;
  float city=max(night.r-night.b*.5-.014,0.);
  float glitter=pow(city,.73);
  ice+=vec3(2.7,1.48,.48)*glitter+vec3(.3,.42,.51)*sq(city);
  vec3 surface=mix(ice,earth,dawn*.94);
  surface+=vec3(.21,.52,.85)*glint*.67;
  surface=mix(surface,vec3(.74,.89,1.0)*(.28+.97*lit),cloud*(.23+.91*dawn));
  surface+=vec3(.043,.26,.78)*(.14+.83*sunSide)*pow(edge,1.35);
  surface+=vec3(.20,.25,1.)*.24*pow(edge,2.)*(1.-sunSide);
  surface+=vec3(.015,.08,.26)*pow(sat(1.-abs(light+.026)),5.);
  rgb+=a*surface;
 }
 rgb+=mix(vec3(.28,.34,1.),vec3(.5,.95,1.),sunSide)*(.54*gauss(r-1.,aa*2.3)+.46*gauss(r-.998,.012))*(.48+.59*sunSide);
 vec2 delta=p-sun;
 float dist=length(delta);
 rgb+=vec3(.29,.69,1.)*(.34*gauss(dist,.285)+.65*gauss(dist,.098)+.61*gauss(dist,.02));
 rgb+=vec3(.23,.56,.89)*(.27*gauss(delta.x,.44)*gauss(delta.y,.0036)+.10*gauss(delta.x,.81)*gauss(delta.y,.013));
 // An inclined, non-emissive particulate disk casts its shadow onto the globe.
 vec4 ring=ringDust(p,a);
 float alpha=max(a,max(rgb.r,max(rgb.g,rgb.b))*.82);
 if(a>.01&&effect.w>.0005){
  float z=sqrt(max(0.,1.-dot(p,p)));
  vec3 sun=normalize(vec3(-.56,-.83,-.37));
  vec3 normal=vec3(-basis.y,basis.x,-1./(basis.z*basis.w));
  float hit=-dot(vec3(p,z),normal)/dot(sun,normal);
  float occ=length(vec3(p,z)+sun*hit);
  rgb*=1.-.47*effect.w*belt(occ,1.17,1.47,.058)*smoothstep(0.,.05,hit);
 }
 ring.rgb=mix(ring.rgb,vec3(.96,.52,.12)*ring.a,connection.z*.74);
 rgb=rgb*(1.-ring.a)+ring.rgb;alpha+=ring.a*(1.-alpha);
 vec4 m0=satellite(p,moons.xy,0.),m1=satellite(p,moons.zw,1.);
 m0*=connection.x;m1*=connection.y;
 if(inclination.z<0.)m0*=1.-a;
 if(inclination.w<0.)m1*=1.-a;
 rgb=rgb*(1.-m0.a)+m0.rgb;rgb=rgb*(1.-m1.a)+m1.rgb;
 alpha+=max(m0.a,m1.a)*(1.-alpha);
 gl_FragColor=vec4(rgb,alpha);
}`;
function prng(seed){return ()=>((seed=(Math.imul(1664525,seed)+1013904223)>>>0)/4294967296)}
const clamp=x=>Math.max(0,Math.min(1,x));
const lerp=(a,b,t)=>a+(b-a)*t;
const smooth=a=>a*a*(3-2*a);
// The nebula is independent of the camera. Reuse a small, soft texture across
// reopens, and skip even the starfield pass when a window emits duplicate resizes.
const stars=new WeakMap();
let skyTile;
function nebula(){
 const rr=prng(729);
 const size=512,data=new Float32Array(size*size);
 for(let i=0;i<data.length;i++)data[i]=rr();
 function noise(x,y){
   const a=Math.floor(x),b=Math.floor(y),p=smooth(x-a),q=smooth(y-b);
   const i=(b&511)*size+(a&511),j=((b+1)&511)*size+(a&511);
   return lerp(lerp(data[i],data[i+1]||0,p),lerp(data[j],data[j+1]||0,p),q)
 }
 const small=document.createElement('canvas');
 const w=small.width=320,h=small.height=236;
 const c=small.getContext('2d'),im=c.createImageData(w,h),buf=im.data;
 for(let y=0,i=0;y<h;y++)for(let x=0;x<w;x++,i+=4){
   const u=x/w,v=y/h;
   let x0=u*3+29,y0=v*2+83;
   const gx=noise(x0*1.4,y0*1.7)-.5,gy=noise(x0*2,y0)-.5;
   let f=0,k=.55;
   for(let j=0;j<7;j++){f+=k*noise(x0+gx*1.4,y0+gy*.83);x0=x0*2.03+.5;y0=y0*2.12+.09;k*=.51}
   const fog=Math.pow(Math.max(0,f-.181),2.42);
   const cloud=Math.exp(-Math.pow((v-.91+.83*u+gy*.42+gx*.3)/.28,2));
   const g=Math.exp(-((u-.60)**2*5+(v-.42)**2*8)),violet=smooth(clamp((u-.52)*2.4+gy*.41));
   const band=(.26*g+.16+.89*cloud)*fog;
   const base=rr()*1.9,edge=1-.76*Math.pow(v,3.);
   buf[i]=3+base+g*3+band*(24+violet*90)*edge;
   buf[i+1]=7+base+g*8+band*(83-violet*49)*edge;
   buf[i+2]=18+base+g*18+band*(168+violet*42)*edge;buf[i+3]=255;
 }
 c.putImageData(im,0,0);
 return small;
}
function paintSpace(canvas,W,H,dpr){
 if(!(W>0&&H>0&&dpr>0))return;
 const w=Math.round(W*dpr),h=Math.round(H*dpr);
 const key=W+'x'+H+'@'+dpr;
 if(stars.get(canvas)===key&&canvas.width===w&&canvas.height===h)return;
 const ctx=canvas.getContext('2d',{alpha:false});
 if(!ctx)return;
 if(!skyTile)skyTile=nebula();
 canvas.width=w;canvas.height=h;
 ctx.setTransform(w/W,0,0,h/H,0,0);
 ctx.drawImage(skyTile,0,0,W,H);
 const rr=prng(86419);
 for(let i=0;i<Math.min(7500,W*H/410);i++){
  const x=rr()*W,y=rr()*H,p=rr()**6,s=(.24+.85*p)*(1+W/7000);
  ctx.fillStyle='rgba('+(rr()>.65?'181,212,255':'230,234,255')+','+((.19+.7*p)*(.22+.78*rr()))+')';
  ctx.beginPath();ctx.arc(x,y,s,0,TAU);ctx.fill();
  if(p>.94&&rr()>.63){
   let grd=ctx.createRadialGradient(x,y,.2,x,y,6.7*s);grd.addColorStop(0,'#f0ffffa1');grd.addColorStop(.15,'#82caff49');grd.addColorStop(1,'#557aff00');
   ctx.fillStyle=grd;ctx.fillRect(x-s*7,y-s*7,s*14,s*14);
   ctx.fillStyle='rgba(178,221,255,.31)';ctx.fillRect(x-s*3,y-.25,s*6,.5);ctx.fillRect(x-.25,y-s*4,.5,s*8)
  }
 }
 stars.set(canvas,key);
}
function point(x,y,phi,lat,lon){
 const a=(lon-phi)*RAD,b=lat*RAD,t=y*RAD;
 const z=Math.cos(b)*Math.cos(a);
 return [Math.cos(b)*Math.sin(a),z*Math.sin(t)-Math.sin(b)*Math.cos(t),z*Math.cos(t)+Math.sin(b)*Math.sin(t)]
}
function ell(r,a){
 let u=r[1]*Math.cos(a),v=r[1]*r[2]*Math.sin(a),s=Math.sin(r[0]),c=Math.cos(r[0]);
 return [u*c-v*s,v*c+u*s,Math.sin(a)]
}
// A canvas has at most one live or pending renderer. A late image decode
// from an earlier WebView mount must never upload into a restored context.
const owners=new WeakMap();
function dispose(canvas){owners.get(canvas)?.()}
async function init(c,{signal}={}){
 dispose(c);
 if(signal?.aborted)throw new DOMException('Closed','AbortError');
 const gl=c.getContext('webgl2',{alpha:true,premultipliedAlpha:true,antialias:false,
   depth:false,stencil:false,preserveDrawingBuffer:false,powerPreference:'low-power'});
 if(!gl||gl.isContextLost())throw Error('WebGL2 unavailable');
 const textures=[],images=[],shaders=[];
 let program,buffer,closed=false,ready=false,abortInit,timeout;
 const interrupted=new Promise((resolve,reject)=>{abortInit=reject});
 function release(){
   if(closed)return;
   closed=true;
   owners.delete(c);
   c.removeEventListener('webglcontextlost',lost);
   signal?.removeEventListener('abort',release);
   clearTimeout(timeout);
   if(!ready)abortInit(new DOMException('Interrupted','AbortError'));
   for(const im of images){
     im.onload=im.onerror=null;
     if(!im.complete)im.removeAttribute('src')
   }
   images.length=0;
   if(gl.isContextLost())return;
   for(const texture of textures)gl.deleteTexture(texture);
   if(buffer)gl.deleteBuffer(buffer);
   for(const sh of shaders)gl.deleteShader(sh);
   if(program){gl.useProgram(null);gl.deleteProgram(program)}
   textures.length=shaders.length=0;
   program=buffer=null;
   // Release the large color surface even if a WebView keeps the detached
   // canvas alive for a transition or a pending bridge callback.
   if(c.width>1)c.width=1;
   if(c.height>1)c.height=1
 }
 function lost(e){e.preventDefault();release()}
 function check(){
   if(closed||gl.isContextLost())throw new DOMException('Context interrupted','AbortError')
 }
 owners.set(c,release);
 c.addEventListener('webglcontextlost',lost);
 signal?.addEventListener('abort',release,{once:true});
 function decode(name){
   const im=new Image();
   images.push(im);
   im.decoding='async';
   return new Promise((resolve,reject)=>{
     im.onerror=()=>reject(Error('Unreadable Earth map: '+name));
     im.onload=async()=>{
       try{if(im.decode)await im.decode()}catch{/* Some WebViews reject decode after load. */}
       if(im.naturalWidth&&im.naturalHeight)resolve(im);
       else reject(Error('Empty Earth map: '+name))
     };
     im.src=(window.OrbitBridge?'':'earth/')+name+'.jpg'
   })
 }
 function shader(kind,source){
   const sh=gl.createShader(kind);
   if(!sh)throw Error('Shader allocation failed');
   shaders.push(sh);
   gl.shaderSource(sh,source);gl.compileShader(sh);gl.attachShader(program,sh)
 }
 function link(){
   program=gl.createProgram();
   if(!program)throw Error('Program allocation failed');
   shader(gl.VERTEX_SHADER,vs);shader(gl.FRAGMENT_SHADER,fs);
   gl.linkProgram(program);
   // Let ANGLE compile while Earth images decode. Polling KHR completion
   // during a rapid close/reopen can queue checks for a deleted program.
   gl.flush()
 }
 function bind(){
   check();
   if(!gl.getProgramParameter(program,gl.LINK_STATUS)){
     throw Error(gl.getProgramInfoLog(program)||shaders.map(sh=>gl.getShaderInfoLog(sh)).join(' '))
   }
   for(const sh of shaders){gl.detachShader(program,sh);gl.deleteShader(sh)}
   shaders.length=0
 }
 async function upload(im,i,cap){
   let source=im;
   const width=Math.min(cap,im.naturalWidth),height=Math.round(im.naturalHeight*width/im.naturalWidth);
   try{
     if(width<im.naturalWidth){
       if(window.createImageBitmap){
         try{source=await createImageBitmap(im,{resizeWidth:width,resizeHeight:height,resizeQuality:'high'})}
         catch{/* Support WebViews without bitmap resampling. */}
       }
       check();
       if(source===im){
         source=document.createElement('canvas');
         source.width=width;source.height=height;
         source.getContext('2d').drawImage(im,0,0,width,height)
       }
     }
     check();
     const tx=gl.createTexture();
     if(!tx)throw Error('Earth texture allocation failed');
     textures.push(tx);
     gl.activeTexture(gl.TEXTURE0+i);gl.bindTexture(gl.TEXTURE_2D,tx);
     gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_WRAP_S,gl.REPEAT);
     gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_WRAP_T,gl.CLAMP_TO_EDGE);
     gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_MIN_FILTER,gl.LINEAR_MIPMAP_LINEAR);
     gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_MAG_FILTER,gl.LINEAR);
     gl.texImage2D(gl.TEXTURE_2D,0,gl.RGBA,gl.RGBA,gl.UNSIGNED_BYTE,source);
     gl.generateMipmap(gl.TEXTURE_2D);
     const code=gl.getError();
     if(code!==gl.NO_ERROR)throw Error('Earth map upload failed ('+code+')')
   }finally{
     if(source!==im){
       if(source.close)source.close();
       else source.width=source.height=0
     }
   }
 }
 async function build(){
   const hardwareMax=gl.getParameter(gl.MAX_TEXTURE_SIZE);
   const mobile=!!window.OrbitBridge;
   const h=Math.min(2,window.devicePixelRatio||1)*window.innerHeight;
   // A 5400-wide map costs >74 MiB including its mip chain. Keep at
   // least a full circumference of samples for a normal-size globe.
   const cap=Math.min(hardwareMax,mobile?2048:h>1680?4096:3072);
   link();
   await Promise.all(['night','day','clouds'].map(async(name,i)=>{
     const image=await decode(name);
     check();
     await upload(image,i,cap);
     image.onload=image.onerror=null
   }));
   check();images.length=0;bind();
   gl.useProgram(program);
   const loc=name=>gl.getUniformLocation(program,name);
   ['nightTex','dayTex','cloudTex'].forEach((n,i)=>gl.uniform1i(loc(n),i));
   const at=gl.getAttribLocation(program,'pos');
   buffer=gl.createBuffer();
   if(!buffer||at<0)throw Error('Projection unavailable');
   gl.bindBuffer(gl.ARRAY_BUFFER,buffer);
   gl.bufferData(gl.ARRAY_BUFFER,new Float32Array([-1,-1,3,-1,-1,3]),gl.STATIC_DRAW);
   gl.enableVertexAttribArray(at);gl.vertexAttribPointer(at,2,gl.FLOAT,false,0,0);
   if(gl.getError()!==gl.NO_ERROR)throw Error('Earth projection unavailable');
   const status=loc('connection'),touch=loc('touchOrbit');
   const [frame,cam,fx,basis,moons,inclination]=['frame','cam','effect','basis','moons','inclination'].map(loc);
   // Exact still-frame caching for reduced motion and native status refreshes.
   // Do not retain the UI's mutable model or its nested orbit arrays.
   let last=null,viewportDirty=true;
   function render(m){
     if(closed||gl.isContextLost())return false;
     const {W,H,k,x,y,R,yaw,pitch,time,rings,focus,fail=0,dust=1,phoneLevel=1,deskLevel=1,amber=0,phase=0,glint=0,flashId=0}=m;
     const w=Math.round(W*k),h=Math.round(H*k);
     if(!(w>0&&h>0&&R>0))return false;
     const a=rings[0],b=rings[1];
     if(c.width!==w||c.height!==h){
       if(c.width!==w)c.width=w;
       if(c.height!==h)c.height=h;
       last=null;viewportDirty=true
     }
     if(time===0){
       const values=[w,h,k,x,y,R,yaw,pitch,focus,fail,dust,deskLevel,phoneLevel,amber,phase,glint,flashId,...a,...b];
       if(last&&values.every((v,i)=>v===last[i]))return true;
       last=values
     }else last=null;
     if(viewportDirty){gl.viewport(0,0,w,h);viewportDirty=false}
     const u=ell(a,a[3]),v=ell(b,b[3]),tilt=pitch*RAD;
     gl.uniform4f(frame,x*k,y*k,R*k,h);gl.uniform4f(cam,yaw*RAD,tilt,time,1/(R*k));
     gl.uniform3f(status,deskLevel,phoneLevel,amber);
     gl.uniform3f(touch,phase,glint,flashId);
     gl.uniform4f(fx,focus,1-focus,fail,dust);
     gl.uniform4f(basis,Math.cos(a[0]),Math.sin(a[0]),1/a[2],Math.sqrt(1-a[2]*a[2]));
     gl.uniform4f(moons,u[0],u[1],v[0],v[1]);
     gl.uniform4f(inclination,Math.sin(tilt),Math.cos(tilt),u[2],v[2]);
     gl.drawArrays(gl.TRIANGLES,0,3);
     return true
   }
   render.dispose=release;
   render.invalidate=()=>{last=null};
   return render
 }
 try{
   timeout=setTimeout(()=>abortInit(Error('Earth maps timed out')),5000);
   const render=await Promise.race([build(),interrupted]);
   check();ready=true;clearTimeout(timeout);abortInit=null;
   return render
 }catch(e){release();throw e}
}
window.DuetSky={init,dispose,point,ell,paintSpace,prng};
})();


