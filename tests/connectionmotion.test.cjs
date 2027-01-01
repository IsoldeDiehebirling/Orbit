'use strict';
// Deterministic offline fixture. No WebView bridge, external URL or profile.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {chromium} = require('../build/qa/node_modules/playwright-core');
const orbit = path.resolve(__dirname,'..');
const read = name => fs.readFileSync(path.join(orbit,'web',name),'utf8');
const out = path.join(orbit,'build','connectionmotion340');
fs.mkdirSync(out,{recursive:true});

async function run(browser,width,height,theme,reducedMotion) {
  const page = await browser.newPage({viewport:{width,height},offline:true,timezoneId:'Asia/Shanghai',
    colorScheme:theme === 'glacier' ? 'light' : 'dark',reducedMotion});
  const issues = [];
  page.setDefaultTimeout(4500);
  page.on('pageerror',e => issues.push(e.message));
  await page.route('**/*',r => { issues.push(r.request().url()); return r.abort(); });
  try {
    const time = new Date('2026-12-26T16:20:00+08:00');
    await page.clock.install({time});
    await page.clock.pauseAt(new Date(time.getTime()+1500));
    const html = read('index.html');
    // Inlining CSS must not activate stylesheets disabled with media="not all".
    const css = Array.from(html.matchAll(/<link\b(?![^>]*\bmedia\s*=\s*["']\s*not\s+all\s*["'])[^>]*\bhref="([\w.-]+\.css)(?:\?[^"]*)?"/gi),m => read(m[1])).join('\n');
    const icons = html.match(/<svg[^>]+class="symbols"[\s\S]*?<\/svg>/)[0];
    const top = html.match(/<header id="top"[\s\S]*?<\/header>/)[0].replace('class="active"','')
      .replace('id="connectionsNav"','id="connectionsNav" class="active"');
    const bottom = html.match(/<footer id="bottom"[\s\S]*?<\/footer>/)[0];
    await page.setContent('<!doctype html><html lang="zh-CN" data-theme="'+theme+'"><meta charset="utf-8">'+
      '<style>'+css+'</style><body data-theme="'+theme+'">'+icons+'<div id="shell">'+top+
      '<div></div><section id="connectionsPage"></section>'+bottom+'</div></body></html>');
    for (const script of ['motion.js','connections.js']) await page.addScriptTag({content:read(script)});
    await page.evaluate(() => {
      const root = document.getElementById('connectionsPage');
      const qa = window.qa = {requests:[],state:{running:true,status:'running',port:7500,profileId:'demo',
        epoch:1,mode:'rule',selected:'新加坡 02'}};
      qa.panel = new OrbitConnections(root,{request:(...args) => qa.requests.push(args)});
      // Record actual animations when created. Slow CI can outlast a 440 ms spin.
      qa.spins = [];
      const svg = qa.panel.reload.firstChild, animate = svg.animate.bind(svg);
      svg.animate = (...args) => {
        const animation = animate(...args);
        qa.spins.push(animation.effect.getTiming().iterations);
        return animation;
      };
      qa.show = value => { root.hidden = !value; qa.panel.setVisible(value); };
      qa.rows = Array.from({length:168},(_,i) => ({
        app:['Code.exe','chrome.exe','音乐.exe','Teams.exe','Terminal.exe','浏览器.exe'][i%6],
        host:'demo-'+i+'.fixture.invalid', chain:['新加坡 02','香港 01','直连','东京 03','首尔 02'][i%5],
        network:i%3 ? 'TCP':'UDP', rule:['DomainSuffix','Match','GeoIP','Domain'][i%4],ruleLine:27+i,
        down:(168-i)*197600,up:(168-i)*9123+(i%4)*16608,started:Date.now()-60000*(i+2),
        rulePayload:'never-retain.invalid'
      }));
      qa.next = [{...qa.rows[2],app:'incoming.exe',chain:'新链路',host:'next.fixture.invalid',down:1e9},...qa.rows];
      qa.panel.update(qa.state);
      qa.show(true);
      qa.panel.accept(qa.rows);
    });
    const find = s => page.locator('#connectionsPage '+s);
    const key = k => page.keyboard.press(k);
    const shot = label => page.screenshot({path:path.join(out,theme+'-'+label+'.png'),animations:'disabled'});
    const tick = ms => page.clock.runFor(ms);
    const calls = () => page.evaluate(() => qa.requests.length);
    const send = () => page.evaluate(() => qa.panel.accept(qa.next));
    const scroll = () => find('.cn-scroll').evaluate(el => [el.scrollTop,el.scrollLeft]);
    const focus = () => page.evaluate(() => document.activeElement.closest('tr')?.sectionRowIndex ?? -1);
    const first = () => find('tbody tr:first-child td.cn-col-app .cn-text').textContent();
    const status = () => find('.cn-status').innerText();
    const animations = () => page.evaluate(() => document.getAnimations().filter(a => a.playState === 'running').length);
    const noSecrets = () => page.evaluate(() => {
      const el = qa.panel.root;
      return !/fixture\.invalid|incoming\.exe|Code\.exe|新加坡|新链路|never-retain/.test(el.outerHTML) &&
        !el.querySelector('input').value;
    });
    const detail = find('dialog.cn-detail');
    const row = find('tbody tr:first-child td.cn-col-app');
    assert.equal(await calls(),1);
    await row.hover();
    await tick(800);
    assert.match(await status(),/每 3 秒/,'passing the pointer does not immediately flash a notice');
    await tick(8800);
    assert.equal(await calls(),1,'no new polls while pointing at a row');
    assert.equal(await status(),'暂缓更新');
    assert.match(await find('.cn-hold').innerText(),/移出列表/);
    await shot('hover');
    await page.mouse.move(10,10);
    assert.equal(await calls(),2,'one refresh after leaving');

    // The reply arrives precisely between pointerdown and click.
    await row.hover();
    await page.mouse.down();
    await key('F5');
    assert.equal(await calls(),2);
    await send();
    assert.equal(await first(),'Code.exe');
    assert.equal(await status(),'暂缓更新');
    assert(await page.evaluate(() => qa.panel.pending.data.every(r => !('rulePayload' in r))));
    await page.mouse.up();
    assert.match(await detail.innerText(),/Code\.exe/);
    assert.equal(await find('.cn-actual').innerText(),'新加坡 02');
    assert.equal(await page.evaluate(() => qa.panel.pending),null);
    await tick(6000);
    assert.equal(await calls(),2);
    await key('Escape');
    assert.equal(await focus(),0);
    await send();
    assert.equal(await first(),'Code.exe','the just-restored row cannot turn into the new top connection');
    await page.mouse.move(15,15);
    assert.equal(await first(),'incoming.exe');
    assert.equal(await calls(),3,'fresh in-flight result is reused');

    // Keyboard navigation can inspect the last page without losing focus or scroll.
    await key('Control+f');
    await key('ArrowUp');
    assert.equal(await focus(),168);
    await key('PageUp');
    const index = await focus(), position = await scroll();
    assert(index > 125 && index < 168 && position[0] > 0);
    const app = await find('tbody tr:focus-within td.cn-col-app .cn-text').innerText();
    await tick(6000);
    assert.match(await find('.cn-hold').innerText(),/Esc/);
    await key('Enter');
    assert.equal(await find('.cn-info dd').first().innerText(),app);
    await shot('detail');
    await find('.cn-scroll').evaluate(el => { el.scrollTop = 0; });
    await find('.cn-close').click();
    assert.equal(await focus(),index);
    assert.deepEqual(await scroll(),position);
    await page.evaluate(() => qa.panel.accept([]));
    assert.equal(await focus(),index);
    assert.deepEqual(await scroll(),position);
    assert.equal(await find('tbody tr').count(),169);
    await shot('return');
    await key('Escape');
    assert(await find('input:focus').count());
    assert.equal(await find('tbody tr').count(),0,'deferred empty result must apply on release');
    await key('F5');
    assert.equal(await find('.cn-reload').getAttribute('aria-busy'),'true');
    assert.equal(await status(),'正在刷新');
    const requested = await calls();
    await key('F5');
    assert.equal(await calls(),requested,'no overlapping requests');
    await send();
    assert.match(await find('.cn-time').innerText(),/已刷新/);
    assert.equal(await find('.cn-reload').getAttribute('aria-busy'),'false');
    await find('select').nth(1).selectOption('TCP');
    await find('input').fill('chrome');
    assert.match(await find('.cn-feedback').textContent(),/匹配 28 \/ 169/);
    assert.equal(await find('select.cn-filtered').count(),1);
    await shot('filter');
    await find('.cn-erase').click();
    assert(await find('input:focus').count());
    assert.equal(await find('select').nth(1).inputValue(),'TCP');
    assert.equal(await find('tbody tr').count(),113);
    await key('Control+z');
    assert.equal(await find('input').inputValue(),'');
    await find('input').fill('测试');
    await page.evaluate(() => qa.panel.search.dispatchEvent(new KeyboardEvent('keydown',
      {key:'Escape',isComposing:true,bubbles:true,cancelable:true})));
    assert.equal(await find('input').inputValue(),'测试');
    await key('Escape');
    assert.equal(await find('input').inputValue(),'');
    await find('.cn-reset').click();
    await key('ArrowDown');
    assert.equal(await focus(),0);
    await key('End');
    await key('F5');
    assert.equal(await find('.cn-reload:focus').count(),1);
    await send();
    assert.equal(await find('.cn-reload:focus').count(),1);

    // No manual pause is undone by a detail close or a one-off refresh.
    await find('.cn-pause').click();
    await find('.cn-reload').click();
    assert.equal(await find('.cn-reload:focus').count(),1);
    await send();
    await find('.cn-show').click();
    await find('input').fill('next.fixture.invalid');
    await key('Enter');
    await key('Space');
    assert.match(await detail.innerText(),/next\.fixture\.invalid/);
    await key('Escape');
    const paused = await calls();
    await tick(9500);
    assert.equal(await calls(),paused);
    await find('.cn-shield').click();
    assert(await noSecrets());
    await find('input').focus();
    await key('Control+z');
    assert(await noSecrets());
    await find('.cn-pause').click();
    await row.hover();
    await send();
    assert.equal(await status(),'暂缓更新');
    assert(await noSecrets());
    await shot('private');
    await page.evaluate(() => qa.show(false));
    await tick(12000);
    assert.equal(await calls(),paused+1);
    assert(await page.evaluate(() => {
      const p = qa.panel;
      return !p.pending && !p.held && !p.origin && !p.rows.length && !p.displayed.length &&
        p.timer === null && p.timeout === null && !p.root.getAnimations({subtree:true}).length;
    }));
    await page.mouse.move(15,15);
    await page.evaluate(() => qa.show(true));
    await send();
    assert(await noSecrets());
    await tick(3000);
    const auto = await calls();
    await page.evaluate(() => qa.spins.length = 0);
    await key('F5');
    assert.equal(await calls(),auto,'manual refresh joins an in-flight poll');
    assert.equal(await status(),'正在刷新');
    assert.deepEqual(await page.evaluate(() => qa.spins),reducedMotion === 'reduce' ? [] : [1]);
    if (reducedMotion === 'reduce') assert.equal(await animations(),0);
    await page.evaluate(() => OrbitMotion.configure('reduce','balanced'));
    await send();
    await key('/');
    await key('ArrowDown');
    await key('Enter');
    assert.equal(await animations(),0);
    await key('Escape');
    assert.equal(await animations(),0);
    await send();
    await page.evaluate(() => {
      Object.defineProperty(document,'hidden',{value:true,configurable:true});
      document.dispatchEvent(new Event('visibilitychange'));
    });
    const hidden = await calls();
    await tick(10000);
    assert.equal(await calls(),hidden);
    assert(await page.evaluate(() => !qa.panel.rows.length && !qa.panel.pending && qa.panel.timer === null));
    await page.evaluate(() => {
      delete document.hidden;
      document.dispatchEvent(new Event('visibilitychange'));
    });
    assert.equal(await calls(),hidden+1);
    await send();
    assert(await noSecrets());
    await find('.cn-shield').click();
    // A previously harmless filter becomes a different connection's hidden
    // destination. Its former option, title and accessible label must go too.
    await key('F5');
    await page.evaluate(() => qa.panel.accept([{...qa.rows[0],chain:'via HIDDEN.example.invalid'}]));
    await find('select').nth(2).selectOption('via HIDDEN.example.invalid');
    await key('F5');
    await page.evaluate(() => qa.panel.accept([{...qa.rows[0],chain:'via HIDDEN.example.invalid'},
      {...qa.rows[1],host:'hidden.example.invalid'},
      {...qa.rows[2],app:'hidden.example.invalid.exe'}]));
    assert.equal(await find('select').nth(2).inputValue(),'');
    assert.equal(await find('tbody tr').count(),3);
    assert(await page.evaluate(() => !/hidden\.example\.invalid/i.test(qa.panel.root.outerHTML)));
    await key('/');
    await find('input').fill('hidden.example.invalid');
    assert.equal(await find('tbody tr').count(),0);
    await key('F5');
    await page.evaluate(() => qa.panel.accept([], 'sensitive.fixture.invalid'));
    assert.equal(await find('input:focus').count(),1);
    assert.equal(await find('input').inputValue(),'');
    assert(await noSecrets());
    assert(await page.evaluate(() => qa.requests.every(args => !args.length)));
    assert.deepEqual(issues,[]);
    console.log('PASS connection motion and focus, synthetic race, filters, privacy, hidden state:',theme,width,height);
  } catch (e) {
    console.error('Fixture errors:',issues);
    throw e;
  } finally { await page.close(); }
}

(async () => {
  const browser = await chromium.launch({headless:true,executablePath:process.env.ORBIT_CHROME ||
    'C:/Program Files/Google/Chrome/Application/chrome.exe',args:['--disable-background-networking']});
  try {
    await run(browser,1272,836,'midnight','no-preference');
    await run(browser,922,560,'glacier','reduce');
  } finally { await browser.close(); }
})().catch(e => { console.error(e); process.exitCode = 1; });
