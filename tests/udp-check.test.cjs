'use strict';
// Run the actual diagnostics controls against a small synthetic shell.
// The host can receive only a typed operation and a session number.
const assert=require('node:assert/strict'),vm=require('node:vm');
const fs=require('node:fs'),path=require('node:path');
const items=new Map(),sent=[];
const el=()=>({
  dataset:{},classList:{toggle(){}},querySelector(){return null;},
  setAttribute(k,v){this[k]=v;},before(n){items.set(n.id,n);},
  append(...list){for(const n of list)items.set(n.id,n);}
});
const by=id=>{if(!items.has(id))items.set(id,el());return items.get(id);};
const document={getElementById:by,hidden:false,addEventListener(){},createElement:el};
const window={addEventListener(){}};
for(const module of ['udp-check','native4']){
  vm.runInNewContext(fs.readFileSync(path.join(__dirname,'..','web',module+'.js'),'utf8'),{window,document,clearTimeout});
}
const state={epoch:24,running:true,engine:'native',udpCheck:{reason:'ready',running:false}};
const host={state,visible:true,post:x=>sent.push(JSON.parse(JSON.stringify(x)))};
const ui=window.OrbitNative.attach(host);
const run=by('udpRun'),result=by('udpResult'),hint=by('udpHelp');
ui.sync();
assert.equal(sent.length,0);
assert(!run.disabled);
run.onclick();assert.deepEqual(sent.pop(),{type:'udpCheck',epoch:24,action:'run'});
for(const field of ['uncertain','busy','testing','parallel']){
  state[field]=true;ui.sync();run.onclick();delete state[field];
}
for(const reason of ['pending','fixed','dns','tun','lan','global','idle','bad']){
  state.udpCheck.reason=reason;ui.sync();assert(run.disabled);run.onclick();
}
state.udpCheck.reason='ready';
host.visible=false;run.onclick();host.visible=true;
document.hidden=true;run.onclick();document.hidden=false;
assert.equal(sent.length,0);
state.busy=true;state.udpCheck.running=true;ui.sync();
assert.equal(run.disabled,false);assert.match(result.textContent,/8 秒/);
run.onclick();assert.deepEqual(sent.pop(),{type:'udpCheck',epoch:24,action:'cancel'});
state.busy=false;state.udpCheck={reason:'ready',ntp:'pass',stun:'timeout'};
ui.sync();assert.match(result.textContent,/NTP 通过.*STUN 超时/);
assert.match(hint.textContent,/无法单凭/);
state.udpCheck.stun='pass';ui.sync();assert.match(result.textContent,/STUN 通过/);
assert.match(hint.textContent,/不能保证游戏/);
assert.match(hint.textContent,/NTP 发一次.*STUN.*最多补发两次/);
for(const code of ['refused','unavailable','invalid','cancelled']){
  state.udpCheck.stun=code;ui.sync();assert.match(result.textContent,/NTP 通过.*STUN/);
  assert.notEqual(result.dataset.result,'ok');
}
state.udpCheck.ntp='192.0.2.55 private data';ui.sync();
assert.equal(result.textContent,'未检测');
delete state.udpCheck;ui.sync();assert(by('udpControls').hidden);
assert.equal(sent.length,0);
console.log('PASS UDP diagnostic UI, explicit run/cancel, fixed message schema, blocked states and redaction');
