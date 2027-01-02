'use strict';
// Isolated UI checks. The message fixture never enumerates, removes or launches
// a real installation. All versions, opaque keys and byte counts are synthetic.
const {launch,open,click,assert,qa,fs,path}=require('./prism-host.cjs');
let checks=0,seed=1;
const ok=(a,msg)=>{assert.ok(a,msg);checks++},eq=(a,b,msg)=>{assert.deepEqual(a,b,msg);checks++};
const out=path.join(qa,'..','qa-storage60');
const capture=async(p,name)=>{
  if(!process.argv.includes('--shots'))return;
  fs.mkdirSync(out,{recursive:true});
  await p.screenshot({path:path.join(out,name+'.png'),animations:'disabled'});
};
const frame=p=>p.evaluate(()=>new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(()=>done(true)))));
const msg=async(p,m)=>{await p.evaluate(m=>qa.send(m),m);await frame(p)};
const windowState=(p,extra)=>msg(p,{type:'windowState',storage:true,hidden:false,compact:false,fullscreen:false,...extra});
const sent=p=>p.evaluate(()=>qa.calls.filter(m=>m.type==='storage'));
const latest=async p=>(await sent(p)).at(-1);
const modal=p=>p.locator('dialog.pm-storage');
const part=(p,s)=>modal(p).locator(s);
const shortcut=p=>p.locator('.pm-screen [data-act=storage]');
const press=(p,s)=>part(p,s).click();
const focused=(p,selector)=>p.evaluate(s=>document.activeElement?.matches(s),selector);
const text=(p,s='.psv-status')=>part(p,s).innerText();
const MiB=1024**2;
const token=()=>(seed++).toString(16).padStart(32,'0');
const row=(version,bytes,more={})=>({id:token(),version,bytes,current:false,verified:true,previous:false,canUninstall:true,reason:'',...more});
const current=()=>row('7.8.32',94*MiB,{current:true,canUninstall:false,reason:'current'});
const cache=(archived,staged)=>({archived,staged,archivedBytes:archived*46*MiB,stagedBytes:staged*47*MiB,
  channels:['7.8.32','6.9.9','5.3.0'],unavailable:[],versions:archived>=2?['5.2.0','5.0.1']:archived||staged?['5.2.0']:[],
  count:archived+staged,bytes:(46*archived+47*staged)*MiB,skipped:0});
const scan=(patch={})=>({current:'7.8.32',desktop:'current',snapshot:token(),expiresAt:Date.now()+300000,
  versions:[current(),row('5.3.0',93*MiB,{previous:true}),row('5.2.0',91*MiB),row('5.0.1',90*MiB)],
  cache:cache(2,1),limited:false,...patch});
const reply=async(p,fields)=>{const {action,requestId}=await latest(p);
  await msg(p,{type:'storageResult',requestId,action,ok:true,code:'ok',freedBytes:0,launched:false,data:null,...fields})};
async function inspect(p,data=scan(),first=false){
  if(!first)await press(p,'.psv-refresh');
  const last=await latest(p);
  ok(Number.isInteger(last.requestId)&&last.requestId>0,'positive request ID');
  eq(last,{type:'storage',action:'scan',requestId:last.requestId},'only an explicit scan');
  await reply(p,{data});await part(p,'.psv-report').waitFor({state:'visible'});
  return data;
}
async function fit(p,name){
  const check=await modal(p).evaluate(d=>{
    const r=d.getBoundingClientRect();
    const all=[...d.querySelectorAll('.psv-toolbar,.psv-heading,.psv-row,.psv-legend,.psv-head,.psv-overview,.psv-scroll,.psv-review,.psv-actions,#psv-policy,code,button')];
    const bad=all.filter(e=>e.clientWidth&&e.scrollWidth>e.clientWidth+1).map(e=>e.className);
    return [r.top>=0&&r.left>=0&&r.bottom<=innerHeight+.2&&r.right<=innerWidth+.2,
      d.scrollWidth<=d.clientWidth+1&&d.scrollHeight<=d.clientHeight+1,bad];
  });
  eq(check,[true,true,[]],name+' fits, scroll stays inside the sheet');
}
async function enter(p){
  if(await p.locator('.pm-showbar').isVisible())await click(p,'showbar');
  await click(p,'settings');await shortcut(p).click();await modal(p).waitFor({state:'visible'});
}
async function lifecycle(b){
  const p=await open(b,{write:true,freeze:true,width:1152,height:740});
  await click(p,'settings');
  eq(await shortcut(p).count(),0,'unsupported host has no entry');
  await windowState(p);eq(await sent(p),[],'no scanning on startup or on the settings page');
  await shortcut(p).click();
  const a=await latest(p);eq(a.action,'scan');ok(await part(p,'.psv-refresh').isDisabled(),'no parallel scan');
  await msg(p,{type:'storageResult',action:'scan',ok:true,requestId:a.requestId+1,data:scan()});
  await reply(p,{action:'clean',data:scan()});
  ok((await text(p)).includes('正在扫描'),'ignores incorrect operation and request ID');
  const data=await inspect(p,scan(),true);
  await fit(p,'light');await capture(p,'storage-light');
  ok((await text(p,'.psv-app')).includes('桌面「星轨」指向此版本'),'desktop points to current');
  eq(await text(p,'.psv-total strong'),'507 MiB','total without configuration or unmeasured data');
  eq(await part(p,'.psv-bar span').count(),3,'three measured proportions');
  eq(await part(p,'.psv-rows .psv-action').count(),2,'current and last versions protected');
  eq(await part(p,'.psv-keep').getAttribute('aria-checked'),'true','default protection');
  eq(await text(p,'.psv-estimate'),'可卸载 181 MiB','only removable application totals');
  ok((await text(p,'.psv-cache')).includes('旧版安装包')&&(await text(p,'.psv-cache')).includes('过期下载暂存文件'),'cache categories');
  eq(await part(p,'.psv-details').getAttribute('aria-expanded'),'false','release notes folded');
  await part(p,'.psv-details').press('Space');
  eq(await part(p,'.psv-details').getAttribute('aria-expanded'),'true','storage disclosure opens with keyboard');
  ok((await text(p,'.psv-package-scope')).includes('5.2.0、5.0.1'),'candidate versions visible before review');
  ok((await text(p,'.psv-reserved')).includes('7.8.32、6.9.9、5.3.0'),'each channel head shown once');
  eq(await text(p,'#psv-policy code'),'%LOCALAPPDATA%\\Orbit5Shortcuts\\Previous','static backup location');
  eq(await part(p,'#psv-policy a,#psv-policy button').count(),0,'no link to native files');
  await fit(p,'disclosure');await capture(p,'storage-policy');
  await press(p,'.psv-details');
  await press(p,'.psv-cache button');
  ok(await focused(p,'.psv-cancel'),'confirmation defaults to cancel');
  ok((await text(p,'#psv-scope')).includes('离线重装')&&(await text(p,'#psv-scope')).includes('24 小时'),'scope and offline consequence');
  ok((await text(p,'#psv-scope')).includes('5.2.0、5.0.1')&&!(await text(p,'#psv-scope')).includes('5.3.0'),'review only selected packages');
  ok((await text(p,'#psv-effect')).includes('订阅和配置'),'configuration retained');
  await fit(p,'clean confirmation');await capture(p,'storage-clean');
  await p.keyboard.press('Escape');ok(await focused(p,'.psv-cache button'),'escape restores action');
  eq((await sent(p)).length,1,'no deletion before confirmation');
  await press(p,'.psv-cache button');await p.keyboard.press('Enter');
  eq((await sent(p)).length,1,'Enter selects default cancellation');
  await press(p,'.psv-cache button');
  await part(p,'.psv-confirm').evaluate(button=>{button.click();button.click()});
  const request=await latest(p);
  eq(request,{type:'storage',action:'clean',requestId:request.requestId,snapshot:data.snapshot,confirmed:true},'one-shot clean omits paths');
  eq((await sent(p)).length,2,'no duplicate cleaning requests');
  await reply(p,{code:'partial',ok:false,freedBytes:92*MiB,data:scan({cache:cache(0,1)})});
  ok((await text(p)).includes('92 MiB')&&(await text(p)).includes('部分'),'partial cleanup result');
  eq(await text(p,'.psv-total strong'),'415 MiB','fresh sizes after partial cleanup');
  await press(p,'.psv-cache button');
  ok(!(await text(p,'#psv-scope')).includes('离线重装'),'temporary downloads only');
  ok(!await part(p,'.psv-status').isVisible(),'review excludes earlier outcome');
  await press(p,'.psv-cancel');
  ok((await text(p)).includes('92 MiB')&&(await text(p)).includes('部分'),'restore previous outcome on cancel');
  await press(p,'.psv-cache button');
  await press(p,'.psv-confirm');
  await reply(p,{freedBytes:47*MiB,data:scan({cache:cache(0,0)})});
  eq(await part(p,'.psv-cache button').count(),0,'no clear button for empty cache');
  eq(await text(p,'.psv-total strong'),'368 MiB');
  await press(p,'.psv-close');ok(await focused(p,'.pm-screen [data-act=storage]'),'focus after close');
  eq(await part(p,'.psv-row').count(),0,'discard old scan');
  eq(p.errors,[],'lifecycle errors');await p.close();
}
async function removal(b){
  const p=await open(b,{write:true,freeze:true});
  await windowState(p);await enter(p);
  const d=await inspect(p,scan(),true);
  await part(p,'.psv-keep').press('Space');eq(await part(p,'.psv-keep').getAttribute('aria-checked'),'false');
  eq(await text(p,'.psv-estimate'),'可卸载 274 MiB','recalculate what can be uninstalled');
  eq((await sent(p)).length,1,'removing protection is not uninstall');
  const un=v=>modal(p).getByRole('button',{name:'卸载星轨 '+v,exact:true});
  await un('5.3.0').click();ok((await text(p,'#psv-scope')).includes('可回退'),'rollback caution');
  ok((await text(p,'#psv-effect')).includes('TUN'),'optional service managed separately');
  eq(await text(p,'.psv-confirm'),'打开卸载器');await capture(p,'storage-uninstall');
  await press(p,'.psv-confirm');const req=await latest(p);
  eq(req,{type:'storage',action:'uninstall',requestId:req.requestId,snapshot:d.snapshot,
    id:d.versions[1].id,confirmed:true,keepPrevious:false},'only selected opaque ID');
  await reply(p,{launched:true,code:'launched'});
  ok((await text(p)).includes('已打开卸载器')&&!(await text(p)).includes('已卸载'),'launch is not completion');
  eq(await part(p,'.psv-row').count(),0,'old action buttons discarded');
  const next=await inspect(p);
  ok(!await un('5.3.0').isVisible(),'protection restored on rescan');
  await un('5.2.0').click();await press(p,'.psv-confirm');const second=await latest(p);
  eq(second,{type:'storage',action:'uninstall',requestId:second.requestId,snapshot:next.snapshot,
    id:next.versions[2].id,confirmed:true,keepPrevious:true},'ordinary removal keeps previous version');
  await reply(p,{ok:false,code:'cancelled',message:'secret-path'});
  ok((await text(p)).includes('取消')&&!(await text(p)).includes('secret-path'),'cancellation and no raw host text');
  const protectedRows=['running','login','unknown','changed','newer','busy','protected','https://hidden.invalid'].map((reason,i)=>
    row('5.1.'+i,0,{canUninstall:false,reason,verified:false}));
  await inspect(p,scan({versions:[current(),...protectedRows],desktop:'missing',limited:true,cache:cache(0,0)}));
  eq(await part(p,'.psv-action').count(),0,'no protected actions');
  ok(!await part(p,'.psv-keep').isVisible(),'no toggle without fallback');
  ok((await text(p,'.psv-note')).includes('未计入')&&!(await text(p,'.psv-rows')).includes('hidden.invalid'),'unknown evidence');
  ok((await text(p,'.psv-app')).includes('未找到'),'missing desktop entry');
  await fit(p,'limited rows');
  await inspect(p,scan({versions:[current()],cache:cache(0,0),desktop:'other'}));
  eq(await part(p,'.psv-empty').count(),2,'empty installed versions and cache');
  ok((await text(p,'.psv-app')).includes('其他位置'),'different target');
  await inspect(p,scan({desktop:'versioned'}));
  ok((await text(p,'.psv-app')).includes('备用入口'),'versioned fallback shortcut');
  await inspect(p,scan({desktop:'versioned',desktopVersion:'5.3.0',versions:[current(),
    row('5.3.0',93*MiB,{canUninstall:false,previous:true,reason:'protected'})]}));
  ok((await text(p,'.psv-app')).includes('5.3.0')&&(await text(p,'.psv-app')).includes('备用入口'),'unified shortcut target separate from fallback');
  eq(await text(p,'.psv-estimate'),'','no removable application when referenced');
  await inspect(p,scan({current:'5.3.0',versions:[{...current(),version:'5.3.0'},row('5.2.1',92*MiB,{previous:true})],
    cache:{count:1,bytes:46*MiB,archived:1,staged:0,archivedBytes:46*MiB,stagedBytes:0,skipped:0}}));
  ok((await text(p,'.psv-app')).includes('5.3.0')&&await part(p,'.psv-cache button').isVisible(),'legacy scan without optional fields');
  await inspect(p,scan({cache:{...cache(0,0),channels:['7.8.32'],unavailable:[5],skipped:2},limited:true}));
  ok((await text(p,'.psv-note')).includes('5 系列更新文件未能核实'),'indicate which generation was skipped');
  await press(p,'.psv-details');
  ok((await text(p,'.psv-package-scope')).includes('另有 2 项'),'excluded items counted separately');
  ok((await text(p,'.psv-reserved')).includes('7.8.32')&&!(await text(p,'.psv-reserved')).includes('5.3.0'),'unused channel unverified');
  await inspect(p,scan({cache:{...cache(0,0),channels:['10.0.0','6.9.10','5.3.0']},
    versions:[row('10.0.0',0,{verified:false,canUninstall:false,reason:'newer'}),current(),row('6.9.10',92*MiB,{previous:true})]}));
  ok((await text(p,'.psv-reason')).includes('较新版本'),'two-digit major stays read-only');
  eq(await part(p,'.psv-row button').count(),0,'no removal of newer version or protected bridge');
  await press(p,'.psv-details');
  ok((await text(p,'.psv-reserved')).includes('10.0.0、6.9.10、5.3.0'),'future and bridge installers reserved');
  await fit(p,'bridge and two-digit major');
  await inspect(p,scan({versions:[{...current(),verified:false,bytes:0,reason:'portable'}],cache:cache(0,0),desktop:'unknown'}));
  ok(!await part(p,'#psv-policy').isVisible(),'rescan resets disclosure');
  ok((await text(p,'.psv-app')).includes('便携版')&&!(await part(p,'.psv-bar').isVisible()),'portable size not fabricated');
  await fit(p,'portable');await p.keyboard.press('Escape');
  eq(p.errors,[],'uninstall errors');await p.close();
}
async function race(b){
  const p=await open(b,{write:true,freeze:true});
  await windowState(p);await enter(p);
  const original=await latest(p);await p.keyboard.press('Escape');
  await shortcut(p).click();
  await msg(p,{...original,type:'storageResult',ok:true,data:scan()});
  ok((await text(p)).includes('正在扫描'),'late closed-scan response ignored');
  await reply(p,{ok:false,code:'busy',message:'sensitive'});
  ok((await text(p)).includes('其他操作')&&!(await text(p)).includes('sensitive'),'fixed error message');
  for(const bad of [scan({current:'<img onerror=alert(1)>'}),scan({cache:{...cache(1,0),bytes:-1}}),
    scan({desktopVersion:'5.1.0'}),scan({cache:{...cache(1,0),channels:['5.2.1','5.3.0']}}),
    scan({cache:{...cache(1,0),channels:['10.0.0','7.8.32']}}),scan({cache:{...cache(1,0),channels:['10.0.0'],unavailable:[7]}}),
    scan({cache:{...cache(1,0),channels:['010.0.0']}}),scan({cache:{...cache(1,0),channels:['65535.0.0']}}),
    scan({cache:{...cache(1,0),versions:['5.3.0']}}),scan({cache:{...cache(2,0),versions:['5.2.0','5.2.0']}}),
    scan({cache:{...cache(1,0),versions:['5.2.1\n']}}),scan({cache:{...cache(1,0),channels:['file://hidden.invalid']}}),
    scan({cache:{...cache(1,0),unavailable:['file://hidden.invalid']}}),scan({cache:{...cache(1,0),unavailable:[5]}}),
    scan({cache:{...cache(1,0),channels:['7.8.32'],unavailable:[5]}}),scan({desktopVersion:'5.2.0'}),
    scan({versions:[current(),row('8.0.0',91*MiB)]}),scan({versions:[current(),row('5.65535.0',91*MiB)]}),
    scan({versions:[current(),row('5.002.0',91*MiB)]}),scan({versions:[current(),row('4.3.0',91*MiB)]}),
    scan({versions:[current(),row('7.8.32',91*MiB)]}),scan({versions:[current(),row('5.2.1',91*MiB,{verified:false})]}),
    scan({snapshot:'not-a-token'}),scan({expiresAt:42})]){
    await press(p,'.psv-refresh');await reply(p,{data:bad});
    eq(await part(p,'.psv-action').count(),0,'malformed or expired snapshot cannot be submitted');
    ok(!(await text(p)).includes('<img'),'no raw snapshot data in errors');
  }
  await p.evaluate(()=>{
    const timeout=window.setTimeout;
    window.setTimeout=(fn,ms,...args)=>{
      if(ms!==30000)return timeout(fn,ms,...args);
      window.setTimeout=timeout;
      return timeout(fn,1,...args);
    };
  });
  await press(p,'.psv-refresh');
  await part(p,'.psv-status').filter({hasText:'扫描超时'}).waitFor();
  await reply(p,{data:scan()});
  eq(await part(p,'.psv-row').count(),0,'late timeout result discarded');
  await inspect(p);await press(p,'.psv-cache button');
  await p.evaluate(()=>{qa.tick(301000);qa.update()});await frame(p);
  ok((await text(p)).includes('过期'),'expires before confirmation');
  ok(!(await sent(p)).some(m=>m.action!=='scan'),'no action after expiry');
  await p.keyboard.press('Escape');await shortcut(p).click();
  await windowState(p,{hidden:true});
  ok(!await modal(p).isVisible(),'hidden shell closes');
  await reply(p,{data:scan()});eq(await part(p,'.psv-row').count(),0,'no concealed details');
  await windowState(p);await shortcut(p).click();await windowState(p,{storage:false});
  ok(!await modal(p).isVisible()&&!(await shortcut(p).isVisible()),'capability withdrawal');
  eq(p.errors,[],'race errors');await p.close();
  const other=await open(b,{state:'parallel',freeze:true});await windowState(other);await click(other,'settings');
  ok(!await shortcut(other).isVisible(),'parallel mode cannot manage installations');eq(await sent(other),[]);
  eq(other.errors,[],'parallel errors');await other.close();
}
async function sizes(b){
  for(const [name,width,height,dark,forced] of [['dark',888,592,true,false],['compact',760,510,false,false],
      ['narrow',390,510,true,false],['contrast',768,470,false,true]]){
    const p=await open(b,{width,height,dark,freeze:true,write:true});
    if(forced)await p.emulateMedia({forcedColors:'active',reducedMotion:'reduce'});
    const d=scan();
    d.versions.forEach((r,i)=>{r.bytes+=Math.round((i+1)*MiB*.12)});
    d.cache.archivedBytes+=136200;d.cache.bytes+=136200;
    await windowState(p);await enter(p);await inspect(p,d,true);await fit(p,name);
    ok(await part(p,'.psv-note').evaluate(el=>el.getBoundingClientRect().bottom<=el.closest('dialog').getBoundingClientRect().bottom),
      name+' footer visible at default size');
    if(forced)ok(!await part(p,'.psv-bar').isVisible(),'high contrast uses text legend');
    await capture(p,'storage-'+name);
    await press(p,'.psv-details');await fit(p,name+' policy');
    ok(await part(p,'#psv-policy code').evaluate(e=>e.getBoundingClientRect().bottom<=e.closest('dialog').getBoundingClientRect().bottom+.5),
      name+' backup path scrolls into view');
    await press(p,'.psv-details');
    await press(p,'.psv-cache button');await fit(p,name+' clean');await p.keyboard.press('Escape');
    await part(p,'.psv-rows button').last().click();await fit(p,name+' uninstall');await p.keyboard.press('Escape');
    if(name==='narrow'){
      const older=Array.from({length:23},(_,i)=>row('5.2.'+(65534-i),i===22?95*MiB:0,
        i===22?{}:{verified:false,canUninstall:false,reason:'unknown'}));
      await inspect(p,scan({versions:[current(),...older],desktop:'versioned',limited:true}));
      await fit(p,'long list with an alternative shortcut');
      const last=part(p,'.psv-rows button').last();
      await last.focus();await frame(p);
      const position=()=>part(p,'.psv-scroll').evaluate(s=>s.scrollTop),top=await position();
      ok(top>0,'keyboard can scroll to oldest version');
      await p.keyboard.press('Enter');await part(p,'.psv-review').waitFor();
      await p.keyboard.press('Escape');await last.waitFor();await frame(p);
      eq(await position(),top,'cancel restores long list scroll');
      ok(await focused(p,'.psv-rows button'),'cancel restores the selected release');
    }
    await p.keyboard.press('Escape');ok(!await modal(p).isVisible(),name+' escape');
    eq(p.errors,[],name+' errors');await p.close();
  }
}
async function bounds(b){
  for(const [width,height] of [[320,360],[366,410],[510,430],[760,440]]){
    const p=await open(b,{width,height,freeze:true,write:true});
    await windowState(p);await enter(p);
    const all=scan({current:'6.65534.65534',desktop:'versioned',desktopVersion:'5.65534.65534',
      versions:[{...current(),version:'6.65534.65534'},row('6.65534.65533',383.25*MiB,{previous:true}),
        row('5.65534.65534',380.75*MiB,{canUninstall:false,reason:'protected'}),row('5.45678.54321',380.75*MiB)]});
    await inspect(p,all,true);
    const tag=width+'x'+height;
    await fit(p,tag+' full version names');
    await part(p,'.psv-keep').press('Space');await fit(p,tag+' all options');
    await press(p,'.psv-details');await fit(p,tag+' backup path');
    await press(p,'.psv-cache button');await fit(p,tag+' release review');
    await p.keyboard.press('Escape');await p.keyboard.press('Escape');
    eq(p.errors,[],tag+' errors');await p.close();
  }
}
(async()=>{
  const b=await launch();
  try{
    for(const suite of [lifecycle,removal,race,sizes,bounds]){
      const filter=process.argv.slice(2).filter(a=>!a.startsWith('--'));
      if(filter.length&&!filter.includes(suite.name))continue;
      const start=checks;await suite(b);console.log(suite.name,checks-start,'checks passed');
    }
    console.log('PASS storage UI',checks,'checks');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
