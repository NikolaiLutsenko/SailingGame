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

// #336: the hills' shade without a shadow map (World/LandShade): how high it stands over a point, at two places of the sun
// the time runs between. 1 lit, 0 in the shade
TEXTURE2D(_LandShadeA); TEXTURE2D(_LandShadeB);
float4 _LandShadeRect;    // xy: world xz of the map's corner; z: 1 / its size, m; w: from A to B
float4 _LandShadeInfo;    // x: on; y: world y of the bottom; z: the height over it, m; w: how dark, 0 … 1
static float gLandLift = 0.0;   // the true ground over the drawn one, m: a coarse mesh far away must not shade itself
// a sampler must belong to a texture the shader reads; one without the clouds' shadow says so
#ifndef LAND_SHADE_SAMPLER
#define LAND_SHADE_SAMPLER sampler_CloudShadowMap
#endif
half LandShade(float3 positionWS)
{
    [branch] if (_LandShadeInfo.x < 0.5) return 1.0h;
    float2 uv = (positionWS.xz - _LandShadeRect.xy) * _LandShadeRect.z;
    [branch] if (any(uv < 0.0) || any(uv > 1.0)) return 1.0h;
    float top = lerp(SAMPLE_TEXTURE2D_LOD(_LandShadeA, LAND_SHADE_SAMPLER, uv, 0).r, SAMPLE_TEXTURE2D_LOD(_LandShadeB, LAND_SHADE_SAMPLER, uv, 0).r, _LandShadeRect.w);
    float over = positionWS.y + gLandLift - (_LandShadeInfo.y + top * _LandShadeInfo.z);
    return (half)lerp(1.0, smoothstep(-1.5, 0.5, over), _LandShadeInfo.w);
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
// #307 (the user: against the sun a slope came out light grey and the mountain behind it black): toward a low sun the haze
// before the land is in the land's own shade. As bright as the sky behind it and greyed, it lit the slope up: there it is
// darker by this share, and keeps more of its colour
#define LAND_BACKLIT 0.6h
// far (0…1): how far past the real land it lies. By day the greying goes there: over 10–20 km the grey haze, not the woods, made
// the colour, a pale brown (the user, 2026-12-23). With a low sun it stays: without it the land turns yellow (M19.18)
half3 LandFogColor(float3 viewDirWS, half far)
{
    half3 fogC = WeatherFogColor(viewDirWS);
    half low = (half)(saturate(1.0 - 2.5 * _WeatherSunDir.y) * saturate((_WeatherSunDir.y + 0.2) * 10.0));
    half toSun = (half)saturate(dot(-viewDirWS.xz, _WeatherSunDir.xz) / max(length(viewDirWS.xz) * length(_WeatherSunDir.xz), 1e-4));
    fogC = lerp(fogC, dot(fogC, half3(0.2126h, 0.7152h, 0.0722h)).xxx, (half)_LandHaze.x * (1.0h - 0.6h * low) * (1.0h - 0.75h * far * (1.0h - low)));
    return fogC * (1.0h - LAND_BACKLIT * low * toSun * toSun);
}

half3 LandFogColor(float3 viewDirWS) { return LandFogColor(viewDirWS, 0.0h); }

half3 LandFog(half3 color, float3 viewDirWS, float fogCoord)
{
    half3 fogC = LandFogColor(viewDirWS);
    // past 5 km half as fast, as the far islands' (FarIslands.hlsl, FarClear): or the land changes when it takes a model's place (#358)
    half k = ComputeFogIntensity(fogCoord - 0.5 * max(fogCoord - 5000.0 * unity_FogParams.x, 0.0));
    return lerp(fogC, color, lerp(k, 1.0h, (half)_LandHaze.y));
}

// The sea fog's map (Weather/FogEffect, set globally): where it lies thick; the vapour over the land lies there too
TEXTURE2D(_FogMap);       // each spread evenly over 0..1 — r: a zone's thickness; g: its height; b: puffs' thickness; a: theirs of height
float4 _FogMapAt;         // xy: the map's shift, m; z: 1 / its side, m; w: its texel, m
float4 _FogShape;         // of the map's r: thin fog from x, whole at y; thick from z, whole at w
float _FogThin;           // thin fog's share of the thickest

// How thick the fog is by its map, 0…1.35; soft: its banks' edges wider by this share of the map
float FogDensity(float4 m, float soft)
{
    float4 s = _FogShape + float4(-soft, soft, -soft, soft);
    return lerp(_FogThin * smoothstep(s.x, s.y, m.r), 1.0, smoothstep(s.z, s.w, m.r)) * lerp(0.55, 1.35, m.b);
}

// The vapour over the land in foggy weather (the user, 2026-12-23): the sea's fog gone ashore — by its map, moving with it, in
// its colour (its own patches lay where the water was clear, and the sun made it pink) — thinner with the height. One field for
// the terrain, its plants and rocks and for the far islands (M22.10). None right by the camera. Before LandFog.
// Set globally by World/FarIslands: a how foggy; 0 = none
float4 _LandVapour;
TEXTURE2D(_LandHollow);    // FarLand.Hollows: 0 a ridge, 0.5 a plain, 1 a valley; it gathers there and lies higher up in it
float4 _LandHollowRect;    // xy: the corner, world xz; z: 1 / the side
#define LAND_VAPOUR 0.7h   // at its thickest

// even: no patches (a silhouette: its columns lie at distances that jump, the patches came out as stripes)
half3 LandVapour(half3 color, float3 positionWS, bool even)
{
    [branch] if (_LandVapour.a > 0.003)
    {
        float3 to = positionWS - _WorldSpaceCameraPos;
        float way = max(length(to), 1.0);
        // (on a slope a bank's narrow edge stood up as a curtain)
        float dens = even ? 0.5 : FogDensity(SAMPLE_TEXTURE2D_LOD(_FogMap, sampler_LinearRepeat, (positionWS.xz + _FogMapAt.xy) * _FogMapAt.z, 1), 0.16);
        float low = even ? 0.5 : SAMPLE_TEXTURE2D_LOD(_LandHollow, sampler_LinearClamp, (positionWS.xz - _LandHollowRect.xy) * _LandHollowRect.z, 0).r;
        half mist = (half)(dens * lerp(0.2, 1.8, low) * exp(-max(positionWS.y, 0.0) / lerp(60.0, 260.0, low)) * smoothstep(120.0, 700.0, way) * (1.5 - abs(to.y) / way));
        half3 c = lerp(WeatherFogColor(-normalize(float3(to.x, 0.02 * way, to.z))), unity_FogColor.rgb, 0.35h);   // as SeaFog.shader
        c = lerp(c, dot(c, half3(0.2126h, 0.7152h, 0.0722h)).xxx, 0.3h);
        color = lerp(color, c, min(mist * LAND_VAPOUR * (half)_LandVapour.a, 0.9h));
    }
    return color;
}
half3 LandVapour(half3 color, float3 positionWS) { return LandVapour(color, positionWS, false); }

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
