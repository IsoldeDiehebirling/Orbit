// Run after build.cjs. For an existing Playwright install, set PLAYWRIGHT_CORE to its module directory.
// Use --icon to re-render ../../assets/Orbit5.ico; otherwise the packaged icon is only checked.
'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const {pathToFileURL} = require('node:url');
const {chromium} = require(process.env.PLAYWRIGHT_CORE || path.resolve(__dirname,'../../build/qa/node_modules/playwright-core'));
const {places,tz} = require('./catalog.cjs');
const cityCatalog = require('../../web/cities.js');
const selected = Object.entries(places).map(([code,[name,lon,lat]]) => {
  const source = cityCatalog.find(c=>c[0]===name && Math.abs(c[1]-lat)<1 && Math.abs(c[2]-lon)<1);
  assert(source,'Missing catalog city '+code);
  return [code,{name,lat:source[1],lon:source[2]}];
});
const sizes = [16,20,24,32,40,48,64,96,128,256];
const ico = path.resolve(__dirname,'../../assets/Orbit5.ico');

function packIcon(frames) {
  const directory = Buffer.alloc(6 + sizes.length * 16);
  directory.writeUInt16LE(1,2);
  directory.writeUInt16LE(sizes.length,4);
  let offset = directory.length;
  const pngs = frames.map(({url,corner,center},i) => {
    const png = Buffer.from(url.split(',')[1], 'base64');
    const size = sizes[i];
    assert.equal(png.readUInt32BE(16),size);
    assert.equal(png.readUInt32BE(20),size);
    assert.equal(png[25],6,'Expected RGBA');
    assert.equal(corner,0,'Corner transparency');
    assert(center > 250, 'Center opacity');
    const at = 6 + 16*i;
    directory[at] = directory[at+1] = size === 256 ? 0 : size;
    directory.writeUInt16LE(1,at+4);
    directory.writeUInt16LE(32,at+6);
    directory.writeUInt32LE(png.length,at+8);
    directory.writeUInt32LE(offset,at+12);
    offset += png.length;
    return png;
  });
  return Buffer.concat([directory,...pngs]);
}
function verifyIcon(file) {
  assert.equal(file.readUInt16LE(0),0);
  assert.equal(file.readUInt16LE(2),1);
  assert.equal(file.readUInt16LE(4),sizes.length);
  let offset = 6 + sizes.length*16;
  sizes.forEach((size,i) => {
    const at = 6 + 16*i;
    assert.equal(file[at] || 256,size);
    assert.equal(file[at+1] || 256,size);
    assert.equal(file.readUInt16LE(at+6),32);
    assert.equal(file.readUInt32LE(at+12),offset);
    assert.equal(file.toString('hex',offset,offset+8),'89504e470d0a1a0a');
    assert.equal(file.readUInt32BE(offset+16),size);
    assert.equal(file.readUInt32BE(offset+20),size);
    assert.equal(file[offset+25],6);
    offset += file.readUInt32LE(at+8);
  });
  assert.equal(offset,file.length);
}
async function main() {
  const browser = await chromium.launch({
    executablePath:process.env.BROWSER_PATH || 'C:/Program Files/Google/Chrome/Application/chrome.exe',
    headless:true,
    args:['--no-first-run','--no-default-browser-check','--disable-background-networking',
      '--disable-component-update','--disable-default-apps','--hide-scrollbars','--force-color-profile=srgb']
  });
  try {
    const page = await browser.newPage({locale:'zh-CN',viewport:{width:1440,height:920}});
    const errors = [];
    page.on('pageerror',e=>errors.push(e.message));
    page.on('console',m=>{ if (m.type() === 'error') errors.push(m.text().slice(0,300)); });
    await page.route(/^https?:/i,r=>{errors.push('Network request');return r.abort()});
    await page.goto(pathToFileURL(path.resolve(__dirname,'preview.html')).href);
    const counts = await page.evaluate(async() => {
      const imgs = [...document.images];
      await Promise.all(imgs.map(el => el.decode()));
      const srcs = new Set(imgs.map(el => el.src));
      for (const url of srcs) {
        if (!url.startsWith('data:image/svg+xml;base64,')) throw Error('Invalid image source');
        const svg = atob(url.split(',')[1]);
        const doc = new DOMParser().parseFromString(svg,'image/svg+xml');
        if (doc.querySelector('parsererror,script,foreignObject') || /\son\w+=/i.test(svg)) throw Error('Invalid SVG');
        if ([...doc.querySelectorAll('[href]')].some(el => !el.getAttribute('href').startsWith('#'))) throw Error('External SVG reference');
      }
      return [imgs.length,srcs.size];
    });
    assert.deepEqual(counts,[176,162]);
    assert.deepEqual(errors,[]);
    await page.screenshot({fullPage:true,path:path.join(__dirname,'preview.png')});
    if (process.argv.includes('--icon')) {
      const frames = await page.evaluate(async sizes => {
        const mark = new Image();
        mark.src = PrismArt.logo(false);
        await mark.decode();
        const canvas = n => {
          const c = document.createElement('canvas');
          c.width = c.height = n;
          return c;
        };
        // Render the vector above the target size so the orbital rings survive 16 px.
        const raster = canvas(1024);
        raster.getContext('2d').drawImage(mark,0,0,1024,1024);
        return sizes.map(size => {
          const c=canvas(size);
          const ctx=c.getContext('2d',{willReadFrequently:true});
          ctx.imageSmoothingEnabled = true;
          ctx.imageSmoothingQuality = 'high';
          ctx.drawImage(raster,0,0,size,size);
          const alpha = n => ctx.getImageData(n,n,1,1).data[3];
          return {url:c.toDataURL('image/png'),corner:alpha(0),center:alpha(size/2)};
        });
      },sizes);
      const icon = packIcon(frames);
      verifyIcon(icon);
      fs.writeFileSync(ico,icon);
    }
    verifyIcon(fs.readFileSync(ico));
    const result = await page.evaluate(({places,tz,selected}) => {
      const {origin,destination,clock,badge,poster} = PrismArt;
      const check = (ok,id) => {if (!ok) throw Error(id)};
      const validClock = s => /^(?:[01]\d|2[0-3]):[0-5]\d$/.test(s);
      for (const [code,[name,lon,lat]] of Object.entries(places)) {
        const p = tz[code] ? destination({name}) : origin({name,lon,lat});
        check(p && p.code === code,'Location '+code);
        check(validClock(clock(p)),'Clock '+code);
        const img = badge(p,36,true);
        check(img !== badge(p,36,true) && img.style.width === '36px' && img.style.height === '36px','Badge '+code);
        check(img.src !== badge(p,36,false).src && poster(p,true)!==poster(p,false),'Palette '+code);
      }
      for (const [code,[name,lat,lon]] of Object.entries(OrbitRegions)) {
        const p = destination({name:name+' 02',code});
        check(p?.region===code && p?.approx && p.name===name && p.hint==='地区示意' && p.lat===lat && p.lon===lon,'Region '+code);
      }
      for (const [code,coords] of selected) {
        const p = origin(coords);
        check(p.code === code && p.lat === coords.lat && p.lon === coords.lon,'Catalog point '+code);
      }
      check(origin({name:'香港',lat:22.5543,lon:114.1202}).code==='globe','Neighboring cities');
      const us = destination({name:'美国 03',code:'US'});
      const jp = destination({name:'日本 02',code:'JP'});
      check(!clock(us) && validClock(clock(jp)),'Regional time');
      check(destination({name:'东京 123',code:'US'}).name==='美国','Region mismatch');
      check(destination({name:'HK 01',code:'SG'}).region==='SG','Region precedence');
      check(destination({name:'TYO02',code:'JP'}).code==='hnd','Tokyo alias');
      check(destination({name:'東京 02',code:'JP'}).name==='东京','Tokyo local name');
      check(destination({name:'Zürich',code:'CH'}).code==='zrh','Zurich');
      check(destination({name:'Tokyo / Osaka',code:'JP'}).name==='日本','Ambiguous node');
      check(destination({name:'US Search',code:'US'}).name==='美国','Word boundary');
      check(destination({name:'unknown',code:'ZZ',source:'Tokyo',protocol:'HK'})===null,'No location');
      check(origin({name:'上海',lat:95,lon:0})===null && origin(null)===null,'Invalid origin');
      const demo=origin({name:'上海',lat:31.2184,lon:121.4346,example:true});
      check(demo.approx && demo.hint==='示例起点' && demo.code==='sha' && demo.lat===31.2184,'Example origin');
      const raw={name:'大阪',lat:34.691,lon:135.523,estimated:false,source:'出口城市估计'};
      const p=destination({name:'洛杉矶',code:'US'},raw);
      check(!p.approx && p.region==='JP' && p.code==='osa' && p.lon===raw.lon && p.lat===raw.lat && p.hint===raw.source,'Actual exit');
      const custom=destination({name:'洛杉矶',code:'US'},{...raw,name:'未标识地点'});
      check(custom.code==='globe' && !custom.region && !clock(custom),'No inherited region');
      check(!clock({zone:'Somewhere/Nowhere'}) && !clock(null),'Unknown clock');
      check(badge(null).src===badge({code:'__proto__'}).src && poster(null)===poster({code:'constructor'}),'Static fallback');
      return {locations:Object.keys(places).length,catalog:selected.length,regions:Object.keys(OrbitRegions).length};
    },{places,tz,selected});
    assert.deepEqual(errors,[]);
    console.log(JSON.stringify({...result,images:counts[0],distinctSVG:counts[1],icon:sizes,errors}));
  } finally { await browser.close(); }
}
main().catch(err=>{console.error(err);process.exitCode=1});
