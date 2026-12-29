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
        #include "FloraWind.hlsl"

        StructuredBuffer<uint> _ImpRect;            // #351 (FloraBounds.compute): per slice and view five: x least, greatest, y least, greatest, count
        StructuredBuffer<float4> _ImpInst;          // per plant two: (base position, scale), (yaw rad, slice, coverage, wind flex)
        float4 _ImpBounds[40];                      // per slice: the mesh's bounding sphere, centre xyz and radius
        float4 _ImpTint[40];   // FloraImpostors.Tint, MaxSlices
        float4 _ImpParams;
        float _ImpOneFrom;                          // #295 (FloraImpostors.OneFrameFrom): beyond, m, the one nearest view
        int _ImpFirst;          // World/FarBranches: the first of its places
        float4 _ImpFar;         // xyz: what they are counted from, w how far a slope may turn to the eye (a cosine) and still have them; all 0 for the plants of the terrain
        float _ImpGrow;
        float4 _FarHole, _FarHoleWas;   // FarIslands.hlsl
        float4 _WoodsFar;   // IslandGround.hlsl: zw the ship
        float4 _WoodsSwap;   // IslandFlora: x the trees' end, m from the ship, y 1 / the way they go over, z the trees' strip past the terrain's edge, m
        float _ImpDebug;                            // 1: colour unlit, 2: normal (world), 3: N·L (FloraImpostors: -impostorDebug)                          // x: grid (frames a side), y: frame size, px, z: cut-out, w: deepest mip
        TEXTURE2D_ARRAY(_ImpAlbedo); SAMPLER(sampler_ImpAlbedo);
        TEXTURE2D_ARRAY(_ImpNormal);

    // #333 (the user: "the shadow gone — the crown darker, in one action"): one share by distance (IslandFlora.PushTone:
    // x from, y 1 / width, z how much of the sun a crown loses instead, w the ground under it) — the plants' shadows dissolve
    // out of the shadow map by it, and the crowns, and the ground (IslandTerrain.shader), darken by the same
    float4 _FloraShade;
    half FloraShadowGone(float3 at) { return (half)smoothstep(0.0, 1.0, saturate((distance(at, _WorldSpaceCameraPos) - _FloraShade.x) * _FloraShade.y)); }
    float _ImpForest;   // #355: how much of the forest's shade on the low parts of a plant (FloraFoliage.shader: the same rule)
    float4 _FoliageParams;   // IslandFlora.FoliageParams (x: the sun through the leaves)
    TEXTURE2D(_IslandAOTex); SAMPLER(sampler_IslandAOTex);
    float _WoodsThin;   // IslandGround.hlsl
    float4 _IslandAOParams;
    float4 _IslandMapOrigin;
    half ForestCover(float2 foot)
    {
        if (_IslandAOParams.x <= 0.0) return 0.0h;
        return SAMPLE_TEXTURE2D_LOD(_IslandAOTex, sampler_IslandAOTex, (foot - _IslandMapOrigin.xz) * _IslandAOParams.x, 0).b * (1.0h - (half)_WoodsThin);
    }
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
    half2 FloraFade(float3 foot, float size)
    {
        float2 d = distance(foot, _WorldSpaceCameraPos) / clamp(size, 1.0, lerp(_FloraReach.yy, _FloraReach.xx, step(_FloraFade.xz, _FloraReach.zz)));   // a bigger tree changes further off (IslandFlora.Gather: the same)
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

        // #351: the quad no wider than the plant. The views' boxes in the quad's own plane (r, u: its axes in the plant's space,
        // units of the radius; dl: the view ray): a point c of the quad falls in view k at M c, so a box of the view is at most
        // |M⁻¹| × the box here. The quad's points keep their places in the views, only the empty rim is not drawn
        void Widen(inout float2 lo, inout float2 hi, float2 view, uint slice, float3 r, float3 u, float3 dl, float pad)
        {
            uint k = (slice * 64u + (uint)view.y * (uint)_ImpParams.x + (uint)view.x) * 5u;
            float4 box = float4(_ImpRect[k], _ImpRect[k + 2u], _ImpRect[k + 1u] + 1u, _ImpRect[k + 3u] + 1u) / _ImpParams.y * 2.0 - 1.0;
            if (box.z <= box.x || box.w <= box.y) return;   // nothing in the view
            box = clamp(box + float4(-pad, -pad, pad, pad), -1.0, 1.0);
            float3 dk = HemiOctDecode(view / (_ImpParams.x - 1.0)), rk, uk;
            Basis(dk, rk, uk);
            float along = 1.0 / max(dot(dl, dk), 0.1);
            float3 a = r - dl * (dot(r, dk) * along), b = u - dl * (dot(u, dk) * along);
            float2x2 M = float2x2(dot(a, rk), dot(b, rk), dot(a, uk), dot(b, uk));
            float det = M._m00 * M._m11 - M._m01 * M._m10;
            if (abs(det) < 0.2) { lo = -1.0; hi = 1.0; return; }
            float2x2 inv = float2x2(M._m11, -M._m01, -M._m10, M._m00) / det;
            float2 mid = mul(inv, (box.xy + box.zw) * 0.5), half2_ = mul(abs(inv), (box.zw - box.xy) * 0.5);
            lo = min(lo, mid - half2_);
            hi = max(hi, mid + half2_);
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
            nointerpolation half cover : TEXCOORD9;   // the forest round the plant
            half fogFactor    : TEXCOORD6;
            nointerpolation half2 fade : TEXCOORD7;
            nointerpolation float3 tufts : TEXCOORD12;
            float4 crown      : TEXCOORD8;   // xy across the quad, −1…1; z height in the plant; w how much higher the crown's near side is
        };

        // sun: seen from the sun (toSun), for the shadow map; else from the camera
        Varyings Impostor(uint vid, uint iid, bool sun, float3 toSun)
        {
            Varyings o = (Varyings)0;
            const float2 corners[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
            float2 c = corners[vid % 6];
            iid += (uint)_ImpFirst;
            float4 a = _ImpInst[iid * 2], b = _ImpInst[iid * 2 + 1];
            [branch] if (_ImpFar.w > 0.0)
            {
                // a branch on a far island (#358): its foot under the woods' top, the Earth's curve as the model's
                a.xyz += _ImpFar.xyz;
                a.w *= _ImpGrow;
                float2 off = a.xz - _WorldSpaceCameraPos.xz, rim = abs(a.xz - _FarHole.xy);
                a.y -= 0.45 * a.w + dot(off, off) / 12720000.0;
                // only on the edge a slope is seen by, where they stand out (the user: cheaper; the rest is the woods' picture with its grain)
                float3 lean = float3(b.y, 0, b.w);   // FarBranches: the slope's normal; b.x the slice and the yaw
                lean.y = sqrt(saturate(1.0 - dot(lean, lean)));
                float turned = dot(lean, normalize(_WorldSpaceCameraPos - a.xyz));
                float edge = smoothstep(-0.25, -0.1, turned) * (1.0 - smoothstep(_ImpFar.w, _ImpFar.w + 0.1, turned));
                [branch] if (edge <= 0.0) { o.positionCS = float4(2, 2, 2, 1); return o; }
                b.y = floor(b.x / 8.0); b.x -= b.y * 8.0; b.w = 0.0;
                // the share of the patches with trees here, by the ship's distance and past the terrain's edge; the branch has what
                // the trees leave of its patch (IslandFlora.SwapDice, SwapTrees: the same rule), b.z the patch's dice
                float way = distance(a.xz, _WoodsFar.zw);
                float trees = saturate((_WoodsSwap.x - way) * _WoodsSwap.y) * saturate((_WoodsSwap.z - max(rim.x, rim.y) + _FarHole.z) / 500.0);
                b.z = min(1.0 - saturate((1.25 * trees - b.z) * 4.0), saturate((20000.0 - 5000.0 * b.z - way) / 500.0));
                b.z = min(b.z, edge);
                if (b.z <= 0.0) { o.positionCS = float4(2, 2, 2, 1); return o; }
            }
            uint slice = (uint)b.y;
            float4 bd = _ImpBounds[slice];
            float cy = cos(b.x), sy = sin(b.x), s = a.w;
            float3 C = a.xyz + RotY(bd.xyz, cy, sy) * s;
            float R = bd.w * s;

            float3 V = sun ? toSun : normalize(_WorldSpaceCameraPos - C);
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
            [branch] if (sun || distance(C, _WorldSpaceCameraPos) > _ImpOneFrom)
            {
                fA = w.x >= w.y && w.x >= w.z ? fA : (w.y >= w.z ? fB : fC);
                w = float3(1, 0, 0);
            }

            float3 ro = UnrotY(r, cy, sy), uo = UnrotY(u, cy, sy);
            // a texel of the mip the pixel shader reads, all round: the mips spread the crown's edge
            float px = R * abs(UNITY_MATRIX_P._m11) * _ScreenParams.y / max(distance(C, _WorldSpaceCameraPos), 0.1);
            float mip = sun ? _ImpParams.w : clamp(ceil(log2(_ImpParams.y / max(px, 1.0))), 0.0, _ImpParams.w);
            float pad = 2.0 * (exp2(mip) + 1.0) / _ImpParams.y;
            float2 lo = 1.0, hi = -1.0;
            if (w.x > 1e-3) Widen(lo, hi, fA, slice, ro, uo, dl, pad);
            if (w.y > 1e-3) Widen(lo, hi, fB, slice, ro, uo, dl, pad);
            if (w.z > 1e-3) Widen(lo, hi, fC, slice, ro, uo, dl, pad);
            lo = max(lo, -1.0); hi = min(hi, 1.0);
            if (any(hi <= lo)) { o.positionCS = float4(2, 2, 2, 1); return o; }
            c = lerp(lo, hi, c * 0.5 + 0.5);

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
            o.fade = FloraFade(a.xyz, a.w);
            o.tufts = FloraTufts(a.xyz, a.w);
            o.fade.x = min(o.fade.x, (half)b.z);   // the thinning far away (IslandFlora.FarKeep)
            float top = max(2.0 * bd.y * s, 0.1);   // the box stands on the foot: its centre is half the height
            [branch] if (_FloraWindState.y > 0.0)
            {
                // Shear the already trimmed quad with its UVs. An affine transform keeps its two triangles
                // coplanar and the top matches the displacement of the mesh.
                float2 lean = FloraWindLean(a.xz, b.w) * FloraWindBend(top);
                P.xz += lean * (P.y - a.y);
            }
            if (sun)
            {
                // a little behind the crown's middle as the sun sees it: the sunny half is lit, the far half lies in its own shade
                o.fade = half2(b.z, FloraShadowGone(a.xyz));
                if (o.fade.y >= 1.0h) { o.positionCS = float4(2, 2, 2, 1); return o; }   // no shadow left: nothing drawn
                o.positionCS = TransformWorldToHClip(P - V * R * 0.1);
            #if UNITY_REVERSED_Z
                o.positionCS.z = min(o.positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                o.positionCS.z = max(o.positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                return o;
            }

            // One camera depth per tree keeps overlapping crowns in a stable order while their quads sway.
            // Keep the forward bias of the old depth so the billboard stands clear of the slope.
            float4 cs = TransformWorldToHClip(P);
            float4 csNear = TransformWorldToHClip(C + V * R * 0.6);
            o.positionCS = float4(cs.xy, csNear.z / csNear.w * cs.w, cs.w);
#if UNITY_REVERSED_Z
            // the old model melts there over the land that has just come, drawn 2 % nearer (FarIsland.shader): as much nearer, or it hid the wood (#358)
            [branch] if (_FarHoleWas.w > 0.0)
            {
                float2 rimNow = abs(a.xz - _FarHole.xy), rimWas = abs(a.xz - _FarHoleWas.xy);
                if (max(rimNow.x, rimNow.y) < _FarHole.z && max(rimWas.x, rimWas.y) > _FarHoleWas.z - 60.0) o.positionCS.z *= 1.02;
            }
#endif
            o.positionWS = P;
            o.crown = float4(c, (P.y - a.y) / top, V.y * R * 0.6 / top);
            o.cover = ForestCover(a.xz);
            o.fogFactor = ComputeFogFactor(cs.z);
            return o;
        }

        Varyings ImpostorVert(uint vid : SV_VertexID, uint iid : SV_InstanceID) { return Impostor(vid, iid, false, 0); }

        // the three views blended: colour (premultiplied) and normal (plant space), coverage in a. #295: the colour first
        // and the cut-out right after it — the normals are read only for the pixels kept (half the samples of a pixel
        // that is thrown away, and most of a far wood's quad is)
        void ImpostorSample(Varyings i, out half3 albedo, out half alpha, out float3 nOS, out half shade)
        {
            FloraDissolve(i.fade, i.positionCS.xy, i.tufts);
            float N = _ImpParams.x;
            float slice = i.frame2w.z;
            // one mip for all three, from the frame's own scale on screen; never so deep the frames run together
            float2 dx = ddx(i.uv01.xy), dy = ddy(i.uv01.xy);
            float lod = clamp(0.5 * log2(max(dot(dx, dx), dot(dy, dy)) * _ImpParams.y * _ImpParams.y), 0.0, _ImpParams.w);
            float2 fr[3] = { i.frame01.xy, i.frame01.zw, i.frame2w.xy };
            float2 uv[3] = { i.uv01.xy, i.uv01.zw, i.uv2 };
            float wk[3] = { i.weights.x, i.weights.y, i.weights.z };
            half4 acc = 0; float4 nacc = 0;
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
                [branch] if (use[k2]) nacc += (SAMPLE_TEXTURE2D_ARRAY_LOD(_ImpNormal, sampler_ImpAlbedo, auv[k2], slice, lod).agrb - float4(128.0, 128.0, 128.0, 0.0) / 255.0) * wk[k2];
            albedo = FloraTone(SRGBToLinear(acc.rgb / max(acc.a, 1e-3h)));   // stored gamma-encoded (FloraImpostorCapture)
            shade = max((half)saturate(nacc.w / max(acc.a, 0.3h)), 0.2h);
            albedo *= FloraDepth(shade) * (half3)_ImpTint[(uint)slice].rgb;   // the crown's own shade, premultiplied (FloraImpostorCapture: b)
            nOS = normalize(nacc.xyz + float3(0.0, 1e-4, 0.0));   // x in alpha, y in g, z in r; the empty background is the middle grey, a zero normal (FloraImpostors.Bake)
        }

        // #295: the coverage alone (the depth prepass): the same views, weights and mip as ImpostorSample, so the same
        // pixels are kept
        half ImpostorAlpha(Varyings i)
        {
            FloraDissolve(i.fade, i.positionCS.xy, i.tufts);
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
            half4 frag(Varyings i) : SV_Target
            {
                half3 albedo; half alpha, shade; float3 nOS;
                ImpostorSample(i, albedo, alpha, nOS, shade);
                clip(alpha - _ImpParams.z);
                float yaw = i.frame2w.w;
                half3 n = (half3)RotY(nOS, cos(yaw), sin(yaw));
                // as URP Lit lights the leaves (IslandArtBuilder: matte, no reflections, no highlights): the diffuse
                // share of a dielectric (0.96) under the sun and the sky; beyond the shadow distance, no shadow
                // #295: the shadow map at the plant (the quad's point; impostors cast none themselves, so no acne), faded
                // out toward the shadow distance as URP fades it on the meshes
                // #351: past the plants' own shadows (157 m) the map holds only the ships' and the stones' - the hills' shade is
                // LandShade: no soft read of it on every pixel of the far wood
                Light sun;
                [branch] if (_LandShadeInfo.x > 0.5) { sun = GetMainLight(); sun.shadowAttenuation = 1.0h; }
                else sun = GetMainLight(TransformWorldToShadowCoord(i.positionWS), i.positionWS, half4(1, 1, 1, 1));
                sun.shadowAttenuation = min(sun.shadowAttenuation, LandShade(i.positionWS));
                half height = (half)saturate(i.crown.z + i.crown.w * sqrt(saturate(1.0 - dot(i.crown.xy, i.crown.xy))));
                half low = 1.0h - height;
                half forest = 1.0h - (half)(_ImpForest * _FoliageParams.y) * saturate(i.cover * 1.5h) * low * low;
                half wood = 1.0h - (half)_ImpForest * smoothstep(0.1h, 0.75h, i.cover) * (half)_FloraShade.w * saturate(1.3h - 2.0h * height);
                albedo *= FloraDepth(shade * forest) / FloraDepth(shade);
                half3 diffuse = albedo * (0.96h * FloraTops(height, FloraShadowGone(i.positionWS)));
                // (no sun.distanceAttenuation: it comes from the per-object unity_LightData, which a procedural draw never gets —
                // it read 0 and the impostors were lit by the sky alone, ≈ 3 × darker than the meshes)
                // #295: the clouds' shadow and the sun through the leaves, as FloraFoliage.shader lights the meshes nearer
                // (the crown's own shade is baked into the atlas: FloraImpostorCapture × the vertex shade)
                half cloud = CloudShadow(i.positionWS);
                half3 sunC = sun.color * CloudGapTint(cloud);
                // the colour holds the crown's whole shade; the sun takes only a part of it on a mesh's leaves (z): the same here,
                // or the flat trees are darker and harder than the solid ones beside them
                half sunShade = wood * lerp(1.0h, shade * forest, (half)_FoliageParams.z) / shade;
                half onSun = sunShade * FloraSunLeft(i.positionWS) * min(sun.shadowAttenuation, cloud);
                half3 col = diffuse * (sunC * (saturate(dot(n, sun.direction)) * onSun) + SampleSH(n) * ((half)_LeafSky * forest));
                half toSun = saturate(dot(-GetWorldSpaceNormalizeViewDir(i.positionWS), sun.direction));
                half through = (half)_FoliageParams.x * (toSun * toSun * toSun * toSun * 0.8h + 0.05h * saturate(-dot(n, sun.direction)));
                col += diffuse * sunC * half3(1.0h, 1.05h, 0.55h) * (through * onSun * (0.3h + 0.7h * shade * forest));
                if (_ImpDebug > 0.5) return half4(_ImpDebug < 1.5 ? albedo : _ImpDebug < 2.5 ? n * 0.5h + 0.5h : saturate(dot(n, sun.direction)).xxx, 1.0h);
                col = LandFog(LandVapour(col, i.positionWS), GetWorldSpaceNormalizeViewDir(i.positionWS), InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogFactor));   // M19.18: the land's haze, as the terrain under it
                // never a NaN or a blinding value into the MSAA resolve and the bloom (as SailCanvas, Splinter)
                col = any(isnan(col)) || any(isinf(col)) ? half3(0, 0, 0) : clamp(col, 0.0h, 16.0h);
                return half4(col, 1.0h);
            }
            ENDHLSL
        }

        // #333: the far plants' shadows: the picture of the plant from the sun's side, one quad
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On ZTest LEqual ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertSun
            #pragma fragment fragSun
            float3 _LightDirection;
            // #351: one view of the plant, so one point and one read a texel
            struct SunVaryings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; nointerpolation float3 view : TEXCOORD1; nointerpolation half2 fade : TEXCOORD2; };
            SunVaryings vertSun(uint vid : SV_VertexID, uint iid : SV_InstanceID)
            {
                Varyings v = Impostor(vid, iid, true, _LightDirection);
                SunVaryings o;
                o.positionCS = v.positionCS;
                o.uv = v.uv01.xy;
                o.view = float3(v.frame01.xy, v.frame2w.z);
                o.fade = v.fade;
                return o;
            }
            half4 fragSun(SunVaryings i) : SV_Target
            {
                FloraDither(i.fade, i.positionCS.xy);
                float2 dx = ddx(i.uv), dy = ddy(i.uv);
                float lod = clamp(0.5 * log2(max(dot(dx, dx), dot(dy, dy)) * _ImpParams.y * _ImpParams.y), 0.0, _ImpParams.w);
                half a = SAMPLE_TEXTURE2D_ARRAY_LOD(_ImpAlbedo, sampler_ImpAlbedo, (i.view.xy + saturate(i.uv)) / _ImpParams.x, i.view.z, lod).a;
                clip(any(i.uv != saturate(i.uv)) ? -1.0 : a - _ImpParams.z);
                return 0;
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
                half3 albedo; half alpha, shade; float3 nOS;
                ImpostorSample(i, albedo, alpha, nOS, shade);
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
                // #351: the depth is what the haze, the smoke and the sea read; the normals only the SSAO, and it ends at 100 m,
                // before the first impostor (140 m)
                clip(ImpostorAlpha(i) - _ImpParams.z);
                return half4(0.0h, 1.0h, 0.0h, 0.0h);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
