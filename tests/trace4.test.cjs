'use strict';
// Only an offline browser, a synthetic journal and an in-page clipboard stub.
// No host bridge, system clipboard, profile, engine or network is used.
const fs=require('node:fs');
const path=require('node:path');
const assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'),out=path.join(root,'build','close4');
fs.mkdirSync(out,{recursive:true});
const read=file=>fs.readFileSync(path.join(root,'web',file),'utf8');
const html=read('index.html');
// Inlining CSS must not activate stylesheets disabled with media="not all".
const css=Array.from(html.matchAll(/<link\b(?![^>]*\bmedia\s*=\s*["']\s*not\s+all\s*["'])[^>]*\bhref="([\w.-]+\.css)(?:\?[^"]*)?"/gi),m=>m[1])
  .filter(f=>f!=='trace4.css').concat('trace4.css').map(read).join('\n');
const title=html.slice(html.indexOf('<dialog id="drawer"')).match(/<div class="drawer-title">[\s\S]*?<button id="dismiss"[\s\S]*?<\/button>\s*<\/div>/)[0]
  .replace('切换节点','监控记录');
const section=html.match(/<section id="logPage"[\s\S]*?<\/section>/)[0];
const icons=html.match(/<svg[^>]+class="symbols"[\s\S]*?<\/svg>/)[0];

function setup() {
  const q=window.qa={sent:[],clips:[]};
  const native=document.getElementById('logPage');
  const drawer=q.drawer=document.getElementById('drawer');
  q.events=document.getElementById('events');
  for (let i=0;i<80;i++) {
    const row=document.createElement('div'),time=document.createElement('time'),label=document.createElement('span');
    time.textContent='12:00:00';label.textContent='本次运行动态 '+(i+1);row.className='event';
    row.append(time,label);q.events.append(row);
  }
  Object.defineProperty(navigator,'clipboard',{configurable:true,value:{
    writeText:async text=>{
      if (q.denied) throw Error('No clipboard in fixture');
      if (q.delay) return new Promise((resolve,reject)=>{q.finish=resolve;q.fail=reject});
      q.clips.push(text);
    }
  }});
  const client=q.client={state:{engine:'native',running:true,epoch:8,parallel:false,testing:false},post:m=>q.sent.push(m),
    send(action,payload) {
      if (q.raise) throw Error('raw-error.fixture.invalid');
      if (q.refuse) return false;
      return OrbitClient.prototype.send.call(this,action,payload);
    }
  };
  q.api=window.OrbitTrace.attach(client);
  if(q.api!==window.OrbitTrace.attach(client))throw Error('non-idempotent attach');
  q.update=patch=>{Object.assign(client.state,patch);q.api.sync(true)};
  q.open=()=>{native.hidden=false;drawer.showModal();q.api.sync(true)};
  q.hide=()=>{q.api.sync(false);drawer.close();native.hidden=true};
  const anchor=new Date('2026-12-27T12:07:45+08:00').getTime();
  const data=[
    ['dns','tcp','vless','DomainSuffix',144,4],
    ['open','tcp','ss','Domain',68,11],
    ['reject','udp','','',0,2],
    ['tls','tcp','https','Match',832,1],
    ['unsupported','udp','trojan','Network',12,5],
    ['timeout','tcp','vmess','GeoSite',5120,1],
    ['open','tcp','direct','Direct',51,1],
    ['unreachable','udp','socks5','DstPort',381,2],
    ['failed','tcp','http','Global',0,3],
    ['open','udp','hysteria2','ProcessNameWildcard',19,6],
    ['open','tcp','anytls','IPCIDR',27,2]
  ];
  q.rows=data.map(([kind,network,protocol,rule,duration,count],i)=>({
    time:anchor-i*5870,kind,network,protocol,rule,duration,count,
    destination:'host.fixture.invalid',app:'NeverRender.exe',node:'private-node',secret:'NeverKeep'
  }));
  q.message=(patch={})=>({type:'traceRows',epoch:client.state.epoch,requestId:q.sent.at(-1).requestId,
    rows:q.rows,error:'',...patch});
  q.deliver=patch=>q.api.receive(q.message(patch));
  q.open();
}

async function scenario(browser,width,height,theme) {
  const page=await browser.newPage({offline:true,locale:'zh-CN',timezoneId:'Asia/Shanghai',viewport:{width,height},
    reducedMotion:width===922?'reduce':'no-preference'});
  page.setDefaultTimeout(3800);
  const errors=[];
  page.on('pageerror',err=>errors.push(err.message));
  await page.route('**/*',r=>{errors.push('unexpected outside request');return r.abort()});
  const $=s=>page.locator(s), click=s=>$(s).click(), key=k=>page.keyboard.press(k);
  const sent=()=>page.evaluate(()=>qa.sent.length);
  const deliver=patch=>page.evaluate(patch=>qa.deliver(patch),patch);
  const label=s=>$(s).innerText();
  const shots=async name=>{
    const issues=await page.evaluate(()=>{
      const list=[];
      const shell=document.getElementById('drawer'),visible=shell.getBoundingClientRect();
      if(shell.clientHeight+2<shell.scrollHeight||shell.scrollWidth>shell.clientWidth+2)list.push(['drawer scroll',shell.clientHeight,shell.scrollHeight]);
      for(const item of document.querySelectorAll('.tr4-tabs,.tr4-tab,.tr4-stats,.tr4-stat,.tr4-stat strong,.tr4-number,.tr4-tools,.tr4-note,.tr4-bar,.tr4-record,.tr4-result,.tr4-meta,.tr4-info,.tr4-help,.tr4-copy,.tr4-duration')){
        const r=item.getBoundingClientRect();
        if(!r.width||!r.height)continue;
        if(r.left<visible.left-1||r.right>visible.right+1||item.scrollWidth>item.clientWidth+1||
           item.scrollHeight>item.clientHeight+2)list.push([item.className,item.clientWidth,item.scrollWidth,item.clientHeight,item.scrollHeight]);
      }
      const content=document.getElementById('logPage').outerHTML;
      if(/fixture\.invalid|NeverRender|NeverKeep|private-node|<script|javascript:/i.test(content))list.push('foreign data in markup');
      return list;
    });
    await $('#drawer').screenshot({path:path.join(out,'trace-'+theme+'-'+width+'-'+name+'.png'),animations:'disabled'});
    assert.deepEqual(issues,[],theme+' '+name+' '+JSON.stringify(issues.slice(0,5)));
  };
  try{
    await page.setContent('<!doctype html><html lang="zh-CN" data-theme="'+theme+'" data-motion="full"><meta charset="utf-8"><style>'+css+
      '</style><body data-theme="'+theme+'">'+icons+
      '<div id="shell"><dialog id="drawer" aria-labelledby="drawerTitle">'+title+section+'</dialog></div></body></html>');
    for(const name of ['client.js','trace4.js']) await page.addScriptTag({content:read(name)});
    await page.evaluate(setup);
    assert.equal(await sent(),0);
    assert.equal(await $('#events .event').count(),80);
    assert(await $('#events').isVisible());
    assert(await page.evaluate(()=>qa.events===document.getElementById('events')));
    await shots('live');
    await $('#traceLiveTab').focus();
    await key('ArrowRight');assert(await $('#traceJournalTab').evaluate(el=>el===document.activeElement));
    assert.equal(await sent(),0,'moving keyboard focus never reads');
    await key('Enter');
    assert.deepEqual(await page.evaluate(()=>qa.sent),[{type:'client',action:'trace',epoch:8,requestId:1}]);
    assert(!await $('#events').isVisible());
    await deliver({requestId:42});
    assert.equal(await $('.tr4-record').count(),0);
    await deliver({});
    assert.equal(await $('.tr4-record').count(),11);
    assert.equal(await label('.tr4-stat.tr4-open strong'),'20');
    assert.equal(await label('.tr4-stat.tr4-reject strong'),'2');
    assert.equal(await label('.tr4-stat.tr4-fault strong'),'16');
    await shots('board');
    const first='.tr4-row:first-child .tr4-record';
    await click(first);
    assert.match(await label('.tr4-help'),/DNS/);
    await shots('advice');
    await click('.tr4-copy');assert.equal(await page.evaluate(()=>qa.clips.length),1);
    assert.equal(await page.evaluate(()=>qa.clips[0]),'星轨 · 转发记录 ｜ 2026-12-27 12:07:45 ｜ DNS 解析失败 ｜ TCP ｜ 出口 VLESS ｜ 规则 DomainSuffix ｜ 合并 4 次 ｜ 末次耗时 144 ms');
    assert(await $('.tr4-copy').evaluate(b=>b===document.activeElement));await key('Escape');
    assert(await $('#drawer').isVisible());assert.equal(await $('.tr4-detail').count(),0);
    await click('.tr4-stat.tr4-fault');assert.equal(await $('.tr4-record').count(),6);
    await $('select[aria-label="按传输协议筛选"]').selectOption('udp');
    assert.equal(await $('.tr4-record').count(),2);
    await $('select[aria-label="按出口协议筛选"]').selectOption('trojan');
    assert.equal(await $('.tr4-record').count(),1);
    await click(first);assert.match(await label('.tr4-help'),/UDP/);
    await click('.tr4-reset');assert.equal(await $('.tr4-record').count(),11);
    assert.equal(await sent(),1,'all filters and local advice work offline');
    await click('#traceRefresh');
    await page.evaluate(()=>qa.deliver({rows:Array.from({length:153},(_,i)=>({...qa.rows[0],
      count:9999,duration:3600000,rule:'ProcessNameWildcard',protocol:'ss',time:qa.rows[0].time-i*1100}))}));
    assert.equal(await $('.tr4-record').count(),128);
    assert.equal(await label('.tr4-stat.tr4-fault strong'),'1,279,872');
    await shots('limit');
    await $(first).focus();await key('End');
    assert(await $('.tr4-row:last-child .tr4-record').evaluate(row=>row===document.activeElement));
    await key('Home');await key('ArrowDown');await key('ArrowRight');
    assert.equal(await $('.tr4-expanded').count(),1);
    await key('ArrowLeft');assert.equal(await $('.tr4-expanded').count(),0);
    if (width===1272) await cases({page,$,click,key,shots,sent,deliver,label,first});
    await click('#traceLiveTab');
    assert.equal(await $('.tr4-record').count(),0);
    assert(await $('#events').isVisible());assert.equal(await $('#events .event').count(),80);
    assert.deepEqual(errors,[]);
    console.log('PASS private forwarding journal',theme,width,height);
  } finally {await page.close()}
}

async function cases({page,$,click,key,shots,sent,deliver,label,first}) {
  const read='#traceRefresh',tab='#traceJournalTab',records='.tr4-record';
  const blank=async()=>{
    assert.equal(await $(records).count(),0);
    assert.equal(await $('.tr4-detail').count(),0);
    assert.equal(await $('.tr4-fallback').count(),0);
    assert.equal(await label('.tr4-stat.tr4-open strong'),'—');
  };
  // No automatic refresh when the state, page focus or active filters change.
  const start=await sent();
  await page.evaluate(()=>{for(let i=0;i<100;i++)qa.update({busy:!!(i%2)})});
  assert.equal(await sent(),start);
  await key('F5');
  const old=await page.evaluate(()=>qa.message());
  assert.equal(await sent(),start+1);
  await blank();
  await click(read);
  assert.equal(await sent(),start+2);
  assert.equal(await page.evaluate(m=>qa.api.receive(m),old),true);
  assert.equal(await page.evaluate(()=>qa.api.receive({type:'connectionRows'})),false);
  await deliver({epoch:0});await deliver({requestId:'4'});await blank();
  await deliver({rows:[]});assert.match(await label('.tr4-empty'),/暂无转发/);
  await deliver({});assert.equal(await $(records).count(),0,'duplicate reply ignored');
  await click(read);await deliver({error:'raw-error.fixture.invalid'});
  assert.match(await label('.tr4-empty'),/无法读取/);await shots('error');
  for(const flag of ['raise','refuse']){
    await page.evaluate(flag=>{qa[flag]=true},flag);
    await click(read);
    assert.match(await label('.tr4-empty'),/无法读取/);
    await page.evaluate(flag=>{qa[flag]=false},flag);
  }
  // The raw object, malformed numerics and remote-controlled labels never
  // reach visible strings, accessible titles or the clipboard projection.
  await click(read);
  await page.evaluate(()=>{
    const row=qa.rows[0];
    qa.deliver({rows:[null,{},'invalid',...[
      {kind:'__proto__'},{network:'tcp:8080'},{kind:'toString'},{time:Infinity},
      {time:'200'},{duration:1.8},{duration:3600001},{count:10000},{count:0},
      {protocol:'host.fixture.invalid',rule:'<script src="javascript:alert(1)">'}
    ].map(p=>({...row,...p}))]});
  });
  assert.equal(await $(records).count(),1);
  await click(first);await click('.tr4-copy');
  const text=await page.evaluate(()=>qa.clips.at(-1));
  assert.doesNotMatch(text,/fixture|script|Never|private-node|secret|出口|规则/);
  await shots('allowlist');
  await click(read);await deliver({});
  await click(first);
  await page.evaluate(()=>qa.denied=true);
  await click('.tr4-copy');
  assert(await $('.tr4-fallback').isVisible());
  assert.equal(await $('.tr4-fallback').inputValue(),await page.evaluate(()=>qa.clips[0]));
  assert(await $('.tr4-fallback').evaluate(t=>t.readOnly&&t.selectionStart===0&&t.selectionEnd===t.value.length));
  await shots('clipboard');
  await page.evaluate(()=>qa.denied=false);await click('.tr4-copy');
  assert.equal(await $('.tr4-fallback').count(),0);
  assert.equal(await $('.tr4-manual').count(),0);

  // A clipboard failure that arrives after leaving the view cannot reopen it.
  await page.evaluate(()=>qa.delay=true);await click('.tr4-copy');
  await click('#traceLiveTab');
  await page.evaluate(()=>{qa.delay=false;qa.fail(Error('old request'))});
  await blank();assert(await $('#events').isVisible());
  const before=await sent();
  await page.evaluate(()=>{qa.api.sync(false);qa.api.sync(true)});
  assert.equal(await sent(),before);
  await click(tab);
  const pending=await page.evaluate(()=>qa.message());
  await page.evaluate(()=>qa.update({epoch:9}));
  await page.evaluate(m=>qa.api.receive(m),pending);
  assert(await $('#events').isVisible());await blank();
  await click(tab);await deliver({});assert.equal(await $(records).count(),11);
  await page.evaluate(()=>{
    Object.defineProperty(document,'hidden',{configurable:true,value:true});
    document.dispatchEvent(new Event('visibilitychange'));
  });
  await blank();assert(!await $(tab).isVisible());
  await page.evaluate(()=>{
    delete document.hidden;
    document.dispatchEvent(new Event('visibilitychange'));
  });
  assert(await $(tab).isVisible());assert(await $('#events').isVisible());
  await click(tab);const stale=await page.evaluate(()=>qa.message());
  await page.evaluate(()=>qa.hide());await page.evaluate(m=>qa.api.receive(m),stale);
  await page.evaluate(()=>qa.open());await blank();
  const count=await sent();
  for(const patch of [{engine:'legacy'},{running:false},{parallel:true},{testing:true},{epoch:0},{epoch:'9'}]) {
    await page.evaluate(patch=>qa.update(patch),patch);
    assert(!await $(tab).isVisible(),JSON.stringify(patch));
    assert(await $('#events').isVisible());
    await page.evaluate(()=>document.getElementById('traceJournalTab').click());
    await page.evaluate(()=>qa.update({engine:'native',running:true,epoch:9,parallel:false,testing:false}));
  }
  assert.equal(await sent(),count,'unavailable sessions never read');
  await click(tab);await deliver({});
  assert(await page.evaluate(()=>qa.sent.every((m,i)=>m.type==='client'&&m.action==='trace'&&[8,9].includes(m.epoch)&&
    Object.keys(m).length===4&&m.requestId>0&&(i===0||m.requestId>qa.sent[i-1].requestId))));
  console.log('PASS no automatic reads, stale callbacks, allowlists, clipboard fallback, epoch and visibility resets');
}

(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:process.env.ORBIT_CHROME||'C:/Program Files/Google/Chrome/Application/chrome.exe',
    args:['--disable-background-networking','--disable-sync','--disable-component-update']});
  try {
    for(const [w,h,t] of [[922,560,'glacier'],[1272,836,'midnight'],[980,620,'aurora'],[1440,900,'space'],[1920,1080,'tactical']])
      await scenario(browser,w,h,t);
  } finally {await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
