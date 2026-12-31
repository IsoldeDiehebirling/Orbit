'use strict';
// Offline contract against the ordinary browser file. There is no WebView,
// DOM, file API or host bridge in the VM. The inspector is a pure function.
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict');
const src=path.join(process.env.ORBIT_WEB||path.resolve(__dirname,'../web'),'prism-diagnostics.js');
const box={window:{},Date:{now(){throw Error('Use the supplied observation time')}}};
vm.runInNewContext(fs.readFileSync(src,'utf8'),box,{filename:'prism-diagnostics.js',timeout:1200});
const inspect=box.window.PrismDiagnostics;
const now=1800000000000,marker='<img onerror="secret">',start=now-900000;
const state={running:true,engine:'native',epoch:7,startedAt:start,lease:'owned',mode:'global',port:17897,profileId:'a',
  selected:marker,network:{dns:'system'},applied:{dns:'cloudflare',useProvider:false},proxyRescue:'armed',
  profiles:[{id:'b',count:5,available:0},{id:'a',count:42,available:42,skipped:0,name:marker,error:'',
    routeInfo:{total:19,usable:true,warnings:[marker]}}],networkRecovery:{phase:'watching',generation:12,retry:true,detail:marker},
  readiness:{checkedAt:now-500,webAt:now-800,webMode:'global',generation:12,revision:5,listener:true,carrier:'wlan',
    dnsCount:2,current:true,requestId:119,ruleTicket:0,previousPort:7897,previousCount:0},
  udpCheck:{reason:'ready',running:false,generation:12,checkedAt:now-50,ntp:'pass',stun:'pass'},
  tun:{active:false,integrated:true,phase:'off',trialCurrent:false,trialBusy:false}};
const local={running:true,lease:'owned',owner:'orbit',listenerKnown:true,listener:true,tun:false,checkedAt:now-400,port:17897,
  previousPort:7897,previousSource:'lease',previousOwner:'verge',previousCount:0,previousNew:-1,previousKept:-1,
  systemPort:17897,proxyOn:true,pac:false,managed:false,autoDetect:false,login:'own',loginVersion:marker,
  vergeRunning:true,mihomoRunning:true};
const ids=['proxy','listener','legacy','profile','route','network','dns','https','udp','tun','rescue','login'];
const actions=['','independence','readiness','proxy','lineCheck','network','profiles','routes','connections','settings','recovery','verge','standby','storage'];
let scenarios=0;
const freeze=obj=>{if(obj&&typeof obj==='object'&&!Object.isFrozen(obj)){Object.freeze(obj);Object.values(obj).forEach(freeze)}return obj};
function run(input){
  scenarios++;
  const result=inspect(freeze(input));
  assert.ok(Array.isArray(result));
  assert.deepEqual(Array.from(result,x=>x.id),ids);
  assert.deepEqual(Array.from(result,x=>x.group),ids.map((_,i)=>i<3?'system':i<9?'route':'protection'));
  for(const x of result){
    assert.deepEqual(Object.keys(x).sort(),['action','detail','group','id','label','title','tone']);
    assert.ok(['good','info','warn','bad','unknown'].includes(x.tone),x.id+' unknown tone');
    assert.ok(actions.includes(x.action)&&!!x.action===!!x.label,x.id+' incomplete action');
    assert.ok(x.title&&x.title.length<=12&&x.detail&&x.detail.length<=58&&x.label.length<=10,x.id+' '+x.detail);
    assert.ok(!JSON.stringify(x).match(/secret|[<>]|__proto__|undefined|null|NaN|Infinity|constructor|\bhttps?:\/\//i),'Untrusted text or malformed value');
  }
  return Object.fromEntries(result.map(r=>[r.id,r]));
}
const sample=(a={},b={},at=now)=>run({state:{...state,...a},local:b===null?null:{...local,...b},now:at});
function check(id,row,tone,pattern,key){
  const x=row[id];
  assert.equal(x.tone,tone,id+' '+x.detail);
  if(pattern)assert.match(x.detail,pattern);
  if(key!=null)assert.equal(x.action,key);
}
const ready=v=>({readiness:{...state.readiness,...v}});
const recovery=v=>({networkRecovery:{...state.networkRecovery,...v}});
const udp=v=>({udpCheck:{...state.udpCheck,...v}});
const profile=v=>({profiles:[state.profiles[0],{...state.profiles[1],...v}]});
const tun=v=>({tun:{...state.tun,...v}});
const compare={previousCount:4,previousNew:3,previousKept:1,comparedAt:now-3200};
const rule={mode:'rule',...ready({webMode:'rule',ruleReady:true}),applied:{dns:'system',useProvider:true}};
const base=sample();
assert.deepEqual(base,sample(),'pure, repeatable facts');
for(const field of ['proxy','listener','profile','https','udp','rescue','login'])check(field,base,'good');
check('network',base,'info',/无线/);
check('legacy',base,'info',/暂无本机 TCP/);
check('dns',base,'info',/Cloudflare.*未验证解析/);
check('profile',base,'good',/42 \/ 42.*单独检测/);
check('tun',base,'info',/无需开启/);
for(const input of [null,{},undefined,{state:null},{state:{...state,testing:true}},{state:{...state,parallel:true}},{state:{...state,readOnly:true}}])
  assert.ok(Object.values(run(input)).every(r=>r.tone==='unknown'&&!r.action));
for(const data of [null,{stale:true},{desktopOnly:true},{running:false},{tun:true},{epoch:6},{port:7897},{checkedAt:0},
  {checkedAt:now+1},{checkedAt:now-60000},{checkedAt:start-1},{checkedAt:NaN},{checkedAt:String(now)}]){
  const row=sample({},data);
  check('proxy',row,'unknown');
  check('login',row,'unknown');
}
check('proxy',sample({},{checkedAt:now-59999}),'good');
check('proxy',sample({startedAt:now-100}),'unknown');
check('proxy',sample({},null),'unknown',/未同时/);
check('proxy',sample({},{lease:'external'}),'warn',/归属/);
check('proxy',sample({},{proxyOn:false}),'warn',/手动代理已关闭.*接管/);
check('proxy',sample({},{owner:'verge',listener:false}),'bad',/Clash Verge.*不符/,'recovery');
check('proxy',sample({lease:'external'},{lease:'external'}),'info',/没有接管记录/);
check('proxy',sample({},{managed:true}),'info',/策略/);
check('proxy',sample({},{pac:true}),'info',/自动配置/);
check('proxy',sample({},{autoDetect:true}),'info',/自动配置/);
check('proxy',sample({},{systemPort:7897}),'warn',/不一致/);
check('proxy',sample({},{listener:false}),'unknown');
check('proxy',sample({},{owner:'missing'}),'bad',/无人监听/,'recovery');
check('proxy',sample({lease:'external'},{lease:'external',owner:'verge'}),'info',/Clash Verge/);
check('proxy',sample({lease:'external'},{lease:'external',owner:'mihomo'}),'info',/Mihomo/);
check('proxy',sample({lease:'external'},{lease:'external',owner:'other'}),'info',/其他代理/);
check('proxy',sample({lease:'external'},{lease:'external',owner:'constructor'}),'info',/核实/);
for(const lease of ['conflict','recoverable'])check('proxy',sample({lease}),'warn',null,'recovery');
check('proxy',sample({lease:'off'},{lease:'off',owner:'off',proxyOn:false}),'info',/未开启/);
check('proxy',sample({operation:'restore'}),'info',/正在切换/);
check('proxy',sample({trial:{phase:'review',active:true}}),'warn',/试运行/,'recovery');
check('proxy',sample({trial:{phase:'active',active:true}}),'good',/试运行/);
check('proxy',sample({trial:{phase:'conflict',active:false}}),'warn',/接管记录/);
check('listener',sample({},{listener:false}),'bad',/17897/,'network');
check('listener',sample(ready({listener:false})),'warn',/握手/);
check('listener',sample({},null),'info',/进程仍需核对/);
check('listener',sample(ready({current:false}),null),'unknown');
check('listener',sample({runtimeMissing:true}),'bad',/组件/);
check('legacy',sample({},compare),'warn',/新见 3 条/);
check('legacy',sample({lease:'external'},{lease:'external',owner:'verge',previousSource:'current',systemPort:7897,...compare}),'info',/新见/);
check('legacy',sample({},{...compare,previousNew:0,previousKept:4}),'info',/未见新增/);
for(const b of [{previousNew:15},{previousKept:-1},{comparedAt:now-400},{comparedAt:now-600400},{comparedAt:0},{previousOwner:'unknown'},{previousOwner:'constructor'}]){
  const row=sample({},{...compare,...b});
  check('legacy',row,'info',/再次检查/);
  assert.doesNotMatch(row.legacy.detail,/新见/);
}
check('legacy',sample({},{previousOwner:'missing'}),'warn',/无人监听/,'recovery');
check('legacy',sample({localRetired:true},{previousOwner:'missing'}),'info');
check('legacy',sample({},{previousCount:-1}),'unknown');
check('legacy',sample(ready({previousPort:0}),{previousSource:'none'}),'unknown');
check('legacy',sample(ready({previousCount:11}),null),'info',/11 条/);
check('legacy',sample(ready({previousCount:11}),{lease:'external'}),'unknown');
check('legacy',sample({lease:'external'},{lease:'external',previousSource:'lease'}),'unknown');
check('legacy',sample({lease:'off'},{lease:'off',previousSource:'vergeDefault',previousOwner:'other'}),'unknown');
check('legacy',sample({lease:'off'},{lease:'off',previousSource:'vergeDefault',...compare}),'info',/新见/);
check('legacy',sample({},{previousSource:'observed',...compare}),'warn',/新见/);
check('legacy',sample({},{previousCount:Number.MAX_SAFE_INTEGER}),'unknown');
check('profile',sample(profile({available:20})),'warn',/20 \/ 42/);
check('profile',sample(profile({skipped:2})),'warn',/跳过 2/);
check('profile',sample(profile({available:0})),'bad',/没有受支持/);
check('profile',sample(profile({available:50})),'unknown');
check('profile',sample(profile({error:marker})),'bad',/来源和格式/);
check('profile',sample(profile({review:true})),'warn',/更新需要复核/);
check('profile',sample({profileId:'other'}),'unknown');
check('profile',sample({changedProfile:true}),'warn',/旧内容/);
check('profile',sample({running:false,profiles:[]}),'info',/导入/,'verge');
check('profile',sample({running:false,profiles:[],libraryClosed:true}),'info',/代理库/,'profiles');
check('profile',sample(profile({count:Number.MAX_SAFE_INTEGER})),'unknown');
check('route',sample({mode:'rule',...profile({routeInfo:{usable:false,total:2}})}),'warn',/不完整.*本地/,'network');
check('route',sample(rule),'info',/订阅规则/,'connections');
check('route',sample({mode:'rule'}),'info',/本地规则/,'connections');
check('route',sample({balanced:true}),'info',/负载均衡/);
check('route',sample({mode:'direct'}),'info',/直连/);
check('network',sample(recovery({phase:'waiting',reason:'resume'})),'info',/唤醒/);
check('network',sample(recovery({phase:'checking',reason:'network'})),'info',/网络变化/);
check('network',sample(recovery({phase:'paused',reason:'suspend'})),'info',/睡眠/);
check('network',sample(recovery({phase:'attention'})),'warn',/恢复检查/);
check('network',sample(recovery({phase:'attention',detail:'未能确认稳定的默认出口。请检查本地网络或稍后重试。'})),'warn',/网关/);
check('network',sample(ready({checkedAt:now-60000})),'unknown');
check('network',sample(ready({carrier:'ethernet'})),'info',/以太网/);
check('dns',sample(ready({dnsCount:0})),'info',/网卡列出 0 个/);
check('dns',sample({applied:{dns:'system'},...ready({dnsCount:0})}),'warn',/核对网卡/);
check('dns',sample({applied:{dns:'alidns'},...ready({current:false})}),'info',/阿里.*暂未核实/);
check('dns',sample({pending:true}),'info',/仍使用.*Cloudflare.*尚未生效/,'profiles');
check('dns',sample({applied:{dns:'constructor'}}),'unknown');
check('https',sample(rule),'info',/可能直连.*尚未验证代理线路/,'connections');
check('https',sample({mode:'rule'}),'unknown');
check('https',sample({mode:'direct'}),'info');
check('https',sample({...rule,...ready({webMode:'rule',ruleReady:true,webFailedAt:now-30})}),'warn',/规则/,'connections');
check('https',sample({...rule,...ready({webMode:'rule',ruleReady:false})}),'unknown');
check('https',sample(ready({webAt:now-599999})),'good');
check('https',sample(ready({webAt:now-600000})),'unknown');
const connect=(extra={})=>inspect.connection({...state,...extra},now,true);
for(const terminal of ['DIRECT','REJECT','REJECT-DROP']){
  const label=terminal==='DIRECT'?'直连':'拒绝';
  for(const choice of [{defaultTarget:terminal,defaultPath:[]},{defaultTarget:'group',defaultPath:['group',terminal]}]){
    const fixture={...rule,...choice};
    assert.equal(inspect.fallbackKind({...state,...fixture}),label);
    assert.equal(connect(fixture).tone,'idle','a successful probe cannot prove the selected proxy works');
    assert.match(connect(fixture).proof,new RegExp('默认'+label));
    assert.equal(connect({...fixture,uncertain:true}).tone,'warn');
    assert.equal(connect({...fixture,lease:'external'}).status,'其他代理生效');
    assert.equal(connect({...fixture,...ready({webMode:'rule',ruleReady:true,webFailedAt:now-1})}).tone,'warn');
    assert.equal(inspect.fallbackKind({...state,...fixture,mode:'global'}),'');
    assert.equal(inspect.fallbackKind({...state,...fixture,defaultPath:['group','node']}),'');
  }
}
assert.equal(connect().tone,'ok');
assert.equal(connect({lease:'off'}).status,'系统代理已关闭');
assert.equal(connect({lease:'external'}).tone,'warn');
assert.equal(connect({tun:{active:true}}).status,'TUN 已启用');
assert.equal(connect(recovery({phase:'paused',reason:'suspend'})).status,'等待网络唤醒');
assert.equal(connect(recovery({phase:'waiting',stage:'listenerWait'})).tone,'wait');
assert.equal(connect(recovery({phase:'attention',carried:true,updatedAt:now})).status,'网络待检查');
assert.equal(connect(ready({generation:9})).tone,'idle');
assert.equal(connect(ready({webAt:now+100})).tone,'idle');
assert.equal(connect({worker:{available:true,phase:'recovering'}}).tone,'wait');
assert.equal(inspect.connection(state,now,false).status,'本机可能离线');
inspect.linkChanged(now-100);assert.equal(connect().tone,'idle');
assert.equal(connect(ready({webAt:now})).tone,'ok');inspect.linkChanged(0);
const past={webAt:0,webExpired:true,webMode:'',previousWebMode:'global',previousWebAt:now-600000};
check('https',sample(ready(past)),'unknown',/10 分钟前通过.*过期/,'readiness');
const history=(fields={},entry={},t=now)=>inspect.previousHttps({...state,...ready({...past,...fields}),...entry},t);
assert.equal(history(),'10 分钟前');
assert.equal(history({}, {}, now+3000000),'1 小时前');
assert.equal(history({}, {}, now+86400000-600000),'');
assert.equal(history({previousWebMode:'rule',ruleReady:true},{mode:'rule'}),'10 分钟前');
for(const fields of [{generation:13},{webFailedAt:now-50},{previousWebMode:'rule'},{previousWebAt:now+10},
    {previousWebAt:now-599999},{previousWebAt:start-1},{previousWebAt:NaN},{ruleTicket:1},{revision:-1}])
  assert.equal(history(fields),'');
for(const entry of [{mode:'direct'},{mode:'rule'},{pending:true},{uncertain:true},{changedProfile:true},{running:false},
    {lease:'external'},{tun:{active:true}},{trial:{active:true}},{operation:'pick'},recovery({phase:'attention'}),recovery({phase:'waiting'})])
  assert.equal(history({},entry),'');
check('https',sample({trial:{phase:'active',active:true,failures:1,checkedAt:now-1}}),'warn',/1 次/);
check('https',sample({trial:{phase:'checking',active:true}}),'info',/正在验证/);
check('https',sample(recovery({phase:'attention',detail:'当前线路未通过 HTTPS 检查。可重新检查或选择备用节点。',updatedAt:now-2})),'warn',/未通过/);
check('https',sample(recovery({phase:'attention',detail:'当前线路未通过 HTTPS 检查。可重新检查或选择备用节点。',updatedAt:now-3000})),'good');
check('https',sample(recovery({phase:'attention',detail:marker,updatedAt:now-2})),'unknown',/网络恢复/);
check('https',sample({...ready({webFailedAt:now-25}),busy:true}),'warn',/核对|复核/,'readiness');
check('https',sample(ready({webExpired:true})),'unknown');
check('https',sample({worker:{available:true,phase:'attention',detail:marker}}),'warn',/转发组件/,'profiles');
for(const phase of ['retry','recovering'])check('https',sample({worker:{available:true,phase}}),'info',/转发组件/);
const missed=recovery({phase:'attention',detail:'本机混合端口未响应，请检查内核。',updatedAt:now-2});
check('listener',sample(missed),'warn',/未响应/);
check('https',sample(missed),'unknown',/本机端口/);
check('https',sample({},{listener:false}),'unknown',/本机端口/);
check('listener',sample({...missed,...ready({checkedAt:now-1})}),'good',/握手/);
check('https',sample({networkRecovery:null}),'unknown');
for(const s of [{uncertain:true},{pending:true},{changedProfile:true},{...ready({generation:11})},
  ...['takeover','trialStart','trialEnd','trialKeep','network','mode','policy','pick','retireLocal','archiveProxy','refreshWorkers','standby'].map(operation=>({operation})),
  {runtimeMissing:true},recovery({phase:'waiting'}),recovery({phase:'checking'}),recovery({phase:'paused',reason:'suspend'}),
  {running:false},tun({active:true,phase:'on'}),tun({trialBusy:true}),{startedAt:now-15}]){
  const row=sample(s);
  for(const key of ['https','udp'])assert.notEqual(row[key].tone,'good',key+' re-used stale evidence');
}
for(const reason of ['dns','global','fixed','lan','tun'])check('udp',sample(udp({reason})),'info');
check('udp',sample(udp({reason:'pending'})),'info',/核对当前生效/,'profiles');
check('udp',sample({mode:'constructor'}),'unknown',/未确认分流/);
check('udp',sample(udp({running:true})),'info');
check('udp',sample(udp({generation:11})),'unknown');
check('udp',sample(udp({expired:true})),'unknown',/失效/);
check('udp',sample(udp({checkedAt:now-600000})),'unknown',/失效/);
check('udp',sample(udp({stun:'cancelled'})),'unknown',/取消/);
check('udp',sample(udp({stun:'timeout'})),'warn',/NTP 通过，STUN 超时/);
check('udp',sample(udp({ntp:'refused',stun:'invalid'})),'warn',/拒绝.*异常/);
check('udp',sample(udp({ntp:marker})),'unknown');
const trial={ok:true,requestId:47,epoch:7,closed:'pass',routes:'pass',dns:'pass',tcp4:'pass',tcp6:'pass',udp4:'pass',udp6:'pass'};
const trialView=(z={},t={})=>tun({trialCurrent:true,lastCheckedAt:now-200,trial:{...trial,...z},...t});
check('tun',sample(trialView()),'good',/双栈自检/);
for(const k of ['closed','routes','dns','proxy'])check('tun',sample(trialView({[k]:'fail'})),'bad',null,'recovery');
for(const k of ['tcp4','tcp6','udp4','udp6'])check('tun',sample(trialView({[k]:'fail'})),'warn',/未完全通过/);
check('tun',sample(trialView({ok:false,stage:'preflight'})),'warn',/预检.*未接管/,'readiness');
check('tun',sample(trialView({ok:false,stage:'declined'})),'info',/取消授权/,'readiness');
check('tun',sample(trialView({ok:false,stage:'capture',dns:'unknown',routes:'unknown'})),'unknown',/未启用/,'readiness');
for(const stage of ['authorization','service'])check('tun',sample(trialView({ok:false,stage})),'warn',/授权或服务/,'profiles');
for(const k of ['closed','dns','routes'])check('tun',sample(trialView({ok:false,[k]:'unknown'})),'warn',null,'recovery');
check('tun',sample(trialView({ok:false,stage:'declined',closed:'fail'})),'bad',/未能确认/,'recovery');
for(const t of [trialView({epoch:6}),trialView({requestId:0}),trialView({}, {trialCurrent:false}),trialView({}, {lastCheckedAt:now-600000})])
  check('tun',sample(t),'info',/旧自检/);
check('tun',sample(tun({active:true,phase:'attention'})),'bad',null,'recovery');
check('tun',sample(tun({active:true,phase:'on'})),'info',/已启用/);
check('tun',sample(tun({active:false,phase:'on'})),'unknown',/状态有变化/);
check('tun',sample(tun({active:true,phase:'off'})),'unknown',/状态有变化/);
check('rescue',sample({proxyRescue:'ready'}),'info',/未开启/);
check('rescue',sample({proxyRescue:'stopped'}),'warn',/助手已停止/);
check('rescue',sample({proxyRescue:'previous'}),'info',/接管前/);
check('rescue',sample({lease:'external'},{lease:'external',owner:'verge'}),'info',/接管/);
check('rescue',sample({trial:{phase:'active',active:true}}),'info',/不启用/);
check('rescue',sample({trial:{phase:'conflict',active:false}}),'unknown',/归属/,'recovery');
check('rescue',sample({},{lease:'conflict'}),'unknown',/归属/,'recovery');
check('rescue',sample({},{owner:'other'}),'unknown',/归属/,'recovery');
check('rescue',sample({},{proxyOn:false}),'unknown',/归属/,'recovery');
for(const login of ['missing','old','other'])check('login',sample({},{login}),'warn',null,'settings');
for(const login of ['off','disabled'])check('login',sample({},{login}),'info',null,'settings');
check('login',sample({},{login:marker}),'unknown');
for(const bad of [marker,null,undefined,'constructor',0,-1,NaN,Infinity,1.2,Number.MAX_SAFE_INTEGER,[],{},[marker]]){
  const malformed=run({state:{...state,port:bad,profileId:bad,applied:{dns:bad},mode:bad,proxyRescue:bad,
    readiness:{...state.readiness,checkedAt:bad,carrier:bad,dnsCount:bad,webAt:bad},lease:bad,
    udpCheck:{...state.udpCheck,checkedAt:bad,stun:bad},tun:{phase:bad,trial:{message:bad}}},
    local:{...local,port:bad,lease:bad,login:bad,owner:bad,proxyOn:bad},now});
  assert.ok(Object.values(malformed).every(x=>x.tone!=='good'));
}
console.log('PASS diagnostic interpreter, '+scenarios+' isolated snapshots, 12 rows each');
