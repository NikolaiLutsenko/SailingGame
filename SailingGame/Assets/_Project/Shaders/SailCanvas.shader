Shader "SailingGame/SailCanvas"
{
    // Sailcloth for any ship (driven by ShipSails). One sheet drawn from both sides.
    //  - Canvas look: vertical panels with seams and stitching, tabling along the edges, corner patches,
    //    reef bands (square sails), weave, weather stains that grow toward the foot.
    //  - Light through the cloth: sunlight behind the sail glows through it, warmer, with seams, bands and
    //    edges showing dark (double cloth). Strongest when looking toward the sun.
    //  - Fine shape the mesh is too coarse for, as a normal perturbation: scallops between the robands at the
    //    yard, tension creases from the clews, slack folds, and small wind ripples running across the canvas.
    // UV0 = metres (x along the edge the sail hangs from, y away from it); UV1 = the same 0..1.
    // Per-sail values come from a MaterialPropertyBlock: _SailState, _SailFlow, _SailSize.
    //  - Damage: shot holes where balls went through (_SailHoles, UV metres) with ragged, scorched edges, and general
    //    wear growing with _SailDamage (0..1, from the mast's health): holes, rips along the panels, frayed free edges,
    //    soot. Holes are cut in every pass, so light and shadows go through them.
    //  - Sail set (ShipSails.ApplySet, MECHANICS.md -> M2.4): canvas colour, a weathering map (Flux, Resources/SailSets) laid
    //    at several metres per tile, cloths replaced with newer, lighter canvas, and sewn-on patches (double cloth: they
    //    show darker against the sun).
    Properties
    {
        _Color ("Canvas Colour", Color) = (0.86, 0.81, 0.71, 1)
        [HideInInspector] _LocalSailShadowMap ("Local sail shadow", 2D) = "black" {}
        [HideInInspector] _LocalSailShadowFarMap ("Local sail shadow, lower resolution", 2D) = "black" {}
        _PanelWidth ("Panel Width (m)", Range(0.3, 1.2)) = 0.6
        _Dirt ("Weather Stains", Range(0, 1)) = 0.15
        _Translucency ("Light Through The Cloth", Range(0, 1)) = 0.45
        _TransColor ("Colour Of Light Through The Cloth", Color) = (1.0, 0.86, 0.62, 1)
        _ForwardGlow ("Glow Looking Toward The Sun", Range(0, 4)) = 1.0
        _ShadeSide ("Sky Light On The Shaded Side", Range(0, 1)) = 0.6
        _Wrap ("Soft Light Wrap (cloth)", Range(0, 1)) = 0.3
        _Scatter ("Sunlight Scattered Inside The Cloth", Range(0, 1)) = 0.12
        _ShadowFloor ("Light Left In Shadow (through other sails, sky)", Range(0, 1)) = 0.4
        _SkyLight ("Sky Light Strength (the rig and other sails hide part of the sky)", Range(0, 1.5)) = 1
        _ShadowSoftness ("Shadow Edge Softness (m)", Range(0, 2)) = 0.7
        _Sheen ("Cloth Sheen", Range(0, 0.3)) = 0.06
        _Detail ("Wrinkles / Ripples Strength", Range(0, 3)) = 1
        _DetailFade ("Detail Fade Distance (m)", Range(20, 400)) = 160
        [NoScaleOffset] _ClothArray ("Cloth Detail (CC0 linen: R bright, G rough, B AO, A height)", 2DArray) = "" {}
        _ClothSlice ("Cloth Slice (-1 = none)", Float) = -1
        _ClothScale ("Cloth Metres Per Tile", Float) = 0.6
        _ClothStrength ("Cloth Weave Strength", Range(0, 1)) = 0.5
        [NoScaleOffset] _WeatherTex ("Weathering Map (linear, 0.5 = no change)", 2D) = "grey" {}
        _WeatherScale ("Weathering Metres Per Tile", Float) = 7
        _WeatherStrength ("Weathering Strength", Range(0, 3)) = 0
        _PanelVar ("Tone Difference Between Cloths", Range(0, 0.3)) = 0.06
        _NewCloths ("Share Of Cloths Replaced With New Canvas", Range(0, 0.5)) = 0
        _Patches ("Share Of Sewn-On Patches", Range(0, 0.5)) = 0
        _SetSeed ("Set Seed (per ship)", Float) = 0
        _WeatherPatchy ("Weathering In Patches (0 = even, 1 = clean and stained areas)", Range(0, 1)) = 0.8
        [NoScaleOffset] _WeaveTex ("Sailcloth Weave (linear, 0.5 = no change)", 2D) = "grey" {}
        _WeaveScale ("Weave Metres Per Tile", Float) = 0.035
        _WeaveStrength ("Weave Strength", Range(0, 1)) = 0.35
        _Yarn ("Uneven Hand-Spun Yarn (streaks along the threads)", Range(0, 0.15)) = 0.05
        _FurlWrinkles ("Furled Sail Wrinkles (baked from the frigate model)", Range(0, 2)) = 1

        [HideInInspector] _SailState ("State", Vector) = (0, 0.25, 0, 1)  // slack, ripple, seed, fill
        [HideInInspector] _SailTriangle ("Triangular Cloth", Vector) = (0, 0, 0, 0)
        [HideInInspector] _SailCornerEdges ("Cloth Edge Lengths", Vector) = (0, 0, 0, 0)
        [HideInInspector] _SailFlow ("Flow", Vector) = (1, 0, 0, 0)       // wind direction across the canvas (UV metres)
        [HideInInspector] _SailSize ("Size", Vector) = (10, 8, 0, 1)      // width, height (m), kind (0 square), deployed
    }

    HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "RigFade.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _Color;
            float _PanelWidth;
            half _Dirt;
            half _Translucency;
            half4 _TransColor;
            half _ForwardGlow;
            half _ShadeSide;
            half _Wrap;
            half _Scatter;
            half _ShadowFloor;
            half _SkyLight;
            float _ShadowSoftness;
            half _Sheen;
            half _Detail;
            float _DetailFade;
            half _ClothSlice;
            float _ClothScale;
            half _ClothStrength;
            float _WeatherScale;
            half _WeatherStrength;
            half _PanelVar;
            half _NewCloths;
            half _Patches;
            float _SetSeed;
            half _WeatherPatchy;
            float _WeaveScale;
            half _WeaveStrength;
            half _Yarn;
            half _FurlWrinkles;
            float4 _SailState;
            float4 _SailFlow;
            float4 _SailSize;
            float4 _SailTriangle; // clew along the stay, altitude to the stay, altitudes to the foot and leech
            float4 _SailCornerEdges; // head, foot, left side, right side
        CBUFFER_END

        TEXTURE2D_ARRAY(_ClothArray); SAMPLER(sampler_ClothArray);
        TEXTURE2D(_WeatherTex); SAMPLER(sampler_WeatherTex);
        TEXTURE2D(_WeaveTex); SAMPLER(sampler_WeaveTex);
        // Global (ShipSails.SetFurlWrinkles): the wrinkles of a furled sail, baked by Editor/SailWrinkleBaker. R = slope
        // along the yard, G = slope round the roll (per turn), B = height; FurlTile metres of yard a tile, one turn round
        TEXTURE2D(_SailFurlTex); SAMPLER(sampler_SailFurlTex);
        float _SailFurlOn;
        #define FURL_TILE 6.0           // SailWrinkleBaker.TileMetres
        #define FURL_SLOPE_ALONG 1.0    // SailWrinkleBaker.SlopeAlong
        #define FURL_SLOPE_ROUND 12.0   // SailWrinkleBaker.SlopeRound
        #define FURL_HEIGHT 0.1         // SailWrinkleBaker.HeightRange
        #define RELIEF_NEAR 80.0        // m: nearer, the cloth's relief by three looks (frag)
        #define ROLL_TURNS 1.15         // SailShapeJob.RollTurns: turns of the roll from the foot to the head

        // Per sail (property block), outside the material buffer: shot holes and wear
        float4 _SailHoles[16];   // xy = centre (UV metres), z = radius (m), w = stretch (a long rip: chain shot)
        float _SailHoleCount;
        float _SailDamage;
        float _SailFar;     // Fade small holes out of the shadow between ShipSails' distance thresholds.
        float _SailLamps;   // her ship's place among the lanterns (NightGlow.hlsl) + 1; 0 = none

        float Hash21(float2 p)
        {
            p = frac(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return frac(p.x * p.y);
        }

        float4 _ShipWet;    // x: how wet the weather has made her, 0..1; y: how hard it rains (Weather/WetSurfaces)

        float Noise(float2 p)
        {
            float2 i = floor(p), f = frac(p);
            float a = Hash21(i), b = Hash21(i + float2(1, 0)), c = Hash21(i + float2(0, 1)), d = Hash21(i + 1);
            float2 u = f * f * (3 - 2 * f);
            return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
        }

        // Fractal noise 0..1: big shapes with ragged, frayed detail on their edges
        float Fbm(float2 p, int octaves = 5)
        {
            float v = 0.0, w = 0.5, sum = 0.0;
            [unroll] for (int o = 0; o < 5; o++)
            {
                if (o >= octaves) break;
                v += Noise(p) * w;
                sum += w;
                p = float2(p.x * 1.6 - p.y * 1.2, p.x * 1.2 + p.y * 1.6) + 17.3;   // x2, turned: no grid
                w *= 0.5;
            }
            return v / sum;
        }

        // How far a point of the canvas is from being torn away: < 0 = a hole (cut it), small = the torn edge.
        // m = UV metres, n01 = UV 0..1, size = canvas size (m), seed = per sail
        /// Metres of the surface per metre of the cloth (UV m) along the more drawn-out of the cloth's two directions;
        /// 1 = true. Measured per axis (both together missed cloth drawn out one way only)
        float ClothStretch(float2 m, float3 posWS)
        {
            float3 dpx = ddx(posWS), dpy = ddy(posWS);
            float2 dmx = ddx(m), dmy = ddy(m);
            float det = dmx.x * dmy.y - dmy.x * dmx.y;
            float3 alongU = dpx * dmy.y - dpy * dmx.y;      // * 1/det: surface per UV metre along m.x
            float3 alongV = dpy * dmx.x - dpx * dmy.x;      // along m.y
            return sqrt(max(dot(alongU, alongU), dot(alongV, alongV))) / max(abs(det), 1e-12);
        }

        /// The sail's kind: 0 square, 1 staysail, 2 spanker (_SailSize.z, less the 4 of one furled in its own canvas)
        float SailKindOf() { float z = _SailSize.z; return z > 3.5 ? z - 4.0 : z; }

        /// How much of the cloth here is furled, 0..1: a square sail rolled on its yard (SailShapeJob.RollOf), a fore-and-aft
        /// sail's cloth still in its heap (_SailSize.z + 4, SailShapeJob.InHeap). Over 0.5 = the roll is no target either
        /// (a square sail is hit from 0.3 set, SailShapeJob.HitShare: the same point)
        float FurlCover(float2 n01)
        {
            float d = _SailSize.w, z = _SailSize.z;
            if (z < 0.5) return cos(1.5707963 * saturate(d / 0.45));       // SailShapeJob.UnrollShare
            if (z < 3.5) return 0.0;
            float heap = smoothstep(d - 0.04, d + 0.04, 0.04 + 0.92 * (1.0 - n01.x));
            // SailShapeJob.StaysailTuckShare: the last loose cloth eases into the closed heap.
            return z < 5.5 ? lerp(heap, 1.0, 1.0 - smoothstep(0.0, 0.055, d)) : heap;
        }

        /// Damage on furled cloth (MECHANICS.md M7.4): no holes through it, a few dark torn and scorched patches on it
        /// instead, more the worse the sail is hurt; where they lie is not where the shot went (it need not be)
        float FurlScars(float2 m, float2 n01, bool alongY, float seed)
        {
            float lvl = saturate(max(_SailDamage, _SailHoleCount / 10.0));
            if (lvl < 0.01) return 0.0;
            float2 c = alongY ? float2(m.y, n01.x) : float2(m.x, n01.y);       // along the roll (m), round it (share of the sail)
            float2 g = float2(c.x / 1.4, c.y * ROLL_TURNS * 4.0);             // cells: 1.4 m along, a quarter of a turn round
            float2 cell = floor(g), f = frac(g);
            if (Hash21(cell + seed * 5.1) > lvl * 0.55) return 0.0;
            float2 ctr = 0.3 + 0.4 * float2(Hash21(cell + 2.3 + seed), Hash21(cell + 7.9 + seed));
            float r = 0.15 + 0.17 * Hash21(cell + 4.4);                       // m
            float dd = length((f - ctr) * float2(1.4, 0.8)) / r + (Noise(m * 6.0 + seed) - 0.5) * 0.6;
            return 1.0 - smoothstep(0.75, 1.0, dd);
        }

        /// What is left of a sail in rags (MECHANICS.md M2.11), nothing else: the shadow of a far ship (no holes, no
        /// rips: the cloth's shadow is blurred over more than they are there)
        float RagsKeep(float2 m, float2 n01, float2 size, float seed)
        {
            float rags = _SailFlow.z;
            if (rags <= 0.01) return 1.0;
            float sx = m.x + (Noise(float2(m.y * 0.9, seed * 9.0 + m.x * 0.15)) - 0.5) * 0.9;
            float left = 1.1 * pow(abs(Noise(float2(sx * 0.55, seed * 13.0))), 1.6) + 0.3 * Noise(float2(sx * 2.6, seed * 7.0)) - 0.02;
            return (lerp(1.3, left, rags) - n01.y) * size.y;
        }

        float CanvasKeep(float2 m, float2 n01, float2 size, float seed)
        {
            float keep = 4.0;
            int count = (int)_SailHoleCount;
            [loop] for (int k = 0; k < 16; k++)
            {
                if (k >= count) break;
                float4 h = _SailHoles[k];
                float2 d = m - h.xy;
                float r = max(h.z, 0.01);
                float lenUp = min(r * max(h.w, 1.0) * 1.5, 4.0);
                if (dot(d, d) > 3.0 * (lenUp + r) * (lenUp + r)) continue;   // most of the canvas is far from any hole
                float hk = Hash21(float2(k * 1.7, seed));
                // Canvas gives along its threads: a small ragged hole and tears running from it up and down the cloth, shorter
                // ones across; a chain shot rips one long gash any way
                float ang = h.w > 1.5 ? hk * 6.2831853 : (hk - 0.5) * 0.7;
                float2 dir = float2(sin(ang), cos(ang));
                float2 q = float2(dot(d, float2(dir.y, -dir.x)), dot(d, dir));
                float rag = Noise(q / r * 2.6 + float2(k * 7.1, seed * 3.0));
                float core = length(q) - r * (0.25 + 0.4 * rag);
                q.x += (rag - 0.5) * r * 0.35;
                float y1 = abs(q.y - lenUp * 0.5 * (frac(hk * 13.7) - 0.5)), x1 = abs(q.x - r * (frac(hk * 29.1) - 0.5));
                float lenX = r * (0.4 + 0.9 * frac(hk * 5.3));
                float up = max(abs(q.x) - r * 0.3 * (1.0 - y1 / lenUp), y1 - lenUp);
                float over = max(abs(q.y) - r * 0.2 * (1.0 - x1 / lenX), x1 - lenX);
                keep = min(keep, min(core, min(up, over)) * 4.0);
            }
            float D = _SailDamage, pierced = _SailFlow.w;
            if (pierced > 0.01)
            {
                // Shot holes, the more the worse she was ever hit (not patched at sea): small ragged ones, the cloth round
                // them whole
                float2 hc = m / 1.9;
                hc.x += 0.5 * Hash21(float2(floor(hc.y), seed * 3.0));
                float2 hid = floor(hc);
                float h0 = Hash21(hid + seed * 29.0);
                if (h0 < pierced * 0.85)
                {
                    float2 at = (frac(hc) - 0.5 - 0.5 * float2(frac(h0 * 37.7) - 0.5, frac(h0 * 83.3) - 0.5)) * 1.9;
                    float far = length(at);
                    if (far < 0.6)
                    {
                        float hr = 0.09 + 0.17 * frac(h0 * 151.1);
                        keep = min(keep, (far - hr * (0.7 + 0.6 * Noise(at * 9.0 + h0 * 40.0))) * 4.0);
                    }
                }
            }
            if (D > 0.01)
            {
                // Torn up only when badly hurt
                D = saturate((D - 0.35) / 0.65);
                // Wear: rips between the threads here and there, more and wider with the damage
                float2 c = float2(m.x / 1.3, m.y / 3.4);
                c.y += Hash21(float2(floor(c.x), seed * 5.0));
                float2 id = floor(c), in01 = frac(c) - 0.5;
                float h1 = Hash21(id + seed * 17.0);
                if (h1 < D * 0.4)
                {
                    float h2 = frac(h1 * 57.31);
                    float len = 0.4 + 1.1 * h2, y = abs(in01.y * 3.4);
                    float wander = (Noise(float2(m.y * 2.2, id.x)) - 0.5) * 0.35;
                    float halfW = (0.03 + 0.17 * D * frac(h1 * 91.7)) * (1.0 - y / len);
                    keep = min(keep, max(abs(in01.x * 1.3 - wander) - halfW, y - len) * 4.0);
                }
                // The free edges fray and tear away (not the edge it hangs from)
                float edgeD = min(min(n01.x, 1.0 - n01.x) * size.x, (1.0 - n01.y) * size.y);
                float fray = D * D * 2.0 * Noise(m * 1.7 + seed * 3.0);
                keep = min(keep, edgeD + 0.15 * (1.0 - saturate(D * 3.0)) - fray);   // light wear: edges whole, no dark rim
            }
            // Furled, the cloth is many layers deep: no shot hole or rip goes through (FurlScars marks it instead)
            if (FurlCover(n01) > 0.5) keep = max(keep, 1.0);
            // In rags (MECHANICS.md M2.11): strips of it left on the yard (the stay), long and short, some gone altogether
            float rags = _SailFlow.z;
            if (rags > 0.01)
            {
                float sx = m.x + (Noise(float2(m.y * 0.9, seed * 9.0 + m.x * 0.15)) - 0.5) * 0.9;
                float left = 1.1 * pow(abs(Noise(float2(sx * 0.55, seed * 13.0))), 1.6) + 0.3 * Noise(float2(sx * 2.6, seed * 7.0)) - 0.02;
                keep = min(keep, (lerp(1.3, left, rags) - n01.y) * size.y);
            }
            return keep;
        }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "SailForward"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "WeatherFog.hlsl"
            #include "NightGlow.hlsl"

            TEXTURE2D_SHADOW(_LocalSailShadowMap);
            TEXTURE2D_SHADOW(_LocalSailShadowFarMap);
            float4x4 _LocalSailWorldToShadow;
            float4x4 _LocalSailFarWorldToShadow;
            float4 _LocalSailShadowParams; // local blend weight, one texel in UV, inverse width in metres, shadow strength
            float4 _LocalSailShadowDetail; // far map texel in UV, resolution blend weight
            float _LocalSailShadowCameraEnabled;

            half FilterCanvasShadow(TEXTURE2D_SHADOW_PARAM(atlas, atlasSampler), float3 center,
                                    float3 sa, float3 sb, float2 lower, float2 upper)
            {
                float sum = 0.0;
                [unroll] for (int k = 0; k < 32; k++)
                {
                    float sn, cs;
                    sincos(k * 2.39996323, sn, cs);
                    float3 tap = center + (sa * cs + sb * sn) * sqrt((k + 0.5) / 32.0);
                    tap.xy = clamp(tap.xy, lower, upper);
                    sum += SAMPLE_TEXTURE2D_SHADOW(atlas, atlasSampler, tap);
                }
                return sum / 32.0;
            }

            bool TrySampleLocalCanvasShadow(TEXTURE2D_SHADOW_PARAM(atlas, atlasSampler), float4x4 worldToShadow,
                                            float texel, float3 lifted, float3 tangent, float3 bitangent, out half lit)
            {
                lit = 1.0h;
                float3 uvz = mul(worldToShadow, float4(lifted, 1.0)).xyz;
                float radius = _ShadowSoftness * 1.1;
                float edge = radius * _LocalSailShadowParams.z + texel;
                if (any(uvz.xy <= edge) || any(uvz.xy >= 1.0 - edge) || uvz.z <= 0.0 || uvz.z >= 1.0)
                    return false;

                float3 sa = mul((float3x3)worldToShadow, tangent) * radius;
                float3 sb = mul((float3x3)worldToShadow, bitangent) * radius;
                float2 inset = (texel * 0.5).xx;
                lit = FilterCanvasShadow(TEXTURE2D_SHADOW_ARGS(atlas, atlasSampler),
                                         uvz, sa, sb, inset, 1.0 - inset);
                return true;
            }

            #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE)
            half SampleCanvasShadow(int cascade, float3 lifted, float3 tangent, float3 bitangent,
                                    float filterTexels)
            {
                float4x4 worldToShadow = _MainLightWorldToShadow[cascade];
                float3 center = mul(worldToShadow, float4(lifted, 1.0)).xyz;
                float2 texel = _MainLightShadowmapSize.xy;
                float2 lower = texel * 0.5;
                float2 upper = 1.0 - lower;
                #if defined(_MAIN_LIGHT_SHADOWS_CASCADE)
                    // URP packs directional cascades in square tiles, two per row.
                    float2 tileSize = float2(0.5, 0.5 * _MainLightShadowmapSize.z * texel.y);
                    float2 tile = float2(cascade & 1, cascade >> 1) * tileSize;
                    lower = tile + texel * 0.5;
                    upper = tile + tileSize - texel * 0.5;
                #endif

                // Keep the footprint wide enough for the coarser maps. Otherwise a small world-space disk can
                // collapse to nearly a single texel, and pick up aliased shadows as the camera moves.
                float2 scale = max(float2(length(worldToShadow[0].xyz), length(worldToShadow[1].xyz)), 1e-6);
                float texelMetres = max(texel.x / scale.x, texel.y / scale.y);
                if (center.z <= 0.0 || center.z >= 1.0) return 1.0h;

                float radius = max(_ShadowSoftness * 1.1, filterTexels * texelMetres);
                float3 sa = mul((float3x3)worldToShadow, tangent) * radius;
                float3 sb = mul((float3x3)worldToShadow, bitangent) * radius;
                return FilterCanvasShadow(TEXTURE2D_SHADOW_ARGS(_MainLightShadowmapTexture, sampler_LinearClampCompare),
                                          center, sa, sb, lower, upper);
            }

            #if defined(_MAIN_LIGHT_SHADOWS_CASCADE)
            float CanvasCascadeMargin(int cascade, float3 positionWS)
            {
                float4 sphere = cascade == 0 ? _CascadeShadowSplitSpheres0 :
                    cascade == 1 ? _CascadeShadowSplitSpheres1 :
                    cascade == 2 ? _CascadeShadowSplitSpheres2 : _CascadeShadowSplitSpheres3;
                return sqrt(_CascadeShadowSplitSphereRadii[cascade]) - distance(sphere.xyz, positionWS);
            }
            #endif
            #endif

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float2 uv01       : TEXCOORD1;
                float tieDistance : TEXCOORD2;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float4 uv         : TEXCOORD2; // xy metres, zw 0..1
                float3 fogAndTie  : TEXCOORD3; // fog, distance to a gasket, metres along the yard
                float2 headWeight : TEXCOORD4; // flat cloth, exposed triangle
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.uv = float4(v.uv, v.uv01);
                o.fogAndTie = float3(ComputeFogFactor(o.positionCS.z), v.tieDistance, v.positionOS.x);
                // The grid converges at the clew. Interpolate weights on the flat triangle, so the
                // fabric coordinates are linear on the mesh and independent of that convergence.
                float onStay = 1.0 - v.uv01.y;
                float head = v.uv01.x;
                float exposed = _SailSize.z > 3.5 && _SailSize.z < 4.5
                    ? saturate(1.0 - (1.0 - head) / max(_SailSize.w, 0.0001)) : head;
                o.headWeight = float2(head, exposed) * onStay;
                return o;
            }

            // Widths in metres: sewn line, fold, grime, and sag below a reef band.
            // Strengths: sewn line, fold and grime.
            static const float4 VerticalSeamWidths = float4(0.010, 0.083, 0.103, 0.0);
            static const float3 VerticalSeamStrength = float3(0.202, 0.459, 0.237);
            static const float4 HorizontalSeamWidths = float4(0.034, 0.103, 0.482, 0.403);
            static const float3 HorizontalSeamStrength = float3(0.253, 0.574, 0.211);
            static const float4 PerimeterSeamWidths = float4(0.050, 0.222, 0.418, 0.0);
            static const float3 PerimeterSeamStrength = float3(0.291, 0.852, 0.243);

            // Approved canvas optics: transmission, variation, weave AO and forward glow offsets.
            static const float4 CanvasLook = float4(-0.30, 0.08, -0.15, -0.84);
            // Shadow depth on the reverse, transmission neutralization, reflection reduction, sunlit shadow depth.
            static const float4 CanvasOptics = float4(1.30, 0.80, 0.60, 1.50);

            // Rounded cross section and its slope, with zero slope at both ends.
            float2 ClothFold(float distanceAcross, float width)
            {
                float t = saturate(distanceAcross / max(width, 0.001));
                float curve = 4.0 * t * (1.0 - t);
                return float2(curve * curve, 8.0 * curve * (1.0 - 2.0 * t));
            }

            // Dark sewn line, raised fold, local grime, and shadow on the fold's inner shoulder. Only the fold
            // and the dirt vary along the seam. Filtering uses a smooth camera footprint, shared across triangles.
            float4 SewnProfile(float offset, float4 widths, float3 strength, float variation, float pixelRadius,
                               float foldStart, float relief)
            {
                float halfLine = widths.x * 0.5;
                float paint = saturate((offset + halfLine + pixelRadius) / (2.0 * pixelRadius))
                            - saturate((offset - halfLine + pixelRadius) / (2.0 * pixelRadius));
                float foldWidth = widths.y * lerp(0.70, 1.24, variation);
                float resolved = foldWidth / (foldWidth + 2.0 * pixelRadius);
                float2 fold = ClothFold(offset - foldStart * foldWidth, foldWidth)
                            * (strength.y * lerp(0.62, 1.24, variation) * resolved);
                float dirt = (1.0 - smoothstep(0.0, widths.z, abs(offset)))
                            * lerp(0.48, 1.0, variation) * strength.z;
                return float4(paint * strength.x, fold.x, dirt, saturate(-fold.y * relief));
            }

            // Overlap the darkening masks without selecting a different contributor at their join.
            float4 BlendSewnProfiles(float4 a, float4 b)
            {
                float4 combined = a + b - a * b;
                combined.y = a.y + b.y;
                return combined;
            }

            float SewnThickness(float4 profile)
            {
                return 1.0 - (1.0 - profile.x) * (0.80 / (0.80 + profile.y));
            }

            float4 TriangleHem(float3 edges, float3 altitudes, float2 variation, float pixelRadius, out float rimShade)
            {
                float4 hem = 0.0;
                rimShade = 0.0;
                [unroll] for (int edge = 0; edge < 3; edge++)
                {
                    float4 widths = PerimeterSeamWidths;
                    widths.yz = min(widths.yz, max(0.001, altitudes[edge] * 0.35));
                    float4 profile = SewnProfile(edges[edge] - 0.022, widths, PerimeterSeamStrength,
                                                 edge == 0 ? variation.y : variation.x, pixelRadius, -0.44, 0.17);
                    hem = BlendSewnProfiles(hem, profile);
                    rimShade = max(rimShade, 1.0 - smoothstep(0.0, widths.y * 0.32, edges[edge]));
                }
                rimShade *= 0.17 * PerimeterSeamStrength.y;
                return hem;
            }

            // A triangular reinforcement reaches 90 cm along each edge from its corner.
            float CornerPatchInset(float2 n01, float headWeight, bool staysail, bool squareSail)
            {
                const float leg = 0.90;
                if (staysail)
                {
                    float luff = _SailSize.x, foot = _SailSize.y;
                    float leech = length(float2(luff - _SailTriangle.x, _SailTriangle.y));
                    float clew = n01.y, head = headWeight, tack = max(0.0, 1.0 - clew - head);
                    float3 fromCorner = float3(head * luff + clew * foot, tack * luff + clew * leech,
                                               tack * foot + head * leech);
                    return leg - min(fromCorner.x, min(fromCorner.y, fromCorner.z));
                }

                float4 edges = _SailCornerEdges;
                float u = n01.x, v = n01.y;
                float lower = min(u * edges.y + (1.0 - v) * edges.z,
                                  (1.0 - u) * edges.y + (1.0 - v) * edges.w);
                if (squareSail) return leg - lower;
                float upper = min(u * edges.x + v * edges.z, (1.0 - u) * edges.x + v * edges.w);
                return leg - min(lower, upper);
            }

            float BandSag(float offset, float spacing, float variation)
            {
                float width = min(HorizontalSeamWidths.w, spacing * 0.9) * lerp(0.78, 1.08, variation);
                float strength = step(0.001, width) * HorizontalSeamStrength.y;
                return ClothFold(offset, width).x * strength * 0.085;
            }

            // Tension creases running from a free corner toward the middle of the edge the sail hangs from
            float Creases(float2 m, float2 corner01, float2 size)
            {
                float2 corner = corner01 * size;
                float2 target = float2(0.5, 0.0) * size;
                if (_SailSize.z < 0.5) { corner.x -= size.x * 0.5; target.x = 0.0; } // square sails: x is centred
                float2 d = m - corner;
                float2 a = normalize(target - corner + 1e-4);
                float across = dot(d, float2(-a.y, a.x));
                float dist = length(d);
                float fan = 1.0 + dist * 0.25;                                  // creases fan out away from the corner
                float fade = exp(-dist / 2.2) * smoothstep(0.0, 0.5, dist);
                return sin(across / fan * (6.2831853 / 0.32)) * fade;
            }

            // Small-scale shape of the cloth, metres along the normal
            float Height(float2 m, float2 n01, float t)
            {
                float slack = _SailState.x;
                float fill = _SailState.w;
                float2 size = _SailSize.xy;
                float h = 0;

                // Held at points, not all along (MECHANICS.md M7.4): the cloth sags between them. A square sail and the
                // spanker's head: robands every 0.45 m along the yard (gaff); a staysail: hanks every 1 m along its stay,
                // sagging deeper; the spanker's luff: hoops every 0.65 m round the mast
                float kind = SailKindOf();
                if (kind < 0.5 || kind > 1.5) h += 0.04 * (abs(sin(PI * m.x / 0.45)) - 0.64) * exp(-m.y / 0.45);
                else                          h += 0.06 * (abs(sin(PI * m.x / 1.0)) - 0.64) * exp(-m.y / 0.7);
                if (kind > 1.5)               h += 0.04 * (abs(sin(PI * m.y / 0.65)) - 0.64) * exp(-m.x / 0.4);

                // Tension creases from the free corners: crisp when the sail is full
                float tension = lerp(0.3, 1.0, fill) * (1.0 - slack * 0.7);
                h += 0.03 * tension * (Creases(m, float2(0, 1), size) + Creases(m, float2(1, 1), size));

                // A slack sail falls into soft moving folds
                h += slack * 0.10 * sin(m.x * (6.2831853 / 1.6) + 1.7 * t + sin(m.y * 1.3 + t + _SailState.z));

                // Wind ripples running across the canvas (stronger toward the free edges)
                float2 flow = _SailFlow.xy;
                float s = dot(m, flow);
                float c = dot(m, float2(-flow.y, flow.x));
                float edge = saturate(max(n01.y, abs(n01.x * 2.0 - 1.0)));
                float ripple = sin(s * (6.2831853 / 1.1) - t * (6.2831853 * 1.6) + _SailState.z * 7.0)
                             * (0.55 + 0.45 * sin(c * (6.2831853 / 3.5) + t * 0.8 + _SailState.z));
                h += _SailState.y * 0.035 * (0.4 + 0.6 * edge) * ripple * (1.0 - 0.4 * _ShipWet.x);   // wet canvas is heavy

                return h;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 m = i.uv.xy;     // metres
                float2 n01 = i.uv.zw;   // 0..1
                float keep = CanvasKeep(m, n01, _SailSize.xy, _SailState.z);
                clip(keep);
                RigFadeClipWS(i.positionCS, i.positionWS);
                float t = _Time.y;
                float3 posWS = i.positionWS;
                float3 V = GetWorldSpaceNormalizeViewDir(posWS);
                float dist = distance(_WorldSpaceCameraPos, posWS);

                // Degenerate spots of the sheet (corners pinched to a point) may have no normal: fall back to facing the camera.
                // The side we see is the one facing the camera (SV_IsFrontFace can flip when the camera renders
                // into a flipped target, which made the sunlit side shade like the dark one)
                float3 N = i.normalWS;
                float nn = dot(N, N);
                N = nn > 1e-10 ? N * rsqrt(nn) : V;
                N = dot(N, V) < 0.0 ? -N : N;
                float3 baseN = N;

                // A square sail's stage (as SailShapeJob.RollOf / GatherOf from the share set, _SailSize.w): rolled up on
                // the yard, then hanging gathered in its gear, then sheeted home
                bool squareSail = _SailSize.z < 0.5;
                const float unrollShare = 0.45;                                     // SailShapeJob.UnrollShare
                float rollAmt = squareSail ? cos(1.5707963 * saturate(_SailSize.w / unrollShare)) : 0.0;
                float gatherAmt = squareSail ? 1.0 - sin(1.5707963 * saturate((_SailSize.w - unrollShare) / (1.0 - unrollShare))) : 0.0;
                float rolled = smoothstep(0.9, 1.0, rollAmt);                       // tied up: gaskets on

                // Cloth the grid draws out over more room than it has (a staysail's cloth running out of its heap into
                // the sail while it is set or taken in): its pattern would streak into lines, so there it fades to plain
                // canvas. stretch = metres of the surface per UV metre along each of the cloth's two directions, the larger
                // (2026-12-12: measured over both together, a sail drawn out one way only, the spanker at its mast, was
                // missed and its hoops streaked out); 1 = true. (2026-12-12: a spanker mapped by its gaff's length lost its
                // pattern at the boom, 1.5-2x: its UV are metres both ways now, SailShapeJob.Gaff)
                // Staysails from 1.3x (their strip out of the heap; the user liked them so), the rest from 2x (2026-12-12: the
                // spanker lost its pattern at 1.3x)
                bool staysail = abs(SailKindOf() - 1.0) < 0.5;
                float staysailK = staysail ? 1.0 : 0.0;
                // The screen-space stretch is faceted because it measures individual triangles. Use it
                // for cloth still coming out of a roll or heap, then fade it out as the sail is set.
                float deployedCloth = squareSail ? smoothstep(0.42, 0.55, _SailSize.w)
                                                 : smoothstep(0.92, 1.0, _SailSize.w);
                float plain = 1.0;
                [branch] if (deployedCloth < 1.0)
                {
                    float stretch = ClothStretch(m, posWS);
                    float suppressed = smoothstep(lerp(2.0, 1.3, staysailK), lerp(3.0, 2.0, staysailK), stretch);
                    plain = 1.0 - suppressed * (1.0 - deployedCloth);
                }

                // --- Fine shape -> normal (surface gradient, no tangents needed)
                // no wind waves on a roll, fewer on a sail hanging in its gear
                float detail = _Detail * saturate(1.0 - dist / _DetailFade) * (1.0 - 0.75 * max(rollAmt, 0.6 * gatherAmt)) * plain;
                // Rolled up on the yard: the folds of real furled canvas (baked); along the yard by metres, round the roll by
                // where the row lies in it (the head outermost), each sail at its own place in the tile
                // A fore-and-aft sail furled in its own canvas (_SailSize.z + 4): its heap, along its stay (along the mast:
                // the spanker, whose heap runs down its luff, UV y)
                bool ownFurl = _SailSize.z > 3.5;
                bool alongY = ownFurl && _SailSize.z > 5.5;
                // SailShapeJob.InHeap: the cloth still in the heap (a staysail's head comes out first, a spanker's leech)
                float heapAmt = ownFurl ? FurlCover(n01) : 0.0;
                // The cloth between the heap and the sail (drawn out, see plain) is neither: plain canvas, no wrinkles,
                // gaskets or doubled cloth half on (2026-12-12: they streaked and left a jagged line at the sail's edge)
                heapAmt *= plain;
                float furlAmt = max(rollAmt, heapAmt) * _SailFurlOn;
                float heapSail = max(rollAmt, ownFurl ? saturate((1.0 - _SailSize.w) * 20.0) : 0.0) * _SailFurlOn;   // the same for the whole sail
                float furl = furlAmt * _FurlWrinkles * saturate(1.0 - dist / (2.0 * _DetailFade)) * plain;
                // --- Canvas colour
                float2 size = _SailSize.xy;
                float2 seamMetres = staysail
                    ? float2(size.x * i.headWeight.x + _SailTriangle.x * n01.y, _SailTriangle.y * n01.y) : m;
                float panel = floor(seamMetres.x / _PanelWidth + 0.5);
                float sailSeed = _SailState.z + _SetSeed;
                float pixelRadius = max(0.0001, dist / max(abs(UNITY_MATRIX_P._m11) * _ScaledScreenParams.y, 1.0));
                float variationAlongPanel = Noise(seamMetres * float2(2.2, 3.4) + sailSeed);
                float panelOffset = (frac(seamMetres.x / _PanelWidth + 0.5) - 0.5) * _PanelWidth;
                float4 panelWidths = VerticalSeamWidths;
                panelWidths.yz = min(panelWidths.yz, _PanelWidth * float2(0.42, 0.49));
                float4 panelProfile = SewnProfile(panelOffset, panelWidths, VerticalSeamStrength,
                                                  variationAlongPanel, pixelRadius, -0.30, 0.075);
                // The repeated coordinate wraps halfway between seams, where the profiles have tapered out.
                float panelFade = 1.0 - smoothstep(_PanelWidth * 0.42, _PanelWidth * 0.5, abs(panelOffset));
                float4 seamTone = panelProfile * panelFade;
                float seam = SewnThickness(seamTone) * plain;
                float panelTone = 1.0 + (Hash21(float2(panel, 3.1 + _SetSeed)) - 0.5) * _PanelVar * 2.0 * plain;
                // Cloths the sailmaker replaced: newer canvas, lighter and cooler, hardly stained yet
                float newCloth = step(Hash21(float2(panel * 1.3, sailSeed * 7.7 + 0.5)), _NewCloths) * plain;
                // Sewn-on patches use their own randomly offset layout. Each one fades out inside
                // its placement cell, which can cross a cloth seam.
                float patch2 = 0.0, patchEdge = 0.0, patchTone = 1.0;
                if (_Patches > 0.001)
                {
                    const float2 repairTile = float2(0.86, 1.1);
                    float2 phase = float2(Hash21(float2(sailSeed, 3.17)), Hash21(float2(sailSeed, 8.52))) * repairTile;
                    float2 cell = floor((m + phase) / repairTile);
                    float hp = Hash21(cell + sailSeed * 3.3);
                    float density = saturate(_Patches * repairTile.x / _PanelWidth);
                    if (hp < density)
                    {
                        float h1 = Hash21(cell * 1.7 + 11.0 + sailSeed);
                        float h2 = Hash21(cell * 2.3 + 5.0);
                        float2 halfSize = lerp(float2(0.14, 0.17), float2(0.32, 0.41), float2(h1, h2));
                        float2 jitter = float2(Hash21(cell * 3.1 + 2.0), Hash21(cell * 2.7 + 9.0)) * 2.0 - 1.0;
                        float2 center = (cell + 0.5) * repairTile - phase + jitter * (repairTile * 0.5 - halfSize - 0.03);
                        float2 distanceToEdge = halfSize - abs(m - center);
                        float inside = min(distanceToEdge.x, distanceToEdge.y);
                        patch2 = smoothstep(-0.022, 0.025, inside);
                        patchEdge = patch2 * (1.0 - smoothstep(0.006, 0.014, abs(inside - 0.012)));   // stitching
                        patchTone = 1.0 + (Hash21(cell * 4.9 + 1.0) - 0.5) * 0.1;
                    }
                    patch2 *= plain;
                    patchEdge *= plain;
                }

                // The corner reinforcement uses the same cloth tint and sewn edge as the repairs.
                float cornerInset = CornerPatchInset(n01, i.headWeight.x, staysail, squareSail);
                float cornerCloth = smoothstep(-0.022, 0.025, cornerInset) * plain;
                float cornerStitch = cornerCloth * (1.0 - smoothstep(0.006, 0.014, abs(cornerInset - 0.012)));
                patch2 += cornerCloth * (1.0 - patch2);
                patchEdge = max(patchEdge, cornerStitch);
                patchTone = lerp(patchTone, 0.96, cornerCloth);

                // Tabling along the edges
                float2 e01 = min(n01, 1.0 - n01);
                float reef = 0.0, bandSag = 0.0;
                float2 edgeMetres = e01 * size;
                float2 variation = float2(Noise(seamMetres * float2(1.1, 3.2) - sailSeed),
                                          Noise(seamMetres * float2(3.2, 1.1) + sailSeed));
                float4 hem;
                float rimShade;
                if (staysail)
                {
                    float3 altitudes = _SailTriangle.yzw;
                    float3 edgeWeights = float3(n01.y, i.headWeight.y, 1.0 - n01.y - i.headWeight.y);
                    hem = TriangleHem(saturate(edgeWeights) * altitudes, altitudes, variation, pixelRadius, rimShade);
                }
                else
                {
                    float4 sideWidths = PerimeterSeamWidths, endWidths = PerimeterSeamWidths;
                    sideWidths.yz = min(sideWidths.yz, size.x * 0.35);
                    endWidths.yz = min(endWidths.yz, size.y * 0.35);
                    // Evaluate the edges independently. Their rounded profiles meet without switching at the corners.
                    const float edgeInset = 0.022;
                    float4 side = SewnProfile(edgeMetres.x - edgeInset, sideWidths, PerimeterSeamStrength,
                                              variation.x, pixelRadius, -0.44, 0.17);
                    float4 end = SewnProfile(edgeMetres.y - edgeInset, endWidths, PerimeterSeamStrength,
                                             variation.y, pixelRadius, -0.44, 0.17);
                    hem = BlendSewnProfiles(side, end);
                    float2 hemRim = 1.0 - smoothstep(0.0, float2(sideWidths.y, endWidths.y) * 0.32, edgeMetres);
                    rimShade = max(hemRim.x, hemRim.y) * 0.17 * PerimeterSeamStrength.y;
                }
                seamTone = BlendSewnProfiles(seamTone, hem);
                float tabling = SewnThickness(hem) * plain;
                if (squareSail)
                {
                    // Place the narrow line at the top of each band, and let the cloth sag below it.
                    float2 offsets = m.y - size.y * float2(0.16, 0.32) + 0.05;
                    float4 upper = SewnProfile(offsets.x, HorizontalSeamWidths, HorizontalSeamStrength,
                                               variation.y, pixelRadius, 0.0, 0.105);
                    float4 lower = SewnProfile(offsets.y, HorizontalSeamWidths, HorizontalSeamStrength,
                                               variation.y, pixelRadius, 0.0, 0.105);
                    float4 bands = BlendSewnProfiles(upper, lower);
                    seamTone = BlendSewnProfiles(seamTone, bands);
                    reef = SewnThickness(bands) * plain;
                    bandSag = BandSag(offsets.x, size.y * 0.16, variation.y)
                            + BandSag(offsets.y, size.y * 0.16, variation.y);
                }
                float layers = patch2 * 0.55 + max(rollAmt, heapAmt) + 0.5 * gatherAmt;
                float doubled = 1.0 - (1.0 - seam) * (1.0 - tabling) * (1.0 - reef) * (1.0 - saturate(layers));

                // Use the fabric normals for light and transmission. Seam relief is shaded in the fabric coordinates.
                float hFar = (detail > 0.001 && dist > RELIEF_NEAR - 2.0) ? Height(m, n01, t) * detail : 0.0;
                float hFarX = ddx(hFar), hFarY = ddy(hFar);
                bool reliefNear = dist < RELIEF_NEAR;
                half4 fw = half4(0.5, 0.5, 0.5, 1);
                const float squareWrinkleTile = 9.0;
                const float squareWrinkleTurn = 0.85;
                float2 squareWrinkleUV = float2(i.fogAndTie.z / squareWrinkleTile, n01.y * squareWrinkleTurn);
                if (heapSail > 0.001)    // the same for the whole sail: no mip trouble at the branch's edge
                {
                    float seedU = Hash21(float2(sailSeed, 2.9));
                    float2 fuv = alongY ? float2(m.y / FURL_TILE + seedU, n01.x * ROLL_TURNS) : float2(m.x / FURL_TILE + seedU, n01.y * ROLL_TURNS);
                    if (squareSail)
                    {
                        // Space the crease bands in yard metres so a deep drape does not smear them across its width.
                        float mipBias = -0.65 * (1.0 - smoothstep(15.0, 60.0, dist));
                        fw = SAMPLE_TEXTURE2D_BIAS(_SailFurlTex, sampler_SailFurlTex, squareWrinkleUV + float2(seedU, 0.0), mipBias);
                    }
                    else fw = SAMPLE_TEXTURE2D(_SailFurlTex, sampler_SailFurlTex, fuv);
                }
                float2 squareWrinkleDx = ddx(squareWrinkleUV), squareWrinkleDy = ddy(squareWrinkleUV);
                if (detail > 0.001 || furl > 0.001)
                {
                    float dhdu = 0, dhdv = 0;
                    if (detail > 0.001 && reliefNear)
                    {
                        const float e = 0.03;
                        float h0 = Height(m, n01, t);
                        dhdu = (Height(m + float2(e, 0), n01, t) - h0) / e * detail;
                        dhdv = (Height(m + float2(0, e), n01, t) - h0) / e * detail;
                    }
                    // A turn of the roll is 1 / ROLL_TURNS of the sail's height in UV metres
                    float slopeAlong = (fw.r * 2.0 - 1.0) * FURL_SLOPE_ALONG * furl;
                    float slopeRound = (fw.g * 2.0 - 1.0) * FURL_SLOPE_ROUND * ROLL_TURNS * furl;
                    if (alongY) { dhdv += slopeAlong; dhdu += slopeRound / max(_SailSize.x, 0.5); }
                    else if (!squareSail) { dhdu += slopeAlong; dhdv += slopeRound / max(_SailSize.y, 0.5); }
                    float3 dp1 = ddx(posWS), dp2 = ddy(posWS);
                    float2 duv1 = ddx(m), duv2 = ddy(m);
                    float3 r1 = cross(dp2, N), r2 = cross(N, dp1);
                    float det = dot(dp1, r1);
                    // Where the sheet is pinched (UV changes but the surface doesn't) the gradient is meaningless: skip it
                    if (abs(det) > 1e-14)
                    {
                        float dHx = dhdu * duv1.x + dhdv * duv1.y + (reliefNear ? 0.0 : hFarX);
                        float dHy = dhdu * duv2.x + dhdv * duv2.y + (reliefNear ? 0.0 : hFarY);
                        if (squareSail)
                        {
                            float2 wrinkleSlope = float2(slopeAlong * FURL_TILE, slopeRound / ROLL_TURNS);
                            dHx += dot(wrinkleSlope, squareWrinkleDx);
                            dHy += dot(wrinkleSlope, squareWrinkleDy);
                        }
                        float3 grad = (dHx * r1 + dHy * r2) / det;
                        float g2 = dot(grad, grad);
                        grad *= g2 > 1.0 ? rsqrt(g2) : 1.0;     // never tilt more than 45 degrees
                        float3 n2 = N - grad;
                        float l2 = dot(n2, n2);
                        N = l2 > 1e-8 ? n2 * rsqrt(l2) : N;
                    }
                }

                // Weather: soft stains, rain streaks, more toward the foot; fine weave close up
                float stains = Noise(m * 0.35 + _SailState.z * 13.0) * 0.6 + Noise(m * 1.3) * 0.4;
                float weave = (Hash21(floor(m * 60.0)) - 0.5) * 0.05 * saturate(1.0 - dist / 25.0) * plain;

                half3 albedo = _Color.rgb * panelTone * (1.0 + weave);
                albedo *= lerp(half3(1, 1, 1), half3(1.05, 1.05, 1.065), newCloth);
                albedo *= lerp(half3(1, 1, 1), patchTone * half3(1.0, 0.98, 0.95), patch2) * (1.0 - 0.18 * patchEdge);
                // The set's weathering: big stains, mildew, bleaching; each sail sees its own part of the map
                if (_WeatherStrength > 0.001)
                {
                    // Two looks at the map, the second turned 90 degrees at 1.37x the size: no repeat shows on a big sail
                    float2 wuv = m / max(_WeatherScale, 0.5) + float2(Hash21(float2(sailSeed, 1.7)), Hash21(float2(sailSeed, 8.3))) * 4.0;
                    float2 wuv2 = float2(-wuv.y, wuv.x) * 0.73 + 0.41;
                    half3 w = (SAMPLE_TEXTURE2D(_WeatherTex, sampler_WeatherTex, wuv).rgb
                             + SAMPLE_TEXTURE2D(_WeatherTex, sampler_WeatherTex, wuv2).rgb) * 0.7 - 0.7;
                    w = max(w, -0.3);   // no stain darker than ~1/3 of the strength: grime, not ink
                    half k = _WeatherStrength * (1.0 - 0.7 * newCloth) * (1.0 - 0.5 * patch2) * (0.8 + 0.4 * n01.y) * plain;   // more toward the foot
                    // Not everywhere: areas of a few metres are nearly clean, others stained (where water stood, where
                    // the sail lay furled wet), with a soft edge between
                    float areas = Fbm(m * 0.13 + float2(sailSeed * 5.1, sailSeed * 2.3), 3);
                    k *= lerp(1.0, lerp(0.05, 1.7, smoothstep(0.45, 0.62, areas)), _WeatherPatchy);
                    albedo *= saturate(1.0 + w * k);
                }
                albedo *= lerp(half3(1, 1, 1), half3(0.72, 0.61, 0.48), seamTone.z * plain);
                albedo *= (1.0 - seamTone.x * plain) * (1.0 - (bandSag + rimShade) * plain);
                float foldShade = 0.18 * seamTone.y / (0.55 + seamTone.y);
                albedo *= (1.0 - foldShade * plain) * (1.0 - 0.12 * seamTone.w * plain);
                // Real cloth: the weave and slubs of a CC0 linen scan, at its real size along the canvas
                if (_ClothSlice > -0.5 && dist < _DetailFade)      // faded out past it: not sampled at all
                {
                    half4 cloth = SAMPLE_TEXTURE2D_ARRAY(_ClothArray, sampler_ClothArray, m / max(_ClothScale, 0.05), _ClothSlice);
                    half k = _ClothStrength * saturate(1.0 - dist / _DetailFade) * plain;
                    half clothAO = 0.5 + CanvasLook.z;
                    albedo *= lerp(1.0, cloth.r * 2.0 * lerp(1.0, cloth.b, clothAO), k);
                }
                // Sailcloth: hand-woven flax/hemp, plain weave, ~9 threads per cm (Flux on a drawn weave, Resources/SailSets)
                if (_WeaveStrength > 0.001 && dist < 30.0)         // faded out by 30 m
                {
                    half wv = SAMPLE_TEXTURE2D(_WeaveTex, sampler_WeaveTex, m / max(_WeaveScale, 0.005)).r - 0.5;
                    albedo *= 1.0 + wv * 2.0 * _WeaveStrength * saturate(1.0 - dist / 30.0) * plain;
                }
                // Hand-spun yarn is uneven: bands of slightly lighter and darker threads run down the cloth (warp) and
                // across it (weft). Faded out where a band gets smaller than ~2 pixels (no shimmer in the distance)
                if (_Yarn > 0.001)
                {
                    float2 fw = fwidth(m);
                    float warp = (Hash21(float2(floor(m.x / 0.008), panel + _SetSeed)) - 0.5) * 0.6
                               + (Hash21(float2(floor(m.x / 0.03), 7.1 + panel)) - 0.5);
                    float weft = (Hash21(float2(floor(m.y / 0.008), 3.3 + panel)) - 0.5) * 0.6
                               + (Hash21(float2(floor(m.y / 0.035), 9.2 + panel)) - 0.5);
                    float yarn = warp * saturate(1.0 - fw.x / 0.012) + weft * saturate(1.0 - fw.y / 0.014);
                    albedo *= 1.0 + yarn * _Yarn * plain;
                }
                albedo *= 1.0 - 0.04 * doubled;
                // The roll: folds shade each other a little; gaskets tie it to the yard at the narrow joins.
                albedo *= 1.0 - 0.12 * (1.0 - 0.7 * _SailFurlOn) * max(rollAmt, heapAmt) * (1.0 - Noise(m * float2(3.0, 9.0) + sailSeed));
                // ...and the baked folds: deep in a crease is darker
                albedo *= 1.0 - 0.35 * furl * saturate(-(fw.b * 2.0 - 1.0) * FURL_HEIGHT / 0.08);
                if (rolled > 0.01)
                {
                    float gasket = 1.0 - smoothstep(0.028, 0.05, i.fogAndTie.y);
                    half twist = 0.8 + 0.25 * sin((m.y * 40.0 + m.x * 30.0));
                    albedo = lerp(albedo, half3(0.36, 0.29, 0.21) * twist, gasket * rolled);
                }
                // The spanker has gaskets down the mast. A staysail has two over the pinches in its lower heap.
                float heaped = smoothstep(0.9, 1.0, heapAmt);
                if (heaped > 0.01)
                {
                    float al = alongY ? m.y : m.x;
                    float gx = abs(frac(al / 1.1 + 0.5 + Hash21(float2(sailSeed, 4.4)) * 0.3) - 0.5) * 1.1;
                    float gasket = 1.0 - smoothstep(0.022, 0.034, gx);
                    if (!alongY)
                    {
                        // SailShapeJob.StaysailHeapPoint: both ties loosen as the cloth feeds out.
                        float tie = min(abs(n01.x - 0.44), abs(n01.x - 0.69));
                        gasket = (1.0 - smoothstep(0.005, 0.011, tie)) * smoothstep(0.02, 0.11, 1.0 - _SailSize.w - n01.x);
                    }
                    half twist = 0.8 + 0.25 * sin(((alongY ? m.x : m.y) * 40.0 + al * 30.0));
                    albedo = lerp(albedo, half3(0.36, 0.29, 0.21) * twist, gasket * heaped);
                }
                float streaks = Noise(float2(m.x * 2.5, m.y * 0.15 + _SailState.z * 5.0));
                float dirt = _Dirt * (0.35 + 0.65 * n01.y) * (stains * 0.16 + streaks * 0.07) * plain;
                albedo *= lerp(half3(1, 1, 1), half3(0.82, 0.76, 0.66), saturate(dirt * 3.0)) * (1.0 - dirt * 0.5);
                // Torn edges are scorched and frayed; a battered sail is grimy with powder smoke
                // Some edges scorched black by the hot shot and powder, others just frayed and grubby
                float scorch = Noise(m * 1.1 + _SailState.z * 4.0);
                float rim = 1.0 - smoothstep(0.0, 0.05 + 0.2 * scorch, keep);
                albedo *= lerp(half3(1, 1, 1), lerp(half3(0.55, 0.5, 0.43), half3(0.26, 0.22, 0.18), scorch),
                               rim * (0.6 + 0.4 * Noise(m * 9.0)));
                float soot = _SailDamage * (0.5 + 0.5 * Noise(m * 0.4 + _SailState.z * 2.0));
                albedo *= lerp(half3(1, 1, 1), half3(0.62, 0.58, 0.52), saturate(soot * 0.7));
                // Furled cloth that was hit: torn, scorched patches instead of holes (FurlScars)
                float furledHere = max(rollAmt, heapAmt);
                if (furledHere > 0.01)
                {
                    float scar = FurlScars(m, n01, alongY, sailSeed) * furledHere;
                    albedo = lerp(albedo, lerp(half3(0.42, 0.36, 0.29), half3(0.11, 0.09, 0.07), smoothstep(0.5, 1.0, scar)), scar * 0.9);
                }
                // Where it is tied on: robands at the yard (and the spanker's gaff), hanks on the stay, hoops round the mast
                // (the same points as the sag in Height); thin, so faded out before they would shimmer
                float tieFade = saturate(1.0 - dist / 120.0) * (1.0 - furledHere);
                if (tieFade > 0.01)
                {
                    float kindT = SailKindOf();
                    float2 aa = max(fwidth(m), 1e-4);
                    float tie = 0.0;
                    if (kindT < 0.5 || kindT > 1.5)       // robands: short ropes over the head, every 0.45 m
                    {
                        float dx = abs(frac(m.x / 0.45 + 0.5) - 0.5) * 0.45;
                        tie = max(tie, (1.0 - smoothstep(0.012, 0.012 + aa.x, dx)) * (1.0 - smoothstep(0.09, 0.09 + aa.y, m.y)));
                    }
                    if (kindT > 0.5 && kindT < 1.5)       // hanks: rings on the stay, every 1 m
                    {
                        float dx = abs(frac(m.x / 1.0 + 0.5) - 0.5) * 1.0;
                        tie = max(tie, (1.0 - smoothstep(0.035, 0.035 + aa.x, dx)) * (1.0 - smoothstep(0.07, 0.07 + aa.y, m.y)));
                    }
                    if (kindT > 1.5)                      // hoops round the mast, every 0.65 m
                    {
                        float dy = abs(frac(m.y / 0.65 + 0.5) - 0.5) * 0.65;
                        tie = max(tie, (1.0 - smoothstep(0.03, 0.03 + aa.y, dy)) * (1.0 - smoothstep(0.06, 0.06 + aa.x, m.x)));
                    }
                    albedo = lerp(albedo, half3(0.34, 0.27, 0.19), tie * tieFade * plain);
                }

                // Wet canvas: darker, greyer (MECHANICS.md M14.7)
                albedo *= 1.0 - half3(0.36, 0.35, 0.34) * _ShipWet.x;

                // --- Light
                // Shadow: a few taps across the sheet soften the edge (shadows of sails high up have a wide penumbra),
                // and never fully black: other sails let light through and the sky fills the rest
                // Shadows on cloth read as a soft, warm dimming (light scattered through the other sails), not a black cut-out.
                // Offset the samples enough to avoid the sheet's own depth; distinct folds may still block the light.
                Light light = GetMainLight();
                float sideL = dot(baseN, light.direction);
                half sunlitSide = smoothstep(-0.3, 0.3, sideL);
                half shadowDepth = lerp(CanvasOptics.x, CanvasOptics.w, sunlitSide);
                half shadow = 1.0;
                half shadowFade = 1.0h;
                #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE)
                shadowFade = smoothstep(0.0, 1.0, GetMainLightShadowFade(posWS));
                #endif
                float availableLocalWeight = _LocalSailShadowCameraEnabled * _LocalSailShadowParams.x;
                [branch] if (shadowFade < 1.0h || availableLocalWeight > 0.0)
                {
                    float3 towardSun = light.direction;
                    float planeFilter = saturate(shadowDepth) * smoothstep(0.25, 0.6, abs(sideL));
                    float distantWeight = smoothstep(350.0, 500.0, dist);
                    float receiverBias = lerp(0.5, 0.10, planeFilter);
                    float3 lifted = posWS + towardSun * receiverBias;
                    float3 ta = normalize(cross(towardSun, abs(towardSun.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)));
                    float3 tb = cross(towardSun, ta);
                    // Counter the local receiver's slope at every tap. Near grazing, fade out the correction.
                    float invIncidence = (sideL < 0.0 ? -1.0 : 1.0) / max(abs(sideL), 0.25);
                    float3 planeStep = towardSun * (planeFilter * invIncidence);
                    float3 tangent = ta - planeStep * dot(baseN, ta);
                    float3 bitangent = tb - planeStep * dot(baseN, tb);
                    half localWeight = 0.0h;
                    half localShadow = 1.0h;
                    [branch] if (availableLocalWeight > 0.0)
                    {
                        float detailBlend = _LocalSailShadowDetail.y;
                        half nearLit = 1.0h;
                        half farLit = 1.0h;
                        bool nearValid = false;
                        bool farValid = false;
                        [branch] if (detailBlend < 1.0)
                            nearValid = TrySampleLocalCanvasShadow(TEXTURE2D_SHADOW_ARGS(_LocalSailShadowMap, sampler_LinearClampCompare),
                                _LocalSailWorldToShadow, _LocalSailShadowParams.y, lifted, tangent, bitangent, nearLit);
                        [branch] if (detailBlend > 0.0)
                            farValid = TrySampleLocalCanvasShadow(TEXTURE2D_SHADOW_ARGS(_LocalSailShadowFarMap, sampler_LinearClampCompare),
                                _LocalSailFarWorldToShadow, _LocalSailShadowDetail.x, lifted, tangent, bitangent, farLit);
                        if (nearValid || farValid)
                        {
                            localWeight = availableLocalWeight;
                            half lit = nearValid && farValid ? lerp(nearLit, farLit, detailBlend) : (nearValid ? nearLit : farLit);
                            localShadow = lerp(1.0h, lit, _LocalSailShadowParams.w);
                        }
                    }
                    #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE)
                    [branch] if (localWeight < 1.0h && shadowFade < 1.0h)
                    {
                        #if defined(_MAIN_LIGHT_SHADOWS_CASCADE)
                        int cascade = (int)ComputeCascadeIndex(lifted);
                        #else
                        int cascade = 0;
                        #endif
                        [branch] if (cascade < 4)
                        {
                            float filterTexels = 2.0 + 2.0 * distantWeight;
                            half lit = SampleCanvasShadow(cascade, lifted, tangent, bitangent, filterTexels);
                            #if defined(_MAIN_LIGHT_SHADOWS_CASCADE)
                            int next = cascade + 1;
                            [branch] if (next < 4)
                            {
                                float blendWidth = clamp(sqrt(_CascadeShadowSplitSphereRadii[cascade]) * 0.12, 4.0, 25.0);
                                float margin = CanvasCascadeMargin(cascade, lifted);
                                [branch] if (margin < blendWidth && CanvasCascadeMargin(next, lifted) > 0.0)
                                {
                                    half weight = 1.0h - smoothstep(0.0, blendWidth, margin);
                                    lit = lerp(lit, SampleCanvasShadow(next, lifted, tangent, bitangent, filterTexels), weight);
                                }
                            }
                            #endif
                            shadow = lerp(1.0, lit, _MainLightShadowParams.x * (1.0 - shadowFade));
                        }
                    }
                    #endif
                    shadow = lerp(shadow, localShadow, localWeight);
                }
                half cloudShade = CloudShadow(posWS);
                light.color *= CloudGapTint(cloudShade);
                // Everything below is continuous in the angle to the sun: a bellied sail turns from facing the sun to
                // facing away across its surface, and any switch there shows as a hard wavy line
                float NdotL = dot(N, light.direction);
                // Keep the filtered shadow edge and deepen only the light left under a real occluder.
                half3 shadowFloor = _ShadowFloor * _TransColor.rgb;
                half shadowAbsorption = lerp(0.60, 0.55, sunlitSide);
                half firstLayer = 1.0 - saturate(shadowDepth) * shadowAbsorption;
                half secondLayer = 1.0 - saturate(shadowDepth - 1.0) * shadowAbsorption;
                half3 castFloor = shadowFloor * (firstLayer * secondLayer);
                half3 castLight = lerp(castFloor, half3(1, 1, 1), shadow);
                half3 cloudLight = lerp(shadowFloor, half3(1, 1, 1), cloudShade);
                half3 atten = min(castLight, cloudLight) * light.distanceAttenuation;
                // Thin cloth: the lit side reflects, the far side receives what gets through
                float thickness = 1.0 + 1.2 * doubled;
                half trans = _Translucency * exp(-(thickness - 1.0) * 1.1);
                // Cloth scatters light: a soft wrap instead of a hard cosine, so the sunlit side reads bright
                float front = saturate((NdotL + _Wrap) / (1.0 + _Wrap));
                front *= smoothstep(0.0, 0.3, front);             // smooth start of the wrap (no kink), full cosine above it
                float back = saturate(-NdotL);
                // Worn single-layer canvas varies in how much sunlight it passes. Reuse the broad cloth pattern.
                float thinCloth = (1.0 - doubled) * plain;
                float wearPattern = clamp((stains - 0.5) * 4.0, -1.0, 1.0);
                float solarTrans = trans * (1.0 + thinCloth * CanvasLook.x) * (1.0 + thinCloth * CanvasLook.y * wearPattern);
                float toSun = saturate(dot(-V, light.direction));
                float glow = 1.0 + _ForwardGlow * (1.0 + thinCloth * CanvasLook.w) * pow(toSun, 6.0);
                // White cloth also scatters sunlight inside the weave: a share of it whatever the angle
                half3 sheen = _Sheen * pow(1.0 - saturate(dot(N, V)), 5.0) * saturate(NdotL);
                half3 sunlightAtCloth = light.color * atten;
                half3 transmittedSun = _TransColor.rgb * sunlightAtCloth;
                half transmittedLuma = Luminance(transmittedSun);
                transmittedSun = lerp(transmittedSun, transmittedLuma.xxx, CanvasOptics.y);
                half3 reflectedSun = (albedo * front + sheen) * (1.0 - CanvasOptics.z) + albedo * _Scatter;
                half3 color = reflectedSun * sunlightAtCloth
                            + albedo * transmittedSun * (back * solarTrans * glow);

                // Sky light on this side, and a little through the cloth from the other
                // (the side away from the sun sees less sky: the sail's own body and the rig block part of it)
                half shade = lerp(_ShadeSide, 1.0, sunlitSide);
                half3 ambient = (SampleSH(N) * albedo * shade + SampleSH(-N) * albedo * _TransColor.rgb * (trans * 0.3)) * _SkyLight;
                // Sky fill can wash out cast shadows on either side of the canvas.
                half sunlight = saturate(max(light.color.r, max(light.color.g, light.color.b)) * light.distanceAttenuation);
                half maskedSky = (1.0 - shadow) * cloudShade * sunlight;
                half skyAbsorption = lerp(0.30, 0.10, sunlitSide);
                color += ambient * (1.0 - skyAbsorption * shadowDepth * maskedSky);

                // Gun flashes and fires at night, and her own ship's lanterns: on this side, and through the cloth from the other
                float3 glowSum = 0.0;
                #define SAIL_GLOW(LIT, L) { float gn = dot(N, L); glowSum += (LIT) * (saturate((gn + _Wrap) / (1.0 + _Wrap)) + _TransColor.rgb * (saturate(-gn) * trans)); }
                [loop] for (int gk = 0; gk < (int)_GlowCount; gk++)
                {
                    float3 gl;
                    float3 lit = GlowAt(gk, posWS, 2.0, gl) * _GlowMore[gk].z;
                    [branch] if (lit.r > 1e-4) SAIL_GLOW(lit, gl)
                }
                [branch] if (_ShipLampsOn > 0.5 && _SailLamps > 0.5)
                {
                    int first = ((int)(_SailLamps + 0.5) - 1) * SHIP_LAMPS;
                    [loop] for (int lk = 0; lk < SHIP_LAMPS; lk++)
                    {
                        float3 gl;
                        float3 lit = GlowOf(_ShipLampAt[first + lk], _ShipLampLight[first + lk].rgb, posWS, 2.0, gl);
                        [branch] if (lit.r > 1e-4) SAIL_GLOW(lit, gl)
                    }
                }
                color += (half3)(glowSum * albedo);

                color = MixFogColor(color, WeatherFogColor(V), i.fogAndTie.x);
                // Never let a bad value reach the bloom (it turns one pixel into a big flash)
                color = any(isnan(color)) || any(isinf(color)) ? half3(0, 0, 0) : clamp(color, 0.0, 64.0);
                return half4(color, 1);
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
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertShadow
            #pragma fragment fragShadow
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct AttributesShadow
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float2 uv01       : TEXCOORD1;
            };

            struct VaryingsShadow
            {
                float4 positionCS : SV_POSITION;
                float4 uv         : TEXCOORD0;
            };

            VaryingsShadow vertShadow(AttributesShadow v)
            {
                VaryingsShadow o;
                o.uv = float4(v.uv, v.uv01);
                float3 p = TransformObjectToWorld(v.positionOS.xyz);
                float3 n = TransformObjectToWorldNormal(v.normalOS);
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    float3 lightDir = normalize(_LightPosition - p);
                #else
                    float3 lightDir = _LightDirection;
                #endif
                // Either side may face the light: bias along the normal that faces it
                n = dot(n, lightDir) < 0 ? -n : n;
                float4 c = TransformWorldToHClip(ApplyShadowBias(p, n, lightDir));
                #if UNITY_REVERSED_Z
                    c.z = min(c.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    c.z = max(c.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                o.positionCS = c;
                return o;
            }

            half4 fragShadow(VaryingsShadow i) : SV_Target
            {
                // Smoothly close the small holes before switching to the cheap outline; keep torn-away strips at any range.
                float keep;
                [branch] if (_SailFar <= 0.0)
                    keep = CanvasKeep(i.uv.xy, i.uv.zw, _SailSize.xy, _SailState.z);
                else
                {
                    keep = RagsKeep(i.uv.xy, i.uv.zw, _SailSize.xy, _SailState.z);
                    [branch] if (_SailFar < 1.0)
                        keep = lerp(CanvasKeep(i.uv.xy, i.uv.zw, _SailSize.xy, _SailState.z), keep, _SailFar);
                }
                clip(keep);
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
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertDepth
            #pragma fragment fragDepth

            struct VaryingsDepth
            {
                float4 positionCS : SV_POSITION;
                float4 uv         : TEXCOORD0;
            };

            VaryingsDepth vertDepth(float4 positionOS : POSITION, float2 uv : TEXCOORD0, float2 uv01 : TEXCOORD1)
            {
                VaryingsDepth o;
                o.positionCS = TransformObjectToHClip(positionOS.xyz);
                o.uv = float4(uv, uv01);
                return o;
            }

            half fragDepth(VaryingsDepth i) : SV_Target
            {
                clip(CanvasKeep(i.uv.xy, i.uv.zw, _SailSize.xy, _SailState.z));
                RigFadeClip(i.positionCS);
                return i.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertDN
            #pragma fragment fragDN
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            struct AttributesDN
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float2 uv01       : TEXCOORD1;
            };

            struct VaryingsDN
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS   : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float4 uv         : TEXCOORD2;
            };

            VaryingsDN vertDN(AttributesDN v)
            {
                VaryingsDN o;
                o.uv = float4(v.uv, v.uv01);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                return o;
            }

            half4 fragDN(VaryingsDN i) : SV_Target
            {
                clip(CanvasKeep(i.uv.xy, i.uv.zw, _SailSize.xy, _SailState.z));
                RigFadeClipWS(i.positionCS, i.positionWS);
                float3 n = i.normalWS;
                float nn = dot(n, n);
                float3 toCam = GetWorldSpaceNormalizeViewDir(i.positionWS);
                n = nn > 1e-10 ? n * rsqrt(nn) : toCam;
                n = dot(n, toCam) < 0.0 ? -n : n;
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 oct = PackNormalOctQuadEncode(n);
                    half3 packed = PackFloat2To888(saturate(oct * 0.5 + 0.5));
                    return half4(packed, 0);
                #else
                    return half4(n, 0);
                #endif
            }
            ENDHLSL
        }
    }
    FallBack Off
}
