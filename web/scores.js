'use strict';
// Read-only projection of the current profile's identity-bound history.
// No host messages, new storage, timers, probes or route changes.
window.OrbitScores=(()=>{
  const profiles={
    'qs-day':['日常评分','quality'],'qs-stable':['稳定优先','stable'],
    'qs-voice':['语音参考','meeting'],'qs-video':['影音参考','video'],
    'qs-ai':['AI 参考','ai'],'qs-download':['下载参考','download'],
    'qs-cost':['低倍率','quality']
  };
  const titles={blocked:'受限',paused:'已暂停',noUdp:'无 UDP',failed:'未通过',pending:'同步中',
    missing:'待测',expired:'已过期',collecting:'积累中'};
  const metrics=['典型延迟','请求成功率','延迟波动','高延迟 P95'];
  const $=id=>document.getElementById(id);
  const make=(tag,cls='',text='')=>{
    const el=document.createElement(tag);if(cls)el.className=cls;el.textContent=text;return el;
  };
  const q=OrbitQuality;
  const isMetric=v=>Number.isFinite(v)&&v>=0;
  const fmtMs=m=>isMetric(m)?Math.round(m)+' ms':'—';
  const fmtPct=p=>isMetric(p)?Number(p.toFixed(1))+'%':'—';
  const costText=v=>v==null?'未标注':v+'×';
  function age(at,now){
    const value=now-at;
    return !at||value<0?'无近期记录':value<60000?'1 分钟内':value<3600000?
      Math.floor(value/60000)+' 分钟前':Math.floor(value/3600000)+' 小时前';
  }
  function udpEvidence(state,now){
    const u=state?.udpCheck;
    const results=['pass','timeout','invalid','refused','unavailable'];
    if(state?.mode!=='global'||!u||u.reason!=='ready'||u.running||
       !Number.isSafeInteger(u.checkedAt)||u.checkedAt<=0||now<u.checkedAt||now-u.checkedAt>=q.siteLifetime||
       !Number.isSafeInteger(u.generation)||u.generation!==state.networkRecovery?.generation||
       !results.includes(u.ntp)||!results.includes(u.stun))return null;
    return u;
  }
  function attach(client,{frame,read}){
    const c=client,select=$('quickSort'),list=$('clNodeList');
    if(!select||!list)return;
    const group=make('optgroup');
    group.label='质量与成本 · 仅排序';
    for(const [value,[label]] of Object.entries(profiles))group.append(new Option(label,value));
    select.append(group);
    const cache=new Map(),labels=new WeakMap();
    let signature='',stamp=0,seen=0,until=0,mode='',rows=null,rated=0,marked=0,paused='';
    let dialog=null,expanded=null;
    const visible=()=>c.visible&&c.page==='profiles'&&!document.hidden&&!c.state?.parallel&&!!c.profile;
    function dismiss(){
      if(!dialog)return;
      const old=dialog;expanded=dialog=null;
      if(old.open)old.close();
      old.remove();
    }
    function reset(){
      if(mode||rows){cache.clear();rows=null;signature=mode=paused='';stamp++}
      dismiss();
    }
    function sync(){
      if(!visible()||!Object.hasOwn(profiles,select.value))reset();
      else if(expanded&&!cache.has(expanded))dismiss();
    }
    document.addEventListener('visibilitychange',()=>{
      sync();if(visible()&&Object.hasOwn(profiles,select.value))c.drawNodes(false);
    });
    // A clock tick only checks the current revision and expiry deadline. Read
    // history once per visible batch, never for each virtual-list row.
    function version(sort){
      if(!Object.hasOwn(profiles,sort)||!visible()){reset();return 0}
      const now=Date.now(),s=c.state,[ready,identity,serial]=frame();
      const udp=sort==='qs-voice'?udpEvidence(s,now):null;
      const reason=!c.active?'请先启动这份配置':c.private||s?.private?'隐私模式已暂停评分':
        s?.testing||s?.uncertain?'当前线路待确认':!s?.qualityScoped||!ready?'等待节点身份核对':'';
      const key=JSON.stringify([sort,c.key,c.id,s?.epoch,identity,reason,reason?0:serial,c.lastObservation,
        c.observedAt?.size,udp?[s.selected,udp.checkedAt,udp.ntp,udp.stun,udp.generation]:null]);
      if(rows===c.list&&signature===key&&now>=seen&&now<until)return stamp;
      if(rows!==c.list||mode!==sort||paused!==reason)dismiss();
      rows=c.list;mode=sort;paused=reason;signature=key;seen=now;until=now+30000;
      stamp++;rated=marked=0;cache.clear();
      const scene=profiles[sort][1],site=q.scenes[scene].site;
      const history=paused||!rows.length?null:read(rows.map(n=>n.name));
      const expire=at=>{if(at>now)until=Math.min(until,at)};
      if(udp)expire(udp.checkedAt+q.siteLifetime);
      for(const n of rows){
        const m=history?.get(n.name),reading=!paused&&site?c.siteReading(n.name,site):null;
        const baseline=!paused?c.siteReading(n.name,'baseline'):null;
        const result=q.proxyRating(n,m,scene,now,{paused,reading,baseline,udp:!paused&&n.name===s.selected?udp:null});
        if(result.score!==null)rated++;
        if(result.multiplier!==null)marked++;
        if(m?.lastAt)expire(m.lastAt+q.baseLifetime+1);
        if(reading?.at)expire(reading.at+q.siteLifetime);
        if(baseline?.at)expire(baseline.at+q.siteLifetime);
        cache.set(n,result);
      }
      if(expanded){
        const next=cache.get(expanded);
        if(next)renderSheet(expanded,next);else dismiss();
      }
      return stamp;
    }
    function tick(){
      if(!Object.hasOwn(profiles,select.value)||!visible()){if(mode)reset();return}
      const previous=stamp;
      if(version(select.value)!==previous)c.drawNodes(false);
    }
    function order(items,sort){
      if(!mode||sort!==mode||rows!==c.list)return;
      items.sort((a,b)=>q.compareProxy(cache.get(a),cache.get(b),sort==='qs-cost'));
    }
    function hint(){
      if(!mode)return '';
      if(mode==='qs-cost')return '名称标注 '+marked+' 条 · 同倍率参考质量 · 费用以服务商为准';
      if(paused)return paused;
      if(!rated)return '选择「评分基准」，同一线路成功 3 次后评分';
      return '已评分 '+rated+' 条 · 点分数查看依据 · 仅排序';
    }
    function decorate(line,n){
      if(line.dataset.qs===String(stamp))return;
      line.dataset.qs=String(stamp);
      const old=line.querySelector('.qs-chip'),r=cache.get(n);
      if(!r||n.available===false){
        if(!labels.has(n))labels.set(n,q.multiplier(n.name));
        const value=labels.get(n);
        if(value===null||n.available===false){old?.remove();return}
        if(old?.tagName==='SPAN')return;
        const badge=make('span','qs-chip qs-rate',costText(value));
        badge.title='节点名称中的倍率标注，实际计费以服务商为准。节点排序可选「低倍率」。';
        old?.remove();line.querySelector('.cl-node-info').after(badge);return;
      }
      let btn=old;
      if(btn?.tagName!=='BUTTON'){
        old?.remove();
        btn=make('button','qs-chip');btn.type='button';btn.setAttribute('aria-haspopup','dialog');
        btn.append(make('b'),make('span'));
        line.querySelector('.cl-node-info').after(btn);
      }
      const label=r.score===null?titles[r.status]:r.score.toFixed(1);
      const udp=mode==='qs-voice'&&r.score!==null?['两项通过','UDP 未知','需复查'][r.priority]:'';
      const secondary=mode==='qs-cost'?label:udp||(r.multiplier!==null?costText(r.multiplier):'');
      const main=mode==='qs-cost'?costText(r.multiplier):label;
      if(btn.firstChild.textContent!==main)btn.firstChild.textContent=main;
      if(btn.lastChild.textContent!==secondary)btn.lastChild.textContent=secondary;
      const warn=r.status==='failed'||(udp&&r.priority===2);
      btn.dataset.tone=warn?'bad':r.score!==null?'good':mode==='qs-cost'&&r.multiplier!==null?'cost':'idle';
      const detail=[profiles[mode][0],r.score===null?r.reason:r.score.toFixed(1)+' 分',
        r.brief,r.multiplier!==null?'标注倍率 '+costText(r.multiplier):''].filter(Boolean).join(' · ');
      btn.title=detail+' · 查看依据';
      btn.setAttribute('aria-label',(c.private||c.state?.private?'该节点':n.name)+'，'+detail+'，查看依据');
    }
    function renderSheet(n,r){
      const d=dialog,m=r.metrics,scene=q.scenes[r.mode],now=Date.now();
      if(!d)return;
      const name=c.private||c.state?.private?'当前选择':n.name;
      const stampAge=m?.samples?age(m.lastAt,now):'无近期记录';
      const body=d.querySelector('.qs-body');
      const key=JSON.stringify([name,mode,r,stampAge],(k,v)=>k==='ageMs'?undefined:v);
      if(body.renderKey===key)return;
      body.renderKey=key;
      const title=d.querySelector('h2');title.textContent=name;title.title=name;
      const value=make('div','qs-value');
      value.append(make('strong','',r.score===null?'—':r.score.toFixed(1)),make('small','','/ 100'));
      const about=make('div','qs-about');
      about.append(make('strong','',profiles[mode][0]+' · '+(r.score===null?titles[r.status]:r.confidence)),
        make('p','',r.reason||('最近基准 '+stampAge+' · '+m.ok+' / '+m.samples+' 成功')));
      const hero=make('div','qs-hero');hero.append(value,about);
      const facts=make('div','qs-facts');
      const t=m?.latest>0&&m?.median>0 ? .4*m.latest+.6*m.median : null;
      const measurements=[fmtMs(t),fmtPct(m?.success),fmtMs(m?.jitter),fmtMs(m?.p95)];
      metrics.forEach((name,i)=>{
        const row=make('div','qs-metric'),bar=make('span','qs-bar'),fill=make('i');
        const points=r.points?.[i];fill.style.width=(isMetric(points)?points:0)+'%';
        bar.append(fill);bar.setAttribute('aria-hidden','true');
        row.append(make('span','',name),make('b','',measurements[i]),bar,make('small','','权重 '+scene.weights[i]+'%'));
        facts.append(row);
      });
      const summary=make('div','qs-notes');
      const text=(label,content)=>{const item=make('p');item.append(make('b','',label),make('span','',content));summary.append(item)};
      const latest=m?.latest>0?fmtMs(m.latest):m?.ok<m?.samples?'未测通':'无数据';
      text('基准',m?.samples?'最近一次 '+latest+' · '+stampAge+'。共 '+m.samples+' 次请求，'+(m.samples-m.ok)+' 次失败。':'没有可核对的记录');
      if(r.brief)text('辅助检测',r.brief+'。仅影响排序与可用提示，不计入基准分。');
      text('流量倍率',r.multiplier===null?'未发现明确标注。':'名称标注 '+costText(r.multiplier)+'，实际计费以服务商为准。');
      const notes=make('p','qs-caption','按近 24 小时同一线路至 gstatic 的记录计算。典型延迟取最近一次的 40% 和中位数的 60%。需至少成功 3 次、成功率 ≥50%，最新请求须在 15 分钟内成功。仅统计请求结果，未测网络层丢包。');
      if(m?.sessionOnly)notes.textContent+=' 该名称仅使用本次会话最多 12 条记录。';
      if(scene.site)notes.textContent+=' '+scene.note;
      if(r.mode==='meeting')notes.textContent+=' 语音排序另参考当前固定节点在同一网络上最近 10 分钟的 UDP 诊断，未测通话质量。';
      body.replaceChildren(hero,facts,summary,notes);
    }
    function open(line){
      const n=line.item;
      if(!visible()||dialog||document.querySelector('dialog[open]')||mode!==select.value||
        c.filtered?.[Number(line.getAttribute('aria-posinset'))-1]!==n||!cache.has(n))return;
      expanded=n;
      const d=dialog=make('dialog');d.id='clScoreSheet';d.setAttribute('aria-labelledby','clScoreName');
      const top=make('div','qs-top'),header=make('div'),title=make('h2');
      title.id='clScoreName';
      const close=make('button','qs-close','关闭');close.type='button';close.onclick=dismiss;
      header.append(make('small','','线路评分依据'),title);top.append(header,close);
      d.append(top,make('div','qs-body'));
      d.addEventListener('cancel',e=>{e.preventDefault();dismiss()});
      d.addEventListener('close',()=>{if(dialog===d)dismiss()});
      d.addEventListener('click',e=>{
        if(e.target!==d)return;
        const r=d.getBoundingClientRect();
        if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)dismiss();
      });
      document.body.append(d);renderSheet(n,cache.get(n));d.showModal();
    }
    list.addEventListener('click',e=>{
      const b=e.target.closest('button.qs-chip');
      if(!b||e.detail>1||e.detail&&b.intent!==c.nodeIntent(b))return;
      const line=b.closest('.cl-node');
      if(!line||!list.contains(line))return;
      tick();
      if(b.isConnected)open(line);
    });
    return {sync,version,tick,hint,order,decorate};
  }
  return {attach};
})();
