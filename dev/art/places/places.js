function placeArt(code,dark=false,icon=false){
 const sheets={
 sea:[0,0,146,34,0],sfo:[1,3,246,51,0],nyc:[2,1,236,32,0],osa:[3,2,146,40,1],icn:[4,1,248,42,2],tpe:[5,0,148,35,2],
 lon:[6,3,152,37,0],fra:[0,2,142,29,0],par:[7,1,251,48,0],syd:[8,0,270,36,0],yyz:[4,1,231,38,0],yvr:[5,2,128,38,0],
 ams:[6,0,138,32,0],bkk:[1,1,252,42,0],kul:[8,3,138,49,2],del:[9,3,263,34,3],dxb:[2,2,140,36,0],mad:[1,0,272,38,3],
 sto:[7,2,142,41,0],zrh:[0,0,254,31,0],ist:[9,1,304,36,0],sao:[3,3,141,42,0],jnb:[9,2,253,32,2]
 };
 if(!Object.prototype.hasOwnProperty.call(sheets,code))return '';
 const [tone,noct,lightX,lightY,terrain]=sheets[code];
 const colors=[
 '4085df 86d3f9 fff4c0 83b8dd 5379ac 284977 152b5a 36bde5 236bc8 fffad7',
 '9e71c7 ff9a87 ffdf82 df7692 925079 623e73 37244d fcb186 c4547a fffcdf',
 '7555ae f389a2 ffc574 d16b94 894a92 4c387c 2a254e d48ab4 7257a2 fff6ae',
 '6d88eb b8d9ff fff3d8 b6aee7 8173b7 52498a 322e63 8bcffd 5e76d2 ff7268',
 '8f7cd6 f1a2bf ffd69b cd72a7 8d588f 564784 332a55 ffaf9f 8166c2 fffcd7',
 '269bc5 6ce5e0 fff6bf 6dbbae 4989a1 22647e 0b405b 4ad5bd 1485bb ffffd9',
 '5b97d9 b7dcf2 ffe7b1 8aa6c6 596c9e 304a7b 182c54 73b8d1 4678a2 fff6c4',
 '9584e6 f6b5cd ffd1a6 e89eab a06c99 63457f 382459 da9cba 7975c3 fffddb',
 '169ccf 55d8ee ecf3d0 70b6d4 316f99 124e7e 092f59 1ac8d4 1478be ffffe0',
 '986fbd fe9376 ffd870 e37267 a43f55 712e56 3f2346 f2986b ae4666 fffabe',
 '13215e 2256a8 3ec6da 2675ab 1e5297 16346b 0a1744 237fc1 152569 fffcec',
 '211656 5143b6 db639c 633ca3 462e88 2c2265 181544 6650b9 272065 fff5bc',
 '0a1953 3f52b3 d38dcc 5253ac 293c8b 19266e 0d1449 4c62bb 202269 fffefe',
 '111745 255295 ec8791 674481 3a4079 212759 0b1541 395fa3 16194e fffada'
 ];
 const [sky,mist,haze,distant,pastel,shade,ink,tide,deep,light]=colors[dark?10+noct:tone].split(' ').map(k=>'#'+k);
 const N=icon,D=dark,T=(bright,night)=>D?night:bright,J=n=>Math.round(n*10)/10;
 const gold=T('#ffba51','#ffda85'),cream=T('#ffecd1','#ffd58f'),lit=T('#ffffea','#fff5be'),snow=T('#fbffff','#c2ebff'),blue=T('#6bd6ea','#49d9ff'),grass=T('#3a9c83','#237681'),pine=T('#147168','#17455d'),stone=T('#eee0d1','#9f9cbc'),red=T('#ff483a','#ff5063'),wine=T('#a62549','#842465'),soil=T('#ca6252','#894775');
 const lightBadge={sea:[161,37],nyc:[237,36],sfo:[237,41],osa:[164,37],icn:[236,43],tpe:[163,34],lon:[162,39],fra:[178,28],par:[239,43],syd:[233,32],yyz:[236,45],yvr:[172,29],ams:[165,35],bkk:[239,39],kul:[162,41],del:[246,43],dxb:[162,38],mad:[243,33],sto:[164,35],zrh:[238,35],ist:[239,36],sao:[164,45],jnb:[235,36]};
 const [rx,ry]=icon?lightBadge[code]:[lightX,lightY];
 let seed=code.charCodeAt(0)*809+code.charCodeAt(1)*97+code.charCodeAt(2);
 const initial=seed;
 const random=()=>((seed=Math.imul(seed,1664525)+1013904223>>>0)/4294967296);
 const r=(a,b)=>Math.floor(a+random()*(b-a));
 let s='';
 const a=o=>o===1||o==null?'':' opacity="'+o+'"';
 const path=(d,c,o)=>{if(d)s+='<path fill="'+c+'" d="'+d+'"'+a(o)+'/>'};
 const line=(d,c,w=1,o)=>{if(d)s+='<path fill="none" stroke="'+c+'" stroke-width="'+w+'" d="'+d+'"'+a(o)+'/>'};
 const box=(x,y,w,h,c,o)=>path('M'+x+' '+y+'h'+w+'v'+h+'h'+(-w)+'Z',c,o);
 const dot=(x,y,k,c,o)=>{s+='<circle fill="'+c+'" cx="'+x+'" cy="'+y+'" r="'+k+'"'+a(o)+'/>'};
 const oval=(x,y,w,h,c,o)=>{s+='<ellipse fill="'+c+'" cx="'+x+'" cy="'+y+'" rx="'+w+'" ry="'+h+'"'+a(o)+'/>'};
 function focus(x,dx,sy=1.1,sx=1.3){
  if(!N)return;
  s+='<g transform="translate('+(200+dx)+' 74) scale('+sx+' '+sy+') translate('+(-x)+' -74)">';
 }
 const done=()=>{if(N)end()};
 function start(x,y,k=1){s+='<g transform="translate('+x+' '+y+') scale('+k+')">'}
 const end=()=>{s+='</g>'};
 const grad=(id,...cols)=>'<linearGradient id="'+id+'" x2="0" y2="1">'+cols.map((c,i)=>'<stop offset="'+J(i/(cols.length-1))+'" stop-color="'+c+'"/>').join('')+'</linearGradient>';
 const U=id=>'url(#'+id+')';
 const hi=T('#fffffe','#ffe998'),cool=T('#c1eaff','#87d8ff');
 const side=rx<200?-1:1;
 const hidden=(x,w)=>N&&Math.abs(x-200)>72+w;
 const defs=grad('s',sky,mist,haze)+grad('w',tide,deep)+grad('w3',grass,pine)+
 '<radialGradient id="a"><stop stop-color="'+light+'" stop-opacity="'+T('.73','.35')+'"/><stop offset="1" stop-color="'+light+'" stop-opacity="0"/></radialGradient>'+
 '<linearGradient id="e" x2="0" y2="1"><stop stop-color="white" stop-opacity=".8"/><stop offset=".6" stop-color="white" stop-opacity=".06"/><stop offset="1" stop-color="white" stop-opacity=".35"/></linearGradient>';
 function streak(x,y,w,c,o=.6){path('M'+x+' '+y+'l'+w+' -1h'+J(.6*w)+'l-'+J(.2*w)+' 1Z',c,o)}
 function grid(x,y,cols,rows,dx,dy,color=lit,w=1.4,h=2,p=1){
  if(N&&w<2.35&&h<3.5)return;const prev=seed;seed+=(x+y)*211;let d='';
  for(let i=0;i<rows;i++)for(let j=0;j<cols;j++)if(p>=1||random()<p)d+='M'+J(x+dx*j)+' '+J(y+dy*i)+'h'+w+'v'+h+'h-'+w+'Z';
  path(d,color);seed=prev
 }
 function panel(x,y,w,h,c,d=shade,k=.3){
  box(x,y,w,h,c);const dw=J(w*k);box(side<0?x+w-dw:x,y,dw,h,d)
 }
 function roof(x,y,rh,c,h=rh){path('M'+(x-rh)+' '+y+'l'+rh+' -'+h+' '+rh+' '+h+'Z',c);path('M'+x+' '+(y-h)+'v'+h+'h'+(-side*rh)+'Z',ink,.26)}
 function cloud(x,y,k){
  start(x,y,k);
  path('M0 0q7-5 17-4q7-8 19-5q7-10 22-6q8 2 12 7q12-4 19 3q10-1 14 2h20l-5 3Z',snow,T(.62,.09));
  path('M29 0q9-6 22-5q14-9 26 0q10 0 17 5Z',snow,T(.64,.08));
  line('M7 3h39m-9 3h26m28-4h38',snow,1.2,T(.68,.16));end()
 }
 function range(base,h,c,drift=0){
  let d='M-5 116V'+base;
  for(let x=0;x<=420;x+=14)d+='L'+x+' '+Math.round(base-h*(.31+.48*Math.abs(Math.cos((x+drift)/55))+.24*random())+r(-2,3));
  path(d+'V116Z',c)
 }
 function peak(x,y,k){
  if(hidden(x,k*118))return;
  start(x,y,k);
  path('M-118 70-61 31-50 35-19 9-11 10-1 0 8 2 28 22 33 20 53 38 63 40 117 70Z',pastel);
  path('M-94 70-51 40-65 58-31 29-33 40-11 11 8 2 23 29 32 26 29 33 59 64 75 70Z',shade,.79);
  path('M-57 45-19 9-11 10-1 0 8 2 28 22 33 20 53 38 33 27 40 36 21 27 26 36 6 17 14 37 1 16-3 30-5 12-19 30-16 20-37 42-31 31Z',snow);
  path('M-64 33-61 31-50 35-42 28-52 41Z',snow);end()
 }
 function urban(x1,x2,base,maxH,c,f=false){
  if(N){
   let d='',fr='',hl='';
   for(let x=Math.max(x1,115);x<Math.min(x2,274);x+=14){
     const y=J(base-r(7,maxH)),w=r(10,17);
     d+='M'+x+' '+base+'V'+y+'h'+w+'V'+base+'Z';
     if(!f)continue;
     fr+='M'+(x+w-4)+' '+base+'V'+y+'h4V'+base+'Z';
     if(y<base-13)hl+='M'+(x+3)+' '+(y+4)+'h5m-5 5h3'
   }
   path(d,c);path(fr,ink,.67);line(hl,D?gold:cool,2,.89);return
  }
  let d='',sd='',ed='',spark='';
  for(let x=x1;x<x2;){
   const w=r(6,16),h=r(7,maxH),y=base-h;
   d+='M'+x+' '+base+'v-'+h+'h'+w+'v'+h+'Z';
   if(h>19)d+='M'+(x+2)+' '+y+'v-3h'+(w-5)+'v3Z';
   if(f&&h>18&&w>9){
    sd+='M'+(x+w-3)+' '+base+'v-'+h+'h3v'+h+'Z';
    ed+='M'+x+' '+y+'h'+w;
    for(let j=y+3;j<base-3;j+=4)if(random()>.43)spark+='M'+(x+2)+' '+j+'h'+r(1,w-4);
   }x+=w+r(0,4)
  }
  path(d,c);path(sd,ink,.44);line(ed,hi,.85,D?.52:.39);if(!N)line(spark,D?gold:cool,1,D?.81:.58)
 }
 function tower(x,y,w,h,face=shade,shadow=ink){
   if(hidden(x,w))return;
   if(N){panel(x,y,w,h,face,shadow,.35);grid(x+2,y+5,1,Math.floor((h-4)/8),1,8,T(cool,gold),w*.36,2,.63);return}
   panel(x,y,w,h,face,shadow,.29);
   line('M'+x+' '+(y+h)+'V'+y+'h'+w,cool,.8,.87);
   grid(x+2,y+3,Math.max(1,Math.floor((w-3)/3)),Math.floor((h-4)/4),3,4,T(cool,gold),1.2,1.4,.63)
 }
 function wheel(x,y,k){
   if(hidden(x,28*k))return;
   start(x,y,k);
   for(let i=0;i<12;i++){
    const a=i*Math.PI/6,b=J(26*Math.cos(a)),u=J(26*Math.sin(a));
    line('M0 0L'+b+' '+u,T(cream,cool),.9,.8);dot(b,u,2,i%3?shade:gold)
   }
   s+='<circle cx="0" cy="0" r="26" fill="none" stroke="'+T(shade,lit)+'" stroke-width="1.3"/>';
   line('M-11 32 0 0 11 32',shade,4);line('M-10 32 0 0 10 32',lit,2);dot(0,0,3,lit);end()
 }
 function jib(x,y,k,kind=0){
  if(hidden(x,25*k)||N&&Math.abs(x-200)>45)return;
  start(x,y,k);
  path('M-21 0H23L15 5H-14Z',ink);box(-18,0,36,1.3,lit);
  if(kind===0){
   box(0,-29,1,30,ink);path('M-1-28V-2H-15Z',T(snow,cream));path('M3-23V-3H14Z',T(red,gold))
  }else if(kind===1){
   path('M-15 0V-6H-9V-10H7V-6H15V0Z',snow);box(-20,-3,39,3,D?gold:red);
   grid(-12,-5.4,8,1,3,1,ink,2,1.6);box(-3,-14,3,4,ink)
  }else{
   line('M-17-12V1M15-12V1',ink,1.7);path('M-22-9Q-5-24 21-10H-21Z',T(wine,gold));box(-19,-10,36,2,cream);
   grid(-14,-7,4,1,7,1,lit,3,5)
  }
  line('M-34 4h22m4 3H9m8-3h11m-41 6h20',lit,1.2,.7);end()
 }
 function bush(x,y,k,c,spots=false){
  if(hidden(x,31*k))return;
  start(x,y,k);path('M-30 8V0q3-9 13-8q3-11 11-8q9-7 17 4q10-2 12 6q7 0 8 6v8q-4 7-14 8h-34q-8-1-13-8Z',c);
  if(!N&&spots)path('M-25-7l4-1-1 3ZM-15-8l5-5-1 5ZM1-15l4 1-3 2ZM10-8l5-1-3 3ZM-4-6l4-4 2 3Z',hi,.35);
  end()
 }
 function pineTree(x,y,k,c){
  if(hidden(x,13*k))return;
  start(x,y,k);path('M-12 0 -6-9 -10-8 -5-16 -7-16 0-34 7-16 5-16 10-8 6-9 12 0Z',c);box(-1.3,0,2.6,4,c);end()
 }
 function palm(x,y,k,c){
  if(hidden(x,34*k))return;
  start(x,y,k);path('M-3 0Q-5-14 1-40Q-1-15 3 0Z',c);
  for(let i=0;i<9;i++){
   s+='<g transform="translate(1 -39) rotate('+(-143+i*35)+')">';
   path('M0 0q18-13 28 6l-8-5 2 3-6-3 2 2-6-2 2 2-5-2 1 1Z',c);end()
  }end()
 }
 function houses(start,end,y,minh,maxh,style=0){
  let x=start;
  while(x<end){
   const h=r(minh,maxh),w=r(9,16),top=y-h,ccx=x+w*.5;
   let c=[stone,cream,distant,soil,shade,T('#ffd995','#bc7087')][r(0,6)];
   if(D)c=[shade,ink,pastel,soil][Math.abs((w+h+x)|0)%4];
   if(hidden(x,w+2)){if(style!==1)random();x+=w;continue}
   panel(x,top,w,h,c,shade,.2);
   if(style===1){
    path('M'+x+' '+top+'v-2h2v-3h2v-4h'+(w-8)+'v4h2v3h2v2Z',c);
    box(ccx-1.2,top-4,2.4,3,ink);line('M'+x+' '+top+'h'+w,snow,.7,.7)
   }else{
    roof(ccx,top,w*.56,random()>.5?soil:shade,w*.48)
   }
   grid(x+2,top+2,Math.max(2,Math.floor((w-2)/3.6)),Math.max(1,Math.floor((h-1)/5)),3.6,5,T(ink,lit),1.7,2.65,D?.72:1);
   x+=w
  }
 }
 function arch(x,y,w,h,c){
  const ry=J(Math.min(w*.5,h));path('M'+x+' '+y+'v-'+J(h-ry)+'a'+(w*.5)+' '+ry+' 0 0 1 '+w+' 0V'+y+'Z',c)
 }
 function bridge(x,y,n,w,h,c,rail){
  box(x,y,w*n,h,c);for(let i=0;i<n;i++)arch(x+w*i+3,y+h,w-6,h-3,U('w'));
  box(x-2,y-2,w*n+4,2,rail);grid(x,y-4,Math.round(w*n/6),1,6,1,c,1,3);box(x,y-5,w*n,1,c)
 }
 function skyBase(){
  box(-2,-2,404,116,U('s'));
  const glow=T(haze,pastel);
  path('M-2 91L402 48V66L-2 95Z',glow,.13);
  path('M-2 76L402 40V43L-2 80Z',glow,.14);
  if(D){
   let stars='';
   for(let i=0;i<(N?8:46);i++){const x=r(2,399),y=r(2,63),t=i%9?1:1.9;stars+='M'+x+' '+y+'l'+t+' .6 -'+t+' .9 -.6 -.9Z'}
   path(stars,snow,.85)
  }
  seed=initial+486;
  dot(rx,ry,D?58:97,U('a'));
  if(N&&D){
   start(rx,ry,1.14);path('M3-12A13 13 0 1 0 12 6A12 12 0 0 1 3-12',light);end()
  }else if(D)path('M'+(rx+3)+' '+(ry-12)+'a13 13 0 1 0 9 18a12 12 0 0 1-9-18',light);
  else dot(rx,ry,N?16.5:19,light);
  if(!N){
   cloud(r(-59,37),r(16,42),.58+random()*.49);cloud(r(268,348),r(18,46),.81+random()*.45);
   if(tone%3===0)cloud(side<0?298:36,56,.52);
   for(let j=0;j<7;j++)streak((j%2?5:255)+r(1,76),r(32,70),r(18,82),snow,D?.13:.43)
  }else{
    cloud(108,side<0?57:41,.57);cloud(220,side<0?38:58,.57);
    if(D){
      const dx=side<0?232:164;
      line('M'+dx+' 23v8m-4-4h8M'+(dx-10*side)+' 42v5m-2.5-2.5h5',snow,1.6,.81)
    }else{
      const x=side<0?229:163;
      line('M'+x+' 30q4-1 7 3q3-4 7-3m-20-8q3-1 5 2q2-3 5-2',ink,1.6,.67)
    }
  }
  if(!D&&!N)for(let i=0;i<3+tone%3;i++){
   let x=side<0?246+4*tone:68+2*tone,y=12+tone;start(x+i*13,y+r(0,18),.5+random()*.6);
   path('M-7-2Q-3-3 0 0Q4-4 8-2Q4-2 0 2Q-2-1-7-2Z',ink,.74);end()
  }
 }
 function water(){
  box(-2,108,404,44,U('w'));
  path('M-2 108H402V111Q274 109 175 114Q80 116-2 111Z',haze,.32);
  if(N){
   line('M118 113h30m9 0h15m9 1h16m17-1h26M141 119h23m29 2h14m16-1h36M154 127h20m6 1h21m14 0h17M171 134h20m14 1h22',T(snow,cool),2.4,.68);
   line('M146 116h14m10 1h19m17-1h22m-62 7h11m22 1h35m-52 7h36M197 139h20',ink,2.2,.55);
   start(rx,116);line('M-18 0H14M-9 6H19M-15 12H11M-10 18H15',light,2.6,.76);end();
   return
  }
  const count=53;
  for(const c of [lit,haze,pastel,ink]){
    let d='';
    for(let j=0;j<count;j++){
     const y=r(108,151),x=r(0,400),k=r(4,10+Math.round((y-107)/2));
     d+='M'+x+' '+y+'l'+k+' -.5l-'+J(k*.32)+' 1.3h-'+J(k*.87)+'Z'
    }path(d,c,c===lit?.42:.34)
  }
  let d='';
  for(let j=0;j<23;j++){
   const y=r(108,151),x=rx+r(-17,12);
   d+='M'+x+' '+y+'h'+r(5,32)
  }line(d,light,1.4,.73);
  line('M0 108H400',ink,1.5,.6);
  if(!N){
   for(let x=10;x<400;x+=26){
    const h=r(2,9);let cap='',spark='';
    for(let j=0;j<h;j++){
      const p=x+r(-6,7),y=111+j*3;
      cap+='M'+p+' '+y+'h'+r(4,23);
      if(j%2===0)spark+='M'+(p+3)+' '+(y+1)+'h'+r(2,12)
    }
    line(cap,ink,2,.22);line(spark,D?gold:lit,1.3,D?.56:.38)
   }
  }
 }
 function meadow(){
  box(0,108,400,42,T('#8abb76','#23526c'));
  path('M-1 112Q95 121 147 113Q275 99 401 128V150H0Z',pine);path('M-1 126Q98 124 188 150H0ZM400 116Q327 132 280 150H400Z',ink,.45);
  for(let i=0;i<13;i++)bush(22+i*30,110,.48+random()*.4,random()<.5?pine:grass)
 }
 skyBase();seed=initial;
 if(!['osa','syd','sfo','ams','lon','del','mad','par','sea','yvr','zrh','bkk','ist'].includes(code))range(94,28,distant,38+tone*9);
 if(terrain<2)water();else meadow();seed=initial+64;
 function fringe(x,y,k,c=ink){
  if(N||hidden(x,100*k))return;
  s+='<g transform="translate('+x+' '+y+') scale('+(x>200?-k:k)+' '+k+')">';
  path('M-90 55V-31Q-35-32 3-7L57 9L91 30V55Z',c);
  for(let i=0;i<10;i++){
    const py=J(-21+i*5),px=-67+i*15,sc=J(.53+random()*.5);
    start(px,py,sc);path('M-30 18V0Q-25-15-16-10Q-9-21 5-15Q10-6 19-9Q28-2 30 6V19Z',c);end()
  }
  if(Math.abs(x-200)>120)path('M-12-7L6-4L-4-1ZM14 0L29 4L17 5ZM31 9L38 9L42 13Z',pastel,.38);
  end()
 }
 function flowers(x,y,k,top=false){
  if(N)return;
  s+='<g transform="translate('+x+' '+y+') scale('+k+' '+(top?-Math.abs(k):Math.abs(k))+')">';
  const pet=[T('#ae315f','#7c3382'),T('#f96294','#b45190'),T('#ff97b9','#ea7eb6'),T('#ffebea','#ffcddb')];
  line('M-6 55Q14 57 28 27T90 0M22 38L8 14M36 19L54 27M73 3L76 9',ink,6);
  for(let i=0;i<10;i++){
    const v=[[-4,19],[23,31],[6,7],[28,15],[51,23],[39,8],[54,10],[72,0],[89,3],[74,11]][i];
    start(v[0],v[1],1.25-i*.071);
    for(let j=0;j<4;j++){
     let d='';for(let z=0;z<6;z++){
      const u=r(-15,12),w=r(-4,17)-j*4,h=r(3,10)-j;
      d+='M'+u+' '+w+'l'+h+' -'+h+' '+h+' '+J(h*.5)+'v'+h+'l-'+h+' '+J(h*.45)+'Z'
     }
     path(d,pet[j])
    }end()
  }end()
 }
 function numen(x,y,k,c){
  start(x,y,k);
  path('M-9 0V-36H-6V-42H-3V-49H-1V-61H1V-49H3V-42H6V-36H9V0Z',c);
  box(-3,-40,3,40,lit,.6);grid(0,-34,2,9,2,3.5,lit,1,1.2,.62);end()
 }
 switch(code){
 case 'sea':{
  peak(283,30,1.12);range(100,28,distant,9);
  urban(0,400,107,35,pastel);tower(127,55,19,53);tower(118,63,14,45,pastel,shade);
  tower(231,59,20,49);tower(248,74,12,33);wheel(78,83,.91);
  urban(-2,400,109,23,shade,true);
  focus(199,7,1.04,1.27);
  const silver=T('#e5f8f9','#b4ddff');
  line('M199 43V12',ink,2.3);dot(199,12,1.6,red);
  panel(194,26,10,15,shade,ink,.48);
  path('M184 109Q197 71 189 43H209Q200 75 214 109H206L199 82L192 109Z',ink);
  path('M186 109Q200 78 193 48H205Q200 79 211 109H208Q201 88 199 76Q197 94 189 109Z',silver);
  path('M198 109V45H201V109Z',silver);
  path('M177 39H221L207 48H191Z',shade);box(189,45,20,3,ink);box(188,44,22,1.6,lit);
  path('M175 39L186 36L191 31H207L211 35L223 39Z',T('#ff9551','#fc8a58'));
  box(185,36,28,4,ink);grid(186,36.5,9,1,3,1,lit,1.7,2);box(173,39,52,2.3,lit);box(193,31,11,1,cream);
  done();path('M0 107H400V111H0Z',ink);grid(73,107,25,1,8,1,lit,3,1);
  jib(283,129,.97,1);jib(106,125,.46);
  fringe(34,136,.84);pineTree(19,128,1.39,ink);pineTree(53,137,.94,ink);
  break
 }
 case 'sfo':{
  range(96,36,distant,88);range(103,23,pastel,38);
  urban(258,400,106,27,shade,true);path('M332 108L343 50L351 108Z',shade);path('M343 50V108H337Z',cream,.7);
  line('M337 75V86M346 75V86',ink,2);
  const c=T('#ed4233','#fd526a'),d=T('#8c213c','#991957');
  function gate(x,y,k){
    start(x,y,k);
    panel(-13,0,6,91,c,d,.36);panel(7,0,6,91,c,d,.4);
    for(const j of [6,18,34,51,69]){box(-8,j,16,5,c);box(-8,j+4,16,1,d);box(-9,j,18,1,cream,.6)}
    box(-15,87,30,9,ink);box(-17,87,34,2,stone);
    line('M-13 0V87M7 0V87',T('#ffb771',lit),1.3,.76);
    for(const j of [-11,10]){dot(j,0,2,lit);if(D)dot(j,0,6,U('a'))}
    end()
  }
  function span(x0,y0,x1,y1,bend,step,w){
    const cy=(y0+y1)*.5+bend;
    const cab='M'+x0+' '+y0+'Q'+(x0+x1)/2+' '+cy+' '+x1+' '+y1;
    let d='';
    for(let x=x0+step;x<x1;x+=step){
     const t=(x-x0)/(x1-x0);
     const y=y0*(1-t)**2+2*t*(1-t)*cy+y1*t*t;
     d+='M'+x+' '+J(y)+'V'+J(105-.053*x)
    }line(d,c,w*.4);line(cab,dark?lit:c,w)
  }
  span(293,49,408,77,26,6,1.6);gate(292,48,.59);
  span(185,21,294,49,79,6,2.3);span(-12,60,185,21,86,10,2.8);
  path('M-5 102L405 82V85L-5 115Z',d);
  line('M-5 102L405 82',c,5);line('M-5 100L405 80',cream,1);
  focus(185,-12,1.04,1.19);gate(185,20,1.08);done();
  path('M0 80L24 86 47 109 93 122 140 131 173 150H0Z',shade);
  for(let j=0;j<7;j++)bush(j*22,113+j*7,1,ink);
  jib(261,131,.75);jib(324,115,.38);break
 }
 case 'nyc':{
  urban(0,400,108,39,pastel);
  numen(294,107,1.41,shade);tower(331,52,15,53);
  path('M246 108L249 52H262L269 108Z',shade);path('M249 52H262L257 96Z',cool,.7);
  line('M255 52V31',ink,1.5);tower(86,49,17,58);tower(57,61,14,44);
  urban(0,400,109,32,shade,true);
  focus(200,-6,1.03,1.18);
  const jade=T('#4cb9a5','#5ccbd4'),dk=T('#0f5669','#167098'),lt=T('#b5ebcc','#cefff6');
  path('M153 113L163 107H179V100H186L189 85H211L214 100H221V107H237L248 113Z',ink);
  path('M178 102H222V110H178ZM189 89H211L214 101H186Z',T('#b16c6e','#67639f'));
  box(185,88,30,4,stone);box(177,100,46,2,stone);grid(188,95,6,1,4,1,ink,2.5,4);
  path('M184 88L189 72 190 54 181 49 182 42 178 25 183 25 188 43 197 40 205 40 216 46 214 64 208 66 214 88Z',dk);
  path('M186 87L192 64 191 48 182 47 182 42 179 25H182L187 44 196 41 200 47 205 40 214 46 208 65 209 87Z',jade);
  path('M182 47L196 41 191 48 206 42 189 62 204 51 194 68 190 83 191 73 187 86 190 65 191 53Z',lt);
  path('M201 86L199 65 195 86ZM211 87L205 65 205 86Z',dk);
  path('M207 52L219 46 222 56 210 62Z',dk);line('M208 52L219 47',lt,2);
  oval(200,36,5.1,6,jade);path('M195 34H204L207 42 203 41Z',dk);
  path('M193 35L187 34 194 32 187 26 196 30 194 21 199 29 201 18 202 29 208 21 206 31 215 26 208 33 214 35Z',jade);
  path('M194 34Q200 29 207 34Z',dk);line('M194 34Q200 29 207 34',lt,1);
  path('M175 22H185L182 28H178Z',dk);box(175,21,10,2,cream);
  path('M179 21Q173 18 180 10Q180 16 183 16Q186 22 179 21Z',gold);dot(180,18,3.4,lit);
  if(D)dot(180,19,11,U('a'));
  done();jib(106,130,1.11,1);jib(293,120,.59,1);
  if(!N){
   path('M0 113H36L64 150H0Z',ink);
   line('M0 117H31L52 149M23 114L47 149M34 124H0M42 136H0',shade,2);
   for(const [x,y] of [[36,117],[49,137]]){box(x,y-15,3,18,ink);oval(x+1.5,y-15,1.5,1,cream)}
  }break
 }
 case 'osa':{
  range(105,40,distant);urban(12,400,110,43,pastel);tower(268,52,15,55);wheel(110,85,.86);
  urban(-2,400,110,27,shade,true);
  for(let i=0;i<15;i++)bush(i*31,103,.6,pine);
  focus(199,7,1.06,1.04);
  const jade=T('#188b86','#289cb1'),tile=T('#164a64','#113665');
  path('M146 115L160 88H236L253 115Z',ink);path('M149 113L161 91H218L225 113Z',shade);
  for(let i=0;i<4;i++)grid(162-i*2,94+4*i,8,1,7.4,1,pastel,6,3,.82);
  for(let i=0;i<4;i++){
   start(199,93-i*15,1-i*.157);
   panel(-31,-18,62,18,T('#fff8ea','#dbe2ff'),T('#c5c4e6','#897fbd'));
   grid(-27,-9,10,1,5.4,1,T(tile,gold),2.8,6);box(-35,-3,70,3,tile);
   path('M-43-19Q-32-13-10-26H10Q32-13 43-19L35-12H-35Z',tile);
   path('M-43-19Q-32-13-10-26H10Q32-13 43-19Q36-16 32-15H-32Z',jade);
   line('M-43-19Q-32-13-10-26H10Q32-13 43-19',gold,1.6);
   path('M-19-13Q-11-14 0-25Q11-14 19-13Z',cream);roof(0,-13,11,tile,9);dot(0,-16,2,gold);
   end()
  }
  panel(188,28,22,9,cream,stone);grid(190,29,4,1,5,1,ink,3,5);
  path('M181 30L199 17L217 30Z',tile);path('M189 27L199 20L209 27Z',jade);
  line('M181 30L199 17L217 30M192 19L190 14M206 19L208 14',gold,2.2);dot(199,25,2.2,gold);
  done();flowers(0,32,1.14,true);flowers(0,105,1.1);flowers(400,106,-1.2);flowers(340,151,-.81);
  if(!N)for(let i=0;i<23;i++){const x=r(12,387),y=r(18,143);if(x<159||x>250)oval(x,y,2.1,1.2,T('#ffcfe2','#ff94dc'))}
  break
 }
 case 'icn':{
  range(108,44,pastel,72);urban(0,400,110,31,shade,true);
  path('M0 107Q75 111 145 83Q186 57 231 70Q277 83 400 106V119H0Z',pine);
  for(let i=0;i<19;i++)pineTree(85+i*13,107-33*Math.sin(Math.PI*i/19),.27+random()*.28,pine);
  path('M94 105Q195 65 232 76Q211 74 163 114Z',T('#64bc94','#337b8c'),.6);
  path('M82 117Q186 84 218 82L196 102L233 109Z',T('#2b796d','#23617f'));
  for(let i=0;i<15;i++)pineTree(130+i*10,115-20*Math.abs(Math.sin(i/3)),.31+random()*.25,T('#2b796d','#23617f'));
  line('M198 69Q249 82 332 78',ink,.95,.86);
  for(const [x,y] of [[245,77],[268,79]]){box(x,y,1,4,ink);box(x-3.5,y+3,8,6,red);box(x-2,y+4,5,2,lit)}
  focus(199,-5,1.01,1.49);
  panel(195,36,9,35,snow,shade,.4);
  path('M196 68H203L206 72H192Z',ink);
  box(194,28,11,15,shade);box(197,15,5,12,snow);box(195,24,9,6,ink);line('M199 22V7',ink,1.5);
  dot(199,8,1.6,red);grid(197,15,1,3,1,4,red,5,2);
  path('M187 29H211L207 40H191Z',T('#344a79','#57c5f3'));box(185,29,28,2,snow);box(189,36,20,2,lit);
  box(190,39,18,3,T('#fc8e74','#ee4a9a'));grid(190,32,5,1,4,1,lit,2.6,2.9);
  done();urban(0,400,121,26,ink,true);grid(62,112,45,2,6,4,T(gold,lit),3,1.5,.34);
  path('M0 121H400V150H0Z',U('w'));for(let i=0;i<23;i++)streak(r(-15,395),r(123,150),r(5,32),lit,.54);
  line('M5 129Q190 132 400 124',shade,4);grid(30,130,17,1,20,1,shade,3,6);grid(28,127,58,1,6,1,gold,2,1);
  function eaves(x,y,k){
   start(x,y,k);path('M-56 0Q-31 9 0-17Q31 9 56 0L41 8H-41Z',ink);
   line('M-56 0Q-31 9 0-17Q31 9 56 0',T('#66849a','#4985a7'),2.6);box(-36,7,72,8,wine);grid(-33,8,11,1,6,1,gold,3,3);
   box(-28,15,56,30,ink);for(let x=-27;x<28;x+=18)box(x,15,3,29,soil);
   end()
  }
  if(!N)eaves(41,101,1.54);fringe(363,144,1.3);pineTree(370,131,1.37,ink);pineTree(337,146,1.19,ink);break
 }
 case 'tpe':{
  range(102,32,pastel,18);urban(0,400,110,32,shade,true);
  tower(131,57,15,55);tower(243,62,16,48);
  focus(200,5,.99,1.44);
  const jade=T('#237f83','#188eb4'),shadow=T('#134368','#10385f');
  panel(191,83,18,25,jade,shadow);grid(193,87,4,5,4,4,lit,1.3,1.7,.53);
  for(let j=0;j<8;j++){
   start(200,86-7.8*j,1-.024*j);
   path('M-11 0H11L14-9H-14Z',jade);
   path('M5 0H11L14-9H6Z',shadow);line('M-12-9L-10 0M1-9L1 0',cool,1.1);
   line('M-13-7H13',T('#9df9d6',lit),1.3);
   grid(-9,-5,6,1,3,1,lit,1,1.9,.64);end()
  }
  box(193,19,14,6,shadow);panel(196,14,8,7,jade,shadow);
  line('M200 16V6',shadow,1.8);dot(200,6,1.55,red);dot(200,90,3,gold);dot(200,90,1.9,jade);
  done();urban(0,399,117,28,ink,true);
  path('M0 115H400V150H0Z',U('w3'));
  path('M0 125L215 145L400 128V150H0Z',T('#44a889','#1c5676'));
  for(let i=0;i<18;i++)streak(r(36,327),r(130,150),r(7,41),T('#87cf9d','#4994a2'),.41);
  fringe(314,150,1.05,pine);
  path('M-5 113H405V122H-5Z',ink);grid(0,118,12,1,35,1,ink,7,32);grid(0,121,12,1,35,1,shade,7,3);
  path('M65 112L73 102H237Q251 102 258 112Z',snow);box(71,110,180,3,T('#de5135','#ff8c5e'));
  grid(78,104,24,1,7,1,D?lit:shade,5,4);
  path('M241 104L252 109H240Z',shade);
  fringe(13,143,.97,ink);fringe(379,143,1.25,ink);break
 }
 case 'lon':{
  urban(0,400,109,31,distant);
  path('M346 103L356 40L365 103Z',pastel);wheel(289,72,1.12);
  const masonry=T('#e0a262','#b06973'),slate=T('#2c4358','#121838');
  box(20,82,233,28,masonry);grid(30,85,37,2,6,10,T(shade,gold),3,7);
  for(let j=0;j<17;j++){let x=26+j*13;box(x,77,3,31,shade);roof(x+1.5,77,2.3,slate,10)}
  function west(x,y,k){
    start(x,y,k);panel(-10,-43,20,43,masonry,soil);
    grid(-8,-38,3,2,5,12,T(shade,gold),3,8);
    box(-11,-44,22,3,slate);roof(0,-44,8,slate,12);
    for(let j of [-10,7]){box(j,-50,3,50,shade);roof(j+1.5,-50,2,slate,12)}end()
  }
  west(63,109,1.1);west(151,109,.88);
  focus(201,8,1.01,1.36);
  panel(190,40,23,70,masonry,soil,.23);box(188,38,27,20,slate);
  grid(192,62,4,3,4,14,T(slate,gold),2,11);box(188,57,27,3,cream);box(188,37,27,2,cream);
  if(N)s+='<g transform="translate(200 48) scale(.8 1.06) translate(-200 -48)">';
  dot(200,48,8.7,gold);dot(200,48,7.3,lit);line('M200 42V48L205 51',ink,N?2:1.5);
  if(N)end();
  if(!N){for(let j=0;j<12;j++){const ang=j*Math.PI/6;dot(J(200+6.5*Math.cos(ang)),J(48+6.5*Math.sin(ang)),.55,ink)}}
  path('M188 37L196 25H207L215 37Z',slate);
  panel(196,21,11,7,masonry,soil);roof(201.5,21,6,slate,12);box(194,27,15,2,gold);
  line('M201.5 14V6',slate,1.6);dot(201.5,8,1.4,gold);
  done();bridge(-11,107,8,40,17,T('#287566','#286983'),cream);
  if(N)start(44,-2,1.02);box(107,89,32,14,red);grid(109,91,6,2,5,5,T(ink,lit),3.6,3);dot(113,103,2.7,ink);dot(133,103,2.7,ink);if(N)end();
  jib(264,135,1.06,1);fringe(392,144,1.19,ink);break
 }
 case 'fra':{
  urban(-2,400,109,34,pastel);
  tower(86,57,16,54);tower(241,43,19,68);tower(267,63,15,42);tower(109,41,17,64);
  line('M119 40V22M114 41V34',ink,1.3);box(108,42,19,2,lit);
  focus(198,11,1.02,1.19);
  path('M182 108V37L195 24L214 34V108Z',shade);
  path('M182 108V37L195 24V108Z',T('#50b8cb','#3b7dca'));
  path('M201 108V28L215 35V108Z',ink);
  line('M183 41L195 30L215 41M183 56L195 45L215 56M183 71L195 60L215 71M183 86L195 75L215 86',gold,2);
  line('M183 91V37L195 25L215 36V100M196 26V9',hi,1.7);grid(199,36,3,12,4,5,lit,2.5,1.6,.5);
  done();urban(0,400,110,30,shade,true);houses(17,191,111,10,20);houses(307,397,111,10,20);
  panel(150,67,14,42,soil,wine);box(148,65,18,4,soil);roof(157,65,7,shade,26);
  for(const x of [149,163])roof(x,66,2,ink,11);
  grid(152,70,3,2,4,13,T(ink,lit),2,8);line('M157 42V36',ink,1);
  line('M-6 112H192L226 107H405',ink,4);
  for(let j=0;j<2;j++){
   start(j*86,8);
   line('M0 103Q43 66 86 103',ink,4);
   line('M0 102Q43 65 86 102',T('#5fbfac','#a3eaf4'),1.6);
   for(let i=8;i<86;i+=7){
    const dy=J(18.5-18.5*((i-43)/43)**2);
    if(dy>0)box(i,104-dy,1.5,dy,ink)
   }end()
  }
  line('M86 112V120M172 112V120M211 111V116',ink,6);jib(266,131,1.1,1);
  fringe(4,144,.9);pineTree(48,142,1.08,ink);break
 }
 case 'par':{
  range(99,22,distant,69);urban(0,400,105,18,pastel);
  for(const x of [282,295,309]){
    const y=x===295?63:73;panel(x-6,y,12,18,cream,pastel);
    path('M'+(x-7)+' '+y+'q0-9 7-14q7 5 7 14Z',cream);box(x-1,y-17,2,6,cream)
  }
  houses(-8,391,109,10,22);
  for(let i=0;i<22;i++)bush(i*19,102,.45+random()*.29,T('#a46182','#472e78'));
  focus(200,-8,1.08,1.1);
  const iron=T('#4b2e5a','#1c1646'),gleam=T('#eda56e','#ffcb64');
  path('M158 109Q190 77 198 23H202Q210 77 242 109H225C216 84 184 84 175 109Z',iron);
  path('M185 78Q197 55 200 32Q203 55 215 78Z',haze);
  line('M160 108Q191 69 198 22M225 109Q219 90 200 88M209 62L215 77',gleam,1.7);
  for(let i=0;i<7;i++){
    const y=40+i*5.5,t=J(2.2+Math.pow(i,1.55)*.62);
    line('M'+J(200-t)+' '+y+'l'+J(2*t)+' 5m0-5l-'+J(2*t)+' 5',iron,1.05)
  }
  for(const x of [181,219]){
    start(x,87,1);
    for(let i=0;i<3;i++){
     const dx=(x<200?-1:1)*(i*5);
     line('M'+(dx-4)+' '+(i*6)+'l8 6m0-6l-8 6',gleam,1,.8)
    }end()
  }
  for(const [y,w] of [[79,46],[60,24],[24,8]]){
    box(200-w*.5,y,w,5,iron);box(200-w*.5,y,w,1.5,gleam);grid(202-w*.5,y+2,Math.floor(w/4),1,4,1,lit,2,1)
  }
  line('M200 24V10',iron,2);dot(200,12,1.5,gold);
  done();bridge(48,108,7,44,16,shade,cream);
  jib(247,135,1.04,1);
  flowers(0,18,1.13,true);flowers(0,111,1.43);flowers(400,105,-1.16);fringe(5,145,.81);
  if(!N)for(let i=0;i<15;i++){const x=r(20,380);if(x<160||x>241)oval(x,r(34,148),2.1,1.3,T('#ffe0e8','#eb83cb'))}break
 }
 case 'syd':{
  urban(0,400,108,26,distant);tower(298,59,16,49,pastel,shade);tower(329,41,16,65);tower(349,57,15,50);
  urban(228,400,108,32,shade,true);
  line('M-19 98Q73 -18 164 98',ink,6.6);line('M-19 98Q73 -4 164 98',shade,2);
  for(let i=3;i<159;i+=7){let h=J(50-58*((i-73)/91.5)**2);if(h>0)box(i,91-h,1,h,ink)}
  box(0,89,165,4,ink);box(0,89,165,1,snow);box(0,103,147,6,shade);
  if(!N){
   for(let i=10;i<140;i+=9){
    const h1=J(58*((i-73)/91.5)**2),h2=J(58*((i-64)/91.5)**2);
    line('M'+i+' '+J(40+h1)+'L'+(i+9)+' '+J(48+h2),ink,1.3)
   }
  }
  for(const x of [11,124]){panel(x,69,14,39,stone,shade);box(x-1,68,16,2,ink);grid(x+2,73,3,1,4,1,ink,2,8)}
  focus(204,-4,1.12,.87);
  path('M126 108L151 97H263L284 108Z',ink);box(137,104,138,4,soil);box(134,107,146,2,cream);
  function shell(x,y,k,mirror){
   s+='<g transform="translate('+x+' '+y+') scale('+(mirror?-k:k)+' '+k+')">';
   path('M0 0Q-4-20-25-48Q8-45 24-5L23 0Z',T('#c5e9f3','#69c3fc'));
   path('M-25-48Q-6-34 4-6L0 0Q-4-20-25-48Z',T('#5b94ba','#3376bb'));
   path('M-25-48Q11-39 23 0Q-4-35-25-48Z',snow);
   line('M-25-48Q8-45 24-5',T('#ffffff','#a4f6ff'),2);
   path('M4 0Q15-18 24-1Z',ink);end()
  }
  shell(173,97,1.15,false);shell(216,96,1.39,false);shell(233,96,.97,true);shell(198,98,.98,true);shell(156,99,.68,false);shell(251,99,.63,true);
  box(145,98,121,5,shade);grid(147,98,23,1,5,1,cream,3,2);
  done();jib(99,124,.85,1);jib(306,127,.99);jib(350,117,.54);fringe(3,150,.86);break
 }
 case 'yyz':{
  urban(0,400,109,44,distant);tower(121,47,15,62);tower(254,39,20,70);
  tower(277,53,21,53);tower(316,47,12,66);tower(95,58,14,49);urban(0,400,109,31,shade,true);
  focus(198,-2,1.015,1.35);
  const concrete=T('#f4e6db','#ccd6ff');
  path('M185 110L194 49H201L213 110Z',shade);
  path('M185 110L194 44H200L199 66L193 110Z',concrete);
  path('M197 110L199 64L205 110Z',ink);
  box(196,23,4,21,concrete);box(197,8,2,18,shade);grid(197,8,1,4,1,5,red,2,3);
  panel(194,26,8,4,cream,shade);
  path('M184 40H212L204 51H192Z',ink);box(186,36,24,6,concrete);
  box(183,40,30,3,red);box(186,43,24,2,lit);box(190,49,16,2,red);grid(188,37,5,1,4,1,ink,3,2);
  done();path('M105 108Q119 69 155 78Q180 82 184 108Z',snow);
  path('M141 108Q153 83 115 99Q128 85 147 90Q169 90 184 108Z',pastel);
  line('M111 106Q135 85 163 102M140 79Q166 75 179 99',shade,1.5);box(101,104,90,6,ink);grid(104,105,14,1,6,1,gold,4,2);
  line('M0 110H400',ink,1.5);
  jib(247,134,1.18);jib(283,123,.63);jib(97,125,.64,1);
  for(const x of [0,365]){
    bush(x+20,122,1.4,soil,true);bush(x+12,132,1.42,T('#ec6142','#954472'),true);bush(x+27,145,1.61,ink)
  }break
 }
 case 'yvr':{
  peak(88,35,1.06);peak(297,18,1.38);peak(207,47,.88);
  range(97,32,pastel,28);
  urban(0,400,108,33,shade,true);tower(140,46,15,62);tower(161,56,16,52);tower(264,56,14,52);tower(313,65,14,43);
  panel(228,47,7,60,shade,ink);line('M231 49V30',ink,1.7);
  path('M218 45H245L238 53H224Z',ink);box(218,44,27,3,lit);box(223,42,17,2,shade);
  focus(202,2,1.25,.89);
  path('M118 104H283L277 111H133Z',ink);box(135,97,135,8,shade);grid(137,98,25,1,5,1,lit,3.1,3);
  for(let i=4;i>=0;i--){
   start(159+21*i,97,1-i*.054);
   path('M-22 0Q-4-13 4-41Q5-8 22 0Z',snow);
   path('M4-41Q0-11-8 0H18Q5-4 4-41Z',cool);
   path('M6-27Q9-5 18 0H2Z',T('#5eabcb','#6093e7'));
   line('M4-41V-47',shade,1);end()
  }
  done();jib(103,126,.87);jib(310,123,.82,1);
  fringe(20,140,1.02);fringe(382,149,1,ink);
  for(const x of [6,21,45,74,330,366,389])pineTree(x,143,x<30||x>360?1.87:1.2,ink);
  break
 }
 case 'ams':{
  urban(0,400,108,27,distant);
  panel(113,59,13,49,shade,ink);roof(119.5,59,8,pine,23);box(111,60,17,3,stone);dot(119.5,71,5,lit);
  path('M266 101L278 54H293L310 101Z',shade);roof(285,54,10,ink,13);box(269,77,34,4,ink);
  grid(279,60,2,2,7,10,cream,4,6);
  for(let i=0;i<4;i++){
   s+='<g transform="translate(285 55) rotate('+(i*90+29)+')">';
   line('M0 0V-43',ink,2.3);path('M0-12L-6-10V-42H0Z',T('#fff8df','#8797d6'));line('M-6-12V-42',shade,1.2);end()
  }dot(285,55,3,gold);
  houses(-8,151,108,23,38,1);houses(240,400,109,17,31,1);
  focus(201,4,1.13,.97);
  const c1=T('#c0444d','#a43e77'),c2=T('#304362','#285188');
  for(const [x,y,c,style] of [[149,67,soil,0],[175,49,c1,1],[201,54,c2,2],[226,61,red,1]]){
    panel(x,y,25,108-y,c,ink,.13);
    if(style===0)roof(x+12.5,y,12.5,ink,15);
    if(style===1)path('M'+x+' '+y+'v-4h4v-4h4v-7h9v7h4v4h4v4Z',c);
    if(style===2)path('M'+x+' '+y+'q8-2 7-9a5.5 5.5 0 0 1 11 0q-1 7 7 9Z',c);
    box(x+11,y-7,3,5,cream);box(x,y,25,2,snow);
    grid(x+3,y+4,3,Math.floor((101-y)/11),7,11,T(snow,lit),5,8);
    grid(x+4,y+5,3,Math.floor((101-y)/11),7,11,T(shade,gold),3,4.2);
    box(x+4,99,6,10,ink);box(x+13,99,8,6,lit)
  }
  done();box(0,108,400,5,ink);
  for(let j=0;j<(N?7:57);j++)streak(r(147,250),r(114,149),r(6,18),[red,c1,ink,lit][j%4],.54);
  bridge(-15,103,4,43,19,ink,cream);
  box(-2,92,152,5,stone,.77);
  for(let x of [75,98])s+='<circle cx="'+x+'" cy="95" r="7" fill="none" stroke="'+ink+'" stroke-width="2"/>';
  line('M75 95L83 84L88 95H75M88 95L94 85H83M98 95L92 80H98M88 95L80 81H77',ink,1.8);
  fringe(0,143,1.27);if(!N)for(let i=0;i<21;i++){const x=r(0,98),y=r(125,150);line('M'+x+' '+y+'v15',pine,1.3);dot(x,y,r(2,5),i%3?red:gold)}
  break
 }
 case 'bkk':{
  range(106,20,distant,70);urban(-4,395,107,30,pastel);
  for(let i=0;i<6;i++){
   const x=[64,98,132,260,299,334][i];
   start(x,98,r(8,14)/10);
   panel(-16,-13,32,23,cream,soil);
   for(let j=0;j<2;j++){
     const y=-12-j*7;
     roof(0,y,24-j*4,wine,19);line('M-23 '+y+'l23-19 23 19',gold,1.8);box(-23,y,46,2,shade)
   }
   grid(-13,-8,4,1,7,1,ink,4,8);end()
  }
  function wat(x,y,k){
    start(x,y,k);
    const amber=T('#e38a4d','#f0a668');
    path('M-25 0L-17-19L-13-31L-11-53L0-78L11-53L13-31L17-19L25 0Z',cream);
    path('M-25 0L-17-19L-13-31L-11-53L0-78V0Z',soil);
    path('M-12-50L0-75L12-50Z',gold);path('M-4-50L0-74L4-50Z',cream);
    line('M0-73V-88M-4-81H4M-2-86H2',ink,1.7);dot(0,-89,1.8,lit);
    for(let j=0;j<6;j++){
      const w=24-j*2.3,h=-1-j*9;
      box(-w,h-2,w*2,4,amber);box(-w,h-2,w*2,1.6,lit);
      grid(-w+1,h-7,Math.floor(w*.5),1,4,1,T(wine,ink),2.1,4)
    }
    arch(-4,-20,8,13,ink);arch(-2,-20,4,9,gold);end()
  }
  for(let i=0;i<19;i++)bush(i*22,102,.57,pine);
  focus(199,-3,1,1.02);wat(199,102,1.04);wat(157,105,.6);wat(174,108,.77);wat(225,108,.77);wat(244,105,.6);
  done();box(0,105,400,5,shade);box(0,105,400,2,gold);
  jib(119,125,.64,1);jib(266,135,1.23,2);
  for(const x of [18,39,338,386])palm(x,113,x===18||x===386?1.35:.9,ink);
  fringe(3,147,1.07);fringe(396,145,.94);break
 }
 case 'kul':{
  range(106,31,pastel);urban(0,400,111,39,shade,true);
  panel(101,59,6,48,cool,ink);path('M91 49H118L110 63H98Z',shade);box(90,49,29,3,lit);
  box(95,44,19,4,stone);box(103,26,3,19,shade);dot(104,25,1.2,red);
  tower(270,65,23,49);tower(315,50,22,65);
  focus(200,9,.98,.94);line('M189 89L200 72L211 89',lit,2);box(188,69,24,6,ink);box(188,70,24,3,lit);
  function petronas(x){
   start(x,109);
   for(let j=0;j<5;j++){
    const y=[0,-52,-63,-72,-80][j],h=[54,13,11,10,7][j],w=[15,13,11,8,5][j];
    panel(-w,y-h,2*w,h,T('#7ccbe1','#62bcf8'),shade,.45);
    box(-w+4,y-h,5,h,lit,.72);
    grid(-w,y-h+1,1,Math.floor(h/(N?5:3.3)),1,N?5:3.3,T(shade,lit),w*2,N?2:1.3);
    line('M'+(-w)+' '+y+'v-'+h+'h'+(w*2),snow,1.2)
   }
   box(-2,-93,4,8,stone);box(-.8,-101,1.6,10,ink);dot(0,-101,1.4,red);end()
  }
  petronas(178);petronas(222);done();
  urban(0,400,119,22,ink,true);
  for(let i=0;i<22;i++)bush(i*19,125,.91+random()*.46,pine,true);
  path('M0 118Q100 126 185 121Q280 117 400 124V150H0Z',U('w'));
  for(let i=0;i<(N?9:52);i++)streak(N?r(137,261):r(8,396),r(124,150),r(10,25),lit,.4);
  fringe(5,135,1.25,ink);fringe(390,135,1.3,ink);
  for(let x of [26,67,354,390])palm(x,146,x===26||x===390?1.76:1.1,ink);
  break
 }
 case 'del':{
  range(100,18,distant,44);urban(0,400,105,21,pastel);
  for(const x of [74,120,280,326]){
   panel(x-7,76,14,20,soil,wine);dot(x,76,8,soil);roof(x,71,5,soil,9);box(x-10,74,20,2,cream);
   grid(x-5,78,3,1,4,1,ink,2.4,8)
  }
  for(let i=0;i<20;i++)bush(i*21,99,.81,pine,true);
  focus(202,-6,1.07,.94);
  const sand=T('#f7ac69','#ffaf78'),face=T('#ffcb8a','#ffcb81');
  path('M160 111V57H166V39H175V30H225V39H234V57H240V111H218V79A18 18 0 0 0 182 79V111Z',wine);
  path('M165 111V56H172V39H183V34H227V39H235V56H240V111H226V79A19 19 0 0 0 188 79V111Z',sand);
  box(168,37,68,20,face);box(174,30,56,8,sand);box(179,27,45,4,face);
  box(164,37,73,3,soil);box(162,54,77,4,soil);box(162,54,77,1.6,lit);
  box(179,42,44,10,soil);box(181,43,40,7,sand);
  for(let x of [173,230]){dot(x,47,3.8,soil);dot(x,47,2.8,face)}
  for(let x of [161,219]){
   panel(x,68,22,44,sand,soil);box(x-1,68,24,5,soil);box(x-1,69,24,1.4,lit);
   box(x+4,76,10,22,soil);box(x+5,77,8,20,face);
   box(x-3,102,27,10,wine);box(x-3,102,27,3,soil)
  }
  path('M0 105H157V114H0ZM243 105H400V114H243Z',pine);
  line('M188 102V79A17 17 0 0 1 222 79V102',cream,1.45);
  grid(180,31,12,1,4,1,T(soil,wine),2,3);
  for(let x of [168,226])grid(x,80,1,4,1,4,soil,4,1.4,.86);
  done();if(!N)for(let j=0;j<2;j++){
   const x=117+j*165;box(x,98,1.8,17,ink);dot(x+1,97,3,lit);
   if(D)dot(x+1,97,8,U('a'))
  }
  path('M121 150L173 112H227L279 150Z',T('#e29068','#87537a'));
  path('M146 150L184 115H216L254 150Z',U('w'));
  for(let i=0;i<20;i++)streak(r(170,224),r(125,150),r(6,24),lit,.58);
  for(let x of [107,293]){
   line('M'+x+' 72V117',ink,1.5);dot(x,72,1.6,gold);
   for(let i=0;i<3;i++)box(x+1,73+i*4,19,4,[gold,lit,grass][i]);dot(x+11,79,1.8,shade)
  }
  for(let i=0;i<5;i++)for(let x of [138-i*30,262+i*30]){
   const f=.37+i*.16;start(x,116+i*6,f);box(-2,-23,4,25,ink);oval(0,-20,12,16,grass);oval(-3,-23,8,11,pine);oval(0,1,13,2,ink,.65);end()
  }
  fringe(5,149,1.21);fringe(395,147,1.19);break
 }
 case 'dxb':{
  urban(-5,399,109,41,pastel);tower(268,50,17,58);tower(135,56,19,54);
  numen(308,109,.95,shade);tower(332,40,15,69);urban(0,400,110,24,shade,true);
  const silver=T('#abe3ef','#b6eeff');
  path('M59 107Q57 61 95 39L92 108Z',silver);
  path('M88 44L83 106H65Q69 77 88 44Z',shade);
  line('M96 31Q83 72 106 111M60 100L93 51M61 96L96 71',silver,2);
  box(43,105,78,5,ink);box(84,55,20,3,gold);
  focus(199,6,1.01,1.23);path('M175 109H226L214 78L209 50L202 35L199 9L194 42L185 75Z',shade);
  for(let i=0;i<9;i++){
    const y=105-i*9,k=23-i*2.3;
    start(199,y);panel(-k,-10,k*2,13,T('#588bbc','#3973c6'),shade,.44);
    box(-k,-10,k*2,1,lit);box(-k,-10,3,13,silver);
    grid(-k+2,-7,Math.max(1,Math.floor(k/2)),2,4,3,T(cool,lit),2,1,.67);end()
  }
  box(197,18,5,89,silver);box(200,17,2,89,shade);line('M199 23V6',silver,1.7);dot(199,6,1.5,red);
  for(let i=0;i<2;i++){const x=i===0?175:221;panel(x,84,9,23,silver,shade);grid(x,86,1,5,1,4,shade,6,2)}
  done();box(0,106,400,5,ink);grid(0,106,64,1,6,1,gold,3,1);
  jib(257,134,1.34,2);jib(131,124,.69);
  fringe(394,145,1.19);palm(366,147,1.61,ink);palm(328,147,1.06,ink);break
 }
 case 'mad':{
  urban(0,400,106,32,distant);houses(-2,392,109,16,25);
  panel(68,53,37,51,cream,soil);
  path('M68 54Q67 30 86 29Q105 30 105 54Z',ink);line('M76 53Q75 29 87 29Q97 31 97 53M86 54V29',gold,1.7);
  box(67,52,39,4,gold);dot(86,28,4,shade);grid(72,62,4,2,8,15,shade,5,10);box(66,76,40,4,soil);
  path('M85 30L77 18L86 23L95 15L90 26Z',gold);
  for(let i=0;i<21;i++)bush(20*i,102,.78+random()*.67,pine,true);
  focus(200,-2,1.06,.86);const face=T('#fee1bd','#fdb579'),shadow=T('#b36761','#8b4c75');
  panel(128,61,144,49,face,shadow,.06);
  box(154,50,92,62,face);box(163,40,74,14,stone);
  path('M158 42L200 28L242 42Z',shadow);path('M164 41L200 31L236 41Z',face);dot(200,37,4,shadow);
  for(let x of [154,169,231,246]){box(x-3,43,6,7,shadow);dot(x,40,3.4,face);box(x-1.6,35,3.2,5,face);dot(x,33,2.3,stone)}
  box(153,51,94,3,shadow);box(173,44,54,5,shadow);
  for(let x of [140,171,200,229,260]){
    const side=x===140||x===260;
    if(side){box(x-6,78,12,34,ink);box(x-4,80,10,30,pine)}
    else{arch(x-11,112,22,44,shadow);arch(x-8,112,18,41,ink);arch(x-6,112,16,37,pine)}
    dot(x,side?71:60,3.1,shadow)
  }
  box(125,60,29,4,shadow);box(246,60,29,4,shadow);
  for(let x of [130,155,185,215,245,270]){
    box(x-3,68,7,40,shadow);box(x-3,68,4,40,cream);box(x-4,66,9,4,stone);box(x-5,103,11,8,shadow)
  }
  done();path('M-2 128Q200 93 402 128V151H-2Z',shade);oval(200,134,131,18,soil);oval(200,131,131,17,stone);oval(200,130,124,14,U('w'));
  for(let x of [134,160,184,216,240,266]){
    let k=(x-200)*.4;
    line('M'+x+' 132q'+J(-k/2)+'-25 '+J(-k)+' 0',snow,1.5,.81);oval(x,132,6,1,lit)
  }
  oval(200,133,24,4,cream);panel(196,111,8,21,stone,soil);oval(200,112,14,3,stone);line('M200 112V101',snow,1.6);
  fringe(3,142,1.12);fringe(395,143,1.1);break
 }
 case 'sto':{
  urban(0,400,106,29,distant);houses(-2,400,107,13,25);
  for(let x of [73,268,303]){
    panel(x-6,64,12,41,soil,wine);roof(x,64,8,pine,x===303?40:26);
    box(x-7,63,14,3,stone);dot(x,72,4,lit);grid(x-3,80,2,1,5,1,ink,2,9)
  }
  const brick=T('#c55553','#9b4767'),roofc=T('#205a69','#184564');
  panel(112,72,126,37,brick,wine,.15);
  path('M107 72L125 58H221L242 72Z',roofc);box(107,71,135,3,ink);grid(118,78,13,1,8.1,1,cream,2.5,5);
  for(let i=0;i<10;i++){arch(117+i*9,106,7,17,ink);arch(119+i*9,106,5,16,D?gold:shade)}
  focus(202,7,1,1.19);panel(187,39,31,71,brick,wine,.27);box(185,37,35,4,roofc);box(185,41,35,1.7,cream);
  grid(191,47,3,1,5,1,cream,2,6);grid(190,58,4,4,4,9,T(ink,lit),2,5,.7);
  path('M183 38L191 30H214L222 38Z',roofc);box(191,23,23,10,shade);
  grid(192,24,4,1,5.3,1,lit,3,7);roof(202.5,23,14,roofc,10);line('M202 18V6',ink,1.5);
  for(let i of [-1,0,1])dot(202+4*i,8+Math.abs(i)*3,2.5,gold);
  done();box(86,107,167,4,ink);box(86,107,167,1.5,lit);
  jib(279,134,1.14,1);jib(95,127,.82);jib(331,122,.57);
  fringe(8,150,.81);break
 }
 case 'zrh':{
  peak(323,27,1.17);peak(53,38,.98);peak(144,49,.86);range(103,26,pastel);
  houses(-5,389,101,14,25);
  panel(73,64,22,42,cream,soil);roof(84,64,13,shade,34);dot(84,77,8,ink);dot(84,77,6,lit);line('M84 72V77L89 79',ink,1.5);
  panel(161,76,103,33,stone,soil);
  path('M159 77L178 57H253L269 77Z',soil);
  for(let x=168;x<260;x+=10)arch(x,98,5,13,shade);
  function munster(x){
    start(x,110);
    panel(-12,-61,24,61,T('#f4d2ac','#d68b89'),soil);
    box(-14,-63,28,5,shade);box(-14,-54,28,3,stone);
    grid(-9,-47,3,1,6.1,1,ink,3.5,12);grid(-9,-28,3,2,6,11,T(shade,lit),3.5,7);
    path('M-12-63V-72L-7-76V-81Q0-94 7-81V-76L12-72V-63Z',shade);
    path('M-1-64V-85Q5-85 5-76L8-71V-63Z',pastel);
    box(-10,-75,20,2,cream);grid(-8,-70,3,1,6,1,T(stone,gold),3,5);
    line('M0-87V-96M-3-93H3',ink,1.5);dot(0,-96,1.6,gold);end()
  }
  focus(201,-5,1.025,1.11);munster(186);munster(216);done();
  houses(-8,166,110,11,24);houses(240,400,109,12,28);
  line('M292 95V59',ink,1.6);box(293,60,16,16,red);box(299,62,4,12,snow);box(295,66,12,4,snow);
  bridge(148,108,6,45,16,shade,cream);
  jib(100,131,.93);jib(259,136,.84,1);fringe(372,147,.84);break
 }
 case 'ist':{
  range(99,33,distant);
  urban(0,400,107,22,pastel);
  line('M263 96Q305 96 330 51Q366 83 402 85M330 51V101',shade,2.3);
  box(263,90,137,3,shade);
  for(let x=330;x<401;x+=7)box(x,52+(x-330)*.5,1,38-(x-330)*.5,shade);
  houses(-9,400,108,9,17);
  const face=T('#f2c495','#d58ba1'),tile=T('#3a6382','#4782ad');
  function minaret(x,h){
    start(x,107,h/90);
    panel(-3,-70,6,69,cream,soil);
    roof(0,-69,3.3,ink,19);line('M0-85V-91',ink,1.2);dot(0,-90,1.2,gold);
    for(let y of [-66,-54,-42]){
     box(-4.8,y,9.6,3.1,shade);box(-5,y,10,1.2,lit)
    }end()
  }
  function dome(x,y,k){
    start(x,y,k);
    panel(-24,0,48,33,face,soil,.27);
    path('M-25 0Q-23-21 0-25Q23-21 25 0Z',tile);
    path('M0-25Q23-21 25 0H13Q11-18 0-25Z',shade);
    line('M-17 0Q-14-23 0-25Q14-20 17 0M0-25V-33',cream,1.4);
    dot(0,-33,2,gold);box(-26,-1.5,52,3,shade);
    for(let j=-3;j<4;j++){arch(j*6-1.6,12,3.2,7,T(shade,gold));arch(j*6-1.8,28,3.6,10,ink)}
    end()
  }
  focus(200,-4,1.01,.83);for(let [x,h] of [[119,73],[146,83],[165,94],[235,94],[254,83],[281,73]])minaret(x,h);
  dome(200,64,1.25);dome(172,79,.81);dome(228,79,.81);dome(200,85,.98);
  for(let x=137;x<=263;x+=21)dome(x,99,.47);
  box(125,105,150,6,ink);box(125,105,150,1.2,lit);done();
  jib(103,130,1.08,1);jib(290,125,.74,2);
  fringe(5,148,.77);break
 }
 case 'sao':{
  urban(0,400,106,41,pastel);tower(64,48,20,62);tower(90,64,18,43);tower(116,47,12,60);
  tower(278,37,17,76);tower(306,51,20,57);tower(346,58,16,51);urban(0,400,109,26,shade,true);
  const cable=T('#f7f7e2','#ffc57a'),pillar=T('#dae6ec','#6ea7ea');
  for(let i=0;i<15;i+=N?2:1){
   const x=30+i*10,y=104-(i*2.05);
   line('M'+x+' '+J(y)+'L'+J(180+i*1.6)+' '+J(17+i*2.7)+'M'+(400-x)+' '+J(y)+'L'+J(220-i*1.6)+' '+J(17+i*2.7),cable,1.15,.94)
  }
  path('M-4 106Q103 67 200 72Q304 73 404 113V128Q316 85 200 80Q112 77-4 125Z',ink);
  line('M-4 106Q103 67 200 72Q304 73 404 113',D?gold:cream,3.4);
  path('M169 113L212 16L224 10L182 113ZM218 113L176 10L188 16L232 113Z',shade);
  path('M169 113L213 16L220 12L178 113ZM222 113L176 10L183 14L229 113Z',pillar);
  line('M177 12L225 111M220 12L177 111',lit,1.55);
  path('M-3 130Q204 52 403 90V102Q195 67-3 146Z',shade);
  line('M-3 130Q204 52 403 90',D?gold:snow,4);
  grid(172,113,2,1,46,1,ink,13,4);
  for(const x of [12,367]){
   bush(x,116,1.2,T('#9e5ed1','#734ca6'),true);bush(x+19,132,1.7,T('#6a48ab','#482f78'),true);bush(x-11,148,1.53,ink)
  }break
 }
 case 'jnb':{
  range(98,21,pastel,18);
  urban(0,400,110,39,shade,true);tower(109,51,22,58);tower(153,55,15,50);tower(295,66,16,44);
  focus(199,-7,1,1.18);panel(195,39,9,70,stone,shade,.46);line('M199 46V8',ink,1.7);box(196,22,6,12,stone);dot(199,8,1.7,red);
  path('M185 31H214V47L205 52H194L185 47Z',shade);
  for(const x of [31,37,43]){box(184,x,31,3,soil);box(184,x,31,1,cream)}
  grid(186,34,7,2,4,6,lit,N?2.5:2,2);
  done();panel(229,53,28,60,shade,ink,.22);box(229,52,28,8,red);box(229,52,28,2,cream);
  grid(231,63,6,9,4,5,stone,N?2.6:2,3);urban(0,400,116,26,ink,true);
  const sand=T('#e38548','#834874');
  path('M0 110Q120 121 200 108Q310 91 400 112V150H0Z',sand);
  path('M0 128Q199 101 400 118V150H0Z',T('#ad4850','#572c67'));
  path('M0 119Q130 133 220 127Q351 115 400 111V150H0Z',ink);
  function acacia(x,y,k){
    if(hidden(x,62*k))return;
    start(x,y,k);
    path('M-8 0L-2-15L-4-38L-27-52L-24-56L-1-45L11-57L15-55L2-37L24-45L29-44L3-32L5-13L9 0Z',ink);
    for(let [x,y,w] of [[-34,-55,27],[-8,-59,27],[24,-60,20],[38,-48,21],[-41,-48,17]]){
      oval(x,y,w,6,ink);oval(x+6,y-4,w*.71,5,ink);oval(x-5,y-4,w*.68,6,ink)
    }end()
  }
  acacia(58,137,1.47);acacia(342,131,.82);acacia(390,129,.67);
  if(!N){
   for(let x=0;x<400;x+=3){
     const y=J(121+Math.sin(x/102)*9),h=r(3,12);
     line('M'+x+' '+y+'l-4-'+h+'m5 '+h+'l3-'+h,ink,1.4)
   }
   path('M0 131Q42 120 96 127Q186 136 277 122Q329 113 400 117V150H0Z',ink);
   path('M0 139Q180 145 334 126L400 128V150H0Z',T('#633050','#2a2158'),.69)
  }break
 }
 }
 if(N){
   if(['sea','sfo','nyc','fra','syd','yyz','yvr','ams','bkk','dxb','sto','ist'].includes(code)){
     const boat={sea:[172,125,.7,1],sfo:[226,125,.78,0],nyc:[225,128,.87,1],fra:[182,128,.77,1],syd:[190,126,.85,1],yyz:[226,126,.85,0],yvr:[217,126,.7,1],ams:[181,126,.74,1],bkk:[224,124,.87,2],dxb:[174,126,.88,2],sto:[231,125,.87,0],ist:[181,128,.77,1]};
     jib(...boat[code])
   }
   if(code==='par'||code==='osa'){
    const petal=T('#f873a1','#c65899'),blush=T('#ffe2ed','#ffb4de');
    const x=code==='par'?245:151;
    for(let k=0;k<3;k++){
     start(x+(k-1)*13,114+Math.abs(k-1)*6,.8);
     dot(-6,-2,10,petal);dot(7,0,10,petal);dot(3,-8,9,blush);dot(-8,-8,5,blush);end()
    }
   }
   if(code==='del'||code==='mad'||code==='kul'){
     bush(137,122,.89,pine,true);bush(261,124,.95,pine,true)
   }
   if(code==='jnb'){
     line('M156 132L161 97M160 111L146 102M159 113L175 104',ink,3.4);
     oval(154,99,28,6,ink);oval(169,102,14,6,ink);oval(152,95,16,6,ink)
   }
   const clip='<clipPath id="chip"><circle cx="200" cy="72" r="72"/></clipPath>';
   return '<svg xmlns="http://www.w3.org/2000/svg" width="144" height="144" viewBox="128 0 144 144"><defs>'+defs+clip+'</defs><g clip-path="url(#chip)">'+s+'</g><circle cx="200" cy="72" r="70.9" fill="none" stroke="url(#e)" stroke-width="2.2"/></svg>'
 }
 return '<svg xmlns="http://www.w3.org/2000/svg" width="400" height="150" viewBox="0 0 400 150"><defs>'+defs+'</defs>'+s+'</svg>'
}

