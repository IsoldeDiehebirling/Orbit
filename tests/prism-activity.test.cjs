'use strict';
// Simulated WebView bridge. Never requests live traffic or writes user data.
const {launch,open,click,assert}=require('./prism-host.cjs');
(async()=>{
  const browser=await launch();
  try{
    const p=await open(browser,{width:1480,height:920,freeze:true,traffic:false,timeout:13000});
    await click(p,'activity');
    const q=s=>p.locator('.pm-screen '+s),g=q('.pm-graph'),at=q('.pm-at'),back=q('.pm-resume');
    const marker=()=>g.locator('[data-marker]').getAttribute('data-marker');
    const focused=()=>g.evaluate(el=>el===document.activeElement);
    const rate=()=>q('.pm-dl b').innerText();
    assert.ok(await q('.pm-graph-empty').isVisible());assert.equal(await rate(),'—');
    assert.ok(await q('.pm-inspect').isHidden());
    await p.evaluate(()=>{qa.tick(1000);qa.traffic(0,0);qa.update()});
    await p.waitForFunction(()=>document.querySelector('.pm-dl b')?.textContent==='0');
    assert.ok(await q('.pm-graph-empty').isHidden());
    const start=await p.evaluate(()=>{const start=Date.now();qa.feed();qa.update();return start});
    await p.waitForFunction(()=>document.querySelector('.pm-dl b')?.textContent==='12.8');
    assert.equal(await q('.pm-clock-unit').innerText().catch(()=>q('.pm-clock-unit').textContent()),'分:秒');
    const axis=await g.locator('text[y]:not([y="201"])').allTextContents();
    assert.equal(axis.length,5);assert.ok(axis.every(s=>s.endsWith(' MB/s')));
    assert.match(await q('.pm-extrema').innerText(),/15\.74 MB\/s/);
    await g.hover({position:{x:8,y:45}});
    assert.equal(await at.textContent(),'此处没有样本');assert.equal(await rate(),'—');
    const tap=async()=>{const r=await g.boundingBox();await g.click({position:{x:Math.round(r.width*.54),y:70}})};
    await tap();const t=Number(await marker());
    assert.ok(t>start);assert.ok(await back.isVisible());
    const value=await rate();
    await p.mouse.move(0,0);
    await p.evaluate(()=>{qa.tick(2000);qa.traffic(123,321);qa.update()});
    await p.waitForFunction(()=>document.querySelector('.pm-graph[data-pinned]'));
    assert.equal(Number(await marker()),t);assert.equal(await rate(),value);
    await g.press('ArrowRight');assert.ok(Number(await marker())>t);
    await g.press('ArrowLeft');assert.equal(Number(await marker()),t);
    await g.press('Escape');assert.ok(await back.isHidden());assert.equal(await rate(),'123');
    await g.press('Home');assert.equal(await rate(),'0');await g.press('End');assert.equal(await rate(),'123');
    await back.click();assert.ok(await focused());assert.equal(await marker(),'');
    await tap();
    await p.evaluate(()=>{qa.tick(62000);qa.traffic(0,0);qa.update()});
    await back.waitFor({state:'hidden'});
    assert.equal(await rate(),'0');
    await q('.pm-kinds [data-kind="1"]').click();
    assert.ok(await q('.pm-graph-empty').isVisible());assert.equal(await rate(),'—');
    await p.evaluate(()=>{qa.tick(1000);qa.snap();qa.update()});
    await q('.pm-inspect').waitFor();assert.match(await q('.pm-extrema').innerText(),/实测时间/);
    await q('.pm-duration [data-sec="60"]').press('End');
    assert.equal(await q('.pm-clock-unit').textContent(),'时:分');
    await q('.pm-kinds [data-kind="1"]').press('ArrowLeft');
    assert.equal(await q('.pm-up').isVisible(),true);
    await p.emulateMedia({reducedMotion:'reduce',forcedColors:'active'});
    await p.evaluate(()=>{qa.tick(1000);qa.traffic(999*1024**2,999*1024**2);qa.update()});
    for(const width of [320,360,390,450,510,580,665,775,830,920,1152,1750]){
      await p.setViewportSize({width,height:650});await g.press('End');
      await p.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))));
      const errors=await p.evaluate(()=>[...document.querySelectorAll('.pm-screen :is(.pm-graph-header,.pm-graph-legend,.pm-dl,.pm-up,.pm-at,.pm-duration,.pm-graph,.pm-inspect,.pm-extrema,.pm-info-scroll)')]
        .filter(el=>el.clientWidth>0&&el.scrollWidth>el.clientWidth+2).map(el=>[el.className.toString(),el.clientWidth,el.scrollWidth]));
      assert.deepEqual(errors,[],width+'px '+JSON.stringify(errors));
    }
    await p.evaluate(()=>qa.send({type:'windowState',hidden:true,compact:false}));
    await p.waitForSelector('#o5prism[data-visible="0"]');await p.evaluate(()=>qa.restore());
    await p.waitForSelector('#o5prism[data-visible="1"]');assert.ok(await back.isHidden());
    assert.deepEqual(p.errors,[]);console.log('PASS activity samples, units, gap, lock, arrow keys, release, empty, high contrast and 12 viewport sizes');
  }finally{await browser.close()}
})().catch(error=>{console.error(error);process.exitCode=1});
