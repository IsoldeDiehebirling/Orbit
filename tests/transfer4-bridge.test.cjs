'use strict';
// Full Orbit page with the same local-only synthetic WebView transport as the
// other renderer tests. No user profiles, installed controller or real engine.
const {start,setup}=require('./scenario.cjs'),assert=require('node:assert/strict'),path=require('node:path'),fs=require('node:fs');
const folder=path.join(__dirname,'..','build','transfer4');
fs.mkdirSync(folder,{recursive:true});
const listing='a'.repeat(32),preview='b'.repeat(32),key='c'.repeat(32);
const actions=['scanVerge','previewVerge','saveVerge','discard'];
async function pageRun(b,theme,width,height){
  const {page:p,click,done,issues}=await setup(b,{theme,width,height,run:false,profile:false,manual:true,reducedMotion:'reduce'});
  const d=p.locator('#transferVergeDialog'),ok=d.locator('.tv-accept');
  const queue=()=>p.evaluate(actions=>sim.queue.filter(m=>m.type==='client'&&actions.includes(m.action)),actions);
  const last=async()=> (await queue()).at(-1);
  const reply=async (type,request,ticket,rows)=>{
    await p.evaluate(({type,request,ticket,rows})=>{
      sim.state.busy=true;sim.state.operation=request.action;sim.update();
      if(type)sim.send({type,requestId:request.requestId,epoch:sim.state.epoch,ticket,rows,capacity:16,skipped:0});
      if(request.action==='saveVerge'){
        sim.state.profiles=[sim.card];sim.state.preferred=sim.card.id;
      }
      sim.state.busy=false;sim.state.operation='';sim.update();
      sim.send({type:'clientResult',action:request.action,requestId:request.requestId,ok:true,message:'已完成本地校验'});
    },{type,request,ticket,rows});
  };
  const browse=async()=>{
    assert(await d.isVisible());
    await ok.click();
    const scan=await last();
    assert.deepEqual(Object.keys(scan).sort(),['action','confirmed','epoch','requestId','type']);
    assert.equal(scan.action,'scanVerge');assert(scan.confirmed);
    await reply('vergeCatalog',scan,listing,[{name:'星轨 · 合成配置',key,remote:true,canKeep:true,active:true}]);
    await d.locator('.tv-pick input').click();
    assert(!await d.locator('.tv-link input').isChecked());
    await ok.click();
    const read=await last();
    assert.deepEqual(read.picks,[{key,link:false}]);assert.equal(read.ticket,listing);
    assert.equal(read.action,'previewVerge');assert(read.confirmed);
    return read;
  };
  const view=async req=>{
    await reply('vergePreview',req,preview,[{name:'星轨 · 合成配置',count:40,groups:4,choices:1,link:false}]);
    assert.equal(await d.locator('.tv-review').count(),1);
  };
  try{
    assert.deepEqual(await queue(),[]);
    await click('launchAlt');assert.deepEqual(await queue(),[]);
    await view(await browse());
    await p.evaluate(()=>sim.window(true));
    assert(!await d.count());assert.equal((await last()).ticket,preview);assert.equal((await last()).action,'discard');
    await p.evaluate(()=>sim.window(false));
    await click('profilesNav');
    await click('emptyVerge');
    const pending=await browse();
    await p.evaluate(()=>sim.window(true));
    assert(!await d.count());assert.equal((await last()).ticket,listing);
    await reply('vergePreview',pending,preview,[{name:'离线样例',count:40,link:false}]);
    assert(!await d.count());assert.equal((await last()).ticket,preview);
    await p.evaluate(()=>sim.window(false));
    await click('transferVerge');await view(await browse());
    await p.screenshot({path:path.join(folder,'integrated-'+width+'.png'),animations:'disabled'});
    await ok.click();
    const save=await last();
    assert.equal(save.action,'saveVerge');assert.equal(save.ticket,preview);
    assert.deepEqual(Object.keys(save).sort(),['action','confirmed','epoch','requestId','ticket','type']);
    await reply(null,save,null,[]);
    assert(!await d.count());
    assert.equal(await p.locator('#profileCount').innerText(),'1');
    assert.equal((await queue()).filter(m=>m.action==='saveVerge').length,1);
    await click('transferVerge');await d.locator('.tv-alt').click();
    assert(await p.locator('#clImport').isVisible());
    assert(await p.locator('#clientDialog').isVisible());
    assert.deepEqual(issues,[]);
  }finally{await done()}
  console.log('PASS full app',theme,width,height,'home and library entry, stale preview, hide, recovery and single save');
}
(async()=>{
  const b=await start();
  try {
    await pageRun(b,'midnight',1280,800);
    await pageRun(b,'glacier',980,560);
  }finally{await b.close()}
})().catch(e=>{console.error(e.stack);process.exitCode=1});

