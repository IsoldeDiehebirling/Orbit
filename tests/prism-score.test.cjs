'use strict';
// Fully isolated, synthetic samples only. No app, network or external storage.
const assert=require('node:assert/strict'),vm=require('node:vm'),fs=require('node:fs');
const PrismScore=require('../web/prism-score.js');
const quality=require('../web/quality.js'),History=require('../web/history.js');
const t=Date.UTC(2026,11,29,8,30);
const mk=(key,ms,delta=1)=>({row:{key,available:true},samples:4,ok:4,latest:ms,median:ms,jitter:delta,p95:ms+delta,lastAt:t-1000});
const stable=mk('safe',90,2),quick=mk('quick',43,24);
const pair=[quick,stable],rank=(records,mode='daily',now=t)=>PrismScore.evaluate(records,mode,now);
let cases=0;
const check=(name,test)=>{try{test();cases++}catch(error){console.error(name);throw error}};
check('portable core has no window, document, storage, clock or client dependency',()=>{
  const platform=vm.createContext({Date:undefined});
  vm.runInContext(fs.readFileSync(require.resolve('../web/prism-score.js'),'utf8'),platform);
  const records=[{row:{key:'a',available:true},samples:4,ok:4,latest:82,median:80,jitter:3,p95:87,lastAt:t-1000}];
  const result=platform.PrismScore.evaluate(records,'daily',t,'history');
  assert.equal(result.best.row.key,'a');
  assert.equal(result.best.delay,80);
  assert.equal(result.best.score,85);
  assert.equal(result.ready,1);
  assert.deepEqual(JSON.parse(JSON.stringify(result)),rank(records));
});
check('preference, idempotence and unmodified input',()=>{
  const before=JSON.stringify(pair);
  assert.equal(rank(pair).best.row.key,'safe');
  assert.equal(rank(pair,'stable').best.row.key,'safe');
  assert.equal(rank(pair,'fast').best.row.key,'quick');
  assert.deepEqual(rank(pair,'unknown'),rank(pair));
  assert.deepEqual(rank(pair),rank(pair));
  assert.equal(JSON.stringify(pair),before);
  assert.match(rank(pair).best.reason,/4\/4.*90 ms.*2 ms/);
  assert.equal(rank(pair).best.row,stable.row);
});
check('desktop quality formulas retained across both common scenarios',()=>{
  for(const [mode,scene] of [['daily','quality'],['stable','stable']])for(const item of pair){
    const metrics={...item,mean:item.median,success:100};
    const prior=quality.proxyRating({name:item.row.key,available:true},metrics,scene,t);
    assert.equal(rank([item],mode).best.score,Math.round(prior.score));
  }
});
check('insufficient, unavailable, failed, old, corrupt and mixed-source rows never win',()=>{
  for(const change of [{latest:0},{latest:null},{samples:2,ok:2},{ok:2},{ok:5},{samples:0},
    {median:Infinity},{jitter:NaN},{p95:null},{source:'google'},{jitter:122},
    {lastAt:t+1},{lastAt:t-900001},{row:{available:false}},{pending:true}]){
    const r=rank([{...stable,...change}]);
    assert.equal(r.best,null);assert.equal(r.rows[0].score,null);assert.ok(r.rows[0].reason);
  }
  assert.equal(rank([{...stable,lastAt:t-900000}]).ready,1);
  assert.equal(rank(null).total,0);
  assert.equal(rank(pair,'stable',NaN).ready,0);
  assert.equal(PrismScore.evaluate(pair,'daily',t,'invalid').ready,0);
});
check('reliability floor and explicit denominator',()=>{
  const bad={...quick,samples:10,ok:7},fair={...quick,samples:10,ok:8};
  const r=rank([bad,fair]);
  assert.equal(r.best.success,80);assert.equal(r.ready,1);assert.equal(r.total,2);
  assert.equal(r.rows[1].success,70);assert.match(r.rows[1].reason,/80%/);
});
const probe=delay=>delay?{delay,status:204,timeout:false,phase:'ok'}:{delay:0,status:0,timeout:true,phase:'tls'};
const sample=(slot,a,b=[])=>({slot,google:a.map(probe),cloudflare:b.map(probe)});
const both=sample(0,[40,42,44],[200,201,202]),one=sample(1,[100,101,100],[110,111,110]);
const batch=(x,now=t)=>PrismScore.evaluate([PrismScore.measure(stable.row,x,'both',3,t)],'stable',now,'both');
check('two sites stay separate with a conservative median; expiration boundary',()=>{
  const item=batch(both).best;
  assert.equal(item.samples,6);assert.equal(item.delay,201);assert.equal(item.jitter,2);
  assert.equal(item.success,100);assert.equal(batch(both,t+299999).ready,1);
  assert.equal(batch(both,t+300000).ready,0);assert.equal(batch(both,t-1).ready,0);
});
check('failed and volatile three-round results cannot override a full pass',()=>{
  const partial=batch(sample(0,[40,40,40],[40,0,40]));
  assert.equal(partial.best,null);assert.equal(partial.rows[0].ok,5);assert.equal(partial.rows[0].success,83.33);
  assert.equal(batch(sample(0,[50,49,151],[57,59,60])).ready,0);
  assert.equal(batch(sample(0,[50,49,129],[57,59,60])).ready,1);
});
check('single round is correctly described and never counted twice',()=>{
  const raw={google:probe(70),cloudflare:probe(75)};
  const point=PrismScore.measure(quick.row,raw,'both',1,t);
  const r=PrismScore.evaluate([point],'daily',t,'both');
  assert.equal(r.best,null);assert.equal(r.rows[0].jitter,null);assert.match(r.rows[0].reason,/单轮样本不足/);
});
check('raw payload shape validation',()=>{
  for(const value of [{google:[]},both,sample(0,[20,30,40,50]),sample(0,[20,30,99999]),
    {google:[probe(3),probe(4),{...probe(4),status:403}]},{google:[probe(4),probe(5),{...probe(6),timeout:true}]}])
    assert.equal(PrismScore.measure(stable.row,value,'google',3,t),null);
  const s=PrismScore.measure(stable.row,sample(0,[85,86,87]),'google',3,t);
  assert.equal(PrismScore.evaluate([s],'daily',t,'google').best.delay,86);
  assert.equal(PrismScore.evaluate([s],'daily',t,'history').best,null);
});

check('same subscription ranking and regional tie break',()=>{
  const make=(key,score,code='HK')=>({row:{name:key,key,id:'one',revision:5,available:true,code},eligible:true,score});
  const items=[make('a',94),make('b',92),make('c',88,'SG'),make('d',87,'JP')];
  const pick=(data,all=items.map(i=>i.row))=>PrismScore.plan({rows:data},all).map(i=>i.row.key);
  assert.deepEqual(pick(items),['a','c']);
  assert.deepEqual(pick([items[0],items[1],items[3]]),['a','b']);
  assert.deepEqual(pick([{...items[0],eligible:false},items[1]]),['b']);
  assert.deepEqual(pick(items,[{...items[0].row,active:true},items[2].row]),['c']);
  assert.deepEqual(pick(items,[{...items[0].row,revision:8},{...items[1].row,id:'other'}]),[]);
  assert.deepEqual(pick([items[0],items[0],items[0]]),['a']);
  assert.deepEqual(pick([]),[]);
});
const original=Date.now;let now=t;
function fixture(){
  const s={epoch:1,mode:'rule',profileId:'a',running:true,profiles:[{id:'a',revision:1},{id:'b',revision:2}],
    qualityScoped:true,networkRecovery:{phase:'restored',generation:1}};
  const rows=s.profiles.map((p,i)=>({key:'line-'+i,id:p.id,name:'日本 02',revision:p.revision,available:true}));
  const view={s,rows},client={state:s},data={};let reads=0;
  const ranker=PrismScore({client,model:()=>view,read:()=>data});
  const hist=new History({storage:null,now:()=>now,notify:()=>{}});
  data.qualityRead=names=>{reads++;return hist.assess(names,24,true,false)};
  const identity=key=>hist.setIdentities([{name:rows[0].name,key:key.repeat(32)}]);
  const add=(delay,at)=>hist.onSnapshot({Mode:'global',Regions:[{Code:'JP',Nodes:[{Name:rows[0].name,Delay:delay,At:'/Date('+at+')/'}]}]});
  const capture=(extra={})=>ranker.capture({choice:rows,results:[both,one],site:'both',rounds:3,at:now,...extra});
  return {s,rows,ranker,client,data,hist,identity,add,capture,reads:()=>reads};
}
try{
  Date.now=()=>now;
  check('real local history, duplicate snapshots, identity rotation, subscription isolation',()=>{
    const f=fixture();
    f.identity('a');f.add(70,t-100);f.add(70,t-100);f.add(80,t-50);
    assert.equal(f.ranker.rank().ready,0);assert.equal(f.ranker.rank().rows[0].samples,2);
    f.add(90,t-20);
    const r=f.ranker.rank();
    assert.equal(r.total,1);assert.equal(r.best.row,f.rows[0]);assert.equal(r.best.delay,80);assert.equal(r.best.samples,3);
    f.client.siteReading=()=>({at:t,site:'baseline',delay:0});
    assert.equal(f.ranker.rank().best,null);
    f.client.siteReading=()=>null;
    f.identity('b');assert.equal(f.ranker.rank().best,null);
    f.s.qualityScoped=false;const before=f.reads();assert.equal(f.ranker.rank().total,0);assert.equal(f.reads(),before);
  });
  check('a complete batch replaces rather than appends, distinct subscriptions may share labels',()=>{
    const f=fixture();
    assert.ok(f.capture());assert.ok(f.capture());
    const r=f.ranker.rank();assert.equal(r.best.row,f.rows[1]);assert.equal(r.best.samples,6);
    assert.equal(r.ready,2);assert.equal(f.reads(),0);
    assert.equal(f.capture({choice:[f.rows[0],f.rows[0]]}),false);
    assert.equal(f.capture({results:[one,both]}),false);
    assert.equal(f.capture({at:now+1}),false);
    assert.equal(f.capture({at:now-1}),false);
    assert.equal(f.capture({choice:[{...f.rows[0],revision:2},f.rows[1]]}),false);
    now+=300000;assert.equal(f.ranker.rank().ready,0);now=t;
    assert.equal(f.ranker.rank().ready,0);
  });
  check('memory clearing on privacy, refresh, network change, key rotation and switching modes',()=>{
    for(const change of [f=>f.client.private=true,f=>f.s.private=true,f=>f.s.profiles[0].revision++,
      f=>f.s.networkRecovery.generation++,f=>f.s.networkRecovery.phase='checking',f=>f.s.epoch++,
      f=>f.s.mode='global',f=>f.rows[0].key='new',f=>f.s.profileId='b',f=>f.data.practice=true]){
      const f=fixture();assert.ok(f.capture());change(f);f.ranker.sync();
      assert.equal(f.ranker.rank().ready,0);f.client.private=false;f.s.private=false;
      assert.equal(f.ranker.rank().ready,0);
    }
  });
  check('privacy bypass prevention, stopped core allows explicit checks',()=>{
    const f=fixture();f.client.private=true;
    assert.equal(f.capture(),false);assert.equal(f.ranker.rank().ready,0);assert.equal(f.reads(),0);
    f.client.private=false;f.s.running=false;assert.equal(f.ranker.rank().ready,0);
    assert.ok(f.capture());assert.equal(f.ranker.rank().ready,2);
  });
  check('fixed region stays strict with missing regions, equal names, and stale guard choices',()=>{
    const f=fixture(),[a,b]=f.rows;
    a.code='HK';b.code='JP';assert.ok(f.capture());
    const r=f.ranker;
    assert.equal(r.rank().best.row,b);
    r.setPreferences({mode:'fast',scope:'HK'});
    const result=r.rank();
    assert.equal(result.mode,'fast');assert.equal(result.scopeCount,1);
    assert.equal(result.best.row,a);assert.equal(result.total,1);
    assert.deepEqual(PrismScore.plan(result,[{...a,code:'US'},b]),[]);
    assert.equal(r.rank('stable').mode,'stable');assert.equal(r.preferences().mode,'fast');
    for(const scope of ['XX','ZZ','UN','__proto__','HK ','jp',{},['HK']]){
      assert.equal(r.setPreferences({scope}),false);assert.equal(r.preferences().scope,'HK');
    }
    a.code='ZZ';
    const missing=r.rank();assert.equal(missing.best,null);assert.equal(missing.scopeCount,0);
    assert.match(missing.note,/不会跨区/);
    assert.equal(r.options().find(row=>row.value==='HK').count,0);
    assert.equal(r.options().some(row=>row.value==='ZZ'),false);
    f.client.private=true;assert.equal(r.setPreferences({scope:'all'}),false);
    assert.equal(r.preferences().scope,'HK');assert.equal(r.rank().ready,0);
  });
  check('favorites include only live pins, ignoring similarly named unpinned rows and missed samples',()=>{
    const f=fixture(),[a,b]=f.rows,r=f.ranker;
    f.identity('a');f.add(50,t-100);f.add(60,t-50);f.add(70,t-20);
    r.setPreferences({scope:'favorites'});
    assert.equal(r.rank().best,null);assert.equal(f.reads(),0);
    a.pinned=true;
    assert.equal(r.rank().best.row,a);assert.equal(f.reads(),1);
    assert.ok(f.capture({results:[sample(0,[55,0,55],[55,55,55]),one]}));
    assert.equal(r.rank().best,null);
    b.pinned=true;assert.equal(r.rank().best.row,b);
    b.pinned=false;assert.equal(r.rank().best,null);
    r.setPreferences({scope:'all'});assert.equal(r.rank().best.row,b);
  });
}finally{Date.now=original}
console.log('PrismScore passed '+cases+' scenarios (pure portable core, history, batch, scope and privacy)');
