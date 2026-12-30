'use strict';
// Synthetic WebView only. These cases must never start the engine or change Windows.
const {launch,open,click,assert,shot}=require('./prism-host.cjs');
(async()=>{
  const b=await launch();
  try{
    const readonly=async p=>{
      assert.deepEqual(p.errors,[]);
      assert.deepEqual(await p.evaluate(()=>qa.calls.filter(m=>m.type==='client'&&!['nodes','state'].includes(m.action)).map(m=>m.action)),[]);
    };
    const viewport=async(p,width,height)=>{await p.setViewportSize({width,height});await p.waitForTimeout(450)};
    const fits=async(p,sel)=>{
      const issues=await p.locator(sel).evaluateAll(nodes=>nodes.flatMap(e=>{
        const r=e.getBoundingClientRect();if(!r.width||!r.height)return [];
        const target=document.elementFromPoint(r.left+r.width/2,r.top+r.height/2);
        if(!e.contains(target)||r.left<0||r.right>innerWidth+1||r.top<0||r.bottom>innerHeight+1||e.scrollWidth>e.clientWidth+2)
          return [[e.textContent,e.clientWidth,e.scrollWidth,r.toJSON(),target?.className]];
        return [];
      }));
      assert.deepEqual(issues,[]);
    };
    const e=await open(b,{state:'empty',freeze:true,first:true});
    await e.locator('.pm-first-ways:visible').waitFor();
    await shot(e,'first679');
    assert.equal(await e.locator('.pm-first-way:visible').count(),3);
    assert.equal(await e.locator('.pm-meter:visible').count(),0);
    for(const [act,tab] of [['connect','remote'],['localFile','file'],['pasteConfig','text']]){
      await click(e,act);
      await e.locator('#clientDialog[open] #'+tab+'Label:visible').waitFor();
      await e.click('#clCancel');
    }
    for(const [w,h] of [[1550,864],[1050,600],[970,544],[600,620],[390,660],[320,510]]){
      await viewport(e,w,h);
      if(w===390)await shot(e,'first679mobile');
      await fits(e,'.pm-first-way,.pm-connect,.pm-connect-options');
    }
    await e.evaluate(()=>{qa.s.profiles=qa.profiles;qa.update()});
    await e.locator('.pm-meter:visible').first().waitFor();
    assert.equal(await e.locator('.pm-first-way:visible').count(),0);
    await readonly(e);await e.close();
    console.log('PASS direct import tabs, empty layout, six widths, no implicit network');
    const p=await open(b,{lease:'external',freeze:true,width:1310,height:790});
    const group=p.locator('.pm-tools-group'),toggle=p.locator('.pm-tools-trigger');
    assert.equal(await toggle.getAttribute('aria-expanded'),'false');
    assert.equal(await group.isVisible(),false);
    assert.equal(await p.locator('.pm-tabs > [data-act=activity] + [data-act=advanced]').count(),1);
    await shot(p,'every679');
    const repeats=await p.evaluate(async()=>{
      let repeated=0;
      const observer=new MutationObserver(rows=>{
        for(const r of rows)if(r.target.getAttribute(r.attributeName)===r.oldValue)repeated++;
      });
      for(const el of document.querySelectorAll('.pm-tabs,.pm-caption,.pm-segments,.pm-connect-sheet')){
        observer.observe(el,{attributes:true,attributeOldValue:true,subtree:true,
          attributeFilter:['title','aria-label','aria-expanded','aria-current','aria-pressed','aria-checked','aria-busy','data-tone','data-running','data-armed']});
      }
      for(let i=0;i<6;i++){qa.update();await new Promise(r=>setTimeout(r,20))}
      observer.disconnect();return repeated;
    });
    assert.equal(repeats,0,'unchanged sessions should not rewrite navigation and connection attributes');
    await toggle.focus();await p.keyboard.press('Enter');
    await group.waitFor();await shot(p,'tools679');
    assert.equal(await group.locator('button').count(),3);
    await p.reload();await group.waitFor();
    await toggle.click();await p.keyboard.press('Control+6');
    await p.locator('.pm-window[data-page=hub]').waitFor();
    const tray=page=>p.evaluate(page=>{
      qa.send({type:'windowState',compact:false,hidden:false,localCheck:true});
      qa.send({type:'clientNavigate',page});
    },page);
    await tray('home');
    await p.locator('.pm-window[data-page=home]').waitFor();
    await tray('quick');
    await p.locator('.pm-command:focus').waitFor();
    await p.locator('.pm-command').fill('Tokyo');
    await tray('home');
    assert.equal(await p.locator('.pm-command').inputValue(),'Tokyo');
    await p.keyboard.press('Escape');
    await click(p,'connectOptions');await tray('quick');
    assert.equal(await p.locator('.pm-connect-sheet[open]').count(),1);
    assert.equal(await p.locator('.pm-switcher:visible').count(),0);
    await p.keyboard.press('Escape');
    await click(p,'theme');await shot(p,'every679night',650);
    await readonly(p);await p.close();
    console.log('PASS navigation preference, professional placement, tray navigation and active dialog guards');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
