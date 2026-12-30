'use strict';
// Pure local comparisons. A candidate remains a preview until the main chooser confirms it.
const OrbitQuality=(()=>{
  const minute=60000,baseLifetime=15*minute,siteLifetime=10*minute;
  const scenes=Object.freeze({
    quality:{label:'综合',weights:[30,35,15,20],note:'兼顾典型延迟、成功率、波动和高延迟。'},
    stable:{label:'稳定',weights:[10,50,25,15],note:'优先考虑成功率，减少频繁起伏。'},
    meeting:{label:'会议',weights:[30,30,30,10],note:'均衡延迟与波动。未测语音、UDP 或丢包。'},
    video:{label:'视频',weights:[15,35,15,35],site:'youtube',target:'YouTube',note:'重视高延迟和成功率。未测画质、带宽或解锁。'},
    download:{label:'下载',weights:[10,45,5,40],site:'github',target:'GitHub',note:'看成功率和高延迟。未测大文件吞吐量。'},
    ai:{label:'AI',weights:[35,35,5,25],site:'chatgpt',target:'ChatGPT',note:'关注响应和成功率。未测账号权限或模型可用性。'}
  });
  const premium=n=>/^[\[【]\s*(高级|专线|premium|pro)/i.test(n.Name);
  const modeOf=k=>Object.hasOwn(scenes,k)?k:'quality';
  const valid=x=>Number.isFinite(x)&&x>=0;
  const pct=n=>Number(n.toFixed(1))+'%';
  const bounded=n=>Math.max(0,Math.min(100,n));
  const curve=(v,scale)=>100/(1+v/scale);
  const span=m=>valid(m?.firstAt)&&valid(m?.lastAt)?m.lastAt-m.firstAt:0;
  function reliability(n){
    const m=n.metrics;
    return !!m&&m.samples>=3&&(m.ok??m.samples)>=3&&valid(m.success)&&m.success<=100&&valid(m.mean)&&valid(m.jitter);
  }
  function baseReason(n,at){
    const m=n.metrics;
    if(!n.CanSelect)return '不可手动选择';
    if(n.Delay===0)return '最近测速未成功';
    if(!valid(n.Delay))return '等待基准测速';
    if(!n.scoped)return '';
    if(!m?.samples||!valid(m.lastAt))return '缺少同一节点的样本';
    if(m.lastAt>at||at-m.lastAt>baseLifetime)return '测速已过期';
    if(m.latest!==n.Delay)return '等待测速核对';
    if(m.samples>=3&&valid(m.success)&&m.success<50)return '成功率低于 50%';
    return '';
  }
  function siteStatus(n,mode,at){
    const scene=scenes[modeOf(mode)],s=n.reading;
    if(!scene.site)return '';
    if(s?.site!==scene.site||!valid(s.delay)||!valid(s.at)||s.at>at||at-s.at>=siteLifetime)return 'missing';
    return s.delay>0?'ok':'failed';
  }
  function assess(n,mode='quality',at=Date.now()){
    const scene=scenes[modeOf(mode)],m=n.metrics;
    const site=siteStatus(n,mode,at);
    const reason=baseReason(n,at)||(site==='failed'?scene.target+' 最近未测通':'');
    const result={eligible:!reason,reason,site,score:null,confidence:'样本不足',points:null};
    if(reason||!reliability(n))return result;
    const typical=.4*n.Delay+.6*(m.median??m.mean),tail=m.p95??m.mean;
    if(!valid(typical)||!valid(tail))return result;
    const points=[curve(typical,180),bounded(m.success),curve(m.jitter,30),curve(tail,350)];
    result.points=points;
    result.score=Math.round(points.reduce((s,p,i)=>s+p*scene.weights[i],0))/100;
    result.confidence=m.ok>=8&&span(m)>=60*minute?'跨时段样本':'初步评分';
    return result;
  }
  function compareRated(a,b,mode){
    const {node:x,rating:p}=a,{node:y,rating:q}=b;
    const state=n=>valid(n.Delay)?n.Delay>0?0:2:1;
    if(p.eligible!==q.eligible)return p.eligible?-1:1;
    const status=state(x)-state(y);
    if(status)return status;
    if(mode==='delay')return x.Delay-y.Delay||0;
    if(mode==='premium'&&premium(x)!==premium(y))return premium(x)?-1:1;
    if((p.score===null)!==(q.score===null))return p.score===null?1:-1;
    if((p.site==='ok')!==(q.site==='ok'))return p.site==='ok'?-1:1;
    return (q.score??0)-(p.score??0)||x.Delay-y.Delay||0;
  }
  function compare(a,b,mode='quality',at=Date.now()){
    return compareRated({node:a,rating:assess(a,mode,at)},{node:b,rating:assess(b,mode,at)},mode);
  }
  function rank(rows,mode='quality',at=Date.now()){
    const rated=rows.map(node=>({node,rating:assess(node,mode,at)}));
    return rated.sort((a,b)=>compareRated(a,b,mode));
  }
  function choice(ordered,mode){
    const chosen=ordered.find(r=>r.rating.eligible);
    if(!chosen)return null;
    const {node:n,rating:r}=chosen,m=n.metrics;
    const tag=n.Selected?'当前优选':mode==='delay'?'最低延迟':mode==='premium'&&premium(n)?'高级优先':
      r.score===null?'近期测速':mode==='stable'?'稳定优先':modeOf(mode)==='quality'?'综合推荐':scenes[mode].label+'参考';
    const reason=r.score===null?n.Delay+' ms · 稳定性样本不足':
      n.Delay+' ms · 波动 '+Math.round(m.jitter)+' ms · 成功 '+pct(m.success);
    return {node:n,tag,reason,rating:r};
  }
  function recommend(rows,mode='quality',at=Date.now()){return choice(rank(rows,mode,at),mode)}
  function detail(n,hours=24){
    const m=n.metrics;
    if(!m||!m.samples)return n.scoped?'暂无同一节点的近期测速':'无近期历史记录';
    const data=['近 '+(hours===24?'24 小时':hours/24+' 天')+' '+m.samples+' 次测速'];
    if(m.sessionOnly)data.push('本次最多 12 次，不入历史');
    if(valid(m.mean))data.push('平均 '+Math.round(m.mean)+' ms');
    if(valid(m.jitter))data.push('波动 '+Math.round(m.jitter)+' ms');
    if(valid(m.success))data.push('成功 '+pct(m.success));
    if(valid(m.ageMs))data.push('最近 '+(m.ageMs<minute?'1 分钟内':Math.floor(m.ageMs/minute)+' 分钟前'));
    return data.join(' · ');
  }
  // Only unambiguous *labels* qualify. Never derive a charge from a location,
  // an ordinal, a benchmark, a traffic counter or a transport name.
  function multiplier(raw){
    if(typeof raw!=='string'||raw.length>256)return null;
    const s=raw.normalize('NFKC').toLowerCase();
    const values=new Set();
    // e.g. 美国03-0.1倍, 0.5x, 倍率 1.5. Do not infer a value for "x2" in
    // machine names, bare numbers, ranges, resolutions or compound rates.
    const tokens=/(?:倍率\s*[:=]?\s*(\d+(?:\.\d+)?)\s*(?:倍(?!率)|[x×])?(?![\d.a-z])|(\d+(?:\.\d+)?)\s*(?:倍(?!速)率?|[x×](?![\da-z.])))/gu;
    for(const m of s.matchAll(tokens)){
      const text=m[1]||m[2],prefix=s.slice(0,m.index);
      if(!/^(0|[1-9]\d{0,2})(?:\.\d{1,3})?$/.test(text)||Number(text)>100||
         /[\d.,+e]$|\de-?$|(?:^|[\s(])-\s*$|\d(?:\.\d+)?\s*(?:~|至|–|—|\/)\s*$/u.test(prefix)||
         /^\s*(?:[-~至–—/])\s*\d/.test(s.slice(m.index+m[0].length))||
         /(?:^|[^\p{L}\d.])(?:0|[1-9]\d*)(?:\.\d+)?\s*-\s*$/u.test(prefix))return null;
      values.add(Number(text));
    }
    return values.size===1?[...values][0]:null;
  }
  // The proxy page and the analysis view share one set of baseline weights.
  // Secondary checks affect prioritisation, never the numeric baseline score.
  function proxyRating(item,metrics,scene,at,signals={}){
    const mode=modeOf(scene),m=metrics;
    const hasSamples=Number.isSafeInteger(m?.samples)&&m.samples>0&&
      Number.isInteger(m.ok)&&m.ok>=0&&m.ok<=m.samples&&Number.isSafeInteger(m.lastAt)&&m.lastAt>0;
    const fresh=hasSamples&&at>=m.lastAt&&at-m.lastAt<=baseLifetime;
    const manual=signals.baseline;
    const recent=manual?.site==='baseline'&&valid(manual.at)&&at>=manual.at&&at-manual.at<siteLifetime&&valid(manual.delay);
    const uncovered=recent&&(!hasSamples||manual.at>=m.lastAt&&manual.delay!==(m.latest||0));
    const delay=uncovered?manual.delay:!fresh?-1:m.latest>0?m.latest:m.ok<m.samples?0:-1;
    const n={Name:item.name,CanSelect:item.available!==false,Delay:delay,metrics:m,scoped:true,reading:signals.reading};
    const r=assess(n,mode,at);
    let status='scored',reason=r.reason,brief='',priority=0;
    if(!n.CanSelect){status='blocked';reason='该节点当前受限'}
    else if(signals.paused){status='paused';reason=signals.paused}
    else if(mode==='meeting'&&item.udp!==true){
      status='noUdp';reason='这条线路未声明可用的 UDP 传输';
    }else if(delay===0){status='failed';reason='最近一次基准请求未测通'}
    else if(r.site==='failed'){status='failed';reason=scenes[mode].target+' 最近一次请求未测通'}
    else if(uncovered){status='pending';reason='等待同一节点的基准记录同步'}
    else if(!hasSamples){status='missing';reason='暂无同一节点的基准记录'}
    else if(!fresh){status='expired';reason=m.lastAt>at?'记录时间异常，需要重新测速':'最近的基准样本已超过 15 分钟'}
    else if(delay<0){status='missing';reason='暂无可核对的延迟记录'}
    else if(!r.eligible){status='failed';reason=r.reason}
    else if(r.score===null){status='collecting';reason='累计 3 次基准成功后评分，当前 '+m.ok+' 次'}
    if(r.site&&!signals.paused){
      priority=r.site==='ok'?0:r.site==='missing'?1:2;
      brief=scenes[mode].target+' '+(r.site==='ok'?'测通':r.site==='missing'?'待测':'未测通');
    }
    if(mode==='meeting'&&item.udp===true&&!signals.paused){
      const u=signals.udp,outcome={pass:'通过',timeout:'超时',refused:'拒绝',invalid:'响应无效',unavailable:'无结果'};
      const ok=u&&u.ntp==='pass'&&u.stun==='pass';
      const failed=u&&[u.ntp,u.stun].some(v=>['timeout','refused','invalid'].includes(v));
      priority=ok?0:failed?2:1;
      brief=!u?'UDP 支持 · 暂无近期实测':ok?'NTP 和 STUN 均通过':
        'NTP '+(outcome[u.ntp]||'无结果')+' · STUN '+(outcome[u.stun]||'无结果');
    }
    const score=status==='scored'?r.score:null;
    return {status,reason,brief,priority,score,mode,delay,metrics:m,multiplier:multiplier(item.name),
      points:score===null?null:r.points,confidence:r.confidence};
  }
  const grade={scored:0,collecting:1,pending:1,missing:2,expired:2,paused:2,failed:3,noUdp:4,blocked:5};
  function compareProxy(a,b,cost=false){
    const x=grade[a.status],y=grade[b.status];
    if(cost){
      // Explicit failures and unsupported routes cannot lead the cost list.
      if(x>=3||y>=3)return x-y;
      if(a.multiplier!==b.multiplier)return (a.multiplier??Infinity)-(b.multiplier??Infinity);
    }
    return x-y||a.priority-b.priority||(b.score??0)-(a.score??0)||
      (x<2?a.delay-b.delay:0);
  }
  return {compare,recommend,rank,choice,detail,assess,scenes,baseLifetime,siteLifetime,
    multiplier,proxyRating,compareProxy};
})();
if(typeof module!=='undefined')module.exports=OrbitQuality;
