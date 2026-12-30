'use strict';
const {launch,open,click,assert,path,fs}=require('./prism-host.cjs');
(async()=>{
 const b=await launch();
 try{
  const p=await open(b,{width:1344,height:868,freeze:true,write:true,timeout:6000,mode:'rule',lease:'external'});
  const q=sel=>p.locator(sel),tap=sel=>q(sel).first().click(),box=q('dialog.pm-smart');
  const shot=async name=>{
   if(!process.env.ORBIT_TREND_SHOTS)return;
   const dir=path.join(__dirname,'..','build','ops66');fs.mkdirSync(dir,{recursive:true});
   await p.waitForTimeout(320);await box.screenshot({path:path.join(dir,name+'.png')});
  };
  await p.evaluate(()=>{
    qa.s.qualityScoped=true;qa.update();
    qa.send({type:'qualityKeys',id:qa.s.profileId,epoch:qa.s.epoch,entries:qa.rows[0].map((r,i)=>({name:r.name,key:(i+1).toString(16).padStart(32,'a')}))});
    for(const n of [140,115,132,91,108,174,152,0,121,92,82,97]){
      qa.tick(300000);qa.rows[0][0].delay=n;qa.snap();
    }
    qa.tick(40000);qa.rows[0][0].delay=86;qa.snap();
  });
  await click(p,'smart');await tap('[data-tab=trend]');
  await q('.sm-qt-slot').first().waitFor();
  assert.equal(await q('.sm-qt-slot').count(),12);
  assert.equal(await q('.sm-qt-slot[data-kind=fail]').count(),1);
  await shot('trend-day');
  await tap('.sm-qt-slot[data-kind=fail]');assert.match(await q('.sm-qt-inspect').innerText(),/全部未通过/);
  await p.keyboard.press('ArrowRight');assert.match(await q('.sm-qt-inspect').innerText(),/121 ms/);
  for(const [width,height] of [[900,600],[680,550],[540,600],[390,844],[360,625],[320,525]]){
    await p.setViewportSize({width,height});
    if(width===390)await shot('trend-narrow');
    const bad=await box.evaluate(d=>[...d.querySelectorAll('.sm-body,.sm-tabs,.sm-foot,.sm-qt-chart,.sm-qt-graph,.sm-qt-metric,.sm-qt-inspect,.sm-qt-bar,.sm-qt-periods,.sm-tab')].filter(e=>e.scrollWidth>e.clientWidth+2).map(e=>[e.className,e.scrollWidth,e.clientWidth]));
    assert.deepEqual(bad,[],width+' '+JSON.stringify(bad));
  }
  await p.setViewportSize({width:1280,height:850});await tap('[data-hours="6"]');
  assert.ok(await q('.sm-qt-slot[data-kind=empty]').count()>=9);
  await tap('[data-hours="24"]');await q('.sm-qt-menu').selectOption({index:1});
  assert.match(await q('.sm-qt-menu option:checked').innerText(),/香港/);
  await tap('[data-hours="1"]');await p.keyboard.press('Escape');await box.waitFor({state:'hidden'});
  await click(p,'theme');await p.waitForTimeout(550);await click(p,'hub');
  await tap('.ph-launch[data-act=trend]');await q('.sm-qt-slot').first().waitFor();await shot('trend-night');
  await p.evaluate(()=>{qa.send({type:'qualityKeys',id:qa.s.profileId,epoch:qa.s.epoch,entries:[]});qa.update()});
  await q('.sm-qt-empty').waitFor();
  assert.equal(await q('.sm-qt-slot').count(),0);
  await p.evaluate(()=>{qa.s.private=true;qa.update()});await box.waitFor({state:'hidden'});
  assert.deepEqual(await p.evaluate(()=>qa.calls.filter(m=>m.type==='lineCheck'||m.type==='standby'||m.type==='client'&&['pick','probe','takeover','restore'].includes(m.action))),[]);
  assert.deepEqual(p.errors,[]);console.log('PASS local trend, keyboard, layout, periods, source changes, privacy and no mutations');
 }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
