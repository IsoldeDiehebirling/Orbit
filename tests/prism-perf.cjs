'use strict';
const {launch,open,click,assert,fs,path,qa}=require('./prism-host.cjs');
(async()=>{
 const browser=await launch();const report=[];
 try{
  for(const count of [101,5000]){
   const p=await open(browser,{count,write:true,freeze:true});
   await p.waitForTimeout(650);
   const read=async tag=>p.evaluate(async tag=>{
    const now=performance.now(),mt=performance.memory?.usedJSHeapSize,tasks=[],seen=[];
    const ob=new PerformanceObserver(list=>{for(const e of list.getEntries())tasks.push(+e.duration.toFixed(1))});ob.observe({entryTypes:['longtask']});
    const canvas=document.querySelector('.pm-world canvas'),m=new MutationObserver(x=>seen.push(...x.map(r=>r.attributeName||r.type)));
    m.observe(document.querySelector('#o5prism'),{subtree:true,attributes:true,childList:true,characterData:true});
    await new Promise(r=>setTimeout(r,1400));ob.disconnect();m.disconnect();
    return {tag,t:+(performance.now()-now).toFixed(1),heapMB:Math.round((mt||0)/1048576),tasks:tasks.length,slowest:Math.max(0,...tasks),changes:seen.length,types:[...new Set(seen)].slice(0,6),dom:document.querySelectorAll('#o5prism *').length,canvas:[canvas.width,canvas.height]};
   },tag);
   const perf=[await read('home')];await click(p,'quick');
   const sort=await p.evaluate(async ()=>{
     const commands=['J','JP','jp02','香港','hk','家庭','vless','us',''],field=document.querySelector('.pm-command'),timer={};
     for(const value of commands){const t=performance.now();field.value=value;field.dispatchEvent(new Event('input'));document.body.offsetHeight;timer[value||'clear']=+(performance.now()-t).toFixed(1)}
     field.value='us';field.dispatchEvent(new Event('input'));document.body.offsetHeight;const up=performance.now();field.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowUp'}));document.body.offsetHeight;timer.last=+(performance.now()-up).toFixed(1);timer.count=document.querySelectorAll('.pm-keymatch').length;return timer;
   });perf.push(await read('quick'));await p.keyboard.press('Escape');
   await p.evaluate(()=>qa.send({type:'windowState',hidden:true,compact:false,lowMemory:false}));await p.waitForTimeout(350);perf.push(await read('tray'));
   await p.evaluate(()=>qa.restore());await p.waitForTimeout(420);await click(p,'routes');
   const sortTime=await p.evaluate(async()=>{
     const el=document.querySelector('.pm-sort'),results=[];
     for(let n=0;n<3;n++){const t=performance.now();el.click();document.body.offsetHeight;results.push(+(performance.now()-t).toFixed(1))}
     return results;
   });
   report.push({count,perf,sort,sortTime,errors:p.errors});console.log(JSON.stringify(report.at(-1)));
   await p.close();
  }
 }finally{await browser.close();fs.writeFileSync(path.join(qa,'perf-'+(process.argv[2]||'now')+'.json'),JSON.stringify(report,null,2))}
})().catch(e=>{console.error(e);process.exitCode=1});

