// The islands past the terrain (World/FarIslands, MECHANICS.md M22.10): the horizon baked round a point, its light, and what
// the sea mirrors of it. Include after WeatherFog.hlsl.
#ifndef SAILINGGAME_FAR_ISLANDS
#define SAILINGGAME_FAR_ISLANDS

#define FAR_COLUMNS 8192.0
#define FAR_RIDGES 6
Texture2D<float4> _FarHorizon, _FarHorizonWas;   // x: the slope up to the top, y: its distance, km, z: sunlit, w: the shore before it, km
float4 _FarOrigin;   // xy: where _FarHorizon was baked, world xz; zw: _FarHorizonWas
float4 _FarSectors[16];   // the horizon in 64 sectors (FarSector): the highest slope an island may be mirrored at there
float4 _FarSky;      // rgb: the sky's light on them, for the mirror (once a frame, not per pixel)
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
    half3 c = lerp(half3(0.060h, 0.100h, 0.036h), half3(0.095h, 0.125h, 0.045h), cover.b);
    c = lerp(c, half3(0.090h, 0.094h, 0.080h), cover.r);
    return lerp(c, half3(0.46h, 0.35h, 0.20h), cover.g);
}

half3 FarLit(half3 cover, half sunlit, half shade, half3 fromSky)
{
    // woods shade themselves: a part of the light is lost between the crowns
    half open = lerp(0.30h, 0.85h, max(cover.r, cover.g));   // by the real land beside it (the user's shot, 2026-12-23)
    return FarAlbedo(cover) * open * (fromSky + _MainLightColor.rgb * CloudGapTint(shade) * (shade * sunlit));
}

half3 FarLit(half3 cover, half sunlit, half shade)
{
    half3 sky = SampleSH(half3(0, 1, 0)), side = (SampleSH(half3(1, 0, 0)) + SampleSH(half3(-1, 0, 0)) + SampleSH(half3(0, 0, 1)) + SampleSH(half3(0, 0, -1))) * 0.25h;
    return FarLit(cover, sunlit, shade, (sky + side) * 0.5h);
}

// The share of its own light that comes through the haze, as LandFog
half FarClear(float way)
{
    return lerp((half)exp2(-unity_FogParams.x * way), 1.0h, (half)_LandHaze.y);
}

half3 FarHaze(half3 color, float3 V, float way)
{
    half3 fogC = WeatherFogColor(V);
    fogC = lerp(fogC, dot(fogC, half3(0.2126h, 0.7152h, 0.0722h)).xxx, (half)_LandHaze.x);
    return lerp(fogC, color, FarClear(way));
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

// 0…63 round the horizon without trigonometry: from the south by the west (FarLand.Sector)
int FarSector(float2 v)
{
    float p = v.x / (abs(v.x) + abs(v.y) + 1e-6);
    return min((int)((v.y < 0.0 ? (p <= 0.0 ? -p : 4.0 - p) : 2.0 + p) * 16.0), 63);
}

static const half3 FarFace = half3(0.15, 0, 0);   // a silhouette's cover: woods and some rock

// What the sea's mirror shows along R: the sky given, or an island before it
half3 FarInMirror(float3 pos, float3 R, half3 sky)
{
    const float soft = 0.004;
    float flat = max(length(R.xz), 1e-3), slope = R.y / flat;
    float2 dir = R.xz / flat, S = pos.xz - _FarOrigin.xy;
    // most of the horizon is empty: nothing is read there
    float2 q = S + dir * 12000.0;
    int sector = FarSector(q);
    half3 seen = sky;
    [branch] if (slope < _FarSectors[sector >> 2][sector & 3])
    {
    // the island was baked from another point: how far it is, then its column from here. By a guessed distance alone the
    // mirror stood still while the camera moved and jumped with every new bake
    float u = FarColumn(q), aside = dot(S, float2(dir.y, -dir.x)) * (FAR_COLUMNS / 6.2831853);
    float there = max(_FarHorizon.Load(int3((int)(u + 0.5) & 8191, FAR_RIDGES, 0)).y * 1000.0, 1000.0);
    float4 v = _FarHorizon.Load(int3((int)(u + aside * (1.0 / there - 1.0 / 12000.0) + 0.5) & 8191, FAR_RIDGES, 0));
    float d = v.y * 1000.0, left = v.w * 1000.0 - dot(S, dir), way = max(d - dot(S, dir), 300.0);
    // the water behind an island has it at its back: no mirror there
    half cover = (half)smoothstep(v.x * d / way + soft, v.x * d / way - soft, slope) * (half)(v.x > -0.0035 && left > 0.0);
    // the haze by the horizon is the sky there itself
    seen = lerp(sky, FarLit(FarFace, (half)v.z, 1.0h, (half3)_FarSky.rgb), cover * FarClear(way));
    }
    return seen;
}
#endif
