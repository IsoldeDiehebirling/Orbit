'use strict';
const {launch,open,click,assert}=require('./prism-host.cjs');
(async()=>{
  const b=await launch();
  try{
    const p=await open(b,{width:1440,height:960,count:1200,transports:true,freeze:true,timeout:9000,write:true});
    const q=s=>p.locator('.pm-palette '+s),field=q('.pm-command'),selected=q('.pm-keymatch[aria-selected=true]');
    const selectedIndex=async()=>{
      assert.equal(await selected.getAttribute('id'),await field.getAttribute('aria-activedescendant'));
      return Number(await selected.getAttribute('data-index'));
    };
    await p.evaluate(()=>{
      qa.rows[0][2].name='日本移动专线长节点共享前缀用于识别 042';
      qa.rows[0][2].delay=800;qa.rows[0][3].delay=0;
      qa.profiles[0].pins=qa.rows[0].slice(0,4).map(r=>r.name);
      qa.profiles[0].revision++;qa.tick(1000);qa.update();qa.snap();
    });
    await p.keyboard.press('Control+k');
    await q('.pm-route-id').first().waitFor();
    assert.equal(await q('.pm-keymatch[aria-current=true] .pm-qstate').textContent(),'当前');
    assert.equal((await q('.pm-keymatch .pm-route-id').innerText()).trim(),'042');
    assert.equal(await q('[data-band=slow]').innerText(),'800 ms');
    assert.equal(await q('[data-band=timeout]').innerText(),'未测通');
    await field.fill('日本');
    assert.equal((await q('.pm-qroute .pm-route-id').innerText()).trim(),'042');
    assert.ok(await q('[data-band=none]').count());
    await field.press('Control+End');
    const end=await selectedIndex();assert.ok(end>100);
    await field.press('PageDown');assert.equal(await selectedIndex(),end);
    await field.press('Control+Home');assert.equal(await selectedIndex(),0);
    await field.press('PageUp');assert.equal(await selectedIndex(),0);
    await field.press('ArrowUp');assert.equal(await selectedIndex(),end);
    assert.ok(await q('.pm-keymatch').count()<32);
    await field.fill('zzzz-invalid');
    assert.equal(await q('.pm-keypreview').isVisible(),false);
    assert.equal(await field.getAttribute('aria-activedescendant'),null);
    await q('.pm-keyempty button').click();
    assert.equal(await field.inputValue(),'');
    assert.ok(await field.evaluate(el=>el===document.activeElement));
    await p.emulateMedia({reducedMotion:'reduce'});
    await p.waitForSelector('#o5prism[data-steady="1"]');
    for(const [width,height] of [[320,510],[390,780],[490,560],[680,520],[711,550],[806,575],[1050,820],[1300,780]]){
      await p.setViewportSize({width,height});
      const broken=await p.evaluate(()=>[...document.querySelectorAll('.pm-palette,.pm-keybody,.pm-keymatch,.pm-keyrow,.pm-keypreview,.pm-keyinner,.pm-keyfoot')]
        .filter(n=>n.clientWidth&&(n.scrollWidth>n.clientWidth+2||n.scrollHeight>n.clientHeight+2))
        .map(n=>[n.className,n.clientWidth,n.scrollWidth,n.clientHeight,n.scrollHeight]));
      assert.deepEqual(broken,[],'fit '+width+' '+JSON.stringify(broken));
    }
    await field.fill('us03');
    const pin=q('.pm-keypreview .pm-line-star');
    await pin.focus();
    await p.evaluate(()=>{qa.tick(1000);qa.rows[0][0].delay=209;qa.snap()});
    await p.waitForFunction(()=>document.querySelector('.pm-keymatch .pm-lat')?.textContent==='209 ms');
    assert.ok(await pin.evaluate(el=>el===document.activeElement));
    await field.fill('家庭 线路 '+await p.evaluate(()=>qa.profiles[1].selected));
    assert.equal(await q('.pm-qstate').textContent(),'预选');
    await field.fill('香港');
    await field.press('Enter');
    await p.locator('#clientDialog[open]').waitFor();
    assert.ok(!await p.evaluate(()=>qa.calls.some(m=>m.action==='pick'||m.action==='pin')));
    assert.deepEqual(p.errors,[]);
    console.log('PASS chooser labels, delay grades, 8 viewport sizes, first/last, page navigation, focus, empty state, confirmation');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
