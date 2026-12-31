// The islands' own terrain shader (PLAN_TerrainAAA.md step 1, MECHANICS.md M19.6 "Own terrain shader").
// One pass for all surface layers (URP's Terrain/Lit took three passes of four for our 10). The layers' textures sit in
// two Texture2DArrays (Editor/IslandArtBuilder): albedo with a height in A, normal XY. The layer weights come from
// four RGBA8 control slices (World/IslandMap, 4 layers a slice, up to 16 layers); each pixel takes its three strongest layers and
// blends them by height: sand runs into the gaps between pebbles, grass grows in the hollows of the gravel, instead of a
// soft cross-fade. Lighting is URP's PBR plus the clouds' shadow and the weather's fog (as the ships and the sea).
Shader "SailingGame/IslandTerrain"
{
    Properties
    {
        [NoScaleOffset] _AlbedoArr ("Albedo + height (array)", 2DArray) = "" {}
        [NoScaleOffset] _NormalArr ("Normal XY (array)", 2DArray) = "" {}
        _BlendDepth ("Height blend depth (soft → sharp: 0.5 → 0.05)", Range(0.02, 1)) = 0.3
        _BorderWarp ("Border warp, m (x: over 45 m, y: over 11 m)", Vector) = (16, 5, 0, 0)
        _MacroVar ("Macro variation (x: brightness ±, y: dry/lush tint)", Vector) = (0.2, 1, 0, 0)
        _Canopy ("Forest from afar (x: crowns amount)", Vector) = (0.85, 0, 0, 0)
        _Wet ("Wet sand band (x: top above the sea, m; y: fade, m; z: amount; w: inland reach, m)", Vector) = (1.2, 0.7, 0.85, 14)
        _AOStrength ("Baked AO (x: lighting, y: colour)", Vector) = (1, 0.45, 0, 0)
        _DetailNormal ("Close-up detail normal (x: strength, y: fade end, m)", Vector) = (0.6, 45, 0, 0)
        _Ledge ("Green on rock ledges (x: amount, y: flatness from (normal.y), z: over, w: patchiness)", Vector) = (0.9, 0.8, 0.09, 0.9)
        _Streaks ("Rock walls: weather streaks down the face (x: amount)", Vector) = (0.28, 0, 0, 0)
        _ForestFloor ("Forest floor: drifts of dry leaves (x: amount)", Vector) = (0.7, 0, 0, 0)
        _Parallax ("Rock parallax (x: depth, m; y: fade end, m)", Vector) = (0.35, 40, 0, 0)
        _Foreign ("Beds of another rock in the rock (x: amount)", Vector) = (0.75, 0, 0, 0)
        _FarCut ("Far away fewer layers (x: from, y: to, m; z: the third layer only over this share; w: walls from above only by, m)", Vector) = (300, 600, 0.15, 2000)
        _CanopyShade ("Under the crowns (x: ambient off, y: colour, z: sun off far away, w: from, m)", Vector) = (0.45, 0.25, 0.6, 90)
        [NoScaleOffset] _AOTex ("Baked AO (set from script)", 2D) = "white" {}
        _Eco ("Sub-biomes (set from script): dry/wet tint of green ground, far canopy by moisture", Vector) = (0, 0, 0, 0)
        [NoScaleOffset] _LandNrm ("Land normals RG (set from script)", 2D) = "bump" {}
        _LandNrmOn ("Land normals on (set from script)", Float) = 0
    }

    SubShader
    {
        Tags { "Queue" = "Geometry-100" "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "TerrainCompatible" = "True" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "LandMelt.hlsl"
        // Set from script on the runtime copy of the material (IslandMap.ApplyCustomTerrain), not saved with it
        #define TERRAIN_SLICES 4
        #define TERRAIN_MAX_LAYERS 16
        TEXTURE2D_ARRAY(_ControlArr); SAMPLER(sampler_ControlArr);
        float4 _ControlUV;                         // xy: 1 / terrain size (object xz → control uv)
        float4 _LayerST[TERRAIN_MAX_LAYERS];       // x: 1 / tile (m), y: normal strength, z: smoothness, w: height-blend strength
        float4 _LayerTint[TERRAIN_MAX_LAYERS];     // rgb: colour multiplier (TerrainLayer.diffuseRemapMax), a: how much of the tile's large-scale structure is taken out (0…1)
        float _BlendDepth;
        float4 _BorderWarp;                        // x: big warp (m), y: fine warp (m)
        float4 _MacroVar;                          // x: brightness swing (±), y: dry / lush tint amount
        float4 _Canopy;                            // x: how much the forest far away turns into crowns (0…1)
        float4 _FloraShade;                        // #333, global: where the trees' shadows give way to shade (FloraFoliage.shader)
        float _GroundTone;                         // #333, global: the green ground's hue toward the crowns' (it went mint from afar)
        float4 _GladeTint;                         // #333, global: the open green ground ×, near and painted afar (IslandFlora.GladeRgb)
        float _GrassDull;                          // #333, global: the open slopes' bright grass toward olive
        float _ForestSoil;                         // #333, global: IslandFlora.PushTone
        float4 _Eco;                               // M19.29: x dry/wet tint of green ground, y far canopy by moisture
        float4 _LayerFar[TERRAIN_MAX_LAYERS];      // x: how much the layer is smoothed far away (albedo → its mean, normal flat)
        float4 _Wet;                               // x: top of the wet band above the sea (m), y: its fade (m), z: amount, w: how far inland (m)
        float _LandNrmOn;                          // M19.18: 1 = light by _LandNrm (the full heightmap's normals)
        float4 _AOStrength;                        // x: baked AO on the light, y: on the colour
        float4 _DetailNormal;                      // x: close-up detail normal strength, y: where it is gone (m)
        float4 _Ledge;                             // x: green on rock benches, y: normal.y where it starts, z: over how much, w: patchiness
        float4 _Streaks;                           // x: weather streaks on rock walls
        float4 _ForestFloor;                       // x: drifts of dry leaves over the forest floor
        float4 _Parallax;                          // M19.24: x rock relief depth (m), y where it is gone (m)
        float4 _Foreign;                           // M19.24: x share of the other rock's beds
        float4 _ForeignK[16];                      // M19.24: colour factor of the beds in each host layer (IslandMap.ForeignTints)
        float4 _CanopyShade;                       // M19.24: x ambient, y colour, z sun (far), w from (m)
        float4 _FarCut;                            // PLAN_Perf 2026-12-10: x..y (m) the third layer fades, the wall projections sharpen; z (#116): the third layer only over this share; w (#116): the walls' side projections gone by w m
        float4 _LayerAlt[TERRAIN_MAX_LAYERS];      // M19.21/23: x the layer's first other texture slice (−1 none), y how many
        float4 _AltTint[16];                       // M19.23: tint of each other texture, by slice − 16
        TEXTURE2D(_LandNrm); SAMPLER(sampler_LandNrm);
        // #354: the land may be one Terrain or many (World/LandTiles). positionOS everywhere here is the place on the MAP, from its
        // corner, whichever Terrain draws it. Global, from IslandMap.PlaceTerrain:
        float4 _IslandMapOrigin;                   // the map's corner in the scene
        float4 _LandWorld;                         // the map's corner in the career world, for the patterns; a battle map: 0
        TEXTURE2D(_LandHeights);                   // the whole map's heights
        float4 _LandHeightsInfo;                   // x samples a metre, y 1 / samples a side, z a height's scale, m; 0: none
        float3 LandToWorld(float3 p) { return p + _IslandMapOrigin.xyz; }

        // M19.19 (perf sweep 2026-12-10: the terrain drawn the classic way was 880 of ~2860 draw calls, ≈ 0.6 ms a
        // frame): instanced, as URP's TerrainLit — the patch's vertices from the heightmap texture; the normal is
        // always ours (IslandMap.Normals: Unity's own normal map for the instanced terrain came out flat in the build)
        #ifdef UNITY_INSTANCING_ENABLED
        TEXTURE2D(_TerrainHeightmapTexture);
        float4 _TerrainHeightmapRecipSize;
        float4 _TerrainHeightmapScale;
        #endif
        static float3 gGrid;   // this vertex in the heightmap (x, y) and its patch's step (z), from TerrainVertex
        UNITY_INSTANCING_BUFFER_START(Terrain)
            UNITY_DEFINE_INSTANCED_PROP(float4, _TerrainPatchInstanceData)   // xBase, yBase, skipScale
        UNITY_INSTANCING_BUFFER_END(Terrain)

        struct TerrainAttr
        {
            float4 positionOS : POSITION;
            float3 normalOS   : NORMAL;
        #ifdef _LAND_CELLS
            uint cell         : SV_InstanceID;
        #endif
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        // #379 (World/LandCells): the career's land by patches of our own, their levels with a fraction, by the side and the corner too
        #ifdef _LAND_CELLS
        struct LandCell { float4 edge, corner, at; };
        StructuredBuffer<LandCell> _Cells;
        float _CellFrom;
        Texture2D<float> _CellCoarse;              // the island's own grid, m over the lowest ground
        SamplerState sampler_cell_linear_clamp;
        float4 _CellInfo;                          // x 1 / its cell, m; y 1 / its side, cells; the small relief is whole nearer than z, gone past w, m
        float CellHeight(int2 s, float relief)
        {
            float2 xz = s / _LandHeightsInfo.x;
            float h = 0.0;
            [branch] if (relief > 0.0) h = UnpackHeightmap(_LandHeights.Load(int3(s, 0))) * _LandHeightsInfo.z;
            [branch] if (relief < 1.0) h = lerp(_CellCoarse.SampleLevel(sampler_cell_linear_clamp, (xz * _CellInfo.x + 0.5) * _CellInfo.y, 0), h, relief);
            return h;
        }
        #endif

        // M19.26 (2026-12-10, PLAN_Perf): the sea floor the sea hides is not drawn. Global, from IslandMap.PushSeabedCut:
        // x = the length of water along the view (m) through which nothing of the floor shows (0 = off; the sea fades
        // the floor out to nothing by there, Ocean.shader), y = sea level, z = 1: the terrain leaves the hidden floor out
        float4 _SeabedCut;

        float3 LandNormalAt(float2 xzOS)
        {
            half2 nb = SAMPLE_TEXTURE2D_LOD(_LandNrm, sampler_LandNrm, xzOS * _ControlUV.xy, 0).rg * 2.0h - 1.0h;
            return normalize(float3(nb.x, sqrt(saturate(1.0 - dot(nb, nb))), nb.y));
        }

        // #371: under the rocks' own meshes (World/RockSkin) the ground is drawn lower: their far levels cut the tops off, and it
        // stood out of them. Where the share of rock is 0.6 the skin is whole; asked round the vertex too, so that no triangle
        // of a coarse patch pulls the ground beside the rock down. Global, from IslandMap.PushRockCover
        TEXTURE2D(_RockCover);
        float4 _RockUnder;                         // x 1 / cell, m; y 1 / cells a side; z how far down, m; 0: none
        SamplerState sampler_rock_linear_clamp;
        float RockShare(float2 xz) { return _RockCover.SampleLevel(sampler_rock_linear_clamp, (xz * _RockUnder.x + 0.5) * _RockUnder.y, 0).r; }
        // How far the ground is let down under a rock, 0 ... 1: only where the rock covers it all round, by the net's step, m
        float RockSunk(float2 xz, float apart)
        {
            float share = RockShare(xz);
            [branch] if (share <= 0.6) return 0.0;
            float r = 0.35 * apart;
            [unroll] for (int k = 0; k < 8; k++)
                share = min(share, RockShare(xz + r * float2(k == 0 || k == 3 || k == 5 ? -1.0 : (k == 1 || k == 6 ? 0.0 : 1.0), k < 3 ? -1.0 : (k < 5 ? 0.0 : 1.0))));
            return saturate((share - 0.6) / 0.35);
        }
    #ifdef _LAND_CELLS
        static float gSunk = 0.0;   // RockSunk of this vertex, going over between the levels as its height does (TerrainVertex)
    #endif
        float3 LandDrawn(float3 p)
        {
            float3 at = LandToWorld(p);
            float formed = 0.0;   // #379: how much of the far model's shape it has yet
        #ifdef _LAND_CELLS
            // the Earth's curve, as the far islands' (FarIsland.shader)
            float way = distance(at.xz, _WorldSpaceCameraPos.xz), far = max(way - 4000.0, 0.0);
            at.y -= far * far / (2.0 * 6360000.0);
        #endif
        #ifdef _LAND_CELLS
            // the patches keep close to the true ground under a rock (LandPatches.OverRock), so no lower than they may be off: a rock behind
            // the crest is not drawn, and 10 m down the sky was seen through the hill (the user, 2026-12-30)
            at = LandFormed(at, formed);
            at.y -= (1.0 - formed) * gSunk * min(_RockUnder.z, max(2.0, way * 0.0012));
        #elif defined(UNITY_INSTANCING_ENABLED)
            float apart = gGrid.z * _TerrainHeightmapScale.x;
            at = LandFormed(at, formed);
            [branch] if (_RockUnder.z > 0.0 && apart <= 30.0) at.y -= (1.0 - formed) * _RockUnder.z * RockSunk(p.xz, apart);
        #endif
            return at;
        }
        float4 LandToHClip(float3 p) { return TransformWorldToHClip(LandDrawn(p)); }

    #ifdef _LAND_CELLS
        void TerrainVertex(inout TerrainAttr v)
        {
            LandCell c = _Cells[v.cell + (uint)_CellFrom];
            int2 g = int2(round(v.positionOS.xz));
            bool2 lo = g == 0, hi = g == 64;
            float level = c.at.z;
            if (any(lo) || any(hi))
            {
                if ((lo.x || hi.x) && (lo.y || hi.y)) level = hi.y ? (hi.x ? c.corner.w : c.corner.z) : (hi.x ? c.corner.y : c.corner.x);
                else level = lo.x ? c.edge.x : (hi.x ? c.edge.y : (lo.y ? c.edge.z : c.edge.w));
            }
            uint l = min((uint)level, 6u);
            int s = 1 << l;
            float turn = l < 6u ? saturate(level - l) : 0.0;
            int2 a = (g / s) * s, first = int2(round(c.at.xy));
            float2 xz = (first + a) / _LandHeightsInfo.x;
            float way = distance(LandToWorld(float3(xz.x, 0.0, xz.y)).xz, _WorldSpaceCameraPos.xz);
            float relief = 1.0 - smoothstep(_CellInfo.z, _CellInfo.w, way);
            float h = CellHeight(first + a, relief);
            int2 odd = (a / s) & 1;
            [branch] if (turn > 0.0 && any(odd != 0))   // on its way to where the next level's side passes it
                h = lerp(h, 0.5 * (CellHeight(first + a - odd * s, relief) + CellHeight(first + a + odd * s, relief)), turn);
            // a jump of it from level to level crept round the rocks: they seemed to swim over the land (the user, 2026-12-30)
            float2 cell = 1.0 / _LandHeightsInfo.x;
            float gap = s * cell.x, whole = saturate((30.0 - exp2(level) * cell.x) / 10.0);
            [branch] if (_RockUnder.z > 0.0 && whole > 0.0)
            {
                float sunk = RockSunk(xz, gap);
                [branch] if (turn > 0.0)
                    sunk = lerp(sunk, any(odd != 0) ? 0.5 * (RockSunk((first + a - odd * s) * cell, 2.0 * gap) + RockSunk((first + a + odd * s) * cell, 2.0 * gap))
                                                    : RockSunk(xz, 2.0 * gap), turn);
                gSunk = sunk * whole;
            }
            gGrid = float3(first + a, exp2(level));
            v.positionOS = float4(xz.x, h, xz.y, 1.0);
            v.normalOS = LandNormalAt(xz);
        }
        float3 LandNormalWS(float3 n) { return n; }
    #else
        float3 LandNormalWS(float3 n) { return TransformObjectToWorldNormal(n); }
        void TerrainVertex(inout TerrainAttr v)
        {
            UNITY_SETUP_INSTANCE_ID(v);
        #ifdef UNITY_INSTANCING_ENABLED
            float4 inst = UNITY_ACCESS_INSTANCED_PROP(Terrain, _TerrainPatchInstanceData);
            float2 sc = (v.positionOS.xy + inst.xy) * inst.z;
            gGrid = float3(sc, inst.z);
            float h = UnpackHeightmap(_TerrainHeightmapTexture.Load(int3(sc, 0)));
            v.positionOS = float4(sc.x * _TerrainHeightmapScale.x, h * _TerrainHeightmapScale.y, sc.y * _TerrainHeightmapScale.z, 1.0);
        #endif
            v.positionOS.xyz += float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23) - _IslandMapOrigin.xyz;
            if (_LandNrmOn > 0.5) v.normalOS = LandNormalAt(v.positionOS.xz);
        }
    #endif

        // M19.26: true where the sea hides this vertex of its floor and every vertex around it. The sea (Ocean.shader)
        // fades what is under it by exp(-path * absorption), path >= depth / max(view.y, 0.25): past _SeabedCut.x m of
        // water under 0.2 % of the floor is left. The camera's pass then throws the vertex away (a NaN position drops
        // every triangle that holds it), and the sea reads "nothing under me" there — opaque water, as it was.
        // The path is never shorter than the straight one from the lowest trough: depth / view.y. At a glance along the sea
        // that hides all but the shoals (#336: 5 m deep at 1000 m from a camera 50 m up, where 0.25 alone left 18 m drawn).
        // The depth is the SHALLOWEST of the vertex and its neighbours one and two steps of its patch away, so a
        // triangle goes only when all of it is hidden: no holes in a slope that runs from the shallows into the deep.
        // 15 % on top for the view's slope changing across a triangle. Instanced terrain only (the heightmap texture).
        float4 _OceanWindDir;   // z the wind, m/s
        float _SeabedEasy;      // bits: 1 the cut by the straight path, 2 the simple light under water, 4 no shadow cast from there

        bool SeabedHiddenAt(float3 pWS, float spare)
        {
            float3 toCam = _WorldSpaceCameraPos - pWS;
            float depth = _SeabedCut.y - pWS.y, up = toCam.y / max(length(toCam), 1e-3);
            float path = depth / max(up, 0.25);
            if (((uint)_SeabedEasy & 1u) != 0u) path = max(path, (depth - 1.0 - 0.15 * _OceanWindDir.z) / max(up, 0.01));
            return _SeabedCut.x > 0.0 && _SeabedCut.z > 0.5 && _WorldSpaceCameraPos.y > _SeabedCut.y && path > _SeabedCut.x * spare;
        }

        // The highest ground round the vertex, m above the sea; its own when it is out of the water
        float SeabedTop(float3 positionOS, out float3 pWS)
        {
            pWS = LandToWorld(positionOS);
        #ifdef UNITY_INSTANCING_ENABLED
            [branch] if (pWS.y < _SeabedCut.y)
            {
                int2 c = int2(gGrid.xy);
                int st = max(1, (int)gGrid.z);
                int2 last = int2(round(1.0 / _TerrainHeightmapRecipSize.xy)) - 1;
                float h = UnpackHeightmap(_TerrainHeightmapTexture.Load(int3(c, 0)));
                [unroll] for (int r = 1; r <= 2; r++)
                    [unroll] for (int k = 0; k < 8; k++)
                    {
                        int2 o = int2(k == 0 || k == 3 || k == 5 ? -1 : (k == 1 || k == 6 ? 0 : 1), k < 3 ? -1 : (k < 5 ? 0 : 1));
                        h = max(h, UnpackHeightmap(_TerrainHeightmapTexture.Load(int3(clamp(c + o * (st * r), int2(0, 0), last), 0))));
                    }
                pWS = LandToWorld(float3(positionOS.x, h * _TerrainHeightmapScale.y, positionOS.z));
            }
        #endif
            return pWS.y - _SeabedCut.y;
        }

        bool SeabedHidden(float3 positionOS)
        {
        #ifdef _LAND_CELLS
            return false;   // by whole patches
        #endif
            [branch] if (_SeabedCut.x <= 0.0 || _SeabedCut.z < 0.5) return false;
            float3 pWS;
            return SeabedTop(positionOS, pWS) < 0.0 && SeabedHiddenAt(pWS, 1.15);
        }

        // Under water nothing casts a shadow but on what is deeper still
        bool SeabedNoShadow(float3 positionOS)
        {
            [branch] if (_SeabedCut.x <= 0.0 || ((uint)_SeabedEasy & 4u) == 0u) return false;
            float3 pWS;
            return SeabedTop(positionOS, pWS) < -0.5;
        }

        // 0 … 1: the floor under so much water that a simple light does (one read of the shadow, no glint, walls from above)
        float SeabedEasy(float y) { return _SeabedCut.x > 0.0 && ((uint)_SeabedEasy & 2u) != 0u ? smoothstep(1.0, 2.5, _SeabedCut.y - y) : 0.0; }
        #define SEABED_NAN asfloat(0x7FC00000u)

        // #336, the bench only (Core/PerfSweep.Terrain.cs); all zero in the game. A cut: x × (height − y) + z, the part under
        // zero is not drawn. _TerrainCut — every pass, _TerrainLitCut — the lit pass, _TerrainFlatCut — the one-colour pass
        float4 _TerrainCut, _TerrainLitCut, _TerrainFlatCut;
        float _TerrainOff;   // bits: the parts of the lit pass left out
        #define BENCH_OFF(bit) (((uint)_TerrainOff & (bit)) != 0u)
        float BenchCut(float4 cut, float3 positionOS) { return cut.x * (LandToWorld(positionOS).y - cut.y) + cut.z; }

        // #116 (2026-12-13): the land's true height at a pixel, bilinear from the full heightmap — not the LOD mesh's,
        // which is metres off on a coarse patch ("islands detail" medium / low, M11.7) and jumps as the patch changes its
        // LOD. The foreign rock's beds (4–9 m thick) hang on it, so they would move with the LOD. As the normals (M19.18)
        SamplerState sampler_hm_linear_clamp;
        float TrueHeightOS(float2 xzOS, float meshY)
        {
            // sample k lies at k / (samples a metre): to its texel's centre
            [branch] if (_LandHeightsInfo.x <= 0.0) return meshY;
            float2 uv = (xzOS * _LandHeightsInfo.x + 0.5) * _LandHeightsInfo.y;
            return UnpackHeightmap(_LandHeights.SampleLevel(sampler_hm_linear_clamp, uv, 0)) * _LandHeightsInfo.z;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma multi_compile_local_vertex _ _LAND_CELLS
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nomatrices nolightprobe nolightmap
            #pragma fragment frag
            #pragma multi_compile_fragment _ _LAND_MELTS

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            // no _SCREEN_SPACE_OCCLUSION: it is for the ships (#351, Core/LandDepth)
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "WeatherFog.hlsl"

            #include "IslandGround.hlsl"

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                TerrainVertex(v);
                o.positionWS = LandDrawn(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.positionOS = v.positionOS.xyz;
                o.normalWS = LandNormalWS(v.normalOS);
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                o.cut = float2(BenchCut(_TerrainCut, v.positionOS.xyz), BenchCut(_TerrainLitCut, v.positionOS.xyz));
                if (SeabedHidden(v.positionOS.xyz)) o.positionCS = SEABED_NAN;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half4 a, b;
                LandMelts(i.positionWS);
                gPx = ddx(i.positionOS); gPy = ddy(i.positionOS);
                [branch] if (_GroundInfo.x > 0.5) return GroundBaked(i);
                gLandLift = TrueHeightOS(i.positionOS.xz, i.positionOS.y) - i.positionOS.y;
                return Land(i, false, 0.0, a, b);
            }
            ENDHLSL
        }

        // #336: a page of the baked ground from above (World/GroundBake)
        Pass
        {
            Name "GroundBake"
            Tags { "LightMode" = "GroundBake" }
            ZWrite Off
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertBake
            #pragma fragment fragBake
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "WeatherFog.hlsl"
            #include "IslandGround.hlsl"

            float4 _BakeShift;    // x, y the page's corner on the map, z m a texel, w seen from, m
            float4 _BakePlace;    // xyz the terrain's place, w its height scale
            TEXTURE2D(_BakeHeights);
            float4 _BakeHeights_TexelSize;

            // by the texels themselves: no projection, no flips
            float4 vertBake(uint id : SV_VertexID) : SV_POSITION
            {
                float2 corner = float2(id == 1 || id == 2 || id == 4 ? 1 : 0, id == 2 || id == 4 || id == 5 ? 1 : 0);
                return float4(corner.x * 2.0 - 1.0, 1.0 - corner.y * 2.0, 0.5, 1.0);
            }

            void fragBake(float4 at : SV_POSITION, out half4 a : SV_Target0, out half4 b : SV_Target1)
            {
                Varyings i = (Varyings)0;
                float2 xz = _BakeShift.xy + (at.xy - 4.0) / 248.0 * (_BakeShift.z * 256.0);
                float2 uv = (xz * _ControlUV.xy * (_BakeHeights_TexelSize.zw - 1.0) + 0.5) * _BakeHeights_TexelSize.xy;
                float h = UnpackHeightmap(_BakeHeights.SampleLevel(sampler_hm_linear_clamp, uv, 0)) * _BakePlace.w;
                i.positionOS = float3(xz.x, h, xz.y);
                i.positionWS = i.positionOS + _BakePlace.xyz;
                i.normalWS = half3(0, 1, 0);
                gPx = ddx(i.positionOS); gPy = ddy(i.positionOS);
                Land(i, true, _BakeShift.w, a, b);
                a.rgb = LinearToSRGB(saturate(a.rgb));   // the block compressor takes the stored values
            }
            ENDHLSL
        }

        // #336: which pages the frame wants (World/GroundBake), drawn small
        Pass
        {
            Name "GroundNeed"
            Tags { "LightMode" = "GroundNeed" }
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertNeed
            #pragma multi_compile_local_vertex _ _LAND_CELLS
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nomatrices nolightprobe nolightmap
            #pragma fragment fragNeed
            #define WOODS_SAMPLER sampler_LinearRepeat   // the layers' own is not in this pass
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "WeatherFog.hlsl"
            #include "IslandGround.hlsl"
            float4 _GroundNeed;   // x a full pixel in one of these, y the turn

            struct NeedVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionOS : TEXCOORD0;
            };

            NeedVaryings vertNeed(TerrainAttr v)
            {
                NeedVaryings o = (NeedVaryings)0;
                TerrainVertex(v);
                o.positionOS = v.positionOS.xyz;
                o.positionCS = LandToHClip(v.positionOS.xyz);
                if (SeabedHidden(v.positionOS.xyz)) o.positionCS = SEABED_NAN;
                return o;
            }

            uint fragNeed(NeedVaryings i) : SV_Target
            {
                gPx = ddx(i.positionOS) * _GroundNeed.x; gPy = ddy(i.positionOS) * _GroundNeed.x;
                return GroundNeed(i.positionOS, i.positionCS.xy, _GroundNeed.y);
            }
            ENDHLSL
        }

        // #336: a page of the steep ground from one side (World/GroundBake): the heights' own grid, the outermost in front
        Pass
        {
            Name "GroundBakeSide"
            Tags { "LightMode" = "GroundBakeSide" }
            ZWrite On
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertSide
            #pragma fragment fragSide
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "WeatherFog.hlsl"
            #include "IslandGround.hlsl"

            float4 _BakeCube;     // the cube's corner on the map, w its side, m
            float4 _BakeGrid;     // x, y the grid's first sample, z samples a step, w steps a side
            float4 _BakeFace;     // xyz the way the wall looks, w m a sample
            float4 _BakeShift;    // w seen from, m
            float4 _BakePlace;    // xyz the terrain's place, w its height scale
            TEXTURE2D(_BakeHeights);
            float4 _BakeHeights_TexelSize;

            struct SideVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionOS : TEXCOORD0;
            };

            SideVaryings vertSide(uint id : SV_VertexID)
            {
                uint quad = id / 6u, k = id % 6u, across = (uint)_BakeGrid.w;
                int2 corner = int2(k == 1u || k == 2u || k == 4u ? 1 : 0, k == 2u || k == 4u || k == 5u ? 1 : 0);
                int2 at = int2(_BakeGrid.xy) + (int2(quad % across, quad / across) + corner) * (int)_BakeGrid.z;
                at = clamp(at, 0, (int2)_BakeHeights_TexelSize.zw - 1);
                float h = UnpackHeightmap(_BakeHeights.Load(int3(at, 0))) * _BakePlace.w;
                SideVaryings o;
                o.positionOS = float3(at.x * _BakeFace.w, h, at.y * _BakeFace.w);
                float3 f = (o.positionOS - _BakeCube.xyz) / _BakeCube.w;
                float2 q = (4.0 + (abs(_BakeFace.x) > 0.5 ? f.zy : f.xy) * 248.0) / 256.0;
                float outer = saturate(0.5 + 0.4 * dot(f - 0.5, _BakeFace.xyz));   // 0 … 1, the outermost 1
            #if !UNITY_REVERSED_Z
                outer = 1.0 - outer;
            #endif
                o.positionCS = float4(q.x * 2.0 - 1.0, 1.0 - q.y * 2.0, outer, 1.0);
                return o;
            }

            void fragSide(SideVaryings v, out half4 a : SV_Target0, out half4 b : SV_Target1)
            {
                gPx = ddx(v.positionOS); gPy = ddy(v.positionOS);
                float2 nb = SAMPLE_TEXTURE2D_LOD(_LandNrm, sampler_LandNrm, v.positionOS.xz * _ControlUV.xy, 0).rg * 2.0 - 1.0;
                // only what GroundFaces takes for this face (N.y under 0.82, 0.4 of the way it looks), and a hair more: a gentle green
                // slope in front must not cover the wall behind
                clip(min(dot(nb, _BakeFace.xz) / max(abs(nb.x) + abs(nb.y), 1e-4) - 0.38, dot(nb, nb) - 0.31));
                Varyings i = (Varyings)0;
                i.positionOS = v.positionOS;
                i.positionWS = v.positionOS + _BakePlace.xyz;
                i.normalWS = half3(0, 1, 0);
                Land(i, true, _BakeShift.w, a, b);
                a.rgb = LinearToSRGB(saturate(a.rgb));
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
            #pragma multi_compile_local_vertex _ _LAND_CELLS
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nomatrices nolightprobe nolightmap
            #pragma fragment fragNothing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            float4 vertShadow(TerrainAttr v, out float cut : SV_ClipDistance0) : SV_POSITION
            {
                TerrainVertex(v);
                cut = BenchCut(_TerrainCut, v.positionOS.xyz);
                if (SeabedNoShadow(v.positionOS.xyz)) return SEABED_NAN;
                float3 positionWS = LandToWorld(v.positionOS.xyz);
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
            #pragma multi_compile_local_vertex _ _LAND_CELLS
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nomatrices nolightprobe nolightmap
            #pragma fragment fragDepth
            #pragma multi_compile_fragment _ _LAND_MELTS

            struct Seen { float4 positionCS : SV_POSITION; float3 at : TEXCOORD0; float cut : SV_ClipDistance0; };
            Seen vertDepth(TerrainAttr v)
            {
                Seen o;
                TerrainVertex(v);
                o.cut = BenchCut(_TerrainCut, v.positionOS.xyz);
                o.at = LandDrawn(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.at);
                if (SeabedHidden(v.positionOS.xyz)) o.positionCS = SEABED_NAN;
                return o;
            }
            half fragDepth(Seen i) : SV_Target { LandMelts(i.at); return i.positionCS.z; }
            ENDHLSL
        }

        // #116 (2026-12-13): the terrain's own depth prepass (Core/TerrainPrepass draws it before the opaques, into the
        // camera's own depth, MSAA or not). The lit pass then shades only what is seen: the GPU throws the hidden pixels
        // away before the fragment (early-Z): hills behind hills, the far side of a slope, the floor. Bench by the island,
        // MSAA 1× with URP's priming: 65 → 42 ms. The position as in ForwardLit; pushed back a hair (Offset) so the
        // lit pass's own depth is never behind it (no holes from the two programs rounding differently).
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
            #pragma vertex vertPre
            #pragma multi_compile_local_vertex _ _LAND_CELLS
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nomatrices nolightprobe nolightmap
            #pragma fragment fragPre
            #pragma multi_compile_fragment _ _LAND_MELTS

            struct Seen { float4 positionCS : SV_POSITION; float3 at : TEXCOORD0; float cut : SV_ClipDistance0; };
            Seen vertPre(TerrainAttr v)
            {
                Seen o;
                TerrainVertex(v);
                o.cut = BenchCut(_TerrainCut, v.positionOS.xyz);
                o.at = LandDrawn(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.at);
                if (SeabedHidden(v.positionOS.xyz)) o.positionCS = SEABED_NAN;
                return o;
            }
            half4 fragPre(Seen i) : SV_Target { LandMelts(i.at); return 0; }
            ENDHLSL
        }

        // #336, the bench only: the part of the land the lit pass leaves (_TerrainLitCut) in one colour, no light
        Pass
        {
            Name "TerrainFlat"
            Tags { "LightMode" = "TerrainFlat" }
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertFlat
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nomatrices nolightprobe nolightmap
            #pragma fragment fragFlat

            float4 vertFlat(TerrainAttr v, out float cut : SV_ClipDistance0) : SV_POSITION
            {
                TerrainVertex(v);
                cut = BenchCut(_TerrainFlatCut, v.positionOS.xyz);
                if (SeabedHidden(v.positionOS.xyz)) return SEABED_NAN;
                return LandToHClip(v.positionOS.xyz);
            }
            half4 fragFlat() : SV_Target { return half4(0.1h, 0.14h, 0.06h, 1.0h); }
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
            #pragma multi_compile_local_vertex _ _LAND_CELLS
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nomatrices nolightprobe nolightmap
            #pragma fragment fragDN
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            struct DNVaryings
            {
                float4 positionCS : SV_POSITION;
                half3 normalWS    : TEXCOORD0;
                float cut         : SV_ClipDistance0;
            };

            DNVaryings vertDN(TerrainAttr v)
            {
                DNVaryings o;
                TerrainVertex(v);
                o.positionCS = LandToHClip(v.positionOS.xyz);
                o.normalWS = LandNormalWS(v.normalOS);
                o.cut = BenchCut(_TerrainCut, v.positionOS.xyz);
                if (SeabedHidden(v.positionOS.xyz)) o.positionCS = SEABED_NAN;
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
