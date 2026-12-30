'use strict';

// All dynamic strings, including names read from Clash, are text nodes.
const OrbitAnalytics = (() => {
  const blank = '—', pageSize = 5;
  const orderNames = new Intl.Collator('zh-CN', {numeric:true});
  const hoursLabel = h => h === 24 ? '24 小时' : h / 24 + ' 天';
  const two = n => String(n).padStart(2, '0');
  const valid = n => Number.isFinite(n) && n >= 0;
  const count = n => n.toLocaleString('zh-CN');
  const time = at => {
    const d = new Date(at);
    return two(d.getMonth() + 1) + '/' + two(d.getDate()) + ' ' + two(d.getHours()) + ':' + two(d.getMinutes());
  };
  const dayKey = d => d.getFullYear() + '-' + two(d.getMonth() + 1) + '-' + two(d.getDate());
  const shortDate = key => key.slice(5).replace('-', '/');
  function size(n) {
    if (!valid(n)) return [blank, ''];
    const i = n < 1 ? 0 : Math.min(5, Math.floor(Math.log2(n) / 10));
    const value = n / 1024 ** i;
    return [value.toFixed(!i || value >= 100 ? 0 : value >= 10 ? 1 : 2), ['B', 'KB', 'MB', 'GB', 'TB', 'PB'][i]];
  }
  const bytes = n => size(n).join(' ').trim();
  const total = b => valid(b.down) && valid(b.up) ? b.down + b.up : null;
  function duration(ms) {
    if (!valid(ms)) return blank;
    if (ms < 1000) return ms ? '<1 秒' : '0 秒';
    const sec = Math.floor(ms / 1000), min = Math.floor(sec / 60), hour = Math.floor(min / 60);
    return hour ? hour + ' 时' + (min % 60 ? ' ' + min % 60 + ' 分' : '') :
           min ? min + ' 分' + (sec % 60 ? ' ' + sec % 60 + ' 秒' : '') : sec + ' 秒';
  }
  function percent(n) {
    if (!valid(n)) return blank;
    return Number(n.toFixed(2)) + '%';
  }
  const tone = p => !valid(p) ? 'missing' : p < 90 ? 'low' : p < 99 ? 'fair' : 'good';
  const probeText = b => !b.samples ? '暂无探测' : '成功 ' + count(b.ok) + ' 次，失败 ' + count(b.samples - b.ok) + ' 次';
  // Only the requested window is available. Aggregate counts, never percentages.
  // During a fall-back hour the heat cell combines both occurrences. The bars
  // remain distinct because they are keyed by their absolute start time.
  function periodData(s) {
    const days = new Map(s.daily.map(b => [b.date, {...b, samples:0, ok:0,
      slots:Array.from({length:24}, () => ({samples:0, ok:0, down:null, up:null, ms:0}))}]));
    const hours = s.hourly.map(b => {
      const t = new Date(b.at), day = days.get(dayKey(t)), hour = t.getHours();
      const slot = day.slots[hour];
      day.ok += b.ok;
      day.samples += b.samples;
      slot.ok += b.ok;
      slot.samples += b.samples;
      if (valid(total(b))) {
        slot.down = (slot.down || 0) + b.down;
        slot.up = (slot.up || 0) + b.up;
        slot.ms += b.ms;
      }
      return {...b, day, hour};
    });
    for (const day of days.values()) {
      for (const row of [day, ...day.slots]) row.success = row.samples ? row.ok * 100 / row.samples : null;
    }
    return s.hours === 24 ? hours : [...days.values()];
  }
  const ms = n => valid(n) ? Number(n.toFixed(1)) + ' ms' : blank;
  const text = (el, value) => {
    if (el.textContent !== String(value)) el.textContent = value;
  };
  const el = (tag, cls, ...children) => {
    const node = document.createElement(tag);
    if (cls) node.className = cls;
    node.append(...children);
    return node;
  };
  const span = (cls, value = '') => el('span', cls, value);
  function button(cls, label, click, ...content) {
    const b = el('button', cls, ...(content.length ? content : [label]));
    b.type = 'button';
    b.setAttribute('aria-label', label);
    if (click) b.addEventListener('click', click);
    return b;
  }
  const paths = {
    day: 'M6 5h12q2 0 2 2v12q0 2-2 2H6q-2 0-2-2V7q0-2 2-2zm-2 5h16M8 3v4m8-4v4M8 14h3m-3 3h6',
    flow: 'M5 20V10m7 10V4m7 16v-7',
    probe: 'M2 12h5l3-8 4 16 3-8h5',
    outage: 'M11 3a9 9 0 1 0 8.5 14M12 7v5l3 2m3-11v5m0 3h.01',
    disk: 'M4 6c0-4 16-4 16 0s-16 4-16 0v12c0 4 16 4 16 0V6m0 6c0 4-16 4-16 0',
    arrow: 'M5 12h14m-6-6 6 6-6 6',
    next: 'm9 6 6 6-6 6',
    close: 'M6 6l12 12M6 18 18 6',
    sort: 'M12 5v14m-5-5 5 5 5-5',
    remove: 'M3 6h18m-12 0V3h6v3M6 6l1 15h10l1-15M10 10v7m4-7v7'
  };
  function icon(name) {
    const ns = 'http://www.w3.org/2000/svg';
    const svg = document.createElementNS(ns, 'svg');
    const p = document.createElementNS(ns, 'path');
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('aria-hidden', 'true');
    p.setAttribute('d', paths[name]);
    svg.append(p);
    return svg;
  }
  const group = (cls, label, ...children) => {
    const wrap = el('div', cls, ...children);
    wrap.setAttribute('role', 'group');
    wrap.setAttribute('aria-label', label);
    return wrap;
  };
  const legend = (cls, label) => el('span', 'an-key', el('i', cls), label);
  const motion = () => typeof OrbitMotion === 'undefined' ? null : OrbitMotion;
  const modified = e => e.defaultPrevented || e.isComposing || e.altKey || e.metaKey || e.ctrlKey || e.shiftKey;

  // One tab stop per chart. Hover, touch, and the keyboard share a fixed readout.
  function interactiveGrid(cls, label, columns, read, activate, locked = () => false, preview) {
    const grid = group(cls, label + '，使用方向键查看详情');
    let active = 0;
    function select(i, focus = false, manual = false) {
      const next = grid.children[i];
      if (!next) return;
      const prev = grid.children[active];
      if (prev && prev !== next) {
        prev.tabIndex = -1;
        prev.classList.remove('an-highlight');
        prev.removeAttribute('aria-current');
      }
      active = i;
      next.classList.add('an-highlight');
      next.setAttribute('aria-current', 'true');
      next.tabIndex = 0;
      read(i, manual);
      if (focus) next.focus({preventScroll:true});
    }
    grid.addEventListener('keydown', e => {
      if (modified(e)) return;
      const last = grid.childElementCount - 1;
      const i = Array.prototype.indexOf.call(grid.children, e.target);
      const pos = {ArrowLeft:i - 1, ArrowRight:i + 1, ArrowUp:i - columns, ArrowDown:i + columns, Home:0, End:last};
      if (i === -1 || !(e.key in pos)) return;
      e.preventDefault();
      const next = pos[e.key];
      if (next >= 0 && next <= last && next !== i) select(next, true, true);
      preview?.(active);
    });
    if (preview) {
      grid.addEventListener('pointerleave', () => preview(null));
      grid.addEventListener('pointercancel', () => preview(null));
      grid.addEventListener('focusout', e => { if (!grid.contains(e.relatedTarget)) preview(null); });
    }
    return {
      grid, select,
      add(...children) {
        const i = grid.childElementCount, choose = () => select(i, false, true);
        const b = button('', '', activate ? () => activate(i) : choose, ...children);
        b.tabIndex = -1;
        b.addEventListener('focus', () => {
          if (active !== i && !locked()) choose();
          if (b.matches(':focus-visible')) preview?.(i);
        });
        b.addEventListener('pointermove', e => {
          if (e.pointerType === 'touch' || e.buttons) return;
          // A passing pointer may inspect another bar but must not move the keyboard's tab stop.
          const focus = document.activeElement;
          if (active !== i && !locked() && !(grid.contains(focus) && focus.matches(':focus-visible'))) choose();
          preview?.(i);
        });
        grid.append(b);
      }
    };
  }

  class Analytics {
    constructor(root, history, {notify = () => {}, openNodes = () => {}, openProfile} = {}) {
      this.root = root;
      this.history = history;
      this.notify = notify;
      this.openProfile = openProfile;
      this.hours = 24;
      this.order = 'durationMs';
      this.desc = true;
      this.lastDraw = -Infinity;
      this.buildHeader();
      this.buildTrend();
      this.buildHeat();
      this.buildRanking(openNodes);
      this.buildSwitches();
      this.buildStorage();
      root.addEventListener('keydown', e => {
        if (e.key !== 'Escape' || this.dialog.open || modified(e) || (!this.pinned && this.preview.hidden)) return;
        e.preventDefault();
        if (this.pinned) this.togglePeriod(this.barIndex);
        else this.previewPeriod(null);
      });
      if (!root.hasAttribute('aria-label')) root.setAttribute('aria-label', '网络分析');
      root.replaceChildren(el('div', 'an-wrap', this.heading, this.metrics,
        el('div', 'an-columns', this.trend, this.heat),
        el('div', 'an-columns', this.ranking, this.switches), this.storage), this.dialog);
    }

    buildHeader() {
      this.period = span('an-period');
      this.coverage = span('an-sampled an-sub');
      this.limitNote = span('an-sub an-fair');
      this.range = group('an-range', '分析时段');
      this.range.addEventListener('keydown', e => {
        if (modified(e)) return;
        const rows = this.range.children, i = Array.prototype.indexOf.call(rows, e.target), n = rows.length;
        const pos = {ArrowLeft:(i + n - 1) % n, ArrowRight:(i + 1) % n, Home:0, End:n - 1};
        if (i === -1 || !(e.key in pos)) return;
        e.preventDefault();
        rows[pos[e.key]].focus({preventScroll:true});
      });
      for (const h of [24, 168, 720]) {
        const b = button('', '近 ' + hoursLabel(h), () => {
          if (this.hours === h) return;
          const from = this.range.querySelector('[aria-pressed=true]');
          this.hours = h;
          this.nodePage.page = this.switchPage.page = 0;
          this.resetPeriod();
          this.refresh(true);
          motion()?.indicator(from, b);
          for (const grid of [this.bars.grid, this.cells.grid]) {
            motion()?.play(grid, [{opacity:.64}, {opacity:1}], 170);
          }
        }, hoursLabel(h));
        b.dataset.hours = h;
        this.range.append(b);
      }
      this.heading = el('div', 'an-heading', el('h2', '', '网络分析'), this.period, this.coverage, this.limitNote, this.range);
      this.coverage.title = '独立模式按引擎收发的字节统计。跨时段按时间比例分配，缺测时段不补零。';
      this.metrics = el('div', 'an-metrics an-card');
      this.kpi = ['今日流量', '时段流量', '探测成功率', '断连次数'].map((name, i) => {
        const label = span('', name), value = el('strong'), unit = el('small'), note = el('div', 'an-note');
        const card = el('div', 'an-kpi', el('div', 'an-label', icon(['day', 'flow', 'probe', 'outage'][i]), label),
          el('div', 'an-value', value, unit), note);
        if (i < 2) note.append(span('an-down'), span('an-up'));
        this.metrics.append(card);
        return {card, label, value, unit, note};
      });
    }

    updateHeader(s) {
      text(this.period, time(s.from) + ' – ' + time(s.to));
      this.coverage.hidden = !s.traffic.ms;
      text(this.coverage, '流量采样 ' + duration(s.traffic.ms));
      this.limitNote.hidden = s.persistent && s.retention * 24 >= this.hours;
      text(this.limitNote, !s.retention ? '仅本次运行' : !s.persistent ? '本机写入失败' : '仅保留 ' + s.retention + ' 天');
      for (const b of this.range.children) b.setAttribute('aria-pressed', String(+b.dataset.hours === this.hours));
      text(this.kpi[1].label, '近 ' + hoursLabel(this.hours) + '流量');
      [s.today, s.traffic].forEach((b, i) => {
        const k = this.kpi[i], [value, unit] = size(total(b));
        text(k.value, value);
        text(k.unit, unit);
        text(k.note.firstChild, valid(total(b)) ? '↓ ' + bytes(b.down) : '暂无流量样本');
        text(k.note.lastChild, valid(total(b)) ? '↑ ' + bytes(b.up) : '');
        k.card.title = (i ? '所选时段' : '本地时间今日零点起') + '，已采样 ' + duration(b.ms) + '。独立模式使用转发字节计数，跨时段按比例分配，缺测不计。';
      });
      const p = s.probes, o = s.outages, probe = this.kpi[2], outage = this.kpi[3];
      text(probe.value, p.samples ? percent(p.success).replace('%', '') : blank);
      text(probe.unit, p.samples ? '%' : '');
      text(probe.note, p.samples ? count(p.ok) + ' / ' + count(p.samples) + ' 次成功' : '等待通道探测');
      probe.card.title = '星轨通道探测成功次数占有效探测次数的比例，未知状态不计。';
      text(outage.value, p.samples ? count(o.count) : blank);
      text(outage.unit, p.samples ? '次' : '');
      text(outage.note, !p.samples ? '尚无探测记录' : !o.count ? '未检测到断连' :
        valid(o.latestAt) ? '最近 ' + time(o.latestAt) : '存在失败记录');
      outage.card.title = '连续失败按一次断连计。' + (valid(o.durationMs) ?
        '相邻失败采样的间隔合计 ' + duration(o.durationMs) + '，实际断连时长无法确定。' : '样本不足以估算断连时长。');
    }

    buildTrend() {
      this.granularity = span('an-sub');
      this.pinLabel = span('', '时段详情');
      this.inspect = button('an-inspect', '时段详情', () => this.togglePeriod(this.barIndex),
        this.pinLabel, icon('next'), icon('close'));
      const head = el('div', 'an-head', el('h3', '', '流量趋势'), this.granularity, this.inspect,
        el('div', 'an-legend', legend('an-down', '下载'), legend('an-up', '上传'), legend('an-hatch', '缺测')));
      this.axisY = el('div', 'an-y');
      this.axisX = el('div', 'an-x');
      this.preview = el('div', 'an-preview', span(''), el('strong'), span(''));
      this.preview.setAttribute('aria-hidden', 'true');
      this.preview.hidden = true;
      this.trendNote = el('div', 'an-read', span(''), span('an-down'), span('an-up'), span('an-coverage'), span(''));
      this.trendNote.setAttribute('role', 'status');
      this.bars = interactiveGrid('an-bars', '分时流量', 1, (i, manual) => {
        const b = this.buckets[i];
        this.barIndex = i;
        const changed = this.trendKey !== (b.date || b.at);
        this.trendKey = manual ? b.date || b.at : null;
        if (changed && this.pinned) this.heatKey = null;
        const a = this.trendNote.children, ok = valid(total(b));
        text(a[0], this.periodLabel(b, this.pinned));
        text(a[1], ok ? '↓ ' + bytes(b.down) : '流量缺测');
        text(a[2], ok ? '↑ ' + bytes(b.up) : '');
        text(a[3], this.pinned ? (b.samples ? '成功 ' + count(b.ok) + ' 次' : '暂无探测') : ok ? '采样 ' + duration(b.ms) : '');
        text(a[4], this.pinned && b.samples ? '失败 ' + count(b.samples - b.ok) + ' 次' : '');
        a[3].className = 'an-coverage' + (this.pinned && b.samples ? ' an-good' : '');
        a[4].className = b.samples > b.ok ? 'an-low' : '';
        this.trendNote.title = this.periodLabel(b, true) + ' · ' + (ok ? '流量采样 ' + duration(b.ms) : '流量缺测') + ' · ' + probeText(b);
        if (this.pinned) {
          this.showPeriod();
          this.updateHeat(this.data);
        }
      }, i => this.togglePeriod(i), () => !!this.pinned, i => this.previewPeriod(i));
      this.chartEmpty = span('an-empty-plot', '等待首个流量样本');
      const plot = el('div', 'an-plot', this.axisY,
        el('div', 'an-plot-inner', el('div', 'an-gridlines', el('i'), el('i'), el('i'), el('i')),
          this.bars.grid, this.chartEmpty, this.preview), this.axisX);
      this.trend = el('section', 'an-card an-trend', head, plot, this.trendNote);
    }

    // The card uses the existing buckets only. Keep it out of the hit area,
    // and never compare a missing interval as though it were a measured zero.
    previewPeriod(i, refresh = false) {
      if (this.pinned && i === this.barIndex) i = null;
      if (!refresh && this.previewIndex === i) return;
      const card = this.preview, bars = this.bars.grid.children;
      bars[this.previewIndex]?.classList.remove('an-previewed');
      this.previewIndex = i;
      if (i == null || !bars[i] || this.inspect.disabled) {
        card.hidden = true;
        return;
      }
      const b = this.buckets[i], sum = total(b), a = card.children;
      if (!refresh && !this.pinned && i === this.barIndex && b.hour != null && !this.cells.grid.contains(document.activeElement)) {
        this.cells.select(b.hour, false, true);
      }
      bars[i].classList.add('an-previewed');
      text(a[0], this.periodLabel(b, true));
      text(a[1], valid(sum) ? '合计 ' + bytes(sum) : '流量缺测');
      const base = this.pinned ? total(this.buckets[this.barIndex]) : null;
      const delta = valid(sum) && valid(base) ? sum - base : null;
      text(a[2], delta != null ? (delta === 0 ? '与选中时段持平' :
        '比选中时段' + (delta > 0 ? '多 ' : '少 ') + bytes(Math.abs(delta))) :
        b.samples ? '成功率 ' + percent(b.success) : '暂无探测');
      a[2].className = delta != null ? '' : 'an-' + tone(b.success);
      const entering = card.hidden;
      card.hidden = false;
      // Place the card next to the hovered bar. Only a comparison needs
      // measuring, once per column change, to leave both bars exposed.
      const n = bars.length;
      let anchor = i, left = i * 2 >= n - 1;
      if (this.pinned) {
        const room = (card.offsetWidth + 8) * n / this.bars.grid.clientWidth;
        const pin = this.barIndex, away = i < pin;
        if ((away ? i : n - i - 1) >= room) left = away;
        else if (Math.abs(i - pin) - 1 >= room) left = !away;
        else if ((away ? n - pin - 1 : pin) >= room) {
          left = !away;
          anchor = pin;
        }
      }
      card.classList.toggle('an-left', left);
      card.style.left = (anchor + (left ? 0 : 1)) / n * 100 + '%';
      if (entering) motion()?.play(card, [{opacity:.5}, {opacity:1}], 115);
    }

    periodLabel(b, precise) {
      if (b.date) return shortDate(b.date);
      const start = Math.max(this.data.from, b.at), end = Math.min(this.data.to, b.at + 3600000);
      const finish = new Date(end).getHours() === 0 && end === b.at + 3600000 ? '24:00' : time(end).slice(-5);
      return precise ? time(start) + '–' + finish : time(b.at);
    }

    resetPeriod() {
      this.previewPeriod(null);
      this.trendKey = this.heatKey = null;
      this.pinned = false;
    }

    showPeriod() {
      const active = !!this.pinned, label = active ? '返回全部' : '时段详情';
      text(this.pinLabel, label);
      this.inspect.setAttribute('aria-label', label);
      this.inspect.setAttribute('aria-pressed', String(active));
      this.inspect.title = active ? '悬停其他柱形可比较流量，点击此处或按 Esc 返回全部' : '点击柱形或按回车，查看该时段的探测结果';
      this.trend.classList.toggle('an-pinned', active);
      for (const [i, col] of Array.from(this.bars.grid.children).entries()) {
        col.setAttribute('aria-pressed', String(active && i === this.barIndex));
      }
    }

    togglePeriod(i) {
      if (!this.buckets[i] || this.inspect.disabled) return;
      this.previewPeriod(null);
      this.pinned = !this.pinned || i !== this.barIndex;
      this.heatKey = this.pinned ? null : this.buckets[i].hour ?? null;
      this.bars.select(i, false, true);
      if (!this.pinned) {
        this.showPeriod();
        this.updateHeat(this.data);
      }
      motion()?.change(this.dayLabel);
      if (this.pinned) motion()?.change(this.pinLabel);
    }

    updateTrend(s) {
      const hourly = this.hours === 24;
      text(this.granularity, hourly ? '每小时' : '每天');
      const data = this.buckets = periodData(s);
      const n = data.length, bars = this.bars.grid;
      const peak = Math.max(...data.map(b => total(b) || 0), 0);
      const last = data.findLastIndex(b => valid(total(b)) || b.samples);
      this.chartEmpty.hidden = data.some(b => valid(total(b)));
      bars.hidden = last < 0;
      this.inspect.disabled = last < 0;
      const power = 1024 ** (peak > 0 ? Math.floor(Math.log2(peak) / 10) : 0);
      const raw = (peak || 3) / power / 3;
      const scale = 10 ** Math.floor(Math.log10(raw));
      const step = [1, 1.25, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10].find(t => t * scale >= raw) * scale;
      const unit = size(power)[1], max = step * 3 * power;
      if (!this.axisY.childElementCount) for (let i = 0; i < 4; i++) this.axisY.append(span(''));
      for (let i = 0; i < 4; i++) {
        text(this.axisY.children[i], !peak && i < 3 ? '' :
          Number(((3 - i) * step).toFixed(3)) + (i === 0 ? ' ' + unit : ''));
      }
      if (bars.childElementCount !== n) {
        bars.replaceChildren();
        for (let i = 0; i < n; i++) this.bars.add(el('i', 'an-down'), el('i', 'an-up'));
      }
      const tickCount = Math.min(n, 5);
      if (this.axisX.childElementCount !== tickCount) {
        this.axisX.replaceChildren();
        for (let i = 0; i < tickCount; i++) this.axisX.append(span(''));
      }
      for (let i = 0; i < tickCount; i++) {
        const index = Math.round(i * (n - 1) / Math.max(1, tickCount - 1));
        const b = data[index], tick = this.axisX.children[i];
        text(tick, hourly ? time(b.at).slice(-5) : shortDate(b.date));
        tick.style.left = (index + .5) * 100 / n + '%';
      }
      data.forEach((b, i) => {
        const col = bars.children[i], sum = total(b);
        col.classList.toggle('an-missing', !valid(sum));
        col.classList.toggle('an-zero', sum === 0);
        col.firstChild.style.height = (b.down || 0) / max * 100 + '%';
        col.lastChild.style.height = (b.up || 0) / max * 100 + '%';
        col.setAttribute('aria-label', this.periodLabel(b, true) + (valid(sum) ?
          ' 合计 ' + bytes(sum) + '，下载 ' + bytes(b.down) + '，上传 ' + bytes(b.up) + '，采样 ' + duration(b.ms) : ' 流量缺测') +
          '，' + probeText(b) + '，按回车切换详情');
      });
      if (last < 0) {
        this.resetPeriod();
        this.trendNote.title = '';
        Array.from(this.trendNote.children).forEach((node, i) => text(node, i ? '' : '缺测时段不计入流量'));
      } else {
        const selected = data.findIndex(b => (b.date || b.at) === this.trendKey);
        if (selected < 0) this.pinned = false;
        this.bars.select(selected < 0 ? last : selected, bars.contains(document.activeElement), selected >= 0);
      }
      if (!this.pinned) this.showPeriod();
      if (!this.preview.hidden) {
        const index = bars.children[this.previewIndex]?.matches(':hover,:focus-visible') ? this.previewIndex : null;
        this.previewPeriod(index, true);
      }
    }

    buildHeat() {
      this.heatNote = el('div', 'an-read', span(''), span(''), span(''), span('an-coverage'));
      this.cells = interactiveGrid('an-heatmap', '各小时探测成功率', 6, (i, manual) => {
        const b = this.hourData[i], a = this.heatNote.children;
        const drill = this.pinned && this.hours !== 24;
        this.heatKey = manual ? i : null;
        text(a[0], two(i) + ':00' + (drill ? '' : ' – ' + two(i + 1) + ':00'));
        text(a[1], drill ? valid(total(b)) ? '↓ ' + bytes(b.down) : '流量缺测' : b.samples ? percent(b.success) : '此时段缺测');
        a[1].className = drill ? 'an-down' : 'an-' + tone(b.success);
        text(a[2], drill && valid(total(b)) ? '↑ ' + bytes(b.up) : '');
        a[2].className = 'an-up';
        text(a[3], b.samples ? count(b.ok) + ' / ' + count(b.samples) + ' 次成功' : drill ? '暂无探测' : '');
        this.heatNote.title = two(i) + ' 时 · ' + probeText(b) + (b.samples ? ' · ' + percent(b.success) : '');
      });
      for (let i = 0; i < 24; i++) this.cells.add(span('', two(i)), span('an-hour-rate'));
      this.dayLabel = span('an-sub');
      this.dayRate = span('an-day-rate');
      const head = el('div', 'an-head', el('h3', '', '分时成功率'), this.dayLabel, this.dayRate);
      const legendRow = el('div', 'an-legend', legend('an-good', '≥99%'), legend('an-fair', '90–<99%'),
        legend('an-low', '<90%'), legend('an-hatch', '缺测'));
      this.heat = el('section', 'an-card an-heat', head, legendRow, this.cells.grid, this.heatNote);
      head.title = '在所选时段内，按每天的本地小时合并通道探测结果。';
    }

    updateHeat(s) {
      const picked = this.pinned ? this.buckets[this.barIndex] : null;
      const day = picked?.day || picked;
      this.hourData = day?.slots || s.hoursOfDay;
      text(this.dayLabel, day ? shortDate(day.date) : '本地时间');
      text(this.dayRate, day?.samples ? '当日 ' + percent(day.success) : '');
      this.dayRate.className = 'an-day-rate an-' + tone(day?.success);
      this.heat.firstChild.title = day ? '仅统计所选范围与 ' + day.date + ' 重合的时段，' + probeText(day) :
        '在所选时段内，按每天的本地小时合并通道探测结果。';
      this.hourData.forEach(({samples, ok, success}, i) => {
        const cell = this.cells.grid.children[i];
        const b = this.hourData[i];
        cell.dataset.tone = tone(success);
        text(cell.lastChild, percent(success));
        cell.setAttribute('aria-label', (day ? shortDate(day.date) + ' ' : '') + two(i) + ' 时' + (samples ?
          ' 成功率 ' + percent(success) + '，共 ' + count(samples) + ' 次，成功 ' + count(ok) + ' 次' : ' 探测缺测') +
          (day ? valid(total(b)) ? '，下载 ' + bytes(b.down) + '，上传 ' + bytes(b.up) : '，流量缺测' : ''));
      });
      const last = day ? this.hourData.findLastIndex(b => b.samples || valid(total(b))) :
        new Date(s.hourly.findLast(b => b.samples)?.at ?? s.to).getHours();
      const hour = this.heatKey ?? picked?.hour ?? Math.max(0, last);
      this.cells.select(hour, this.cells.grid.contains(document.activeElement), this.heatKey != null);
    }

    pager(label, redraw) {
      const p = {page:0};
      const step = offset => {
        p.page += offset;
        redraw();
        motion()?.change(state, offset * 4);
      };
      const state = span(''), back = button('an-back', label + '上一页', () => step(-1), icon('next'));
      state.setAttribute('role', 'status');
      const next = button('', label + '下一页', () => step(1), icon('next'));
      p.box = group('an-pages', label + '翻页', back, state, next);
      p.slice = rows => {
        const focused = document.activeElement;
        const n = Math.ceil(rows.length / pageSize);
        p.page = Math.max(0, Math.min(n - 1, p.page));
        p.box.hidden = n <= 1;
        back.disabled = !p.page;
        next.disabled = p.page >= n - 1;
        text(state, (p.page + 1) + ' / ' + n);
        if (!p.box.hidden && (focused === back || focused === next) && focused.disabled) {
          (focused === back ? next : back).focus({preventScroll:true});
        }
        return rows.slice(p.page * pageSize, (p.page + 1) * pageSize);
      };
      return p;
    }

    buildRanking(openNodes) {
      this.nodePage = this.pager('节点', () => this.updateRanking());
      this.nodeCount = span('an-sub');
      const head = el('div', 'an-head', el('h3', '', '节点表现'), this.nodeCount,
        button('an-link', '查看节点', () => openNodes(), '查看节点', icon('arrow')));
      this.nodeBody = el('tbody');
      const header = el('tr', '', el('th', '', this.openProfile ? '节点 · 对比' : '节点'));
      for (const [field, label] of [['mean', '平均延迟'], ['jitter', '波动'], ['success', '可用率'], ['durationMs', '选用时长']]) {
        const b = button('', '按' + label + '排序', () => {
          this.desc = this.order === field ? !this.desc : field === 'success' || field === 'durationMs';
          this.order = field;
          this.nodePage.page = 0;
          this.updateRanking();
        }, label, icon('sort'));
        const th = el('th', '', b);
        th.dataset.field = field;
        header.append(th);
      }
      this.nodeHeaders = header.children;
      const table = el('table', '', el('thead', '', header), this.nodeBody);
      table.setAttribute('aria-label', '节点测速与选用时长排行');
      this.noNodes = span('an-no-data', '等待节点测速或选用记录');
      const footer = el('div', 'an-card-foot', span('', '按名称回顾，可能包含同名旧线路'), this.nodePage.box);
      footer.firstChild.title='历史记录可能包含旧配置或不同目标。波动为延迟标准差，时长仅计全局选用。';
      this.ranking = el('section', 'an-card an-ranking', head, table, this.noNodes, footer);
    }

    updateRanking() {
      const {order, desc} = this;
      const rows = this.data.nodes.slice().sort((a, b) => {
        const x = a[order], y = b[order];
        if (valid(x) !== valid(y)) return valid(x) ? -1 : 1;
        return (valid(x) && x !== y ? (x - y) * (desc ? -1 : 1) : 0) ||
          b.samples - a.samples || orderNames.compare(a.name, b.name);
      });
      const focused = this.nodeBody.querySelector('.an-profile:focus')?.dataset.node;
      const index = focused ? rows.findIndex(n => n.name === focused) : -1;
      if (index !== -1) this.nodePage.page = Math.floor(index / pageSize);
      const visible = this.nodePage.slice(rows);
      text(this.nodeCount, count(rows.length) + ' 个');
      this.noNodes.hidden = !!rows.length;
      for (const th of this.nodeHeaders) {
        if (th.dataset.field === order) th.setAttribute('aria-sort', desc ? 'descending' : 'ascending');
        else th.removeAttribute('aria-sort');
      }
      const maxUse = rows.reduce((m, n) => Math.max(m, n.durationMs || 0), 0);
      while (this.nodeBody.childElementCount > visible.length) this.nodeBody.lastChild.remove();
      visible.forEach((n, i) => {
        let row = this.nodeBody.children[i];
        if (!row) {
          const name = button('an-profile', '', e => this.openProfile?.(e.currentTarget.dataset.node, this.hours),
            span('an-clipped'), icon('next'));
          name.disabled = !this.openProfile;
          name.setAttribute('aria-haspopup', 'dialog');
          row = el('tr', '', el('td', '', el('div', 'an-name', span('an-rank'), name)),
            el('td'), el('td'), el('td'), el('td', '', span(''), el('i')));
          this.nodeBody.append(row);
        }
        const cols = row.children;
        text(cols[0].firstChild.firstChild, two(this.nodePage.page * pageSize + i + 1));
        const profile = cols[0].firstChild.lastChild;
        profile.dataset.node = n.name;
        profile.title = this.openProfile ? '对比 ' + n.name + ' 与当前节点 · 近 ' + hoursLabel(this.hours) : n.name;
        profile.setAttribute('aria-label', profile.title);
        text(profile.firstChild, n.name);
        row.title = n.name + ' · ' + count(n.samples) + ' 次测速' +
          (n.samples ? ' · 最近一次' + (valid(n.latest) ? ' ' + ms(n.latest) : '未测通') : '') +
          (valid(n.durationMs) ? ' · 全局选用 ' + duration(n.durationMs) : '');
        const timeout = n.samples > 0 && !valid(n.mean);
        text(cols[1], timeout ? '未测通' : ms(n.mean));
        cols[1].className = timeout ? 'an-low' : '';
        cols[1].title = timeout ? '测速均未成功' : valid(n.mean) ? '成功测速的平均延迟' : '暂无测速记录';
        text(cols[2], ms(n.jitter));
        cols[2].title = valid(n.jitter) ? '成功延迟的标准差' : '至少两次成功测速后可计算波动';
        text(cols[3], percent(n.success));
        cols[3].className = 'an-' + tone(n.success);
        cols[3].title = n.samples ? '共 ' + count(n.samples) + ' 次测速，未测通计为失败' : '暂无测速记录';
        text(cols[4].firstChild, duration(n.durationMs));
        cols[4].title = valid(n.durationMs) ? '全局模式下观察到的选用时长' : '没有连续的全局选用记录';
        cols[4].lastChild.style.width = (maxUse ? (n.durationMs || 0) / maxUse * 87 : 0) + '%';
      });
      if (focused) {
        const saved = Array.from(this.nodeBody.querySelectorAll('.an-profile')).find(b => b.dataset.node === focused);
        (saved || this.ranking.querySelector('.an-link')).focus({preventScroll:true});
      }
    }

    buildSwitches() {
      this.switchPage = this.pager('切换记录', () => this.updateSwitches());
      this.switchCount = span('an-sub');
      this.switchList = el('ol', 'an-timeline');
      const head = el('div', 'an-head', el('h3', '', '切换记录'), this.switchCount);
      this.noSwitches = span('an-no-data', '所选时段内没有切换记录');
      const footer = el('div', 'an-card-foot', span('', '按时间倒序'), this.switchPage.box);
      this.switches = el('section', 'an-card an-switches', head, this.switchList, this.noSwitches, footer);
    }

    updateSwitches() {
      const rows = this.data.switches, visible = this.switchPage.slice(rows);
      text(this.switchCount, count(rows.length) + ' 条');
      this.noSwitches.hidden = !!rows.length;
      while (this.switchList.childElementCount > visible.length) this.switchList.lastChild.remove();
      visible.forEach((event, i) => {
        let row = this.switchList.children[i];
        if (!row) {
          row = el('li', '', el('time'), span('an-clipped'), span('an-reason'));
          this.switchList.append(row);
        }
        const stamp = time(event.at);
        text(row.firstChild, stamp);
        text(row.children[1], event.name);
        text(row.lastChild, event.reason || '切换');
        row.title = stamp + ' · ' + event.name + ' · ' + (event.reason || '切换');
      });
    }

    buildStorage() {
      this.storageLabel = span('');
      this.storageNote = span('an-sub');
      this.retention = el('select');
      this.retention.setAttribute('aria-label', '历史保留时长');
      for (const d of [0, 1, 7, 30]) {
        const option = el('option', '', d ? d + ' 天' : '仅本次运行');
        option.value = d;
        this.retention.append(option);
      }
      this.retention.addEventListener('change', () => {
        const next = +this.retention.value;
        this.retention.value = this.data.retention;
        if (next === this.data.retention) return;
        if (!this.data.retention) return this.confirm('开始在本机保留记录？',
          '现有的临时记录会被清除。从现在起，新记录将在本机保留 ' + next + ' 天。',
          '确认更改', () => this.saveRetention(next));
        if (next > this.data.retention) return this.saveRetention(next);
        this.confirm(next ? '缩短保留时长？' : '改为仅本次运行？',
          next ? '超过 ' + next + ' 天的历史记录将被删除，删除后无法恢复。' :
            '这会清空当前及已保存在本机的历史记录。此后只在内存中记录，退出程序后丢弃。',
          '确认更改', () => this.saveRetention(next));
      });
      const clear = button('an-clear', '清空分析记录', () => {
        this.confirm('清空全部分析记录？', '所有时段的流量、通道探测、节点测速和切换记录都将删除，无法恢复。保留时长设置不变。',
          '全部清空', () => {
            const saved = this.history.clear();
            this.nodePage.page = this.switchPage.page = 0;
            this.resetPeriod();
            this.refresh(true);
            this.notify(saved ? '已清空分析记录' : '已清空内存记录，磁盘上的记录可能仍然存在');
          });
      }, icon('remove'), '清空记录');
      this.storage = el('div', 'an-storage', icon('disk'), this.storageLabel, this.storageNote,
        el('label', '', '保留时长', this.retention), clear);
      this.dialogTitle = el('h3');
      this.dialogTitle.id = 'anConfirmTitle';
      this.dialogBody = el('p');
      this.dialogBody.id = 'anConfirmBody';
      const cancel = button('', '取消', () => this.dialog.close());
      this.confirmBtn = button('an-ok', '确认', () => {
        const action = this.action;
        this.dialog.close();
        action?.();
      });
      this.dialog = el('dialog', 'an-dialog', this.dialogTitle, this.dialogBody,
        el('div', '', cancel, this.confirmBtn));
      this.dialog.setAttribute('aria-labelledby', this.dialogTitle.id);
      this.dialog.setAttribute('aria-describedby', this.dialogBody.id);
      this.dialog.addEventListener('keydown', e => e.stopPropagation());
      this.dialog.addEventListener('close', () => { if (!this.dialog.open) this.action = null; });
    }

    saveRetention(days) {
      const saved = this.history.setRetention(days);
      this.refresh(true);
      this.notify(!saved ? '保留设置仅在本次运行生效，磁盘上的记录可能仍然存在' :
        days ? '已设为保留 ' + days + ' 天' : '仅在本次运行中保留记录');
    }

    confirm(title, body, label, action) {
      this.action = action;
      text(this.dialogTitle, title);
      text(this.dialogBody, body);
      text(this.confirmBtn, label);
      this.confirmBtn.setAttribute('aria-label', label);
      this.dialog.showModal();
    }

    refresh(force = false) {
      const now = performance.now();
      if (!force && now - this.lastDraw < 5000) return;
      // A modal restores its opener by DOM identity. Leave its row untouched
      // until focus returns so a live re-sort cannot substitute another node.
      if (document.hidden || this.root.closest('[hidden], [data-suspended]') || document.querySelector('dialog:modal')) {
        if (force) this.lastDraw = -Infinity;
        return;
      }
      this.lastDraw = now;
      const s = this.data = this.history.summary(this.hours);
      this.updateHeader(s);
      this.updateTrend(s);
      if (!this.pinned) this.updateHeat(s);
      this.updateRanking();
      this.updateSwitches();
      text(this.storageLabel, s.retention ? '本机历史' : '仅本次运行');
      text(this.storageNote, !s.retention ? '关闭程序后丢弃' : !s.persistent ? '无法写入本机，暂存于内存' :
        valid(s.sizeBytes) ? '约 ' + bytes(s.sizeBytes) : '数据保存在本机');
      this.storageNote.classList.toggle('an-fair', !!s.retention && !s.persistent);
      if (this.retention.value !== String(s.retention)) this.retention.value = s.retention;
    }
  }
  return Analytics;
})();
