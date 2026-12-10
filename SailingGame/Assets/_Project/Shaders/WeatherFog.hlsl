// The weather's fog colour (Weather/WeatherSky): the colour of the horizon the surface lies against — bright toward the
// sun, grey away from it — so the sea, the hulls and the sails fade into the same haze. Without a WeatherSky
// (_WeatherFog.x = 0): Unity's fog colour. Include after the URP core.
#ifndef SAILINGGAME_WEATHER_FOG
#define SAILINGGAME_WEATHER_FOG

TEXTURECUBE(_WeatherSkyCube);
SAMPLER(sampler_WeatherSkyCube);
float4 _WeatherFog;       // x: on; y: fog against the horizon away from the sun; z: toward the sun
float4 _WeatherSunDir;
TEXTURE2D(_CloudShadowMap);
SAMPLER(sampler_CloudShadowMap);
float4 _CloudShadowRect;  // xy: world xz of the map's corner; z: 1 / its size, m; w: on (Weather/WeatherClouds)

// The clouds' shadow: how much of the sun gets through the clouds above a point (1 without clouds)
half CloudShadow(float3 positionWS)
{
    if (_CloudShadowRect.w < 0.5) return 1.0h;
    float2 uv = (positionWS.xz - _CloudShadowRect.xy) * _CloudShadowRect.z;
    half s = SAMPLE_TEXTURE2D_LOD(_CloudShadowMap, sampler_CloudShadowMap, uv, 0).r;
    // Beyond the map: its mean (the last mip), so the far sea under clouds is not in full sun (2026-12-10, the user)
    float2 out2 = abs(uv - 0.5) * 2.0;
    half past = saturate((max(out2.x, out2.y) - 0.9) * 10.0);
    [branch] if (past > 0.0h)
        s = lerp(s, SAMPLE_TEXTURE2D_LOD(_CloudShadowMap, sampler_CloudShadowMap, float2(0.5, 0.5), 16).r, past);
    return s;
}

float4 _WeatherSunGap;    // rgb: × the sun's light, its own colour instead of the one greyed by the clouds; w: how much
float4 _WeatherSunGapFrom; // xy: the clouds' shadow from which a gap begins and is whole

// × the sun's light by the clouds' shadow at the point (CloudShadow): the sun's own colour in the gaps between broken
// clouds, the greyed one in their shade (Weather/WeatherSky)
half3 CloudGapTint(half cloudShade)
{
    return lerp(half3(1, 1, 1), (half3)_WeatherSunGap.rgb, (half)_WeatherSunGap.w * smoothstep((half)_WeatherSunGapFrom.x, (half)max(_WeatherSunGapFrom.y, _WeatherSunGapFrom.x + 0.01), cloudShade));
}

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

// M19.18 (the user: an island far away at sunset "is just yellow, though close up it is green"): the haze on the land.
// Toward a low sun the fog is the bright warm sky by the sun (≈ 198/170/120) and turned a backlit forest khaki. On the
// land it is greyed toward its own brightness (x) and thinner (y: the share taken off), so a far island stays a dark
// green silhouette in the haze; the sea and the sky keep the full warm haze. Set globally (World/IslandMap); unset (0)
// = the plain weather fog
float4 _LandHaze;
half3 LandFog(half3 color, float3 viewDirWS, float fogCoord)
{
    half3 fogC = WeatherFogColor(viewDirWS);
    fogC = lerp(fogC, dot(fogC, half3(0.2126h, 0.7152h, 0.0722h)).xxx, (half)_LandHaze.x);
    half k = ComputeFogIntensity(fogCoord);
    return lerp(fogC, color, lerp(k, 1.0h, (half)_LandHaze.y));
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
    half3 c = pow(abs(sunColor / m), k);
    half lum = dot(sunColor, half3(0.2126, 0.7152, 0.0722));
    return c * (lum / max(dot(c, half3(0.2126, 0.7152, 0.0722)), 1e-4));
}

#endif
