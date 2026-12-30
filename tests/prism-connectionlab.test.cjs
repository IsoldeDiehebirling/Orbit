'use strict';
// The local bridge supplies synthetic connection snapshots. No real
// connection table, DNS, clipboard, network service or profile is touched.
const {launch,open,click,fs,path,assert}=require('./prism-host.cjs');
const out=path.resolve(__dirname,'../build/qa-connectionlab60');
const shots=process.argv.includes('--shots');
if(shots)fs.mkdirSync(out,{recursive:true});
const table='#connectionsPage',detail=table+' .cn-detail[open]',button=detail+' .cn-lab-open';
const sheet='#pmRuleLab[open]',input='#rlaTargets';
const fixture={app:'Media Player.exe',host:'media.example.org',network:'TCP',down:390000,up:4800,
  chain:'自动选择 → 香港',rule:'DomainSuffix',ruleLine:3,port:9443,pid:8336,payload:'not-forwarded'};
let checks=0;
function equal(actual,expected,label){assert.deepEqual(actual,expected,label);checks++}
function check(value,label){assert.ok(value,label);checks++}
const frame=p=>p.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(()=>resolve()))));
async function flags(p,patch={}){
  await p.evaluate(x=>qa.send({type:'windowState',ruleLab:true,compact:false,hidden:false,fullscreen:false,...x}),patch);
  await frame(p);
}
async function set(p,patch){
  await p.evaluate(data=>{Object.assign(qa.s,data);qa.update()},patch);await frame(p);
}
async function capture(p,name){
  if(!shots)return;
  await p.waitForTimeout(200);
  await p.screenshot({path:path.join(out,name+'.png'),animations:'disabled'});
}
async function connections(p){
  await p.keyboard.press('Control+4');await click(p,'connections');
  await p.locator(table+' .cn-show').waitFor();
}
async function deliver(p,rows=[fixture],grants=true){
  await p.waitForFunction(()=>qa.calls.some(m=>m.action==='connections'&&m.requestId>=(qa.nextRows||0)));
  await p.evaluate(({rows,grants})=>{
    const m=qa.calls.filter(m=>m.action==='connections').at(-1);
    const tokens=rows.map((_,i)=>(i+10).toString(16).padStart(32,'0'));
    qa.nextRows=m.requestId+1;
    qa.send({type:'connectionRows',epoch:m.epoch,requestId:m.requestId,
      rows:rows.map((r,i)=>({started:Date.now()-5000,...r,down:r.down-i})),
      manage:grants?{tokens,count:rows.length,all:'d'.repeat(32)}:null});
  },{rows,grants});
  await p.locator(table+' tbody tr .cn-why').first().waitFor();
}
const reveal=p=>p.locator(table+' .cn-show').click();
async function select(p,i=0){
  await p.locator(table+' tbody tr .cn-why').nth(i).click();
  await p.locator(detail).waitFor();
}
async function transition(p,expected,keyboard=false){
  await p.locator(button).waitFor();
  const before=await p.evaluate(()=>qa.calls.length);
  if(keyboard){await p.locator(button).focus();await p.keyboard.press('Enter')}
  else await p.locator(button).click();
  await p.locator(sheet).waitFor();await frame(p);
  equal(await p.locator(input).inputValue(),expected,'only visible fields, no invented port or trailing metadata');
  equal(await p.locator(detail).count(),0,'no underlying modal');
  equal(await p.evaluate(()=>document.activeElement?.id),'rlaTargets','focus on editable list');
  equal(await p.evaluate(i=>qa.calls.slice(i).filter(m=>m.type==='ruleLab'||m.type==='client'&&m.action!=='nodes').map(m=>m.action),before),
    [],'no automatic test, settings change, disconnect, or polling');
  equal(await p.evaluate(()=>/media\.example\.org|Media Player\.exe|not-forwarded/.test(JSON.stringify(qa.calls))),
    false,'no target, application or captured metadata posted to the host');
  equal(await p.evaluate(()=>Object.values(localStorage).concat(Object.values(sessionStorage)).some(v=>v.includes('media.example.org')||v.includes('Media Player.exe'))),
    false,'ephemeral handoff');
}
async function fresh(browser,options={}){
  const p=await open(browser,{mode:'rule',width:1120,height:700,count:12,traffic:false,...options});
  await flags(p);await connections(p);return p;
}
async function happy(browser,options,name){
  const p=await fresh(browser,options);
  try{
    await deliver(p);await p.locator(table+' .cn-pause').click();await select(p);
    equal(await p.locator(button).count(),0,'not offered with hidden destination');
    check(!(await p.locator(detail).innerText()).includes(fixture.host),'hidden host stays out of the dialog');
    await p.keyboard.press('Escape');await reveal(p);await select(p);
    await p.locator(button).waitFor();
    check((await p.locator(detail+' .cn-lab').innerText()).includes('当前规则'),'the preview is not a historical replay');
    check(await p.locator(detail+' .cn-process-edit').isEnabled(),'process editor preserved');
    check(await p.locator(detail+' .cn-disconnect').isEnabled(),'disconnect preserved');
    await p.locator(button).scrollIntoViewIfNeeded();
    equal(await p.locator(detail+' .cn-lab').evaluate(n=>n.scrollWidth<=n.clientWidth+1&&
      n.getBoundingClientRect().left>=0&&n.getBoundingClientRect().right<=innerWidth),true,'contained entry');
    await capture(p,'detail-'+name);
    await transition(p,'media.example.org TCP Media Player.exe',!!options.dark);
    await capture(p,'lab-'+name);
    await p.keyboard.press('Escape');await frame(p);
    equal(await p.locator(input).inputValue(),'','target cleared on dismissal');
    equal(await p.locator(sheet).count(),0,'escape returns to overview');
    equal(p.errors,[],'bridge and page errors');
  }finally{await p.close()}
}
async function denied(browser){
  const p=await fresh(browser);
  const invalid=['已隐藏','—','',null,'https://media.example.org/','media.example.org:443','media.example.org?token=x',
    'media.example.org\n','user@media.example.org','127.0.0.1','router.lan','localhost','test.local','example.-com',
    '.example.org','bad..example.org','test\u202e.example.org','a'.repeat(64)+'.example.org'];
  try{
    await deliver(p,[...invalid.map(host=>({...fixture,host})),{...fixture,network:'TCP\n'},fixture]);
    await p.locator(table+' .cn-pause').click();
    await reveal(p);
    const rejected=await p.evaluate(()=>{
      const rows=[...document.querySelectorAll('#connectionsPage tbody .cn-why')],visible=[];
      rows.forEach((row,i)=>{
        row.click();
        const panel=document.querySelector('.cn-detail[open]');
        if(!panel)throw Error('Missing detail '+i);
        if(panel.querySelector('.cn-lab-open'))visible.push(i);
        panel.querySelector('.cn-close').click();
      });
      return visible;
    });
    equal(rejected,[invalid.length+1],'only one unmodified public destination can be previewed');
    await p.locator(table+' .cn-shield').click();
    await select(p,invalid.length+1);
    equal(await p.locator(button).count(),0,'privacy mode has no entry');
    equal(await p.locator(detail).getByText(fixture.host).count(),0,'private detail hides host');
    await p.keyboard.press('Escape');await p.locator(table+' .cn-shield').click();
    equal(await p.locator(table+' .cn-show').getAttribute('aria-pressed'),'false','must explicitly reveal again');
    await flags(p,{ruleLab:false});await reveal(p);await select(p,invalid.length+1);
    equal(await p.locator(button).count(),0,'no lab without capability');
    equal(p.errors,[],'denied actions emit no errors');
  }finally{await p.close()}
}
async function noProcess(browser){
  const p=await fresh(browser,{width:1120,height:700});
  try{
    await p.emulateMedia({forcedColors:'active',reducedMotion:'reduce'});
    await deliver(p,[{...fixture,app:'C:\\Other\\Media Player.exe',network:'UDP'}],false);
    await reveal(p);await select(p);
    check((await p.locator(detail+' .cn-lab').innerText()).includes('只带入域名和协议'),'never repair basenames from paths');
    await capture(p,'contrast');
    await transition(p,'media.example.org UDP',true);
    await p.keyboard.press('Escape');
    equal(p.errors,[],'UDP preview, high contrast');
  }finally{await p.close()}
}
async function stale(browser){
  const p=await fresh(browser,{width:1120,height:700});
  try{
    await deliver(p);await p.locator(table+' .cn-pause').click();
    await reveal(p);await select(p);await p.locator(button).waitFor();
    // Synchronous state updates and detached button clicks exercise
    // invalidation before the next animation frame or keyboard event.
    const cases=await p.evaluate(()=>{
      const q=s=>document.querySelector(s),row=()=>q('#connectionsPage tbody .cn-why');
      const current=()=>q('.cn-detail[open] .cn-lab-open');
      const close=()=>q('.cn-detail[open] .cn-close')?.click();
      const reset=()=>{
        close();q('#connectionsPage .cn-reload').click();
        const m=qa.calls.filter(x=>x.action==='connections').at(-1);
        qa.send({type:'connectionRows',requestId:m.requestId,epoch:qa.s.epoch,rows:[{
          host:'media.example.org',app:'Media Player.exe',network:'TCP',started:Date.now()-5000,
          rule:'Domain',chain:'选择',up:1234,down:1256
        }]});
        if(q('#connectionsPage .cn-show').getAttribute('aria-pressed')!=='true')q('#connectionsPage .cn-show').click();
        row().click();
      };
      const cases=[],reject=(name,apply,restore)=>{
        const b=current();if(!b)throw Error('Missing entry before '+name);
        apply();b.click();
        if(current()||q('#pmRuleLab[open]')||q('#rlaTargets').value)throw Error('Stale entry accepted after '+name);
        cases.push(name);
        if(restore){restore();reset()}
      };
      const change=(key,value)=>{const old=qa.s[key];reject(key,()=>{qa.s[key]=value;qa.update()},()=>{qa.s[key]=old;qa.update()})};
      change('busy',true);change('operation','pick');change('pending',true);change('private',true);change('readOnly',true);
      change('changedProfile',true);change('mode','global');change('selected','另一条线路');
      reject('revision',()=>{qa.s.profiles[0].revision++;qa.update()},()=>{});
      reject('expiry',()=>qa.tick(40010),()=>qa.tick(-40010));
      reject('clock rollback',()=>qa.tick(-40010),()=>qa.tick(40010));
      reject('profile',()=>{qa.s.profileId=qa.s.profiles[1].id;qa.update()},()=>{qa.s.profileId=qa.s.profiles[0].id;qa.update()});
      reject('epoch',()=>{qa.s.epoch++;qa.update()});
      return cases;
    });
    equal(cases.length,13,'disallowed state changes and expired snapshots');
    equal(await p.evaluate(()=>qa.calls.filter(m=>m.type==='ruleLab'||m.action==='closeConnections').length),0,'stale click has no side effects');
    equal(p.errors,[],'no stale-click errors');
  }finally{await p.close()}
}
async function retired(browser){
  const p=await fresh(browser);
  try{
    // The reply belongs to the old rule set, even if both IDs and the
    // connection epoch still match by the time it reaches the WebView.
    await p.evaluate(()=>{qa.s.profiles[0].revision++;qa.update()});
    await deliver(p);await p.locator(table+' .cn-pause').click();
    await reveal(p);await select(p);
    equal(await p.locator(button).count(),0,'late data is ineligible');
    await p.keyboard.press('Escape');
    await p.locator(table+' .cn-reload').click();
    await deliver(p);await select(p);
    await p.locator(button).waitFor();
    const old=await p.locator(button).elementHandle();
    await flags(p,{ruleLab:false});
    equal(await p.locator(button).count(),0,'capability removal retires the open entry');
    await flags(p);await old.evaluate(node=>node.click());await old.dispose();
    equal(await p.locator(sheet).count(),0,'re-enabling does not revive a retired button');
    await p.keyboard.press('Escape');await select(p);
    await p.locator(button).waitFor();
    await flags(p,{hidden:true});
    equal(await p.locator(button).count(),0,'hidden window releases the entry');
    equal(await p.locator(input).inputValue(),'','no pending target to restore');
    equal(p.errors,[],'no late-reply errors');
  }finally{await p.close()}
}
(async()=>{
  const browser=await launch();
  try{
    await happy(browser,{width:1463,height:914},'light');
    await happy(browser,{width:760,height:510,dark:true},'narrow-dark');
    await denied(browser);
    await noProcess(browser);
    await stale(browser);
    await retired(browser);
    console.log('PASS connection to rule lab, '+checks+' assertions');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
