'use strict';
// The probe, kernel and Windows proxy have separate owners. In particular,
// a successful probe on a local port never proves ownership of that port.
const OrbitPolish=(()=>{
  const $=id=>document.getElementById(id);
  const leaseText={
    owned:['星轨已接管','系统代理由星轨管理'],
    external:['系统已设其他代理','系统配置了其他代理，星轨没有接管'],
    off:['系统代理关闭','Windows 系统代理已关闭'],
    unsupported:['系统代理受限','系统代理可能存在自动配置、管理策略限制或读取异常'],
    conflict:['代理需核对','系统代理设置或备份有变化，请到代理页核对'],
    recoverable:['代理待恢复','系统代理有待恢复的设置，请到代理页核对'],
    inactive:['代理仍由星轨管理','内核未运行，系统代理仍由星轨管理，请到代理页核对'], 
    parallel:['未读取系统代理','并行只读窗口不会读取或修改 Windows 系统代理'],
    unknown:['系统代理待确认','系统代理归属尚未确认'],
    local:['本机代理','系统指向本机代理，尚未确认管理程序'],
    sample:['离线示例','仅显示示例数据，不代表系统代理状态']
  };
  function ownership(client,route){
    if(client){
      if(client.parallel)return 'parallel';
      // The isolated practice page omits the proxy controls entirely.
      if(client.testing||!$('systemProxy'))return 'sample';
      if(client.lease==='owned'&&!client.running)return 'inactive';
      return Object.hasOwn(leaseText,client.lease)?client.lease:'unknown';
    }
    switch(route?.Kind){
      case 'Local':return 'local';
      case 'Off':return 'off';
      case 'Other':return 'external';
      case 'PAC':return 'unsupported';
      default:return 'unknown';
    }
  }
  function canMove(){
    const html=document.documentElement;
    return typeof OrbitMotion!=='undefined'&&!document.hidden&&!html.hasAttribute('data-suspended')&&html.dataset.motion==='full';
  }
  function navLine(nav){
    const bar=document.createElement('span');
    bar.className='nav-line';bar.setAttribute('aria-hidden','true');bar.hidden=true;
    nav.append(bar);
    return bar;
  }
  function status(){
    const chip=document.createElement('span');
    chip.id='routeOwnership';chip.setAttribute('role','status');chip.setAttribute('aria-atomic','true');
    const icon=document.createElementNS('http://www.w3.org/2000/svg','svg');
    icon.setAttribute('viewBox','0 0 24 24');icon.setAttribute('aria-hidden','true');
    icon.append(document.createElementNS(icon.namespaceURI,'path'));
    chip.append(icon,document.createElement('span'));
    return chip;
  }
  const glyphs={
    parallel:'M12 3 4 6v5c0 4.3 2.7 8.1 8 10 5.3-1.9 8-5.7 8-10V6zM9.5 9v5m5-5v5',
    owned:'m12 3 8 3v5a11 11 0 0 1-8 10 11 11 0 0 1-8-10V6zM8.6 11.9l2.2 2.2 4.7-4.7',
    external:'M14.5 4H20v5.5M19.6 4.4 10 14M10 5H6a2 2 0 0 0-2 2v11a2 2 0 0 0 2 2h11a2 2 0 0 0 2-2v-4',
    off:'M12 3v9m-5-6a8 8 0 1 0 10 0',
    unknown:'M21 12a9 9 0 1 0-18 0 9 9 0 1 0 18 0M9.4 9a2.7 2.7 0 1 1 4 2.3c-1 .6-1.4 1.1-1.4 2.2M12 17v-.1',
    local:'M4 4h16v12H4zM9 20h6m-3 0v-4',
    sample:'M9 7v10l8-5zM21 12a9 9 0 1 0-18 0 9 9 0 1 0 18 0',
    alert:'M21 12a9 9 0 1 0-18 0 9 9 0 1 0 18 0M12 7v6m0 3.7v-.1'
  };
  return class OrbitPolish{
    constructor(){
      this.nav=document.querySelector('#top nav');
      this.chip=status();
      this.delay=$('delay');
      this.signal=$('connection')?.querySelector('i');
      this.active=false;
      this.running=false;
      this.lease='';
      if(!this.nav)return;
      this.line=navLine(this.nav);
      const initial=this.nav.querySelector('.active');
      initial?.setAttribute('aria-current','page');
      this.indicate(null,initial);
      // One observer. It also restores the anchor after compact/fullscreen.
      this.resize=new ResizeObserver(()=>this.indicate(null,this.nav.querySelector('.active')));
      this.resize.observe(this.nav);
    }
    indicate(from,to){
      if(!this.line)return;
      const nav=this.nav,line=this.line;
      const r=to?.getBoundingClientRect();
      if(!r?.width||!r.height){
        this.slide?.cancel();line.hidden=true;nav.removeAttribute('data-lined');
        return;
      }
      const box=nav.getBoundingClientRect(),center=r.left+r.width/2;
      const x=center-box.left;
      if(!line.hidden&&this.anchor===x)return;
      // Read the current drawn position before cancelling a previous flight.
      // This keeps even a reversal partway through a transition continuous.
      const prior=from&&from!==to&&!line.hidden&&canMove()?line.getBoundingClientRect():null;
      const start=prior?.width?prior.width/Math.max(1,line.offsetWidth):1;
      this.slide?.cancel();this.slide=null;this.anchor=x;
      line.style.left=x+'px';line.hidden=false;
      nav.toggleAttribute('data-lined',true);
      if(!prior?.width)return;
      const delta=prior.left+prior.width/2-center;
      if(Math.abs(delta)<.6||Math.abs(delta)>box.width)return;
      const k=Math.min(1.35,1+Math.abs(delta)/1050);
      this.slide=OrbitMotion.play(line,[
        {transform:'translateX('+delta+'px) scaleX('+start+')'},
        {transform:'translateX('+delta*.5+'px) scaleX('+k+')',offset:.5},
        {transform:'translateX(0) scaleX(1)'}
      ],Math.min(280,178+Math.abs(delta)*.26));
    }
    sync({client,observer,probe,snapshot,route,hidden,mini,mainPage}={}){
      if(hidden||mini){this.active=false;return}
      const chip=this.chip,running=!client||!!client.running;
      const target=running?$('mode'):$('launchStatus');
      const visible=!(observer||document.hidden)&&(!mainPage||mainPage==='overview');
      const state=ownership(client,route);
      const keep=running===this.running&&this.epoch===client?.epoch;
      const animate=visible&&this.active&&keep&&canMove();
      if(target&&target.nextElementSibling!==chip)target.after(chip);
      if(state!==this.lease){
        const [label,detail]=leaseText[state];
        chip.dataset.lease=state;
        chip.setAttribute('aria-label',detail);
        chip.firstElementChild.firstElementChild.setAttribute('d',glyphs[state]||glyphs.alert);
        chip.lastElementChild.textContent=label;
        if(animate&&this.lease)OrbitMotion.change(chip);
        this.lease=state;
      }
      // Numeric feedback is about the new reading, never interpolated values.
      const delay=running&&!snapshot?.Error&&snapshot?.ActiveDelay>0?snapshot.ActiveDelay:null;
      const health=snapshot?.Error?'error':probe?.Status;
      if(animate&&running){
        if(delay!==null&&this.lastDelay!=null&&delay!==this.lastDelay){
          OrbitMotion.play(this.delay,[
            {opacity:.68,translate:'0 '+(delay>this.lastDelay?'2px':'-2px')},
            {opacity:1,translate:'0 0'}
          ],205);
        }
        if(health&&this.lastHealth&&this.lastHealth!==health){
          OrbitMotion.play(this.signal,[{scale:'.82'},{scale:'1.38',offset:.45},{scale:'1'}],300);
        }
      }
      this.lastDelay=delay;this.lastHealth=health;
      this.epoch=client?.epoch;this.active=visible;this.running=running;
    }
  };
})();
