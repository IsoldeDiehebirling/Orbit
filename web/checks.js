'use strict';
class OrbitChecks {
  constructor({post,notify,record,full,show,prefs,save}){
    Object.assign(this,{post,notify,record,full,show,prefs,save});
    const $=this.id=id=>document.getElementById(id);
    this.generation=-1;this.pending='';this.armed=null;this.tally=0;
    this.waiting=false;this.sentWarning=false;this.cooldown=new Map();
    this.sites=new Map([
      ['chatgpt',['ChatGPT','chatgpt.com']],['openai',['OpenAI API','api.openai.com']],
      ['github',['GitHub','github.com']],['google',['Google','www.google.com']],
      ['youtube',['YouTube','www.youtube.com']],['gemini',['Gemini','gemini.google.com']]
    ]);
    this.buttons=new Map();this.resultLabels=new Map();
    for(const [key,[name,domain]] of this.sites){
      const row=document.createElement('div'),main=document.createElement('div'),button=document.createElement('button');
      const title=document.createElement('strong'),detail=document.createElement('small'),result=document.createElement('span');
      title.textContent=name;detail.textContent=domain;
      row.className='site-check';main.append(title,detail);
      button.className='secondary';button.textContent='检测';button.dataset.site=key;
      button.setAttribute('aria-label','检测 '+name);button.onclick=()=>this.sendService(key);
      result.className='site-answer';result.textContent='未检测';result.setAttribute('aria-live','polite');
      row.append(main,result,button);$('serviceChecks').append(row);
      this.buttons.set(key,button);this.resultLabels.set(key,result);
    }
    this.buttons.set('custom',$('customCheck'));this.resultLabels.set('custom',$('customResult'));
    this.explanation=$('customResult').textContent;
    $('customDomain').oninput=()=>{
      $('customResult').textContent=this.explanation;$('customResult').title='';$('customResult').className='muted';this.services();
    };
    $('customCheck').onclick=()=>this.custom();
    $('customDomain').addEventListener('keydown',e=>{if(e.key==='Enter'&&!e.isComposing){e.preventDefault();$('customCheck').click()}});
    $('denyAction').onclick=()=>this.cancel();
    $('acceptAction').onclick=()=>{
      const fn=this.confirmed;this.cancel();if(fn)fn();
    };
    $('confirmAction').addEventListener('cancel',e=>{e.preventDefault();this.cancel()});
    $('enableFailover').onclick=()=>this.arm();
    $('backupTarget').onchange=()=>this.backup();
    for(const id of ['serviceOpen','checkServices','settingsServices'])$(id).onclick=()=>show('services');
    for(const id of ['settingsAlerts','nodesFailover','failBadge'])$(id).onclick=()=>show('alerts');
  }
  cancel(){
    this.confirmed=null;
    if(this.id('confirmAction').open)this.id('confirmAction').close();
  }
  question(title,body,button,fn){
    const $=this.id,gen=this.generation;
    $('confirmTitle').textContent=title;$('confirmBody').textContent=body;
    $('acceptAction').textContent=button;
    this.confirmed=()=>{
      if(gen===this.generation)fn();
      else this.notify('当前线路已变化，请重新确认');
    };
    $('confirmAction').showModal();$('denyAction').focus({preventScroll:true});
  }
  custom(){
    const $=this.id,domain=$('customDomain').value.trim().toLowerCase();
    if(domain.length>253||!/^(?=.{4,253}$)(?:(?!xn--)[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$/.test(domain)||
      /(?:^|\.)(alt|arpa|bit|corp|dhcp|example|gateway|home|homegroup|internal|intranet|invalid|lan|local|localdomain|localnet|localhost|onion|private|router|svc|test|vpn|workgroup|local\.gd|localdev\.me|localtest\.me|lvh\.me|nip\.io|sslip\.io|traefik\.me|vcap\.me|xip\.io|xip\.name)$/.test(domain)||
      domain.split('.').includes('localhost')||/(?:^|[.-])(?:[0-9]{1,3}[.-]){3}[0-9]{1,3}(?:$|[.-])/.test(domain)){
      $('customResult').textContent='请填写公开的英文域名，不要填写 IP、协议、端口、路径或账户。';
      return;
    }
    this.question('确认要检查的站点','将通过当前代理向 https://'+domain+'/ 发送一次匿名 HEAD 请求。域名由代理解析，程序无法预先核实实际 IP。请仅检测你信任的公开站点。','发送一次',()=>{
      if($('customDomain').value.trim().toLowerCase()===domain)this.sendService('custom',domain);
    });
  }
  sendService(id,domain=''){
    if(!this.eligible||this.pending||this.buttons.get(id)?.disabled)return;
    this.pending=id;
    this.resultLabels.get(id).textContent='等待响应…';
    this.services();
    this.post({type:'service',generation:this.generation,id,domain,confirmed:id==='custom'});
  }
  onResult(m){
    if(this.pending!==m.id||this.generation!==m.generation)return;
    this.pending='';
    const r=m.result,label=this.resultLabels.get(m.id);
    if(r){
      const code=r.Code?'HTTP '+r.Code:r.Detail||'未确认';
      const timing=r.Milliseconds>0?' · '+r.Milliseconds+' ms':'';
      label.textContent=code+timing;
      label.className=(m.id==='custom'?'muted ':'')+'site-answer '+(r.Status==='Up'?'green':r.Status==='Down'?'red':'amber');
      label.title=(r.Detail||code)+' · '+new Date().toLocaleTimeString('zh-CN',{hour12:false});
      this.cooldown.set(m.id,Date.now()+30000);
    }else{
      label.className=m.id==='custom'?'muted':'site-answer';
      label.textContent=m.error||'检测未完成';
    }
    this.services();
  }
  services(){
    const $=this.id;
    $('serviceNode').textContent=this.eligible?'当前 · '+this.full(this.snapshot.Node):'需要可用的全局代理节点';
    $('customDomain').disabled=!!this.pending;
    for(const [id,b] of this.buttons){
      const left=Math.max(0,Math.ceil(((this.cooldown.get(id)||0)-Date.now())/1000));
      b.disabled=!this.eligible||!!this.pending||left>0||(id==='custom'&&!$('customDomain').value.trim());
      b.textContent=this.pending===id?'检测中':left?left+' s':id==='custom'?'检查':'检测';
    }
  }
  snapshotChanged(snapshot,route,gen){
    const $=this.id;
    if(this.generation!==gen){
      this.generation=gen;this.pending='';this.tally=0;this.sentWarning=false;
      this.armed=null;this.waiting=false;this.cancel();
      $('customDomain').value='';$('backupTarget').value='';
      for(const [id,label] of this.resultLabels){
        label.textContent=id==='custom'?this.explanation:'未检测';
        label.className=id==='custom'?'muted':'site-answer';label.title='';
      }
    }
    this.snapshot=snapshot;
    const all=snapshot.Regions.flatMap(g=>g.Error?[]:g.Nodes);
    const leaf=all.some(n=>n.Selected&&n.CanSelect&&n.Name===snapshot.Node);
    this.eligible=!snapshot.Error&&snapshot.Mode==='global'&&snapshot.MixedPort>0&&!!snapshot.Node&&leaf;
    this.canArm=this.eligible&&snapshot.Node===snapshot.GlobalSelection&&
      ((route.Kind==='Local'&&route.Port===snapshot.MixedPort)||(snapshot.Tun&&route.Kind==='Off'&&!route.Port));
    const candidates=Array.from(new Map(all.filter(n=>n.CanSelect&&!n.Selected&&n.Delay>0).map(n=>[n.Name,n])).values());
    const signature=JSON.stringify(candidates.map(n=>[n.Name,n.Delay]));
    if(signature!==this.choices){
      this.choices=signature;
      const select=$('backupTarget'),old=select.value;
      select.replaceChildren(new Option('请选择备用节点',''));
      for(const n of candidates.sort((a,b)=>a.Delay-b.Delay))select.add(new Option(this.full(n.Name)+' · '+n.Delay+' ms',n.Name));
      if(candidates.some(n=>n.Name===old))select.value=old;
    }
    this.services();this.backup();
  }
  backup(){
    const $=this.id,armed=!!this.armed;
    $('backupCurrent').textContent='当前 · '+(this.full(this.snapshot?.Node)||'无固定节点');
    $('backupCurrent').title=$('backupCurrent').textContent;
    $('failState').textContent=armed?'已启用':this.waiting?'核对中':'未开启';
    $('failState').classList.toggle('green',armed);
    $('failBadge').hidden=!armed;
    $('failThreshold').disabled=armed||this.waiting;
    if(armed)$('backupTarget').value=this.armed.target;
    $('backupTarget').disabled=armed||this.waiting||!this.canArm;
    const note=armed?'连续失败 '+this.armed.threshold+' 次后，尝试切至 '+this.full(this.armed.target)+'。本次授权仅生效一次。':
      !this.canArm?'需要全局模式下的手选节点，并由系统代理或 TUN 使用。':
      $('backupTarget').options.length<=1?'暂无可用的备用节点，请先进行地区测速。':'仅列出近期测速成功的其他节点。请主动选择备用节点。';
    $('backupNote').textContent=note;
    $('enableFailover').textContent=armed?'解除故障转移':this.waiting?'正在核对…':'启用一次故障转移';
    $('enableFailover').disabled=this.waiting||(!armed&&(!this.canArm||!$('backupTarget').value));
  }
  arm(){
    const $=this.id;
    if(this.waiting)return;
    if(this.armed){
      this.waiting=true;this.backup();this.post({type:'failover',enabled:false});return;
    }
    const target=$('backupTarget').value,previous=this.snapshot.GlobalSelection,threshold=this.prefs.failThreshold;
    if(!this.canArm||!target||previous===target)return;
    this.question('启用一次故障转移？','仅本次运行内，若 '+this.full(previous)+' 的主代理连续 '+threshold+' 次明确失败，将尝试自动切换到 '+this.full(target)+'。此操作会更改星轨的全局节点，可能改变出口 IP。尝试一次后自动解除。','确认启用',()=>{
      if(!this.canArm||$('backupTarget').value!==target||this.snapshot.GlobalSelection!==previous){
        this.notify('备用选择已变化，请重新确认');return;
      }
      this.waiting=true;this.backup();
      this.post({type:'failover',enabled:true,generation:this.generation,previous,target,threshold});
    });
  }
  onPlan(m){
    this.waiting=false;this.armed=m.enabled?m:null;
    if(m.enabled)this.tally=0;
    this.backup();
    if(m.text){this.record(m.text);this.notify(m.text)}
  }
  alert(kind,message){
    if(this.prefs.inAppNotify)this.notify(message);
    if(this.prefs.desktopNotify)this.post({type:'window',action:'alert',kind});
  }
  onProbe(probe,failoverCount,state){
    if(probe.Status==='Down'){
      if(this.armed&&Number.isInteger(failoverCount)&&failoverCount>=0)this.tally=failoverCount;
      else this.tally++;
      if(!this.sentWarning&&this.tally>=this.prefs.failThreshold){
        this.sentWarning=true;
        const message='线路检测连续 '+this.tally+' 次失败'+(this.armed?'，正在核对备用节点':'，可在节点页检查其他线路');
        this.record(message);this.alert('offline',message);
      }
    }else {
      this.tally=0;
      if(this.sentWarning&&probe.Status==='Up'){
        this.sentWarning=false;
        // A single successful observer request must not contradict an
        // in-flight verification, a partial outage or a failed recovery.
        const local=state?.running&&state.lease==='owned'&&state.port===probe.Port&&state.mode===this.snapshot?.Mode;
        const current=local&&window.PrismDiagnostics?.connection(state,Date.now(),navigator.onLine);
        if(!['warn','wait'].includes(current?.tone))this.alert('recovered','已有一个检测网站可以打开');
      }
      else if(probe.Status==='Idle')this.sentWarning=false;
    }
  }
}
