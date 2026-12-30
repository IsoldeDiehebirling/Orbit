'use strict';
// Pure search helpers. Coordinate order matches the two input fields: latitude, longitude.
const OrbitPlaces=(()=>{
  const normal=s=>String(s||'').toLowerCase().normalize('NFKD').replace(/[\u0300-\u036f\s'’·._-]/g,'');
  const clean=s=>Array.from(String(s||'').replace(/[\p{Cc}\p{Cf}]/gu,'').trim()).slice(0,22).join('');
  const same=(a,b)=>!!a&&!!b&&Math.abs(a.lat-b.lat)<.000005&&Math.abs(a.lon-b.lon)<.000005;
  function parse(text){
    const input=String(text).normalize('NFKC').trim().replace(/−/g,'-');
    const match=input.match(/^([+-]?(?:\d+(?:\.\d*)?|\.\d+))°?(?:\s*[,、;]\s*|\s+)([+-]?(?:\d+(?:\.\d*)?|\.\d+))°?$/);
    if(!match)return null;
    const lat=Number(match[1]),lon=Number(match[2]);
    return Math.abs(lat)<=90&&Math.abs(lon)<=180?{lat:+lat.toFixed(5),lon:+lon.toFixed(5),name:'自选起点'}:null;
  }
  function index(cities){
    return cities.map(c=>({record:c,primary:[normal(c[0]),normal(c[3])],aliases:(c[4]||'').split(/\s+/).filter(Boolean).map(normal)}));
  }
  function find(idx,text,limit=14){
    const q=normal(text).replace(/([\u3400-\u9fff])市$/,'$1');
    if(!q)return [];
    const matches=[];
    for(const {record,primary,aliases} of idx){
      const rank=primary.includes(q)?0:aliases.includes(q)?1:primary.some(n=>n.startsWith(q))?2:
        aliases.some(a=>a.startsWith(q))?3:primary.some(n=>n.includes(q))?4:aliases.some(a=>a.includes(q))?5:-1;
      if(rank>=0)matches.push({record,rank});
    }
    return matches.sort((a,b)=>a.rank-b.rank).slice(0,limit).map(m=>m.record);
  }
  return {normal,clean,same,parse,index,find};
})();
if(typeof module!=='undefined')module.exports=OrbitPlaces;
