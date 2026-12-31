'use strict';
// All profile names and routes below are local fixtures. prism-host intercepts
// every WebView request and records the messages without a native controller.
const {launch,open,assert,fs,path,qa}=require('./prism-host.cjs');
const shots=path.join(qa,'..','ui769','shots');
const pause=p=>p.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(()=>resolve(true)))));
const update=async(p,delta)=>{
  await p.evaluate(delta=>{Object.assign(qa.s,delta);qa.update()},delta);await pause(p);
};
const commands=p=>p.evaluate(()=>qa.calls.filter(m=>m.type==='standby'));
const active=p=>p.evaluate(()=>document.activeElement.id);
const trigger='.pl75-smart',panel='#standbyDialog[open]',option='#sbRemember',tag='.pl75-status';
const off={enabled:false,smart:false,phase:'off',reason:'mode',recoveryReason:'ready',smartReason:'ready',choices:[],
  remembered:false,rememberActive:false,rememberAvailable:true,rememberDetail:'',recoveryMask:-1,recoverySlot:0,
  recoveryActiveSlot:0,recoveryCandidateSlot:0};
const choices=[{profileId:'qa0',node:'新加坡 01'},{profileId:'qa1',node:'东京 05'}];
const grant={...off,enabled:true,recovery:true,continuous:true,phase:'armed',choices,remembered:true,rememberActive:true,rememberAvailable:false};
async function layout(p,name){
  const issues=await p.evaluate(()=>{
    const selector='dialog[open]#standbyDialog, .sb-head, .sb-foot, .sb-body, .sb-action, .sb-line, .sb-remember, .sb-saved, .sb-site, .sb-sites, .pl75-smart, .pl75-page, .pl75-current, .pl75-status';
    return [...document.querySelectorAll(selector)].filter(el=>{
      if(!el.clientWidth||!el.clientHeight)return false;
      const bounds=el.getBoundingClientRect();
      return el.scrollWidth>el.clientWidth+1||bounds.left<-.5||bounds.right>innerWidth+.5||
        el.matches('dialog,.sb-head,.sb-foot,.sb-action')&&(bounds.top<-.5||bounds.bottom>innerHeight+.5);
    }).map(el=>[el.id||el.className,el.clientWidth,el.scrollWidth]);
  });
  assert.deepEqual(issues,[],name);
  if(process.argv.includes('--shots')){
    fs.mkdirSync(shots,{recursive:true});
    await p.screenshot({path:path.join(shots,name+'.png'),animations:'disabled'});
  }
}
async function pick(p,i){
  await p.click('#sbSlot'+i);
  if(i)await p.selectOption('#sbProfiles','qa1');
  const request=(await commands(p)).at(-1);
  assert.equal(request.action,'list');
  assert.equal(request.id,choices[i].profileId);
  await p.evaluate(({request,node})=>qa.send({...request,type:'standbyNodes',error:'',
    nodes:[{name:node,code:'JP',protocol:'vless',available:true}]}),{request,node:choices[i].node});
  await p.fill('#sbFilter',choices[i].node);await p.keyboard.press('Enter');
  assert.equal(await active(p),'sbSlot'+i);
}
async function contract(p){
  const key=key=>p.keyboard.press(key),switchState=()=>p.getAttribute(option,'aria-checked');
  await p.locator('.pl75-choice[aria-pressed=true]').focus();
  await key('ArrowRight');assert.equal(await p.getAttribute('.pl75-page','data-preview'),'global');
  await key('Home');assert.equal(await p.getAttribute('.pl75-page','data-preview'),'rule');
  assert.equal(await p.evaluate(()=>qa.s.mode),'rule');
  await p.locator(trigger).focus();await key('Enter');
  await p.locator(panel).waitFor();
  assert.equal(await switchState(),'false');
  assert.ok(await p.isVisible('[role=switch]'+option));
  assert.match(await p.innerText(option),/重启或换网后.*星轨接管.*配置一致/);
  await p.focus(option);await key('Space');
  assert.equal(await switchState(),'true');assert.equal(await active(p),'sbRemember');
  assert.deepEqual(await commands(p),[],'the switch is only a draft');
  await key('Escape');await p.locator(trigger+':focus').waitFor();await key('Enter');
  assert.equal(await switchState(),'false','closing the sheet drops an unconfirmed opt-in');
  await p.focus('#sbExplain');await key('Enter');
  assert.match(await p.innerText('.sb-explain'),/长时间无响应.*Google.*两次.*撤回/);
  await key('Enter');
  await pick(p,0);
  await p.click('#sbArm');
  assert.deepEqual((await commands(p)).at(-1),{type:'standby',action:'arm',epoch:1,
    firstProfile:'qa0',firstNode:choices[0].node,firstRevision:113,secondProfile:'',secondNode:'',secondRevision:0,recovery:true});
  assert.equal(await p.innerText(tag),'未开启');
  await update(p,{standby:{...off,detail:'未开启备用线路。'}});
  await pick(p,1);
  await p.click('#sbSwap');await p.click('#sbSwap');
  await p.click(option);
  await update(p,{networkRecovery:{generation:2}});
  assert.equal(await switchState(),'false');assert.ok(await p.isDisabled('#sbArm'));
  await update(p,{lease:'off',standby:{...off,rememberAvailable:false,rememberDetail:'星轨接管后才能保存。'}});
  assert.ok(await p.isDisabled(option));assert.ok(await p.isEnabled('#sbSlot0'));
  await update(p,{lease:'owned',standby:off});
  await pick(p,0);await pick(p,1);await p.click(option);
  await layout(p,'opt-in');
  await p.click('#sbArm');
  assert.deepEqual((await commands(p)).at(-1),{type:'standby',action:'arm',epoch:1,recovery:true,remember:true,
    firstProfile:'qa0',firstNode:choices[0].node,firstRevision:113,secondProfile:'qa1',secondNode:choices[1].node,secondRevision:114});
  assert.equal(await p.innerText(tag),'未开启','no success before host confirmation');
  await update(p,{standby:grant});
  assert.equal(await p.innerText(tag),'已开启');
  assert.match(await p.innerText(trigger),/2 条备线.*下次自动开启/);
  assert.equal(await p.locator(option).count(),0);
  await p.click('#sbTry');await p.click('#sbStop');
  assert.deepEqual((await commands(p)).slice(-2),[{type:'standby',action:'try',epoch:1},{type:'standby',action:'forget',epoch:1}]);
  await update(p,{standby:{...off,rememberDetail:'已忘记备用线路。'}});
  assert.equal(await switchState(),'false');
  assert.match(await p.innerText(panel),/已忘记备用线路/);
  assert.ok(await p.isDisabled('#sbArm'));
  const held={...off,remembered:true,rememberAvailable:false,rememberDetail:'正在等待星轨接管并核对当前配置。'};
  await update(p,{running:false,lease:'off',standby:held});
  assert.ok(await p.isVisible('#sbForget'));
  assert.equal(await p.locator('#sbArm,#sbSlot0,#sbTry,#sbRemember').count(),0);
  assert.match(await p.innerText(panel),/等待星轨接管/);
  await layout(p,'waiting');
  await p.click('#sbForget');assert.ok(await p.isDisabled('#sbForget'));
  assert.deepEqual((await commands(p)).at(-1),{type:'standby',action:'forget',epoch:1});
  await update(p,{standby:{...held,rememberDetail:'未能删除，请稍后再试。'}});
  assert.match(await p.innerText(panel),/未能删除/);assert.ok(await p.isEnabled('#sbForget'));
  await update(p,{standby:{...held,rememberDetail:'test://demo?token=secret'}});
  assert.doesNotMatch(await p.innerText(panel),/token|test:|secret/);
  await update(p,{running:true,lease:'owned',standby:off});
  await key('Escape');await p.locator(trigger+':focus').waitFor();
  console.log('PASS local opt-in, cancellation, keyboard, generation changes, native contract, saved and pending revocation');
}
async function states(p,label){
  const seen=await commands(p),now=await p.evaluate(()=>Date.now());
  const s={...grant,checkedAt:now-500,recoveryMask:7,recoverySlot:2,recoveryActiveSlot:2,transfers:1};
  const change=(fields,busy=false)=>update(p,{standby:{...s,...fields},busy,operation:busy?'standby':''});
  await change({phase:'checking'});
  assert.equal(await p.innerText(tag),'检查中');
  await change({phase:'switching'},true);
  assert.equal(await p.innerText(tag),'尝试中');
  await p.click(trigger);
  await change({phase:'verifying',recoveryActiveSlot:1,recoveryCandidateSlot:2},true);
  assert.equal(await p.innerText(tag),'复核中');
  assert.match(await p.innerText('.sb-active'),/复核中/);
  assert.equal(await p.locator('.sb-site').count(),0,'trial cannot inherit the previously verified result');
  assert.ok(await p.isEnabled('#sbStop')&&await p.isDisabled('#sbTry'));
  assert.doesNotMatch(await p.innerText(panel),/使用中|已恢复/);
  await layout(p,label+'-trial');
  await update(p,{private:true});
  if(await p.isVisible(panel)){
    assert.doesNotMatch(await p.innerText(panel),/东京 05|新加坡 01|家庭线路/);
    assert.equal(await p.locator('.sb-site').count(),0);
  }
  await update(p,{private:false});
  if(!(await p.isVisible(panel)))await p.click(trigger);
  await change({phase:'verifying',recoverySlot:0,recoveryActiveSlot:2,recoveryCandidateSlot:0,recoveryMask:-1},true);
  assert.match(await p.innerText('.sb-main'),/复核中/);
  assert.match(await p.innerText(trigger),/试用原线路/);
  await change({phase:'error',recoveryMask:0,retryMs:85000,detail:'复核失败，已撤回切换。'});
  assert.equal(await p.innerText(tag),'未能恢复');
  assert.match(await p.innerText('#sbTry'),/等待 1:/);
  assert.doesNotMatch(await p.innerText(panel),/使用中/);
  await change({phase:'armed',recoveryMask:5,retryMs:30000,detail:'部分网站暂时打不开，暂不切换。'});
  assert.equal(await p.innerText(tag),'部分不通');
  assert.equal(await p.locator('.sb-site[data-ok=false]').count(),1);
  await layout(p,label+'-partial');
  await change({phase:'paused',recoveryMask:-1,rememberActive:false});
  assert.equal(await p.innerText(tag),'已暂停');
  assert.equal(await p.locator('.sb-active,.sb-site').count(),0);
  assert.ok(await p.isDisabled('#sbTry')&&await p.isEnabled('#sbStop'));
  await change({phase:'armed',checkedAt:now-601000});
  assert.equal(await p.innerText(tag),'备线待检查');
  assert.equal(await p.locator('.sb-site').count(),0);
  await change({phase:'armed',recoveryActiveSlot:1});
  assert.equal(await p.innerText(tag),'待核对');
  assert.equal(await p.locator('.sb-active,.sb-site').count(),0);
  await change({phase:'cooldown',cooling:true,remainingMs:114000,recoverySlot:0,recoveryActiveSlot:0});
  assert.equal(await p.innerText(tag),'已用原线路');
  assert.equal(await p.locator('.sb-active').count(),0);
  await change({...off,phase:'error',recoveryFailed:true,recovery:false,detail:'自动恢复已停止。'});
  assert.equal(await p.innerText(tag),'已停止');
  assert.equal(await p.locator('#sbStop').count(),0);
  assert.match(await p.innerText(panel),/自动恢复已停止/);
  await change({phase:'cooldown',cooling:true,remainingMs:115000,detail:'三个网站均复核通过，2 分钟后继续观察。'});
  assert.match(await p.innerText(tag),/备用 2 接替/);
  assert.match(await p.innerText('.sb-active'),/使用中/);
  assert.match(await p.innerText('#sbTry'),/冷却 1:/);
  await layout(p,label+'-cooldown');
  await p.keyboard.press('Escape');await p.locator(trigger+':focus').waitFor();
  await layout(p,label+'-plans');
  await p.keyboard.press('Escape');await p.locator('.c4-plan:focus').waitFor();
  assert.match(await p.getAttribute('.c4-plan','aria-label'),/备用 2 接替/);
  assert.deepEqual(await commands(p),seen,'reading status does not send checks or mode changes');
  console.log('PASS '+label+' check, candidate, rollback, partial, pause, cooldown, focus and plan entry');
}
(async()=>{
  const b=await launch();
  try{
    for(const [label,width,height,dark] of [['light',1190,800,false],['dark',1080,680,true],['compact',760,480,false]]){
      const p=await open(b,{width,height,dark,freeze:true,timeout:7000,mode:'rule',lease:'owned'});
      try{
        await update(p,{standby:off});
        await p.click('.c4-plan');
        if(label==='light')await contract(p);
        await states(p,label);assert.deepEqual(p.errors,[]);
      }finally{await p.close()}
    }
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
