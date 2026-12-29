// #371 (World/RockSkin.cs): rock in big flat faces, coloured by scanned cliffs (Poly Haven, CC0). The scans lie
// in overlapping patches, each its own piece, turned and scaled by itself, so nothing repeats; at most two of them are read
// for a face, at the places where RockSkin.Scan took the relief: change both together. A small grain for the near view.
Shader "SailingGame/RockSkin"
{
    Properties
    {
        [NoScaleOffset] _Scan ("Scans: colour, relief in A", 2D) = "grey" {}
        [HideInInspector] _RockLook ("Hollows, contrast, light", Vector) = (0.7, 1, 0.75, 0)
        [HideInInspector] _RockMorph ("Sliding onto the coarser skin", Vector) = (0, 0, 0, 0)
        [NoScaleOffset] _Grain ("Grain: normal xy, light in B", 2D) = "bump" {}
        _RockTint ("Colour (linear)", Vector) = (0.2, 0.2, 0.2, 1)
        _Roll ("How the scans' beds lie, degrees", Float) = 11
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        TEXTURE2D(_Scan); SAMPLER(sampler_Scan);
        TEXTURE2D(_Grain); SAMPLER(sampler_Grain);
        float4 _IslandMapOrigin;        // xyz: the terrain's world position (its object-space origin)
        float4 _LandWorld, _SceneWorld; // #354: the map's corner and the scene's zero in the career world, for the patterns
        float4 _IslandMacroVar;         // as the terrain's _MacroVar
        TEXTURE2D(_IslandAOTex); SAMPLER(sampler_IslandAOTex);   // the terrain's baked AO (IslandMap.AmbientOcclusion)
        float4 _IslandAOParams;         // x: 1 / terrain size, y: AO on the light, z: AO on the colour (as the terrain's _AOStrength)
        CBUFFER_START(UnityPerMaterial)
        float4 _RockTint;
        float _Roll;
        float4 _RockMorph;   // from how far the corners slide onto the coarser level's skin, m; 1 / over how many m; the least share
        float4 _RockLook;    // x: how dark the hollows are, y: the colour's contrast, z: all its light
        CBUFFER_END
        float4 _RockZero;    // the map's zero in the scene
        float4 _RockSides[4];   // where the scans' patches lie in the career's world: RockSkin.Shown.Wear
        float4 _RockEye;     // xyz: the camera the levels are chosen by, w: its zoom

        // RockSkin.Onto: the finer skin becomes the coarser one with the distance, and that one takes its place unseen
        float3 Place(float3 onMap, float4 way)
        {
            float far = distance(TransformObjectToWorld(onMap), _RockEye.xyz) * _RockEye.w;
            return onMap + way.xyz * (32.0 * max(_RockMorph.z, smoothstep(0.0, 1.0, (far - _RockMorph.x) * _RockMorph.y)));
        }

        // the face's own direction: it turns as its corners slide. By the way from the camera: small numbers, no trembling
        float3 FaceNormal(float3 fromEye)
        {
            float3 n = normalize(cross(ddy(fromEye), ddx(fromEye)));
            return dot(n, fromEye) > 0.0 ? -n : n;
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

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            // no _SCREEN_SPACE_OCCLUSION: it is for the ships (#351, Core/LandDepth)
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../WeatherFog.hlsl"
            #include "../IslandPBR.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 way        : TEXCOORD0;   // xyz: to the coarser skin, w: how open the place is
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 fromEye    : TEXCOORD1;
                half open         : TEXCOORD4;
                half fogFactor    : TEXCOORD2;
                float3 onMap      : TEXCOORD3;   // the mesh's own coordinates: the map's
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                float3 at = Place(v.positionOS.xyz, v.way);
                VertexPositionInputs pos = GetVertexPositionInputs(at);
                o.positionCS = pos.positionCS;
                o.positionWS = pos.positionWS;
                o.fromEye = pos.positionWS - _WorldSpaceCameraPos;
                o.open = v.way.w;
                o.fogFactor = ComputeFogFactor(pos.positionCS.z);
                o.onMap = pos.positionWS - _RockZero.xyz;
                return o;
            }

            float Hash21(float2 p) { p = frac(p * float2(0.1031, 0.1030)); p += dot(p, p.yx + 33.33); return frac((p.x + p.y) * p.x) * 2.0 - 1.0; }
            float ValueNoise(float2 p)
            {
                float2 c = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash21(c), Hash21(c + float2(1, 0)), f.x), lerp(Hash21(c + float2(0, 1)), Hash21(c + float2(1, 1)), f.x), f.y);
            }

            uint Mix(uint h) { h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; return h ^ (h >> 15); }

            // the place in the scan and how it changes over the screen
            half4 ReadScan(float2 p, float2 dx, float2 dy, uint h)
            {
                float size = 0.75 + 0.55 * (h >> 24) / 255.0;
                h = Mix(h + 0x9E3779B9u);
                bool other = (h & 255u) > 158u;
                float side = ((h >> 8) & 1u) != 0u ? -1.0 : 1.0;
                float2 all = other ? float2(368.0, 41.2) : float2(163.6, 40.4);
                float2 to = float2(side / all.x, 0.82 / all.y * (other ? 0.2236328 : 0.4912109));
                float u = saturate((40.0 + (all.x - 80.0) * ((h >> 16) & 255u) / 255.0 + p.x * side) / all.x);
                float v = 0.5 + clamp(p.y / all.y * 0.82, -0.48, 0.48);
                v = other ? 0.625 + v * 0.2236328 : 0.00390625 + v * 0.4912109;
                half4 c = SAMPLE_TEXTURE2D_GRAD(_Scan, sampler_Scan, float2(u, v), dx * to, dy * to);
                c.a = (c.a - 0.5h) * 4.4h * (half)size;
                return c;
            }

            // RockSkin.Scan: rgb colour (its middle 0.25), a relief in metres
            half4 Scan(float2 p, float2 dx, float2 dy, uint side)
            {
                float4 world = _RockSides[side - 1u];
                p += world.xy;
                int2 at = (int2)floor(p / float2(46.0, 17.0)), cells = (int2)world.zw;
                float f1 = -1e9, f2 = -1e9, f3 = -1e9;
                float2 p1 = 0, p2 = 0; float4 t1 = 0, t2 = 0; uint h1 = 0u, h2 = 0u;
                [unroll] for (int b = -1; b <= 1; b++)
                    [unroll] for (int a = -1; a <= 1; a++)
                    {
                        uint h = Mix((uint)(at.x + cells.x + a) * 0x9E3779B1u ^ (uint)(at.y + cells.y + b) * 0x85EBCA77u ^ side * 0xC2B2AE3Du);
                        float2 to = p - (float2(at + int2(a, b)) + 0.15 + 0.7 * float2(h & 255u, (h >> 8) & 255u) / 255.0) * float2(46.0, 17.0);
                        float s, c; sincos(radians(_Roll + 12.0 * (((h >> 16) & 255u) / 255.0 - 0.5)), s, c);
                        float4 turn = float4(c, s, -s, c) / (0.75 + 0.55 * (h >> 24) / 255.0);
                        float2 q = float2(dot(to, turn.xy), dot(to, turn.zw));
                        float f = 1.0 - max(abs(q.x) / 40.0, abs(q.y) / 17.0);
                        if (f > f1) { f3 = f2; f2 = f1; p2 = p1; t2 = t1; h2 = h1; f1 = f; p1 = q; t1 = turn; h1 = h; }
                        else if (f > f2) { f3 = f2; f2 = f; p2 = q; t2 = turn; h2 = h; }
                        else if (f > f3) f3 = f;
                    }
                half4 r = ReadScan(p1, float2(dot(dx, t1.xy), dot(dx, t1.zw)), float2(dot(dy, t1.xy), dot(dy, t1.zw)), h1);
                float w1 = f1 - f3, w2 = f2 - f3;
                [branch] if (w2 > 0.2 * w1)   // else its share is under 1 %
                {
                    half4 o = ReadScan(p2, float2(dot(dx, t2.xy), dot(dx, t2.zw)), float2(dot(dy, t2.xy), dot(dy, t2.zw)), h2);
                    float k1 = pow(w1 * exp(0.5 * r.a), 4.0) + 1e-12, k2 = pow(w2 * exp(0.5 * o.a), 4.0);
                    r = lerp(r, o, (half)(k2 / (k1 + k2)));
                }
                return r;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 onMap = i.positionWS - _IslandMapOrigin.xyz, p = onMap + _LandWorld.xyz, q = i.onMap;
                half3 n = FaceNormal(i.fromEye);
                float3 w = pow(abs(n) * float3(1.0, 0.8, 1.0), 7.0);
                w /= max(1e-5, w.x + w.y + w.z);
                w = max(w - 0.03, 0.0);   // most faces need one side only
                w /= w.x + w.y + w.z;

                float3 dx = ddx(q), dy = ddy(q);
                half4 rock = 0; half3 grain = 0; half light = 0;
                const float each = 1.0 / 13.0;
                #define SIDE(k, T, B, number) \
                    [branch] if (k > 0.0) \
                    { \
                        float2 at = float2(dot(q, T), dot(q, B)), ax = float2(dot(dx, T), dot(dx, B)), ay = float2(dot(dy, T), dot(dy, B)); \
                        rock += Scan(at, ax, ay, number) * (half)k; \
                        half3 g = SAMPLE_TEXTURE2D_GRAD(_Grain, sampler_Grain, at * each + (number == 3u ? _RockSides[3].zw : float2(number == 1u ? _RockSides[3].x : _RockSides[3].y, 0.0)), ax * each, ay * each).rgb; \
                        grain += (half3)((T * (g.r * 2.0 - 1.0) + B * (g.g * 2.0 - 1.0)) * k); \
                        light += g.b * (half)k; \
                    }
                SIDE(w.x, float3(0, 0, 1), float3(0, 1, 0), 1u)
                SIDE(w.z, float3(1, 0, 0), float3(0, 1, 0), 2u)
                SIDE(w.y, float3(0.8, 0, 0.6), float3(-0.6, 0, 0.8), 3u)

                // the skins are simple and so are their shadows: the small ones are this contrast and these hollows
                half3 own = rock.rgb * 4.0h * clamp(1.0h + 0.3h * rock.a, 0.5h, 1.35h) * (0.25h + light * 1.875h);
                half3 albedo = pow(max(own, 0.02h), (half)_RockLook.y) * (half3)_RockTint.rgb * (half)_RockLook.z * (1.0h - (half)_RockLook.x * (1.0h - i.open));
                half3 nWS = normalize(n + grain * 0.8h);

                // the terrain's macro variation, at the same places
                {
                    float2 xz = p.xz;
                    float m1 = ValueNoise(xz / 600.0 + 3.7), m2 = ValueNoise(xz / 170.0 + 11.1), m3 = ValueNoise(xz / 420.0 + 23.9);
                    albedo *= 1.0 + _IslandMacroVar.x * (0.65 * m1 + 0.35 * m2);
                    albedo *= lerp(half3(1, 1, 1), half3(1.07, 1.0, 0.86), saturate(m3) * _IslandMacroVar.y);
                    albedo *= lerp(half3(1, 1, 1), half3(0.92, 1.02, 0.95), saturate(-m3) * _IslandMacroVar.y);
                }

                SurfaceData sd = (SurfaceData)0;
                // the terrain's baked AO at this spot (M19.12, the user: light blocks on a dark wall "show that you just
                // added stones into the hills"): a mass takes the same darkening as the wall it stands on
                half ao = _IslandAOParams.x > 0.0 ? SAMPLE_TEXTURE2D(_IslandAOTex, sampler_IslandAOTex, onMap.xz * _IslandAOParams.x).r : 1.0h;
                albedo *= lerp(1.0h, ao, (half)_IslandAOParams.z);
                sd.albedo = albedo;
                sd.smoothness = 0.08h;
                sd.occlusion = lerp(1.0h, ao, (half)_IslandAOParams.y);
                sd.alpha = 1.0h;

                InputData d = (InputData)0;
                d.positionWS = i.positionWS;
                d.positionCS = i.positionCS;
                d.normalWS = nWS;
                d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                // no shadow map on the rocks (the user, 2026-12-29: their own colours play the shade well, and there is no edge where
                // the shadows end): z = 0 is "beyond the shadows" to SunLight. The hills' flat shade and the clouds' stay
                d.shadowCoord = 0;
                d.fogCoord = InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogFactor);
                d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                d.bakedGI = SampleSH(d.normalWS);
                d.shadowMask = half4(1, 1, 1, 1);

                half4 color = TerrainFragmentPBR(d, sd);
                color.rgb = LandFog(LandVapour(color.rgb, d.positionWS), d.viewDirectionWS, d.fogCoord);   // M19.18: the land's haze (WeatherFog.hlsl)
                return half4(color.rgb, 1.0);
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

            struct A { float4 positionOS : POSITION; float4 way : TEXCOORD0; };
            float4 vertDepth(A v) : SV_POSITION { return TransformObjectToHClip(Place(v.positionOS.xyz, v.way)); }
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

            struct A { float4 positionOS : POSITION; float4 way : TEXCOORD0; };
            struct DNVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 fromEye    : TEXCOORD0;
            };

            DNVaryings vertDN(A v)
            {
                DNVaryings o;
                float3 positionWS = TransformObjectToWorld(Place(v.positionOS.xyz, v.way));
                o.positionCS = TransformWorldToHClip(positionWS);
                o.fromEye = positionWS - _WorldSpaceCameraPos;
                return o;
            }

            void fragDN(DNVaryings i, out half4 outNormalWS : SV_Target0
            #ifdef _WRITE_RENDERING_LAYERS
                , out uint outRenderingLayers : SV_Target1
            #endif
            )
            {
                outNormalWS = half4(FaceNormal(i.fromEye), 0.0);
            #ifdef _WRITE_RENDERING_LAYERS
                outRenderingLayers = EncodeMeshRenderingLayer();
            #endif
            }
            ENDHLSL
        }
    }
    FallBack Off
}
