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

// The maps: r — coverage; g — the age (0..1 of its life) of the cloud there; b — how tall the clouds here may grow above
// the base, m (the layer's thickness, or a rain cell's: E2R step 3); a — how much of it is a rain cell (0..1)
Texture2D<float4> _CloudMap;
Texture2D<float4> _CloudMapFar;   // the same, coarser, to the far clouds near the horizon
// The anvils of the cumulonimbus (E2R, 2026-12-09): r — how much anvil (0..1), g — its top, b — its bottom, m above
// the sea
Texture2D<float4> _CloudAnvil;
Texture2D<float4> _CloudAnvilFar;
float4 _CloudAnvilInfo;     // x: 1 when any cell has an anvil; y: the height the anvils' middles stand at, m
Texture3D<float> _CloudDetail;    // tiling Worley noise: 0 at the balls' centres, high between them
Texture3D<float2> _CloudErosion;  // fine tiling noise for the edges: r — wisps (Perlin fBm), g — billows (Worley, 1 at centres)
SamplerState cloud_linear_clamp_sampler;
SamplerState cloud_linear_repeat_sampler;

float4 _CloudMapRect;       // xy: world xz of the map's corner; z: 1 / its size, m
float4 _CloudMapFarRect;    // the same for the far map
float4 _CloudFar;           // x: the near map gives way to the far one from here, m; y: ... fully by here; z: the farthest
                            // cloud, m; w: the tallest any cloud stands above the base now (the layer or a rain cell), m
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
float4 _CloudLean;          // xy: how far a cloud's upper part leans downwind, m per m above the base (wind shear)
float4 _CloudBase;          // x: a big cloud's base sags this far below a small one's, m; y: bases vary ± this, m;
                            // z: 1 / the tile of that variation, m

// Coverage, age, height and rain share at a point of the sea (no cloud outside the map)
float4 CloudMapAt(float2 xz)
{
    float2 uv = (xz - _CloudMapRect.xy) * _CloudMapRect.z;
    if (any(uv < 0.0) || any(uv > 1.0)) return 0.0;
    return _CloudMap.SampleLevel(cloud_linear_clamp_sampler, uv, 0);
}

// The map at a point a ray reaches at distance t: the near map (156 m a texel), then the far one (390 m) for the very
// far clouds, blended between (E1, 2026-12-09)
float4 CloudMapFarAt(float2 xz)
{
    float2 uv = (xz - _CloudMapFarRect.xy) * _CloudMapFarRect.z;
    if (any(uv < 0.0) || any(uv > 1.0)) return 0.0;
    return _CloudMapFar.SampleLevel(cloud_linear_clamp_sampler, uv, 0);
}

float4 CloudMapAtDistance(float2 xz, float t)
{
    if (t <= _CloudFar.x) return CloudMapAt(xz);
    float4 far = CloudMapFarAt(xz);
    if (t >= _CloudFar.y) return far;
    return lerp(CloudMapAt(xz), far, (t - _CloudFar.x) / (_CloudFar.y - _CloudFar.x));
}

// The anvil at a point of the sea (the same squares as the cloud maps)
float4 CloudAnvilAtDistance(float2 xz, float t)
{
    float2 uv = (xz - _CloudMapRect.xy) * _CloudMapRect.z;
    float4 nearA = (any(uv < 0.0) || any(uv > 1.0)) ? 0.0 : _CloudAnvil.SampleLevel(cloud_linear_clamp_sampler, uv, 0);
    if (t <= _CloudFar.x) return nearA;
    float2 fuv = (xz - _CloudMapFarRect.xy) * _CloudMapFarRect.z;
    float4 farA = (any(fuv < 0.0) || any(fuv > 1.0)) ? 0.0 : _CloudAnvilFar.SampleLevel(cloud_linear_clamp_sampler, fuv, 0);
    if (t >= _CloudFar.y) return farA;
    return lerp(nearA, farA, (t - _CloudFar.x) / (_CloudFar.y - _CloudFar.x));
}

// Could an anvil be here (the cheap test before the full density)?
float CloudAnvilShape(float4 a, float h)
{
    if (a.x <= 0.001) return 0.0;
    return (h > a.z - 1500.0 && h < a.y + 150.0) ? 1.0 : 0.0;   // (the lobes reach this far)
}

// The anvil's slab, soft, without its noise (density 0..1)
float CloudAnvilSoft(float4 a, float h)
{
    return saturate(a.x * 3.0) * saturate((h - a.z) / 300.0) * saturate((a.y - h) / 150.0) * 0.7;
}

// How much anvil stands between a point and the sun (density × m):
//   - through the anvil itself along the ray, three steps to 4 km (a low sun crosses it sideways: read only straight
//     up, a back-lit anvil glowed over its dark tower, 2026-12-09);
//   - where the ray crosses the anvils' middle: an anvil shades the tower and the clouds under it
float CloudAnvilSunDepth(float3 p, float h, float3 L, float distance)
{
    if (_CloudAnvilInfo.x <= 0.0) return 0.0;
    float ly = max(L.y, 0.05);
    float od = 0.0;
    [branch] if (h > _CloudAnvilInfo.y - 3000.0)
    {
        const float ks[3] = { 400.0, 1500.0, 4000.0 };
        const float ws[3] = { 600.0, 1500.0, 3000.0 };
        [unroll] for (int i = 0; i < 3; i++)
            od += CloudAnvilSoft(CloudAnvilAtDistance(p.xz + L.xz * ks[i], distance), h + L.y * ks[i]) * ws[i];
    }
    float k = max(_CloudAnvilInfo.y - h, 0.0) / ly;
    [branch] if (k > 4000.0)
    {
        float4 a = CloudAnvilAtDistance(p.xz + L.xz * min(k, 30000.0), distance);
        od += saturate(a.x * 3.0) * max(a.y - a.z, 0.0) * 0.7 / ly;
    }
    return od;
}

// The coverage a point at this share of the layer's height needs to be inside a cloud: a round dome, and near the base
// a little more (the base's edge rounds off instead of ending in a sharp rim)
float CloudThreshold(float hf)
{
    float low = 1.0 - saturate(hf / 0.25);
    return 0.06 + 0.94 * pow(hf, 1.3) + _CloudNoiseAmount.w * low * low;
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

// Wind shear leans the clouds: higher up they stand further downwind, so a tall one overhangs its base on that side
// (E2R, 2026-12-09, the user: no overhangs). The map is read this far back at height h
// Only over the first 3 km: a tall cell's top went on leaning (1.8 km at 9 km) and its upper part stood off its body,
// cut off (2026-12-09, the user)
float2 CloudLeanAt(float h) { return _CloudLean.xy * clamp(h - _CloudLayer.x, 0.0, 3000.0); }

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

// A rain cell's map is read a little aside, by a slow 3D noise (±450 m, ~1.8 km tile): each height of it sits a little
// elsewhere, so its sides are not its map outline stood straight up — they were smooth walls with the texture drawn
// into streaks (2026-12-09). Only on the cells (the rain share): the base clouds stay as they were
// The optimisation probes (the weather overlay, 2026-12-09): x — the tall clouds' shadow on other clouds, y — the
// cells' sideways bend; 1 on, 0 off
float4 _CloudProbe;

float2 CloudCellWarp(float3 p)
{
    float3 q = (p + _CloudNoiseOffset.xyz) / 1800.0;
    float a = _CloudDetail.SampleLevel(cloud_linear_repeat_sampler, q, 0);
    float b = _CloudDetail.SampleLevel(cloud_linear_repeat_sampler, mul(CloudRot3, q) + 0.37, 0);
    return (float2(a, b) - 0.45) * 600.0;   // ±300 m (±450 set a narrow top off its tower)
}

// The map at a point of a cloud: leaned with the wind, and on a rain cell bent aside by height
float4 CloudMapAtPoint(float3 p, float h, float t)
{
    float2 xz = p.xz - CloudLeanAt(h);
    float4 m = CloudMapAtDistance(xz, t);
    [branch] if (m.w > 0.001 && _CloudProbe.y > 0.5)
        m = CloudMapAtDistance(xz - CloudCellWarp(p) * saturate(m.w * 5.0), t);
    return m;
}

// How tall the clouds at a map point may grow above the base, m: the layer's thickness, a rain cell's where one stands
float CloudHeight(float4 m) { return max(m.z, 10.0); }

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

// How far the 3D levels can push the surface out: the cheap test before the full density must not miss them
float CloudReach() { return 0.45 * (_CloudNoiseAmount.x + _CloudNoiseAmount.y + _CloudNoiseAmount.z) + _CloudWisp.x; }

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
    float drop = CloudBaseDrop(m.x, vary);
    float above = h - _CloudLayer.x + drop;
    float hf = above / (CloudHeight(m) + drop);
    if (hf < 0.0 || hf > 1.0) return 0.0;
    float age = m.y;
    // A rain cell's clouds are wilder: towers and billows push further (E2R, the user: more chaos in shape and billows)
    float wild = 1.0 + 0.6 * m.w;
    float grow = 0.35 + 0.65 * smoothstep(0.1, 0.5, age);   // towers rise as the cloud matures
    float dissolve = smoothstep(0.65, 1.0, age);
    // The base bulges much less than the sides and the top: with crisp edges 0.55 hung bellies under some clouds
    // (2026-12-09; was 0.4 → 0.55 → 0.3)
    // The base's zones by the base layer's thickness, not the cloud's own height: on a rain cell 4 km tall a quarter
    // of it left the lower kilometre a smooth stood-up outline, its texture stretched into streaks (2026-12-09)
    float hb = above / (_CloudLayer.y + drop);
    float side = lerp(0.3, 1.0, saturate(hb * 4.0));
    // The finer levels keep more on the base: texture, not bellies (small towers 45%, billows 70%)
    float sideMid = lerp(0.45, 1.0, saturate(hb * 4.0));
    float sideFine = lerp(0.7, 1.0, saturate(hb * 4.0));
    // The noise bent by the slow 9 km pattern: on a wide base (high coverage) the towers' 2 km tile showed as a coarse
    // repeating texture (2026-12-09)
    float3 q = p + _CloudNoiseOffset.xyz + float3(1.0, 0.3, -0.8) * ((vary - 0.5) * 1600.0);
    float fine3 = saturate(1.0 - distance / _CloudNoiseFade.x);
    float fine4 = saturate(1.0 - distance / _CloudNoiseFade.y);

    float b2 = CloudBall(q, _CloudNoiseScale.x, float3(0.0, 0.0, 0.0));
    float cov = m.x + (b2 - 0.55) * _CloudNoiseAmount.x * grow * side * wild;
    // A rain cell's big lumps (~1.4 km, 3D): parts bulge out at some heights and draw in at others (E2R, 2026-12-09;
    // not on the lower quarter: there they stacked the base into terraces). A bulge that grows the cell above its foot
    // stood its sides up as vertical walls (twice) — taken back
    float cellOn = saturate(m.w * 5.0);
    [branch] if (cellOn > 0.0)
    {
        float b0 = CloudBall(mul(CloudRotE, q), _CloudNoiseScale.x * 0.4, float3(0.71, 0.23, 0.37));
        cov += (b0 - 0.5) * 0.4 * m.w * smoothstep(0.25, 0.45, hf);
        // The foot's edge rounded off over the first 700 m (a right angle with the flat base looked odd). Only near the
        // edge (a low rain share): inside, the low parts of the cell would get holes in the base; and not by the share
        // itself, which is 0 right at the edge (the first try rounded everything but the edge)
        float foot = 1.0 - saturate(above / 700.0);
        float edge = saturate(m.w * 20.0) * (1.0 - saturate(m.w * 2.5));
        cov -= 0.35 * foot * foot * edge;
    }
    float on2 = saturate(b2 * 2.0 - 0.6);                   // the towers on the towers sit on the towers' bulges
    float b3 = fine3 > 0.0 ? CloudBall(mul(CloudRot3, q), _CloudNoiseScale.y, float3(0.31, 0.17, 0.73)) : 0.55;
    cov += (b3 - 0.55) * _CloudNoiseAmount.y * on2 * grow * sideMid * fine3 * wild;
    float on3 = on2 * saturate(b3 * 2.0 - 0.6);
    float b4 = fine4 > 0.0 ? CloudBall(mul(CloudRot4, q), _CloudNoiseScale.z, float3(0.59, 0.83, 0.11)) : 0.55;
    cov += (b4 - 0.55) * _CloudNoiseAmount.z * lerp(0.5, 1.0, on3) * sideFine * fine4 * wild;
    // A dissolving cloud shrinks, thins and frays. The fraying reads two levels turned different ways and averaged
    // (2026-12-09: eaten along one noise's cell walls, a dissolving cloud showed a lattice)
    float fray = 0.0;
    [branch] if (dissolve > 0.0)
    {
        float e = CloudBall(mul(CloudRotE, q), _CloudNoiseScale.y * 1.7, float3(0.13, 0.47, 0.29));
        fray = 1.0 - 0.5 * (e + lerp(0.55, b4, fine4));
    }
    cov -= dissolve * (0.08 + fray * 0.18);

    // The edges (E1, 2026-12-09, after Nubis): a fine noise, bent by the billows so it does not lie on a grid, thins
    // the outer band of the cloud — the sides turn see-through and ragged, the inside stays solid. Wisps at the base,
    // small billows higher up. Only near (finer than a pixel further away)
    float fineE = saturate(1.0 - distance / _CloudErode.z);
    float erode = 0.0, detail = 0.5;
    [branch] if (fineE > 0.0)
    {
        float3 warp = (float3(b4, b3, b4) - 0.55) * _CloudErode.w;
        float2 n = _CloudErosion.SampleLevel(cloud_linear_repeat_sampler, mul(CloudRot3, q) * _CloudErode.x + warp, 0);
        detail = lerp(n.x, 1.0 - n.y, saturate(hb * 2.5));         // high where the edge is eaten
        cov -= (detail - 0.5) * 0.05 * fineE;                      // the outline itself, a little
        erode = detail * _CloudErode.y * fineE;
    }

    // Deep between the towers, and (near) between the billows too
    crevice = saturate((0.55 - lerp(b2, b3, fine3)) * 2.5);
    crevice = max(crevice, saturate((0.5 - b4) * 2.0) * on2 * fine4 * 0.6);
    // Not on the base: from below the towers' crevice pattern printed itself on a wide flat base as dark blotches
    // (2026-12-09, overcast)
    crevice *= lerp(0.15, 1.0, saturate(hb * 3.0));
    // A crisp surface near: at the layer's sharpness the edge was a fog ~150 m deep, and the 40–150 m balls drowned
    // in it (E1 step 4, 2026-12-09). Far, the soft edge stays (a crisp one there would only flicker)
    float sharp = lerp(_CloudNoiseFade.z, _CloudLayer.w, saturate(distance / _CloudNoiseFade.w));
    float excess = cov - CloudThreshold(hf);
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

// An anvil's density: a slab under its top — the top flat and smooth, the bottom lumpy and ragged, thinning and
// fraying toward the edges (E2R, 2026-12-09)
float CloudAnvilDensity(float3 p, float h, float4 a, float distance)
{
    if (a.x <= 0.001) return 0.0;
    float top = a.y, bottom = a.z, thick = max(top - bottom, 1.0);
    if (h > top + 150.0 || h < bottom - 1500.0) return 0.0;
    // Big, soft features only (2026-12-09, the user: on a 30 km anvil the ~350 m lumps, then ~600 m ones, read as
    // plain noise): ~3 km lobes (12 km tile) swell the slab and the underside (±700 m) and bite its edges; ~1.2 km
    // swells (5 km tile) faintly (±200 m). The top flat, a gentle swell only; the surfaces soft (300 / 200 m)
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

// The sea's mirror of the clouds (2026-12-09, the user: the water mirrored the clear sky above the clouds): where the
// reflected ray meets the clouds' lower part, their undersides (a flat colour from WeatherClouds), sunk into the sky
// with the distance. Read from the cloud maps alone: cheap, no 3D detail (a rough sea blurs it anyway)
half3 CloudReflection(float3 pos, float3 R, half3 sky)
{
    if (_CloudReflect.a <= 0.0 || R.y <= 0.01) return sky;
    float h = _CloudLayer.x + _CloudLayer.y * 0.15;
    float t = max(h - pos.y, 0.0) / R.y;
    float4 m = CloudMapAtDistance(pos.xz + R.xz * t - CloudLeanAt(h), t);
    float a = saturate(CloudShapeK(m, h, 2.0) * 1.5) * exp(-t * _CloudReflect.a);
    return lerp(sky, (half3)_CloudReflect.rgb, (half)a);
}

// How much cloud there is straight above a point inside one, m (darkens the bases of tall clouds)
float CloudAbove(float4 m, float h)
{
    float height = CloudHeight(m);
    float hf = (h - _CloudLayer.x) / height;
    return max(CloudTopShare(m.x) - hf, 0.0) * height;
}

#endif
