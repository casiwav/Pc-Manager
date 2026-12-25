// Liquid metal that answers the pointer. Runs in a worker on an OffscreenCanvas, so scrolling never waits for it.
// Every drop adds a soft field to a small texture; one more pass turns the sum into chrome. Units: canvas height = 1, y up.
// site.js talks to it: {canvas, scene, ...} once, then {size} {pointer} {press} {leave} {run}. It answers 'on' or 'off'.
'use strict';

const VS_DROP = `#version 300 es
in vec2 q; in vec4 drop; in vec2 vel; uniform float aspect; out vec2 p; flat out float r; flat out vec3 s;
void main(){
  float v = length(vel), a = 1. + min(v*.35, .55); vec2 d = v > 1e-4 ? vel/v : vec2(1., 0.);
  float b = sqrt(a), c = 1./a; r = max(drop.z, 1e-4);
  s = vec3(b + (c - b)*d.x*d.x, (c - b)*d.x*d.y, b + (c - b)*d.y*d.y);   // stretched along its way, same volume
  vec2 at = q*2.*r*a; p = mat2(s.x, s.y, s.y, s.z)*at/(2.*r);
  gl_Position = vec4(((drop.xy + at)/vec2(aspect, 1.))*2. - 1., 0., 1.);
}`;
const FS_DROP = `#version 300 es
precision highp float; in vec2 p; flat in float r; flat in vec3 s; layout(location=0) out vec4 a; layout(location=1) out vec4 b;
void main(){
  float k = 1. - dot(p, p); if (k <= 0.) discard;
  vec2 g = -3.*k*k/r*(mat2(s.x, s.y, s.y, s.z)*p);
  float grown = min(r/.009, 1.);                          // newborn drops swell out of the surface instead of dotting it
  a = vec4(k*k*k, g, k*k*k*r)*grown; b = vec4(g*r*grown, 0., 0.);
}`;
const VS_FULL = `#version 300 es
in vec2 q; out vec2 uv; void main(){ uv = q*.5 + .5; gl_Position = vec4(q, 0., 1.); }`;
// The pool: a thick roll of metal along the bottom whose top edge follows the wave line
const FS_POOL = `#version 300 es
precision highp float; in vec2 uv; uniform sampler2D wave; uniform float aspect, thick; layout(location=0) out vec4 a; layout(location=1) out vec4 b;
float at(float x){ float n = float(textureSize(wave, 0).x), f = x*n - .5, i = floor(f); f -= i;
  vec4 w = vec4((1.-f)*(1.-f)*(1.-f), 3.*f*f*f - 6.*f*f + 4., -3.*f*f*f + 3.*f*f + 3.*f + 1., f*f*f)/6., v;
  for (int k = 0; k < 4; k++) v[k] = texelFetch(wave, ivec2(clamp(int(i) - 1 + k, 0, int(n) - 1), 0), 0).r;
  return dot(v, w); }
void main(){
  float e = .004, h = at(uv.x), sl = (at(uv.x + e) - at(uv.x - e))/(2.*e*aspect), d = (uv.y - h + thick)/(2.*thick)/sqrt(1. + sl*sl*.6);
  float k = 1. - max(d, 0.)*max(d, 0.); if (k <= 0.) discard;
  vec2 g = d > 0. ? -6.*k*k*d/(2.*thick)*vec2(-sl, 1.) : vec2(0.);
  a = vec4(k*k*k, g, k*k*k*thick); b = vec4(g*thick, 0., 0.);
}`;
const FS_METAL = `#version 300 es
precision highp float; in vec2 uv; out vec4 o;
uniform sampler2D A, B, logo, bevel; uniform vec4 box, text, mouse, ripple[8]; uniform float aspect, time, px, lake; uniform vec2 cell;
float soft;
float lamp(vec3 r, vec3 n, vec3 u, vec2 s, float e){
  float k = dot(r, n); if (k <= .02) return 0.;
  vec2 q = abs(vec2(dot(r, u), dot(r, cross(n, u)))/k) - s; e = max(e, soft);
  return smoothstep(e, -e*.25, max(q.x, q.y));
}
// Dark studio: long soft boxes give chrome its flowing white lines
vec3 studio(vec3 r){
  float sky = mix(.03, .40, smoothstep(.02, .9, r.y)), ground = mix(.20, .025, smoothstep(0., -.5, r.y)) + .12*smoothstep(-.6, -1., r.y);
  float c = mix(ground, sky, smoothstep(-.03 - soft, .03 + soft, r.y));
  c *= 1.55 - .55*lake;
  c += 2.5*lamp(r, normalize(vec3(-.55,.75,.35)), normalize(vec3(.8,.6,0.)), vec2(.95,.20), .14);
  c += 1.7*lamp(r, normalize(vec3(.80,.42,.30)), vec3(0.,1.,0.), vec2(.85,.13), .10);
  c += 1.1*lamp(r, normalize(vec3(.12,.30,-1.)), vec3(1.,0.,0.), vec2(1.7,.07), .10);
  c += .9*lamp(r, normalize(vec3(-.95,.10,.15)), vec3(0.,1.,0.), vec2(.7,.10), .09);
  c += .8*lamp(r, normalize(vec3(.25,.62,.74)), normalize(vec3(1.,-.25,0.)), vec2(.62,.11), .18);
  c += .5*lamp(r, normalize(vec3(-.2,-.75,.6)), normalize(vec3(1.,.1,0.)), vec2(1.3,.05), .10);
  return c*mix(vec3(.90,.955,1.), vec3(1.,.985,.965), smoothstep(-.6, .8, r.x));
}
vec4 smoothly(sampler2D t, vec2 u){                      // cubic, so reflections show no grid
  vec2 p = u/cell - .5, f = fract(p); p -= f;
  vec2 f2 = f*f, f3 = f2*f, w0 = (1. - 3.*f + 3.*f2 - f3)/6., w1 = (4. - 6.*f2 + 3.*f3)/6., w3 = f3/6., w2 = 1. - w0 - w1 - w3;
  vec2 a = w0 + w1, b = w2 + w3, c = (p - .5 + w1/a)*cell, d = (p + 1.5 + w3/b)*cell;
  return (texture(t, c)*a.x + texture(t, vec2(d.x, c.y))*b.x)*a.y + (texture(t, vec2(c.x, d.y))*a.x + texture(t, d)*b.x)*b.y;
}
void main(){
  vec2 p = uv*vec2(aspect, 1.); vec3 col = vec3(0.);
  vec4 a = smoothly(A, uv); vec2 gR = smoothly(B, uv).xy;
  float F = max(a.x, 1e-4), r = a.w/F, s = pow(F, 1./3.), k = s < 1. ? 1. : 1./(1. + (s - 1.)*.8), e = s < 1. ? 4.*s - 3. : 1. + 4.*(s - 1.)*k, H = r*r*e;   // thick places level off
  vec2 dH = r*r*1.3333*k*k/(s*s)*a.yz + e*2.*r*(gR - r*a.yz)/F;
  float deep = lake*smoothstep(.34, .0, p.y);
  vec2 live = vec2(sin(p.x*7. + time*.9 + sin(p.y*9. - time*.6)*1.3), sin(p.y*13. - time*1.1 + sin(p.x*5. + time*.5)*1.6));
  vec3 N = normalize(vec3(-dH*.5, sqrt(max(H, 0.)) + 1e-3));
  N = normalize(N + vec3(live*(.03 + .08*deep), 0.));
  vec3 V = normalize(vec3((uv - .5)*vec2(.5, .3), -1.)), R = reflect(V, N);
  soft = max(clamp(length(fwidth(R))*1.2, .0, .35), .30*smoothstep(.42, .05, N.z));
  float cover = a.x < .2 ? 0. : clamp(H/(length(dH)*px*1.5 + 1e-6) + .5, 0., 1.);
  if (cover > 0.) {
    vec3 L = normalize(vec3(mouse.xy - p, .30));
    col = studio(R)*mix(vec3(.86,.89,.92), vec3(1.), pow(1. - clamp(-dot(V, N), 0., 1.), 5.));
    col += mouse.z*(1.3*pow(max(dot(R, L), 0.), 46.) + .10*exp(-dot(mouse.xy - p, mouse.xy - p)*9.));
    vec2 t = abs(p - text.xy) - text.zw;                 // calm and dark behind the words
    col *= mix(.16, 1., smoothstep(-.02, .10, length(max(t, 0.)) + min(max(t.x, t.y), 0.)))*cover;
  }
  if (box.z > 0.) {
    vec2 bend = vec2(0.), m = p - mouse.xy; float md = dot(m, m);
    for (int i = 0; i < 8; i++) {
      vec2 d = p - ripple[i].xy; float l = length(d) + 1e-4, x = l - ripple[i].z*.55;
      bend += d/l*sin(x*70.)*exp(-x*x*260. - ripple[i].z*2.6)*ripple[i].w;
    }
    vec2 at = p + bend*.011 - m*exp(-md*42.)*.22*mouse.z, k = (at - box.xy)/box.zw + .5;
    if (k == clamp(k, 0., 1.)) {
      k.y = 1. - k.y; vec4 w = texture(logo, k); vec3 n = texture(bevel, k).xyz*2. - 1.;
      n = normalize(vec3(n.xy + bend*.55, .75)); vec3 q = reflect(vec3(0., 0., -1.), n), L = normalize(vec3(mouse.xy - p, .16));
      vec3 c = w.rgb*(1. + dot(bend, vec2(-.5, .8)));
      c += w.a*mouse.z*(.95*pow(max(dot(q, L), 0.), 14.)*smoothstep(.55, .75, length(n.xy))*exp(-md*7.) + .10*exp(-md*20.));
      float band = p.x*.8 + p.y*.5 - mod(time*.55, 5.);   // a slow gleam, also when nobody moves
      c += w.a*max(dot(n.xy, vec2(-.6, .8)), 0.)*.75*exp(-band*band*90.);
      col = col*(1. - w.a) + c;
    }
  }
  col = col/(1. + max(max(col.r, max(col.g, col.b)) - .8, 0.)*.55);
  o = vec4(col + (fract(sin(dot(gl_FragCoord.xy, vec2(12.9898,78.233)))*43758.5453) - .5)/255., 1.);
}`;

const mix = (a, b, k) => a + (b - a)*k, clamp = (x, a = 0, b = 1) => Math.min(b, Math.max(a, x));
const ease = (a, b, x) => { x = clamp((x - a)/(b - a)); return x*x*(3 - 2*x); };

// ---------- what moves
class World {
  constructor() { this.t = 0; this.aspect = 1.6; this.p = { x: 0, y: 0, vx: 0, vy: 0, on: false, glow: 0 }; this.ripples = []; this.drops = []; this.sinceRipple = 0; }
  size(aspect, place) {
    const at = [aspect, ...(place ?? [])]; if (this.at && at.every((v, i) => Math.abs(v - this.at[i]) < .01)) return;
    this.at = at; this.aspect = aspect; this.place = place; this.drops = []; this.build();
  }
  drop(o) { const d = { x: 0, y: -1, vx: 0, vy: 0, r: .05, ...o }; this.drops.push(d); return d; }
  move(x, y) {
    const p = this.p;
    if (!p.on) { p.on = true; p.x = x; p.y = y; p.vx = p.vy = 0; this.enter?.(); }
    p.nx = x; p.ny = y;
  }
  leave() { if (this.p.on) { this.p.on = false; this.exit?.(); } }
  ripple(x, y, w) { this.ripples.push([x, y, 0, w]); if (this.ripples.length > 8) this.ripples.shift(); }
  step(dt) {
    const p = this.p; this.t += dt;
    if (p.on) {
      const x = mix(p.x, p.nx, 1 - Math.exp(-dt*30)), y = mix(p.y, p.ny, 1 - Math.exp(-dt*30)), l = Math.hypot(x - p.x, y - p.y);
      p.vx = (x - p.x)/dt; p.vy = (y - p.y)/dt; p.x = x; p.y = y;
      this.sinceRipple += l; if (this.sinceRipple > .07) { this.sinceRipple = 0; this.ripple(x, y, clamp(Math.hypot(p.vx, p.vy)*.5, .15, .9)); }
    } else p.vx = p.vy = 0;
    p.glow += ((p.on ? 1 : 0) - p.glow)*(1 - Math.exp(-dt*4));
    this.ripples.forEach(r => { r[2] += dt; });
    this.live(dt);
  }
  spring(d, x, y, k, c, dt) { d.vx += ((x - d.x)*k - d.vx*c)*dt; d.vy += ((y - d.y)*k - d.vy*c)*dt; d.x += d.vx*dt; d.y += d.vy*dt; }
}

// A pool with a column of metal at each side. It reaches for the pointer, an arm follows it, a press makes it splash.
class Lake extends World {
  build() {
    const a = this.aspect, u = this.u = clamp(a/1.55, .42, 1.12), wide = a > 1;
    this.level = wide ? .20 : .24; this.thick = u > .8 ? .24 : .20;
    this.wave ??= new Float32Array(160); this.speed ??= new Float32Array(160); this.line ??= new Float32Array(160);
    this.columns = (wide ? [[.130, .58], [.880, .74]] : [[.13, .46], [.90, .58]]).map(([x, high], side) => {
      const nodes = []; for (let i = 0; i < 8; i++) { const k = i/7; nodes.push(this.drop({ k, r: [.098, .074, .054, .041, .032, .027, .030, .036][i]*u, x: x*a, y: this.level*(1 - k) + k*high })); }
      return { x: x*a, high, side, nodes };
    });
    this.beads = Array.from({ length: 13 }, (_, i) => this.drop({ bead: true, side: i % 2, r: 0, full: (.018 + .034*Math.pow((i*.618) % 1, 2))*u, age: -i*.7, life: 1, seed: i*2.4 }));
    this.arm = Array.from({ length: 9 }, (_, i) => this.drop({ r: 0, full: mix(.047, .024, i/8)*Math.max(u, .7) }));
    this.spray = Array.from({ length: 16 }, () => this.drop({ r: 0, dead: true }));
    this.held = 0;
  }
  surface(x) { return this.line[clamp(Math.round(x/this.aspect*160 - .5), 0, 159)]; }
  push(x, force, wide = .05) { const n = 160; for (let i = 0; i < n; i++) { const d = ((i + .5)/n*this.aspect - x)/wide; if (d*d < 9) this.speed[i] += force*Math.exp(-d*d); } }
  enter() { this.arm.forEach((d, i) => { d.x = this.p.x; d.y = Math.min(this.surface(this.p.x) - .03, this.p.y) - i*.01; d.vx = d.vy = 0; d.fall = false; }); this.push(this.p.x, .5); }
  exit() { this.arm.forEach(d => { d.fall = true; }); }
  press(x, y) {
    this.ripple(x, y, 2.4); this.push(x, y < this.surface(x) + .08 ? -2.6 : 1.5, .06);
    this.drops.forEach(d => { const dx = d.x - x, dy = d.y - y, l = Math.hypot(dx, dy) + .03, f = Math.min(.07/(l*l), 2.2)*(d.k !== undefined ? .6 : 1); d.vx += dx/l*f; d.vy += dy/l*f; });
    const from = Math.max(y, this.surface(x));
    this.spray.forEach((d, i) => { const w = i/16*6.283 + Math.random()*.4, v = .25 + Math.random()*.65; Object.assign(d, { x, y: from, vx: Math.cos(w)*v, vy: Math.sin(w)*v + .5, r: (.010 + Math.random()*.018)*Math.max(this.u, .7), dead: false }); });
  }
  live(dt) {
    const { p, t, aspect: a, u } = this, n = 160, dx = a/n;
    // pool
    const lift = p.on ? clamp((.62 - (p.y - this.level))*1.6) : 0;
    const parts = Math.ceil(dt/(dx*1.5)), ds = dt/parts;  // on a narrow screen the points are close together: longer steps would blow the wave up into spikes
    for (let part = 0; part < parts; part++) {
      for (let i = 0; i < n; i++) {
        const w = this.wave, l = w[Math.max(i - 1, 0)], r = w[Math.min(i + 1, n - 1)], x = (i + .5)*dx, d = (x - p.x)/.085;
        this.speed[i] += ((l + r - 2*w[i])*.42/(dx*dx)*.55 - w[i]*9 - this.speed[i]*1.5 + (d*d < 12 ? Math.exp(-d*d)*lift*1.25 : 0))*ds;
      }
      for (let i = 0; i < n; i++) this.wave[i] = clamp(this.wave[i] + this.speed[i]*ds, -.16, .34);
    }
    for (let i = 0; i < n; i++) {
      const x = (i + .5)*dx;
      this.line[i] = this.level + this.wave[i] + .016*Math.sin(x*4.1 + t*.8) + .010*Math.sin(-x*7.3 + t*1.15 + 1) + .006*Math.sin(x*13 + t*1.7);
    }
    if (p.on && Math.abs(p.y - this.surface(p.x)) < .10) this.push(p.x, -p.vy*-.05 + Math.abs(p.vx)*.012, .05);
    // columns
    for (const c of this.columns) {
      const breathe = .045*Math.sin(t*.55 + c.side*2.1), high = c.high + breathe, sx = c.x + .012*Math.sin(t*.7 + c.side), dxp = p.x - sx, dyp = p.y - high*.8;
      const pull = p.on ? ease(1.05, .12, Math.hypot(dxp, dyp)) : 0; c.pull = mix(c.pull ?? 0, pull, 1 - Math.exp(-dt*5));
      for (const d of c.nodes) {
        const k = d.k, lean = Math.pow(k, 1.5)*c.pull*.62, sway = u*(.050*Math.sin(k*4.6 + t*.75 + c.side*2.6)*Math.sqrt(k)*(1 - .3*k) + .022*k*Math.sin(t*1.3 - k*6));
        this.spring(d, sx + sway + dxp*lean, this.level*.75*(1 - k) + high*k + (p.y - high)*lean*.8, mix(95, 42, k), mix(9, 4.6, k), dt);
      }
    }
    // beads let go at the tip of a column, hang in the air and gather round the pointer
    for (const d of this.beads) {
      d.age += dt; if (d.age < 0) continue;
      const tip = this.columns[d.side].nodes[7];
      if (d.r === 0 || d.age > d.life || d.y > 1.12 || d.x < -.15 || d.x > a + .15) { d.age = 0; d.life = 7 + ((d.seed*3.7) % 1)*8; d.x = tip.x; d.y = tip.y; d.vx = tip.vx*.4; d.vy = .05; d.r = 1e-3; }
      const want = d.full*ease(0, 1.4, d.age)*ease(d.life, d.life - 1.2, d.age); d.r = Math.max(want, 1e-3);
      let fx = .035*Math.sin(t*.8 + d.seed) + (this.columns[d.side].x - d.x)*.10, fy = .055 - d.vy*.35 + .02*Math.sin(t*.6 + d.seed*2);
      if (p.on) { const ex = p.x - d.x, ey = p.y - d.y, l = Math.hypot(ex, ey) + .02, g = ease(.75, .1, l)*2.1, near = Math.max(.13 - l, 0)*26, s = d.seed % 2 > 1 ? 1 : -1; fx += ex/l*(g - near) - ey/l*g*.55*s + p.vx*g*.10; fy += ey/l*(g - near) + ex/l*g*.55*s + p.vy*g*.10; }
      d.vx += (fx - d.vx*1.1)*dt; d.vy += (fy - d.vy*.9)*dt; d.x += d.vx*dt; d.y += d.vy*dt;
    }
    // the arm that comes out of the pool and follows the pointer
    let lead = p;
    this.arm.forEach((d, i) => {
      if (d.fall) { d.vy -= 1.7*dt; d.x += d.vx*dt; d.y += d.vy*dt; if (d.r && d.y < this.surface(d.x) - d.r) { this.push(d.x, d.vy*.35, .04); d.r = 0; } return; }
      if (!p.on) return;
      d.r += (d.full*(1 + .12*Math.sin(t*2 - i)) - d.r)*(1 - Math.exp(-dt*7));
      const back = i ? .030*u : 0, l = Math.hypot(d.x - lead.x, d.y - lead.y) + 1e-4;
      this.spring(d, lead.x + (d.x - lead.x)/l*back, lead.y + (d.y - lead.y)/l*back - (i ? .010 : 0), i ? 300 : 210, i ? 24 : 21, dt); lead = d;
    });
    for (const d of this.spray) { if (d.dead) continue; d.vy -= 1.9*dt; d.x += d.vx*dt; d.y += d.vy*dt; if (d.y < this.surface(d.x) - d.r) { this.push(d.x, d.vy*.30, .035); d.dead = true; d.r = 0; } }
  }
}

// "0 B" made of drops on springs: the pointer ploughs through, a press blows it apart, it always finds its shape again
class Zero extends World {
  build() {
    const [cx0, cy0, , m] = this.place, at = (x, y, r = .056) => this.drop({ hx: cx0 + x*m, hy: cy0 + y*m, r: r*m, x: cx0 + x*m, y: cy0 + y*m, seed: this.drops.length*1.7 });
    const run = (f, len, closed) => { const n = Math.round(len/.056); for (let i = 0; i < n; i++) at(...f(i/(closed ? n : n - 1))); };
    const ring = (cx, cy, rx, ry, e) => k => { const w = k*6.2832, c = Math.cos(w), s = Math.sin(w); return [cx + rx*Math.sign(c)*Math.pow(Math.abs(c), e), cy + ry*Math.sign(s)*Math.pow(Math.abs(s), e)]; };
    run(ring(-.29, 0, .145, .285, .8), 1.44, true);
    run(k => [.135, -.285 + .57*k], .57);
    const lobe = (cy, w, h) => k => { const s = (k*2 - 1)*(w + h); return Math.abs(s) < h ? [.135 + w, cy + s] : [.135 + w - (Math.abs(s) - h)*1.0, cy + Math.sign(s)*h]; };
    const round = (cy, w, h) => k => { const [x, y] = lobe(cy, w, h)(k), c = .10, dx = x - (.135 + w - c), dy = Math.abs(y - cy) - (h - c); if (dx > 0 && dy > 0) { const l = Math.max(dx, dy)/Math.hypot(dx, dy)*1.0; return [.135 + w - c + dx*l, cy + Math.sign(y - cy)*(h - c + dy*l)]; } return [x, y]; };
    run(round(.150, .235, .135), .66); run(round(-.140, .265, .145), .72);
    this.letters = this.drops.slice();
    this.drips = [-.36, -.22, .16, .33].map((x, i) => this.drop({ x: cx0 + x*m, hx: cx0 + x*m, y: cy0 - .285*m, top: cy0 - .285*m, r: (.018 + .006*(i % 3))*m, seed: i*1.9 }));
    this.finger = this.drop({ r: 0 }); this.m = m;
  }
  press(x, y) { const m = this.m; this.letters.forEach(d => { const dx = d.x - x, dy = d.y - y, l = Math.hypot(dx, dy) + .05*m, f = Math.min(.55*m*m/l, 5*m)*(.75 + .5*Math.sin(d.seed*9)**2); d.vx += dx/l*f - dy*f*.4; d.vy += dy/l*f + dx*f*.4; d.loose = 1; }); }
  live(dt) {
    const { p, t, m } = this, v = Math.hypot(p.vx, p.vy);
    for (const d of this.letters) {
      d.loose = (d.loose ?? 0)*Math.exp(-dt*1.1);
      if (p.on) { const dx = d.x - p.x, dy = d.y - p.y, l = Math.hypot(dx, dy) + .01, g = ease(.23*m, .03*m, l); d.vx += (dx/l*g*17*m + p.vx*g*7)*dt; d.vy += (dy/l*g*17*m + p.vy*g*7)*dt; d.loose = Math.max(d.loose, g*clamp(v/m, 0, 1)*.8); }
      this.spring(d, d.hx + .008*m*Math.sin(t*1.3 + d.hy*8), d.hy + .008*m*Math.sin(t*1.1 + d.hx*7), mix(74, 9, d.loose), mix(6.2, 2.6, d.loose), dt);
    }
    for (const d of this.drips) { const k = (t*.16 + d.seed*.37) % 1, s = Math.sin(k*Math.PI); this.spring(d, d.hx, d.top - (.10*s*s + .02)*m, 60, 9, dt); if (p.on) { const dx = p.x - d.x, dy = p.y - d.y, g = ease(.4*m, .05*m, Math.hypot(dx, dy)); d.vx += dx*g*26*dt; d.vy += dy*g*26*dt; } }
    const f = this.finger; f.r = .030*m*p.glow; if (p.on) this.spring(f, p.x, p.y, 260, 24, dt);
  }
}

// Drops that circle a mark and swarm to the pointer; a press flings them away
class Orbit extends World {
  build() { const [x, y, , m] = this.place; this.m = m; for (let i = 0; i < 26; i++) { const k = (i*.618) % 1; this.drop({ seed: i*2.399, far: (.30 + .26*k)*m, turn: (.22 + .30*(1 - k))*(i % 5 ? 1 : -1), r: (.012 + .034*Math.pow((i*.382) % 1, 2))*m, x, y }); } }
  press(x, y) { this.ripple(x, y, 2.4); this.drops.forEach(d => { const dx = d.x - x, dy = d.y - y, l = Math.hypot(dx, dy) + .05*this.m, f = Math.min(.5*this.m*this.m/l, 3*this.m); d.vx += dx/l*f; d.vy += dy/l*f; }); }
  live(dt) {
    const { p, t, m } = this, [x, y] = this.place;
    this.drops.forEach((d, i) => {
      const w = d.seed + t*d.turn, near = p.on ? ease(1.1*m, .15*m, Math.hypot(p.x - d.x, p.y - d.y)) : 0, q = d.seed*3 + t*(1.2 + d.turn), o = (.05 + .11*((i*.618) % 1))*m;
      const hx = x + Math.cos(w)*d.far*.95, hy = y + Math.sin(w)*d.far*.78 + .03*m*Math.sin(t*.7 + d.seed);
      this.spring(d, mix(hx, p.x + Math.cos(q)*o, near), mix(hy, p.y + Math.sin(q)*o, near), mix(9, 34, near), mix(3, 4.6, near), dt);
    });
  }
}

// ---------- drawing
async function start({ canvas, scene, logo, bevel }, tell) {
  const gl = canvas.getContext('webgl2', { alpha: false, antialias: false, depth: false, powerPreference: 'high-performance', failIfMajorPerformanceCaveat: true });
  if (!gl || !(gl.getExtension('EXT_color_buffer_float') || gl.getExtension('EXT_color_buffer_half_float'))) return tell('off');
  const info = gl.getExtension('WEBGL_debug_renderer_info');  // drawn by the processor: a still picture serves better
  if (/swiftshader|llvmpipe|software|basic render/i.test(gl.getParameter(info ? info.UNMASKED_RENDERER_WEBGL : gl.RENDERER))) return tell('off');
  gl.getExtension('EXT_float_blend'); gl.getExtension('OES_texture_float_linear');
  const program = (v, f, names) => {
    const g = gl.createProgram(); for (const [k, s] of [[gl.VERTEX_SHADER, v], [gl.FRAGMENT_SHADER, f]]) { const x = gl.createShader(k); gl.shaderSource(x, s); gl.compileShader(x); gl.attachShader(g, x); }
    ['q', 'drop', 'vel'].forEach((n, i) => gl.bindAttribLocation(g, i, n)); gl.linkProgram(g);
    if (!gl.getProgramParameter(g, gl.LINK_STATUS)) throw Error([...gl.getAttachedShaders(g)].map(s => gl.getShaderInfoLog(s)).join('') || gl.getProgramInfoLog(g));
    return { g, u: Object.fromEntries(names.map(n => [n, gl.getUniformLocation(g, n)])) };
  };
  const dropP = program(VS_DROP, FS_DROP, ['aspect']), poolP = program(VS_FULL, FS_POOL, ['wave', 'aspect', 'thick']);
  const metal = program(VS_FULL, FS_METAL, ['A', 'B', 'logo', 'bevel', 'box', 'text', 'mouse', 'ripple', 'aspect', 'time', 'px', 'lake', 'cell']);
  const texture = (filter, unit) => { const t = gl.createTexture(); gl.activeTexture(gl.TEXTURE0 + unit); gl.bindTexture(gl.TEXTURE_2D, t); for (const [k, v] of [[gl.TEXTURE_MIN_FILTER, filter], [gl.TEXTURE_MAG_FILTER, filter === gl.NEAREST ? filter : gl.LINEAR], [gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE], [gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE]]) gl.texParameteri(gl.TEXTURE_2D, k, v); return t; };
  const A = texture(gl.LINEAR, 0), B = texture(gl.LINEAR, 1), wave = texture(gl.NEAREST, 2); texture(gl.LINEAR_MIPMAP_LINEAR, 3); texture(gl.LINEAR_MIPMAP_LINEAR, 4);
  const fb = gl.createFramebuffer(), all = gl.createVertexArray(), quad = gl.createBuffer(), data = gl.createBuffer(), rows = new Float32Array(200*6);
  gl.bindVertexArray(all); gl.bindBuffer(gl.ARRAY_BUFFER, quad); gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW); gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
  gl.bindBuffer(gl.ARRAY_BUFFER, data); gl.bufferData(gl.ARRAY_BUFFER, rows.byteLength, gl.DYNAMIC_DRAW);
  for (const [i, n, o] of [[1, 4, 0], [2, 2, 16]]) { gl.enableVertexAttribArray(i); gl.vertexAttribPointer(i, n, gl.FLOAT, false, 24, o); gl.vertexAttribDivisor(i, 1); }
  if (logo) for (const [unit, url] of [[3, logo], [4, bevel]]) {
    const img = await createImageBitmap(await (await fetch(url)).blob(), { premultiplyAlpha: unit === 3 ? 'premultiply' : 'none', colorSpaceConversion: 'none' });
    gl.activeTexture(gl.TEXTURE0 + unit); gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, false); gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, img); gl.generateMipmap(gl.TEXTURE_2D); img.close?.();
  }

  const world = new { lake: Lake, zero: Zero, orbit: Orbit }[scene]();
  let w = 0, h = 0, fw = 0, fh = 0, css = null, scale = 1, box = [0, 0, 0, 0], text = [-9, -9, 0, 0], running = false, last = 0, frame = 0, shown = false, slow = 0, dead = false;
  const size = () => {
    const full = css.w*css.h*css.dpr*css.dpr, k = css.dpr*Math.min(1, Math.sqrt(2.1e6/full))*scale;
    w = canvas.width = Math.max(2, Math.round(css.w*k)); h = canvas.height = Math.max(2, Math.round(css.h*k)); fw = Math.ceil(w*.6); fh = Math.ceil(h*.6);
    [A, B].forEach((t, i) => { gl.activeTexture(gl.TEXTURE0 + i); gl.bindTexture(gl.TEXTURE_2D, t); gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA16F, fw, fh, 0, gl.RGBA, gl.HALF_FLOAT, null); });
    gl.bindFramebuffer(gl.FRAMEBUFFER, fb); [A, B].forEach((t, i) => gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0 + i, gl.TEXTURE_2D, t, 0)); gl.drawBuffers([gl.COLOR_ATTACHMENT0, gl.COLOR_ATTACHMENT1]);
    const place = r => r ? [(r.x + r.w/2)/css.h, 1 - (r.y + r.h/2)/css.h, r.w/css.h, r.h/css.h] : null;
    box = place(css.spot) ?? [0, 0, 0, 0]; const t = place(css.text); text = t ? [t[0], t[1], t[2]/2, t[3]/2] : [-9, -9, 0, 0];
    const fresh = !world.drops.length; world.size(css.w/css.h, scene === 'lake' ? null : box); if (fresh || !shown) for (let i = 0; i < 700; i++) world.step(1/90);
  };
  const draw = () => {
    const a = w/h; let n = 0;
    for (const d of world.drops) if (d.r > .002) { rows.set([d.x, d.y, d.r, 0, d.vx, d.vy], n*6); if (++n === 200) break; }
    gl.bindVertexArray(all); gl.bindBuffer(gl.ARRAY_BUFFER, data); gl.bufferSubData(gl.ARRAY_BUFFER, 0, rows, 0, n*6);
    gl.bindFramebuffer(gl.FRAMEBUFFER, fb); gl.viewport(0, 0, fw, fh); gl.clearColor(0, 0, 0, 0); gl.clear(gl.COLOR_BUFFER_BIT); gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE);
    if (world.line) {
      gl.activeTexture(gl.TEXTURE2); gl.bindTexture(gl.TEXTURE_2D, wave); gl.texImage2D(gl.TEXTURE_2D, 0, gl.R32F, 160, 1, 0, gl.RED, gl.FLOAT, world.line);
      gl.useProgram(poolP.g); gl.uniform1i(poolP.u.wave, 2); gl.uniform1f(poolP.u.aspect, a); gl.uniform1f(poolP.u.thick, world.thick); gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    }
    gl.useProgram(dropP.g); gl.uniform1f(dropP.u.aspect, a); gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, 4, n);
    gl.disable(gl.BLEND); gl.bindFramebuffer(gl.FRAMEBUFFER, null); gl.viewport(0, 0, w, h);
    const u = metal.u, p = world.p, r = new Float32Array(32); world.ripples.forEach((x, i) => r.set(x, i*4));
    gl.useProgram(metal.g); ['A', 'B'].forEach((k, i) => gl.uniform1i(u[k], i)); gl.uniform1i(u.logo, 3); gl.uniform1i(u.bevel, 4);
    gl.uniform4fv(u.box, logo ? box : [0, 0, 0, 0]); gl.uniform4fv(u.text, text); gl.uniform4f(u.mouse, p.x, p.y, p.glow, 0); gl.uniform4fv(u.ripple, r);
    gl.uniform1f(u.aspect, a); gl.uniform1f(u.time, world.t); gl.uniform1f(u.px, 1/h); gl.uniform1f(u.lake, world.line ? 1 : 0); gl.uniform2f(u.cell, 1/fw, 1/fh); gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    if (!shown) { shown = true; tell('on'); }
  };
  const tick = now => {
    frame = 0; if (!running || dead) return;
    frame = requestAnimationFrame(tick);
    const gap = now - last; if (gap < 6.5) return;       // more than about 120 pictures a second is wasted heat
    last = now;
    if (gap < 250) {                                     // too slow here: fewer pixels first, a still picture in the end
      slow = gap > 24 ? slow + 1 : Math.max(0, slow - .5);
      if (slow > 25) { slow = 0; if (scale > .5) { scale *= .75; size(); } else if (gap > 40) { dead = true; return tell('off'); } }
    }
    const dt = Math.min(gap, 50)/1000, n = Math.ceil(dt*125); for (let i = 0; i < n; i++) world.step(dt/n);
    draw();
  };
  canvas.addEventListener('webglcontextlost', e => { e.preventDefault(); dead = true; tell('off'); });
  return m => {
    if (m.size) { css = m.size; size(); if (!running) draw(); }
    if (m.pointer && running) world.move(m.pointer[0]/css.h, 1 - m.pointer[1]/css.h);
    if (m.press && running) world.press(m.press[0]/css.h, 1 - m.press[1]/css.h);
    if (m.leave) world.leave();
    if ('run' in m) { running = m.run && !dead; if (running && !frame) { last = performance.now(); frame = requestAnimationFrame(tick); } }
  };
}

let wait = [], hear = null;
onmessage = async ({ data }) => {
  if (!data.canvas) return hear ? hear(data) : wait.push(data);
  try { hear = await start(data, x => postMessage(x)) ?? (() => {}); wait.forEach(hear); } catch (e) { console.error(e); postMessage('off'); }
};
