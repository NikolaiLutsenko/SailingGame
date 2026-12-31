// The islands past the terrain (World/FarIslands, MECHANICS.md M22.10): their light, and what
// the sea mirrors of them. Include after WeatherFog.hlsl.
#ifndef SAILINGGAME_FAR_ISLANDS
#define SAILINGGAME_FAR_ISLANDS

float _FarFlip;      // 1: drawn upside down for the sea's mirror (FarFlipped); by the draw's own properties
float4 _FarSkyUp, _FarSkySide;   // the sky's light from above and from the sides: a mesh drawn by hand is given no probe

half3 FarSH(half3 n)
{
    [branch] if (_FarFlip > 0.5) return lerp((half3)_FarSkySide.rgb, (half3)_FarSkyUp.rgb, saturate(n.y));
    return SampleSH(n);
}
Texture2D<float2> _FarLand;   // the land that has models: height, distance to it, m (FarLand.LandMap); it stands in the world
float4 _FarLandRect; // xy: its corner, world xz; z: 1 / side; w: the highest, m
#include "LandMelt.hlsl"
#include "SceneZero.hlsl"
#include "FarRock.hlsl"

float _FarWoodTone;   // = IslandTerrain's _GroundTone: the woods past the terrain go with those on it
// The land's own colour. cover — r: rock, g: sand, b: grass, the rest woods
half3 FarAlbedo(half3 cover)
{
    half3 c = lerp(lerp(half3(0.072h, 0.105h, 0.058h), half3(0.054h, 0.084h, 0.036h), (half)_FarWoodTone), half3(0.095h, 0.125h, 0.045h), cover.b);
    c = lerp(c, half3(0.090h, 0.094h, 0.080h), cover.r);
    return lerp(c, half3(0.46h, 0.35h, 0.20h), cover.g);
}

half3 FarLit(half3 cover, half sunlit, half shade, half3 fromSky)
{
    // woods shade themselves: a part of the light is lost between the crowns
    half open = lerp(0.34h, 0.85h, max(cover.r, cover.g));   // by the real land beside it (the user's shot, 2026-12-23)
    return FarAlbedo(cover) * open * (fromSky + _MainLightColor.rgb * CloudGapTint(shade) * (shade * sunlit));
}

half3 FarLit(half3 cover, half sunlit, half shade)
{
    half3 sky = FarSH(half3(0, 1, 0)), side = (FarSH(half3(1, 0, 0)) + FarSH(half3(-1, 0, 0)) + FarSH(half3(0, 0, 1)) + FarSH(half3(0, 0, -1))) * 0.25h;
    return FarLit(cover, sunlit, shade, (sky + side) * 0.5h);
}

// The share of its own light that comes through the haze, as LandFog
// (past 5 km the haze thickens half as fast: the woods stay green to the horizon)
half FarClear(float way)
{
    return lerp((half)exp2(-unity_FogParams.x * (way - 0.5 * max(way - 5000.0, 0.0))), 1.0h, (half)_LandHaze.y);
}

half3 FarHaze(half3 color, float3 V, float way)
{
    // bluer only past where the terrain gives way to the models, slowly: beside it they were blue and it grey (#358)
    return lerp(LandFogColor(V, (half)smoothstep(15000.0, 35000.0, way)), color, FarClear(way));
}

// Island and rock reflections keep their coverage through haze, just as the land above water does.
// Use scene luminance for detail while keeping the same model colour and haze at every distance.
half4 IslandReflectionColor(half3 color, float3 toEye, half3 sceneColor, half sceneShare)
{
    float way = length(toEye);
    half3 shaded = FarHaze(color, toEye / max(way, 1e-3), way);
    const half3 luminance = half3(0.2126h, 0.7152h, 0.0722h);
    half level = dot(shaded, luminance);
    half detail = clamp((dot(sceneColor, luminance) - level) / max(level, 0.05h), -0.3h, 0.3h);
    return half4(shaded * (1.0h + detail * sceneShare), 1.0h);
}

// Depth past the camera's far plane: kept in order, before the sea there (OceanPinToFarPlane pins it at 1e-7)
float FarDepth(float z, float w)
{
#if UNITY_REVERSED_Z
    return max(z, 2.5e-6 * w + 0.01 * _ProjectionParams.y);   // Unity's sky lies at ≈ 1e-6
#else
    return min(z, (1.0 - 5e-6) * w - 0.01 * _ProjectionParams.y);
#endif
}

// How much of the sun reaches a place past the land round it (0…1): a few steps towards the sun over the land's map
half FarSunShade(float3 at)
{
    float flat = length(_MainLightPosition.xz);
    if (flat < 0.05) return 1.0h;
    float rise = _MainLightPosition.y / flat, lit = 1.0;
    float2 uv = (at.xz - _FarLandRect.xy) * _FarLandRect.z, step = _MainLightPosition.xz / flat * _FarLandRect.z;
    static const float ways[6] = { 70, 160, 340, 680, 1300, 2400 };
    [unroll] for (int i = 0; i < 6; i++)
    {
        float t = ways[i], over = at.y + rise * t - _FarLand.SampleLevel(sampler_LinearClamp, uv + step * t, log2(1.0 + t / 90.0)).x;
        lit = min(lit, over / (6.0 + 0.05 * t) + 0.75);
    }
    // past the map nothing is known: its edge was drawn out over all the farther islands
    float2 off = abs(uv - 0.5);
    return (half)lerp(1.0, saturate(lit), saturate((0.49 - max(off.x, off.y)) * 40.0));
}

float4 _FarMurk;   // FarIslands.Murk (x: how thick at the thickest, y: its brightness); none in foggy weather, LandVapour is there then
// The colour of the damp air over the far woods: the sky's light, greyed, none of the sun's — it darkens and does not glow
half3 FarMurk()
{
    half3 sky = FarSH(half3(0, 1, 0));
    return lerp(dot(sky, half3(0.2126h, 0.7152h, 0.0722h)).xxx, sky, 0.6h) * (half)_FarMurk.y;
}

// The shoals past the terrain (the user, 2026-12-23: they ended in a straight line at its edge). x: how far the sea has gone
// over to them, over the terrain's last 400 m; y: how deep it is there, m — by the distance to the shore, in patches
float2 FarShoal(float2 xz)
{
    float2 rim = abs(xz - _FarHole.xy);
    float past = max(rim.x, rim.y) - _FarHole.z;
    [branch] if (_FarInfo.x < 0.5 || past < -400.0) return float2(0, 0);
    float2 uv = (xz - _FarLandRect.xy) * _FarLandRect.z;
    float off = any(abs(uv - 0.5) > 0.499) ? 1000.0 : _FarLand.SampleLevel(sampler_LinearClamp, uv, 0.0).y;
    // a shelf in blotches of sand and weed, as the real one, gone by ≈ 700 m
    float deep = 2.0 + off * 0.05;
    [branch] if (off < 900.0) deep += (10.0 * smoothstep(0.35, 0.65, 0.55 * FarPatch((xz + _SeaFrom.xy) / 130.0) + 0.45 * FarPatch((xz + _SeaFrom.xy) / 42.0))) * smoothstep(10.0, 120.0, off);
    return float2(smoothstep(-400.0, -20.0, past), deep);
}

// The far islands turned upside down under the sea (World/FarIslands.Flip; the user's idea, 2026-12-23): the same models
// drawn once more over the whole frame, their feet in the water — the sea reads its mirror of them there
Texture2D<float4> _FarFlipped;
float4 _FarFlipInfo;   // x: the steepest look down that can meet them, as a slope, the ripples' play with it

// What the sea at pos mirrors of them along R (premultiplied, a: covers; less in the haze, the mirrored sky shows there)
half4 FarFlipped(float3 pos, float3 R)
{
    float4 cs = TransformWorldToHClip(pos + float3(R.x, -R.y, R.z) * 8000.0);
    return (half4)_FarFlipped.SampleLevel(sampler_LinearClamp, ComputeScreenPos(cs).xy / max(cs.w, 1e-3), 0);
}
#endif
