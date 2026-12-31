'use strict';
// Offline, isolated view test. Synthetic names only, no native page or bridge.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const base=path.join(__dirname,'..'),web=path.join(base,'web'),output=path.join(base,'build','watchlist340');
fs.mkdirSync(output,{recursive:true});
const head=fs.readFileSync(path.join(web,'index.html'),'utf8').split('</defs></svg>')[0].replace(/<script\b[^>]*>[\s\S]*?<\/script>/gi,'');
const html=head+'</defs></svg>'+
  '<div id="shell" style="display:grid;grid-template-rows:1fr;place-items:center">'+
  '<div id="pane" style="background:var(--surface);width:426px;height:595px"></div></div>'+
  '<script src="motion.js"></script><script src="observelist.js"></script></body></html>';
const errors=[],next=p=>p.evaluate(()=>new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(()=>done(true)))));
const node=name=>'.obl-node[data-name="'+name+'"]',star=name=>'.obl-star[data-name="'+name+'"]';
const state=p=>p.evaluate(()=>({
  terms:qa.list.query.value,filter:qa.list.select.value,only:qa.list.starred,visible:qa.list.visible.length,
  stars:[...qa.stars],starChanges:qa.starChanges,locked:qa.locked.slice(),filters:qa.filters.slice(),
  focus:document.activeElement.className,name:document.activeElement.dataset.name||'',
  scroll:qa.list.list.scrollTop,tab:qa.list.items.querySelectorAll('[tabindex="0"]').length
}));
async function fixture(browser,touch=false){
  const p=await browser.newPage({viewport:{width:630,height:820},deviceScaleFactor:1.5,locale:'zh-CN',
    hasTouch:touch,serviceWorkers:'block',reducedMotion:touch?'reduce':'no-preference'});
  p.setDefaultTimeout(5000);
  p.on('pageerror',e=>errors.push(e.message));
  p.on('console',e=>{if(e.type()==='error')errors.push(e.text())});
  await p.route('**/*',req=>{
    const url=new URL(req.request().url());
    if(url.origin==='https://orbit.local'){
      if(url.pathname==='/index.html')return req.fulfill({body:html,contentType:'text/html'});
      if(/^\/(?:[\w-]+\.css|(?:motion|observelist)\.js)$/.test(url.pathname))return req.fulfill({path:path.join(web,url.pathname)});
    }
    errors.push('unexpected resource '+url.pathname);return req.abort();
  });
  await p.goto('https://orbit.local/index.html');
  await p.evaluate(()=>{
    const qa=window.qa={stars:new Set(),rows:[],filters:[],locked:[],starChanges:0,marks:{active:'美国 03',pin:'',peek:''}};
    const sample=[['美国 03','US','美国'],['日本 02','JP','日本'],['香港 07','HK','香港'],
      ['美国 ０３','US','美国'],['日本 01','JP','日本'],['<img onerror=bad> ','US','美国'],
      ['Cafe\u0301 · 苏黎世 05','CH','瑞士'],['🌐 很长的节点名称'.repeat(15),'DE','德国'],['未指定 09','','']];
    for(let i=0;i<2048;i++){
      const [name,code,place]=sample[i]||['香港备用 '+(10000+i),'HK','香港'];
      qa.rows.push({name,code,place,time:'23:55:18',ms:55+i%106,conflict:false,source:code?'地区分组':''});
    }
    qa.mount=()=>{
      qa.list=new OrbitObserveList({root:document.querySelector('#pane'),stars:qa.stars,
        onFilter:value=>qa.filters.push(value),onStars:()=>qa.starChanges++,
        onPin:value=>{qa.locked.push(value);qa.marks.pin=value;qa.list.mark(qa.marks)},
        onReset:()=>{qa.marks.pin='';qa.list.mark(qa.marks)}});
      qa.list.sync(qa.rows,qa.marks);
    };
    qa.mount();
  });
  await next(p);
  return p;
}
async function stars(p,touch){
  const click=selector=>touch?p.locator(selector).tap():p.locator(selector).click();
  const key=value=>p.keyboard.press(value);
  await click(star('日本 02'));
  assert.deepEqual((await state(p)).stars,['日本 02']);
  assert.equal(await p.locator(star('日本 02')).getAttribute('aria-pressed'),'true');
  assert.equal(await p.locator(node('日本 02')).getAttribute('aria-pressed'),'false');
  await p.locator('.obl-query').focus();
  for(const k of ['ArrowDown','s','ArrowRight','ArrowDown','ArrowDown','Enter','ArrowLeft'])await key(k);
  let s=await state(p);
  assert.equal(s.focus,'obl-node');
  assert.equal(s.name,'香港 07');
  assert.deepEqual(s.stars,['日本 02','美国 03','香港 07']);
  assert.deepEqual(s.locked,[]);
  assert.equal(s.starChanges,3);
  assert.equal(s.tab,1);
  await click('.obl-stars');
  assert.equal((await state(p)).visible,3);
  await p.locator('.obl-region').selectOption('JP');
  await p.locator('.obl-query').fill('jp2');
  let saved=await p.evaluate(()=>qa.list.bookmark());
  await p.evaluate(saved=>{qa.list.destroy();qa.mount();qa.list.restore(saved)},saved);
  await next(p);
  s=await state(p);
  assert.equal(s.only,true);assert.equal(s.filter,'JP');assert.equal(s.terms,'jp2');assert.equal(s.visible,1);
  assert.deepEqual(s.filters,['JP','JP']);
  await p.evaluate(()=>{qa.list.filter('US');qa.list.filter('US')});
  s=await state(p);
  assert.equal(s.only,false);assert.equal(s.filter,'US');assert.equal(s.terms,'');assert.equal(s.visible,3);
  assert.deepEqual(s.filters,['JP','JP','US']);
  await click('.obl-clear-filters');
  assert.equal((await state(p)).visible,2048);
  await click('.obl-stars');
  await click(star('美国 03'));
  s=await state(p);
  assert.equal(s.visible,2);assert.equal(s.name,'日本 02');assert.equal(s.focus,'obl-star');
  await click(star('日本 02'));await click(star('香港 07'));
  s=await state(p);
  assert.equal(s.visible,0);assert.equal(s.focus,'obl-stars');assert.equal(s.starChanges,6);
  assert.deepEqual(s.locked,[]);
  await key('Escape');
  assert.equal((await state(p)).visible,2048);
  await click(star('美国 ０３'));
  assert.equal(await p.locator(star('美国 03')).getAttribute('aria-pressed'),'false');
  assert.equal(await p.locator(star('美国 ０３')).getAttribute('aria-pressed'),'true');
  await click(node('日本 02'));await click(star('日本 02'));
  assert.deepEqual((await state(p)).locked,['日本 02']);
  assert.equal(await p.locator(node('日本 02')).getAttribute('aria-pressed'),'true');
  console.log('PASS session stars with pointer, S, keyboard actions, exact names, independent comparison, restore and explicit area',touch?'touch':'mouse');
}
async function details(p){
  const query=p.locator('.obl-query'),hits=q=>p.locator(q+' .obl-match').allTextContents();
  await query.fill('ｕｓ　０３');
  assert.deepEqual(await hits('.obl-title'),['03','０３']);
  assert.deepEqual(await hits('.obl-code'),['US','US']);
  await query.fill('café');
  assert.deepEqual(await hits('.obl-title'),['Cafe\u0301']);
  await query.fill('<img');
  assert.deepEqual(await hits('.obl-title'),['<img']);
  assert.equal(await p.locator('.obl-title img').count(),0);
  await query.fill('未定位');assert.deepEqual(await hits('.obl-place'),['地区未知']);
  await query.fill('美国');
  assert.deepEqual(await hits('.obl-title'),['美国','美国']);
  await query.evaluate(e=>{
    e.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true}));
    e.value='日本';e.dispatchEvent(new InputEvent('input',{bubbles:true,isComposing:true}));
  });
  assert.deepEqual(await hits('.obl-title'),['美国','美国']);
  await query.evaluate(e=>e.dispatchEvent(new CompositionEvent('compositionend',{bubbles:true})));
  assert.deepEqual(await hits('.obl-title'),['日本','日本']);
  await query.fill('');
  assert.equal(await p.locator('.obl-match').count(),0);
  await p.locator('.obl-node:has-text("很长的节点名称")').hover();
  await p.locator('.obl-full-name').waitFor({state:'visible'});
  assert(await p.evaluate(()=>qa.list.tip.textContent===qa.rows[7].name&&qa.list.tip.scrollHeight<=qa.list.tip.clientHeight+1));
  await p.mouse.move(1,1);assert(await p.locator('.obl-full-name').isHidden());
  console.log('PASS safe search highlights, Unicode spans, composition handoff, truncated-name popover');
}
async function geo(p,touch){
  const before=await state(p);
  await p.evaluate(()=>qa.list.highlightRegion('jp'));
  assert.deepEqual(await p.locator('.obl-node[data-glow]').evaluateAll(rows=>rows.map(r=>r.dataset.name)),['日本 02','日本 01']);
  assert.deepEqual(await state(p),before);
  await p.evaluate(()=>{qa.list.highlightRegion('HK');qa.list.list.scrollTop=57535});
  await next(p);
  assert.equal(await p.locator('.obl-node[data-glow]').count()>5,true);
  assert(await p.locator('.obl-locate').isVisible());
  await p.evaluate(()=>qa.list.highlightRegion(''));
  assert.equal(await p.locator('.obl-node[data-glow]').count(),0);
  await p.locator('.obl-locate').click();
  let s=await state(p);
  assert.equal(s.name,'美国 03');assert.equal(s.scroll,0);
  assert(await p.locator('.obl-locate').isHidden());
  await p.evaluate(()=>{qa.list.filter('JP');qa.list.only.click()});
  assert(await p.locator('.obl-locate').isVisible());
  await p.locator('.obl-locate').click();
  s=await state(p);
  assert.equal(s.name,'美国 03');assert.equal(s.visible,2048);assert.equal(s.only,false);assert.equal(s.filter,'');
  assert.equal(await p.evaluate(()=>qa.marks.pin),'日本 02');
  const report=await p.evaluate(()=>{
    const list=qa.list,first=list.rendered.get('美国 03');
    qa.rows[0].ms++;list.sync(qa.rows,qa.marks);
    const animations=first.delay.getAnimations().length,active=document.activeElement;
    let max=0;
    for(let i=0;i<80;i++){
      list.highlightRegion(i%2?'JP':'US');
      qa.rows[0].ms++;
      list.sync(qa.rows,qa.marks);
      max=Math.max(max,first.delay.getAnimations().length);
      if(list.rendered.get('美国 03')!==first||document.activeElement!==active)throw Error('Lost focus or anchor');
    }
    list.highlightRegion('');
    return {rows:list.rendered.size,animations,max};
  });
  assert(report.rows<30);
  assert.equal(report.animations,touch?0:1);
  assert.equal(report.max,touch?0:1);
  console.log('PASS bidirectional region feedback, return to current, motion cap, stable focus',JSON.stringify(report));
}
async function layouts(p,touch){
  await p.evaluate(()=>{qa.list.filter('HK');qa.list.query.value='备用';qa.list.apply()});
  for(const [width,height,theme] of [[213,151,'midnight'],[282,231,'midnight'],[300,264,'tactical'],[345,388,'glacier'],[369,513,'aurora'],[440,710,'space']]){
    await p.evaluate(({width,height,theme})=>{
      const pane=document.getElementById('pane');
      pane.style.width=width+'px';pane.style.height=height+'px';
      document.body.dataset.theme=document.documentElement.dataset.theme=theme;
    },{width,height,theme});
    await next(p);
    const bad=await p.evaluate(()=>{
      const out=[];
      for(const e of document.querySelectorAll('.obl-panel,.obl-info,.obl-tools,.obl-entry,.obl-node,.obl-star,.obl-count,.obl-main,.obl-ms,.obl-time,.obl-measure')){
        if(!e.getClientRects().length)continue;
        if(e.scrollWidth>e.clientWidth+1||e.scrollHeight>e.clientHeight+1)out.push([e.className,e.scrollWidth,e.clientWidth,e.scrollHeight,e.clientHeight]);
      }
      return out;
    });
    assert.deepEqual(bad,[],JSON.stringify({width,height,theme,touch,bad}));
    if(width===300||width===440)await p.locator('#pane').screenshot({path:path.join(output,'plate-'+width+'-'+(touch?'touch':'mouse')+'.png')});
  }
  await p.evaluate(()=>qa.list.filter(''));
  await next(p);
  const result=await p.evaluate(()=>{
    const list=qa.list,old=list.rendered.get('日本 02'),changes=qa.starChanges;
    list.showName(old);
    for(const type of ['pointerdown','pointercancel','click'])old.star.dispatchEvent(new PointerEvent(type,
      {bubbles:true,isPrimary:true,pointerType:'touch',pointerId:12,detail:1}));
    list.destroy();old.star.click();
    return {delta:qa.starChanges-changes,retained:!!list.stars||!!list.detailRow,rows:list.items.childElementCount};
  });
  assert.deepEqual(result,{delta:0,retained:false,rows:0});
  console.log('PASS 5 palettes and sizes, pointer cancellation, dispose',touch?'touch':'mouse');
}
async function lifetime(p){
  // Exercise the real animation controller and long-name timer immediately
  // before unmounting. Keep only weak references in the synthetic test page.
  const client=await p.context().newCDPSession(p);
  try{
    await p.evaluate(()=>{
      qa.refs=[];
      for(let i=0;i<40;i++){
        qa.stars=new Set();qa.mount();
        const list=qa.list,row=list.rendered.get('日本 02');
        qa.refs.push(...[list,list.panel,row.star,list.stars].map(value=>new WeakRef(value)));
        row.star.click();list.only.click();list.filter('HK');
        list.reveal('香港备用 11001',false);
        list.showName(list.rendered.get('香港备用 11001'));
        list.destroy();qa.list=qa.stars=null;
      }
    });
    await p.waitForTimeout(450);
    for(let i=0;i<2;i++){
      await client.send('HeapProfiler.collectGarbage');
      await next(p);
    }
    assert.deepEqual(await p.evaluate(()=>[qa.refs.length,qa.refs.filter(r=>r.deref()).length]),[160,0]);
    console.log('PASS 40 cycles with 2,048 entries, no retained lists, panels, star buttons or sets after two collections');
  }finally{await client.detach()}
}
(async()=>{
  const browser=await chromium.launch({executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',headless:true});
  try{
    for(const touch of [false,true]){
      const p=await fixture(browser,touch);
      try{await stars(p,touch);if(!touch)await details(p);await geo(p,touch);await layouts(p,touch);if(!touch)await lifetime(p)}
      finally{await p.close()}
    }
    assert.deepEqual(errors,[]);
    console.log('PASS no external resources or browser errors');
  }finally{await browser.close()}
})().catch(error=>{console.error(error);process.exitCode=1});
