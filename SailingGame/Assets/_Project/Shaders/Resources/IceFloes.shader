// Ice floes near the camera (World/IceRenderer, MECHANICS.md M21.6): an instance is a cell of a grid round it, and by the
// map's thickness there it is a floe or nothing. A floe rides the waves, stiff, and lies where the ships have pushed it
// (IcePush.compute). White, turquoise at the foot. No textures, flat faces. Farther off the same floes are a picture (IceSlush.shader), and with
// _FarSide set (a second material) this draws what stands up from it: some of those floes as low upright shapes.
Shader "SailingGame/IceFloes"
{
    Properties
    {
        _Light ("Lightest floe", Color) = (0.92, 0.94, 0.96, 1)
        _Dark ("Darkest floe", Color) = (0.74, 0.81, 0.86, 1)
        _Freeboard ("How high a floe stands out of the sea, m", Float) = 0.28
        _FloeDraft ("How deep its side goes below, m", Float) = 0.7
        _Foot ("Its side under the sea", Color) = (0.42, 0.80, 0.85, 1)
        _FarSide ("Far floes: cells a side of a level (0: slabs)", Float) = 0
        _IceCull ("Cull", Float) = 2
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" }
        Cull [_IceCull]

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "../OceanCommon.hlsl"

        CBUFFER_START(UnityPerMaterial)
        half4 _Light, _Dark, _Foot;
        float _Freeboard, _FloeDraft;
        float4 _FloeGrid;           // w: a cell, m
        float _IceSea, _FarSide, _IceCull;
        CBUFFER_END
        // set for all (World/IceRenderer)
        #include "../IceThick.hlsl"
        #include "../IceMask.hlsl"
        #include "../IcePushed.hlsl"
        #define FLOE_BLOCK 16       // cells a side: the slabs are drawn by blocks, those in view only
        float4 _IceFloeBlocks[100];  // xy: a block's first cell
        float _IceSlabReach;        // the slabs end here, m

        struct FloeKind
        {
            float4 place;           // xy: off its cell's middle, in cells; z: from this thickness it is there; w: shade
            float4 look;            // x: its height; y: its radius, m
            float4 corner[6];       // 12 corners, m from its middle, two in each
        };
        StructuredBuffer<FloeKind> _Floes;   // 64 x 64, repeating

        // calm: the short waves' share here (a ship's trail stills them, and the floes on it with them)
        float LongWaves(float2 xz, float calm)
        {
            // waves shorter than a floe do not tip it (4 m: the mips' texel)
            return SAMPLE_TEXTURE2D_ARRAY_LOD(_OceanDisplacement, sampler_OceanDisplacement, xz / _OceanLengthScales.x, 0, 1.0).y
                 + SAMPLE_TEXTURE2D_ARRAY_LOD(_OceanDisplacement, sampler_OceanDisplacement, xz / _OceanLengthScales.y, 1, 3.6).y * calm;
        }

        // False: no floe in this cell. shade: its own, 0 … 1
        bool NearFloe(uint instance, uint vertex, out float3 posWS, out float shade)
        {
            posWS = 0.0;
            shade = 0.0;
            uint own = instance % (FLOE_BLOCK * FLOE_BLOCK);
            int2 cell = (int2)_IceFloeBlocks[instance / (FLOE_BLOCK * FLOE_BLOCK)].xy + int2(own % FLOE_BLOCK, own / FLOE_BLOCK);
            FloeKind f = _Floes[(uint)(cell.y & 63) * 64 + (uint)(cell.x & 63)];
            float2 xz = ((float2)cell + 0.5 + f.place.xy) * _FloeGrid.w;

            if (f.place.z >= IceThick(xz) * 1.08) return false;
            float dist = distance(_WorldSpaceCameraPos.xz, xz);
            if (dist > _IceSlabReach || IceMaskRestDepth(sampler_LinearClamp, xz) > -0.9 * f.look.y) return false;

            xz += IcePushed(cell);     // its picture goes with it (IceSlush.shader)
            if (IceMaskDepth(sampler_LinearClamp, xz) > 0.5 * f.look.y) return false;      // a large one has drifted over it

            // the whole floe goes as its middle does, and tips with the long waves: it does not bend
            float3 d = OceanSampleDisplacement(xz, dist);
            float e = max(2.5, 0.6 * f.look.y), calm = OceanShelter(xz);
            // and with the ships' own waves, and lies on their crests: one under its edge would wash over it
            float4 own_ = float4(OceanWakeSample(xz - float2(e, 0)).x, OceanWakeSample(xz + float2(e, 0)).x,
                                 OceanWakeSample(xz - float2(0, e)).x, OceanWakeSample(xz + float2(0, e)).x);
            d.y += clamp(0.5 * max(own_.x + own_.y, own_.z + own_.w) - OceanWakeSample(xz).x, 0.0, 0.6);
            float3 n = normalize(float3(LongWaves(xz - float2(e, 0), calm) - LongWaves(xz + float2(e, 0), calm) + own_.x - own_.y, 2.0 * e,
                                        LongWaves(xz - float2(0, e), calm) - LongWaves(xz + float2(0, e), calm) + own_.z - own_.w));
            float3 across = normalize(float3(n.y, -n.x, 0.0)), along = cross(across, n);

            uint k = vertex % 12;
            float4 pair = f.corner[k >> 1];
            float2 c = (k & 1) ? pair.zw : pair.xy;
            // toward the end of the slabs it sinks onto its picture on the sea (IceSlush.shader)
            float stands = 1.0 - smoothstep(_IceSlabReach * 0.82, _IceSlabReach, dist);
            bool foot = vertex >= 12;
            if (foot) c *= 1.0 + 0.45 / max(f.look.y, 1.0);     // it runs out under the sea
            float up = foot ? -_FloeDraft : (_Freeboard * f.look.x + dist * 0.0006) * stands - 0.15 * (1.0 - stands);
            posWS = float3(xz.x, _IceSea, xz.y) + d + across * c.x + along * c.y + n * up;
            shade = f.place.w;
            return true;
        }

        // The far floes: rings round the camera, each twice as far and with cells twice as large as the one before, one floe
        // of the pattern somewhere in a cell, as a low upright shape toward the camera. On the screen they stay about as large; a
        // ring's floes rise out of the sea where the last one's sink.
        bool FarFloe(uint instance, uint vertex, out float3 posWS, out float shade)
        {
            static const float2 Shape[5] = { float2(-1.0, 0.0), float2(-0.62, 0.75), float2(0.1, 1.0), float2(0.7, 0.55), float2(1.0, 0.0) };
            posWS = 0.0;
            shade = 0.0;
            uint side = (uint)_FarSide, level = instance / (side * side);
            instance %= side * side;
            float from = _IceSlabReach * 0.75 * (float)(1u << level);
            uint stride = 3u << level;
            float size = stride * _FloeGrid.w;   // m
            int2 c = (int2)floor(_WorldSpaceCameraPos.xz / size) - (int)(side / 2) + int2(instance % side, instance / side);

            float3 to = float3(((float2)c + 0.5) * size, _IceSea).xzy - _WorldSpaceCameraPos;
            float dist = length(to.xz);
            if (dist < from - size || dist > from * 2.5 + size || dot(to, -UNITY_MATRIX_V[2].xyz) < -size) return false;

            uint h = (uint)c.x * 73856093u ^ (uint)c.y * 19349663u ^ level * 83492791u;
            h = (h ^ (h >> 15)) * 0x2c1b3c6du;
            h = (h ^ (h >> 12)) * 0x297a2d39u;
            h ^= h >> 15;
            FloeKind f = _Floes[h & 4095u];
            float2 xz = ((float2)c + float2((h >> 10) & 2047u, h >> 21) / 2047.0) * size;   // anywhere in its cell: no rows
            h = h * 0x2c1b3c6du;
            h ^= h >> 15;
            if ((h & 1023u) / 1023.0 >= IceThick(xz) * 1.08 || IceMaskDepth(sampler_LinearClamp, xz) > -2.0) return false;
            to.xz = xz - _WorldSpaceCameraPos.xz;
            dist = length(to.xz);
            float stands = smoothstep(from, from * 1.25, dist) * (1.0 - smoothstep(from * 2.0, from * 2.5, dist));
            if (stands < 0.01) return false;

            float r1 = ((h >> 20) & 63u) / 63.0, r2 = (h >> 26) / 63.0;
            float wide = f.look.y + dist * 0.005 * (0.6 + 0.8 * r1);
            float high = (_Freeboard * f.look.x + dist * 0.0012 * (0.5 + r2)) * stands;
            float2 s = Shape[vertex % 5];
            float2 right = float2(to.z, -to.x) / dist * ((h & 1u) ? 1.0 : -1.0);
            posWS = float3(xz.x, _IceSea, xz.y) + OceanSampleDisplacement(xz, dist);
            posWS.xz += right * (s.x * wide);
            posWS.y += s.y * high - (s.y > 0.0 ? 0.0 : 0.3 + dist * 0.0004) - 0.15 * (1.0 - stands);
            shade = f.place.w;
            return true;
        }

        bool Floe(uint instance, uint vertex, out float3 posWS, out float shade)
        {
            if (_FarSide > 0.5) return FarFloe(instance, vertex, posWS, shade);
            return NearFloe(instance, vertex, posWS, shade);
        }

        // Behind the far plane: the cell is empty
        static const float4 Nowhere = float4(0.0, 0.0, -2.0, 1.0);

        float3 FaceNormal(float3 positionWS)
        {
            float3 n = normalize(cross(ddy(positionWS), ddx(positionWS)));
            return dot(n, _WorldSpaceCameraPos - positionWS) < 0.0 ? -n : n;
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
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../WeatherFog.hlsl"
            #include "../IslandPBR.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 at         : TEXCOORD1;   // xy: the place on the floe (1 at the edge); z: 1 on top, 0 at the side's foot
                half2 shadeFog    : TEXCOORD2;
            };

            Varyings vert(float4 positionOS : POSITION, uint v : SV_VertexID, uint id : SV_InstanceID)
            {
                Varyings o = (Varyings)0;
                o.positionCS = Nowhere;
                float3 p;
                float shade;
                if (Floe(id, v, p, shade))
                {
                    o.positionWS = p;
                    o.at = float3(positionOS.xz, 1.0 + positionOS.y);
                    o.positionCS = TransformWorldToHClip(p);
                    o.shadeFog = half2(shade, ComputeFogFactor(o.positionCS.z));
                }
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 n = (half3)FaceNormal(i.positionWS);
                if (_FarSide > 0.5) n = normalize(n * 0.5h + half3(0, 1, 0));   // an upright shape stands for a floe lying
                half3 albedo = lerp(_Dark.rgb, _Light.rgb, i.shadeFog.x);
                half rim = smoothstep(0.55, 0.95, length(i.at.xy));
                albedo *= 1.0h - 0.08h * rim;                // the sea washes over the edge
                if (_FarSide < 0.5) albedo = lerp(albedo, _Foot.rgb, (half)smoothstep(0.02, 0.55, 1.0 - i.at.z));

                SurfaceData sd = (SurfaceData)0;
                sd.albedo = albedo;
                sd.smoothness = lerp(0.15h, 0.35h, rim);      // dull beside the sea: no glitter of the sun
                sd.occlusion = 1.0h;
                sd.alpha = 1.0h;

                InputData d = (InputData)0;
                d.positionWS = i.positionWS;
                d.positionCS = i.positionCS;
                d.normalWS = n;
                d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                d.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                d.fogCoord = InitializeInputDataFog(float4(i.positionWS, 1.0), i.shadeFog.y);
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
            float4 vertDepth(float4 positionOS : POSITION, uint v : SV_VertexID, uint id : SV_InstanceID) : SV_POSITION
            {
                float3 p;
                float shade;
                bool floe = Floe(id, v, p, shade);
                return floe ? TransformWorldToHClip(p) : Nowhere;
            }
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

            struct DNVaryings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; };

            DNVaryings vertDN(float4 positionOS : POSITION, uint v : SV_VertexID, uint id : SV_InstanceID)
            {
                DNVaryings o;
                float shade;
                bool floe = Floe(id, v, o.positionWS, shade);
                o.positionCS = floe ? TransformWorldToHClip(o.positionWS) : Nowhere;
                return o;
            }

            void fragDN(DNVaryings i, out half4 outNormalWS : SV_Target0
            #ifdef _WRITE_RENDERING_LAYERS
                , out uint outRenderingLayers : SV_Target1
            #endif
            )
            {
                outNormalWS = half4(FaceNormal(i.positionWS), 0.0);
            #ifdef _WRITE_RENDERING_LAYERS
                outRenderingLayers = EncodeMeshRenderingLayer();
            #endif
            }
            ENDHLSL
        }
    }
    FallBack Off
}
