#ifndef FAR_ROCK_INCLUDED
#define FAR_ROCK_INCLUDED
// The rock of the far islands' models (Resources/FarIsland.shader), for the land too: till its own rocks have come out of the ground, it shows the
// very rock the model had there (IslandGround.hlsl, LandLikeModel; the user, 2026-12-30). FAR_ROCK_SAMPLER: repeats, trilinear.
// After Core.hlsl.
#ifndef FAR_ROCK_SAMPLER
SAMPLER(sampler_RockFar);
#define FAR_ROCK_SAMPLER sampler_RockFar
#endif
TEXTURE2D(_RockFar);
float4 _FarRockLook, _FarRockFace;   // FarIsland.shader tells of them
struct FarStone { float4 tint, turn, sides, top, look; };   // RockSkin.Paint, Lay
float3 RockFace(float3 n, float3 V) { return normalize(float3(n.x, n.y * _FarRockFace.x, n.z) + _FarRockFace.y * float3(V.x, 0.0, V.z)); }

// Smooth noise, 0…1, a cell = 1. The corners' numbers by whole numbers: by sin() a corner came out a little different from the
// two cells it belongs to, and the noise broke along their borders — squares on the land (the user's shot, 2026-12-23)
float FarHash(int2 c)
{
    uint h = (uint)c.x * 374761393u + (uint)c.y * 668265263u;
    h = (h ^ (h >> 13)) * 1274126177u;
    return ((h ^ (h >> 16)) & 0xFFFFu) / 65535.0;
}
float FarPatch(float2 p)
{
    float2 c = floor(p), f = p - c;
    int2 i = (int2)c;
    f *= f * (3.0 - 2.0 * f);
    return lerp(lerp(FarHash(i), FarHash(i + int2(1, 0)), f.x), lerp(FarHash(i + int2(0, 1)), FarHash(i + int2(1, 1)), f.x), f.y);
}

// The near rocks' faces and shadows as specks, not in their places (#358, the user: from there the edges are not read, the
// dark spots are). By the island itself from 5, 10 and 15 km: a pixel or two, a quarter of the rock dark, some of it bright. Of the
// sun only, so they are blue as shades are, and none under clouds. They lie on the rock; coming nearer, finer ones come in for
// them. The mean is 1. at — on the face, m; px — m a pixel
float4 _FarSpecks;   // y: the specks' strength on the ash, × the rock's; z: the ash's brightness, w: how much warmer
half FarSpeck(float2 at)
{
    half r = (half)FarHash((int2)floor(at)), part = (half)_FarRockLook.w;
    return r < part ? 1.0h : r > 1.0h - 0.6h * part ? -(half)_FarRockFace.w : 0.0h;
}
// by the height and along the slope, as they are seen from the sea: from above, a pixel of a slope was a long strip
half FarSpecks(float3 q, float3 n, float3 dx, float3 dy)
{
    bool side = abs(n.x) > abs(n.z);
    float2 at = side ? q.zy : q.xy;
    float px = max(length(side ? dx.zy : dx.xy), length(side ? dy.zy : dy.xy));
    float level = max(log2(px) + 0.5, 1.0), whole = floor(level), next = level - whole;
    half speck = lerp(FarSpeck(at / exp2(whole)), FarSpeck(at / exp2(whole + 1.0) + 31.7), (half)next);
    return 1.0h - (half)_FarRockLook.z * (speck - (1.0h - 0.6h * (half)_FarRockFace.w) * (half)_FarRockLook.w);
}

// The rock of RockSkin.shader at a place of the world, by the side the ground turns most; n leans by the scans' relief, as
// the skins' own faces do. One read of what is baked (Tools/Textures/RockPatches/far.py): the lean, the light
half3 RockHere(FarStone s, float3 q, float3 dx, float3 dy, inout float3 n, out half specks)
{
    float3 a = abs(n) * float3(1.0, 0.8, 1.0), T, B;
    float2 begin;
    if (a.y > max(a.x, a.z)) { T = float3(0.8, 0, 0.6); B = float3(-0.6, 0, 0.8); begin = s.top.xy; }
    else if (a.x > a.z) { T = float3(0, 0, 1); B = float3(0, 1, 0); begin = s.sides.xy; }
    else { T = float3(1, 0, 0); B = float3(0, 1, 0); begin = s.sides.zw; }
    float2 at = float2(dot(q, T), dot(q, B)), ax = float2(dot(dx, T), dot(dx, B)), ay = float2(dot(dy, T), dot(dy, B));
    half3 r = SAMPLE_TEXTURE2D_GRAD(_RockFar, FAR_ROCK_SAMPLER, float2(dot(at, s.turn.xy), dot(at, s.turn.zw)) + begin,
        float2(dot(ax, s.turn.xy), dot(ax, s.turn.zw)), float2(dot(ay, s.turn.xy), dot(ay, s.turn.zw))).rgb;
    specks = FarSpecks(q, n, dx, dy);
    float2 u = normalize(s.turn.xy), lean = (r.rg * 2.0 - 1.0) * _FarRockLook.x;   // along the patches' own ways
    n = normalize(n - T * (lean.x * u.x - lean.y * u.y) - B * (lean.x * u.y + lean.y * u.x));
    return pow(max(r.b * 2.0h, 0.02h), (half)s.look.y) * (half3)s.tint.rgb * (half)(s.look.z * (1.0 - s.look.x * _FarRockLook.y));
}
#endif
