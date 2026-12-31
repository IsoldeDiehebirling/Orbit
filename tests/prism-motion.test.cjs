'use strict';
const {launch,open,click,assert}=require('./prism-host.cjs');
(async()=>{
  const b=await launch();
  try{
    const p=await open(b,{width:1463,height:914,lease:'external',mode:'rule',write:true,timeout:8500});
    const steady=async value=>p.waitForSelector('#o5prism[data-steady="'+value+'"]');
    await steady(0);
    const inactive=await p.evaluate(()=>{
      const count=()=>document.querySelectorAll('.pm-meter i:is(.pc-d-up,.pc-d-down)').length;
      const sample=n=>{qa.tick(1000);qa.traffic(n*1048576,n*1048576)};
      sample(3);sample(5);
      const animated=count();
      window.dispatchEvent(new Event('blur'));
      const interrupted=count();
      sample(8);
      const live=document.querySelector('.pm-stats .pm-meter .pm-val b').textContent,unfocused=count();
      window.dispatchEvent(new Event('focus'));sample(4);
      return {animated,interrupted,live,unfocused,resumed:count()};
    });
    assert.ok(inactive.animated&&inactive.resumed,'traffic motion missing before or after focus');
    assert.equal(inactive.interrupted+inactive.unfocused,0,'inactive traffic still animating');
    assert.equal(Number(inactive.live),8,'inactive traffic display froze');
    await p.waitForFunction(()=>!document.querySelector('.pm-meter i:is(.pc-d-up,.pc-d-down)'));
    const chip=p.locator('.pc6-control');
    await chip.click();
    await p.locator('#pmStatusPanel').waitFor({state:'visible'});
    await p.keyboard.press('Escape');
    await p.locator('#pmStatusPanel').waitFor({state:'hidden'});
    const navigate=()=>p.evaluate(()=>{
      const rail=document.querySelector('.pm-tabs');
      for(const name of ['routes','home','routes'])rail.querySelector('[data-act="'+name+'"]').click();
      return [document.querySelector('.pm-window').dataset.page,rail.getAnimations({subtree:true}).some(a=>a.effect.getTiming().duration>100&&a.effect.pseudoElement==='::before')];
    });
    assert.deepEqual(await navigate(),['routes',true]);
    await click(p,'settings');
    const pref=p.locator('[data-pref="micro"]');
    assert.equal(await pref.getAttribute('aria-checked'),'true');
    await pref.click();
    await steady(1);
    assert.equal(await pref.getAttribute('aria-checked'),'false');
    await click(p,'home');
    await p.reload();
    await steady(1);
    assert.deepEqual(await navigate(),['routes',false]);
    await click(p,'settings');await pref.click();await steady(0);
    await click(p,'home');
    await p.emulateMedia({reducedMotion:'reduce'});await steady(1);
    await p.emulateMedia({reducedMotion:'no-preference'});await steady(0);
    await click(p,'settings');
    for(const color of ['light','dark','system']){
      const button=p.locator('.pa-scheme[data-color="'+color+'"]');
      await button.click();assert.equal(await button.getAttribute('aria-pressed'),'true');
    }
    await p.keyboard.press('Control+f');
    assert.equal(await p.evaluate(()=>document.activeElement.matches('.pa-in')),true);
    const search=p.locator('.pa-in');
    await search.fill('悬浮窗');
    assert.deepEqual(await p.locator('.pm-screen .pm-listrow:visible').evaluateAll(rows=>rows.map(r=>r.dataset.act)),[]);
    await search.fill('没有这项设置');assert.ok(await p.locator('.pa-none').isVisible());
    await search.press('Escape');assert.equal(await search.inputValue(),'');
    await p.setViewportSize({width:390,height:760});
    await p.waitForFunction(()=>{const el=document.querySelector('.pa-options');return el.clientWidth>0&&el.scrollWidth<=el.clientWidth+1});
    await p.setViewportSize({width:1463,height:914});
    await click(p,'home');await click(p,'smart');
    const slide=tab=>p.evaluate(async tab=>{
      const b=document.querySelector('.sm-tab[data-tab="'+tab+'"]');b.click();
      await new Promise(requestAnimationFrame);
      return b.parentElement.getAnimations({subtree:true}).some(a=>a.effect.pseudoElement==='::before');
    },tab);
    assert.equal(await slide('trend'),true);
    await p.emulateMedia({reducedMotion:'reduce'});await steady(1);
    assert.equal(await slide('rank'),false);
    assert.equal(p.errors.length,0);
    console.log('Status, rapid navigation, motion settings, persistence and reduced motion passed');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
