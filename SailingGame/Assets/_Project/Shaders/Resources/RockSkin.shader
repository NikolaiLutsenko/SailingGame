// #371 (World/RockSkin.cs): rock in big flat faces, coloured by scanned cliffs (Poly Haven, CC0). The scans lie
// in overlapping patches, each its own piece, turned and scaled by itself, so nothing repeats; at most two of them are read
// for a face, at the places where RockSkin.Scan took the relief: change both together. A small grain for the near view.
Shader "SailingGame/RockSkin"
{
    Properties
    {
        [NoScaleOffset] _Scan ("Scans: colour, relief in A", 2D) = "grey" {}
        [HideInInspector] _RockLook ("Hollows, contrast, light", Vector) = (0.7, 1, 0.75, 0)
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "../LandMelt.hlsl"
        TEXTURE2D(_Scan); SAMPLER(sampler_Scan);
        TEXTURE2D(_Grain); SAMPLER(sampler_Grain);
        float4 _IslandMapOrigin;        // xyz: the terrain's world position (its object-space origin)
        float4 _LandWorld, _SceneWorld; // #354: the map's corner and the scene's zero in the career world, for the patterns
        float4 _IslandMacroVar;         // as the terrain's _MacroVar
        TEXTURE2D(_IslandAOTex); SAMPLER(sampler_IslandAOTex);   // the terrain's baked AO (IslandMap.AmbientOcclusion)
        float4 _IslandAOParams;         // x: 1 / terrain size, y: AO on the light, z: AO on the colour (as the terrain's _AOStrength)
        CBUFFER_START(UnityPerMaterial)
        float4 _RockTint;
        float4 _RockTurn;           // from metres of a side to the patches: RockSkin.Patch
        float4 _RockSides, _RockTop;   // where the map's zero lies in them, by the side
        float4 _RockLook;    // x: how dark the hollows are, y: the colour's contrast, z: all its light
        CBUFFER_END
        float4 _RockZero;    // the map's zero in the scene
        float4 _RockGrainAt;   // and in the grain

        float _RockUp;   // 1 … 0: it rises out of the land that has just come (RockSkin.Shown)
        // Under it so deep that the land's coarse triangles far off do not cut below it: a slab of rock hung over the crest (the user, 2026-12-30)
        float3 RockStands(float3 ws, float under, out float drag) { return RockFormed(ws, 3.0 + 0.006 * distance(ws.xz, _WorldSpaceCameraPos.xz), under, _RockUp, drag); }
        float3 RockStands(float3 ws, float under) { float drag; return RockStands(ws, under, drag); }

        // the face's own direction: by the way from the camera: small numbers, no trembling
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
                float2 open       : TEXCOORD0;   // x: how open the place is; y: 1 under the ground
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 fromEye    : TEXCOORD1;
                half open         : TEXCOORD4;
                half fogFactor    : TEXCOORD2;
                float3 onMap      : TEXCOORD3;   // the mesh's own coordinates: the map's
                half3 macro       : TEXCOORD5;
            };

            #include "../CellHash.hlsl"
            float Hash21(float2 cell) { return CellHash(cell) * 2.0 - 1.0; }
            float ValueNoise(float2 p)
            {
                float2 c = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash21(c), Hash21(c + float2(1, 0)), f.x), lerp(Hash21(c + float2(0, 1)), Hash21(c + float2(1, 1)), f.x), f.y);
            }

            // the terrain's macro variation, at the same places; its waves are 170 m and longer: the corners are enough
            half3 Macro(float2 xz)
            {
                float m1 = ValueNoise(xz / 600.0 + 3.7), m2 = ValueNoise(xz / 170.0 + 11.1), m3 = ValueNoise(xz / 420.0 + 23.9);
                return (1.0 + _IslandMacroVar.x * (0.65 * m1 + 0.35 * m2))
                    * lerp(half3(1, 1, 1), half3(1.07, 1.0, 0.86), saturate(m3) * _IslandMacroVar.y)
                    * lerp(half3(1, 1, 1), half3(0.92, 1.02, 0.95), saturate(-m3) * _IslandMacroVar.y);
            }

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                VertexPositionInputs pos = GetVertexPositionInputs(v.positionOS.xyz);
                float drag;
                o.positionWS = RockStands(pos.positionWS, v.open.y, drag);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.fromEye = o.positionWS - _WorldSpaceCameraPos;
                o.open = v.open.x;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                o.onMap = pos.positionWS - _RockZero.xyz - float3(0.0, drag, 0.0);   // the foot is not smeared
                o.macro = Macro(pos.positionWS.xz - _IslandMapOrigin.xz + _LandWorld.xz);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 onMap = i.positionWS - _IslandMapOrigin.xyz, q = i.onMap;
                half3 n = FaceNormal(i.fromEye);
                float3 w = pow(abs(n) * float3(1.0, 0.8, 1.0), 7.0);
                w /= max(1e-5, w.x + w.y + w.z);
                w = max(w - 0.03, 0.0);   // most faces need one side only
                w /= w.x + w.y + w.z;

                float3 dx = ddx(q), dy = ddy(q);
                half4 rock = 0; half3 grain = 0; half light = 0;
                const float each = 1.0 / 13.0;
                #define SIDE(k, T, B, begin, grainAt) \
                    [branch] if (k > 0.0) \
                    { \
                        float2 at = float2(dot(q, T), dot(q, B)), ax = float2(dot(dx, T), dot(dx, B)), ay = float2(dot(dy, T), dot(dy, B)); \
                        half4 r = SAMPLE_TEXTURE2D_GRAD(_Scan, sampler_Scan, float2(dot(at, _RockTurn.xy), dot(at, _RockTurn.zw)) + begin, \
                            float2(dot(ax, _RockTurn.xy), dot(ax, _RockTurn.zw)), float2(dot(ay, _RockTurn.xy), dot(ay, _RockTurn.zw))); \
                        rock += half4(r.rgb, r.a * 6.0h - 3.0h) * (half)k; \
                        half3 g = SAMPLE_TEXTURE2D_GRAD(_Grain, sampler_Grain, at * each + grainAt, ax * each, ay * each).rgb; \
                        grain += (half3)((T * (g.r * 2.0 - 1.0) + B * (g.g * 2.0 - 1.0)) * k); \
                        light += g.b * (half)k; \
                    }
                SIDE(w.x, float3(0, 0, 1), float3(0, 1, 0), _RockSides.xy, float2(_RockGrainAt.x, 0.0))
                SIDE(w.z, float3(1, 0, 0), float3(0, 1, 0), _RockSides.zw, float2(_RockGrainAt.y, 0.0))
                SIDE(w.y, float3(0.8, 0, 0.6), float3(-0.6, 0, 0.8), _RockTop.xy, _RockGrainAt.zw)

                // the skins are simple and so are their shadows: the small ones are this contrast and these hollows
                half3 own = rock.rgb * 4.0h * clamp(1.0h + 0.3h * rock.a, 0.5h, 1.35h) * (0.25h + light * 1.875h);
                half3 albedo = pow(max(own, 0.02h), (half)_RockLook.y) * (half3)_RockTint.rgb * (half)_RockLook.z * (1.0h - (half)_RockLook.x * (1.0h - i.open));
                half3 nWS = normalize(n + grain * 0.8h);

                albedo *= i.macro;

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
            Name "FlippedRock"
            Tags { "LightMode" = "FarFlipped" }
            Cull Front
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex MirrorVert
            #pragma fragment MirrorFrag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../WeatherFog.hlsl"
            #include "../FarIslands.hlsl"
            TEXTURE2D(_IslandMapTex);
            float4 _IslandMapParams;

            struct ReflectedRock
            {
                float4 positionCS : SV_POSITION;
                centroid float3 at : TEXCOORD0;
                centroid float3 rock : TEXCOORD1;
                centroid half open : TEXCOORD2;
            };

            ReflectedRock MirrorVert(float4 positionOS : POSITION, float2 open : TEXCOORD0)
            {
                ReflectedRock o;
                float3 at = TransformObjectToWorld(positionOS.xyz);
                float drag;
                o.at = RockStands(at, open.y, drag);
                o.rock = at - _RockZero.xyz - float3(0, drag, 0);
                o.open = open.x;
                o.positionCS = TransformWorldToHClip(o.at * float3(1, -1, 1));
                return o;
            }

            half4 MirrorFrag(ReflectedRock i, out float depth : SV_Depth) : SV_Target
            {
                float3 fromEye = i.at - _WorldSpaceCameraPos * float3(1, -1, 1);
                float3 n = FaceNormal(fromEye);
                float3 q = i.rock;
                float2 uv = q.zy, shift = _RockSides.xy;
                if (abs(n.z) > abs(n.x)) { uv = q.xy; shift = _RockSides.zw; }
                if (abs(n.y) * 0.8 > max(abs(n.x), abs(n.z)))
                {
                    uv = float2(dot(q.xz, float2(0.8, 0.6)), dot(q.xz, float2(-0.6, 0.8)));
                    shift = _RockTop.xy;
                }
                float2 tile = float2(dot(uv, _RockTurn.xy), dot(uv, _RockTurn.zw)) + shift;
                half4 scan = SAMPLE_TEXTURE2D(_Scan, sampler_Scan, tile);
                float2 flat = i.at.xz - _WorldSpaceCameraPos.xz;
                float flatDistance = length(flat);
                float range = 1.0 - smoothstep(1800.0, 2400.0, flatDistance);
                clip(min(i.at.y + 0.08, range - InterleavedGradientNoise(i.positionCS.xy, 0)));
                depth = i.positionCS.z;
                [branch] if (_IslandMapParams.w > 1.0 && flatDistance < 1200.0)
                {
                    float2 mapUV = ((i.at.xz - _IslandMapParams.xy) * _IslandMapParams.z + 0.5) / _IslandMapParams.w;
                    if (all(mapUV > 0.0) && all(mapUV < 1.0))
                    {
                        float2 ground = _IslandMapTex.SampleLevel(sampler_LinearClamp, mapUV, 0).xy;
                        // Keep the beach in front of inland rock and below the rock's exposed face.
                        float shore = 1.0 - smoothstep(8.0, 36.0, abs(ground.y));
                        float exposed = smoothstep(0.0, 2.0, i.at.y - max(ground.x, 0.0));
                        float bias = 8.0 * shore * exposed * (1.0 - smoothstep(800.0, 1200.0, flatDistance));
                        float3 flipped = i.at * float3(1.0, -1.0, 1.0);
                        float4 cs = TransformWorldToHClip(flipped - normalize(flipped - _WorldSpaceCameraPos) * bias);
                        if (cs.w > _ProjectionParams.y)
                        {
                            #if UNITY_REVERSED_Z
                                depth = max(depth, cs.z / cs.w);
                            #else
                                depth = min(depth, (cs.z / cs.w - UNITY_NEAR_CLIP_VALUE) / (1.0 - UNITY_NEAR_CLIP_VALUE));
                            #endif
                        }
                    }
                }

                half3 rock = scan.rgb * 4.0h * clamp(0.1h + 1.8h * scan.a, 0.5h, 1.35h);
                rock = pow(max(rock, 0.02h), (half)_RockLook.y) * (half3)_RockTint.rgb * (half)_RockLook.z;
                rock *= 1.0h - (half)_RockLook.x * (1.0h - i.open);
                half shade = CloudShadow(i.at);
                half3 light = FarSH(n) + _MainLightColor.rgb * CloudGapTint(shade) * (shade * (half)saturate(dot(n, _MainLightPosition.xyz)));
                half3 color = LandVapour(rock * light, i.at);
                return IslandReflectionColor(color, _WorldSpaceCameraPos - i.at, 0.0h, 0.0h);
            }
            ENDHLSL
        }

        // its own depth first, as the terrain's (Core/TerrainPrepass): the lit pass shades only the rock that is seen, and the land under the
        // rock is not shaded at all
        Pass
        {
            Name "TerrainPrepass"
            Tags { "LightMode" = "TerrainPrepass" }
            ZWrite On
            ColorMask 0
            Offset 1, 1

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertPre
            #pragma fragment fragPre

            struct Seen { float4 positionCS : SV_POSITION; };
            Seen vertPre(float4 positionOS : POSITION, float2 open : TEXCOORD0) { Seen o; o.positionCS = TransformWorldToHClip(RockStands(TransformObjectToWorld(positionOS.xyz), open.y)); return o; }
            half4 fragPre(Seen i) : SV_Target { return 0; }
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

            struct Seen { float4 positionCS : SV_POSITION; };
            Seen vertDepth(float4 positionOS : POSITION, float2 open : TEXCOORD0) { Seen o; o.positionCS = TransformWorldToHClip(RockStands(TransformObjectToWorld(positionOS.xyz), open.y)); return o; }
            half fragDepth(Seen i) : SV_Target { return i.positionCS.z; }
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

            struct DNVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 fromEye    : TEXCOORD0;
            };

            DNVaryings vertDN(float4 positionOS : POSITION, float2 open : TEXCOORD0)
            {
                DNVaryings o;
                float3 positionWS = RockStands(TransformObjectToWorld(positionOS.xyz), open.y);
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
