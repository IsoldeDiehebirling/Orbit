'use strict';
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const read=file=>fs.readFileSync(path.resolve(__dirname,'..','web',file),'utf8');
(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:process.env.ORBIT_CHROME||
    'C:/Program Files/Google/Chrome/Application/chrome.exe',args:['--disable-background-networking']});
  const faults=[];
  try{
    const template=read('index.html').replace(/<meta [^>]*Content-Security-Policy[^>]*>/gi,'')
      .replace(/<script[^>]*>[\s\S]*?<\/script>/g,'')
      .replace(/<link[^>]*href="([\w.-]+\.css)[^"]*"[^>]*>/g,(link,file)=>'<style'+(link.match(/\smedia\s*=\s*(?:"[^"]*"|'[^']*')/i)?.[0]||'')+'>'+read(file)+'</style>')
      .replace(/<link[^>]*>/g,'');
    const p=await browser.newPage({offline:true,viewport:{width:990,height:700}});
    p.setDefaultTimeout(3000);
    p.on('pageerror',e=>faults.push(e.message));await p.route('**/*',q=>q.abort());
    await p.setContent(template);
    for(const file of ['rule-link.js','rule-merge.js','client.js'])await p.addScriptTag({content:read(file)});
    await p.evaluate(()=>{
      window.OrbitRegions={};window.OrbitMotion={change(){},accent(){}};
      window.OrbitPolicies=class {constructor(){this.dialog={open:false}}};
      window.OrbitConnections=class {setVisible(){}update(){}};
      const posted=[];const c=new OrbitClient({post:m=>posted.push(m),notify(){},record(){},navigate(){},
        getOrigin:()=>'',onProfile(){},onSession(){}});
      const state={running:false,engine:'native',epoch:1,profiles:[],mode:'global',selected:'',lease:'off',
        network:{port:0,ipv6:true,closeOld:false,dns:'system',rules:'existing.example DIRECT'}};
      c.receive({type:'clientState',state});c.settings();
      window.fixture={posted,c,state};
    });
    const e=id=>p.locator('#'+id);
    await e('ruleMerge').locator('summary').click();
    await e('mergeYaml').fill('prepend-rules:\n - DOMAIN,abc.example,PROXY');
    const preview=()=>e('mergePreview').click();
    const reply=()=>p.evaluate(()=>{
      const {posted,c}=fixture,q=posted.filter(m=>m.action==='ruleMerge').at(-1);
      c.receive({type:'ruleMerge',requestId:q.requestId,epoch:q.epoch,error:'',
        review:{result:'DOMAIN,abc.example,PROXY\n'+q.current,before:1,after:2,front:1,tail:0,replace:false}});
    });
    await preview();await e('clientRules').fill('changed.example DIRECT');await reply();
    assert(await e('mergeApply').isHidden(),'stale draft');
    await preview();await reply();
    assert(await e('mergeApply').isVisible(),'explicit review');
    assert.equal(await e('clientRules').inputValue(),'changed.example DIRECT');
    assert.equal(await e('mergeResult').inputValue(),'DOMAIN,abc.example,PROXY\nchanged.example DIRECT');
    const layout=await p.evaluate(()=>{
      const el=document.getElementById('ruleMerge');return el.scrollWidth-el.clientWidth;
    });
    assert(layout<=1,'compact layout');
    await e('mergeApply').click();assert((await e('clientRules').inputValue()).startsWith('DOMAIN,abc.'));
    await e('mergeUndo').click();assert.equal(await e('clientRules').inputValue(),'changed.example DIRECT');
    await e('mergeYaml').fill('rules: [bad]');
    await p.evaluate(()=>{fixture.c.connections.private=true;fixture.c.visibility('profiles',true)});
    assert(await e('ruleMerge').isHidden());assert.equal(await e('mergeYaml').inputValue(),'');
    const writes=await p.evaluate(()=>fixture.posted.filter(x=>x.action==='network'||x.action==='policy'));
    assert.equal(writes.length,0);assert.deepEqual(faults,[]);
    console.log('PASS local YAML preview, stale reply, apply and undo, privacy and width');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
