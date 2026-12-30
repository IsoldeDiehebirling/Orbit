'use strict';
// npm-free offline checks: node Orbit/tests/cities.test.cjs
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const {createHash} = require('node:crypto');
const Places = require('../web/places.js');
const Geo = require('../web/geo.js');
const source=fs.readFileSync(path.join(__dirname,'../web/cities.js'),'utf8');

// Validate that this data file has only row literals, comments and the two export lines
// before executing it as CommonJS or a classic script.
const lines=source.trim().split(/\r?\n/).map(s=>s.trim()).filter(s=>s&&!s.startsWith('//'));
assert.equal(lines.shift(),'const OrbitCities = [');
assert.equal(lines.pop(),"if (typeof module !== 'undefined' && module.exports) module.exports = OrbitCities;");
assert.equal(lines.pop(),'];');
const listed=lines.map((s,i)=>JSON.parse(i===lines.length-1?s:s.replace(/,$/,'')));
const rows=require('../web/cities.js');
assert.deepEqual(rows,listed);
assert.equal(vm.runInNewContext(source+'\nJSON.stringify(OrbitCities);',{}, {timeout:1000}),JSON.stringify(rows));
assert.equal(rows.length,1000);
assert.deepEqual(rows.slice(0,6).map(c=>c[0]),['上海','北京','广州','深圳','成都','青岛']);
assert.equal(createHash('sha256').update(JSON.stringify(rows.slice(0,180).map(r=>r.slice(0,4)))).digest('hex'),
  '2eb67a1b12be97f186a5f296d60844cd3f98c007743a71b142580c169fd02581', 'Original 180 map points changed');

const byName=new Map(), english=new Set(), points=new Set();
for(const row of rows){
  const [name,lat,lon,en,aliases]=row;
  assert.ok(row.length===4||row.length===5);
  assert.match(name,/^[\p{Script=Han}]{1,18}$/u);
  assert.match(en,/^[A-Za-z][A-Za-z. -]{0,39}$/);
  assert.ok(Geo.valid({lat,lon}),name);
  assert.equal(Number(lat.toFixed(4)),lat);
  assert.equal(Number(lon.toFixed(4)),lon);
  if(row.length===5){
    assert.match(aliases,/^[a-z]{2,40}(?: [a-z]{2,40})*$/,name);
    const words=aliases.split(' ');
    assert.equal(new Set(words).size,words.length,name);
  }
  assert.ok(!byName.has(name),name);
  assert.ok(!english.has(Places.normal(en)),en);
  assert.ok(!points.has(lat+','+lon),name);
  byName.set(name,row);
  english.add(Places.normal(en));
  points.add(lat+','+lon);
}

const pref=`
河北 石家庄 唐山 秦皇岛 邯郸 邢台 保定 张家口 承德 沧州 廊坊 衡水
山西 太原 大同 阳泉 长治 晋城 朔州 晋中 运城 忻州 临汾 吕梁
内蒙古 呼和浩特 包头 乌海 赤峰 通辽 鄂尔多斯 呼伦贝尔 巴彦淖尔 乌兰察布
辽宁 沈阳 大连 鞍山 抚顺 本溪 丹东 锦州 营口 阜新 辽阳 盘锦 铁岭 朝阳 葫芦岛
吉林 长春 吉林 四平 辽源 通化 白山 松原 白城
黑龙江 哈尔滨 齐齐哈尔 鸡西 鹤岗 双鸭山 大庆 伊春 佳木斯 七台河 牡丹江 黑河 绥化
江苏 南京 无锡 徐州 常州 苏州 南通 连云港 淮安 盐城 扬州 镇江 泰州 宿迁
浙江 杭州 宁波 温州 嘉兴 湖州 绍兴 金华 衢州 舟山 台州 丽水
安徽 合肥 芜湖 蚌埠 淮南 马鞍山 淮北 铜陵 安庆 黄山 滁州 阜阳 宿州 六安 亳州 池州 宣城
福建 福州 厦门 莆田 三明 泉州 漳州 南平 龙岩 宁德
江西 南昌 景德镇 萍乡 九江 新余 鹰潭 赣州 吉安 宜春 抚州 上饶
山东 济南 青岛 淄博 枣庄 东营 烟台 潍坊 济宁 泰安 威海 日照 临沂 德州 聊城 滨州 菏泽
河南 郑州 开封 洛阳 平顶山 安阳 鹤壁 新乡 焦作 濮阳 许昌 漯河 三门峡 南阳 商丘 信阳 周口 驻马店
湖北 武汉 黄石 十堰 宜昌 襄阳 鄂州 荆门 孝感 荆州 黄冈 咸宁 随州
湖南 长沙 株洲 湘潭 衡阳 邵阳 岳阳 常德 张家界 益阳 郴州 永州 怀化 娄底
广东 广州 韶关 深圳 珠海 汕头 佛山 江门 湛江 茂名 肇庆 惠州 梅州 汕尾 河源 阳江 清远 东莞 中山 潮州 揭阳 云浮
广西 南宁 柳州 桂林 梧州 北海 防城港 钦州 贵港 玉林 百色 贺州 河池 来宾 崇左
海南 海口 三亚 三沙 儋州
四川 成都 自贡 攀枝花 泸州 德阳 绵阳 广元 遂宁 内江 乐山 南充 眉山 宜宾 广安 达州 雅安 巴中 资阳
贵州 贵阳 六盘水 遵义 安顺 毕节 铜仁
云南 昆明 曲靖 玉溪 保山 昭通 丽江 普洱 临沧
西藏 拉萨 日喀则 昌都 林芝 山南 那曲
陕西 西安 铜川 宝鸡 咸阳 渭南 延安 汉中 榆林 安康 商洛
甘肃 兰州 嘉峪关 金昌 白银 天水 武威 张掖 平凉 酒泉 庆阳 定西 陇南
青海 西宁 海东
宁夏 银川 石嘴山 吴忠 固原 中卫
新疆 乌鲁木齐 克拉玛依 吐鲁番 哈密
`.trim().split('\n').flatMap(r=>r.split(' ').slice(1));
const seats='乌兰浩特 锡林浩特 巴彦浩特 延吉 加格达奇 恩施 吉首 西昌 马尔康 康定 兴义 凯里 都匀 楚雄 蒙自 文山 景洪 大理 芒市 泸水 香格里拉 阿里狮泉河 临夏 合作 海晏 同仁 共和 玛沁 玉树 德令哈 昌吉 博乐 库尔勒 阿克苏 阿图什 喀什 和田 伊宁 塔城 阿勒泰'.split(' ');
const districts=pref.concat(seats,['北京','天津','上海','重庆']);
assert.equal(pref.length,293);
assert.equal(seats.length,40);
assert.equal(new Set(districts).size,337);
for(const n of districts){
  const row=byName.get(n);
  assert.ok(row,n);
  assert.ok(row[1]>15&&row[1]<54&&row[2]>73&&row[2]<135,n);
}

const idx=Places.index(rows);
const matches=q=>Places.find(idx,q).map(c=>c[0]);
for(const r of rows){
  for(const term of [r[0],r[3]]) assert.ok(matches(term).includes(r[0]),term);
}
for(const [q,expected] of Object.entries({
  'ls':'拉萨','lasa':'拉萨','lxa':'拉萨','RkZ':'日喀则','rikaze':'日喀则',
  'changdu':'昌都','linzhi':'林芝','Nyingchi':'林芝','zetang':'山南',
  'naqu':'那曲','ali':'阿里狮泉河','shiquanhe':'阿里狮泉河','aliShiquanHE':'阿里狮泉河',
  '北京':'北京','上海市':'上海','qd':'青岛','xnn':'西宁','Xian':'西安','xi’an':'西安',
  'CKG':'重庆','wulumuqi':'乌鲁木齐','lvliang':'吕梁','hunchun':'珲春','Luohe':'漯河',
  '香格里拉':'香格里拉','Tokyo':'东京','hong kong':'香港','LAX':'洛杉矶','SFO':'旧金山',
  'new york city':'纽约','Frankfurt':'法兰克福','suva':'苏瓦','Apia':'阿皮亚'
})){
  assert.equal(matches(q)[0],expected,q);
}
for(const [q,pair] of Object.entries({taizhou:['台州','泰州'],suzhou:['苏州','宿州'],fuzhou:['福州','抚州'],yulin:['玉林','榆林'],yichun:['伊春','宜春'],tongren:['铜仁','同仁']})){
  const found=matches(q);for(const n of pair)assert.ok(found.includes(n),q);
}
function point(n){const [,lat,lon]=byName.get(n);return {lat,lon}}
for(const [name,lat,lon,km] of [
  ['拉萨',29.65,91.13,5],['日喀则',29.26,88.88,5],['昌都',31.14,97.18,5],['林芝',29.65,94.36,5],
  ['山南',29.24,91.78,5],['那曲',31.48,92.06,5],['阿里狮泉河',32.50,80.09,5],
  ['西宁',36.62,101.77,5],['青岛',36.08,120.37,8],['苏州',31.3,120.62,5],['宿州',33.64,116.98,5],
  ['大理',25.68,100.30,5],['波特兰',45.52,-122.68,5],['洛杉矶',34.05,-118.24,12],
  ['圣何塞',37.33,-121.89,8],['哥斯达黎加圣何塞',9.94,-84.08,5],['阿什本',39.04,-77.49,5]
])assert.ok(Geo.distance(point(name),{lat,lon})<km,name);
for(const [from,to,min,max] of [
  ['苏瓦','阿皮亚',1100,1200],['上海','洛杉矶',10300,10600],['青岛','北京',530,590],
  ['香港','东京',2800,3000],['旧金山','纽约',4100,4200],['拉萨','林芝',270,340]
]){const d=Geo.distance(point(from),point(to));assert.ok(d>=min&&d<=max,from+' / '+to)}
console.log(rows.length+' city references OK: schema, browser+CJS, 180 originals, '+districts.length+
  ' municipal and regional centers, '+(rows.length*2)+' full names, aliases, ambiguous names, map distances');
