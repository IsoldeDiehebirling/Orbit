'use strict';
// No WebView host, network or real proxy. Exercise the actual shell styling, globe and dialog.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'),out=path.join(root,'build','observerui340');
fs.mkdirSync(out,{recursive:true});
const scripts=['motion','geo','cities','regions','places','render','duet','earth','traffic','constellation','chronicle','pulse','studio','observelist','watchmap','observer'];
let html=fs.readFileSync(path.join(root,'web','index.html'),'utf8').replace(/<script\b[^>]*>[\s\S]*?<\/script>/gi,'').split('</body>')[0];
html=html.replace(/<link rel="stylesheet" href="([a-z][a-z0-9_-]*\.css)[^"]*">/g,
  (tag,file)=>fs.existsSync(path.join(root,'web',file))?tag:'');
if(!html.includes('observer.css'))html=html.replace('</head>','<link rel="stylesheet" href="observer.css"></head>');
html+=scripts.map(n=>'<script src="'+n+'.js"></script>').join('')+'</body></html>';
const issues=[];
async function setup(browser,{theme='midnight',width=1440,height=920,motion='system',fallback=false,os=false}={}){
  const page=await browser.newPage({viewport:{width,height},locale:'zh-CN',reducedMotion:os?'reduce':'no-preference'});
  page.setDefaultTimeout(9000);
  page.on('pageerror',err=>issues.push(err.message));
  page.on('console',msg=>{if(msg.type()==='error')issues.push(msg.text())});
  await page.route('**/*',r=>{
    const url=new URL(r.request().url()),name=url.pathname;
    if(url.origin!=='https://orbit.local'||!/^\/(?:earth\/[a-z][a-z0-9_-]*\.jpg|[a-z][a-z0-9_-]*\.(?:css|js)|index\.html)$/.test(name)){
      issues.push('Unexpected request');return r.abort();
    }
    if(name==='/index.html')return r.fulfill({contentType:'text/html',body:html});
    return r.fulfill({path:path.join(root,name.startsWith('/earth/')?'assets':'web',name)});
  });
  await page.goto('https://orbit.local/index.html');
  await page.evaluate(({theme,motion,fallback})=>{
    if(fallback){
      const get=HTMLCanvasElement.prototype.getContext;
      HTMLCanvasElement.prototype.getContext=function(t,...rest){return t==='webgl2'?null:get.call(this,t,...rest)};
    }
    OrbitMotion.configure(motion);
    document.documentElement.dataset.theme=document.body.dataset.theme=theme;
    const $=id=>document.getElementById(id);
    const earth=new OrbitEarth($('earth'),{onFallback(){},onHover(){}});
    earth.theme=theme;
    const origin={lat:31.2304,lon:121.47,name:'上海',example:true};
    earth.setRoute(origin,{name:'日本',lat:36.2,lon:138.25,estimated:true},true);
    const qa=window.qa={posts:[],restored:0,allow:true,earth};
    qa.ob=new OrbitObserver({
      post:m=>qa.posts.push(m),notify:m=>qa.notification=m,allowed:()=>qa.allow,
      origin:()=>origin,earth,restore:()=>{qa.restored++}
    });
    $('overview').onclick=()=>qa.ob.open();
    qa.data=()=>{
      const groups=[['HK','香港',8,7,33],['JP','日本',6,4,62],['US','美国',12,9,127],['SG','新加坡',6,3,97],['TW','台湾',4,4,54]];
      const Regions=groups.map(([Code,name,n,m,ms])=>({Code,Nodes:Array.from({length:n},(_,i)=>({
        Name:name+' '+String(i+1).padStart(2,'0'),Selected:Code==='US'&&i===2,
        Delay:i<m?ms+i*3:-1,At:'/Date('+Date.now()+')/'
      }))}));
      return {Node:'美国 03',Mode:'global',MixedPort:7897,Tun:false,Version:'v1.19.26',Regions,ActiveDelay:133};
    };
    qa.state=(data=qa.data(),requestId=qa.ob.requestId)=>
      qa.ob.receive({type:'observerState',requestId,active:true,error:'',data});
    qa.rate=(down,up,requestId=qa.ob.requestId)=>qa.ob.receive({type:'observerTraffic',requestId,down,up});
    qa.demo=()=>{
      qa.state();
      const now=performance.now();
      try{
        for(let i=0;i<=60;i++){
          performance.now=()=>now-(60-i)*500;
          const peak=(mu,s)=>Math.exp(-((i-mu)**2)/(2*s*s));
          const down=1.06+.44*Math.sin(i*.6)+.32*Math.sin(4*i)+4*peak(13,3)+7*peak(32,4)+3*peak(48,4)+2*peak(59,3);
          const up=.22+.18*Math.pow(Math.cos(i*.8),2)+peak(8,2)+1.4*peak(38,3)+.4*peak(59,6);
          qa.rate(Math.round(down*1048576),Math.round(up*1048576));
        }
      }finally{delete performance.now}
    };
  },{theme,motion,fallback});
  await page.waitForSelector('#earth[data-ready]');
  const ask=()=>page.locator('#overview').click();
  const allow=()=>page.locator('.ob-actions .primary').click();
  const start=async()=>{await ask();await allow()};
  const shot=async name=>{
    await page.mouse.move(2,2);
    await page.waitForTimeout(280);
    await page.screenshot({path:path.join(out,name+'.png'),animations:'disabled'});
  };
  return {page,ask,allow,start,shot,posts:()=>page.evaluate(()=>qa.posts)};
}

async function lifecycle(browser){
  const {page,ask,allow,start,shot,posts}=await setup(browser);
  const dialog=page.locator('#observerDialog');
  await page.evaluate(()=>qa.allow=false);
  await ask();assert.equal(await dialog.count(),0);
  await page.evaluate(()=>qa.allow=true);
  await ask();assert.equal(await dialog.count(),1);
  assert.equal(await page.evaluate(()=>qa.ob.open()),false);
  assert.equal(await page.evaluate(()=>qa.ob.receive({type:'traffic'})),false);
  await page.evaluate(()=>{qa.state(qa.data(),1);qa.rate(90,50,1)});
  assert.equal(await dialog.getAttribute('data-stage'),'ask');
  assert.match(await dialog.innerText(),/认证字段/);
  assert.deepEqual(await posts(),[]);
  await shot('consent');
  await page.keyboard.press('Escape');
  assert.equal(await dialog.count(),0);
  assert.deepEqual(await posts(),[]);
  await start();
  const first={type:'observer',action:'start',requestId:1,confirmed:true};
  assert.deepEqual(await posts(),[first]);
  assert.ok(await page.locator('.ob-actions .primary').isDisabled());
  await page.locator('.ob-actions .secondary').click();
  assert.deepEqual((await posts()).at(-1),{type:'observer',action:'stop',requestId:1});
  await page.evaluate(()=>{qa.state(qa.data(),1);qa.ob.close()});
  assert.equal(await dialog.count(),0);
  await start();
  await page.evaluate(()=>qa.state(qa.data(),1));
  assert.equal(await dialog.getAttribute('data-stage'),'ask');
  await page.evaluate(()=>qa.demo());
  assert.equal(await dialog.getAttribute('data-stage'),'live');
  assert.equal(await page.locator('.ob-summary h3').textContent(),'美国 03');
  assert.equal(await page.locator('.ob-row').count(),5);
  assert.equal(await page.locator('.ob-sky #earth').count(),1);
  assert.equal(await page.locator('.ob-sky .end-mark span').textContent(),'美国');
  assert.equal(await page.locator('.ob-sky').evaluate(e=>e.inert),true);
  assert.match(await page.locator('.ob-route').innerText(),/地区示意/);
  await shot('dashboard');
  const field=page.locator('.ob-field');
  await field.focus();
  await page.keyboard.press('ArrowLeft');
  assert.match(await page.locator('.ob-period').textContent(),/采样于/);
  await page.keyboard.press('End');
  assert.match(await page.locator('.ob-period').textContent(),/最近/);
  const value=await page.locator('.ob-rates').textContent();
  await page.evaluate(()=>{qa.rate(10,10,1);qa.rate(-1,25);qa.rate('1234',12);qa.rate(1,NaN)});
  assert.equal(await page.locator('.ob-rates').textContent(),value);
  await page.locator('.ob-refresh').click();
  assert.deepEqual((await posts()).at(-1),{type:'observer',action:'refresh',requestId:2});
  await page.evaluate(()=>qa.ob.refresh());
  assert.equal((await posts()).filter(m=>m.action==='refresh').length,1);
  await page.evaluate(()=>qa.state({...qa.data(),Node:'DIRECT',Regions:[]}));
  assert.match(await dialog.innerText(),/直接连接/);
  assert.match(await dialog.innerText(),/未发现可识别/);
  assert.equal(await page.evaluate(()=>qa.earth.end),null);
  await page.evaluate(()=>qa.state({...qa.data(),Mode:'rule',RuleSummary:'Proxies → 香港 01 · OpenAI → 美国 03'}));
  assert.match(await dialog.innerText(),/按目标分流/);
  assert.equal(await page.evaluate(()=>qa.earth.end),null);
  await shot('rule');
  for(const name of ['高级 美国 03','🇺🇸 US03','美國節點','US-02']){
    await page.evaluate(Node=>qa.state({...qa.data(),Node,Regions:[]}),name);
    assert.equal(await page.evaluate(()=>qa.earth.end?.name),'美国');
    assert.match(await page.locator('.ob-route').textContent(),/按名称推测/);
  }
  for(const name of ['美国 日本','🇯🇵 US 03','unknown','REJECT','BUSINESS','TW|US','线路 02']){
    await page.evaluate(Node=>qa.state({...qa.data(),Node,Regions:[]}),name);
    assert.equal(await page.evaluate(()=>qa.earth.end),null);
  }
  await page.evaluate(()=>qa.state({...qa.data(),Node:'REJECT'}));
  assert.match(await dialog.innerText(),/拒绝连接/);
  await page.evaluate(()=>{
    const data=qa.data();
    data.Regions[0].Nodes.push({...data.Regions[2].Nodes[2]});
    qa.state(data);
  });
  assert.equal(await page.evaluate(()=>qa.earth.end),null);
  await page.evaluate(()=>qa.ob.receive({type:'observerState',requestId:2,active:false,error:'读取中止（测试）',data:null}));
  assert.equal(await dialog.getAttribute('data-stage'),'ask');
  assert.match(await dialog.innerText(),/读取中止/);
  assert.equal(await page.locator('.ob-bottom').count(),0);
  assert.equal(await page.locator('#sky #earth').count(),1);
  assert.equal(await page.evaluate(()=>qa.earth.end.name),'日本');
  await page.evaluate(()=>qa.state(qa.data(),2));
  assert.equal(await dialog.getAttribute('data-stage'),'ask');
  await allow();
  assert.deepEqual((await posts()).at(-1),{...first,requestId:3});
  await page.evaluate(()=>{qa.state();qa.allow=false;qa.rate(1,2)});
  assert.equal(await dialog.count(),0);
  assert.deepEqual((await posts()).at(-1),{type:'observer',action:'stop',requestId:3});
  await page.evaluate(()=>{
    qa.allow=true;qa.earth.setPaused(true);qa.earth.manual=true;qa.view={...qa.earth.view};
    document.getElementById('overviewBody').hidden=true;
  });
  await start();
  await page.evaluate(()=>{qa.demo();Object.defineProperty(document,'hidden',{value:true,configurable:true});document.dispatchEvent(new Event('visibilitychange'))});
  assert.equal(await dialog.count(),0);
  assert.deepEqual((await posts()).at(-1),{type:'observer',action:'stop',requestId:4});
  await page.evaluate(()=>{delete document.hidden;document.dispatchEvent(new Event('visibilitychange'));qa.state(qa.data(),4)});
  assert.equal(await dialog.count(),0);
  assert.equal(await page.evaluate(()=>qa.earth.paused&&qa.earth.manual&&qa.earth.view.r===qa.view.r),true);
  assert.equal(await page.evaluate(()=>qa.earth.root.parentElement.id),'sky');
  await page.evaluate(()=>{document.getElementById('overviewBody').hidden=false;qa.earth.setPaused(false)});
  assert.equal(await page.evaluate(()=>qa.earth.manual&&qa.earth.view.r===qa.view.r),true);
  assert.equal(await page.evaluate(()=>qa.restored),3);
  assert.equal(await page.evaluate(()=>localStorage.length+sessionStorage.length),0);
  await page.close();
}

async function layout(browser,theme,i){
  const reduced=i===1||i===2;
  const {page,start,shot,posts}=await setup(browser,{theme,width:922,height:560,
    os:i===1,motion:i===2?'reduce':'system',fallback:i===4});
  await start();
  await page.evaluate(()=>qa.demo());
  if(reduced)assert.equal(await page.evaluate(()=>document.querySelector('#observerDialog').getAnimations({subtree:true}).length),0);
  await shot(theme+'-922');
  const check=()=>page.evaluate(()=>{
    const selectors=['#observerDialog','.ob-head','.ob-panel','.ob-stats','.ob-rates','.ob-foot','.ob-row','.ob-summary','.ob-rate','.ob-region'];
    return [...document.querySelectorAll(selectors.join(','))].filter(el=>el.scrollWidth>el.clientWidth+2||el.scrollHeight>el.clientHeight+2).map(el=>el.className||el.id);
  });
  assert.deepEqual(await check(),[]);
  if(i===0){
    await page.evaluate(()=>{
      const data=qa.data();
      data.Node='<img src=x onerror=alert()>'+'过长名称'.repeat(50);
      data.Regions=Object.keys(OrbitRegions).slice(0,128).map(Code=>({Code,Nodes:Array.from({length:16},(_,i)=>({Name:'示例 '+Code+' '+i,Delay:-1}))}));
      data.ActiveDelay=0;
      qa.state(data);
      qa.rate(Number.MAX_SAFE_INTEGER,Number.MAX_SAFE_INTEGER);
    });
    assert.equal(await page.locator('.ob-summary img').count(),0);
    assert.match(await page.locator('.ob-summary h3').textContent(),/^<img/);
    assert.equal(await page.locator('.ob-row').count(),128);
    assert.deepEqual(await check(),[]);
    const list=page.locator('.ob-list');
    assert.ok(await list.evaluate(e=>e.scrollHeight>e.clientHeight));
    await page.locator('.ob-stop').click();
    await start();
    await page.evaluate(()=>{
      const data=qa.data();
      data.Node='美国 03 · 洛杉矶 · 备用专线 · 仅用于监控界面长节点名称显示测试';
      data.Regions[2].Nodes[2].Name=data.Node;
      qa.demo();qa.state(data);
    });
    await shot('long');
    await page.locator('.ob-full summary').click();
    assert.ok(await page.locator('.ob-overlay').isVisible());
    assert.equal(await page.locator('.ob-detail b').textContent(),await page.locator('.ob-summary h3').textContent());
    await page.keyboard.press('Escape');
    assert.ok(!await page.locator('.ob-overlay').isVisible());
    assert.ok(await page.locator('#observerDialog').isVisible());
  }
  await page.locator('.ob-stop').click();
  assert.equal(await page.locator('#observerDialog').count(),0);
  assert.equal((await posts()).at(-1).action,'stop');
  await page.close();
}

async function idle(browser){
  const {page,start,allow,posts}=await setup(browser,{motion:'reduce',fallback:true});
  await page.clock.install();
  await start();
  await page.clock.fastForward(21000);
  assert.match(await page.locator('.ob-error').textContent(),/没有及时回复/);
  assert.deepEqual((await posts()).map(m=>m.action),['start','stop']);
  await page.clock.fastForward(90000);
  assert.equal((await posts()).length,2);
  await allow();
  await page.evaluate(()=>{qa.state();qa.rate(1,1024)});
  await page.clock.fastForward(5100);
  assert.match(await page.locator('.ob-placeholder').innerText(),/暂停/);
  await page.evaluate(()=>qa.rate(0,2048));
  assert.ok(await page.locator('.ob-placeholder').isHidden());
  await page.evaluate(()=>qa.state({Mode:'foo'}));
  assert.match(await page.locator('.ob-error').textContent(),/不完整/);
  assert.equal(await page.locator('.ob-sky').count(),0);
  await allow();
  await page.evaluate(()=>{qa.state();window.dispatchEvent(new Event('pagehide'))});
  assert.deepEqual((await posts()).map(m=>m.action),['start','stop','start','stop','start','stop']);
  assert.equal(await page.locator('#observerDialog').count(),0);
  await page.close();
}

(async()=>{
  const browser=await chromium.launch({executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',headless:true});
  try{
    await lifecycle(browser);
    await idle(browser);
    const themes=['midnight','aurora','space','glacier','tactical'];
    for(const [i,theme] of themes.entries())await layout(browser,theme,i);
    assert.deepEqual(issues,[]);
    console.log('Observer consent, session isolation, dashboard, cleanup, map restoration, responsive layouts and all 5 themes OK.');
  }finally{await browser.close()}
})().catch(err=>{console.error(err);process.exitCode=1});
