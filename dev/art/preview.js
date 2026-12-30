'use strict';
const art = window.PrismArt;
const markup = document.querySelector('main');
const banner = document.querySelector('header');
const portraits = [
  ['lax','洛杉矶'],['hkg','香港'],['hnd','东京'],['sin','新加坡'],
  ['sfo','旧金山'],['sea','西雅图'],['nyc','纽约'],['osa','大阪'],
  ['icn','首尔'],['tpe','台北'],['lon','伦敦'],['fra','法兰克福'],
  ['par','巴黎'],['syd','悉尼'],['yyz','多伦多'],['yvr','温哥华'],
  ['ams','阿姆斯特丹'],['bkk','曼谷'],['kul','吉隆坡'],['del','新德里'],
  ['dxb','迪拜'],['mad','马德里'],['sto','斯德哥尔摩'],['zrh','苏黎世'],
  ['ist','伊斯坦布尔'],['sao','圣保罗'],['jnb','约翰内斯堡'],[null,'星轨'],
  ['tao','青岛'],['pek','北京'],['sha','上海'],['szx','深圳'],
  ['ctu','成都'],['can','广州'],['hgh','杭州'],['wuh','武汉'],
  ['xiy','西安'],['csx','长沙'],['nkg','南京'],['dlc','大连']
];
for (const dark of [false,true]) {
  for (const size of [16,20,24,32,40,48,64,96]) {
    const img = new Image(size,size);
    img.src = art.logo(dark);
    banner.append(img);
  }
}
for (const [code,name] of portraits) {
  const section = document.createElement('section');
  const point = code && {code};
  for (const dark of [false,true]) {
    const figure = document.createElement('figure');
    const poster = new Image();
    poster.src = art.poster(point,dark);
    const row = document.createElement('figcaption');
    row.append(art.badge(point,36,dark),name);
    figure.append(poster,row);
    section.append(figure);
  }
  markup.append(section);
}
