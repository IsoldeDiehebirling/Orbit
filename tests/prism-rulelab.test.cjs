'use strict';
// Isolated UI test. prism-host intercepts every URL and injects an in-memory
// WebView bridge. No controller, tracer or user's subscription is opened.
const {launch,open,click,assert,path,fs}=require('./prism-host.cjs');
const shots=process.argv.includes('--shots'),out=path.resolve(__dirname,'../build/qa-rulelab60');
if(shots)fs.mkdirSync(out,{recursive:true});
let checks=0;
const ok=(v,msg)=>{assert.ok(v,msg);checks++};
const eq=(v,w,msg)=>{assert.deepEqual(v,w,msg);checks++};
const sheet='#pmRuleLab',field='#rlaTargets',draft='#rlaDraft',row='.rla-row';
const send=(p,message)=>p.evaluate(m=>qa.send(m),message);
const windowState=(p,patch={})=>send(p,{type:'windowState',ruleLab:true,hidden:false,compact:false,fullscreen:false,...patch});
const request=(p)=>p.evaluate(()=>qa.calls.filter(a=>a.type==='ruleLab').at(-1));
const total=(p)=>p.evaluate(()=>qa.calls.filter(a=>a.type==='ruleLab').length);
const show=async p=>{
  // Leaving the host fullscreen view brings the user back to Overview.
  if(!await p.locator('#o5prism [data-act=ruleLab]:visible').count())await click(p,'settings');
  await click(p,'ruleLab');await p.waitForSelector(sheet+'[open]');
};
const settle=async p=>p.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(()=>resolve()))));
const shot=async(p,name)=>{
  if(!shots)return;
  await p.waitForTimeout(220);await p.screenshot({path:path.join(out,'ui-'+name+'.png'),animations:'disabled'});
};
async function setup(b,opts={}){
  const p=await open(b,{mode:'rule',count:12,width:1120,height:700,...opts});
  await p.evaluate(()=>{
    qa.s.profiles[0]&&(qa.s.profiles[0].useProvider=true);qa.s.applied.useProvider=true;
    qa.update();
  });
  await windowState(p);
  await click(p,'settings');await show(p);
  return p;
}
async function trigger(p){
  const n=await total(p);await p.locator('#rlaRun').click();
  const q=await request(p);eq(await total(p),n+1,'one request');eq(q.action,'run');return q;
}
const d=(kind,source,match,target='',fallback=false)=>({kind,source,match,target,fallback,certain:kind!=='unknown'});
const direction=d('direct','builtin','内置 · 本地及私有地址');
const policy=d('policy','subscription','订阅第 12 条 · 域名后缀','日常线路');
const local=d('proxy','local','第 3 行 · 精确域名');
const fallback=d('direct','subscription','订阅第 27 条 · 兜底规则','',true);
const uncertain=d('unknown','subscription','订阅第 5 条 · 进程名 · 缺少匹配信息');
const defaultRoute=d('proxy','default','默认策略','',true);
function answer(q,patch={}){
  const {requestId,epoch,id,revision,mode,running,compare}=q;
  const source=q.targets.split('\n').map((s,i)=>s.trim()?i+1:0).filter(Boolean);
  const rows=source.map((line,i)=>{
    const before=[policy,local,direction,fallback][i]||defaultRoute;
    const after=compare?[d('direct','draft','第 1 行 · 域名后缀'),d('reject','draft','第 2 行 · 域名后缀')][i]||before:null;
    return {line,error:'',before,after,covered:i===1?d('policy','subscription','订阅第 14 条 · 目标端口','流媒体'):null,
      change:!compare?'':i<2?'changed':'same'};
  });
  return {type:'ruleLabResult',requestId,epoch,id,revision,mode,running,compare,error:'',line:0,provider:true,rows,...patch};
}
async function exercise(b){
  const p=await setup(b);
  try{
    const target=p.locator(field),rules=p.locator(draft),count=()=>p.locator(row).count();
    eq(await p.evaluate(()=>document.activeElement.id),'rlaTargets','focus');
    eq(await total(p),0,'never auto-runs');
    ok(await p.locator('#rlaRun').isDisabled(),'empty disabled');
    ok(await p.locator('#rlaSource').innerText()==='生效中','applied');
    eq(await p.locator('#rlaProfile').isVisible(),false,'live profile locked');
    await shot(p,'empty');
    await p.locator('#rlaPreset').click();
    eq(await total(p),0,'preset must wait for explicit run');
    eq((await target.inputValue()).split('\n').length,6,'six exact hosts');
    ok((await rules.inputValue()).includes('DOMAIN,raw.githubusercontent.com,FALLBACK-PROXY'),'official feed');
    ok((await rules.inputValue()).includes('DOMAIN,release-assets.githubusercontent.com,FALLBACK-PROXY'),'release redirects');
    ok((await p.locator('#rlaGuide').innerText()).includes('MATCH,DIRECT'),'does not supersede explicit rules');
    ok(!await p.locator('#rlaPreset').count(),'do not overwrite an existing draft');
    await shot(p,'fallback');
    await p.locator('#rlaClear').click();await p.locator('#rlaPreview').click();
    await p.locator('#rlaHelp').click();
    ok(await p.locator('#rlaTips').isVisible(),'syntax guide opens');
    ok((await p.locator('#rlaTips').innerText()).includes('REJECT-DROP'),'guide includes supported actions');
    await shot(p,'guide');
    await p.keyboard.press('Escape');
    ok(await p.locator(sheet).isVisible()&&!await p.locator('#rlaTips').isVisible(),'escape closes guide first');
    eq(await p.evaluate(()=>document.activeElement.id),'rlaHelp','guide focus restored');
    await p.locator('#rlaExample').click();
    eq((await target.inputValue()).split('\n').length,4,'four examples');
    eq(await total(p),0,'examples are local');
    await p.keyboard.press('Control+Enter');
    let q=await request(p);
    eq(Object.keys(q).sort(),['type','requestId','epoch','id','revision','mode','running','targets','compare','draft','action'].sort(),'exact schema');
    eq([q.action,q.epoch,q.mode,q.running,q.id,q.revision,q.compare,q.draft],['run',1,'rule',true,'qa0',113,false,'']);
    ok(q.targets.includes('[2001:db8::1]:53 UDP')&&q.targets.includes('TCP browser.exe'),'port, process and IPv6');
    for(const patch of [{requestId:q.requestId+1},{epoch:0},{mode:'direct'},{id:'qa1'},{revision:0},{running:false},{compare:true}]){
      await send(p,answer(q,patch));eq(await count(),0,'ignore foreign reply');
    }
    await send(p,answer(q));
    eq(await count(),4,'all rows');
    ok((await p.locator('#rlaResults').innerText()).includes('若无本地规则'),'precedence explanation');
    await shot(p,'batch');
    await p.locator('.rla-pick').nth(1).click();
    eq(await target.evaluate(el=>el.value.slice(el.selectionStart,el.selectionEnd)),'media.example.org:443 UDP','jump to source line');
    await p.locator('#rlaCompare').click();eq(await count(),0);
    await p.locator('#rlaRun').click();eq(await total(p),1,'blank overlay rejected in rule mode');
    ok((await p.locator('#rlaResults').innerText()).includes('请输入临时规则'),'draft tip');
    await rules.fill('# only a comment');await p.keyboard.press('Control+Enter');eq(await total(p),1,'comments ignored');
    await rules.fill('');
    await p.locator('#rlaRuleExample').click();q=await trigger(p);
    ok(q.compare&&q.draft.includes('example.com DIRECT')&&q.draft.includes('REJECT'),'trial text');
    await send(p,answer(q));eq(await p.locator('[data-change=changed]').count(),2,'changes');
    await shot(p,'comparison');
    await p.locator('#rlaFilter').click();eq(await count(),2,'only changed');
    eq(await p.locator('#rlaFilter').getAttribute('aria-pressed'),'true');
    await p.locator('#rlaFilter').click();eq(await count(),4);
    await p.locator('#rlaRuleExample').click();eq(await rules.inputValue(),'');ok((await target.inputValue()).length>0,'clear one editor');
    await rules.fill('example.org DIRECT\nbad rule');q=await trigger(p);
    await send(p,answer(q,{error:'draft',line:2,rows:null,provider:false}));
    eq(await rules.evaluate(el=>el.value.slice(el.selectionStart,el.selectionEnd)),'bad rule','select draft error');
    await rules.fill('example.org DIRECT');q=await trigger(p);
    const r=answer(q);
    r.rows[0]={...r.rows[0],before:uncertain,change:'unknown'};
    r.rows[1]={...r.rows[1],after:d('proxy','draft','第 2 行 · 域名后缀'),change:'basis'};
    r.rows[2]={line:3,error:'host',before:null,after:null,covered:null,change:''};
    r.rows[3]={...r.rows[3],before:d('policy','subscription','订阅第 3 条 · 目标端口','<img src=bad>'),change:'changed'};
    await send(p,r);
    eq(await p.locator('.rla-row img').count(),0,'safe text nodes');
    eq(await p.locator('.rla-row[data-change=changed]').count(),1,'unknown, basis and bad rows excluded');
    ok((await p.locator('#rlaStats').innerText()).includes('1 待确认'),'unknown shown');
    ok((await p.locator('#rlaResults').innerText()).includes('可补充进程名')&&await p.locator('.rla-advice').count()===1,'metadata guidance');
    await p.locator('#rlaPreview').click();q=await trigger(p);eq(q.draft,'','hidden draft never sent');
    const broken=answer(q);broken.rows[1].line=1;await send(p,broken);
    eq(await count(),0,'bad order');ok((await p.locator('#rlaResults').innerText()).includes('结果不完整'),'bad result');
    q=await trigger(p);
    const defaultCovered=answer(q);defaultCovered.rows[1].covered=defaultRoute;
    await send(p,defaultCovered);
    eq(await p.locator('.rla-covered').innerText(),'若无本地规则，将使用默认代理。','fallback explanation');
    await p.locator('#rlaClear').click();eq(await target.inputValue(),'');eq(await rules.inputValue(),'');
    for(const value of ['https://private.invalid/?token=secret','user:pass@example.org','C:\\secret\\test.exe','demo.test UDP \u202Efoo.exe',
      Array(17).fill('example.org').join('\n'),'\n'.repeat(32)+'example.org']){
      const n=await total(p);await target.fill(value);await p.keyboard.press('Control+Enter');eq(await total(p),n,'reject sensitive/oversized input');
    }
    await target.fill('example.org');await p.locator('#rlaCompare').click();
    await rules.fill('\n'.repeat(64)+'example.com REJECT');
    const n=await total(p);await p.keyboard.press('Control+Enter');eq(await total(p),n,'draft line limit');
    await p.locator('#rlaClear').click();await p.locator('#rlaPreview').click();
    await target.fill('private-lab.example.org:443 TCP browser.exe');
    q=await trigger(p);await target.fill('other.test');eq(await request(p),{type:'ruleLab',action:'cancel',requestId:q.requestId,epoch:q.epoch},'edit cancels');
    await send(p,answer(q));eq(await count(),0,'late after editing');
    q=await trigger(p);await p.locator('#rlaRun').click();eq((await request(p)).action,'cancel','explicit stop');
    await send(p,answer(q));eq(await count(),0);
    await p.evaluate(()=>{
      const original=window.setTimeout.bind(window);
      window.setTimeout=(fn,ms,...args)=>{
        if(ms!==15500)return original(fn,ms,...args);
        window.setTimeout=original;window.qa.expireLab=fn;return original(()=>{},15500);
      };
    });
    q=await trigger(p);await p.evaluate(()=>qa.expireLab());
    eq((await request(p)).action,'cancel','watchdog cancels');
    ok((await p.locator('#rlaResults').innerText()).includes('超时'),'timeout message');
    await send(p,answer(q));eq(await count(),0,'late after watchdog');
    q=await trigger(p);await p.evaluate(()=>{qa.s.profiles[0].revision++;qa.update()});await settle(p);
    eq((await request(p)).action,'cancel','revision invalidates');
    await send(p,answer(q));eq(await count(),0);
    await p.evaluate(()=>{qa.s.pending=true;qa.s.changedProfile=true;qa.s.profiles[0].useProvider=false;qa.update()});await settle(p);
    ok(await p.locator('#rlaPending').isVisible(),'pending changes called out');
    q=await trigger(p);await send(p,answer(q));eq(await count(),1,'applied provider differs from saved');
    await p.evaluate(()=>{qa.s.busy=true;qa.update()});await settle(p);
    ok(await p.locator('#rlaRun').isDisabled(),'busy disabled');eq(await count(),0);
    await p.evaluate(()=>{qa.s.busy=false;qa.update()});await settle(p);
    q=await trigger(p);await p.keyboard.press('Escape');eq((await request(p)).action,'cancel','escape cancels');
    eq(await p.locator(sheet).isVisible(),false);eq(await target.inputValue(),'');eq(await rules.inputValue(),'');
    eq(await p.evaluate(()=>document.activeElement.dataset.act),'ruleLab','restore focus');
    await send(p,answer(q));eq(await count(),0);
    const stores=await p.evaluate(()=>[JSON.stringify(localStorage),JSON.stringify(sessionStorage),document.querySelector('#pmRuleLab').textContent]);
    ok(stores.every(x=>!x.includes('private-lab')&&!x.includes('browser.exe')&&!x.includes('other.test')),'no persisted targets');
    const mutations=await p.evaluate(()=>qa.calls.filter(x=>x.type==='client'&&['mode','start','stop','network','import','pick','preview','connections','routeBook','edit'].includes(x.action)));
    eq(mutations,[],'no other commands');eq(p.errors,[]);
  }finally{await p.close()}
}
async function presetReview(b){
  const p=await setup(b);
  try{
    await p.locator('#rlaPreset').click();
    for(const [leaf,expected] of [['Tokyo','所选主线'],['DIRECT','请先选择代理节点'],['','主线待确认']]){
      await p.evaluate(leaf=>{qa.s.route=leaf?[leaf]:[];qa.update()},leaf);await settle(p);
      const q=await trigger(p),reply=answer(q);
      reply.rows=reply.rows.map(r=>({...r,before:fallback,covered:null,after:d('proxy','draft','第 '+r.line+' 行 · 精确域名 · 兜底代理'),change:'changed'}));
      await send(p,reply);await settle(p);
      eq(await p.locator(row).first().locator('.rla-value').last().innerText(),expected,'reflect actual main selector');
      eq(await p.locator(row+'[data-change=changed]').count(),leaf==='Tokyo'?6:0,'never count an unconfirmed destination as a route change');
      if(leaf==='Tokyo')await shot(p,'fallback-preview');
    }
    eq(p.errors,[],'preset preview');
  }finally{await p.close()}
}
async function stopped(b){
  const p=await setup(b,{state:'idle',mode:'global',dark:true});
  try{
    const selector=p.locator('#rlaProfile');
    ok(await selector.isVisible(),'saved configuration picker');
    await selector.selectOption('qa1');
    await p.locator(field).fill('example.org\n\n192.168.3.4');
    await p.locator('#rlaCompare').click();
    const q=await trigger(p);
    eq([q.running,q.id,q.revision,q.mode,q.compare,q.draft],[false,'qa1',114,'global',true,''],'saved baseline');
    const reply=answer(q,{provider:false});
    const global=d('proxy','mode','全局模式 · 跳过分流规则');
    reply.rows[0]={line:1,before:global,after:defaultRoute,covered:null,error:'',change:'basis'};
    reply.rows[1]={line:3,before:global,after:direction,covered:null,error:'',change:'changed'};
    await send(p,reply);
    eq(await p.locator(row).count(),2);eq(await p.locator(row).nth(1).getAttribute('data-line'),'3','physical line');
    ok((await p.locator('#rlaResults').innerText()).includes('全局代理'),'non-rule simulated');
    await shot(p,'saved-dark');
    await selector.selectOption('qa0');eq(await p.locator(row).count(),0,'profile invalidation');
    await p.evaluate(()=>{qa.s.profiles=[];qa.update()});await settle(p);
    ok(await p.locator('#rlaRun').isDisabled(),'no profile disabled');
    ok((await p.locator('#rlaResults').innerText()).includes('订阅'),'empty library path');
    eq(p.errors,[]);
  }finally{await p.close()}
}
async function lifecycle(b){
  const p=await setup(b);
  try{
    for(const patch of [{hidden:true},{fullscreen:true},{ruleLab:false}]){
      await p.locator(field).fill('example.org');const q=await trigger(p);
      await windowState(p,patch);await settle(p);
      eq(await p.locator(sheet).isVisible(),false,'native lifecycle closes');
      eq((await request(p)).action,'cancel');eq(await p.locator(field).inputValue(),'');
      await windowState(p);await settle(p);await show(p);await send(p,answer(q));eq(await p.locator(row).count(),0);
    }
    for(const key of ['readOnly','private','testing','runtimeMissing','libraryClosed','parallel']){
      await p.locator(field).fill('example.test');
      await p.evaluate(k=>{qa.s[k]=true;qa.update()},key);await settle(p);
      eq(await p.locator(sheet).isVisible(),false,'close on '+key);
      eq(await p.locator(field).inputValue(),'','discard on '+key);
      await p.evaluate(k=>{qa.s[k]=false;qa.update()},key);await settle(p);
      if(key!=='parallel')await show(p);
    }
    eq(p.errors,[]);
  }finally{await p.close()}
}
async function geometry(p,name){
  const data=await p.evaluate(()=>{
    const panel=document.querySelector('#pmRuleLab'),rect=panel.getBoundingClientRect();
    const report=[];
    if(!panel.open||rect.left<0||rect.top<0||rect.right>innerWidth+.1||rect.bottom>innerHeight+.1)report.push('bounds');
    const parts=panel.querySelectorAll('.rla-body,.rla-inputs,.rla-output,.rla-context,.rla-head,.rla-bar,.rla-foot,.rla-flow,.rla-row,.rla-field,#rlaResults,.rla-row-head,.rla-direction,.rla-pick');
    for(const el of [panel,...parts]){
      if(!el.clientWidth)continue;
      if(el.scrollWidth>el.clientWidth+2)report.push('width '+(el.id||el.className)+' '+el.scrollWidth+'/'+el.clientWidth);
      if(el===panel&&el.scrollHeight>el.clientHeight+1)report.push('height');
    }
    for(const el of panel.querySelectorAll('button:enabled:not([hidden]),textarea')){
      if(!el.clientWidth)continue;
      const r=el.getBoundingClientRect();
      if(r.width<16||r.height<18)report.push('too small '+(el.id||el.className));
    }
    return {report,fields:[...panel.querySelectorAll('textarea')].map(x=>x.clientHeight)};
  });
  eq(data.report,[],name+' '+JSON.stringify(data.fields));
}
async function appearance(b,dark){
  const p=await setup(b,{dark,dpr:dark?1.5:1});
  try{
    await p.locator('#rlaExample').click();await p.locator('#rlaCompare').click();await p.locator('#rlaRuleExample').click();
    let q=await trigger(p);await send(p,answer(q));
    for(const [width,height] of [[1463,914],[1120,700],[900,600],[760,510],[700,455],[680,440],[540,700],[390,750],[350,510]]){
      await p.setViewportSize({width,height});await settle(p);
      const name=(dark?'dark':'light')+'-'+width+'x'+height;
      await geometry(p,name);
      if([1463,760,390].includes(width))await shot(p,name);
    }
    await p.setViewportSize({width:760,height:510});
    await p.evaluate(()=>{qa.s.profiles[0].name='超长名称'.repeat(16);qa.s.pending=true;qa.update()});await settle(p);
    await p.locator(field).fill(Array.from({length:16},(_,i)=>('a'.repeat(57)+'.').repeat(3)+'example.org:443 TCP '+('p'.repeat(75))+i+'.exe').join('\n'));
    q=await trigger(p);
    const response=answer(q);
    response.rows[0].before=d('policy','subscription','订阅第 1 条 · '+'子规则第 18 条 · '.repeat(7)+'复合条件','X'.repeat(160));
    response.rows[3]={line:4,before:null,after:null,covered:null,error:'host',change:''};
    response.rows[4].before=uncertain;response.rows[4].change='unknown';
    await send(p,response);
    eq(await p.locator(row).count(),16,'16 large rows');await geometry(p,'large strings');
    await p.emulateMedia({forcedColors:'active',reducedMotion:'reduce'});await settle(p);
    await geometry(p,'forced colors');
    eq(await p.locator(sheet).evaluate(el=>getComputedStyle(el).animationName),'none','reduced motion');
    await shot(p,(dark?'night':'day')+'-forced');
    await p.locator('#rlaClose').click();eq(await p.locator(sheet).isVisible(),false);
    eq(p.errors,[]);
  }finally{await p.close()}
}
(async()=>{
  const b=await launch();
  try{
    for(const [name,test] of [['Usage',exercise],['Preset',presetReview],['Saved profiles',stopped],['Lifecycle',lifecycle],
      ['Light layouts',b=>appearance(b,false)],['Dark layouts',b=>appearance(b,true)]]){
      const previous=checks;await test(b);console.log(name+' PASS '+(checks-previous));
    }
    console.log('PASS '+checks+' PrismRuleLab checks');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
