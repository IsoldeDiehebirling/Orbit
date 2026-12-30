'use strict';
(() => {
// @embed

// Coordinates in places are [name, longitude, latitude]. OrbitRegions uses the opposite order.
// A three-letter code selects artwork, never evidence of an actual network endpoint.
const byRegion = {
  CN: 'tao pek sha szx ctu can hgh wuh xiy csx nkg dlc',
  US: 'lax sfo sea nyc', HK: 'hkg', JP: 'hnd osa', SG: 'sin', KR: 'icn', TW: 'tpe',
  GB: 'lon', DE: 'fra', FR: 'par', AU: 'syd', CA: 'yyz yvr', NL: 'ams', TH: 'bkk',
  MY: 'kul', IN: 'del', AE: 'dxb', ES: 'mad', SE: 'sto', CH: 'zrh', TR: 'ist',
  BR: 'sao', ZA: 'jnb'
};
const aliases = {
  tao:'qingdao|tsingtao|青島', pek:'beijing|peking|pkx', sha:'shanghai|pvg',
  szx:'shenzhen', ctu:'chengdu|tfu', can:'guangzhou|canton|廣州',
  hgh:'hangzhou', wuh:'wuhan|武漢', xiy:'xian|xi an', csx:'changsha|長沙',
  nkg:'nanjing|nanking', dlc:'dalian|大連',
  lax:'los angeles|洛杉磯', hkg:'hong kong|hongkong', hnd:'tokyo|tyo|nrt|東京',
  sin:'singapore|狮城|獅城', sfo:'san francisco|舊金山|三藩市', sea:'seattle|西雅圖',
  nyc:'new york|newyork|jfk|紐約', osa:'osaka|kix', icn:'seoul|sel|首爾',
  tpe:'taipei|臺北', lon:'london|lhr|倫敦', fra:'frankfurt|法蘭克福',
  par:'paris|cdg', syd:'sydney|雪梨', yyz:'toronto|多倫多', yvr:'vancouver|溫哥華',
  ams:'amsterdam', bkk:'bangkok', kul:'kuala lumpur', del:'new delhi|delhi',
  dxb:'dubai|杜拜', mad:'madrid|馬德里', sto:'stockholm|斯德哥爾摩',
  zrh:'zurich|蘇黎世', ist:'istanbul|伊斯坦布爾', sao:'sao paulo|gru|聖保羅',
  jnb:'johannesburg|約翰內斯堡'
};
const own = (obj, key) => Object.prototype.hasOwnProperty.call(obj, key);
const cities = [];
const representatives = new Map();
for (const [region, codes] of Object.entries(byRegion)) {
  for (const code of codes.split(' ')) {
    const [name,lon,lat] = places[code];
    const zone = tz[code] || 'Asia/Shanghai';
    // Match full Latin words and location codes, including numbered suffixes like TYO02.
    const terms = [name,...aliases[code].split('|')].map(word =>
      /^[a-z]/.test(word) ? '(?:^|[^a-z])' + word.replaceAll(' ', '[\\s._’\\x27-]+') + '(?![a-z])' : word);
    const names = new RegExp(terms.join('|'));
    const airport = new RegExp('(?:^|[^a-z])' + code + '(?![a-z])');
    const city = {name,lon,lat,zone,region,code,names,airport};
    cities.push(city);
    if (!representatives.has(region) || code === 'pek') representatives.set(region, city);
  }
}
const clean = s => typeof s === 'string' ? Array.from(s.replace(/[\p{Cc}\p{Cf}]/gu, '').trim()).slice(0,128).join('') : '';
const fold = s => clean(s).normalize('NFKD').replace(/\p{M}/gu,'').toLowerCase();
const valid = p => p && Number.isFinite(p.lat) && Number.isFinite(p.lon) && Math.abs(p.lat) <= 90 && Math.abs(p.lon) <= 180;
function regionId(value) {
  let code = clean(value).toUpperCase();
  if (code === 'UK') code = 'GB';
  return own(regions,code) ? code : '';
}
const countries = new Map(Object.entries(regions).map(([code,[name]]) => [name,code]));
function fromLabel(label) {
  const name = clean(label).normalize('NFKC').replace(/^[\s🇦-🇿|()[\]【】·_-]+/u,'').split(/[\s|()[\]【】·_\d-]/u,1)[0];
  return countries.get(name) || '';
}
function matchCity(label, region = '') {
  const text = fold(label);
  if (!text) return null;
  let named = null;
  for (const city of cities) {
    if (region && region !== city.region) continue;
    // No code inference for the likes of "can" or "sea" without a matching region.
    if (!city.names.test(text) && !(region && city.airport.test(text))) continue;
    if (named) return null;
    named = city;
  }
  return named;
}
function makePoint(name,lon,lat,region,city,approx,hint) {
  return {name,lon,lat,region,code:city?.code || 'globe',zone:city?.zone || '',approx,hint};
}
function regional(region) {
  if (!region || !own(regions,region)) return null;
  const [name,lat,lon] = regions[region];
  const point = makePoint(name,lon,lat,region,representatives.get(region),true,'地区示意');
  // A single local clock would imply a specific city in these multi-zone regions.
  if (['US','CA','AU','BR'].includes(region)) point.zone = '';
  return point;
}
function near(city,point) {
  const dx = (city.lon - point.lon)*Math.cos(city.lat*Math.PI/180);
  const dy = city.lat - point.lat;
  // About 20 km. This accommodates both local city catalogues without confusing
  // neighbouring cities such as Hong Kong and Shenzhen when a point is renamed.
  return Math.hypot(dx,dy) < .18;
}
function measured(raw, start) {
  const name = clean(raw.name) || (start ? '自选起点' : '出口位置');
  const labeled = matchCity(name);
  const city = labeled && near(labeled, raw) ? labeled : null;
  // Only trust this point's own name and coordinates. The selected row can describe another exit.
  const region = city?.region || countries.get(name) || regionId(name);
  const hint = start ? (raw.example ? '示例起点' : '自选起点') :
    (raw.source === '出口城市估计' || (city && !raw.source) ? '出口城市估计' : '出口位置估计');
  return makePoint(name,raw.lon,raw.lat,region,city,start && !!raw.example,hint);
}
function origin(raw) {
  return valid(raw) ? measured(raw, true) : null;
}
function destination(row,actual = null) {
  if (valid(actual) && !actual.estimated) return measured(actual,false);
  const region = regionId(row?.code) || fromLabel(row?.name) || (actual?.estimated ? fromLabel(actual.name) : '');
  const city = matchCity(row?.name,region);
  if (!city || city.region === 'HK' || city.region === 'SG') return regional(region || city?.region);
  return makePoint(city.name,city.lon,city.lat,city.region,city,true,'节点名称示意');
}
const clocks = new Map();
function clock(point) {
  const zone = point?.zone;
  if (!zone) return '';
  try {
    if (!clocks.has(zone)) clocks.set(zone, new Intl.DateTimeFormat('en-GB',{
      hourCycle:'h23',hour:'2-digit',minute:'2-digit',timeZone:zone
    }));
    return clocks.get(zone).format(new Date());
  } catch { return ''; }
}

// Locally drawn orbit and globe for unrecognized destinations. The coastline is deliberately
// illustrative and the badge has no map pin, city silhouette, flag or implied location.
function globeArt(dark) {
  const sky = dark ? ['0c1548','25267d','6463c9'] : ['1269da','31bcfc','84fbf5'];
  const ocean = dark ? ['64d4fa','2758ce','141a6e'] : ['c1ffff','3ebff7','1653c4'];
  const ground = dark ? '#8aeada' : '#dcfff5';
  return '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 96 96"><defs>' +
    '<linearGradient id="p" x1=".2" x2=".72" y2="1"><stop stop-color="#'+sky[0]+'"/><stop offset=".58" stop-color="#'+sky[1]+'"/><stop offset="1" stop-color="#'+sky[2]+'"/></linearGradient>' +
    '<radialGradient id="q" cx=".29" cy=".16" r=".87"><stop stop-color="#'+ocean[0]+'"/><stop offset=".63" stop-color="#'+ocean[1]+'"/><stop offset="1" stop-color="#'+ocean[2]+'"/></radialGradient>' +
    '<linearGradient id="s" x1="0" y1=".12" x2="1" y2=".84"><stop stop-color="#fff"/><stop offset=".51" stop-color="#d9ffff"/><stop offset="1" stop-color="#fff1ca"/></linearGradient>' +
    '<clipPath id="m"><circle cx="48" cy="48" r="29"/></clipPath></defs>' +
    '<circle cx="48" cy="48" r="48" fill="url(#p)"/><circle cx="48" cy="48" r="31" opacity=".22" fill="#d8ffff"/>' +
    '<ellipse cx="48" cy="48" rx="43" ry="13" transform="rotate(-28 48 48)" stroke="url(#s)" stroke-width="2.7" fill="none" opacity=".72"/>' +
    '<circle cx="48" cy="48" r="29" fill="url(#q)"/><g clip-path="url(#m)">' +
    '<g fill="none" stroke="#d9fcff" stroke-width=".63" opacity=".46" transform="rotate(-15 48 48)"><ellipse cx="48" cy="48" rx="13.5" ry="29"/><path d="M19 48h58M19 32Q48 38 77 32M19 64Q48 58 77 64M48 19V77"/></g>' +
    '<path fill="'+ground+'" opacity=".94" d="M13 18H49L45 23L36 26L35 32L38 34L42 30L43 26L52 23L63 22L68 28L75 30L69 38L65 37L68 43L60 48L57 54L53 50L48 44L45 45L49 52L45 55L40 52L37 43L30 42L29 39L34 37L39 40L42 37L36 35L31 37L28 35L24 38L19 37L21 32L24 30L21 27L17 28ZM17 47L22 43L33 45L37 55L43 58L38 62L36 68L31 73L26 66L25 59L19 58ZM62 56L69 59L66 61L62 60ZM68 66L74 62L77 74L65 77L63 70ZM58 53L61 55L61 58L57 56Z"/>' +
    '<path d="M19 40A29 29 0 0 0 73 63Q39 78 19 40" fill="#1a3aa5" opacity=".2"/></g>' +
    '<circle cx="48" cy="48" r="29" fill="none" stroke="#fff" stroke-opacity=".45"/>' +
    '<path transform="rotate(-28 48 48)" d="M5 48A43 13 0 0 0 91 48" fill="none" stroke="url(#s)" stroke-width="3.3" stroke-linecap="round"/>' +
    '<circle cx="67" cy="52" r="6.5" fill="#fff6c3" opacity=".34"/><circle cx="67" cy="52" r="3.4" fill="#fffce2"/>' +
    '<path fill="#fff" d="M23 13Q23 20 29 20Q23 20 23 27Q23 20 17 20Q23 20 23 13M78 60Q78 65 83 65Q78 65 78 70Q78 65 73 65Q78 65 78 60"/>' +
    '<circle cx="61" cy="11" r="1.3" fill="#fff"/><circle cx="47" cy="84" r="1.3" fill="#fff"/><circle cx="48" cy="48" r="47" fill="none" stroke="#fff" stroke-opacity=".32" stroke-width="2"/></svg>';
}
// The original set has round departure portraits only. Frame them in a wide orbital sky
// for surfaces requesting a banner, keeping the artwork's original proportions and palette.
function skyBanner(portrait,dark) {
  const colors = [...portrait.matchAll(/stop-color="(#[\da-f]{6})"/ig)].map(m => m[1]);
  const bg = dark ? '#111649' : '#3884e3';
  const stars = [[26,69,1.4],[73,32,.9],[143,119,1],[361,22,1.2],[310,88,.9],[342,67,1.6],[255,16,1],[104,77,1.8]];
  return '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 400 150"><defs>' +
    '<linearGradient id="sky" x1=".3" x2=".62" y2="1"><stop stop-color="'+(colors[0] || bg)+'"/><stop offset="1" stop-color="'+(colors[1] || bg)+'"/></linearGradient>' +
    '<radialGradient id="mist"><stop stop-color="#fff" stop-opacity=".56"/><stop offset="1" stop-color="#fff" stop-opacity="0"/></radialGradient></defs>' +
    '<rect width="400" height="150" fill="url(#sky)"/><ellipse cx="200" cy="75" rx="220" ry="152" fill="url(#mist)"/>' +
    '<g fill="none" stroke="#fff" stroke-width="1"><ellipse cx="200" cy="75" rx="255" ry="47" opacity=".52" transform="rotate(-13 200 75)"/>' +
    '<ellipse cx="200" cy="75" rx="201" ry="53" opacity=".23" transform="rotate(-13 200 75)"/><circle cx="200" cy="75" r="65" opacity=".42"/></g>' +
    '<g fill="#fff" opacity=".8">' + stars.map(([x,y,r]) => '<circle cx="'+x+'" cy="'+y+'" r="'+r+'"/>').join('') +
    '<path d="M54 81Q54 90 63 90Q54 90 54 99Q54 90 45 90Q54 90 54 81M323 33Q323 39 329 39Q323 39 323 45Q323 39 317 39Q323 39 323 33"/></g>' +
    portrait.replace('<svg ', '<svg x="140" y="15" width="120" height="120" ') + '</svg>';
}
const images = new Map();
function imageURL(point,dark,wide) {
  const code = own(places, point?.code) ? point.code : 'globe';
  const key = code + (dark ? 'D' : 'L') + (wide ? 'W' : 'S');
  if (!images.has(key)) {
    let svg;
    if (wide && own(scenes,code)) {
      svg = (code === 'hkg') === dark ? scenes[code] : opposites[code];
    } else if (!wide && own(emblems,code)) {
      svg = pairedPortrait(code,emblems[code],dark);
    } else if (own(tz,code)) {
      svg = placeArt(code,dark,!wide);
    } else {
      const portrait = code === 'globe' ? globeArt(dark) :
        (code === 'tao' ? pairedPortrait(code,emblems[code],dark) : homeArt(code,dark));
      svg = wide ? skyBanner(portrait,dark) : portrait;
    }
    images.set(key,'data:image/svg+xml;base64,' + btoa(svg));
  }
  return images.get(key);
}
function logo(dark = false) {
  const key = dark ? 'markD' : 'markL';
  if (!images.has(key)) images.set(key,'data:image/svg+xml;base64,' + btoa(marks[dark ? 1 : 0]));
  return images.get(key);
}
function badge(point,size = 40,dark = false) {
  const el = document.createElement('img');
  const side = Number.isFinite(size) && size > 0 ? size : 40;
  el.alt = '';
  el.draggable = false;
  el.style.width = el.style.height = side + 'px';
  el.style.borderRadius = '50%';
  el.style.objectFit = 'cover';
  el.src = imageURL(point,!!dark,false);
  return el;
}
function poster(point,dark = false) { return imageURL(point,!!dark,true); }
window.PrismArt = Object.freeze({logo,badge,poster,clock,origin,destination});
})();
