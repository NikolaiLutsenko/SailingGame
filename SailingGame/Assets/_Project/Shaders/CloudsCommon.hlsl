// The clouds' shape (Weather/WeatherClouds), shared by the cloud pass and the compute (the shadow). 2.5D clouds: only
// the body is a 2D map; everything finer is 3D, a fractal of balls on balls (cauliflower), 2026-12-09:
//   1. the body (1–3 km): the coverage map over the sea; a point is inside where the coverage is above a threshold that
//      grows with the share of the layer's height: a wide round dome, the edges of the base rounded off;
//   2. towers (~500 m), 3. towers on towers (~150 m), 4. billows (~40 m): the same tiling 3D noise at three scales,
//      each pushing the surface out at its balls' centres and in between them, each only on its parent's bulges.
//      They bulge every way: up, sideways and (weaker) down, so the base is not a flat plate. (The first try had the
//      towers in 2D: every bump stood as a column from the base to the top — curtains, not cauliflower.)
// A cloud's age (in the map) grows the towers (young — smooth, mature — towering) and lets a dissolving one fray.
// The finer levels fade with the distance (smaller than a pixel they only flicker). Plain HLSL: no URP includes.
#ifndef SAILINGGAME_CLOUDS_COMMON
#define SAILINGGAME_CLOUDS_COMMON

#include "LightningLight.hlsl"

// r: coverage; g: the age (0..1 of its life) of the cloud there; b: how tall the clouds there may grow above the base, as
// the layer's thickness / that height (1; a tenth where a cumulonimbus stands); a: the cumulonimbus's share (0 off them).
// Not the height itself: between a texel of a small cloud (much coverage, 1 km) and one of a cumulonimbus's thin edge
// (little coverage, 10 km) the filter made much coverage at 5 km — tall spikes round the big ones (2026-12-10)
Texture2D<float4> _CloudMap;
Texture2D<float4> _CloudMapFar;   // the same, coarser, to the far clouds near the horizon
Texture3D<float> _CloudDetail;    // tiling Worley noise: 0 at the balls' centres, high between them
Texture3D<float2> _CloudErosion;  // fine tiling noise for the edges: r — wisps (Perlin fBm), g — billows (Worley, 1 at centres)
SamplerState cloud_linear_clamp_sampler;
SamplerState cloud_linear_repeat_sampler;

float4 _CloudMapRect;       // xy: world xz of the map's corner; z: 1 / its size, m
float4 _CloudMapFarRect;    // the same for the far map
float4 _CloudFar;           // x: the near map gives way to the far one from here, m; y: ... fully by here; z: the farthest
                            // cloud, m; w: 0
float4 _CloudLayer;         // x: base height, m; y: the tallest top above the base, m; z: extinction, 1/m; w: edge sharpness
float4 _CloudNoiseScale;    // x, y, z: 1 / noise tile of the towers, small towers, billows, m
float4 _CloudNoiseAmount;   // x, y, z: how far each pushes the surface (coverage); w: how much the base's edge is rounded
float4 _CloudNoiseFade;     // x: small towers gone by, m; y: billows gone by, m; z: edge sharpness near the camera;
                            // w: back to the layer's sharpness (_CloudLayer.w) by this distance, m
float4 _CloudNoiseOffset;   // xyz: where the noise has moved (with the air, and rising), m
float4 _CloudErode;         // x: 1 / the edges' noise tile, m; y: how much of the edge it thins; z: gone by this
                            // distance, m; w: how far the billows' noise bends it (tile shares)
float4 _CloudReflect;       // rgb: the clouds' undersides as the sea mirrors them (in the sky cube's units); a: 1 / haze, m (0 = off)
float4 _CloudWisp;          // x: how far wisps reach out past the surface (coverage); y: their density
// The cumulonimbus's anvils (the compute's Anvils, M17.7): r — how much anvil 0..1; g — its top; b — its bottom, m above
// the sea; a — how far its root (over the main tower's core) hangs below its own bottom, m. All × r (CloudAnvilAt
// divides). One map over the far square, built in the drifting air (they do not change: rebuilt now and then)
Texture2D<float4> _CloudAnvil;
float4 _CloudAnvilRect;     // xy: world xz of its corner; z: 1 / its side, m
float4 _CloudAnvilInfo;     // x: 1 when there is any anvil; y: the lowest an anvil's slab (with its lumps) reaches, m;
                            // z: the highest an anvil's top reaches; w: a first guess of a slab's middle, m
float4 _CloudStorm;         // x: the tallest top above the base, m (the layer's or a cumulonimbus's): the march's ceiling;
                            // y: 0; z: 1 — the
                            // cumulonimbus coarse (TEMPORARY probe, F11 "Storm coarse / fine")
float4 _CloudBase;          // x: a big cloud's base sags this far below a small one's, m; y: bases vary ± this, m;
                            // z: 1 / the tile of that variation, m

// Coverage, age, height and the cumulonimbus share at a point of the sea (no cloud outside the map)
float4 CloudMapAt(float2 xz)
{
    float2 uv = (xz - _CloudMapRect.xy) * _CloudMapRect.z;
    if (any(uv < 0.0) || any(uv > 1.0)) return float4(0.0, 0.0, 1.0, 0.0);
    return _CloudMap.SampleLevel(cloud_linear_clamp_sampler, uv, 0);
}

// The map at a point a ray reaches at distance t: the near map (156 m a texel), then the far one (390 m) for the very
// far clouds, blended between (E1, 2026-12-09)
float4 CloudMapFarAt(float2 xz)
{
    float2 uv = (xz - _CloudMapFarRect.xy) * _CloudMapFarRect.z;
    if (any(uv < 0.0) || any(uv > 1.0)) return float4(0.0, 0.0, 1.0, 0.0);
    return _CloudMapFar.SampleLevel(cloud_linear_clamp_sampler, uv, 0);
}

float4 CloudMapAtDistance(float2 xz, float t)
{
    // (real branches: flattened, every read took both maps — 2026-12-09)
    float4 m;
    [branch] if (t <= _CloudFar.x) m = CloudMapAt(xz);
    else
    {
        m = CloudMapFarAt(xz);
        [branch] if (t < _CloudFar.y) m = lerp(CloudMapAt(xz), m, (t - _CloudFar.x) / (_CloudFar.y - _CloudFar.x));
    }
    return m;
}

// The coverage a point at this share of the layer's height needs to be inside a cloud: a round dome, and near the base
// a little more (the base's edge rounds off instead of ending in a sharp rim)
float CloudThreshold(float hf)
{
    float low = 1.0 - saturate(hf / 0.25);
    return 0.06 + 0.94 * pow(abs(hf), 1.3) + _CloudNoiseAmount.w * low * low;
}

// ... and back (the dome only): the share of the height the top reaches over this coverage
float CloudTopShare(float coverage) { return pow(saturate((coverage - 0.06) / 0.94), 1.0 / 1.3); }

float CloudBottom(float above) { return saturate(above / 150.0); }

// How far below the layer's base this cloud's base hangs, m (E1 step 4, 2026-12-09: the bases were one flat plane):
// a big cloud (high coverage) sags in the middle, and bases differ from cloud to cloud (a slow 2D pattern over the sea).
// The tops stay where they were: the dome stretches down
float CloudBaseDrop(float coverage, float vary01)
{
    return _CloudBase.x * smoothstep(0.25, 0.8, coverage) + _CloudBase.y * vary01;
}

float CloudBaseVary(float2 xz)   // 0..1, the same tiling noise read flat at a big scale
{
    return _CloudDetail.SampleLevel(cloud_linear_repeat_sampler, float3(xz * _CloudBase.z, 0.37), 0);
}

// How tall the clouds at a map point may grow above the base, m: the layer's thickness, a cumulonimbus's where one stands
float CloudHeight(float4 m) { return _CloudLayer.y / max(m.z, 1e-3); }

// Density 0..1 from the map alone, with the bases' sag but not their variation (the shadow, far light)
float CloudShapeK(float4 m, float h, float sharpness)
{
    float drop = CloudBaseDrop(m.x, 0.5);
    float above = h - _CloudLayer.x + drop;
    float hf = above / (CloudHeight(m) + drop);
    if (hf < 0.0 || hf > 1.0) return 0.0;
    return saturate((m.x - CloudThreshold(hf)) * sharpness) * CloudBottom(above);
}

float CloudShape(float4 m, float h) { return CloudShapeK(m, h, _CloudLayer.w); }

// A tall cloud (a cumulonimbus) keeps the 3D levels' push in metres, not in coverage (E2R round 2, 2026-12-09, the user:
// on a cloud 10 km tall the towers and billows came out as sand, and pushed its surface ~3 km — the march crossed that
// band in fine steps, +7 ms): their push × the layer's thickness / the cloud's height; 1 on the base clouds
float CloudTallK(float4 m) { return clamp(m.z, 1e-3, 1.0); }

// The lumps on a tall cloud: one more level, ~1.5 km balls (a 6 km tile), its push growing with the height
float CloudLumpAmount(float k) { return 0.3 * (1.0 - k); }

// How far the 3D levels can push the surface out: the cheap test before the full density must not miss them
float CloudReach() { return 0.45 * (_CloudNoiseAmount.x + _CloudNoiseAmount.y + _CloudNoiseAmount.z) + _CloudWisp.x; }
float CloudReachAt(float4 m) { float k = CloudTallK(m); return CloudReach() * k + 0.45 * CloudLumpAmount(k); }

// Each level reads the same tiling noise turned another way (2026-12-09: only scaled, the levels lined up on one
// grid and the noise looked the same everywhere). Rotations about tilted axes, not about one of x/y/z
static const float3x3 CloudRot3 = float3x3( 0.788, -0.461,  0.408,
                                            0.578,  0.775, -0.256,
                                           -0.198,  0.432,  0.880);
static const float3x3 CloudRot4 = float3x3( 0.433,  0.746, -0.506,
                                           -0.835,  0.535,  0.129,
                                            0.367,  0.396,  0.842);
static const float3x3 CloudRotE = float3x3(-0.276,  0.659,  0.700,
                                            0.902,  0.420, -0.100,
                                           -0.360,  0.624, -0.694);

// (A cumulonimbus's sideways bend — its map read ±200–300 m aside by height, from the first round — taken out
// 2026-12-09: with its lumps on the lower walls and its base lumpy, the user found it better without)

float CloudBall(float3 p, float scale, float3 shift)
{
    return 1.0 - _CloudDetail.SampleLevel(cloud_linear_repeat_sampler, p * scale + shift, 0);   // 1 at a ball's centre
}

// The full density at a point: the body, then levels 2–4. Also gives how deep in a crevice the point is (0..1)
float CloudDensity(float3 p, float h, float4 m, float distance, out float crevice)
{
    crevice = 0.0;
    if (m.x <= 0.0) return 0.0;
    float vary = CloudBaseVary(p.xz + _CloudNoiseOffset.xz);   // moves with the air, as the rest of the noise
    // The noise bent by the slow 9 km pattern: on a wide base (high coverage) the towers' 2 km tile showed as a coarse
    // repeating texture (2026-12-09)
    float3 q = p + _CloudNoiseOffset.xyz + float3(1.0, 0.3, -0.8) * ((vary - 0.5) * 1600.0);
    float k = CloudTallK(m);
    // A tall cloud's lumps (~1.5 km balls) — read first: they shape its base too
    float bL = 0.55;
    [branch] if (k < 0.999) bL = CloudBall(mul(CloudRotE, q), _CloudNoiseScale.x / 3.0, float3(0.71, 0.23, 0.37));
    float drop = CloudBaseDrop(m.x, vary);
    // Its base not one flat plate (2026-12-09, the user: too flat below): the lumps sag and lift it ± ~270 m
    drop += (bL - 0.55) * 600.0 * (1.0 - k);
    float above = h - _CloudLayer.x + drop;
    float hf = above / (CloudHeight(m) + drop);
    if (hf < 0.0 || hf > 1.0) return 0.0;
    // The base's zones by the base layer's thickness, not the cloud's own height: on a cumulonimbus 4 km tall a quarter
    // of it left the lower kilometre a smooth stood-up outline, its texture stretched into streaks (E2R, 2026-12-09)
    float hb = above / (_CloudLayer.y + drop);
    float age = m.y;
    float grow = 0.35 + 0.65 * smoothstep(0.1, 0.5, age);   // towers rise as the cloud matures
    float dissolve = smoothstep(0.65, 1.0, age);
    // The base bulges much less than the sides and the top: with crisp edges 0.55 hung bellies under some clouds
    // (2026-12-09; was 0.4 → 0.55 → 0.3)
    float side = lerp(0.3, 1.0, saturate(hb * 4.0));
    // The finer levels keep more on the base: texture, not bellies (small towers 45%, billows 70%)
    float sideMid = lerp(0.45, 1.0, saturate(hb * 4.0));
    float sideFine = lerp(0.7, 1.0, saturate(hb * 4.0));
    // The cumulonimbus coarse (2026-12-09, the user: cheaper): no towers on towers, billows, edge erosion or wisps on it
    // (by its share in the map, so the base clouds next to it keep theirs) — ~3 noise reads a step instead of ~6, in
    // the march and in the light toward the sun alike; its lumps and towers shape it. (A softer edge with long steps on
    // its surface too drew horizontal lines on it — the user's screenshot; taken back)
    float coarse = saturate(m.w * 5.0) * _CloudStorm.z;
    float fine3 = saturate(1.0 - distance / _CloudNoiseFade.x) * (1.0 - coarse);
    float fine4 = saturate(1.0 - distance / _CloudNoiseFade.y) * (1.0 - coarse);

    float cov = m.x;
    // The lumps on its sides from 100–500 m up (were from 10–30% of its height, the lower 1–3 km a stood-up outline —
    // the user: walls too straight; on the base itself they stacked it into terraces, first round)
    // Only where the cloud is there (× its coverage ×2): on its low skirt (0.1 at 10 km) a lump's push stood up as a
    // column 2–3 km tall where hardly any cloud was (2026-12-09, the user's screenshot)
    cov += (bL - 0.55) * CloudLumpAmount(k) * smoothstep(100.0, 500.0, above) * saturate(m.x * 2.0);
    // Its foot's edge rounded off over the first 700 m (first round: a right angle with the flat base). Only near its
    // edge (a low share): inside, the low parts would get holes in the base
    float foot = 1.0 - saturate(above / 700.0);
    cov -= 0.35 * foot * foot * saturate(m.w * 20.0) * (1.0 - saturate(m.w * 2.5)) * (1.0 - k);
    float b2 = CloudBall(q, _CloudNoiseScale.x, float3(0.0, 0.0, 0.0));
    cov += (b2 - 0.55) * _CloudNoiseAmount.x * grow * side * k;
    float on2 = saturate(b2 * 2.0 - 0.6);                   // the towers on the towers sit on the towers' bulges
    // (real branches: a ?: read both 3D noises past their fade too)
    float b3 = 0.55;
    [branch] if (fine3 > 0.0) b3 = CloudBall(mul(CloudRot3, q), _CloudNoiseScale.y, float3(0.31, 0.17, 0.73));
    cov += (b3 - 0.55) * _CloudNoiseAmount.y * on2 * grow * sideMid * fine3 * k;
    float on3 = on2 * saturate(b3 * 2.0 - 0.6);
    float b4 = 0.55;
    [branch] if (fine4 > 0.0) b4 = CloudBall(mul(CloudRot4, q), _CloudNoiseScale.z, float3(0.59, 0.83, 0.11));
    cov += (b4 - 0.55) * _CloudNoiseAmount.z * lerp(0.5, 1.0, on3) * sideFine * fine4 * k;
    // A dissolving cloud shrinks, thins and frays. The fraying reads two levels turned different ways and averaged
    // (2026-12-09: eaten along one noise's cell walls, a dissolving cloud showed a lattice)
    float fray = 0.0;
    [branch] if (dissolve > 0.0)
    {
        float e = CloudBall(mul(CloudRotE, q), _CloudNoiseScale.y * 1.7, float3(0.13, 0.47, 0.29));
        fray = 1.0 - 0.5 * (e + lerp(0.55, b4, fine4));
    }
    cov -= dissolve * (0.08 + fray * 0.18) * k;

    // The edges (E1, 2026-12-09, after Nubis): a fine noise, bent by the billows so it does not lie on a grid, thins
    // the outer band of the cloud — the sides turn see-through and ragged, the inside stays solid. Wisps at the base,
    // small billows higher up. Only near (finer than a pixel further away)
    float fineE = saturate(1.0 - distance / _CloudErode.z) * (1.0 - coarse);
    float erode = 0.0, detail = 0.5;
    // A crisp surface near: at the layer's sharpness the edge was a fog ~150 m deep, and the 40–150 m balls drowned
    // in it (E1 step 4, 2026-12-09). Far, the soft edge stays (a crisp one there would only flicker)
    float sharp = lerp(_CloudNoiseFade.z, _CloudLayer.w, saturate(distance / _CloudNoiseFade.w));
    float threshold = CloudThreshold(hf);
    // Deep inside the noise changes nothing (issue #58, step 3): it moves the excess by ≤ 0.025 and thins only the
    // outer band (excess < 1/3), and the density there is full (excess × sharp ≥ 1) — not read
    float excess0 = (cov - threshold) / k - 0.025;
    bool deep = excess0 >= max(1.0 / 3.0, 1.0 / max(sharp, 1e-3));   // the edges' noise not read deep inside (issue #58)
    [branch] if (fineE > 0.0 && !deep)
    {
        float3 warp = (float3(b4, b3, b4) - 0.55) * _CloudErode.w;
        float2 n = _CloudErosion.SampleLevel(cloud_linear_repeat_sampler, mul(CloudRot3, q) * _CloudErode.x + warp, 0);
        detail = lerp(n.x, 1.0 - n.y, saturate(hf * 2.5));         // high where the edge is eaten
        cov -= (detail - 0.5) * 0.05 * fineE * k;                  // the outline itself, a little
        erode = detail * _CloudErode.y * fineE;
    }

    // Deep between the towers, and (near) between the billows too
    crevice = saturate((0.55 - lerp(b2, b3, fine3)) * 2.5);
    crevice = max(crevice, saturate((0.5 - b4) * 2.0) * on2 * fine4 * 0.6);
    // Not on the base: from below the towers' crevice pattern printed itself on a wide flat base as dark blotches
    // (2026-12-09, overcast)
    crevice *= lerp(0.15, 1.0, saturate(hb * 3.0));
    // In the base clouds' units (÷ k): the edge's sharpness, its band and the wisps' reach the same in metres
    float excess = (cov - threshold) / k;
    float d = saturate(excess * sharp);
    float band = 1.0 - saturate(excess * 3.0);   // the outer band (as wide as the old soft edge); 0 deep inside
    d *= saturate(1.0 - erode * band * 2.0);
    // Past the surface: thin wisps and small puffs reach out of the cloud (2026-12-09, the user: details going
    // beyond the cloud's bounds), thinning to nothing at _CloudWisp.x out
    [branch] if (excess < 0.0 && fineE > 0.0)
    {
        float outside = saturate(1.0 + excess / _CloudWisp.x);
        float wisp = saturate((0.55 - detail) * 4.0) * outside * outside * _CloudWisp.y * fineE;
        d = max(d, wisp);
    }
    return d * CloudBottom(above) * (1.0 - 0.5 * dissolve);
}

// The anvil at a point of the sea (0 off its map)
float4 CloudAnvilAt(float2 xz)
{
    float2 uv = (xz - _CloudAnvilRect.xy) * _CloudAnvilRect.z;
    float4 a = 0.0;
    [branch] if (all(uv >= 0.0) && all(uv <= 1.0)) a = _CloudAnvil.SampleLevel(cloud_linear_clamp_sampler, uv, 0);
    // Its heights are stored × how much (premultiplied): at the edge the filter blended a top of 11 km with an empty
    // texel's 0, the slab sank to any height there — vertical walls under the edges (the user's screenshot 2026-12-09)
    a.yzw /= max(a.x, 1e-4);
    return a;
}

// Could an anvil be here (the cheap test before its density; its lumps reach this far)?
bool CloudAnvilNear(float4 a, float h) { return a.x > 0.001 && h > a.z - 1500.0 && h < a.y + 150.0; }

// The anvil's slab, soft, without its noise (density 0..1): for the light through it
float CloudAnvilSoft(float4 a, float h)
{
    return saturate(a.x * 3.0) * saturate((h - a.z) / 300.0) * saturate((a.y - h) / 150.0) * 0.7;
}

// An anvil's density: a slab under its top — the top flat and smooth, the bottom lumpy and ragged, thinning and fraying
// toward the edges. Big soft features only (the first round, the user: on a 30 km anvil ~350 m lumps, then ~600 m ones,
// read as plain noise): ~3 km lobes (12 km tile) swell the slab and the underside (±700 m) and bite its edges; ~1.2 km
// swells (5 km tile) faintly (±200 m). The top flat, a gentle swell only; the surfaces soft (300 / 200 m)
// The root reaches down only to the tower's top here (towerTop, m; 2026-12-09, the user's screenshot: where the tower
// stood lower or the heads' noise left a gap, the root hung on its own — vertical walls under the head's edge)
float CloudAnvilDensity(float3 p, float h, float4 a, float towerTop)
{
    float bottom = max(a.z, min(a.z + a.w, towerTop));
    float top = a.y, thick = max(a.y - bottom, 1.0);
    float3 q = p + _CloudNoiseOffset.xyz * 0.5;
    float big = CloudBall(mul(CloudRotE, q), 1.0 / 12000.0, float3(0.37, 0.71, 0.19));
    float mid = CloudBall(q, 1.0 / 5000.0, float3(0.21, 0.63, 0.14));
    thick *= lerp(0.65, 1.25, big);
    float b = top - thick - (big - 0.5) * 1400.0 - (mid - 0.5) * 400.0;
    float t = top + (big - 0.5) * 300.0;
    float d = saturate((h - b) / 300.0) * saturate((t - h) / 200.0);
    d *= saturate(a.x * 3.0 + (big - 0.5) * 1.4 + (mid - 0.5) * 0.25 - 0.1);
    return d * 0.7;
}

// The light's way through the anvil itself toward the sun, density × m (three steps to 4 km)
float CloudAnvilSunDepth(float3 p, float h, float3 L)
{
    const float ks[3] = { 400.0, 1500.0, 4000.0 };
    const float ws[3] = { 600.0, 1500.0, 3000.0 };
    float od = 0.0;
    [unroll] for (int i = 0; i < 3; i++)
        od += CloudAnvilSoft(CloudAnvilAt(p.xz + L.xz * ks[i]), h + L.y * ks[i]) * ws[i];
    return od;
}

// An anvil's shade on what lies under it (the sea, the clouds below, the tower's top), density × m along the way to the
// sun (step 2, 2026-12-09): where the way meets the slab's middle, the slab's thickness above the point ÷ the sun's
// height. Two reads: one at a guess of the middle, one at the middle found there
float CloudAnvilOver(float2 xz, float h, float3 L)
{
    float od = 0.0;
    [branch] if (_CloudAnvilInfo.x > 0.0 && h < _CloudAnvilInfo.z)
    {
        float ly = max(L.y, 0.06);
        float2 slope = L.xz / ly;
        float4 a = CloudAnvilAt(xz + slope * max(_CloudAnvilInfo.w - h, 0.0));
        float mid = a.x > 0.001 ? 0.5 * (a.y + a.z) : _CloudAnvilInfo.w;
        a = CloudAnvilAt(xz + slope * max(mid - h, 0.0));
        float thick = max(a.y - max(h, a.z), 0.0);
        od = saturate(a.x * 3.0) * 0.7 * thick / ly;
    }
    return od;
}

// The sea's mirror of the clouds (2026-12-09, the user: the water mirrored the clear sky above the clouds): where the
// reflected ray meets the clouds' lower part, their undersides (a flat colour from WeatherClouds), sunk into the sky
// with the distance. Read from the cloud maps alone: cheap, no 3D detail (a rough sea blurs it anyway)
half3 CloudReflection(float3 pos, float3 R, half3 sky)
{
    if (_CloudReflect.a <= 0.0 || R.y <= 0.01) return sky;
    float h = _CloudLayer.x + _CloudLayer.y * 0.15;
    float t = max(h - pos.y, 0.0) / R.y;
    float4 m = CloudMapAtDistance(pos.xz + R.xz * t, t);
    float a = saturate(CloudShapeK(m, h, 2.0) * 1.5) * exp(-t * _CloudReflect.a);
    float3 under = _CloudReflect.rgb;
    float3 streak = 0.0;
    [branch] if (_FlashInfo.x > 0.5)   // lightning: on the cloud mirrored here, and the bolt itself
    {
        under += FlashLight(float3(pos.xz + R.xz * t, h).xzy);
        streak = FlashStreak(pos, R);
    }
    return (half3)min(lerp(sky, under, a) + streak, 60.0);
}

// #118: the same mirror from the maps of it the clouds' compute builds with each cloud map (WeatherClouds.compute Map,
// _MirrorOut): one byte a point holds CloudShapeK at the undersides' height, so the sea reads 1 byte, not 8, and does not
// work the shape out (the reads of a wavy mirror scatter over the map: the big map missed the cache, ~1 ms of the sea)
Texture2D<float> _CloudMirror;
Texture2D<float> _CloudMirrorFar;

float CloudMirrorNear(float2 xz)
{
    float2 uv = (xz - _CloudMapRect.xy) * _CloudMapRect.z;
    if (any(uv < 0.0) || any(uv > 1.0)) return 0.0;
    return _CloudMirror.SampleLevel(cloud_linear_clamp_sampler, uv, 0);
}

float CloudMirrorFar(float2 xz)
{
    float2 uv = (xz - _CloudMapFarRect.xy) * _CloudMapFarRect.z;
    if (any(uv < 0.0) || any(uv > 1.0)) return 0.0;
    return _CloudMirrorFar.SampleLevel(cloud_linear_clamp_sampler, uv, 0);
}

half3 CloudReflectionMap(float3 pos, float3 R, half3 sky)
{
    if (_CloudReflect.a <= 0.0 || R.y <= 0.01) return sky;
    [branch] if (_FlashInfo.x > 0.5) return CloudReflection(pos, R, sky);   // lightning: the full way, as before
    float h = _CloudLayer.x + _CloudLayer.y * 0.15;
    float t = max(h - pos.y, 0.0) / R.y;
    float2 xz = pos.xz + R.xz * t;
    float a;
    [branch] if (t <= _CloudFar.x) a = CloudMirrorNear(xz);
    else
    {
        a = CloudMirrorFar(xz);
        [branch] if (t < _CloudFar.y) a = lerp(CloudMirrorNear(xz), a, (t - _CloudFar.x) / (_CloudFar.y - _CloudFar.x));
    }
    a *= exp(-t * _CloudReflect.a);
    return (half3)min(lerp(sky, (half3)_CloudReflect.rgb, a), 60.0);
}

// How much cloud there is straight above a point inside one, m (darkens the bases of tall clouds)
float CloudAbove(float4 m, float h)
{
    float height = CloudHeight(m);
    float hf = (h - _CloudLayer.x) / height;
    return max(CloudTopShare(m.x) - hf, 0.0) * height;
}

#endif
