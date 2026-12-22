#ifndef SAILINGGAME_OCEAN_MIRROR_INCLUDED
#define SAILINGGAME_OCEAN_MIRROR_INCLUDED

// #294: the sea's mirrors of what is on it, traced into a buffer (Ocean/SeaMirrorPass.cs)
float4 _SeaMirrorDetail;   // SeaMirrorTuning: x: the finest mip of the islands' pyramid looked at, y: steps through it at most, z: steps through a ship

// --- A point t along the ray on the screen. Both the clip position and the screen's are linear in t, so the matrix
// is applied to the ray once; x, y: the uv × w, z: w (the eye depth)
struct MirrorScreenRay { float3 at, along; };

float3 MirrorScreenPoint(float4 cs) { return float3(ComputeScreenPos(cs).xy, cs.w); }

MirrorScreenRay MirrorToScreen(float3 pos, float3 R)
{
    MirrorScreenRay r;
    r.at = MirrorScreenPoint(TransformWorldToHClip(pos));
    r.along = MirrorScreenPoint(mul(UNITY_MATRIX_VP, float4(R, 0.0)));
    return r;
}

float3 MirrorOnScreen(MirrorScreenRay r, float t) { return r.at + r.along * t; }

// --- The islands (or icebergs) by the pyramid of the highest tops (IslandMap.MirrorPyramid). Mip 0: a cell between
// four texels of the mirror map, its highest corner; every next mip the highest of 2x2. The reflected ray never goes
// down, so over a cell it is lowest where it enters: higher than the cell's top there, it passes the whole of it.
// Unlike the ×1.25 steps nothing is skipped unseen, so no ridge drops out of the mirror
Texture2D<float> _MirrorMaxTex;
float4 _MirrorMaxInfo;   // x: on, y: the last mip, z: cells a side of mip 0

float MirrorMapTop(float2 g)   // g: in texels of the map
{
    float4 m = SAMPLE_TEXTURE2D_LOD(_MirrorMapTex, sampler_MirrorMapTex, (g + 0.5) / _MirrorMapParams.w, 0);
    return _MirrorMapInfo.z > 0.5 ? m.x : m.w;
}

// t of the hit, -1 none
float MirrorTraceLand(float3 pos, float3 R, float reach)
{
    float2 g0 = (pos.xz - _MirrorMapParams.xy) * _MirrorMapParams.z, dg = R.xz * _MirrorMapParams.z;
    float2 way = step(0.0, dg);
    float2 inv = (way * 2.0 - 1.0) / max(abs(dg), 1e-7);
    float side = _MirrorMapParams.w - 1.0;
    // far from the shore: at once to 15 m before it, as the old march
    bool onMap;
    float2 here = MirrorMapAt(pos.xz, onMap);
    if (!onMap) return -1.0;
    float t = max(10.0, (here.y - 15.0) / max(length(R.xz), 0.5));
    int last = (int)_MirrorMaxInfo.y, finest = (int)_SeaMirrorDetail.x, level = clamp(3, finest, last);
    [loop] for (int n = 0; n < (int)_SeaMirrorDetail.y; n++)
    {
        if (t > reach) return -1.0;
        float2 g = g0 + dg * t;
        if (any(g < 0.0) || any(g >= side)) return -1.0;   // off the map: open sea from here on
        float size = (float)(1u << (uint)level);
        float2 cell = floor(g / size);
        float2 leave = ((cell + way) * size - g0) * inv;
        float tOut = max(min(leave.x, leave.y), t);
        float top = _MirrorMaxTex.Load(int3((int2)cell, level));
        [branch] if (pos.y + R.y * t > top)
        {
            t = tOut + 0.02;
            level = min(level + 1, last);
        }
        else if (level > finest) level--;
        else
        {
            // inside one cell: the ground against the ray at five points, the first crossing between two of them
            float dt = (tOut - t) * 0.25;
            float was = MirrorMapTop(g) - (pos.y + R.y * t);
            if (was > 0.0) return t;
            [unroll] for (int k = 1; k <= 4; k++)
            {
                float tk = t + dt * k;
                float now = MirrorMapTop(g0 + dg * tk) - (pos.y + R.y * tk);
                if (now > 0.0) return tk - dt * now / max(now - was, 1e-4);
                was = now;
            }
            t = tOut + 0.02;
        }
    }
    return -1.0;
}

// --- The smoke as its clouds (PowderSmoke.PublishMirror), every one of them, lit here. The picture of the smoke taken
// from the frame before had no depth: whatever veil hung by the camera went into the whole sea. And it shows the side
// turned to the eye, while the water sees the cloud from below: darker, with the sky through its thin parts
#define MIRROR_CLOUD_CAPACITY 80
// a buffer of their own: with them the sea's $Globals went over the 64 KB a constant buffer may have
CBUFFER_START(OceanMirrorClouds)
int _MirrorCloudCount;
float4 _MirrorCloudCentres[MIRROR_CLOUD_CAPACITY];   // w: strength
float4 _MirrorCloudRadii[MIRROR_CLOUD_CAPACITY];     // 1 / radius; w: its own shift in the noise (not by i: the order changes with the camera)
float4 _MirrorCloudMin, _MirrorCloudMax;
CBUFFER_END
float4 _MirrorSmokeLook;   // SeaMirrorTuning.smoke

// rgb: its colour, a: how much it covers; away: how far along the ray it is, m
half4 MirrorClouds(float3 pos, float3 R, float stop, half3 sky, half3 sun, float3 L, out float away)
{
    away = 0.0;
    float3 inverseRay = lerp(-1.0, 1.0, step(0.0, R)) / max(abs(R), 1e-5);
    float2 span = OceanRayBox(pos, inverseRay, _MirrorCloudMin.xyz, _MirrorCloudMax.xyz);
    span.y = min(span.y, stop);
    if (span.y <= span.x) return 0.0h;
    float optical = 0.0;
    float3 light = 0.0;
    [loop] for (int i = 0; i < _MirrorCloudCount; i++)
    {
        float4 cloud = _MirrorCloudCentres[i];
        float3 scale = _MirrorCloudRadii[i].xyz;
        float3 q = (pos - cloud.xyz) * scale, d = R * scale;
        float a = dot(d, d);
        float closest = -dot(q, d) / max(a, 1e-8);
        float3 mid = q + d * closest;
        float radial = 1.0 - dot(mid, mid);
        if (radial <= 0.0) continue;
        float reach = sqrt(radial / max(a, 1e-8));
        float from = max(span.x, closest - reach), to = min(span.y, closest + reach);
        if (to <= from) continue;
        // billows: noise that goes with the cloud (in metres from its middle), two sizes
        float3 p = pos + R * (0.5 * (from + to)) - cloud.xyz;
        float2 lay = float2(dot(p, float3(0.8, 0.35, 0.6)), dot(p, float3(-0.5, 0.9, 0.4))) + _MirrorCloudRadii[i].w;
        float billow = OceanValueNoise(lay * 0.16) * 0.65 + OceanValueNoise(lay * 0.45 + 31.7) * 0.35;
        float o = cloud.w * smoothstep(0.0, 0.5, radial + (billow - 0.5) * 0.7 * (1.0 - radial))
            * saturate((to - from) / max(2.0 * reach, 1e-3)) * lerp(0.5, 1.5, billow);
        if (o <= 0.0) continue;
        // (thick nearly to the edge, as the smoke itself, the edge torn by the billows: by (1 - r^2)^2 only its core showed)
        // the side the ray meets: up or down, to the sun or away from it; thick smoke lets less through
        float3 n = normalize((q + d * from) * scale + 1e-5);
        n = normalize(n + (billow - 0.5) * float3(0.9, 1.2, 0.9));
        float up = saturate(0.5 + 0.5 * n.y), lit = saturate(0.25 + 0.75 * dot(n, L));
        float through = exp2(-1.6 * o);
        light += o * (sky * (0.22 + 0.6 * up) + sun * (0.62 * lit + 0.1 * through));
        optical += o;
        away += o * 0.5 * (from + to);
    }
    if (optical <= 1e-4) return 0.0h;
    away /= optical;
    half3 tint = half3(0.75h, 0.7275h, 0.69h);   // GunSmoke.shader's _Tint
    return half4(tint * (half3)(light / optical), 1.0 - exp2(-optical * _MirrorSmokeLook.y));
}

#endif
