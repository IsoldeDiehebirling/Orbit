'use strict';
// In-memory bridge only. All requests remain inside the playwright fixture.
const {launch,open,click,assert,path,fs}=require('./prism-host.cjs');
const modal='dialog.pm-profile-compare',selector=part=>modal+' .pvc-'+part;
const node=(protocol,ready=true,udp=false,transport='')=>({protocol,transport,tls:false,configuredUdp:udp,udp,ready,skipVerify:false,fastOpen:false,udpOverTcp:false,packet:''});
const group=(policy,members)=>({policy,members,udp:true,strategy:'',tolerance:0,incomplete:false});
const row=(name,before,after,kind='node')=>({kind,change:before&&after?'changed':before?'removed':'added',name,before,after,
  memberAdded:0,memberRemoved:0,reordered:false});
const ref={nodes:95,ready:91,groups:6,udp:35,skipped:1};
const sample={
  before:ref,after:{nodes:96,ready:93,groups:6,udp:36,skipped:0},
  changes:[
    row('东京 03',node('ss',false),node('vless',true,true,'WebSocket')),
    row('大阪 08',null,node('trojan')),
    row('新加坡 06',null,node('vmess')),
    row('首尔 04',node('http'),null),
    {...row('日常线路',group('select',4),group('url-test',5),'group'),memberAdded:2,memberRemoved:1,reordered:true},
    row('工作组',group('select',4),null,'group'),
    row('新策略',null,group('fallback',2),'group')
  ]
};
const state=async(p,extra={})=>p.evaluate(other=>qa.send({type:'windowState',profileCompare:true,compact:false,fullscreen:false,hidden:false,...other}),extra);
const last=async p=>p.evaluate(()=>qa.calls.filter(m=>m.type==='profileCompare').at(-1));
const respond=async(p,{epoch,requestId,revision,sourceRevision,version},report=sample,code='ok')=>
  p.evaluate(m=>qa.send(m),{type:'profileCompareResult',epoch,requestId,revision,sourceRevision,version,code,report});
async function setup(b,width,height,dark=false){
  const p=await open(b,{width,height,dark,freeze:true});
  await p.evaluate(()=>{
    const first=qa.s.profiles[0],second=qa.s.profiles[1];
    Object.assign(first,{revision:12,remote:true,hasPrevious:true,versions:[{updated:1798560000000,bytes:33000},{updated:1798473600000,bytes:22000}]});
    Object.assign(second,{revision:21,remote:false,hasPrevious:false,versions:[]});qa.update();
  });
  await state(p);
  if(width<830)await p.keyboard.press('Control+3');else await click(p,'subs');
  await click(p,'profileCompare');
  await p.locator(modal+'[open]').waitFor();
  const req=await last(p);
  assert.equal(req.action,'compare');assert.equal(req.version,1);assert.equal(req.source,'qa0');assert.equal(req.id,'qa0');
  assert.deepEqual(Object.keys(req).sort(),['type','action','id','source','revision','sourceRevision','version','epoch','requestId'].sort());
  await respond(p,req);
  await p.locator(selector('report')).waitFor();
  return p;
}
async function capture(p,name){
  if(!process.env.COMPARE_SHOTS)return;
  const root=path.join(__dirname,'../build/qa-revisions60');
  fs.mkdirSync(root,{recursive:true});
  await p.waitForTimeout(320);await p.screenshot({path:path.join(root,name+'.png')});
}
async function overflow(p){
  const issue=await p.locator(modal).evaluate(d=>{
    const rect=d.getBoundingClientRect(),bad=[];
    if(rect.top<0||rect.left<0||rect.bottom>innerHeight+1||rect.right>innerWidth+1)bad.push('frame');
    for(const el of d.querySelectorAll('*')){
      if(!el.getClientRects().length||el.matches('svg,svg *,select,input,option,.pvc-status,.pvc-filters'))continue;
      const b=el.getBoundingClientRect();
      if(b.width&&b.left<rect.left-1||b.right>rect.right+1||el.clientWidth&&el.scrollWidth>el.clientWidth+2)bad.push(el.className||el.tagName);
    }
    return bad;
  });
  assert.deepEqual(issue,[]);
}
async function tests(){
  const b=await launch();
  try{
    const p=await setup(b,1120,700);
    await capture(p,'compare-light');
    await overflow(p);
    assert.equal(await p.locator(selector('main strong')).innerText(),'+2');
    assert.equal(await p.locator(selector('row')).count(),7);
    await p.locator(selector('filters [data-filter=added]')).click();
    assert.equal(await p.locator(selector('row')).count(),3);
    await p.locator(selector('filters [data-filter=changed]')).click();
    assert.equal(await p.locator(selector('row')).count(),2);
    await p.locator(selector('filters [data-filter=removed]')).click();
    assert.equal(await p.locator(selector('row')).count(),2);
    await p.locator(selector('filters [data-filter=group]')).click();
    assert.equal(await p.locator(selector('row')).count(),3);
    assert.match(await p.locator(selector('list')).innerText(),/成员顺序调整/);
    await p.locator(selector('filters [data-filter=compat]')).click();
    assert.equal(await p.locator(selector('row')).count(),1);
    assert.match(await p.locator(selector('list')).innerText(),/本机现已支持/);
    await p.locator(selector('filters [data-filter=all]')).click();
    await p.keyboard.press('Control+f');await p.keyboard.type('trojan');
    assert.equal(await p.locator(selector('row')).count(),1);
    assert.match(await p.locator(selector('list')).innerText(),/大阪/);
    await p.keyboard.press('Escape');
    assert.equal(await p.locator(selector('row')).count(),7);
    await p.locator(selector('source')).selectOption('1');
    const history=await last(p);assert.equal(history.version,2);
    await p.locator(selector('source')).selectOption('2');
    const other=await last(p);assert.equal(other.source,'qa1');assert.equal(other.version,0);
    assert.equal(other.sourceRevision,21);assert.equal(other.revision,12);
    await respond(p,history);
    await respond(p,{...other,epoch:other.epoch+1});
    await respond(p,{...other,revision:other.revision+1});
    await respond(p,{...other,sourceRevision:other.sourceRevision+1});
    await respond(p,{...other,version:1});
    assert.ok(await p.locator(selector('report')).isHidden());
    assert.ok(await p.locator(selector('rollback')).isHidden());
    await respond(p,other);
    await p.locator(selector('swap')).click();
    const reversed=await last(p);assert.equal(reversed.id,'qa1');assert.equal(reversed.source,'qa0');
    await respond(p,reversed,{before:ref,after:ref,changes:[]});
    assert.match(await p.locator(selector('list')).innerText(),/节点参数和策略组一致/);
    await p.locator(selector('target')).selectOption('0');
    await p.locator(selector('source')).selectOption('0');
    const fresh=await last(p);assert.equal(fresh.id,'qa0');assert.equal(fresh.version,1);
    await p.evaluate(()=>{qa.s.profiles[0].revision++;qa.update()});
    await respond(p,fresh);
    await p.locator(selector('retry')).waitFor();
    assert.equal(await p.locator(selector('row')).count(),0);
    await p.locator(selector('retry')).click();
    const updated=await last(p);assert.equal(updated.revision,13);
    await respond(p,updated,{...sample,changes:[row('https://canary.example/private',null,node('ss'))]});
    assert.doesNotMatch(await p.locator(modal).innerHTML(),/canary|example\.|private/i);
    await p.locator(selector('source')).selectOption('1');
    const broken=await last(p);
    await respond(p,broken,{...sample,changes:[row('错误',null,node('192.0.2.33'))]});
    assert.ok(await p.locator(selector('retry')).isVisible());
    assert.doesNotMatch(await p.locator(modal).innerHTML(),/192\.0/);
    await p.locator(selector('retry')).click();
    await state(p,{hidden:true});
    assert.equal(await p.locator(modal).isVisible(),false);
    assert.equal((await last(p)).action,'cancel');
    await state(p);
    await click(p,'profileCompare');
    await respond(p,await last(p));
    await p.keyboard.press('Escape');
    assert.equal(await p.locator(modal).isVisible(),false);
    assert.equal(await p.evaluate(()=>document.activeElement.dataset.act),'profileCompare');
    await click(p,'profileCompare');
    await p.locator(selector('source')).selectOption('1');
    await respond(p,await last(p));
    await p.locator(selector('rollback')).click();
    const preview=await p.evaluate(()=>qa.calls.filter(m=>m.type==='client'&&m.action==='previewRollback').at(-1));
    assert.equal(preview.id,'qa0');assert.equal(preview.version,2);assert.equal(preview.revision,13);
    assert.ok(await p.locator('#clChanges').isVisible());
    assert.ok(!(await p.evaluate(()=>qa.calls.some(m=>/confirm|save|apply|refreshProfile/.test(m.action||'')))));
    assert.deepEqual(p.errors,[]);await p.close();

    for(const [width,height,dark] of [[1463,914,true],[760,510,false],[420,590,false]]){
      const page=await setup(b,width,height,dark);
      await capture(page,'compare-'+width);
      await overflow(page);
      if(width===760){
        await page.locator(selector('source')).selectOption('1');
        const many=Array.from({length:151},(_,i)=>row('测试节点 '+(i+1),null,node('socks5')));
        await respond(page,await last(page),{...sample,changes:many});
        assert.equal(await page.locator(selector('row')).count(),60);
        await page.locator(selector('more')).click();
        assert.equal(await page.locator(selector('row')).count(),120);
        await page.locator(selector('search input')).fill('测试节点 151');
        assert.equal(await page.locator(selector('row')).count(),1);
        await page.emulateMedia({forcedColors:'active',reducedMotion:'reduce'});
        await overflow(page);
      }
      await page.locator(selector('target')).selectOption('1');await respond(page,await last(page));
      await page.locator(selector('manage')).click();
      assert.equal(await page.locator(modal).isVisible(),false);
      assert.deepEqual(page.errors,[]);await page.close();
    }
    const empty=await setup(b,1120,700);
    await empty.evaluate(()=>{qa.s.profiles=[{...qa.s.profiles[0],hasPrevious:false,versions:[]}];qa.update()});
    await empty.locator(selector('state')).waitFor();
    assert.match(await empty.locator(selector('state')).innerText(),/没有对比基准/);
    assert.equal(await empty.locator(selector('records b')).count(),3);
    await capture(empty,'compare-empty');
    await state(empty,{fullscreen:true});assert.ok(await empty.locator(modal).isHidden());
    await state(empty,{profileCompare:false});
    assert.ok(await empty.locator(modal).isHidden());
    await state(empty);
    await empty.evaluate(()=>{qa.s.profiles.push(qa.profiles[1]);qa.update()});
    await click(empty,'subs');await click(empty,'profileCompare');
    assert.equal((await last(empty)).version,0);
    assert.equal((await last(empty)).source,'qa1');
    await empty.evaluate(()=>{qa.s.testing=true;qa.update()});
    await empty.locator(modal).waitFor({state:'hidden'});
    assert.deepEqual(empty.errors,[]);await empty.close();
    console.log('Prism profile comparison UI passed');
  }finally{await b.close()}
}
tests().catch(e=>{console.error(e);process.exitCode=1});
