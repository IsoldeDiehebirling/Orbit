'use strict';
// The fixture uses generated local proxy statuses and measurements.
const assert=require('node:assert/strict');
const {start,setup,enterProfessional}=require('./scenario.cjs');
const sizes=[[1440,900],[922,560],[768,440],[800,458],[852,490],[888,592],[910,520],[939,592],[940,592],[945,552],[946,552],[1024,684],[1099,722],[1101,736],[1119,592],[1120,592],[1121,686],[1152,712],[1280,844],[1380,492],[1600,900],[1920,540],[2400,1250]];

async function layout(p,gate){
  for(const [width,height] of sizes){
    await p.setViewportSize({width,height});
    await p.evaluate(()=>new Promise(f=>requestAnimationFrame(()=>requestAnimationFrame(f))));
    const issues=await p.evaluate(gate=>{
      const el=s=>document.querySelector(s),box=s=>el(s).getBoundingClientRect(),errors=[];
      const content=gate?'#launchHero':'.hero-info';
      const inside=(s,t)=>{
        const a=box(s),b=box(t);
        if(a.width&&(a.left<b.left-1||a.right>b.right+1||a.top<b.top-1||a.bottom>b.bottom+1))errors.push([s,t,a,b]);
      };
      const separate=(s,t)=>{
        const a=box(s),b=box(t);
        if(a.width&&b.width&&a.right>b.left+1&&a.left<b.right-1&&a.bottom>b.top+1&&a.top<b.bottom-1)errors.push([s,t]);
      };
      inside(content,'#hero');inside('#routeOwnership',content);
      inside('.map-actions','#hero');
      separate('#top .brand','#top nav');separate('#top nav','#top .title-buttons');
      separate('#routeOwnership','.map-actions');separate('#routeOwnership','#failBadge');
      separate('#routeOwnership',gate?'#launchStatus':'#mode');
      separate('#routeOwnership',gate?'#launchTitle':'.heading');
      separate('#top',content);
      const selected='#top nav button.active[aria-current=page]',active=box(selected);
      inside(selected,'#top nav');
      const mode=innerWidth<940?'bar':innerWidth<1120?'icons':'wide';
      if(document.body.dataset.proRail!==mode||el('#ppSidebar').getAttribute('aria-expanded')!==String(mode==='wide'))
        errors.push(['rail mode',document.body.dataset.proRail,mode]);
      const nav=el('#ppRail nav'),rows=[...nav.querySelectorAll('button')];
      if(rows.length!==7||el(selected).id!=='ppOverview'||nav.querySelectorAll('button.active,button[aria-current=page]').length!==1)
        errors.push(['navigation',rows.map(n=>n.id)]);
      const axis=mode==='bar'?'x':'y';
      for(const [i,node] of rows.entries()){
        const r=node.getBoundingClientRect();
        if(!r.width||!node.contains(document.elementFromPoint(r.left+r.width/2,r.top+r.height/2)))
          errors.push(['unreachable tab',node.id]);
        if(i&&r[axis]<=rows[i-1].getBoundingClientRect()[axis])errors.push(['tab order',node.id,mode]);
      }
      separate('#overview','#ppSidebar');separate('#openCommands','#ppTheme');
      separate('#top .pp-controls','#ppSidebar');separate('#top nav','#top .pp-bottom');
      // The side rail changes the space available for rates independently of
      // the viewport. Both units and the divider must stay in place.
      if(!gate){
        const markers=['#downUnit','#upUnit','.rates i'];
        const positions=markers.map(s=>box(s).x);
        for(const rate of [9.98,10.01,999.5,1000,0]){
          sim.send({type:'traffic',epoch:sim.state.epoch,down:rate*1024**2,up:rate*1024});
          for(const [index,s] of markers.entries())if(Math.abs(box(s).x-positions[index])>.1)
            errors.push(['rate changed layout',s,rate,positions[index],box(s).x]);
          for(const s of ['.rates','#down','#up'])if(el(s).scrollWidth>el(s).clientWidth+1)
            errors.push(['rate overflow',s,rate]);
        }
      }
      if(!active.width||!el(selected).contains(document.elementFromPoint(active.x+active.width/2,active.y+active.height/2))||
        getComputedStyle(el(selected)).backgroundColor==='rgba(0, 0, 0, 0)'||box('#top nav .nav-line').width)errors.push(['selected tab',active]);
      for(const s of ['#top','#top nav','#top .title-buttons','#routeOwnership','.state-line','.map-actions','.rates','#regionRows','.region-row','.hero-actions','#launchStatusBar','#bottom']){
        for(const n of document.querySelectorAll(s)){
          if(n.clientWidth&&(n.scrollWidth>n.clientWidth+1||n.scrollHeight>n.clientHeight+1))errors.push(['overflow',s,n.clientWidth,n.scrollWidth,n.clientHeight,n.scrollHeight]);
        }
      }
      for(const s of gate?['#launchPath','#hostMap','#launchMain','#launchLink']:['#pickNode','#pickOrigin','#openCompare','#regionRows .region-row']){
        for(const n of document.querySelectorAll(s)){
          const r=n.getBoundingClientRect();
          if(r.width&&!n.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2)))errors.push(['unreachable',s]);
        }
      }
      return errors;
    },gate);
    assert.deepEqual(issues,[],width+'×'+height+' '+JSON.stringify(issues));
  }
}

async function owner(p){
  const changes=await p.evaluate(()=>{
    const node=document.querySelector('#routeOwnership');
    const states=[];
    for(const lease of ['owned','off','external','unsupported','conflict','recoverable','n/a','__proto__','external']){
      sim.state.lease=lease;sim.update();
      states.push([node.dataset.lease,node.textContent,node.getAttribute('aria-label')]);
    }
    return states;
  });
  assert.deepEqual(changes.map(a=>a[0]),['owned','off','external','unsupported','conflict','recoverable','unknown','unknown','external']);
  assert(changes.every(([,line,desc])=>line&&desc&&!/Clash/i.test(line+desc)));
  assert.match(changes[0][1],/星轨/);assert.match(changes[1][1],/关闭/);assert.match(changes[2][1],/其他/);
  assert.equal(await p.locator('#routeOwnership').count(),1);
  await p.evaluate(()=>{sim.probe('Down');sim.state.lease='owned';sim.update()});
  assert.equal(await p.locator('#routeOwnership').getAttribute('data-lease'),'owned');
  assert.match(await p.locator('#connection').textContent(),/异常/);
  await p.evaluate(()=>{sim.state.lease='external';sim.update();sim.probe('Up')});
  assert.equal(await p.locator('#routeOwnership').getAttribute('data-lease'),'external');
  assert.match(await p.locator('#connection').textContent(),/可用/);
}

async function launchTiles(p){
  const bar=p.locator('#launchStatusBar');
  const tile=()=>bar.evaluate(el=>getComputedStyle(el).getPropertyValue('--tile').trim());
  for(const lease of ['external','recoverable']){
    await p.evaluate(v=>{sim.state.lease=v;sim.update()},lease);
    const visible=bar.locator('button:visible');
    assert.equal(await visible.count(),3);
    assert.equal(await visible.first().getAttribute('id'),lease==='recoverable'?'launchProxy':'hostMap');
    for(let i=0;i<3;i++){
      await visible.nth(i).hover();
      assert.equal(await tile(),(i*100)+'%','hover should track the visible action');
    }
    await p.mouse.move(2,2);
    await visible.nth(0).focus();await p.keyboard.press('Tab');
    assert(await visible.nth(1).evaluate(n=>document.activeElement===n));
    assert.equal(await tile(),'100%','keyboard and pointer share the marker');
  }
  const inactive=await p.evaluate(()=>{
    sim.state.lease='owned';sim.update();
    const v=document.getElementById('routeOwnership').dataset.lease;
    sim.state.lease='external';sim.update();return v;
  });
  assert.equal(inactive,'inactive');
}
async function interactions(p,reduced){
  const pro=p.locator('#ppRail nav #ppOverview');
  assert.equal(await pro.getAttribute('aria-current'),'page');
  assert.equal(await p.locator('#overview').getAttribute('aria-label'),'返回澄境');
  assert.equal(await p.locator('#top nav #overview').count(),0);
  await pro.focus();
  for(const [key,id] of [['End','logNav'],['Home','ppOverview'],['ArrowUp','logNav'],['ArrowDown','ppOverview'],['ArrowDown','profilesNav'],['ArrowUp','ppOverview']]){
    await p.keyboard.press(key);
    assert.equal(await p.evaluate(()=>document.activeElement.id),id);
    assert.equal(await pro.getAttribute('aria-current'),'page');
    assert.equal(await p.locator('#drawer').isVisible(),false);
  }
  await p.keyboard.press('ArrowRight');
  assert.equal(await p.evaluate(()=>document.activeElement.id),'profilesNav');
  assert.equal(await p.locator('#top nav [aria-current=page]').getAttribute('id'),'ppOverview');
  // In 5.2.1 each rail button indicates its own selection. A rapid reversal must leave
  // exactly one highlighted tab and must never move its hit target.
  const travel=await p.evaluate(()=>{
    const nav=document.querySelector('#top nav'),line=nav.querySelector('.nav-line');
    const tabs=[...nav.querySelectorAll('button')];
    const sample=()=>{
      const active=nav.querySelector('button.active[aria-current=page]');
      const rect=active.getBoundingClientRect();
      return {
        id:active.id,count:nav.querySelectorAll('button.active,button[aria-current=page]').length,
        y:rect.top+rect.height/2,positions:tabs.map(t=>[t.offsetLeft,t.offsetTop,t.offsetWidth,t.offsetHeight]),
        line:getComputedStyle(line).display,animations:line.getAnimations().length,
        radius:parseFloat(getComputedStyle(active).borderRadius)
      };
    };
    const frames=[sample()];
    for(const id of ['analyticsNav','profilesNav','analyticsNav','ppOverview']){
      document.getElementById(id).click();frames.push(sample());
    }
    return frames;
  });
  assert.deepEqual(travel.map(t=>t.id),['ppOverview','analyticsNav','profilesNav','analyticsNav','ppOverview']);
  for(const t of travel){
    assert.equal(t.count,1);assert.equal(t.line,'none');assert.equal(t.animations,0);
    assert(t.radius>0);assert.deepEqual(t.positions,travel[0].positions);
  }
  assert(travel[1].y-travel[2].y>10);
  assert(Math.abs(travel[1].y-travel[3].y)<1);
  assert(Math.abs(travel[0].y-travel[4].y)<1);
  assert(await pro.isVisible());assert(await p.locator('#o5prism').isHidden());
  await p.waitForFunction(()=>{
    const tab=document.querySelector('#top nav button.active');
    return tab&&getComputedStyle(tab).backgroundColor!=='rgba(0, 0, 0, 0)';
  });
  const readings=await p.evaluate(()=>{
    const $=s=>document.querySelector(s),x=s=>$(s).getBoundingClientRect().x;
    return [9.98,10.01,999.5,1000,0].map((v,i)=>{
      sim.send({type:'traffic',epoch:sim.state.epoch,down:v*1024**2,up:v*1024});
      sim.rows.find(n=>n.name===sim.state.selected).delay=[8,58,137,889,996][i];
      sim.snap();
      return {nums:[$('#delay').textContent,$('#down').textContent],unitX:[x('#downUnit'),x('#upUnit'),x('.rates i'),x('#latencyStat span'),x('#uptime')],animations:$('#delay').getAnimations().length};
    });
  });
  assert.deepEqual(readings.map(x=>x.nums),[['8','9.98'],['58','10.01'],['137','999.5'],['889','1000'],['996','0.00']]);
  assert(readings.every(x=>x.animations===(reduced?0:1)));
  assert(readings.every(r=>r.unitX.every((x,i)=>Math.abs(x-readings[0].unitX[i])<.1)),JSON.stringify(readings));
  const suspended=await p.evaluate(()=>{
    document.getElementById('profilesNav').click();sim.window(true);
    const selector='#top nav .nav-line,#routeOwnership,#delay,#connection i';
    const runs=()=>[...document.querySelectorAll(selector)].reduce((sum,n)=>sum+n.getAnimations().length,0);
    sim.state.lease='off';sim.update();const count=runs();
    sim.window(false,true);const compact=runs();
    sim.window(false);
    document.getElementById('ppOverview').click();
    return [count,compact];
  });
  assert.deepEqual(suspended,[0,0]);assert(await pro.isVisible());assert(await p.locator('#o5prism').isHidden());
  await p.waitForFunction(()=>document.querySelector('#routeOwnership').dataset.lease==='off');
  await p.waitForFunction(()=>!document.querySelector('#top nav .nav-line').getAnimations().length);
  assert.equal(await p.locator('#top nav [aria-current=page]').getAttribute('id'),'ppOverview');
  await p.emulateMedia({reducedMotion:'reduce'});
  await p.waitForFunction(()=>document.documentElement.dataset.motion==='reduce');
  const motion=await p.evaluate(()=>{
    document.querySelector('#analyticsNav').click();document.querySelector('#ppOverview').click();
    sim.state.lease='external';sim.update();sim.probe('Down');sim.probe('Up');
    return ['#top nav .nav-line','#routeOwnership','#delay','#connection i'].every(s=>!document.querySelector(s).getAnimations().length);
  });
  assert(motion);assert(await pro.isVisible());assert(await p.locator('#o5prism').isHidden());
  // The return control belongs to the window chrome. It must leave the console
  // completely, while the professional overview above keeps the console open.
  await p.locator('#overview').click();
  assert(await p.locator('#o5prism').isVisible());assert(await pro.isHidden());
  await enterProfessional(p);
  assert(await pro.isVisible());assert.equal(await pro.getAttribute('aria-current'),'page');
}

async function exercise(browser,setup){
  const themes=['midnight','glacier','aurora','tactical','space'];
  for(const theme of themes){
    const gate=theme==='space'||theme==='aurora',reduced=theme==='glacier';
    const t=await setup(browser,{width:1280,height:844,theme,gate,run:!gate,profile:!gate,manual:true,size:125,globe:false,seed:1,deviceScaleFactor:reduced?1.5:1,reducedMotion:reduced?'reduce':'no-preference'});
    const {page:p,done}=t;
    try{
      const badge=p.locator('#routeOwnership');
      assert(await badge.isVisible());assert.equal(await badge.getAttribute('data-lease'),'external');
      if(gate){
        await launchTiles(p);
        await p.locator('#launchPath').click();
        assert(await badge.isHidden());assert(await p.locator('#sampleTitle').isVisible());
        await p.locator('#endSample').click();assert(await badge.isVisible());
      }else{
        await owner(p);await interactions(p,reduced);
        if(theme==='tactical')await p.evaluate(()=>{document.getElementById('failBadge').hidden=false});
      }
      await layout(p,gate);
      assert.equal(await p.evaluate(()=>sim.queue.filter(m=>m.type==='select'||['openLibrary','takeover','restore','start','switch','apply'].includes(m.action)).length),0);
    }finally{await done()}
  }
  console.log('PASS shared navigation, keyboard and reversal, recovery tiles, exact readings, ownership, suspended and reduced motion, '+(themes.length*sizes.length)+' viewport checks');
}
module.exports=exercise;
if(require.main===module)(async()=>{
  const b=await start();
  try{await exercise(b,setup)}finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
