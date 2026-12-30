'use strict';
const {enterProfessional}=require('./scenario.cjs');
// Synthetic desktop bridge. No executable, network controller or user profile.
const {chromium}=require('../build/qa/node_modules/playwright-core');
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const root=path.resolve(__dirname,'..'),out=path.join(root,'build','globe4');
const screenshots=process.argv.includes('--shots');
fs.mkdirSync(out,{recursive:true});
function fixture({theme,globe,count,mode='global',run=true,parallel=false,testing=false,defer=false}){
  if(!globe){
    const get=HTMLCanvasElement.prototype.getContext;
    HTMLCanvasElement.prototype.getContext=function(t,...args){return t==='webgl2'?null:get.call(this,t,...args)};
  }
  localStorage.setItem('orbit.prefs.v1',JSON.stringify({theme,locate:false,autoMeasure:false,animate:true}));
  const groups=[['US','美国',139],['JP','日本',58],['SG','新加坡',73],['HK','香港',43],['TW','台湾',71],['DE','德国',165],['AU','澳大利亚',130],['GB','英国',155]];
  const rows=Array.from({length:count},(_,i)=>{
    const [code,base,ms]=groups[i%groups.length],n=Math.floor(i/groups.length)+1;
    return {name:base+' '+String(n).padStart(2,'0'),code,protocol:'ss',delay:ms+3*n,key:(i+101).toString(16).padStart(32,'0')};
  });
  const card={id:'local-example',name:'星轨 · 测试数据',remote:false,revision:1,updated:Date.now(),groups:[],autoCount:0,groupCount:0,count:rows.length,regions:groups.length,selected:'美国 03',interval:0,pins:[],pinError:''};
  const state={running:run,epoch:101,sequence:1,mode,busy:false,operation:'',status:run?'running':'stopped',
    network:{port:0,ipv6:false,dns:'system',rules:''},applied:run?{dns:'system'}:null,
    preferred:card.id,profiles:[card],profileId:run?card.id:'',port:17897,lease:'off',testing,parallel,selectionIds:true,
    selected:card.selected,pinsSupported:true,qualityScoped:true,uncertain:false,changedProfile:false,
    route:[card.selected],pins:[],version:'1.19.36'};
  if(parallel)Object.assign(state,{running:false,status:'stopped',lease:'parallel',port:0,preferred:'',profiles:[],profileId:'',selected:'',runtimeMissing:true,libraryClosed:false,fault:'并行只读'});
  const listeners=[],queue=[];
  const send=m=>listeners.forEach(cb=>cb({data:structuredClone(m)}));
  const update=patch=>{Object.assign(state,patch||{});state.sequence++;send({type:'clientState',state})};
  let gen=7;
  const data=()=>({
    Mode:state.mode,Node:state.mode==='global'?state.selected:'',GlobalSelection:state.selected,
    MixedPort:state.port,Version:'v1.19.36',Tun:false,ActiveDelay:rows.find(n=>n.name===state.selected)?.delay??-1,
    Error:'',RuleSummary:'',Regions:groups.map(([Code])=>({Code,Error:'',Nodes:rows.filter(n=>n.code===Code).map(n=>({
      Name:n.name,At:Date.now()-700,Delay:n.delay,Selected:n.name===state.selected&&state.mode==='global',CanSelect:state.mode==='global'
    }))}))
  });
  const snap=(current=data(),generation=gen,epoch=state.epoch)=>send({type:'snapshot',epoch,generation,port:state.port,
    data:current,route:{Kind:'Other',Port:0},enabled:false});
  const rates=(down,up)=>send({type:'traffic',epoch:state.epoch,down,up});
  const switchTo=(name,mode='global')=>{
    card.selected=name;gen++;update({selected:name,mode,route:[name]});snap();
  };
  const requests=()=>queue.filter(m=>m.type==='select');
  const end=(error='',extra={})=>{
    const m=requests().at(-1);
    send({type:'selection',epoch:m.epoch,target:m.target,requestId:m.requestId,error,...extra});
  };
  const keys=()=>send({type:'qualityKeys',epoch:state.epoch,id:card.id,entries:rows.map(({name,key})=>({name,key}))});
  const postMessage=m=>{
    queue.push(m);
    if(m.type==='ready'){
      update();
      if(state.running){keys();if(!defer){snap();rates(1200000,238667)}}
    }
    if(m.type==='client'&&m.action==='state')update();
    if(m.type==='client'&&m.action==='nodes')send({type:'clientNodes',id:m.id,requestId:m.requestId,nodes:rows,groups:[],error:''});
  };
  window.chrome=window.chrome||{};
  window.chrome.webview={addEventListener:(k,cb)=>{if(k==='message')listeners.push(cb)},postMessage:m=>postMessage(structuredClone(m))};
  window.fake={state,rows,queue,send,update,snap,switchTo,end,keys,data,rates,requests,
    hide:(hidden,lowMemory=false)=>send({type:'windowState',compact:false,hidden,lowMemory})};
}
async function pageFor(browser,{theme='midnight',width=1280,height=810,count=64,globe=true,reduce=false,scale=1,hasTouch=false,clock=false,...rest}={}){
  const p=await browser.newPage({viewport:{width,height},deviceScaleFactor:scale,locale:'zh-CN',hasTouch,
    reducedMotion:reduce?'reduce':'no-preference',serviceWorkers:'block'});
  if(clock)await p.clock.install({time:new Date()});
  p.setDefaultTimeout(6000);
  const errors=[];
  p.on('pageerror',e=>errors.push(e.stack));
  p.on('console',m=>{if(m.type()==='error')errors.push(m.text().slice(0,100))});
  await p.route('**/*',r=>{
    const u=new URL(r.request().url());
    if(u.origin!=='https://orbit.local'||!/^\/(?:earth\/)?[a-zA-Z0-9_-]+\.(?:css|jpg|js|html)$/.test(u.pathname)){
      errors.push('Unexpected request '+u.origin);return r.abort();
    }
    return r.fulfill({path:path.join(root,u.pathname.startsWith('/earth/')?'assets':'web',u.pathname)});
  });
  await p.addInitScript(fixture,{theme,count,globe,...rest});
  await p.goto('https://orbit.local/index.html');await enterProfessional(p);
  if(errors.length)throw Error(errors.join('\n'));
  await p.waitForSelector('#earth[data-ready]');
  await p.evaluate(()=>{
    window.savedEarth=document.querySelector('#earth');
    window.savedTop=document.querySelector('#top');
    window.startStorage=JSON.stringify(localStorage);
  });
  async function shot(name){
    if(!screenshots)return;
    await p.waitForFunction(()=>!document.querySelector('#earth').dataset.flying);
    await p.waitForTimeout(180);
    await p.screenshot({path:path.join(out,(globe?'globe':'flat')+'-'+p.viewportSize().width+'-'+name+'.png'),animations:'disabled'});
  }
  const done=async()=>{await p.close();assert.deepEqual(errors,[])};
  return {p,errors,shot,done};
}
const entry='#ownedStarMap';
const jp='.obl-node[data-name="日本 02"]',sg='.obl-node[data-name="新加坡 03"]',us='.obl-node[data-name="美国 03"]';
async function stateCheck(p,where){
  const one=await p.evaluate(where=>{
    const root=document.querySelector(where);
    return [!!root,document.querySelectorAll('#earth').length,document.querySelectorAll('#top').length,
      root?.contains(window.savedEarth),document.querySelector('#top')===window.savedTop,
      document.querySelectorAll('.wm-view').length,document.querySelectorAll('.st-light').length];
  },where);
  assert.deepEqual(one,[true,1,1,true,true,where==='.wm-frame'?1:0,where==='.wm-frame'||where==='.ob-sky'?2:0]);
}
async function flow(browser,globe){
  const {p,errors,shot,done}=await pageFor(browser,{globe,theme:globe?'midnight':'glacier',reduce:!globe,width:globe?1440:950,height:globe?900:605,count:globe?2048:64});
  const $=q=>p.locator(q),hit=q=>$(q).click(),value=q=>$(q).textContent(),key=k=>p.keyboard.press(k);
  const choose=async(selector,name)=>{
    await $('.obl-query').fill(name);
    await hit(selector);
    await hit('.obl-clear-filters');
  };
  const calls=()=>p.evaluate(()=>fake.requests());
  const label=async()=>assert.equal(await value('.st-source'),'独立代理');
  try{
    await hit(entry);
    await $('main[data-owned]').waitFor();
    await label();
    await stateCheck(p,'.ob-sky');
    assert.equal(await value('.ob-summary h3'),'美国 03');
    await p.evaluate(()=>fake.rates(16777216,524288));
    assert((await value('.ob-rates')).includes('16'));
    await shot('overview');
    await hit('.ob-row[data-code=JP]');
    await stateCheck(p,'.wm-frame');
    assert.equal(await $('.obl-region').inputValue(),'JP');
    // A virtual list intentionally clears previews on scroll. Move the
    // pointer after the first resize/scroll has settled.
    await $(jp).scrollIntoViewIfNeeded();
    await p.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))));
    const bounds=await $(jp).boundingBox();
    await p.mouse.move(bounds.x+90,bounds.y+bounds.height/2,{steps:4});
    await p.waitForFunction(()=>document.querySelector('.wm-candidate b').textContent==='日本 02');
    assert(await $('.ow-open').isDisabled());
    await hit(jp);
    assert(await $('.ow-open').isEnabled());
    await hit('.obl-star[data-name="日本 02"]');
    await hit('.obl-clear-filters');
    assert.equal(await value('.ow-label strong'),'日本 02');
    assert.equal(await value('.wm-live b'),'美国 03');
    assert.equal(await value('.wm-candidate b'),'日本 02');
    await shot('compare');
    assert.equal((await calls()).length,0);
    await hit('.ow-open');
    await $('.ow-sheet[open]').waitFor();
    assert.equal(await value('.ow-route:first-child b'),'美国 03');
    assert.equal(await value('.ow-route:last-child b'),'日本 02');
    assert(await $('.ow-cancel').evaluate(e=>e===document.activeElement));
    assert((await $('.ow-sheet').boundingBox()).height<395);
    await shot('confirm');
    await key('Escape');
    assert.equal(await $('.ow-sheet').count(),0);
    assert.equal((await calls()).length,0);
    await hit('.ow-open');
    await p.evaluate(()=>{fake.rows[9].delay++;fake.snap()});
    assert(await $('.ow-apply').isEnabled());
    await hit('.ow-apply');
    const [req]=await calls();
    assert(req?.requestId>0&&Number.isSafeInteger(req.requestId));
    assert.equal(req.target,'日本 02');assert.equal(req.epoch,101);assert.equal(req.previous,'美国 03');assert.equal(req.generation,7);
    assert(await $('.ow-open').isDisabled());
    assert.equal(await value('.wm-live b'),'美国 03');
    await p.evaluate(()=>fake.end('',{requestId:-1}));
    assert.equal(await $('.ow-open').getAttribute('aria-busy'),'true');
    await p.evaluate(()=>fake.end('测试失败，原节点未改变'));
    assert.equal(await value('.wm-live b'),'美国 03');
    assert.equal(await value('.ow-status'),'测试失败，原节点未改变');
    assert(await $('.ow-open').isEnabled());
    await shot('failure');
    await hit('.ow-open');await hit('.ow-apply');
    await p.evaluate(()=>fake.end(''));
    assert.equal(await $('.ow-status').getAttribute('data-tone'),'error');
    assert.equal(await value('.wm-live b'),'美国 03');
    await hit('.ow-open');await hit('.ow-apply');
    await p.evaluate(()=>{fake.switchTo('日本 02');fake.end('');fake.rates(2345678,456789)});
    assert.equal(await $('.ow-status').getAttribute('data-tone'),'ok');
    assert.equal(await value('.wm-live b'),'日本 02');
    assert(await $(jp).isVisible());
    assert.equal(await value('.wm-candidate b'),'浏览节点');
    assert.equal(await value('.obl-star-count'),'1');
    assert(await $('.ow-open').isDisabled());
    assert.equal((await calls()).length,3);
    await shot('success');
    await hit('.wm-recent');
    assert.equal(await value('.ow-label strong'),'美国 03');
    await hit('.ow-open');
    await p.evaluate(()=>{fake.switchTo('新加坡 03');fake.switchTo('日本 02')});
    assert(await $('.ow-apply').isDisabled());
    await hit('.ow-cancel');
    assert.equal((await calls()).length,3);
    await hit('.st-home');
    await stateCheck(p,'.ob-sky');
    await hit('.st-into');
    assert.equal(await value('.ow-label strong'),'美国 03');
    await hit('.ow-open');
    await p.evaluate(()=>fake.keys());
    assert(await $('.ow-apply').isDisabled());
    await hit('.ow-cancel');
    assert(await $('.ow-open').isDisabled());
    await choose(sg,'新加坡 03');
    await hit('.ow-open');
    await p.evaluate(()=>fake.update({busy:true}));
    assert(await $('.ow-apply').isDisabled());
    await hit('.ow-cancel');
    await p.evaluate(()=>fake.update({busy:false}));
    assert(await $('.ow-open').isEnabled());
    await p.evaluate(()=>{const d=fake.data();d.Regions[0].Nodes.push(d.Regions[2].Nodes[2]);fake.snap(d)});
    assert(await $('.ow-open').isDisabled());
    await p.evaluate(()=>{const d=fake.data();d.Regions[2].Nodes[2].CanSelect=false;fake.snap(d)});
    assert(await $('.ow-open').isDisabled());
    await p.evaluate(()=>{fake.snap({...fake.data(),Error:'测试读取失败'});fake.rates(43210,6789)});
    assert(await $('.ow-open').isDisabled());
    assert.equal(await $('main[data-owned]').getAttribute('data-unverified'),'');
    await p.evaluate(()=>fake.snap());
    assert(await $('.ow-open').isEnabled());
    await p.evaluate(()=>fake.switchTo('日本 02','rule'));
    assert(await $('.ow-open').isDisabled());
    await p.evaluate(()=>fake.switchTo('日本 02','direct'));
    assert(await $('.ow-open').isDisabled());
    await p.evaluate(()=>fake.switchTo('日本 02','global'));
    await hit('.wm-from');
    assert(!await $('.ow-bar').isVisible());
    await hit('.wm-cancel');
    await hit('.st-immersive');
    await hit('.wm-pop');
    await choose(us,'美国 03');
    await shot('cinema');
    await hit('.ow-open');
    await key('Escape');
    await key('Escape');await key('Escape');
    await $('.oc-field').focus();
    await key('Home');
    assert(!await $('.ow-bar').isVisible());
    assert.equal((await calls()).length,3);
    await key('End');
    assert(await $('.ow-bar').isVisible());
    await hit('.ow-open');
    await p.evaluate(()=>fake.hide(true,true));
    assert.equal(await $('main[data-owned]').count(),0);
    assert.equal(await $('.ow-sheet').count(),0);
    await p.evaluate(()=>fake.hide(false));
    await p.waitForSelector('#earth[data-ready]');
    await stateCheck(p,'#overviewBody');
    assert.equal(await p.evaluate(()=>fake.queue.filter(m=>m.type==='observer'||m.type==='client'&&m.action==='stop').length),0);
    await hit(entry);await label();await hit('.st-into');
    assert.equal(await value('.obl-star-count'),'星标');
    await choose(sg,'新加坡 03');await hit('.ow-open');await hit('.ow-apply');
    await hit('.ob-stop');
    await hit(entry);await label();
    assert(await $('.ob-refresh').isDisabled());
    await p.evaluate(()=>{fake.switchTo('新加坡 03');fake.end('')});
    assert(await $('.ob-refresh').isEnabled(),'reopened map received pending selection result');
    assert.equal(await value('.ob-summary h3'),'新加坡 03');
    await p.evaluate(()=>fake.update({epoch:102,selected:'',running:false,status:'stopped',profileId:'',profiles:[],preferred:'',libraryClosed:true}));
    assert.equal(await $('main[data-owned]').count(),0);
    assert.equal(await p.evaluate(()=>fake.queue.filter(m=>m.type==='observer'||m.type==='client'&&m.action==='stop').length),0);
    assert.equal((await calls()).length,4);
    await hit('#launchStars');
    assert.equal(await $('.st-source').textContent(),'离线模拟');
    await hit('.st-into');await hit(jp);
    assert.equal(await $('.ow-open').count(),0);
    await hit('.ob-stop');
    assert.equal((await calls()).length,4);
    console.log('PASS '+(globe?'globe':'flat')+' owned map, explicit switching, stale confirmations, readback, interruption, offline isolation');
    await done();
  }catch(e){console.error(errors.join('\n'));await p.screenshot({path:path.join(out,'failure.png')});throw e}
}
async function isolation(browser){
  const {p,shot,done,errors}=await pageFor(browser,{globe:false,theme:'space',width:1100,height:720,defer:true});
  const $=q=>p.locator(q),hit=q=>$(q).click(),value=q=>$(q).textContent();
  try{
    await hit(entry);
    await stateCheck(p,'.ob-sky');
    assert.equal(await value('.ob-summary h3'),'正在获取线路');
    assert(await $('.st-into').isDisabled());
    await p.keyboard.press('i');
    assert.equal(await $('.wm-frame').count(),0);
    await shot('waiting');
    await p.keyboard.press('F5');
    assert(await $('.ob-refresh').isDisabled());
    await p.keyboard.press('F5');
    assert.equal(await p.evaluate(()=>fake.queue.filter(m=>m.type==='refresh').length),1);
    await p.evaluate(()=>{
      fake.send({type:'busy',action:'refresh',active:false,epoch:101});
      fake.snap({...fake.data(),Error:'模拟读取失败'});
    });
    assert.equal(await value('.ob-summary h3'),'暂未读到线路');
    assert(await $('.ob-refresh').isEnabled());
    await shot('lost');
    await hit('.ow-retry');
    assert.equal(await p.evaluate(()=>fake.queue.filter(m=>m.type==='refresh').length),2);
    await p.evaluate(()=>{fake.send({type:'busy',action:'refresh',active:false,epoch:101});fake.snap()});
    assert(await $('.st-into').isEnabled());
    await hit('.ob-stop');
    await stateCheck(p,'#overviewBody');
    await p.keyboard.press('Control+k');await $('#commandQuery').fill('打开星轨实时星图');
    await p.keyboard.press('Enter');
    await stateCheck(p,'.wm-frame');
    await hit('.ob-stop');
    await hit('#profilesNav');await hit('#ownedFromProfile');
    await stateCheck(p,'.wm-frame');
    await $('#o5prism').waitFor({state:'hidden'});
    await $('.obl-query').fill('日本 02');await hit(jp);await hit('.ow-open');
    await p.evaluate(()=>fake.snap({...fake.data(),Mode:'direct'},8,100));
    assert(await $('.ow-apply').isEnabled());
    await p.evaluate(()=>fake.snap({...fake.data(),MixedPort:23456}));
    assert(await $('.ow-apply').isDisabled());
    await p.evaluate(()=>fake.snap());
    assert(await $('.ow-apply').isDisabled());
    await hit('.ow-cancel');
    for(const [field,bad,good] of [['selectionIds',false,true],['uncertain',true,false],['selected','其他','美国 03'],['port',0,17897]]){
      await p.evaluate(([field,value])=>fake.update({[field]:value}),[field,bad]);
      assert(await $('.ow-open').isDisabled(),field);
      await p.evaluate(([field,value])=>fake.update({[field]:value}),[field,good]);
      assert(await $('.ow-open').isEnabled(),field);
    }
    await p.evaluate(()=>{
      const s=fake.data();s.Node='香港 01';s.MixedPort++;fake.snap(s);
    });
    assert.equal(await value('.wm-live b'),'美国 03');
    assert(await $('.ow-open').isDisabled());
    await p.evaluate(()=>{fake.snap();fake.update({selected:'智能组'});fake.snap({...fake.data(),Node:'美国 03'})});
    await hit('.ow-open');
    assert.equal(await value('.ow-route:first-child .ow-name small'),'当前策略组 · 智能组');
    assert.equal(await value('.ow-route:first-child b'),'美国 03');
    await p.evaluate(()=>fake.update({testing:true}));
    assert.equal(await $('.ow-sheet').count(),0);
    for(const patch of [{testing:true},{testing:false,parallel:true},{parallel:false,runtimeMissing:true},{runtimeMissing:false,libraryClosed:true}]){
      await p.evaluate(v=>{fake.update(v);document.querySelector('#ownedStarMap').click()},patch);
      assert.equal(await $('main[data-owned]').count(),0);
    }
    await p.evaluate(()=>fake.update({epoch:102,selected:'',running:false,status:'stopped',profileId:'',profiles:[],preferred:'',libraryClosed:true}));
    await $('#o5prism').waitFor({state:'visible'});
    await enterProfessional(p);
    await hit('#launchObserver');await hit('.ob-actions .primary');
    await p.evaluate(()=>{
      const {requestId}=fake.queue.find(m=>m.type==='observer'&&m.action==='startPipe');
      fake.send({type:'observerState',requestId,active:true,data:fake.data()});
    });
    assert.equal(await value('.st-source'),'管道只读');
    await hit('.st-into');await $('.obl-query').fill('日本 02');await hit(jp);
    assert.equal(await value('.wm-candidate b'),'日本 02');
    assert.equal(await $('.ow-open').count(),0);
    await p.evaluate(()=>document.querySelector('#ownedStarMap').click());
    assert.equal(await $('main[data-owned]').count(),0);
    await hit('.ob-stop');
    assert.equal(await p.evaluate(()=>fake.requests().length),0);
    await stateCheck(p,'#overviewBody');
    console.log('PASS cold start, refresh, fault recovery, profile entry, port, identity, read-only and testing isolation');
    await done();
  }catch(e){console.error(errors.join('\n'));await p.screenshot({path:path.join(out,'failure.png')});throw e}
}
async function layout(browser){
  for(const [theme,width,height,hasTouch] of [['tactical',768,470,false],['aurora',930,670,true],['space',1220,760,false],['glacier',1920,1080,false]]){
    const {p,shot,done,errors}=await pageFor(browser,{globe:false,theme,width,height,hasTouch,reduce:hasTouch});
    const $=q=>p.locator(q),hit=q=>hasTouch?$(q).tap():$(q).click();
    try{
      const name='日本 | 长名 · <img src=x> '+('あいうえおABCDE'.repeat(12))+' · 2026';
      await p.evaluate(n=>{fake.rows[1].name=n;fake.snap()},name);
      await hit(entry);
      await hit('.ob-explore');
      await $('.obl-query').fill('长名');
      await hit('.obl-node');await hit('.ow-open');
      assert.equal(await $('.ow-route:last-child b').textContent(),name);
      assert.equal(await $('.ow-sheet img').count(),0);
      const sizes=await p.evaluate(()=>{
        const rect=q=>document.querySelector(q).getBoundingClientRect();
        const panel=document.querySelector('.ow-sheet');
        return {overflow:Math.max(panel.scrollWidth-panel.clientWidth,document.documentElement.scrollWidth-innerWidth),
          dialog:rect('.ow-sheet').height,bar:rect('.ow-bar').right,list:rect('.obl-scroll').height,
          visible:rect('.ow-open').bottom<=innerHeight&&rect('.ow-open').right<=innerWidth};
      });
      assert(sizes.overflow<2&&sizes.visible&&sizes.list>45&&sizes.dialog<height&&sizes.bar<width,JSON.stringify({width,sizes}));
      await shot('long-name');
      await hit('.ow-cancel');
      assert.equal(await $('.ow-label strong').textContent(),name);
      await shot('long-pin');
      await hit('.ob-stop');
      await stateCheck(p,'#overviewBody');
      assert.equal(await p.evaluate(()=>fake.requests().length),0);
      await done();
      console.log('PASS layout, long names and escaping '+theme+' '+width+'x'+height+(hasTouch?' touch':''));
    }catch(e){console.error(errors.join('\n'));await p.screenshot({path:path.join(out,'failure.png')});throw e}
  }
}
async function cycles(browser){
  const {p,done}=await pageFor(browser,{globe:false,reduce:true,width:1050,height:690});
  const cdp=await p.context().newCDPSession(p);
  const report=async()=>{
    await p.waitForTimeout(380);
    for(let i=0;i<2;i++)await cdp.send('HeapProfiler.collectGarbage');
    const heap=await cdp.send('Runtime.getHeapUsage');
    const dom=await cdp.send('Memory.getDOMCounters');
    const held=await p.evaluate(()=>window.detached.filter(o=>o.deref()).length);
    return {heapMiB:+(heap.usedSize/1048576).toFixed(2),nodes:dom.nodes,listeners:dom.jsEventListeners,held};
  };
  async function repeat(count){
    const stats=await p.evaluate(async count=>{
      window.detached=window.detached||[];
      const $=q=>document.querySelector(q);
      for(let i=0;i<count;i++){
        $('#ownedStarMap').click();
        $('.ob-explore').click();
        fake.rates(6000+i,2400);
        const q=$('.obl-query');q.value='日本 02';
        q.dispatchEvent(new Event('input',{bubbles:true}));
        await new Promise(requestAnimationFrame);
        $('.obl-node').click();$('.ow-open').click();
        const refs=['#observerDialog','.wm-frame','.ow-sheet[open]','.ow-bar','.st-light','.obl-query'].map($);
        if(refs.some(e=>!e))throw Error('missing owned DOM');
        window.detached.push(...refs.map(e=>new WeakRef(e)));
        if(i%2){$('.ow-cancel').click();$('.ob-stop').click()}
        else{fake.hide(true);fake.hide(false)}
        await new Promise(requestAnimationFrame);
        if($('#observerDialog,.ow-bar,.wm-view,.ow-sheet,.st-light')||$('#top')!==savedTop||
          $('#earth')!==savedEarth||document.querySelectorAll('#earth').length!==1)
          throw Error('monitor retained visible UI at '+i);
      }
      return [fake.requests().length,fake.queue.filter(m=>m.type==='observer'||m.type==='client'&&m.action==='stop').length];
    },count);
    assert.deepEqual(stats,[0,0]);
    return report();
  }
  const warm=await repeat(4),later=await repeat(16);
  console.log('synthetic cycles',JSON.stringify({warm,later}));
  assert(later.held<7,'detached monitor panels are retained');
  assert(later.nodes-warm.nodes<350&&later.listeners-warm.listeners<80,'DOM or handler accumulation');
  await stateCheck(p,'#overviewBody');
  await done();
  console.log('PASS repeated show, confirm, close and hide, renderer reuse and resource cleanup');
}
async function timeout(browser){
  const {p,done}=await pageFor(browser,{globe:false,reduce:true,clock:true});
  const $=q=>p.locator(q),hit=q=>$(q).click();
  await hit(entry);await hit('.st-into');
  await $('.obl-query').fill('日本 02');await hit(jp);await hit('.ow-open');await hit('.ow-apply');
  await hit('.ob-stop');await hit(entry);
  const refreshes=()=>p.evaluate(()=>fake.queue.filter(m=>m.type==='refresh').length);
  const before=await refreshes();
  await p.clock.fastForward(61000);
  assert.equal(await refreshes(),before+1);
  assert.equal(await $('.ob-refresh').getAttribute('aria-busy'),'true');
  assert.equal(await p.evaluate(()=>fake.requests().length),1);
  await p.evaluate(()=>{
    fake.end('');
    fake.send({type:'busy',action:'refresh',active:false,epoch:101});
  });
  await hit('.st-into');await $('.obl-query').fill('日本 02');await hit(jp);
  assert(await $('.ow-open').isDisabled(),'no retry until a new verification snapshot');
  await p.evaluate(()=>fake.snap());
  assert(await $('.ow-open').isEnabled());
  assert.equal(await p.evaluate(()=>fake.requests().length),1);
  await hit('.ob-stop');
  await done();
  console.log('PASS reentry before deadline, timeout does a single read and never repeats the switch');
}
(async()=>{
  const b=await chromium.launch({headless:true,executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe'});
  try{
    await timeout(b);
    if(process.argv.includes('--timeout'))return;
    await cycles(b);await layout(b);await isolation(b);
    await flow(b,true);await flow(b,false);
  }finally{await b.close()}
})().catch(e=>{console.error(e.stack||e);process.exitCode=1});
