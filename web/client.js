'use strict';
// The native process is the sole owner of profiles, routing state, and controller credentials.
const OrbitClient = (() => {
  const $=id=>document.getElementById(id), put=(id,s)=>{if($(id).textContent!==s)$(id).textContent=s};
  const el=(tag,cls,txt)=>{const o=document.createElement(tag);if(cls)o.className=cls;if(txt!==undefined)o.textContent=txt;return o};
  const icon=(name)=>{
    const s=document.createElementNS('http://www.w3.org/2000/svg','svg');
    const use=document.createElementNS(s.namespaceURI,'use');use.setAttribute('href','#ic-'+name);
    s.setAttribute('aria-hidden','true');s.append(use);return s;
  };
  const link=(id,action)=>$(id).onclick=action;
  const leaseCopy={owned:'由星轨管理',external:'已有其他代理',off:'系统代理关闭',unsupported:'自动配置或策略限制',conflict:'代理设置已变化',recoverable:'有待恢复的设置'};
  const retired=s=>s.lease==='owned'&&s.localRetired===true;
  const exitHint='本次停止内核、退出星轨或结束接管时，将关闭 Windows 手动代理，保留旧地址和例外列表。';
  const canRetire=s=>s.running&&s.lease==='owned'&&!s.localRetired&&!s.busy&&!s.testing&&!s.parallel&&!s.fault&&!s.uncertain&&
    !s.tun?.active&&!s.tun?.trialBusy&&!!s.profileId&&Number.isSafeInteger(s.epoch)&&
    typeof s.localExitTicket==='string'&&s.localExitTicket.length===32&&!/\s/.test(s.localExitTicket);
  const dns={system:'系统 DNS',alidns:'阿里 DNS',cloudflare:'Cloudflare DNS'};
  const modes={global:'全局',rule:'规则',direct:'直连'};
  const op={revokeSources:'正在撤销授权',archiveProxy:'正在核对旧备份',applyProfile:'正在校验配置',scanVerge:'正在读取配置清单',previewVerge:'正在核对迁移内容',saveVerge:'正在保存配置',tun:'正在核对虚拟网卡',closeConnections:'正在断开连接',policy:'正在切换策略',resolveSources:'正在读取节点源',start:'正在启动',stop:'正在停止',import:'正在读取配置',previewImport:'正在读取配置',commitImport:'正在保存',validate:'正在校验节点',refreshProfile:'正在更新',network:'正在校验设置',mode:'正在切换模式',pick:'正在切换节点'};
  const formatDate=n=>n>0?new Date(n).toLocaleString('zh-CN',{month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit',hour12:false}):'';
  const formatSize=n=>{let k=0;while(n>=1024&&k<4){n/=1024;k++}return Number(n.toFixed(1))+' '+['B','KB','MB','GB','TB'][k]};
  const caption=p=>(Number.isInteger(p.available)&&p.available!==p.count?p.available+'/'+p.count+' 个节点受支持':p.count+' 个节点')+'  ·  '+p.regions+' 个地区';
  const coverage=m=>{
    const lines=[];
    if(Number.isInteger(m.available))lines.push('内置引擎支持 '+m.available+' / '+m.count+' 个节点'+(m.available<m.count?'，可在节点列表查看受限原因。':'。'));
    if(m.policyReport)lines.push(m.policyReport);
    const r=m.routeInfo;
    if(r?.total)lines.push(r.usable?'含 '+r.total+' 条订阅规则，'+(m.impact?.providerSelected?'已在规则模式中选用。':'可在「网络与规则」中选择启用。'):'订阅规则不完整，暂不可启用。'+(r.warnings?.[0]||''));
    return lines.length?lines.join('\n')+'\n':'';
  };
  const regionName=code=>OrbitRegions[code]?.[0]||'其他';
  const stamp=val=>Number.isFinite(val)&&val>0?val+' ms':val===0?'未测通':'测速';
  const byName=new Intl.Collator('zh-CN',{numeric:true,sensitivity:'base'});

  return class OrbitClient {
    constructor({post,notify,record,navigate,origin,getOrigin,onSession,onProfile}){
      Object.assign(this,{post,notify,record,navigate,origin,getOrigin,onSession,onProfile});
      this.state=null;this.id='';this.serial=0;this.list=[];this.key='';this.filterKey='';
      this.delays=new Map();this.observedAt=new Map();this.tests=new Map();this.page='overview';this.visible=true;
      this.pinJob=null;this.nodeQuery='';this.composing=false;this.nodeResult=null;
      this.nextExpiry=0;this.lastObservation=0;
      this.connections=new OrbitConnections($('connectionsPage'),{privacyChanged:enabled=>post({type:'trayPrivacy',enabled}),request:()=>{
        this.connRequest=++this.serial;
        this.send('connections',{requestId:this.connRequest});
      },close:body=>{
        const s=this.state;
        if(!this.visible||this.page!=='connections'||s?.parallel||s?.testing||!s?.running||s.busy)return false;
        this.connRequest=0;const requestId=++this.serial;
        this.send('closeConnections',{...body,requestId,id:s.profileId});return requestId;
      }});
      this.dialog=$('clientDialog');
      this.groups=[];
      this.policies=new OrbitPolicies({apply:path=>this.usePolicy(path)});
      this.resizer=new ResizeObserver(()=>this.pageNodes(true));
      this.resizer.observe($('clNodeList'));
      this.wire();
      this.transfer=window.OrbitTransfer?.attach(this);
      this.tun=window.OrbitTun?.attach(this);
      this.native=window.OrbitNative?.attach(this);
      this.proxyWatch=window.OrbitProxyWatch?.attach(this);
      this.standby=window.OrbitStandby?.attach(this);
      this.routeBook=window.OrbitRouteBook?.attach(this);
      this.ruleLink=window.OrbitRuleLink?.attach(this);
      this.ruleMerge=window.OrbitRuleMerge?.attach(this);
      this.processRules=window.OrbitProcessRules?.attach(this);
      this.ruleEdit=window.PrismRuleEdit?.attach(this);
      this.vault=window.OrbitVault?.attach(this);
    }
    get idle(){return this.state&&!this.state.running}
    get private(){return !!this.connections?.private}
    get active(){return this.state?.running&&this.id===this.state.profileId}
    get inFlight(){return this._inFlight||''}
    set inFlight(value){
      this._inFlight=value;
      this.dialog.toggleAttribute('data-working',!!value);
      $('clAccept').setAttribute('aria-busy',String(!!value));
    }
    get profile(){return this.state?.profiles.find(p=>p.id===this.id)}
    refreshLabel(p){
      if(!p?.remote||!p.refresh)return null;
      const r=p.refresh,next=r.nextAt>0?formatDate(r.nextAt):'',at=r.at>0?formatDate(r.at):'';
      const warn=['review','failed','retry'].includes(r.status);
      const text={updated:'已更新',unchanged:'内容未变',review:'已保留旧版，请手动检查',failed:'更新失败，已保留旧版',
        retry:(r.failures>1?'连续 '+r.failures+' 次更新失败':'更新失败')+'，已保留旧版'}[r.status]||'';
      const parts=[text&&!warn&&at?at+' '+text:text];
      if(next&&p.interval&&r.status!=='review')parts.push((r.status==='retry'?'最早重试 ':'下次检查 ')+next);
      const label=parts.filter(Boolean).join(' · ');
      return label?{label,warn}:null;
    }
    discardDnsPreview(){
      clearTimeout(this.dnsTimer);this.dnsPending=null;this.dnsReview=null;
      $('dnsPreview').disabled=false;$('dnsPatterns').hidden=$('dnsMerge').hidden=true;
      put('dnsPatterns','');put('dnsReport','');
    }
    dnsAvailable(){
      const s=this.state;
      return !!(this.localCheck&&this.visible&&!document.hidden&&this.dialog.open&&this.panel==='clSettings'&&
        $('dnsFilterPanel').open&&!$('dnsFilterPanel').hidden&&!$('dnsImport').hidden&&!this.private&&s&&
        !s.private&&!s.libraryClosed&&!s.testing&&!s.parallel&&!s.fault&&!s.runtimeMissing&&!s.busy&&!this.inFlight);
    }
    requestDnsPreview(){
      if(!this.dnsAvailable()||this.dnsPending)return;
      this.discardDnsPreview();
      const ticket=++this.serial;
      this.dnsPending={ticket,epoch:this.state.epoch};$('dnsPreview').disabled=true;
      put('dnsReport','正在读取本机 Clash Verge 的 DNS 例外…');
      this.dnsTimer=setTimeout(()=>{
        if(this.dnsPending?.ticket!==ticket)return;
        this.discardDnsPreview();put('dnsReport','读取超时，草稿保持原样。');
      },8000);
      this.post({type:'dnsPreview',action:'preview',ticket,confirmed:true});
    }
    dnsPreviewResult(m){
      const pending=this.dnsPending;
      if(!pending||m.ticket!==pending.ticket)return;
      this.discardDnsPreview();
      if(!this.dnsAvailable()||pending.epoch!==this.state.epoch)return;
      const r=m.state;
      if(m.error||!r){put('dnsReport','未能读取当前运行配置。也可以手动填写，现有名单不变。');return}
      const why={missing:'当前配置没有 DNS 例外。',disabled:'当前配置未显式开启 DNS。',unsupported:'当前配置的 DNS 模式、格式或大小不支持导入。',empty:'没有可合并的公开域名例外。'};
      if(r.status!=='ok'){put('dnsReport',why[r.status]||'无法读取 DNS 例外。');return}
      if(!Array.isArray(r.patterns)||!r.patterns.length||r.patterns.length>128||
        ![r.total,r.skipped,r.duplicates].every(n=>Number.isInteger(n)&&n>=0&&n<=128)||
        r.patterns.length+r.duplicates+r.skipped!==r.total||r.patterns.join('\n').length>4096||
        !r.patterns.every(v=>typeof v==='string'&&v.length<=255&&v.includes('.')&&/^[a-z0-9+*.-]+$/.test(v))){
        put('dnsReport','预览数据无效，已保留原名单。');return;
      }
      this.dnsReview={patterns:r.patterns.slice(),epoch:pending.epoch};
      const desc=['共 '+r.total+' 条','可合并 '+r.patterns.length+' 条',r.skipped?'未支持 '+r.skipped+' 条':'',r.duplicates?'重复 '+r.duplicates+' 条':''].filter(Boolean);
      put('dnsReport',desc.join('，')+'。仅预览，合并后仍需保存。');
      put('dnsPatterns',r.patterns.join('\n'));$('dnsPatterns').hidden=$('dnsMerge').hidden=false;
    }
    mergeDns(){
      const preview=this.dnsReview;
      if(!preview||!this.dnsAvailable()||preview.epoch!==this.state.epoch){this.discardDnsPreview();return}
      const f=$('clientDnsFilter'),raw=f.value,existing=new Set(raw.split('\n').map(v=>v.trim().toLowerCase().replace(/\.$/,'')).filter(v=>v&&!v.startsWith('#')));
      const fresh=preview.patterns.filter(v=>!existing.has(v));
      if(!fresh.length){this.discardDnsPreview();put('dnsReport','草稿已包含这些例外。');return}
      const value=raw+(raw&&!raw.endsWith('\n')?'\n':'')+fresh.join('\n');
      if(value.length>4096||fresh.length+existing.size>128){put('dnsReport','合并会超过限制。请先精简草稿，或手动挑选上方条目。');return}
      f.value=value;this.discardDnsPreview();this.dnsFilterInfo();
      put('dnsReport','已添加 '+fresh.length+' 条到草稿。点「保存设置」后才会写入星轨。');
      f.focus({preventScroll:true});f.scrollTop=f.scrollHeight;
    }
    dnsFilterInfo(){
      const value=$('clientDnsFilter').value,enabled=$('clientDns').value!=='system';
      const total=value.split(/\r?\n/).filter(x=>x.trim()&&!x.trim().startsWith('#')).length;
      put('dnsFilterCount',(total?total+' 条':'未配置')+(total&&!enabled?' · 未生效':''));
      put('dnsFilterState',(enabled?'匹配的域名尽量返回真实地址，仍按原有规则分流。':'跟随系统时仅保存名单。选择上方任一加密 DNS 后启用。')+
        '仅用于星轨 TUN，保存后下次启动内核生效。');
    }
    get choice(){return this.active?this.state.selected:this.profile?.selected||''}
    // A fresh clientState selects the running profile or the saved default.
    // Nothing about a different selection, a search or a test is serialized.
    canReopenProfiles(){
      const s=this.state,root=$('profilesPage'),p=this.profile;
      if(this.page!=='profiles'||root.hidden||s?.engine!=='native'||s.parallel||s.runtimeMissing||s.libraryClosed||
        s.fault||s.uncertain||s.pending||s.changedProfile||s.busy||s.operation||s.private||this.private||
        !Number.isSafeInteger(s.epoch)||s.epoch<0||s.status!==(s.running?'running':'stopped')||
        this.inFlight||this.callback||this.panel||this.reading||this.review||this.sourceDraft||this.previewRequest||
        this.nodeRequest||this.listError||this.connRequest||this.pinJob||this.tests.size||this.nodeResult||
        this.delays.size||this.observedAt.size||this.scrolling||this.composing||this.nodeQuery||
        $('quickFilter').value||$('quickRegion').value||$('quickSort').value!=='source'||$('testSite').value!=='cloudflare')return false;
      if(s.profiles.length){
        const initial=s.running?s.profileId:s.profiles.find(item=>item.id===s.preferred)?.id||s.profiles[0].id;
        if(!p||!initial||this.id!==initial||this.key!==p.id+'|'+p.updated+'|'+s.epoch+'|'+this.active||
          !this.list.length||this.list.length!==p.count||this.filtered.length!==this.list.length)return false;
      }else if(s.running||this.id||this.list.length)return false;
      if(root.contains(document.activeElement)||document.getSelection()?.isCollapsed!==true||
        root.querySelector('[open],[aria-expanded=true],[aria-busy=true],textarea,[contenteditable],input:not(#quickFilter),select:not(#quickRegion,#quickSort,#testSite)'))return false;
      // Node rows are virtualized. Include nested scrolling in narrow windows.
      if(root.scrollTop||root.scrollLeft)return false;
      for(const element of root.querySelectorAll('*'))if(element.scrollTop||element.scrollLeft)return false;
      return true;
    }
    send(action,body={}){
      // The parallel window has no profile controller. Its separately consented
      // observer is the only bridge that can request proxy information.
      if(!this.state?.parallel)this.post({type:'client',action,epoch:this.state?.epoch??-1,...body});
    }
    wire(){
      link('clRoute',()=>{if(this.groups.length&&!this.state?.busy)this.policies.open({...this.policyModel(),focusGroup:this.active?this.state.defaultTarget:''})});
      link('browseRoutes',()=>{if(this.routeProfile)this.routeBook?.open(this.routeProfile)});
      link('ruleGroup',()=>{if(this.probedGroup)this.routeGroup(this.probedGroup)});
      link('profilesNav',()=>this.navigate('profiles'));link('connectionsNav',()=>this.navigate('connections'));
      link('launchSample',()=>this.example());link('emptySample',()=>this.example());
      link('launchProfiles',()=>this.navigate('profiles'));link('launchProxy',()=>this.proxyAction());
      link('launchNetwork',()=>this.settings());link('launchOrigin',()=>this.origin());
      link('launchMain',()=>this.state?.libraryClosed?this.library():this.state?.runtimeMissing?this.example():this.profile?this.power():this.add());
      link('openLibrary',()=>this.library());
      link('launchAlt',()=>this.profile?this.navigate('profiles'):this.transfer?this.transfer.open():this.add('verge'));
      link('leaseStatus',()=>this.navigate('profiles'));
      link('powerToggle',()=>this.power());link('editNetwork',()=>this.settings());
      $('clientDnsFilter').addEventListener('input',()=>this.dnsFilterInfo());
      link('dnsPreview',()=>this.requestDnsPreview());link('dnsMerge',()=>this.mergeDns());
      $('dnsFilterPanel').addEventListener('toggle',()=>{if(!$('dnsFilterPanel').open)this.discardDnsPreview()});
      $('clientDns').addEventListener('change',()=>this.dnsFilterInfo());
      link('systemProxy',()=>this.proxyAction());link('manageProfile',()=>this.manage());
      link('addProfile',()=>this.add());link('emptyAdd',()=>this.add());link('emptyVerge',()=>this.transfer?this.transfer.open():this.add('verge'));
      link('useVergeFile',()=>this.chooseVerge($('importName').value));
      link('applyProfile',()=>this.applyProfile());
      link('refreshWorkers',()=>{
        const s=this.state;
        if(!s?.running||s.busy||s.uncertain||!this.active||!s.worker?.refresh)return;
        this.ask('重新解析节点地址？','适合切换网络后线路失效或组件意外停止的情况。星轨会按当前内核的 DNS 设置重新查询节点服务器地址，并保留本机端口、节点选择和系统代理状态。','刷新地址','refreshWorkers',{id:s.profileId});
      });
      link('refreshProfile',()=>this.checkVersion(false));
      link('repairRules',()=>{
        const p=this.profile;
        if(!p||this.editId!==p.id||this.editRevision!==p.revision||this.private||
           p.external||p.useProvider||!p.routeInfo?.total||p.routeInfo.usable||this.state.testing)return;
        this.checkVersion(false,null,true);
      });
      link('previousProfile',()=>{
        const p=this.profile;
        if(!p||p.id!==this.editId||p.revision!==this.editRevision)return this.error('配置已更新，请重新打开管理窗口。');
        if(p.versions?.length>1&&this.vault?.openHistory){this.close();this.vault.openHistory();return}
        this.checkVersion(true);
      });
      for(const b of document.querySelectorAll('[data-client-mode]'))b.onclick=()=>this.changeMode(b.dataset.clientMode);
      for(const b of document.querySelectorAll('[data-source]'))b.onclick=()=>this.importTab(b.dataset.source);
      // Work only with text pasted into this visible field. Never inspect the clipboard in the background.
      const address=$('importUrl');
      const editingUrl=()=>this.dialog.open&&this.panel==='clImport'&&this.source==='remote'&&!this.inFlight&&!address.disabled;
      address.addEventListener('paste',e=>{
        if(!editingUrl()||e.defaultPrevented||!e.clipboardData)return;
        const text=e.clipboardData.getData('text/plain');
        // Password inputs otherwise join lines and silently truncate long addresses.
        const remaining=address.maxLength-address.value.length+(address.selectionEnd-address.selectionStart);
        if(!/[\r\n]/.test(text)&&text.length<=remaining)return;
        e.preventDefault();
        const value=text.trim();
        if(!value||/[\r\n]/.test(value)||value.length>remaining){
          this.error(value.length>remaining?'订阅地址过长，请检查链接是否完整。':'请只粘贴一个订阅地址。多条节点请用「粘贴配置」。','importUrl');
          // The old address is masked. Don't submit it if the replacement failed.
          address.select();$('clAccept').disabled=true;return;
        }
        address.setRangeText(value,address.selectionStart,address.selectionEnd,'end');this.error('');
      });
      address.addEventListener('keydown',e=>{
        if(e.key!=='Enter'||e.defaultPrevented||e.isComposing||e.keyCode===229||e.repeat||
          e.ctrlKey||e.altKey||e.metaKey||e.shiftKey||!editingUrl()||document.hidden||!this.visible||
          !this.state||this.state.busy||this.state.parallel||this.state.libraryClosed||this.state.fault||this.state.runtimeMissing)return;
        e.preventDefault();$('clAccept').click();
      });
      link('revokeSources',()=>{
        const p=this.profile;
        if(!p?.sourceCount||p.id!==this.editId||p.revision!==this.editRevision)return this.error('配置已更新，请重新打开管理窗口。');
        this.ask('撤销外部来源授权？','“'+p.name+'”将暂停定时更新。星轨会保留现有节点、规则与主订阅，以后检查更新时再向你确认外部来源。','撤销授权','revokeSources',{id:p.id,revision:p.revision},true);
      });
      link('deleteProfile',()=>{
        const p=this.profile;if(!p||this.active)return;
        this.ask('移除这份配置？','将删除星轨中“'+p.name+'”的副本、订阅地址和全部本机版本。原文件和 Clash Verge 的配置会保留。','移除副本','remove',{id:p.id},true);
      });
      link('clClose',()=>this.close());link('clCancel',()=>this.close());
      const option=el('button'),copy=el('span');
      option.type='button';option.id='clRetireLocal';option.hidden=true;
      copy.append(el('b','','退出时停用旧代理'),el('small','','保持当前连接，下一步确认 · 仅本次接管'));
      option.append(copy,icon('right'));option.onclick=()=>this.confirmLocalExit();
      $('clConfirm').append(option);
      link('skipPrev',()=>this.skipRows(this.skipOffset-10));link('skipNext',()=>this.skipRows(this.skipOffset+10));
      $('skipPage').onchange=()=>this.skipRows(Number($('skipPage').value));
      link('clAccept',()=>this.submit());link('previewRule',()=>this.preview());
      const join=el('button','cl-cta','添加并连接');join.id='clJoin';join.type='button';join.hidden=true;
      join.onclick=()=>{if(!join.hidden&&!join.disabled)this.submit(true)};$('clAccept').after(join);
      $('previewHost').onkeydown=e=>{if(e.key==='Enter'){e.preventDefault();this.preview()}};
      for(const id of ['previewHost','clientRules','ruleProcess','rulePort','ruleNetwork','clientRoutes']){
        $(id).oninput=()=>{this.previewRequest=0;this.probedGroup='';$('ruleGroup').hidden=true;put('ruleOutput','');if(id==='clientRoutes')this.routeDescription();this.ruleLink?.probe(null)};
      }
      this.dialog.oncancel=e=>{e.preventDefault();this.close()};
      this.dialog.addEventListener('input',event=>{
        if(event.target.getAttribute('aria-invalid')==='true'&&!this.inFlight)this.error('');
      });
      this.dialog.addEventListener('close',()=>{if(!this.dialog.open)this.erase()});
      const filter=$('quickFilter'),view=$('clNodeList'),clear=el('button','cl-clear'),find=icon('search');
      clear.id='quickClear';clear.type='button';clear.hidden=true;clear.title='清空搜索  Esc';
      clear.setAttribute('aria-label','清空搜索');clear.append(icon('close'));
      filter.before(find);filter.after(clear);
      filter.setAttribute('aria-controls',view.id);filter.setAttribute('aria-keyshortcuts','Control+f');
      filter.title='搜索节点、地区或协议  Ctrl+F · ↑ ↓ 浏览结果';view.tabIndex=-1;
      $('clHint').setAttribute('role','status');$('clVisibleCount').setAttribute('aria-live','polite');
      const apply=()=>{
        if(this.nodeQuery===filter.value)return;
        this.nodeQuery=filter.value;clear.hidden=!this.nodeQuery;this.drawNodes(true);
      };
      filter.addEventListener('compositionstart',()=>{this.composing=true});
      filter.addEventListener('compositionend',()=>{this.composing=false;apply()});
      filter.oninput=e=>{if(!this.composing&&!e.isComposing)apply()};
      clear.onclick=()=>this.clearSearch();
      $('quickRegion').onchange=$('quickSort').onchange=$('testSite').onchange=()=>this.drawNodes(true);
      link('quickLocate',()=>this.locate());
      view.onscroll=()=>{
        if(this.scrolling)return;
        this.scrolling=requestAnimationFrame(()=>{this.scrolling=0;this.pageNodes()});
      };
      view.addEventListener('pointerdown',e=>{
        const button=e.target.closest('.cl-node button');
        if(button&&e.isPrimary&&e.button===0)button.intent=this.nodeIntent(button);
      },{capture:true,passive:true});
      view.addEventListener('click',e=>this.nodeAction(e));
      view.addEventListener('keydown',event=>this.moveNodeFocus(event));
      view.addEventListener('keyup',e=>{
        if(e.key===' '&&e.target.matches('.cl-node button')&&e.target.spaceIntent!==this.nodeIntent(e.target))e.preventDefault();
      });
      filter.addEventListener('keydown',event=>{
        if(this.composing||event.isComposing||event.keyCode===229){event.stopPropagation();return}
        this.moveNodeFocus(event);
      });
      document.addEventListener('keydown',e=>{
        if(this.dialog.open||e.defaultPrevented||e.isComposing||e.keyCode===229||!this.visible||this.page!=='profiles'||!this.profile||document.querySelector('dialog[open]'))return;
        if(e.ctrlKey&&e.code==='KeyF'&&!e.altKey&&!e.shiftKey&&!e.metaKey){e.preventDefault();filter.focus();filter.select()}
        else if(e.key==='Escape'&&(filter.value||$('quickRegion').value)){e.preventDefault();this.clearSearch(!filter.value)}
      });
    }
    clearSearch(all=false){
      const filter=$('quickFilter');
      this.composing=false;filter.value=this.nodeQuery='';$('quickClear').hidden=true;
      if(all){
        $('quickRegion').value='';
        if(['udp','available','blocked'].includes($('quickSort').value))$('quickSort').value='source';
      }
      this.drawNodes(true);filter.focus({preventScroll:true});
      OrbitMotion.change(filter.previousElementSibling);
    }
    visibility(page,visible){
      if(this.callback?.localExit&&(!visible||page!==this.page))this.close();
      this.page=page;this.visible=visible;
      this.transfer?.sync();this.tun?.sync();this.native?.sync();this.routeBook?.sync();this.vault?.sync();
      this.ruleLink?.sync();this.ruleMerge?.sync();this.ruleEdit?.sync();
      this.standby?.sync();this.processRules?.sync();this.scores?.sync();
      if(this.policies.dialog.open&&(!visible||(this.policies.view?.demo?page!==this.demoPage:page!=='profiles')))this.policies.close();
      const show=page==='connections'&&visible;
      if(!show)this.connRequest=0;
      this.connections.setVisible(show);
      if(!visible){
        if(this.dialog.open&&(this.panel==='clImport'||this.panel==='clChanges'||this.panel==='clSources'||this.panel==='clStart'||this.callback?.action==='commitImport'))this.close();
        return;
      }
      if(page==='profiles'){this.loadNodes();this.drawNodes(false)}
      if(page==='overview'&&this.idle)putOrigin(this);
      function putOrigin(c){$('launchOrigin').querySelector('span').textContent='起点  ·  '+c.getOrigin()}
    }
    receive(m){
      if(m.type==='clashExitResult'){this.exitResult(m);return true}
      if(this.standby?.receive(m)||this.processRules?.receive(m))return true;
      if(this.ruleMerge?.receive(m))return true;
      if(this.ruleLink?.receive(m))return true;
      if(this.transfer?.receive(m)||this.tun?.receive(m)||this.native?.receive(m)||this.routeBook?.receive(m)||this.vault?.receive(m))return true;
      switch(m.type){
        case 'dnsPreviewResult':this.dnsPreviewResult(m);return true;
        case 'clientNavigate':
          if(['connections','profiles'].includes(m.page)){this.close();this.navigate(m.page)}return true;
        case 'trayPrivacy':
          // A re-created WebView inherits the active native shield. Restoration
          // can only hide information, never opt the user out of privacy mode.
          if(m.enabled===true&&!this.connections.private)this.connections.shield.click();
          return true;
        case 'clientState':this.update(m.state);return true;
        case 'clientSources':{
          const owner=m.update?this.review:this.reading;
          if(!this.dialog.open||!this.visible||this.panel!==(m.update?'clChanges':'clImport')||!owner||
            m.requestId!==owner.requestId||owner.epoch!==this.state.epoch||m.update&&(owner.id!==m.id||owner.rollback)){
            if(m.ticket)this.send('discard',{ticket:m.ticket});return true;
          }
          this.showSources(m);return true;
        }
        case 'clientChanges':
          if(!this.dialog.open||!(this.panel==='clChanges'||this.panel==='clSources'&&this.sourceDraft?.update&&this.inFlight==='resolveSources')||!this.review||this.review.id!==m.id||
             this.review.requestId!==m.requestId||this.review.rollback!==m.rollback||this.review.epoch!==this.state.epoch){
            this.send('discard',{ticket:m.ticket});return true;
          }
          this.resetSources();this.showChanges(m);return true;
        case 'clientPreview':
          if(!this.dialog.open||!(this.panel==='clImport'||this.panel==='clSources'&&!this.sourceDraft?.update&&this.inFlight==='resolveSources')||!this.visible||!this.reading||
             m.requestId!==this.reading.requestId||this.reading.epoch!==this.state.epoch){
            if(m.ticket)this.send('discard',{ticket:m.ticket});return true;
          }
          this.resetSources();this.showImport(m);
          return true;
        case 'clientResult':
          if(m.action==='takeover'&&this.takeoverRequest){
            const request=this.takeoverRequest;
            if(m.requestId!==request.requestId)return true;
            this.takeoverRequest=null;
            put('clCancel','取消');put('clAccept','确认接管');
            if(request.stopping&&this.inFlight==='takeover'){
              this.inFlight='';this.close();
              const stopped=!m.ok&&m.message==='已取消本次接管。';
              this.record(m.message);
              this.notify(m.message,m.ok?'ok':stopped?'':'error');
              if(!m.ok&&!stopped)this.banner(m.message,true);
              return true;
            }
          }
          if(m.action==='closeConnections'){
            if(this.connections.completeClose(m)){this.record(m.message);this.notify(m.message,m.ok?'ok':'error')}
            return true;
          }
          if(m.action==='pin'){
            const job=this.pinJob;
            if(!job||job.requestId!==m.requestId||job.id!==m.id)return true;
            this.pinJob=null;
            const visible=this.page==='profiles'&&this.visible;
            if(visible)this.drawNodes(false);
            if(visible&&this.id===job.id){
              const button=Array.from($('clNodeList').querySelectorAll('.cl-pin')).find(b=>b.dataset.name===job.node);
              if(button&&m.ok)OrbitMotion.star(button,job.pinned);
              else if(button)OrbitMotion.accent(button,'red');
            }
            this.record(m.message);
            if(!this.dialog.open)this.notify(m.message,m.ok?'ok':'error');
            return true;
          }
          if(m.action==='resolveSources'){
            if(!m.ok&&this.inFlight==='resolveSources'&&this.panel==='clSources'&&
               (this.reading||this.review)?.requestId===m.requestId){
              this.inFlight='';this.reading=this.review=null;
              put('sourceStatus','没有保存任何更改。请关闭此窗，重新预览配置。');
              this.error(m.message);this.showSkips(m.reasons,true);
              $('clAccept').disabled=true;put('clAccept','需重新预览');
              this.record(m.message);
            }
            return true;
          }
          if(m.action==='previewImport'||m.action==='import'){
            if(!this.reading||this.reading.requestId!==m.requestId||this.panel!=='clImport'||!this.dialog.open)return true;
            // A successful response posted its clientPreview first. Never navigate or persist on 'import'.
            if(m.ok)return true;
            this.reading=null;this.inFlight='';this.importBusy(false);
            put('clAccept',this.source==='verge'?'预览当前节点':'校验并预览');
            this.error(m.cancelled?'':m.message);
            this.showSkips(m.reasons,true);
            if(!m.cancelled)this.record(m.message);
            return true;
          }
          if(m.action==='commitImport'&&this.callback?.requestId&&m.requestId!==this.callback.requestId)return true;
          if(m.ok&&m.action==='commitImport'){
            const join=this.callback?.join;
            this.id=m.id;this.key='';
            const home=this.firstRun&&this.dialog.open&&this.inFlight==='commitImport'&&
              !this.state.running&&this.state.profiles?.some(p=>p.id===m.id);
            this.navigate(home?'overview':'profiles');this.draw();
            if(home){
              m={...m,message:'已添加。点击线路名可切换节点。'};
              if(join&&join.ticket===m.id&&join.requestId===m.requestId){
                const profile=this.profile;
                m={...m,message:'订阅已添加。'};
                // The host emits its new profile list before the commit receipt.
                // Do not carry a launch intent into another dialog, session or revision.
                queueMicrotask(()=>this.firstConnect?.start(join,profile));
              }
            }
          }
          const switched=m.ok&&m.action==='pick'&&this.dialog.open&&this.inFlight==='pick'&&
            this.callback?.action==='pick'&&this.callback.fields?.confirmed?this.callback.fields:null;
          if(this.dialog.open&&this.inFlight===m.action){
            const next=m.ok&&m.action==='archiveProxy'?this.callback?.afterArchive:null;
            this.inFlight='';
            if(m.action==='commitImport'&&this.callback){this.callback.join=null;$('clJoin').disabled=false;}
            if(m.ok||m.action==='retireLocal')this.close();else{
              this.error(m.message);
              if(m.action==='takeover'&&this.handoff){
                this.handoff.failed=true;this.drawHandoff();
              }
            }
            if(next)queueMicrotask(next);
            if(!m.ok&&this.panel==='clChanges'){
              if(m.action!=='commitChanges')put('changeSummary','没有保存任何更改。');
              if(m.reasons?.length)this.showSkips(m.reasons,true);
              this.review=null;$('clAccept').disabled=true;
            }
          }
          this.record(m.message);
          if(!this.dialog.open&&m.action!=='scheduled'){
            const undo=switched&&this.pickUndo?.(switched,m);
            if(undo)this.notify(m.message,'ok',undo);else this.notify(m.message,m.ok?'ok':'error');
          }
          if(!m.ok&&m.action!=='pick')this.banner(m.message,true);
          return true;
        case 'clientNodes':
          if(this.nodeRequest&&m.id===this.id&&m.requestId===this.nodeRequest){
            this.nodeRequest=0;
            this.list=m.nodes||[];this.listError=m.error;this.groups=m.groups||[];this.drawPolicies();
            this.updateRegions();this.drawNodes(true);this.ruleLink?.sync();
          }return true;
        case 'connectionRows':
          if(m.epoch===this.state?.epoch&&m.requestId&&m.requestId===this.connRequest){
            this.connRequest=0;this.connections.accept(m.rows||[],m.error||'',m.manage);
          }return true;
        case 'rulePreview':
          if(m.requestId>0&&m.requestId===this.previewRequest&&this.dialog.open&&this.panel==='clSettings'){
            const a=m.reply;
            this.previewRequest=0;
            if(this.private||this.state?.private){
              this.probedGroup='';$('ruleGroup').hidden=true;this.ruleLink?.probe(null);
              put('ruleOutput','隐私模式已隐藏匹配条件与出口。');return true;
            }
            $('ruleOutput').dataset.maybe=String(a?.certain===false);
            const policy=a?.subscription||a?.action!=='PROXY'&&a?.action!=='ORBIT';
            const labels=new Map([['DIRECT','直连'],['REJECT','拒绝'],['REJECT-DROP','丢弃']]);
            put('ruleOutput',m.error||(!a?'未匹配':a.match+'  →  '+(a.certain===false?'待确认':!policy?'走代理':labels.get(a.action)||a.action||'未匹配')));
            this.probedGroup=!m.error&&a?.certain&&policy&&this.groups.some(g=>g.name===a.action)?a.action:'';
            $('ruleGroup').hidden=!this.probedGroup||this.private;
            $('ruleOutput').classList.toggle('is-error',!!m.error);
            this.ruleLink?.probe(!m.error&&a?.certain&&a.subscription?a.action:null);
            OrbitMotion.change($('ruleOutput'));
          }return true;
        case 'nodeTest':{
          const job=this.tests.get(m.requestId);
          if(job&&m.epoch===this.state?.epoch&&job.id===this.state.profileId){
            // Native errors carry only requestId and epoch. Never consume a mismatched reply.
            if(['node','site','id'].some(k=>(!m.error||m[k]!==undefined)&&m[k]!==job[k]))return true;
            this.tests.delete(m.requestId);
            const valid=Number.isSafeInteger(m.delay)&&m.delay>=0&&m.delay<=65535;
            if(m.error){
              if(m.targetFailed===true)this.saveDelay(job.key,0);
              this.notify(m.error,'error');
            }
            else if(valid)this.saveDelay(job.key,m.delay);
            const visible=this.page==='profiles'&&this.visible&&job.id===this.id&&job.site===$('testSite').value;
            if(visible&&(valid||m.error))this.nodeResult={...job,error:m.error||''};
            this.drawNodes(false);
            if(visible&&(valid||m.error)){
              const target=Array.from($('clNodeList').querySelectorAll('.cl-test')).find(b=>b.dataset.name===job.node);
              if(target)OrbitMotion.accent(target,!m.error&&m.delay>0?'mint':'red');
            }
          }
          return true;
        }
      }
      return false;
    }
    update(state){
      const last=this.state;
      if(!state||state.epoch<(last?.epoch??0)||
          (state.epoch===last?.epoch&&Number.isSafeInteger(state.sequence)&&Number.isSafeInteger(last?.sequence)&&state.sequence<=last.sequence))return;
      const changed=!last||last.epoch!==state.epoch||last.running!==state.running||last.profileId!==state.profileId;
      this.state=state;
      const joining=this.callback?.join;
      if(joining&&(!this.firstConnect?.available(state)||joining.mode!==state.mode||joining.epoch!==state.epoch))this.callback.join=null;
      this.proxyWatch?.sync();
      this.standby?.sync();this.processRules?.sync();this.ruleEdit?.sync();
      if(this.dialog.open&&!this.inFlight){
        if(this.handoff)this.drawHandoff(true);
        if(this.callback?.localExit)this.checkLocalExit();
        else if(last&&['restore','stop'].includes(this.callback?.action)&&retired(last)!==retired(state))this.close();
      }
      if(!!state.parallel!==!!last?.parallel||!!state.runtimeMissing!==!!last?.runtimeMissing||
        !!state.testing!==!!last?.testing)this.parallelView(!!state.parallel);
      if(changed){
        this.connRequest=0;this.tests.clear();this.delays.clear();this.observedAt.clear();this.pinJob=null;this.key='';this.list=[];this.nodeRequest=0;
        this.filtered=[];this.nodeResult=null;this.nextExpiry=this.lastObservation=0;
        this.groups=[];if(this.policies.dialog.open)this.policies.close();
        if((this.panel==='clStart'||this.panel==='clSources'||this.panel==='clConfirm'||this.panel==='clChanges'||this.panel==='clInspect'||this.reading)&&this.dialog.open)this.close();
        if(state.running)this.id=state.profileId;
      }
      if(!this.profile)this.id=state.profiles.find(p=>p.id===state.preferred)?.id||state.profiles[0]?.id||'';
      document.body.classList.toggle('client-idle',!state.running);
      document.body.classList.add('has-client');
      $('launchHero').hidden=$('launchStatusBar').hidden=state.running;
      $('leaseStatus').hidden=false;
      if(changed)this.onSession(state);
      this.connections.update(state);
      this.draw();
      this.visibility(this.page,this.visible);
    }
    parallelView(on){
      document.body.toggleAttribute('data-parallel',on);
      // Keep the existing consent buttons and their event handlers. The first
      // action on both screens should also be first in keyboard order.
      const observe=$('launchObserver'),example=$('launchMain'),entry=$('emptyObserver'),stars=$('launchStars');
      const host=on||!!this.state.runtimeMissing;
      observe.className=host?'primary':'secondary';
      example.className=host?'launch-location':'primary';
      stars.className=host?(this.state.testing?'primary':'secondary'):'launch-location';
      entry.className=on?'cl-cta':'cl-link';
      if(host){
        $('launchAlt').before(observe,stars);
        $('launchOrigin').after(example);
      }else{
        $('launchAlt').before(example);
        $('launchOrigin').after(stars);
        $('launchAlt').after(observe);
      }
      if(on){
        if(document.querySelector('.cl-parallel-guide'))return;
        $('emptySample').before(entry);
        const guide=el('div','cl-parallel-guide');
        guide.append(el('h2','','查看节点与流量'),el('p','','允许后仅读取 Clash Verge 的运行状态。\n结束监控或隐藏星轨，本次授权即结束。'));
        $('emptyControls').before(guide);
        $('footRight').append(el('span','cl-parallel-note','地图起点和外观单独保存'));
      }else{
        $('emptySample').after(entry);
        document.querySelector('.cl-parallel-guide')?.remove();
        document.querySelector('.cl-parallel-note')?.remove();
      }
    }
    banner(msg,bad=false){
      $('clientBanner').hidden=!msg;$('clientBanner').classList.toggle('is-error',bad);
      put('clientBanner',msg||'');
    }
    draw(){
      const s=this.state;if(!s)return;
      this.vault?.sync();
      const parallel=!!s.parallel,p=this.profile,working=s.busy;
      const lease=parallel?'并行只读 · 未读取系统代理':leaseCopy[s.lease]||'状态待确认';
      const disabled=parallel||working||!!s.fault,verge=s.testing||disabled;
      const recovery=s.lease==='recoverable'||s.lease==='conflict';
      const current=s.profiles.find(item=>item.id===s.profileId);
      if(!s.fault&&!s.libraryClosed&&!s.runtimeMissing)this.onProfile(current||p,s.profiles);
      const isOther=s.running&&!this.active;
      const checking=!!working&&s.operation==='takeover';
      const status=parallel?'并行只读':checking?(s.mode==='global'?'正在验证当前线路':'正在检查本机端口'):s.operation==='retireLocal'?'正在核对退出设置':op[s.operation]||(s.running?'127.0.0.1:'+s.port:s.engine==='native'?'星轨内置 · 就绪':'内核已停止');
      put('coreState',status);$('coreState').classList.toggle('cl-on',s.running);
      put('leaseStatus',lease);$('leaseStatus').classList.toggle('cl-on',s.lease==='owned');
      if(!s.running){
        const welcome=s.runtimeMissing||s.libraryClosed;
        put('launchStatus',parallel?'并行只读':s.libraryClosed?(s.operation==='openLibrary'?'正在核对本机组件':'本机模式 · 配置库未打开'):s.runtimeMissing?(s.testing?'主程序 · 离线体验':'地图 · 离线体验与只读监控'):s.fault?'配置读取异常':op[s.operation]||(s.engine==='native'?'星轨内置引擎 · 就绪':'独立内核待启动'));
        $('launchSample').hidden=!!p||!!s.runtimeMissing;
        $('launchStars').hidden=!welcome;
        $('launchStars').disabled=!!working;
        $('launchObserver').hidden=!welcome||!!s.testing;
        $('idleObserver').hidden=!!welcome||!!s.testing;
        $('launchObserver').disabled=$('idleObserver').disabled=!!working;
        for(const id of ['launchNetwork','launchProfiles','launchProxy'])$(id).hidden=!!welcome;
        for(const id of ['hostMap','hostInsights','hostShortcuts'])$(id).hidden=!welcome;
        if(welcome&&recovery){$('launchProxy').hidden=false;$('hostShortcuts').hidden=true}
        put('launchTitle',parallel?'在地球上看节点':s.libraryClosed?'选择你的航线':s.runtimeMissing?'在地球上看节点':p?p.name:'接入你的线路');
        $('launchTitle').title=p?.name||'';
        const description=parallel?'原窗口不受影响，本窗口不读取代理库。\n授权后可查看 Clash Verge 节点和流量。':
          s.libraryClosed?'在星轨里管理代理，或查看现有线路。\n当前未读取订阅，系统代理保持原样。':
          s.runtimeMissing?'在星图上选择起点，对照线路，回看流量。\n'+(s.testing?'当前为离线测试，使用示例数据。':'经你允许后，只读查看 Clash Verge 节点和流量。'):s.fault||
          (p?caption(p)+(p.groupCount?'  ·  '+p.groupCount+' 个策略组':'')+'\n启动线路  ·  '+p.selected:'添加订阅，或从 Clash Verge 选一份配置。\n保留常用策略组，独立选线、测速和查看连接。');
        put('launchDescription',description);
        $('launchMain').replaceChildren(icon(s.libraryClosed?'stack':p?'signal':'switch'),s.libraryClosed?'打开代理库':s.runtimeMissing?'离线体验策略组':p?'启动内核':'添加订阅或文件');
        $('launchAlt').replaceChildren(p?'管理代理':'从 Clash Verge 导入',icon('right'));
        $('launchMain').disabled=s.libraryClosed?working:s.runtimeMissing?false:disabled||p?.available===0;
        $('launchMain').title=p?.available===0?'此配置暂无支持的节点，请在代理页查看原因。':'';
        $('launchAlt').hidden=!!welcome;
        $('launchAlt').disabled=p?false:verge;
        $('launchNetwork').disabled=!!welcome;
        put('launchCount',welcome?'未打开':s.profiles.length?s.profiles.length+' 份配置':'待添加');
        put('launchLease',lease);put('launchRules',s.runtimeMissing?'离线体验':modes[s.mode]+'模式  ·  '+dns[s.network.dns]);
        $('launchOrigin').querySelector('span').textContent='起点  ·  '+this.getOrigin();
      }
      put('powerToggle',s.running?'停止内核':'启动内核');
      $('powerToggle').disabled=disabled||(!s.running&&(!p||!p.count||p.available===0));
      $('powerToggle').classList.toggle('cl-stop',s.running);
      const timed=!!s.trial?.active||s.trial?.phase==='review'||s.trial?.phase==='starting';
      const control={owned:timed?'结束试运行':retired(s)?'关闭系统代理':'恢复原代理',recoverable:'恢复上次设置',unsupported:'系统代理受限',conflict:'检查系统代理'}[s.lease]||'接管系统代理';
      $('systemProxy').replaceChildren(icon('shield'),checking?'接管前检查':control);
      $('systemProxy').setAttribute('aria-busy',String(checking));
      $('systemProxy').disabled=parallel||s.testing||((working||s.uncertain)&&s.lease!=='owned')||(!s.running&&['external','off'].includes(s.lease));
      $('systemProxy').title=checking?'正在核对线路和系统设置，尚未切换代理。':s.testing?'测试环境禁用系统操作':retired(s)?exitHint:
        canRetire(s)?'恢复原代理，或选择退出时停用旧代理':recovery?lease:s.running?lease:'启动内核后可手动接管系统代理';
      $('systemProxy').classList.toggle('cl-on',s.lease==='owned');
      for(const b of document.querySelectorAll('[data-client-mode]')){
        b.setAttribute('aria-pressed',!s.uncertain&&b.dataset.clientMode===s.mode);b.disabled=disabled||!!s.uncertain||timed;
        if(timed)b.title='试运行期间保留当前分流模式，请先结束试运行或转为正式使用。';
        else if(b.title.startsWith('试运行期间'))b.removeAttribute('title');
      }
      $('editNetwork').disabled=$('addProfile').disabled=$('emptyAdd').disabled=disabled;
      $('emptyVerge').disabled=verge;$('useVergeFile').disabled=verge||!!this.reading;
      if((this.panel==='clInspect'||this.panel==='clStart')&&!this.inFlight)$('clAccept').disabled=disabled;
      if(this.panel==='clInspect'&&!$('clJoin').hidden)$('clJoin').disabled=!!(disabled||this.inFlight||!this.joinReady());
      if(this.panel==='clSources'&&(this.reading||this.review))this.sourceStatus();
      $('emptyVerge').hidden=!!s.testing;
      document.querySelector('[data-source=verge]').hidden=!!s.testing;
      const worker=s.worker,refreshing=s.operation==='refreshWorkers'||worker?.phase==='recovering';
      const workerWarning=worker?.available&&['paused','attention','retry','recovering'].includes(worker.phase)?worker.detail:'';
      const refresh=$('refreshWorkers');
      refresh.hidden=!(s.running&&this.active&&worker?.available);
      refresh.disabled=!!(disabled||s.uncertain||!worker?.refresh||refreshing);
      refresh.setAttribute('aria-busy',String(refreshing));
      refresh.querySelector('span').textContent=refreshing?'正在刷新':worker?.phase==='attention'?'重试连接组件':'刷新节点地址';
      refresh.title=!worker?.refresh&&worker?.detail?worker.detail:'更换网络后重新解析节点服务器地址';
      const banner=s.lease==='recoverable'?'上次接管未正常结束。请核对后恢复系统代理。':
        s.lease==='conflict'?(s.archiveTicket?'外部代理已更改。可点“检查系统代理”保留现状并归档旧备份。':'检测到外部设置更改，星轨不会覆盖。请检查 Windows 代理设置。'):
        s.fault||workerWarning||(
        p?.available===0?'这份配置中的节点暂不支持。悬停在节点上可查看原因。':
        s.uncertain?'正在重新读取内核状态，请稍后再切换线路。':
        s.deferredUpdates>0?s.deferredUpdates+' 份订阅已到更新时间，关闭 TUN 后自动检查。':
        isOther?'正在运行“'+current?.name+'”。'+(s.engine==='native'?'可先预选节点，再切换配置。':'切换配置前请先停止当前内核。'):
        s.pending?(s.engine==='native'?'新设置已保存，点「立即应用」切换到最新版本。':'新版配置已保存，当前会话继续使用原设置。停止并重新启动后生效。'):retired(s)?exitHint:'');
      this.banner(parallel?'':recovery?banner:s.runtimeMissing?'未安装独立内核，配置库保持关闭。可体验示例线路和地图。':s.libraryClosed?'':banner,!!(s.fault&&!s.runtimeMissing&&!s.libraryClosed)||s.lease==='conflict');
      put('profileCount',s.runtimeMissing||s.libraryClosed?'—':String(s.profiles.length));
      $('emptyImport').hidden=!!s.runtimeMissing||!!s.libraryClosed;
      $('libraryWelcome').hidden=!s.libraryClosed;
      $('openLibrary').disabled=parallel||!!working;
      $('emptyControls').hidden=parallel||!s.runtimeMissing;
      $('emptySample').className=s.runtimeMissing&&!parallel?'cl-cta':'cl-link';
      $('emptyObserver').hidden=!!s.testing||!!s.running;
      $('emptyObserver').disabled=!!working;
      $('quickSort').querySelector('[value=pinned]').hidden=s.pinsSupported!==true;
      if(s.pinsSupported!==true&&$('quickSort').value==='pinned')$('quickSort').value='source';
      const focused=$('profileList').contains(document.activeElement)?document.activeElement.dataset.id:'';
      const items=s.profiles.map(item=>{
        const b=el('button','cl-library-item');b.setAttribute('aria-pressed',item.id===this.id);
        b.dataset.id=item.id;
        const head=el('div');head.append(el('strong','',item.name));b.title=item.name;
        if(item.id===s.profileId)head.append(el('span','cl-running','运行中'));
        b.append(head,el('p','',(item.remote?'订阅':'本地')+'  ·  '+(Number.isInteger(item.available)&&item.available!==item.count?item.available+'/'+item.count+' 受支持':item.count+' 个节点')));
        if(item.total>0&&item.used>=0){
          const progress=el('progress');progress.max=item.total;progress.value=Math.min(item.total,item.used);
          progress.setAttribute('aria-label','已用流量');b.append(progress,el('p','',formatSize(item.used)+' / '+formatSize(item.total)));
        }
        const refresh=this.refreshLabel(item);
        if(refresh?.warn)b.append(el('p',item.review?'cl-on':'is-error',refresh.label));
        else if(item.review)b.append(el('p','cl-on','待确认 · 请检查更新'));
        else if(item.retryAfter>Date.now())b.append(el('p','is-error','更新失败 · 已保留旧版'));
        b.onclick=()=>{if(this.id===item.id)return;this.id=item.id;this.draw();OrbitMotion.change($('profileName'))};
        return b;
      });
      $('profileList').replaceChildren(...(items.length?items:[el('p','cl-placeholder',s.runtimeMissing||s.libraryClosed?'未打开配置库':'还没有保存的配置')]));
      if(focused)items.find(item=>item.dataset.id===focused)?.focus({preventScroll:true});
      $('clEmpty').hidden=!!p;$('clDetail').hidden=!p;
      if(!p){this.key='';this.list=[];this.groups=[];this.filtered=[];this.nodeRequest=0;this.nodeResult=null;this.updateRegions();$('clNodeList').replaceChildren();this.drawPolicies();return}
      put('profileName',p.name);$('profileName').title=p.name;
      const report=this.refreshLabel(p);
      $('refreshInfo').hidden=!report;$('refreshInfo').dataset.tone=report?.warn?'wait':'ok';put('refreshInfo',report?.label||'');
      put('profileTimeInfo',(p.remote?'订阅更新':'本地导入')+'  ·  '+formatDate(p.updated)+(p.remote?(p.review?'  ·  等待手动检查':p.interval?'  ·  每 '+p.interval+' 小时':'  ·  手动更新'):''));
      $('applyProfile').hidden=s.engine!=='native'||!s.running||(!isOther&&!s.pending);
      $('applyProfile').disabled=!!(disabled||s.uncertain||!p.count||p.available===0);
      put('applyProfile',isOther?'切换配置':'立即应用');
      $('refreshProfile').hidden=!p.remote;$('refreshProfile').disabled=$('manageProfile').disabled=disabled;
      const tags=[caption(p)];
      if(p.useProvider)tags.push('订阅分流');
      else if(p.routeInfo?.usable)tags.push('可用订阅规则');
      if(p.skipped)tags.push('已跳过 '+p.skipped+' 项');
      if(p.expire>0)tags.push(formatDate(p.expire)+(p.expire<Date.now()?' 已过期':' 到期'));
      if(this.active&&s.changedProfile)tags.push('正在显示运行版节点');
      else if(!p.groupCount)tags.push((this.active?(s.mode==='direct'?'预选':'当前'):'启动')+'  ·  '+this.choice);
      put('profileDetails',tags.join('    /    '));$('profileDetails').title=tags.join('    /    ');
      $('testSite').disabled=!this.active;
      this.loadNodes();this.drawPolicies();this.drawNodes(false);
    }
    loadNodes(forRules=false){
      const p=this.profile;
      if(!p||this.page!=='profiles'&&!forRules||!this.visible)return;
      const key=p.id+'|'+p.updated+'|'+this.state.epoch+'|'+this.active;
      if(this.key===key)return;
      this.key=key;this.list=[];this.filtered=[];this.groups=[];this.listError='';this.nodeResult=null;
      this.composing=false;$('quickFilter').value=this.nodeQuery='';$('quickClear').hidden=true;
      this.updateRegions();this.drawPolicies();
      this.nodeRequest=++this.serial;
      this.send('nodes',{id:p.id,requestId:this.nodeRequest});
    }
    updateRegions(){
      this.filterKey='';this.searchIndex=null;
      const codes=[...new Set(this.list.map(r=>r.code))].sort((a,b)=>byName.compare(regionName(a),regionName(b)));
      $('quickRegion').replaceChildren(new Option('全部地区',''),...codes.map(k=>new Option(regionName(k),k)));
    }
    drawNodes(reset,locate){
      if(this.page!=='profiles'||!this.profile||!this.visible)return;
      this.expireReadings(false);
      const q=this.nodeQuery.normalize('NFKC').toLowerCase().trim(),region=$('quickRegion').value,sort=$('quickSort').value;
      const pins=this.profile.pins||[],site=$('testSite'),view=$('clNodeList');
      const key=JSON.stringify([q,region,sort,site.value,sort==='pinned'?pins:null,this.scores?.version(sort)]);
      if(key!==this.filterKey){
        this.filterKey=key;
        const terms=q.split(/\s+/).filter(Boolean);
        if(q&&!this.searchIndex)this.searchIndex=this.list.map(n=>[n.name,n.protocol,n.transport,n.transport==='WebSocket'?'ws':'',n.code,regionName(n.code),n.udp?'TCP UDP':n.available===false?'':'TCP'].join(' ').normalize('NFKC').toLowerCase());
        const filtered=this.list.filter((n,i)=>(sort!=='available'||n.available!==false)&&(sort!=='blocked'||n.available===false)&&(sort!=='udp'||(n.available!==false&&n.udp===true))&&(!region||n.code===region)&&(!q||terms.every(t=>this.searchIndex[i].includes(t))));
        if(sort==='name')filtered.sort((a,b)=>byName.compare(a.name,b.name));
        if(sort==='pinned'){
          const rank=new Map(pins.map((n,i)=>[n,i]));
          filtered.sort((a,b)=>(rank.get(a.name)??6)-(rank.get(b.name)??6));
        }
        if(sort==='latency'){
          const rank=n=>{const v=this.delays.get(this.testKey(n));return v>0?v:v===0?Infinity:Number.MAX_SAFE_INTEGER};
          filtered.sort((a,b)=>rank(a)-rank(b));
        }
        this.scores?.order(filtered,sort);
        this.filtered=filtered;
      }
      if(view.getAttribute('aria-busy')!==String(!!this.nodeRequest))view.setAttribute('aria-busy',String(!!this.nodeRequest));
      const unavailable=!this.groups.length&&(!this.list.length||!this.choice);
      if($('quickLocate').disabled!==unavailable)$('quickLocate').disabled=unavailable;
      put('clVisibleCount',this.filtered.length+' / '+this.list.length+' 个节点'+(this.state.pinsSupported===true?'  ·  托盘 '+pins.length+'/6':''));
      if(reset||this.nodeResult?.site!==site.value)this.nodeResult=null;
      this.nodeHint();
      this.pageNodes(true,locate?this.filtered.findIndex(n=>n.name===locate):reset?0:undefined);
    }
    nodeHint(){
      const site=$('testSite'),result=this.nodeResult,delay=result&&this.delays.get(result.key);
      const pending=Array.from(this.tests.values()).filter(t=>t.id===this.id&&t.site===site.value);
      let hint=this.profile.pinError,tone='';
      if(hint)tone='error';
      else if(this.pinJob?.id===this.id){
        hint=(this.pinJob.pinned?'正在固定':'正在取消固定')+' · '+this.pinJob.node;tone='busy';
      }else if(result&&(result.error||delay!==undefined)){
        hint=site.selectedOptions[0].textContent+' · '+(result.error||stamp(delay))+' · '+result.node;
        tone=!result.error&&delay>0?'ok':'error';
      }else if(pending.length){
        hint=site.selectedOptions[0].textContent+' · 正在检测 '+(pending.length>1?pending.length+' 个节点':pending[0].node);tone='busy';
      }else if(this.list.length&&!this.filtered.length)hint='清除筛选可查看全部节点';
      else if(this.scores?.hint())hint=this.scores.hint();
      else if($('quickSort').value==='udp')hint='节点已启用兼容的 UDP 配置，实际可用性取决于服务端和策略组';
      else hint=$('quickSort').value==='pinned'?'按托盘顺序排列，最多固定 6 个节点':this.active?site.value==='baseline'?'测至 gstatic，同一线路累计 3 次成功可评分':'单项测速不切换线路，延迟不代表服务可用':'选择启动节点后，启动内核即可独立测速';
      const label=$('clHint');
      if(label.textContent!==hint){put('clHint',hint);label.title=hint}
      if(label.dataset.tone!==tone)label.dataset.tone=tone;
    }
    testKey(n){return this.id+'|'+$('testSite').value+'|'+n.name}
    saveDelay(key,delay){
      const at=Date.now();
      this.expireReadings(false);
      if($('quickSort').value==='latency')this.filterKey='';
      this.delays.set(key,delay);this.observedAt.set(key,at);
      this.lastObservation=at;
      this.nextExpiry=Math.min(this.nextExpiry||Infinity,at+600000);
    }
    expireReadings(refresh=true){
      if(!this.nextExpiry)return;
      const now=Date.now();
      if(now>=this.lastObservation&&now<this.nextExpiry)return;
      this.nextExpiry=this.lastObservation=0;
      let changed=false;
      for(const [key,at] of this.observedAt){
        if(at>now||now-at>=600000){
          this.observedAt.delete(key);this.delays.delete(key);changed=true;
          if(this.nodeResult?.key===key)this.nodeResult=null;
        }else{
          this.lastObservation=Math.max(this.lastObservation,at);
          this.nextExpiry=Math.min(this.nextExpiry||Infinity,at+600000);
        }
      }
      if(changed&&$('quickSort').value==='latency')this.filterKey='';
      if(changed&&refresh)this.drawNodes(false);
      return changed;
    }
    siteReading(name,site){
      if(!this.state?.running||!site)return null;
      const key=this.state.profileId+'|'+site+'|'+name,at=this.observedAt.get(key);
      return at?{site,at,delay:this.delays.get(key)}:null;
    }
    nodeIntent(button){
      return JSON.stringify([this.key,this.profile?.revision,button.disabled,
        button.matches('.cl-test')?$('testSite').value:button.matches('.cl-pin')?button.getAttribute('aria-pressed'):[this.state.mode,this.choice]]);
    }
    nodeAction(event){
      const button=event.target.closest('button'),line=button?.closest('.cl-node');
      if(!line||button.disabled||event.detail>1||this.page!=='profiles'||!this.visible||document.querySelector('dialog[open]'))return;
      if(event.detail&&button.intent!==this.nodeIntent(button))return;
      const n=line.item,p=this.profile;
      if(!p||this.filtered[Number(line.getAttribute('aria-posinset'))-1]!==n)return;
      if(n.available===false&&!button.matches('.cl-pin')){this.notify(n.reason||'当前引擎不支持此节点。','warn');return}
      if(button.matches('.cl-pin')){
        if(this.pinJob||this.state.busy||this.state.pinsSupported!==true||p.pinError)return;
        const pins=p.pins||[],pinned=!pins.includes(n.name);
        if(pinned&&pins.length>=6)return;
        const body={id:p.id,node:n.name,revision:p.revision,pinned,confirmed:true,requestId:++this.serial};
        this.pinJob=body;this.nodeHint();this.pageNodes(true);
        this.send('pin',body);
      }else if(button.matches('.cl-test')){
        const site=$('testSite').value,key=this.testKey(n);
        if(!this.active||this.state.testing||this.tests.size>=4||Array.from(this.tests.values()).some(t=>t.key===key))return;
        const requestId=++this.serial;
        if(this.delays.delete(key)&&$('quickSort').value==='latency')this.filterKey='';
        this.observedAt.delete(key);this.nodeResult=null;
        this.tests.set(requestId,{id:this.id,key,node:n.name,site});
        this.nodeHint();this.pageNodes(true);
        this.send('nodeTest',{node:n.name,site,id:this.id,requestId});
      }else if(button.matches('.cl-use')){
        if(this.state.busy||this.state.uncertain||this.choice===n.name)return;
        const request={node:n.name,id:this.id,previous:this.choice};
        if(this.active&&this.state.mode!=='direct')
          this.ask('切换到这个节点？',this.state.mode==='rule'&&this.state.applied?.useProvider?
            '将默认出口设为“'+n.name+'”。订阅规则指定的策略组和节点继续按原选择转发。要更改这部分流量，请在策略组中选线。':
            (this.state.mode==='rule'?'命中默认代理的连接':'新建的代理连接')+'将使用“'+n.name+'”。已建立的连接可能继续使用原线路。','确认切换','pick',request);
        else this.send('pick',request);
      }
    }
    focusNode(line,column){
      // A disabled action must not redirect Enter to a different command.
      line.column=column;
      const next=column&&line.querySelector('button.'+column+':enabled');
      const target=next||line;
      if(target!==document.activeElement)target.focus({preventScroll:true});
    }
    moveNodeFocus(event){
      if(event.defaultPrevented||event.isComposing||event.keyCode===229)return;
      const view=$('clNodeList'),filter=event.target===$('quickFilter'),source=event.target.closest('.cl-node');
      if(!filter&&event.repeat&&['Enter',' '].includes(event.key)){event.preventDefault();return}
      if(source&&event.key===' '&&event.target.matches('button'))event.target.spaceIntent=this.nodeIntent(event.target);
      if(event.ctrlKey||event.altKey||event.shiftKey||event.metaKey)return;
      if(!this.filtered?.length){
        if(filter&&['ArrowDown','ArrowUp'].includes(event.key)){
          const clear=view.querySelector('.cl-placeholder button');
          if(clear){event.preventDefault();clear.focus()}
        }else if(view.contains(event.target)&&event.key==='ArrowUp'){event.preventDefault();$('quickFilter').focus()}
        return;
      }
      if(source&&['ArrowLeft','ArrowRight'].includes(event.key)){
        event.preventDefault();
        const buttons=Array.from(source.querySelectorAll('button:enabled'));
        const index=buttons.indexOf(event.target),right=event.key==='ArrowRight';
        const button=buttons[index<0?(right?0:buttons.length-1):index+(right?1:-1)];
        if(button)button.focus({preventScroll:true});
        return;
      }
      const keys=filter?['ArrowDown','ArrowUp']:['ArrowDown','ArrowUp','Home','End','PageDown','PageUp'];
      if(!keys.includes(event.key)||!filter&&!source&&event.target!==view)return;
      event.preventDefault();
      const step=parseFloat(view.style.getPropertyValue('--row-height'))||58;
      const visible=Math.max(1,Math.floor(view.clientHeight/step+.001));
      const count=this.filtered.length,from=source?+source.getAttribute('aria-posinset')-1:Math.round(view.scrollTop/step);
      const to=filter?(event.key==='ArrowDown'?0:count-1):
        ({Home:0,End:count-1,ArrowDown:source?from+1:from,ArrowUp:source?from-1:from+visible-1,PageDown:from+visible,PageUp:Math.max(0,from-visible)})[event.key];
      if(to<0){$('quickFilter').focus();return}
      const index=Math.min(count-1,to);
      if(index*step<view.scrollTop)view.scrollTop=index*step;
      else if((index+1)*step>view.scrollTop+view.clientHeight)view.scrollTop=(index+1)*step-view.clientHeight;
      this.pageNodes();
      const row=view.querySelector('[aria-posinset="'+(index+1)+'"]');
      if(row)this.focusNode(row,event.target.matches('button')?event.target.classList[0]:source?.column||'cl-use');
    }
    emptyNodes(view){
      const failed=!!this.listError,empty=this.list.length>0,loading=!!this.nodeRequest;
      const message=this.listError||(empty?'没有符合条件的节点':loading?'正在读取节点…':'这份配置中没有节点');
      const key=JSON.stringify([message,failed,empty,loading]);
      if(view.firstElementChild?.emptyKey===key)return;
      const box=el('div','cl-placeholder');box.emptyKey=key;
      box.append(icon(empty?'search':'stack'),el('strong','',message));
      if(!loading){
        const clear=el('button','cl-link',empty?'清除筛选':'重新读取');
        clear.onclick=()=>{
          if(empty)this.clearSearch(true);
          else{this.key='';this.loadNodes();this.drawNodes(true);$('quickFilter').focus()}
        };
        box.append(clear);
      }
      view.replaceChildren(box);
    }
    createNode(n){
      const line=el('div','cl-node');line.setAttribute('role','listitem');
      line.item=n;line.dataset.name=n.name;line.tabIndex=-1;
      const info=el('div','cl-node-info'),tag=el('span','cl-region',n.code==='ZZ'?'··':n.code);
      tag.title=regionName(n.code);
      if(n.code!=='ZZ'&&window.PrismArt&&document.body.classList.contains('prism-ready')){
        tag.append(PrismArt.badge(PrismArt.destination(n),34,document.body.dataset.prismTheme==='dark'));
      }
      const label=el('div','cl-node-label'),title=el('strong','',n.name);title.title=n.name;
      label.append(title,el('small'));info.append(tag,label);
      const measure=el('button','cl-test');measure.dataset.name=n.name;
      line.append(info,measure,el('button','cl-use'));
      return line;
    }
    paintNode(line,outlet,testing){
      const n=line.item,s=this.state,p=this.profile,site=$('testSite');
      const selected=this.choice===n.name,byGroup=!selected&&outlet===n.name,blocked=n.available===false;
      const delay=this.delays.get(this.testKey(n)),limit=this.tests.size>=4;
      const pins=p.pins||[],index=pins.indexOf(n.name),on=index>=0;
      const busy=this.pinJob?.node===n.name&&this.pinJob?.id===p.id;
      const key=JSON.stringify([selected,byGroup,this.active,s.mode,s.busy,s.uncertain,s.testing,site.value,delay,testing,limit,
        s.pinsSupported,p.pinError,index,pins.length>=6,busy,!!this.pinJob]);
      if(line.paintKey===key)return;
      line.paintKey=key;
      line.classList.toggle('cl-current',selected||byGroup);
      line.setAttribute('aria-current',String(selected||byGroup));
      line.classList.toggle('is-unsupported',blocked);
      line.title=blocked?n.reason||'此节点暂不支持转发':n.udp===true?'兼容 TCP 和 UDP。策略组可单独禁用 UDP，未检测远端可用性。':n.udp===false?'此配置可用于 TCP，未启用兼容的 UDP 传输。':'';
      const subtitle=regionName(n.code)+'  /  '+n.protocol.toUpperCase()+(n.transport?' · '+n.transport:'')+(!blocked&&typeof n.udp==='boolean'?(n.udp?'  ·  TCP + UDP':'  ·  TCP'):'')+(blocked?'  ·  '+(n.reason||'暂不支持'):byGroup?'  ·  策略组出口':'');
      const caption=line.querySelector('.cl-node-label small');
      if(caption.textContent!==subtitle)caption.textContent=subtitle;
      const measure=line.querySelector('.cl-test'),use=line.querySelector('.cl-use');
      const reading=blocked?'—':testing?'检测中':stamp(delay);
      if(measure.textContent!==reading)measure.textContent=reading;
      measure.setAttribute('aria-busy',String(testing));
      measure.setAttribute('aria-label',n.name+'，'+site.selectedOptions[0].textContent+'，'+reading);
      measure.classList.toggle('cl-on',delay>0);measure.classList.toggle('is-error',delay===0);
      measure.title=site.value==='baseline'?'只测此节点至 gstatic 的延迟，使用与地区测速相同的目标':'只测此节点至 '+site.selectedOptions[0].textContent+' 的访问延迟';
      measure.disabled=blocked||!this.active||s.testing||testing||limit;
      if(blocked)measure.title=line.title;
      use.title=blocked?line.title:'';
      const action=blocked?'受限说明':selected?(this.active&&s.mode!=='direct'?'当前节点':'已预选'):byGroup?'单独使用':this.active?'切换':'预选';
      if(use.textContent!==action)use.textContent=action;
      use.setAttribute('aria-label',action+' · '+n.name);
      use.disabled=s.busy||(!blocked&&(selected||!!s.uncertain));
      let button=line.querySelector('.cl-pin');
      if(s.pinsSupported!==true){button?.remove();return}
      if(!button){
        button=el('button','cl-pin');button.dataset.name=n.name;
        button.append(icon('pin'));measure.before(button);
      }
      const reason=p.pinError||(blocked&&!on?'此线路不能固定':!on&&pins.length>=6?'托盘已固定 6 个节点，请先取消一个。':'');
      const number=button.querySelector('small');
      if(!on)number?.remove();
      else if(!number)button.append(el('small','',index+1));
      else if(number.textContent!==String(index+1))number.textContent=index+1;
      button.setAttribute('aria-pressed',String(on));button.setAttribute('aria-busy',String(busy));
      button.title=reason||(busy?'正在更新托盘':on?'从托盘取消固定 · 第 '+(index+1)+' 位':'固定到托盘 · 启动此配置后可用');
      button.setAttribute('aria-label',button.title+' · '+n.name);
      button.disabled=!!(reason||s.busy||this.pinJob);
      button.classList.toggle('cl-wait',!!this.pinJob&&!s.busy&&!reason);
    }
    pageNodes(force,locate){
      const view=$('clNodeList');
      if(!this.visible||this.page!=='profiles'||!this.filtered||!this.profile)return;
      const count=this.filtered.length;
      if(!count){this.lastStart=this.lastEnd=-1;this.emptyNodes(view);return}
      const nominal=parseInt(getComputedStyle(view).getPropertyValue('--cl-row'),10)||58;
      const available=Math.max(1,view.clientHeight),slots=Math.max(1,Math.round(available/nominal));
      const row=available<nominal?nominal:available/slots;
      const oldRow=parseFloat(view.style.getPropertyValue('--row-height'))||row;
      const active=view.contains(document.activeElement)?document.activeElement:null;
      const focused=active?.closest('.cl-node'),column=active?.matches('button')?active.classList[0]:focused?.column;
      let top=view.scrollTop/oldRow*row;
      if(locate!==undefined)top=row*(locate-Math.floor(slots/2));
      else if(focused&&(force||oldRow!==row)){
        // A resize can clamp scrollTop before the new row height has been applied.
        const from=+focused.getAttribute('aria-posinset')-1;
        const to=this.filtered[from]===focused.item?from:this.filtered.indexOf(focused.item);
        if(to>=0&&(oldRow!==row||to!==from)){
          if(to*row<top-1)top=to*row;
          else if((to+1)*row>top+available+1)top=(to+1)*row-available;
        }
      }
      top=Math.max(0,Math.min(top,count*row-available));
      const start=Math.max(0,Math.min(count-1,Math.floor(top/row)-3));
      const end=Math.min(count,start+Math.ceil(available/row)+8);
      if(!force&&oldRow===row&&this.lastStart===start&&this.lastEnd===end)return;
      this.lastStart=start;this.lastEnd=end;
      if(view.style.getPropertyValue('--row-height')!==row+'px')view.style.setProperty('--row-height',row+'px');
      let wrap=view.firstElementChild;
      if(!wrap?.matches('.cl-row-wrap')){wrap=el('div','cl-row-wrap');view.replaceChildren(wrap)}
      // Keep live controls attached across state updates. A recycled row never changes identity.
      const wanted=new Set(this.filtered.slice(start,end)),live=new Map();
      for(const line of Array.from(wrap.children)){
        if(wanted.has(line.item))live.set(line.item,line);
        else line.remove();
      }
      const outlet=this.outlet,testing=new Set(Array.from(this.tests.values(),t=>t.key));
      let cursor=wrap.firstElementChild;
      for(let i=start;i<end;i++){
        const n=this.filtered[i],line=live.get(n)||this.createNode(n);
        if(line.getAttribute('aria-posinset')!==String(i+1))line.setAttribute('aria-posinset',i+1);
        if(line.getAttribute('aria-setsize')!==String(count))line.setAttribute('aria-setsize',count);
        this.paintNode(line,outlet,testing.has(this.testKey(n)));
        this.scores?.decorate(line,n);
        if(cursor!==line)wrap.insertBefore(line,cursor);
        cursor=line.nextElementSibling;
      }
      if(wrap.start!==start||wrap.tail!==count-end||wrap.row!==row){
        wrap.start=start;wrap.tail=count-end;wrap.row=row;
        wrap.style.paddingTop=start*row+'px';wrap.style.paddingBottom=(count-end)*row+'px';
      }
      if(Math.abs(view.scrollTop-top)>.5)view.scrollTop=top;
      if(focused&&focused.isConnected)this.focusNode(focused,column);
      else if(focused&&locate===undefined)view.focus({preventScroll:true});
    }
    locate(){
      const name=this.outlet;
      if(!name&&this.groups.length){this.policies.open(this.policyModel());return}
      if(!this.list.some(n=>n.name===name)){this.notify('当前节点不在这份配置中','warn');return}
      if(!this.filtered.some(n=>n.name===name)){
        $('quickFilter').value=this.nodeQuery='';$('quickClear').hidden=true;$('quickRegion').value='';
        if(['udp','available','blocked'].includes($('quickSort').value))$('quickSort').value='source';
      }
      this.drawNodes(true,name);
      const target=$('clNodeList').querySelector('.cl-current');
      if(target){this.focusNode(target,'');OrbitMotion.accent(target)}
    }
    example(){
      if(this.profile||this.state?.running||this.dialog.open)return;
      // Built only on demand. No account, endpoint, address, or transport is attached.
      const zones=[['US','美国'],['JP','日本'],['HK','香港'],['SG','新加坡'],['TW','台湾']];
      const nodes=zones.flatMap(([code,region])=>Array.from({length:8},(_,i)=>({code,
        name:'高级 '+region+' '+String(i+1).padStart(2,'0'),protocol:['trojan','vless','ss','vmess'][i%4]})));
      const areas=zones.map(([code,region])=>({name:region+'线路',type:'select',members:nodes.filter(n=>n.code===code).map(n=>n.name)}));
      const groups=[{name:'出口选择',type:'select',members:['美国线路','日本线路','全球低延迟','故障转移','均衡出口','香港线路','新加坡线路','台湾线路']},
        {name:'全球低延迟',type:'url-test',members:nodes.map(n=>n.name)},...areas,
        {name:'故障转移',type:'fallback',members:areas.map(g=>g.name)},
        {name:'均衡出口',type:'load-balance',members:nodes.filter((_,i)=>i%3===0).map(n=>n.name)}];
      this.demoPage=this.page;
      this.policies.open({id:'sample',demo:true,name:'离线演示',active:false,mode:'global',automatic:false,busy:false,
        choice:'出口选择',route:['出口选择','美国线路','高级 美国 03'],groups,nodes,
        choices:[{group:'出口选择',member:'美国线路'},{group:'美国线路',member:'高级 美国 03'}]});
    }
    get routePath(){
      if(this.active&&this.state.route?.[0]===this.choice)return this.state.route;
      const path=this.choice?[this.choice]:[];
      const saved=new Map((this.profile?.choices||[]).map(c=>[c.group,c.member]));
      while(path.length<16){
        const g=this.groups.find(g=>g.name===path.at(-1));if(!g)break;
        const member=saved.get(g.name),next=g.members.includes(member)?member:g.members[0];
        if(!next||path.includes(next))break;
        path.push(next);
      }
      return path;
    }
    get outlet(){
      const path=this.routePath;
      return path.length&&this.list.some(n=>n.name===path.at(-1))?path.at(-1):'';
    }
    routeGroup(name){
      if(!this.dialog.open||this.panel!=='clSettings'||this.private)return;
      const p=this.routeProfile,n=this.state.network;
      if(!p||p.id!==this.id||p.revision!==this.profile?.revision||!this.groups.some(g=>g.name===name)||this.state.changedProfile&&this.active)
        return this.error('策略已更新，请重新打开配置并核对运行版本。');
      if($('clientRules').value!==n.rules.replaceAll('\r\n','\n')||$('clientDns').value!==n.dns||
         $('clientDnsFilter').value!==(n.dnsFilter||'').replaceAll('\r\n','\n')||
         !!$('clientIPv6').checked!==!!n.ipv6||!!$('clientCloseOld').checked!==!!n.closeOld||+$('clientPort').value!==+n.port||!!$('clientRoutes').checked!==!!p.useProvider)
        return this.error('网络设置有未保存的修改。请先保存或取消修改，再进入策略组。');
      this.close();
      this.navigate('profiles');
      if(!this.policies.open({...this.policyModel(),focusGroup:name}))this.notify('策略组已变化，请重新打开。');
    }
    policyModel(){
      const p=this.profile,s=this.state;
      return {id:this.id,name:p?.name||'',active:this.active,mode:s.mode,automatic:!!(this.active&&s.automatic),
        busy:!!(s.busy||s.uncertain||s.fault),choice:this.choice,route:this.routePath,groups:this.groups,
        choices:(this.active?s.choices:p?.choices)||[],nodes:this.list};
    }
    drawPolicies(){
      const b=$('clRoute'),n=this.groups.length;
      b.hidden=!this.profile||!n;
      if(b.hidden){if(this.policies.dialog.open&&(!this.policies.view?.demo||this.profile))this.policies.close();return}
      const m=this.policyModel(),g=this.groups.find(g=>g.name===m.route.at(-1));
      const route=m.route.concat(g?.type==='load-balance'&&m.automatic?['按连接分配']:[]);
      const fallback=m.active&&m.mode==='rule'&&this.state.defaultTarget;
      const display=fallback?'未命中其他规则  ·  '+(this.state.defaultPath?.length?this.state.defaultPath:[fallback]).join('  →  '):(m.active?(m.mode==='direct'?'预选  ':'当前  '):'启动  ')+route.join('  →  ');
      put('clPolicyCount','策略组 · '+n);
      put('clPolicyMode',m.automatic?'自动策略已启用':'手动选择');
      put('clRoutePath',display);
      b.classList.toggle('cl-automatic',m.automatic);
      b.title='选择策略组\n'+display;
      b.disabled=m.busy;
      if(this.policies.dialog.open)this.policies.update(m);
    }
    usePolicy(path){
      const p=this.profile;
      if(!p||!path?.length||this.state.busy||this.state.uncertain)return;
      const fields={id:p.id,path,previous:this.choice,revision:p.revision,confirmed:true};
      if(this.active&&this.state.mode!=='direct'){
        const g=this.groups.find(g=>g.name===path.at(-1));
        const note=g&&this.state.automatic?'此组由内核自动选择出口。':'';
        this.ask('使用这条策略线路？',path.join('  →  ')+'\n\n'+note+'切换会影响新建连接，已建立的连接可能继续使用原线路。','确认切换','policy',fields);
      }else this.send('policy',fields);
    }
    showPolicyPreview(m,container){
      const view=$(container),notes=m.notes||[],count=m.groupCount||0;
      const changes=[['groupAdded','新增'],['groupRemoved','移除'],['groupChanged','内容变更']].filter(([key])=>m[key]?.length);
      view.hidden=!count&&!notes.length&&!changes.length&&!m.external;
      view.replaceChildren();
      if(view.hidden)return;
      const head=el('div','cl-policy-intro');
      head.append(icon('stack'),el('b','',count+' 个策略组'),el('small','',m.autoCount?'含 '+m.autoCount+' 个自动组，启动时可选':'手动选择'));
      view.append(head);
      const labels={'select':'手选','url-test':'自动测速','fallback':'故障转移','load-balance':'负载均衡'};
      if(count&&m.groupPreview?.length){
        const pills=el('div','cl-policy-pills');
        for(const g of m.groupPreview.slice(0,6)){
          const pill=el('span','',g.name);pill.title=g.name+' · '+labels[g.type]+' · '+g.count+' 项';pills.append(pill);
        }
        if(count>6)pills.append(el('small','','另有 '+(count-6)+' 组'));
        view.append(pills);
        if(m.groupPreview.length>6){
          const details=el('details'),list=el('div','cl-all-policies');
          for(const g of m.groupPreview){
            const row=el('div');
            row.append(el('bdi','',g.name),el('span','',labels[g.type]+' · '+g.count+' 项'));list.append(row);
          }
          details.append(el('summary','','查看全部 '+m.groupPreview.length+' 个策略组'),list);view.append(details);
        }
      }
      for(const [key,label] of changes){
        const list=m[key],line=el('p','cl-policy-change',label+' '+list.length+' 组 · '+list.slice(0,4).join('、')+(list.length>4?' 等':''));
        line.title=list.join('\n');view.append(line);
      }
      if(m.external){
        const consent=m.sourceCount>0?'确认保存后，'+m.sourceCount+' 个 HTTPS 来源可供后续更新。':'';
        view.append(el('p','',m.remote||m.type==='clientChanges'?consent+(m.canSchedule?'可在管理配置中设置定时更新。来源变化后会暂停，等待重新确认。':'本次选择需要手动更新。'):'仅保存本次读取的节点和策略，外部源地址不会写入副本。'));
      }
      if(notes.length){
        const details=el('details'),summary=el('summary','','来源与兼容说明 · '+notes.length+' 项');
        const lines=el('ul');
        for(const note of notes)lines.append(el('li','',note));
        details.append(summary,lines);details.open=notes.length<=3;view.append(details);
      }
    }
    resetSources(){
      this.sourceDraft=null;
      $('sourceRows').replaceChildren();
      for(const key of ['sourceName','sourceCount','sourceIntro','sourceStatus'])put(key,'');
    }
    showSources(m){
      for(const id of ['importName','importUrl','importContent','importFile'])$(id).value='';
      this.importBusy(false);
      this.open('clSources',m.sources.some(s=>s.role==='rule')?'选择节点源和规则集':'选择要读取的节点源','仅使用内置节点');
      this.sourceDraft=m;
      put('sourceName',m.name);
      put('sourceCount',m.sources.length+' 个来源');
      put('sourceIntro','尚未连接下列外部主机。请核对域名再勾选。'+(m.canRemember?'选择“允许更新”后，只有原始地址和用途保持不变，星轨才可在定时更新时访问。':'外部文件和来源仅用于本次预览。'));
      const panel=$('sourceRows');panel.replaceChildren();
      for(const item of m.sources){
        const remote=item.kind==='https',file=item.kind==='file',included=item.kind==='inline';
        const allow=remote&&m.canRemember===true;
        const row=el(allow?'div':remote||file?'label':'div','cl-source-row');row.dataset.kind=item.kind;
        const tag=el('span','cl-origin-number',String(item.id).padStart(2,'0'));
        const block=el('div','cl-origin-name');
        block.append(el('b','',remote?item.host:file?(item.role==='rule'?'本地规则文件':'本地节点文件'):included?(item.role==='rule'?'内置规则':'内置节点'):'无法读取'),
          el('small','',(item.role==='rule'?'规则集  ·  ':'')+(item.label?item.label+'  ·  ':'')+(remote?(allow?item.remembered?'HTTPS  ·  已授权':'HTTPS':'HTTPS  ·  单次读取'):file?'只读取你选择的文件':included?'已包含在配置里':item.reason)));
        row.append(tag,block);
        if(remote||file){
          const input=el('input');
          input.type=file?'file':'checkbox';input.dataset.origin=item.id;
          input.dataset.role=item.role||'proxy';
          if(file){
            input.accept=item.binary?'.mrs':'.yaml,.yml,.json,.txt,.list';
            if(item.binary)input.dataset.mrs='true';
          }
          if(remote&&this.state.testing)input.disabled=true;
          if(allow){
            const select=el('select','cl-grant');
            select.setAttribute('aria-label',item.host+' 的来源授权');
            select.append(new Option('仅这次','once'),new Option('允许更新','allow'));
            input.setAttribute('aria-label','选择 '+item.host+(item.label?' '+item.label:''));
            if(item.remembered&&!input.disabled){input.checked=true;select.value='allow'}
            select.disabled=input.disabled||!input.checked;
            select.onchange=()=>this.sourceStatus();
            input.onchange=()=>{
              if(!input.checked)select.value='once';
              select.disabled=input.disabled||!input.checked;
              this.error('');this.sourceStatus();
            };
            row.append(select,input);
          }else{input.onchange=()=>{this.error('');this.sourceStatus()};row.append(input)}
        }else row.append(el('span','cl-origin-flag',included?'已包含':'跳过'));
        panel.append(row);
      }
      this.sourceStatus();$('clCancel').focus();
    }
    sourceStatus(){
      if(!this.sourceDraft||this.inFlight)return;
      const checks=$('sourceRows').querySelectorAll('input[type=checkbox]:checked').length;
      const remembered=[...$('sourceRows').querySelectorAll('select.cl-grant')].filter(s=>!s.disabled&&s.value==='allow').length;
      const files=[...$('sourceRows').querySelectorAll('input[type=file]')].filter(input=>input.files[0]).length;
      const hasNodes=[...$('sourceRows').querySelectorAll('input')].some(n=>n.dataset.role!=='rule'&&(n.checked||n.files?.[0]));
      const tooMany=checks>8,missing=!hasNodes&&this.sourceDraft.hasEmbedded===false;
      put('clAccept',checks||files?'读取并预览':missing?'请先选择来源':'仅使用内置节点');
      put('sourceStatus',tooMany?'每次最多读取 8 个远程来源。':checks||files?'已选择 '+checks+' 个远程源、'+files+' 个文件。'+(remembered?'允许更新 '+remembered+' 个来源，确认保存后生效。':'预览后还需确认保存。'):'未勾选的外部源将跳过。');
      if(missing)put('sourceStatus',$('sourceRows').querySelector('input:not(:disabled)')?'没有内置节点。请勾选可信的主机或选择本地文件。':'没有可读取的节点源，请改用含节点列表的文件或订阅。');
      $('clAccept').disabled=!!(tooMany||missing||this.state.busy);
    }
    async submitSources(){
      const draft=this.sourceDraft;
      if(!draft||this.state.busy||(this.reading||this.review)?.epoch!==this.state.epoch)return;
      const sources=[],inputs=[...$('sourceRows').querySelectorAll('input')];
      let size=0;
      this.inFlight='loadingFiles';$('clAccept').disabled=true;
      for(const input of inputs)input.disabled=true;
      for(const select of $('sourceRows').querySelectorAll('select.cl-grant'))select.disabled=true;
      try{
        for(const input of inputs){
          const id=input.dataset.origin;
          if(input.type==='checkbox'){
            if(input.checked)sources.push(draft.canRemember&&input.parentElement.querySelector('select.cl-grant')?.value==='allow'?{id,remember:true}:{id});
            continue;
          }
          const file=input.files[0];if(!file)continue;
          const binary=input.dataset.mrs==='true';
          if(binary?!/\.mrs$/i.test(file.name):(!/\.(yaml|yml|json|txt|list)$/i.test(file.name)||/^profiles\.ya?ml$/i.test(file.name)))throw Error(binary?'mrs':'type');
          if((size+=file.size)>2097152)throw Error('size');
          const bytes=new Uint8Array(await file.arrayBuffer());
          let text;
          if(binary){
            const chunks=[];
            for(let i=0;i<bytes.length;i+=12288)chunks.push(btoa(String.fromCharCode(...bytes.subarray(i,i+12288))));
            text=chunks.join('');
          }else text=new TextDecoder('utf-8',{fatal:true}).decode(bytes);
          if(!text.trim())throw Error('empty');
          sources.push({id,text});
        }
      }catch(e){
        if(draft!==this.sourceDraft)return;
        this.inFlight='';
        for(const input of inputs)input.disabled=this.state.testing&&input.type==='checkbox';
        for(const select of $('sourceRows').querySelectorAll('select.cl-grant'))select.disabled=this.state.testing||!select.parentElement.querySelector('input').checked;
        this.error(e.message==='mrs'?'此规则源需要 .mrs 文件。':e.message==='size'?'文件合计不能超过 2 MiB。':'请使用非空的 UTF-8 文件，不能选择订阅索引。');
        this.sourceStatus();return;
      }
      if(!this.dialog.open||this.panel!=='clSources'||draft!==this.sourceDraft)return;
      const requestId=++this.serial;
      if(draft.update)this.review={id:draft.id,requestId,epoch:this.state.epoch,rollback:false};
      else this.reading={requestId,epoch:this.state.epoch};
      this.inFlight='resolveSources';put('clAccept','正在校验…');
      put('sourceStatus','正在合并节点并校验策略组，关闭此窗口可取消。');
      this.send('resolveSources',{requestId,id:draft.id,ticket:draft.ticket,sources,confirmed:true});
    }
    open(panel,title,confirm){
      this.clearHandoff();
      const previous=this.panel,transition=this.dialog.open&&previous!==panel;
      $('clRetireLocal').hidden=true;
      this.panel=panel;this.inFlight='';this.callback=null;this.showSkips([]);
      this.dialog.dataset.panel=panel;$('clAccept').classList.remove('cl-confirm-danger');this.joinButtons(false);
      for(const section of this.dialog.querySelectorAll('section'))section.hidden=section.id!==panel;
      put('clDialogTitle',title);put('clAccept',confirm);this.error('');
      if(!this.dialog.open)this.dialog.showModal();
      this.dialog.querySelector('.cl-dialog-scroll').scrollTop=0;
      if(transition)OrbitMotion.change($(panel),7);
    }
    erase(){
      this.firstRun=false;this.joinButtons(false);
      this.connectIntent=null;
      this.clearHandoff();
      this.discardDnsPreview();this.ruleLink?.dismiss();
      this.ruleMerge?.dismiss();
      this.ruleEdit?.dismiss();
      this.processRules?.dismiss();
      $('clRetireLocal').hidden=true;
      for(const id of ['importUrl','importContent','importName','importFile','clientRules','clientDnsFilter','previewHost','renameProfile'])$(id).value='';
      this.eraseChanges();this.resetSources();this.reading=null;this.routeProfile=null;this.applyFields=null;this.showSkips([]);this.importBusy(false);
      $('autoPolicies').checked=false;
      for(const id of ['startHint','startName','autoHint','startFoot','inspectPolicies','changedPolicies'])$(id).replaceChildren();
      for(const id of ['inspectName','inspectCount','inspectRegions','inspectSkipped','inspectChoice','inspectQuota','inspectHelp'])put(id,'');
      $('inspectProtocols').replaceChildren();
      put('clQuestion','');put('ruleOutput','');this.callback=null;this.panel='';this.inFlight='';this.previewRequest=0;
    }
    close(){
      if(this.inFlight==='takeover'&&this.takeoverRequest){
        const request=this.takeoverRequest;
        if(!request.stopping){
          request.stopping=true;
          put('clAccept','正在取消…');put('clCancel','收起');
          this.send('cancelTakeover',{epoch:request.epoch,requestId:request.requestId});
          return;
        }
        // The cancel was issued. A second close only hides the dialog. The
        // matching result still announces the actual outcome.
        put('clCancel','取消');
        this.takeoverRequest=null;
      }
      this.routeBook?.dismiss();
      if(this.dialog.open&&this.sourceDraft)this.send('discard',{ticket:this.sourceDraft.ticket});
      if(this.dialog.open&&['commitImport','commitChanges'].includes(this.callback?.action)&&!this.inFlight)this.send('discard',{ticket:this.callback.fields.ticket});
      if(this.dialog.open)this.dialog.close();this.erase();
    }
    error(text,field){
      const error=$('clDialogError');
      put('clDialogError',text);error.hidden=!text;$('clAccept').disabled=!!this.inFlight;
      for(const item of this.dialog.querySelectorAll('[aria-errormessage=clDialogError]')){
        item.removeAttribute('aria-invalid');item.removeAttribute('aria-errormessage');
      }
      if(!text)return;
      if(field&&$(field)&&!$(field).disabled){
        $(field).setAttribute('aria-invalid','true');$(field).setAttribute('aria-errormessage','clDialogError');
        $(field).focus({preventScroll:true});
      }
      if(this.dialog.open){
        error.scrollIntoView({block:'nearest'});OrbitMotion.accent(error,'red');
      }
    }
    ask(title,body,label,action,fields,danger=false){
      this.open('clConfirm',title,label);
      put('clQuestion',body);$('clAccept').classList.toggle('cl-confirm-danger',danger);
      this.callback={action,fields:{...fields,epoch:this.state.epoch,confirmed:true}};
      $('clCancel').focus();
    }
    importBusy(value){
      for(const b of document.querySelectorAll('[data-source],#clImport input,#clImport textarea'))b.disabled=value;
      $('useVergeFile').disabled=!!(value||this.state?.testing||this.state?.busy||this.state?.fault);
      $('clAccept').disabled=value;
    }
    startImport(action,fields){
      if(this.inFlight||!this.dialog.open||this.panel!=='clImport')return;
      this.inFlight=action==='import'?'import':'previewImport';
      this.reading={requestId:++this.serial,epoch:this.state.epoch};
      this.showSkips([]);this.importBusy(true);
      put('clAccept',action==='chooseVerge'?'等待选择文件':fields.remote?'正在读取订阅…':'正在校验…');
      this.send(action,{...fields,requestId:this.reading.requestId});
    }
    joinButtons(paired){
      $('clCancel').hidden=paired;$('clJoin').hidden=!paired;
      $('clAccept').classList.toggle('cl-cta',!paired);$('clAccept').classList.toggle('cl-btn',paired);
      if(paired)put('clAccept','仅添加');
    }
    joinReady(){
      const s=this.state,c=this.callback;
      return !!(this.dialog.open&&this.panel==='clInspect'&&this.firstRun&&this.visible&&
        c?.preview&&c.fields.epoch===s.epoch&&c.preview.mode===s.mode&&s.profiles.length===0&&
        this.firstConnect?.available(s));
    }
    showImport(m){
      this.reading=null;
      this.importBusy(false);
      for(const id of ['importName','importUrl','importContent','importFile'])$(id).value='';
      this.open('clInspect',m.remote?'确认保存订阅？':'确认复制这些节点？',m.remote?'保存订阅':'保存本地副本');
      put('inspectName',m.name);put('inspectCount',String(m.count));
      put('inspectRegions',String(m.regions));put('inspectSkipped',String(m.skipped||0));
      put('inspectChoice',m.selected);
      this.showPolicyPreview(m,'inspectPolicies');
      $('inspectProtocols').replaceChildren(...(m.protocols||[]).map(p=>el('span','',p.kind.toUpperCase()+'  ·  '+p.count)));
      const quota=[];
      if(m.remote&&m.total>0&&m.used>=0)quota.push('已用 '+formatSize(m.used)+' / '+formatSize(m.total));
      if(m.remote&&m.expire>0)quota.push(formatDate(m.expire)+(m.expire<Date.now()?' 已过期':' 到期'));
      $('inspectQuota').hidden=!quota.length;put('inspectQuota',quota.join('　·　'));
      put('inspectHelp',coverage(m)+(m.remote?'加密保存订阅地址和内容，默认手动更新。':'仅保存通过校验的节点与策略，原文件保持不变。')+
        '\n规则与 DNS 沿用星轨设置，系统代理保持不变。预览两分钟内有效。');
      this.showSkips(m.reasons);
      this.callback={action:'commitImport',fields:{epoch:this.state.epoch,ticket:m.ticket,confirmed:true}};
      if(this.firstRun&&m.remote===true&&!m.external&&m.autoCount===0&&m.available>0&&m.selected&&
         (!m.expire||m.expire>Date.now())&&m.ticket&&this.source==='remote'){
        this.callback.preview={mode:this.state.mode,ticket:m.ticket,selected:m.selected,count:m.count,expire:m.expire};
        if(this.joinReady()){
          this.joinButtons(true);$('clJoin').disabled=!!this.state.busy;
          put('clDialogTitle','添加订阅');
          put('inspectHelp',coverage(m)+'「仅添加」会在本机加密保存订阅。「添加并连接」还会请你确认开启 Windows 系统代理。');
          $('clDialogTitle').tabIndex=-1;$('clDialogTitle').focus();return;
        }
      }
      $('clCancel').focus();
    }
    showSkips(reasons,failed=false){
      const items=this.skipped=Array.isArray(reasons)?reasons.slice(0,2048):[];
      const details=$('skipDetail'),count=items.length;
      details.hidden=!count;details.open=count>0&&(failed||count<=3);
      put('skipSummary',count?'查看 '+count+' 项跳过原因':'');
      $('skipItems').replaceChildren();$('skipPage').replaceChildren();
      $('skipPager').hidden=count<=10;
      if(!count)return;
      if(count>10){
        for(let i=0;i<count;i+=10)$('skipPage').add(new Option('第 '+(i+1)+'–'+Math.min(count,i+10)+' 条',String(i)));
      }
      this.skipRows(0);
    }
    skipRows(offset){
      const list=this.skipped||[],total=list.length;
      if(offset<0||offset>=total)return;
      this.skipOffset=offset;
      const rows=list.slice(offset,offset+10).map(line=>{
        const row=el('li'),parts=String(line).split(' · ');
        row.append(el('span','',parts[0]),document.createTextNode(parts.slice(1).join(' · ')||'条目无效'));return row;
      });
      $('skipItems').replaceChildren(...rows);
      $('skipPage').value=String(offset);
      $('skipPrev').disabled=offset===0;$('skipNext').disabled=offset+10>=total;
    }
    add(tab='remote',firstRun=false){
      if(!this.state)return;
      this.firstRun=!!(firstRun&&!this.state.running&&!this.state.profiles?.length);
      this.source='';
      this.open('clImport','添加配置','校验并预览');this.importBusy(false);this.importTab(tab);
    }
    chooseVerge(name=''){
      if(this.state?.testing){this.notify('测试环境已禁用此入口');return}
      this.error('');this.startImport('chooseVerge',{name:name.trim()||'Clash Verge 本地副本'});
    }
    importTab(tab){
      if(this.inFlight||this.source===tab)return;
      const first=!this.source;
      this.source=tab;this.error('');this.showSkips([]);
      for(const b of document.querySelectorAll('[data-source]'))b.setAttribute('aria-pressed',b.dataset.source===tab);
      for(const k of ['remote','file','text','verge'])$(k+'Label').hidden=tab!==k;
      if(!first)OrbitMotion.change($(tab+'Label'),5);
      put('clAccept',tab==='verge'?'预览当前节点':'校验并预览');
      $('importUrl').value=$('importContent').value=$('importFile').value='';
      if(tab==='verge'){
        put('importHelp','不会改动 Clash Verge、切换当前连接或接管系统代理。副本不随订阅更新。');
        $('clAccept').focus();return;
      }
      if(this.firstRun||this.state?.profiles?.length===0){
        const tips={
          remote:'从你的服务商账户复制订阅链接，粘贴后按回车预览。星轨不提供线路，请勿分享链接。预览会通过 HTTPS 直连读取，确认后才保存。',
          file:'选择服务商提供的配置文件，先预览线路再保存。每份最多 2 MiB。',
          text:'每行粘贴一条节点链接，或粘贴完整配置。每份最多 2 MiB。如果你有订阅地址，请选「订阅链接」。'
        };
        put('importHelp',tips[tab]+'读取其他来源前会逐项询问，不执行脚本。');
      }else{
        put('importHelp',(tab==='remote'?'在地址栏按回车预览。通过 HTTPS 直连，默认手动更新。':'每份最多 2 MiB，支持 YAML、JSON 和节点链接。')+'可保留策略组，外部源逐项确认。忽略脚本，沿用星轨规则和 DNS。');
      }
      $(tab==='remote'?'importUrl':tab==='file'?'importFile':'importContent').focus();
    }
    manage(){
      const p=this.profile;if(!p)return;
      this.open('clEdit','管理配置','保存');
      this.editId=p.id;this.editRevision=p.revision;
      $('revokeSources').hidden=!(p.remote&&p.sourceCount>0);
      $('renameProfile').value=p.name;$('intervalProfile').value=String(p.interval);
      $('scheduleLabel').hidden=!p.remote||!!p.external&&!p.canSchedule;$('deleteProfile').disabled=!!this.active;
      $('previousProfile').hidden=!p.remote||!p.hasPrevious;
      $('repairRules').hidden=!!(this.private||this.state.testing||!p.remote||p.external||p.useProvider||
        !p.routeInfo?.total||p.routeInfo.usable||!Number.isSafeInteger(p.revision));
      $('previousProfile').querySelector('span').textContent=p.versions?.length>1?'订阅历史  ·  '+p.versions.length+' 个版本':'查看上一版  ·  '+formatDate(p.previousUpdated);
      put('editHelp',(p.remote&&p.external?(p.sourceCount?'已授权 '+p.sourceCount+' 个 HTTPS 来源。':'')+(p.review?'配置有变化，请手动检查后恢复更新。':p.canSchedule?'仅在星轨运行时更新，来源变化会暂停并保留现有快照。':'请在检查更新时为所有需要的远程来源选择“允许更新”。依赖本地文件时需要手动更新。'):p.remote?'仅在星轨运行时更新。下载、解析或内核校验失败时保留原配置。':'本地副本不会随源文件更新。')+(this.active?'停止内核后才可移除此配置。':''));
    }
    eraseChanges(){
      this.review=null;
      $('changeImpact')?.remove();
      $('changeGroups').replaceChildren();$('changeChoice').hidden=true;
      for(const id of ['changeSummary','changeHelp','changeNode','changePrevious'])put(id,'');
      $('changePrevious').hidden=true;
    }
    checkVersion(rollback,history=null,repair=false){
      const p=history?this.state?.profiles.find(item=>item.id===history.id):this.profile;
      if(!p?.remote||this.state.busy||rollback&&!p.hasPrevious)return;
      if(history&&(!rollback||history.revision!==p.revision||!Number.isSafeInteger(history.version)||
         history.version<1||history.version>5||!p.versions?.[history.version-1]||this.private))return;
      this.eraseChanges();
      this.open('clChanges',repair?'从本机缓存修复分流':rollback?'检查历史版本':'检查订阅更新',rollback?'确认回退':'保存更新');
      put('changeSummary',repair?'正在离线比对来源、节点与策略组…':rollback?'正在用内核校验所选版本…':'正在读取订阅并校验节点…');
      put('changeHelp','确认前不会保存。关闭窗口可取消本次预览。');
      $('clAccept').disabled=true;$('clCancel').focus();
      this.review={id:p.id,requestId:++this.serial,epoch:this.state.epoch,rollback};
      this.inFlight=repair?'repairRules':rollback?'previewRollback':'refreshProfile';
      const fields={id:p.id,requestId:this.review.requestId};
      if(repair)Object.assign(fields,{confirmed:true,revision:p.revision});
      if(rollback&&Number.isSafeInteger(p.revision))Object.assign(fields,{version:history?.version||1,revision:p.revision});
      this.send(this.inFlight,fields);
    }
    showChangeImpact(m){
      $('changeImpact')?.remove();
      const data=m.impact;
      if(!data)return;
      const path=m.plannedRoute?.length>1?'手选启动线路':'启动线路';
      const title={
        same:path+'保持不变',
        renamed:'启动节点保留，显示名称会变化',
        settings:'启动节点的连接参数会变化',
        switch:path+'会切换',
        unknown:'请核对启动线路'
      }[data.startup];
      if(typeof title!=='string')return;
      const lines=[],lost=data.pinRemoved+data.pinChanged;
      if(data.pinCount<0)lines.push('暂时无法核对托盘固定项');
      else if(lost>0){
        const reasons=[];
        if(data.pinRemoved)reasons.push(data.pinRemoved+' 个已移除');
        if(data.pinChanged)reasons.push(data.pinChanged+' 个参数变化');
        lines.push('托盘将取消固定 '+lost+' 个节点（'+reasons.join('，')+'）');
      }else if(data.pinCount>0)lines.push('托盘固定的 '+data.pinCount+' 个节点全部保留');
      if(data.onPathChanged>0)lines.push('启动线路上的 '+data.onPathChanged+' 个策略组有调整');
      if(data.beforeReady!==data.afterReady)lines.push('引擎支持的节点由 '+data.beforeReady+' 个变为 '+data.afterReady+' 个');
      if(data.rulesChanged)lines.push(data.beforeRules===data.afterRules?
        '订阅规则内容有调整，条数不变':'订阅规则由 '+data.beforeRules+' 条变为 '+data.afterRules+' 条');
      if(!lines.length&&data.startup==='same'&&m.sameBody)return;
      const review=lost>0||data.pinCount<0||data.onPathChanged>0||data.afterReady<data.beforeReady||
        data.rulesChanged&&data.providerSelected||!['same','renamed'].includes(data.startup);
      const view=el('aside','cl-change-impact'),copy=el('div');
      view.id='changeImpact';view.dataset.review=String(review);
      view.setAttribute('aria-label',m.rollback?'回退影响':'更新影响');
      copy.append(el('strong','',(m.rollback?'回退后，':'保存后，')+title));
      for(const line of lines)copy.append(el('div','',line));
      view.append(icon(review?'compare':'shield'),copy);
      $('changeGroups').before(view);
    }
    showChanges(m){
      this.open('clChanges',m.repair?'确认修复订阅规则？':m.rollback?'回退到这个版本？':'订阅变化',m.repair?'保存修复':m.rollback?'确认回退':'保存更新');
      this.review=null;
      put('changeSummary',m.name+'  ·  '+formatDate(m.updated)+'  ·  '+m.count+' 个节点通过校验'+(m.skipped?'，跳过 '+m.skipped+' 项':''));
      this.showChangeImpact(m);
      const groups=$('changeGroups');groups.replaceChildren();
      for(const [key,label] of [['added','新增'],['removed','移除'],['changed','参数变化']]){
        const n=m[key+'Count'],items=m[key]||[];
        const box=el('div','cl-change-group'),head=el('header');
        head.append(el('b','',String(n)),el('span','',label));box.append(head);
        for(const name of items){const row=el('div','',name);row.title=name;box.append(row)}
        if(!n||n>items.length)box.append(el('small','',n?'另有 '+(n-items.length)+' 个':'无变化'));
        groups.append(box);
      }
      const route=m.plannedRoute?.length?m.plannedRoute.join(' → '):m.selected;
      const prior=m.previousRoute?.length?m.previousRoute.join(' → '):'';
      $('changeChoice').hidden=false;put('changeNode',route);
      $('changeChoice').querySelector('span').textContent=m.plannedRoute?.length>1?'手选启动线路':'启动线路';
      $('changePrevious').hidden=!prior||prior===route;
      put('changePrevious',prior&&prior!==route?'原启动线路  ·  '+prior:'');
      this.showPolicyPreview(m,'changedPolicies');
      const note=m.rollback?'将恢复该版节点和策略，暂停定时更新并清除外部来源授权。当前版本会保留为新的上一版。':
        m.sameBody?'订阅正文未变，将刷新时间和用量，不覆盖已有的上一版。':'确认后会加密保留当前版本，可在“管理”中回退。';
      const automatic=m.impact?.automaticPath??(m.autoCount&&m.plannedRoute?.length>1);
      put('changeHelp',coverage(m)+note+(automatic?'启动时开启自动策略，实际出口可能变化。':'')+(this.state.running&&m.id===this.state.profileId?'正在使用的线路保持不变，下次启动生效。':'')+'预览两分钟内有效。');
      this.showSkips(m.reasons);
      this.callback={action:'commitChanges',fields:{id:m.id,ticket:m.ticket,confirmed:true}};
      $('clCancel').focus();
    }
    settings(){
      const s=this.state;if(!s)return;
      this.open('clSettings','网络与规则','保存设置');
      const n=s.network;
      $('clientPort').value=n.port;$('clientDns').value=n.dns;$('clientIPv6').checked=n.ipv6;$('clientRules').value=n.rules;
      $('clientCloseOld').checked=!!n.closeOld;
      $('dnsFilterPanel').hidden=typeof n.dnsFilter!=='string';$('dnsFilterPanel').open=false;
      $('clientDnsFilter').value=n.dnsFilter||'';this.dnsFilterInfo();
      this.discardDnsPreview();$('dnsImport').hidden=!this.localCheck||s.parallel||s.testing||s.libraryClosed||s.private||this.private;
      put('dnsHelp','端口 0 表示自动分配，只监听本机。DNS 仅影响星轨内核。'+(s.running?'当前为'+dns[s.applied?.dns]+'，改动在下次启动时生效。':''));
      put('ruleOutput','');$('previewHost').value='';
      for(const id of ['ruleNetwork','rulePort','ruleProcess'])$(id).value='';
      this.routeProfile=this.profile?.routeInfo?this.profile:null;
      const p=this.routeProfile,r=p?.routeInfo;
      $('sourceRouting').hidden=!p||(!r.total&&!p.useProvider);
      $('browseRoutes').hidden=!this.routeBook||!p||!r.total;
      $('ruleGroup').hidden=true;this.probedGroup='';
      const fallbacks={DIRECT:'直连',REJECT:'拒绝','REJECT-DROP':'丢弃',ORBIT:'所选节点'};
      put('defaultAction',r?.usable&&r.fallback&&!this.private?'兜底出口  ·  '+(fallbacks[r.fallback]||r.fallback):'');
      $('defaultAction').title=$('defaultAction').textContent;
      $('clientRoutes').checked=!!(r?.usable&&p.useProvider);
      $('clientRoutes').disabled=!r?.usable;
      $('routeOwner').title=p?.name||'';
      put('routeOwner',p?.name||'');
      $('routeProblems').open=false;
      const issues=(r?.warnings||[]).slice(0,10);
      $('routeIssues').replaceChildren(...issues.map(t=>el('li','',t)));
      $('routeProblems').hidden=!issues.length;
      this.routeDescription();
      this.ruleLink?.open();
      this.ruleMerge?.open();
      this.processRules?.open();
      this.ruleEdit?.sync();
    }
    routeDescription(){
      const r=this.routeProfile?.routeInfo,on=$('clientRoutes').checked;
      $('sourceRouting').dataset.using=String(on);
      put('nativeSourceHelp',!r?'':r.usable?(r.total+' 条规则'+(r.expanded>r.total?' · 展开后 '+r.expanded+' 条':'')+(r.geo?' · 离线地理库':'')+(on?'。本地规则未命中时沿用这份配置的分流。':'。未启用时，未命中的请求走所选节点。')):'有 '+(r.skipped||0)+' 条不兼容，或缺少最终匹配。已保留节点，仅采用本地规则。');
      put('localPriority','本机和私网优先直连，之后从上到下匹配本地规则，最多 256 条。'+(on?'未命中再查订阅规则。':'未命中走所选节点。')+'域名默认包含子域，前加 = 仅匹配完整域名。');
    }
    preview(){
      const port=$('rulePort'),p=this.routeProfile;
      if(!port.validity.valid){port.reportValidity();return}
      this.probedGroup='';$('ruleGroup').hidden=true;this.ruleLink?.probe(null);
      if(this.private||this.state?.private){
        this.previewRequest=0;put('ruleOutput','隐私模式已隐藏匹配条件与出口。');return;
      }
      this.previewRequest=++this.serial;
      const body={host:$('previewHost').value.trim(),rules:$('clientRules').value,requestId:this.previewRequest};
      if(this.state?.engine==='native'){
        Object.assign(body,{port:port.valueAsNumber||0,network:$('ruleNetwork').value,process:$('ruleProcess').value.trim()});
        if(p&&$('clientRoutes').checked)Object.assign(body,{id:p.id,useProvider:true,revision:p.revision});
      }
      put('ruleOutput','正在匹配…');
      this.send('preview',body);
    }
    // Keep the two confirmations bound to the same live route. A new ticket must
    // never silently replace the one the user saw in the first dialog.
    checkLocalExit(){
      const intent=this.callback?.localExit,s=this.state;
      if(!intent)return false;
      if(this.visible&&canRetire(s)&&s.localExitTicket===intent.ticket&&s.epoch===intent.epoch&&s.profileId===intent.id&&
        s.selected===intent.selected&&s.mode===intent.mode&&s.port===intent.port&&this.id===intent.view&&
        JSON.stringify([s.route,s.defaultPath])===intent.route)return true;
      this.close();this.notify('线路或接管状态已变化，请重新确认退出设置。');
      return false;
    }
    confirmLocalExit(){
      if(this.inFlight||!this.dialog.open||this.callback?.action!=='restore'||!this.checkLocalExit())return;
      const intent=this.callback.localExit;
      this.ask('退出时停用旧代理？','当前连接保持不变，星轨继续接管系统代理。\n\n'+
        '停止内核、退出星轨或手动结束接管时，星轨将关闭 Windows 手动代理，保留旧地址和例外列表。\n\n'+
        '仅本次接管有效。Clash Verge 等其他客户端会保留。','保存本次设置','retireLocal',{id:intent.id,ticket:intent.ticket});
      this.callback.localExit=intent;
      if(this.state.canWatchClashExit===true){
        const fields=this.callback.fields,box=el('input'),label=el('label','cl-exit-watch');
        box.type='checkbox';box.id='clWatchClashExit';
        box.onchange=()=>{
          if(box.checked)fields.watchClashExit=true;
          else delete fields.watchClashExit;
        };
        label.append(box,el('span','','3 分钟内退出 Clash Verge 时，若代理开关被关闭，尝试恢复一次。期间可能短暂直连或离线。'));
        $('clQuestion').append(label);
      }
      OrbitMotion.change($('clConfirm'),7);
    }
    // The summary is display-only. Only the native process can grant a handoff.
    openHandoff(s){
      this.ask(s.lease==='off'?'用星轨连接？':'切换到星轨？','','确认接管','takeover',
        {lease:s.lease,mode:s.mode,previous:s.selected,takeoverKey:s.takeoverKey});
      this.dialog.dataset.handoff='1';
      const question=$('clQuestion'),card=el('span','cl-handoff-card'),route=el('span','cl-handoff-route'),
        status=el('span','cl-handoff-status'),note=el('span','cl-handoff-note'),
        help=el('span','cl-handoff-help'),recheck=el('button','cl-handoff-recheck');
      status.setAttribute('role','status');
      recheck.type='button';recheck.append(icon('refresh'),'重新检查');
      recheck.onclick=()=>this.refreshHandoff();
      const controls=el('span','cl-handoff-controls');
      controls.append(status,recheck);card.append(route,controls,note);
      const waitButton=el('button','cl-wait-exit','准备退出 Clash Verge');
      waitButton.type='button';waitButton.hidden=true;
      waitButton.onclick=()=>this.prepareClashExit();
      question.replaceChildren(card,help,waitButton);
      this.handoff={route,status,note,help,recheck,waitButton};
      this.refreshHandoff();
    }
    prepareClashExit(){
      const v=this.handoff,s=this.state;
      if(!v||v.exitId||this.inFlight||s.proxyReview?.canWaitExit!==true||s.lease!=='external'||!this.drawHandoff())return;
      const requestId=++this.serial;
      v.exitId=requestId;v.exitPhase='testing';
      v.exitRoute={port:s.port,profile:s.profileId,original:s.takeoverKey};
      // If the shell was in the background, both the wake and the snapshot
      // can be missed. Ask for a fresh snapshot on return, without submitting.
      v.resume=()=>{
        if(this.handoff!==v||this.inFlight||v.terminal||!this.dialog.open||
           document.hidden||v.exitPhase==='testing'||performance.now()<(v.nextRead||0))return;
        v.nextRead=performance.now()+500;this.send('state');
      };
      window.addEventListener('focus',v.resume);
      document.addEventListener('visibilitychange',v.resume);
      v.exitTimer=setTimeout(()=>this.exitResult({requestId,phase:'expired'}),240000);
      this.drawHandoff();
      this.post({type:'clashExit',action:'prepare',epoch:s.epoch,takeoverKey:s.takeoverKey,requestId});
    }
    stopExit(v,phase){
      clearTimeout(v.exitTimer);clearTimeout(v.retry);
      v.exitPhase=phase;v.terminal=true;
    }
    // Only refresh the displayed state. This path never sends a takeover.
    refreshExit(v){
      if(this.handoff!==v||v.terminal||this.inFlight||!this.dialog.open||v.exitPhase!=='syncing')return;
      v.manual=false;
      const delays=[350,800,1600,2600];
      const step=()=>{
        if(this.handoff!==v||v.terminal||this.inFlight||!this.dialog.open||v.exitPhase!=='syncing')return;
        if(!delays.length){v.manual=true;this.drawHandoff();return}
        v.retry=setTimeout(step,delays.shift());
        this.send('state');
      };
      clearTimeout(v.retry);v.retry=setTimeout(step,0);
    }
    // Bind replies to one dialog, one off snapshot and one native deadline.
    rememberExit(v,r){
      const key=value=>typeof value==='string'&&/^[a-f0-9]{32}$/.test(value);
      if(!key(r.offKey)||!key(r.exitTicket)||r.offKey===v.exitRoute.original||
         (v.receipt&&(r.offKey!==v.receipt.offKey||r.exitTicket!==v.receipt.exitTicket))){
        this.stopExit(v,'changed');return;
      }
      const ms=r.remainingMs===undefined?119000:r.remainingMs;
      if(!Number.isSafeInteger(ms)||ms<=0||ms>120000){this.stopExit(v,'expired');return}
      const deadline=performance.now()+ms;
      if(!v.receipt||deadline<v.deadline){
        clearTimeout(v.exitTimer);v.deadline=deadline;
        v.exitTimer=setTimeout(()=>this.exitResult({requestId:v.exitId,phase:'expired'}),ms);
      }
      v.receipt={offKey:r.offKey,exitTicket:r.exitTicket};
    }
    exitResult(m){
      const v=this.handoff;
      if(!v||!v.exitId||m.requestId!==v.exitId||!this.dialog.open||this.inFlight||
         this.callback?.action!=='takeover'||v.terminal)return;
      if(m.phase==='waiting'){
        if(v.exitPhase==='testing')v.exitPhase='waiting';
      }else if(m.phase==='ready'){
        this.rememberExit(v,m);
      }else this.stopExit(v,['unavailable','expired','cancelled'].includes(m.phase)?m.phase:'changed');
      this.drawHandoff();
    }
    syncExit(v,s,f){
      if(v.terminal)return;
      if(v.receipt&&performance.now()>=v.deadline)return this.stopExit(v,'expired');
      const off=s.lease==='off',r=s.exitReview,route=v.exitRoute;
      if(!s.running||s.uncertain||s.tun?.active||s.pending||s.changedProfile||v.failed||
         s.epoch!==f.epoch||s.mode!==f.mode||s.selected!==f.previous||
         route.port!==s.port||route.profile!==s.profileId||
         (!off&&(v.sawOff||s.lease!=='external'||(s.takeoverKey&&s.takeoverKey!==route.original))))
        return this.stopExit(v,'changed');
      if(off){
        v.sawOff=true;
        if(r&&r.requestId===v.exitId){
          if(!Number.isSafeInteger(r.remainingMs))return this.stopExit(v,'changed');
          this.rememberExit(v,r);
          if(v.terminal)return;
        }
        // A partially rendered transition may still contain the external
        // marker. Only compare markers of successfully reviewed off states.
        if(s.takeoverKey&&s.proxyReview?.ready===true){
          if(v.observedKey&&v.observedKey!==s.takeoverKey)return this.stopExit(v,'changed');
          v.observedKey=s.takeoverKey;
        }
      }
      const receipt=v.receipt;
      if(receipt&&v.observedKey&&receipt.offKey!==v.observedKey)return this.stopExit(v,'changed');
      if(off&&receipt&&s.takeoverKey===receipt.offKey&&r?.requestId===v.exitId&&
         !s.busy&&!s.operation&&s.proxyReview?.ready===true){
        Object.assign(f,{lease:'off',takeoverKey:receipt.offKey,exitTicket:receipt.exitTicket});
        clearTimeout(v.retry);v.exitPhase='ready';return;
      }
      if((receipt||off)&&v.exitPhase!=='syncing'){
        v.exitPhase='syncing';this.refreshExit(v);
      }
    }
    drawClashExit(v,ready){
      const status={
        testing:'请在星轨窗口确认线路检测。检测通过前，请保持 Clash Verge 运行。',
        waiting:'星轨线路检测通过。请在 3 分钟内从 Clash Verge 的设置中退出，再回到这里。等待中不会修改系统代理。',
        syncing:'正在核对 Windows 代理状态和星轨线路。核对完成前不会接管。',
        ready:'Clash Verge 已退出，Windows 系统代理已关闭。请确认由星轨连接，接管前会复测线路。',
        changed:'当前设置、线路或原代理状态已变化。星轨没有修改系统代理，请关闭后重新检查。',
        expired:'等待已超时。请关闭后重新核对系统代理。',
        unavailable:'星轨线路没有通过检测。请保留当前代理，换一条星轨线路后重试。',
        cancelled:'已取消检测，星轨没有修改系统代理。关闭后可重新连接。'
      };
      const phase=v.exitPhase==='ready'&&!ready?'syncing':v.exitPhase;
      v.waitButton.hidden=true;v.recheck.hidden=phase!=='syncing'||!v.manual;v.note.hidden=true;
      v.recheck.onclick=()=>{this.refreshExit(v);this.drawHandoff()};
      v.status.dataset.stage=phase==='ready'?'ready':['testing','waiting','syncing'].includes(phase)?'pending':'blocked';
      v.status.textContent=({testing:'正在核对线路',waiting:'等待 Clash Verge 退出',syncing:'正在核对交接',ready:'可以连接星轨',expired:'等待已超时',cancelled:'已取消',unavailable:'线路未通过',changed:'需要重新检查'})[phase];
      v.help.replaceChildren(el('span','',status[phase]));
      if(v.terminal&&this.state.lease==='off')v.help.append(el('span','','系统代理已关闭。可从概览重新连接星轨，或打开原代理恢复联网。'));
      if(phase==='waiting')v.help.append(el('span','','原代理退出到确认连接之间，应用可能短暂离线或直连。'));
      $('clAccept').disabled=phase!=='ready'||!!this.inFlight;
      if(!this.inFlight)put('clAccept',phase==='ready'?'连接星轨':'确认接管');
      return phase==='ready'&&!this.inFlight;
    }
    clearHandoff(){
      if(!this.handoff)return;
      clearTimeout(this.handoff.exitTimer);clearTimeout(this.handoff.retry);
      if(this.handoff.resume){
        window.removeEventListener('focus',this.handoff.resume);
        document.removeEventListener('visibilitychange',this.handoff.resume);
      }
      if(this.handoff.exitId)this.post({type:'clashExit',action:'cancel',requestId:this.handoff.exitId});
      clearTimeout(this.handoff.timer);this.handoff=null;
      delete this.dialog.dataset.handoff;$('clQuestion').replaceChildren();
    }
    refreshHandoff(){
      const v=this.handoff;
      if(!v||this.inFlight||v.waiting||v.exitId||!this.dialog.open)return;
      this.error('');
      v.waiting=true;v.failed=false;
      this.drawHandoff();
      v.timer=setTimeout(()=>{
        if(this.handoff!==v||!v.waiting)return;
        v.waiting=false;v.failed=true;
        this.drawHandoff();
        this.error('本机检查超时。请确认内核运行正常，再重新检查。');
        $('clAccept').disabled=true;
      },6000);
      this.send('state');
    }
    drawHandoff(newState=false){
      const v=this.handoff,s=this.state;
      if(!v||!this.dialog.open||this.callback?.action!=='takeover')return;
      const review=s.proxyReview,external=s.lease==='external';
      const source=external?review?.name||'其他代理':'系统代理关闭';
      const port=review?.local&&Number.isInteger(review.port)&&review.port>0&&review.port<=65535?review.port:0;
      const fields=this.callback.fields;
      if(v.exitId)this.syncExit(v,s,fields);
      const changed=fields.mode!==s.mode||fields.previous!==s.selected||fields.epoch!==s.epoch||
        fields.lease!==s.lease||(!v.waiting&&fields.takeoverKey!==s.takeoverKey);
      if(newState&&v.waiting){
        clearTimeout(v.timer);v.waiting=false;
        if(!changed)fields.takeoverKey=s.takeoverKey;
      }
      const eligible=!!s.running&&!s.busy&&!s.uncertain&&!s.tun?.active&&['off','external'].includes(s.lease);
      const reason=changed?'当前代理或线路已变化。请关闭此窗口，重新确认切换信息。':
        review?.ready!==true||!eligible||typeof s.takeoverKey!=='string'||s.takeoverKey.length!==32?
        review?.reason||'暂时无法核实系统代理。请检查当前设置后重试。':'';
      const ready=!v.failed&&!v.waiting&&!reason;
      $('clAccept').disabled=!ready||!!this.inFlight;
      v.recheck.disabled=!!this.inFlight||v.waiting;
      const endpoint=(heading,name,detail)=>{
        const row=el('span','cl-handoff-end');
        row.append(el('span','',heading),el('b','',name),el('small','',detail));return row;
      };
      const label=external&&port?'本机端口 '+port:external?'外部代理':'未启用手动代理';
      const mode=modes[s.mode]||'当前';
      const routeKey=JSON.stringify([s.lease,source,label,s.port,mode,review?.canWaitExit]);
      if(v.routeKey!==routeKey){
        v.routeKey=routeKey;
        v.route.replaceChildren(endpoint('当前',external||s.lease==='off'?source:'设置已变化',external||s.lease==='off'?label:'请重新确认'),
          icon('arrow'),endpoint('接管后','星轨 · '+mode+'模式','127.0.0.1:'+s.port));
        const check=s.mode==='global'?'先通过当前线路检查 Cloudflare HTTPS。':
          s.mode==='rule'?'先按当前规则检查 Cloudflare HTTPS，此请求可能直连。':'接管前只检查本机端口。';
        v.help.replaceChildren(
          el('span','',external?(review?.canWaitExit?'稍后要关闭 Clash Verge，请先选下方「准备退出」。直接接管时请保持原代理运行。':'切换当前用户的 HTTP 和 HTTPS 代理。请保持原代理运行，避免自动改回。'):
            '开启 Windows HTTP 和 HTTPS 代理，无需启动其他代理软件。'),
          el('span','',check+(external?'检查失败会保留原代理。':'检查失败会保留原设置。')),
          el('span','','接管后会再检查端口，失败时尝试恢复。正常停止或退出时，'+
            (external?'星轨会恢复原设置。':'系统代理会恢复为关闭。')));
      }
      if(v.exitId)return this.drawClashExit(v,ready);
      v.waitButton.hidden=!(external&&review?.canWaitExit===true);
      v.waitButton.disabled=!ready||!!this.inFlight;
      const stage=v.waiting?'pending':v.failed?'failed':ready?'ready':'blocked';
      const message={pending:'正在核实本机设置…',failed:'需再次核验',ready:'本机检查通过',blocked:'暂时无法接管'}[stage];
      if(v.status.dataset.stage!==stage){
        v.status.dataset.stage=stage;
        v.status.replaceChildren(icon(ready?'shield':'signal'),message);
      }
      v.note.hidden=v.waiting||v.failed||!reason;
      v.note.textContent=v.note.hidden?'':reason;
      return ready;
    }
    proxyAction(afterArchive=null){
      const s=this.state;if(!s)return;
      if(s.testing){this.notify('测试模式不会改动系统代理');return}
      if(s.tun?.active&&!['owned','recoverable'].includes(s.lease)){this.notify('请先在代理页关闭 TUN');return}
      if(s.lease==='owned'||s.lease==='recoverable'){
        if(retired(s)){
          this.ask('现在关闭系统代理？','星轨将结束接管并关闭 Windows 手动代理，保留旧地址和例外列表。内核继续运行。若其他程序已改动设置，将保留现状。','关闭系统代理','restore',{});
          return;
        }
        if(s.trial?.active&&s.lease==='owned'){
          this.ask('结束试运行并恢复原代理？','星轨会核对当前 Windows 代理设置和原代理的监听进程。若已发生变化，将暂停恢复并保留现有设置。','结束并恢复','restore',{});
          return;
        }
        this.ask('恢复之前的系统代理？','星轨会先核对当前 Windows 代理设置。若其他程序已改动设置，将保留现状。','恢复代理',s.lease==='owned'?'restore':'recover',{});
        if(canRetire(s)){
          this.callback.localExit={id:s.profileId,epoch:s.epoch,ticket:s.localExitTicket,view:this.id,port:s.port,
            selected:s.selected,mode:s.mode,route:JSON.stringify([s.route,s.defaultPath])};
          $('clRetireLocal').hidden=false;
        }
        return;
      }
      if(s.lease==='conflict'&&s.archiveTicket){
        if(s.manualOff){
          const next=typeof afterArchive==='function'?afterArchive:null;
          this.ask('系统代理已关闭','Windows 已停用手动代理。归档旧记录后，星轨不会再用它恢复之前的代理设置。当前开关、地址和例外列表都会保留。'+
            (next?'\n\n下一步可确认由星轨重新连接，取消时系统代理仍保持关闭。':'\n\n需要联网时，请回到概览点「连接」。'),
            next?'归档并继续':'保留关闭并归档','archiveProxy',{ticket:s.archiveTicket});
          this.callback.afterArchive=next;return;
        }
        this.ask('保留当前 Windows 代理？','其他程序已更改系统代理，当前设置不再使用星轨旧端口。归档星轨旧备份后将保留现在的设置，星轨不会自动接管或还原旧设置。','保留现状并归档','archiveProxy',{ticket:s.archiveTicket});return;
      }
      if(['conflict','unsupported'].includes(s.lease)){
        this.notify(s.lease==='conflict'?'系统设置或备份已变化，请检查 Windows 代理设置。':'检测到自动配置或管理策略，可单独使用本机端口。');return;
      }
      if(!s.running){this.navigate('profiles');this.notify('先启动一份配置，再选择是否接管系统代理。');return}
      if(s.proxyReview)return this.openHandoff(s);
      this.ask('接管 Windows 系统代理？',(s.lease==='external'?'请保持原代理运行，避免其他客户端自动改回设置。\n\n':'')+
        '将当前用户的 HTTP 和 HTTPS 代理指向 127.0.0.1:'+s.port+'。当前为'+modes[s.mode]+'模式。'+
        (s.mode==='global'?'先通过当前线路检查 Cloudflare HTTPS。':s.mode==='rule'?'先按当前规则检查 Cloudflare HTTPS，可能直连。':'接管前只检查本机端口。')+
        '检查失败会保留原代理。\n\n接管后会再检查端口，失败时尝试恢复。正常停止或退出时恢复原设置。','确认接管','takeover',{lease:s.lease,mode:s.mode,previous:s.selected,takeoverKey:s.takeoverKey});
    }
    changeMode(mode,plain=false){
      if(mode===this.state.mode)return;
      if(this.ruleLink?.beforeMode(mode))return;
      if(this.state.running&&this.state.lease==='owned'){
        if(plain===true){
          const plan={rule:['日常上网','需要走线路的网站按现有规则连接，其他网站可能直接访问。'],global:['统一线路','交给星轨处理的新连接会优先走所选线路，可能使用更多订阅流量。'],direct:['直接上网','交给星轨处理的新连接将不再使用线路，网站可能看到你本地网络的地址。']}[mode];
          if(plan)this.ask('使用“'+plan[0]+'”？',plan[1]+' 已有连接可能保持原来的方式。','使用此方案','mode',{mode});
          return;
        }
        this.ask('切换到'+modes[mode]+'模式？',mode==='direct'?'新连接将直接访问目标，不经代理节点。':'使用系统代理的新连接会按所选模式转发。','切换模式','mode',{mode});
      }else this.send('mode',{mode});
    }
    library(){
      if(!this.state?.libraryClosed||this.state.busy||this.dialog.open)return;
      this.ask('打开本机代理库？','将读取星轨在本机加密保存的配置，并恢复你已开启的定时更新。\n\n打开代理库后仍由你决定是否启动内置引擎、接管系统代理。','打开代理库','openLibrary',{});
    }
    applyProfile(){
      const p=this.profile,s=this.state;
      if(!s?.running||s.engine!=='native'||s.busy||!p||s.uncertain)return;
      const same=this.active,port=s.network?.port||s.port;
      const title=same?'应用最新设置？':'切换到这份配置？';
      const action=same?'立即应用':'切换配置';
      const changes=(port===s.port?'保留本机端口 '+port+'。':'本机端口将由 '+s.port+' 改为 '+port+'。')+'校验通过后，现有连接会断开。校验失败时继续使用原配置。';
      const fields={id:p.id,previousId:s.profileId,previous:s.selected,revision:p.revision,epoch:s.epoch};
      if(!p.autoCount)return this.ask(title,'“'+p.name+'”  ·  '+p.selected+'\n\n'+changes,action,'applyProfile',fields);
      this.startConsent(title,action,p);
      this.applyFields=fields;
      put('startFoot',changes+'上次授予的自动测速权限不会沿用。');
      $('clCancel').focus();
    }
    offerStart(){
      const s=this.state,p=this.profile;
      if(!s||!this.visible||s.running||s.parallel||s.testing||s.busy||s.operation||this.inFlight||this.dialog.open)return;
      if(s.libraryClosed){this.library();return}
      if(s.runtimeMissing||s.fault||!p||$('powerToggle').disabled){
        this.navigate('profiles');this.notify('请先在代理页确认配置和可用线路。');return;
      }
      if(p.autoCount){this.power();return}
      this.ask('启动星轨内核？','“'+p.name+'”  ·  '+(p.selected||'已选线路')+
        '\n\n仅启动本机代理端口。Windows 系统代理保持原设置。','启动内核','start',{id:p.id,revision:p.revision});
    }
    // Only the overview asks to continue from a local start to the existing Windows review.
    connectStart(onSent){
      const p=this.profile,s=this.state;
      if(!s||!p||s.running||s.busy||s.operation||s.testing||s.parallel||s.libraryClosed||
        this.dialog.open||this.inFlight||$('powerToggle').disabled)return;
      const intent={id:p.id,revision:p.revision,epoch:s.epoch,onSent};
      if(p.autoCount){
        this.startConsent('连接星轨','继续',p);
        this.connectIntent=intent;
        put('startFoot','先启动本机内核，再确认是否使用星轨作为 Windows 系统代理。自动测速仅对本次启动有效。');
        return;
      }
      const requestId=++this.serial;
      if(onSent({...intent,requestId}))this.send('start',{id:p.id,revision:p.revision,requestId});
    }
    disconnect(){
      const s=this.state;
      if(!s?.running||s.busy||s.operation||s.testing||s.parallel||this.inFlight||this.dialog.open||
         s.trial?.active||s.tun?.trialBusy||!(s.lease==='owned'||s.tun?.active))return;
      const detail=retired(s)?'将关闭 Windows 手动代理，保留旧地址和例外列表。':
        s.lease==='owned'?'星轨会先恢复之前的 Windows 系统代理。恢复失败时将保留内核运行。':'';
      this.ask('断开星轨连接？',detail+(s.tun?.active?'将关闭本次 TUN 虚拟网卡。':'')+
        '停止星轨内核会中断使用它的连接，已保存的订阅和配置会保留。','断开连接','stop',{},true);
      this.callback.disconnect={id:s.profileId,lease:s.lease,tun:!!s.tun?.active};
    }
    power(){
      const s=this.state;
      if(s?.running)this.ask('停止独立内核？',(retired(s)?'将关闭 Windows 手动代理，保留旧地址和例外列表。':s.lease==='owned'?'将先恢复原来的系统代理设置。':'')+(s.tun?.active?'同时关闭本次 TUN 虚拟网卡。':'')+'星轨的活动连接会中断，已保存的配置会保留。','停止内核','stop',{},true);
      else if(this.profile?.autoCount)this.startConsent('启动独立内核','启动内核',this.profile);
      else if(this.profile)this.send('start',{id:this.id});
    }
    startConsent(title,action,p){
        const s=this.state,limit=s.autoLimit||512,many=p.autoChecks>limit;
        this.open('clStart',title,action);
        this.applyFields=null;
        this.startId=p.id;this.startRevision=p.revision;
        put('startName',p.name);
        put('startHint','已保留 '+p.groupCount+' 个策略组，其中 '+p.autoCount+' 个支持自动策略。默认由你手动选线，启动时不会对这些组批量测速。');
        $('autoPolicies').checked=false;$('autoPolicies').disabled=!!(s.testing||many);
        put('autoHint',many?'本次包含 '+p.autoChecks+' 个检测项，超过上限 '+limit+'。请以手动模式启动。':
          s.testing?'测试环境禁用外网自动测速。':'启动时会经各组成员向 Cloudflare 发起约 '+p.autoChecks+' 项检测。此后按需每 10 分钟复测，自动切换可能改变出口 IP。');
        put('startFoot','仅本次启动有效。系统代理保持不变，接管需要单独确认。');
        $('clAccept').focus();
    }
    async submit(join=false){
      if(!this.dialog.open||this.inFlight)return;
      if(join&&(!this.joinReady()||$('clJoin').hidden||$('clJoin').disabled||this.state.busy||this.state.operation))return;
      if(this.handoff&&!this.drawHandoff())return;
      if(this.callback?.checkPlan&&!this.callback.checkPlan()){
        this.error('连接或保护设置已变化，请返回上网方案重新选择。');
        this.callback.checkPlan=()=>false;
        $('clAccept').disabled=true;
        return;
      }
      if(this.callback?.ruleStamp&&!this.ruleLink?.checkMode())return;
      if(this.callback?.localExit&&!this.checkLocalExit())return;
      this.error('');
      if(this.panel==='clSources'){await this.submitSources();return}
      let command;
      if(this.panel==='clStart')command={action:this.applyFields?'applyProfile':'start',fields:{id:this.startId,revision:this.startRevision,...this.applyFields,
        automatic:$('autoPolicies').checked&&!$('autoPolicies').disabled,confirmed:true}};
      if(this.panel==='clConfirm'||this.panel==='clChanges'||this.panel==='clInspect')command=this.callback;
      if(this.panel==='clImport'){
        if(this.source==='verge'){
          this.startImport('copyVerge',{confirmed:true,name:$('importName').value.trim()||'Clash Verge 本地副本'});
          return;
        }
        const remote=this.source==='remote';
        let source=remote?$('importUrl').value.trim():$('importContent').value.trim();
        if(this.source==='file'){
          const file=$('importFile').files[0];if(!file)return this.error('请先选择文件。','importFile');
          if(file.size>2097152)return this.error('文件超过 2 MiB。','importFile');
          if(/^profiles\.ya?ml$/i.test(file.name))return this.error('请选择含节点的配置文件，不能导入订阅索引。','importFile');
          const current=()=>this.dialog.open&&this.panel==='clImport'&&this.source==='file'&&file===$('importFile').files[0];
          this.inFlight='loadingFiles';this.importBusy(true);
          try{source=new TextDecoder('utf-8',{fatal:true}).decode(await file.arrayBuffer())}
          catch{if(!current())return;this.inFlight='';this.importBusy(false);return this.error('无法读取文件。请检查 UTF-8 编码。','importFile')}
          if(!current())return;
          this.inFlight='';this.importBusy(false);
        }
        const field=remote?'importUrl':this.source==='file'?'importFile':'importContent';
        if(!source.trim())return this.error(remote?'请粘贴订阅地址。':'请选择或粘贴配置。',field);
        if(remote&&window.OrbitNative){try{source=OrbitNative.unpack(source)}catch(error){return this.error(error.message,field)}}
        if(remote&&!/^https:\/\//i.test(source))return this.error('仅支持 HTTPS 订阅链接。',field);
        if(!remote&&new Blob([source]).size>2097152)return this.error('配置超过 2 MiB。',field);
        const name=$('importName').value.trim();
        $('importUrl').value=$('importContent').value=$('importFile').value='';
        this.startImport('import',{name,source,remote});return;
      }
      if(this.panel==='clEdit')command={action:'edit',fields:{id:this.editId,revision:this.editRevision,name:$('renameProfile').value.trim(),interval:+$('intervalProfile').value}};
      if(this.panel==='clSettings'){
        const port=Number($('clientPort').value);
        if($('clientPort').validity.badInput||!Number.isInteger(port)||port!==0&&(port<1024||port>65535))return this.error('请输入 1024 至 65535 之间的端口，填 0 自动分配。','clientPort');
        command={action:'network',fields:{port,ipv6:$('clientIPv6').checked,closeOld:$('clientCloseOld').checked,dns:$('clientDns').value,rules:$('clientRules').value}};
        if(!$('dnsFilterPanel').hidden)command.fields.dnsFilter=$('clientDnsFilter').value;
        const p=this.routeProfile;
        if(p&&!!p.useProvider!==$('clientRoutes').checked)Object.assign(command.fields,{confirmed:true,id:p.id,revision:p.revision,useProvider:$('clientRoutes').checked});
      }
      if(!command)return;
      if(command.action==='commitImport'&&command.preview){
        const requestId=++this.serial;
        command.fields.requestId=command.requestId=requestId;
        command.join=join?{...command.preview,epoch:this.state.epoch,requestId,at:performance.now()}:null;
        $('clJoin').disabled=true;
      }
      if(command.action==='archiveProxy'&&(this.state.lease!=='conflict'||this.state.archiveTicket!==command.fields.ticket||
        this.state.epoch!==command.fields.epoch||this.state.busy||this.state.operation||this.state.tun?.active)){
        this.error('代理设置已变化，请关闭窗口后重新核对。');$('clAccept').disabled=true;return;
      }
      if(command.action==='takeover'){
        const f=command.fields,s=this.state;
        if(f.takeoverKey!==s.takeoverKey||f.epoch!==s.epoch||f.mode!==s.mode||f.previous!==s.selected||f.lease!==s.lease){
          this.error('当前代理或线路已变化，请关闭此窗口后重新确认。');
          $('clAccept').disabled=true;return;
        }
        f.requestId=++this.serial;
        this.takeoverRequest={requestId:f.requestId,epoch:f.epoch,stopping:false};
        put('clAccept','正在检查…');
        if(this.handoff)this.handoff.recheck.disabled=true;
      }
      if(command.action==='stop'&&this.callback?.disconnect){
        const d=this.callback.disconnect,s=this.state;
        if(!s.running||s.epoch!==command.fields.epoch||s.lease!==d.lease||s.profileId!==d.id||
            !!s.tun?.active!==d.tun||s.busy||s.operation||s.trial?.active||s.testing||s.parallel||s.tun?.trialBusy){
          this.error('连接状态已变化，请返回概览重新确认。');$('clAccept').disabled=true;return;
        }
      }
      if(command.action==='start'&&this.connectIntent){
        const i=this.connectIntent,s=this.state,requestId=++this.serial;
        if(s.running||s.epoch!==i.epoch||s.busy||s.operation||s.testing||s.parallel||s.libraryClosed||
           this.id!==i.id||this.profile?.revision!==i.revision||command.fields.id!==i.id||
           !i.onSent({...i,requestId})){
          this.error('配置或连接状态已变化，请返回概览重试。');$('clAccept').disabled=true;return;
        }
        command.fields.requestId=requestId;
        this.connectIntent=null;
      }
      if(command.action==='start'&&this.callback){
        const f=command.fields,s=this.state;
        if(s.running||s.epoch!==f.epoch||this.id!==f.id||this.profile?.revision!==f.revision){
          this.error('配置或运行状态已变化，请关闭窗口后重新确认。');$('clAccept').disabled=true;return;
        }
      }
      if(this.callback?.localExit)$('clRetireLocal').hidden=true;
      if(command.action==='retireLocal')put('clAccept','正在核对…');
      this.inFlight=command.action;$('clAccept').disabled=true;
      this.send(command.action,command.fields);
    }
  }
})();
