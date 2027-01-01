'use strict';
// Synthetic bridge only. No real subscriptions, system proxy or probe traffic.
const {launch,open,assert,path,fs,qa}=require('./prism-host.cjs');
const panel='#standbyDialog[open]',status='.pl75-status';
const held={enabled:false,recovery:false,phase:'off',reason:'mode',smartReason:'ready',recoveryReason:'ready',
  recoveryActiveSlot:0,recoveryCandidateSlot:0,recoverySlot:0,recoveryMask:-1,
  remembered:true,rememberActive:false,rememberAvailable:false,rememberPaused:true,rememberManualPause:false,
  rememberCanResume:false,rememberDetail:'系统代理已变化，守护已暂停。重新连接星轨后会核对已保存的备用线路。',
  warmEnabled:false,warmBusy:false,warmAt:0,warmIncomplete:false,warmMasks:[-1,-1],warmCross:[false,false],
  warmMs:[0,0],warmNextMs:0,choices:[]};
const paused={...held,rememberManualPause:true,rememberCanResume:true,
  rememberDetail:'已暂停守护，备用顺序已保留。恢复前不会检测或切换。'};
const armed={...held,enabled:true,recovery:true,phase:'armed',rememberActive:true,rememberPaused:false,
  rememberDetail:'已记住备用线路。',continuous:true,choices:[{profileId:'qa0',node:'西雅图 02'},{profileId:'qa1',node:'美国 03'}]};
const actions=p=>p.evaluate(()=>qa.calls.filter(x=>x.type==='standby'));
const command=action=>({type:'standby',action,epoch:1});
const update=(p,standby,more={})=>p.evaluate(delta=>{Object.assign(qa.s,delta);qa.update()},{standby,...more});
async function layout(p,name){
  const overflow=await p.evaluate(()=>[...document.querySelectorAll('#standbyDialog,.sb-body,.sb-head,.sb-saved,.sb-foot,.sb-action,.sb-line,.sb-sites,.sb-warm-info,.sb-caption,.sb-notice')].filter(el=>{
    if(!el.clientWidth||!el.clientHeight)return false;
    const r=el.getBoundingClientRect();
    return el.scrollWidth>el.clientWidth+1||r.left<-.5||r.right>innerWidth+.5||
      el.matches('dialog,.sb-foot,.sb-head,.sb-action')&&(r.top<-.5||r.bottom>innerHeight+.5);
  }).map(el=>[el.id||el.className,el.clientWidth,el.scrollWidth]));
  assert.deepEqual(overflow,[],name);
  if(process.argv.includes('--shots')){
    const dir=path.resolve(qa,'../cm-ui');
    fs.mkdirSync(dir,{recursive:true});
    await p.locator(panel).screenshot({path:path.join(dir,name+'.png'),animations:'disabled'});
  }
}
async function contract(p,label){
  await update(p,held,{lease:'off'});
  await p.click('.c4-plan');await p.click('.pl75-smart');
  assert.equal(await p.innerText(status),'已保存');
  assert.match(await p.innerText(panel),/系统代理已关闭.*不会触发换线.*概览.*连接/);
  assert.equal(await p.locator('#sbTry,#sbPause,#sbStop,#sbResume,.sb-node').count(),0);
  await layout(p,label+'-saved');
  const start=await p.evaluate(()=>qa.calls.length);
  await p.click('#sbHome');
  await p.locator('.pm-window[data-page=home]').waitFor();
  assert.deepEqual(await p.evaluate(n=>qa.calls.slice(n).filter(m=>m.type==='standby'||m.type==='client'&&
    ['takeover','stop','start','restore','recover','mode','pick'].includes(m.action)),start),[]);
  await p.click('.c4-plan');await p.click('.pl75-smart');
  await update(p,{...paused,rememberDetail:'unsafe://private?token=secret'},{lease:'external'});
  assert.doesNotMatch(await p.innerText(panel),/unsafe|private|secret/);
  assert.match(await p.innerText(panel),/其他代理/);
  assert.equal(await p.locator('#sbResume').count(),0);
  await update(p,armed,{lease:'owned'});
  assert.match(await p.innerText('.sb-warm-info'),/未启用定时预检/);
  assert.equal(await p.locator('#sbStop').count(),0);
  await p.click('#sbForget');assert.equal(await p.evaluate(()=>document.activeElement.id),'sbKeep');
  await p.keyboard.press('Escape');
  assert.equal(await p.evaluate(()=>document.activeElement.id),'sbForget');
  assert.deepEqual(await actions(p),[],'opening or cancelling a prompt is not consent');
  await p.click('#sbPause');
  assert.deepEqual(await actions(p),[command('pause')]);
  assert.ok(await p.isDisabled('#sbPause'));
  await update(p,paused);
  assert.equal(await p.innerText(status),'已暂停');
  await layout(p,label+'-paused');
  await update(p,{...paused,rememberCanResume:false});assert.ok(await p.isDisabled('#sbResume'));
  await update(p,paused,{busy:true});assert.ok(await p.isDisabled('#sbResume'));
  await update(p,paused,{busy:false});
  assert.equal(await p.getAttribute('#sbResume','aria-haspopup'),'dialog');
  await p.click('#sbResume');assert.deepEqual(await actions(p),[command('pause'),command('resume')]);
  assert.equal(await p.innerText(status),'已暂停','wait for native confirmation');
  await update(p,armed);assert.equal(await p.innerText(status),'已开启');
  const now=await p.evaluate(()=>Date.now());
  const ready={...armed,warmEnabled:true,warmMasks:[7,3],warmCross:[false,true],warmAt:now-125000,
    warmMs:[725,1395],checkedAt:now-63000,recoveryMask:7};
  await update(p,ready);
  assert.match(await p.innerText('.sb-warm-info'),/2 分钟前.*有效/);
  assert.match(await p.innerText('.sb-caption'),/最近检查.*1 分钟前/);
  await layout(p,label+'-armed');
  await update(p,{...ready,warmIncomplete:true,warmNextMs:20000});
  assert.match(await p.innerText('.sb-warm-info'),/未完成/);
  assert.doesNotMatch(await p.innerText('.sb-warm-info'),/分钟前|结果有效/);
  assert.deepEqual(await p.locator('.sb-warm').allTextContents(),['未验证','未验证']);
  await update(p,{...ready,warmAt:now-610000,checkedAt:now-610000});
  assert.match(await p.innerText('.sb-warm-info'),/已失效/);
  assert.equal(await p.locator('.sb-site,.sb-warm[data-result=pass]').count(),0);
  assert.doesNotMatch(await p.innerText('.sb-caption'),/分钟前/);
  await update(p,ready);
  await p.click('#sbTry');assert.deepEqual((await actions(p)).at(-1),command('try'));
  await update(p,{...ready,phase:'checking'},{busy:true,operation:'standby'});
  assert.ok(await p.isDisabled('#sbTry')&&await p.isEnabled('#sbPause'));
  assert.equal(await p.locator('.sb-site,.sb-warm').count(),0);
  await update(p,armed,{busy:false,operation:''});
  await p.click('#sbForget');await layout(p,label+'-confirm');
  await p.click('#sbConfirmForget');
  assert.deepEqual(await actions(p),['pause','resume','try','forget'].map(command));
  const preference={...held,orderOnly:true,rememberCanResume:true,rememberDetail:'仅保留备用顺序。设置已变化，重新核对并确认前不会检测或换线。'};
  await update(p,preference,{lease:'owned'});
  assert.equal(await p.innerText(status),'待核对');
  assert.equal(await p.innerText('#sbResume'),'重新核对');
  assert.match(await p.innerText(panel),/不会检测或换线/);
  assert.equal(await p.locator('#sbTry,#sbArm,#sbPause').count(),0);
  await layout(p,label+'-review-order');
  await p.click('#sbResume');
  assert.deepEqual((await actions(p)).at(-1),{...command('resume'),reviewOrder:true});
  assert.equal(await p.innerText(status),'待核对');
  await update(p,{...preference,phase:'error'});
  assert.match(await p.innerText(panel),/重新选择备用线路/);
  await update(p,preference,{lease:'external'});
  assert.equal(await p.locator('#sbResume').count(),0);
  await update(p,held,{lease:'off',private:true});
  assert.equal(await p.locator('#sbForget,#sbResume,#sbPause,.sb-warm,.sb-saved,.sb-node').count(),0);
  assert.deepEqual(p.errors,[]);
}
(async()=>{
  const b=await launch();
  try{
    for(const [name,width,height,dark] of [['light',1160,760,false],['compact',760,480,true]]){
      const p=await open(b,{width,height,dark,mode:'rule',freeze:true,lease:'owned',timeout:9500});
      try{await contract(p,name);console.log('PASS '+name+' saved, proxy-off navigation, pause/resume, explicit forget, evidence and privacy')}
      finally{await p.close()}
    }
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
