'use strict';
// The comparison dialog only reads existing observations. It can return a name
// to the node chooser but has no access to the WebView2 host or selection API.
class OrbitComparison{
  constructor(history,{full,choose,onClose,measurements}){
    this.id=id=>document.getElementById(id);
    this.history=history;this.full=full;this.choose=choose;this.measurements=measurements;
    this.left='';this.right='';this.hours=24;this.snapshot=null;
    this.pool=new Map();this.busy=false;
    this.index=-1;this.data=[];this.events=[];this.selectionTime=null;this.locked=false;
    const $=this.id;
    this.dialog=$('profileDialog');
    this.canvas=$('profileChart');
    this.selects=[$('profileA'),$('profileB')];
    this.cards=Array.from(this.dialog.querySelectorAll('.cp-route'));
    this.ranges=Array.from($('profileRanges').children);
    this.base=document.createElement('canvas');
    this.selects.forEach((el,i)=>el.onchange=()=>{
      const before=[this.left,this.right];
      if(i===0){if(el.value===this.right)this.right=this.left;this.left=el.value}
      else{if(el.value===this.left)this.left=this.right;this.right=el.value}
      this.refresh(true);
      this.feedback([this.left,this.right].map((name,j)=>name!==before[j]));
    });
    this.ranges.forEach(b=>b.onclick=()=>{
      if(this.hours===Number(b.dataset.hours))return;
      const previous=this.ranges.find(el=>Number(el.dataset.hours)===this.hours);
      this.hours=Number(b.dataset.hours);this.refresh(!this.locked);
      this.feedback([true,true],previous,b);
    });
    for(const card of this.cards){
      for(const [key,label,hint] of [
        ['success','成功率','成功次数占所有测速记录的比例，未测通也计入分母'],
        ['jitter','波动','成功延迟的总体标准差，至少需要两个成功样本'],
        ['median','中位数','成功延迟按大小排列后的中间值'],
        ['p95','P95','至少 95% 的成功测速延迟不超过这个值，样本少时请谨慎解读']
      ]){
        const box=document.createElement('div'),tag=document.createElement('span'),value=document.createElement('b');
        tag.textContent=label;box.title=hint;value.dataset.stat=key;box.append(tag,value);
        card.querySelector('.cp-metrics').append(box);
      }
    }
    $('closeProfile').onclick=()=>this.close();
    this.dialog.oncancel=e=>{e.preventDefault();if(this.locked)this.restore();else this.close()};
    this.dialog.addEventListener('close',()=>{
      if(!this.isOpen){this.release();this.pool.clear();this.snapshot=null;onClose()}
    });
    this.dialog.onclick=e=>{
      if(e.target!==this.dialog)return;
      const r=this.dialog.getBoundingClientRect();
      if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)this.close();
    };
    $('chooseProfile').onclick=()=>{
      const pick=this.pickable();
      if(pick){this.close();this.choose(pick)}
    };
    this.hint=document.createElement('span');this.hint.id='profileProbeHint';this.hint.hidden=true;
    this.hint.textContent='点击锁定 · ← → 逐条查看';
    this.resume=document.createElement('button');this.resume.id='profileResume';this.resume.hidden=true;
    this.resume.innerHTML='<svg aria-hidden="true"><use href="#ic-pin"/></svg>已锁定 · 还原';
    this.resume.title='取消锁定，回到最新记录  Esc';
    this.resume.onclick=()=>this.restore();
    this.dialog.querySelector('.cp-chart-title').append(this.hint,this.resume);
    // Announce keyboard inspection through the focused slider. Replaying every
    // hover and resize through the live region would queue duplicate readings.
    this.dialog.querySelector('.cp-read').setAttribute('aria-live','off');
    this.canvas.setAttribute('aria-label','测速记录，方向键逐条查看，Home 和 End 查看首尾，回车锁定，Esc 还原');
    this.canvas.onpointermove=e=>{
      if(this.locked||e.pointerType==='touch'||e.buttons||!e.isPrimary)return;
      const i=this.hit(e);
      if(i<0)this.restore();
      else if(i!==this.index||this.selectionTime==null)this.inspect(i);
    };
    this.canvas.onfocus=()=>{this.hint.textContent='← → 逐条查看 · 回车锁定'};
    this.canvas.onblur=()=>{
      this.hint.textContent='点击锁定 · ← → 逐条查看';
      if(!this.locked)this.restore();
    };
    this.canvas.onpointerleave=this.canvas.onpointercancel=()=>{
      if(!this.locked)this.restore();
    };
    this.canvas.onclick=e=>{
      const i=e.detail===0?this.index:this.hit(e);
      if(i>=0)this.pin(i);
    };
    this.canvas.onkeydown=e=>{
      if(!this.view||this.hidden||e.isComposing||e.ctrlKey||e.altKey||e.metaKey)return;
      if(e.key==='Enter'||e.key===' '){
        e.preventDefault();e.stopPropagation();if(!e.repeat)this.pin(this.index);return;
      }
      const n={ArrowLeft:this.index-1,ArrowRight:this.index+1,ArrowDown:this.index-1,ArrowUp:this.index+1,
        Home:0,End:this.events.length-1}[e.key];
      if(Number.isInteger(n)){e.preventDefault();e.stopPropagation();this.inspect(n)}
    };
    this.observer=new ResizeObserver(()=>{if(this.isOpen)this.draw()});
    this.observer.observe($('profileChartArea'));
  }
  get isOpen(){return this.dialog.open}
  close(){if(this.dialog.open){this.dialog.close();this.release()}}
  setHidden(hidden,release){
    const wasHidden=this.hidden;
    this.hidden=hidden;
    if(release)this.release();
    else if(hidden&&!wasHidden&&this.isOpen)this.clearProbe(true);
    else if(!hidden&&wasHidden&&this.isOpen)this.refresh(true);
  }
  clearProbe(stop=false){
    this.selectionTime=null;this.locked=false;this.index=-1;this.view=null;
    this.resume.hidden=this.hint.hidden=true;
    this.canvas.tabIndex=-1;this.canvas.removeAttribute('data-locked');
    for(const attr of ['role','aria-valuemin','aria-valuemax','aria-valuenow','aria-valuetext'])this.canvas.removeAttribute(attr);
    for(const id of ['profileTime','profileReadA','profileReadB','profileSpan']){
      const el=this.id(id);el.textContent='';el.removeAttribute('title');el.removeAttribute('data-exact');
    }
    if(stop)for(const a of this.dialog.getAnimations({subtree:true}))a.cancel();
  }
  release(){
    if(this.canvas.width===1&&!this.data.length)return;
    this.clearProbe(true);this.data=[];this.events=[];
    for(const c of [this.canvas,this.base])if(c.width!==1)c.width=c.height=1;
  }
  feedback(changed,from,to){
    if(this.hidden||!this.isOpen||typeof OrbitMotion==='undefined'||OrbitMotion.reduced)return;
    if(from)OrbitMotion.indicator(from,to);
    const move=from?Math.sign(Number(to.dataset.hours)-Number(from.dataset.hours))*6:0;
    this.cards.forEach((card,i)=>{
      if(changed[i])OrbitMotion.change(card.querySelector('.cp-big'),move);
    });
    if(this.view)OrbitMotion.play(this.canvas,[{opacity:.52},{opacity:1}],175);
  }
  pin(index){
    if(!this.view||this.hidden||!this.isOpen)return;
    if(this.locked&&index===this.index){this.restore();return}
    this.locked=true;this.inspect(index);this.canvas.focus({preventScroll:true});
    if(typeof OrbitMotion!=='undefined')OrbitMotion.play(this.resume,
      [{opacity:.55,scale:'.96'},{opacity:1,scale:'1'}],160);
  }
  restore(){
    if(!this.view||this.selectionTime==null||this.hidden||!this.isOpen)return;
    if(document.activeElement===this.resume)this.canvas.focus({preventScroll:true});
    this.locked=false;this.inspect(this.events.length-1,false);
  }
  // Milliseconds apart can mean a fraction of a pixel. Prefer the actual
  // marker under the pointer, falling back to time alone between markers.
  hit(e){
    if(!this.view||this.hidden||!this.isOpen)return -1;
    const box=this.canvas.getBoundingClientRect();
    if(!box.width||!box.height)return -1;
    const {w,h,bars,from,to,start,end,x,y,bottom}=this.view;
    const px=(e.clientX-box.left)*w/box.width,py=(e.clientY-box.top)*h/box.height;
    if(bars){
      const row=Number(py>=h/2);
      return this.events.findIndex(p=>p.values[row]!=null);
    }
    const when=from+(px-start)/(end-start)*(to-from);
    const nearest=this.nearest(this.events,when);
    let best=nearest,distance=(e.pointerType==='touch'?16:9)**2;
    for(const direction of [-1,1]){
      for(let i=direction<0?nearest:nearest+1;i>=0&&i<this.events.length;i+=direction){
        const sample=this.events[i],dx=(x(sample.at)-px)**2;
        if(dx>distance)break;
        for(let row=0;row<2;row++){
          const v=sample.values[row];
          if(v==null)continue;
          const d=dx+((v===0?bottom-2-row*6:y(v))-py)**2;
          if(d<distance){best=i;distance=d}
        }
      }
    }
    return best;
  }
  names(){return this.history.nodeNames(this.hours)}
  // Match the historical name after the history module's Unicode normalization.
  key(raw){return (raw||'').normalize('NFKC').replace(/ +/g,' ').trim()}
  active(){
    const s=this.snapshot;
    return s&&!s.Error&&s.Mode==='global'&&this.pool.get(s.Node)?.Selected?s.Node:'';
  }
  update(snapshot,busy){
    this.snapshot=snapshot;this.busy=!!busy;
    this.pool.clear();
    for(const g of snapshot.Regions)if(!g.Error)for(const n of g.Nodes){
      if(!this.pool.has(n.Name)||n.CanSelect)this.pool.set(n.Name,n);
    }
    if(this.isOpen)this.refresh(false);
  }
  options(){
    const items=[...this.pool.keys()],seen=new Set(items.map(n=>this.key(n)));
    const older=this.names();
    for(const raw of [this.left,this.right,...older]){
      if(!raw||seen.has(this.key(raw)))continue;
      seen.add(this.key(raw));items.push(raw);
    }
    const sig=JSON.stringify([items,this.active(),[...this.pool.keys()]]);
    if(sig===this.optionSignature)return;
    this.optionSignature=sig;
    for(const el of this.selects){
      const frag=document.createDocumentFragment();
      for(const name of items){
        const suffix=name===this.active()?' · 当前':this.pool.has(name)?'':' · 仅历史';
        frag.append(new Option(this.full(name)+suffix,name));
      }
      el.replaceChildren(frag);
    }
  }
  open(name='',hours=24){
    this.hours=[24,168,720].includes(hours)?hours:24;
    const keys=[...this.pool.keys()];
    const raw=keys.find(n=>n===name)||keys.find(n=>this.key(n)===this.key(name))||name;
    const active=this.active();
    this.left=active||raw||keys[0]||this.names()[0]||'';
    const rows=[...this.pool.values()].filter(n=>n.Name!==this.left);
    const others=this.measurements?this.measurements(rows,this.hours):rows.map(n=>({...n,metrics:this.history.stats(n.Name,this.hours)}));
    const suggestion=OrbitQuality.recommend(others,'quality');
    this.right=raw&&raw!==this.left?raw:suggestion?.node.Name||others[0]?.Name||
      this.names().find(n=>this.key(n)!==this.key(this.left))||'';
    this.dialog.showModal();this.dialog.scrollTop=0;this.refresh(true);
    this.id('closeProfile').focus({preventScroll:true});
  }
  pickable(){
    const s=this.snapshot;
    if(!s||s.Error||s.Mode!=='global'||!s.GlobalSelection||this.busy)return '';
    const valid=n=>n?.CanSelect&&!n.Selected&&n.Name!==s.Node;
    if(valid(this.pool.get(this.right)))return this.right;
    if(this.right===this.active()&&valid(this.pool.get(this.left)))return this.left;
    return '';
  }
  refresh(reset){
    if(this.hidden||!this.isOpen)return;
    const $=this.id;
    this.options();
    const picks=[this.left,this.right];
    this.ranges.forEach(b=>b.setAttribute('aria-pressed',String(Number(b.dataset.hours)===this.hours)));
    const previous=this.data;
    this.data=picks.map(name=>this.history.nodeProfile(name,this.hours));
    this.cards.forEach((box,i)=>{
      const select=this.selects[i],name=picks[i],item=this.data[i],node=this.pool.get(name);
      const fill=(q,t)=>{const el=box.querySelector(q);if(el.textContent!==t)el.textContent=t};
      if(!name){
        if(!Array.from(select.options).some(o=>!o.value))select.add(new Option('暂无其他线路',''));
      }
      select.value=name;select.disabled=select.options.length<2||!name;
      select.title=this.full(name)||'暂无节点';
      const state=node?node.Delay>0?node.Delay+' ms':node.Delay===0?'未测通':'待测':'';
      fill('.cp-pick span',state);
      box.querySelector('.cp-pick span').title=node?'星轨最近一次测速，可能在所选时段之外':'当前分组中无此节点';
      fill('.cp-big strong',this.round(item.mean));
      fill('.cp-big span',item.mean==null?'':'ms');
      fill('.cp-big b',item.samples?item.samples+' 次 · '+item.timeout+' 次未测通':'暂无样本');
      for(const b of box.querySelectorAll('[data-stat]')){
        const k=b.dataset.stat,v=item[k];
        const val=this.round(v)+(v==null?'':k==='success'?'%':' ms');
        if(b.textContent!==val)b.textContent=val;
      }
      box.querySelector('.cp-big').title=item.ok?'成功范围 '+item.min+'–'+item.max+' ms，共 '+item.ok+' 次':'暂无成功测速';
    });
    const pick=this.pickable(),go=$('chooseProfile');
    go.disabled=!pick;
    go.firstChild.nodeValue=pick?'选中线路 '+(pick===this.right?'B':'A'):'仅查看';
    go.title=pick?'在节点页预选 '+this.full(pick)+'，仍须手动确认切换':'当前没有可预选的其他全局节点';
    const [a,b]=this.data;
    const diff=Math.abs(a.mean-b.mean),timeout=a.timeout+b.timeout;
    let note='暂无记录，可在代理页单测「评分基准」';
    if(a.samples||b.samples){
      if(!a.ok||!b.ok)note='有一侧缺少成功样本，暂时无法比较延迟';
      else if(a.ok<3||b.ok<3)note='成功样本不足 3 次，稳定性仍需观察';
      else if(diff<.05)note='两条线路的平均延迟相同';
      else note='线路 '+(a.mean<b.mean?'A':'B')+' 的平均延迟低 '+this.round(diff)+' ms';
    }
    $('profileConclusion').textContent=note;
    const policy=this.history.retention;
    const span=!this.history.persistent||!policy?'本次运行':policy*24<this.hours?'仅保留 '+policy+' 天':'本机记录';
    $('profileCoverage').textContent=span+' · 按名称回顾，可能包含旧配置或其他目标 · '+(timeout?'失败只计入成功率':'缺测不补零')+' · 需手动确认切换';
    // No second serialized copy of a 30-day chart. Only merge the ordered
    // samples when their times or delays change, never on an unchanged poll.
    if(!reset&&this.data.every(({points},i)=>{
      const old=previous[i]?.points;
      return old?.length===points.length&&points.every((p,k)=>p.at===old[k].at&&p.delay===old[k].delay);
    }))return;
    const next=[];
    let i=0,j=0;
    while(i<a.points.length||j<b.points.length){
      const left=a.points[i],right=b.points[j];
      const at=Math.min(left?.at??Infinity,right?.at??Infinity);
      next.push({at,values:[left?.at===at?a.points[i++].delay:null,right?.at===at?b.points[j++].delay:null]});
    }
    this.events=next;
    if(reset){this.selectionTime=null;this.locked=false}
    this.index=this.selectionTime==null?next.length-1:next.findIndex(e=>e.at===this.selectionTime);
    if(this.index<0){this.index=next.length-1;this.selectionTime=null;this.locked=false}
    this.draw();
  }
  round(v){return Number.isFinite(v)?String(Number(v.toFixed(1))):'—'}
  stamp(ms,long=false,sec=false){
    const x=new Date(ms),pad=n=>String(n).padStart(2,'0');
    return (long?pad(x.getMonth()+1)+'/'+pad(x.getDate())+' ':'')+pad(x.getHours())+':'+pad(x.getMinutes())+(sec?':'+pad(x.getSeconds()):'');
  }
  precise(ms){
    return this.stamp(ms,false,true)+'.'+String(new Date(ms).getMilliseconds()).padStart(3,'0');
  }
  nearest(points,at){
    let lo=0,hi=points.length;
    while(lo<hi){
      const mid=(lo+hi)>>1;
      if(points[mid].at<at)lo=mid+1;else hi=mid;
    }
    if(lo>0&&(lo===points.length||at-points[lo-1].at<=points[lo].at-at))lo--;
    return lo;
  }
  // Compare nearby observations only in the readout. Their real timestamps
  // remain separate in the chart, in history and in all calculations.
  nearby(i,at){
    const points=this.data[i].points,p=points[this.nearest(points,at)];
    return p&&Math.abs(p.at-at)<=30000?p:null;
  }
  singleBars(ctx,w,h,peak){
    const {colors,muted,red}=this.view;
    const left=151,right=w-94,width=right-left;
    const len=v=>v/peak*width,barHeight=Math.min(16,Math.max(10,h*.1));
    ctx.font='600 13px "Segoe UI","Microsoft YaHei UI",sans-serif';ctx.textBaseline='middle';
    this.data.forEach((row,i)=>{
      const color=colors[i],p=row.points[0],cy=h*(.25+i*.5),y=cy-barHeight/2;
      ctx.fillStyle=color;ctx.textAlign='left';ctx.fillText(i?'B':'A',6,cy);
      ctx.fillStyle=muted;ctx.fillText(p?this.precise(p.at):'暂无记录',32,cy);
      ctx.fillStyle=muted+'23';ctx.beginPath();ctx.roundRect(left,y,width,barHeight,barHeight/2);ctx.fill();
      ctx.textAlign='right';
      if(p?.delay){
        const grad=ctx.createLinearGradient(left,0,left+len(p.delay),0);
        grad.addColorStop(0,color+'80');grad.addColorStop(1,color);
        ctx.fillStyle=grad;ctx.beginPath();ctx.roundRect(left,y,Math.max(1,len(p.delay)),barHeight,barHeight/2);ctx.fill();
        ctx.fillStyle=color;ctx.fillText(p.delay+' ms',w-6,cy);
      }else{
        ctx.fillStyle=p?red:muted;ctx.fillText(p?'未测通':'—',w-6,cy);
      }
    });
  }
  draw(){
    const $=this.id,area=$('profileChartArea'),w=area.clientWidth,h=area.clientHeight;
    if(this.hidden||w<100||h<40||!this.isOpen)return;
    const scale=Math.min(2.5,window.devicePixelRatio||1);
    for(const canvas of [this.canvas,this.base]){
      canvas.width=Math.round(w*scale);canvas.height=Math.round(h*scale);
    }
    const ctx=this.base.getContext('2d'),events=this.events;
    ctx.setTransform(scale,0,0,scale,0,0);
    // The 5.0 sheet owns its palette. The chart appends alpha to six-digit hex values.
    const palette=document.body.matches('.prism-ready[data-prism-theme]')?area:document.documentElement;
    const style=getComputedStyle(palette),color=k=>style.getPropertyValue(k).trim();
    const colors=[color('--cyan'),color('--purple')],muted=color('--muted'),red=color('--red');
    $('profileEmpty').hidden=!!events.length;$('profileLegend').hidden=!events.some(e=>e.values.includes(0));
    this.canvas.tabIndex=events.length?0:-1;
    if(!events.length){
      this.clearProbe();
      return;
    }
    this.canvas.setAttribute('role','slider');this.canvas.setAttribute('aria-valuemin','1');
    this.canvas.setAttribute('aria-valuemax',events.length);
    const first=events[0].at,last=events.at(-1).at,areaSpan=Math.max(10000,last-first);
    const to=Math.max(last,Math.min(Date.now(),last+(areaSpan-(last-first))*.42)),from=to-areaSpan;
    const seconds=areaSpan<300000;
    const day=areaSpan>14*3600000||this.stamp(first,true).slice(0,5)!==this.stamp(last,true).slice(0,5);
    const begin=this.stamp(first,true,seconds),finish=this.stamp(last,true,seconds);
    $('profileSpan').textContent=begin===finish?begin:begin+' – '+finish;
    const peak=Math.max(1,...this.data.map(r=>r.max||0)),slices=h>=165?4:3;
    if(this.data.every(row=>row.samples<=1)){
      this.view={bars:true,w,h,scale,colors,red,muted};
      this.singleBars(ctx,w,h,peak);
      this.inspect(this.index,this.selectionTime!=null);
      return;
    }
    const raw=peak*1.08/slices,power=10**Math.floor(Math.log10(raw));
    const step=power*[1,1.25,1.5,2,2.5,3,4,5,6,8,10].find(n=>n*power>=raw);
    const high=step*slices;
    ctx.font='11.5px "Segoe UI","Microsoft YaHei UI",sans-serif';ctx.textBaseline='middle';
    const start=ctx.measureText(this.round(high)+' ms').width+14,end=w-10,top=10,bottom=h-24;
    const x=t=>start+(t-from)/(to-from)*(end-start),y=v=>bottom-v/high*(bottom-top);
    this.view={w,h,scale,start,end,from,to,top,bottom,x,y,colors,red,muted};
    ctx.textAlign='right';ctx.fillStyle=muted;
    for(let i=0;i<=slices;i++){
      const py=y(i*step);
      ctx.strokeStyle=muted+'4d';ctx.setLineDash(i?[2,4]:[]);ctx.beginPath();ctx.moveTo(start,py);ctx.lineTo(end,py);ctx.stroke();
      ctx.fillText(this.round(step*i)+(i===slices?' ms':''),start-10,py);
    }
    ctx.setLineDash([]);
    const label=ctx.measureText(this.stamp(from,day,seconds)).width+10;
    const count=Math.max(1,Math.min(day?4:6,Math.floor((end-start)/(label*1.4))));
    for(let i=0;i<=count;i++){
      const t=from+areaSpan*i/count;
      ctx.textAlign=i===0?'left':i===count?'right':'center';
      ctx.fillText(this.stamp(t,day,seconds),x(t),h-7);
    }
    this.data.forEach((row,i)=>{
      const color=colors[i];
      ctx.strokeStyle=color;ctx.lineWidth=1.8;ctx.lineJoin='round';ctx.lineCap='round';
      ctx.beginPath();let last=null;
      for(const p of row.points){
        if(!p.delay){last=null;continue}
        const px=x(p.at),py=y(p.delay);
        if(last&&p.at-last.at<=15*60000)ctx.lineTo(px,py);else ctx.moveTo(px,py);
        last=p;
      }
      ctx.stroke();
      ctx.globalAlpha=row.points.length>600?.65:.95;
      for(const p of row.points){
        const px=x(p.at),py=y(p.delay);
        ctx.beginPath();
        if(p.delay>0){
          ctx.fillStyle=color;ctx.arc(px,py,row.points.length<60?3.1:1.5,0,Math.PI*2);
        }else{
          ctx.fillStyle=red;ctx.rect(px-2,bottom-4-i*6,4,4);
        }
        ctx.fill();
      }
      ctx.globalAlpha=1;
    });
    this.inspect(this.index,this.selectionTime!=null);
  }
  inspect(index,keep=true){
    if(!this.view||!this.events.length)return;
    const {w,h,scale,top,bottom,x,y,colors,red,muted}=this.view;
    this.index=Math.min(this.events.length-1,Math.max(0,index));
    const event=this.events[this.index];
    this.selectionTime=keep?event.at:null;
    if(!this.locked&&!this.resume.hidden)for(const a of this.resume.getAnimations())a.cancel();
    this.resume.hidden=!this.locked;this.hint.hidden=this.locked;
    this.canvas.toggleAttribute('data-locked',this.locked);
    this.canvas.setAttribute('aria-valuenow',this.index+1);
    const ctx=this.canvas.getContext('2d');
    ctx.resetTransform();ctx.clearRect(0,0,this.canvas.width,this.canvas.height);ctx.drawImage(this.base,0,0);
    ctx.setTransform(scale,0,0,scale,0,0);
    if(!this.view.bars){
      const px=x(event.at);
      const color=colors[event.values[0]==null?1:0];
      if(keep){ctx.fillStyle=color+'13';ctx.fillRect(px-7,top,14,bottom-top)}
      ctx.setLineDash(this.locked?[]:[3,3]);ctx.strokeStyle=keep?color+'c0':muted+'9a';
      ctx.beginPath();ctx.moveTo(px,top);ctx.lineTo(px,bottom);ctx.stroke();ctx.setLineDash([]);
    }else if(keep){
      event.values.forEach((v,i)=>{
        if(v==null)return;
        ctx.fillStyle=colors[i]+'19';ctx.beginPath();ctx.roundRect(0,i*h/2,w,h/2,8);ctx.fill();
      });
    }
    const time=this.stamp(event.at,true).slice(0,5)+' '+this.precise(event.at);
    this.id('profileTime').textContent=time;
    // A nearby observation can share both screen coordinates with the exact
    // one. Paint the selected marker last so its ring remains visible.
    for(const i of event.values[1]==null?[1,0]:[0,1]){
      const value=event.values[i];
      const p=value==null?this.nearby(i,event.at):{at:event.at,delay:value};
      const v=p?.delay,output=this.id(i?'profileReadB':'profileReadA');
      const active=keep&&value!=null;
      output.toggleAttribute('data-exact',active);
      const label=v==null?'未采样':v===0?'未测通':v+' ms';
      output.textContent=(i?'B  ':'A  ')+label+(p&&!this.view.bars?'  ·  '+this.precise(p.at):'');
      output.title=p?this.stamp(p.at,true).slice(0,5)+' '+this.precise(p.at):'前后 30 秒内无记录';
      if(!p||this.view.bars)continue;
      const px=x(p.at),py=v===0?bottom-2-i*6:y(v),color=v===0?red:colors[i];
      const dot=(radius,fill)=>{ctx.fillStyle=fill;ctx.beginPath();ctx.arc(px,py,radius,0,Math.PI*2);ctx.fill()};
      if(active)dot(9,color+'37');
      dot(active?5.8:4.7,color);dot(active?3.7:2.2,'#fff');
      if(active)dot(2.2,color);
    }
    this.canvas.setAttribute('aria-valuetext',(this.locked?'已锁定，':'')+time+'，'+
      this.id('profileReadA').textContent+'，'+this.id('profileReadB').textContent);
  }
}
