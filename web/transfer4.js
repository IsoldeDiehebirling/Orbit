'use strict';
// The renderer sees disposable row keys and public counts only. The source
// configuration, selected file names and optional URLs stay in the native host.
window.OrbitTransfer=(()=>{
  const el=(tag,cls,label)=>{
    const node=document.createElement(tag);
    if(cls)node.className=cls;
    if(label!==undefined)node.textContent=label;
    return node;
  };
  function button(cls,text,run){
    const b=el('button',cls,text);b.type='button';b.addEventListener('click',run);return b;
  }
  function icon(id){
    const ns='http://www.w3.org/2000/svg',svg=document.createElementNS(ns,'svg'),use=document.createElementNS(ns,'use');
    use.setAttribute('href','#ic-'+id);svg.append(use);svg.setAttribute('aria-hidden','true');return svg;
  }
  const label=(n,s)=>n+' '+s;
  const verbs={scanVerge:'正在读取清单',previewVerge:'正在校验缓存',saveVerge:'正在加密保存'};
  const fmt=new Intl.DateTimeFormat('zh-CN',{year:'numeric',month:'short',day:'numeric'});
  const validKey=x=>typeof x==='string'&&/^[0-9a-f]{32}$/.test(x);

  const count=n=>Number.isSafeInteger(n)&&n>=0;
  const ratio=(n,d)=>count(n)&&count(d)&&n<=d?n+' / '+d:count(n)?String(n):'—';
  // Never use a profile name to correlate choices. The native host returns
  // a summary for each validated request in order, with no paths or URLs.
  function auditCard(r){
    const a=r.audit||{},notes=[],context=[];
    const row=el('section','tv-row tv-review'),top=el('div','tv-profile'),caption=el('div','tv-caption');
    const title=el('strong','',r.name);
    row.setAttribute('aria-label',r.name);
    const source=a.remote===true?'订阅缓存':a.remote===false?'本地文件':'';
    const subtitle=[a.active?'原客户端当前配置':'',source,r.link?(r.autoUpdate?'保留 HTTPS 来源 · 每 24 小时更新':'保留 HTTPS 来源 · 手动更新'):'仅副本'].filter(Boolean).join(' · ');
    caption.append(title,el('small','',subtitle));
    top.append(caption);row.append(top);
    const grid=el('dl','tv-grid');
    function add(title,value,limited){
      const unit=el('div','tv-unit');
      if(limited)unit.dataset.limited='true';
      unit.append(el('dt','',title),el('dd','',value));grid.append(unit);
    }
    add(count(r.ready)?'节点支持':'保留节点',count(r.ready)?ratio(r.ready,r.count):ratio(r.count),r.ready<r.count);
    add('策略组保留',ratio(r.groups,a.groupTotal),r.groups<a.groupTotal||a.groupPartial>0||a.groupTotal===-1);
    add('规则识别',r.totalRules===0?'无规则':ratio(r.acceptedRules,r.totalRules),r.totalRules>0&&!r.canRoute);
    add('选线还原',a.choiceTotal===0?'无记录':a.choiceTotal===-1?'待核对':ratio(r.choices,a.choiceTotal),
      a.choiceTotal===-1||r.choices<a.choiceTotal);
    row.append(grid);
    if(r.ready===0)notes.push('本机引擎不支持这份配置中的节点，仅可保存副本');
    else if(r.unsupported)notes.push('启动线路暂不支持，使用前请改选其他节点');
    else if(count(r.ready)&&r.ready<r.count)notes.push('本机支持 '+label(r.ready,'个节点')+'，其余节点暂不可用');
    if(r.skipped)notes.push('已跳过 '+label(r.skipped,'个无效节点'));
    if(a.groupTotal===-1)notes.push('无法核对原策略组总数');
    else if(count(r.groups)&&r.groups<a.groupTotal)notes.push((a.groupTotal-r.groups)+' 个策略组未保留');
    if(a.groupPartial>0)notes.push(a.groupPartial+' 个策略组的成员不完整');
    if(a.choiceHadGlobal&&!a.choiceGlobal)notes.push('原全局选择未还原，请核对默认线路');
    if(a.choiceTotal===-1)notes.push('无法读取原选线记录，请重新选择线路');
    else if(count(r.choices)&&r.choices<a.choiceTotal)notes.push((a.choiceTotal-r.choices)+' 条原选线记录未还原，请核对重复或失效的选择');
    if(r.totalRules&&!r.canRoute)notes.push('规则集不完整，整组暂不可用');
    if(r.external)notes.push(r.audit?'未额外加载外部节点源或规则源':'外部节点源未读取');
    const extras=[a.script&&'脚本',a.merge&&'合并配置',a.patches&&'局部增强'].filter(Boolean);
    if(extras.length)notes.push('检测到'+extras.join('、')+'引用，未执行或应用');
    if(a.network)context.push('沿用星轨网络设置');
    if(a.ruleSources)context.push('原配置声明了规则源');
    if(a.groupAuto>0)context.push('含 '+a.groupAuto+' 个自动策略组');
    if(a.choiceGlobal)context.push('已还原全局选择');
    if(r.totalRules&&r.canRoute)context.push('订阅规则可选用');
    if(!r.audit&&!count(r.ready))notes.push('缺少完整兼容性数据，使用前请核对节点和规则');
    if(r.notes&&!notes.length)notes.push('部分设置已按兼容范围整理，使用前请核对');
    const state=r.ready===0?'copy':notes.length?'review':'ok';
    row.dataset.verdict=state;
    const badge=el('span','tv-verdict',state==='ok'?'可迁移':state==='copy'?'仅可保存':'需复查');
    top.append(badge);
    if(notes.length){
      row.tabIndex=-1;
      const warnings=el('ul','tv-findings');
      for(const note of notes)warnings.append(el('li','',note));
      row.append(warnings);
    }
    if(context.length)row.append(el('p','tv-context',context.join(' · ')));
    return row;
  }

  class Transfer{
    constructor(client){
      this.c=client;this.pending=null;this.ticket='';this.rows=[];this.dialog=null;
      this.entry=button('cl-link','迁移',()=>this.open());
      this.entry.id='transferVerge';this.entry.title='从 Clash Verge 迁移';
      this.entry.setAttribute('aria-label',this.entry.title);this.entry.hidden=true;
      document.getElementById('addProfile')?.before(this.entry);
      this.sync();
    }
    allowed(){
      const s=this.c.state;
      return !!(s&&!s.runtimeMissing&&!s.testing&&!s.parallel&&!s.libraryClosed&&!s.fault);
    }
    sync(){
      this.entry.hidden=!this.allowed();
      this.entry.disabled=!!this.c.state?.busy;
      if(this.dialog?.open){
        if(!this.allowed()||this.c.private||this.c.state.private||!this.c.visible||this.c.state.epoch!==this.epoch||this.c.page!==this.page)this.close();
        else {this.controls();this.advance()}
      }
    }
    open(){
      if(this.c.private||this.c.state?.private){this.c.notify('隐私模式下无法查看迁移清单。','warn');return false}
      if(!this.allowed()||this.c.state.busy||!this.c.visible||this.dialog?.open||
          this.c.dialog?.open||document.querySelector('dialog[open]'))return false;
      this.page=this.c.page;this.epoch=this.c.state.epoch;
      this.lastFocus=document.activeElement;
      const modal=this.dialog=el('dialog');modal.id='transferVergeDialog';
      modal.setAttribute('aria-labelledby','tvTitle');modal.setAttribute('aria-describedby','tvHelp');
      modal.addEventListener('cancel',e=>{e.preventDefault();if(!this.saving)this.close()});
      modal.addEventListener('keydown',e=>e.stopPropagation());
      const head=el('div','tv-head'),title=el('h2','','从 Clash Verge 迁移');
      title.id='tvTitle';
      this.exit=button('tv-exit','',()=>this.close());this.exit.setAttribute('aria-label','取消并关闭');
      this.exit.append(icon('close'));
      head.append(icon('stack'),title,this.exit);
      this.steps=el('ol','tv-steps');
      ['读取清单','选择配置','确认保存'].forEach((name,i)=>{
        const row=el('li');row.append(el('span','',String(i+1)),name);this.steps.append(row);
      });
      this.body=el('div','tv-body');this.body.tabIndex=-1;
      this.help=el('p','tv-help');this.help.id='tvHelp';
      this.content=el('div','tv-content');
      this.body.append(this.help,this.content);
      this.error=el('p','tv-error');this.error.setAttribute('role','alert');this.error.hidden=true;
      const foot=el('div','tv-footer');
      this.status=el('span','tv-status');this.status.setAttribute('role','status');
      this.back=button('tv-back','取消',()=>this.close());
      this.ok=button('tv-accept','',()=>this.accept());
      this.quick=button('tv-quick','一键迁移订阅',()=>this.accept(true));
      foot.append(this.status,this.back,this.ok,this.quick);
      modal.append(head,this.steps,this.body,this.error,foot);document.body.append(modal);
      this.consent();modal.showModal();this.back.focus({preventScroll:true});
      return true;
    }
    discard(ticket=this.ticket){
      if(validKey(ticket))this.c.send('discard',{ticket});
      if(this.ticket===ticket)this.ticket='';
    }
    close(){
      if(!this.dialog)return;
      clearTimeout(this.timer);this.timer=0;
      if(!this.saving)this.discard();
      this.ticket='';this.pending=null;this.quickMode=false;this.rows=[];this.picked=0;
      this.dialog.close();this.dialog.remove();this.dialog=null;
      this.content.replaceChildren();this.error.textContent='';this.filter=null;
      if(this.c.visible&&this.lastFocus?.isConnected&&!this.lastFocus.disabled)this.lastFocus.focus({preventScroll:true});
      this.lastFocus=null;
    }
    setStep(n,text){
      this.stage=n;this.rows=[];this.expired=false;this.picked=0;
      this.help.textContent=text;this.error.hidden=true;this.error.textContent='';
      this.content.replaceChildren();this.body.scrollTop=0;
      this.dialog.dataset.stage=n;
      [...this.steps.children].forEach((li,i)=>{
        if(i===n)li.setAttribute('aria-current','step');else li.removeAttribute('aria-current');
        li.classList.toggle('tv-done',i<n);
      });
      if(this.dialog.open)this.body.focus({preventScroll:true});
    }
    consent(){
      this.quickMode=false;this.omitted=0;this.daily=false;
      this.setStep(0,'一键迁移本机可用的订阅，保留原 HTTPS 链接。已有的链接会跳过。');
      const list=el('ul','tv-checks');
      for(const [sym,title,text] of [
        ['shield','原来的网络保持不变','读取本机缓存，校验后加密保存。不会更改 Clash Verge、执行脚本或切换代理。需要复查时会先让你确认。']
      ]){
        const row=el('li'),group=el('div');group.append(el('b','',title),el('p','',text));
        row.append(icon(sym),group);list.append(row);
      }
      const row=el('li'),choice=el('label','tv-daily'),copy=el('div');
      this.schedule=el('input');this.schedule.type='checkbox';this.schedule.checked=true;this.schedule.setAttribute('aria-label','每 24 小时自动检查更新');
      copy.append(el('b','','每 24 小时自动检查更新'),el('p','','仅用于一键迁移的新订阅。到期时星轨会访问原链接，已到期的可能立即检查。'));
      choice.append(this.schedule,copy);row.append(choice);list.append(row);
      this.content.append(list);
      this.alt=button('tv-alt','仅导入当前配置或手动选文件',()=>{
        if(this.pending||this.c.state.busy)return;
        this.close();this.c.add('verge');
      });
      this.alt.append(icon('right'));this.content.append(this.alt);
      this.controls();
    }
    showError(text){
      this.error.hidden=false;this.error.textContent=text;this.error.scrollTop=0;
    }
    deadline(){
      clearTimeout(this.timer);
      this.timer=setTimeout(()=>{
        if(!this.dialog?.open||this.saving)return;
        this.expired=true;this.discard();this.controls();
        this.showError('两分钟已过，之前的选择已失效。请重新读取清单。');
      },120000);
    }
    select(m){
      this.setStep(1,'选择要复制的配置。勾选「保留来源」后可手动更新。');
      this.ticket=m.ticket;this.capacity=m.capacity;
      this.filter=null;
      if(m.rows.length>8){
        const f=this.filter=el('input','tv-search');f.type='search';f.placeholder='搜索配置名称';f.autocomplete='off';f.spellcheck=false;
        f.setAttribute('aria-label',f.placeholder);f.maxLength=100;
        f.addEventListener('input',()=>this.controls());this.content.append(f);
      }
      const tools=el('div','tv-tools');
      this.total=el('span');tools.append(this.total);
      this.all=button('tv-alt','全选',()=>{
        const select=!this.picked;
        this.rows.forEach((r,i)=>{
          r.box.checked=select&&i<this.capacity;
          if(r.keep)r.keep.checked=false;
        });
        this.controls();
      });
      tools.append(this.all);this.content.append(tools);
      const list=el('div','tv-list');
      for(const row of m.rows){
        const item=el('div','tv-row'),name=el('label','tv-pick'),box=el('input');
        box.type='checkbox';box.setAttribute('aria-label','复制 '+row.name);
        const cols=el('div','tv-name'),line=el('div'),title=el('strong','',row.name);
        line.append(title);
        if(row.active)line.append(el('small','tv-current','原客户端当前配置'));
        let subtitle=row.remote?'订阅缓存':'本地文件';
        if(row.updated>0)subtitle+=' · '+fmt.format(row.updated);
        cols.append(line,el('p','',subtitle));
        name.append(box,cols);item.append(name);
        let keep;
        if(row.canKeep&&!row.existing&&!row.duplicate){
          const label=el('label','tv-link');
          keep=el('input');keep.type='checkbox';keep.setAttribute('aria-label','保留 '+row.name+' 的 HTTPS 来源');
          keep.addEventListener('change',()=>this.controls());
          label.append(keep,'保留来源');item.append(label);
        }else item.append(el('span','tv-only',row.existing?'已在星轨':row.duplicate?'链接重复':'仅副本'));
        box.addEventListener('change',()=>{if(keep&&!box.checked)keep.checked=false;this.controls()});
        this.rows.push({item,box,keep,key:row.key,name:row.name});list.append(item);
      }
      this.content.append(list);
      if(m.skipped)this.content.append(el('p','tv-note',m.skipped+' 项无法安全识别或超出上限，未列入清单。'));
      if(!this.rows.length||!m.capacity){
        this.content.append(el('p','tv-note',m.capacity?'清单中没有可迁移的本地配置或订阅。':'配置库已满，释放位置后再试。'));
      }
      if(this.quickMode){
        const available=this.rows.filter((r,i)=>r.keep&&m.rows[i].remote===true&&
          m.rows[i].canKeep===true&&m.rows[i].existing===false&&m.rows[i].duplicate===false);
        if(available.length&&available.length<=this.capacity){
          for(const r of available)r.box.checked=r.keep.checked=true;
          this.omitted=this.rows.length-available.length+(count(m.skipped)?m.skipped:0);
          this.help.textContent='正在核对新订阅和原始链接…';
        }else{
          this.quickMode=false;this.daily=false;
          this.help.textContent=available.length?'剩余位置不足，尚未保存。请手动选择要保留的订阅和来源。':
            m.rows.length&&m.rows.every(r=>r.existing)?'所有订阅都已在星轨中，无需重复迁移。':
            '没有可一键迁移的新链接。如需保存本地副本，请手动选择。';
        }
      }
      this.controls();this.deadline();
    }
    review(m){
      this.setStep(2,'确认后将整批加密保存到星轨配置库。请先核对兼容性和未还原的选线。');
      this.ticket=m.ticket;this.rows=m.rows;
      const list=el('div','tv-list');
      let nodes=0,links=0,risk=0;
      for(const r of m.rows){
        nodes+=r.count;if(r.link)links++;
        const card=auditCard(r);list.append(card);
        if(card.dataset.verdict!=='ok')risk++;
      }
      const tally=el('div','tv-tally');
      tally.append(icon('shield'),label(nodes,'个节点')+' · '+label(links,'个 HTTPS 来源'));
      this.reselect=button('tv-alt','重新读取清单',()=>{
        if(this.pending||this.c.state.busy)return;
        clearTimeout(this.timer);this.discard();this.consent();this.accept();
      });
      tally.append(this.reselect);
      const scheduled=m.rows.filter(r=>r.autoUpdate).length;
      const reminder=scheduled?scheduled+' 份订阅每 24 小时检查更新。':links?'保留的订阅地址仅用于手动更新。':'仅保存本地副本，未保留订阅地址。';
      if(this.quickMode){
        this.quickMode=m.quickSafe===true&&!risk&&m.rows.every(r=>r.link===true&&r.autoUpdate===this.daily&&r.ready>0&&r.ready===r.count);
        if(!this.quickMode)this.help.textContent='已选好 '+links+' 份订阅，原链接会保留。请核对下方详情后确认保存。'+(this.omitted?'另跳过 '+this.omitted+' 项。':'');
      }
      this.content.append(tally);
      if(risk){
        const tip=el('div','tv-caution');
        const first=list.querySelector('[data-verdict]:not([data-verdict="ok"])');
        const jump=button('tv-jump','查看',()=>{
          if(!first?.isConnected)return;
          first.focus({preventScroll:true});first.scrollIntoView({block:'start',inline:'nearest'});
        });
        jump.setAttribute('aria-label','定位首份需要复查的配置');jump.append(icon('right'));
        tip.append(icon('shield'),el('span','',risk+' 份配置需复查。保存不会启动内核或更改当前线路。'),jump);
        this.content.append(tip);
      }
      this.content.append(list,el('p','tv-note',reminder+'脚本、监听端口和控制设置均不迁移。'));
      this.controls();this.deadline();
    }
    get saving(){return this.pending?.action==='saveVerge'}
    controls(){
      if(!this.dialog)return;
      const selected=this.stage===1;
      const busy=!!this.pending||!!this.c.state?.busy;
      this.dialog.setAttribute('aria-busy',String(!!this.pending));
      this.back.disabled=this.exit.disabled=this.saving;
      this.quick.hidden=this.stage!==0;
      if(!this.stage)this.quick.disabled=this.schedule.disabled=this.alt.disabled=busy;
      if(this.stage===2)this.reselect.disabled=busy;
      if(selected){
        this.picked=this.rows.filter(x=>x.box.checked).length;
        const query=this.filter?.value?.trim().toLowerCase()||'';
        const shown=this.rows.filter(r=>!query||r.name.toLowerCase().includes(query));
        const hiddenSelected=this.picked-shown.filter(r=>r.box.checked).length;
        this.total.textContent='已选 '+this.picked+' / '+this.rows.length+' 份'+(query?' · 匹配 '+shown.length+' 份':'')+
          (hiddenSelected?' · 已选中另 '+hiddenSelected+' 份':'');
        this.all.hidden=!this.rows.length||!this.capacity||!!query;
        this.all.disabled=busy||this.expired;
        this.all.textContent=this.picked?'清空选择':this.rows.length>this.capacity?'选择前 '+this.capacity+' 份':'全选';
        this.rows.forEach(({item,box,keep,name})=>{
          item.hidden=!!query&&!name.toLowerCase().includes(query);
          box.disabled=busy||this.expired||(!box.checked&&this.picked>=this.capacity);
          item.classList.toggle('tv-selected',box.checked);
          if(keep)keep.disabled=busy||this.expired||!box.checked;
        });
      }
      const retry=this.expired||selected&&(!this.rows.length||!this.capacity);
      this.status.textContent=this.pending?(this.pending.progress||verbs[this.pending.action]+'…'):retry?'等待重新读取':
        selected?(this.picked===this.capacity?'已达到配置库上限':'还可选择 '+(this.capacity-this.picked)+' 份'):this.stage===2?'预览有效期 2 分钟':'仅在本机迁移';
      this.ok.disabled=busy||(!retry&&selected&&!this.picked);
      this.ok.textContent=retry?'重新读取清单':this.stage===0?'手动选择':
        selected?'预览所选配置':'确认保存 '+this.rows.length+' 份';
      this.ok.dataset.role=this.stage===2&&!this.expired?'save':'next';
    }
    // Wait for both the validated native reply and the matching operation result.
    // A closed or superseded dialog must never advance to the next write.
    advance(){
      const p=this.pending;
      if(!p?.complete||!p.data||this.c.state.busy||!this.dialog?.open)return;
      if(!this.allowed()||this.c.private||this.c.state.private||!this.c.visible||
         this.c.state.epoch!==this.epoch||this.c.page!==this.page){this.close();return}
      this.pending=null;
      if(this.expired){this.discard(p.data.ticket);this.controls();return}
      if(p.action==='scanVerge')this.select(p.data);else this.review(p.data);
      if(this.quickMode)this.accept();
    }
    accept(quick=false){
      if(!this.allowed()||this.c.private||this.c.state.private||this.pending||this.c.state.busy||!this.dialog?.open)return;
      const retry=this.expired||this.stage===1&&(!this.rows.length||!this.capacity);
      if(retry){clearTimeout(this.timer);this.discard();this.consent();if(quick)return}
      if(!this.stage){this.quickMode=quick;this.daily=quick&&this.schedule.checked}
      let verb='scanVerge',body={};
      if(this.stage===1){
        const picks=this.rows.filter(r=>r.box.checked).map(r=>({key:r.key,link:!!r.keep?.checked}));
        if(!picks.length||picks.length>this.capacity)return;
        verb='previewVerge';body={ticket:this.ticket,picks};
        if(this.daily)body.autoUpdate=true;
      }
      if(this.stage===2){verb='saveVerge';body={ticket:this.ticket}}
      this.pending={action:verb,requestId:++this.c.serial};
      this.error.hidden=true;this.controls();this.body.focus({preventScroll:true});
      this.c.send(verb,{...body,confirmed:true,requestId:this.pending.requestId});
    }
    receive(m){
      if(m.type==='vergeProgress'){
        if(this.pending?.action==='previewVerge'&&this.pending.requestId===m.requestId&&
           this.dialog?.open&&this.epoch===m.epoch&&Number.isInteger(m.step)&&m.total===this.picked&&m.step>0&&m.step<=m.total){
          this.pending.progress='校验第 '+m.step+' / '+m.total+' 份…';this.controls();
        }
        return true;
      }
      const catalog=m.type==='vergeCatalog',preview=m.type==='vergePreview';
      if(!catalog&&!preview&&(m.type!=='clientResult'||!Object.hasOwn(verbs,m.action)))return false;
      const op=catalog?'scanVerge':preview?'previewVerge':m.action;
      if(!this.pending||op!==this.pending.action||m.requestId!==this.pending.requestId||!this.dialog?.open||
         !this.c.visible||this.epoch!==this.c.state.epoch||(catalog||preview)&&m.epoch!==this.epoch){
        if((catalog||preview)&&m.ticket!==this.ticket)this.discard(m.ticket);
        return true;
      }
      if(catalog||preview){
        const accepted=preview?this.rows.filter(x=>x.box.checked):[];
        const good=validKey(m.ticket)&&Array.isArray(m.rows)&&(catalog?
          Number.isInteger(m.capacity)&&m.capacity>=0&&m.capacity<=16&&m.rows.length<=256&&m.rows.every(r=>validKey(r?.key)&&typeof r.name==='string')&&
          new Set(m.rows.map(r=>r.key)).size===m.rows.length:
          m.rows.length===this.picked&&accepted.length===this.picked&&this.picked>0&&m.rows.every((r,i)=>r&&typeof r.name==='string'&&count(r.count)&&
            r.link===!!accepted[i].keep?.checked&&(!r.autoUpdate||this.daily&&r.link===true)));
        if(this.quickMode&&good&&!this.expired&&!this.pending.data){
          this.pending.data=m;this.ticket=m.ticket;this.advance();return true;
        }
        this.pending=null;
        if(!good||this.expired||this.quickMode){
          this.quickMode=false;this.discard(m.ticket);this.expired=true;this.controls();
          this.showError('清单已变化，请重新读取。');return true;
        }
        if(catalog)this.select(m);else this.review(m);
        return true;
      }
      if(this.quickMode&&op!=='saveVerge'&&m.ok){
        if(!this.pending.data){
          this.quickMode=false;this.pending=null;this.discard();this.expired=true;
          this.controls();this.showError('未收到完整清单，请重新读取。');return true;
        }
        this.pending.complete=true;this.advance();return true;
      }
      if(op==='saveVerge'&&m.ok){
        const scheduled=this.rows.filter(r=>r.autoUpdate).length;
        const text=(m.message||'配置已保存。')+(scheduled?'已开启 '+scheduled+' 份订阅的每日更新。':'')+(this.omitted?'已跳过 '+this.omitted+' 项。':'');this.close();
        if(this.c.returnToMigration?.()!==true)this.c.navigate('profiles');
        this.c.record(text);this.c.notify(text,'ok');return true;
      }
      if(!m.ok){
        if(this.pending.data)this.expired=true;
        if(this.quickMode&&this.stage===1){
          this.daily=false;this.omitted=0;
          this.help.textContent='一键迁移未保存任何配置。可以取消勾选有问题的订阅，再手动预览。手动保存后不会定时更新。';
        }
        this.quickMode=false;this.pending=null;
        if(this.expired||op==='saveVerge'||/已失效|已变化|已过期|已结束/.test(m.message||'')){
          this.discard();this.expired=true;
        }
        this.controls();this.showError(m.message||'读取失败。请检查已选配置。');
      }
      return true;
    }
  }
  return Object.freeze({attach:client=>new Transfer(client)});
})();
