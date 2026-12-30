'use strict';
const assert=require('node:assert/strict');
const path=require('node:path'),fs=require('node:fs');
const {start,setup,root}=require('./scenario.cjs');
const dest=path.join(root,'build','day432','readiness');
fs.mkdirSync(dest,{recursive:true});
async function check(browser,width,height,theme){
  const {page,done,click,key,id}=await setup(browser,{width,height,theme,manual:true,globe:false,seed:0});
  const actions=()=>page.evaluate(()=>sim.queue.filter(m=>m.type==='udpCheck'||['inspectHandoff','retryNetworkRecovery','checkRuleHttps','cancelRuleHttps','checkGlobalHttps','cancelGlobalHttps'].includes(m.action)));
  const label=key=>id(key).textContent();
  try{
    await page.evaluate(()=>{
      const {state,update,snap,probe}=sim;
      Object.assign(state,{engine:'native',lease:'owned',pending:false,uncertain:false,
        applied:{...state.network,dns:'cloudflare',ipv6:true},
        networkRecovery:{generation:9,phase:'watching',retry:true},
        tun:{integrated:true,active:false,phase:'off'},
        readiness:{summary:'unknown',current:false,checkedAt:0,webAt:0,generation:9,revision:5},
        udpCheck:{reason:'ready',generation:9,checkedAt:0,running:false}});
      update();snap();probe();
    });
    assert.deepEqual(await actions(),[],'passive overview');
    await click('overviewCheck');
    await id('readinessPanel').waitFor({state:'visible'});
    assert.deepEqual(await actions(),[{type:'client',action:'inspectHandoff',epoch:2,requestId:1}]);
    await page.evaluate(()=>{
      const {state:s,update}=sim,now=Date.now();
      Object.assign(s.readiness,{current:true,summary:'attention',checkedAt:now,webAt:now,requestId:1,
        previousPort:7897,previousCount:2,clientCount:12,carrier:'wifiDirect',dnsCount:2,listener:true});
      Object.assign(s.udpCheck,{checkedAt:now,ntp:'pass',stun:'timeout'});
      Object.assign(s.tun,{lastCheckedAt:now,trialCurrent:true,
        trial:{requestId:4,epoch:2,tcp4:'pass',udp4:'pass',tcp6:'pass',udp6:'pass',closed:'pass',
          routes:'pass',dns:'pass',proxy:'pass',ok:true}});
      update();
    });
    assert.match(await label('rdLocalNote'),/原端口 7897 连接 2/);
    assert.equal(await label('rd-carrier'),'Wi-Fi Direct');
    assert.match(await label('rd-web'),/^通过/);
    assert.equal(await label('rd-stun'),'超时');
    assert.equal(await label('rd-ntp'),'通过');
    for(const k of ['tcp4','udp4','tcp6','udp6'])assert.equal(await label('rd-'+k),'通过');
    assert.equal(await page.evaluate(()=>{
      const p=document.querySelector('#readinessPanel'),b=p.querySelector('.rd-body'),r=p.getBoundingClientRect();
      return Math.abs(r.left+r.right-innerWidth)<2&&r.left>=0&&r.top>=0&&r.right<=innerWidth&&r.bottom<=innerHeight&&b.scrollWidth<=b.clientWidth+1;
    }),true,'fit window');
    await page.screenshot({path:path.join(dest,theme+'.png'),animations:'disabled'});
    await id('rdTun').scrollIntoViewIfNeeded();assert.ok(await id('rdTun').isVisible());
    await page.evaluate(()=>{
      Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async text=>{window.copied=text}}});
      sim.state.networkRecovery.detail='private://subscription.invalid/test';sim.update();
    });
    await click('rdCopy');
    const summary=await page.evaluate(()=>window.copied);
    assert.doesNotMatch(summary,/7897|17897|synth|美国|private:|subscription|示例线路/);
    assert.match(summary,/旧端口仍有连接/);assert.match(summary,/STUN　超时/);
    assert.equal(await label('rdCopy'),'已复制');
    await page.evaluate(()=>{navigator.clipboard.writeText=async()=>{throw Error('denied')}});
    await click('rdCopy');assert.equal(await label('rdCopy'),'重试复制');
    await click('rdRetry');
    assert.equal(await id('rdConfirm').isVisible(),true);
    await key('Escape');
    assert.equal(await id('rdConfirm').isVisible(),false);
    assert.equal(await id('readinessPanel').isVisible(),true);
    assert.equal((await actions()).length,1,'cancel has no network effect');
    await click('rdRetry');
    await page.evaluate(()=>{sim.state.networkRecovery.generation++;sim.update()});
    assert.equal(await id('rdConfirm').isVisible(),false,'revoke on network change');
    assert.equal(await label('rd-udp6'),'未测');
    assert.equal(await label('rd-ntp'),'未测');
    assert.doesNotMatch(await label('rdLocalNote'),/7897/);
    assert.equal(await label('rd-web'),'需复核');
    await page.evaluate(()=>{
      const s=sim.state;
      s.readiness.generation=s.udpCheck.generation=s.networkRecovery.generation;
      s.readiness.webAt=0;s.readiness.webExpired=true;s.readiness.current=false;
      s.tun.trialCurrent=false;s.udpCheck.checkedAt=Date.now()-600001;sim.update();
    });
    assert.equal(await label('rd-web'),'需复核');
    assert.equal(await label('rd-udp6'),'未测');
    assert.equal(await label('rd-stun'),'未测');
    await click('rdRetry');await click('rdAccept');
    assert.deepEqual((await actions()).at(-1),{type:'client',action:'retryNetworkRecovery',epoch:2,id:'synth',confirmed:true});
    await click('rdUdp');
    assert.deepEqual((await actions()).at(-1),{type:'udpCheck',action:'run',epoch:2});
    await page.evaluate(()=>{
      sim.state.lease='conflict';sim.state.networkRecovery.retry=false;
      sim.state.udpCheck.expired=true;sim.update();
    });
    assert.equal(await label('rd-stun'),'需复测');
    assert.match(await label('overviewCheck'),/归属冲突/);
    assert.equal(await id('rdRetry').isDisabled(),true);
    assert.equal(await id('rdManage').isVisible(),true);
    await click('rdManage');
    assert.equal(await id('profilesPage').isVisible(),true);
    await page.waitForFunction(()=>document.activeElement.id==='systemProxy');
    assert.equal((await actions()).length,3,'manage only navigates');
    await page.evaluate(()=>{
      sim.state.busy=true;sim.update();
      sim.send({type:'clientNavigate',page:'readiness'});
    });
    assert.equal(await id('readinessPanel').isVisible(),true,'tray route from profiles');
    assert.equal(await id('rdRefresh').isDisabled(),true);
    await key('Escape');
    await page.evaluate(()=>{sim.state.busy=false;sim.update()});
    await page.waitForTimeout(960);
    await page.evaluate(()=>sim.send({type:'clientNavigate',page:'readiness'}));
    assert.equal((await actions()).at(-1).action,'inspectHandoff');
    assert.equal((await actions()).length,4,'one local check when opened from tray');
    await page.evaluate(()=>sim.send({type:'clientNavigate',page:'readiness'}));
    assert.equal((await actions()).length,4,'no duplicate requests when already open');
    await page.evaluate(()=>{sim.state.running=false;sim.update()});
    assert.equal(await id('readinessPanel').isVisible(),false);
    assert.equal((await actions()).length,4);
    console.log('PASS local-only open, independent reports, generation, consent, session loss',theme,width,height);
  }finally{await done()}
}
async function ruleCheck(browser,width,height,theme){
  const {page,done,click,key,id}=await setup(browser,{width,height,theme,manual:true,globe:false,seed:0});
  const calls=()=>page.evaluate(()=>sim.queue.filter(m=>['inspectHandoff','retryNetworkRecovery','checkRuleHttps','cancelRuleHttps','checkGlobalHttps','cancelGlobalHttps'].includes(m.action)));
  const web=()=>id('rd-web').textContent();
  try{
    await page.evaluate(()=>{
      const {state,update,snap,probe}=sim;
      Object.assign(state,{engine:'native',mode:'rule',lease:'external',pending:false,uncertain:false,
        networkRecovery:{generation:8,phase:'watching',retry:false},
        tun:{integrated:true,active:false,phase:'off'},
        readiness:{summary:'unknown',current:false,checkedAt:0,generation:8,revision:2,
          ruleReady:true,webMode:'global',webAt:Date.now()},
        udpCheck:{reason:'global',generation:8,checkedAt:0,running:false}});
      Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async text=>{window.copied=text}}});
      update();snap();probe();
    });
    assert.deepEqual(await calls(),[]);
    await click('overviewCheck');
    assert.deepEqual(await calls(),[{type:'client',action:'inspectHandoff',epoch:2,requestId:1}]);
    await page.evaluate(()=>{
      const s=sim.state;
      Object.assign(s.readiness,{current:true,summary:'attention',checkedAt:Date.now(),requestId:1,
        clientCount:0,carrier:'wlan',dnsCount:1,listener:true});
      sim.update();
    });
    assert.equal(await web(),'需复核','cannot reuse a global proof');
    assert.ok(await id('rdUdp').isDisabled());
    await click('rdRetry');
    assert.match(await id('rdConfirm').textContent(),/cloudflare-dns\.com.*可能直连/);
    assert.doesNotMatch(await id('rdConfirm').textContent(),/刷新当前转发/);
    await key('Escape');
    assert.equal((await calls()).length,1,'cancelling consent sends nothing');
    await click('rdRetry');
    await page.evaluate(()=>{sim.state.readiness.revision++;sim.update()});
    assert.ok(await id('rdConfirm').isHidden(),'changed policy revokes confirmation');
    await click('rdRetry');
    await page.evaluate(()=>{sim.state.networkRecovery.generation++;sim.update()});
    assert.ok(await id('rdConfirm').isHidden(),'network change revokes confirmation');
    assert.ok(await id('rdRetry').isDisabled());
    await page.evaluate(()=>{
      const s=sim.state;s.lease='owned';s.readiness.generation=9;sim.update();
    });
    await click('rdRetry');
    assert.equal((await calls()).length,1,'a click alone cannot send a request');
    await click('rdAccept');
    assert.deepEqual((await calls()).at(-1),{type:'client',action:'checkRuleHttps',epoch:2,id:'synth',confirmed:true,
      requestId:2,generation:9,revision:3});
    await page.evaluate(()=>{
      const s=sim.state;s.busy=true;s.operation='checkRuleHttps';s.readiness.ruleTicket=2;sim.update();
    });
    assert.equal(await web(),'复核中');assert.equal(await id('rdRetry').textContent(),'取消复核');
    await click('rdRetry');
    assert.deepEqual((await calls()).at(-1),{type:'client',action:'cancelRuleHttps',epoch:2,requestId:2});
    await page.evaluate(()=>{
      const s=sim.state;s.busy=false;s.operation='';
      Object.assign(s.readiness,{webAt:0,webMode:'',ruleTicket:0});sim.update();
    });
    assert.equal(await web(),'尚未验证','cancel leaves no pass');
    await page.evaluate(()=>{
      Object.assign(sim.state.readiness,{webAt:Date.now(),webFailedAt:Date.now(),webMode:'rule'});sim.update();
    });
    assert.match(await web(),/^未通过/,'a failed retry supersedes a prior pass');
    await page.evaluate(()=>{
      Object.assign(sim.state.readiness,{summary:'ok',webAt:Date.now(),webFailedAt:0});sim.update();
    });
    assert.match(await web(),/^目标可达/);
    await click('rdCopy');
    assert.match(await page.evaluate(()=>window.copied),/仅检查当前规则.*可能直连.*固定节点/);
    assert.equal(await page.evaluate(()=>{
      const el=document.querySelector('#readinessPanel .rd-body');
      return el.scrollWidth<=el.clientWidth+1;
    }),true,'rule result fits narrow screens');
    await page.evaluate(()=>{sim.state.mode='global';sim.update()});
    assert.equal(await web(),'需复核','global cannot reuse a rule result');
    await page.evaluate(()=>{sim.state.mode='rule';sim.state.readiness.webAt=Date.now()-600000;sim.update()});
    assert.equal(await web(),'需复核');
    await page.evaluate(()=>{sim.state.tun.active=true;sim.state.readiness.webAt=Date.now();sim.update()});
    assert.ok(await id('rdRetry').isDisabled());
    assert.equal(await web(),'需复核');
    assert.equal((await calls()).length,3,'no recovery, node change, or additional checks');
    console.log('PASS rule HTTPS consent, fixed-target scope, cancellation and expiry',theme,width,height);
  }finally{await done()}
}
async function globalCheck(browser,width,height,theme){
  const {page,done,click,key,id}=await setup(browser,{width,height,theme,manual:true,globe:false,seed:0});
  const calls=()=>page.evaluate(()=>sim.queue.filter(m=>['inspectHandoff','retryNetworkRecovery','checkRuleHttps','cancelRuleHttps','checkGlobalHttps','cancelGlobalHttps'].includes(m.action)));
  const web=()=>id('rd-web').textContent();
  try{
    await page.evaluate(()=>{
      const {state,update,snap,probe}=sim;
      Object.assign(state,{engine:'native',mode:'global',lease:'owned',pending:false,uncertain:false,
        networkRecovery:{generation:7,phase:'paused',retry:false},applied:{dns:'system'},
        tun:{integrated:true,active:false,phase:'off'},udpCheck:{reason:'dns',generation:7,running:false},
        readiness:{summary:'unknown',current:false,generation:7,revision:9,globalReady:true,
          globalKey:'a'.repeat(32),ruleReady:false,webMode:'rule',webAt:Date.now()}});
      update();snap();probe();
    });
    assert.deepEqual(await calls(),[],'no background checks');
    await click('overviewCheck');
    assert.deepEqual(await calls(),[{type:'client',action:'inspectHandoff',epoch:2,requestId:1}]);
    await page.evaluate(()=>{
      Object.assign(sim.state.readiness,{current:true,summary:'unknown',checkedAt:Date.now(),requestId:1,
        clientCount:0,carrier:'wlan',dnsCount:1,listener:true});sim.update();
    });
    assert.equal(await web(),'需复核','no reused rule proof');
    assert.ok(await id('rdUdp').isDisabled());
    await click('rdRetry');
    assert.match(await id('rdConfirm').textContent(),/本机端口.*全局线路.*cloudflare-dns\.com.*只测一次/);
    assert.doesNotMatch(await id('rdConfirm').textContent(),/刷新当前转发/);
    await key('Escape');
    assert.equal((await calls()).length,1,'no request before consent');
    await click('rdRetry');
    await page.evaluate(()=>{sim.state.readiness.globalKey='b'.repeat(32);sim.update()});
    assert.ok(await id('rdConfirm').isHidden(),'new lease invalidates prior confirmation');
    await click('rdRetry');
    await page.evaluate(()=>{sim.state.networkRecovery.retry=true;sim.update()});
    assert.ok(await id('rdConfirm').isHidden(),'automatic recovery cannot inherit a one-time confirmation');
    await page.evaluate(()=>{sim.state.networkRecovery.retry=false;sim.update()});
    for(const [flag,value] of [['trial',{active:true}],['tun',{active:true}],['lease','external'],['lanShare',{enabled:true}]]){
      await page.evaluate(([field,v])=>{sim.state[field]=v;sim.update()},[flag,value]);
      assert.ok(await id('rdRetry').isDisabled(),flag);
      await page.evaluate(field=>{sim.state[field]=field==='lease'?'owned':{};sim.update()},flag);
    }
    await click('rdRetry');await click('rdAccept');
    assert.deepEqual((await calls()).at(-1),{type:'client',action:'checkGlobalHttps',epoch:2,id:'synth',confirmed:true,
      requestId:2,generation:7,revision:9,globalKey:'b'.repeat(32)});
    await page.evaluate(()=>{
      const s=sim.state;s.busy=true;s.operation='checkGlobalHttps';s.readiness.ruleTicket=2;sim.update();
    });
    assert.equal(await web(),'复核中');
    await click('rdRetry');
    assert.deepEqual((await calls()).at(-1),{type:'client',action:'cancelGlobalHttps',epoch:2,requestId:2});
    await page.evaluate(()=>{
      const s=sim.state;s.busy=false;s.operation='';
      Object.assign(s.readiness,{webAt:Date.now(),webFailedAt:Date.now(),webMode:'global',ruleTicket:0});sim.update();
    });
    assert.match(await web(),/^未通过/,'failed recheck supersedes the earlier success');
    await page.evaluate(()=>{Object.assign(sim.state.readiness,{webAt:Date.now(),webFailedAt:0});sim.update()});
    assert.match(await web(),/^通过/);
    assert.equal((await calls()).length,3,'one local inspection, one request and its cancellation');
    console.log('PASS single global HTTPS consent, lease identity, revocation and failure',theme,width,height);
  }finally{await done()}
}
(async()=>{
  const browser=await start();
  try{
    for(const shape of [[1280,800,'midnight'],[768,440,'glacier']]){
      await check(browser,...shape);await ruleCheck(browser,...shape);await globalCheck(browser,...shape);
    }
  }
  finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
