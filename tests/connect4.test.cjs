'use strict';
// Synthetic snapshots only. No WebView bridge, engine, profile, remote URL or subscription.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {chromium} = require('../build/qa/node_modules/playwright-core');
const root = path.resolve(__dirname,'..'), out = path.join(root,'build','close4');
fs.mkdirSync(out,{recursive:true});
const read = file => fs.readFileSync(path.join(root,'web',file),'utf8');

function fixture() {
  const state = {engine:'native',status:'running',running:true,testing:false,busy:false,parallel:false,
    selected:'日本 04',mode:'rule',epoch:4,profileId:'fake-local',port:12345};
  const qa = window.qa = {state,requests:0,closes:[],intervals:[]};
  const every = window.setInterval;
  window.setInterval = (fn,ms,...rest) => {qa.intervals.push(ms);return every(fn,ms,...rest)};
  const root = document.getElementById('connectionsPage');
  const panel = qa.panel = new OrbitConnections(root,{
    request:() => ++qa.requests,
    close:payload => {qa.closes.push(payload);return 77}
  });
  qa.update = patch => panel.update(Object.assign(state,patch));
  qa.show = on => {root.hidden = !on;panel.setVisible(on)};
  const start = Date.now() - 195400;
  const apps = ['Browser.exe','Studio.exe','Studio.exe','Calendar.exe','Podcast.exe','Mail.exe','Local.exe','Notes.exe','Cloud.exe','Music.exe'];
  const protocols = ['vless','ss','ss','socks5','vmess','trojan','direct','http','https','hysteria2','anytls'];
  const nodes = ['日本 04','德国 03','德国 03','新加坡 01','香港 05','美国 03','直连','日本 01','日本 03','英国 02','澳洲 01'];
  const ticket = n => n.toString(16).padStart(32,'0');
  qa.rows = Array.from({length:11},(_,i)=>({
    app:'C:/private/' + apps[i%apps.length],host:'qa'+i+'.fixture.invalid',
    network:i===7?'UDP':'TCP',chain:nodes[i],
    rule:i%3 ? 'Match':'DomainSuffix',ruleLine:18,rulePayload:'never-store.fixture.invalid',
    down:i===4?278000000:58219023-4830269*i,up:27633+i,
    started:i===2?start-10169:start-i*10169
  }));
  qa.meta = qa.rows.map((_,i)=>({flow:148392135890+i,protocol:protocols[i]}));
  qa.grant = i => ticket(2500*qa.requests+i+1);
  qa.send = (map=qa.rows.map((_,i)=>i), adjust=()=>{}) => {
    const rows = map.map(i=>({...qa.rows[i]}));
    const manage = {samples:map.map(i=>({...qa.meta[i]})),tokens:map.map(i=>qa.grant(i)),all:ticket(700),count:map.length};
    adjust(rows,manage);
    panel.accept(rows,'',manage);
  };
  qa.advance = () => {
    qa.rows.forEach((r,i) => {
      const down = [1572864,512,24576,0,4096,0,373,0,23149,91237,0][i];
      const up = [65536,0,1024,0,311,0,0,0,199,48,0][i];
      r.down += 3*down;r.up += 3*up;
    });
    qa.send([9,2,8,7,3,4,1,0,6,5,10]);
  };
  qa.tick = i => panel.traffic((1+(i*7)%13)*1342177,(2+(i*3)%11)*390000,state.epoch);
  qa.update({});qa.show(true);qa.send();
}

async function pageFor(browser,width,height,theme) {
  const page = await browser.newPage({locale:'zh-CN',timezoneId:'Asia/Shanghai',offline:true,
    viewport:{width,height},reducedMotion:width===922?'reduce':'no-preference'});
  page.setDefaultTimeout(4000);
  const errors = [];
  page.on('pageerror',err=>errors.push(err.message));
  await page.route('**/*',r=>{errors.push('Outside request');return r.abort()});
  const now = new Date('2026-12-27T16:40:00+08:00');
  await page.clock.install({time:now});
  await page.clock.pauseAt(new Date(now.getTime()+500));
  const shell = read('index.html');
  // Inlining CSS must not activate stylesheets disabled with media="not all".
  const css = Array.from(shell.matchAll(/<link\b(?![^>]*\bmedia\s*=\s*["']\s*not\s+all\s*["'])[^>]*\bhref="([\w.-]+\.css)(?:\?[^"]*)?"/gi),m=>read(m[1])).join('\n');
  const icons = shell.match(/<svg[^>]+class="symbols"[\s\S]*?<\/svg>/)[0];
  const head = shell.match(/<header id="top"[\s\S]*?<\/header>/)[0].replace('class="active"','')
    .replace('id="connectionsNav"','id="connectionsNav" class="active"');
  const foot = shell.match(/<footer id="bottom"[\s\S]*?<\/footer>/)[0];
  await page.setContent('<!doctype html><html lang="zh-CN" data-theme="'+theme+'"><meta charset="utf-8"><style>'+css+
    '</style><body data-theme="'+theme+'">'+icons+'<div id="shell">'+head+
    '<div></div><section id="connectionsPage"></section>'+foot+'</div></body></html>');
  for (const js of ['motion.js','connections.js']) await page.addScriptTag({content:read(js)});
  await page.evaluate(fixture);
  const find = s=>page.locator('#connectionsPage '+s), click = s=>find(s).click(), text = s=>find(s).innerText();
  const key = k=>page.keyboard.press(k);
  const requests = ()=>page.evaluate(()=>qa.requests);
  const ticks = async (n,start=0) => {
    for (let i=1;i<=n;i++) {
      await page.clock.runFor(1000);
      await page.evaluate(index=>{qa.tick(index);if (qa.panel.timeout!==null) qa.advance()},start+i);
    }
  };
  const shot = async name=>{
    const issues = await page.evaluate(()=>{
      const issues = [];
      for (const el of document.querySelectorAll('.cn-head,.cn-head button,.cn-stat,.cn-value,.cn-totals,.cn-plot,.cn-plot-head,.cn-sub,.cn-detail[open],.cn-detail-foot,.cn-detail-foot button,td:nth-child(n+6) .cn-text,td .cn-protocol,.cn-note')) {
        const b = el.getBoundingClientRect();
        if (!b.width||!b.height)continue;
        if (b.left<0||b.right>innerWidth+1||el.scrollWidth>el.clientWidth+1||el.scrollHeight>el.clientHeight+2)
          issues.push([el.className,el.innerText,el.clientWidth,el.scrollWidth,el.clientHeight,el.scrollHeight]);
      }
      const html=qa.panel.root.outerHTML;
      if (qa.meta.some(({flow})=>html.includes(String(flow)))||html.includes('private/')||html.includes('fixture.invalid')||
          qa.rows.some((_,i)=>html.includes(qa.grant(i))))issues.push('identity or hidden metadata in HTML');
      return issues;
    });
    await page.screenshot({path:path.join(out,'diag-'+theme+'-'+width+'-'+name+'.png'),animations:'disabled'});
    assert.deepEqual(issues,[],width+' '+name+' '+JSON.stringify(issues));
  };
  const first='tbody tr:first-child', all='.cn-disconnect-all', picker='.cn-view button:last-child';
  try {
    assert.equal(await requests(),1);
    assert.equal(await find('.cn-state').allTextContents().then(a=>a.every(x=>x==='待采样')),true);
    assert.equal(await text('.cn-down strong'),'—');
    await ticks(width===1272?36:12);
    const n=await requests();
    assert.equal(n,width===1272?13:5);
    assert.deepEqual(await page.evaluate(()=>qa.intervals),[3000]);
    assert.equal(await text('.cn-apps strong'),'7');
    assert.equal(await text('.cn-apps .cn-sub'),'无流量 4 · 待采 0');
    assert.equal(await text(first+' .cn-col-app .cn-text'),'Podcast.exe');
    await click(picker);
    assert.equal(await requests(),n);
    assert.equal(await text(first+' .cn-col-app .cn-text'),'Browser.exe');
    assert.equal(await text(first+' .cn-col-down .cn-text'),'1.50 MB/s');
    assert.equal(await text(first+' .cn-col-up .cn-text'),'64.0 KB/s');
    assert.equal(await text(first+' .cn-col-network .cn-protocol'),'VLESS');
    assert.equal(await text(first+' .cn-state'),'传输中');
    assert.deepEqual(await page.evaluate(()=>qa.panel.displayed.filter(r=>r.app==='Studio.exe').map(r=>r.speed.down)),[24576,512]);
    assert.deepEqual(await page.evaluate(()=>qa.panel.displayed.filter(r=>r.app==='Studio.exe').map(r=>r.started)[0]),
      await page.evaluate(()=>qa.rows[1].started));
    await shot('board');
    await click('.cn-only');
    assert.equal(await find('tbody tr').count(),7);
    assert(await find(all).isDisabled(),'active filter must disable disconnect-all');
    assert.equal(await find('.cn-only').getAttribute('aria-pressed'),'true');
    const kernel=await text('.cn-down strong');
    await find('.cn-search input').fill('vless');
    assert.equal(await find('tbody tr').count(),1);
    assert.equal(await text('.cn-down strong'),kernel);
    await click('.cn-reset');
    assert.equal(await find('tbody tr').count(),11);
    assert(await find(all).isEnabled());
    const protocol = find('select[aria-label="按协议筛选"]');
    assert.equal(await protocol.locator('optgroup').count(),2);
    await protocol.selectOption('@ss');
    assert.equal(await find('tbody tr').count(),2);
    assert.equal(await text(first+' .cn-protocol'),'SS');
    assert(await find(all).isDisabled());
    await protocol.selectOption('UDP');
    assert.equal(await find('tbody tr').count(),1);
    await click('.cn-reset');
    assert.equal(await requests(),n);
    await click(first+' .cn-why');
    assert.match(await text('.cn-actual'),/日本 04/);
    assert.match(await text('.cn-route-label'),/VLESS/);
    assert.match(await text('.cn-source'),/第 18 行/);
    assert.match(await text('.cn-info'),/来源进程/);
    assert.match(await text('.cn-interval'),/1.50 MB\/s/);
    assert.match(await text('.cn-interval'),/64.0 KB\/s/);
    await shot('detail');
    await click('.cn-disconnect');
    assert(await page.evaluate(()=>qa.panel.confirming.key===qa.grant(0)),'rate-sort maps to the right opaque handle');
    await key('Escape');
    await key('Escape');
    await page.mouse.move(1,1);await key('Escape');
    await page.evaluate(()=>qa.send());
    assert.equal(await page.evaluate(()=>qa.closes.length),0);
    if (width===1272) await edgeCases({page,find,click,text,key,requests,ticks,shot,all});
    assert.deepEqual(errors,[]);
    console.log('PASS connection rates',theme,width,height);
  } finally {await page.close()}
}

async function edgeCases({page,find,click,text,key,requests,ticks,shot,all}) {
  const plot='.cn-plot',history=()=>page.evaluate(()=>qa.panel.plot.points.length);
  const sample=()=>page.evaluate(()=>qa.panel.plot.points.at(-1));
  const view=()=>page.evaluate(()=>qa.panel.displayed.map(r=>r.speed?.total??null));
  const failSafe=async()=>{
    assert(await page.evaluate(()=>qa.panel.flowBase.size===0&&qa.panel.plot.points.length===0));
    assert.equal(await text('.cn-down strong'),'—');
  };
  const press=async()=>{await page.mouse.move(1,1);await key('Escape')};
  assert.equal(await history(),31,'bounded 30 second window');
  const n=await requests(),last=await sample();
  await page.evaluate(()=>{
    const p=qa.panel;
    for(const bad of [null,undefined,NaN,Infinity,-1,2**53,'1',{}]) {
      p.traffic(bad,100,4);p.traffic(100,bad,4);
    }
    p.traffic(888,444,1);p.traffic(888,444);p.traffic(888,444,'4');
  });
  assert.deepEqual(await sample(),last);
  await find(plot).focus();await key('Home');
  assert.equal(await find(plot).getAttribute('aria-valuenow'),'0');
  assert.equal(await text('.cn-plot-head time'),'16:40:06');
  await key('ArrowRight');
  assert.equal(await text('.cn-plot-head time'),'16:40:07');
  await key('End');
  assert.equal(await text('.cn-plot-head time'),'16:40:36');
  const b=await find('.cn-plot svg').boundingBox();
  await page.mouse.move(b.x+b.width/2,b.y+b.height/2);
  assert.equal(await text('.cn-plot-head time'),'16:40:21');
  assert.match(await text('.cn-down'),/回看下载/);
  assert.equal(await requests(),n,'chart does not poll');
  await shot('inspect');
  await page.mouse.move(1,1);
  assert.equal(await text('.cn-plot-head time'),'16:40:36');
  await click('.cn-pause');
  await page.clock.runFor(12000);await page.evaluate(()=>qa.tick(100));
  assert.deepEqual(await sample(),last);assert.equal(await requests(),n);
  await click('.cn-pause');await page.evaluate(()=>qa.send());
  assert.equal(await history(),0,'expired traffic cannot be live');
  assert((await view()).every(x=>x===null),'no stale counter after pause');
  await ticks(3);
  await click('.cn-show');
  assert.match(await text('tbody tr:first-child .cn-col-host'),/fixture.invalid/);
  await click('.cn-shield');
  const secrets=()=>page.evaluate(()=>/fixture\.invalid|Browser\.exe|VLESS|Studio\.exe|Shadowsocks|日本 04|private\//i.test(qa.panel.root.outerHTML));
  assert(!await secrets(),'privacy strips searchable names and protocol labels');
  assert.equal(await find('select optgroup').count(),0);
  assert(await find(all).isDisabled());
  await find('.cn-search input').fill('vless');assert.equal(await find('tbody tr').count(),0);
  await click('.cn-reset');
  await click('tbody tr:first-child .cn-why');
  assert(!await secrets(),'no protected data in private details');
  assert(await find('.cn-disconnect').isDisabled());
  const held=await sample(),reads=await requests();
  await page.clock.runFor(10000);await page.evaluate(()=>qa.tick(17));
  assert.equal(await requests(),reads);assert.deepEqual(await sample(),held);
  await key('Escape');await press();await page.evaluate(()=>qa.send());
  await click('.cn-shield');
  await ticks(3);
  await find('tbody tr:first-child .cn-why').hover();
  const heldReads=await requests(),snapshot=await view();
  await ticks(12,10);
  assert.equal(await requests(),heldReads);assert.deepEqual(await view(),snapshot);
  assert.equal(await text('.cn-status'),'暂缓更新');
  await page.clock.runFor(6000);
  assert.equal(await history(),0,'expired aggregate while table is held');
  await page.mouse.move(1,1);await page.evaluate(()=>qa.send());
  assert((await view()).every(x=>x===null),'do not infer rates across long holds');

  // Distinct flow IDs can share the same process, method, start and target.
  // Replacements, invalid counters, missing/duplicate identifiers and a reset
  // cannot be presented as a verified rate (including idle zero).
  const send=async bad=>{
    await page.clock.runFor(3000);
    await page.evaluate(bad=>{
      if (qa.panel.timeout===null) throw Error('missing synthetic snapshot request');
      if (bad==='error') {qa.panel.accept(null,true);return}
      qa.send([0,1,2],(rows,m)=>{
        switch(bad) {
          case 'duplicate': m.samples[0].flow=m.samples[1].flow;break;
          case 'missing': delete m.samples;break;
          case 'misaligned': m.samples.pop();break;
          case 'null': m.samples[0]=null;break;
          case 'unsafe': m.samples[0].flow=2**53;break;
          case 'zero': m.samples[0].flow=0;break;
          case 'badProtocol': m.samples[0].protocol='<script>alert(0)</script>';break;
          case 'changedProtocol': m.samples[0].protocol='anytls';break;
          case 'changedNetwork': rows[0].network='UDP';break;
          case 'new': m.samples[0].flow+=100;break;
          case 'start': rows[0].started++;break;
          case 'reset': rows[0].down=1;break;
          case 'malformed': rows[0].down=-1;break;
          case 'tiny': rows[0].down++;break;
          case 'partial': delete m.tokens;break;
        }
      });
    },bad);
  };
  await send('base');
  await send('tiny');assert.equal(await text('tbody tr:first-child .cn-col-down .cn-text'),'<1 B/s');
  await send('base');assert.equal((await view()).at(-1),null,'unavailable sort order');
  await click('th.cn-col-total button');assert.equal((await view()).at(-1),null);
  await send('base');
  for (const kind of ['duplicate','missing','misaligned','null','unsafe','zero','badProtocol','changedProtocol',
                       'changedNetwork','new','start','reset','malformed']) {
    await send(kind);
    const delta=await page.evaluate(()=>qa.panel.rows.find(r=>r.app==='Browser.exe').speed?.total??null);
    assert.equal(delta,null,kind);
    if(['missing','misaligned'].includes(kind))assert((await view()).every(x=>x===null));
    if(kind==='duplicate')assert.equal((await view()).filter(x=>x===null).length,2);
    await send('base');
    await send('base');
    assert((await view()).every(x=>x===0),'idle baseline '+kind);
  }
  for (const [rule,label] of [['Direct','直连模式'],['Global','全局模式'],['ProcessNameWildcard','通配符'],['AND','所有条件']]) {
    await page.clock.runFor(3000);
    await page.evaluate(rule=>qa.send([0],(rows)=>{rows[0].rule=rule}),rule);
    await click('tbody tr:first-child .cn-why');
    assert((await text('.cn-meaning')).includes(label),rule);
    assert(!(await text('.cn-source')).includes('第 18 行'));
    if (rule==='Global'||rule==='Direct') assert.match(await text('.cn-source'),/未经过分流规则/);
    await key('Escape');await press();await page.evaluate(()=>qa.send([0,1,2]));
  }
  await send('partial');
  assert((await view()).every(x=>x===0),'metrics are independent of authorization');
  assert(await find(all).isDisabled());
  await click('.cn-only');assert.equal(await find('tbody tr').count(),0);
  assert.match(await text('.cn-empty'),/没有匹配/);await click('.cn-reset');
  await send('error');await failSafe();
  await send('base');assert((await view()).every(x=>x===null));
  await ticks(3);
  // 250 rendered connections out of a larger engine snapshot.
  for(const step of [0,1]){
    await page.clock.runFor(3000);
    await page.evaluate(step=>{
      const rows=Array.from({length:250},(_,i)=>({...qa.rows[i%11],app:'Synthetic-'+i+'.exe',
        down:3*(i+1)*step+111111,up:Math.round((i+1)*3.1*step)+888}));
      qa.panel.accept(rows,'',{count:1210,tokens:rows.map((_,i)=>qa.grant(i)),all:'e'.repeat(32),
        samples:rows.map((_,i)=>({flow:400000+i,protocol:'http'}))});
    },step);
  }
  assert.equal(await find('tbody tr').count(),250);
  assert.equal(await text('.cn-links strong'),'1210');
  assert.equal(await text('.cn-apps strong'),'250');
  assert.equal(await page.evaluate(()=>qa.panel.flowBase.size),250);
  await shot('limit');
  await page.evaluate(()=>{qa.update({epoch:5});qa.panel.traffic(99,3,4)});
  await failSafe();
  await page.evaluate(()=>qa.send());await ticks(3);
  await page.evaluate(()=>qa.show(false));await page.clock.runFor(15000);
  const n2=await requests();
  await page.evaluate(()=>qa.tick(1));assert.equal(await history(),0);assert.equal(await requests(),n2);
  assert(await page.evaluate(()=>!qa.panel.timer&&!qa.panel.grantTimer&&!qa.panel.timeout&&!qa.panel.flowBase.size));
  await page.evaluate(()=>qa.show(true));
  await failSafe();
  for(const field of ['parallel','testing','libraryClosed','uncertain','runtimeMissing']){
    await page.evaluate(field=>{qa.update({[field]:true});qa.send();qa.tick(1)},field);
    assert.equal(await history(),0);
    assert(!await find(plot).isVisible());assert(!await find(all).isVisible());
    await page.evaluate(field=>qa.update({[field]:false}),field);
  }
  await page.evaluate(()=>{qa.update({engine:'other'});qa.send();qa.tick(1)});
  assert.equal(await history(),0);
  assert(!await find(plot).isVisible());assert(!await find('.cn-view').isVisible());
  assert.equal(await page.evaluate(()=>qa.closes.length),0);
  console.log('PASS identity, rates, snapshots, keyboard history, privacy, stale results, no extra timers or requests');
}

(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:process.env.ORBIT_CHROME||'C:/Program Files/Google/Chrome/Application/chrome.exe',
    args:['--disable-background-networking','--disable-sync','--disable-component-update']});
  try {
    for (const [width,height,theme] of [[922,560,'glacier'],[1272,836,'midnight'],[980,620,'aurora'],[1440,900,'space'],[1920,1080,'tactical']])
      await pageFor(browser,width,height,theme);
  } finally {await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
