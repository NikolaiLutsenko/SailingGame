// How far the ships have pushed a small floe off its place (Resources/IcePush.compute, MECHANICS.md M21.5). Set for all by
// World/IceRenderer.
#ifndef ICE_PUSHED_INCLUDED
#define ICE_PUSHED_INCLUDED

Texture2D<float4> _IcePushTex;
float4 _IcePushRect;        // xy: the first floe's cell; z: a cell, m; w: cells per side (0: none yet)

float2 IcePushed(int2 cell)
{
    int2 px = cell - (int2)_IcePushRect.xy;
    return all(px >= 0) && all(px < (int)_IcePushRect.w) ? _IcePushTex.Load(int3(px, 0)).xy : 0.0;
}

// Which pushed floe lies over each metre of the same square: low 15 bits — its cell in it + 1, 0 — none
Texture2D<uint> _IceOverTex;

// The cell of the pushed floe over a place; false: none
bool IceOver(float2 xz, out int2 cell)
{
    cell = 0;
    int2 m = (int2)floor(xz - _IcePushRect.xy * _IcePushRect.z);
    int side = (int)_IcePushRect.w;
    if (any(m < 0) || any(m >= (int)(_IcePushRect.w * _IcePushRect.z))) return false;
    uint o = _IceOverTex.Load(int3(m, 0)) & 0x7fffu;
    if (o == 0u) return false;
    cell = (int2)_IcePushRect.xy + int2((o - 1u) % (uint)side, (o - 1u) / (uint)side);
    return true;
}
#endif
