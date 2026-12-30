'use strict';
// Mirror the committed route only. A pending map edit never leaks into the widget.
class MiniMonitor {
  constructor(chart){
    this.chart=chart;this.active=false;this.hidden=false;
    this.lines=['miniDown','miniUp'].map(id=>{
      const box=document.getElementById(id);
      return {label:box.querySelector('strong'),unit:box.querySelector('small'),canvas:box.querySelector('canvas')};
    });
    window.addEventListener('resize',()=>this.refresh(true));
  }
  state(m){
    this.active=!!m.compact;this.hidden=!!m.hidden;
    document.body.classList.toggle('compact',this.active);
    document.getElementById('mini').hidden=!this.active;
    const pin=document.getElementById('miniPin');
    pin.setAttribute('aria-pressed',String(!!m.pinned));
    pin.title=m.pinned?'取消置顶':'窗口置顶';
    pin.setAttribute('aria-label',pin.title);
    this.refresh(true);
  }
  refresh(force=false){
    if(!this.active||this.hidden||document.hidden)return;
    const id=name=>document.getElementById(name);
    const copy=(dest,src)=>{
      const to=id(dest),text=id(src).textContent;
      if(to.textContent!==text){to.textContent=text;to.title=text}
    };
    copy('miniNode','nodeTitle');copy('miniTier','nodeTier');
    if(id('miniTier').hidden!==id('nodeTier').hidden)id('miniTier').hidden=id('nodeTier').hidden;
    copy('miniFrom','fromPlace');copy('miniTo','toPlace');
    const link=id('connection'),status=id('miniState'),label=status.querySelector('span'),text=link.querySelector('span').textContent;
    if(status.className!==link.className)status.className=link.className;
    if(label.textContent!==text){label.textContent=text;status.title=text}
    const lag=id('miniLatency'),d=id('delay').textContent;
    const trouble=id('delayLabel').textContent==='测速未成功';
    lag.classList.toggle('timeout',trouble);
    if(lag.dataset.delay!==d||lag.dataset.issue!==String(trouble)){
      lag.dataset.delay=d;lag.dataset.issue=String(trouble);
      if(d==='—')lag.textContent=trouble?'未测通':'暂无延迟';
      else{const num=document.createElement('strong');num.textContent=d;lag.replaceChildren(num,'ms')}
    }
    const theme=document.body.classList.contains('prism-ready')?document.body.dataset.prismTheme||'light':'';
    if(this.theme!==theme){
      this.theme=theme;force=true;
      const brand=id('mini').querySelector('.brand'),logo=theme&&window.PrismArt?.logo?.(theme==='dark');
      brand.toggleAttribute('data-prism-logo',!!logo);
      if(logo)brand.style.setProperty('--mini-logo','url("'+logo+'")');
      else brand.style.removeProperty('--mini-logo');
      for(const line of this.lines){
        const color=getComputedStyle(line.canvas).getPropertyValue('--mini-chart').trim();
        line.color=/^#[\da-f]{6}$/i.test(color)?color:null;
      }
    }
    const log=this.chart.samples,latest=log.at(-1),now=Date.now();
    const fresh=!!latest&&now>=latest.time&&now-latest.time<2200;
    // A stale trace still needs to slide off the 30 s window. Once empty, leave
    // both canvases untouched until a new sample arrives or the clock changes.
    if(!force&&latest===this.latest&&fresh===this.fresh&&now>=this.drawnAt&&
       (fresh||(!this.hasTrace&&(!latest||latest.time<=this.drawnAt))))return;
    this.latest=latest;this.fresh=fresh;this.drawnAt=now;
    // Read recent samples only, even if the main panel shows an hour of traffic.
    const samples=[];
    for(let j=log.length-1;j>=0&&log[j].time>=now-30000;j--)if(log[j].time<=now)samples.unshift(log[j]);
    this.hasTrace=samples.some(s=>s.values.some(v=>v!=null));
    this.lines.forEach(({label,unit,canvas,color:accent},i)=>{
      const rate=TrafficChart.format(fresh?latest.values[i]:null);
      if(label.textContent!==rate[0])label.textContent=rate[0];
      if(unit.textContent!==rate[1])unit.textContent=rate[1];
      const w=canvas.clientWidth,h=canvas.clientHeight,scale=Math.min(devicePixelRatio||1,2);
      if(!w||!h)return;
      const px=Math.round(w*scale),py=Math.round(h*scale);
      if(canvas.width!==px||canvas.height!==py){canvas.width=px;canvas.height=py}
      const ctx=canvas.getContext('2d'),color=accent||this.chart.colors[i];
      ctx.setTransform(scale,0,0,scale,0,0);ctx.clearRect(0,0,w,h);
      const peak=Math.max(1,...samples.map(s=>s.values[i]||0)),span=Math.max(6000,now-(samples[0]?.time??now));
      const fill=ctx.createLinearGradient(0,0,0,h);
      fill.addColorStop(0,color+'69');fill.addColorStop(1,color+'03');
      ctx.strokeStyle=color;ctx.lineWidth=1.5;ctx.lineJoin='round';ctx.lineCap='round';
      let segment=[];
      const flush=()=>{
        if(!segment.length)return;
        const first=segment[0],last=segment.at(-1);
        ctx.beginPath();
        if(segment.length===1){
          ctx.arc(...first,1.6,0,Math.PI*2);ctx.fillStyle=color;ctx.fill();
        }else{
          ctx.moveTo(...first);for(let n=1;n<segment.length;n++)ctx.lineTo(...segment[n]);
          ctx.stroke();ctx.lineTo(last[0],h);ctx.lineTo(first[0],h);ctx.closePath();ctx.fillStyle=fill;ctx.fill();
        }
        segment=[];
      };
      for(let j=0;j<samples.length;j++){
        const {time,values}=samples[j],value=values[i];
        if(value==null||(j&&time-samples[j-1].time>2400))flush();
        if(value!=null)segment.push([2+(w-4)*(1-(now-time)/span),h-2-value/peak*(h-5)]);
      }
      flush();
    });
  }
}
