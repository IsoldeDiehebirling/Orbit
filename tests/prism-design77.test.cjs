'use strict';
// Test the production Prism tree against the local bridge. No real proxy calls.
const {launch,open,shot,click,assert}=require('./prism-host.cjs');
(async()=>{
  const b=await launch();
  let n=0;const ok=(v,m)=>{assert.ok(v,m);n++};
  try{
    const p=await open(b,{width:1340,height:840,dark:true,freeze:true,write:true,timeout:8000});
    const one=s=>p.locator(s).first();
    const change=async delta=>{
      await p.evaluate(patch=>{Object.assign(qa.s,patch);qa.update();qa.snap()},delta);
      await p.waitForTimeout(190);
    };
    const mutations=async()=>p.evaluate(()=>qa.calls.filter(m=>m.type==='client'&&!['state','nodes'].includes(m.action)).map(m=>m.action));
    await one('.oc77-card').waitFor();
    const t=await p.evaluate(()=>Date.now());
    const base={phase:'off',enabled:false,smartReason:'ready',recoveryReason:'ready',reason:'mode',choices:[]};
    await change({networkRecovery:{generation:4,phase:'watching',updatedAt:t-70000},standby:base,
      readiness:{generation:4,revision:3,checkedAt:t,current:true,listener:true,webMode:'global',webAt:t}});
    ok(await one('.pm-status').textContent()==='已连接','verified headline');
    ok(await one('.pm-indicator').getAttribute('data-kind')==='verified','verified icon');
    ok(await p.locator('.pm-stats77 .pm-meter:visible').count()===4,'four native metrics');
    ok(await p.locator('.pm-delay77 .pm-meter:visible').count()===1,'delay alongside route');
    ok(await p.locator('.oc77-card:visible').count()===4,'four cards');
    ok(await p.locator('.oc77-card[aria-current=true]').count()===1,'one current card');
    ok(await one('.o77-recovery').isVisible(),'recovery on home');
    ok(await one('.pm-cities77').evaluate(host=>[...host.querySelectorAll('img')].every(i=>i.complete&&i.naturalWidth>0)),'local posters decoded');
    ok(await one('.pm-route-actions .c4-plan').isVisible(),'choice next to connect');
    ok(await one('.pm-tabs [data-act=activity] + [data-act=advanced]').isVisible(),'professional entry');
    ok((await mutations()).length===0,'loading does not write');
    await shot(p,'design77-verified',500);
    await one('.o77-recovery').click();
    await one('#standbyDialog[open]').waitFor();
    ok(await one('#sbSlot0').isEnabled(),'real backup selection for eligible owner');
    await p.keyboard.press('Escape');
    await one('.pl75-smart:focus').waitFor();
    await click(p,'home');
    await change({lease:'external',standby:{...base,recoveryReason:'proxy'}});
    ok(await one('.pm-status').textContent()==='其他代理生效','external ownership');
    ok(await p.locator('.oc77-card[aria-current=true]').count()===0,'no false check on external ownership');
    ok(await one('.oc77-card[aria-pressed=true]').textContent().then(t=>t.includes('待用')),'external choice marked pending');
    await one('.o77-rescue').click();
    await one('#standbyDialog[open]').waitFor();
    ok(await one('#sbArm').isDisabled(),'external owner cannot arm');
    await p.keyboard.press('Escape');
    await click(p,'home');
    await one('.o77-inbox').click();
    await one('.pm-window[data-page="inbox"]').waitFor();
    ok(await one('.pm-page-title').innerText()==='消息中心','live inbox');
    await click(p,'home');
    await one('.pm-cities77 .oc77-more').click();
    await one('.pm-window[data-page="routes"]').waitFor();n++;
    await click(p,'home');
    await one('.pm-volume77').click();
    await one('.pm-window[data-page="activity"]').waitFor();n++;
    await click(p,'home');
    await change({lease:'owned',standby:base});
    await one('.oc77-card[aria-pressed=false]').click();
    await one('#clientDialog[open]').waitFor();
    ok((await mutations()).length===0,'route choice still requires consent');
    await p.keyboard.press('Escape');
    await one('#clientDialog[open]').waitFor({state:'hidden'});
    await change({uncertain:true});
    ok(await p.locator('.oc77-card:enabled').count()===0,'ambiguous choice cannot be committed');
    await change({uncertain:false,lease:'external',standby:{...base,recoveryReason:'proxy'}});
    await click(p,'theme');await p.waitForTimeout(540);
    await shot(p,'design77-external-light',450);
    for(const [width,height] of [[1700,1020],[1340,840],[1152,712],[1050,600],[930,640],[920,600]]){
      await p.setViewportSize({width,height});
      await p.waitForTimeout(520);
      const issues=await p.evaluate(()=>{
        const list=[];
        for(const el of document.querySelectorAll('.pm-status,.pm-route-actions button,.pm-traffic button,.pm-stats77 .pm-meter,.oc77-card,.pm-world .pm-place,.pm-toolbar .o77-inbox,.pm-caption .o77-recovery,.pm-tabs>.pm-navrow,.pm-rail .pm-footerbar button')){
          const r=el.getBoundingClientRect();
          if(!r.width||!r.height)continue;
          const target=document.elementFromPoint(r.left+r.width/2,r.top+r.height/2);
          if(r.left<-.5||r.right>innerWidth+.5||r.top<-.5||r.bottom>innerHeight+.5||el.matches('button:enabled')&&!el.contains(target))list.push([el.className,el.textContent.slice(0,18),r.toJSON(),target?.className]);
        }
        return list;
      });
      ok(!issues.length,width+'px: '+JSON.stringify(issues));
      ok(await p.locator('.oc77-card:visible').count()===4,'card layout '+width);
      ok(await one('.pm-caption').evaluate(el=>el.scrollWidth<=el.clientWidth+2),'caption fits '+width);
      if(width===930)await shot(p,'design77-compact',100);
    }
    ok((await mutations()).length===0,'navigation is nonmutating');
    await change({libraryClosed:true});
    ok(await one('.pm-cities77').isHidden()&&!await p.locator('.oc77-card').count(),'locked library clears data');
    ok(!p.errors.length,p.errors.join(' '));
    await p.close();
    const u=await open(b,{width:1280,height:804,write:true,freeze:true,timeout:6800});
    const selections=()=>u.evaluate(()=>qa.calls.filter(m=>m.action==='pick').map(x=>x.node));
    const original=await u.evaluate(()=>qa.s.selected);
    const doSwitch=async()=>{
      await u.locator('.oc77-card[aria-pressed=false]').first().click();
      await u.locator('#clientDialog[open] #clAccept').click();
      await u.locator('#notice button').filter({hasText:'撤销'}).waitFor();
    };
    await doSwitch();
    ok((await selections()).length===1,'one confirmed switch');
    await u.locator('#notice button').click();
    await u.locator('#clientDialog[open]').waitFor();
    ok((await u.locator('#clQuestion').textContent()).includes(original),'undo proposes original route');
    ok((await selections()).length===1,'undo is an explicit confirmation');
    await u.locator('#clAccept').click();
    await u.waitForFunction(name=>qa.s.selected===name,original);
    ok((await selections()).length===2,'undo changes exactly once');
    await u.locator('#notice button').filter({hasText:'撤销'}).waitFor();
    await u.evaluate(()=>{qa.s.profiles.find(p=>p.id===qa.s.profileId).revision++;qa.update()});
    await u.waitForTimeout(160);
    await u.keyboard.press('Control+z');await u.waitForTimeout(230);
    ok((await selections()).length===2&&!await u.locator('#clientDialog[open]').count(),'revision fences earlier undo');
    ok(!u.errors.length,u.errors.join(' '));
    await u.close();
    const v=await open(b,{width:1160,height:720,lease:'external',freeze:true,dark:true,timeout:7000});
    await v.locator('.oc77-card[aria-pressed=true]').waitFor();
    const lone=async(num,lag)=>{
      await v.evaluate(([generation,ActiveDelay])=>{
        const {epoch,selected:Node,mode:Mode}=qa.s;
        qa.tick(1000);
        qa.send({type:'snapshot',generation,epoch,enabled:true,port:17897,route:{Kind:'Local',Port:17897},
          data:{Node,Mode,GlobalSelection:Node,Regions:[],Error:'',MixedPort:17897,ActiveDelay}});
      },[num,lag]);
      await v.waitForTimeout(360);
    };
    const delay=async()=>v.locator('.oc77-card[aria-pressed=true] .oc77-quality').innerText();
    await lone(970,1369);
    ok(await delay()==='1369 ms','live delay without a regional sample matches the headline');
    ok(await v.locator('.pm-delay77 b').textContent()==='1369','headline uses the current live sample');
    ok(await v.locator('.oc77-card[aria-pressed=false]').filter({hasText:'1369 ms'}).count()===0,'no spill into other cards');
    await v.evaluate(()=>{qa.tick(600001);qa.traffic(700,400)});
    await v.waitForTimeout(350);
    ok(await delay()==='未测','the live card expires with the headline on a traffic tick');
    await lone(971,322);
    ok(await delay()==='322 ms','new sample after expiry');
    await v.evaluate(()=>{qa.s.selected=qa.rows[0][1].name;qa.s.route=[qa.s.selected];qa.update()});
    await v.waitForTimeout(350);
    ok(await delay()!=='322 ms','switch invalidates stale line latency');
    ok(!v.errors.length,v.errors.join(' '));
    await v.close();
    const many=await open(b,{count:5000,width:1280,height:800,freeze:true,dark:true,timeout:10000});
    await many.locator('.oc77-card').first().waitFor();
    ok((await many.locator('.oc77-card').count())<=4,'bounded home list for large profile');
    ok(!many.errors.length,many.errors.join(' '));
    await many.close();
    console.log('PASS Orbit 7.8.32 dashboard, '+n+' checks');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});

