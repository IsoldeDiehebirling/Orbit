'use strict';
// Entirely synthetic. No native picker, controller, file library or network.
const {strict:assert}=require('node:assert');
const fs=require('node:fs'),path=require('node:path');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'),out=path.join(root,'build','vault4');
const source=file=>fs.readFileSync(path.join(root,'web',file),'utf8');
const html=source('index.html');
// Inlining CSS must not activate stylesheets disabled with media="not all".
const styles=[...html.matchAll(/<link\b(?![^>]*\bmedia\s*=\s*["']\s*not\s+all\s*["'])[^>]*\bhref="([\w.-]+\.css)(?:\?[^"]*)?"/gi)].map(m=>m[1]);
if(!styles.includes('vault4.css'))styles.push('vault4.css');
fs.mkdirSync(out,{recursive:true});
const profiles=[
  {id:'one',revision:3,name:'北方专线',groupCount:6,count:48,available:41,remote:true,selected:'NEVER-SHOW-NODE'},
  {id:'two',revision:12,name:'夜间优选',groupCount:2,count:6,available:6,remote:false},
  {id:'three',revision:5,name:'旅行备用',groupCount:4,count:16,available:15,remote:true}
];
const rows=[
  {index:0,name:'跨洋线路',remote:true,count:40,available:37,groups:4,duplicate:false,sameSource:false},
  {index:1,name:'大学网络',remote:false,count:5,available:5,groups:3,duplicate:true,sameSource:false},
  {index:2,name:'航线旧版',remote:true,count:12,available:12,groups:2,duplicate:false,sameSource:true},
  {index:3,name:'本地副本',remote:false,count:17,available:0,groups:0,duplicate:false,sameSource:false}
];
const ticket='7'.repeat(32),late='9'.repeat(32),other='a'.repeat(32);
const d='#vault4Dialog',open='#openVault4',restore='#v4Tab1',save='#v4Tab0',ok=d+' .v4-apply';
async function local(browser){
  const page=await browser.newPage({viewport:{width:1080,height:800},locale:'zh-CN',reducedMotion:'reduce',offline:true,serviceWorkers:'block'});
  const errors=[];
  page.setDefaultTimeout(2400);page.on('pageerror',e=>errors.push(e.message));
  await page.route('**/*',r=>{errors.push('external resource');return r.abort()});
  try{
    await page.setContent('<!doctype html><html lang="zh-CN"><meta charset="utf-8"><body><button id="openVault4" class="cl-safe" style="width:210px">加密备份与恢复</button></body></html>');
    await page.addStyleTag({content:styles.map(source).join('\n')});
    await page.addScriptTag({content:source('vault4.js')});
    await page.evaluate(profiles=>{
      window.commands=[];window.notes=[];
      window.client={state:{profiles,epoch:7,profileId:'one',running:true},page:'profiles',id:'two',serial:0,visible:true,
        send:(action,data)=>commands.push({action,...structuredClone(data)}),notify:(text,style)=>notes.push({text,style})};
      const native=window.setTimeout;
      window.setTimeout=(fn,n,...rest)=>{
        if(n===120000)window.expire=fn;
        return native(fn,n,...rest);
      };
      window.vault=OrbitVault.attach(client);
    },profiles);
    const click=selector=>page.locator(selector).click(),key=k=>page.keyboard.press(k);
    const last=()=>page.evaluate(()=>commands.at(-1)),sent=()=>page.evaluate(()=>commands.length);
    const recv=m=>page.evaluate(m=>vault.receive(m),m);
    const view=()=>page.locator(d).innerText(),present=()=>page.locator(d).count();
    const screenshot=name=>page.locator(d).screenshot({path:path.join(out,name+'.png'),animations:'disabled'});
    const all=page.locator(d+' .v4-tools button').last();
    const boxes=page.locator(d+' input');
    const marks=()=>boxes.evaluateAll(items=>items.map(x=>[x.checked,x.disabled]));
    const sync=change=>page.evaluate(fields=>{Object.assign(client,fields);vault.sync()},change);
    const cancel=async()=>{await key('Escape');await page.waitForSelector(d,{state:'detached'})};
    const result=(cmd,ok=true,message='已处理')=>recv({type:'clientResult',action:cmd.action,requestId:cmd.requestId,ok,message});
    const preview=(cmd,more={})=>recv({type:'backupPreview',requestId:cmd.requestId,epoch:7,ticket,capacity:4,rows,...more});
    const pickFile=async()=>{
      await click(ok);
      const cmd=await last();
      assert.deepEqual(cmd,{action:'backupOpen',confirmed:true,requestId:cmd.requestId});
      return cmd;
    };
    const load=async(more={})=>{
      const cmd=await pickFile();
      await preview(cmd,more);
      assert(await page.locator(ok).isDisabled());
      await result(cmd);
    };
    const layout=async()=>{
      const issues=await page.evaluate(()=>{
        const dialog=document.getElementById('vault4Dialog'),issues=[];
        for(const node of [dialog,...dialog.querySelectorAll('button,.v4-tools,.v4-row,.v4-name,.v4-detail,.v4-body,.v4-footer,.v4-head,.v4-tabs,.v4-intro,.v4-details')]){
          const rect=node.getBoundingClientRect();
          if(!rect.height)continue;
          if(node.scrollWidth>node.clientWidth+2)issues.push(node.className+' overflow');
          if((node===dialog||node.matches('.v4-apply,.v4-footer,.v4-exit,.v4-tabs'))&&
              (rect.bottom>innerHeight+1||rect.right>innerWidth+1||rect.left<0||rect.top<0))issues.push(node.className+' clipped');
        }
        return issues;
      });assert.deepEqual(issues,[]);
    };
    assert.equal(await recv({type:'backupUnknown'}),false);
    assert.equal(await recv({type:'clientResult',action:'start'}),false);
    await click(open);assert.equal(await sent(),0);
    assert.equal(await page.evaluate(()=>document.activeElement.id),'v4Tab0');
    assert((await view()).includes('仅本机当前 Windows 用户'));
    assert((await view()).includes('主 HTTPS'));assert(!(await view()).includes('NEVER-SHOW-NODE'));
    assert.deepEqual(await marks(),[[false,false],[true,false],[false,false]]);
    await layout();await screenshot('export');
    await boxes.nth(0).focus();await key('Space');
    await click(ok);
    const exported=await last();
    assert.deepEqual(exported,{action:'backupExport',confirmed:true,requestId:1,picks:[{id:'one',revision:3},{id:'two',revision:12}]});
    await key('Escape');assert.equal(await present(),1);
    await result(exported,true,'C:\\somewhere\\sensitive');
    assert.equal(await present(),0);assert.equal(await page.evaluate(()=>document.activeElement.id),'openVault4');
    assert.equal(await page.evaluate(()=>notes.length===1&&!JSON.stringify(notes).includes('sensitive')),true);
    await click(open);await all.click();
    assert.deepEqual(await marks(),Array(3).fill([true,false]));
    await all.click();assert(await page.locator(ok).isDisabled());
    await boxes.nth(0).click();const before=await sent();
    await page.evaluate(()=>client.state.profiles[0].revision++);
    await click(ok);assert.equal(await sent(),before);assert((await view()).includes('已更新'));
    await click(ok);const retry=await last();await result(retry,false,'已取消保存');
    assert.equal(await page.locator('.v4-error').isVisible(),false);await cancel();
    console.log('PASS selective export, revision recheck, cancellation, focus, redaction');
    await click(open);await key('ArrowRight');
    assert.equal(await page.evaluate(()=>document.activeElement.id),'v4Tab1');
    await layout();await screenshot('choose');
    const pending=await pickFile();
    await page.evaluate(()=>window.dispatchEvent(new Event('blur')));assert.equal(await present(),1);
    await preview(pending);assert.equal(await boxes.count(),4);assert(await page.locator(ok).isDisabled());
    await result(pending);await layout();await screenshot('restore');
    assert.deepEqual(await marks(),[[true,false],[false,true],[false,false],[true,false]]);
    assert((await view()).includes('已有同订阅'));assert((await view()).includes('已存在'));
    await boxes.nth(2).click();assert((await view()).includes('独立副本'));
    await click(ok);const applied=await last();
    assert.deepEqual(applied,{action:'backupApply',ticket,requestId:applied.requestId,confirmed:true,picks:[0,2,3]});
    await result(applied,true,'unsafe message');assert.equal(await present(),0);
    await result(applied,true);assert.equal(await page.evaluate(()=>notes.length),2);
    await click(open);await click(restore);await load({capacity:1});
    assert.deepEqual(await marks(),[[false,false],[false,true],[false,false],[false,false]]);
    assert((await view()).includes('仅剩 1'));assert(await page.locator(ok).isDisabled());
    await boxes.nth(3).click();
    assert.deepEqual(await marks(),[[false,true],[false,true],[false,true],[true,false]]);
    await click(save);assert.deepEqual(await last(),{action:'discard',ticket});
    await click(restore);await load({capacity:0});
    assert(await page.locator(ok).isDisabled());assert((await view()).includes('配置库已满'));
    await page.getByText('换个文件',{exact:true}).click();
    const replacement=await last();assert.equal(replacement.action,'backupOpen');
    assert.deepEqual(await page.evaluate(()=>commands.at(-2)),{action:'discard',ticket});
    await preview(replacement,{ticket:other,rows:rows.map(r=>({...r,duplicate:true}))});await result(replacement);
    assert(await page.locator(ok).isDisabled());assert((await view()).includes('无需重复恢复'));await cancel();
    assert.deepEqual(await last(),{action:'discard',ticket:other});
    console.log('PASS selective append, same source, duplicates, capacity and replacing a file');
    await click(open);await click(restore);await load();await sync({visible:false});
    assert.equal(await present(),0);assert.deepEqual(await last(),{action:'discard',ticket});
    await sync({visible:true});await click(open);await click(restore);const old=await pickFile();await cancel();
    await preview(old,{ticket:late});assert.deepEqual(await last(),{action:'discard',ticket:late});
    await result(old);assert.equal(await present(),0);
    await click(open);await click(restore);await load();
    await preview(old,{ticket:late});assert.deepEqual(await last(),{action:'discard',ticket:late});
    await page.evaluate(()=>expire());
    assert((await view()).includes('预览已过期'));assert.equal(await boxes.count(),0);
    assert.deepEqual(await last(),{action:'discard',ticket});
    await load();await sync({page:'overview'});
    assert.equal(await present(),0);assert.deepEqual(await last(),{action:'discard',ticket});
    await sync({page:'profiles'});await click(open);await click(restore);await load();
    await page.evaluate(()=>{client.state.epoch++;vault.sync();client.state.epoch--});
    assert.equal(await present(),0);assert.deepEqual(await last(),{action:'discard',ticket});
    await click(open);await click(restore);const malformed=await pickFile();
    await preview(malformed,{rows:[rows[2]]});await result(malformed);
    assert.deepEqual(await last(),{action:'discard',ticket});
    assert((await view()).includes('无法核对预览'));assert.equal(await boxes.count(),0);
    await load();await click(ok);
    const failed=await last();await result(failed,false,'备份内容已变化。');
    assert.deepEqual(await last(),{action:'discard',ticket});assert((await view()).includes('备份内容已变化'));
    await cancel();
    assert(await page.evaluate(()=>{
      for(const name of ['testing','parallel','libraryClosed','runtimeMissing','busy','fault']){
        client.state[name]=true;vault.sync();
        if(vault.open()||!document.getElementById('openVault4').disabled)return false;
        delete client.state[name];
      }
      vault.sync();return true;
    }));
    console.log('PASS hidden window, late replies, expiry, session change, rejection and permission gates');
    await click(open);await key('End');
    assert.equal(await page.evaluate(()=>document.activeElement.id),'v4Tab2');
    assert((await view()).includes('还没有订阅历史'));assert(await page.locator(ok).isDisabled());
    await page.evaluate(()=>{
      window.previews=[];client.checkVersion=(rollback,meta)=>previews.push({rollback,meta});
      for(const item of client.state.profiles)if(item.remote){
        item.hasPrevious=true;
        item.versions=Array.from({length:item.id==='one'?5:2},(_,i)=>({updated:1735000000000-i*86400000,bytes:1100+i}));
      }
      vault.sync();
    });
    assert((await view()).includes('请重新核对所选版本'));assert.equal(await boxes.count(),5);
    await layout();await screenshot('history');
    await boxes.nth(3).click();
    assert.deepEqual(await marks(),[[false,false],[false,false],[false,false],[true,false],[false,false]]);
    const historyCount=await sent();
    await page.evaluate(()=>client.state.profiles[0].revision++);
    await click(ok);assert.equal(await page.evaluate(()=>previews.length),0);
    assert((await view()).includes('请重新核对所选版本'));
    await sync({private:true});
    assert(!(await page.locator(d).innerHTML()).includes('北方专线'));assert(await page.locator(ok).isDisabled());
    await sync({private:false});
    await page.locator('.v4-picker').selectOption({index:1});
    assert.equal(await boxes.count(),2);await boxes.nth(1).click();
    await click(ok);assert.equal(await present(),0);
    assert.deepEqual(await page.evaluate(()=>previews),[{rollback:true,meta:{id:'three',version:2,revision:5}}]);
    assert.equal(await sent(),historyCount);
    await page.evaluate(()=>{client.state.profiles[0].versions[0].bytes=2097153;vault.openHistory()});
    assert.equal(await boxes.count(),2);await cancel();
    await page.evaluate(()=>{client.state.profiles[0].versions[0].bytes=1100});
    console.log('PASS subscription history, single selection, revision changes, redaction and bounded metadata');
    await sync({private:true});await click(open);
    assert(!(await page.locator(d).innerHTML()).includes('夜间优选'));assert((await view()).includes('名称已隐藏'));
    await click(restore);await load();
    assert(!(await page.locator(d).innerHTML()).includes('跨洋线路'));
    assert(await page.locator(d).evaluate(node=>node.hasAttribute('data-private')));
    await sync({private:false});assert((await view()).includes('跨洋线路'));
    await sync({private:true});await screenshot('privacy');
    assert(!(await page.locator(d).innerHTML()).includes('航线旧版'));
    await page.evaluate(()=>vault.dismiss());assert.equal(await present(),0);
    await sync({private:false});
    await page.evaluate(()=>{window.saved=client.state.profiles;client.state.profiles=[];vault.sync()});
    await click(open);assert.equal(await page.evaluate(()=>document.activeElement.id),'v4Tab1');
    await load({rows:[{...rows[0],name:'https://example.invalid/?token=hidden'}]});
    assert(!(await page.locator(d).innerHTML()).includes('example.invalid'));
    await cancel();await page.evaluate(()=>{client.state.profiles=saved;vault.sync()});
    await page.setViewportSize({width:320,height:420});
    await click(open);await click(restore);
    await load({capacity:16,rows:Array.from({length:16},(_,index)=>({...rows[0],index,name:'第 '+index+' 份本地配置'}))});
    await layout();await boxes.nth(15).focus();await key('Space');
    assert.equal(await page.locator(ok).innerText(),'确认追加 15 份');
    await cancel();
    const stages=[[1366,768],[980,560],[800,500],[390,844],[320,560],[680,340]];
    for(const theme of ['midnight','space','tactical','aurora','glacier']){
      await page.evaluate(theme=>document.body.dataset.theme=document.documentElement.dataset.theme=theme,theme);
      for(const [width,height] of stages){
        await page.setViewportSize({width,height});
        await click(open);await layout();await click(restore);await layout();
        await load({rows:rows.map(r=>r.index===0?{...r,name:'本机可辨识的测试长名称'.repeat(5)}:r)});await layout();
        if(theme==='glacier'&&width===390)await screenshot('glacier-narrow');
        if(theme==='aurora'&&width===980)await screenshot('aurora');
        await click('#v4Tab2');await layout();
        if(theme==='midnight'&&width===390)await screenshot('history-narrow');
        await cancel();
      }
    }
    assert.deepEqual(errors,[]);
    console.log('PASS privacy, empty library, keyboard, 5 themes × 6 sizes × 4 stages, no external requests');
  }finally{await page.close()}
}
async function bridge(browser){
  const {setup}=require('./scenario.cjs');
  const {page,click,done}=await setup(browser,{width:1120,height:706,globe:false,manual:true,run:false,reducedMotion:'reduce'});
  const last=()=>page.evaluate(()=>sim.queue.filter(m=>m.action?.startsWith('backup')||m.action==='discard').at(-1));
  const reply=(cmd,more={})=>page.evaluate(m=>sim.send(m),{
    type:'clientResult',ok:true,requestId:cmd.requestId,action:cmd.action,message:'已完成',...more
  });
  try{
    await click('profilesNav');await click('openVault4');await page.locator(ok).click();
    const write=await last();
    assert.deepEqual(write,{action:'backupExport',type:'client',epoch:2,picks:[{id:'synth',revision:1}],requestId:write.requestId,confirmed:true});
    await reply(write);assert.equal(await page.locator(d).count(),0);
    await click('openVault4');await click('v4Tab1');await page.locator(ok).click();
    const read=await last();
    assert.deepEqual(read,{type:'client',action:'backupOpen',epoch:2,requestId:read.requestId,confirmed:true});
    await reply(read,{type:'backupPreview',epoch:2,ticket,rows,capacity:15});await reply(read);
    await page.screenshot({path:path.join(out,'application.png'),animations:'disabled'});
    await page.evaluate(()=>sim.window(true));assert.equal(await page.locator(d).count(),0);
    assert.deepEqual(await last(),{action:'discard',type:'client',epoch:2,ticket});
    await page.evaluate(()=>sim.window(false));
    await click('openVault4');await click('v4Tab1');await page.locator(ok).click();
    const reopen=await last();
    await page.evaluate(()=>{sim.state.busy=true;sim.state.operation='backupOpen';sim.update()});
    await reply(reopen,{type:'backupPreview',epoch:2,ticket:other,rows,capacity:15});
    await page.evaluate(()=>{sim.state.busy=false;sim.state.operation='';sim.update()});
    await reply(reopen);await page.locator(ok).click();
    const apply=await last();
    assert.deepEqual(apply,{type:'client',action:'backupApply',epoch:2,requestId:apply.requestId,ticket:other,picks:[0,3],confirmed:true});
    await page.evaluate(()=>{
      sim.state.busy=true;sim.state.operation='backupApply';sim.update();
      sim.state.profiles.push({...sim.card,id:'second',name:'第一份副本'},{...sim.card,id:'last',name:'第二份副本'});
      sim.state.busy=false;sim.state.operation='';sim.update();
    });
    await reply(apply);assert.equal(await page.locator(d).count(),0);
    assert.equal(await page.locator('#profileCount').innerText(),'3');
    assert.equal(await page.evaluate(()=>sim.queue.filter(m=>['start','stop','pick','backupApply'].includes(m.action)).length),1);
    await page.evaluate(()=>{
      sim.card.hasPrevious=true;sim.card.previousUpdated=1735000000000;
      sim.card.versions=[{updated:1735000000000,bytes:1080},{updated:1734900000000,bytes:1024}];sim.update();
    });
    await click('manageProfile');await click('previousProfile');
    await page.locator(d+' input').nth(1).click();await page.locator(ok).click();
    const staged=await page.evaluate(()=>sim.queue.filter(m=>m.action==='previewRollback').at(-1));
    assert.deepEqual(staged,{action:'previewRollback',type:'client',id:'synth',version:2,revision:1,epoch:2,requestId:staged.requestId});
    assert.equal(await page.evaluate(()=>sim.queue.filter(m=>m.action==='commitChanges').length),0);
    await click('clCancel');
    console.log('PASS complete offline UI with the native bridge replaced by a synthetic transport');
  }finally{await done()}
}
(async()=>{
  const browser=await chromium.launch({executablePath:process.env.CHROME_PATH||'C:/Program Files/Google/Chrome/Application/chrome.exe',
    headless:true,args:['--disable-background-networking','--disable-sync','--disable-component-update']});
  try{
    await local(browser);
    if(process.argv.includes('--bridge'))await bridge(browser);
  }finally{await browser.close()}
})().catch(e=>{console.error(e.stack);process.exitCode=1});
