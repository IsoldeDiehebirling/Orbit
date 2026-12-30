'use strict';
// Local comparison is read-only. The host accepts two opaque profile IDs
// and a history slot, never an address, a search term or profile text.
window.PrismProfileCompare=({root,make,icon,client,model,action,post,schedule})=>{
  const sheet=make('dialog','pm-profile-compare');
  sheet.setAttribute('aria-label','版本对比');
  sheet.innerHTML=`
    <header class="pvc-head">
      <h2 tabindex="-1" autofocus>版本对比</h2>
      <span>${icon('shield',15)} 本机只读</span>
      <button type="button" class="pvc-close" aria-label="关闭版本对比">${icon('close',16)}</button>
    </header>
    <div class="pvc-body">
      <div class="pvc-pair">
        <label><span>对比基准<small class="pvc-history"></small></span><span class="pvc-picker">${icon('clock',17)}
          <select class="pvc-source" aria-label="选择历史版本或其他配置"></select>${icon('down',14)}</span></label>
        <span class="pvc-arrow" aria-hidden="true">${icon('arrow',20)}</span>
        <button type="button" class="pvc-swap" title="交换两份配置" aria-label="交换两份配置" hidden>
          <svg width="20" height="20" viewBox="0 0 24 24" stroke="currentColor" stroke-linecap="round" stroke-linejoin="round" fill="none" stroke-width="1.8" aria-hidden="true"><path d="M3 8h17l-4-4M21 16H4l4 4"/></svg>
        </button>
        <label><span>当前配置<small class="pvc-saved"></small></span><span class="pvc-picker">${icon('stack',17)}
          <select class="pvc-target" aria-label="选择当前配置"></select>${icon('down',14)}</span></label>
      </div>
      <div class="pvc-state" hidden>
        <div class="pvc-mark"></div><strong></strong><p></p><div class="pvc-records" hidden></div>
        <button type="button" class="pvc-retry" hidden>重新对比</button>
      </div>
      <div class="pvc-report" hidden>
        <section class="pvc-summary" aria-label="本机内核兼容性">
          <div class="pvc-main"><span>内核支持的节点</span><strong></strong></div>
          <div class="pvc-bars"></div>
          <div class="pvc-metrics"></div>
        </section>
        <div class="pvc-tools">
          <div class="pvc-filters" role="group" aria-label="筛选变化"></div>
          <label class="pvc-search">${icon('search',15)}<input type="search" placeholder="搜索变化" autocomplete="off" spellcheck="false" maxlength="100" aria-label="搜索节点、协议或策略组"></label>
        </div>
        <div class="pvc-list" tabindex="0" role="region" aria-label="差异明细"></div>
      </div>
      <div class="pvc-status" role="status" aria-atomic="true"></div>
    </div>
    <footer class="pvc-foot">
      <span>只比较节点公开参数与策略组，不测速，不比较地址或凭据。</span>
      <div><button type="button" class="pvc-manage">管理配置</button>
      <button type="button" class="pvc-rollback" hidden>预览回退</button></div>
    </footer>`;
  root.append(sheet);
  const find=s=>sheet.querySelector(s),source=find('.pvc-source'),target=find('.pvc-target'),swap=find('.pvc-swap'),
    reportBox=find('.pvc-report'),stateBox=find('.pvc-state'),retry=find('.pvc-retry'),filters=find('.pvc-filters'),
    list=find('.pvc-list'),search=find('.pvc-search input'),manage=find('.pvc-manage'),rollback=find('.pvc-rollback'),
    status=find('.pvc-status'),body=find('.pvc-body');
  const protocols={ss:'SS',ssr:'SSR',socks5:'SOCKS5',http:'HTTP',vless:'VLESS',vmess:'VMess',trojan:'Trojan',
    anytls:'AnyTLS',hysteria:'Hysteria',hysteria2:'Hysteria 2',tuic:'TUIC',mieru:'Mieru',other:'其他协议'};
  const transports=['','WebSocket','HTTPUpgrade','gRPC','HTTP/2','HTTP','Vision','REALITY'];
  const policies={select:'手动选择',fallback:'故障转移','url-test':'自动测速','load-balance':'负载均衡'};
  const strategies={'':'','round-robin':'轮询','consistent-hashing':'一致性哈希','sticky-sessions':'会话保持'};
  const titles={added:'新增',removed:'移除',changed:'调整'};
  const tabs=[['all','全部'],['added','新增'],['removed','移除'],['changed','调整'],['compat','兼容性'],['group','策略组']];
  const validInt=(v,max=Number.MAX_SAFE_INTEGER)=>Number.isSafeInteger(v)&&v>=0&&v<=max;
  const data=()=>client.state||model()?.s;
  const profiles=()=>Array.isArray(data()?.profiles)?data().profiles:[];
  const profile=id=>profiles().find(p=>p.id===id);
  const versions=p=>p?.remote&&Array.isArray(p.versions)?p.versions.slice(0,5):[];
  const allowed=()=>{
    const s=data();
    return !!(capable&&foreground&&s&&!s.parallel&&!s.testing&&!s.libraryClosed&&!s.fault&&!s.runtimeMissing&&!client.private);
  };
  const active=()=>sheet.open&&shown&&allowed()&&!root.hidden&&!document.hidden;
  const busy=()=>!!(data()?.busy||client.inFlight||model()?.busy);
  let capable=false,foreground=false,shown=false,restore=null,serial=0,waiting=null,timeout=0,outline='',
    pair=null,options=[],rows=[],counts=null,filter='all',valid=false;

  function safe(value,fallback){
    if(typeof value!=='string'||!value.trim()||value.length>100)return fallback;
    const folded=value.normalize('NFKC');
    if(/[\p{Cc}\p{Cf}\p{Zl}\p{Zp}\\/:@?=&%#<>"{}$.。｡]|[a-z0-9_-]{20,}|\d{9,}|secret|password|passwd|token|uuid|username|auth|apikey|bearer|密钥|密码|账户|账号/iu.test(folded))return fallback;
    return value;
  }
  function name(p,index){
    const label=safe(p?.name,'');
    return (index+1)+' · '+(label||(p?.remote?'订阅配置':'本机配置'));
  }
  function date(ms){
    if(!validInt(ms,8640000000000000)||!ms)return '';
    const d=new Date(ms),pad=n=>String(n).padStart(2,'0');
    return ' · '+d.getFullYear()+'/'+pad(d.getMonth()+1)+'/'+pad(d.getDate())+' '+pad(d.getHours())+':'+pad(d.getMinutes());
  }
  function signature(){
    return JSON.stringify([data()?.epoch,profiles().map(p=>[p.id,p.revision,p.remote,versions(p).length])]);
  }
  function fresh(){
    if(!pair||pair.epoch!==data()?.epoch)return false;
    const p=profile(pair.id),ref=profile(pair.source);
    return !!p&&!!ref&&pair.revision===p.revision&&pair.sourceRevision===ref.revision&&
      (pair.version?pair.id===pair.source&&!!versions(p)[pair.version-1]:pair.id!==pair.source);
  }
  function opt(label,value){
    const node=make('option','',label);node.value=String(value);return node;
  }
  function select(id,preferred=null){
    const ps=profiles(),p=profile(id)||ps[0];
    outline=signature();target.replaceChildren();source.replaceChildren();options=[];
    ps.forEach((v,i)=>target.append(opt(name(v,i),i)));
    if(!p)target.append(opt('暂无配置',''));
    else target.value=String(ps.indexOf(p));
    target.disabled=!ps.length;
    function optionSet(title,refs){
      if(!refs.length)return;
      const group=make('optgroup');group.label=title;
      for(const ref of refs){group.append(opt(ref.title,options.length));options.push(ref)}
      source.append(group);
    }
    optionSet('当前配置的历史版本',versions(p).map((v,i)=>({source:p.id,version:i+1,title:(i?'前 '+(i+1)+' 版':'上一版')+date(v?.updated)})));
    optionSet('其他已保存配置',ps.map((v,i)=>({source:v.id,version:0,title:name(v,i)})).filter(r=>r.source!==p?.id));
    find('.pvc-history').textContent=versions(p).length?' · '+versions(p).length+' 个历史版本':'';
    find('.pvc-saved').textContent=date(p?.updated);
    if(!options.length)source.append(opt('暂无对比基准',''));
    else source.value=String(Math.max(0,options.findIndex(r=>r.source===preferred?.source&&r.version===preferred?.version)));
    source.disabled=!options.length;
    const ref=options[+source.value];
    swap.hidden=!ref||ref.version!==0;find('.pvc-arrow').hidden=!swap.hidden;
    return {p,ref};
  }
  function buttons(){
    const p=profiles()[+target.value];
    manage.disabled=busy();
    manage.textContent=p?'管理配置':'打开配置库';
    rollback.hidden=!(valid&&pair?.version>0&&fresh()&&p?.hasPrevious&&typeof client.checkVersion==='function');
    rollback.disabled=busy();
    rollback.title=rollback.hidden?'':'打开历史版本预览，确认前不保存';
  }
  function forget(cancel=true){
    const request=waiting;waiting=null;clearTimeout(timeout);timeout=0;
    if(request&&cancel)post({type:'profileCompare',action:'cancel',epoch:request.epoch,requestId:request.requestId});
  }
  function clear(){
    forget();valid=false;rows=[];counts=null;filter='all';search.value='';
    list.replaceChildren();filters.replaceChildren();reportBox.hidden=true;status.textContent='';
    body.scrollTop=0;
  }
  function message(kind,headline,detail,again=false){
    clear();stateBox.hidden=false;stateBox.dataset.kind=kind;
    find('.pvc-records').hidden=true;find('.pvc-records').replaceChildren();
    find('.pvc-mark').innerHTML=icon(kind==='loading'?'repeat':kind==='empty'?'stack':'info',24);
    find('.pvc-state strong').textContent=headline;find('.pvc-state p').textContent=detail;
    retry.hidden=!again;status.textContent=headline+'。'+detail;
    buttons();
  }
  function changed(){
    const {p,ref}=select(pair?.id,pair);
    pair=null;
    if(!ref){empty(p);return}
    message('notice','配置已变化','请核对上方的配置和版本，再重新对比。',true);
  }
  function empty(p){
    if(!p)message('empty','还没有保存的配置','在配置库保存订阅或本机副本后，就能在这里对比。');
    else {
      message('empty','还没有对比基准',p.remote?'订阅内容更新后，星轨会保留上一版。也可在配置库添加另一份配置。':'本机副本没有订阅历史。添加另一份配置后，即可对比两份已保存的内容。');
      if(!p.error&&validInt(p.count,2048)&&validInt(p.available,p.count)&&validInt(p.groupCount,128)){
        const record=find('.pvc-records');record.hidden=false;
        for(const [label,num] of [['当前节点',p.count],['内核支持',p.available],['策略组',p.groupCount]]){
          const cell=make('span','',label);cell.append(make('b','',num));record.append(cell);
        }
      }
    }
  }
  function compare(id,preferred){
    if(!active())return;
    const {p,ref}=select(id,preferred);
    pair=null;
    if(!p||!ref){empty(p);return}
    const other=profile(ref.source);
    if(!other||!validInt(p.revision)||!p.revision||!validInt(other.revision)||!other.revision||!validInt(data().epoch,2147483647)){
      message('notice','配置暂不可读','请在配置库核对保存状态后重试。',true);return;
    }
    pair={epoch:data().epoch,id:p.id,revision:p.revision,source:other.id,sourceRevision:other.revision,version:ref.version};
    message('loading','正在对比已保存的内容','只在这台电脑上读取，不访问订阅来源。');
    const requestId=++serial;
    waiting={requestId,epoch:pair.epoch};
    timeout=setTimeout(()=>{
      if(active()&&waiting?.requestId===requestId)message('notice','对比超时','可以重试，或换一个对比基准。',true);
    },30000);
    post({type:'profileCompare',action:'compare',requestId,...pair});
  }

  function countOk(c){
    return !!c&&validInt(c.nodes,2048)&&validInt(c.ready,c.nodes)&&validInt(c.udp,c.ready)&&
      validInt(c.skipped,32768)&&validInt(c.groups,128);
  }
  function describe(value,group){
    if(!value||typeof value!=='object'||typeof value.udp!=='boolean')return null;
    if(group){
      if(typeof value.policy!=='string'||!Object.hasOwn(policies,value.policy)||!validInt(value.members,16384)||
          typeof value.strategy!=='string'||!Object.hasOwn(strategies,value.strategy)||!validInt(value.tolerance)||
          typeof value.incomplete!=='boolean')return null;
      return [policies[value.policy],strategies[value.strategy],value.tolerance?value.tolerance+' ms 容差':'',
        value.members+' 个成员',!value.udp?'禁用 UDP':'',value.incomplete?'部分保留':''].filter(Boolean).join(' · ');
    }
    if(typeof value.protocol!=='string'||!Object.hasOwn(protocols,value.protocol)||!transports.includes(value.transport)||
       !['','xudp','packetaddr','packet'].includes(value.packet)||
       ['tls','ready','configuredUdp','skipVerify','fastOpen','udpOverTcp'].some(k=>typeof value[k]!=='boolean'))return null;
    return [protocols[value.protocol],value.transport,value.tls?'TLS':'',value.skipVerify?'跳过证书校验':'',
      value.fastOpen?'TCP 快速打开':'',value.udpOverTcp?'UDP over TCP':'',value.packet.toUpperCase(),
      value.udp?'UDP':value.configuredUdp?'UDP 未支持':'',
      !value.ready?'暂不兼容':''].filter(Boolean).join(' · ');
  }
  function entry(r,index){
    if(!r||!['node','group'].includes(r.kind)||typeof r.change!=='string'||!Object.hasOwn(titles,r.change))return null;
    const group=r.kind==='group',a=describe(r.before,group),b=describe(r.after,group);
    if((r.change==='added'?r.before!==null:!a)||(r.change==='removed'?r.after!==null:!b))return null;
    let note='',compat=false;
    if(group&&a&&b){
      if(!validInt(r.memberAdded,16384)||!validInt(r.memberRemoved,16384)||typeof r.reordered!=='boolean')return null;
      note=[r.memberAdded?'新增 '+r.memberAdded+' 个成员':'',r.memberRemoved?'移除 '+r.memberRemoved+' 个成员':'',
        r.reordered?'成员顺序调整':''].filter(Boolean).join('，');
    }else if(!group&&a&&b){
      const before=r.before,after=r.after;
      compat=before.ready!==after.ready||before.udp!==after.udp;
      if(before.ready!==after.ready)note=after.ready?'本机现已支持':'本机不再支持';
      else if(before.udp!==after.udp)note=after.udp?'本机现已支持 UDP':'本机不再支持 UDP';
    }else if(!group){
      const value=r.after||r.before;
      compat=!value.ready||value.configuredUdp&&!value.udp;
    }
    const label=safe(r.name,(group?'已隐藏的策略组 ':'已隐藏的节点 ')+(index+1)),
      tag=(group?'策略组':'')+titles[r.change],text=a&&b&&a!==b?a+' → '+b:a||b;
    return {label,tag,text,note,group,compat,change:r.change,search:[label,tag,text,note].join(' ').toLowerCase()};
  }
  const match=(row,group)=>group==='all'||(group==='group'?row.group:group==='compat'?row.compat:row.change===group);
  function summary(){
    const {before:a,after:b}=counts,delta=b.ready-a.ready,main=find('.pvc-main strong');
    main.textContent=delta===0?'数量持平':(delta>0?'+':'−')+Math.abs(delta);
    main.dataset.tone=delta>0?'plus':delta<0?'minus':'same';
    const bars=find('.pvc-bars'),metrics=find('.pvc-metrics'),max=Math.max(1,a.nodes,b.nodes);
    bars.replaceChildren();metrics.replaceChildren();
    for(const [key,title,c] of [['ref','基准',a],['now','当前',b]]){
      const row=make('div','pvc-bar'),track=make('span','pvc-track'),line=make('i'),number=make('b');
      row.dataset.side=key;row.setAttribute('aria-label',title+'共 '+c.nodes+' 个节点，本机内核支持 '+c.ready+' 个');
      number.append(make('strong','',c.ready),' / '+c.nodes);
      line.style.width=c.ready/max*100+'%';track.style.setProperty('--pvc-total',c.nodes/max*100+'%');
      track.append(line);row.append(make('span','',title),track,number);bars.append(row);
    }
    for(const [key,title] of [['udp','支持 UDP'],['groups','策略组'],['skipped','导入跳过']]){
      if(key==='skipped'&&!a.skipped&&!b.skipped)continue;
      const row=make('div');
      row.append(make('span','',title),make('b','',a[key]+' → '+b[key]));metrics.append(row);
    }
  }
  function render(){
    const text=search.value.trim().toLowerCase(),hits=rows.filter(r=>!text||r.search.includes(text));
    for(const b of filters.children){
      const f=b.dataset.filter;
      b.setAttribute('aria-pressed',String(f===filter));b.lastChild.textContent=hits.filter(r=>match(r,f)).length;
    }
    const matches=hits.filter(r=>match(r,filter));
    list.replaceChildren();list.scrollTop=0;
    const noDiff=rows.length===0&&counts.before.skipped===counts.after.skipped;
    status.textContent='本机支持的节点从 '+counts.before.ready+' 个变为 '+counts.after.ready+' 个。'+
      (noDiff?'所比较的节点参数和策略组一致。':matches.length+' 项符合筛选。');
    if(!matches.length){
      const box=make('div','pvc-none');
      if(!rows.length){
        box.append(make('strong','',noDiff?'所比较的节点参数和策略组一致':'只有导入跳过的数量发生变化'),
          make('p','','比较协议、传输、TLS、UDP、内核兼容性和策略组成员。'));
      }else{
        const reset=make('button','','清除筛选');reset.type='button';
        reset.onclick=()=>{search.value='';filter='all';render();search.focus()};
        box.append(make('p','','没有符合条件的变化'),reset);
      }
      list.append(box);return;
    }
    let limit=0;
    function append(){
      const chunk=document.createDocumentFragment(),start=limit;
      limit=Math.min(start+60,matches.length);
      for(let i=start;i<limit;i++){
        const r=matches[i],line=make('div','pvc-row'),details=make('div','pvc-detail');
        line.dataset.tone=r.group?'group':r.change;
        details.append(make('span','',r.text));
        if(r.note)details.append(make('small','',r.note));
        line.append(make('span','pvc-tag',r.tag),make('b','',r.label),details);
        chunk.append(line);
      }
      if(limit<matches.length){
        const next=make('button','pvc-more','显示更多  ·  '+limit+' / '+matches.length);next.type='button';
        next.onclick=()=>{next.remove();append()};chunk.append(next);
      }
      list.append(chunk);
      if(start){
        const first=list.children[start];first.tabIndex=-1;
        first.focus({preventScroll:true});first.scrollIntoView({block:'nearest'});
      }
    }
    append();
  }
  function show(report){
    if(!countOk(report?.before)||!countOk(report?.after)||!Array.isArray(report.changes)||report.changes.length>4352)return false;
    const all=report.changes.map(entry);
    if(all.some(r=>!r))return false;
    rows=all;counts={before:report.before,after:report.after};valid=true;
    stateBox.hidden=true;reportBox.hidden=false;summary();filters.replaceChildren();
    find('.pvc-tools').hidden=!rows.length;
    for(const [key,title] of tabs){
      const tab=make('button','',title);tab.type='button';tab.dataset.filter=key;tab.append(make('span'));
      tab.onclick=()=>{filter=key;render()};filters.append(tab);
    }
    render();buttons();return true;
  }

  function dismiss(focus=true){
    const dest=restore;restore=null;clear();pair=null;outline='';options=[];
    source.replaceChildren();target.replaceChildren();
    find('.pvc-history').textContent='';find('.pvc-saved').textContent='';find('.pvc-records').replaceChildren();
    find('.pvc-bars').replaceChildren();find('.pvc-metrics').replaceChildren();find('.pvc-main strong').textContent='';
    if(sheet.open)sheet.close();
    if(focus&&dest?.isConnected&&!dest.disabled)dest.focus({preventScroll:true});
    schedule('profileCompare');
  }
  function open(seed){
    if(!shown||!allowed()||root.hidden||document.hidden||document.querySelector('dialog[open]'))return;
    const id=(typeof seed==='string'?seed:seed?.id)||model()?.profile?.id||client.profile?.id;
    restore=document.activeElement;sheet.showModal();
    compare(id,seed?.version?{source:id,version:seed.version}:seed);
    schedule('profileCompare');
  }
  function sync(visible){
    shown=!!visible;
    if(!sheet.open)return;
    if(!active()){dismiss(false);return}
    if(outline!==signature()){
      if(fresh())select(pair.id,pair);
      else {changed();return}
    }
    buttons();
  }
  function receive(m){
    if(m?.type==='windowState'){
      capable=m.profileCompare===true;foreground=!m.hidden&&!m.compact&&!m.fullscreen;
      if(sheet.open&&!active())dismiss(false);
      return false;
    }
    if(m?.type!=='profileCompareResult')return false;
    if(!active()||!waiting||waiting.requestId!==m.requestId||waiting.epoch!==m.epoch||
       pair?.revision!==m.revision||pair.sourceRevision!==m.sourceRevision||pair.version!==m.version)return true;
    forget(false);
    if(!fresh()||m.code==='stale'){changed();return true}
    if(m.code!=='ok'||!show(m.report))message('notice','暂时无法对比','无法读取所选内容。可以换一个版本，或在配置库检查配置。',true);
    return true;
  }
  function escape(e){
    e.preventDefault();e.stopPropagation();
    if(e.repeat)return;
    if(e.target===search&&search.value){search.value='';render();return}
    dismiss();
  }
  sheet.addEventListener('keydown',e=>{
    if(e.isComposing)return;
    if(e.key==='Escape')escape(e);
    else if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='f'&&rows.length){
      e.stopPropagation();e.preventDefault();search.focus();search.select();
    }
  });
  sheet.addEventListener('cancel',escape);
  sheet.addEventListener('close',()=>{if(!sheet.open&&restore)dismiss(false)});
  sheet.addEventListener('click',e=>{
    e.stopPropagation();
    if(e.target!==sheet)return;
    const r=sheet.getBoundingClientRect();
    if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)dismiss();
  });
  find('.pvc-close').onclick=()=>dismiss();
  search.oninput=()=>{if(valid)render()};
  target.onchange=()=>{
    if(outline!==signature()){changed();return}
    const id=profiles()[+target.value]?.id;
    compare(id,pair?.version===0&&id===pair.source?{source:pair.id,version:0}:null);
  };
  function choose(){
    if(outline!==signature()){changed();return}
    compare(profiles()[+target.value]?.id,options[+source.value]);
  }
  source.onchange=retry.onclick=choose;
  swap.onclick=()=>{
    if(!active()||swap.hidden)return;
    if(outline!==signature()){changed();return}
    const ref=options[+source.value];
    if(ref?.version===0)compare(ref.source,{source:profiles()[+target.value].id,version:0});
  };
  manage.onclick=()=>{
    if(!active()||busy())return;
    if(outline!==signature()){changed();return}
    const id=profiles()[+target.value]?.id;
    dismiss(false);
    if(id)action('profile',{dataset:{id}});
    else action('profiles');
  };
  rollback.onclick=()=>{
    if(!active()||!valid||!pair?.version||busy()||rollback.hidden)return;
    if(!fresh()||!profile(pair.id)?.hasPrevious){changed();return}
    const {id,revision,version}=pair;
    dismiss(false);
    // This enters the existing explicit preview. No apply or save is issued.
    client.checkVersion(true,{id,revision,version});
  };
  return {open,sync,receive,available:allowed};
};
