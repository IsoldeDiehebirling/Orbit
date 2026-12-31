'use strict';
const {launch,open,shot,click,connectionOption,qa,assert,fs,path}=require('./prism-host.cjs');
let checks=0;
const ok=(a,msg)=>{assert.ok(a,msg||'condition');checks++},eq=(a,b,msg)=>{assert.deepEqual(a,b,msg||'value');checks++};
const out=[];
(async()=>{
 const browser=await launch();
 try{
  for(const [test,opts] of Object.entries({migrate:{state:'migrate',first:true},quick:{},pins:{},activity:{},tabs:{},power:{state:'idle'},origin:{},locked:{state:'locked'},parallel:{state:'parallel'},direct:{mode:'direct'},long:{count:5000},errors:{},hidden:{},keys:{},dark:{dark:true,width:888,height:592},narrow:{width:760,height:510}})){
   let p;if(process.argv.length>2&&!process.argv.slice(2).includes(test))continue;
   try{
    const begin=checks;
    const checkMissing=async index=>{
      const absent=find(index===3?'.pm-delay77 .pm-meter .pm-val':'.pm-stats .pm-meter:nth-child('+index+') .pm-val');
      eq(await absent.locator('b').textContent(),'—');
      eq(await absent.locator('span').textContent(),'');
      eq(await absent.locator('span').evaluate(el=>getComputedStyle(el,'::after').content),'"暂无读数"');
    };
    p=await open(browser,{write:true,freeze:true,timeout:3500,...opts});
    const find=s=>p.locator(s).first(),c=a=>click(p,a),k=s=>p.keyboard.press(s),tap=s=>find(s).click(),show=s=>find(s).isVisible(),txt=s=>find(s).innerText(),get=(s,a)=>find(s).getAttribute(a),wait=ms=>p.waitForTimeout(ms),check=s=>p.waitForSelector(s,{state:'visible'}),hidden=s=>p.waitForSelector(s,{state:'hidden'}),calls=()=>p.evaluate(()=>qa.calls.filter(x=>x.type==='client').map(x=>x.action)),hub=()=>p.evaluate(()=>qa.s),tip=()=>p.evaluate(()=>document.querySelector('.pm-world .pm-end.pm-place b')?.textContent),confirm=()=>tap('#clAccept'),cancel=()=>tap('#clCancel'),onHome=()=>get('body','data-prism-home');
    eq(await onHome(),'1','home is visible');
    eq((await calls()).filter(a=>a!=='nodes'),[],'initialization cannot write');
    if(test==='migrate'){
     ok((await txt('.pm-node')).includes('导入星轨 4'));ok((await txt('.pm-world')).includes('示例'));
     await c('hero');await check('#clientDialog[open]');ok((await txt('#clQuestion')).includes('重新加密'));eq((await calls()).length,0);
     await cancel();eq(await calls(),[]);await c('migrate');await confirm();await hidden('#clientDialog[open]');await wait(90);
     const msg=await p.evaluate(()=>qa.calls.find(m=>m.action==='importOrbit4'));
     eq(msg,{action:'importOrbit4',epoch:1,confirmed:true,type:'client'});
     eq((await calls()).filter(a=>a!=='nodes'),['importOrbit4']);eq((await hub()).running,false);
     eq(await get('.pm-window','data-page'),'subs');await c('home');await connectionOption(p);await check('.pm-engine');await k('Escape');
     ok((await txt('.pm-node')).includes('美国 03'));eq(await get('.pm-system .pm-switch','aria-checked'),'false');
    }
    if(test==='quick'){
     const labels=()=>p.locator('.pm-favorite[data-pinned] b').allTextContents(),before=await labels();
     await k('Control+k');await check('.pm-command');eq(await p.locator('.pm-keymatch').count(),4);
     await p.fill('.pm-command','jp02');eq(await p.locator('.pm-keymatch').count(),1);ok((await txt('.pm-keymatch b')).includes('日本'));
     await k('Enter');await check('#clientDialog[open]');eq((await hub()).selected,'[高级] 美国 03');eq((await calls()).includes('pick'),false);
     await cancel();await c('quick');await k('ArrowDown');await k('ArrowDown');await k('Enter');await confirm();await hidden('#clientDialog');await wait(200);
     eq((await hub()).selected,'[高级] 日本 02');eq(await txt('.pm-node strong'),'日本 02');eq(await tip(),'东京');
     eq(await labels(),before,'pinned routes stay in the same position');
     eq(await txt('.pm-favorite[aria-current=true] b'),'日本 02');
     await c('quick');await p.fill('.pm-command','家庭 线路 us03');eq(await p.locator('.pm-keymatch').count(),1);await k('Enter');
     ok((await txt('#clQuestion')).includes('运行'));await confirm();await wait(100);
     eq((await hub()).profileId,'qa0');eq((await hub()).selected,'[高级] 日本 02');
     await c('quick');await p.fill('.pm-command','不应有此节点xyz');eq(await p.locator('.pm-keymatch').count(),0);await c('clearQuick');ok(await show('.pm-keymatch'));await c('showAllQuick');eq(await get('.pm-window','data-page'),'routes');
     await p.fill('.pm-searchbox input','<img src=bad>');eq(await p.locator('.pm-lineitem img').count(),1);eq(await p.locator('img[src=bad]').count(),0);
    }
    if(test==='pins'){
     await c('routes');await tap('.pm-listed:nth-of-type(6) .pm-line-star');await wait(100);ok((await hub()).profiles[0].pins.includes('[高级] 德国 03'));
     await tap('[data-scope="saved"]');eq(await p.locator('.pm-lineitem').count(),5);
     await tap('.pm-listed:nth-of-type(5) .pm-line-star');await wait(80);eq(await p.locator('.pm-lineitem').count(),4);
     await tap('[data-scope="all"]');await tap('.pm-sort');ok((await txt('.pm-lineitem b')).includes('香港'));
     await tap('.pm-sort');ok((await txt('.pm-sort')).includes('名称'));
     await p.fill('.pm-searchbox input','US03');eq(await p.locator('.pm-lineitem').count(),2);
     await k('Escape');eq(await p.inputValue('.pm-searchbox input'),'');await k('Escape');eq(await get('.pm-window','data-page'),'home');
     await tap('.pm-world .pm-place.pm-end');await check('.pm-map-card');ok((await txt('.pm-cityhead')).includes('洛杉矶'));
     await tap('.pm-bookmark');await wait(100);ok(!(await hub()).profiles[0].pins.includes('[高级] 美国 03'));await k('Escape');eq(await show('.pm-map-card'),false);
    }
    if(test==='activity'){
     eq(await txt('.pm-stats .pm-meter:nth-child(1) .pm-val b'),'12.8');
     eq(await txt('.pm-delay77 .pm-meter .pm-val b'),'128');
     await tap('.pm-delay77 .pm-meter');await check('.pm-graph');eq(await get('.pm-kinds [data-kind="1"]','aria-pressed'),'true');
     await tap('.pm-duration [data-sec="300"]');await tap('.pm-kinds [data-kind="0"]');
     ok(await p.locator('.pm-graph path').count()>=8);ok((await find('.pm-graph').boundingBox()).width>600);
     await p.locator('.pm-graph').focus();await k('ArrowLeft');ok((await txt('.pm-at')).includes(':'));
     await k('Escape');eq(await get('.pm-window','data-page'),'activity');
     await k('Escape');eq(await get('.pm-window','data-page'),'home');
     await p.evaluate(()=>{qa.tick(4500);qa.update()});await wait(80);await checkMissing(1);
     await p.evaluate(()=>{qa.traffic(0,0);qa.update()});await wait(80);eq(await txt('.pm-stats .pm-meter:nth-child(1) b'),'0');
     await p.evaluate(()=>{qa.tick(600001);qa.update()});await wait(80);await checkMissing(3);eq(await txt('.pm-favorite .pm-lat'),'—');
    }
    if(test==='tabs'){
     for(const [act,selector] of [['subs','#profilesPage'],['activity','#connectionsPage'],['activity','#analyticsPage'],['extras','#atlasPage']]){
      await c(act);if(act==='subs')await c('profile');else if(act==='extras')await c('atlas');else await c(selector.includes('conn')?'connections':'analytics');
      await check(selector);eq(await onHome(),'0');await tap('#overview');await check('#o5prism');eq(await onHome(),'1');
     }
     await c('extras');await tap('.pm-menu [data-act=advanced]');await check('#overviewBody');eq(await onHome(),'0');await tap('#profilesNav');eq(await get('body','data-prism-expert'),null);
     await tap('#overview');await c('settings');await c('preferences');await check('#drawer');await k('Escape');await hidden('#drawer');eq(await get('.pm-window','data-page'),'settings');
    }
    if(test==='power'){
     await connectionOption(p);
     eq(await get('.pm-system .pm-switch','aria-checked'),'false');ok(await find('.pm-system .pm-switch').isDisabled());eq(await txt('.pm-engine span'),'启动内核');
     await connectionOption(p,'.pm-engine');await wait(100);eq((await hub()).running,true);eq(await get('.pm-system .pm-switch','aria-checked'),'false');
     await connectionOption(p,'.pm-system .pm-switch');await check('#clientDialog[open]');ok((await txt('#clQuestion')).includes('127.0.0.1:17897'));eq((await calls()).includes('takeover'),false);
     await cancel();eq(await get('.pm-system .pm-switch','aria-checked'),'false');await connectionOption(p,'.pm-system .pm-switch');await confirm();await hidden('#clientDialog[open]');await wait(60);eq(await get('.pm-system .pm-switch','aria-checked'),'true');
     await tap('.c4-plan');await tap('.pl75-choice[data-plan="rule"]');eq((await hub()).mode,'global');
     await tap('.pl75-apply');await check('#clientDialog');eq((await hub()).mode,'global');
     await confirm();await hidden('#clientDialog[open]');await wait(80);eq((await hub()).mode,'rule');
     await tap('.pl75-back');await check('.c4-plan');eq(await txt('.c4-plan'),'日常上网');
     await connectionOption(p,'.pm-system .pm-switch');await confirm();await wait(90);eq((await hub()).lease,'external');eq((await hub()).running,true);
     await connectionOption(p,'.pm-engine');await cancel();eq((await hub()).running,true);await connectionOption(p,'.pm-engine');await confirm();await wait(60);eq((await hub()).running,false);
     await connectionOption(p);eq(await txt('.pm-engine span'),'启动内核');await k('Escape');
    }
    if(test==='origin'){
     await tap('.pm-world .pm-place.pm-start');await check('.pm-originbox');eq(await p.locator('.pm-city-choice').count(),12);await shot(p,'pick-origin');
     await p.fill('.pm-place-search input','chengdu');await k('Enter');await hidden('.pm-originbox');await wait(80);ok((await txt('.pm-world .pm-start.pm-place')).includes('成都'));
     await tap('.pm-world .pm-place.pm-start');await p.fill('.pm-place-search input','22.5, 114.1');eq(await p.locator('.pm-city-choice').count(),1);await k('Escape');
     ok((await txt('.pm-world .pm-start.pm-place')).includes('成都'));await tap('.pm-world .pm-place.pm-start');await c('mapOrigin');await check('#mapEditor');eq(await onHome(),'0');await tap('#cancelMap');await check('#o5prism');eq(await onHome(),'1');
     await c('settings');await tap('.pm-screen [data-act="origin"]');await check('.pm-originbox');await c('mapOrigin');await check('#mapEditor');await k('Escape');await check('#o5prism');eq(await get('.pm-window','data-page'),'settings');
     await c('home');await check('.pm-world .pm-place.pm-start');
    }
    if(test==='locked'){
     eq(await calls(),[]);await c('hero');await check('#clientDialog');eq(await calls(),[]);await confirm();await wait(60);eq(await calls(),['openLibrary']);await c('hero');await check('#clImport');await cancel();eq(await calls(),['openLibrary']);
    }
    if(test==='parallel'){
     eq(await calls(),[]);ok(await find('.pm-system .pm-switch').isDisabled());eq(await p.locator('[data-act=mini]').count(),0);ok((await txt('.pm-node')).includes('只读'));
     await c('quick');ok((await txt('.pm-keyempty')).includes('并行'));await k('Escape');await c('subs');eq(await calls(),[]);
    }
    if(test==='direct'){
     eq(await txt('.pm-node strong'),'本地网络');eq(await show('.pm-place.pm-end'),false);await checkMissing(3);
     await tap('.pm-favorite:nth-child(2)');await wait(60);eq((await hub()).mode,'direct');eq(await txt('.pm-node strong'),'本地网络');
    }
    if(test==='long'){
     await c('routes');ok(await p.locator('.pm-lineitem').count()<=30);
     const activeIndex=()=>p.evaluate(()=>Number(document.activeElement.closest('.pm-listed')?.dataset.index));
     await p.focus('.pm-searchbox input');await k('ArrowDown');eq(await activeIndex(),0);
     await k('End');eq(await activeIndex(),4999);ok(await p.locator('.pm-lineitem').count()<30);
     const bottomFits=await p.evaluate(()=>{const r=document.activeElement.getBoundingClientRect(),box=document.querySelector('.pm-lines').getBoundingClientRect();return r.bottom<box.bottom+2&&r.top>box.top-2});
     ok(bottomFits,'last row should be entirely visible');
     await k('PageUp');ok((await activeIndex())<=4998);await k('Home');eq(await activeIndex(),0);
     await p.evaluate(()=>{document.querySelector('.pm-lines').scrollTop=71*2450});await check('.pm-listed[data-index="2450"]');
     await p.focus('.pm-searchbox input');await k('ArrowDown');eq(await activeIndex(),0);
     ok(await p.locator('.pm-lineitem').count()<=30);
     await p.fill('.pm-searchbox input','美国 03');eq(await p.locator('.pm-lineitem').count(),2);
     await p.fill('.pm-searchbox input','');await tap('.pm-sort');await tap('.pm-sort');
     await p.fill('.pm-searchbox input','家庭 线路 4997');eq(await p.locator('.pm-lineitem').count(),1);
     await c('quick');await p.fill('.pm-command','us');ok(await p.locator('.pm-keymatch').count()<=36);await k('ArrowUp');ok(+(await get('.pm-keymatch[aria-selected=true]','data-index'))>30);
     ok(await p.locator('.pm-keymatch').count()<=30);eq(await get('.pm-command','aria-activedescendant'),await get('.pm-keymatch[aria-selected=true]','id'));
     await k('ArrowDown');eq(await get('.pm-keymatch[aria-selected=true]','data-index'),'0');
     await p.evaluate(()=>{const q=document.querySelector('.pm-results');q.scrollTop=q.scrollHeight});
     await check('.pm-keymatch[aria-posinset="1250"]');ok(await p.locator('.pm-keymatch').count()<30);
     await k('ArrowDown');eq(await get('.pm-keymatch[aria-selected=true]','data-index'),'1');
     await k('Escape');await c('home');eq(await get('.pm-window','data-page'),'home');
    }
    if(test==='errors'){
     await p.evaluate(()=>{qa.s.uncertain=true;qa.update()});await wait(70);eq(await show('.pm-place.pm-end'),false);ok(await find('[data-mode="0"]').isDisabled());
     await p.evaluate(()=>{qa.s.uncertain=false;qa.s.lease='conflict';qa.update()});await wait(70);ok((await txt('.pm-status')).includes('变化'));
     await p.evaluate(()=>{qa.send({type:'clientState',state:{...qa.s,lease:'owned',sequence:0}})});await wait(40);eq(await get('.pm-system .pm-switch','aria-checked'),'false');
    }
    if(test==='hidden'){
     await c('quick');await p.evaluate(()=>qa.send({type:'windowState',hidden:true,compact:false,lowMemory:false}));await wait(70);eq(await show('.pm-switcher'),false);
     await p.evaluate(()=>qa.restore());await check('.pm-node');
     await k('Control+m');eq(await p.locator('#mini').count(),0);await check('#o5prism');
    }
    if(test==='keys'||test==='dark'){
     await k('Control+,');eq(await get('.pm-window','data-page'),'settings');
     await tap('[data-pref=grid]');eq(await get('[data-pref=grid]','aria-checked'),'false');
     await tap('[data-pref=path]');ok(await find('[data-pref=plane]').isDisabled());
     await tap('[data-color="dark"]');eq(await get('body','data-prism-theme'),'dark');await k('Escape');await c('theme');eq(await get('body','data-prism-theme'),'light');
     await c('hidebar');await check('.pm-showbar');await c('showbar');await wait(530);ok(await show('.pm-navrow'));
     await k('/');await check('.pm-command');await k('Escape');await c('extras');await k('Escape');eq(await show('.pm-menu'),false);
     await c('expand');await c('close');const tail=await p.evaluate(()=>qa.calls.slice(-2).map(m=>m.action));eq(tail,['maximize','close']);
    }
    if(test==='narrow'){
     await c('showbar');await wait(560);await c('routes');ok(await show('.pm-showbar'));await c('showbar');await wait(570);await c('activity');ok(await show('.pm-graph'));
    }
    eq(p.errors,[]);out.push({test,ok:true,checks:checks-begin});console.log('PASS',test,checks-begin);
   }catch(err){
    console.log('FAIL',test,err.stack.split('\n').slice(0,9).join('\n').slice(0,730));out.push({test,ok:false,error:err.stack.slice(0,1000)});
    if(p)await shot(p,'fail-'+test,20).catch(()=>{});
   }finally{await p?.close().catch(()=>{})}
  }
 }finally{await browser.close();fs.writeFileSync(path.join(qa,'ui-flow.json'),JSON.stringify({checks,out},null,2))}
 console.log(checks,'checks',out.filter(t=>!t.ok).length,'failed suites');if(out.some(t=>!t.ok))process.exitCode=1;
})().catch(e=>{console.error(e);process.exitCode=1});

