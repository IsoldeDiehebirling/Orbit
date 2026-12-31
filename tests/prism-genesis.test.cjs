'use strict';
// On the synthetic local bridge only. No profile or proxy access.
const {launch,open,click,shot,assert}=require('./prism-host.cjs');
(async()=>{
  const b=await launch();
  const dismiss=async p=>p.waitForSelector('#orbit-genesis',{state:'detached',timeout:4200});
  const inspect=async p=>p.evaluate(()=>({
    ready:qa.calls.filter(c=>c.type==='ready').length,
    video:document.querySelectorAll('#orbit-genesis video').length,
    calls:qa.calls.filter(c=>c.type==='client'&&['takeover','restore','stop','start','pick'].includes(c.action)).length,
    loaded:performance.getEntriesByType('resource').filter(r=>r.name.includes('.mp4')).length
  }));
  async function done(p){assert.deepEqual(p.errors,[]);await p.close()}
  try{
    const p=await open(b,{width:1380,height:890,timeout:9500,genesis:'default',dark:true});
    await p.waitForFunction(()=>document.querySelector('#orbit-genesis video')?.currentTime>.04);
    const first=await inspect(p);
    assert.equal(first.video,1);assert.equal(first.ready,1);assert.equal(first.calls,0);
    assert(await p.locator('#orbit-genesis video').evaluate(v=>v.muted&&!v.controls&&!v.loop&&v.currentSrc.includes('/genesis/midnight.mp4')&&!v.poster&&v.duration>1.59&&v.duration<1.61));
    await p.keyboard.press('Escape');await dismiss(p);
    await p.evaluate(()=>{qa.send({type:'windowState',hidden:true});qa.restore();qa.state()});
    assert.equal((await inspect(p)).video,0);
    await click(p,'settings');
    await p.locator('.pa-scope[data-scope=appearance]').click();
    const row=p.locator('.og-setting');
    await row.scrollIntoViewIfNeeded();await shot(p,'genesis-settings-dark',300);
    const style=s=>row.locator('.og-option[data-style="'+s+'"]');
    await style('aurora').click();assert.equal(await style('aurora').getAttribute('aria-pressed'),'true');
    assert.equal(await p.evaluate(()=>localStorage.getItem('orbit.genesis.style.1')),'aurora');
    await row.locator('.og-replay').click();await p.waitForFunction(()=>document.querySelector('#orbit-genesis video')?.currentTime>.05);
    assert(await p.locator('#orbit-genesis video').evaluate(v=>v.src.includes('/aurora.mp4')));
    await p.locator('.og-skip').click();await dismiss(p);
    assert.equal(await p.locator('.pm-window').getAttribute('data-page'),'home');
    await click(p,'settings');await style('dawn').click();await row.locator('.og-replay').click();
    await p.waitForFunction(()=>document.querySelector('#orbit-genesis video')?.currentTime>.05);
    await p.locator('.og-control').last().click();assert(await p.evaluate(()=>qa.calls.some(m=>m.type==='window'&&m.action==='maximize')));
    await p.locator('.og-control').nth(1).click();await dismiss(p);await p.evaluate(()=>qa.restore());
    assert.equal((await inspect(p)).video,0);
    await click(p,'settings');await p.locator('.pa-in').fill('开屏');
    assert(await row.isVisible());
    for(const width of [840,1080,1610]){
      await p.setViewportSize({width,height:720});
      await p.waitForTimeout(130);
      assert(await row.evaluate(el=>el.scrollWidth<=el.clientWidth+1&&[...el.querySelectorAll('button')].every(b=>b.scrollWidth<=b.clientWidth+1)));
    }
    await style('off').click();assert(!await row.locator('.og-replay').isVisible());
    await done(p);
    for(const config of [{genesis:'dawn'},{genesis:'off'},{genesis:'default',prefs:{motion:'reduce'}},{genesis:'aurora',prefs:{quality:'eco'}},{genesis:'default',prefs:{animate:false}},{genesis:'default',skipLaunch:true},{genesis:'midnight',failedVideo:true},{}]){
      const page=await open(b,{timeout:8500,...config});
      if(config.genesis==='dawn'){
        await page.waitForSelector('#orbit-genesis[data-match=globe]');
        assert.equal(await page.locator('.pm-world').getAttribute('data-ready'),'1');
        assert(await page.locator('.pm-world').evaluate(w=>w.getAnimations().some(a=>a.effect.getTiming().duration>=600)));
      }
      await dismiss(page);
      assert.equal(await page.locator('.pm-world').evaluate(w=>getComputedStyle(w).transform),'none');
      const end=await inspect(page);
      assert.equal(end.video,0);assert.equal(end.calls,0);assert.equal(end.ready,1);
      if(config.prefs||config.genesis==='off'||!config.genesis)assert.equal(end.loaded,0);
      if(config.genesis==='dawn'){
        assert(end.loaded>0);
        await click(page,'settings');await page.locator('.pa-in').fill('星启');await shot(page,'genesis-settings-light',250);
        assert.equal(await page.locator('.og-option[aria-pressed=true]').getAttribute('data-style'),'dawn');
      }
      console.log('PASS',config,end);
      await done(page);
    }
    console.log('PASS native gate, local playback, skip, window controls, no tray replay, settings, reduced motion and errors');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});

