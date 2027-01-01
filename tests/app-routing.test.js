'use strict';
// Synthetic WebView messages through the repository's URL-intercepted prism host.
// No native command or real application is launched, and probe never sends traffic.
const {launch,open,click,assert,shot}=require('./prism-host.cjs');
function fixture(){
  const raw=window.chrome.webview.postMessage.bind(window.chrome.webview);
  const empty={mode:'base',exit:'auto',route:'',ip:'',country:''};
  const examples=['Claude','GitHub Desktop','Google Chrome','Telegram','WeChat','Visual Studio Code','Steam','星轨辅助程序','程序 <b> 不允许标记','Photoshop','临时浏览器','Windows 系统进程'];
  const inventory=examples.map((name,i)=>({
    id:String(i+1),name,exe:name.replaceAll(' ','')+'.exe',icon:'',managed:i!==11,helper:i===7,running:i<4,
    recommended:i===0||i===1?{...empty,mode:'global',exit:'stable'}:[2,3,4,5,6].includes(i)?{...empty,mode:'rule'}:empty
  }));
  const overrides=new Map([['4',{...empty,mode:'global',exit:'region',country:'US'}]]);
  const q=window.arFixture={enabled:true,revision:0,ready:true,groups:[],hold:false,requests:[],reads:[],inventory};
  const routes=[{id:'us1',name:'圣何塞 01',profile:'订阅 A',current:true},{id:'us2',name:'日本 02',profile:'订阅 B'},
     ...Array.from({length:20},(_,i)=>({id:'o'+i,name:'测试线路 '+i,profile:'订阅 B'}))];
  function send(requestId,details){
    const items=inventory.map(v=>{
      const group=q.groups.find(g=>g.ids.includes(v.id));
      return {...v,custom:overrides.has(v.id),group:group?.id||'',
      policy:overrides.get(v.id)||group?.policy||(q.enabled?v.recommended:empty)};
    });
    qa.send({type:'appRouting',requestId,ok:true,ready:q.ready,revision:q.revision,
      scope:'仅对可识别且经星轨的新连接生效。绕过星轨的连接不在保护范围内。',
      items,enabled:q.enabled,groups:q.groups,routes,...details});
  }
  q.send=send;
  window.chrome.webview.postMessage=m=>{
    if(m.type!=='appRouting'){raw(m);return}
    if(m.action==='diagnostics'){q.reads.push(structuredClone(m));return}
    q.requests.push(structuredClone(m));
    if(q.hold)return;
    let out={};
    if(m.action!=='list'&&m.revision!==q.revision)out={ok:false,message:'过期'};
    else switch(m.action){
      case 'scan': break;
      case 'list': break;
      case 'add':inventory.push({id:'99',name:'便携程序',exe:'demo.exe',managed:true,recommended:empty});break;
      case 'save': for(const id of m.ids)overrides.set(id,m.policy);q.revision++;break;
      case 'reset':for(const id of m.ids)overrides.delete(id);q.revision++;break;
      case 'recommend':q.enabled=m.enabled;q.revision++;break;
      case 'group':q.groups=q.groups.filter(g=>g.id!==m.id);
        q.groups.push({name:m.name,id:m.id||'g'+q.revision,policy:m.policy,ids:m.ids});q.revision++;break;
      case 'removeGroup':q.groups=q.groups.filter(g=>g.id!==m.id);q.revision++;break;
      case 'probe':out={probe:{ip:'203.0.113.9',country:'US',route:m.route}};break;
      default: throw Error('Unknown fake message');
    }
    queueMicrotask(()=>send(m.requestId,out));
  };
}
(async()=>{
 const browser=await launch();
 try{
   const p=await open(browser,{write:true,freeze:true,timeout:4500,width:1260,height:811});
   const sheet=p.locator('#appRouting'),q=s=>sheet.locator(s),btn=s=>sheet.getByRole('button',{name:s,exact:true}),item=s=>q('.ar-item').filter({hasText:s}).first();
   const last=()=>p.evaluate(()=>arFixture.requests.at(-1));
   const toggle=q('.ar-toggle'),save=btn('保存'),route=q('#ar-route'),exit=q('#ar-exit'),back=btn('返回列表');
   await p.evaluate(fixture);
   await click(p,'settings');await click(p,'appRouting');await sheet.waitFor();
   await item('Claude').waitFor();
   assert.equal(await q('.ar-item').count(),11);
   assert.equal(await q('.ar-list b').count(),0);
   assert.equal(await toggle.getAttribute('aria-checked'),'true');
   assert.ok(await item('Claude').getByText('稳定优先').isVisible());
   assert.equal(await q('.ar-item .ar-dot').count(),4);
   await shot(p,'app-routing-list');
   await btn('重新扫描应用').click();
   assert.equal((await last()).action,'scan');
   await toggle.click();
   assert.equal((await last()).enabled,false);
   assert.ok(await item('Telegram').getByText('全局代理').isVisible());
   assert.ok(await item('Claude').getByText('跟随默认').isVisible());
   await toggle.click();await btn('开启推荐').waitFor();
   assert.equal((await last()).enabled,false);
   await btn('开启推荐').click();
   await btn('显示辅助程序').click();assert.equal(await q('.ar-item').count(),12);
   await btn('收起辅助程序').click();
   await btn('运行中').click();assert.equal(await q('.ar-item').count(),4);
   await btn('独立出口').click();assert.equal(await q('.ar-item').count(),3);
   await btn('已自定义').click();assert.equal(await q('.ar-item').count(),1);
   await btn('全部').click();await p.keyboard.press('Control+f');
   await p.keyboard.type('gith');assert.equal(await q('.ar-item').count(),1);
   await p.keyboard.press('Escape');assert.equal(await q('.ar-item').count(),11);
   await item('Claude').click();await exit.selectOption('ip');
   assert.ok(await save.isDisabled());
   await route.selectOption('us1');assert.ok(await save.isDisabled());
   await btn('检测并填入').click();assert.equal(await q('#ar-ip').inputValue(),'203.0.113.9');
   assert.equal((await last()).route,'us1');
   assert.equal(await q('#ar-ip').getAttribute('type'),'password');
   await btn('显示').click();assert.equal(await q('#ar-ip').getAttribute('type'),'text');
   await btn('隐藏').click();
   await shot(p,'app-routing-fixed');
   await save.click();
   assert.deepEqual((await last()).policy,{mode:'global',exit:'ip',route:'us1',ip:'203.0.113.9',country:''});
   // A failed target dial must not be mistaken for address drift. All records
   // below are synthetic and contain no real addresses or application data.
   async function state(status,lastIssue){
     await p.evaluate(({status,lastIssue})=>{
       Object.assign(arFixture.inventory[0],{status,lastIssue});
     },{status,lastIssue});
     await btn('重新扫描应用').click();
   }
   const reason='出口核验超时，已拦截',failure={reason,ageSeconds:22,elapsedMs:6200};
   const result=q('.ar-status'),history=q('.ar-history');
   await state(reason,failure);
   assert.equal(await item('Claude').locator('.ar-result').getAttribute('data-tone'),'retry');
   await sizes('status list');await shot(p,'app-routing-status-list');
   await item('Claude').click();
   assert.match(await result.innerText(),/无法判断出口是否变化/);
   assert.match(await history.innerText(),/6\.2 秒/);
   assert.equal((await result.innerText()).split(reason).length,2);
   assert.equal(await q('#ar-ip').getAttribute('type'),'password');
   assert.ok(!(await sheet.innerText()).includes('203.0.113.9'));
   await sizes('status details');await shot(p,'app-routing-timeout');await back.click();
   await state('上次连接验证通过',failure);await item('Claude').click();
   assert.equal(await result.getAttribute('data-tone'),'ok');
   assert.match(await history.innerText(),/最近异常.*出口核验超时，已拦截.*6\.2 秒/);
   await shot(p,'app-routing-recovered');
   await route.selectOption('us2');assert.equal(await result.count(),0);
   await back.click();await back.click();
   await state('上次连接验证通过',{...failure,ageSeconds:598});await item('Claude').click();
   assert.equal(await history.count(),1);
   await history.waitFor({state:'detached'});
   assert.equal(await result.getAttribute('data-tone'),'ok');await back.click();
   await state(reason,{...failure,ageSeconds:599});
   await item('Claude').getByText('等待新连接').waitFor();
   assert.doesNotMatch(await item('Claude').innerHTML(),/出口核验超时/);
   await state(reason,{...failure,ageSeconds:598});
   await item('Claude').click();await history.waitFor({state:'detached'});
   assert.match(await result.innerText(),/等待新连接/);await back.click();
   await state(reason,{...failure,ageSeconds:598});await item('Claude').click();
   await q('#ar-ip').fill('203.0.113.11');await p.waitForTimeout(2050);
   assert.equal(await result.count(),0);
   assert.equal(await q('#ar-ip').inputValue(),'203.0.113.11');
   assert.equal(await p.evaluate(()=>document.activeElement?.id),'ar-ip');
   await back.click();await back.click();
   for(const [current,tone,help] of [
     ['出口 IP 不匹配，已拦截','blocked','绑定的 IP 不同'],
     ['出口核验繁忙，已拦截','retry','无需更改绑定'],
     ['出口核验失败，已拦截','retry','未能核实出口'],
     ['出口核验已失效，已拦截','retry','新连接会重新核验'],
     ['出口通过，目标连接失败','retry','目标服务'],
     ['出口通过，目标连接超时','retry','目标服务'],
     ['线路不可用','retry','所选线路'],
     ['连接条件已变化','retry','重新连接'],
     ['已拦截未验证连接','retry','具体原因未知']
   ]){
     await state(current,{...failure,reason:current,elapsedMs:98});
     await item('Claude').click();
     assert.equal(await result.getAttribute('data-tone'),tone);
     assert.ok((await result.innerText()).includes(help));
     assert.match(await history.innerText(),/98 毫秒/);
     if(tone==='retry')assert.doesNotMatch(await result.innerText(),/不匹配/);
     await back.click();
   }
   const secret='https://example.invalid/private/203.0.113.9';
   for(const issue of [{...failure,ageSeconds:601},{...failure,elapsedMs:-1},{...failure,elapsedMs:secret},{...failure,reason:secret}]){
     await state(secret,issue);
     assert.ok(!(await sheet.innerHTML()).includes(secret));
     await item('Claude').click();
     assert.equal(await history.count(),0);assert.ok(!(await sheet.innerHTML()).includes(secret));
     await back.click();
   }
   // An actual four-second status read recovers an open editor without replacing
   // the form. Capture only the diagnostics interval for the remaining race tests.
   const ok='上次连接验证通过';
   const row={id:'1',status:ok,lastIssue:failure};
   const reply=(req,out={})=>p.evaluate(({req,out,row})=>qa.send({
     type:'appRouting',ok:true,requestId:req.requestId,revision:req.revision,diagnostics:[row],...out
   }),{req,out,row});
   await state(reason,failure);await p.setViewportSize({width:820,height:530});
   const normal=await last(),start=await p.evaluate(()=>arFixture.reads.length);
   await item('Claude').click();
   const before=await p.evaluate(()=>{
     const field=document.querySelector('#ar-ip'),sheet=document.querySelector('.ar-editor');
     field.focus();field.setSelectionRange(1,3);sheet.scrollTop=38;return sheet.scrollTop;
   });
   await p.waitForFunction(n=>arFixture.reads.length>n,start,{timeout:8500});
   const real=await p.evaluate(()=>arFixture.reads.at(-1));
   assert.deepEqual(Object.keys(real).sort(),['action','requestId','revision','type']);
   assert.equal(real.action,'diagnostics');assert.deepEqual(await last(),normal);
   assert.equal(await sheet.getAttribute('aria-busy'),'false');
   await reply(real);
   assert.equal(await result.getAttribute('data-tone'),'ok');
   assert.deepEqual(await p.evaluate(()=>[document.activeElement.id,document.activeElement.selectionStart,
     document.activeElement.selectionEnd,document.querySelector('.ar-editor').scrollTop]),['ar-ip',1,3,before]);
   assert.match(await history.innerText(),/出口核验超时/);
   await p.evaluate(()=>{
     const start=window.setInterval,stop=window.clearInterval,timers=new Map();
     let id=-1;
     window.setInterval=(fn,ms,...args)=>{
       if(ms!==4000||fn.name!=='refresh')return start(fn,ms,...args);
       timers.set(--id,fn);return id;
     };
     window.clearInterval=handle=>{if(!timers.delete(handle))stop(handle)};
     arFixture.next=()=>{
       const count=arFixture.reads.length;
       for(const fn of timers.values())fn();
       return arFixture.reads.length===count?null:arFixture.reads.at(-1);
     };
     arFixture.unhook=()=>{window.setInterval=start;window.clearInterval=stop;timers.clear()};
   });
   const tick=()=>p.evaluate(()=>arFixture.next());
   await back.click();
   const listing=q('.ar-list'),filter=q('input[aria-label=搜索应用或程序]');
   await filter.focus();await listing.evaluate(el=>{el.scrollTop=84});
   const position=await listing.evaluate(el=>el.scrollTop);
   const listRead=await tick();assert.ok(listRead);assert.equal(await tick(),null);
   await reply(listRead,{diagnostics:[
     {...row,status:reason},{id:'4',status:'出口地区不匹配，已拦截'},
     {id:'2',status:reason},{id:'foreign',status:reason}
   ]});
   assert.equal(await listing.evaluate(el=>el.scrollTop),position);
   assert.ok(await filter.evaluate(el=>el===document.activeElement));
   assert.match(await item('Telegram').innerText(),/出口地区不匹配/);
   assert.doesNotMatch(await item('GitHub').innerText(),/出口核验/);
   await item('Claude').click();
   for(const invalid of [{revision:listRead.revision-1},{ok:false,message:secret},
     {diagnostics:[{...row,status:secret}]},{diagnostics:[{...row,lastIssue:{...failure,reason:secret}}]}]){
     const stale=await tick();assert.ok(stale);await reply(stale,invalid);
     assert.equal(await result.getAttribute('data-tone'),'retry');
     assert.ok(!(await sheet.innerHTML()).includes(secret));
   }
   const expired=await tick();await p.waitForTimeout(4060);await reply(expired);
   assert.equal(await result.getAttribute('data-tone'),'retry');
   const afterEdit=await tick();await q('#ar-ip').fill('203.0.113.17');await reply(afterEdit);
   assert.equal(await result.count(),0);assert.equal(await tick(),null);
   assert.equal(await q('#ar-ip').inputValue(),'203.0.113.17');
   await back.click();await back.click();await filter.fill('gith');assert.equal(await tick(),null);
   await filter.fill('');
   const afterClose=await tick();await btn('关闭应用分流').click();assert.equal(await tick(),null);
   await click(p,'appRouting');await item('Claude').waitFor();await reply(afterClose);
   assert.match(await item('Claude').innerText(),/出口核验超时/);
   const afterCommand=await tick();await p.evaluate(()=>{arFixture.hold=true});
   await btn('重新扫描应用').click();await reply(afterCommand);assert.equal(await tick(),null);
   assert.equal(await sheet.getAttribute('aria-busy'),'true');
   await p.evaluate(()=>{arFixture.hold=false;arFixture.send(arFixture.requests.at(-1).requestId,{})});
   assert.match(await item('Claude').innerText(),/出口核验超时/);
   await p.setViewportSize({width:1440,height:900});
   await state('',null);
   await item('Claude').click();await btn('恢复官方推荐').click();await btn('确认恢复').click();
   assert.equal((await last()).action,'reset');
   await item('GitHub').click();await exit.selectOption('region');assert.ok(await save.isDisabled());
   await q('#ar-country').selectOption('JP');await save.click();
   assert.equal((await last()).policy.country,'JP');
   await item('GitHub').click();await exit.selectOption('node');await route.selectOption('us2');await save.click();
   assert.deepEqual((await last()).policy,{mode:'global',exit:'node',route:'us2',ip:'',country:''});
   await item('GitHub').click();await btn('直接连接').click();await save.click();await btn('确认直连').click();
   assert.equal((await last()).policy.mode,'direct');
   await item('GitHub').click();await btn('暂停联网').click();await save.click();await btn('确认暂停').click();
   assert.equal((await last()).policy.mode,'pause');
   await btn('添加应用').click();assert.ok(await q('.ar-identity').filter({hasText:'便携程序'}).isVisible());
   await back.click();
   await btn('多选').click();await item('Claude').click();await item('WeChat').click();
   await btn('批量设置').click();assert.ok(await save.isDisabled());
   await btn('规则分流').click();await save.click();
   assert.deepEqual((await last()).ids,['1','5']);assert.equal((await last()).policy.mode,'rule');
   await btn('应用组').click();await btn('新建应用组').first().click();
   await q('input[aria-label=应用组名称]').fill('创作工具');
   await q('.ar-person').filter({hasText:'Chrome'}).click();
   await q('.ar-person').filter({hasText:'Visual Studio'}).click();
   await btn('全局代理').click();await exit.selectOption('stable');await btn('创建应用组').click();
   assert.deepEqual((await last()).ids,['3','6']);
   await btn('全部').click();
   await p.evaluate(()=>{
     arFixture.groups[0].policy.exit='region';arFixture.groups[0].policy.country='US';
     for(const i of [2,5])arFixture.inventory[i].status='出口地区不匹配，已拦截';
   });
   await btn('重新扫描应用').click();
   assert.match(await item('Chrome').innerText(),/组内 · 出口地区不匹配/);
   await item('Chrome').click();assert.match(await result.innerText(),/同组应用共享/);
   await back.click();
   await p.evaluate(()=>{for(const i of [2,5])delete arFixture.inventory[i].status});
   await btn('应用组').click();
   await item('创作工具').click();await q('input[aria-label=应用组名称]').fill('工作环境');await save.click();
   await item('工作环境').click();await btn('移除组').click();await btn('确认移除').click();
   assert.equal((await last()).action,'removeGroup');await btn('全部').click();
   await item('Windows').click();assert.equal(await q('.ar-controls').count(),0);await back.first().click();

   async function sizes(label){
     for(const [width,height] of [[320,505],[390,530],[551,565],[680,540],[811,612],[1230,740],[1440,900]]){
       await p.setViewportSize({width,height});
       const clips=await sheet.evaluate(el=>[el,...el.querySelectorAll('.ar-header,.ar-surface,.ar-tabs,.ar-filters,.ar-item,.ar-bottom,.ar-modes,.ar-controls,.ar-exits,.ar-dropdown,.ar-ip,.ar-editor')]
         .filter(n=>n.clientWidth&&n.scrollWidth>n.clientWidth+2).map(n=>[n.className,n.scrollWidth,n.clientWidth]));
       assert.deepEqual(clips,[],label+' width '+width+JSON.stringify(clips));
       assert.ok(await q('.ar-surface').evaluate(e=>e.clientHeight>90&&e.scrollHeight<=e.clientHeight+2));
     }
   }
   await sizes('list');
   await item('Claude').click();await btn('全局代理').click();await exit.selectOption('ip');await route.selectOption('us1');
   await sizes('fixed');
   await p.evaluate(()=>{arFixture.hold=true});
   await btn('检测并填入').click();
   await p.evaluate(()=>{
     const m=arFixture.requests.at(-1);arFixture.send(m.requestId-1,{probe:{route:m.route,ip:'203.0.113.4'}});
   });
   assert.equal(await sheet.getAttribute('aria-busy'),'true');
   await p.evaluate(()=>{
     const m=arFixture.requests.at(-1);arFixture.send(m.requestId,{probe:{route:'wrong',ip:'203.0.113.4'}});arFixture.hold=false;
   });
   assert.equal(await q('#ar-ip').inputValue(),'');
   await back.click();assert.ok(await q('.ar-note').isVisible());await back.click();
   await btn('关闭应用分流').click();assert.equal(await sheet.isVisible(),false);
   await click(p,'theme');await click(p,'appRouting');await q('.ar-list').waitFor();await shot(p,'app-routing-dark');
   await item('Claude').click();await btn('全局代理').click();await exit.selectOption('ip');await route.selectOption('us1');
   await btn('检测并填入').click();await save.click();
   const target='出口通过，目标连接超时';
   await state(target,{...failure,reason:target,elapsedMs:8500});
   await item('Claude').click();assert.match(await result.innerText(),/目标服务/);
   await shot(p,'app-routing-target-dark');
   await btn('关闭应用分流').click();
   await click(p,'advanced');
   await p.locator('#options').click();await p.locator('#appRoutingEntry').click();await item('Claude').waitFor();
   const privateRead=await tick();assert.ok(privateRead);
   await p.evaluate(()=>qa.send({type:'trayPrivacy',enabled:true}));
   await reply(privateRead);assert.equal(await tick(),null);
   await p.evaluate(()=>arFixture.unhook());
   assert.equal(await sheet.isVisible(),false);assert.equal(await q('.ar-item').count(),0);
   assert.deepEqual(p.errors,[]);
   console.log('PASS · application routing · both views, light/dark, 7 sizes, all modes and exits, recommendations, bulk and group edits, exit vs target diagnostics, issue history and expiry, 4 s read-only status refresh, focus and scroll preserved, concurrent edits, late replies, revision checks, redaction, private cleanup.');
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});

