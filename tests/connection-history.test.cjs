'use strict';
const {launch,open,click,assert}=require('./prism-host.cjs');
(async()=>{
  const b=await launch();
  try{
    for(const [width,height,dark] of [[1152,740,true],[820,535,false]]){
      const p=await open(b,{freeze:true,width,height,dark});
      const send=d=>p.evaluate(data=>qa.send({type:'privacy73',data}),d);
      const at=k=>p.locator('[data-pv="'+k+'"]');
      const items=Array.from({length:80},(_,i)=>({time:Date.now()-i*65000,
        title:i===0?'Windows 正在使用其他代理':i%2?'多次代理连接未成功':'已有新的代理连接成功',
        body:i===0?'星轨没有接管系统代理，其他代理的连接情况需在对应应用中查看。':'一分钟内出现多次代理连接失败。单个网站异常也可能触发这条记录。'}));
      const data={messages:[],apps:[],incidents:items,incidentMemory:false};
      if(width>1024){await send(data);await click(p,'inbox')}
      else await p.evaluate(data=>qa.send({type:'privacy73',data,page:'inbox'}),data);
      await p.waitForTimeout(375);
      assert.equal(await at('networkHistory').count(),1);
      await at('networkHistory').click();
      assert.equal(await p.locator('.cm-event').count(),4);
      assert.equal(await at('clear').isDisabled(),true);
      assert.match(await p.locator('.cm-event time').first().textContent(),/\d\d:\d\d:\d\d/);
      assert(!await p.locator('.pv-view').evaluate(s=>s.scrollWidth>s.clientWidth+1));
      assert.equal(await p.locator('.pv-message').count(),0);
      await p.waitForTimeout(400);
      await p.screenshot({path:'build/qa/cm-events-'+width+'.png'});
      await at('moreNetwork').click();
      assert.equal(await p.locator('.cm-event').count(),80);
      await send({...data,incidentMemory:true});
      assert.match(await p.locator('.cm-caption').innerText(),/本次运行/);
      assert.equal(await p.locator('.cm-event').count(),80);
      await at('moreNetwork').click();
      await at('clearNetwork').click();
      assert.deepEqual(await p.evaluate(()=>qa.calls.filter(m=>m.type==='privacy73').at(-1)),{action:'clearNetwork',type:'privacy73',id:''});
      assert.equal(await p.locator('.cm-event').count(),4);
      await send({...data,incidents:[]});
      assert(await at('clearNetwork').isDisabled());
      assert.equal(await p.locator('.cm-event').count(),0);
      await send({...data,incidents:[{...items[0],title:'<img src=x onerror=0>'}]});
      assert.equal(await p.locator('.cm-event img').count(),0);
      await at('filter-all').click();
      await send({messages:[],apps:[]});
      assert.equal(await at('networkHistory').count(),0);
      await p.close();
    }
    console.log('PASS Connection history UI (2 widths, native confirmation, offline, legacy)');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
