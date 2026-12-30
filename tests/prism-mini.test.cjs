'use strict';
// Synthetic snapshots and traffic only. No native network or desktop calls.
const {launch,open,click,assert,path,fs}=require('./prism-host.cjs');
const dir=path.join(__dirname,'..','build','ops67');
async function exercise(b,dark){
 const p=await open(b,{width:1180,height:740,mode:'global',lease:dark?'external':'owned',dark,freeze:true,write:true,dpr:dark?1.5:1});
 const mini=p.locator('#mini'),at=sel=>mini.locator(sel);
 const shot=async name=>{
   if(!process.env.ORBIT_MINI_SHOTS)return;
   fs.mkdirSync(dir,{recursive:true});await mini.screenshot({path:path.join(dir,'mini-'+name+'.png'),animations:'disabled'});
 };
 const resize=async(width,height)=>{
   await p.setViewportSize({width,height});await p.waitForTimeout(125);
   const bad=await mini.evaluate(root=>{
     const bad=[];
     for(const el of root.querySelectorAll('header,.title-buttons,button,#miniState,#miniOwner,.mini-route,.mini-rates,.mini-rates>div,.mini-rates strong,canvas,#miniLatency,.mini-places,.mini-title')){
       if(!el.getClientRects().length)continue;
       const r=el.getBoundingClientRect();
       if(r.left< -1||r.right>innerWidth+1||r.top< -1||r.bottom>innerHeight+1||el.scrollWidth>el.clientWidth+1)bad.push([el.id||el.className,r.toJSON(),el.scrollWidth,el.clientWidth]);
     }
     return bad;
   });
   assert.deepEqual(bad,[],'mini overflow '+width+'x'+height+' '+JSON.stringify(bad));
 };
 await click(p,'mini');await mini.waitFor();
 await resize(408,176);
 await shot(dark?'dark':'light');
 assert.equal(await at('#miniOwner').innerText(),dark?'其他代理生效':'星轨已接管');
 assert.match(await at('#miniDown').getAttribute('title'),/近 30 秒下载峰值/);
 assert.equal(await at('#miniDown strong').innerText(),'12.80');
 assert.equal(await mini.getAttribute('data-flow'),'live');
 assert.equal(await at('header').evaluate(el=>getComputedStyle(el).webkitAppRegion),'drag');
 assert.equal(await at('#miniPin').evaluate(el=>getComputedStyle(el).webkitAppRegion),'no-drag');
 await at('#miniDown').hover();
 assert.match(await at('#miniDown').getAttribute('data-peak'),/MB/);
 assert.equal(await at('#miniDown canvas').evaluate(el=>getComputedStyle(el).visibility),'hidden');
 if(!dark)await shot('peak');
 await at('#miniPin').click();assert.equal(await at('#miniPin').getAttribute('aria-pressed'),'true');
 for(const [w,h] of [[408,176],[384,166],[360,156],[320,145],[300,140],[408,176]])await resize(w,h);
 await p.evaluate(()=>{qa.tick(3000);qa.snap()});
 assert.equal(await at('#miniUp strong').innerText(),'—');
 assert.equal(await mini.getAttribute('data-flow'),'waiting');
 await p.evaluate(()=>{qa.s.private=true;qa.update();qa.snap()});
 assert.equal(await at('#miniNode').innerText(),'线路已隐藏');
 assert.doesNotMatch(await mini.evaluate(el=>el.outerHTML),/美国|洛杉矶|青岛|高级/);
 await shot('private');
 await p.evaluate(()=>{qa.s.private=false;qa.s.lease='off';qa.update();qa.tick(31000);qa.traffic(0,0)});
 assert.equal(await at('#miniOwner').innerText(),'代理已关闭');
 assert.equal(await at('#miniDown strong').innerText(),'0.00');
 await p.evaluate(()=>{qa.tick(1000);qa.traffic(123*1024**3,333*1024**2)});
 await resize(320,145);await shot('small');
 await p.emulateMedia({reducedMotion:'reduce'});
 assert.equal(await at('.mini-route').evaluate(el=>getComputedStyle(el).animationName),'none');
 await p.evaluate(()=>{qa.s.running=false;qa.s.status='stopped';qa.update()});
 assert.equal(await mini.getAttribute('data-flow'),'idle');assert.equal(await at('#miniDown strong').innerText(),'—');
 await p.setViewportSize({width:1180,height:740});
 if(dark)await p.keyboard.press('Escape');else await at('#miniRestore').click();
 await mini.waitFor({state:'hidden'});assert.deepEqual(p.errors,[]);
 assert.deepEqual(await p.evaluate(()=>qa.calls.filter(c=>['takeover','probe','setProxy','arm','pick'].includes(c.action))),[]);
 await p.close();
}
(async()=>{const b=await launch();try{await exercise(b,false);await exercise(b,true);console.log('PASS mini: themes, motion, privacy, 6 sizes, stale/zero data and pin/restore')}finally{await b.close()}})().catch(e=>{console.error(e);process.exitCode=1});
