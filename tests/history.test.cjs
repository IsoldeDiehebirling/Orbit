'use strict';

// Offline only: no browser profile, production storage, network or environment changes.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const OrbitHistory = require('../web/history.js');
const HOUR = 3600000, DAY = 24 * HOUR;
const START = +new Date(2026, 3, 18, 18, 23, 7);
const US = '[高级] 🇺🇸 美国 03', JP = '[高级] 🇯🇵 日本 01';
let passed = 0;
function check(label, task) {
  try { task(); passed++; }
  catch (error) { console.error('Failed:', label); throw error; }
}
class MemoryStorage {
  constructor() { this.data = new Map(); }
  get length() { return this.data.size; }
  key(i) { return [...this.data.keys()][i] ?? null; }
  getItem(key) { return this.data.get(key) ?? null; }
  setItem(key, value) {
    if (this.denyWrites) throw new Error('QuotaExceededError');
    this.data.set(key,String(value));
  }
  removeItem(key) { this.data.delete(key); }
  dump() { return JSON.stringify([...this.data]); }
}
function fixture(start=START) {
  const store = new MemoryStorage(), messages = [];
  const clock = {t:start};
  const init = () => new OrbitHistory({now:() => clock.t, storage:store, notify:msg => messages.push(msg)});
  const h = init();
  return {h,clock,store,messages,init,step:ms => clock.t += ms};
}
const at = t => '/Date(' + t + ')/';
const test = (Name,Delay,t) => ({Name,Delay,At:typeof t === 'number' ? at(t) : t});
const snap = (Node, ...Nodes) => ({Node,Mode:'global',Regions:[{Code:'US',Nodes}]});

check('native idle browser segments survive midnight, overlap and restart',()=>{
  const midnight=+new Date(2026,3,19);
  const f=fixture(midnight-90000); f.step(120000);
  const rows=[[midnight-90000,midnight-60000,300,30],[midnight-60000,midnight,600,60],[midnight,midnight+30000,300,30]];
  f.h.onNativeUsage(rows);f.h.onNativeUsage(rows);
  const usage=f.h.summary(24).traffic;
  assert.deepEqual([usage.down,usage.up,usage.ms],[1200,120,120000]);
  assert.deepEqual(f.h.todayVolume(),{down:300,up:30,ms:30000});
  f.h.flush();const h=f.init();
  assert.deepEqual(h.todayVolume(),{down:300,up:30,ms:30000});
  h.onNativeUsage(rows);f.step(10000);
  h.onNativeUsage([[midnight+25000,midnight+40000,150,15],[],[0,1,0,0],[midnight+30000,midnight+40000,-1,0]]);
  assert.deepEqual(h.todayVolume(),{down:400,up:40,ms:40000});
  assertLightReads(h,24);
});
check('parked native volume does not fabricate chart rate samples',()=>{
  const f=fixture(START);const rows=[];
  for(let i=0;i<90;i++)rows.push([START+i*60000,START+(i+1)*60000,3520,1280]);
  f.step(90*60000);f.h.onNativeUsage(rows);
  const t=f.h.todayVolume();
  assert.deepEqual([Math.round(t.down),Math.round(t.up),t.ms],[316800,115200,90*60000]);
  assertLightReads(f.h,24);
});
function assertLightReads(h, hours) {
  const expected = h.summary(hours);
  assert.deepEqual(h.nodeNames(hours),expected.nodes.map(n=>n.name));
  assert.deepEqual(h.todayVolume(),expected.today);
}

// Count every real observation independently, using the local clock at its
// own timestamp. This also catches records assigned to the wrong repeated hour.
function assertProbeBins(h, hours, samples) {
  const s = h.summary(hours);
  const actual = samples.filter(p => p.t >= s.from && p.t <= s.to);
  const count = a => {
    const ok = a.filter(p => p.up).length;
    return {samples:a.length,ok,success:a.length ? Math.round(10000*ok/a.length)/100 : null};
  };
  const fields = ({samples,ok,success}) => ({samples,ok,success});
  assert.deepEqual(s.probes,count(actual));
  assert.equal(s.hourly.reduce((n,row) => n+row.samples,0),actual.length);
  for (const [i, row] of s.hourly.entries()) {
    const end = s.hourly[i+1]?.at ?? s.to + 1;
    assert.ok(end > row.at && end - row.at <= HOUR + 1);
    const list = actual.filter(p => p.t >= row.at && p.t < end);
    assert.deepEqual(fields(row),count(list));
    const start = new Date(row.at);
    for (const p of list) {
      const here = new Date(p.t);
      assert.equal(start.getHours(),here.getHours());
      assert.equal(start.getDate(),here.getDate());
      assert.equal(start.getTimezoneOffset(),here.getTimezoneOffset());
    }
  }
  for (const row of s.hoursOfDay) {
    assert.deepEqual(fields(row),count(actual.filter(p => new Date(p.t).getHours() === row.hour)));
  }
}

function zoneCases(zone) {
  const offset = t => new Date(t).getTimezoneOffset();
  const boundaries = [];
  // Determine transitions using this child's own time zone database.
  for (let stop = Date.UTC(2026,0,1); stop <= Date.UTC(2027,0,1); stop += 12*HOUR) {
    let a = stop - 12*HOUR, z = stop;
    if (offset(a) === offset(z)) continue;
    while (z - a > 1) {
      const mid = a + Math.floor((z - a)/2);
      if (offset(mid) === offset(a)) a = mid;
      else z = mid;
    }
    boundaries.push(z);
  }
  if (zone === 'Asia/Kathmandu') assert.equal(Math.abs(offset(START)) % 60,45);
  if (zone === 'Asia/Kolkata') assert.equal(Math.abs(offset(START)) % 60,30);
  if (zone === 'America/New_York' || zone === 'Australia/Lord_Howe') assert.equal(boundaries.length,2);
  if (zone === 'Australia/Lord_Howe') {
    assert.ok(boundaries.every(t => Math.abs(offset(t-1)-offset(t)) === 30));
  }
  if (!boundaries.length) boundaries.push(+new Date(2026,2,8,0,0,0));
  for (const t of boundaries) {
    const {h,clock,init} = fixture(t-4*HOUR);
    const times = new Set([t-1,t,t+1,t+15*60000,t+30*60000]);
    for (let now = clock.t; now < t+4*HOUR; now += 221123) times.add(now);
    const samples = [];
    for (const now of [...times].sort((a,b)=>a-b)) {
      clock.t = now;
      const up = samples.length%5 !== 0;
      h.onProbe({Status:up ? 'Up' : 'Down'},300);
      samples.push({t:now,up});
    }
    clock.t = t+4*HOUR;
    for (const hours of [8,4.5,4,3.75,0.75]) {
      assertProbeBins(h,hours,samples);
      assertProbeBins(init(),hours,samples);
    }
    // A local day may span 23, 23.5, 24, 24.5 or 25 hours. Today is independent
    // of the 24-hour analysis window, even on the longer autumn day.
    const d = new Date(t);
    const begin = +new Date(d.getFullYear(),d.getMonth(),d.getDate());
    const end = +new Date(d.getFullYear(),d.getMonth(),d.getDate()+1);
    const f = fixture(begin);
    let covered = 0;
    for (let now = begin; now < end; now += HOUR/4) {
      f.clock.t = now; f.h.onTraffic(100,50);
      f.step(1000); f.h.onTraffic(100,50);
      covered++;
    }
    f.clock.t = end-1;
    const expected = {down:100*covered,up:50*covered,ms:covered*1000};
    assert.deepEqual(f.h.todayVolume(),expected);
    assert.deepEqual(f.h.summary(24).today,expected);
    assert.equal(f.h.summary(48).hourly.reduce((n,x)=>n+x.ms,0),expected.ms);
    f.step(1);
    assert.deepEqual(f.h.todayVolume(),{down:null,up:null,ms:0});
  }
  // Reopen a bucket written in a zone whose hour starts 15 minutes later.
  // The four observations now fall into two different local hourly bins.
  const start = +new Date(2026,0,15,12,15), f = fixture(start+HOUR);
  const points = [10,44,45,59].map((m,i) => ({t:start+m*60000,up:i%2===0}));
  const packed = points.map(p => (p.t-start).toString(36) + (p.up ? '' : ':0')).join('.');
  f.store.setItem('orbit.history.v2.hour.'+start,JSON.stringify([[],[],packed,[],[]]));
  const restored = f.init();
  assertProbeBins(restored,2,points);
  assert.deepEqual(restored.summary(2).hourly.slice(-2).map(r=>r.samples),[2,2]);
}
if (process.argv[2] === '--history-zone') {
  zoneCases(process.argv[3]);
  return;
}

check('browser and CommonJS, empty data differs from observed zero', () => {
  assert.equal(OrbitHistory, OrbitHistory.OrbitHistory);
  const sandbox = {localStorage:new MemoryStorage()};
  vm.runInNewContext(fs.readFileSync(require.resolve('../web/history.js'), 'utf8'), sandbox);
  assert.equal(typeof sandbox.OrbitHistory,'function');
  assert.equal(typeof sandbox.OrbitHistory.prototype.nodeProfile,'function');
  assert.equal(typeof sandbox.OrbitHistory.prototype.nodeNames,'function');
  assert.equal(typeof sandbox.OrbitHistory.prototype.todayVolume,'function');
  const {h} = fixture(), s = h.summary();
  assert.equal(s.retention,7);
  assert.equal(s.persistent,true);
  assert.deepEqual(s.probes,{samples:0,ok:0,success:null});
  assert.deepEqual(s.traffic,{down:null,up:null,ms:0});
  assert.deepEqual(s.today,s.traffic);
  assert.deepEqual(s.outages,{count:0,durationMs:null,latestAt:null});
  assert.equal(s.hoursOfDay.length,24);
  assert.equal(s.hourly.length,25);
  assert.equal(new Date(s.hourly[0].at).getMinutes(),0);
  assert.ok(s.hourly.every(x => x.down === null && x.ms === 0 && x.success === null));
  assert.deepEqual(h.stats(US),{samples:0,mean:null,jitter:null,success:null,latest:null,ageMs:null});
  assertLightReads(h,24);
});

check('nodeNames includes active-only and timeout-only entries with canonical privacy filtering', () => {
  const {h,clock,step,init} = fixture();
  h.onSnapshot(snap(US,test('  '+JP,0,clock.t),test(JP,50,clock.t),
    test('10.20.30.40',120,clock.t),test('未测',-1,clock.t)));
  step(4000); h.onSnapshot(snap(US));
  assert.deepEqual(h.nodeNames(),[US,JP]);
  assertLightReads(h,24);
  step(HOUR-4000);
  assert.deepEqual(h.nodeNames(1),[US,JP]);
  step(1); assert.deepEqual(h.nodeNames(1),[US]);
  step(3999); assert.deepEqual(h.nodeNames(1),[]);
  h.flush();
  assert.deepEqual(init().nodeNames(1),[]);
  assert.deepEqual(init().nodeNames(2),[US,JP]);
  h.clear(); assert.deepEqual(h.nodeNames(),[]);
});

check('light reads match full analytics under random sparse input, clipping and reload', () => {
  const {h,clock,step,init} = fixture(+new Date(2026,1,1,23,59,59,750));
  let seed = 92034;
  const rand = n => ((seed = (Math.imul(seed,1664525)+1013904223)>>>0) % n);
  const names = [US,JP,'新加坡 03','[基础] 香港 01','线路 B','上海 直连','test.invalid'];
  for (let i = 0; i < 720; i++) {
    if (i%19 === 1) step(16*HOUR + rand(HOUR));
    const name = names[rand(names.length)];
    h.onSnapshot(snap(name,test(name,rand(101)-1,clock.t),test(names[rand(names.length)],0,clock.t)));
    h.onTraffic(rand(2) ? rand(100000) : 0,rand(10000));
    step(250+rand(1500));
    h.onSnapshot(snap(name));
    h.onTraffic(rand(9) ? rand(50000) : -1,rand(20000));
    if (i%4 === 0) h.onProbe({Status:['Up','Down','Unknown'][rand(3)]});
    if (i%15 === 0) assertLightReads(h,1+rand(360));
    step(rand(5000));
  }
  h.flush();
  const reopened = init();
  for (const hours of [1/600,0.75,1,4,23,24,168,720,Infinity,0,NaN]) {
    assertLightReads(h,hours);
    assertLightReads(reopened,hours);
    assert.deepEqual(h.nodeNames(hours),reopened.nodeNames(hours));
  }
  step(-4410);
  assertLightReads(h,24);
  step(2*DAY);
  h.setRetention(1); assertLightReads(h,168);
  assert.deepEqual(h.nodeNames(168),[]);
  h.clear(); assertLightReads(h,24);
});

check('local dates, half-hour offsets, fractional DST and zone changes on reload', () => {
  const {spawnSync} = require('node:child_process');
  for (const tz of ['Asia/Shanghai','Asia/Kolkata','Asia/Kathmandu','America/New_York',
    'America/St_Johns','Australia/Lord_Howe']) {
    const child = spawnSync(process.execPath,[__filename,'--history-zone',tz],
      {env:{...process.env,TZ:tz},encoding:'utf8',windowsHide:true,timeout:15000});
    assert.equal(child.status,0,tz + ' ' + (child.error || child.stderr || child.stdout));
  }
});

check('node profile separates missing, timeout, one success and missing polls', () => {
  const {h,clock,step} = fixture();
  const empty = {name:US,from:START-DAY,to:START,samples:0,ok:0,timeout:0,
    mean:null,jitter:null,success:null,latest:null,ageMs:null,
    min:null,median:null,p95:null,max:null,points:[]};
  h.onSnapshot(snap(US,test(US,-1,clock.t),test(JP,99,clock.t),test(US,40,clock.t+1)));
  assert.deepEqual(h.nodeProfile(US),empty);
  h.onSnapshot(snap(US,test(US,0,clock.t)));
  assert.deepEqual(h.nodeProfile(US),{...empty,samples:1,timeout:1,success:0,ageMs:0,
    points:[{at:START,delay:0}]});
  step(HOUR); h.onSnapshot(snap(US,test(US,-1,clock.t)));
  step(HOUR); h.onSnapshot(snap(US,test(US,51,clock.t),test(US,88,clock.t)));
  step(2200);
  assert.deepEqual(h.nodeProfile('  '+US+'  '),{...empty,from:clock.t-DAY,to:clock.t,
    samples:2,ok:1,timeout:1,mean:51,success:50,latest:51,ageMs:2200,
    median:51,p95:51,min:51,max:51,points:[{at:START,delay:0},{at:START+2*HOUR,delay:51}]});
});

check('ordered profile, successful RTT median and nearest-rank P95 after reload', () => {
  const {h,clock,step,store,init} = fixture();
  const expected = [];
  for (const delay of [0,1000,...Array.from({length:19},(_,i) => 19-i),0]) {
    h.onSnapshot(snap(US,test(US,delay,clock.t)));
    expected.push({at:clock.t,delay});
    step(600000);
  }
  h.flush();
  const restored = init(), before = store.dump(), p = restored.nodeProfile(US);
  assert.deepEqual(p.points,expected);
  assert.deepEqual(p,h.nodeProfile(US));
  assert.equal(p.samples,22);
  assert.equal(p.ok,20);
  assert.equal(p.timeout,2);
  assert.equal(p.success,90.91);
  assert.equal(p.min,1);
  assert.equal(p.max,1000);
  assert.equal(p.median,10.5);
  assert.equal(p.p95,19);
  assert.equal(p.mean,59.5);
  assert.equal(p.latest,null);
  assert.equal(p.ageMs,600000);
  for (const [key,v] of Object.entries(restored.stats(US))) assert.equal(p[key],v,key);
  const odd = restored.nodeProfile(US,20/6);
  assert.equal(odd.ok,19);
  assert.equal(odd.median,10);
  assert.equal(odd.p95,19);
  p.points[0].delay = 999;
  p.points.length = 1;
  assert.deepEqual(restored.nodeProfile(US).points,expected);
  assert.equal(store.dump(),before,'profile reads must not write to storage');
});

check('profile respects inclusive boundaries, gaps, retention, clock and clear', () => {
  const {h,clock,step,init} = fixture();
  const add = delay => h.onSnapshot(snap(US,test(US,delay,clock.t)));
  add(18); step(1); add(19); step(HOUR-1); add(20);
  assert.deepEqual(h.nodeProfile(US,1).points.map(p=>p.delay),[18,19,20]);
  step(1);
  assert.deepEqual(h.nodeProfile(US,1).points.map(p=>p.delay),[19,20]);
  step(-2);
  assert.deepEqual(h.nodeProfile(US,1).points.map(p=>p.delay),[18,19]);
  step(DAY+1); add(0);
  assert.deepEqual(h.nodeProfile(US).points.map(p=>p.delay),[20,0]);
  assert.equal(h.nodeProfile(US,48).samples,4);
  assert.equal(h.nodeProfile(US,NaN).samples,2);
  assert.equal(h.nodeProfile(US,1e6).from,clock.t-30*DAY);
  h.setRetention(1);
  assert.deepEqual(init().nodeProfile(US,48).points.map(p=>p.delay),[20,0]);
  const old = snap(US,test(US,0,clock.t));
  h.clear(); h.onSnapshot(old);
  assert.deepEqual(h.nodeProfile(US,720).points,[]);
  assert.deepEqual(init().nodeProfile(US,720).points,[]);
  step(1); add(100);
  assert.deepEqual(h.nodeProfile(US,720).points,[{at:clock.t,delay:100}]);
  h.setRetention(0);
  step(1); add(200);
  assert.equal(h.nodeProfile(US).latest,200);
  assert.equal(init().nodeProfile(US).samples,0);
});

check('Clash time parsing, uniqueness across groups, reload and stale reads', () => {
  const {h,clock,step,init} = fixture();
  const t = clock.t;
  const first = snap(US,test(US,120,t),test(JP,0,t),test('未测',-1,t),test('空日期',45,null));
  first.Regions.push({Code:'OTHER',Nodes:[test(US,120,t)]});
  first.Regions.push({Code:'BROKEN',Error:'测速异常',Nodes:[test('错误组',120,t)]});
  h.onSnapshot(first);
  step(4000); h.onSnapshot(first);
  assert.deepEqual(h.stats(US),{samples:1,mean:120,jitter:null,success:100,latest:120,ageMs:4000});
  assert.deepEqual(h.stats(JP),{samples:1,mean:null,jitter:null,success:0,latest:null,ageMs:4000});
  assert.equal(h.summary().nodes.length,2);
  h.onSnapshot(snap(US,test(US,80,'/Date(' + clock.t + '+0800)/')));
  step(4000); h.onSnapshot(snap(US,test(US,0,new Date(clock.t).toISOString())));
  step(4000); h.onSnapshot(snap(US,test(US,1,t),test(US,12,clock.t + 1),test(JP,7,'/Date(-62135596800000)/')));
  assert.deepEqual(h.stats(US),{samples:3,mean:100,jitter:20,success:66.67,latest:null,ageMs:4000});
  assert.equal(h.stats(JP).samples,1);
  h.flush();
  const restored = init();
  restored.onSnapshot(first);
  assert.deepEqual(restored.stats(US),h.stats(US));
  assert.deepEqual(restored.summary().nodes,h.summary().nodes);
});

check('selection time requires repeated matching observations and global mode', () => {
  const {h,step} = fixture();
  h.onSnapshot(snap(US));
  step(4000); h.onSnapshot(snap(US));
  step(1000); h.onSnapshot(snap(JP));
  step(5000); h.onSnapshot(snap(JP));
  step(4000); h.onSnapshot({Error:'temporarily unavailable'});
  step(4000); h.onSnapshot(snap(JP));
  step(60000); h.onSnapshot(snap(JP));
  step(1000); h.onSnapshot({...snap(JP),Mode:'rule'});
  step(1000); h.onSnapshot(snap(JP));
  assert.deepEqual(h.summary().nodes.map(n => [n.name,n.durationMs]),[[JP,5000],[US,4000]]);
});

check('trapezoids, missing rates, browser suspension, backwards clock and reload', () => {
  const {h,step,init} = fixture();
  h.onTraffic(100,20);
  assert.equal(h.summary().traffic.down,null);
  step(1000); h.onTraffic(300,60);
  assert.deepEqual(h.summary().traffic,{down:200,up:40,ms:1000});
  step(1000); h.onTraffic(-1,-1);
  step(1000); h.onTraffic(555,22);
  step(70000); h.onTraffic(0,0);
  step(1000); h.onTraffic(0,0);
  step(1000); h.onTraffic(NaN,22);
  step(1000); h.onTraffic(100,20);
  step(1000); h.onTraffic(100,20);
  step(-800); h.onTraffic(5000,5000);
  step(1000); h.onTraffic(2000,2000);
  assert.deepEqual(h.summary().traffic,{down:300,up:60,ms:3000});
  h.flush();
  const r = init();
  step(1000); r.onTraffic(1e5,1e5);
  assert.deepEqual(r.summary().traffic,{down:300,up:60,ms:3000});
});

check('day, hour and quarter edges split measured intervals without double counting', () => {
  const midnight = +new Date(2026, 5, 20, 0, 0, 0);
  const {h,step,init} = fixture(midnight-500);
  h.onSnapshot(snap(US)); h.onTraffic(0,100);
  step(1000); h.onSnapshot(snap(US)); h.onTraffic(400,100);
  assert.deepEqual(h.summary().traffic,{down:200,up:100,ms:1000});
  assert.deepEqual(h.summary().today,{down:150,up:50,ms:500});
  assert.equal(h.summary().daily.at(-2).down,50);
  assert.equal(h.summary().hourly.at(-1).down,150);
  assert.equal(h.summary().nodes[0].durationMs,1000);
  step(15 * 60000 - 1000); h.onTraffic(300,125);
  step(1000); h.onTraffic(300,125); h.flush();
  const s = init().summary();
  assert.deepEqual(s.traffic,{down:500,up:225,ms:2000});
  assert.deepEqual(s.today,{down:450,up:175,ms:1500});
  assert.equal(s.daily.reduce((n,b) => n + b.down,0),500);
  assert.equal(s.hourly.reduce((n,b) => n + b.ms,0),2000);
  assert.deepEqual(h.summary(0.25).traffic,{down:300,up:125,ms:1000});
});

check('observed zero, boundary clipping and unobserved gaps', () => {
  const {h,step} = fixture();
  h.onTraffic(0,0); step(1000); h.onTraffic(0,0);
  assert.deepEqual(h.summary().traffic,{down:0,up:0,ms:1000});
  step(1800000); h.onTraffic(200,100); step(1000); h.onTraffic(200,100);
  assert.deepEqual(h.summary(0.5 / 3600).traffic,{down:100,up:50,ms:500});
  assert.deepEqual(h.summary(0.5).traffic,{down:200,up:100,ms:1000});
  step(1); h.onTraffic(1e3,1e3);
  assert.equal(h.summary().traffic.ms,2000);
});

check('probe denominator, observed outage length and unknown/idle gaps', () => {
  const {h,clock,step,init} = fixture();
  const send = (Status,delta=60000,Port=7897,interval=60) => {
    step(delta); h.onProbe({Port,Status,Detail:'DO_NOT_PERSIST'},interval);
  };
  send('Up'); send('Down');
  assert.equal(h.summary().outages.durationMs,null);
  send('Down'); send('Up'); send('Unknown'); send('Idle');
  assert.deepEqual(h.summary().probes,{samples:4,ok:2,success:50});
  assert.deepEqual(h.summary().outages,{count:1,durationMs:60000,latestAt:START + 120000});
  send('Down'); send('Unknown'); send('Down'); send('Down',120000);
  send('Down',30000,8888,300); send('Down',300000,8888,300);
  const s = h.summary();
  assert.deepEqual(s.probes,{samples:9,ok:2,success:22.22});
  assert.deepEqual(s.outages,{count:5,durationMs:360000,latestAt:clock.t - 300000});
  assert.equal(s.hoursOfDay.reduce((n,b) => n + b.samples,0),9);
  assert.deepEqual(init().summary().outages,s.outages);
  assert.equal(h.summary(1/60).outages.durationMs,60000);
});

check('cross-hour continuity and restart isolation', () => {
  const {h,step,init} = fixture(+new Date(2026, 1, 1, 0, 59, 30));
  h.onProbe({Status:'Down'});
  step(60000); h.onProbe({Status:'Down'});
  const s = h.summary();
  assert.equal(s.hourly.at(-1).samples,1);
  assert.equal(s.hourly.at(-2).samples,1);
  assert.equal(s.hoursOfDay[0].success,0);
  assert.equal(s.hoursOfDay[2].success,null);
  assert.equal(s.outages.count,1);
  assert.equal(s.outages.durationMs,60000);
  const r = init(); step(60000); r.onProbe({Status:'Down'});
  assert.equal(r.summary().outages.count,2);
  assert.equal(r.summary().outages.durationMs,60000);
});

check('private snapshot fields and arbitrary reasons never enter persistence', () => {
  const {h,store,clock,step,init} = fixture();
  const sensitive = ['10.1.2.3','https://sample.invalid/link','US 03 @private','example.com',
    '名称已隐藏','abcd:abcd:abcd::1','Token abc','\x1b[1mHidden','api_key=secret','1234567890123456',
    'aabbccdd-1122-3344-5566-aabbccddeeff','订阅地址','password hello','DIRECT'];
  h.onSnapshot({...snap(US, test(US,215,clock.t), ...sensitive.map(n => test(n,70,clock.t))),
    Locations:'PRIVATE_COORDINATES', RuleSummary:'PRIVATE_ROUTING', IP:'10.1.2.3'});
  h.onProbe({Status:'Up',Port:7897,Country:'PRIVATE_COUNTRY',Detail:'PRIVATE_URL'});
  for (const n of sensitive) h.onSwitch(n,'manual');
  h.onSwitch(US,'manual'); h.onSwitch(US,'manual');
  step(3000); h.onSwitch(JP,'auto');
  step(3000); h.onSwitch(US,'PRIVATE_REASON');
  const dumped = store.dump();
  assert.doesNotMatch(dumped,/PRIVATE_|10\.1\.2\.3|sample\.invalid|Token|password|123456|secret|订阅/);
  const summary = init().summary();
  assert.deepEqual(summary.nodes.map(n => n.name),[US]);
  assert.deepEqual(summary.switches.map(s => s.reason),['切换','自动切换','手动切换']);
  assert.ok(summary.sizeBytes > 0);
  for (const n of [...sensitive,null,{},123]) {
    const p = h.nodeProfile(n);
    assert.equal(p.name,'','never echo private, hidden or malformed labels');
    assert.equal(p.samples,0);
    assert.deepEqual(p.points,[]);
  }
  assert.deepEqual(h.nodeProfile(US).points,[{at:START,delay:215}]);
});

check('retention 1, 7, 30 days, exact cutoff and cleanup on load', () => {
  const {h,step,clock,init} = fixture();
  assert.equal(h.setRetention(90),false);
  assert.equal(h.retention,7);
  h.setRetention(30);
  h.onSnapshot(snap(US,test(US,90,clock.t))); h.onProbe({Status:'Up'});
  step(1000); h.onSnapshot(snap(US,test(US,110,clock.t))); h.flush();
  step(DAY - 1000);
  assert.equal(h.stats(US,24).samples,2);
  step(1);
  assert.equal(h.stats(US,24).samples,1);
  assert.equal(h.stats(US,168).samples,2);
  assert.equal(h.setRetention(1),true);
  assert.equal(init().stats(US,720).samples,1);
  assert.equal(h.setRetention(7),true);
  assert.equal(h.stats(US,168).samples,1);
  step(8 * DAY);
  assert.equal(init().stats(US,720).samples,0);
  h.setRetention(30);
  h.onSnapshot(snap(JP,test(JP,123,clock.t))); h.flush();
  step(29 * DAY);
  assert.equal(init().stats(JP,720).samples,1);
  step(DAY + 1);
  assert.equal(init().summary(720).nodes.length,0);
});

check('clear never re-imports cached tests, session-only writes no history', () => {
  const {h,step,clock,store,init} = fixture();
  store.setItem('orbit.prefs.v1','unrelated');
  const old = snap(US,test(US,123,clock.t));
  h.onSnapshot(old); h.onSwitch(US,'manual');
  assert.equal(h.clear(),true); h.onSnapshot(old);
  assert.equal(h.stats(US).samples,0);
  const after = init(); after.onSnapshot(old);
  assert.equal(after.stats(US).samples,0);
  assert.equal(after.summary().switches.length,0);
  step(1000); after.onSnapshot(snap(US,test(US,155,clock.t))); after.flush();
  assert.equal(after.stats(US).samples,1);
  assert.equal(after.setRetention(0),true);
  assert.equal(after.summary().persistent,false);
  assert.equal(after.summary().sizeBytes,0);
  step(1000); after.onProbe({Status:'Up'}); after.onSwitch(JP,'external');
  after.onSnapshot(snap(US,test(US,178,clock.t))); after.flush();
  assert.equal(after.summary().switches.length,1);
  assert.equal(after.stats(US).samples,1);
  assert.equal(store.getItem('orbit.prefs.v1'),'unrelated');
  assert.doesNotMatch(store.dump(),/高级|日本|美国|\.hour\./);
  const fresh = init();
  assert.equal(fresh.retention,0);
  assert.equal(fresh.summary().probes.samples,0);
  assert.equal(after.setRetention(7),true);
  assert.equal(init().summary().nodes.length,0);
});

check('storage error fallback, corrupt data and explicit cleanup', () => {
  const {h,store,messages,step,init} = fixture();
  h.onSwitch(US,'manual');
  store.denyWrites = true;
  step(2000); h.onSwitch(JP,'auto'); h.onProbe({Status:'Down'});
  assert.equal(h.summary().persistent,false);
  assert.equal(h.summary().switches.length,2);
  assert.equal(messages.length,1);
  store.denyWrites = false;
  assert.equal(h.clear(),true);
  assert.equal(init().summary().switches.length,0);
  store.setItem('orbit.history.v2.hour.' + (START - START % HOUR), '{not JSON');
  const restored = init();
  assert.equal(restored.summary().probes.success,null);
  assert.ok(messages.some(msg=>msg.includes('格式异常')));
  const memory = new OrbitHistory({storage:{getItem(){throw new Error('denied')}},now:() => START});
  memory.onProbe({Status:'Up'});
  assert.equal(memory.flush(),false);
  assert.equal(memory.summary().probes.success,100);
  assert.equal(memory.clear(),false);
  assert.equal(memory.summary().probes.samples,0);
});

check('bounded storage and real-world 30-node, 30-day cadence', () => {
  const {h,store,clock,step,init,messages} = fixture(+new Date(2026, 0, 1));
  h.setRetention(30);
  const names = Array.from({length:30}, (_,i) => '[高级] 美国 ' + String(i+1).padStart(2,'0'));
  for (let i = 0; i < 30*24*6; i++) {
    h.onSnapshot(snap(names[0], ...names.map((name,j) => test(name,(i+j)%4 ? 240 : 0,clock.t))));
    if (i%6 === 0) h.onProbe({Status:'Up'});
    step(600000);
  }
  h.flush();
  const restored = init(), s = restored.summary(720);
  assert.equal(s.nodes.length,30);
  assert.equal(s.nodes[0].samples,4320);
  assert.equal(s.nodes[0].success,75);
  assert.equal(s.probes.samples,720);
  const begin = process.hrtime.bigint();
  const profiles = names.map(n => restored.nodeProfile(n,720));
  const elapsed = Number(process.hrtime.bigint() - begin) / 1e6;
  assert.equal(profiles.reduce((n,p)=>n+p.points.length,0),129600);
  for (const p of profiles) {
    assert.equal(p.ok,3240);
    assert.equal(p.timeout,1080);
    assert.equal(p.success,75);
    assert.equal(p.p95,240);
    assert.equal(p.jitter,0);
    assert.ok(p.points.every((v,i) => !i || v.at - p.points[i-1].at === 600000));
  }
  console.log('nodeProfile: 30 nodes, 129600 observations in ' + elapsed.toFixed(1) + ' ms');
  assert.ok(s.sizeBytes < 4300000);
  assert.ok(store.length <= 722);
  assert.deepEqual(messages,[]);
  step(31 * DAY);
  h.flush();
  assert.ok(store.length <= 1);
});

check('full 30-day volume, 30s probes and mixed outage persistence', () => {
  const start = +new Date(2026,0,1), {h,clock,store,init,messages} = fixture(start);
  h.setRetention(30);
  const names = ['🇭🇰 香港','🇯🇵 日本','🇸🇬 新加坡','🇨🇳 台湾','🇺🇸 美国']
    .flatMap(country => ['[高级]','[基础]'].flatMap(tier =>
      [1,2,3].map(n => tier + ' ' + country + ' 0' + n)));
  let tests = [];
  for (let i = 0; i <= 3600; i++) {
    clock.t = start + i * 1000;
    h.onTraffic(1234567,157924);
    if (i % 600 === 33) tests = names.map((name,j) => test(name,j % 6 < 3 ? 240 : 0,clock.t - j*500));
    if (i % 4 === 0) h.onSnapshot(snap(names[0],...tests));
    if (i % 30 === 3) h.onProbe({Status:i % 900 < 34 ? 'Down' : 'Up',Port:7897},30);
  }
  h.flush();
  // Reuse this full, measured test hour at successive epochs. This exercises
  // the complete loader and retention boundary without 2.6 million UI ticks.
  const key = 'orbit.history.v2.hour.', packed = store.getItem(key + start);
  for (let i = 1; i < 720; i++) store.setItem(key + (start+i*HOUR),packed);
  clock.t = start + 720*HOUR;
  const s = init().summary(720);
  assert.equal(s.nodes.length,30);
  assert.equal(s.nodes[0].durationMs,720*HOUR);
  assert.equal(s.probes.samples,86400);
  assert.equal(s.probes.ok,112*720);
  assert.equal(s.outages.count,4*720);
  assert.equal(s.outages.durationMs,120000*720);
  assert.equal(s.traffic.ms,720*HOUR);
  assert.equal(s.traffic.down,1234567*3600*720);
  assert.ok(s.sizeBytes < 4700000);
  assert.deepEqual(messages,[]);
});

check('isolates two US 03 aliases and removes the deleted profile only',()=>{
  const {h,clock,store,init}=fixture();
  const keys=['aaaa','bbbb'];
  h.useProfile('aaaa',keys);h.setRetention(1);
  h.onSnapshot(snap(US,test(US,44,clock.t)));h.onSwitch(US,'manual');
  assert.deepEqual(h.nodeNames(24),[US]);
  h.useProfile('bbbb',keys);
  assert.deepEqual(h.nodeNames(24),[]);
  assert.equal(h.retention,7);
  h.onSnapshot(snap(US,test(US,322,clock.t)));h.onSwitch(US,'auto');
  h.useProfile('aaaa',keys);
  assert.equal(h.retention,1);
  assert.equal(h.summary(24).switches.length,1);
  assert.equal(store.dump().includes('orbit.history.v3.bbbb.'),true);
  assert.equal(store.dump().includes('orbit.history.v3.aaaa.'),true);
  h.useProfile('aaaa',['aaaa']);
  assert.equal(store.dump().includes('orbit.history.v3.bbbb.'),false);
  const next=init();next.useProfile('aaaa',['aaaa']);
  assert.deepEqual(next.nodeNames(24),[US]);
  next.useProfile('',[]);
  assert.equal(store.dump().includes('orbit.history.v3.'),false);
});

check('excess data keeps recent hours and unrelated settings', () => {
  const start = +new Date(2026,0,1), {h,clock,store,init,messages} = fixture(start);
  h.setRetention(30);
  const names = Array.from({length:180},(_,i) => '[高级] 日本线路 ' + i);
  h.onSnapshot(snap(US,...names.map(name => test(name,100,clock.t))));
  h.onSwitch(US,'manual');
  const key = 'orbit.history.v2.hour.', packed = store.getItem(key + start);
  for (let i = 1; i < 720; i++) store.setItem(key + (start+i*HOUR),packed);
  store.setItem('other-profile','keep');
  clock.t = start + 720*HOUR;
  const s = init().summary(720);
  assert.ok(s.sizeBytes <= 4700000);
  assert.equal(s.switches[0].at,start+719*HOUR);
  assert.equal(store.getItem('other-profile'),'keep');
  assert.ok(packed.length * 720 > 2350000);
  assert.equal(store.getItem(key + start),null);
  assert.equal(messages.filter(m => m.includes('容量上限')).length,1);
});
console.log('history.js: ' + passed + ' offline scenarios passed');
