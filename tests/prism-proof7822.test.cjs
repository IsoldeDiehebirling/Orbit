'use strict';
// The local bridge supplies all evidence. No controller, network or profiles.
const {launch,open,assert,fs,path}=require('./prism-host.cjs');
const vm=require('node:vm');
const web=process.env.ORBIT_WEB||path.resolve(__dirname,'../web');
const box={};box.window=box;
for(const name of ['prism-diagnostics.js','prism-health-model.js']){
  vm.runInNewContext(fs.readFileSync(path.join(web,name),'utf8'),box,{filename:name,timeout:1500});
}
const portable=require(path.join(web,'prism-health-model.js'));
const now=1800000000000;
const base={running:true,epoch:1,profileId:'a',profiles:[{id:'a',count:1,available:1}],
  mode:'global',lease:'owned',engine:'native',port:17897,startedAt:now-900000,
  networkRecovery:{generation:12,phase:'watching'},applied:{dns:'system'}};
const ready={generation:12,revision:6,listener:true,current:true,dnsCount:1,carrier:'wlan',
  summary:'ok',checkedAt:now-500,webAt:now-1000,webMode:'global'};
const globalPass={webScope:'proxy',proxyVerified:true};
const rulePass={webMode:'rule',ruleReady:true,webScope:'rule',proxyVerified:false};
const noProof={webScope:'',proxyVerified:false};
let count=0;
function sample(change={},other={},rowsOverride){
  const state={...base,...other,readiness:{...ready,...change}};
  const inspect=box.PrismDiagnostics;
  const connection=inspect.connection(state,now,true);
  const rows=inspect({state,now});
  const input={state,now,connection,rows:rowsOverride||rows};
  const line=report=>report.items.find(x=>x.id==='https');
  const health=line(box.PrismHealthModel(input));
  assert.deepEqual(JSON.parse(JSON.stringify(health)),line(portable(input)));
  count++;
  return {connection,rows,result:line({items:rows}),health};
}
const pass=sample(globalPass);
assert.equal(pass.connection.tone,'ok');
assert.equal(pass.health.tone,'good');
assert.equal(pass.result.tone,'good');
assert.equal(sample().connection.tone,'ok','legacy host still accepted');
for(const changed of [noProof,{webScope:'proxy'},{proxyVerified:true},
  {...globalPass,webScope:'rule'},{...globalPass,proxyVerified:false},
  {...globalPass,proxyVerified:'true'},{...globalPass,revision:-1},
  {...globalPass,webScope:null},{...globalPass,webMode:'rule'},
  {...globalPass,generation:13},{...globalPass,webAt:0},{...globalPass,webAt:now+1},
  {...globalPass,webAt:now-600000},{...globalPass,webFailedAt:now-1},{...globalPass,webExpired:true}]){
  const v=sample(changed);
  assert.notEqual(v.connection.tone,'ok',JSON.stringify(changed));
  assert.notEqual(v.result.tone,'good',JSON.stringify(changed));
  assert.notEqual(v.health.tone,'good',JSON.stringify(changed));
}
assert.notEqual(sample(noProof,{},pass.rows).health.tone,'good','stale rows cannot restore proof');
assert.equal(sample(noProof,{networkRecovery:{generation:12,phase:'attention',updatedAt:now-2000}}).connection.tone,'warn');
assert.equal(sample({...noProof,webAt:now-620000}).connection.previous,'');
assert.equal(sample({...noProof,webFailedAt:now-1}).connection.status,'联网检查未通过');
assert.notEqual(sample(globalPass,{lease:'external'}).health.tone,'good');
const rule=sample(rulePass,{mode:'rule'});
assert.equal(rule.connection.tone,'idle');
assert.equal(rule.health.tone,'info');
assert.match(rule.health.detail,/可能直连/);
assert.match(rule.result.detail,/未验证代理/);
for(const change of [{webScope:'proxy'},{proxyVerified:true},{webScope:''},{ruleReady:false}]){
  const v=sample({...rulePass,...change},{mode:'rule'});
  assert.notEqual(v.result.detail,rule.result.detail);
  assert.notEqual(v.health.text,rule.health.text);
}
box.PrismDiagnostics.linkChanged(now-200);
assert.notEqual(sample(globalPass).connection.tone,'ok');
assert.notEqual(sample(globalPass).result.tone,'good');
console.log('PASS '+count+' scoped proof snapshots, desktop and portable');

(async()=>{
  const b=await launch();
  try{
    const p=await open(b,{freeze:true,mode:'global',lease:'owned',width:1160,height:720,timeout:8500});
    await p.evaluate(()=>{
      qa.send({type:'windowState',lineCheck:true,center:true,localCheck:true,hidden:false,compact:false});
      qa.s.networkRecovery={generation:12,phase:'watching',available:true};
    });
    const state=async(change,mode='global')=>{
      await p.evaluate(({change,mode,ready})=>{
        qa.s.mode=mode;
        qa.s.readiness={...ready,checkedAt:Date.now(),webAt:Date.now(),...change};
        qa.update();
      },{change,mode,ready});
    };
    const tone=async expected=>{
      await p.waitForFunction(t=>document.querySelector('.pm-caption').dataset.tone===t,expected);
      return p.locator('.pm-status').getAttribute('title');
    };
    const card=p.locator('.pc-health');
    await state(noProof);
    assert.doesNotMatch(await tone('idle'),/已通过/);
    assert.doesNotMatch(await card.innerText(),/刚刚验证/);
    await p.evaluate(()=>window.OrbitReadiness.open());
    const report=async(expected,signal,pattern)=>{
      await p.waitForFunction(([state,kind])=>document.querySelector('#overviewCheck')?.dataset.state===state&&
        document.querySelector('.pm-indicator')?.dataset.kind===kind,[expected,signal]);
      assert.match(await p.locator('#rd-web').textContent(),pattern);
    };
    await report('unknown','unverified',/^需复核/);
    await state({...globalPass,requestId:1});
    assert.match(await tone('ok'),/全局线路.*HTTPS/);
    await report('ok','verified',/^通过/);
    await p.locator('.pc-health',{hasText:'刚刚验证'}).waitFor();
    await state({...globalPass,proxyVerified:false});
    assert.doesNotMatch(await tone('idle'),/已通过/);
    await report('unknown','unverified',/^需复核/);
    assert.doesNotMatch(await card.innerText(),/刚刚验证/);
    await state(rulePass,'rule');
    await p.waitForFunction(()=>document.querySelector('.pm-status').title.includes('可能直连'));
    await report('ok','idle',/^目标可达/);
    assert.match(await p.locator('#overviewCheck').getAttribute('title'),/可能直连/);
    assert.equal(await p.locator('.pm-caption').getAttribute('data-tone'),'idle');
    assert.doesNotMatch(await card.innerText(),/刚刚验证/);
    await p.evaluate(()=>{qa.s.standby={enabled:true,recovery:true,recoverySlot:1,recoveryActiveSlot:1}});
    await state(globalPass);
    await report('unknown','unverified',/^目标可达/);
    assert.match(await p.locator('#overviewCheck').getAttribute('title'),/三站检查/);
    assert.notEqual(await p.locator('#rd-web').getAttribute('data-tone'),'ok');
    await p.evaluate(()=>{qa.s.standby=null;qa.s.trial={active:true};qa.update()});
    await tone('wait');
    assert.notEqual(await p.locator('.pm-indicator').getAttribute('data-kind'),'verified');
    const writes=await p.evaluate(()=>qa.calls.filter(c=>['checkGlobalHttps','checkRuleHttps','takeover','pick','start','stop','retryNetworkRecovery'].includes(c.action)));
    assert.deepEqual(writes,[]);
    assert.deepEqual(p.errors,[]);
    console.log('PASS local handshake, verified HTTPS, revocation and rule-mode fallback in isolated UI');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
