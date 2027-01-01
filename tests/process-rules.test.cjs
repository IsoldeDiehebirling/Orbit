'use strict';
// Local files and synthetic WebView messages only. No installed profile,
// controller, live connections, DNS lookups, clipboard or remote resources.
const {chromium}=require('../build/qa/node_modules/playwright-core');
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const root=path.resolve(__dirname,'..'),dest=path.join(root,'build','day432','process-rules');
fs.mkdirSync(dest,{recursive:true});
const initial='# 保留开头\nexample.org DIRECT\nPROCESS-NAME-WILDCARD,*.exe,REJECT\n';
function bridge({theme,initial}) {
  localStorage.setItem('orbit.prefs.v1',JSON.stringify({theme,animate:false,motion:'reduce'}));
  const listeners=[],queue=[],selected='示例线路';
  const send=data=>listeners.forEach(fn=>fn({data:structuredClone(data)}));
  const s={sequence:0,epoch:1,running:true,status:'running',tun:{phase:'off',admin:false,integrated:true},
    testing:false,busy:false,profileId:'A',preferred:'A',selected,port:17897,
    engine:'native',version:'7.8.31',mode:'global',lease:'owned',profiles:[{
      id:'A',revision:17,name:'示例配置',count:1,selected,updated:Date.now(),regions:1,remote:false,
      available:1,used:0,total:0,pins:[],autoCount:0,skipped:0,choices:[],useProvider:false,
      routeInfo:{usable:false,total:0,skipped:0,warnings:[]}}],
    network:{dns:'system',port:0,ipv6:false,rules:initial},operation:'',pinsSupported:true,selectionIds:true,
    route:[selected],choices:[],startedAt:Date.now()-8e4,applied:{dns:'system'}};
  const update=()=>{s.sequence++;send({type:'clientState',state:s})};
  const rows=['Media Player.exe','未知应用','C:\\private\\path.exe','inject.exe,REJECT',
    '播放器.exe','invalid-protocol.exe',' secret.exe','x.exe\nREJECT']
    .map((app,i)=>({app,network:i===4?'UDP':i===5?'ICMP':'TCP',chain:selected,rule:'Global',
       down:11234-i*100,up:421,host:'private.invalid',started:Date.now()-2e3}));
  function recv(m){
    if(m.type==='ready'){update();return}
    if(m.type!=='client')return;
    queue.push(m);
    if(m.action==='state')update();
    if(m.action==='connections')send({type:'connectionRows',epoch:s.epoch,requestId:m.requestId,rows});
    if(m.action==='nodes')send({type:'clientNodes',id:m.id,requestId:m.requestId,nodes:[],groups:[],error:''});
    if(m.action==='network'){
      s.network.rules=m.rules;update();
      send({type:'clientResult',action:'network',ok:true,message:'模拟保存',requestId:m.requestId,id:m.id||''});
    }
  }
  window.chrome=window.chrome||{};
  chrome.webview={addEventListener:(_,fn)=>listeners.push(fn),postMessage:m=>setTimeout(()=>recv(structuredClone(m)),0)};
  window.fixture={s,send,update,queue};
}
async function run(browser,width,height,theme){
  const page=await browser.newPage({viewport:{width,height},deviceScaleFactor:1,offline:true});
  page.setDefaultTimeout(5000);
  const errors=[];
  page.on('pageerror',e=>errors.push(e.message));
  await page.route('**/*',r=>{
    const u=new URL(r.request().url());
    if(u.origin!=='https://orbit.local'||!/^\/(earth\/)?[a-z][a-z0-9_-]*\.(css|jpg|html|js)$/.test(u.pathname)){
      errors.push(u.origin);return r.abort();
    }
    return r.fulfill({path:path.join(root,u.pathname.startsWith('/earth/')?'assets':'web',u.pathname)});
  });
  const by=n=>page.locator('#'+n),click=n=>by(n).click(),read=()=>by('clientRules').inputValue();
  const row=app=>page.locator('#connectionsPage tbody tr').filter({hasText:app}).first();
  const enter=async(app,context=false)=>{
    await row(app).locator('.cn-why').click({button:context?'right':'left'});
    await page.locator('.cn-detail[open] .cn-process-edit').click();
    await by('procAction').waitFor();
  };
  const preview=async()=>{
    const prev=await page.evaluate(()=>fixture.queue.length);
    await click('procPreview');
    return (await page.waitForFunction(n=>fixture.queue.slice(n).find(x=>x.action==='preview'),prev)).jsonValue();
  };
  const reply=(m,action='DIRECT',line=2,error='')=>page.evaluate(data=>fixture.send(data),{
    type:'rulePreview',requestId:m.requestId,error,reply:{match:'第 '+line+' 行 · 进程名',action,certain:true}});
  const shot=name=>page.screenshot({path:path.join(dest,theme+'-'+name+'.png')});
  const bounds=async()=>assert.deepEqual(await page.evaluate(()=>{
    const selector='.cn-detail[open] .cn-process,#procRules,.pr-editor,.pr-fields,.pr-position,.pr-actions,.pr-candidate';
    return Array.from(document.querySelectorAll(selector)).filter(el=>{
      const r=el.getBoundingClientRect();
      return r.width>0&&(r.left<-.75||r.right>innerWidth+.75||el.scrollWidth>el.clientWidth+2);
    }).map(el=>[el.className,el.clientWidth,el.scrollWidth]);
  }),[]);
  try{
    await page.addInitScript(bridge,{theme,initial});
    await page.goto('https://orbit.local/index.html');
    await page.locator('.pm-tabs [data-act=activity]').click();
    await page.locator('.pm-netactions [data-act=connections]').click();
    await row('Media Player.exe').waitFor();
    if(theme==='midnight'){
      for(const name of ['未知应用','path.exe','inject.exe','invalid-protocol.exe','secret.exe','x.exe']){
        await row(name).locator('.cn-why').click();
        assert(await page.locator('.cn-detail[open] .cn-process-edit').isDisabled(),name);
        await page.keyboard.press('Escape');
      }
      await page.locator('.cn-shield').click();
      await page.locator('#connectionsPage tbody tr .cn-why').first().click();
      assert.equal(await page.locator('.cn-detail[open] .cn-process-edit').count(),0);
      await page.keyboard.press('Escape');await page.locator('.cn-shield').click();
    }
    await row('Media Player.exe').locator('.cn-why').click({button:'right'});
    await page.locator('.cn-detail[open] .cn-process-edit').waitFor();
    await bounds();await shot('entry');
    await page.locator('.cn-detail[open] .cn-process-edit').click();
    assert.equal(await read(),initial);
    assert.equal(await by('procNames').inputValue(),'Media Player.exe');
    assert.equal(await by('procRank').inputValue(),'2');
    assert.match(await page.locator('.pr-warn').textContent(),/通配.*上移/);
    assert.match(await page.locator('.pr-scope').textContent(),/全局模式/);
    await by('procTarget').fill('https://name:password@example.com/path');
    assert(await by('procPreview').isDisabled());
    await by('procTarget').fill('');
    await by('procNames').evaluate(el=>el.add(new Option('Injected.exe','Injected.exe')));
    await by('procNames').selectOption('Injected.exe');
    assert(await by('procPreview').isDisabled());
    await by('procNames').selectOption('Media Player.exe');
    await page.evaluate(()=>{fixture.s.busy=true;fixture.update()});
    assert(await by('procPreview').isDisabled());
    await page.evaluate(()=>{fixture.s.busy=false;fixture.update()});
    assert(await by('procPreview').isEnabled());
    await by('procAction').selectOption('DIRECT');
    const stale=await preview();
    await click('procUp');await click('procUp');
    assert.match(await page.locator('.pr-warn').textContent(),/应用规则优先/);
    await reply(stale);
    assert(await by('procApply').isDisabled());
    const q=await preview();
    assert.equal(q.host,'example.com');assert.equal(q.network,'TCP');
    assert.equal(q.process,'Media Player.exe');
    assert.doesNotMatch(JSON.stringify(q),/private\.invalid|path\.exe|inject\.exe|ticket/);
    assert.equal(q.rules,initial.replace('example.org','PROCESS-NAME,Media Player.exe,DIRECT\nexample.org'));
    await reply(q);
    assert.equal(await by('procResult').getAttribute('data-tone'),'ok');
    await bounds();await shot('preview');await click('procApply');
    assert.equal(await read(),q.rules);
    await click('procUndo');assert.equal(await read(),initial);
    const existing='sample.net DIRECT\n\n  process-name , MEDIA PLAYER.EXE , reject   # 保留注释\n';
    await by('clientRules').fill(existing);
    assert.equal(await by('procAction').inputValue(),'REJECT');await click('procUp');
    await by('procAction').selectOption('PROXY');await by('procTarget').fill('test.invalid');
    const next=await preview();
    assert.equal(next.host,'test.invalid');
    assert.equal(next.rules,'  process-name , MEDIA PLAYER.EXE , PROXY   # 保留注释\nsample.net DIRECT\n\n');
    await reply(next,'PROXY',1);await click('procApply');
    assert.equal(await read(),next.rules);
    await by('clientRules').fill(existing+'PROCESS-NAME,Media Player.exe,DIRECT');
    assert(await by('procUndo').isHidden());assert(await by('procPreview').isDisabled());
    assert.match(await page.locator('.pr-warn').textContent(),/重复/);
    await by('clientRules').fill(Array.from({length:256},(_,i)=>i+'.test DIRECT').join('\n'));
    assert(await by('procPreview').isDisabled());
    assert.match(await page.locator('.pr-warn').textContent(),/256/);
    await by('clientRules').fill('');
    const empty=await preview();assert.equal(empty.rules,'PROCESS-NAME,Media Player.exe,PROXY');
    await reply(empty,'PROXY',1);await click('procApply');await click('procUndo');
    assert.equal(await read(),'');
    await by('clientRules').fill('PROCESS-NAME,Second.exe,DIRECT');
    await by('procNames').selectOption('Second.exe');
    assert.equal(await by('procAction').inputValue(),'DIRECT');
    await by('procAction').selectOption('REJECT');
    const second=await preview();
    assert.equal(second.network,'');assert.equal(second.process,'Second.exe');
    assert.equal(second.rules,'PROCESS-NAME,Second.exe,REJECT');
    await page.evaluate(requestId=>fixture.send({type:'rulePreview',requestId,
      reply:{action:'REJECT',match:'第 1 行 · 进程名'}}),second.requestId);
    assert(await by('procApply').isDisabled());
    await by('procNames').selectOption('Media Player.exe');
    await by('clientRules').fill(existing);
    const pending=await preview();await by('clientRules').fill(initial);await reply(pending);
    assert(await by('procApply').isDisabled());assert.equal(await read(),initial);
    const invalid=await preview();await reply(invalid,'DIRECT',2,'第 1 行格式有误');
    assert(await by('procApply').isDisabled());assert.match(await by('procResult').textContent(),/格式/);
    await click('clCancel');
    assert.equal(await by('procNames').textContent(),'');assert.equal(await by('procTarget').inputValue(),'');
    assert.equal(await page.evaluate(()=>fixture.queue.filter(x=>x.action==='network').length),0);
    await enter('播放器.exe');
    assert.equal(await by('procNames').inputValue(),'播放器.exe');
    await by('procAction').selectOption('REJECT-DROP');
    const udp=await preview();
    assert.equal(udp.network,'UDP');await reply(udp,'REJECT',3);
    assert.equal(await by('procResult').getAttribute('data-tone'),'warn');
    if(theme==='midnight'){
      await click('procApply');await click('clAccept');
      const save=await (await page.waitForFunction(()=>fixture.queue.find(x=>x.action==='network'))).jsonValue();
      assert.equal(save.rules,udp.rules);assert(!('process' in save));
    }else{
      await page.evaluate(()=>{fixture.s.epoch++;fixture.update()});
      assert(await by('procRules').isHidden());assert.equal(await read(),initial);
    }
    assert.deepEqual(errors,[]);
    console.log('OK',theme,width+'x'+height);
  }catch(error){await shot('failure');console.error(errors);throw error}
  finally{await page.close()}
}
(async()=>{
  const browser=await chromium.launch({executablePath:'C:/Program Files/Google/Chrome/Application/chrome.exe',
    headless:true,args:['--disable-background-networking','--disable-component-update','--disable-sync']});
  try{await run(browser,1280,844,'midnight');await run(browser,922,560,'glacier')}
  finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});

