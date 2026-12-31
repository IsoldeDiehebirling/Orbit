'use strict';
// A guided read-only view. No settings, source profiles or client process
// identifiers are retained. Native confirmation remains in the destination tool.
window.PrismMigration=({make,link,glyph,content,cta,footerInfo,go,sample,redraw})=>{
  const el=(tag,kind,text)=>make(tag,'xm-'+kind,text);
  const levels={good:'已核实',unknown:'待核对',warn:'需关注',bad:'异常',info:'提示'};
  const icons={profile:'stack',route:'branches',trial:'clock',independence:'signal',rollback:'repair'};
  const known={orbit:'星轨',verge:'Clash Verge',mihomo:'Mihomo',other:'其他代理',off:'未启用',missing:'端口未监听'};
  const int=n=>Number.isSafeInteger(n)&&n>=0&&n<=2147483647;
  const port=n=>int(n)&&n>0&&n<=65535;
  const stamp=f=>JSON.stringify([f.epoch,f.lease,f.running,f.port,f.owner,f.systemPort,f.previousPort,f.previousOwner,f.previousSource,f.tun]);
  function measurable(f){
    if(!f||f.managed!==false||f.autoDetect!==false||f.pac!==false||!port(f.previousPort)||f.previousPort===f.port||f.stale||f.desktopOnly||
       !['verge','mihomo','other'].includes(f.previousOwner)||!int(f.previousCount)||!Number.isSafeInteger(f.checkedAt)||f.checkedAt<=0)return false;
    switch(f.previousSource){
      case 'current':return f.lease==='external'&&f.systemPort===f.previousPort&&f.owner===f.previousOwner;
      case 'lease':return f.lease==='owned'&&f.owner==='orbit'&&f.systemPort===f.port;
      case 'vergeDefault':return f.previousPort===7897&&f.previousOwner==='verge';
      case 'observed':return true;
      default:return false;
    }
  }
  let selected='',run=null,final=null;
  const align=new ResizeObserver(entries=>{
    for(const {target:rail} of entries){
      const choice=rail.querySelector('[aria-pressed=true]');
      if(choice&&rail.isConnected&&rail.scrollWidth>rail.clientWidth)
        rail.scrollLeft+=choice.getBoundingClientRect().left-rail.getBoundingClientRect().left+(choice.offsetWidth-rail.clientWidth)/2;
    }
  });
  const end=()=>{run=null;final=null};
  const reset=()=>{align.disconnect();selected='';end()};
  const signature=()=>[selected,run?.data.length,run?.pending,final?.reason,final?.data.length];
  function stop(reason){
    if(!run)return;
    final={reason,data:run.data,key:run.key};run=null;
  }
  function observe(f,now){
    if(!run||!run.pending)return;
    const prev=run.data.at(-1);
    if(!measurable(f)||stamp(f)!==run.key||f.checkedAt<=0||now-run.start>42000||
       prev&&(f.comparedAt!==prev.at||f.checkedAt<=prev.at||f.checkedAt-prev.at>18000||
        !int(f.previousNew)||!int(f.previousKept)||f.previousNew+f.previousKept!==f.previousCount)){
      stop('检查中断或监听发生变化，本轮不作判断。');return;
    }
    if(!prev)run.start=now;
    run.data.push({at:f.checkedAt,count:f.previousCount,newly:prev?f.previousNew:null});
    run.pending=false;
    if(run.data.length===4){
      const samples=run.data,found=samples.some(x=>x.newly>0);
      stop(found?'观察期间出现新连接，可在独立运行检查中继续核对来源。':
        samples.at(-1).count?'最后一次仍有连接，未观察到新增连接。':'最后一次未见连接，短时观察不能证明已完全独立。');
    }
  }
  function tick(now,ready){
    if(!run)return;
    const timer=content.querySelector('.xm-clock');
    if(timer)timer.textContent='剩余 '+Math.max(0,Math.ceil((run.start+30000-now)/1000))+' 秒';
    if(now-run.start>42000){stop('观察超时，未取得完整对照。');redraw();return}
    if(!ready||run.pending||now<run.start+10000*run.data.length)return;
    run.pending=true;if(!sample())run.pending=false;
  }
  function begin(f){
    if(!measurable(f)||Date.now()-f.checkedAt>=60000||f.checkedAt>Date.now())return;
    final=null;run={data:[],start:performance.now(),key:stamp(f),pending:false};
    tick(run.start,true);redraw();
  }
  function control(label,method,key,icon='',kind='button'){
    const b=link('xm-'+kind,label,method,icon);
    b.dataset.key='migration-'+key;return b;
  }
  function watch(f,busy,loading){
    const wrap=el('section','watch'),head=el('div','watchhead'),summary=el('div','watchtitle');
    const available=measurable(f),watching=!!run;
    summary.append(glyph('pulse',17),el('strong','small',available?'对照端口 '+f.previousPort:'端口观察'));
    head.append(summary);
    const read=control(watching?'停止观察':final?'再观察一次':'观察 30 秒',()=>{
      if(run){stop('已停止观察，本轮不作判断。');redraw()}else begin(f);
    },'observe','','observe');
    read.disabled=!watching&&(!available||busy||loading);head.append(read);wrap.append(head);
    const strip=el('div','strip'),data=run?.data||(final&&available&&final.key===stamp(f)?final.data:[]);
    if(watching||data.length){
      for(let i=0;i<4;i++){
        const v=data[i],cell=el('div','sample');
        cell.append(el('small','offset',i?i*10+' 秒':'开始'),el('strong','total',v?v.count+' 条':'—'));
        if(v?.newly!=null)cell.append(el('small','new','新增 '+v.newly));
        strip.append(cell);
      }
      wrap.append(strip);
      if(watching){const timer=el('small','clock');timer.setAttribute('role','timer');timer.textContent='正在读取本机连接';summary.append(timer)}
    }
    const hint=final?.reason||(watching?'可打开常用应用。只对比本机 TCP 快照，离开页面停止。':
      available?'当前有 '+f.previousCount+' 条本机 TCP 连接。每 10 秒对照一次，不读取访问内容。':'还没有可核对的本机代理端口，检查结果仅覆盖本机 TCP。');
    wrap.append(el('p','hint',hint));return wrap;
  }
  function render(model,{s,f,hold,loading,error,privateMode}){
    if(f&&(f.lease!==s.lease||f.epoch!=null&&f.epoch!==s.epoch))f=null;
    if(privateMode||!measurable(f)&&final)end();
    const step=model.steps.find(x=>x.id===selected)||model.steps.find(x=>x.id===model.focus)||model.steps[0];
    const busy=!!hold||loading&&!run;
    const jump=key=>{if(!run&&!busy&&key)go(key)};
    const top=el('section','top'),copy=el('div','copy');
    const name=f&&Object.hasOwn(known,f.owner)?known[f.owner]:'待核对';
    const quick=privateMode||error||loading&&!run?null:model.shortcut;
    // Only relabel the empty-library import invitation. A warning or a recovery
    // instruction from the model always takes priority over onboarding.
    const firstImport=!privateMode&&!error&&!loading&&!quick&&model.focus==='profile'&&model.action==='verge';
    const firstStep=firstImport&&step.id==='profile';
    const guide=el('p','guide',error?'请重新检查本机状态。':privateMode?'隐私模式下不读取迁移来源。':
      quick?quick.detail:s.lease==='owned'&&s.localRetired?'本次接管结束时会关闭 Windows 手动代理，保留旧地址和例外列表。':
      firstImport?'导入不会切换网络。检查线路后，再决定是否连接。':
      s.profiles?.length?'已有星轨配置，可跳过导入。按需查看各项，再决定是否切换。':'先预览本机配置。保存、试运行和正式切换分别确认。');
    guide.id='xmGuide';
    copy.append(el('small','kicker','系统代理 · '+name),
      el('h3','heading',error?'本机检查未完成':loading&&!run?'正在核对迁移条件':firstImport?'先导入常用线路':quick?.title||model.title),guide);
    top.append(copy);
    if(quick){
      const connect=quick.action==='migrationConnect',key=connect?'connect':'retire';
      const b=control(quick.label,()=>{if(b.isConnected)jump(quick.action)},key,connect?'power':'shield','next');
      b.disabled=busy||!!run;b.setAttribute('aria-haspopup','dialog');b.setAttribute('aria-describedby',guide.id);
      top.dataset.next=key;top.append(b);
    }else{
      const picture=el('div','art');picture.setAttribute('aria-hidden','true');
      picture.append(glyph('stack',26),glyph('arrow',20),glyph('plane',27));top.append(picture);
    }
    content.append(top);
    const duo=el('div','layout'),steps=el('div','steps'),pane=el('section','detail');
    steps.setAttribute('role','group');steps.setAttribute('aria-label','迁移检查清单');
    for(const [i,item] of model.steps.entries()){
      const b=control('',()=>{selected=item.id;redraw()},item.id,'','step');
      b.dataset.tone=item.tone;b.setAttribute('aria-pressed',String(item===step));
      b.setAttribute('aria-label',[item.title,item.text,levels[item.tone]].join('，'));
      const idx=el('span','idx');if(item.tone==='good')idx.append(glyph('tick',16));else idx.textContent=String(i+1);
      const info=el('span','stepinfo');info.append(el('strong','stepname',item.title),el('small','state',item.text));
      b.append(idx,info,glyph('chevron',14));steps.append(b);
    }
    const title=el('div','detailtitle');title.append(glyph(icons[step.id],20),el('h3','name',step.title));
    pane.dataset.tone=step.tone;pane.setAttribute('aria-label',step.title);
    pane.append(title,el('p','reason',firstStep?'先预览线路和规则，再保存副本。原来的设置会保留。':step.detail));
    const actions=el('div','actions'),used=new Set();
    function add(key,text){
      if(!key||used.has(key)||!text)return;used.add(key);
      const b=control(text,()=>jump(key),'go-'+key);b.disabled=busy||!!run||key==='verge'&&privateMode;
      actions.append(b);
    }
    add(step.action,firstStep?'从 Clash Verge 导入':step.label);
    if(step.id==='profile'&&s.profiles?.length&&!s.libraryClosed&&!s.fault)add('profiles','核对策略组');
    if(step.id==='route'&&s.running)add('health','网络健康');
    if(step.id==='independence')add('independence','核对连接');
    if(step.id==='rollback')add('recovery','网络恢复');
    if(step.id==='trial'&&s.running)add('readiness','查看接管检查');
    if(actions.childElementCount)pane.append(actions);
    if(firstStep)pane.append(el('p','alternative','有订阅链接或文件？去「订阅」页添加。'));
    if(!privateMode)pane.append(watch(f,busy,loading));
    duo.append(steps,pane);content.append(duo);
    align.disconnect();align.observe(steps);
    const note=footerInfo('');note.append(make('span','xc-update'));
    if(!used.has('verge')&&!s.libraryClosed&&!s.fault&&!privateMode)cta('从 Clash Verge 导入',()=>jump('verge'),false,busy||!!run,'migrationImport','stack');
    if(!used.has('transfer'))cta('接管与诊断',()=>jump('transfer'),!quick,busy||!!run,'migrationTransfer','shield');
    else cta('独立运行检查',()=>jump('independence'),!quick,busy||!!run,'migrationInspect','signal');
  }
  return {reset,end,render,observe,tick,signature,running:()=>!!run};
};
