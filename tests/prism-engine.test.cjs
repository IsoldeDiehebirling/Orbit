'use strict';
// Simulated state and a local intercepted WebView bridge only. No network or installed client.
const {launch,open,click,assert,fs,path}=require('./prism-host.cjs');
const dest=path.resolve(__dirname,'../build/engine-ui');
(async()=>{
 const browser=await launch();
 try{
   const p=await open(browser,{width:1480,height:950,timeout:9000,state:'idle',write:true,freeze:true,lease:'external'});
   const set=values=>p.evaluate(async values=>{
     Object.assign(qa.s,values);qa.update();await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)));
   },values);
   const shots=!!process.env.ORBIT_ENGINE_SHOTS;
   const capture=async name=>{
     if(!shots)return;
     fs.mkdirSync(dest,{recursive:true});
     await p.waitForTimeout(350);
     await p.screenshot({path:path.join(dest,name+'.png')});
   };
   const q=x=>p.locator('.pm-screen '+x);
   const btn=k=>q('.pe-option[data-engine="'+k+'"]'),selected=()=>q('.pe-option[aria-pressed=true]').getAttribute('data-engine');
   const requests=()=>p.evaluate(()=>qa.calls.filter(m=>m.action==='engineChoice'));
   const refresh=()=>p.evaluate(()=>qa.send({type:'windowState',hidden:false,compact:false,fullscreen:false,
    storage:true,center:true,localCheck:true,appUpdates:true,appTraffic:true,ruleLab:true,profileCompare:true,independence:true,lineCheck:true}));
   await refresh();await click(p,'settings');assert.equal(await q('.pe-card').count(),0);
   await set({engineChoice:'native',engineActive:'',mihomoAvailable:true,engineEligible:true,engineHint:''});
   await q('.pe-card').waitFor();assert.equal(await selected(),'native');
   const checkSections=async()=>assert.deepEqual(await q('.pa-column').evaluateAll(cols=>cols.flatMap(c=>[...c.querySelectorAll(':scope > .pa-block:not([hidden])')].filter((e,i,a)=>i>0&&e.getBoundingClientRect().top<a[i-1].getBoundingClientRect().bottom).map(e=>e.firstChild.textContent))),[],'sections must not overlap');
   await checkSections();await capture('desktop-light');
   await btn('native').click();assert.deepEqual(await requests(),[]);
   await btn('native').focus();await p.keyboard.press('ArrowRight');assert.ok(await btn('auto').evaluate(el=>el===document.activeElement));
   await p.keyboard.press('Enter');
   const first=await requests();assert.equal(first.length,1);
   assert.deepEqual([first[0].choice,first[0].previous,first[0].confirmed],['auto','native',true]);
   assert.equal(await selected(),'native','selection waits for native state');
   await set({engineChoice:'auto'});assert.equal(await selected(),'auto');
   await btn('mihomo').click();assert.equal((await requests())[1].choice,'mihomo');
   await set({engineChoice:'mihomo'});assert.equal(await selected(),'mihomo');
   await q('[data-color=dark]').click();
   await checkSections();await capture('desktop-dark');
   await set({running:true,engineActive:'mihomo',profileId:'qa0',port:17897,selected:'[高级] 美国 03',lease:'owned',status:'running'});
   assert.match(await q('.pe-title').innerText(),/当前使用 Mihomo/);
   assert.match(await q('.pe-state').innerText(),/规则和全局模式可直接切换/);
   assert.match(await q('.pe-hint').innerText(),/域名或 IP/);
   await set({engineHint:'正在恢复转发组件。'});assert.match(await q('.pe-note').innerText(),/恢复转发/);
   await set({engineHint:''});assert.ok(await q('.pe-note').isHidden());
   assert.equal(await q('.pe-option[aria-disabled=true]').count(),3);
   await btn('native').focus();await p.keyboard.press('Enter');assert.equal((await requests()).length,2);
   await set({engineChoice:'auto',engineActive:'native',engineHint:'Mihomo 暂不支持此策略组中的直连分支。'});
   assert.match(await q('.pe-hint').innerText(),/直连分支/);
   await set({running:false,engineChoice:'mihomo',engineActive:'',profileId:'',port:0,lease:'external',status:'stopped',mihomoAvailable:false,engineEligible:false,engineHint:'未找到通过验证的 Mihomo 组件。'});
   assert.equal(await btn('mihomo').getAttribute('aria-disabled'),'true');
   assert.match(await q('.pe-title').innerText(),/暂不可用/);assert.ok(await q('.pe-note').isVisible());
   await btn('native').click();assert.equal((await requests())[2].previous,'mihomo');
   await set({engineChoice:'native',mihomoAvailable:true,engineHint:'请先选择规则或全局模式。'});
   await btn('mihomo').focus();await p.keyboard.press('Enter');assert.equal((await requests()).length,3);
   await set({engineEligible:true,engineHint:'',busy:true});assert.equal(await q('.pe-option[aria-disabled=true]').count(),3);
   await set({busy:false,engineChoice:'auto'});
   const search=q('.pa-in');await search.fill('miHoMo');
   await search.press('Enter');assert.ok(await btn('auto').evaluate(el=>el===document.activeElement));
   assert.equal((await requests()).length,3);
   await search.fill('转发内核');assert.ok(await q('.pe-card').isVisible());
   await search.fill('不存在的条目');assert.ok(await q('.pe-card').isHidden());
   await search.fill('');await q('.pa-scope[data-scope="all"]').click();
   await p.emulateMedia({reducedMotion:'reduce'});
   for(const width of [320,360,390,412,470,680,830,1024,1200,1350,1480,1920]){
     await p.setViewportSize({width,height:775});
     await p.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))));
     const over=await q('.pe-card').evaluate(card=>[card,...card.querySelectorAll('*')].filter(e=>e.clientWidth&&e.scrollWidth>e.clientWidth+1).map(e=>e.className));
     assert.deepEqual(over,[],'overflow '+width+' '+over);
     await checkSections();if(width===390){await q('.pa-scope[data-scope="network"]').click();await capture('narrow-auto');await q('.pa-scope[data-scope="all"]').click()}
   }
   await set({engineEligible:false,engineChoice:'mihomo',engineHint:'<img src=bad> 测试提示'});
   assert.equal(await q('.pe-note img').count(),0);
   await p.emulateMedia({forcedColors:'active'});assert.ok(await btn('native').isVisible());
   assert.ok(!await p.evaluate(()=>qa.calls.some(m=>m.type==='client'&&['takeover','start','stop','mode'].includes(m.action))));
   assert.deepEqual(p.errors,[]);
   console.log('PASS 7.1 engine, native confirmation, unsupported, safe busy/running state, dark, light, search, keyboard, forced colors, 12 sizes');
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
