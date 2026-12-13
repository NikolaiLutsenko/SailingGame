// URP PBR lighting with the clouds' shadow on the sun, shared by the islands' terrain (IslandTerrain.shader) and the
// cliff masses on it (IslandCliff.shader), so both darken under the same cloud. Include after Lighting.hlsl and WeatherFog.hlsl.
#ifndef SAILINGGAME_ISLAND_PBR
#define SAILINGGAME_ISLAND_PBR
#include "SunShadow.hlsl"

// M19.24 (PLAN_TerrainAAA 9.6): extra shade on the sun (1 = none) — the terrain sets it under the forest's crowns
// beyond the real shadows' reach; the cliffs leave it at 1
static half gSunShade = 1.0h;
// TEMPORARY (#116 bench, the terrain sets it from _TerrainBench4.z): 1 the ambient from the sky's SH only (no reflection
// probe, no specular ambient), 2 no additional lights
static uint gCheapLight = 0u;

// URP's UniversalFragmentPBR (17.3) without debug display and clear coat, plus the clouds' shadow on the sun
// (as ShipSurface / Ocean: the darker of the two shadows wins)
half4 TerrainFragmentPBR(InputData d, SurfaceData s)
{
    BRDFData brdf;
    InitializeBRDFData(s, brdf);
    half4 shadowMask = CalculateShadowMask(d);
    AmbientOcclusionFactor aoFactor = CreateAmbientOcclusionFactor(d, s);
    uint meshRenderingLayers = GetMeshRenderingLayer();
    Light mainLight = SunLight(d, aoFactor);
    half cloudShade = CloudShadow(d.positionWS);
    mainLight.shadowAttenuation = min(mainLight.shadowAttenuation, cloudShade) * gSunShade;
    mainLight.color *= CloudGapTint(cloudShade);
    MixRealtimeAndBakedGI(mainLight, d.normalWS, d.bakedGI);
    LightingData ld = CreateLightingData(d, s);
    BRDFData noClearCoat = (BRDFData)0;
    [branch] if (gCheapLight & 1u)
        ld.giColor = d.bakedGI * brdf.diffuse * aoFactor.indirectAmbientOcclusion;
    else
        ld.giColor = GlobalIllumination(brdf, noClearCoat, 0.0h, d.bakedGI, aoFactor.indirectAmbientOcclusion,
                                        d.positionWS, d.normalWS, d.viewDirectionWS, d.normalizedScreenSpaceUV);
#ifdef _LIGHT_LAYERS
    if (IsMatchingLightLayer(mainLight.layerMask, meshRenderingLayers))
#endif
        ld.mainLightColor = LightingPhysicallyBased(brdf, noClearCoat, mainLight, d.normalWS, d.viewDirectionWS, 0.0h, false);

#if defined(_ADDITIONAL_LIGHTS)
    [branch] if (!(gCheapLight & 2u))
    {
    InputData inputData = d;   // URP's LIGHT_LOOP_BEGIN reads it by this name
    uint pixelLightCount = GetAdditionalLightsCount();
    #if USE_CLUSTER_LIGHT_LOOP
    [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
    {
        CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
        Light light = GetAdditionalLight(lightIndex, d, shadowMask, aoFactor);
    #ifdef _LIGHT_LAYERS
        if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
    #endif
            ld.additionalLightsColor += LightingPhysicallyBased(brdf, noClearCoat, light, d.normalWS, d.viewDirectionWS, 0.0h, false);
    }
    #endif
    LIGHT_LOOP_BEGIN(pixelLightCount)
        Light light = GetAdditionalLight(lightIndex, d, shadowMask, aoFactor);
    #ifdef _LIGHT_LAYERS
        if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
    #endif
            ld.additionalLightsColor += LightingPhysicallyBased(brdf, noClearCoat, light, d.normalWS, d.viewDirectionWS, 0.0h, false);
    LIGHT_LOOP_END
    }
#endif
#if defined(_ADDITIONAL_LIGHTS_VERTEX)
    ld.vertexLightingColor += d.vertexLighting * brdf.diffuse;
#endif
    return CalculateFinalColor(ld, s.alpha);
}

#endif
