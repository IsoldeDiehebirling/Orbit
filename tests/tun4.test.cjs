'use strict';
// Runs entirely with a synthetic session in a browser with all outbound
// requests rejected. This test cannot touch Windows network configuration.
const path=require('node:path'), fs=require('node:fs'), {strict:assert}=require('node:assert');
const {start,setup}=require('./scenario.cjs');
const root=path.resolve(__dirname,'..'), ui=path.join(root,'web'), out=path.join(root,'build','tun4');
fs.mkdirSync(out,{recursive:true});
function documentSource(){
  const index=fs.readFileSync(path.join(ui,'index.html'),'utf8');
  const icons=index.match(/<svg\b[^>]*class="symbols"[^>]*>[\s\S]*?<\/svg>/)[0];
  const toolbar=index.slice(index.indexOf('<section id="profilesPage"'),index.indexOf('<div id="clientBanner"')).replace(' hidden>','>');
  assert(icons&&toolbar.includes('editNetwork'));
  const css=[...index.matchAll(/href="([\w-]+\.css)(?:\?v=[^"]+)?"\s*>/g)].map(m=>m[1]).filter(n=>fs.existsSync(path.join(ui,n)));
  assert(css.includes('tun4.css')&&index.includes('src="tun4.js'));
  return '<!doctype html><html lang="zh-CN"><meta charset=utf-8><title>星轨 TUN · 合成夹具</title>'+
    css.map(n=>'<link rel="stylesheet" href="/'+n+'">').join('')+
    '<body class="has-client">'+icons+'<div id="shell">'+toolbar+'</section></div><script src="/tun4.js"></script></body></html>';
}
function fixture(){
  const elem=id=>document.getElementById(id);
  elem('systemProxy').textContent='接管系统代理';
  elem('powerToggle').textContent='停止内核';
  elem('coreState').textContent='127.0.0.1:17897';
  if(elem('ownedFromProfile'))elem('ownedFromProfile').hidden=false;
  const state={profileId:'fake',epoch:4,mode:'global',selected:'日本 02',tun:{phase:'off',admin:true,active:false},
    running:true,engine:'mihomo',testing:false,parallel:false,lease:'off',busy:false,applied:{dns:'cloudflare',ipv6:false}};
  const sent=[],notices=[],recorded=[];
  const client={state,visible:true,page:'profiles',serial:0,
    send(action,body){sent.push({type:'client',action,epoch:state.epoch,...body})},
    record(message){recorded.push(message)},notify(m){notices.push(m)},settings(){notices.push('settings')}};
  const panel=window.OrbitTun.attach(client);
  window.t4={client,panel,state,sent,recorded,notices,set:update=>{Object.assign(state,update);panel.sync()}};
}
async function verifyClient(browser){
  const {page:p,id,key,click,done}=await setup(browser,{width:1120,height:730,run:true,profile:true,
    manual:true,globe:false,seed:2,motion:'reduce',reducedMotion:'reduce'});
  await p.evaluate(()=>{Object.assign(sim.state,{engine:'native',lease:'off',tun:{phase:'off',active:false,admin:false},
    applied:{dns:'cloudflare',ipv6:false}});sim.update()});
  await click('profilesNav');await click('tun4');
  assert((await id('tun4Status').innerText()).includes('内置引擎不提供 TUN'));
  await key('Escape');
  await p.evaluate(()=>{Object.assign(sim.state,{engine:'mihomo',lease:'off',tun:{phase:'off',active:false,admin:true}});sim.update()});
  for(const width of [850,851,880,922,960,990,1024,1100,1270,1366,1920]){
    await p.setViewportSize({width,height:width>1100?780:580});
    await p.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(()=>r()))));
    const errors=await p.evaluate(()=>{
      const failures=[],toolbar=document.querySelector('.cl-head');
      const controls=[...toolbar.querySelectorAll('h2,#coreState,#ownedFromProfile,#modeSwitcher,#editNetwork,#systemProxy,#tun4,#powerToggle')]
        .filter(el=>el.offsetWidth);
      for(const el of controls){
        if(el.scrollWidth>el.clientWidth+2)failures.push('clip '+(el.id||el.tagName));
        if(el.getBoundingClientRect().right>innerWidth+1)failures.push('offscreen '+el.id);
      }
      for(let i=0;i<controls.length;i++)for(let j=i+1;j<controls.length;j++){
        const a=controls[i].getBoundingClientRect(),b=controls[j].getBoundingClientRect();
        if(Math.min(a.right,b.right)>Math.max(a.left,b.left)+1&&Math.min(a.bottom,b.bottom)>Math.max(a.top,b.top)+1)
          failures.push('overlap '+controls[i].id+' '+controls[j].id);
      }
      return failures;
    });
    assert.deepEqual(errors,[],width+' '+JSON.stringify(errors));
  }
  await click('tun4');await click('tun4Apply');
  const req=await p.evaluate(()=>sim.queue.findLast(x=>x.action==='tun'));
  assert.equal(req.enable,true);assert.equal(Object.keys(req).length,9);
  await p.evaluate(r=>{
    sim.state.tun={phase:'on',active:true,device:'Orbit5-fdae3920',admin:true};sim.update();
    sim.send({...r,type:'clientResult',ok:true,message:'启用完成'});
  },req);
  assert.equal(await id('tun4Apply').innerText(),'关闭 TUN');
  assert(await p.evaluate(()=>document.querySelector('#tun4Dialog[open]')?.contains(document.activeElement)));
  await key('Control+k');assert.equal(await p.locator('dialog[open]').count(),1);
  await key('Escape');
  assert.deepEqual(await p.evaluate(()=>[document.activeElement.id,document.querySelector('#profilesPage').hidden,
    document.querySelectorAll('dialog[open]').length]),['tun4',false,0]);
  assert.equal(await p.evaluate(()=>sim.queue.filter(r=>r.action==='tun').length),1);
  await click('systemProxy');assert(!await id('clientDialog').isVisible());
  await click('tun4');await p.evaluate(()=>sim.window(true));assert(!await id('tun4Dialog').isVisible());
  await done();
}
async function verifyAssisted(browser){
  const {page:p,id,key,click,done}=await setup(browser,{width:1260,height:795,run:true,profile:true,
    manual:true,globe:false,seed:1,motion:'reduce',reducedMotion:'reduce'});
  const patch=fields=>p.evaluate(values=>{Object.assign(sim.state,values);sim.update()},fields);
  const stop={integrated:true,admin:false,phase:'off',active:false,relaunch:true,canRelaunch:false,inspect:true};
  const inspect=async (uplink='wifiDirect',delta=0)=>p.evaluate(({uplink,delta})=>{
    const q=sim.queue.findLast(m=>m.action==='tunInspect');
    if(!q)throw Error('expected a local inspection');
    sim.send({type:'tunInspection',epoch:q.epoch,requestId:q.requestId+delta,uplink});
    return Object.keys(q).sort();
  },{uplink,delta});
  const open=async()=>{await click('tun4');await inspect()};
  const counts=()=>p.evaluate(()=>sim.queue.filter(m=>m.action==='tun'||m.type==='adminRelaunch'||m.action==='takeover').length);
  await patch({engine:'native',lease:'owned',network:{port:0,dns:'system',ipv6:false,rules:''},
    applied:{dns:'system',ipv6:false},tun:stop});
  await click('profilesNav');await click('tun4');
  assert.deepEqual(await inspect('candidate',1),['action','epoch','requestId','type']);
  assert((await id('tun4CheckUplink').innerText()).includes('检查中'));
  await inspect();
  assert((await id('tun4CheckUplink').innerText()).includes('Wi-Fi Direct'));
  assert.equal(await id('tun4Relaunch').innerText(),'以管理员身份重新打开');
  assert(await id('tun4Relaunch').isDisabled());
  assert.equal(await id('tun4FixEngine').innerText(),'停止内核');
  assert.equal(await id('tun4FixProxy').innerText(),'恢复原代理');
  await patch({localRetired:true});
  assert.equal(await id('tun4FixProxy').innerText(),'关闭系统代理');
  await patch({localRetired:false});
  assert.equal(await id('tun4FixProxy').innerText(),'恢复原代理');
  await id('tun4Dialog').screenshot({path:path.join(out,'guided.png')});
  for(const [width,height] of [[320,490],[390,844],[720,580],[980,700],[1366,768],[1920,1080]]){
    await p.setViewportSize({width,height});
    const clip=await p.evaluate(()=>[...document.querySelectorAll('#tun4Dialog,#tun4Dialog .t4-content,#tun4Dialog .t4-row,#tun4Dialog .t4-actions,#tun4Dialog .t4-link')]
      .filter(n=>n.clientWidth>0&&n.scrollWidth-n.clientWidth>2).map(n=>n.id||n.className));
    assert.deepEqual(clip,[],'guided layout at '+width);
  }
  await p.setViewportSize({width:1260,height:795});
  await click('tun4FixProxy');
  assert((await id('clQuestion').innerText()).includes('核对当前 Windows 代理'));
  await key('Escape');
  await open();await click('tun4FixDns');assert.equal(await p.evaluate(()=>document.activeElement.id),'clientDns');
  await key('Escape');
  await patch({lease:'off',tun:{...stop,admin:true},applied:{dns:'alidns',ipv6:false}});
  await open();
  assert((await id('tun4Status').innerText()).includes('Wi-Fi Direct'));
  assert.equal(await id('tun4Apply').innerText(),'设置 IPv6');
  await id('tun4Dialog').screenshot({path:path.join(out,'wifi-direct.png')});
  await click('tun4Apply');assert.equal(await p.evaluate(()=>document.activeElement.id),'clientIPv6');
  assert(!await id('clientIPv6').isChecked());await key('Escape');
  await patch({pending:true,network:{port:0,dns:'alidns',ipv6:true,rules:''}});
  await open();assert.equal(await id('tun4FixEngine').innerText(),'应用最新设置');
  await click('tun4FixEngine');assert.equal(await id('clAccept').innerText(),'立即应用');await key('Escape');
  await patch({pending:false,applied:{dns:'alidns',ipv6:true}});
  await open();assert.equal(await id('tun4Apply').innerText(),'开启本次 TUN');
  assert((await id('tun4Dialog').innerText()).includes('Cloudflare 的 TLS 连接'));
  await click('tun4Refresh');await inspect('wifiDirect',-1);
  assert(await id('tun4Apply').isDisabled());await inspect();
  assert.equal(await counts(),0);
  await patch({running:false,profileId:'',epoch:3,tun:{...stop,canRelaunch:true},applied:null});
  assert(await id('tun4Dialog').isHidden());
  await open();
  assert(await id('tun4Relaunch').isEnabled());
  await patch({busy:true});assert(await id('tun4Relaunch').isDisabled());
  await patch({busy:false,lease:'conflict'});assert(await id('tun4Relaunch').isDisabled());
  await patch({lease:'off'});await click('tun4Relaunch');
  assert.deepEqual(await p.evaluate(()=>sim.queue.filter(m=>m.type==='adminRelaunch')),[{type:'adminRelaunch',epoch:3}]);
  assert.equal(await counts(),1);
  await done();
}
async function verifyTrials(browser){
  const {page:p,id,key,click,done}=await setup(browser,{width:1280,height:800,run:true,profile:true,
    manual:true,globe:false,seed:1,motion:'reduce',reducedMotion:'reduce'});
  const patch=fields=>p.evaluate(values=>{Object.assign(sim.state,values);sim.update()},fields);
  const can={integrated:true,admin:true,phase:'off',active:false,trialSupported:true,trialBusy:false,
    trialUdp:true,trialStable:true,trial:null};
  const ready={engine:'native',mode:'global',lease:'off',busy:false,operation:'',pending:false,uncertain:false,
    network:{dns:'alidns',ipv6:true,port:0,rules:''},applied:{dns:'alidns',ipv6:true},tun:can};
  const requests=()=>p.evaluate(()=>sim.queue.filter(m=>m.action==='tun'));
  const reply=(q,ok,message)=>p.evaluate(result=>sim.send(result),{...q,type:'clientResult',ok,message});
  const job=id('tun4Trial'),card=id('tun4Report'),dialog=id('tun4Dialog'),apply=id('tun4Apply');
  const cell=key=>card.locator('[data-test="'+key+'"]').innerText();
  const layout=async width=>{
    const errors=await p.evaluate(()=>{
      const all=[...document.querySelectorAll('#tun4Dialog,#tun4Dialog *')],bad=[];
      for(const n of all){
        const r=n.getBoundingClientRect();
        if(!r.width||!r.height)continue;
        if(r.left<-1||r.right>innerWidth+1)bad.push('offscreen '+(n.id||n.className));
        if(n.clientWidth>0&&n.scrollWidth>n.clientWidth+3&&n.matches('#tun4Dialog,.t4-content,.t4-trial,.t4-actions,td,th,.t4-recovery,button'))bad.push('clipped '+(n.id||n.className));
        if(n.matches('.t4-actions button')&&(r.bottom>innerHeight||r.top<0))bad.push('footer out of view');
      }
      return bad;
    });
    assert.deepEqual(errors,[],'trial layout at '+width);
  };
  await patch(ready);await click('profilesNav');await click('tun4');
  assert(await job.isEnabled());assert(await card.isHidden());
  for(const [delta,hint] of [
    [{mode:'rule'},'全局模式'],[{mode:'direct'},'全局模式'],[{applied:{dns:'alidns',ipv6:false}},'IPv6'],
    [{tun:{...can,trialUdp:false}},'支持 UDP'],[{tun:{...can,trialStable:false,trialUdp:false}},'手动选定'],
    [{pending:true},'应用最新配置'],[{applied:{dns:'system',ipv6:true}}], [{lease:'external'}],
    [{tun:{...can,admin:false}}],[{uncertain:true}],[{busy:true}],[{applied:null}]
  ]){
    await patch({...ready,...delta});
    assert(await job.isDisabled(),JSON.stringify(delta));
    if(hint)assert((await id('tun4Hint').innerText()).includes(hint),hint);
    await job.evaluate(el=>el.click());
  }
  await patch({...ready,tun:{...can,trialSupported:false}});
  assert(await job.isHidden());
  await patch({...ready,tun:{...can,phase:'on',active:true}});
  assert(await job.isHidden());assert.equal(await apply.innerText(),'关闭 TUN');
  await patch(ready);
  assert.deepEqual(await requests(),[]);
  for(const [w,h] of [[320,484],[390,755],[453,580],[454,570],[800,610],[1280,800]]){
    await p.setViewportSize({width:w,height:h});await layout(w);
  }
  await dialog.screenshot({path:path.join(out,'trial-ready.png')});
  await job.focus();await key('Enter');
  const list=await requests(),first=list[0];
  assert.equal(list.length,1);
  assert.deepEqual(Object.keys(first).sort(),['action','confirmed','enable','epoch','id','mode','previous','requestId','trial','type']);
  assert(first.trial===true&&first.confirmed===true&&first.enable===true&&first.mode==='global'&&first.id==='synth');
  assert.equal(await id('tun4Status').innerText(),'等待本机确认');
  assert(await card.isVisible());assert(await apply.isHidden());assert(await job.isHidden());
  await job.evaluate(el=>el.click());await apply.evaluate(el=>el.click());
  await reply({...first,requestId:first.requestId+1},true,'过期消息');
  assert.equal((await requests()).length,1);assert((await dialog.innerText()).includes('等待本机确认'));
  await reply(first,false,'已取消自检');
  assert(await card.isHidden());assert(await job.isEnabled());
  assert.equal(await p.locator('#tun4Dialog .t4-error').innerText(),'已取消自检');
  await job.click();
  const q=(await requests())[1];
  const state=(phase,active)=>patch({busy:true,operation:'tun',tun:{...can,phase,active,trialBusy:true}});
  await state('starting',false);assert((await id('tun4Status').innerText()).includes('准备'));
  assert.equal(await cell('tcp4'),'等待');
  await state('on',true);assert.equal(await cell('udp6'),'检测中');
  assert.equal(await cell('closed'),'已接管');
  assert(await apply.isHidden());assert(await job.isHidden());
  await key('Escape');assert(await dialog.isHidden());
  await click('tun4');assert(await card.isVisible());assert.equal(await cell('udp6'),'检测中');
  await dialog.screenshot({path:path.join(out,'trial-running.png')});
  await state('closing',true);assert.equal(await cell('routes'),'核对中');
  await state('off',false);assert.equal(await cell('dns'),'核对中');
  assert.equal((await requests()).length,2);
  const report={tcp4:'pass',udp4:'fail',tcp6:'unknown',udp6:'timeout',closed:'pass',routes:'pass',dns:'unknown',
    epoch:q.epoch,requestId:q.requestId,ok:false,message:'https://do-not-print.invalid'};
  const display=(trial,extra={})=>patch({...ready,tun:{...can,trial,...extra}});
  await display(report);await reply(q,false,'部分检测未完成，请核对结果。');
  const outcomes=()=>Promise.all(['tcp4','udp4','tcp6','udp6','closed','routes','dns'].map(cell));
  assert.deepEqual(await outcomes(),['通过','失败','未测','超时','已关闭','已恢复','未确认']);
  assert((await id('tun4Reason').innerText()).includes('请检查路由和 DNS'));
  assert(!(await dialog.innerText()).includes('do-not-print'));
  assert(await job.isEnabled());assert.equal(await apply.innerText(),'开启本次 TUN');
  assert((await id('tun4TrialSummary').innerText()).includes('需核对'));
  await dialog.screenshot({path:path.join(out,'trial-partial.png')});
  for(const theme of ['midnight','space','tactical','aurora','glacier']){
    await p.evaluate(t=>{document.documentElement.dataset.theme=t;document.body.dataset.theme=t},theme);
    for(const [w,h] of [[320,485],[390,844],[454,560],[800,610],[1366,768]]){
      await p.setViewportSize({width:w,height:h});await layout(w);
      if(theme==='glacier'&&w===390)await dialog.screenshot({path:path.join(out,'trial-compact.png')});
    }
  }
  await display({...report,closed:'fail',routes:'fail',dns:'fail'}, {phase:'attention',active:true});
  assert.equal(await cell('closed'),'待核实');assert.equal(await cell('routes'),'有变化');
  assert(await job.isHidden());assert.equal(await apply.innerText(),'重新核对回收状态');
  await display({...report,tcp6:'<img onerror=alert()>',dns:'hidden address'});
  assert.equal(await cell('tcp6'),'未测');assert.equal(await cell('dns'),'未确认');
  await display({...report,epoch:1});assert(await card.isHidden());
  await display(report);await patch({mode:'rule'});assert(await card.isHidden());
  await display(null);await job.click();const latest=(await requests())[2];
  const all={...report,requestId:latest.requestId,tcp6:'pass',udp4:'pass',udp6:'pass',dns:'pass',ok:true};
  await display(all);await reply(latest,true,'自检已完成');
  assert.equal(await id('tun4TrialSummary').innerText(),'4 / 4 通过 · 已恢复');
  assert.equal(await id('tun4Status').innerText(),'自检结束，TUN 已关闭');
  assert.equal(await card.getAttribute('data-status'),'ok');
  assert.equal(await apply.innerText(),'开启本次 TUN');
  await dialog.screenshot({path:path.join(out,'trial-ok.png')});
  await job.click();const old=(await requests())[3];
  await patch({epoch:3,tun:can});assert(await dialog.isHidden());
  await reply(old,true,'过期消息');await click('tun4');assert(await card.isHidden());
  await apply.click();
  const ordinary=(await requests()).at(-1);
  assert(ordinary.enable===true&&!Object.hasOwn(ordinary,'trial')&&Object.keys(ordinary).length===9);
  await done();
}
async function verifyRetainedTrials(browser){
  const {page:p,id,click,done}=await setup(browser,{width:1280,height:820,run:true,profile:true,
    manual:true,globe:false,seed:1,motion:'reduce',reducedMotion:'reduce'});
  const can={integrated:true,admin:false,broker:true,phase:'off',active:false,trialSupported:true,
    trialStable:true,trialUdp:true,trialBusy:false,trialKeepProxy:true,trial:null};
  const ready={engine:'native',mode:'global',lease:'owned',localRetired:true,busy:false,operation:'',pending:false,
    lanShare:{enabled:false},uncertain:false,network:{dns:'alidns',ipv6:true,port:0,rules:''},
    applied:{dns:'alidns',ipv6:true},tun:can};
  const patch=fields=>p.evaluate(values=>{Object.assign(sim.state,values);sim.update()},fields);
  const requests=()=>p.evaluate(()=>sim.queue.filter(m=>m.action==='tun'));
  const reply=(q,ok,message)=>p.evaluate(result=>sim.send(result),{...q,type:'clientResult',ok,message});
  const job=id('tun4Trial'),apply=id('tun4Apply'),dialog=id('tun4Dialog'),card=id('tun4Report');
  const cell=k=>card.locator('[data-test="'+k+'"]').innerText();
  const layout=async()=>{
    for(const [width,height] of [[320,485],[390,800],[454,580],[780,600],[1280,820]]){
      await p.setViewportSize({width,height});
      const bad=await dialog.evaluate(el=>[el,...el.querySelectorAll('.t4-content,.t4-actions,.t4-row,.t4-trial,.t4-recovery,button,dd,dt')]
        .filter(n=>n.clientWidth>0&&n.scrollWidth>n.clientWidth+3).map(n=>n.id||n.className||n.tagName));
      assert.deepEqual(bad,[],'retained trial layout '+width);
    }
  };
  await patch(ready);await click('profilesNav');await click('tun4');
  assert(await job.isEnabled()&&await apply.isHidden());
  assert(await id('tun4Relaunch').isHidden()&&await id('tun4FixEngine').isHidden());
  assert((await id('tun4CheckProxy').innerText()).includes('自检时保留'));
  assert((await id('tun4CheckAdmin').innerText()).includes('按次授权'));
  assert((await id('tun4Reason').innerText()).includes('保留'));
  await patch({tun:{...can,service:true}});
  assert((await id('tun4CheckAdmin').innerText()).includes('按需服务'));
  assert((await id('tun4Reason').innerText()).includes('按需启动'));
  assert(await job.isEnabled()&&await apply.isHidden());
  await layout();await dialog.screenshot({path:path.join(out,'trial-service.png')});
  await patch({tun:can});
  await layout();await dialog.screenshot({path:path.join(out,'trial-retained.png')});
  for(const blocked of [{lease:'external'},{lease:'conflict'},{lease:'recoverable'},{lease:'unsupported'},
    {tun:{...can,trialKeepProxy:false}},{tun:{...can,trialKeepProxy:1}},{tun:{...can,broker:false}},
    {lanShare:{enabled:true}},{busy:true},{mode:'rule'},{applied:{dns:'system',ipv6:true}}]){
    await patch({...ready,...blocked});assert(await job.isDisabled(),JSON.stringify(blocked));
    await job.evaluate(el=>el.click());
  }
  await patch(ready);await apply.evaluate(el=>el.click());assert.deepEqual(await requests(),[]);
  await job.click();
  const q=(await requests())[0];
  assert.equal(Object.keys(q).length,11);
  assert(q.keepProxy===true&&q.trial===true&&q.confirmed===true&&q.enable===true&&q.mode==='global');
  await patch({busy:true,operation:'tun',tun:{...can,trialBusy:true,phase:'starting',active:true}});
  assert((await id('tun4Reason').innerText()).includes('Windows'));
  const stopped={epoch:q.epoch,requestId:q.requestId,stage:'declined',ok:false,proxy:'pass',
    tcp4:'unknown',tcp6:'unknown',udp4:'unknown',udp6:'unknown',closed:'pass',routes:'pass',dns:'pass'};
  await patch({...ready,tun:{...can,trial:stopped}});await reply(q,false,'已取消 Windows 管理员授权，未启用 TUN。');
  assert((await id('tun4Status').innerText()).includes('取消'));
  assert.equal(await cell('closed'),'未开启');assert.equal(await cell('proxy'),'未变');
  assert.equal(await cell('routes'),'未变');assert.equal(await cell('tcp4'),'未测');
  assert(!(await id('tun4TrialSummary').innerText()).includes('已恢复'));
  assert(await dialog.locator('.t4-error').isHidden());
  await job.click();const retry=(await requests()).at(-1);
  assert(retry.requestId!==q.requestId&&retry.keepProxy===true);
  const passed={...stopped,requestId:retry.requestId,stage:'complete',tcp4:'pass',tcp6:'pass',udp4:'pass',udp6:'pass',ok:true};
  await patch({...ready,tun:{...can,trial:passed}});await reply(retry,true,'自检已完成。');
  assert(!(await dialog.innerText()).includes('取消'));
  assert.equal(await card.getAttribute('data-status'),'ok');assert.equal(await cell('proxy'),'未变');
  await layout();await dialog.screenshot({path:path.join(out,'trial-retained-ok.png')});
  await patch({tun:{...can,trial:{...passed,proxy:'fail'}}});
  assert.equal(await cell('proxy'),'待核实');assert.equal(await card.getAttribute('data-status'),'warn');
  assert((await id('tun4Reason').innerText()).includes('代理'));
  await patch({...ready,tun:{...can,admin:true,broker:false}});
  assert(await job.isEnabled()&&await apply.isHidden());
  await patch({...ready,lease:'off',tun:{...can,trialKeepProxy:false}});
  assert(await apply.isVisible()&&await job.isEnabled());
  await apply.click();const ordinary=(await requests()).at(-1);
  assert(ordinary.enable===true&&!Object.hasOwn(ordinary,'trial')&&!Object.hasOwn(ordinary,'keepProxy'));
  await patch({tun:{...can,broker:false,active:true,phase:'on'}});
  await reply(ordinary,true,'TUN 已开启');
  assert.equal(await apply.innerText(),'关闭 TUN');
  await apply.click();const close=(await requests()).at(-1);
  assert(close.enable===false&&!Object.hasOwn(close,'keepProxy'));
  assert.deepEqual(await p.evaluate(()=>sim.queue.filter(m=>m.type==='adminRelaunch'||['takeover','restore','stop','recover'].includes(m.action))),[]);
  await done();
}
async function verify(){
  const browser=await start();
  try {
    const page=await browser.newPage({locale:'zh-CN',serviceWorkers:'block',reducedMotion:'reduce',viewport:{width:1160,height:730}});
    const issues=[];
    page.on('pageerror',e=>issues.push(e.message));
    page.on('console',m=>{if(m.type()==='error')issues.push(m.text())});
    page.setDefaultTimeout(4500);
    const main=documentSource();
    await page.route('**/*',r=>{
      const u=new URL(r.request().url());
      if(u.origin==='https://orbit.local'){
        if(u.pathname==='/index.html')return r.fulfill({body:main,contentType:'text/html;charset=utf-8'});
        if(/^\/(?:tun4\.js|[\w-]+\.css)$/.test(u.pathname))return r.fulfill({path:path.join(ui,u.pathname)});
      }
      issues.push(u.origin+' '+u.pathname);return r.abort();
    });
    await page.goto('https://orbit.local/index.html');
    await page.evaluate(fixture);
    const q=s=>page.locator(s), ctl=q('#tun4'), popup=q('#tun4Dialog'), btn=q('#tun4Apply'), info=q('#tun4Status');
    const change=s=>page.evaluate(p=>t4.set(p),s);
    const calls=()=>page.evaluate(()=>t4.sent);
    await page.evaluate(()=>{
      window.escapedToHost=0;
      document.addEventListener('keydown',e=>{if(e.key==='Escape')window.escapedToHost++});
    });
    await change({testing:true});assert(await ctl.isHidden());
    await change({testing:false,parallel:true});assert(await ctl.isHidden());
    await change({parallel:false,engine:'native'});
    await ctl.click();
    assert((await info.innerText()).includes('内置引擎不提供 TUN'));
    assert.equal(await popup.locator('.t4-point b').nth(1).textContent(),'本机端口');
    await popup.screenshot({path:path.join(out,'native.png')});
    assert(await btn.isHidden());
    await page.evaluate(()=>t4.panel.submit());
    await page.keyboard.press('Escape');
    assert(await popup.isHidden());
    assert.equal(await page.evaluate(()=>window.escapedToHost),0);
    assert.equal(await page.evaluate(()=>document.activeElement.id),'tun4');
    assert.equal(await page.evaluate(()=>{
      const observer=new MutationObserver(()=>{});
      observer.observe(document.getElementById('tun4'),{attributes:true,childList:true,subtree:true});
      for(let n=0;n<100;n++)t4.panel.sync();
      t4.client.visible=false;
      for(let n=0;n<100;n++)t4.set({operation:n%2?'tun':''});
      const writes=observer.takeRecords().length;observer.disconnect();
      t4.client.visible=true;t4.set({operation:''});
      return writes;
    }),0);
    await change({running:true,engine:'native',applied:{dns:'cloudflare',ipv6:false},tun:{integrated:true,phase:'off',admin:false}});
    await ctl.click();assert(await btn.isHidden());
    assert.equal(await q('#tun4Stack').innerText(),'gVisor');assert.equal(await q('#tun4Ip').innerText(),'仅 IPv4');
    await change({tun:{integrated:true,phase:'off',admin:true},applied:{dns:'alidns',ipv6:true}});
    assert((await info.innerText()).includes('IPv6'));assert.equal(await btn.innerText(),'开启本次 TUN');
    await change({applied:{dns:'cloudflare',ipv6:false}});
    assert.equal(await btn.innerText(),'开启本次 TUN');
    assert.ok((await popup.innerText()).includes('安装 Wintun 驱动'));assert.ok((await popup.innerText()).includes('IPv6 可能继续直连'));
    await popup.screenshot({path:path.join(out,'integrated.png')});
    await change({tun:{integrated:true,phase:'on',admin:true,active:true,device:'Orbit5-67f34abe'}});
    assert.equal(await btn.innerText(),'关闭 TUN');
    await page.keyboard.press('Escape');
    await change({running:false,engine:'mihomo',tun:{admin:false,active:false,phase:'off'}});
    await ctl.click();
    assert((await info.innerText()).includes('未启动'));assert(await btn.isHidden());
    await change({running:true,tun:{admin:false,active:false,phase:'off'}});
    assert((await info.innerText()).includes('管理员'));assert(await btn.isHidden());
    for(const lease of ['owned','external','unknown','recoverable','unsupported','conflict']){
      await change({lease,tun:{admin:true,active:false,phase:'off'}});
      assert((await info.innerText()).includes('系统代理'));assert(await btn.isHidden());
    }
    await change({lease:'off',applied:{dns:'system'}});
    assert.equal(await btn.innerText(),'网络与规则');
    await btn.click();assert(await popup.isHidden());
    assert.deepEqual(await page.evaluate(()=>t4.notices),['settings']);
    await change({applied:{dns:'cloudflare',ipv6:false}});
    await ctl.click();
    await change({uncertain:true});
    assert(await btn.isHidden());await change({uncertain:false});
    assert.equal(await btn.innerText(),'开启本次 TUN');
    await change({busy:true});assert(await btn.isDisabled());
    await change({busy:false});
    assert.deepEqual(await calls(),[]);

    const tests=[[320,486],[390,844],[770,495],[893,585],[960,680],[1100,680],[1366,768],[1920,1080]];
    const themes=['midnight','space','tactical','aurora','glacier'];
    for(const theme of themes){
      await page.evaluate(s=>{document.documentElement.dataset.theme=s;document.body.dataset.theme=s},theme);
      for(const [width,height] of tests){
        await page.setViewportSize({width,height});
        const errors=await page.evaluate(()=>{
          const failures=[];
          const area=document.getElementById('tun4Dialog'),foot=area.querySelector('.t4-actions');
          if(area.getBoundingClientRect().bottom-foot.getBoundingClientRect().bottom>3)failures.push(['excess bottom space']);
          const nodes=document.querySelectorAll('#tun4Dialog,#tun4Dialog *,.cl-head,.cl-head button');
          for(const node of nodes){
            const b=node.getBoundingClientRect();if(!b.width||!b.height)continue;
            if(b.x<-1||b.right>innerWidth+1)failures.push([node.id||node.className,b.x,b.right]);
            if(node.scrollWidth>node.clientWidth+3&&node.clientWidth>0&&node.matches('#tun4Dialog,.t4-content,.t4-details,.t4-item,.t4-actions,.cl-head,.cl-head button'))failures.push([node.id||node.className,node.scrollWidth,node.clientWidth]);
            if(node.matches('#tun4Apply')&&(b.y<=0||b.bottom>innerHeight))failures.push(['button',b.y,b.bottom]);
          }
          const controls=[...document.querySelectorAll('.cl-head button,.cl-head h2,.cl-head #coreState')]
            .map(n=>n.getBoundingClientRect()).filter(r=>r.width&&r.height);
          for(let a=0;a<controls.length;a++)for(let b=0;b<a;b++){
            const u=controls[a],v=controls[b];
            if(Math.min(u.right,v.right)>Math.max(u.left,v.left)+1&&Math.min(u.bottom,v.bottom)>Math.max(u.top,v.top)+1)failures.push(['toolbar overlap',a,b]);
          }
          return failures;
        });
        assert.deepEqual(errors,[],theme+' '+width+'x'+height+' '+JSON.stringify(errors));
        if((theme==='midnight'&&width===1366)||(theme==='glacier'&&width===390))
          await popup.screenshot({path:path.join(out,'enable-'+width+'.png')});
      }
    }
    await btn.click();
    assert(await page.evaluate(()=>document.querySelector('#tun4Dialog').contains(document.activeElement)));
    await page.evaluate(()=>t4.panel.submit());
    assert.deepEqual(await calls(),[{type:'client',action:'tun',epoch:4,requestId:1,id:'fake',enable:true,previous:'日本 02',mode:'global',confirmed:true}]);
    assert(await btn.isDisabled());
    const reply=(id,ok=true)=>page.evaluate(([requestId,ok])=>t4.panel.receive({type:'clientResult',action:'tun',id:'fake',requestId,ok,message:ok?'完成':'已取消'}),[id,ok]);
    await reply(2);assert(await btn.isDisabled());
    await reply(1,false);assert.equal(await q('.t4-error').textContent(),'已取消');
    await btn.click();
    await change({tun:{active:true,phase:'on',admin:true,device:'Orbit5-ca54b891'},applied:{dns:'alidns',ipv6:true}});
    await reply(2);
    assert.equal(await btn.innerText(),'关闭 TUN');
    assert.equal(await info.innerText(),'本次已开启');
    assert(await q('.t4-success').isVisible());
    assert((await q('#tun4Ip').innerText()).includes('IPv6'));
    await popup.screenshot({path:path.join(out,'active.png')});
    await change({lease:'external',uncertain:true,tun:{active:true,phase:'attention',admin:true,detail:'状态待核实'}});
    assert(await q('.t4-success').isHidden());
    assert.equal(await btn.innerText(),'关闭 TUN');
    assert.equal(await q('#tun4Reason').textContent(),'状态待核实');
    await btn.click();
    assert.equal((await calls()).at(-1).enable,false);
    await change({epoch:5});assert(await popup.isHidden());await reply(3);
    assert.deepEqual(await page.evaluate(()=>t4.recorded),['已取消','完成']);
    await ctl.click();
    await page.evaluate(()=>{t4.client.visible=false;t4.panel.sync()});
    assert(await popup.isHidden());
    await page.evaluate(()=>t4.panel.submit());
    assert.equal((await calls()).length,3);
    await page.close();assert.deepEqual(issues,[]);
    console.log('PASS TUN panel with 40 layouts, native/test/parallel gates, consent, lease, DNS, stale epoch, exit and zero outside requests');
    await verifyClient(browser);
    console.log('PASS TUN in full UI with 11 toolbar widths, proxy guard, focus, keyboard, hide and message format');
    await verifyAssisted(browser);
    console.log('PASS guided TUN with six viewport sizes, manual admin handoff, local inspection, Wi-Fi Direct, DNS, pending settings and restore');
    await verifyTrials(browser);
    console.log('PASS dual-stack trial with native confirmation, 12 preconditions, 25 themed report layouts, cleanup, stale results and ordinary VNIC control');
    await verifyRetainedTrials(browser);
    console.log('PASS retained trial with owned lease, broker consent, cancellation, conflict, 10 responsive layouts and permission-independent teardown');
  }finally{await browser.close()}
}
verify().catch(e=>{console.error(e.stack||e);process.exitCode=1})
