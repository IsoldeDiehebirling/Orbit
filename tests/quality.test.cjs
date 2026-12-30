'use strict';
const assert=require('node:assert/strict');
const q=require('../web/quality.js');
const node=(Name,Delay,metrics,CanSelect=true)=>({Name,Delay,metrics,CanSelect});
const stable=node('[高级] 美国 03',170,{samples:12,mean:173,success:100,jitter:3,ageMs:1});
const fast=node('[基础] 日本 01',84,{samples:20,mean:192,success:75,jitter:84,ageMs:1});
const blank=node('[基础] 香港 02',140,{samples:1,mean:140,success:100,jitter:null});
const faulty=node('[高级] 香港 01',0,stable.metrics),waiting=node('台湾 01',-1,stable.metrics),hidden=node('未知',1,null,false);
const list=[fast,stable,blank,faulty,waiting,hidden];
assert.equal(q.recommend(list,'delay').node,fast);
assert.equal(q.recommend(list,'quality').node,stable);
assert.equal(q.recommend(list,'stable').node,stable);
assert.equal(q.recommend(list,'premium').node,stable);
assert.equal(q.recommend([waiting,faulty,hidden],'quality'),null);
assert.equal(q.recommend([blank],'stable').tag,'近期测速');
assert.match(q.detail(stable),/12 次|3 ms/);assert.doesNotMatch(q.detail(blank),/null|undefined|波动/);
assert.ok(q.compare(blank,waiting,'quality')<0);
assert.ok(q.compare(waiting,faulty,'stable')<0);
assert.ok(q.compare({...stable,Delay:10000},waiting,'delay')<0);
assert.equal(q.recommend([{...stable,Selected:true}],'quality').tag,'当前优选');
assert.equal(list[0],fast);
const t=1740000000000;
function bound(row,opt={},reading=null){
 return {...row,scoped:true,reading,metrics:{...row.metrics,firstAt:t-3600000,lastAt:t-1000,latest:row.Delay,ok:9,...opt}};
}
const good=bound(stable),stale=bound(stable,{lastAt:t-900001}),fail=bound(fast,{latest:null}),moved=bound(stable,{latest:169});
assert.equal(q.recommend([stale,fail,moved],'quality',t),null);
assert.equal(q.recommend([bound(stable,{lastAt:t+1})],'delay',t),null);
assert.equal(q.recommend([bound(stable,{lastAt:t-900000})],'quality',t).node.Name,stable.Name);
assert.equal(q.recommend([bound(fast,{ok:2})],'quality',t).rating.score,null);
assert.equal(q.assess(good,'quality',t).confidence,'初步评分');
assert.equal(q.assess(bound(stable,{firstAt:t-7200000}),'quality',t).confidence,'跨时段样本');
assert.equal(q.recommend([bound(stable,{samples:100,ok:3,success:3},{site:'github',at:t,delay:33})],'download',t),null);
const data=(site,ms,age=100)=>({site,delay:ms,at:t-age});
for(const [id,scene] of Object.entries(q.scenes)){
  assert.equal(scene.weights.reduce((v,n)=>v+n),100);
  const result=q.assess(good,id,t);
  assert(result.score>0&&result.score<=100&&result.eligible);
  assert(result.points.every(x=>x>=0&&x<=100));
  if(!scene.site)continue;
  const positive=bound(fast,{},data(scene.site,64));
  assert.equal(q.recommend([good,positive],id,t).node,positive);
  assert.equal(q.assess(positive,id,t).score,q.assess(bound(fast),id,t).score);
  assert.equal(q.recommend([bound(stable,{},data(scene.site,0))],id,t),null);
  for(const reading of [data(scene.site,30,600000),data(scene.site,30,-1),data('other',33),data(scene.site,Infinity)])
    assert.equal(q.recommend([good,bound(fast,{},reading)],id,t).node,good);
}
console.log('Node recommendation: 13 base cases plus freshness, identity bounds, successful sample thresholds and 6 scenarios passed');
