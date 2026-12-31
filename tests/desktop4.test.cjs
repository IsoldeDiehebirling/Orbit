'use strict';
// Local page and synthetic message bridge only. There is no invocation of
// Windows Startup, real keyboard registration, proxy traffic, or a real core.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const root=path.resolve(__dirname,'..'),out=path.join(root,'build','deskprefs4'),web=path.join(root,'web');
fs.mkdirSync(out,{recursive:true});
process.env.TMP=process.env.TEMP=out;
const {chromium}=require('../build/qa/node_modules/playwright-core');
const source=fs.readFileSync(path.join(web,'index.html'),'utf8');
const symbols=source.match(/<svg [^>]*class="symbols"[\s\S]*?<\/svg>/)[0];
const sheets=['style','panels','deep','motion','desktop4'].map(x=>x+'.css'),scripts=['motion.js','desktop4.js'];
const main='<!doctype html><html lang="zh-CN"><meta charset="utf-8">'+
  '<meta http-equiv="Content-Security-Policy" content="default-src \'self\';style-src \'self\' \'unsafe-inline\';connect-src \'none\';object-src \'none\';base-uri \'none\'">'+
  sheets.map(name=>'<link rel="stylesheet" href="'+name+'">').join('')+
  '<body>'+symbols+'<button id="openCommands">快捷搜索</button><button id="refresh">刷新当前线路</button>'+
  '<dialog id="drawer"><section id="settingsPage"><p id="backgroundHelp">后台省内存</p></section></dialog>'+
  scripts.map(name=>'<script src="'+name+'"></script>').join('')+'</body></html>';
const themes=['midnight','aurora','glacier','space','tactical'];
const sizes=[[1366,768],[1024,560],[1912,1080],[760,620],[701,510],[700,510],[480,690],[390,844],[320,490],[640,360]];
const capture=process.argv.includes('--shots');
const ui=()=>{
  window.errors=[],window.posts=[],window.received=[],window.hotkeys=[],window.handled=[];
  const listeners=[];
  window.fromNative=m=>{window.received.push(m);for(const cb of listeners)cb({data:m})};
  window.values={launch:false,startMinimized:false,resumeLast:false,resumeProxy:false,connectOnOpen:false,closeToTray:false,modifiers:3,
    toggle:'',search:'',profiles:'',connections:'',refresh:''};
  let ticket=0;
  window.returnState=(pending,options={})=>window.fromNative({type:'desktopState',requestId:pending.requestId,
    ticket:String(++ticket).padStart(32,'0'),ok:true,message:'',target:'',login:window.values.launch?'own':'off',
    value:{...window.values},blocked:[],damaged:false,...options});
  window.chrome??={};
  window.chrome.webview={
    addEventListener(kind,f){if(kind==='message')listeners.push(f)},
    postMessage(m){
      window.posts.push(JSON.parse(JSON.stringify(m)));
      if(m.type!=='desktop'||window.pause)return;
      if(m.action==='save'){
        if(m.confirmed!==true||m.ticket!==String(ticket).padStart(32,'0'))throw new Error('wrong ticket');
        if(!window.next?.ok&&window.next)return window.returnState(m,window.next);
        window.values={...m.value};
      }
      window.returnState(m,window.next||{});
    }
  };
  document.addEventListener('DOMContentLoaded',()=>{
    if(document.getElementById('shell'))return;
    for(const id of ['openCommands','refresh'])document.getElementById(id).onclick=()=>hotkeys.push(id);
    document.addEventListener('keydown',e=>handled.push(e.code));
  });
};
async function run(browser){
  const context=await browser.newContext({locale:'zh-CN',viewport:{width:1366,height:768},serviceWorkers:'block'});
  const p=await context.newPage(),issues=[];
  p.setDefaultTimeout(4200);
  p.on('pageerror',e=>issues.push(e.message));
  p.on('console',e=>{if(e.type()==='error')issues.push(e.text())});
  await context.route('**/*',route=>{
    const u=new URL(route.request().url()),name=u.pathname.slice(1);
    if(u.origin==='https://orbit.local'&&name==='desktop.html')return route.fulfill({contentType:'text/html',body:main});
    if(u.origin==='https://orbit.local'&&[...scripts,...sheets].includes(name))return route.fulfill({path:path.join(web,name)});
    issues.push('Outside fixture: '+name);return route.abort();
  });
  await p.addInitScript(ui);
  await p.goto('https://orbit.local/desktop.html');
  const id=name=>p.locator('#'+name),btn=name=>id(name).click(),sw=name=>id('dp-'+name),pick=(name,value)=>sw(name).selectOption(value);
  const events=()=>p.evaluate(()=>posts);
  const read=()=>p.evaluate(()=>({...values}));
  const dialog=id('desktopDialog');
  const open=async()=>{await btn('desktopSettings');await dialog.waitFor();await settle()};
  const settle=async()=>p.evaluate(async()=>{
    await Promise.allSettled(document.getAnimations().map(a=>a.finished));
    await new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)));
  });
  const emit=m=>p.evaluate(m=>fromNative(m),m);
  const focus=()=>p.evaluate(()=>document.activeElement.id);
  const next=m=>p.evaluate(m=>{window.next=m},m);
  const shot=async key=>{if(capture)await p.screenshot({path:path.join(out,key+'.png'),animations:'disabled'})};
  const verifyLayout=async label=>{
    const errors=await p.evaluate(()=>{
      const box=el=>el.getBoundingClientRect(),accept=el=>el.offsetWidth>0&&el.offsetHeight>0;
      const q=s=>document.querySelector(s),all=s=>Array.from(document.querySelectorAll(s));
      const shell=q('#desktopDialog'),d=box(shell),view=q('#dpViewport'),head=box(q('.dp-head')),footer=box(q('.dp-footer')),err=[];
      if(d.x<0||d.y<0||d.right>innerWidth+1||d.bottom>innerHeight+1)err.push('outside');
      if(shell.scrollWidth>shell.clientWidth+1||shell.scrollHeight>shell.clientHeight+1)err.push('dialog scroll');
      if(view.scrollWidth>view.clientWidth+1||view.clientHeight<60)err.push('viewport overflow');
      if(head.bottom>box(view).top+1||footer.top<box(view).bottom-1||d.bottom-footer.bottom>2)err.push('header/footer');
      for(const el of all('#desktopDialog button,#desktopDialog select,.dp-option strong,.dp-option small,.dp-footnote,.dp-live,.dp-field>span,.dp-head,.dp-footer')){
        if(!accept(el))continue;
        const b=box(el);
        if(b.x<d.x-1||b.right>d.right+1||el.scrollWidth>el.clientWidth+1)err.push((el.id||el.className||el.textContent.slice(0,18))+' clipped');
      }
      for(const parent of all('.dp-head,.dp-field,.dp-presets,.dp-option,.dp-footer,.dp-grid')){
        const children=Array.from(parent.children).filter(accept);
        for(let i=0;i<children.length;i++)for(let j=i+1;j<children.length;j++){
          const a=box(children[i]),b=box(children[j]);
          if(Math.min(a.right,b.right)-Math.max(a.left,b.left)>1&&Math.min(a.bottom,b.bottom)-Math.max(a.top,b.top)>1)err.push(parent.className+' overlap');
        }
      }
      if(!all('.dp-option input').every(x=>x.labels.length===1&&x.getAttribute('role')==='switch'))err.push('labels');
      return err;
    });
    assert.deepEqual(errors,[],label);
  };
  await emit({type:'clientState',state:{sequence:1,epoch:1,running:true}});
  await p.evaluate(()=>document.getElementById('drawer').showModal());
  assert.deepEqual(await events(),[]);
  await open();
  assert.equal(await focus(),'dp-launch');
  assert(await id('dpSave').isDisabled());
  assert(await sw('startMinimized').isDisabled());
  assert(await sw('resumeProxy').isDisabled());assert(!await sw('resumeProxy').isChecked());
  assert.equal((await events()).length,1);
  assert(!await sw('connectOnOpen').isChecked());
  assert(!await sw('connectOnOpen').isDisabled());
  await sw('connectOnOpen').click();
  assert(await sw('resumeLast').isChecked());assert(!await sw('launch').isChecked());
  await sw('resumeLast').click();
  assert(!await sw('connectOnOpen').isChecked());
  await sw('launch').click();assert(!await sw('startMinimized').isDisabled());
  assert(await sw('resumeProxy').isDisabled());
  await sw('startMinimized').click();await sw('resumeLast').click();
  assert(!await sw('resumeProxy').isDisabled());assert(!await sw('resumeProxy').isChecked());
  await sw('resumeProxy').click();assert(await sw('resumeProxy').isChecked());
  await sw('resumeLast').click();assert(await sw('resumeProxy').isDisabled());assert(!await sw('resumeProxy').isChecked());
  await sw('resumeLast').click();assert(!await sw('resumeProxy').isChecked());await sw('resumeProxy').click();
  await sw('launch').click();assert(!await sw('startMinimized').isChecked());
  assert(!await sw('resumeProxy').isChecked());assert(await sw('resumeProxy').isDisabled());
  await btn('dpSuggested');
  await pick('profiles','K');
  assert(await id('dpSave').isDisabled());assert.equal(await sw('search').getAttribute('aria-invalid'),'true');
  assert.match(await id('dpStatus').textContent(),/分配给/);
  await p.keyboard.press('Escape');
  assert(!await dialog.isVisible());assert.equal(await focus(),'desktopSettings');
  assert.equal((await events()).length,1);assert(!(await read()).resumeLast);
  assert.equal((await p.evaluate(()=>handled)).includes('Escape'),false);
  await open();
  assert(!await sw('resumeLast').isChecked());assert.equal(await sw('profiles').inputValue(),'');
  await sw('launch').click();await sw('startMinimized').click();await sw('closeToTray').click();
  await btn('dpSuggested');await pick('modifiers','7');
  await next({ok:false,target:'search',message:'Ctrl + Alt + Shift + K 无法注册。请更换按键，或关闭占用该组合的程序。'});
  await btn('dpSave');
  assert.equal(await focus(),'dp-search');assert(await sw('launch').isChecked());
  assert.equal(await sw('profiles').inputValue(),'P');assert(!(await read()).launch);
  assert.match(await id('dpStatus').textContent(),/无法注册/);
  await settle();await verifyLayout('registration collision');await shot('desktop-conflict');
  await next(null);await pick('search','Q');
  await p.keyboard.press('Control+Enter');
  assert.equal((await read()).search,'Q');assert((await read()).startMinimized);
  assert.equal(await id('dpCancel').textContent(),'完成');assert(await id('dpSave').isDisabled());
  assert.equal((await events()).filter(x=>x.action==='save').length,2);
  const last=(await events()).at(-1);
  assert.equal(last.confirmed,true);assert.deepEqual(Object.keys(last).sort(),['action','confirmed','requestId','ticket','type','value']);
  await btn('dpCancel');await open();await btn('dpReset');await sw('resumeLast').click();
  await settle();await verifyLayout('reset');await btn('dpCancel');
  assert(!(await read()).resumeLast);assert.equal((await read()).search,'Q');
  // Malformed responses and replays must not replace the current page's ticket.
  await p.evaluate(()=>{window.pause=true});
  await open();const first=(await events()).at(-1);
  await btn('dpCancel');await open();const second=(await events()).at(-1);
  await p.evaluate(req=>window.returnState(req),first);
  assert(await id('dpSave').isDisabled());assert(await id('dp-modifiers').isHidden());
  await p.evaluate(req=>window.returnState(req,{ticket:'x'}),second);
  assert(await id('dpRetry').isVisible());assert(await id('dpSave').isHidden());
  await p.evaluate(()=>{window.pause=false});
  await next({blocked:['profiles'],damaged:true});await btn('dpRetry');
  assert.match(await id('dpBlocked').textContent(),/未注册/);
  assert.equal(await id('dpSave').textContent(),'重新注册');assert(!await id('dpSave').isDisabled());
  await next(null);await btn('dpSave');assert(await id('dpBlocked').isHidden());
  await btn('dpClose');
  await open();await sw('resumeLast').click();await sw('resumeProxy').click();await btn('dpSave');
  assert((await read()).resumeLast&&(await read()).resumeProxy);await btn('dpCancel');
  await next({ruleConsentRequired:true});await open();
  assert.match(await id('dpBlocked').textContent(),/旧版.*跳过规则模式接管/);
  assert.match(await id('dph-resumeProxy').textContent(),/规则模式.*Cloudflare HTTPS.*直连/);
  assert.equal(await id('dpSave').textContent(),'重新确认');
  assert(!await id('dpSave').isDisabled());await settle();await verifyLayout('old local login grant');
  await next(null);await btn('dpSave');
  assert(!('resumeRuleHttps' in (await events()).at(-1).value));
  assert(!('ruleConsentRequired' in (await events()).at(-1).value));
  assert(await id('dpBlocked').isHidden());assert(await id('dpSave').isDisabled());await btn('dpCancel');
  await open();assert(await sw('resumeProxy').isChecked());await sw('launch').click();await btn('dpSave');
  assert(!(await read()).resumeProxy);await btn('dpCancel');
  assert(await p.evaluate(()=>window.OrbitDesktop.open(document.getElementById('desktopSettings'),'connectOnOpen')));
  await settle();assert.equal(await focus(),'dp-connectOnOpen');
  await sw('connectOnOpen').click();await btn('dpSave');await btn('dpCancel');
  assert.equal((await read()).connectOnOpen,true);assert(!(await read()).launch);
  assert(!('openRuleHttps' in (await events()).at(-1).value));
  await next({login:'other'});await open();
  assert(await sw('connectOnOpen').isChecked());assert(!await sw('connectOnOpen').isDisabled());
  assert(await sw('launch').isDisabled());assert(await sw('startMinimized').isDisabled());
  assert(await sw('resumeProxy').isDisabled());
  assert(!await sw('closeToTray').isDisabled());await btn('dpClose');
  await next(null);await open();
  await sw('launch').click();await sw('startMinimized').click();
  await p.emulateMedia({reducedMotion:'reduce'});
  for(const theme of themes){
    await p.evaluate(theme=>{document.documentElement.dataset.theme=document.body.dataset.theme=theme},theme);
    for(const [width,height] of sizes){
      await p.setViewportSize({width,height});
      await p.evaluate(()=>{document.getElementById('dpViewport').scrollTop=0});
      await settle();await verifyLayout(theme+' '+width+' × '+height);
      if(width===1366||(theme==='glacier'&&width===390)||(theme==='space'&&width===701))
        await shot(theme+'-'+width);
      await p.evaluate(()=>{const v=document.getElementById('dpViewport');v.scrollTop=v.scrollHeight});
      await verifyLayout('scrolled '+theme+' '+width);
    }
  }
  assert.equal(await dialog.evaluate(el=>el.getAnimations({subtree:true}).length),0);
  await p.setViewportSize({width:1366,height:768});
  const saveCount=(await events()).length;
  await p.evaluate(()=>{window.pause=true});
  await btn('dpSave');await p.keyboard.press('Control+Enter');await p.keyboard.press('Escape');
  assert(await dialog.isVisible());assert(await id('dpCancel').isDisabled());
  assert.equal((await events()).length,saveCount+1);
  await p.evaluate(()=>window.returnState(posts.at(-1),{ok:false,message:'已取消确认，原设置保持不变。'}));
  assert(!await id('dpCancel').isDisabled());
  await btn('dpClose');
  await p.evaluate(()=>document.getElementById('drawer').close());
  await emit({type:'desktopHotKey',action:'search'});
  await emit({type:'desktopHotKey',action:'refresh'});
  await emit({type:'desktopHotKey',action:'profiles'});
  await emit({type:'desktopHotKey',action:'takeover'});
  assert.deepEqual(await p.evaluate(()=>hotkeys),['openCommands','refresh']);
  await emit({type:'clientState',state:{epoch:2,sequence:4,running:false}});
  await emit({type:'clientState',state:{epoch:1,sequence:9,running:true}});
  await emit({type:'desktopHotKey',action:'refresh'});
  await emit({type:'windowState',hidden:true});
  await emit({type:'desktopHotKey',action:'search'});
  await emit({type:'windowState',hidden:false});
  await emit({type:'clientState',state:{sequence:5,epoch:2,running:true,parallel:true}});
  await emit({type:'desktopHotKey',action:'refresh'});
  assert.equal(await p.evaluate(()=>window.OrbitDesktop.open()),false);
  await emit({type:'clientState',state:{sequence:6,epoch:2,running:true,testing:true}});
  assert.equal(await p.evaluate(()=>window.OrbitDesktop.open()),false);
  assert.deepEqual(await p.evaluate(()=>hotkeys),['openCommands','refresh']);
  assert.deepEqual(issues,[]);
  console.log('PASS desktop dialog, 5 themes × '+sizes.length+' viewport sizes, 2 scroll positions, labels, keyboard focus and reduced motion');
  console.log('PASS synthetic pending, stale, malformed, refused, duplicate-key, retry and stale-state cases. No host or external requests.');
  await context.close();
}
async function integration(browser){
  // This optional phase exercises the product's own drawer and key handlers.
  // It expects the final index to include both desktop assets.
  if(!source.includes('desktop4.css')||!source.includes('desktop4.js'))throw Error('Desktop assets missing from index.html');
  const context=await browser.newContext({locale:'zh-CN',viewport:{width:1280,height:800},serviceWorkers:'block',reducedMotion:'reduce'});
  const p=await context.newPage(),issues=[];
  p.on('pageerror',e=>issues.push(e.message));
  p.on('console',m=>{if(m.type()==='error')issues.push(m.text())});
  p.setDefaultTimeout(4200);
  await context.route('**/*',route=>{
    const u=new URL(route.request().url()),name=u.pathname.slice(1);
    if(u.origin!=='https://orbit.local'||!/^(?:earth\/)?[a-zA-Z0-9_-]+\.(?:js|css|html|jpg|svg|png)$/.test(name)){
      issues.push('Outside app: '+name);return route.abort();
    }
    if(name==='index.html')return route.fulfill({contentType:'text/html',body:source});
    return route.fulfill({path:path.join(name.startsWith('earth/')?path.join(root,'assets'):web,name)});
  });
  await p.addInitScript(ui);
  await p.goto('https://orbit.local/index.html');
  const emit=m=>p.evaluate(m=>fromNative(m),m);
  await emit({type:'clientState',state:{epoch:1,sequence:1,testing:false,parallel:false,status:'stopped',lease:'off',
    mode:'global',network:{port:0,dns:'system',rules:'',ipv6:false},profiles:[],running:false,selected:'',preferred:'',
    profileId:'',busy:false,version:'',libraryClosed:true,operation:'',choices:[],route:[],pinsSupported:true}});
  await emit({type:'windowState',hidden:false,compact:false,fullscreen:false,center:true,localCheck:true,independence:true});
  await p.locator('#o5prism [data-act=settings]:visible').first().click();
  await p.locator('.pm-screen [data-act=autoOpen]').click();
  await p.locator('#dp-connectOnOpen').waitFor();
  assert.equal(await p.evaluate(()=>document.activeElement.id),'dp-connectOnOpen');
  await p.locator('#dp-connectOnOpen').click();
  assert(await p.locator('#dp-resumeLast').isChecked());
  assert(!await p.locator('#dp-launch').isChecked());
  if(capture)await p.screenshot({path:path.join(out,'auto-open.png')});
  await p.locator('#dpCancel').click();
  await p.locator('.pm-screen [data-act=preferences]').click();
  await p.locator('#desktopSettings').waitFor();
  await p.locator('#desktopSettings').scrollIntoViewIfNeeded();
  if(capture)await p.screenshot({path:path.join(out,'settings-entry.png')});
  await p.locator('#desktopSettings').click();
  await p.locator('#dp-launch').waitFor();
  await p.locator('#dp-closeToTray').click();
  await p.locator('#dpSuggested').click();
  if(capture)await p.screenshot({path:path.join(out,'settings-complete.png')});
  await p.keyboard.press('Control+k');
  assert.equal(await p.locator('#commandsDialog').isVisible(),false);
  await p.keyboard.press('Escape');
  assert(await p.locator('#drawer').isVisible());
  assert.equal(await p.evaluate(()=>document.activeElement.id),'desktopSettings');
  await p.locator('#desktopSettings').click();
  assert(!await p.locator('#dp-closeToTray').isChecked());
  await p.locator('#dp-closeToTray').click();
  await p.locator('#dpSave').click();
  await p.locator('#dpCancel').click();
  await p.keyboard.press('Escape');
  assert(!await p.locator('#drawer').isVisible());
  await emit({type:'desktopHotKey',action:'search'});
  assert(await p.locator('#commandsDialog').isVisible());
  const events=await p.evaluate(()=>posts.filter(x=>x.type==='desktop').map(x=>x.action));
  assert.deepEqual(events,['read','read','read','save']);
  assert.deepEqual(issues,[]);
  await context.close();
  console.log('PASS integrated settings → desktop shortcuts → cancel/save → existing command palette');
}
(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',
    args:['--disable-background-networking','--disable-sync','--no-default-browser-check','--disable-component-update']});
  try {
    await run(browser);
    if(process.argv.includes('--integrated'))await integration(browser);
  }finally{await browser.close()}
})().catch(error=>{console.error(error.stack||error);process.exitCode=1});
