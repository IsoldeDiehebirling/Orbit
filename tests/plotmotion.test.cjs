'use strict';
// Run the real panel and its styles with a local clock and synthetic traffic.
// No app bridge, desktop process, network call or user data is involved.
const assert = require('node:assert/strict');
const fs = require('node:fs'), path = require('node:path');
const {chromium} = require('../build/qa/node_modules/playwright-core');
const root = path.resolve(__dirname,'..'), web = path.join(root,'web');
const shots = path.join(root,'build','qa-plotmotion32');
const html = fs.readFileSync(path.join(web,'index.html'),'utf8');
const panel = html.match(/<section class="panel traffic">[\s\S]*?<\/section>/)[0];
fs.mkdirSync(shots,{recursive:true});

async function inspect(browser) {
  const errors = [], requests = [];
  const page = await browser.newPage({offline:true,serviceWorkers:'block',hasTouch:true,
    viewport:{width:1440,height:920},deviceScaleFactor:1.25,reducedMotion:'no-preference'});
  page.setDefaultTimeout(4000);
  page.on('pageerror',e=>errors.push(e.message));
  await page.route('**/*',route=>{requests.push(route.request().url());return route.abort()});
  await page.setContent('<!doctype html><html lang="zh-CN"><meta charset="utf-8"><body>'+
    '<div id="shell"><div></div><main id="overviewBody"><div></div><div id="dataPanels">'+
    panel+'</div></main></div></body></html>');
  for(const file of ['style.css','panels.css','deep.css','traffic.css'])
    await page.addStyleTag({path:path.join(web,file)});
  await page.addScriptTag({path:path.join(web,'traffic.js')});
  await page.evaluate(()=>{
    let clock = new Date(2026,7,21,12,20).getTime();
    Date.now = () => clock;
    const chart = window.qa = new TrafficChart();
    window.tick = (down,up,ms=1000) => {clock+=ms;chart.sample(down,up)};
    window.fill = (n,ms=1000) => {
      chart.setHidden(true,false);
      chart.samples.length=0;
      for(let i=0;i<n;i++)tick((200+i%23*9+60*Math.sin(i*.45))*8192,(40+i%15*3+25*Math.cos(i*.31))*4096,ms);
      chart.setHidden(false,false);
      chart.draw();
    };
  });
  const canvas = page.locator('#chart'),tip = page.locator('#plotTip');
  const status = () => page.locator('#plot').getAttribute('data-inspect');
  const wait = s => page.waitForFunction(s=>(qa.plot.dataset.inspect||null)===s,s);
  const read = () => page.evaluate(()=>({stamp:qa.stamp.textContent,values:qa.readings.map(el=>el.textContent),
    label:qa.canvas.getAttribute('aria-valuetext'),pin:qa.pinnedAt,offset:parseFloat(qa.tip.style.left)}));
  const at = index => page.evaluate(index=>{
    const r=qa.plot.getBoundingClientRect(),v=qa.view,xx=v.x(v.points.at(index).time);
    return [r.x+xx*r.width/v.w,r.y+r.height*.55];
  },index);
  const point = async index => page.mouse.move(...await at(index));
  const tap = async index => page.touchscreen.tap(...await at(index));
  const click = async index => page.mouse.click(...await at(index));
  const key = code => page.keyboard.press(code);
  const pin = () => page.evaluate(()=>qa.pinnedAt);
  const current = () => page.evaluate(()=>qa.view.points.findIndex(p=>p.time===qa.pinnedAt));
  const frame = () => page.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))));
  const motion = () => tip.evaluate(el=>getComputedStyle(el).animationName);
  const screenshot = name => page.locator('.traffic').screenshot({path:path.join(shots,name+'.png'),animations:'disabled'});
  const fits = async () => {
    const overlap = await page.evaluate(()=>{
      const a=qa.plot.getBoundingClientRect(),b=qa.tip.getBoundingClientRect();
      const x=a.x+parseFloat(qa.tip.style.left);
      return [b.x<a.x-1,b.right>a.right+1,b.y<a.y-1,b.bottom>a.bottom+1,b.x<=x&&x<=b.right,
        ...Array.from(qa.tip.children,el=>el.scrollWidth>el.clientWidth+1)];
    });
    assert.ok(overlap.every(x=>!x),'readout clipped or covers inspected time '+overlap);
  };
  assert.equal(await canvas.getAttribute('aria-disabled'),'true');
  assert.equal(await canvas.getAttribute('tabindex'),'-1');
  await page.evaluate(()=>tick(0,null));
  await point(0);await wait('hover');
  assert.deepEqual((await read()).values,['0.00 KB/s','未采样']);
  assert.equal(await motion(),'traffic-read-in');
  await click(0);await wait('pinned');await fits();
  const first = await pin();
  await page.evaluate(()=>tick(32000,1024,250));
  assert.equal(await pin(),first);
  assert.match((await read()).stamp,/\.000$/);
  await key('ArrowRight');assert.match((await read()).stamp,/\.250$/);
  await page.evaluate(()=>tick(55000,0,100));
  assert.equal(await pin(),null,'coalesced sample cannot leave a stale selection');

  await page.evaluate(()=>fill(75));
  await point(19);await wait('hover');
  await click(19);await wait('pinned');
  const held = await read();
  assert.equal(await current(),19);
  await point(48);await page.mouse.move(4,4);
  await page.evaluate(()=>tick(4096,6144));
  const moved = await read();
  assert.equal(moved.pin,held.pin);
  assert.equal(moved.stamp,held.stamp);
  assert.deepEqual(moved.values,held.values);
  assert.match(moved.label,/已固定/);
  assert.ok(moved.offset < held.offset);
  assert.equal(await current(),18);
  assert.equal(await page.locator('#down').textContent(),'4.00','live labels keep updating');
  await click(26);assert.equal(await status(),null);
  await tap(30);await wait('pinned');assert.equal(await current(),30);
  await tap(29);assert.equal(await status(),null);
  await page.locator('#span').focus();await key('Tab');
  assert.equal(await page.evaluate(()=>document.activeElement===qa.canvas),true);
  assert.equal(await status(),'hover');
  await key('Home');assert.equal(await current(),0);
  await key('ArrowLeft');assert.equal(await current(),0);
  await key('End');assert.equal(await current(),60);
  await key('ArrowRight');assert.equal(await current(),60);
  await key('PageDown');assert.equal(await current(),53);
  await key('PageUp');assert.equal(await current(),60);
  await key('ArrowLeft');assert.equal(await current(),59);
  assert.equal(await canvas.getAttribute('aria-valuenow'),'60');
  assert.equal(await canvas.getAttribute('aria-valuemax'),'61');
  await key('Escape');assert.equal(await status(),null);
  await key('Enter');assert.equal(await current(),60);
  await key('Space');assert.equal(await status(),null);
  await key('Space');await key('Tab');assert.equal(await status(),null,'focus exit drops selection');
  await click(0);
  await page.evaluate(()=>tick(1024,2048));
  assert.equal(await status(),null,'rolling window evicts the first sample');
  await page.evaluate(()=>tick(234,32,10000));
  const gap = await page.evaluate(()=>{
    const r=qa.plot.getBoundingClientRect(),v=qa.view;
    return [r.x+v.x(Date.now()-5000)*r.width/v.w,r.y+r.height/2];
  });
  await page.mouse.move(...gap);await wait('gap');
  assert.deepEqual((await read()).values,['未采样','未采样']);
  await page.mouse.click(...gap);assert.equal(await pin(),null,'empty interval is not a zero sample');
  await key('Enter');assert.equal(await pin(),null,'no silent jump to a different reading');
  await key('ArrowLeft');assert.equal(await pin(),await page.evaluate(()=>Date.now()-10000));
  await key('ArrowRight');assert.equal(await pin(),await page.evaluate(()=>Date.now()));
  await key('Escape');
  await page.mouse.move(1,1);assert.equal(await tip.isHidden(),true);
  await click(-1);
  await page.locator('#span').selectOption('3600');
  assert.equal(await pin(),null);
  await page.evaluate(()=>fill(5010,500));
  assert.equal(await page.evaluate(()=>qa.samples.length),4096);
  await canvas.focus();await key('Home');await key('ArrowRight');
  assert.equal(await current(),1);
  await key('End');assert.equal(await current(),4095);
  await page.evaluate(()=>tick(1,2,-110000));
  assert.equal(await pin(),null,'wall-clock correction clears cursor');
  assert.equal(await page.evaluate(()=>qa.samples.length),1);
  await page.locator('#span').selectOption('60');
  await page.evaluate(()=>fill(65));
  for (const [width,height,theme] of [[922,560,'glacier'],[1060,660,'aurora'],[1272,824,'space'],[1440,920,'midnight'],[1920,1080,'tactical']]) {
    await page.setViewportSize({width,height});
    await page.evaluate(theme=>{
      document.documentElement.dataset.theme=document.body.dataset.theme=theme;
      qa.draw();
    },theme);
    await frame();
    await click(0);await wait('pinned');await fits();
    await key('End');await fits();
    await key('PageDown');await key('PageDown');await key('PageDown');await fits();
    await screenshot(theme);
    await key('Escape');
  }
  await point(30);await wait('hover');
  await page.evaluate(()=>document.documentElement.dataset.motion='reduce');
  assert.equal(await motion(),'none');
  await page.evaluate(()=>delete document.documentElement.dataset.motion);
  await page.emulateMedia({reducedMotion:'reduce'});
  assert.equal(await motion(),'none');
  await click(29);assert.equal(await status(),'pinned');
  const before = await pin();
  await page.setViewportSize({width:922,height:560});await frame();
  assert.equal(await pin(),before);
  await fits();
  await page.evaluate(()=>{qa.setHidden(true,true);tick(99,100)});
  assert.equal(await tip.isHidden(),true);
  assert.deepEqual(await page.evaluate(()=>[qa.pinnedAt,qa.pointer,qa.hoverFrame,qa.view,
    qa.canvas.width,qa.canvas.height,qa.layer.width,qa.layer.height,qa.samples.at(-1).values]),
    [null,null,0,null,1,1,1,1,[99,100]]);
  await page.evaluate(()=>{qa.setHidden(false,false);qa.draw()});
  await point(23);await wait('hover');
  await page.evaluate(()=>{
    qa.canvas.dispatchEvent(new PointerEvent('pointermove',{bubbles:true,clientX:250}));
    qa.setHidden(true,true);
  });
  await frame();
  assert.equal(await page.evaluate(()=>qa.hoverFrame),0);
  assert.equal(await tip.isHidden(),true);
  await page.evaluate(()=>{qa.setHidden(false,false);qa.draw()});
  await click(24);await wait('pinned');
  await page.evaluate(()=>{qa.samples.length=0;qa.startedAt=null;qa.sample(-1,-1)});
  assert.equal(await pin(),null);
  assert.equal(await canvas.getAttribute('aria-disabled'),'true');
  assert.equal(await tip.isHidden(),true);
  assert.deepEqual(errors,[]);assert.deepEqual(requests,[]);
}

(async()=>{
  const browser=await chromium.launch({executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',headless:true});
  try {
    await inspect(browser);
    console.log('PASS traffic inspector: hover, tap, exact time lock, keyboard, gaps, motion, five themes, 4096 samples, release and resume');
  } finally {await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
