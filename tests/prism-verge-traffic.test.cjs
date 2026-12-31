'use strict';
// Offline. Verify the pinned original sources before comparing them in a VM.
// The page fixture uses an in-memory bridge and intercepts all browser requests.
// --unit works on the source tree with Node's built-in type eraser alone.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const vm=require('node:vm'),{createHash}=require('node:crypto');
const {stripTypeScriptTypes}=require('node:module');
const root=path.resolve(__dirname,'..');
const tree=[path.join(root,'vendor','clash-verge-rev-2.6.0'),
  path.join(root,'build','upstream51','clash-verge-rev')].find(dir=>
    ['traffic-sampler.ts','parse-traffic.ts'].every(file=>fs.existsSync(path.join(dir,'src','utils',file))));
assert.ok(tree,'Missing the pinned Clash Verge Rev v2.6.0 utility sources');
const local=fs.readFileSync(path.join(root,'web','prism-verge-traffic.js'),'utf8');
assert.match(local,/^\/\/ SPDX-License-Identifier: GPL-3.0-only/);
assert.match(local,/a5f58a7f5a95eb59cba5e6b7bbe3bb858185c8fd/);
let now=Date.UTC(2026,11,30,16,4,0);
class Clock extends Date {static now(){return now}}
const helpers='TrafficDataSampler,parseTraffic,formatTrafficHourMinute,formatTrafficMinuteSecond,formatTrafficName';
function readOriginal(name,hash){
  const text=fs.readFileSync(path.join(tree,'src','utils',name),'utf8').replace(/\r\n/g,'\n');
  assert.equal(createHash('sha256').update(text).digest('hex'),hash);
  // The built-in Node type eraser does not implement parameter properties.
  // Desugar just that constructor and expose the module bindings to this VM.
  return stripTypeScriptTypes(text.replace('constructor(private config: ISamplingConfig) {}',
    'constructor(config){this.config=config}')).replace(/^export default parseTraffic\s*$/m,'').replace(/^export /gm,'');
}
const reference=vm.runInNewContext(
  readOriginal('traffic-sampler.ts','b3f2a090d7409c857569625ba52fe8c1bad73262d31f23c0f4483effab227dea')+'\n'+
  readOriginal('parse-traffic.ts','a2333f54729287cfe51a400616170cffa43db378640c32d1e55db43530a0f350')+
  '\n;({'+helpers+'})',{Date:Clock});
const orbit=vm.runInNewContext(local+'\nwindow.PrismVergeTraffic',{window:{},Date:Clock});
const plain=value=>JSON.parse(JSON.stringify(value));
const pair=(a,b)=>assert.deepEqual(plain(a),plain(b));
const MiB=1024*1024;

function equivalence(){
  const inputs=[undefined,null,'1',-1,0,.01,.75,1,8,1023,1023.9,1024,123456,12.345*MiB,
    999.5*MiB,1024**4,1024**8,1024**9,Number.MAX_SAFE_INTEGER];
  for(const n of inputs)pair(orbit.parseTraffic(n),reference.parseTraffic(n));
  for(const [n,pairValue] of [[undefined,['—','']],[null,['—','']],[-4,['—','']],[Infinity,['—','']],
    [0,['0','KB/s']],[123,['123','B/s']],[1024,['1','KB/s']],[12.34*MiB,['12.34','MB/s']],
    [123.4*MiB,['123.4','MB/s']],[1024**5,['1','PB/s']]])pair(orbit.formatRate(n),pairValue);
  const config={rawDataMinutes:5,compressedDataMinutes:60,compressionRatio:10};
  const a=new reference.TrafficDataSampler(config),b=new orbit.TrafficDataSampler(config);
  let comparisons=0;
  for(let i=0;i<8010;i++){
    now+=i===4222?127000:1000;
    const p={timestamp:now,up:i*11%337,down:i%73===0?0:i*70001%9876543};
    a.addDataPoint(p);b.addDataPoint(p);
    for(const key of ['formatTrafficHourMinute','formatTrafficMinuteSecond','formatTrafficName'])
      assert.equal(orbit[key](now),reference[key](now));
    if(i%191===0||i===8009){
      for(const minutes of [1,5,15,60]){
        pair(b.getDataForTimeRange(minutes),a.getDataForTimeRange(minutes));
        comparisons++;
      }
      assert.equal(b.getDataForTimeRange(1).at(-1),p);
      pair(b.getStats(),a.getStats());assert.equal(b.getVersion(),a.getVersion());
    }
  }
  now+=3700000;pair(b.getDataForTimeRange(60),a.getDataForTimeRange(60));
  a.clear();b.clear();pair(b.getStats(),a.getStats());assert.equal(b.getVersion(),a.getVersion());
  console.log('PASS upstream v2.6.0',comparisons,'windows, 8010 samples, 24030 labels and',inputs.length,'numeric inputs');
}

// Each input belongs to exactly one bucket or one unchanged raw point. Check
// the oldest bucket, the precise five-minute boundary, nulls and real holes.
function verifySlice(history,rows,origin,end,seconds){
  const expected=rows.filter(p=>p.time>=Math.max(origin,end-seconds*1000)&&p.time<=end);
  const slice=history.read(rows,origin,end,seconds);
  let pos=0;
  for(const p of slice){
    const count=p.samples||1,source=expected.slice(pos,pos+count);pos+=count;
    assert.equal(source.length,count);
    if(!p.samples){assert.equal(p,source[0]);continue}
    assert.ok(count<=10&&p.to<end-300000);
    assert.equal(p.from,source[0].time);assert.equal(p.to,source.at(-1).time);
    assert.equal(p.time,source.reduce((sum,s)=>sum+s.time,0)/count);
    for(let j=1;j<count;j++)assert.ok(source[j].time-source[j-1].time<=3200,'averaged through a gap');
    for(const i of [0,1]){
      const values=source.map(s=>s.values[i]);
      if(values.includes(null)){assert.equal(count,1);assert.equal(p.values[i],null)}
      else assert.equal(p.values[i],values.reduce((a,b)=>a+b,0)/count);
    }
  }
  assert.equal(pos,expected.length,'all samples represented exactly once');
  return slice;
}
function windows(){
  const history=new orbit.ActivityHistory(),base=now-3600000,rows=[];
  for(let i=0;i<=3600;i++){
    if(i>316&&i<366||i>2776&&i<2805||i>3461&&i<3481)continue;
    rows.push({time:base+1000*i,values:[i===2859?null:i*7,i===3189?null:i*23]});
  }
  const large=verifySlice(history,rows,base,now,3600);
  assert.ok(large.length<700&&large.at(-1)===rows.at(-1));
  const version=history.getVersion();
  for(const seconds of [900,3600,900,3600])verifySlice(history,rows,base,now,seconds);
  assert.equal(version,history.getVersion(),'reopening a period did not append again');
  rows[rows.length-1]={time:now,values:[0,0]};
  assert.equal(verifySlice(history,rows,base,now,900).at(-1),rows.at(-1));
  verifySlice(history,rows,base,now+13050,900);
  verifySlice(history,rows,base,now+90200,3600);
  verifySlice(history,rows,base,now-982000,3600);
  verifySlice(history,rows,base+2729000,now,900);
  verifySlice(history,rows,base,now+3600001,3600);
  assert.equal(history.getStats().totalMemoryPoints,0);
  const rapid=[];
  for(let i=0;i<14000;i++){
    rapid.push({time:base+i*250,values:[i,i*3]});
    if(rapid.length>4096)rapid.shift();
    if(i%999===0||i===13999)verifySlice(history,rapid,base,rapid.at(-1).time,3600);
  }
  assert.ok(history.getStats().totalMemoryPoints<=410&&history.rawBuffer.length===0);
  console.log('PASS gaps, partial channels, coalesced tail, resume, rollback, retention and raw edges',
    rows.length,'to',large.length,'visible points');
}

async function exercise(browser,width,height,dark){
  const {open,click}=require('./prism-host.cjs');
  const p=await open(browser,{width,height,dark,freeze:true,traffic:false,write:true,timeout:9000});
  const graph=p.locator('.pm-graph'),at=p.locator('.pm-at'),down=p.locator('.pm-graph-legend .pm-dl b');
  const mark=()=>graph.locator('[data-marker]').getAttribute('data-marker');
  const period=seconds=>p.click('.pm-duration [data-sec="'+seconds+'"]');
  const navigate=async action=>{
    const expand=p.locator('#o5prism .pm-showbar');
    if(await expand.isVisible())await expand.click();
    await click(p,action);
  };
  const shot=async tag=>{
    if(!process.argv.includes('--shots'))return;
    const out=path.join(root,'build','qa51-traffic');
    fs.mkdirSync(out,{recursive:true});
    await p.screenshot({path:path.join(out,width+'-'+(dark?'dark':'light')+'-'+tag+'.png'),animations:'disabled'});
  };
  try{
    assert.equal(await p.locator('body').getAttribute('data-prism-theme'),dark?'dark':'light');
    await navigate('routes');
    const base=await p.evaluate(()=>{
      const proto=PrismVergeTraffic.ActivityHistory.prototype,read=proto.read;
      window.longReads=0;
      proto.read=function(...args){longReads++;return read.apply(this,args)};
      const start=Date.now(),mib=1048576;
      for(let i=1;i<=3600;i++){
        qa.tick(1000);
        if(i>2860&&i<2910||i>3440&&i<3490)continue;
        const rate=i<=10?i:i===3600?12.34:8+Math.sin(i*.028)*2+Math.cos(i*.07);
        qa.traffic(i===3070?-1:Math.round(rate*mib),i===3200?-1:Math.round((1.1+.6*Math.cos(i*.021))*mib));
      }
      qa.update();return start;
    });
    await navigate('activity');
    assert.equal(await p.locator('.pm-duration button').count(),4);
    assert.equal(await down.innerText(),'12.34');
    const performance=[];
    for(const sec of [60,300,900,3600]){
      await period(sec);
      assert.equal(await p.locator('.pm-duration [aria-pressed=true]').getAttribute('data-sec'),String(sec));
      const layout=await p.evaluate(()=>{
        const parts=['.pm-graph-header','.pm-graph-legend','.pm-duration','.pm-graph','.pm-info-scroll'];
        return parts.filter(q=>{
          const n=document.querySelector(q),r=n.getBoundingClientRect();
          return r.left<0||r.right>innerWidth+1||n.scrollWidth>n.clientWidth+1;
        });
      });
      assert.deepEqual(layout,[]);
      const labels=await graph.locator('text[y="201"]').allTextContents();
      const fmt=sec>300?orbit.formatTrafficHourMinute:orbit.formatTrafficMinuteSecond;
      assert.deepEqual(labels,Array.from({length:5},(_,i)=>fmt(base+3600000-(4-i)*sec*250)));
      const traces=await graph.locator('path[stroke-width="2"]').count();
      assert.ok(traces>=(sec>300?8:sec===300?4:2),'disconnected sections must stay separate');
      if(sec>300)assert.match(await at.innerText(),/均值/);
      else assert.equal(await at.innerText(),'当前速率');
      const perf=await graph.evaluate(g=>{
        const rect=g.getBoundingClientRect(),path=g.querySelector('path[stroke-width="2"]');
        const baseline=longReads,start=performance.now();
        let dot;
        for(let i=0;i<120;i++){
          g.dispatchEvent(new PointerEvent('pointermove',{clientX:rect.left+rect.width*.85*i/119,clientY:rect.top+5}));
          if(!i)dot=g.querySelector('[data-marker] circle');
        }
        return {elapsed:Math.round((performance.now()-start)*100)/100,
          stable:path===g.querySelector('path[stroke-width="2"]')&&!!dot&&dot===g.querySelector('[data-marker] circle'),
          reads:longReads-baseline};
      });
      assert.ok(perf.stable);assert.equal(perf.reads,0);
      performance.push(perf.elapsed);
      const previous=await mark();
      await graph.press('ArrowLeft');assert.notEqual(await mark(),previous);
      await graph.press('Home');const oldest=Number(await mark());
      await graph.press('ArrowRight');assert.ok(Number(await mark())>oldest);
      if(sec===3600){
        await graph.press('Home');assert.equal(await down.innerText(),'5.5');
        assert.match(await at.innerText(),/10 次均值/);
        assert.match(await graph.getAttribute('aria-label'),/10 次均值.*下载5\.5MB\/s/);
        await shot('mean');
      }
      await graph.press('End');assert.equal(Number(await mark()),base+3600000);
      assert.equal(await down.innerText(),'12.34');
      await graph.press('Escape');assert.match(await at.innerText(),/^当前速率/);
      if(sec===900)await shot('activity');
    }
    assert.ok(await p.evaluate(()=>longReads>0));
    await p.evaluate(()=>qa.send({type:'windowState',compact:false,hidden:true,lowMemory:true}));
    await p.waitForFunction(()=>document.querySelector('#o5prism').dataset.visible==='0');
    await p.evaluate(()=>{qa.tick(90000);qa.restore();qa.update()});
    await p.waitForFunction(()=>document.querySelector('.pm-graph-legend .pm-dl b').textContent==='—');
    await p.evaluate(()=>{qa.tick(1000);qa.traffic(0,0);qa.update()});
    await p.waitForFunction(()=>document.querySelector('.pm-graph-legend .pm-dl b').textContent==='0');
    await graph.press('End');assert.equal(Number(await mark()),base+3691000);
    await graph.press('ArrowLeft');assert.equal(Number(await mark()),base+3600000);
    await graph.press('Escape');
    await p.evaluate(()=>{qa.tick(-750000);qa.traffic(1024,2048);qa.update()});
    await p.waitForFunction(()=>document.querySelector('.pm-graph-legend .pm-dl b').textContent==='1');
    assert.equal(await graph.locator('path[stroke-width="2"]').count(),0,'no stale points after clock rollback');
    await graph.press('Home');assert.equal(Number(await mark()),base+2941000);
    await graph.press('Escape');
    await p.evaluate(()=>{qa.s.epoch++;qa.s.startedAt=Date.now();qa.update();qa.snap()});
    await p.waitForFunction(()=>!document.querySelector('.pm-graph-empty').hidden);
    assert.equal(await down.innerText(),'—');
    await p.click('.pm-kinds [data-kind="1"]');
    assert.equal(await p.locator('.pm-graph-legend .pm-up').isVisible(),false);
    assert.equal(await at.innerText(),'近 1 小时实测');
    await navigate('home');
    await p.evaluate(()=>{qa.tick(1000);qa.traffic(0,0);qa.update()});
    await p.waitForFunction(()=>document.querySelector('.pm-stats .pm-meter .pm-val b').textContent==='0');
    assert.deepEqual(p.errors,[]);
    console.log('PASS activity',width,height,dark?'dark':'light','120 moves per window ms',performance);
  }catch(error){await shot('failure');throw error}
  finally{await p.close()}
}

(async()=>{
  equivalence();windows();
  if(process.argv.includes('--unit'))return;
  const {launch}=require('./prism-host.cjs');
  const browser=await launch();
  try{
    for(const args of [[1152,712,false],[888,592,true],[760,510,false]])await exercise(browser,...args);
  }finally{await browser.close()}
})().catch(error=>{console.error(error);process.exitCode=1});
