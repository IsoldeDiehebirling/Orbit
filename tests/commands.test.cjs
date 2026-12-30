'use strict';
// Isolated, local-only model. No WebView host or subscription is involved.
const {strict:assert}=require('node:assert'),fs=require('node:fs'),path=require('node:path');
const {root,start}=require('./scenario.cjs');
const web=path.join(root,'web'),source=fs.readFileSync(path.join(web,'index.html'),'utf8');
const symbols=source.match(/<svg [^>]*class="symbols"[\s\S]*?<\/svg>/)[0];
const files=['style.css','panels.css','deep.css','commands.css','motion.css','motion.js','commands.js'];
const html='<!doctype html><html lang="zh-CN"><meta charset="utf-8">'+
  '<meta http-equiv="Content-Security-Policy" content="default-src \'self\';style-src \'self\' \'unsafe-inline\';connect-src \'none\';object-src \'none\';base-uri \'none\'">'+
  files.filter(n=>n.endsWith('.css')).map(n=>'<link rel="stylesheet" href="'+n+'">').join('')+
  '<body>'+symbols+'<button id="openCommands">快捷搜索</button>'+
  '<script src="motion.js"></script><script src="commands.js"></script></body></html>';
async function fixture(browser,{width=1440,height=920,theme='midnight',reducedMotion='no-preference'}={}){
  const page=await browser.newPage({viewport:{width,height},locale:'zh-CN',reducedMotion});
  const issues=[];
  page.on('pageerror',e=>issues.push(e.message));
  page.on('console',m=>{if(m.type()==='error')issues.push(m.text())});
  page.setDefaultTimeout(3500);
  await page.route('**/*',r=>{
    const url=new URL(r.request().url()),name=url.pathname.slice(1);
    if(url.origin==='https://orbit.local'&&name==='commands.html')return r.fulfill({contentType:'text/html',body:html});
    if(url.origin==='https://orbit.local'&&files.includes(name))return r.fulfill({path:path.join(web,name)});
    issues.push('unexpected request');return r.abort();
  });
  await page.goto('https://orbit.local/commands.html');
  await page.evaluate(theme=>{
    document.documentElement.dataset.theme=document.body.dataset.theme=theme;
    window.events=[];window.actions=[];window.outsideKeys=[];
    const row=(id,label,icon,caption,group,keywords='')=>({id,label,icon,caption,group,keywords,run:()=>actions.push(id)});
    window.entries=[
      row('overview','查看概览','world','当前线路、实时速率与出口位置','页面','overview home'),
      row('origin','修改出发地','location','从地图选点，或搜索城市','地图','origin city'),
      row('analytics','网络分析','bars','查看延迟、流量与连接记录','页面','analytics'),
      row('settings','设置','settings','外观、偏好与后台资源','页面','settings motion'),
      row('pin','美国 03','pin','已固定到托盘 · 仅预选','节点','US 03'),
      row('saved','美国 03','star','已收藏 · 仅预选','节点','US 03'),
      row('"]','<img src=x onerror="alert(1)">','https://bad.invalid/icon','<svg onload=alert(1)>','节点','[.]*'),
      ...Array.from({length:2048},(_,i)=>row('n'+i,'日本 '+String(i+1).padStart(4,'0'),'signal',
        '仅预选 · '+(40+(i*7)%200)+' ms','节点','JP '+String(i+1).padStart(4,'0')))
    ];
    window.palette=new OrbitCommands({items:()=>entries,onChange:v=>events.push(v)});
    document.getElementById('openCommands').onclick=()=>palette.open();
    document.addEventListener('keydown',e=>outsideKeys.push(e.key));
  },theme);
  const dialog=page.locator('#commandsDialog'),input=page.locator('#commandQuery'),list=page.locator('#commandResults');
  const active=()=>page.evaluate(()=>{
    const q=document.getElementById('commandQuery'),r=document.getElementById(q.getAttribute('aria-activedescendant'));
    if(!r)return null;
    const view=document.getElementById('commandResults').getBoundingClientRect(),b=r.getBoundingClientRect();
    return {pos:+r.getAttribute('aria-posinset'),size:+r.getAttribute('aria-setsize'),selected:r.getAttribute('aria-selected'),
      visible:b.top>=view.top-1&&b.bottom<=view.bottom+1,text:r.querySelector('strong').textContent};
  });
  const focus=()=>page.evaluate(()=>document.activeElement.id);
  const open=async()=>{
    await page.locator('#openCommands').click();
    await dialog.evaluate(d=>Promise.allSettled(d.getAnimations().map(x=>x.finished)));
  };
  const key=k=>page.keyboard.press(k);
  return {page,input,dialog,list,open,focus,key,active,issues};
}
async function run(browser,options,full){
  const {page,input,dialog,list,open,focus,key,active,issues}=await fixture(browser,options);
  const act=()=>page.evaluate(()=>actions);
  const count=()=>list.locator('[role=option]').count();
  try{
    await open();
    assert.equal(await focus(),'commandQuery');
    assert.equal(await input.getAttribute('aria-expanded'),'true');
    assert.deepEqual(await active(),{pos:1,size:2055,selected:'true',visible:true,text:'查看概览'});
    const bounded=async()=>{
      assert(await dialog.evaluate(d=>{
        const r=d.getBoundingClientRect();
        return r.top>=0&&r.left>=0&&r.right<=innerWidth&&r.bottom<=innerHeight&&
          d.scrollWidth<=d.clientWidth+1&&d.scrollHeight<=d.clientHeight+1&&
          Array.from(d.querySelectorAll('[role=option]')).every(x=>x.scrollWidth<=x.clientWidth+1);
      }));
      assert(await count()<=18);
    };
    await bounded();
    const y=(await input.boundingBox()).y;
    await key('End');assert.equal((await active()).pos,2055);assert((await active()).visible);
    await key('ArrowDown');assert.equal((await active()).pos,1);
    await key('ArrowUp');assert.equal((await active()).pos,2055);
    await key('Home');await key('PageDown');assert((await active()).pos>1);assert((await active()).visible);
    await key('PageUp');assert.equal((await active()).pos,1);
    await input.fill('ｕＳ ０３');
    assert.equal((await active()).size,2);assert.equal(await count(),2);
    await input.fill('美国03');
    assert.equal((await active()).size,2);
    assert.equal(await list.locator('mark').first().textContent(),'美国 03');
    assert(Math.abs((await input.boundingBox()).y-y)<1);
    await key('ArrowDown');assert.equal((await active()).pos,2);
    await key('Enter');assert.deepEqual(await act(),['saved']);assert.equal(await focus(),'openCommands');
    assert.equal(await count(),0);assert.equal(await input.inputValue(),'');assert(await dialog.isHidden());
    assert.deepEqual(await page.evaluate(()=>events),[true,false]);
    assert.deepEqual(await page.evaluate(()=>outsideKeys),[]);
    await open();
    await input.fill('地图附近不存在的词');assert.equal(await active(),null);await key('Enter');assert(await dialog.isVisible());
    await bounded();
    await page.locator('.cmd-reset').click();assert.equal(await focus(),'commandQuery');assert.equal(await input.inputValue(),'');
    await input.fill('[.]*');assert.equal((await active()).size,1);
    assert.equal(await list.locator('img,[onload],script,[onerror]').count(),0);
    assert.equal(await list.locator('use').first().getAttribute('href'),'#ic-compass');
    await page.locator('.cmd-clear').click();assert.equal(await focus(),'commandQuery');
    await input.fill('JP2048');assert.equal((await active()).text,'日本 2048');
    await key('Escape');assert.equal(await focus(),'openCommands');assert.equal(await input.inputValue(),'');
    assert.deepEqual(await act(),['saved']);
    if(full){
      await open();
      await list.evaluate(l=>l.scrollTop=l.scrollHeight);await page.waitForTimeout(70);
      assert.equal((await active()).pos,1);await bounded();
      await key('Enter');assert((await active()).visible);assert.deepEqual(await act(),['saved']);
      await key('ArrowDown');assert.equal((await active()).pos,2);assert((await active()).visible);
      await key('PageDown');
      await page.setViewportSize({width:922,height:560});
      await page.waitForFunction(()=>{
        const r=document.querySelector('#commandResults [aria-selected=true]').getBoundingClientRect();
        const box=document.getElementById('commandResults').getBoundingClientRect();
        return r.top>=box.top&&r.bottom<=box.bottom;
      });
      await page.setViewportSize({width:options.width,height:options.height});
      await input.fill('美国 03');
      await page.locator('[role=option]').nth(1).hover();
      assert.equal((await active()).pos,2);
      await page.locator('[role=option]').nth(0).click();assert.deepEqual(await act(),['saved','pin']);
      await open();
      await input.evaluate(i=>{
        i.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true}));
        i.value='美国';i.dispatchEvent(new InputEvent('input',{bubbles:true,isComposing:true}));
      });
      await key('Enter');assert(await dialog.isVisible());assert.equal((await active()).size,2055);
      await input.evaluate(i=>i.dispatchEvent(new CompositionEvent('compositionend',{bubbles:true})));
      assert.equal((await active()).size,2);
      await input.evaluate(i=>{
        for(const flags of [{isComposing:true},{repeat:true},{keyCode:229}]){
          i.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true,...flags}));
        }
      });
      assert(await dialog.isVisible());assert.deepEqual(await act(),['saved','pin']);
      await page.evaluate(()=>{entries=entries.filter(x=>x.id!=='pin')});
      await key('Enter');assert(await dialog.isVisible());assert.deepEqual(await act(),['saved','pin']);
      assert.equal((await active()).size,1);
      await page.evaluate(()=>{palette.refresh();palette.open()});
      assert.equal((await active()).size,1);
      await key('Control+k');assert.equal(await focus(),'openCommands');
      await open();await key('Tab');assert.equal(await page.evaluate(()=>document.activeElement.className),'cmd-exit');
      await key('Enter');assert.equal(await focus(),'openCommands');
      await open();await page.mouse.click(5,5);assert(!await dialog.isVisible());
      await page.evaluate(()=>{entries[0].label='🇺🇸'.repeat(100)+'３';entries[0].caption='X'.repeat(1000);entries[0].group='Y'.repeat(400)});
      await open();await bounded();await key('Escape');
      await page.evaluate(()=>{entries.length=0;palette.open()});assert.equal(await active(),null);
      await key('Enter');assert(await dialog.isVisible());
      await page.evaluate(()=>{palette.close();palette.close();palette.open()});
      assert(await dialog.isVisible());assert.equal(await focus(),'commandQuery');
      await page.evaluate(()=>palette.close());
      assert(await page.evaluate(()=>events.every((v,i)=>v===!(i%2))&&events.length%2===0&&localStorage.length===0&&sessionStorage.length===0));
    }
    if(options.reducedMotion==='reduce'){
      await open();await key('ArrowDown');assert.equal(await page.evaluate(()=>document.getAnimations().length),0);
      await key('Escape');
    }
    assert.deepEqual(issues,[]);
    console.log('PASS Ctrl+K · '+options.theme+' · '+options.width+'x'+options.height+' · 2048 virtual choices, name safety, keys and focus');
  }finally{await page.close()}
}
module.exports={fixture};
if(require.main===module)(async()=>{
  const browser=await start();
  try{
    await run(browser,{width:1440,height:920,theme:'midnight'},true);
    await run(browser,{width:922,height:560,theme:'glacier',reducedMotion:'reduce'});
    await run(browser,{width:1280,height:720,theme:'aurora'});
    await run(browser,{width:1080,height:650,theme:'space'});
    await run(browser,{width:390,height:420,theme:'tactical'});
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
