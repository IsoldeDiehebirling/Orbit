'use strict';
// The mobile/desktop boundary is deliberately plain data. Neither evaluate()
// nor measure() reads a clock, names a server, loads history, or performs I/O.
(function(global){
  const modes={
    daily:{label:'日常',weights:[30,35,15,20]},
    stable:{label:'稳定',weights:[10,50,25,15]},
    fast:{label:'低延迟',weights:[60,25,10,5]}
  };
  const targets={both:'双站',google:'Google',cloudflare:'Cloudflare'};
  const time=t=>Number.isSafeInteger(t)&&t>0;
  const finite=x=>Number.isFinite(x)&&x>=0&&x<=600000;
  const latency=x=>finite(x)&&x>0;
  const pct=(ok,n)=>n?Math.round(10000*ok/n)/100:null;
  const curve=(x,scale)=>100/(1+x/scale);
  const recent=(now,at,life)=>time(now)&&time(at)&&now>=at&&now-at<life;
  const none=note=>({rows:[],best:null,note,source:'本机实测',ready:0,total:0});
  const ordered=(a,b)=>Number(b.eligible)-Number(a.eligible)||(b.score??-1)-(a.score??-1)||
    (b.success??-1)-(a.success??-1)||(a.delay??Infinity)-(b.delay??Infinity)||b.ok-a.ok||b.samples-a.samples;

  // Translate one completed native line-check slot into a standard record.
  // Compare like with like: calculate variation WITHIN each site. A difference
  // between ordinary Google and Cloudflare RTTs is not evidence of jitter.
  function measure(row,result,site,rounds,at){
    if(!row||!result||!Object.hasOwn(targets,site)||![1,3].includes(rounds)||!time(at))return null;
    const data={row,source:site,rounds,lastAt:at,samples:0,ok:0,median:null,jitter:null,p95:null,latest:null,volatile:false};
    for(const key of ['google','cloudflare']){
      const values=result[key];
      if(site!=='both'&&key!==site){
        if(values!=null&&(!Array.isArray(values)||values.length))return null;
        continue;
      }
      const series=rounds===1?[values]:values;
      if(!Array.isArray(series)||series.length!==rounds)return null;
      const ms=[];
      for(const r of series){
        if(!r||!Number.isInteger(r.delay)||r.delay<0||r.delay>65535||typeof r.timeout!=='boolean'||
           !Number.isInteger(r.status)||!(r.status===0||r.status>=100&&r.status<600))return null;
        if(r.delay){
          if(r.phase!=='ok'||r.status!==204||r.timeout)return null;
          ms.push(r.delay);
        }else if(r.phase==='ok'||r.status===204)return null;
      }
      data.samples+=rounds;data.ok+=ms.length;
      if(!ms.length)continue;
      data.latest=Math.max(data.latest||0,series[rounds-1].delay);
      ms.sort((a,b)=>a-b);
      const mid=(ms[(ms.length-1)>>1]+ms[ms.length>>1])/2;
      data.median=Math.max(data.median||0,mid);
      data.p95=Math.max(data.p95||0,ms.at(-1)); // nearest rank, n <= 3
      if(ms.length>1){
        const mean=ms.reduce((a,b)=>a+b,0)/ms.length;
        const deviation=Math.sqrt(ms.reduce((sum,x)=>sum+(x-mean)**2,0)/ms.length);
        data.jitter=Math.max(data.jitter||0,deviation);
        const spread=ms.at(-1)-ms[0];
        if(spread>80&&2*spread>mid)data.volatile=true;
      }
    }
    return data;
  }

  function grade(record,mode,now,source){
    const r=record||{},row=r.row,baseline=source==='history';
    const valid=Number.isSafeInteger(r.samples)&&r.samples>0&&Number.isSafeInteger(r.ok)&&r.ok>=0&&r.ok<=r.samples;
    const count=valid?r.samples:0,ok=valid?r.ok:0;
    const item={row,score:null,samples:count,ok,success:pct(ok,count),
      delay:ok&&latency(r.median)?Math.round(r.median):null,
      jitter:ok>=2&&finite(r.jitter)?Math.round(r.jitter):null,
      at:time(r.lastAt)?r.lastAt:null,eligible:false,reason:''};
    const skip=reason=>{item.reason=reason;return item};
    if(row?.available===false)return skip('当前线路不可选');
    if(r.source!=null&&r.source!==source)return skip('检测来源不一致');
    if(!count)return skip('暂无同一线路的样本');
    if(!item.at||!time(now)||item.at>now)return skip('记录时间异常，请重新检测');
    if(baseline?now-item.at>900000:now-item.at>=300000)return skip('实测已过期，请重新检测');
    if(!baseline){
      if(![1,3].includes(r.rounds)||count!==r.rounds*(source==='both'?2:1))return skip('三轮记录不完整');
      if(ok<count)return skip('仅 '+ok+'/'+count+' 次通过，请重新检测');
      if(r.rounds===1)return skip('单轮样本不足，请使用三轮对比');
    }
    if(r.pending)return skip('等待本次基准记录同步');
    if(!r.latest)return skip('最近一次基准请求未测通');
    if(ok<3)return skip('样本不足，已成功 '+ok+'/3 次');
    if(5*ok<4*count)return skip('成功率低于 80%，暂不推荐');
    if(item.delay==null||item.jitter==null||!latency(r.latest)||!latency(r.p95))return skip('实测指标不完整');
    if(r.volatile||r.jitter>80&&2*r.jitter>r.median)return skip('延迟波动较大，请再测一次');
    // Match the existing OrbitQuality baseline for daily and stable. A single
    // short batch uses its median; there is no separately sampled latest RTT.
    const typical=baseline ? .4*r.latest+.6*r.median : r.median;
    const points=[curve(typical,180),item.success,curve(r.jitter,30),curve(r.p95,350)];
    item.score=Math.round(points.reduce((sum,p,i)=>sum+p*modes[mode].weights[i],0)/100);
    item.eligible=true;
    item.reason=ok+'/'+count+' 次通过 · '+(source==='both'?'较慢站':'')+'中位 '+item.delay+' ms · 波动 '+item.jitter+' ms';
    return item;
  }

  function evaluate(records,mode,now,source='history'){
    if(!Array.isArray(records)||!time(now)||!(source==='history'||Object.hasOwn(targets,source)))
      return none('无法核对本机记录');
    const scene=Object.hasOwn(modes,mode)?mode:'daily';
    const rows=records.filter(r=>r?.row&&typeof r.row==='object').map(r=>grade(r,scene,now,source)).sort(ordered);
    const ready=rows.filter(x=>x.eligible).length,best=ready?rows[0]:null;
    const batch=source!=='history';
    const label=batch?'线路优选 · '+targets[source]:'近 24 小时 · 评分基准';
    const note=best?modes[scene].label+'偏好 · '+(batch?'仅本批，5 分钟有效':'最近样本在 15 分钟内'):
      batch?'暂无推荐，请用三轮对比并确认全部通过。':'样本不足或质量未达标，建议进行三轮对比。';
    return {rows,best,note,source:label,ready,total:rows.length};
  }

  // Desktop adapter. No raw line names, credentials or samples are retained
  // here. Only a bounded summary and ephemeral catalog keys survive closing
  // the comparison sheet, and only while the same configuration stays active.
  function PrismScore({client,model,read}){
    let batch=null;
    const rowValid=r=>r?.available&&typeof r.key==='string'&&r.key&&Number.isSafeInteger(r.revision)&&r.revision>0;
    function blocked(s,v){
      if(client.private||s?.private)return '隐私模式下暂停评分';
      if(!s||s.libraryClosed||s.parallel||s.fault||s.testing||s.runtimeMissing||s.readOnly||
         v.practice||v.sample)return '请在主窗口使用本机配置';
      if(s.changedProfile||s.uncertain)return '配置或线路已变化，请先核对';
      if(['waiting','checking'].includes(s.networkRecovery?.phase))return '正在等待网络稳定';
      return '';
    }
    const stamp=s=>JSON.stringify([s.epoch,s.running,s.profileId,s.startedAt,s.mode,s.networkRecovery?.generation,
      s.applied?.dns,s.applied?.ipv6,s.tun?.active]);
    function sync(){
      if(!batch)return;
      const s=client.state||model()?.s;
      if(blocked(s,read())||!recent(Date.now(),batch.at,300000)||stamp(s)!==batch.stamp||
         batch.data.some(d=>!s.profiles?.some(p=>p.id===d.id&&p.revision===d.revision&&!p.error)))batch=null;
    }
    function capture({choice,results,site,rounds,at}){
      const m=model(),s=m?.s;
      if(blocked(s,read())||!recent(Date.now(),at,300000)||!Array.isArray(choice)||choice.length<1||
         choice.length>6||!Array.isArray(results)||results.length!==choice.length||
         (batch&&at<batch.at))return false;
      const data=[],seen=new Set();
      for(let i=0;i<choice.length;i++){
        const r=choice[i],value=results[i];
        if(!rowValid(r)||seen.has(r.key)||value?.slot!==i||
           !m.rows.some(x=>x.key===r.key&&x.id===r.id&&x.name===r.name&&x.revision===r.revision&&x.available))return false;
        const point=measure({key:r.key},value,site,rounds,at);
        if(!point)return false;
        seen.add(r.key);
        data.push({...point,id:r.id,revision:r.revision});
      }
      batch={at,stamp:stamp(s),site,data};
      return true;
    }
    function rank(mode='daily'){
      sync();
      const m=model(),s=m?.s,v=read(),why=blocked(s,v),now=Date.now();
      if(why)return none(why);
      if(m.loading||m.busy)return none('等待线路和配置加载完成');
      if(batch&&stamp(s)===batch.stamp){
        const rows=new Map(m.rows.map(r=>[r.key,r]));
        const records=batch.data.map(d=>({...d,row:rows.get(d.row.key)}));
        if(records.every(d=>rowValid(d.row)&&d.row.id===d.id&&d.row.revision===d.revision))
          return evaluate(records,mode,now,batch.site);
        batch=null;
      }
      if(!s.running)return none('可先用线路优选进行三轮对比');
      if(v.snapshot?.Error)return none('正在核对内核状态');
      const profile=s.profiles?.find(p=>p.id===s.profileId);
      if(!profile||profile.error)return none('等待当前配置加载完成');
      const rows=m.rows.filter(r=>r.id===profile.id&&r.revision===profile.revision&&rowValid(r));
      if(!rows.length)return none('当前配置没有可选线路');
      const metrics=s.qualityScoped===true?v.qualityRead?.(rows.map(r=>r.name)):null;
      if(!metrics)return none('暂无可核对的基准记录，可进行三轮对比。');
      const records=rows.map(row=>{
        const data=metrics.get(row.name);
        const fresh=client.siteReading?.(row.name,'baseline');
        const pending=fresh?.site==='baseline'&&recent(now,fresh.at,600000)&&
          (!data?.lastAt||fresh.at>=data.lastAt&&fresh.delay!==(data.latest||0));
        return {...data,row,pending};
      });
      return evaluate(records,mode,now);
    }
    return {sync,capture,rank};
  }
  // Plain-data scheduling proposal. Only propose lines present in the same
  // subscription revision. Region labels are hints, never proof of independence.
  PrismScore.plan=function(data,choices){
    if(!Array.isArray(data?.rows)||!Array.isArray(choices)||!choices.length)return [];
    const options=new Map(choices.map(r=>[r.key,r])),seen=new Set(),pool=[];
    for(const item of data.rows){
      const r=item?.row,c=options.get(r?.key);
      if(item?.eligible!==true||!c||!c.available||r.active||c.active||!r.available||
        typeof c.key!=='string'||!c.key||!c.name||seen.has(c.name)||r.id!==c.id||r.name!==c.name||
        !Number.isSafeInteger(c.revision)||c.revision<=0||r.revision!==c.revision||
        !Number.isSafeInteger(item.score)||item.score<0||item.score>100)continue;
      seen.add(c.name);pool.push(item);
    }
    if(pool.length<2)return pool;
    const first=pool[0],rest=pool.slice(1).filter(x=>x.row.id===first.row.id&&x.row.revision===first.row.revision);
    if(!rest.length)return [first];
    const region=r=>/^[A-Z]{2}$/.test(r.code)&&!['XX','ZZ','UN'].includes(r.code)?r.code:'';
    const code=region(first.row);
    const alt=code&&rest.find(x=>x.score>=rest[0].score-4&&region(x.row)&&region(x.row)!==code);
    return [first,alt||rest[0]];
  };
  PrismScore.evaluate=evaluate;
  PrismScore.measure=measure;
  if(typeof module!=='undefined'&&module.exports)module.exports=PrismScore;
  else global.PrismScore=PrismScore;
})(globalThis);
