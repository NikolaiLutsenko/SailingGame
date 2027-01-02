// The icebergs upside down under the sea (World/IceRenderer.Flip, MECHANICS.md M21.6), as the far islands (FarIslands.hlsl):
// the simplest models drawn once more, the sea reads its mirror of them there. Unlike the islands they may stand right by
// the eye, where a ripple moves the picture less than far away: so the picture also tells how far the ice is.
#ifndef ICE_MIRROR_INCLUDED
#define ICE_MIRROR_INCLUDED

Texture2D<float4> _IceFlipped;      // light, a: covers
Texture2D<float> _IceFlippedWay;    // m from the eye to the picture, × a
float4 _IceFlipInfo;                // x: on; y: the steepest look down that can meet them, as a slope; z: the sea's height

float2 IceFlippedAt(float3 pos, float3 R, float t)
{
    float3 p = pos + R * t;
    p.y = 2.0 * _IceFlipInfo.z - p.y;
    float4 cs = TransformWorldToHClip(p);
    return ComputeScreenPos(cs).xy / max(cs.w, 1e-3);
}

// What the sea at pos, dist from the eye, mirrors along R (premultiplied, a: covers)
half4 IceFlipped(float3 pos, float3 R, float dist)
{
    // how far the ice is that stands here without the ripples, or else far along the ray
    float4 cs = TransformWorldToHClip(pos);
    float2 uv = ComputeScreenPos(cs).xy / max(cs.w, 1e-3);
    float covers = _IceFlipped.SampleLevel(sampler_LinearClamp, uv, 0).a;
    [branch] if (covers < 0.1)
    {
        uv = IceFlippedAt(pos, R, 8000.0);
        covers = _IceFlipped.SampleLevel(sampler_LinearClamp, uv, 0).a;
        [branch] if (covers < 0.1) return 0.0h;
    }
    float t = _IceFlippedWay.SampleLevel(sampler_LinearClamp, uv, 0) / covers - dist;
    if (t <= 0.0) return 0.0h;      // this water lies behind the ice
    return (half4)_IceFlipped.SampleLevel(sampler_LinearClamp, IceFlippedAt(pos, R, t), 0);
}
#endif
