'use strict';
// All WebView actions terminate at scenario.cjs's isolated message recorder.
const {strict:assert}=require('node:assert');
const {start,setup}=require('./scenario.cjs');
(async()=>{
  const browser=await start();
  try{
    const {page,click,id,done}=await setup(browser,{width:1120,height:740,manual:true,globe:false});
    await click('profilesNav');
    const btn=id('proxyWatch4');
    const update=patch=>page.evaluate(patch=>{
      Object.assign(window.sim.state,patch);window.sim.update();
    },patch);
    const actions=()=>page.evaluate(()=>window.sim.queue.filter(m=>m.action==='proxyWatch'));
    assert.equal(await btn.count(),1);
    assert.equal(await btn.isVisible(),false);
    await update({lease:'owned',engine:'native',proxyWatch:'ready'});
    await btn.waitFor({state:'visible'});
    assert.equal(await btn.getAttribute('aria-pressed'),'false');
    assert.equal(await btn.getAttribute('aria-haspopup'),'dialog');
    assert.equal(await btn.evaluate(b=>b.scrollWidth<=b.clientWidth+1),true);
    assert.equal(await btn.evaluate(b=>b.getBoundingClientRect().bottom<=document.getElementById('openVault4').getBoundingClientRect().top+1),true);
    assert.deepEqual(await actions(),[]);
    await btn.click();
    const [on]=await actions();
    assert.deepEqual(Object.keys(on).sort(),['action','enable','epoch','id','requestId','type']);
    assert.equal(on.enable,true);
    assert.equal(on.epoch,2);
    assert.equal(on.id,'synth');
    assert.ok(on.requestId>0);
    assert.equal(await btn.getAttribute('aria-pressed'),'false'); // native prompt, no optimistic state
    await update({proxyWatch:'armed',busy:true,operation:'tun',tun:{trialBusy:true}});
    assert.equal(await btn.getAttribute('aria-pressed'),'true');
    assert.equal(await btn.isEnabled(),true); // cancellation must remain available
    await btn.click();
    const [,off]=await actions();
    assert.equal(off.enable,false);
    assert.ok(off.requestId>on.requestId);
    await update({proxyWatch:'ready',busy:false,operation:''});
    assert.equal(await btn.isDisabled(),true);
    await update({proxyWatch:'repaired',tun:{active:false,trialBusy:false}});
    assert.match(await btn.innerText(),/已恢复一次/);
    assert.equal(await btn.getAttribute('aria-pressed'),'false');
    await update({proxyWatch:'stopped'});
    assert.match(await btn.innerText(),/已停止/);
    for(const patch of [{lease:'external'},{lease:'conflict'},{testing:true},{uncertain:true},{proxyWatch:''},{proxyWatch:'constructor'},{parallel:true}]){
      await update({lease:'owned',proxyWatch:'ready',testing:false,uncertain:false,parallel:false,...patch});
      assert.equal(await btn.isVisible(),false);
    }
    assert.equal((await actions()).length,2);
    const rescue=id('proxyRescue4');
    const requests=()=>page.evaluate(()=>window.sim.queue.filter(m=>m.action==='proxyRescue'));
    assert.equal(await rescue.count(),1);
    assert.equal(await rescue.isVisible(),false);
    await update({lease:'owned',engine:'native',parallel:false,proxyWatch:'ready',proxyRescue:'ready'});
    await rescue.waitFor({state:'visible'});
    assert.equal(await rescue.getAttribute('aria-pressed'),'false');
    assert.equal(await rescue.getAttribute('aria-haspopup'),'dialog');
    assert.deepEqual(await requests(),[]);
    await rescue.click();
    const [enable]=await requests();
    assert.deepEqual(Object.keys(enable).sort(),['action','enable','epoch','id','requestId','type']);
    assert.equal(enable.type,'client');
    assert.equal(enable.enable,true);
    assert.equal(enable.epoch,2);
    assert.equal(enable.id,'synth');
    assert.ok(enable.requestId>off.requestId);
    assert.equal(await rescue.getAttribute('aria-pressed'),'false');
    await update({proxyWatch:'armed',proxyRescue:'armed',busy:true,uncertain:true,tun:{trialBusy:true}});
    assert.equal(await rescue.isEnabled(),true);
    assert.equal(await rescue.getAttribute('aria-pressed'),'true');
    await rescue.click();
    const [,cancel]=await requests();
    assert.equal(cancel.enable,false);
    assert.ok(cancel.requestId>enable.requestId);
    assert.equal((await actions()).length,2);
    await update({proxyRescue:'stopped',uncertain:false,busy:false});
    assert.equal(await rescue.isDisabled(),true);
    assert.match(await rescue.innerText(),/已停止/);
    await update({tun:{active:false,trialBusy:false},proxyRescue:'previous',localExitTicket:'a'.repeat(32)});
    await rescue.click();
    assert.match(await page.locator('body').innerText(),/退出时停用旧代理/);
    assert.equal((await requests()).length,2);
    assert.equal(await page.evaluate(()=>window.sim.queue.some(m=>m.action==='retireLocal')),false);
    await update({localExitTicket:''});
    await rescue.click();
    assert.match(await page.locator('body').innerText(),/为保留原设置/);
    assert.equal((await requests()).length,2);
    await update({proxyRescue:'ready',standby:{enabled:false,reason:'ready',phase:'off',choices:[]}});
    for(const [width,height] of [[1120,740],[980,640]]){
      await page.setViewportSize({width,height});
      assert.equal(await rescue.evaluate(b=>{
        const box=id=>document.getElementById(id).getBoundingClientRect();
        return b.scrollWidth<=b.clientWidth+1&&box('standby4').bottom<=box('proxyWatch4').top+1&&
          box('profileList').height>40&&box('proxyWatch4').bottom<=box('proxyRescue4').top+1.5&&
          box('proxyRescue4').bottom<=box('openVault4').top+1&&box('openVault4').bottom<=innerHeight;
      }),true);
    }
    for(const patch of [{lease:'external'},{lease:'conflict'},{testing:true},{uncertain:true},{proxyRescue:''},
      {proxyRescue:'constructor'},{parallel:true},{engine:'compat'}]){
      await update({lease:'owned',engine:'native',proxyRescue:'ready',testing:false,uncertain:false,parallel:false,...patch});
      assert.equal(await rescue.isVisible(),false);
    }
    assert.equal((await requests()).length,2);
    await update({lease:'owned',engine:'native',testing:false,uncertain:false,parallel:false,
      proxyWatch:'handoff',canWatchClashExit:true,localExitTicket:'a'.repeat(32)});
    assert.equal(await btn.getAttribute('aria-pressed'),'true');
    assert.match(await btn.innerText(),/退出保护/);
    await btn.click();
    assert.equal((await actions()).at(-1).enable,false);
    await update({proxyWatch:'ready'});
    const choose=async()=>{await click('systemProxy');await click('clRetireLocal')};
    await choose();
    const box=id('clWatchClashExit');
    assert.equal(await box.isChecked(),false);
    await box.check();
    await click('clCancel');
    await choose();
    assert.equal(await box.isChecked(),false);
    assert.match(await id('clQuestion').innerText(),/3 分钟[\s\S]*可能短暂直连或离线/);
    await box.check();
    assert.equal(await box.evaluate(b=>b.getBoundingClientRect().bottom<innerHeight),true);
    await click('clAccept');
    const sent=await page.evaluate(()=>window.sim.queue.filter(m=>m.action==='retireLocal'));
    assert.equal(sent.length,1);
    assert.deepEqual(sent[0],{type:'client',action:'retireLocal',epoch:2,id:'synth',confirmed:true,
        ticket:'a'.repeat(32),watchClashExit:true});
    await done();
    console.log('PASS proxy watch and rescue UI: distinct consent, cancellation, stale state and compact layout');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
