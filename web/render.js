'use strict';

// Orthographic ray casting uses exactly the same camera basis as Geo.pick.
// All changes are driven by the caller. This module creates no animation loop.
class EarthRenderer {
  // USNO apparent longitude, declination and equation of time. UTC approximates UT1.
  // See docs/solar-sources.md for references, coordinate conventions and limits.
  static solar(utc = Date.now()) {
    if (!Number.isFinite(utc)) throw new RangeError('Expected UTC milliseconds');
    const rad = Math.PI / 180;
    const days = (utc - Date.UTC(2000, 0, 1, 12)) / 86400000;
    const anomaly = (357.529 + .98560028 * days) * rad;
    const mean = 280.459 + .98564736 * days;
    const ecliptic = (mean + 1.915 * Math.sin(anomaly) + .020 * Math.sin(2 * anomaly)) * rad;
    const tilt = (23.439 - .00000036 * days) * rad;
    const rightAscension = Math.atan2(Math.cos(tilt) * Math.sin(ecliptic), Math.cos(ecliptic)) / rad;
    const dec = Math.asin(Math.sin(tilt) * Math.sin(ecliptic));
    // 240 seconds of mean solar time correspond to 1 degree of longitude.
    const hourAngle = (utc % 86400000) / 240000 - 180 + mean - rightAscension;
    const lon = ((-hourAngle + 180) % 360 + 360) % 360 - 180;
    const vector = [Math.sin(lon * rad) * Math.cos(dec), Math.sin(dec), Math.cos(lon * rad) * Math.cos(dec)];
    return { lat: dec / rad, lon, vector };
  }

  constructor(canvas, bitmaps) {
    const gl = canvas.getContext('webgl2', {
      alpha: false, antialias: false, depth: false, stencil: false,
      preserveDrawingBuffer: true, powerPreference: 'low-power'
    });
    if (!gl) throw new Error('WebGL 2 unavailable');
    this.gl = gl;
    this.textures = [];
    try {
      this.prepare();
      if (bitmaps) {
        if (bitmaps.length !== 3) throw new Error('Missing Earth textures');
        for (const img of bitmaps) this.upload(img);
      }
    } catch (error) {
      this.dispose();
      throw error;
    }
  }

  prepare() {
    const gl = this.gl;
    const program = this.program = gl.createProgram();
    if (!program) throw new Error('WebGL program unavailable');
    function compile(type, src) {
      const shader = gl.createShader(type);
      gl.shaderSource(shader, src);
      gl.compileShader(shader);
      if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) {
        const problem = gl.getShaderInfoLog(shader);
        gl.deleteShader(shader);
        throw new Error(problem);
      }
      gl.attachShader(program, shader);
      gl.deleteShader(shader);
    }
    compile(gl.VERTEX_SHADER, `#version 300 es
      void main() {
        vec2 p = vec2(float((gl_VertexID << 1) & 2), float(gl_VertexID & 2));
        gl_Position = vec4(p * 2. - 1., 0., 1.);
      }`);
    compile(gl.FRAGMENT_SHADER, EarthRenderer.fragment);
    gl.linkProgram(program);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(program));
    gl.useProgram(program);
    const u = this.u = {};
    for (let i = 0; i < gl.getProgramParameter(program, gl.ACTIVE_UNIFORMS); i++) {
      const name = gl.getActiveUniform(program, i).name;
      u[name] = gl.getUniformLocation(program, name);
    }
    this.maxSize = gl.getParameter(gl.MAX_TEXTURE_SIZE);
  }

  // Upload each decoded image immediately. Only one source bitmap needs
  // to be live at a time, including when restoring a background window.
  upload(img) {
    const {gl,maxSize} = this;
    const i = this.textures.length;
    const maps = ['nightMap','dayMap','cloudMap'];
    if (i >= maps.length) throw new Error('Unexpected Earth texture');
    let src = img;
    try {
      // A few integrated GPUs cap texture width at 4096. Keep the same geographic
      // extent, reducing only the in-memory upload if the GPU cannot hold it.
      if (Math.max(img.width, img.height) > maxSize) {
        const ratio = maxSize / Math.max(img.width, img.height);
        src = document.createElement('canvas');
        src.width = Math.round(img.width * ratio);
        src.height = Math.round(img.height * ratio);
        src.getContext('2d', { alpha: false }).drawImage(img, 0, 0, src.width, src.height);
      }
      const texture = gl.createTexture();
      if (!texture) throw new Error('Earth texture unavailable');
      this.textures.push(texture);
      gl.activeTexture(gl.TEXTURE0 + i);
      gl.bindTexture(gl.TEXTURE_2D, texture);
      // cloudMap is only sampled through .r. Keep the original dimensions,
      // filtering and mip levels, with no extra CPU copy of the decoded image.
      let redOnly = i === 2;
      if (redOnly) {
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.R8, gl.RED, gl.UNSIGNED_BYTE, src);
        const error = gl.getError();
        if (error === gl.INVALID_OPERATION || error === gl.INVALID_ENUM || error === gl.INVALID_VALUE) {
          // A WebView driver may only accept RGB uploads from a DOM image.
          redOnly = false;
        } else if (error !== gl.NO_ERROR) throw new Error('Earth textures unavailable');
      }
      if (!redOnly) gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGB, gl.RGB, gl.UNSIGNED_BYTE, src);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.REPEAT);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
      gl.generateMipmap(gl.TEXTURE_2D);
      gl.uniform1i(this.u[maps[i]], i);
      if (gl.getError() !== gl.NO_ERROR) throw new Error('Earth textures unavailable');
    } finally {
      if (src !== img) src.width = src.height = 1;
    }
  }

  // The caller retires this canvas before deliberately losing its context.
  // Explicitly delete resources even when the optional extension is absent.
  dispose() {
    const gl = this.gl;
    if (!gl) return;
    if (!gl.isContextLost()) {
      gl.useProgram(null);
      for (const texture of this.textures) gl.deleteTexture(texture);
      if (this.program) gl.deleteProgram(this.program);
      gl.flush();
      gl.getExtension('WEBGL_lose_context')?.loseContext();
    }
    this.textures.length = 0;
    this.gl = this.program = this.u = this.previous = null;
  }

  draw(v, flat, cloud, scale, terrain, grid, options = {}) {
    const {gl, u} = this;
    const theme = ['midnight','aurora','space','glacier','tactical'].indexOf(options.theme);
    const mode = ['night','day','solar','network','clean'].indexOf(options.surface);
    const quality = options.quality === 'eco' ? 0 : options.quality === 'high' ? 2 : 1;
    const utc = Number.isFinite(options.utc) ? options.utc : Date.now();
    const offset = Number.isFinite(options.cloudOffset) ? options.cloudOffset : 0;
    const phase = options.motion && quality !== 0 ? (utc % 48000) * Math.PI / 24000 : 0;
    // A cloud drift does not change the camera, viewport or map style.
    // This renderer owns the WebGL context. Cache values, not references:
    // the caller can modify the view and its basis vectors in place.
    const prev = this.previous || (this.previous = {});
    const {width,height} = gl.canvas;
    if (prev.width !== width || prev.height !== height) {
      gl.viewport(0, 0, width, height);
      gl.uniform2f(u.size, width, height);
      prev.width = width; prev.height = height;
    }
    if (prev.x !== v.cx || prev.y !== v.cy || prev.r !== v.r || prev.scale !== scale || prev.grid !== grid) {
      gl.uniform2f(u.focus, v.cx * scale, v.cy * scale);
      gl.uniform1f(u.radius, v.r * scale);
      gl.uniform1f(u.dpr, scale);
      gl.uniform1f(u.gridStep, !grid ? 0 : v.r > 2400 ? 5 : v.r > 1200 ? 10 : v.r > 550 ? 15 : 30);
      prev.x = v.cx; prev.y = v.cy; prev.r = v.r; prev.scale = scale; prev.grid = grid;
    }
    const surface = mode < 0 ? (terrain ? 1 : 0) : mode;
    const mix = Number.isFinite(cloud) ? Math.min(1, Math.max(0, cloud)) : .67;
    const light = !!options.prismLight;
    if (prev.mix !== mix || prev.flat !== flat || prev.light !== light ||
        prev.surface !== surface || prev.theme !== theme || prev.quality !== quality) {
      gl.uniform1f(u.cloudMix, mix);
      gl.uniform1i(u.flatMap, flat ? 1 : 0);
      gl.uniform1i(u.prismLight, light ? 1 : 0);
      gl.uniform1i(u.surface, surface);
      gl.uniform1i(u.theme, Math.max(0, theme));
      gl.uniform1i(u.quality, quality);
      prev.mix = mix; prev.flat = flat; prev.light = light;
      prev.surface = surface; prev.theme = theme; prev.quality = quality;
    }
    gl.uniform1f(u.drift, (offset % 360) / 360);
    gl.uniform1f(u.phase, phase);
    if (surface === 2 && prev.utc !== utc) {
      gl.uniform3fv(u.sun, EarthRenderer.solar(utc).vector);
      prev.utc = utc;
    }
    if (!flat) {
      EarthRenderer.updateAxis(gl, u.east, prev, 'east', v.right);
      EarthRenderer.updateAxis(gl, u.north, prev, 'north', v.up);
      EarthRenderer.updateAxis(gl, u.front, prev, 'front', v.front);
    }
    gl.drawArrays(gl.TRIANGLES, 0, 3);
  }

  static updateAxis(gl, location, prev, key, axis) {
    const old = prev[key];
    if (old && old[0] === axis[0] && old[1] === axis[1] && old[2] === axis[2]) return;
    gl.uniform3fv(location, axis);
    if (!old) prev[key] = [axis[0], axis[1], axis[2]];
    else { old[0] = axis[0]; old[1] = axis[1]; old[2] = axis[2]; }
  }
}

EarthRenderer.fragment = `#version 300 es
precision highp float;
precision highp int;
uniform sampler2D nightMap, dayMap, cloudMap;
uniform vec2 size, focus;
uniform float radius, dpr, gridStep, cloudMix, drift, phase;
uniform bool flatMap, prismLight;
uniform int surface, theme, quality;
uniform vec3 east, north, front, sun;
out vec4 color;

const float PI = 3.141592653589793;
const int NIGHT=0, DAY=1, SOLAR=2, NETWORK=3, CLEAN=4;
const int AURORA=1, SPACE=2, GLACIER=3, TACTICAL=4;
const vec3 LUMA=vec3(.2126,.7152,.0722);

// Use screen coordinates for distant stars. Pixel noise is static so that it
// does not flicker when an animation updates the clouds or solar terminator.
vec3 hash(vec2 p) {
  vec3 q = fract(vec3(p.xyx) * vec3(.1031,.1030,.0973));
  q += dot(q, q.yxz + 33.33);
  return fract((q.xxy + q.yzz) * q.zyx);
}
float stars(vec2 pt, float cell, float odds) {
  vec2 tile = floor(pt/cell);
  vec3 seed = hash(tile + cell);
  if (seed.z > odds) return 0.;
  float energy = 1. - seed.z/odds;
  vec2 delta = pt - (tile + .14 + .72*seed.xy)*cell;
  float d2 = dot(delta, delta);
  float intensity = .085 + .65*energy*energy;
  if (quality != 0) {
    intensity *= .89 + .11*sin(seed.x*2.*PI + phase*(3.+floor(seed.y*4.)));
  }
  return intensity * (exp(-d2/(.19+.58*energy)) + .12*energy*exp(-d2*.21));
}
vec3 skyAt(vec2 pt) {
  vec2 uv = pt/size;
  if (prismLight) {
    vec3 sky = mix(vec3(.919,.959,1.),vec3(.706,.843,1.),uv.y);
    if (theme == AURORA || theme == TACTICAL) sky += vec3(-.06,.03,-.02);
    if (theme == SPACE) sky += vec3(.03,-.05,.01);
    if (theme == GLACIER) sky = mix(sky,vec3(1.),.4);
    return sky;
  }
  if (theme == GLACIER) return mix(vec3(.915,.958,.987),vec3(.735,.849,.936),uv.y);
  vec3 top = vec3(.010,.025,.055), bottom = vec3(.023,.060,.120);
  if (theme == SPACE) { top = vec3(.013,.009,.038); bottom = vec3(.043,.036,.095); }
  if (theme == AURORA) { top = vec3(.007,.024,.049); bottom = vec3(.014,.083,.105); }
  if (theme == TACTICAL) { top = vec3(.010,.030,.040); bottom = vec3(.024,.067,.073); }
  vec3 sky = mix(top,bottom,uv.y);
  if (surface == CLEAN || flatMap) return sky;
  vec2 xy = pt / dpr;
  vec3 light = vec3(.70,.86,1.)*stars(xy,23.,.32);
  float band = uv.y - .72*uv.x + .17;
  // The faint, cooler layer follows the broad band of sky. Keep brighter
  // foreground points sparse so small route pins always read distinctly.
  if (quality > 0) {
    float depth = exp(-11.*band*band);
    float distant = stars(xy+vec2(34.,17.),12.,.11);
    light += vec3(.47,.67,1.) * (distant*(.32+.24*depth)+.016*depth);
  }
  if (quality == 2) light += vec3(1.,.87,.72)*.75*stars(xy+vec2(7.,36.),53.,.12);
  if (theme == AURORA) sky += vec3(.005,.060,.055) * exp(-8.*band*band);
  if (theme == SPACE) sky += vec3(.041,.018,.083) * exp(-12.*band*band);
  return sky + light;
}

// All maps use north at v=0, with the antimeridian at both horizontal edges.
vec2 project(vec3 n) {
  float horizontal = length(n.xz);
  // atan stays well conditioned within a pixel of either pole. Avoid
  // atan(y,0) at an exact axial view on drivers where it is undefined.
  float longitude = horizontal < 1.e-7 ? 0. : atan(n.x,n.z == 0. ? 1.e-12 : n.z);
  return vec2(.5+longitude/(2.*PI), .5-atan(n.y,max(horizontal,1.e-8))/PI);
}
vec2 continuous(vec2 d) {
  d.x -= round(d.x);
  return d;
}
// Horizontal texels converge to a single point on a sphere. Their enormous
// longitude derivative must not select a mip that spans distant latitudes.
// Keep the original differentials for grids, and correct only texture lookup.
vec2 footprint(vec2 d,float parallel) {
  float shrink = flatMap ? 1. : min(1.,1.75*parallel);
  return vec2(d.x*shrink,d.y);
}
float landMask(vec3 rgb) {
  return smoothstep(-.39,-.018,(rgb.g-rgb.b)/(.045+rgb.b));
}
float coastAt(vec2 tc, vec2 dx, vec2 dy, float land) {
  float aa = 4.*land*(1.-land);
  if (quality == 0) return aa;
  vec2 wx = dx * (.75*dpr), wy = dy * (.75*dpr);
  float x = landMask(textureGrad(dayMap,tc+wx,dx,dy).rgb)
          - landMask(textureGrad(dayMap,tc-wx,dx,dy).rgb);
  float y = landMask(textureGrad(dayMap,tc+wy,dx,dy).rgb)
          - landMask(textureGrad(dayMap,tc-wy,dx,dy).rgb);
  return max(aa*.65,min(1.,length(vec2(x,y))));
}
float cloudAt(vec2 tex,vec2 dx,vec2 dy) {
  float pole = max(0.,min(tex.y,1.-tex.y));
  float width = max(abs(dx.x),abs(dy.x));
  float parallel = sin(PI*pole);
  dx = footprint(dx,parallel);
  dy = footprint(dy,parallel);
  float a = textureGrad(cloudMap,tex,dx,dy).r;
  // The original mosaic has slightly mismatched JPEG columns at the seam.
  // A narrow symmetric tap smooths that join as it travels around the globe.
  float seam = abs(fract(tex.x+.5)-.5);
  if (seam < .003 || (quality > 0 && pole < .09 && !flatMap)) {
    float blur = 1.-smoothstep(0.,.003,seam);
    float polar = flatMap || quality == 0 ? 0. : 1.-smoothstep(.025,.09,pole);
    vec2 delta = vec2(max(.00065*blur,.35*width*polar),0.);
    float left = textureGrad(cloudMap,tex-delta,dx,dy).r;
    float right = textureGrad(cloudMap,tex+delta,dx,dy).r;
    a = mix(a,.5*(left+right),.59*max(blur,polar));
  }
  // Collapse the singular rows to the two endpoint means of the NASA
  // cloud image. No artificial longitude seam or hole at the polar axis.
  float endpoint = tex.y < .5 ? .2935 : .8331;
  a = mix(endpoint,a,smoothstep(.0005,.029,pole));
  return a * (.37+.63*a);
}
float gridAt(vec2 tc,vec2 dx,vec2 dy) {
  if (gridStep <= 0.) return 0.;
  vec2 count = vec2(360.,180.)/gridStep;
  vec2 pixel = max((abs(dx)+abs(dy))*count,vec2(.00001));
  vec2 distancePx = abs(fract(tc*count+.5)-.5)/pixel;
  vec2 mask = (1.-smoothstep(vec2(.14), vec2(.90*dpr+.22),distancePx))
            * (1.-smoothstep(vec2(.05),vec2(.17),pixel));
  return max(mask.x,mask.y);
}

// A cartographic dot screen anchored to the surface, not a random set of
// "proxy" pins. Only the separate route overlay represents the actual node.
float rasterDots(vec2 tc, vec2 dx, vec2 dy) {
  float count = radius / dpr > 1200. ? 1440. : radius / dpr > 550. ? 720. : 360.;
  vec2 cells = vec2(count,.5*count);
  vec2 footprint = max((abs(dx)+abs(dy))*cells,vec2(.0001));
  float fade = 1. - smoothstep(.24,.60,max(footprint.x,footprint.y));
  vec2 delta = (fract(tc*cells)-.5)/footprint;
  return (1.-smoothstep(.18*dpr,.92*dpr+.20,length(delta)))*fade;
}

void main() {
  vec2 pt = vec2(gl_FragCoord.x, size.y - gl_FragCoord.y);
  vec2 p = (pt - focus)/radius;
  float rr = dot(p,p);
  float d = (sqrt(rr)-1.)*radius/dpr;
  float z = sqrt(max(0.,1.-rr));
  vec2 tc;
  vec3 normal;
  if (flatMap) {
    tc = vec2(.5+.5*p.x,.5+p.y);
    vec2 angle = vec2(p.x,-p.y)*PI;
    normal = vec3(sin(angle.x)*cos(angle.y),sin(angle.y),cos(angle.x)*cos(angle.y));
  } else {
    normal = normalize(p.x*east-p.y*north+z*front);
    tc = project(normal);
  }
  // Evaluate derivatives before *any* per-pixel return. The GPU must still see
  // all four neighbouring fragments when a 2x2 quad straddles the silhouette.
  vec2 gx = continuous(dFdx(tc)), gy = continuous(dFdy(tc));
  float parallel = length(normal.xz);
  // Foreshortening along the limb still needs a wider ground sample.
  float width = parallel*mix(2.8,1.,smoothstep(.06,.32,z));
  vec2 dx = footprint(gx,width), dy = footprint(gy,width);
  // The visible cloud deck lies on a separate sphere about 10 km above sea level.
  vec2 cloudTC = tc;
  if (!flatMap && quality > 0 && cloudMix > 0. && surface != CLEAN) {
    float cloudZ = sqrt(max(0.,1.00314-rr));
    cloudTC = project(normalize(p.x*east-p.y*north+cloudZ*front));
  }
  cloudTC.x -= drift;
  vec2 cx = continuous(dFdx(cloudTC)), cy = continuous(dFdy(cloudTC));
  if (flatMap && any(greaterThan(abs(tc-.5),vec2(.5)))) { color=vec4(skyAt(pt),1.); return; }
  float cosine = surface == SOLAR ? dot(normal,sun) : 1.;
  // Centre the transition at solar elevation zero at every zoom level.
  float twilight = mix(.052,.080,smoothstep(160.,800.,radius/dpr));
  float daylight = surface == SOLAR ? smoothstep(-twilight,twilight,cosine) : (surface == DAY ? 1. : 0.);
  float sunEdge = surface == SOLAR ? 1.-smoothstep(0.,1.8*twilight,abs(cosine)) : 0.;
  float facing = flatMap ? 1. : clamp(.77-.23*p.y+.065*p.x,.48,1.);
  float strength = facing * (surface == SOLAR ? .54+.46*daylight : 1.);
  if (surface == CLEAN) strength *= .52;
  vec3 air = vec3(.19,.57,1.);
  if (theme == SPACE) air = vec3(.36,.39,.99);
  if (theme == AURORA) air = vec3(.09,.77,.83);
  if (theme == TACTICAL) air = vec3(.14,.72,.62);
  if (surface == NETWORK) air = mix(air,vec3(.06,.82,1.),.65);
  if (theme == GLACIER) air = mix(air,vec3(.61,.84,1.),.58);
  float falloff = clamp(radius/dpr*.013,3.,16.);
  air = mix(air,vec3(1.,.48,.20),sunEdge*.62*(1.-smoothstep(0.,2.*falloff,d)));
  float rim = exp(-abs(d)/(1.+.10*falloff));
  vec3 sky = vec3(0.);
  const float fringe = .60;
  if (!flatMap && d*dpr > -fringe) {
    sky = skyAt(pt);
    float scatter = .39*exp(-d/falloff)+.155*exp(-d/(falloff*3.2))+.042*exp(-d/(falloff*8.));
    if (prismLight || theme == GLACIER) sky = mix(sky,air,scatter*strength);
    else sky += air*scatter*strength;
    sky += mix(air,vec3(1.),.48)*.74*rim*strength;
    if (d*dpr >= fringe) {
      color = vec4(sky,1.);
      return;
    }
  }
  vec3 earth = textureGrad(dayMap,tc,dx,dy).rgb;
  // DAY replaces the entire night layer with the illuminated surface.
  vec3 night = surface == DAY ? vec3(0.) : textureGrad(nightMap,tc,dx,dy).rgb;
  // Blue Marble's upper right corner has a narrow discoloured wedge. Use
  // the adjacent Arctic water colour only along that polar seam.
  float arctic = (1.-smoothstep(.032,.0355,tc.y))
               * (1.-smoothstep(.0004,.0025,min(tc.x,1.-tc.x)*parallel));
  if (arctic > 0.) earth = mix(earth,textureLod(dayMap,vec2(.02,.01),0.).rgb,arctic);
  float ground = dot(earth, LUMA);
  float land = landMask(earth);
  float viewLight = flatMap ? 1. : clamp(.93+.18*p.x-.27*p.y,.60,1.24);
  float terrainDetail = 0.;
  if (quality == 2) {
    vec3 blurred = textureGrad(dayMap,tc,dx*3.6,dy*3.6).rgb;
    terrainDetail = clamp(ground-dot(blurred,LUMA),-.14,.14)*(1.-arctic);
  }

  float haze = 0., shadow = 0.;
  if (cloudMix > 0. && surface != CLEAN) {
    haze = cloudAt(cloudTC,cx,cy)*cloudMix;
    if (quality == 2 && daylight > .0) {
      // A small offset in the local tangent plane gives the cloud deck depth.
      vec2 direction = vec2(1.,-1.);
      if (surface == SOLAR) {
        float lon=(tc.x-.5)*2.*PI;
        vec3 e=vec3(cos(lon),0.,-sin(lon));
        direction=vec2(dot(e,sun),-dot(cross(normal,e),sun));
      }
      shadow = cloudAt(tc-vec2(drift,0.)+direction*vec2(.00060,.00120),cx,cy)*cloudMix;
    }
  }
  vec3 sea = vec3(.013,.064,.127)+vec3(.028,.11,.19)*ground;
  vec3 rock = vec3(.045,.105,.170)+vec3(.19,.30,.36)*(ground+terrainDetail);
  if (!flatMap) sea += vec3(.013,.040,.081)*(1.-z)*(1.-z);
  vec3 base = mix(sea,rock,land)*viewLight;
  base += vec3(.062,.115,.195)*min(night.b,.35);
  if (flatMap) base += land*(vec3(.043,.083,.117)+earth*.09);
  if (surface == CLEAN) {
    base += land*vec3(.036,.070,.090);
  } else if (surface != DAY) {
    // The red green excess keeps polar snow from turning into city lights.
    float lamps = smoothstep(.103,.82,max(night.r,night.g)-.30*night.b);
    float radiance = pow(lamps,.57);
    float halo = 0.;
    if (quality > 0) {
      vec3 nearLight=textureGrad(nightMap,tc,dx*3.8,dy*3.8).rgb;
      halo=smoothstep(.10,.55,nearLight.r-.34*nearLight.b);
    }
    if (surface == NETWORK) {
      vec3 ink = mix(vec3(.05,.56,.85),air,.35);
      float screen = rasterDots(tc,gx,gy);
      float coast = coastAt(tc,dx,dy,land);
      base = mix(vec3(.004,.038,.079),vec3(.017,.136,.215),land);
      base += ink * (land*(.24*ground+.38*screen)+.38*coast);
      base += vec3(.12,.86,1.)*(radiance*.84+halo*.23);
      base += ink * (.10*haze);
    } else {
      vec3 warm = mix(vec3(1.,.48,.135), vec3(1.,.775,.46), lamps);
      base += vec3(.225,.375,.55)*haze*(1.-.66*radiance)*viewLight;
      // Roll off dense lights, preserving the warm tint under white route markers.
      vec3 city = warm*(1.32*radiance+.045*night.r)+vec3(.49,.227,.073)*halo;
      base += city/(1.+.36*lamps+.07*halo);
    }
  }
  if (surface == DAY || surface == SOLAR) {
    float illumination = surface == DAY ? .35+.65*viewLight : .53+.53*sqrt(max(0.,cosine));
    vec3 ocean = vec3(.024,.145,.263)+earth*vec3(.48,.64,.84);
    vec3 mountain = vec3(.026,.052,.064)+pow(earth,vec3(.83))*vec3(.86,.98,.90);
    vec3 day = mix(ocean,mountain+terrainDetail*.45,land);
    day *= illumination*(1.-.28*shadow);
    if (!flatMap && surface == SOLAR && quality > 0) {
      vec3 h = front+sun;
      float spec = max(0.,dot(normal,h)/max(.0001,length(h)));
      day += vec3(.38,.48,.56)*(1.-land)*pow(spec,90.)*smoothstep(0.,.35,cosine);
    }
    day = mix(day,vec3(.93,.95,1.)*min(1.,illumination+.15),haze*.86);
    base = mix(base,day,daylight);
    base += vec3(.135,.060,.020)*sunEdge*(.47+land*.30+haze*.41);
  }
  if (!flatMap) {
    // Keep the selected texture, cloud cover, city lights and solar transition.
    // Daytime glass uses a cool reflected sky on the unlit hemisphere.
    if (prismLight) {
      vec3 reflection = mix(vec3(.080,.286,.72),vec3(.276,.677,.985),clamp(.58-.52*p.y-.30*p.x,0.,1.));
      reflection = mix(reflection,air,.16);
      vec3 coast = vec3(.46,.72,.98) * (.91+.28*ground);
      vec3 wash = mix(reflection,coast,land*.74);
      float density = (surface == NETWORK ? .38 : .68) - .49*daylight;
      base = base * (1.-density*.26) + wash*density;
    }
    float limb = pow(1.-z,3.3);
    base += air*(.90*limb+.090*exp(d/(2.7*falloff)))*strength;
    base += mix(air,vec3(1.),.32)*(.55*rim+.10*limb)*strength;
  }
  if (prismLight && !flatMap) {
    float frost = .64*pow(1.-z,2.6)+.46*rim;
    base = mix(base,vec3(.9,.98,1.),clamp(frost,0.,.95));
  }
  if (gridStep>0.) base=mix(base,vec3(.61,.84,1.),gridAt(tc,gx,gy)*.24);
  if (!flatMap) base=mix(base,sky,smoothstep(-fringe,fringe,d*dpr));
  float grain = quality > 0 ? (hash(floor(pt)).x-.5)*.005 : 0.;
  color = vec4(base+grain,1.);
}`;
if(typeof module !== 'undefined') module.exports = EarthRenderer;
