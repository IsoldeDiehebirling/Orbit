'use strict';

// Volatile snapshots only. Requests carry no filters, names, or addresses.
const OrbitConnections = (() => {
  const LIMIT = 250, PERIOD = 3000, CLOSE_TIMEOUT = 27000, GRANT_LIFETIME = 40000;
  const opaqueKey = value => typeof value === 'string' && /^[a-f0-9]{32}$/.test(value);
  const searchHelp = '仅在本机搜索，多个关键词用空格分隔。按 ↓ 进入列表，Esc 清空搜索词 (Ctrl+F 或 /)';
  const empty = '—', unknown = '未知应用';
  // A display label may be trimmed, stripped of a path or anonymized.
  // Only unmodified, native process basenames can seed an application rule.
  const appNames = new WeakSet();
  // EngineApi.Host emits canonical public DNS names only. A display string
  // repaired by clean(), a placeholder, or a URL can never seed a preview.
  function labHost(host) {
    if (host.length < 4 || host.length > 253 || !/^[a-z0-9.-]+$/.test(host) ||
        /[a-z0-9-]{32}|(?:[0-9]{1,3}[.-]){3}[0-9]{1,3}/.test(host)) return false;
    const parts = host.split('.'), last = parts.at(-1);
    return parts.length > 1 && parts.every(p => p && p.length <= 63 && !p.startsWith('-') && !p.endsWith('-')) &&
      /^(?:[a-z]{2,63}|xn--[a-z0-9-]{2,59})$/.test(last) &&
      !['local','localhost','lan','arpa','internal','home','localdomain','corp','intranet'].includes(last);
  }
  const collate = new Intl.Collator('zh-CN', {numeric:true, sensitivity:'base'});
  const startedAt = new Intl.DateTimeFormat('zh-CN', {dateStyle:'short',timeStyle:'medium',hour12:false});
  const digits = new Intl.NumberFormat('zh-CN');
  // Standalone previews don't load the shell's motion controller.
  const motion = () => typeof OrbitMotion === 'undefined' ? null : OrbitMotion;
  const fields = [
    ['app','应用'], ['host','目标域名'], ['network','协议'], ['chain','连接链路'],
    ['rule','规则'], ['down','下载'], ['up','上传'], ['total','总流量'], ['age','时长']
  ];
  const rates = new Map([['down','下行'], ['up','上行'], ['total','总速率']]);
  const outbound = new Map([
    ['http','HTTP'], ['https','HTTPS'], ['socks5','SOCKS5'], ['ss','Shadowsocks'],
    ['vmess','VMess'], ['vless','VLESS'], ['trojan','Trojan'], ['direct','直连'],
    ['anytls','AnyTLS'], ['hysteria','Hysteria'], ['hysteria2','Hysteria 2'], ['tuic','TUIC']
  ]);
  // These describe rule types only. A source line must come from the backend.
  const supportsLine = rule => rule === 'Domain' || rule === 'DomainSuffix';
  const rules = new Map([
    ['domain','按完整的目标域名匹配。'],
    ['domainsuffix','按目标域名的后缀匹配。'],
    ['domainkeyword','按目标域名中包含的关键词匹配。'],
    ['domainwildcard','按目标域名是否符合通配符模式匹配。'],
    ['domainregex','按目标域名是否符合正则表达式匹配。'],
    ['geosite','按目标域名所属的网站分类匹配。'],
    ['geoip','按目标 IP 所属的地区或地址类别匹配。'],
    ['srcgeoip','按来源 IP 所属的地区或地址类别匹配。'],
    ['ipcidr','按目标 IP 是否落在指定网段内匹配。'],
    ['ipcidr6','按目标 IPv6 地址所属的网段匹配。'],
    ['srcipcidr','按来源 IP 所属的网段匹配。'],
    ['ipsuffix','按目标 IP 地址末尾指定数量的二进制位匹配。'],
    ['srcipsuffix','按来源 IP 地址末尾指定数量的二进制位匹配。'],
    ['srcport','按来源端口匹配。'],
    ['dstport','按目标端口匹配。'],
    ['inport','按接收连接的本地监听端口匹配。'],
    ['processname','按发起连接的进程名称匹配。'],
    ['processnamewildcard','按进程名称是否符合通配符模式匹配。'],
    ['processnameregex','按进程文件名是否符合正则表达式匹配。'],
    ['processpath','按发起连接的程序路径匹配。'],
    ['network','按 TCP、UDP 等传输协议匹配。'],
    ['ruleset','按指定规则集中的条件匹配。'],
    ['and','指定的所有条件都满足时匹配。'],
    ['or','指定条件中至少有一项满足时匹配。'],
    ['not','指定条件不满足时匹配。'],
    ['match','无条件匹配，常用作其他规则未命中时的兜底。']
  ]);
  const icons = {
    close:'M5 5l14 14M5 19 19 5',
    disconnect:'M7 3v3M3 7h3M17 21v-3M21 17h-3M9 13l-2 2m4 0-2 2m-3-6 7 7-1 1a5 5 0 0 1-7-7zM18 13l-7-7 1-1a5 5 0 1 1 7 7z',
    route:'M6 9a3 3 0 1 1 0-6 3 3 0 0 1 0 6Zm12 12a3 3 0 1 1 0-6 3 3 0 0 1 0 6ZM9 6h8a3 3 0 0 1 0 6H7a3 3 0 0 0 0 6h8',
    refresh:'M3 11a9 9 0 0 1 16-5l2 3m0-6v6h-6M21 13a9 9 0 0 1-16 5l-2-3m0 6v-6h6',
    pause:'M8 5v14M16 5v14', play:'M6 4v16l13-8Z',
    eye:'M2 12Q12-4 22 12 12 28 2 12ZM15 12a3 3 0 1 0-6 0 3 3 0 0 0 6 0',
    blind:'m3 3 18 18M9 5.3Q16 3 22 12q-1 2-3 4M5 8l-3 4q6 9 14 6M10 10a3 3 0 0 0 4 4',
    search:'M17 10a7 7 0 1 1-14 0 7 7 0 1 1 14 0Zm-2 5 6 6',
    reset:'M4 10a8 8 0 1 1 1 7M4 4v6h6',
    sort:'M12 4v16m-6-6 6 6 6-6',
    links:'M9 8V6a4 4 0 0 1 8 0v5a4 4 0 0 1-5 4m3 1v2a4 4 0 0 1-8 0v-5a4 4 0 0 1 5-4',
    apps:'M3 3h7v7H3Zm11 0h7v7h-7ZM3 14h7v7H3Zm11 0h7v7h-7Z',
    pulse:'M2 12h5l3-8 4 16 3-8h5',
    filter:'M3 5h18l-7 8v5l-4 2v-7Z',
    down:'M12 3v13m-5-5 5 5 5-5M4 16v4h16v-4',
    up:'M12 16V3M7 8l5-5 5 5M4 16v4h16v-4',
    warn:'M12 3 2 20h20Zm0 6v5m0 3v.1',
    power:'M12 3v9M7 6a8 8 0 1 0 10 0',
    shield:'M12 2 3 6v5q0 7 9 11 9-4 9-11V6Zm-4 10 3 3 5-6',
    lock:'M5 10h14v11H5Zm3 0V7a4 4 0 0 1 8 0v3m-4 4v3'
  };
  function make(tag, cls, ...children) {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    e.append(...children);
    return e;
  }
  const span = (cls, value = '') => make('span', cls, value);
  function put(node, value) {
    if (node.textContent !== value) node.textContent = value;
  }
  function icon(key) {
    const ns = 'http://www.w3.org/2000/svg';
    const svg = document.createElementNS(ns, 'svg'), path = document.createElementNS(ns, 'path');
    svg.setAttribute('aria-hidden','true');
    svg.setAttribute('viewBox','0 0 24 24');
    path.setAttribute('d', icons[key]);
    svg.append(path);
    return svg;
  }
  function button(cls, label, key, onclick) {
    const b = make('button', cls, icon(key), span('',label));
    b.type = 'button';
    b.addEventListener('click', onclick);
    return b;
  }
  function setLabel(b, label, key, pressed) {
    b.firstChild.firstChild.setAttribute('d', icons[key]);
    put(b.lastChild, label);
    b.setAttribute('aria-pressed', String(pressed));
  }
  const number = n => Number.isFinite(n) && n >= 0;
  const clean = x => typeof x === 'string' ? x.replace(/[\u0000-\u001f\u007f\u202a-\u202e\u2066-\u2069]/g,'').trim().slice(0,512) : '';
  const two = n => String(n).padStart(2,'0');
  const clock = date => [date.getHours(), date.getMinutes(), date.getSeconds()].map(two).join(':');
  function age(ms) {
    if (!number(ms)) return empty;
    const seconds = Math.floor(ms/1000), minutes = Math.floor(seconds/60), h = Math.floor(minutes/60);
    return two(h) + ':' + two(minutes%60) + ':' + two(seconds%60);
  }
  function size(bytes) {
    if (!number(bytes)) return [empty, ''];
    const i = bytes < 1 ? 0 : Math.min(6, Math.floor(Math.log2(bytes)/10)), value = bytes/1024**i;
    return [value.toFixed(!i || value >= 100 ? 0 : value >= 10 ? 1 : 2), ['B','KB','MB','GB','TB','PB','EB'][i]];
  }
  function rate(value) {
    if (!number(value)) return [empty,''];
    if (value > 0 && value < 1) return ['<1','B/s'];
    const [amount,unit] = size(value);
    return [amount,unit + '/s'];
  }
  const describeRate = n => rate(n).join(' ').trim();
  const counter = n => Number.isSafeInteger(n) && n >= 0;
  const stateOf = row => !row.speed ? '待采样' : row.speed.total ? '传输中' : '无流量';
  function normalize(r, now) {
    const host = clean(r.host);
    // A rule or chain can repeat the destination. Never expose that copy either.
    const label = value => {
      const s = clean(value);
      return host && host !== empty && host !== '已隐藏' && s.toLowerCase().includes(host.toLowerCase()) ? '' : s;
    };
    const app = label(r.app).split(/[\\/]/).pop() || unknown;
    const transport = label(r.network).toUpperCase();
    const network = transport === 'TCP' || transport === 'UDP' ? transport : empty;
    const chain = label(r.chain) || empty, type = label(r.rule);
    // Never retain rulePayload. The host, chain and draft do not identify a rule.
    const rule = /^[A-Za-z][A-Za-z0-9_-]{0,39}$/.test(type) ? type : empty;
    const ruleLine = rule === r.rule && supportsLine(rule) &&
      Number.isInteger(r.ruleLine) && r.ruleLine >= 1 && r.ruleLine <= 512 ? r.ruleLine : 0;
    const down = number(r.down) ? r.down : null, up = number(r.up) ? r.up : null;
    const total = down !== null && up !== null ? down+up : null;
    const started = number(r.started) && r.started > 0 && r.started <= now ? r.started : null;
    const row = {app, host, network, chain, rule, ruleLine, down, up, total, started, age:started ? now-started : null};
    if (r.app === app && network !== empty) appNames.add(row);
    return row;
  }
  // A different row's destination can also be repeated in a label or a
  // retained filter. Strip address-shaped repeats before either reaches UI.
  function guardLabels(rows,apps,chains) {
    const hosts = [...new Set(rows.map(r => r.host.toLowerCase()).filter(s => s.length >= 3 && /[.:]/.test(s)))];
    const repeats = value => {
      if (!/[.:]/.test(value)) return false;
      const lower = value.toLowerCase();
      return hosts.some(host => lower.includes(host));
    };
    for (const r of rows) {
      if (repeats(r.app)) r.app = unknown;
      if (repeats(r.chain)) r.chain = empty;
    }
    if (repeats(apps.value)) apps.value = '';
    if (repeats(chains.value)) chains.value = '';
  }
  function menu(label, onchange) {
    const select = make('select','');
    select.setAttribute('aria-label', label);
    select.autocomplete = 'off';
    select.addEventListener('change', onchange);
    return select;
  }
  // Keep a selected filter when the last matching connection vanishes.
  function options(select, label, values) {
    const current = select.value;
    if (current) values.add(current);
    const next = ['', ...Array.from(values).sort(collate.compare)];
    if (select.length === next.length && next.every((v,i) => select.options[i].value === v)) return;
    select.replaceChildren(...next.map(v => new Option(v || label, v)));
    select.value = current;
  }

  // Preserve a chosen protocol even if the last matching connection ends.
  // An outbound protocol is distinct from the TCP/UDP transport.
  function protocolOptions(select,rows,visible) {
    const transport = new Set(rows.map(r => r.network));
    const current = select.value;
    const codes = visible ? new Set(rows.map(r => r.protocol).filter(Boolean)) : new Set();
    if (visible && current.startsWith('@') && outbound.has(current.slice(1))) codes.add(current.slice(1));
    if (!codes.size) {
      if (current.startsWith('@')) select.value = '';
      options(select,'全部协议',transport);
      return;
    }
    if (current && !current.startsWith('@')) transport.add(current);
    const networks = Array.from(transport).sort(collate.compare);
    const names = Array.from(codes).sort(collate.compare);
    const next = ['',...networks,...names.map(code=>'@'+code)];
    if (select.length === next.length && next.every((v,i)=>select.options[i].value === v)) return;
    const group = (label,choices) => {
      const el = make('optgroup','',...choices);
      el.label = label;
      return el;
    };
    select.replaceChildren(new Option('全部协议',''),
      group('传输协议',networks.map(v=>new Option(v,v))),
      group('出口协议',names.map(code=>new Option(outbound.get(code),'@'+code))));
    select.value = current;
  }

  // Global rates already arrive from the shell. Keep at most 31 numeric points
  // in this view, with no polling or animation loop. A gap breaks the series.
  class RatePlot {
    constructor(present) {
      this.present = present;
      this.points = [];
      this.stamp = make('time');
      this.label = span('','近 30 秒');
      const svg = tag => document.createElementNS('http://www.w3.org/2000/svg',tag);
      const plot = svg('svg');
      plot.setAttribute('viewBox','0 0 300 52');
      plot.setAttribute('preserveAspectRatio','none');
      plot.setAttribute('aria-hidden','true');
      const path = cls => {
        const line = svg('path');
        line.setAttribute('class',cls);
        plot.append(line);
        return line;
      };
      path('cn-grid').setAttribute('d','M0 3H300M0 26H300M0 49H300');
      this.marker = path('cn-marker');
      this.lines = ['down','up'].map(key => ({
        key, line:path('cn-trace cn-trace-' + key), dot:path('cn-dot cn-trace-' + key)
      }));
      const root = this.node = make('div','cn-plot',make('div','cn-plot-head',this.label,this.stamp),plot);
      root.setAttribute('role','slider');
      root.setAttribute('aria-label','内核总速率，左右键回看近 30 秒，End 返回最新');
      root.setAttribute('aria-valuemin','0');
      root.title = '内核总速率，不受列表筛选影响。移动鼠标或按方向键查看采样值，End 返回最新。';
      const pointAt = event => {
        const box = plot.getBoundingClientRect();
        if (!box.width || !this.points.length) return;
        const time = this.points.at(-1).at - 30000 * (box.right-event.clientX)/box.width;
        const nearest = this.points.reduce((a,b) => Math.abs(a.at-time) < Math.abs(b.at-time) ? a : b);
        this.select(nearest);
      };
      root.addEventListener('pointermove',pointAt,{passive:true});
      root.addEventListener('pointerdown',pointAt);
      for (const type of ['blur','pointerleave','pointercancel']) root.addEventListener(type,() => this.select(null));
      root.addEventListener('keydown',e => {
        if (e.altKey || e.ctrlKey || e.metaKey || e.isComposing || !this.points.length) return;
        const i = this.selected ? this.points.indexOf(this.selected) : this.points.length-1;
        const index = {ArrowLeft:i-1,ArrowDown:i-1,ArrowRight:i+1,ArrowUp:i+1,Home:0,End:Infinity,Escape:Infinity}[e.key];
        if (typeof index !== 'number') return;
        e.preventDefault();
        this.select(this.points[Math.max(0,index)] || null);
      });
      this.clear();
    }
    clear() {
      this.points.length = 0;
      this.selected = null;
      this.draw();
    }
    expire() {
      const last = this.points.at(-1);
      const now = Date.now();
      if (last && (last.at > now || now-last.at > 4000)) this.clear();
    }
    add(down,up) {
      if (!counter(down) || !counter(up)) return;
      const at = Date.now(), previous = this.points.at(-1);
      if (previous && (previous.at > at || at-previous.at > 2500)) this.points.length = 0;
      else if (previous && at-previous.at < 400) this.points.pop();
      this.points.push({at,down,up});
      while (this.points.length > 31 || this.points[0].at < at-30000) this.points.shift();
      if (this.selected && !this.points.includes(this.selected)) this.selected = null;
      this.draw();
    }
    select(point) {
      if (point === this.selected) return;
      this.selected = point;
      this.draw(false);
    }
    draw(series = true) {
      const list = this.points, last = list.at(-1), point = this.selected || last;
      const x = item => (300-(last.at-item.at)/100).toFixed(1);
      if (series) {
        this.peak = Math.max(1,...list.map(p => Math.max(p.down,p.up)));
        this.node.tabIndex = last ? 0 : -1;
        this.node.setAttribute('aria-disabled',String(!last));
        this.node.setAttribute('aria-valuemax',String(Math.max(0,list.length-1)));
      }
      this.node.classList.toggle('cn-inspecting',!!this.selected);
      this.node.setAttribute('aria-valuenow',String(point ? list.indexOf(point) : 0));
      this.marker.setAttribute('d', this.selected ? 'M' + x(point) + ' 0V52' : '');
      for (const {key,line,dot} of this.lines) {
        const pos = item => x(item) + ' ' + (49-46*item[key]/this.peak).toFixed(1);
        if (series) line.setAttribute('d',list.length ? 'M' + list.map(pos).join('L') : '');
        dot.setAttribute('d',point ? 'M' + pos(point) + 'h.01' : '');
      }
      const time = point ? clock(new Date(point.at)) : '等待采样';
      put(this.label,this.selected ? '回看' : '近 30 秒');
      put(this.stamp,time);
      this.node.setAttribute('aria-valuetext',point ? time + '，下行 ' + describeRate(point.down) + '，上行 ' + describeRate(point.up) : time);
      this.present(point, !!this.selected);
    }
  }

  return class OrbitConnections {
    // The host's outlet identity is unrelated to a disconnect grant.
    // Never put it in the DOM, a displayed row, a request, or storage.
    #outlet = null;
    #routeKeys = new WeakMap();
    // Eligibility is by identity, not by displayed position. Retiring this
    // set also disqualifies a delayed response for the previous rule set.
    #labRows = new WeakSet();
    #labRequest = null;
    #labRevision = null;
    #labDetail = null;

    constructor(root, {request,close,privacyChanged}) {
      this.privacyChanged=privacyChanged;
      this.root = root;
      this.request = request;
      this.requestClose = close;
      this.canClose = this.busy = false;
      this.visible = this.running = this.private = false;
      this.status = 'stopped';
      this.native = false;
      this.timer = this.timeout = null;
      this.build();
      this.reset();
      this.draw();
    }

    traffic(down,up,epoch) {
      if (!this.native || !this.active || this.epoch !== epoch || this.paused || this.closing ||
          this.dialog.open || this.root.closest('[hidden]')) return;
      this.plot.add(down,up);
    }

    build() {
      this.statusText = span('');
      this.statusLine = make('div','cn-status',make('i'),this.statusText);
      this.statusLine.setAttribute('role','status');
      this.stamp = make('time','cn-time');
      this.shield = button('cn-shield','隐私模式','shield', () => {
        this.closeDetail();
        this.private = !this.private;
        this.privacyChanged?.(this.private);
        this.#routeKeys = new WeakMap();
        this.revealed = false;
        this.clearFilters();
        this.populateFilters();
        if (['app','host','chain'].includes(this.sort)) this.sortByTraffic();
        this.draw(true);
      });
      this.domain = button('cn-show','显示域名','eye', () => {
        this.closeDetail();
        this.revealed = !this.revealed;
        if (!this.revealed) {
          this.forgetSearch();
          if (this.sort === 'host') this.sortByTraffic();
        }
        this.draw(true);
      });
      this.pause = button('cn-pause','暂停刷新','pause', () => {
        this.paused = !this.paused;
        this.flowBase.clear();
        this.stop();
        this.draw();
        if (!this.paused) this.start();
      });
      this.reload = button('cn-reload','刷新','refresh', () => this.refresh());
      this.reload.title = '刷新当前连接 (F5)';
      this.reload.setAttribute('aria-keyshortcuts','F5');
      this.disconnectAll = button('cn-disconnect-all','断开全部','disconnect',() => {
        const intended = this.closeIntent;
        this.closeIntent = null;
        if (intended && intended !== this.allGrant?.ticket) return;
        this.confirmClose(null);
      });
      this.disconnectAll.addEventListener('pointerdown',() => { this.closeIntent = this.allGrant?.ticket; });
      this.disconnectAll.addEventListener('pointercancel',() => { this.closeIntent = null; });
      this.disconnectAll.addEventListener('keydown',e => {
        if (!e.repeat && (e.key === ' ' || e.key === 'Enter')) this.closeIntent = this.allGrant?.ticket;
      });
      this.disconnectAll.setAttribute('aria-haspopup','dialog');
      this.disconnectAll.hidden = true;
      this.view = make('div','cn-view');
      this.view.setAttribute('role','group');
      this.view.setAttribute('aria-label','列表流量显示方式');
      for (const byRate of [false,true]) {
        const toggle = make('button','',byRate ? '速率' : '累计');
        toggle.type = 'button';
        toggle.title = byRate ? '根据同一连接的相邻快照，统计区间平均速率' : '显示每条连接自建立以来的累计流量';
        toggle.setAttribute('aria-controls','cnResults');
        toggle.addEventListener('click',() => {
          if (!this.native || this.byRate === byRate) return;
          this.byRate = byRate;
          if (!rates.has(this.sort)) this.sortByTraffic();
          this.pointing = false;
          this.release();
          this.draw(true);
          motion()?.play(this.cols[7],[{color:'var(--mint)'},{}],250);
        });
        this.view.append(toggle);
      }
      const header = make('div','cn-head',make('h2','','实时连接'),this.statusLine,this.stamp,this.view,
        this.shield,this.domain,this.pause,this.reload,this.disconnectAll);
      const metrics = make('div','cn-totals');
      this.metrics = [['links','当前连接'], ['apps','应用数'], ['down','累计下载'], ['up','累计上传']].map(([key,label]) => {
        const caption = span('',label), value = make('strong'), unit = make('small'), sub = span('cn-sub');
        const symbol = icon(key);
        const block = make('div','cn-stat cn-' + key, span('cn-symbol',symbol),
          make('div','',caption,make('div','cn-value',value,unit),sub));
        metrics.append(block);
        return {caption, value, unit, sub, symbol, block};
      });
      this.only = button('cn-only','','filter',() => {
        if (!this.native) return;
        this.onlyActive = !this.onlyActive;
        this.filterChanged();
      });
      this.only.setAttribute('aria-label','只看传输中的连接');
      this.only.setAttribute('aria-controls','cnResults');
      this.metrics[1].block.append(this.only);
      this.plot = new RatePlot((point,inspecting) => {
        if (!this.native) return;
        for (const [key,label,i] of [['down','下载',2],['up','上传',3]]) {
          const {caption,value,unit} = this.metrics[i];
          const [amount,suffix] = rate(point?.[key]);
          put(caption,(inspecting ? '回看' : '内核') + label);
          put(value,amount);
          put(unit,suffix);
        }
      });
      metrics.append(this.plot.node);
      this.search = make('input','');
      this.search.type = 'search';
      this.search.autocomplete = 'off';
      this.search.spellcheck = false;
      this.search.maxLength = 160;
      this.search.setAttribute('aria-label','搜索连接');
      this.search.setAttribute('aria-keyshortcuts','Control+f / ArrowDown ArrowUp');
      this.search.setAttribute('aria-controls','cnResults');
      this.erase = button('cn-erase','','close',() => this.eraseSearch());
      this.erase.title = '清空搜索词，保留筛选条件 (Esc)';
      this.erase.setAttribute('aria-label','清空搜索词');
      const search = make('div','cn-search',icon('search'),this.search,make('kbd','','/'),this.erase);
      search.title = searchHelp;
      const edit = e => {
        if (this.#outlet) this.setOutlet(null);
        if (!e.isComposing) this.filterChanged();
      };
      search.addEventListener('input',edit);
      search.addEventListener('compositionend',edit);
      search.addEventListener('click',e => {
        if (!e.target.closest('button')) this.search.focus();
      });
      this.apps = menu('按应用筛选', () => this.filterChanged());
      this.networks = menu('按协议筛选', () => this.filterChanged());
      this.chains = menu('按连接链路筛选', () => this.filterChanged());
      this.rules = menu('按规则筛选', () => this.filterChanged());
      this.clear = button('cn-reset','重置','reset', () => {
        this.clearFilters();
        this.filterChanged();
        this.search.focus();
      });
      this.clear.title = '清除搜索和筛选条件';
      const tools = make('div','cn-tools',search,this.apps,this.networks,this.chains,this.rules,this.clear);
      const headings = make('tr');
      this.cols = fields.map(([key,label]) => {
        const b = button('',label,'sort', () => {
          this.desc = this.sort === key ? !this.desc : ['down','up','total','age'].includes(key);
          this.sort = key;
          this.draw(true);
        });
        b.setAttribute('aria-label','按' + label + '排序');
        const th = make('th','cn-col-' + key,b);
        th.scope = 'col';
        headings.append(th);
        return th;
      });
      this.body = make('tbody');
      // Rows are reused by position. Guard the whole list before a pointer
      // press (including touch) and until keyboard focus has left the rows.
      const point = () => { this.pointing = true; };
      this.body.addEventListener('pointerenter',point);
      this.body.addEventListener('pointermove',point,{passive:true});
      this.body.addEventListener('pointerdown',e => {
        point();
        if (e.isPrimary) this.pressing = true;
      });
      this.body.addEventListener('pointerup',() => { this.pressing = false; });
      const leave = () => {
        this.pressing = this.pointing = false;
        if (this.pointerReturn && !this.origin && this.body.contains(document.activeElement))
          this.box.focus({preventScroll:true});
        this.pointerReturn = false;
        this.release();
      };
      // The modal may have swallowed pointerleave. Check just the first
      // real movement after a pointer-based return, even outside the panel.
      this.checkReturn = e => {
        if (this.pointerReturn && !this.body.contains(e.target)) leave();
      };
      this.body.addEventListener('pointerleave',leave);
      this.body.addEventListener('pointercancel',leave);
      this.body.addEventListener('click', e => {
        const row = e.target.closest('tr');
        if (row) this.openDetail(row,e.detail > 0);
      });
      this.body.addEventListener('contextmenu', e => {
        const row = e.target.closest('tr');
        if (!row || !this.processRules || !this.native || this.private || this.dialog.open) return;
        e.preventDefault();
        this.openDetail(row,e.button===2);
        this.dialog.querySelector('.cn-process-edit:not(:disabled)')?.focus();
      });
      this.body.addEventListener('focusin', e => {
        const row = e.target.closest('tr');
        if (row) this.focusRow(row);
        if (this.held) this.statusFeedback();
      });
      this.body.addEventListener('focusout',() => {
        if (this.held) queueMicrotask(() => this.release());
      });
      this.body.addEventListener('keydown', e => {
        const row = e.target.closest('tr');
        if (!row || e.isComposing || e.altKey || e.ctrlKey || e.metaKey) return;
        this.pointerReturn = false;
        if (e.key === 'Enter' || e.key === ' ') {
          e.preventDefault();
          if (!e.repeat) this.openDetail(row);
          return;
        }
        const i = row.sectionRowIndex, last = this.body.rows.length-1;
        const page = Math.max(1,Math.round(this.box.clientHeight/row.getBoundingClientRect().height)-1);
        const target = {ArrowUp:i-1,ArrowDown:i+1,Home:0,End:last,PageUp:i-page,PageDown:i+page}[e.key];
        if (!Number.isInteger(target)) return;
        e.preventDefault();
        this.moveTo(Math.max(0,Math.min(last,target)));
      });
      this.table = make('table','',make('thead','',headings),this.body);
      this.table.id = 'cnResults';
      this.table.setAttribute('aria-label','当前连接明细');
      this.blank = make('div','cn-empty',icon('links'),make('h3'),make('p'));
      this.blank.setAttribute('role','status');
      this.box = make('div','cn-scroll',this.table,this.blank);
      this.box.tabIndex = 0;
      this.box.setAttribute('role','region');
      this.box.setAttribute('aria-label','连接列表，用方向键选择一行，按回车查看连接详情');
      this.count = span('cn-count');
      this.note = span('');
      this.hint = span('cn-hold');
      this.hint.id = 'cnHold';
      this.statusLine.setAttribute('aria-describedby',this.hint.id);
      this.feedback = span('cn-feedback');
      this.feedback.setAttribute('role','status');
      const note = make('div','cn-note',icon('lock'),this.note,this.hint,this.count,this.feedback);
      const panel = make('div','cn-panel',tools,this.box,note);
      this.dialog = make('dialog','cn-detail');
      this.dialog.setAttribute('aria-labelledby','cnDetailHeading');
      this.dialog.addEventListener('keydown',e => {
        if (e.isComposing) return;
        if (e.key === 'Escape' || e.key === 'F5') {
          e.preventDefault();
          e.stopPropagation();
          if (e.key === 'Escape') this.dismissDialog();
        }
      });
      this.dialog.addEventListener('cancel',e => {e.preventDefault();this.dismissDialog();});
      this.dialog.addEventListener('close',() => { if (!this.dialog.open) this.closeDetail(); });
      this.dialog.addEventListener('click',e => {
        if (e.target !== this.dialog) return;
        const r = this.dialog.getBoundingClientRect();
        if (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom) this.dismissDialog();
      });
      this.root.replaceChildren(header,metrics,panel,this.dialog);
      this.root.setAttribute('aria-label','实时连接');
      // Fit whole rows between the sticky header and the summary on resize.
      this.fit = new ResizeObserver(([{contentRect:{height}}]) => {
        if (height < 100) return;
        const target = Math.max(36, Math.min(59, innerHeight * .0535));
        const slots = Math.max(2, Math.round((height+3)/target));
        this.box.style.setProperty('--cn-row', (height+3)/slots + 'px');
        if (this.dialog.open) this.fitDetail();
      });
      this.fit.observe(this.box);
      document.addEventListener('visibilitychange',() => {
        if (!this.visible) return;
        if (document.hidden) {
          const paused = this.paused;
          this.reset();
          this.paused = paused;
        }
        this.draw();
        this.start();
      });
      document.addEventListener('keydown', e => {
        if (!this.visible || document.hidden || e.defaultPrevented || e.isComposing || e.altKey || e.metaKey ||
            this.root.closest('[hidden]') || document.querySelector('dialog[open]')) return;
        if (e.key === 'F5' && !e.ctrlKey && !e.shiftKey) {
          e.preventDefault();
          if (!e.repeat) this.refresh();
        } else if (!this.running) return;
        else if ((e.ctrlKey && !e.shiftKey && e.code === 'KeyF') ||
            (!e.ctrlKey && e.key === '/' && !e.target.closest?.('input,select,textarea,[contenteditable]'))) {
          e.preventDefault();
          this.pointing = false;
          this.search.focus();
          this.search.select();
          this.release();
        } else if (e.ctrlKey || e.shiftKey) return;
        else if ((e.target === this.search || e.target === this.box) &&
            ['ArrowDown','ArrowUp','Enter'].includes(e.key) && this.displayed.length) {
          e.preventDefault();
          if (!e.repeat) this.moveTo(e.target === this.box ? this.activeRow : e.key === 'ArrowUp' ? this.displayed.length - 1 : 0);
        } else if (e.key === 'Escape' && e.target === this.search && this.search.value) {
          e.preventDefault();
          this.eraseSearch();
        } else if (e.key === 'Escape' && (this.held || this.body.contains(e.target))) {
          e.preventDefault();
          this.pointing = false;
          if (this.body.contains(e.target)) this.search.focus({preventScroll:true});
          this.release();
        }
      });
    }

    moveTo(index) {
      const row = this.body.rows[index];
      if (!row) return;
      this.pointerReturn = this.pointing = false;
      row.querySelector('.cn-why').focus({preventScroll:true});
      row.scrollIntoView({block:'nearest',inline:'nearest',behavior:'instant'});
    }

    focusRow(row) {
      if (this.activeRow === row.sectionRowIndex) return;
      const previous = this.body.rows[this.activeRow]?.querySelector('.cn-why');
      if (previous) previous.tabIndex = -1;
      this.activeRow = row.sectionRowIndex;
      row.querySelector('.cn-why').tabIndex = 0;
    }

    // Freeze a detail snapshot. Opaque grants follow the underlying row
    // through sort/filter operations. A display index is never a command.
    openDetail(row, pointer = false) {
      if (!this.active || !this.updated || this.dialog.open || this.closing || !this.body.contains(row)) return;
      const item = this.displayed[row.sectionRowIndex];
      if (!item) return;
      this.origin = {row, pointer, top:this.box.scrollTop, left:this.box.scrollLeft};
      // A delayed background response may already have retired these
      // handles. Keep the details readable, but never swap in newer IDs.
      const refreshing = !!this.pending || this.timeout !== null;
      if (refreshing) this.clearGrants();
      this.stop();
      this.pointing = false;
      this.statusFeedback();
      this.focusRow(row);
      row.querySelector('.cn-why').focus({preventScroll:true});
      const hidden = '已隐藏';
      const chain = this.private ? hidden : item.chain;
      const type = item.rule, fixedMode = this.native && (type === 'Global' || type === 'Direct');
      const meaning = fixedMode ? type === 'Global' ? '建立时按全局模式选择出口。' : '建立时按直连模式连接。' :
        rules.get(type.toLowerCase().replace(/[-_]/g,''));
      const header = make('h2','','连接详情');
      header.id = 'cnDetailHeading';
      const close = button('cn-close','','close',() => this.closeDetail());
      close.autofocus = true;
      close.setAttribute('aria-label','关闭连接详情');
      const top = make('div','cn-detail-head',header,make('time','','抓取于 ' + startedAt.format(this.updated)),close);
      const route = make('div','cn-route',make('div','cn-route-label',icon('route'),'实际链路'),
        make('strong','cn-actual',chain === empty ? '内核未报告链路' : chain));
      if (this.native && item.protocol && !this.private)
        route.firstChild.append(span('cn-outbound','出口协议 · ' + outbound.get(item.protocol)));
      const reason = make('div','cn-reason',span('',fixedMode ? '建立模式' : '匹配类型'),
        make('strong','cn-rule-name',type === empty ? '未提供' : type),
        span('cn-meaning',meaning || (type === empty ? '无法确认匹配方式。' : '该类型暂无说明。')));
      const source = make('p','cn-source');
      if (fixedMode) {
        put(source,'此连接未经过分流规则匹配，没有对应的规则行号。');
      } else if (this.private && supportsLine(type)) {
        // The same wording for matching and unmatched rows avoids leaking even
        // whether a line number was available in this snapshot.
        put(source,'隐私模式下仅显示匹配类型，规则行号已隐藏。');
      } else if (item.ruleLine) {
        source.classList.add('cn-applied');
        source.append(make('strong','cn-line','已生效规则 · 第 ' + item.ruleLine + ' 行'),
          span('','行号对应连接建立时已加载的版本，编辑中的规则可能不同。'));
      } else {
        put(source,type === empty ? '仅凭当前设置，无法推断这条连接建立时的匹配规则。' :
          '仅有规则类型，无法确定具体匹配值或配置行。');
      }
      const field = (label,value) => make('div','',make('dt','',label),make('dd','',value));
      const info = make('dl','cn-info',
        field(this.native ? '来源进程' : '应用',this.private ? hidden : item.app),
        field('目标域名',!this.private && this.revealed ? item.host || empty : hidden),
        field(this.native ? '传输协议' : '协议',item.network),
        field('累计下载',size(item.down).join(' ').trim()),
        field('累计上传',size(item.up).join(' ').trim()),
        field('建立时间',item.started ? startedAt.format(item.started) : empty));
      if (this.native) {
        const speed = item.speed;
        const summary = make('div','cn-interval',make('strong','cn-state',stateOf(item)));
        summary.classList.toggle('cn-active',!!speed?.total);
        if (speed) {
          summary.append(span('','近 ' + speed.seconds.toFixed(1) + ' 秒平均'),
            span('cn-rx','下行 ' + describeRate(speed.down)),span('cn-tx','上行 ' + describeRate(speed.up)));
          summary.title = speed.total ? '两次快照之间有数据传输' : '这段时间未传输数据，连接仍在列表中';
        } else summary.append(span('','需要同一连接的两次连续采样才能计算速率。'));
        info.append(summary);
      }
      const current = make('div','cn-current',make('div','cn-setting',span('','当前设置'),
        span('cn-mode'),span('cn-node-label'),make('strong','cn-selection')),make('p','cn-caveat'));
      const content = make('div','cn-detail-body',route,reason,source,info,current);
      if (this.native && !this.private && this.processRules) {
        const stamp = this.updated;
        const entry = this.processRules.detail(appNames.has(item) ? item.app : '',item.network,() =>
          this.active && this.native && !this.private && !this.busy && !this.closing &&
          !this.confirming && this.updated === stamp && this.rows.includes(item) &&
          this.dialog.open && this.origin?.row === row);
        if (entry) info.after(entry);
      }
      const labAge = Date.now()-this.updated.getTime();
      if (!refreshing && this.revealed && !this.private && labAge >= 0 && labAge < GRANT_LIFETIME &&
          this.#labRows.has(item) && this.labLink?.available()) {
        const launch = make('button','cn-lab-open','分流实验室');
        launch.type = 'button';
        launch.onclick = () => this.openLab(launch);
        launch.setAttribute('aria-haspopup','dialog');
        const process = appNames.has(item) && this.processRules?.supported(item.app,item.network);
        const note = span('',process ? '带入域名、协议和进程名。' : '只带入域名和协议。');
        note.append('按当前规则预演，结果可能与实际链路不同。');
        note.id = 'cnLabNote';
        launch.setAttribute('aria-describedby',note.id);
        const entry = make('div','cn-lab',launch,note);
        this.#labDetail = {entry,launch,process,row,item,stamp:this.updated,
          fields:info.querySelectorAll('dd'),timer:setTimeout(() => this.dropLab(),GRANT_LIFETIME-labAge)};
        info.after(entry);
      }
      content.setAttribute('role','region');
      content.setAttribute('aria-label','链路、匹配类型与当前设置');
      const detailNote = this.rows.length >= LIMIT ? '列表最多显示 ' + LIMIT + ' 条，未列出不代表已断开。' : '仅显示抓取时的连接状态。';
      const foot = make('div','cn-detail-foot',icon('lock'),span('',detailNote),
        span('',this.paused ? '自动刷新已暂停' : '返回原行后按 Esc 恢复刷新'));
      if (this.canClose && this.grants?.has(item)) {
        const disconnect = button('cn-disconnect','断开此连接','disconnect',() => this.confirmClose(item));
        disconnect.setAttribute('aria-haspopup','dialog');
        foot.lastChild.remove();
        foot.append(disconnect);
      }
      this.dialog.replaceChildren(top,content,foot);
      this.updateContext();
      this.dialog.showModal();
      this.syncLab();
      this.fitDetail();
    }

    dropLab() {
      const detail = this.#labDetail;
      if (!detail) return;
      this.#labDetail = null;
      clearTimeout(detail.timer);
      detail.launch.onclick = null;
      if (detail.launch === document.activeElement)
        this.dialog.querySelector('.cn-close')?.focus({preventScroll:true});
      detail.entry.remove();
      if (this.dialog.open) this.fitDetail();
    }

    syncLab() {
      const d = this.#labDetail;
      if (!d || this.confirming) return false;
      const age = Date.now()-d.stamp.getTime();
      if (this.active && this.native && this.dialog.open && this.dialog.contains(d.launch) &&
          this.revealed && !this.private && !this.busy && !this.failed && !this.closing &&
          !this.pending && !this.expired && age >= 0 && age < GRANT_LIFETIME &&
          !this.root.closest('[hidden]') && this.origin?.row === d.row && this.updated === d.stamp &&
          this.#labRows.has(d.item) && this.rows.includes(d.item) && this.labLink?.available() &&
          d.fields[1].textContent === d.item.host && d.fields[2].textContent === d.item.network &&
          (!d.process || d.fields[0].textContent === d.item.app && this.processRules?.supported(d.item.app,d.item.network))) return true;
      this.dropLab();
      return false;
    }

    openLab(button) {
      if (button !== this.#labDetail?.launch || !this.syncLab() ||
          !button.getClientRects().length || document.querySelector('dialog[open]:not(.cn-detail)')) return;
      const {item,process} = this.#labDetail;
      // No port is reported here. Never infer one from a transport or route.
      const seed = {host:item.host,network:item.network};
      if (process) seed.process = item.app;
      this.closeDetail(false);
      if (!this.labLink.open(seed) && this.active) {
        this.paused = true;
        this.draw();
        put(this.feedback,'当前状态已变化，请刷新连接后再试。');
        this.reload.focus({preventScroll:true});
      }
    }

    fitDetail() {
      const body = this.dialog.querySelector('.cn-detail-body');
      if (body) body.tabIndex = body.scrollHeight > body.clientHeight ? 0 : -1;
    }

    updateDisconnect() {
      const show = this.active && this.canClose;
      const held = !show || this.private || this.busy || !!this.closing || !this.grants;
      const filtered = this.hasFilter;
      this.disconnectAll.hidden = !show;
      this.disconnectAll.disabled = held || filtered || !this.allGrant || !!this.pending || this.timeout !== null;
      const note = this.private ? '退出隐私模式后可管理连接' : this.busy || this.closing ? '请等待当前操作结束' :
        filtered ? '重置搜索和筛选后可断开全部连接' :
        this.expired ? '快照已过期，请先刷新列表' :
        !this.allGrant ? '需要内核提供可核对的连接列表' : '仅断开快照中的 ' + this.allGrant.count + ' 条连接，保留后续新建连接';
      this.disconnectAll.title = note;
      const one = this.dialog.querySelector('.cn-disconnect');
      if (one) {
        one.disabled = held;
        one.title = held ? note : '断开这条连接，保留其他连接';
      }
      if (this.confirming) this.confirming.submit.disabled = held;
    }

    clearGrants() {
      clearTimeout(this.grantTimer);
      this.grantTimer = this.grants = this.allGrant = null;
      this.expired = false;
    }

    expireGrants() {
      if (!this.grants) return;
      this.clearGrants();
      this.expired = true;
      this.dropLab();
      if (this.confirming) {
        this.confirming.key = '';
        put(this.confirming.notice,'确认已过期。请返回列表并刷新后再试。');
      } else if (this.dialog.open) {
        put(this.dialog.querySelector('.cn-detail-foot > span'),'快照已过期，请返回列表并刷新。');
      }
      this.updateDisconnect();
    }

    confirmClose(item) {
      const single = !!item;
      const key = single ? this.grants?.get(item) : this.allGrant?.ticket;
      if (!this.active || !this.canClose || this.private || this.busy || this.closing || this.confirming ||
          single !== this.dialog.open || !opaqueKey(key) || !single && this.disconnectAll.disabled) return;
      const count = single ? 1 : this.allGrant.count;
      if (!single) {
        this.stop();
        this.pointing = this.pointerReturn = false;
      }
      const title = make('h2','',single ? '断开这条连接？' : '断开全部 ' + count + ' 条连接？');
      title.id = 'cnDetailHeading';
      const header = make('div','cn-detail-head',icon('disconnect'),title);
      const summary = single ? [item.app,item.network,item.started ? '建立于 ' + startedAt.format(item.started) : ''].filter(Boolean).join(' · ') :
        '星轨独立内核 · ' + clock(this.updated) + ' 的连接快照';
      const scope = single ? '只处理选中的连接。应用可能会自动重新连接。' :
        (count > this.rows.length ? '另有 ' + (count - this.rows.length) + ' 条未在列表显示，也会一并断开。' : '') +
        '保留快照之后新建的连接，部分应用可能会自动重连。';
      const notice = make('p','cn-close-risk','下载、通话或其他传输可能中断。');
      notice.setAttribute('role','status');
      const body = make('div','cn-detail-body',make('strong','cn-close-summary',summary),make('p','',scope),notice);
      body.id = 'cnConfirmInfo';
      this.dialog.setAttribute('aria-describedby',body.id);
      const cancel = button('cn-keep','取消','close',() => this.dismissDialog());
      cancel.autofocus = true;
      const submit = button('cn-commit',single ? '确认断开' : '确认断开 ' + count + ' 条','disconnect',event => {
        if (event.currentTarget === this.confirming?.submit) this.submitClose();
      });
      const footer = make('div','cn-detail-foot',cancel,submit);
      this.confirming = {key,scope:single ? 'one' : 'all',submit,cancel,notice,original:[...this.dialog.children]};
      this.dialog.classList.add('cn-confirming');
      this.dialog.replaceChildren(header,body,footer);
      if (!this.dialog.open) this.dialog.showModal();
      cancel.focus({preventScroll:true});
      this.statusFeedback();
      this.fitDetail();
      motion()?.play(body,[{opacity:.5,translate:'0 5px'},{}],170);
    }

    dismissDialog() {
      const panel = this.confirming;
      if (panel && !this.closing && panel.scope === 'one') {
        this.confirming = null;
        this.dialog.classList.remove('cn-confirming');
        this.dialog.removeAttribute('aria-describedby');
        this.dialog.replaceChildren(...panel.original);
        if (this.expired) put(this.dialog.querySelector('.cn-detail-foot > span'),'快照已过期，请返回列表并刷新。');
        this.updateContext();
        this.statusFeedback();
        const action = this.dialog.querySelector('.cn-disconnect');
        (action.disabled ? this.dialog.querySelector('.cn-close') : action).focus({preventScroll:true});
        return;
      }
      this.closeDetail(!this.closing);
    }

    submitClose() {
      const panel = this.confirming;
      if (!this.active || !this.canClose || this.busy || this.closing || !this.dialog.open ||
          !panel || panel.submit.disabled || !opaqueKey(panel.key)) return;
      let requestId;
      try { requestId = this.requestClose({scope:panel.scope,ticket:panel.key,confirmed:true}); }
      catch { requestId = false; }
      if (!Number.isSafeInteger(requestId) || requestId < 1) {
        put(panel.notice,'当前操作未发送，请返回并刷新连接列表。');
        return;
      }
      const timeout = setTimeout(() => this.finishClose(true),CLOSE_TIMEOUT);
      this.closing = {requestId,timeout,id:this.profileId,epoch:this.epoch};
      panel.original.length = 0;
      panel.key = '';
      this.clearGrants();
      put(this.dialog.querySelector('h2'),'正在核对连接');
      put(panel.submit.lastChild,'已发送');
      panel.submit.setAttribute('aria-busy','true');
      put(panel.cancel.lastChild,'返回列表');
      put(panel.notice,'请求已发送。返回列表后仍会核对结果。');
      panel.cancel.focus({preventScroll:true});
      this.statusFeedback();
    }

    clearClosing() {
      if (this.closing) clearTimeout(this.closing.timeout);
      this.closing = null;
    }

    completeClose(reply) {
      const job = this.closing;
      if (!this.active || !job || !reply || reply.action !== 'closeConnections' ||
          job.requestId !== reply.requestId || job.id !== reply.id || job.epoch !== this.epoch ||
          this.profileId !== reply.id || typeof reply.ok !== 'boolean') return false;
      this.finishClose(false);
      return true;
    }

    finishClose(timedOut) {
      if (!this.closing) return;
      // The user can dismiss the progress dialog and start typing a filter
      // before the reply arrives. Only reclaim focus from the retired UI.
      const focusReload = this.dialog.open || document.activeElement === document.body ||
        this.body.contains(document.activeElement) || document.activeElement === this.disconnectAll;
      this.clearClosing();
      this.closeDetail(false);
      this.pointing = this.pointerReturn = this.held = false;
      if (!this.active) return;
      // Closing a modal can place a stationary pointer on the old table.
      // Those rows are now stale. Clear them before resuming the normal
      // hover guard so the first verified result never waits on mousemove.
      this.rows = [];
      this.flowBase.clear();
      this.plot.clear();
      this.updated = null;
      this.capturedCount = 0;
      this.failed = false;
      this.draw();
      if (focusReload) this.reload.focus({preventScroll:true});
      if (this.paused) this.fetch();
      else this.start();
      if (timedOut) {
        put(this.statusText,'未能核对');
        this.statusLine.dataset.tone = 'error';
        put(this.feedback,'未能确认断开结果，请检查最新连接列表。');
      }
    }

    updateContext() {
      this.updateDisconnect();
      if (this.confirming) return;
      // The current selection is mutable, distinct from the observed chain.
      const mode = this.mode, direct = mode === 'direct';
      const label = mode === 'global' ? '全局模式' : mode === 'rule' ? '规则模式' : direct ? '直连模式' : '模式未知';
      const guarded = this.private || (!this.revealed && this.rows.some(r => r.host && r.host !== empty &&
        r.host !== '已隐藏' && this.selected.toLowerCase().includes(r.host.toLowerCase())));
      put(this.dialog.querySelector('.cn-mode'),label);
      put(this.dialog.querySelector('.cn-node-label'),direct ? '预选节点' : '所选节点');
      put(this.dialog.querySelector('.cn-selection'),guarded ? '已隐藏' : this.selected || '未提供');
      const note = direct ? '直连模式不使用预选节点。' : mode === 'rule' ? '规则可将连接分配到不同链路。' : '';
      put(this.dialog.querySelector('.cn-caveat'),note + '切换节点或模式后，已有连接可能仍沿用原链路。');
      if (this.dialog.open) this.fitDetail();
    }

    closeDetail(resume = true) {
      this.dropLab();
      if (!this.dialog.childElementCount) return;
      this.flowBase.clear();
      const origin = this.origin;
      if (this.dialog.open) this.dialog.close();
      this.dialog.replaceChildren();
      this.confirming = null;
      this.dialog.classList.remove('cn-confirming');
      this.dialog.removeAttribute('aria-describedby');
      this.origin = null;
      if (resume && this.active) {
        if (origin && this.body.contains(origin.row)) {
          const {row,top,left,pointer} = origin;
          this.pointerReturn = pointer;
          if (pointer) document.addEventListener('pointermove',this.checkReturn,{once:true,passive:true});
          row.querySelector('.cn-why').focus({preventScroll:true});
          this.box.scrollTop = top;
          this.box.scrollLeft = left;
          const rect = row.getBoundingClientRect(), box = this.box.getBoundingClientRect();
          if (rect.bottom <= this.table.tHead.getBoundingClientRect().bottom || rect.top >= box.bottom)
            row.scrollIntoView({block:'nearest',inline:'nearest',behavior:'instant'});
          motion()?.play(row.cells[0],[{boxShadow:'inset 6px 0 var(--mint)'},{}],380);
        }
        this.statusFeedback();
        this.start();
      }
    }

    setOutlet(outlet) {
      this.#outlet = outlet;
      const box = this.search.parentElement;
      box.classList.toggle('cn-exact',!!outlet);
      box.title = outlet ? '仅显示这个出口的连接。编辑后改为关键词搜索，Esc 清空。' : searchHelp;
      this.search.setAttribute('aria-label',outlet ? '按实际出口筛选，编辑后改为关键词搜索' : '搜索连接');
    }

    filterOutlet(name,key) {
      if (!this.active || !this.native || this.private || !name || clean(name)!==name) return;
      this.setOutlet({name,key:key===undefined||opaqueKey(key)?key:null});
      this.search.value = name;
      this.filterChanged();
      this.search.focus({preventScroll:true});
    }

    filterChanged() {
      this.pointing = false;
      this.release();
      this.draw(true);
      put(this.feedback,this.updated ? this.count.textContent : '');
      motion()?.play(this.count,[{color:'var(--cyan)',opacity:.56},{}],220);
    }

    eraseSearch() {
      this.forgetSearch();
      this.filterChanged();
      this.search.focus({preventScroll:true});
    }

    sortByTraffic() {
      this.sort = 'total';
      this.desc = true;
    }

    forgetSearch() {
      if (this.#outlet) this.setOutlet(null);
      // Replace the field to discard its native editing undo stack as well.
      const next = this.search.cloneNode(false);
      const focused = this.search === document.activeElement;
      next.value = '';
      this.search.replaceWith(next);
      this.search = next;
      if (focused && this.active) next.focus({preventScroll:true});
    }

    clearFilters() {
      put(this.feedback,'');
      this.onlyActive = false;
      this.forgetSearch();
      this.apps.value = this.networks.value = this.chains.value = this.rules.value = '';
    }

    reset() {
      this.stop();
      this.closeDetail(false);
      this.#labRows = new WeakSet();
      this.#labRequest = null;
      this.clearClosing();
      this.clearGrants();
      this.closeIntent = null;
      this.capturedCount = 0;
      this.root.getAnimations?.({subtree:true}).forEach(a => a.cancel());
      document.removeEventListener('pointermove',this.checkReturn);
      this.pressing = this.pointerReturn = this.pointing = false;
      this.activeRow = 0;
      this.displayed = [];
      this.paused = this.revealed = this.failed = false;
      this.updated = null;
      this.rows = [];
      this.#routeKeys = new WeakMap();
      this.flowBase = new Map();
      this.plot.clear();
      this.byRate = false;
      this.sortByTraffic();
      this.clearFilters();
      this.body.replaceChildren();
      this.box.scrollTop = this.box.scrollLeft = 0;
      this.populateFilters();
    }

    setVisible(visible) {
      if (this.visible === !!visible) return;
      this.visible = !!visible;
      this.reset();
      this.draw();
      this.start();
    }

    update(state) {
      const running = !!state.running && state.status !== 'stopped' && state.status !== 'starting';
      const owned = !!(running && state.testing === false && !state.parallel &&
        !state.runtimeMissing && !state.libraryClosed && !state.uncertain && state.profileId &&
        Number.isSafeInteger(state.epoch) && state.epoch > 0);
      const canClose = owned && typeof this.requestClose === 'function';
      const native = owned && state.engine === 'native';
      const changed = this.profileId !== state.profileId || this.port !== state.port || this.epoch !== state.epoch ||
        this.running !== running || this.status !== state.status || this.canClose !== canClose || this.native !== native;
      const selected = running ? clean(state.selected) : '';
      const profile = native && Array.isArray(state.profiles) && state.profiles.find(p => p?.id === state.profileId);
      const revision = profile && Number.isSafeInteger(profile.revision) && profile.revision >= 0 && !profile.error &&
        state.status === 'running' && ['rule','global','direct'].includes(state.mode) && !state.readOnly && !state.private &&
        !state.fault && !state.pending && !state.changedProfile && !state.busy && !state.operation ? profile.revision : null;
      if (changed || revision !== this.#labRevision || this.mode !== state.mode || this.selected !== selected) {
        this.dropLab();
        this.#labRows = new WeakSet();
        this.#labRevision = revision;
      }
      this.native = native;
      this.canClose = canClose;
      this.busy = !!state.busy;
      this.epoch = state.epoch;
      this.mode = state.mode;
      this.selected = selected;
      this.profileId = state.profileId;
      this.port = state.port;
      this.status = state.status;
      this.running = running;
      if (!changed) {
        if (this.dialog.open) this.updateContext();
        else this.updateDisconnect();
        return;
      }
      this.reset();
      this.draw();
      this.start();
    }

    start() {
      if (!this.active || this.paused || this.dialog.open || this.closing || this.timer !== null) return;
      this.timer = setInterval(() => {
        if (this.native) this.plot.expire();
        if (this.timeout !== null) return;
        if (this.protectedRow) {
          if (this.pending && Date.now() - this.pending.at.getTime() > PERIOD) this.pending = null;
          this.hold();
        }
        else if (this.held) this.release();
        else this.fetch();
      }, PERIOD);
      this.fetch();
    }

    stop() {
      clearInterval(this.timer);
      clearTimeout(this.timeout);
      this.timer = this.timeout = null;
      this.pending = null;
      this.held = this.manual = false;
    }

    get active() { return this.visible && this.running && !document.hidden; }

    get protectedRow() {
      return this.displayed.length && (this.pointing || this.body.contains(document.activeElement));
    }

    // Do not flash a pause indicator when the pointer merely crosses the
    // table. Show it on the first poll we actually have to defer.
    hold() {
      if (this.held) return;
      this.held = true;
      this.statusFeedback();
    }

    release() {
      if (!this.held || this.protectedRow || this.origin || !this.active) return;
      const pending = this.pending;
      this.pending = null;
      this.held = false;
      if (pending && (this.paused || Date.now() - pending.at.getTime() <= PERIOD)) {
        this.applySnapshot(pending);
      } else if (!this.paused) this.fetch();
      else this.statusFeedback();
    }

    refresh() {
      if (!this.active || this.dialog.open || this.closing || this.manual || this.pressing) return;
      this.pointerReturn = this.pointing = this.held = false;
      this.pending = null;
      if (this.body.contains(document.activeElement)) this.reload.focus({preventScroll:true});
      this.manual = true;
      put(this.feedback,'');
      motion()?.play(this.reload.firstChild,[{rotate:'0deg'},{rotate:'360deg'}],440);
      // A refresh pressed during a background read joins that request.
      if (this.timeout !== null) this.statusFeedback();
      else this.fetch();
    }

    fetch() {
      if (!this.active || this.dialog.open || this.closing || this.timeout !== null) return;
      this.#labRequest = this.labLink && this.#labRevision !== null && !this.private ? this.#labRows : null;
      this.timeout = setTimeout(() => this.accept(null,true), PERIOD * 3);
      this.statusFeedback();
      try {
        if (this.request() === false) this.accept(null,true);
      } catch { this.accept(null,true); }
    }

    accept(rows, error, manage) {
      if (!this.active || this.timeout === null) return;
      clearTimeout(this.timeout);
      this.timeout = null;
      const manual = this.manual, at = error || !Array.isArray(rows) ? null : new Date();
      this.manual = false;
      const data = at ? rows.filter(r => r && typeof r === 'object').map(r => {
        const row = normalize(r,at.getTime());
        if (this.#labRequest === this.#labRows && !this.private && row.host === r.host &&
            row.network !== empty && row.network === r.network && labHost(row.host)) this.#labRows.add(row);
        if (this.native && !this.private && r.routeKey!==undefined)
          this.#routeKeys.set(row,opaqueKey(r.routeKey) ? r.routeKey : null);
        return row;
      }) : [];
      // Keep the handles out of HTML, JS row data, history, exports and logs.
      const tokens = manage?.tokens;
      const usable = !!(at && this.canClose && data.length && data.length === rows.length && rows.length <= LIMIT &&
        Array.isArray(tokens) && tokens.length === rows.length && tokens.every(opaqueKey) && opaqueKey(manage.all) &&
        new Set([...tokens,manage.all]).size === tokens.length+1 &&
        Number.isSafeInteger(manage.count) && manage.count >= data.length && manage.count <= 8192);
      const grants = usable ? new WeakMap(data.map((row,i) => [row,tokens[i]])) : null;
      const all = usable ? {ticket:manage.all,count:manage.count} : null;
      // Capture the parallel metadata before sorting. A flow number is for
      // matching adjacent counters only. It can never authorize a disconnect.
      let samples = null;
      if (at && this.native && data.length && data.length === rows.length && data.length <= LIMIT &&
          Array.isArray(manage?.samples) && manage.samples.length === data.length) {
        const counts = new Map();
        samples = new WeakMap();
        for (const m of manage.samples) {
          if (counter(m?.flow) && m.flow > 0) counts.set(m.flow,(counts.get(m.flow) || 0)+1);
        }
        data.forEach((row,i) => {
          const m = manage.samples[i];
          if (counts.get(m?.flow) !== 1 || !outbound.has(m.protocol)) return;
          row.protocol = m.protocol;
          samples.set(row,m.flow);
        });
      }
      data.sort((a,b) => (b.total ?? -1) - (a.total ?? -1));
      if (data.length > LIMIT) data.length = LIMIT;
      const snapshot = {at,data,manual,grants,all,samples};
      if (at && this.protectedRow) {
        // Only a response already in flight can land here. Keep at most one
        // normalized result, never the raw payload or an unbounded history.
        this.pending = snapshot;
        this.hold();
        return;
      }
      this.applySnapshot(snapshot);
    }

    // Never join by process name, target, visible row order or close handle.
    // Even a matching flow must retain its start time and monotonic counters.
    measure(data,samples,at) {
      const before = this.flowBase;
      this.flowBase = new Map();
      if (!this.native || !samples || !at) return;
      const time = at.getTime();
      for (const row of data) {
        const flow = samples.get(row);
        const {started,down,up,protocol,network} = row;
        if (!flow || !counter(started) || network === empty || !counter(down) || !counter(up)) continue;
        this.flowBase.set(flow,{started,down,up,protocol,network,time});
        const prev = before.get(flow);
        if (!prev || prev.started !== started || prev.network !== network || prev.protocol !== protocol ||
            prev.down > down || prev.up > up || time-prev.time < 250 || time-prev.time > 3*PERIOD) continue;
        const seconds = (time-prev.time)/1000, rx = (down-prev.down)/seconds, tx = (up-prev.up)/seconds;
        row.speed = {seconds,down:rx,up:tx,total:rx+tx};
      }
    }

    applySnapshot({at,data,manual,grants,all,samples}) {
      this.failed = !at;
      this.updated = at;
      this.measure(data,samples,at);
      this.clearGrants();
      this.grants = grants;
      this.allGrant = all;
      this.capturedCount = all?.count ?? data.length;
      if (grants) {
        const remaining = at.getTime() + GRANT_LIFETIME - Date.now();
        if (remaining > 0) this.grantTimer = setTimeout(() => this.expireGrants(),Math.min(GRANT_LIFETIME,remaining));
        else this.expireGrants();
      }
      this.refreshed = manual;
      this.rows = data;
      if (this.failed) {
        if (this.body.contains(document.activeElement)) this.reload.focus({preventScroll:true});
        this.pressing = this.pointerReturn = this.pointing = false;
        this.clearFilters();
        this.revealed = false;
        if (this.sort === 'host') this.sortByTraffic();
      } else guardLabels(data,this.apps,this.chains);
      this.populateFilters();
      this.draw();
      if (manual && at) {
        put(this.feedback,'已刷新，' + this.count.textContent);
        motion()?.play(this.stamp,[{color:'var(--mint)'},{}],520);
      }
    }

    populateFilters() {
      // Hidden names must not survive in option values or remain searchable.
      const named = this.private ? [] : this.rows;
      options(this.apps,'全部应用',new Set(named.map(r => r.app)));
      protocolOptions(this.networks,this.rows,this.native && !this.private);
      options(this.chains,'全部链路',new Set(named.map(r => r.chain)));
      options(this.rules,'全部规则',new Set(this.rows.map(r => r.rule)));
    }

    get hasFilter() {
      return !!(this.onlyActive || this.search.value.trim() || this.apps.value || this.networks.value ||
        this.chains.value || this.rules.value);
    }

    amount(r,key) {
      return this.byRate && rates.has(key) ? r.speed?.[key] ?? null : r[key];
    }

    filtered() {
      const app = this.apps.value, network = this.networks.value;
      const chain = this.chains.value, rule = this.rules.value;
      const outlet = this.#outlet;
      const terms = outlet ? [] : this.search.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
      const data = this.rows.filter(r => {
        if (this.onlyActive && !r.speed?.total || app && app !== r.app ||
            chain && chain !== r.chain || rule && rule !== r.rule) return false;
        if (network && network !== r.network && (this.private || !r.protocol || network !== '@'+r.protocol)) return false;
        if (outlet) {
          if (this.private || !this.native) return false;
          if (outlet.key!==undefined) return outlet.key!==null && this.#routeKeys.get(r)===outlet.key;
          // Legacy data on both sides only. Never match a group, a partial
          // name, a hidden label, or a keyword found in another field.
          const name = outlet.name;
          return !this.#routeKeys.has(r) && name!==empty && name!=='已隐藏' && !name.includes(' → ') &&
            (r.chain===name || r.chain.endsWith(' → '+name));
        }
        if (!terms.length) return true;
        const fields = [r.network, r.rule];
        if (!this.private) fields.push(r.app,r.chain,r.protocol,outbound.get(r.protocol));
        if (this.revealed) fields.push(r.host);
        const haystack = fields.join(' ').toLowerCase();
        return terms.every(term => haystack.includes(term));
      });
      const key = this.sort;
      return data.sort((a,b) => {
        const x = this.amount(a,key), y = this.amount(b,key);
        const nilX = x === null || x === '' || x === empty, nilY = y === null || y === '' || y === empty;
        if (nilX || nilY) return Number(nilX) - Number(nilY);
        const diff = typeof x === 'number' ? x-y : collate.compare(x,y);
        return this.desc ? -diff : diff;
      });
    }

    statusFeedback() {
      if (this.native && !this.paused && !this.dialog.open && !this.closing) this.plot.expire();
      const waiting = this.timeout !== null, busy = this.manual && waiting;
      const on = this.active;
      const label = !on ? this.status === 'starting' ? '启动中' : '未运行' : this.closing ? '正在断开' :
        this.confirming ? '等待确认' :
        this.origin ? '查看快照' : this.held ? '暂缓更新' : busy ? '正在刷新' :
        this.failed ? '读取失败' : this.paused ? '已暂停' : this.updated ? '每 3 秒刷新' : '正在读取';
      put(this.statusText,label);
      this.statusLine.dataset.tone = !on ? 'off' : this.failed && !busy ? 'error' :
        this.origin || this.held || this.paused ? 'pause' : 'live';
      const keyboard = this.body.contains(document.activeElement) && !this.pointerReturn;
      put(this.hint,!this.held ? '' : this.paused ? '按 Esc 完成本次刷新' :
        keyboard ? '按 Esc 恢复自动刷新' : '移出列表或按 Esc 恢复刷新');
      this.reload.disabled = !on || !!this.closing;
      this.reload.setAttribute('aria-disabled',String(!on || busy || !!this.closing));
      this.reload.setAttribute('aria-busy',String(busy));
      this.box.setAttribute('aria-busy',String(waiting));
      this.updateDisconnect();
    }

    draw(resetScroll = false) {
      const on = this.active;
      const ready = !!this.updated;
      const filtered = this.hasFilter;
      const data = this.filtered();
      this.root.classList.toggle('cn-native',this.native);
      this.view.hidden = this.only.hidden = this.plot.node.hidden = !this.native;
      this.only.disabled = !ready;
      this.only.setAttribute('aria-pressed',String(this.onlyActive));
      this.only.title = this.onlyActive ? '移除传输状态筛选' : '只看最近两次快照之间有数据传输的连接';
      this.view.firstChild.setAttribute('aria-pressed',String(!this.byRate));
      this.view.lastChild.setAttribute('aria-pressed',String(this.byRate));
      this.statusFeedback();
      put(this.stamp, ready ? (this.refreshed ? '已刷新 ' : '更新于 ') + clock(this.updated) : '');
      const canReveal = this.rows.some(r => r.host && r.host !== empty && r.host !== '已隐藏');
      this.domain.disabled = !on || this.failed || this.private || (!this.revealed && !canReveal);
      this.pause.disabled = !on;
      setLabel(this.shield,this.private ? '退出隐私' : '隐私模式','shield',this.private);
      this.shield.title = this.private ? '恢复显示应用和链路，域名仍保持隐藏' : '隐藏应用、域名和链路，清除筛选条件';
      setLabel(this.domain,this.revealed ? '隐藏域名' : '显示域名',this.revealed ? 'blind' : 'eye',this.revealed);
      this.domain.title = this.private ? '隐私模式下不能显示域名' : this.revealed ? '隐藏目标域名并清除搜索词' :
        canReveal ? '仅显示本页可用的域名，已被过滤的地址仍会隐藏' : '当前没有可显示的域名';
      setLabel(this.pause,this.paused ? '继续刷新' : '暂停刷新',this.paused ? 'play' : 'pause',this.paused);
      this.search.placeholder = this.private ? '本机搜索协议或规则' :
        this.revealed ? '本机搜索应用、域名、链路或规则' : '本机搜索应用、链路或规则';
      this.search.disabled = !on;
      this.erase.hidden = !this.search.value;
      this.count.classList.toggle('cn-filtered',filtered);
      for (const select of [this.apps,this.networks,this.chains,this.rules])
        select.classList.toggle('cn-filtered',!!select.value);
      this.apps.hidden = this.chains.hidden = this.private;
      this.apps.disabled = !on || this.apps.length < 2;
      this.networks.disabled = !on || this.networks.length < 2;
      this.chains.disabled = !on || this.chains.length < 2;
      this.rules.disabled = !on || this.rules.length < 2;
      this.clear.disabled = !filtered;
      this.cols.forEach((th,i) => {
        const key = fields[i][0];
        const label = this.byRate && rates.has(key) ? rates.get(key) : fields[i][1];
        put(th.firstChild.lastChild,label);
        th.firstChild.setAttribute('aria-label','按' + label + '排序');
        if (this.sort === key) th.setAttribute('aria-sort', this.desc ? 'descending' : 'ascending');
        else th.removeAttribute('aria-sort');
        const concealed = this.private && ['app','host','chain'].includes(key);
        th.firstChild.disabled = !on || concealed || key === 'host' && !this.revealed;
        th.firstChild.title = concealed ? '隐私模式下已隐藏此列' : key === 'host' && !this.revealed ? '显示域名后可排序' :
          '按' + label + (this.sort === key && this.desc ? '升序' : this.sort === key || ['down','up','total','age'].includes(key) ? '降序' : '升序');
      });
      const applications = new Set(data.map(r => r.app).filter(s => s !== unknown && s !== empty));
      const sum = key => data.every(r => number(r[key])) ? data.reduce((n,r) => n+r[key],0) : null;
      const values = [[String(filtered ? data.length : this.capturedCount),'条'],[String(applications.size),'个'],size(sum('down')),size(sum('up'))];
      put(this.metrics[0].caption,filtered ? '匹配连接' : '当前连接');
      put(this.metrics[1].caption,this.native ? '传输中' : '已识别应用');
      this.metrics[1].symbol.firstChild.setAttribute('d',icons[this.native ? 'pulse' : 'apps']);
      if (this.native) {
        const active = data.filter(r => r.speed?.total).length;
        const pending = data.filter(r => !r.speed).length;
        values[1] = [String(active),'条'];
        put(this.metrics[0].sub,!ready ? empty : this.private ? '应用已隐藏' : '已识别 ' + applications.size + ' 个应用');
        put(this.metrics[1].sub,!ready ? empty : '无流量 ' + (data.length-active-pending) + ' · 待采 ' + pending);
        for (const i of [2,3])
          put(this.metrics[i].sub,'列表累计 ' + (ready ? values[i].join(' ').trim() : empty));
      } else {
        put(this.metrics[2].caption,'累计下载');
        put(this.metrics[3].caption,'累计上传');
      }
      this.metrics.forEach(({value,unit,sub},i) => {
        sub.hidden = !this.native;
        if (this.native && i > 1) return;
        put(value,ready ? values[i][0] : empty);
        put(unit,ready ? values[i][1] : '');
      });
      put(this.note,this.private ? '隐私模式已开启，应用、域名和链路已隐藏' :
        this.native ? this.byRate ? '列表显示区间平均速率，图表显示内核总速率' : '列表显示连接累计流量，图表显示内核总速率' :
        '仅统计列表内连接的累计流量');
      put(this.count, ready && this.capturedCount > this.rows.length ?
        (filtered ? '匹配 ' + data.length + ' / ' + this.rows.length + ' 条 · 共 ' + this.capturedCount + ' 条' :
          '显示 ' + this.rows.length + ' / ' + this.capturedCount + ' 条') :
        ready ? (filtered ? '匹配 ' + data.length + ' / ' + this.rows.length : '显示 ' + data.length) +
        ' 条 · ' + (this.rows.length === LIMIT ? '已达上限' : '最多 ' + LIMIT + ' 条') : '最多显示 ' + LIMIT + ' 条');
      if (resetScroll) {
        this.box.scrollTop = 0;
        this.activeRow = 0;
      }
      this.renderRows(data);
      this.blank.hidden = !!data.length;
      if (!data.length) {
        const starting = this.status === 'starting';
        const [key,title,detail] = !on ? starting ? ['power','代理正在启动','启动完成后将自动读取连接。'] :
          ['power','代理尚未启动','启动代理服务后，可在这里查看活动连接。'] :
          this.failed ? ['warn','暂时无法读取连接',this.paused ? '请点击刷新重试。' : '稍后自动重试，也可手动刷新。'] :
          !ready ? ['refresh',this.paused ? '已暂停刷新' : '正在读取连接',this.paused ? '点击刷新读取一次，或继续自动刷新。' : ''] :
          this.onlyActive ? ['pulse','没有匹配的传输中连接','等待下一次采样，或点击上方「传输中」取消筛选。'] :
          this.#outlet ? ['search','当前列表没有匹配的出口连接','连接可能已结束。可刷新列表或重置筛选条件。'] :
          filtered ? ['search','未找到匹配的连接','尝试其他关键词，或重置筛选条件。'] :
          ['links','暂无活动连接','通过代理建立的连接将显示在这里。'];
        this.blank.firstChild.firstChild.setAttribute('d',icons[key]);
        put(this.blank.children[1],title);
        put(this.blank.children[2],detail);
      }
    }

    renderRows(data) {
      this.displayed = data;
      this.activeRow = Math.max(0,Math.min(this.activeRow,data.length-1));
      this.box.tabIndex = data.length ? -1 : 0;
      const peak = Math.max(1,...data.map(r => this.amount(r,'total') || 0));
      while (this.body.childElementCount > data.length) this.body.lastChild.remove();
      data.forEach((r,index) => {
        let row = this.body.children[index];
        if (!row) {
          row = make('tr','',...fields.map(([key]) => make('td','cn-col-' + key,span('cn-text'))));
          row.tabIndex = -1;
          const why = make('button','cn-text cn-why');
          why.type = 'button';
          why.setAttribute('aria-haspopup','dialog');
          why.setAttribute('aria-describedby','cnHold');
          row.children[3].replaceChildren(why);
          row.children[0].prepend(span('cn-initial'));
          row.children[0].firstChild.setAttribute('aria-hidden','true');
          row.children[7].append(make('i','cn-bar',make('i'),make('i')));
          if (this.native) {
            row.children[2].append(span('cn-protocol'));
            row.children[8].append(span('cn-state'));
          }
          this.body.append(row);
        }
        const c = row.children;
        c[3].firstChild.tabIndex = index === this.activeRow ? 0 : -1;
        const protocol = !this.private && outbound.get(r.protocol) || '';
        const summary = (this.private ? [r.network] : [r.app,r.network,protocol,r.chain])
          .concat(this.native ? [stateOf(r)] : []).filter(Boolean).join('，');
        c[3].firstChild.setAttribute('aria-label','第 ' + (index+1) + ' 条连接，' + summary + '，查看详情和匹配方式');
        const initial = this.private || r.app === unknown ? '?' : Array.from(r.app)[0].toUpperCase();
        put(c[0].firstChild,initial);
        c[0].firstChild.dataset.tint = initial.codePointAt(0) % 4;
        put(c[0].lastChild,this.private ? '••••••' : r.app);
        c[0].classList.toggle('cn-masked',this.private);
        const editable = this.native && !this.private && appNames.has(r) && this.processRules?.supported(r.app,r.network);
        c[0].title = this.private ? '应用已隐藏' : r.app + (editable ? ' · 右键查看按应用分流' : '');
        const mask = !this.revealed && !!r.host && r.host !== empty;
        put(c[1].firstChild,mask ? '••••••••' : r.host || empty);
        c[1].classList.toggle('cn-masked',mask);
        c[1].title = mask ? '目标地址已隐藏' : r.host || empty;
        for (const k of [2,3,4]) {
          const conceal = k === 3 && this.private;
          const value = conceal ? '••••••••' : r[fields[k][0]];
          put(c[k].firstChild,value);
          c[k].classList.toggle('cn-masked',conceal);
          c[k].title = conceal ? '链路已隐藏' : value;
        }
        c[2].classList.toggle('cn-udp',r.network === 'UDP');
        for (const k of [5,6,7]) {
          const n = this.amount(r,fields[k][0]);
          put(c[k].firstChild,this.byRate ? describeRate(n) : size(n).join(' ').trim());
          c[k].title = this.byRate ? r.speed ? '近 ' + r.speed.seconds.toFixed(1) + ' 秒平均 ' + digits.format(n) + ' 字节/秒' : '等待连续采样' :
            number(n) ? digits.format(n) + ' 字节' : empty;
        }
        const bar = c[7].lastChild;
        bar.hidden = !this.amount(r,'total');
        bar.firstChild.style.width = (this.amount(r,'down') || 0) / peak * 100 + '%';
        bar.lastChild.style.width = (this.amount(r,'up') || 0) / peak * 100 + '%';
        put(c[8].firstChild,age(r.age));
        c[8].title = r.started ? '开始于 ' + startedAt.format(r.started) : empty;
        if (this.native) {
          put(c[2].lastChild,protocol === 'Shadowsocks' ? 'SS' : protocol);
          if (protocol) c[2].title = r.network + ' · 出口协议 ' + protocol;
          put(c[8].lastChild,stateOf(r));
          c[8].lastChild.classList.toggle('cn-active',!!r.speed?.total);
          c[8].title += r.speed ? ' · 近 ' + r.speed.seconds.toFixed(1) + ' 秒' + stateOf(r) : ' · 等待连续采样';
        }
      });
    }
  };
})();
