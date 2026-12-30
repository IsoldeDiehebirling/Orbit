'use strict';
const {launch,open,click,assert}=require('./prism-host.cjs');
(async()=>{
  const browser=await launch();
  try{
    const p=await open(browser,{width:1463,height:914,count:1200,transports:true,write:true,freeze:true,timeout:9000});
    const q=s=>p.locator('.pm-screen '+s),field=q('.pm-find-tools input'),locate=q('.pm-locate');
    const active=q('.pm-lineitem[aria-pressed=true]');
    await p.evaluate(()=>{
      qa.send({type:'windowState',compact:false,hidden:false,fullscreen:false,lineCheck:true});
      qa.tick(1000);
      [108,260,0,810].forEach((ms,i)=>qa.rows[0][i].delay=ms);
      qa.rows[0][23].name='日本高级线路超长网络节点名称用于检查尾部编号 5893';
      qa.profiles[0].revision++;qa.update();qa.snap();
    });
    await click(p,'routes');
    await q('.pm-ping[data-band=slow]').first().waitFor();
    assert.ok(await q('.pm-ping[data-band=mid]').count());
    assert.ok(await q('.pm-ping[data-band=fast]').count());
    assert.equal(await q('.pm-ping[data-reading=timeout]').first().innerText(),'未测通');
    assert.equal(await q('.pm-ping[data-reading=none]').first().innerText(),'未测');
    await q('[data-scope=best]').click();
    await q('.pm-empty [data-act=compareRecommended]').waitFor();
    assert.equal(await q('.pm-listed').count(),0);
    await q('.pm-empty [data-act=compareRecommended]').click();
    assert.equal(await p.locator('.pc-round[aria-pressed=true]').getAttribute('data-rounds'),'3');
    assert.ok(!await p.evaluate(()=>qa.calls.some(m=>m.type==='lineCheck')));
    await p.keyboard.press('Escape');
    await q('[data-scope=all]').click();
    await p.keyboard.press('Control+f');
    assert.ok(await field.evaluate(el=>el===document.activeElement));
    await field.fill('日本');
    await field.press('ArrowDown');await p.keyboard.press('End');
    const top=()=>q('.pm-lines').evaluate(el=>el.scrollTop);
    const before=await top();assert.ok(before>1000);
    await locate.click();
    assert.equal(await locate.textContent(),'返回筛选');
    assert.ok(await active.evaluate(el=>el===document.activeElement));
    await locate.click();
    assert.equal(await field.inputValue(),'日本');
    assert.ok(Math.abs(await top()-before)<2);
    await field.fill('不存在的线路');
    await q('.pm-empty .pm-link').click();
    assert.equal(await field.inputValue(),'');
    assert.ok(await field.evaluate(el=>el===document.activeElement));
    await click(p,'theme');
    for(const width of [960,690,390,320]){
      await p.setViewportSize({width,height:724});
      await field.fill('5893');
      await q('.pm-route-id').waitFor();
      await p.waitForFunction(()=>{
        const screen=document.querySelector('.pm-screen');
        return ['.pm-filterbar','.pm-scopes','.pm-find-tools','.pm-listcount','.pm-listed','.pm-lineitem'].every(s=>{
          const el=screen.querySelector(s);return el.clientWidth>0&&el.scrollWidth<=el.clientWidth+1;
        });
      });
      assert.ok(await q('.pm-route-id').evaluate(el=>{
        const rect=el.getBoundingClientRect(),column=el.closest('.pm-colum').getBoundingClientRect();
        return rect.left>=column.left-1&&rect.right<=column.right+1&&el.innerText.includes('5893');
      }));
    }
    await field.fill('');await field.press('ArrowDown');await p.keyboard.press('End');
    assert.ok(await q('.pm-lineitem').count()<30);
    await locate.click();assert.equal(await top(),0);
    await p.evaluate(()=>{qa.s.mode='direct';qa.update()});
    await locate.waitFor({state:'hidden'});
    assert.equal(await active.count(),0);
    await p.evaluate(()=>{qa.s.running=false;qa.s.profileId='';qa.s.mode='rule';qa.update()});
    await locate.waitFor();
    assert.equal(await locate.innerText(),'定位预选');
    assert.ok(!await p.evaluate(()=>qa.calls.some(m=>['pick','mode','pin','start','nodeTest','takeover'].includes(m.action))));
    assert.deepEqual(p.errors,[]);
    console.log('PASS routes, locate and restore, virtual rows, keyboard, latency, narrow layout, no proxy action');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
