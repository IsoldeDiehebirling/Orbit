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
async function processPreview(b){
  const p=await open(b,{state:'live',width:1120,height:728,mode:'rule',traffic:false,timeout:5500});
  const pane=view(p),at=q=>pane.locator(q),q=s=>p.locator(s);
  const rules='PROCESS-NAME-WILDCARD,work*.exe,DIRECT\n  PROCESS-NAME,WORKFILE.EXE,PROXY # note\n';
  await p.evaluate(rules=>{qa.s.network.rules=rules;qa.update()},rules);
  await enabled(p);await click(p,'activity');await click(p,api);
  const rows=[row(0,'',{directDown:40}),row(1,'',{directDown:16}),
    row(2,'WorkFile.exe',{directDown:980}),row(3,'聊天工具.exe',{proxyDown:75}),
    row(4,'logo!.exe',{proxyDown:22})];
  await reply(p,await waitRead(p),rows);
  await at('.at-route').click();
  assert.match(await at('.at-rulehead').innerText(),/第 2 条/);
  assert.match(await at('.at-caution').innerText(),/第 1 条通配/);
  await at('.at-choices [value=DIRECT]').click();
  assert.match(await at('.at-impact').innerText(),/修改第 2 条.*直连/);
  await at('.at-mask').click();assert(!await at('#at-plan').isVisible());assert(!await at('.at-route').isVisible());
  await noNames(p);await at('.at-mask').click();
  for(const id of [0,1,4]){
    await at('.at-entry[data-id="'+id+'"]').click();assert(!await at('.at-route').isVisible());
  }
  await at('.at-entry[data-id="3"]').click();await at('.at-route').click();
  assert.match(await at('.at-impact').innerText(),/追加到末尾/);
  await p.evaluate(()=>{qa.s.mode='global';qa.update()});
  await at('#at-plan').waitFor({state:'hidden'});
  await at('.at-route').click();assert.match(await at('.at-caution').innerText(),/全局/);
  await at('.at-switch').click();await at('.at-entry[data-id="2"]').click();
  await at('#at-plan').waitFor({state:'hidden'});
  await at('.at-route').click();await at('button[value=REJECT]').click();
  for(const [width,height] of [[1120,728],[720,545],[390,780],[320,640]]){
    await p.setViewportSize({width,height});
    assert.deepEqual(await pane.evaluate(el=>['.at-main','.at-card','#at-plan','.at-caption','.at-choices'].filter(q=>{
      const t=el.querySelector(q);return t.scrollWidth>t.clientWidth+2;
    })),[],width+' route panel overflow');
  }
  await p.setViewportSize({width:1120,height:728});
  if(process.env.ORBIT_APP_SHOT)await pane.screenshot({path:process.env.ORBIT_APP_SHOT.replace('.png','-rules.png')});
  await at('.at-edit').click();await q('#prismRuleEdit').waitFor();
  assert.equal(await q('#preKind').inputValue(),'PROCESS-NAME');
  assert.equal(await q('#preValue').inputValue(),'WORKFILE.EXE');
  assert.equal(await q('#preActions :checked').inputValue(),'REJECT');
  assert.equal(await q('#clientRules').inputValue(),rules);
  await q('#preStage').click();assert.equal(await q('#clientRules').inputValue(),rules);
  await q('#preFinish').click();
  assert.equal(await q('#clientRules').inputValue(),rules.replace('PROXY','REJECT'));
  assert(!await p.evaluate(()=>qa.calls.some(m=>m.action==='network')));
  await noNames(p);assert.deepEqual(p.errors,[]);await p.close();
}
async function dialQuality(b){
  const p=await open(b,{state:'live',width:1130,height:760,traffic:false,timeout:6000});
  await p.clock.install();await enabled(p);await click(p,'activity');await click(p,api);
  const pane=view(p),at=q=>pane.locator(q);let req=await waitRead(p);
  const dials=extra=>({opened:0,successMs:0,last:1200,dns:0,tls:0,timeout:0,unreachable:0,other:0,...extra});
  const rows=[
    row(0,'',{dials:dials({timeout:2})}),
    row(1,'',{dials:dials({opened:1,successMs:80})}),
    row(2,'WorkFile.exe',{dials:dials({opened:6,successMs:720,dns:2,tls:1,timeout:1})}),
    row(3,'聊天工具.exe',{proxyUp:7*MiB,proxyUdp:2,dials:dials({last:0})})
  ];
  await reply(p,req,rows,4200);
  assert.equal(await at('#at-name').textContent(),'聊天工具.exe');
  await at('.at-switch').click();assert(await at('.at-qtotal').isVisible());assert(!await at('.at-total').isVisible());
  assert.deepEqual(await values(pane,'.at-qtotal strong'),['13','53.8%','114 ms','6']);
  await at('select').selectOption('failed');
  assert.equal(await at('#at-name').textContent(),'WorkFile.exe');
  assert.equal(await at('.at-share span').textContent(),'60%');
  assert.deepEqual(await values(pane,'.at-qstats strong'),['6','4','120 ms']);
  assert.match(await at('.at-volume').textContent(),/3 秒/);assert.match(await at('.at-advice').textContent(),/DNS/);
  assert.equal(await at('.at-cause').count(),3);assert(!await at('.at-graph').isVisible());
  if(process.env.ORBIT_APP_SHOT)await p.screenshot({path:process.env.ORBIT_APP_SHOT,animations:'disabled'});
  await at('.at-mask').click();await noNames(p);
  await at('[data-id="0"]').click();assert.match(await at('.at-advice').textContent(),/无法单独归属/);
  await at('[data-id="1"]').click();assert.match(await at('.at-detail-note').textContent(),/128/);
  await at('[data-id="3"]').click();assert.equal(await at('.at-share span').textContent(),'—');
  assert.match(await at('.at-volume').textContent(),/暂无 TCP/);
  await at('[data-id="2"]').click();
  for(const [width,height] of [[760,510],[390,844],[320,530]]){
    await p.setViewportSize({width,height});
    if(width===320&&process.env.ORBIT_APP_SHOT)await p.screenshot({path:process.env.ORBIT_APP_SHOT.replace('.png','-320.png'),animations:'disabled'});
    assert.deepEqual(await pane.evaluate(el=>['.at-head','.at-main','.at-qtotal','.at-filters','.at-tools','.at-list','.at-card','.at-qstats','.at-insight','.at-footer'].filter(q=>{
      const t=el.querySelector(q);return t.scrollWidth>t.clientWidth+1;
    })),[],width+' quality overflow');
  }
  await p.setViewportSize({width:1024,height:740});await at('.at-switch').click();
  assert(await at('.at-total').isVisible());assert(!await at('.at-quality').isVisible());
  await at('.at-switch').click();req=await tick(p,req);await reply(p,req,rows,6500);
  await noNames(p);req=await tick(p,req);
  await reply(p,req,[row(2,'WorkFile.exe',{dials:dials({opened:1,last:999999})})],8500);
  await noNames(p);assert.match(await at('.at-empty strong').textContent(),/无法读取/);
  await p.keyboard.press('Escape');await noNames(p);assert.deepEqual(p.errors,[]);await p.close();
}
async function insights(b){
  const p=await open(b,{state:'live',width:1100,height:760,traffic:false,dark:true,timeout:6500});
  await p.clock.install();await enabled(p);await click(p,'activity');await click(p,api);
  await enabled(p,{center:true});
  const pane=view(p),at=q=>pane.locator(q),tab=v=>at('.at-filters [value="'+v+'"]').click();
  const ids=()=>at('.at-entry').evaluateAll(items=>items.map(el=>Number(el.dataset.id)));
  const dials=(opened,failures={})=>({opened,successMs:opened*86,last:1000,dns:0,tls:0,timeout:0,unreachable:0,other:0,...failures});
  const rows=[row(0,'',{dials:dials(1,{timeout:30})}),row(1,'',{dials:dials(15,{dns:15})}),
    row(2,'WorkFile.exe',{dials:dials(8,{dns:2})}),row(3,'聊天工具.exe',{dials:dials(4,{tls:3,timeout:3})}),
    row(4,'Reader.exe',{dials:dials(21,{timeout:2})}),row(5,'Maps.exe',{dials:dials(0,{unreachable:2})}),
    row(6,'Edit.exe',{dials:dials(4)}),row(7,'Notes.exe',{dials:dials(3)}),
    row(8,'Browser.exe',{dials:dials(27,{other:1})}),row(9,'Weather.exe',{dials:dials(6)})];
  let req=await waitRead(p);await reply(p,req,rows,2000);await at('.at-switch').click();
  assert.deepEqual(await values(pane,'.at-filters span'),['10','5','2','—']);
  await tab('common');assert.deepEqual(await ids(),[8,4,2,3,9]);
  assert.match(await at('.at-summary').textContent(),/1 次失败/);
  await tab('watch');assert.deepEqual(await ids(),[3,2]);
  assert.match(await at('.at-summary').textContent(),/并列/);assert.match(await at('.at-advice').textContent(),/各 3 次/);
  await at('[data-id="2"]').click();assert.match(await at('.at-summary').textContent(),/DNS.*100%/);
  assert.equal(await at('.at-insight').getAttribute('data-tone'),'watch');
  req=await tick(p,req);rows[2].dials.dns++;rows[2].dials.opened+=2;rows[2].dials.last=3400;
  await reply(p,req,rows,4000);assert.match(await at('.at-recent').textContent(),/最近 2 秒.*新增 3 次尝试，失败 1 次/);
  if(process.env.ORBIT_APP_SHOT)await pane.screenshot({path:process.env.ORBIT_APP_SHOT.replace('.png','-insights.png'),animations:'disabled'});
  await tab('all');await at('[data-id="5"]').click();assert.match(await at('.at-summary').textContent(),/样本较少/);
  req=await tick(p,req);rows[5].dials.unreachable++;rows[5].dials.last=6000;
  await reply(p,req,rows,9000);assert.match(await at('.at-advice').textContent(),/分流规则/);
  assert.match(await at('.at-recent').textContent(),/最近 7 秒.*失败 1 次/);
  await at('[data-id="6"]').click();assert.equal(await at('.at-insight').getAttribute('data-tone'),'good');
  assert.match(await at('.at-recent').textContent(),/无新增尝试/);
  await at('.at-pause').click();await p.clock.fastForward(8000);await at('.at-pause').click();
  req=await waitRead(p,req.requestId);await reply(p,req,rows,13000);assert(!await at('.at-recent').isVisible());
  await tab('common');await at('.at-mask').click();await noNames(p);
  await at('input').fill('应用 999');assert(await at('.at-nomatch').isVisible());
  await at('.at-nomatch button').click();assert.equal(await at('.at-entry').count(),10);
  await tab('watch');await p.evaluate(()=>{qa.s.epoch++;qa.s.startedAt+=100;qa.update()});
  req=await waitRead(p,req.requestId);await reply(p,req,[row(2,'WorkFile.exe',{dials:dials(1)})],2000);
  assert.deepEqual(await values(pane,'.at-filters span'),['1','0','0','—']);
  assert.equal(await at('.at-filters [value=all]').getAttribute('aria-pressed'),'true');
  await tab('watch');assert.match(await at('.at-nomatch p').textContent(),/关注条件/);
  await tab('common');assert.match(await at('.at-nomatch p').textContent(),/3 次/);
  await tab('all');req=await tick(p,req);
  await reply(p,req,[row(2,'WorkFile.exe',{dials:dials(2,{dns:4})})],4500);
  await at('[data-id="2"]').click();
  if(await at('.at-mask').getAttribute('aria-pressed')==='true')await at('.at-mask').click();
  await at('.at-follow').click();await p.locator('#pmCenter[open] .xh-evidence').waitFor();
  assert.equal(await p.locator('[data-key="health-dns"]').getAttribute('aria-expanded'),'true');
  assert.equal(await p.evaluate(()=>qa.calls.filter(m=>m.type==='localDns').length),0);
  await p.keyboard.press('Escape');await noNames(p);assert.deepEqual(p.errors,[]);await p.close();
}
async function recentFailures(b){
  const p=await open(b,{state:'live',width:1120,height:800,traffic:false,mode:'rule',timeout:7000});
  await p.clock.install();await enabled(p,{center:true});await click(p,'activity');await click(p,api);
  const pane=view(p),at=q=>pane.locator(q),filter=at('.at-filters [value=recent]');
  const ids=()=>at('.at-entry').evaluateAll(items=>items.map(el=>Number(el.dataset.id)));
  const dials=overrides=>({opened:0,successMs:0,last:1200,dns:0,tls:0,timeout:0,unreachable:0,other:0,...overrides});
  const all=[
    row(0,'',{dials:dials({unreachable:12})}),
    row(1,'',{dials:dials({timeout:2})}),
    row(2,'WorkFile.exe',{dials:dials({opened:20,successMs:1200,timeout:8})}),
    row(3,'聊天工具.exe',{dials:dials({opened:20,successMs:800,timeout:10}),proxyTcp:1,directUdp:1}),
    row(4,'Reader.exe',{dials:dials({opened:1,successMs:100})})
  ];
  let req=await waitRead(p);await reply(p,req,all,1500);
  const sample=async elapsed=>{req=await tick(p,req);await reply(p,req,all,elapsed)};
  await at('.at-switch').click();await filter.focus();await p.keyboard.press('Space');
  assert.equal(await filter.getAttribute('aria-pressed'),'true');
  assert.deepEqual(await ids(),[]);assert.match(await at('.at-nomatch p').innerText(),/下一次采样/);
  await sample(3500);
  assert.equal(await filter.locator('span').innerText(),'0');
  assert.match(await at('.at-nomatch p').innerText(),/最近 2 秒.*没有新增/);
  // Anonymous traffic can be noisy. Only individually attributable rows
  // participate. The historical timeout category must not displace new DNS.
  Object.assign(all[0].dials,{unreachable:23,last:5100});
  Object.assign(all[1].dials,{timeout:10,last:5200});
  Object.assign(all[3].dials,{opened:21,successMs:924,dns:3,last:5320});
  Object.assign(all[4].dials,{tls:1,last:5380});
  all.push(row(5,'Editor.exe',{dials:dials({timeout:1,other:1,last:5400})}));
  await sample(5500);
  assert.equal(await filter.locator('span').innerText(),'3');
  assert.deepEqual(await ids(),[3,5,4]);
  assert.match(await at('[data-id="3"] .at-qline').innerText(),/最近 4 秒.*新增失败 3 次.*DNS/);
  assert.match(await at('[data-id="5"] .at-qline').innerText(),/最近 2 秒.*2 类失败/);
  assert.deepEqual(await values(pane,'.at-qstats strong'),['1','3','124 ms']);
  assert.equal(await at('.at-share span').innerText(),'25%');
  assert.match(await at('.at-volume').innerText(),/最近 4 秒.*4 次尝试/);
  assert.match(await at('.at-summary').innerText(),/DNS.*新增 3 次/);
  assert.doesNotMatch(await at('.at-reasons').innerText(),/超时/);
  assert.match(await at('.at-follow').innerText(),/DNS/);
  assert.match(await at('.at-path-title').innerText(),/混合路径.*代理 1 条.*直连 1 条/);
  assert.match(await at('.at-detail-note').innerText(),/无法将建连失败归到/);
  if(process.env.ORBIT_APP_SHOT)await pane.screenshot({path:process.env.ORBIT_APP_SHOT.replace('.png','-recent.png'),animations:'disabled'});
  await at('[data-id="5"]').click();assert.match(await at('.at-summary').innerText(),/并列/);
  assert(!await at('.at-follow').isVisible());
  await at('input').fill('reader');assert.deepEqual(await ids(),[4]);
  assert.match(await at('.at-advice').innerText(),/证书/);await at('input').fill('');
  await at('.at-mask').click();await noNames(p);assert(!await at('.at-recheck').isVisible());
  await at('.at-mask').click();
  for(const [width,height] of [[720,555],[390,844],[320,530]]){
    await p.setViewportSize({width,height});
    assert.deepEqual(await pane.evaluate(el=>[...el.querySelectorAll('.at-head,.at-filters,.at-filters button,.at-card,.at-tools,.at-footer')].filter(
      t=>t.scrollWidth>t.clientWidth+1).map(t=>t.className||t.value)),[],width+' recent failures layout');
  }
  await p.setViewportSize({width:1120,height:800});
  // Keep full intervals only. At 64000, the failing 3500–5500 sample
  // straddles the cutoff. It must not be counted as a current failure.
  for(let i=1;i<=11;i++)await sample(5500+5000*i);
  assert.deepEqual(await ids(),[3,5,4]);
  Object.assign(all[2].dials,{unreachable:1,last:63800});await sample(64000);
  assert.deepEqual(await ids(),[2]);assert.match(await at('.at-follow').innerText(),/本地网络/);
  await at('.at-pause').click();assert.match(await at('.at-volume').innerText(),/采样末段/);
  await at('.at-pause').click();req=await waitRead(p,req.requestId);
  Object.assign(all[2].dials,{unreachable:5,last:65200});await reply(p,req,all,66000);
  assert.deepEqual(await ids(),[]);assert.equal(await filter.locator('span').innerText(),'—');
  Object.assign(all[3].dials,{dns:4,last:67900});await sample(68000);
  assert.deepEqual(await ids(),[3]);await at('.at-active').click();await at('.at-recheck').click();
  assert.equal(await at('.at-filters [value=all]').getAttribute('aria-pressed'),'true');
  assert.equal(await at('.at-active').getAttribute('aria-pressed'),'false');
  await p.evaluate(()=>window.dispatchEvent(new Event('blur')));await p.clock.fastForward(3500);
  await p.evaluate(()=>window.dispatchEvent(new Event('focus')));req=await waitRead(p,req.requestId);
  all[3].proxyTcp=0;all[3].directUdp=0;Object.assign(all[3].dials,{opened:22,successMs:1024,last:71000});
  await reply(p,req,all,72000);assert.equal(await at('#at-name').innerText(),'聊天工具.exe');
  assert.match(await at('.at-attempts').innerText(),/成功 1 次.*失败 0 次/);
  assert.equal(await filter.locator('span').innerText(),'—');
  await at('.at-recheck').click();await filter.click();
  Object.assign(all[3].dials,{dns:5,last:73800});await sample(74000);
  await at('.at-follow').click();await p.locator('#pmCenter[open] .xh-evidence').waitFor();
  assert.equal(await p.locator('[data-key="health-dns"]').getAttribute('aria-expanded'),'true');
  assert.equal(await p.evaluate(()=>qa.calls.filter(m=>m.type==='localDns').length),0);
  await p.keyboard.press('Escape');await noNames(p);assert.deepEqual(p.errors,[]);await p.close();
}
async function appCheck(b){
  const p=await open(b,{state:'live',width:1100,height:800,traffic:false,timeout:7000,mode:'rule'});
  await p.clock.install();await enabled(p,{center:true});await click(p,'activity');await click(p,api);
  const pane=view(p),at=q=>pane.locator(q);
  let req=await waitRead(p);
  const dials={opened:2,successMs:152,last:1200,dns:0,tls:0,timeout:3,unreachable:0,other:0};
  const browser=row(2,'WorkFile.exe',{proxyTcp:1,directUdp:2,proxyDown:MiB,directUp:12,dials});
  const rows=[browser,row(3,'聊天工具.exe',{directUp:3*MiB}),row(0,'',{directTcp:2})];
  await reply(p,req,rows,1800);
  assert.equal(await at('.at-switch').innerText(),'应用体检');await at('.at-switch').click();
  await at('[data-id="2"]').click();
  assert.match(await at('.at-path-title').innerText(),/代理 1 条.*直连 2 条/);
  assert.match(await at('.at-path-note').innerText(),/TCP 1 条.*UDP 2 条/);
  assert.match(await at('.at-follow').innerText(),/当前线路/);
  const start=await p.evaluate(()=>qa.calls.length);
  await at('.at-recheck').focus();await p.keyboard.press('Enter');
  assert.match(await at('.at-result').innerText(),/重试/);
  assert.equal(await at('.at-recheck').getAttribute('aria-expanded'),'true');
  req=await tick(p,req);await reply(p,req,rows,6500);
  assert.match(await at('.at-result').innerText(),/暂未观察到/);
  req=await tick(p,req);browser.directUp+=1024;await reply(p,req,rows,8500);
  assert.match(await at('.at-result').innerText(),/新流量/);
  assert.match(await at('.at-delta').innerText(),/直连 1 KiB/);
  assert.doesNotMatch(await at('.at-delta').innerText(),/代理/);
  // Switching back from the other app can include several seconds without
  // polls. Compare cumulative totals only, never infer an instantaneous rate.
  await p.evaluate(()=>window.dispatchEvent(new Event('blur')));
  await p.clock.fastForward(7400);await p.evaluate(()=>window.dispatchEvent(new Event('focus')));
  req=await waitRead(p,req.requestId);
  browser.proxyDown+=MiB*2;dials.opened++;dials.successMs+=50;dials.last=15000;
  await reply(p,req,rows,16000);
  assert.match(await at('.at-result').innerText(),/均成功/);
  assert.match(await at('.at-attempts').innerText(),/成功 1 次.*失败 0 次/);
  assert.match(await at('.at-delta').innerText(),/代理 2 MiB.*直连 1 KiB/);
  assert.equal(await at('.at-recent').isVisible(),false);
  req=await tick(p,req);dials.dns++;dials.last=17000;await reply(p,req,rows,18000);
  assert.match(await at('.at-tip').innerText(),/DNS 解析 1 次/);
  assert.doesNotMatch(await at('.at-tip').innerText(),/超时/);
  assert.match(await at('.at-checklink').innerText(),/DNS/);
  assert(!await at('.at-follow').isVisible(),'historical timeout action hidden during DNS retest');
  assert.match(await at('.at-attempts').innerText(),/成功 1 次.*失败 1 次/);
  if(process.env.ORBIT_APP_SHOT)await pane.screenshot({path:process.env.ORBIT_APP_SHOT.replace('.png','-retest.png')});
  for(const [width,height] of [[1100,800],[710,550],[390,844],[320,530]]){
    await p.setViewportSize({width,height});
    assert.deepEqual(await pane.evaluate(el=>['.at-main','.at-card','.at-path','.at-pathline','#at-observation','.at-insight'].filter(q=>{
      const t=el.querySelector(q);return t.scrollWidth>t.clientWidth+1;
    })),[],width+' checkup overflow');
  }
  await p.setViewportSize({width:1100,height:800});
  await at('.at-recheck').click();
  assert(!await at('#at-observation').isVisible());assert(await at('.at-recent').isVisible());
  await at('.at-recheck').click();await at('[data-id="3"]').click();
  assert.match(await at('.at-path-title').innerText(),/暂无活动连接/);
  assert.match(await at('.at-path-note').innerText(),/本次会话.*直连 3 MiB/);
  assert(!await at('#at-observation').isVisible());assert.equal(await at('.at-tip').textContent(),'');
  await at('[data-id="0"]').click();assert(!await at('.at-recheck').isVisible());
  await at('[data-id="2"]').click();await at('.at-recheck').click();
  await at('.at-mask').click();await noNames(p);
  assert(!await at('.at-recheck').isVisible());assert(!await at('#at-observation').isVisible());
  await at('input').fill('应用 999');assert(!await at('.at-guide').isVisible());
  await at('.at-mask').click();await at('.at-recheck').click();await at('.at-pause').click();
  assert(await at('.at-recheck').isDisabled());assert(!await at('#at-observation').isVisible());
  await at('.at-pause').click();req=await waitRead(p,req.requestId);await reply(p,req,rows,20500);
  await at('.at-recheck').click();
  await p.evaluate(()=>{qa.s.epoch++;qa.s.startedAt+=150;qa.update()});
  await p.clock.fastForward(550);req=await waitRead(p,req.requestId);
  await reply(p,req,rows,21000);
  assert(!await at('#at-observation').isVisible(),'a new session does not reuse a baseline for the same id');
  assert.equal(await at('.at-delta').textContent(),'');
  await at('.at-active').click();await at('input').fill('unknown');
  assert(!await at('.at-guide').isVisible());await at('.at-active').click();
  assert(await at('.at-guide').isVisible());assert.match(await at('.at-pick p').innerText(),/独立设置/);
  await p.evaluate(()=>{qa.s.lease='external';qa.update()});
  await p.waitForFunction(()=>document.querySelector('.at-pick p').innerText.includes('其他代理'));
  // The normal profile list reads 'nodes' after an epoch change.
  assert.deepEqual(await p.evaluate(start=>qa.calls.slice(start).filter(m=>m.type==='client'&&m.action!=='nodes'||m.type==='localDns'||m.type==='independence'),start),[]);
  await at('.at-guide').click();await p.locator('#pmCenter[open] .xh-evidence').waitFor();
  assert.equal(await p.locator('[data-key="health-proxy"]').getAttribute('aria-expanded'),'true');
  await p.keyboard.press('Escape');await noNames(p);
  await click(p,api);req=await waitRead(p,req.requestId);await reply(p,req,rows,23000);
  await at('.at-switch').click();await at('[data-id="2"]').click();await at('.at-follow').click();
  await p.locator('#pmCenter[open] .xh-evidence').waitFor();
  assert.equal(await p.locator('[data-key="health-https"]').getAttribute('aria-expanded'),'true');
  await p.keyboard.press('Escape');await noNames(p);assert.deepEqual(p.errors,[]);await p.close();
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
    if(i===32)for(const item of rows)item.dials={opened:1,successMs:37,last:64900,dns:2,tls:0,timeout:0,unreachable:0,other:0};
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
  await at('.at-switch').click();
  assert.deepEqual(await values(pane,'.at-filters span'),['130','5','128','128']);
  await at('.at-filters [value=recent]').click();
  for(const width of [320,398,684,790]){
    await p.setViewportSize({width,height:560});
    assert(await at('.at-filters').evaluate(el=>el.scrollWidth<=el.clientWidth+1),width+' full counters overflow');
  }
  await p.setViewportSize({width:760,height:510});
  await p.emulateMedia({forcedColors:'active',reducedMotion:'reduce'});
  assert.equal(await pane.evaluate(el=>getComputedStyle(el).animationName),'none');
  await at('.at-footer button').click();assert(await at('#at-scope').isVisible());
  await enabled(p,{fullscreen:true});assert(!await pane.isVisible());
  await enabled(p);await p.keyboard.press('Control+4');await click(p,api);await enabled(p,{appTraffic:false});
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
  await enabled(p,{center:true,localCheck:true});await click(p,'activity');await click(p,api);
  const req=await waitRead(p);
  await reply(p,req,[]);
  assert.match(await view(p).locator('.at-empty p').textContent(),/其他代理/);
  await view(p).locator('.at-switch').click();
  assert.match(await view(p).locator('.at-empty p').textContent(),/其他代理.*无法判断/);
  const old=view(p).locator('.at-empty .at-old');
  assert(await old.isVisible());await view(p).locator('.at-mask').click();assert(!await old.isVisible());
  await view(p).locator('.at-mask').click();
  await p.evaluate(()=>{qa.s.lease='off';qa.update()});
  await p.waitForFunction(()=>document.querySelector('.at-empty p').innerText.includes('系统代理已关闭'));
  await p.evaluate(()=>{qa.s.tun.active=true;qa.update()});
  await p.waitForFunction(()=>document.querySelector('.at-empty p').innerText.includes('TUN 已开启'));
  assert.doesNotMatch(await view(p).locator('.at-empty p').innerText(),/系统代理已关闭/);
  await p.evaluate(()=>{qa.s.tun.active=false;qa.s.lease='external';qa.update()});
  await view(p).locator('.at-switch').click();
  await view(p).locator('.at-next').click();
  assert(!await view(p).isVisible());assert(await p.locator('dialog.pm-center').isVisible());
  await p.keyboard.press('Escape');await click(p,api);
  await reply(p,await waitRead(p,req.requestId),[]);await view(p).locator('.at-switch').click();
  assert.equal(await p.evaluate(()=>qa.calls.some(c=>c.action==='inspectMigration')),false);
  await old.click();await p.locator('dialog.pm-inspector[open]').waitFor();
  assert.equal(await p.evaluate(()=>qa.calls.filter(c=>c.action==='inspectMigration').length),1);
  assert.equal(await p.evaluate(()=>qa.calls.some(c=>c.type==='client'&&c.action==='takeover')),false);
  assert.deepEqual(p.errors,[]);await p.close();
}
(async()=>{
  const b=await launch();
  try{
    await recentFailures(b);await appCheck(b);await insights(b);await processPreview(b);await dialQuality(b);await transitions(b);await layout(b);await idle(b);await external(b);
    console.log('PASS application traffic · recent failure ranking, mixed paths, passive retest, health links, session, privacy, insights, measured deltas, rules, 130 entries, keyboard and responsive layout');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
