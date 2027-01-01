'use strict';
// Isolated rendering and keyboard tests. The synthetic bridge never accesses
// a user profile and cannot forward commands to a real window or controller.
const fs=require('node:fs'),assert=require('node:assert/strict'),path=require('node:path');
const {pathToFileURL}=require('node:url');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const root=path.resolve(__dirname,'..'),web=path.join(root,'web'),out=path.join(root,'build','transfer4');
fs.mkdirSync(out,{recursive:true});
const local=name=>pathToFileURL(path.join(web,name)).href;
const source=fs.readFileSync(path.join(web,'index.html'),'utf8');
// Inlining CSS must not activate stylesheets disabled with media="not all".
const styles=Array.from(source.matchAll(/<link\b(?![^>]*\bmedia\s*=\s*["']\s*not\s+all\s*["'])[^>]*\bhref="([\w.-]+\.css)(?:\?[^"]*)?"/gi),m=>m[1]);
if(!styles.includes('transfer4.css'))styles.push('transfer4.css');
const markup=styles.map(name=>'<link rel="stylesheet" href="'+local(name)+'">').join('\n');
const pageFile=path.join(out,'fixture.html');
fs.writeFileSync(pageFile,'<!doctype html><html lang="zh-CN"><meta charset="utf-8">'+markup+
  '<body>'+source.match(/<svg[^>]* class="symbols"[\s\S]*?<\/svg>/)[0]+
  '<section id="profilesPage"><aside class="cl-library" style="width:205px;"><div class="cl-subhead"><h3>配置库 <span id="profileCount">16</span></h3><button type="button" id="addProfile">＋ 添加</button></div></aside></section>'+
  '<script src="'+local('transfer4.js')+'"></script></body></html>');
const errors=[],ticket='a'.repeat(32),batch='b'.repeat(32),d='#transferVergeDialog',ok=d+' .tv-accept';
const rows=[
  {name:'跨洋线路',key:'1'.repeat(32),active:true,remote:true,updated:1723000000000,canKeep:true},
  {name:'大学网络',key:'2'.repeat(32),active:false,remote:false,updated:1680000000000,canKeep:false},
  {name:'远程配置 3',key:'3'.repeat(32),active:false,remote:true,updated:0,canKeep:false}
];
const summary=[
  {name:'跨洋线路',count:38,groups:6,choices:3,totalRules:53,canRoute:true,link:true},
  {name:'大学网络',count:12,ready:7,groups:4,skipped:1,external:true,totalRules:5,canRoute:false,link:false}
];
(async()=>{
  const browser=await chromium.launch({executablePath:process.env.CHROME_PATH||'C:/Program Files/Google/Chrome/Application/chrome.exe',
    headless:true,args:['--disable-background-networking','--disable-sync','--disable-component-update']});
  try{
    const p=await browser.newPage({viewport:{width:1000,height:700},locale:'zh-CN',reducedMotion:'reduce'});
    p.setDefaultTimeout(3000);
    p.on('pageerror',e=>errors.push(e.message));
    await p.route('**/*',route=>{
      if(!route.request().url().startsWith('file:')){errors.push('outside request');return route.abort()}
      return route.continue();
    });
    await p.goto(pathToFileURL(pageFile).href);
    await p.evaluate(()=>{
      window.commands=[];
      window.client={state:{epoch:7,profiles:[]},page:'profiles',visible:true,serial:0,dialog:{open:false},
        send(action,body){commands.push({action,...body})},add(method){commands.push({method})},
        notify(text){window.lastNote=text},record(){},navigate(page){window.nav=page}};
      window.tv=OrbitTransfer.attach(client);
    });
    const click=sel=>p.locator(sel).click();
    const cmd=()=>p.evaluate(()=>commands.at(-1));
    const reply=m=>p.evaluate(m=>tv.receive(m),{epoch:7,...m});
    const capture=tag=>p.locator(d).screenshot({path:path.join(out,tag+'.png')});
    const layout=async()=>{
      assert.deepEqual(await p.evaluate(()=>{
        const dialog=document.getElementById('transferVergeDialog'),errors=[];
        for(const node of [dialog,...dialog.querySelectorAll('button,.tv-row,.tv-body,.tv-steps,.tv-footer,.tv-head,.tv-checks,.tv-note,.tv-caption,.tv-grid,.tv-unit,.tv-profile,.tv-findings,.tv-caution'),document.querySelector('.cl-subhead')]){
          const r=node.getBoundingClientRect();
          if(!r.height)continue;
          if(node.scrollWidth>node.clientWidth+2)errors.push(node.className+' overflow');
          if(node===dialog||node.matches('.tv-footer,.tv-head,.tv-accept,.tv-back')){
            if(r.bottom>innerHeight+1||r.top<0||r.left<0||r.right>innerWidth+1)errors.push(node.className+' clipped');
          }
        }
        if(dialog.getBoundingClientRect().bottom-dialog.querySelector('.tv-footer').getBoundingClientRect().bottom>2)errors.push('extra bottom gap');
        return errors;
      }),[]);
    };
    const select=async()=>{
      await click(ok);const before=await cmd();
      assert.equal(before.action,'scanVerge');assert.equal(before.confirmed,true);
      await reply({type:'vergeCatalog',ticket,capacity:2,rows,requestId:before.requestId});
      await reply({type:'clientResult',action:'scanVerge',ok:true,requestId:before.requestId});
      assert.equal(await p.locator(d+' .tv-row').count(),3);
      assert(await p.locator(d+' .tv-link input').isDisabled());
      assert(await p.locator(ok).isDisabled());
      const picks=p.locator(d+' .tv-pick input'),keep=p.locator(d+' .tv-link input');
      await picks.nth(0).click();assert.equal(await keep.isChecked(),false);
      await keep.click();await picks.nth(0).click();assert(!await keep.isChecked());
      await picks.nth(0).click();await keep.click();await picks.nth(1).click();
      assert(await picks.nth(2).isDisabled());
    };
    const preview=async()=>{
      await click(ok);const before=await cmd();
      assert.equal(before.action,'previewVerge');assert.equal(before.confirmed,true);
      assert.equal(before.ticket,ticket);
      assert.deepEqual(before.picks,[{key:rows[0].key,link:true},{key:rows[1].key,link:false}]);
      await reply({type:'vergeProgress',requestId:before.requestId,step:1,total:2});
      await reply({type:'vergeProgress',requestId:before.requestId+2,step:2,total:2});
      assert((await p.locator(d+' .tv-status').innerText()).includes('1 / 2'));
      await reply({type:'vergePreview',requestId:before.requestId,ticket:batch,rows:summary});
      await reply({type:'clientResult',action:'previewVerge',requestId:before.requestId,ok:true});
      assert.equal(await p.locator(d+' .tv-review').count(),2);
      assert((await p.locator(d).innerText()).includes('外部节点源未读取'));
      assert((await p.locator(d).innerText()).includes('本机支持 7 个节点'));
    };
    await click('#transferVerge');assert.equal(await cmd(),undefined);
    await layout();await capture('consent');await select();await layout();await capture('catalog');
    await preview();await layout();await capture('review');
    await click(ok);const save=await cmd();
    assert.deepEqual(save,{action:'saveVerge',ticket:batch,confirmed:true,requestId:3});
    await p.keyboard.press('Escape');assert(await p.locator(d).isVisible());
    await reply({type:'clientResult',action:'saveVerge',ok:true,requestId:3,message:'已加密保存 2 份配置'});
    assert.equal(await p.evaluate(()=>window.lastNote),'已加密保存 2 份配置');
    assert.equal(await p.evaluate(()=>window.nav),'profiles');
    assert.equal(await p.locator(d).count(),0);
    console.log('PASS permission, per-source opt-in, capacity, preview, counts and confirmed save');
    await click('#transferVerge');await select();await p.keyboard.press('Escape');
    assert.deepEqual(await cmd(),{action:'discard',ticket});
    assert.equal(await p.evaluate(()=>document.activeElement.id),'transferVerge');
    await click('#transferVerge');await click(ok);
    const late=(await cmd()).requestId;
    await p.keyboard.press('Escape');
    await reply({type:'vergeCatalog',ticket,capacity:2,rows,requestId:late});
    assert.deepEqual(await cmd(),{action:'discard',ticket});
    await click('#transferVerge');await select();await preview();
    await p.evaluate(()=>{client.visible=false;tv.sync()});
    assert.deepEqual(await cmd(),{action:'discard',ticket:batch});
    await p.evaluate(()=>{client.visible=true;tv.sync()});
    await click('#transferVerge');await select();await p.evaluate(()=>{client.state.epoch++;tv.sync()});
    assert.equal(await p.locator(d).count(),0);assert.deepEqual(await cmd(),{action:'discard',ticket});
    assert(await p.evaluate(()=>{
      client.state.epoch=7;
      for(const name of ['parallel','libraryClosed','runtimeMissing','testing']){
        client.state[name]=true;tv.sync();
        if(tv.open()||!tv.entry.hidden)return false;
        delete client.state[name];
      }
      tv.sync();return true;
    }));
    await click('#transferVerge');await click(d+' .tv-alt');assert.deepEqual(await cmd(),{method:'verge'});
    await click('#transferVerge');await click(ok);
    await reply({type:'clientResult',requestId:(await cmd()).requestId,action:'scanVerge',ok:false,message:'读取失败'});
    assert.equal(await p.locator(d+' .tv-error').innerText(),'读取失败');
    await p.keyboard.press('Escape');
    console.log('PASS stale reply, cancel, reentry, hide, epoch, read-only, fallback, focus and errors');
    const detailed=[
      {...summary[0],ready:38,acceptedRules:53,audit:{active:true,remote:true,groupTotal:6,groupPartial:0,groupAuto:1,choiceTotal:3,choiceHadGlobal:true,choiceGlobal:true}},
      {...summary[1],acceptedRules:3,choices:1,audit:{active:false,remote:false,groupTotal:5,groupPartial:1,groupAuto:0,choiceTotal:3,choiceHadGlobal:true,choiceGlobal:false,network:true,ruleSources:true,script:true,merge:true,patches:true}}
    ];
    const theme=async dark=>p.evaluate(dark=>{
      document.body.classList.add('prism-ready');document.body.dataset.prismTheme=dark?'dark':'light';document.body.style.colorScheme=dark?'dark':'light';
    },dark);
    await theme(false);await p.setViewportSize({width:1250,height:890});await click('#transferVerge');
    await layout();await capture('migration-consent');await select();await capture('migration-select');
    await click(ok);const request=await cmd();
    await reply({type:'vergePreview',requestId:request.requestId,ticket:batch,rows:detailed});
    await layout();await capture('migration-proof');
    const cards=p.locator('.tv-review');
    assert.equal(await cards.nth(0).getAttribute('data-verdict'),'ok');
    assert.equal(await cards.nth(1).getAttribute('data-verdict'),'review');
    assert.equal(await cards.nth(1).locator('dd').count(),4);
    assert.deepEqual(await cards.nth(1).locator('dd').allTextContents(),['7 / 12','4 / 5','3 / 5','1 / 3']);
    assert.match(await cards.nth(1).innerText(),/原全局选择未还原/);
    assert.match(await cards.nth(1).innerText(),/2 条原选线记录未还原/);
    assert.match(await cards.nth(1).innerText(),/脚本、合并配置、局部增强/);
    assert.match(await cards.nth(1).innerText(),/整组暂不可用/);
    await theme(true);await layout();await capture('migration-proof-dark');
    await p.setViewportSize({width:390,height:844});await layout();await capture('migration-small');
    await p.setViewportSize({width:320,height:568});await layout();
    await click('.tv-jump');assert.equal(await p.evaluate(()=>document.activeElement.dataset.verdict),'review');
    await p.evaluate(()=>{window.nav='';client.returnToMigration=()=>{window.returned=!tv.dialog;return true}});
    await click(ok);const confirm=await cmd();
    await reply({type:'clientResult',action:'saveVerge',ok:true,requestId:confirm.requestId+1});
    assert(!await p.evaluate(()=>window.returned));
    await reply({type:'clientResult',action:'saveVerge',ok:true,requestId:confirm.requestId});
    assert(await p.evaluate(()=>window.returned&&!window.nav));
    await click('#transferVerge');await select();await click(ok);
    await reply({type:'vergePreview',requestId:(await cmd()).requestId,ticket:batch,rows:[detailed[0],{...detailed[1],link:true}]});
    assert.equal(await p.locator(d+' .tv-review').count(),0);
    assert.deepEqual(await cmd(),{action:'discard',ticket:batch});await p.keyboard.press('Escape');
    await click('#transferVerge');await click(ok);
    const many=Array.from({length:11},(_,i)=>({...rows[0],active:false,key:(i+1).toString(16).padStart(32,'0'),name:'测试配置 '+(i+1)}));
    await reply({type:'vergeCatalog',ticket,capacity:2,rows:many,requestId:(await cmd()).requestId});
    await layout();await p.locator('.tv-search').fill('11');
    assert.equal(await p.locator('.tv-row:visible').count(),1);
    await click('.tv-row:visible .tv-pick input');
    await p.locator('.tv-search').fill('3');assert.equal(await p.locator('.tv-row:visible').count(),1);
    await click('.tv-row:visible .tv-pick input');await click(ok);
    assert.deepEqual((await cmd()).picks,[{key:many[2].key,link:false},{key:many[10].key,link:false}]);
    await reply({type:'vergePreview',requestId:(await cmd()).requestId,ticket:batch,rows:[
      {...detailed[0],ready:0,link:false}, {...detailed[1],name:'<span>未经信任</span>',audit:{choiceTotal:-1,groupTotal:-1}}
    ]});
    assert.equal(await cards.nth(0).getAttribute('data-verdict'),'copy');
    assert.match(await cards.nth(1).innerText(),/无法读取原选线记录/);
    assert.equal(await cards.nth(1).locator('strong span').count(),0);
    await p.evaluate(()=>{client.private=true;tv.sync()});assert.equal(await p.locator(d).count(),0);
    assert.deepEqual(await cmd(),{action:'discard',ticket:batch});
    await p.evaluate(()=>{client.private=false;tv.sync();document.body.classList.remove('prism-ready');delete document.body.dataset.prismTheme;document.body.style.colorScheme=''});
    console.log('PASS compatibility proof, retained choices, source mismatch, privacy, filtering and assistant return');
    const sizes=[[1366,768],[980,560],[800,500],[390,844],[320,590],[768,360]],themes=['default','space','tactical','aurora','glacier'];
    for(const theme of themes){
      await p.evaluate(theme=>{document.body.dataset.theme=document.documentElement.dataset.theme=theme},theme);
      for(const [w,h] of sizes){
        await p.setViewportSize({width:w,height:h});
        await click('#transferVerge');await layout();
        await select();await layout();
        if(theme==='glacier'&&w===390)await capture('glacier-mobile');
        await preview();await layout();await p.keyboard.press('Escape');
      }
    }
    assert.deepEqual(errors,[]);
    console.log('PASS 5 themes x 6 sizes x 3 stages, no external requests');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});

