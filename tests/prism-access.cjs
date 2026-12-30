'use strict';
const {launch,open,shot,click,connectionOption,qa,assert,fs,path}=require('./prism-host.cjs');
(async()=>{
 const browser=await launch();let checks=0;const results=[];
 const ok=(test,msg)=>{assert.ok(test,msg);checks++};
 try{
  for(const [width,height,dark] of [[1152,712,false],[888,592,true]]){
   const p=await open(browser,{width,height,dark,freeze:true,count:5000});
   try{
    const press=key=>p.keyboard.press(key),test=(f,arg)=>p.evaluate(f,arg);
    await p.emulateMedia({forcedColors:'active',reducedMotion:'reduce',colorScheme:dark?'dark':'light'});
    await p.waitForFunction(()=>document.querySelector('#o5prism').dataset.steady==='1');
    const suffix=dark?'dark':'light',take=name=>shot(p,'contrast-'+suffix+'-'+name,160);
    const a=await test(()=>[...document.querySelectorAll('.pm-traffic span')].map(x=>getComputedStyle(x,'::before').content));
    ok(a.every(t=>t&&t!=='none')&&new Set(a).size===3,'distinct window controls');
    await connectionOption(p);
    ok(await test(()=>getComputedStyle(document.querySelector('.pm-system .pm-switch')).backgroundImage==='none'),'opaque switch');
    await press('Escape');await p.locator('.pm-connect-sheet').waitFor({state:'hidden'});
    ok(await test(()=>[...document.querySelectorAll('#o5prism button:not([hidden])')].filter(x=>x.getClientRects().length>0).every(b=>(b.getAttribute('aria-label')||b.textContent||b.title||'').trim())),'named buttons');
    await take('home');
    await press('Control+k');await p.waitForSelector('.pm-command');await p.fill('.pm-command','jp');
    await press('ArrowDown');
    ok(await test(()=>document.querySelector('.pm-command').getAttribute('aria-activedescendant')===document.querySelector('.pm-keymatch[aria-selected=true]').id),'active result');
    ok(await test(()=>getComputedStyle(document.querySelector('.pm-keymatch[aria-selected=true]')).outlineWidth==='2px'),'result contrast');
    for(let i=0;i<10;i++){await press('Tab');ok(await test(()=>!!document.activeElement.closest('.pm-palette')),'focus belongs to chooser')}
    await take('find');await press('Escape');
    await p.locator('.pm-world .pm-place.pm-start').click();await p.waitForSelector('.pm-originbox');
    for(let i=0;i<3;i++){await press('Shift+Tab');ok(await test(()=>!!document.activeElement.closest('.pm-originbox')),'origin focus trap')}
    await press('Escape');await click(p,'routes');await p.focus('.pm-searchbox input');await press('ArrowDown');await press('End');
    ok(await test(()=>document.activeElement.closest('.pm-listed')?.dataset.index==='4999'),'End key');
    await take('routes');await press('Home');await press('Escape');await click(p,'activity');await take('activity');
    ok(await test(()=>document.querySelector('.pm-graph').hasAttribute('aria-label')),'chart text');
    await p.emulateMedia({forcedColors:'none',reducedMotion:'no-preference',colorScheme:'light'});
    await p.waitForFunction(()=>document.querySelector('#o5prism').dataset.steady==='0');
    ok(p.errors.length===0,'console clean: '+p.errors[0]);results.push({width,height,dark,passed:true});
   }finally{await p.close()}
  }
 }finally{await browser.close();fs.writeFileSync(path.join(qa,'access.json'),JSON.stringify({checks,results},null,2))}
 console.log('PASS',checks,'accessibility assertions');
})().catch(e=>{console.error(e.stack?.slice(0,1000));process.exitCode=1});
