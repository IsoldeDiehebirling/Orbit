'use strict';

// Native pickers own file paths, credentials and decryption. The dialog only
// receives public row summaries and submits revision pairs or preview indices.
window.OrbitVault=(()=>{
  const verbs={
    backupExport:'正在保存加密备份',backupOpen:'正在读取备份',backupApply:'正在追加配置'
  };
  const paths={
    lock:'M6 10h12a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2v-7a2 2 0 0 1 2-2Zm1 0V7a5 5 0 0 1 10 0v3m-5 4v3',
    out:'M4 15v4a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1v-4M12 3v12m-5-7 5-5 5 5',
    into:'M4 15v4a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1v-4M12 3v12m-5-5 5 5 5-5',
    file:'M5 11V4q0-1 1-1h8l5 5v12q0 1-1 1h-8m4-18v5h5M2 16h10m-4-4 4 4-4 4',
    close:'M6 6l12 12M6 18 18 6',
    check:'M4 12l5 5L20 6',
    keep:'M12 3 3 7l9 4 9-4-9-4Zm-9 9 9 4 9-4M3 17l9 4 9-4',
    pause:'M9 9v6m6-6v6m6-3a9 9 0 1 1-18 0 9 9 0 0 1 18 0Z',
    history:'M3 5v5h5M3 10a9 9 0 1 1 2 8M12 7v5l3 2'
  };
  function icon(id){
    const ns='http://www.w3.org/2000/svg',svg=document.createElementNS(ns,'svg'),path=document.createElementNS(ns,'path');
    svg.setAttribute('viewBox','0 0 24 24');svg.setAttribute('aria-hidden','true');
    path.setAttribute('d',paths[id]);svg.append(path);return svg;
  }
  function el(type,cls,...children){
    const node=document.createElement(type);
    if(cls)node.className=cls;
    node.append(...children);return node;
  }
  function button(cls,run,...text){
    const b=el('button',cls,...text);b.type='button';b.onclick=run;return b;
  }
  const span=(cls,...text)=>el('span',cls,...text);
  const number=n=>Number.isSafeInteger(n)&&n>=0;
  const key=id=>typeof id==='string'&&/^[a-zA-Z0-9_-]{1,128}$/.test(id);
  const validTicket=t=>typeof t==='string'&&/^[0-9a-f]{32}$/i.test(t);
  const privateText=/[\\/@<>=?&\x00-\x1f\u202a-\u202e\u2066-\u2069]|(?:https?:|token|password|secret|[a-z]:|[\w-]{28})/i;
  function safe(value,max){
    return typeof value==='string'&&value.length<=max&&!privateText.test(value.normalize('NFKC'))?value.trim():'';
  }
  function selection(row,i,restore){
    if(!row||!number(row.count)||row.count>1000000)return null;
    const groups=restore?row.groups:row.groupCount??0;
    const available=row.available??row.count;
    if(!number(groups)||!number(available)||available>row.count)return null;
    if(restore){
      if(row.index!==i||typeof row.duplicate!=='boolean'||typeof row.sameSource!=='boolean')return null;
    }else if(!key(row.id)||!number(row.revision))return null;
    return {
      id:restore?null:row.id,revision:restore?null:row.revision,index:i,
      name:safe(row.name,96),remote:row.remote===true,count:row.count,groups,available,
      duplicate:restore&&row.duplicate,same:restore&&!row.duplicate&&row.sameSource
    };
  }
  function attach(client){
    const entry=document.getElementById('openVault4');
    const masked=()=>!!(client.private||client.state?.private);
    const visible=()=>client.visible!==false&&!document.hidden;
    const allowed=()=>{
      const s=client.state;
      return !!(s&&Array.isArray(s.profiles)&&!s.testing&&!s.parallel&&!s.libraryClosed&&!s.fault&&!s.runtimeMissing);
    };
    let v=null;
    const current=()=>v&&allowed()&&visible()&&client.page===v.page&&client.state.epoch===v.epoch;
    const discard=ticket=>{if(validTicket(ticket))client.send('discard',{ticket})};
    function revoke(){
      clearTimeout(v.timer);
      const ticket=v.ticket;
      v.ticket='';v.timer=0;v.rows=[];v.list.replaceChildren();
      v.sources=[];v.picker.replaceChildren();v.picker.hidden=true;
      discard(ticket);
    }
    function dismiss(){
      if(!v)return;
      const old=v;
      revoke();v=null;
      old.dialog.close();old.dialog.replaceChildren();old.dialog.remove();
      if(visible()&&old.focus?.isConnected&&!old.focus.disabled)old.focus.focus({preventScroll:true});
    }
    function error(message=''){
      v.error.hidden=!message;v.error.textContent=message;
    }
    function sync(){
      if(entry)entry.disabled=!allowed()||!!client.state?.busy;
      if(!v)return;
      if(!current()||!v.dialog.open){dismiss();return}
      if(v.masked!==masked()){
        v.masked=masked();error();
        if(v.mode===2)historyNames();else names();
      }
      if(!v.pending&&v.mode===0&&!sameVersions()){
        change(0,true);
        error('配置库已更新，请重新核对所选配置。');
      }
      if(v.mode===2&&!currentHistory()){
        change(2,true);
        error('订阅历史已更新，请重新核对所选版本。');
      }
      controls();
    }
    function sameVersions(){
      const p=client.state.profiles;
      return p.length===v.rows.length&&p.every((item,i)=>item.id===v.rows[i].id&&item.revision===v.rows[i].revision);
    }
    function names(){
      for(const r of v.rows){
        r.label.textContent=(!v.masked&&r.name)||'配置 '+(r.index+1);
      }
      v.dialog.toggleAttribute('data-private',v.masked);
      v.private.hidden=!v.masked;
    }
    function controls(){
      const pending=v.pending,locked=!!pending||!!client.state.busy;
      const read=v.mode===1&&!v.ticket;
      const picks=v.rows.filter(r=>r.box.checked);
      const count=picks.length;
      v.dialog.setAttribute('aria-busy',String(!!pending));
      v.tabs.forEach(b=>b.disabled=!!pending);
      v.exit.disabled=v.cancel.disabled=!!pending&&pending.action!=='backupOpen';
      if(v.mode===2){
        v.picker.disabled=locked;
        v.summary.textContent=v.rows.length?'已保存 '+v.rows.length+' / 5 个版本':'暂无可回退的版本';
        v.status.textContent=v.masked?'请退出隐私模式后预览':count?'先查看差异，再确认回退':'正文变化时自动保存';
        for(const r of v.rows){
          r.box.disabled=locked;
          r.item.classList.toggle('v4-selected',r.box.checked);
        }
        v.all.hidden=v.reopen.hidden=v.hint.hidden=true;
        v.tools.hidden=false;
        v.apply.disabled=locked||!count||v.masked;
        v.apply.textContent='预览差异';
        v.apply.dataset.action='history';
        return;
      }
      v.summary.textContent=read?'':('已选 '+count+' / '+v.rows.length+' 份');
      v.status.textContent=pending?verbs[pending.action]+'…':read?'仅在本机解密':
        count?picks.reduce((sum,r)=>sum+r.count,0)+' 个节点 · '+picks.reduce((sum,r)=>sum+r.groups,0)+' 个策略组':'未选择配置';
      const full=count>=v.capacity;
      for(const r of v.rows){
        r.box.disabled=locked||r.duplicate||(!r.box.checked&&full);
        r.item.classList.toggle('v4-selected',r.box.checked);
      }
      const fresh=v.rows.filter(r=>!r.duplicate&&!r.same);
      const complete=fresh.every(r=>r.box.checked)||full||fresh.length+picks.filter(r=>r.same).length>v.capacity;
      v.all.hidden=read||!v.capacity||!v.rows.length||(!count&&(!fresh.length||fresh.length>v.capacity));
      v.all.disabled=locked;
      v.all.textContent=count&&(complete||fresh.length>v.capacity)?'清空选择':v.mode?'全选新配置':'全选';
      v.reopen.hidden=!v.ticket;v.reopen.disabled=locked;
      v.tools.hidden=read;
      v.apply.disabled=locked||(!read&&!count);
      v.apply.textContent=read?'选择备份文件':v.mode?'确认追加 '+count+' 份':'另存加密备份';
      v.apply.dataset.action=read?'backupOpen':v.mode?'backupApply':'backupExport';
      if(!v.ticket){v.hint.hidden=true;v.hint.textContent='';return}
      const existing=picks.filter(r=>r.same).length;
      const alerts=[];
      if(v.capacity===0)alerts.push('配置库已满，请先释放位置。');
      else if(v.rows.every(r=>r.duplicate))alerts.push('这些配置已在库中，无需重复恢复。');
      else if(fresh.length>v.capacity)alerts.push('仅剩 '+v.capacity+' 个位置，请手动选择要追加的配置。');
      else alerts.push('配置库还可追加 '+v.capacity+' 份。');
      if(existing)alerts.push('已选 '+existing+' 份同订阅配置，将另存为独立副本。');
      else if(v.rows.some(r=>r.same))alerts.push('同订阅配置默认不选。');
      v.hint.hidden=false;v.hint.textContent=alerts.join('');
      v.hint.classList.toggle('v4-warn',!!existing||v.capacity<fresh.length||!v.capacity);
    }
    function toggleAll(){
      if(v.pending||v.mode===2||client.state.busy)return;
      const checked=v.rows.filter(r=>r.box.checked).length;
      const fresh=v.rows.filter(r=>!r.duplicate&&!r.same);
      const clear=checked>=v.capacity||fresh.every(r=>r.box.checked)||fresh.length+v.rows.filter(r=>r.same&&r.box.checked).length>v.capacity;
      if(clear)v.rows.forEach(r=>r.box.checked=false);
      else for(const r of fresh)if(!r.box.disabled)r.box.checked=true;
      controls();
    }
    function drawRows(rows,capacity){
      v.rows=rows;v.capacity=capacity;v.list.replaceChildren();
      const restore=v.mode===1;
      const main=rows.find(r=>r.id===client.id)||rows.find(r=>r.id===client.state.profileId)||rows[0];
      const fit=rows.filter(r=>!r.duplicate&&!r.same).length<=capacity;
      for(const r of rows){
        const box=r.box=el('input');
        box.type='checkbox';box.autocomplete='off';
        box.checked=restore?fit&&!r.duplicate&&!r.same:r===main;
        box.onchange=()=>{error();controls()};
        const name=r.label=el('strong');
        const line=span('v4-name',name);
        if(r.duplicate)line.append(span('v4-tag','已存在'));
        else if(r.same)line.append(span('v4-tag v4-warn','已有同订阅'));
        else if(!restore&&client.state.running&&r.id===client.state.profileId)line.append(span('v4-tag v4-live','使用中'));
        const description=[r.remote?'HTTPS 订阅':'本地配置',r.count+' 个节点'];
        if(r.groups)description.push(r.groups+' 个策略组');
        if(!r.available&&r.count)line.append(span('v4-tag v4-warn','本机暂不支持这些节点'));
        else if(r.available<r.count)description.push('本机支持 '+r.available+' 个');
        const item=r.item=el('label','v4-row',box,span('v4-check',icon('check')),
          span('v4-meta',line,span('v4-detail',description.join(' · '))));
        item.classList.toggle('v4-duplicate',r.duplicate);
        v.list.append(item);
      }
      names();controls();
    }
    // Ordered metadata only. The controller opens one protected record after
    // the user chooses a version, then shows the normal change confirmation.
    function sources(){
      return client.state.profiles.flatMap((p,index)=>{
        if(!p.remote||!p.hasPrevious||!key(p.id)||!number(p.revision)||!Array.isArray(p.versions)||
           p.versions.length<1||p.versions.length>5||p.versions.some(r=>!r||!number(r.updated)||
               r.updated>8640000000000000||!number(r.bytes)||!r.bytes||r.bytes>2097152))return [];
        return [{index,id:p.id,name:safe(p.name,96),revision:p.revision,
          versions:p.versions.map(({updated,bytes})=>({updated,bytes}))}];
      });
    }
    function currentHistory(){
      const next=sources();
      return v.sources.length===next.length&&next.every((p,i)=>{
        const old=v.sources[i];
        return old.index===p.index&&old.id===p.id&&old.revision===p.revision&&
          old.versions.length===p.versions.length&&old.versions.every((slot,j)=>
            slot.updated===p.versions[j].updated&&slot.bytes===p.versions[j].bytes);
      });
    }
    function historyNames(){
      v.sources.forEach((p,i)=>{v.picker.options[i].textContent=(!v.masked&&p.name)||'配置 '+(p.index+1)});
      v.dialog.toggleAttribute('data-private',v.masked);v.private.hidden=!v.masked;
    }
    function historyRows(){
      v.rows=[];v.list.replaceChildren();error();
      const owner=v.sources[v.picker.selectedIndex];
      if(owner)owner.versions.forEach((slot,i)=>{
        const box=el('input');
        box.type='radio';box.name='vaultVersion';box.autocomplete='off';box.checked=i===0;
        box.onchange=()=>{error();controls()};
        const stamp=slot.updated?new Date(slot.updated).toLocaleString('zh-CN',{year:'numeric',month:'2-digit',
          day:'2-digit',hour:'2-digit',minute:'2-digit',second:'2-digit',hour12:false}):'更新时间未知';
        const size=slot.bytes<1024?slot.bytes+' B':(slot.bytes/1024).toFixed(1)+' KiB';
        const line=span('v4-name',el('strong','',stamp));
        if(i===0)line.append(span('v4-tag v4-live','上一版'));
        const item=el('label','v4-row',box,span('v4-check',icon('check')),
          span('v4-meta',line,span('v4-detail','第 '+(i+1)+' 个历史版本 · '+size)));
        v.rows.push({item,box,owner,version:i+1});v.list.append(item);
      });
      controls();
    }
    function historyTab(){
      v.sources=sources();
      for(const source of v.sources)v.picker.append(el('option'));
      const i=v.sources.findIndex(item=>item.id===client.id);
      if(v.sources.length)v.picker.selectedIndex=i===-1?0:i;
      v.blank.hidden=!!v.sources.length;
      v.picker.hidden=!v.sources.length;
      v.title.textContent=v.sources.length?'选择要比较的订阅版本':'还没有订阅历史';
      v.note.textContent=v.sources.length?'按保存顺序排列。选中后可核对节点和策略差异。':
        'HTTPS 订阅首次更新且正文变化后，这里会显示可回退的旧版本。';
      v.when.textContent='每份订阅最多保留 5 版，历史正文合计 16 MiB。删除或换源会清除关联历史。';
      v.limit.textContent='回退会暂停定时更新并清除外部来源授权，运行中的线路保持不变。';
      historyNames();historyRows();
    }
    function previewHistory(){
      if(!current()||v.mode!==2||v.pending||client.state.busy||masked()||typeof client.checkVersion!=='function')return;
      if(!currentHistory()){sync();return}
      const p=v.sources[v.picker.selectedIndex],row=v.rows.find(item=>item.box.checked);
      if(!p||!row||p!==row.owner)return;
      const target={id:p.id,revision:p.revision,version:row.version};
      dismiss();client.checkVersion(true,target);
    }
    function change(mode,force=false){
      if(!v||v.pending||(!force&&mode===v.mode))return;
      revoke();error();v.mode=mode;v.body.scrollTop=0;
      v.dialog.dataset.mode=['export','restore','history'][mode];
      v.tabs.forEach((tab,i)=>{
        tab.tabIndex=i===mode?0:-1;
        tab.setAttribute('aria-selected',String(i===mode));
      });
      v.body.setAttribute('aria-labelledby',v.tabs[mode].id);
      if(mode===2){historyTab();return}
      v.limit.textContent='备份文件不含历史版本、定时更新、外部来源授权和系统代理。';
      v.blank.hidden=!mode;
      v.title.textContent=mode?'打开星轨加密备份文件':'选择要备份的配置';
      v.note.textContent=mode?'先预览 .orbitbackup 文件，确认后再追加。原配置和线路保持不变。':
        '备份包含主 HTTPS 订阅地址、选线、节点凭据和规则。';
      v.when.textContent=mode?'保留主 HTTPS 订阅地址、选线、节点凭据和规则。':'原配置和当前线路保持不变。';
      if(mode){drawRows([],0);return}
      const rows=client.state.profiles.map((r,i)=>selection(r,i,false));
      if(!rows.length||rows.some(r=>!r)||new Set(rows.map(r=>r.id)).size!==rows.length){
        drawRows([],0);
        error(rows.length?'配置清单已变化，请关闭后重新打开。':'配置库为空。可切换到恢复备份，从本机选择文件。');
      }else drawRows(rows,rows.length);
    }
    function attachPreview(m){
      const rows=Array.isArray(m.rows)&&m.rows.length>0&&m.rows.length<=16&&m.rows.map((r,i)=>selection(r,i,true));
      if(!validTicket(m.ticket)||!number(m.capacity)||m.capacity>16||!rows||rows.some(r=>!r)){
        discard(m.ticket);v.pending.invalid=true;return;
      }
      const ticket=m.ticket;
      v.masked=masked();v.ticket=ticket;v.blank.hidden=true;
      v.title.textContent='选择要追加的配置';
      v.note.textContent='预览保留 2 分钟。只追加所选副本，不覆盖已有配置，也不会切换当前线路。';
      drawRows(rows,m.capacity);v.body.scrollTop=0;
      v.timer=setTimeout(()=>{
        if(!v||v.ticket!==ticket||v.pending?.action==='backupApply')return;
        v.pending=null;change(1,true);error('预览已过期，请重新选择备份文件。');
      },120000);
    }
    function request(action){
      if(action==='history'){previewHistory();return}
      if(!current()||v.mode===2||v.pending||client.state.busy||!Object.hasOwn(verbs,action))return;
      if((action==='backupExport')!==(v.mode===0))return;
      if(action==='backupOpen'&&v.ticket)change(1,true);
      const picked=v.rows.filter(r=>r.box.checked&&!r.duplicate);
      if(action!=='backupOpen'&&(!picked.length||picked.length>v.capacity))return;
      if(action==='backupExport'&&!sameVersions()){sync();return}
      const requestId=++client.serial;
      const fields={requestId,confirmed:true};
      if(action==='backupApply'){
        if(!v.ticket)return;
        Object.assign(fields,{ticket:v.ticket,picks:picked.map(r=>r.index)});
      }else if(action==='backupExport')fields.picks=picked.map(r=>({id:r.id,revision:r.revision}));
      error();v.pending={requestId,action,count:picked.length};controls();
      v.body.focus({preventScroll:true});
      client.send(action,fields);
    }
    function receive(m){
      const preview=m.type==='backupPreview';
      if(!preview&&(m.type!=='clientResult'||!Object.hasOwn(verbs,m.action)))return false;
      if(v&&!current())dismiss();
      const p=v?.pending;
      if(!p||p.requestId!==m.requestId||p.action!==(preview?'backupOpen':m.action)||
          (preview&&m.epoch!==v.epoch)){
        if(preview&&m.ticket!==v?.ticket)discard(m.ticket);
        return true;
      }
      if(preview){
        if(!v.ticket&&!p.invalid)attachPreview(m);
        else if(v.ticket!==m.ticket)discard(m.ticket);
        return true;
      }
      v.pending=null;
      if(p.action==='backupOpen'&&m.ok&&v.ticket&&!p.invalid){
        controls();v.body.focus({preventScroll:true});return true;
      }
      if(!m.ok||p.action==='backupOpen'){
        if(v.mode===1)change(1,true);
        const fallback=p.invalid?'无法核对预览，请重新选择备份。':p.action==='backupOpen'?'未读取备份，请重新选择文件。':
          p.action==='backupApply'?'无法追加配置，请重新打开备份核对。':'未能保存备份，请重新选择保存位置。';
        if(!m.cancelled&&!/^已取消/.test(m.message||''))error(!m.ok&&!masked()&&safe(m.message,180)||fallback);
        controls();return true;
      }
      const text=p.action==='backupExport'?'已加密备份 '+p.count+' 份配置。':'已追加 '+p.count+' 份配置，当前线路保持不变。';
      v.ticket='';dismiss();client.notify?.(text,'ok');return true;
    }
    function open(history=false){
      if(v||!allowed()||!visible()||client.state.busy||document.querySelector('dialog[open]'))return false;
      const dialog=el('dialog');
      dialog.id='vault4Dialog';dialog.setAttribute('aria-labelledby','v4Caption');dialog.setAttribute('aria-describedby','v4Scope');
      const close=button('v4-exit',dismiss,icon('close'));close.setAttribute('aria-label','关闭备份与恢复');
      const heading=el('h2','','加密备份与恢复');heading.id='v4Caption';
      const scope=el('p','','仅本机当前 Windows 用户可解密，换电脑后无法恢复。');scope.id='v4Scope';
      const head=el('header','v4-head',span('v4-mark',icon('lock')),el('div','',heading,scope),close);
      const tabs=['备份配置','恢复备份','订阅历史'].map((text,i)=>{
        const b=button('',()=>change(i),icon(['out','into','history'][i]),text);
        b.id='v4Tab'+i;b.setAttribute('role','tab');b.setAttribute('aria-controls','v4Body');return b;
      });
      const modes=el('div','v4-tabs',...tabs);
      modes.setAttribute('role','tablist');modes.setAttribute('aria-label','备份操作');
      modes.onkeydown=e=>{
        if(!['ArrowLeft','ArrowRight','Home','End'].includes(e.key)||v.pending)return;
        e.preventDefault();
        const mode=e.key==='Home'?0:e.key==='End'?tabs.length-1:(v.mode+(e.key==='ArrowLeft'?-1:1)+tabs.length)%tabs.length;
        change(mode);tabs[mode].focus();
      };
      const panel=el('section','v4-body');panel.id='v4Body';panel.tabIndex=-1;panel.setAttribute('role','tabpanel');
      v={
        dialog,mode:-1,epoch:client.state.epoch,page:client.page,focus:document.activeElement,
        masked:masked(),rows:[],ticket:'',tabs,body:panel,exit:close,private:span('v4-warn','名称已隐藏'),
        blank:el('div','v4-blank',icon('file')),title:el('h3'),note:el('p'),when:span(),
        sources:[],picker:el('select','v4-picker'),limit:span(),summary:span(),list:el('div','v4-list'),hint:el('p','v4-hint'),error:el('p','v4-error'),
        all:button('',toggleAll),reopen:button('',()=>request('backupOpen'),'换个文件'),
        cancel:button('v4-cancel',dismiss,'取消'),apply:button('v4-apply',()=>request(v.apply.dataset.action)),
        status:span('v4-status')
      };
      v.tools=el('div','v4-tools',v.summary,v.private,v.reopen,v.all);
      v.picker.setAttribute('aria-label','选择历史订阅');v.picker.onchange=historyRows;
      v.error.setAttribute('role','alert');v.status.setAttribute('role','status');
      const intro=el('div','v4-intro',v.blank,el('div','',v.title,v.note));
      const details=el('div','v4-details',el('p','',icon('keep'),v.when),
        el('p','',icon('pause'),v.limit));
      panel.append(intro,v.picker,v.tools,v.hint,v.list,details);
      dialog.append(head,modes,panel,v.error,el('footer','v4-footer',v.status,v.cancel,v.apply));
      dialog.onkeydown=e=>e.stopPropagation();
      dialog.oncancel=e=>{e.preventDefault();if(!v.cancel.disabled)dismiss()};
      dialog.onclose=()=>{if(v?.dialog===dialog)dismiss()};
      document.body.append(dialog);
      change(history===true?2:client.state.profiles.length?0:1);
      dialog.showModal();v.tabs[v.mode].focus({preventScroll:true});return true;
    }
    entry?.addEventListener('click',open);
    document.addEventListener('visibilitychange',()=>{if(document.hidden)dismiss()});
    window.addEventListener('pagehide',dismiss);
    sync();
    return Object.freeze({open,openHistory:()=>open(true),receive,sync,dismiss});
  }
  return Object.freeze({attach});
})();
