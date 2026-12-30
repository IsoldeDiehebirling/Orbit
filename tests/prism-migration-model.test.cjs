'use strict';
// Use the real report builder in an isolated JS runtime; never read local configurations.
const vm=require('node:vm'),path=require('node:path'),assert=require('node:assert/strict'),fs=require('node:fs');
const web=process.env.ORBIT_WEB||path.resolve(__dirname,'../web'),now=1800000000000;
const pure=require(path.join(web,'prism-migration-model.js'));
const env={Date:{now:()=>{throw Error('clock must be injected')}}};
env.window=env;
for(const name of ['prism-diagnostics.js','prism-migration-model.js'])
  vm.runInNewContext(fs.readFileSync(path.join(web,name),'utf8'),env,{filename:name,timeout:1000});
const id='secret_521',token='f'.repeat(32),message='https://user:secret@private.example/secret';
const profile={id,name:message,revision:2,count:33,available:33,skipped:0,groupCount:2,routeInfo:{total:2,usable:true,skipped:0}};
const s={epoch:3,engine:'native',running:true,profileId:id,preferred:id,startedAt:now-800000,port:17897,mode:'rule',
  profiles:[profile],selected:message,networkRecovery:{generation:3,phase:'watching'},applied:{dns:'system',ipv6:false,useProvider:true},
  lease:'external',tun:{phase:'off',active:false},proxyReview:{local:true,ready:true,port:7897,reason:message},
  takeoverKey:token,trial:{phase:'idle',active:false,reason:message,canStart:true}};
const local={epoch:3,checkedAt:now-200,port:17897,running:true,listenerKnown:true,listener:true,
  lease:'external',proxyOn:true,managed:false,pac:false,autoDetect:false,owner:'verge',systemPort:7897,login:'own',
  previousSource:'current',previousCount:2,previousNew:0,previousKept:2,previousOwner:'verge',previousPort:7897,tun:false};
const ids=['profile','route','trial','independence','rollback'],actions=['','verge','library','subs','profiles','routes','transfer','health','recovery','independence','readiness','network','settings','refresh'];
const freeze=o=>{if(o&&typeof o==='object'&&!Object.isFrozen(o)){Object.freeze(o);Object.values(o).forEach(freeze)}return o};
let count=0;
function run(state={},q={},params={}){
  const input={state:{...s,...state},local:q&&{...local,...q},trialReady:true,now,...params};
  if(!input.rows)input.rows=env.PrismDiagnostics(input);
  freeze(input);
  const res=pure(input),json=JSON.stringify(res);
  assert.equal(json,JSON.stringify(env.PrismMigrationModel(input)));
  assert.deepEqual(res.steps.map(x=>x.id),ids);
  assert.doesNotMatch(json,/17897|7897|secret|private\.example|https:|fff{20}|undefined|NaN/);
  for(const x of [...res.steps,res]){
    assert.ok(x.title&&x.detail&&x.detail.length<=110,x.detail);
    assert.ok(actions.includes(x.action));
    assert.equal(!!x.action,!!x.label);
    assert.ok(['good','warn','bad','info','unknown'].includes(x.tone));
  }
  assert.equal(res.confirmed,res.steps.filter(x=>x.tone==='good').length);
  assert.equal(res.issues,res.steps.filter(x=>['warn','bad'].includes(x.tone)).length);
  const index=Object.fromEntries(res.steps.map(x=>[x.id,x]));
  assert.equal(index[res.focus].action,res.action);
  count++;return {...index,top:res};
}
const owned=(x={},q={},extra={})=>run({lease:'owned',trial:{phase:'kept',active:false},...x},
  {owner:'orbit',systemPort:s.port,lease:'owned',previousSource:'lease',previousCount:0,previousKept:0,previousNew:0,comparedAt:now-5000,...q},extra);
const preview=run();
assert.equal(preview.top.focus,'trial');assert.equal(preview.top.action,'transfer');
assert.equal(preview.trial.text,'可选试运行');assert.equal(preview.profile.tone,'good');assert.equal(preview.independence.tone,'info');
assert.match(preview.trial.detail,/Clash Verge/);
const idle={running:false,profileId:'',port:0,selected:'',preferred:''};
assert.equal(run({...idle,profiles:[]}).top.action,'verge');
assert.equal(run({...idle,libraryClosed:true}).top.action,'library');
assert.equal(run(idle).top.action,'profiles');
assert.equal(run({...idle,profiles:[profile,{id:'second'}]}).top.action,'subs');
for(const state of [{parallel:true},{testing:true},{readOnly:true},{running:null}]){
  const summary=run(state);assert.equal(summary.top.action,'');assert.equal(summary.top.confirmed,0);
}
for(const change of [{available:0},{count:0,available:0},{review:true},{error:message}]){
  const r=run({profiles:[{...profile,...change}]});assert.equal(r.top.focus,'profile');assert.notEqual(r.trial.text,'可选试运行');
}
assert.equal(run({profiles:[{...profile,skipped:1}]}).profile.tone,'warn');
assert.equal(run({profiles:[{...profile,available:32}]}).profile.tone,'warn');
assert.equal(run({profiles:[{...profile,available:33.4}]}).profile.tone,'unknown');
assert.equal(run({profiles:[{...profile,routeInfo:{total:2,usable:false,skipped:1}}]}).route.action,'network');
assert.equal(run({mode:'direct'}).top.focus,'route');
assert.equal(run({balanced:true}).route.tone,'info');
assert.equal(run({applied:{useProvider:false}}).route.text,'仅本地规则');
assert.equal(run({defaultTarget:'DIRECT'}).route.text,'默认直连');
assert.equal(run({mode:'global'}).route.text,'全局模式');
for(const q of [null,{checkedAt:now+1},{checkedAt:now-60000},{checkedAt:0},{checkedAt:NaN},{epoch:2},{port:4477},
  {running:false},{lease:'off'},{stale:true},{desktopOnly:true},{tun:true}]){
  const r=run({},q);assert.equal(r.trial.action,'refresh');assert.notEqual(r.independence.tone,'good');
}
for(const q of [{managed:true},{pac:true},{autoDetect:true},{listener:false},{listenerKnown:false},{systemPort:s.port},{owner:'missing'},{owner:'orbit'},{proxyOn:false}]){
  assert.notEqual(run({},q).trial.text,'可选试运行');
}
for(const x of [{busy:true},{pending:true},{operation:'start'},{runtimeMissing:true},{changedProfile:true},{mode:'direct'},
   {networkRecovery:{phase:'waiting'}},{uncertain:true},{standby:{enabled:true}},{lanShare:{enabled:true}},{tun:{active:true}},
   {trial:{canStart:false}},{proxyReview:null},{proxyReview:{ready:true,port:7898,local:true}},{proxyReview:{ready:false,port:7897,local:true}}]){
  assert.notEqual(run(x).trial.text,'可选试运行');
}
assert.notEqual(run({},{},{trialReady:false}).trial.text,'可选试运行');
assert.equal(run({lease:'off',proxyReview:null},{lease:'off',owner:'off',proxyOn:false,systemPort:0}).trial.text,'可选试运行');
const off=(state={},q={},extra={})=>run(
  {lease:'off',proxyReview:{local:false,ready:true,port:0},...state},
  {lease:'off',owner:'off',proxyOn:false,systemPort:0,previousSource:'none',previousPort:0,previousOwner:'unknown',...q},extra);
const exit=(state={},q={},extra={})=>owned({localExitTicket:token,...state},{dnsPath:'other',upstreamCount:0,...q},extra);
assert.equal(off().top.shortcut.action,'migrationConnect');
assert.equal(off(idle,{running:false,port:0,listener:false}).top.shortcut.label,'连接');
assert.equal(off({trial:{phase:'idle',active:false,canStart:false}},{},{trialReady:false}).top.shortcut.action,'migrationConnect');
assert.match(off({trial:{phase:'idle',active:false,canStart:false}},{},{trialReady:false}).trial.detail,/无需先试运行/);
assert.equal(preview.top.shortcut,null);
for(const state of [{private:true},{parallel:true},{testing:true},{readOnly:true},{fault:true},{libraryClosed:true},{runtimeMissing:true},
  {epoch:null},{busy:true},{operation:'start'},{pending:true},{uncertain:true},{changedProfile:true},{tun:{active:true}},{tun:{trialBusy:true}},
  {networkRecovery:{phase:'checking'}},{trial:{phase:'active',active:true}},{trial:{phase:'starting',active:false}},
  {trial:{phase:'checking',active:false}},{trial:{phase:'review',active:true}},{trial:{phase:'conflict',active:false}}]){
  assert.equal(off(state).top.shortcut,null);
  assert.equal(exit(state).top.shortcut,null);
}
for(const q of [{managed:true},{pac:true},{autoDetect:true},{stale:true},{desktopOnly:true},{checkedAt:now-60000},
  {listener:false},{listenerKnown:false},{port:7897},{epoch:66},{lease:'conflict'},{tun:true}]){
  assert.equal(off({},q).top.shortcut,null);
  assert.equal(exit({},q).top.shortcut,null);
}
for(const state of [{takeoverKey:''},{engine:'legacy'},{mode:'direct'},{selected:''},{profiles:[]},{profiles:[{...profile,available:0}]},
  {proxyReview:null},{proxyReview:{ready:false,local:false,port:0}},{proxyReview:{ready:true,local:true,port:7897}}])
  assert.equal(off(state).top.shortcut,null);
for(const q of [{systemPort:7897},{owner:'verge'},{proxyOn:true},{previousSource:'lease'},{previousSource:'current'}])assert.equal(off({},q).top.shortcut,null);
assert.equal(exit().top.shortcut.action,'migrationRetire');
assert.equal(exit({trial:{phase:'idle',active:false}}).top.shortcut.label,'退出时停用旧代理');
assert.equal(exit({},{previousOwner:'missing'}).top.shortcut.title,'原代理端口未监听');
assert.equal(owned().top.shortcut,null);
for(const state of [{localRetired:true},{localExitTicket:'not-a-ticket'},{proxyRescue:'stopped'}])assert.equal(exit(state).top.shortcut,null);
for(const q of [{previousSource:'observed'},{previousSource:'vergeDefault'},{previousSource:'none'},{previousOwner:'orbit'},
  {previousPort:17897},{previousPort:0},{owner:'verge'},{proxyOn:false},{dnsPath:'loopback'},{dnsPath:'benchmark'},{upstreamCount:1}])
  assert.equal(exit({},q).top.shortcut,null);
assert.equal(exit({},{upstreamCount:1,previousCount:1,previousKept:1}).independence.text,'仍在访问原端口');
assert.equal(exit({},{dnsPath:'loopback'}).independence.tone,'warn');
assert.equal(exit({},{dnsPath:'benchmark'}).top.focus,'independence');
for(const lease of ['recoverable','conflict'])assert.equal(run({lease},{lease}).top.action,'recovery');
assert.equal(run({trial:{phase:'restored'}}).rollback.text,'已结束试运行');
assert.equal(run({trial:{phase:'failed'}}).rollback.tone,'warn');
assert.equal(owned({trial:{phase:'review',active:true}}).top.focus,'rollback');
assert.equal(owned({trial:{phase:'active',active:true}}).trial.text,'试运行中');
assert.equal(owned({trial:{phase:'checking',active:true}}).top.action,'transfer');
assert.equal(owned({trial:{phase:'active',active:true,failures:1}}).trial.tone,'warn');
assert.equal(owned().independence.tone,'good');
assert.equal(owned({localRetired:true}).rollback.text,'停用旧代理');
assert.equal(owned({proxyRescue:'stopped'}).rollback.tone,'warn');
assert.equal(owned({},{previousOwner:'missing'}).top.focus,'rollback');
assert.equal(owned({},{previousOwner:'missing'}).top.action,'recovery');
assert.equal(owned({},{previousCount:3,previousKept:2,previousNew:1}).independence.tone,'warn');
assert.equal(owned({},{previousCount:3,previousKept:3,previousNew:0}).independence.tone,'info');
for(const q of [{comparedAt:now-700000},{previousCount:-1},{previousNew:1},{previousPort:17897},{previousOwner:'unknown'},
  {previousSource:'unknown'},{previousPort:0},{comparedAt:0},{comparedAt:now+200},{login:'unknown'},{listener:false}]){
  assert.notEqual(owned({},q).independence.tone,'good');
}
for(const login of ['old','other','missing'])assert.equal(owned({},{login}).independence.action,'settings');
for(const login of ['off','disabled','own'])assert.equal(owned({},{login}).independence.tone,'good');
assert.equal(pure(null).confirmed,0);assert.equal(pure().steps.length,5);
console.log('PASS '+count+' migration checklist cases, desktop and portable runtimes, no I/O');
