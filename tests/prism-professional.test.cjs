'use strict';
// UI-only release regression. prism-host intercepts every request and supplies
// synthetic, immutable network fixtures. It never reads a desktop profile.
// Optional --shots writes local previews. Pass suite names to rerun a subset.
const {launch,open,click,qa,assert,fs,path}=require('./prism-host.cjs');
const out=path.join(path.dirname(qa),'qa-pro-e2e');
const shots=process.argv.includes('--shots');
const requested=process.argv.slice(2).filter(v=>!v.startsWith('--'));
let checks=0;
const ok=(value,message)=>{assert.ok(value,message);checks++};
const eq=(actual,expected,message)=>{assert.deepEqual(actual,expected,message);checks++};
const nextFrame=p=>p.evaluate(()=>new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(()=>done(true)))));
const tap=(p,s)=>p.locator(s).first().click();
const key=(p,k)=>p.keyboard.press(k);
const attr=(p,s,name)=>p.locator(s).first().getAttribute(name);
const shown=(p,s)=>p.locator(s).first().isVisible();
const active=(p,s)=>p.locator(s).first().waitFor({state:'visible'});
const gone=(p,s)=>p.locator(s).first().waitFor({state:'hidden'});
const nav=['ppOverview','profilesNav','atlasNav','nodesNav','connectionsNav','analyticsNav','logNav'];
const navButtons=nav.map(id=>'#'+id);
const toolbar=['#overview','#ppTheme','#ppSidebar','#openCommands','#compactToggle','#options',
  '#top [data-win="minimize"]','#top [data-win="maximize"]','#top [data-win="close"]'];
const pages=['overviewBody','profilesPage','atlasPage','connectionsPage','analyticsPage'];
const state=(p,overrides)=>p.evaluate(v=>qa.send({type:'windowState',hidden:false,fullscreen:false,
  maximized:false,pinned:false,compact:false,lowMemory:false,...v}),overrides);
const windowActions=p=>p.evaluate(()=>qa.calls.filter(m=>m.type==='window').map(m=>m.action));
const snapshot=p=>p.evaluate(()=>JSON.stringify([qa.s.running,qa.s.profileId,qa.s.port,qa.s.mode,
  qa.s.lease,qa.s.epoch,qa.s.selected,qa.s.profiles,qa.s.network,qa.s.tun,localStorage.getItem('orbit.origin.v1')]));
async function capture(p,name){
  if(!shots)return;
  fs.mkdirSync(out,{recursive:true});
  await p.waitForTimeout(260);
  await p.screenshot({path:path.join(out,name+'.png')});
}
async function checkNavigation(p,id){
  await p.waitForSelector('#'+id+'.active[aria-current="page"]');
  eq(await p.locator('#top nav button.active,#top nav button[aria-current=page]').evaluateAll(a=>a.map(n=>n.id)),[id],'single current destination');
}
async function checkPage(p,page,id){
  await active(p,'#'+page);
  await active(p,'body[data-pro-ui="1"]');
  await gone(p,'#o5prism');
  await checkNavigation(p,id);
  eq(await p.evaluate(list=>list.filter(s=>document.getElementById(s).getClientRects().length),pages),[page],'exactly one active workspace');
}
async function main(p){
  await active(p,'#o5prism:not([hidden])');
  await gone(p,'#top');
  await p.waitForFunction(()=>document.body.dataset.prismHome==='1'&&document.body.dataset.proUi!=='1');
  eq(await p.locator('dialog[open]').count(),0,'no leaked dialogs');
}
async function enter(p,settings=false){
  await main(p);
  if(await shown(p,'.pm-showbar'))await click(p,'showbar');
  await click(p,settings?'settings':'extras');
  await p.locator(settings?'.pm-screen [data-act=advanced]':'.pm-menu [data-act=advanced]').click();
  await checkPage(p,'overviewBody','ppOverview');
  await nextFrame(p);
}
async function home(p){
  await tap(p,'#overview');await main(p);
  eq(await p.locator('#earth,#top,#overviewBody').count(),3,'one shell, map and overview');
}
async function dismiss(p,s='#drawer'){
  await key(p,'Escape');await gone(p,s);
}
async function controls(p,selectors,context){
  await nextFrame(p);
  const failures=await p.evaluate(list=>list.flatMap(s=>{
    const hits=[...document.querySelectorAll(s)];
    if(hits.length!==1)return [[s,'count',hits.length]];
    const el=hits[0],r=el.getBoundingClientRect(),css=getComputedStyle(el);
    const b=[r.left,r.top,r.width,r.height].map(Math.round);
    if(!r.width||!r.height||css.visibility!=='visible'||css.opacity==='0')return [[s,'invisible',b]];
    if(r.left<-.5||r.top<-.5||r.right>innerWidth+.5||r.bottom>innerHeight+.5)return [[s,'edge',b]];
    if(el.matches('button')&&!(el.getAttribute('aria-label')||el.title||el.textContent).trim())return [[s,'unnamed']];
    if(el.matches(':disabled'))return [];
    const target=document.elementFromPoint(r.left+r.width/2,r.top+r.height/2);
    if(!target||!el.contains(target))return [[s,'covered by',target?.id||target?.className||target?.tagName,b]];
    return [];
  }),selectors);
  eq(failures,[],context+' '+JSON.stringify(failures));
}
async function verifyShell(p){
  eq(await p.evaluate(()=>[...document.querySelectorAll('[id]')].filter(n=>n!==document.getElementById(n.id)).map(n=>n.id)),[],'no duplicate ids');
  ok(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1&&document.body.scrollWidth<=innerWidth+1),'no page-level horizontal scrolling');
  ok(await p.evaluate(()=>document.querySelector('#top').contains(document.getElementById('overview'))),'dedicated home control');
}
async function inspectBridge(p,before){
  eq(await snapshot(p),before,'visual navigation cannot change proxy, profiles, origin or engine state');
  // Supplying a fixture response is allowed. Only these explicit reads may
  // reach the synthetic controller. Reject a node switch, probe or OS write.
  const disallowed=await p.evaluate(()=>{
    const allow={client:['state','nodes','connections','trace'],
      window:['appearance','backgroundMemory','minimize','maximize','compact','compactKey',
        'pin','close','fullscreen','fullscreenKey','exitFullscreen','sleepReady']};
    return qa.calls.filter(m=>m.type!=='ready'&&!allow[m.type]?.includes(m.action)).map(m=>[m.type,m.action]);
  });
  eq(disallowed,[],'unexpected messages');
  eq(p.errors,[],'unexpected WebView error or external URL');
}
async function shortcut(p){
  const activity='.pm-tabs [data-act=activity]',entry='.pm-tabs [data-act=advanced]';
  await main(p);
  eq(await p.locator(activity+' + button[data-act=advanced][aria-label="专业视图"] .pm-i-gauge').count(),1,'professional view follows network activity');
  eq(await p.locator(entry).innerText(),'专业视图');
  await controls(p,[activity,entry],'main navigation');
  const a=await p.locator(activity).boundingBox(),b=await p.locator(entry).boundingBox();
  ok(b.y>=a.y+a.height&&Math.abs(b.x-a.x)<1,'shortcut directly below network activity');
  await p.locator(entry).click();await checkPage(p,'overviewBody','ppOverview');
  eq(await attr(p,'#overview','aria-label'),'返回澄境');
  await home(p);
  await p.setViewportSize({width:760,height:510});
  await active(p,'.pm-window.pm-compact');await click(p,'showbar');
  await p.locator('.pm-rail:not([inert])').evaluate(el=>Promise.all(el.getAnimations().map(a=>a.finished)));
  await controls(p,[activity,entry,'.pm-footerbar [data-act=settings]'],'narrow navigation');
  await p.locator(activity).focus();await key(p,'Tab');
  eq(await p.locator(entry+':focus').count(),1,'keyboard order matches the sidebar');
  await key(p,'Enter');await checkPage(p,'overviewBody','ppOverview');
  await p.locator('#overview').press('Enter');await main(p);
}
async function switcher(p){
  await enter(p);
  await controls(p,[...toolbar,...navButtons],'wide professional controls');
  await verifyShell(p);
  const theme=()=>attr(p,'body','data-prism-theme');
  eq(await theme(),'light');
  await tap(p,'#ppTheme');await p.waitForSelector('body[data-prism-theme=dark]');
  await capture(p,'main-dark');
  await home(p);eq(await theme(),'dark','shared theme follows into main view');
  await click(p,'theme');eq(await theme(),'light');
  await enter(p,true);eq(await theme(),'light','settings entry uses updated theme');
  await controls(p,['#pickNode','#pickOrigin','#openCompare','#overviewConnections','#overviewCheck',
    '#openAtlas','#recenter','#expandMap','#openFull','#ownedStarMap','#span','#channelDetail','#todayTraffic',
    '#serviceOpen','#refresh'],'professional tools');
  eq(await p.locator('#routeOwnership').getAttribute('data-lease'),'external');
  ok((await p.locator('#nodeTitle').innerText()).includes('规则分流'),'rule routing');
  await p.selectOption('#span','300');
  eq(await p.locator('#span').inputValue(),'300');
  await p.evaluate(()=>qa.traffic(524288,1048576));
  await p.waitForFunction(()=>document.getElementById('down').textContent.includes('512'));
  await capture(p,'main-light');
  await tap(p,'#ownedStarMap');await active(p,'#observerDialog');
  await capture(p,'star-map');
  await dismiss(p,'#observerDialog');await checkPage(p,'overviewBody','ppOverview');
  await active(p,'#sky #earth');
  await tap(p,'#openCompare');await active(p,'#profileDialog');await dismiss(p,'#profileDialog');
  await tap(p,'#pickNode');await checkPage(p,'profilesPage','profilesNav');
  await tap(p,'#ppOverview');await checkPage(p,'overviewBody','ppOverview');
  await tap(p,'#channelDetail');await active(p,'#networkPage');await dismiss(p);
  await tap(p,'#serviceOpen');await active(p,'#servicesPage');await dismiss(p);
  await home(p);
}
async function dialogs(p){
  await enter(p);
  await tap(p,'#nodesNav');await active(p,'#nodePage');await checkNavigation(p,'nodesNav');
  await active(p,'#linkStage #earth');
  await controls(p,['#nodeQuery','#dismiss','#nodesSaved','#nodeDensity','#linkWorld'],'node drawer');
  await p.fill('#nodeQuery','美国');
  await active(p,'#nodeList .node-row');
  await capture(p,'nodes');
  await tap(p,'#dismiss');await gone(p,'#drawer');
  await active(p,'#sky #earth');await checkNavigation(p,'ppOverview');
  await tap(p,'#logNav');await active(p,'#logPage');await checkNavigation(p,'logNav');
  await tap(p,'#traceJournalTab');eq(await attr(p,'#traceJournalTab','aria-selected'),'true');
  await tap(p,'#traceLiveTab');eq(await attr(p,'#traceLiveTab','aria-selected'),'true');
  await capture(p,'events');
  await dismiss(p);
  await key(p,'Control+k');await active(p,'#commandsDialog');await active(p,'#commandQuery');
  await p.fill('#commandQuery','地图');await capture(p,'commands');
  await p.fill('#commandQuery','');await dismiss(p,'#commandsDialog');
  await key(p,'Control+,');await active(p,'#settingsPage');await capture(p,'pro-settings');
  await tap(p,'#keyboardGuide');await active(p,'#keysPage');
  await key(p,'Alt+ArrowLeft');await active(p,'#settingsPage');await dismiss(p);
  await key(p,'Control+/');await active(p,'#keysPage');await dismiss(p);
  await checkPage(p,'overviewBody','ppOverview');
  await home(p);
  await key(p,'Control+k');await active(p,'.pm-command');await dismiss(p,'.pm-switcher');
  eq(await p.locator('#commandsDialog[open]').count(),0,'main view keeps quick search');
}
async function response(p){
  await p.waitForFunction(()=>qa.calls.some(m=>m.type==='client'&&m.action==='connections'));
  await p.evaluate(()=>{
    const m=qa.calls.findLast(c=>c.type==='client'&&c.action==='connections');
    const rows=['示例浏览器','桌面同步','文档工具','音乐客户端'].map((app,i)=>({
      app:app+'.exe',host:'fixture'+i+'.orbit.invalid',rule:['DomainSuffix','Match'][i%2],
      chain:['ORBIT → 日本 02','DIRECT'][i%2],network:i%2?'TCP':'UDP',
      started:Date.now()-10000-i*82400,down:(12-i)*421504,up:4310*(i+1)}));
    qa.send({type:'connectionRows',epoch:m.epoch,requestId:m.requestId,rows,error:''});
  });
  await active(p,'#cnResults .cn-why');
}
async function pagesAndData(p){
  await enter(p);
  await tap(p,'#profilesNav');await checkPage(p,'profilesPage','profilesNav');
  await active(p,'#clNodeList .cl-pin');
  await controls(p,['#profileList .cl-library-item:first-child','#quickFilter','#quickRegion','#quickSort','#testSite',
    '#powerToggle','#systemProxy','#editNetwork','#openVault4','#addProfile','#manageProfile'],'profile controls');
  await p.fill('#quickFilter','香港');
  await p.waitForFunction(()=>document.querySelector('#clNodeList').innerText.includes('香港')&&
    !document.querySelector('#clNodeList').innerText.includes('美国'));
  await capture(p,'profiles');
  await p.fill('#quickFilter','');
  await tap(p,'#editNetwork');await active(p,'#clSettings');
  await tap(p,'#clCancel');await gone(p,'#clientDialog');
  await tap(p,'#connectionsNav');await checkPage(p,'connectionsPage','connectionsNav');await response(p);
  eq(await p.locator('#cnResults tbody tr').count(),4,'synthetic connection list');
  ok(!(await p.locator('#cnResults').innerText()).includes('.orbit.invalid'),'domains masked');
  await tap(p,'.cn-pause');eq(await attr(p,'.cn-pause','aria-pressed'),'true');
  await tap(p,'.cn-view button:last-child');eq(await attr(p,'.cn-view button:last-child','aria-pressed'),'true');
  await tap(p,'.cn-view button:first-child');eq(await attr(p,'.cn-view button:first-child','aria-pressed'),'true');
  await capture(p,'connections');await tap(p,'.cn-why');
  await active(p,'.cn-detail[open]');await dismiss(p,'.cn-detail');
  await tap(p,'#analyticsNav');await checkPage(p,'analyticsPage','analyticsNav');
  await p.locator('.an-range [data-hours="24"]').focus();await key(p,'ArrowRight');await key(p,'Enter');
  eq(await attr(p,'.an-range [aria-pressed=true]','data-hours'),'168','keyboard period');
  await tap(p,'.an-range [data-hours="720"]');eq(await attr(p,'.an-range [aria-pressed=true]','data-hours'),'720');
  await capture(p,'analytics');
  await tap(p,'#ppOverview');await checkPage(p,'overviewBody','ppOverview');
  await home(p);await click(p,'activity');await click(p,'connections');
  await checkPage(p,'connectionsPage','connectionsNav');await home(p);
}

async function clarity(p){
  await enter(p);
  const focused=selector=>p.locator(selector).first().evaluate(n=>n===document.activeElement);
  const query='#quickFilter',side='#ppSidebar';
  eq(await attr(p,side,'aria-keyshortcuts'),'Control+b');
  await key(p,'Control+b');await active(p,'body[data-pro-rail=icons]');
  ok(await focused(side),'collapsed rail retains keyboard focus');
  await key(p,'Control+b');await active(p,'body[data-pro-rail=wide]');
  await tap(p,'#profilesNav');await active(p,'#clNodeList .cl-node');
  await active(p,'.cl-search .pp-find');
  await key(p,'/');ok(await focused(query),'same search key as the connections page');
  await gone(p,'.cl-search .pp-find');
  await p.fill(query,'美国');await key(p,'/');eq(await p.inputValue(query),'美国/','slash remains text while editing');
  await key(p,'Control+b');eq(await attr(p,side,'aria-expanded'),'true','text editing keeps the rail still');
  await key(p,'Escape');eq(await p.inputValue(query),'');
  await p.selectOption('#quickRegion','JP');
  await p.waitForFunction(()=>document.getElementById('clNodeList').innerText.includes('日本'));
  await capture(p,'proxy-filter');
  await p.selectOption('#quickRegion','');
  await p.locator('#profilesNav').focus();
  const untouched=await p.evaluate(()=>['/','b'].every(key=>document.activeElement.dispatchEvent(
    new KeyboardEvent('keydown',{key,code:key==='/'?'Slash':'KeyB',ctrlKey:key==='b',isComposing:true,bubbles:true,cancelable:true}))));
  ok(untouched&&await focused('#profilesNav'),'composing shortcuts leave focus and layout untouched');
  await key(p,'Control+k');await active(p,'#commandsDialog');
  await key(p,'Control+b');eq(await attr(p,side,'aria-expanded'),'true','dialog owns keyboard input');
  await dismiss(p,'#commandsDialog');
  for(let attempt=0;attempt<2;attempt++){
    await key(p,'Control+/');await active(p,'#keysPage .pp-shortcut');
    eq(await p.locator('#shortcutList dt.pp-shortcut').count(),3,'the shortcut guide lists each professional gesture once');
    await dismiss(p);
  }
  await tap(p,'#connectionsNav');await response(p);
  await tap(p,'.cn-pause');
  const total='.cn-view button:first-child',rate='.cn-view button:last-child';
  await p.locator(total).focus();await key(p,'ArrowRight');
  ok(await focused(rate),'navigate cumulative and rate controls');
  eq(await attr(p,total,'aria-pressed'),'true','focus alone does not change the view');
  await key(p,'Enter');eq(await attr(p,rate,'aria-pressed'),'true');
  await key(p,'Home');ok(await focused(total),'Home reaches the first segment');
  await key(p,'End');ok(await focused(rate),'End reaches the last segment');
  await key(p,'ArrowRight');ok(await focused(total),'ArrowRight wraps at the end');
  await key(p,'Enter');
  await p.setViewportSize({width:760,height:510});await active(p,'body[data-pro-rail=bar]');
  eq(await p.locator('#ppRail nav .pp-short:visible').allInnerTexts(),['概览','代理','地图','节点','连接','分析','记录']);
  await controls(p,[...toolbar,...navButtons,'.cn-search input','.cn-view button:first-child','.cn-pause','.cn-reload'],'compact data tools');
  await tap(p,'#ppTheme');await active(p,'body[data-prism-theme=dark]');
  const hostWidth=()=>p.locator('#cnResults th.cn-col-host').evaluate(n=>n.clientWidth);
  const masked=await hostWidth();
  ok(await p.locator('#cnResults tbody tr:first-child .cn-col-app .cn-text').evaluate(n=>n.scrollWidth<=n.clientWidth+1),'compact rows preserve the sample app name');
  ok(!(await p.locator('#cnResults').innerText()).includes('.orbit.invalid'),'compact layout respects domain masking');
  await capture(p,'compact-connections-dark');
  await tap(p,'.cn-show');
  ok(await hostWidth()>masked,'revealing domains expands the dedicated column');
  ok((await p.locator('#cnResults').innerText()).includes('.orbit.invalid'),'synthetic domain visible on demand');
  await tap(p,'.cn-show');eq(await hostWidth(),masked,'concealing domains restores space for the route');
  ok(!(await p.locator('#cnResults').innerText()).includes('.orbit.invalid'),'re-masked domain is gone from the table');
  await key(p,'Control+b');await active(p,'body[data-pro-rail=popup]');
  ok(await focused('#connectionsNav'),'opening a narrow rail focuses the current destination');
  await key(p,'Escape');ok(await focused(side),'dismissal returns focus to the sidebar control');
  await tap(p,'#profilesNav');await active(p,'#clNodeList .cl-node');
  await key(p,'Control+b');await key(p,'/');ok(await focused(query),'search closes a temporarily expanded rail');
  await active(p,'body[data-pro-rail=bar]');await capture(p,'compact-proxy-dark');
  await home(p);
}

// Native state is supplied by the synthetic bridge. No probes, reconnection
// attempts, profile changes or other client commands originate in the card.
async function health(p){
  await state(p,{center:true});
  await enter(p);
  const card='#ppHealth',open='#ppHealthOpen',status='#ppHealthStatus',proof='#ppHealthProof';
  const update=async ({phase='ready',generation=4,mode='global',lease='owned',network={},reading={}}={})=>{
    await p.evaluate(({phase,generation,mode,lease,network,reading})=>{
      Object.assign(qa.s,{mode,lease,
        networkRecovery:{phase,generation,updatedAt:Date.now(),...network},
        readiness:{generation:4,revision:9,webMode:mode,webAt:Date.now()-5000,...reading}});
      qa.update();
    },{phase,generation,mode,lease,network,reading});
    await nextFrame(p);
  };
  const check=async (label,tone)=>{
    await active(p,card);
    eq(await p.locator(status).innerText(),label,'professional status');
    eq(await attr(p,card,'data-tone'),tone,'professional tone');
    eq(await p.locator(proof).textContent(),await p.evaluate(()=>PrismDiagnostics.connection(qa.s,Date.now(),navigator.onLine).proof||''),
      'same evidence as the shared status model');
  };
  await check('系统代理已开启','idle');
  eq(await p.locator('.pp-health-note').innerText(),'待验证');
  eq(await attr(p,'#routeOwnership','data-lease'),'owned','system lease has its own, independent indicator');
  await controls(p,[open,...navButtons],'health card and navigation');
  await update();await check('已连接 · 系统代理','ok');
  ok((await p.locator(proof).innerText()).includes('HTTPS'),'the measured protocol is explicit');
  await capture(p,'verified');
  await update({mode:'rule',reading:{ruleReady:true}});
  ok((await p.locator(proof).innerText()).includes('可能直连'),'rule checks are not evidence that a node carried this request');
  await update({generation:5});await check('系统代理已开启','idle');
  await update({lease:'external'});await check('其他代理生效','warn');
  await update({lease:'off'});await check('系统代理已关闭','idle');
  await update({phase:'paused',network:{reason:'suspend'}});await check('等待网络唤醒','wait');
  await update({phase:'waiting',network:{stage:'settle'}});await check('等待网络稳定','wait');
  await update({phase:'checking',network:{stage:'verify',attempt:2}});await check('正在检查网络','wait');
  ok((await p.locator(proof).innerText()).includes('第 2 次'),'wake-up progress follows the host stage');
  await tap(p,'#profilesNav');await active(p,'#profilesPage');
  await check('正在检查网络','wait');
  await capture(p,'wake-check');
  await update({phase:'attention'});await check('网络待检查','warn');
  await tap(p,'#ppOverview');await tap(p,'#ppTheme');
  const now=await p.evaluate(()=>Date.now());
  await update({reading:{webFailedAt:now}});await check('联网检查未通过','warn');
  await update({reading:{webAt:now-599000}});await check('已连接 · 系统代理','ok');
  await p.evaluate(()=>qa.tick(1001));
  await p.waitForFunction(()=>document.querySelector('#ppHealth .pp-health-note').textContent==='验证过期');
  await check('系统代理已开启','idle');
  ok((await p.locator(proof).innerText()).includes('10 分钟前'),'eligibility expires even without another host event');
  for(const [width,height] of [[1120,655],[1120,592],[940,592],[760,510]]){
    await p.setViewportSize({width,height});await nextFrame(p);
    await active(p,(height>=650?'#ppRail ':'#bottom ')+card);
    await controls(p,[...toolbar,...navButtons,open,'#leaseStatus','#channelDetail','#todayTraffic','#refresh'],width+' layout');
    eq(await p.locator(card).count(),1,'one evidence reading across layouts');
    // The floating proof extends beyond the pill. The label and navigation
    // must fit their own boxes, and the proof must fit the viewport.
    ok(await p.evaluate(()=>['#bottom','.pp-health-line','#ppHealthStatus','#ppRail nav'].every(s=>{
      const n=document.querySelector(s);
      return n.scrollWidth<=n.clientWidth+1&&n.scrollHeight<=n.clientHeight+1;
    })),'all controls fit without truncation at '+width+' by '+height);
    if(height>=650)await capture(p,'expired-wide');
  }
  await p.locator(open).focus();await key(p,'Tab');await key(p,'Shift+Tab');
  await p.waitForFunction(()=>getComputedStyle(document.getElementById('ppHealthProof')).opacity==='1');
  ok(await p.locator(proof).evaluate(n=>{
    const r=n.getBoundingClientRect();
    return r.left>=0&&r.right<=innerWidth&&r.top>=0&&r.bottom<=innerHeight;
  }),'compact focus reveals the complete proof on screen');
  await capture(p,'expired-compact');
  await state(p,{center:false});await gone(p,open);
  eq(await attr(p,card,'tabindex'),'0','a host without the health centre still exposes evidence by keyboard');
  eq(await attr(p,card,'aria-describedby'),'ppHealthStatus ppHealthProof');
  await state(p,{center:true,hidden:true});await gone(p,card);
  await state(p,{center:true});await check('系统代理已开启','idle');
  eq(await attr(p,card,'tabindex'),null,'the normal button is the only keyboard stop when available');
  await home(p);await gone(p,card);
}

async function responsive(p){
  await enter(p);
  for(const [width,height] of [[760,510],[888,592],[939,560],[940,592],[1024,684],[1119,720],
    [1120,720],[1152,712],[1280,800],[1440,900],[1707,1067],[1920,1080]]){
    await p.setViewportSize({width,height});
    const mode=width>=1120?'wide':width>=940?'icons':'bar';
    await active(p,'body[data-pro-rail="'+mode+'"]');
    await controls(p,[...toolbar,...navButtons],width+' shell');
    await verifyShell(p);
    await controls(p,['#pickNode','#pickOrigin','#openCompare','#openAtlas','#recenter','#expandMap',
      '#openFull','#ownedStarMap','#span','#channelDetail','#todayTraffic','#serviceOpen','#refresh'],width+' overview');
    eq(await attr(p,'#ppSidebar','aria-expanded'),String(mode==='wide'),'rail expansion');
    ok(await p.evaluate(()=>{
      const badges=[...document.querySelectorAll('#regionRows .code img')];
      return badges.length===5&&badges.every(n=>{
        const icon=n.getBoundingClientRect(),row=n.closest('button').getBoundingClientRect();
        return icon.width>=16&&icon.height>=16&&icon.top>=row.top-1&&icon.bottom<=row.bottom+1;
      });
    }),width+' destination illustrations stay inside their own row');
    const clipped=await p.evaluate(()=>[...document.querySelectorAll('#sky .pin span')].filter(n=>
      n.getClientRects().length&&n.textContent.trim()&&n.clientHeight<parseFloat(getComputedStyle(n).fontSize)
    ).map(n=>[n.parentElement.className,n.clientHeight]));
    eq(clipped,[],width+' globe callouts allow at least one line of text');
    if(width===888||width===1024){
      await tap(p,'#ppSidebar');await active(p,'body[data-pro-rail="'+(mode==='bar'?'popup':'float')+'"]');
      await tap(p,'#profilesNav');await checkPage(p,'profilesPage','profilesNav');
      await active(p,'body[data-pro-rail="'+mode+'"]');await gone(p,'#ppDismissRail');
      await controls(p,['#quickFilter','#quickRegion','#quickSort','#editNetwork','#openVault4'],'narrow library');
      await tap(p,'#analyticsNav');await checkPage(p,'analyticsPage','analyticsNav');
      await tap(p,'#ppOverview');await checkPage(p,'overviewBody','ppOverview');
    }
    if([760,940,1120,1707].includes(width)){
      await capture(p,'width-'+width);
      await tap(p,'#ppSidebar');
      const second={bar:'popup',icons:'float',wide:'icons'}[mode];
      await active(p,'body[data-pro-rail="'+second+'"]');
      await controls(p,['#ppSidebar',...navButtons],width+' switched rail');
      await p.locator('#ppOverview').focus();await key(p,'ArrowDown');
      eq(await p.evaluate(()=>document.activeElement.id),'profilesNav','rail keyboard down');
      await key(p,'ArrowUp');eq(await p.evaluate(()=>document.activeElement.id),'ppOverview','rail keyboard up');
      if(mode==='wide')await tap(p,'#ppSidebar');else await key(p,'Escape');
      await active(p,'body[data-pro-rail="'+mode+'"]');
      await checkPage(p,'overviewBody','ppOverview');
    }
  }
  await p.setViewportSize({width:888,height:592});await active(p,'body[data-pro-rail=bar]');
  await p.emulateMedia({forcedColors:'active',reducedMotion:'reduce'});
  await p.waitForFunction(()=>document.querySelector('#top nav .active')&&
    getComputedStyle(document.querySelector('#top nav .active')).outlineStyle!=='none');
  await controls(p,[...toolbar,...navButtons],'high contrast');
  await p.waitForFunction(()=>[...document.querySelectorAll('.pp-controls [data-win] svg')].every(n=>getComputedStyle(n).opacity==='1'));
  eq(await p.locator('.pp-controls [data-win] svg:visible').count(),3,'three visible high-contrast window glyphs');
  await capture(p,'high-contrast');
  await p.emulateMedia({forcedColors:'none',reducedMotion:'no-preference'});
  await home(p);
  await gone(p,'body[data-pro-rail]');
}

async function windowRequest(p,action,trigger){
  const n=(await windowActions(p)).length;
  await trigger();
  eq((await windowActions(p)).slice(n).filter(a=>a===action).length,1,'single window request '+action);
}
async function fullscreen(p,selector){
  await windowRequest(p,selector?'fullscreen':'fullscreenKey',()=>selector?tap(p,selector):key(p,'F11'));
  await state(p,{fullscreen:true});await active(p,'body.fullscreen #atlasPage #earth');
  await gone(p,'#top');await gone(p,'#o5prism');
  eq(await attr(p,'#atlasFull','aria-label'),'退出全屏');
  await controls(p,['#atlasFull','#atlasPlane','#atlasSphere'],'fullscreen tools');
  if(selector==='#atlasFull'){
    const actions=await windowActions(p);
    await tap(p,'#atlasOrigin');await active(p,'#mapEditor #earth');
    await gone(p,'#compactToggle');
    await controls(p,['#cancelMap','#pointName','#saveOrigin'],'fullscreen editor');
    await key(p,'Escape');await gone(p,'#mapEditor');
    await active(p,'body.fullscreen #atlasPage #earth');
    eq(await windowActions(p),actions,'first Escape cancels only the editor');
  }
  await windowRequest(p,'exitFullscreen',()=>key(p,'Escape'));
  await state(p,{});await gone(p,'body.fullscreen');
}
async function editor(p){
  await active(p,'#mapEditor #mapSpace #earth');await gone(p,'#top nav');
  // Hiding the title bar alone can expose the previous page above the editor.
  // Sample both edges and the centre, allowing the three window controls.
  const exposed=await p.evaluate(()=>{
    const leaks=[];
    for(const ratio of [.03,.18,.35,.50,.75,.95]){
      for(const y of [4,28,50]){
        const el=document.elementFromPoint(innerWidth*ratio,y);
        if(el?.closest('#overviewBody,#atlasPage,#top nav'))leaks.push([ratio,y,el.id||el.tagName]);
      }
    }
    return leaks;
  });
  eq(exposed,[],'no map or overview controls exposed above the editor');
  await controls(p,['#pointName','#cancelMap','#saveOrigin','#globeMode','#flatMode'],'point editor');
  await tap(p,'#flatMode');await tap(p,'#globeMode');
  await p.fill('#pointName','临时选择');
  await capture(p,p.viewportSize().width<940?'edit-origin-narrow':'edit-origin');
  await tap(p,'#compactToggle');await active(p,'#mini');
  await tap(p,'#miniRestore');await active(p,'#mapEditor #mapSpace #earth');
  eq(await p.locator('#pointName').inputValue(),'临时选择','restore unsaved editor draft');
  await tap(p,'#cancelMap');await gone(p,'#mapEditor');
  eq(await p.locator('#earth').count(),1,'only one globe after cancelling');
}
async function maps(p){
  await main(p);await fullscreen(p);await main(p);
  await enter(p);await fullscreen(p);await checkPage(p,'overviewBody','ppOverview');
  await tap(p,'#pickOrigin');await editor(p);await active(p,'#sky #earth');
  await tap(p,'#atlasNav');await checkPage(p,'atlasPage','atlasNav');
  await controls(p,['#atlasPlane','#atlasSphere','#atlasOrigin','#atlasFull','#atlasLines',
    '#atlasList','#atlasNorth','#atlasCenter','#atlasZoomIn','#atlasZoomOut'],'map tools');
  await tap(p,'#atlasPlane');eq(await attr(p,'#atlasPlane','aria-pressed'),'true');
  await capture(p,'map-flat');
  await tap(p,'#atlasSphere');eq(await attr(p,'#atlasSphere','aria-pressed'),'true');
  const pressed=()=>attr(p,'#atlasLines','aria-pressed');
  const old=await pressed();await tap(p,'#atlasLines');
  eq(await pressed(),String(old!=='true'),'toggle map lines');
  await tap(p,'#atlasLines');eq(await pressed(),old);
  await capture(p,'map-globe');
  await p.setViewportSize({width:888,height:592});await active(p,'body[data-pro-rail=bar]');
  await tap(p,'#ppTheme');await active(p,'body[data-prism-theme=dark]');
  await tap(p,'#atlasOrigin');await editor(p);await active(p,'#atlasPage #earth');
  await capture(p,'map-narrow-dark');
  await fullscreen(p);await checkPage(p,'atlasPage','atlasNav');
  await fullscreen(p,'#atlasFull');await checkPage(p,'atlasPage','atlasNav');
  await tap(p,'#ppOverview');await active(p,'#sky #earth');
  await fullscreen(p,'#openFull');await checkPage(p,'overviewBody','ppOverview');
  await home(p);
}
async function windows(p){
  await enter(p);
  const size='#top [data-win=maximize]';
  for(const maximized of [true,false]){
    await windowRequest(p,'maximize',()=>tap(p,size));
    await state(p,{maximized});
    eq(await attr(p,size,'aria-label'),maximized?'还原窗口':'最大化');
  }
  await windowRequest(p,'minimize',()=>tap(p,'#top [data-win=minimize]'));
  await p.evaluate(()=>qa.restore());await checkPage(p,'overviewBody','ppOverview');
  await windowRequest(p,'compactKey',()=>key(p,'Control+m'));
  await active(p,'#mini');await gone(p,'#top');
  await windowRequest(p,'pin',()=>tap(p,'#miniPin'));
  eq(await attr(p,'#miniPin','aria-pressed'),'true');
  await key(p,'Escape');await gone(p,'#mini');await checkPage(p,'overviewBody','ppOverview');
  await windowRequest(p,'compact',()=>tap(p,'#compactToggle'));await active(p,'#mini');
  await tap(p,'#miniRestore');await gone(p,'#mini');await checkPage(p,'overviewBody','ppOverview');
  await windowRequest(p,'close',()=>tap(p,'#top [data-win=close]'));
}
async function idle(p){
  await enter(p);await active(p,'#launchHero');
  await controls(p,['#launchMain','#launchAlt','#launchOrigin','#launchLink','#launchPath',
    '#launchProfiles','#launchProxy','#launchNetwork'],'stopped engine');
  await capture(p,'stopped');
  await tap(p,'#launchPath');await active(p,'#samplePath');
  await tap(p,'#nextSample');await capture(p,'sample');await tap(p,'#endSample');
  await gone(p,'#samplePath');await checkPage(p,'overviewBody','ppOverview');
  await tap(p,'#launchLink');await active(p,'#nodeSampleFlag');await dismiss(p);
  await checkPage(p,'overviewBody','ppOverview');
  await tap(p,'#launchAlt');await checkPage(p,'profilesPage','profilesNav');
  await home(p);
}
async function locked(p){
  await enter(p);await active(p,'#launchHero');
  ok(await p.isDisabled('#launchMain'),'parallel launch guard');
  await tap(p,'#profilesNav');await checkPage(p,'profilesPage','profilesNav');
  await controls(p,['#emptyAdd','#emptyVerge','#emptyObserver','#emptySample'],'read-only library');
  ok(await p.isDisabled('#emptyAdd')&&await p.isDisabled('#emptyVerge'),'read-only import guard');
  await capture(p,'parallel');
  await home(p);
  eq(await p.evaluate(()=>qa.calls.filter(m=>m.type==='client').length),0,'read-only mode requests no client mutation');
}

async function empty(p){
  await enter(p);
  eq(await attr(p,'body','data-prism-theme'),'dark','existing dark preference');
  await controls(p,['#launchMain','#launchAlt','#launchSample','#launchOrigin','#idleObserver',
    '#launchLink','#launchPath','#launchProfiles','#launchProxy','#launchNetwork'],'empty library');
  await capture(p,'empty-dark');
  await tap(p,'#launchMain');await active(p,'#clientDialog #importUrl');
  await controls(p,['#clClose','#importName','#importUrl','#clCancel','#clAccept'],'new subscription');
  eq(await p.locator('#importUrl').inputValue(),'','no implicit subscription');
  await tap(p,'#clCancel');await gone(p,'#clientDialog');
  await checkPage(p,'overviewBody','ppOverview');await home(p);
  eq(await p.evaluate(()=>qa.calls.filter(m=>m.type==='client').length),0,'no client actions before first import');
}

async function run(suites){
  if(requested.some(name=>!(name in suites)))throw Error('Unknown test suite. Available: '+Object.keys(suites).join(', '));
  const browser=await launch();
  let failures=0;
  try{
    for(const [name,[opts,test]] of Object.entries(suites)){
      if(requested.length&&!requested.includes(name))continue;
      const count=checks;
      let p;
      try{
        p=await open(browser,{width:1380,height:842,timeout:5500,freeze:true,transports:true,write:false,...opts});
        const before=await snapshot(p);
        await test(p);
        await inspectBridge(p,before);
        console.log(name+' passed · '+(checks-count)+' checks');
      }catch(error){
        failures++;console.error(name+' failed',error);
        if(p&&!p.isClosed())await capture(p,'failure-'+name).catch(()=>{});
      }finally{await p?.close()}
    }
  }finally{await browser.close()}
  console.log('Professional view · '+checks+' checks passed, '+failures+' failed suites');
  if(failures)process.exitCode=1;
}
run({
  shortcut:[{},shortcut],
  maps:[{},maps],
  windows:[{},windows],
  idle:[{state:'idle',width:1152,height:712},idle],
  empty:[{state:'empty',width:888,height:592,dark:true},empty],
  parallel:[{state:'parallel',width:875,height:570},locked],
  responsive:[{},responsive],
  switcher:[{lease:'external',mode:'rule'},switcher],
  dialogs:[{},dialogs],
  pages:[{},pagesAndData],
  clarity:[{},clarity],
  health:[{},health],
}).catch(error=>{console.error(error);process.exitCode=1});
