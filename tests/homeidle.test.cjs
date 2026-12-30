'use strict';
// Authorize eventual view retirement for reconstructible pages only.
// A non-host controller never offers this handshake; also exercise it with
// deliberately misplaced positive tokens as a regression guard.
const {start,setup,enterProfessional}=require('./scenario.cjs'),assert=require('node:assert/strict');
async function run(browser,parallel){
  const {page:p,click,key,id,done}=await setup(browser,{hostOnly:true,parallel,run:false,profile:false,globe:false,manual:true});
  const park=async(want,reason)=>{
    const reply=await p.evaluate(()=>{
      const before=sim.queue.length;
      sim.send({type:'windowState',hidden:true,lowMemory:true,compact:false,fullscreen:false,sleepToken:++window.ticket});
      const q=sim.queue.slice(before).filter(m=>m.action==='sleepReady');
      sim.window(false);
      return q;
    });
    assert.equal(reply.length,1,reason);
    assert.equal(reply[0].canPark,want,reason);
    if(want)await p.waitForSelector('#earth[data-ready]');
    else assert.equal(await p.locator('#shell.low-memory').count(),0);
  };
  await p.evaluate(()=>{window.ticket=0});
  await park(true,'idle');
  await click('launchStars');await p.locator('.ob-explore').click();await p.locator('.wm-from').click();
  await park(true,'closing an ephemeral session discards temporary data');
  assert.equal(await id('observerDialog').count(),0);
  await click('launchOrigin');await id('city').fill('青岛');
  await park(false,'unsaved origin');
  assert.equal(await id('city').inputValue(),'青岛');
  await id('city').focus();await key('Enter');
  await click('saveOrigin');await id('mapEditor').waitFor({state:'hidden'});
  assert.match(await id('launchOrigin').textContent(),/青岛/);
  await park(true,'written origin');
  await p.evaluate(()=>{window.previous=localStorage.getItem('orbit.origin.v1');localStorage.removeItem('orbit.origin.v1')});
  await park(false,'unavailable saved origin');
  await p.evaluate(()=>localStorage.setItem('orbit.origin.v1',previous));
  await click('launchMain');await id('policyDialog').waitFor();await park(false,'policy demo');
  await key('Escape');await click('profilesNav');await park(false,'profiles');
  await click('overview');await enterProfessional(p);await park(true,'home after returning from another tab');
  await click('options');await id('drawer').waitFor();await park(false,'settings');
  await key('Escape');
  const commands=await p.evaluate(()=>{
    const index=sim.queue.length;
    for(const sleepToken of [0,-1,2.5,'7',null,9007199254740992])sim.send({type:'windowState',hidden:true,lowMemory:true,sleepToken});
    sim.send({type:'windowState',hidden:true,lowMemory:false,sleepToken:7});
    sim.send({type:'windowState',hidden:false,lowMemory:true,sleepToken:8});
    return sim.queue.slice(index).filter(m=>m.action==='sleepReady');
  });
  assert.deepEqual(commands,[]);
  await done();console.log('PASS empty home, dismissed lesson, edits, settings, profiles, saved origin, refused stale storage and malformed offers',parallel?'viewer':'normal');
}
async function profiles(browser,run){
  const {page:p,click,key,id,done}=await setup(browser,{run,manual:true,globe:false,size:128});
  const native=()=>p.evaluate(()=>{sim.state.engine='native';sim.update()});
  const settle=()=>p.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))));
  const unfocus=()=>id('profilesNav').focus();
  let token=10;
  const park=async(want,reason,{capability=true,during=null,ticket=++token}={})=>{
    await p.evaluate(()=>sim.send({type:'windowState',hidden:true,lowMemory:false,sleepToken:0}));
    if(during)await during();
    const replies=await p.evaluate(({ticket,capability})=>{
      const at=sim.queue.length;
      sim.send({type:'windowState',hidden:true,lowMemory:true,sleepToken:ticket,profileRest:capability,mapRest:true});
      const result=sim.queue.slice(at).filter(m=>m.action==='sleepReady');
      sim.window(false);
      return result;
    },{ticket,capability});
    // No subscription ID, search, test result, token from a dialog or other state may cross the bridge.
    assert.deepEqual(replies,[{type:'window',action:'sleepReady',sleepToken:ticket,canPark:false,
      ...(want?{profileRest:'profiles'}:{})}],reason);
    assert(await id('profilesPage').isVisible(),reason);
  };
  await native();await click('profilesNav');await p.waitForSelector('#clNodeList .cl-node');
  await park(true,'default profile');
  await park(false,'old host',{capability:false});
  await park(false,'invalid capability',{capability:'true'});
  await park(false,'token outside native range',{ticket:2147483648});
  await p.evaluate(()=>{sim.state.profiles.push({...sim.card,id:'second',name:'第二份样例'});sim.update()});
  await p.locator('#profileList [data-id=second]').click();await unfocus();
  await park(false,'alternate profile');
  assert.equal(await p.locator('#profileList [aria-pressed=true]').getAttribute('data-id'),'second');
  await p.locator('#profileList [data-id=synth]').click();await unfocus();
  await park(true,'back to the saved selection');
  if(!run){await done();console.log('PASS idle native profile eligibility and alternate selection');return}
  for(const [name,value,initial] of [['quickRegion','JP',''],['quickSort','name','source'],['testSite','github','cloudflare']]){
    await id(name).selectOption(value);await unfocus();await park(false,name);
    assert.equal(await id(name).inputValue(),value);await id(name).selectOption(initial);
  }
  await id('quickFilter').fill('日本');await unfocus();await park(false,'search');
  assert.equal(await id('quickFilter').inputValue(),'日本');
  await id('quickFilter').fill('');await park(false,'focused empty input');await unfocus();
  await id('quickFilter').dispatchEvent('compositionstart');await park(false,'composing text');
  await id('quickFilter').dispatchEvent('compositionend');
  await id('quickFilter').evaluate(el=>{el.value='待输入'});
  await park(false,'uncommitted DOM input');assert.equal(await id('quickFilter').inputValue(),'待输入');
  await id('quickFilter').evaluate(el=>{el.value=''});
  await id('clNodeList').evaluate(el=>{el.scrollTop=360});await settle();
  await park(false,'scroll position');assert((await id('clNodeList').evaluate(el=>el.scrollTop))>300);
  await id('clNodeList').evaluate(el=>{el.scrollTop=0});await settle();
  await id('profileName').evaluate(el=>getSelection().selectAllChildren(el));await park(false,'text selection');
  await p.evaluate(()=>getSelection().removeAllRanges());
  await park(true,'default controls restored');
  await click('editNetwork');await id('clientRules').fill('sample.invalid DIRECT');
  await park(false,'network editor');
  assert.equal(await id('clientRules').inputValue(),'sample.invalid DIRECT');await key('Escape');
  await click('addProfile');
  await park(false,'an import dialog dismissed by existing privacy cleanup',{during:async()=>{
    assert(!(await id('clientDialog').isVisible()));await unfocus();
  }});
  await park(true,'a new hide interval can qualify again');
  for(const field of ['private','busy','uncertain','pending','changedProfile']){
    await p.evaluate(field=>{sim.state[field]=true;sim.update()},field);
    await park(false,field);
    await p.evaluate(field=>{sim.state[field]=false;sim.update()},field);
  }
  await park(false,'session changed while hidden',{during:()=>p.evaluate(()=>{sim.state.epoch++;sim.update()})});
  await unfocus();await park(true,'next stable session');
  await p.locator('#clNodeList .cl-test').first().click();await unfocus();await park(false,'test in progress');
  await p.evaluate(()=>{
    const m=sim.queue.findLast(x=>x.action==='nodeTest');
    sim.send({...m,type:'nodeTest',error:'',delay:86});
  });
  await park(false,'test reading is still local');
  await p.reload();await enterProfessional(p);await p.waitForSelector('body.has-client');await native();
  await p.evaluate(()=>sim.send({type:'clientNavigate',page:'profiles'}));
  await p.waitForSelector('#clNodeList .cl-node.cl-current');
  assert.equal(await p.locator('#profileList [aria-pressed=true]').getAttribute('data-id'),'synth');
  assert.equal(await p.locator('#clNodeList .cl-node').first().getAttribute('aria-setsize'),'128');
  assert.equal(await p.locator('#clNodeList .cl-current').getAttribute('data-name'),'[高级] 美国 03');
  await park(true,'fresh page restored from client state');
  await done();console.log('PASS native profile restoration, privacy, input, selection, filters, scroll, editors, tests, stale sessions and exact replies');
}
(async()=>{
  const b=await start();
  try{
    await run(b,false);await run(b,true);
    await profiles(b,false);await profiles(b,true);
    const h=await setup(b,{run:true,manual:true,globe:false});
    const result=await h.page.evaluate(()=>{
      sim.send({type:'windowState',hidden:true,lowMemory:true,sleepToken:91});
      return sim.queue.find(m=>m.action==='sleepReady').canPark;
    });
    assert.equal(result,false);await h.done();console.log('PASS engine-capable page denied retirement');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
