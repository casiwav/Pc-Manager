// The drop of mercury on Home: spheres that melt into each other, ray marched, reflecting the church of fosheptic.xyz.
// Compiled to Mercury.ps by scripts/Build-Shaders.ps1. Pixel shader 3.0, the newest that WPF takes.
sampler2D Input : register(s0);
sampler2D Room : register(s1);        // the church as seen from its middle, all the way round

float Time : register(c0);
float2 Pointer : register(c1);        // where the hand is, in the units of the drop
float Reach : register(c2);           // how much the hand is felt, 0..1
float Splash : register(c3);          // 1 right after a click, then back to 0
float4 Glow : register(c4);           // light from below: the colour says how the PC is doing
float Aspect : register(c5);
float Pixel : register(c6);           // size of one pixel in the units of the drop

static const float FLOOR = -.80;
static const float K = 8.5;

float3 room(float3 d)
{
    float2 at = float2((atan2(d.x, -d.z)*.15915494 + .5)*.994 + .003, .5 - asin(clamp(d.y, -1, 1))*.31830989);
    float c = tex2Dlod(Room, float4(at, 0, 0)).r;
    return c*c*float3(.95, .98, 1.03);
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 q = float2((uv.x*2 - 1)*Aspect, 1 - uv.y*2)*1.0;
    float fade = 1;
    if (q.y < FLOOR)                  // the wet floor shows it upside down
    {
        float deep = FLOOR - q.y;
        q.x += sin(deep*46 - Time*1.3)*.022*(1 + deep*2) + sin(deep*19 + Time*.8)*.012;
        q.y = FLOOR + deep*1.5 + .02;
        fade = .42*saturate(1 - deep*2.6);
    }

    float t = Time, wide = 1 + Splash*.55;
    float4 s[7];
    s[0] = float4(0, .015*sin(t*.9), 0, .40 - Splash*.07);
    s[1] = float4(float3(cos(t*.41), sin(t*.53)*.75, sin(t*.41)*.6)*.46*wide, .19);
    s[2] = float4(float3(cos(t*.33 + 2.1), sin(t*.47 + 1.2)*.8, sin(t*.33 + 2.1)*.6)*.50*wide, .16);
    s[3] = float4(float3(cos(-t*.37 + 4.2), sin(t*.39 + 3.4)*.8, sin(-t*.37 + 4.2)*.6)*.52*wide, .14);
    s[4] = float4(float3(cos(-t*.51 + 1.0), sin(t*.61 + 5.0)*.85, sin(-t*.51 + 1.0)*.5)*.60*wide, .085);
    s[5] = float4(float3(sin(t*.29)*.5, -.42 - .16*sin(t*.63), .1)*wide, .10);
    s[6] = float4(float3(cos(t*.27 + 3.)*.55, .50 + .12*sin(t*.57 + 2.), -.1)*wide, .075);
    [unroll] for (int i = 1; i < 7; i++)   // it leans towards the hand, but nothing follows the hand
    {
        float2 to = Pointer - s[i].xy;
        s[i].xy += to*Reach*.34*exp(-dot(to, to)*2.2);
    }

    float3 e = float3(0, 0, -3.2), d = normalize(float3(q, 3.2));
    float b = dot(e, d), c = dot(e, e) - 1.35*1.35, h = b*b - c;
    if (h <= 0) return 0;
    float at = -b - sqrt(h), end = -b + sqrt(h), graze = 9, where = at, hit = 0;
    float3 g = 0;
    [loop] for (int n = 0; n < 60; n++)
    {
        float3 p = e + d*at, sum = 0;
        float total = 0;
        [unroll] for (int j = 0; j < 7; j++)
        {
            float3 m = p - s[j].xyz;
            float l = length(m), w = exp(-K*(l - s[j].w));
            total += w; sum += m*(w/l);
        }
        float away = -log(total)/K;
        if (away < graze) { graze = away; where = at; g = sum; }
        if (away < .0007) { hit = 1; break; }
        at += away*.95;
        if (at > end) break;
    }
    float solid = hit > 0 ? 1 : saturate(1 - graze/Pixel);
    if (solid <= 0) return 0;

    float3 P = e + d*where, N = normalize(g);
    float2 hand = P.xy - Pointer;     // rings on the surface around the hand and around a click
    float far = length(hand) + 1e-4;
    float ring = Reach*.10*sin(far*26 - Time*7)*exp(-far*5) + Splash*.35*sin(far*20 - (1 - Splash)*16)*exp(-far*1.6);
    N = normalize(N + float3(hand/far*ring, 0)
        + .035*float3(sin(P.y*9 + t*1.1 + P.z*5), sin(P.x*8 - t*.9 + P.z*4), 0));
    float face = dot(N, d);
    if (face > 0) N = normalize(N - d*face*1.02);
    float3 r = reflect(d, N);

    float3 col = room(r)*2.1;
    col += float3(.92, .97, 1.05)*(.02 + .30*smoothstep(-.1, .8, r.y) + .06*smoothstep(-.2, -.95, r.y));   // dark at the horizon, as chrome is
    col += float3(.92, .97, 1.04)*(.55*smoothstep(.78, .92, r.y + .25*sin(r.x*2.5))        // a long lamp overhead
        + .55*smoothstep(.09, 0, abs(r.x*.8 + r.y*.35 - .62))*smoothstep(-.4, .3, r.y)      // and a strip on either side
        + .32*smoothstep(.07, 0, abs(r.x*.9 - r.y*.25 + .70))*smoothstep(-.5, .2, r.y));
    float below = smoothstep(-.12, .85, -r.y*.9 + r.x*.25)*saturate(Glow.a);         // coloured light on the metal, not paint
    col = lerp(col, dot(col, .45)*Glow.rgb*2.4 + Glow.rgb*.10, below);
    // The lobes shade the body between them.
    col *= .62 + .38*saturate(dot(N, normalize(P + float3(0, 0, -.15)))*1.2);
    float edge = pow(1 + min(face, 0), 4);
    col = lerp(col, .16 + .5*room(float3(r.x, abs(r.y), r.z)), edge*.8);
    if (hit == 0) col *= .55;
    col = col/(1 + col*.18);
    solid *= fade;
    return float4(saturate(col)*solid, solid);
}
