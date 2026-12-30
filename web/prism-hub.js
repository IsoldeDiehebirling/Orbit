'use strict';
// Control Center only reads the running page model. Choosing a tool always
// returns to its own controller, validation and confirmation flow.
window.PrismHub=function({root,model,make,btn,icon,label,metrics,available,notify}){
  const pref='orbit.prism.pinned-tools.6';
  const defaults=['ruleLab','appTraffic','lineCheck','profileCompare'];
  const groups=['全部','网络','规则','配置','系统'];
  // Names, actions and search terms are local constants. Search and pinned
  // preferences never include a profile name, node name or process name.
  const catalog=[
    ['ruleLab',2,'branches','violet','分流实验室','预演规则与草稿','模拟 路由 规则 命中 匹配 domain dns rule lab test'],
    ['appTraffic',1,'appgraph','teal','应用流量','按应用查看用量','程序 进程 用量 连接 app traffic tcp udp'],
    ['lineCheck',1,'signal','blue','线路优选','多轮对比稳定性','节点 延迟 测速 对比 测试 ping speed'],
    ['profileCompare',3,'compare','orange','配置对比','查看版本差异','订阅 对照 比较 更新 历史 回退 还原 compare diff'],
    ['center',1,'shield','blue','接管与诊断','迁移与限时试运行','系统代理 迁移 切换 clash windows 开始 试用'],
    ['diagnostics',1,'pulse','teal','智能诊断','检查线路与 DNS','自检 测试 连通性 dns 测试 检测 健康'],
    ['report',1,'note','violet','诊断摘要','查看或复制脱敏结果','分享 摘要 报告 核对 支持 隐私 诊断 状态'],
    ['independence',1,'popout','blue','独立运行检查','核对原代理与启动项','本机 状态 登录 应用 进程 clash verge mihomo 原代理 端口 检查'],
    ['repair',1,'repair','orange','网络恢复','恢复代理与清理缓存','还原 修复 恢复 dns 缓存 关闭 恢复 tun'],
    ['connections',1,'link','blue','实时连接','检查连接与进程','流量 切断 断开 tcp udp 域名 进程'],
    ['standby',1,'repeat','violet','备用线路','设置备用顺序与守护','自动切换 故障 转移 备线 保护 fallback'],
    ['ruleEdit',2,'switches','blue','可视化规则','编辑、重排本地规则','本地 规则 草稿 直连 拦截 编辑 匹配 rule'],
    ['editNetwork',2,'globe','teal','网络与规则','端口、DNS 与分流','代理 dns tun 例外 局域网 ipv6 端口 绕过'],
    ['profiles',2,'stack','violet','代理与策略组','选择策略与管理规则','规则 策略 自动 代理 延迟 组 测速 proxy policy'],
    ['routes',1,'plane','blue','全部线路','筛选、收藏或切换线路','节点 线路 收藏 搜索 地区 国家 换线'],
    ['subs',3,'stack','blue','订阅','管理订阅与更新','本地 文件 配置 更新 历史 订阅'],
    ['add',3,'plus','teal','添加配置','订阅地址、本地文件或粘贴','导入 添加 订阅 剪贴板 yaml 配置'],
    ['verge',3,'download','violet','从 Clash Verge 导入','预览后复制本机配置','导入 clash verge mihomo 迁移'],
    ['analytics',1,'gauge','violet','流量分析','历史用量与线路质量','流量 测速 分析 趋势 统计 用量'],
    ['log',4,'clock','teal','监控记录','查看运行事件','记录 日志 log 历史 事件'],
    ['softwareUpdate',4,'download','blue','软件更新','查看版本与更新来源','检查 版本 更新 新版 升级 update'],
    ['storage',4,'disk','teal','版本与存储','旧版、桌面入口与缓存','旧版 占用 清理 卸载 空间 桌面 版本 存储'],
    ['settings',4,'paint','violet','澄境外观','主题、地图与显示选项','外观 主题 深色 浅色 界面 颜色 起点'],
    ['preferences',4,'cog','slate','更多设置','启动、托盘与快捷键','设置 开机 自动 登录 热键 快捷键 隐私'],
    ['advanced',4,'gauge','blue','专业视图','打开完整的专业概览','仪表盘 专业模式 高级']
  ].map(([id,group,glyph,color,title,detail,tags])=>({id,group,glyph,color,title,detail,
    corpus:(title+' '+detail+' '+tags+' '+groups[group]).toLowerCase()}));
  const valid=new Set(catalog.map(o=>o.id));
  const normalize=v=>String(v||'').normalize('NFKC').toLowerCase().trim();
  let pins=defaults.slice();
  try{const saved=JSON.parse(localStorage.getItem(pref));
    if(Array.isArray(saved)&&saved.length<=6&&new Set(saved).size===saved.length&&saved.every(k=>valid.has(k)))pins=saved;
  }catch{}
  let page=null,refs=null,live=null,lastKey='',category=0,editing=false,stamp=0;
  const $=(s,n=page)=>n.querySelector(s);
  const svg=(g,size,cls='ph-icon')=>{
    const span=make('span',cls);span.setAttribute('aria-hidden','true');span.innerHTML=icon(g,size);return span;
  };
  function control(cls,title,act){
    const b=btn(cls,act,title);b.append(make('span','',title));return b;
  }
  function save(){
    try{localStorage.setItem(pref,JSON.stringify(pins))}
    catch{notify('常用工具仅在本次打开时有效。','warn')}
  }
  function clearSearch(keepFocus){
    refs.search.value='';category=0;refresh();
    if(keepFocus)refs.search.focus({preventScroll:true});
  }
  function mount(screen){
    page=make('div','pm-scroll ph-page');
    const content=make('div','ph-content'),banner=make('div','ph-banner'),primary=make('section','ph-surface ph-presence'),
      account=make('section','ph-surface ph-account');
    primary.setAttribute('aria-label','当前网络');
    primary.innerHTML='<div class="ph-orbit" aria-hidden="true"><i></i><i></i><i></i><b></b><span></span></div>'+
      '<div class="ph-tint"><span class="ph-lamp"></span><span class="ph-owner"></span></div>'+
      '<h3></h3><p class="ph-caption"></p><div class="ph-steps"></div>';
    const jump=control('ph-primary','接管与诊断','center'),alt=control('ph-quiet','独立运行检查','independence');
    jump.append(svg('chevron',13));$('.ph-steps',primary).append(jump,alt);
    const accountTop=make('div','ph-account-top'),accountName=make('span','ph-account-title','当前配置');
    const manage=control('ph-quiet ph-manage','管理','subs');manage.append(svg('chevron',13));
    accountTop.append(svg('stack',17),accountName,manage);
    const title=make('h3','ph-name'),info=make('p','ph-caption'),meta=make('div','ph-meta'),meter=make('progress','ph-meter'),
      used=make('span',''),due=make('span',''),foot=make('div','ph-bottom');
    meta.append(used,due);foot.append(meta,meter);account.append(accountTop,title,info,foot);
    banner.append(primary,account);
    const stats=make('section','ph-surface ph-stats');
    stats.setAttribute('aria-label','星轨内核概况');
    const cells=[['pulse','内核','activity'],['switches','分流模式','editNetwork'],['download','下载','activity'],['upload','上传','activity']].map(([g,n,a])=>{
      const b=btn('ph-cell',a),v=make('b'),unit=make('small'),desc=make('span','ph-cell-desc');
      desc.append(make('span','ph-tag',n),v,unit);b.append(svg(g,19),desc);stats.append(b);
      return {b,v,unit,n};
    });
    const favorites=make('section','ph-favorites'),head=make('div','ph-order'),organize=control('ph-quiet','自定'),
      reset=control('ph-quiet','恢复默认'),tiles=make('div','ph-tiles');
    const heading=make('h3','','常用工具'),hint=make('span','ph-hint');
    head.append(heading,hint,reset,organize);favorites.append(head,tiles);
    organize.onclick=()=>{editing=!editing;refresh()};
    reset.onclick=()=>{pins=defaults.slice();save();refresh();organize.focus()};
    const tools=make('section','ph-tools'),row=make('div','ph-order'),filters=make('div','ph-filters'),
      lookup=make('div','ph-search'),search=make('input'),clear=btn('ph-clear',null,'清空工具搜索');
    const subhead=make('h3','','工具箱');
    filters.setAttribute('role','group');filters.setAttribute('aria-label','工具分类');
    const tabs=groups.map((g,i)=>{
      const el=control('ph-filter',g);
      el.onclick=()=>{category=i;refresh()};filters.append(el);return el;
    });
    search.type='text';search.autocomplete='off';search.spellcheck=false;search.maxLength=60;search.placeholder='搜索工具';
    search.setAttribute('aria-label','搜索工具');search.setAttribute('aria-keyshortcuts','Control+f');
    clear.append(svg('close',12));clear.onclick=()=>clearSearch(true);
    lookup.append(svg('search',16),search,make('kbd','','Ctrl F'),clear);
    row.append(subhead,filters,lookup);
    const bucket=make('div','ph-surface ph-bucket'),empty=make('div','ph-nothing'),announce=make('span','ph-live');
    announce.setAttribute('role','status');announce.setAttribute('aria-live','polite');
    const resetFilter=control('ph-quiet','显示全部工具');resetFilter.onclick=()=>clearSearch(true);
    empty.append(svg('search',24),make('b','','没找到符合条件的工具'),resetFilter);
    tools.append(row,bucket,empty,announce);content.append(banner,stats,favorites,tools);
    page.append(content);screen.replaceChildren(page);
    refs={content,primary,jump,alt,title,info,meter,meta,used,due,manage,cells,accountName,organize,reset,
      favorites,tiles,hint,search,clear,tabs,bucket,empty,lookup,announce,tools};
    lastKey='';stamp=0;
    search.addEventListener('input',()=>{category=0;refresh()});
    page.addEventListener('click',ev=>{
      const local=ev.target.closest('button:not([data-act])');if(local)ev.stopPropagation();
    });
  }
  function owner(m){
    const s=m.s||{},t=s.trial||{};
    if(!m.s)return ['idle','当前状态','正在读取本机状态','请稍候'];
    if(m.parallel)return ['idle','并行窗口','仅查看界面','请回到主窗口管理网络与配置。'];
    if(s.runtimeMissing)return ['warning','本机状态','运行组件不完整','请检查程序目录及其配套文件。'];
    if(s.fault)return ['warning','本机状态','配置读取异常','请在代理页查看出错原因。'];
    if(t.phase==='review')return ['warning','试运行','恢复前需要核实','请检查原代理是否仍在运行。'];
    if(t.phase==='starting')return ['idle','试运行','正在检查线路','检查完成后再确认当前代理归属。'];
    if(s.lease==='conflict')return ['warning','系统代理','代理设置已变化','星轨会保留当前设置，等待你核对。'];
    if(s.lease==='recoverable')return ['warning','系统代理','有设置待恢复','检查原代理后再决定是否恢复。'];
    if(t.active&&s.lease==='owned')return ['good','系统代理','正在试运行','星轨正在接管，随时可以结束试用。'];
    if(s.lease==='owned')return m.running?
      ['good','系统代理','星轨已接管',s.tun?.active?'Windows 代理与 TUN 同时开启。':'Windows 系统代理正在使用星轨。']:
      ['warning','系统代理','内核运行状态待核对','请检查本机端口与恢复记录。'];
    if(s.lease==='external')return ['other','系统代理','其他代理生效',s.tun?.active?'星轨 TUN 已启用，系统代理由其他程序提供。':
      m.running?'星轨内核已启动，尚未接管 Windows。':'Windows 正在使用另一个代理。'];
    if(s.lease==='unsupported')return ['warning','系统代理','需要检查系统设置','可能有自动配置或设备管理策略。'];
    if(s.tun?.active)return ['good','本机网络','星轨 TUN 已开启',s.lease==='off'?'Windows 手动代理已关闭。':'系统代理状态待确认。'];
    if(m.locked)return ['idle','本机网络','代理库尚未打开','打开后即可查看本机配置。'];
    if(m.empty)return ['idle','本机网络','从一份配置开始','可导入本地文件或已有订阅。'];
    if(s.lease==='off')return ['idle','系统代理','系统代理已关闭',m.running?'本机端口已开启，应用可以单独使用。':'星轨内核未启动。'];
    return ['idle','系统代理','暂时无法确认','请在主窗口重新检查代理状态。'];
  }
  function bytes(v){
    const n=Math.min(5,Math.floor(Math.log2(Math.max(1,v))/10));
    return +(v/1024**n).toFixed(1)+' '+['B','KB','MB','GB','TB','PB'][n];
  }
  function validDate(v){
    return Number.isSafeInteger(v)&&v>0&&v<=8640000000000000;
  }
  function setText(el,txt){label(el,txt);if(el.title!==txt)el.title=txt}
  function renderSummary(m){
    const {primary,jump,alt,title,info,meter,used,due,manage,accountName,cells}=refs;
    const [tone,context,name,detail]=owner(m),s=m.s||{};
    if(primary.dataset.tone!==tone)primary.dataset.tone=tone;
    label($('.ph-owner'),context);setText($('h3',primary),name);setText($('.ph-caption',primary),detail);
    const canCheck=live.has('center');
    const fallback=m.parallel?'settings':m.locked?'library':m.empty?'subs':'settings';
    jump.dataset.act=canCheck?'center':fallback;
    const cta=canCheck?(s.trial?.active?'查看试运行':'接管与诊断'):
      fallback==='library'?'打开代理库':fallback==='subs'?'查看订阅':'查看设置';
    label(jump.firstChild,cta);jump.setAttribute('aria-label',cta);jump.disabled=!m.s||fallback==='library'&&!canCheck&&m.busy;
    alt.hidden=!live.has('independence');
    const p=m.parallel||m.locked||s.fault?null:m.profile;
    const active=!!p&&m.running&&p.id===s.profileId;
    label(accountName,active?'运行配置':p?'当前配置':'配置库');
    const meta=p?[p.remote?'订阅':'本地',Number.isInteger(p.count)?p.count+' 条线路':'',
      p.groupCount>0?p.groupCount+' 个策略组':''].filter(Boolean).join('  ·  '):'';
    setText(title,p?.name||(!m.s?'正在读取':m.parallel?'并行只读':s.fault?'配置待检查':m.locked?'未打开':m.empty?'尚无配置':'未选择配置'));
    setText(info,p?meta:m.parallel?'主窗口管理配置与线路':m.locked?'授权后查看加密保存的配置':m.empty?'添加订阅或导入现有配置':'从订阅中查看本机配置');
    manage.disabled=!!m.parallel||!m.s;
    const quota=p&&Number.isFinite(p.used)&&p.used>=0&&Number.isFinite(p.total)&&p.total>0;
    const expired=validDate(p?.expire)&&p.expire<=Date.now();
    meter.hidden=!quota;
    if(quota){
      meter.max=p.total;meter.value=Math.min(p.total,p.used);meter.dataset.low=p.used>=p.total*.9?'1':'0';
      meter.setAttribute('aria-label','流量已用 '+Math.round(p.used/p.total*100)+'%');
    }
    const left=quota?bytes(p.used)+' / '+bytes(p.total):p?.review?'变更待确认':p?.remote&&p.interval>0?
      '每 '+p.interval+' 小时更新':p?.versions?.length?'有 '+p.versions.length+' 个历史版本':
      p?.remote?'手动更新':p?'保存在本机':'';
    const right=expired?'已过期':validDate(p?.expire)?new Date(p.expire).toLocaleDateString('zh-CN')+' 到期':p?.review&&quota?'待检查':'';
    setText(used,left);setText(due,right);due.dataset.warn=expired||p?.review?'1':'0';
    const port=m.running&&!m.parallel&&Number.isInteger(s.port)&&s.port>0&&s.port<=65535?s.port:0;
    label(cells[0].v,m.parallel?'只读':port?'运行中':m.running||!m.s?'待核对':'未启动');
    label(cells[0].unit,port?'· '+port:'');
    label(cells[1].v,!m.running?'—':s.uncertain?'待核对':({global:'全局',rule:'规则',direct:'直连'})[s.mode]||'—');
    label(cells[1].unit,s.tun?.active?'TUN':'');
    cells[1].b.disabled=!live.has('editNetwork')||m.busy;
    cells[0].b.title=port?'星轨本机端口 '+port+'，查看网络活动':'查看网络活动';
    cells[1].b.title='网络与规则';
    tick(true);
  }
  function eligible(m,item){
    const s=m.s||{},normal=!!m.s&&!m.parallel&&!m.locked&&!s.runtimeMissing&&!s.fault;
    switch(item.id){
      case 'profileCompare':case 'appTraffic':case 'ruleLab':case 'lineCheck':
        return normal&&available(item.id,m);
      case 'diagnostics':case 'repair':case 'center':case 'report':
        return !!m.s&&!m.parallel&&!s.testing&&available('center');
      case 'independence':case 'storage':
        return !!m.s&&!m.parallel&&!s.testing&&available(item.id);
      case 'standby':return normal&&!!s.standby&&s.engine==='native'&&!s.testing;
      case 'softwareUpdate':return !!m.s&&!m.parallel&&!s.testing&&available(item.id);
      case 'ruleEdit':return normal&&available(item.id)&&!s.readOnly&&!s.testing&&!s.private&&s.engine==='native'&&typeof s.network?.rules==='string';
      case 'profiles':case 'editNetwork':case 'connections':case 'analytics':case 'add':return normal;
      case 'verge':return normal&&!s.testing;
      case 'routes':case 'subs':return !!m.s&&!m.parallel;
      default:return true;
    }
  }
  function restoreFocus(id,which){
    const node=$('[data-tool="'+id+'"] [data-control="'+which+'"]')||$('[data-tool="'+id+'"] .ph-launch');
    (node&&!node.disabled?node:refs.organize).focus({preventScroll:true});
  }
  function changePin(id,index){
    if(!editing||!live.has(id))return;
    const from=pins.indexOf(id),newPin=from<0;
    if(newPin&&pins.length>=6){notify('最多固定六个工具。请先移除一个。','warn');return}
    if(newPin)pins.push(id);
    else{
      pins.splice(from,1);
      if(index!=null)pins.splice(index,0,id);
    }
    save();refresh();
    const title=live.get(id).title;
    label(refs.announce,index!=null?title+' 已移动':title+(newPin?' 已加入常用工具':' 已移出常用工具'));
    restoreFocus(id,'pin');
  }
  function shiftPin(id,step){
    const list=pins.filter(p=>live.has(p)),i=list.indexOf(id),j=i+step;
    if(i>=0&&j>=0&&j<list.length)changePin(id,pins.indexOf(list[j]));
  }
  function tool(item,pinned,busy){
    const {id,title,detail,glyph,color}=item;
    const row=make('div',pinned?'ph-tool ph-pinned':'ph-tool');
    row.dataset.tool=id;row.dataset.color=color;
    const trigger=btn('ph-launch',id,title);trigger.dataset.control='launch';
    const copy=make('span','ph-tool-copy');copy.append(make('b','',title),make('small','',detail));
    trigger.append(svg(glyph,pinned?23:18,'ph-glyph'),copy);
    if(!pinned&&!editing)trigger.append(svg('chevron',14));
    trigger.title=title+' · '+detail;
    trigger.disabled=editing||busy&&['standby','editNetwork','add','verge','ruleEdit'].includes(id);
    if(trigger.disabled&&busy&&!editing)trigger.title='当前操作结束后可打开'+title;
    if(['ruleLab','profileCompare','appTraffic','lineCheck','storage','independence','center','diagnostics','repair','report'].includes(id))
      trigger.setAttribute('aria-haspopup','dialog');
    row.append(trigger);
    if(editing){
      const buttons=make('div','ph-edit-buttons');
      const adjust=(text,glyph,handler,control)=>{
        const button=btn('ph-pin',null,text);button.title=text;button.dataset.control=control;
        button.append(svg(glyph,15));button.onclick=handler;buttons.append(button);return button;
      };
      const active=pins.includes(id);
      if(pinned){
        const list=pins.filter(p=>live.has(p)),i=list.indexOf(id);
        adjust('前移'+title,'back',()=>shiftPin(id,-1),'back').disabled=i===0;
        adjust('后移'+title,'chevron',()=>shiftPin(id,1),'next').disabled=i===list.length-1;
      }
      const pin=adjust((active?'移出常用工具，':'加入常用工具，')+title,active?'close':'plus',()=>changePin(id),'pin');
      pin.dataset.remove=active?'1':'0';row.append(buttons);
    }
    return row;
  }
  function refresh(){
    if(!page?.isConnected)return;
    const {search,tabs,tiles,bucket,empty,reset,organize,hint,favorites,clear,lookup}=refs;
    const m=model(),term=normalize(search.value),words=term.split(/\s+/).filter(Boolean);
    const filtered=category!==0||!!term;
    const keys=pins.filter(p=>live.has(p));
    const signature=JSON.stringify([keys,Array.from(live.keys()),term,category,editing,!!m.busy]);
    if(signature===lastKey)return;
    lastKey=signature;
    const old=document.activeElement,focusId=old?.closest('.ph-tool')?.dataset.tool,focusControl=old?.dataset?.control;
    const top=page.scrollTop;
    tabs.forEach((el,i)=>el.setAttribute('aria-pressed',String(i===category)));
    lookup.dataset.active=term?'1':'0';clear.hidden=!search.value;
    reset.hidden=!editing;label(organize.firstChild,editing?'完成':'自定');
    organize.setAttribute('aria-label',editing?'完成自定':'自定常用工具');
    organize.setAttribute('aria-pressed',String(editing));page.dataset.editing=editing?'1':'0';
    label(hint,editing?pins.length+' / 6':keys.length?'':'点「自定」选择常用工具');
    favorites.hidden=filtered&&!editing;
    tiles.hidden=!keys.length;
    tiles.replaceChildren(...keys.map(id=>tool(live.get(id),true,m.busy)));
    const body=Array.from(live.values()).filter(item=>(filtered||!keys.includes(item.id))&&
      (!category||category===item.group)&&words.every(w=>item.corpus.includes(w)));
    bucket.replaceChildren(...body.map(item=>tool(item,false,m.busy)));
    empty.hidden=!!body.length;bucket.hidden=!body.length;
    label(refs.announce,filtered?'找到 '+body.length+' 个工具':'');
    page.scrollTop=top;
    if(focusId&&!old.isConnected)restoreFocus(focusId,focusControl);
  }
  function tick(force=false){
    if(!page?.isConnected)return;
    const now=Date.now();if(!force&&now>=stamp&&now-stamp<400)return;
    stamp=now;
    const rates=metrics.latest();
    for(let i=0;i<2;i++){
      const c=refs.cells[i+2],[v,u]=rates[i];
      label(c.v,v);label(c.unit,u);
      c.b.title=c.n+(v==='—'?'暂无样本':' '+v+' '+u)+'，查看网络活动';
    }
  }
  function sync(screen){
    const m=model();
    if(!page?.isConnected||page.parentElement!==screen)mount(screen);
    live=new Map(catalog.filter(t=>eligible(m,t)).map(t=>[t.id,t]));
    renderSummary(m);refresh();
  }
  function key(e){
    if(!page?.isConnected||e.altKey||e.metaKey||e.isComposing)return false;
    const {search,bucket}=refs;
    if(e.ctrlKey&&e.code==='KeyF'&&!e.shiftKey){
      search.focus();search.select();search.scrollIntoView({block:'center',behavior:'instant'});return true;
    }
    if(!e.ctrlKey&&!e.shiftKey&&e.key==='Escape'){
      if(search.value||category){clearSearch(true);return true}
      if(editing){editing=false;refresh();refs.organize.focus();return true}
      return false;
    }
    if(e.ctrlKey||e.shiftKey)return false;
    if((e.target===search||bucket.contains(e.target))&&['ArrowDown','ArrowUp','Enter'].includes(e.key)){
      const list=Array.from(bucket.querySelectorAll('.ph-launch:not(:disabled),.ph-pin:not(:disabled)'));
      if(e.key==='Enter'){
        if(e.target!==search)return false;
        if(!editing&&!e.repeat)list[0]?.click();
        return true;
      }
      const index=list.indexOf(e.target),next=index+(e.key==='ArrowDown'?1:-1);
      if(next<0||!list.length)search.focus();else list[Math.min(next,list.length-1)].focus();
      return true;
    }
    return false;
  }
  function leave(){
    if(page){page.remove();page=null}
    refs=live=null;category=0;editing=false;lastKey='';
  }
  // Keep the main and professional command menus on the same whitelist.
  // Entries can open panels, never run a test, save data or change a route.
  const searchIcons={ruleLab:'target',appTraffic:'bars',lineCheck:'signal',profileCompare:'compare',
    center:'shield',diagnostics:'target',report:'list',independence:'shield',repair:'undo',
    ruleEdit:'switch',softwareUpdate:'refresh',storage:'stack'};
  function commands(current,open){
    const items=[{id:'workspace:hub',group:'澄境',label:'控制中心',caption:'常用工具与网络状态',
      keywords:'工具箱 概览 控制中心 control center hub',icon:'center',run:()=>open('hub')}];
    for(const tool of catalog){
      if(!Object.hasOwn(searchIcons,tool.id)||!eligible(current,tool)||current.busy&&tool.id==='ruleEdit')continue;
      items.push({id:'workspace:'+tool.id,group:'控制中心',label:tool.title,caption:tool.detail,
        keywords:tool.corpus,icon:searchIcons[tool.id],run:()=>open(tool.id)});
    }
    return items;
  }
  return {sync,tick,key,leave,commands};
};
