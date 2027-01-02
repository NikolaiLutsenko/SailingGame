// How deep inside the nearest large floe a place is (MapGen/IceMap.FloeMask, MECHANICS.md M21.8), m: < 0 outside, no
// farther than ± 21. Set for all by World/IceRenderer; _IceMaskRect.w is 0 where there are no such floes.
#ifndef ICE_MASK_INCLUDED
#define ICE_MASK_INCLUDED

Texture2D<float> _IceMaskTex;
float4 _IceMaskRect;                    // xy: world xz of the map's corner; z: 1 / its size, m; w: 1 — on

float IceMaskDepth(SamplerState linearClamp, float2 xz)
{
    float2 uv = (xz - _IceMaskRect.xy) * _IceMaskRect.z;
    if (_IceMaskRect.w < 0.5 || any(uv < 0.0) || any(uv > 1.0)) return -21.0;
    return (_IceMaskTex.SampleLevel(linearClamp, uv, 0) * 255.0 - 128.0) / 6.0;
}

// The sea is not drawn inside a large floe, where a crest would come up through it; over its rim the waves wash
#define ICE_SEA_ENDS 2.5
#endif
