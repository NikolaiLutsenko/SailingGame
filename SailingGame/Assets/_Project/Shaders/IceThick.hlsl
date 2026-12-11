// How thick the floes lie (World/IceField.FloesAt is the same, MECHANICS.md M21.1): the battle's map, and past its edge
// the map mirrored with no open water any more. Everything is set for all by World/IceRenderer.
#ifndef ICE_THICK_INCLUDED
#define ICE_THICK_INCLUDED

Texture2D<float> _IceDensityTex;        // its own sampler: mirrored
SamplerState sampler_IceDensityTex;
float4 _IceDensityRect;                 // xy: world xz of the map's corner; z: 1 / its size, m

float IceThick(float2 xz)
{
    float2 uv = (xz - _IceDensityRect.xy) * _IceDensityRect.z;
    float thick = _IceDensityTex.SampleLevel(sampler_IceDensityTex, uv, 0);
    float2 past = max(-uv, uv - 1.0);
    return lerp(thick, 0.55 + 0.4 * thick, smoothstep(0.0, 500.0, max(past.x, past.y) / _IceDensityRect.z));
}
#endif
