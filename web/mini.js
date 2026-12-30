'use strict';
// Mirror the committed route only. A pending map edit never leaks into the widget.
class MiniMonitor {
  constructor(chart,read=()=>({})){
    this.read=read;
    // Keep a fixed DOM. No background timer, extra traffic stream or network probe.
    const owner=this.owner=document.createElement('small');
    owner.id='miniOwner';owner.hidden=true;
    document.getElementById('miniState').after(owner);
    this.chart=chart;this.active=false;this.hidden=false;
    this.lines=['miniDown','miniUp'].map(id=>{
      const box=document.getElementById(id);
      return {box,label:box.querySelector('strong'),unit:box.querySelector('small'),canvas:box.querySelector('canvas')};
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
    const view=this.read(),s=view.practice?null:view.state,mask=!!(view.private||view.state?.private);
    const paused=!!s&&!s.running;
    const copy=(dest,src,hidden='')=>{
      const to=id(dest),text=mask?hidden:id(src).textContent;
      if(to.textContent!==text){to.textContent=text;to.title=text}
    };
    copy('miniNode','nodeTitle','线路已隐藏');copy('miniTier','nodeTier');
    const hideTier=mask||id('nodeTier').hidden;
    if(id('miniTier').hidden!==hideTier)id('miniTier').hidden=hideTier;
    copy('miniFrom','fromPlace','隐私模式');copy('miniTo','toPlace');
    const shell=id('mini');
    if(shell.hasAttribute('data-masked')!==mask)shell.toggleAttribute('data-masked',mask);
    const link=id('connection'),status=id('miniState'),label=status.querySelector('span');
    const source=link.querySelector('span').textContent;
    const text=s?.running&&source==='连接正常'?'内核可用':source;
    if(status.className!==link.className)status.className=link.className;
    if(label.textContent!==text){label.textContent=text;status.title=text}
    const theme=document.body.classList.contains('prism-ready')?document.body.dataset.prismTheme||'light':'';
    const owner=this.owner;
    const state=(!theme||!s)?'':s.parallel?'只读':s.lease==='conflict'||s.lease==='recoverable'?'待核对':
      s.tun?.active?'TUN 已开启':s.lease==='external'?'其他代理生效':s.lease==='owned'?
      (s.trial?.active?'代理试运行':'星轨已接管'):s.lease==='off'?'代理已关闭':'代理待核对';
    if(owner.textContent!==state){
      owner.hidden=!state;owner.textContent=state;
      owner.title=state==='其他代理生效'?'Windows 正在使用其他代理，速率仅统计星轨内核':state;
    }
    const tone=['其他代理生效','代理待核对','待核对'].includes(state)?'warn':s?.lease==='owned'||s?.tun?.active?'on':'plain';
    if(owner.dataset.tone!==tone)owner.dataset.tone=tone;
    const lag=id('miniLatency'),d=paused?'—':id('delay').textContent;
    const trouble=!paused&&id('delayLabel').textContent==='测速未成功';
    lag.classList.toggle('timeout',trouble);
    if(lag.dataset.delay!==d||lag.dataset.issue!==String(trouble)){
      lag.dataset.delay=d;lag.dataset.issue=String(trouble);
      if(d==='—')lag.textContent=trouble?'未测通':'暂无延迟';
      else{const num=document.createElement('strong');num.textContent=d;lag.replaceChildren(num,'ms')}
    }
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
    const fresh=!paused&&!!latest&&now>=latest.time&&now-latest.time<2200;
    const flow=paused?'idle':fresh&&latest.values.some(v=>v!=null)?'live':'waiting';
    if(shell.dataset.flow!==flow)shell.dataset.flow=flow;
    if(this.paused!==paused){this.paused=paused;force=true}
    // A stale trace still needs to slide off the 30 s window. Once empty, leave
    // both canvases untouched until a new sample arrives or the clock changes.
    if(!force&&latest===this.latest&&fresh===this.fresh&&now>=this.drawnAt&&
       (fresh||(!this.hasTrace&&(!latest||latest.time<=this.drawnAt))))return;
    this.latest=latest;this.fresh=fresh;this.drawnAt=now;
    // Read recent samples only, even if the main panel shows an hour of traffic.
    const samples=[];
    for(let j=paused?-1:log.length-1;j>=0&&log[j].time>=now-30000;j--)if(log[j].time<=now)samples.unshift(log[j]);
    this.hasTrace=samples.some(s=>s.values.some(v=>v!=null));
    this.lines.forEach(({box,label,unit,canvas,color:accent},i)=>{
      const rate=TrafficChart.format(fresh?latest.values[i]:null);
      if(label.textContent!==rate[0])label.textContent=rate[0];
      if(unit.textContent!==rate[1])unit.textContent=rate[1];
      const peakValue=samples.reduce((n,p)=>Math.max(n,p.values[i]??-1),-1);
      const direction=i?'上传':'下载';
      const peakLabel=peakValue<0?'':TrafficChart.format(peakValue).join(' ');
      const peakText=!peakLabel?'':'近 30 秒'+direction+'峰值 '+peakLabel;
      if(box.dataset.peak!==peakLabel)box.dataset.peak=peakLabel;
      const readout=paused?'内核已停止':!fresh||latest.values[i]==null?'等待速率样本':direction+' '+rate.join(' ');
      const desc=[readout,peakText].filter(Boolean).join(' · ');
      if(box.tabIndex!==0&&theme)box.tabIndex=0;
      if(box.title!==desc){box.title=desc;box.setAttribute('aria-label',desc)}
      const w=canvas.clientWidth,h=canvas.clientHeight,scale=Math.min(devicePixelRatio||1,2);
      if(!w||!h)return;
      const px=Math.round(w*scale),py=Math.round(h*scale);
      if(canvas.width!==px||canvas.height!==py){canvas.width=px;canvas.height=py}
      const ctx=canvas.getContext('2d'),color=accent||this.chart.colors[i];
      ctx.setTransform(scale,0,0,scale,0,0);ctx.clearRect(0,0,w,h);
      const peak=Math.max(1,peakValue),span=30000;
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
      if(fresh&&latest.values[i]!=null){
        const x=2+(w-4)*(1-(now-latest.time)/span),y=h-2-latest.values[i]/peak*(h-5);
        ctx.beginPath();ctx.arc(x,y,2,0,Math.PI*2);ctx.fillStyle=color;ctx.fill();
      }
    });
  }
}
