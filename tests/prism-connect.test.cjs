'use strict';
// All state changes use the synthetic bridge. Never touch an installed client.
const {launch,open,click,assert}=require('./prism-host.cjs');
(async()=>{
  const browser=await launch();
  const errors=[];
  const page=async options=>{
    const p=await open(browser,{state:'idle',mode:'rule',write:true,freeze:true,...options});
    p.setDefaultTimeout(4500);
    p.on('pageerror',e=>errors.push(e.message));
    return p;
  };
  const expect=async(p,text)=>p.waitForFunction(t=>document.querySelector('.pm-connect')?.textContent.trim()===t,text);
  const writes=p=>p.evaluate(()=>qa.calls.filter(c=>['start','takeover','restore','stop','recover'].includes(c.action)).map(c=>c.action));
  const question=p=>p.locator('#clientDialog[open] #clQuestion:visible').waitFor();
  const closed=p=>p.locator('#clientDialog[open]').waitFor({state:'detached'});
  try{
    const p=await page();
    await expect(p,'切换到星轨');
    await click(p,'connect');
    await question(p);
    assert.deepEqual(await writes(p),['start']);
    assert.match(await p.innerText('#clQuestion'),/17897/);
    await p.click('#clCancel');
    assert.deepEqual(await p.evaluate(()=>[qa.s.running,qa.s.lease]),[true,'external']);
    await click(p,'connectOptions');
    await p.locator('.pm-connect-sheet[open] .pm-engine:visible').waitFor();
    await p.locator('.pm-connect-sheet[open] .pm-system:visible').waitFor();
    await p.keyboard.press('Escape');
    await click(p,'connect');
    await question(p);
    await p.click('#clAccept');
    await expect(p,'断开连接');
    assert.deepEqual(await writes(p),['start','takeover']);
    await click(p,'connect');
    await question(p);
    assert.match(await p.innerText('#clQuestion'),/先恢复/);
    await p.click('#clCancel');
    await click(p,'connect');
    await p.click('#clAccept');
    await expect(p,'切换到星轨');
    assert.deepEqual(await writes(p),['start','takeover','stop']);
    assert.deepEqual(await p.evaluate(()=>[qa.s.running,qa.s.lease]),[false,'external']);
    await p.close();
    console.log('PASS connect, review, cancel, options, reconnect, restore + stop');

    const a=await page({lease:'off'});
    await a.evaluate(()=>{Object.assign(qa.profiles[0],{autoCount:1,autoChecks:4});qa.update()});
    await expect(a,'连接');
    await click(a,'connect');
    await a.locator('#clStart:visible').waitFor();
    assert.equal(await a.isChecked('#autoPolicies'),false);
    await a.click('#clCancel');
    assert.deepEqual(await writes(a),[]);
    await click(a,'connect');
    await a.click('#clAccept');
    await question(a);
    assert.deepEqual(await writes(a),['start']);
    await a.click('#clCancel');
    await a.close();
    console.log('PASS automatic policy consent');

    const r=await page({write:false});
    await expect(r,'切换到星轨');
    await r.evaluate(()=>{const b=document.querySelector('.pm-connect');b.click();b.click()});
    await expect(r,'连接中…');
    assert.deepEqual(await writes(r),['start']);
    await r.evaluate(()=>{
      const m=qa.calls.find(c=>c.action==='start');
      qa.send({type:'clientResult',action:'start',id:m.id,requestId:m.requestId+1,epoch:qa.s.epoch,ok:false});
    });
    await expect(r,'连接中…');
    await r.evaluate(()=>{
      const m=qa.calls.find(c=>c.action==='start');
      qa.send({type:'clientResult',action:'start',id:m.id,requestId:m.requestId,epoch:qa.s.epoch,ok:false,message:'模拟失败'});
    });
    await expect(r,'重新连接');
    await click(r,'connect');
    await r.evaluate(()=>{
      const m=qa.calls.filter(c=>c.action==='start').at(-1);
      Object.assign(qa.s,{running:true,profileId:m.id,port:17897,epoch:2,lease:'off',selected:qa.profiles[0].selected});
      qa.update();
      qa.send({type:'clientResult',action:'start',id:m.id,requestId:m.requestId,epoch:2,ok:true});
    });
    await expect(r,'连接');
    await closed(r);
    assert.deepEqual(await writes(r),['start','start']);
    await r.close();
    console.log('PASS double click, stale reply, retry, ownership change');

    const d=await page({state:'live'});
    await expect(d,'断开连接');
    await click(d,'connect');
    await d.evaluate(()=>{qa.s.lease='external';qa.update()});
    await d.evaluate(()=>document.querySelector('#clientDialog[open] #clAccept')?.click());
    assert.deepEqual(await writes(d),[]);
    await d.keyboard.press('Escape');
    for(const [lease,text] of [['recoverable','恢复代理'],['conflict','检查代理'],['unsupported','检查代理']]){
      await d.evaluate(l=>{qa.s.lease=l;qa.update()},lease);
      await expect(d,text);
    }
    await d.evaluate(()=>{qa.s.lease='owned';qa.s.trial={active:true};qa.update()});
    await expect(d,'查看试运行');
    await d.evaluate(()=>{qa.s.trial=null;qa.s.lease='off';qa.s.tun.active=true;qa.update()});
    await expect(d,'断开连接');
    await click(d,'connect');
    await question(d);
    assert.match(await d.innerText('#clQuestion'),/TUN/);
    assert.deepEqual(await writes(d),[]);
    await d.close();
    console.log('PASS stale disconnect, recovery and trial states, TUN');
    assert.deepEqual(errors,[]);
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
