'use strict';
// Exercise the same integrated workspace in the disconnected lesson and
// a simulated, read-only pipe session. scenario.cjs denies external requests.
const {start,setup,root}=require('./scenario.cjs'),assert=require('node:assert/strict'),path=require('node:path'),fs=require('node:fs');
const dir=path.join(root,'build','artifacts','atlas340');
fs.mkdirSync(dir,{recursive:true});
const qa=async(browser,{globe=true,parallel=true,live=false}={})=>{
  const {page:p,click,key,done,issues}=await setup(browser,{width:1440,height:900,globe,parallel,hostOnly:true,
    profile:false,run:false,theme:globe?'midnight':'glacier',motion:globe?'system':'reduce',manual:true});
  const $=s=>p.locator(s),hit=s=>$(s).click(),value=s=>$(s).textContent();
  const settle=async()=>{await p.waitForFunction(()=>!document.querySelector('#earth').dataset.flying);await p.waitForTimeout(175)};
  const shot=async name=>{
    if(!process.argv.includes('--shots'))return;
    await settle();
    await p.screenshot({path:path.join(dir,[live?'feed':'lesson',globe?'3d':'2d',name].join('-')+'.png')});
  };
  const only=async(where)=>{
    assert.equal(await p.evaluate(where=>document.querySelectorAll('#earth').length===1&&document.querySelectorAll('#top').length===1&&
      document.querySelector(where+' #earth')===window.savedEarth&&document.querySelector('#top')===window.savedBar,where),true,where);
  };
  const base=await p.evaluate(()=>{
    window.savedEarth=document.querySelector('#earth');window.savedBar=document.querySelector('#top');
    return JSON.stringify(localStorage);
  });
  const start=async()=>{
    if(live){
      await p.evaluate(require('./watchfeed.cjs'));
      await click('launchObserver');
      assert.equal(await p.evaluate(()=>sim.queue.filter(m=>m.type==='observer').length),0);
      await hit('.ob-actions .primary');
      await p.evaluate(()=>ref.init(2048));
    }else await click('launchStars');
    await $('main#observerDialog[data-integrated] #top').waitFor();
    assert.equal(await $('dialog[open]').count(),0);
    assert.equal(await value('.ob-summary h3'),'美国 03');
    await only('.ob-sky');
  };
  const jp='.obl-node[data-name="日本 02"]',sg='.obl-node[data-name="新加坡 03"]';
  const flip=async(code)=>{
    if(live)await p.evaluate(code=>ref.next(['美国 03','日本 02','新加坡 03',''][code],code===3?'rule':'global'),code);
    else await $('.st-lesson button').nth(code).click();
  };
  try{
    await shot('start');await start();await shot('overview');
    await hit('.ob-row[data-code=JP]');await settle();await only('.wm-frame');
    assert.equal(await $('.obl-region').inputValue(),'JP');
    assert.equal(await $('.wm-follow').getAttribute('aria-pressed'),'false');
    await $(jp).hover();
    await p.waitForFunction(()=>document.querySelector('.wm-candidate b').textContent==='日本 02');
    await settle();
    assert.equal(await $('.wm-follow').getAttribute('aria-pressed'),'true');
    await hit(jp);await hit('.obl-star[data-name="日本 02"]');await hit('.obl-clear-filters');
    assert.equal(await value('.obl-star-count'),'1');
    assert.equal(await value('.wm-live b'),'美国 03');
    assert.equal(await value('.wm-candidate b'),'日本 02');
    assert.ok(await $('.obl-node').count()<=45);
    await shot('compare');
    await hit('.obl-stars');
    assert.equal(await $('.obl-node').count(),1);
    await hit('.st-home');await only('.ob-sky');
    await hit('.st-into');await only('.wm-frame');
    assert.equal(await $('.obl-node').count(),1);
    assert.ok(await $('.wm-candidate[data-chosen]').isVisible());
    await hit('.obl-clear-filters');
    const old=await value('.wm-from');
    await hit('.wm-from');await $('.wm-city').fill('qingdao');
    await $('.wm-place').first().waitFor();await key('Enter');
    assert.match(await value('.wm-picked b'),/青岛/);
    await $('.wm-city').fill('999, 721');
    assert(await $('.wm-save').isDisabled());await key('Control+Enter');
    assert(await $('.wm-point').isVisible());
    await key('Escape');assert.equal(await value('.wm-from'),old);
    await hit('.wm-from');await $('.wm-city').fill('36.09, 120.38');await key('Enter');
    assert.match(await value('.wm-picked'),/36\.0900.*120\.3800/);
    await settle();
    const rect=await $('.wm-frame #earth').boundingBox();
    await p.mouse.click(rect.x+rect.width*.51,rect.y+rect.height*.59);
    await p.waitForFunction(()=>document.querySelector('.wm-picked b').textContent==='自选起点');
    await hit('.wm-save');assert.match(await value('.wm-from'),/自选起点.*本次/);
    await hit('.wm-from');await $('.wm-city').fill('qingdao');await key('Enter');
    await shot('origin');await key('Control+Enter');
    assert.match(await value('.wm-from'),/青岛.*本次/);
    await hit('.st-home');assert.match(await value('.ob-route'),/青岛（本次）/);
    await key('/');assert(await $('.obl-query').evaluate(el=>el===document.activeElement));
    await $('.obl-query').fill('新加坡 03');await hit(sg);await hit('.obl-clear-filters');
    await flip(1);await settle();
    assert.equal(await value('.wm-live b'),'日本 02');assert.equal(await value('.wm-candidate b'),'新加坡 03');
    assert(await $('.wm-recent').isVisible());await shot('follow');
    await hit('.wm-world');await settle();
    assert.equal(await $('.wm-follow').getAttribute('aria-pressed'),'false');
    await flip(0);
    assert.equal(await $('.wm-follow').getAttribute('aria-pressed'),'false');
    await hit('.st-home');await hit('.st-into');
    assert.equal(await $('.wm-follow').getAttribute('aria-pressed'),'false');
    await hit('.wm-follow');await settle();
    await $('.st-immersive').focus();await key('i');
    assert(await $('.wm-view[data-full]').isVisible());await only('.wm-frame');
    await shot('immersive');await hit('.wm-pop');assert(await $('.wm-view[data-panel]').isVisible());
    await shot('drawer');await hit('.wm-from');await settle();
    const cinema=await $('.wm-frame #earth').boundingBox();
    await p.mouse.click(cinema.x+cinema.width*.42,cinema.y+cinema.height*.55);
    await p.waitForFunction(()=>document.querySelector('.wm-picked b')?.textContent==='自选起点');
    await hit('.wm-cancel');await $('.wm-pop').focus();await key('Escape');assert.equal(await $('.wm-view[data-panel]').count(),0);
    await key('Escape');assert.equal(await $('.wm-view[data-full]').count(),0);
    await flip(1);await p.waitForTimeout(80);await flip(0);await settle();
    await hit('.oc-fold');await $('.oc-field').focus();await key('Home');
    await $('.wm-view[data-review]').waitFor();
    assert(await $('.wm-from').isDisabled());
    assert((await $('.wm-segment').count())>=2);
    const at=await value('.wm-live b');
    if(live){await flip(2);assert.equal(await value('.wm-live b'),at)}
    await $('.wm-segment').nth(1).click();
    assert.notEqual(await value('.wm-live b'),at);
    await shot('replay');await hit('.wm-return-live');
    assert.equal(await value('.wm-live b'),live?'新加坡 03':'美国 03');
    if(!live)assert.equal(await value('.wm-candidate b'),'新加坡 03');
    await flip(3);assert.match(await value('.wm-mode'),/规则/);
    await settle();assert.equal(await $('.duet-tag[data-role=active]:visible').count(),0);
    await flip(0);await settle();
    if(globe){
      await p.evaluate(()=>window.dispatchEvent(new Event('blur')));
      assert(await $('#earth[data-unfocused]').isVisible());
      assert.equal(await $('.st-light').first().evaluate(el=>getComputedStyle(el).animationName),'none');
      await p.evaluate(()=>window.dispatchEvent(new Event('focus')));
    }else assert.equal(await $('.st-light').first().evaluate(el=>getComputedStyle(el).animationName),'none');
    await hit('.wm-from');await hit('.wm-original');await hit('.wm-save');assert.equal(await value('.wm-from'),old);
    await hit('.ob-stop');
    assert.equal(await p.evaluate(()=>JSON.stringify(localStorage)),base);
    assert.equal(await $('.st-light,.oc-rail,.wm-view,#observerDialog').count(),0);
    assert.equal(await p.evaluate(()=>savedEarth===document.querySelector('#earth')&&savedBar===document.querySelector('#top')),true);
    assert.deepEqual(await p.evaluate(()=>sim.queue.filter(m=>m.type==='observer').map(m=>m.action)),live?['startPipe','stop']:[]);
    if(live){await p.evaluate(()=>ref.next('日本 02'));assert.equal(await $('#observerDialog').count(),0)}
    await key('Control+k');await $('#commandQuery').fill('离线体验星图');await key('Enter');
    await $('.st-lesson').waitFor();await hit('.st-into');
    assert.equal(await value('.wm-from'),old);
    assert.equal(await value('.obl-star-count'),'星标');
    assert.equal(await $('.wm-candidate[data-chosen]').count(),0);
    await hit('.ob-stop');
    await done();console.log('PASS integrated',globe?'3D':'2D',parallel?'parallel':'normal',live?'2048 fixture':'no-IPC lesson');
  }catch(e){
    console.error({globe,parallel,live,issues});
    if(!p.isClosed())await p.screenshot({path:path.join(dir,'failure.png')});throw e;
  }
};
async function regionPress(browser){
  const {page:p,click,done}=await setup(browser,{width:1280,height:800,parallel:true,hostOnly:true,
    profile:false,run:false,motion:'reduce',manual:true,globe:false});
  await p.evaluate(require('./watchfeed.cjs'));
  await click('launchObserver');await p.locator('.ob-actions .primary').click();
  await p.evaluate(()=>ref.init(2048));
  const row=p.locator('.ob-row[data-code=SG]');
  await row.waitFor();
  const hold=async keys=>{
    await row.focus();
    await row.evaluate(el=>window.held=el);
    if(keys)await p.keyboard.down('Space');
    else{
      const box=await row.boundingBox();
      await p.mouse.move(box.x+72,box.y+box.height/2);await p.mouse.down();
    }
  };
  const release=keys=>keys?p.keyboard.up('Space'):p.mouse.up();
  for(const keys of [false,true]){
    await hold(keys);
    // Changing the selected group and its own best reading between press
    // and release should preserve the same button and current focus.
    await p.evaluate(()=>{
      ref.last.Regions[1].Nodes[0].Delay=25;ref.next('新加坡 03');
    });
    assert(await row.evaluate(el=>el===held&&el===document.activeElement&&el.hasAttribute('data-current')&&
      el.querySelector('b').textContent==='25 ms'&&el.querySelectorAll('small').length===1));
    await release(keys);
    await p.locator('.wm-frame').waitFor();
    assert.equal(await p.locator('.obl-region').inputValue(),'SG');
    await p.locator('.st-home').click();
    await p.evaluate(()=>ref.next('美国 03'));
    assert(!await row.evaluate(el=>el.hasAttribute('data-current')||!!el.querySelector('small')));
    await hold(keys);
    await p.evaluate(()=>{
      const group=ref.last.Regions.pop();ref.update();
      ref.last.Regions.push(group);ref.update();
    });
    assert(await row.evaluate(el=>el!==held&&!held.isConnected));
    await release(keys);await p.evaluate(()=>held.click());
    assert.equal(await p.locator('.wm-frame').count(),0,'removed press ignored');
  }
  const stable=await p.evaluate(()=>{
    const list=document.querySelector('.ob-list'),rows=[...list.querySelectorAll('.ob-row')];
    const removed=rows[0];
    list.scrollTop=31;const top=list.scrollTop;
    for(let i=0;i<20;i++){
      const item=ref.last.Regions[1].Nodes[0];item.Delay=i%2?32:0;
      ref.update();
      const el=list.querySelector('[data-code=SG]');
      if(el.querySelector('b').textContent!==(i%2?'32 ms':'—')||
         el.querySelector('.ob-bar i').style.width!==(i%2?'100%':'0%')||
         !el.title.includes((i%2?'1':'0')+' 个有近期延迟记录'))return false;
    }
    if(list.scrollTop!==top||!rows.every((r,i)=>r===list.children[i]))return false;
    ref.last.Regions.reverse();ref.update();
    if(list.children[1]!==removed||list.firstElementChild.dataset.code!=='SG')return false;
    ref.update({Mode:'direct',Node:'DIRECT',Regions:[],ObservedOthers:[]});
    if(!list.querySelector('.ob-empty')||list.querySelector('.ob-row'))return false;
    ref.update(ref.data(2048));
    delete window.held;
    return !list.querySelector('.ob-empty')&&list.querySelectorAll('.ob-row').length===rows.length;
  });
  assert(stable,'count, order, row identity, empty and refill');
  await p.locator('.ob-stop').click();
  await done();
  console.log('PASS region press, Space, stale replacements, in-place readings and focus during 2,048-node updates');
}
(async()=>{
  const b=await start();
  try{
    await regionPress(b);
    if(process.argv.includes('--region-only'))return;
    for(const globe of [true,false]){
      await qa(b,{globe,parallel:globe});
      await qa(b,{globe,parallel:!globe,live:true});
    }
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
