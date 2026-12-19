#ifndef SAILING_SUN_SHADOW
#define SAILING_SUN_SHADOW
// The sun's shadow read only where there can be one (after URP's Lighting.hlsl)

// The sun's soft shadow at a point within its reach: plain reads of the map spread over a disk, instead of URP's 16 with
// their dear weights (2026-12-11). URP's cheapest (4 reads) was jagged and flickered — the user.
// The shaders that use it go without the _SHADOWS_SOFT keyword: even unused, URP's soft code in them cost
static const float2 SunDisk[12] =
{
    float2( 0.2041,  0.0000), float2(-0.2607,  0.2388), float2( 0.0399, -0.4547), float2( 0.3286,  0.4286),
    float2(-0.6030, -0.1069), float2( 0.5710, -0.3638), float2(-0.1905,  0.7110), float2(-0.3638, -0.7015),
    float2( 0.7890,  0.2874), float2(-0.8188,  0.3486), float2( 0.3883, -0.8512), float2( 0.2986,  0.9321),
};
half SunDiskShadow(float4 shadowCoord)
{
#if !defined(MAIN_LIGHT_CALCULATE_SHADOWS)
    return 1.0h;
#else
    float2 r = 3.0 * _MainLightShadowmapSize.xy;
    float sum = 0.0;
    [unroll] for (int k = 0; k < 12; k++)
        sum += SAMPLE_TEXTURE2D_SHADOW(_MainLightShadowmapTexture, sampler_LinearClampCompare, float3(shadowCoord.xy + SunDisk[k] * r, shadowCoord.z));
    half lit = lerp(1.0, sum / 12.0, _MainLightShadowParams.x);
    return BEYOND_SHADOW_FAR(shadowCoord) ? 1.0h : lit;
#endif
}

half SunShadowSoft(float4 shadowCoord, float3 positionWS)
{
    half lit = SunDiskShadow(shadowCoord);
#if defined(_MAIN_LIGHT_SHADOWS_CASCADE) && defined(MAIN_LIGHT_CALCULATE_SHADOWS)
    // Only pay for a second disk within the outer tenth of a split sphere.
    int cascade = (int)ComputeCascadeIndex(positionWS);
    [branch] if (cascade < 2)
    {
        float3 delta = positionWS - (cascade == 0 ? _CascadeShadowSplitSpheres0.xyz : _CascadeShadowSplitSpheres1.xyz);
        float3 outer = positionWS - (cascade == 0 ? _CascadeShadowSplitSpheres1.xyz : _CascadeShadowSplitSpheres2.xyz);
        float ratio = dot(delta, delta) / max(0.001, _CascadeShadowSplitSphereRadii[cascade]);
        [branch] if (ratio > 0.81 && dot(outer, outer) < _CascadeShadowSplitSphereRadii[cascade + 1])
        {
            float4 next = mul(_MainLightWorldToShadow[cascade + 1], float4(positionWS, 1));
            lit = lerp(lit, SunDiskShadow(next), smoothstep(0.81, 1.0, ratio));
        }
    }
#endif
    return lit;
}

// GetMainLight(InputData, …) of URP with that. Past the shadows' reach URP answers "lit" only after all the soft shadow's
// taps (M8.5): none are taken there
Light SunLight(InputData d, AmbientOcclusionFactor ao)
{
    Light light = GetMainLight();
    [branch] if (!(BEYOND_SHADOW_FAR(d.shadowCoord)))
        light.shadowAttenuation = lerp(SunShadowSoft(d.shadowCoord, d.positionWS), 1.0h, GetMainLightShadowFade(d.positionWS));
#if defined(_SCREEN_SPACE_OCCLUSION) && !defined(_SURFACE_TYPE_TRANSPARENT)
    light.color *= ao.directAmbientOcclusion;
#endif
    return light;
}
#endif
