'use strict';
const {launch,open,click,assert,path,fs}=require('./prism-host.cjs');
// In-process fixtures only. Never authorize a probe or mutate the desktop.
(async()=>{
 const b=await launch();
 try{
  const p=await open(b,{width:1340,height:848,lease:'external',mode:'rule',write:true,freeze:true,timeout:6500});
  const q=s=>p.locator(s),key=k=>q('#pmCenter [data-key="'+k+'"]'),tab=t=>q('#xcTab-'+t);
  const shot=async n=>{
    if(!process.env.ORBIT_HEALTH_SHOTS)return;
    const dir=path.join(__dirname,'..','build','ops66');fs.mkdirSync(dir,{recursive:true});
    await p.waitForTimeout(320);
    await q('#pmCenter').screenshot({path:path.join(dir,n+'.png')});
  };
  const fits=async()=>{
    const list=await q('#pmCenter').evaluate(d=>{
      const bad=[],b=d.getBoundingClientRect();
      if(b.left< -1||b.top< -1||b.right>innerWidth+1||b.bottom>innerHeight+1)bad.push('bounds');
      for(const el of d.querySelectorAll('.xc-head,.xc-switch,.xc-scroll,.xh-grid,.xh-cell,.xh-key,.xh-intro,.xh-evidence,.xh-related,.xh-trigger,.xh-chip,.xh-line,.xh-heading,.xc-tab,.xc-foot,.xc-button,.xh-apps,.xh-link')){
        if(el.clientWidth>0&&el.scrollWidth>el.clientWidth+2)bad.push([el.className,el.scrollWidth,el.clientWidth]);
      }
      return bad;
    });
    assert.deepEqual(list,[],JSON.stringify(p.viewportSize())+JSON.stringify(list));
  };
  const signals=()=>p.evaluate(()=>{
    qa.s.networkRecovery={generation:4,phase:'watching',updatedAt:Date.now()-100000};
    qa.s.readiness={generation:4,checkedAt:Date.now(),current:true,carrier:'wlan',listener:true,dnsCount:2,revision:3};
    qa.s.applied={...qa.s.applied,dns:'system',ipv6:false};
    qa.s.proxyReview={local:true,port:7897,ready:true};qa.s.tun={active:false,phase:'off'};qa.update();
    qa.send({type:'windowState',center:true,localDns:true,lineCheck:true,appTraffic:true,localCheck:true,ruleLab:true,hidden:false,fullscreen:false,compact:false});
  });
  const ready=async(owned=false)=>{
    await p.waitForFunction(()=>document.querySelector('#pmCenter[aria-busy]')&&qa.calls.some(x=>x.type==='independence'));
    await p.evaluate(owned=>{
      const s=qa.s,ticket=qa.calls.filter(x=>x.type==='independence').at(-1).ticket;
      const state={epoch:s.epoch,running:true,port:s.port,listener:true,listenerKnown:true,checkedAt:Date.now(),lease:s.lease,
        desktopOnly:false,proxyOn:true,managed:false,pac:false,autoDetect:false,owner:'verge',systemPort:7897,tun:false,stale:false,
        previousOwner:'verge',previousPort:7897,previousSource:'current',previousNew:0,previousCount:2};
      if(owned)Object.assign(state,{owner:'orbit',systemPort:s.port,previousSource:'lease',previousCount:0});
      qa.send({type:'independenceResult',ticket:ticket-1,state:{...state,owner:'missing'}});
      if(!document.querySelector('#pmCenter[aria-busy]'))throw Error('wrong ticket accepted');
      qa.send({type:'independenceResult',ticket,state});
    },owned);
    await q('#pmCenter[aria-busy]').waitFor({state:'hidden'});
  };
  await signals();await click(p,'health');await ready();
  assert.equal(await q('.xh-cell').count(),8);assert.match(await key('health-proxy').innerText(),/Clash Verge/);
  await fits();await shot('health-light');
  for(const [phase,stage,label] of [['waiting','dhcp','网络出口'],['waiting','listenerWait','本机端口'],['checking','listener','本机端口']]){
    await p.evaluate(({phase,stage})=>{Object.assign(qa.s.networkRecovery,{phase,stage,attempt:2,waitMs:stage==='dhcp'?8000:700});qa.update()},{phase,stage});
    await p.waitForFunction(label=>document.querySelector('.xh-stage[aria-current=step]')?.textContent===label,label);
    await fits();if(stage==='listenerWait')await shot('health-recovery699');
  }
  await p.evaluate(()=>{Object.assign(qa.s.networkRecovery,{phase:'watching',stage:'',attempt:0,waitMs:0});qa.update()});
  await p.waitForFunction(()=>!document.querySelector('.xh-stages'));
  const count=await p.evaluate(()=>qa.calls.length);
  await key('healthExplain').click();await fits();await shot('health-explain');
  assert.equal(await key('healthExplain').getAttribute('aria-expanded'),'true');
  assert.equal(await q('.xh-evidence').count(),1);
  assert.match(await q('.xh-evidence').innerText(),/影响范围/);
  assert.match(await q('.xh-evidence').innerText(),/新请求/);
  await key('healthCompare-listener').click();
  assert.equal(await key('health-listener').getAttribute('aria-expanded'),'true');
  assert.equal(await key('healthExplain').getAttribute('aria-expanded'),'false');
  assert.equal(await q('.xh-evidence').count(),1);
  assert.equal(await p.evaluate(()=>document.activeElement.id),'xhEvidence');
  await key('healthCompare-proxy').click();
  assert.deepEqual(await p.evaluate(since=>qa.calls.slice(since).filter(m=>m.action),count),[]);
  await key('health-proxy').click();assert.equal(await q('.xh-evidence').count(),0);
  await key('health-proxy').click();
  assert.equal(await key('health-proxy').getAttribute('aria-expanded'),'true');
  await p.evaluate(()=>{qa.s.proxyReview.ready=false;qa.update()});
  await p.waitForFunction(()=>document.querySelector('[data-key="health-proxy"]').dataset.tone==='warn');
  await shot('health-review');assert.match(await q('.xh-finding').last().innerText(),/归属确认/);
  for(const [width,height] of [[805,665],[761,550],[710,584],[541,600],[430,932],[390,844],[360,625],[320,560]]){
    await p.setViewportSize({width,height});await fits();
    if(width===390){await key('health-proxy').click();await key('health-proxy').click();await shot('health-narrow')}
    await key('healthExplain').click();await fits();await key('healthExplain').click();await key('health-proxy').click();
  }
  await p.setViewportSize({width:1280,height:800});
  assert.deepEqual(await p.evaluate(()=>qa.calls.filter(v=>['takeover','restore','trialStart','clear','probe','checkRuleHttps','pick','recover','tun'].includes(v.action))),[]);
  await key('health-dns').click();await key('healthNext').click();
  await p.evaluate(()=>{
    const req=qa.calls.filter(x=>x.type==='localDns').at(-1);
    if(req.action!=='probe')throw Error('probe required');
    qa.send({...req,type:'localDnsResult',phase:'done',checkedAt:Date.now(),ok:true,elapsedMs:32,message:'测试目标通过'});
  });
  assert.equal(await key('health-dns').getAttribute('data-tone'),'good');
  await p.evaluate(()=>{qa.tick(61000);qa.update()});
  await p.waitForFunction(()=>document.querySelector('[data-key="health-dns"]').dataset.tone!=='good');
  assert.doesNotMatch(await key('health-proxy').innerText(),/Clash Verge/);
  await key('healthRepair').click();assert.equal(await tab('repair').getAttribute('aria-selected'),'true');
  await p.keyboard.press('Escape');await click(p,'theme');await signals();await click(p,'health');await ready();
  await shot('health-dark');await key('healthExplain').click();await shot('health-explain-dark');
  assert.match(await key('healthApps').innerText(),/应用体检[\s\S]*连接质量/);await key('healthApps').click();
  await q('dialog.pm-apptraffic[open]').waitFor();assert.equal(await q('dialog.pm-apptraffic h2').innerText(),'应用体检');
  assert.equal(await q('dialog.pm-apptraffic').getAttribute('data-quality'),'1');
  await p.keyboard.press('Escape');await click(p,'health');await ready();
  await p.evaluate(()=>qa.send({type:'windowState',center:true,hidden:true}));
  assert.equal(await q('#pmCenter[open]').count(),0);
  // The legacy global watcher can be paused in rule mode. A separate
  // three-site recovery run must still surface each native phase.
  await p.evaluate(()=>{
    qa.restore();qa.s.lease='owned';qa.s.standby={enabled:true,recovery:true,recoveryReason:'ready',
      continuous:true,smart:false,recoverySlot:0,recoveryActiveSlot:0,recoveryCandidateSlot:0,phase:'armed',
      choices:[{profileId:'qa1',node:'PRIVATE_ALIAS'}],checkedAt:Date.now(),recoveryMask:2};
    qa.update();
  });
  await signals();await click(p,'health');await ready(true);
  await p.waitForFunction(()=>document.querySelector('.xh-intro p')?.textContent.includes('Google、GitHub'));
  await fits();await shot('769-partial');
  const change=(phase,fields={})=>p.evaluate(({phase,fields})=>{
    qa.s.busy=['switching','verifying'].includes(phase);qa.s.operation=qa.s.busy?'standby':'';
    Object.assign(qa.s.networkRecovery,{phase:'paused',reason:'network'});
    Object.assign(qa.s.standby,{phase},fields);qa.update();
  },{phase,fields});
  for(const [phase,title] of [['checking','检查线路'],['switching','尝试切换'],['verifying','三站复核']]){
    await change(phase,phase==='verifying'?{recoverySlot:1,recoveryCandidateSlot:1,checkedAt:0,recoveryMask:-1}:{});
    await p.waitForFunction(title=>document.querySelector('.xh-stage[aria-current=step]')?.textContent===title,title);
    assert.equal(await q('.xh-intro').getAttribute('data-tone'),'info');
    assert.match(await key('health-proxy').innerText(),/星轨管理/);
    assert.doesNotMatch(await q('.xh-intro').innerText(),/PRIVATE_ALIAS|已验证/);
    await fits();
    if(phase==='verifying'){
      await shot('769-verifying');
      await p.setViewportSize({width:360,height:640});await fits();await shot('769-verifying-narrow');
      await p.setViewportSize({width:1280,height:800});
    }
  }
  const at=await p.evaluate(()=>Date.now());
  await change('cooldown',{recoveryActiveSlot:1,recoveryCandidateSlot:0,recoveryMask:7,checkedAt:at});
  await p.waitForFunction(()=>document.querySelector('.xh-title')?.textContent==='备用线路已验证');
  assert.equal(await q('.xh-stages').count(),0);await fits();await shot('769-backup');
  await change('error',{recoveryFailed:true,recoveryFailedAt:at,checkedAt:0,recoveryMask:-1});
  await p.waitForFunction(()=>document.querySelector('.xh-title')?.textContent==='自动恢复未完成');
  assert.equal(await q('.xh-intro').getAttribute('data-tone'),'warn');
  assert.match(await q('.xh-intro p').innerText(),/仍在使用备用 1/);
  await fits();await shot('769-error');
  await tab('diagnostics').click();
  assert.equal(await q('[data-check="https"]').getAttribute('data-tone'),'warn');
  await p.evaluate(()=>qa.tick(600000));
  await p.waitForFunction(()=>document.querySelector('[data-check="https"]')?.dataset.tone==='unknown');
  await p.keyboard.press('Escape');
  const home=await open(b,{width:1160,height:720,lease:'owned',mode:'rule',freeze:true});
  try{
    await home.evaluate(()=>{
      const now=Date.now();
      Object.assign(qa.s,{defaultTarget:'DIRECT',defaultPath:[],
        networkRecovery:{generation:4,phase:'watching',updatedAt:now-70000},
        readiness:{generation:4,revision:3,checkedAt:now,current:true,listener:true,webMode:'rule',ruleReady:true,webAt:now},
        standby:{enabled:true,recovery:true,continuous:true,smart:false,recoverySlot:0,phase:'armed',
          choices:[{profileId:'qa1',node:'TEST-NAME'}],checkedAt:now,recoveryMask:2}});
      qa.update();
    });
    const expect=async (title,kind,proof)=>{
      await home.waitForFunction(t=>document.querySelector('.pm-status')?.textContent===t,title);
      assert.equal(await home.locator('.pm-indicator').getAttribute('data-kind'),kind);
      assert.match(await home.locator('.pm-status').getAttribute('title'),proof);
      assert.doesNotMatch(await home.locator('.pm-status').getAttribute('title'),/TEST-NAME/);
    };
    const singleProbe=()=>home.evaluate(()=>{
      const sent=[],observer=Object.create(OrbitChecks.prototype);
      Object.assign(observer,{sentWarning:true,snapshot:{Mode:qa.s.mode},alert:kind=>sent.push(kind)});
      observer.onProbe({Port:qa.s.port,Status:'Up'},0,qa.s);
      return sent;
    });
    await expect('部分不通','warn',/Google、GitHub/);
    assert.deepEqual(await singleProbe(),[]);
    await home.evaluate(()=>{Object.assign(qa.s.standby,{recoveryMask:0});qa.update()});
    await expect('三站未通过','warn',/Google、Cloudflare、GitHub/);
    const phase=(phase,slot=0,active=0)=>home.evaluate(({phase,slot,active})=>{
      const busy=['switching','verifying'].includes(phase);
      Object.assign(qa.s,{busy,operation:busy?'standby':''});
      Object.assign(qa.s.standby,{phase,recoverySlot:slot,recoveryActiveSlot:active,recoveryMask:7,
        recoveryCandidateSlot:phase==='verifying'?slot:0});qa.update();
    },{phase,slot,active});
    await phase('switching');await expect('正在找备线','wait',/按顺序检查/);
    await phase('verifying',1);await expect('备线复核中','wait',/试用备用 1/);
    assert.deepEqual(await singleProbe(),[]);
    await phase('cooldown',1,1);await expect('已用备用线路','verified',/备用线路通过.*备用 1/);
    assert.deepEqual(await singleProbe(),['recovered']);
    await phase('verifying',0,1);await expect('原线路复核中','wait',/临时切回/);
    await phase('cooldown');await expect('已用原线路','verified',/已切回/);
    await phase('error');await expect('未能恢复','warn',/仍在使用原线路/);
    assert.deepEqual(await singleProbe(),[]);
    await phase('cooldown',1,1);
    await home.evaluate(()=>{qa.s.lease='external';qa.update()});
    await expect('其他代理生效','warn',/其他代理/);
    await home.evaluate(()=>{qa.s.lease='owned';qa.tick(600000);qa.update()});
    await expect('按需用线路','idle',/默认直连/);
    assert.deepEqual(await home.evaluate(()=>qa.calls.filter(c=>c.type==='standby'||c.type==='client'&&
      !['nodes','state'].includes(c.action))),[]);
    assert.deepEqual(home.errors,[]);
  }finally{await home.close()}
  assert.deepEqual(p.errors,[]);console.log('PASS health, local ownership, stale measurements, review, DNS, recovery, quality, small screens, hide');
 }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
