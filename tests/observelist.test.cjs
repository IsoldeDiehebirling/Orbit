'use strict';
// Actual app styles, local synthetic labels and Playwright events only.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'),output=path.join(root,'build','board331'),web=path.join(root,'web');
fs.mkdirSync(output,{recursive:true});
let html=fs.readFileSync(path.join(web,'index.html'),'utf8').split('</defs></svg>')[0].replace(/<script\b[^>]*>[\s\S]*?<\/script>/gi,'')+'</defs></svg>';
if(!html.includes('observelist.css'))html=html.replace('</head>','<link rel="stylesheet" href="observelist.css"></head>');
html+='<div id="shell" style="display:grid;grid-template-rows:1fr;place-items:center"><div id="pane" style="background:var(--surface);width:394px;height:608px"></div></div><script src="observelist.js"></script></body></html>';
const issues=[];
const tick=p=>p.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(()=>resolve(true)))));
const active=p=>p.evaluate(()=>document.activeElement.dataset.name||document.activeElement.className);
const events=p=>p.evaluate(()=>qa.events.splice(0));
const read=p=>p.evaluate(()=>({
 pin:qa.state.pin,peek:qa.state.peek,active:qa.state.active,top:qa.list.list.scrollTop,region:qa.list.select.value,query:qa.list.query.value,
 count:qa.list.count.textContent,size:qa.list.visible.length,rows:document.querySelectorAll('.obl-node').length,
 height:qa.list.rowHeight,selected:document.querySelector('.obl-node[aria-pressed=true]')?.dataset.name||'',
 tabbable:[...document.querySelectorAll('.obl-node[tabindex="0"]')].map(x=>x.dataset.name)
}));
async function setup(browser,touch=false){
 const p=await browser.newPage({viewport:{width:556,height:1060},locale:'zh-CN',deviceScaleFactor:1.5,hasTouch:touch,serviceWorkers:'block'});
 p.setDefaultTimeout(5500);
 p.on('pageerror',e=>issues.push(e.message));
 p.on('console',msg=>{if(msg.type()==='error')issues.push(msg.text())});
 await p.route('**/*',route=>{
   const url=new URL(route.request().url());
   if(url.origin==='https://orbit.local'){
     if(url.pathname==='/index.html')return route.fulfill({contentType:'text/html',body:html});
     if(/^\/(?:[a-z][a-z0-9_-]*\.css|observelist\.js)$/.test(url.pathname))return route.fulfill({path:path.join(web,url.pathname)});
   }
   issues.push('unexpected resource '+url.pathname);
   return route.abort();
 });
 await p.goto('https://orbit.local/index.html');
 await p.evaluate(()=>{
   const qa=window.qa={events:[],state:{active:'美国 03',pin:'',peek:''},rows:[]};
   const samples=[
     ['美国 03','US','美国',149],['日本 02','JP','日本',66],['香港 07','HK','香港',43],
     ['新加坡 03','SG','新加坡',0],['新加坡 11','SG','新加坡',-1],
     ['南方线路 01','','',-1],['JP 23','JP','日本',68],['北欧 01','IS','冰岛',94],['上海 03','CN','中国',31],
     ['美国 ０３','US','美国',171],['美国03','US','美国',125],
     ['🌐 一条很长的线路'.repeat(17),'US','美国',65535],['冲突地区 03','','',52],
     ['US 800','US','美国',132],['新西兰 01','NZ','新西兰',222],['阿拉伯联合酋长国 01','AE','阿拉伯联合酋长国',189],
     ['<img src="deny" onerror="alert(0)">','CA','加拿大',152]
   ];
   qa.row=([name,code,place,ms],i)=>({name,code,place,ms,time:'09:35:'+String(i%60).padStart(2,'0'),conflict:i===12,source:!code?'':i%3===2?'按名称推测':'地区分组'});
   qa.fill=(length=2048)=>{
     qa.rows=Array.from({length},(_,i)=>qa.row(samples[i]||['香港 '+(10000+i),'HK','香港',22+i%123],i));
     qa.list.sync(qa.rows,{...qa.state});
   };
   qa.draw=()=>qa.list.mark({...qa.state});
   qa.mount=()=>{
     qa.list=new OrbitObserveList({root:document.querySelector('#pane'),
       onPin(name){qa.events.push(['pin',name]);qa.state.pin=name;qa.state.peek='';qa.draw()},
       onReset(){qa.events.push(['reset']);qa.state.pin='';qa.draw()},
       onInspect(name,source){qa.events.push([source,name]);if(!qa.state.pin)qa.state.peek=name;qa.draw()},
       onLeave(){qa.events.push(['leave']);qa.state.peek='';qa.draw()}
     });
     qa.fill();
   };
   qa.mount();
 });
 await tick(p);
 return p;
}
async function layout(p){
 const sets=[['midnight',394,608],['glacier',472,1000],['tactical',300,260],['aurora',331,331],['space',355,532]];
 for(const [theme,width,height] of sets){
   await p.evaluate(({theme,width,height})=>{
     document.documentElement.dataset.theme=document.body.dataset.theme=theme;
     const el=document.getElementById('pane');
     el.style.width=width+'px';el.style.height=height+'px';
     qa.state.pin='日本 02';qa.draw();qa.list.reveal('美国 03',false);
   },{theme,width,height});
   await tick(p);
   const result=await p.evaluate(()=>{
    const list=qa.list;
    const bad=[];
    for(const el of document.querySelectorAll('.obl-panel,.obl-scroll,.obl-node,.obl-field,.obl-info,.obl-tools,.obl-code,.obl-measure,.obl-main,.obl-reset')){
      if(el.hidden)continue;
      const r=el.getBoundingClientRect(),outer=document.querySelector('#pane').getBoundingClientRect();
      if(r.left<outer.left-1||r.right>outer.right+1||el.scrollWidth>el.clientWidth+1||(!el.matches('.obl-scroll')&&el.scrollHeight>el.clientHeight+1))bad.push([el.className,r.width,r.height,el.scrollWidth,el.scrollHeight]);
    }
    const under=document.querySelector('.obl-node');
    return {bad,h:list.rowHeight,rendered:under.getBoundingClientRect().height,n:list.rendered.size,viewRows:list.list.clientHeight/list.rowHeight};
   });
   assert.deepEqual(result.bad,[],theme+' '+JSON.stringify(result.bad));
   assert(Math.abs(result.rendered-result.h)<.04);
   assert(Math.abs(result.viewRows-Math.round(result.viewRows))<.01,'no partial row at rest');
   assert(result.viewRows>=3.45&&result.n<34,JSON.stringify(result));
   await p.locator('#pane').screenshot({path:path.join(output,theme+'-'+width+'.png'),animations:'disabled'});
 }
 await p.evaluate(()=>{qa.state.pin='';qa.draw()});
 await p.emulateMedia({reducedMotion:'reduce'});
 assert.equal(await p.locator('.obl-code').first().evaluate(e=>getComputedStyle(e).transitionDuration),'0s');
 console.log('PASS five palettes and sizes, 150% density, reduced motion, bounded visible rows');
}
async function keys(p){
 const q=p.locator('.obl-query'),select=p.locator('.obl-region');
 await p.evaluate(()=>qa.list.focus());
 assert.equal(await active(p),'obl-query');
 await q.fill('HK7');
 assert.equal((await read(p)).size,1);
 await q.fill('ｕｓ　０３');
 assert.equal((await read(p)).size,3);
 await p.keyboard.press('ArrowDown');
 assert.equal(await active(p),'美国 03');
 await p.keyboard.press('ArrowDown');
 assert.equal(await active(p),'美国 ０３');
 await p.keyboard.press('Enter');
 assert.equal((await read(p)).selected,'美国 ０３');
 await p.keyboard.press('Space');
 assert.equal((await read(p)).pin,'');
 await p.keyboard.press('Escape');
 assert.equal((await read(p)).size,2048);
 await select.selectOption('SG');
 await q.fill('新加坡 11');
 assert.equal((await read(p)).size,1);
 assert.equal(await p.locator('.obl-ms').first().textContent(),'暂无记录');
 await p.keyboard.press('Escape');
 assert.equal((await read(p)).region,'SG');
 assert.equal((await read(p)).size,2);
 assert.equal(await p.locator('.obl-ms').first().textContent(),'未成功');
 await p.keyboard.press('Escape');
 assert.equal((await read(p)).region,'');
 await p.evaluate(()=>qa.list.filter('ZZ'));
 assert.equal((await read(p)).size,2);
 assert.equal(await p.locator('.obl-node[data-conflict] .obl-place').textContent(),'地区有冲突');
 await p.evaluate(()=>qa.list.filter('CA'));
 assert.equal(await p.locator('.obl-title img').count(),0);
 assert.equal(await p.locator('.obl-title').textContent(),'<img src="deny" onerror="alert(0)">');
 await q.fill('找不到');
 assert.equal((await read(p)).size,0);
 await p.locator('.obl-all').click();
 assert.equal((await read(p)).size,2048);
 await q.evaluate(el=>{
   el.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true}));
   el.value='日本';
   el.dispatchEvent(new InputEvent('input',{bubbles:true,isComposing:true}));
   el.dispatchEvent(new KeyboardEvent('keydown',{bubbles:true,isComposing:true,key:'Enter'}));
 });
 assert.equal((await read(p)).size,2048);
 await q.evaluate(el=>el.dispatchEvent(new CompositionEvent('compositionend',{bubbles:true})));
 assert.equal((await read(p)).size,2);
 await q.fill('不存在');
 await p.locator('.obl-clear').click();
 await p.keyboard.press('ArrowUp');
 assert.equal(await active(p),'香港 12047');
 await p.keyboard.press('PageUp');
 assert.notEqual(await active(p),'香港 12047');
 await p.keyboard.press('Home');
 assert.equal(await active(p),'美国 03');
 await p.keyboard.press('End');
 assert.equal(await active(p),'香港 12047');
 await p.keyboard.press('/');
 assert.equal(await active(p),'obl-query');
 await tick(p);
 await events(p);
 console.log('PASS width folding, exact identity, region filters, IME, empty state, keyboard navigation');
}
async function updates(p){
 await p.evaluate(()=>qa.list.reveal('香港 10843'));
 const name=await active(p),before=await read(p);
 assert.equal(name,'香港 10843');
 await tick(p);
 assert.deepEqual(await events(p),[]);
 await p.evaluate(()=>{
   qa.rows=qa.rows.map((x,i)=>({...x,ms:i===843?56:x.ms}));
   qa.list.sync(qa.rows,qa.state);
 });
 assert.equal(await active(p),name);
 assert.equal((await read(p)).top,before.top);
 assert.equal(await p.locator('.obl-node[data-name="香港 10843"] .obl-ms').textContent(),'56 ms');
 await p.evaluate(()=>{qa.rows.reverse();qa.list.sync(qa.rows,qa.state)});
 await tick(p);
 assert.equal(await active(p),name);
 const inView=await p.evaluate(()=>{
   const r=document.activeElement.getBoundingClientRect(),v=document.querySelector('.obl-scroll').getBoundingClientRect();
   return r.top>=v.top-2&&r.bottom<=v.bottom+2;
 });
 assert(inView);
 await p.evaluate(()=>{qa.rows=qa.rows.filter(x=>x.name!=='香港 10843');qa.list.sync(qa.rows,qa.state)});
 assert.equal(await active(p),'obl-query');
 await p.evaluate(()=>qa.fill());
 await p.evaluate(()=>{qa.list.filter('JP');qa.list.query.value='日本';qa.list.query.dispatchEvent(new InputEvent('input',{bubbles:true}))});
 await events(p);
 assert.equal(await p.evaluate(()=>qa.list.reveal('美国 03')),true);
 assert.equal((await read(p)).query,'');
 assert.equal((await read(p)).region,'');
 assert.equal(await active(p),'美国 03');
 assert.equal(await p.evaluate(()=>qa.list.reveal('not in list')),false);
 await tick(p);
 assert.deepEqual(await events(p),[]);
 await p.evaluate(()=>{
   const visible=document.querySelector('.obl-node[data-name="美国 03"]');
   for(let i=0;i<80;i++){
     qa.rows[i].ms=100+i;qa.list.sync(qa.rows,qa.state);
   }
   if(visible!==document.querySelector('.obl-node[data-name="美国 03"]'))throw Error('unstable row');
 });
 assert((await read(p)).rows<32);
 console.log('PASS 2,048-node live updates, focus, reordering, removal, map reveal, no implicit actions');
}
async function handoff(p){
 const row=p.locator('.obl-node[data-name="日本 02"]');
 await p.mouse.move(0,0);
 await row.hover();
 await events(p);
 await p.evaluate(()=>qa.list.reveal('香港 10777',false));
 await tick(p);
 assert.deepEqual(await events(p),[],'a map jump must be a silent list update');
 await p.evaluate(()=>qa.list.reveal('日本 02',true));
 await tick(p);
 await row.hover();
 await p.mouse.down();
 await p.evaluate(()=>{
   qa.state.active='日本 02';qa.draw();
 });
 await p.mouse.up();
 assert.equal((await read(p)).pin,'','the target became current before release');
 await p.evaluate(()=>{
   qa.state.active='美国 03';qa.draw();
 });
 await row.hover();
 await p.mouse.down();
 await p.evaluate(()=>{
   qa.rows[1].place='';qa.rows[1].code='';qa.rows[1].source='';
   qa.list.sync(qa.rows,qa.state);
 });
 await p.mouse.up();
 assert.equal((await read(p)).pin,'','the same display label now points to an unknown region');
 await p.evaluate(()=>qa.fill());
 await row.click();
 await p.locator('.obl-region').selectOption('HK');
 await p.locator('.obl-reset').click();
 assert.equal((await read(p)).pin,'');
 assert.equal((await read(p)).region,'HK','unpin keeps the current filter');
 await p.evaluate(()=>qa.list.filter('KR'));
 assert.equal((await read(p)).size,0,'no matches, do not silently broaden the filter');
 await p.evaluate(()=>{
   qa.list.filter('');
   document.getElementById('pane').hidden=true;
   qa.list.reveal('香港 10237',true);
 });
 await tick(p);
 await p.evaluate(()=>{document.getElementById('pane').hidden=false});
 await tick(p);
 assert.equal(await active(p),'香港 10237');
 await p.evaluate(()=>qa.list.reveal('美国 03',true));
 await tick(p);
 await events(p);
 console.log('PASS silent reveal, view resume, stale presses and filtered unpin');
}
async function pointers(p){
 const row=p.locator('.obl-node[data-name="日本 02"]');
 await p.mouse.move(0,0);
 await row.hover();
 assert.equal((await read(p)).peek,'日本 02');
 await events(p);
 await row.click();
 assert.equal((await read(p)).pin,'日本 02');
 assert.deepEqual((await events(p)).filter(e=>e[0]==='pin'),[['pin','日本 02']]);
 await p.locator('.obl-reset').click();
 assert.equal((await read(p)).pin,'');
 await events(p);
 await row.hover();
 await p.mouse.down();
 await p.evaluate(()=>{qa.rows=qa.rows.filter(x=>x.name!=='日本 02');qa.list.sync(qa.rows,qa.state)});
 await p.mouse.up();
 assert.equal((await read(p)).pin,'');
 await p.evaluate(()=>qa.fill());
 await row.hover();
 await p.mouse.down();
 await p.mouse.move(...await row.evaluate(el=>{const r=el.getBoundingClientRect();return [r.left+20,r.top+20]}));
 await p.mouse.up();
 assert.equal((await read(p)).pin,'');
 await events(p);
 await row.hover();
 await p.mouse.down();
 await p.evaluate(()=>{qa.list.list.scrollTop=8000});
 await tick(p);
 await p.mouse.up();
 assert.equal((await read(p)).pin,'');
 assert.equal((await read(p)).peek,'');
 await p.evaluate(()=>qa.list.reveal('香港 07',false));
 await tick(p);
 await p.locator('.obl-node[data-name="香港 07"]').click();
 assert.equal((await read(p)).pin,'香港 07');
 await p.locator('.obl-node[data-name="香港 07"]').click();
 assert.equal((await read(p)).pin,'');
 console.log('PASS hover, lock, reset, removed row, drag and scrolling safety');
}
async function stress(p){
 await p.mouse.move(0,0);
 await p.evaluate(()=>{
   // Deliver the scroll event before the resize observer in the same frame.
   qa.list.reveal('香港 12047',true);
   document.getElementById('pane').style.height='260px';
 });
 await tick(p);await events(p);
 for(const height of [260,608,260,1000,360]){
   await p.evaluate(h=>document.getElementById('pane').style.height=h+'px',height);
   await tick(p);
   assert.equal(await active(p),'香港 12047');
   assert(await p.evaluate(()=>{
     const s=qa.list.list.getBoundingClientRect(),r=document.activeElement.getBoundingClientRect();
     return r.top>=s.top-1&&r.bottom<=s.bottom+1;
   }),'focused row remained visible at '+height);
 }
 const max=await p.evaluate(()=>{
   const list=qa.list;
   let peak=0;
   for(let i=0;i<48;i++){
     const pivot=i*277%qa.rows.length,wanted=qa.rows[(i*43+71)%qa.rows.length].name;
     const reordered=qa.rows.slice(pivot).concat(qa.rows.slice(0,pivot));
     list.sync(reordered,qa.state);
     list.reveal(wanted,true);
     if(document.activeElement.dataset.name!==wanted)throw Error('missing focus');
     const v=list.list.getBoundingClientRect(),r=document.activeElement.getBoundingClientRect();
     if(r.top<v.top-1||r.bottom>v.bottom+1)throw Error('row clipped');
     if(list.items.querySelectorAll('[tabindex="0"]').length!==1)throw Error('keyboard target');
     let last=-1;
     for(const row of list.items.children){
       const index=list.index.get(row.dataset.name);
       if(index<=last)throw Error('reading order');
       last=index;
     }
     peak=Math.max(peak,list.items.childElementCount);
   }
   return peak;
 });
 await tick(p);
 assert.deepEqual(await events(p),[]);
 assert(max<32);
 console.log('PASS resizing a focused final row, 48 reorder/locate cycles with one tab stop');
}
async function dispose(p){
 const info=await p.evaluate(()=>{
   qa.events.length=0;
   const old=qa.list,node=document.querySelector('.obl-node');
   old.destroy();old.destroy();node?.click();old.query.dispatchEvent(new InputEvent('input'));
   qa.mount();
   for(let i=0;i<12;i++){qa.list.destroy();qa.mount()}
   qa.list.sync([],{});
   return {rows:old.rows.size,items:old.items.childElementCount,events:qa.events.slice(),panels:document.querySelectorAll('.obl-panel').length};
 });
 assert.deepEqual(info,{rows:0,items:0,events:[],panels:1});
 assert(await p.locator('.obl-none').isVisible());
 console.log('PASS old event disposal and repeated mounts');
}
async function touches(browser){
 const p=await setup(browser,true);
 try{
   await p.evaluate(()=>{const e=document.getElementById('pane');e.style.width='300px';e.style.height='260px'});
   await tick(p);
   const row=p.locator('.obl-node[data-name="日本 02"]');
   await row.tap();
   assert.equal((await read(p)).pin,'日本 02');
   await row.tap();
   assert.equal((await read(p)).pin,'');
   assert.deepEqual((await events(p)).filter(e=>e[0]!=='leave'),[['pin','日本 02'],['reset']]);
   await p.evaluate(()=>{
     const node=document.querySelector('.obl-node');
     for(const type of ['pointerdown','pointercancel','click']){
       node.dispatchEvent(new PointerEvent(type,{bubbles:true,isPrimary:true,pointerType:'touch',pointerId:7,detail:1}));
     }
   });
   assert.equal((await read(p)).pin,'');
   await p.locator('#pane').screenshot({path:path.join(output,'touch.png')});
   console.log('PASS touch taps and scroll cancellation');
 }finally{await p.close()}
}
(async()=>{
 const browser=await chromium.launch({executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',headless:true});
 try{
  const p=await setup(browser);
  try{await layout(p);await keys(p);await updates(p);await handoff(p);await pointers(p);await stress(p);await dispose(p)}
  finally{await p.close()}
  await touches(browser);
  assert.deepEqual(issues,[]);
  console.log('PASS only local resources requested, no browser errors');
 }finally{await browser.close()}
})().catch(error=>{console.error(error);process.exitCode=1});
