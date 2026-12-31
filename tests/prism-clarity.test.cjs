'use strict';
// Synthetic WebView only. All network requests are intercepted by prism-host.
// No live settings or profiles. Only the confirmed-switch test accepts a mock mode write.
const {launch,open,assert}=require('./prism-host.cjs');
const home='#o5prism .pm-window[data-page=home]',launcher='.c4-plan',seg='.pm-segments';
const pick=id=>'.pl75-choice[data-plan="'+id+'"]';
const apply='.pl75-apply',dialog='#clientDialog[open]',hints='#o5prism[data-c4-keys]';
const idle=p=>p.evaluate(()=>new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(()=>done(true)))));
const state=async(p,delta)=>{
  await p.evaluate(delta=>{Object.assign(qa.s,delta);qa.update()},delta);
  await idle(p);
};
const privacy=async(p,data)=>{
  await p.evaluate(data=>{qa.send({type:'privacy73',data:{messages:[],apps:[],...data}});qa.update()},data);
  await idle(p);
};
const writes=p=>p.evaluate(()=>qa.calls.filter(m=>
  m.type==='client'?!['state','nodes'].includes(m.action):
  !['window','ready'].includes(m.type)).map(m=>[m.type,m.action,m.mode]));
const saved=p=>p.evaluate(()=>!!JSON.parse(localStorage.getItem('orbit.prism.preferences.5')||'{}').details);
async function scenario(b,opts,run){
  const p=await open(b,{mode:'rule',lease:'owned',freeze:true,timeout:8000,...opts});
  try{
    await p.locator(home).waitFor();
    await run(p);
    await idle(p);
    assert.deepEqual(p.errors,[]);
  }finally{await p.close()}
}
async function plans(p){
  await p.locator(launcher).click();
  await p.locator('.pl75-page').waitFor();
  assert.equal(await p.locator('.pl75-choice').count(),3);
}
async function simple(p){
  assert.equal(await p.getAttribute('#o5prism','data-simple'),'1');
  assert.ok(await p.isVisible(launcher));
  assert.ok(await p.isHidden(seg));
}
async function shortcuts(p){
  const key=p.keyboard;
  await p.locator(launcher).focus();
  assert.equal(await p.locator('.pm-rail [data-c4-key="1"][data-act=home]').count(),1);
  assert.equal(await p.locator('.pm-rail [data-c4-key=","][data-act=settings]').count(),1);
  // Measure in the renderer, excluding delays in the automation transport.
  await p.evaluate(()=>{
    const root=document.querySelector('#o5prism');
    window.addEventListener('keydown',()=>{qa.keyStart=performance.now()},{once:true,capture:true});
    const observer=new MutationObserver(()=>{
      if(!root.hasAttribute('data-c4-keys'))return;
      qa.keyDelay=performance.now()-qa.keyStart;observer.disconnect();
    });
    observer.observe(root,{attributes:true,attributeFilter:['data-c4-keys']});
  });
  await key.down('Control');
  await p.waitForFunction(()=>Number.isFinite(qa.keyDelay));
  const elapsed=await p.evaluate(()=>qa.keyDelay);
  assert.ok(elapsed>=390&&elapsed<1500,'Ctrl hint delay '+elapsed+' ms');
  assert.equal(await p.locator(hints).count(),1);
  assert.equal(await p.locator(launcher+':focus').count(),1);
  await key.up('Control');
  assert.equal(await p.locator(hints).count(),0);
  await key.press('Control');
  await p.waitForTimeout(470);
  assert.equal(await p.locator(hints).count(),0,'a tap must cancel the pending hint');
}
async function homeAndSettings(b){
  await scenario(b,{lease:'off',mode:'global'},async p=>{
    await simple(p);
    assert.equal(await p.innerText('.pm-status'),'未连接');
    assert.equal(await p.innerText(launcher),'统一线路');
    assert.ok(await p.isHidden('.pm-source'));
    assert.ok(await p.isVisible('.o77-route .pm-node .o77-place svg'));
    assert.ok(await p.isHidden('.c4-badge'),'no duplicate city marker in split mode');
    await shortcuts(p);
    const toggle='[data-pref=details][role=switch]';
    for(const on of [true,false]){
      await p.keyboard.press('Control+Comma');
      await p.locator(toggle).waitFor();
      assert.equal(await p.getAttribute(toggle,'aria-checked'),String(!on));
      await p.locator('.pa-in').focus();
      await p.keyboard.down('Control');await p.waitForTimeout(470);
      assert.equal(await p.locator(hints).count(),0,'typing in search must suppress hints');
      await p.keyboard.up('Control');
      await p.click(toggle);
      assert.equal(await p.getAttribute(toggle,'aria-checked'),String(on));
      assert.equal(await saved(p),on);
      await p.keyboard.press('Control+1');
      await p.locator(home).waitFor();
      if(on){
        assert.equal(await p.getAttribute('#o5prism','data-simple'),'0');
        assert.ok(await p.isHidden(launcher));
        assert.ok(await p.isVisible('.pm-source'));
        assert.equal(await p.innerText('.pm-status'),'系统代理已关闭');
        assert.equal(await p.locator(seg+' [data-mode]:visible').count(),3);
        assert.equal(await p.innerText(seg+' [aria-pressed=true]'),'全局');
      }else await simple(p);
    }
    assert.deepEqual(await writes(p),[]);
  });
  await scenario(b,{details:true,dark:true},async p=>{
    assert.ok(await p.isHidden(launcher));
    assert.equal(await p.innerText(seg+' [aria-pressed=true]'),'规则');
    assert.deepEqual(await writes(p),[]);
  });
  await scenario(b,{state:'empty',first:true,lease:'off'},async p=>{
    await simple(p);
    assert.equal(await p.innerText('.pm-status'),'首次使用');
    assert.match(await p.innerText('.pm-connect'),/添加订阅/);
    assert.match(await p.innerText('.pm-source'),/订阅/);
    assert.ok(await p.isHidden('.c4-badge'));
    await plans(p);
    await p.click(pick('global'));
    assert.ok(await p.isHidden('.pl75-smart'));
    await p.keyboard.press('Escape');
    await p.locator(launcher+':focus').waitFor();
    assert.deepEqual(await writes(p),[]);
  });
  await scenario(b,{},async p=>{
    await state(p,{fault:'fixture'});
    assert.equal(await p.innerText('.pm-status'),'配置读取异常');
    assert.ok(await p.isHidden('.c4-badge'));
    assert.ok(await p.isVisible('.pm-source'));
    await plans(p);await p.click(pick('direct'));
    assert.ok(await p.isDisabled(apply));
    assert.ok(await p.isVisible('.pl75-reason'));
    assert.deepEqual(await writes(p),[]);
  });
  console.log('PASS clarity home, empty, fault, details preference, Ctrl hold and text input');
}
async function previewAndConfirm(b){
  await scenario(b,{write:true},async p=>{
    await simple(p);
    assert.equal(await p.innerText(launcher),'日常上网');
    await plans(p);
    assert.equal(await p.locator('.pl75-table tbody tr').count(),4);
    for(const [id,name] of [['global','统一线路'],['direct','直接上网'],['rule','日常上网']]){
      await p.click(pick(id));
      assert.equal(await p.getAttribute('.pl75-page','data-preview'),id);
      assert.equal(await p.getAttribute('.pl75-choice[aria-pressed=true]','data-plan'),id);
      assert.ok((await p.innerText('.pl75-selected')).includes(name));
      assert.match(await p.innerText('.pl75-current'),/日常上网/);
      assert.equal(await p.isDisabled(apply),id==='rule');
      assert.equal(await p.evaluate(()=>qa.s.mode),'rule');
      assert.deepEqual(await writes(p),[]);
    }
    await p.click(pick('direct'));await p.click(apply);
    await p.locator(dialog).waitFor();
    assert.match(await p.innerText('#clDialogTitle'),/直接上网/);
    assert.deepEqual(await writes(p),[]);
    await p.click('#clCancel');
    await p.locator(dialog).waitFor({state:'detached'});
    assert.deepEqual(await writes(p),[]);
    await p.click(pick('global'));await p.click(apply);
    await p.locator(dialog).waitFor();
    assert.match(await p.innerText('#clDialogTitle'),/统一线路/);
    assert.deepEqual(await writes(p),[]);
    await p.click('#clAccept');
    await p.waitForFunction(()=>qa.s.mode==='global');
    await p.locator('.pl75-current',{hasText:'统一线路'}).waitFor();
    assert.ok(await p.isDisabled(apply));
    assert.equal(await p.getAttribute(apply,'aria-busy'),'false');
    await p.keyboard.press('Escape');
    await p.locator(launcher+':focus').waitFor();
    assert.equal(await p.innerText(launcher),'统一线路');
    assert.deepEqual(await writes(p),[['client','mode','global']]);
  });
  console.log('PASS three local previews, cancel, one confirmed mode change, host response, Escape focus');
}
async function restricted(b){
  await scenario(b,{},async p=>{
    await plans(p);await p.click(pick('global'));
    const checks=[
      [{trial:{active:true,phase:'active'}},/检查/],
      [{trial:{active:false,phase:'review'}},/检查/],
      [{trial:{active:false,phase:'idle'},lease:'conflict'},/连接设置/],
      [{lease:'recoverable'},/连接设置/],
      [{lease:'owned',pending:true},/修改/],
      [{pending:false,private:true},/主窗口/]
    ];
    async function locked(pattern){
      assert.match(await p.innerText('.pl75-reason'),pattern);
      assert.ok(await p.isDisabled(apply));
      assert.ok(await p.isHidden('.pl75-smart'));
      await p.locator(apply).evaluate(el=>el.click());
      assert.equal(await p.locator(dialog).count(),0);
      assert.deepEqual(await writes(p),[]);
    }
    for(const [delta,pattern] of checks){
      await state(p,delta);await locked(pattern);
    }
    await state(p,{private:false});
    assert.ok(await p.isEnabled(apply));
    for(const data of [{armed:true},{paused:true},{startup:'held'},{apps:[{id:'a',name:'Demo.exe'}]}]){
      await privacy(p,data);await locked(/保护/);
    }
    await privacy(p,{});
    assert.ok(await p.isEnabled(apply));
    assert.deepEqual(await writes(p),[]);
  });
  console.log('PASS trial, conflict, pending changes, privacy and app protection');
}
async function recovery(b){
  const planButton='.pl75-smart';
  const base={phase:'off',enabled:false,smartReason:'ready',recoveryReason:'ready',reason:'mode',choices:[]};
  await scenario(b,{dark:true},async p=>{
    await state(p,{standby:base});
    await plans(p);
    assert.match(await p.innerText(planButton),/自动恢复/);
    await p.click(planButton);
    await p.locator('#standbyDialog[open]').waitFor();
    assert.ok(await p.isVisible('.pl75-page')&&await p.isEnabled('#sbSlot0'));
    await p.keyboard.press('Escape');
    await p.locator(planButton+':focus').waitFor();
    assert.deepEqual(await writes(p),[]);
    await state(p,{lease:'external',standby:{...base,recoveryReason:'proxy'}});
    assert.match(await p.innerText(planButton),/其他代理/);
    await p.click(planButton);
    await p.locator('#standbyDialog[open]').waitFor();
    assert.ok(await p.isDisabled('#sbSlot0')&&await p.isDisabled('#sbArm'));
    await p.keyboard.press('Escape');await p.locator(planButton+':focus').waitFor();
    assert.deepEqual(await writes(p),[]);
    await state(p,{lease:'owned',standby:base});
    await p.click(planButton);
    await p.click('#sbSlot0');
    await p.selectOption('#sbProfiles','qa1');
    const reply=()=>p.evaluate(()=>{
      const message=qa.calls.filter(r=>r.type==='standby'&&r.action==='list').at(-1);
      qa.send({...message,type:'standbyNodes',error:'',nodes:[{name:qa.s.selected,code:'US',protocol:'hysteria2',available:true}]});
    });
    await reply();
    // Same label in another subscription is still separately selectable.
    await p.click('.sb-pick');
    assert.match(await p.innerText('#sbSlot0'),/家庭线路/);
    assert.ok(await p.isEnabled('#sbArm'));
    await state(p,{networkRecovery:{generation:3}});
    assert.ok(await p.isDisabled('#sbArm'));
    await p.click('#sbSlot0');
    await state(p,{standby:{...base,recoveryReason:'protected'}});
    await reply();
    assert.equal(await p.locator('#sbNodes').count(),0);
    assert.ok(await p.isDisabled('#sbArm'));
    assert.deepEqual((await writes(p)).map(m=>m.slice(0,2)),Array(3).fill(['standby','list']));
    await p.keyboard.press('Escape');
    await state(p,{busy:true,operation:'standby',standby:{...base,enabled:true,continuous:true,recovery:true,
      choices:[{profileId:'qa1',node:'测试线路'}],recoverySlot:1,recoveryMask:5,phase:'verifying'}});
    assert.ok(await p.isDisabled(apply)&&await p.isEnabled(planButton));
    await p.click(planButton);
    await p.locator('#standbyDialog[open]').waitFor();
    assert.ok(await p.isEnabled('#sbStop')&&await p.isDisabled('#sbTry'));
    await p.click('#sbStop');
    assert.deepEqual((await writes(p)).at(-1).slice(0,2),['standby','stop']);
  });
  console.log('PASS recovery in simple plans, launcher focus, external proxy, same name across subscriptions, stale responses');
}
async function staleConsent(b){
  // A mode confirmation may have been opened before the host reported a
  // protection or recovery change. The old dialog must not authorize a write.
  await scenario(b,{},async p=>{
    await plans(p);
    for(const [label,interrupt] of [
      ['trial',()=>state(p,{trial:{active:true,phase:'active'}})],
      ['conflict',()=>state(p,{lease:'conflict'})],
      ['generation',()=>state(p,{networkRecovery:{generation:2}})],
      ['guard',()=>privacy(p,{armed:true})]
    ]){
      await p.click(pick('global'));
      await p.click(apply);
      await p.locator(dialog).waitFor();
      await interrupt();
      if(await p.isVisible(dialog+' #clAccept')&&await p.isEnabled('#clAccept')){
        await p.click('#clAccept');
        await idle(p);
      }
      assert.deepEqual(await writes(p),[],label+' must invalidate the previous confirmation');
      if(await p.isVisible(dialog))await p.keyboard.press('Escape');
      await p.locator(dialog).waitFor({state:'detached'});
      await privacy(p,{});
      await state(p,{lease:'owned',trial:{phase:'idle',active:false}});
    }
  });
  await scenario(b,{mode:'global',write:true},async p=>{
    await state(p,{ruleLink:true,rulePath:['Mock policy','DIRECT']});
    await plans(p);
    await p.click(pick('rule'));await p.click(apply);
    await p.locator(dialog).waitFor();
    assert.match(await p.innerText('#clQuestion'),/Mock policy/);
    await privacy(p,{startup:'held'});
    await p.click('#clAccept');await idle(p);
    assert.deepEqual(await writes(p),[],'subscription review also needs a fresh protection check');
    await p.keyboard.press('Escape');
    await p.locator(dialog).waitFor({state:'detached'});
    await privacy(p,{});
    await p.click(apply);await p.locator(dialog).waitFor();
    await p.click('#clAccept');
    await p.waitForFunction(()=>qa.s.mode==='rule');
    assert.deepEqual(await writes(p),[['client','mode','rule']]);
  });
  console.log('PASS stale consent rejected for normal and subscription-based plans');
}
(async()=>{
  const b=await launch();
  try{await homeAndSettings(b);await previewAndConfirm(b);await restricted(b);await staleConsent(b);await recovery(b)}
  finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
