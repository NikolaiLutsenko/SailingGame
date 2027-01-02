// Ice riding the waves as one stiff piece (MECHANICS.md M21.9): the middling floes and the small icebergs. Needs
// OceanCommon.hlsl.
#ifndef ICE_RIDE_INCLUDED
#define ICE_RIDE_INCLUDED

float _IceRideOff;      // 1: PerfSweep measures what the riding costs

// The sea's height, without the waves shorter than `wide` (they pass under a thing that wide and do not move it)
float IceSwell(float2 xz, float wide)
{
    float2 lod = max(0.0, log2(max(wide, 0.1) * 256.0 / _OceanLengthScales.xy));
    return SAMPLE_TEXTURE2D_ARRAY_LOD(_OceanDisplacement, sampler_OceanDisplacement, xz / _OceanLengthScales.x, 0, lod.x).y
         + SAMPLE_TEXTURE2D_ARRAY_LOD(_OceanDisplacement, sampler_OceanDisplacement, xz / _OceanLengthScales.y, 1, lod.y).y;
}

// How high the sea lifts it (x) and how it tips it (yz: the slope along world x and z); dies out far from the camera
float3 IceRide(float2 centre, float radius)
{
    float far = distance(_WorldSpaceCameraPos.xz, centre), share = 1.0 - smoothstep(1200.0, 1800.0, far);
    if (share <= 0.0 || _IceRideOff > 0.5) return 0.0;
    float e = radius * 0.6, wide = radius * 0.8;
    float a = IceSwell(centre - float2(e, 0), wide), b = IceSwell(centre + float2(e, 0), wide);
    float c = IceSwell(centre - float2(0, e), wide), d = IceSwell(centre + float2(0, e), wide);
    return float3(0.25 * (a + b + c + d), clamp(float2(b - a, d - c) / (2.0 * e), -0.12, 0.12)) * share;
}

// A point of it, from its middle at the sea, and a normal, tipped by a small slope
void IceTip(float2 slope, inout float3 r, inout float3 n)
{
    r += float3(-slope.x * r.y, dot(slope, r.xz), -slope.y * r.y);
    n = normalize(n + float3(-slope.x * n.y, dot(slope, n.xz), -slope.y * n.y));
}
#endif
