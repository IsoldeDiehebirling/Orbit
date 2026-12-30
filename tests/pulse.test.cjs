'use strict';
// Run with --data to exercise just the bounded in-memory series.
const assert=require('node:assert/strict'),path=require('node:path'),fs=require('node:fs');
const Pulse=require('../web/pulse.js');
const base=1900000000000;
function data(){
  const p=new Pulse(),name='日本 02';
  const sample=(at,ms,now=base,code='JP')=>p.sample({rows:[{name,code,at,ms}]},now);
  sample(base-20000,61);
  for(let i=0;i<400;i++)sample(base-20000,61);
  assert.match(p.summary(name),/20 秒前.*1 条/);
  sample(base-20000,0);
  assert.match(p.summary(name),/1 条.*1 条未成功/);
  sample(base-15000,81);sample(base-10000,71);
  assert.doesNotMatch(p.summary(name),/中位|标准差|P95/);
  sample(base-5000,61);
  assert.match(p.summary(name),/4 条.*1 条未成功.*中位延迟 71 ms.*标准差 8.2 ms/);
  sample(base-10000,57);
  assert.match(p.summary(name),/1 条$/);
  sample(base-2000,60,base,'US');
  assert.match(p.summary(name),/1 条$/);
  sample(base,60000,base,'US');
  assert.match(p.summary(name),/2 条$/);
  sample(base,60,base+900000,'US');
  assert.match(p.summary(name),/15 分钟前.*1 条$/);
  for(const at of [base-900001,base+60001,0,'',NaN,Infinity,undefined]){
    sample(at,67);assert.match(p.summary(name),/缺少测速时间/);
  }
  for(const ms of [-1,65536,12.1,'61',NaN,null]){
    sample(base,ms);assert.equal(p.summary(name),'');
  }
  sample(base,67);p.sample({rows:[]},base);assert.equal(p.summary(name),'');
  for(let i=1;i<=19;i++)sample(base-(21-i)*1000,i);
  assert.doesNotMatch(p.summary(name),/P95/);
  sample(base-1000,20);
  assert.match(p.summary(name),/中位延迟 10.5 ms.*P95 19 ms/);
  assert.doesNotMatch(p.summary(name),/评分|成功率|更快|更好/);
  p.sample({rows:[{name,ms:20,at:base},{name:name+' ',ms:1,at:base}]},base);
  assert.match(p.summary(name+' '),/1 条$/);
  const rows=Array.from({length:2300},(_,i)=>({name:'本地样例'+i,ms:22+i%70,at:base}));
  const started=performance.now();
  for(let i=0;i<180;i++){
    const now=base+i*5000;rows.forEach(row=>row.at=now);
    p.sample({rows},now);
  }
  assert.equal(p.history.size,2048);
  assert.equal(p.summary(name),'');
  for(const record of p.history.values())assert.equal(record.points.length,48);
  console.log('PASS 180 × 2048 observations, cap, distinct times, gaps, replacement, statistics',
    ((performance.now()-started)/180).toFixed(2),'ms/snapshot including test setup');
  p.destroy();p.sample({rows},base);assert.equal(p.history.size,0);
}
async function cards(){
  const {chromium}=require('../build/qa/node_modules/playwright-core');
  const root=path.resolve(__dirname,'..'),web=path.join(root,'web'),out=path.join(root,'build','pulse340');
  fs.mkdirSync(out,{recursive:true});
  const browser=await chromium.launch({headless:true,executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe'});
  try{
    const p=await browser.newPage({viewport:{width:1320,height:800},deviceScaleFactor:1.5,
      reducedMotion:'reduce',locale:'zh-CN',serviceWorkers:'block'});
    const issues=[];
    p.on('pageerror',err=>issues.push(err.message));
    await p.route('**/*',route=>{issues.push('unexpected request');return route.abort()});
    const card=(type,name,region,ms,label)=>'<button type="button" class="wm-card wm-'+type+'">'+
      '<span class="wm-key">'+label+'</span><b>'+name+'</b><span class="wm-meta"><span>'+region+'</span><strong>'+ms+'</strong></span></button>';
    await p.setContent('<!doctype html><html lang="zh-CN"><body><div class="wm-map" style="height:680px;width:840px">'+
      '<div class="wm-dock">'+card('live','美国 03','美国','149 ms','当前线路')+
      card('candidate','新加坡 03','新加坡','未成功','已锁定对照')+'</div></div></body></html>');
    for(const css of ['style','motion','watchmap','pulse'])await p.addStyleTag({path:path.join(web,css+'.css')});
    for(const js of ['motion','pulse'])await p.addScriptTag({path:path.join(web,js+'.js')});
    await p.evaluate(now=>{
      const q=window.qa={p:new OrbitPulse(),now,cards:[...document.querySelectorAll('.wm-card')]};
      q.cards[0].setAttribute('aria-description','定位节点');
      q.heights=()=>q.cards.map(c=>c.getBoundingClientRect().height);
      q.expected=q.heights();
      q.p.bind(...q.cards);
      q.sample=(a,b,at)=>{
        q.p.sample({rows:[{name:'US',ms:a,at},{name:'SG',ms:b,at}]},q.now);
        q.p.show('US','SG');
      };
      q.sample(142,69,now-280000);
      q.sample(145,81,now-275000);
    },base);
    assert.equal(await p.locator('.opulse svg:visible').count(),0);
    await p.evaluate(()=>{
      const values=[144,143,154,157,151,149,147,145,149];
      values.forEach((v,k)=>qa.sample(v,[0,74,76,68,74,81,73,79,0][k],qa.now-90000+k*5000));
    });
    assert.equal(await p.locator('.opulse svg:visible').count(),2);
    assert.equal(await p.locator('.opulse-miss[d]').count(),1);
    assert.equal((await p.locator('.wm-live .opulse-route').getAttribute('d')).match(/M/g).length,2);
    assert.match(await p.locator('.wm-live').getAttribute('aria-description'),/定位节点.*11 条.*中位/);
    assert.deepEqual(await p.evaluate(()=>qa.heights()),await p.evaluate(()=>qa.expected));
    await p.keyboard.press('Tab');
    assert.equal(await p.locator('.wm-live:focus').count(),1);
    for(const theme of ['midnight','glacier','aurora','tactical','space']){
      await p.evaluate(t=>{document.body.dataset.theme=t},theme);
      if(theme==='glacier'||theme==='midnight')await p.locator('.wm-dock').screenshot({path:path.join(out,theme+'.png')});
    }
    const failures=await p.evaluate(()=>{
      const issues=[],map=document.querySelector('.wm-map');
      qa.p.sample({rows:[{name:'US',ms:65535,at:qa.now-50000},
        {name:'SG',ms:65535,at:qa.now-50000}]},qa.now+600000);
      qa.p.show('US','SG');
      for(const c of qa.cards){
        c.querySelector('b').textContent='较长的节点名称'.repeat(16);
        c.querySelector('.wm-meta span').textContent='阿拉伯联合酋长国';
        c.querySelector('strong').textContent='65535 ms';
      }
      for(const small of [true,false]){
        map.style.height=small?'386px':'720px';
        for(let i=345;i<1260;i+=7){
          map.style.width=i+'px';
          for(const c of qa.cards){
            const card=c.getBoundingClientRect();
            for(const item of c.querySelectorAll('.wm-meta,.wm-meta strong,.opulse,.opulse-count,.opulse-age')){
              const r=item.getBoundingClientRect();
              if(!r.width)continue;
              if(r.right>card.right||r.left<card.left||r.bottom>card.bottom||
                item.scrollWidth>item.clientWidth+1||item.scrollHeight>item.clientHeight+1)
                issues.push([i,item.className,item.scrollWidth,item.clientWidth,item.scrollHeight,item.clientHeight]);
            }
          }
        }
      }
      return issues.slice(0,6);
    });
    assert.deepEqual(failures,[]);
    const result=await p.evaluate(()=>{
      const {p,cards,now}=qa;
      for(let i=0;i<100;i++){p.bind(...cards);p.show('US','SG')}
      const count=document.querySelectorAll('.opulse').length;
      p.show('','');
      const old=cards[0].getAttribute('aria-description');
      p.sample({rows:[]},now);p.show('US','SG');
      const hidden=[...document.querySelectorAll('.opulse')].every(e=>e.hidden&&!e.textContent);
      p.unbind();p.destroy();
      return [count,old,hidden,document.querySelectorAll('.opulse').length,document.getAnimations().length];
    });
    assert.deepEqual(result,[2,'定位节点',true,0,0]);
    assert.deepEqual(issues,[]);
    console.log('PASS offline cards, 5 themes, 262 layouts, accessibility, gaps, no residual chart after 100 remounts');
  }finally{await browser.close()}
}
data();
if(!process.argv.includes('--data'))cards().catch(e=>{console.error(e);process.exitCode=1});
