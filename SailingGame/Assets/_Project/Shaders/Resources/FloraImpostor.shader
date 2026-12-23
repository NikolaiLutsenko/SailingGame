// Far plants as impostors (World/FloraImpostors, MECHANICS.md M19.14): one quad per tree, palm or bush, facing the
// camera, drawn in a single procedural call. Each plant was baked from 8 × 8 directions over the upper hemisphere
// (hemi-octahedral grid) into a texture-array slice: colour premultiplied by coverage, and the mesh normal. The quad
// shows the three baked views nearest to the real one, each reprojected onto the view ray (so they line up), blended
// by how near they are. Lit as URP Lit lights the leaf meshes (matte: sun × N·L plus the sky's SH, no reflections),
// so a plant does not change colour when it turns from mesh to impostor.
Shader "Hidden/SailingGame/FloraImpostor"
{
    SubShader
    {
        Tags { "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" "RenderPipeline" = "UniversalPipeline" }
        Cull Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

        StructuredBuffer<float4> _ImpInst;          // per plant two: (base position, scale), (yaw rad, slice, 0, 0)
        float4 _ImpBounds[40];                      // per slice: the mesh's bounding sphere, centre xyz and radius
        float4 _ImpParams;
        float _ImpOneFrom;                          // #295 (FloraImpostors.OneFrameFrom): beyond, m, the one nearest view
        float _ImpDebug;                            // 1: colour unlit, 2: normal (world), 3: N·L (FloraImpostors: -impostorDebug)                          // x: grid (frames a side), y: frame size, px, z: cut-out, w: deepest mip
        TEXTURE2D_ARRAY(_ImpAlbedo); SAMPLER(sampler_ImpAlbedo);
        TEXTURE2D_ARRAY(_ImpNormal);

        float3 RotY(float3 p, float c, float s) { return float3(p.x * c + p.z * s, p.y, -p.x * s + p.z * c); }
        float3 UnrotY(float3 p, float c, float s) { return float3(p.x * c - p.z * s, p.y, p.x * s + p.z * c); }

        float2 HemiOctEncode(float3 d)
        {
            d /= abs(d.x) + abs(d.y) + abs(d.z);
            return float2(d.x + d.z, d.x - d.z) * 0.5 + 0.5;
        }
        float3 HemiOctDecode(float2 uv)
        {
            float2 p = uv * 2.0 - 1.0;
            float x = (p.x + p.y) * 0.5, z = (p.x - p.y) * 0.5;
            return normalize(float3(x, 1.0 - abs(x) - abs(z), z));
        }
        // the baked camera's axes for the view from direction d (FloraImpostors.Basis: the same rule)
        void Basis(float3 d, out float3 r, out float3 u)
        {
            float3 f = -d;
            float3 up0 = abs(d.y) > 0.999 ? float3(0, 0, 1) : float3(0, 1, 0);
            r = normalize(cross(up0, f));
            u = cross(f, r);
        }

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            float4 uv01       : TEXCOORD1;   // the point in frames 0 and 1 (0…1 inside the frame)
            float2 uv2        : TEXCOORD2;
            nointerpolation float4 frame01 : TEXCOORD3;   // frames' grid cells
            nointerpolation float4 frame2w : TEXCOORD4;   // xy frame 2, z slice, w yaw
            nointerpolation float3 weights : TEXCOORD5;
            half fogFactor    : TEXCOORD6;
        };

        Varyings ImpostorVert(uint vid : SV_VertexID, uint iid : SV_InstanceID)
        {
            Varyings o = (Varyings)0;
            const float2 corners[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
            float2 c = corners[vid % 6];
            float4 a = _ImpInst[iid * 2], b = _ImpInst[iid * 2 + 1];
            uint slice = (uint)b.y;
            float4 bd = _ImpBounds[slice];
            float cy = cos(b.x), sy = sin(b.x), s = a.w;
            float3 C = a.xyz + RotY(bd.xyz, cy, sy) * s;
            float R = bd.w * s;

            float3 V = normalize(_WorldSpaceCameraPos - C);
            float3 r, u;
            Basis(V, r, u);

            // the view in the plant's own frame; from below, the horizon's views
            float3 dl = UnrotY(V, cy, sy);
            dl.y = max(dl.y, 0.0);
            dl = normalize(dl + float3(0, 1e-4, 0));

            float N1 = _ImpParams.x - 1.0;
            float2 g = HemiOctEncode(dl) * N1;
            float2 g0 = min(floor(g), N1 - 1.0), f = g - g0;
            float2 fA, fB, fC; float3 w;
            if (f.x + f.y < 1.0) { fA = g0; fB = g0 + float2(1, 0); fC = g0 + float2(0, 1); w = float3(1.0 - f.x - f.y, f.x, f.y); }
            else { fA = g0 + float2(1, 1); fB = g0 + float2(1, 0); fC = g0 + float2(0, 1); w = float3(f.x + f.y - 1.0, 1.0 - f.y, 1.0 - f.x); }
            // #295: far away the one nearest view only (its weight the largest), in place of the three blended
            [branch] if (distance(C, _WorldSpaceCameraPos) > _ImpOneFrom)
            {
                fA = w.x >= w.y && w.x >= w.z ? fA : (w.y >= w.z ? fB : fC);
                w = float3(1, 0, 0);
            }

            float3 P = C + (r * c.x + u * c.y) * R;
            float3 Q = UnrotY(P - C, cy, sy) / s;   // the vertex, plant space, from the centre

            float2 uvk[3];
            float2 fr[3] = { fA, fB, fC };
            [unroll] for (int k = 0; k < 3; k++)
            {
                float3 dk = HemiOctDecode(fr[k] / N1), rk, uk;
                Basis(dk, rk, uk);
                // where the view ray through this vertex crosses the baked view's plane (through the centre)
                float t = dot(Q, dk) / max(dot(dl, dk), 0.1);
                float3 Q2 = Q - dl * t;
                uvk[k] = float2(dot(Q2, rk), dot(Q2, uk)) / (2.0 * bd.w) + 0.5;
            }
            o.uv01 = float4(uvk[0], uvk[1]);
            o.uv2 = uvk[2];
            o.frame01 = float4(fA, fB);
            o.frame2w = float4(fC, slice, b.x);
            o.weights = w;

            // depth: the quad through the centre would sink into a slope; its depth is taken nearer the camera
            float4 cs = TransformWorldToHClip(P);
            float4 csNear = TransformWorldToHClip(P + V * R * 0.6);
            o.positionCS = float4(cs.xy, csNear.z / csNear.w * cs.w, cs.w);
            o.positionWS = P;
            o.fogFactor = ComputeFogFactor(cs.z);
            return o;
        }

        // the three views blended: colour (premultiplied) and normal (plant space), coverage in a. #295: the colour first
        // and the cut-out right after it — the normals are read only for the pixels kept (half the samples of a pixel
        // that is thrown away, and most of a far wood's quad is)
        void ImpostorSample(Varyings i, out half3 albedo, out half alpha, out float3 nOS)
        {
            float N = _ImpParams.x;
            float slice = i.frame2w.z;
            // one mip for all three, from the frame's own scale on screen; never so deep the frames run together
            float2 dx = ddx(i.uv01.xy), dy = ddy(i.uv01.xy);
            float lod = clamp(0.5 * log2(max(dot(dx, dx), dot(dy, dy)) * _ImpParams.y * _ImpParams.y), 0.0, _ImpParams.w);
            float2 fr[3] = { i.frame01.xy, i.frame01.zw, i.frame2w.xy };
            float2 uv[3] = { i.uv01.xy, i.uv01.zw, i.uv2 };
            float wk[3] = { i.weights.x, i.weights.y, i.weights.z };
            half4 acc = 0; float3 nacc = 0;
            float2 auv[3];
            bool use[3];
            [unroll] for (int k = 0; k < 3; k++)
            {
                float2 q = uv[k];
                use[k] = !(wk[k] < 1e-3 || any(q < 0.0) || any(q > 1.0));
                auv[k] = (fr[k] + q) / N;
                [branch] if (use[k]) acc += SAMPLE_TEXTURE2D_ARRAY_LOD(_ImpAlbedo, sampler_ImpAlbedo, auv[k], slice, lod) * (half)wk[k];
            }
            alpha = acc.a;
            clip(alpha - _ImpParams.z);
            [unroll] for (int k2 = 0; k2 < 3; k2++)
                [branch] if (use[k2]) nacc += (SAMPLE_TEXTURE2D_ARRAY_LOD(_ImpNormal, sampler_ImpAlbedo, auv[k2], slice, lod).agr - 128.0 / 255.0) * wk[k2];
            albedo = SRGBToLinear(acc.rgb / max(acc.a, 1e-3h));   // stored gamma-encoded (FloraImpostorCapture)
            nOS = normalize(nacc + float3(0.0, 1e-4, 0.0));   // x in alpha, y in g, z in r; the empty background is the middle grey, a zero normal (FloraImpostors.Bake)
        }

        // #295: the coverage alone (the depth prepass): the same views, weights and mip as ImpostorSample, so the same
        // pixels are kept
        half ImpostorAlpha(Varyings i)
        {
            float N = _ImpParams.x;
            float slice = i.frame2w.z;
            float2 dx = ddx(i.uv01.xy), dy = ddy(i.uv01.xy);
            float lod = clamp(0.5 * log2(max(dot(dx, dx), dot(dy, dy)) * _ImpParams.y * _ImpParams.y), 0.0, _ImpParams.w);
            float2 fr[3] = { i.frame01.xy, i.frame01.zw, i.frame2w.xy };
            float2 uv[3] = { i.uv01.xy, i.uv01.zw, i.uv2 };
            float wk[3] = { i.weights.x, i.weights.y, i.weights.z };
            half a = 0;
            [unroll] for (int k = 0; k < 3; k++)
            {
                float2 q = uv[k];
                [branch] if (!(wk[k] < 1e-3 || any(q < 0.0) || any(q > 1.0)))
                    a += SAMPLE_TEXTURE2D_ARRAY_LOD(_ImpAlbedo, sampler_ImpAlbedo, (fr[k] + q) / N, slice, lod).a * (half)wk[k];
            }
            return a;
        }
        ENDHLSL

        // #295 (Horizon Zero Dawn's foliage, the terrain's own prepass #116): the impostors' depth first, into the camera's
        // own depth before the opaques (Core/TerrainPrepass draws every "TerrainPrepass" pass there, MSAA or not), one
        // texture read a pixel. The lit pass then shades only the plant seen at a pixel — in a dense wood the quads lie
        // over one another, and each was shaded in turn. Pushed back a hair (Offset), as the terrain's, so the lit pass's
        // own depth is never behind it. (#295's first try leaned on SSAO's depth-normals prepass instead: with MSAA that
        // fills its own texture, not the camera's depth — the pale blocks on the ridges)
        Pass
        {
            Name "TerrainPrepass"
            Tags { "LightMode" = "TerrainPrepass" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Offset 1, 1

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ImpostorVert
            #pragma fragment fragPre
            half4 fragPre(Varyings i) : SV_Target
            {
                clip(ImpostorAlpha(i) - _ImpParams.z);
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            // (#295 tried ZWrite Off here, counting on the depth-normals prepass: with MSAA and no depth priming that prepass
            // fills its own texture, not this pass's depth buffer — the clouds and the haze drawn later covered the far trees
            // on the ridges, pale blocks against the sky; the user's photo 2026-12-21 19-10-01. The depth is written)

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ImpostorVert
            #pragma fragment frag
            // #295: the sun's shadows (a mountain's shade lies on the far wood too: lit, it stood out bright in it)
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../WeatherFog.hlsl"
            float4 _FoliageParams;   // IslandFlora.FoliageParams (x: the sun through the leaves)

            half4 frag(Varyings i) : SV_Target
            {
                half3 albedo; half alpha; float3 nOS;
                ImpostorSample(i, albedo, alpha, nOS);
                clip(alpha - _ImpParams.z);
                float yaw = i.frame2w.w;
                half3 n = (half3)RotY(nOS, cos(yaw), sin(yaw));
                // as URP Lit lights the leaves (IslandArtBuilder: matte, no reflections, no highlights): the diffuse
                // share of a dielectric (0.96) under the sun and the sky; beyond the shadow distance, no shadow
                // #295: the shadow map at the plant (the quad's point; impostors cast none themselves, so no acne), faded
                // out toward the shadow distance as URP fades it on the meshes
                Light sun = GetMainLight(TransformWorldToShadowCoord(i.positionWS), i.positionWS, half4(1, 1, 1, 1));
                half3 diffuse = albedo * 0.96h;
                // (no sun.distanceAttenuation: it comes from the per-object unity_LightData, which a procedural draw never gets —
                // it read 0 and the impostors were lit by the sky alone, ≈ 3 × darker than the meshes)
                // #295: the clouds' shadow and the sun through the leaves, as FloraFoliage.shader lights the meshes nearer
                // (the crown's own shade is baked into the atlas: FloraImpostorCapture × the vertex shade)
                half cloud = CloudShadow(i.positionWS);
                half3 sunC = sun.color * CloudGapTint(cloud);
                half onSun = min(sun.shadowAttenuation, cloud);
                half3 col = diffuse * (sunC * (saturate(dot(n, sun.direction)) * onSun) + SampleSH(n));
                half toSun = saturate(dot(-GetWorldSpaceNormalizeViewDir(i.positionWS), sun.direction));
                half through = (half)_FoliageParams.x * (toSun * toSun * toSun * toSun * 0.8h + 0.05h * saturate(-dot(n, sun.direction)));
                col += diffuse * sunC * half3(1.0h, 1.05h, 0.55h) * (through * onSun * 0.65h);
                if (_ImpDebug > 0.5) return half4(_ImpDebug < 1.5 ? albedo : _ImpDebug < 2.5 ? n * 0.5h + 0.5h : saturate(dot(n, sun.direction)).xxx, 1.0h);
                col = LandFog(LandVapour(col, i.positionWS), GetWorldSpaceNormalizeViewDir(i.positionWS), InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogFactor));   // M19.18: the land's haze, as the terrain under it
                return half4(col, 1.0h);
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
            #pragma vertex ImpostorVert
            #pragma fragment fragDepth
            half fragDepth(Varyings i) : SV_Target
            {
                half3 albedo; half alpha; float3 nOS;
                ImpostorSample(i, albedo, alpha, nOS);
                clip(alpha - _ImpParams.z);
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
            #pragma vertex ImpostorVert
            #pragma fragment fragDN
            half4 fragDN(Varyings i) : SV_Target
            {
                half3 albedo; half alpha; float3 nOS;
                ImpostorSample(i, albedo, alpha, nOS);
                clip(alpha - _ImpParams.z);
                float yaw = i.frame2w.w;
                return half4(normalize(RotY(nOS, cos(yaw), sin(yaw))), 0.0h);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
