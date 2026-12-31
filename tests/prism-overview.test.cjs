'use strict';
const {launch,open,click,connectionOption,assert}=require('./prism-host.cjs');

(async()=>{
  const b=await launch();
  try{
    const p=await open(b,{width:1463,height:914,lease:'external',mode:'rule',freeze:true,write:true,timeout:9000});
    const win=p.locator('.pm-window');
    const page=name=>p.locator('.pm-window[data-page="'+name+'"]').waitFor({state:'visible'});
    const layout=async split=>{
      await p.waitForFunction(expected=>{
        const stage=document.querySelector('.pm-world');
        return (getComputedStyle(stage).getPropertyValue('--pm-split-stage').trim()==='1')===expected;
      },split);
      const status=await p.locator('.pm-caption').boundingBox();
      const globe=await p.locator('.pm-world').boundingBox();
      if(split){
        assert.ok(status.x+status.width*.5<globe.x,'route stays in the left column');
        await p.waitForFunction(()=>[...document.querySelectorAll('.pm-place:not([hidden])')].every(place=>{
          const a=place.getBoundingClientRect();
          return [...document.querySelectorAll('.pm-node,.pm-route-actions,.pm-state-line,.pm-source,.pm-uptime')].every(el=>{
            const b=el.getBoundingClientRect();
            return a.top>=b.bottom||a.bottom<=b.top||a.left>=b.right;
          });
        }));
      }
      else assert.ok(status.y>globe.y+globe.height*.5,'route belongs below the map');
    };
    const ctrl=(key,code='',location=0)=>p.evaluate(init=>{
      const target=document.activeElement||document.body;
      target.dispatchEvent(new KeyboardEvent('keydown',{...init,ctrlKey:true,cancelable:true,bubbles:true}));
    },{key,code,location});
    await p.evaluate(()=>qa.send({type:'windowState',hidden:false,compact:false,fullscreen:false,center:true,localCheck:true}));
    await page('home');await layout(true);
    assert.equal(await win.getAttribute('data-layout'),'split');
    const picker=p.locator('.pm-node[aria-keyshortcuts="Control+K"]');
    assert.match(await picker.getAttribute('aria-label'),/切换线路/);
    await picker.click();
    await p.locator('.pm-palette input').first().waitFor();
    await p.keyboard.press('Escape');
    await connectionOption(p,'.pm-center-entry');
    await p.locator('#pmCenter[open]').waitFor();
    await p.keyboard.press('Escape');
    await p.locator('#pmCenter').waitFor({state:'hidden'});
    await p.locator('.pm-place.pm-end').click();
    await p.locator('.pm-map-card').waitFor();await layout(false);
    await p.keyboard.press('Escape');await layout(true);
    await ctrl('6','Numpad6',3);await page('home');
    await ctrl('6','Unidentified');await page('hub');await ctrl('f');
    await p.locator('.ph-search input:focus').waitFor();
    await p.keyboard.press('Escape');await ctrl('1');await page('home');
    const toggle=async enabled=>{
      await ctrl(',');await page('settings');
      const pref=p.locator('[data-pref="split"]');
      assert.equal(await pref.getAttribute('aria-checked'),String(!enabled));
      await pref.click();
      assert.equal(await pref.getAttribute('aria-checked'),String(enabled));
      await click(p,'home');await layout(enabled);
    };
    await toggle(false);await p.reload();
    await p.locator('.pm-window[data-layout="center"] .pm-world[data-ready="1"]').waitFor();
    await layout(false);await toggle(true);await click(p,'theme');
    await p.locator('body[data-prism-theme="dark"]').waitFor();
    for(const [width,height,split] of [[1050,600,true],[1049,600,true],[930,640,true],[920,600,true],[919,600,false],[1050,599,false],[390,705,false],[1463,914,true]]){
      await p.setViewportSize({width,height});await layout(split);
      if(width===390){
        await p.locator('.pm-showbar').click();
        if(!await p.locator('.pm-tabs [data-act="hub"]').isVisible())await p.locator('.pm-tools-trigger').click();
        await p.locator('.pm-tabs [data-act="hub"]').click();
        await page('hub');await ctrl('f');
        await p.locator('.ph-search input:focus').waitFor();
        await p.keyboard.press('Escape');await ctrl('1');await page('home');
        assert.equal(await p.locator('.pm-main').evaluate(e=>e.inert),false);
      }
      await p.waitForTimeout(300);
      const overflow=await p.evaluate(()=>[...document.querySelectorAll('.pm-toolbar,.pm-caption,.pm-meter,.pm-place')].filter(el=>{
        const r=el.getBoundingClientRect();
        return r.width&&(r.x<-.5||r.right>innerWidth+.5||r.bottom>innerHeight+1||r.y<-.5);
      }).map(el=>el.className));
      assert.deepEqual(overflow,[],'overview clipped at '+width+'x'+height);
      assert.deepEqual(await p.locator('#o5prism').evaluate(e=>[e.scrollLeft,e.scrollTop]),[0,0]);
    }
    // A typical route includes country, city and a two-digit suffix.
    await p.setViewportSize({width:1152,height:712});
    await p.evaluate(()=>{
      const title='美国 洛杉矶 03',profile=qa.profiles[0];
      profile.revision++;profile.selected=qa.rows[0][0].name=qa.s.selected=title;
      profile.pins[0]=title;qa.s.route=[title];qa.update();qa.snap();
    });
    await p.waitForFunction(()=>document.querySelector('.pm-node strong').textContent==='美国 洛杉矶 03');
    const title=p.locator('.pm-node strong');
    for(const width of [1152,1050,1463]){
      await p.setViewportSize({width,height:712});await layout(true);
      assert.ok(await title.evaluate(el=>el.clientWidth>0&&el.scrollWidth<=el.clientWidth+1),'city and suffix should be readable at '+width);
    }
    assert.deepEqual(p.errors,[]);
    console.log('PASS overview: route, diagnosis, destination, keyboard, preferences, reload, theme, 8 sizes and drawer');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
