'use strict';
const {enterProfessional}=require('./scenario.cjs');
// All data below are synthetic. Only local app resources may be loaded.
const {chromium}=require('../build/qa/node_modules/playwright-core');
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const root=path.resolve(__dirname,'..'), dest=path.join(root,'build',process.env.ORBIT_CLIENT_QA_DIR||'artifacts','client-qa');
fs.mkdirSync(dest,{recursive:true});
function host(theme){
  localStorage.setItem('orbit.prefs.v1',JSON.stringify({theme,animate:false}));
  const state={running:false,status:'stopped',profileId:'',preferred:'',selected:'',epoch:0,port:0,mode:'global',
    lease:'external',takeoverKey:'a'.repeat(32),profiles:[],network:{port:0,ipv6:false,dns:'system',rules:''},testing:false,operation:'',busy:false};
  const bridge=[], queue=[],later=[];
  const send=m=>bridge.forEach(fn=>fn({data:structuredClone(m)}));
  const update=()=>send({type:'clientState',state});
  const regions=[['US','美国'],['JP','日本'],['HK','香港'],['TW','台湾'],['SG','新加坡'],['DE','德国'],['GB','英国'],['KR','韩国'],['ZZ','其他']];
  const rows=Array.from({length:2048},(_,i)=>{
    const [code,name]=regions[i%regions.length];return {code,name:'[高级] '+name+' '+String(Math.floor(i/regions.length)+1).padStart(2,'0'),protocol:['ss','vless','trojan','vmess'][i%4]};
  });
  rows[1].name='[高级] 日本 02 · 备用';
  rows[3].name='[企业] 台湾 01';
  rows.at(-1).name='[高级] 日本 301 尾项';
  const route=(all=false)=>{
    const data={Mode:state.mode,Error:'',Node:state.mode==='global'?state.selected:'',GlobalSelection:state.selected,ActiveDelay:118,
      MixedPort:state.port,Version:'v1.19.26',Tun:false,RuleSummary:'',Regions:regions.map(([Code])=>({Code,Error:'',Nodes:rows.slice(0,all?rows.length:42).filter(r=>r.code===Code).map((n,i)=>({
        Name:n.name,Delay:37+(i*31+Code.charCodeAt(1))%182,At:'/Date('+Date.now()+')/',Selected:n.name===state.selected,CanSelect:true}))}))};
    send({type:'snapshot',epoch:state.epoch,generation:1,data,route:{Kind:'Other',Port:0},port:state.port});
    send({type:'probe',epoch:state.epoch,generation:1,probe:{Port:state.port,Status:'Up',Milliseconds:97,Detail:'本机测试'}});
  };
  function receive(m){
    queue.push(m);
    if(m.type==='ready'){update();return}
    if(m.type!=='client')return;
    const answer=(ok=true,message='操作完成',extra={})=>send({type:'clientResult',action:m.action,requestId:m.requestId,id:m.id||'A',ok,message,...extra});
    switch(m.action){
      case 'chooseVerge':return answer(false,'',{action:'previewImport',cancelled:true});
      case 'copyVerge':
        send({type:'clientPreview',requestId:m.requestId,ticket:'preview-A',name:'本地副本',count:44,regions:7,skipped:2,selected:rows[18].name,
          protocols:[{kind:'ss',count:24},{kind:'trojan',count:17},{kind:'http',count:3}],
          reasons:['第 16 项 · 与已有节点重复','第 40 项 · 暂不支持该协议']});
        return;
      case 'discard':return;
      case 'previewRollback':
      case 'refreshProfile':{
        const rollback=m.action==='previewRollback';
        send({type:'clientChanges',id:m.id,ticket:rollback?'old-A':'update-A',requestId:m.requestId,rollback,
          updated:Date.now()-(rollback?8.64e7:0),count:2048,skipped:2,reasons:['第 4 项 · 缺少必要字段','第 9 项 · 暂不支持该协议'],name:state.profiles[0].name,selected:rows[18].name,sameBody:false,
          addedCount:7,removedCount:2,changedCount:3,policyReport:rollback?'':'策略组保留 3 / 3 个。',
          impact:rollback?{startup:'same',pinCount:1,pinRemoved:0,pinChanged:0,automaticPath:false}:
            {startup:'settings',pinCount:3,pinRemoved:1,pinChanged:1,beforeReady:2043,afterReady:2048,
              rulesChanged:true,beforeRules:28,afterRules:28,automaticPath:false,onPathChanged:1},
          added:['东京 07','新加坡 05','香港 09','美国 12','英国 01'],removed:['德国 07','韩国 11'],
          changed:['高级 美国 03','日本 02 · 备用','香港 01']});
        answer();return;
      }
      case 'commitChanges':
        if(m.confirmed!==true||m.id!=='A'||!['update-A','old-A'].includes(m.ticket))throw Error('incorrect version confirmation');
        Object.assign(state.profiles[0],{hasPrevious:true,previousUpdated:Date.now()-8.64e7,updated:Date.now()});
        if(m.ticket==='old-A')state.profiles[0].interval=0;
        break;
      case 'import':
        if(m.source.includes('BAD')){answer(false,'配置内容无效。',{reasons:['第 1 项 · 缺少必要字段']});return}
        if(m.source.includes('LATE')){window.sample.late=m.requestId;return}
        if(!m.remote){
          send({type:'clientPreview',requestId:m.requestId,ticket:'local-file',name:'本地线路',count:1,regions:1,skipped:2047,
            selected:rows[18].name,reasons:Array.from({length:2047},(_,i)=>'第 '+(i+2)+' 项 · 与已有节点重复')});return;
        }
        send({type:'clientPreview',requestId:m.requestId,ticket:'new-A',name:m.name,count:2047,regions:8,skipped:1,selected:rows[18].name,
          policyReport:'策略组保留 2 / 3 个，跳过 1 个。',
          remote:true,used:36*1024**3,total:200*1024**3,expire:Date.now()+8.64e8,protocols:[{kind:'ss',count:2047}],
          reasons:['第 21 项 · 名称可能包含敏感信息']});answer();return;
      case 'commitImport':
        if(m.ticket!=='new-A'||!m.confirmed)throw Error('incorrect import confirmation');
        state.profiles=[{id:'A',name:'旅行线路',selected:rows[18].name,count:2048,regions:8,skipped:0,updated:Date.now(),expire:Date.now()+8.64e8,used:1024*1024*1024*36,total:1024*1024*1024*200,remote:true,interval:0}];
        break;
      case 'nodes':send({type:'clientNodes',id:m.id,requestId:m.requestId,nodes:rows,error:''});return;
      case 'start':Object.assign(state,{profileId:m.id,running:true,status:'running',mode:'global',port:17897,epoch:state.epoch+1,selected:state.profiles[0].selected,applied:{dns:'system',ipv6:false}});break;
      case 'stop':Object.assign(state,{profileId:'',running:false,status:'stopped',port:0,epoch:state.epoch+1,selected:'',lease:'external'});break;
      case 'connections':later.push({...m});return;
      case 'pick':state.profiles[0].selected=m.node;if(state.running)state.selected=m.node;break;
      case 'nodeTest':send({type:'nodeTest',id:m.id,node:m.node,site:m.site,requestId:m.requestId,epoch:m.epoch,delay:87,error:''});return;
      case 'mode':state.mode=m.mode;break;
      case 'preview':send({type:'rulePreview',requestId:m.requestId,reply:{match:'第 1 行 · 域名后缀',action:'DIRECT'}});return;
      case 'network':state.network={dns:m.dns,port:m.port,ipv6:m.ipv6,closeOld:m.closeOld,rules:m.rules};state.pending=state.running;break;
      case 'edit':Object.assign(state.profiles[0],{name:m.name,interval:m.interval});break;
      case 'remove':state.profiles=[];break;
      case 'takeover':
        if(m.takeoverKey!==state.takeoverKey||!Number.isInteger(m.requestId)||m.requestId<1)throw Error('missing reviewed takeover key');
        if(sample.slowHandoff){sample.manual=m;return}
        Object.assign(state,{lease:'owned',localExitTicket:'abc12345'.repeat(4),localRetired:false});break;
      case 'cancelTakeover':
        if(!sample.manual||m.requestId!==sample.manual.requestId||m.epoch!==sample.manual.epoch)throw Error('cancelled wrong handoff');
        send({type:'clientResult',action:'takeover',ok:false,requestId:m.requestId,message:'已取消本次接管。'});
        sample.manual=null;return;
      case 'retireLocal':
        if(m.ticket!==state.localExitTicket||m.id!==state.profileId||!m.confirmed||m.epoch!==state.epoch||state.lease!=='owned')throw Error('incorrect exit confirmation');
        if(sample.rejectExit){answer(false,'接管状态已变化，请重新确认。');return}
        Object.assign(state,{localRetired:true,localExitTicket:''});break;
      case 'restore':Object.assign(state,{lease:state.localRetired?'off':'external',localRetired:false,localExitTicket:''});break;
      case 'state':update();return;
    }
    update();if(state.running)route();answer();
  }
  window.chrome=window.chrome||{};
  window.chrome.webview={addEventListener:(k,fn)=>bridge.push(fn),postMessage:m=>setTimeout(()=>receive(structuredClone(m)),0)};
  window.sample={state,send,queue,update,route,later,rows,
    connect(index,name){
      const m=later[index];
      if(!m)return;
      const items=['cloud','browser','office','web','calendar','sync','reader','chat','notebook','photos','files','music'].map((a,i)=>({
        app:(i===0?name:a)+'.exe',host:'test'+i+'.example.org',rule:['DomainSuffix','Match','IPCIDR'][i%3],chain:['ORBIT → 日本 02','GLOBAL → 美国 03','DIRECT'][i%3],
        network:i%3?'TCP':'UDP',started:Date.now()-i*82400,down:(12-i)*421504,up:4310*(i+1)}));
      send({type:'connectionRows',epoch:m.epoch,requestId:m.requestId,rows:items,error:''});
    }};
}
async function run(browser,width,height,theme,full){
  const page=await browser.newPage({viewport:{width,height},deviceScaleFactor:1});
  page.setDefaultTimeout(6000);
  const errors=[];
  page.on('pageerror',e=>errors.push(e.message));
  page.on('console',m=>{if(m.type()==='error')errors.push(m.text())});
  await page.route('**/*',r=>{
    const url=new URL(r.request().url());
    if(url.origin!=='https://orbit.local'||!/^\/(earth\/)?[a-z][a-z0-9_-]*\.(css|jpg|html|js)$/.test(url.pathname)){
      errors.push(r.request().url());return r.abort();
    }
    return r.fulfill({path:path.join(root,url.pathname.startsWith('/earth/')?'assets':'web',url.pathname)});
  });
  await page.addInitScript(host,theme);
  const id=n=>page.locator('#'+n),click=n=>id(n).click();
  const shot=async label=>{await page.waitForTimeout(90);await page.screenshot({path:path.join(dest,theme+'-'+width+'-'+label+'.png')})};
  const count=action=>page.evaluate(a=>sample.queue.filter(x=>x.action===a).length,action);
  const state=()=>page.evaluate(()=>sample.state);
  const validate=async()=>{
    assert.deepEqual(await page.evaluate(()=>{
      const res=[];
      const ids=['top','profilesPage','clientDialog','clRetireLocal','clConfirm','connectionsPage','launchHero','launchStatusBar','clDetail','clNodeList','bottom'];
      for(const id of ids){
        const e=document.getElementById(id);if(!e?.clientWidth)continue;
        if(e.scrollWidth-e.clientWidth>3||e.getBoundingClientRect().bottom>innerHeight+1)res.push([id,e.clientWidth,e.scrollWidth,e.getBoundingClientRect().bottom]);
      }
      return res;
    }),[]);
  };
  try{
    await page.goto('https://orbit.local/index.html?v=7.8.31');await enterProfessional(page);
    await page.waitForSelector('.client-idle #launchHero');
    await page.waitForFunction(()=>document.querySelector('#earth')?.dataset.ready);
    const startup=await page.evaluate(()=>sample.queue.slice(0,sample.queue.findIndex(m=>m.type==='ready')+1));
    // The 5.0 title bar posts its local appearance before the ready envelope.
    assert.ok(startup.slice(0,-1).every(m=>m.type==='window'&&m.action==='appearance'));
    assert.equal(startup.at(-1)?.type,'ready');
    assert.equal(startup.at(-1).locate,false);
    assert.equal(startup.at(-1).autoMeasure,false);
    assert.equal(await count('takeover'),0);assert.equal(await count('connections'),0);
    await validate();await shot('idle');
    await click('launchAlt');await page.locator('.tv-alt').click();assert.equal(await count('copyVerge'),0);await shot('verge');
    await click('clAccept');await page.waitForFunction(()=>document.getElementById('inspectCount').textContent==='44');
    assert.match(await id('skipItems').textContent(),/第 16 项.*重复.*第 40 项.*暂不支持/);
    assert.match(await id('inspectProtocols').textContent(),/SS.*24.*TROJAN.*17/);
    assert.equal(await id('clAccept').textContent(),'保存本地副本');
    assert.equal((await state()).profiles.length,0);await validate();
    await shot('preview');await click('clCancel');await page.waitForFunction(()=>sample.queue.some(x=>x.action==='discard'));
    assert.equal(await count('commitImport'),0);
    await click('launchAlt');await page.locator('.tv-alt').click();await click('useVergeFile');await page.waitForFunction(()=>sample.queue.some(x=>x.action==='chooseVerge'));
    await page.waitForFunction(()=>!document.getElementById('clAccept').disabled);
    assert.equal(await id('clDialogError').isVisible(),false);await click('clCancel');
    await click('launchMain');await page.waitForSelector('#clientDialog[open]');
    await id('importUrl').fill('http://example.invalid');await click('clAccept');
    assert.equal(await count('import'),0);assert.equal(await id('clDialogError').isVisible(),true);
    await page.click('[data-source=file]');await id('importFile').setInputFiles({name:'profiles.yaml',mimeType:'text/plain',buffer:Buffer.from('test')});
    await click('clAccept');assert.equal(await count('import'),0);
    if(full){
      await id('importFile').setInputFiles({name:'pair.yml',mimeType:'text/plain',buffer:Buffer.from('LOCAL-DATA')});
      await click('clAccept');await page.waitForSelector('#clInspect:not([hidden])');
      assert.equal(await id('skipPage').locator('option').count(),205);await click('skipSummary');
      assert.equal(await id('skipItems').locator('li').count(),10);assert.equal(await id('skipPrev').isDisabled(),true);
      await click('skipNext');assert.match(await id('skipItems').textContent(),/^第 12 项/);
      await id('skipPage').selectOption('2040');assert.match(await id('skipItems').textContent(),/第 2048 项/);
      assert.equal(await id('skipNext').isDisabled(),true);await validate();await click('clCancel');
      assert.equal(await id('skipItems').textContent(),'');assert.equal(await id('inspectName').textContent(),'');
      await click('launchMain');await page.click('[data-source=text]');await id('importContent').fill('LATE-SYNTHETIC');
      await click('clAccept');await page.waitForFunction(()=>sample.late);await click('clCancel');
      await page.evaluate(()=>sample.send({type:'clientPreview',requestId:sample.late,ticket:'last-ticket',name:'should never appear'}));
      await page.waitForFunction(()=>sample.queue.some(x=>x.action==='discard'&&x.ticket==='last-ticket'));
      assert.equal(await id('clientDialog').isVisible(),false);assert.equal(await id('inspectName').textContent(),'');
      assert.equal(await count('commitImport'),0);
      await click('launchMain');
    }
    await page.click('[data-source=text]');await id('importContent').fill('BAD-SYNTHETIC-INPUT');
    await click('clAccept');await page.waitForFunction(()=>document.getElementById('clDialogError').textContent.includes('无效'));
    assert.equal(await id('importContent').inputValue(),'');assert.match(await id('skipItems').textContent(),/第 1 项.*缺少/);
    await page.click('[data-source=remote]');await id('importUrl').fill('https://subscription.example.invalid/SYNTHETIC_SECRET');await id('importName').fill('旅行线路');
    await click('clAccept');await page.waitForSelector('#clInspect:not([hidden])');
    assert.equal(await id('clAccept').textContent(),'保存订阅');
    assert.equal(await id('inspectName').textContent(),'旅行线路');assert.match(await id('inspectQuota').textContent(),/36 GB.*200 GB/);
    assert.match(await id('inspectHelp').textContent(),/策略组保留 2 \/ 3 个，跳过 1 个/);
    assert.equal(await id('importUrl').inputValue(),'');assert.equal(await count('commitImport'),0);
    assert.equal((await state()).profiles.length,0);assert.equal(await id('inspectChoice').textContent(),'[高级] 美国 03');
    assert.match(await id('skipItems').textContent(),/第 21 项.*敏感信息/);
    await validate();await shot('remote-preview');
    await click('clAccept');await page.waitForSelector('#profilesPage .cl-node');
    assert.equal(await count('commitImport'),1);assert.equal(await id('skipItems').textContent(),'');
    assert.equal(await page.evaluate(()=>JSON.stringify(localStorage).includes('SYNTHETIC_SECRET')||document.documentElement.innerHTML.includes('SYNTHETIC_SECRET')),false);
    assert.equal(await id('importUrl').inputValue(),'');
    assert.equal(await page.locator('.cl-node').count()<40,true);
    assert.equal(await id('systemProxy').isDisabled(),true);
    await click('quickLocate');await page.waitForSelector('.cl-current');
    await click('manageProfile');await id('intervalProfile').selectOption('12');await click('clAccept');
    await page.waitForFunction(()=>sample.state.profiles[0].interval===12);
    const cancels=await count('discard');
    await click('refreshProfile');await page.waitForSelector('#changeChoice:not([hidden])');
    assert.match(await id('changeGroups').textContent(),/另有 2 个/);
    assert.match(await id('changeImpact').textContent(),/连接参数会变化.*取消固定 2 个节点.*1 个已移除.*1 个参数变化.*1 个策略组.*2043.*2048.*条数不变/);
    assert.equal(await id('changeImpact').getAttribute('data-review'),'true');
    assert.match(await id('changeHelp').textContent(),/策略组保留 3 \/ 3 个/);
    assert.match(await id('skipItems').textContent(),/第 4 项.*缺少必要字段.*第 9 项/);
    assert.equal(await count('commitChanges'),0);await validate();await shot('versions');
    await click('clCancel');await page.waitForFunction(n=>sample.queue.filter(x=>x.action==='discard').length>n,cancels);
    assert.equal(await count('commitChanges'),0);assert.equal(await id('changeNode').textContent(),'');
    assert.equal(await id('changeImpact').count(),0);
    await page.evaluate(()=>sample.send({type:'clientChanges',requestId:0,id:'A',ticket:'stale',rollback:false}));
    assert.equal(await id('clientDialog').isVisible(),false);
    await click('refreshProfile');await page.waitForSelector('#changeChoice:not([hidden])');await click('clAccept');
    await page.waitForFunction(()=>sample.state.profiles[0].hasPrevious);
    assert.equal(await count('commitChanges'),1);
    await click('manageProfile');await click('previousProfile');await page.waitForSelector('#changeChoice:not([hidden])');
    assert.match(await id('changeImpact').textContent(),/回退后，启动线路保持不变.*1 个节点全部保留/);
    assert.equal(await id('changeImpact').getAttribute('data-review'),'false');
    assert.match(await id('changeHelp').textContent(),/暂停定时更新/);await validate();
    await click('clAccept');await page.waitForFunction(()=>sample.state.profiles[0].interval===0);
    assert.equal(await count('commitChanges'),2);assert.equal(await count('start'),0);
    await click('powerToggle');await page.waitForFunction(()=>sample.state.running);
    assert.equal(await count('takeover'),0);await validate();await shot('profile');
    await page.evaluate(()=>{
      sample.state.worker={available:true,refresh:false,phase:'paused',detail:'组件等待关闭 TUN 后恢复'};
      sample.update();
    });
    await page.waitForFunction(()=>document.querySelector('#clientBanner').textContent.includes('组件等待'));
    assert.equal(await id('refreshWorkers').isDisabled(),true);
    await page.evaluate(()=>{Object.assign(sample.state.worker,{phase:'ready',refresh:true,detail:''});sample.state.deferredUpdates=2;sample.update()});
    await page.waitForFunction(()=>document.querySelector('#clientBanner').textContent.includes('2 份订阅'));
    await click('refreshWorkers');await click('clCancel');
    assert.equal(await count('refreshWorkers'),0);
    await click('refreshWorkers');await click('clAccept');
    await page.waitForFunction(()=>sample.queue.some(x=>x.action==='refreshWorkers'&&x.confirmed&&x.id===sample.state.profileId&&x.epoch===sample.state.epoch));
    await page.evaluate(()=>{sample.state.deferredUpdates=0;sample.state.worker=null;sample.update()});
    await id('clNodeList').evaluate(e=>e.scrollTop=e.scrollHeight);
    await page.waitForFunction(()=>document.querySelector('#clNodeList').textContent.includes('尾项'));
    await id('quickFilter').fill('日本 02');await page.locator('.cl-test').first().click();
    await page.waitForFunction(()=>document.querySelector('.cl-test')?.textContent==='87 ms');
    assert.equal(await count('pick'),0);
    await page.locator('.cl-use').first().click();await click('clCancel');assert.equal(await count('pick'),0);
    await page.locator('.cl-use').first().click();await click('clAccept');
    await page.waitForFunction(()=>sample.state.selected.includes('日本 02'));
    await click('quickLocate');await click('systemProxy');await validate();await shot('confirm');await click('clCancel');
    assert.equal(await count('takeover'),0);
    if(full){
      const flip=async mode=>{
        await page.click('[data-client-mode='+mode+']');
        await page.waitForFunction(v=>sample.state.mode===v&&!sample.state.busy,mode);
      };
      await flip('rule');await click('systemProxy');
      assert.match(await id('clQuestion').textContent(),/保持原代理运行[\s\S]*当前规则.*Cloudflare HTTPS.*可能直连.*保留原代理/);
      await validate();await shot('confirm-rule');await click('clCancel');
      await flip('direct');await click('systemProxy');
      assert.match(await id('clQuestion').textContent(),/只检查本机端口/);
      assert.doesNotMatch(await id('clQuestion').textContent(),/Cloudflare/);
      await click('clCancel');await flip('global');
      assert.equal(await count('takeover'),0);
      await click('systemProxy');
      await page.evaluate(()=>{sample.state.takeoverKey='b'.repeat(32);sample.update()});
      await click('clAccept');assert.match(await id('clDialogError').textContent(),/已变化/);
      assert.equal(await count('takeover'),0);await click('clCancel');
      await page.evaluate(()=>{sample.slowHandoff=true});
      for(const close of ['clCancel','clClose','Escape']){
        await click('systemProxy');await click('clAccept');
        await page.waitForFunction(()=>!!sample.manual);
        await page.evaluate(()=>sample.send({type:'clientResult',action:'takeover',ok:true,requestId:sample.manual.requestId+7,message:'stale'}));
        assert(await id('clAccept').isDisabled());
        if(close==='Escape')await page.keyboard.press('Escape');else await click(close);
        await page.waitForFunction(()=>!sample.manual);
        assert.equal((await state()).lease,'external');
        assert(!await id('clAccept').isVisible());
      }
      assert.equal(await count('cancelTakeover'),3);
      await page.evaluate(()=>{sample.slowHandoff=false});
    }
    const handoff=await state();
    await click('systemProxy');
    assert.match(await id('clQuestion').textContent(),handoff.mode==='global'?/Cloudflare.+HTTPS/:handoff.mode==='rule'?/当前规则.*Cloudflare.+HTTPS.*可能直连/:/只检查本机端口/);
    assert.match(await id('clQuestion').textContent(),/接管后会再检查端口/);
    await click('clAccept');await page.waitForFunction(()=>sample.state.lease==='owned');
    const request=await page.evaluate(()=>sample.queue.filter(m=>m.action==='takeover').at(-1));
    assert.equal(request.mode,handoff.mode);assert.equal(request.previous,handoff.selected);
    assert.equal(request.lease,handoff.lease);assert.equal(request.epoch,handoff.epoch);
    await page.click('[data-client-mode=direct]');await click('clCancel');assert.equal((await state()).mode,'global');
    await click('systemProxy');assert.equal(await id('clRetireLocal').isVisible(),true);
    assert.equal(await id('clAccept').innerText(),'恢复代理');await validate();await shot('exit-option');
    await click('clAccept');await page.waitForFunction(()=>sample.state.lease==='external');
    assert.equal(await count('retireLocal'),0);assert.equal(await count('restore'),1);
    assert.deepEqual(await page.evaluate(()=>sample.queue.find(m=>m.action==='restore')),{type:'client',action:'restore',epoch:handoff.epoch,confirmed:true});
    await click('systemProxy');await click('clAccept');await page.waitForFunction(()=>sample.state.lease==='owned');
    const owned=await state();
    const patch=values=>page.evaluate(data=>{Object.assign(sample.state,data);sample.update()},values);
    const choose=async()=>{await click('systemProxy');await click('clRetireLocal')};
    await choose();assert.equal(await id('clRetireLocal').isVisible(),false);
    assert.equal(await page.evaluate(()=>document.activeElement.id),'clCancel');
    assert.match(await id('clQuestion').textContent(),/当前连接保持.*停止内核.*退出星轨.*手动结束接管.*关闭 Windows 手动代理.*旧地址和例外.*仅本次接管.*其他客户端会保留/s);
    assert.equal(await page.evaluate(ticket=>document.documentElement.innerHTML.includes(ticket)||JSON.stringify(localStorage).includes(ticket),owned.localExitTicket),false);
    await validate();await shot('exit-confirm');await click('clCancel');
    assert.equal(await count('retireLocal'),0);assert.equal(await count('restore'),1);
    if(full){
      for(const bad of [{localExitTicket:''},{localExitTicket:'short'},{localExitTicket:' '.repeat(32)},{lease:'recoverable'},{testing:true},
          {busy:true},{uncertain:true},{parallel:true},{tun:{active:true}},{tun:{trialBusy:true}}]){
        await patch(bad);await page.evaluate(()=>document.querySelector('#systemProxy').click());
        assert.equal(await id('clRetireLocal').isVisible(),false,JSON.stringify(bad));
        if(await id('clientDialog').isVisible())await click('clCancel');
        await patch({...owned,parallel:false,uncertain:false,tun:null});
      }
      await click('systemProxy');await patch({localExitTicket:'b'.repeat(32)});
      assert.equal(await id('clientDialog').isVisible(),false);
      await patch(owned);
      for(const changed of [{localExitTicket:'c'.repeat(32)},{selected:'另一条线路'},{mode:'rule'},{busy:true},{lease:'conflict'},{tun:{active:true}}]){
        await choose();await patch(changed);assert.equal(await id('clientDialog').isVisible(),false);
        await patch({...owned,tun:null});
        await page.evaluate(()=>document.querySelector('#clAccept').click());
      }
      await choose();await page.keyboard.press('Escape');assert.equal(await id('clientDialog').isVisible(),false);
      assert.equal(await count('retireLocal'),0);assert.equal(await count('restore'),1);
      await choose();await page.evaluate(()=>sample.rejectExit=true);await click('clAccept');
      await page.waitForSelector('#clientDialog:not([open])',{state:'attached'});
      assert.equal(await id('systemProxy').innerText(),'恢复原代理');assert.equal(await count('retireLocal'),1);
      await page.evaluate(()=>sample.rejectExit=false);
    }
    await choose();await page.evaluate(()=>{const b=document.querySelector('#clAccept');b.click();b.click()});
    await page.waitForFunction(()=>sample.state.localRetired);
    assert.deepEqual(await page.evaluate(()=>sample.queue.filter(m=>m.action==='retireLocal').at(-1)),
      {type:'client',action:'retireLocal',ticket:owned.localExitTicket,id:owned.profileId,epoch:owned.epoch,confirmed:true});
    assert.equal(await count('retireLocal'),full?2:1);assert.equal(await count('restore'),1);
    assert.equal((await state()).lease,'owned');assert.equal((await state()).running,true);
    assert.equal(await id('systemProxy').innerText(),'关闭系统代理');
    assert.match(await id('clientBanner').innerText(),/关闭 Windows 手动代理/);await validate();await shot('exit-saved');
    await click('powerToggle');assert.match(await id('clQuestion').innerText(),/关闭 Windows 手动代理/);await click('clCancel');
    assert.equal(await count('stop'),0);await click('systemProxy');assert.equal(await id('clRetireLocal').isVisible(),false);
    assert.match(await id('clQuestion').innerText(),/关闭 Windows 手动代理.*旧地址和例外/);
    assert.equal(await id('clAccept').innerText(),'关闭系统代理');await click('clAccept');
    await page.waitForFunction(()=>sample.state.lease==='off');
    assert.equal(await count('restore'),2);assert.equal(await id('systemProxy').innerText(),'接管系统代理');
    await click('editNetwork');await id('clientRules').fill('example.org DIRECT\n=api.example.net PROXY\nads.example.net REJECT');
    await id('previewHost').fill('www.example.org');await click('previewRule');
    await page.waitForSelector('#ruleOutput:not(:empty)');await validate();await shot('rule');
    await id('clientPort').fill('1000');await click('clAccept');assert.equal(await count('network'),0);
    assert.equal(await id('clientCloseOld').isChecked(),false);
    await id('clientCloseOld').check();
    await id('clientPort').fill('0');await click('clAccept');await page.waitForFunction(()=>sample.state.pending);
    assert.equal((await state()).network.closeOld,true);
    await page.waitForSelector('#clientBanner');await validate();
    await click('connectionsNav');await page.waitForFunction(()=>sample.later.length>0);
    await click('profilesNav');await click('connectionsNav');await page.waitForFunction(()=>sample.later.length>1);
    await page.evaluate(()=>sample.connect(0,'STALE'));assert.equal((await id('connectionsPage').textContent()).includes('STALE'),false);
    await page.evaluate(()=>sample.connect(1,'ACTIVE'));await page.waitForFunction(()=>document.getElementById('connectionsPage').textContent.includes('ACTIVE'));
    await shot('connections');await validate();
    await click('overview');await enterProfessional(page);await validate();await shot('live');
    if(full){
      await page.evaluate(()=>sample.route(true));await click('nodesNav');
      assert.equal(await page.locator('#nodeList .node-row').count(),80);
      await page.locator('.node-pager button').last().click();
      assert.equal(await page.locator('.node-pager span').textContent(),'2 / 26 页');
      await id('nodeQuery').fill('尾项');
      assert.equal(await page.locator('#nodeList .node-row').count(),1);
      await click('dismiss');
      assert.equal(await page.locator('#nodeList .node-row').count(),0);
      await page.evaluate(()=>sample.send({type:'snapshot',epoch:0,generation:500,data:{Node:'STALE'}}));
      assert.equal((await id('nodeTitle').textContent()).includes('STALE'),false);
      await page.evaluate(()=>sample.send({type:'windowState',hidden:true,compact:false,lowMemory:true}));
      await page.waitForTimeout(200);await page.evaluate(()=>sample.send({type:'windowState',hidden:false,compact:false,lowMemory:false}));
      await page.waitForSelector('#shell:not(.low-memory)');
    }
    await click('profilesNav');await click('powerToggle');await click('clAccept');await page.waitForSelector('body.client-idle');
    await click('manageProfile');await click('deleteProfile');await click('clAccept');await page.waitForFunction(()=>sample.state.profiles.length===0);
    await page.waitForSelector('#clEmpty');await validate();
    assert.deepEqual(errors,[]);
    console.log('Passed',theme,width+'x'+height,'two sessions, 2048-node virtual list, import, preview, proxy confirmations, stale responses');
  }catch(e){console.error('Issues:',errors);await shot('failure');throw e}finally{await page.close()}
}
(async()=>{
  const browser=await chromium.launch({executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',headless:true});
  try{for(const x of [[1272,836,'midnight',true],[922,560,'glacier',true],[1440,900,'aurora'],[1120,675,'space'],[1680,960,'tactical']])await run(browser,...x)}
  finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
