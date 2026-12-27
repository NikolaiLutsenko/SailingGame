// The islands' cliff masses (World/FloraMeshes.Cliff, MECHANICS.md M19.8), GPU-instanced by IslandFlora. They take their
// rock from the terrain's own texture arrays, in the terrain's own map coordinates, tile and colour (IslandMap sets the
// _Island* globals): a mass and the terrain wall beside it are the same rock, not a pasted-on boulder of another tone.
// Triplanar (the meshes' UVs stretch on big pieces). Faces turned up grow over with the terrain's vegetation layer
// (moss, ferns, the jungle floor) in the rock's hollows first, as on the references: green on every ledge, bare rock
// on the walls.
Shader "SailingGame/IslandCliff"
{
    Properties
    {
        _RockLayer ("Rock layer (terrain array slice)", Float) = 3
        _MossLayer ("Vegetation layer on the tops (slice)", Float) = 2
        _MossCover ("Vegetation on the tops (0 … 1)", Range(0, 1)) = 0.85
        _Darken ("Rock colour × (crevices read darker than the terrain's flat wall)", Range(0.5, 1.5)) = 0.95
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        TEXTURE2D_ARRAY(_IslandAlbedoArr); SAMPLER(sampler_IslandAlbedoArr);
        TEXTURE2D_ARRAY(_IslandNormalArr); SAMPLER(sampler_IslandNormalArr);
        float4 _IslandLayerST[16];      // as the terrain's _LayerST: x 1/tile, y normal strength, z smoothness
        float4 _IslandForeignK[16];     // M19.24: colour factor of the beds of another rock (IslandMap.ForeignTints)
        float4 _IslandLayerTint[16];    // as the terrain's _LayerTint
        float4 _IslandLayerAlt[16];     // M19.21/23: as the terrain's _LayerAlt (x: first other slice, −1 none; y: how many)
        float4 _IslandAltTint[16];      // M19.23: tint of each other texture, by slice − 16
        float4 _IslandMapOrigin;        // xyz: the terrain's world position (its object-space origin)
        float4 _LandWorld, _SceneWorld; // #354: the map's corner and the scene's zero in the career world, for the patterns
        float4 _IslandMacroVar;         // as the terrain's _MacroVar
        TEXTURE2D(_IslandAOTex); SAMPLER(sampler_IslandAOTex);   // the terrain's baked AO (IslandMap.AmbientOcclusion)
        float4 _IslandAOParams;         // x: 1 / terrain size, y: AO on the light, z: AO on the colour (as the terrain's _AOStrength)
        CBUFFER_START(UnityPerMaterial)
        float _RockLayer, _MossLayer, _MossCover, _Darken;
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
            #pragma multi_compile_instancing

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
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS    : TEXCOORD1;
                half fogFactor    : TEXCOORD2;
                nointerpolation float mossK : TEXCOORD3;   // this mass's share of the vegetation (M19.15: most are bare)
            };

            Varyings vert(Attributes v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                Varyings o = (Varyings)0;
                VertexPositionInputs pos = GetVertexPositionInputs(v.positionOS.xyz);
                o.positionCS = pos.positionCS;
                o.positionWS = pos.positionWS;
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.fogFactor = ComputeFogFactor(pos.positionCS.z);
                // M19.15 (the user: "the pillars with a green top — take it away, only very rarely"): one mass in eight
                // keeps its vegetation, the rest only a trace in the deepest hollows
                float3 org = float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23);
                float2 its = _SceneWorld.w > 0.5 ? frac(floor((org.xz + _SceneWorld.xz) * 2.0) / 512.0) * 512.0 : org.xz;   // the same in every piece of the world
                float hsh = frac(sin(dot(its, float2(12.9898, 78.233))) * 43758.5453);
                o.mossK = hsh < 0.125 ? 1.0 : 0.12;
                return o;
            }

            float Hash21(float2 p) { p = frac(p * float2(0.1031, 0.1030)); p += dot(p, p.yx + 33.33); return frac((p.x + p.y) * p.x) * 2.0 - 1.0; }
            float ValueNoise(float2 p)
            {
                float2 c = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash21(c), Hash21(c + float2(1, 0)), f.x), lerp(Hash21(c + float2(0, 1)), Hash21(c + float2(1, 1)), f.x), f.y);
            }

            #include "../IslandLayerAlt.hlsl"

            // one layer (its texture from slice sl), three projections; the normal by the whiteout blend, in world space
            void Triplanar(uint l, uint sl, float3 p, float3 n, float3 w, out half4 albedo, out half3 nWS)
            {
                float s = _IslandLayerST[l].x;
                half4 ax = SAMPLE_TEXTURE2D_ARRAY(_IslandAlbedoArr, sampler_IslandAlbedoArr, p.zy * s, sl);
                half4 ay = SAMPLE_TEXTURE2D_ARRAY(_IslandAlbedoArr, sampler_IslandAlbedoArr, p.xz * s, sl);
                half4 az = SAMPLE_TEXTURE2D_ARRAY(_IslandAlbedoArr, sampler_IslandAlbedoArr, p.xy * s, sl);
                albedo = ax * w.x + ay * w.y + az * w.z;
                half k = (half)_IslandLayerST[l].y;
                half2 tx = (SAMPLE_TEXTURE2D_ARRAY(_IslandNormalArr, sampler_IslandNormalArr, p.zy * s, sl).rg * 2.0h - 1.0h) * k;
                half2 ty = (SAMPLE_TEXTURE2D_ARRAY(_IslandNormalArr, sampler_IslandNormalArr, p.xz * s, sl).rg * 2.0h - 1.0h) * k;
                half2 tz = (SAMPLE_TEXTURE2D_ARRAY(_IslandNormalArr, sampler_IslandNormalArr, p.xy * s, sl).rg * 2.0h - 1.0h) * k;
                // whiteout: tangent normals added to the surface normal in each plane, swizzled back to world axes
                half3 nx = half3(tx.xy + n.zy, abs(n.x)) ;
                half3 ny = half3(ty.xy + n.xz, abs(n.y));
                half3 nz = half3(tz.xy + n.xy, abs(n.z));
                nWS = normalize(nx.zyx * half3(sign(n.x), 1, 1) * w.x + ny.xzy * half3(1, sign(n.y), 1) * w.y + nz.xyz * half3(1, 1, sign(n.z)) * w.z);
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 onMap = i.positionWS - _IslandMapOrigin.xyz, p = onMap + _LandWorld.xyz;   // the terrain's coordinates: textures line up with it
                half3 n = normalize(i.normalWS);
                float3 w = pow(abs(n), 4.0);
                w /= max(1e-4, w.x + w.y + w.z);

                uint rl = (uint)_RockLayer, ml = (uint)_MossLayer;
                half4 rock; half3 rockN;
                // M19.21: the same base / second texture as the terrain's anti-tiling cell at this spot
                float4 alt = _IslandLayerAlt[rl];
                uint sa = rl, sb = rl; float tc = 0.0;
                if (alt.x >= 0.0)
                {
                    float share = RockAltShare(p.xz);
                    // M19.24 (10.4): the cells also change up the face (p.y), so a tall mass or spire carries several looks
                    float k = (ValueNoise((p.xz + float2(p.y, -p.y) * 0.8) * _IslandLayerST[rl].x / 3.1 + rl * 7.31) * 0.5 + 0.5) * 6.0;
                    float ia = floor(k);
                    tc = smoothstep(0.25, 0.75, frac(k));
                    sa = RockAltSlice(rl, alt, ia, share); sb = RockAltSlice(rl, alt, ia + 1.0, share);
                    if (tc <= 0.3) sb = sa; else if (tc >= 0.7) sa = sb;   // both only across the cell's seam
                }
                Triplanar(rl, sa, p, n, w, rock, rockN);
                float3 lt = max(_IslandLayerTint[rl].rgb, 1e-3);
                if (sa != rl) rock.rgb *= (half3)(_IslandAltTint[(sa - 16u) & 15u].rgb / lt);
                [branch] if (sb != sa)
                {
                    half4 rb; half3 nb;
                    Triplanar(rl, sb, p, n, w, rb, nb);
                    if (sb != rl) rb.rgb *= (half3)(_IslandAltTint[(sb - 16u) & 15u].rgb / lt);
                    float tb = saturate((tc - 0.3) / 0.4);
                    tb = saturate(tb + (rb.a - rock.a) * 0.6 * saturate(tb * (1.0 - tb) * 4.0));
                    rock = lerp(rock, rb, tb);
                    rockN = normalize(lerp(rockN, nb, tb));
                }
                // M19.24 (PLAN_TerrainAAA 10.4): beds and lenses of a less similar rock (IslandLayerAlt.hlsl), as on the
                // terrain's walls, its mean colour halfway to this rock's
                {
                    uint fl = RockForeignSlice(rl);
                    float fsh = fl != 0xFFFFu ? RockForeignShare(p) * 0.75 : 0.0;
                    [branch] if (fsh > 0.01)
                    {
                        half4 fa; half3 fnW;
                        Triplanar(fl, fl, p * 1.13 + 0.71, n, w, fa, fnW);
                        fa.rgb *= (half3)_IslandForeignK[rl].rgb;   // IslandMap.ForeignTints
                        float tf = saturate(fsh + (fa.a - rock.a) * 0.5 * saturate(fsh * (1.0 - fsh) * 4.0));
                        rock = lerp(rock, fa, tf);
                        rockN = normalize(lerp(rockN, fnW, tf));
                    }
                }
                rock.rgb *= (half3)_IslandLayerTint[rl].rgb * _Darken;

                // vegetation on the tops: faces turned up past ≈ 40°, first in the rock's hollows (its height in A),
                // broken by a slow noise into patches
                half up = saturate((n.y - 0.45h) / 0.3h);
                float patches = 0.5 + 0.5 * ValueNoise(p.xz / 9.0 + 5.3);
                half moss = saturate((up * _MossCover * i.mossK * (0.6 + 0.8 * patches) - rock.a * 0.6h) * 3.0h);
                half3 albedo = rock.rgb;
                half3 nWS = rockN;
                half smooth = (half)_IslandLayerST[rl].z;
                if (moss > 0.001h)
                {
                    float sm = _IslandLayerST[ml].x;
                    // M19.15 (the user: "the green moss on the rocks is too dark"): a lighter, yellower green
                    half3 ma = SAMPLE_TEXTURE2D_ARRAY(_IslandAlbedoArr, sampler_IslandAlbedoArr, p.xz * sm, ml).rgb * (half3)_IslandLayerTint[ml].rgb * half3(1.35h, 1.3h, 1.0h);
                    albedo = lerp(albedo, ma, moss);
                    nWS = normalize(lerp(nWS, n, moss));
                    smooth = lerp(smooth, (half)_IslandLayerST[ml].z, moss);
                }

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
                sd.smoothness = smooth;
                sd.occlusion = lerp(1.0h, ao, (half)_IslandAOParams.y);
                sd.alpha = 1.0h;

                InputData d = (InputData)0;
                d.positionWS = i.positionWS;
                d.positionCS = i.positionCS;
                d.normalWS = nWS;
                d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                d.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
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
                float3 positionWS = TransformObjectToWorld(v.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(v.normalOS);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDirectionWS = normalize(_LightPosition - positionWS);
            #else
                float3 lightDirectionWS = _LightDirection;
            #endif
                return ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS)));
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
            #pragma multi_compile_instancing

            struct A { float4 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            float4 vertDepth(A v) : SV_POSITION { UNITY_SETUP_INSTANCE_ID(v); return TransformObjectToHClip(v.positionOS.xyz); }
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
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            struct A { float4 positionOS : POSITION; float3 normalOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct DNVaryings
            {
                float4 positionCS : SV_POSITION;
                half3 normalWS    : TEXCOORD0;
            };

            DNVaryings vertDN(A v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                DNVaryings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                return o;
            }

            void fragDN(DNVaryings i, out half4 outNormalWS : SV_Target0
            #ifdef _WRITE_RENDERING_LAYERS
                , out uint outRenderingLayers : SV_Target1
            #endif
            )
            {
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
