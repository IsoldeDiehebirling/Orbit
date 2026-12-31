'use strict';
const {launch,open,click,assert}=require('./prism-host.cjs');
// Count work, not wall time. All labels, readings and revisions are synthetic.
async function largeCatalog(browser){
  const p=await open({async newPage(options){
    const page=await browser.newPage(options);
    await page.addInitScript(()=>{
      window.nameComparisons=0;
      const proto=Intl.Collator.prototype,spec=Object.getOwnPropertyDescriptor(proto,'compare');
      Object.defineProperty(proto,'compare',{...spec,get(){
        const compare=spec.get.call(this);
        return (a,b)=>{nameComparisons++;return compare(a,b)};
      }});
    });
    return page;
  }},{count:5000,write:true,freeze:true,timeout:12000,width:1463,height:914});
  try{
    await click(p,'routes');
    await p.waitForFunction(()=>document.querySelector('.pm-listcount span').textContent.startsWith('5000 '));
    const stats=await p.evaluate(()=>{
      const q=s=>document.querySelector(s),field=q('.pm-find-tools input'),sort=q('.pm-sort');
      window.filterRows=text=>{field.value=text;field.dispatchEvent(new Event('input',{bubbles:true}))};
      const lines=()=>Array.from(document.querySelectorAll('.pm-listed'));
      const initial=lines();
      sort.click();
      const byDelay=lines(),keptOnSort=byDelay.filter(el=>initial.includes(el)).length;
      const ordered=byDelay.every((e,i)=>+e.dataset.index===i&&e.firstElementChild.getAttribute('aria-description').startsWith('第 '+(i+1)+' 条'));
      nameComparisons=0;sort.click();
      const initialComparisons=nameComparisons;
      nameComparisons=0;filterRows('日');
      const filtered=lines();
      for(const value of ['日本','日','日本'])filterRows(value);
      const count=q('.pm-listcount span').textContent;
      const kept=lines().every((el,i)=>el===filtered[i]);
      filterRows('');sort.click();sort.click();sort.click();
      return {initialComparisons,repeated:nameComparisons,keptOnSort,ordered,count,kept,size:filtered.length};
    });
    assert.ok(stats.initialComparisons>0&&stats.repeated===0,'name sort did not reuse the stable permutation');
    assert.ok(stats.ordered&&stats.keptOnSort>0,'stable rows should move with their accessible position');
    assert.ok(stats.kept&&stats.size>0&&stats.size<76,'same visible results rebuilt');
    assert.match(stats.count,/1250 \/ 5000/);
    // Change only a source label. Its search tokens must be replaced even
    // though the node keys and stable name ordering are still valid.
    await p.evaluate(()=>{filterRows('远程配置');qa.profiles[0].name='改名测试';qa.update()});
    await p.waitForSelector('.pm-linesbox .pm-empty');
    await p.evaluate(()=>filterRows('改名测试'));
    await p.waitForFunction(()=>document.querySelector('.pm-listcount span').textContent.startsWith('3250 /'));
    // A same-size profile rewrite invalidates keys and therefore the order.
    await p.evaluate(()=>{
      filterRows('');qa.rows[0][1].name='[高级] 北京 日本 0000';
      qa.profiles[0].revision++;qa.update();qa.snap();
    });
    await p.waitForFunction(()=>document.querySelector('.pm-listcount span').textContent.startsWith('5000 '));
    await p.evaluate(()=>filterRows('日本 改名测试'));
    await p.waitForFunction(()=>document.querySelector('.pm-lineitem b')?.textContent==='北京 日本 0000');
    const first=p.locator('.pm-listed').first();
    await first.locator('.pm-lineitem').focus();
    await p.evaluate(()=>{qa.tick(1000);qa.rows[0][1].delay=420;qa.snap()});
    await p.waitForFunction(()=>document.querySelector('.pm-lineitem .pm-ping')?.textContent==='420 ms');
    assert.ok(await first.locator('.pm-lineitem').evaluate(e=>document.activeElement===e));
    await p.evaluate(()=>{qa.profiles[0].pins=[qa.rows[0][1].name];qa.update()});
    await p.waitForFunction(()=>document.querySelector('.pm-listed .pm-line-star').getAttribute('aria-pressed')==='true');
    await click(p,'quick');
    const stable=await p.evaluate(()=>{
      const field=document.querySelector('.pm-command');
      const enter=v=>{field.value=v;field.dispatchEvent(new Event('input',{bubbles:true}))};
      enter('日');
      const first=document.querySelector('.pm-keymatch'),card=document.querySelector('.pm-keypreview img');
      enter('日本');
      return first===document.querySelector('.pm-keymatch')&&card===document.querySelector('.pm-keypreview img')&&
        first.getAttribute('aria-setsize')==='1251'&&field.getAttribute('aria-activedescendant')===first.id;
    });
    assert.ok(stable,'same quick choice or preview rebuilt');
    assert.deepEqual(p.errors,[]);
    assert.ok(!await p.evaluate(()=>qa.calls.some(m=>['pick','pin','nodeTest','start'].includes(m.action))));
    console.log('PASS 5000 generated nodes, stable sort, cells, preview, source rename, revision, latency, pins and focus',stats);
  }finally{await p.close()}
}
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
    await p.close();await largeCatalog(browser);
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
