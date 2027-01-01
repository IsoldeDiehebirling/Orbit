'use strict';
// No real WebView bridge, no real processes and no host network routes.
const {launch,open,connectionOption,assert,path,qa}=require('./prism-host.cjs');
(async()=>{
 const b=await launch(),baseline=process.argv.includes('--baseline');
 try{
   const p=await open(b,{width:1160,height:720,lease:'external',mode:'global',write:false,dark:true,timeout:5500});
   const extKey='1'.repeat(32),offKey='2'.repeat(32),ticket='3'.repeat(32);
   const ext={lease:'external',proxyReview:{name:'Clash Verge',local:true,port:7897,ready:true,canWaitExit:true},takeoverKey:extKey};
   const off={lease:'off',proxyReview:{ready:true,local:false,port:0},takeoverKey:offKey};
   const fixture=await p.evaluate(()=>({profileId:qa.s.profileId,selected:qa.s.selected,port:qa.s.port,epoch:qa.s.epoch}));
   const update=fields=>p.evaluate(fields=>{Object.assign(qa.s,fields);qa.update()},fields);
   const post=m=>p.evaluate(m=>qa.send(m),m);
   const yes=p.locator('#clAccept'),no=p.locator('#clCancel'),card=p.locator('#clientDialog'),status=p.locator('.cl-handoff-status');
   const count=()=>p.evaluate(()=>qa.calls.filter(m=>m.action==='takeover').length);
   const stateCalls=()=>p.evaluate(()=>qa.calls.filter(m=>m.type==='client'&&m.action==='state').length);
   const reply=(id,phase='ready',extra={})=>post({type:'clashExitResult',requestId:id,phase,...(phase==='ready'?{exitTicket:ticket,offKey}:{}),...extra});
   const ready=id=>({requestId:id,offKey,exitTicket:ticket,remainingMs:110000});
   const start=async(wait=true)=>{
     await update({...fixture,...ext,mode:'global',exitReview:null,busy:false,uncertain:false,pending:false,changedProfile:false});
     await connectionOption(p,'.pm-system .pm-switch');
     const prepare=p.locator('.cl-wait-exit');
     await prepare.click();
     const id=await p.evaluate(()=>qa.calls.filter(m=>m.type==='clashExit'&&m.action==='prepare').at(-1).requestId);
     if(wait)await reply(id,'waiting');
     assert(await yes.isDisabled());
     return id;
   };
   const disabled=async reason=>{assert(await yes.isDisabled(),reason);assert.equal(await count(),0)};
   const enabled=async reason=>{assert(await yes.isEnabled(),reason);assert.equal(await yes.innerText(),'连接星轨');assert.equal(await count(),0)};
   const closed=async()=>{await no.click();assert.equal(await count(),0)};
   const record=async key=>{
     await p.waitForTimeout(240);
     await card.screenshot({path:path.join(qa,key+'.png')});
     assert(!await p.locator('#clQuestion').evaluate(el=>el.scrollWidth>el.clientWidth+2));
   };
   // Simulate desktop changes while Clash held the foreground. The shell
   // can finish the exit proof before a matching, usable state is rendered.
   let id=await start(),calls=await stateCalls();
   await reply(id);
   await disabled('no matching clientState yet');
   if(!baseline){await record('exit21-sync');assert((await stateCalls())-calls<=2)}
   await update({...off,exitReview:ready(id)});
   if(baseline){
     assert(await yes.isDisabled());assert.match(await status.innerText(),/需要重新检查/);
     await record('exit20-delayed');
     console.log('REPRO ready before off snapshot: '+await status.innerText());
   }else await enabled('ready before state');
   await closed();
   id=await start();
   await update({...off,proxyReview:{ready:false,reason:'正在更新'}});
   await reply(id);
   await disabled('unsettled snapshot');
   await update({...off,exitReview:ready(id)});
   if(baseline){
     assert(await yes.isDisabled());assert.match(await status.innerText(),/需要重新检查/);
     console.log('REPRO temporary unavailable review: '+await status.innerText());
   }else await enabled('later matching snapshot');
   await closed();
   id=await start();await update({...off,exitReview:ready(id)});
   if(baseline){
     assert(await yes.isDisabled());console.log('REPRO missing final message: '+await status.innerText());return;
   }
   await enabled('self-contained state without separate wakeup');
   await reply(id);await reply(id,'waiting');await enabled('old duplicate phases');
   await update({busy:true});await disabled('busy disables submission');
   await update({busy:false});await enabled('busy settles');
   await update({...ext,exitReview:null});await disabled('original returned');
   await update({...off,exitReview:ready(id)});await disabled('must not re-enable after a real reversal');
   await closed();
   id=await start(false);await update({...off,exitReview:ready(id)});await reply(id,'waiting');
   await enabled('snapshot and delayed waiting result');await closed();
   id=await start();await reply(id-1);await update({...off,exitReview:ready(id-1)});await disabled('old window');
   await closed();
   // A partial State() that started while the lease was external may still
   // contain its old marker. It must not poison the following verified off.
   id=await start();await update({...off,takeoverKey:extKey,proxyReview:{ready:false}});
   await reply(id);await disabled('old key during incomplete render');
   await update({...off,exitReview:ready(id)});await enabled('new key after incomplete render');
   await post({type:'clientState',state:{...fixture,...ext,sequence:1,running:true}});
   await enabled('stale lower sequence');await closed();
   id=await start();
   await p.evaluate(a=>{Object.assign(qa.s,a);window.dispatchEvent(new Event('focus'))},{...off,exitReview:ready(id)});
   await enabled('on return to foreground after missing both messages');await closed();
   calls=await stateCalls();
   await p.evaluate(()=>window.dispatchEvent(new Event('focus')));
   assert.equal(await stateCalls(),calls,'no listener after close');
   id=await start();await reply(id);
   await update({...off,exitReview:null});
   await disabled('unpaired off state');
   await p.keyboard.press('Enter');await disabled('keyboard cannot submit without receipt');
   await update({...off,exitReview:ready(id)});await enabled('delayed paired key');
   await reply(id,'ready',{exitTicket:'4'.repeat(32)});await disabled('changed ticket');
   await update({...off,exitReview:ready(id)});await disabled('old ticket cannot revive');await closed();
   id=await start();await update({...off,exitReview:{...ready(id),remainingMs:-1}});await disabled('bad clock');await closed();
   id=await start();await update({...off,exitReview:{...ready(id),exitTicket:'x'}});await disabled('bad ticket');await closed();
   for(const fields of [{mode:'rule'},{port:17898},{selected:'different'},{pending:true},{uncertain:true},
                         {lease:'conflict'},{takeoverKey:'4'.repeat(32)}]){
     id=await start();await update({...off,exitReview:ready(id)});await enabled('valid first');
     await update(fields);await disabled('mismatch '+JSON.stringify(fields));
     await update({...fixture,...off,mode:'global',pending:false,uncertain:false,exitReview:ready(id)});
     await disabled('cannot revive an invalidated review');await closed();
   }
   for(const phase of ['changed','expired','unavailable','cancelled']){
     id=await start();await reply(id,phase);await reply(id);await update({...off,exitReview:ready(id)});
     await disabled('late success after '+phase);await closed();
   }
   id=await start();await update({...off,exitReview:{...ready(id),remainingMs:250}});
   await p.waitForTimeout(410);await disabled('native deadline');await reply(id);await disabled('expired replay');await closed();
   id=await start();await reply(id);await update({...off,exitReview:ready(id)});
   await enabled('valid handoff');await record('exit21-confirmed');
   await yes.click();
   const commands=await p.evaluate(()=>qa.calls.filter(m=>m.action==='takeover'));
   assert.equal(commands.length,1);assert.equal(commands[0].exitTicket,ticket);assert.equal(commands[0].takeoverKey,offKey);
   assert.equal(commands[0].lease,'off');assert.equal(Object.keys(commands[0]).length,10);
   console.log('PASS ordering, interim states, self-contained delivery, expiry, stale windows, reversals, native revalidation and one foreground click');
 }finally{await b.close()}
})().catch(err=>{console.error(err);process.exitCode=1});
