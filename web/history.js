'use strict';

// Local-only aggregates. A bucket contains no raw snapshot, route, endpoint,
// probe detail, origin, country, subscription, or free-form event message.
(function (root) {
  const HOUR = 3600000, DAY = HOUR * 24, QUARTER = HOUR / 4;
  const POLICY = 'orbit.history.v2.policy', PREFIX = 'orbit.history.v2.hour.';
  const DAYS = [0, 1, 7, 30];
  const MAX_CHARS = 2350000, MAX_ROW = 400000, MAX_NODES = 256, MAX_READINGS = 4096;
  const REASONS = new Map([
    ['manual', '手动切换'], ['auto', '自动切换'], ['automatic', '自动切换'],
    ['external', '外部切换'], ['rollback', '回退'], ['failover', '自动切换'],
    ['手动', '手动切换'], ['自动', '自动切换'], ['外部', '外部切换'],
    ['手动切换', '手动切换'], ['自动切换', '自动切换'], ['外部切换', '外部切换'],
    ['回退', '回退']
  ]);

  function publicName(raw) {
    if (typeof raw !== 'string' || raw.length > 96) return '';
    const name = raw.normalize('NFKC').replace(/ +/g, ' ').trim();
    // Restrict persisted labels further than the host. Drop the entire name if
    // ambiguous, rather than persisting fragments of credentials or addresses.
    if (!name || /^(?:名称已隐藏|DIRECT|REJECT|REJECT-DROP|PASS|GLOBAL|UNKNOWN|__proto__)$/i.test(name) ||
        !/^[\p{L}\p{N}\u{1F1E6}-\u{1F1FF}\[\]【】()_+×·\-| ]+$/u.test(name) ||
        !/\p{L}/u.test(name) ||
        /secret|token|passwd|password|uuid|密钥|口令|密码|订阅|私钥|api[ _-]?key|bearer|https?|[a-z0-9_-]{19,}|\d{8}/i.test(name)) return '';
    return name;
  }

  // The native host provides an opaque installation-bound identity for the
  // *current* baseline. Keep its original spelling separate from the normalized
  // display label. A key is never accepted from a snapshot or a node field.
  function identity(raw, key, label) {
    if (!label || label.length > 96 || typeof key !== 'string' || key.length !== 32 || !/^[0-9a-f]{32}$/i.test(key) ||
        /\p{C}/u.test(raw)) return '';
    // For canonical names (the usual case) the complete tag is just the key.
    // Save spelling differences only when the same publicName filter passed.
    return key.toLowerCase() + (raw === label ? '' : raw);
  }
  function validTag(tag, label) {
    if (typeof tag !== 'string' || tag.length < 32 || tag.length > 128) return false;
    const raw = tag.slice(32) || label;
    return publicName(raw) === label && identity(raw,tag.slice(0,32),label) === tag;
  }
  // One key per node-hour in the common case. If the node changes within an
  // hour, record only the cutovers [time,tag,...]. Empty tags mark unbound
  // observations, including measurements made before the baseline was known.
  function tagReading(values, t, tag) {
    const track = values.track;
    if (!values.length) {
      if (tag) values.track = tag;
    } else if (Array.isArray(track)) {
      if (track.at(-1) !== tag) track.push(t,tag);
    } else if ((track || '') !== tag) values.track = [values[0],track || '',t,tag];
  }
  function restoreTrack(values, label, track) {
    if (validTag(track,label)) { values.track = track; return; }
    if (!Array.isArray(track) || track.length < 4 || track.length % 2 ||
        track.length > values.length || track[0] !== values[0]) return;
    let j = 0;
    for (let i = 0; i < track.length; i += 2) {
      const start = track[i], tag = track[i+1];
      if (!Number.isInteger(start)) return;
      while (j < values.length && values[j] < start) j += 2;
      if (j >= values.length || values[j] !== start || (tag !== '' && !validTag(tag,label))) return;
      j += 2;
    }
    values.track = track;
  }
  function trimTrack(values) {
    const track = values.track;
    if (!Array.isArray(track)) return;
    let i = 0;
    while (i + 2 < track.length && track[i+2] <= values[0]) i += 2;
    if (i) track.splice(0,i);
    track[0] = values[0];
    if (track.length === 2) values.track = track[1];
  }

  // JavaScriptSerializer emits /Date(epochMilliseconds)/ for NodeInfo.At.
  // An optional .NET offset is descriptive; the number already refers to UTC.
  function timestamp(raw) {
    if (typeof raw === 'number') return raw;
    if (raw instanceof Date) return raw.getTime();
    if (typeof raw !== 'string' || raw.length > 50) return NaN;
    const match = /^\/Date\((-?\d+)(?:[+-]\d{4})?\)\/$/.exec(raw);
    return match ? Number(match[1]) : /^\d{4}-\d\d-\d\dT/.test(raw) ? Date.parse(raw) : NaN;
  }

  const percent = (ok, total) => total ? Math.round(ok * 10000 / total) / 100 : null;
  const rounded = value => Math.round(value * 100) / 100;
  const hoursIn = n => typeof n === 'number' && Number.isFinite(n) && n > 0 ? Math.min(n, 720) : 24;
  const hourAt = t => {
    const d = new Date(t);
    return t - d.getMinutes() * 60000 - d.getSeconds() * 1000 - d.getMilliseconds();
  };
  const dayAt = t => {
    const d = new Date(t);
    return [d.getFullYear(), String(d.getMonth() + 1).padStart(2, '0'),
      String(d.getDate()).padStart(2, '0')].join('-');
  };
  // Most civil hours last 3,600 seconds, even on a daylight-saving day.
  // A partial shift (e.g. Lord Howe Island) can split a wall-clock hour.
  // Find the offset boundary once per affected hour, never per observation.
  function offsetChange(a, z) {
    const offset = new Date(a).getTimezoneOffset();
    if (new Date(z).getTimezoneOffset() === offset) return null;
    while (z - a > 1) {
      const mid = a + Math.floor((z - a) / 2);
      if (new Date(mid).getTimezoneOffset() === offset) a = mid;
      else z = mid;
    }
    return z;
  }
  function hourIndex(rows, time) {
    let left = 0, right = rows.length;
    while (left + 1 < right) {
      const mid = (left + right) >> 1;
      if (rows[mid].at <= time) left = mid;
      else right = mid;
    }
    return left;
  }
  const nodeOrder = (a,b) => (b.durationMs || 0) - (a.durationMs || 0) || b.samples - a.samples ||
    a.name.localeCompare(b.name,'zh-CN');
  function quality() {
    return {samples:0, ok:0, mean:0, m2:0, at:null, latest:null, durationMs:null};
  }
  function addReading(q, at, delay) {
    q.samples++;
    if (at >= q.at) { q.at = at; q.latest = delay || null; }
    if (delay <= 0) return;
    // Welford's online variance of successful RTTs. Zero denotes failure.
    const delta = delay - q.mean;
    q.mean += delta / ++q.ok;
    q.m2 += delta * (delay - q.mean);
  }
  function asStats(q, now) {
    return {
      samples:q.samples, mean:q.ok ? rounded(q.mean) : null,
      jitter:q.ok > 1 ? rounded(Math.sqrt(Math.max(0, q.m2 / q.ok))) : null,
      success:percent(q.ok, q.samples), latest:q.latest, ageMs:q.at == null ? null : now - q.at
    };
  }
  const volume = () => ({down:null, up:null, ms:0});
  const checks = () => ({samples:0, ok:0, success:null});
  function addVolume(row, down, up, ms) {
    row.ms += ms;
    row.down = (row.down || 0) + down;
    row.up = (row.up || 0) + up;
  }
  function finishVolume(row) {
    if (row.ms) { row.down = Math.round(row.down); row.up = Math.round(row.up); }
  }

  // Arrays use offsets from the bucket's epoch, in milliseconds.
  // traffic = [start,end,downBytes,upBytes] for a continuous measured interval
  // active = [start,end,node] for matching consecutive global-mode snapshots
  // probes = [time,-1 | 0 | elapsedDownMs] for up, first down, continuing down
  // switches = [time,node,reason], tests = Map(node -> [time,delay,...]).
  function bucket(at) {
    return {at, traffic:[], active:[], probes:[], switches:[], tests:new Map(),
      readings:0, dirty:false, chars:0};
  }
  function encode(b) {
    // Compact exact timestamps let rolling-window queries exclude old tests
    // without estimating counts in the first partial hour.
    const tests = Array.from(b.tests, ([name, values]) => {
      const entry = [name, values.map(v => v.toString(36)).join('.')];
      if (values.track) entry.push(values.track);
      return entry;
    });
    // A bare timestamp means success. Only failures require an elapsed field.
    const probes = b.probes.map(([t,v]) => t.toString(36) + (v < 0 ? '' : ':' + v.toString(36))).join('.');
    return JSON.stringify([b.traffic, b.active, probes, b.switches, tests]);
  }
  function decode(at, text, now) {
    if (typeof text !== 'string' || text.length > MAX_ROW) throw new Error('size');
    const data = JSON.parse(text), b = bucket(at);
    if (!Array.isArray(data) || data.length !== 5) throw new Error('shape');
    const [traffic, active, packedProbes, switches, tests] = data;
    if (![traffic,active,switches,tests].every(Array.isArray) || typeof packedProbes !== 'string' ||
        packedProbes.length > 16384 || !/^[0-9a-z.:]*$/.test(packedProbes)) throw new Error('shape');
    const probes = packedProbes ? packedProbes.split('.') : [];
    const offset = n => Number.isInteger(n) && n >= 0 && n < HOUR && at + n <= now;
    const interval = (a,z) => offset(a) && Number.isInteger(z) && z > a && z <= HOUR && at + z <= now;
    const bytes = n => Number.isFinite(n) && n >= 0 && n <= Number.MAX_SAFE_INTEGER;
    if (traffic.length > 1024 || active.length > 1024 || probes.length > 1024 ||
        switches.length > 256 || tests.length > MAX_NODES) throw new Error('limit');
    for (const [a,z,down,up] of traffic) {
      if (interval(a,z) && bytes(down) && bytes(up) && a >= (b.traffic.at(-1)?.[1] ?? 0))
        b.traffic.push([a,z,down,up]);
    }
    for (const [a,z,raw] of active) {
      const name = publicName(raw);
      if (interval(a,z) && name && a >= (b.active.at(-1)?.[1] ?? 0)) b.active.push([a,z,name]);
    }
    for (const piece of probes) {
      const [rawT,rawV] = piece.split(':');
      const t = parseInt(rawT,36), v = rawV == null ? -1 : parseInt(rawV,36);
      if (offset(t) && Number.isInteger(v) && v >= -1 && v <= 420000 &&
          t > (b.probes.at(-1)?.[0] ?? -1)) b.probes.push([t,v]);
    }
    for (const [t,raw,reason] of switches) {
      const name = publicName(raw);
      if (offset(t) && name) b.switches.push([t,name,REASONS.get(reason) || '切换']);
    }
    for (const [raw,packed,track] of tests) {
      const name = publicName(raw);
      if (!name || typeof packed !== 'string' || !/^[0-9a-z.]+$/.test(packed)) continue;
      const values = packed.split('.').map(x => parseInt(x, 36));
      const valid = [];
      for (let i = 0; i + 1 < values.length && b.readings < MAX_READINGS; i += 2) {
        const t = values[i], delay = values[i + 1];
        if (offset(t) && t > (valid.at(-2) ?? -1) && Number.isInteger(delay) && delay >= 0 && delay <= 600000) {
          valid.push(t, delay);
          b.readings++;
        }
      }
      if (valid.length) {
        // A malformed or partially clipped identity record remains readable
        // by the historical charts only. Never guess a key or cutover.
        if (raw === name && !b.tests.has(name) && valid.length === values.length) restoreTrack(valid,name,track);
        b.tests.set(name, valid);
      }
    }
    b.chars = text.length;
    return b;
  }

  class OrbitHistory {
    constructor(options = {}) {
      this._now = typeof options.now === 'function' ? options.now : Date.now;
      this._notify = typeof options.notify === 'function' ? options.notify : () => {};
      this._prefix=PREFIX;
      this._policyName=POLICY;
      this._scope='';
      this._library='';
      this._maxChars=MAX_CHARS;
      this._store = null;
      this._days = 7;
      this._floor = 0;
      this._rows = new Map();
      this._seen = new Map();
      this._warned = new Set();
      this._identities = null;
      // Keep only one current reading when the per-hour disk budget is full.
      // This map is scoped to the current key set and is never persisted.
      this._overflow = new Map();
      // Valid live labels can contain ratings (#, 0.5x), directional arrows or
      // symbols. Such labels never enter a disk bucket. Each has at most 12
      // baseline points and is forgotten with the host's session key set.
      this._temporary = new Map();
      this._ambiguous = null;
      this._limitedAt = 0;
      this._limitDirty = false;
      this._resetLive();
      this._highMark = this._lastFlush = this._now();
      try {
        this._store = 'storage' in options ? options.storage : root.localStorage;
        if (this._store) this._load();
        else this._warn('storage');
      } catch { this._disable(); }
      if (typeof root.addEventListener === 'function') {
        root.addEventListener('pagehide', () => this.flush());
        root.document?.addEventListener('visibilitychange', () => {
          if (root.document.hidden) this.flush();
        });
      }
    }
    // The same display name can belong to unrelated subscriptions. Never
    // carry a sample window, a node key or a retention policy across profiles.
    useProfile(id, ids) {
      const valid=Array.isArray(ids)?[...new Set(ids.filter(k=>typeof k==='string'&&/^[a-z0-9-]{1,64}$/i.test(k)))].slice(0,16):[];
      if(!valid.includes(id))id='';
      const library=valid.slice().sort().join('|');
      const changed=id!==this._scope, membership=library!==this._library;
      const now=this._now();
      if(!changed&&!membership&&this._swept&&now-this._swept<HOUR)return false;
      if(changed){
        this.flush();
        this.setIdentities(null);
        this._limitedAt=0;this._limitDirty=false;this._warned.delete('limit');
        this._scope=id;
        this._prefix=id?'orbit.history.v3.'+id+'.hour.':PREFIX;
        this._policyName=id?'orbit.history.v3.'+id+'.policy':POLICY;
        this._rows.clear();this._seen.clear();this._resetLive();
        this._days=7;this._floor=0;this._highMark=this._lastFlush=now;
        if(!this._store&&this._blocked)this._store=this._blocked;
      }
      this._library=library;
      this._maxChars=Math.floor(MAX_CHARS/Math.max(valid.length,1));
      try{
        if(this._store&&(membership||!this._swept||now-this._swept>=HOUR)){
          this._swept=now;
          const store=this._store, grouped=new Map();
          for(let i=store.length-1;i>=0;i--){
            const key=store.key(i);
            const m=/^orbit\.history\.v3\.([a-z0-9-]{1,64})\.(policy|hour\.(\d+))$/i.exec(key);
            if(!m)continue;
            if(!valid.includes(m[1])){store.removeItem(key);continue}
            if(m[1]===id||m[2]==='policy')continue;
            if(!grouped.has(m[1]))grouped.set(m[1],[]);
            grouped.get(m[1]).push([key,Number(m[3])]);
          }
          for(const [uid,entries] of grouped){
            const policyName = 'orbit.history.v3.'+uid+'.policy';
            let days=7, floor=0, clipped=false;
            try {
              const policy = JSON.parse(store.getItem(policyName));
              if (DAYS.includes(policy?.[0])) days=policy[0];
              if (Number.isSafeInteger(policy?.[1]) && policy[1] >= 0) floor=policy[1];
            } catch {}
            let budget=this._maxChars;
            for(const [key,at] of entries.sort((a,b)=>b[1]-a[1])){
              const size=store.getItem(key)?.length||0;
              if(!days||at+HOUR<=Math.max(floor,now-days*DAY)||at>now)store.removeItem(key);
              else if(size>budget){store.removeItem(key);clipped=true}
              else budget-=size;
            }
            // Library growth can reduce the budget of an inactive profile.
            if (clipped) store.setItem(policyName,JSON.stringify([days,floor,now]));
          }
        }
        if(changed&&this._store)this._load();
        else if(membership)this.flush();
      }catch{this._disable()}
      return changed;
    }
    get retention() { return this._days; }
    get persistent() { return !!this._store && this._days !== 0; }
    get coverageLimit() { return this._limitedAt > 0 && this._limitedAt >= this._cutoff(this._now()); }
    setIdentities(entries) {
      this._overflow.clear();
      this._temporary.clear();
      // null = legacy view. [] = explicit, empty session. Neither can score
      // stored rows. No object or additional property from the host is kept.
      const map = this._identities = entries === null ? null : new Map();
      this._ambiguous = null;
      if (!map || !Array.isArray(entries)) return;
      if (entries.length > 2048) { this._warn('limit'); return; }
      for (const entry of entries) {
        const raw = entry?.name, label = publicName(raw);
        if (!label) {
          if (typeof raw!=='string'||!raw.trim()||raw.length>160||/\p{C}/u.test(raw)||
              /secret|token|password|passwd|bearer|http|:\/\/|@|密钥|口令|密码|订阅|私钥|\d{8}|^(?:DIRECT|REJECT|PASS|GLOBAL|UNKNOWN|__proto__)$/i.test(raw))continue;
          const key=typeof entry.key==='string'&&/^[a-f0-9]{32}$/i.test(entry.key)?entry.key.toLowerCase():'';
          const previous=this._temporary.get(raw);
          if(!key||(previous!==undefined&&previous?.key!==key))this._temporary.set(raw,null);
          else this._temporary.set(raw,{key,points:[]});
          continue;
        }
        const key = identity(raw,entry.key,label);
        const previous = map.get(label);
        if (!key || (previous !== undefined && (previous?.raw !== raw || previous.key !== key))) {
          // A normalization collision or inconsistent duplicate disqualifies
          // every spelling of the label even if a subsequent row is valid.
          map.set(label,null);
        } else map.set(label,{raw,key});
      }
    }
    _warn(type, now) {
      if (type === 'limit') {
        now ??= this._now();
        if (this._limitedAt === now) return;
        if (!this._limitedAt || Math.floor(now / HOUR) !== Math.floor(this._limitedAt / HOUR))
          this._limitDirty = true;
        this._limitedAt = now;
      }
      if (this._warned.has(type)) return;
      this._warned.add(type);
      const text = {
        storage:'历史记录无法写入本机，本次改用内存。旧记录可能仍在磁盘上。',
        invalid:'部分本地历史记录格式异常，已跳过。',
        limit:'历史记录达到容量上限，部分节点或时段未保留。'
      };
      try { this._notify(text[type]); } catch { /* The monitoring loop must continue. */ }
    }
    _disable() {
      // An explicit clear can still succeed when setItem hit a quota limit.
      if (this._store) this._blocked = this._store;
      this._store = null;
      this._warn('storage');
    }
    _resetLive() {
      this._previousRate = this._active = this._lastProbe = null;
    }
    _keys() {
      const keys = [];
      for (let i = 0; i < this._store.length; i++) {
        const key = this._store.key(i);
        if (typeof key === 'string' && key.startsWith(this._prefix)) keys.push(key);
      }
      return keys;
    }
    _load() {
      const now = this._now();
      const policy = this._store.getItem(this._policyName);
      if (policy != null) {
        try {
          const [days, floor, limitedAt] = JSON.parse(policy);
          if (!DAYS.includes(days) || !Number.isSafeInteger(floor) || floor < 0) throw new Error();
          this._days = days;
          this._floor = days ? floor : now;
          if (days && Number.isSafeInteger(limitedAt) && limitedAt > floor && limitedAt <= now)
            this._limitedAt = limitedAt;
        } catch { this._warn('invalid'); }
      }
      let size = 0;
      const cutoff = this._cutoff(now);
      const keys = this._keys().sort((a,b) => Number(b.slice(this._prefix.length)) - Number(a.slice(this._prefix.length)));
      for (const key of keys) {
        const at = Number(key.slice(this._prefix.length));
        if (!this._days || !Number.isSafeInteger(at) || key !== this._prefix + at ||
            at + HOUR <= cutoff || at > now || this._rows.size >= 721) {
          this._store.removeItem(key);
          continue;
        }
        const text = this._store.getItem(key);
        let b;
        try { b = decode(at,text,now); }
        catch { this._warn('invalid'); this._store.removeItem(key); continue; }
        if (size + b.chars > this._maxChars) {
          this._store.removeItem(key);
          this._warn('limit');
          continue;
        }
        size += b.chars;
        this._rows.set(at,b);
        for (const [name, values] of b.tests) {
          if (!this._seen.has(name)) this._seen.set(name, at + values.at(-2));
        }
      }
      this._trim(now);
      this.flush();
    }
    _cutoff(now) { return Math.max(this._floor, now - (this._days || 30) * DAY); }
    _row(t) {
      const start = hourAt(t);
      let row = this._rows.get(start);
      if (!row) { row = bucket(start); this._rows.set(start, row); }
      row.dirty = true;
      return row;
    }
    _forget(at) {
      const b = this._rows.get(at);
      if (b) for (const name of b.tests.keys()) {
        const latest = this._seen.get(name);
        if (latest >= at && latest < at + HOUR) this._seen.delete(name);
      }
      this._rows.delete(at);
      if (this._store) {
        try { this._store.removeItem(this._prefix + at); } catch { this._disable(); }
      }
    }
    _trim(now) {
      const cutoff = this._cutoff(now);
      for (const [at,b] of this._rows) {
        if (at + HOUR <= cutoff || at > now) { this._forget(at); continue; }
        if (at >= cutoff) continue;
        const edge = cutoff - at;
        for (const records of [b.probes,b.switches]) {
          while (records.length && records[0][0] < edge) { records.shift(); b.dirty = true; }
        }
        for (const records of [b.traffic,b.active]) {
          while (records.length && records[0][1] <= edge) { records.shift(); b.dirty = true; }
          const part = records[0];
          if (part && part[0] < edge) {
            if (records === b.traffic) {
              const keep = (part[1] - edge) / (part[1] - part[0]);
              part[2] *= keep; part[3] *= keep;
            }
            part[0] = edge; b.dirty = true;
          }
        }
        for (const [name, values] of b.tests) {
          let skip = 0;
          while (skip < values.length && values[skip] < edge) skip += 2;
          if (!skip) continue;
          b.readings -= skip / 2;
          if (skip === values.length) b.tests.delete(name);
          else { values.splice(0,skip); trimTrack(values); }
          b.dirty = true;
        }
      }
      for (const [name,t] of this._seen) if (t < cutoff || t > now) this._seen.delete(name);
    }
    _tick(now) {
      // A backwards clock correction must not credit the same interval twice.
      if (now < this._highMark) { this._resetLive(); return false; }
      this._highMark = now;
      if (now - this._lastFlush >= 30000) this.flush();
      return true;
    }
    flush() {
      const now = Math.max(this._now(), this._highMark);
      this._lastFlush = now;
      this._trim(now);
      const pending = new Map();
      let chars = 0;
      for (const b of this._rows.values()) {
        if (b.dirty) {
          const text = encode(b);
          if (text.length > MAX_ROW) {
            this._warn('limit');
            this._forget(b.at);
            continue;
          }
          pending.set(b.at, text);
          b.chars = text.length;
          b.dirty = false;
        }
        chars += b.chars;
      }
      if (chars > this._maxChars || this._rows.size > 721) {
        this._warn('limit');
        for (const at of [...this._rows.keys()].sort((a,b) => a-b)) {
          if (chars <= this._maxChars && this._rows.size <= 721) break;
          chars -= this._rows.get(at).chars;
          this._forget(at);
          pending.delete(at);
        }
      }
      if (!this._store) return false;
      if (this._days) {
        try {
          for (const [at,text] of pending) this._store.setItem(this._prefix + at, text);
          if (this._limitDirty) this._writePolicy();
        }
        catch { this._disable(); return false; }
      }
      return true;
    }
    _writePolicy() {
      const policy = [this._days, this._days ? this._floor : 0];
      if (this._days && this.coverageLimit) policy.push(this._limitedAt);
      this._store.setItem(this._policyName,JSON.stringify(policy));
      this._limitDirty = false;
    }
    _policy(wipe) {
      if (wipe) {
        this._rows.clear();
        this._seen.clear();
        this._overflow.clear();
        for (const row of this._temporary.values()) if(row)row.points.length=0;
        this._limitedAt = 0;
        this._limitDirty = false;
        this._warned.delete('limit');
        this._resetLive();
        this._highMark = this._lastFlush = this._now();
        if (!this._store && this._blocked) this._store = this._blocked;
      }
      if (!this._store) return false;
      try {
        if (wipe) for (const key of this._keys()) this._store.removeItem(key);
        this._writePolicy();
      } catch { this._disable(); return false; }
      return this.flush();
    }
    setRetention(days) {
      if (!DAYS.includes(days)) return false;
      const wipe = days !== this._days && (!days || !this._days);
      this._days = days;
      // Never retroactively persist observations made in session-only mode.
      if (wipe) this._floor = this._now();
      return this._policy(wipe);
    }
    clear() {
      // Do not re-import the same pre-clear /proxies history on the next poll.
      this._floor = this._now();
      return this._policy(true);
    }

    onSnapshot(data) {
      const now = this._now();
      if (!this._tick(now)) return;
      if (!data || data.Error) {
        this._active = this._lastProbe = null;
        return;
      }
      const name = data.Mode === 'global' ? publicName(data.Node) : '';
      const before = this._active;
      if (before && name !== before.name) this._lastProbe = null;
      // The host polls every four seconds. Credit only matching observations.
      if (before && name && before.name === name && now > before.time && now - before.time <= 12000) {
        this._spans(before.time, now, (b,a,z) => {
          const tail = b.active.at(-1);
          if (tail && tail[1] === a && tail[2] === name) tail[1] = z;
          else this._append(b.active, [a,z,name]);
        });
      }
      this._active = name ? {name,time:now} : null;
      if (!Array.isArray(data.Regions)) return;
      const cutoff = this._cutoff(now);
      const groups = data.Regions.filter(g => !g?.Error && Array.isArray(g?.Nodes));
      // The host may confirm only a subset of the snapshot. Check for a
      // missing sibling before recording anything, regardless of node order.
      this._ambiguous = null;
      if (this._identities?.size) for (const g of groups) for (const item of g.Nodes) {
        const raw = item?.Name;
        if (this._identities.get(raw)?.raw === raw) continue;
        const label = publicName(raw), entry = this._identities.get(label);
        if (entry && entry.raw !== raw) (this._ambiguous ??= new Set()).add(label);
      }
      const total = groups.reduce((sum,g) => sum + g.Nodes.length,0);
      if (total <= MAX_NODES) {
        for (const g of groups) for (const item of g.Nodes) this._observe(item,now,cutoff);
        return;
      }
      // Rotate the first eligible node by hour, not by poll. Give the current
      // route first access to a new bucket, without evicting existing samples.
      if (name) for (const g of groups) {
        const item = g.Nodes.find(n => n?.Name === data.Node);
        if (item) { this._observe(item,now,cutoff); break; }
      }
      const start = (Math.floor(now/HOUR) * (MAX_NODES - 1)) % total;
      let i = 0, j = start;
      while (j >= groups[i].Nodes.length) j -= groups[i++].Nodes.length;
      for (let n = 0; n < total; n++) {
        while (j >= groups[i].Nodes.length) { i = (i + 1) % groups.length; j = 0; }
        this._observe(groups[i].Nodes[j++],now,cutoff);
      }
    }
    _observe(node,now,cutoff) {
      const delay = node?.Delay;
      if (!Number.isInteger(delay) || delay < 0 || delay > 600000) return;
      const at = timestamp(node.At);
      if (!Number.isSafeInteger(at) || at < cutoff || at > now || at <= this._floor) return;
      const raw = node.Name, label = publicName(raw);
      if (!label){
        const live=this._temporary.get(raw);
        if(!live||at<=(live.points.at(-2)??-1))return;
        if(live.points.length>=24)live.points.splice(0,2);
        live.points.push(at,delay);
        return;
      }
      if (at <= (this._seen.get(label) || 0)) return;
      const start = hourAt(at), b = this._rows.get(start) || this._row(at);
      const entry=this._identities?.get(label);
      if (b.readings >= MAX_READINGS || (!b.tests.has(label) && b.tests.size >= MAX_NODES)) {
        if (entry?.raw===raw && !this._ambiguous?.has(label) && at>(this._overflow.get(raw)?.at||0))
          this._overflow.set(raw,{key:entry.key,at,delay});
        this._warn('limit',now);
        return;
      }
      if (!b.tests.has(label)) b.tests.set(label, []);
      if (at>=(this._overflow.get(raw)?.at||0)) this._overflow.delete(raw);
      const values = b.tests.get(label);
      tagReading(values,at - start,entry?.raw === raw && !this._ambiguous?.has(label) ? entry.key : '');
      values.push(at - start,delay);
      b.dirty = true;
      b.readings++;
      this._seen.set(label,at);
    }
    _append(list, item, capacity = 1024) {
      if (list.length >= capacity) { list.shift(); this._warn('limit'); }
      list.push(item);
    }
    _spans(start, end, visit) {
      for (let t = start; t < end;) {
        const b = this._row(t);
        const next = Math.min(end, b.at + HOUR, (Math.floor(t / QUARTER) + 1) * QUARTER);
        visit(b, t - b.at, next - b.at);
        t = next;
      }
    }
    onNativeUsage(rows) {
      if(!Array.isArray(rows)||rows.length>10080)return;
      const now=this._now();
      if(!this._tick(now))return;
      this._previousRate=null;
      const cutoff=this._cutoff(now);
      // Native counters measure transferred bytes even while no document is
      // running. Reject overlaps on a replay instead of adding them twice.
      for(const row of rows){
        if(!Array.isArray(row)||row.length!==4||!row.every(Number.isSafeInteger))continue;
        const [start,end,down,up]=row,elapsed=end-start;
        if(start<0||elapsed<=0||elapsed>60000||end<=cutoff||end>now+2000||down<0||up<0||down>6e13||up>6e13)continue;
        this._spans(Math.max(start,cutoff),end,(b,a,z)=>{
          const tail=b.traffic.at(-1);
          if(tail&&tail[1]>a)a=tail[1];
          if(z<=a)return;
          const factor=(z-a)/elapsed,d=down*factor,u=up*factor;
          if(tail&&tail[1]===a&&(b.at+a)%QUARTER!==0){
            tail[1]=z;tail[2]+=d;tail[3]+=u;
          }else this._append(b.traffic,[a,z,d,u]);
        });
      }
    }
    onTraffic(down, up) {
      const now = this._now();
      if (!this._tick(now)) return;
      const prev = this._previousRate;
      if (![down,up].every(v => Number.isFinite(v) && v >= 0 && v <= 1e12)) {
        this._previousRate = null;
        return;
      }
      this._previousRate = {time:now, down, up};
      if (!prev) return;
      const dt = now - prev.time;
      if (dt < 250 || dt > 1800) return;
      // Trapezoidal integration between two actual rate readings. Break at
      // every missing point, long gap, quarter hour and local midnight.
      this._spans(prev.time, now, (b,a,z) => {
        const fraction = (b.at - prev.time + (a + z) / 2) / dt;
        const bytes = (old, v) => (old + fraction * (v - old)) * (z - a) / 1000;
        const d = bytes(prev.down,down), u = bytes(prev.up,up);
        const tail = b.traffic.at(-1);
        if (tail && tail[1] === a && (b.at + a) % QUARTER !== 0) {
          tail[1] = z; tail[2] += d; tail[3] += u;
        } else this._append(b.traffic, [a,z,d,u]);
      });
    }
    onProbe(probe, intervalSeconds = 60) {
      const now = this._now();
      if (!this._tick(now)) return;
      if (probe?.Status !== 'Up' && probe?.Status !== 'Down') {
        this._lastProbe = null;
        return;
      }
      const prev = this._lastProbe, down = probe.Status === 'Down';
      if (prev && prev.time === now && prev.port === probe.Port) return;
      const interval = [30,60,120,300].includes(intervalSeconds) ? intervalSeconds : 60;
      const gap = prev ? now - prev.time : 0;
      const continuous = prev && prev.down && prev.port === probe.Port && gap > 0 &&
        gap <= Math.max(interval, prev.interval) * 1300 + 12000;
      const b = this._row(now);
      this._append(b.probes, [now - b.at, !down ? -1 : continuous ? gap : 0]);
      this._lastProbe = {time:now, down, port:probe.Port, interval};
      this.flush();
    }
    onSwitch(raw, reason) {
      const name = publicName(raw);
      if (!name) return;
      const now = this._now();
      if (!this._tick(now)) return;
      const b = this._row(now);
      const last = b.switches.at(-1);
      if (last && last[1] === name && now - b.at - last[0] < 1500) return;
      this._append(b.switches, [now - b.at, name, REASONS.get(reason) || '切换'], 256);
      if (this._active?.name !== name) this._active = null;
      this._lastProbe = null;
      this.flush();
    }

    // The list view only needs running moments. Collect detached points when
    // opening a node, keeping the same privacy, time and retention filters.
    _nodeQuality(name, from, to, points) {
      const edge = Math.max(this._cutoff(to), from);
      const q = quality();
      if (name) this._rows.forEach((b,at) => {
        if (at + HOUR <= edge || at > to) return;
        const values = b.tests.get(name);
        if (!values) return;
        for (let i = 0; i < values.length; i += 2) {
          const time = at + values[i], delay = values[i+1];
          if (time < edge || time > to) continue;
          addReading(q,time,delay);
          if (points) points.push({at:time,delay});
        }
      });
      return q;
    }
    stats(raw, hours = 24) {
      const name = publicName(raw), now = this._now();
      return asStats(this._nodeQuality(name,now - hoursIn(hours) * HOUR,now),now);
    }

    // Batch scoring has stricter semantics than the retrospective charts.
    // Only the current exact name/key pair contributes. In particular, a
    // legacy row is never retroactively assigned to a newly imported node.
    assess(names, hours = 24, includeLive = false, withTrend = false) {
      // A sparkline follows the exact same identity checks as the numerical
      // assessment. Keep only the most recent sixteen readings, including
      // unsuccessful probes. Buckets can be inserted out of time order.
      const remember=(q,at,delay)=>{
        // Only the selected line can request a timeline. Its points pass
        // through the same retention, spelling and identity checks as scoring.
        if(withTrend==='timeline'&&names.length===1){
          (q.timeline||(q.timeline=[])).push([at,delay]);return;
        }
        const list=q.recent||(q.recent=[]);
        if(list.length===16&&at<list[0][0])return;
        let i=list.length;
        while(i&&list[i-1][0]>at)i--;
        list.splice(i,0,[at,delay]);
        if(list.length>16)list.shift();
      };
      const trend=(result,q)=>{
        if(withTrend==='timeline'&&names.length===1)result.timeline=q.timeline||[];
        else if(withTrend)result.trend=(q.recent||[]).map(p=>p[1]);
        return result;
      };
      const result = new Map(), targets = new Map();
      if (!Array.isArray(names)) return result;
      const to = this._now(), edge = Math.max(this._cutoff(to),to - hoursIn(hours) * HOUR);
      for (const raw of names) {
        if (typeof raw !== 'string' || result.has(raw)) continue;
        result.set(raw,null);
        const label = publicName(raw);
        if(!label&&includeLive&&this._temporary.get(raw)){
          const {points}=this._temporary.get(raw),q=quality(),delays=[];
          let firstAt=null;
          for(let i=0;i<points.length;i+=2){
            const time=points[i],delay=points[i+1];
            if(time<edge||time>to)continue;
            firstAt??=time;
            addReading(q,time,delay);
            if(withTrend)remember(q,time,delay);
            if(delay>0)delays.push(delay);
          }
          result.set(raw,trend({...asStats(q,to),ok:q.ok,...quantiles(delays.sort((a,b)=>a-b)),firstAt,lastAt:q.at,sessionOnly:true},q));
          continue;
        }
        if (!label) continue;
        const entry = this._identities?.get(label);
        if (targets.has(label) || entry?.raw !== raw || this._ambiguous?.has(label)) targets.set(label,null);
        else targets.set(label,{key:entry.key,raw,stats:null});
      }
      const read = (b,label,values) => {
        const item = targets.get(label), track = values.track;
        if (!item || !track) return;
        const cuts = Array.isArray(track);
        if (!cuts && item.key !== track) return;
        let j = 0;
        for (let i = 0; i < values.length; i += 2) {
          const offset = values[i], time = b.at + offset;
          if (time < edge || time > to) continue;
          if (cuts) {
            while (j+2 < track.length && track[j+2] <= offset) j += 2;
            if (track[j+1] !== item.key) continue;
          }
          const q = item.stats || (item.stats = {...quality(),firstAt:time,delays:[]});
          q.firstAt = Math.min(q.firstAt,time);
          const delay = values[i+1];
          addReading(q,time,delay);
          if(withTrend)remember(q,time,delay);
          if (delay > 0) q.delays.push(delay);
        }
      };
      if (this._identities?.size && targets.size) for (const b of this._rows.values()) {
        if (b.at + HOUR <= edge || b.at > to) continue;
        if (targets.size < b.tests.size) {
          for (const label of targets.keys()) {
            const values = b.tests.get(label);
            if (values) read(b,label,values);
          }
        } else for (const [label,values] of b.tests) read(b,label,values);
      }
      const empty = {...asStats(quality(),to),ok:0,median:null,p95:null,firstAt:null,lastAt:null};
      for (const item of targets.values()) {
        if(includeLive && item) {
          const point=this._overflow.get(item.raw);
          if(point && point.key===item.key && point.at>=edge && point.at<=to && point.at>(item.stats?.at??0)) {
            const q=item.stats||(item.stats={...quality(),firstAt:point.at,delays:[]});
            addReading(q,point.at,point.delay);
            if(withTrend)remember(q,point.at,point.delay);
            if(point.delay>0)q.delays.push(point.delay);
          }
        }
        if (!item?.stats) continue;
        const q = item.stats, delays = q.delays.sort((a,b) => a-b);
        result.set(item.raw,trend({...asStats(q,to),ok:q.ok,...quantiles(delays),firstAt:q.firstAt,lastAt:q.at},q));
      }
      for (const [raw,value] of result) if (!value) result.set(raw,{...empty});
      return result;
    }

    // Same names and ordering as summary(hours).nodes, without materializing
    // the charts, probes or each node's moments. Keys are sanitized at intake.
    nodeNames(hours = 24) {
      const to = this._now(), edge = Math.max(this._cutoff(to), to - hoursIn(hours) * HOUR);
      this._tick(to);
      const unique = new Map();
      const node = name => {
        if (!unique.has(name)) unique.set(name,{name,samples:0,durationMs:0});
        return unique.get(name);
      };
      let at;
      const count = (values,name) => {
        // The timestamps within a node's bucket are strictly increasing.
        // Only the first and last partial hours need individual bounds checks.
        let i = 0, end = values.length;
        if (at < edge) while (i < end && at + values[i] < edge) i += 2;
        if (at + HOUR > to) while (end > i && at + values[end-2] > to) end -= 2;
        if (end > i) node(name).samples += (end - i) / 2;
      };
      for (const b of this._rows.values()) {
        at = b.at;
        if (at > to || at + HOUR <= edge) continue;
        for (let i = 0; i < b.active.length; i++) {
          const a = b.active[i];
          const ms = Math.min(to,at+a[1]) - Math.max(edge,at+a[0]);
          if (ms > 0) node(a[2]).durationMs += ms;
        }
        b.tests.forEach(count);
      }
      return Array.from(unique.values()).sort(nodeOrder).map(n => n.name);
    }

    // Only traverse measured traffic segments. Keep the integration, rounding,
    // retention, local-midnight and clock semantics of summary(24).today.
    todayVolume() {
      const to = this._now();
      this._tick(to);
      const edge = Math.max(this._cutoff(to), new Date(to).setHours(0,0,0,0));
      const today = volume();
      this._rows.forEach((b,at) => {
        if (at > to || at + HOUR <= edge) return;
        for (let i = 0; i < b.traffic.length; i++) {
          const a = b.traffic[i], span = a[1] - a[0];
          const ms = Math.min(to,at+a[1]) - Math.max(edge,at+a[0]);
          if (ms > 0) addVolume(today,a[2]*ms/span,a[3]*ms/span,ms);
        }
      });
      finishVolume(today);
      return today;
    }

    nodeProfile(raw, hours = 24) {
      const name = publicName(raw), to = this._now(), from = to - hoursIn(hours) * HOUR;
      const points = [], delays = [];
      const q = this._nodeQuality(name,from,to,points);
      // Loading from disk visits newest buckets first; live buckets can follow
      // in either order. Preserve exact timestamps and explicit timeouts.
      points.sort((a,b) => a.at - b.at);
      for (const p of points) if (p.delay > 0) delays.push(p.delay);
      delays.sort((a,b) => a - b);
      const n = delays.length;
      return {
        name, from, to, ...asStats(q,to), ok:q.ok, timeout:q.samples - q.ok,
        ...quantiles(delays),
        min:n ? delays[0] : null, max:n ? delays[n-1] : null, points
      };
    }

    summary(hours = 24) {
      hours = hoursIn(hours);
      const to = this._now(), from = to - hours * HOUR;
      this._tick(to);
      const cutoff = this._cutoff(to), edge = Math.max(cutoff,from);
      const todayStart = new Date(to).setHours(0,0,0,0);
      const hourly = [], byDay = new Map(), byNode = new Map();
      const hoursOfDay = Array.from({length:24}, (_,hour) => ({hour,...checks()}));
      const switches = [], traffic = volume(), today = volume(), probes = checks();
      const outages = {count:0, durationMs:null, latestAt:null};
      const first = hourAt(Math.floor(from));
      for (let t = offsetChange(first,Math.floor(from)) ?? first; t <= to;) {
        const date = dayAt(t);
        hourly.push({at:t,...checks(),...volume()});
        if (!byDay.has(date)) byDay.set(date,{date,...volume()});
        const next = hourAt(t) + HOUR;
        t = offsetChange(t,next-1) ?? next;
      }
      const node = name => {
        if (!byNode.has(name)) byNode.set(name,quality());
        return byNode.get(name);
      };
      let sizeBytes = 0;
      for (const b of this._rows.values()) {
        if (this.persistent) sizeBytes += 2 * (b.dirty ? encode(b).length : b.chars);
        const at = b.at;
        if (at > to || at + HOUR <= Math.min(edge,todayStart)) continue;
        for (const [a,z,down,up] of b.traffic) {
          // A partial window uses the measured fraction of one continuous
          // segment only. Never spread a segment across an unobserved gap.
          const end = Math.min(to, at + z), span = z - a;
          const todayMs = end - Math.max(at+a,todayStart,cutoff);
          if (todayMs > 0) addVolume(today,down*todayMs/span,up*todayMs/span,todayMs);
          const start = Math.max(at + a,edge), ms = end - start;
          if (ms <= 0) continue;
          const d = down * ms / span, u = up * ms / span;
          const hour = hourly[hourIndex(hourly,start)], day = byDay.get(dayAt(start));
          addVolume(traffic,d,u,ms);
          if (hour) addVolume(hour,d,u,ms);
          if (day) addVolume(day,d,u,ms);
        }
        if (at + HOUR <= edge) continue;
        for (const [a,z,name] of b.active) {
          const ms = Math.min(to,at+z) - Math.max(edge,at+a);
          if (ms > 0) {
            const q = node(name);
            q.durationMs = (q.durationMs || 0) + ms;
          }
        }
        for (const [name, values] of b.tests) {
          for (let i = 0; i < values.length; i += 2) {
            const time = at + values[i];
            if (time >= edge && time <= to) addReading(node(name),time,values[i+1]);
          }
        }
        // On a timezone change, one persisted bucket can straddle multiple
        // local hours. Reuse its current counters until the next real boundary.
        let hour, heat, until;
        for (let i = 0; i < b.probes.length; i++) {
          const probe = b.probes[i], time = at + probe[0], v = probe[1];
          if (time < edge || time > to) continue;
          if (!hour || time >= until || time < hour.at) {
            const index = hourIndex(hourly,time);
            hour = hourly[index];
            heat = hoursOfDay[new Date(time).getHours()];
            until = hourly[index+1]?.at ?? Infinity;
          }
          probes.samples++; hour.samples++; heat.samples++;
          if (v < 0) { probes.ok++; hour.ok++; heat.ok++; continue; }
          if (!v || time - v < edge) {
            outages.count++;
            outages.latestAt = Math.max(outages.latestAt || 0, time);
          }
          if (v > 0 && time > edge) {
            outages.durationMs = (outages.durationMs || 0) + Math.min(v,time-edge);
          }
        }
        for (const [offset,name,reason] of b.switches) {
          const time = at + offset;
          if (time >= edge && time <= to) switches.push({at:time,name,reason});
        }
      }
      const daily = Array.from(byDay.values());
      for (const row of [today,traffic,...daily,...hourly]) finishVolume(row);
      for (const row of [probes,...hourly,...hoursOfDay]) row.success = percent(row.ok,row.samples);
      const nodes = Array.from(byNode, ([name,q]) => ({name,...asStats(q,to),durationMs:q.durationMs}));
      nodes.sort(nodeOrder);
      switches.sort((a,b) => b.at - a.at);
      return {from,to,hours,retention:this._days,persistent:this.persistent,sizeBytes,
        traffic,today,daily,hourly,hoursOfDay,nodes,probes,outages,switches};
    }
  }
  // Successful RTTs only. Even medians average the two middle values.
  // P95 uses the nearest rank, i.e. the ceil(95*n/100)-th ordered value.
  function quantiles(delays) {
    const n = delays.length;
    return {
      median:n ? (delays[Math.floor((n-1)/2)] + delays[Math.floor(n/2)]) / 2 : null,
      p95:n ? delays[Math.ceil(95*n/100)-1] : null
    };
  }
  if (typeof module !== 'undefined' && module.exports) {
    module.exports = OrbitHistory;
    module.exports.OrbitHistory = OrbitHistory;
  } else root.OrbitHistory = OrbitHistory;
})(globalThis);
