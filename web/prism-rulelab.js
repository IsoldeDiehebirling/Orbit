'use strict';
// 澄境 · A scratch pad. Only the native preview reads routing rules. No
// destination, result or temporary rule is persisted, logged or auto-run.
window.PrismRuleLab=({root,client,post,make,btn,icon,label,action,schedule})=>{
  const sheet=make('dialog','pm-rulelab');
  sheet.id='pmRuleLab';
  sheet.setAttribute('aria-labelledby','rlaTitle');
  sheet.setAttribute('aria-describedby','rlaPrivacy');
  sheet.innerHTML=[
    '<header class="rla-head"><h2 id="rlaTitle">分流实验室</h2>',
    '<div class="rla-switch" role="group" aria-label="推演方式"><button type="button" id="rlaPreview">批量预览</button><button type="button" id="rlaCompare">对照草案</button></div>',
    '<div class="rla-tools"><button type="button" id="rlaHelp" aria-label="填写说明" title="填写说明" aria-controls="rlaTips" aria-expanded="false">'+icon('info',18)+'</button>',
    '<button type="button" id="rlaClose" aria-label="关闭分流实验室" title="关闭">'+icon('close',16)+'</button></div></header>',
    '<aside id="rlaTips" hidden role="region" aria-label="填写说明" tabindex="-1">',
    '<h3>目标怎么填</h3><p>每行一个域名或 IP，最多 16 个。端口、连接类型和进程名选填。</p>',
    '<code>example.com:443 TCP app.exe<br>[2001:db8::1]:53 UDP</code>',
    '<p>省略连接类型时，可用短横线占位。只写进程名，不填路径。</p><code>example.com - My Browser.exe</code>',
    '<h3>怎样对照规则</h3><code>=media.example.com PROXY<br>example.com DIRECT</code>',
    '<p>域名默认包含子域名，前面加等号只匹配该域名。按行从上往下，先命中的规则优先。</p>',
    '<p>DIRECT 直连，PROXY 使用默认代理，REJECT 拒绝，REJECT-DROP 丢弃。</p>',
    '<p>完整域名可用 FALLBACK-PROXY，仅替代订阅末尾的 MATCH,DIRECT。要保存 GitHub 与更新预设，请在「网络与规则」中打开可视化编辑。</p>',
    '<p>草案只在本次对照中生效，优先于原规则。未填的连接信息有可能让结果待确认。</p></aside>',
    '<div class="rla-context"><span id="rlaSource"></span><strong id="rlaName"></strong><select id="rlaProfile" aria-label="选择已保存的配置"></select>',
    '<span id="rlaPolicy"></span><span id="rlaPending" hidden>待应用的更改未计入</span></div>',
    '<main class="rla-body"><div class="rla-inputs">',
    '<section class="rla-field"><div class="rla-line"><label for="rlaTargets">目标列表</label><span id="rlaCount"></span>',
    '<button type="button" class="rla-link" id="rlaExample">填入示例</button></div>',
    '<textarea id="rlaTargets" spellcheck="false" autocomplete="off" autocorrect="off" autocapitalize="none" maxlength="8192" aria-describedby="rlaSyntax" placeholder="example.com:443 TCP browser.exe&#10;192.168.1.1:80 TCP&#10;[2001:db8::1]:53 UDP"></textarea>',
    '<small id="rlaSyntax">每行一个域名或 IP，其他信息选填。</small></section>',
    '<section class="rla-field" id="rlaRules" hidden><div class="rla-line"><label for="rlaDraft">临时规则</label>',
    '<button type="button" class="rla-link" id="rlaRuleExample">填入示例</button></div>',
    '<textarea id="rlaDraft" spellcheck="false" autocomplete="off" autocorrect="off" autocapitalize="none" maxlength="4096" aria-describedby="rlaGuide" placeholder="example.com DIRECT&#10;media.example.org REJECT"></textarea>',
    '<small id="rlaGuide"></small></section></div>',
    '<section class="rla-output" aria-labelledby="rlaHeading"><div class="rla-bar"><h3 id="rlaHeading">推演结果</h3>',
    '<span id="rlaStats" role="status" aria-live="polite"></span><button type="button" class="rla-filter" id="rlaFilter" hidden>只看走向变化</button></div>',
    '<div id="rlaResults" role="region" aria-label="各目标的分流依据" tabindex="0"></div></section></main>',
    '<footer class="rla-foot"><div id="rlaPrivacy">'+icon('shield',16)+'<span>离线推演，不查询 DNS，不验证实际出口。关闭即清空。</span></div>',
    '<button type="button" id="rlaClear">全部清空</button><button type="button" id="rlaRun" aria-keyshortcuts="Control+Enter"><span>开始推演</span><kbd>Ctrl ↵</kbd></button></footer>'
  ].join('');
  root.append(sheet);
  const $=id=>sheet.querySelector('#rla'+id),preview=$('Preview'),compare=$('Compare'),name=$('Name'),profile=$('Profile');
  const targets=$('Targets'),draft=$('Draft'),example=$('Example'),ruleExample=$('RuleExample'),run=$('Run'),clear=$('Clear');
  const filter=$('Filter'),results=$('Results'),stats=$('Stats');
  const sample='example.com:443 TCP browser.exe\nmedia.example.org:443 UDP\n192.168.1.1:80 TCP\n[2001:db8::1]:53 UDP';
  const trial='example.com DIRECT\nmedia.example.org REJECT';
  const modes={global:'全局模式',direct:'直连模式',rule:'规则模式'};
  const problems={
    count:'最多 16 个目标，含空行不超过 32 行。',empty:'请先输入域名或 IP。',draftSize:'草案最多 64 行、4,096 个字符。',
    draftEmpty:'请输入临时规则，或切换到批量预览。',draft:'请检查规则的格式、处理方式和重复条件。',
    timeout:'推演超时，请减少目标后重试。',busy:'正在读取配置，请稍后再试。',profile:'无法读取这份配置的规则，请到订阅中检查。',
    stale:'配置或模式有变化，请重新推演。',geo:'无法加载所需的本地地理分类，请检查分类名和本机数据包。',
    invalid:'结果不完整，请重新推演。',size:'输入过长，请分成两批推演。',private:'请仅填写目标与规则，移除网址、路径、凭据或隐藏字符。',
    stop:'已停止推演，输入已保留。'
  };
  const faults={host:'请填写完整域名或 IP，IPv6 带端口时请加方括号。',port:'目标端口应为 1 到 65535。',
    network:'地址后可写 TCP 或 UDP，进程名放在最后。',process:'请只填写进程名，例如 browser.exe。',length:'每个目标最多 384 个字符。'};
  const kinds={direct:'直连',proxy:'默认代理',reject:'拒绝',drop:'丢弃',policy:'策略',unknown:'待确认'};
  const sources=['builtin','default','subscription','local','draft','mode'],changes={same:'',changed:'走向改变',basis:'仅依据改变',unknown:'待确认'};
  let capable=false,foreground=false,visible=false,comparing=false,filtered=false,origin=null;
  // A new document should not recycle the previous document's request IDs.
  let serial=610000000+Math.floor(Math.random()*10000000);
  let selected='',fingerprint=null,choices='',pending=null,timer=0,report=null,note='';
  const state=()=>client.state||{};
  const available=()=>capable&&!!client.state&&!state().parallel&&!state().testing&&!state().readOnly&&
    !state().libraryClosed&&!state().runtimeMissing&&!state().fault&&!state().private&&!client.private;
  const active=()=>available()&&visible&&foreground&&!document.hidden;
  const own=(o,k)=>typeof k==='string'&&Object.hasOwn(o,k);
  const lineList=value=>value.split('\n').map((text,i)=>({text,line:i+1})).filter(x=>/[^ \t]/.test(x.text));
  function snapshot(){
    const s=state(),all=Array.isArray(s.profiles)?s.profiles:[];
    const p=s.running?all.find(x=>x.id===s.profileId):all.find(x=>x.id===selected&&!x.error)||
      all.find(x=>x.id===s.preferred&&!x.error)||all.find(x=>!x.error);
    const provider=!!(s.running?s.applied?.useProvider:p?.useProvider);
    const locked=!!(s.libraryClosed||s.fault||!p||!own(modes,s.mode)||!Number.isSafeInteger(p?.revision)||p.revision<0||
      !Number.isSafeInteger(s.epoch)||s.epoch<0);
    const busy=!!(s.uncertain||s.busy||s.operation||client.inFlight);
    const key=[s.epoch,s.running,s.mode,p?.id,p?.revision,s.selected,s.pending,s.changedProfile,
      provider,s.network?.rules,busy,locked,s.route?.at(-1),s.balanced,s.automatic,s.defaultTarget,s.defaultPath?.at(-1)];
    return {s,all,p,provider,busy,locked,key};
  }
  const differs=(a,b)=>!a||!b||a.length!==b.length||a.some((x,i)=>x!==b[i]);
  function context(view){
    const {s,all,p,provider}=view;
    selected=p?.id||'';
    const mark=JSON.stringify([s.running,...all.map(x=>[x.id,x.name,!!x.error])]);
    if(mark!==choices){
      choices=mark;profile.replaceChildren();
      if(!s.running)for(const item of all){
        const option=make('option','',item.name);option.value=item.id;option.disabled=!!item.error;profile.append(option);
      }
    }
    profile.hidden=!!s.running||!p;
    if(!profile.hidden){profile.value=selected;profile.title=p.name}
    name.hidden=!s.running||!p;label(name,p?.name||'');name.title=name.textContent;
    label($('Source'),!p?'无可用配置':s.running?'生效中':'已保存');
    $('Source').dataset.live=String(!!s.running&&!!p);
    const useRules=s.mode==='rule'||comparing;
    const policy=useRules?(provider?'本地优先 · 含订阅':'仅本地规则'):'跳过分流规则';
    label($('Policy'),!p?'':(modes[s.mode]||'')+' · '+(comparing&&s.mode!=='rule'?'对照规则模式':policy));
    $('Pending').hidden=!s.running||!(s.pending||s.changedProfile);
    label($('Guide'),s.mode==='rule'?'内置直连优先，草案先于原规则匹配。':'草案先于原规则匹配。留空只比较模式。');
    if(/FALLBACK-PROXY/i.test(draft.value))label($('Guide'),provider?'兜底代理只替代订阅的 MATCH,DIRECT。':'未用订阅分流，兜底代理不生效。');
    fingerprint=view.key;
  }

  function updateControls(view){
    const tally=lineList(targets.value).length;
    label($('Count'),tally+' / 16');$('Count').dataset.over=String(tally>16);
    label(example,targets.value.trim()?'清空目标':'填入示例');
    label(ruleExample,draft.value.trim()?'清空规则':'填入示例');
    preview.setAttribute('aria-pressed',String(!comparing));compare.setAttribute('aria-pressed',String(comparing));
    $('Rules').hidden=!comparing;
    sheet.dataset.compare=String(comparing);
    run.disabled=!pending&&(view.locked||view.busy||!tally);
    run.dataset.running=String(!!pending);run.querySelector('kbd').hidden=!!pending;
    label(run.querySelector('span'),pending?'停止推演':comparing?'开始对照':'开始推演');
    clear.disabled=!(targets.value||draft.value||pending||report);
    results.setAttribute('aria-busy',String(!!pending));
    filter.setAttribute('aria-pressed',String(filtered));
  }
  function button(cls,text,click){
    const b=btn(cls,null,text);label(b,text);b.addEventListener('click',click);return b;
  }
  function chooseLine(el,line){
    if(!Number.isInteger(line)||line<1)return;
    const rows=el.value.split('\n');
    if(line>rows.length)return;
    const start=rows.slice(0,line-1).reduce((n,v)=>n+v.length+1,0);
    el.focus();el.setSelectionRange(start,start+rows[line-1].length);
  }
  function empty(title,text,phase='empty'){
    const wrap=make('div','rla-empty');
    wrap.dataset.phase=phase;
    if(phase==='notice'&&note)wrap.setAttribute('role','alert');
    const picture=make('div','rla-art');
    picture.setAttribute('aria-hidden','true');
    if(phase==='empty'){
      picture.innerHTML='<svg width="142" height="82" viewBox="0 0 142 82" fill="none" stroke="currentColor" stroke-linecap="round" stroke-width="2.8">'+
        '<path d="M19 41H118" opacity=".35"/><path d="M19 41H45C71 41 64 12 90 12H119"/>'+
        '<path d="M46 41C71 41 64 70 90 70H119" opacity=".64" stroke-dasharray="3 6"/>'+
        '<circle cx="19" cy="41" r="17" fill="currentColor" stroke="none" opacity=".11"/><circle cx="19" cy="41" r="9" fill="var(--rla-card)"/>'+
        '<circle cx="119" cy="12" r="7" fill="currentColor"/><circle cx="119" cy="41" r="7" fill="var(--rla-card)" stroke="var(--rla-green)"/>'+
        '<circle cx="119" cy="70" r="7" fill="var(--rla-card)"/></svg>';
    }else picture.innerHTML=icon(phase==='busy'?'repeat':phase==='good'?'tick':'info',27);
    wrap.append(picture,make('strong','',title),make('p','',text));results.append(wrap);
    return wrap;
  }
  function reason(d){
    if(d.source==='default')return '未命中本地规则，按默认策略处理';
    let text=d.match;
    if(!d.certain){
      const hint=/进程名/.test(text)?'可补充进程名':/连接类型/.test(text)?'可补充 TCP 或 UDP':
        /目标端口/.test(text)?'可补充端口':/来源|入站/.test(text)?'需实际连接信息':
        /IP/.test(text)?'需目标 IP，未解析域名':'';
      if(hint)text=text.replace('缺少匹配信息',hint);
    }
    if(d.source==='local')return '本地'+text;
    if(d.source==='draft')return '草案'+text;
    if(d.fallback)return text.replace('兜底规则','未命中，使用兜底策略');
    return text;
  }
  function mainWarning(d){
    if(d?.kind!=='proxy'||!d.match.endsWith(' · 兜底代理'))return '';
    const s=state(),leaf=s.route?.at(-1);
    if(!s.running||!s.selected||!leaf||s.balanced||s.automatic||s.pending||s.changedProfile)return '主线待确认';
    return ['DIRECT','REJECT','REJECT-DROP'].includes(leaf)?'请先选择代理节点':'';
  }
  function titleFor(d){
    if(d.kind==='policy'&&d.fallback&&d.target===state().defaultTarget&&state().defaultPath?.at(-1)==='DIRECT')
      return d.target+' · 当前直连';
    if(d.kind==='proxy'&&d.match.endsWith(' · 兜底代理'))return mainWarning(d)||'所选主线';
    return d.kind==='policy'?d.target:d.kind==='proxy'&&d.source==='mode'?'全局代理':kinds[d.kind];
  }
  function direction(d,tag){
    const block=make('div','rla-direction');
    const top=make('div','rla-direction-top');
    if(tag)top.append(make('span','rla-tag',tag));
    top.append(make('strong','rla-value',titleFor(d)));
    block.dataset.kind=mainWarning(d)?'unknown':d.kind;
    block.append(top,make('small','rla-reason',reason(d)));
    return block;
  }
  function row(item,line,view){
    const article=make('article','rla-row'),head=make('div','rla-row-head');
    article.dataset.change=item.change;article.dataset.line=String(item.line);
    const pick=button('rla-pick','',()=>chooseLine(targets,item.line));
    pick.setAttribute('aria-label','编辑第 '+item.line+' 行');pick.title='回到目标列表第 '+item.line+' 行';
    pick.append(make('span','rla-number',String(item.line).padStart(2,'0')));
    if(item.error){
      pick.append(make('span','rla-host','第 '+item.line+' 行格式有误'));head.append(pick);
      article.append(head,make('p','rla-error',faults[item.error]));results.append(article);return;
    }
    const [address,...meta]=line.text.trim().split(/[ \t]+/);
    pick.setAttribute('aria-label','编辑第 '+item.line+' 行，'+[address,...meta].join(' '));
    pick.append(make('span','rla-host',address));
    if(meta.length)pick.append(make('span','rla-meta',meta.join(' ')));
    head.append(pick);
    if(changes[item.change])head.append(make('span','rla-change',changes[item.change]));
    const flow=make('div','rla-flow');
    flow.append(direction(item.before,comparing?(view.s.running?'当前':'已保存'):''));
    if(item.after){
      const arrow=make('span','rla-arrow');arrow.setAttribute('aria-hidden','true');arrow.innerHTML=icon('arrow',15);
      flow.append(arrow,direction(item.after,draft.value.trim()?'草案':'规则模式'));
    }
    article.append(head,flow);
    if(item.covered){
      const other=item.covered.source==='default'?'将使用默认代理。':reason(item.covered)+' → '+titleFor(item.covered);
      article.append(make('p','rla-covered','若无本地规则，'+other));
    }
    results.append(article);
  }
  function draw(view=snapshot()){
    updateControls(view);
    results.replaceChildren();results.scrollTop=0;
    filter.hidden=true;label(stats,'');
    if(view.locked){
      const box=empty('先选一份配置','请在订阅中导入或检查配置，停用内核时也可以预览。','notice');
      box.append(button('rla-link','前往订阅',()=>{dismiss(false);action('subs')}));return;
    }
    if(view.busy){empty('正在更新配置','完成后即可推演，输入会为你保留。','busy');return}
    if(pending){empty('正在匹配规则','仅使用本机已保存的数据。','busy');label(stats,'推演中');return}
    if(note){empty('本次未完成',note,'notice');label(stats,'请检查');return}
    if(!report){
      const box=empty(comparing?'对照两种走向':'看看请求会走哪条路',
        comparing?'左侧是原有走向，右侧是临时规则的结果。草案不会改动配置。':
        '输入目标或填入示例，查看命中的规则和策略。');
      const hosts=window.PrismRuleEdit?.updateHosts;
      if(hosts&&!targets.value&&!draft.value){
        const preset=button('rla-link','对照 GitHub 与更新',()=>{
          if(!active()||targets.value||draft.value||pending)return;
          targets.value=hosts.map(host=>host+':443 TCP').join('\n');
          draft.value=hosts.map(host=>'DOMAIN,'+host+',FALLBACK-PROXY').join('\n');
          comparing=true;reset();targets.focus({preventScroll:true});
        });
        preset.id='rlaPreset';box.append(preset);
      }
      return;
    }
    const {lines}=report;
    const rows=report.rows.map(x=>mainWarning(x.before)||mainWarning(x.after)?{...x,change:'unknown'}:x);
    const count=rows.filter(x=>x.change==='changed').length;
    const invalid=rows.filter(x=>!!x.error).length;
    const unknown=rows.filter(x=>x.change==='unknown'||x.before?.certain===false||x.after?.certain===false).length;
    label(stats,[comparing?count+' 个走向改变':rows.length+' 个目标',unknown?unknown+' 待确认':'',invalid?invalid+' 有误':''].filter(Boolean).join(' · '));
    filter.hidden=!comparing||!count;
    if(unknown&&!filtered)results.append(make('p','rla-advice',rows.some(x=>mainWarning(x.before)||mainWarning(x.after))?
      '主线未确认，暂不将兜底代理计入走向改变。':'待确认的目标可能缺少端口、进程、来源或解析信息。星轨不会为此联网。'));
    rows.forEach((item,i)=>{if(!filtered||item.change==='changed')row(item,lines[i],view)});
  }
  function stop(send=true){
    clearTimeout(timer);timer=0;
    const job=pending;pending=null;
    if(send&&job)post({type:'ruleLab',action:'cancel',requestId:job.requestId,epoch:job.epoch});
  }
  function reset(message=''){
    stop();report=null;filtered=false;note=message;
    const v=snapshot();context(v);draw(v);
  }
  function switchTo(value){
    if(comparing===value||!sheet.open)return;
    comparing=value;reset();
    (value&&targets.value?draft:targets).focus({preventScroll:true});
  }
  function tips(open,restore=false){
    $('Tips').hidden=!open;$('Help').setAttribute('aria-expanded',String(open));
    if(open){$('Tips').scrollTop=0;$('Tips').focus({preventScroll:true})}
    else if(restore)$('Help').focus({preventScroll:true});
  }
  function checkText(value){
    return /:\/\/|[\u0000-\u0008\u000B-\u001F\u007F\u2028-\u202E\u2066-\u2069]|(?:password|passwd|secret|token|auth|api[-_ ]?key|uuid|密钥|口令|密码)\s*[:=：]|(?:^|\s)bearer\s+\S+/iu.test(value);
  }
  function start(){
    if(!sheet.open||!active()||pending)return;
    const view=snapshot(),{s,p,key}=view;
    if(view.locked||view.busy||differs(key,fingerprint)){reset(problems.stale);return}
    const lines=lineList(targets.value),rules=comparing?draft.value:'';
    let error='';
    if(!lines.length)error='empty';
    else if(lines.length>16||targets.value.split('\n').length>32)error='count';
    else if(targets.value.length>8192)error='size';
    else if(rules.length>4096||rules.split('\n').length>64)error='draftSize';
    else if(comparing&&s.mode==='rule'&&rules.split('\n').every(s=>/^[ \t]*(?:#|$)/.test(s)))error='draftEmpty';
    else if(checkText(targets.value)||checkText(rules)||/[\\/@?=#]/u.test(targets.value))error='private';
    if(error){reset(problems[error]);(error.startsWith('draft')?draft:targets).focus();return}
    const requestId=serial=serial>=999999999?610000001:serial+1;
    const message={type:'ruleLab',action:'run',requestId,epoch:s.epoch,id:p.id,revision:p.revision,
      mode:s.mode,running:!!s.running,targets:targets.value,compare:comparing,draft:rules};
    if(JSON.stringify(message).length>65536){reset(problems.size);return}
    pending={requestId,epoch:s.epoch,key,lines};report=null;filtered=false;note='';draw(view);
    timer=setTimeout(()=>{if(pending?.requestId===requestId)reset(problems.timeout)},15500);
    post(message);
  }
  function validDirection(d){
    return d&&sources.includes(d.source)&&own(kinds,d.kind)&&d.certain===(d.kind!=='unknown')&&
      typeof d.fallback==='boolean'&&typeof d.target==='string'&&d.target.length<=160&&
      (d.kind==='policy'?!!d.target:!d.target)&&typeof d.match==='string'&&d.match.length>0&&d.match.length<=512;
  }
  function validRow(d,line){
    if(!d||d.line!==line||typeof d.error!=='string')return false;
    if(d.error)return own(faults,d.error)&&!d.before&&!d.after&&!d.covered&&d.change==='';
    if(!validDirection(d.before)||d.covered&&!validDirection(d.covered))return false;
    if(!comparing)return !d.after&&d.change==='';
    return validDirection(d.after)&&own(changes,d.change)&&
      (d.change==='unknown')===(!d.before.certain||!d.after.certain);
  }
  function receive(m){
    if(!m)return false;
    if(m.type==='windowState'){
      capable=m.ruleLab===true;foreground=!m.hidden&&!m.fullscreen;
      if(sheet.open&&(!capable||!foreground))dismiss(false);
      return false;
    }
    if(m.type!=='ruleLabResult')return false;
    const job=pending;
    if(!sheet.open||!active()||!job||m.requestId!==job.requestId||m.epoch!==job.epoch)return true;
    const view=snapshot(),{s,p}=view;
    if(differs(job.key,view.key)){reset(problems.stale);return true}
    if(m.id!==p?.id||m.revision!==p?.revision||m.mode!==s.mode||m.running!==!!s.running||m.compare!==comparing)return true;
    stop(false);
    if(own(problems,m.error)){
      note=problems[m.error];
      if(m.error==='draft'&&Number.isInteger(m.line)&&m.line>=1&&m.line<=64){
        note='草案第 '+m.line+' 行有误。'+note;chooseLine(draft,m.line);
      }
    }else if(m.error!==''||typeof m.provider!=='boolean'||m.provider!==view.provider||
      !Array.isArray(m.rows)||m.rows.length!==job.lines.length||!m.rows.every((r,i)=>validRow(r,job.lines[i].line)))note=problems.invalid;
    else report={rows:m.rows,lines:job.lines};
    draw(view);
    if(report&&sheet.querySelector('.rla-body').scrollHeight>sheet.querySelector('.rla-body').clientHeight)
      sheet.querySelector('.rla-output').scrollIntoView({block:'nearest'});
    return true;
  }
  function sync(on){
    visible=!!on;
    if(!sheet.open)return;
    if(!active()){dismiss(false);return}
    const view=snapshot();
    if(differs(view.key,fingerprint))reset(report||pending?problems.stale:'');
    else context(view);
  }
  function open(seed){
    if(!active()||sheet.open||document.querySelector('dialog[open]'))return;
    origin=document.activeElement;
    selected='';choices='';comparing=false;
    targets.value='';draft.value='';
    const host=typeof seed==='string'?seed:seed?.host;
    if(typeof host==='string'&&host.length<=254&&/^[\p{L}\p{M}\p{N}.:-]+$/u.test(host)){
      const port=Number.isInteger(seed?.port)&&seed.port>0&&seed.port<=65535?seed.port:0;
      const network=['TCP','UDP'].includes(String(seed?.network).toUpperCase())?String(seed.network).toUpperCase():'';
      const process=typeof seed?.process==='string'&&/^[\p{L}\p{N}_ .()+-]{1,120}$/u.test(seed.process)?seed.process:'';
      targets.value=(port&&host.includes(':')?'['+host+']':host)+(port?':'+port:'')+
        (network?' '+network:process?' -':'')+(process?' '+process:'');
    }
    reset();sheet.showModal();targets.focus({preventScroll:true});schedule('ruleLab');
  }
  function dismiss(restore=true){
    tips(false);stop();report=null;note='';fingerprint=null;choices='';selected='';filtered=false;
    const previous=origin;origin=null;
    if(sheet.open)sheet.close();
    targets.value='';draft.value='';profile.replaceChildren();profile.removeAttribute('title');name.removeAttribute('title');
    label(name,'');label(stats,'');label($('Count'),'');results.replaceChildren();
    if(restore&&previous?.isConnected)previous.focus({preventScroll:true});
    schedule('ruleLab');
  }
  function exampleOrClear(field,text){
    field.value=field.value.trim()?'':text;reset();field.focus({preventScroll:true});field.setSelectionRange(0,0);
  }
  for(const el of [targets,draft]){
    el.addEventListener('input',()=>reset());
    el.addEventListener('paste',e=>{
      const content=e.clipboardData?.getData('text/plain');
      if(content&&content.length+el.value.length-el.selectionEnd+el.selectionStart>el.maxLength){
        e.preventDefault();reset(el===draft?problems.draftSize:problems.size);
      }
    });
  }
  preview.onclick=()=>switchTo(false);compare.onclick=()=>switchTo(true);
  example.onclick=e=>{if(e.detail<2)exampleOrClear(targets,sample)};
  ruleExample.onclick=e=>{if(e.detail<2)exampleOrClear(draft,trial)};
  clear.onclick=()=>{targets.value='';draft.value='';reset();targets.focus({preventScroll:true})};
  profile.onchange=()=>{selected=profile.value;reset()};
  filter.onclick=()=>{filtered=!filtered;draw()};
  run.onclick=e=>{if(e.detail<2){if(pending)reset(problems.stop);else start()}};
  $('Close').onclick=()=>dismiss();
  $('Help').onclick=()=>tips($('Tips').hidden);
  const closeTips=e=>{
    if(!$('Tips').hidden&&!$('Help').contains(e.target)&&!$('Tips').contains(e.target))tips(false);
  };
  sheet.addEventListener('pointerdown',closeTips);sheet.addEventListener('focusin',closeTips);
  function escape(){if(!$('Tips').hidden)tips(false,true);else dismiss()}
  sheet.addEventListener('keydown',e=>{
    e.stopPropagation();
    if(e.isComposing||e.keyCode===229)return;
    if(e.key==='Escape'){e.preventDefault();if(!e.repeat)escape()}
    if(e.key==='Enter'&&e.ctrlKey&&!e.altKey&&!e.metaKey){e.preventDefault();if(!e.repeat){tips(false);start()}}
  });
  sheet.addEventListener('cancel',e=>{e.preventDefault();escape()});
  sheet.addEventListener('close',()=>{if(!sheet.open&&origin)dismiss(false)});
  sheet.addEventListener('click',e=>e.stopPropagation());
  return {open,sync,receive,available};
};
