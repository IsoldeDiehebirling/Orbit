'use strict';
// Synthetic controller only. No app, proxy, user storage or external URLs.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {chromium} = require('../build/qa/node_modules/playwright-core');
const orbit = path.resolve(__dirname,'..');
const read = name => fs.readFileSync(path.join(orbit,'web',name),'utf8');
const out = path.join(orbit,'build','connectionsqa');
fs.mkdirSync(out,{recursive:true});

function fixture() {
  const root = document.getElementById('connectionsPage');
  const qa = window.qa = {requests:[],posts:[],state:{running:false,status:'stopped',profileId:'test-1',port:7400}};
  window.chrome = window.chrome || {};
  Object.defineProperty(window.chrome,'webview',{value:{postMessage:msg => qa.posts.push(msg)}});
  const panel = qa.panel = new OrbitConnections(root,{request:(...args) => {
    qa.requests.push(args);
    if (qa.fail) throw new Error('private.fixture.invalid');
  }});
  qa.update = patch => panel.update(Object.assign(qa.state,patch));
  qa.show = visible => {
    root.hidden = !visible;
    panel.setVisible(visible);
  };
  qa.rows = [
    ['chrome.exe','images.fixture.invalid','香港 01','TCP','DomainSuffix',344064,32768,59000],
    ['Code.exe','docs.fixture.invalid','新加坡 02','TCP','Domain',8126464,9216,1621000],
    ['chrome.exe','stream.fixture.invalid','美国 03','UDP','Match',12582912,2097152,3874000],
    ['WeChat.exe','192.0.2.9','直连','TCP','GeoIP',1258490,82000,213000],
    ['msedge.exe','search.fixture.invalid','台湾 01','UDP','Domain',4516000,2800000,502000],
    ['OneDrive.exe','files.fixture.invalid','美国 03','TCP','Match',3600000,4718600,103000],
    ['chrome.exe','cache.fixture.invalid','香港 01','TCP','Domain',0,0,800],
    ['Music.exe','media.fixture.invalid','直连','UDP','GeoIP',2048000,89000,62000],
    ['Code.exe','dev.fixture.invalid','日本 02','TCP','DomainSuffix',786432,16384,102000],
    ['Game.exe','game.fixture.invalid','新加坡 02','UDP','Match',2089944,1514892,722000],
    ['Teams.exe','chat.fixture.invalid','日本 02','UDP','Match',3066880,55555,197000],
    ['Terminal.exe','term.fixture.invalid','香港 01','TCP','DomainSuffix',358480,118904,274000],
    ['','[2001:db8::1]','直连','TCP','IPCIDR',9200,129,3000],
    ['chrome.exe','status.fixture.invalid','直连','TCP','Match',166756,35844,49000]
  ].map(([app,host,chain,network,rule,down,up,ms]) => ({app,host,chain,network,rule,down,up,started:Date.now()-ms}));
  qa.rows[0].ruleLine = 1;
  qa.rows[1].ruleLine = 512;
  qa.rows[2].ruleLine = 88; // Unsupported Match, even with an in-range value.
  qa.rows[8].ruleLine = 493;
  qa.rows[11].ruleLine = 37;
  qa.send = (rows = qa.rows, error = '') => panel.accept(rows,error);
  qa.update({});
}

(async () => {
  const browser = await chromium.launch({headless:true,executablePath:process.env.ORBIT_CHROME ||
    'C:/Program Files/Google/Chrome/Application/chrome.exe', args:['--disable-background-networking']});
  try {
    const page = await browser.newPage({viewport:{width:1272,height:836},offline:true,timezoneId:'Asia/Shanghai'});
    const issues = [];
    page.setDefaultTimeout(4000);
    page.on('pageerror', e => issues.push(e.message));
    await page.route('**/*', r => { issues.push('Unexpected request ' + r.request().url()); return r.abort(); });
    const time = new Date('2026-12-26T14:06:10+08:00');
    await page.clock.install({time});
    await page.clock.pauseAt(new Date(time.getTime()+1500));
    const html = read('index.html');
    const css = ['style.css','panels.css','mini.css','analytics.css','atlas.css','deep.css','compare.css','focus.css','connections.css','client.css']
      .filter(file => fs.existsSync(path.join(orbit,'web',file))).map(read).join('\n');
    const icons = html.match(/<svg[^>]+class="symbols"[\s\S]*?<\/svg>/)[0];
    let top = html.match(/<header id="top"[\s\S]*?<\/header>/)[0].replace('class="active"','');
    top = top.includes('id="connectionsNav"') ? top.replace('id="connectionsNav"','id="connectionsNav" class="active"') :
      top.replace('<button id="analyticsNav"','<button class="active">连接</button><button id="analyticsNav"');
    const bottom = html.match(/<footer id="bottom"[\s\S]*?<\/footer>/)[0];
    await page.setContent('<!doctype html><html lang="zh-CN"><meta charset="utf-8"><style>' + css +
      '</style><body>' + icons + '<div id="shell">' + top + '<div></div><section id="connectionsPage" hidden></section>' +
      bottom + '</div></body></html>');
    await page.addScriptTag({content:read('connections.js')});
    await page.evaluate(fixture);
    const root = page.locator('#connectionsPage'), find = sel => root.locator(sel);
    const shot = name => page.screenshot({path:path.join(out,name + '.png'),animations:'disabled'});
    const click = sel => find(sel).click();
    const update = patch => page.evaluate(p => qa.update(p),patch);
    const show = visible => page.evaluate(v => qa.show(v),visible);
    const requests = () => page.evaluate(() => qa.requests.length);
    const send = () => page.evaluate(() => qa.send());
    const count = () => find('tbody tr').count();
    const containsAddress = () => root.evaluate(e => /fixture\.invalid|192\.0\.2\.|2001:db8|private-host/i.test(e.outerHTML));
    const totals = () => find('.cn-value').allTextContents();
    const message = () => find('.cn-empty h3').textContent();
    const dialog = find('dialog.cn-detail');
    const isOpen = () => dialog.evaluate(el => el.open);
    const detailCleared = async () => {
      assert.equal(await isOpen(),false);
      assert.equal(await dialog.evaluate(el => el.childElementCount),0);
    };
    const detailLayout = async label => {
      const pass = await dialog.evaluate(el => {
        const rect = el.getBoundingClientRect(), body = el.querySelector('.cn-detail-body');
        return rect.top >= 0 && rect.left >= 0 && rect.right <= innerWidth && rect.bottom <= innerHeight &&
          el.scrollHeight <= el.clientHeight + 1 && body.scrollWidth <= body.clientWidth + 1 &&
          body.scrollHeight <= body.clientHeight + 1;
      });
      assert(pass,label + ' detail clipped');
    };
    const hasNoData = async () => {
      assert.equal(await count(),0);
      assert.equal(await find('input').inputValue(),'');
      assert.equal(await containsAddress(),false);
      assert.equal(await find('select option').count(),4);
      assert.equal(await page.evaluate(() => qa.panel.rows.length),0);
      assert.equal(await page.evaluate(() => qa.panel.displayed.length),0);
      assert.equal(await find('.cn-show').getAttribute('aria-pressed'),'false');
      await detailCleared();
    };
    const layout = async label => {
      const failures = await root.evaluate(el => {
        const selectors = ['.cn-head','.cn-totals','.cn-stat','.cn-tools','.cn-panel','.cn-note','.cn-scroll','.cn-value',
          '.cn-head button','th','th button','td:nth-child(n+6) .cn-text'];
        const nodes = [el,...el.querySelectorAll(selectors.join(','))];
        return nodes.filter(n => n.clientWidth && n.scrollWidth > n.clientWidth + 2 ||
          !n.classList.contains('cn-scroll') && n.clientHeight && n.scrollHeight > n.clientHeight + 2)
          .map(n => [n.tagName,n.className,n.clientWidth,n.scrollWidth,n.clientHeight,n.scrollHeight,n.textContent.slice(0,30)]);
      });
      assert.deepEqual(failures,[],label + ': ' + JSON.stringify(failures.slice(0,6)));
      const cut = await find('.cn-scroll').evaluate(el => {
        const end = el.getBoundingClientRect().bottom - 1;
        return Array.from(el.querySelectorAll('tbody tr'),r => r.getBoundingClientRect())
          .filter(r => r.top < end-1 && r.bottom > end+1).length;
      });
      assert.equal(cut,0,label + ' clipped the last visible row');
    };
    const running = {running:true,status:'running'};
    await update(running);
    await page.clock.runFor(6500);
    assert.equal(await requests(),0);
    await update({running:false,status:'stopped'});
    await show(true);
    assert.match(await message(),/尚未启动/);
    await page.keyboard.press('F5');
    await shot('stopped');
    await update({status:'starting'});
    assert.match(await message(),/正在启动/);
    await page.clock.runFor(3000);
    assert.equal(await requests(),0);
    await update(running);
    await update({selected:'香港 01',mode:'rule'});
    await show(true);
    assert.equal(await requests(),1);
    await send();
    assert.equal(await count(),14);
    assert.equal(await containsAddress(),false);
    assert.equal(await find('tbody tr:first-child td.cn-col-chain').innerText(),'美国 03');
    assert.equal(await find('th.cn-col-total').getAttribute('aria-sort'),'descending');
    assert.deepEqual((await totals()).slice(0,2),['14条','9个']);
    await page.clock.runFor(2999);
    assert.equal(await requests(),1);
    await page.clock.runFor(1);
    assert.equal(await requests(),2);
    await page.clock.runFor(3000);
    assert.equal(await requests(),2,'no overlapping requests');
    await send();
    for (const [w,h,theme] of [[922,560,'midnight'],[922,560,'glacier'],[1272,836,'midnight'],[1272,836,'glacier'],
      [1440,900,'tactical'],[1650,930,'space'],[1920,1080,'aurora']]) {
      await page.setViewportSize({width:w,height:h});
      await page.emulateMedia({colorScheme:theme === 'glacier' ? 'light' : 'dark'});
      await page.evaluate(t => document.documentElement.dataset.theme = document.body.dataset.theme = t,theme);
      await shot(theme + '-' + w);
      await layout(theme + '-' + w);
    }
    await page.setViewportSize({width:1272,height:836});
    await page.evaluate(() => document.documentElement.dataset.theme = document.body.dataset.theme = 'midnight');
    await click('.cn-pause');
    await page.clock.runFor(12500);
    assert.equal(await requests(),2);
    assert.equal(await find('.cn-why[tabindex="0"]').count(),1);
    await click('tbody tr:first-child td.cn-col-app');
    assert(await isOpen());
    assert.match(await dialog.innerText(),/抓取于/);
    assert.equal(await find('.cn-actual').innerText(),'美国 03');
    assert.equal(await find('.cn-selection').innerText(),'香港 01');
    assert.equal(await find('.cn-mode').innerText(),'规则模式');
    assert.match(await find('.cn-meaning').innerText(),/无条件匹配/);
    assert.equal(await find('.cn-line').count(),0);
    assert.match(await find('.cn-source').innerText(),/仅有规则类型/);
    assert.equal(await containsAddress(),false);
    for (const [w,h,theme] of [[922,560,'midnight'],[922,560,'glacier'],[1272,836,'midnight'],
      [1272,836,'glacier'],[1440,900,'tactical'],[1650,930,'space'],[1920,1080,'aurora']]) {
      await page.setViewportSize({width:w,height:h});
      await page.emulateMedia({colorScheme:theme === 'glacier' ? 'light' : 'dark'});
      await page.evaluate(t => document.documentElement.dataset.theme = document.body.dataset.theme = t,theme);
      await shot('detail-' + theme + '-' + w);
      await detailLayout(theme + '-' + w);
    }
    await page.setViewportSize({width:1272,height:836});
    await page.evaluate(() => document.documentElement.dataset.theme = document.body.dataset.theme = 'midnight');
    const stamp = await dialog.locator('time').innerText();
    await update({mode:'direct',selected:'日本 02'});
    assert.equal(await find('.cn-actual').innerText(),'美国 03');
    assert.equal(await find('.cn-selection').innerText(),'日本 02');
    assert.equal(await find('.cn-mode').innerText(),'直连模式');
    assert.equal(await dialog.locator('time').innerText(),stamp);
    await page.keyboard.press('F5');
    await page.keyboard.press('Escape');
    await detailCleared();
    assert.equal(await find('tbody tr:first-child .cn-why:focus').count(),1);
    await page.keyboard.press('ArrowDown');
    await page.keyboard.press('Enter');
    assert.equal(await find('.cn-actual').innerText(),'美国 03');
    assert.match(await dialog.innerText(),/OneDrive\.exe/);
    await click('.cn-close');
    await page.keyboard.press('End');
    await page.keyboard.press('Space');
    assert.match(await dialog.innerText(),/0 B/);
    await page.mouse.click(12,12);
    await detailCleared();
    await page.keyboard.press('Home');
    assert.equal(await find('tbody tr:first-child .cn-why:focus').count(),1);
    assert.equal(await requests(),2,'detail closing preserves a manual pause');
    await update({mode:'rule',selected:'香港 01'});
    await click('.cn-reload');
    assert.equal(await requests(),3);
    await send();
    await page.clock.runFor(6500);
    assert.equal(await requests(),3);
    await page.keyboard.press('Control+f');
    assert.equal(await find('input:focus').count(),1);
    await find('input').fill('stream.fixture');
    assert.match(await message(),/未找到/);
    await click('.cn-show');
    assert.equal(await count(),1);
    assert.deepEqual(await totals(),['1条','1个','12.0MB','2.00MB']);
    await click('th.cn-col-host button');
    await shot('revealed-match');
    await click('td.cn-col-host');
    assert.match(await dialog.innerText(),/stream\.fixture\.invalid/);
    await page.keyboard.press('Escape');
    await detailCleared();
    await click('.cn-show');
    assert.equal(await find('input').inputValue(),'');
    await find('input').focus();
    await page.keyboard.press('Control+z');
    assert.equal(await find('input').inputValue(),'');
    await find('.cn-show').focus();
    assert.equal(await containsAddress(),false);
    assert.equal(await count(),14);
    assert.equal(await find('th.cn-col-total').getAttribute('aria-sort'),'descending');
    await page.keyboard.press('/');
    await page.keyboard.type('chrome tcp');
    assert.equal(await count(),3);
    await page.keyboard.press('Escape');
    assert.equal(await count(),14);
    await find('select').first().selectOption('chrome.exe');
    await find('select').nth(1).selectOption('UDP');
    assert.equal(await count(),1);
    assert.deepEqual(await totals(),['1条','1个','12.0MB','2.00MB']);
    await shot('filtered');
    await click('.cn-reset');
    assert.equal(await count(),14);
    await find('select').nth(2).selectOption('香港 01');
    assert.equal(await count(),3);
    await find('select').nth(3).selectOption('DomainSuffix');
    assert.equal(await count(),2);
    await click('tbody tr:first-child td.cn-col-rule');
    assert.match(await find('.cn-meaning').innerText(),/后缀/);
    assert.equal(await containsAddress(),false);
    assert.equal(await find('.cn-line').innerText(),'已生效规则 · 第 37 行');
    assert.match(await find('.cn-source').innerText(),/连接建立时已加载的版本，编辑中的规则可能不同/);
    for (const [w,h,theme] of [[922,560,'midnight'],[922,560,'glacier'],[1272,836,'midnight'],
      [1272,836,'glacier'],[1440,900,'tactical'],[1650,930,'space'],[1920,1080,'aurora']]) {
      await page.setViewportSize({width:w,height:h});
      await page.emulateMedia({colorScheme:theme === 'glacier' ? 'light' : 'dark'});
      await page.evaluate(t => document.documentElement.dataset.theme = document.body.dataset.theme = t,theme);
      await shot('rule-line-' + theme + '-' + w);
      await detailLayout('rule-line-' + theme + '-' + w);
    }
    await page.setViewportSize({width:1272,height:836});
    await page.evaluate(() => document.documentElement.dataset.theme = document.body.dataset.theme = 'midnight');
    await update({mode:'global',selected:'Europe · London'});
    assert.equal(await find('.cn-line').innerText(),'已生效规则 · 第 37 行');
    assert.equal(await find('.cn-actual').innerText(),'香港 01');
    await update({mode:'rule',selected:'香港 01'});
    await click('.cn-close');
    await page.keyboard.press('ArrowDown');
    await page.keyboard.press('Enter');
    assert.equal(await find('.cn-line').innerText(),'已生效规则 · 第 1 行');
    await click('.cn-close');
    await click('.cn-show');
    await click('th.cn-col-app button');
    await click('.cn-shield');
    assert.equal(await count(),14);
    assert.equal(await find('select:visible').count(),2);
    assert(await find('.cn-show').isDisabled());
    assert.equal(await containsAddress(),false);
    assert.equal(await root.evaluate(el => /美国 03|香港 01|chrome\.exe|OneDrive\.exe/.test(el.outerHTML)),false);
    assert.equal(await find('th.cn-col-total').getAttribute('aria-sort'),'descending');
    await find('input').fill('chrome');
    assert.equal(await count(),0);
    await find('input').fill('DomainSuffix');
    await click('tbody tr:first-child');
    assert.equal(await find('.cn-line').count(),0);
    assert.match(await find('.cn-source').innerText(),/隐私模式/);
    assert.equal(await dialog.evaluate(el => /493|已生效规则|cn-applied|ruleLine/.test(el.outerHTML)),false);
    assert.equal(await containsAddress(),false);
    await shot('rule-line-private');
    await click('.cn-close');
    await find('input').fill('udp match');
    assert.equal(await count(),3);
    await shot('private');
    await click('tbody tr:first-child td.cn-col-chain button');
    assert.equal(await find('.cn-actual').innerText(),'已隐藏');
    assert.equal(await find('.cn-selection').innerText(),'已隐藏');
    assert.equal(await containsAddress(),false);
    assert.equal(await root.evaluate(el => /美国 03|香港 01|chrome\.exe|OneDrive\.exe/.test(el.outerHTML)),false);
    await shot('detail-private');
    await click('.cn-close');
    await click('.cn-shield');
    assert.equal(await count(),14);
    assert.equal(await containsAddress(),false);
    await find('input').fill('code.exe 新加坡');
    assert.equal(await count(),1);
    await click('tbody tr:first-child');
    assert.equal(await find('.cn-rule-name').innerText(),'Domain');
    assert.equal(await find('.cn-line').innerText(),'已生效规则 · 第 512 行');
    await shot('rule-line-domain');
    await click('.cn-close');
    await click('.cn-reset');
    await find('th.cn-col-up button').focus();
    await page.keyboard.press('Enter');
    assert.equal(await find('tbody tr:first-child td.cn-col-app .cn-text').innerText(),'OneDrive.exe');
    await page.keyboard.press('Space');
    assert.equal(await find('tbody tr:first-child td.cn-col-up').innerText(),'0 B');
    await page.keyboard.press('F5');
    assert.equal(await requests(),4);
    await page.evaluate(() => qa.send([]));
    assert.match(await message(),/暂无活动/);
    assert.deepEqual(await totals(),['0条','0个','0B','0B']);
    await shot('empty');
    await click('.cn-pause');
    await page.evaluate(() => qa.send(qa.rows,'private-host.fixture.invalid'));
    assert.match(await message(),/无法读取/);
    await hasNoData();
    await shot('error');
    await page.clock.runFor(3000);
    await send();
    await page.clock.runFor(3000);
    const atOpen = await requests();
    await click('tbody tr:first-child td.cn-col-app');
    const frozen = await dialog.innerText();
    await page.evaluate(() => qa.send([]));
    await page.clock.runFor(12000);
    assert.equal(await dialog.innerText(),frozen);
    assert.equal(await requests(),atOpen,'freeze an in-flight snapshot while reading');
    await page.keyboard.press('Escape');
    assert.equal(await requests(),atOpen+1,'resume only if not manually paused');
    await send();
    await click('.cn-show');
    await find('input').fill('fixture.invalid');
    await page.clock.runFor(3000);
    await click('tbody tr:first-child');
    await show(false);
    await send();
    await hasNoData();
    const before = await requests();
    await page.clock.runFor(12500);
    assert.equal(await requests(),before);
    await show(true);
    await send();
    assert.equal(await count(),14);
    await click('.cn-show');
    await click('tbody tr:first-child');
    await update({profileId:'test-2'});
    await hasNoData();
    await send();
    assert.equal(await count(),14);
    await click('.cn-shield');
    await show(false);
    await hasNoData();
    await show(true);
    await send();
    assert.equal(await find('.cn-shield').getAttribute('aria-pressed'),'true');
    assert.equal(await root.evaluate(el => /美国 03|香港 01|chrome\.exe|OneDrive\.exe/.test(el.outerHTML)),false);
    await click('.cn-shield');
    await page.clock.runFor(3000);
    await page.evaluate(() => qa.send([{...qa.rows[0],host:'已隐藏',app:'未知应用',started:0,chain:'—',rule:'CUSTOM-X'}]));
    assert(await find('.cn-show').isDisabled());
    assert.equal((await totals())[1],'0个');
    assert.equal(await find('td.cn-col-age').textContent(),'—');
    await click('tbody tr:first-child');
    assert.match(await find('.cn-meaning').innerText(),/暂无说明/);
    assert.equal(await find('.cn-actual').innerText(),'内核未报告链路');
    await click('.cn-close');
    await page.evaluate(() => qa.send([{...qa.rows[0],host:'已隐藏',app:'未知应用',started:0}]));
    await page.clock.runFor(3000);
    await click('.cn-pause');
    await send();
    assert.equal(await count(),1,'pause invalidates in-flight responses');
    await click('tbody tr:first-child');
    await update({running:false,status:'stopped'});
    await send();
    await hasNoData();
    await update(running);
    await page.clock.runFor(9100);
    assert.match(await message(),/无法读取/);
    await page.clock.runFor(2900);
    await page.evaluate(() => qa.send(Array.from({length:254},(_,i) => ({
      ...qa.rows[0], app:'C:\\fixtures\\' + i + '.exe', host:'private-host.fixture.invalid',
      rule:'Domain(private-host.fixture.invalid)', chain:'<svg onload="throw 42">', down:i, up:0
    }))));
    assert.equal(await count(),250);
    assert.equal(await containsAddress(),false);
    assert.equal(await find('tbody svg').count(),0);
    assert.equal(await find('tbody tr:first-child td.cn-col-app .cn-text').innerText(),'253.exe');
    assert.equal(await find('tbody tr:last-child td.cn-col-app .cn-text').innerText(),'4.exe');
    await click('tbody tr:first-child td.cn-col-chain');
    assert.match(await dialog.innerText(),/250 条，未列出不代表已断开/);
    assert.match(await dialog.innerText(),/内核未|无法确认匹配方式/);
    assert.equal(await dialog.locator('svg[onload],img,script').count(),0);
    assert.equal(await containsAddress(),false);
    await update({epoch:2});
    await hasNoData();
    await page.setViewportSize({width:922,height:560});
    await page.evaluate(() => qa.send([{...qa.rows[0],host:'a'.repeat(234)+'.fixture.invalid',
      chain:'ORBIT → ' + '节点'.repeat(146), app:'X'.repeat(96) + '.exe', rule:'IP-CIDR'}]));
    await update({selected:'a'.repeat(234)+'.fixture.invalid',mode:'global'});
    await click('tbody tr:first-child td.cn-col-app');
    assert.equal(await find('.cn-selection').innerText(),'已隐藏');
    assert.equal(await containsAddress(),false);
    assert.match(await find('.cn-meaning').innerText(),/网段/);
    assert.equal(await find('.cn-line').count(),0);
    await click('.cn-close');
    await page.evaluate(() => qa.send([{...qa.rows[0],host:'a'.repeat(234)+'.fixture.invalid',
      chain:'ORBIT → ' + 'Mixed 中英链路 '.repeat(30), app:'X'.repeat(96)+'.exe',rule:'DomainSuffix',ruleLine:512}]));
    await click('.cn-show');
    await click('tbody tr:first-child td.cn-col-app');
    const body = dialog.locator('.cn-detail-body');
    assert.equal(await find('.cn-line').innerText(),'已生效规则 · 第 512 行');
    assert(await body.evaluate(el => el.scrollHeight > el.clientHeight && el.scrollWidth <= el.clientWidth+1));
    assert.equal(await body.getAttribute('tabindex'),'0');
    await page.keyboard.press('Tab');
    assert(await body.evaluate(el => document.activeElement === el));
    await shot('detail-long');
    await find('.cn-line').evaluate(el => el.scrollIntoView({block:'center',behavior:'instant'}));
    assert(await body.evaluate(el => el.scrollTop > 0));
    await shot('rule-line-scroll');
    await click('.cn-close');
    await click('.cn-show');
    await update({selected:'香港 01',mode:'rule'});
    await detailCleared();
    await page.setViewportSize({width:1272,height:836});
    await page.evaluate(() => qa.send(Array.from({length:250},() => qa.rows[0])));
    await find('.cn-scroll').evaluate(e => e.scrollTop = 380);
    await page.clock.runFor(3000);
    await page.evaluate(() => qa.send(Array.from({length:250},() => qa.rows[0])));
    assert.equal(await find('.cn-scroll').evaluate(e => e.scrollTop),380);
    await click('.cn-pause');
    await click('.cn-reload');
    const checks = await page.evaluate(() => {
      const invalid = [undefined,null,false,true,'8','1.0','<b>8</b>',[8],{line:8},-1,0,1.5,512.1,513,Infinity,NaN];
      const cases = [
        ...invalid.map(ruleLine => ({rule:'Domain',ruleLine})),
        ...['Match','GeoIP','DomainKeyword','DomainRegex','Domain--Suffix','Dom_ain','DOMAIN.','DomainSuffix\n',
          'DOMAIN','DOMAIN-SUFFIX','domain','domain_suffix','DomainSuffix ']
          .map(rule => ({rule,ruleLine:12})),
        {rule:'Domain',ruleLine:1},{rule:'DomainSuffix',ruleLine:512},{rule:'DomainSuffix',ruleLine:73}
      ];
      qa.send(cases.map((item,i) => ({...qa.rows[0],...item,down:100-i,up:0,rulePayload:'private-payload.invalid'})));
      const lines = Array.from(qa.panel.body.rows,row => {
        row.querySelector('.cn-why').click();
        const el = qa.panel.dialog.querySelector('.cn-line');
        const value = el ? el.textContent : null;
        if (qa.panel.dialog.outerHTML.includes('private-payload')) throw new Error('Displayed rule payload');
        qa.panel.closeDetail();
        return value;
      });
      return {lines,retained:qa.panel.rows.some(r => 'rulePayload' in r)};
    });
    assert.equal(checks.retained,false);
    assert.equal(checks.lines.length,32);
    assert(checks.lines.slice(0,-3).every(v => v === null));
    assert.deepEqual(checks.lines.slice(-3),['已生效规则 · 第 1 行','已生效规则 · 第 512 行','已生效规则 · 第 73 行']);
    await detailCleared();
    await page.evaluate(() => {qa.fail = true;});
    await click('.cn-pause');
    await page.clock.runFor(3000);
    assert.match(await message(),/无法读取/);
    await hasNoData();
    await show(false);
    assert(await page.evaluate(() => qa.requests.every(args => args.length === 0)));
    assert.deepEqual(await page.evaluate(() => qa.posts),[]);
    assert.deepEqual(issues,[]);
    console.log('Connections QA passed: offline polling, lifecycle, privacy, rule line validation, local details, filters, sorting, keyboard, 250-row cap, errors, five themes.');
  } finally { await browser.close(); }
})().catch(e => {console.error(e); process.exitCode = 1;});
