#ifndef SAILING_DEPTH_EDGE
#define SAILING_DEPTH_EDGE
// An edge of something, for what is laid over the picture by the depth (SeaFog, Rain; after DeclareDepthTexture.hlsl).
// The picture's pixel there is blended of the two sides (MSAA), the depth knows one of them: a mast's outline under the
// sky's thin fog stayed dark, and a rope thinner than a pixel, caught by the depth now and then, blinked (2026-12-10). The
// 3×3 pixels round tell how much of each side there is.
// end: how far this pixel's own thing is, m, along dir; back: how far the ray goes where nothing stands
bool DepthEdge(float2 uv, float end, float3 dir, float back, out float nearEnd, out float farEnd, out float nearShare)
{
    float along = max(dot(dir, -UNITY_MATRIX_V[2].xyz), 0.05);
    // Four gathers, each of the 2×2 pixels round a corner of this one: w (0, 0), z (1, 0), x (0, 1), y (1, 1)
    float2 h = 0.5 * _CameraDepthTexture_TexelSize.xy;
    float4 a = GATHER_RED_TEXTURE2D_X(_CameraDepthTexture, sampler_PointClamp, uv - h);
    float4 b = GATHER_RED_TEXTURE2D_X(_CameraDepthTexture, sampler_PointClamp, uv + float2(h.x, -h.y));
    float4 c = GATHER_RED_TEXTURE2D_X(_CameraDepthTexture, sampler_PointClamp, uv + float2(-h.x, h.y));
    float4 d = GATHER_RED_TEXTURE2D_X(_CameraDepthTexture, sampler_PointClamp, uv + h);
    float4 r1 = float4(a.w, a.z, a.x, b.z), r2 = float4(b.y, c.x, c.y, d.y);
#if UNITY_REVERSED_Z
    float4 is1 = step(1e-7, r1), is2 = step(1e-7, r2);
#else
    float4 is1 = step(r1, 1.0 - 1e-7), is2 = step(r2, 1.0 - 1e-7);
#endif
    float4 e1 = lerp(back, min(back, 1.0 / (_ZBufferParams.z * r1 + _ZBufferParams.w) / along), is1);
    float4 e2 = lerp(back, min(back, 1.0 / (_ZBufferParams.z * r2 + _ZBufferParams.w) / along), is2);
    float4 lo = min(e1, e2), hi = max(e1, e2);
    nearEnd = min(end, min(min(lo.x, lo.y), min(lo.z, lo.w)));
    farEnd = max(end, max(max(hi.x, hi.y), max(hi.z, hi.w)));
    float split = nearEnd * 1.12;
    nearShare = (end < split ? 0.2 : 0.0) + 0.1 * (dot(1.0 - step(split, e1), 1.0) + dot(1.0 - step(split, e2), 1.0));
    return farEnd > nearEnd * 1.25;
}
#endif
