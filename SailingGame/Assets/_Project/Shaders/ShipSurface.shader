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
        _Smoothness ("Smoothness", Range(0, 1)) = 0.12
        _Metallic ("Metallic", Range(0, 1)) = 0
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

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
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
                InitializeShipSurfaceData(i.uv, i.shipPos, viewDist, i.normalWS.y, s, ao);
                float relief = ApplyShipDetail(s, i.shipPos, i.shipNormal);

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
                d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                d.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                d.fogCoord = InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogFactor);
                d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                d.bakedGI = SampleSH(d.normalWS);
                d.shadowMask = half4(1, 1, 1, 1);

                half4 color = UniversalFragmentPBR(d, s);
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
