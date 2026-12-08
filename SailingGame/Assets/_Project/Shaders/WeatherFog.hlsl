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
    // Looking steeply down the horizon's azimuth is undefined: straight under the camera it spun round the nadir, and
    // the bright sun-side haze fanned out from under the camera and moved with it. The view's horizontal part (h)
    // fades the directional colour into the horizon averaged all round (toSun² averages 1/4 over a full circle)
    float2 hv = -viewDirWS.xz;
    float h = length(hv);
    const float e = 0.0199960; // 0.02 / |(1, 0.02)|, the same height above the horizon
    const float c = 0.9998;
    half3 ring = (SAMPLE_TEXTURECUBE_LOD(_WeatherSkyCube, sampler_WeatherSkyCube, float3( c, e, 0), 3).rgb
                + SAMPLE_TEXTURECUBE_LOD(_WeatherSkyCube, sampler_WeatherSkyCube, float3(-c, e, 0), 3).rgb
                + SAMPLE_TEXTURECUBE_LOD(_WeatherSkyCube, sampler_WeatherSkyCube, float3(0, e,  c), 3).rgb
                + SAMPLE_TEXTURECUBE_LOD(_WeatherSkyCube, sampler_WeatherSkyCube, float3(0, e, -c), 3).rgb) * 0.25;
    half3 around = ring * lerp(_WeatherFog.y, _WeatherFog.z, 0.25);
    if (h < 1e-4) return around;

    float2 dir = hv / h;
    float3 d = float3(dir.x * c, e, dir.y * c);
    half3 sky = SAMPLE_TEXTURECUBE_LOD(_WeatherSkyCube, sampler_WeatherSkyCube, d, 3).rgb;
    float2 s = _WeatherSunDir.xz;
    float toSun = dot(s, s) > 1e-6 ? saturate(dot(dir, normalize(s))) : 0.0;
    half3 along = sky * lerp(_WeatherFog.y, _WeatherFog.z, toSun * toSun);
    return lerp(around, along, h * h);
}

// The sun's light on white particles (smoke, spray), its colour greyed toward its brightness: saturation 1 = as is.
// The low sun's full orange on them, next to the blue sky light, read as pink
half3 SunOnParticles(half3 sunColor, half saturation)
{
    half lum = dot(sunColor, half3(0.2126, 0.7152, 0.0722));
    return lerp(lum.xxx, sunColor, saturation);
}

// The sun's hue on particles moved toward yellow: each channel of the colour (scaled to its brightest) raised to
// power k < 1 lifts the weak green and blue. Dusk (1, 0.37, 0.06) at k 0.5: (1, 0.61, 0.24); the near-white day sun
// barely moves. Brightness kept. Dull smoke in the deep-red low sun read red and pink, where bright sails, pushed
// to yellow by the tonemapper, did not (2026-12-08)
half3 SunHueToYellow(half3 sunColor, half k)
{
    half m = max(sunColor.r, max(sunColor.g, sunColor.b));
    if (m < 1e-4) return sunColor;
    half3 c = pow(sunColor / m, k);
    half lum = dot(sunColor, half3(0.2126, 0.7152, 0.0722));
    return c * (lum / max(dot(c, half3(0.2126, 0.7152, 0.0722)), 1e-4));
}

#endif
