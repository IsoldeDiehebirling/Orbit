'use strict';
// Health only projects the native observations. Commands go through the existing
// tools, which retain their own scope, capability checks and confirmation flows.
window.PrismHealth=({make,link,glyph,content,footerInfo,cta,inspect,go,canUse,change,probe,cancel})=>{
  const icons={network:'signal',proxy:'shield',listener:'power',dns:'globe',https:'plane',route:'branches',udp:'pulse',ipv6:'link'};
  const names={good:'已验证',unknown:'待检测',warn:'需核对',bad:'异常',info:'状态说明'};
  let selected='';
  const reset=()=>{selected=''};
  const part=(tag,kind,text)=>make(tag,'xh-'+kind,text);
  function render(h,{s,loading,error,hold,dnsJob,privateMode}){
    const pending=loading||!!error;
    const invoke=(item,key)=>{
      const a=item.action;
      if(!a||!item.label||privateMode&&['smart','lineCheck','ruleLab'].includes(a))return null;
      if(['lineCheck','independence','ruleLab'].includes(a)&&!canUse?.(a))return null;
      if(a==='readiness'&&!s.running||a==='smart'&&!s.profiles?.length)return null;
      const b=link('xh-link',item.label,()=>a==='dnsProbe'?probe():go(a));
      b.dataset.key=key;b.disabled=!!hold||loading;
      b.append(glyph('chevron',14));return b;
    };
    const reveal=(key,follow=false)=>{
      selected=selected===key?'':key;change();
      const box=content.querySelector('.xh-evidence');
      if(!box)return;
      if(follow)box.focus({preventScroll:true});
      box.scrollIntoView({block:'nearest',inline:'nearest'});
    };
    const evidence=(item,summary=false)=>{
      const panel=part('section','evidence'),head=part('div','heading'),copy=part('div','copy');
      panel.id='xhEvidence';panel.dataset.tone=item.tone;panel.tabIndex=-1;
      panel.setAttribute('aria-label',summary?'排查依据':item.title+'的排查依据');
      const title=summary?'排查依据':item.title+' · '+names[item.tone];
      copy.append(part('strong','label',title));
      if(!summary)copy.append(part('p','message',item.detail));
      head.append(copy);
      if(!summary){
        const direct=invoke(item,'healthNext');if(direct)head.append(direct);
      }
      panel.append(head);
      const related=part('div','related');
      related.setAttribute('role','group');related.setAttribute('aria-label','相关检查，点击查看详情');
      for(const id of item.guide.related){
        const entry=h.items.find(x=>x.id===id);
        if(!entry)continue;
        const chip=link('xh-chip','',()=>reveal(entry.id,true));
        chip.dataset.key='healthCompare-'+entry.id;chip.dataset.tone=entry.tone;
        chip.setAttribute('aria-label','查看'+entry.title+'，'+names[entry.tone]+'，'+entry.text);
        chip.append(part('span','chipkey',entry.title),part('span','chiptext',entry.text),glyph('chevron',13));
        related.append(chip);
      }
      if(related.childElementCount)panel.append(related);
      for(const [title,value] of [['影响范围',item.guide.impact],['建议步骤',item.guide.next]]){
        const line=part('div','line');
        line.append(part('strong','topic',title),part('p','finding',value));panel.append(line);
      }
      content.append(panel);
    };
    const top=part('section','intro'),mark=part('div','mark'),text=part('div','copy');
    top.dataset.tone=pending?'info':h.tone;mark.setAttribute('aria-hidden','true');
    mark.innerHTML='<svg viewBox="0 0 80 80" width="80" height="80" fill="none" stroke="currentColor" stroke-linecap="round" stroke-linejoin="round"><circle cx="40" cy="40" r="36" stroke-opacity=".15" stroke-width="5"/><circle class="xh-arc" cx="40" cy="40" r="36" stroke-width="4.5" stroke-dasharray="54 13 84 12 37 27" transform="rotate(-40 40 40)"/><path stroke-width="3.7" d="M16 42h11l7-18 10 32 7-20 4 6h9"/></svg>';
    const headline=part('h3','title',loading?'正在核对本机状态':error?'本机检查未完成':h.title);
    text.append(headline,part('p','message',loading?'正在读取系统代理、监听端口与网络接口。':error?'上次结果已失效，可重新检查。':h.detail));
    if(!pending&&h.stage){
      const track=part('div','stages');track.setAttribute('role','group');track.setAttribute('aria-label','网络恢复进度');
      const steps=h.leadId==='https'?[['checking','检查线路'],['switching','尝试切换'],['verifying','三站复核']]:
        [['gateway','网络出口'],['port','本机端口'],['route','线路复核']];
      for(const [key,title] of steps){
        const item=part('span','stage',title);
        if(key===h.stage)item.setAttribute('aria-current','step');
        track.append(item);
      }
      text.append(track);
    }
    const showSummary=selected==='summary'&&!pending;
    if(!pending){
      const more=link('xh-trigger',showSummary?'收起排查依据':'查看排查依据',()=>reveal('summary'));
      more.dataset.key='healthExplain';more.setAttribute('aria-expanded',String(showSummary));
      if(showSummary)more.setAttribute('aria-controls','xhEvidence');
      more.append(glyph('chevron',13));text.append(more);
    }
    top.append(mark,text);
    const jump=!pending&&invoke(h,'healthPrimary');
    if(jump)top.append(jump);
    content.append(top);
    if(showSummary)evidence(h,true);
    const meta=part('div','meta'),stats=part('div','stats');
    for(const [v,desc,kind] of [[h.confirmed,'已验证','good'],[h.issues,'需核对','warn'],[h.unknown,'待检测','unknown'],[h.items.length-h.confirmed-h.issues-h.unknown,'说明','info']]){
      if(v>0){const tag=part('span','stat',desc+' '+v);tag.dataset.tone=kind;stats.append(tag)}
    }
    meta.append(stats,make('small','xc-update'));content.append(meta);
    const group=part('div','grid');group.setAttribute('role','group');group.setAttribute('aria-label','网络检查项目');
    const focus=h.items.find(v=>v.id===selected)||null;
    for(const item of h.items){
      const b=link('xh-cell','',()=>reveal(item.id));
      b.dataset.key='health-'+item.id;b.dataset.tone=item.tone;
      b.setAttribute('aria-expanded',String(focus===item));
      if(focus===item)b.setAttribute('aria-controls','xhEvidence');
      b.setAttribute('aria-label',[item.title,names[item.tone],item.text].join('，'));
      const line=part('span','key',item.title);line.prepend(glyph(icons[item.id],17));
      const status=part('strong','value',item.text);
      b.append(line,status);b.title=item.title+' · '+item.text;group.append(b);
    }
    content.append(group);
    if(focus)evidence(focus);
    const apps=canUse?.('appTraffic')&&!privateMode&&s.running&&!s.libraryClosed;
    if(apps){
      const open=link('xh-apps','',()=>go('appQuality'));
      open.dataset.key='healthApps';open.disabled=!!hold;
      const copy=part('span','copy');copy.append(part('strong','label','应用体检'),part('small','description','查看实际路径、连接质量和失败原因，按应用复测'));
      open.append(glyph('appgraph',22),copy,glyph('chevron',16));content.append(open);
    }
    footerInfo(h.stage&&h.leadId==='https'?'自动恢复仅使用已授权的线路。':'本机检查不联网，在线检测与修复需确认。');
    if(dnsJob)cta('取消检测',cancel,true,false,'healthCancel');
    else{
      cta('网络恢复',()=>go('recovery'),false,hold,'healthRepair','repair');
      cta('重新检查',()=>inspect(),true,hold||loading,'healthRefresh','repeat');
    }
  }
  return {reset,render,select:key=>{selected=key}};
};
