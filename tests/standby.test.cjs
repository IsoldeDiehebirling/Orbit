'use strict';
// No real provider or controller. Every request stops at scenario's in-page recorder.
const {strict:assert}=require('node:assert');
const path=require('node:path'),fs=require('node:fs');
const {start,setup,root,enterProfessional}=require('./scenario.cjs');
const standby={enabled:false,reason:'ready',phase:'off',detail:'',checkedAt:0,choices:[]};
async function run(browser,theme,width,height,full=false){
  const {page,id,click,key,done}=await setup(browser,{theme,width,height,manual:true,globe:false,motion:full?'full':'reduce',seed:1});
  const queue=()=>page.evaluate(()=>sim.queue.filter(m=>m.type==='standby'));
  const patch=fields=>page.evaluate(fields=>{Object.assign(sim.state,fields);sim.update()},fields);
  const update=x=>patch({standby:{...standby,...x}});
  const send=(request,nodes=[],extra={})=>page.evaluate(({request,nodes,extra})=>{
    sim.send({...request,type:'standbyNodes',nodes,error:'',...extra});
  },{request,nodes,extra});
  // Advance only the one timeout installed by this click, leaving app timers untouched.
  const expire=(selector,ms)=>page.evaluate(({selector,ms})=>{
    const schedule=window.setTimeout;
    let callback;
    try{
      window.setTimeout=(fn,delay,...args)=>{
        if(delay===ms){callback=fn;return 0}
        return schedule(fn,delay,...args);
      };
      document.querySelector(selector).click();
    }finally{window.setTimeout=schedule}
    if(!callback)throw Error('Expected standby timeout was not scheduled');
    callback();
  },{selector,ms});
  const shot=async tag=>{
    if(!process.argv.includes('--shots'))return;
    const dest=path.join(root,'build','qa51-continuity','standby-ui');
    fs.mkdirSync(dest,{recursive:true});
    await page.screenshot({path:path.join(dest,theme+'-'+width+'-'+tag+'.png'),animations:'disabled'});
  };
  const fits=async()=>assert.deepEqual(await page.evaluate(()=>{
    const controls=['#standby4','#proxyWatch4','#openVault4','#standbyDialog','#standbyDialog .sb-head',
      '#standbyDialog .sb-foot','.sb-line','.sb-slot','.sb-fields','.sb-pick','#sbNodes','.sb-body','.sb-action','.sb-modes','.sb-mode'];
    const clipped=Array.from(document.querySelectorAll(controls.join(','))).filter(n=>{
      if(n.hidden||!n.clientHeight)return false;
      const r=n.getBoundingClientRect();
      return r.left<-.5||r.right>innerWidth+.5||n.scrollWidth>n.clientWidth+1||
        !n.closest('.sb-body')&&(r.top<-.5||r.bottom>innerHeight+.5);
    }).map(n=>[n.id||n.className,n.scrollWidth,n.clientWidth]);
    const buttons=['standby4','proxyWatch4','openVault4'].map(s=>document.getElementById(s)).filter(b=>b?.offsetHeight);
    if(buttons.some((b,i)=>i&&buttons[i-1].getBoundingClientRect().bottom>b.getBoundingClientRect().top+.5))clipped.push('sidebar');
    return clipped;
  }),[]);
  const cold=()=>({profileId:'synth',selected:'[高级] 美国 03',lease:'owned',proxyWatch:'ready',applied:{dns:'alidns'},
    standby,engine:'native',mode:'global',pending:false,busy:false,automatic:false,uncertain:false,tun:{active:false,trialBusy:false},lanShare:{enabled:false}});
  const rows=Array.from({length:67},(_,i)=>({name:'日本 '+String(i).padStart(2,'0'),protocol:'vless',code:'JP',udp:true,available:true}));
  rows[0].name='[高级] 美国 03';rows[1].available=false;rows[1].reason='当前内核不支持此协议';
  rows[2]={name:'美国 03 · WebSocket',code:'US',protocol:'vless',udp:true,available:true};
  rows[3].name='bad://account?token=hidden';
  rows[4].name='首'.repeat(150)+' · 测试';rows[5].name='<em>标签</em>';
  rows[6].name='abc\u202edef';rows[7].name='首'.repeat(161);
  rows[8].name='状态未知';rows[8].protocol=null;delete rows[8].available;
  rows[9]={name:'Sydney',protocol:'trojan',code:'AU',udp:false,available:true};
  const b=[{name:'美国 03 · Vision',code:'US',protocol:'vless',udp:true,available:true}];
  const list=async(input,override)=>{
    const command=(await queue()).at(-1);
    assert.equal(command.action,'list');
    await send(command,input,override);
    return command;
  };
  try{
    // The current desktop appearance is independent of the legacy palette.
    const dark=theme==='midnight'||theme==='space';
    if(dark){
      await click('overview');await page.locator('#o5prism .pm-theme').click();
      await enterProfessional(page);
    }
    assert.equal(await page.locator('body').getAttribute('data-prism-theme'),dark?'dark':'light');
    await click('profilesNav');assert.equal(await id('standby4').isVisible(),false);
    await page.evaluate(()=>{
      sim.card.name='主力线路';sim.state.profiles=[sim.card,{...sim.card,id:'extra',revision:8,name:'备用配置',selected:'美国 03 · Vision'}];
    });
    await patch(cold());
    await fits();await shot('library');
    await click('standby4');
    assert.deepEqual(await queue(),[]);
    assert.equal(await id('sbOnce').getAttribute('aria-pressed'),'true');
    assert.equal(await id('sbContinuous').getAttribute('aria-pressed'),'false');
    assert.ok(await id('sbArm').isDisabled()&&await id('sbSlot1').isDisabled());
    await fits();await shot('first');
    await click('sbSlot0');
    if(full){
      const initial=(await queue()).at(-1);
      assert.deepEqual(Object.keys(initial).sort(),['action','epoch','id','requestId','revision','type']);
      assert.equal(initial.id,'synth');assert.equal(initial.epoch,2);assert.equal(initial.revision,1);
      for(const invalid of [{id:'extra'},{epoch:1},{revision:2},{requestId:initial.requestId+1}]){
        await send(initial,b,invalid);
        assert.equal(await id('sbNodes').getAttribute('aria-busy'),'true');
      }
      await send(initial,[],{error:'暂时无法读取节点'});
      await expire('#sbNodes button',10000);
      const expired=(await queue()).at(-1);
      await send(expired,b);
      assert.match(await id('sbNodes').innerText(),/超时/);
      await page.locator('#sbNodes button').click();
      assert.ok((await queue()).at(-1).requestId>initial.requestId);
      await send(initial,b);
      assert.equal(await id('sbNodes').getAttribute('aria-busy'),'true');
    }
    await list(rows);
    const choices=page.locator('#sbNodes .sb-pick');
    assert.equal(await choices.count(),32);
    assert.ok(await choices.nth(0).isDisabled()&&await choices.nth(1).isDisabled());
    assert.match(await choices.nth(1).innerText(),/不支持此协议/);
    assert.ok(await choices.filter({hasText:'状态未知'}).isDisabled());
    assert.equal(await page.locator('#sbNodes em').count(),0);
    assert.doesNotMatch(await id('sbNodes').innerText(),/token=|\u202e|首{161}/);
    await fits();await shot('choose');
    if(full){
      await page.locator('.sb-foot button').last().click();
      assert.match(await choices.first().innerText(),/日本/);
      await key('PageUp');
      assert.match(await choices.first().innerText(),/主用线路/);
      await id('sbFilter').fill('没有匹配点');
      assert.equal(await choices.count(),0);await key('Escape');
      assert.ok(await id('sbFilter').isVisible());
      assert.equal(await choices.count(),32);
      await id('sbFilter').fill('澳大利亚 trojan');
      assert.equal(await choices.count(),1);assert.match(await choices.first().innerText(),/Sydney/);
      await id('sbFilter').fill('ＷＥＢ ＳＯＣＫＥＴ');
      assert.equal(await choices.count(),1);await key('ArrowDown');await key('Enter');
    }else await choices.nth(2).click();
    assert.match(await id('sbSlot0').innerText(),/WebSocket/);
    assert.ok(await id('sbArm').isEnabled());
    assert.ok(await id('sbSlot1').isEnabled());
    await click('sbSlot1');const old=await list(rows);
    assert.ok(await choices.nth(2).isDisabled());
    await id('sbProfiles').selectOption('extra');
    await send(old,rows);
    assert.equal(await id('sbNodes').getAttribute('aria-busy'),'true');
    const second=await list(b);
    assert.equal(second.id,'extra');assert.equal(second.revision,8);
    await choices.first().click();
    assert.match(await id('standbyDialog').innerText(),/其他配置/);
    await click('sbSwap');
    assert.match(await id('sbSlot0').innerText(),/Vision/);
    await click('sbSwap');
    await fits();await shot('ready');
    await click('sbArm');
    const arm=(await queue()).at(-1);
    assert.deepEqual(arm,{type:'standby',action:'arm',epoch:2,firstProfile:'synth',firstNode:rows[2].name,firstRevision:1,
      secondProfile:'extra',secondNode:b[0].name,secondRevision:8});
    assert.ok(await id('sbArm').isDisabled());
    assert.match(await id('standby4').innerText(),/未开启/);
    const armed={enabled:true,phase:'armed',choices:[{profileId:'synth',node:rows[2].name},{profileId:'extra',node:b[0].name}],checkedAt:Date.now(),detail:'主线正常，备用线路已就绪。'};
    if(full){
      await update({detail:'已取消'});
      assert.ok(await id('sbArm').isEnabled());
      await expire('#sbArm',30000);
      assert.match(await id('standbyDialog').innerText(),/尚未收到/);
      assert.ok(await id('sbArm').isEnabled());
      await page.locator('.sb-clear').last().click();
      await click('sbArm');
      assert.deepEqual((await queue()).at(-1),{...arm,secondProfile:'',secondNode:'',secondRevision:0});
    }
    await update(armed);
    assert.match(await id('standby4').innerText(),/已开启/);
    await fits();await shot('armed');
    await update({...armed,phase:'error',detail:'备用线路未通过验证，已保留原线路。'});
    await fits();
    assert.ok(await id('sbStop').isEnabled()&&await id('sbTry').isEnabled());
    await click('sbTry');assert.deepEqual((await queue()).at(-1),{type:'standby',action:'try',epoch:2});
    assert.ok(await id('sbStop').isEnabled());
    await patch({busy:true,standby:{...armed,reason:'busy',phase:'checking'}});
    assert.ok(await id('sbStop').isEnabled()&&await id('sbTry').isDisabled());
    await click('sbStop');assert.deepEqual((await queue()).at(-1),{type:'standby',action:'stop',epoch:2});
    await patch({busy:false,standby});
    assert.ok(await id('sbArm').isDisabled());
    const before=(await queue()).length;
    await click('sbContinuous');
    assert.equal(await id('sbContinuous').getAttribute('aria-pressed'),'true');
    assert.equal(await page.evaluate(()=>document.activeElement.id),'sbContinuous');
    assert.match(await id('standbyDialog').innerText(),/冷却 2 分钟/);
    assert.equal((await queue()).length,before);
    await click('sbSlot0');await list(rows);await choices.nth(2).click();
    await click('sbSlot1');await list(rows);await id('sbProfiles').selectOption('extra');
    await list(b);await choices.first().click();
    assert.equal(await id('sbContinuous').getAttribute('aria-pressed'),'true');
    await fits();await shot('guard-ready');
    await click('sbArm');
    assert.deepEqual((await queue()).at(-1),{...arm,continuous:true});
    assert.ok(await id('sbContinuous').isDisabled()&&await id('sbOnce').isDisabled());
    await update({...armed,continuous:true,transfers:0,cooling:false});
    assert.match(await id('standby4').innerText(),/守护中/);
    assert.equal(await id('sbContinuous').count(),0);
    const guard={...standby,...armed,phase:'cooldown',continuous:true,transfers:1,cooling:true,remainingMs:83000,
      detail:'已切换到验证通过的备用线路。冷却 2 分钟后继续守护。',
      choices:[{profileId:'extra',node:b[0].name},{profileId:'synth',node:rows[0].name}]};
    await patch({epoch:3,selected:rows[2].name,standby:guard});
    assert.ok(await id('sbStop').isEnabled()&&await id('sbTry').isDisabled());
    assert.match(await id('sbTry').innerText(),/冷却 1:[0-5]\d/);
    assert.match(await id('standby4').innerText(),/冷却中/);
    assert.match(await id('standbyDialog').innerText(),/本次已切换 1 次/);
    assert.doesNotMatch(await id('standbyDialog').innerText(),/请重新选择|线路或配置发生变化|切换一次后自动停止/);
    assert.deepEqual(await page.locator('#standbyDialog .sb-node').allTextContents(),[rows[2].name,b[0].name,rows[0].name]);
    await fits();await shot('guard-cooldown');
    await update({...guard,phase:'paused',remainingMs:0});
    assert.ok(await id('sbStop').isEnabled()&&await id('sbTry').isDisabled());
    assert.match(await id('sbTry').innerText(),/等待就绪/);
    await update({...guard,phase:'armed',cooling:false,detail:'冷却结束，等待新的故障记录。'});
    assert.ok(await id('sbTry').isEnabled());
    await update(guard);
    await click('sbStop');assert.deepEqual((await queue()).at(-1),{type:'standby',action:'stop',epoch:3});
    await patch({...cold(),epoch:4});
    assert.equal(await id('sbOnce').getAttribute('aria-pressed'),'true');
    assert.ok(await id('sbArm').isDisabled());
    // The existing panel must not treat smart standby in rule mode as an
    // invalid classic plan, or provide another way to authorise a probe.
    const smart={...armed,choices:armed.choices.slice(0,1),smart:true,reason:'mode',smartReason:'ready'};
    const beforeSmart=(await queue()).length;
    await patch({mode:'rule',standby:smart});
    assert.match(await id('standbyDialog').innerText(),/智能守护/);
    assert.doesNotMatch(await id('standbyDialog').innerText(),/请切到全局|持续守护|主线或配置/);
    assert.equal(await page.locator('#sbArm,#sbSlot0,#sbTry,#sbContinuous').count(),0);
    assert.ok(await id('sbStop').isEnabled());
    await fits();
    await patch({mode:'rule',standby:{...smart,continuous:true,transfers:1,cooling:true,phase:'cooldown'}});
    assert.match(await id('standbyDialog').innerText(),/智能守护 · 持续/);
    assert.match(await id('standbyDialog').innerText(),/最多切换 3 次/);
    assert.equal(await page.locator('#sbArm,#sbSlot0,#sbTry,#sbContinuous').count(),0);
    await fits();
    await patch({mode:'rule',busy:true,selected:rows[2].name,standby:{...smart,phase:'verifying',smartReason:'busy',detail:'复核中'}});
    assert.equal(await id('sbStop').innerText(),'停止复核');
    assert.match(await id('standbyDialog').innerText(),/保留新线路/);
    assert.equal(await page.locator('#standbyDialog .sb-node').count(),1);
    assert.equal((await queue()).length,beforeSmart);
    await fits();
    await click('sbStop');
    assert.deepEqual((await queue()).at(-1),{type:'standby',action:'stop',epoch:4});
    await patch({...cold(),epoch:4});
    assert.ok(await id('sbArm').isDisabled());
    // Recovery has a separate grant. Rule mode and system DNS must permit
    // the local list, without unlocking classic or smart standby implicitly.
    const recovery={...standby,recoveryReason:'ready',smartReason:'ready',reason:'mode',recoverySlot:0,recoveryMask:-1};
    const sample=()=>patch({...cold(),mode:'rule',applied:{dns:'system'},standby:recovery});
    await sample();
    assert.match(await id('sbTitle').innerText(),/自动恢复/);
    assert.equal(await id('sbContinuous').count(),0);
    assert.ok(await id('sbSlot0').isEnabled()&&await id('sbArm').isDisabled());
    await click('sbSlot0');await list(rows);await choices.nth(2).click();
    await click('sbSlot1');await list(rows);await id('sbProfiles').selectOption('extra');
    await list(b);await choices.first().click();
    await fits();await shot('recovery-review');
    await click('sbArm');
    assert.deepEqual((await queue()).at(-1),{...arm,epoch:4,recovery:true});
    assert.ok(await id('sbArm').isDisabled());
    const active={...recovery,...armed,continuous:true,recovery:true,phase:'verifying',recoverySlot:2,recoveryMask:5,
      detail:'正在复核备用线路。'};
    await update(active);
    assert.ok(await id('sbTry').isDisabled()&&await id('sbStop').isEnabled());
    assert.deepEqual(await page.locator('.sb-site').evaluateAll(items=>items.map(n=>n.getAttribute('aria-label'))),
      ['Google 通过','Cloudflare 未通过','GitHub 通过']);
    assert.match(await page.locator('.sb-line[data-active]').innerText(),/Vision/);
    assert.doesNotMatch(await id('standbyDialog').innerText(),/保留新线路|双站|切到全局/);
    await fits();
    await update({...active,phase:'armed',recoveryMask:7,detail:'复核通过，已切换到备用线路。'});
    assert.equal(await page.locator('.sb-site[data-ok=true]').count(),3);
    assert.match(await page.locator('.sb-active').innerText(),/使用中/);
    await fits();await shot('recovery-result');
    await click('sbTry');
    assert.deepEqual((await queue()).at(-1),{type:'standby',action:'try',epoch:4});
    await update({...active,phase:'armed',retryMs:87000,recoverySlot:0,recoveryMask:0});
    assert.match(await id('sbTry').innerText(),/等待 1:/);
    assert.ok(await id('sbTry').isDisabled()&&await id('sbStop').isEnabled());
    assert.equal(await page.locator('.sb-line[data-active]').count(),0);
    assert.equal(await page.locator('.sb-site[data-ok=false]').count(),3);
    await update({...active,phase:'armed',recoveryMask:-1});
    assert.ok(await id('sbTry').isEnabled());
    assert.equal(await page.locator('.sb-site').count(),0);
    await click('sbStop');
    assert.deepEqual((await queue()).at(-1),{type:'standby',action:'stop',epoch:4});
    await sample();
    const after=(await queue()).length;
    for(const delta of [{lease:'external'},{mode:'direct'},{automatic:true},{standby:{...recovery,recoveryReason:'protected'}},
      {standby:{...recovery,recoveryReason:'unknown'}},{tun:{active:true}},{pending:true}]){
      await patch({...cold(),standby:recovery,mode:'rule',applied:{dns:'system'},...delta});
      assert.ok(await id('sbSlot0').isDisabled()&&await id('sbArm').isDisabled());
    }
    assert.equal((await queue()).length,after);
    await patch({...cold(),standby:{...recovery,reason:'ready'}});
    assert.equal(await id('sbRecovery').getAttribute('aria-pressed'),'true');
    await click('sbOnce');assert.equal(await id('sbOnce').getAttribute('aria-pressed'),'true');
    await click('sbContinuous');assert.equal(await id('sbContinuous').getAttribute('aria-pressed'),'true');
    await click('sbRecovery');assert.equal(await id('sbRecovery').getAttribute('aria-pressed'),'true');
    await fits();
    await patch({...cold(),epoch:4});
    if(full){
      await click('sbContinuous');
      await click('sbSlot0');await list(rows);await choices.nth(2).click();
      await click('sbSlot1');const stale=(await queue()).at(-1);
      await page.evaluate(()=>{sim.state.profiles[1].revision++;sim.update()});
      await send(stale,b);
      assert.equal(await id('sbNodes').count(),0);
      assert.ok(await id('sbArm').isDisabled());
      assert.equal(await id('sbOnce').getAttribute('aria-pressed'),'true');
      await click('sbSlot0');await list(rows);await key('Escape');
      assert.equal(await id('sbNodes').count(),0);
      await click('sbSlot0');await list(rows);await patch({private:true});
      assert.doesNotMatch(await id('standbyDialog').innerText(),/主力线路|Vision|美国|WebSocket/);
      assert.equal(await id('sbNodes').count(),0);
      await patch({private:false});
      for(const invalid of [{automatic:true},{mode:'direct'},{pending:true},{uncertain:true},{busy:true},
        {tun:{active:true}},{lanShare:{enabled:true}},{lease:'external'},{applied:{dns:'system'}}]){
        await patch({...cold(),...invalid});
        assert.ok(await id('sbSlot0').isDisabled());
        if(invalid.applied?.dns==='system')assert.match(await id('standbyDialog').innerText(),/智能连接 → 自动切换/);
      }
      await patch({...cold(),lease:'off',applied:{dns:'cloudflare'}});
      await click('sbSlot0');await list(rows);await choices.nth(2).click();
      await patch({selected:'日本 09'});
      assert.ok(await id('sbArm').isDisabled());
      await update({...armed,phase:'paused',reason:'tun',detail:'切换条件暂不满足。'});
      assert.ok(await id('sbStop').isEnabled()&&await id('sbTry').isDisabled());
      assert.match(await id('standbyDialog').innerText(),/请先关闭 TUN/);
      await update({...armed,phase:'error',detail:'备用线路未通过验证，已保留原线路。'});
      await expire('#sbStop',30000);
      assert.match(await id('standbyDialog').innerText(),/尚未收到/);
      await update(armed);
      assert.doesNotMatch(await id('standbyDialog').innerText(),/尚未收到/);
      await patch({epoch:5,profileId:'extra',selected:b[0].name,standby:{...standby,phase:'switched',detail:'已切换到备用线路。'}});
      assert.match(await id('standbyDialog').innerText(),/已切换到备用/);
      await click('sbSlot0');const last=(await queue()).at(-1);
      await page.evaluate(()=>sim.window(true));
      await send(last,b);
      assert.equal(await id('standbyDialog').count(),0);
      await page.evaluate(()=>sim.window(false));
      await patch({testing:true});assert.ok(!(await id('standby4').isVisible()));
    }else{
      await key('Escape');
      assert.equal(await id('standbyDialog').count(),0);
    }
    await done();console.log('PASS standby',theme,width,height);
  }catch(e){if(!page.isClosed()){await shot('failure');await page.close()}throw e}
}
(async()=>{
  const browser=await start();
  try{
    for(const args of [['midnight',1272,836,true],['glacier',922,560],['tactical',768,470],['space',1120,700],['aurora',1440,900]])await run(browser,...args);
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
