'use strict';
// Browser-only fixture. The local bridge, subscription, draft and responses
// are synthetic. Every browser request is aborted, including asset requests.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {chromium}=require('../build/qa/node_modules/playwright-core');
const home=path.resolve(__dirname,'..'),dest=path.join(home,'build','routebook-ui');
const read=file=>fs.readFileSync(path.join(home,'web',file),'utf8');
fs.mkdirSync(dest,{recursive:true});

function fixture(){
  const a=(line,kind,condition,action,group=false,sub=0)=>({line,sub,kind,condition,action,group,issue:''});
  const rows=[
    a(1,'DOMAIN-SUFFIX','docs.example.test','DIRECT'),
    a(2,'DOMAIN','campus.example.test','美国优选',true,1),
    a(2,'DOMAIN-SUFFIX','learning.example.test','美国优选',true,2),
    a(2,'DOMAIN-SUFFIX','media.example.test','美国优选',true,3),
    {...a(3,'','',''),issue:'这条规则使用了不兼容的条件。'},
    {...a(4,'IP-CIDR','192.0.2.0/24','REJECT-DROP'),noResolve:true},
    a(5,'PROCESS-NAME','editor.exe','美国 03'),
    a(6,'SUB-RULE','NETWORK,TCP → DST-PORT,443','美国 03',false,1),
    a(7,'NETWORK','UDP','REJECT'),
    a(8,'GEOIP','JP','日本线路',true),
    ...Array.from({length:128},(_,i)=>a(i+9,'DOMAIN-SUFFIX',i===35?'<img src=x onerror="window.unsafe=true">':'item-'+(i+1)+'.example.test',i%2?'欧洲线路':'DIRECT',!!(i%2))),
    a(32767,'PROCESS-PATH-REGEX','x'.repeat(1050),'很长的组名'.repeat(29),true,65536),
    a(32768,'MATCH','','默认出口',true)
  ];
  const p={id:'simulated-profile',revision:17,name:'校园线路 · 离线示例'};
  const qa=window.qa={requests:[],groups:[],hold:false,bubbled:[],rows};
  const dialog=document.getElementById('clientDialog');
  const client=qa.client={
    state:{epoch:3,profiles:[p]},profile:p,id:p.id,page:'profiles',visible:true,dialog,panel:'clSettings',serial:12,
    send(action,m){
      if(action!=='routeBook')throw Error('unexpected operation '+action);
      qa.requests.push(m);
      if(!qa.hold)qa.reply(m);
    },
    routeGroup(name){
      qa.groups.push({name,draft:document.getElementById('clientRules').value,parent:dialog.open,
        book:document.getElementById('routeBookDialog').open});
    }
  };
  qa.book=OrbitRouteBook.attach(client);
  qa.reply=(req=qa.requests.at(-1),patch={})=>{
    const term=req.query.toLowerCase();
    const hits=rows.filter(r=>(req.filter==='all'||(req.filter==='blocked'?r.issue:r.group))&&
      (!term||term==='#'+r.line||[r.kind,r.action,r.issue,r.condition].some(s=>s.toLowerCase().includes(term))));
    // Deliberately return unmasked rows even in private mode to test the UI's
    // independent redaction, including titles and accessibility attributes.
    const page={count:hits.length,total:rows.length,offset:req.offset,rows:hits.slice(req.offset,req.offset+req.limit)};
    return qa.book.receive({type:'routeBook',id:req.id,revision:req.revision,requestId:req.requestId,error:'',page,...patch});
  };
  document.getElementById('browseRoutes').onclick=()=>qa.book.open(p);
  document.addEventListener('keydown',e=>qa.bubbled.push(e.key));
  dialog.showModal();
}

(async()=>{
  const browser=await chromium.launch({headless:true,executablePath:process.env.ORBIT_CHROME||
    'C:/Program Files/Google/Chrome/Application/chrome.exe',args:['--disable-background-networking']});
  try{
    const errors=[];
    const css=['style','panels','deep','client','native4','policies','routebook'].map(x=>read(x+'.css')).join('\n');
    const html='<!doctype html><html lang="zh-CN"><meta charset="utf-8"><style>'+css+
      '</style><body><div id="shell"><dialog id="clientDialog" data-panel="clSettings">'+
      '<textarea id="clientRules">未保存的草稿</textarea><button id="browseRoutes">查看分流清单</button>'+
      '</dialog></div></body></html>';
    async function create(touch=false){
      const page=await browser.newPage({offline:true,hasTouch:touch,viewport:touch?{width:320,height:568}:{width:1360,height:860}});
      page.setDefaultTimeout(3000);
      page.on('pageerror',e=>errors.push(e.message));
      await page.route('**/*',r=>{errors.push('unexpected request');return r.abort()});
      await page.setContent(html);await page.addScriptTag({content:read('routebook.js')});await page.evaluate(fixture);
      return page;
    }
    const page=await create(),book=page.locator('#routeBookDialog'),get=s=>book.locator(s);
    const start=()=>page.locator('#browseRoutes').click();
    const hit=i=>get('.rb-row').nth(i),filter=id=>get('[data-filter="'+id+'"]');
    const last=()=>page.evaluate(()=>qa.requests.at(-1));
    const count=()=>page.evaluate(()=>qa.requests.length);
    const snap=name=>page.screenshot({path:path.join(dest,name+'.png'),animations:'disabled'});
    const focus=loc=>loc.evaluate(n=>n===document.activeElement);
    const empty=async()=>{
      assert.equal(await book.evaluate(d=>!d.open&&!d.childElementCount&&!d.textContent),true);
      assert.equal(await page.locator('#clientRules').inputValue(),'未保存的草稿');
    };
    async function layout(p,tag){
      const issues=await p.locator('#routeBookDialog').evaluate(d=>{
        const r=d.getBoundingClientRect(),fail=[];
        if(r.top<0||r.left<0||r.right>innerWidth+1||r.bottom>innerHeight+1)fail.push('dialog');
        const selectors='.rb-head,.rb-content,.rb-foot,.rb-tools,.rb-pager,.rb-columns,.rb-row,.rb-action,.rb-main,.rb-detail,.rb-values,.rb-detail-title,.rb-filters';
        for(const el of [d,...d.querySelectorAll(selectors)]){
          if(!el.clientHeight)continue;
          if(el.scrollWidth>el.clientWidth+2||(!el.matches('.rb-values')&&el.scrollHeight>el.clientHeight+2))
            fail.push([el.className,el.scrollWidth,el.clientWidth,el.scrollHeight,el.clientHeight]);
        }
        const list=d.querySelector('.rb-list');
        if(list.clientHeight<85)fail.push(['list',list.clientHeight]);
        return fail.slice(0,6);
      });
      assert.deepEqual(issues,[],tag+' clipping '+JSON.stringify(issues));
    }
    assert.equal(await count(),0);
    await start();
    assert.equal(await focus(get('.rb-query')),true);
    assert.deepEqual(await last(),{id:'simulated-profile',revision:17,requestId:13,filter:'all',query:'',offset:0,limit:64,privacy:false});
    assert.equal(await get('.rb-row').count(),64);
    assert.equal(await get('.rb-row img').count(),0);
    assert.equal(await page.evaluate(()=>window.unsafe),undefined);
    const child=hit(7).locator('.rb-main');
    assert.match(await child.getAttribute('aria-label'),/第 6 条 · 子规则第 1 项.*SUB-RULE.*NETWORK,TCP → DST-PORT,443.*美国 03/);
    await child.click();
    assert.match(await get('.rb-detail').textContent(),/子规则第 1 项.*NETWORK,TCP → DST-PORT,443/);
    assert.deepEqual(await get('.rb-order').evaluateAll(items=>items.slice(1,7).map(n=>n.textContent)),['1','2.1','2.2','2.3','3','4']);
    await hit(2).locator('.rb-main').click();
    assert.equal(await get('.rb-row[data-related]').count(),2);
    assert.equal(await hit(2).locator('.rb-main').getAttribute('aria-pressed'),'true');
    assert.match(await get('.rb-detail').textContent(),/第 2 条.*规则集第 2 项.*learning\.example\.test.*美国优选/);
    await layout(page,'desktop');await snap('01-book');
    await page.keyboard.press('ArrowDown');await page.keyboard.press('ArrowDown');
    assert.match(await get('.rb-values').textContent(),/不兼容/);
    assert.equal(await get('.rb-visit').count(),0);
    await page.keyboard.press('ArrowDown');
    assert.match(await get('.rb-values').textContent(),/不解析域名/);
    await page.keyboard.press('End');await page.keyboard.press('ArrowDown');
    assert.equal((await last()).offset,64);
    assert.equal(await focus(hit(0).locator('.rb-main')),true);
    await page.keyboard.press('ArrowUp');
    assert.equal((await last()).offset,0);
    assert.equal(await focus(hit(63).locator('.rb-main')),true);
    await page.keyboard.press('Control+End');
    assert.equal((await last()).offset,128);
    assert.equal(await get('.rb-row').count(),12);
    assert.match(await get('.rb-values').textContent(),/其余所有请求/);
    await page.keyboard.press('ArrowUp');
    assert.equal(await get('.rb-values bdi').first().textContent(),'x'.repeat(1050));
    await layout(page,'long condition');
    await page.keyboard.press('Control+g');
    assert.equal(await focus(get('.rb-jump')),true);
    await get('.rb-jump').fill('0');await get('.rb-jump').press('Enter');
    assert.equal(await get('.rb-jump').inputValue(),'3');
    await get('.rb-jump').fill('２');await get('.rb-jump').press('Enter');
    assert.equal((await last()).offset,64);
    await page.keyboard.press('PageDown');assert.equal((await last()).offset,128);
    await get('.rb-prev').click();assert.equal((await last()).offset,64);
    await get('.rb-next').click();assert.equal((await last()).offset,128);
    await page.keyboard.press('Control+f');
    await get('.rb-query').fill('#2');await get('.rb-query').press('Enter');
    assert.equal((await last()).query,'#2');assert.equal((await last()).offset,0);
    assert.equal(await get('.rb-row').count(),3);
    await page.keyboard.press('ArrowRight');
    assert.equal(await focus(hit(0).locator('.rb-group')),true);
    await page.keyboard.press('Enter');await empty();
    assert.deepEqual(await page.evaluate(()=>qa.groups),[{name:'美国优选',draft:'未保存的草稿',parent:true,book:false}]);
    assert.equal(await focus(page.locator('#browseRoutes')),true);
    await start();
    await filter('groups').click();
    assert.equal((await last()).filter,'groups');assert.equal(await get('.rb-group').count(),64);
    await page.keyboard.press('ArrowRight');
    assert.equal((await last()).filter,'blocked');
    assert.equal(await get('.rb-row').count(),1);
    assert.equal(await get('.rb-row[data-type="issue"]').count(),1);
    await get('.rb-query').fill('找不到');await get('.rb-query').press('Enter');
    assert.match(await get('.rb-message').textContent(),/没有符合/);
    await get('.rb-message button').click();
    assert.equal((await last()).filter,'all');assert.equal((await last()).query,'');
    await get('.rb-query').fill('美国优选');await get('.rb-query').press('Enter');
    assert.equal(await get('.rb-row').count(),3);
    await get('.rb-visit').click();await empty();
    assert.equal(await page.evaluate(()=>qa.groups.length),2);
    await start();await get('.rb-group').first().click();await empty();
    assert.equal(await page.evaluate(()=>qa.groups.at(-1).name),'美国优选');
    assert.equal(await page.evaluate(()=>qa.groups.length),3);

    await start();const before=await count();
    await get('.rb-query').evaluate(input=>{
      input.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true}));
      input.value='校园';
      input.dispatchEvent(new InputEvent('input',{isComposing:true,bubbles:true}));
      input.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',isComposing:true,bubbles:true}));
    });
    await page.waitForTimeout(230);assert.equal(await count(),before);
    await get('.rb-query').evaluate(input=>{
      input.value='campus';
      input.dispatchEvent(new CompositionEvent('compositionend',{bubbles:true}));
      input.dispatchEvent(new InputEvent('input',{bubbles:true}));
    });
    await page.waitForFunction(()=>qa.requests.at(-1).query==='campus');
    assert.equal(await count(),before+1);assert.equal(await get('.rb-row').count(),1);
    await get('.rb-query').press('Escape');assert.equal((await last()).query,'');
    await get('.rb-query').fill('a'.repeat(120));await get('.rb-query').press('Enter');
    assert.equal((await last()).query.length,96);await get('.rb-clear').click();
    await page.evaluate(()=>{qa.hold=true});
    await filter('groups').click();const old=await last();
    await filter('blocked').click();
    assert.equal(await page.evaluate(req=>qa.reply(req),old),true);
    assert.equal(await page.evaluate(()=>qa.reply(undefined,{revision:45})),true);
    assert.equal(await page.evaluate(()=>qa.reply(undefined,{id:'another'})),true);
    assert.equal(await get('.rb-row').count(),0);
    assert.equal(await page.evaluate(()=>qa.book.receive({type:'other'})),false);
    await page.evaluate(()=>qa.reply());
    assert.equal(await get('.rb-row').count(),1);
    await filter('all').click();
    await page.evaluate(()=>qa.reply(undefined,{error:'模拟错误'}));
    assert.match(await get('.rb-message').textContent(),/模拟错误/);
    await get('.rb-message button').click();
    await page.evaluate(()=>qa.reply(undefined,{page:{rows:[],count:1,total:1,offset:1}}));
    assert.match(await get('.rb-message').textContent(),/清单已变化/);
    await page.evaluate(()=>{qa.hold=false});await get('.rb-message button').click();
    assert.equal(await get('.rb-row').count(),64);
    await get('.rb-query').fill('confidential');
    await page.evaluate(()=>{qa.client.private=true;qa.book.sync()});
    await page.waitForTimeout(250);
    assert.equal((await last()).query,'');assert.equal((await last()).privacy,true);
    assert.equal(await get('.rb-query').isDisabled(),true);
    assert.equal(await get('.rb-query').inputValue(),'');
    assert.doesNotMatch(await book.innerHTML(),/example\.test|confidential|192\.0\.2\.0|unsafe/);
    assert.match(await get('.rb-condition').first().textContent(),/隐藏/);
    assert.doesNotMatch(await book.innerHTML(),/NETWORK,TCP|DST-PORT,443/);
    assert.match(await child.getAttribute('aria-label'),/子规则第 1 项.*条件已隐藏/);
    await snap('02-private');
    await filter('groups').click();
    assert.equal((await last()).privacy,true);
    assert.equal(await get('.rb-group,.rb-visit').count(),0);
    assert.match(await get('.rb-private-note').textContent(),/退出隐私模式/);
    await get('.rb-action').first().click();assert.equal(await page.evaluate(()=>qa.groups.length),3);
    await page.evaluate(()=>{qa.client.private=false;qa.client.state.private=true;qa.book.sync()});
    assert.equal(await get('.rb-query').isDisabled(),true);
    await page.evaluate(()=>{qa.client.state.private=false;qa.book.sync()});
    assert.equal(await get('.rb-query').isDisabled(),false);
    await filter('all').click();
    await hit(1).locator('.rb-main').click();
    for(const [theme,width,height] of [['midnight',1280,820],['space',1000,620],['tactical',880,560],['glacier',704,448],['aurora',640,480],['glacier',390,844],['space',844,390]]){
      await page.evaluate(theme=>document.documentElement.dataset.theme=document.body.dataset.theme=theme,theme);
      await page.setViewportSize({width,height});
      await layout(page,theme+' '+width);
      await snap('03-'+theme+'-'+width);
    }
    for(const pref of ['normal','system','manual']){
      await page.emulateMedia({reducedMotion:pref==='system'?'reduce':'no-preference'});
      const animation=await page.evaluate(pref=>{
        document.documentElement.dataset.motion=pref==='manual'?'reduce':'auto';
        const rows=document.querySelectorAll('.rb-main');rows[pref==='system'?3:2].click();
        return getComputedStyle(document.querySelector('.rb-values')).animationName;
      },pref);
      assert.equal(animation,pref==='normal'?'rb-detail-in':'none');
    }
    await page.keyboard.press('Escape');await empty();
    await page.evaluate(()=>{qa.hold=true});
    await start();const waiting=await last();
    await page.evaluate(()=>window.dispatchEvent(new Event('blur')));await empty();
    await page.evaluate(req=>qa.reply(req),waiting);await empty();
    await start();await page.evaluate(()=>{qa.client.page='overview';qa.book.sync()});await empty();
    await start();await page.evaluate(()=>{qa.client.profile.revision++;qa.book.sync()});await empty();
    await start();await page.evaluate(()=>{qa.client.state.epoch++;qa.book.sync()});await empty();
    await start();await page.evaluate(()=>{qa.client.id='other';qa.book.sync()});await empty();
    await page.evaluate(()=>{qa.client.id=qa.client.profile.id});
    await start();await page.evaluate(()=>{qa.client.visible=false;qa.book.sync()});await empty();
    await page.evaluate(()=>{qa.client.visible=true});
    await start();await page.evaluate(()=>{qa.client.dialog.close();qa.book.sync()});await empty();
    assert.equal(await page.locator('#routeBookDialog').count(),1);
    assert.deepEqual(await page.evaluate(()=>qa.bubbled),[]);
    const touch=await create(true);
    await touch.locator('#browseRoutes').tap();
    assert.equal(await touch.evaluate(()=>document.activeElement.tagName),'BUTTON');
    await touch.locator('.rb-main').nth(1).tap();
    await layout(touch,'touch');
    await touch.screenshot({path:path.join(dest,'04-touch.png')});
    await touch.locator('.rb-visit').tap();
    assert.equal(await touch.evaluate(()=>qa.groups[0].name),'美国优选');

    // Exercise the actual handoff and draft guard with the same inert bridge.
    // No OrbitClient instance, live profile, settings save or policy apply.
    await touch.setViewportSize({width:1100,height:720});
    await touch.addScriptTag({content:read('client.js')});
    await touch.addScriptTag({content:read('policies.js')});
    await touch.evaluate(()=>{
      const c=qa.client;
      for(const [id,value] of [['clientPort','0'],['clientDns','system'],['clientDnsFilter',''],['clientIPv6',''],['clientCloseOld',''],['clientRoutes','']]){
        const input=document.createElement('input');
        if(value===''&&id!=='clientDnsFilter')input.type='checkbox';
        input.id=id;input.value=value;input.hidden=true;c.dialog.append(input);
      }
      c.state.network={port:0,dns:'system',ipv6:false,closeOld:false,rules:''};
      Object.assign(c,{
        routeProfile:c.profile,active:false,choice:'默认出口',routePath:['默认出口','线路甲'],
        list:[{name:'线路甲'},{name:'美国 03'}],
        groups:[{name:'默认出口',type:'select',members:['线路甲']},{name:'美国优选',type:'select',members:['美国 03']}],
        policies:new OrbitPolicies({apply:()=>{throw Error('unexpected apply')}}),
        error:s=>{qa.warning=s},close:()=>{qa.book.dismiss();c.dialog.close()},
        navigate:page=>{c.page=page},notify:s=>{qa.warning=s},
        policyModel:OrbitClient.prototype.policyModel,routeGroup:OrbitClient.prototype.routeGroup
      });
    });
    const enterGroup=async()=>{
      await touch.locator('#browseRoutes').click();await touch.locator('.rb-group').first().click();
    };
    await enterGroup();
    assert.match(await touch.evaluate(()=>qa.warning),/未保存|保存或取消/);
    assert.equal(await touch.locator('#clientRules').inputValue(),'未保存的草稿');
    assert.equal(await touch.locator('#clientDialog').evaluate(d=>d.open),true);
    await touch.locator('#clientRules').fill('');
    // DNS exception drafts must survive a jump to policy details.
    await touch.evaluate(()=>{qa.warning='';document.getElementById('clientDnsFilter').value='time.*.com'});
    await enterGroup();
    assert.match(await touch.evaluate(()=>qa.warning),/未保存|保存或取消/);
    assert.equal(await touch.locator('#clientDnsFilter').inputValue(),'time.*.com');
    await touch.evaluate(()=>{document.getElementById('clientDnsFilter').value=''});
    // Changing only the close-on-switch checkbox is also an unsaved draft.
    const closeOld=touch.locator('#clientCloseOld');
    await touch.evaluate(()=>{qa.warning=''});
    await closeOld.evaluate(input=>{input.checked=true});
    await enterGroup();
    assert.deepEqual(errors,[]);
    assert.match(await touch.evaluate(()=>qa.warning),/未保存|保存或取消/);
    assert.equal(await closeOld.isChecked(),true);
    assert.equal(await touch.locator('#clientDialog').evaluate(d=>d.open),true);
    assert.equal(await touch.evaluate(()=>qa.client.policies.dialog.open),false);
    await closeOld.evaluate(input=>{input.checked=false});
    await enterGroup();
    assert.equal(await touch.locator('#policyDialog .pg-main h3').first().textContent(),'美国优选');
    assert.equal(await touch.evaluate(()=>qa.client.choice),'默认出口');
    await touch.evaluate(()=>qa.client.policies.close());
    assert.deepEqual(errors,[]);
    console.log('PASS route book: ordered 64-row pages, rule sets, group handoff and draft isolation, search/IME, keyboard, touch, five themes, redaction, stale responses, blur and cleanup.');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
