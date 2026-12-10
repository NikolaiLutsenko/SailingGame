#ifndef SAILINGGAME_SUN_SHAFTS_LIGHT
#define SAILINGGAME_SUN_SHAFTS_LIGHT

// The sun shafts' light by how strongly they glow (SunShafts.shader, and Rain.shader that lays them over with the rain);
// p: _ShaftParams. Needs _MainLightColor and WeatherFog.hlsl.
float3 SunShaftsLight(float glow, float4 p)
{
    // The light of the gaps: the sun's own colour, or an overcast's warm one
    float3 sun = _MainLightColor.rgb * lerp(float3(1, 1, 1), _WeatherSunGap.rgb, _WeatherSunGap.w);
    float3 c = sun * (glow * p.x);
    // Softly capped by its brightest channel, the hue kept: never a white-out
    float m = max(c.r, max(c.g, c.b)), cap = max(p.w, 1e-3);
    return c * (m > 1e-5 ? cap * (1.0 - exp(-m / cap)) / m : 0.0);
}

#endif
