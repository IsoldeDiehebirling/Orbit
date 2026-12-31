'use strict';
// Only synthetic bridge messages. Never open a real URL or write proxy settings.
const {launch,open,assert}=require('./prism-host.cjs');
(async()=>{
  const browser=await launch();
  try{
    const p=await open(browser,{width:1210,height:792,details:true,lease:'owned',mode:'global',freeze:true,write:false,timeout:5200});
    const ctrl=p.locator('.pc6-control'),panel=p.locator('#pmStatusPanel'),next=p.locator('.pc6-next');
    const meter=p.locator('.pm-delay77 .pm-meter');
    const frame=()=>p.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(()=>r()))));
    const update=async(phase,generation=2,extra={},session={})=>{
      await p.evaluate(({phase,generation,extra,session})=>{
        Object.assign(qa.s,session);
        qa.tick(1250);
        qa.s.networkRecovery={phase,generation,available:true,updatedAt:Date.now(),...extra};
        qa.update();
      },{phase,generation,extra,session});
      await frame();
    };
    const status=label=>p.waitForFunction(t=>document.querySelector('.pc6-label').textContent===t,label);
    const fresh=()=>p.waitForFunction(()=>/ms/.test(document.querySelector('.pm-delay77 .pm-meter').getAttribute('aria-label')));
    await p.evaluate(()=>qa.send({type:'windowState',compact:false,hidden:false,fullscreen:false,center:true}));
    await fresh();
    await update('waiting',2,{stage:'dhcp',attempt:2,waitMs:8000});
    await status('等待网络稳定');
    assert.match(await meter.getAttribute('aria-label'),/—/);
    await ctrl.click();
    assert.match(await panel.innerText(),/第 2\/3 次/);
    assert.equal(await next.isVisible(),false);
    await update('attention',2,{detail:'未能确认稳定的默认出口。请检查本地网络或稍后重试。'});
    assert.match(await panel.innerText(),/Wi-Fi/);
    await update('attention',2,{detail:'https://private.invalid/SECRET'});
    assert.doesNotMatch(await panel.innerText(),/SECRET/);
    await update('checking',3,{stage:'renew'});
    assert.match(await panel.innerText(),/刷新当前转发组件/);
    assert.equal(await next.isVisible(),false);
    await p.keyboard.press('Escape');
    await update('restored',3);
    await status('原线路 HTTPS 已通过');
    assert.match(await meter.getAttribute('aria-label'),/—/);
    await p.evaluate(()=>{qa.tick(100);qa.snap()});
    await fresh();
    await update('waiting',4,{stage:'listenerWait',attempt:2,waitMs:700});
    await ctrl.click();assert.match(await panel.innerText(),/再检查一次本机端口/);await p.keyboard.press('Escape');
    await update('paused',4,{reason:'suspend'});
    await status('等待网络唤醒');assert.equal(await p.locator('.pm-status').innerText(),'等待网络唤醒');
    await update('checking',4);
    await update('restored',5);
    await status('内核运行中');
    await update('checking',6);
    await update('restored',6,{updatedAt:1});
    await status('内核运行中');
    await update('attention',7);
    await status('网络待检查');
    await ctrl.focus();await p.keyboard.press('ArrowDown');
    assert.equal(await next.evaluate(b=>document.activeElement===b),true);
    await next.click();
    await p.waitForSelector('#pmCenter[open][data-section="health"]');
    await p.keyboard.press('Escape');
    await update('paused',7,{}, {lease:'recoverable'});
    await status('代理待恢复');
    await ctrl.click();
    assert.equal(await next.innerText(),'查看网络恢复');
    await next.click();
    await p.waitForSelector('#pmCenter[open][data-section="repair"]');
    await p.keyboard.press('Escape');
    await update('watching',8,{}, {lease:'external'});
    const local=async online=>{
      await p.evaluate(v=>{
        qa.tick(500);
        Object.defineProperty(navigator,'onLine',{value:v,configurable:true});
        dispatchEvent(new Event(v?'online':'offline'));
      },online);
      await frame();
    };
    await p.evaluate(()=>{qa.tick(100);qa.snap()});
    await fresh();
    await update('attention',9,{detail:'本机混合端口未响应，请检查内核。'});
    await status('网络待检查');
    await local(false);
    await status('本机可能离线');
    assert.match(await meter.getAttribute('aria-label'),/—/);
    await local(true);
    await status('内核运行中');
    assert.match(await meter.getAttribute('aria-label'),/—/);
    await p.evaluate(()=>{qa.tick(100);qa.snap()});
    await fresh();
    assert.deepEqual(await p.evaluate(()=>qa.calls.filter(c=>c.type==='client'&&
      !['inspectHandoff','nodes','state'].includes(c.action)).map(c=>c.action)),[]);
    assert.deepEqual(p.errors,[]);
    console.log('PASS recovery: link reset, waiting, fresh evidence, safe deep links, offline/online, no writes or implicit checks');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
