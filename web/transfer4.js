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
        if(!this.allowed()||!this.c.visible||this.c.state.epoch!==this.epoch||this.c.page!==this.page)this.close();
        else this.controls();
      }
    }
    open(){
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
      foot.append(this.status,this.back,this.ok);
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
      this.ticket='';this.pending=null;this.rows=[];this.picked=0;
      this.dialog.close();this.dialog.remove();this.dialog=null;
      this.content.replaceChildren();this.error.textContent='';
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
      this.setStep(0,'从本机读取配置清单，勾选后才会打开对应的缓存文件。原有配置保持不变。');
      const list=el('ul','tv-checks');
      for(const [sym,title,text] of [
        ['list','挑选要复制的配置','仅读取标准目录里的本地配置和订阅缓存。'],
        ['shield','按需保留订阅地址','默认只复制配置内容。也可单独勾选 HTTPS 来源，稍后在星轨中手动更新。'],
        ['switch','保持当前网络','迁移不会启动代理或接管系统代理，也不会执行原客户端的脚本。']
      ]){
        const row=el('li'),group=el('div');group.append(el('b','',title),el('p','',text));
        row.append(icon(sym),group);list.append(row);
      }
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
      this.setStep(1,'勾选要复制的配置。保留来源仅限有效的 HTTPS 地址，保存后可手动更新，定时更新保持关闭。');
      this.ticket=m.ticket;this.capacity=m.capacity;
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
        if(row.canKeep){
          const label=el('label','tv-link');
          keep=el('input');keep.type='checkbox';keep.setAttribute('aria-label','保留 '+row.name+' 的 HTTPS 来源');
          keep.addEventListener('change',()=>this.controls());
          label.append(keep,'保留来源');item.append(label);
        }else item.append(el('span','tv-only','仅副本'));
        box.addEventListener('change',()=>{if(keep&&!box.checked)keep.checked=false;this.controls()});
        this.rows.push({item,box,keep,key:row.key});list.append(item);
      }
      this.content.append(list);
      if(m.skipped)this.content.append(el('p','tv-note',m.skipped+' 项无法安全识别或超出上限，未列入清单。'));
      if(!this.rows.length||!m.capacity){
        this.content.append(el('p','tv-note',m.capacity?'清单中没有可迁移的本地配置或订阅。':'配置库已满，释放位置后再试。'));
      }
      this.controls();this.deadline();
    }
    review(m){
      this.setStep(2,'以下配置已通过本机校验。确认后将一次性加密保存到当前 Windows 用户的星轨配置库。');
      this.ticket=m.ticket;this.rows=m.rows;
      const list=el('div','tv-list');
      let nodes=0,links=0;
      for(const r of m.rows){
        nodes+=r.count;if(r.link)links++;
        const row=el('div','tv-row tv-review'),group=el('div','tv-name'),line=el('div');
        line.append(el('strong','',r.name));
        const stats=[label(r.count,'个节点'),label(r.groups,'个策略组')];
        if(Number.isInteger(r.ready)&&r.ready<r.count)stats.push('本机支持 '+label(r.ready,'个节点'));
        if(r.choices)stats.push('保留 '+label(r.choices,'项选择'));
        if(r.totalRules&&r.canRoute)stats.push(label(r.totalRules,'条规则可选'));
        group.append(line,el('p','',stats.join(' · ')));
        const notes=[];
        if(r.ready===0)notes.push('本机引擎暂不支持这份配置中的节点，仅可保存');
        else if(r.unsupported)notes.push('启动线路暂不支持，使用前请改选其他节点');
        if(r.skipped)notes.push('跳过 '+label(r.skipped,'个无效节点'));
        if(r.external)notes.push('外部节点源未读取');
        if(r.totalRules&&!r.canRoute)notes.push('规则集不完整，整组暂不可用');
        if(r.notes&&!notes.length)notes.push('部分设置已按兼容范围整理');
        if(notes.length)group.append(el('p','tv-note',notes.join(' · ')));
        const badge=el('span',r.link?'tv-current':'tv-only',r.link?'保留来源':'仅副本');
        row.append(group,badge);list.append(row);
      }
      const tally=el('div','tv-tally');tally.append(icon('shield'),label(nodes,'个节点')+' · '+label(links,'个 HTTPS 来源'));
      this.reselect=button('tv-alt','重新读取清单',()=>{
        if(this.pending||this.c.state.busy)return;
        clearTimeout(this.timer);this.discard();this.consent();this.accept();
      });
      tally.append(this.reselect);
      const reminder=links?'保留的订阅地址仅用于手动更新。':'仅保存本地副本，未保留订阅地址。';
      this.content.append(tally,list,el('p','tv-note',reminder+'脚本、监听端口和控制设置均不迁移。'));
      this.controls();this.deadline();
    }
    get saving(){return this.pending?.action==='saveVerge'}
    controls(){
      if(!this.dialog)return;
      const selected=this.stage===1;
      const busy=!!this.pending||!!this.c.state?.busy;
      this.dialog.setAttribute('aria-busy',String(!!this.pending));
      this.back.disabled=this.exit.disabled=this.saving;
      if(!this.stage)this.alt.disabled=busy;
      if(this.stage===2)this.reselect.disabled=busy;
      if(selected){
        this.picked=this.rows.filter(x=>x.box.checked).length;
        this.total.textContent='已选 '+this.picked+' / '+this.rows.length+' 份';
        this.all.hidden=!this.rows.length||!this.capacity;
        this.all.disabled=busy||this.expired;
        this.all.textContent=this.picked?'清空选择':this.rows.length>this.capacity?'选择前 '+this.capacity+' 份':'全选';
        this.rows.forEach(({item,box,keep})=>{
          box.disabled=busy||this.expired||(!box.checked&&this.picked>=this.capacity);
          item.classList.toggle('tv-selected',box.checked);
          if(keep)keep.disabled=busy||this.expired||!box.checked;
        });
      }
      const retry=this.expired||selected&&(!this.rows.length||!this.capacity);
      this.status.textContent=this.pending?(this.pending.progress||verbs[this.pending.action]+'…'):retry?'等待重新读取':
        selected?'可再保存 '+this.capacity+' 份':this.stage===2?'预览有效期 2 分钟':'本地读取 · 无需联网';
      this.ok.disabled=busy||(!retry&&selected&&!this.picked);
      this.ok.textContent=retry?'重新读取清单':this.stage===0?'允许读取清单':
        selected?'预览所选配置':'确认保存 '+this.rows.length+' 份';
      this.ok.dataset.role=this.stage===2&&!this.expired?'save':'next';
    }
    accept(){
      if(!this.allowed()||this.pending||this.c.state.busy||!this.dialog?.open)return;
      const retry=this.expired||this.stage===1&&(!this.rows.length||!this.capacity);
      if(retry){clearTimeout(this.timer);this.discard();this.consent()}
      let verb='scanVerge',body={};
      if(this.stage===1){
        const picks=this.rows.filter(r=>r.box.checked).map(r=>({key:r.key,link:!!r.keep?.checked}));
        if(!picks.length||picks.length>this.capacity)return;
        verb='previewVerge';body={ticket:this.ticket,picks};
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
        const good=validKey(m.ticket)&&Array.isArray(m.rows)&&(catalog?
          Number.isInteger(m.capacity)&&m.capacity>=0&&m.capacity<=16&&m.rows.length<=256&&m.rows.every(r=>validKey(r.key)):
          m.rows.length===this.picked&&this.picked>0);
        this.pending=null;
        if(!good||this.expired){
          this.discard(m.ticket);this.expired=true;this.controls();
          this.showError('清单已变化，请重新读取。');return true;
        }
        if(catalog)this.select(m);else this.review(m);
        return true;
      }
      if(op==='saveVerge'&&m.ok){
        const text=m.message||'配置已保存。';this.close();this.c.navigate('profiles');
        this.c.record(text);this.c.notify(text,'ok');return true;
      }
      if(!m.ok){
        this.pending=null;
        if(op==='saveVerge'||/已失效|已变化|已过期|已结束/.test(m.message||'')){
          this.discard();this.expired=true;
        }
        this.controls();this.showError(m.message||'读取失败。请检查已选配置。');
      }
      return true;
    }
  }
  return Object.freeze({attach:client=>new Transfer(client)});
})();

