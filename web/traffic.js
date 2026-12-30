'use strict';

// All rates are bytes per second. Only this page's last hour is retained, in memory.
class TrafficChart {
  constructor() {
    const byId = id => document.getElementById(id);
    this.plot = byId('plot');
    this.canvas = byId('chart');
    this.span = byId('span');
    this.empty = byId('emptyChart');
    this.tip = byId('plotTip');
    this.tip.style.pointerEvents = 'none';
    this.rates = ['down', 'up'].map(id => [byId(id), byId(id + 'Unit')]);
    this.colors = ['#82DAFF', '#C5A7FF'];
    this.theme = null;
    this.samples = [];
    this.startedAt = null;
    this.pointer = this.pinnedAt = null;
    this.focusHint = false;
    // Reuse the static layer while hovering, even with 3,600 pairs of measurements.
    this.layer = document.createElement('canvas');
    this.inspectEvents();
    this.sizeObserver = new ResizeObserver(() => this.draw());
    this.sizeObserver.observe(this.plot);
    window.addEventListener('resize', () => this.draw());
    document.addEventListener('visibilitychange', () => {
      if (document.hidden) this.releaseView();
      else this.draw();
    });
    this.draw();
  }

  inspectEvents() {
    // The tooltip moves many times per second. Keep the same three rows and
    // position them from the crosshair, without measuring their layout again.
    const head = document.createElement('div');
    this.stamp = document.createElement('time');
    this.hint = document.createElement('span');
    head.append(this.stamp, this.hint);
    this.tip.replaceChildren(head);
    this.tip.setAttribute('aria-hidden','true');
    this.readings = ['下载','上传'].map(name => {
      const row = document.createElement('div');
      const key = document.createElement('span');
      const value = document.createElement('strong');
      key.textContent = name;
      row.append(key, value);
      this.tip.append(row);
      return value;
    });
    const help = document.createElement('span');
    help.id = 'plotHelp';
    help.hidden = true;
    help.textContent = '左右键逐条查看，Home 和 End 查看首尾，翻页键快进或快退。点击、回车或空格固定时间，再按一次或 Esc 返回实时。';
    this.plot.append(help);
    this.canvas.tabIndex = -1;
    this.canvas.setAttribute('role','slider');
    this.canvas.setAttribute('aria-label','实时流量采样');
    this.canvas.setAttribute('aria-describedby',help.id);
    this.canvas.setAttribute('aria-valuemin','1');
    this.canvas.setAttribute('aria-orientation','horizontal');

    this.span.addEventListener('change', () => { this.resetCursor(); this.draw(); });
    this.plot.addEventListener('pointermove', e => {
      if (!this.view || this.pinnedAt != null || e.pointerType === 'touch') return;
      this.pointer = this.localX(e);
      this.focusHint = false;
      if (!this.hoverFrame) this.hoverFrame = requestAnimationFrame(() => {
        this.hoverFrame = 0;
        this.overlay();
      });
    });
    const leave = () => {
      if (this.pointer == null || this.pinnedAt != null) return;
      this.resetCursor();
      this.overlay();
    };
    this.plot.addEventListener('pointerleave', leave);
    this.plot.addEventListener('pointercancel', leave);
    this.canvas.addEventListener('click', e => {
      if (!this.view) return;
      if (this.pinnedAt != null) {
        this.resetCursor();
      } else {
        const hit = e.detail || e.pointerType ? this.atX(this.localX(e)) : this.latest();
        if (!hit?.point) return;
        this.canvas.focus({preventScroll:true});
        this.pinnedAt = hit.point.time;
        this.pointer = null;
      }
      this.accessible();
      this.overlay();
    });
    this.canvas.addEventListener('focus', () => {
      if (this.view && this.canvas.matches(':focus-visible')) {
        this.focusHint = true;
        this.overlay();
      }
    });
    this.canvas.addEventListener('blur', () => {
      if (this.view) { this.resetCursor(); this.accessible(); this.overlay(); }
    });
    this.canvas.addEventListener('keydown', e => {
      if (!this.view || e.defaultPrevented || e.isComposing || e.altKey || e.ctrlKey || e.metaKey) return;
      const {points} = this.view;
      const last = points.length - 1, step = Math.max(1, Math.ceil(points.length / 10));
      const hover = this.atX(this.pointer);
      const index = this.pinnedAt == null ? hover?.index ?? last : this.nearest(this.pinnedAt);
      const gap = hover && !hover.point;
      const before = gap && hover.time > points[index].time ? index : index - 1;
      const after = gap && hover.time < points[index].time ? index : index + 1;
      const keys = {ArrowLeft:before, ArrowDown:before, ArrowRight:after, ArrowUp:after,
        Home:0, End:last, PageDown:index-step, PageUp:index+step};
      if (e.key === 'Escape' || e.key === 'Enter' || e.key === ' ') {
        if (e.key === 'Escape' && !this.focusHint && this.pinnedAt == null && this.pointer == null) return;
        e.preventDefault();
        if (e.repeat) return;
        if (e.key === 'Escape' || this.pinnedAt != null) this.resetCursor();
        else if (!gap) { this.pinnedAt = points[index].time; this.pointer = null; }
      } else if (Object.hasOwn(keys,e.key)) {
        e.preventDefault();
        this.pinnedAt = points[Math.max(0, Math.min(last, keys[e.key]))].time;
        this.pointer = null;
      } else return;
      this.accessible();
      this.overlay();
    });
  }

  resetCursor() {
    if (this.hoverFrame) cancelAnimationFrame(this.hoverFrame);
    this.hoverFrame = 0;
    this.pointer = this.pinnedAt = null;
    this.focusHint = false;
    this.tip.hidden = true;
    delete this.plot.dataset.inspect;
  }

  releaseView() {
    this.resetCursor();
    this.view = null;
  }

  localX(e) {
    const r = this.plot.getBoundingClientRect();
    return r.width ? (e.clientX - r.left) * this.plot.clientWidth / r.width : null;
  }

  nearest(time) {
    const {points} = this.view;
    let lo = 0, hi = points.length - 1;
    while (lo < hi) {
      const mid = (lo + hi) >> 1;
      if (points[mid].time < time) lo = mid + 1;
      else hi = mid;
    }
    return lo && time - points[lo - 1].time < points[lo].time - time ? lo - 1 : lo;
  }

  latest() {
    const {points} = this.view;
    return {point:points.at(-1), index:points.length - 1};
  }

  atX(pos) {
    const {left, right, start, duration, points} = this.view;
    if (pos == null || pos < left - 4 || pos > right + 8 || right <= left) return null;
    pos = Math.max(left, Math.min(right, pos));
    const time = start + (pos - left) * duration / (right - left);
    const index = this.nearest(time);
    if (Math.abs(points[index].time - time) > 850) return {pos,time,index};
    return {point:points[index],index};
  }

  cursor() {
    const index = this.nearest(this.pinnedAt);
    return {point:this.view.points[index],index};
  }

  describe({point,index,time}) {
    const t = point?.time ?? time;
    const {points} = this.view;
    const adjacent = p => p && Math.floor(p.time / 1000) === Math.floor(t / 1000);
    const fraction = point && (adjacent(points[index-1]) || adjacent(points[index+1]));
    const stamp = new Date(t).toTimeString().slice(0,8) +
      (fraction ? '.' + String(t % 1000).padStart(3,'0') : '');
    const values = [0,1].map(i => point?.values[i] == null ? '未采样' : TrafficChart.format(point.values[i]).join(' '));
    return {stamp,values};
  }

  accessible() {
    const set = (key, value) => {
      if (this.canvas.getAttribute(key) !== String(value)) this.canvas.setAttribute(key, value);
    };
    const tab = this.view ? 0 : -1;
    if (this.canvas.tabIndex !== tab) this.canvas.tabIndex = tab;
    set('aria-disabled', !this.view);
    set('aria-valuemax', this.view?.points.length || 1);
    let label = this.empty.textContent, n = 1;
    if (this.view) {
      const pinned = this.pinnedAt != null;
      const hit = pinned ? this.cursor() : this.latest();
      const {stamp,values} = this.describe(hit);
      n = hit.index + 1;
      label = (pinned ? '已固定 ' : '最新样本 ') + stamp + '，下载 ' + values[0] + '，上传 ' + values[1];
    }
    set('aria-valuenow', n);
    set('aria-valuetext', label);
  }

  static unit(value) {
    return value === 0 ? 1 : Math.max(0, Math.min(4, Math.floor(Math.log2(value) / 10)));
  }

  static format(value) {
    if (value == null) return ['—', ''];
    const index = TrafficChart.unit(value);
    const n = value / (1024 ** index);
    return [n.toFixed(!index || n >= 1000 ? 0 : n >= 100 ? 1 : 2), TrafficChart.units[index]];
  }

  sample(down, up) {
    const time = Date.now();
    const values = [down, up].map(v => Number.isFinite(v) && v >= 0 ? v : null);
    const log = this.samples;
    const last = log[log.length - 1];
    if (!last || time < last.time) {
      this.resetCursor();
      log.length = 0; // Local clock moved backwards.
      this.startedAt = null;
    }
    if (this.startedAt == null && values.some(v => v != null)) this.startedAt = time;
    // A reconnect can release several buffered messages in one burst. Do not
    // project them backwards over a real pause, or fabricate intervening zeros.
    if (log.length && time - last.time < 250) log.pop();
    log.push({time, values});
    while (log[0].time < time - 3600000 || log.length > 4096) log.shift();
    this.draw();
  }

  setHidden(hidden,release) {
    this.hidden=hidden;
    if (!hidden) return;
    this.releaseView();
    if (release && this.canvas.width!==1) {
      for (const el of [this.canvas,this.layer]) el.width=el.height=1;
    }
  }

  draw() {
    if (this.hidden || document.hidden) return;
    const glass=document.body?.dataset?.proUi==='1';
    const theme=glass?'prism-'+document.body.dataset.prismTheme:document.documentElement.dataset.theme||'midnight';
    if (theme!==this.theme) {
      this.theme=theme;
      const style=getComputedStyle(glass?this.plot:document.documentElement);
      const color=(prop,fallback)=>{
        const value=style.getPropertyValue(prop).trim();
        return /^#[a-f0-9]{6}$/i.test(value)?value:fallback;
      };
      this.colors=[color('--cyan','#82daff'),color('--purple','#c5a7ff')];
      this.axis=color('--muted','#a0b5cc');
    }
    const w = this.plot.clientWidth, h = this.plot.clientHeight;
    const last = this.samples[this.samples.length - 1];
    const now = Date.now();
    const fresh = last && now >= last.time && now - last.time < 2200;
    this.rates.forEach(([label, unit], i) => {
      const pair = TrafficChart.format(fresh ? last.values[i] : null);
      label.textContent = pair[0];
      unit.textContent = pair[1];
    });
    if (w < 100 || h < 58) { this.releaseView(); return; }

    const dpr = window.devicePixelRatio || 1;
    for (const el of [this.canvas, this.layer]) {
      const width = Math.round(w * dpr), height = Math.round(h * dpr);
      if (el.width !== width) el.width = width;
      if (el.height !== height) el.height = height;
    }
    const ctx = this.layer.getContext('2d');
    ctx.setTransform(this.layer.width / w, 0, 0, this.layer.height / h, 0, 0);
    ctx.clearRect(0, 0, w, h);

    const windowMs = Number(this.span.value) * 1000;
    const end = fresh ? last.time : now;
    const history = this.samples.filter(p => p.time >= end - windowMs && p.time <= end);
    const first = history.find(p => p.values.some(v => v != null));
    this.empty.hidden = !!first;
    this.empty.textContent = last ? '暂无流量样本，等待重连' : '等待流量样本';
    if (!first) {
      this.span.title = '';
      this.releaseView();
      this.accessible();
      this.overlay();
      return;
    }

    // During warm-up, fit the observed history. Once the selected period is
    // filled, never zoom past gaps: missing measurements must remain visible.
    // The oldest retained sample may be slightly newer than the one-hour cut.
    const elapsed = end - this.startedAt;
    const full = elapsed >= windowMs;
    const duration = full ? windowMs : Math.max(1, end - first.time);
    const start = end - duration;
    const points = history.filter(p => p.time >= start);
    let peak = 0;
    for (const p of points) peak = Math.max(peak, p.values[0] || 0, p.values[1] || 0);
    const index = TrafficChart.unit(peak);
    const unit = 1024 ** index;
    const ticks = h >= 130 ? 4 : h >= 94 ? 3 : 2;
    const target = (peak ? peak * 1.06 / unit : 1) / ticks;
    const power = 10 ** Math.floor(Math.log10(target));
    const step = power * [1, 1.25, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10].find(n => n * power >= target);
    const ceiling = step * ticks * unit;
    const maxLabel = +(ticks * step).toFixed(2) + ' ' + TrafficChart.units[index];
    const font = w < 430 || h < 145 ? 11 : (w >= 710 ? 13 : 12);
    ctx.font = font + 'px "Segoe UI", "Microsoft YaHei UI", sans-serif';
    const left = Math.ceil(ctx.measureText(maxLabel).width) + 11;
    const right = w - 16, top = 10, bottom = h - 25;
    const x = t => left + (right - left) * (t - start) / duration;
    const y = v => bottom - (bottom - top) * v / ceiling;
    this.view = {w, h, left, right, top, bottom, start, duration, points, x, y};
    this.plot.classList.toggle('compact-tip', h < 94);
    this.plot.classList.toggle('slim-tip', h < 72);
    // Time is the only key we retain, never an array position or a stale
    // sample. A rolling window or a coalesced update can evict this reading.
    if (this.pinnedAt != null && points[this.nearest(this.pinnedAt)].time !== this.pinnedAt)
      this.resetCursor();
    this.accessible();
    ctx.textAlign = 'right';
    ctx.textBaseline = 'middle';
    ctx.fillStyle = this.axis;
    ctx.lineWidth = 1;
    for (let i = 0; i <= ticks; i++) {
      const yy = bottom + (top - bottom) * i / ticks;
      ctx.fillText(i === ticks ? maxLabel : String(+(i * step).toFixed(2)), left - 10, yy);
      ctx.strokeStyle = this.axis+(i?'54':'38');
      ctx.setLineDash(i ? [2, 4] : []);
      ctx.beginPath();
      ctx.moveTo(left, yy);
      ctx.lineTo(right, yy);
      ctx.stroke();
    }
    ctx.setLineDash([]);
    this.timeLabels(ctx, full);
    for (let i = 0; i < 2; i++) this.series(ctx, i);
    this.overlay();
  }

  timeLabels(ctx, full) {
    const {w, h, left, right, duration} = this.view;
    const seconds = Math.round(duration / 1000);
    const age = s => s === 3600 ? '1h' : s < 60 ? s + 's' : Math.floor(s / 60) + 'm' + (s % 60 ? (s % 60) + 's' : '');
    const label = full ? '-' + (seconds === 60 ? '60s' : age(seconds))
                       : seconds ? '已采样 ' + age(seconds) : '首个样本';
    this.span.title = full ? '滚动显示所选时间范围' : '本次会话已采集的时间范围：' + age(seconds);
    ctx.fillStyle = this.axis;
    ctx.textAlign = 'left';
    const firstX = full ? Math.max(0, left - ctx.measureText(label).width / 2) : 0;
    ctx.fillText(label, firstX, h - 8);
    const occupied = firstX + ctx.measureText(label).width + 10;
    ctx.textAlign = 'center';
    const divisions = Math.min(w >= 395 ? 4 : 2, seconds);
    for (let i = 1; i < divisions; i++) {
      const s = Math.round(seconds * (divisions - i) / divisions);
      const tick = '-' + age(s);
      const xx = right - s * 1000 / duration * (right - left);
      if (xx - ctx.measureText(tick).width / 2 >= occupied && xx < right - 40) ctx.fillText(tick, xx, h - 8);
    }
    ctx.fillText('现在', right, h - 8);
  }

  series(ctx, i) {
    const {points, top, bottom, x, y} = this.view;
    const color = this.colors[i];
    const fill = ctx.createLinearGradient(0, top, 0, bottom);
    fill.addColorStop(0, color+(i?'4d':'60'));
    fill.addColorStop(1, color+'08');
    ctx.lineWidth = 2;
    ctx.lineJoin = 'round';
    ctx.lineCap = 'round';
    let previous = null, path, firstX;
    const finish = () => {
      if (!previous) return;
      if (previous.x === firstX) {
        this.dot(ctx, firstX, previous.y, color, 2.2);
      } else {
        ctx.strokeStyle = color;
        ctx.stroke(path);
        path.lineTo(previous.x, bottom);
        path.lineTo(firstX, bottom);
        path.closePath();
        ctx.fillStyle = fill;
        ctx.fill(path);
      }
      previous = null;
    };
    // Use a harmonic-mean tangent between consecutive rises (or falls), and
    // a horizontal tangent at measured extrema. This cannot introduce peaks.
    const tangent = (a, b) => a * b > 0 ? 2 * a * b / (a + b) : 0;
    for (let k = 0; k < points.length; k++) {
      const point = points[k];
      const v = point.values[i];
      if (v == null || (previous && point.time - previous.time > 1800)) finish();
      if (v == null) continue;
      const xx = x(point.time), yy = y(v);
      let slope = null;
      if (!previous) {
        path = new Path2D();
        firstX = xx;
        path.moveTo(xx, yy);
      } else {
        const dx = xx - previous.x;
        if (dx < 2) path.lineTo(xx, yy);
        else {
          slope = (yy - previous.y) / dx;
          const next = points[k + 1];
          const follows = next && next.values[i] != null && next.time - point.time <= 1800;
          const a = previous.slope == null ? slope : tangent(previous.slope, slope);
          const b = follows ? tangent(slope, (y(next.values[i]) - yy) / (x(next.time) - xx)) : slope;
          path.bezierCurveTo(previous.x + dx/3, previous.y + a*dx/3, xx - dx/3, yy - b*dx/3, xx, yy);
        }
      }
      previous = {time:point.time, x:xx, y:yy, slope};
    }
    const tail = previous;
    finish();
    if (tail) this.dot(ctx, tail.x, tail.y, color, 3.6);
  }

  dot(ctx, x, y, color, radius) {
    ctx.beginPath();
    ctx.arc(x, y, radius, 0, Math.PI * 2);
    ctx.fillStyle = color;
    ctx.fill();
    if (radius > 3) {
      ctx.beginPath();
      ctx.arc(x, y, radius * .55, 0, Math.PI * 2);
      ctx.fillStyle = '#F5FBFF';
      ctx.fill();
    }
  }

  overlay() {
    if (this.hidden || document.hidden) return;
    const canvas = this.canvas, ctx = canvas.getContext('2d');
    ctx.resetTransform();
    ctx.clearRect(0, 0, canvas.width, canvas.height);
    ctx.drawImage(this.layer, 0, 0);
    if (!this.view) return;
    const {w,h,top,bottom,x,y} = this.view;
    const pinned = this.pinnedAt != null;
    const hit = pinned ? this.cursor() : this.focusHint ? this.latest() : this.atX(this.pointer);
    if (!hit) {
      this.tip.hidden = true;
      delete this.plot.dataset.inspect;
      return;
    }
    const {point} = hit;
    const xx = point ? x(point.time) : hit.pos;
    ctx.setTransform(canvas.width / w, 0, 0, canvas.height / h, 0, 0);
    ctx.strokeStyle = pinned ? this.colors[0] : point ? this.colors[0]+'aa' : this.axis+'9c';
    ctx.lineWidth = 1;
    if (pinned) {
      ctx.fillStyle = this.colors[0] + '18';
      ctx.fillRect(xx-4,top,8,bottom-top);
      ctx.fillStyle = this.colors[0];
      ctx.beginPath();
      ctx.moveTo(xx-4,top-4);
      ctx.lineTo(xx+4,top-4);
      ctx.lineTo(xx,top+1);
      ctx.fill();
    } else ctx.setLineDash([3,3]);
    ctx.beginPath();
    ctx.moveTo(xx, top);
    ctx.lineTo(xx, bottom);
    ctx.stroke();
    ctx.setLineDash([]);
    const {stamp,values} = this.describe(hit);
    const show = (el, value) => { if (el.textContent !== value) el.textContent = value; };
    show(this.stamp,stamp);
    show(this.hint, pinned ? '已固定 ×' : !point ? '无记录' : this.focusHint ? '回车固定' : '点击固定');
    for (let i = 0; i < 2; i++) {
      const v = point?.values[i];
      if (v != null) {
        this.dot(ctx, xx, y(v), this.colors[i]+'3d', pinned ? 8 : 6);
        this.dot(ctx, xx, y(v), this.colors[i], pinned ? 4.6 : 3.8);
      }
      show(this.readings[i],values[i]);
    }
    const status = pinned ? 'pinned' : point ? 'hover' : 'gap';
    if (this.plot.dataset.inspect !== status) this.plot.dataset.inspect = status;
    // Keep the tooltip on the same side when scrubbing around the centre.
    // Its width plus the gap never exceeds 195 px or half the plot.
    const inset = Math.min(195,w/2);
    const onLeft = this.tip.hidden ? xx > w/2 :
      this.tip.classList.contains('on-left') ? xx >= inset : xx > w-inset;
    this.tip.classList.toggle('on-left',onLeft);
    this.tip.style.left = xx + 'px';
    this.tip.hidden = false;
  }
}
TrafficChart.units = ['B/s', 'KB/s', 'MB/s', 'GB/s', 'TB/s'];
