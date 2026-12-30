'use strict';
// The observer receives the last measurement, not an independent measurement
// per refresh. Keep only records actually seen in this session. Nothing here
// has access to a host command, a provider, or the persistent quality store.
const OrbitPulse=(()=>{
  const cap=24,minute=60000,span=15*minute,breakAfter=2*minute;

  function age(at,now){
    if(!at)return '时间未知';
    const diff=now-at;
    if(diff<0)return '时间偏快';
    if(diff<10000)return '刚刚';
    return diff<minute?Math.floor(diff/1000)+' 秒前':Math.floor(diff/minute)+' 分钟前';
  }
  function describe(record,now){
    if(!record)return '';
    const p=record.points;
    if(!p.length)return '缺少测速时间';
    const values=[];
    for(let i=1;i<p.length;i+=2)if(p[i]>0)values.push(p[i]);
    const n=values.length,failures=p.length/2-n;
    const parts=['最新测速 '+age(p.at(-2),now),'近期记录 '+p.length/2+' 条'];
    if(failures)parts.push(failures+' 条未成功');
    if(n>=3){
      values.sort((a,b)=>a-b);
      const middle=(values[(n-1)>>1]+values[n>>1])/2;
      const avg=values.reduce((a,b)=>a+b,0)/n;
      const dev=Math.sqrt(values.reduce((s,x)=>s+(x-avg)**2,0)/n);
      parts.push('中位延迟 '+middle+' ms','标准差 '+Number(dev.toFixed(1))+' ms');
      if(n>=20)parts.push('P95 '+values[Math.ceil(n*.95)-1]+' ms');
      parts.push('仅统计有延迟的记录，测速目标可能不同');
    }
    return parts.join(' · ');
  }

  // A break and a separate mark distinguish a failed attempt from low latency.
  // Position on the x axis denotes order, so long gaps also break the trace.
  function trace(p){
    let lo=Infinity,hi=0,valid=0;
    for(let i=1;i<p.length;i+=2){
      const value=p[i];
      if(!value)continue;
      lo=Math.min(lo,value);hi=Math.max(hi,value);valid++;
    }
    if(valid<3)return null;
    const mid=(lo+hi)/2,range=Math.max(hi-lo,mid*.2,10);
    let route='',miss='',dots='',join=false;
    for(let i=0;i<p.length;i+=2){
      const x=+(4+92*i/(p.length-2)).toFixed(1);
      const value=p[i+1];
      if(!value){
        miss+='M'+x+' 12m-1.8-1.8l3.6 3.6m0-3.6l-3.6 3.6';
        join=false;
        continue;
      }
      const y=+(9-12*(value-mid)/range).toFixed(1);
      const connected=join&&p[i]-p[i-2]<=breakAfter;
      route+=(connected?'L':'M')+x+' '+y;
      const next=p[i+3]>0&&p[i+2]-p[i]<=breakAfter;
      if(!next)dots+='M'+x+' '+y+'h.01';
      join=true;
    }
    return {route,dots,miss};
  }
  const svg=tag=>document.createElementNS('http://www.w3.org/2000/svg',tag);
  const set=(e,t)=>{if(e.textContent!==t)e.textContent=t};
  function attach(card){
    const meta=card?.querySelector('.wm-meta');
    if(!meta)return null;
    const wrap=document.createElement('span'),count=document.createElement('span'),
      stamp=document.createElement('span'),plot=svg('svg');
    wrap.className='opulse';
    wrap.setAttribute('aria-hidden','true');
    wrap.hidden=true;
    count.className='opulse-count';stamp.className='opulse-age';
    plot.setAttribute('viewBox','0 0 100 18');
    plot.setAttribute('preserveAspectRatio','none');
    plot.setAttribute('focusable','false');
    const paths=['route','dots','miss'].map(tag=>{
      const path=svg('path');
      path.setAttribute('class','opulse-'+tag);
      path.setAttribute('vector-effect','non-scaling-stroke');
      plot.append(path);
      return [path,tag];
    });
    wrap.append(plot,count,stamp);meta.append(wrap);
    return {card,wrap,stamp,plot,count,paths,prior:card.getAttribute('aria-description')};
  }
  function describeCard(part,description){
    const card=part.card;
    const text=description&&!card.getAttribute('aria-label')?.includes(description)
      ?[part.prior,description].filter(Boolean).join('，'):part.prior;
    if(text===card.getAttribute('aria-description'))return;
    if(text===null)card.removeAttribute('aria-description');
    else card.setAttribute('aria-description',text);
  }
  function render(part,name,record,now){
    if(!part)return;
    const {wrap,stamp,plot,count,paths}=part;
    describeCard(part,describe(record,now));
    if(!record){
      if(!wrap.hidden){
        wrap.hidden=true;part.name='';part.version=0;
        set(count,'');set(stamp,'');
        for(const [path] of paths)path.removeAttribute('d');
      }
      return;
    }
    const p=record.points;
    set(stamp,age(p.at(-2),now));
    if(name===part.name&&part.version===record.version)return;
    const animate=name===part.name&&!wrap.hidden;
    part.name=name;part.version=record.version;
    const line=trace(p);
    for(const [path,key] of paths){
      if(line?.[key])path.setAttribute('d',line[key]);
      else path.removeAttribute('d');
    }
    plot.toggleAttribute('hidden',!line);
    wrap.toggleAttribute('data-failed',record.failed);
    set(count,p.length>2?p.length/2+' 条':'');
    wrap.hidden=false;
    if(animate&&typeof OrbitMotion!=='undefined')
      OrbitMotion.play(wrap,[{opacity:.45},{opacity:1}],180);
  }

  return class OrbitPulse{
    constructor(){
      this.history=new Map();this.turn=0;this.version=0;
    }
    sample(model,now=Date.now()){
      if(this.disposed)return;
      const rows=model?.rows||[],turn=++this.turn,cutoff=now-span;
      this.now=now;
      for(let i=0;i<Math.min(rows.length,2048);i++){
        const row=rows[i];
        if(!row||typeof row.name!=='string'||!row.name||row.name.length>160)continue;
        const {name,code,conflict,ms,at}=row;
        if(!Number.isInteger(ms)||ms<0||ms>65535)continue;
        const timed=Number.isSafeInteger(at)&&at>0&&at>=cutoff&&at<=now+minute;
        let record=this.history.get(name);
        if(!record||record.code!==code||record.conflict!==conflict){
          record={code,conflict,points:[],version:++this.version};
          this.history.set(name,record);
        }
        record.turn=turn;
        const p=record.points,latest=p.at(-2);
        if(!timed){
          if(p.length||record.failed!==(ms===0))record.version=++this.version;
          p.length=0;record.failed=ms===0;
          continue;
        }
        if(at===latest&&p.at(-1)===ms&&p[0]>=cutoff)continue;
        // Regressing clocks or a different location start a new series.
        if(at<latest)p.length=0;
        if(at===latest)p[p.length-1]=ms;
        else p.push(at,ms);
        let drop=Math.max(0,p.length-2*cap);
        while(drop<p.length&&p[drop]<cutoff)drop+=2;
        if(drop)p.splice(0,drop);
        record.failed=ms===0;
        record.version=++this.version;
      }
      // A removed, expired, or no-longer-measured leaf must not come back
      // with old records if a new leaf reuses its name.
      for(const [name,record] of this.history)if(record.turn!==turn)this.history.delete(name);
    }
    summary(name){return describe(this.history.get(name),this.now)}
    bind(leftRoot,rightRoot){
      if(this.disposed)return;
      this.unbind();
      this.left=attach(leftRoot);this.right=attach(rightRoot);
    }
    show(activeName,candidateName){
      render(this.left,activeName,this.history.get(activeName),this.now);
      render(this.right,candidateName,this.history.get(candidateName),this.now);
    }
    unbind(){
      for(const part of [this.left,this.right]){
        if(!part)continue;
        describeCard(part,'');
        part.wrap.getAnimations().forEach(a=>a.cancel());
        part.wrap.remove();
      }
      this.left=this.right=null;
    }
    destroy(){this.unbind();this.history.clear();this.disposed=true}
  };
})();
if(typeof module!=='undefined')module.exports=OrbitPulse;
