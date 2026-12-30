'use strict';
// Isolated browser-only checks. Local files are fulfilled from the checkout,
// with no geolocation, live subscription, controller or transport available.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {enterProfessional}=require('./scenario.cjs');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'),shots=path.join(root,'build','originmotion32');
fs.mkdirSync(shots,{recursive:true});
function install({theme,reduce}){
  localStorage.setItem('orbit.prefs.v1',JSON.stringify({theme,motion:reduce?'reduce':'system'}));
  const handlers=[],actions=[];
  Object.defineProperty(navigator,'geolocation',{get(){throw new Error('No device location is needed')}});
  function snapshot(delay=91,count=5){
    const regions=[['HK','香港',55],['JP','日本',delay],['SG','新加坡',345],['US','美国',156],['TW','台湾',0],['AU','澳大利亚',-1]];
    const Regions=regions.slice(0,count).map(([Code,name,Delay])=>({Code,Error:'',Nodes:[{
      Name:name+' 01',Selected:Code==='US',Delay,CanSelect:true,At:Date.now()
    }]}));
    const data={Node:'美国 01',GlobalSelection:'美国 01',Mode:'global',Error:'',Regions,ActiveDelay:156,MixedPort:12345};
    for(const h of handlers)h({data:{type:'snapshot',data,generation:1,enabled:false,port:12345,route:{Kind:'Local',Port:12345}}});
  }
  window.fixture={actions,snapshot};window.chrome=window.chrome||{};
  Object.defineProperty(window.chrome,'webview',{value:{
    addEventListener:(name,fn)=>handlers.push(fn),
    postMessage:m=>{actions.push(m);if(m.type==='ready')queueMicrotask(()=>snapshot())}
  }});
}
async function run(browser,width,height,theme,reduce='system'){
  const ctx=await browser.newContext({offline:true,serviceWorkers:'block',viewport:{width,height},
    reducedMotion:reduce==='os'?'reduce':'no-preference'});
  const errors=[];
  await ctx.route('**/*',r=>{
    const url=new URL(r.request().url());
    if(url.origin!=='https://orbit.local'||!/^\/(earth\/)?[a-z0-9_-]+\.(js|css|html|jpg|svg)$/.test(url.pathname)){
      errors.push('unexpected request');return r.abort();
    }
    return r.fulfill({path:path.join(root,url.pathname.startsWith('/earth/')?'assets':'web',url.pathname)});
  });
  await ctx.addInitScript(install,{theme,reduce:reduce==='app'});
  const p=await ctx.newPage();
  p.setDefaultTimeout(9000);p.on('pageerror',e=>errors.push(e.message));
  p.on('console',m=>{if(m.type()==='error')errors.push(m.text())});
  const id=name=>p.locator('#'+name),click=name=>id(name).click(),fill=(name,v)=>id(name).fill(v);
  const text=name=>id(name).textContent(),val=name=>id(name).inputValue(),attr=(name,key)=>id(name).getAttribute(key);
  const key=k=>p.keyboard.press(k),focus=()=>p.evaluate(()=>document.activeElement.id);
  const origin=()=>p.evaluate(()=>JSON.parse(localStorage.getItem('orbit.origin.v1')));
  const undo=p.locator('#notice button').filter({hasText:'撤销'});
  const places=()=>p.evaluate(()=>JSON.parse(localStorage.getItem('orbit.places.v1'))||[]);
  const settle=()=>p.waitForFunction(()=>!document.getElementById('earth').dataset.flying);
  const shot=async label=>{
    await settle();await p.waitForTimeout(210);
    await p.screenshot({path:path.join(shots,[theme,width,label].join('-')+'.png'),animations:'disabled'});
    const overflow=await p.evaluate(()=>[...document.querySelectorAll(
      '.origin-panel,.origin-panel .drawer-title,.point-tools,#cityResults,#cityList,.map-confirm,.map-prefs,.map-hint,#atlasItems,.atlas-region,#atlasTip'
    )].filter(e=>e.clientWidth&&e.scrollWidth-e.clientWidth>2).map(e=>[e.id||e.className,e.scrollWidth-e.clientWidth]));
    assert.deepEqual(overflow,[]);
  };
  await p.goto('https://orbit.local/index.html');
  await enterProfessional(p);
  await p.waitForFunction(()=>document.getElementById('earth').dataset.ready&&document.getElementById('atlasTotal').textContent==='5');
  assert.equal(await p.evaluate(()=>fixture.actions.find(m=>m.type==='ready').locate),false);
  assert.equal(await p.locator('html').getAttribute('data-motion'),reduce==='system'?'full':'reduce');
  await click('expandMap');assert.equal(await focus(),'city');
  assert.equal(await attr('originState','data-state'),'example');
  assert.equal(await p.locator('#preset [aria-pressed=true]').textContent(),'上海');
  await fill('city','sh');await key('ArrowDown');assert.equal(await focus(),'city');
  assert.ok(await id('clearCity').evaluate(el=>{
    const b=el.getBoundingClientRect(),f=document.querySelector('.search-wrap .field').getBoundingClientRect();
    return b.right<=f.right&&b.left>f.left+f.width/2&&b.top>=f.top&&b.bottom<=f.bottom;
  }),'search clear button must stay within the field, clear of favorites');
  assert.equal(await attr('city','aria-activedescendant'),'cityChoice0');
  assert.equal(await p.locator('#cityList [aria-selected=true] strong').textContent(),'上海');
  await key('ArrowDown');assert.equal(await attr('city','aria-activedescendant'),'cityChoice1');
  await key('End');
  assert.ok(await id('cityList').evaluate(e=>e.scrollTop>0));
  await key('Home');assert.equal(await attr('city','aria-activedescendant'),'cityChoice0');
  assert.equal(await val('pointName'),'上海');assert.equal(await origin(),null);
  if(reduce!=='system')assert.equal(await id('cityResults').evaluate(el=>getComputedStyle(el).animationName),'none');
  await shot('search');
  await key('Escape');assert.ok(await id('mapEditor').isVisible());assert.equal(await attr('city','aria-expanded'),'false');
  assert.equal(await attr('city','aria-activedescendant'),null);
  await click('clearCity');assert.equal(await val('city'),'');assert.equal(await focus(),'city');
  await fill('city','不存在的示例地名');assert.match(await text('citySummary'),/没有匹配/);
  await click('saveOrigin');assert.equal(await origin(),null);assert.equal(await focus(),'city');
  assert.equal(await attr('notice','data-tone'),'warn');
  await fill('city','91,180');assert.match(await text('citySummary'),/纬度/);
  assert.ok(await id('notice').isHidden(),'an edited query clears its previous warning');
  await fill('city','北京');
  await id('city').evaluate(e=>e.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true,isComposing:true})));
  assert.equal(await val('pointName'),'上海');
  await key('Enter');assert.equal(await val('pointName'),'北京');
  assert.ok(await id('cityResults').isHidden());assert.equal(await val('city'),'');
  assert.equal(await attr('originState','data-state'),'draft');assert.equal(await origin(),null);
  await click('pointUndo');assert.equal(await attr('originState','data-state'),'example');
  await click('pointRedo');assert.equal(await val('pointName'),'北京');
  await fill('lat','91');assert.equal(await attr('lat','aria-invalid'),'true');
  assert.equal(await attr('lon','aria-invalid'),'false');assert.equal(await attr('originState','data-state'),'invalid');
  assert.ok(await id('saveOrigin').isDisabled());assert.ok(await id('savePlace').isDisabled());
  await shot('invalid');
  await click('pointUndo');assert.equal(await attr('lat','aria-invalid'),'false');
  await fill('lon','-181');assert.equal(await attr('lon','aria-invalid'),'true');
  assert.match(await text('coordWarning'),/经度/);await click('pointUndo');
  assert.equal(await attr('originState','data-state'),'draft');assert.equal(await origin(),null);
  await click('savePlace');assert.equal((await places())[0].name,'北京');
  await p.locator('#notice button').click();assert.deepEqual(await places(),[]);
  await click('savePlace');await click('savedPlaces');await key('ArrowDown');
  assert.equal(await focus(),'cityChoice0');await key('Escape');assert.equal(await focus(),'savedPlaces');
  assert.ok(await id('mapEditor').isVisible());await click('cancelMap');
  assert.equal(await focus(),'expandMap');assert.equal(await origin(),null);
  assert.equal((await places())[0].name,'北京','explicit favorites are independent of a canceled route edit');
  const favorites=await places(),exampleDistance=await text('distance');
  await click('pickOrigin');
  assert.ok(await id('notice').isHidden(),'no stale cancellation message when opening the next draft');
  await p.locator('#preset button').nth(1).click();
  assert.ok(await p.evaluate(()=>{
    const dispatch=(id,options={})=>document.getElementById(id).dispatchEvent(new KeyboardEvent('keydown',{
      bubbles:true,cancelable:true,key:'z',code:'KeyZ',ctrlKey:true,...options
    }));
    return ['city','pointName','lat','lon'].every(id=>dispatch(id))&&dispatch('earth',{isComposing:true})&&
      dispatch('earth',{keyCode:229});
  }),'text editing and IME shortcuts belong to the input');
  await key('Control+z');assert.equal(await attr('originState','data-state'),'example');
  await key('Control+Shift+z');assert.equal(await val('pointName'),'北京');
  assert.equal(await origin(),null,'draft undo and redo never commit');
  await click('saveOrigin');
  assert.equal((await origin()).name,'北京');assert.equal(await text('fromPlace'),'北京');
  assert.notEqual(await text('distance'),exampleDistance);
  assert.ok(await undo.evaluate(el=>{
    const b=el.getBoundingClientRect();
    return b.width>0&&b.left>=0&&b.right<=innerWidth&&b.top>=0&&b.bottom<=innerHeight;
  }),'the saved-origin action is reachable in a short window');
  await undo.click();
  assert.equal(await origin(),null);assert.equal(await text('fromPlace'),'上海 · 示例');
  assert.equal(await text('distance'),exampleDistance);assert.deepEqual(await places(),favorites);
  assert.equal(await undo.count(),0,'undo is not a new edit');
  await click('pickOrigin');await click('saveOrigin');
  assert.equal(await focus(),'pickOrigin','saving restores the professional overview opener');
  assert.equal(await origin(),null);assert.equal(await undo.count(),0,'unchanged default');
  await click('pickOrigin');
  await p.locator('#preset button').first().focus();await key('End');await key('Enter');
  assert.equal(await val('pointName'),'青岛');
  await key('Enter');await click('pointUndo');assert.equal(await val('pointName'),'上海','repeat clicks do not add history');
  await click('pointRedo');
  await fill('city','-31.02001，179.78561');await key('Enter');
  assert.equal(await val('lat'),'-31.02001');assert.equal(await val('lon'),'179.78561');
  await fill('pointName','测试起点');await shot('draft');
  await click('saveOrigin');assert.equal(await attr('notice','data-tone'),'ok');
  const saved={lat:-31.02001,lon:179.78561,name:'测试起点'};
  assert.deepEqual(await origin(),saved);
  await click('changeOrigin');assert.equal(await attr('originState','data-state'),'current');
  assert.equal(await undo.count(),0,'starting a draft retires the previous commit action');
  await click('saveOrigin');assert.equal(await undo.count(),0,'unchanged custom point');
  await click('changeOrigin');await fill('pointName','临时改名');await click('saveOrigin');
  assert.equal(await text('fromPlace'),'临时改名');
  await undo.click();assert.deepEqual(await origin(),saved);assert.equal(await text('fromPlace'),saved.name);
  await click('changeOrigin');
  await click('aimToggle');assert.equal(await attr('originState','data-state'),'aim');await key('Escape');
  assert.ok(await id('mapEditor').isVisible());
  await click('resetOrigin');assert.equal(await attr('originState','data-state'),'draft');
  await key('Escape');assert.deepEqual(await origin(),saved);assert.equal(await focus(),'changeOrigin');
  const previous=JSON.stringify(saved,null,2);
  await p.evaluate(value=>localStorage.setItem('orbit.origin.v1',value),previous);
  await click('changeOrigin');await click('resetOrigin');await click('saveOrigin');assert.equal(await origin(),null);
  await undo.click();
  assert.equal(await p.evaluate(()=>localStorage.getItem('orbit.origin.v1')),previous);
  assert.equal(await text('fromPlace'),saved.name);assert.deepEqual(await places(),favorites);
  if(reduce==='app'){
    const failWrite=selector=>p.evaluate(selector=>{
      const set=Storage.prototype.setItem;
      Storage.prototype.setItem=function(k,v){
        if(k==='orbit.origin.v1')throw new DOMException('Synthetic quota failure','QuotaExceededError');
        return set.call(this,k,v);
      };
      try{document.querySelector(selector).click()}finally{Storage.prototype.setItem=set}
    },selector);
    await click('changeOrigin');await fill('pointName','只在本次生效');
    await failWrite('#saveOrigin');
    assert.equal(await attr('notice','data-tone'),'warn');assert.equal(await text('fromPlace'),'只在本次生效');
    assert.deepEqual(await origin(),saved);await undo.click();
    assert.equal(await text('fromPlace'),saved.name);assert.deepEqual(await origin(),saved);
    await click('changeOrigin');await fill('pointName','保持已保存的起点');await click('saveOrigin');
    await failWrite('#notice button');
    assert.equal(await attr('notice','data-tone'),'error');
    assert.equal(await text('fromPlace'),'保持已保存的起点');assert.equal((await origin()).name,'保持已保存的起点');
    await click('changeOrigin');await fill('pointName','稍后被替换');await click('saveOrigin');
    const newer={lat:39.91,lon:116.42,name:'另一个窗口的起点'};
    await p.evaluate(value=>localStorage.setItem('orbit.origin.v1',JSON.stringify(value)),newer);
    await undo.click();
    assert.deepEqual(await origin(),newer,'a stale action cannot overwrite a newer local choice');
    assert.equal(await attr('notice','data-tone'),'warn');
    assert.deepEqual(await places(),favorites);
  }
  await click('changeOrigin');await click('resetOrigin');await click('saveOrigin');assert.equal(await origin(),null);
  await click('atlasNav');await settle();
  assert.equal(await attr('atlasNav','aria-current'),'page');
  await click('atlasOrigin');assert.equal(await focus(),'city');
  assert.ok(await id('ppRail').isHidden(),'the rail is unavailable while editing');
  await key('Escape');assert.equal(await focus(),'atlasOrigin','canceling restores the atlas opener');
  assert.ok(await id('atlasPage').isVisible());assert.equal(await attr('atlasNav','aria-current'),'page');
  await settle();
  if(await id('atlasDirectory').isHidden())await click('atlasList');
  await settle();
  const row=p.locator('#atlasItems .atlas-region[data-code=JP]'),marker=p.locator('#atlasMarkers [data-code=JP]');
  await row.locator('button').first().focus();await key('ArrowRight');
  assert.ok(await row.locator('button:last-child:focus').count());
  assert.equal(await p.locator('#atlasMarkers .lit').getAttribute('data-code'),'JP');
  assert.equal(await p.locator('#atlasBranches path.lit').count(),1);
  await p.evaluate(()=>{window.beforePoll=document.activeElement;fixture.snapshot(373)});
  assert.ok(await p.evaluate(()=>document.activeElement===beforePoll));
  assert.match(await row.textContent(),/373 ms/);assert.match(await row.getAttribute('class'),/slow/);
  await key('ArrowDown');assert.equal(await p.locator('#atlasItems .lit').getAttribute('data-code'),'SG');
  await key('ArrowUp');await p.evaluate(()=>fixture.snapshot(92,6));assert.ok(await row.locator('button:last-child:focus').count());
  await shot('linked');
  if(await id('atlasDirectory').isVisible())await click('atlasList');await settle();
  await marker.hover();assert.match(await text('atlasTip'),/日本/);assert.equal(await marker.getAttribute('aria-describedby'),'atlasTip');
  await p.evaluate(()=>fixture.snapshot(129,6));assert.match(await text('atlasTip'),/129 ms/);
  await shot('tooltip');
  assert.ok(await id('atlasTip').evaluate(el=>{
    const t=el.getBoundingClientRect();
    return [...document.querySelectorAll('#earth .pin span')].every(e=>{
      const r=e.getBoundingClientRect();
      return !r.width||r.left>=t.right||r.right<=t.left||r.bottom<=t.top||r.top>=t.bottom;
    });
  }),'region detail must not obscure the origin or destination');
  await p.mouse.move(width-10,15);assert.ok(await id('atlasTip').isHidden());
  await click('atlasList');await settle();await row.locator('button').first().click();await settle();
  if(width<1080){assert.equal(await focus(),'atlasList');assert.ok(await id('atlasDirectory').isHidden())}
  const outbound=await p.evaluate(()=>fixture.actions);
  assert.deepEqual(outbound.filter(m=>['select','service','measure','failover','exit'].includes(m.type)),[]);
  assert.doesNotMatch(JSON.stringify(outbound),/179\.78561|31\.02001|北京|青岛|测试起点/);
  assert.deepEqual(errors,[]);
  await ctx.close();console.log('PASS origin, map and keyboard',width,height,theme,reduce);
}
(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe'});
  try{
    await run(browser,1272,836,'midnight');
    await run(browser,922,560,'glacier','os');
    await run(browser,1440,900,'aurora','app');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
