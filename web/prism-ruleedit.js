/* 星轨 · 本地规则。Only the explicit finish action writes the textarea.
   The native rule parser remains authoritative when settings are saved. */
(() => {
  'use strict';
  const kinds=new Map([
    ['DOMAIN-SUFFIX',['域名及子域','example.org','包含域名本身和所有子域。']],
    ['DOMAIN',['完整域名','api.example.org','仅匹配这个域名。']],
    ['PROCESS-NAME',['进程名','Browser.exe','按文件名匹配同名程序，无需填写路径。']],
    ['IP-CIDR',['IPv4 地址段','203.0.113.0/24','前缀为 0 至 32，单个地址用 /32。']],
    ['IP-CIDR6',['IPv6 地址段','2001:db8::/32','前缀为 0 至 128，单个地址用 /128。']],
    ['DST-PORT',['目标端口','443/8000-8080','支持 1 至 65535，多段用 / 分隔，最多 28 段。']],
    ['SRC-PORT',['来源端口','5000-5999','按发起连接一方的端口匹配，多段用 / 分隔。']],
    ['IN-PORT',['入站端口','7890','按星轨接收连接的端口匹配，多段用 / 分隔。']],
    ['NETWORK',['连接类型','TCP','匹配此协议的所有连接，注意排列顺序。']],
    ['DOMAIN-KEYWORD',['域名关键词','example','匹配域名中的英文、数字或符号 . - _。']],
    ['DOMAIN-WILDCARD',['域名通配符','*.example.org','用 * 匹配任意长度，用 ? 匹配一个字符。']],
    ['PROCESS-NAME-WILDCARD',['进程名通配符','Browser*.exe','支持 * 和 ?，仅填写文件名。']]
  ]);
  const fallback='FALLBACK-PROXY';
  // Shared with the offline lab. Exact hosts only, never all githubusercontent.com.
  const updateHosts=Object.freeze(['github.com','api.github.com','raw.githubusercontent.com',
    'release-assets.githubusercontent.com','objects.githubusercontent.com','codeload.github.com']);
  const actions=new Map([['PROXY','所选代理'],['DIRECT','直连'],['REJECT','拒绝'],['REJECT-DROP','丢弃'],[fallback,'兜底代理']]);
  // Suggestions are examples of executable names, never an installation inventory.
  const popular=[['Chrome','chrome.exe'],['Edge','msedge.exe'],['Firefox','firefox.exe'],
    ['Telegram','Telegram.exe'],['Discord','Discord.exe'],['Steam','steam.exe'],
    ['微信','Weixin.exe'],['微信旧版','WeChat.exe'],['QQ','QQ.exe'],['VS Code','Code.exe'],
    ['Git','git.exe'],['ChatGPT','ChatGPT.exe']];
  const isIp=k=>k==='IP-CIDR'||k==='IP-CIDR6';
  const isDomain=k=>k==='DOMAIN'||k==='DOMAIN-SUFFIX';
  function trim(s){
    let start=0,end=s.length;
    while(start<end&&(s[start]===' '||s[start]==='\t'))start++;
    while(start<end&&(s[end-1]===' '||s[end-1]==='\t'))end--;
    return s.slice(start,end);
  }
  const under=(name,suffix)=>name===suffix||name.endsWith('.'+suffix);
  const unsafe=/[\p{Cf}\p{Cs}\p{Zl}\p{Zp}\u0000-\u0008\u000a-\u001f\u007f-\u009f@]|:\/\/|(?:password|passwd|secret|token|auth|api[-_ ]?key|uuid|密钥|口令|密码)\s*[:=：]|(?:^|[ .])(?:bearer\s|basic\s|(?:sk-|gh[pousr]_)[a-z0-9_-]{16,})|[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}/iu;
  const decimal=(v,max)=>/^(0|[1-9][0-9]{0,4})$/.test(v)&&Number(v)<=max;
  const v4=s=>s.split('.').length===4&&s.split('.').every(n=>decimal(n,255));
  // Parsing a literal with URL only normalizes its notation. Nothing is resolved.
  function subnet(value,six){
    const [ip,n,...rest]=value.split('/');
    if(rest.length||!decimal(n,six?128:32))return;
    let bytes;
    if(!six){
      if(!v4(ip))return;
      bytes=ip.split('.').map(Number);
    }else{
      if(!/^[a-f0-9:.]{2,45}$/i.test(ip)||ip.includes('.')&&!v4(ip.slice(ip.lastIndexOf(':')+1)))return;
      let normal;
      try{normal=new URL('http://['+ip+']').hostname.slice(1,-1)}catch{return}
      const [a,b]=normal.split('::'),head=a?a.split(':'):[],tail=b?b.split(':'):[];
      bytes=[...head,...Array(8-head.length-tail.length).fill('0'),...tail].flatMap(x=>{
        const m=parseInt(x,16);return [m>>8,m&255];
      });
      if(bytes.slice(0,10).every(b=>b===0)&&bytes[10]===255&&bytes[11]===255)return;
    }
    const bits=bytes.map(b=>b.toString(2).padStart(8,'0')).join('');
    return {bits:bits.slice(0,+n),key:bits+'/'+n};
  }
  function ports(value){
    const pieces=value.split('/'),merged=[];
    if(pieces.length>28)return;
    for(const pair of pieces){
      const [lo,hi=lo,...rest]=pair.split('-');
      if(rest.length||!decimal(lo,65535)||!decimal(hi,65535)||+lo<1||+lo>+hi)return;
      merged.push([+lo,+hi]);
    }
    const ranges=[];
    for(const pair of merged.sort((a,b)=>a[0]-b[0])){
      const last=ranges.at(-1);
      if(last&&last[1]+1>=pair[0])last[1]=Math.max(last[1],pair[1]);
      else ranges.push(pair);
    }
    return ranges;
  }
  function inspect(kind,value,action,flag=''){
    if(action===fallback&&kind!=='DOMAIN')return {error:'兜底代理只适用于完整域名。'};
    if(!kinds.has(kind)||!actions.has(action)||flag&&(!isIp(kind)||!['no-resolve','resolve'].includes(flag)))
      return {error:'请检查匹配条件和处理方式。'};
    if(!value)return {error:'请填写匹配内容。'};
    if(value.length>512||unsafe.test(value))return {error:'请移除网址、敏感字段或隐藏字符，并检查长度。'};
    const r={kind,value,action,flag,key:value};
    if(isDomain(kind)){
      const bad={error:'请输入完整域名，例如 example.org。'};
      if(value.length>253||!/^[\p{L}\p{N}\p{M}_.-]+$/u.test(value)||value.normalize('NFKC')!==value)return bad;
      try{r.key=new URL('http://'+value).hostname}catch{return bad}
      if(r.key.length>253||r.key.split('.').some(p=>!p||p.length>63||p.startsWith('-')||p.endsWith('-'))||
        !/[a-z]/.test(r.key.split('.').at(-1)))return bad;
      if(under(r.key,'local')||under(r.key,'localhost'))return {error:'本地域名已有内置直连规则。'};
    }else if(isIp(kind)){
      const net=subnet(value,kind==='IP-CIDR6');
      if(!net)return {error:'请检查 IP 地址与前缀长度，例如 '+kinds.get(kind)[1]+'。'};
      Object.assign(r,net);
    }else if(kind.endsWith('-PORT')){
      r.ranges=ports(value);if(!r.ranges)return {error:'请输入 1 至 65535 的端口或范围，例如 443/8000-8080。'};
    }else if(kind.startsWith('PROCESS-')){
      if(value.length>200||value==='.'||value==='..'||!/^[\p{L}\p{N}_ .()+*?-]+$/u.test(value)||
        kind==='PROCESS-NAME'&&/[*?]/.test(value))return {error:'仅填写进程文件名，最多 200 个字符。'};
    }else if(kind==='NETWORK'){
      r.key=r.value=value.toUpperCase();if(!['TCP','UDP'].includes(r.key))return {error:'请选择 TCP 或 UDP。'};
    }else{
      if(value.length>253||!/^[a-z0-9._*?-]+$/i.test(value)||kind==='DOMAIN-KEYWORD'&&/[*?]/.test(value))
        return {error:'请检查域名条件中的字符。'};
      r.key=value.toLowerCase();
    }
    return r;
  }
  // Unknown directives are opaque rows. Never reinterpret them or rebuild
  // the file from the subset we can edit. Keep tabs, comments and blank lines.
  function parseLine(raw,line){
    const hash=raw.indexOf('#'),comment=hash>=0&&(hash===0||/[ \t]/.test(raw[hash-1]))?hash:raw.length;
    const before=raw.slice(0,comment),body=trim(before);
    if(!body)return;
    const opaque={line,raw};
    if(raw.length>512||unsafe.test(body))return opaque;
    const short=!body.includes(','),parts=short?body.split(/[ \t]+/):body.split(',').map(trim);
    if(short&&parts.length!==2||!short&&(parts.length<3||parts.length>4||parts.length===4&&!parts[3]))return opaque;
    let [kind,value,action,flag]=parts;
    if(short){
      const exact=kind[0]==='=';
      action=value;value=kind.slice(exact?1:0);kind=exact?'DOMAIN':'DOMAIN-SUFFIX';
      if(!value.includes('.'))return opaque;
      value=value.replace(/\.$/,'');
    }else kind=kind.toUpperCase();
    const r=inspect(kind,value,action.toUpperCase(),flag);
    if(r.error)return opaque;
    const indent=before.slice(0,before.indexOf(body)),suffix=raw.slice(indent.length+body.length);
    return {...r,raw,line,body,indent,suffix,short};
  }
  function format(r,old){
    let body=r.kind+','+r.value+','+r.action+(r.flag?','+r.flag:'');
    if(!old)return body;
    if(r.kind===old.kind&&r.value===old.value&&r.flag===old.flag){
      body=old.action===r.action?old.body:old.short?old.body.replace(/[^ \t]+$/,r.action):
        old.body.replace(/^([^,]*,[^,]*,[ \t]*)[^, \t]+/,(_,prefix)=>prefix+r.action);
    }else if(old.short&&isDomain(r.kind)&&r.value.includes('.')&&!r.value.includes('_')&&/[a-z]{2}$/i.test(r.key))
      body=(r.kind==='DOMAIN'?'=':'')+r.value+' '+r.action;
    return old.indent+body+old.suffix;
  }
  function wildcard(p,v){
    let i=0,j=0,star=-1,retry=0;
    while(j<v.length){
      if(p[i]==='*'){star=i++;retry=j}
      else if(p[i]==='?'||p[i]===v[j]){i++;j++}
      else if(star<0)return false;
      else{i=star+1;j=++retry}
    }
    while(p[i]==='*')i++;
    return i===p.length;
  }
  function covers(a,b){
    if(!a.kind)return false;
    if(isDomain(b.kind)){
      if(a.kind==='DOMAIN-SUFFIX')return under(b.key,a.key);
      if(a.kind==='DOMAIN-KEYWORD')return b.key.includes(a.key);
      if(a.kind==='DOMAIN-WILDCARD'&&b.kind==='DOMAIN')return wildcard(a.key,b.key);
    }
    if(b.kind==='PROCESS-NAME'){
      if(a.kind==='PROCESS-NAME-WILDCARD')return wildcard(a.key.toLowerCase(),b.key.toLowerCase());
      if(a.kind===b.kind)return a.key.toLowerCase()===b.key.toLowerCase();
    }
    if(a.kind!==b.kind)return false;
    if(isIp(b.kind))return (a.flag!=='no-resolve'||b.flag==='no-resolve')&&b.bits.startsWith(a.bits);
    if(b.ranges)return b.ranges.every(([lo,hi])=>a.ranges.some(([x,y])=>x<=lo&&hi<=y));
    return false;
  }
  const builtin=['0.0.0.0/8','10.0.0.0/8','100.64.0.0/10','127.0.0.0/8','169.254.0.0/16','172.16.0.0/12',
    '192.168.0.0/16','255.255.255.255/32','::/128','::1/128','fc00::/7','fe80::/10']
    .map(net=>({six:net.includes(':'),...subnet(net,net.includes(':'))}));
  function analyse(lines){
    const entries=lines.map(parseLine).filter(Boolean),seen=new Map(),notes=[];
    for(const [i,r] of entries.entries()){
      if(!r.kind)continue;
      const key=r.kind+','+r.key;
      if(seen.has(key)){
        r.duplicate=true;r.note='与第 '+(seen.get(key)+1)+' 条重复';
      }else{
        seen.set(key,i);
        const at=entries.findIndex((a,j)=>(j<i||r.action===fallback)&&a.action!==fallback&&covers(a,r));
        if(at!==-1)r.note='会被第 '+(at+1)+' 条先匹配';
        else if(isIp(r.kind)&&builtin.some(x=>x.six===(r.kind==='IP-CIDR6')&&r.bits.startsWith(x.bits)))
          r.note='内置直连优先';
      }
      if(r.note)notes.push(i);
    }
    return {lines,entries,notes,text:lines.join('\n')};
  }
  function limit(lines,count){
    if(count>256)return '本地规则最多 256 条。';
    if(lines.length-(lines.at(-1)===''?1:0)>512)return '本地规则最多 512 行。';
    if(lines.some(s=>s.length>512))return '每行最多 512 个字符，含注释。';
    if(lines.join('\n').length>32768)return '本地规则最多 32768 个字符。';
    return '';
  }

  function attach(c){
    const rules=document.getElementById('clientRules'),label=rules?.closest('label');
    if(!label||!c.dialog)return;
    const icon=(name,size=16)=>window.PrismIcon?.(name,size)||'';
    const launch=document.createElement('button'),slot=document.createElement('div');
    slot.className='pre-slot';launch.type='button';launch.id='prismRuleEditOpen';launch.hidden=true;
    launch.innerHTML=icon('stack')+'可视化编辑';
    launch.setAttribute('aria-haspopup','dialog');launch.setAttribute('aria-controls','prismRuleEdit');
    label.before(slot);slot.append(label,launch);
    const modal=document.createElement('dialog');
    modal.id='prismRuleEdit';modal.setAttribute('aria-labelledby','preTitle');modal.setAttribute('aria-describedby','preHint');
    modal.innerHTML=`
      <div class="pre-head">
        <div class="pre-history">
          <button type="button" id="preUndo" title="撤销上一步  Ctrl+Z">${icon('repeat')}撤销</button>
          <button type="button" id="preRedo" aria-label="重做" title="重做  Ctrl+Y">${icon('repeat')}</button>
        </div>
        <h2 id="preTitle">可视化编辑规则</h2>
        <button type="button" id="preClose" aria-label="关闭可视化编辑" title="关闭  Esc">${icon('close',18)}</button>
      </div>
      <div class="pre-main">
        <div class="pre-left">
          <div class="pre-bar">
            <h3>匹配顺序</h3><span id="preCount"></span>
            <button type="button" id="preWarnings" title="定位下一处提醒"></button>
            <button type="button" id="preNew">${icon('plus')}新增</button>
          </div>
          <div id="preFind" hidden>
            <input id="preQuery" type="text" aria-label="定位规则" autocomplete="off" spellcheck="false"
              placeholder="查找规则" maxlength="255">
            <span id="preMatches" role="status"></span>
            <button type="button" id="prePrevious" aria-label="上一处匹配" title="上一处  Shift+Enter">${icon('down')}</button>
            <button type="button" id="preNext" aria-label="下一处匹配" title="下一处  Enter">${icon('down')}</button>
          </div>
          <div class="pre-list-area">
            <div id="preList" role="listbox" aria-label="本地规则，按上下方向键选择，按 Alt 加方向键调整顺序"></div>
            <div id="preEmpty">${icon('stack',34)}<strong>还没有本地规则</strong><span>选择条件，添加第一条规则。</span>
              <div class="pre-start">
                <button type="button" data-kind="DOMAIN-SUFFIX">按域名</button>
                <button type="button" data-kind="PROCESS-NAME">按应用</button>
                <button type="button" data-kind="IP-CIDR">按 IP 段</button>
              </div>
            </div>
          </div>
          <div class="pre-tools">
            <button type="button" id="preUp" title="上移  Alt+↑">${icon('down')}上移</button>
            <button type="button" id="preDown" title="下移  Alt+↓">${icon('down')}下移</button>
            <select id="prePosition" aria-label="移动到指定位置"></select>
            <button type="button" id="preDelete" title="删除所选规则  Delete">删除</button>
          </div>
        </div>
        <section class="pre-editor" id="preAppPane" aria-label="应用分流" hidden>
          <div class="pre-edit-head"><h3>选择应用</h3>
            <button type="button" id="preAppBack">返回规则</button>
          </div>
          <div class="pre-app-pick">
            <select id="preAppSelect" aria-label="选择应用" autocomplete="off"></select>
            <input type="file" accept=".exe" id="preAppFile" hidden>
            <button type="button" id="preAppBrowse">选择程序</button>
          </div>
          <div class="pre-app-fetch">
            <button type="button" id="preAppRead">本次联网</button>
            <p id="preAppSource" role="status"></p>
          </div>
          <div id="preAppActions" role="group" aria-label="联网策略">
            <button type="button" data-policy="PROXY">主线代理</button>
            <button type="button" data-policy="DIRECT">直连</button>
            <button type="button" data-policy="REJECT">拒绝</button>
          </div>
          <p id="preAppReview" role="status"></p>
          <div class="pre-app-scope">
            <p id="preAppMode"></p>
            <p>普通应用访问本机和私网时直连。其他连接先匹配本地规则，再看订阅。</p>
            <p>隐私中心已固定主线的应用会拒绝本机、私网及命中拒绝规则的连接，其余走主线。</p>
          </div>
          <button type="button" id="preAppStage">加入草稿</button>
        </section>
        <div class="pre-editor" id="preStandard">
          <div class="pre-edit-head"><h3 id="preHeading"></h3>
            <button type="button" id="preApps" aria-controls="preAppPane">应用分流</button>
            <button type="button" id="prePreset" title="将 GitHub 与星轨更新的完整域名加入草稿，仅替代订阅的最终直连">+ GitHub 与更新</button>
          </div>
          <div id="preOpaque" hidden>${icon('info',22)}<strong>保留原文</strong>
            <p>这个条件需要在文本框中编辑。其他规则可以移到它的前面或后面。</p></div>
          <div id="preFields">
            <label class="pre-type" for="preKind">匹配条件<select id="preKind" autocomplete="off"></select></label>
            <div class="pre-criteria">
              <label for="preValue" id="preLabel">匹配内容</label>
              <input id="preValue" type="text" autocomplete="off" maxlength="513" spellcheck="false" aria-describedby="preHelp preFeedback">
              <select id="preNetwork" autocomplete="off" aria-label="连接类型" hidden><option>TCP</option><option>UDP</option></select>
              <p id="preHelp"></p>
              <label class="pre-check" hidden><input id="preNoResolve" type="checkbox">仅匹配已知 IP，跳过域名解析</label>
            </div>
            <div><span id="preActionLabel">处理方式</span><div id="preActions" role="radiogroup" aria-labelledby="preActionLabel"></div></div>
            <div id="preFeedback" role="status" aria-live="polite"></div>
            <div class="pre-change">
              <button type="button" id="preReset">放弃修改</button>
              <button type="button" id="preStage"></button>
            </div>
          </div>
        </div>
      </div>
      <div class="pre-foot">
        <p id="preHint"></p>
        <button type="button" id="preCancel">取消</button>
        <button type="button" id="preFinish">填入本地规则</button>
      </div>`;
    document.body.append(modal);
    const $=key=>modal.querySelector('#pre'+key),list=$('List'),kind=$('Kind'),value=$('Value'),net=$('Network'),
      flag=$('NoResolve'),radios=$('Actions'),stage=$('Stage'),finish=$('Finish'),feedback=$('Feedback'),rank=$('Position'),
      find=$('Find'),query=$('Query');
    for(const [key,[name]] of kinds)kind.add(new Option(name,key));
    for(const [key,name] of actions){
      const item=document.createElement('label'),radio=document.createElement('input');
      radio.type='radio';radio.name='preChoice';radio.value=key;radio.autocomplete='off';item.append(radio,name);
      if(key==='REJECT-DROP')item.title='静默丢弃连接，不返回拒绝响应';
      radios.append(item);
    }

    let doc,session,index=-1;
    const undo=[],redo=[];
    const eligible=()=>c.visible&&!document.hidden&&c.dialog.open&&c.panel==='clSettings'&&
      !c.private&&c.state?.engine==='native'&&!c.state.private&&c.state.testing===false&&
      !c.state.parallel&&!c.state.runtimeMissing&&!c.state.libraryClosed&&!c.state.readOnly&&typeof c.state.network?.rules==='string'&&
      rules.isConnected&&c.dialog.contains(rules)&&!rules.disabled&&!rules.readOnly&&rules===document.getElementById('clientRules');
    const idle=()=>!c.inFlight&&!c.state.busy&&!c.state.operation&&!c.state.uncertain&&!c.state.fault;
    const stamp=()=>[c.state.epoch,c.state.profileId,c.id,c.profile?.revision,c.routeProfile?.id,c.routeProfile?.revision,
      c.page,c.state.network.rules,rules.value,c.state.mode,c.state.running,c.state.selected,c.state.startedAt,
      c.state.route?.at(-1),c.state.balanced,document.getElementById('clientRoutes')?.checked];
    const valid=()=>session&&eligible()&&stamp().every((v,i)=>v===session.stamp[i]);
    const current=()=>doc?.entries[index];
    const selected=()=>radios.querySelector(':checked').value;
    function discard(){
      hideApps();
      session=doc=null;index=-1;undo.length=redo.length=0;
      list.replaceChildren();rank.replaceChildren();value.value=query.value='';feedback.textContent='';
      $('Heading').textContent=$('Hint').textContent=$('Matches').textContent=$('Count').textContent=$('Warnings').textContent='';
      if(modal.open)modal.close();
    }
    function dismiss(){discard();launch.hidden=true}
    function sync(){
      launch.hidden=!eligible();
      const tooLong=!launch.hidden&&(rules.value.length>32768||rules.value.split('\n').length>(rules.value.endsWith('\n')?513:512));
      launch.disabled=launch.hidden||!idle()||tooLong;
      launch.title=tooLong?'请在文本框中将规则精简至 512 行和 32768 个字符以内。':'在本机草稿中排序和检查规则';
      if(session&&(!valid()||!idle()||hostChanges.takeRecords().length||!modal.open))discard();
    }
    function active(){
      sync();return !!session&&modal.open;
    }
    const hostChanges=new MutationObserver(()=>{if(session)discard()});
    hostChanges.observe(c.dialog,{attributes:true,attributeFilter:['open','data-panel']});
    // Snapshot only the settings that affect this particular preview. Nothing
    // is staged until the same draft and live session have been checked again.
    function appPlan(name,action,checkOnly=false){
      const s=c.state,text=s?.network?.rules;
      if(!s?.running||s.engine!=='native'||s.testing!==false||s.private||c.private||s.readOnly||
        s.parallel||s.runtimeMissing||s.libraryClosed||!idle()||document.hidden||
        !s.profileId||!s.startedAt||typeof text!=='string'||text.length>32768||
        typeof name!=='string'||name.trim()!==name||!/^.+\.exe$/i.test(name))return null;
      const target=inspect('PROCESS-NAME',name,'PROXY');
      if(target.error)return null;
      if(checkOnly)return true;
      const lines=text.replace(/\r\n?/g,'\n').split('\n');
      if(lines.length>513)return null;
      const entries=lines.map(parseLine).filter(Boolean);
      let exact=-1,before=-1,count=0,opaque=false;
      entries.forEach((r,i)=>{
        if(!r.kind)opaque=true;
        if(!covers(r,target))return;
        if(before<0)before=i;
        if(r.kind===target.kind){count++;if(exact<0)exact=i}
      });
      const old=entries[exact],first=entries[before];
      action=action||old?.action||'PROXY';
      if(!actions.has(action)||action===fallback)return null;
      const warnings=[];
      if(count>1)warnings.push('有 '+count+' 条同名规则，请检查顺序。');
      if(first&&before!==exact)warnings.push('第 '+(before+1)+' 条通配规则会先匹配（'+actions.get(first.action)+'）。请在编辑器中调整顺序。');
      if(opaque)warnings.push('含未解析的文本规则，请复核优先级。');
      if(s.mode!=='rule')warnings.push('当前为'+(s.mode==='global'?'全局':s.mode==='direct'?'直连':'非规则')+'模式，切换到规则模式后才生效。');
      if(s.pending)warnings.push('按已保存的设置预览，内核运行的版本可能不同。');
      return {
        seed:Object.freeze({name,action,exact,text,epoch:s.epoch,started:s.startedAt,profile:s.profileId,mode:s.mode,pending:!!s.pending}),
        summary:old?'第 '+(exact+1)+' 条同名规则 · '+actions.get(old.action):'没有同名精确规则',
        impact:old?(old.action===action?'查看原规则':'修改第 '+(exact+1)+' 条'):'追加到末尾',
        warnings:warnings.join(''),target:actions.get(action)
      };
    }
    function validAppSeed(seed){
      const current=seed&&appPlan(seed.name,seed.action)?.seed;
      return !!current&&Object.keys(current).every(key=>current[key]===seed[key]);
    }
    function open(seed,apps=false){
      sync();
      if(seed&&(!validAppSeed(seed)||rules.value!==seed.text.replace(/\r\n?/g,'\n')||session))return false;
      if(launch.hidden||launch.disabled)return false;
      if(session&&modal.open)return true;
      hostChanges.takeRecords();
      session={stamp:stamp(),original:rules.value};doc=analyse(rules.value.split('\n'));
      index=seed?seed.exact:-1;render();modal.showModal();list.scrollTop=0;
      if(seed){
        if(index<0){kind.value='PROCESS-NAME';value.value=seed.name}
        for(const radio of radios.querySelectorAll('input'))radio.checked=radio.value===seed.action;
        refresh();
        if(index>=0)rowAt(index)?.scrollIntoView({block:'nearest'});
        if(matchMedia('(max-width:685px)').matches)$('Standard').scrollIntoView({block:'nearest'});
      }
      if(apps&&!seed)showApps();
      else value.focus({preventScroll:true});
      return true;
    }
    function close(){
      discard();sync();
      if(!launch.hidden&&!launch.disabled)launch.focus();
    }
    function fields(){
      const k=kind.value,old=current();
      return {k,v:k==='NETWORK'?net.value:trim(value.value),a:selected(),
        f:isIp(k)?flag.checked?'no-resolve':old?.flag==='resolve'?'resolve':'':''};
    }
    function dirty(){
      const old=current();if(old&&!old.kind)return false;
      const {k,v,a,f}=fields();
      return old?k!==old.kind||v!==old.value||a!==old.action||f!==old.flag:!!v;
    }
    function candidate(){
      const {k,v,a,f}=fields(),r=inspect(k,v,a,f),old=current();
      if(r.error)return r;
      const duplicate=doc.entries.findIndex((e,i)=>index!==i&&e.kind===k&&e.key===r.key);
      if(duplicate!==-1)return {error:'与第 '+(duplicate+1)+' 条条件重复。请修改已有规则。'};
      const lines=doc.lines.slice(),raw=format(r,old);
      if(old)lines[old.line]=raw;
      else if(lines.length===1&&lines[0]==='')lines[0]=raw;
      else lines.splice(lines.length-(lines.at(-1)===''?1:0),0,raw);
      const error=limit(lines,doc.entries.length+(old?0:1));
      if(error)return {error};
      const prior=doc.entries.findIndex((e,i)=>i!==index&&(index===-1||i<index||r.action===fallback)&&e.action!==fallback&&covers(e,r));
      return {lines,prior};
    }
    function feedbackText(message,tone=''){
      feedback.textContent=message;feedback.dataset.tone=tone;
    }
    const appPane=$('AppPane'),appSelect=$('AppSelect'),appFile=$('AppFile'),appRead=$('AppRead'),
      appStage=$('AppStage'),appSource=$('AppSource'),appReview=$('AppReview'),
      policies=Array.from($('AppActions').querySelectorAll('button'));
    let appPolicy='',appRequest=null,appTimer=0,capability=false,
      serial=730000000+Math.floor(Math.random()*10000000),recent=[],localFile='';
    const safeApp=name=>window.OrbitProcessRules?.valid?.(name)&&!inspect('PROCESS-NAME',name,'PROXY').error;
    const appKey=name=>window.OrbitProcessRules?.key(name)||'';
    const appActive=()=>active()&&!appPane.hidden;
    const canRead=()=>capability&&c.state.running&&Number.isSafeInteger(c.state.startedAt)&&c.state.startedAt>0&&
      Number.isSafeInteger(c.state.epoch)&&c.state.epoch>0&&!c.connections?.private;
    function endRead(){
      clearTimeout(appTimer);appRequest=null;appRead.removeAttribute('aria-busy');
    }
    function hideApps(){
      endRead();appFile.value='';appSelect.replaceChildren();recent=[];localFile=appPolicy='';
      appReview.textContent=appSource.textContent=$('AppMode').textContent='';
      appPane.hidden=true;$('Standard').hidden=false;$('Title').textContent='可视化编辑规则';
    }
    function showApps(){
      if(!active()||dirty())return;
      hideApps();
      $('Title').textContent='应用分流';$('Standard').hidden=true;appPane.hidden=false;
      $('Hint').textContent='按文件名匹配，所有配置共用。先加入草稿，再填入并保存。';
      $('Hint').dataset.warn='false';
      finish.disabled=true;appRead.disabled=!canRead();
      appSource.textContent=appRead.disabled?'可使用示例或选择本机程序。':'点击读取本次会话的应用名。';
      $('AppMode').textContent=c.state.mode==='rule'?'仅影响同名程序通过星轨发起的新连接。':
        '当前为'+(c.state.mode==='global'?'全局':'直连')+'模式，保存后需切到规则模式。';
      appChoices();appPane.scrollTop=0;appSelect.focus({preventScroll:true});
      if(matchMedia('(max-width:685px)').matches)appPane.scrollIntoView({block:'nearest'});
    }
    function appChoices(selected=''){
      const known=new Map();
      appSelect.replaceChildren(new Option('选择应用或程序文件',''));
      const group=(label,items)=>{
        const section=document.createElement('optgroup');section.label=label;
        for(const [title,name] of items){
          if(!safeApp(name)||known.has(appKey(name)))continue;
          known.set(appKey(name),name);section.append(new Option(title?title+' · '+name:name,name));
        }
        if(section.children.length)appSelect.append(section);
      };
      group('已有规则',doc.entries.filter(r=>r.kind==='PROCESS-NAME').map(r=>[null,r.value]));
      group('本机选择',[[null,localFile]]);
      group('本次联网',recent.map(name=>[null,name]));
      group('常用应用示例',popular);
      appSelect.value=known.get(appKey(selected))||'';
      appPolicy='';appPreview();
    }
    function appProposal(){
      const name=appSelect.value;
      if(!safeApp(name))return {error:'仅按 .exe 文件名匹配，不读取程序内容。'};
      const r=inspect('PROCESS-NAME',name,appPolicy||'PROXY');
      const match=doc.entries.findIndex(e=>e.kind===r.kind&&appKey(e.value)===appKey(name));
      if(match>=0)return {match,error:'第 '+(match+1)+' 条已设置为「'+actions.get(doc.entries[match].action)+'」。保留原规则，可定位后手动修改。'};
      const prior=doc.entries.findIndex(e=>e.kind==='PROCESS-NAME-WILDCARD'&&covers(e,r));
      if(prior>=0)return {match:prior,error:'第 '+(prior+1)+' 条通配规则已匹配此程序，处理方式为「'+actions.get(doc.entries[prior].action)+'」。请先核对原规则。'};
      const lines=doc.lines.slice(),raw=format(r);
      if(lines.length===1&&!lines[0])lines[0]=raw;
      else lines.splice(lines.length-(lines.at(-1)===''?1:0),0,raw);
      const error=limit(lines,doc.entries.length+1);
      if(error)return {error};
      return {lines,raw};
    }
    function appPreview(){
      const plan=appProposal();
      for(const b of policies){
        b.disabled=!!plan.error;b.setAttribute('aria-pressed',String(!b.disabled&&appPolicy===b.dataset.policy));
      }
      appStage.textContent=plan.match!=null?'定位原规则':'加入草稿';
      appStage.disabled=plan.match==null&&(!!plan.error||!appPolicy);
      const s=c.state,leaf=s.route?.at(-1);
      const caution=appPolicy==='PROXY'&&(!s.running||!s.selected||!leaf||s.balanced||s.automatic||
        s.changedProfile||s.pending||['DIRECT','REJECT','REJECT-DROP'].includes(leaf));
      appReview.dataset.warn=String(!!appSelect.value&&(!!plan.error||!!caution));
      appReview.textContent=plan.error||(!appPolicy?'请选择联网策略。':
        '第 '+(doc.entries.length+1)+' 条 · '+appSelect.value+' → '+(appPolicy==='PROXY'?'主线代理':actions.get(appPolicy))+
        (caution?'。主线未确认，请核对代理节点。':''));
    }
    function receive(m){
      if(m?.type==='windowState'){
        capability=m.appTraffic===true&&!m.hidden&&!m.fullscreen&&!m.compact;
        if(!capability&&!appPane.hidden){hideApps();if(session)reset()}
        return false;
      }
      if(m?.type!=='appTrafficResult'||!appRequest||appRequest.requestId!==m.requestId)return false;
      const job=appRequest;endRead();
      if(!appActive()||!canRead()||job.epoch!==c.state.epoch||job.startedAt!==c.state.startedAt)return true;
      appRead.disabled=false;
      if(m.epoch!==job.epoch||m.startedAt!==job.startedAt||m.action!=='snapshot'||m.ok!==true||
        !Array.isArray(m.rows)||m.rows.length>130){appSource.textContent='会话已变化，请重新读取。';return true}
      const apps=new Map();
      for(const r of m.rows){
        if(!Number.isSafeInteger(r?.id)||r.id<2||r.id>129||!safeApp(r.name))continue;
        apps.set(appKey(r.name),r.name);
        if(apps.size===128)break;
      }
      recent=Array.from(apps.values());
      appSource.textContent=recent.length?'已识别 '+recent.length+' 个应用，请在上方选择。':'本次会话暂无可用应用名。';
      const policy=appPolicy;appChoices(appSelect.value);
      if(policy&&appSelect.value){appPolicy=policy;appPreview()}
      return true;
    }
    appRead.onclick=()=>{
      if(!appActive()||!canRead()||appRequest)return;
      const {epoch,startedAt}=c.state,requestId=++serial;
      appRequest={epoch,startedAt,requestId};appRead.disabled=true;appRead.setAttribute('aria-busy','true');
      appSource.textContent='正在读取本次会话…';
      appTimer=setTimeout(()=>{if(appActive()&&appRequest?.requestId===requestId){
        endRead();appRead.disabled=!canRead();appSource.textContent='读取超时，请重试。';
      }},4000);
      c.post({type:'appTraffic',action:'snapshot',requestId,epoch});
    };
    $('AppBrowse').onclick=()=>{if(appActive()){appFile.value='';appFile.click()}};
    appFile.onchange=()=>{
      const name=appFile.files?.length===1?appFile.files[0].name:'';
      appFile.value='';
      if(!appActive())return;
      endRead();appRead.disabled=!canRead();
      if(!safeApp(name)){appSource.textContent='请选用有效的 .exe 文件名。';appSelect.value='';appPolicy='';appPreview();return}
      localFile=name;appChoices(name);appSource.textContent='仅读取文件名，同名程序共用。';
    };
    appSelect.onchange=()=>{if(appActive()){appPolicy='';appPreview()}};
    for(const b of policies)b.onclick=()=>{if(appActive()&&!b.disabled){appPolicy=b.dataset.policy;appPreview()}};
    appStage.onclick=()=>{
      if(!appActive()||appStage.disabled)return;
      const plan=appProposal();
      if(plan.match!=null){hideApps();choose(plan.match);return}
      if(plan.error||!appPolicy)return;
      hideApps();change(plan.lines,doc.entries.length);
      $('Hint').textContent='已加入第 '+(index+1)+' 条草稿。填入并保存后，规则模式下生效。';
    };
    $('Apps').onclick=showApps;
    $('AppBack').onclick=()=>{if(appActive()){hideApps();reset();$('Apps').focus()}};
    function addPreset(){
      if(!active()||dirty())return;
      const missing=updateHosts.filter(host=>!doc.entries.some(r=>r.kind==='DOMAIN'&&r.key===host));
      if(!missing.length){$('Hint').textContent='这组域名都已有完整规则，保留原设置。';return}
      const lines=doc.lines.slice(),count=doc.entries.length;
      lines.splice(lines.length-(lines.at(-1)===''?1:0),0,...missing.map(host=>'DOMAIN,'+host+','+fallback));
      const error=limit(lines,count+missing.length);
      if(error){$('Hint').dataset.warn='true';$('Hint').textContent=error;return}
      change(lines,count);
      $('Hint').textContent='已加入 '+missing.length+' 条草稿，保留已有规则。填入并保存后生效，可撤销。';
    }
    function describeFallback(){
      const s=c.state,leaf=s.route?.at(-1);
      if(!document.getElementById('clientRoutes')?.checked)return '未开启订阅分流，当前不会使用兜底代理。';
      if(c.routeProfile?.routeInfo?.fallback!=='DIRECT')return '当前订阅没有以 MATCH,DIRECT 结尾，兜底代理不生效。';
      if(s.mode!=='rule')return '请在规则模式下使用，其他模式跳过这些规则。';
      if(!s.running||s.profileId!==c.routeProfile?.id||!s.selected||!leaf||s.balanced||s.automatic||s.pending||s.changedProfile)
        return '主线尚未确认，请选择可用的代理节点并检查网络。';
      if(['DIRECT','REJECT','REJECT-DROP'].includes(leaf))return '主线没有指向代理节点，请先切换线路。';
      return '将使用所选主线。请在分流实验室查看哪些域名会命中。';
    }
    function refresh(){
      const old=current(),pending=dirty(),blocked=!old?.kind||pending,opaque=old&&!old.kind;
      const count=doc.entries.length,duplicates=doc.entries.some(r=>r.duplicate),summary=limit(doc.lines,count);
      const k=kind.value,network=k==='NETWORK',ip=isIp(k);
      $('Preset').disabled=pending;
      $('Apps').disabled=pending;
      const choice=radios.querySelector('input[value="FALLBACK-PROXY"]');
      choice.parentElement.hidden=k!=='DOMAIN'&&!choice.checked;
      const [title,example,hint]=kinds.get(k);
      value.hidden=network;net.hidden=!network;flag.parentElement.hidden=!ip;
      value.placeholder=example;$('Help').textContent=hint;
      if(choice.checked)$('Help').textContent='只替代订阅末尾的 MATCH,DIRECT。内置、本地和订阅的其他规则始终优先。';
      $('Label').htmlFor=network?net.id:value.id;$('Label').textContent=ip?'地址及前缀':network?'协议':'匹配内容';
      $('Undo').disabled=!undo.length||pending;$('Redo').disabled=!redo.length||pending;
      $('Up').disabled=blocked||index===0;$('Down').disabled=blocked||index>=count-1;
      $('Delete').disabled=blocked;rank.disabled=blocked||count<2;
      $('New').disabled=index===-1||pending;$('Reset').hidden=!pending;
      for(const choice of modal.querySelectorAll('.pre-start button'))choice.disabled=pending;
      query.disabled=pending;
      updateFind();
      stage.textContent=old?'更新这条规则':'添加到列表';stage.disabled=!pending;
      finish.disabled=pending||doc.text===session.original||duplicates||!!summary;
      $('Hint').textContent=pending?'请先完成或放弃当前修改。':summary||(
        duplicates?'存在重复条件，请先修改或删除。':'保存并应用后，规则模式下生效。本机和私网优先直连。');
      $('Hint').dataset.warn=String(duplicates||!!summary);
      value.removeAttribute('aria-invalid');
      if(opaque)return;
      if(choice.checked&&!pending&&!old?.note){feedbackText(describeFallback());return}
      if(!pending){
        feedbackText(old?.note||(!old?'新规则会排在列表末尾。':'按顺序匹配，命中一条即停止。'),old?.note?'warn':'');
        return;
      }
      const result=candidate();
      if(result.error){
        stage.disabled=true;feedbackText(result.error,'warn');
        if(!network)value.setAttribute('aria-invalid','true');
      }else if(result.prior!==-1)feedbackText('第 '+(result.prior+1)+' 条会先匹配，可在列表中调整顺序。','warn');
      else feedbackText(title+'  →  '+actions.get(selected()));
    }
    function reset(){
      const r=current();
      $('Heading').textContent=r?'第 '+(index+1)+' 条规则':'新增规则';
      $('Opaque').hidden=!r||!!r.kind;$('Fields').hidden=!$('Opaque').hidden;
      kind.value=r?.kind||'DOMAIN-SUFFIX';flag.checked=r?.flag==='no-resolve';
      value.value=r?.kind&&r.kind!=='NETWORK'?r.value:'';
      net.value=r?.kind==='NETWORK'?r.key:'TCP';
      for(const radio of radios.querySelectorAll('input'))radio.checked=radio.value===(r?.action||'PROXY');
      refresh();
    }
    function rowAt(i){return list.children[i]}
    // Locate without filtering. Positions and earlier-match diagnostics always
    // refer to the complete list, including opaque rules.
    function updateFind(step){
      if(find.hidden)return;
      const needle=trim(query.value).toLowerCase(),hits=[];
      if(needle)doc.entries.forEach((r,i)=>{
        const content=r.kind?[r.kind,kinds.get(r.kind)[0],r.value,r.action,actions.get(r.action)].join(' '):'文本规则';
        if(content.toLowerCase().includes(needle))hits.push(i);
      });
      const n=hits.length,position=hits.indexOf(index);
      $('Matches').textContent=needle?n?(position<0?n+' 处':(position+1)+' / '+n):'无匹配':'';
      $('Previous').disabled=$('Next').disabled=query.disabled||!n;
      if(step!==undefined&&!query.disabled&&n){
        const target=step===0?0:position<0?(step>0?0:n-1):(position+step+n)%n;
        choose(hits[target],false);
      }
    }
    function mark(focus=false){
      if(!appPane.hidden)hideApps();
      const previous=list.querySelector('[aria-selected="true"]');
      if(previous)previous.setAttribute('aria-selected','false');
      list.querySelector('[tabindex="0"]')?.setAttribute('tabindex','-1');
      const row=rowAt(index),target=row||rowAt(0);
      if(row)row.setAttribute('aria-selected','true');
      if(target)target.tabIndex=0;
      rank.value=String(index);reset();
      if(focus)(target||value).focus({preventScroll:true});
      if(row&&modal.open)row.scrollIntoView({block:'nearest'});
    }
    function choose(i,focus=true){
      if(!active()||dirty()){
        if(session){feedbackText('请先完成或放弃当前修改。','warn');(value.hidden?net:value).focus()}
        return;
      }
      index=i;mark(focus);
    }
    function span(cls,content){
      const s=document.createElement('span');s.className=cls;s.textContent=content;return s;
    }
    function render(focus=false){
      const {entries,notes}=doc;
      const rows=document.createDocumentFragment(),positions=document.createDocumentFragment();
      find.hidden=entries.length<8;if(find.hidden)query.value='';
      $('Count').textContent=entries.length+' / 256';$('Empty').hidden=!!entries.length;
      $('Warnings').hidden=!notes.length;$('Warnings').textContent=notes.length+' 处提醒';
      positions.append(new Option('调整位置','-1'));
      positions.firstChild.disabled=true;
      entries.forEach((r,i)=>{
        const row=document.createElement('button');row.type='button';row.tabIndex=-1;
        row.setAttribute('role','option');row.setAttribute('aria-selected','false');
        const detail=span('pre-desc',''),status=span('pre-tag',actions.get(r.action)||'保留原文');
        status.dataset.action=r.action||'';
        detail.append(span('pre-name',r.kind?r.value:'文本规则 · 第 '+(r.line+1)+' 行'),
          span('pre-caption',r.kind?kinds.get(r.kind)[0]+(r.flag==='no-resolve'?' · 不解析':'')+(r.suffix.includes('#')?' · 含注释':''):'在文本框中编辑'));
        if(r.note)detail.append(span('pre-note',r.note));
        row.append(span('pre-order',String(i+1)),detail,status);
        row.onclick=e=>{
          choose(i);
          if(e.detail&&!dirty()&&index===i&&current()?.kind&&matchMedia('(max-width:685px)').matches){
            (value.hidden?net:value).focus({preventScroll:true});
            $('Standard').scrollIntoView({block:'nearest'});
          }
        };
        positions.append(new Option('第 '+(i+1)+' 条',String(i)));rows.append(row);
      });
      list.replaceChildren(rows);rank.replaceChildren(positions);mark(focus);
    }
    function remember(stack){
      stack.push({text:doc.text,index});if(stack.length>32)stack.shift();
    }
    function change(lines,next){
      remember(undo);redo.length=0;
      doc=analyse(lines);index=next;render(true);
    }
    function history(from,to){
      if(!active()||dirty()||!from.length)return;
      remember(to);
      const prev=from.pop();doc=analyse(prev.text.split('\n'));index=prev.index;render(true);
    }
    function move(to){
      if(!active()||dirty()||!current()?.kind||index===to||!doc.entries[to])return;
      // Keep standalone comments and blank lines in their original slots.
      const lines=doc.lines.slice(),ordered=doc.entries.map(r=>r.raw);
      ordered.splice(to,0,...ordered.splice(index,1));
      doc.entries.forEach((r,i)=>{lines[r.line]=ordered[i]});change(lines,to);
    }
    function remove(){
      if(!active()||dirty()||!current()?.kind)return;
      const old=current(),lines=doc.lines.slice();
      if(old.suffix.includes('#'))lines[old.line]=old.indent+old.suffix;
      else lines.splice(old.line,1);
      change(lines.length?lines:[''],Math.min(index,doc.entries.length-2));
    }
    function add(){
      if(!active()||!dirty()||stage.disabled)return;
      const result=candidate();
      if(result.error){feedbackText(result.error,'warn');return}
      change(result.lines,index<0?doc.entries.length:index);
    }
    function confirm(){
      if(!active()||finish.disabled||dirty()||doc.text===session.original||doc.entries.some(r=>r.duplicate)||
        limit(doc.lines,doc.entries.length))return;
      const text=doc.text;
      rules.value=text;
      discard();
      rules.dispatchEvent(new Event('input',{bubbles:true}));
      rules.dispatchEvent(new Event('change',{bubbles:true}));
      if(eligible())rules.focus();
    }
    launch.onclick=e=>{e.stopPropagation();open()};
    modal.onclick=e=>e.stopPropagation();
    modal.oncancel=e=>{e.preventDefault();e.stopPropagation();close()};
    modal.onclose=()=>{if(!modal.open)discard()};
    $('Close').onclick=$('Cancel').onclick=close;finish.onclick=confirm;
    $('Undo').onclick=()=>history(undo,redo);$('Redo').onclick=()=>history(redo,undo);
    $('Preset').onclick=addPreset;
    $('New').onclick=()=>{choose(-1,false);if(session)value.focus()};
    for(const choice of modal.querySelectorAll('.pre-start button'))choice.onclick=()=>{
      if(active()&&!dirty()){if(!appPane.hidden)hideApps();kind.value=choice.dataset.kind;refresh();value.focus()}
    };
    query.oninput=e=>{if(!e.isComposing&&active())updateFind(0)};
    $('Previous').onclick=()=>updateFind(-1);$('Next').onclick=()=>updateFind(1);
    $('Up').onclick=()=>move(index-1);$('Down').onclick=()=>move(index+1);$('Delete').onclick=remove;
    rank.onchange=()=>move(Number(rank.value));
    $('Warnings').onclick=()=>{if(active())choose(doc.notes.find(i=>i>index)??doc.notes[0])};
    $('Reset').onclick=()=>{if(active()){reset();(value.hidden?net:value).focus()}};
    stage.onclick=add;
    $('Fields').oninput=()=>{if(active())refresh()};
    modal.onkeydown=e=>{
      if(e.isComposing||e.keyCode===229||e.defaultPrevented||!session)return;
      const key=e.key,field=e.target===value;
      if((e.ctrlKey||e.metaKey)&&e.code==='KeyF'&&!find.hidden&&!query.disabled){
        e.preventDefault();query.focus();query.select();return;
      }
      if(e.target===query&&key==='Enter'){e.preventDefault();updateFind(e.shiftKey?-1:1);return}
      if(field&&key==='Enter'){e.preventDefault();add();return}
      if(field||e.target===query)return;
      if((e.ctrlKey||e.metaKey)&&!e.altKey&&(e.code==='KeyZ'||e.code==='KeyY')){
        e.preventDefault();(e.code==='KeyY'||e.shiftKey?$('Redo'):$('Undo')).click();return;
      }
      const row=e.target.closest('[role=option]');if(!row)return;
      const pos=Array.prototype.indexOf.call(list.children,row),last=doc.entries.length-1;
      if(key==='Insert'){e.preventDefault();$('New').click();return}
      if(key==='Enter'){
        e.preventDefault();choose(pos,false);
        if(current()?.kind)(value.hidden?net:value).focus();
        return;
      }
      if(key==='Delete'){e.preventDefault();if(!e.repeat&&index===pos)remove();return}
      if(!['ArrowUp','ArrowDown','Home','End'].includes(key))return;
      e.preventDefault();
      const to=key==='Home'?0:key==='End'?last:Math.max(0,Math.min(last,pos+(key==='ArrowUp'?-1:1)));
      if(e.altKey&&pos===index)move(to);else choose(to);
    };
    new ResizeObserver(()=>{
      if(session&&modal.open&&index>=0&&!matchMedia('(max-width:685px)').matches)
        rowAt(index)?.scrollIntoView({block:'nearest'});
    }).observe(list);
    rules.addEventListener('input',sync);rules.addEventListener('change',sync);
    document.addEventListener('visibilitychange',sync);
    sync();return {open,sync,dismiss,appPlan,validAppSeed,receive};
  }
  window.PrismRuleEdit={attach,updateHosts};
})();
