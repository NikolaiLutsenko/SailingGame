// The sea among the ice (World/IceRenderer, MECHANICS.md M21.6): dirty slush and little bits of ice between the floes, and
// far off the floes themselves, as a picture (the same floes as the slabs near the camera). A second material on the
// sea's own mesh, moved by the same function: it lies exactly on the sea.
Shader "SailingGame/IceSlush"
{
    Properties
    {
        _Slush ("Slush", Color) = (0.60, 0.68, 0.72, 1)
        _Light ("Lightest floe (as IceFloes)", Color) = (0.92, 0.94, 0.96, 1)
        _Dark ("Darkest floe (as IceFloes)", Color) = (0.74, 0.81, 0.86, 1)
        _SlushCover ("Slush in the thickest ice", Range(0, 1)) = 0.35
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-9" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite Off
            ZTest LEqual
            Offset 0, -2
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../OceanCommon.hlsl"
            #include "../WeatherFog.hlsl"
            #include "../IslandPBR.hlsl"

            CBUFFER_START(UnityPerMaterial)
            half4 _Slush, _Light, _Dark;
            half _SlushCover;
            float _IceSpriteTile;       // m
            CBUFFER_END
            TEXTURE2D(_IceSpriteTex); SAMPLER(sampler_IceSpriteTex);
            TEXTURE2D(_IceScatterTex);      // the same for the larger ones: floes of all sizes scattered, no rows
            TEXTURE2D(_IceSpriteMiddles);   // the way from a texel to its floe's middle, 128 +- 127 = 24 m
            TEXTURE2D(_IceScatterMiddles);
            #include "../IceThick.hlsl"
            #include "../IceMask.hlsl"
            #include "../IcePushed.hlsl"
            TEXTURE2D(_IceLaneTex);
            float4 _IceLaneRect;        // xy: the first texel; z: a texel, m; w: texels per side (0: none yet)
            float _IceSlabReach;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 baseFog    : TEXCOORD1;   // xy: the place before the waves moved it
            };

            Varyings vert(float4 positionOS : POSITION)
            {
                Varyings o;
                float height;
                o.positionWS = OceanDisplacedWorldPos(positionOS.xyz, o.baseFog.xy, height);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.baseFog.z = ComputeFogFactor(o.positionCS.z);
                o.positionCS = OceanPinToFarPlane(o.positionCS);
                return o;
            }

            // The picture's floes at uv by the ice's thickness: x — how much of one is here, y — its shade, z — its edge;
            // far off, where the picture blurs, their share of the sea
            float3 Pictured(Texture2D picture, float2 uv, float2 dx, float2 dy, float thick, out float blurred)
            {
                float4 t = SAMPLE_TEXTURE2D_GRAD(picture, sampler_IceSpriteTex, uv, dx, dy);
                // seen flat along the sea a pixel is long and narrow: the sampler's 8 x anisotropy keeps it sharp
                float a = dot(dx, dx), b = dot(dy, dy);
                float texels = max(min(a, b), max(a, b) / 64.0) * 1024.0 * 1024.0;
                blurred = saturate((0.5 * log2(max(texels, 1e-6)) - 2.0) / 2.5);
                float there = t.r * smoothstep(-0.04, 0.04, thick * 1.08 - t.g);
                return float3(lerp(there, thick * 0.62, blurred), lerp(t.b, 0.5, blurred), lerp(t.a, 0.6, blurred));
            }

            // A ship's lane at a place: x — open water, y — ice pressed white
            float2 Lane(float2 xz)
            {
                float2 uv = (xz / _IceLaneRect.z - _IceLaneRect.xy) / _IceLaneRect.w;
                return any(uv <= 0.0) || any(uv >= 1.0) ? 0.0 : SAMPLE_TEXTURE2D_LOD(_IceLaneTex, sampler_LinearClamp, uv, 0).rg;
            }

            // The same at the middle of the picture's floe that is here: a floe is taken or left whole. The two layers of bits lie with uv's axes turned
            float2 WayToMiddle(Texture2D middles, float2 uv)
            {
                return (SAMPLE_TEXTURE2D_LOD(middles, sampler_PointRepeat, uv, 0).rg * 255.0 - 128.0) * (24.0 / 127.0);
            }
            float2 LaneOfFloe(Texture2D middles, float2 uv, float2 scale, float2 xz)
            {
                return Lane(xz + (WayToMiddle(middles, uv) / scale).yx);
            }

            // 0: the floe is under the sea, 1: it floats. Each comes up in its own time
            float Risen(float lane, float shade)
            {
                float own = abs(frac(shade * 3.0) * 2.0 - 1.0);
                return saturate((lerp(0.3, 0.65, own) - lane) / 0.3);
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 xz = i.baseFog.xy;
                float2 tile = xz / _IceSpriteTile, tx = ddx(tile), ty = ddy(tile);
                float thick = IceThick(xz);
                clip(thick - 0.012);
                float sheet = IceMaskDepth(sampler_LinearClamp, i.positionWS.xz);
                clip(ICE_SEA_ENDS - sheet);
                clip(OceanInsideHull(i.positionWS) ? -1.0 : 1.0);

                float dist = distance(_WorldSpaceCameraPos.xz, xz), blurred;

                // a ship's lane: open water at once behind her, its edge the pieces' own, each whole; then they come up in it one
                // by one, dark at first. And white where her sides have crushed and pressed the ice
                float2 laneAt = abs((xz / _IceLaneRect.z - _IceLaneRect.xy) / max(_IceLaneRect.w, 1.0) - 0.5), l = 0.0;
                bool byShip = _IceLaneRect.w > 0.5 && max(laneAt.x, laneAt.y) < 0.5;
                float bitsUp = 1.0;
                if (byShip) l = Lane(xz);

                // more ice between the floes: pieces half their size, and little ones; too small to see far off
                float3 bits = 0.0;
                UNITY_BRANCH
                if (dist < 900.0)
                {
                    bits = Pictured(_IceScatterTex, tile.yx * 5.37 + 0.31, tx.yx * 5.37, ty.yx * 5.37, saturate(thick * 1.7), blurred);
                    bits.x *= 1.0 - blurred;
                    const float2 half_ = float2(2.71, -2.71);
                    float3 pieces = Pictured(_IceScatterTex, tile.yx * half_ + 0.57, tx.yx * half_, ty.yx * half_, saturate(thick * 1.4), blurred);
                    pieces.x *= 1.0 - blurred;
                    UNITY_BRANCH
                    if (byShip)
                    {
                        l = LaneOfFloe(_IceScatterMiddles, tile.yx * half_ + 0.57, half_, xz);
                        bitsUp = Risen(LaneOfFloe(_IceScatterMiddles, tile.yx * 5.37 + 0.31, 5.37, xz).x, bits.y);
                        float up = Risen(l.x, pieces.y);
                        bits.x *= smoothstep(0.0, 0.4, bitsUp);
                        pieces.x *= smoothstep(0.0, 0.4, up);
                        bitsUp = lerp(bitsUp, up, pieces.x);
                    }
                    bits = lerp(bits, pieces, pieces.x);
                    bits.x *= 1.0 - smoothstep(600.0, 900.0, dist);
                }

                // the floes; where they blur, ever larger ones (else the far sea is plain grey). The slabs stand on their
                // own pictures: drawn only where those end
                float3 floe = 0.0;
                UNITY_BRANCH
                if (dist > _IceSlabReach * 0.6)
                {
                    floe = Pictured(_IceSpriteTex, tile, tx, ty, thick, blurred);
                    if (byShip)
                    {
                        // those the ships have pushed: gone from their places, and drawn where they lie now
                        float2 middle = xz + WayToMiddle(_IceSpriteMiddles, tile);
                        int2 cell = (int2)floor(middle / _IcePushRect.z), over;
                        // nor are there any where a large floe lay before a ship moved it
                        floe.x *= any(IcePushed(cell) != 0.0) || IceMaskRestDepth(sampler_LinearClamp, middle) > -1.5 ? 0.0 : 1.0;
                        if (IceOver(xz, over))
                        {
                            float2 at = xz - IcePushed(over), atTile = at / _IceSpriteTile;
                            float own;
                            float3 moved = Pictured(_IceSpriteTex, atTile, tx, ty, IceThick(at), own);
                            if (any((int2)floor((at + WayToMiddle(_IceSpriteMiddles, atTile)) / _IcePushRect.z) != over)) moved.x = 0.0;
                            floe = lerp(floe, moved, moved.x);
                        }
                    }
                    UNITY_BRANCH
                    if (blurred > 0.0)
                    {
                        const float2x2 turn = float2x2(0.8, 0.6, -0.6, 0.8) / 5.3;
                        float2 uv = mul(turn, tile), ux = mul(turn, tx), uy = mul(turn, ty);
                        float most, all_;
                        float3 larger = Pictured(_IceScatterTex, uv, ux, uy, thick, most);
                        float3 largest = Pictured(_IceScatterTex, mul(turn, uv), mul(turn, ux), mul(turn, uy), thick, all_);
                        floe = lerp(floe, lerp(larger, largest, most), blurred);
                    }
                    floe.x *= lerp(1.0, 1.0 - smoothstep(0.0, 0.55, l.x), blurred);     // blurred, no floe is its own: open water in the lane
                    floe.x *= smoothstep(_IceSlabReach * 0.6, _IceSlabReach * 0.8, dist);
                }

                half slush = _SlushCover * smoothstep(0.04, 0.5, thick) * (1.0 - smoothstep(0.0, 0.55, l.x)) * smoothstep(-0.5, -5.0, sheet);   // clear beside a large floe: its foot shows
                half3 albedo = _Slush.rgb;
                const half3 sunk = half3(0.06, 0.20, 0.25);      // ice seen through the sea
                albedo = lerp(albedo, lerp(sunk, lerp(_Dark.rgb, _Light.rgb, bits.y * 0.8) * (1.0 - 0.1 * smoothstep(0.55, 0.95, bits.z)), smoothstep(0.15, 1.0, bitsUp)), bits.x * 0.9);
                albedo = lerp(albedo, lerp(_Dark.rgb, _Light.rgb, floe.y) * (1.0 - 0.1 * smoothstep(0.55, 0.95, floe.z)), floe.x);
                half alpha = max(slush, max(bits.x * 0.97, floe.x));

                half pressed = l.y * smoothstep(0.1, 0.4, thick) * (0.3 + 0.7 * bits.x);
                albedo = lerp(albedo, half3(0.82, 0.87, 0.90) * (0.85 + 0.15 * bits.y), pressed);
                alpha = max(alpha, pressed * 0.92);
                clip(alpha - 0.01);

                // the waves show through, softer: the ice lies on them
                float4 turb;
                float3 n = normalize(lerp(float3(0.0, 1.0, 0.0), OceanNormal(xz, turb), 0.35 * (1.0 - 0.7 * floe.x)));

                SurfaceData sd = (SurfaceData)0;
                sd.albedo = albedo;
                sd.smoothness = 0.12h;      // dull beside the sea: no glitter of the sun
                sd.occlusion = 1.0h;
                sd.alpha = 1.0h;

                InputData d = (InputData)0;
                d.positionWS = i.positionWS;
                d.positionCS = i.positionCS;
                d.normalWS = n;
                d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                d.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                d.fogCoord = InitializeInputDataFog(float4(i.positionWS, 1.0), i.baseFog.z);
                d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                d.bakedGI = SampleSH(n);
                d.shadowMask = half4(1, 1, 1, 1);

                half4 color = TerrainFragmentPBR(d, sd);
                return half4(LandFog(color.rgb, d.viewDirectionWS, d.fogCoord), alpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
