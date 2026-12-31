'use strict';
// The view has no authority to probe or switch. Every write uses the native review flow.
window.PrismSmart=({root,client,model,btn,make,icon,nice,action,notify,post,schedule,ranker,lineCheck,read})=>{
  const entry=btn('pm-navrow sm-entry','smart','智能连接');
  entry.innerHTML=icon('branches',21);entry.append('智能连接');entry.hidden=true;
  entry.setAttribute('aria-haspopup','dialog');
  const el=(tag,cls,text)=>make(tag,'sm-'+cls,text);
  const glyph=(name,size=19)=>{const s=el('span','glyph');s.innerHTML=icon(name,size);return s};
  const button=(type,text,run)=>{
    const b=el('button',type,text);b.type='button';
    b.onclick=e=>{e.stopPropagation();if(b.isConnected&&box.open&&available())run()};return b;
  };
  const box=make('dialog','pm-smart'),head=el('header','head'),tabs=el('div','tabs'),body=el('div','body'),foot=el('footer','foot');
  const title=el('h2','title','智能连接'),close=button('close','',()=>dismiss());
  title.id='pmSmartTitle';box.setAttribute('aria-labelledby',title.id);close.setAttribute('aria-label','关闭智能连接');
  close.append(glyph('close',16));head.append(glyph('branches',22),title,close);
  const modes={daily:'日常',stable:'稳定',fast:'低延迟'};
  const hints={daily:'兼顾成功率、延迟和波动',stable:'优先成功率和低波动',fast:'优先较低的典型延迟'};
  const reasons={idle:'启动星轨内核后才能选择备用线路。',mode:'请选择规则或全局模式，并手动指定一条固定主线。',changed:'请先确认当前出口并应用待生效的配置。',dns:'请核对当前 DNS 设置，智能守护支持系统 DNS 和内置加密 DNS。',proxy:'当前系统代理不归星轨管理，请先核对代理归属。',tun:'请先结束 TUN 或自检。',lan:'请先关闭局域网共享。',busy:'请等待正在进行的操作完成。',cooldown:'正在冷却，结束后可再次开启。'};
  const phases={armed:'正在守护',checking:'正在检测',switching:'切换中',verifying:'切换后复核',paused:'已暂停',switched:'已切换',error:'需要检查',cooldown:'冷却中'};
  reasons.protected='应用保护已开启。只显示推荐，不更换出口。';
  const protectedRoute=x=>x?.smartReason==='protected'||x?.reason==='protected'||x?.recoveryReason==='protected';
  // Consent lives in the native session. Keep only an unsubmitted choice here.
  let sessionGuard=false,guardTimer=0,observedGuard=null,observedAt=0;
  function observeGuard(x){
    if(observedGuard!==x){observedGuard=x;observedAt=performance.now()}
  }
  function coolingLabel(node,ms,prefix='冷却'){
    if(!Number.isFinite(ms)||ms<=0)return;
    const until=observedAt+Math.min(120000,ms);
    const tick=()=>{
      const sec=Math.max(0,Math.ceil((until-performance.now())/1000));
      node.textContent=sec?prefix+' '+Math.floor(sec/60)+':'+String(sec%60).padStart(2,'0'):'等待状态更新';
      if(sec)guardTimer=setTimeout(tick,1000);
    };
    tick();
  }
  let shown=false,mode=ranker.preferences().mode,tab='rank',restore=null,sig='',stamp='',draft=[],proposal='',query='',timer=0,pending=null,limit=5,more=false;
  const available=()=>{const s=client.state;return !!(shown&&s&&!s.parallel&&!s.runtimeMissing&&!s.libraryClosed&&!s.readOnly&&!s.testing&&!s.fault&&!client.private&&!s.private&&s.profiles?.length)};
  const identity=s=>JSON.stringify([s.epoch,s.running,s.mode,s.lease,s.applied?.dns,s.tun?.active,s.profileId,s.selected,s.defaultTarget,s.route,s.defaultPath,s.changedProfile,s.networkRecovery?.generation,s.profiles.map(p=>[p.id,p.revision,p.updated])]);
  const trend=window.PrismTrend({body,foot,el,button,glyph,model,read,nice,lineCheck,compare,
    activity:()=>{dismiss(false);action('activity',{dataset:{kind:'1'}})},
    showHealth:()=>{dismiss(false);action('health')}});
  for(const [key,label] of [['rank','线路推荐'],['optimize','智能优选'],['trend','线路趋势'],['guard','自动切换']]){
    const b=button('tab',label,()=>{if(tab!==key){tab=key;sessionGuard=false;draw(true);body.scrollTop=0}});
    b.dataset.tab=key;tabs.append(b);
  }
  box.append(head,tabs,body,foot);root.append(box);
  function dismiss(back=true){
    clearInterval(timer);timer=0;clearTimeout(guardTimer);sessionGuard=false;trend.reset();
    if(box.open)box.close();
    body.replaceChildren();foot.replaceChildren();draft=[];proposal=query=stamp=sig='';more=false;limit=5;
    if(back&&restore?.isConnected)restore.focus({preventScroll:true});
    restore=null;schedule('smart');
  }
  function open(initial='rank'){
    if(!available()){notify('请在主窗口打开配置，并退出隐私模式。','warn');return}
    if(document.querySelector('dialog[open]'))return;
    restore=document.activeElement;tab=initial==='trend'?'trend':'rank';stamp=identity(client.state);
    draw(true);box.showModal();tabs.querySelector('[aria-pressed=true]').focus({preventScroll:true});
    timer=setInterval(()=>draw(),3000);schedule('smart');
  }
  const titleFor=r=>nice(r.name)||r.name;
  const metric=(val,suffix='')=>Number.isFinite(val)?Number(val.toFixed(1))+suffix:'—';
  function hero(heading,primary,detail,value,symbol){
    const card=el('section','hero'),ring=el('div','ring'),copy=el('div','copy');
    if(Number.isFinite(value)){
      ring.style.setProperty('--pct',Math.round(value)+'%');
      ring.append(el('strong','grade',String(Math.round(value))),el('small','pts','综合分'));
    }else{ring.classList.add('sm-blank');ring.append(glyph(symbol,32))}
    const h=el('h3','name',primary);h.title=primary;
    copy.append(el('span','kicker',heading),h,el('p','detail',detail));card.append(ring,copy);body.append(card);
    return copy;
  }
  function choose(item){
    const now=ranker.rank(mode),r=now.rows.find(v=>v.row.key===item.row.key);
    if(stamp!==identity(client.state)||!r?.eligible||r.at!==item.at||r.score!==item.score||model().busy||!r.row.available||protectedRoute(client.state.standby)){
      notify('检测结果或线路已变化，请重新核对。','warn');draw(true);return;
    }
    dismiss(false);action('pick',{dataset:{key:r.row.key}});
  }
  function compare(){
    const scoped=tab!=='trend';
    dismiss();lineCheck.open(true,scoped);
  }
  function reasonFor(best,rows){
    const active=rows.find(v=>v.row.active&&v.eligible);
    if(active&&best!==active){
      const delta=active.delay-best.delay,jitter=active.jitter-best.jitter;
      const gain=Number((best.success-active.success).toFixed(1));
      const gains=[gain>0?'成功率高 '+gain+' 个百分点':'',delta>0?'中位延迟低 '+delta+' ms':'',jitter>0?'波动小 '+jitter+' ms':''].filter(Boolean);
      if(gains.length)return '与当前线路相比，'+gains.slice(0,2).join('，')+'。';
    }
    return best.ok+' 次检测通过 · '+hints[mode];
  }
  function changePreference(change){
    if(!available()||!box.open)return;
    if(!ranker.setPreferences(change))notify('本次偏好仅在当前窗口有效。','warn');
    mode=ranker.preferences().mode;
    draft=[];proposal=query='';limit=5;
    draw(true);body.scrollTop=0;
    body.querySelector(change.mode?'.sm-mode[aria-pressed=true]':'.sm-scope')?.focus({preventScroll:true});
    schedule('smart');
  }
  function renderPreferences({scope}){
    const bar=el('div','preferences');
    const choices=el('div','choices');choices.setAttribute('role','group');choices.setAttribute('aria-label','评分偏好');
    for(const [k,n] of Object.entries(modes)){
      const b=button('mode',n,()=>{if(mode!==k)changePreference({mode:k})});
      b.setAttribute('aria-pressed',String(k===mode));b.title=hints[k];choices.append(b);
    }
    const label=el('label','range','选线范围'),pick=el('select','scope'),group=el('optgroup','areas');
    group.label='固定地区';pick.setAttribute('aria-label','选线范围');
    for(const entry of ranker.options()){
      const option=el('option','region',entry.label+' · '+entry.count);
      option.value=entry.value;option.selected=entry.value===scope;
      (['all','favorites'].includes(entry.value)?pick:group).append(option);
    }
    if(group.childElementCount)pick.append(group);
    pick.value=scope;
    pick.onchange=()=>{if(pick.isConnected&&pick.value!==scope)changePreference({scope:pick.value})};
    label.append(pick);bar.append(choices,label);body.append(bar);
    const hint=scope==='favorites'?'只推荐用星标固定的线路。':
      scope!=='all'?'仅按线路标注的地区推荐，不跨区。实际出口以连接后为准。':'';
    const active=client.state.standby?.enabled?'偏好不会更改已开启的守护。':'';
    if(hint||active)body.append(el('p','scopehint',hint+active));
  }
  function renderRank(data){
    const {best,rows,source,ready,scope,scopeCount}=data;
    renderPreferences(data);
    const measured=rows.filter(x=>x.samples>0);
    const empty=!scopeCount&&!data.paused;
    const needFavorite=empty&&scope==='favorites';
    if(best){
      const c=hero(best.row.active?'当前线路 · 推荐保留':'推荐线路 · '+best.row.source,titleFor(best.row),reasonFor(best,rows),best.score,'pulse');
      const stats=el('div','metrics');
      for(const [v,k] of [[metric(best.success,'%'),'成功率'],[metric(best.delay,' ms'),'中位延迟'],[metric(best.jitter,' ms'),'波动']]){
        const t=el('div','metric');t.append(el('b','val',v),el('small','lbl',k));stats.append(t);
      }
      c.append(stats);
    }else{
      const heading=data.paused?'暂时无法评分':needFavorite?'还没有可用收藏':empty?'暂无可选线路':measured.length?'暂无可靠推荐':'先做一次三轮对比';
      hero(hints[mode],heading,data.note||'选择几条线路，完成三轮检测后再看评分。当前连接保持不变。',null,needFavorite?'star':'pulse');
    }
    const meta=el('div','legend');meta.append(el('strong','source',source||'本机实测'),el('span','count',ready+' 条符合推荐条件'));body.append(meta);
    for(const item of measured.slice(0,limit)){
      const r=item.row,line=el('div','line'),copy=el('div','copy'),name=el('strong','label',titleFor(r)+(r.active?' · 当前':''));
      name.title=r.name+' · '+r.source;copy.append(name,el('span','sub',r.source+' · '+item.ok+'/'+item.samples+' 成功 · '+metric(item.delay,' ms')));
      if(!item.eligible)copy.append(el('small','reason',item.reason));
      const points=el('b','points',metric(item.score));line.title=item.reason||'';line.append(points,copy);
      if(item.eligible&&!r.active){const b=button('use',r.id===client.state.profileId&&model().running&&client.state.mode!=='direct'?'切换':'预选',()=>choose(item));b.disabled=model().busy||protectedRoute(client.state.standby);b.setAttribute('aria-label',b.textContent+' '+r.name+' · '+r.source);line.append(b)}
      body.append(line);
    }
    if(measured.length>limit)body.append(button('more','再看 '+Math.min(measured.length-limit,10)+' 条',()=>{limit+=10;draw(true)}));
    const disclosure=el('details','about'),summary=el('summary','method','评分依据 · '+hints[mode]);
    disclosure.open=more;disclosure.ontoggle=()=>{if(disclosure.isConnected)more=disclosure.open};
    disclosure.append(summary,el('p','detail','只比较本机测量。优先使用 5 分钟内同批优选结果，历史取当前配置最近 24 小时，最近一次需在 15 分钟内。分数参考成功率、典型延迟、波动和高延迟，不代表带宽、丢包率或游戏体验。'));
    body.append(disclosure);
    if(empty&&scope!=='all'){
      const edit=button('primary',needFavorite?'去收藏线路':'调整范围',()=>{
        if(needFavorite){dismiss(false);action('allRoutes');return}
        const select=body.querySelector('.sm-scope');select.focus();
        try{select.showPicker?.()}catch{}
      });
      foot.append(el('span','note','更改范围不会切换当前线路'),edit);
    }else{
      const go=button('primary',measured.length?'重新对比':'选择线路测速',compare);
      go.disabled=!lineCheck.available()||data.paused||!scopeCount;
      foot.append(el('span','note',best?'切换前会请你确认':'测速期间保持当前连接'),go);
    }
  }
  function candidates(s){
    const m=model(),revision=s.profiles?.find(x=>x.id===s.profileId)?.revision;
    if(!s.running||s.changedProfile||s.uncertain||!revision||m.loading||!['global','rule'].includes(s.mode))return [];
    return m.rows.filter(r=>r.id===s.profileId&&r.revision===revision&&!r.active&&r.name!==s.selected&&
      r.name!==m.current?.name&&r.available&&r.name&&r.name.length<=160);
  }
  const planKey=items=>JSON.stringify(items.map(x=>[x.row.key,x.row.revision,x.score,x.at,x.history?.at,x.history?.score,x.success,x.delay,x.jitter]));
  // Only merge an eligible, identity-scoped local baseline into the same
  // line's completed 3-round batch. History never revives failed probes.
  function prioritize(data,s){
    const pool=data.rows.filter(x=>x.eligible&&x.row.available);
    if(!pool.length)return {...data,rows:pool};
    const profile=s.profiles.find(p=>p.id===s.profileId);
    const local=pool.filter(x=>x.row.id===s.profileId&&x.row.revision===profile?.revision);
    if(!data.source?.startsWith('线路优选')||!s.running||s.qualityScoped!==true||!local.length||!profile||profile.error||read().snapshot?.Error)
      return {...data,rows:pool};
    const metrics=read().qualityRead?.(local.map(x=>x.row.name));
    if(!metrics)return {...data,rows:pool};
    const now=Date.now(),records=local.map(({row})=>{
      const metric=metrics.get(row.name),last=client.siteReading?.(row.name,'baseline');
      const pending=last?.site==='baseline'&&last.at<=now&&now-last.at<600000&&
        (!metric?.lastAt||last.at>=metric.lastAt&&last.delay!==(metric.latest||0));
      return {...metric,row,pending};
    });
    const history=window.PrismScore.evaluate(records,mode,now,'history');
    const past=new Map(history.rows.map(x=>[x.row.key,x]));
    const rows=[];
    for(const x of pool){
      const h=past.get(x.row.key);
      const last=h&&client.siteReading?.(x.row.name,'baseline');
      if(last?.site==='baseline'&&last.at>=x.at&&last.at<=now&&!last.delay)continue;
      if(h?.at>=x.at&&h.at<=now&&!h.eligible&&h.samples>=3)continue;
      rows.push(h?.eligible?{...x,base:x,history:h,score:Math.round((7*x.score+3*h.score)/10)}:x);
    }
    rows.sort((a,b)=>b.score-a.score||b.success-a.success||a.jitter-b.jitter||a.delay-b.delay);
    return {...data,rows};
  }
  function shortlist(data,s){
    const pool=data.rows,top=pool[0],current=pool.find(x=>x.row.active&&x.row.id===s.profileId&&x.row.name===s.selected);
    if(!top)return {list:[],key:'[]'};
    // Hysteresis applies only to a healthy, eligible line within the user's scope.
    const keep=current&&top.score-current.score<=4&&current.success>=top.success&&
      current.delay<=top.delay*1.25+5&&current.jitter<=top.jitter+20;
    const primary=keep?current:top;
    const others=pool.filter(x=>x.row.id===primary.row.id&&x.row.revision===primary.row.revision&&
      x.row.name!==primary.row.name&&x.row.name?.length<=160).map(x=>({...x,row:{...x.row,active:false}}));
    const backups=window.PrismScore.plan({...data,rows:others},others.map(x=>x.row));
    const list=[primary,...backups];
    return {list,key:planKey(list),close:primary!==top};
  }
  function renderOptimized(data,s,selection){
    renderPreferences(data);
    const [primary,...reserve]=selection.list,x=s.standby;
    const held=protectedRoute(x)?reasons.protected:x?.enabled?'已开启守护，保留本次授权。':
      x?.smartReason==='cooldown'||x?.cooling?'切换冷却中，保留当前出口。':'';
    if(!primary){
      hero('智能优选',data.paused?'等待线路就绪':'暂无可靠推荐',data.best?'检测后出现新的失败记录，请重新对比。':
        data.note||'没有足够的近期数据，请先完成三轮检测。',null,'pulse');
    }else{
      const main=primary.row,active=main.active&&s.selected===main.name&&main.id===s.profileId;
      const card=hero(active?'保留当前主线':'建议主线 · '+main.source,titleFor(main),
        selection.close?'评分相差不超过 4 分，当前线路表现接近。':
        primary.ok+'/'+primary.samples+' 次成功 · 中位 '+primary.delay+' ms · 波动 '+primary.jitter+' ms',primary.score,'pulse');
      if(primary.history)card.append(el('p','evidence','24 小时基准 · '+primary.history.ok+'/'+primary.history.samples+' 次成功 · 波动 '+primary.history.jitter+' ms'));
      const compact=el('section','reserves');
      compact.append(el('strong','source','同订阅备线'));
      for(const [i,line] of reserve.entries()){
        const row=el('div','line'),copy=el('div','copy'),name=el('strong','label',titleFor(line.row));
        name.title=line.row.name;
        copy.append(name,el('span','sub',line.success+'% 成功 · '+line.delay+' ms · 波动 '+line.jitter+' ms'));
        row.append(el('b','order',String(i+1)),copy,el('b','points',line.score+' 分'));compact.append(row);
      }
      if(!reserve.length)compact.append(el('p','detail','暂无同订阅达标备线，可再选几条进行对比。'));
      body.append(compact);
      const mixed=selection.list.some(t=>t.history);
      body.append(el('p','scopehint',mixed?'可核验历史的线路按本批 70% 和 24 小时基准 30% 评分，其余只看本批。':
        data.source?.startsWith('线路优选')?'仅按本批实测排序，暂无可合并的近期基准。':'按本机近 24 小时基准排序，最近样本在 15 分钟内。'));
      const canArm=active&&reserve.length&&x?.smartReason==='ready';
      if(!held&&(canArm||!active)){
        const apply=button('apply',active?'核对备线':s.running&&s.mode!=='direct'&&main.id===s.profileId?'核对主线':'核对预选',()=>{
          const live=client.state,latest=prioritize(ranker.rank(mode),live);
          if(document.hidden||model().busy||live!==model().s||identity(live)!==stamp||selection.key!==shortlist(latest,live).key||
            protectedRoute(live.standby)||live.standby?.enabled||live.standby?.cooling||live.standby?.smartReason==='cooldown'){
            draw(true);notify('网络或实测已变化，请重新核对。','warn');return;
          }
          if(!active){choose(primary.base||primary);return}
          const next=window.PrismScore.plan(latest,candidates(live));
          if(live.standby?.smartReason!=='ready'||!next.length||planKey(next)!==planKey(reserve)){draw(true);return}
          proposal=planKey(next);draft=next.map(t=>t.row.key);query='';sessionGuard=false;
          tab='guard';draw(true);body.scrollTop=0;tabs.querySelector('[aria-pressed=true]').focus();
        });
        apply.disabled=model().busy;foot.append(apply);
      }
    }
    if(held)body.append(el('p','status',held));
    const recheck=button('primary',primary?'重新对比':'三轮对比',compare);
    recheck.disabled=!lineCheck.available()||data.paused||!data.scopeCount;
    foot.prepend(recheck);
    if(foot.childElementCount===1)foot.prepend(el('span','note','不会自动切换线路'));
  }
  function send(which){
    const s=client.state,x=s.standby;
    if(pending||stamp!==identity(s)||!x||document.hidden||s!==model().s)return;
    const msg={type:'standby',action:which,epoch:s.epoch};
    if(which==='arm'){
      const rows=candidates(s),ordered=draft.map(k=>rows.find(r=>r.key===k));
      if(x.smartReason!=='ready'||protectedRoute(x)||x.enabled||model().busy||!ordered.length||ordered.length>2||
        ordered.some(r=>!r)||new Set(draft).size!==draft.length||['waiting','checking'].includes(s.networkRecovery?.phase))return;
      if(proposal&&proposal!==planKey(window.PrismScore.plan(prioritize(ranker.rank(mode),s),rows))){
        draft=[];proposal='';draw(true);notify('评分已变化，请重新核对调度顺序。','warn');return;
      }
      const [r,b]=ordered;
      Object.assign(msg,{smart:sessionGuard?'session':true,firstProfile:r.id,firstNode:r.name,firstRevision:r.revision,
        secondProfile:b?.id||'',secondNode:b?.name||'',secondRevision:b?.revision||0});
    }else if(!x.enabled||!x.smart||which!=='stop')return;
    pending={s,until:Date.now()+35000};draw(true);post(msg);
  }
  const reviews={healthy:'双站可达，已保留主线',partial:'部分可达，已保留主线',recovered:'短时波动，主线已恢复',
    uncertain:'故障记录有变化，已保留主线',network:'已换网，旧检测结果已清除'};
  function reviewCard(review){
    const card=el('section','review'),result=el('div','result'),counts=el('span','rounds');
    card.dataset.kind=review.kind;result.setAttribute('role','status');
    result.append(el('strong','verdict',reviews[review.kind]));
    for(const [title,hits] of [['首轮',review.first],['复测',review.second]]){
      if(review.kind!=='network'&&Number.isInteger(hits)&&hits>=0&&hits<=2){
        const round=el('span','round',title+' '+hits+'/2');
        round.title=title+'通过 '+hits+' 项 HTTPS 检测，共 2 项';counts.append(round);
      }
    }
    if(counts.childElementCount)result.append(counts);
    card.append(result,el('p','explain','观察期间不切换。结束后，只有新出现的连续失败才会触发复核。'));
    return card;
  }
  function renderGuard(s,x,data,plan){
    const on=x?.enabled,light=on&&x.smart,waiting=['waiting','checking'].includes(s.networkRecovery?.phase),
      ready=!on&&x?.smartReason==='ready'&&!protectedRoute(x)&&!waiting,rows=candidates(s);
    const canPlan=!on&&rows.length>0;
    const note=protectedRoute(x)?reasons.protected:waiting?'换网检查中，等待网络稳定。':reasons[x?.smartReason]||'当前运行环境暂不支持智能守护。';
    const names=['当前主线','第一备线','第二备线'];
    const block=el('section','flow'),headline=el('div','headline'),path=el('div','path');
    const review=light&&!waiting&&x.phase==='armed'&&Object.hasOwn(reviews,x.smartReview?.kind)?x.smartReview:null;
    const recovery=on&&!light&&x.recovery===true;
    const status=light?(waiting?'等待网络':review?'观察中':phases[x.phase]||'正在守护'):recovery?phases[x.phase]||'已开启':on?'备用线路已开启':ready&&canPlan?'待确认':'仅预览';
    const phase=el('span','phase',status);
    if(review)coolingLabel(phase,review.remainingMs,'观察');
    else if(light&&!waiting&&x.retryMs>0)coolingLabel(phase,x.retryMs,'暂缓');
    else if(!waiting&&((light&&x.phase==='cooldown')||(!on&&x?.smartReason==='cooldown')))coolingLabel(phase,light?x.remainingMs:x.smartRemainingMs);
    headline.append(glyph('branches',19),el('strong','headname',recovery?'断线时自动恢复':light&&!x.continuous?'智能守护 · 单次':'智能守护'),phase);
    block.dataset.state=light?'on':ready&&canPlan?'ready':'hold';
    if(recovery)names[0]='默认线路';
    block.append(headline,path,review?reviewCard(review):el('p','explain',recovery?'只接替出故障的一组新连接。打开「备用线路」可查看三站检查结果及实际使用的备用线路。':
      on&&!light?'请到「备用线路」中查看已授权的任务。':
      light&&waiting?'网络变化中，暂停检查。网络稳定后只看新的故障记录。':
      light?'只使用已确认的线路。更改推荐偏好不会改变本次授权。':
      '主线连续失败，星轨会核对两个站点。只切换到双站都通过的备线。'+
      (s.mode==='rule'?'只调整默认出口，其他分流保持不变。':'')+(s.applied?.dns==='system'?'沿用系统 DNS。':'')));
    if(light&&x.continuous){
      const track=el('div','runtime'),count=el('span','progress');
      track.append(el('strong','term','本次持续守护'));
      const done=Math.min(3,Math.max(0,Number(x.transfers)||0));
      for(let i=0;i<3;i++){const step=el('i','step');step.dataset.done=String(i<done);count.append(step)}
      count.setAttribute('aria-hidden','true');
      track.append(count,el('span','limit','已切换 '+done+' / 3 次'));
      block.append(track);
    }
    body.append(block);
    if(!ready&&!on)body.append(el('p','status',note));
    if(ready&&!canPlan)body.append(el('p','status',model().loading?'正在读取可用线路…':'当前订阅没有其他可用备线。'));
    if(x?.detail&&!review&&!(waiting&&light)){const detail=el('p','status',x.detail);detail.setAttribute('role','status');body.append(detail)}
    if(!on&&x?.recoveryReason==='ready'&&!pending&&!waiting&&!protectedRoute(x)&&!model().busy){
      const more=button('measure','设置断线自动恢复，可选其他订阅',()=>{
        if(stamp!==identity(client.state)||client.state.standby?.enabled||client.state.standby?.recoveryReason!=='ready'||model().busy)return;
        dismiss(false);action('standby');
      });
      more.append(glyph('chevron',14));more.setAttribute('aria-haspopup','dialog');body.append(more);
    }
    if(light&&!waiting&&!pending&&!model().busy&&root.querySelector('.pm-health-entry:not([hidden])')&&
      (['partial','uncertain'].includes(review?.kind)||x.phase==='error')){
      const help=button('diagnose','查看网络健康',()=>{
        if(!client.state?.standby?.smart||stamp!==identity(client.state)||model().busy||
          !root.querySelector('.pm-health-entry:not([hidden])'))return;
        dismiss(false);action('health',{evidence:'https'});
      });
      help.setAttribute('aria-haspopup','dialog');help.append(glyph('chevron',14));foot.append(help);
    }
    const score=new Map(data.rows.filter(i=>i.eligible).map(i=>[i.row.key,i]));
    function renderPath(){
      path.replaceChildren();
      const active=light?{name:s.selected}:model().current;
      const selected=on?(x.choices||[]).filter(c=>!light||c.node!==s.selected).map(c=>({name:c.node})):draft.map(k=>rows.find(r=>r.key===k));
      const tiles=[active||{name:s.selected},selected[0],selected[1]].filter(r=>!light||r);
      path.dataset.count=String(tiles.length);
      tiles.forEach((r,i)=>{
        const tile=el('div','tile'),id=el('span','position',names[i]);
        const name=r?.name,main=el('strong','node',name?(nice(name)||name):on&&i?'—':i===2?'可选':i?'未选择':'未指定');
        if(name)main.title=name;
        const value=score.get(r?.key);
        const detail=value?value.score+' 分 · '+value.delay+' ms':i===0?(s.mode==='rule'?'规则模式':s.mode==='direct'?'直连模式':'全局模式'):name?(on?'已授权':'手动选择'):on?'未使用':i===2?'第一条未通过时':'优先验证';
        tile.dataset.kind=i===0?'main':name?'reserve':'empty';
        tile.append(id,main,el('small','stat',detail));path.append(tile);
      });
    }
    renderPath();
    if(canPlan){
      const input=el('input','search'),list=el('div','list'),bar=el('div','tools'),hint=el('p','hint');
      if(ready){
        const term=el('div','tenure'),controls=el('div','duration');
        controls.setAttribute('role','group');controls.setAttribute('aria-label','守护方式');
        for(const [key,label] of [['once','仅切换一次'],['session','持续守护']]){
          const pickTerm=button('period',label,()=>{
            sessionGuard=key==='session';draw(true);
            body.querySelector('.sm-period[aria-pressed="true"]')?.focus({preventScroll:true});
          });
          pickTerm.dataset.period=key;pickTerm.disabled=!!pending;
          pickTerm.setAttribute('aria-pressed',String((key==='session')===sessionGuard));controls.append(pickTerm);
        }
        term.append(controls,el('p','explain',sessionGuard?'最多切换 3 次，稳定后冷却 2 分钟。首条备线和主线都失效时，可继续验证第二条。':'首次切换并复核后结束。手动换线或退出星轨即撤销授权。'));
        body.append(term);
      }
      const pick=button('primary',sessionGuard?'核对持续守护':'核对并开启',()=>send('arm'));
      pick.setAttribute('aria-haspopup','dialog');
      const compareLines=button('measure','三轮对比',compare);
      compareLines.disabled=!lineCheck.available()||model().busy;
      const suggest=button('suggest','按实测排序',()=>{
        if(!plan.length||stamp!==identity(client.state))return;
        const latest=window.PrismScore.plan(prioritize(ranker.rank(mode),client.state),candidates(client.state));
        if(planKey(plan)!==planKey(latest)){draw(true);return}
        proposal=planKey(plan);draft=plan.map(x=>x.row.key);query=input.value='';paint();
      });
      const flip=button('swap','交换顺序',()=>{draft.reverse();proposal='';paint()});
      suggest.disabled=!plan.length||model().busy||!!pending;bar.append(suggest,flip,compareLines);
      hint.setAttribute('role','status');
      input.type='search';input.placeholder='搜索同一订阅的备线';input.setAttribute('aria-label','搜索备用线路');input.value=query;input.maxLength=100;
      const expired=!!proposal&&proposal!==planKey(plan);
      if(expired||draft.some(k=>!rows.some(r=>r.key===k))){draft=[];proposal=''}
      const paint=()=>{
        const y=body.scrollTop;list.replaceChildren();renderPath();
        const matches=rows.filter(r=>r.name.toLowerCase().includes(query.toLowerCase())).sort((a,b)=>
          Number(b.name.toLowerCase()===query.toLowerCase())-Number(a.name.toLowerCase()===query.toLowerCase())||
          (draft.includes(a.key)?draft.indexOf(a.key):2)-(draft.includes(b.key)?draft.indexOf(b.key):2)||(score.get(b.key)?.score??-1)-(score.get(a.key)?.score??-1));
        for(const r of matches.slice(0,40)){
          const pos=draft.indexOf(r.key),b=button('option','',()=>{
            if(pos<0&&draft.length>=2)return;
            proposal='';if(pos>=0)draft.splice(pos,1);else draft.push(r.key);
            paint();
            const choice=[...list.children].find(o=>o.dataset.line===r.key);
            if(choice){choice.focus({preventScroll:true});choice.scrollIntoView({block:'nearest'})}
          });
          b.dataset.line=r.key;b.setAttribute('aria-pressed',String(pos>=0));b.title=r.name;
          b.disabled=!!pending||pos<0&&draft.length>=2;
          b.append(el('span','num',pos<0?'+':String(pos+1)),el('span','label',r.name));
          if(score.has(r.key))b.append(el('small','score',score.get(r.key).score+' 分'));
          list.append(b);
        }
        if(!matches.length)list.append(el('p','detail','未找到可用的备用线路。'));
        if(matches.length>40)list.append(el('p','detail','显示前 40 条，输入名称可缩小范围。'));
        body.scrollTop=y;
        const scope=data.scope&&data.scope!=='all'?'建议和对比仅限「'+data.scopeLabel+'」，可手选同订阅其他备线。':'';
        const source=plan.some(t=>t.history)?data.source+' + 24 小时基准':data.source;
        hint.textContent=scope+(proposal?modes[mode]+'偏好 · '+source+'。第二备线分差在 4 分内时，优先选择与第一备线不同地区的线路。':
          draft.length===2?'已选两条。点击已选线路可移除，也可以交换顺序。':
          draft.length?'可以再选一条，也可以只保留一条。':expired?'实测数据已更新，请重新选择。':
          plan.length?'按实测生成建议，或依次点选一至两条备线。':'暂无足够的同订阅实测数据，可手动选择一至两条备线。');
        flip.disabled=draft.length!==2||!!pending;
        pick.disabled=!ready||!!pending||model().busy||!draft.length;
      };
      input.oninput=()=>{query=input.value;paint()};paint();body.append(bar,hint,input,list);
      if(ready)foot.append(el('span','note',sessionGuard?'仅本次会话 · 最多切换 3 次':'仅此一次 · 需要本机确认'),pick);
    }
    if(light){
      const b=button('secondary','停止守护',()=>send('stop'));b.disabled=!!pending;
      if(!foot.childElementCount)foot.append(el('span','note',x.phase==='verifying'?'停止复核将保留新线路':'停止后不再自动切换'));
      foot.append(b);
    }else if(!ready||!canPlan){
      const key=on?'standby':x?.smartReason==='proxy'?'center':x?.smartReason==='dns'?'editNetwork':waiting?'health':ready?'routes':'settings';
      const label={standby:'查看备用线路',center:'接管与诊断',editNetwork:'网络设置',health:'网络健康',settings:'打开设置',routes:'查看线路'};
      foot.append(el('span','note',canPlan?'预览不会启用守护，关闭后清空':'不会自动修改系统代理或 DNS'),button('secondary',label[key],()=>{dismiss(false);action(key)}));
    }
    if(pending)foot.querySelector('.sm-note').textContent='等待本机确认…';
  }
  function draw(force=false){
    if(!available()){if(box.open)dismiss(false);return}
    const s=client.state,x=s.standby,now=identity(s);
    observeGuard(x);
    if(now!==stamp||x?.enabled||protectedRoute(x)){draft=[];proposal=query='';stamp=now;sessionGuard=false}
    if(pending&&(pending.s!==s||Date.now()>pending.until)){pending=null;sessionGuard=false}
    if(x?.smartReason!=='ready'||['waiting','checking'].includes(s.networkRecovery?.phase))sessionGuard=false;
    box.dataset.page=tab;
    if(tab==='trend'){
      for(const b of tabs.children)b.setAttribute('aria-pressed',String(b.dataset.tab===tab));
      clearTimeout(guardTimer);sig='';trend.draw(s,now,force);return;
    }
    trend.reset();
    const rank=ranker.rank(mode),data=tab==='rank'?rank:prioritize(rank,s),plan=tab==='guard'?window.PrismScore.plan(data,candidates(s)):[];
    const optimized=tab==='optimize'?shortlist(data,s):null;
    const next=JSON.stringify([stamp,tab,mode,data.scope,data.scopeCount,model().busy,model().loading,!!pending,protectedRoute(x),
      optimized?[optimized.key,optimized.close,data.source,data.note,x?.smartReason,x?.enabled,x?.cooling]:
      tab==='rank'?[data.source,data.ready,data.note,data.best?.row.key,data.rows.filter(v=>v.samples>0).map(v=>[v.row.key,v.at,v.score,v.eligible,v.reason,v.row.active])]:
      [sessionGuard,x?.smartReason,x?.recoveryReason,x?.recovery,x?.enabled,x?.phase,x?.smart,x?.continuous,x?.transfers,x?.detail,x?.choices,x?.retryMs>0,
        x?.smartReview?.kind,x?.smartReview?.first,x?.smartReview?.second,x?.checkedAt,!!root.querySelector('.pm-health-entry:not([hidden])'),
        s.networkRecovery?.phase,model().rows.length,planKey(plan),data.source,data.rows.filter(v=>v.eligible).map(v=>[v.row.key,v.score,v.delay])]]);
    if(!force&&sig===next)return;
    const top=body.scrollTop,active=document.activeElement,wasSearch=active?.classList.contains('sm-search');
    clearTimeout(guardTimer);sig=next;body.replaceChildren();foot.replaceChildren();
    for(const b of tabs.children)b.setAttribute('aria-pressed',String(b.dataset.tab===tab));
    if(optimized)renderOptimized(data,s,optimized);else if(tab==='rank')renderRank(data);else renderGuard(s,x,data,plan);
    body.scrollTop=top;
    if(wasSearch)body.querySelector('.sm-search')?.focus({preventScroll:true});
  }
  function sync(enabled){
    observeGuard(client.state?.standby);
    shown=enabled;entry.toggleAttribute('hidden',!available());
    const armed=client.state?.standby?.smart&&client.state.standby.enabled?'1':'0';
    if(entry.dataset.armed!==armed)entry.dataset.armed=armed;
    if(box.open)draw();
  }
  box.addEventListener('cancel',e=>{e.preventDefault();dismiss()});
  box.addEventListener('close',()=>{if(timer&&!box.open)dismiss(false)});
  return {open,entry,sync};
};
