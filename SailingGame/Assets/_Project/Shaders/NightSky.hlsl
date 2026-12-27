// The night sky (Weather/WeatherSky, MECHANICS.md M17.14): the northern lights' map, for the skybox and the sea's mirror.
// Include after the URP core.
#ifndef SAILINGGAME_NIGHT_SKY
#define SAILINGGAME_NIGHT_SKY

float4 _LowSunPath;  // rgb: what the sun's light lacks for its path on the sea while the disc is on the horizon (WeatherSky)
float4 _NightSky;   // x: the northern lights are on; y: the stars' brightness (0 by day); z: × the sea's glint by night (0: no moon); w: the moon is up
TEXTURE2D(_AuroraMap);

#include "AuroraMap.hlsl"

half3 AuroraLight(float3 d, float lod)
{
    float2 uv = float2(atan2(d.x, d.z) / (2.0 * AURORA_AZ) + 0.5, asin(saturate(d.y)) / AURORA_EL);
    [branch] if (d.y <= 0.0 || uv.x <= 0.0 || uv.x >= 1.0 || uv.y >= 1.0) return 0.0;
    return SAMPLE_TEXTURE2D_LOD(_AuroraMap, sampler_LinearClamp, uv, lod).rgb;
}

#endif
