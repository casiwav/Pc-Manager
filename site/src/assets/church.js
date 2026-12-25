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

const LAMPS = `
float lamp(vec3 r, vec3 at, vec2 half_) {             // tall soft lights beside the visitor, so chrome facing the camera has something bright to show
  vec3 z = normalize(at), x = normalize(cross(vec3(0., 1., 0.), z)), y = cross(z, x); float k = dot(r, z); vec2 q = vec2(dot(r, x), dot(r, y))/max(k, 1e-3); q.x = abs(q.x)/half_.x; q.y /= half_.y;
  float top = 1. - .55*pow(clamp(q.x, 0., 1.), 1.6), w = .05 + fwidth(q.y); return k < 0. ? 0. : smoothstep(1. + .05, 1. - .05, q.x)*smoothstep(-1. - w, -1. + w, q.y)*smoothstep(top + w, top - w, q.y);
}
float studio(vec3 r) { return lamp(r, vec3(-.95, .42, 1.), vec2(.34, .95))*.78 + lamp(r, vec3(1.25, .30, .75), vec2(.16, .9))*.6 + lamp(r, vec3(.1, 1.5, .55), vec2(.8, .3))*.45 + .10*smoothstep(-.4, 1., r.z); }
// a picture as it is, taken back through the tone curve at the end
vec3 raw(vec3 c) { vec3 y = min(pow(c, vec3(2.2)), .985), a = 2.43*y - 2.51, b = .59*y - .03; return (-b - sqrt(max(b*b - .56*a*y, 0.)))/(2.*a)/1.12; }`;

const SOLID_VS = `
layout(location=0) in vec4 a; layout(location=1) in vec4 b; layout(location=2) in vec2 c;
uniform mat4 vp, model; uniform vec4 fit; uniform float flip, turn; uniform vec4 axle; uniform int kind;    // kind 0: bays, 1: end wall, 2: a chrome piece
out vec3 P, N; out vec2 uv; out float shade; flat out float mat; flat out float side; flat out float bay;
void main() {
  vec3 p = a.xyz*fit.w + fit.xyz, n = b.xyz; mat = floor(b.w*127. + .5); uv = kind < 2 ? vec2(c.x, 1. - c.y) : c; shade = a.w; side = 1.; bay = 0.;
  if (kind == 0) { side = float(1 - 2*(gl_InstanceID & 1)); bay = float(gl_InstanceID >> 1); p.x *= side; n.x *= side; p.z -= bay*${BAY}.; }
  else if (kind == 1) p.z -= ${END}.;
  else { vec3 x = axle.xyz; if (mat == 3. || abs(dot(p, x)) > .2 && length(cross(x, p)) < axle.w) { float s = sin(turn), k = cos(turn); p = p*k + cross(x, p)*s + x*dot(x, p)*(1. - k); n = n*k + cross(x, n)*s + x*dot(x, n)*(1. - k); } p = (model*vec4(p, 1.)).xyz; n = mat3(model)*n; }
  P = p; N = n; p.y *= flip; gl_Position = vp*vec4(p, 1.);
}`;

const SOLID_FS = `${SHARED}${LAMPS}
in vec3 P, N; in vec2 uv; in float shade; flat in float mat; flat in float side; flat in float bay; out vec4 o;
uniform sampler2D light; uniform int kind; uniform float flip; uniform vec3 panes[7]; uniform float ghost;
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
    float lit = studio(r)*.72;
    col = mix(room(P, r, .22)*(.06 + .5*f) + lit*.045*tint, room(P, r, clamp(length(fwidth(n))*.3, .012, .4))*mix(.92, 1., f) + lit*tint*vec3(.92, .97, 1.04), m)*ao;
    col += room(P, n, .9)*mix(.03, .015, m)*ao;
  }
  o = vec4(min(mist(col, P), 3.5), 1.);           // a brighter speck would eat the smooth edge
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

// The wordmark stands in the nave: the picture itself, plus what its bevels catch of the church and of the pointer's light
const LOGO_VS = `layout(location=0) in vec2 p; uniform mat4 vp; uniform vec4 at; uniform vec2 size; uniform float flip, time; out vec2 k; out vec3 P;
void main() { k = p; P = at.xyz + vec3((p - .5)*size, 0.); P.x += at.w*.10*sin(P.y*5. + time*2.6); vec3 q = P; q.y *= flip; gl_Position = vp*vec4(q, 1.); }`;
const LOGO_FS = `${SHARED}${LAMPS}
in vec2 k; in vec3 P; out vec4 o; uniform sampler2D logo, bevel; uniform float flip, cut; uniform vec4 at, hand; uniform vec4 rings[4];
void main() {
  if (flip < 0. && P.y < 0.) discard;
  if (cut < 0.) { vec2 q = k*2. - 1.; o = vec4(0., 0., 0., .74*pow(max(1. - dot(q, q), 0.), 1.5)*(1. - at.w)); return; }   // the church steps back behind it
  vec2 bend = vec2(at.w*.012*sin(k.y*40. + time*3.), 0.);
  for (int i = 0; i < 4; i++) { vec2 d = P.xy - rings[i].xy; float l = length(d) + 1e-4, x = l - rings[i].z*2.4; bend += d/l*sin(x*16.)*exp(-x*x*9. - rings[i].z*2.4)*rings[i].w*.006; }
  vec4 c = texture(logo, vec2(k.x, 1. - k.y) + bend); if (c.a < max(cut, .004)) discard;
  vec3 n = texture(bevel, vec2(k.x, 1. - k.y) + bend).xyz*2. - 1.; float edge = length(n.xy); n = normalize(vec3(n.xy + bend*30., .75));
  vec3 v = normalize(P - eye), r = reflect(v, n), l = hand.xyz - P; float near = exp(-dot(l.xy, l.xy)*.55)*hand.w; l = normalize(l);
  vec3 col = raw(clamp(c.rgb/c.a, 0., 1.))*.86; float band = P.x*.35 + P.y*.25 - mod(time*.5, 9.) + 4.5;
  col += room(P, r, .10)*(.02 + .16*smoothstep(.3, .8, edge)) + near*(1.0*pow(max(dot(r, l), 0.), 12.)*smoothstep(.35, .8, edge) + .02) + max(dot(n.xy, vec2(-.6, .8)), 0.)*.7*exp(-band*band*7.);
  o = vec4(col*c.a, c.a);
}`;

// Liquid mercury: drops and strands that melt into each other and into the floor. A strand is a chain of curved
// pieces with the same number, each starting where and in the direction the last one ended. Every pixel first collects the few pieces its ray can touch, then walks to their
// common surface. The weights reach exactly zero, so nothing pops and the chrome has no creases.
const MOST = 60, NEAR = 26;
// The picture is cut into tiles; each one is drawn only if drops can show up in it, and knows which
const TILES = [40, 22];
const LIQUID_VS = `layout(location=0) in vec2 at; layout(location=1) in uvec4 list; layout(location=3) in uvec4 list2; layout(location=2) in float many; flat out uvec4 mine, more; flat out int some;
void main() { mine = list; more = list2; some = int(many); gl_Position = vec4((at + vec2(gl_VertexID & 1, gl_VertexID >> 1))/vec2(${TILES[0]}., ${TILES[1]}.)*2. - 1., 0., 1.); }`;
const LIQUID_FS = `${SHARED}${LAMPS}
out vec4 o; uniform mat4 vp; uniform vec4 from[${MOST}], by[${MOST}], to[${MOST}], hand; uniform int count; uniform float reach, px, flip, rich; uniform vec3 R, U, F; uniform vec2 lens, screen; flat in uvec4 mine, more; flat in int some;
int I[${NEAR}]; vec4 Z[${NEAR}]; int n;
bool gather(vec3 e, vec3 d, bool all, out float a, out float b) {
  n = 0; a = 1e9; b = -1.;
  for (int j = 0, end = all ? count : some; j < end; j++) { int i = all ? j : int(((j < 16 ? mine[j >> 2] : more[(j >> 2) - 4]) >> uint((j & 3)*8)) & 255u); vec4 s = from[i], y = by[i], z = to[i]; float big = max(max(s.w, y.w), mod(z.w, 8.) - 1.) + distance(y.xyz, (s.xyz + z.xyz)*.5)*.5; vec3 m = (s.xyz + z.xyz)*.5 - e; big += distance(s.xyz, z.xyz)*.5; float q = dot(m, d), k = max(big + reach*.82, 0.), h = k*k - dot(m, m) + q*q; if (h <= 0.) continue; h = sqrt(h); if (q + h <= .02) continue; a = min(a, q - h); b = max(b, q + h); if (n < ${NEAR}) { I[n] = i; Z[n] = vec4(m + e, max(big + reach, 0.)); n++; } }
  a = max(a, .02); return n > 0;
}
vec4 field(vec3 p, bool ground, out float own, out float alone) {   // direction outwards and distance; own: how much of it is drops, not floor
  float S = 0., most = 0., was = -1.; vec3 g = vec3(0.), G = vec3(0.);
  for (int i = 0; i <= n; i++) {
    float id = i < n ? floor(to[I[i]].w/8.) : -2.;
    if (id != was) { if (most > 0.) { float y = most*most; y = y*y*most; S += y*most; g += y*G; } most = 0.; was = id; } if (i == n) break;
    vec3 far = p - Z[i].xyz; if (dot(far, far) > Z[i].w*Z[i].w) continue;   // too far away to be felt
    vec4 Ai = from[I[i]], Bi = by[I[i]], Ci = to[I[i]]; vec3 a = Ai.xyz, w = Ci.xyz - a, m = p - a; float r = Ai.w, l = dot(w, w);
    if (l > 1e-7) {                                      // nearest point of the curve: a guess on the chord, then Newton
      vec3 b = Bi.xyz - a, c = w - 2.*b; float k = clamp(dot(m, w)/l, 0., 1.);
      for (int j = 0; j < 3; j++) { vec3 e = (2.*b + c*k)*k - m, d = 2.*(b + c*k); k = clamp(k - dot(e, d)/max(dot(d, d) + 2.*dot(e, c), 1e-3*l), 0., 1.); }
      float z = mod(Ci.w, 8.) - 1.;                       // a strand that gets thinner leans: move on to where it is really closest
      for (int j = 0; j < 2; j++) { vec3 d = 2.*(b + c*k), e = (2.*b + c*k)*k - m; k = clamp(k - (dot(e, d) - 2.*mix(Bi.w - r, z - Bi.w, k)*length(e))/max(dot(d, d) + 2.*dot(e, c), 1e-3*l), 0., 1.); }
      m -= (2.*b + c*k)*k; r = mix(mix(r, Bi.w, k), mix(Bi.w, z, k), k);
    }
    l = length(m) + 1e-5; float x = 1. - (l - r)/reach; if (x > most) { most = x; G = m/l; }
  }
  own = S; alone = reach*(1. - pow(S, 1./6.));
  if (ground) { float x = max(1. - p.y/reach, 0.), y = x*x; y = y*y*x; S += y*x; g.y += y; }
  own /= max(S, 1e-9); return vec4(g, reach*(1. - pow(S, 1./6.)));
}
void main() {
  vec2 q = gl_FragCoord.xy/screen*2. - 1.; vec3 d = normalize(F + R*q.x*lens.x + U*q.y*lens.y), e = eye; if (flip < 0.) { d.y = -d.y; e.y = -e.y; }
  float a, b, own = 0., alone, graze = 9., at; if (!gather(e, d, false, a, b)) discard;
  if (flip < 0.) { if (d.y <= 0.) discard; a = max(a, -e.y/d.y); if (a > b) discard; }
  float t = a; at = t; bool hit = false; vec4 f;
  for (int i = 0; i < 56; i++) { f = field(e + d*t, flip > 0., own, alone); float w = px*t; if (alone < graze*w) { graze = alone/w; at = t; } if (f.w < w*.35) { hit = true; break; } t += f.w; if (t > b) break; }
  float solid = hit ? smoothstep(.01, .22, own) : 0., rim = 1. - clamp(graze, 0., 1.); if (rim > solid) { solid = rim; t = at; } if (solid < .004) discard;
  vec3 P = e + d*t; f = field(P, flip > 0., own, alone); vec3 N = normalize(f.xyz), p = P; if (dot(N, d) > 0.) N = normalize(N - d*dot(N, d)*1.02);
  vec3 r = reflect(d, N); float fres = pow(1. - max(-dot(N, d), 0.), 5.), dimmed = 1., rough = .28;
  if (rich > 0. && gather(P + N*.05, r, true, a, b)) {         // drops see each other
    vec3 s = P + N*.05; float u = a, x, y; vec4 g; for (int i = 0; i < 18; i++) { g = field(s + r*u, false, x, y); if (g.w < .006) { P = s + r*u; N = normalize(g.xyz); r = reflect(r, N); dimmed *= .72; rough = .34; break; } u += g.w; if (u > b) break; }
  }
  vec3 l = normalize(hand.xyz - p); vec3 s = room(P, r, rough); s = s*mix(.55, 1.25, smoothstep(.0, .5, dot(s, vec3(.333)))) + studio(r)*1.3*tint*vec3(.92, .97, 1.04) + tint*vec3(.9, .96, 1.05)*.55*smoothstep(.10, .0, abs(r.y - .30 - .10*sin(r.x*3.)))*smoothstep(-.2, .5, r.z);
  vec3 col = s*dimmed + hand.w*tint*1.4*pow(max(dot(r, l), 0.), 60.);
  vec4 c = vp*vec4(p.x, p.y*flip, p.z, 1.); gl_FragDepth = clamp(c.z/c.w*.5 + .5, 0., 1.);
  o = vec4(mist(col, p)*solid, solid);
}`;

// A mirror of mercury: a pane that flows open, with a thick chrome rim, and shows a screen of the app
const MIRROR_FS = `${SHARED}${LAMPS}
in vec2 k; out vec4 o; uniform sampler2D shot; uniform vec4 box; uniform vec2 screen, lens, hand; uniform vec3 R, U, F; uniform float open, unit, seed, press;
float join(float a, float b, float s) { float h = max(s - abs(a - b), 0.)/s; return min(a, b) - h*h*h*s/6.; }
float bare; float shape(vec2 p) {
  vec2 h = box.zw*mix(vec2(.0, .0), vec2(1.), vec2(open, sqrt(open))); float r = min(h.x, h.y)*mix(1., .52, open);
  p += (vec2(sin(p.y*.017 + time*.9 + seed), sin(p.x*.012 - time*.7 + seed))*4.5 + vec2(sin(p.y*.041 - time*1.3), sin(p.x*.030 + time*1.1))*1.8)*unit*mix(3., 1., open);
  vec2 q = abs(p) - h + r; float d = length(max(q, 0.)) + min(max(q.x, q.y), 0.) - r; bare = d;
  for (int i = 0; i < 4; i++) { float a = float(i)*1.7 + seed, w = fract(time*(.10 + .03*float(i)) + a*.37); vec2 c = vec2(h.x*(.86*sin(a*2.3)), h.y - 6.*unit + w*w*74.*unit); d = join(d, length((p - c)*vec2(1., mix(.75, 1., w))) - (15. - 9.*w)*unit*smoothstep(1., .8, w)*open, 34.*unit); }
  for (int i = 0; i < 3; i++) { float a = time*(.23 + .05*float(i)) + float(i)*2.1 + seed; vec2 c = vec2(cos(a)*(h.x + 9.*unit), sin(a)*(h.y + 9.*unit)); d = join(d, length(p - c) - (13. + 5.*float(i))*unit*open, 40.*unit); }
  return join(d, length(p - hand) - 20.*unit*press, 60.*unit);
}
void main() {
  vec2 p = (vec2(k.x, 1. - k.y)*screen - box.xy); float d = shape(p), own = bare; if (d > 1.) discard; float e = 1.5*unit; vec2 g = vec2(shape(p + vec2(e, 0.)) - d, shape(p + vec2(0., e)) - d)/e; g /= max(length(g), 1e-3);
  float w = 21.*unit, x = clamp(-d/w, 0., 1.)*2. - 1.; if (own > -w*.5) x = min(x, 0.); vec2 q = k*2. - 1.; vec3 v = normalize(F + R*q.x*lens.x + U*q.y*lens.y);
  vec2 m = p - hand; float far = length(m)/unit, wave = sin(far*.075 - time*5.)*exp(-far*.012)*press;
  vec2 lean = x < 1. ? g*-x : vec2(0.); lean += vec2(sin(p.x*.02 + time + p.y*.013), sin(p.y*.024 - time*.8))*.02; if (x >= 1.) lean += m/max(length(m), 1.)*wave*.16;
  vec3 N = normalize(R*lean.x - U*lean.y - F*sqrt(max(1. - dot(lean, lean), .02))), r = reflect(v, N); vec3 P = eye + v*4.4;
  vec3 metal = room(P, r, .16)*1.1 + studio(r)*.85*tint + tint*.02;
  vec2 u = p/(box.zw*vec2(.93, .90)); u += m/max(length(m), 1.)*wave*.010; u = u*.5 + .5;
  vec2 cut = smoothstep(vec2(0.), vec2(.02, .05), u)*smoothstep(vec2(1.), vec2(.98, .95), u); vec3 inside = raw(texture(shot, clamp(u, 0., 1.)).rgb)*1.9*cut.x*cut.y*smoothstep(.7, 1., open);
  inside = inside + vec3(.006) + min(metal, 1.)*.022; inside *= mix(.35, 1., smoothstep(w*.9, w*1.9, -d));
  o = vec4(x < 1. ? mix(metal, inside, smoothstep(.93, 1., x)) : inside, 1.)*clamp(.5 - d, 0., 1.);
}`;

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
// Dark behind the words, moving with them: one shade over the whole picture, so sections have no edges
const HUSH_FS = `in vec2 k; out vec4 o; uniform float tall; uniform vec4 calm[3]; uniform float quiet[3];
void main() { float c = 1.; for (int i = 0; i < 3; i++) { vec2 q = max(abs((k - calm[i].xy)*vec2(tall, 1.)) - calm[i].zw, 0.)/vec2(.34, .26); c *= 1. - quiet[i]*exp(-dot(q, q)*2.2); } o = vec4(0., 0., 0., 1. - c); }`;
const PACK_FS = `out vec4 o; uniform sampler2D from; void main() { ivec2 p = ivec2(gl_FragCoord.xy); int s = textureSize(from, 0).x; o = vec4(texelFetch(from, p, 0).r, texelFetch(from, p + ivec2(0, s), 0).r, texelFetch(from, p + ivec2(0, 2*s), 0).r, 1.); }`;
const LAST_FS = `in vec2 k; out vec4 o; uniform sampler2D from, glow; uniform float time, dim, tall; float h(vec2 p) { return fract(sin(dot(p, vec2(12.9898, 78.233)) + time)*43758.5453); }
void main() { vec3 c = texture(from, k).rgb + texture(glow, k).rgb*.17;
   vec2 e = (k - .5)*vec2(min(tall, 1.5), 1.); c *= (1. - .62*smoothstep(.25, 1.0, length(e)))*dim*1.12;
  c = clamp(c*(2.51*c + .03)/(c*(2.43*c + .59) + .14), 0., 1.); o = vec4(pow(c, vec3(1./2.2)) + (h(gl_FragCoord.xy) - .5)/200., 1.); }`;

// ---------------------------------------------------------------- numbers
const clamp = (x, a = 0, b = 1) => Math.min(b, Math.max(a, x)), mix = (a, b, t) => a + (b - a)*t, ease = (a, b, x) => { const t = clamp((x - a)/(b - a)); return t*t*(3 - 2*t); };
const times = (a, b) => { const o = new Float32Array(16); for (let c = 0; c < 4; c++) for (let r = 0; r < 4; r++) { let s = 0; for (let k = 0; k < 4; k++) s += a[k*4 + r]*b[c*4 + k]; o[c*4 + r] = s; } return o; };
const PIECES = ['shield', 'disk', 'arrows', 'fan', 'rose', 'hourglass'];
const PANES = [[.95, .97, 1], [.06, .73, .51], [.94, .27, .27], [.23, .51, .96], [.96, .62, .04], [.55, .36, .96], [.22, .74, .97]];

// The plates of the disk lean (relics.py): the line they turn round, and how far from it the screws of the hub reach
const AXLES = { disk: [-.3946, -.2419, .8864, .28] };
// where the camera stands at each stop: x, height, distance into the nave, turn, tilt
// Columns stand every 6 steps. A piece hangs about 4.6 in front of the camera, so stops at 4 more than a multiple of 6 put it in the middle between two columns.
const POSES = { hero: [0, 1.75, 2.5, 0, .125], app: [0, 2.1, 9, 0, .16], shield: [.25, 1.7, 22, .05, .06], disk: [-.25, 1.7, 28, -.05, .06], arrows: [.25, 1.7, 34, .05, .06], fan: [-.25, 1.7, 40, -.05, .06], rose: [.25, 1.8, 46, .04, .08],
  zero: [0, 2.0, 52, 0, .10], hourglass: [-.2, 1.7, 58, -.04, .05], end: [0, 1.9, 63.5, 0, .4] };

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
  // ---- files: on their way while the driver compiles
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
  const arriving = Promise.all([meshes(files.nave), picture(files.env), picture(files.bay), picture(files.end), picture(files.logo), picture(files.bevel)]), relics = meshes(files.relics); arriving.catch(() => {}); relics.catch(() => {});

  const compile = (vs, fs) => { const g = gl.createProgram(); for (const [t, s] of [[gl.VERTEX_SHADER, vs], [gl.FRAGMENT_SHADER, fs]]) { const h = gl.createShader(t); gl.shaderSource(h, VERSION + s); gl.compileShader(h); gl.attachShader(g, h); } gl.linkProgram(g); return { g }; };
  const programs = { solid: compile(SOLID_VS, SOLID_FS), glass: compile(GLASS_VS, GLASS_FS), floor: compile(FLOOR_VS, FLOOR_FS), logo: compile(LOGO_VS, LOGO_FS), liquid: compile(LIQUID_VS, LIQUID_FS), mirror: compile(FULL_VS, MIRROR_FS), shaft: compile(SHAFT_VS, SHAFT_FS), dust: compile(DUST_VS, DUST_FS), wave: compile(FULL_VS, WAVE_FS), glow: compile(FULL_VS, GLOW_FS), hush: compile(FULL_VS, HUSH_FS), pack: compile(FULL_VS, PACK_FS), last: compile(FULL_VS, LAST_FS) };
  // compiled side by side by the driver; waiting politely keeps the browser responsive
  const side = gl.getExtension('KHR_parallel_shader_compile'); if (side) for (const p of Object.values(programs)) while (!gl.getProgramParameter(p.g, side.COMPLETION_STATUS_KHR)) await new Promise(r => setTimeout(r, 12));
  for (const p of Object.values(programs)) {
    if (!gl.getProgramParameter(p.g, gl.LINK_STATUS)) throw new Error(gl.getAttachedShaders(p.g).map(s => gl.getShaderInfoLog(s)).join('\n') + gl.getProgramInfoLog(p.g));
    p.u = {}; for (let i = 0; i < gl.getProgramParameter(p.g, gl.ACTIVE_UNIFORMS); i++) { const n = gl.getActiveUniform(p.g, i).name; p.u[n.replace('[0]', '')] = gl.getUniformLocation(p.g, n); }
  }

  const texture = (min, mag, wrap) => { const t = gl.createTexture(); gl.bindTexture(gl.TEXTURE_2D, t); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, min); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, mag); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, wrap); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, wrap); return t; };
  const mipped = () => texture(gl.LINEAR_MIPMAP_LINEAR, gl.LINEAR, gl.CLAMP_TO_EDGE);
  const [nave, room, bayLight, endLight, sign, lean] = await arriving;
  const grey = (image, wrap) => { const t = mipped(); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, wrap); gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, gl.RGBA, gl.UNSIGNED_BYTE, image); gl.generateMipmap(gl.TEXTURE_2D); return t; };
  const envT = grey(room, gl.REPEAT), logoT = mipped(); gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, true); gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, gl.RGBA, gl.UNSIGNED_BYTE, sign); gl.generateMipmap(gl.TEXTURE_2D); gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, false);
  const bevelT = grey(lean, gl.CLAMP_TO_EDGE), shots = {}, show = (name, url) => { shots[name] ??= (picture(url).then(i => { shots[name] = grey(i, gl.CLAMP_TO_EDGE); }).catch(console.error), null); };
  const layered = image => {                             // three grey pictures under each other become red, green and blue
    const s = image.width, from = texture(gl.NEAREST, gl.NEAREST, gl.CLAMP_TO_EDGE); gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, gl.RGBA, gl.UNSIGNED_BYTE, image);
    const t = mipped(), f = gl.createFramebuffer(); gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAX_LEVEL, 3); gl.texStorage2D(gl.TEXTURE_2D, 4, gl.RGBA8, s, s); gl.bindFramebuffer(gl.FRAMEBUFFER, f); gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, t, 0);
    gl.viewport(0, 0, s, s); gl.useProgram(programs.pack.g); gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, from); gl.uniform1i(programs.pack.u.from, 0); gl.bindVertexArray(gl.createVertexArray()); gl.drawArrays(gl.TRIANGLES, 0, 3);
    gl.bindFramebuffer(gl.FRAMEBUFFER, null); gl.deleteFramebuffer(f); gl.deleteTexture(from); gl.bindTexture(gl.TEXTURE_2D, t); gl.generateMipmap(gl.TEXTURE_2D); return t;
  };
  const lightT = { bay: layered(bayLight), end: layered(endLight) }; let pieces = null;
  relics.then(m => { pieces = m; if (!running) wake(); }).catch(e => { console.error(e); tell('off'); });

  // ---- small shapes
  const shape = (data, size) => { const v = gl.createVertexArray(); gl.bindVertexArray(v); gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer()); gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(data), gl.STATIC_DRAW); gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, size, gl.FLOAT, false, 0, 0); return v; };
  const quad = shape([0, 0, 1, 0, 0, 1, 1, 1], 2), pool = shape([-1, 0, 1, 0, -1, 1, 1, 1], 2), none = gl.createVertexArray();
  const pane = (x, z0, z1, y0, y1) => [x, y0, z0, x, y1, z0, x, y0, z1, x, y0, z1, x, y1, z0, x, y1, z1], windows = shape([...pane(4.86, -.9, -5.1, 10.5, 15.2), ...pane(8.72, -.8, -5.2, 1.7, 8.1), -3.8, 1.3, 0, 3.8, 1.3, 0, -3.8, 14, 0, -3.8, 14, 0, 3.8, 1.3, 0, 3.8, 14, 0], 3);
  const PER = 9, beads = PIECES.map((_, i) => Array.from({ length: PER }, (_, k) => ({ a: k*2.4 + i, r: 1.02 + .42*((k*.618) % 1), tilt: .5*Math.sin(k*1.9 + i), s: .035 + .075*Math.pow((k*.37 + i*.21) % 1, 2), x: 0, y: 0, z: 0, vx: 0, vy: 0, vz: 0, new: true })));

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
    const a = w/h; const last = css.stops.at(-1);
    if (last.name === 'end' && last.spot) { const b = last.spot, p = POSES.end; for (let i = 0; i < 12; i++) { const c = camera(p, a), d = [0, 10.6, -END].map((x, i) => x - c.eye[i]), dot = v => d[0]*v[0] + d[1]*v[1] + d[2]*v[2], k = dot(c.F); p[3] += dot(c.R)/k - (2*(b.x + b.w/2)/css.w - 1)*a/c.f; p[4] += dot(c.U)/k - (1 - 2*(b.y + b.h/2)/css.h)/c.f; } }
    cams = css.stops.map(x => camera(POSES[x.name], a));
    places = css.stops.map((x, i) => { const n = PIECES.indexOf(x.name); if (n < 0 || !x.spot) return null; const depth = 4.6, b = x.spot, p = cams[i].at((b.x + b.w/2)/css.w, (b.y + b.h/2)/css.h, depth), high = Math.min(b.h, b.w)/css.h*2*depth/cams[i].f; return { n, stop: i, p, high }; }).filter(Boolean);
    const b = css.stops[0].name === 'hero' && css.stops[0].spot; sign0 = b ? { rect: b, p: cams[0].at((b.x + b.w/2)/css.w, (b.y + b.h/2)/css.h, 8), w: b.w/css.h*16/cams[0].f, h: b.h/css.h*16/cams[0].f } : null;
  };

  // ---- mercury: drops on springs. Whatever is alive this frame lands in one list, and the shader melts it together.
  const pour = { from: new Float32Array(MOST*4), by: new Float32Array(MOST*4), to: new Float32Array(MOST*4), n: 0, id: 0, reach: .5 }, piece = (a, m, b) => { if (pour.n < MOST) { pour.from.set(a, pour.n*4); pour.by.set(m, pour.n*4); pour.to.set([b[0], b[1], b[2], Math.min(b[3], 6.9) + 1 + 8*pour.id], pour.n++*4); } }, half = (a, b) => a.map((x, i) => (x + b[i])/2);
  // there: from 0 to 1 how much of it exists. At 0 it cannot be felt, so nothing pops in or out.
  const put = (x, y, z, r, there = 1) => { there *= ease(0, .03, r); if (there > .001) { pour.id++; const a = [x, y, z, r - pour.reach*(1 - there)]; piece(a, a, a); } }, strand = (list, radius, closed, there = 1) => { if (there <= .001) return; pour.id++; const p = list.map((b, i) => [b.x, b.y, b.z, Math.max(radius(i, b) - pour.reach*(1 - there), -pour.reach)]); const n = p.length; for (let i = 0; i < n; i++) { const a = closed || i ? half(p[(i + n - 1) % n], p[i]) : p[0], b = closed || i < n - 1 ? half(p[i], p[(i + 1) % n]) : p[i]; piece(a, closed || i && i < n - 1 ? p[i] : half(a, b), b); } };
  const drops = n => Array.from({ length: n }, (_, i) => ({ i, x: 0, y: 0, z: 0, vx: 0, vy: 0, vz: 0, new: true })), chance = i => (i*.61803) % 1;
  const go = (b, x, y, z, k, c, dt) => { if (b.new) { b.x = x; b.y = y; b.z = z; b.new = false; } b.vx += ((x - b.x)*k - b.vx*c)*dt; b.vy += ((y - b.y)*k - b.vy*c)*dt; b.vz += ((z - b.z)*k - b.vz*c)*dt; b.x += b.vx*dt; b.y += b.vy*dt; b.z += b.vz*dt; };
  const PILLAR = 15, pillars = [drops(PILLAR), drops(PILLAR)], orbit = drops(17), halo = drops(24), stand = PIECES.map(() => drops(5));
  const letters = (() => {                               // "0 B" as points on lines, one unit high
    const o = [], run = (f, len, closed) => { const n = Math.round(len/.105), a = o.length; for (let i = 0; i < n; i++) o.push(f(i/(closed ? n : n - 1))); o.lines = [...(o.lines ?? []), [a, o.length, closed]]; };
    const ring = (cx, rx, ry, e) => k => { const w = k*2*Math.PI, c = Math.cos(w), s = Math.sin(w); return [cx + rx*Math.sign(c)*Math.abs(c)**e, ry*Math.sign(s)*Math.abs(s)**e]; };
    const lobe = (cy, w, h) => k => { const a = (k - .5)*Math.PI, c = Math.cos(a), s = Math.sin(a); return [.13 + w*Math.abs(c)**.6, cy + h*Math.sign(s)*Math.abs(s)**.75]; };
    run(ring(-.29, .145, .285, .8), 1.44, true); run(k => [.13, -.285 + .57*k], .57); run(lobe(.148, .215, .137), .62); run(lobe(-.140, .245, .145), .68); return o;
  })(), figures = drops(letters.length);
  const mercury = (dt, c) => {
    const W = world, t = W.t, tall = clamp(c.aspect/1.25, .5, 1), n = css.stops.length - 1, zeroAt = css.stops.findIndex(x => x.name === 'zero'); pour.n = 0;
    const nearZero = zeroAt < 0 ? 9 : W.at - zeroAt; pour.id = 0; pour.reach = mix(.30, .50, ease(.55, .85, Math.abs(nearZero)));
    W.glow += ((W.on ? 1 : 0) - W.glow)*(1 - Math.exp(-dt*5)); const deep = mix(6.1, 3.7, ease(.2, .8, W.at)), hand = W.hand = c.at(W.px, W.py, deep);
    const pull = (b, far, power) => { if (!W.on) return; const x = hand[0] - b.x, y = hand[1] - b.y, z = hand[2] - b.z, l = Math.hypot(x, y, z*.4) + 1e-4, g = ease(far, far*.1, l)*power*dt*(1 - .26/Math.max(l, .13));   // they lean towards the pointer, but never gather on it
      b.vx += x*g; b.vy += y*g; b.vz += z*g*.4; };
    // clicks on the big shapes: a ring that runs outwards, pushing a little and swelling the metal as it passes
    W.waves = W.waves.filter(q => (q.t += dt) < 1.8);
    const wave = (x, y, depth, size, from) => { let X = 0, Y = 0, fat = 0; for (const q of W.waves) { const o = from.at(q.px, q.py, depth), a = (x - o[0])/size, b = (y - o[1])/size, l = Math.hypot(a, b), f = Math.exp(-(((l - q.t*1.15)/.17)**2) - q.t*1.5)*ease(0, .09, q.t); X += a/(l + .1)*f*.055*size; Y += b/(l + .1)*f*.055*size; fat += f*.55; } return [X, Y, fat]; };
    // two twisted columns that climb out of the floor on both sides of the name, and drops that circle it
    const m = (1 - ease(.06, .55, W.at))*ease(0, 1, W.dawn), here = ease(.70, .56, W.at), c0 = cams[0];
    if (sign0 && W.at < .7) {
      pillars.forEach((list, s) => {
        const e = s ? 1 : -1, u = .5 + e*(c.aspect > 1 ? .385 : .40), foot = c0.at(u, .5, 5.7), H = c0.at(u, c.aspect > 1 ? .13 : .56, 5.7)[1];
        list.forEach((b, i) => {
          const drop = i === 14, q = drop ? 1.1 + .05*Math.sin(t*1.7 + s) : (i % 7)/6, sway = Math.sin(t*.62 + q*2.6 + s*2.1)*.20*q, r = drop ? .02 : tall*mix(.34, .07, Math.pow(q, .7)), a = e*(q*7.2 + t*.55) + (i > 6 ? Math.PI : 0);
          go(b, foot[0] - e*q*q*.34*tall + sway + Math.cos(a)*r, H*m*q*(i > 6 && !drop ? .9 : 1) + .04*Math.sin(t*1.3 + i) - (1 - m)*.5, foot[2] + Math.sin(a)*r, 46, 5.6, dt); pull(b, 2.1, 26*q + 3);
        });
        // two streams wound round each other, thinner and thinner until they break into a drop
        const thick = i => { const q = i/6; return tall*mix(.235, .028, Math.pow(q, .75))*(1 + .16*Math.sin(t*1.5 - q*6 + s*2))*mix(.4, 1, m); };
        strand(list.slice(0, 7), thick, false, here); strand(list.slice(7, 14), thick, false, here); put(list[14].x, list[14].y, list[14].z, tall*.085*mix(.4, 1, m), here);
      });
      const o = sign0, rx = Math.min(o.w*.57, c.aspect > 1 ? 9 : o.w*.5);
      orbit.forEach((b, i) => {
        const a = t*.24 + i*2*Math.PI/17 + .5*Math.sin(i*2.3 + t*.11), front = Math.sin(a), y = o.p[1] - front*o.h*.46 + .12*Math.sin(t*.9 + i*1.7);
        go(b, o.p[0] + Math.cos(a)*rx, mix(-.35, y, clamp(m*1.6 - chance(i)*.6)), o.p[2] + front*1.5, 14, 3.4, dt); pull(b, 1.9, 9); if (b.y < .05 && b.vy < -1) { splash(b.x, b.z, .3, -.09); b.vy = 0; }
        put(b.x, b.y, b.z, tall*(.06 + .15*Math.pow(chance(i), 2))*(1 + .08*Math.sin(t*2 + i)), here);
      });
    }
    // every piece of chrome hangs over the pool it came from
    for (const q of places) if (q.show && q.now) {
      const v = spin[q.n], R = q.high*.5, low = q.now[1] - R*.95, off = ease(.55, 1.02, v.rise);
      stand[q.n].forEach((b, i) => {
        const k = i/4, fall = (t*.21 + q.n*.3) % 1, y = i < 4 ? Math.max(low, 0)*k*mix(1, .42, off) : mix(low, -.35, Math.pow(fall, 2)); if (i === 4 && fall < (b.fall ?? 0)) { b.y = y; b.vy = 0; } b.fall = fall;
        go(b, q.p[0] + .04*Math.sin(t*1.1 + i), y - .06, q.p[2] + .1, 70, 9, dt); if (i < 4) pull(b, 1.1, 40); else put(b.x, b.y, b.z, R*.055, off*ease(0, .15, fall)*ease(1, .9, fall));
      });
      strand(stand[q.n].slice(0, 4), i => R*mix(.24, .07, Math.sqrt(i/3))*mix(1.2, .8, off), false, ease(.03, .4, v.rise));
      const grow = ease(.55, 1, v.rise); for (const b of beads[q.n]) put(b.x, b.y, b.z, b.s*q.high*.55, grow*ease(.5, 2.2, c.eye[2] - b.z));
    }
    // nothing leaves your computer: the figure rises out of the floor and always finds its shape again
    if (zeroAt >= 0 && Math.abs(nearZero) < .95 && css.stops[zeroAt].spot) {
      const b0 = css.stops[zeroAt].spot, z = cams[zeroAt], D = 5, unit = 2*D/z.f/css.h, M = Math.min(b0.w/1.08, b0.h/.72)*unit, p = z.at((b0.x + b0.w/2)/css.w, (b0.y + b0.h/2)/css.h, D), up = ease(-.80, -.10, nearZero)*(1 - ease(.16, .52, nearZero)), h = z.at(W.px, W.py, D);
      figures.forEach((b, i) => {
        // the place follows the scroll exactly, only the give under the pointer is on a spring, and a click runs through as a wave: the figure always stays readable
        const [x, y] = letters[i], own = clamp(up*1.7 - (y + .3)*.9), rise = own*own*(3 - 2*own), X = p[0] + x*M + .010*M*Math.sin(t*1.3 + y*8), Y = mix(-.25, p[1] + y*M + .010*M*Math.sin(t*1.1 + x*7), rise);
        const dx = X - h[0], dy = Y - h[1], l = Math.hypot(dx, dy), g = W.on ? ease(.34*M, .02*M, l)*.055*M/(l + .06*M) : 0, w = wave(X, Y, D, M, z);
        go(b.o ??= { new: true, vx: 0, vy: 0, vz: 0 }, dx*g, dy*g, 0, 90, 8, dt); b.x = X + b.o.x + w[0]; b.y = Y + b.o.y + w[1]; b.z = p[2] + .04*M*Math.sin(t*.8 + x*5); b.fat = 1 + w[2];
      });
      if (up > .02) for (const [a, e, closed] of letters.lines) strand(figures.slice(a, e), (i, b) => M*(.050 + .005*Math.sin(t*1.6 + i*.9))*b.fat, closed, ease(.02, .25, up)*ease(1., 2.4, c.eye[2] - p[2]));
    }
    // and closes as a halo under the great window
    const last = W.at - n; if (css.stops[n].name === 'end' && last > -.7) {
      // it is poured round the real window, from the top down both sides, so it moves with the church and not with the page
      const rad = 4.15, mid = [0, 10.6, .45 - END], k = ease(-.62, -.06, last), D = (mid[2] - c.eye[2])/c.ray(W.px, W.py)[2], h = c.at(W.px, W.py, D);
      halo.forEach((b, i) => {
        const a = i/24*2*Math.PI + t*.10, w = 1 + (.022*Math.sin(a*3 - t*.9) + .012*Math.sin(a*5 + t*1.3))*k, X = mid[0] + Math.cos(a)*rad*w, Y = mid[1] + Math.sin(a)*rad*w, dx = h[0] - X, dy = h[1] - Y, g = W.on && D > 0 ? ease(2.4, .2, Math.hypot(dx, dy))*.42 : 0, v = wave(X, Y, D, rad, c);
        go(b.o ??= { new: true, vx: 0, vy: 0, vz: 0 }, dx*g, dy*g, 0, 50, 7, dt); b.x = X + b.o.x + v[0]; b.y = Y + b.o.y + v[1]; b.z = mid[2] + .12*Math.sin(a*2 + t*.6); b.fat = 1 + v[2]; b.own = ease(0, .35, k*1.35 - Math.acos(clamp(Math.sin(a), -1, 1))/Math.PI);
      });
      strand(halo, (i, b) => rad*(.040 + .026*Math.max(0, Math.sin(i/12*2*Math.PI - t*.8)) + .008*Math.sin(i*2.4 + t*1.1))*b.fat*mix(.3, 1, b.own) - pour.reach*(1 - b.own), true);
    }
  };

  // ---- the living parts
  const world = { t: 0, dawn: 0, at: null, goal: 0, px: 0, py: 0, on: false, tint: [1, 1, 1], tintTo: [1, 1, 1], hits: [], last: null, look: [0, 0], glow: 0, hand: [0, 0, 0], rings: [], waves: [], y: null, screens: {} }, spin = PIECES.map(() => ({ yaw: 0, pitch: 0, vy: 0, turn: 0, vt: .6, rise: 0 }));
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
      const v = spin[q.n], near = W.at - q.stop, up = ease(-.78, -.12, near)*(PIECES[q.n] === 'hourglass' ? 1 - ease(.30, .62, near) : 1), before = v.rise; v.rise = up; q.show = near > -.85 && near < (PIECES[q.n] === 'hourglass' ? .64 : 1.05); if (!q.show) continue;
      q.now = [q.p[0], mix(-q.high*.62, q.p[1] + Math.sin(W.t*.8 + q.n)*.035, up), q.p[2]]; if (Math.abs(up - before) > .0015 && q.now[1] - q.high*.5 < .15) splash(q.p[0] + (Math.random() - .5)*q.high*.7, q.p[2] + (Math.random() - .5)*.3, .26, (up > before ? .035 : -.03));
      const u = c.eye, d = q.now.map((x, i) => x - u[i]), deep = d[0]*c.F[0] + d[1]*c.F[1] + d[2]*c.F[2], sx = .5 + (d[0]*c.R[0] + d[1]*c.R[1] + d[2]*c.R[2])/deep*c.f/c.aspect/2, sy = .5 - (d[0]*c.U[0] + d[1]*c.U[1] + d[2]*c.U[2])/deep*c.f/2;
      const yaw = ({ arrows: .4, fan: .5 }[PIECES[q.n]] ?? 1)*((W.on ? clamp((W.px - sx)*c.aspect*1.1, -.75, .75) : 0) + .22*Math.sin(W.t*.42 + q.n) - near*1.15 + (sx > .5 ? -.22 : .22)), pitch = W.on ? clamp((W.py - sy)*.7, -.4, .4) : 0;
      v.vy += ((yaw - v.yaw)*26 - v.vy*5)*dt; v.yaw += v.vy*dt; v.pitch += (pitch - v.pitch)*(1 - Math.exp(-dt*5)); const calm = PIECES[q.n] === 'fan' ? 2.2 : .35; v.vt += (calm + Math.abs(W.goal - W.at)*(PIECES[q.n] === 'fan' ? 26 : 3) - v.vt)*(1 - Math.exp(-dt*.9)); v.turn += v.vt*dt;
      const finger = W.on && deep > 0 ? c.at(W.px, W.py, deep) : null, R = q.high*.5;
      for (const b of beads[q.n]) {
        b.a += dt*(.35 + .2*b.tilt); const home = [q.now[0] + Math.cos(b.a)*b.r*R*1.05, q.now[1] + Math.sin(b.a*.7 + b.tilt*5)*.85*b.r*R, q.now[2] + Math.sin(b.a)*b.r*R*.8]; if (b.new) { [b.x, b.y, b.z] = home; b.new = false; }
        let k = 7, m = finger ? ease(R*1.7, R*.1, Math.hypot(finger[0] - b.x, finger[1] - b.y))*.3 : 0; const to = finger ? home.map((x, i) => mix(x, finger[i] + (i === 2 ? .25 : Math.sin(b.a*3 + i*1.6)*.17), m)) : home; k = mix(6, 20, m);
        b.vx += ((to[0] - b.x)*k - b.vx*2.6)*dt; b.vy += ((to[1] - b.y)*k - b.vy*2.6)*dt; b.vz += ((to[2] - b.z)*k - b.vz*2.6)*dt; b.x += b.vx*dt; b.y += b.vy*dt; b.z += b.vz*dt;
      }
    }
    mercury(dt, c); W.rings.forEach(x => { x[2] += dt; }); W.rings = W.rings.filter(x => x[2] < 2.2);
  };
  const press = (px, py) => {
    const c = world.cam; if (!c) return; let hit = false;
    const burst = (list, at, power) => { for (const b of list) { const d = [b.x - at[0], b.y - at[1], (b.z - at[2])*.5], l = Math.hypot(...d), f = power*Math.exp(-l*l*.35)/(l + .35); b.vx += d[0]*f; b.vy += d[1]*f + power*.12*Math.exp(-l*l*.35); b.vz += d[2]*f; } };
    [...pillars, orbit].forEach(l => burst(l, world.hand, 6)); world.waves.push({ px, py, t: 0 }); world.waves = world.waves.slice(-4);
    if (sign0 && world.at < .4) world.rings.push([...c.at(px, py, 8).slice(0, 2), 0, 1]), world.rings = world.rings.slice(-4);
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
  };
  const letterhead = (c, flip) => {                      // sinks into the floor as the visitor walks on
    if (!sign0 || world.at > .75) return; const u = use(programs.logo), k = ease(.08, .64, world.at), r = new Float32Array(16); world.rings.forEach((x, i) => r.set(x, i*4)); common(u, c, flip); bind(0, envT); bind(1, logoT); bind(2, bevelT); gl.uniform1i(u.logo, 1); gl.uniform1i(u.bevel, 2);
    gl.uniform4f(u.at, sign0.p[0], sign0.p[1] - k*(sign0.p[1] + sign0.h*.6), sign0.p[2], k); gl.uniform2f(u.size, sign0.w, sign0.h); gl.uniform4f(u.hand, world.hand[0], world.hand[1], sign0.p[2] + 1.1, world.glow); gl.uniform4fv(u.rings, r); gl.bindVertexArray(quad); gl.enable(gl.DEPTH_TEST);
    gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA); gl.depthMask(false); gl.uniform2f(u.size, sign0.w*1.7, sign0.h*2.1); gl.uniform1f(u.cut, -1); gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4); gl.uniform2f(u.size, sign0.w, sign0.h); gl.uniform1f(u.cut, 0); gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    gl.colorMask(false, false, false, false); gl.depthMask(true); gl.uniform1f(u.cut, .5); gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4); gl.colorMask(true, true, true, true); gl.disable(gl.BLEND);
  };
  const lens = (u, c) => { gl.uniform3fv(u.R, c.R); gl.uniform3fv(u.U, c.U); gl.uniform3fv(u.F, c.F); gl.uniform2f(u.lens, c.aspect/c.f, 1/c.f); };
  const [TX, TY] = TILES, tiles = { data: new ArrayBuffer(TX*TY*44), many: new Uint8Array(TX*TY), lists: new Uint8Array(TX*TY*32), vao: gl.createVertexArray(), buffer: gl.createBuffer() }, floats = new Float32Array(tiles.data), bytes = new Uint8Array(tiles.data);
  gl.bindVertexArray(tiles.vao); gl.bindBuffer(gl.ARRAY_BUFFER, tiles.buffer); gl.bufferData(gl.ARRAY_BUFFER, tiles.data.byteLength, gl.DYNAMIC_DRAW); [0, 1, 2, 3].forEach(i => { gl.enableVertexAttribArray(i); gl.vertexAttribDivisor(i, 1); }); gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 44, 0); gl.vertexAttribIPointer(1, 4, gl.UNSIGNED_INT, 44, 8); gl.vertexAttribIPointer(3, 4, gl.UNSIGNED_INT, 44, 24); gl.vertexAttribPointer(2, 1, gl.FLOAT, false, 44, 40);
  const liquid = (c, flip, tw, th) => {
    if (!pour.n) return; tiles.many.fill(0); const cell = (v, n) => clamp(Math.floor((v*.5 + .5)*n), 0, n - 1);
    for (let i = 0; i < pour.n; i++) { const [xa, ya, za, ra] = pour.from.subarray(i*4, i*4 + 4), [xb, yb, zb, rb] = pour.to.subarray(i*4, i*4 + 4), x = (xa + xb)/2, y = (ya + yb)/2, z = (za + zb)/2, r = Math.max(ra, rb % 8 - 1, pour.by[i*4 + 3]) + Math.hypot(xa - xb, ya - yb, za - zb)/2 + Math.hypot(...[0, 1, 2].map(j => pour.by[i*4 + j] - [x, y, z][j]))*.5, d = [x - c.eye[0], y*flip - c.eye[1], z - c.eye[2]], dot = v => d[0]*v[0] + d[1]*v[1] + d[2]*v[2], deep = dot(c.F), R = r + pour.reach*.82; if (R <= 0 || deep < -R) continue; let x0 = -1, y0 = -1, x1 = 1, y1 = 1; if (deep > R*1.02) { const edge = (s, side, f) => (s*deep + side*R*Math.sqrt(s*s + deep*deep - R*R))/(deep*deep - R*R)*f, sx = dot(c.R), sy = dot(c.U); x0 = edge(sx, -1, c.f/c.aspect); x1 = edge(sx, 1, c.f/c.aspect); y0 = edge(sy, -1, c.f); y1 = edge(sy, 1, c.f); if (x0 > 1 || x1 < -1 || y0 > 1 || y1 < -1) continue; }
      for (let a = cell(y0, TY), a1 = cell(y1, TY); a <= a1; a++) for (let b = cell(x0, TX), b1 = cell(x1, TX); b <= b1; b++) { const t = a*TX + b; if (tiles.many[t] < 32) tiles.lists[t*32 + tiles.many[t]++] = i; } }
    let n = 0; for (let t = 0; t < TX*TY; t++) if (tiles.many[t]) { floats[n*11] = t % TX; floats[n*11 + 1] = Math.floor(t/TX); bytes.set(tiles.lists.subarray(t*32, t*32 + 32), n*44 + 8); floats[n*11 + 10] = tiles.many[t]; n++; }
    if (!n) return; gl.bindVertexArray(tiles.vao); gl.bindBuffer(gl.ARRAY_BUFFER, tiles.buffer); gl.bufferSubData(gl.ARRAY_BUFFER, 0, bytes.subarray(0, n*44));
    const u = use(programs.liquid); common(u, c, flip); lens(u, c); bind(0, envT); gl.uniform4fv(u.from, pour.from); gl.uniform4fv(u.by, pour.by); gl.uniform4fv(u.to, pour.to); gl.uniform1i(u.count, pour.n); gl.uniform1f(u.reach, pour.reach); gl.uniform1f(u.px, 2/(c.f*th)); gl.uniform1f(u.rich, flip > 0 && scale > .6 ? 1 : 0); gl.uniform2f(u.screen, tw, th); gl.uniform4f(u.hand, world.hand[0], world.hand[1] + .5, world.hand[2] + 1.2, world.glow);
    gl.enable(gl.DEPTH_TEST); gl.depthMask(true); gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA); gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, 4, n); gl.disable(gl.BLEND);
  };
  // where something of a section is on the screen now: held sections stand still for a while, everything else moves with the page
  const moved = x => { const d = (world.y ?? x.top) - x.top; return -Math.sign(d)*Math.max(Math.abs(d) - (x.hold ?? 0), 0); };
  const mirrors = c => css.stops.forEach((x, i) => {
    if (!x.screen || !shots[x.name] || Math.abs(world.at - i) > .8) return; const off = moved(x), b = x.screen, k = w/css.w, open = ease(.40, .04, Math.abs(off)/css.h)*ease(.70, .45, Math.abs(world.at - i)); if (open < .03) return;
    const u = use(programs.mirror); common(u, c, 1); lens(u, c); bind(0, envT); bind(1, shots[x.name]); gl.uniform1i(u.shot, 1); gl.uniform2f(u.screen, w, h); gl.uniform4f(u.box, (b.x + b.w/2)*k, (b.y + b.h/2 + off)*k, b.w/2*k, b.h/2*k); gl.uniform1f(u.unit, k*clamp(b.w/560, .55, 1.1)); gl.uniform1f(u.open, open); gl.uniform1f(u.seed, i*1.37);
    gl.uniform2f(u.hand, (world.px*css.w - b.x - b.w/2)*k, (world.py*css.h - b.y - b.h/2 - off)*k); const dx = Math.max(Math.abs(world.px*css.w - b.x - b.w/2) - b.w/2, 0), dy = Math.max(Math.abs(world.py*css.h - b.y - b.h/2 - off) - b.h/2, 0); gl.uniform1f(u.press, world.glow*ease(90, 0, Math.hypot(dx, dy)));
    const e = 90*k; gl.enable(gl.SCISSOR_TEST); gl.scissor(Math.max(0, b.x*k - e), Math.max(0, h - (b.y + b.h + off)*k - e), b.w*k + 2*e, b.h*k + 2*e); gl.bindVertexArray(none); gl.drawArrays(gl.TRIANGLES, 0, 3); gl.disable(gl.SCISSOR_TEST);
  });
  const hush = () => {
    const u = use(programs.hush);    const box = new Float32Array(12), much = new Float32Array(3); let n = 0;
    css.stops.map((x, i) => [x, Math.abs(world.at - i)]).filter(([x]) => x.text).sort((a, b) => a[1] - b[1]).slice(0, 3).forEach(([x]) => { const b = x.text, off = moved(x); box.set([(b.x + b.w/2)/css.w, 1 - (b.y + b.h/2 + off)/css.h, b.w/2/css.h, b.h/2/css.h], n*4); much[n++] = .965*ease(1.15, .55, Math.abs(off)/css.h); });
    gl.uniform4fv(u.calm, box); gl.uniform1fv(u.quiet, much); gl.uniform1f(u.tall, w/h); gl.bindVertexArray(none); gl.drawArrays(gl.TRIANGLES, 0, 3);
  };
  const solid = (u, q) => {
    const m = pieces[PIECES[q.n]], v = spin[q.n], k = q.high/2/1.5, a = v.yaw, b = v.pitch, e = PIECES[q.n] === 'hourglass' ? Math.PI*ease(-.62, -.06, world.at - q.stop) : 0, ca = Math.cos(a), sa = Math.sin(a), cb = Math.cos(b), sb = Math.sin(b), ce = Math.cos(e), se = Math.sin(e);
    const X = [ca, 0, -sa], Y = [sa*sb, cb, ca*sb], Z = [sa*cb, -sb, ca*cb], x = X.map((_, i) => X[i]*ce + Y[i]*se), y = X.map((_, i) => -X[i]*se + Y[i]*ce);
    gl.uniformMatrix4fv(u.model, false, [...x.map(t => t*k), 0, ...y.map(t => t*k), 0, ...Z.map(t => t*k), 0, ...q.now, 1]); gl.uniform4fv(u.fit, m.fit); gl.uniform1f(u.turn, v.turn); gl.uniform4fv(u.axle, AXLES[PIECES[q.n]] ?? [0, 0, 1, 0]); gl.bindVertexArray(m.vao); gl.drawElements(gl.TRIANGLES, m.count, m.type, 0);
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
    letterhead(c, -1); liquid(c, -1, s.mirror.w, s.mirror.h);
    gl.bindFramebuffer(gl.FRAMEBUFFER, s.multi); gl.viewport(0, 0, w, h); gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT); scene(c, 1);
    let u = use(programs.floor); common(u, c, 1); bind(1, s.mirror.t); bind(2, pond[0].t); gl.uniform1i(u.mirror, 1); gl.uniform1i(u.wave, 2); gl.uniform2f(u.screen, w, h); gl.uniform3fv(u.right, c.R); const l = Math.hypot(c.F[0], c.F[2]); gl.uniform3f(u.ahead, c.F[0]/l, 0, c.F[2]/l); gl.uniform1f(u.tall, c.aspect); gl.bindVertexArray(pool); gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    letterhead(c, 1); liquid(c, 1, w, h);
    gl.enable(gl.BLEND); gl.depthMask(false); gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    if (pieces) { u = use(programs.solid); common(u, c, 1); gl.uniform1f(u.ghost, 1); gl.uniform1i(u.kind, 2); bind(1, lightT.bay); gl.uniform1i(u.light, 1); for (const q of places) if (q.show && q.now && PIECES[q.n] === 'hourglass') solid(u, q); }
    if (scale > .6) { u = use(programs.shaft); common(u, c, 1); gl.bindVertexArray(quad); gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, 4, BAYS*6); }
    u = use(programs.dust); common(u, c, 1); gl.uniform1f(u.dot, h*.012); gl.bindVertexArray(none); gl.drawArrays(gl.POINTS, 0, 260);
    gl.disable(gl.DEPTH_TEST); hush(); mirrors(c); gl.depthMask(true); gl.disable(gl.BLEND);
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
    const dt = Math.min(gap, 50)/1000; if (shown) world.dawn = Math.min(1, world.dawn + dt/2.2); live(dt); ripple(dt); draw();
  };
  canvas.addEventListener('webglcontextlost', e => { e.preventDefault(); dead = true; tell('off'); });
  return m => {
    if ('y' in m) world.y = m.y;
    if (m.size) { css = m.size; world.y = m.size.y; for (const x of css.stops) if (x.screen) show(x.name, x.screen.url); world.goal = m.size.at ?? world.goal; size(); if (!running) wake(); }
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
