// Icebergs (World/IceRenderer, MECHANICS.md M21.6): flat-faced blocks, instanced. No textures: snow on what faces up,
// bluish walls, deeper blue low down, a dark wet band at the sea. They sway a little, here in the vertex shader; the
// small ones ride the waves.
Shader "SailingGame/Iceberg"
{
    Properties
    {
        _Snow ("Snow on top", Color) = (0.90, 0.93, 0.96, 1)
        _Wall ("Walls", Color) = (0.66, 0.80, 0.89, 1)
        _Deep ("Walls low down", Color) = (0.42, 0.66, 0.80, 1)
        _Wet ("The wet band", Color) = (0.25, 0.42, 0.50, 1)
        _WetBand ("How high the sea wets it, m", Float) = 1.3
        _Sway ("Sway, degrees", Range(0, 4)) = 1.2
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
        half4 _Snow, _Wall, _Deep, _Wet;
        float _WetBand, _Sway;
        float4 _LodBand;            // this level of detail fades in from x to y m, out from z to w (World/IceRenderer)
        CBUFFER_END
        #include "../OceanCommon.hlsl"
        #include "../IceRide.hlsl"

        // How much of it is there by that, x — in, y — out; the next level is the rest
        float2 LodKeep(float4x4 m)
        {
            float d = distance(_WorldSpaceCameraPos.xz, float2(m._m03, m._m23));
            return saturate((d - _LodBand.xz) / (_LodBand.yw - _LodBand.xz));
        }

        // only those that change over just now (ICE_FADES): with a clip a card cannot throw out hidden pixels early
        void LodClip(float2 pixel, float2 keep)
        {
        #if defined(ICE_FADES)
            float a = frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
            clip(a < keep.x && a >= keep.y ? 1.0 : -1.0);
        #endif
        }

        // 1 for the giants (their size along the sea, m)
        float Giant(float size) { return smoothstep(54.5, 60.0, size); }

        // Rolls round its centre at the sea and heaves; the bigger, the slower and the less
        void Sway(float4x4 m, inout float3 posWS, inout float3 nWS, out float hash)
        {
            float3 at = float3(m._m03, m._m13, m._m23);
            float size = length(float3(m._m00, m._m10, m._m20));
            hash = frac(size * 7.31 + length(float3(m._m01, m._m11, m._m21)) * 3.77);      // by its sizes: a ship may move it
            float pace = 6.2831853 / (4.0 + 1.1 * sqrt(size) + 2.0 * hash);
            float less = 4.0 / (4.0 + 0.12 * size) * (1.0 - Giant(size));   // the giants stand still
            float rides = 1.0 - smoothstep(24.0, 34.0, size);              // those a ship can push (IceField.LooseBerg)
            float2 a = radians(_Sway) * less * (1.0 - 0.6 * rides) * float2(sin(_Time.y * pace + hash * 40.0), sin(_Time.y * pace * 0.83 + hash * 71.0));
            float3 r = posWS - at;
            r += float3(-a.x * r.y, a.x * r.x - a.y * r.z, a.y * r.y);
            nWS = normalize(nWS + float3(-a.x * nWS.y, a.x * nWS.x - a.y * nWS.z, a.y * nWS.y));
            posWS = at + r + float3(0.0, 0.2 * less * sin(_Time.y * pace * 0.61 + hash * 23.0), 0.0);
            UNITY_BRANCH
            if (rides > 0.0)
            {
                float3 ride = IceRide(at.xz, max(size, 3.0)) * rides;
                r = posWS - at;
                IceTip(ride.yz, r, nWS);
                posWS = at + r + float3(0.0, 0.8 * ride.x, 0.0);
            }
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fragment _ ICE_FADES
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../WeatherFog.hlsl"
            #include "../IslandPBR.hlsl"

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS    : TEXCOORD1;
                half fogFactor    : TEXCOORD2;
                nointerpolation half hash : TEXCOORD3;
                float up          : TEXCOORD4;   // m above its own waterline
                nointerpolation float3 lodGiant : TEXCOORD5;   // xy: LodKeep; z: 1 — a giant
                float3 ice        : TEXCOORD6;   // the place in it, m (it does not sway)
            };

            Varyings vert(Attributes v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Varyings o = (Varyings)0;
                float3 p = TransformObjectToWorld(v.positionOS.xyz), n = TransformObjectToWorldNormal(v.normalOS);
                float4x4 m = UNITY_MATRIX_M;
                o.up = p.y - m._m13;
                o.lodGiant = float3(LodKeep(m), Giant(length(float3(m._m00, m._m10, m._m20))));
                // its own axes, not the world's: the pattern goes with it
                float3 q = p - float3(m._m03, m._m13, m._m23), ax = normalize(float3(m._m00, m._m10, m._m20)), ay = normalize(float3(m._m01, m._m11, m._m21)), az = normalize(float3(m._m02, m._m12, m._m22));
                o.ice = float3(dot(q, ax), dot(q, ay), dot(q, az));
                float hash;
                Sway(m, p, n, hash);
                o.hash = hash;
                o.ice += float3(hash * 937.0, 0.0, hash * 613.0);
                o.positionWS = p;
                o.normalWS = n;
                o.positionCS = TransformWorldToHClip(p);
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            float Hash3(float3 p)
            {
                p = frac(p * 0.1031);
                p += dot(p, p.zyx + 31.32);
                return frac((p.x + p.y) * p.z);
            }

            // Smooth noise: x — 0 … 1, yzw — its slope
            float4 Noise3(float3 p)
            {
                float3 c = floor(p), f = frac(p);
                float3 u = f * f * (3.0 - 2.0 * f), du = 6.0 * f * (1.0 - f);
                float4 a = float4(Hash3(c), Hash3(c + float3(1, 0, 0)), Hash3(c + float3(0, 1, 0)), Hash3(c + float3(1, 1, 0)));
                float4 b = float4(Hash3(c + float3(0, 0, 1)), Hash3(c + float3(1, 0, 1)), Hash3(c + float3(0, 1, 1)), Hash3(c + float3(1, 1, 1)));
                float4 z = lerp(a, b, u.z), dz = b - a;
                float2 y = lerp(z.xy, z.zw, u.y), dy = z.zw - z.xy, dzy = lerp(dz.xy, dz.zw, u.y);
                return float4(lerp(y.x, y.y, u.x), float3(y.y - y.x, lerp(dy.x, dy.y, u.x), lerp(dzy.x, dzy.y, u.x)) * du);
            }

            // The edge of the wet, m up or down (±0.6): long waves along the wall, each way its own and bent by the others, so it never repeats
            float WetLine(float2 p, float hash)
            {
                float a = sin(dot(p, float2(0.117, 0.083)) + hash * 47.0);
                float b = sin(dot(p, float2(-0.139, 0.211)) + hash * 91.0 + 1.3 * a);
                float c = sin(dot(p, float2(0.397, 0.289)) + hash * 23.0 + 1.1 * b);
                float d = sin(dot(p, float2(0.523, -0.761)) + hash * 67.0 + 0.9 * c + 0.7 * a);
                return 0.22 * a + 0.18 * b + 0.12 * c + 0.08 * d;
            }

            half4 frag(Varyings i) : SV_Target
            {
                LodClip(i.positionCS.xy, i.lodGiant.xy);
                half3 n = normalize(i.normalWS);
                half rough = 0.5h, top = smoothstep(0.35h, 0.75h, n.y);
                float seen = 1.0 - smoothstep(500.0, 900.0, distance(_WorldSpaceCameraPos, i.positionWS));
                UNITY_BRANCH
                if (seen > 0.0)
                {
                    // the faces are metres wide, a giant's tens of metres: flutes down the walls, humps
                    float finer = i.lodGiant.z > 0.5 ? 1.0 : 2.5;
                    float3 along = float3(0.11, 0.022, 0.11) * finer;
                    float4 flutes = Noise3(i.ice * along), lumps = Noise3(i.ice * 0.31 * finer + 7.0);
                    float3 slope = flutes.yzw * along * (lerp(3.0, 1.0, top) / finer) + lumps.yzw * (0.31 * lerp(0.9, 0.6, top));
                    n = normalize(n - (slope - n * dot(slope, n)) * seen);
                    rough = (half)lerp(0.5, 0.6 * flutes.x + 0.4 * lumps.x, seen);
                }
                half3 wall = lerp(_Deep.rgb, _Wall.rgb, smoothstep(0.0, 9.0 + 16.0 * i.lodGiant.z, i.up));
                wall *= 1.0h + (rough - 0.5h) * 0.45h;
                wall = lerp(wall, _Snow.rgb, 0.25h * i.hash);
                // under the sea (the keel, BergForge.Keel, 2026-12-12) no snow on the faces turned up, and the wet band ends
                // ~2 m down: below it the deep blue of the walls
                top *= (half)smoothstep(-1.5, -0.3, i.up);
                half3 albedo = lerp(wall, _Snow.rgb, top);
                half wet = (1.0h - smoothstep(_WetBand * 0.55, _WetBand, i.up + WetLine(i.ice.xz, i.hash)))
                         * (half)smoothstep(-2.5, -1.2, i.up);
                albedo = lerp(albedo, _Wet.rgb, wet * 0.8h);

                SurfaceData sd = (SurfaceData)0;
                sd.albedo = albedo;
                sd.smoothness = lerp(lerp(0.45h, 0.15h, top), 0.8h, wet);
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

        // upside down, for the sea's mirror (World/IceRenderer.Flip); not drawn by URP
        Pass
        {
            Name "Flipped"
            Tags { "LightMode" = "IceFlipped" }
            Cull Front
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertFlipped
            #pragma fragment fragFlipped
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "../WeatherFog.hlsl"
            #include "../IceMirror.hlsl"

            half4 _IceSkyUp, _IceSkySide;       // the sky's light: a mesh drawn by hand is given no probe

            struct A { float4 positionOS : POSITION; float3 normalOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V
            {
                float4 positionCS : SV_POSITION;
                float3 at         : TEXCOORD0;   // upright
                half3 normalWS    : TEXCOORD1;
                float2 up         : TEXCOORD2;   // m above its own waterline; the fog
            };

            V vertFlipped(A v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                V o;
                float3 p = TransformObjectToWorld(v.positionOS.xyz), n = TransformObjectToWorldNormal(v.normalOS);
                o.up.x = p.y - UNITY_MATRIX_M._m13;
                float hash;
                Sway(UNITY_MATRIX_M, p, n, hash);
                o.at = p;
                o.normalWS = (half3)n;
                p.y = 2.0 * _IceFlipInfo.z - p.y;
                o.positionCS = TransformWorldToHClip(p);
                o.up.y = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 fragFlipped(V i, out float way : SV_Target1) : SV_Target0
            {
                clip(i.at.y - _IceFlipInfo.z + 1.0);        // the keel would stand over the sea
                float3 down = float3(i.at.x, 2.0 * _IceFlipInfo.z - i.at.y, i.at.z);
                way = distance(down, _WorldSpaceCameraPos);
                // the same place upright in the frame, with all its detail, unless something hides it there (as FarIsland.shader)
                half known = 0.0h;
                half3 seen = 0.0h;
                float4 cs = TransformWorldToHClip(i.at);
                float2 uv = ComputeScreenPos(cs).xy / max(cs.w, 1e-3);
                [branch] if (cs.w > 0.0 && all(uv > 0.0) && all(uv < 1.0))
                {
                    float eye = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
                    float2 toEdge = saturate(min(uv, 1.0 - uv) / 0.06);
                    known = (half)(saturate(1.5 - abs(eye - cs.w) / (3.0 + 0.02 * cs.w)) * toEdge.x * toEdge.y);
                    [branch] if (known > 0.0h) seen = SampleSceneColor(uv);
                }
                half3 n = normalize(i.normalWS);
                half3 wall = lerp(_Deep.rgb, _Wall.rgb, (half)smoothstep(0.0, 12.0, i.up.x));
                half3 albedo = lerp(wall, _Snow.rgb, smoothstep(0.35h, 0.75h, n.y) * (half)smoothstep(-1.5, -0.3, i.up.x));
                albedo = lerp(albedo, _Wet.rgb, 0.8h * (1.0h - (half)smoothstep(_WetBand * 0.55, _WetBand, i.up.x)));
                Light sun = GetMainLight();
                half3 c = albedo * (lerp(_IceSkySide.rgb, _IceSkyUp.rgb, saturate(n.y)) + sun.color * (saturate(dot(n, sun.direction)) * CloudShadow(i.at)));
                c = LandFog(c, normalize(_WorldSpaceCameraPos - down), InitializeInputDataFog(float4(i.at, 1.0), i.up.y));
                return half4(lerp(c, seen, known), 1.0h);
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

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertShadow
            #pragma fragment fragNothing
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct A { float4 positionOS : POSITION; float3 normalOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };

            float4 vertShadow(A v) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(v);
                float3 p = TransformObjectToWorld(v.positionOS.xyz), n = TransformObjectToWorldNormal(v.normalOS);
                float hash;
                Sway(UNITY_MATRIX_M, p, n, hash);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 light = normalize(_LightPosition - p);
            #else
                float3 light = _LightDirection;
            #endif
                return ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(p, n, light)));
            }

            half4 fragNothing() : SV_Target { return 0; }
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
            #pragma multi_compile_fragment _ ICE_FADES
            #pragma multi_compile_instancing

            struct A { float4 positionOS : POSITION; float3 normalOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct DVaryings { float4 positionCS : SV_POSITION; nointerpolation float2 keep : TEXCOORD0; };

            DVaryings vertDepth(A v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                DVaryings o;
                o.keep = LodKeep(UNITY_MATRIX_M);
                float3 p = TransformObjectToWorld(v.positionOS.xyz), n = v.normalOS;
                float hash;
                Sway(UNITY_MATRIX_M, p, n, hash);
                o.positionCS = TransformWorldToHClip(p);
                return o;
            }
            half fragDepth(DVaryings i) : SV_Target
            {
                LodClip(i.positionCS.xy, i.keep);
                return i.positionCS.z;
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
            #pragma multi_compile_fragment _ ICE_FADES
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            struct A { float4 positionOS : POSITION; float3 normalOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct DNVaryings { float4 positionCS : SV_POSITION; half3 normalWS : TEXCOORD0; nointerpolation float2 keep : TEXCOORD1; };

            DNVaryings vertDN(A v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                float3 p = TransformObjectToWorld(v.positionOS.xyz), n = TransformObjectToWorldNormal(v.normalOS);
                float hash;
                Sway(UNITY_MATRIX_M, p, n, hash);
                DNVaryings o;
                o.positionCS = TransformWorldToHClip(p);
                o.normalWS = n;
                o.keep = LodKeep(UNITY_MATRIX_M);
                return o;
            }

            void fragDN(DNVaryings i, out half4 outNormalWS : SV_Target0
            #ifdef _WRITE_RENDERING_LAYERS
                , out uint outRenderingLayers : SV_Target1
            #endif
            )
            {
                LodClip(i.positionCS.xy, i.keep);
                outNormalWS = half4(NormalizeNormalPerPixel(i.normalWS), 0.0);
            #ifdef _WRITE_RENDERING_LAYERS
                outRenderingLayers = EncodeMeshRenderingLayer();
            #endif
            }
            ENDHLSL
        }
    }
    FallBack Off
}
