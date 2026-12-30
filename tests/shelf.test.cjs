'use strict';
// No host, wall clock or profile files. Sparkline values belong exclusively to
// the current identity. A failed delay splits the line, a missing delay vanishes.
const assert=require('node:assert/strict');
const History=require('../web/history.js');
class Store extends Map {
  get length(){return this.size}
  key(i){return Array.from(this.keys())[i]??null}
  getItem(k){return this.get(k)??null}
  setItem(k,v){this.set(k,String(v))}
  removeItem(k){this.delete(k)}
}
const storage=new Store(),start=Date.UTC(2026,10,1),minute=60000;
let now=start;
const make=()=>new History({storage,now:()=>now});
const name='[高级] 美国 03',one='a'.repeat(32),two='b'.repeat(32);
const init=(h,key=one,raw=name)=>h.setIdentities([{name:raw,key}]);
const trace=(h,n=name,hours=24,live=true)=>h.assess([n],hours,live,true).get(n)?.trend??[];
const add=(h,value,n=name,t=now)=>{
  const row={Name:n,Delay:value,At:'/Date('+t+')/'};
  h.onSnapshot({Node:n,Mode:'global',Regions:[{Code:'US',Nodes:[row]},{Code:'US',Nodes:[row]}]});
};
const profiles=['one','two'];
const h=make();
h.useProfile('one',profiles);
add(h,850);
init(h);
const points=[];
for(let i=1;i<=34;i++){
  now+=minute*13;
  const v=i%7===0?0:80+(i*37)%43;
  add(h,v);add(h,v);points.push(v);
}
add(h,-1);now+=minute;
assert.deepEqual(trace(h),points.slice(-16));
assert.equal(h.assess([name]).get(name).samples,points.length);
assert.equal(Object.hasOwn(h.assess([name]).get(name),'trend'),false);
assert.deepEqual(trace(h),trace(h,name,24,false));
const old=trace(h);old.fill(555);assert.deepEqual(trace(h),points.slice(-16));
h.flush();
assert.doesNotMatch(JSON.stringify([...storage]),/"(recent|trend)"/);
const next=make();
next.useProfile('one',profiles);init(next);
assert.deepEqual(trace(next),points.slice(-16));
init(next,two);assert.deepEqual(trace(next),[]);
now+=minute;add(next,55);assert.deepEqual(trace(next),[55]);
next.setIdentities([{name,key:one},{name,key:two}]);assert.deepEqual(trace(next),[]);
next.useProfile('two',profiles);init(next);
assert.deepEqual(trace(next),[]);add(next,144);assert.deepEqual(trace(next),[144]);
next.useProfile('one',profiles);init(next);
assert.deepEqual(trace(next),points.slice(-16));
now+=24*60*minute;
assert.deepEqual(trace(next),[]);
assert.deepEqual(trace(next,name,168),points.slice(-16));
console.log('PASS trends keep the latest 16, gaps, opt-in, immutable views, storage, replacement, profile isolation and time ranges');
const transient='★ Local demo area A';
init(next,two,transient);
for(const d of [96,0,52,81]){now+=minute;add(next,d,transient)}
assert.deepEqual(trace(next,transient),[96,0,52,81]);
assert.deepEqual(trace(next,transient,24,false),[]);
next.flush();assert.ok(!JSON.stringify([...storage]).includes(transient));
init(next,one,transient);assert.deepEqual(trace(next,transient),[]);
console.log('PASS session-only labels never enter persistent history or a different identity');
