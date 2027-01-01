'use strict';
// No native controller, external requests or real profiles. The synthetic
// bridge records every list read and arm request, including unexpected ones.
const {launch,open,assert,qa,path}=require('./prism-host.cjs');
const draft={enabled:false,smart:false,phase:'off',reason:'mode',smartReason:'ready',recoveryReason:'ready',
  recoveryActiveSlot:0,recoveryCandidateSlot:0,recoverySlot:0,recoveryMask:-1,warmEnabled:false,
  warmBusy:false,warmAt:0,warmMasks:[-1,-1],warmCross:[false,false],warmMs:[0,0],
  remembered:false,rememberActive:false,rememberAvailable:true,choices:[]};
const choices=[{profileId:'qa0',node:'西雅图 02'},{profileId:'qa1',node:'美国 03'}];
const panel='#standbyDialog';
const commands=p=>p.evaluate(()=>qa.calls.filter(m=>m.type==='standby'));
const patch=(p,fields)=>p.evaluate(fields=>{Object.assign(qa.s,fields);qa.update()},fields);
const shot=async(p,name)=>{
  const overflow=await p.evaluate(()=>[...document.querySelectorAll('#standbyDialog,.sb-body,.sb-line,.sb-foot,.sb-advice,.sb-pick,.sb-warm-info,.sb-supply')].filter(el=>{
    if(!el.offsetWidth||!el.offsetHeight)return false;
    const r=el.getBoundingClientRect();
    return el.scrollWidth>el.clientWidth+1||r.left<-.5||r.right>innerWidth+.5||
      el.matches('dialog,.sb-foot')&&(r.top<-.5||r.bottom>innerHeight+.5);
  }).map(el=>el.id||el.className));
  assert.deepEqual(overflow,[],name);
  if(process.argv.includes('--shots'))await p.locator(panel).screenshot({path:path.join(qa,'preflight-'+name+'.png'),animations:'disabled'});
};
const line=(name,code='US',available=true)=>({name,code,protocol:'vless',available});
async function respond(p,id,nodes){
  const req=(await commands(p)).at(-1);
  assert.equal(req.action,'list');assert.equal(req.id,id);
  await p.evaluate(({req,nodes})=>qa.send({...req,type:'standbyNodes',nodes,error:''}),{req,nodes});
}
async function picker(p,name){
  const selected=await p.evaluate(()=>qa.s.selected);
  const nodes=[line(selected),line('新加坡 05','SG'),line('不可用','US',false),line(choices[0].node)];
  await p.click('#sbSlot0');await respond(p,'qa0',[line(selected,'ZZ'),line('另一个','ZZ')]);
  assert.equal(await p.locator('.sb-recommend,#sbNearby').count(),0,'unknown region is not a match');
  await p.keyboard.press('Escape');
  await p.click('#sbSlot0');await respond(p,'qa0',nodes);
  assert.match(await p.innerText('.sb-advice'),/同订阅.*美国/);
  assert.deepEqual(await p.locator('.sb-pick .sb-node').allTextContents(),nodes.map(n=>n.name));
  assert.deepEqual(await p.locator('.sb-pick:has(.sb-recommend) .sb-node').allTextContents(),[choices[0].node]);
  await shot(p,name+'-picker');
  await p.click('#sbNearby');
  assert.equal(await p.getAttribute('#sbNearby','aria-pressed'),'true');
  assert.equal(await p.locator('.sb-pick').count(),1);
  await p.fill('#sbFilter','新加坡');assert.equal(await p.locator('.sb-pick').count(),0);
  await p.fill('#sbFilter','');await p.click('.sb-pick');
  await p.click('#sbSlot1');await respond(p,'qa0',nodes);
  assert.match(await p.innerText('.sb-advice'),/换个订阅/);
  assert.equal(await p.locator('.sb-recommend').count(),0);
  assert.deepEqual((await commands(p)).map(m=>m.id),['qa0','qa0','qa0']);
  await p.selectOption('#sbProfiles','qa1');
  await respond(p,'qa1',[line('日本 02','JP'),line(choices[1].node)]);
  assert.match(await p.innerText('.sb-advice'),/其他订阅.*美国/);
  await p.click('.sb-pick:has(.sb-recommend)');await p.click('#sbArm');
  const calls=await commands(p);
  assert.deepEqual(calls.map(m=>m.action),['list','list','list','list','arm']);
  assert.deepEqual(calls.at(-1),{type:'standby',action:'arm',epoch:1,recovery:true,
    firstProfile:'qa0',firstRevision:113,firstNode:choices[0].node,
    secondProfile:'qa1',secondRevision:114,secondNode:choices[1].node});
}
async function results(p,name){
  const before=await commands(p);
  const now=await p.evaluate(()=>Date.now());
  const active={...draft,enabled:true,recovery:true,phase:'armed',choices,rememberAvailable:false,
    warmEnabled:true,warmAt:now-500,warmMasks:[7,5],warmCross:[false,true],warmMs:[846,1127]};
  const state=(fields={},extra={})=>patch(p,{standby:{...active,...fields},...extra});
  const chips=()=>p.locator('.sb-warm').allTextContents();
  await p.evaluate(()=>{Object.assign(qa.profiles[1],{used:95,total:100})});
  await state();
  assert.deepEqual(await chips(),['三站通过','2/3 通过']);
  assert.match(await p.locator('.sb-warm').last().getAttribute('title'),/Google 通过.*Cloudflare 未通过.*GitHub 通过.*1127 ms/);
  assert.equal(await p.locator('.sb-active,.sb-site').count(),0,'preflight is not a confirmed restoration');
  assert.equal(await p.innerText('.sb-quota'),'流量剩 5%');
  await shot(p,name+'-ready');
  // Expire while the same snapshot remains on screen, without any heartbeat.
  await p.evaluate(()=>{qa.s.standby.warmAt=Date.now()-599700;qa.update()});
  await p.evaluate(()=>qa.tick(301));
  await p.locator('.sb-warm-info').filter({hasText:'已失效'}).waitFor();
  assert.deepEqual(await chips(),['未验证','未验证']);
  await state({warmMasks:[0,-1]});assert.deepEqual(await chips(),['0/3 通过','未验证']);
  await state({warmMasks:[8,null]});assert.deepEqual(await chips(),['未验证','未验证']);
  await state({warmBusy:true});assert.deepEqual(await chips(),['预检中','预检中']);
  for(const fields of [{warmAt:0},{warmAt:now+60000},{warmAt:now-600001},{warmCross:[true,false]}]){
    await state(fields);assert.deepEqual(await chips(),['未验证','未验证']);
  }
  await state({},{networkRecovery:{generation:2,updatedAt:now},readiness:{generation:1}});
  assert.deepEqual(await chips(),['未验证','未验证']);
  await state({},{networkRecovery:{generation:2,updatedAt:now-1000},readiness:{generation:2}});
  assert.deepEqual(await chips(),['三站通过','2/3 通过']);
  await state({recoveryActiveSlot:1,recoverySlot:1,checkedAt:now,recoveryMask:7});
  assert.equal(await p.innerText('.sb-active'),'使用中');assert.deepEqual(await chips(),['2/3 通过']);
  await state({choices:choices.slice(0,1),recoveryActiveSlot:1,recoverySlot:1,checkedAt:now,recoveryMask:7});
  assert.equal(await p.locator('.sb-warm-info').count(),0,'the only backup already in use is skipped');
  for(const fields of [{warmEnabled:false,remembered:true,rememberActive:true},{phase:'paused'},{phase:'switching'},
    {phase:'verifying'},{recoveryReason:'protected'},{recoveryActiveSlot:1}]){
    await state(fields);assert.deepEqual(await chips(),[]);
  }
  await state({},{lease:'off'});assert.deepEqual(await chips(),[]);
  await p.evaluate(()=>{qa.profiles[1].total=0});
  await state({},{lease:'owned'});assert.equal(await p.locator('.sb-quota').count(),0);
  await state({},{private:true});
  assert.equal(await p.locator('.sb-warm,.sb-quota,.sb-advice,.sb-node').count(),0);
  assert.deepEqual(await commands(p),before,'reading preflight does not request checks or change preferences');
}
(async()=>{
  const b=await launch();
  try{
    for(const [name,width,height,dark] of [['light',1160,760,false],['compact',760,480,true]]){
      const p=await open(b,{width,height,dark,mode:'rule',freeze:true,lease:'owned',timeout:8500});
      try{
        await p.evaluate(()=>Object.assign(qa.profiles[1],{remote:true}));
        await patch(p,{standby:draft});
        await p.click('.c4-plan');await p.click('.pl75-smart');
        await picker(p,name);await results(p,name);
        assert.deepEqual(p.errors,[]);
        console.log('PASS '+name+' preflight, freshness, guarded/privacy states, quota, region filter and bridge contract');
      }finally{await p.close()}
    }
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
