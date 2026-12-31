'use strict';
// Only a native, foreground confirmation can start a probe. Keep the draft,
// live readings and display keys in this dialog, never in persistent storage.
window.PrismLineCheck=({root,post,model,make,art,nice,icon,search,action,schedule,notify,ranker,connectMeasured})=>{
  const box=make('dialog','pm-compare'),element=(tag,cls,value)=>make(tag,'pc-'+cls,value);
  const glyph=(name,size)=>{const s=element('span','symbol');s.innerHTML=icon(name,size);s.setAttribute('aria-hidden','true');return s};
  const button=(cls,text,run)=>{
    const b=element('button',cls,text);b.type='button';b.onclick=e=>{e.stopPropagation();run()};return b;
  };
  const focus=b=>b?.focus({preventScroll:true});
  const head=element('header','head'),mark=element('span','mark'),h=element('h2','title','线路优选'),
    time=element('time','time'),close=button('close','',()=>dismiss());
  h.id=(root.id||'o5prism')+'-pc-title';h.tabIndex=-1;mark.append(glyph('pulse',22));close.setAttribute('aria-label','关闭线路优选');
  close.append(glyph('close',15));head.append(mark,h,time,close);
  box.setAttribute('aria-labelledby',h.id);
  const sub=element('p','sub'),draft=element('div','draft'),bar=element('div','bar'),find=element('label','find'),
    input=element('input','input'),targets=element('div','sites'),cycles=element('div','rounds'),tray=element('div','tray'),count=element('span','count'),
    picks=element('div','picks'),list=element('div','list'),score=element('div','score'),summary=element('div','summary'),
    board=element('div','board'),foot=element('footer','foot'),note=element('p','note');
  input.type='search';input.placeholder='搜索线路、地区或订阅';input.setAttribute('aria-label','搜索待检测线路');
  input.autocomplete='off';input.spellcheck=false;input.maxLength=96;
  find.append(glyph('search',17),input);
  targets.setAttribute('role','group');targets.setAttribute('aria-label','选择检测站点');
  const sites={both:'双站',google:'Google',cloudflare:'Cloudflare'};
  for(const [site,title] of Object.entries(sites)){
    const b=button('site',title,()=>configure(site,rounds));b.dataset.pcSite=site;
    if(site==='both')b.setAttribute('aria-label','Google 和 Cloudflare 双站检测');
    targets.append(b);
  }
  cycles.setAttribute('role','group');cycles.setAttribute('aria-label','选择检测轮数');
  for(const n of [1,3]){
    const b=button('round',n===1?'单轮快测':'三轮对比',()=>configure(site,n));b.dataset.rounds=String(n);
    b.title=n===1?'每站检测一次，快速判断能否连通':'每站检测三次，比较成功率、延迟中位数和波动';cycles.append(b);
  }
  const expand=button('expand','扩至 6 条',()=>{if(phase==='choose'){capacity=6;updateSelection();focus(input)}});
  expand.setAttribute('aria-label','将可选线路增加到六条');
  bar.append(find,targets,cycles);tray.append(count,picks,expand);draft.append(bar,tray,list);score.append(summary,board);
  count.setAttribute('aria-live','polite');summary.setAttribute('role','status');summary.setAttribute('aria-atomic','true');
  note.setAttribute('role','status');list.setAttribute('aria-label','待选线路');list.setAttribute('role','group');
  const edit=button('edit','重新选择',()=>choose()),again=button('again','',start),primary=button('primary','',proceed);
  const connect=button('connect','连接推荐线路',()=>{
    if(phase!=='done'||!valid()||!fresh(at)||!canConnect()){unavailable();return}
    const row=choice[picked],when=at;
    dismiss(false);connectMeasured(row,when);
  });
  connect.hidden=true;connect.title='保存所选线路并启动内核，使用系统代理前仍需确认';
  const retryLabel=make('span','','再测一次');
  again.append(glyph('repeat',15),retryLabel);foot.append(note,edit,again,primary,connect);
  box.append(head,sub,draft,score,foot);root.append(box);
  let supported=false,foreground=false,visible=false,restore=null,stamp='',site='both',phase='',choice=[],seq=0,pending=null,range=null,byPreference=false,
    timeout=0,expiry=0,results=[],winner=-1,picked=-1,at=0,displayed=[],limit=48,rounds=1,capacity=4,canExpand=false;
  const errors={busy:'请等当前操作结束，再试一次。',window:'请回到星轨主窗口再试。',
    network:'还没找到可用的网络出口，请检查连接。',changed:'网络或配置有变化，请重新检测。',
    unavailable:'线路无法加载，请重新选择或检查订阅。',timeout:'检测超时，可以减少线路后重试。',
    expired:'结果已过期，请重新检测。',invalid:'这次检测没有返回完整结果，请重试。'};
  const available=(m=model())=>{
    const s=m?.s;
    return !!(supported&&s&&s.testing===false&&!s.fault&&!s.readOnly&&!s.runtimeMissing&&!m.parallel&&!m.locked&&!m.empty);
  };
  const blocker=()=>{
    const m=model(),s=m?.s;
    if(!available())return '请在星轨的主窗口打开代理库。';
    if(s.tun?.active||['active','starting','stopping','recovering'].includes(s.tun?.phase))return 'TUN 正在使用中，暂时无法单独检测线路。';
    if(s.changedProfile)return '当前订阅已更新，请先应用更新或停止内核。';
    if(m.busy||s.uncertain||m.loading||['waiting','checking'].includes(s.networkRecovery?.phase))return '请等待线路和配置加载完成。';
    return '';
  };
  const clean=(s,n)=>typeof s==='string'&&s.length>0&&s.length<=n&&s===s.trim()&&!/[\x00-\x1f\x7f-\x9f\u061c\u200e\u200f\u2028-\u202e\u2066-\u2069]/u.test(s);
  const eligible=r=>r?.available&&(!range||ranker.includes(r))&&clean(r.name,160)&&clean(r.source,80)&&!['DIRECT','REJECT','REJECT-DROP','PASS','GLOBAL','COMPATIBLE'].includes(r.name)&&
    Number.isSafeInteger(r.revision)&&r.revision>0;
  function snapshot(){
    const {s,profiles}=model();
    return JSON.stringify([s.epoch,s.running,s.profileId,s.selected,s.mode,s.startedAt,s.tun?.active,s.networkRecovery?.generation,s.applied?.dns,s.applied?.ipv6,s.defaultTarget,s.defaultPath,s.route,
      profiles.map(p=>[p.id,p.revision,p.selected,p.updated,p.count])]);
  }
  function valid(){
    if(!visible||blocker()||stamp!==snapshot()||range&&range.scope!==ranker.preferences().scope)return false;
    const {rows}=model();
    return choice.every(c=>rows.some(r=>eligible(r)&&r.key===c.key&&r.name===c.name&&r.id===c.id&&r.revision===c.revision));
  }
  const keys=()=>site==='both'?['google','cloudflare']:[site];
  const label=r=>nice(r.name)||r.name;
  const details=r=>[r.source,r.transport||r.protocol].filter(Boolean).join(' · ');
  const full=r=>r.source+' · '+r.name+(r.transport?' · '+r.transport:'');
  const isSelected=r=>choice.some(c=>c.key===r.key);
  function identify(r){
    const wrap=element('span','identity'),pic=element('span','portrait'),copy=element('span','copy'),title=element('b','name');
    pic.append(art.badge(art.destination(r),36,model().dark));pic.setAttribute('aria-hidden','true');
    title.append(make('bdi','pm-ell',label(r)));
    if(r.active)title.append(element('em','live','当前'));
    else if(!model().running&&r.selected&&r.id===model().profile?.id)title.append(element('em','live','预选'));
    copy.append(title,make('bdi','pm-ell',details(r)));wrap.append(pic,copy);wrap.title=full(r);return wrap;
  }
  const attempts=()=>choice.length*keys().length*rounds;
  // Match LineCheck.Request.LimitSeconds, including the startup allowance.
  const seconds=()=>16+Math.ceil(choice.length/2)*rounds*(site==='both'?9:site==='google'?4:5);
  function configure(key,n){
    if(phase!=='choose')return;
    site=key;rounds=n;
    retryLabel.textContent=rounds===1?'再测一次':'再测三轮';
    for(const b of targets.children)b.setAttribute('aria-pressed',String(b.dataset.pcSite===site));
    for(const b of cycles.children)b.setAttribute('aria-pressed',String(+b.dataset.rounds===rounds));
    const target=site==='both'?'Google 和 Cloudflare':sites[site];
    sub.textContent=(range?range.scopeLabel+' · ':'')+(rounds===1?'通过所选线路访问 '+target+'，每站一次。当前连接保持不变。':
      '连续 3 轮访问 '+target+'，比较成功率、延迟中位数与波动。');
    estimate();
  }
  function estimate(){
    note.dataset.tone='';note.textContent=choice.length?
      '确认后最多 '+attempts()+' 次 HTTPS 请求 · 限时 '+seconds()+' 秒':'请选择至少一条线路。';
  }
  function updateSelection(move=-1){
    count.textContent='已选 '+choice.length+' / '+capacity;picks.replaceChildren();
    expand.hidden=capacity!==4||!canExpand;
    for(const r of choice){
      const remove=button('pill','',()=>toggle(r,true));
      const duplicate=choice.some(c=>c!==r&&label(c)===label(r));
      const title=duplicate?label(r)+' · '+(r.transport&&choice.every(c=>c===r||c.transport!==r.transport)?r.transport:r.source):label(r);
      remove.setAttribute('aria-label','移除 '+full(r));remove.title=full(r);
      remove.append(make('bdi','pm-ell',title),glyph('close',11));picks.append(remove);
    }
    for(const b of list.querySelectorAll('.pc-option')){
      const selected=isSelected(displayed[+b.dataset.n]);
      b.setAttribute('aria-pressed',String(selected));b.disabled=choice.length>=capacity&&!selected;
    }
    if(move>=0)focus(picks.children[Math.min(move,choice.length-1)]||input);
    estimate();
    primary.disabled=!choice.length;
  }
  function toggle(r,restoreChip=false){
    if(phase!=='choose')return;
    const n=choice.findIndex(c=>c.key===r.key);
    if(n>=0)choice.splice(n,1);
    else if(choice.length<capacity)choice.push(r);
    updateSelection(restoreChip?n:-1);
  }
  function addOptions(start){
    list.querySelector('.pc-more')?.remove();
    const end=Math.min(displayed.length,limit);
    for(let n=start;n<end;n++){
      const r=displayed[n],b=button('option','',()=>toggle(r)),indicator=element('span','tick');
      b.dataset.n=String(n);indicator.append(glyph('tick',13));b.append(identify(r),indicator);list.append(b);
    }
    if(end<displayed.length){
      list.append(button('more','显示更多线路',()=>{
        limit+=48;addOptions(end);const next=list.children[end];
        if(next&&!next.disabled)next.focus();else focus(input);
      }));
    }
    updateSelection();
  }
  function filter(){
    const matcher=search(input.value);
    displayed=model().rows.filter(r=>eligible(r)&&matcher.accepts(r));
    list.replaceChildren();limit=48;list.scrollTop=0;
    if(!displayed.length)list.append(element('p','empty',matcher.hint||(input.value?'没有匹配的线路，试试地区或订阅名。':
      range?'当前选线范围内没有可测线路，可到「线路推荐」调整范围。':'暂无可单独检测的线路，请先检查订阅。')));
    addOptions(0);
  }
  input.oninput=filter;
  input.onkeydown=e=>{
    if(e.isComposing||e.keyCode===229)return;
    if(e.key==='Escape'&&input.value){e.preventDefault();e.stopPropagation();input.value='';filter()}
    if(e.key==='ArrowDown'||e.key==='Enter'){
      e.preventDefault();const first=list.querySelector('.pc-option:enabled');
      if(e.key==='Enter'&&displayed.length===1&&!e.repeat)first?.click();else first?.focus();
    }
  };
  list.onkeydown=e=>{
    if(!['ArrowDown','ArrowUp','Home','End'].includes(e.key)||e.altKey||e.ctrlKey||e.metaKey)return;
    e.preventDefault();const all=[...list.querySelectorAll('button:enabled')],i=all.indexOf(e.target);
    if(e.key==='ArrowUp'&&i<=0){focus(input);return}
    all[e.key==='Home'?0:e.key==='End'?all.length-1:i+(e.key==='ArrowDown'?1:-1)]?.focus();
  };
  function stop(send){
    clearTimeout(timeout);clearTimeout(expiry);const old=pending;pending=null;
    if(send&&old)post({type:'lineCheck',action:'cancel',epoch:old.epoch,ticket:old.ticket});
  }
  function choose(warning=''){
    stop(false);phase='choose';connect.hidden=true;box.dataset.phase=phase;
    board.replaceChildren();summary.replaceChildren();time.textContent='';results=[];at=0;winner=picked=-1;
    score.hidden=edit.hidden=again.hidden=true;draft.hidden=primary.hidden=false;primary.textContent='开始检测';
    configure(site,rounds);filter();focus(input);
    if(warning){note.dataset.tone='wait';note.textContent=warning}
  }
  function unavailable(){
    dismiss(false);notify(blocker()||errors.changed,'warn');
  }
  function start(){
    if(pending||!choice.length||!['choose','done'].includes(phase))return;
    if(!valid()){unavailable();return}
    stop(false);seq=seq>=2147483647?1:seq+1;
    const msg={type:'lineCheck',action:'run',epoch:model().s.epoch,ticket:seq,sites:site,
      lines:choice.map(r=>({id:r.id,node:r.name,revision:r.revision}))};
    if(rounds!==1||choice.length>4)msg.rounds=rounds;
    pending={ticket:seq,epoch:msg.epoch};results=choice.map(()=>null);winner=picked=-1;at=0;phase='confirm';
    draft.hidden=again.hidden=edit.hidden=connect.hidden=true;score.hidden=primary.hidden=primary.disabled=false;
    primary.textContent='取消检测';time.textContent='';note.dataset.tone='';
    note.textContent='关闭面板会取消这次检测。';sub.textContent='请在星轨窗口确认所选线路和 '+rounds+' 轮检测。';
    draw();focus(h);timeout=setTimeout(expireRequest,125000);post(msg);
  }
  function expireRequest(){stop(true);choose(errors.timeout)}
  function proceed(){
    if(phase==='choose'){start();return}
    if(pending){stop(true);choose('已取消检测。');return}
    if(phase!=='done')return;
    if(!valid()){unavailable();return}
    if(!fresh(at)){choose(errors.expired);return}
    const row=choice[picked];
    if(!row||already(row)){dismiss();return}
    const key=row.key;dismiss(false);action('pick',{dataset:{key}});
  }
  function reading(v){
    if(!v||!Number.isInteger(v.delay)||v.delay<0||v.delay>65535||!Number.isInteger(v.status)||
       !(v.status===0||v.status>=100&&v.status<600)||typeof v.timeout!=='boolean')return false;
    if(v.delay>0)return v.phase==='ok'&&v.status===204&&!v.timeout;
    return v.phase==='status'?v.status>=100&&v.status!==204:v.status===0&&['worker','connect','proxyTls','auth','upgrade','handshake','tunnel','tls','send','response','failed'].includes(v.phase);
  }
  function fits(row,partial=false){
    if(!row||!Number.isInteger(row.slot)||row.slot<0||row.slot>=choice.length)return false;
    if(rounds===3){
      const a=row.google,b=row.cloudflare;
      if(![a,b].every(v=>Array.isArray(v)&&v.length<=rounds&&v.every(reading)))return false;
      if(site==='google'&&b.length||site==='cloudflare'&&a.length)return false;
      if(site==='both'&&(b.length>a.length||a.length-b.length>1))return false;
      return partial?a.length+b.length>0:keys().every(k=>row[k].length===rounds);
    }
    if(site==='google')return row.cloudflare==null&&reading(row.google);
    if(site==='cloudflare')return row.google==null&&reading(row.cloudflare);
    return reading(row.google)&&(reading(row.cloudflare)||partial&&row.cloudflare==null);
  }
  const samples=(row,k)=>rounds===3?(row?.[k]||[]):row?.[k]?[row[k]]:[];
  const received=row=>keys().reduce((n,k)=>n+samples(row,k).length,0);
  const extendsRow=(next,prev)=>!prev||keys().every(k=>samples(prev,k).every((v,i)=>{
    const w=samples(next,k)[i];
    return w&&v.delay===w.delay&&v.timeout===w.timeout&&v.status===w.status&&v.phase===w.phase;
  }));
  function station(row,k){
    const values=samples(row,k),ms=values.map(v=>v.delay).filter(n=>n>0).sort((a,b)=>a-b),ok=ms.length;
    const median=ok?(ms[(ok-1)>>1]+ms[ok>>1])/2:null;
    const spread=ok>1?ms[ok-1]-ms[0]:null;
    return {values,ok,median,spread,volatile:spread>80&&2*spread>median};
  }
  function grade(row){
    const cells=keys().map(k=>station(row,k)),ok=cells.reduce((n,c)=>n+c.ok,0);
    const passed=ok===rounds*cells.length,volatile=cells.some(c=>c.volatile);
    return {slot:row?.slot,cells,ok,passed,volatile,
      worst:Math.max(...cells.map(c=>c.median||0)),spread:Math.max(...cells.map(c=>c.spread||0)),
      sum:cells.reduce((n,c)=>n+(c.median||0),0)};
  }
  // Mirrors LineCheck.Best. A partial success or a wide range at either
  // station cannot become a recommendation, regardless of the fastest sample.
  const order=(a,b)=>b.ok-a.ok||Number(a.volatile)-Number(b.volatile)||a.worst-b.worst||a.spread-b.spread||a.sum-b.sum||a.slot-b.slot;
  function best(rows){
    return rows.map(grade).filter(g=>g.passed&&!g.volatile).sort(order)[0]?.slot??-1;
  }
  function cell(v,k){
    const td=element('span','value'),name=sites[k];td.dataset.pcSite=k;
    if(!v){td.append(element('span','dots','···'));td.setAttribute('aria-label',name+' 待检测');return td}
    if(v.delay>0){
      td.append(element('b','ms',String(v.delay)),element('small','unit','ms'));
      td.setAttribute('aria-label',name+' '+v.delay+' 毫秒');td.title=name+' · HTTPS 204';return td;
    }
    const why={worker:'组件启动',connect:'线路连接',proxyTls:'代理 TLS',auth:'代理认证',upgrade:'WS 升级',
      handshake:'代理握手',tunnel:'隧道建立',tls:'TLS 握手',send:'请求发送',response:'站点响应',status:'HTTP '+v.status,failed:'请求'};
    const message=v.phase==='status'?why.status:why[v.phase]+(v.timeout?'超时':'失败');
    td.dataset.tone='wait';td.textContent=message;td.setAttribute('aria-label',name+' '+message);
    td.title=name+' · '+message+({status:'，预期返回 204',tunnel:'，代理未能建立隧道，未收到站点响应',
      tls:'，到站点的加密握手未完成',proxyTls:'，到线路服务器的加密握手未完成',upgrade:'，未能升级为 WebSocket 连接',
      auth:'，请检查代理认证信息',handshake:'，代理未完成协议协商'}[v.phase]||'');return td;
  }
  function rate(g,done){
    const box=element('span','rate'),total=rounds*g.cells.length,n=g.cells.reduce((a,c)=>a+c.values.length,0);
    const state=!done?(n?'成功 '+g.ok+' 次':'待检测'):!g.ok?'未通过':!g.passed?'部分通过':g.volatile?'波动较大':'全部通过';
    const value=done?Math.round(100*g.ok/total)+'%':n+' / '+total;
    box.append(element('b','ms',value),element('small','hint',state));
    box.dataset.tone=!done?'':g.passed&&!g.volatile?'good':'wait';
    box.setAttribute('aria-label',done?'成功 '+g.ok+' 次，共 '+total+' 次，'+state:'已检测 '+n+' 次，共 '+total+' 次');
    return box;
  }
  function measure(c,k,done){
    const value=element('span','measure'),n=c.values.length;
    if(!done){
      const dots=element('span','beats');
      for(let i=0;i<rounds;i++){
        const dot=element('i','beat');dot.dataset.state=i>=n?'pending':c.values[i].delay>0?'pass':'fail';dots.append(dot);
      }
      value.append(dots,element('small','hint',n+' / '+rounds+' 次'));
      value.setAttribute('aria-label',sites[k]+' 已检测 '+n+' 次，成功 '+c.ok+' 次');return value;
    }
    const data=element('span','number');
    if(c.ok)data.append(element('b','ms',String(c.median)),element('small','unit','ms'));
    else data.textContent='未通过';
    const detail=c.ok!==rounds?c.ok+' / '+rounds+' 成功':'波动 '+c.spread+' ms';
    if(c.ok!==rounds||c.volatile)value.dataset.tone='wait';
    value.append(data,element('small','hint',detail));
    value.setAttribute('aria-label',sites[k]+(c.ok?' 成功请求中位数 '+c.median+' 毫秒，':' ')+detail);return value;
  }
  function record(line,g,r,i){
    const wrap=element('div','record'),detail=element('div','detail');
    detail.id=h.id+'-detail-'+i;detail.hidden=true;
    const show=button('reveal','',()=>{
      detail.hidden=!detail.hidden;show.setAttribute('aria-expanded',String(!detail.hidden));
      if(!detail.hidden){
        const view=board.getBoundingClientRect(),bounds=wrap.getBoundingClientRect();
        // Keep the focused disclosure reachable even in a very short window.
        board.scrollTop+=Math.max(0,Math.min(bounds.top-view.top-4,bounds.bottom-view.bottom+4));
      }
    });
    show.append(glyph('chevron',14));show.title='分站详情';show.setAttribute('aria-label',full(r)+' 的分站详情');
    show.setAttribute('aria-expanded','false');show.setAttribute('aria-controls',detail.id);
    const table=element('table','table'),titles=table.createTHead().insertRow();
    table.setAttribute('aria-label',full(r)+' 各轮 HTTPS 结果');
    for(const title of ['检测站点','第 1 轮','第 2 轮','第 3 轮','波动'])titles.append(make('th','',title));
    const body=table.createTBody();
    keys().forEach((key,n)=>{
      const tr=body.insertRow(),c=g.cells[n],name=make('th','',sites[key]);name.scope='row';tr.append(name);
      for(const v of c.values)tr.insertCell().append(cell(v,key));
      const range=tr.insertCell();range.textContent=c.spread===null?'—':c.spread+' ms';
      if(c.volatile)range.dataset.tone='wait';
      if(c.spread===null)range.title='至少成功两次才能计算波动';
    });
    detail.append(table,element('p','explain','延迟仅统计成功请求。波动是同站最大与最小延迟之差，超过 80 ms 且大于中位数的一半时不推荐。'));
    wrap.append(line,show,detail);return wrap;
  }
  function already(r){
    const m=model();return r.selected&&(m.running||m.profile?.id===r.id);
  }
  function canConnect(){
    const m=model(),s=m?.s,r=choice[picked];
    if(!connectMeasured||!fromHome||!r||!s||m.running||m.busy||m.locked||s.pending||s.parallel||s.private||
       m.profile?.id!==r.id||m.profile.autoCount||s.mode==='direct'||!['off','external'].includes(s.lease)||
       picked!==winner||rounds!==3||site!=='both'||!byPreference||s.tun?.trialBusy||navigator.onLine===false)return false;
    const best=ranker?.rank().best;
    return best?.eligible&&best.row.key===r.key&&best.at===at;
  }
  function pick(i){
    picked=i;connect.hidden=!canConnect();
    for(const el of board.querySelectorAll('button.pc-result'))el.setAttribute('aria-pressed',String(+el.dataset.n===picked));
    const r=choice[i],m=model(),cross=m.running&&r&&r.id!==m.s.profileId,direct=m.s.mode==='direct';
    if(!r){primary.textContent='完成';note.textContent='建议更换线路或稍后再试。';return}
    if(!connect.hidden){
      primary.textContent=already(r)?'完成':'仅预选';
      note.textContent='连接会保存推荐线路，开启系统代理前仍需确认。';return;
    }
    if(already(r)){
      primary.textContent='完成';
      note.textContent=cross?'该订阅已预选此线路，当前连接不变。':
        !m.running||direct?'已预选此线路。':
        m.s.mode==='rule'&&m.s.defaultTarget&&!r.active?'已设为默认代理，订阅策略仍按原选择分流。':'已选用此线路。';return;
    }
    primary.textContent=cross?'为订阅预选':!m.running||direct?'预选线路':'切换线路';
    note.textContent=cross?'只为另一份订阅保存选择，当前连接不变。':
      !m.running?'保存为启动线路，内核保持关闭。':direct?'保存选择，保持直连模式。':
      m.s.mode==='rule'&&m.s.applied?.useProvider?'只切换默认代理，订阅策略仍按原选择分流。':'确认切换后，新连接按当前模式分流。';
    if(rounds===3&&grade(results[i]).volatile)note.textContent='本线波动较大。'+note.textContent;
  }
  function draw(captured=false){
    const done=phase==='done',names=keys(),waiting=phase==='confirm',multi=rounds===3;
    const top=phase==='running'?board.scrollTop:0;
    box.dataset.phase=phase;board.replaceChildren();summary.replaceChildren();
    const total=attempts(),num=results.reduce((n,r)=>n+received(r),0);
    const grades=results.map((r,i)=>({...grade(r),slot:i}));
    let recommended=null;
    if(done){
      // The native winner is independently validated in receive(). Only
      // preference-driven comparisons use the matching batch's graded order.
      if(byPreference&&multi&&captured){
        const ranked=ranker.rank();
        if(ranked.rows.length===choice.length&&ranked.rows.every(x=>x.at===at&&isSelected(x.row))){
          recommended=ranked;
          winner=choice.findIndex(r=>r.key===ranked.best?.row.key);
        }
      }
      const n=grades.filter(g=>g.passed).length,single=choice.length===1;
      const name=winner>=0?label(choice[winner]):'';
      const badge=element('span','status');badge.append(glyph(winner>=0?'tick':'info',18));
      summary.dataset.tone=winner>=0?'good':'wait';
      const title=element('strong','summary-title',winner<0?(n?'波动较大，建议再测':single?'未全部通过':'暂无推荐线路'):
        single?'线路检测通过':(recommended?recommended.modeLabel:'本次')+'推荐 · '+name);
      if(winner>=0)title.title=full(choice[winner]);
      summary.append(badge,title,element('span','pass',n+' / '+choice.length+' 条通过'));
      if(ranker&&multi)summary.append(button('ranking','看评分',()=>{dismiss(false);action('smart')}));
      const copy=recommended&&!single?'按「'+recommended.modeLabel+'」偏好综合比较延迟、成功率和波动。仅推荐三轮全部通过且波动较小的线路。':
        multi?(single?'本次仅测 3 轮。延迟取成功请求的中位数，展开可查看每轮结果。':
        '本次仅测 3 轮。全部通过且波动小的线路，按'+(names.length===2?'较慢一站的':'')+'延迟中位数从低到高推荐。'):
        winner<0?'单轮快测未全部通过，请查看各站点的失败原因。':single?'每个站点仅检测一次，三轮对比可查看延迟波动。':
        names.length===2?'单轮快测只推荐两站都通过的线路，优先看哪条线路的最高延迟更低。':'每条线路仅检测一次，优先推荐延迟更低的线路。';
      sub.textContent=copy;time.textContent=new Date(at).toLocaleTimeString('zh-CN',{hour12:false,hour:'2-digit',minute:'2-digit',second:'2-digit'});
    }else{
      summary.dataset.tone='running';const progress=element('progress','progress');progress.max=total;
      progress.value=num;progress.setAttribute('aria-label','检测进度');
      const round=Math.min(rounds,1+Math.floor(num/(choice.length*names.length)));
      summary.append(element('strong','summary-title',waiting?'等待确认':multi?'第 '+round+' / '+rounds+' 轮':'检测中'),progress,element('span','pass',num+' / '+total));
    }
    const titles=element('div','columns');titles.append(make('span','','线路与订阅'));
    if(multi)titles.append(make('span','',done?'成功率':'进度'));
    for(const k of names)titles.append(make('span','',sites[k]));
    board.dataset.sites=site;board.dataset.rounds=String(rounds);board.append(titles);
    if(recommended){
      const positions=new Map(recommended.rows.map((x,i)=>[x.row.key,i]));
      grades.sort((a,b)=>positions.get(choice[a.slot].key)-positions.get(choice[b.slot].key));
    }else if(done&&multi)grades.sort(order);
    for(const g of grades){
      const i=g.slot,r=choice[i],row=results[i],selectable=done&&g.passed;
      const line=selectable?button('result','',()=>pick(i)):element('div','result');
      const mark=element('span','indicator');
      if(selectable)mark.append(glyph('tick',13));
      else if(done)mark.append(glyph('info',16));
      line.dataset.n=String(i);line.dataset.winner=String(done&&i===winner);
      line.append(mark,identify(r));
      if(multi)line.append(rate(g,done));
      names.forEach((k,n)=>line.append(multi?measure(g.cells[n],k,done):cell(row?.[k],k)));
      board.append(multi&&done?record(line,g,r,i):line);
    }
    board.scrollTop=top;
    if(done){again.hidden=edit.hidden=false;pick(winner)}
  }
  const fresh=n=>Number.isSafeInteger(n)&&n>0&&Date.now()-n<300000&&n-Date.now()<=5000;
  function receive(m){
    if(m?.type==='windowState'){
      if(Object.hasOwn(m,'lineCheck'))supported=m.lineCheck===true;
      foreground=!m.hidden&&!m.compact&&!m.fullscreen;
      if(box.open&&(!foreground||!supported))dismiss(false);
      return false;
    }
    if(m?.type!=='lineCheckResult')return false;
    if(!box.open||!pending||pending.epoch!==m.epoch||pending.ticket!==m.ticket)return true;
    if(!valid()){unavailable();return true}
    if(m.phase==='cancel'||m.phase==='error'){
      choose(m.phase==='cancel'?'已取消检测。':Object.hasOwn(errors,m.reason)?errors[m.reason]:errors.unavailable);
    }else if(m.phase==='start'&&phase==='confirm'){
      phase='running';clearTimeout(timeout);timeout=setTimeout(expireRequest,seconds()*1000);
      sub.textContent='最多两条线路同时检测，当前连接保持不变。限时 '+seconds()+' 秒。';draw();
    }else if(m.phase==='progress'&&phase==='running'&&fits(m.row,true)){
      const prev=results[m.row.slot];
      if(received(m.row)>received(prev)&&extendsRow(m.row,prev)){results[m.row.slot]=m.row;draw()}
    }else if(m.phase==='done'&&phase==='running'){
      if(!Array.isArray(m.rows)||m.rows.length!==choice.length||!m.rows.every((r,i)=>fits(r)&&r.slot===i&&extendsRow(r,results[i]))||best(m.rows)!==m.best){
        choose(errors.invalid);return true;
      }
      if(!fresh(m.at)){choose(errors.expired);return true}
      stop(false);phase='done';at=m.at;results=m.rows;winner=m.best;
      draw(ranker?.capture({choice,results,site,rounds,at}));focus(h);
      expiry=setTimeout(()=>choose(errors.expired),Math.max(1,300000-Date.now()+at));
    }
    return true;
  }
  function dismiss(back=true){
    stop(true);if(box.open)box.close();
    list.replaceChildren();board.replaceChildren();picks.replaceChildren();summary.replaceChildren();
    input.value=note.textContent=stamp=phase='';choice=[];results=[];displayed=[];at=0;winner=picked=-1;range=null;
    if(back&&restore?.isConnected)focus(restore);restore=null;schedule('lineCheck');
  }
  // Prepare an editable draft, not a ranking. The active subscription and
  // range are hard boundaries even if that leaves fewer than three lines.
  function starter(rows,profile,current){
    if(!profile)return [];
    const same=rows.filter(r=>r.id===profile.id&&r.revision===profile.revision&&eligible(r));
    const selected=same.find(r=>r.key===current?.key);
    const draft=selected?[selected]:[],codes=new Set(draft.map(r=>r.code));
    for(const r of same){
      if(draft.length===3)return draft;
      if(!codes.has(r.code)&&Object.hasOwn(OrbitRegions,r.code)){draft.push(r);codes.add(r.code)}
    }
    for(const r of same){
      if(draft.length===3)break;
      if(!draft.includes(r))draft.push(r);
    }
    return draft;
  }
  let fromHome=false;
  function open(smart=false,scoped=smart,suggest=false){
    if(!visible||!foreground||!available()||document.querySelector('dialog[open]'))return;
    const why=blocker();if(why){notify(why,'warn');return}
    const pref=scoped&&ranker?.preferences();
    byPreference=!!(smart&&pref);fromHome=suggest&&byPreference;
    range=pref&&pref.scope!=='all'?pref:null;
    stamp=snapshot();restore=document.activeElement;site='both';rounds=1;capacity=4;
    const {rows,current,profile}=model(),r=rows.find(x=>current?.key===x.key&&eligible(x));
    let eligibleCount=0;
    canExpand=rows.some(value=>eligible(value)&&++eligibleCount>4);
    choice=suggest?starter(rows,profile,current):r?[r]:[];input.value=root.querySelector('.pm-searchbox input')?.value||'';
    if(smart){rounds=3;input.value=''}
    box.showModal();choose();schedule('lineCheck');
  }
  function sync(allowed){
    visible=allowed&&foreground&&available();
    const entry=root.querySelector('.pm-line-entry');if(entry)entry.hidden=!visible;
    if(!box.open)return;
    if(!visible){dismiss(false);return}
    if(!valid()){unavailable();return}
    if(phase==='done'&&!fresh(at))choose(errors.expired);
    else if(phase==='done'&&!connect.hidden&&!canConnect())pick(picked);
  }
  // A stopped client may have no native network generation. Drop an in-flight
  // ranking on link events rather than reusing the result after reconnection.
  function resetLink(){if(box.open&&phase&&phase!=='choose')unavailable()}
  window.addEventListener('offline',resetLink);window.addEventListener('online',resetLink);
  box.addEventListener('cancel',e=>{e.preventDefault();dismiss()});
  box.addEventListener('close',()=>{if(!box.open&&phase)dismiss(false)});
  return {receive,open,sync,available};
};
