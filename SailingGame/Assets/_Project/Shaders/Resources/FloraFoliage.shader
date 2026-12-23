// The islands' trees, palms and bushes near the camera (World/IslandFlora, MECHANICS.md M19.6, #295) — leaves and bark,
// instanced. Lit as the impostors further off (FloraImpostor.shader: the sun by N·L, the sky by its light probe), and,
// as the land under them, with the clouds' shadow and the land's haze (IslandPBR / WeatherFog). URP Lit had none of the
// three: the trees read as standing in another light than the slope (the user: «as if in another space»). Plus
// (the practice of SpeedTree and of the forests of Horizon Zero Dawn and Far Cry 5):
//  · the crown's own shade baked into the vertices (FloraMeshes.Shade: COLOR.r — deeper in the crown and lower, darker);
//  · the forest's shade on trunks and low leaves: the terrain's crown cover (the AO texture's b) at the plant's foot,
//    stronger the lower the vertex (COLOR.g = its height in the plant) — the user: «the trunks deep in the forest are too light»;
//  · the sun through the leaves: against the sun, the leaves glow (their colour × the sun), softly.
// The numbers: _FoliageParams, set by IslandFlora (x through-light, y forest shade, z own shade on the sun on leaves,
// w on bark).
Shader "SailingGame/Foliage"
{
    Properties
    {
        _BaseMap ("Base map", 2D) = "white" {}
        _BaseColor ("Base colour", Color) = (1, 1, 1, 1)
        _BumpMap ("Normal map", 2D) = "bump" {}
        _BumpScale ("Normal strength", Float) = 1
        _Cutoff ("Cut-out", Float) = 0.45
        _Leaf ("Leaves (cut out, through-light)", Float) = 1
        _Cull ("Cull", Float) = 0
        _AlphaToMask ("Alpha to coverage", Float) = 1
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
    TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
    CBUFFER_START(UnityPerMaterial)
    float4 _BaseMap_ST;
    half4 _BaseColor;
    half _BumpScale, _Cutoff, _Leaf, _Cull, _AlphaToMask;
    CBUFFER_END
    float4 _FoliageParams;

    // the leaf cut-out in the depth and shadow passes: hard, at the material's threshold
    void LeafClip(float2 uv)
    {
        if (_Leaf > 0.5) clip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv).a * _BaseColor.a - _Cutoff);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull [_Cull]
            AlphaToMask [_AlphaToMask]

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../WeatherFog.hlsl"
            #include "../SunShadow.hlsl"

            TEXTURE2D(_IslandAOTex); SAMPLER(sampler_IslandAOTex);
            float4 _IslandAOParams;
            float4 _IslandMapOrigin;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float2 uv         : TEXCOORD0;
                float4 color      : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS    : TEXCOORD1;
                half4 tangentWS   : TEXCOORD2;
                float2 uv         : TEXCOORD3;
                half shade        : TEXCOORD4;   // the crown's own shade × the forest's
                half fogFactor    : TEXCOORD5;
            };

            Varyings vert(Attributes v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Varyings o = (Varyings)0;
                VertexPositionInputs pos = GetVertexPositionInputs(v.positionOS.xyz);
                VertexNormalInputs nrm = GetVertexNormalInputs(v.normalOS, v.tangentOS);
                o.positionCS = pos.positionCS;
                o.positionWS = pos.positionWS;
                o.normalWS = (half3)nrm.normalWS;
                o.tangentWS = half4((half3)nrm.tangentWS, (half)(v.tangentOS.w * GetOddNegativeScale()));
                o.uv = v.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                // the forest round the plant: the terrain's crown cover at its foot (one read a vertex)
                half cover = 0.0h;
                if (_IslandAOParams.x > 0.0)
                {
                    float2 foot = float2(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m23) - _IslandMapOrigin.xz;
                    cover = SAMPLE_TEXTURE2D_LOD(_IslandAOTex, sampler_IslandAOTex, foot * _IslandAOParams.x, 0).b;
                }
                half low = 1.0h - saturate((half)v.color.g);
                o.shade = (half)v.color.r * (1.0h - (half)_FoliageParams.y * saturate(cover * 1.5h) * low * low);
                o.fogFactor = ComputeFogFactor(pos.positionCS.z);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv) * _BaseColor;
                half alpha = 1.0h;
                if (_Leaf > 0.5)
                {
                    if (_AlphaToMask > 0.5)
                    {
                        // URP's sharpening for alpha to coverage: a soft edge over a pixel and a half, MSAA smooths it
                        alpha = saturate((tex.a - _Cutoff) / max(fwidth(tex.a), 1e-4h) + 0.5h);
                        clip(alpha - 1e-3h);
                    }
                    else clip(tex.a - _Cutoff);
                }

                half3 n = normalize(i.normalWS);
                half3 t = normalize(i.tangentWS.xyz);
                half3 bt = i.tangentWS.w * cross(n, t);
                half3 nTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, i.uv), _BumpScale);
                n = normalize(TransformTangentToWorld(nTS, half3x3(t, bt, n)));

                InputData d = (InputData)0;
                d.positionWS = i.positionWS;
                d.positionCS = i.positionCS;
                d.normalWS = n;
                d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                d.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                AmbientOcclusionFactor ssao = CreateAmbientOcclusionFactor(d.normalizedScreenSpaceUV, 1.0h);

                half shade = i.shade;
                Light sun = SunLight(d, ssao);
                half cloud = CloudShadow(i.positionWS);
                half3 sunC = sun.color * CloudGapTint(cloud);
                half onSun = min(sun.shadowAttenuation, cloud) * lerp(1.0h, shade, _Leaf > 0.5 ? (half)_FoliageParams.z : (half)_FoliageParams.w);
                tex.rgb *= 0.96h;   // a dielectric's diffuse share, as URP Lit and the impostors
                half3 col = tex.rgb * (sunC * (saturate(dot(n, sun.direction)) * onSun)
                                       + SampleSH(n) * (shade * ssao.indirectAmbientOcclusion));
                // the sun through the leaves: most when looking at the sun through the crown, a little on every leaf
                // turned away from it; the outer leaves (light shade) carry it
                if (_Leaf > 0.5)
                {
                    half toSun = saturate(dot(-d.viewDirectionWS, sun.direction));
                    half through = (half)_FoliageParams.x * (toSun * toSun * toSun * toSun * 0.8h + 0.05h * saturate(-dot(n, sun.direction)));
                    col += tex.rgb * sunC * half3(1.0h, 1.05h, 0.55h) * (through * onSun * (0.3h + 0.7h * shade));
                }
                col = LandFog(LandVapour(col, i.positionWS), d.viewDirectionWS, InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogFactor));   // M19.18
                return half4(col, alpha);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            Cull [_Cull]
            ZWrite On ZTest LEqual ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            float3 _LightDirection;

            struct A { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            V vert(A v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                V o;
                float3 p = TransformObjectToWorld(v.positionOS.xyz);
                float3 nw = TransformObjectToWorldNormal(v.normalOS);
                o.positionCS = TransformWorldToHClip(ApplyShadowBias(p, nw, _LightDirection));
            #if UNITY_REVERSED_Z
                o.positionCS.z = min(o.positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                o.positionCS.z = max(o.positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                o.uv = v.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                return o;
            }
            half4 frag(V i) : SV_Target { LeafClip(i.uv); return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            Cull [_Cull]
            ZWrite On ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            struct A { float4 positionOS : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };
            V vert(A v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                V o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                return o;
            }
            half frag(V i) : SV_Target { LeafClip(i.uv); return i.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            Cull [_Cull]
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            struct A { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half3 normalWS : TEXCOORD1; };
            V vert(A v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                V o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                o.normalWS = (half3)TransformObjectToWorldNormal(v.normalOS);
                return o;
            }
            half4 frag(V i) : SV_Target { LeafClip(i.uv); return half4(normalize(i.normalWS), 0.0h); }
            ENDHLSL
        }
    }
    FallBack Off
}
