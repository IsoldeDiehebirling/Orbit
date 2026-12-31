'use strict';
// Only the native controller can confirm a preference or an active engine.
window.PrismEngine=(()=>{
  const names={native:'星轨原生',auto:'自动',mihomo:'Mihomo'};
  const views=new WeakMap();
  const element=(tag,cls,text)=>{
    const el=document.createElement(tag);el.className=cls;
    if(text)el.textContent=text;return el;
  };
  const label=(el,text)=>{if(el.textContent!==text)el.textContent=text};
  const vector=(d)=>{
    const ns='http://www.w3.org/2000/svg',svg=document.createElementNS(ns,'svg'),path=document.createElementNS(ns,'path');
    svg.setAttribute('viewBox','0 0 24 24');svg.setAttribute('aria-hidden','true');
    path.setAttribute('d',d);svg.append(path);return svg;
  };
  function mount(group,s,flags){
    group.classList.add('pe-panel');
    const card=element('div','pm-listrow pa-picker pe-card'),head=element('div','pe-head');
    card.dataset.act='engineChoice';
    const glyph=element('span','pe-chip');
    glyph.append(vector('M8 5h8q3 0 3 3v8q0 3-3 3H8q-3 0-3-3V8q0-3 3-3ZM9 9h6v6H9zM9 2v3m6-3v3M9 19v3m6-3v3M2 9h3m-3 6h3m14-6h3m-3 6h3'));
    const text=element('div','pe-current'),title=element('b','pe-title'),state=element('span','pe-state');
    text.append(title,state);head.append(glyph,text);
    const select=element('div','pe-select'),hint=element('div','pe-hint'),notes=element('div','pe-note');
    select.setAttribute('role','group');select.setAttribute('aria-label','选择转发内核');
    hint.id='pe-hint';notes.id='pe-note';notes.setAttribute('role','status');
    const buttons=[],panel={buttons,head,title,state,hint,notes,card};views.set(group,panel);
    for(const [key,name] of Object.entries(names)){
      const b=element('button','pe-option');b.type='button';b.dataset.engine=key;
      b.setAttribute('aria-describedby','pe-hint pe-note');
      b.append(element('span','pe-name',name));
      if(key==='mihomo')b.append(element('span','pe-beta','实验'));
      b.addEventListener('click',e=>{
        e.stopPropagation();
        if(!b.isConnected||card.hidden||b.getAttribute('aria-disabled')==='true'||key===panel.choice)return;
        window.dispatchEvent(new CustomEvent('orbit-engine-change',{detail:key}));
      });
      b.addEventListener('keydown',e=>{
        if(e.altKey||e.ctrlKey||e.metaKey||e.isComposing)return;
        const pos=buttons.indexOf(b),next={ArrowLeft:(pos+2)%3,ArrowRight:(pos+1)%3,Home:0,End:2}[e.key];
        if(!Number.isInteger(next))return;
        e.preventDefault();e.stopPropagation();buttons[next].focus();
      });
      buttons.push(b);select.append(b);
    }
    card.append(head,select,hint,notes);group.append(card);
    refresh(panel,s,flags);
  }
  function refresh(panel,s,flags={}){
    const {card,buttons,title,state,hint,notes}=panel;
    const choice=Object.hasOwn(names,s?.engineChoice)?s.engineChoice:'';
    const running=!!s?.running,active=running&&['native','mihomo'].includes(s.engineActive)?s.engineActive:'';
    const valid=s?.mihomoAvailable===true,eligible=s?.engineEligible===true;
    const supported=valid&&eligible,forced=choice==='mihomo',automatic=choice==='auto';
    const unavailable=!choice||flags.parallel||flags.locked||s?.fault||s?.runtimeMissing||s?.uncertain||s?.libraryClosed;
    const busy=!!(flags.busy||s?.busy||s?.operation);
    const locked=!!(running||unavailable||busy||s?.tun?.active);
    const token=JSON.stringify([choice,running,active,valid,eligible,!!unavailable,busy,locked,s?.engineHint]);
    if(panel.token===token)return;
    panel.token=token;panel.choice=choice;
    for(const b of buttons){
      const k=b.dataset.engine,chosen=k===choice;
      b.setAttribute('aria-pressed',String(chosen));
      b.setAttribute('aria-disabled',String(locked||(k==='mihomo'&&!supported)));
      b.tabIndex=chosen?0:-1;
    }
    const issue=typeof s?.engineHint==='string'?s.engineHint.trim().slice(0,220):'';
    const reason=issue||(!valid?'未找到通过验证的 Mihomo 组件。':'当前线路或模式不支持 Mihomo。');
    const recovering=running&&active==='mihomo'&&!!issue;
    const warning=recovering||!!(forced&&!supported&&!running);

    card.dataset.warning=warning?'1':'0';
    label(title,running?(active?'当前使用'+(active==='native'?'星轨原生':' Mihomo'):'正在核对当前内核'):
      warning?'Mihomo 暂不可用':!choice?'等待内核状态':automatic?'启动时自动选择':forced?'下次启动尝试 Mihomo':'下次启动使用星轨原生');
    label(state,running?(active==='mihomo'?'规则和全局模式可直接切换。直连模式和 TUN 请使用星轨原生':'停止连接后可以更改'):unavailable?'当前无法修改':busy?'正在处理，请稍候':
      warning?'请切换内核或更换线路':automatic?'兼容时使用 Mihomo，其余使用星轨原生':forced?'启动时核对线路，不兼容时取消启动':'默认选项，适合日常使用');
    const fallback=running&&automatic&&active==='native'&&issue;
    label(hint,fallback?'本次自动选择了星轨原生。'+issue:automatic||forced||active==='mihomo'?
      '规则或全局模式 · 系统 DNS。支持最多 256 个 HTTP 或 SOCKS5 节点，地址可用域名或 IP。仅限无 TLS 的 TCP。':
      '随星轨安装，独立转发。支持规则分流和 TUN。');
    const note=recovering?issue:running||supported?'':reason;
    label(notes,note);notes.hidden=!note;
  }
  function sync(screen,s,flags){
    const group=screen.querySelector('.pe-panel'),panel=group&&views.get(group);
    if(panel)refresh(panel,s,flags);
  }
  return Object.freeze({mount,sync});
})();
