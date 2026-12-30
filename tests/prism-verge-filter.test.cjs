'use strict';
// Pinned upstream differential checks plus Orbit's real UI and synthetic bridge.
const {launch,open,click,assert,fs,path}=require('./prism-host.cjs');
const {createHash}=require('node:crypto');
const {stripTypeScriptTypes}=require('node:module');
const vm=require('node:vm');
const root=path.resolve(__dirname,'..');
const web=process.env.ORBIT_WEB||path.join(root,'web');
const production=fs.readFileSync(path.join(web,'prism-verge-filter.js'),'utf8');
const sources=['vendor/clash-verge-rev-2.6.0','build/upstream51/clash-verge-rev'];
function upstream(file,sha){
  const copies=sources.map(dir=>path.join(root,dir,'src',file)).filter(name=>fs.existsSync(name));
  assert.ok(copies.length,'Missing pinned Clash Verge Rev source '+file);
  let code;
  for(const filePath of copies){
    code=fs.readFileSync(filePath,'utf8').replace(/\r\n/g,'\n');
    assert.equal(createHash('sha256').update(code).digest('hex'),sha,'Unexpected upstream '+file);
  }
  // Only the pinned code above is evaluated. Replace the upstream data
  // services with the same row fixtures, without importing the React app.
  return stripTypeScriptTypes(code).replace(/^import .*$/gm,'').replace(/^export /gm,'');
}
function compare(){
  const delay=upstream('utils/delay.ts','6a3140ed98d16ca13ba128866aea6e2f3ab425dda5e16e01317c242db3985e85');
  const filter=upstream('components/proxy/use-filter-sort.ts','0997f5beebc6dc06fc2f8f7bd6ea5a6cb14f08072c93998a7c54e2d4c77d9beb');
  const ref=vm.runInNewContext(delay+'\n'+filter+'\n;({classifyDelay,compareByDelay,filterSort})',{
    delayManager:{getDelayFix:m=>m.ms},memberDetails:m=>({type:m.protocol}),
    compileStringMatcher:()=>{throw Error('Only compare structured filters here')}
  });
  assert.doesNotMatch(production,/\b(?:RegExp|eval|Function|require|import)\s*\(/);
  const api=vm.runInNewContext(production+'\nwindow.PrismVergeFilter',{window:{}});
  const values=[-3,-2,-1,0,1,30,30,150,300,2999,3000,3500,9999,10000,65535,1e5,1e5+1,Infinity,NaN,undefined];
  const rows=values.map((ms,i)=>({ms,name:'Node '+i,protocol:['VLESS','Trojan','VMess'][i%3]}));
  rows.push(rows[5]);
  const original=rows.slice();
  const occurrences=items=>items.map(member=>({member}));
  const list=occurrences(rows);
  let checks=0;
  for(const timeout of [undefined,20,0,3000,10000,65536,NaN]){
    for(const a of values){
      assert.equal(api.classifyDelay(a,timeout),ref.classifyDelay(a,timeout));checks++;
      for(const b of values){
        assert.equal(api.compareByDelay(a,b,timeout),ref.compareByDelay(a,b,timeout));checks++;
      }
    }
    let reads=0;
    const sorted=api.sortProxies(rows,1,timeout,r=>{reads++;return r.ms});
    const expected=ref.filterSort(list,'fixture','',1,timeout);
    assert.equal(reads,rows.length);
    assert.equal(sorted.length,expected.length);
    sorted.forEach((item,i)=>assert.equal(item,expected[i].member));
    assert.deepEqual(rows,original);checks++;
  }
  const measured=rows.filter(r=>Number.isFinite(r.ms)&&r.ms>0);
  for(const token of ['delay<150','delay>300','dElaY=150','delay=error','type=vlEss','TYPE=trojan','type=vmess']){
    const actual=measured.filter(api.compile(token).test);
    const expected=ref.filterSort(occurrences(measured),'fixture',token,0);
    assert.deepEqual(actual,Array.from(expected,x=>x.member),token);checks++;
  }
  // Orbit's 4/5 second probes can finish successfully after 3000 ms.
  const local=[{ms:0},{ms:null},{ms:3500},{ms:149},{ms:150},{ms:-2}];
  assert.deepEqual(local.filter(api.compile('delay=timeout').test),[local[0]]);
  assert.deepEqual(local.filter(api.compile('delay<150').test),local.slice(3,5));
  assert.deepEqual(local.filter(api.compile('delay>300').test),[local[2]]);
  const mixed=api.compile('家庭 线路 ＴＹＰＥ＝ＶＬＥＳＳ delay>100 delay<150 us03');
  assert.equal(mixed.plain,'家庭 线路 us03');
  assert.ok(mixed.test({protocol:'VLESS',ms:150}));
  assert.ok(!mixed.test({protocol:'VLESS',ms:151}));
  for(const token of ['(a+)+$','prefixdelay<150','delay>timeout','delay<100x','delay<','type=']){
    assert.equal(api.compile(token).test,null,token);
  }
  assert.ok(!api.compile('type=(a+)+$').test({protocol:'VLESS'}));
  console.log('PASS',checks,'upstream comparisons, explicit Orbit timeout and literal search rules');
}
async function ui(browser){
  const p=await open(browser,{freeze:true,count:101,write:true,timeout:6500});
  try{
    await p.evaluate(()=>{
      qa.tick(1000);
      [150,150,0,3500,300,55,-1,165].forEach((delay,i)=>qa.rows[0][i].delay=delay);
      qa.snap();
    });
    const quick=p.locator('.pm-command'),field=p.getByRole('searchbox',{name:'筛选线路'});
    const lines=p.locator('.pm-lineitem'),matches=p.locator('.pm-keymatch');
    const names=()=>lines.locator('b').allTextContents();
    const saved=()=>p.locator('.pm-favorite[data-pinned] b').allTextContents();
    const pins=await saved();
    await click(p,'quick');
    assert.match(await quick.getAttribute('aria-description'),/delay=timeout/);
    await quick.fill('家庭 线路 us03');assert.equal(await matches.count(),1);
    await quick.fill('jp02');assert.match(await matches.first().textContent(),/日本/);
    await quick.fill('delay>');assert.match(await p.locator('.pm-keyempty').innerText(),/delay>300/);
    await quick.fill('香港 type=VLESS delay<150');
    assert.equal(await matches.count(),1);assert.match(await matches.first().textContent(),/香港/);
    assert.match(await p.locator('.pm-keycount').innerText(),/≤ 150 ms/);
    await quick.fill('type=vless delay<150');
    assert.equal(await matches.count(),2);
    await quick.press('ArrowDown');
    const selected=p.locator('.pm-keymatch[aria-selected="true"]');
    assert.match(await selected.innerText(),/香港/);
    assert.equal(await quick.getAttribute('aria-activedescendant'),await selected.getAttribute('id'));
    await quick.press('Enter');await p.locator('#clientDialog[open]').waitFor();
    assert.ok(!await p.evaluate(()=>qa.calls.some(m=>m.action==='pick')));
    await p.keyboard.press('Escape');await p.locator('#clientDialog').waitFor({state:'hidden'});
    await click(p,'quick');await quick.fill('type=vless delay<150');await click(p,'showAllQuick');
    assert.equal(await field.inputValue(),'type=vless delay<150');
    assert.match(await field.getAttribute('title'),/delay>300/);
    assert.deepEqual(await names(),['美国 03','香港 01']);
    await click(p,'routes');await field.fill('delay=timeout');
    assert.deepEqual(await names(),['日本 02']);
    assert.match(await p.locator('.pm-listtop span').textContent(),/未测通/);
    assert.equal(await lines.locator('.pm-ping').textContent(),'未测通');
    await field.fill('delay>300 type=vless');assert.deepEqual(await names(),['新加坡 01']);
    assert.match(await p.locator('.pm-listtop span').textContent(),/≥ 300 ms/);
    assert.equal(await lines.locator('.pm-ping').textContent(),'3500 ms');
    await field.fill('家庭 delay=150');assert.equal(await lines.count(),0);
    await field.fill('delay<150');await p.click('.pm-sort');
    assert.deepEqual(await names(),['德国 03','美国 03','香港 01']);
    await p.click('[data-scope="saved"]');assert.deepEqual(await names(),['美国 03','香港 01']);
    await field.press('ArrowDown');await p.keyboard.press('End');
    assert.equal(await p.locator('.pm-lineitem:focus b').textContent(),'香港 01');
    await p.keyboard.press('Home');
    assert.equal(await p.locator('.pm-lineitem:focus b').textContent(),'美国 03');
    await p.click('[data-scope="all"]');
    await p.locator('.pm-listed').first().locator('.pm-line-star').click();
    await p.waitForFunction(()=>qa.profiles[0].pins.includes('[高级] 德国 03'));
    await p.click('[data-scope="saved"]');assert.deepEqual(await names(),['德国 03','美国 03','香港 01']);
    await p.locator('.pm-listed').first().locator('.pm-line-star').click();
    await p.waitForFunction(()=>!qa.profiles[0].pins.includes('[高级] 德国 03'));
    await p.click('[data-scope="all"]');await field.fill('type=shadowsocks');
    assert.ok(await p.locator('.pm-lineitem[aria-disabled=true]').count()>0);
    await p.click('[data-scope="available"]');
    assert.equal(await p.locator('.pm-lineitem[aria-disabled=true]').count(),0);
    await p.click('[data-scope="all"]');await field.fill('type=hysteria2');
    assert.ok(await lines.count()>0);
    await field.fill('type=(a+)+$');assert.equal(await lines.count(),0);
    await field.fill('<img src=bad>');assert.equal(await lines.count(),1);assert.equal(await p.locator('img[src=bad]').count(),0);
    await field.fill('');assert.deepEqual((await names()).slice(0,7),['德国 03','美国 03','香港 01','西雅图 02','法国 02','新加坡 01','日本 02']);
    await click(p,'home');assert.deepEqual(await saved(),pins);
    // The real client records failed single-site probes separately from
    // regional scores. Inject a response only for its own pending request.
    await click(p,'subs');await click(p,'profile');
    await p.locator('#profilesPage').waitFor();
    await p.locator('.cl-test[data-name="[高级] 美国 03"]').click();
    await p.evaluate(()=>{
      const request=qa.calls.findLast(m=>m.action==='nodeTest');
      qa.send({...request,type:'nodeTest',epoch:qa.s.epoch,delay:0,error:''});
    });
    await p.click('#overview');await click(p,'routes');await field.fill('delay=timeout');
    assert.deepEqual(await names(),['美国 03','日本 02']);
    await p.evaluate(()=>{qa.tick(600001);qa.update()});
    await p.waitForFunction(()=>document.querySelectorAll('.pm-lineitem').length===0);
    await field.fill('delay<150');assert.equal(await lines.count(),0);
    assert.deepEqual(p.errors,[]);
    console.log('PASS both search surfaces, ordering, scoped pinning, keyboard, no stale samples or cross-profile data');
    await p.route('**/prism-verge-filter.js*',r=>r.fulfill({contentType:'text/javascript',body:'void 0'}));
    await p.reload();
    await click(p,'quick');await quick.fill('家庭 线路 us03');
    assert.equal(await matches.count(),1);
    await quick.press('Escape');await click(p,'routes');await p.click('.pm-sort');
    assert.match(await lines.first().innerText(),/香港/);
    assert.deepEqual(p.errors,[]);
    console.log('PASS legacy search and sort when the filter module is unavailable');
  }finally{await p.close()}
}
(async()=>{
  compare();
  const browser=await launch();
  try{await ui(browser)}finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
