'use strict';
// Run against the complete renderer with a local synthetic native bridge.
const {start,setup}=require('./scenario.cjs'),assert=require('node:assert/strict'),path=require('node:path'),fs=require('node:fs');
const folder=path.join(__dirname,'..','build','transfer4');
fs.mkdirSync(folder,{recursive:true});
const fresh={name:'示例订阅',key:'a'.repeat(32),remote:true,canKeep:true,existing:false,duplicate:false};
const second={...fresh,key:'b'.repeat(32),name:'备用订阅'};
const rows=[fresh,second,{...fresh,key:'c'.repeat(32),existing:true},{...fresh,key:'d'.repeat(32),duplicate:true},
  {...fresh,key:'e'.repeat(32),remote:false,canKeep:false}];
const profile={name:'示例订阅',count:10,ready:10,link:true,autoUpdate:true,groups:1,choices:1,totalRules:0,
  audit:{remote:true,groupTotal:1,choiceTotal:1}};
async function check(browser,theme,daily){
  const {page:p,click,done,issues}=await setup(browser,{theme,width:1080,height:720,profile:false,run:false,manual:true,reducedMotion:'reduce'});
  const dialog=p.locator('#transferVergeDialog'),btn=dialog.locator('.tv-quick');
  const commands=()=>p.evaluate(()=>sim.queue.filter(m=>m.type==='client'&&/^(scan|preview|save)Verge$/.test(m.action)));
  const last=async()=> (await commands()).at(-1);
  const open=async()=>{
    const count=(await commands()).length;
    await click('launchAlt');assert.equal((await commands()).length,count);
    assert(await dialog.locator('.tv-daily input').isChecked());
    if(!daily)await dialog.locator('.tv-daily input').uncheck();
    await btn.click();assert.equal((await last()).action,'scanVerge');
    assert(await btn.isDisabled());
  };
  const deliver=async(data,ok=true,cancel=false)=>{
    const req=await last(),n=(await commands()).length;
    await p.evaluate(({req,data})=>{
      sim.state.busy=true;sim.state.operation=req.action;sim.update();
      if(data)sim.send({...data,requestId:req.requestId,epoch:sim.state.epoch});
    },{req,data});
    assert.equal((await commands()).length,n);
    if(cancel)await p.keyboard.press('Escape');
    await p.evaluate(()=>{sim.state.busy=false;sim.state.operation='';sim.update()});
    assert.equal((await commands()).length,n);
    await p.evaluate(({requestId,action,ok})=>sim.send({type:'clientResult',action,requestId,ok,message:ok?'成功':'校验失败'}),{...req,ok});
  };
  const scan=(list=rows,capacity=16)=>deliver({type:'vergeCatalog',ticket:'f'.repeat(32),rows:list,capacity,skipped:0});
  const result=(safe,extra={})=>({type:'vergePreview',ticket:'9'.repeat(32),quickSafe:safe,
    rows:[{...profile,autoUpdate:daily,...extra},{...profile,name:'备用订阅',autoUpdate:daily}]});
  const preview=async()=>{
    await scan();
    const req=await last();assert.equal(req.action,'previewVerge');
    assert.deepEqual(req.picks,[{key:fresh.key,link:true},{key:second.key,link:true}]);
    assert.equal(req.autoUpdate,daily||undefined);
    assert(req.confirmed);
  };
  const none=async()=>assert.equal((await commands()).filter(m=>m.action==='saveVerge').length,0);
  try{
    await click('launchAlt');assert.deepEqual(await commands(),[]);
    await dialog.screenshot({path:path.join(folder,'quick-'+theme+'.png'),animations:'disabled'});
    await btn.click();await scan([rows[2]]);
    assert.match(await dialog.innerText(),/无需重复迁移/);assert.equal((await last()).action,'scanVerge');
    await p.keyboard.press('Escape');
    await open();await scan(rows,1);assert.match(await dialog.innerText(),/剩余位置不足/);await p.keyboard.press('Escape');
    await open();await preview();await deliver(result(true),true,true);assert(!await dialog.count());await none();
    await open();await preview();await deliver(result(true),false);await none();
    assert.match(await dialog.innerText(),/校验失败/);await p.keyboard.press('Escape');
    await open();await preview();await deliver(result(false));await none();
    assert(await dialog.locator('.tv-accept').isEnabled());await p.keyboard.press('Escape');
    await open();await preview();await deliver(result(true,{skipped:1}));await none();
    assert.match(await dialog.innerText(),/需复查/);await p.keyboard.press('Escape');
    await open();await preview();await deliver(result(true));
    const save=await last();assert.equal(save.action,'saveVerge');assert.equal(save.ticket,'9'.repeat(32));
    assert.equal((await commands()).filter(m=>m.action==='saveVerge').length,1);
    assert(await dialog.locator('.tv-accept').isDisabled());await deliver(null);assert(!await dialog.count());
    assert.deepEqual(issues,[]);
    console.log('PASS quick migration',theme,'daily',daily,'deduplication, capacity, review, busy, cancel, failure and single save');
  }finally{await done()}
}
(async()=>{const b=await start();try{await check(b,'midnight',true);await check(b,'glacier',false)}finally{await b.close()}})()
  .catch(e=>{console.error(e);process.exitCode=1});

