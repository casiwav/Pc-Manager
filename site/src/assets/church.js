// The church behind the page: a gothic nave of black stone and chrome standing in mercury, drawn live with WebGL2 in a worker.
// Shapes, light and the reflection map are made in Blender (site/art). The page sends the scroll position in "stops"
// (one per section), the pointer, and where on the screen each chrome piece belongs.
const VERSION = '#version 300 es\nprecision highp float; precision highp int;\n';
const BAY = 6, BAYS = 13, END = BAY*BAYS;

const SHARED = `
uniform sampler2D env; uniform vec3 eye, tint, lights; uniform float time;
const float PI = 3.14159265;
vec3 room(vec3 P, vec3 R, float rough) {              // the reflection map, seen from P instead of from the middle of the nave
  vec3 a = vec3(P.x, P.y - 2.3, 0.), s = (vec3(6.4, R.y > 0. ? 13.6 : 18.2, 32.) - a*sign(R))/max(abs(R), 1e-4);
  vec3 d = normalize(a + R*min(s.x, min(s.y, s.z)));
  vec2 g = vec2(length(dFdx(d)), length(dFdy(d))); float lod = max(rough*7., log2(max(g.x, g.y)*326. + 1e-5) - .4);
  float c = textureLod(env, vec2(atan(d.x, -d.z)/(2.*PI) + .5, .5 - asin(clamp(d.y, -1., 1.))/PI), clamp(lod, 0., 8.)).r; c *= c;
  return c/(1.003 - c)*mix(vec3(.90, .96, 1.05), vec3(1.), .4)*tint;
}
vec3 mist(vec3 col, vec3 P) {                         // air: hides the far bays and glows towards the end window
  vec3 v = P - eye; float l = length(v), f = 1. - exp(-l*.015); v /= l;
  float to = pow(max(dot(v, normalize(vec3(0., 9.5, -${END}.) - eye)), 0.), 24.);
  return mix(col, tint*vec3(.022, .026, .032)*(1. + 5.*to*lights.z), f);
}`;

const SOLID_VS = `
layout(location=0) in vec4 a; layout(location=1) in vec4 b; layout(location=2) in vec2 c;
uniform mat4 vp, model; uniform vec4 fit; uniform float flip, turn; uniform int kind;    // kind 0: bays, 1: end wall, 2: a chrome piece
out vec3 P, N; out vec2 uv; out float shade; flat out float mat; flat out float side; flat out float bay;
void main() {
  vec3 p = a.xyz*fit.w + fit.xyz, n = b.xyz; mat = floor(b.w*127. + .5); uv = kind < 2 ? vec2(c.x, 1. - c.y) : c; shade = a.w; side = 1.; bay = 0.;
  if (kind == 0) { side = float(1 - 2*(gl_InstanceID & 1)); bay = float(gl_InstanceID >> 1); p.x *= side; n.x *= side; p.z -= bay*${BAY}.; }
  else if (kind == 1) p.z -= ${END}.;
  else { if (mat == 3.) { float s = sin(turn), k = cos(turn); p.xy = mat2(k, s, -s, k)*p.xy; n.xy = mat2(k, s, -s, k)*n.xy; } p = (model*vec4(p, 1.)).xyz; n = mat3(model)*n; }
  P = p; N = n; p.y *= flip; gl_Position = vp*vec4(p, 1.);
}`;

const SOLID_FS = `${SHARED}
in vec3 P, N; in vec2 uv; in float shade; flat in float mat; flat in float side; flat in float bay; out vec4 o;
uniform sampler2D light; uniform int kind; uniform float flip; uniform vec3 panes[7]; uniform float ghost;
float lamp(vec3 r, vec3 at, vec2 half_) {             // tall soft lights beside the visitor, so chrome facing the camera has something bright to show
  vec3 z = normalize(at), x = normalize(cross(vec3(0., 1., 0.), z)), y = cross(z, x); float k = dot(r, z); vec2 q = vec2(dot(r, x), dot(r, y))/max(k, 1e-3); q.x = abs(q.x)/half_.x; q.y /= half_.y;
  float top = 1. - .55*pow(clamp(q.x, 0., 1.), 1.6), w = .05 + fwidth(q.y); return k < 0. ? 0. : smoothstep(1. + .05, 1. - .05, q.x)*smoothstep(-1. - w, -1. + w, q.y)*smoothstep(top + w, top - w, q.y);
}
void main() {
  if (flip < 0. && P.y < 0.) discard;
  bool glass = kind == 2 && mat == 2., clear = glass && uv.x > .52;
  if (clear != (ghost > 0.)) discard;
  vec3 n = normalize(N), v = normalize(P - eye), col; if (dot(n, v) > 0.) n = -n; vec3 r = reflect(v, n); float f = pow(1. - max(-dot(n, v), 0.), 5.);
  if (kind < 2) {
    vec3 l = texture(light, uv).rgb; l = l*l*4.; if (side < 0.) l = l.yxz;
    float far = kind == 0 ? min(pow(4.5/(${BAYS}. - bay - .4), 1.6), 6.) : .55; float e = dot(l, lights*vec3(1., 1., far));
    float open = clamp(e*2.2 + .04, 0., 1.);
    if (mat < .5) col = e*vec3(.105, .109, .116)*tint + room(P, r, .34)*(.035 + .5*f)*open;
    else col = room(P, r, .05)*(.30 + .62*open)*mix(.55, 1., open);
  } else if (glass) {
    if (clear) { float a = .10 + .8*f; o = vec4(room(P, r, 0.)*(.12 + .9*f)*shade, a*.5); return; }
    float i = uv.x*16.; vec3 g = i > 6.9 ? tint : mix(panes[int(i)], panes[int(i + .5) % 7], .5);
    float d = length(fract(P.xy*7.) - .5); col = g*g*(1.5 + .7*sin(P.y*9. + P.x*7. + time*.6))*(.75 + .5*d) + room(P, r, .02)*.10;
  } else {
    float ao = mix(.18, 1., shade*shade); float m = mat < .5 ? 0. : 1.;
    float lit = lamp(r, vec3(-.95, .42, 1.), vec2(.34, .95))*.78 + lamp(r, vec3(1.25, .30, .75), vec2(.16, .9))*.6 + lamp(r, vec3(.1, 1.5, .55), vec2(.8, .3))*.45 + .10*smoothstep(-.4, 1., r.z);
    col = mix(room(P, r, .22)*(.06 + .5*f) + lit*.045*tint, room(P, r, .012)*mix(.92, 1., f) + lit*tint*vec3(.92, .97, 1.04), m)*ao;
    col += room(P, n, .9)*mix(.03, .015, m)*ao;
  }
  o = vec4(mist(col, P), 1.);
}`;

const GLASS_VS = `
layout(location=0) in vec3 p; uniform mat4 vp; uniform float flip; out vec3 P; flat out float side;
void main() { int i = gl_InstanceID; vec3 q = p; side = 0.; if (i < ${2*BAYS}) { side = float(1 - 2*(i & 1)); q.x *= side; q.z -= float(i >> 1)*${BAY}.; if (abs(p.x) < 4.) q = vec3(0., -99., 0.); }
  else { if (abs(p.x) > 4.) q = vec3(0., -99., 0.); else q.z = -${END}. - .18; } P = q; q.y *= flip; gl_Position = vp*vec4(q, 1.); }`;
const GLASS_FS = `${SHARED}
in vec3 P; flat in float side; out vec4 o;
float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7)))*43758.5453); }
void main() {                                          // leaded panes, a little different from each other
  vec2 q = side == 0. ? P.xy*vec2(3.2) : P.zy*vec2(2.6, 1.7), d = vec2(q.x + q.y, q.x - q.y), c = floor(d), e = abs(fract(d) - .5), w = fwidth(d);
  float lead = smoothstep(.5, .5 - .05 - max(w.x, w.y)*.7, max(e.x, e.y)), fine = clamp(1.6 - max(w.x, w.y)*2., 0., 1.);
  float pane = mix(.72, (.45 + .55*hash(c + side*7.))*lead, fine)*(.82 + .18*sin(time*.35 + hash(c)*40.));
  float s = side == 0. ? 3.6*lights.z : side > 0. ? 2.3*lights.x : 2.3*lights.y;
  o = vec4(mist(tint*vec3(.88, .95, 1.06)*pane*s, P), 1.);
}`;

const FLOOR_VS = `layout(location=0) in vec2 p; uniform mat4 vp; out vec3 P; void main() { P = vec3(p.x*9., 0., -p.y*${END + 4}. + 6.); gl_Position = vp*vec4(P, 1.); }`;
const FLOOR_FS = `${SHARED}
in vec3 P; out vec4 o; uniform sampler2D mirror, wave; uniform vec2 screen; uniform vec3 right, ahead; uniform float tall;
void main() {
  float l = distance(P, eye), k = 1./(1. + l*.10); vec2 q = P.xz/16., t = vec2(1./256., 0.);
  float hx = texture(wave, q + t.xy).r - texture(wave, q - t.xy).r, hz = texture(wave, q + t.yx).r - texture(wave, q - t.yx).r;
  vec2 g = vec2(hx, hz)*3.6; vec2 s = P.xz;
  g += k*.020*(cos(s.x*1.7 + s.y*.6 + time*.7)*vec2(1.7, .6) + cos(-s.x*.9 + s.y*2.1 - time*.9)*vec2(-.9, 2.1)) + k*k*.012*(cos(s.x*4.1 - s.y*3.3 + time*1.6)*vec2(4.1, -3.3) + cos(s.x*2.9 + s.y*5.2 - time*1.9)*vec2(2.9, 5.2))*.6;
  vec3 n = normalize(vec3(-g.x, 1., -g.y)), v = normalize(P - eye), r = reflect(v, n);
  vec2 off = vec2(dot(n, right), dot(n, ahead))*vec2(.42, .6)*vec2(1./tall, 1.)*(.25 + .75*k);
  vec2 u = gl_FragCoord.xy/screen + off; vec3 col = texture(mirror, clamp(u, .002, .998)).rgb;
  float bent = clamp(length(n.xz)*2.4 - .12, 0., 1.); r.y = abs(r.y); col = mix(col, room(P, r, .02), bent*.75);
  col *= mix(vec3(.80, .83, .87), vec3(1.), pow(1. - max(-v.y, 0.), 4.));
  o = vec4(mist(col, P), 1.);
}`;

const LOGO_VS = `layout(location=0) in vec2 p; uniform mat4 vp; uniform vec4 at; uniform vec2 size; uniform float flip; out vec2 k; void main() { k = p; vec3 q = at.xyz + vec3((p - .5)*size, 0.); q.y *= flip; gl_Position = vp*vec4(q, 1.); }`;
const LOGO_FS = `in vec2 k; out vec4 o; uniform sampler2D logo; uniform float show; void main() { vec4 c = texture(logo, vec2(k.x, 1. - k.y)); o = vec4(c.rgb*1.15, c.a)*show; }`;

const BEAD_VS = `
layout(location=0) in vec3 p; layout(location=3) in vec4 at; layout(location=4) in vec4 move; uniform mat4 vp; uniform float flip, time; out vec3 P, N;
void main() { float s = length(move.xyz), k = min(s*.16, .6); vec3 d = s > .001 ? move.xyz/s : vec3(0., 1., 0.); float w = 1. + .10*sin(dot(p, vec3(3.1, 2.3, 1.7)) + time*2.6 + move.w*9.);
  vec3 q = p*w; q += d*dot(q, d)*k - (q - d*dot(q, d))*k*.35; N = normalize(p - d*dot(p, d)*k*.8); P = at.xyz + q*at.w; q = P; q.y *= flip; gl_Position = vp*vec4(q, 1.); }`;
const BEAD_FS = `${SHARED} in vec3 P, N; out vec4 o; uniform float flip; void main() { if (flip < 0. && P.y < 0.) discard; vec3 n = normalize(N), v = normalize(P - eye); o = vec4(mist(room(P, reflect(v, n), .12)*1.1, P), 1.); }`;

const SHAFT_VS = `
layout(location=0) in vec2 p; uniform mat4 vp; out vec2 k; out vec3 P; flat out float seed; flat out float power; uniform vec3 lights;
void main() { int i = gl_InstanceID; float bay = float(i/6), s = float((i%6)/2), side = float(1 - 2*(i & 1)); k = p; seed = bay*3.7 + s*1.3 + side; power = side > 0. ? lights.x : lights.y;
  vec3 a = vec3(4.3, 10.9 + p.x*3.1, -(1.5 + s*1.5) - bay*${BAY}.); a += vec3(-.60, -.80, .06 - .05*s)*p.y*15.5; a.x *= side; P = a; gl_Position = vp*vec4(a, 1.); }`;
const SHAFT_FS = `in vec2 k; in vec3 P; flat in float seed; flat in float power; out vec4 o; uniform float time; uniform vec3 tint, eye;
void main() { if (P.y < 0.) discard; float e = smoothstep(0., .28, k.x)*smoothstep(1., .72, k.x), n = .62 + .38*sin(k.x*11. + seed*5. + time*.13 + sin(k.y*3. - time*.21 + seed)*1.4);
  float near = smoothstep(2., 9., distance(P, eye)); o = vec4(tint*vec3(.80, .90, 1.)*e*n*near*power*.040*exp(-k.y*1.5)*smoothstep(0., .06, k.y)*exp(-distance(P, eye)*.018), 0.); }`;

const DUST_VS = `uniform mat4 vp; uniform vec3 eye; uniform float time, dot; out float a; float h(float n) { return fract(sin(n*91.17)*4375.85); }
void main() { float i = float(gl_VertexID); vec3 s = vec3(h(i), h(i + .31), h(i + .77)), p = vec3((s.x - .5)*9. + .3*sin(time*.21 + i), mod(s.y*9. + time*.045*(s.x - .3), 9.), 0.); p.z = eye.z - 1. - mod(s.z*22. - eye.z, 22.);
  gl_Position = vp*vec4(p, 1.); gl_PointSize = clamp(dot*(1. + 2.*s.x*s.x)/gl_Position.w, 1., 9.); a = (.25 + .75*sin(time*(.3 + s.y) + i)*.5 + .3)*smoothstep(22., 14., eye.z - p.z)*smoothstep(1., 3., eye.z - p.z); }`;
const DUST_FS = `in float a; out vec4 o; uniform vec3 tint; void main() { float d = length(gl_PointCoord - .5)*2.; o = vec4(tint*vec3(.8, .9, 1.)*.16*a*smoothstep(1., .1, d), 0.); }`;

const FULL_VS = `const vec2 q[3] = vec2[3](vec2(-1., -1.), vec2(3., -1.), vec2(-1., 3.)); out vec2 k; void main() { vec2 p = q[gl_VertexID]; k = p*.5 + .5; gl_Position = vec4(p, 0., 1.); }`;
const WAVE_FS = `in vec2 k; out vec4 o; uniform sampler2D from; uniform vec4 hits[8];   // height, speed; the pool repeats every 16 m
void main() { vec2 t = vec2(1./256., 0.), s = texture(from, k).rg; float n = texture(from, k + t.xy).r + texture(from, k - t.xy).r + texture(from, k + t.yx).r + texture(from, k - t.yx).r, d = texture(from, k + t.xx).r + texture(from, k - t.xx).r + texture(from, k + vec2(t.x, -t.x)).r + texture(from, k + vec2(-t.x, t.x)).r;
  s.g += (n*.2 + d*.05 - s.r)*.55; s.g *= .987; s.r = (s.r + s.g)*.9985;
  for (int i = 0; i < 8; i++) if (hits[i].w != 0.) { vec2 e = fract(k - hits[i].xy/16. + .5) - .5; float r = length(e)*16./hits[i].z; s.r += hits[i].w*exp(-r*r*2.)*(1. - r*r*1.0); }
  o = vec4(clamp(s, -.5, .5), 0., 1.); }`;
const GLOW_FS = `in vec2 k; out vec4 o; uniform sampler2D from; uniform vec2 way; uniform float cut;
void main() { vec3 c = vec3(0.); float s = 0.; for (int i = -5; i <= 5; i++) { float w = exp(-float(i*i)/9.); vec3 x = texture(from, k + way*float(i)).rgb; if (cut > 0.) x = min(max(x - cut, 0.), 4.); c += x*w; s += w; } o = vec4(c/s, 1.); }`;
const LAST_FS = `in vec2 k; out vec4 o; uniform sampler2D from, glow; uniform float time, dim, tall; float h(vec2 p) { return fract(sin(dot(p, vec2(12.9898, 78.233)) + time)*43758.5453); }
void main() { vec3 c = texture(from, k).rgb + texture(glow, k).rgb*.24; vec2 e = (k - .5)*vec2(min(tall, 1.5), 1.); c *= (1. - .62*smoothstep(.25, 1.0, length(e)))*dim*1.12;
  c = clamp(c*(2.51*c + .03)/(c*(2.43*c + .59) + .14), 0., 1.); o = vec4(pow(c, vec3(1./2.2)) + (h(gl_FragCoord.xy) - .5)/200., 1.); }`;

// ---------------------------------------------------------------- numbers
const clamp = (x, a = 0, b = 1) => Math.min(b, Math.max(a, x)), mix = (a, b, t) => a + (b - a)*t, ease = (a, b, x) => { const t = clamp((x - a)/(b - a)); return t*t*(3 - 2*t); };
const times = (a, b) => { const o = new Float32Array(16); for (let c = 0; c < 4; c++) for (let r = 0; r < 4; r++) { let s = 0; for (let k = 0; k < 4; k++) s += a[k*4 + r]*b[c*4 + k]; o[c*4 + r] = s; } return o; };
const PIECES = ['shield', 'disk', 'arrows', 'fan', 'rose', 'hourglass'];
const PANES = [[.95, .97, 1], [.06, .73, .51], [.94, .27, .27], [.23, .51, .96], [.96, .62, .04], [.55, .36, .96], [.22, .74, .97]];

// where the camera stands at each stop: x, height, distance into the nave, turn, tilt
const POSES = { hero: [0, 1.75, 2.5, 0, .125], app: [0, 2.1, 9, 0, .16], shield: [.25, 1.7, 16, .05, .06], disk: [-.25, 1.7, 24, -.05, .06], arrows: [.25, 1.7, 32, .05, .06], fan: [-.25, 1.7, 40, -.05, .06], rose: [.25, 1.8, 48, .04, .08],
  zero: [0, 2.0, 55, 0, .10], hourglass: [-.2, 1.7, 60, -.04, .05], end: [0, 1.9, 67, 0, .36] };

function camera(pose, aspect) {
  const [x, y, d, yaw, pitch] = pose, fov = aspect > 1 ? .90 : 1.16, f = 1/Math.tan(fov/2), n = .08, r = 140, cy = Math.cos(yaw), sy = Math.sin(yaw), cp = Math.cos(pitch), sp = Math.sin(pitch), z = -d;
  const R = [cy, 0, sy], F = [sy*cp, sp, -cy*cp], U = [-sy*sp, cp, cy*sp], dot = a => -(a[0]*x + a[1]*y + a[2]*z), B = F.map(v => -v);
  const view = new Float32Array([R[0], U[0], B[0], 0, R[1], U[1], B[1], 0, R[2], U[2], B[2], 0, dot(R), dot(U), dot(B), 1]);
  const project = new Float32Array([f/aspect, 0, 0, 0, 0, f, 0, 0, 0, 0, -(r + n)/(r - n), -1, 0, 0, -2*r*n/(r - n), 0]);
  const c = { eye: [x, y, z], R, U, F, f, aspect, vp: times(project, view) };
  c.ray = (u, v) => { const a = (2*u - 1)*aspect/f, b = (1 - 2*v)/f; return [0, 1, 2].map(i => F[i] + R[i]*a + U[i]*b); };   // u, v: 0 to 1 from the top left; length 1 along the view
  c.at = (u, v, depth) => { const q = c.ray(u, v); return [0, 1, 2].map(i => c.eye[i] + q[i]*depth); };
  return c;
}

async function start({ canvas, files }, tell) {
  const gl = canvas.getContext('webgl2', { alpha: false, antialias: false, depth: false, powerPreference: 'high-performance', failIfMajorPerformanceCaveat: true });
  if (!gl || !gl.getExtension('EXT_color_buffer_float') && !gl.getExtension('EXT_color_buffer_half_float')) return tell('off');
  const info = gl.getExtension('WEBGL_debug_renderer_info');
  if (/swiftshader|llvmpipe|software|basic render/i.test(gl.getParameter(info ? info.UNMASKED_RENDERER_WEBGL : gl.RENDERER))) return tell('off');
  gl.getExtension('OES_texture_float_linear');
  const compile = (vs, fs) => { const g = gl.createProgram(); for (const [t, s] of [[gl.VERTEX_SHADER, vs], [gl.FRAGMENT_SHADER, fs]]) { const h = gl.createShader(t); gl.shaderSource(h, VERSION + s); gl.compileShader(h); gl.attachShader(g, h); } gl.linkProgram(g); return { g }; };
  const programs = { solid: compile(SOLID_VS, SOLID_FS), glass: compile(GLASS_VS, GLASS_FS), floor: compile(FLOOR_VS, FLOOR_FS), logo: compile(LOGO_VS, LOGO_FS), bead: compile(BEAD_VS, BEAD_FS), shaft: compile(SHAFT_VS, SHAFT_FS), dust: compile(DUST_VS, DUST_FS), wave: compile(FULL_VS, WAVE_FS), glow: compile(FULL_VS, GLOW_FS), last: compile(FULL_VS, LAST_FS) };
  // compiled side by side by the driver; waiting politely keeps the browser responsive
  const side = gl.getExtension('KHR_parallel_shader_compile'); if (side) for (const p of Object.values(programs)) while (!gl.getProgramParameter(p.g, side.COMPLETION_STATUS_KHR)) await new Promise(r => setTimeout(r, 12));
  for (const p of Object.values(programs)) {
    if (!gl.getProgramParameter(p.g, gl.LINK_STATUS)) throw new Error(gl.getAttachedShaders(p.g).map(s => gl.getShaderInfoLog(s)).join('\n') + gl.getProgramInfoLog(p.g));
    p.u = {}; for (let i = 0; i < gl.getProgramParameter(p.g, gl.ACTIVE_UNIFORMS); i++) { const n = gl.getActiveUniform(p.g, i).name; p.u[n.replace('[0]', '')] = gl.getUniformLocation(p.g, n); }
  }

  // ---- files
  const load = async url => { const r = await fetch(url); if (!r.ok) throw new Error(url); return r; };
  const picture = async url => createImageBitmap(await (await load(url)).blob(), { premultiplyAlpha: 'none', colorSpaceConversion: 'none' });
  const meshes = async url => {                          // one gzip file: names and sizes first, then the meshes made by art/bake.py
    const data = await new Response((await load(url)).body.pipeThrough(new DecompressionStream('gzip'))).arrayBuffer(), n = new Uint32Array(data, 0, 1)[0], list = JSON.parse(new TextDecoder().decode(new Uint8Array(data, 4, n))), out = {}; let at = 4 + n;
    for (const [name, size] of list) {
      const [corners, count, wide] = new Uint32Array(data, at, 4), fit = new Float32Array(data.slice(at + 16, at + 32)), vao = gl.createVertexArray(); gl.bindVertexArray(vao);
      gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer()); gl.bufferData(gl.ARRAY_BUFFER, new Uint8Array(data, at + 32, corners*16), gl.STATIC_DRAW); gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, gl.createBuffer()); gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, new Uint8Array(data, at + 32 + corners*16, count*wide), gl.STATIC_DRAW);
      [[0, 4, gl.SHORT, 0], [1, 4, gl.BYTE, 8], [2, 2, gl.UNSIGNED_SHORT, 12]].forEach(([i, k, t, o]) => { gl.enableVertexAttribArray(i); gl.vertexAttribPointer(i, k, t, true, 16, o); });
      out[name] = { vao, count, fit, type: wide === 2 ? gl.UNSIGNED_SHORT : gl.UNSIGNED_INT }; at += size;
    }
    return out;
  };
  const texture = (min, mag, wrap) => { const t = gl.createTexture(); gl.bindTexture(gl.TEXTURE_2D, t); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, min); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, mag); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, wrap); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, wrap); return t; };
  const mipped = () => texture(gl.LINEAR_MIPMAP_LINEAR, gl.LINEAR, gl.CLAMP_TO_EDGE);
  const [nave, room, bayLight, endLight, sign] = await Promise.all([meshes(files.nave), picture(files.env), picture(files.bay), picture(files.end), picture(files.logo)]);
  const grey = (image, wrap) => { const t = mipped(); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, wrap); gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, gl.RGBA, gl.UNSIGNED_BYTE, image); gl.generateMipmap(gl.TEXTURE_2D); return t; };
  const envT = grey(room, gl.REPEAT), logoT = mipped(); gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, true); gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, gl.RGBA, gl.UNSIGNED_BYTE, sign); gl.generateMipmap(gl.TEXTURE_2D); gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, false);
  const layered = image => {                             // three grey pictures under each other become red, green and blue
    const s = image.width, c = new OffscreenCanvas(s, s*3), x = c.getContext('2d', { willReadFrequently: true }); x.drawImage(image, 0, 0); const d = x.getImageData(0, 0, s, s*3).data, o = new Uint8Array(s*s*4); for (let i = 0, n = s*s*4; i < n; i += 4) { o[i] = d[i]; o[i + 1] = d[i + n]; o[i + 2] = d[i + 2*n]; o[i + 3] = 255; }
    const t = mipped(); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAX_LEVEL, 3); gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, s, s, 0, gl.RGBA, gl.UNSIGNED_BYTE, o); gl.generateMipmap(gl.TEXTURE_2D); return t;
  };
  const lightT = { bay: layered(bayLight), end: layered(endLight) }; let pieces = null;
  meshes(files.relics).then(m => { pieces = m; if (!running) wake(); }).catch(e => { console.error(e); tell('off'); });

  // ---- small shapes
  const shape = (data, size) => { const v = gl.createVertexArray(); gl.bindVertexArray(v); gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer()); gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(data), gl.STATIC_DRAW); gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, size, gl.FLOAT, false, 0, 0); return v; };
  const quad = shape([0, 0, 1, 0, 0, 1, 1, 1], 2), pool = shape([-1, 0, 1, 0, -1, 1, 1, 1], 2), none = gl.createVertexArray();
  const pane = (x, z0, z1, y0, y1) => [x, y0, z0, x, y1, z0, x, y0, z1, x, y0, z1, x, y1, z0, x, y1, z1], windows = shape([...pane(4.86, -.9, -5.1, 10.5, 15.2), ...pane(8.72, -.8, -5.2, 1.7, 8.1), -3.8, 1.3, 0, 3.8, 1.3, 0, -3.8, 14, 0, -3.8, 14, 0, 3.8, 1.3, 0, 3.8, 14, 0], 3);
  const ball = (() => { const v = [], a = 20, b = 14, p = (i, j) => { const t = i/a*2*Math.PI, f = j/b*Math.PI; return [Math.sin(f)*Math.cos(t), Math.cos(f), Math.sin(f)*Math.sin(t)]; }; for (let i = 0; i < a; i++) for (let j = 0; j < b; j++) v.push(...p(i, j), ...p(i + 1, j), ...p(i, j + 1), ...p(i, j + 1), ...p(i + 1, j), ...p(i + 1, j + 1)); return { vao: shape(v, 3), count: v.length/3 }; })();
  const PER = 11, beads = PIECES.map((_, i) => Array.from({ length: PER }, (_, k) => ({ a: k*2.4 + i, r: 1.02 + .42*((k*.618) % 1), tilt: .5*Math.sin(k*1.9 + i), s: .022 + .055*Math.pow((k*.37 + i*.21) % 1, 2.2), x: 0, y: 0, z: 0, vx: 0, vy: 0, vz: 0, new: true })));
  const beadData = new Float32Array(PER*8), beadBuffer = gl.createBuffer(); gl.bindVertexArray(ball.vao); gl.bindBuffer(gl.ARRAY_BUFFER, beadBuffer); gl.bufferData(gl.ARRAY_BUFFER, beadData.byteLength, gl.DYNAMIC_DRAW); [3, 4].forEach((i, k) => { gl.enableVertexAttribArray(i); gl.vertexAttribPointer(i, 4, gl.FLOAT, false, 32, k*16); gl.vertexAttribDivisor(i, 1); });

  // ---- surfaces to draw on
  const surface = (w, h, format, wrap = gl.CLAMP_TO_EDGE, depth = false) => { const t = texture(gl.LINEAR, gl.LINEAR, wrap); gl.texStorage2D(gl.TEXTURE_2D, 1, format, w, h); const f = gl.createFramebuffer(); gl.bindFramebuffer(gl.FRAMEBUFFER, f); gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, t, 0); let d; if (depth) { d = gl.createRenderbuffer(); gl.bindRenderbuffer(gl.RENDERBUFFER, d); gl.renderbufferStorage(gl.RENDERBUFFER, gl.DEPTH_COMPONENT24, w, h); gl.framebufferRenderbuffer(gl.FRAMEBUFFER, gl.DEPTH_ATTACHMENT, gl.RENDERBUFFER, d); } return { t, f, w, h, free() { gl.deleteTexture(t); gl.deleteFramebuffer(f); if (d) gl.deleteRenderbuffer(d); } }; };
  let pond = [surface(256, 256, gl.RG16F, gl.REPEAT), surface(256, 256, gl.RG16F, gl.REPEAT)]; for (const p of pond) { gl.bindFramebuffer(gl.FRAMEBUFFER, p.f); gl.clearColor(0, 0, 0, 1); gl.clear(gl.COLOR_BUFFER_BIT); }
  let s = {}, samples = Math.min(4, gl.getParameter(gl.MAX_SAMPLES)), scale = 1, css = null, w = 0, h = 0, cams = [], places = [], sign0 = null;
  const size = () => {
    if (!css || !css.w) return; const k = css.dpr*scale, limit = Math.min(1, Math.sqrt(3.4e6/(css.w*css.h*k*k))); w = canvas.width = Math.max(2, Math.round(css.w*k*limit)); h = canvas.height = Math.max(2, Math.round(css.h*k*limit));
    for (const x of Object.values(s)) x.free?.(); if (s.color) { gl.deleteRenderbuffer(s.color); gl.deleteRenderbuffer(s.depth); gl.deleteFramebuffer(s.multi); }
    const hw = Math.ceil(w*.6), hh = Math.ceil(h*.6), q = 4; s = { flat: surface(w, h, gl.RGBA16F), mirror: surface(hw, hh, gl.RGBA16F, gl.CLAMP_TO_EDGE, true), g1: surface(Math.ceil(w/q), Math.ceil(h/q), gl.RGBA16F), g2: surface(Math.ceil(w/q), Math.ceil(h/q), gl.RGBA16F) };
    s.multi = gl.createFramebuffer(); gl.bindFramebuffer(gl.FRAMEBUFFER, s.multi); for (const [name, format, at] of [['color', gl.RGBA16F, gl.COLOR_ATTACHMENT0], ['depth', gl.DEPTH_COMPONENT24, gl.DEPTH_ATTACHMENT]]) { s[name] = gl.createRenderbuffer(); gl.bindRenderbuffer(gl.RENDERBUFFER, s[name]); gl.renderbufferStorageMultisample(gl.RENDERBUFFER, scale < .8 ? Math.min(2, samples) : samples, format, w, h); gl.framebufferRenderbuffer(gl.FRAMEBUFFER, at, gl.RENDERBUFFER, s[name]); }
    // each piece hangs where its section leaves room for it, seen from that section's stop
    const a = w/h; cams = css.stops.map(x => camera(POSES[x.name], a));
    places = css.stops.map((x, i) => { const n = PIECES.indexOf(x.name); if (n < 0 || !x.spot) return null; const depth = 4.6, b = x.spot, p = cams[i].at((b.x + b.w/2)/css.w, (b.y + b.h/2)/css.h, depth), high = Math.min(b.h, b.w)/css.h*2*depth/cams[i].f; return { n, stop: i, p, high }; }).filter(Boolean);
    const b = css.stops[0].name === 'hero' && css.stops[0].spot; sign0 = b ? { p: cams[0].at((b.x + b.w/2)/css.w, (b.y + b.h/2)/css.h, 8), w: b.w/css.h*16/cams[0].f, h: b.h/css.h*16/cams[0].f } : null;
  };

  // ---- the living parts
  const world = { t: 0, at: null, goal: 0, px: 0, py: 0, on: false, tint: [1, 1, 1], tintTo: [1, 1, 1], hits: [], last: null, look: [0, 0] }, spin = PIECES.map(() => ({ yaw: 0, pitch: 0, vy: 0, turn: 0, vt: .6, rise: 0 }));
  const pose = () => {                                   // stands still around each stop and glides between them
    const n = css.stops.length - 1, t = clamp(world.at, 0, n), i = Math.min(Math.floor(t), Math.max(n - 1, 0)), f = n ? t - i : 0, k = mix(f, ease(0, 1, f), .72), a = POSES[css.stops[i].name], b = POSES[css.stops[Math.min(i + 1, n)].name], c = a.map((v, j) => mix(v, b[j], k));
    c[0] += world.look[0]*.22 + Math.sin(world.t*.23)*.05; c[1] += -world.look[1]*.10 + Math.sin(world.t*.31)*.03; c[3] += world.look[0]*.035; c[4] += -world.look[1]*.022; return c;
  };
  const splash = (x, z, r, f) => { if (world.hits.length < 8) world.hits.push([x, z, r, f]); };
  const live = dt => {
    const W = world; W.t += dt; W.at = W.at === null ? W.goal : W.at + (W.goal - W.at)*(1 - Math.exp(-dt*7)); const g = 1 - Math.exp(-dt*3);
    for (let i = 0; i < 3; i++) W.tint[i] += (W.tintTo[i] - W.tint[i])*(1 - Math.exp(-dt*2.6)); W.look[0] += ((W.on ? W.px*2 - 1 : 0) - W.look[0])*g; W.look[1] += ((W.on ? W.py*2 - 1 : 0) - W.look[1])*g;
    const c = W.cam = camera(pose(), w/h);
    if (W.on) {                                          // the pointer draws on the mercury
      const r = c.ray(W.px, W.py); if (r[1] < -.02) { const k = -c.eye[1]/r[1]; if (k < 26) { const x = c.eye[0] + r[0]*k, z = c.eye[2] + r[2]*k, l = W.last, m = l ? Math.hypot(x - l[0], z - l[1]) : 0; if (l && m > .05) { const n = Math.min(4, Math.ceil(m/.35)); for (let i = 1; i <= n; i++) splash(mix(l[0], x, i/n), mix(l[1], z, i/n), .30 + k*.012, -.028*Math.min(1, m*3)); W.last = [x, z]; } else if (!l) W.last = [x, z]; } } else W.last = null;
    } else W.last = null;
    if (Math.random() < dt*1.1) splash((Math.random() - .5)*7, c.eye[2] - 3 - Math.random()*14, .16, -.05);   // a drop falls somewhere
    for (const q of places) {
      const v = spin[q.n], near = W.at - q.stop, up = ease(-.78, -.12, near), before = v.rise; v.rise = up; q.show = near > -.85 && near < 1.05; if (!q.show) continue;
      q.now = [q.p[0], mix(-q.high*.62, q.p[1] + Math.sin(W.t*.8 + q.n)*.035, up), q.p[2]]; if (Math.abs(up - before) > .0015 && q.now[1] - q.high*.5 < .15) splash(q.p[0] + (Math.random() - .5)*q.high*.7, q.p[2] + (Math.random() - .5)*.3, .26, (up > before ? .035 : -.03));
      const u = c.eye, d = q.now.map((x, i) => x - u[i]), deep = d[0]*c.F[0] + d[1]*c.F[1] + d[2]*c.F[2], sx = .5 + (d[0]*c.R[0] + d[1]*c.R[1] + d[2]*c.R[2])/deep*c.f/c.aspect/2, sy = .5 - (d[0]*c.U[0] + d[1]*c.U[1] + d[2]*c.U[2])/deep*c.f/2;
      const yaw = (PIECES[q.n] === 'arrows' ? .4 : 1)*((W.on ? clamp((W.px - sx)*c.aspect*1.1, -.75, .75) : 0) + .22*Math.sin(W.t*.42 + q.n) - near*1.15 + (sx > .5 ? -.22 : .22)), pitch = W.on ? clamp((W.py - sy)*.7, -.4, .4) : 0;
      v.vy += ((yaw - v.yaw)*26 - v.vy*5)*dt; v.yaw += v.vy*dt; v.pitch += (pitch - v.pitch)*(1 - Math.exp(-dt*5)); const calm = PIECES[q.n] === 'fan' ? 2.2 : .35; v.vt += (calm + Math.abs(W.goal - W.at)*(PIECES[q.n] === 'fan' ? 26 : 3) - v.vt)*(1 - Math.exp(-dt*.9)); v.turn += v.vt*dt;
      const finger = W.on && deep > 0 ? c.at(W.px, W.py, deep) : null, R = q.high*.5;
      for (const b of beads[q.n]) {
        b.a += dt*(.35 + .2*b.tilt); const home = [q.now[0] + Math.cos(b.a)*b.r*R*1.05, q.now[1] + Math.sin(b.a*.7 + b.tilt*5)*.85*b.r*R, q.now[2] + Math.sin(b.a)*b.r*R*.8]; if (b.new) { [b.x, b.y, b.z] = home; b.new = false; }
        let k = 7, m = finger ? ease(R*1.7, R*.1, Math.hypot(finger[0] - b.x, finger[1] - b.y)) : 0; const to = finger ? home.map((x, i) => mix(x, finger[i] + (i === 2 ? .25 : Math.sin(b.a*3 + i*1.6)*.17), m)) : home; k = mix(6, 20, m);
        b.vx += ((to[0] - b.x)*k - b.vx*2.6)*dt; b.vy += ((to[1] - b.y)*k - b.vy*2.6)*dt; b.vz += ((to[2] - b.z)*k - b.vz*2.6)*dt; b.x += b.vx*dt; b.y += b.vy*dt; b.z += b.vz*dt;
      }
    }
  };
  const press = (px, py) => {
    const c = world.cam; if (!c) return; let hit = false;
    for (const q of places) if (q.show && q.now) { const p = c.at(px, py, Math.max(.1, q.now.reduce((s, x, i) => s + (x - c.eye[i])*c.F[i], 0))); if (Math.hypot(p[0] - q.now[0], p[1] - q.now[1]) < q.high*.55) { const v = spin[q.n]; v.vy += p[0] > q.now[0] ? 15 : -15; v.vt += 22; hit = true; for (const b of beads[q.n]) { const d = [b.x - p[0], b.y - p[1], b.z - p[2]], l = Math.hypot(...d) + .15; b.vx += d[0]/l*3; b.vy += d[1]/l*3; b.vz += d[2]/l*3; } } }
    const r = c.ray(px, py); if (!hit && r[1] < -.02) { const k = -c.eye[1]/r[1]; if (k < 30) splash(c.eye[0] + r[0]*k, c.eye[2] + r[2]*k, .7, -.24); }
  };

  // ---- drawing
  const use = p => { gl.useProgram(p.g); return p.u; }, bind = (unit, t) => { gl.activeTexture(gl.TEXTURE0 + unit); gl.bindTexture(gl.TEXTURE_2D, t); };
  const LIGHTS = [1, .22, 1];
  const common = (u, c, flip) => { gl.uniformMatrix4fv(u.vp, false, c.vp); if (u.eye) gl.uniform3fv(u.eye, c.eye); if (u.tint) gl.uniform3fv(u.tint, world.tint); if (u.lights) gl.uniform3fv(u.lights, LIGHTS); if (u.time) gl.uniform1f(u.time, world.t); if (u.flip) gl.uniform1f(u.flip, flip); if (u.env) gl.uniform1i(u.env, 0); };
  const seen = c => Math.max(0, Math.floor(-c.eye[2]/BAY));
  const scene = (c, flip) => {
    gl.enable(gl.DEPTH_TEST); gl.depthMask(true); gl.disable(gl.BLEND); bind(0, envT);
    let u = use(programs.solid); common(u, c, flip); gl.uniform1i(u.light, 1); gl.uniform1f(u.ghost, 0); gl.uniform3fv(u.panes, PANES.flat());
    if (pieces) { gl.uniform1i(u.kind, 2); for (const q of places) if (q.show && q.now) solid(u, q); }
    gl.uniform1i(u.kind, 0); gl.uniform4fv(u.fit, nave.bay.fit); bind(1, lightT.bay); gl.bindVertexArray(nave.bay.vao); gl.drawElementsInstanced(gl.TRIANGLES, nave.bay.count, nave.bay.type, 0, BAYS*2);
    gl.uniform1i(u.kind, 1); gl.uniform4fv(u.fit, nave.end.fit); bind(1, lightT.end); gl.bindVertexArray(nave.end.vao); gl.drawElements(gl.TRIANGLES, nave.end.count, nave.end.type, 0);
    u = use(programs.glass); common(u, c, flip); gl.bindVertexArray(windows); gl.drawArraysInstanced(gl.TRIANGLES, 0, 18, BAYS*2 + 1);
    u = use(programs.bead); common(u, c, flip); gl.bindVertexArray(ball.vao); gl.bindBuffer(gl.ARRAY_BUFFER, beadBuffer);
    for (const q of places) if (q.show && q.now) { const grow = ease(.55, 1, spin[q.n].rise); if (grow < .01) continue; beads[q.n].forEach((b, i) => beadData.set([b.x, b.y, b.z, b.s*grow*q.high*.55, b.vx, b.vy, b.vz, i/PER], i*8)); gl.bufferSubData(gl.ARRAY_BUFFER, 0, beadData); gl.drawArraysInstanced(gl.TRIANGLES, 0, ball.count, PER); }
  };
  const solid = (u, q) => {
    const m = pieces[PIECES[q.n]], v = spin[q.n], k = q.high/2/1.5, a = v.yaw, b = v.pitch, e = PIECES[q.n] === 'hourglass' ? Math.PI*ease(-.62, -.06, world.at - q.stop) : 0, ca = Math.cos(a), sa = Math.sin(a), cb = Math.cos(b), sb = Math.sin(b), ce = Math.cos(e), se = Math.sin(e);
    const X = [ca, 0, -sa], Y = [sa*sb, cb, ca*sb], Z = [sa*cb, -sb, ca*cb], x = X.map((_, i) => X[i]*ce + Y[i]*se), y = X.map((_, i) => -X[i]*se + Y[i]*ce);
    gl.uniformMatrix4fv(u.model, false, [...x.map(t => t*k), 0, ...y.map(t => t*k), 0, ...Z.map(t => t*k), 0, ...q.now, 1]); gl.uniform4fv(u.fit, m.fit); gl.uniform1f(u.turn, v.turn); gl.bindVertexArray(m.vao); gl.drawElements(gl.TRIANGLES, m.count, m.type, 0);
  };
  const full = (p, target, set) => { gl.bindFramebuffer(gl.FRAMEBUFFER, target ? target.f : null); gl.viewport(0, 0, target ? target.w : w, target ? target.h : h); const u = use(p); gl.uniform1i(u.from, 1); set(u); gl.bindVertexArray(none); gl.drawArrays(gl.TRIANGLES, 0, 3); };
  let waves = 0;
  const ripple = dt => {
    waves = Math.min(waves + dt*60, 4); gl.disable(gl.DEPTH_TEST); gl.disable(gl.BLEND);
    while (waves >= 1) { waves--; bind(1, pond[0].t); const d = new Float32Array(32); world.hits.forEach((x, i) => d.set(x, i*4)); world.hits = []; full(programs.wave, pond[1], u => gl.uniform4fv(u.hits, d)); pond.reverse(); }
  };
  const draw = () => {
    const c = world.cam ?? (live(1/60), world.cam);
    gl.bindFramebuffer(gl.FRAMEBUFFER, s.mirror.f); gl.viewport(0, 0, s.mirror.w, s.mirror.h); gl.clearColor(0, 0, 0, 1); gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT); scene(c, -1);
    if (sign0 && world.at < 1) { const u = use(programs.logo); gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA); common(u, c, -1); bind(1, logoT); gl.uniform1i(u.logo, 1); gl.uniform4f(u.at, ...sign0.p, 0); gl.uniform2f(u.size, sign0.w, sign0.h); gl.uniform1f(u.show, ease(1, .3, world.at)); gl.bindVertexArray(quad); gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4); gl.disable(gl.BLEND); }
    gl.bindFramebuffer(gl.FRAMEBUFFER, s.multi); gl.viewport(0, 0, w, h); gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT); scene(c, 1);
    let u = use(programs.floor); common(u, c, 1); bind(1, s.mirror.t); bind(2, pond[0].t); gl.uniform1i(u.mirror, 1); gl.uniform1i(u.wave, 2); gl.uniform2f(u.screen, w, h); gl.uniform3fv(u.right, c.R); const l = Math.hypot(c.F[0], c.F[2]); gl.uniform3f(u.ahead, c.F[0]/l, 0, c.F[2]/l); gl.uniform1f(u.tall, c.aspect); gl.bindVertexArray(pool); gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    gl.enable(gl.BLEND); gl.depthMask(false); gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    if (pieces) { u = use(programs.solid); common(u, c, 1); gl.uniform1f(u.ghost, 1); gl.uniform1i(u.kind, 2); bind(1, lightT.bay); gl.uniform1i(u.light, 1); for (const q of places) if (q.show && q.now && PIECES[q.n] === 'hourglass') solid(u, q); }
    if (scale > .6) { u = use(programs.shaft); common(u, c, 1); gl.bindVertexArray(quad); gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, 4, BAYS*6); }
    u = use(programs.dust); common(u, c, 1); gl.uniform1f(u.dot, h*.012); gl.bindVertexArray(none); gl.drawArrays(gl.POINTS, 0, 260);
    gl.depthMask(true); gl.disable(gl.BLEND); gl.disable(gl.DEPTH_TEST);
    gl.bindFramebuffer(gl.READ_FRAMEBUFFER, s.multi); gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, s.flat.f); gl.blitFramebuffer(0, 0, w, h, 0, 0, w, h, gl.COLOR_BUFFER_BIT, gl.NEAREST); gl.invalidateFramebuffer(gl.READ_FRAMEBUFFER, [gl.COLOR_ATTACHMENT0, gl.DEPTH_ATTACHMENT]);
    bind(1, s.flat.t); full(programs.glow, s.g1, u => { gl.uniform2f(u.way, 1.5/s.g1.w, 0); gl.uniform1f(u.cut, 1.); }); bind(1, s.g1.t); full(programs.glow, s.g2, u => { gl.uniform2f(u.way, 0, 1.5/s.g1.h); gl.uniform1f(u.cut, 0); });
    bind(1, s.g2.t); full(programs.glow, s.g1, u => { gl.uniform2f(u.way, 3.6/s.g1.w, 0); gl.uniform1f(u.cut, 0); }); bind(1, s.g1.t); full(programs.glow, s.g2, u => { gl.uniform2f(u.way, 0, 3.6/s.g1.h); gl.uniform1f(u.cut, 0); });
    bind(1, s.flat.t); bind(2, s.g2.t); full(programs.last, null, u => { gl.uniform1i(u.glow, 2); gl.uniform1f(u.time, world.t % 7); gl.uniform1f(u.dim, 1); gl.uniform1f(u.tall, w/h); });
    if (!shown && warm && !warm.length) { shown = true; tell('on'); }
  };

  // Everything is drawn once before it is shown: the first picture of a piece makes the graphics card stop for a moment
  let warm = null; const rehearse = () => { warm ??= css.stops.map((_, i) => i).reverse(); if (!warm.length) return false; const i = warm.pop(); world.at = i; live(0); for (const q of places) if (q.stop === i) { spin[q.n].rise = 1; q.show = true; } draw(); if (!warm.length) world.at = null; return true; };
  let running = false, dead = false, shown = false, frame = 0, last = 0, slow = 0, idle = 0;
  const wake = () => { if (css && !dead && !frame) { live(1/60); draw(); } };
  const tick = now => {
    frame = 0; if (!running || dead) return; frame = requestAnimationFrame(tick);
    const gap = now - last; if (gap < 6.5) return; last = now;
    if (pieces && !shown && rehearse()) return;
    if (gap < 250) { slow = gap > 24 ? slow + 1 : Math.max(0, slow - .5); if (slow > 25) { slow = 0; if (scale > .45) { scale *= .75; size(); } else if (gap > 45) { dead = true; return tell('off'); } } }
    const dt = Math.min(gap, 50)/1000; live(dt); ripple(dt); draw();
  };
  canvas.addEventListener('webglcontextlost', e => { e.preventDefault(); dead = true; tell('off'); });
  return m => {
    if (m.size) { css = m.size; world.goal = m.size.at ?? world.goal; size(); if (!running) wake(); }
    if ('at' in m) { world.goal = m.at; if (!running && shown) { world.at = m.at; wake(); } }
    if (m.pointer) { world.px = m.pointer[0]/css.w; world.py = m.pointer[1]/css.h; world.on = true; }
    if (m.press && css) press(m.press[0]/css.w, m.press[1]/css.h);
    if (m.leave) world.on = false;
    if (m.tint) { world.tintTo = m.tint; if (!running) { world.tint = m.tint.slice(); wake(); } }
    if ('run' in m) { running = m.run && !dead; if (running && !frame) { last = performance.now(); frame = requestAnimationFrame(tick); } }
  };
}

let wait = [], hear = null;
onmessage = async ({ data }) => {
  if (!data.canvas) return hear ? hear(data) : wait.push(data);
  try { hear = await start(data, x => postMessage(x)) ?? (() => {}); wait.forEach(hear); } catch (e) { console.error(e); postMessage('off'); }
};
