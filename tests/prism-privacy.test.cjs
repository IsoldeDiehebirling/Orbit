'use strict';
// Fully local UI fixtures. The synthetic bridge only records intent.
const {launch,open,click,shot,assert}=require('./prism-host.cjs');
const now=Date.now(),apps=[{id:'app1',name:'Writer.exe'},{id:'app2',name:'Editor.exe'}];
const messages=[
  {id:'a',kind:'privacy',title:'已暂停所选应用的新连接',body:'出口发生变化。请核对当前线路，再决定是否恢复。',time:now,read:false},
  {id:'b',kind:'network',title:'网络已恢复',body:'已重新连接上次使用的线路。',time:now-120000,read:false},
  {id:'c',kind:'update',title:'星轨已更新',body:'可在设置中查看版本信息。',time:now-86400000,read:true},
  {id:'d',kind:'system',title:'系统通知已开启',body:'新提醒会显示在系统通知中心。',time:now-87000000,read:true}
];
const ok={admin:true,enabled:true,phase:'ok',paused:false,armed:true,baseline:'203.0.113.••',current:'203.0.113.••',detail:'当前线路和出口均已确认。',checkedAt:now,interval:180,apps,messages,notice:true,revision:'r42'};
const sync=(p,d,page='')=>p.evaluate(({d,page})=>qa.send({type:'privacy73',data:d,page}),{d,page});
const control=(p,name)=>p.locator('[data-pv="'+name+'"]');
const call=(p,name,id='')=>p.evaluate(()=>qa.calls.filter(m=>m.type==='privacy73').at(-1)).then(actual=>assert.deepEqual(actual,{action:name,id,type:'privacy73'}));
const safe=async p=>{
  const geometry=await p.evaluate(()=>{
    const scroll=document.querySelector('.pv-view'),area=scroll.getBoundingClientRect();
    return [scroll.clientWidth>=scroll.scrollWidth-1,area.width>0,area.height>0,
      Array.from(scroll.querySelectorAll('button')).filter(b=>{
        const r=b.getBoundingClientRect();
        return r.width&& (r.left<area.left-1||r.right>area.right+1||b.scrollWidth>b.clientWidth+2)
      }).map(b=>b.dataset.pv)];
  });
  assert.deepEqual(geometry,[true,true,true,[]]);assert.deepEqual(p.errors,[]);
};
(async()=>{
 const b=await launch();
 try{
  const p=await open(b,{freeze:true,width:1152,height:740});
  await click(p,'privacy');
  assert.equal(await p.locator('.pv-view button').count(),0);
  await sync(p,{...ok,enabled:false,phase:'off',armed:false,detail:'',apps:[],admin:false});
  assert(await control(p,'add').isDisabled());
  await control(p,'enable').click();await call(p,'enable');
  assert.equal(await control(p,'enable').getAttribute('aria-checked'),'false');
  await sync(p,{...ok,phase:'first',baseline:'',apps:[],armed:false,detail:'请确认要用于本次会话的出口。'});
  await control(p,'accept').click();await call(p,'accept','r42');
  await sync(p,ok);await p.locator('.pv-view').evaluate(el=>el.scrollTop=0);
  await safe(p);await shot(p,'privacy73-ok');
  await control(p,'saveApps').click();await call(p,'saveApps');
  await sync(p,{...ok,saved:true});assert(await control(p,'add').isDisabled());assert(await control(p,'interval-30').isDisabled());
  assert(await control(p,'notice').isDisabled());await control(p,'forgetApps').click();await call(p,'forgetApps');
  await sync(p,{...ok,saved:true,restoring:true});assert.equal(await p.locator('.pv-view button:enabled').count(),0);
  for(const startup of ['failed','permission']){
    await sync(p,{...ok,saved:true,startup,armed:false,apps:[],enabled:false});
    assert.match(await p.locator('.pv-hero h3').innerText(),/未生效/);
    assert.equal(await p.locator('.pv-brief').innerText(),'需检查');
    assert(await control(p,'forgetApps').isEnabled());
  }
  await sync(p,{...ok,baseline:'',apps:[{id:'x',name:'Claude.exe'},{id:'y',name:'msedge.exe'}],saved:true,startup:'held',paused:true,phase:'first'});
  assert.equal(await p.locator('.pv-brief').innerText(),'已暂停');
  await safe(p);await shot(p,'privacy74-held');
  await sync(p,ok);
  for(const [button,action,id] of [['probe','probe'],['add','add'],['remove-app1','remove','app1'],['interval-30','interval','30'],['notice','notice'],['disable','disable']]){
    await control(p,button).click();await call(p,action,id);
  }
  await p.locator('.pv-view').evaluate(el=>el.scrollTop=0);
  const changed={...ok,phase:'changed',current:'198.51.100.••',paused:true,detail:'出口已变化。确认后将使用新出口，原路径和原出口恢复时会自动联网。',revision:'r43'};
  await sync(p,changed);
  await shot(p,'privacy73-paused');
  await control(p,'accept').click();await call(p,'accept','r43');
  await sync(p,{...changed,phase:'unknown',current:'',detail:'复核超时'});
  assert.equal(await control(p,'accept').count(),0);
  await click(p,'inbox');
  await safe(p);
  assert.equal(await p.locator('.pv-count').textContent(),'2');
  assert.equal(await p.locator('.pv-message').count(),4);
  await shot(p,'privacy73-inbox');
  for(const category of ['privacy','network','update','system']){
    await control(p,'filter-'+category).click();assert.equal(await p.locator('.pv-message').count(),1);
  }
  await control(p,'filter-all').click();
  await control(p,'read-a').click();await call(p,'read','a');
  await control(p,'readAll').click();await call(p,'readAll');
  
  await control(p,'clear').click();await call(p,'clear');
  await control(p,'go-a').click();await call(p,'read','a');assert(await p.locator('.pv-hero').isVisible());
  await p.keyboard.press('Escape');assert.equal(await p.locator('.pv-view').count(),0);
  await sync(p,{...ok,messages:[]},'inbox');
  assert(await p.locator('.pv-count').isHidden());assert(await p.locator('.pv-empty').isVisible());
  await sync(p,{...ok,messages:[{...messages[0],title:'<img src="xx">',body:'x'.repeat(1024)}]});
  assert.equal(await p.locator('.pv-message img').count(),0);await safe(p);
  await p.close();
  for(const [width,height] of [[1440,900],[912,604],[780,648],[540,720],[390,700]]){
    const page=await open(b,{width,height,dark:true,freeze:true});
    await sync(page,changed,'privacy');await page.waitForTimeout(550);await safe(page);
    if(width===912||width===540)await shot(page,'privacy73-dark-'+width);
    await sync(page,changed,'inbox');await page.waitForTimeout(390);await safe(page);
    if(width===1440||width===390)await shot(page,'privacy73-mail-'+width);
    await sync(page,{...ok,apps:[{name:'A'.repeat(100)+'.exe',id:'long'}]},'privacy');await safe(page);
    await page.close();
  }
  console.log('PASS Privacy and inbox. Consent, host-only decisions, revision, paused, unverified, notifications, clear, escaping, navigation and six layouts.');
 } finally {await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
