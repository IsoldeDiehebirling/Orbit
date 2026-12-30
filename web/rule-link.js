'use strict';
// All routing data already belongs to the profile view. The editor does not
// inspect web traffic, trigger delay tests or retain any drafts across opens.
window.OrbitRuleLink=(()=>{
  const get=id=>document.getElementById(id);
  const actions=new Map([['DIRECT','直连'],['REJECT','拒绝'],['REJECT-DROP','丢弃']]);
  function el(tag,cls,text){
    const node=document.createElement(tag);
    if(cls)node.className=cls;
    if(text!=null)node.textContent=text;
    return node;
  }
  function button(label,action,cls=''){
    const b=el('button',cls,label);b.type='button';b.onclick=action;return b;
  }
  // Match NodeList.Route(..., observed: null). Stop at an automatic group
  // instead of guessing a leaf from a stale or unobserved measurement.
  function resolve(model,target){
    if(!target)return null;
    const groups=new Map(model.groups.map(g=>[g.name,g]));
    const saved=new Map(model.choices.map(c=>[c.group,c.member]));
    const path=[target],manual=[];
    while(groups.has(path.at(-1))){
      const g=groups.get(path.at(-1));
      if(model.automatic&&g.type!=='select')
        return {path,groups:[],kind:'auto',hint:g.type==='load-balance'?'此组按连接分配出口':'由自动策略决定出口'};
      const prior=saved.get(g.name),next=g.members.includes(prior)?prior:g.members[0];
      if(!next||path.length>=32||path.includes(next))return null;
      path.push(next);manual.push(g);
    }
    const leaf=path.at(-1),base={path,groups:[],kind:'neutral'};
    if(actions.has(leaf))return {...base,hint:leaf==='DIRECT'?'直接连接，不经过代理节点':'规则会拒绝连接'};
    if(!model.nodes.some(n=>n.name===leaf))return null;
    const choice=model.nodes.find(n=>n.name===model.choice&&n.available!==false);
    if(!choice)return {...base,hint:'按策略组内的选择分流'};
    if(leaf===choice.name)return {...base,kind:'same',hint:'与固定节点一致'};
    // Prefer the innermost explicit selector, not an enclosing fallback
    // or an auto-test group which happens to run in manual mode this time.
    const candidates=manual.filter(g=>g.members.includes(choice.name)).reverse();
    candidates.sort((a,b)=>Number(b.type==='select')-Number(a.type==='select'));
    return {path,groups:candidates.map(g=>g.name),kind:'other',hint:'与固定节点不同'};
  }

  function attach(client){
    const source=get('sourceRouting'),output=get('ruleOutput'),defaultAction=get('defaultAction');
    if(!source||!output||!defaultAction)return null;
    const fallback=el('div','rl-card'),hit=el('div','rl-card');
    fallback.id='rlFallback';hit.id='rlHit';fallback.hidden=hit.hidden=true;
    source.append(fallback);output.after(hit);
    const modal=el('dialog');modal.id='rlConfirm';modal.setAttribute('aria-labelledby','rlTitle');
    (get('shell')||document.body).append(modal);
    const review=button('先核对订阅兜底',()=>{
      if(!client.callback?.ruleStamp||client.inFlight||!checkMode()||!client.active||masked())return;
      client.close();client.settings();fallback.scrollIntoView({block:'nearest'});
    },'rl-action');
    review.id='rlReview';review.hidden=true;get('clConfirm').append(review);
    let view=null,probed='',job=null,intent=null;
    const masked=()=>!!(client.private||client.state?.private);
    function modeStamp(){
      const s=client.state;
      return JSON.stringify([s.epoch,s.profileId,s.mode,s.selected,s.rulePath,s.ruleDynamic,masked()]);
    }
    function beforeMode(mode){
      const s=client.state,path=s.rulePath;
      if(mode!=='rule'||!s.running||!s.ruleLink||!path?.length)return false;
      const target=path.at(-1),end=actions.get(target);
      const hint=masked()?'部分请求可能绕过当前节点。':s.ruleDynamic?'最终节点按自动策略决定。':
        end?'兜底流量将按「'+end+'」处理。':s.route?.length>1||s.balanced?'当前选择也是策略组，组内出口可能变化。':
        target===s.selected?'兜底与当前选择一致。':'兜底出口和当前选择不同。';
      const info=masked()?'隐私模式已隐藏路径。':path.map(n=>actions.get(n)||n).join('  →  ');
      client.ask('切换到规则模式？','当前内核已采用订阅分流。未命中其他规则时的路径\n'+info+'\n\n'+hint+
        '其他流量按命中的规则转发。','切换模式','mode',{id:s.profileId,previous:s.selected,priorMode:s.mode,rulePath:path.slice(),mode});
      client.callback.ruleStamp=modeStamp();
      review.hidden=masked()||!client.active||!!s.changedProfile||!client.profile?.routeInfo?.usable;
      return true;
    }
    function checkMode(){
      if(!client.callback?.ruleStamp)return true;
      if(client.visible!==false&&!document.hidden&&!client.state.uncertain&&!client.state.busy&&
         client.callback.ruleStamp===modeStamp())return true;
      client.close();client.notify('分流路径或窗口状态已变化，请重新确认模式。');return false;
    }
    const current=()=>view&&client.dialog.open&&client.panel==='clSettings'&&client.page===view.page&&
      client.id===view.id&&client.profile?.revision===view.revision&&client.state.epoch===view.epoch&&
      !client.state.parallel&&!client.state.libraryClosed&&!client.state.fault&&!(client.active&&client.state.changedProfile);
    const visible=()=>client.visible!==false&&!document.hidden&&!masked();
    function cancel(){
      if(modal.open)modal.close();
      modal.replaceChildren();intent=null;
    }
    function clear(card){
      card.hidden=true;card.replaceChildren();card.removeAttribute('data-kind');card.key='';
    }
    function dismiss(){
      review.hidden=true;
      if(!view)return;
      cancel();view.events.abort();view=null;probed='';job=null;
      clear(fallback);clear(hit);defaultAction.hidden=false;
      for(const item of [get('routeOwner'),defaultAction])item.title=item.textContent='';
    }
    function open(){
      dismiss();
      const p=client.routeProfile;
      if(!p||!client.state.ruleLink)return;
      view={id:p.id,revision:p.revision,page:client.page,epoch:client.state.epoch,events:new AbortController()};
      const opts={signal:view.events.signal};
      window.addEventListener('blur',cancel,opts);
      document.addEventListener('visibilitychange',sync,opts);
      client.dialog.addEventListener('close',()=>{if(!client.dialog.open)dismiss()},opts);
      if(visible()&&p.routeInfo?.usable&&p.groupCount)client.loadNodes(true);
      sync();
    }
    function scope(pick,which){
      if(!current()||!visible()||client.inFlight||client.state.busy||client.state.uncertain||
         client.state.tun?.trialBusy||client.nodeRequest||!client.profile.routeInfo?.usable)return null;
      const m=client.policyModel(),target=which==='fallback'?client.profile.routeInfo.fallback:probed;
      const r=resolve(m,target);
      if(!r?.groups.includes(pick))return null;
      return {id:view.id,epoch:view.epoch,revision:view.revision,previous:m.choice,mode:m.mode,
        active:m.active,automatic:m.automatic,closeOld:!!client.state.network.closeOld,
        linkGroup:pick,linkTrace:r.path};
    }
    const valid=()=>intent&&JSON.stringify(scope(intent.fields.linkGroup,intent.which))===JSON.stringify(intent.fields);
    function submit(){
      if(!valid()){cancel();return}
      const {fields}=intent;
      cancel();
      const requestId=++client.serial;
      job={...fields,requestId};
      client.inFlight='linkPolicy';get('clAccept').disabled=true;
      client.error('');sync();
      client.send('policy',{...fields,requestId,confirmed:true});
    }
    function ask(group,which){
      const fields=scope(group,which);
      if(!fields||modal.open||job)return;
      intent={fields,which};
      const title=el('h2','','仅更改这个策略组？');title.id='rlTitle';
      const changed=el('div','rl-change'),footer=el('div','rl-foot');
      const back=button('取消',cancel),apply=button('确认更改',submit,'rl-apply');
      const existing=fields.linkTrace[fields.linkTrace.indexOf(group)+1];
      for(const [key,value] of [['策略组',group],['原选择',existing],['改为',fields.previous]])
        changed.append(el('span','',key),el('bdi','',value));
      footer.append(back,apply);
      const impact=fields.active&&fields.mode==='rule'&&client.state.applied?.useProvider?
        (fields.closeOld?'受影响的已有连接可能中断。':'已有 TCP 连接通常会继续使用原线路。'):'不会开启订阅分流或更换代理模式。';
      const udp=client.list.find(n=>n.name===fields.previous)?.udp===false?'该节点不支持 UDP。':'';
      modal.replaceChildren(title,changed,
        el('p','','所有经过该组的规则都会受影响。组内选择会立即保存，之后切换固定节点时不会自动跟随。'+impact+udp),
        el('p','rl-note','「网络与规则」中尚未保存的改动仍会保留。'),footer);
      modal.showModal();back.focus({preventScroll:true});
    }
    modal.oncancel=e=>{e.preventDefault();cancel()};
    modal.onkeydown=e=>{if(e.key==='Escape')e.stopPropagation()};
    function render(card,which,target){
      if(!target){clear(card);return}
      const model=client.policyModel(),path=resolve(model,target);
      if(!path){clear(card);return}
      const label=which==='fallback'?'订阅兜底预览':'命中路径';
      const enabled=path.groups.length>0&&!!scope(path.groups[0],which);
      const key=JSON.stringify([path,model.choice,enabled]);
      if(card.key===key)return;
      const header=el('div','rl-head'),line=el('div','rl-path');
      header.append(el('strong','',label),el('span','',path.hint));
      for(const name of path.path)line.append(el('bdi','',actions.get(name)||name));
      card.dataset.kind=path.kind;card.replaceChildren(header,line);card.hidden=false;card.key=key;
      if(path.kind!=='other')return;
      const choice=el('div','rl-choice');
      choice.append(el('span','',model.active?'当前固定节点':'启动节点'),el('bdi','',model.choice));
      card.append(choice);
      if(!path.groups.length)return;
      const row=el('div','rl-row'),select=el('select');
      select.setAttribute('aria-label',label+' · 要调整的策略组');
      for(const group of path.groups)select.append(new Option(group,group));
      select.disabled=!enabled;
      const change=button('改用此节点',()=>ask(select.value,which),'rl-action');
      change.setAttribute('aria-label',label+' · 改用此节点');change.setAttribute('aria-haspopup','dialog');
      change.setAttribute('aria-controls',modal.id);
      change.disabled=!enabled;
      row.append(el('span','','仅调整'),select,change);card.append(row);
    }
    function sync(){
      if(client.callback?.ruleStamp&&!client.inFlight&&!checkMode())return;
      if(!view)return;
      if(!client.dialog.open||client.panel!=='clSettings'){dismiss();return}
      if(intent&&!valid())cancel();
      const owner=get('routeOwner'),p=client.routeProfile;
      if(job&&visible()&&client.id===job.id&&client.state.epoch===job.epoch){
        clear(fallback);clear(hit);defaultAction.hidden=false;
        defaultAction.textContent=defaultAction.title='正在核对策略组…';return;
      }
      const readable=visible()&&current();
      if(!readable){
        cancel();clear(fallback);clear(hit);probed='';client.previewRequest=0;
        client.probedGroup='';get('ruleGroup').hidden=true;output.textContent='';
        owner.title=owner.textContent=defaultAction.title='';
        defaultAction.hidden=false;
        defaultAction.textContent=masked()?'已隐藏分流路径':'配置状态有变化，请重新打开网络与规则。';
        return;
      }
      owner.title=owner.textContent=p.name||'';
      const r=p.routeInfo;
      if(!r?.usable){clear(fallback);clear(hit)}
      else{
        render(fallback,'fallback',r.fallback);
        render(hit,'hit',get('clientRoutes').checked?probed:'');
      }
      defaultAction.hidden=!fallback.hidden;
      defaultAction.textContent=defaultAction.title=fallback.hidden&&r?.usable&&r.fallback?
        '兜底出口  ·  '+(actions.get(r.fallback)||r.fallback):'';
    }
    function probe(name){
      probed=view&&typeof name==='string'?name:'';
      if(!probed)clear(hit);
      sync();
    }
    function receive(m){
      if(!job||m.type!=='clientResult'||m.action!=='policy'||m.id!==job.id||m.requestId!==job.requestId)return false;
      const sent=job;job=null;client.inFlight='';
      // A group-only save advances the profile revision. Bind the still-open
      // network draft only to this exact response, never to a later update.
      if(m.ok&&client.state.epoch===sent.epoch&&client.id===sent.id&&m.linkRevision===client.profile?.revision&&
        client.choice===sent.previous&&client.policyModel().choices.some(c=>c.group===sent.linkGroup&&c.member===sent.previous)){
        client.routeProfile=client.profile;view.revision=m.linkRevision;
      }
      sync();client.error(m.ok?'':m.message);
      client.record(m.message);
      if(m.ok)client.notify(m.message,'ok');
      return true;
    }
    return {open,sync,probe,receive,dismiss,beforeMode,checkMode};
  }
  return {attach};
})();

