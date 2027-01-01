'use strict';
// In-memory UI controller. Local static assets only. This harness never loads an
// application profile or invokes the Windows bridge.
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'),out=path.join(root,'build','close4');
fs.mkdirSync(out,{recursive:true});
const read=name=>fs.readFileSync(path.join(root,'web',name),'utf8');
function setup(){
 const q=window.qa={serial:10,reads:0,closes:[],state:{profileId:'test',running:true,status:'running',epoch:1,port:18421,
   mode:'rule',selected:'日本 04',busy:false,testing:false,parallel:false}};
 const node=document.getElementById('connectionsPage');
 const p=q.panel=new OrbitConnections(node,{
    request:()=>{++q.reads},
    close:m=>{if(q.refuse)return false;q.closes.push(m);return ++q.serial}
 });
 q.update=patch=>p.update(Object.assign(q.state,patch));
 q.show=v=>{node.hidden=!v;p.setVisible(v)};
 q.key=n=>n.toString(16).padStart(32,'0');
 const names=['Podcast.exe','Browser.exe','Mail.exe','Editor.exe'];
 q.rows=Array.from({length:250},(_,i)=>({
   app:i<4?names[i]:'应用 '+i+'.exe',host:'s'+i+'.fixture.invalid',network:i%3?'TCP':'UDP',
   chain:['新加坡 01','日本 04','德国 03','直连'][i%4],rule:i%2?'DomainSuffix':'Match',
   down:i===2?8624772:1802005-1024*i,up:2124,started:Date.now()-i*12000-65000
 }));
 q.grants={tokens:q.rows.map((_,i)=>q.key(i+1)),all:q.key(501),count:289};
 q.deliver=(m=q.grants)=>p.accept(q.rows,'',m);
 q.reply=(patch={})=>p.completeClose({requestId:q.serial,id:'test',action:'closeConnections',ok:true,...patch});
 q.update({});q.show(true);q.deliver();
}
async function check(browser,width,height,theme,reducedMotion,full){
 const p=await browser.newPage({viewport:{width,height},locale:'zh-CN',offline:true,timezoneId:'Asia/Shanghai',reducedMotion});
 const problems=[];
 p.setDefaultTimeout(4500);
 p.on('pageerror',e=>problems.push(e.message));
 await p.route('**/*',r=>{problems.push('Outside request');return r.abort()});
 try{
   const clock=new Date('2026-12-27T16:40:00+08:00');
   await p.clock.install({time:clock});await p.clock.pauseAt(new Date(clock.getTime()+500));
   const source=read('index.html');
   // Inlining CSS must not activate stylesheets disabled with media="not all".
   const css=Array.from(source.matchAll(/<link\b(?![^>]*\bmedia\s*=\s*["']\s*not\s+all\s*["'])[^>]*\bhref="([\w.-]+\.css)(?:\?[^"]*)?"/gi),m=>read(m[1])).join('\n');
   const icons=source.match(/<svg[^>]+class="symbols"[\s\S]*?<\/svg>/)[0];
   const top=source.match(/<header id="top"[\s\S]*?<\/header>/)[0].replace('class="active"','')
     .replace('id="connectionsNav"','id="connectionsNav" class="active"');
   const bottom=source.match(/<footer id="bottom"[\s\S]*?<\/footer>/)[0];
   await p.setContent('<!doctype html><html lang="zh-CN" data-theme="'+theme+'"><meta charset="utf-8"><style>'+css+
     '</style><body data-theme="'+theme+'">'+icons+'<div id="shell">'+top+
     '<div></div><section id="connectionsPage"></section>'+bottom+'</div></body></html>');
   for(const asset of ['motion.js','connections.js'])await p.addScriptTag({content:read(asset)});
   await p.evaluate(setup);
   const find=s=>p.locator('#connectionsPage '+s),click=s=>find(s).click(),key=k=>p.keyboard.press(k);
   const picture=async scene=>{if(full||width===922)await p.screenshot({path:path.join(out,theme+'-'+width+'-'+scene+'.png'),animations:'disabled'})};
   const shot=async scene=>{
     const data=await p.evaluate(()=>{
       const issues=[];
       for(const el of document.querySelectorAll('.cn-head,.cn-head button,.cn-detail[open],.cn-confirming .cn-detail-body,.cn-detail-foot,.cn-detail-foot button')){
         const r=el.getBoundingClientRect();
         if(!r.width||!r.height)continue;
         if(r.left<0||r.right>innerWidth+1||r.top<0||r.bottom>innerHeight+1||
            el.scrollWidth>el.clientWidth+2||el.scrollHeight>el.clientHeight+2)issues.push([el.className,el.clientWidth,el.scrollWidth,el.clientHeight,el.scrollHeight]);
       }
       const html=qa.panel.root.outerHTML;
       if(qa.grants.tokens.some(key=>html.includes(key))||html.includes(qa.grants.all)||html.includes('fixture.invalid'))issues.push('private values in DOM');
       return issues;
     });
     assert.deepEqual(data,[],scene+' '+width+' '+JSON.stringify(data));
     await picture(scene);
   };
   const all='.cn-disconnect-all',row='tbody tr:first-child td.cn-col-app',one='.cn-disconnect';
   const status=()=>find('.cn-status').innerText(),count=()=>p.evaluate(()=>qa.closes.length);
   const update=patch=>p.evaluate(patch=>qa.update(patch),patch);
   const deliver=()=>p.evaluate(()=>qa.deliver());
   const reply=patch=>p.evaluate(patch=>qa.reply(patch),patch);
   const title=()=>find('#cnDetailHeading').innerText();
   const refresh=async()=>{await click('.cn-reload');await deliver()};
   assert(await find(all).isEnabled());
   assert.equal(await find('.cn-links .cn-value strong').innerText(),'289');
   assert.match(await find('.cn-count').innerText(),/250 \/ 289/);
   await shot('board');
   await click(row);assert.match(await find('dialog').innerText(),/Mail\.exe/);
   await shot('single');await click(one);
   assert.match(await title(),/断开这条/);
   assert(await find('.cn-keep').evaluate(b=>b===document.activeElement),'safe default focus');
   await shot('confirm-one');
   await key('Enter');assert.equal(await title(),'连接详情');assert.equal(await count(),0);
   assert(await find(one).evaluate(b=>b===document.activeElement));
   await key('Enter');await key('Escape');assert.equal(await title(),'连接详情');
   await click(one);await update({selected:'德国 03',busy:true});
   assert(await find('.cn-commit').isDisabled());await update({busy:false});
   assert(await find('.cn-commit').isEnabled());
   await click('.cn-commit');await p.evaluate(()=>qa.panel.submitClose());
   assert.equal(await count(),1);
   assert.deepEqual(await p.evaluate(()=>qa.closes[0]),{scope:'one',ticket:await p.evaluate(()=>qa.key(3)),confirmed:true});
   assert.equal(await status(),'正在断开');await shot('pending');
   assert.equal(await reply({requestId:10}),false);assert.equal(await reply({id:'other'}),false);
   assert.equal(await reply({action:'start'}),false);assert.equal(await count(),1);
   assert.equal(await reply({}),true);assert.equal(await reply({}),false);
   assert.equal(await p.evaluate(()=>qa.reads),2,'refresh once at completion');
   await deliver();await click(all);
   assert.match(await title(),/289/);assert.match(await find('dialog').innerText(),/另有 39 条/);
   await shot('confirm-all');
   await key('Escape');assert.equal(await count(),1);
   assert(!await find('dialog').isVisible());
   await deliver();await click(all);await key('F5');await click('.cn-commit');
   assert.deepEqual(await p.evaluate(()=>qa.closes[1]),{scope:'all',ticket:await p.evaluate(()=>qa.grants.all),confirmed:true});
   await key('Escape');assert(!await find('dialog').isVisible());
   await key('F5');assert(await find('.cn-reload').isDisabled());
   await find('.cn-search input').focus();
   assert.equal(await reply({ok:false}),true);await deliver();
   assert(await find('.cn-search input').evaluate(el=>el===document.activeElement));
   if(full){
     await find('.cn-search input').fill('Editor');
     assert(await find(all).isDisabled());
     await click(row);await click(one);await click('.cn-commit');
     assert.equal(await p.evaluate(()=>qa.closes.at(-1).ticket),await p.evaluate(()=>qa.key(4)),'filtered row bound to original token');
     assert(await reply({}));await deliver();await click('.cn-reset');
     await click('.cn-shield');assert(await find(all).isDisabled());
     await click(row);assert(await find(one).isDisabled());
     await key('Escape');await click('.cn-shield');await refresh();
     await click(all);await update({epoch:2});assert(!await find('dialog').isVisible());
     assert.equal(await count(),3);await deliver();
     await click(all);await p.clock.fastForward(40100);
     assert(await find('.cn-commit').isDisabled());
     assert.match(await find('.cn-close-risk').innerText(),/过期/);
     await p.evaluate(()=>qa.panel.submitClose());assert.equal(await count(),3);
     await key('Escape');await refresh();
     await click(row);await p.clock.fastForward(40100);assert(await find(one).isDisabled());
     await key('Escape');await refresh();
     await click(all);await p.evaluate(()=>{qa.refuse=true});
     await click('.cn-commit');
     assert.match(await find('.cn-close-risk').innerText(),/未发送/);assert.equal(await count(),3);
     await p.evaluate(()=>{qa.refuse=false});await click('.cn-keep');await deliver();
     await click('.cn-pause');await click(all);await click('.cn-commit');
     const n=await p.evaluate(()=>qa.reads);
     assert(await reply({}));assert.equal(await p.evaluate(()=>qa.reads),n+1);
     await deliver();assert.equal(await status(),'已暂停');
     await p.clock.fastForward(10000);assert.equal(await p.evaluate(()=>qa.reads),n+1);
     await click('.cn-pause');await deliver();
     await click(all);await click('.cn-commit');await p.evaluate(()=>qa.show(false));
     assert.equal(await reply({}),false);assert(!await find('dialog').isVisible());
     assert(await p.evaluate(()=>qa.panel.grants===null&&qa.panel.allGrant===null&&qa.panel.closing===null&&qa.panel.timer===null&&qa.panel.grantTimer===null));
     await p.evaluate(()=>qa.show(true));await deliver();
     for(const key of ['testing','parallel','runtimeMissing','libraryClosed','uncertain']){
       await update({[key]:true});await deliver();assert(!await find(all).isVisible(),key);
       await click(row);assert(!await find(one).count());await click('.cn-close');
       await update({[key]:false});await deliver();assert(await find(all).isEnabled(),key);
     }
     for(const kind of ['missing','count','extra','duplicate','empty']){
       await click('.cn-reload');
       await p.evaluate(k=>{
         const g=structuredClone(qa.grants);
         if(k==='empty')delete g.tokens;
         if(k==='count')g.count=20;
         if(k==='extra')g.tokens.push(qa.key(888));
         if(k==='duplicate')g.tokens[3]=g.all;
         qa.deliver(k==='missing'?null:g);
       },kind);
       assert(await find(all).isDisabled());
       await click(row);assert(!await find(one).count());await click('.cn-close');
     }
     await refresh();
     // A refresh already in flight reaches the protected row after
     // pointerdown. It may invalidate handles, never change the target.
     await click('.cn-reload');await find(row).hover();await p.mouse.down();await deliver();await p.mouse.up();
     assert.equal(await title(),'连接详情');assert(!await find(one).count(),'held snapshot must not substitute newer tickets');
     await key('Escape');await refresh();await click(all);await click('.cn-commit');
     await p.clock.fastForward(27100);
     assert(!await find('dialog').isVisible());assert.equal(await reply({}),false);await deliver();
     assert.equal(await count(),6);
     await click(all);await update({running:false,status:'stopped'});assert(!await find('dialog').isVisible());
     assert(!await find(all).isVisible());assert.equal(await count(),6);
   }
   assert.deepEqual(problems,[]);
   console.log('PASS connection management',theme,width,height,full?'state, privacy, stale-action, timeout and transport guards':'pointer, keyboard, snapshot bounds and readback');
 }finally{await p.close()}
}
async function bridge(browser) {
 const p=await browser.newPage({viewport:{width:1272,height:836},offline:true,reducedMotion:'reduce'});
 const problems=[];
 p.setDefaultTimeout(4500);
 p.on('pageerror',e=>problems.push(e.message));
 await p.route('**/*',r=>{problems.push('Outside request');return r.abort()});
 try {
   const body=read('index.html').replace(/<script\b[^>]*>[\s\S]*?<\/script>/gi,'').match(/<body[^>]*>[\s\S]*?(?=<\/body>)/i)[0];
   await p.setContent('<!doctype html><html lang="zh-CN"><meta charset="utf-8"><style>'+read('style.css')+
     read('connections.css')+'</style>'+body+'</body></html>');
   for(const file of ['motion.js','connections.js','policies.js','client.js'])await p.addScriptTag({content:read(file)});
   const rows=await p.evaluate(()=>{
     const b=window.capture={out:[],events:[],logs:[]};
     const c=b.c=new OrbitClient({post:m=>b.out.push(m),notify:(...x)=>b.events.push(x),record:x=>b.logs.push(x)});
     document.getElementById('connectionsPage').hidden=false;
     c.state={profileId:'owned',epoch:12,status:'running',running:true,testing:false,busy:false,profiles:[]};
     c.connections.update(c.state);
     c.visibility('connections',true);
     const data={type:'connectionRows',epoch:12,requestId:c.connRequest,rows:[{app:'Test.exe',network:'UDP',host:'private.fixture.invalid'}],
       manage:{tokens:['a'.repeat(32)],all:'b'.repeat(32),count:1},error:''};
     c.receive({...data,requestId:c.connRequest+1});
     const stale=c.connections.rows.length;
     c.receive(data);
     return {stale,sent:b.out[0],accepted:c.connections.rows.length};
   });
   assert.deepEqual(rows,{stale:0,sent:{type:'client',action:'connections',epoch:12,requestId:1},accepted:1});
   await p.locator('#connectionsPage .cn-disconnect-all').click();
   await p.locator('#connectionsPage .cn-commit').click();
   const result=await p.evaluate(()=>{
     const {c,out,events,logs}=capture;
     const reply={type:'clientResult',action:'closeConnections',requestId:2,id:'owned',ok:true,message:'核对完成'};
     c.receive({...reply,id:'obsolete'});
     c.receive(reply);
     c.receive(reply);
     return {out,events,logs};
   });
   assert.deepEqual(result.out.slice(1),[
     {type:'client',action:'closeConnections',epoch:12,id:'owned',requestId:2,scope:'all',ticket:'b'.repeat(32),confirmed:true},
     {type:'client',action:'connections',epoch:12,requestId:3}
   ]);
   assert.deepEqual(result.events,[['核对完成','ok']]);
   assert.deepEqual(result.logs,['核对完成']);
   assert.deepEqual(problems,[]);
   console.log('PASS OrbitClient request envelope, session gating, one result and single refresh');
 } finally {await p.close()}
}
(async()=>{
 const b=await chromium.launch({headless:true,executablePath:process.env.ORBIT_CHROME||'C:/Program Files/Google/Chrome/Application/chrome.exe',
   args:['--disable-background-networking','--disable-sync','--disable-component-update']});
 try{
   await bridge(b);
   await check(b,1272,836,'midnight','no-preference',true);
   await check(b,922,560,'glacier','reduce',false);
   await check(b,980,620,'aurora','reduce',false);
   await check(b,1440,900,'space','no-preference',false);
   await check(b,1920,1080,'tactical','no-preference',false);
 }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
