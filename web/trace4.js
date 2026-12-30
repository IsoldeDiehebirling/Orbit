'use strict';

// In-memory view of the current engine's forwarding journal. No background
// reads, timers or exports. Only fixed labels and bounded numbers cross into UI.
window.OrbitTrace = (() => {
  const mounted = new WeakMap(), limit = 128;
  const outcomes = new Map([
    ['open',['已建立','转发通道已建立。要查看后续流量、进程和实际链路，可前往「连接」页。']],
    ['reject',['已拒绝','如果这次拒绝不符合预期，请核对当前配置中的分流规则和拒绝策略。']],
    ['timeout',['连接超时','检查当前网络和线路延迟。若超时集中在 UDP，请再核对出口的 UDP 支持。']],
    ['dns',['DNS 解析失败','检查本机网络和当前配置的 DNS 服务。若连续解析失败，请在「运行动态」中核对同一时段的网络状态。']],
    ['tls',['TLS 握手失败','核对系统时间、证书有效期及配置中的服务器名称。请保持证书校验开启。']],
    ['unreachable',['无法连接','先检查本机网络和线路可达性。若仅个别请求失败，目标服务也可能暂时不可用。']],
    ['unsupported',['暂不支持','核对当前配置使用的协议和传输方式是否受内置引擎支持。']],
    ['failed',['转发失败','仅凭这条记录无法确定原因。请对照同一时间的运行动态，查看其他协议是否也出现异常。']]
  ]);
  const protocols = new Map([
    ['direct','直连'],['http','HTTP'],['https','HTTPS'],['socks5','SOCKS5'],
    ['ss','Shadowsocks'],['trojan','Trojan'],['vless','VLESS'],['vmess','VMess'],
    ['anytls','AnyTLS'],['hysteria','Hysteria'],['hysteria2','Hysteria 2'],['tuic','TUIC']
  ]);
  const rules = new Set(['Domain','DomainSuffix','DomainKeyword','DomainWildcard','DomainRegex','GeoSite','GeoIP',
    'SrcGeoIP','IPCIDR','SrcIPCIDR','IPSuffix','SrcIPSuffix','DstPort','SrcPort','InPort','Network','ProcessName',
    'ProcessNameWildcard','ProcessNameRegex','Match','Global','Direct','AND','OR','NOT']);
  const glyphs = {
    activity:'M3 12h4l3-8 4 16 3-8h4', route:'M6 9a3 3 0 1 1 0-6 3 3 0 0 1 0 6Zm12 12a3 3 0 1 1 0-6 3 3 0 0 1 0 6ZM9 6h8a3 3 0 0 1 0 6H7a3 3 0 0 0 0 6h8',
    open:'M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0Zm-13 0 3 3 5-6',
    reject:'M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0ZM6 6l12 12',
    fault:'M12 3 2 20h20L12 3Zm0 6v5m0 3v.1',
    reset:'M4 10a8 8 0 1 1 1 7M4 4v6h6',
    refresh:'M3 11a9 9 0 0 1 16-5l2 3m0-6v6h-6M21 13a9 9 0 0 1-16 5l-2-3m0 6v-6h6',
    next:'m9 6 6 6-6 6',lock:'M5 10h14v11H5Zm3 0V7a4 4 0 0 1 8 0v3m-4 4v3',
    copy:'M9 9h12v12H9zM5 15H3V3h12v2'
  };
  const icon = key => {
    const svg = document.createElementNS('http://www.w3.org/2000/svg','svg');
    const shape = document.createElementNS(svg.namespaceURI,'path');
    shape.setAttribute('d',glyphs[key]);svg.append(shape);
    svg.setAttribute('viewBox','0 0 24 24');svg.setAttribute('aria-hidden','true');
    return svg;
  };
  const make = (tag,cls,...children) => {
    const el = document.createElement(tag);
    if (cls) el.className = cls;
    el.append(...children);
    return el;
  };
  const span = (value,cls='') => make('span',cls,value);
  const button = (cls,...children) => {
    const b = make('button',cls,...children);b.type = 'button';
    return b;
  };
  const select = (label,options) => {
    const field = make('select','',...options.map(([value,name])=>new Option(name,value)));
    field.setAttribute('aria-label',label);field.autocomplete='off';
    return field;
  };
  const bounded = (n,min,max) => Number.isSafeInteger(n) && n>=min && n<=max;
  const group = kind => kind==='open' || kind==='reject' ? kind : 'fault';
  const num = new Intl.NumberFormat('zh-CN');
  const pad = value => String(value).padStart(2,'0');
  function stamp(time,withDay=false) {
    const d = new Date(time);
    const day = withDay ? [d.getFullYear(),pad(d.getMonth()+1),pad(d.getDate())].join('-')+' ' : '';
    return day+[d.getHours(),d.getMinutes(),d.getSeconds()].map(pad).join(':');
  }

  function project(raw) {
    if (!raw || !outcomes.has(raw.kind) || (raw.network!=='tcp' && raw.network!=='udp') ||
        !bounded(raw.time,1,253402300799999) || !bounded(raw.count,1,9999) || !bounded(raw.duration,0,3600000)) return null;
    return {
      time:raw.time,kind:raw.kind,network:raw.network,count:raw.count,duration:raw.duration,
      protocol:protocols.has(raw.protocol)?raw.protocol:'',rule:rules.has(raw.rule)?raw.rule:''
    };
  }
  function summary(row) {
    const output = ['星轨 · 转发记录',stamp(row.time,true),outcomes.get(row.kind)[0],row.network.toUpperCase()];
    if (row.protocol) output.push('出口 '+protocols.get(row.protocol));
    if (row.rule) output.push((['Global','Direct'].includes(row.rule)?'模式 ':'规则 ')+row.rule);
    if (row.count>1) output.push('合并 '+row.count+' 次');
    output.push((row.count>1?'末次耗时 ':'耗时 ')+row.duration+' ms');
    return output.join(' ｜ ');
  }

  function attach(client) {
    const root = document.getElementById('logPage'),events = document.getElementById('events');
    if (!root || !root.contains(events)) return {sync(){},receive(){return false}};
    if (mounted.has(root)) return mounted.get(root);
    const drawer = root.closest('dialog');
    const live = make('div','tr4-live',...root.childNodes);
    live.id='traceRuntime';
    const panel = make('div','tr4-panel');
    panel.id='tracePanel';panel.hidden=true;
    const tabs = make('div','tr4-tabs');
    tabs.hidden=true;tabs.setAttribute('role','tablist');tabs.setAttribute('aria-label','监控记录分类');
    const headings = [live,panel].map((section,i)=>{
      const tab = button('tr4-tab',icon(i?'route':'activity'),span(i?'转发记录':'运行动态'));
      tab.id=i?'traceJournalTab':'traceLiveTab';
      tab.setAttribute('role','tab');tab.setAttribute('aria-controls',section.id);
      section.setAttribute('role','tabpanel');section.setAttribute('aria-labelledby',tab.id);
      tab.addEventListener('click',()=>choose(i===1));
      tabs.append(tab);
      return tab;
    });
    const stats = make('div','tr4-stats');
    stats.setAttribute('role','group');stats.setAttribute('aria-label','本次快照按次数统计，点击筛选');
    const cards = [['open','已建立'],['reject','已拒绝'],['fault','异常']].map(([key,name])=>{
      const value = make('strong','','—');
      const b = button('tr4-stat tr4-'+key,make('span','',icon(key),name),make('div','tr4-number',value,'次'));
      b.title = key==='fault'?'只看异常，已拒绝的记录单独统计':'只看'+name+'的记录';
      b.setAttribute('aria-controls','traceList');
      b.addEventListener('click',()=>{
        result.value = result.value===key ? '' : key;
        filter();
      });
      stats.append(b);
      return {key,value,b};
    });
    const result = select('按结果筛选',[['','全部结果'],['fault','全部异常'],...[...outcomes].map(([k,[name]])=>[k,name])]);
    const net = select('按传输协议筛选',[['','全部传输'],['tcp','TCP'],['udp','UDP']]);
    const out = select('按出口协议筛选',[['','全部出口'],...protocols,['none','未报告']]);
    const filters = [result,net,out];
    const reset = button('tr4-reset',icon('reset'));
    reset.title='重置筛选';reset.setAttribute('aria-label',reset.title);
    const toolbar = make('div','tr4-tools',...filters,reset);
    const status = span('','tr4-status');
    status.setAttribute('role','status');
    const refresh = button('tr4-refresh',icon('refresh'),span('刷新'));
    refresh.id='traceRefresh';refresh.setAttribute('aria-keyshortcuts','F5');refresh.title='读取最新转发记录 (F5)';
    const bar = make('div','tr4-bar',status,refresh);
    const list = make('ol','tr4-list');
    list.id='traceList';list.setAttribute('aria-label','转发记录，方向键移动，回车展开建议');
    const blank = make('div','tr4-empty');
    const scroll = make('div','tr4-scroll',list,blank);
    const foot = make('div','tr4-note',icon('lock'),span('仅显示本次运行最近 128 组脱敏记录。时间和耗时取末次值。'));
    panel.append(stats,toolbar,bar,scroll,foot);
    root.append(tabs,live,panel);

    let visible=false,epoch=null,selected=false,sequence=0,pending=0;
    let rows=[],shown=[],fetched=0,expanded=null,focused=0,error=false;
    function currentEpoch() {
      const s=client.state;
      if (!visible || document.hidden || root.closest('[hidden]') || (drawer && !drawer.open) ||
          s?.engine!=='native' || s.running!==true || s.parallel || s.testing ||
          !Number.isSafeInteger(s.epoch) || s.epoch<1) return 0;
      return s.epoch;
    }
    function current() {
      if (epoch && currentEpoch()===epoch) return true;
      sync(visible);
      return false;
    }
    function setTab(journal) {
      selected=journal;
      live.hidden=journal;panel.hidden=!journal;
      headings.forEach((tab,i)=>{
        const active = i===Number(journal);
        tab.tabIndex=active?0:-1;
        tab.setAttribute('aria-selected',String(active));
      });
    }
    function clearFilters() {
      for (const field of filters) {
        field.value='';
        field.classList.remove('tr4-filtered');
      }
    }
    function discard() {
      pending=0;fetched=0;error=false;
      rows=[];shown=[];expanded=null;focused=0;
      clearFilters();
      list.replaceChildren();blank.replaceChildren();scroll.scrollTop=0;
      status.textContent='';
      refresh.lastChild.textContent='刷新';
      for (const card of cards) {
        card.value.textContent='—';
        card.b.setAttribute('aria-pressed','false');
      }
      panel.removeAttribute('aria-busy');
      setTab(false);
    }
    function sync(isVisible) {
      visible=!!isVisible;
      const next=currentEpoch();
      if (epoch===next && root.classList.contains('tr4-ready')===!!next) return;
      const restore=panel.contains(document.activeElement)||tabs.contains(document.activeElement);
      discard();
      epoch=next;
      root.classList.toggle('tr4-ready',!!epoch);
      tabs.hidden=!epoch;
      live.scrollTop=0;
      if (epoch) {
        live.tabIndex=0;
        live.setAttribute('role','tabpanel');
        live.setAttribute('aria-labelledby',headings[0].id);
        if (restore) headings[0].focus({preventScroll:true});
      } else {
        live.removeAttribute('tabindex');
        live.removeAttribute('role');live.removeAttribute('aria-labelledby');
        if (restore && visible && drawer?.open) drawer.querySelector('#dismiss')?.focus({preventScroll:true});
      }
    }
    function choose(journal) {
      if (!current() || selected===journal) return;
      if (!journal) {discard();return}
      setTab(true);
      read();
    }
    function read() {
      if (!selected || !current()) return;
      if (scroll.contains(document.activeElement)) refresh.focus({preventScroll:true});
      // A deliberate retry supersedes a missing or slow reply without a timer.
      const requestId=++sequence;
      pending=requestId;
      fetched=0;error=false;rows=[];
      render();
      let sent=false;
      try {
        sent=client.send('trace',{requestId})!==false;
      } catch {}
      if (!sent && pending===requestId && current()) failed();
    }
    function failed() {
      pending=0;fetched=0;rows=[];error=true;
      render();
    }
    function receive(m) {
      if (m?.type!=='traceRows') return false;
      if (!selected || !current() || !pending || pending!==m.requestId || epoch!==m.epoch) return true;
      if (m.error || !Array.isArray(m.rows)) {failed();return true}
      const safe = m.rows.slice(0,limit).map(project).filter(Boolean);
      if (m.rows.length && !safe.length) {failed();return true}
      pending=0;error=false;fetched=Date.now();rows=safe;
      render();
      return true;
    }
    function filter() {
      if (!selected || !current() || !fetched) return;
      render();
    }
    function render() {
      expanded=null;focused=0;
      const totals = {open:0,reject:0,fault:0};
      for (const row of rows) totals[group(row.kind)]+=row.count;
      const filtered=filters.some(f=>!!f.value);
      shown=rows.filter(row=>
        (!result.value || (result.value==='fault'?group(row.kind)==='fault':result.value===row.kind)) &&
        (!net.value || net.value===row.network) &&
        (!out.value || out.value===(row.protocol||'none')));
      for (const {key,value,b} of cards) {
        value.textContent=fetched?num.format(totals[key]):'—';
        b.disabled=!rows.length;
        b.setAttribute('aria-pressed',String(result.value===key));
      }
      for (const field of filters) {
        field.disabled=!rows.length;
        field.classList.toggle('tr4-filtered',!!field.value);
      }
      reset.disabled=!filtered || !fetched;
      panel.setAttribute('aria-busy',String(!!pending));
      refresh.lastChild.textContent=pending?'重新读取':'刷新';
      status.textContent=pending?'正在读取本次转发记录':error?'读取失败，请重试':
        '读取于 '+stamp(fetched)+' · '+(filtered?'匹配 '+shown.length+' / ':'共 ')+rows.length+' 组';
      list.hidden=!shown.length;blank.hidden=!!shown.length;
      list.replaceChildren(...shown.map(entry));
      if (!shown.length) {
        const [title,hint] = pending?['正在读取','仅在打开此页或手动刷新时读取。']:
          error?['暂时无法读取','请检查内置引擎的运行状态，再点击刷新。']:
          filtered?['没有匹配的记录','请调整筛选条件，或重置筛选。']:
          ['暂无转发记录','有应用通过内置引擎建立连接后，点击刷新即可查看。'];
        blank.replaceChildren(icon(error?'fault':'route'),make('strong','',title),span(hint));
      }
      scroll.scrollTop=0;
    }
    function entry(row,i) {
      const tone=group(row.kind);
      const result=make('strong','tr4-result',outcomes.get(row.kind)[0]);
      if (row.count>1) result.append(span('×'+num.format(row.count),'tr4-count'));
      const time=make('time','',stamp(row.time));
      time.dateTime=new Date(row.time).toISOString();
      const metadata = [row.network.toUpperCase(),protocols.get(row.protocol),row.rule].filter(Boolean);
      const marks = make('span','tr4-meta',...metadata.map(s=>span(s)));
      const toggle=button('tr4-record',icon(tone),result,time,span(num.format(row.duration)+' ms','tr4-duration'),icon('next'),marks);
      toggle.tabIndex=i?-1:0;
      toggle.setAttribute('aria-label',summary(row)+'，查看建议');
      toggle.setAttribute('aria-expanded','false');
      const li=make('li','tr4-row tr4-'+tone,toggle);
      return li;
    }

    function collapse(restore=false) {
      if (!expanded) return;
      const {row,trigger,view}=expanded;
      expanded=null;
      trigger.setAttribute('aria-expanded','false');
      trigger.removeAttribute('aria-controls');
      row.classList.remove('tr4-expanded');
      view.remove();
      if (restore) trigger.focus({preventScroll:true});
    }
    function details(trigger) {
      if (!selected || !current()) return;
      const row=trigger.parentElement;
      const i=Array.prototype.indexOf.call(list.children,row);
      const item=shown[i];
      if (!item) return;
      if (expanded?.trigger===trigger) {collapse(true);return}
      collapse();
      let advice=outcomes.get(item.kind)[1];
      if (item.kind==='unsupported' && item.network==='udp')
        advice='请核对当前策略组是否允许 UDP，并确认出口协议支持 UDP 转发。';
      const date=stamp(item.time,true);
      const context=span(date+(item.count>1?' · 合并 '+num.format(item.count)+' 次':''));
      const copy=button('tr4-copy',icon('copy'),span('复制脱敏摘要'));
      const info=make('div','tr4-info',context,copy);
      const help=make('p','tr4-help',advice);
      const message=span('','tr4-feedback');
      message.setAttribute('role','status');
      const view=make('div','tr4-detail',help,info,message);
      view.id='traceAdvice';
      const detail=expanded={row,trigger,view};
      copy.addEventListener('click',async()=>{
        if (detail!==expanded || !selected || !current() || copy.hasAttribute('aria-busy')) return;
        const safe=summary(item);
        copy.setAttribute('aria-busy','true');
        copy.setAttribute('aria-disabled','true');
        message.classList.remove('tr4-manual');
        message.textContent='';
        const prior=view.querySelector('textarea');
        if (prior) prior.remove();
        try {
          await navigator.clipboard.writeText(safe);
          if (detail!==expanded || !current()) return;
          copy.lastChild.textContent='已复制';
          message.textContent='已复制单条脱敏摘要';
        } catch {
          if (detail!==expanded || !current()) return;
          const field=make('textarea','tr4-fallback');
          field.setAttribute('aria-label','可手动复制的脱敏摘要');
          field.rows=3;field.readOnly=true;field.spellcheck=false;field.value=safe;
          message.textContent='无法写入剪贴板。请按 Ctrl+C 复制下方摘要。';
          message.classList.add('tr4-manual');
          view.append(field);field.focus({preventScroll:true});field.select();
          field.scrollIntoView({block:'nearest',behavior:'instant'});
        } finally {
          if (detail===expanded) {
            copy.removeAttribute('aria-busy');
            copy.removeAttribute('aria-disabled');
          }
        }
      });
      row.classList.add('tr4-expanded');
      trigger.setAttribute('aria-expanded','true');
      trigger.setAttribute('aria-controls',view.id);
      row.append(view);
      row.scrollIntoView({block:'nearest',behavior:'instant'});
    }

    tabs.addEventListener('keydown',e=>{
      if (e.isComposing || e.ctrlKey || e.altKey || e.metaKey || !headings.includes(e.target)) return;
      const current=headings.indexOf(e.target);
      const i={ArrowLeft:1-current,ArrowRight:1-current,Home:0,End:1}[e.key];
      if (!Number.isInteger(i)) return;
      e.preventDefault();
      // Focus alone never reads a journal. Enter/Space activates the button.
      headings.forEach((t,j)=>{t.tabIndex=i===j?0:-1});
      headings[i].focus();
    });
    tabs.addEventListener('focusout',e=>{
      if (tabs.contains(e.relatedTarget)) return;
      headings.forEach((t,i)=>{t.tabIndex=i===Number(selected)?0:-1});
    });
    refresh.addEventListener('click',e=>{if (e.detail<=1) read()});
    for (const field of filters) field.addEventListener('change',filter);
    reset.addEventListener('click',()=>{
      clearFilters();filter();result.focus({preventScroll:true});
    });
    list.addEventListener('click',e=>{
      const trigger=e.target.closest('.tr4-record');
      if (trigger) details(trigger);
    });
    list.addEventListener('focusin',e=>{
      if (!e.target.matches('.tr4-record')) return;
      const i=Array.prototype.indexOf.call(list.children,e.target.parentElement);
      if (i<0 || i===focused) return;
      list.children[focused].firstChild.tabIndex=-1;
      e.target.tabIndex=0;
      focused=i;
    });
    (drawer||root).addEventListener('keydown',e=>{
      if (!selected || e.isComposing || e.defaultPrevented || e.altKey || e.metaKey || e.ctrlKey || e.shiftKey) return;
      if (e.key==='F5') {
        e.preventDefault();
        if (!e.repeat) read();
        return;
      }
      if (!list.contains(e.target)) return;
      if (e.key==='Escape' && expanded) {
        e.preventDefault();e.stopPropagation();collapse(true);return;
      }
      if (!e.target.matches('.tr4-record')) return;
      if (e.key==='ArrowRight' || e.key==='ArrowLeft') {
        e.preventDefault();
        if (e.key==='ArrowLeft') collapse(true);
        else if (expanded?.trigger!==e.target) details(e.target);
        return;
      }
      const step=Math.max(1,Math.floor(scroll.clientHeight/e.target.offsetHeight)-1);
      const last=shown.length-1;
      const i={ArrowUp:focused-1,ArrowDown:focused+1,Home:0,End:last,PageUp:focused-step,PageDown:focused+step}[e.key];
      if (!Number.isInteger(i)) return;
      e.preventDefault();collapse();
      const trigger=list.children[Math.min(last,Math.max(0,i))].firstChild;
      trigger.focus({preventScroll:true});
      trigger.scrollIntoView({block:'nearest',behavior:'instant'});
    });
    document.addEventListener('visibilitychange',()=>sync(visible));
    drawer?.addEventListener('close',()=>{if (!drawer.open) sync(false)});
    sync(false);
    const api={sync,receive};
    mounted.set(root,api);
    return api;
  }
  return {attach};
})();
