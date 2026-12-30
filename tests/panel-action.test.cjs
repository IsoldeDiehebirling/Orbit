'use strict';
// Exercise the actual dashboard controls without opening a browser, listening
// on a socket, or loading any installed program's WebView profile.
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const vm=require('node:vm');
const items=new Map(),sent=[];
const el=()=>({
  hidden:false,disabled:false,dataset:{},classList:{toggle(){}},
  setAttribute(k,v){this[k]=v},before(child){items.set(child.id,child)},
  querySelector(){return null}
});
const by=id=>{
  if(!items.has(id))items.set(id,el());
  return items.get(id);
};
const document={getElementById:by,hidden:false,addEventListener(){},createElement:el};
const window={addEventListener(){}};
vm.runInNewContext(fs.readFileSync(path.join(__dirname,'..','web','native4.js'),'utf8'),{window,document,clearTimeout});
const state={engine:'native',running:true,epoch:42,dashboard:{enabled:false,canArm:false}};
const host={state,visible:true,post:m=>sent.push(JSON.parse(JSON.stringify(m)))};
const view=window.OrbitNative.attach(host);
const expect=action=>assert.deepEqual(sent.pop(),{type:'localDashboard',action,epoch:42});
view.sync();
assert.ok(by('panelOnce').hidden);
by('panelOnce').onclick();
assert.equal(sent.length,0);
by('panelAccess').onclick();expect('open');
state.dashboard.canArm=true;
view.sync();
assert.equal(by('panelOnce').hidden,false);
assert.equal(by('panelOnce')['aria-haspopup'],'dialog');
by('panelOnce').onclick();expect('allowOnce');
for(const flag of ['busy','parallel','testing','uncertain']){
  state[flag]=true;view.sync();by('panelOnce').onclick();delete state[flag];
}
host.visible=false;view.sync();by('panelOnce').onclick();host.visible=true;
document.hidden=true;view.sync();by('panelOnce').onclick();document.hidden=false;
assert.equal(sent.length,0);
state.dashboard={enabled:true,port:12345,oneShot:true};
view.sync();
assert.ok(by('panelOnce').hidden);
assert.match(by('panelState').textContent,/单次操作.*12345/);
assert.match(by('panelHelp').textContent,/5 分钟/);
by('panelOnce').onclick();assert.equal(sent.length,0);
by('panelAccess').onclick();expect('showOnce');
state.busy=true;view.sync();assert.equal(by('panelEnd').disabled,false);
by('panelEnd').onclick();expect('close');delete state.busy;
state.dashboard.oneShot=false;view.sync();
assert.match(by('panelState').textContent,/只读/);
by('panelAccess').onclick();expect('show');
by('panelEnd').onclick();expect('close');
assert.equal(sent.length,0);
console.log('PASS one-operation panel controls, read-only default, expiry, hidden, busy and stale states');
