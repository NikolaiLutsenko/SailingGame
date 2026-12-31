#ifndef LAND_MELT_INCLUDED
#define LAND_MELT_INCLUDED
// #358 (the user, 2026-12-30: the shape jumps as the detailed land comes; it must come slowly and go as slowly): where the window over the world
// moves, the land and the far islands' models change over by the same patches: a pixel shows one or the other, never both nor none.
// World/FarIslands.PushHole sets these; the keyword _LAND_MELTS is on only while something changes over.
#include "FloraDissolve.hlsl"

float4 _FarInfo;     // x: 1 the far islands are in use; z: the highest slope; w: 1 mirrored in the sea (FarFlipped)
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

// #379 (the user, 2026-12-30: rocks swim — through the holes the old shape and the new are seen one behind the other): the two never show together
// with different shapes. The land comes in the model's own shape: over the first part of the time only the colours change by patches, then the
// land alone goes over to its own shape. Going away it is the other way round. w — how much is still (already) the model's, 1 … 0
#define LAND_PAINT 0.35   // the part of the time for the colours; FarIslands.PaintPart
float LandPaint(float w) { return saturate((w - (1.0 - LAND_PAINT)) / LAND_PAINT); }
float LandForm(float w) { return smoothstep(0.0, 1.0, saturate(w / (1.0 - LAND_PAINT))); }
Texture2D<float2> _LandFormMap;   // the models from above (FarIslands.TakeForm): x: how high, m, y: how much of it goes at the terrain's edge, m
float4 _LandFormAt;               // xy: its corner, world xz; z: texels a metre; w: texels a side, 0: none
Texture2D<float4> _LandFormLook, _LandFormSide;   // and their ground's colour, a: there is one; the way it looks, xz as 0 … 1
// How much of the model's shape the land has at a place, 0 … 1
float LandFormShare(float2 xz)
{
    float t = _FarHoleWas.w > 0.0 ? LandForm(_FarHoleWas.w) * saturate(PastRim(xz, _FarHoleWas) / 60.0) : 0.0;
    return _LandGoes.w > 0.0 ? max(t, LandForm(_LandGoes.w) * saturate(PastRim(xz, _LandGoes) / 60.0)) : t;
}
// The model's ground there but its rock: rgb its colour before the light, a: 0 — no model; n: the way it looks; rock: how much of it is rock, of that
// ash, how lit its hollows are; kind: the rock's
float4 LandFormGround(float2 xz, out float3 n, out float3 rock, out int kind)
{
    float2 q = clamp((xz - _LandFormAt.xy) * _LandFormAt.z - 0.5, 0.0, _LandFormAt.w - 1.001), f = frac(q);
    int2 c = (int2)q;
    float4 look = 0.0;
    float2 side = 0.0;
    float most = 0.0;
    rock = 0.0; kind = 0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        int2 o = int2(k & 1, k >> 1);
        float2 s = o ? f : 1.0 - f;
        float4 v = _LandFormLook.Load(int3(c + o, 0)), w = _LandFormSide.Load(int3(c + o, 0));
        float part = v.a > 0.1 ? s.x * s.y : 0.0;
        if (part > most) { most = part; kind = (int)round(v.a * 3.0) - 1; }
        uint two = (uint)round(w.b * 255.0);
        look += float4(v.rgb * part, part);
        side += (w.rg * 2.0 - 1.0) * part;
        rock += float3(w.a, (two & 7u) / 7.0, (two >> 3) / 31.0) * part;
    }
    float whole = max(look.a, 1e-4);
    side /= whole;
    rock /= whole;
    n = float3(side.x, sqrt(saturate(1.0 - dot(side, side))), side.y);
    return float4(look.rgb / whole, saturate(look.a * 2.0));
}
// How high the model's surface is there, past m out of the window's rim; false: no model
bool LandFormHigh(float2 xz, float past, out float high)
{
    high = 0.0;
    [branch] if (_LandFormAt.w <= 0.0) return false;
    float2 q = clamp((xz - _LandFormAt.xy) * _LandFormAt.z - 0.5, 0.0, _LandFormAt.w - 1.001), f = frac(q);
    int2 c = (int2)q;
    float3 sum = 0.0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        int2 o = int2(k & 1, k >> 1);
        float2 v = _LandFormMap.Load(int3(c + o, 0)), s = o ? f : 1.0 - f;
        if (v.x > -500.0) sum += float3(v, 1.0) * max(s.x * s.y, 1e-5);
    }
    if (sum.z <= 0.0) return false;
    sum.xy /= sum.z;
    float2 way = xz - _WorldSpaceCameraPos.xz;
    high = sum.x - sum.y * saturate(1.0 - past / 100.0) - dot(way, way) / (2.0 * 6360000.0);   // as FarIsland.shader, Vert
    return true;
}
// The ground as it stands now. t: how much of it is the model's shape
float3 LandFormed(float3 at, out float t)
{
    t = 0.0;
    float past = 0.0, to;
    if (_FarHoleWas.w > 0.0) { past = PastRim(at.xz, _FarHoleWas); t = LandForm(_FarHoleWas.w) * saturate(past / 60.0); }
    if (_LandGoes.w > 0.0)
    {
        float p = PastRim(at.xz, _LandGoes), g = LandForm(_LandGoes.w) * saturate(p / 60.0);
        if (g > t) { t = g; past = p; }
    }
    [branch] if (t > 0.0)
    {
        // the sea's floor does not go down with the model's, that ends there
        if (LandFormHigh(at.xz, past, to)) at.y = lerp(at.y, max(to, min(at.y, -1.0)), t);
        else t = 0.0;
    }
    return at;
}
// A rock on it: only sinks. It rises by itself (up: 1 … 0) on the land that comes, and goes down with the land that goes. Its part under the ground
// (under: 1) stays under the land whatever shape that has: stretched so it is the rock's rough foot (the user, 2026-12-30: not to hang in the air).
// drag: how far that is drawn from the rock, m
float3 RockFormed(float3 at, float lift, float under, float up, out float drag)
{
    drag = 0.0;
    float own = 0.0, land = 0.0, past = 0.0, to;
    if (_FarHoleWas.w > 0.0) { past = PastRim(at.xz, _FarHoleWas); float s = saturate(past / 60.0); own = up * s; land = LandForm(_FarHoleWas.w) * s; }
    if (_LandGoes.w > 0.0)
    {
        float p = PastRim(at.xz, _LandGoes), g = LandForm(_LandGoes.w) * saturate(p / 60.0);
        if (g > max(own, land)) past = p;
        own = max(own, g);
    }
    float t = under > 0.5 ? max(own, land) : own;
    [branch] if (t > 0.0)
    {
        if (LandFormHigh(at.xz, past, to))
        {
            to = min(at.y, to - lift);
            drag = (at.y - to) * (t - own);
            at.y = lerp(at.y, to, t);
        }
    }
    return at;
}

// For the land, in every pass the camera sees. The sea's floor stays
void LandMelts(float3 at)
{
#ifdef _LAND_MELTS
    float model = 0.0;
    if (_FarHoleWas.w > 0.0 && PastRim(at.xz, _FarHoleWas) > 0.0) model = LandPaint(_FarHoleWas.w);
    if (_LandGoes.w > 0.0 && PastRim(at.xz, _LandGoes) > 0.0) model = max(model, LandPaint(_LandGoes.w));
    [branch] if (model > 0.0 && at.y > 0.3) clip(LandPatches(at) - model);
#endif
}
#endif
