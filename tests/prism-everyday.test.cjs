'use strict';
// Synthetic WebView only. These cases must never start the engine or change Windows.
const {launch,open,click,assert,shot}=require('./prism-host.cjs');
(async()=>{
  const b=await launch();
  try{
    const readonly=async p=>{
      assert.deepEqual(p.errors,[]);
      assert.deepEqual(await p.evaluate(()=>qa.calls.filter(m=>m.type==='client'&&!['nodes','state'].includes(m.action)).map(m=>m.action)),[]);
    };
    const viewport=async(p,width,height)=>{await p.setViewportSize({width,height});await p.waitForTimeout(450)};
    const fits=async(p,sel)=>{
      const issues=await p.locator(sel).evaluateAll(nodes=>nodes.flatMap(e=>{
        const r=e.getBoundingClientRect();if(!r.width||!r.height)return [];
        const target=document.elementFromPoint(r.left+r.width/2,r.top+r.height/2);
        if(!e.contains(target)||r.left<0||r.right>innerWidth+1||r.top<0||r.bottom>innerHeight+1||e.scrollWidth>e.clientWidth+2)
          return [[e.textContent,e.clientWidth,e.scrollWidth,r.toJSON(),target?.className]];
        return [];
      }));
      assert.deepEqual(issues,[]);
    };
    const e=await open(b,{state:'empty',freeze:true,first:true});
    await e.locator('.pm-first-ways:visible').waitFor();
    await shot(e,'first679');
    assert.equal(await e.locator('.pm-first-way:visible').count(),3);
    assert.equal(await e.locator('.pm-meter:visible').count(),0);
    assert.equal(await e.locator('.pm-route-actions button:visible').count(),1);
    assert.equal(await e.locator('.pm-shortlink[data-act=add]:visible').count(),0);
    await click(e,'connect');
    const url=e.locator('#importUrl');await url.waitFor();
    assert.equal(await url.getAttribute('type'),'password');
    assert.ok(await url.evaluate(n=>document.activeElement===n&&n.compareDocumentPosition(document.getElementById('importName'))&Node.DOCUMENT_POSITION_FOLLOWING));
    const paste=text=>url.evaluate((el,value)=>{
      const clipboardData=new DataTransfer();clipboardData.setData('text/plain',value);
      return el.dispatchEvent(new ClipboardEvent('paste',{clipboardData,cancelable:true,bubbles:true}));
    },text);
    const link='https://subscription.example.invalid/SYNTHETIC_SECRET';
    for(const bad of [link+'\n'+link,link+'a'.repeat(8192)]){
      await url.fill(link);await url.selectText();
      assert.equal(await paste(bad),false);assert.equal(await url.inputValue(),link);
      assert.equal(await e.locator('#clAccept').isDisabled(),true);await url.press('Enter');
      assert.equal(await url.getAttribute('aria-invalid'),'true');
      assert.ok(!(await e.innerText('#clientDialog')).includes('SYNTHETIC_SECRET'));
    }
    assert.equal(await paste(link+'\r\n'),false);assert.equal(await url.inputValue(),link);
    assert.equal(await url.getAttribute('aria-invalid'),null);assert.ok(await e.locator('#clAccept').isEnabled());
    for(const opt of [{isComposing:true},{repeat:true},{ctrlKey:true}])await url.dispatchEvent('keydown',{key:'Enter',...opt});
    await readonly(e);await e.click('#clCancel');assert.equal(await url.inputValue(),'');
    await click(e,'connect');await url.fill('http://example.invalid');await url.press('Enter');
    assert.match(await e.innerText('#clDialogError'),/HTTPS/);await e.click('#clCancel');
    for(const [act,tab] of [['connect','remote'],['localFile','file'],['pasteConfig','text']]){
      await click(e,act);
      await e.locator('#clientDialog[open] #'+tab+'Label:visible').waitFor();
      await e.click('#clCancel');
    }
    for(const [w,h] of [[1550,864],[1050,600],[970,544],[600,620],[390,660],[320,510]]){
      await viewport(e,w,h);
      if(w===390)await shot(e,'first679mobile');
      await fits(e,'.pm-first-way,.pm-connect,.pm-connect-options');
    }
    await e.evaluate(()=>{qa.s.profiles=qa.profiles;qa.update()});
    await e.locator('.pm-meter:visible').first().waitFor();
    assert.equal(await e.locator('.pm-first-way:visible').count(),0);
    await readonly(e);await e.close();
    const fresh=await open(b,{state:'empty',freeze:true,first:true});
    await click(fresh,'connect');
    const field=fresh.locator('#importUrl');await field.fill(link);await field.press('Enter');
    await fresh.waitForFunction(()=>qa.calls.some(m=>m.action==='import'));
    assert.deepEqual(await fresh.evaluate(()=>qa.calls.filter(m=>m.type==='client'&&!['nodes','state'].includes(m.action)).map(m=>[m.action,m.remote])),[['import',true]]);
    assert.equal(await field.inputValue(),'');assert.deepEqual(fresh.errors,[]);await fresh.close();
    console.log('PASS direct import tabs, empty layout, six widths, no implicit network');
    // The synthetic host records intents only. No real request or Windows change is permitted.
    for(const outcome of ['save','joined','blocked','failed','cancel','auto','external','changed','wrongId']){
      const view=await open(b,{state:'empty',lease:outcome==='external'?'external':'off',mode:'rule',freeze:true,width:1152,height:710});
      try{
        await view.evaluate(()=>{qa.s.nativeProxyPrompt=true;qa.update()});
        await click(view,'connect');await view.fill('#importUrl',link);await view.press('#importUrl','Enter');
        await view.waitForFunction(()=>qa.calls.some(c=>c.action==='import'));
        await view.evaluate(outcome=>{
          const q=qa.calls.find(c=>c.action==='import'),p=qa.profiles[0];
          qa.send({type:'clientPreview',ticket:p.id,requestId:q.requestId,remote:true,count:p.count,
            available:p.available,name:'星轨 · 模拟订阅',autoCount:outcome==='auto'?1:0,selected:p.selected,regions:4,
            protocols:[{kind:'http',count:16},{kind:'socks5',count:p.count-16}]});
        },outcome);
        await view.locator('#clInspect:visible').waitFor();
        assert.ok(!(await view.innerText('#clientDialog')).includes('SYNTHETIC_SECRET'));
        const requests=()=>view.evaluate(()=>qa.calls.filter(c=>['commitImport','start','takeover'].includes(c.action)));
        assert.deepEqual(await requests(),[]);
        if(outcome==='auto'||outcome==='external'){
          assert.ok(await view.isHidden('#clJoin'));assert.equal(await view.innerText('#clAccept'),'保存订阅');
          await view.click('#clCancel');continue;
        }
        assert.ok(await view.isVisible('#clJoin'));assert.ok(await view.isHidden('#clCancel'));
        assert.equal(await view.innerText('#clAccept'),'仅添加');
        assert.equal(await view.evaluate(()=>document.activeElement.id!=='clJoin'),true);
        if(outcome==='cancel'){
          await view.keyboard.press('Escape');await view.locator('#clientDialog').waitFor({state:'hidden'});
          assert.deepEqual(await requests(),[]);continue;
        }
        if(outcome==='joined'){
          await shot(view,'first71-preview');
          await viewport(view,320,540);await fits(view,'#clJoin,#clAccept');await viewport(view,1152,710);
        }
        await view.click(outcome==='save'?'#clAccept':'#clJoin');
        const [commit]=await requests();assert.ok(commit.requestId>0);
        await view.evaluate(outcome=>{
          const m=qa.calls.find(c=>c.action==='commitImport'),p=qa.profiles[0];
          if(outcome==='blocked'){qa.s.lease='external';qa.update();qa.s.lease='off';qa.update()}
          if(outcome==='changed')p.selected='其他线路';
          if(outcome!=='failed'){qa.s.profiles=[p];qa.update()}
          const reply={type:'clientResult',action:'commitImport',ok:outcome!=='failed',
            id:outcome==='wrongId'?'other':m.ticket,requestId:m.requestId,message:'测试回执'};
          if(outcome==='joined')qa.send({...reply,requestId:m.requestId+1,ok:false});
          qa.send(reply);
        },outcome);
        if(outcome==='joined'){
          await view.waitForFunction(()=>qa.calls.some(c=>c.action==='start'));
          const [save,start]=await requests();
          assert.equal(save.ticket,start.id);assert.equal(start.revision,113);
          await view.evaluate(()=>{
            const m=qa.calls.find(c=>c.action==='start');
            Object.assign(qa.s,{epoch:2,running:true,status:'running',profileId:m.id,selected:qa.profiles[0].selected,
              port:17897,takeoverKey:'d'.repeat(32),proxyReview:{ready:true,local:false,port:0}});
            qa.update();qa.send({type:'clientResult',action:'start',requestId:m.requestId,id:m.id,ok:true,message:'模拟启动'});
          });
          await view.waitForFunction(()=>qa.calls.some(c=>c.action==='takeover'));
          const actions=await requests();assert.deepEqual(actions.map(m=>m.action),['commitImport','start','takeover']);
          assert.equal(actions[2].takeoverKey,'d'.repeat(32));
        }else{
          await view.waitForTimeout(140);
          assert.deepEqual((await requests()).map(m=>m.action),['commitImport']);
        }
        assert.deepEqual(view.errors,[]);
      }finally{await view.close()}
    }
    console.log('PASS first import explicit add-and-connect, save only, cancellation, stale ID, network and selection changes');

    const p=await open(b,{lease:'external',freeze:true,width:1310,height:790});
    const group=p.locator('.pm-tools-group'),toggle=p.locator('.pm-tools-trigger');
    assert.equal(await toggle.getAttribute('aria-expanded'),'false');
    assert.equal(await group.isVisible(),false);
    assert.equal(await p.locator('.pm-tabs > [data-act=activity] + [data-act=advanced]').count(),1);
    await shot(p,'every679');
    const repeats=await p.evaluate(async()=>{
      let repeated=0;
      const observer=new MutationObserver(rows=>{
        for(const r of rows)if(r.target.getAttribute(r.attributeName)===r.oldValue)repeated++;
      });
      for(const el of document.querySelectorAll('.pm-tabs,.pm-caption,.pm-segments,.pm-connect-sheet')){
        observer.observe(el,{attributes:true,attributeOldValue:true,subtree:true,
          attributeFilter:['title','aria-label','aria-expanded','aria-current','aria-pressed','aria-checked','aria-busy','data-tone','data-running','data-armed']});
      }
      for(let i=0;i<6;i++){qa.update();await new Promise(r=>setTimeout(r,20))}
      observer.disconnect();return repeated;
    });
    assert.equal(repeats,0,'unchanged sessions should not rewrite navigation and connection attributes');
    await toggle.focus();await p.keyboard.press('Enter');
    await group.waitFor();await shot(p,'tools679');
    assert.equal(await group.locator('button').count(),3);
    await p.reload();await group.waitFor();
    await toggle.click();await p.keyboard.press('Control+6');
    await p.locator('.pm-window[data-page=hub]').waitFor();
    const tray=page=>p.evaluate(page=>{
      qa.send({type:'windowState',compact:false,hidden:false,localCheck:true});
      qa.send({type:'clientNavigate',page});
    },page);
    await tray('home');
    await p.locator('.pm-window[data-page=home]').waitFor();
    await tray('quick');
    await p.locator('.pm-command:focus').waitFor();
    await p.locator('.pm-command').fill('Tokyo');
    await tray('home');
    assert.equal(await p.locator('.pm-command').inputValue(),'Tokyo');
    await p.keyboard.press('Escape');
    await click(p,'connectOptions');await tray('quick');
    assert.equal(await p.locator('.pm-connect-sheet[open]').count(),1);
    assert.equal(await p.locator('.pm-switcher:visible').count(),0);
    await p.keyboard.press('Escape');
    await click(p,'theme');await shot(p,'every679night',650);
    await readonly(p);await p.close();
    console.log('PASS navigation preference, professional placement, tray navigation and active dialog guards');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
