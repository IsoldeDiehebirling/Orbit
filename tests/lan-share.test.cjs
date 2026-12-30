'use strict';
const test=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs');
const vm=require('node:vm');
const path=require('node:path');

function app(){
  const nodes=new Map(),requests=[];
  const document={
    hidden:false,getElementById:id=>nodes.get(id),
    createElement:()=>({classList:{toggle(k,value){this[k]=value}},
      setAttribute(k,val){this[k]=val},append(...children){for(const child of children)nodes.set(child.id,child)}})
  };
  nodes.set('nativeHealth',document.createElement());
  const window={};
  vm.runInNewContext(fs.readFileSync(path.join(__dirname,'../web/lan-share.js'),'utf8'),{window,document});
  const state={epoch:12,engine:'native',running:true,lanShare:{enabled:false,reason:'ready'}};
  const client={state,post:m=>requests.push(JSON.parse(JSON.stringify(m))),visible:true};
  const ui=window.OrbitLanShare.attach(client);
  const node=id=>nodes.get('lan'+id);
  ui.sync();
  return {node,state,client,requests,ui,document};
}

test('no default action, no import-side activation, and no address or credential bridge',()=>{
  const {node,state,requests,ui}=app();
  assert.equal(node('Controls').hidden,false);
  assert.equal(node('End').hidden,true);
  assert.equal(node('Access').disabled,false);
  assert.equal(requests.length,0);
  node('Access').onclick();
  state.lanShare={enabled:true,reason:'on',ends:'20:14',address:'hidden-address',secret:'hidden-secret'};
  ui.sync();
  assert.match(node('State').textContent,/20:14/);
  assert.equal(node('End').hidden,false);
  node('Access').onclick();node('End').onclick();
  assert.deepEqual(requests,['open','show','close'].map(action=>({type:'lanShare',action,epoch:12})));
  for(const key of ['Controls','Help','End','State','Access'])
    assert.doesNotMatch(node(key).textContent,/hidden-/);
  state.lanShare.ends='untrusted';
  ui.sync();
  assert.equal(node('State').textContent,'共享中');
});

test('stop remains available when busy, blocked open states never submit',()=>{
  const {node,state,client,requests,ui,document}=app();
  function click(){ui.sync();node('Access').onclick();node('End').onclick();}
  for(const reason of ['idle','mode','fixed','dns','pending','tun','unknown','constructor']){
    state.lanShare.reason=reason;click();
    assert.equal(node('Access').disabled,true);
    assert.ok(node('Help').textContent.length>0);
  }
  state.lanShare.reason='ready';
  for(const key of ['parallel','testing','busy','uncertain']){
    state[key]=true;click();delete state[key];
  }
  client.visible=false;click();client.visible=true;
  client.inFlight='network';click();client.inFlight=null;
  document.hidden=true;click();document.hidden=false;
  state.running=false;click();state.running=true;
  state.engine='parallel';click();state.engine='native';
  assert.deepEqual(requests,[]);
  state.lanShare.enabled=true;state.busy=true;ui.sync();
  assert.equal(node('End').disabled,false);
  node('End').onclick();
  assert.deepEqual(requests,[{type:'lanShare',epoch:12,action:'close'}]);
  delete state.lanShare;click();
  assert.equal(node('Controls').hidden,true);
  assert.equal(requests.length,1);
});
