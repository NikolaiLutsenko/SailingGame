#ifndef SAILINGGAME_RIG_FADE_INCLUDED
#define SAILINGGAME_RIG_FADE_INCLUDED

// The player's rig (masts, yards, ropes, sails) thins out where it stands between the camera and an enemy ship
// (RigSeeThrough sets the globals). A dithered cut-out, so the shaders stay opaque: depth, shadows and the SRP batcher
// all keep working, and the shadow passes don't call it (the rig still throws its full shadow).
// A renderer takes part only with bit 1 of its shader user value set (Renderer.SetShaderUserValue).
// Needs Core.hlsl first.

float4 _RigFadeSpots[4];    // per enemy: xy = centre, zw = half size; on the camera's image plane (view x/-z, y/-z)
float4 _RigFadeDepths;      // per enemy: its distance along the view (only what is nearer is thinned)
float4 _RigFadeWeights;     // per enemy: how far its spot has faded in, 0..1
float  _RigFadeOpacity;     // what is left of the rig inside a spot, 0..1
float  _RigFadeSoftness;    // soft edge, in half sizes

// Even noise with no clumps and no grid (the user, 2026-12-30: "not a chessboard"): a pixel's dice less its neighbours', spread
// evenly over 0 … 1. It stands on the screen: changing by the frame it would flicker, there is no TAA
float RigFadeDice(float2 p) { p = frac(p * float2(0.1031, 0.1030)); p += dot(p, p.yx + 33.33); return frac((p.x + p.y) * p.x); }
float RigFadeNoise(float2 p)
{
    p = floor(p);
    float own = RigFadeDice(p) - 0.25 * (RigFadeDice(p + float2(1, 0)) + RigFadeDice(p - float2(1, 0)) + RigFadeDice(p + float2(0, 1)) + RigFadeDice(p - float2(0, 1)));
    return 1.0 / (1.0 + exp(-5.27 * own));   // 1.7 / its deviation, 0.323
}

void RigFadeClipWS(float4 positionCS, float3 positionWS)
{
    if ((unity_RendererUserValue & 1u) == 0u) return;
    if (dot(_RigFadeWeights, 1.0) <= 0.0) return;

    float3 v = mul(UNITY_MATRIX_V, float4(positionWS, 1.0)).xyz;
    float depth = -v.z;
    if (depth <= 1e-3) return;
    float2 p = v.xy / depth;

    float fade = 0.0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float4 s = _RigFadeSpots[k];
        float2 q = (p - s.xy) / max(s.zw, 1e-5);
        float d = length(q);                // an oval, 1 at its edge
        float inside = 1.0 - smoothstep(1.0, 1.0 + _RigFadeSoftness, d);
        inside *= step(depth, _RigFadeDepths[k]);
        fade = max(fade, inside * _RigFadeWeights[k]);
    }
    if (fade <= 0.0) return;

    float alpha = lerp(1.0, _RigFadeOpacity, fade);
    clip(alpha - RigFadeNoise(positionCS.xy));
}

// Where the world position isn't at hand: rebuilt from the pixel and its depth
void RigFadeClip(float4 positionCS)
{
    if ((unity_RendererUserValue & 1u) == 0u) return;
    if (dot(_RigFadeWeights, 1.0) <= 0.0) return;
    float2 uv = GetNormalizedScreenSpaceUV(positionCS.xy);
    float3 positionWS = ComputeWorldSpacePosition(uv, positionCS.z, UNITY_MATRIX_I_VP);
    RigFadeClipWS(positionCS, positionWS);
}

#endif
