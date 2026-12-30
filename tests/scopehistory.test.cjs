'use strict';
// Only synthetic DisplayName / Date / Delay observations and an in-memory store.
const assert = require('node:assert/strict');
const OrbitHistory = require('../web/history.js');
const HOUR = 3600000, DAY = HOUR * 24, START = +new Date(2026,0,1,1,1);
const A = '[高级] 美国 03', B = '日本 02', C = '青岛 03';
const one = 'aBcDef'.repeat(5)+'01', two = 'b'.repeat(32), three = 'c'.repeat(32);
const empty = {samples:0,mean:null,success:null,jitter:null,latest:null,ageMs:null,ok:0,
  median:null,p95:null,firstAt:null,lastAt:null};
let scenarios = 0;
function check(label,fn) {
  try { fn(); scenarios++; } catch(error) { console.error('Failed:',label); throw error; }
}
class Store extends Map {
  get length() { return this.size; }
  key(i) { return [...this.keys()][i] ?? null; }
  getItem(k) { return this.get(k) ?? null; }
  setItem(k,v) { if (this.blocked) throw Error('Quota exceeded'); this.set(k,String(v)); }
  removeItem(k) { this.delete(k); }
  dump() { return JSON.stringify([...this]); }
}
function sample(Name,Delay,t) { return {Name,Delay,At:'/Date('+t+')/'}; }
function frame(Node,...Nodes) { return {Node,Mode:'global',Regions:[{Code:'US',Nodes}]}; }
function fixture() {
  const store = new Store(), messages = [], clock = {t:START};
  const init = () => new OrbitHistory({storage:store,now:()=>clock.t,notify:s=>messages.push(s)});
  const h = init(), step = (ms=1) => clock.t += ms;
  const add = (name,delay,t=clock.t) => h.onSnapshot(frame(name,sample(name,delay,t)));
  return {store,clock,init,messages,h,step,add};
}
const set = (h,...pairs) => h.setIdentities(pairs.map(([name,key])=>({name,key})));
const get = (h,name=A,hours=24) => h.assess([name],hours).get(name);
check('old records never acquire a new identity',()=>{
  const {h,add,init,step,store} = fixture();
  add(A,250);step();h.flush();
  const before = store.dump(), cold = init();
  for (const entries of [null,[],undefined,{},'stale',[{name:A,key:one}]]) {
    cold.setIdentities(entries);
    assert.deepEqual(get(cold),empty);
    assert.equal(cold.stats(A).mean,250);
    assert.equal(cold.nodeProfile(A).samples,1);
    assert.equal(cold.summary().nodes[0].samples,1);
  }
  assert.equal(store.dump(),before);
  set(h,[A,one]);add(A,250,START);assert.deepEqual(get(h),empty);
  h.setIdentities([]);add(A,99);step();set(h,[A,one]);add(A,77);
  assert.equal(get(h).samples,1);assert.equal(get(h).latest,77);
  assert.deepEqual(h.nodeProfile(A).points.map(x=>x.delay),[250,99,77]);
  assert.equal(h.assess(null).size,0);
  assert.deepEqual([...h.assess([A,null,A,B,{}]).keys()],[A,B]);
});
check('identity changes and missing attribution within one bucket survive reload and partial trim',()=>{
  const {h,add,step,init,clock} = fixture();
  add(A,410);
  for (const [key,delay] of [[one,70],[one,20],[two,110],[null,375],[one,0],[two,130],[one,30]]) {
    step(10);if (key) set(h,[A,key]);else h.setIdentities(null);
    add(A,delay);
  }
  h.flush();
  for (const value of [h,init()]) {
    set(value,[A,one.toLowerCase()]);
    assert.deepEqual(get(value),{samples:4,ok:3,mean:40,success:75,jitter:21.6,latest:30,
      ageMs:0,median:30,p95:70,firstAt:START+10,lastAt:START+70});
    set(value,[A,two]);
    assert.deepEqual(get(value),{samples:2,ok:2,mean:120,success:100,jitter:10,latest:130,
      ageMs:10,median:120,p95:130,firstAt:START+30,lastAt:START+60});
    assert.equal(value.stats(A).samples,8);
    set(value,[A,three]);assert.deepEqual(get(value),empty);
  }
  clock.t=START+DAY+15;h.setRetention(1);
  let restored=init();set(restored,[A,one]);
  assert.equal(get(restored).firstAt,START+20);
  assert.equal(get(restored).samples,3);
  step(35);restored.flush();restored=init();set(restored,[A,one]);
  assert.equal(get(restored).firstAt,START+50);assert.equal(get(restored).samples,2);
  step(11);restored.flush();restored=init();set(restored,[A,two]);
  assert.deepEqual(get(restored),empty);set(restored,[A,one]);assert.equal(get(restored).samples,1);
  step(10);restored.flush();assert.deepEqual(get(restored),empty);
});
check('canonical collisions, spelling, malformed keys and inconsistent duplicates fail closed',()=>{
  const {h,add,init,step,store} = fixture();
  const alias = '日本  ０２';
  set(h,[alias,one]); add(alias,90); step();h.flush();
  const saved=init();set(saved,[alias,one]);
  assert.equal(get(saved,alias).mean,90);
  assert.deepEqual(get(saved,B),empty);
  set(saved,[B,one]);assert.deepEqual(get(saved,B),empty);
  set(saved,[alias,one]);assert.deepEqual([...saved.assess([B,alias]).values()],[empty,empty]);
  set(h,[alias,one],[B,one],[B,one]);add(B,65);
  assert.deepEqual(get(h,alias),empty);assert.deepEqual(get(h,B),empty);
  set(h,[A,one],[A,two],[A,one]);step();add(A,85);
  set(h,[A,one]);assert.deepEqual(get(h),empty);
  set(h,[A,one],[A,one.toLowerCase()]);step();add(A,33);
  assert.equal(get(h).latest,33);assert.equal(get(h).samples,1);
  for (const key of [null,undefined,22,'','z'.repeat(32),'0'.repeat(31),two+'0','https://private.invalid/']) {
    set(h,[A,key]);step();add(A,900);assert.deepEqual(get(h),empty);
  }
  const raw=[{name:A,key:one,secret:'PRIVATE'}];h.setIdentities(raw);
  raw[0].name='CHANGED';raw[0].key=two;step();add(A,44);
  assert.equal(get(h).samples,2);assert.equal(get(h).latest,44);
  h.flush();assert.doesNotMatch(store.dump(),/PRIVATE|CHANGED|private\.invalid/);
});
check('even an unconfirmed alias in a snapshot blocks that frame in either order',()=>{
  for (const reversed of [true,false]) {
    const {h,init,clock,step,add} = fixture();
    set(h,[B,one]);add(B,44);step();
    const nodes=[sample(B,60,clock.t),sample('日本  ０２',80,clock.t)];
    h.onSnapshot(frame(B,...(reversed?nodes.reverse():nodes)));
    assert.deepEqual(get(h,B),empty);
    h.flush();
    const cold=init();set(cold,[B,one]);
    assert.equal(get(cold,B).samples,1);assert.equal(get(cold,B).latest,44);
    step();add(B,66);
    assert.equal(get(h,B).samples,2);assert.equal(get(h,B).mean,55);
    assert.equal(h.stats(B).samples,3);
  }
});
check('no raw endpoint, credentials or hidden metadata enters storage',()=>{
  const {h,clock,store} = fixture();
  const unsafe = ['10.0.0.42','token-account','https://localhost','US @hidden','密钥内容','API Key',
    '订阅信息','name.example.com','aabbccdd-1122-3344-5566-aabbccddeeff','名称已隐藏','DIRECT'];
  h.setIdentities(unsafe.map(name=>({name,key:two,payload:'SECRET'})));
  h.onSnapshot(frame(unsafe[0],...unsafe.map(n=>({...sample(n,55,clock.t),key:two,raw:'SECRET'}))));
  h.flush();
  for (const name of unsafe) assert.deepEqual(get(h,name),empty);
  assert.doesNotMatch(store.dump(),/SECRET|hidden|token|API|10\.0|localhost|密钥|订阅|example|DIRECT|bbb/);
});
check('bad metadata can never turn historic values into scoped values',()=>{
  const {h,store,init,add,step} = fixture();
  add(A,110);step(10);add(A,110);h.flush();
  const k = [...store.keys()].find(k=>k.includes('hour.')),data = JSON.parse(store.get(k));
  const t = START-Number(k.split('.').at(-1));
  for (const track of [42,null,{},'a',two+'US',[t,two,t,two],[t+1,two,t+2,two],[t,two,'',two],[],
    [t,two,{toString:42},two],[t,two,t+5,two],[t,'http://private.invalid',t+10,two]]) {
    data[4][0][2]=track;store.set(k,JSON.stringify(data));
    const cold=init();set(cold,[A,two]);
    assert.deepEqual(get(cold),empty);assert.equal(cold.stats(A).mean,110);
  }
  data[4][0][2]=two;data[4].unshift([' '+A,data[4][0][1],two]);
  store.set(k,JSON.stringify(data));
  const cold=init();set(cold,[A,two]);
  assert.deepEqual(get(cold),empty);assert.equal(cold.stats(A).mean,110);
});
check('duplicate snapshots, stale samples, grouped errors and explicit failures',()=>{
  const {h,clock,step,init} = fixture();
  set(h,[A,one],[B,two],[C,three]);
  const first = frame(A,sample(A,200,clock.t),sample(B,0,clock.t),sample(C,-1,clock.t));
  first.Regions.push({Nodes:[sample(A,200,clock.t)]},{Error:'unavailable',Nodes:[sample(C,270,clock.t)]});
  h.onSnapshot(first);step(5000);h.onSnapshot(first);
  h.onSnapshot(frame(A,sample(A,280,clock.t+1),sample(A,22,START-1),sample(C,Infinity,clock.t)));
  h.flush();
  for (const host of [h,init()]) {
    set(host,[A,one],[B,two],[C,three]);
    const r=host.assess([A,B,C]);
    assert.deepEqual(r.get(A),{samples:1,ok:1,success:100,mean:200,jitter:null,median:200,p95:200,
      firstAt:START,lastAt:START,latest:200,ageMs:5000});
    assert.deepEqual(r.get(B),{...empty,samples:1,success:0,firstAt:START,lastAt:START,ageMs:5000});
    assert.deepEqual(r.get(C),empty);
    r.get(A).mean=0;assert.equal(get(host).mean,200);
  }
});
check('rolling windows, quantiles and backwards clock',()=>{
  const {h,clock,step,add,init} = fixture(); h.setRetention(30);set(h,[A,one]);
  for (let delay = 1; delay<=19; delay++) {add(A,delay);step(HOUR)}
  add(A,1000);step(5*HOUR);add(A,0);h.flush();
  assert.deepEqual(get(h),{samples:21,ok:20,success:95.24,mean:59.5,jitter:215.83,
    firstAt:START,lastAt:clock.t,ageMs:0,latest:null,median:10.5,p95:19});
  step(1);assert.equal(get(h).samples,20);step(-2);
  assert.equal(get(h).samples,20);assert.equal(get(h).latest,1000);
  step(6*DAY+1);assert.equal(get(h).samples,0);assert.equal(get(h,A,168).samples,21);
  step(1);assert.equal(get(h,A,168).samples,20);assert.equal(get(h,A,720).samples,21);
  const cold=init();set(cold,[A,one]);assert.deepEqual(get(cold,A,168),get(h,A,168));
  h.setRetention(1);assert.deepEqual(get(h,A,720),empty);
});
check('profile and retention isolation, no historical resurrection after clear',()=>{
  const {h,add,step,init,clock,store} = fixture(),profiles=['one','two'];
  h.useProfile('one',profiles);set(h,[A,one]);add(A,54);h.flush();
  h.useProfile('two',profiles);add(A,135);assert.deepEqual(get(h),empty);
  set(h,[A,one]);assert.deepEqual(get(h),empty);step();add(A,220);h.flush();
  h.useProfile('one',profiles);assert.deepEqual(get(h),empty);set(h,[A,one]);assert.equal(get(h).mean,54);
  h.useProfile('one',profiles);assert.equal(get(h).mean,54);
  h.clear();add(A,66,clock.t);assert.deepEqual(get(h),empty);
  step();add(A,64);assert.equal(get(h).mean,64);
  h.setRetention(0);step();add(A,68);h.flush();assert.equal(get(h).mean,68);
  assert.doesNotMatch(store.dump(),/orbit\.history\.v3\.one\.hour/);
  const cold = init();cold.useProfile('two',profiles);set(cold,[A,one]);assert.equal(get(cold).mean,220);
  cold.useProfile('two',['two']);assert.doesNotMatch(store.dump(),/orbit\.history\.v3\.one\./);
});
check('only live scoring accepts ratings and symbols, never disk, capped at 12',()=>{
  const {h,step,store,add,init}=fixture();
  const labels=['美国 03 #1','日本 02 [0.5x]','🇯🇵 03','美国 04 → 西岸','节点 / 01'];
  const entries=labels.map((name,i)=>({name,key:(i+1).toString(16).repeat(32)}));
  h.setIdentities(entries);
  for(let j=1;j<=16;j++){
    step();for(const name of labels){add(name,j);add(name,j)}
  }
  h.flush();
  for(const name of labels){
    const q=h.assess([name],24,true).get(name);
    assert.equal(q.sessionOnly,true);assert.equal(q.samples,12);assert.equal(q.ok,12);
    assert.equal(q.latest,16);assert.equal(q.median,10.5);
    assert.equal(h.stats(name).samples,0);assert.equal(get(h,name).samples,0);
    assert(!store.dump().includes(name));
  }
  const cold=init();cold.setIdentities(entries);
  assert.equal(cold.assess(labels,24,true).get(labels[0]).samples,0);
  h.clear();assert.equal(h.assess(labels,24,true).get(labels[0]).samples,0);
  step();add(labels[0],9);h.setIdentities([]);
  assert.equal(h.assess(labels,24,true).get(labels[0]).samples,0);
  const blocked='https://user:password@example.invalid/';
  set(h,[blocked,one]);step();add(blocked,4);assert.equal(h.assess([blocked],24,true).get(blocked).samples,0);
});
check('2048 names rotate each hour, active first, capacity warning, isolated reset',()=>{
  const {h,step,clock,messages,init} = fixture();
  const labels = Array.from({length:2048},(_,i)=>'东京 '+String(i+1).padStart(4,'0'));
  const entries = labels.map((name,i)=>({name,key:i.toString(16).padStart(32,'0')}));
  const active = labels.at(-1);
  h.setIdentities(entries);
  for(let round=0;round<10;round++){
    const data = frame(active);
    for(let j=0;j<labels.length;j+=177){
      data.Regions.push({Code:'JP',Nodes:labels.slice(j,j+177).map(n=>sample(n,30+round,clock.t))},{Nodes:[]});
    }
    h.onSnapshot(data);h.onSnapshot(data);h.flush();
    const r = h.assess(labels);
    assert.equal(r.size,2048);
    const now=h.assess(labels,24,true);
    assert.equal([...now.values()].filter(m=>m.latest===30+round).length,2048);
    assert.equal(r.get(active).samples,round+1);
    assert.equal([...r.values()].reduce((n,e)=>n+e.samples,0),(round+1)*256);
    if(round===9)assert.equal([...r.values()].filter(e=>e.samples).length,2048);
    step(HOUR);
  }
  assert.ok(h.coverageLimit);assert.equal(messages.length,1);
  const restored=init();assert.ok(restored.coverageLimit);restored.setIdentities(entries);
  assert.deepEqual(restored.assess(labels),h.assess(labels));
  restored.clear();assert.equal(restored.coverageLimit,false);
  assert.equal(init().coverageLimit,false);
});
check('inactive profiles retain a capacity notice when the library grows',()=>{
  const {h,step,clock} = fixture(), library = Array.from({length:16},(_,i)=>'profile'+i);
  const entries = Array.from({length:256},(_,i)=>({name:'东京 '+i,key:i.toString(16).padStart(32,'0')}));
  h.useProfile(library[0],library.slice(0,1));h.clear();step();h.setIdentities(entries);
  for (let hour=0;hour<14;hour++) {
    h.onSnapshot(frame(A,...entries.map(x=>sample(x.name,210,clock.t))));
    step(HOUR);
  }
  h.flush();assert.equal(h.coverageLimit,false);
  h.useProfile(library[1],library);assert.equal(h.coverageLimit,false);
  h.useProfile(library[0],library);assert.equal(h.coverageLimit,true);
  h.setIdentities(entries);
  const count=get(h,entries[0].name).samples;
  assert.ok(count>0 && count<14);
  step(DAY*7+1);assert.equal(h.coverageLimit,false);
  h.setIdentities(Array(2049).fill(entries[0]));assert.equal(h.coverageLimit,true);
  assert.deepEqual(get(h,entries[0].name),empty);
});
check('session fallback and 4096 readings/hour bound',()=>{
  const {h,add,step,store,init} = fixture();
  set(h,[A,one]);
  for(let i=0;i<4100;i++){add(A,20);step()}
  assert.equal(get(h).samples,4096);assert.ok(h.coverageLimit);
  store.blocked=true;assert.equal(h.flush(),false);assert.equal(h.persistent,false);
  assert.equal(get(h).samples,4096);store.blocked=false;h.clear();
  assert.equal(h.coverageLimit,false);assert.equal(init().stats(A).samples,0);
});
check('batched cutovers match an independent log across restarts and rolling windows',()=>{
  const {h,clock,init,step} = fixture(), records=[], alias='日本  ０２';
  let state=617, current=h;
  const random = n => ((state=(Math.imul(state,1664525)+1013904223)>>>0)>>>8)%n;
  for (let i=0;i<2400;i++) {
    step(1+random(120000));
    const batch=[A,random(2)?B:alias,C].map(name=>({
      name,key:[one,two,three,null][random(4)],delay:random(4)?1+random(800):0,at:clock.t
    }));
    records.push(...batch);
    current.setIdentities(batch.filter(r=>r.key));
    const data=frame(A,...batch.map(r=>sample(r.name,r.delay,r.at)));
    current.onSnapshot(data);current.onSnapshot(data);
    if (i%113===0) { current.flush();current=init(); }
  }
  current.flush();current=init();
  assert.equal(current.coverageLimit,false);
  for (const key of [one,two,three]) for (const names of [[A,B,C],[A,alias,C]]) {
    current.setIdentities(names.map(name=>({name,key})));
    for (const hours of [.25,1,24,168]) {
      const rows=current.assess(names,hours);
      for (const name of names) {
        const series=records.filter(r=>r.name===name && r.key===key && r.at>=clock.t-hours*HOUR);
        const row=rows.get(name), latest=series.at(-1);
        if (!series.length) { assert.deepEqual(row,empty);continue; }
        const sorted=series.map(r=>r.delay).filter(Boolean).sort((a,b)=>a-b), n=sorted.length;
        assert.equal(row.samples,series.length);assert.equal(row.ok,n);
        assert.equal(row.success,Math.round(10000*n/series.length)/100);
        assert.equal(row.firstAt,series[0].at);assert.equal(row.lastAt,latest.at);
        assert.equal(row.latest,latest.delay||null);assert.equal(row.ageMs,clock.t-latest.at);
        assert.equal(row.median,n?(sorted[(n-1)>>1]+sorted[n>>1])/2:null);
        assert.equal(row.p95,n?sorted[Math.ceil(n*.95)-1]:null);
        const mean=sorted.reduce((s,x)=>s+x,0)/n;
        const jitter=Math.sqrt(sorted.reduce((s,x)=>s+(x-mean)**2,0)/n);
        assert.ok(n ? Math.abs(row.mean-mean)<=.005001 : row.mean===null);
        assert.ok(n>1 ? Math.abs(row.jitter-jitter)<=.005001 : row.jitter===null);
      }
    }
  }
});
check('single traversal with 30 days of six samples per hour and 30 labels',()=>{
  const {h,clock,step,init,store,messages} = fixture();h.setRetention(30);
  const entries = Array.from({length:30},(_,i)=>({name:'[高级] 美国 '+(i+1),key:(i+1).toString(16).padStart(32,'0')}));
  const names = entries.map(x=>x.name);h.setIdentities(entries);
  for(let i=0;i<720*6;i++) {
    h.onSnapshot(frame(A,...names.map((n,j)=>sample(n,(i+j)%4 ? 72 : 0,clock.t))));
    step(600000);
  }
  h.flush();
  assert.equal(h.coverageLimit,false);
  const restored = init();restored.setIdentities(entries);
  const before = store.dump(),start=process.hrtime.bigint();
  const rows=restored.assess(names,720),ms=Number(process.hrtime.bigint()-start)/1e6;
  const count = [...rows.values()].reduce((n,row)=>n+row.samples,0);
  assert.equal(count,129600);assert.ok(store.dump()===before);
  for (const [label,row] of rows) {
    assert.equal(row.samples,4320);assert.equal(row.success,75);assert.equal(row.jitter,0);
    assert.equal(row.p95,72);assert.equal(row.median,72);assert.equal(row.firstAt,START);
    assert.equal(row.lastAt,clock.t-600000);assert.equal(row.ageMs,600000);
    for(const [k,v] of Object.entries(restored.stats(label,720))) assert.equal(row[k],v,k);
  }
  assert.ok(restored.summary(720).sizeBytes<=4700000);
  assert.deepEqual(messages,[]);
  console.log('assess 30 days '+count+' measurements in '+ms.toFixed(1)+' ms');
});
console.log('scopehistory: '+scenarios+' offline scenarios passed');
