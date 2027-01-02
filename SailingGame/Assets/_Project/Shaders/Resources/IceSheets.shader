// The large floes (World/IceSheets, MECHANICS.md M21.8): solid, still, every one its own outline. Snow on top, a white rim,
// and a turquoise foot that runs out under the sea, which shows it by its own transparency.
Shader "SailingGame/IceSheets"
{
    Properties
    {
        _Snow ("Snow", Color) = (0.86, 0.89, 0.93, 1)
        _Blown ("Snow blown thin", Color) = (0.64, 0.75, 0.84, 1)
        _Side ("Its side", Color) = (0.55, 0.80, 0.87, 1)
        _Shelf ("Its foot under the sea", Color) = (0.42, 0.84, 0.88, 1)
        _Deep ("The foot's end", Color) = (0.08, 0.34, 0.46, 1)
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
        half4 _Snow, _Blown, _Side, _Shelf, _Deep;
        float _IceSea;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../WeatherFog.hlsl"
            #include "../IslandPBR.hlsl"

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; half4 color : COLOR; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS    : TEXCOORD1;
                half4 kind        : TEXCOORD2;   // x: 1 at the rim; y: 1 on the side and below; z: its own shade; w: 1 — a field, 0.5 — a crack in it
                half fogFactor    : TEXCOORD3;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.normalWS = (half3)v.normalOS;
                o.kind = v.color;
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            float Hash2(float2 p)
            {
                float3 q = frac(p.xyx * 0.1031);
                q += dot(q, q.yzx + 33.33);
                return frac((q.x + q.y) * q.z);
            }

            // Smooth noise: x — 0 … 1, yz — its slope
            float3 Noise2(float2 p)
            {
                float2 c = floor(p), f = frac(p), u = f * f * (3.0 - 2.0 * f), du = 6.0 * f * (1.0 - f);
                float a = Hash2(c), b = Hash2(c + float2(1, 0)), d = Hash2(c + float2(0, 1)), e = Hash2(c + float2(1, 1));
                return float3(lerp(lerp(a, b, u.x), lerp(d, e, u.x), u.y),
                              lerp(b - a, e - d, u.y) * du.x, (lerp(d, e, u.x) - lerp(a, b, u.x)) * du.y);
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 n = normalize(i.normalWS);
                float2 xz = i.positionWS.xz;
                float up = i.positionWS.y - _IceSea, dist = distance(_WorldSpaceCameraPos, i.positionWS);
                half top = saturate(1.0h - i.kind.y * 2.0h);

                // wide patches blown thin, drifts across the wind
                float broad = Noise2(mul(float2x2(0.8, 0.6, -0.6, 0.8), xz) / 47.0).x * 0.65 + Noise2(xz / 17.0 + 31.0).x * 0.35;
                half blown = (half)smoothstep(0.5, 0.78, broad + 0.16 * (i.kind.z - 0.5));
                // each pattern goes as its waves come down to the pixel's size on the ice, not at a distance: no edge to see
                float2 px = ddx(xz), py = ddy(xz);
                float pixel = sqrt(max(length(px) * length(py), 1e-6));
                float seen = 1.0 - smoothstep(0.35, 1.3, pixel);
                // wide swells of snow, seen from afar
                float3 swell = Noise2(mul(float2x2(0.94, 0.34, -0.34, 0.94), xz) * float2(0.022, 0.06) + 11.0);
                float swells = 1.0 - smoothstep(3.0, 11.0, pixel);
                blown = saturate(blown + (half)((0.5 - swell.x) * 0.45 * swells));
                float2 lean = float2(swell.y * 0.022 * 0.94 - swell.z * 0.06 * 0.34, swell.y * 0.022 * 0.34 + swell.z * 0.06 * 0.94) * 1.6 * swells;
                n = normalize(n - half3(lean.x, 0.0, lean.y) * top);
                UNITY_BRANCH
                if (seen > 0.0 && top > 0.0h)
                {
                    float2 along = mul(float2x2(0.94, 0.34, -0.34, 0.94), xz) * float2(0.09, 0.42);
                    float3 drift = Noise2(along), fine = Noise2(xz * 1.3 + 5.0);
                    float2 slope = float2(drift.y * 0.09 * 0.94 - drift.z * 0.42 * 0.34, drift.y * 0.09 * 0.34 + drift.z * 0.42 * 0.94) * 0.55
                                 + fine.yz * 1.3 * 0.05 * (1.0 - smoothstep(0.1, 0.4, pixel));
                    n = normalize(n - half3(slope.x, 0.0, slope.y) * (half)(seen * 0.5) * top);
                    blown = saturate(blown + (half)((0.5 - drift.x) * 0.35 * seen));
                }
                half3 snow = lerp(_Snow.rgb, _Blown.rgb, blown * 0.8h) * (0.95h + 0.05h * i.kind.z);
                snow = lerp(snow, half3(0.96, 0.98, 0.99), smoothstep(0.35h, 0.95h, i.kind.x) * top);   // the rim: packed white
                half3 side = lerp(_Side.rgb, snow, (half)smoothstep(0.15, 1.0, up) * 0.6h);
                side = lerp(side, _Shelf.rgb, (half)smoothstep(0.3, -0.5, up));
                side = lerp(side, _Deep.rgb, (half)smoothstep(-1.6, -4.5, up));
                half3 albedo = lerp(side, snow, top);
                half crack = saturate(1.0h - abs(i.kind.w - 0.5h) * 8.0h) * top * (half)(1.0 - smoothstep(900.0, 2200.0, dist));
                albedo = lerp(albedo, half3(0.018, 0.05, 0.095), crack);      // linear: dark water deep in it

                SurfaceData sd = (SurfaceData)0;
                sd.albedo = albedo;
                sd.smoothness = lerp(0.4h, 0.14h, top);
                sd.occlusion = 1.0h;
                sd.alpha = 1.0h;

                InputData d = (InputData)0;
                d.positionWS = i.positionWS;
                d.positionCS = i.positionCS;
                d.normalWS = n;
                d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                d.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                d.fogCoord = InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogFactor);
                d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                d.bakedGI = SampleSH(n);
                d.shadowMask = half4(1, 1, 1, 1);

                half4 color = TerrainFragmentPBR(d, sd);
                return half4(LandFog(color.rgb, d.viewDirectionWS, d.fogCoord), 1.0);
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
            float4 vertDepth(float4 positionOS : POSITION) : SV_POSITION { return TransformWorldToHClip(TransformObjectToWorld(positionOS.xyz)); }
            half fragDepth(float4 positionCS : SV_POSITION) : SV_Target { return positionCS.z; }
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
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            struct DNVaryings { float4 positionCS : SV_POSITION; half3 normalWS : TEXCOORD0; };

            DNVaryings vertDN(float4 positionOS : POSITION, float3 normalOS : NORMAL)
            {
                DNVaryings o;
                o.positionCS = TransformWorldToHClip(TransformObjectToWorld(positionOS.xyz));
                o.normalWS = (half3)normalOS;
                return o;
            }

            void fragDN(DNVaryings i, out half4 outNormalWS : SV_Target0
            #ifdef _WRITE_RENDERING_LAYERS
                , out uint outRenderingLayers : SV_Target1
            #endif
            )
            {
                outNormalWS = half4(normalize(i.normalWS), 0.0);
            #ifdef _WRITE_RENDERING_LAYERS
                outRenderingLayers = EncodeMeshRenderingLayer();
            #endif
            }
            ENDHLSL
        }
    }
    FallBack Off
}
