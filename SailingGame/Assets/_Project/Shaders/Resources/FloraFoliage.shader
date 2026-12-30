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
        [HideInInspector] _WindFlex ("Wind flexibility", Float) = 0
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "FloraWind.hlsl"
    TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
    TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
    CBUFFER_START(UnityPerMaterial)
    float4 _BaseMap_ST;
    half4 _BaseColor;
    half _BumpScale, _Cutoff, _Leaf, _Cull, _AlphaToMask;
    float _WindFlex;
    CBUFFER_END
    float3 BendFloraMesh(float3 positionWS, out float2 slope)
    {
        slope = 0.0;
        [branch] if (_FloraWindState.y > 0.0)
        {
            float height = positionWS.y - UNITY_MATRIX_M._m13;
            float2 lean = FloraWindLean(float2(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m23), _WindFlex);
            float bend = FloraWindBend(max(0.0, height));
            positionWS.xz += lean * (max(0.0, height) * bend);
            slope = lean * (bend + (height < 10.0 ? height * 0.065 : 0.0)) * step(0.0, height);
        }
        return positionWS;
    }

    float3 FloraBentNormal(float3 normalWS, float2 slope)
    {
        normalWS.y -= dot(normalWS.xz, slope);
        return normalWS;
    }
    float4 _FoliageParams;
    // #333 (the user: "the shadow gone — the crown darker, in one action"): one share by distance (IslandFlora.PushTone:
    // x from, y 1 / width, z how much of the sun a crown loses instead, w the ground under it) — the plants' shadows dissolve
    // out of the shadow map by it, and the crowns, and the ground (IslandTerrain.shader), darken by the same
    float4 _FloraShade;
    half FloraShadowGone(float3 at) { return (half)smoothstep(0.0, 1.0, saturate((distance(at, _WorldSpaceCameraPos) - _FloraShade.x) * _FloraShade.y)); }
    float _CrownDepth;   // #333: the inside and the bottom of a crown darker still: its own shade to this power more
    half FloraDepth(half shade) { return pow(max(shade, 0.05h), (half)_CrownDepth); }
    // #333 (the user: "a middle shade: the lower leaves darker, the tops lit"): by the height in the plant, 0 foot … 1 top;
    // x the low leaves darker, y the tops lighter; half of it where the trees' real shadows still do the work
    float4 _FloraTops;
    half FloraTops(half h, half gone)
    {
        half k = lerp(0.5h, 1.0h, gone);
        return lerp(1.0h - (half)_FloraTops.x * k, 1.0h + (half)_FloraTops.y * k, smoothstep(0.3h, 1.0h, h));
    }
    half FloraSunLeft(float3 at) { return 1.0h - (half)_FloraShade.z * FloraShadowGone(at); }
    // #333: the leaves by photographs of real islands: x toward grey, yzw × red, green, blue (IslandFlora.PushTone)
    float4 _FloraTone;
    float _LeafSky;   // the sky's light on the plants × (IslandFlora.LeafSky)
    half3 FloraTone(half3 c)
    {
        c = lerp(c, dot(c, half3(0.2126h, 0.7152h, 0.0722h)).xxx, (half)_FloraTone.x);
        return c * (half3)_FloraTone.yzw;
    }
    // #333 (the user: "the change between the zones must not be sharp"): two levels of a plant dissolve into one another by
    // the distance of its foot — x, 1/width comes in, z, 1/width goes out (IslandFlora); all 0: no fade
    float4 _FloraFade;
    float3 _FloraReach;   // #351 (IslandFlora.Reach): how many times farther a big plant changes at most, x to the lighter mesh, y to the picture; z m between the two
    float3 _FloraEye;   // the camera, no farther from where the list of plants was gathered than that list is good for (IslandFlora, #382)
    half2 FloraFade(float3 foot, float size)
    {
        float2 d = distance(foot, _FloraEye) / clamp(size, 1.0, lerp(_FloraReach.yy, _FloraReach.xx, step(_FloraFade.xz, _FloraReach.zz)));   // a bigger tree changes further off (IslandFlora.Gather: the same)
        // every plant changes at its own distance within the band and quickly: the pixel pattern shows on a few at a time,
        // not on the whole wood. A smooth hash: the mesh's and the impostor's foot differ by a rounding
        float h = frac(dot(foot.xz, float2(0.1370, 0.0713)) + _SeaFrom.z) * (1.0 - 0.15);
        float2 t = saturate((saturate((d - _FloraFade.xz) * _FloraFade.yw) - h) / 0.15);
        return half2(_FloraFade.y > 0.0 ? t.x : 1.0, _FloraFade.w > 0.0 ? t.y : 0.0);
    }
    #include "../FloraDissolve.hlsl"
    // the shadows' own: by the pixels of their map
    void FloraDither(half2 fade, float2 px)
    {
        float n = frac(52.9829189 * frac(dot(floor(px), float2(0.06711056, 0.00583715))));
        // comes in where n < x, goes out where n < y: the two levels' pixels never overlap and leave no hole
        clip(((fade.x >= 1.0 || n < fade.x) && (fade.y <= 0.0 || n >= fade.y)) ? 1.0 : -1.0);
    }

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
            // no _SCREEN_SPACE_OCCLUSION: it is for the ships (#351, Core/LandDepth)
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../WeatherFog.hlsl"
            #include "../SunShadow.hlsl"

            TEXTURE2D(_IslandAOTex); SAMPLER(sampler_IslandAOTex);
            float _WoodsThin;   // IslandGround.hlsl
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
                half wood         : TEXCOORD8;   // the wood's one shade on its low parts (IslandTerrain: gSunShade)
                half shade        : TEXCOORD4;   // the crown's own shade × the forest's
                half fogFactor    : TEXCOORD5;
                nointerpolation half2 fade : TEXCOORD6;
                nointerpolation float3 tufts : TEXCOORD12;
                half height       : TEXCOORD7;   // in the plant, 0 foot … 1 top
            };

            Varyings vert(Attributes v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Varyings o = (Varyings)0;
                float2 slope;
                o.positionWS = BendFloraMesh(TransformObjectToWorld(v.positionOS.xyz), slope);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                VertexNormalInputs nrm = GetVertexNormalInputs(v.normalOS, v.tangentOS);
                o.normalWS = (half3)FloraBentNormal(nrm.normalWS, slope);
                nrm.tangentWS.xz += slope * nrm.tangentWS.y;
                o.tangentWS = half4((half3)nrm.tangentWS, (half)(v.tangentOS.w * GetOddNegativeScale()));
                o.uv = v.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                // the forest round the plant: the terrain's crown cover at its foot (one read a vertex)
                half cover = 0.0h;
                if (_IslandAOParams.x > 0.0)
                {
                    float2 foot = float2(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m23) - _IslandMapOrigin.xz;
                    cover = SAMPLE_TEXTURE2D_LOD(_IslandAOTex, sampler_IslandAOTex, foot * _IslandAOParams.x, 0).b * (1.0h - (half)_WoodsThin);
                }
                half low = 1.0h - saturate((half)v.color.g);
                o.shade = (half)v.color.r * (1.0h - (half)_FoliageParams.y * saturate(cover * 1.5h) * low * low);
                o.height = (half)v.color.g;
                o.wood = 1.0h - smoothstep(0.1h, 0.75h, cover) * (half)_FloraShade.w * saturate(1.3h - 2.0h * (half)v.color.g);
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                o.fade = FloraFade(float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23), length(UNITY_MATRIX_M._m01_m11_m21));
                o.tufts = FloraTufts(float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23), length(UNITY_MATRIX_M._m01_m11_m21));
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                FloraDissolve(i.fade, i.positionCS.xy, i.tufts);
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

                // #333: with MSAA a value at a triangle's edge is taken past its corners: the normals of a tuft turned
                // against each other pass through zero there, the shade leaves 0..1
                half3 n = SafeNormalize(i.normalWS);
                // the leaves' relief fades from 60 to 100 m, where a leaf is under a pixel; past it nothing is read
                half bump = (half)saturate((100.0 - distance(i.positionWS, _WorldSpaceCameraPos)) / 40.0);
                float2 bx = ddx(i.uv), by = ddy(i.uv);
                [branch] if (bump > 0.0h)
                {
                    half3 t = SafeNormalize(i.tangentWS.xyz);
                    half3 bt = i.tangentWS.w * cross(n, t);
                    half3 nTS = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_BumpMap, sampler_BumpMap, i.uv, bx, by), _BumpScale * bump);
                    n = SafeNormalize(TransformTangentToWorld(nTS, half3x3(t, bt, n)));
                }

                InputData d = (InputData)0;
                d.positionWS = i.positionWS;
                d.positionCS = i.positionCS;
                d.normalWS = n;
                d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                d.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                AmbientOcclusionFactor ssao = CreateAmbientOcclusionFactor(d.normalizedScreenSpaceUV, 1.0h);

                half shade = saturate(i.shade);
                Light sun = SunLightLeaves(d, ssao);
                half cloud = CloudShadow(i.positionWS);
                half3 sunC = sun.color * CloudGapTint(cloud);
                half onSun = i.wood * FloraSunLeft(i.positionWS) * min(sun.shadowAttenuation, cloud) * lerp(1.0h, shade, _Leaf > 0.5 ? (half)_FoliageParams.z : (half)_FoliageParams.w);
                if (_Leaf > 0.5) tex.rgb = FloraTone(tex.rgb);
                if (_Leaf > 0.5) tex.rgb *= FloraDepth(shade) * FloraTops(saturate(i.height), FloraShadowGone(i.positionWS));
                tex.rgb *= 0.96h;   // a dielectric's diffuse share, as URP Lit and the impostors
                half3 col = tex.rgb * (sunC * (saturate(dot(n, sun.direction)) * onSun)
                                       + SampleSH(n) * ((half)_LeafSky * shade * ssao.indirectAmbientOcclusion));
                // the sun through the leaves: most when looking at the sun through the crown, a little on every leaf
                // turned away from it; the outer leaves (light shade) carry it
                if (_Leaf > 0.5)
                {
                    half toSun = saturate(dot(-d.viewDirectionWS, sun.direction));
                    half through = (half)_FoliageParams.x * (toSun * toSun * toSun * toSun * 0.8h + 0.05h * saturate(-dot(n, sun.direction)));
                    col += tex.rgb * sunC * half3(1.0h, 1.05h, 0.55h) * (through * onSun * (0.3h + 0.7h * shade));
                }
                col = LandFog(LandVapour(col, i.positionWS), d.viewDirectionWS, InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogFactor));   // M19.18
                // never a NaN or a blinding value into the MSAA resolve and the bloom (as SailCanvas, Splinter)
                col = any(isnan(col)) || any(isinf(col)) ? half3(0, 0, 0) : clamp(col, 0.0h, 16.0h);
                return half4(col, alpha);
            }
            ENDHLSL
        }

        // #333: the near plants' depth first (Core/TerrainPrepass), as the impostors': the lit pass then shades the leaf seen,
        // not every one behind it. Only the pixels the leaf covers whole — on its soft edge the samples it leaves free
        // must stay open to what lies behind
        Pass
        {
            Name "TerrainPrepass"
            Tags { "LightMode" = "TerrainPrepass" }
            Cull [_Cull]
            ZWrite On ZTest LEqual ColorMask 0
            Offset 1, 1

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            struct A { float4 positionOS : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; nointerpolation half2 fade : TEXCOORD2; nointerpolation float3 tufts : TEXCOORD3; };
            V vert(A v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                V o;
                float2 slope;
                o.positionCS = TransformWorldToHClip(BendFloraMesh(TransformObjectToWorld(v.positionOS.xyz), slope));
                o.fade = FloraFade(float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23), length(UNITY_MATRIX_M._m01_m11_m21));
                o.tufts = FloraTufts(float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23), length(UNITY_MATRIX_M._m01_m11_m21));
                o.uv = v.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                return o;
            }
            half4 frag(V i) : SV_Target
            {
                FloraDissolve(i.fade, i.positionCS.xy, i.tufts);
                if (_Leaf > 0.5)
                {
                    half a = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a * _BaseColor.a;
                    clip(a - _Cutoff - (_AlphaToMask > 0.5 ? 0.5h * max(fwidth(a), 1e-4h) : 0.0h));
                }
                return 0;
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
            struct V { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; nointerpolation half gone : TEXCOORD2; };

            V vert(A v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                V o;
                o.gone = FloraShadowGone(float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23));
                float2 slope;
                float3 p = BendFloraMesh(TransformObjectToWorld(v.positionOS.xyz), slope);
                float3 nw = normalize(FloraBentNormal(TransformObjectToWorldNormal(v.normalOS, false), slope));
                o.positionCS = TransformWorldToHClip(ApplyShadowBias(p, nw, _LightDirection));
            #if UNITY_REVERSED_Z
                o.positionCS.z = min(o.positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                o.positionCS.z = max(o.positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                o.uv = v.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                return o;
            }
            half4 frag(V i) : SV_Target { if (i.gone > 0.0h) FloraDither(half2(1.0h, i.gone), i.positionCS.xy); LeafClip(i.uv); return 0; }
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
            struct V { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; nointerpolation half2 fade : TEXCOORD2; nointerpolation float3 tufts : TEXCOORD3; };
            V vert(A v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                V o;
                float2 slope;
                o.positionCS = TransformWorldToHClip(BendFloraMesh(TransformObjectToWorld(v.positionOS.xyz), slope));
                o.fade = FloraFade(float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23), length(UNITY_MATRIX_M._m01_m11_m21));
                o.tufts = FloraTufts(float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23), length(UNITY_MATRIX_M._m01_m11_m21));
                o.uv = v.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                return o;
            }
            half frag(V i) : SV_Target { FloraDissolve(i.fade, i.positionCS.xy, i.tufts); LeafClip(i.uv); return i.positionCS.z; }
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
            struct V { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half3 normalWS : TEXCOORD1; nointerpolation half2 fade : TEXCOORD2; nointerpolation float3 tufts : TEXCOORD3; };
            V vert(A v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                V o;
                float2 slope;
                o.positionCS = TransformWorldToHClip(BendFloraMesh(TransformObjectToWorld(v.positionOS.xyz), slope));
                o.fade = FloraFade(float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23), length(UNITY_MATRIX_M._m01_m11_m21));
                o.tufts = FloraTufts(float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23), length(UNITY_MATRIX_M._m01_m11_m21));
                o.uv = v.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                o.normalWS = (half3)FloraBentNormal(TransformObjectToWorldNormal(v.normalOS), slope);
                return o;
            }
            half4 frag(V i) : SV_Target { FloraDissolve(i.fade, i.positionCS.xy, i.tufts); LeafClip(i.uv); return half4(normalize(i.normalWS), 0.0h); }
            ENDHLSL
        }
    }
    FallBack Off
}
