// The islands past the terrain (World/FarIslands, MECHANICS.md M22.10): the horizon baked round a point, its light, and what
// the sea mirrors of it. Include after WeatherFog.hlsl.
#ifndef SAILINGGAME_FAR_ISLANDS
#define SAILINGGAME_FAR_ISLANDS

#define FAR_COLUMNS 8192.0
#define FAR_RIDGES 6
Texture2D<float4> _FarHorizon, _FarHorizonWas;   // x: the slope up to the top, y: its distance, km, z: sunlit, w: the shore before it, km
float4 _FarOrigin;   // xy: where _FarHorizon was baked, world xz; zw: _FarHorizonWas
float4 _FarSky;      // rgb: the sky's light on them, for the mirror (once a frame, not per pixel)
#define FAR_WIDE 88000.0   // FarLand.WideSide
Texture2D<float2> _FarLandWide;   // the same of all the land of the horizon, over FAR_WIDE
Texture2D<float2> _FarLand;   // the land that has models: height, distance to it, m (FarLand.LandMap); it stands in the world
float4 _FarLandRect; // xy: its corner, world xz; z: 1 / side; w: the highest, m
float4 _FarHole;     // the terrain: xy its middle, world xz; z: half the side
float4 _FarInfo;     // x: 1 in use; y: the new one's share; z: the highest slope; w: 1 mirrored in the sea

// How far a layer of the horizon is, about, m (FarLand.Layers)
static const float FarLayers[FAR_RIDGES] = { 11000, 16000, 20500, 26000, 32500, 40000 };

float FarColumn(float2 dir) { return (atan2(dir.x, dir.y) / 6.2831853 + 0.5) * FAR_COLUMNS - 0.5; }

float4 FarRow(Texture2D<float4> tex, float u, int row)
{
    float at = floor(u);
    int a = (int)(at - FAR_COLUMNS * floor(at / FAR_COLUMNS)), b = a + 1 == (int)FAR_COLUMNS ? 0 : a + 1;
    float4 l = tex.Load(int3(a, row, 0)), r = tex.Load(int3(b, row, 0));
    // two islands side by side do not run into each other
    return abs(l.y - r.y) > 0.4 * min(l.y, r.y) || min(l.x, r.x) < -0.0035 ? (u - at < 0.5 ? l : r) : lerp(l, r, u - at);
}

// The land's own colour. cover — r: rock, g: sand, b: grass, the rest woods
half3 FarAlbedo(half3 cover)
{
    half3 c = lerp(half3(0.063h, 0.112h, 0.038h), half3(0.095h, 0.125h, 0.045h), cover.b);
    c = lerp(c, half3(0.090h, 0.094h, 0.080h), cover.r);
    return lerp(c, half3(0.46h, 0.35h, 0.20h), cover.g);
}

half3 FarLit(half3 cover, half sunlit, half shade, half3 fromSky)
{
    // woods shade themselves: a part of the light is lost between the crowns
    half open = lerp(0.34h, 0.85h, max(cover.r, cover.g));   // by the real land beside it (the user's shot, 2026-12-23)
    return FarAlbedo(cover) * open * (fromSky + _MainLightColor.rgb * CloudGapTint(shade) * (shade * sunlit));
}

half3 FarLit(half3 cover, half sunlit, half shade)
{
    half3 sky = SampleSH(half3(0, 1, 0)), side = (SampleSH(half3(1, 0, 0)) + SampleSH(half3(-1, 0, 0)) + SampleSH(half3(0, 0, 1)) + SampleSH(half3(0, 0, -1))) * 0.25h;
    return FarLit(cover, sunlit, shade, (sky + side) * 0.5h);
}

// The share of its own light that comes through the haze, as LandFog
// (past 5 km the haze thickens half as fast: the woods stay green to the horizon)
half FarClear(float way)
{
    return lerp((half)exp2(-unity_FogParams.x * (way - 0.5 * max(way - 5000.0, 0.0))), 1.0h, (half)_LandHaze.y);
}

half3 FarHaze(half3 color, float3 V, float way)
{
    return lerp(LandFogColor(V, (half)smoothstep(3000.0, 9000.0, way)), color, FarClear(way));
}

// Depth past the camera's far plane: kept in order, before the sea there (OceanPinToFarPlane pins it at 1e-7)
float FarDepth(float z, float w)
{
#if UNITY_REVERSED_Z
    return max(z, 2.5e-6 * w + 0.01 * _ProjectionParams.y);   // Unity's sky lies at ≈ 1e-6
#else
    return min(z, (1.0 - 5e-6) * w - 0.01 * _ProjectionParams.y);
#endif
}

// How much of the sun reaches a place past the land round it (0…1): a few steps towards the sun over the land's map
half FarSunShade(float3 at)
{
    float flat = length(_MainLightPosition.xz);
    if (flat < 0.05) return 1.0h;
    float rise = _MainLightPosition.y / flat, lit = 1.0;
    float2 uv = (at.xz - _FarLandRect.xy) * _FarLandRect.z, step = _MainLightPosition.xz / flat * _FarLandRect.z;
    static const float ways[6] = { 70, 160, 340, 680, 1300, 2400 };
    [unroll] for (int i = 0; i < 6; i++)
    {
        float t = ways[i], over = at.y + rise * t - _FarLand.SampleLevel(sampler_LinearClamp, uv + step * t, log2(1.0 + t / 90.0)).x;
        lit = min(lit, over / (6.0 + 0.05 * t) + 0.75);
    }
    return (half)saturate(lit);
}

float4 _FarMurk;   // FarIslands.Murk (x: how thick at the thickest, y: its brightness); none in foggy weather, LandVapour is there then
// The colour of the damp air over the far woods: the sky's light, greyed, none of the sun's — it darkens and does not glow
half3 FarMurk()
{
    half3 sky = SampleSH(half3(0, 1, 0));
    return lerp(dot(sky, half3(0.2126h, 0.7152h, 0.0722h)).xxx, sky, 0.6h) * (half)_FarMurk.y;
}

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

// The cover of an island without a model: woods with meadows in patches that stand in the world, rock on the high tops only
// (rock mixed in everywhere made the silhouettes brown beside the green models: the user's shot, 2026-12-23)
half3 FarFace(float2 xz, float height, half sand)
{
    return half3(0.8 * smoothstep(220.0, 550.0, height), sand, 0.9 * smoothstep(0.4, 0.8, FarPatch(xz / 330.0 + height / 45.0)));
}

// The shoals past the terrain (the user, 2026-12-23: they ended in a straight line at its edge). x: how far the sea has gone
// over to them, over the terrain's last 400 m; y: how deep it is there, m — by the distance to the shore, in patches
float2 FarShoal(float2 xz)
{
    float2 rim = abs(xz - _FarHole.xy);
    float past = max(rim.x, rim.y) - _FarHole.z;
    if (_FarInfo.w < 0.5 || past < -400.0) return float2(0, 0);
    float2 uv = (xz - _FarLandRect.xy) * _FarLandRect.z;
    float off = any(abs(uv - 0.5) > 0.499) ? 1000.0 : _FarLand.SampleLevel(sampler_LinearClamp, uv, 0.0).y;
    // a shelf in blotches of sand and weed, as the real one, gone by ≈ 700 m
    float deep = 2.0 + off * 0.05;
    [branch] if (off < 900.0) deep += (10.0 * smoothstep(0.35, 0.65, 0.55 * FarPatch(xz / 130.0) + 0.45 * FarPatch(xz / 42.0))) * smoothstep(10.0, 120.0, off);
    return float2(smoothstep(-400.0, -20.0, past), deep);
}

// What the sea's mirror shows along R: the sky given, or an island before it. The ray goes over the maps of the land, the near
// one and past it the wide one. They stand in the world: nothing here knows where the camera is, so the mirror stays with its
// island however the camera moves. Over open sea it jumps to the nearest land at once: a step or two, and it is above them all
half3 FarInMirror(float3 pos, float3 R, half3 sky)
{
    const float soft = 0.004;
    float flat = max(length(R.xz), 1e-3), slope = R.y / flat;
    float2 dir = R.xz / flat;
    float t = 0.0, best = -1.0, at = 0.0, lod = 0.0;
    [loop] for (int i = 0; i < 64; i++)
    {
        float y = t * (slope + t / 12720000.0);   // with the Earth's curve
        if (y > _FarLandRect.w) break;
        float2 p = pos.xz + dir * t, near = (p - _FarLandRect.xy) * _FarLandRect.z, wide = p / FAR_WIDE + 0.5;
        bool isNear = all(abs(near - 0.5) < 0.499);
        if (!isNear && any(abs(wide - 0.5) > 0.499)) break;
        float cell = isNear ? 21.6 : 86.0;
        float2 m;
        [branch] if (isNear) m = _FarLand.SampleLevel(sampler_LinearClamp, near, lod);
        else m = _FarLandWide.SampleLevel(sampler_LinearClamp, wide, max(lod - 2.0, 0.0));
        float over = (m.x - y) / max(t, 60.0);
        if (m.x > 0.5 && over > best) { best = over; at = t; }
        if (best > soft) break;
        // on by the finest of its steps, by the height left over the ground, or to the nearest land; the next place is read as
        // wide as the finest step there (by the numbers of Tools/MapGenPreview --farmirror: no ray misses)
        float walk = max(cell, t * 0.07), step = max(walk, (y - m.x) * 0.7), leap = m.y * 0.95 - cell * 0.7;
        if (leap > step) { step = leap; walk = max(cell, min(step, (t + step) * 0.07)); }
        t += step;
        lod = max(log2(walk / 21.6) - 1.0, 0.0);
    }
    half held = (half)smoothstep(-soft, soft, best);
    [branch] if (held > 0.01h)
    {
        float2 p = pos.xz + dir * at, near = (p - _FarLandRect.xy) * _FarLandRect.z;
        bool isNear = all(abs(near - 0.5) < 0.495);
        float2 uv = isNear ? near : p / FAR_WIDE + 0.5;
        float e = isNear ? 30.0 : 90.0, de = isNear ? e * _FarLandRect.z : e / FAR_WIDE;
        float3 h;
        [branch] if (isNear) h = float3(_FarLand.SampleLevel(sampler_LinearClamp, uv, 0.0).x, _FarLand.SampleLevel(sampler_LinearClamp, uv + float2(de, 0), 0.0).x, _FarLand.SampleLevel(sampler_LinearClamp, uv + float2(0, de), 0.0).x);
        else h = float3(_FarLandWide.SampleLevel(sampler_LinearClamp, uv, 0.0).x, _FarLandWide.SampleLevel(sampler_LinearClamp, uv + float2(de, 0), 0.0).x, _FarLandWide.SampleLevel(sampler_LinearClamp, uv + float2(0, de), 0.0).x);
        float3 n = normalize(float3(h.x - h.y, e, h.x - h.z));
        half3 land = isNear ? half3(smoothstep(0.8, 0.6, n.y), saturate(1.0 - h.x / 6.0), 0.3) : FarFace(p, h.x, (half)saturate(1.0 - h.x / 6.0));
        // the haze by the horizon is the sky there itself
        sky = lerp(sky, FarLit(land, (half)saturate(dot(n, _MainLightPosition.xyz)), 1.0h, (half3)_FarSky.rgb), held * FarClear(at));
    }
    return sky;
}
#endif
