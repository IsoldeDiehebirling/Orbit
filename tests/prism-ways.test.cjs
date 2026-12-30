'use strict';
// Synthetic WebView only. All requests outside the local fixture are rejected.
const {launch,open,connectionOption,assert,qa,path}=require('./prism-host.cjs');
const capture=process.argv.includes('--shots');
const writes=p=>p.evaluate(()=>qa.calls.filter(c=>c.type==='adminRelaunch'||
  ['start','stop','tun','takeover','recover','restore'].includes(c.action)).map(c=>c.action||c.type));
const prepare=async(p,state={})=>{
  await p.evaluate(state=>{
    Object.assign(qa.s,state);
    Object.assign(qa.s.tun,{broker:true,inspect:true});
    qa.update();
    qa.send({type:'windowState',compact:false,hidden:false,fullscreen:false,center:true});
  },state);
  await connectionOption(p);
  await p.locator('.xc-ways').waitFor();
};
async function inspect(p,selector,name){
  const target=p.locator(selector);
  await target.waitFor();
  await p.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))));
  const bad=await target.evaluate(el=>[el,...el.querySelectorAll('button,.xc-way,.xc-way-copy,.t4-service,summary')].filter(n=>
    n.clientWidth&&n.scrollWidth>n.clientWidth+2).map(n=>[n.className||n.id,n.clientWidth,n.scrollWidth]));
  assert.deepEqual(bad,[],name);
  if(capture&&name)await target.screenshot({path:path.join(qa,'ways-'+name+'.png'),animations:'disabled'});
}
(async()=>{
  const b=await launch();
  try{
    const p=await open(b,{state:'idle',write:true,mode:'rule',lease:'off',freeze:true});
    const options='.pm-connect-sheet',tun='#tun4Dialog[open]',guide='#tun4Service';
    await prepare(p);
    const state=p.locator('.xc-ways .xc-way');
    assert.equal(await state.count(),3);
    assert.match(await state.nth(2).innerText(),/仅启动内核/);
    for(const width of [1152,500,390,320]){
      await p.setViewportSize({width,height:width===320?485:712});
      await inspect(p,options,'idle-'+width);
    }
    await p.setViewportSize({width:1152,height:712});
    await connectionOption(p,'.xc-ways [data-act=connect]');
    await p.locator('#clientDialog[open] #clQuestion').waitFor();
    assert.deepEqual(await writes(p),['start']);
    await p.click('#clCancel');
    await prepare(p);
    assert(await p.locator('.pm-system .pm-switch').isVisible());
    assert.match(await state.nth(2).innerText(),/仅本机/);
    await connectionOption(p,'[data-act=tunOptions]');
    await p.locator(tun).waitFor();
    await p.waitForFunction(()=>qa.calls.some(c=>c.action==='tunInspect'));
    await p.evaluate(()=>{
      const c=qa.calls.filter(c=>c.action==='tunInspect').at(-1);
      qa.send({type:'tunInspection',epoch:qa.s.epoch,requestId:c.requestId,uplink:'candidate'});
    });
    await p.locator(guide+' summary').focus();
    await p.keyboard.press('Enter');
    await p.locator(guide+'[open]').waitFor();
    assert.match(await p.locator('#tun4CheckUplink').innerText(),/已找到出口/);
    assert.match(await p.locator(guide).innerText(),/未识别本版服务/);
    const version=(await p.title()).match(/星轨\s+(\d+\.\d+\.\d+)/)[1];
    assert((await p.locator(guide).innerText()).includes('Orbit-'+version+'-TUN-Service-x64.msi'));
    assert.match(await p.locator(guide).innerText(),/便携版/);
    assert.equal(await p.locator(guide+' a').count(),0);
    await inspect(p,tun,'guide');
    await p.evaluate(()=>{qa.s.tun.service=true;qa.update()});
    await p.locator(guide+' summary').filter({hasText:'已识别本版按需服务'}).waitFor();
    await p.evaluate(()=>{qa.s.tun.admin=true;qa.update()});
    await p.locator(guide+' summary').filter({hasText:'当前已获管理员权限'}).waitFor();
    await p.setViewportSize({width:350,height:620});
    await inspect(p,tun,'guide-narrow');
    await p.keyboard.press('Escape');
    await p.locator(tun).waitFor({state:'detached'});
    assert.deepEqual(await writes(p),['start']);
    assert.deepEqual(p.errors,[]);
    await p.close();
    const d=await open(b,{dark:true,mode:'rule',freeze:true});
    await prepare(d);
    assert.match(await d.locator('[data-way=system]').innerText(),/使用中/);
    assert.match(await d.locator('[data-way=tun]').innerText(),/持续开启前需关闭系统代理/);
    await inspect(d,options,'owned-dark');
    await d.evaluate(()=>{
      qa.s.lease='off';Object.assign(qa.s.tun,{active:true,phase:'attention'});qa.update();
    });
    await d.locator('[data-way=tun][data-tone=warn]').waitFor();
    assert.match(await d.locator('[data-way=tun]').innerText(),/待恢复/);
    assert.match(await d.locator('[data-way=system]').innerText(),/先关闭本次 TUN/);
    await d.evaluate(()=>{qa.s.tun.phase='on';qa.update()});
    await d.locator('[data-way=tun][data-tone=on]').waitFor();
    assert.match(await d.locator('[data-act=tunOptions]').getAttribute('aria-label'),/管理/);
    await inspect(d,options,'on-dark');
    await connectionOption(d,'[data-act=tunOptions]');
    await d.locator(tun).waitFor();
    assert(await d.locator(guide).isHidden());
    assert.match(await d.locator('#tun4Apply').innerText(),/关闭 TUN/);
    assert.deepEqual(await writes(d),[]);
    assert.deepEqual(d.errors,[]);
    await d.close();
    const locked=await open(b,{state:'locked',mode:'rule',freeze:true});
    await prepare(locked);
    assert(await locked.locator('.xc-ways [data-act=tunOptions]').isDisabled());
    assert(await locked.locator('.xc-ways [data-act=connect]').isHidden());
    assert.match(await locked.locator('.xc-ways [data-act=profiles]').innerText(),/打开配置库/);
    assert.deepEqual(await writes(locked),[]);
    assert.deepEqual(locked.errors,[]);
    await locked.close();
    console.log('PASS connection options, 3 paths, host confirmation, service guide, active and recovery states, dark and narrow layouts');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
