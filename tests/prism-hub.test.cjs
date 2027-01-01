'use strict';
// Whole application, synthetic bridge, isolated browser context. No OS changes.
const {launch,open,click,qa,assert,fs,path}=require('./prism-host.cjs');
const out=path.resolve(qa,'../qa-hub60');
fs.mkdirSync(out,{recursive:true});
const shots=process.argv.includes('--shots');
let count=0;
const ok=(v,k)=>{assert.ok(v,k);count++},eq=(v,w,k)=>{assert.deepEqual(v,w,k);count++};
const flags={type:'windowState',hidden:false,compact:false,fullscreen:false,storage:true,appUpdates:true,center:true,localDns:true,
  localCheck:true,ruleLab:true,profileCompare:true,appTraffic:true,lineCheck:true};
const frame=p=>p.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))));
const visible=(p,css)=>p.locator(css).first().isVisible();
const body=(p,css)=>p.locator(css).first().innerText();
const state=(p,m)=>p.evaluate(m=>{Object.assign(qa.s,m);qa.update()},m);
const event=(p,m)=>p.evaluate(m=>qa.send(m),m);
const see=async(p,name)=>{if(shots){await p.waitForTimeout(480);await p.screenshot({path:path.join(out,name+'.png')})}};
const broken=async p=>eq(p.errors,[],'clean JS and requests');
const keys=p=>p.locator('.ph-tiles .ph-tool').evaluateAll(list=>list.map(o=>o.dataset.tool));
const target=(p,id)=>p.locator('.ph-page [data-tool="'+id+'"] .ph-launch').last();
const guard=async p=>eq(await p.evaluate(()=>qa.calls.filter(m=>
  m.type==='client'&&['mode','network','install','closeConnections','trialStart','trialEnd','trialKeep','change','retireLocal',
    'recover','takeover','restore','start','stop','archiveProxy','pick','apply','policy','update','refresh','rollback'].includes(m.action)||
  m.type==='lineCheck'&&m.action==='run'||m.type==='appUpdate'&&m.action==='install'||
  m.type==='independence'&&m.action==='applications'||m.type==='storage'&&m.action!=='scan'||
  m.type==='ruleLab'&&m.action==='run'||m.type==='localDns'&&m.action!=='cancel').map(m=>m.action)),[],'navigation does not authorize work');
async function live(b,extra={}){
  const p=await open(b,{width:1463,height:914,mode:'rule',freeze:true,lease:'external',...extra});
  await p.evaluate(()=>{
    Object.assign(qa.profiles[0],{used:57.4*1024**3,total:160*1024**3,expire:Date.now()+86400000*25,groupCount:7});
    Object.assign(qa.s,{standby:{enabled:false,phase:'off',transfers:0},takeoverKey:'a'.repeat(32)});
    qa.update();
  });
  await event(p,flags);await frame(p);return p;
}
async function geometry(p){
  const problem=await p.evaluate(()=>{
    const list=[];
    for(const n of document.querySelectorAll('.ph-page,.ph-name,.ph-order,.ph-cell-desc,.ph-tint,.ph-tool-copy,.ph-meta,.ph-launch,.ph-steps,.ph-banner h3,.ph-tiles,.ph-edit-buttons,.ph-caption,.pm-toolbar')){
      if(!n.getClientRects().length||n.closest('[hidden]'))continue;
      const box=n.getBoundingClientRect();
      if(n.scrollWidth>n.clientWidth+1||box.x<-1||box.right>innerWidth+1)
        list.push([n.className,n.textContent.slice(0,12),box.x,box.width,n.scrollWidth]);
    }
    for(const b of document.querySelectorAll('.ph-page button:not([hidden]):enabled')){
      if(b.getClientRects().length&&!(b.getAttribute('aria-label')||b.textContent).trim())list.push(b.className);
    }
    return list.slice(0,8);
  });
  eq(problem,[],'hub geometry at '+JSON.stringify(p.viewportSize()));
}
async function homeAndData(b){
  const p=await live(b);
  const defaults=['ruleLab','appTraffic','lineCheck','profileCompare'];
  try{
    eq(await body(p,'.pm-brand span'),'7.8.31','header version');
    eq(await body(p,'.pm-status'),'其他代理生效','external ownership clear');
    ok(await visible(p,'.pm-tabs [data-act=activity] + [data-act=advanced] + [data-act=mobileLink] + button.pm-duet + [data-act=toolsToggle]'),'user requested sidebar order');
    await see(p,'home');await click(p,'hub');await frame(p);await see(p,'hub');
    eq(await keys(p),defaults,'default tools');eq(await body(p,'.ph-presence h3'),'其他代理生效','hub state');
    eq(await body(p,'.ph-name'),'远程配置 1');ok((await body(p,'.ph-meta')).includes('57.4 GB / 160 GB'));
    eq(await p.locator('.ph-meter').evaluate(el=>[el.max,el.value]),[160*1024**3,57.4*1024**3],'actual recorded quota');
    ok((await body(p,'.ph-stats')).includes('17897'));
    ok((await body(p,'.ph-stats')).includes('12.8'));ok((await body(p,'.ph-stats')).includes('1.24'));
    await p.evaluate(()=>{qa.tick(5000);qa.update()});await frame(p);
    eq(await p.locator('.ph-stats .ph-cell b').allInnerTexts(),['运行中','规则','—','—'],'expired samples');
    await p.evaluate(()=>{qa.profiles[0].name='界面样本 <svg onload="bad()">';qa.profiles[0].used=180*1024**3;qa.profiles[0].expire=Date.now()-5;qa.update()});
    await frame(p);eq(await p.locator('.ph-name svg').count(),0,'profile data is plain text');
    ok((await body(p,'.ph-name')).includes('<svg'));ok((await body(p,'.ph-meta')).includes('已过期'));
    eq(await p.locator('.ph-meter').getAttribute('data-low'),'1');await p.evaluate(()=>{
      Object.assign(qa.profiles[0],{name:'远程配置 1',expire:Date.now()+86400000*25,used:57.4*1024**3});qa.update()
    });
    for(const [lease,str] of [['conflict','代理设置已变化'],['off','系统代理已关闭'],['recoverable','有设置待恢复'],
      ['unsupported','需要检查系统设置'],['unknown','暂时无法确认'],['owned','星轨已接管']]){
      await state(p,{lease});await frame(p);eq(await body(p,'.ph-presence h3'),str,lease);
    }
    await state(p,{trial:{phase:'running',active:true,expiresAt:Date.now()+600000}});
    await frame(p);eq(await body(p,'.ph-presence h3'),'正在试运行');
    await state(p,{trial:{phase:'review',active:true}});await frame(p);eq(await body(p,'.ph-presence h3'),'恢复前需要核实');
    await state(p,{trial:{phase:'idle',active:false},lease:'external',tun:{phase:'on',active:true}});
    await frame(p);ok((await body(p,'.ph-presence .ph-caption')).includes('TUN'));
    await state(p,{tun:{phase:'off',active:false},lease:'owned'});
    await p.evaluate(()=>qa.feed());await click(p,'theme');await see(p,'hub-dark');
    const search=p.locator('.ph-search input');await p.keyboard.press('Control+f');ok(await search.evaluate(el=>el===document.activeElement));
    await search.fill('分流 实验室');await frame(p);eq(await p.locator('.ph-bucket .ph-launch').count(),1);
    await p.evaluate(()=>qa.update());await frame(p);eq(await search.inputValue(),'分流 实验室','refresh keeps search text');
    await p.keyboard.press('ArrowDown');eq(await p.evaluate(()=>document.activeElement.dataset.act),'ruleLab');
    await p.keyboard.press('Enter');await p.locator('#pmRuleLab[open]').waitFor();
    await p.keyboard.press('Escape');await p.locator('#pmRuleLab').waitFor({state:'hidden'});
    await search.fill('a-no-match-z');ok(await visible(p,'.ph-nothing'));await p.keyboard.press('Escape');
    eq(await search.inputValue(),'');eq(await keys(p),defaults);
    await p.locator('.ph-filters button',{hasText:'网络'}).click();
    ok(await target(p,'appTraffic').isVisible());ok(!await target(p,'ruleLab').isVisible());
    await p.keyboard.press('Escape');await p.getByRole('button',{name:'自定常用工具'}).click();
    eq(await p.locator('.ph-launch:enabled').count(),0,'reordering never launches a tool');
    const pin=id=>p.locator('[data-tool="'+id+'"] [data-control=pin]').first().click();
    await pin('independence');await pin('repair');await pin('ruleEdit');eq((await keys(p)).length,6,'pin limit');
    await p.locator('.ph-tiles [data-tool=ruleLab] [data-control=next]').click();
    eq((await keys(p)).slice(0,2),['appTraffic','ruleLab'],'reorder');
    await pin('lineCheck');eq((await keys(p)).length,5);
    await see(p,'hub-edit');await p.getByRole('button',{name:'完成自定'}).click();
    const custom=await keys(p);
    await p.keyboard.press('Control+1');ok(await visible(p,'.pm-overview'));await p.keyboard.press('Control+6');
    eq(await keys(p),custom);eq(await p.evaluate(()=>JSON.parse(localStorage.getItem('orbit.prism.pinned-tools.6'))),custom,'only action IDs stored');
    await p.getByRole('button',{name:'自定常用工具'}).click();await p.getByRole('button',{name:'恢复默认'}).click();
    await p.keyboard.press('Escape');eq(await keys(p),defaults,'restore defaults');
    await p.keyboard.press('Control+5');await p.locator('#ppHub').waitFor();await p.locator('#ppHub').click();
    await p.locator('.ph-presence').waitFor();await click(p,'home');
    await event(p,{type:'clientNavigate',page:'hub'});await frame(p);ok(await visible(p,'.ph-page'),'tray entry');
    await guard(p);await broken(p);
  }finally{await p.close()}
}
async function tools(b){
  const p=await live(b,{width:1120,height:700});
  try{
    await p.keyboard.press('Control+6');
    for(const [name,selector] of [['profileCompare','.pm-profile-compare'],['appTraffic','.pm-apptraffic'],['lineCheck','.pm-compare'],
      ['ruleLab','.pm-rulelab'],['diagnostics','#pmCenter'],['repair','#pmCenter'],['center','#pmCenter']]){
      const trigger=target(p,name);
      await trigger.click();await p.locator(selector+'[open]').waitFor();ok(await visible(p,selector),'open '+name);
      if(name==='diagnostics'||name==='repair')eq(await p.locator('#pmCenter [aria-selected=true]').getAttribute('data-section'),name);
      await p.keyboard.press('Escape');await p.locator(selector).waitFor({state:'hidden'});await frame(p);
      ok(await visible(p,'.ph-page'),'back '+name);
    }
    await target(p,'ruleEdit').click();await p.locator('#prismRuleEdit[open]').waitFor();
    ok(await visible(p,'#clientDialog[open]'),'editor opened over real settings');
    await p.keyboard.press('Escape');await p.locator('#prismRuleEdit').waitFor({state:'hidden'});
    await guard(p);await broken(p);
  }finally{await p.close()}
}
async function commands(b){
  const p=await live(b),dialog=p.locator('#commandsDialog'),input=p.locator('#commandQuery');
  try{
    const find=async(text,pro=false)=>{
      await p.keyboard.press(pro?'Control+k':'Control+Shift+k');await dialog.waitFor();await input.fill(text);
      await p.waitForFunction(text=>document.querySelector('#commandResults [aria-selected=true] strong')?.textContent===text,text);
      eq(await p.locator('#commandResults [aria-selected=true] strong').textContent(),text,'selected command');
    };
    await find('控制中心');await p.keyboard.press('Enter');await p.locator('.ph-page').waitFor();
    await p.keyboard.press('Control+1');
    for(const [tool,box] of [['分流实验室','#pmRuleLab'],['应用流量','.pm-apptraffic'],['配置对比','.pm-profile-compare'],['线路优选','.pm-compare']]){
      await find(tool);await p.keyboard.press('Enter');await p.locator(box+'[open]').waitFor();
      eq(await input.inputValue(),'','search cleared');
      await p.keyboard.press('Escape');await p.locator(box).waitFor({state:'hidden'});
      ok(await visible(p,'.pm-overview'),'keep original view '+tool);
    }
    await p.keyboard.press('Control+5');await p.locator('#ppHub').waitFor();
    await find('分流实验室',true);await see(p,'hub-commands');await p.keyboard.press('Enter');
    await p.locator('#pmRuleLab[open]').waitFor();await p.keyboard.press('Escape');
    await p.locator('#pmRuleLab').waitFor({state:'hidden'});
    await find('分流实验室');await event(p,{...flags,ruleLab:false});await frame(p);
    await p.keyboard.press('Enter');ok(!await visible(p,'#pmRuleLab'),'removed capability does not open');
    if(await dialog.isVisible())await p.keyboard.press('Escape');
    await event(p,flags);await state(p,{parallel:true,profiles:[]});await frame(p);
    await p.keyboard.press('Control+Shift+k');await dialog.waitFor();await input.fill('分流实验室');
    eq(await p.locator('#commandResults [role=option]').count(),0,'parallel has no workspace command');
    await p.keyboard.press('Escape');await guard(p);await broken(p);
  }finally{await p.close()}
}
async function resize(b){
  const p=await live(b,{dark:true});
  try{
    await p.keyboard.press('Control+6');
    for(const [width,height] of [[1463,914],[1120,700],[960,610],[838,580],[760,510],[520,500],[390,620],[320,480]]){
      await p.setViewportSize({width,height});await p.waitForTimeout(550);await geometry(p);
      if([1120,760,390].includes(width))await see(p,'hub'+width);
    }
    await p.emulateMedia({forcedColors:'active',reducedMotion:'reduce'});
    await p.setViewportSize({width:760,height:510});await p.waitForTimeout(550);await geometry(p);await see(p,'contrast');
    await p.keyboard.press('Control+1');await p.locator('.pm-hub-toggle').click();await frame(p);ok(await visible(p,'.ph-page'),'collapsed toolbar');
    await event(p,{...flags,profileCompare:false,appTraffic:false,ruleLab:false});await frame(p);
    for(const id of ['ruleLab','profileCompare','appTraffic'])eq(await target(p,id).count(),0,'capability lost '+id);
    await state(p,{parallel:true,profiles:[]});await frame(p);
    ok(!(await body(p,'.ph-page')).includes('远程配置'),'parallel mode has no subscription information');
    await guard(p);await broken(p);
  }finally{await p.close()}
}
(async()=>{
 const b=await launch();try{await homeAndData(b);await tools(b);await commands(b);await resize(b)}finally{await b.close()}
 console.log('Control Center PASS '+count+' checks. Local synthetic bridge only.');
})().catch(e=>{console.error(e);process.exitCode=1});
