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

        // M19.19 (perf sweep 2026-12-10: the terrain drawn the classic way was 880 of ~2860 draw calls, ≈ 0.6 ms a
        // frame): instanced, as URP's TerrainLit — the patch's vertices from the heightmap texture; the normal is
        // always ours (IslandMap.Normals: Unity's own normal map for the instanced terrain came out flat in the build)
        #ifdef UNITY_INSTANCING_ENABLED
        TEXTURE2D(_TerrainHeightmapTexture);
        float4 _TerrainHeightmapRecipSize;
        float4 _TerrainHeightmapScale;
        #endif
        UNITY_INSTANCING_BUFFER_START(Terrain)
            UNITY_DEFINE_INSTANCED_PROP(float4, _TerrainPatchInstanceData)   // xBase, yBase, skipScale
        UNITY_INSTANCING_BUFFER_END(Terrain)

        struct TerrainAttr
        {
            float4 positionOS : POSITION;
            float3 normalOS   : NORMAL;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        // M19.26 (2026-12-10, PLAN_Perf): the sea floor the sea hides is not drawn. Global, from IslandMap.PushSeabedCut:
        // x = the length of water along the view (m) through which nothing of the floor shows (0 = off; the sea fades
        // the floor out to nothing by there, Ocean.shader), y = sea level, z = 1: the terrain leaves the hidden floor out
        float4 _SeabedCut;
        static float3 gGrid;   // this vertex in the heightmap (x, y) and its patch's step (z), from TerrainVertex

        float3 LandNormalAt(float2 xzOS)
        {
            half2 nb = SAMPLE_TEXTURE2D_LOD(_LandNrm, sampler_LandNrm, xzOS * _ControlUV.xy, 0).rg * 2.0h - 1.0h;
            return normalize(float3(nb.x, sqrt(saturate(1.0 - dot(nb, nb))), nb.y));
        }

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
            if (_LandNrmOn > 0.5) v.normalOS = LandNormalAt(v.positionOS.xz);
        }

        // M19.26: true where the sea hides this vertex of its floor and every vertex around it. The sea (Ocean.shader)
        // fades what is under it by exp(-path * absorption), path >= depth / max(view.y, 0.25): past _SeabedCut.x m of
        // water under 0.2 % of the floor is left. The camera's pass then throws the vertex away (a NaN position drops
        // every triangle that holds it), and the sea reads "nothing under me" there — opaque water, as it was.
        // The depth is the SHALLOWEST of the vertex and its neighbours one and two steps of its patch away, so a
        // triangle goes only when all of it is hidden: no holes in a slope that runs from the shallows into the deep.
        // 15 % on top for the view's slope changing across a triangle. Instanced terrain only (the heightmap texture).
        bool SeabedHidden(float3 positionOS)
        {
            bool hidden = false;
        #ifdef UNITY_INSTANCING_ENABLED
            [branch] if (_SeabedCut.x > 0.0 && _SeabedCut.z > 0.5)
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
                float3 pWS = TransformObjectToWorld(float3(positionOS.x, h * _TerrainHeightmapScale.y, positionOS.z));
                float3 toCam = _WorldSpaceCameraPos - pWS;
                float depth = _SeabedCut.y - pWS.y;
                float up = toCam.y / max(length(toCam), 1e-3);
                hidden = _WorldSpaceCameraPos.y > _SeabedCut.y && depth / max(up, 0.25) > _SeabedCut.x * 1.15;
            }
        #endif
            return hidden;
        }
        #define SEABED_NAN asfloat(0x7FC00000u)

        // #116 (2026-12-13): the land's true height at a pixel, bilinear from the full heightmap — not the LOD mesh's,
        // which is metres off on a coarse patch ("islands detail" medium / low, M11.7) and jumps as the patch changes its
        // LOD. The foreign rock's beds (4–9 m thick) hang on it, so they would move with the LOD. As the normals (M19.18)
        SamplerState sampler_hm_linear_clamp;
        float TrueHeightOS(float2 xzOS, float meshY)
        {
        #ifdef UNITY_INSTANCING_ENABLED
            // the vertex is at sample (sc) × _TerrainHeightmapScale.xz (TerrainVertex): back to the sample, then to its texel centre
            float2 uv = (xzOS / _TerrainHeightmapScale.xz + 0.5) * _TerrainHeightmapRecipSize.xy;
            return UnpackHeightmap(_TerrainHeightmapTexture.SampleLevel(sampler_hm_linear_clamp, uv, 0)) * _TerrainHeightmapScale.y;
        #else
            return meshY;
        #endif
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nomatrices nolightprobe nolightmap
            #pragma fragment frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "WeatherFog.hlsl"

            TEXTURE2D_ARRAY(_AlbedoArr); SAMPLER(sampler_AlbedoArr);
            TEXTURE2D_ARRAY(_NormalArr); SAMPLER(sampler_NormalArr);
            TEXTURE2D(_AOTex); SAMPLER(sampler_AOTex);
            TEXTURE2D(_TreeSpots);   // #333, global: a spot at every crown (IslandMap.CrownSpots)
            float4 _TreeSpot;        // #333, global: x how dark, y to, m
            // the sea's water map (IslandMap.FineWater, global): y = signed distance to the shore, m (negative on land)
            TEXTURE2D(_IslandMapTex); SAMPLER(sampler_IslandMapTex);
            float4 _IslandMapParams;   // xy = world xz of texel (0, 0), z = texels per m, w = texels per side

            #define Attributes TerrainAttr

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 positionOS : TEXCOORD1;   // map-local: the textures stay put on the land wherever the map lies
                half3 normalWS    : TEXCOORD2;
                half fogFactor    : TEXCOORD3;
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                TerrainVertex(v);
                VertexPositionInputs pos = GetVertexPositionInputs(v.positionOS.xyz);
                o.positionCS = pos.positionCS;
                o.positionWS = pos.positionWS;
                o.positionOS = v.positionOS.xyz;
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.fogFactor = ComputeFogFactor(pos.positionCS.z);
                if (SeabedHidden(v.positionOS.xyz)) o.positionCS = SEABED_NAN;
                return o;
            }

            #include "IslandPBR.hlsl"
            #define WOODS_SAMPLER sampler_AlbedoArr
            #include "WoodsFromAbove.hlsl"
            float _WoodsPicture;       // global: 1 — no trees by the player's settings, their picture instead (IslandMap)

            // Value noise −1…1 (no texture): bilinear over hashed lattice corners, smooth-stepped
            float Hash21(float2 p) { p = frac(p * float2(0.1031, 0.1030)); p += dot(p, p.yx + 33.33); return frac((p.x + p.y) * p.x) * 2.0 - 1.0; }
            float ValueNoise(float2 p)
            {
                float2 c = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash21(c), Hash21(c + float2(1, 0)), f.x), lerp(Hash21(c + float2(0, 1)), Hash21(c + float2(1, 1)), f.x), f.y);
            }

            // One variant of a layer's tile: shifted by a random offset and turned by 0/90/180/270° (r). The normal's XY
            // is turned back, so the light stays right. Explicit gradients: the layers (and variants) a pixel takes
            // differ from its neighbours', so the hardware's own derivatives would be wrong at the seams
            #include "IslandLayerAlt.hlsl"
            // the pixel's map xz: the second texture's share comes from it in every projection (walls too)
            static float2 gAltXZ;
            // M19.24: the pixel's map-local height (the foreign rock's beds), how much of a wall it is, and the parallax:
            // the view's way across the current projection's uv per metre of relief (× the pom fade)
            static float gAltY, gSide;
            // #116 (2026-12-13): the foreign rock's share, once a pixel (it was worked out in every layer of every
            // projection, up to 9 times: 4 noises each); its inputs are the pixel's, the same in all of them
            static float gForeign;
            static float2 gParDir;
            static float gPom;

            void SampleVariant(uint l, float2 uv, float2 dx, float2 dy, float2 off, uint r, out half4 albedo, out half2 nxy)
            {
                float2x2 R = r == 0 ? float2x2(1, 0, 0, 1) : r == 1 ? float2x2(0, -1, 1, 0) : r == 2 ? float2x2(-1, 0, 0, -1) : float2x2(0, 1, -1, 0);
                float2 u = mul(R, uv) + off;
                albedo = SAMPLE_TEXTURE2D_ARRAY_GRAD(_AlbedoArr, sampler_AlbedoArr, u, l, mul(R, dx), mul(R, dy));
                half2 n = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NormalArr, sampler_NormalArr, u, l, mul(R, dx), mul(R, dy)).rg * 2.0h - 1.0h;
                nxy = mul(transpose(R), n);
            }

            // One layer, without a visible repeat (PLAN_TerrainAAA.md 1.4, MECHANICS.md M19.6 "Anti-tiling"):
            // - variants (Quilez's "texture repetition", technique 3): a slow noise (≈ 3 tiles) picks, at each place,
            //   a pair of random variants of the tile (offset + quarter turn) and blends them — by height, so the seam
            //   between variants runs round stones rather than through them;
            // - far away the same layer at a 4.3× larger tile is mixed in (up to half from 300 m on): no chequerboard
            //   from the air, and its normal fades to 40 %.
            void SampleLayer(uint l, float2 xz, float2 dx, float2 dy, float far, float near, out half4 albedo, out half3 normalTS)
            {
                float4 st = _LayerST[l];
                float2 uv = xz * st.x, gx = dx * st.x, gy = dy * st.x;
                // M19.24 (PLAN_TerrainAAA 9.1): rock and stony layers close up — offset mapping by the layer's real
                // height (Depth Anything, height_comfy.py): the high parts of the relief shift toward the eye, cracks sink
                [branch] if (gPom > 0.001 && st.w >= 0.8)
                {
                    half hh = SAMPLE_TEXTURE2D_ARRAY_GRAD(_AlbedoArr, sampler_AlbedoArr, uv, l, gx, gy).a;
                    uv += gParDir * ((hh - 0.5) * _Parallax.x * gPom) * st.x;
                }
                float k = (ValueNoise(uv / 3.1 + l * 7.31) * 0.5 + 0.5) * 6.0;
                float ia = floor(k), f = frac(k);
                float2 ha = float2(Hash21(float2(ia, l)), Hash21(float2(ia + 19.0, l))) * 0.5 + 0.5;
                float2 hb = float2(Hash21(float2(ia + 1.0, l)), Hash21(float2(ia + 20.0, l))) * 0.5 + 0.5;
                uint ra = (uint)(ha.x * 3.999), rb = (uint)(hb.x * 3.999);
                // M19.21: each cell takes the rock's base or second texture (IslandLayerAlt.hlsl)
                float4 alt = _LayerAlt[l];
                float share = alt.x >= 0.0 ? RockAltShare(gAltXZ) : 0.0;
                uint sa = RockAltSlice(l, alt, ia, share), sb = RockAltSlice(l, alt, ia + 1.0, share);
                float3 lt = max(_LayerTint[l].rgb, 1e-3);
                half3 ka = sa != l ? (half3)(_AltTint[(sa - 16u) & 15u].rgb / lt) : half3(1, 1, 1);
                half3 kb = sb != l ? (half3)(_AltTint[(sb - 16u) & 15u].rgb / lt) : half3(1, 1, 1);
                half3 kf = alt.x >= 0.0 ? (half3)(_AltTint[((uint)alt.x - 16u) & 15u].rgb / lt) : half3(1, 1, 1);
                half4 aa = 0, ab = 0; half2 na = 0, nb = 0;
                float t = smoothstep(0.25, 0.75, f);
                [branch] if (t < 0.999) SampleVariant(sa, uv, gx, gy, ha * 37.0, ra, aa, na);
                [branch] if (t > 0.001) SampleVariant(sb, uv, gx, gy, hb * 37.0, rb, ab, nb);
                aa.rgb *= ka;
                ab.rgb *= kb;
                // height-aware: the higher of the two shows through first
                t = saturate(t + (ab.a - aa.a) * 0.6 * saturate(t * (1.0 - t) * 4.0));
                albedo = lerp(aa, ab, t);
                half2 n = lerp(na, nb, t);
                // 2026-12-09 (the user: the undergrowth "is pretty but the pattern shows from afar"): what repeats every
                // tile is its large-scale structure — darker and lighter patches a few metres across. Take it out
                // (the tile minus its own mip-8 copy, ≈ 1/8 tile per texel, plus the layer's mean colour): the small
                // leaves stay and the land's large-scale tone comes from the macro variation, which does not repeat
                float flat = _LayerTint[l].a;
                [branch] if (flat > 0.001)
                {
                    float2x2 Ra = ra == 0 ? float2x2(1, 0, 0, 1) : ra == 1 ? float2x2(0, -1, 1, 0) : ra == 2 ? float2x2(-1, 0, 0, -1) : float2x2(0, 1, -1, 0);
                    float2x2 Rb = rb == 0 ? float2x2(1, 0, 0, 1) : rb == 1 ? float2x2(0, -1, 1, 0) : rb == 2 ? float2x2(-1, 0, 0, -1) : float2x2(0, 1, -1, 0);
                    half3 la = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, mul(Ra, uv) + ha * 37.0, sa, 8).rgb;
                    half3 lb = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, mul(Rb, uv) + hb * 37.0, sb, 8).rgb;
                    half3 ma = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, float2(0.5, 0.5), sa, 11).rgb;
                    half3 mb = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, float2(0.5, 0.5), sb, 11).rgb;
                    albedo.rgb = max(0.0h, albedo.rgb + (lerp(ma * ka, mb * kb, t) - lerp(la * ka, lb * kb, t)) * flat);
                }
                [branch] if (far > 0.001)
                {
                    float2 uf = uv * 0.2317 + 0.37;
                    half3 af = 0;
                    [branch] if (share < 0.999) af = SAMPLE_TEXTURE2D_ARRAY_GRAD(_AlbedoArr, sampler_AlbedoArr, uf, l, gx * 0.2317, gy * 0.2317).rgb;
                    // M19.21: the far copy takes the second texture by the place's share (rock layers are not flattened)
                    [branch] if (share > 0.001)
                        af = lerp(af, SAMPLE_TEXTURE2D_ARRAY_GRAD(_AlbedoArr, sampler_AlbedoArr, uf, (uint)alt.x, gx * 0.2317, gy * 0.2317).rgb * kf, share);
                    // a flattened layer takes the far copy flattened too (its patches would come back 4.3× larger)
                    [branch] if (flat > 0.001)
                    {
                        half3 lf = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, uf, l, 8).rgb;
                        half3 mf = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, float2(0.5, 0.5), l, 11).rgb;
                        af = max(0.0h, af + (mf - lf) * flat);
                    }
                    albedo.rgb = lerp(albedo.rgb, af, far * 0.5);
                    n *= 1.0 - 0.6 * far;
                    // coarse-grained layers (the pebbly black sand) smoothed far away: their speckle turns to a
                    // grainy mess from afar (2026-12-09, the user; MECHANICS.md M19.11)
                    float fs = _LayerFar[l].x * far;
                    [branch] if (fs > 0.001)
                    {
                        half3 mean = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, float2(0.5, 0.5), l, 11).rgb;
                        albedo.rgb = lerp(albedo.rgb, mean, fs * 0.85);
                        n *= 1.0 - fs;
                    }
                }
                // close-up detail (PLAN_TerrainAAA 1.6, MECHANICS.md M19.11): the layer's own normal at a 3.7× finer tile,
                // turned, added under ≈ 45 m — the ground keeps a fine grain right under the camera instead of blurring
                [branch] if (near > 0.001)
                {
                    float2 ud = mul(float2x2(0.6, -0.8, 0.8, 0.6), uv) * 3.7 + 0.31;
                    half2 nd = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NormalArr, sampler_NormalArr, ud, t < 0.5 ? sa : sb, gx * 3.7, gy * 3.7).rg * 2.0h - 1.0h;
                    n += mul(float2x2(0.6, 0.8, -0.8, 0.6), nd) * (half)(near * _DetailNormal.x);
                }
                // M19.24 (10.4): beds of another rock in this one, blended by height, tinted halfway to this rock's mean
                uint fl = RockForeignSlice(l);
                [branch] if (fl != 0xFFFFu && _Foreign.x > 0.0)
                {
                    float fsh = gForeign;
                    [branch] if (fsh > 0.01)
                    {
                        float2 uf = uv * 1.13 + 0.71;
                        half4 fa = SAMPLE_TEXTURE2D_ARRAY_GRAD(_AlbedoArr, sampler_AlbedoArr, uf, fl, gx * 1.13, gy * 1.13);
                        half2 fn = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NormalArr, sampler_NormalArr, uf, fl, gx * 1.13, gy * 1.13).rg * 2.0h - 1.0h;
                        // its final mean colour halfway (geometric) between the host's and its own: × √(mHost·tFor / (mFor·tHost)),
                        // worked out once from the layers' mean colours (IslandMap.ForeignTints)
                        fa.rgb *= (half3)_ForeignK[l].rgb;
                        float tf = saturate(fsh + (fa.a - albedo.a) * 0.5 * saturate(fsh * (1.0 - fsh) * 4.0));
                        albedo = lerp(albedo, fa, tf);
                        n = lerp(n, fn, (half)tf);
                    }
                }
                albedo.rgb *= _LayerTint[l].rgb;
                half z = sqrt(saturate(1.0h - dot(n, n)));
                normalTS = half3(n * st.y, z);
            }

            // The three layers at one projection's coordinates, blended by height: albedo, smoothness, tangent normal
            void LayersAt(float2 xz, float2 dx, float2 dy, uint i0, uint i1, uint i2, float w0, float w1, float w2, float far, float near,
                          out half3 albedo, out half smooth, out half3 nTS)
            {
                half4 a0 = 0, a1 = 0, a2 = 0;
                half3 n0 = half3(0, 0, 1), n1 = n0, n2 = n0;
                SampleLayer(i0, xz, dx, dy, far, near, a0, n0);
                SampleLayer(i1, xz, dx, dy, far, near, a1, n1);
                [branch] if (w2 > 0.01)
                {
                    half4 ta; half3 tn;
                    SampleLayer(i2, xz, dx, dy, far, near, ta, tn);
                    a2 = ta; n2 = tn;
                }
                // M19.13 (the user: "the joints of elements that do not match in colour" — bare rock next to green grass
                // read as a cut-out): where rock meets green, the rock takes on the green's colour (moss and soil in its
                // cracks), the more the greener the mix, so the border fades instead of switching
                {
                    bool g0 = i0 == 1u || i0 == 2u || i0 == 15u, g1 = i1 == 1u || i1 == 2u || i1 == 15u, g2 = i2 == 1u || i2 == 2u || i2 == 15u;
                    float gW = (g0 ? w0 : 0.0) + (g1 ? w1 : 0.0) + (g2 ? w2 : 0.0);
                    [branch] if (gW > 0.02 && gW < 0.98)
                    {
                        half3 gA = ((g0 ? a0.rgb * w0 : 0.0h) + (g1 ? a1.rgb * w1 : 0.0h) + (g2 ? a2.rgb * w2 : 0.0h)) / max(gW, 1e-4);
                        // M19.15 (the user: the green on the rocks too dark): 0.65 → 0.3, and toward the green's lighter tone
                        half moss = (half)(saturate(gW * 1.8) * 0.3);
                        gA = lerp(gA, gA * 1.6h, 0.5h);
                        bool r0 = i0 == 3u || i0 == 6u || i0 == 7u, r1 = i1 == 3u || i1 == 6u || i1 == 7u, r2 = i2 == 3u || i2 == 6u || i2 == 7u;
                        // multiply-tint: the rock keeps its cracks and grain, its colour goes the green's way
                        half3 lumG = max(dot(gA, half3(0.3h, 0.59h, 0.11h)), 0.02h);
                        if (r0) a0.rgb = lerp(a0.rgb, gA * (dot(a0.rgb, half3(0.3h, 0.59h, 0.11h)) / lumG), moss);
                        if (r1) a1.rgb = lerp(a1.rgb, gA * (dot(a1.rgb, half3(0.3h, 0.59h, 0.11h)) / lumG), moss);
                        if (r2) a2.rgb = lerp(a2.rgb, gA * (dot(a2.rgb, half3(0.3h, 0.59h, 0.11h)) / lumG), moss);
                    }
                }
                // height blend: the layer standing higher shows through first
                float h0 = w0 + a0.a * _LayerST[i0].w, h1 = w1 + a1.a * _LayerST[i1].w, h2 = w2 + a2.a * _LayerST[i2].w;
                float top = max(h0, max(h1, h2)) - _BlendDepth;
                // a layer with no weight here never shows, however high its stones (saturate(w × 8))
                float b0 = max(h0 - top, 0.0) * saturate(w0 * 8.0);
                float b1 = max(h1 - top, 0.0) * saturate(w1 * 8.0);
                float b2 = max(h2 - top, 0.0) * saturate(w2 * 8.0);
                float bs = max(b0 + b1 + b2, 1e-5);
                b0 /= bs; b1 /= bs; b2 /= bs;
                albedo = a0.rgb * b0 + a1.rgb * b1 + a2.rgb * b2;
                smooth = _LayerST[i0].z * b0 + _LayerST[i1].z * b1 + _LayerST[i2].z * b2;
                nTS = normalize(n0 * b0 + n1 * b1 + n2 * b2);
            }

            half4 frag(Varyings i) : SV_Target
            {
                // --- the three strongest layers here ---
                // The weights are read a little off the pixel, the offset a warped noise (≈ ±16 m over 45 m, ±5 m over
                // 11 m): the borders between layers run ragged instead of along the smooth contours of the 11 m weight
                // grid (first build of the shader: sharp round blobs)
                float2 pxz = i.positionOS.xz;
                float2 warp = float2(ValueNoise(pxz / 45.0), ValueNoise(pxz / 45.0 + 17.3)) * _BorderWarp.x
                            + float2(ValueNoise(pxz / 11.0 + 5.1), ValueNoise(pxz / 11.0 + 41.7)) * _BorderWarp.y;
                float2 cuv = (pxz + warp) * _ControlUV.xy;
                float w[TERRAIN_MAX_LAYERS];
                [unroll] for (int s = 0; s < TERRAIN_SLICES; s++)
                {
                    float4 c = SAMPLE_TEXTURE2D_ARRAY(_ControlArr, sampler_ControlArr, cuv, s);
                    w[4 * s] = c.r; w[4 * s + 1] = c.g; w[4 * s + 2] = c.b; w[4 * s + 3] = c.a;
                }
                // The wet sand at the waterline, from this pixel's own height (2026-12-09, the user: a "chocolate bar" of
                // squares on the wet sand — the band came from the 13.7 m weight texels): white and golden sand turn to
                // the wet layer from _Wet.x m above the sea down to 0.4 m under it; black sand is dark already.
                // M19.12 (the user: "the wet sand only by the water"): and only within _Wet.w m of the shore — low flats
                // inland, under 1.2 m but far from the sea, were wet all over
                // M19.18 (the user: the land flickered while the camera turned, worst at a low sun): the normal from
                // the full heightmap (IslandMap.Normals), not the LOD mesh's vertex normal that jumped with the LOD
                float3 Ng = normalize(i.normalWS);
                [branch] if (_LandNrmOn > 0.5)
                {
                    half2 nb = SAMPLE_TEXTURE2D(_LandNrm, sampler_LandNrm, i.positionOS.xz * _ControlUV.xy).rg * 2.0h - 1.0h;
                    Ng = normalize(float3(nb.x, sqrt(saturate(1.0 - dot(nb, nb))), nb.y));
                }
                float y = i.positionWS.y;
                {
                    float2 wuv = ((i.positionWS.xz - _IslandMapParams.xy) * _IslandMapParams.z + 0.5) / max(_IslandMapParams.w, 1.0);
                    float shoreDist = _IslandMapParams.w > 0.5 ? SAMPLE_TEXTURE2D_LOD(_IslandMapTex, sampler_IslandMapTex, wuv, 0).y : 0.0;
                    float inland = max(0.0, -shoreDist);
                    float wet = saturate((_Wet.x - y) / max(_Wet.y, 0.01)) * saturate((y + 0.4) / 0.4) * _Wet.z
                              * saturate(1.0 - (inland - _Wet.w) / max(_Wet.w * 0.6, 1.0));
                    float take = (w[0] + w[11]) * wet;
                    w[0] *= 1.0 - wet; w[11] *= 1.0 - wet; w[13] += take;
                }
                // M19.15 (CLAUDE.md: no stone textures on the beach or in the surf; the user saw a strip of cobbles at the
                // waterline): the sea floor's pebbles and rock (8, 9) only deeper than 1 m, fully from 2 m — above, they
                // turn to the beach's own sand (the strongest of white, black, golden here)
                {
                    float keep = saturate((-y - 1.0) / 1.0);
                    float moved = (w[8] + w[9]) * (1.0 - keep);
                    w[8] *= keep; w[9] *= keep;
                    uint sl = w[10] > w[0] && w[10] >= w[11] ? 10u : (w[11] > w[0] ? 11u : 0u);
                    [unroll] for (int q = 0; q < TERRAIN_MAX_LAYERS; q++) w[q] += (uint)q == sl ? moved : 0.0;
                }
                // Walls too steep for sand (M19.12; the user's sea stack, half its wall golden sand): a stack or a cliff
                // narrower than a few 13.7 m weight texels takes the beach's and the sea floor's layers up its sides. On
                // ground steeper than ≈ 40° (fully from ≈ 52°) sand, wet sand and the sea-floor layers turn to the
                // island's rock (AO texture G), under water to the algae-grown rock
                {
                    // M19.15 (the user: rock smudges on the beaches): never at the beach — below 0.5 m (the beach's steep berm
                    // at the waterline, the surf, the shallows) the soft layers stay, fully rock only from 2.5 m up
                    float steep = saturate((0.77 - Ng.y) / 0.16) * saturate((y - 0.5) / 2.0);
                    [branch] if (steep > 0.001)
                    {
                        float kind = SAMPLE_TEXTURE2D(_AOTex, sampler_AOTex, i.positionOS.xz * _ControlUV.xy).g;
                        uint rockL = (kind < 0.25 ? 3u : (kind < 0.75 ? 6u : 7u));
                        float moved = 0.0;
                        [unroll] for (int q = 0; q < TERRAIN_MAX_LAYERS; q++)
                        {
                            bool soft = q == 0 || q == 4 || q == 5 || q == 8 || q == 10 || q == 11 || q == 12 || q == 13 || q == 14;
                            float m = soft && (uint)q != rockL ? w[q] * steep : 0.0;
                            moved += m; w[q] -= m;
                        }
                        [unroll] for (int r = 0; r < TERRAIN_MAX_LAYERS; r++) w[r] += (uint)r == rockL ? moved : 0.0;
                    }
                }
                // M19.16 (the user: the walls read as smooth slopes with stone objects stuck in; the references: green on
                // every ledge, bare rock only on the steep faces): where the rock's own relief (TerrainDetail ledges and
                // plates) is a bench, flatter than ≈ 37°, the rock gives way to grass and light undergrowth — per pixel,
                // from the terrain's normal; the 13.7 m weight texels cannot hold a 5 m bench. Not every bench (a slow
                // noise) and not at the beach
                {
                    float rockW = w[3] + w[6] + w[7];
                    [branch] if (rockW > 0.02 && y > 3.0)
                    {
                        float flat = saturate((Ng.y - _Ledge.y) / max(_Ledge.z, 1e-3));
                        float patchy = saturate(0.5 + _Ledge.w * ValueNoise(pxz / 23.0 + 7.7) + 0.35 * ValueNoise(pxz / 7.0 + 2.3));
                        float k = flat * patchy * _Ledge.x;
                        float g = rockW * k;
                        w[3] *= 1.0 - k; w[6] *= 1.0 - k; w[7] *= 1.0 - k;
                        w[1] += g * 0.55; w[15] += g * 0.45;
                    }
                }
                uint i0 = 0, i1 = 0, i2 = 0;
                float w0 = -1, w1 = -1, w2 = -1;
                [unroll] for (int l = 0; l < TERRAIN_MAX_LAYERS; l++)
                {
                    float v = w[l];
                    // branch-free (an if / else-if chain here made fxc emit a read of an unwritten register)
                    bool g0 = v > w0, g1 = v > w1, g2 = v > w2;
                    w2 = g1 ? w1 : (g2 ? v : w2); i2 = g1 ? i1 : (g2 ? (uint)l : i2);
                    w1 = g0 ? w0 : (g1 ? v : w1); i1 = g0 ? i0 : (g1 ? (uint)l : i1);
                    w0 = g0 ? v : w0;             i0 = g0 ? (uint)l : i0;
                }
                w1 = max(w1, 0.0); w2 = max(w2, 0.0);
                float viewDist = distance(i.positionWS, GetCameraPositionWS());
                // 2026-12-10 (PLAN_Perf, the user: "from 600 m"): far away the third layer fades out smoothly over
                // 600–900 m (its share is small and its detail is under a pixel there), and the projections on the walls
                // below sharpen: every pixel then reads 2 layers in 1–2 projections instead of up to 3 in 3
                float farCut = _FarCut.y > _FarCut.x ? smoothstep(_FarCut.x, _FarCut.y, viewDist) : 0.0;
                w2 *= 1.0 - farCut;
                // #116 (2026-12-13): a weak third layer is not read at all — under _FarCut.z of the share it is gone, up to
                // twice that it fades in (no seam). Bench by the island: −2.5 ms; the look the same (the user's check)
                [branch] if (_FarCut.z > 0.0)
                {
                    float c = _FarCut.z;
                    w2 *= smoothstep(c, 2.0 * c, w2 / max(w0 + w1 + w2, 1e-4));
                }
                float sum = max(w0 + w1 + w2, 1e-4);
                w0 /= sum; w1 /= sum; w2 /= sum;

                float2 xz = i.positionOS.xz;
                float far = smoothstep(40.0, 300.0, viewDist);
                float near = 1.0 - smoothstep(_DetailNormal.y * 0.4, _DetailNormal.y, viewDist);
                float3 N = Ng;

                // Projections (PLAN_TerrainAAA.md 1.5): from above on gentle ground; on steep walls (karst towers, cliffs,
                // MECHANICS.md M19.7) from the side, along x and along z weighted by the wall's facing — a planar map
                // from above smeared the texture down a wall into streaks. Between 41° and 57° both blend
                float side = saturate((0.75 - N.y) / 0.2);
                // #116 (2026-12-13): far away the walls from above only — from _FarCut.w / 2 to _FarCut.w m they fade out.
                // −0.6 / −1.8 / −1.5 ms by the shore / mid / far; the walls' white specks far away (#129) go with them
                [branch] if (_FarCut.w > 0.0) side *= 1.0 - smoothstep(_FarCut.w * 0.5, _FarCut.w, viewDist);
                float2 wsXZ = pow(abs(N.xz), 4.0);
                wsXZ /= max(wsXZ.x + wsXZ.y, 1e-5);
                {
                    float c = 0.12 * farCut;   // a weight under c goes to 0, the rest stretches: continuous, no pop
                    side = saturate((side - c) / (1.0 - 2.0 * c));
                    wsXZ = saturate((wsXZ - c) / (1.0 - 2.0 * c));
                    wsXZ /= max(wsXZ.x + wsXZ.y, 1e-5);
                }
                float wTop = 1.0 - side, wX = side * wsXZ.x, wZ = side * wsXZ.y;
                // biplanar (#116, 2026-12-13): the weakest of the three projections is taken out, the other two renormalised —
                // at most two projections a pixel, not three. Screenshots the same as triplanar (the user)
                {
                    float m = min(wTop, min(wX, wZ));
                    wTop -= m; wX -= m; wZ -= m;
                    float sw = max(wTop + wX + wZ, 1e-4);
                    wTop /= sw; wX /= sw; wZ /= sw;
                }
                half3 albedo = 0, nWS = 0; half smooth = 0;
                // derivatives outside the branches (undefined inside them)
                float2 zy = i.positionOS.zy, xy = i.positionOS.xy;
                gAltXZ = xz;
                gAltY = i.positionOS.y;
                gSide = side;
                // the baked AO texture: r AO, g rock kind, b the crowns' cover, a moisture (IslandMap.AmbientOcclusion)
                half4 aoS = SAMPLE_TEXTURE2D(_AOTex, sampler_AOTex, xz * _ControlUV.xy);
                // The forest density "none" (the user: "a texture where there is no wood, not a bare island"): the crowns' picture
                // where the trees would stand, by the map of their crowns. The ground they hide is not worked out: it is the
                // dearest thing in the frame. The shrubs of the glades are drawn as ever
                float3 V = normalize(GetCameraPositionWS() - i.positionWS);
                float2 woodDx = ddx(i.positionWS.xz), woodDy = ddy(i.positionWS.xz);
                Woods woods = (Woods)0;
                half woodFacing = (half)saturate(dot(Ng, V));
                [branch] if (_WoodsPicture > 0.5 && aoS.b > 0.01h)
                {
                    float all = 1e-4;
                    [unroll] for (int a = 0; a < TERRAIN_MAX_LAYERS; a++) all += w[a];
                    half green = (half)saturate((w[1] + w[2] + w[15]) / all * 1.5), sandy = (half)saturate((w[0] + w[10] + w[11]) / all);
                    half stand = saturate(aoS.b * 1.1h);
                    woods = WoodsAt(i.positionWS.xz, woodDx, woodDy, half3(stand * green, 0.0h, stand * sandy), woodFacing);
                    woods.covered = saturate(woods.covered * 1.15h);
                }
                bool bare = woods.covered < 0.97h;
                if (!bare) nWS = (half3)Ng;   // the pixels beside it take its slope too
                gForeign = 0.0;
                [branch] if (bare && _Foreign.x > 0.0 && (RockForeignSlice(i0) != 0xFFFFu || RockForeignSlice(i1) != 0xFFFFu || RockForeignSlice(i2) != 0xFFFFu))
                    gForeign = RockForeignShare(float3(xz.x, TrueHeightOS(xz, i.positionOS.y), xz.y)) * _Foreign.x * (0.45 + 0.55 * side);
                gPom = 1.0 - smoothstep(_Parallax.y * 0.5, _Parallax.y, viewDist);
                float2 dxT = ddx(xz), dyT = ddy(xz), dxX = ddx(zy), dyX = ddy(zy), dxZ = ddx(xy), dyZ = ddy(xy);
                [branch] if (bare && wTop > 0.02)
                {
                    half3 a; half sm; half3 nt;
                    gParDir = V.xz / max(dot(V, N), 0.25);
                    LayersAt(xz, dxT, dyT, i0, i1, i2, w0, w1, w2, far, near, a, sm, nt);
                    float3 T = normalize(cross(N, float3(0, 0, 1)));   // u along +x, v along +z
                    float3 B = cross(T, N);
                    albedo += a * wTop; smooth += sm * wTop; nWS += (T * nt.x + B * nt.y + N * nt.z) * wTop;
                }
                [branch] if (bare && wX > 0.02)   // a wall facing ±x: u along z, v up
                {
                    half3 a; half sm; half3 nt;
                    gParDir = V.zy / max(abs(V.x), 0.25);
                    LayersAt(zy, dxX, dyX, i0, i1, i2, w0, w1, w2, far, near, a, sm, nt);
                    float3 T = normalize(float3(0, 0, 1) - N * N.z), B = normalize(float3(0, 1, 0) - N * N.y);
                    albedo += a * wX; smooth += sm * wX; nWS += (T * nt.x + B * nt.y + N * nt.z) * wX;
                }
                [branch] if (bare && wZ > 0.02)   // a wall facing ±z: u along x, v up
                {
                    half3 a; half sm; half3 nt;
                    gParDir = V.xy / max(abs(V.z), 0.25);
                    LayersAt(xy, dxZ, dyZ, i0, i1, i2, w0, w1, w2, far, near, a, sm, nt);
                    float3 T = normalize(float3(1, 0, 0) - N * N.x), B = normalize(float3(0, 1, 0) - N * N.y);
                    albedo += a * wZ; smooth += sm * wZ; nWS += (T * nt.x + B * nt.y + N * nt.z) * wZ;
                }
                float wAll = max(wTop * (wTop > 0.02) + wX * (wX > 0.02) + wZ * (wZ > 0.02), 1e-4);
                albedo /= wAll; smooth /= wAll;
                // #295: under closed crowns the floor stays dark — the drifts of dry leaves and the dry tint below only
                // in the open (they lit the ground between the trees like a lawn)
                // (× 1.8: the crowns' discs cover ≈ half of a wood at its density — a wood is shade all through, gaps too)
                half crownShade = saturate(aoS.b);   // #295: × 1.8 dropped — at 3 × the trees the crowns cover the ground themselves; the user: «too dark under the trees»
                [branch] if (_WoodsPicture > 0.5) crownShade *= (half)saturate((w[1] + w[2] + w[15]) * 1.5);   // no palms, no shade of theirs on the sand
                half openSky = 1.0h - 0.8h * crownShade;
                // M19.17 (the user: the forest floor "very saturated and too patterned from above"): drifts of dry leaves and
                // bare earth over it, ≈ 6–15 m patches of a brown version of the same texture (its grain stays), so the
                // ferns' tile no longer repeats over whole slopes
                {
                    float fs = (i0 == 2u ? w0 : 0.0) + (i1 == 2u ? w1 : 0.0) + (i2 == 2u ? w2 : 0.0);
                    [branch] if (fs > 0.02 && _ForestFloor.x > 0.0)
                    {
                        float n = 0.6 * ValueNoise(xz / 13.0 + 31.7) + 0.4 * ValueNoise(xz / 4.7 + 8.9);
                        half lum = dot(albedo, half3(0.3h, 0.59h, 0.11h));
                        half3 dry = lum * half3(1.55h, 1.05h, 0.6h);
                        albedo = lerp(albedo, dry, (half)(fs * saturate(n * 1.6 + 0.1) * _ForestFloor.x) * openSky);
                    }
                }
                // M19.16 (the user: the rock stands out of the green — one flat dark tone): weather streaks down rock walls,
                // lighter and darker bands ≈ 2–6 m wide running down the face ≈ 30 m, as rain stains real cliffs
                {
                    float rockShare = ((i0 == 3u || i0 == 6u || i0 == 7u) ? w0 : 0.0) + ((i1 == 3u || i1 == 6u || i1 == 7u) ? w1 : 0.0)
                                    + ((i2 == 3u || i2 == 6u || i2 == 7u) ? w2 : 0.0);
                    float sk = side * rockShare * _Streaks.x;
                    [branch] if (sk > 0.002)
                    {
                        float along = wsXZ.x * i.positionOS.z + wsXZ.y * i.positionOS.x;
                        float st = 0.65 * ValueNoise(float2(along / 4.5, y / 32.0 + 3.1)) + 0.35 * ValueNoise(float2(along / 1.7 + 9.2, y / 11.0));
                        albedo *= (half)(1.0 + sk * st);
                    }
                }

                SurfaceData sd = (SurfaceData)0;
                sd.albedo = albedo;
                // macro variation (1.4): two slow noises (≈ 600 m and 170 m) — the land brighter / darker by up to ±20 %
                // and a little drier (warmer) or lusher (cooler) in broad patches, so no two hillsides are the same tone
                {
                    float m1 = ValueNoise(xz / 600.0 + 3.7), m2 = ValueNoise(xz / 170.0 + 11.1), m3 = ValueNoise(xz / 420.0 + 23.9);
                    sd.albedo *= 1.0 + _MacroVar.x * (0.65 * m1 + 0.35 * m2);
                    sd.albedo *= lerp(half3(1, 1, 1), half3(1.07, 1.0, 0.86), saturate(m3) * _MacroVar.y);
                    sd.albedo *= lerp(half3(1, 1, 1), half3(0.92, 1.02, 0.95), saturate(-m3) * _MacroVar.y);
                }
                float wSum = 0;
                [unroll] for (int q = 0; q < TERRAIN_MAX_LAYERS; q++) wSum += w[q];
                // Sub-biomes (MECHANICS.md M19.29): the AO texture's alpha is how wet the ground is (IslandMap: the
                // windward side and the cloudy tops wet, the lee dry, each island its own climate, wetter along the
                // river courses). Green ground (grass, forest floor, litter) turns to straw where it is dry and to a
                // dark lush green where it is wet; the border is broken by a 60 m noise so it is not a smooth gradient
                float ecoM = aoS.a + 0.16 * (ValueNoise(xz / 60.0 + 41.3) - 0.5) * _Eco.x;
                float ecoDry = saturate((0.5 - ecoM) * 2.4) * _Eco.x, ecoWet = saturate((ecoM - 0.5) * 2.4) * _Eco.x;
                {
                    float greenW = saturate((w[1] + w[2] + w[15]) / max(wSum, 1e-4));
                    sd.albedo *= lerp(half3(1, 1, 1), half3(1.42, 1.12, 0.6), (half)(ecoDry * greenW) * openSky);
                    sd.albedo *= lerp(half3(1, 1, 1), half3(0.74, 0.9, 0.78), (half)(ecoWet * greenW));
                    // the hue of the scanned trees' leaves at the same brightness
                    sd.albedo = lerp(sd.albedo, dot(sd.albedo, half3(0.2126h, 0.7152h, 0.0722h)) * half3(0.68h, 1.14h, 0.42h), (half)(greenW * _GroundTone));
                }
                // Forest from afar (v11, PLAN_MapGen next step 3, PLAN_TerrainAAA 7.1; MECHANICS.md M19.9): from 250 m out
                // to 900 m the forest floor gives way to a canopy seen from above — dark olive crowns (the references,
                // sRGB ≈ 71/94/55, darker in the gaps), lumpy at ≈ 9 and 3.5 m, lit by their own bumps. The tree models
                // stand there too (up to 4.5 km); this fills the gaps between them, so a wooded hill reads as one
                // mass of crowns instead of trees on a lawn.
                float forestW = saturate((w[2] + w[15]) / max(wSum, 1e-4) * 1.25);
                // M19.29: dry woods are open — no closed canopy over them from afar, and what there is is olive
                float canopy = smoothstep(250.0, 900.0, viewDist) * forestW * (1.0 - side) * _Canopy.x * (1.0 - 0.2 * ecoDry * _Eco.y);   // #333: 0.7 → 0.2, the dry woods are thicker now
                [branch] if (canopy > 0.001)
                {
                    float2 cp = xz + 13.7;
                    float l1 = ValueNoise(cp / 9.0), l2 = ValueNoise(cp / 3.5 + 5.3);
                    float lump = 0.6 * l1 + 0.4 * l2;
                    half3 crown = lerp(half3(0.072h, 0.105h, 0.058h), half3(0.045h, 0.070h, 0.025h), (half)_GroundTone) * (half)(0.75 + 0.45 * lump);
                    crown *= lerp(half3(1, 1, 1), half3(1.5, 1.22, 0.8), (half)(ecoDry * _Eco.y));
                    crown *= lerp(half3(1, 1, 1), half3(0.8, 0.92, 0.88), (half)(ecoWet * _Eco.y));
                    sd.albedo = lerp(sd.albedo, crown, canopy);
                    smooth = lerp(smooth, 0.04, canopy);
                    // the crowns' bumps: gradient of the same noise
                    float e = 1.2;
                    float gxn = ValueNoise((cp + float2(e, 0)) / 9.0) - ValueNoise((cp - float2(e, 0)) / 9.0);
                    float gzn = ValueNoise((cp + float2(0, e)) / 9.0) - ValueNoise((cp - float2(0, e)) / 9.0);
                    nWS = normalize(nWS) + half3(-gxn, 0, -gzn) * (half)(2.2 * canopy);
                }
                // #333 (the user: "the glades are still mint"; the far islands' picture is the pattern): less blue and red
                sd.albedo *= lerp(half3(1, 1, 1), (half3)_GladeTint.rgb, (half)saturate((w[1] + w[2] + w[15]) / max(wSum, 1e-4)));
                // Baked AO (IslandMap.AmbientOcclusion; PLAN_TerrainAAA 7.4, MECHANICS.md M19.11): valleys and the feet of
                // walls darker, also in the colour, so they read under an overcast sky too
                half ao = aoS.r;
                sd.albedo *= lerp(1.0h, ao, (half)_AOStrength.y);
                sd.smoothness = smooth;
                sd.occlusion = lerp(1.0h, ao, (half)_AOStrength.x);
                // M19.24 (PLAN_TerrainAAA 9.6): under the crowns (AO texture B: their cover, IslandMap.AmbientOcclusion) the
                // sky is hidden — less ambient, a little darker colour, everywhere; the sun in dappled patches (≈ 3 m) only
                // beyond the real shadows' reach (trees cast their own nearer), not where the canopy texture is drawn
                {
                    half cover = crownShade * (half)(1.0 - canopy);
                    half dull = (half)(saturate(w[1] / max(wSum, 1e-4)) * _GrassDull) * (1.0h - cover);
                    sd.albedo = lerp(sd.albedo, dot(sd.albedo, half3(0.2126h, 0.7152h, 0.0722h)) * half3(0.78h, 0.9h, 0.36h), dull);
                    sd.occlusion *= 1.0h - cover * (half)_CanopyShade.x;
                    // #333 (photographs of Praslin, Dominica): under the crowns litter and earth, not grass — the ground's own
                    // light and dark kept, its colour brown
                    half soil = cover * (half)(saturate((w[1] + w[2] + w[15]) / max(wSum, 1e-4)) * _ForestSoil);
                    sd.albedo = lerp(sd.albedo, dot(sd.albedo, half3(0.2126h, 0.7152h, 0.0722h)) * half3(1.9h, 1.08h, 0.55h), soil);
                    sd.albedo *= 1.0h - cover * (half)_CanopyShade.y;
                    // (the user: one shadow for the whole wood, by the map of its density, not tree by tree): at every distance,
                    // under the far canopy's colour too; a tree's own shadow nearer lies in it
                    gSunShade = 1.0h - smoothstep(0.1h, 0.75h, crownShade) * (half)_FloraShade.w;
                    // #333 (the user: spots for shadows to ≈ 500 m): where the trees' real shadows end the spots begin. Shifted
                    // from the sun by the crown's lower and upper half, so a low sun draws them out
                    half spotFade = (half)(_TreeSpot.x * smoothstep(0.0, 1.0, saturate((viewDist - _FloraShade.x) * _FloraShade.y))
                                         * (1.0 - smoothstep(_TreeSpot.y * 0.7, _TreeSpot.y, viewDist)) * (_WoodsPicture > 0.5 ? 0.0 : 1.0));
                    float2 sdx = ddx(xz) * _ControlUV.xy, sdy = ddy(xz) * _ControlUV.xy;
                    [branch] if (spotFade > 0.01h)
                    {
                        float2 off = _MainLightPosition.xz / max(_MainLightPosition.y, 0.25);
                        half spot = SAMPLE_TEXTURE2D_GRAD(_TreeSpots, sampler_AOTex, (xz + off * 5.0) * _ControlUV.xy, sdx, sdy).r
                                  + SAMPLE_TEXTURE2D_GRAD(_TreeSpots, sampler_AOTex, (xz + off * 11.0) * _ControlUV.xy, sdx, sdy).r;
                        gSunShade = min(gSunShade, 1.0h - spot * 0.5h * spotFade);   // the darker of the two, not both
                    }
                }
                sd.alpha = 1.0h;

                InputData d = (InputData)0;
                d.positionWS = i.positionWS;
                d.positionCS = i.positionCS;
                d.normalWS = normalize(nWS);
                // specular anti-aliasing (as ShipSurface, Kaplanyan & Hoffman 2016): no glittering pebbles far away
                {
                    float3 dndx = ddx(d.normalWS), dndy = ddy(d.normalWS);
                    float variance = 0.25 * (dot(dndx, dndx) + dot(dndy, dndy));
                    float kernel = min(2.0 * variance, 0.18);
                    float ar = PerceptualRoughnessToRoughness(1.0 - sd.smoothness);
                    sd.smoothness = 1.0 - RoughnessToPerceptualRoughness(sqrt(saturate(ar * ar + kernel)));
                }
                d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                d.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                d.fogCoord = InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogFactor);
                d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                d.bakedGI = SampleSH(d.normalWS);
                d.shadowMask = half4(1, 1, 1, 1);

                half4 color = 0.0h;
                [branch] if (bare) color = TerrainFragmentPBR(d, sd);
                [branch] if (woods.covered > 0.0h)
                {
                    half cloud = CloudShadow(i.positionWS);
                    half3 wood = WoodsLit(woods, V, woodFacing, _MainLightColor.rgb * CloudGapTint(cloud) * cloud, SampleSH((half3)(V * 0.2 + float3(0, 0.87, 0))),
                                          max(length(abs(woodDx) + abs(woodDy)), 0.01), 1.0h);
                    color.rgb = lerp(color.rgb, wood, woods.covered);
                }
                color.rgb = LandFog(LandVapour(color.rgb, d.positionWS), d.viewDirectionWS, d.fogCoord);   // M19.18: greyer, thinner haze on the land (WeatherFog.hlsl)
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
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nomatrices nolightprobe nolightmap
            #pragma fragment fragNothing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            float4 vertShadow(TerrainAttr v) : SV_POSITION
            {
                TerrainVertex(v);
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
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nomatrices nolightprobe nolightmap
            #pragma fragment fragDepth

            float4 vertDepth(TerrainAttr v) : SV_POSITION
            {
                TerrainVertex(v);
                if (SeabedHidden(v.positionOS.xyz)) return SEABED_NAN;
                return TransformObjectToHClip(v.positionOS.xyz);
            }
            half fragDepth(float4 positionCS : SV_POSITION) : SV_Target { return positionCS.z; }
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
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nomatrices nolightprobe nolightmap
            #pragma fragment fragPre

            float4 vertPre(TerrainAttr v) : SV_POSITION
            {
                TerrainVertex(v);
                if (SeabedHidden(v.positionOS.xyz)) return SEABED_NAN;
                return GetVertexPositionInputs(v.positionOS.xyz).positionCS;
            }
            half4 fragPre() : SV_Target { return 0; }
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
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nomatrices nolightprobe nolightmap
            #pragma fragment fragDN
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            struct DNVaryings
            {
                float4 positionCS : SV_POSITION;
                half3 normalWS    : TEXCOORD0;
            };

            DNVaryings vertDN(TerrainAttr v)
            {
                DNVaryings o;
                TerrainVertex(v);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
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
