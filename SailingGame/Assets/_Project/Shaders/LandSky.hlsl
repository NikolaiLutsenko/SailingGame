#ifndef SAILING_LAND_SKY
#define SAILING_LAND_SKY
// #336, after WeatherFog.hlsl. A ship in a hill's shade: the hill stands before the sky on the sun's side, whose warm light and
// glints still lay on her. That side's light alone, as an ambient probe, is taken out of the whole sky's (World/LandShade)
float4 _LandSkyAr, _LandSkyAg, _LandSkyAb, _LandSkyBr, _LandSkyBg, _LandSkyBb, _LandSkyC;   // as unity_SHAr …
float4 _LandSkySide;   // xy: toward the sun, level; z: cos of half the hidden side; w: how much is hidden, 0 … 1
float4 _LandSkyTop;    // xy: sin of the height where the hidden side begins to end, and ends

// full: the whole sky's light on a surface facing n
half3 LandSkyLight(half3 full, half3 n, half landShade)
{
    half hide = (half)_LandSkySide.w * (1.0h - landShade);
    [branch] if (hide < 0.004h) return full;
    half4 at = half4(n, 1.0h), b = n.xyzz * n.yzzx;
    half3 side = half3(dot((half4)_LandSkyAr, at), dot((half4)_LandSkyAg, at), dot((half4)_LandSkyAb, at))
               + half3(dot((half4)_LandSkyBr, b), dot((half4)_LandSkyBg, b), dot((half4)_LandSkyBb, b))
               + (half3)_LandSkyC.rgb * (n.x * n.x - n.y * n.y);
    return max(full * 0.05h, full - hide * max(side, 0.0h));
}

// × the sky mirrored in the direction r
half LandSkyMirror(half3 r, half landShade)
{
    half hide = (half)_LandSkySide.w * (1.0h - landShade);
    half toSun = dot(r.xz, (half2)_LandSkySide.xy) / max(length(r.xz), 0.01h);
    return 1.0h - hide * smoothstep((half)_LandSkySide.z - 0.25h, (half)_LandSkySide.z + 0.25h, toSun)
                       * (1.0h - smoothstep((half)_LandSkyTop.x, (half)_LandSkyTop.y, r.y));
}
#endif
