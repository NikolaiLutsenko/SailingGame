// A model of an island (or a part of it) past the terrain's edge (World/FarIslands, MECHANICS.md M22.10): coarse ground, its
// cover in the vertices; the woods are the game's plants photographed from above (World/FarWoods) and lit as their impostors, the rock, grass and sand
// the terrain's own layers. What the terrain shows (_FarHole) and what is under the sea is cut away.
// In the depth texture: the sun's shafts and the rain end at it, else they lay on it whole as on the bare sky.
Shader "Hidden/SailingGame/FarIsland"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+20" "RenderType" = "Opaque" }
        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "../WeatherFog.hlsl"
        #include "../FarIslands.hlsl"

        SAMPLER(sampler_FarWoods);
        #define WOODS_SAMPLER sampler_FarWoods
        #include "../WoodsFromAbove.hlsl"
        #include "../FloraDissolve.hlsl"
        float4 _GladeTint;   // as IslandTerrain
        float _FarWoodsShare;                                         // of the thick tile's trees where the woods stand as usual
        float _GroundTone, _GrassDull;
        TEXTURE2D_ARRAY(_IslandAlbedoArr); SAMPLER(sampler_IslandAlbedoArr);
        float4 _IslandLayerST[16], _IslandLayerTint[16], _IslandLayerAlt[16], _IslandAltTint[16];
        float4 _FarLayers;   // the terrain's layers of the island's rock and sand

        // the near rocks' colours (RockSkin.shader; RockSkin.Paint, Lay)
        TEXTURE2D(_RockFar); SAMPLER(sampler_RockFar);
        float4 _RockTint, _RockTurn, _RockSides, _RockTop, _RockLook;
        float4 _FarRockLook;   // by the near rocks: x: how much their faces turn, y: how shut in they are; z: how much of the sun a speck loses, w: the specks' part

        // The near rocks are steep blocks, the model's are gentle mounds: the low sun missed them, at dawn they were a third darker (#358).
        // x: × the up of the way a rock looks, y: how much it turns to the eye, z: × its light, w: how bright its brightest specks are
        float4 _FarRockFace;
        // The rock between the trees (WoodsGrain): where the slope is steep, 1 − its up from x to y, or by the bare rock (w: how far from it); z: on
        // the gentle ground. A low wooded island of red sandstone was speckled all over
        float4 _FarRockIn;
        float4 _FarShade;   // z: how dark the hollows are, a power
        float3 RockFace(float3 n, float3 V) { return normalize(float3(n.x, n.y * _FarRockFace.x, n.z) + _FarRockFace.y * float3(V.x, 0.0, V.z)); }

        struct A { float3 pos : POSITION; float3 n : NORMAL; half4 cover : COLOR; float3 wet : TEXCOORD0; };
        // centroid: with MSAA a small triangle's values were taken outside of it — sand over 1, bright blinking squares (2026-12-23)
        struct V2F { float4 pos : SV_POSITION; centroid float3 at : TEXCOORD0; centroid float3 n : TEXCOORD1; centroid half4 cover : TEXCOORD2; centroid half2 wet : TEXCOORD3; centroid float under : TEXCOORD4; };

        #define FAR_RISE float3(40000.0, 48000.0, 1200.0)   // m: whole nearer than x, all under past y, by z

        V2F Vert(A v)
        {
            V2F o;
            o.at = TransformObjectToWorld(v.pos);
            // at the terrain's edge down to its ground (the woods' height off), and on under it: no gap to look into
            float past = PastRim(o.at.xz, _FarHole);
            // the window over the world has just moved (_FarHoleWas): whole on both the old land and the new till it has melted
            float before = _FarHoleWas.w > 0.0 ? PastRim(o.at.xz, _FarHoleWas) : past;
            past = max(past, before);
            [branch] if (_LandGoes.w > 0.0)   // and before it moves, on the land that goes
            {
                float next = max(past, PastRim(o.at.xz, _LandGoes));
                past = past < 0.0 ? next : lerp(past, next, _LandGoes.w);
            }
            if (_FarFlip < 0.5) o.at.y -= 9.0 * (1.0 - max(v.cover.r, max(v.cover.g, v.cover.b))) * saturate(1.0 - past / 100.0) + 0.3 * clamp(-past, 0.0, 100.0);
            float2 off = o.at.xz - _WorldSpaceCameraPos.xz;
            float drop = dot(off, off) / (2.0 * 6360000.0);   // the Earth's curve
            // from afar the whole island rises out of the sea, by the way to its middle (FarLand.Reach)
            float rise = saturate((distance(float2(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m23), _WorldSpaceCameraPos.xz) - FAR_RISE.x) / (FAR_RISE.y - FAR_RISE.x));
            drop += FAR_RISE.z * rise * rise;
            o.at.y -= drop;
            // how far under the water it is still drawn: a little, or a pale strip shows along the shore; no more than the land
            // round here stands over it — of an island under the horizon there was a mirror and no island (#320)
            o.under = clamp(v.wet.y - drop, 0.0, 0.002 * length(off));
            o.n = v.n;
            o.cover = v.cover;
            o.wet = (half2)v.wet.xz;
            o.pos = TransformWorldToHClip(_FarFlip > 0.5 ? float3(o.at.x, -o.at.y, o.at.z) : o.at);
            o.pos.z = FarDepth(o.pos.z, o.pos.w);
            return o;
        }

        float _FarSwap;   // by the renderer (FarIslands.Swap): this model comes in place of another one of its island, 0 … 1, or goes, 0 … −1; 0: neither

        // Where it dissolves first, 0 ... 1: by uneven patches a crown wide, not a grid of pixels (the user, 2026-12-30). Counted by the direction
        // from the eye, about the island's middle: the same for its old model and its new one (no hole between the two), and a turn of the
        // camera does not move them
        float Patches(float3 at)
        {
            float3 to = at - _WorldSpaceCameraPos;
            float2 middle = float2(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m23) - _WorldSpaceCameraPos.xz;
            float way = max(length(middle), 500.0), pixel = 2.0 / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y);
            float side = atan2(to.x * middle.y - to.z * middle.x, dot(to.xz, middle));
            float2 q = float2(side, to.y / max(length(to.xz), 1.0)) * min(way / 15.0, 0.4 / pixel) + 4096.0;
            float n = 0.65 * FloraTuft(q) + 0.35 * FloraTuft(float2(q.x + q.y, q.y - q.x) * 1.7 + 19.0);
            return clamp((n - 0.5) * 1.5 + 0.5, 0.01, 0.99);
        }

        void Cut(float3 at, float under, float2 pixel)
        {
            [branch] if (_FarSwap != 0.0 && _FarFlip < 0.5)
            {
                float dice = Patches(at);
                clip(_FarSwap > 0.0 ? _FarSwap - dice : dice + _FarSwap);
            }
            float2 off = abs(at.xz - _FarHole.xy);
            [branch] if (_FarHoleWas.w > 0.0 && _FarFlip < 0.5 && max(off.x, off.y) < _FarHole.z && PastRim(at.xz, _FarHoleWas) > -60.0)
            {
                clip(min(at.y + under, _FarHoleWas.w - LandPatches(at)));
                return;
            }
            [branch] if (_LandGoes.w > 0.0 && _FarFlip < 0.5 && max(off.x, off.y) < _FarHole.z && PastRim(at.xz, _LandGoes) > -60.0)
            {
                clip(min(at.y + under, _LandGoes.w - LandPatches(at)));
                return;
            }
            // upside down with the terrain's part too
            clip(_FarFlip < 0.5 && max(off.x, off.y) < _FarHole.z - 60.0 ? -1.0 : at.y + under);
        }

        float Lumps(float2 p) { return FarPatch(p); }

        // How thick the woods stand, 1 the usual: IslandFlora.ForestCover × the moisture (FarWoods.Thick), by the plants' noise
        half WoodsThick(half n, half wet)
        {
            half open = smoothstep(0.0h, 0.12h, n + 0.3h - 0.44h * (1.0h - smoothstep(0.12h, 0.5h, wet)));
            return open * (1.0h + 0.45h * smoothstep(0.1h, 0.3h, n)) * lerp(1.0h, 1.25h, smoothstep(0.5h, 0.85h, wet))
                 * (1.0h + 0.35h * saturate((wet - 0.5h) * 1.3h)) * (1.0h - 0.35h * saturate((0.5h - wet) * 1.5h));
        }

        // A layer of the terrain, the tile 1 / scale times larger as the terrain draws it far away. The gradients given: read inside a
        // branch, at the edge of two layers the pixels beside have none, and a chance mip came out as a pale pixel
        half3 Layer(uint l, float2 xz, float2 dx, float2 dy, float scale)
        {
            scale *= _IslandLayerST[l].x;
            return SAMPLE_TEXTURE2D_ARRAY_GRAD(_IslandAlbedoArr, sampler_IslandAlbedoArr, xz * scale, l, dx * scale, dy * scale).rgb * (half3)_IslandLayerTint[l].rgb;
        }

        // The near rocks' faces and shadows as specks, not in their places (#358, the user: from there the edges are not read, the
        // dark spots are). By the island itself from 5, 10 and 15 km: a pixel or two, a quarter of the rock dark, some of it bright. Of the
        // sun only, so they are blue as shades are, and none under clouds. They lie on the rock; coming nearer, finer ones come in for
        // them. The mean is 1. at — on the face, m; px — m a pixel
        float4 _FarSpecks;   // y: the specks' strength on the ash, × the rock's; z: the ash's brightness, w: how much warmer
        half FarSpeck(float2 at)
        {
            half r = (half)FarHash((int2)floor(at)), part = (half)_FarRockLook.w;
            return r < part ? 1.0h : r > 1.0h - 0.6h * part ? -(half)_FarRockFace.w : 0.0h;
        }
        // by the height and along the slope, as they are seen from the sea: from above, a pixel of a slope was a long strip
        half FarSpecks(float3 q, float3 n, float3 dx, float3 dy)
        {
            bool side = abs(n.x) > abs(n.z);
            float2 at = side ? q.zy : q.xy;
            float px = max(length(side ? dx.zy : dx.xy), length(side ? dy.zy : dy.xy));
            float level = max(log2(px) + 0.5, 1.0), whole = floor(level), next = level - whole;
            half speck = lerp(FarSpeck(at / exp2(whole)), FarSpeck(at / exp2(whole + 1.0) + 31.7), (half)next);
            return 1.0h - (half)_FarRockLook.z * (speck - (1.0h - 0.6h * (half)_FarRockFace.w) * (half)_FarRockLook.w);
        }

        // The rock of RockSkin.shader at a place of the world, by the side the ground turns most; n leans by the scans' relief, as
        // the skins' own faces do. One read of what is baked (Tools/Textures/RockPatches/far.py): the lean, the light
        half3 RockHere(float3 q, float3 dx, float3 dy, inout float3 n, out half specks)
        {
            float3 a = abs(n) * float3(1.0, 0.8, 1.0), T, B;
            float2 begin;
            if (a.y > max(a.x, a.z)) { T = float3(0.8, 0, 0.6); B = float3(-0.6, 0, 0.8); begin = _RockTop.xy; }
            else if (a.x > a.z) { T = float3(0, 0, 1); B = float3(0, 1, 0); begin = _RockSides.xy; }
            else { T = float3(1, 0, 0); B = float3(0, 1, 0); begin = _RockSides.zw; }
            float2 at = float2(dot(q, T), dot(q, B)), ax = float2(dot(dx, T), dot(dx, B)), ay = float2(dot(dy, T), dot(dy, B));
            half3 r = SAMPLE_TEXTURE2D_GRAD(_RockFar, sampler_RockFar, float2(dot(at, _RockTurn.xy), dot(at, _RockTurn.zw)) + begin,
                float2(dot(ax, _RockTurn.xy), dot(ax, _RockTurn.zw)), float2(dot(ay, _RockTurn.xy), dot(ay, _RockTurn.zw))).rgb;
            specks = FarSpecks(q, n, dx, dy);
            float2 u = normalize(_RockTurn.xy), lean = (r.rg * 2.0 - 1.0) * _FarRockLook.x;   // along the patches' own ways
            n = normalize(n - T * (lean.x * u.x - lean.y * u.y) - B * (lean.x * u.y + lean.y * u.x));
            return pow(max(r.b * 2.0h, 0.02h), (half)_RockLook.y) * (half3)_RockTint.rgb * (half)(_RockLook.z * (1.0 - _RockLook.x * _FarRockLook.y));
        }

        half3 GrassToo(float2 xz, float2 dx, float2 dy)
        {
            float scale = _IslandLayerST[1].x * 0.2317;
            float a = _IslandLayerAlt[1].x;
            bool has = a >= 0.0;
            return SAMPLE_TEXTURE2D_ARRAY_GRAD(_IslandAlbedoArr, sampler_IslandAlbedoArr, xz * scale, has ? a : 1.0, dx * scale, dy * scale).rgb * (half3)(has ? _IslandAltTint[((uint)a - 16u) & 15u].rgb : _IslandLayerTint[1].rgb);
        }

            half4 Lit(V2F i) : SV_Target
            {
                Cut(i.at, i.under, i.pos.xy);
                float3 to = _WorldSpaceCameraPos - i.at;
                float way = length(to);
                float px = max(length(fwidth(i.at.xz)), 0.01);
                float2 xz = i.at.xz, lie = xz + _SceneWorld.xz;   // the patterns lie in the world (#354)
                float n1 = Lumps(lie / 45.0), n2 = Lumps(lie / 210.0 + 7.3), n3 = Lumps(lie / 620.0 + 3.1);
                half ragged = (half)(n1 * 0.6 + n2 * 0.4) - 0.5h;

                // what grows where: grass between the rock and the woods, palms at the back of the beach
                half sand = smoothstep(0.4h, 0.6h, i.cover.g + ragged * 0.5h);
                // #333: as large a part of the ground as the share says, in spots: by a threshold thin faces in the gullies were lost
                half spots = smoothstep(0.2h, 0.8h, ragged + 0.5h);
                half rock = smoothstep(-0.08h, 0.08h, i.cover.r * 1.16h - 1.08h + spots) * (1.0h - sand);
                half meadow = smoothstep(0.35h, 0.65h, i.cover.b + ragged * 0.6h), green = (1.0h - rock) * (1.0h - sand);
                // #333: between the groves of a wood stand shrubs and lone trees, as on a meadow (IslandFlora.Scatter), not bare grass
                half ash = (half)saturate((-1.5 - i.wet.y) / 6.0);   // FarLand.Model: a volcano's black sand
                half thick = WoodsThick(i.wet.y + 0.12h * (half)(n1 - 0.5), i.wet.x);
                half glade = 1.0h - saturate(thick / 0.85h);
                half3 grow = half3(saturate((half)_FarWoodsShare * thick) * (1.0h - meadow) * green, max(meadow, glade) * green, sand * smoothstep(1.0h, 0.8h, i.cover.g + ragged * 0.3h));
                grow.yz *= step(0.001h, (half)_FarWoodsShare);

                // the ground
                float3 n = normalize(i.n), stone = n, dx = ddx(i.at), dy = ddy(i.at);
                half3 ground = 0.0h;
                half specks = 1.0h;
                [branch] if (sand > 0.01h) ground += Layer((uint)_FarLayers.y, lie, dx.xz, dy.xz, 1.0) * sand;
                [branch] if (ash * rock > 0.01h) ground += Layer(10u, lie, dx.xz, dy.xz, 0.2317) * (rock * ash * (half)_FarSpecks.z) * half3(1.0h + (half)_FarSpecks.w, 1.0h, 1.0h - (half)_FarSpecks.w);
                [branch] if (rock * (1.0h - ash) > 0.01h) ground += (1.0h - ash) * RockHere(float3(lie.x, i.at.y, lie.y), dx, dy, stone, specks) * rock * (half)((0.85 + 0.3 * n2) * _FarRockFace.z);
                // the rock sticks out of the ash too
                [branch] if (ash * rock > 0.01h) specks = lerp(specks, lerp(1.0h, FarSpecks(float3(lie.x, i.at.y, lie.y), i.n, dx, dy), (half)_FarSpecks.y), ash);
                specks = lerp(1.0h, specks, rock);
                [branch] if (green > 0.01h)
                {
                    half3 grass = lerp(Layer(1u, lie, dx.xz, dy.xz, 0.2317), GrassToo(lie, dx.xz, dy.xz), 0.5h * smoothstep(0.45h, 0.65h, (half)(n3 * 0.6 + n2 * 0.4)));
                    // straw where it is dry, dark where it is wet: as the terrain (M19.29)
                    half wet = i.wet.x + 0.16h * (half)(n1 - 0.5);
                    half3 tone = lerp(half3(1, 1, 1), half3(1.42h, 1.12h, 0.6h), saturate((0.5h - wet) * 2.4h)) * lerp(half3(1, 1, 1), half3(0.74h, 0.9h, 0.78h), saturate((wet - 0.5h) * 2.4h));
                    half dry = saturate((0.5h - wet) * 2.4h);
                    grass *= tone;
                    grass = lerp(grass, dot(grass, half3(0.2126h, 0.7152h, 0.0722h)) * half3(0.68h, 1.14h, 0.42h), (half)_GroundTone);
                    grass = lerp(grass, dot(grass, half3(0.2126h, 0.7152h, 0.0722h)) * half3(0.78h, 0.9h, 0.36h), (half)_GrassDull);
                    // under the woods the crowns' own colour, as the terrain paints it past 900 m (IslandTerrain: canopy); grass in
                    // the glades and on the meadows
                    half3 crown = lerp(half3(0.072h, 0.105h, 0.058h), half3(0.045h, 0.070h, 0.025h), (half)_GroundTone) * (half)(0.75 + 0.45 * Lumps(lie / 9.0));
                    crown *= lerp(half3(1, 1, 1), half3(1.5h, 1.22h, 0.8h), dry);
                    // a glade: grass in the dry, mostly the wood's own floor in the wet (IslandMap.Glades)
                    half grassy = glade * lerp(0.9h, 0.15h, (half)saturate(i.wet.x * 2.0));
                    ground += lerp(grass, crown, 0.85h * (1.0h - meadow) * (1.0h - grassy) * (1.0h - 0.2h * dry)) * (half3)_GladeTint.rgb * green * (half)(0.85 + 0.3 * n2);
                }

                float3 L = _MainLightPosition.xyz, V = to / way;
                float slope = dot(n, L);
                half facing = (half)saturate(dot(n, V));
                Woods woods = WoodsAt(xz, ddx(xz), ddy(xz), grow, facing);   // the plants on it
                n = normalize(lerp(normalize(n / max(n.y, 0.2) * float3(1.15, 1.0, 1.15)), RockFace(stone, V), rock * (1.0h - ash)));
                // a hill's own shade only well past the terrain's edge: the trees on the terrain have none beyond their shadows' reach,
                // and the woods turned from a low sun went dark at the edge
                float2 rim = abs(xz - _FarHole.xy);
                float outside = max(rim.x, rim.y) - _FarHole.z;
                half hill = (half)smoothstep(0.0, 5000.0, outside);
                half reached = lerp(1.0h, FarSunShade(i.at + float3(0, 6, 0)), hill);
                half cloud = CloudShadow(i.at);
                half3 sunC = _MainLightColor.rgb * CloudGapTint(cloud) * (cloud * reached);
                // the ground between the crowns sees less of the sky and the sun
                half3 c = ground * 0.96h * (sunC * specks * ((half)saturate(dot(n, L)) * (1.0h - 0.35h * woods.shut)) + FarSH((half3)n) * (1.0h - 0.3h * grow.x));
                half3 wood = WoodsLit(woods, V, facing, sunC * WoodsTone(i.at).x, FarSH((half3)(V * 0.2 + float3(0, 0.87, 0))) * WoodsTone(i.at).y, px, lerp(1.0h, (half)smoothstep(-0.2, 0.2, slope), hill));
                // the grain; some of it is the rock standing out between the trees, of this island's kind and in its light
                half rocky, grown = max(woods.covered, green);
                half3 turn, grain = WoodsGrain(i.at, dx, dy, rocky, turn);
                rocky *= lerp((half)_FarRockIn.z, 1.0h, (half)saturate(max(smoothstep(_FarRockIn.x, _FarRockIn.y, 1.0 - normalize(i.n).y), i.cover.r * _FarRockIn.w)));
                wood *= WoodsSide(i.at, facing, L.y);
                c = lerp(c, wood, woods.covered) * lerp(half3(1, 1, 1), grain, grown);
                [branch] if (rocky * grown > 0.01h)
                {
                    float3 face = normalize(RockFace(i.n, V) + 0.7 * turn);
                    half3 tint = (half3)_RockTint.rgb * (half)(_RockLook.z * (1.0 - _RockLook.x * _FarRockLook.y) * _FarRockFace.z);
                    c = lerp(c, tint * (sunC * (half)saturate(dot(face, L)) + FarSH((half3)face)), rocky * grown);
                }
                c *= pow(max(i.cover.a, 0.01h), (half)_FarShade.z);
                // the murk over the woods (the user, 2026-12-23: not a fog — dark, damp, unevenly warmed air): in the hollows and low
                // down, thicker on the wet side and with a low sun, in slow drifting patches; none at the terrain's edge, whole 1.5 km past it
                half past = (half)saturate(outside / 1500.0);
                float2 drift = xz + _SeaFrom.xy + _Time.y * float2(1.5, 0.9);
                half patches = (half)(Lumps(drift / 420.0) * 0.65 + Lumps(drift / 140.0 + 5.7) * 0.35);
                half mist = smoothstep(0.2h, 0.85h, patches) * (0.3h + 0.7h * saturate((1.0h - i.cover.a) * 3.0h)) * (half)exp(-max(i.at.y, 0.0) / 160.0);
                mist *= (half)_FarMurk.x * past * (0.5h + i.wet.x) * (1.0h - 0.6h * sand) * lerp(1.0h, 0.6h, (half)saturate(_MainLightPosition.y * 1.5)) * (1.5h - (half)abs(to.y) / (half)way);
                c = LandVapour(lerp(c, FarMurk(), saturate(mist)), i.at);
                return half4(FarHaze(c, to / way, way), 1.0h);
            }
        ENDHLSL

        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Lit
            ENDHLSL
        }
        // The woods' ragged edge on the sky (#358, the user's: a few pixels of noise wider than the edge, in place of branches): the model
        // again, those pixels higher and pushed back behind itself, so that only what stands out over the edge is seen; holes and tufts in it
        Pass
        {
            Name "Edge"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZWrite On
            HLSLPROGRAM
            #pragma vertex VertEdge
            #pragma fragment Edge
            #define EDGE_BACK 400.0   // m
            float Trees(half4 cover) { return saturate(1.0 - 1.6 * max(cover.r, max(cover.g, cover.b))); }
            // how much wider the edge is here, pixels of px m: less where the land is low, or a small island is lost in it
            float Wider(float height, float px) { return min(_WoodsEdge.y, (3.0 + 0.1 * max(height, 0.0)) / px); }
            // drawn of a part of the model only: its triangles by the outline (World/FarEdge)
            V2F VertEdge(A v)
            {
                V2F o = Vert(v);
                float way = distance(o.at, _WorldSpaceCameraPos), px = way * 2.0 / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y);
                o.at.y += px * Wider(o.at.y, px) * Trees(v.cover) * saturate(2.3 * WoodsGone(o.at));   // whole from 5 km: the last trees on a ridge stand among such pixels
                o.pos = TransformWorldToHClip(o.at);
                float back = o.pos.w + EDGE_BACK;
                float4 behind = mul(UNITY_MATRIX_P, float4(0.0, 0.0, -back, 1.0));
                o.pos.z = FarDepth(behind.z, behind.w) / behind.w * o.pos.w;
                return o;
            }
            half4 Edge(V2F i) : SV_Target
            {
                float3 dx = ddx(i.at), dy = ddy(i.at);
                float facing = dot(normalize(i.n), normalize(_WorldSpaceCameraPos - i.at));
                float from = abs(facing) / max(fwidth(facing), 1e-5);   // pixels from its own edge, about
                float tuft = WoodsDice(WoodsCell(i.at, dx, dy, 2.0 * _WoodsEdge.x), 5u).x, hole = WoodsDice(WoodsCell(i.at, dx, dy, _WoodsEdge.x), 6u).x;
                clip(min(_WoodsEdge.z * Trees(i.cover) * WoodsGone(i.at) - hole, from - 0.75 * Wider(i.at.y, distance(i.at, _WorldSpaceCameraPos) * 2.0 / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y)) * tuft));
                return Lit(i);
            }
            ENDHLSL
        }
        // upside down, for the sea's mirror (FarIslands.Flip)
        Pass
        {
            Name "Flipped"
            Tags { "LightMode" = "FarFlipped" }
            Cull Front
            ZWrite On
            HLSLPROGRAM
            #pragma vertex VertFlipped
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            // the light of the horizon's silhouettes, no plants or layers; near by the frame's own colour over it (Frag)
            V2F VertFlipped(A v)
            {
                V2F o = Vert(v);
                o.wet.x = (half)saturate(dot(normalize(o.n), _MainLightPosition.xyz)) * FarSunShade(o.at + float3(0, 6, 0));   // sunlit
                return o;
            }
            half4 Frag(V2F i) : SV_Target
            {
                Cut(i.at, i.under, i.pos.xy);
                i.cover = saturate(i.cover);
                i.wet.x = saturate(i.wet.x);
                float way = distance(i.at, _WorldSpaceCameraPos);
                // the same place upright in the frame, with its woods and rocks: smooth, it stood out beside the near land's
                // mirror (the user, 2026-12-23). Farther than a few km the shape is enough
                half known = 0.0h;
                half3 seen = 0.0h;
                [branch] if (way < 8000.0)
                {
                    float4 cs = TransformWorldToHClip(i.at);
                    float2 uv = ComputeScreenPos(cs).xy / max(cs.w, 1e-3);
                    [branch] if (cs.w > 0.0 && all(uv > 0.0) && all(uv < 1.0))
                    {
                        // a ship before it, or a nearer slope: not this land. The model is coarse, so with room to spare
                        float eye = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
                        float2 toEdge = saturate(min(uv, 1.0 - uv) / 0.06);
                        known = (half)(saturate(3.0 - abs(eye - cs.w) / (15.0 + 0.04 * cs.w)) * toEdge.x * toEdge.y * smoothstep(8000.0, 4000.0, way));
                        seen = SampleSceneColor(uv);
                    }
                }
                half3 c = 0.0h;
                [branch] if (known < 0.99h)
                {
                    half spots = (half)(0.7 + 0.35 * Lumps((i.at.xz + _SeaFrom.xy) / 14.0 + i.at.y / 9.0) + 0.25 * Lumps((i.at.xz + _SeaFrom.xy) / 60.0));
                    c = LandVapour(FarLit(i.cover.rgb, i.wet.x, CloudShadow(i.at)) * lerp(spots, 1.0h, i.cover.g), i.at);
                }
                return lerp(half4(c, 1.0h) * FarClear(way), half4(seen, 1.0h), known);   // the haze: the mirrored sky's own
            }
            ENDHLSL
        }
        Pass
        {
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half Frag(V2F i) : SV_Target { Cut(i.at, i.under, i.pos.xy); return i.pos.z; }
            ENDHLSL
        }
        Pass
        {
            Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(V2F i) : SV_Target { Cut(i.at, i.under, i.pos.xy); return half4(NormalizeNormalPerPixel(i.n), 0.0h); }
            ENDHLSL
        }
    }
}
