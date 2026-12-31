'use strict';
// Settings filter, keyboard flow and responsive layout on a simulated, local bridge.
const {launch,open,click,assert}=require('./prism-host.cjs');
(async()=>{
  const browser=await launch();
  try{
    const p=await open(browser,{width:1520,height:930,timeout:10000,write:true,freeze:true,lease:'external'});
    const q=s=>p.locator('.pm-screen '+s);
    const scope=name=>q('.pa-scope[data-scope="'+name+'"]'),pref=name=>q('[data-pref="'+name+'"]');
    const send=async enabled=>p.evaluate(storage=>qa.send({type:'windowState',hidden:false,compact:false,fullscreen:false,
      storage,center:true,localCheck:true,appUpdates:true,appTraffic:true,ruleLab:true,profileCompare:true,independence:true,lineCheck:true}),enabled);
    await send(true);await click(p,'settings');
    const search=q('.pa-in'),scroll=q('.pm-info-scroll');
    const categories=()=>q('.pa-block:visible').evaluateAll(nodes=>[...new Set(nodes.map(n=>n.dataset.section))]);
    assert.deepEqual(await categories(),['appearance','general','network']);
    await scope('appearance').click();assert.deepEqual(await categories(),['appearance']);
    await p.keyboard.press('ArrowRight');assert.deepEqual(await categories(),['network']);
    await p.keyboard.press('End');assert.deepEqual(await categories(),['general']);
    await p.keyboard.press('Control+f');
    await p.keyboard.type('dns');
    assert.ok(await q('[data-act=editNetwork]').isVisible());
    await search.fill('  软 件 更 新   ');assert.equal(await q('.pa-count').textContent(),'1 项');
    await send(false);
    await q('[data-act=storage]').waitFor({state:'detached'});
    assert.equal(await search.inputValue(),'  软 件 更 新   ');
    assert.ok(await search.evaluate(el=>el===document.activeElement));
    await search.press('Enter');
    assert.ok(await q('[data-act=softwareUpdate]').evaluate(el=>document.activeElement===el));
    assert.ok(!await p.evaluate(()=>qa.calls.some(c=>c.type==='window'&&c.action==='compact')));
    await p.keyboard.press('Control+f');await search.press('Escape');
    assert.deepEqual(await categories(),['general']);
    await send(true);await q('[data-act=storage]').waitFor();
    await scope('all').click();
    await search.fill('zzz000');await q('.pa-reset').click();assert.equal(await search.inputValue(),'');
    await pref('path').click();
    assert.ok(await pref('plane').isDisabled());assert.equal(await pref('plane').getAttribute('aria-checked'),'false');
    assert.ok(await pref('plane').getByText('先开启线路轨迹').isVisible());
    await search.fill('飞机');
    assert.ok(await pref('path').isVisible());
    await pref('path').click();assert.equal(await pref('plane').getAttribute('aria-checked'),'true');
    await pref('plane').click();await pref('path').click();await pref('path').click();
    assert.equal(await pref('plane').getAttribute('aria-checked'),'false');
    await search.fill('');await q('[data-color=dark]').click();
    await p.keyboard.press('ArrowRight');assert.equal(await q('[data-color=system]').getAttribute('aria-pressed'),'true');
    await scope('all').click();
    await p.emulateMedia({reducedMotion:'reduce'});
    await p.waitForSelector('#o5prism[data-steady="1"]');
    for(const width of [320,390,515,590,829,850,945,1050,1210,1270,1350,1520,1707,1920]){
      await p.setViewportSize({width,height:680});
      await p.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))));
      const clipped=await p.evaluate(()=>[...document.querySelectorAll('.pm-screen :is(.pm-info-scroll,.pa-group,.pa-tools,.pa-caption,.pa-scopes,.pa-options,.pm-listrow,.pm-colum b,.pa-block)')]
        .filter(e=>e.clientWidth&&e.scrollWidth>e.clientWidth+2).map(e=>[e.className,e.scrollWidth,e.clientWidth]));
      assert.deepEqual(clipped,[],'viewport '+width+': '+JSON.stringify(clipped));
      if(width>=1350){
        const y=await q('.pa-column > .pa-block:nth-child(2)').evaluateAll(arr=>arr.map(n=>n.getBoundingClientRect().top));
        assert.equal(y.length,2);assert.ok(Math.abs(y[0]-y[1])<1);
      }
    }
    await p.setViewportSize({width:780,height:530});
    const y=(await search.boundingBox()).y;
    const saved=await scroll.evaluate(el=>{el.scrollTop=600;return el.scrollTop});
    assert.ok(saved>0);assert.equal((await search.boundingBox()).y,y);
    await search.fill('悬浮窗');assert.equal(await scroll.evaluate(el=>el.scrollTop),0);
    await search.press('Escape');assert.equal(await scroll.evaluate(el=>el.scrollTop),saved);
    await p.emulateMedia({forcedColors:'active'});
    await scope('network').click();assert.ok(await q('[data-act=health]').isVisible());
    await p.keyboard.press('Escape');await p.waitForSelector('.pm-window[data-page="home"]');
    await p.keyboard.press('Control+,');await search.waitFor();assert.equal(await search.inputValue(),'');
    assert.deepEqual(await categories(),['appearance','general','network']);
    assert.deepEqual(p.errors,[]);
    console.log('PASS settings, keyboard, host refresh, motion, dependency, 14 sizes, scrolling and high contrast');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
