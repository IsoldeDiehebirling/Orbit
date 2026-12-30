'use strict';
// Browser-only, offline. All samples, settings and storage live in this test page.
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const {chromium} = require('../build/qa/node_modules/playwright-core');
const orbit = path.resolve(__dirname, '..');
const read = file => fs.readFileSync(path.join(orbit, 'web', file), 'utf8');
const out = process.env.ORBIT_ANALYTICS_QA || path.join(orbit, 'build', 'analyticsqa');
fs.mkdirSync(out, {recursive:true});

function fixture() {
  const end = new Date(2026, 11, 26, 15, 37).getTime();
  let now = end - 30 * 86400000;
  const mem = new Map();
  const store = {
    get length() { return mem.size; },
    key(i) { return [...mem.keys()][i]; },
    getItem(k) { return mem.get(k) ?? null; },
    setItem(k, v) { mem.set(k, v); },
    removeItem(k) { mem.delete(k); }
  };
  const api = window.qa = {notices:[], profiles:[], nativeMessages:[], opened:0, store};
  window.chrome = window.chrome || {};
  Object.defineProperty(window.chrome, 'webview', {value:{postMessage:m => api.nativeMessages.push(m)}});
  const notify = s => api.notices.push(s);
  const history = api.history = new OrbitHistory({now:() => now, storage:store, notify});
  history.setRetention(30);
  const root = document.getElementById('analyticsPage');
  api.panel = new OrbitAnalytics(root, history, {
    notify, openNodes:() => api.opened++, openProfile:(name, hours) => api.profiles.push({name,hours})
  });
  api.panel.refresh(true);
  api.probeOnly = () => {
    now += 10000;
    history.onProbe({Status:'Up', Port:7897});
    api.panel.refresh(true);
  };
  api.pulse = () => {
    now += 5000;
    history.onTraffic(125000, 37500);
    history.onSnapshot({Mode:'global', Node:'[高级] 美国 03', Regions:[{Nodes:[
      {Name:'[高级] 美国 03',At:now,Delay:165}, {Name:'[基础] 美国 01',At:now,Delay:0}
    ]}]});
    now += 1000;
    history.onTraffic(100000, 25000);
    history.onSnapshot({Mode:'global', Node:'[高级] 美国 03'});
    history.onProbe({Status:'Up',Port:7897});
    api.panel.refresh(true);
  };
  api.populate = () => {
    // Synthetic time advances monotonically throughout the fixture.
    const labels = ['[高级] 美国 03','[高级] 香港 01','[高级] 日本 02','[基础] 新加坡 02',
      '[基础] 台湾 01','[基础] 英国 02','[高级] 法国 01','[基础] 美国 03','[高级] 澳大利亚悉尼延长名称 03'];
    for (let i = 30; i > 1; i--) {
      if (i === 7) continue;
      now = end - i * 86400000 + 5000;
      history.onTraffic(i * 5e7, i * 2e7);
      now += 1000;
      history.onTraffic(i * 5e7, i * 2e7);
    }
    for (let i = 24; i >= 0; i--) {
      if (i === 16) continue;
      now = end - i * 3600000 - (i === 24 ? -30000 : 1800000);
      const name = labels[i % 7], delay = [152,42,81,120,64,232,248,164,292];
      const nodes = labels.map((Name, k) => ({
        Name, Delay:(i === 5 && k === 0) || k === 7 ? 0 : delay[k] + (i * k + i) % 18, At:now
      }));
      const snap = {Node:name,Mode:'global',Regions:[{Nodes:nodes}]};
      history.onSnapshot(snap);
      const rate = i === 9 ? 0 : 4e7 + ((i * 29 + 73) % 94) * 8e6;
      history.onTraffic(rate, rate / (i % 7 + 2));
      now += 1000;
      history.onTraffic(rate, rate / (i % 7 + 2));
      for (let k = 0; k < 4 + i % 7; k++) {
        now += 10000;
        history.onSnapshot(snap);
      }
      history.onSwitch(name, ['manual','auto','external','rollback'][i % 4]);
      for (let k = 0; k < 12; k++) {
        now += 60000;
        const bad = (i === 13 && k < 4) || (i === 3 && !k);
        history.onProbe({Status:bad ? 'Down' : 'Up',Port:7897});
      }
    }
    now = end;
    api.panel.refresh(true);
  };
}

(async () => {
  const errors = [];
  const browser = await chromium.launch({headless:true,executablePath:process.env.ORBIT_CHROME ||
    'C:/Program Files/Google/Chrome/Application/chrome.exe', args:['--disable-background-networking']});
  try {
    const page = await browser.newPage({viewport:{width:1272,height:836}, timezoneId:'Asia/Shanghai', offline:true, reducedMotion:'no-preference'});
    page.setDefaultTimeout(4000);
    page.on('pageerror', e => errors.push(e.message));
    await page.route('**/*', r => { errors.push('Unexpected request ' + r.request().url()); return r.abort(); });
    const css = ['style.css','panels.css','mini.css','analytics.css','deep.css','client.css','motion.css']
      .filter(file => fs.existsSync(path.join(orbit, 'web', file))).map(read).join('\n');
    const html = read('index.html'), top = html.match(/<header id="top"[\s\S]*?<\/header>/)[0];
    const icons = html.match(/<svg[^>]+class="symbols"[\s\S]*?<\/svg>/)[0];
    const bottom = html.match(/<footer id="bottom"[\s\S]*?<\/footer>/)[0];
    await page.setContent('<!doctype html><html lang="zh-CN"><meta charset="utf-8"><style>' + css +
      '</style><body>' + icons + '<div id="shell">' + top.replace('class="active"','')
        .replace('id="analyticsNav"', 'id="analyticsNav" class="active"') +
      '<section id="analyticsPage"></section>' + bottom + '</div></body></html>');
    for (const file of ['motion.js','history.js','analytics.js']) await page.addScriptTag({content:read(file)});
    await page.evaluate(fixture);
    const root = page.locator('#analyticsPage');
    const shot = name => page.screenshot({path:path.join(out, name + '.png'),animations:'disabled'});
    const click = s => root.locator(s).click();
    const texts = s => root.locator(s).allTextContents();
    const values = () => texts('.an-value strong');
    const isOpen = () => root.locator('dialog').evaluate(el => el.open);
    const scroll = y => root.evaluate((el, y) => { el.scrollTop = y; return el.scrollTop; }, y);
    async function checkLayout(label) {
      const bad = await root.evaluate(el => {
        const sels = ['.an-wrap','.an-card','.an-storage','.an-legend','.an-note','.an-kpi','.an-read','.an-card-foot','.an-head','.an-heading','.an-heatmap button','.an-name','.an-profile','th','td:not(:first-child)'];
        const elements = [el, ...el.querySelectorAll(sels.join(','))];
        return elements.filter(n => n.clientWidth && n.scrollWidth > n.clientWidth + 2)
          .map(n => [n.tagName, n.className, n.clientWidth, n.scrollWidth, n.textContent.slice(0,42)]);
      });
      assert.deepEqual(bad, [], label);
    }
    async function checkProfile(selector, hours, key) {
      const control = root.locator(selector).first();
      const name = await control.innerText();
      const seen = await page.evaluate(() => qa.profiles.length);
      assert.equal(await control.getAttribute('aria-haspopup'), 'dialog');
      assert.match(await control.getAttribute('aria-label'), /对比.*当前节点/);
      if (key) { await control.focus(); await page.keyboard.press(key); }
      else await control.locator('.an-clipped').click();
      assert.equal(await page.evaluate(() => qa.profiles.length), seen + 1);
      assert.deepEqual(await page.evaluate(() => qa.profiles.at(-1)), {name,hours});
    }
    assert.deepEqual(await values(), ['—','—','—','—']);
    assert.equal(await root.locator('.an-heatmap [data-tone=missing]').count(), 24);
    assert(await root.locator('.an-inspect').isDisabled());
    await shot('empty');
    await page.evaluate(() => qa.populate());
    assert.equal((await values())[3], '2');
    assert.equal(await root.locator('.an-bars .an-missing').count(), 1);
    assert.equal(await root.locator('.an-bars .an-zero').count(), 1);
    assert.equal(await root.locator('.an-heatmap [data-tone=low]').count(), 1);
    assert.equal(await root.locator('.an-heatmap [data-tone=fair]').count(), 1);
    assert.equal(await root.locator('.an-bars button').count(), 25);
    const bar = i => root.locator('.an-bars button').nth(i);
    const preview = root.locator('.an-preview'), pinned = root.locator('.an-bars [aria-pressed=true]');
    const focus = async selector => root.locator(selector).evaluate(el => el.focus({preventScroll:true}));
    const geometry = () => root.evaluate(el => ['.an-bars','.an-heatmap','.an-trend .an-read','.an-ranking'].map(s => {
      const {x,y,width,height} = el.querySelector(s).getBoundingClientRect();
      return [x,y,width,height];
    }));
    async function hoverBar(i) {
      await bar(i).hover();
      const card = await preview.boundingBox(), plot = await root.locator('.an-plot-inner').boundingBox();
      assert.ok(card && card.x >= plot.x && card.x + card.width <= plot.x + plot.width &&
        card.y >= plot.y && card.y + card.height <= plot.y + plot.height, 'Preview fits compact plots');
      const col = await bar(i).boundingBox();
      assert.ok(card.x + card.width <= col.x || card.x >= col.x + col.width, 'Preview leaves the active bar exposed');
    }
    for (const [w,h,theme] of [[922,560,'midnight'],[1272,836,'midnight'],[1650,930,'space'],[1920,1080,'aurora'],
      [1440,900,'tactical'],[922,560,'glacier'],[1272,836,'glacier']]) {
      await page.setViewportSize({width:w,height:h});
      await page.emulateMedia({colorScheme:theme === 'glacier' ? 'light' : 'dark'});
      await page.evaluate(t => {
        document.documentElement.dataset.theme = document.body.dataset.theme = t;
        qa.panel.refresh(true);
      }, theme);
      await page.mouse.move(1, 1);
      await scroll(0);
      await shot(theme + '-' + w);
      await scroll(1e5);
      await shot(theme + '-' + w + '-bottom');
      await checkLayout(theme + ' ' + w);
      const dim = await root.evaluate(el => ({
        view:el.clientHeight, content:el.scrollHeight,
        storage:Math.ceil(el.querySelector('.an-storage').getBoundingClientRect().bottom - el.getBoundingClientRect().bottom)
      }));
      assert(dim.storage <= 0, 'Storage actions reachable at ' + w);
      if (h >= 836) assert(dim.content <= dim.view + 1, w + 'x' + h + ' panel ' + JSON.stringify(dim));
      else assert(dim.content > dim.view, 'Compact windows scroll');
      await scroll(0);
      const badHour = root.locator('.an-bars button').nth(11);
      const idle = await geometry();
      await focus('.an-range [aria-pressed=true]');
      for (const i of [0,24,11]) await hoverBar(i);
      assert.equal(await pinned.count(), 0);
      assert.match(await preview.innerText(), /12\/26 02:00–03:00[\s\S]*合计[\s\S]*成功率 66\.67%/);
      assert.equal(await root.locator('.an-heatmap .an-highlight span:first-child').innerText(), '02');
      if (w === 1272) await shot(theme + '-preview');
      await badHour.click();
      assert.ok(await preview.isHidden());
      assert.match((await texts('.an-trend .an-read'))[0], /成功 8 次失败 4 次/);
      assert.match((await texts('.an-heat .an-day-rate'))[0], /97\.4%/);
      assert.equal(await root.locator('.an-heatmap .an-highlight span:first-child').innerText(), '02');
      await checkLayout('Selected hour ' + theme + ' ' + w);
      await shot(theme + '-' + w + '-hour');
      for (const i of [12,17]) {
        await hoverBar(i);
        const a = await preview.boundingBox(), b = await pinned.boundingBox();
        assert.ok(a.x + a.width <= b.x || a.x >= b.x + b.width, 'Preview leaves the pinned bar exposed');
      }
      assert.match(await preview.innerText(), /比选中时段多 /);
      assert.match(await pinned.getAttribute('aria-label'), /02:00–03:00/);
      assert.equal(await root.locator('.an-heatmap .an-highlight span:first-child').innerText(), '02');
      await page.evaluate(() => qa.panel.refresh(true));
      assert.deepEqual(await geometry(), idle);
      assert.match(await preview.innerText(), /比选中时段多 /);
      await shot(theme + '-' + w + '-compare');
      await root.locator('.an-bars .an-missing').hover();
      assert.match(await preview.innerText(), /流量缺测/);
      assert.doesNotMatch(await preview.innerText(), /比选中/);
      await root.locator('.an-bars .an-zero').hover();
      assert.match(await preview.innerText(), /合计 0 B[\s\S]*比选中时段少 /);
      await page.mouse.move(1,1);
      assert.ok(await preview.isHidden());
      await badHour.click();
      assert.equal(await root.locator('.an-inspect').getAttribute('aria-pressed'), 'false');
    }
    await scroll(0);
    await focus('[data-hours="24"]');
    await page.keyboard.press('ArrowRight');
    assert.equal(await root.locator('.an-range :focus').getAttribute('data-hours'), '168');
    await page.keyboard.press('End');
    assert.equal(await root.locator('.an-range :focus').getAttribute('data-hours'), '720');
    assert.equal(await root.locator('.an-range [aria-pressed=true]').getAttribute('data-hours'), '24');
    await page.keyboard.press('Enter');
    assert.equal(await root.locator('.an-bars button').count(), 31);
    await page.keyboard.press('Home');
    await page.keyboard.press('Space');
    assert.equal(await root.locator('.an-bars button').count(), 25);
    await focus('.an-bars button:first-child');
    await page.keyboard.press('ArrowRight');
    await page.keyboard.press('ArrowRight');
    await page.keyboard.press('Shift+ArrowRight');
    assert.equal(await bar(2).evaluate(b => b === document.activeElement), true);
    await hoverBar(10);
    await page.evaluate(() => qa.panel.refresh(true));
    assert.equal(await bar(2).evaluate(b => b === document.activeElement && b.tabIndex === 0), true);
    await page.keyboard.press('ArrowRight');
    assert.equal(await bar(3).evaluate(b => b === document.activeElement), true);
    assert.equal(await root.locator('.an-bars [tabindex="0"]').count(), 1);
    await page.keyboard.press('Escape');
    assert.ok(await preview.isHidden());
    await page.mouse.move(1,1);
    const feedback = (mode, quality) => page.evaluate(({mode,quality}) => {
      const p = qa.panel;
      OrbitMotion.configure(mode,quality);
      const moving = () => p.root.getAnimations({subtree:true})
        .filter(a => a.constructor === Animation && a.playState === 'running');
      p.range.children[1].click();
      const start = moving().length;
      p.root.getAnimations({subtree:true}).forEach(a => a.finish());
      p.refresh(true);
      const idle = moving().length;
      p.range.children[0].click();
      OrbitMotion.suspend(true);
      const current = p.data;
      p.refresh(true);
      const result = {start,idle,stopped:moving().length === 0,skipped:current === p.data};
      OrbitMotion.suspend(false);
      return result;
    }, {mode,quality});
    const full = await feedback('system','balanced');
    assert.ok(full.start >= 2);
    assert.deepEqual({...full,start:0}, {start:0,idle:0,stopped:true,skipped:true});
    for (const [mode,quality] of [['reduce','balanced'],['system','eco']]) {
      assert.deepEqual(await feedback(mode,quality), {start:0,idle:0,stopped:true,skipped:true});
    }
    await page.emulateMedia({reducedMotion:'reduce'});
    assert.deepEqual(await feedback('system','balanced'), {start:0,idle:0,stopped:true,skipped:true});
    await page.emulateMedia({reducedMotion:'no-preference'});
    const today = (await values())[0];
    for (const [hours, len] of [[168,8],[720,31],[24,25]]) {
      await click('[data-hours="' + hours + '"]');
      assert.equal((await values())[0], today);
      assert.equal(await root.locator('.an-bars button').count(), len);
      assert.equal(await root.locator('.an-range [aria-pressed=true]').getAttribute('data-hours'), '' + hours);
      await checkLayout(hours + ' hours');
      await shot('range-' + hours);
      if (hours > 24) {
        await hoverBar(0);
        await hoverBar(len - 1);
        assert.match(await preview.innerText(), /12\/26[\s\S]*合计[\s\S]*成功率 97\.4%/);
        assert.equal(await root.locator('.an-heat .an-sub').innerText(), '本地时间');
        await page.mouse.move(1,1);
      }
      await checkProfile('.an-profile', hours, hours === 24 ? 'Enter' : hours === 168 ? 'Space' : '');
      if (hours > 24) {
        const day = root.locator('.an-bars button').last();
        await day.focus();
        await page.keyboard.press('Enter');
        assert.match((await texts('.an-trend .an-read'))[0], /成功 187 次失败 5 次/);
        assert.equal(await root.locator('.an-heatmap [data-tone=missing]').count(), 8);
        await page.evaluate(() => qa.panel.refresh(true));
        assert.equal(await day.getAttribute('aria-pressed'), 'true');
        await root.locator('.an-heatmap button').nth(2).hover();
        assert.match((await texts('.an-heat .an-read'))[0], /02:00↓ .*↑ .*8 \/ 12 次成功/);
        await shot('selected-day-' + hours);
        await page.keyboard.press('ArrowLeft');
        assert.match((await texts('.an-trend .an-read'))[0], /成功 96 次失败 0 次/);
        assert.equal(await root.locator('.an-heatmap [data-tone=missing]').count(), 16);
        await page.keyboard.press('Home');
        assert.match((await texts('.an-trend .an-read'))[0], /暂无探测/);
        await page.keyboard.press('Escape');
        assert.equal(await root.locator('.an-inspect').getAttribute('aria-pressed'), 'false');
        assert.equal(await root.locator('.an-heatmap [data-tone=missing]').count(), 1);
      }
    }
    await root.locator('.an-bars button').first().focus();
    await page.keyboard.press('Space');
    assert.match((await texts('.an-trend .an-read'))[0], /12\/25 15:37–16:00/);
    await page.keyboard.press('End');
    assert.match((await texts('.an-trend .an-read'))[0], /12\/26 15:00–15:37/);
    await root.locator('.an-bars button').nth(4).hover();
    assert.match((await texts('.an-trend .an-read'))[0], /12\/26 15:00–15:37/);
    await click('.an-inspect');
    await root.locator('.an-bars .an-missing').click();
    assert.match((await texts('.an-trend .an-read'))[0], /缺测/);
    await root.locator('.an-bars .an-zero').click();
    assert.match((await texts('.an-trend .an-read'))[0], /0 B/);
    await page.keyboard.press('Escape');
    await root.locator('.an-heatmap button').first().click();
    await page.keyboard.press('ArrowDown');
    assert.match((await texts('.an-heat .an-read'))[0], /06:00/);
    await click('.an-inspect');
    await click('[data-hours="168"]');
    assert.equal(await root.locator('.an-inspect').getAttribute('aria-pressed'), 'false');
    assert.equal(await root.locator('.an-heat .an-sub').innerText(), '本地时间');
    await click('[data-hours="24"]');
    await click('[data-field=mean] button');
    assert.equal(await root.locator('[data-field=mean]').getAttribute('aria-sort'), 'ascending');
    assert.match((await texts('tbody .an-clipped'))[0], /香港/);
    await checkProfile('.an-profile', 24, 'Enter');
    await page.evaluate(() => qa.panel.refresh(true));
    assert.equal(await root.locator('.an-profile:focus').innerText(), await page.evaluate(() => qa.profiles.at(-1).name));
    assert.deepEqual(await page.evaluate(() => {
      const p = qa.panel, source = document.activeElement, original = source.dataset.node;
      const dialog = document.createElement('dialog');
      dialog.append(document.createElement('button'));
      document.body.append(dialog);
      dialog.showModal();
      const summary = qa.history.summary;
      // New local measurements would move the opener to the next page.
      qa.history.summary = hours => {
        const s = summary.call(qa.history,hours);
        s.nodes.find(n => n.name === original).mean = 9999;
        return s;
      };
      p.refresh(true);
      const preserved = document.activeElement === dialog.firstChild && source.dataset.node === original;
      dialog.close();
      dialog.remove();
      const returned = document.activeElement === source;
      p.refresh(true);
      const followed = p.nodePage.page === 1 && document.activeElement.dataset.node === original;
      qa.history.summary = summary;
      p.refresh(true);
      return {preserved,returned,followed,restored:p.nodePage.page === 0 && document.activeElement.dataset.node === original};
    }), {preserved:true,returned:true,followed:true,restored:true});
    await click('.an-ranking .an-pages button:last-child');
    assert.equal((await texts('.an-rank'))[0], '06');
    assert.equal(await root.locator('.an-ranking .an-pages .an-back:focus').count(), 1);
    await checkProfile('.an-profile', 24);
    await click('.an-switches .an-pages button:last-child');
    const previous = await texts('.an-timeline li');
    const savedY = await scroll(1e5);
    await page.evaluate(() => qa.panel.refresh(true));
    assert.deepEqual(await texts('.an-timeline li'), previous);
    assert.equal(await root.evaluate(el => el.scrollTop), savedY);
    await click('.an-link');
    assert.equal(await page.evaluate(() => qa.opened), 1);
    const retention = root.locator('.an-storage select');
    await retention.selectOption('1');
    assert(await isOpen());
    await shot('shrink');
    await page.keyboard.press('Escape');
    assert.equal(await retention.inputValue(), '30');
    assert.equal(await isOpen(), false);
    await retention.selectOption('7');
    await click('dialog .an-ok');
    assert.equal(await retention.inputValue(), '7');
    await click('[data-hours="720"]');
    assert.match((await texts('.an-heading'))[0], /仅保留 7 天/);
    await click('[data-hours="24"]');
    await click('.an-clear');
    await click('dialog button:first-child');
    assert.equal((await values())[3], '2');
    await click('.an-clear');
    await click('dialog .an-ok');
    assert.deepEqual(await values(), ['—','—','—','—']);
    assert.equal(await retention.inputValue(), '7');
    await page.evaluate(() => qa.probeOnly());
    await click('.an-inspect');
    assert.match((await texts('.an-trend .an-read'))[0], /流量缺测成功 1 次失败 0 次/);
    await click('.an-inspect');
    await page.evaluate(() => qa.pulse());
    await scroll(0);
    assert.equal((await values())[3], '0');
    assert.equal(await root.locator('.an-bars .an-missing').count(), 24);
    assert.deepEqual(await texts('tbody td:nth-child(3)'), ['—','—']);
    assert.deepEqual(await texts('tbody td:nth-child(4)'), ['100%','0%']);
    await checkLayout('sparse');
    await shot('sparse');
    assert.equal(await page.evaluate(() => {
      const current = qa.panel.data;
      const root = document.getElementById('analyticsPage');
      root.hidden = true;
      qa.panel.refresh(true);
      root.hidden = false;
      return current === qa.panel.data;
    }), true);
    await retention.selectOption('0');
    await click('dialog .an-ok');
    assert.equal(await retention.inputValue(), '0');
    await retention.selectOption('1');
    assert(await isOpen());
    await click('dialog .an-ok');
    assert.equal(await retention.inputValue(), '1');
    await page.evaluate(() => {qa.store.setItem = () => {throw new Error('unavailable');};});
    await click('.an-clear');
    await click('dialog .an-ok');
    assert.match(await page.evaluate(() => qa.notices.at(-1)), /磁盘/);
    assert.deepEqual(await page.evaluate(() => qa.nativeMessages), []);
    assert.deepEqual(errors, []);
    console.log('Analytics QA passed: offline history, five themes, preview and comparison, profile focus, hourly and daily selection, missing/zero, sort, keyboard, motion and suspend, layout, retention and clear.');
  } finally { await browser.close(); }
})().catch(e => {console.error(e); process.exitCode = 1;});
