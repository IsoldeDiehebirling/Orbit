'use strict';
// In-process test bridge only. Each byte count below is an explicit fixture;
// no local process information or real controller endpoint is inspected.
const {launch,open,click,assert}=require('./prism-host.cjs');
const selector='#o5prism dialog.pm-apptraffic',api='appTraffic',MiB=1048576;
const row=(id,name,values)=>({id,name,directDown:0,directUp:0,proxyDown:0,proxyUp:0,
  directTcp:0,directUdp:0,proxyTcp:0,proxyUdp:0,viaSelect:0,...values});
const enabled=(p,flags={})=>p.evaluate(flags=>qa.send({
  type:'windowState',appTraffic:true,compact:false,fullscreen:false,hidden:false,...flags
}),flags);
const reads=p=>p.evaluate(()=>qa.calls.filter(c=>c.type==='appTraffic'));
const waitRead=async(p,previous=0)=>{
  await p.waitForFunction(id=>qa.calls.some(m=>m.type==='appTraffic'&&m.requestId>id),previous);
  const m=(await reads(p)).at(-1);
  assert.deepEqual(Object.keys(m).sort(),['action','epoch','requestId','type']);
  assert(m.action==='snapshot'&&Number.isInteger(m.epoch)&&m.epoch>0&&Number.isInteger(m.requestId)&&m.requestId>0);
  return m;
};
const reply=(p,req,rows,elapsed=1000,extra={})=>p.evaluate(({req,rows,elapsed,extra})=>{
  qa.send({...req,type:'appTrafficResult',ok:true,startedAt:qa.s.startedAt,elapsed,rows,...extra});
},{req,rows,elapsed,extra});
const values=(pane,q)=>pane.locator(q).allTextContents();
const view=p=>p.locator(selector);
const tick=async(p,req,ms=2100)=>{await p.clock.fastForward(ms);return waitRead(p,req.requestId)};
const noNames=async(p)=>{
  const content=await p.evaluate(q=>document.querySelector(q).outerHTML+' '+JSON.stringify(localStorage)+' '+JSON.stringify(sessionStorage),selector);
  assert(!/WorkFile|聊天工具|private-name|credentials|C:\\/i.test(content),'name retained in DOM or browser storage');
};
async function transitions(b){
  const p=await open(b,{state:'live',width:1120,height:700,traffic:false});
  await p.clock.install();
  await click(p,'activity');
  assert.equal(await p.locator('[data-act=appTraffic]:visible').count(),0);
  await enabled(p);await click(p,api);
  const pane=view(p),at=q=>pane.locator(q);
  let req=await waitRead(p);
  assert.equal(await pane.isVisible(),true);
  const rows=[
    row(0,'',{directDown:MiB,directUdp:1}),
    row(1,'',{proxyUp:MiB}),
    row(2,'WorkFile.exe',{directDown:MiB,proxyDown:2*MiB,proxyUp:MiB,directTcp:1,proxyTcp:2,proxyUdp:1,viaSelect:2}),
    row(3,'聊天工具.exe',{directUp:2*MiB})
  ];
  for(const mismatch of [{epoch:99},{action:'rescan'},{requestId:req.requestId+9},{startedAt:1}]){
    await reply(p,req,rows,1000,mismatch);assert.equal(await at('.at-main').isVisible(),false);
  }
  await reply(p,req,rows);
  assert.deepEqual(await values(pane,'.at-total strong'),['8 MiB','4 MiB','4 MiB','5']);
  assert.equal(await at('#at-name').textContent(),'WorkFile.exe');
  assert.deepEqual(await values(pane,'.at-routes td'),['3 MiB','2','1','1 MiB','1','0']);
  assert.deepEqual(await values(pane,'.at-share span'),['50%']);
  assert.deepEqual(await values(pane,'.at-speeds strong'),['—','—']);
  assert.match(await at('.at-detail-note').textContent(),/2 条/);
  await reply(p,req,[],1200);
  assert.equal(await at('.at-entry').count(),4,'duplicate reply ignored');
  req=await tick(p,req);
  rows[2].proxyDown+=2*MiB;rows[2].proxyUp+=MiB/2;
  await reply(p,req,rows,3000);
  assert.deepEqual(await values(pane,'.at-speeds strong'),['1 MiB/s','256 KiB/s']);
  req=await tick(p,req);
  rows[2].directDown+=MiB;
  rows[3].directDown+=2*MiB;
  await reply(p,req,rows,5000);
  assert.deepEqual(await values(pane,'.at-speeds strong'),['512 KiB/s','0 B/s']);
  const graph=at('.at-graph');
  await graph.focus();await p.keyboard.press('ArrowLeft');
  assert.deepEqual(await values(pane,'.at-speeds strong'),['1 MiB/s','256 KiB/s']);
  assert.equal(await graph.getAttribute('aria-valuenow'),'1');
  await p.keyboard.press('End');
  assert.deepEqual(await values(pane,'.at-speeds strong'),['512 KiB/s','0 B/s']);
  await at('select').selectOption('speed');
  assert.equal(await at('#at-name').textContent(),'聊天工具.exe');
  await at('.at-entry[aria-selected=true]').focus();await p.keyboard.press('ArrowDown');
  assert.equal(await at('#at-name').textContent(),'WorkFile.exe');
  await at('.at-entry[data-id="0"]').click();
  assert.match(await at('.at-detail-note').textContent(),/归属未核实/);
  await at('.at-entry[data-id="1"]').click();
  assert.match(await at('.at-detail-note').textContent(),/128/);
  await p.keyboard.press('Control+f');assert(await at('input').evaluate(el=>el===document.activeElement));
  await at('input').fill('workfile');assert.equal(await at('.at-entry').count(),1);
  await p.keyboard.press('ArrowDown');assert(await at('.at-entry').evaluate(el=>el===document.activeElement));
  await at('input').fill('no such app');assert(await at('.at-nomatch').isVisible());
  await at('.at-nomatch button').click();
  await at('.at-active').click();assert.equal(await at('.at-entry').count(),2);
  await at('.at-mask').click();await noNames(p);
  await at('.at-mask').click();await at('.at-active').click();
  await at('select').selectOption('total');
  const old=(await reads(p)).length;
  await at('.at-pause').click();await p.clock.fastForward(8000);
  assert.equal((await reads(p)).length,old,'paused view does not poll');
  await at('.at-pause').click();req=await waitRead(p,req.requestId);
  rows[2].directDown+=30*MiB;
  await reply(p,req,rows,6000);
  assert.deepEqual(await values(pane,'.at-speeds strong'),['—','—'],'no paused bytes converted to speed');
  req=await tick(p,req);
  await p.evaluate(()=>window.dispatchEvent(new Event('blur')));
  await reply(p,req,[],7000);await p.clock.fastForward(5000);
  assert.equal((await reads(p)).length,old+2);
  assert.equal(await at('.at-entry').count(),4);
  await p.evaluate(()=>window.dispatchEvent(new Event('focus')));
  req=await waitRead(p,req.requestId);
  await reply(p,req,rows,9000);
  assert.deepEqual(await values(pane,'.at-speeds strong'),['—','—'],'no hidden interval');
  req=await tick(p,req);
  await reply(p,req,rows,11100);
  assert.deepEqual(await values(pane,'.at-speeds strong'),['0 B/s','0 B/s'],'measured idle');
  req=await tick(p,req);
  await reply(p,req,rows,20000);
  assert.deepEqual(await values(pane,'.at-speeds strong'),['—','—'],'sleep gap');
  req=await tick(p,req);
  await p.evaluate(()=>{qa.s.epoch++;qa.s.startedAt+=350;qa.update()});
  await p.clock.fastForward(550);
  const switched=await waitRead(p,req.requestId);assert.notEqual(switched.epoch,req.epoch);
  await reply(p,req,rows,22500);await noNames(p);
  await reply(p,switched,[],250);
  assert.match(await at('.at-empty strong').textContent(),/暂无/);
  req=await tick(p,switched);
  await reply(p,req,rows,2300);
  await enabled(p,{hidden:true});assert(!await pane.isVisible());
  await noNames(p);
  const count=(await reads(p)).length;
  await p.clock.fastForward(5000);assert.equal((await reads(p)).length,count);
  await enabled(p);
  await click(p,'settings');await click(p,api);
  req=await waitRead(p,req.requestId);
  for(const invalid of [
    [row(3,'C:\\private-name\\WorkFile.exe')],
    [row(3,'<img src=credentials>')],
    [row(3,'credentials\u202e.exe')],
    [row(2,'WorkFile.exe',{directUp:-1})],
    [rows[0],rows[0]],
    [row(2,'WorkFile.exe',{viaSelect:5})],
    [row(6,'WorkFile.exe',{proxyDown:Number.MAX_SAFE_INTEGER,directUp:1})],
    [row(130,'WorkFile.exe')]
  ]){
    await reply(p,req,invalid);
    assert.match(await at('.at-empty strong').textContent(),/无法读取/);await noNames(p);
    req=await tick(p,req);
  }
  await p.clock.fastForward(3650);assert.match(await at('.at-status').textContent(),/等待刷新/);
  req=await tick(p,req);await reply(p,req,rows);
  assert.equal(await at('.at-entry').count(),4);
  await p.keyboard.press('Escape');assert(!await pane.isVisible());
  await noNames(p);
  assert.equal(await p.evaluate(()=>document.activeElement.dataset.act),api);
  assert.deepEqual(p.errors,[]);await p.close();
}
async function layout(b){
  const p=await open(b,{state:'live',width:1463,height:914,traffic:false,dark:true});
  await p.clock.install();await enabled(p);await click(p,'activity');await click(p,api);
  const pane=view(p),at=q=>pane.locator(q);
  let req=await waitRead(p);
  const rows=Array.from({length:130},(_,id)=>row(id,id<2?'':'序号'+id+'・'+'长'.repeat(215)+'.exe',
    {proxyDown:MiB*(130-id),proxyUp:MiB/2,directTcp:1,proxyUdp:2,viaSelect:1}));
  await reply(p,req,rows);assert.equal(await at('.at-entry').count(),130);
  await at('.at-entry[aria-selected=true]').focus();await p.keyboard.press('End');
  assert.match(await at('#at-name').textContent(),/^序号129/);
  await p.keyboard.press('Home');
  for(let i=1;i<=32;i++){
    req=await tick(p,req);
    rows[0].proxyDown+=i*1024;rows[0].proxyUp+=(35-i)*1024;
    await reply(p,req,rows,1000+i*2000);
  }
  assert.match(await at('.at-range').textContent(),/60 秒/);
  assert.equal(await at('.at-graph').getAttribute('aria-valuemax'),'30');
  assert.equal(await at('.at-entry').count(),130);
  await at('.at-entry[data-id="2"]').click();
  await at('.at-pause').click();
  for(const [width,height] of [[1463,914],[1120,700],[760,510],[380,640],[320,530]]){
    await p.setViewportSize({width,height});
    const issues=await pane.evaluate(el=>{
      const box=el.getBoundingClientRect(),errors=[];
      if(box.top<0||box.left<0||box.bottom>innerHeight+1||box.right>innerWidth+1)errors.push('dialog');
      for(const q of ['.at-head','.at-main','.at-total','.at-tools','.at-list','.at-card','.at-routes','.at-footer']){
        const box=el.querySelector(q);
        if(box.scrollWidth>box.clientWidth+1)errors.push(q);
      }
      return errors;
    });
    assert.deepEqual(issues,[],width+' x '+height+' overflow');
  }
  await p.setViewportSize({width:760,height:510});
  await p.emulateMedia({forcedColors:'active',reducedMotion:'reduce'});
  assert.equal(await pane.evaluate(el=>getComputedStyle(el).animationName),'none');
  await at('.at-footer button').click();assert(await at('#at-scope').isVisible());
  await enabled(p,{compact:true});assert(!await pane.isVisible());
  await enabled(p);await click(p,api);await enabled(p,{appTraffic:false});
  assert(!await pane.isVisible());
  await enabled(p);await click(p,api);
  await p.evaluate(()=>{qa.s.testing=true;qa.update()});
  await pane.waitFor({state:'hidden'});
  assert.deepEqual(p.errors,[]);await p.close();
}
async function idle(b){
  const p=await open(b,{state:'idle',traffic:false});
  await enabled(p);await click(p,'activity');await click(p,api);
  assert.match(await view(p).locator('.at-empty strong').textContent(),/启动/);
  assert.equal((await reads(p)).length,0);
  await view(p).locator('.at-next').click();
  assert(!await view(p).isVisible());
  assert.equal(await p.evaluate(()=>qa.calls.some(c=>c.type==='client'&&c.action==='start')),false);
  await p.evaluate(()=>{qa.s.parallel=true;qa.update()});
  await enabled(p);await p.waitForTimeout(100);
  assert.equal((await reads(p)).length,0);assert(!await view(p).isVisible());
  assert.deepEqual(p.errors,[]);await p.close();
}
async function external(b){
  const p=await open(b,{state:'live',traffic:false,lease:'external'});
  await enabled(p,{center:true});await click(p,'activity');await click(p,api);
  const req=await waitRead(p);
  await reply(p,req,[]);
  assert.match(await view(p).locator('.at-empty p').textContent(),/其他代理/);
  await view(p).locator('.at-next').click();
  assert(!await view(p).isVisible());assert(await p.locator('dialog.pm-center').isVisible());
  assert.equal(await p.evaluate(()=>qa.calls.some(c=>c.type==='client'&&c.action==='takeover')),false);
  assert.deepEqual(p.errors,[]);await p.close();
}
(async()=>{
  const b=await launch();
  try{
    await transitions(b);await layout(b);await idle(b);await external(b);
    console.log('PASS application traffic · session, privacy, measured rates, 130 entries, keyboard and responsive layout');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
