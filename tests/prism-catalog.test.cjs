// Run with node --test tests/prism-catalog.test.cjs. The native post bridge is
// replaced by an in-memory queue. No profile store, kernel or network is used.
const {test}=require('node:test');
const assert=require('node:assert/strict');
const {readFileSync}=require('node:fs');
const {join}=require('node:path');
const vm=require('node:vm');
const source=['client.js','prism-catalog.js'].map(file=>readFileSync(join(__dirname,'../web',file),'utf8')).join('\n');
const plain=value=>JSON.parse(JSON.stringify(value));
const labels=[
  {name:'同名',code:'JP',protocol:'ss',available:true,reason:''},
  {name:'B',code:'HK',protocol:'vmess',available:true,reason:''},
  {name:'C',code:'US',protocol:'tcp',available:false,reason:'不支持'}
];
function fixture(overrides={}) {
  const frames=[], messages=[], timers=new Set(), els={};
  const document={querySelector:()=>null,getElementById:id=>els[id]??={classList:{toggle(){}},focus(){},setAttribute(){}}};
  const context=vm.createContext({window:{document},document,queueMicrotask,
    setTimeout:cb=>{timers.add(cb);return cb},clearTimeout:cb=>timers.delete(cb)});
  vm.runInContext(source+'\nwindow.Client=OrbitClient;',context);
  const profiles=['other','live'].map((id,i)=>({id,name:'订阅'+i,selected:'B',count:3,revision:2,updated:10,pins:[]}));
  const state={epoch:8,profiles,running:true,profileId:'live',mode:'rule',selected:'组',
    route:['组','同名'],pinsSupported:true,...overrides};
  const notify=(message,tone)=>messages.push({message,tone});
  const client=Object.assign(Object.create(context.window.Client.prototype),{
    state,id:'live',serial:10,page:'overview',visible:true,dialog:{open:false,toggleAttribute(){}},nodeRequest:0,
    observedAt:new Map(),delays:new Map(),record(){},draw(){},error(){},notify,post:m=>frames.push(plain(m)),
    open(panel,title){this.dialog.open=true;this.panel=panel;this.title=title},
    close(){this.dialog.open=false;this.panel='';this.callback=null},
    drawNodes(){},drawPolicies(){},updateRegions(){}
  });
  let changes=0;
  const cat=context.window.PrismCatalog({client,notify,changed(){changes++}});
  const reply=(q,nodes=labels,extra={})=>cat.receive({type:'clientNodes',requestId:q.requestId,id:q.id,nodes,...extra});
  function fill() {
    cat.sync(true);
    while(cat.loading()) {
      const read=frames.shift();
      assert.equal(read?.action,'nodes');
      assert.ok(reply(read));
    }
  }
  const get=(id,name)=>cat.rows().find(n=>n.id===id && n.name===name);
  return {frames,els,messages,timers,state,client,cat,reply,fill,get,changes:()=>changes};
}

test('closed, read-only, disabled, empty and corrupt libraries send no requests',()=>{
  const f=fixture();
  const {cat,client,state,frames}=f;
  cat.sync(false);
  for(const patch of [{parallel:true},{libraryClosed:true},{runtimeMissing:true},{fault:'锁定'},
      {profiles:[]},{profiles:[{id:'1',error:'不可读'},{id:'2',count:0}]}]) {
    client.state={...state,...patch};
    cat.sync(true);
    assert.equal(cat.loading(),false);
    assert.equal(cat.rows().length,0);
    assert.equal(cat.choose('unknown'),'blocked');
  }
  assert.equal(frames.length,0);
});

test('one read at a time, real active route, duplicate names, scoped fresh delays and no probes',()=>{
  const {cat,client,state,frames,reply,get,changes}=fixture();
  cat.sync(true);cat.sync(true);
  assert.equal(frames.length,1);
  assert.deepEqual(frames[0],{type:'client',action:'nodes',epoch:8,id:'live',requestId:11});
  assert.ok(reply(frames.shift()));
  assert.equal(cat.rows().length,3);
  assert.equal(frames[0].id,'other');
  assert.ok(reply(frames.shift()));
  assert.equal(changes(),2);
  assert.equal(cat.loading(),false);
  assert.equal(cat.rows()[0].id,'other');
  const current=get('live','同名');
  assert.ok(current.active && !current.selected);
  assert.equal(current.ms,null);
  assert.equal(current.code,'JP');
  assert.notEqual(current.key,get('other','同名').key);
  assert.equal(get('other','B').selected,true);
  assert.equal(get('other','B').active,false);
  const key='live|cloudflare|同名';
  client.saveDelay(key,37);
  assert.equal(get('live','同名').ms,37);
  assert.equal(get('other','同名').ms,null);
  client.observedAt.set(key,Date.now()-600000);
  assert.equal(get('live','同名').ms,null);
  client.saveDelay(key,0);
  assert.equal(get('live','同名').ms,null);
  state.mode='direct';state.selected='同名';state.route=['同名'];
  cat.sync(true);
  assert.equal(get('live','同名').active,false);
  assert.equal(get('live','同名').selected,true);
  assert.equal(frames.length,0);
});

test('stale epoch and revision never populate current rows or authorize an old key',()=>{
  const {cat,state,frames,reply,get}=fixture();
  cat.sync(true);
  const stale=frames.shift();
  state.epoch++;
  cat.sync(true);
  const fresh=frames.shift();
  assert.ok(reply(stale));
  assert.equal(cat.rows().length,0);
  assert.ok(reply(fresh,labels,{id:'other'}));
  assert.equal(cat.rows().length,0);
  assert.ok(reply(fresh));
  const old=get('live','B').key;
  const second=frames.shift();
  state.profiles[1].revision++;
  cat.sync(true);
  assert.equal(cat.choose(old),'blocked');
  assert.ok(reply(second));
  assert.ok(reply(frames.shift()));
  assert.notEqual(get('live','B').key,old);
  state.profiles.shift();
  cat.sync(true);
  assert.equal(cat.rows().length,3);
  state.libraryClosed=true;
  cat.sync(true);
  assert.equal(cat.rows().length,0);
  assert.equal(cat.pin(old),'blocked');
  assert.equal(frames.length,0);
});

test('the rule fallback follows its actual group, never a guessed direct or balanced route',()=>{
  const {cat,state,fill,get}=fixture({selected:'B',route:['B'],applied:{useProvider:true},
    defaultTarget:'策略',defaultPath:['策略','同名']});
  fill();
  assert.equal(get('live','B').selected,true);
  assert.equal(get('live','B').active,false);
  assert.equal(get('live','同名').active,true);
  state.defaultPath=['策略'];
  assert.ok(cat.rows().every(n=>!n.active));
  state.defaultTarget='DIRECT';state.defaultPath=[];
  assert.ok(cat.rows().every(n=>!n.active));
  state.mode='global';
  assert.equal(get('live','B').active,true);
});

test('legacy read takes priority, old replies are consumed, interrupted queue resumes',async()=>{
  const {cat,client,frames,reply,fill}=fixture();
  cat.sync(true);
  const abandoned=frames.shift();
  client.page='profiles';client.nodeRequest=++client.serial;
  cat.sync(false);
  assert.ok(reply(abandoned));
  assert.equal(cat.rows().length,0);
  client.page='overview';cat.sync(true);
  assert.equal(frames.length,0);
  const legacy={type:'clientNodes',id:client.id,requestId:client.nodeRequest,nodes:labels};
  assert.equal(cat.receive(legacy),false);
  assert.equal(client.receive(legacy),true);
  await Promise.resolve();
  assert.ok(frames[0].requestId>legacy.requestId);
  fill();
  assert.equal(client.nodeRequest,0);
  assert.equal(client.list,labels);
  assert.equal(cat.receive({type:'clientNodes',id:'x',requestId:999}),false);
  cat.sync(false);
  assert.equal(cat.loading(),false);
  assert.equal(cat.choose(cat.rows()[0].key),'blocked');
  assert.equal(frames.length,0);
});

test('a failed or lost local read cannot block the other profiles or loop',()=>{
  const {cat,timers,frames,reply,fill}=fixture();
  cat.sync(true);
  const stale=frames.shift();
  [...timers][0]();
  assert.ok(reply(stale));
  assert.ok(reply(frames.shift(),null,{error:'读取失败'}));
  assert.equal(cat.loading(),false);
  cat.sync(true);
  assert.equal(frames.length,0);
  cat.sync(false);fill();
  assert.equal(cat.rows().length,6);
  assert.equal(timers.size,0);
});

test('a legacy reply for a removed profile cannot stall the new catalog',async()=>{
  const {cat,client,frames,fill,get}=fixture();
  const requestId=client.nodeRequest=++client.serial;
  cat.sync(true);
  assert.equal(frames.length,0);
  const stale={type:'clientNodes',id:'removed',requestId,nodes:labels};
  assert.equal(cat.receive(stale),false);
  assert.equal(client.receive(stale),true);
  await Promise.resolve();
  fill();
  assert.equal(client.nodeRequest,requestId);
  assert.equal(cat.choose(get('other','B').key),'same');
});

test('direct mode records only the next choice and never requests a mode change',()=>{
  const {cat,frames,fill,get}=fixture({mode:'direct'});
  fill();
  assert.equal(cat.choose(get('live','B').key),'action');
  assert.deepEqual(frames,[{type:'client',action:'pick',epoch:8,id:'live',node:'B',previous:'组'}]);
});

test('rule switch uses OrbitClient confirmation and preserves the previous selection and epoch',async()=>{
  const {cat,client,frames,fill,get,els}=fixture({applied:{useProvider:true}});
  fill();
  assert.equal(cat.choose(get('live','B').key),'action');
  assert.equal(frames.length,0);
  assert.equal(client.dialog.open,true);
  assert.match(els.clQuestion.textContent,/策略组/);
  await client.submit();
  assert.deepEqual(frames.shift(),{type:'client',action:'pick',epoch:8,id:'live',node:'B',previous:'组',confirmed:true});
});

test('a changed revision invalidates only this catalog’s unsubmitted prompt',async()=>{
  const {cat,client,state,fill,frames,get}=fixture();
  fill();
  cat.choose(get('other','同名').key);
  state.profiles[0].revision++;
  cat.sync(true);
  assert.equal(client.dialog.open,false);
  await client.submit();
  assert.ok(frames.every(m=>m.action==='nodes'));
  fill();
  cat.choose(get('other','同名').key);
  client.close();
  client.ask('原客户端操作','说明','确认','stop',{});
  state.profiles[0].revision++;
  cat.sync(true);
  assert.equal(client.dialog.open,true);
  assert.equal(client.callback.action,'stop');
});

test('other subscription only preselects, never applies or starts it',async()=>{
  const {cat,client,frames,fill,get,els}=fixture();
  fill();
  assert.equal(cat.choose(get('other','B').key),'same');
  assert.equal(cat.choose(get('other','同名').key),'action');
  assert.match(els.clQuestion.textContent,/当前运行的配置保持不变/);
  assert.equal(frames.length,0);
  await client.submit();
  assert.deepEqual(frames,[{type:'client',action:'pick',epoch:8,id:'other',node:'同名',previous:'B',confirmed:true}]);
  assert.equal(client.id,'live');
});

test('stopped startup focus follows only successful native saves',()=>{
  for(const ok of [false,true]) {
    const {cat,client,state,frames,fill,get}=fixture({running:false,profileId:'',selected:''});
    fill();
    assert.ok(cat.rows().every(n=>!n.active));
    assert.equal(cat.choose(get('other','同名').key),'action');
    assert.equal(client.id,'live');
    assert.equal(frames.length,1);
    const pick=frames.shift();
    assert.equal(pick.action,'pick');
    if(ok)state.profiles[0].selected='同名';
    assert.equal(cat.receive({...pick,type:'clientResult',ok}),false);
    assert.equal(client.id,ok?'other':'live');
    assert.equal(frames.length,0);
  }
});

test('pin and unpin obey support, busy, confirmation, revision, limit and original pin job',()=>{
  const {cat,client,state,frames,fill,get}=fixture();
  fill();
  const p=state.profiles[1], key=get('live','B').key, unsupported=get('live','C').key;
  for(const field of ['busy','uncertain','readOnly']) {
    state[field]=true;
    assert.equal(cat.pin(key),'blocked');assert.equal(cat.choose(key),'blocked');
    state[field]=false;
  }
  assert.equal(cat.choose(unsupported),'blocked');
  assert.equal(cat.pin(unsupported),'blocked');
  p.pinError='等待更新';assert.equal(cat.pin(key),'blocked');p.pinError='';
  p.pins=['C','1','2','3','4','5'];
  assert.equal(cat.pin(key),'blocked');
  assert.equal(cat.pin(unsupported),'action');
  assert.equal(cat.pin(unsupported),'blocked');
  const unpin=frames.shift();
  assert.deepEqual(unpin,{type:'client',action:'pin',epoch:8,id:'live',node:'C',revision:2,pinned:false,confirmed:true,requestId:13});
  const result={...unpin,type:'clientResult',ok:true,message:'ok'};
  assert.equal(cat.receive(result),false);
  assert.equal(client.receive(result),true);
  assert.equal(client.pinJob,null);
  p.pins=[];
  assert.equal(cat.pin(key),'action');
  assert.equal(frames.shift().pinned,true);
  assert.equal(frames.length,0);
});
