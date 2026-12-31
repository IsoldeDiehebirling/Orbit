'use strict';
// Only synthetic profile summaries. Never fetch, activate, or update a real source.
const {launch,open,click,assert}=require('./prism-host.cjs');
(async()=>{
  const browser=await launch();
  try{
    const p=await open(browser,{width:1412,height:900,write:true,freeze:true,timeout:9000,lease:'external'});
    const q=s=>p.locator('.pm-screen '+s),cards=q('.psb-card'),active=cards.first(),field=q('.psb-query');
    const change=async fields=>p.evaluate(fields=>{Object.assign(qa.profiles[0],fields);qa.update()},fields);
    const stamp=await p.evaluate(()=>{
      qa.send({type:'windowState',storage:true,center:true,profileCompare:true});
      qa.s.profiles=[qa.profiles[1],qa.profiles[0]];qa.update();return Date.now();
    });
    await click(p,'subs');
    await active.waitFor();
    assert.equal(await active.getAttribute('data-id'),'qa0');
    assert.equal(await active.locator('.pm-stamp').textContent(),'运行中');
    assert.ok(await q('.pm-group [data-act=migration]').isVisible());
    assert.equal(await q('.psb-cards [data-act=migration]').count(),0);
    assert.equal(await active.locator('.psb-rest').textContent(),'剩余 124 GB');
    assert.equal(await cards.last().locator('progress').count(),0);
    await p.keyboard.press('Control+f');
    assert.ok(await field.evaluate(e=>document.activeElement===e));
    await field.fill('远程　配置 １');
    assert.equal(await q('.psb-card:visible').count(),1);
    await change({used:0,total:1024});await p.waitForFunction(()=>document.querySelector('.psb-progress')?.value===0);
    assert.ok(await field.evaluate(e=>document.activeElement===e&&e.value.endsWith('１')));
    assert.equal(await active.locator('.psb-rest').textContent(),'剩余 1 KB');
    for(const [used,level,expected] of [[921,'ok','剩余 103 B'],[922,'low','剩余 102 B'],[1024,'full','流量已用完'],[1074,'full','超出 50 B']]){
      await change({used});
      assert.equal(await active.locator('.psb-rest').textContent(),expected);
      assert.equal(await active.locator('.psb-usage').getAttribute('data-level'),level);
      assert.equal(await active.locator('progress').evaluate(el=>el.value),Math.min(1024,used));
    }
    await change({used:-1,total:-1});assert.equal(await active.locator('progress').count(),0);
    assert.ok(await active.locator('.psb-unreported').isVisible());
    await field.fill('no such source');
    await q('.psb-reset').click();assert.equal(await field.inputValue(),'');
    await change({expire:stamp+1000,used:2048,total:8192,refresh:{status:'retry',failures:2,nextAt:stamp+3600000}});
    assert.ok((await active.innerText()).includes('连续 2 次更新失败'));
    await p.evaluate(()=>qa.tick(5000));
    await q('.psb-expired').waitFor();
    await field.fill('家庭');await field.press('Enter');
    assert.ok(await cards.last().evaluate(e=>document.activeElement===e));
    await p.keyboard.press('Control+f');await field.press('Escape');
    await change({name:'<img src=bad>安全检查'+'超长配置名称'.repeat(12),count:12500,regions:110,groupCount:256});
    assert.equal(await q('.psb-name img').count(),0);
    await p.emulateMedia({reducedMotion:'reduce'});
    for(const width of [320,360,390,515,618,767,836,1050,1152,1366,1707]){
      await p.setViewportSize({width,height:690});
      await p.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))));
      const bad=await p.evaluate(()=>[...document.querySelectorAll('.pm-screen :is(.pm-info-scroll,.psb-caption,.psb-card,.psb-cell,.psb-tools,.psb-summary,.pm-refresh,.psb-meta,.psb-head)')]
        .filter(n=>n.clientWidth&&n.scrollWidth>n.clientWidth+2).map(n=>[n.className,n.scrollWidth,n.clientWidth]));
      assert.deepEqual(bad,[],'width '+width+' '+JSON.stringify(bad));
    }
    await p.evaluate(()=>{qa.s.libraryClosed=true;qa.update()});
    await q('[data-act=library]').waitFor();assert.equal(await cards.count(),0);assert.equal(await field.count(),0);
    await p.evaluate(()=>{qa.s.libraryClosed=false;qa.s.running=false;qa.s.profileId='';qa.s.profiles=[];qa.update()});
    await q('.psb-welcome').waitFor();assert.equal(await q('[data-act=add]:visible').count(),1);
    await q('.psb-welcome [data-act=add]').click();await p.locator('#importUrl:focus').waitFor();await p.click('#clCancel');
    await p.evaluate(()=>{qa.s.testing=true;qa.update()});
    await p.waitForFunction(()=>!document.querySelector('.pm-screen .pm-group'));
    assert.equal(await q('.pm-section-title').count(),0);
    assert.deepEqual(await p.evaluate(()=>qa.calls.filter(c=>c.type==='client'&&!['nodes','state'].includes(c.action)).map(c=>c.action)),[]);
    assert.deepEqual(p.errors,[]);
    console.log('PASS subscriptions, focus, search, quota, expiry, warning, locked/empty, 11 widths, no writes');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
