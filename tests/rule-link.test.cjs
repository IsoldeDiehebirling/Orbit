'use strict';
// The browser sees a synthetic profile and a structured-clone message bridge.
// All URLs are blocked. The tests do not load the user's WebView profile.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..');
const read=filename=>fs.readFileSync(path.join(root,'web',filename),'utf8');
function mount(){
  const nodes=[{name:'美国03',code:'US'},{name:'新加坡',code:'SG'}];
  const group=(name,members,type='select')=>({name,members,type});
  const groups=[group('漏网之鱼',['节点选择','美国03']),group('节点选择',['自动选择','美国03']),
    group('自动选择',['新加坡','美国03'],'url-test'),group('过滤',['REJECT','美国03']),
    group('直连组',['DIRECT','美国03']),group('PROXY',['新加坡','美国03'])];
  const p={id:'fixture',name:'模拟配置',selected:'美国03',count:2,groupCount:groups.length,choices:[],
    regions:2,revision:1,updated:5,useProvider:false,routeInfo:{usable:true,total:120,fallback:'漏网之鱼',warnings:[]}};
  const state={running:true,ruleLink:true,engine:'native',profileId:p.id,epoch:3,port:18001,mode:'global',
    selected:'美国03',lease:'off',profiles:[p],choices:[],applied:{dns:'system',useProvider:false},
    network:{port:0,ipv6:true,closeOld:false,dns:'system',rules:''}};
  window.OrbitRegions={US:['美国'],SG:['新加坡']};
  window.OrbitMotion={change(){},accent(){}};
  window.OrbitPolicies=class {constructor(){this.dialog={open:false}}};
  window.OrbitConnections=class {setVisible(){}update(){}};
  const posted=[],notes=[];
  const c=new OrbitClient({post:m=>posted.push(structuredClone(m)),notify:t=>notes.push(t),record(){},
    navigate(){},getOrigin:()=>'',onProfile(){},onSession(){}});
  const send=m=>c.receive(structuredClone(m));
  const update=()=>send({type:'clientState',state});
  const answer=(action,certain=true,subscription=true,id)=>send({type:'rulePreview',reply:{match:'模拟条件',
    action,subscription,certain},requestId:id||posted.filter(m=>m.action==='preview').at(-1).requestId,error:''});
  const deliver=()=>{const q=posted.filter(m=>m.action==='nodes').at(-1);
    send({type:'clientNodes',id:p.id,requestId:q.requestId,nodes,groups,error:''})};
  const linked=(ok=true)=>{
    const q=posted.filter(m=>m.action==='policy').at(-1);
    if(ok){
      const chosen={group:q.linkGroup,member:q.previous};
      p.choices=[...p.choices.filter(x=>x.group!==q.linkGroup),chosen];p.revision++;
      if(q.active)state.choices=p.choices;
      update();
    }
    send({type:'clientResult',id:p.id,requestId:q.requestId,action:'policy',linkRevision:p.revision,ok,message:ok?'已更新':'模拟变更失败'});
  };
  window.qa={c,p,state,posted,update,answer,linked,notes,deliver,send,groups,nodes};
  update();c.settings();deliver();
}

(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:process.env.ORBIT_CHROME||
    'C:/Program Files/Google/Chrome/Application/chrome.exe',args:['--disable-background-networking']});
  const errors=[];
  try{
    const template=read('index.html')
      .replace(/<meta [^>]*Content-Security-Policy[^>]*>/gi,'')
      .replace(/<script[^>]*>[\s\S]*?<\/script>/g,'')
      .replace(/<link[^>]*href="([\w.-]+\.css)[^"]*"[^>]*>/g,(link,file)=>'<style'+(link.match(/\smedia\s*=\s*(?:"[^"]*"|'[^']*')/i)?.[0]||'')+'>'+read(file)+'</style>')
      .replace(/<link[^>]*>/g,'');
    async function create(width){
      const page=await browser.newPage({offline:true,viewport:{width,height:800}});
      page.setDefaultTimeout(3000);
      page.on('pageerror',err=>errors.push(err.message));
      await page.route('**/*',request=>request.abort());
      await page.setContent(template);
      for(const file of ['rule-link.js','client.js'])await page.addScriptTag({content:read(file)});
      await page.evaluate(mount);
      return page;
    }
    const page=await create(1120);
    const $=s=>page.locator(s),click=s=>$(s).click(),text=s=>$(s).textContent();
    const sent=()=>page.evaluate(()=>qa.posted.filter(m=>m.action==='policy'));
    const probe=async(action,certain=true,subscriber=true)=>{
      await $('#previewHost').fill('test.invalid');await click('#previewRule');
      await page.evaluate(args=>qa.answer(...args),[action,certain,subscriber]);
    };
    const ask='#rlFallback .rl-action',confirm='#rlConfirm .rl-apply';
    assert.equal(await $('#clientRoutes').isChecked(),false);
    assert.match(await text('#rlFallback'),/与固定节点不同/);
    assert.equal(await $('#rlFallback select').inputValue(),'节点选择');
    assert.deepEqual(await $('#rlFallback bdi').allTextContents(),['漏网之鱼','节点选择','自动选择','新加坡','美国03']);
    await click(ask);
    assert.equal(await page.evaluate(()=>document.activeElement.textContent),'取消');
    assert.equal(await page.evaluate(()=>{const box=document.querySelector('#rlConfirm').getBoundingClientRect();
      return box.height<500&&Math.abs(box.x+box.width/2-innerWidth/2)<2}),true);
    assert.match(await text('#rlConfirm'),/所有经过该组的规则/);
    await page.keyboard.press('Escape');
    assert.equal(await $('#rlConfirm').isVisible(),false);
    assert.equal(await $('#clientDialog').isVisible(),true);
    assert.equal((await sent()).length,0);
    await click(ask);
    await page.evaluate(()=>{qa.state.busy=true;qa.update()});
    assert.equal(await $('#rlConfirm').isVisible(),false);
    await page.evaluate(()=>{qa.state.busy=false;qa.update()});
    assert.equal((await sent()).length,0);
    await $('#clientRules').fill('keep.invalid DIRECT');
    await page.evaluate(()=>document.querySelector('#clientRoutes').click());
    await probe('节点选择');
    assert.deepEqual(await $('#rlHit .rl-path bdi').allTextContents(),['节点选择','自动选择','新加坡']);
    await click('#rlHit .rl-action');
    await page.evaluate(()=>{const b=document.querySelector('#rlConfirm .rl-apply');b.click();b.click()});
    assert.deepEqual(await sent(),[{
      type:'client',action:'policy',epoch:3,id:'fixture',revision:1,previous:'美国03',mode:'global',
      active:true,automatic:false,closeOld:false,linkGroup:'节点选择',linkTrace:['节点选择','自动选择','新加坡'],requestId:3,confirmed:true
    }]);
    assert.equal(await $('#clAccept').isDisabled(),true);
    await page.evaluate(()=>qa.send({type:'clientResult',id:qa.p.id,action:'policy',requestId:999,ok:true}));
    assert.equal(await $('#clAccept').isDisabled(),true);
    await page.evaluate(()=>qa.linked(false));
    assert.match(await text('#clDialogError'),/模拟变更失败/);
    assert.equal(await $('#clientRules').inputValue(),'keep.invalid DIRECT');
    await click(ask);await click(confirm);
    await page.evaluate(()=>qa.linked());
    assert.equal(await $('#clAccept').isEnabled(),true);
    assert.equal(await $('#clientRules').inputValue(),'keep.invalid DIRECT');
    assert.equal(await $('#clientRoutes').isChecked(),true);
    assert.equal(await page.evaluate(()=>qa.c.routeProfile.revision),2);
    assert.match(await text('#rlFallback'),/与固定节点一致/);
    assert.match(await text('#rlHit'),/与固定节点一致/);
    assert.equal(await $(ask).count(),0);
    await probe('直连组');assert.match(await text('#rlHit'),/直接连接/);
    assert.equal(await $('#rlHit button').count(),0);
    await probe('过滤');assert.match(await text('#rlHit'),/拒绝/);
    assert.equal(await $('#rlHit button').count(),0);
    await probe('PROXY',true,false);
    assert.match(await text('#ruleOutput'),/走代理/);assert.equal(await $('#rlHit').isVisible(),false);
    await probe('PROXY');
    assert.match(await text('#rlHit'),/与固定节点不同/);assert.match(await text('#ruleOutput'),/PROXY/);
    await probe('节点选择',false);
    assert.equal(await $('#rlHit').isVisible(),false);
    assert.match(await text('#ruleOutput'),/待确认/);
    await probe('PROXY');await $('#ruleProcess').fill('other.exe');
    assert.equal(await $('#rlHit').isVisible(),false);
    await page.evaluate(()=>qa.answer('PROXY'));
    assert.equal(await $('#rlHit').isVisible(),false);
    await probe('PROXY');await click('#rlHit .rl-action');
    await page.evaluate(()=>{qa.c.connections.private=true;qa.c.ruleLink.sync()});
    assert.equal(await $('#rlConfirm').isVisible(),false);
    assert.equal(await page.evaluate(()=>['rlConfirm','ruleOutput','rlHit','rlFallback','defaultAction','routeOwner']
      .some(n=>/美国|节点选择|模拟配置|新加坡|漏网之鱼/.test(document.getElementById(n).outerHTML))),false);
    await probe('PROXY');assert.match(await text('#ruleOutput'),/隐私/);
    await page.evaluate(()=>{qa.c.connections.private=false;qa.c.ruleLink.sync()});
    await probe('PROXY');await click('#rlHit .rl-action');
    await page.evaluate(()=>{qa.p.revision++;qa.update()});
    assert.equal(await $('#rlConfirm').isVisible(),false);
    assert.equal(await $('#rlHit').isVisible(),false);
    assert.equal((await sent()).length,2);
    await click('#clCancel');
    assert.equal(await text('#rlConfirm'),'');
    assert.equal(await text('#rlFallback'),'');
    assert.equal(await text('#rlHit'),'');
    await page.evaluate(()=>{
      qa.state.rulePath=['漏网之鱼','节点选择','新加坡'];qa.state.applied.useProvider=qa.p.useProvider=true;
      qa.update();qa.c.changeMode('rule');
    });
    assert.match(await text('#clQuestion'),/新加坡[\s\S]*当前选择不同/);
    assert.equal(await $('#rlReview').isVisible(),true);
    await click('#rlReview');
    assert.equal(await $('#rlFallback').isVisible(),true);
    await click('#clCancel');
    await page.evaluate(()=>{qa.c.changeMode('rule');qa.state.rulePath=['漏网之鱼','DIRECT'];qa.update()});
    assert.equal(await $('#clientDialog').isVisible(),false);
    assert.equal(await page.evaluate(()=>qa.posted.filter(m=>m.action==='mode').length),0);
    await page.evaluate(()=>{qa.c.connections.private=true;qa.c.changeMode('rule')});
    assert.doesNotMatch(await text('#clQuestion'),/漏网之鱼/);
    assert.equal(await $('#rlReview').isVisible(),false);
    await click('#clCancel');
    await page.evaluate(()=>{qa.c.connections.private=false;qa.c.changeMode('rule')});
    assert.match(await text('#clQuestion'),/直连/);
    await click('#clAccept');
    assert.deepEqual(await page.evaluate(()=>qa.posted.filter(m=>m.action==='mode').at(-1)),
      {type:'client',action:'mode',id:'fixture',epoch:3,priorMode:'global',previous:'美国03',
        mode:'rule',confirmed:true,rulePath:['漏网之鱼','DIRECT']});
    await page.close();

    const small=await create(390);
    await small.evaluate(()=>{qa.state.automatic=true;qa.update()});
    assert.match(await small.locator('#rlFallback').textContent(),/自动策略决定/);
    assert.equal(await small.locator(ask).count(),0);
    await small.evaluate(()=>{
      qa.state.automatic=false;qa.update();
      qa.c.close();qa.p.routeInfo.fallback='直连组';qa.update();qa.c.settings();
    });
    assert.match(await small.locator('#rlFallback').textContent(),/直接连接/);
    assert.equal(await small.locator(ask).count(),0);
    await small.evaluate(()=>{
      qa.c.close();qa.p.routeInfo.fallback='漏网之鱼';
      qa.state.running=false;qa.state.profileId='';qa.state.epoch++;
      qa.update();qa.c.settings();qa.deliver();
    });
    await small.locator(ask).click();
    assert.equal(await small.evaluate(()=>['rlConfirm','rlFallback'].every(id=>{
      const e=document.getElementById(id);return e.scrollWidth<=e.clientWidth+1})),true);
    await small.locator(confirm).click();
    assert.equal(await small.evaluate(()=>qa.posted.filter(m=>m.action==='policy').at(-1).active),false);
    await small.evaluate(()=>qa.linked());
    assert.match(await small.locator('#rlFallback').textContent(),/与固定节点一致/);
    await small.close();
    assert.deepEqual(errors,[]);
    console.log('PASS rule-link editor: fallback, probe, direct/reject/automatic, one confirmed group, revision, privacy, narrow viewport');
  }finally{await browser.close()}
})().catch(err=>{console.error(err);process.exitCode=1});

