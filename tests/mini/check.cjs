'use strict';
// Browser-only widget fixture. Runs against an isolated copy with the application bridge removed.
// Install playwright-core in build/qa. Set BROWSER_EXE when needed.
const {chromium}=require('../../build/qa/node_modules/playwright-core');
const {join,resolve}=require('node:path');
const {pathToFileURL}=require('node:url');
const fs=require('node:fs');
const assert=require('node:assert/strict');
const root=resolve(__dirname,'../..'),sandbox=join(root,'build','miniQA'),web=join(sandbox,'web');
fs.mkdirSync(web,{recursive:true});
for(const f of fs.readdirSync(join(root,'web'))){
  if(f.endsWith('.css')||['mini.js','prism-art.js','traffic.js'].includes(f))fs.copyFileSync(join(root,'web',f),join(web,f));
}
fs.mkdirSync(join(web,'earth'),{recursive:true});
fs.copyFileSync(join(root,'assets','earth','night.jpg'),join(web,'earth','night.jpg'));
const pending=[];
const source=fs.readFileSync(join(root,'web','index.html'),'utf8').split('<script')[0]
 .replace(/<link rel="stylesheet" href="(prism-[\w-]+\.css)\?[^>]*>/g,(link,name)=>{
    if(fs.existsSync(join(root,'web',name)))return link;
    pending.push(name);return '';
 });
if(!process.argv.includes('--partial'))assert.deepEqual(pending,[],'Missing production stylesheets');
fs.writeFileSync(join(web,'mini-test.html'),
  (source.includes('href="prism-mini.css')?source:source.replace('</head>','<link rel="stylesheet" href="prism-mini.css"></head>'))+
  '<script src="traffic.js"></script><script src="prism-art.js"></script><script src="mini.js"></script></body></html>');
const cases=[
  {id:'active',state:'up',connection:'节点可用',node:'美国 03',tier:'高级',origin:'青岛',target:'约在洛杉矶',lag:'128',pin:true},
  {id:'rule',state:'up',connection:'连接正常',node:'规则分流',origin:'上海 · 示例',target:'无固定终点',lag:'—',pin:false},
  {id:'idle',state:'idle',connection:'待启动',node:'内核已停止',origin:'上海 · 示例',target:'无固定终点',lag:'—',blank:true},
  {id:'large',state:'wait',connection:'未设置混合端口',node:'墨尔本 12 · 亚太高速专线 / Melbourne 12',tier:'专属高速线路分组 03',origin:'乌鲁木齐 · 示例',target:'圣克里斯托弗和尼维斯 · 示意',lag:'12456',pin:true,large:true},
  {id:'error',state:'down',connection:'连接异常',node:'东京 02',origin:'上海 · 示例',target:'东京 · 示意',lag:'—',error:true,stale:true},
];
const sizes=[[408,176,1],[408,176,2],[400,168,1.25],[360,160,1.5],[320,148,1],[286,141,1]];
async function run(){
 const browser=await chromium.launch({headless:true,executablePath:process.env.BROWSER_EXE||'C:/Program Files/Google/Chrome/Application/chrome.exe',args:['--disable-background-networking','--disable-component-update','--disable-default-apps','--no-first-run','--no-default-browser-check','--allow-file-access-from-files','--force-color-profile=srgb']});
 const errors=[],issues=[];let checks=0;
 try{
 for(const [width,height,deviceScaleFactor] of sizes){
  const p=await browser.newPage({viewport:{width,height},deviceScaleFactor,locale:'zh-CN'});
  await p.route(/^https?:\/\//,r=>{errors.push(r.request().url());r.abort()});
  p.on('pageerror',e=>errors.push(e.stack));
  p.on('console',m=>{if(m.type()==='error')errors.push(m.text().slice(0,260))});
  await p.goto(pathToFileURL(join(web,'mini-test.html')).href);
  await p.evaluate(()=>{
    document.body.classList.add('prism-ready');
    window.fixture=new MiniMonitor({samples:[],colors:['#aaaaaa','#bbbbbb']});
  });
  await p.evaluate(()=>document.fonts.ready);
  for(const theme of ['light','dark'])for(const c of cases){
   const key=[theme,c.id,width+'x'+height,'dpr'+deviceScaleFactor].join('-');
   const result=await p.evaluate(({theme,c})=>{
    const id=s=>document.getElementById(s),boxes=s=>[...document.querySelectorAll(s)],px=e=>e.getBoundingClientRect();
    document.body.dataset.prismTheme=theme;
    id('nodeTitle').textContent=c.node;
    id('nodeTier').textContent=c.tier||'';id('nodeTier').hidden=!c.tier;
    id('fromPlace').textContent=c.origin;id('toPlace').textContent=c.target;
    id('connection').className='status '+c.state;id('connection').querySelector('span').textContent=c.connection;
    id('delay').textContent=c.lag;id('delayLabel').textContent=c.error?'测速未成功':c.lag==='—'?'暂无节点延迟':'节点延迟';
    const now=Date.now()-(c.stale?3200:0),M=1024**2;
    const values=c.large?[1022*1024**4,1000*1024**3]:[12.854*M,1.24*M];
    fixture.chart.samples=c.blank?[]:Array.from({length:30},(_,i)=>({
      time:now-(29-i)*1000,values:i===29?values:[c.error&&i===11?null:M*(6+3*Math.sin(.47*i)+2*Math.cos(2.1*i)+(i===16?7:0)),M*(.53+.4*Math.cos(i*.45)+.2*Math.sin(i*2.5)+(i===7?1.6:0))]}));
    fixture.state({compact:true,pinned:c.pin});
    const problems=[];
    const mini=id('mini'),rect=px(mini),row=px(mini.querySelector('.mini-rates'));
    if(rect.width!==innerWidth||rect.height!==innerHeight)problems.push('mini dimensions');
    if(mini.scrollWidth>innerWidth||mini.scrollHeight>innerHeight)problems.push('mini overflows');
    if(id('miniNode').textContent!==c.node||id('miniFrom').textContent!==c.origin||id('miniTo').textContent!==c.target)problems.push('stale route');
    if(id('miniState').innerText!==c.connection||!id('miniState').classList.contains(c.state))problems.push('stale connection');
    if(id('miniPin').getAttribute('aria-pressed')!==String(!!c.pin))problems.push('pin state');
    if(id('miniLatency').textContent!==(c.error?'未测通':c.lag==='—'?'暂无延迟':c.lag+'ms'))problems.push('latency');
    if(!mini.querySelector('.brand[data-prism-logo]'))problems.push('logo');
    if(px(id('miniFrom')).bottom>row.top||px(id('miniNode')).top<px(mini.querySelector('header')).bottom)problems.push('vertical overlap');
    const pin=px(id('miniPin'));
    if(px(id('miniState')).right>pin.left)problems.push('header overlap');
    if(px(id('miniNode')).right>px(id('miniLatency')).left)problems.push('latency overlap');
    for(const el of boxes('#mini button, #mini .mini-rates strong, #mini .mini-rates small, #mini canvas, #miniLatency, #miniFrom, #miniTo, #miniNode, #miniState')){
      const r=px(el);
      if(r.left<-.1||r.top<-.1||r.right>rect.width+.1||r.bottom>rect.height+.1)problems.push('outside '+el.tagName+' '+el.id);
      if(el.tagName==='BUTTON'){
        if(r.width<28||r.height<28)problems.push('button too small');
        if(document.elementFromPoint(r.left+r.width/2,r.top+r.height/2)?.closest('button')!==el)problems.push('occluded button');
      }
    }
    for(const [i,line] of fixture.lines.entries()){
      const {label,unit,canvas,color}=line,expect=TrafficChart.format(c.stale||c.blank?null:values[i]);
      if(label.textContent!==expect[0]||unit.textContent!==expect[1])problems.push('units');
      if(!color||!/^#[0-9a-f]{6}$/i.test(color))problems.push('graph color');
      if(px(canvas).width<18||px(unit).right>px(canvas).left+.1)problems.push('sparkline overlap');
      if(px(canvas).right>px(canvas.parentElement).right+.1)problems.push('sparkline overflow');
      const ctx=canvas.getContext('2d');
      if(ctx.getImageData(0,0,canvas.width,canvas.height).data.some((v,k)=>k%4===3&&v>0)===!!c.blank)problems.push('unexpected blank/data');
    }
    return {problems,colors:fixture.lines.map(l=>l.color)};
   },{c,theme});
   if(result.problems.length)issues.push([key,result.problems]);
   if((width===408||width===320||result.problems.length)&&(deviceScaleFactor===1||c.id==='active'))await p.screenshot({path:join(sandbox,key+'.png'),animations:'disabled'});
   checks++;
  }
  const idle=await p.evaluate(()=>{
    const original=Date.now;
    let now=original();
    Date.now=()=>now;
    fixture.chart.samples=[{time:now,values:[131072,1048576]}];fixture.refresh(true);
    const rate=()=>document.getElementById('miniDown').textContent;
    const live=rate();
    now-=3000;fixture.refresh();
    const futureTrace=fixture.hasTrace;
    now+=7000;fixture.refresh();
    const oldRate=rate(),oldTrace=fixture.hasTrace;
    now+=31000;fixture.refresh();
    const emptyTrace=fixture.hasTrace,last=fixture.drawnAt;
    now+=6000;fixture.refresh();
    const noRepaint=fixture.drawnAt===last;
    Date.now=original;fixture.state({compact:false});
    return {live,futureTrace,oldRate,oldTrace,emptyTrace,noRepaint};
  });
  assert.deepEqual(idle,{live:'128.0KB/s',futureTrace:false,oldRate:'—',oldTrace:true,emptyTrace:false,noRepaint:true});
  assert.ok(await p.locator('#mini').isHidden());
  await p.close();
 }
 }finally{await browser.close()}
 fs.writeFileSync(join(sandbox,'mini-report.json'),JSON.stringify({checks,pending,errors,issues},null,2));
 console.log(JSON.stringify({checks,pending,errors,issues},null,2));
 assert.equal(errors.length,0);assert.equal(issues.length,0);
}
run().catch(error=>{console.error(error);process.exitCode=1});

