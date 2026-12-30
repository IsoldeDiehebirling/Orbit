'use strict';
// Portable projection. Consume numeric, identity-filtered baseline pairs only.
// The caller supplies the wall clock and has sole responsibility for retention.
(function(global){
  function project(points,now,hours){
    if(!Number.isSafeInteger(now)||now<=0||![1,6,24].includes(hours))return null;
    const size=hours*300000,start=now-12*size;
    const cells=Array.from({length:12},(_,i)=>({from:start+i*size,to:start+(i+1)*size,values:[]}));
    const seen=new Set();
    let latest=0;
    for(const pair of Array.isArray(points)?points:[]){
      if(!Array.isArray(pair)||pair.length!==2)continue;
      const [at,ms]=pair;
      if(!Number.isSafeInteger(at)||at<=0||at<start||at>now||seen.has(at)||
        !Number.isInteger(ms)||ms<0||ms>600000)continue;
      seen.add(at);latest=Math.max(at,latest);
      cells[Math.min(11,Math.floor((at-start)/size))].values.push(ms);
    }
    function summary(values){
      const good=values.filter(n=>n>0).sort((a,b)=>a-b),n=good.length,count=values.length;
      return {count,ok:n,median:n?Math.round((good[Math.floor((n-1)/2)]+good[Math.floor(n/2)])/2):null,
        rate:count?Math.round(n/count*1000)/10:null,p95:n>=20?good[Math.ceil(.95*n)-1]:null};
    }
    const series=cells.map(({from,to,values})=>({from,to,...summary(values)}));
    const half=i=>summary(cells.slice(i,i+6).flatMap(c=>c.values));
    const before=half(0),after=half(6),total=summary(cells.flatMap(c=>c.values));
    const recent=latest>0&&now-latest<=900000;
    const enough=before.ok>=3&&after.ok>=3&&[0,6].every(i=>series.slice(i,i+6).filter(c=>c.ok).length>=2);
    const change=enough?after.median-before.median:null;
    const loss=before.count>=5&&after.count>=5?Math.round((after.rate-before.rate)*10)/10:null;
    let state='insufficient',headline='样本还在积累',detail='前后半段各需 3 次成功记录，并分别覆盖至少两个时段，才能比较延迟。';
    if(!total.count){
      state='empty';headline='这个时间范围内还没有记录';detail='可扩大时间范围，或等星轨记录这条线路的基准检测。';
    }else if(!recent){
      state='old';headline='仅供回看';detail='最近 15 分钟没有新记录，旧样本无法说明现在的连接质量。';
    }else if(!total.ok||!after.ok&&after.count>=3){
      state='failed';headline='近期检测未通过';detail='后半段未测通 '+after.count+' 次。先核对本机网络、代理归属和出口，再决定是否换线。';
    }else if(loss!==null&&loss<=-20){
      state='failureRate';headline='检测成功率下降';detail='前半段 '+before.rate+'%，后半段 '+after.rate+'%。各时段的检测次数可能不同，可再做三轮对比。';
    }else if(enough){
      const large=Math.abs(change)>=Math.max(20,before.median*.15);
      state=!large?'similar':change>0?'slower':'faster';
      headline=!large?'前后延迟接近':'后半段延迟'+(change>0?'升高 ':'降低 ')+Math.abs(change)+' ms';
      detail='前半段中位延迟 '+before.median+' ms，后半段 '+after.median+' ms。只统计成功检测，实际应用体验还受分流和目标服务影响。';
    }
    return {series,total,before,after,latest,change,loss,state,headline,detail};
  }
  if(typeof module!=='undefined'&&module.exports){module.exports=project;return}
  global.PrismTrend=function({body,foot,el,button,glyph,model,read,nice,lineCheck,compare,activity,showHealth}){
    const mk=(tag,c,t)=>el(tag,'qt-'+c,t);
    const btn=(c,t,f)=>button('qt-'+c,t,f);
    const time=t=>new Date(t).toLocaleTimeString('zh-CN',{hour12:false,hour:'2-digit',minute:'2-digit'});
    const dateTime=t=>(new Date(t).toDateString()===new Date(Date.now()).toDateString()?'':'昨日 ')+time(t);
    const range=c=>dateTime(c.from)+' – '+time(c.to);
    const tip=c=>!c.count?'没有记录':!c.ok?'全部未通过':c.median+' ms';
    const count=c=>c.count?c.ok+'/'+c.count+' 次通过':'';
    let hours=1,choice='',scope='',last='',next=0,selected=-1,section=null,menu=null,periods=null;
    function reset(){hours=1;choice=scope=last='';next=0;selected=-1;section=menu=periods=null}
    function update(){next=0;selected=-1;draw(model().s,scope,true)}
    function shell(rows){
      body.replaceChildren();foot.replaceChildren();
      const top=mk('div','bar'),field=mk('label','picker');
      menu=mk('select','menu');menu.setAttribute('aria-label','选择趋势线路');
      rows.forEach(r=>{
        const opt=mk('option','option',(r.active?'当前 · ':'')+r.name);opt.value=r.key;menu.append(opt);
      });
      menu.value=choice;menu.disabled=!rows.length;
      if(!rows.length)menu.append(mk('option','option','暂无可用线路'));
      menu.onchange=()=>{choice=menu.value;update()};
      field.append(glyph('plane',17),menu,glyph('chevron',14));periods=mk('div','periods');
      periods.setAttribute('role','group');periods.setAttribute('aria-label','历史时间范围');
      for(const n of [1,6,24]){
        const b=btn('range',n+' 小时',()=>{hours=n;update()});
        b.dataset.hours=n;periods.append(b);
      }
      section=mk('div','content');top.append(field,periods);body.append(top,section);
    }
    function plot(d){
      const wrap=mk('section','graph'),stats=mk('div','stats'),chart=mk('div','chart');
      const qty=d.total;
      for(const [title,v,unit] of [['中位延迟',qty.median,'ms'],['检测成功率',qty.rate,'%'],['基准检测',qty.count,'次']]){
        const x=mk('div','metric');x.append(mk('small','key',title),mk('strong','number',v??'—'),mk('span','unit',v==null?'':unit));stats.append(x);
      }
      const top=Math.max(1,...d.series.map(c=>c.median||0));
      const step=Math.pow(10,Math.floor(Math.log10(top)))/2,ceil=Math.max(10,Math.ceil(top/step)*step);
      const scale=mk('div','scale');
      for(const n of [ceil,Math.round(ceil/2),0])scale.append(mk('span','axis',n));
      const plane=mk('div','plane'),svg=document.createElementNS('http://www.w3.org/2000/svg','svg');
      svg.setAttribute('viewBox','0 0 600 130');svg.setAttribute('preserveAspectRatio','none');svg.setAttribute('aria-hidden','true');
      // Each contiguous run is an independent path. A missing/failed bucket
      // must never turn into zero latency, nor connect adjacent runs.
      let run=[],paths='';
      const flush=()=>{
        if(run.length>1){
          const line='M'+run.join(' L');
          paths+='<path fill="url(#qtWash)" d="'+line+' V130 H'+run[0].split(' ')[0]+' Z"/><path d="'+line+'" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linejoin="round" vector-effect="non-scaling-stroke"/>';
        }
        run=[];
      };
      for(const [i,c] of d.series.entries()){
        if(!c.ok){flush();continue}
        run.push((25+i*50)+' '+(130-120*c.median/ceil).toFixed(2));
      }
      flush();
      svg.innerHTML='<defs><linearGradient id="qtWash" x2="0" y2="1"><stop stop-color="currentColor" stop-opacity=".24"/><stop offset="1" stop-color="currentColor" stop-opacity="0"/></linearGradient></defs>'+paths;
      const band=mk('div','band'),legend=mk('div','legend'),inspect=mk('div','inspect');
      inspect.setAttribute('aria-live','polite');
      const current=d.series.reduce((a,c,i)=>c.count?i:a,11);
      function show(index){
        const c=d.series[index];
        for(const [i,b] of [...band.children].entries()){
          b.classList.toggle('sm-qt-chosen',i===index);b.setAttribute('aria-pressed',String(i===selected));
        }
        inspect.replaceChildren(mk('span','time',range(c)),mk('b','value',tip(c)),mk('span','times',count(c)));
      }
      for(const [i,c] of d.series.entries()){
        const b=btn('slot','',()=>{selected=selected===i?-1:i;show(selected>=0?selected:current)});
        b.dataset.slot=i;b.dataset.kind=!c.count?'empty':!c.ok?'fail':c.ok<c.count?'partial':'ok';
        b.setAttribute('aria-label',range(c)+'，'+tip(c)+'，'+count(c));
        b.style.setProperty('--qt-height',c.ok?(120*c.median/ceil/130*100)+'%':'0%');
        b.append(mk('span','dot'));b.onpointerenter=e=>{if(e.pointerType==='mouse')show(i)};
        b.onfocus=()=>show(i);b.onkeydown=e=>{
          if(!['ArrowLeft','ArrowRight','Home','End'].includes(e.key))return;
          e.preventDefault();const n=e.key==='Home'?0:e.key==='End'?11:i+(e.key==='ArrowLeft'?-1:1);
          band.children[Math.min(11,Math.max(0,n))].focus({preventScroll:true});
        };
        band.append(b);
      }
      band.onpointerleave=band.onfocusout=()=>{
        const active=document.activeElement;
        show(band.contains(active)&&active.matches(':focus-visible')?Number(active.dataset.slot):selected>=0?selected:current);
      };
      show(selected>=0?selected:current);
      const ticks=mk('div','ticks');
      for(const i of [0,3,6,9,12])ticks.append(mk('span','at',i===12?'现在':time(d.series[i].from)));
      plane.append(svg,band);chart.append(scale,plane,ticks);
      for(const [kind,name] of [['ok','中位延迟 · ms'],['partial','部分失败'],['fail','全部失败'],['empty','无记录']]){
        const l=mk('span','mark',name);l.dataset.kind=kind;legend.append(l);
      }
      wrap.append(stats,legend,chart,inspect);return wrap;
    }
    function draw(s,id,force=false){
      const v=read(),m=model(),now=Date.now(),p=s.profiles.find(p=>p.id===s.profileId);
      const issue=!s.running?'启动内核后可查看当前配置的线路记录。':
        s.private||s.testing||v.practice||v.sample?'请在主窗口查看本机记录。':
        s.changedProfile||s.uncertain||!p||p.error?'请先核对当前配置与出口。':
        !s.qualityScoped||m.loading?'正在核对线路身份。':'';
      const fingerprint=JSON.stringify([issue,m.rows.length,m.current?.key,m.busy,lineCheck.available(),s.networkRecovery?.phase,v.trendRevision]);
      const changed=scope!==id||last!==fingerprint;
      if(!changed&&!force&&now<next&&now>=next-15000)return;
      if(scope!==id){choice='';selected=-1}
      if(changed)selected=-1;
      scope=id;last=fingerprint;next=now+15000;
      const rows=issue?[]:m.rows.filter(r=>r.id===s.profileId&&r.revision===p.revision&&r.available);
      const row=rows.find(r=>r.key===choice)||rows.find(r=>r.active)||rows.find(r=>r.name===s.selected)||rows[0];
      choice=row?.key||'';
      const key=document.activeElement?.dataset?.slot;
      if(changed||!section||!section.isConnected)shell(rows);
      for(const b of periods.children)b.setAttribute('aria-pressed',String(Number(b.dataset.hours)===hours));
      const source=row?v.trendRead?.(row.name,hours):null;
      const d=project(source?.metrics?.timeline,Date.now(),hours);
      const reason=issue||(!row?'当前配置没有可供查看的线路。':!source?'等待本机核对这条线路的身份。':'');
      const info=mk('section','insight'),headline=mk('div','headline');
      headline.append(glyph('pulse',17),mk('strong','title',reason?'暂时无法展示趋势':d.headline));
      info.dataset.state=d.state;info.append(headline,mk('p','detail',reason||d.detail));
      section.replaceChildren();
      if(d.total.count)section.append(plot(d));
      else{
        const empty=mk('div','empty');empty.append(glyph('pulse',34),mk('strong','blank',reason?'暂无可核对的数据':'暂无基准检测'),mk('span','detail','不使用缺失记录推算延迟。'));section.append(empty);
      }
      const hints=[];
      if(source?.metrics?.sessionOnly)hints.push('仅本次运行 · 最多 12 条');
      if(source?.limited)hints.push('受历史容量限制，部分记录可能缺失');
      if(source?.retention===0)hints.push('未开启历史保存');
      if(d.latest)hints.push('最近检测 '+dateTime(d.latest));
      if(d.total.p95)hints.push('P95 '+d.total.p95+' ms');
      if(hints.length)info.append(mk('p','extra',hints.join(' · ')));
      section.append(info);
      if(!foot.firstChild)foot.append(btn('activity','网络活动',activity),btn('health','网络健康',showHealth),button('primary','三轮对比',compare));
      foot.lastChild.disabled=!lineCheck.available()||m.busy;
      if(key!=null)section.querySelector('[data-slot="'+key+'"]')?.focus({preventScroll:true});
    }
    return {draw,reset};
  };
})(globalThis);
