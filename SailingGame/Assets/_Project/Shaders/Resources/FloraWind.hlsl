#ifndef SAILING_GAME_FLORA_WIND_INCLUDED
#define SAILING_GAME_FLORA_WIND_INCLUDED

#include "../SceneZero.hlsl"

float4 _FloraWind;       // xy: wind direction in world XZ, zw: gust phase per metre
float2 _FloraWindState;  // x: moving gust phase, y: lean requested by wind
float _FloraWindLeanLimit; // tangent of the maximum root-to-crown angle for a tree

float2 FloraWindLean(float2 root, float flex)
{
    float phase = dot(root, _FloraWind.zw) - _FloraWindState.x;
    // Adjacent trees share the passing gust, with a small fixed difference in response.
    float variation = frac(dot(root, float2(0.317, 0.173)) + _SeaFrom.w);
    float gust = 0.56 + 0.44 * sin(phase + variation);
    return _FloraWind.xy * (flex * min(_FloraWindState.y * gust, _FloraWindLeanLimit));
}

float FloraWindBend(float height)
{
    return 0.35 + min(0.65, height * 0.065);
}

#endif
