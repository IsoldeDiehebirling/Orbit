'use strict';
// Verify the one-window contract through the offline WebView transport.
const {launch,open,assert}=require('./prism-host.cjs');
async function exercise(browser,dark){
 const p=await open(browser,{width:1190,height:748,dpr:dark?1.5:1,dark,freeze:true,write:true});
 try{
  const buttons=p.locator('.pm-traffic button');
  const actions=()=>p.evaluate(()=>qa.calls.filter(m=>m.type==='window').map(m=>m.action));
  for(const [width,height] of [[1190,748],[920,560],[780,545],[400,680]]){
   await p.setViewportSize({width,height});
   await p.waitForTimeout(300);
   assert.equal(await p.locator('#mini,#compactToggle,[data-act=mini],[data-win=compact],[data-win=pin]').count(),0);
   assert.deepEqual(await buttons.evaluateAll(items=>items.map(x=>x.dataset.act)),['close','minimize','expand']);
   assert.equal(await buttons.count(),3);
   for(const b of await buttons.all()){
    const r=await b.boundingBox();
    assert.ok(r&&r.x>=0&&r.y>=0&&r.x+r.width<=width&&r.y+r.height<=height,'Window control clipped');
    assert.ok(await b.getAttribute('aria-label'));
   }
   await p.keyboard.press('Control+m');
   await p.evaluate(()=>qa.send({type:'windowState',compact:true,pinned:true,hidden:false,fullscreen:false}));
   assert.ok(await p.locator('#o5prism').isVisible());
   assert.ok(await p.evaluate(()=>!document.body.classList.contains('compact')&&typeof MiniMonitor==='undefined'));
  }
  for(const [i,command] of [[1,'minimize'],[2,'maximize'],[0,'close']]){
   const n=(await actions()).filter(x=>x===command).length;
   await buttons.nth(i).click();await p.waitForTimeout(80);
   assert.equal((await actions()).filter(x=>x===command).length,n+1);
   if(i===1)await p.evaluate(()=>qa.restore());
  }
  assert.equal((await actions()).filter(a=>['pin','compact','compactKey'].includes(a)).length,0);
  assert.deepEqual(p.errors,[]);
 }finally{await p.close()}
}
(async()=>{
 const b=await launch();
 try{await exercise(b,false);await exercise(b,true);console.log('PASS single window, 8 layouts and themes, retired commands ignored, close/minimize/maximize intact')}
 finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
