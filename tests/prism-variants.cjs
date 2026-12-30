const {launch,open,shot,click,qa,assert,fs,path}=require('./prism-host.cjs');
(async()=>{
const b=await launch(),log=[];
try{
 for(const [name,opts] of Object.entries({first:{state:'migrate',first:true},empty:{state:'empty',first:true},locked:{state:'locked'},parallel:{state:'parallel'},idle:{state:'idle',unlocated:true},tiny:{width:888,height:592},rule:{mode:'rule',lease:'external'},direct:{mode:'direct'},narrow:{width:760,height:510},tall:{width:1440,height:900,dark:true}})){
  let p=await open(b,{...opts,write:true,freeze:true});
  await shot(p,name);
  const metrics=await p.evaluate(()=>{const $=s=>document.querySelector(s),rect=s=>{const r=$(s).getBoundingClientRect();return [r.left,r.width,r.height].map(Math.round)};return [$('.pm-node').innerText,$('.pm-detail').innerText,rect('.pm-world'),rect('.pm-toolbar'),$('.pm-toolbar').scrollWidth-$('.pm-toolbar').clientWidth,$('.pm-rail').scrollWidth-$('.pm-rail').clientWidth,document.querySelectorAll('.pm-favorite').length,$('.pm-world').innerText]});
  console.log(name,...metrics.slice(0,1),...metrics.slice(2,6));
  if(name==='tiny'||name==='narrow'){
   await click(p,'quick');await shot(p,name+'-quick');await p.keyboard.press('Escape');await p.keyboard.press('Control+2');await shot(p,name+'-routes');
   await p.keyboard.press('Control+4');await shot(p,name+'-activity');
  }
  if(name==='first'){await click(p,'hero');await shot(p,name+'-dialog')}
  if(name==='rule'){await p.locator('.pm-world .pm-end.pm-place').click();await shot(p,name+'-location',690)}
  log.push({name,metrics,errors:p.errors});
  await p.close();
 }
}finally{fs.writeFileSync(path.join(qa,'variants.json'),JSON.stringify(log,null,2));await b.close()}
assert.equal(log.reduce((n,row)=>n+row.errors.length,0),0)
})().catch(e=>{console.error(e);process.exitCode=1});

