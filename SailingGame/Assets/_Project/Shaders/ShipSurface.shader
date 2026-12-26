Shader "SailingGame/ShipSurface"
{
    // Wood, iron and rope of a ship: the model's colour and normal maps, plus what makes it look like used wood and not
    // plastic: baked ambient occlusion (a 3D texture around the ship, Editor/ShipSurfaceBuilder), dirt in crevices,
    // each plank a little different in colour and gloss, fine grain up close, and on the hull planking a wet dark band
    // at the waterline, weed below it, faint salt above it.
    // Needs TEXCOORD2 = ship-space position (written by ShipSurfaceBuilder) for the AO and the per-plank variation.
    Properties
    {
        [MainTexture] _BaseMap ("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor ("Base Color", Color) = (1, 1, 1, 1)
        [Normal] _BumpMap ("Normal Map", 2D) = "bump" {}
        _BumpScale ("Normal Strength", Float) = 1
        [Toggle(_NORMALMAP)] _UseNormalMap ("Use Normal Map", Float) = 0
        // Only a part painted and gilt in one texture (a carved figurehead, M13): R metallic, G smoothness, × the two below
        [NoScaleOffset] _MaskMap ("Metal (R), Smoothness (G)", 2D) = "white" {}
        _Smoothness ("Smoothness", Range(0, 1)) = 0.12
        _Metallic ("Metallic", Range(0, 1)) = 0
        _ShadowSkyKeep ("Metal: Sky Reflection Kept In Shadow", Range(0, 1)) = 0.4
        _SmoothnessVariation ("Smoothness Variation Per Plank", Range(0, 0.3)) = 0.06
        _ColorVariation ("Colour Variation Per Plank", Range(0, 0.3)) = 0.08
        _GrainStrength ("Fine Grain Up Close", Range(0, 0.5)) = 0.12
        _Saturation ("Colour Saturation", Range(0, 1.5)) = 1
        _Brightness ("Colour Brightness", Range(0, 1.5)) = 1
        _Cutoff ("Alpha Cutoff (unused)", Range(0, 1)) = 0.5

        [Header(Baked Ambient Occlusion)]
        [NoScaleOffset] _AOVolume ("AO Volume", 3D) = "white" {}
        _AOVolumeMin ("Volume Min (ship space)", Vector) = (0, 0, 0, 0)
        _AOVolumeInvSize ("Volume 1 / Size", Vector) = (0, 0, 0, 0)
        _AOFlat ("Bake Value Off A Flat Surface", Range(0.05, 1)) = 0.58
        _AOStrength ("AO Strength", Range(0, 1)) = 1
        _AODirt ("Dirt In Crevices", Range(0, 1)) = 0.35

        [Header(Hull Planking At The Waterline)]
        [Toggle] _HullWet ("Hull Planking", Float) = 0
        _MastRime ("Mast rime around the spar", Range(0, 1)) = 0
        _WaterlineY ("Waterline (ship space)", Float) = 0
        _WetHeight ("Wet Band Height (m)", Range(0, 3)) = 1.1
        _WetDarken ("Wet Wood Brightness", Range(0, 1)) = 0.6
        _WetSmoothness ("Wet Wood Smoothness", Range(0, 1)) = 0.55
        _WeedColor ("Weed Tint", Color) = (0.42, 0.46, 0.3, 1)
        _SaltStrength ("Salt Streaks", Range(0, 1)) = 0

        [Header(Detail Material  CC0 PBR set in ship space)]
        [NoScaleOffset] _DetailArray ("Detail Array (R bright, G rough, B AO, A height)", 2DArray) = "" {}
        _DetailSlice ("Slice (-1 = none)", Float) = -1
        _DetailScale ("Metres Per Tile", Float) = 2
        _DetailAlbedo ("Colour", Range(0, 1)) = 0.6
        _DetailRough ("Roughness", Range(0, 1)) = 0.6
        _DetailAO ("Crevices", Range(0, 1)) = 0.6
        _DetailBump ("Relief", Range(0, 3)) = 1

        [Header(Battle Damage  per ship and set by ShipDamage)]
        _BattleDamage ("Battle Damage", Range(0, 1)) = 0
        [HideInInspector] _BattleParts ("Battle Damage: port, starboard, bow, stern", Vector) = (0, 0, 0, 0)
        [HideInInspector] _BattleSpan ("Hull: zMin, 1 / length, centre x, bow sign", Vector) = (0, 0, 0, 1)
        [HideInInspector] _BattleEnd ("Bow and stern, share of length", Float) = 0.12

        [Header(Planking and Wear)]
        _SeamStrength ("Plank Seams", Range(0, 1)) = 0
        _PlankWidth ("Plank Width (m)", Float) = 0.24
        _PlankLength ("Plank Length (m)", Float) = 6
        _HueVariation ("Hue Variation Per Plank", Range(0, 0.2)) = 0.03
        _Wear ("Everyday Wear", Range(0, 1)) = 0.3
        _Puddles ("Puddles On Decks", Range(0, 1)) = 0
        _Algae ("Slime And Weed At The Waterline", Range(0, 1)) = 0

        [Header(Lit From Inside At Night  set by ShipLanterns)]
        _Glow ("Glow (rgb linear, w uneven)", Vector) = (0, 0, 0, 0)
        [HideInInspector] _GunThaw ("Gun Thaw (Ship/GunThaw)", Vector) = (0, 0, 0, 0)
        [HideInInspector] _GunThawM0 ("Gun Thaw M0", Vector) = (0, 0, 0, 0)
        [HideInInspector] _GunThawM1 ("Gun Thaw M1", Vector) = (0, 0, 0, 0)
        [HideInInspector] _GunThawP0 ("Gun Thaw P0", Vector) = (0, 0, 0, 0)
        [HideInInspector] _GunThawP1 ("Gun Thaw P1", Vector) = (0, 0, 0, 0)

        [HideInInspector] _Cull ("Cull", Float) = 2
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "IgnoreProjector" = "True" }
        LOD 300

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag

            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local_fragment _SHIP_MASKMAP

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #pragma multi_compile_instancing

            #include "ShipSurfaceInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "RigFade.hlsl"
            #include "WeatherFog.hlsl"

            // Instanced guns (CannonInstancer) share one mesh with no ship-space data of its own: the draw sets these (property
            // block, per ship), and the ship-space position and normal come from world space. Globals, not material values: the
            // ship's other renderers never set them (0 = read TEXCOORD2/3). MECHANICS.md -> M15
            float4x4 _WorldToShip;
            float _ShipSpaceFromWorld;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float2 uv         : TEXCOORD0;
                float3 shipPos    : TEXCOORD2;
                float3 shipNormal : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                half3 normalWS    : TEXCOORD2;
                half4 tangentWS   : TEXCOORD3;
                float3 shipPos    : TEXCOORD4;
                half fogFactor    : TEXCOORD5;
                float3 shipNormal : TEXCOORD6;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            #include "SunShadow.hlsl"
            #include "LandSky.hlsl"

            // How open to the air this pixel is (the baked AO), 1 = open: lanterns, flashes and fires cast no shadows, so their
            // light went through the deck into the holds and cabins under it. MECHANICS.md -> M17.15
            static half gShipOpen = 1.0h;
            float _Shadowless;   // 1: night, no shadows (WeatherSky)

            // URP's UniversalFragmentPBR (17.3), minus debug display and clear coat, with one change: the sky reflection
            // toward the sun (the baked cubemap holds the Mie glow around it, though not the disc) is shadowed by the
            // main light's shadow. URP leaves reflections unshadowed, so shaded iron glinted with the light behind it.
            // MECHANICS.md -> M14.6
            half4 ShipFragmentPBR(InputData d, SurfaceData s)
            {
                BRDFData brdf;
                InitializeBRDFData(s, brdf);
                half4 shadowMask = CalculateShadowMask(d);
                AmbientOcclusionFactor aoFactor = CreateAmbientOcclusionFactor(d, s);
                uint meshRenderingLayers = GetMeshRenderingLayer();
                Light mainLight = SunLight(d, aoFactor);
                // The ship's own shadows and the cloud's shut out the same sun: the darker wins (multiplied, a ship
                // in a cloud's full shadow showed its own shadows twice dark; 2026-12-09, the user)
                half cloudShade = CloudShadow(d.positionWS);
                mainLight.shadowAttenuation = min(mainLight.shadowAttenuation, cloudShade);
                mainLight.shadowAttenuation *= lerp(1.0h, gShipOpen, (half)_Shadowless);   // no moon between the decks
                mainLight.color *= CloudGapTint(cloudShade);
                MixRealtimeAndBakedGI(mainLight, d.normalWS, d.bakedGI);
                LightingData ld = CreateLightingData(d, s);

                half3 R = reflect(-d.viewDirectionWS, d.normalWS);
                half toSun = saturate(dot(R, mainLight.direction));
                toSun *= toSun; toSun *= toSun; toSun *= toSun;              // ^8: ~0.3 at 30°, ~0.06 at 45° off the sun
                // The rest of the sky too, on metal: shaded gilt mirrored the bright (at dusk red) sky and glowed like a
                // lamp against the dark paint around it
                half keep = lerp(1.0h, _ShadowSkyKeep, s.metallic) * (1.0h - toSun);
                half sunOcc = lerp(1.0h, mainLight.shadowAttenuation, 1.0h - keep);
                half NoV = saturate(dot(d.normalWS, d.viewDirectionWS));
                half3 indirectDiffuse = LandSkyLight(d.bakedGI, d.normalWS, gLandShade) * aoFactor.indirectAmbientOcclusion;
                half3 indirectSpecular = GlossyEnvironmentReflection(R, d.positionWS, brdf.perceptualRoughness, 1.0h,
                                                                     d.normalizedScreenSpaceUV)
                                       * aoFactor.indirectAmbientOcclusion * sunOcc * LandSkyMirror(R, gLandShade);
                ld.giColor = EnvironmentBRDF(brdf, indirectDiffuse, indirectSpecular, Pow4(1.0h - NoV));

                BRDFData noClearCoat = (BRDFData)0;
            #ifdef _LIGHT_LAYERS
                if (IsMatchingLightLayer(mainLight.layerMask, meshRenderingLayers))
            #endif
                    ld.mainLightColor = LightingPhysicallyBased(brdf, noClearCoat, mainLight, d.normalWS, d.viewDirectionWS, 0.0h, false);

            #if defined(_ADDITIONAL_LIGHTS)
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
            #endif
            #if defined(_ADDITIONAL_LIGHTS_VERTEX)
                ld.vertexLightingColor += d.vertexLighting * brdf.diffuse;
            #endif
                ld.additionalLightsColor *= gShipOpen;
            #if REAL_IS_HALF
                return min(CalculateFinalColor(ld, s.alpha), HALF_MAX);
            #else
                return CalculateFinalColor(ld, s.alpha);
            #endif
            }

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                VertexPositionInputs pos = GetVertexPositionInputs(v.positionOS.xyz);
                VertexNormalInputs nrm = GetVertexNormalInputs(v.normalOS, v.tangentOS);
                o.positionCS = pos.positionCS;
                o.positionWS = pos.positionWS;
                o.normalWS = nrm.normalWS;
                real sign = v.tangentOS.w * GetOddNegativeScale();
                o.tangentWS = half4(nrm.tangentWS, sign);
                o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
                o.shipPos = v.shipPos;
                o.shipNormal = v.shipNormal;
                if (_ShipSpaceFromWorld > 0.5)
                {
                    // As ShipSurfaceBuilder writes them: the normal in ship space, the AO sample 0.3 m (SampleOffset) off the surface
                    float3 nShip = normalize(mul((float3x3)_WorldToShip, (float3)nrm.normalWS));
                    o.shipNormal = nShip;
                    o.shipPos = mul(_WorldToShip, float4(pos.positionWS, 1.0)).xyz + nShip * 0.3;
                }
                o.fogFactor = ComputeFogFactor(pos.positionCS.z);
                return o;
            }

            half4 frag(Varyings i, FRONT_FACE_TYPE frontFace : FRONT_FACE_SEMANTIC) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                RigFadeClipWS(i.positionCS, i.positionWS);
                float viewDist = distance(i.positionWS, GetCameraPositionWS());
                SurfaceData s;
                half ao;
                InitializeShipSurfaceData(i.uv, i.shipPos, i.shipNormal, viewDist, i.normalWS.y, s, ao);
                gShipOpen = smoothstep(0.08h, 0.4h, ao);
                float relief = ApplyShipDetail(s, i.shipPos, i.shipNormal);
                ApplyShipWet(s, i.normalWS.y);
                ApplyShipFrost(s, i.normalWS.y, i.shipPos, viewDist);
                [branch] if (_Glow.r > 0.0)
                {
                    half uneven = 0.02 + 0.98 * smoothstep(0.48, 0.6, ShipNoise3(i.shipPos * 0.55 + 17.0));
                    s.emission = _Glow.rgb * lerp(1.0h, uneven, _Glow.w);
                }

                InputData d = (InputData)0;
                d.positionWS = i.positionWS;
                d.positionCS = i.positionCS;
                half3 n = IS_FRONT_VFACE(frontFace, true, false) ? i.normalWS : -i.normalWS;
            #if defined(_NORMALMAP)
                float sgn = i.tangentWS.w;
                float3 bitangent = sgn * cross(n, i.tangentWS.xyz);
                half3x3 tangentToWorld = half3x3(i.tangentWS.xyz, bitangent, n);
                d.tangentToWorld = tangentToWorld;
                d.normalWS = TransformTangentToWorld(s.normalTS, tangentToWorld);
            #else
                d.normalWS = n;
            #endif
                d.normalWS = NormalizeNormalPerPixel(d.normalWS);
                // Relief of the detail material: bump from the height's screen derivatives (no tangents), up close only
                float bumpFade = saturate(1.0 - viewDist / 70.0);
                if (bumpFade > 0.0)
                {
                    float3 dpdx = ddx(i.positionWS), dpdy = ddy(i.positionWS);
                    float hx = ddx(relief) * bumpFade, hy = ddy(relief) * bumpFade;
                    float3 r1 = cross(dpdy, d.normalWS), r2 = cross(d.normalWS, dpdx);
                    float det = dot(dpdx, r1);
                    float3 grad = (det < 0.0 ? -1.0 : 1.0) * (hx * r1 + hy * r2);
                    float3 bumped = abs(det) * d.normalWS - grad;
                    if (dot(bumped, bumped) > 1e-20) d.normalWS = normalize(bumped);
                }
                // Specular anti-aliasing (Kaplanyan & Hoffman 2016): where the normal swings within a pixel (plank seams
                // in the normal map, the derivative bump above, small round parts far off) a sharp highlight hops from
                // pixel to pixel and the seams flicker as the camera moves. Widen the highlight by that swing instead.
                // MECHANICS.md -> M14.5
                {
                    float3 dndx = ddx(d.normalWS), dndy = ddy(d.normalWS);
                    float variance = 0.25 * (dot(dndx, dndx) + dot(dndy, dndy));
                    float kernel = min(2.0 * variance, 0.18);
                    float a = PerceptualRoughnessToRoughness(1.0 - s.smoothness);
                    s.smoothness = 1.0 - RoughnessToPerceptualRoughness(sqrt(saturate(a * a + kernel)));
                }
                d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                d.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                d.fogCoord = InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogFactor);
                d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                d.bakedGI = SampleSH(d.normalWS);
                d.shadowMask = half4(1, 1, 1, 1);

                half4 color = ShipFragmentPBR(d, s);
                color.rgb = MixFogColor(color.rgb, WeatherFogColor(d.viewDirectionWS), d.fogCoord);
                return half4(color.rgb, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "ShipSurfaceInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthOnlyVertex
            #pragma fragment ShipDepthOnlyFragment
            #pragma multi_compile_instancing
            #include "ShipSurfaceInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            #include "RigFade.hlsl"

            half ShipDepthOnlyFragment(Varyings input) : SV_TARGET
            {
                UNITY_SETUP_INSTANCE_ID(input);
                RigFadeClip(input.positionCS);
                return DepthOnlyFragment(input);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthNormalsVertex
            #pragma fragment ShipDepthNormalsFragment
            #pragma shader_feature_local _NORMALMAP
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include "ShipSurfaceInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitDepthNormalsPass.hlsl"
            #include "RigFade.hlsl"

            void ShipDepthNormalsFragment(Varyings input, out half4 outNormalWS : SV_Target0
            #ifdef _WRITE_RENDERING_LAYERS
                , out uint outRenderingLayers : SV_Target1
            #endif
            )
            {
                UNITY_SETUP_INSTANCE_ID(input);
                RigFadeClip(input.positionCS);
                DepthNormalsFragment(input, outNormalWS
                #ifdef _WRITE_RENDERING_LAYERS
                    , outRenderingLayers
                #endif
                );
            }
            ENDHLSL
        }
    }
    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
