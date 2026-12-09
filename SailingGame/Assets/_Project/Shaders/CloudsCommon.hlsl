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

Texture2D<float2> _CloudMap;      // r: coverage; g: the age (0..1 of its life) of the cloud there
Texture3D<float> _CloudDetail;    // tiling Worley noise: 0 at the balls' centres, high between them
SamplerState cloud_linear_clamp_sampler;
SamplerState cloud_linear_repeat_sampler;

float4 _CloudMapRect;       // xy: world xz of the map's corner; z: 1 / its size, m
float4 _CloudLayer;         // x: base height, m; y: the tallest top above the base, m; z: extinction, 1/m; w: edge sharpness
float4 _CloudNoiseScale;    // x, y, z: 1 / noise tile of the towers, small towers, billows, m
float4 _CloudNoiseAmount;   // x, y, z: how far each pushes the surface (coverage); w: how much the base's edge is rounded
float4 _CloudNoiseFade;     // x: small towers gone by, m; y: billows gone by, m
float4 _CloudNoiseOffset;   // xyz: where the noise has moved (with the air, and rising), m

// Coverage and age at a point of the sea (0 outside the map)
float2 CloudMapAt(float2 xz)
{
    float2 uv = (xz - _CloudMapRect.xy) * _CloudMapRect.z;
    if (any(uv < 0.0) || any(uv > 1.0)) return 0.0;
    return _CloudMap.SampleLevel(cloud_linear_clamp_sampler, uv, 0);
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

// Density 0..1 from the map's coverage alone (the shadow, far light samples)
float CloudShape(float coverage, float h)
{
    float above = h - _CloudLayer.x;
    float hf = above / _CloudLayer.y;
    if (hf < 0.0 || hf > 1.0) return 0.0;
    return saturate((coverage - CloudThreshold(hf)) * _CloudLayer.w) * CloudBottom(above);
}

// How far the 3D levels can push the surface out: the cheap test before the full density must not miss them
float CloudReach() { return 0.45 * (_CloudNoiseAmount.x + _CloudNoiseAmount.y + _CloudNoiseAmount.z); }

float CloudBall(float3 p, float scale, float3 shift)
{
    return 1.0 - _CloudDetail.SampleLevel(cloud_linear_repeat_sampler, p * scale + shift, 0);   // 1 at a ball's centre
}

// The full density at a point: the body, then levels 2–4. Also gives how deep in a crevice the point is (0..1)
float CloudDensity(float3 p, float h, float2 m, float distance, out float crevice)
{
    crevice = 0.0;
    float above = h - _CloudLayer.x;
    float hf = above / _CloudLayer.y;
    if (hf < 0.0 || hf > 1.0 || m.x <= 0.0) return 0.0;
    float age = m.y;
    float grow = 0.35 + 0.65 * smoothstep(0.1, 0.5, age);   // towers rise as the cloud matures
    float dissolve = smoothstep(0.65, 1.0, age);
    float side = lerp(0.4, 1.0, saturate(hf * 4.0));       // the base bulges less than the sides and the top
    float3 q = p + _CloudNoiseOffset.xyz;
    float fine3 = saturate(1.0 - distance / _CloudNoiseFade.x);
    float fine4 = saturate(1.0 - distance / _CloudNoiseFade.y);

    float b2 = CloudBall(q, _CloudNoiseScale.x, float3(0.0, 0.0, 0.0));
    float cov = m.x + (b2 - 0.55) * _CloudNoiseAmount.x * grow * side;
    float on2 = saturate(b2 * 2.0 - 0.6);                   // the towers on the towers sit on the towers' bulges
    float b3 = fine3 > 0.0 ? CloudBall(q * 1.3, _CloudNoiseScale.y, float3(0.31, 0.17, 0.73)) : 0.55;
    cov += (b3 - 0.55) * _CloudNoiseAmount.y * on2 * grow * side * fine3;
    float on3 = on2 * saturate(b3 * 2.0 - 0.6);
    float b4 = fine4 > 0.0 ? CloudBall(q * 1.7, _CloudNoiseScale.z, float3(0.59, 0.83, 0.11)) : 0.55;
    cov += (b4 - 0.55) * _CloudNoiseAmount.z * lerp(0.5, 1.0, on3) * side * fine4;
    cov -= dissolve * (1.0 - b4) * 0.25 * fine4;           // a dissolving cloud frays

    crevice = saturate((0.55 - lerp(b2, b3, fine3)) * 2.5);
    return saturate((cov - CloudThreshold(hf)) * _CloudLayer.w) * CloudBottom(above);
}

// How much cloud there is straight above a point inside one, m (darkens the bases of tall clouds)
float CloudAbove(float coverage, float h)
{
    float hf = (h - _CloudLayer.x) / _CloudLayer.y;
    return max(CloudTopShare(coverage) - hf, 0.0) * _CloudLayer.y;
}

#endif
