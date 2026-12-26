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
float4 s[7] : register(c7);           // the spheres: middle and size. MercuryView moves them once per picture

static const float FLOOR = -.80;
static const float K = 8.5;
static const float BLEND = .25;        // log(7)/K and a little for the soft edge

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

    float3 e = float3(0, 0, -3.2), d = normalize(float3(q, 3.2));

    // Outside of all spheres grown by log(7)/K there is no metal, so most of the picture ends here.
    float at = 99, end = 0;
    [unroll] for (int i = 0; i < 7; i++)
    {
        float3 o = e - s[i].xyz;
        float b = dot(o, d), r = s[i].w + BLEND, h = b*b - dot(o, o) + r*r;
        if (h > 0)
        {
            h = sqrt(h);
            at = min(at, -b - h);
            end = max(end, h - b);
        }
    }
    if (at >= end) return 0;
    float graze = 9, where = at, hit = 0;
    [loop] for (int n = 0; n < 60; n++)
    {
        float3 p = e + d*at;
        float total = 0;
        [unroll] for (int j = 0; j < 7; j++)
        {
            total += exp(K*(s[j].w - length(p - s[j].xyz)));
        }
        float away = -log(total)/K;
        if (away < graze) { graze = away; where = at; }
        if (away < .0007) { hit = 1; break; }
        at += away*.95;
        if (at > end) break;
    }
    float solid = hit > 0 ? 1 : saturate(1 - graze/Pixel);
    if (solid <= 0) return 0;

    float3 P = e + d*where, N = 0;
    [unroll] for (int k = 0; k < 7; k++)
    {
        float3 m = P - s[k].xyz;
        float l = length(m);
        N += m*(exp(K*(s[k].w - l))/l);
    }
    N = normalize(N);
    float2 hand = P.xy - Pointer;     // rings on the surface around the hand and around a click
    float far = length(hand) + 1e-4;
    float ring = Reach*.10*sin(far*26 - Time*7)*exp(-far*5) + Splash*.35*sin(far*20 - (1 - Splash)*16)*exp(-far*1.6);
    N = normalize(N + float3(hand/far*ring, 0)
        + .035*float3(sin(P.y*9 + Time*1.1 + P.z*5), sin(P.x*8 - Time*.9 + P.z*4), 0));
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
