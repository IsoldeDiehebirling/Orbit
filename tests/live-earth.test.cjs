'use strict';
const {enterProfessional}=require('./scenario.cjs');
// Exercise the shipped UI and renderer, with only the WebView host replaced.
// No DNS, real profiles, background probes, clipboard, or production storage.
const {chromium}=require('../build/qa/node_modules/playwright-core');
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const root=path.resolve(__dirname,'..'),dest=path.join(root,'build','day432','live-earth');
fs.mkdirSync(dest,{recursive:true});
function bridge(theme){
  localStorage.setItem('orbit.prefs.v1',JSON.stringify({theme,animate:true,routes:true,motion:'system'}));
  const frames=[],messages=[];
  const send=data=>frames.forEach(f=>f({data:structuredClone(data)}));
  const selected='美国 03',nodes=[
    {name:selected,code:'US',delay:98,count:4,udp:1,up:250,down:3*1024*1024},
    {name:'日本 02',code:'JP',delay:0,count:1,up:2048,down:0},
    {name:'新加坡 01',code:'SG',delay:421,count:3,up:0,down:25000},
    {name:'香港 04',code:'HK',delay:-1,count:1,up:0,down:0}
  ];
  const state={sequence:0,epoch:1,running:true,status:'running',testing:false,busy:false,engine:'native',selected,
    profileId:'A',mode:'global',port:17897,route:[selected],choices:[],preferred:'',startedAt:Date.now()-8e4,
    tun:{phase:'off',admin:false,integrated:true},network:{dns:'system',port:0,ipv6:false,rules:''},applied:{dns:'system'},
    lease:'external',operation:'',pinsSupported:true,selectionIds:true,
    profiles:[{id:'A',revision:17,name:'示例线路',count:4,regions:4,remote:false,available:4,selected,
      updated:Date.now(),pins:[selected],autoCount:0,skipped:0,choices:[],routeInfo:{usable:true,total:2,expanded:2,geo:false,skipped:0,warnings:[]}}]};
  const update=changes=>{Object.assign(state,changes);state.sequence++;send({type:'clientState',state})};
  function snapshot(name=selected,mode='global'){
    const data={Mode:mode,Node:mode==='global'?name:'',GlobalSelection:name,Error:'',Version:'4.3',MixedPort:state.port,
      ActiveDelay:98,Tun:false,Regions:nodes.map(n=>({Code:n.code,Error:'',Nodes:[{Name:n.name,Selected:n.name===name,
        Delay:n.delay,At:'/Date('+Date.now()+')/',CanSelect:true}]}))};
    send({type:'snapshot',data,epoch:state.epoch,enabled:false,port:state.port,generation:1,route:{Kind:'Other',Port:0}});
    send({type:'probe',epoch:state.epoch,generation:1,probe:{Port:state.port,Status:'Up',Milliseconds:98,Detail:'离线示例'}});
  }
  function emit(routes=nodes,epoch=state.epoch){
    const sum=k=>routes.reduce((n,r)=>n+(r[k]||0),0);
    send({type:'traffic',epoch,down:sum('down'),up:sum('up'),
      liveMap:{active:sum('count'),leaves:routes.filter(r=>r.count).length,routes}});
  }
  function receive(m){
    messages.push(m);
    if(m.type==='ready')update();
    if(m.type==='client'&&m.action==='connections'){
      send({type:'connectionRows',epoch:state.epoch,requestId:m.requestId,error:'',
        rows:qa.connectionRows||nodes.map((r,i)=>({app:'demo'+i+'.exe',host:'demo'+i+'.example.org',rule:'Match',
          chain:'GLOBAL → '+r.name,network:'TCP',started:Date.now()-9000,down:42000,up:1230}))});
    }
  }
  window.chrome=window.chrome||{};
  chrome.webview={addEventListener:(event,f)=>frames.push(f),postMessage:m=>setTimeout(()=>receive(structuredClone(m)),0)};
  const qa=window.qa={update,snapshot,emit,nodes,messages,send};
  let api;
  Object.defineProperty(window,'OrbitLiveEarth',{get:()=>api,set:v=>{
    api={attach:(...args)=>qa.map=v.attach(...args)};
  }});
}
// Do not use the search text as an identifier. Keep opaque outlet keys
// off screen, out of storage, and out of the messages back to the host.
async function routeFilters(page){
  const search=page.locator('.cn-search input');
  const apps=()=>page.evaluate(()=>qa.map.client.connections.displayed.map(r=>r.app));
  const open=async(kind='key')=>{
    await page.locator('#overview').click();
    await enterProfessional(page);
    await page.evaluate(kind=>{
      const key='af'.repeat(16),other='8d'.repeat(16),direct='c7'.repeat(16);
      const legacy=kind==='legacy',isDirect=kind==='direct';
      const rows=[
        ['first.exe','ORBIT → 常用 → 美国 03',key],
        ['masked.exe','ORBIT → 已隐藏',key,'UDP'],
        ['prefix.exe','ORBIT → 美国 030',other],
        ['suffix.exe','ORBIT → 美国 03 备用',other],
        ['parent.exe','美国 03 → 香港 01',other],
        ['美国 03.exe','ORBIT → 香港 01',other],
        ['other.exe','ORBIT → 借道 → 美国 03',other],
        ['unknown.exe','ORBIT → 美国 03'],
        ['invalid.exe','ORBIT → 美国 03','invalid'],
        ['local.exe','DIRECT',direct],
        ['parent-direct.exe','DIRECT → 其他节点',other]
      ];
      qa.connectionRows=rows.map(([app,chain,routeKey,network='TCP'],i)=>({
        app,chain,network,rule:'Match',down:5000-i,up:13,started:Date.now()-10000,
        ...(routeKey===undefined?{}:{routeKey})
      }));
      const leaf={...qa.nodes[0],name:isDirect?'DIRECT':'美国 03'};
      if(!legacy)leaf.routeKey=kind==='invalid'?key.toUpperCase():isDirect?direct:key;
      qa.emit([leaf]);
      qa.map.show();
    },kind);
    await page.locator('#liveRoutes .le-row').click();
    await page.waitForFunction(()=>qa.map.client.connections.rows.length===qa.connectionRows.length);
  };
  await open();
  assert.deepEqual(await apps(),['first.exe','masked.exe']);
  assert.equal(await search.inputValue(),'美国 03');
  assert.equal(await page.locator('.cn-search.cn-exact').count(),1);
  await page.screenshot({path:path.join(dest,'midnight-outlet.png'),animations:'disabled'});
  assert.equal(await page.evaluate(()=>{
    const cn=qa.map.client.connections;
    const output=[cn.root.outerHTML,qa.map.hero.outerHTML,JSON.stringify(qa.messages),JSON.stringify(cn.rows),
      JSON.stringify(localStorage),JSON.stringify(sessionStorage)].join(' ');
    return ['af','8d','c7'].every(k=>!output.includes(k.repeat(16)));
  }),true,'private keys must remain in memory only');
  await page.locator('.cn-tools select').nth(1).selectOption('UDP');
  assert.deepEqual(await apps(),['masked.exe'],'other filters can narrow an exact outlet');
  await search.press('Escape');
  assert.equal(await search.inputValue(),'');
  assert.equal(await page.locator('.cn-search.cn-exact').count(),0);
  assert.equal(await page.locator('.cn-tools select').nth(1).inputValue(),'UDP');
  await page.locator('.cn-reset').click();
  assert.equal((await apps()).length,11);
  await open();
  await search.fill('03 美国');
  assert.equal(await page.locator('.cn-search.cn-exact').count(),0);
  assert.deepEqual(await apps(),['first.exe','prefix.exe','suffix.exe','parent.exe','美国 03.exe','other.exe','unknown.exe','invalid.exe'],
    'editing a route selection resumes ordinary multi-keyword search');
  await open('legacy');
  assert.deepEqual(await apps(),['unknown.exe'],'unkeyed data matches only a whole unkeyed leaf');
  await page.locator('.cn-erase').click();
  assert.equal((await apps()).length,11);
  await open('invalid');
  assert.deepEqual(await apps(),[],'a malformed route identifier cannot downgrade to a name search');
  await page.locator('.cn-reset').click();
  assert.equal((await apps()).length,11);
  await open('direct');
  assert.deepEqual(await apps(),['local.exe']);
  await page.locator('.cn-shield').click();
  assert.equal(await search.inputValue(),'');
  assert.equal((await apps()).length,11);
  assert.ok(!await page.locator('#connectionsPage').evaluate(el=>el.outerHTML.includes('美国 03')));
  await page.locator('.cn-shield').click();
  await open();
  await page.evaluate(()=>qa.update({epoch:2}));
  await page.waitForFunction(()=>qa.map.client.connections.rows.length===qa.connectionRows.length);
  assert.equal(await search.inputValue(),'');
  assert.equal((await apps()).length,11,'a new session starts without the old outlet filter');
  await page.evaluate(()=>{delete qa.connectionRows;qa.snapshot()});
}
async function run(browser,width,height,theme){
  const page=await browser.newPage({viewport:{width,height},deviceScaleFactor:1});
  const errors=[],external=[];
  page.setDefaultTimeout(5500);
  page.on('pageerror',e=>errors.push(e.stack));
  await page.route('**/*',r=>{
    const u=new URL(r.request().url());
    if(u.origin!=='https://orbit.local'||!/^\/(earth\/)?[a-z][a-z0-9_-]*\.(css|jpg|html|js)$/.test(u.pathname)){
      external.push(u.origin);return r.abort();
    }
    const file=path.join(root,u.pathname.startsWith('/earth/')?'assets':'web',u.pathname);
    if(!fs.existsSync(file)){errors.push('Missing '+u.pathname);return r.abort()}
    return r.fulfill({path:file});
  });
  const shot=name=>page.screenshot({path:path.join(dest,theme+'-'+name+'.png')});
  const by=s=>page.locator(s);
  const hidden=async()=>assert.deepEqual(await page.evaluate(()=>[qa.map.epoch,qa.map.groups.size,qa.map.rows.size,qa.map.expiry,
      qa.map.action.hidden,qa.map.panel.hidden,qa.map.hint.hidden]),[0,0,0,0,true,true,true]);
  try{
    await page.addInitScript(bridge,theme);
    await page.goto('https://orbit.local/index.html');await enterProfessional(page);
    await page.waitForFunction(()=>qa.map?.client.state?.running&&document.querySelector('#earth').dataset.ready);
    await page.evaluate(()=>{qa.snapshot();qa.emit()});
    await page.waitForSelector('#liveEarth');
    await page.waitForFunction(()=>!qa.map.p.flight&&!qa.map.p.queued);
    await page.evaluate(()=>qa.emit());
    assert.equal(await by('.le-link').count(),4);
    assert.equal(await by('.le-link[data-state=fail]').count(),1);
    assert.equal(await by('.le-link[data-state=slow]').count(),1);
    assert.equal(await by('.le-link[data-state=idle]').count(),1);
    assert.equal(await by('.le-link[data-state=busy] .le-down').evaluate(el=>getComputedStyle(el).animationDirection),'reverse');
    assert.equal(await by('.le-link[data-state=fail] .le-down').evaluate(el=>el.style.display),'none');
    assert.ok(await by('.le-link[data-state=busy] .le-curve').evaluate(el=>el.getAttribute('d').length>100));
    assert.ok(await page.evaluate(()=>qa.messages.every(m=>m.action!=='connections')));
    await shot('earth');
    await by('#liveEarth').click();
    await page.waitForSelector('#liveRoutes');
    assert.match(await by('#liveRoutes').innerText(),/已选 美国 03/);
    assert.match(await by('#liveRoutes').innerText(),/名称推断/);
    assert.match(await by('#liveRoutes').innerText(),/1 UDP/);
    assert.match(await by('#liveRoutes').innerText(),/探测失败/);
    assert.ok(await page.evaluate(()=>{
      const rect=s=>document.querySelector(s).getBoundingClientRect();
      const h=rect('#hero'),p=rect('#liveRoutes'),a=rect('#liveEarth'),list=rect('.le-list');
      return p.left>h.left&&p.right<=h.right&&p.top>=h.top&&p.bottom<=a.top+1&&a.bottom<=h.bottom&&list.height>=42;
    }),JSON.stringify(await page.evaluate(()=>['#hero','#liveRoutes','#liveEarth','.le-list'].map(s=>document.querySelector(s).getBoundingClientRect().toJSON()))));
    await shot('list');
    // The backend sends a new ranking on every sample. Reverse it with
    // exactly the same leaves, keeping the focused button and its identity.
    assert.deepEqual(await page.evaluate(legacyMove=>{
      const {list}=qa.map,original=[...list.children],active=original[1];
      if(legacyMove)Object.defineProperty(list,'moveBefore',{value:undefined,configurable:true});
      active.focus({preventScroll:true});
      const ranked=qa.nodes.slice().reverse().map((r,i)=>({...r,down:100000-i*10000,up:0}));
      qa.emit(ranked);
      const first=[...list.children].map(el=>original.indexOf(el));
      const kept=document.activeElement===active;
      qa.emit([qa.nodes[0],qa.nodes[2],{...qa.nodes[1],count:0},{...qa.nodes[3],count:0,down:23}]);
      const second=[...list.children].map(el=>original.indexOf(el));
      qa.emit();
      if(legacyMove)delete list.moveBefore;
      return [first,second,kept,document.activeElement===active];
    },theme==='tactical'),[[3,2,1,0],[0,2,1,3],true,true]);
    await page.keyboard.press('Escape');
    assert.ok(await by('#liveRoutes').isHidden());
    if(theme!=='midnight')return;
    const at=await page.evaluate(()=>{
      const hit=document.querySelector('.le-link[data-state=busy] .le-hit');
      const curve=hit.parentElement.querySelector('path'),s=qa.map.root.getBoundingClientRect();
      for(let i=9;i>=2;i--){
        const p=curve.getPointAtLength(curve.getTotalLength()*i/10),x=p.x+s.left,y=p.y+s.top;
        if(document.elementFromPoint(x,y)===hit)return {x,y};
      }
    });
    assert.ok(at,'Visible path hit zone');
    await page.mouse.move(at.x,at.y);
    await page.waitForSelector('#liveRouteHint');
    assert.match(await by('#liveRouteHint').innerText(),/3.0 MB\/s/);
    await shot('hover');
    await page.mouse.click(at.x,at.y);
    await page.waitForSelector('#connectionsPage:not([hidden])');
    await page.waitForFunction(()=>qa.map.client.connections.rows.length===4);
    assert.deepEqual(await page.evaluate(()=>qa.map.client.connections.filtered().map(r=>r.app)),['demo0.exe']);
    await hidden();
    await routeFilters(page);
    await by('#overview').click();
    await enterProfessional(page);
    await page.evaluate(()=>qa.emit());
    assert.equal(await by('.le-link').count(),4);
    await page.evaluate(()=>{
      qa.emit([{...qa.nodes[0],name:'美国 04'},qa.nodes[0],
        {name:'DIRECT',count:1,down:13,up:5,delay:-1},
        {name:'<img src=x onerror=alert()>',code:'ZZ',count:1,down:13,up:5,delay:-1}]);
    });
    assert.equal(await by('.le-link').count(),1);
    await page.evaluate(()=>qa.map.choose([...qa.map.groups.values()][0]));
    assert.equal(await by('#liveRoutes .le-row').count(),4);
    assert.match(await by('#liveRoutes').innerText(),/本地直连/);
    assert.match(await by('#liveRoutes').innerText(),/地区未知/);
    assert.equal(await by('#liveRoutes img').count(),0);
    await page.keyboard.press('Escape');
    await page.evaluate(()=>{
      qa.snapshot('美国 03','rule');
      qa.emit([{...qa.nodes[1],count:0}]);
    });
    assert.match(await by('#liveEarth').innerText(),/刚结束/);
    await by('#liveEarth').click();
    assert.match(await by('#liveRoutes').innerText(),/规则分流/);
    assert.equal(await by('.le-row').getAttribute('aria-disabled'),'true');
    await page.evaluate(()=>qa.emit([]));
    assert.equal(await by('.le-link').count(),0);
    assert.match(await by('#liveEarth').innerText(),/暂无连接/);
    await page.keyboard.press('Escape');
    assert.ok(await page.evaluate(()=>{
      qa.snapshot();qa.emit();
      const p=qa.map.p;
      p.stopFlight(true);p.zoom(1.25);
      const view=p.view,previous=p.end;
      p.setRoute(p.start,{name:'日本',lat:36.2,lon:138.25,estimated:true},true,true);
      qa.emit([qa.nodes[1]]);
      const stayed=p.view===view&&p.manual&&!p.flight;
      p.setRoute(p.start,previous,true,true);
      return stayed;
    }),'Manual camera retained');
    await page.evaluate(()=>{qa.map.p.quality='eco';qa.emit()});
    assert.equal(await by('.le-up.le-moving').first().evaluate(el=>getComputedStyle(el).animationName),'none');
    await page.evaluate(()=>{qa.map.p.quality='balanced';qa.emit()});
    await page.emulateMedia({reducedMotion:'reduce'});
    assert.equal(await by('.le-up.le-moving').first().evaluate(el=>getComputedStyle(el).animationName),'none');
    assert.ok(await page.evaluate(()=>{
      const first=qa.map.layer.firstChild;
      for(let i=0;i<120;i++)qa.map.sample({epoch:qa.map.epoch,liveMap:{active:9,leaves:4,routes:qa.nodes}});
      return first===qa.map.layer.firstChild&&qa.map.groups.size===4&&qa.map.rows.size===0;
    }));
    await page.evaluate(()=>{qa.send({type:'windowState',hidden:true});qa.emit()});
    await hidden();
    await page.evaluate(()=>{qa.send({type:'windowState',hidden:false});qa.emit();qa.update({epoch:3});qa.emit(qa.nodes,2)});
    await hidden();
    await page.evaluate(()=>{qa.emit();qa.map.client.connections.private=true;qa.emit()});
    await hidden();
    await page.evaluate(()=>{qa.map.client.connections.private=false;qa.update({engine:'other'});qa.emit()});
    await hidden();
    await page.evaluate(()=>{qa.update({engine:'native'});qa.emit();qa.map.p.editor=true;qa.map.sync()});
    await hidden();
    await page.evaluate(()=>{qa.map.p.editor=false;qa.emit();qa.map.p.setPaused(true)});
    await hidden();
  }finally{
    await page.close();
    assert.deepEqual(errors,[]);
    assert.deepEqual(external,[]);
  }
}
(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe'});
  try{
    for(const spec of [[1280,844,'midnight'],[768,440,'tactical'],[922,615,'glacier'],[1450,850,'aurora'],[1600,940,'space']]){
      await run(browser,...spec);
      console.log('PASS live earth',spec.join(' '));
    }
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
