Shader "SailingGame/Ocean"
{
    Properties
    {
        [Header(Water Color)]
        _DeepColor ("Deep Color", Color) = (0.01, 0.07, 0.16, 1)
        _ScatterColor ("Scatter Color (light inside water)", Color) = (0.0, 0.42, 0.42, 1)
        _BubbleColor ("Bubble Color", Color) = (0.0, 0.3, 0.32, 1)
        _WavePeakScatter ("Wave Peak Scatter (backlit crests)", Range(0, 5)) = 1.6
        _ViewScatter ("View Scatter (wave faces)", Range(0, 2)) = 0.45
        _BubbleDensity ("Bubble Density", Range(0, 1)) = 0.25
        _ScatterHeightScale ("Scatter Height Scale (m)", Float) = 1.5

        [Header(Reflection and Sun)]
        _ReflectionStrength ("Sky Reflection Strength", Range(0, 2)) = 1
        _Roughness ("Roughness (near)", Range(0.01, 0.5)) = 0.06
        _RoughnessDistance ("Roughness Growth With Distance", Range(0, 0.002)) = 0.0004
        _SunSpecular ("Sun Specular", Range(0, 5)) = 1.5

        [Header(Foam)]
        _FoamColor ("Foam Color", Color) = (0.9, 0.95, 0.95, 1)
        _FoamCoverage ("Foam Coverage", Range(0, 1)) = 0.6
        _FoamScale ("Foam Contrast", Range(0.5, 10)) = 4.8
        _FoamFadeDistance ("Foam Fade Distance (m)", Float) = 900
        _FoamNoiseScale ("Foam Noise Scale", Float) = 0.6
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "OceanCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _DeepColor;
            half4 _ScatterColor;
            half4 _BubbleColor;
            half _WavePeakScatter;
            half _ViewScatter;
            half _BubbleDensity;
            float _ScatterHeightScale;
            half _ReflectionStrength;
            half _Roughness;
            float _RoughnessDistance;
            half _SunSpecular;
            half4 _FoamColor;
            half _FoamCoverage;
            half _FoamScale;
            float _FoamFadeDistance;
            float _FoamNoiseScale;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float2 baseXZ     : TEXCOORD1;
                float  height     : TEXCOORD2;
                float  fogCoord   : TEXCOORD3;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = OceanDisplacedWorldPos(v.positionOS.xyz, o.baseXZ, o.height);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            float Ocean_D_GGX(float NdotH, float a)
            {
                float a2 = a * a;
                float d = NdotH * NdotH * (a2 - 1.0) + 1.0;
                return a2 / (PI * d * d + 1e-6);
            }

            float Ocean_G_SchlickGGX(float x, float a)
            {
                float k = a * 0.5;
                return x / (x * (1.0 - k) + k);
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 posWS = i.positionWS;
                float3 V = GetWorldSpaceNormalizeViewDir(posWS);
                float dist = distance(_WorldSpaceCameraPos, posWS);

                float4 turb;
                float3 N = OceanNormal(i.baseXZ, turb);

                Light mainLight = GetMainLight(TransformWorldToShadowCoord(posWS));
                float3 L = mainLight.direction;
                half shadow = mainLight.shadowAttenuation;
                half3 lightColor = mainLight.color;

                float NdotV = max(dot(N, V), 1e-4);
                float NdotL = saturate(dot(N, L));
                float3 H = normalize(L + V);
                float NdotH = saturate(dot(N, H));

                float fresnel = 0.02 + 0.98 * pow(1.0 - NdotV, 5.0);

                // --- Sky reflection
                float roughness = saturate(_Roughness + dist * _RoughnessDistance);
                float3 R = reflect(-V, N);
                R.y = abs(R.y);
                half3 reflection = GlossyEnvironmentReflection(R, sqrt(roughness), 1.0) * _ReflectionStrength;

                // --- Subsurface scattering (Atlas, GDC 2019)
                half3 ambient = SampleSH(float3(0, 1, 0));
                float h = max(0.0, i.height) / max(_ScatterHeightScale, 0.01);
                float k1 = _WavePeakScatter * h * pow(saturate(dot(L, -V)), 4.0) * pow(saturate(0.5 - 0.5 * dot(L, N)), 3.0);
                float k2 = _ViewScatter * pow(NdotV, 2.0);
                float k3 = _BubbleDensity * NdotL;
                half3 scatter = (k1 + k2) * _ScatterColor.rgb * lightColor * lerp(0.4, 1.0, shadow)
                              + k3 * _BubbleColor.rgb * lightColor * shadow
                              + _DeepColor.rgb * (ambient + lightColor * 0.15);

                // --- Sun specular (GGX): sparkles near the camera, broad glitter far away
                float a = max(roughness, 0.002); // roughness is GGX alpha
                float spec = Ocean_D_GGX(NdotH, a) * Ocean_G_SchlickGGX(NdotL, a) * Ocean_G_SchlickGGX(NdotV, a) / (4.0 * NdotV);
                spec = min(spec, 200.0); // avoid fireflies
                half3 specular = lightColor * spec * fresnel * NdotL * shadow * _SunSpecular;

                half3 color = lerp(scatter, reflection, fresnel) + specular;

                // --- Foam: turbulence (compression that recovers slowly) -> trailing foam streaks
                // Only large and medium cascades: foam comes from breaking waves, not from ripples
                float compression = (1.0 - turb.x) + 0.7 * (1.0 - turb.y);
                float2 fp = i.baseXZ * _FoamNoiseScale;
                float n = OceanValueNoise(fp + _OceanTime * 0.03) * 0.55
                        + OceanValueNoise(fp * 2.3 - _OceanTime * 0.05) * 0.3
                        + OceanValueNoise(fp * 5.1) * 0.15;
                float threshold = lerp(1.0, 0.1, _FoamCoverage);
                float foam = saturate((compression - threshold) * _FoamScale);
                foam = saturate(foam * (0.35 + 1.3 * n) - 0.15 * (1.0 - foam));
                // Far away the foam texture averages into a white haze: fade it out instead
                float foamFade = saturate(1.0 - dist / max(_FoamFadeDistance, 1.0));
                foam *= foamFade * foamFade;
                half3 foamLit = _FoamColor.rgb * (ambient + lightColor * (NdotL * 0.7 + 0.3) * lerp(0.5, 1.0, shadow));
                color = lerp(color, foamLit, foam);

                color = MixFog(color, i.fogCoord);
                return half4(color, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertDepth
            #pragma fragment fragDepth

            float4 vertDepth(float4 positionOS : POSITION) : SV_POSITION
            {
                float2 baseXZ; float height;
                return TransformWorldToHClip(OceanDisplacedWorldPos(positionOS.xyz, baseXZ, height));
            }

            half fragDepth(float4 positionCS : SV_POSITION) : SV_Target
            {
                return positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertDN
            #pragma fragment fragDN
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            struct VaryingsDN
            {
                float4 positionCS : SV_POSITION;
                float2 baseXZ     : TEXCOORD0;
            };

            VaryingsDN vertDN(float4 positionOS : POSITION)
            {
                VaryingsDN o;
                float height;
                o.positionCS = TransformWorldToHClip(OceanDisplacedWorldPos(positionOS.xyz, o.baseXZ, height));
                return o;
            }

            half4 fragDN(VaryingsDN i) : SV_Target
            {
                float4 turb;
                float3 n = OceanNormal(i.baseXZ, turb);
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 oct = PackNormalOctQuadEncode(n);
                    half3 packed = PackFloat2To888(saturate(oct * 0.5 + 0.5));
                    return half4(packed, 0);
                #else
                    return half4(n, 0);
                #endif
            }
            ENDHLSL
        }
    }

    FallBack Off
}
