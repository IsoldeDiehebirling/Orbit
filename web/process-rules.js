/* Local application rules. A connection can offer a process basename only.
   No destination, directory, close ticket, flow ID or PID is reused here. */
(() => {
  'use strict';
  const labels = new Map([['PROXY','所选代理'],['DIRECT','直连'],['REJECT','拒绝'],['REJECT-DROP','丢弃']]);
  const byId = id => document.getElementById(id);
  function node(tag, cls, ...children) {
    const n = document.createElement(tag);
    if (cls) n.className = cls;
    n.append(...children);
    return n;
  }
  function button(id, caption) {
    const b = node('button','cl-btn',caption);
    b.type = 'button'; b.id = id;
    return b;
  }
  // Stricter than the local rule parser. Never try to "fix" a path or
  // malformed name. Process names are case insensitive in NativeRules.
  const valid = s => typeof s === 'string' && s.length <= 100 && s === s.trim() &&
    /^[\p{L}\p{N}_ .()+-]+\.exe$/iu.test(s) && !/[\ud800-\udfff]/.test(s) &&
    !/^(?:[. ]*\.exe|(?:con|prn|aux|nul|com[1-9]|lpt[1-9])\..*)$/i.test(s) &&
    !/(?:^|[ .])(?:bearer |basic |(?:sk-|gh[pousr]_)[a-z0-9_-]{16,})|[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}/i.test(s);
  // A full Unicode uppercasing can turn one character into several (ß → SS).
  // Never replace another program's line on the strength of that expansion.
  const key = s => s.replace(/./gu,ch=>{
    const upper=ch.toUpperCase();
    return upper.length===ch.length && ch!=='ı'?upper:ch;
  });
  const plain = line => line.replace(/(^|[ \t])#.*/,'').trim();
  function read(text) {
    const lines = text.split('\n'), entries = [];
    lines.forEach((raw,line) => {
      const content = plain(raw);
      if (!content) return;
      const [kind,name,action,...flags] = content.split(',').map(p => p.trim());
      const exact = kind.toUpperCase()==='PROCESS-NAME' && valid(name);
      entries.push({raw, line, kind:kind.toUpperCase(), name, exact,
        action:flags.length ? '' : action?.toUpperCase(), at:entries.length});
    });
    return {lines,entries};
  }
  // Match the simple '*' / '?' grammar without treating rule text as code.
  function glob(pattern,name) {
    const p=pattern.toLowerCase(),s=name.toLowerCase();
    let i=0,j=0,last=-1,next=0;
    while (j<s.length) {
      if (p[i]==='*') {last=i++;next=j}
      else if (p[i]==='?' || p[i]===s[j]) {i++;j++}
      else if (last<0) return false;
      else {i=last+1;j=++next}
    }
    while (p[i]==='*') i++;
    return i===p.length;
  }
  // Rebuild just the selected line, preserving inline comments and all other
  // text exactly. Positions are rule ordinals, excluding comments/empty lines.
  function proposed(doc,app,action,pos) {
    if (!valid(app)||!labels.has(action)) return {error:'没有可用的进程名或出口。'};
    const matches=doc.entries.filter(e => e.exact && key(e.name)===key(app));
    if (matches.length>1) return {error:'第 '+matches.map(e=>e.line+1).join('、')+' 行重复指定此程序。请先在文本中保留一条。'};
    const old=matches[0], others=doc.entries.filter(e=>e!==old);
    if (old&&!labels.has(old.action)) return {error:'第 '+(old.line+1)+' 行的出口格式有误，请先修正原文。'};
    if (others.length>=256) return {error:'本地规则最多 256 条，请先删减。'};
    if (!Number.isInteger(pos)||pos<0||pos>others.length) return {error:'请重选规则位置。'};
    const lines=doc.lines.slice();
    let raw='PROCESS-NAME,'+app+','+action;
    if (old) {
      // Keep original letter case, whitespace, tabs and the exact comment.
      raw=old.action===action ? old.raw :
        old.raw.replace(/^([^,]+,[^,]+,[ \t]*)([^ \t#]+)/,(_,prefix)=>prefix+action);
      lines.splice(old.line,1);
    }
    let at;
    if (old&&old.at===pos) at=old.line;
    else if (others.length) {
      at=others[pos]?.line??(others.at(-1).line+1);
      if (old&&old.line<at) at--;
    } else {
      at=lines.length;
      if (lines.at(-1)==='') at--;
      if (lines.length===1&&lines[0]==='') lines.pop();
    }
    lines.splice(at,0,raw);
    const text=lines.join('\n');
    if (raw.length>512||text.length>32768||lines.length-(lines.at(-1)===''?1:0)>512)
      return {error:'编辑后将超出本地规则的字符或行数限制。'};
    const warnings=[];
    if (old) warnings.push('现有第 '+(old.line+1)+' 行 · '+labels.get(old.action)+
      (text===doc.lines.join('\n')?'。':'，将更新原规则。'));
    const wild=others.findIndex(e=>e.kind==='PROCESS-NAME-WILDCARD' && e.name && glob(e.name,app));
    const shadowed=wild>=0&&wild<pos;
    if (wild>=0) warnings.push('原第 '+(others[wild].line+1)+' 行的通配规则'+
      (shadowed?'会先匹配此程序。请将应用规则上移。':'也匹配此程序，当前应用规则优先。'));
    if (pos>0&&!shadowed) warnings.push('排在前面的 '+pos+' 条规则会先匹配。');
    return {text,at,raw:plain(raw),shadowed,warnings:warnings.join('')};
  }

  function attach(c) {
    const rules=byId('clientRules'),owner=rules?.closest('label');
    if (!owner||!c.connections||!c.dialog) return;
    const names=node('select'),action=node('select'),rank=node('select'),target=node('input');
    names.id='procNames';action.id='procAction';rank.id='procRank';target.id='procTarget';
    for(const el of [names,action,rank,target]) el.autocomplete='off';
    for(const [v,t] of labels) action.add(new Option(t,v));
    target.placeholder='example.com';target.maxLength=254;target.spellcheck=false;
    const label=(t,component)=>node('label','',t,component);
    const summary=node('summary','',node('strong','','按应用分流'),node('span','pr-badge'));
    const fields=node('div','pr-fields',label('进程名',names),label('出口',action));
    const up=button('procUp','↑'),down=button('procDown','↓');
    up.setAttribute('aria-label','提高一位优先级');down.setAttribute('aria-label','降低一位优先级');
    const position=node('div','pr-position',rank,up,down);
    rank.setAttribute('aria-label','匹配顺序');
    const row=node('div','pr-fields pr-order',node('div','pr-order-field','本地匹配顺序',position),label('离线试算目标',target));
    const code=node('code','pr-candidate'),warn=node('p','pr-warn'),scope=node('p','pr-scope');
    const preview=button('procPreview','预览去向'),apply=button('procApply','填入草稿'),undo=button('procUndo','撤销');
    const buttons=node('div','pr-actions',preview,apply,undo);
    const note=node('p','pr-note');note.id='procResult';note.setAttribute('role','status');
    const editor=node('div','pr-editor',fields,row,code,warn,buttons,note,scope);
    const root=node('details','pr-app',summary,editor);root.id='procRules';root.hidden=true;
    owner.before(root);
    let choice=null,doc=null,pending=null,checked=null,origin=null,timer=null,ownEdit=false,suspended=false;
    const history=[];
    const eligible=()=>c.visible&&!document.hidden&&!c.private&&c.state?.engine==='native'&&
      c.state.testing===false&&!c.state.private&&!c.state.parallel&&!c.state.runtimeMissing&&
      !c.state.libraryClosed&&c.state.network&&typeof c.state.network.rules==='string';
    const stamp=()=>[c.state.epoch,c.state.profileId,c.id,c.profile?.revision,c.state.network.rules];
    const current=()=>eligible()&&c.panel==='clSettings'&&c.dialog.open&&
      origin&&stamp().every((v,i)=>v===origin[i]);
    const canEdit=()=>current()&&!c.inFlight&&!c.state.busy&&!c.state.uncertain;
    function result(message='',tone='') {
      note.textContent=message;note.dataset.tone=tone;
    }
    function describe() {
      const mode=c.state.mode;
      const instruction=mode==='global'?'当前为全局模式，请切到规则模式。':
        mode==='direct'?'当前为直连模式，请切到规则模式。':'仅规则模式生效。';
      const text=instruction+'保存并应用后，所有配置共用。按文件名匹配同名程序的 TCP 和 UDP 新连接，本机和私网优先直连。固定主线的受保护应用会阻止本机、私网和命中拒绝规则的连接，其他连接使用主线。';
      if(scope.textContent!==text)scope.textContent=text;
      const badge=choice?.app===names.value?'来自连接 · '+choice.network:'本地草稿';
      if(summary.lastChild.textContent!==badge)summary.lastChild.textContent=badge;
    }
    function clear() {
      clearTimeout(timer);pending=checked=null;result();
      apply.disabled=true;
    }
    function dismiss() {
      clear();choice=doc=origin=null;history.length=0;suspended=false;
      root.hidden=true;root.open=false;target.value='';
      names.replaceChildren();rank.replaceChildren();
      summary.lastChild.textContent=scope.textContent=code.textContent=warn.textContent='';
      undo.hidden=true;
    }
    function candidate() {
      if(!doc||names.value!==choice?.app&&!doc.entries.some(e=>e.exact&&e.name===names.value))
        return {error:'请选择已识别的进程，或从现有本地规则中选择。'};
      if (target.value.trim()&&!/^[\p{L}\p{N}\p{M}_.:-]{1,254}$/u.test(target.value.trim()))
        return {error:'试算目标只填写域名或 IP 地址，请去除网址、路径及凭据。'};
      return proposed(doc,names.value,action.value,rank.selectedIndex);
    }
    function update() {
      if (!current()||!doc) return;
      clear();
      const draft=candidate();
      code.hidden=!!draft.error;code.textContent=draft.raw||'';
      warn.textContent=draft.error||draft.warnings||'';
      warn.dataset.tone=draft.error||draft.shadowed?'warn':'';
      const blocked=suspended=!canEdit();
      up.disabled=blocked||rank.selectedIndex<=0;
      down.disabled=blocked||rank.selectedIndex===rank.length-1;
      preview.disabled=blocked||!!draft.error;
      apply.textContent=draft.error||draft.text!==rules.value?'填入草稿':'已在草稿中';
      undo.hidden=!history.length;undo.disabled=blocked;
      describe();
    }
    function select() {
      if(!doc||!current())return;
      const entry=doc.entries.find(e=>e.exact&&key(e.name)===key(names.value));
      action.value=entry&&labels.has(entry.action)?entry.action:'PROXY';
      const count=Math.min(256,doc.entries.length+(entry?0:1));
      if (rank.length!==count) {
        rank.replaceChildren();
        for(let i=0;i<count;i++){
          rank.add(new Option('第 '+(i+1)+' 条'+(i===0?' · 优先':i===count-1?' · 末尾':''),String(i)));
        }
      }
      rank.selectedIndex=entry?.at??count-1;
      update();
    }
    function refresh() {
      if (!current()) return;
      const last=names.value;
      doc=read(rules.value);
      const all=new Map();
      if (choice) all.set(key(choice.app),choice.app);
      for (const e of doc.entries) {
        if (all.size>=256) break;
        if (e.exact&&!all.has(key(e.name))) all.set(key(e.name),e.name);
      }
      root.hidden=!all.size;
      if (!all.size) {clear();root.open=false;names.replaceChildren();code.textContent=warn.textContent='';return}
      const values=Array.from(all.values());
      if (values.length!==names.length||values.some((s,i)=>names.options[i].value!==s))
        names.replaceChildren(...values.map(s=>new Option(s,s)));
      if(last&&all.has(key(last))) names.value=all.get(key(last));
      select();
    }
    function open() {
      dismiss();
      if(!eligible()||c.panel!=='clSettings'||!c.dialog.open)return;
      origin=stamp();refresh();
    }
    function sync(){
      if(!origin)return;
      if (!current()) {dismiss();return}
      if(!root.hidden){
        if(!canEdit()) {clear();suspended=preview.disabled=undo.disabled=up.disabled=down.disabled=true}
        else if(suspended)update();
        else if(root.open)describe();
      }
    }
    const changed=()=>{
      ownEdit=true;
      try {
        rules.dispatchEvent(new Event('input',{bubbles:true}));
        rules.dispatchEvent(new Event('change',{bubbles:true}));
      } finally {ownEdit=false}
      refresh();
    };
    const supported=(app,network)=>eligible()&&valid(app)&&['TCP','UDP'].includes(network);
    function detail(app,network,validRow) {
      if(!eligible())return;
      const safe=supported(app,network);
      const b=node('button','cn-process-edit','按应用分流');
      b.type='button';b.setAttribute('aria-haspopup','dialog');
      const help=node('span','',safe?'只使用进程名，目标域名不会带入。':'未识别可安全使用的 Windows 进程名。');
      b.disabled=!safe;
      b.onclick=()=>{
        if (!safe||!eligible()||!validRow()||!c.active||c.inFlight||c.dialog.open||
            c.state.busy||c.state.uncertain||c.state.changedProfile||c.state.fault||
            c.page!=='connections'||c.state.epoch!==c.connections.epoch) {
          help.textContent='请选中运行中的配置，刷新连接后重试。';return;
        }
        c.connections.closeDetail();
        c.settings();
        if(!current())return;
        choice={app,network};refresh();root.open=true;
        action.focus({preventScroll:true});
        root.scrollIntoView({block:'start',behavior:'instant'});
      };
      return node('div','cn-process',b,help);
    }
    c.connections.processRules={detail,supported};
    function validRequest(q){
      return q&&canEdit()&&root.open&&!root.hidden&&q.initial===rules.value&&
        q.app===names.value&&q.action===action.value&&q.pos===rank.selectedIndex&&q.target===target.value;
    }
    preview.onclick=()=>{
      if(!canEdit()||!root.open||root.hidden||pending||preview.disabled)return;
      const draft=candidate();
      if(draft.error||doc.lines.join('\n')!==rules.value){refresh();return}
      clear();
      const q={...draft,requestId:++c.serial,initial:rules.value,app:names.value,
        action:action.value,pos:rank.selectedIndex,target:target.value};
      const body={host:target.value.trim()||'example.com',rules:q.text,process:q.app,
        network:q.app===choice?.app?choice.network:'',port:0,requestId:q.requestId};
      if (JSON.stringify(body).length>60000){result('规则文本过长，请先简化规则。','warn');return}
      pending=q;preview.disabled=true;result('正在本机试算…');
      timer=setTimeout(()=>{if(pending===q){update();result('试算超时，请重新预览。','warn')}},8000);
      c.send('preview',body);
    };
    function receive(m) {
      if(m.type!=='rulePreview'||!pending||m.requestId!==pending.requestId)return false;
      const q=pending;
      clear();update();
      if(!validRequest(q)||m.epoch!==undefined&&m.epoch!==c.state.epoch)return true;
      const reply=m.reply;
      if(m.error||!reply||typeof reply.match!=='string'||!reply.match.trim()||
         typeof reply.certain!=='boolean'||!(labels.has(reply.action)||!reply.certain&&reply.action==='待确认')){
        result(m.error||'无法确认规则，请检查草稿。','warn');return true;
      }
      const text=reply.certain===false?'还缺少匹配信息':labels.get(reply.action);
      const hit=reply.certain!==false&&reply.action===q.action&&reply.match==='第 '+(q.at+1)+' 行 · 进程名';
      result((q.target.trim()||'example.com')+' · '+reply.match+' → '+text+
        (hit?'。尚未改动草稿。':'。此目标未确认命中这条应用规则，请核对优先级。'),hit?'ok':'warn');
      checked=q;apply.disabled=q.text===rules.value;
      if(preview===document.activeElement||document.activeElement===document.body)
        note.scrollIntoView({block:'nearest',behavior:'instant'});
      return true;
    }
    apply.onclick=()=>{
      const q=checked;
      if(!validRequest(q)||q.text===rules.value){sync();refresh();return}
      history.push({from:rules.value,to:q.text});if(history.length>8)history.shift();
      rules.value=q.text;changed();
      result('已填入本地规则第 '+(q.at+1)+' 行。尚未保存。','ok');
      undo.focus({preventScroll:true});
    };
    undo.onclick=()=>{
      const last=history.at(-1);
      if(!canEdit()||!last||last.to!==rules.value)return;
      history.pop();rules.value=last.from;changed();result('已撤销，原草稿已恢复。');
      action.focus({preventScroll:true});
    };
    names.onchange=select;action.onchange=rank.onchange=target.oninput=update;
    target.onkeydown=e=>{if(e.key==='Enter'&&!e.isComposing){e.preventDefault();preview.click()}};
    up.onclick=()=>{if(rank.selectedIndex>0){rank.selectedIndex--;update()}};
    down.onclick=()=>{if(rank.selectedIndex+1<rank.length){rank.selectedIndex++;update()}};
    rules.addEventListener('input',()=>{if(!ownEdit&&origin){history.length=0;refresh()}});
    root.addEventListener('toggle',()=>{if(!root.open){clear();target.value=''}else if(!pending&&!checked)update()});
    return {open,dismiss,sync,receive};
  }
  window.OrbitProcessRules={attach,valid,key};
})();

