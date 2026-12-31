// Only mounted cells are inspected. prism-routes owns all filtering, selection,
// confirmation, virtualization and live announcements.
(()=>{
  'use strict';
  const root=document.getElementById('o5prism');
  const screen=root?.querySelector('.pm-screen'), sheet=root?.querySelector('.pm-switcher');
  if(!screen||!sheet)return;
  const command=sheet.querySelector('.pm-command'),pool=sheet.querySelector('#pmMatches');
  if(!command||!pool)return;

  screen.addEventListener('keydown',e=>{
    if(e.defaultPrevented||e.isComposing||e.keyCode===229||e.ctrlKey||e.altKey||e.metaKey||e.shiftKey)return;
    // Holding Enter across focus transfer from the query must not pick a route.
    if(e.key==='Enter'&&e.repeat&&e.target.closest('.pm-listed')){e.preventDefault();return}
    if(e.key==='ArrowUp'&&e.target.closest('.pm-listed[data-index="0"] .pm-lineitem')){
      const input=screen.querySelector('.pm-find-tools input');
      if(input){e.preventDefault();e.stopPropagation();input.focus({preventScroll:true})}
      return;
    }
    const scope=e.target.closest('.pm-scope');
    if(!scope||!['ArrowLeft','ArrowRight','Home','End'].includes(e.key))return;
    const items=Array.from(scope.parentElement.querySelectorAll('.pm-scope:not(:disabled)'));
    const end=items.length;
    if(!end)return;
    e.preventDefault();
    const i=e.key==='Home'?0:e.key==='End'?end-1:(items.indexOf(scope)+(e.key==='ArrowRight'?1:-1)+end)%end;
    // Navigation alone never applies a filter. Space / Enter use the existing button.
    items[i].focus({preventScroll:true});
  },true);

  // If resizing crops the keyboard selection, reveal it again. Do not snap
  // back from a different page that the user deliberately scrolled to.
  let lastHeight=0;
  new ResizeObserver(([entry])=>{
    const height=entry.contentRect.height,previous=lastHeight;
    lastHeight=height;
    if(!height||height>=previous||sheet.hidden||document.activeElement!==command)return;
    const row=pool.querySelector('[aria-selected=true]');
    if(!row)return;
    const top=row.offsetTop-pool.scrollTop,bottom=top+row.offsetHeight;
    if(top>=-1&&bottom<=previous+1&&bottom>height)pool.scrollTop+=bottom-height;
  }).observe(pool);

  const highlights=window.CSS?.highlights;
  let frame=0,box=null,dirty=false;
  const schedule=()=>{if(!frame)frame=requestAnimationFrame(paint)};
  const queue=()=>{dirty=true;schedule()};
  function paint(){
    frame=0;
    const quick=!sheet.hidden;
    const active=quick?pool.querySelector('[aria-selected=true]'):null;
    const pos=active?.getAttribute('aria-posinset'),n=active?.getAttribute('aria-setsize');
    const count=sheet.querySelector('.pm-keycount');
    if(pos&&n&&n>1){
      const next=pos+' / '+n;
      if(count.dataset.position!==next)count.dataset.position=next;
    }
    else delete count.dataset.position;
    if(!dirty||!highlights||!window.Highlight||!window.StaticRange)return;
    dirty=false;
    highlights.delete('pm-finder');
    const list=quick?pool:box;
    const field=quick?command:screen.querySelector('.pm-find-tools input');
    const value=field?.value.trim();
    if(!list||!value||(!quick&&screen.hidden))return;
    const terms=[...new Set(value.split(/\s+/).filter(t=>!/^delay[<>=]/i.test(t))
      .map(t=>t.replace(/^type=/i,'')).filter(Boolean))];
    if(!terms.length)return;
    const literal=new RegExp(terms.sort((a,b)=>b.length-a.length).map(t=>t.replace(/[.*+?^{}$()|[\]\\]/g,'\\$&')).join('|'),'giu');
    const marks=new Highlight();
    for(const el of list.querySelectorAll(quick?'.pm-favcopy .pm-ell,.pm-route-id':'.pm-colum .pm-ell,.pm-route-id,.pm-line-source,.pm-line-protocol')){
      const node=el.firstChild;
      if(node?.nodeType!==Node.TEXT_NODE)continue;
      for(const m of node.data.matchAll(literal)){
        marks.add(new StaticRange({startContainer:node,endContainer:node,startOffset:m.index,endOffset:m.index+m[0].length}));
      }
    }
    if(marks.size)highlights.set('pm-finder',marks);
  }
  // Observe recycling without rewriting cells or watching dashboard telemetry.
  const rows=new MutationObserver(queue);
  function mount(){
    const next=screen.querySelector('.pm-linesbox');
    if(next===box)return;
    rows.disconnect();box=next;
    if(box){
      rows.observe(box,{childList:true});
      // Esc and "return to filter" can update the input programmatically
      // while reusing every row, without dispatching an input event.
      const clear=screen.querySelector('.pm-find-tools .pm-xinput');
      if(clear)rows.observe(clear,{attributes:true,attributeFilter:['hidden']});
    }
    queue();
  }
  new MutationObserver(mount).observe(screen,{childList:true});
  const quickChanges=new MutationObserver(queue);
  // A keyboard move within the same set of virtual cells only updates the count.
  new MutationObserver(schedule).observe(command,{attributes:true,attributeFilter:['aria-activedescendant']});
  quickChanges.observe(sheet,{attributes:true,attributeFilter:['hidden']});
  quickChanges.observe(sheet.querySelector('.pm-keyclear'),{attributes:true,attributeFilter:['hidden']});
  quickChanges.observe(pool,{childList:true,subtree:true,attributeFilter:['aria-setsize']});
  root.addEventListener('input',e=>{if(e.target.matches('.pm-find-tools input,.pm-command'))queue()});
  root.addEventListener('click',e=>{if(e.target.closest('.pm-find-tools .pm-xinput,.pm-locate,.pm-scope,[data-act="clearRouteSearch"],[data-act="clearQuick"]'))queue()},true);
  mount();
})();
