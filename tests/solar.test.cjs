'use strict';
// Offline fixtures and provenance in docs/solar-sources.md. No clock or network required.
const assert = require('node:assert/strict');
const EarthRenderer = require('../web/render.js');
const Geo = require('../web/geo.js');
const { solar } = EarthRenderer;
const HOUR = 3600000;
const usno = [
  // UTC, declination, west-positive Greenwich hour angle (degrees)
  ['2000-01-01T12:00Z', -23.032432, 359.178715],
  ['2024-02-29T06:00Z',  -7.767485, 266.889334],
  ['2026-03-20T14:46Z',   0.000140,  39.649273],
  ['2026-06-21T08:24Z',  23.437933, 305.553751],
  ['2026-09-23T00:05Z',   0.000010, 183.113127],
  ['2026-11-03T00:00Z', -14.994912, 184.111486],
  ['2026-12-21T20:50Z', -23.437415, 132.938136],
  ['2026-12-25T15:30Z', -23.381555,  52.470574],
];
let maxError = 0;
for (const [iso,dec,gha] of usno) {
  const time = Date.parse(iso);
  const {lat,lon,vector} = solar(time);
  const error = Math.max(Math.abs(lat-dec), Math.abs(Geo.wrap(lon+gha)));
  maxError = Math.max(maxError,error);
  assert.ok(error < .025, iso+' solar coordinate error '+error);
  const expected = Geo.vector({lat:dec,lon:-gha});
  assert.ok(Geo.dot(vector,expected) > Math.cos(.035*Geo.DEG), iso+' unexpected solar vector');
  const daylight = p => Geo.dot(vector,Geo.vector(p)) > 0;
  assert.ok(daylight({lat,lon}));
  assert.ok(!daylight({lat:-lat,lon:Geo.wrap(lon+180)}));
  assert.ok(Math.abs(Geo.dot(vector,Geo.vector({lat:0,lon:Geo.wrap(lon+90)}))) < 1e-10);
}
const elevation = (iso,lat,lon) => Geo.dot(solar(Date.parse(iso)).vector,Geo.vector({lat,lon}));
assert.ok(elevation('2026-06-21T00:00Z',90,0) > .39);
assert.ok(elevation('2026-12-21T12:00Z',90,0) < -.39);
assert.ok(elevation('2026-06-21T00:00Z',-90,0) < -.39);
assert.ok(elevation('2026-12-21T12:00Z',-90,0) > .39);
assert.ok(elevation('2026-12-21T03:40Z',31.23,121.47) > 0);
assert.ok(elevation('2026-12-21T03:40Z',34.05,-118.24) < 0);
assert.deepEqual(solar(Date.parse('2026-12-25T23:30:00+08:00')),solar(Date.parse('2026-12-25T15:30:00Z')));
assert.throws(()=>solar(NaN),RangeError);
assert.throws(()=>solar(Infinity),RangeError);

// Check the values actually sent to WebGL without requiring a display. The
// Sun stays in world space while the camera turns and the clouds drift.
function capture(view, flat, options) {
  const values = {};
  const write = (name,value) => { values[name] = value; };
  const gl = {
    canvas:{width:960,height:720}, viewport(){}, drawArrays(){},
    uniform1f:write, uniform1i:write, uniform3fv:write,
    uniform2f:(name,x,y) => write(name,[x,y])
  };
  const u = new Proxy({}, {get:(_,name)=>name});
  EarthRenderer.prototype.draw.call({gl,u},view,flat,.67,1.5,false,false,options);
  return values;
}
let views = 0;
for (const [iso,dec,gha] of usno) {
  const opts = {surface:'solar',utc:Date.parse(iso),motion:true,cloudOffset:405};
  const map = capture(Geo.mapRect(640,480),true,opts);
  assert.equal(map.flatMap,1);
  assert.equal(map.drift,.125);
  for (const [lat,lon] of [[90,0],[-90,0],[25,-179.999],[25,179.999],[31.23,121.47]]) {
    const view = {...Geo.viewAt({lat,lon}),cx:320,cy:240,r:220};
    const frame = capture(view,false,{...opts,quality:'eco',cloudOffset:-405});
    assert.equal(frame.flatMap,0);
    assert.equal(frame.phase,0);
    assert.equal(frame.drift,-.125);
    assert.deepEqual(frame.sun,map.sun);
    assert.deepEqual(frame.focus,[480,360]);
    assert.equal(frame.radius,330);
    assert.deepEqual(frame.east,view.right);
    assert.deepEqual(frame.north,view.up);
    const phi=lat*Geo.DEG, delta=dec*Geo.DEG;
    const sinAltitude = Math.sin(phi)*Math.sin(delta) + Math.cos(phi)*Math.cos(delta)*Math.cos((gha+lon)*Geo.DEG);
    assert.ok(Math.abs(Geo.dot(frame.front,frame.sun)-sinAltitude)<.00062,iso+' at '+lat+','+lon);
    views++;
  }
}

// Include pre-Unix timestamps and both discontinuities of the longitude wrap.
let hours = 0;
for (const year of [1900,1969,1970,2000,2024,2026,2100]) {
  const end = Date.UTC(year+1,0,1);
  let previous = solar(Date.UTC(year,0,1)-HOUR);
  for (let t=Date.UTC(year,0,1);t<end;t+=HOUR) {
    const s = solar(t);
    assert.ok(Math.abs(s.lat)<23.46 && s.lon>=-180 && s.lon<180);
    assert.ok(Math.abs(Geo.norm(s.vector)-1)<1e-12);
    assert.ok(Geo.dot(Geo.vector(s),s.vector)>1-1e-12);
    assert.ok(Math.abs(Geo.wrap(s.lon-previous.lon)+15)<.01);
    assert.ok(Math.abs(s.lat-previous.lat)<.018);
    previous=s;
    hours++;
  }
}
console.log('Solar OK: '+usno.length+' USNO positions, maximum component error '+maxError.toFixed(6)+' deg; '+hours+' hourly positions, '+views+' camera orientations.');
