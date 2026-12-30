#ifndef LAND_MELT_INCLUDED
#define LAND_MELT_INCLUDED
// #358 (the user, 2026-12-30: the shape jumps as the detailed land comes; it must come slowly and go as slowly): where the window over the world
// moves, the land and the far islands' models change over by the same patches: a pixel shows one or the other, never both nor none.
// World/FarIslands.PushHole sets these; the keyword _LAND_MELTS is on only while something changes over.
#include "FloraDissolve.hlsl"

float4 _FarHole;     // the terrain: xy its middle, world xz; z: half the side
float4 _FarHoleWas;  // the one before it, while the models on the land between them melt away: w how much is left, 1 … 0
float4 _LandGoes;    // the next one: the land out of it goes over to the models before the window moves; w how much has, 0 … 1; 0: nothing goes
float4 _LandMeltAt;  // xyz: where the camera was as it began; w: the radius of the wall the patches lie on, m
float PastRim(float2 xz, float4 hole) { float2 rim = abs(xz - hole.xy); return max(rim.x, rim.y) - hole.z; }

// 0 … 1 by the look from the eye alone, so the land and the model have the same at a pixel whatever their shapes. The patches lie on a round
// wall about the place it began at: they hold to the land there, not to the screen
float LandPatches(float3 at)
{
    float3 to = at - _WorldSpaceCameraPos;
    float2 o = _WorldSpaceCameraPos.xz - _LandMeltAt.xz;
    float flat = max(length(to.xz), 1.0);
    float2 d = to.xz / flat;
    float b = dot(o, d), t = sqrt(max(b * b + _LandMeltAt.w * _LandMeltAt.w - dot(o, o), 0.0)) - b;
    float2 hit = o + d * t;
    float2 q = float2(atan2(hit.x, hit.y) * _LandMeltAt.w, _WorldSpaceCameraPos.y + to.y / flat * t) / 15.0 + 4096.0;
    float n = 0.65 * FloraTuft(q) + 0.35 * FloraTuft(float2(q.x + q.y, q.y - q.x) * 1.7 + 19.0);
    return clamp((n - 0.5) * 1.5 + 0.5, 0.01, 0.99);
}

// For the land and its rocks, in every pass the camera sees. The sea's floor stays
void LandMelts(float3 at)
{
#ifdef _LAND_MELTS
    float model = 0.0;
    if (_FarHoleWas.w > 0.0 && PastRim(at.xz, _FarHoleWas) > 0.0) model = _FarHoleWas.w;
    if (_LandGoes.w > 0.0 && PastRim(at.xz, _LandGoes) > 0.0) model = max(model, _LandGoes.w);
    [branch] if (model > 0.0 && at.y > 0.3) clip(LandPatches(at) - model);
#endif
}
#endif
