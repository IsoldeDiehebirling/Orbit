'use strict';
// Synthetic observations only. No WebView, network or controller operations.
const assert=require('node:assert/strict');
const vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const web=process.env.ORBIT_WEB||path.resolve(__dirname,'../web');
const box={Date:{now(){throw Error('clock not injected')}}};
box.window=box;
for(const name of ['prism-diagnostics.js','prism-health-model.js']){
  vm.runInNewContext(fs.readFileSync(path.join(web,name),'utf8'),box,{filename:name,timeout:1200});
}
const pure=require(path.join(web,'prism-health-model.js'));
const now=1800000000000,secret='<script>secret_token</script>',at=now-500;
const s={epoch:2,running:true,engine:'native',mode:'global',lease:'owned',startedAt:now-900000,port:17897,
  selected:secret,profileId:'x',profiles:[{id:'x',name:secret,available:5,count:5}],
  tun:{active:false,phase:'off'},networkRecovery:{generation:4,phase:'watching',detail:secret},
  applied:{dns:'cloudflare',ipv6:false,useProvider:true},network:{dns:'cloudflare',ipv6:false},
  readiness:{generation:4,current:true,checkedAt:at,listener:true,webAt:at,webMode:'global',carrier:'wlan',dnsCount:2},
  udpCheck:{generation:4,reason:'ready',ntp:'pass',stun:'pass',checkedAt:at}};
const local={running:true,lease:'owned',owner:'orbit',listenerKnown:true,listener:true,epoch:s.epoch,checkedAt:at,
  port:s.port,systemPort:s.port,tun:false,proxyOn:true,managed:false,pac:false,autoDetect:false};
const dns={checkedAt:at,message:secret,ok:true},latency={at,ms:87};
const lock=o=>{if(o&&typeof o==='object'&&!Object.isFrozen(o)){Object.freeze(o);Object.values(o).forEach(lock)}return o};
const actions=['','transfer','independence','profiles','network','connections','readiness','routes','settings','ruleLab','smart','lineCheck','dnsProbe','recovery'];
const ids=['network','proxy','listener','dns','https','route','udp','ipv6'];
let cases=0;
function run(state={},q={},extra={}){
  const input={state:{...s,...state},local:q&&{...local,...q},now,latency,dnsOutcome:dns,...extra};
  if(!input.rows)input.rows=box.PrismDiagnostics(input);
  const evidence=input.dnsOutcome;
  if(evidence&&typeof evidence.ok==='boolean'){
    const result=input.rows.find(x=>x.id==='dns');
    if(result){result.tone=evidence.ok?'good':'warn';result.detail=secret}
  }
  const report=box.PrismHealthModel(lock(input));
  assert.equal(JSON.stringify(report),JSON.stringify(pure(input)),'pure runtime matches browser');
  assert.deepEqual(Array.from(report.items,i=>i.id),ids);
  assert.doesNotMatch(JSON.stringify(report),/secret|script|constructor|__proto__|undefined|NaN|Infinity/i);
  for(const item of [report,...report.items]){
    assert.ok(item.title&&item.detail&&item.detail.length<90,item.detail);
    assert.ok(actions.includes(item.action)&&!!item.action===!!item.label);
    assert.ok(['good','info','unknown','bad','warn'].includes(item.tone));
  }
  for(const item of report.items)assert.ok(item.text.length>0&&item.text.length<18,item.text);
  for(const item of [report,...report.items]){
    assert.ok(item.guide.impact&&item.guide.impact.length<85,item.guide.impact);
    assert.ok(item.guide.next&&item.guide.next.length<85,item.guide.next);
    assert.ok(item.guide.related.length<=3);
    assert.equal(new Set(item.guide.related).size,item.guide.related.length);
    for(const id of item.guide.related)assert.ok(ids.includes(id)&&id!==item.id);
  }
  assert.equal(report.confirmed,report.items.filter(i=>i.tone==='good').length);
  assert.equal(report.issues,report.items.filter(i=>['bad','warn'].includes(i.tone)).length);
  assert.equal(report.unknown,report.items.filter(i=>i.tone==='unknown').length);
  cases++;
  return {...report,...Object.fromEntries(report.items.map(i=>[i.id,i]))};
}
const ready=change=>({readiness:{...s.readiness,...change}});
const network=change=>({networkRecovery:{...s.networkRecovery,...change}});
const udp=change=>({udpCheck:{...s.udpCheck,...change}});
const dnsResult=change=>({dnsOutcome:{...dns,...change}});
const normal=run();
assert.equal(normal.title,'关键检查通过');
assert.equal(normal.confirmed,6);assert.equal(normal.issues,0);
assert.equal(normal.ipv6.text,'未启用');assert.equal(normal.route.tone,'info');
assert.equal(normal.https.text,'87 ms');
assert.equal(run({...ready({webAt:0})}).https.tone,'info');
assert.equal(run({...ready({webAt:0})},{},{latency:null}).https.tone,'unknown');
assert.equal(run({...ready({webAt:0})},{},{latency:{ms:99,at:now-600000}}).https.tone,'unknown');
assert.equal(run({...ready({webAt:0})},{},{latency:{ms:99,at:now+1}}).https.tone,'unknown');
assert.equal(run({...ready({webAt:0})},{},{latency:{ms:65536,at}}).https.tone,'unknown');
assert.equal(run({...ready({webAt:0}),balanced:true}).https.tone,'unknown');
assert.equal(run(ready({webAt:now-600000}),{},{latency:null}).https.tone,'unknown');
assert.equal(run(ready({webAt:0,webFailedAt:at})).https.tone,'warn');
assert.equal(run(ready({webExpired:true})).https.tone,'info');
assert.equal(run(ready({listener:false})).listener.tone,'warn');
assert.equal(run(ready({carrier:'unknown'})).network.tone,'unknown');
assert.equal(run(ready({checkedAt:now-60000})).network.tone,'unknown');
assert.equal(run(ready({generation:5})).https.tone,'unknown');
assert.equal(run(ready({generation:5})).udp.tone,'unknown');
assert.equal(run({},{checkedAt:now-60000}).proxy.tone,'unknown');
assert.equal(run({},{listener:false}).listener.tone,'bad');
assert.equal(run({},{owner:'missing'}).proxy.tone,'bad');
assert.equal(run({lease:'off'},{lease:'off',proxyOn:false,owner:'off'}).proxy.tone,'info');
assert.equal(run({lease:'conflict'}).action,'recovery');
assert.equal(run({lease:'recoverable'}).action,'recovery');
const ext={lease:'external',proxyReview:{local:true,port:7897,ready:true,name:secret,reason:secret}};
const verge={lease:'external',systemPort:7897,owner:'verge'};
const review=patch=>({...ext,proxyReview:{...ext.proxyReview,...patch}});
const other=run(ext,verge);
assert.equal(other.proxy.text,'Clash Verge');assert.match(other.proxy.detail,/已核实 Clash Verge 正在监听系统代理端口。接管前会再次确认/);
assert.equal(other.proxy.tone,'info');assert.equal(other.issues,0);assert.equal(other.action,'transfer');
assert.equal(run(review({ready:false}),verge).proxy.tone,'warn');
for(const result of [run(review({port:9000}),verge),run(ext,{...verge,stale:true}),run(ext,{...verge,epoch:7}),
  run(ext,{...verge,checkedAt:now-60000}),run(ext,{...verge,autoDetect:true}),run(ext,{...verge,pac:true}),run(ext,{...verge,managed:true}),
  run({...ext,...ready({checkedAt:now-60000})},verge),run({...ext,...ready({current:false})},verge),run(ext,null),
  run({...ext,...network({generation:9})},verge),run({...ext,uncertain:true},verge)])
  assert.doesNotMatch(result.proxy.detail,/正在监听系统代理端口/);
const offline={phase:'attention',detail:'未能确认稳定的默认出口。请检查本地网络或稍后重试。',updatedAt:now-200};
assert.equal(run(network(offline)).title,'本地出口待恢复');
assert.equal(run(network({...offline,updatedAt:now-900})).network.tone,'good');
assert.equal(run(network({...offline,updatedAt:now-600000}),null).network.tone,'good');
assert.equal(run({...network(offline),...ext},verge).title,'本地出口待恢复');
assert.equal(run(network({phase:'waiting'})).title,'等待网络稳定');
for(const [phase,stage,part] of [['waiting','dhcp','gateway'],['waiting','listenerWait','port'],['checking','listener','port'],['waiting','verifyWait','route'],['checking','confirm','route']]){
  assert.equal(run(network({phase,stage,attempt:2,waitMs:700})).stage,part);
}
assert.equal(run(network({phase:'paused',reason:'suspend'})).title,'等待网络唤醒');
assert.equal(run({}, {}, {connection:{status:'本机可能离线'}}).title,'本机可能离线');
assert.equal(run(ready({webAt:0,webExpired:true}),{},{connection:{previous:'12 分钟前'}}).https.text,'需复核');
assert.equal(run(network({phase:'paused',reason:'suspend'})).network.text,'等待唤醒');
assert.equal(run({running:false},null).listener.text,'未启动');
assert.equal(run({runtimeMissing:true},null).listener.tone,'bad');
assert.equal(run({pending:true}).route.tone,'warn');
assert.equal(run({mode:'direct'}).https.tone,'info');
const rule={mode:'rule',...ready({webMode:'rule',ruleReady:true})};
assert.equal(run(rule).https.tone,'info');assert.match(run(rule).https.detail,/可能直连/);
assert.equal(run(rule).udp.text,'暂不适用');assert.equal(run(rule).route.action,'ruleLab');
assert.equal(run({},{},{dnsOutcome:null}).dns.tone,'unknown');
assert.equal(run({},{},dnsResult({checkedAt:now-60000})).dns.tone,'unknown');
assert.equal(run({},{},dnsResult({ok:false})).dns.action,'recovery');
assert.equal(run({},{},{canDns:false}).dns.tone,'unknown');
assert.equal(run({},{},{dnsOutcome:null}).dns.action,'dnsProbe');
assert.equal(run({...ready({dnsCount:0}),applied:{dns:'system'}},{},{dnsOutcome:null}).dns.tone,'warn');
assert.equal(run(udp({generation:3})).udp.tone,'unknown');
assert.equal(run(udp({stun:'fail'})).udp.tone,'warn');
assert.equal(run(udp({stun:'cancelled'})).udp.tone,'unknown');
assert.equal(run(udp({checkedAt:now-600000})).udp.tone,'unknown');
assert.equal(run({applied:{...s.applied,ipv6:true}}).ipv6.tone,'info');
const trial={epoch:s.epoch,requestId:5,ok:true,tcp4:'pass',tcp6:'pass',udp4:'pass',udp6:'pass',closed:'pass',routes:'pass',dns:'pass'};
const dual={tun:{...s.tun,trialCurrent:true,lastCheckedAt:at,trial},applied:{...s.applied,ipv6:true}};
assert.equal(run(dual).ipv6.tone,'good');
assert.equal(run({...dual,tun:{...dual.tun,lastCheckedAt:now-600000}}).ipv6.tone,'info');
assert.equal(run({tun:{phase:'attention'}}).action,'recovery');
assert.equal(run({parallel:true}).unknown,8);assert.equal(run({testing:true}).unknown,8);
assert.equal(run({readOnly:true}).unknown,8);assert.equal(run({},{},{state:null}).unknown,8);
assert.equal(pure(null).unknown,8);
assert.equal(run({},{},{rows:[{id:'https',tone:'good'},{id:'https',tone:'good'}]}).https.tone,'info');
assert.equal(run({},{},{state:{running:true}}).confirmed,0);
assert.match(run({},{owner:'missing'}).proxy.guide.next,/原代理/);
assert.match(run({pending:true}).https.guide.next,/实际生效/);
assert.match(run({worker:{available:true,phase:'attention'}}).https.guide.next,/运行组件/);
assert.match(run({trial:{active:true,failures:1,checkedAt:at}}).https.guide.next,/试运行/);
assert.match(normal.guide.next,/应用/);
assert.match(other.guide.impact,/流量为零/);
assert.deepEqual(Array.from(other.guide.related),['proxy','listener','route']);
assert.match(run(review({ready:false}),verge).guide.next,/保留原客户端/);
assert.match(run(network(offline)).guide.next,/网关/);
assert.match(run(network({phase:'checking'})).dns.guide.next,/等待/);
assert.match(run({tun:{phase:'attention'}}).guide.impact,/虚拟网卡/);
assert.match(run({pending:true}).route.guide.next,/已生效/);
assert.match(run({},{listener:false}).listener.guide.next,/端口占用/);
assert.match(run({},{listener:false}).https.guide.next,/握手/);
assert.match(run(rule).https.guide.impact,/直连/);
assert.match(run(ready({webAt:0,webFailedAt:at})).https.guide.next,/三轮对比/);
assert.match(run({},{},dnsResult({ok:false})).https.guide.next,/复核 DNS/);
assert.doesNotMatch(run({},{},dnsResult({ok:false,checkedAt:now-61000})).https.guide.next,/复核 DNS/);
assert.match(run({testing:true}).guide.next,/主窗口/);
assert.match(run({operation:'pick'}).guide.next,/操作结束/);
console.log('PASS health model '+cases+' scenarios, desktop and portable runtime');
