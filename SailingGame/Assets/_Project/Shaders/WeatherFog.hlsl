// The weather's fog colour (Weather/WeatherSky): the colour of the horizon the surface lies against — bright toward the
// sun, grey away from it — so the sea, the hulls and the sails fade into the same haze. Without a WeatherSky
// (_WeatherFog.x = 0): Unity's fog colour. Include after the URP core.
#ifndef SAILINGGAME_WEATHER_FOG
#define SAILINGGAME_WEATHER_FOG

TEXTURECUBE(_WeatherSkyCube);
SAMPLER(sampler_WeatherSkyCube);
float4 _WeatherFog;       // x: on; y: fog against the horizon away from the sun; z: toward the sun
float4 _WeatherSunDir;

// viewDirWS: from the surface toward the camera (GetWorldSpaceNormalizeViewDir)
half3 WeatherFogColor(float3 viewDirWS)
{
    if (_WeatherFog.x < 0.5) return unity_FogColor.rgb;
    float3 d = normalize(float3(-viewDirWS.x, 0.02, -viewDirWS.z));
    half3 sky = SAMPLE_TEXTURECUBE_LOD(_WeatherSkyCube, sampler_WeatherSkyCube, d, 3).rgb;
    float2 s = _WeatherSunDir.xz;
    float toSun = dot(s, s) > 1e-6 ? saturate(dot(normalize(d.xz), normalize(s))) : 0.0;
    return sky * lerp(_WeatherFog.y, _WeatherFog.z, toSun * toSun);
}

#endif
