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
    await expect(p,'连接');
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
    await expect(p,'连接');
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
    await expect(r,'连接');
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
    const z=await page({lease:'off'});
    await z.evaluate(()=>{qa.s.proxyReview={ready:true,local:false,name:'',port:0};qa.s.takeoverKey='d'.repeat(32);qa.update()});
    await expect(z,'连接');
    await click(z,'connect');
    await question(z);
    assert.match(await z.innerText('#clQuestion'),/无需启动其他代理软件/);
    await z.click('#clAccept');
    await expect(z,'断开连接');
    const label=async t=>z.waitForFunction(t=>document.querySelector('.pm-status').textContent===t,t);
    await label('系统代理已开启');
    await z.evaluate(()=>{
      qa.send({type:'windowState',center:true,localDns:true,lineCheck:true,localCheck:true,hidden:false,fullscreen:false,compact:false});
      qa.s.networkRecovery={generation:5,phase:'watching',available:true};
      qa.s.readiness={generation:5,revision:6,webMode:'rule',ruleReady:true,webAt:Date.now()};qa.update();
    });
    await label('已连接 · 系统代理');
    assert.equal(await z.locator('.pm-check-link').isVisible(),false);
    await z.evaluate(()=>{qa.tick(600001);qa.update()});
    await label('系统代理已开启');
    const history=async text=>z.waitForFunction(value=>document.querySelector('.pc-health > span:last-child').textContent===value,text);
    await history('10 分钟前通过');
    assert.equal(await z.locator('.pm-check-link').isVisible(),true);
    assert.match(await z.locator('.pm-status').getAttribute('title'),/结果已过期/);
    await z.evaluate(()=>{const r=qa.s.readiness;Object.assign(r,{previousWebAt:r.webAt,previousWebMode:r.webMode,webAt:0,webMode:'',webExpired:true});qa.tick(3000000);qa.update()});
    await history('1 小时前通过');
    await z.evaluate(()=>{qa.s.networkRecovery.generation++;qa.update()});
    await history('网络健康');
    await z.evaluate(()=>{qa.s.networkRecovery.generation--;Object.assign(qa.s.readiness,{previousWebAt:0,previousWebMode:'',webExpired:false,webMode:'rule'});qa.update()});
    await label('系统代理已开启');
    await z.evaluate(()=>{qa.s.readiness.webAt=Date.now();qa.s.networkRecovery.generation++;qa.update()});
    await label('系统代理已开启');
    await z.evaluate(()=>{qa.s.readiness.generation++;qa.s.readiness.webFailedAt=Date.now();qa.update()});
    await label('联网检查未通过');
    await z.locator('.pm-check-link').click();
    await z.waitForFunction(()=>qa.calls.some(x=>x.action==='inspectHandoff'));
    await z.keyboard.press('Escape');
    assert.deepEqual(await writes(z),['start','takeover']);
    assert.equal(await z.evaluate(()=>qa.calls.some(c=>/check(Rule|Global)Https|retryNetworkRecovery/.test(c.action))),false);
    await z.close();
    console.log('PASS proxy off, direct start, proof freshness and independent recheck without auto-probing');

    const h=await page({state:'live',lease:'conflict',write:false});
    await h.evaluate(()=>{Object.assign(qa.s,{manualOff:true,archiveTicket:'a'.repeat(32)});qa.update()});
    await expect(h,'重新连接');
    const actions=()=>h.evaluate(()=>qa.calls.filter(m=>['archiveProxy','restore','takeover','stop'].includes(m.action)).map(m=>m.action));
    await click(h,'connect');await question(h);
    assert.match(await h.innerText('#clQuestion'),/仍保持关闭/);
    await h.evaluate(()=>{qa.s.archiveTicket='b'.repeat(32);qa.update()});
    await h.click('#clAccept');assert.deepEqual(await actions(),[]);await h.click('#clCancel');
    await click(h,'connect');await question(h);await h.click('#clAccept');
    assert.deepEqual(await actions(),['archiveProxy']);
    await h.evaluate(()=>{
      Object.assign(qa.s,{manualOff:false,archiveTicket:'',lease:'off',takeoverKey:'c'.repeat(32),
        proxyReview:{ready:true,port:0,name:'',local:false}});
      qa.update();qa.send({type:'clientResult',action:'archiveProxy',epoch:qa.s.epoch,ok:true,message:'已归档'});
    });
    await h.locator('#clientDialog[open][data-handoff]').waitFor();
    assert.match(await h.innerText('#clQuestion'),/系统代理关闭/);
    assert.deepEqual(await actions(),['archiveProxy']);
    await h.click('#clCancel');await expect(h,'连接');
    assert.deepEqual(await actions(),['archiveProxy']);
    await h.close();
    console.log('PASS switch-only conflict, stale archive rejection, separate confirmation, safe cancellation');
    assert.deepEqual(errors,[]);
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
