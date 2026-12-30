'use strict';
const {start,setup,root}=require('./scenario.cjs'),assert=require('node:assert/strict'),path=require('node:path'),fs=require('node:fs');
const dir=path.join(root,'build','artifacts','atlas340','fit');
fs.mkdirSync(dir,{recursive:true});
const palettes=['midnight','glacier','aurora','space','tactical'];
const sizes=[[768,440],[800,480],[880,520],[922,560],[945,578],[946,590],[960,591],[1024,620],[1030,660],[1031,768],[1090,655],[1110,690],[1152,648],[1200,710],[1240,711],[1241,700],[1280,720],[1344,756],[1360,765],[1366,768],[1430,820],[1431,850],[1440,900],[1536,864],[1600,1000],[1920,1080],[2560,1440]];
const inspect=()=>{
  const errors=[];
  function group(q){
    const arr=[...document.querySelectorAll(q)].map(el=>[el.id||el.classList[0]||el.tagName,el.getBoundingClientRect(),el])
      .filter(([_,r,el])=>r.width>.1&&r.height>.1&&getComputedStyle(el).visibility!=='hidden');
    for(let i=0;i<arr.length;i++){
      const [name,r,el]=arr[i];
      if(r.left< -1||r.top< -1||r.right>innerWidth+1||r.bottom>innerHeight+1)
        errors.push([name,'out',Math.round(r.left),Math.round(r.top),Math.round(r.right),Math.round(r.bottom)]);
      if(el.scrollHeight>el.clientHeight+2&&!(el.matches('.wm-list,.obl-scroll,.wm-jumps,.wm-cities,.ob-panel')))
        errors.push([name,'tall',el.scrollHeight,el.clientHeight]);
      // The glowing 8px indicator is centered at the end of the rail.
      if(el.scrollWidth>el.clientWidth+(el.matches('.oc-field')?5:2)&&!el.matches('.wm-from,.wm-hud b,.wm-note,.ob-route,.ob-summary h3,.wm-live b,.wm-candidate b,.oc-title,.st-source,.ob-core,.ob-foot>span,.ob-summary span,.wm-picked b'))
        errors.push([name,'wide',el.scrollWidth,el.clientWidth]);
      if(el.matches('button:not([disabled]),input,select')&&!el.closest('[inert]')){
        const x=r.left+r.width/2,y=r.top+r.height/2,v=document.elementFromPoint(x,y);
        if(!el.contains(v)&&!v?.contains(el))errors.push([name,'covered by',v?.className||v?.tagName]);
      }
      for(const [n,b] of arr.slice(0,i)){
        const overlap=Math.min(r.right,b.right)-Math.max(r.left,b.left),vertical=Math.min(r.bottom,b.bottom)-Math.max(r.top,b.top);
        if(overlap>2&&vertical>2)errors.push([name,'overlap',n,Math.round(overlap),Math.round(vertical)]);
      }
    }
  }
  group('#observerDialog #top .brand,.ob-tag,.st-nav button,.ob-head time,.st-rates,.ob-stop,.ob-refresh,#observerDialog .title-buttons button');
  group('#observerDialog #top,.ob-hero,.ob-bottom,.wm-view,.oc-rail,.ob-foot');
  group('.st-lesson button,.ob-core,.ob-foot>span');
  group('.ob-mode-line,.ob-summary h3,.ob-summary>.ob-route,.ob-stats,.st-gobar,.ob-bottom');
  group('.st-into,.st-fit');
  group('.wm-mode,.wm-from,.wm-recent,.wm-tool,.wm-hud>b,.wm-hud>span');
  group('.wm-point-head,.wm-city,.wm-cities,.wm-picked,.wm-point-links,.wm-save');
  group('.wm-loghead,.wm-jumps,.wm-log p');
  group('.oc-fold,.oc-rail .oc-actions button,.oc-rail .oc-field,.oc-rail .oc-now');
  return errors;
};
(async()=>{
  const b=await start(),misses=[];let total=0;
  try{
    for(let i=0;i<palettes.length;i++){
      const theme=palettes[i],globe=i!==1,parallel=!!(i%2),live=i===3;
      const h=await setup(b,{width:1440,height:900,globe,parallel,profile:false,run:false,hostOnly:true,motion:'reduce',
        manual:true,theme,deviceScaleFactor:i===1?1.25:i===2?1.5:1});
      const p=h.page,hit=s=>p.locator(s).click();
      if(live){
        await p.evaluate(require('./watchfeed.cjs'));await h.click('launchObserver');await hit('.ob-actions .primary');
        await p.evaluate(()=>{ref.init(2048);ref.next('日本 02');ref.next('新加坡 03')});
      }else{
        await h.click('launchStars');await p.locator('.st-lesson button').nth(1).click();
      }
      for(const [j,[width,height]] of sizes.entries()){
        if(j%palettes.length!==i)continue;
        await p.setViewportSize({width,height});
        async function check(view){
          await p.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(()=>requestAnimationFrame(()=>resolve())))));
          const r=await p.evaluate(inspect);total++;
          if(r.length){
            misses.push({width,height,view,r});
            console.log(width,height,view,JSON.stringify(r));
          }
          if((r.length&&misses.length<=10)||(process.argv.includes('--shots')&&[768,800,946,1241,1366,1536].includes(width))){
            await p.screenshot({path:path.join(dir,width+'-'+view+'.png'),scale:'css'});
          }
        }
        await check('overview');
        await hit('.ob-explore');await check('map');
        await hit('.wm-from');await check('picker');
        await hit('.wm-cancel');await hit('.st-immersive');await check('cinema');
        await hit('.wm-pop');await check('drawer');await hit('.wm-pop');await hit('.st-immersive');
        await hit('.oc-fold');await p.locator('.oc-field').focus();await h.key('Home');
        await p.locator('.wm-log').waitFor();await check('review');
        await hit('.st-home');await check('overview-review');
        await hit('.oc-now');await hit('.oc-fold');
      }
      await hit('.ob-stop');await h.done();
    }
    assert.equal(misses.length,0,'Unexpected layout results in '+misses.length+' of '+total+' views');
    console.log('PASS',total,'integrated screens across',sizes.length,'sizes, five themes, 3D and 2D, mixed pixel scales');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
