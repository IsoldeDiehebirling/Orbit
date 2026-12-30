'use strict';
// Offline component exercise. Use the actual Earth, duet captions, projection,
// observer snapshot and live marker CSS without connecting a controller.
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'),out=path.join(root,'build','constellation340');
fs.mkdirSync(out,{recursive:true});
const html=fs.readFileSync(path.join(root,'web','index.html'),'utf8');
const earth=html.slice(html.indexOf('<div id="earth"'),html.indexOf('<div class="crosshair"></div>'))+'<div class="crosshair"></div></div>';
const sheets=['style','watchmap','duet','constellation'];
const scripts=['motion','geo','regions','cities','render','duet','earth','watchmap','constellation'];
const shell='<!doctype html><meta charset="utf-8">'+sheets.map(x=>'<link rel="stylesheet" href="'+x+'.css">').join('')+
  '<div class="wm-frame" style="width:100%;height:100%">'+earth+'</div><label hidden><input id="grid"><input id="clouds"></label>'+
  scripts.map(x=>'<script src="'+x+'.js"></script>').join('');
async function exercise(browser,flat){
  const issues=[];
  const page=await browser.newPage({viewport:{width:810,height:510},locale:'zh-CN',hasTouch:true,
    reducedMotion:flat?'reduce':'no-preference',deviceScaleFactor:flat?1.25:1,serviceWorkers:'block'});
  const label=flat?'flat':'sphere';
  const shot=async n=>page.screenshot({path:path.join(out,label+'-'+n+'.png'),animations:'disabled'});
  page.setDefaultTimeout(6000);
  page.on('pageerror',e=>issues.push(e.message));
  page.on('console',m=>{if(m.type()==='error')issues.push(m.text())});
  await page.route('**/*',route=>{
    const url=new URL(route.request().url());
    if(url.origin==='https://fixture.orbit.invalid'){
      if(url.pathname==='/')return route.fulfill({contentType:'text/html; charset=utf-8',body:shell});
      if(/^\/(earth\/)?[a-z][a-z0-9_-]*\.(css|js|jpg)$/.test(url.pathname)){
        return route.fulfill({path:path.join(root,url.pathname.startsWith('/earth/')?'assets':'web',url.pathname)});
      }
    }
    issues.push('unexpected request');
    return route.abort();
  });
  try{
    if(flat)await page.addInitScript(()=>{
      const context=HTMLCanvasElement.prototype.getContext;
      HTMLCanvasElement.prototype.getContext=function(t,...a){return t==='webgl2'?null:context.call(this,t,...a)};
    });
    await page.goto('https://fixture.orbit.invalid/');
    await page.evaluate(()=>{
      const events={onHover(){},onFallback(){},onPick(){},onMiss(){}};
      const p=window.planet=new OrbitEarth(document.getElementById('earth'),events);
      p.animate=false;
      const state=window.lab={events:[],all:Object.keys(OrbitRegions),small:'US JP SG HK TW MO KR AU DE GB CA'.split(' ')};
      state.make=()=>{
        state.layer=new OrbitConstellation({earth:p,onSelect:c=>state.events.push('select '+c),onHover:c=>state.events.push('over '+c)});
        p.afterOverlay=()=>state.layer.draw();
      };
      state.make();
      state.load=(opts={})=>{
        const {live='US',pin='SG',mode='global',codes=state.small,many=false}=opts;
        const regions=codes.map((Code,index)=>{
          const Nodes=Array.from({length:many?Math.floor(2048/codes.length):[6,5,3,4,2,1][index]||1},(_,i)=>({
            Name:OrbitRegions[Code][0]+' '+(i+1),Delay:Code==='MO'?0:Code==='TW'?-1:70+index+i,At:Date.now()-4000}));
          return {Code,Nodes};
        });
        const active=regions.find(g=>g.Code===live)?.Nodes[0];
        const data={Mode:mode,Node:active?.Name||'',ActiveDelay:active?.Delay??-1,Regions:regions,
          ObservedOthers:[{Name:'未定位',Delay:40},{Name:'日本 US',Delay:31}]};
        const s=state.model=OrbitWatchMap.snapshot(data);
        const row=pin&&s.rows.find(q=>q.code===pin);
        const dest=row?{lat:OrbitRegions[pin][1],lon:OrbitRegions[pin][2],code:pin,name:row.place}:null;
        p.setRoute({name:'上海',lat:31.2304,lon:121.4737},s.destination,true);
        p.setDuet(dest,false);
        p.home(false);
        p.overlay();
        state.options={pin,stars:new Set(['香港 1']),...opts};
        state.layer.sync(s,state.options);
      };
      state.world=()=>{
        p.view=p.flat?Geo.mapRect(p.w,p.h):{...Geo.viewAt({lat:27,lon:116}),r:Math.min(p.w,p.h)*.47,cx:p.w*.5,cy:p.h*.5};
        p.manual=true;
        p.draw();
      };
      state.check=()=>{
        const listing=[...document.querySelectorAll('.oc-chip:not([hidden])')];
        const labels=[...document.querySelectorAll('.duet-tag')].filter(t=>t.style.visibility==='visible');
        const pile=[],bad=[],codes=[];
        const bounds=p.root.getBoundingClientRect();
        const {left=0,right=0,top=0,bottom=0}=state.options.inset||{};
        const shown=state.model.groups.filter(g=>{
          if(!Object.hasOwn(OrbitRegions,g.code))return false;
          const [,lat,lon]=OrbitRegions[g.code],q=p.project({lat,lon});
          return q.visible&&q.x>=left&&q.x<p.w-right&&q.y>=top&&q.y<p.h-bottom;
        }).map(g=>g.code);
        for(const el of [...labels,...listing]){
          const rect=el.getBoundingClientRect();
          if(el.matches('.oc-chip')){
            const code=el.dataset.code;
            codes.push(...el.dataset.codes.split(' '));
            if(rect.left<bounds.left+left-.1||rect.right>bounds.right-right+.1||
              rect.top<bounds.top+top-.1||rect.bottom>bounds.bottom-bottom+.1)bad.push(code+' clipped');
            if(el!==document.elementFromPoint(rect.x+rect.width/2,rect.y+rect.height/2))bad.push(code+' covered');
            if(el.firstChild.scrollWidth>el.firstChild.clientWidth+(el.hasAttribute('data-star')?4:1))bad.push(code+' overflow');
            for(const q of pile){
              if(rect.left<q.right-.1&&rect.right>q.left+.1&&rect.top<q.bottom-.1&&rect.bottom>q.top+.1)bad.push(code+' overlap');
            }
          }
          pile.push(rect);
        }
        if(shown.sort().join(' ')!==codes.sort().join(' '))bad.push('omitted '+shown.filter(k=>!codes.includes(k)).join(' ')+' / extra '+codes.filter(k=>!shown.includes(k)).join(' '));
        if(listing.filter(b=>b.tabIndex===0).length!==Number(listing.length>0))bad.push('tab order');
        return {bad,size:listing.length,codes};
      };
    });
    await page.waitForSelector('#earth[data-ready='+(flat?'flat':'globe')+']');
    const chip=code=>page.locator('.oc-chip[data-code='+code+']');
    const load=opts=>page.evaluate(o=>lab.load(o),opts);
    const check=async n=>{
      const r=await page.evaluate(()=>lab.check());
      assert.deepEqual(r.bad,[],n+' '+JSON.stringify(r));
      return r;
    };
    await load({});
    await shot('linked');
    await check('linked');
    assert.equal(await chip('US').getAttribute('data-tone'),'live');
    assert.equal(await chip('US').locator('.oc-count').innerText(),'6');
    assert.equal(await chip('HK').getAttribute('data-star'),'');
    assert.equal(await chip('MO').getAttribute('data-tone'),'failure');
    assert.equal(await chip('TW').getAttribute('data-tone'),'unread');
    assert.equal(await page.locator('.oc-chip[data-code=ZZ]').count(),0);
    await chip('HK').hover();
    await page.locator('.oc-pop').waitFor();
    assert.match(await page.locator('.oc-pop').innerText(),/香港/);
    await shot('tip');
    await chip('HK').click();
    assert.equal(await page.evaluate(()=>lab.events.at(-1)),'select HK');
    await chip('SG').tap();
    assert.equal(await page.evaluate(()=>lab.events.at(-1)),'select SG');
    await chip('JP').focus();
    await page.keyboard.press('Home');
    await page.keyboard.press('ArrowRight');
    const focused=await page.evaluate(()=>document.activeElement.dataset.code);
    assert.ok(focused&&focused!=='US');
    await page.keyboard.press('Enter');
    assert.equal(await page.evaluate(()=>lab.events.at(-1)),'select '+focused);
    const traversal=await page.evaluate(()=>{
      const count=document.querySelectorAll('.oc-chip:not([hidden])').length;
      const seen=new Set();
      for(let i=0;i<count;i++){
        seen.add(document.activeElement.dataset.code);
        document.activeElement.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowRight',bubbles:true,cancelable:true}));
      }
      return [count,seen.size];
    });
    assert.equal(traversal[0],traversal[1]);
    const same=await page.evaluate(()=>{
      const active=document.activeElement;
      const m=lab.model;
      m.groups.forEach(q=>q.best=43);
      lab.layer.sync(m,lab.options);
      return document.activeElement===active;
    });
    assert(same);
    await load({live:'JP',pin:'KR'});
    await shot('regional');
    await check('regional');
    await load({mode:'rule',pin:'US'});
    await check('split');
    await load({live:'HK',pin:'HK'});
    await check('same place');
    await page.evaluate(()=>{lab.load({codes:lab.all,many:true,pin:'JP'});lab.world()});
    await shot('dense');
    await check('dense');
    const cluster=page.locator('.oc-chip[data-many]:visible').first();
    await cluster.click();
    const choice=page.locator('.oc-choice').first();
    const selected=await choice.getAttribute('data-code');
    await shot('menu');
    await page.keyboard.press('End');
    assert.equal(await page.evaluate(()=>document.activeElement===lab.layer.menu.lastChild),true);
    await page.evaluate(()=>{
      lab.model.groups.forEach(g=>{if(g.measured)g.best+=10});
      lab.layer.sync(lab.model,lab.options);
    });
    assert.equal(await page.evaluate(()=>document.activeElement===lab.layer.menu.lastChild),true);
    await page.keyboard.press('Escape');
    assert.equal(await page.locator('.oc-choice').count(),0);
    await cluster.click();
    await choice.click();
    assert.equal(await page.evaluate(()=>lab.events.at(-1)),'select '+selected);
    await page.mouse.move(2,2);
    const sweep=await page.evaluate(()=>{
      let inside=0,outside=0;
      for(let step=0;step<24;step++){
        const p=planet;
        if(p.flat)p.view={cx:p.w*(.08+step/24),cy:p.h*.53,r:p.w*.7};
        else p.view={...Geo.viewAt({lat:22,lon:-180+step*15}),cx:p.w/2,cy:p.h/2,r:p.h*.47};
        p.overlay();
        const view=lab.check();
        if(view.bad.length)throw Error('view '+step+' '+view.bad.join(', '));
        if(view.codes.includes('US'))inside++;else outside++;
      }
      return {inside,outside};
    });
    assert.ok(sweep.inside>0&&sweep.outside>0);
    const sizes=[[810,510],[390,260],[315,180],[285,153],[186,104],[740,330],[1250,772]];
    for(const [width,height] of sizes){
      await page.setViewportSize({width,height});
      await page.evaluate(()=>{planet.resize();lab.load({codes:lab.all,many:true,pin:'JP'});lab.world()});
      await shot('world-'+width);
      await check('world '+width);
      if(width===186){
        await page.evaluate(()=>{lab.load({codes:['US','JP','HK','SG','TW'],pin:'JP'})});
        await shot('tiny');
        await check('tiny');
        continue;
      }
      await page.evaluate(()=>{lab.load({pin:'KR',live:'JP',inset:{left:12,right:9,top:23,bottom:4}})});
      await check('inset '+width);
    }
    if(flat)assert.equal(await page.evaluate(()=>document.querySelector('.oc-globe').getAnimations({subtree:true}).length),0);
    const result=await page.evaluate(()=>{
      lab.layer.sync(lab.model,{visible:false});
      if(!lab.layer.root.hidden||document.querySelector('.oc-chip'))throw Error('hidden controls retained');
      const old=lab.layer;
      old.destroy();old.draw();old.destroy();
      if(!old.stop.signal.aborted)throw Error('listeners retained');
      lab.refs=[];
      for(let i=0;i<30;i++){
        lab.make();lab.load({codes:lab.all,many:true});
        lab.refs.push(new WeakRef(lab.layer),new WeakRef(lab.layer.root),
          new WeakRef(lab.layer.root.querySelector('.oc-chip')));
        lab.layer.destroy();
      }
      lab.make();
      lab.load({codes:lab.all,many:true});
      lab.world();
      const t=performance.now();
      for(let i=0;i<500;i++)lab.layer.draw();
      const elapsed=performance.now()-t;
      lab.layer.destroy();
      lab.layer=null;
      planet.afterOverlay=null;
      return {ms:Math.round(elapsed)/500,remaining:document.querySelectorAll('.oc-globe,.oc-chip,.oc-menu,.oc-pop').length};
    });
    assert.equal(result.remaining,0);
    const client=await page.context().newCDPSession(page);
    try{
      for(let i=0;i<2;i++){
        await page.evaluate(()=>new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(()=>done()))));
        await client.send('HeapProfiler.collectGarbage');
      }
      assert.equal(await page.evaluate(()=>lab.refs.filter(ref=>ref.deref()).length),0,'overlay object or detached marker survived');
    }finally{await client.detach()}
    assert.deepEqual(issues,[]);
    console.log('PASS',label,'visible regions, cardinality, route and caption avoidance, hover, click, touch, keyboard, dense clusters, insets, 30 unmounts. Static layout ms',result.ms);
  }catch(e){
    await shot('issue');
    console.error(label,issues);throw e;
  }finally{await page.close()}
}
(async()=>{
  const browser=await chromium.launch({executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',headless:true});
  try{for(const flat of [false,true])await exercise(browser,flat)}finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
