// Liquid-metal hero: a pool of mercury under the wordmark, with drops that merge with the pointer.
// One fragment shader, no libraries. Without WebGL2 or with reduced motion the static logo stays.
(() => {
  const host = document.querySelector('[data-mercury]');
  if (!host) return;
  const still = matchMedia('(prefers-reduced-motion: reduce)').matches;
  const img = host.querySelector('img');
  const canvas = document.createElement('canvas');
  canvas.setAttribute('aria-hidden', 'true');
  const gl = canvas.getContext('webgl2', { alpha: false, antialias: false, powerPreference: 'low-power' });
  if (!gl) return;

  const DROPS = 9;
  const vs = `#version 300 es
  in vec2 p; void main(){ gl_Position = vec4(p, 0., 1.); }`;
  const fs = `#version 300 es
  precision highp float;
  uniform vec2 R; uniform float T; uniform float px;
  uniform vec4 logo;               // centre xy, half size xy (height units)
  uniform vec3 drop[${DROPS}];     // xy, radius
  uniform float level;             // pool surface height
  uniform float bottom;            // depth of the pool in view
  uniform sampler2D tex; uniform float direct; // 1 when the canvas draws the wordmark itself
  out vec4 o;

  float hash(vec2 p){ p = fract(p * vec2(123.34, 456.21)); p += dot(p, p + 45.32); return fract(p.x * p.y); }
  float noise(vec2 p){
    vec2 i = floor(p), f = fract(p); f = f*f*f*(f*(f*6.-15.)+10.);
    return mix(mix(hash(i), hash(i+vec2(1,0)), f.x), mix(hash(i+vec2(0,1)), hash(i+vec2(1,1)), f.x), f.y);
  }
  float flow(vec2 p){
    float t = T * .11;
    vec2 q = vec2(noise(p*1.1 + t), noise(p*1.1 - t + 7.3));
    return noise(p*vec2(.9,1.5) + q*2.4 + vec2(t*.7, -t*.4)) * .72 + noise(p*2.1 + q*1.6 - t) * .28;
  }
  float smin(float a, float b, float k){ float h = max(k - abs(a-b), 0.) / k; return min(a,b) - h*h*k*.25; }

  // Bevel radius at a point: a drop is a full sphere, the pool has a wide soft edge
  float bevel(vec2 p){
    float w = exp(-max(p.y - level, 0.)*26.), s = w * .20;
    for (int i = 0; i < ${DROPS}; i++) {
      float k = exp(-max(length(p - drop[i].xy) - drop[i].z, 0.)*60.) * step(0., drop[i].z)
        * smoothstep(level - .06, level + .10, p.y) * smoothstep(level - .02, level + .16, drop[i].y);
      s += k * drop[i].z; w += k;
    }
    return s / max(w, 1e-4);
  }

  float dist(vec2 p){
    float wave = sin(p.x*2.3 + T*.55)*.018 + sin(p.x*5.1 - T*.8)*.008;
    float d = p.y - (level + wave);
    for (int i = 0; i < ${DROPS}; i++) d = smin(d, length(p - drop[i].xy) - drop[i].z, .16);
    return d;
  }

  vec3 wordmark(vec2 p){
    vec2 uv = (p - logo.xy) / logo.zw * .5 + .5;
    vec2 e = smoothstep(vec2(0.), vec2(.02), uv) * smoothstep(vec2(0.), vec2(.02), 1. - uv);
    return texture(tex, vec2(uv.x, 1. - uv.y)).rgb * e.x * e.y;
  }

  // Dark studio with two softboxes and a horizon line: what gives chrome its hard bands.
  float studio(vec3 r){
    float y = r.y + r.x*.16;
    float sky = mix(.10, .62, smoothstep(.0, .95, y));
    float ground = mix(.16, .015, smoothstep(.0, -.55, y)) + .24*smoothstep(-.55, -1., y);
    float c = mix(ground, sky, smoothstep(-.02, .03, y));
    c += .95 * smoothstep(.30,.37,y) * smoothstep(.66,.56,y) * smoothstep(-.95,-.55,r.x) * smoothstep(.75,.35,r.x);
    c += .55 * smoothstep(.80,.88,y);
    c += .50 * smoothstep(.62,.72,r.x) * smoothstep(.96,.86,r.x);
    c += .22 * smoothstep(-.66,-.74,r.x) * smoothstep(-.95,-.86,r.x);
    return c;
  }

  void main(){
    vec2 p = (gl_FragCoord.xy * 2. - R) / R.y;
    float d = dist(p);
    vec3 col = wordmark(p) * direct;
    col += .018 * smoothstep(1.6, 0., length(p - vec2(logo.x, logo.y)));

    if (d < px*1.5) {
      float b = bevel(p);
      vec2 h = vec2(max(px*1.5, b*.34), 0.);   // a wide step rounds off the cone tip at a drop's centre
      vec2 g = vec2(dist(p+h.xy) - dist(p-h.xy), dist(p+h.yx) - dist(p-h.yx)) / (2.*h.x);
      float t = clamp(-d / b, 0., 1.);
      float slope = (1. - t) / sqrt(max(1. - (1.-t)*(1.-t), .015));
      float under = max(level - p.y, 0.);
      float pool = smoothstep(level+.05, level-.05, p.y);
      vec2 q = p*vec2(.8, 1.9);
      float e = .02;
      vec2 f = vec2(0.);
      if (pool > 0.) { float f0 = flow(q); f = vec2(flow(q+vec2(e,0.)) - f0, flow(q+vec2(0.,e)) - f0) / e; }
      vec3 n = normalize(vec3(g*slope - f*mix(.05, .95, pool)*smoothstep(0.,1.,t*.6+.2), 1.));
      vec3 r = reflect(vec3(0.,0.,-1.), n);
      float c = studio(r);
      vec3 m = mix(vec3(.88,.94,1.), vec3(.97,.985,1.), smoothstep(.1, .9, c)) * c;
      // The wordmark, mirrored in the pool and bent by the surface
      vec2 mp = vec2(p.x, level + under*.95) + n.xy*vec2(.24,.30);
      vec3 mir = wordmark(mp) * pool * exp(-under*1.6);
      m = max(m, mir * .9);
      // Free drops act as lenses in front of it
      m += wordmark(p - n.xy*.34) * .5 * (1.-pool);
      float fres = pow(1. - n.z, 3.);
      m += fres*.28;
      m *= mix(1., 0., smoothstep(.12, bottom, under));
      col = mix(m, col, smoothstep(-px*1.2, px*1.2, d));
    }
    col = col / (1. + max(col - .82, 0.)*.6);
    col += (hash(gl_FragCoord.xy + fract(T)) - .5) * .012;
    o = vec4(max(col, 0.), 1.);
  }`;

  const sh = (type, src) => {
    const s = gl.createShader(type); gl.shaderSource(s, src); gl.compileShader(s);
    if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(s));
    return s;
  };
  const prog = gl.createProgram();
  try {
    gl.attachShader(prog, sh(gl.VERTEX_SHADER, vs));
    gl.attachShader(prog, sh(gl.FRAGMENT_SHADER, fs));
    gl.linkProgram(prog);
    if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(prog));
  } catch (e) { console.warn('mercury:', e.message); return; }
  gl.useProgram(prog);
  gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
  gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
  const loc = gl.getAttribLocation(prog, 'p');
  gl.enableVertexAttribArray(loc); gl.vertexAttribPointer(loc, 2, gl.FLOAT, false, 0, 0);
  const U = n => gl.getUniformLocation(prog, n);
  const u = { R: U('R'), T: U('T'), px: U('px'), logo: U('logo'), drop: U('drop'), level: U('level'), bottom: U('bottom'), direct: U('direct') };

  let scale = Math.min(devicePixelRatio || 1, 1.5), W = 0, H = 0, aspect = 1;
  let box = [0, 0, 1, 1], level = -.5, clear = -.3;
  const layout = () => {
    const r = host.getBoundingClientRect(), i = img.getBoundingClientRect();
    if (!r.width || !r.height) return;
    W = Math.max(1, Math.round(r.width * scale)); H = Math.max(1, Math.round(r.height * scale));
    canvas.width = W; canvas.height = H; gl.viewport(0, 0, W, H);
    aspect = r.width / r.height;
    const k = 2 / r.height;
    box = [(i.left + i.width / 2 - r.left - r.width / 2) * k, -(i.top + i.height / 2 - r.top - r.height / 2) * k, i.width / 2 * k, i.height / 2 * k];
    // Lowest line of text: drops in the middle never rise past it
    clear = -(img.parentElement.lastElementChild.getBoundingClientRect().bottom - r.top - r.height / 2) * k - .1;
    // Pool surface: set by the page, in px from the bottom of the hero
    level = -1 + (parseFloat(getComputedStyle(host).getPropertyValue('--pool')) || 240) * k;
  };

  // Drops: buoyant points that leave the pool, hang around the wordmark and fall back in.
  const rnd = (a, b) => a + Math.random() * (b - a);
  const drops = Array.from({ length: DROPS - 1 }, (_, i) => ({ x: (i / (DROPS - 2) - .5) * 1.8, phase: i * 1.7, r: [.075, .03, .052, .024, .09, .036, .06, .028][i], s: rnd(.16, .3), h: rnd(.35, 1) }));
  const ptr = { x: 0, y: -2, tx: 0, ty: -2, r: 0, tr: 0 };
  const onMove = e => {
    const r = host.getBoundingClientRect(), k = 2 / r.height;
    ptr.tx = (e.clientX - r.left - r.width / 2) * k;
    ptr.ty = -(e.clientY - r.top - r.height / 2) * k;
    if (!ptr.tr) { ptr.x = ptr.tx; ptr.y = level - .1; }
    ptr.tr = .085;
  };
  addEventListener('pointermove', onMove, { passive: true });
  host.addEventListener('pointerleave', () => { ptr.tr = 0; });

  const data = new Float32Array(DROPS * 3);
  const draw = t => {
    drops.forEach((d, i) => {
      const a = t * d.s + d.phase, up = Math.sin(a);
      const x = d.x * aspect * .92 + Math.sin(a * .7 + i) * .12;
      // Stay clear of the text: high arcs only happen beside the wordmark
      const beside = Math.min(Math.max((Math.abs(x) - box[2] - .06) / .3, 0), 1);
      const top = Math.max(clear + (box[1] + box[3] * .7 - clear) * beside, level + .03) - level;
      data[i * 3] = x; data[i * 3 + 1] = level - .12 + (top + .12) * d.h * Math.max(up, -.2);
      data[i * 3 + 2] = d.r * (1 + .08 * Math.sin(a * 3));
    });
    ptr.x += (ptr.tx - ptr.x) * .11; ptr.y += (ptr.ty - ptr.y) * .11; ptr.r += (ptr.tr - ptr.r) * .08;
    data.set([ptr.x, ptr.y, ptr.r > .004 ? ptr.r : -.3], (DROPS - 1) * 3);
    gl.uniform2f(u.R, W, H); gl.uniform1f(u.T, t); gl.uniform1f(u.px, 2 / H);
    gl.uniform4fv(u.logo, box); gl.uniform3fv(u.drop, data); gl.uniform1f(u.level, level); gl.uniform1f(u.bottom, level + 1); gl.uniform1f(u.direct, scale < 1 ? 0 : 1);
    gl.drawArrays(gl.TRIANGLES, 0, 3);
  };

  let raf = 0, visible = true, last = 0, slow = 0;
  const loop = now => {
    raf = 0;
    if (!visible || document.hidden) return;
    const dt = now - last; last = now;
    // Drop the resolution, never the frame rate, on weak GPUs
    if (dt > 26 && dt < 200) { if (++slow > 40 && scale > .6) { scale *= .75; slow = 0; host.classList.toggle('low', scale < 1); layout(); } } else if (slow) slow--;
    draw(now / 1000 + 20);
    raf = requestAnimationFrame(loop);
  };
  const start = () => { if (still) draw(24); else if (!raf) { last = performance.now(); raf = requestAnimationFrame(loop); } };

  const ready = () => {
    gl.bindTexture(gl.TEXTURE_2D, gl.createTexture());
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGB, gl.RGB, gl.UNSIGNED_BYTE, img);
    for (const [k, v] of [[gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE], [gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE], [gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR], [gl.TEXTURE_MAG_FILTER, gl.LINEAR]]) gl.texParameteri(gl.TEXTURE_2D, k, v);
    gl.generateMipmap(gl.TEXTURE_2D);
    layout(); host.prepend(canvas); host.classList.add('live');
    new ResizeObserver(() => { layout(); if (still) draw(24); }).observe(host);
    new IntersectionObserver(([e]) => { visible = e.isIntersecting; if (visible) start(); }).observe(host);
    document.addEventListener('visibilitychange', start);
    canvas.addEventListener('webglcontextlost', () => { host.classList.remove('live'); canvas.remove(); visible = false; });
    start();
  };
  if (img.complete && img.naturalWidth) ready(); else img.addEventListener('load', ready, { once: true });
})();
