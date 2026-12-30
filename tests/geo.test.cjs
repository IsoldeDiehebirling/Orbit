const assert=require('node:assert/strict');
const G=require('../web/geo.js');
const city=require('../web/cities.js');
const p=name=>{const e=city.find(r=>r[0]===name);return{lat:e[1],lon:e[2]}};
let n=0;
const verify=(condition,label)=>{assert.ok(condition,label);n++};
const near=(a,b,e=.00001)=>verify(Math.abs(a-b)<e,[a,b,e].join(' '));
let seed=234570;
function rand(){seed=(Math.imul(seed,1664525)+1013904223)>>>0;return seed/4294967296}
function randomPoint(){return{lat:rand()*180-90,lon:rand()*360-180}}
for(const [a,b] of [
  [p('上海'),p('洛杉矶')],[p('青岛'),p('东京')],[p('北京'),p('北京')],
  [{lat:0,lon:-179},{lat:0,lon:179}],[{lat:90,lon:32},{lat:-90,lon:74}],
  [{lat:0,lon:0},{lat:0,lon:180}],[{lat:46,lon:28},{lat:-46,lon:-151.999999}],
  ...Array.from({length:500},()=>[randomPoint(),randomPoint()])]){
  const c=G.circle(a,b);
  const A={...G.viewAt(a),cx:0,cy:0,r:100},B={...G.viewAt(b),cx:40,cy:50,r:400};
  const arc=G.between(A,B),half=arc(.5);
  near(half.r,200);near(half.cx,20);near(half.cy,25);
  for(const axis of ['front','right','up']){
    near(G.norm(half[axis]),1);
    near(G.dot(half[axis],A[axis]),G.dot(half[axis],B[axis]));
    near(G.dot(arc(.999999)[axis],B[axis]),1);
  }
  near(G.dot(G.cross(half.right,half.up),half.front),1);
  near(c.km,G.distance(a,b));
  near(G.distance(G.coords(c.s),a),0);near(G.distance(G.coords(c.d),b),0);
  for(let i=0;i<=24;i++){
    const t=i/24;
    near(G.norm(c.at(t)),1);
    near(G.distance(a,G.coords(c.at(t))),c.km*t,.0002);
  }
  for(const [w,h,edit] of [[1272,369,false],[920,300,false],[1696,477,false],[950,744,true]]){
    const v=G.fit(c,w,h,edit);
    near(G.dot(v.right,v.up),0);
    near(G.dot(v.front,v.up),0);
    near(G.dot(v.right,v.front),0);
    for(const pt of [a,b]){
      const q=G.project(G.vector(pt),v);
      verify(q.visible&&q.x>=0&&q.y>=0&&q.x<=w&&q.y<=h,'Framing '+JSON.stringify({a,b,w,h,q}));
      const coord=G.pick(q.x,q.y,v);verify(G.valid(coord),'3D inverse');
      near(G.distance(coord,pt),0,.001);
      const f=G.mapRect(w,h),s=G.projectFlat(pt,f),d=G.pickFlat(s.x,s.y,f);
      verify(G.valid(d),'Map inverse '+JSON.stringify({pt,d,s,f}));near(G.distance(d,pt),0,.001);
    }
    const rv=G.drag(v,v.cx,v.cy,v.cx+.15*v.r,v.cy-.18*v.r);
    const q=G.project(v.front,rv);
    near(q.x,v.cx+.15*v.r);near(q.y,v.cy-.18*v.r);
  }
}
verify(G.distance({lat:0,lon:179},{lat:0,lon:-179})<223,'date line');
verify(G.pick(350,0,{r:10,cx:0,cy:0})===null,'off earth');
console.log('OK',n,'geometric checks');
