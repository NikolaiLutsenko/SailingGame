using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.MapGen;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.World
{
    /// <summary>
    /// Trees, bushes and rocks of the islands (PLAN_MapGen step 5, MECHANICS.md M19.6). Placed on the map's worker
    /// thread from the biomes (<see cref="Scatter"/>, called by IslandMap), drawn with GPU instancing per 400 m chunk:
    /// chunks out of the view are skipped, the rest pick a level of detail by distance. No colliders: cannonballs stop in
    /// the land under them (M19.2), not in the trees.
    /// Looks follow the user's references (2026-12-09): a lush canopy from the shore up, palms along the beaches, grey
    /// karst / dark volcanic / ochre rock per island, sea stacks off cliffs.
    /// </summary>
    [ExecuteAlways]
    public class IslandFlora : MonoBehaviour
    {
        [Header("Materials (made by the scene builder)")]
        public Material barkPalm;
        public Material leafPalm;
        public Material barkTree;
        public Material leafTree;
        public Material leafBush;
        [Tooltip("Rock by kind: 0 grey karst limestone, 1 dark volcanic basalt, 2 ochre sandstone")]
        public Material[] rock = new Material[3];
        /// <summary>M19.21: the rocks' second textures (limestone, basalt, sandstone); odd rock shapes take them.</summary>
        public Material[] rockAlt = new Material[3];
        /// <summary>M19.23: a third look (limestone, basalt; none for sandstone): rock shapes 2, 5 take it.</summary>
        public Material[] rockAlt2 = new Material[3];

        [Header("Distances (levels of detail), m")]
        // #137: per plant now (was per 400 m chunk): the full tree to 150 m, the lighter one to 350 m, the lightest on to
        // the impostors (not serialized: a scene built earlier would keep its old numbers)
        [System.NonSerialized] public Vector3 treeLod = new Vector3(100f, 350f, 4500f);   // #295: the full tree to 100 m (was 150: 3 × the trees)
        public Vector3 bushLod = new Vector3(150f, 400f, 800f);
        public Vector3 smallRockLod = new Vector3(150f, 500f, 1200f);
        public Vector3 bigRockLod = new Vector3(400f, 1600f, 6000f);
        public Vector3 cliffLod = new Vector3(260f, 1000f, 6000f);
        [Tooltip("Plants beyond this distance, m, are impostors (one quad each, FloraImpostors, M19.14); the last mesh level " +
                 "is no longer drawn")]
        // #295: from 350 m (was 700): an impostor there is ≈ 80 px tall on a 3440 px screen, its frame 96 px; the meshes'
        // lightest level (≈ 30 triangles) is no longer drawn for trees (not serialized: the scene keeps old numbers)
        [System.NonSerialized] public float treeImpostorFrom = 350f;
        public float bushImpostorFrom = 350f;
        [Tooltip("Off: the meshes' own last level far away, as before M19.14")]
        public bool impostors = true;
        [Tooltip("Shadows from the first this many levels (0 = none)")]
        [Range(0, 3)] public int shadowLods = 1;
        [Tooltip("What is drawn is gathered anew when the camera moves this far, m, or turns this much, degrees; the view is " +
                 "widened by the same turn so nothing pops in at the edges meanwhile")]
        public float regatherMove = 20f;
        public float regatherTurn = 8f;

        [Header("Density (× the defaults of M19.6)")]
        [Range(0f, 3f)] public float treeDensity = 1f;
        [Range(0f, 3f)] public float bushDensity = 1f;
        [Range(0f, 3f)] public float rockDensity = 1f;

        // ------------------------------------------------------------------ catalogue

        public const int Variants = 6, RockKinds = 3;
        /// <summary>Rock shapes (FloraMeshes.Rock): 0–3 single broken stones, 4 a flat slab, 5–6 clusters of stones grown
        /// into each other (2026-12-09, the user: "flat or chunky, or several stones one in another for a strange shape").</summary>
        public const int RockShapes = 7;
        /// <summary>The brown rock (sandstone material): every stone on the sand and in the surf takes it (CLAUDE.md, the
        /// user 2026-12-09: "stones in the sand — only objects, with that brown rock texture").</summary>
        public const int BeachRockKind = 2;
        /// <summary>
        /// Kinds of trees (M19.24, PLAN_TerrainAAA 10.2 / 9.4; the user: "more kinds of trees, groves of their own and
        /// mixed"): 0 coconut palm, 1 broadleaf (6 shapes each, as before), then 3 shapes each of 2 fan palm, 3 pandanus,
        /// 4 umbrella tree, 5 cloud-forest tree, 6 casuarina. Each grows in its own niche (<see cref="Niche"/>).
        /// </summary>
        public const int KindCount = 7, NewKinds = 5, KindVariants = 3;
        public const int KCoconut = 0, KBroadleaf = 1, KFan = 2, KPandanus = 3, KUmbrella = 4, KCloud = 5, KCasuarina = 6;
        public const int PalmBase = 0, TreeBase = PalmBase + Variants, SpeciesBase = TreeBase + Variants;
        public const int BushBase = SpeciesBase + NewKinds * KindVariants;
        public static int KindBase(int kind) => kind == KCoconut ? PalmBase : kind == KBroadleaf ? TreeBase : SpeciesBase + (kind - 2) * KindVariants;
        public static int KindShapes(int kind) => kind < 2 ? Variants : KindVariants;
        /// <summary>The kind of a tree prototype (proto &lt; BushBase).</summary>
        public static int KindOf(int proto) => proto < TreeBase ? KCoconut : proto < SpeciesBase ? KBroadleaf : 2 + (proto - SpeciesBase) / KindVariants;
        /// <summary>Nominal height of a plant prototype, m (× the instance's scale).</summary>
        public static float ProtoHeight(int proto)
        {
            if (proto >= BushBase) return proto < RockBase ? FloraMeshes.BushHeight : 2f;
            switch (KindOf(proto))
            {
                case KCoconut: return FloraMeshes.PalmHeight;
                case KBroadleaf: return FloraMeshes.TreeHeight;
                case KFan: return FloraMeshes.FanPalmHeight;
                case KPandanus: return FloraMeshes.PandanusHeight;
                case KUmbrella: return FloraMeshes.UmbrellaHeight;
                case KCloud: return FloraMeshes.CloudTreeHeight;
                default: return FloraMeshes.CasuarinaHeight;
            }
        }
        /// <summary>Crown radius of a tree prototype, m (× scale): the canopy's shade on the ground (M19.24, 9.6).</summary>
        public static float CrownRadius(int proto)
        {
            switch (KindOf(proto))
            {
                case KCoconut: return 4.5f;
                case KBroadleaf: return 5f;
                case KFan: return 3f;
                case KPandanus: return 3f;
                case KUmbrella: return 7.5f;
                case KCloud: return 4f;
                default: return 3.5f;
            }
        }
        /// <summary>Rocks: base + (shape · 2 + big) · RockKinds + kind.</summary>
        public const int RockBase = BushBase + Variants;
        /// <summary>Cliff masses (FloraMeshes.Cliff): base + shape · RockKinds + kind; each kind has its own meshes.</summary>
        public const int CliffBase = RockBase + RockShapes * 2 * RockKinds;
        /// <summary>Ground under palms on the sand and dry fronds lying round them (M19.15).</summary>
        public const int GroundBase = CliffBase + FloraMeshes.CliffShapes * RockKinds;
        public const int FrondBase = GroundBase + FloraMeshes.GroundPatchVariants;
        /// <summary>M19.24: coral heads, tables, ridges on the reefs (FloraMeshes.Reef).</summary>
        public const int ReefBase = FrondBase + FloraMeshes.DryFrondVariants;
        public const int ProtoCount = ReefBase + FloraMeshes.ReefShapes;
        public const float ChunkSize = 400f;
        /// <summary>#295: how many times the forest biome draws its trees per cell (1 before: ≈ 55 trees a hectare).</summary>
        public const int ForestDraws = 3;

        public static int RockProto(int shape, bool big, int kind) => RockBase + (shape * 2 + (big ? 1 : 0)) * RockKinds + kind;
        public static int CliffProto(int shape, int kind) => CliffBase + shape * RockKinds + kind;

        /// <summary>One placed thing (map coordinates).</summary>
        public struct Instance
        {
            public ushort proto;
            public float x, y, z, yaw, tiltX, tiltZ, scale;
        }

        /// <summary>What the worker thread prepares: the instances sorted by chunk and prototype.</summary>
        public sealed class Data
        {
            public Instance[] items;
            /// <summary>Per chunk: [first, end) runs of one prototype each.</summary>
            public List<(int chunk, int proto, int start, int count)> runs = new List<(int, int, int, int)>();
            public int chunksX;
            public float origin;
            public float[] chunkMinY, chunkMaxY;
            public int palms, trees, bushes, rocks, palmGrounds, corals, spires;
            /// <summary>Trees of each kind (KCoconut …), for the log.</summary>
            public int[] kinds = new int[KindCount];
            /// <summary>
            /// M19.24 (PLAN_TerrainAAA 10.5, the user: reefs "with collisions like the islands and shoals, later"): every
            /// coral mass as a round obstacle — x, z (map), radius, top y (m; above 0 it stands out of the water). Ready for
            /// grounding and the bot's map of obstacles; nothing collides with it yet (as with the islands, M19.3).
            /// </summary>
            public List<Vector4> reefObstacles = new List<Vector4>();
            /// <summary>The plants' seed (FloraSeed): the grass near the camera takes the same density mask.</summary>
            public ulong seed;
            /// <summary>How bare of plants each map cell of a volcano is (IslandMap.VolcanoBare; null: no volcano).</summary>
            public float[] bare;
            public int bareRes;
            public float bareOrigin, bareCell;
            public float BareAt(float x, float z)
            {
                if (bare == null) return 0f;
                int i = Mathf.Clamp(Mathf.RoundToInt((x - bareOrigin) / bareCell), 0, bareRes - 1);
                int j = Mathf.Clamp(Mathf.RoundToInt((z - bareOrigin) / bareCell), 0, bareRes - 1);
                return bare[j * bareRes + i];
            }
        }

        // ------------------------------------------------------------------ scatter (worker thread: no Unity API)

        /// <summary>Settings copied on the main thread for the worker.</summary>
        public struct Settings
        {
            public float tree, bush, rock;
            /// <summary>The forest biome's trees × this (the player's "forest density": 1/3, 2/3, 1).</summary>
            public float forest;
        }

        /// <summary>The player's forest density (GameSettings.ForestDensity, 0 none … 3 dense): none takes every tree and
        /// palm away, the others scale the forest biome's trees only — a third is the forest before #295 (≈ 55 a hectare),
        /// all of it ≈ 165. A map is scattered with it: it takes hold from the next map.</summary>
        public Settings Capture()
        {
            int lv = Core.GameSettings.ForestDensity;
            return new Settings { tree = lv == 0 ? 0f : treeDensity, bush = bushDensity, rock = rockDensity, forest = lv / 3f };
        }

        /// <summary>
        /// The rock of each island (0 karst limestone, 1 basalt, 2 sandstone; MECHANICS.md M19.6), per map cell from the
        /// nearest island (distance / radius). Terrain layers and rock instances both use it.
        /// </summary>
        public static byte[] RockKindMap(MapData m)
        {
            int res = m.resolution;
            var kind = new byte[res * res];
            int n = m.islands.Count;
            if (n == 0) return kind;
            var isKind = new byte[n];
            // the same choice that shapes the island's rock (MapGen/RockRelief: towers, knife ridges, terraces)
            // cays, atolls and banks are coral: white sand and pale rock, whatever their hash says
            for (int i = 0; i < n; i++)
                isKind[i] = RockRelief.Rocky(m.islands[i].type) ? RockRelief.Geology(m, i) : RockRelief.Limestone;
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    int k = j * res + i;
                    // v16: the land has the rock of the island it belongs to (a mainland lies along a whole edge of
                    // the map: "the nearest centre" gave its far ends to other islands)
                    if (m.owner != null && m.owner[k] >= 0 && m.height[k] > 0f) { kind[k] = isKind[m.owner[k]]; continue; }
                    // every cell, deep water too (was: none below −6 m, which left those cells "limestone" — white sand
                    // under a golden or black beach, and the line between them followed the 16 m grid)
                    float x = m.WorldX(i), z = m.WorldZ(j), best = float.MaxValue;
                    int bi = 0;
                    for (int s = 0; s < n; s++)
                    {
                        var isl = m.islands[s];
                        float dx = x - isl.x, dz = z - isl.z;
                        float d = (dx * dx + dz * dz) / System.Math.Max(1f, isl.radius * isl.radius);
                        if (d < best) { best = d; bi = s; }
                    }
                    kind[k] = isKind[bi];
                }
            return kind;
        }

        /// <summary>
        /// River courses (MECHANICS.md M19.11 / M19.13), 0…1 per map cell: the area draining through a cell (v16: over
        /// the pit-free surface of MapGen/Drainage), from 25 cells, fully from 200, blurred ±1 cell. IslandMap darkens the forest floor there, the
        /// scatter grows the forest denser over it (a dark floor under sparse trees looked like trees on bare earth).
        /// </summary>
        public static float[] ChannelMap(MapData map)
        {
            int res = map.resolution, n = res * res;
            var h = map.height;
            var order = new List<int>();
            for (int k = 0; k < n; k++)
            {
                int i = k % res, j = k / res;
                if (h[k] > 0f && i > 0 && j > 0 && i < res - 1 && j < res - 1) order.Add(k);
            }
            // v16 (M19.27): over a pit-free surface (MapGen/Drainage), so a course runs on to the sea. With the plain
            // lowest-neighbour rule every pit ended it: on seed 16 a fifth of the land drained to the sea and the
            // largest course gathered 3 ha — the dark floors and the denser forest were scraps
            var area = order.Count > 0 ? Drainage.Compute(h, res, 0.01f).area : new float[n];
            var channel = new float[n];
            for (int k = 0; k < n; k++) channel[k] = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((area[k] - 25f) / 175f));
            var tmp = new float[n];
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    float acc = 0f; int c = 0;
                    for (int d = -1; d <= 1; d++) { int q = i + d; if (q < 0 || q >= res) continue; acc += channel[j * res + q]; c++; }
                    tmp[j * res + i] = acc / c;
                }
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    float acc = 0f; int c = 0;
                    for (int d = -1; d <= 1; d++) { int q = j + d; if (q < 0 || q >= res) continue; acc += tmp[q * res + i]; c++; }
                    channel[j * res + i] = acc / c;
                }
            return channel;
        }

        /// <summary>
        /// Scree at the foot of walls (PLAN_TerrainAAA 5.5 / 7.3, MECHANICS.md M19.11), 0…1 per map cell: gentler ground
        /// (slope 0.3–1.2) with a wall (slope over 1.25) within ≈ 50 m and land at least 20 m higher there — the fan of
        /// fallen rock under a cliff. IslandMap turns half its green to the island's rock; the scatter strews boulders.
        /// </summary>
        public static float[] ScreeMap(MapData m)
        {
            int res = m.resolution, n = res * res;
            float cell = m.cellSize;
            var h = m.height;
            var slope = new float[n];
            for (int j = 1; j < res - 1; j++)
                for (int i = 1; i < res - 1; i++)
                {
                    int k = j * res + i;
                    if (h[k] <= 0f) continue;
                    float gx = (h[k + 1] - h[k - 1]) / (2f * cell), gz = (h[k + res] - h[k - res]) / (2f * cell);
                    slope[k] = (float)System.Math.Sqrt(gx * gx + gz * gz);
                }
            var wall = (float[])slope.Clone();
            RockRelief.MaxFilter(wall, res, 3);
            var high = (float[])h.Clone();
            RockRelief.MaxFilter(high, res, 3);
            var sc = new float[n];
            for (int k = 0; k < n; k++)
            {
                if (h[k] <= 0.5f) continue;
                float s = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((wall[k] - 1.25f) / 0.5f))
                        * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((high[k] - h[k] - 20f) / 25f))
                        * Mathf.Clamp01((1.2f - slope[k]) / 0.3f) * Mathf.Clamp01((slope[k] - 0.2f) / 0.15f);
                sc[k] = s;
            }
            // M19.24 (9.2): the generator's scree fans (Talus, v14) are scree too
            if (m.talus != null)
                for (int k = 0; k < n; k++) if (m.talus[k] > sc[k] && h[k] > 0.5f) sc[k] = m.talus[k];
            return sc;
        }

        /// <summary>The seed of a map's plants (the scatter and IslandMap's glades share it).</summary>
        public static ulong FloraSeed(MapData m) => MapHash.Hash((ulong)(uint)m.seed, 0xF10A);

        /// <summary>
        /// The forest's density mask (M19.24, PLAN_TerrainAAA 10.3; the user: "the trees pour out evenly"): × on the
        /// trees' chance, 0 … 1.45. Three octaves (≈ 320, 90 and 28 m) with a threshold: glades — about one tenth of the
        /// forest bare, another tenth thinning to them — and thickets 1.45× where the noise is high. IslandMap turns the
        /// forest floor of the glades to grass with the same mask, so a glade reads from afar too.
        /// </summary>
        public static float ForestCover(ulong floraSeed, float x, float z)
        {
            ulong s = MapHash.Hash(floraSeed, 4);
            float n = 0.6f * Noise2D.Fbm(s, x / 320f, z / 320f, 2) + 0.3f * Noise2D.Fbm(s + 1, x / 90f, z / 90f, 2)
                    + 0.1f * Noise2D.Fbm(s + 2, x / 28f, z / 28f, 1);
            float open = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((n + 0.3f) / 0.12f));
            return open * (1f + 0.45f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((n - 0.1f) / 0.2f)));
        }

        /// <summary>
        /// How far from the water a palm may stand, m (M19.24, PLAN_TerrainAAA 10.1; the user: "no palms by the water"):
        /// 30 m ± 8 m by a slow noise (≈ 70 m), so the line where the palms begin is ragged, not a contour. Nearer —
        /// bushes, the ground under them and stones only.
        /// </summary>
        public static float PalmSetback(ulong floraSeed, float x, float z) =>
            30f + 8f * Mathf.Clamp(Noise2D.Fbm(MapHash.Hash(floraSeed, 5), x / 70f, z / 70f, 2) / 0.3f, -1.5f, 1.5f);

        /// <summary>
        /// Where each kind of tree grows (M19.24, PLAN_TerrainAAA 10.2 + 9.4 "vegetation by height and moisture"), its
        /// weight 0…≈1.5 at a spot: shore — m to the water; h — height, m; rel — height over the island's top
        /// (0 shore … 1 summit); wet / dry — the ground's hollowness (valleys, river courses) or crest-ness, 0…1;
        /// slope (rise per m); sand — the spot is beach. The scatter multiplies it by the kind's own grove noise.
        /// </summary>
        public static float Niche(int kind, float shore, float h, float rel, float wet, float dry, float slope, bool sand, float setback)
        {
            float S(float v, float a, float b) => Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((v - a) / (b - a)));
            bool palmOk = shore >= setback;
            switch (kind)
            {
                case KCoconut:   // the coast and the lowlands
                    return palmOk ? (1f - S(shore, 160f, 320f) * 0.85f) * (1f - S(h, 25f, 60f) * 0.9f) * (sand ? 1.2f : 1f) : 0f;
                case KFan:       // moist lowland and lower slopes, under and among the broadleaf
                    return palmOk && !sand ? 0.55f * (1f - S(rel, 0.35f, 0.65f)) * (0.4f + wet) : 0f;
                case KPandanus:  // the back of the beach and the coastal scrub
                    return shore >= setback * 0.8f ? 0.75f * (1f - S(shore, 60f, 160f)) * (1f - S(h, 10f, 25f)) * (sand ? 1f : 0.6f) : 0f;
                case KBroadleaf: // inland, wetter ground, up to the cloud forest
                    return sand ? 0f : S(shore, 40f, 160f) * (0.55f + 0.8f * wet) * (1f - 0.7f * S(rel, 0.62f, 0.85f)) * (1f - 0.4f * dry);
                case KUmbrella:  // open dry lowland and gentle dry slopes
                    return sand ? 0f : 0.45f * S(shore, 40f, 120f) * (0.3f + dry) * (1f - S(rel, 0.4f, 0.65f)) * (1f - S(slope, 0.5f, 0.9f));
                case KCloud:     // the summits: low dense mossy forest above ≈ 60 % of the island's height
                    return sand ? 0f : 1.6f * S(rel, 0.52f, 0.72f) * S(h, 45f, 90f);
                default:         // casuarina: windswept dry ridges and steep slopes, and the sandy backshore
                    return (sand ? (palmOk ? 0.25f : 0f) : 0.6f * dry * S(slope, 0.25f, 0.7f) + 0.15f * S(rel, 0.3f, 0.6f)) * (1f - 0.8f * S(rel, 0.75f, 0.9f));
            }
        }

        /// <summary>Places the plants and rocks of a map (deterministic from its seed).</summary>
        public static Data Scatter(MapData m, Settings s, byte[] rockKind, TerrainDetail detail = null, float[] scree = null, float[] channel = null, float[] volcanoBare = null)
        {
            int res = m.resolution;
            float cell = m.cellSize;
            var moist = m.Moisture;
            var h = m.height;
            // distance from each land cell to the water, m (palms keep to the shore, forests thin on the tops)
            var water = new bool[res * res];
            bool anyWater = false, anyLand = false;
            for (int k = 0; k < water.Length; k++) { water[k] = h[k] <= 0f; anyWater |= water[k]; anyLand |= !water[k]; }
            var toWater = new float[res * res];
            if (anyWater && anyLand) DistanceField.Compute(water, res, toWater, new int[res * res]);
            var landMask = new bool[res * res];
            for (int k = 0; k < landMask.Length; k++) landMask[k] = !water[k];
            var toLand = new float[res * res];
            if (anyLand) DistanceField.Compute(landMask, res, toLand, new int[res * res]);

            // the highest ground within ≈ 200 m: rock in the sea only off high rocky shores (as RockRelief's stacks)
            var nearHigh = (float[])h.Clone();
            RockRelief.MaxFilter(nearHigh, res, 12);

            // M19.24 (9.4): the ground's hollowness — the mean of the heights round it (≈ ±50 m) minus its own: + in
            // valleys and hollows (wet), − on crests and spurs (dry); and each island's top (the highest ground within
            // ≈ 640 m) for the height over the island
            var mean = new float[res * res];
            {
                var tmpB = new float[res * res];
                for (int k = 0; k < mean.Length; k++) mean[k] = System.Math.Max(0f, h[k]);
                for (int pass = 0; pass < 2; pass++) { Blur(mean, tmpB, res, 3, true); Blur(tmpB, mean, res, 3, false); }
            }
            // (on a 4× coarser grid: a 40-cell max filter at full size was ≈ 0.2 s)
            int cr = (res + 3) / 4;
            var topC = new float[cr * cr];
            for (int k = 0; k < topC.Length; k++) topC[k] = float.MinValue;
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    int q = (j / 4) * cr + i / 4;
                    if (h[j * res + i] > topC[q]) topC[q] = h[j * res + i];
                }
            RockRelief.MaxFilter(topC, cr, 10);
            float IslandTop(int i, int j) => topC[(j / 4) * cr + i / 4];

            ulong seed = FloraSeed(m);
            ulong sClump = MapHash.Hash(seed, 1);
            ulong sGrove = MapHash.Hash(seed, 2);   // M19.18: palm groves on the beaches
            ulong sKinds = MapHash.Hash(seed, 3);   // M19.24: each kind's own grove noise
            var d = new Data { seed = seed, bare = volcanoBare, bareRes = res, bareOrigin = m.origin, bareCell = cell };
            // 2026-12-10 (PLAN_Perf, the user: "yes"): the rows on all cores. Every cell has its own random numbers
            // (MapHash of the cell) and every row its own list and counts, joined in row order afterwards: the same
            // plants, in the same order, as one thread made them (was ≈ 1.4 s on one core)
            var rowItems = new List<Instance>[res];
            var rowData = new Data[res];
            System.Threading.Tasks.Parallel.For(1, res - 1, SailingGame.MapGen.MapThreads.Options, j =>
            {
                var rl = new List<Instance>(64);
                var rd = new Data();
                var kindW = new float[KindCount];
                rowItems[j] = rl;
                rowData[j] = rd;
                for (int i = 1; i < res - 1; i++)
                {
                    int k = j * res + i;
                    float hk = h[k];
                    if (hk < -5f) continue;
                    var b = (Biome)m.biome[k];
                    float gx = (h[k + 1] - h[k - 1]) / (2f * cell), gz = (h[k + res] - h[k - res]) / (2f * cell);
                    float slope = (float)System.Math.Sqrt(gx * gx + gz * gz);
                    float shore = toWater[k] * cell;          // m to the water (land cells)
                    float x0 = m.WorldX(i), z0 = m.WorldZ(j);
                    var rng = new MapRandom(MapHash.Hash(seed, (ulong)k));
                    int kind = rockKind != null ? rockKind[k] : 0;
                    // clumps: woods and glades, not an even carpet
                    float clump = 0.5f + 0.5f * Noise2D.Fbm(sClump, x0 / 140f, z0 / 140f, 2);

                    // v18 (GitHub #76, M19.30): nothing on a needle or a pointed top of the rock detail — over the ground
                    // ≈ r round it by more than 0.6 r (≈ 31° down on every side); a stone stood on the tip of one
                    Vector2? Put(int proto, float scale, float sink, float tilt, float peakR = 2.5f)
                    {
                        float x = x0 + rng.Range(-0.5f, 0.5f) * cell, z = z0 + rng.Range(-0.5f, 0.5f) * cell;
                        if (detail != null && detail.Peak(x, z, peakR) > 0.6f * peakR) return null;
                        float y = detail != null ? detail.Height(x, z) : m.Sample(x, z);
                        rl.Add(new Instance
                        {
                            proto = (ushort)proto, x = x, y = y - sink, z = z, yaw = rng.Range(0f, 360f),
                            tiltX = rng.Range(-tilt, tilt), tiltZ = rng.Range(-tilt, tilt), scale = scale,
                        });
                        return new Vector2(x, z);
                    }
                    // how much of the ground at (px, pz) is beach: the four cells round it, bilinear (the terrain's weights
                    // blend the same way, so a palm in a "grass" cell can stand on sand)
                    float SandShare(float px, float pz)
                    {
                        float fx = (px - m.origin) / cell, fz = (pz - m.origin) / cell;
                        int ii = Mathf.Clamp((int)fx, 0, res - 2), jj = Mathf.Clamp((int)fz, 0, res - 2);
                        float tx = Mathf.Clamp01(fx - ii), tz = Mathf.Clamp01(fz - jj);
                        float S(int q) => (Biome)m.biome[q] == Biome.Sand ? 1f : 0f;
                        int q0 = jj * res + ii;
                        return (S(q0) * (1f - tx) + S(q0 + 1) * tx) * (1f - tz) + (S(q0 + res) * (1f - tx) + S(q0 + res + 1) * tx) * tz;
                    }
                    float G(float px, float pz) => detail != null ? detail.Height(px, pz) : m.Sample(px, pz);
                    // something lying flat on the ground at (px, pz): turned round yaw, tilted to the ground's slope there
                    void Lay(int proto, float px, float pz, float scale, float lift, float yaw)
                    {
                        const float e = 1.5f;
                        float y = G(px, pz);
                        Vector3 nrm = new Vector3(G(px - e, pz) - G(px + e, pz), 2f * e, G(px, pz - e) - G(px, pz + e)).normalized;
                        // Euler(x, yaw, z) turns z, then x, then yaw: the normal in the yawed frame gives x and z
                        Vector3 nl = Quaternion.Euler(0f, -yaw, 0f) * nrm;
                        float tz = Mathf.Asin(Mathf.Clamp(-nl.x, -1f, 1f)) * Mathf.Rad2Deg;
                        float tx = Mathf.Atan2(nl.z, nl.y) * Mathf.Rad2Deg;
                        rl.Add(new Instance { proto = (ushort)proto, x = px, y = y + lift, z = pz, yaw = yaw, tiltX = tx, tiltZ = tz, scale = scale });
                    }
                    // M19.15 (the user: a palm on the sand "is just on yellow — the eye catches on it; put some texture under
                    // it, not the same one"): a patch of litter, dark earth and roots under it, and 0–3 dry fronds round it
                    void PalmGround(Vector2 at, float palmScale)
                    {
                        rd.palmGrounds++;
                        Lay(GroundBase + rng.Range(0, FloraMeshes.GroundPatchVariants), at.x, at.y,
                            rng.Range(2.2f, 4.2f) * Mathf.Sqrt(palmScale), 0.03f, rng.Range(0f, 360f));
                        int fronds = rng.Range(0, 4);
                        for (int f = 0; f < fronds; f++)
                        {
                            float ang = rng.Range(0f, 6.2832f), rr = rng.Range(0.8f, 3.5f);
                            Lay(FrondBase + rng.Range(0, FloraMeshes.DryFrondVariants), at.x + Mathf.Cos(ang) * rr, at.y + Mathf.Sin(ang) * rr,
                                rng.Range(0.75f, 1.15f), 0.01f, rng.Range(0f, 360f));
                        }
                    }
                    // M19.24: the spot's niche — hollow (wet) or crest (dry), height over the island, the palms' setback,
                    // the forest's density mask (10.3: glades and thickets, denser in valleys, thinner on crests)
                    float hollow = mean[k] - System.Math.Max(0f, hk);
                    float chanK = channel != null ? channel[k] : 0f;
                    float wet = Mathf.Clamp01(hollow / 12f + chanK * 0.8f), dry = Mathf.Clamp01(-hollow / 12f);
                    // M19.29: the island's moisture (windward / lee side, its own climate, cloud on the tops) moves every
                    // kind's niche — the dry side grows umbrella trees and casuarinas, the wet one broadleaf and fan palms
                    float mo = moist != null ? moist[k] : 0.5f;
                    wet = Mathf.Clamp01(wet + (mo - 0.5f) * 1.3f);
                    dry = Mathf.Clamp01(dry + (0.5f - mo) * 1.5f);
                    float top = IslandTop(i, j);
                    float rel = top > 5f ? Mathf.Clamp01(hk / top) : 0f;
                    // the tree may land up to half a cell nearer the water than the cell's centre: the setback counts that
                    bool landHere = hk > 0f;
                    float setback = landHere ? PalmSetback(seed, x0, z0) + 0.5f * cell : 0f;
                    bool sandHere = b == Biome.Sand;
                    float cover = landHere && (b == Biome.Forest || b == Biome.Grass) ? ForestCover(seed, x0, z0) * (1f + 0.35f * wet) * (1f - 0.35f * dry) * MapMoisture.Cover(mo) : 1f;
                    bool kindsReady = false;
                    float kindSum = 0f;
                    // M19.24 (10.2): which kind a tree here is — each kind's niche × its own grove noise (≈ 260 m: where one
                    // kind's noise is high it rules a grove of its own, where several are close the forest is mixed) × tight
                    // clumps (≈ 30 m: small groups of one kind inside a mixed wood); a weighted draw
                    int PickKind()
                    {
                        if (!kindsReady)
                        {
                            kindsReady = true;
                            for (int q = 0; q < KindCount; q++)
                            {
                                float w = Niche(q, shore, hk, rel, wet, dry, slope, sandHere, setback);
                                if (w > 0f)
                                {
                                    ulong sq = MapHash.Hash(sKinds, (ulong)q);
                                    float g = Mathf.Clamp01(0.5f + 1.4f * Noise2D.Fbm(sq, x0 / 260f, z0 / 260f, 2));
                                    float c = 0.6f + 0.8f * Mathf.Clamp01(0.5f + 1.5f * Noise2D.Fbm(sq + 7, x0 / 30f, z0 / 30f, 1));
                                    w *= (0.06f + 1.5f * g * g) * c;
                                }
                                kindW[q] = w; kindSum += w;
                            }
                        }
                        if (kindSum <= 1e-5f) return -1;
                        float r = rng.Range(0f, kindSum);
                        int last = -1;
                        for (int q = 0; q < KindCount; q++)
                        {
                            if (kindW[q] <= 0f) continue;
                            last = q;
                            r -= kindW[q];
                            if (r <= 0f) return q;
                        }
                        return last;
                    }
                    // a volcano's ash and crater (IslandMap.VolcanoBare): no trees; a few shrubs only on the ash's ragged edge
                    float alive = volcanoBare != null ? 1f - volcanoBare[k] : 1f;
                    void Tree(float chance)
                    {
                        if (!rng.Chance(chance * s.tree * alive * alive) || slope > 1.45f) return;   // v11: 1.1 → 1.45 with the forest up the steeper mountains   // 2026-12-09 (late night): was 0.9 — forest up the ≈ 40° valley sides
                        int kd = PickKind();
                        if (kd < 0) return;
                        int proto = KindBase(kd) + rng.Range(0, KindShapes(kd));
                        float sc = kd == KCoconut ? Spread(ref rng, 0.6f, 1.5f) : kd == KBroadleaf ? Spread(ref rng, 0.55f, 1.7f)
                                 : kd == KCloud ? Spread(ref rng, 0.6f, 1.3f) : Spread(ref rng, 0.65f, 1.35f);
                        float sink = kd == KPandanus ? 0.3f : kd == KCoconut ? 0.4f : 0.5f;
                        float tilt = kd == KCoconut || kd == KFan || kd == KCasuarina ? 1.5f : kd == KCloud ? 6f : 3f;
                        var put = Put(proto, sc, sink, tilt);
                        if (put == null) return;
                        var at = put.Value;
                        rd.kinds[kd]++;
                        if (kd == KCoconut || kd == KFan) rd.palms++; else rd.trees++;
                        if ((kd == KCoconut || kd == KPandanus) && SandShare(at.x, at.y) > 0.25f) PalmGround(at, sc);
                    }
                    void Bush(float chance)
                    {
                        if (!rng.Chance(chance * s.bush * alive) || slope > 1.5f) return;   // v11: was 1.2
                        if (Put(BushBase + rng.Range(0, Variants), Spread(ref rng, 0.45f, 2f), 0.2f, 6f) != null) rd.bushes++;
                    }
                    void Rock(float chance, bool big, float minS, float maxS, float sinkShare)
                    {
                        if (!rng.Chance(chance * s.rock)) return;
                        float sc = rng.Range(minS, maxS);
                        // a stone is checked over its own size: a 4 m boulder on a top 4 m across sat on a point
                        if (Put(RockProto(rng.Range(0, RockShapes), big, kind), sc, sc * sinkShare, 25f, Mathf.Max(2.5f, sc)) != null) rd.rocks++;
                    }
                    // A group of brown stones on the sand or in the surf (2026-12-09, replaces the shingle and beachrock
                    // textures, CLAUDE.md): 2–6 pieces round one spot, one bigger, slabs lying flat, the rest half buried
                    void StoneGroup(float chance, float maxS)
                    {
                        if (!rng.Chance(chance * s.rock)) return;
                        float cx = x0 + rng.Range(-0.5f, 0.5f) * cell, cz = z0 + rng.Range(-0.5f, 0.5f) * cell;
                        int pieces = rng.Range(2, 7);
                        for (int p = 0; p < pieces; p++)
                        {
                            float sc = p == 0 ? rng.Range(0.6f, 1f) * maxS : Spread(ref rng, 0.25f, 0.65f) * maxS;
                            float ang = rng.Range(0f, 6.2832f), rr = p == 0 ? 0f : rng.Range(0.8f, 2.4f) * maxS;
                            float x = cx + Mathf.Cos(ang) * rr, z = cz + Mathf.Sin(ang) * rr;
                            int shape = rng.Chance(0.3f) ? 4 : rng.Chance(0.35f) ? rng.Range(5, 7) : rng.Range(0, 4);
                            float tilt = shape == 4 ? 6f : 18f;
                            float y = detail != null ? detail.Height(x, z) : m.Sample(x, z);
                            rl.Add(new Instance
                            {
                                proto = (ushort)RockProto(shape, sc > 2.5f, BeachRockKind), x = x, y = y - sc * rng.Range(0.2f, 0.45f), z = z,
                                yaw = rng.Range(0f, 360f), tiltX = rng.Range(-tilt, tilt), tiltZ = rng.Range(-tilt, tilt), scale = sc,
                            });
                            rd.rocks++;
                        }
                    }
                    // a sandy beach within r metres of this cell
                    bool SandWithin(float r)
                    {
                        int rr = Mathf.CeilToInt(r / cell);
                        for (int dj = -rr; dj <= rr; dj++)
                            for (int di = -rr; di <= rr; di++)
                            {
                                int ii = i + di, jj = j + dj;
                                if (ii < 0 || jj < 0 || ii >= res || jj >= res || di * di + dj * dj > rr * rr) continue;
                                if ((Biome)m.biome[jj * res + ii] == Biome.Sand) return true;
                            }
                        return false;
                    }
                    float screeHere = scree != null ? scree[k] : 0f;
                    float chan = channel != null ? channel[k] : 0f;
                    // a cliff mass (PLAN_TerrainAAA §8): its face turned downhill, leaning a little into the slope, the
                    // back and foot buried; on walls they overlap into one broken rock face
                    void Cliff(float chance, float minS, float maxS, int shape)
                    {
                        if (!rng.Chance(chance * s.rock)) return;
                        float sc = rng.Range(minS, maxS);
                        // M19.15 (the user: dark mossy blocks "must not be on sandy beaches, and they are almost
                        // everywhere"): none with a sandy beach within its size + 25 m
                        if (SandWithin(sc + 25f)) return;
                        // 2026-12-09 (v11, the user: the blocks "do not fit on this gentle hill", tall slabs stood on a low
                        // islet's top like tombstones): on land only where there is a wall — ≥ 30 m of relief within two
                        // cells — and no block taller than the ground rising above it (a mass shows ≈ 0.85 × its scale)
                        if (hk > 0f)
                        {
                            float lo = float.MaxValue, hi = float.MinValue, up = float.MinValue;
                            for (int dj = -2; dj <= 2; dj++)
                                for (int di = -2; di <= 2; di++)
                                {
                                    int q = k + dj * res + di;
                                    if (q < 0 || q >= h.Length) continue;
                                    float v = h[q];
                                    if (v < lo) lo = v;
                                    if (v > hi) hi = v;
                                    if (di >= -1 && di <= 1 && dj >= -1 && dj <= 1 && v > up) up = v;
                                }
                            if (hi - lo < 30f) return;
                            sc = Mathf.Min(sc, (up - hk + 3f) / 0.85f);
                            if (sc < minS * 0.6f) return;
                        }
                        float len = Mathf.Max(1e-4f, slope);
                        float dx = slope > 0.05f ? -gx / len : 0f, dz = slope > 0.05f ? -gz / len : 1f;
                        float yaw = Mathf.Atan2(dx, dz) * Mathf.Rad2Deg + rng.Range(-25f, 25f);
                        float x = x0 + rng.Range(-0.5f, 0.5f) * cell - dx * sc * 0.3f, z = z0 + rng.Range(-0.5f, 0.5f) * cell - dz * sc * 0.3f;
                        float y = detail != null ? detail.Height(x, z) : m.Sample(x, z);
                        // M19.12 (the user's sea stack: blocks stuck on a smooth cone, hanging off its top): the mass's back
                        // (uphill) and both sides must be in the ground — where the ground falls away behind or beside it
                        // (a narrow top, a ridge, a stack) it would hang in the air like a box glued on
                        {
                            float Gh(float px, float pz) => detail != null ? detail.Height(px, pz) : m.Sample(px, pz);
                            float sx = dz, sz = -dx;   // along the contour
                            float r = sc * 0.9f;
                            if (Gh(x - dx * r, z - dz * r) < y - sc * 0.25f) return;            // the back
                            if (Gh(x + sx * r, z + sz * r) < y - sc * 0.6f) return;             // the sides
                            if (Gh(x - sx * r, z - sz * r) < y - sc * 0.6f) return;
                        }
                        rl.Add(new Instance
                        {
                            proto = (ushort)CliffProto(shape, kind), x = x, y = y - sc * rng.Range(0.25f, 0.45f), z = z, yaw = yaw,
                            tiltX = -rng.Range(0f, 12f), tiltZ = rng.Range(-6f, 6f), scale = sc,
                        });
                        rd.rocks++;
                    }
                    // the shapes each rock breaks into: basalt columns and slabs, karst walls and spires, sandstone blocks
                    // M19.16 (the user: green on every ledge, as on the references): undergrowth where the detailed
                    // ground of a rock wall is a bench (TerrainDetail ledges), not a riser — the shader greens the same
                    // benches (IslandTerrain.shader, _Ledge)
                    void LedgePlants(int tries, float chance)
                    {
                        for (int t = 0; t < tries; t++)
                        {
                            if (!rng.Chance(chance * s.bush)) continue;
                            float x = x0 + rng.Range(-0.5f, 0.5f) * cell, z = z0 + rng.Range(-0.5f, 0.5f) * cell;
                            const float e = 1.5f;
                            float y = G(x, z);
                            float sx = (G(x + e, z) - G(x - e, z)) / (2f * e), sz = (G(x, z + e) - G(x, z - e)) / (2f * e);
                            if (sx * sx + sz * sz > 0.7f * 0.7f || y < 3f) continue;   // ≈ 35°: the risers stay bare
                            rl.Add(new Instance
                            {
                                proto = (ushort)(BushBase + rng.Range(0, Variants)), x = x, y = y - 0.2f, z = z, yaw = rng.Range(0f, 360f),
                                tiltX = rng.Range(-6f, 6f), tiltZ = rng.Range(-6f, 6f), scale = Spread(ref rng, 0.45f, 1.6f),
                            });
                            rd.bushes++;
                        }
                    }

                    // M19.24 (PLAN_TerrainAAA 9.3, the plan: "the heightmap holds no overhangs or needles; the mountains'
                    // silhouette is seen from the whole map"): knife blades and spires of rock on the sharpest crests — a
                    // cell that falls ≥ 9 m to both sides along one of four directions (x, z, the diagonals), on high ground.
                    // A wall slab along the crest (its long side on the ridge) or a column; buried by ≈ half; the terrain's own
                    // rock (IslandCliff shader), and StampCliffs turns the green round it to the same rock
                    void Spire()
                    {
                        if (hk < 35f) return;
                        int[] offs = { 1, res, res + 1, res - 1 };
                        float best = 0f; int bo = -1;
                        for (int o = 0; o < 4; o++)
                        {
                            int a = k - offs[o], c = k + offs[o];
                            if (a < 0 || c >= h.Length) continue;
                            float drop = System.Math.Min(hk - h[a], hk - h[c]) / (o >= 2 ? 1.414f : 1f);
                            if (drop > best) { best = drop; bo = o; }
                        }
                        if (bo < 0 || best < 9f) return;
                        // v18 (GitHub #76): a crest, not a top — along the crest (across the fall) the ground must not drop
                        // nearly as much; a cell falling away on every side was a needle with a slab stood on its tip
                        {
                            int po = offs[bo ^ 1], a = k - po, c = k + po;
                            if (a >= 0 && c < h.Length && System.Math.Min(hk - h[a], hk - h[c]) / (bo >= 2 ? 1.414f : 1f) > 0.5f * best) return;
                        }
                        float sharp = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((best - 9f) / 14f));
                        if (!rng.Chance(0.22f * sharp * s.rock)) return;
                        // the crest runs across the direction it falls away in
                        Vector2 fall = bo == 0 ? new Vector2(1f, 0f) : bo == 1 ? new Vector2(0f, 1f) : bo == 2 ? new Vector2(0.707f, 0.707f) : new Vector2(-0.707f, 0.707f);
                        Vector2 along = new Vector2(-fall.y, fall.x);
                        int shape = kind == RockRelief.Basalt ? (rng.Chance(0.5f) ? 0 : 2) : kind == RockRelief.Sandstone ? (rng.Chance(0.6f) ? 0 : 1) : (rng.Chance(0.6f) ? 2 : 0);
                        float sc = rng.Range(5f, 11f) * (0.7f + 0.3f * sharp);
                        float x = x0 + rng.Range(-0.3f, 0.3f) * cell, z = z0 + rng.Range(-0.3f, 0.3f) * cell;
                        float y = G(x, z);
                        float yaw = Mathf.Atan2(-along.y, along.x) * Mathf.Rad2Deg + rng.Range(-12f, 12f);
                        rl.Add(new Instance
                        {
                            proto = (ushort)CliffProto(shape, kind), x = x, y = y - sc * rng.Range(0.4f, 0.55f), z = z, yaw = yaw,
                            tiltX = rng.Range(-5f, 5f), tiltZ = rng.Range(-5f, 5f), scale = sc,
                        });
                        rd.rocks++; rd.spires++;
                    }
                    // M19.24 (PLAN_TerrainAAA 10.5; the user: "reefs not only a texture but a volume model, a little above
                    // the water and under it as you sail up"): coral masses on the reef cells — 1–4 round one spot, heads,
                    // tables, ridges, knob clusters and flat platforms; about a third of the tops 0.3–0.9 m out of the water, the
                    // rest 0.3–1.6 m under it; the foot in the sea floor. Each is a round obstacle (Data.reefObstacles)
                    void Coral()
                    {
                        if (!rng.Chance(0.32f * s.rock)) return;
                        float cx = x0 + rng.Range(-0.5f, 0.5f) * cell, cz = z0 + rng.Range(-0.5f, 0.5f) * cell;
                        int pieces = rng.Range(1, 5);
                        for (int p = 0; p < pieces; p++)
                        {
                            float ang = rng.Range(0f, 6.2832f), rr = p == 0 ? 0f : rng.Range(2f, 5f);
                            float x = cx + Mathf.Cos(ang) * rr, z = cz + Mathf.Sin(ang) * rr;
                            float g = G(x, z);
                            if (g > -0.2f || g < -4.5f) continue;
                            float pick = rng.Range(0f, 1f);
                            int shape = pick < 0.3f ? 0 : pick < 0.5f ? 1 : pick < 0.65f ? 2 : pick < 0.85f ? 3 : 4;
                            if (shape == 4 && g < -1.4f) shape = 0;   // the flat reef platform only in the shallowest
                            float th = CoralTop[shape];
                            // (first build: 0.1–0.5 m out of the water — the waves hid them from a deck)
                            float top = rng.Chance(0.3f) ? rng.Range(0.3f, 0.9f) : -rng.Range(0.3f, 1.6f);
                            top = System.Math.Max(top, g + 0.4f);
                            float sc = shape == 4 ? rng.Range(2f, 5f) : (top - g) / (th + 0.2f);
                            if (sc > 7f) continue;   // deeper than a mass reaches: the reef's own slope
                            sc = System.Math.Max(sc, 0.7f);
                            float y = shape == 4 ? g - 0.05f * sc : top - th * sc;
                            rl.Add(new Instance
                            {
                                proto = (ushort)(ReefBase + shape), x = x, y = y, z = z, yaw = rng.Range(0f, 360f),
                                tiltX = rng.Range(-5f, 5f), tiltZ = rng.Range(-5f, 5f), scale = sc,
                            });
                            rd.reefObstacles.Add(new Vector4(x, z, sc * CoralRadius[shape], y + th * sc));
                            rd.corals++;
                        }
                    }

                    switch (b)
                    {
                        case Biome.Forest:
                            // ≈ 1.2 trees a cell (was ≈ 2: 17 M triangles flying over a forest map); the canopy texture
                            // fills the gaps from afar
                            // M19.13 (the user: "the forest is too sparse, few kinds of bushes"; green trees standing alone on
                            // the dark forest floor catch the eye): ≈ 2 trees a cell (was ≈ 1.2), more in the river courses,
                            // whose floor is the darkest; undergrowth ≈ 1.2 a cell (was 0.4), of six kinds (FloraMeshes.Bush)
                            // M19.24 (10.3): × the density mask — glades, thickets, denser in the valleys, thinner on crests;
                            // shrubs come up in the glades
                            // #295 (the references: a closed canopy, no ground between the crowns; Serious Sam 4 ≈ 160 trees
                            // a hectare): three times the draws — ≈ 4.3 trees a 16 m cell, ≈ 165 / ha (was ≈ 55 / ha, the
                            // crowns could cover at most ≈ 42 % of the ground). Beyond 350 m they are impostors (2 triangles)
                            // × the player's forest density (Capture: a third is one draw's worth, as before #295)
                            for (int rep = 0; rep < ForestDraws; rep++)
                            {
                                float fd = s.forest;
                                Tree(0.8f * (0.55f + 0.6f * clump) * cover * fd); Tree(0.45f * (0.55f + 0.6f * clump) * cover * fd);
                                Tree((0.55f * (0.4f + 0.6f * clump) + 0.6f * chan) * cover * fd); Tree(0.5f * chan * cover * fd);
                            }
                            Bush(0.45f); Bush(0.35f * clump + 0.4f * chan); Bush(0.3f); Bush(0.2f * clump);
                            Bush(0.45f * Mathf.Clamp01(1f - cover)); Bush(0.45f * Mathf.Clamp01(1f - cover));   // #295: undergrowth fills the glades (was one draw)
                            if (slope > 0.5f) Rock(0.05f, false, 1.2f, 3.5f, 0.35f);
                            if (screeHere > 0.05f) { Rock(0.3f * screeHere, false, 0.8f, 3f, 0.3f); Rock(0.25f * screeHere, false, 0.5f, 1.6f, 0.3f); }
                            break;
                        case Biome.Grass:
                            Tree((0.12f * clump + (shore < 80f ? 0.15f : 0f)) * Mathf.Min(1f, 0.4f + 0.6f * cover));
                            Bush(0.25f + 0.35f * clump); Bush(0.15f * clump); Bush(0.2f + 0.3f * chan);
                            Tree(0.4f * chan * Mathf.Min(1f, cover));
                            Rock(0.03f, false, 0.8f, 2.5f, 0.35f);
                            if (screeHere > 0.05f) { Rock(0.35f * screeHere, false, 0.8f, 3f, 0.3f); Rock(0.3f * screeHere, false, 0.5f, 1.6f, 0.3f); }
                            break;
                        case Biome.Sand:
                            // palms on the back of the beach (the references: a fringe of palms over white sand)
                            // M19.18 (the user: the palms on the sand "look the same everywhere — a density with noise"):
                            // groves ≈ 60–150 m (sharp threshold of a slow noise) with tight clumps ≈ 25 m inside, bare
                            // stretches between, the odd lone palm; thicker toward the back of the beach
                            // M19.24 (10.1): not nearer the water than the palms' setback (≈ 30 m ± 8, was 12 m)
                            if (hk > 0.6f && shore > setback * 0.8f)
                            {
                                float grove = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((Noise2D.Fbm(sGrove, x0 / 110f, z0 / 110f, 2) + 0.05f) / 0.35f));
                                float tight = 0.35f + 0.65f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((Noise2D.Fbm(sGrove + 1, x0 / 25f, z0 / 25f, 2) + 0.15f) / 0.4f));
                                float back = Mathf.Clamp01((shore - setback) / 30f);
                                Tree(0.03f + 0.75f * grove * grove * tight * (0.5f + 0.5f * back));
                            }
                            Bush(hk > 0.8f && shore > 18f ? 0.08f : 0f);
                            // stones on the beach as objects only, in groups (the shingle / slab textures are gone)
                            StoneGroup(hk < 2.5f ? 0.035f : 0.015f, 1.6f);
                            break;
                        case Biome.Rock:
                            Rock(0.22f, false, 1f, 4f, 0.35f);
                            if (screeHere > 0.05f) Rock(0.3f * screeHere, false, 0.6f, 2.5f, 0.3f);
                            // M19.16 (the user: "you made separate stone objects and just set them into our gentle low-poly
                            // rocks"): no cliff masses on land any more — the terrain's own relief (TerrainDetail: plates,
                            // ledges, buttresses) is the rock
                            Bush(0.12f);   // M19.13: no trees on bare rock (a lone green tree on grey stone stood out)
                            LedgePlants(3, 0.35f);
                            Spire();
                            break;
                        case Biome.Cliff:
                            // Not on the walls themselves (steeper than ≈ 56°): there the blocks stuck out of the karst
                            // towers' faces like eggs; the terrain shader textures walls from the side now (2026-12-09)
                            // 2026-12-09 (§8): the round big boulders (eggs on the karst walls) gave way to cliff masses
                            // turned to the slope: on the walls they cover the heightmap's smooth face with broken rock
                            // scale 7–18 (≈ 20–50 m wide, 1.5–3 cells): a wall's pieces overlap into one face
                            // v11: only from slope 1.25 (≈ 51°), fully from 2 — the cliff biome starts at 1.1 and the
                            // smooth cones of small islets got a crust of blocks
                            // M19.15 (the user: the joints of masses and wall "still show — or make the terrain that shape
                            // at once"): a third of the masses; the wall's own relief (TerrainDetail: buttresses and
                            // gullies) carries the broken face
                            // M19.16: none at all now (see Biome.Rock) — the masses stood out of the walls like
                            // separate objects; the walls carry ledges and plates of their own, with green on the benches
                            LedgePlants(3, 0.3f);
                            if (slope < 1.2f) Rock(0.25f, false, 1.5f, 4.5f, 0.3f);   // talus at the foot
                            Spire();
                            break;
                        default:
                            if (b == Biome.Reef) Coral();
                            // brown stones in the surf off any shore, just under the water (2026-12-09)
                            if (hk > -1.8f && toLand[k] * cell < 45f) StoneGroup(0.025f, 1.8f);
                            // in the sea: stacks and boulders off rocky shores (the references: rocks in the surf)
                            if (hk > -4f && toLand[k] * cell < 90f && nearHigh[k] > 35f && (b == Biome.SeabedRock || rng.Chance(0.25f)))
                            {
                                // #222 (the user: rock spikes "along the sea very often, nearly everywhere" — in the
                                // shallows before beaches under a tall hill): no boulders within 30 m of a sandy beach
                                if (!SandWithin(30f)) Rock(0.07f, false, 1.5f, 5f, 0.3f);
                                // stacks and reefs of broken rock off the cliffs
                                Cliff(0.012f, 4f, 11f, kind == RockRelief.Basalt ? 2 : kind == RockRelief.Sandstone ? 1 : (rng.Chance(0.5f) ? 2 : 0));
                            }
                            break;
                    }
                }
            });
            var list = new List<Instance>(64 * 1024);
            for (int j = 1; j < res - 1; j++)
            {
                var rd = rowData[j];
                list.AddRange(rowItems[j]);
                d.palms += rd.palms; d.trees += rd.trees; d.bushes += rd.bushes; d.rocks += rd.rocks;
                d.palmGrounds += rd.palmGrounds; d.corals += rd.corals; d.spires += rd.spires;
                for (int q = 0; q < KindCount; q++) d.kinds[q] += rd.kinds[q];
                d.reefObstacles.AddRange(rd.reefObstacles);
            }

            // sort into chunks
            d.chunksX = Mathf.Max(1, Mathf.CeilToInt(m.size / ChunkSize));
            d.origin = m.origin;
            int chunks = d.chunksX * d.chunksX;
            d.chunkMinY = new float[chunks];
            d.chunkMaxY = new float[chunks];
            for (int c = 0; c < chunks; c++) { d.chunkMinY[c] = float.MaxValue; d.chunkMaxY[c] = float.MinValue; }
            var keyed = new (int key, Instance inst)[list.Count];
            for (int n = 0; n < list.Count; n++)
            {
                var it = list[n];
                int cx = Mathf.Clamp((int)((it.x - m.origin) / ChunkSize), 0, d.chunksX - 1);
                int cz = Mathf.Clamp((int)((it.z - m.origin) / ChunkSize), 0, d.chunksX - 1);
                int c = cz * d.chunksX + cx;
                keyed[n] = (c * ProtoCount + it.proto, it);
                float top = it.y + it.scale * (it.proto < BushBase ? FloraMeshes.TreeHeight * 1.3f : it.proto < RockBase ? FloraMeshes.BushHeight * 1.5f : 2f);
                if (it.y - it.scale < d.chunkMinY[c]) d.chunkMinY[c] = it.y - it.scale;
                if (top > d.chunkMaxY[c]) d.chunkMaxY[c] = top;
            }
            System.Array.Sort(keyed, (p, q) => p.key.CompareTo(q.key));
            d.items = new Instance[keyed.Length];
            for (int n = 0; n < keyed.Length; n++) d.items[n] = keyed[n].inst;
            for (int n = 0; n < keyed.Length;)
            {
                int key = keyed[n].key, start = n;
                while (n < keyed.Length && keyed[n].key == key) n++;
                d.runs.Add((key / ProtoCount, key % ProtoCount, start, n - start));
            }
            return d;
        }

        /// <summary>Coral meshes (FloraMeshes.Reef, radius-1 units): the top's height over the origin and the radius.</summary>
        static readonly float[] CoralTop = { 0.68f, 0.64f, 0.6f, 0.6f, 0.17f }, CoralRadius = { 1.05f, 1.35f, 1.6f, 1.2f, 1.5f };

        static void Blur(float[] src, float[] dst, int n, int r, bool alongX)
        {
            float inv = 1f / (2 * r + 1);
            for (int line = 0; line < n; line++)
            {
                float acc = 0f;
                for (int k = -r; k <= r; k++) acc += src[Idx(line, Mathf.Clamp(k, 0, n - 1))];
                for (int p = 0; p < n; p++)
                {
                    dst[Idx(line, p)] = acc * inv;
                    acc += src[Idx(line, Mathf.Min(n - 1, p + r + 1))] - src[Idx(line, Mathf.Max(0, p - r))];
                }
            }
            int Idx(int line, int p) => alongX ? line * n + p : p * n + line;
        }

        /// <summary>A size between lo and hi, most near the middle, a few far out (two draws averaged, then a
        /// third of the time a plain draw): a grove of young and old trees, not one size (2026-12-09).</summary>
        static float Spread(ref MapRandom rng, float lo, float hi)
        {
            float t = (rng.Range(0f, 1f) + rng.Range(0f, 1f)) * 0.5f;
            if (rng.Range(0f, 1f) < 0.33f) t = rng.Range(0f, 1f);
            return Mathf.Lerp(lo, hi, t);
        }

        // ------------------------------------------------------------------ drawing

        /// <summary>Leaf tint per shape variant (× the material's colour): yellower, darker, bluer, drier crowns, so
        /// a forest is not one green (2026-12-09, the user: "the same objects, the same sizes, the same forms").</summary>
        static readonly Color[] LeafTints =
        {
            new Color(1f, 1f, 1f), new Color(1.08f, 1.06f, 0.82f), new Color(0.8f, 0.88f, 0.78f),
            new Color(0.92f, 1.04f, 0.95f), new Color(1.12f, 1.02f, 0.72f), new Color(0.72f, 0.8f, 0.7f),
        };
        readonly List<Material> tinted = new List<Material>();

        Material Tint(Material m, int v)
        {
            if (m == null) return null;
            var t = new Material(m) { name = m.name + " " + v };
            Color c = m.GetColor("_BaseColor"), k = LeafTints[v % LeafTints.Length];
            t.SetColor("_BaseColor", new Color(c.r * k.r, c.g * k.g, c.b * k.b, c.a));
            tinted.Add(t);
            return t;
        }

        /// <summary>A material asset from Resources (M19.24: IslandArtBuilder.EnsureFloraExtras), else the fallback.</summary>
        static Material Extra(string name, Material fallback)
        {
            var m = Resources.Load<Material>(name);
            if (m == null) Debug.LogWarning($"[Flora] material {name} missing (Resources): {(fallback != null ? fallback.name : "none")} instead");
            return m != null ? m : fallback;
        }

        Material TintBy(Material m, Color k)
        {
            if (m == null) return null;
            var t = new Material(m) { name = m.name + " tinted" };
            Color c = m.GetColor("_BaseColor");
            t.SetColor("_BaseColor", new Color(c.r * k.r, c.g * k.g, c.b * k.b, c.a));
            tinted.Add(t);
            return t;
        }

        sealed class Proto
        {
            public Mesh[] lods = new Mesh[3];   // rock kinds share one array (same shapes, other material)
            public Material[] mats;             // per submesh
            public Vector3 lodDist;
            public bool noShadow;
        }

        Proto[] protos;
        Data data;
        Matrix4x4[] world;                      // the items' matrices, world space (offset applied)
        Vector3 offset;
        Matrix4x4[][] buffers;                  // [proto · 3 + lod]: what is drawn this frame
        int[] counts;
        RenderParams[] rp;                      // [(proto · 2 + submesh) · 3 + lod]
        readonly Plane[] planes = new Plane[6];

        /// <summary>Instances now in the world (for the log).</summary>
        public int Count => data?.items.Length ?? 0;
        /// <summary>The placed plants and rocks (map coordinates) and where the map lies (IslandViewCapture's views).</summary>
        public Data Current => data;
        public Vector3 MapOffset => offset;

        public void SetData(Data d)
        {
            data = d;
            world = d != null ? new Matrix4x4[d.items.Length] : null;
            Place(offset);
        }

        /// <summary>The map moved (a new battle): the instances follow it.</summary>
        public void Place(Vector3 mapOffset)
        {
            offset = mapOffset;
            gatheredFor = null;   // the draw lists hold the old places
            grassTiles.Clear(); grassAt.x = 1e9f;   // the tufts too (world places)
            if (data == null) return;
            var items = data.items;
            for (int n = 0; n < items.Length; n++)
            {
                var it = items[n];
                Quaternion q = Quaternion.Euler(it.tiltX, it.yaw, it.tiltZ);
                world[n] = Matrix4x4.TRS(new Vector3(it.x + offset.x, it.y, it.z + offset.z), q, new Vector3(it.scale, it.scale, it.scale));
            }
        }

        void OnDisable() => FreeMeshes();

        void FreeMeshes()
        {
            imp?.Dispose(); imp = null;
            foreach (var m in tinted) if (m != null) DestroyImmediate(m);
            tinted.Clear();
            if (protos == null) return;
            var done = new HashSet<Mesh>();
            foreach (var p in protos)
                if (p != null) foreach (var m in p.lods) if (m != null && done.Add(m)) DestroyImmediate(m);
            protos = null;
        }

        /// <summary>M19.21/23: the rock shapes take the kind's looks in turn — first, second, third (or second again).</summary>
        Material RockMat(int shape, int kind)
        {
            Material At(Material[] a) => a != null && kind < a.Length && a[kind] != null ? a[kind] : null;   // (no ??: Unity's fake null)
            Material m = shape % 3 == 2 ? At(rockAlt2) : null;
            if (m == null && shape % 3 != 0) m = At(rockAlt);
            return m != null ? m : At(rock);
        }

        void Build()
        {
            protos = new Proto[ProtoCount];
            for (int v = 0; v < Variants; v++)
            {
                protos[PalmBase + v] = new Proto { mats = new[] { barkPalm, Tint(leafPalm, v) }, lodDist = treeLod };
                protos[TreeBase + v] = new Proto { mats = new[] { barkTree, Tint(leafTree, v) }, lodDist = treeLod };
                // M19.13: kinds of undergrowth (FloraMeshes.Bush): ferns take the palm's frond texture, the rest the bush's
                Material bm = FloraMeshes.BushIsFern(v) ? Tint(leafPalm, (v + 1) % Variants) : Tint(leafBush, (v + 3) % Variants);
                protos[BushBase + v] = new Proto { mats = new[] { bm }, lodDist = bushLod };
                for (int l = 0; l < 3; l++)
                {
                    protos[PalmBase + v].lods[l] = FloraMeshes.Palm(v, l);
                    protos[TreeBase + v].lods[l] = FloraMeshes.Tree(v, l);
                    protos[BushBase + v].lods[l] = FloraMeshes.Bush(v, l);
                }
            }
            // M19.24 (10.2): the new kinds — their own leaf textures (ComfyUI, material assets in Shaders/Resources made by
            // IslandArtBuilder.EnsureFloraExtras; the palm's / tree's leaf if missing); the cloud forest's leaves darker
            // and bluer, its bark mossy
            Material leafFan = Extra("FloraLeafFan", leafPalm), leafPand = Extra("FloraLeafPandanus", leafPalm);
            Material leafCas = Extra("FloraLeafCasuarina", leafTree);
            Material barkCloud = TintBy(barkTree, new Color(0.62f, 0.72f, 0.55f));
            for (int kd = 2; kd < KindCount; kd++)
                for (int v = 0; v < KindVariants; v++)
                {
                    int tv = (v * 2 + kd) % Variants;
                    Material[] mats = kd switch
                    {
                        KFan => new[] { barkPalm, Tint(leafFan, tv) },
                        KPandanus => new[] { barkPalm, Tint(leafPand, tv) },
                        KUmbrella => new[] { barkTree, Tint(leafTree, (tv + 3) % Variants) },
                        KCloud => new[] { barkCloud, TintBy(leafBush, new Color(0.66f, 0.8f, 0.7f) * LeafTints[tv]) },
                        _ => new[] { barkTree, Tint(leafCas, tv) },
                    };
                    var p = new Proto { mats = mats, lodDist = treeLod };
                    for (int l = 0; l < 3; l++)
                        p.lods[l] = kd switch
                        {
                            KFan => FloraMeshes.FanPalm(v, l),
                            KPandanus => FloraMeshes.Pandanus(v, l),
                            KUmbrella => FloraMeshes.Umbrella(v, l),
                            KCloud => FloraMeshes.CloudTree(v, l),
                            _ => FloraMeshes.Casuarina(v, l),
                        };
                    protos[KindBase(kd) + v] = p;
                }
            for (int sh = 0; sh < RockShapes; sh++)
                for (int big = 0; big < 2; big++)
                {
                    // texture: ≈ 5 m a tile on small rocks (scale 0.6–5), ≈ 8–18 m on big ones (5–22)
                    var lods = new Mesh[3];
                    // small rocks one subdivision less (320 / 80 / 80 triangles), big ones 1280 / 320 / 80
                    for (int l = 0; l < 3; l++) lods[l] = FloraMeshes.Rock(sh, big == 1 ? l : Mathf.Min(2, l + 1), big == 1 ? 1.2f : 0.4f);
                    for (int k = 0; k < RockKinds; k++)
                        protos[RockProto(sh, big == 1, k)] = new Proto
                        {
                            lods = lods,
                            mats = new[] { RockMat(sh, k) },
                            lodDist = big == 1 ? bigRockLod : smallRockLod,
                        };
                }
            // cliff masses: the terrain's own rock (IslandCliff.shader, globals from IslandMap) with vegetation on the
            // tops; the plain rock materials only if the terrain runs URP's own shader (-terrainLegacy)
            // a material asset (Shaders/Resources/IslandCliff.mat, instancing on): a shader alone in the build loses its
            // instanced variant to stripping and the masses are not drawn at all
            var cliffBase = Resources.Load<Material>("IslandCliff");
            bool ownRock = cliffBase != null && Shader.GetGlobalTexture("_IslandAlbedoArr") != null;
            for (int k = 0; k < RockKinds; k++)
            {
                Material cm = rock != null && k < rock.Length ? rock[k] : null;
                if (ownRock)
                {
                    cm = new Material(cliffBase) { name = $"Cliff {k} (runtime)", hideFlags = HideFlags.DontSave, enableInstancing = true };
                    // terrain layers (IslandMap: LRock 3, LBasalt 6, LSandstone 7; LForest 2 on the tops)
                    cm.SetFloat("_RockLayer", k == 1 ? 6 : k == 2 ? 7 : 3);
                    cm.SetFloat("_MossLayer", 1);   // M19.15: the grass (lighter) instead of the dark forest floor
                    cm.SetFloat("_MossCover", k == 2 ? 0.7f : 0.9f);
                    tinted.Add(cm);
                }
                for (int sh = 0; sh < FloraMeshes.CliffShapes; sh++)
                {
                    var p = new Proto { mats = new[] { cm }, lodDist = cliffLod };
                    for (int l = 0; l < 3; l++) p.lods[l] = FloraMeshes.Cliff(sh, k, l);
                    protos[CliffProto(sh, k)] = p;
                }
            }

            // M19.15: the ground under palms on the sand (GroundPatch.shader, a material asset: the instanced variant must
            // survive stripping) and dry fronds (the palm leaf, tinted dry)
            var patchMat = Resources.Load<Material>("GroundPatch");
            {
                var args = System.Environment.GetCommandLineArgs();
                int ai = System.Array.IndexOf(args, "-patchDebug");
                float pd = ai >= 0 && ai + 1 < args.Length && float.TryParse(args[ai + 1], out float v) ? v : ai >= 0 ? 1f : 0f;
                Shader.SetGlobalFloat("_GroundPatchDebug", pd);   // 1: magenta at its coverage, 2: colour unlit
            }
            Debug.Log($"[Flora] palm ground material: {(patchMat != null ? patchMat.shader.name + (patchMat.shader.isSupported ? "" : " (not supported)") : "missing")}");
            Material frondMat = null;
            if (leafPalm != null)
            {
                frondMat = new Material(leafPalm) { name = "Dry frond (runtime)", hideFlags = HideFlags.DontSave, enableInstancing = true };
                Color c = leafPalm.GetColor("_BaseColor");
                frondMat.SetColor("_BaseColor", new Color(c.r * 1.25f, c.g * 0.85f, c.b * 0.45f, c.a));
                tinted.Add(frondMat);
            }
            for (int v = 0; v < FloraMeshes.GroundPatchVariants; v++)
            {
                var p = new Proto { mats = new[] { patchMat }, lodDist = new Vector3(120f, 300f, 650f), noShadow = true };
                for (int l = 0; l < 3; l++) p.lods[l] = FloraMeshes.GroundPatch(v, l);
                protos[GroundBase + v] = p;
            }
            for (int v = 0; v < FloraMeshes.DryFrondVariants; v++)
            {
                var p = new Proto { mats = new[] { frondMat }, lodDist = new Vector3(60f, 160f, 280f) };
                for (int l = 0; l < 3; l++) p.lods[l] = FloraMeshes.DryFrond(v, l);
                protos[FrondBase + v] = p;
            }
            // M19.24 (10.5): coral — the terrain's reef texture (IslandCliff shader, layer 5), algae-grown rock (layer 9)
            // on the tops of some
            Material coralMat = rock != null && rock.Length > 0 ? rock[0] : null;
            if (ownRock)
            {
                coralMat = new Material(cliffBase) { name = "Coral (runtime)", hideFlags = HideFlags.DontSave, enableInstancing = true };
                coralMat.SetFloat("_RockLayer", 5);
                coralMat.SetFloat("_MossLayer", 9);
                coralMat.SetFloat("_MossCover", 0.6f);
                coralMat.SetFloat("_Darken", 1.05f);
                tinted.Add(coralMat);
            }
            for (int sh = 0; sh < FloraMeshes.ReefShapes; sh++)
            {
                var p = new Proto { mats = new[] { coralMat }, lodDist = new Vector3(150f, 600f, 2000f) };
                for (int l = 0; l < 3; l++) p.lods[l] = FloraMeshes.Reef(sh, l);
                protos[ReefBase + sh] = p;
            }

            // #295 (before the render params are made from the materials): palms, trees and bushes drawn by FloraFoliage.shader (the impostors' light, the clouds' shadow, the
            // land's haze, the crown's shade, the sun through the leaves) — the same textures and colours as the URP Lit
            // materials they were made with
            var foliageBase = Resources.Load<Material>("FloraFoliage");
            if (foliageBase != null && foliage)
            {
                Shader.SetGlobalVector("_FoliageParams", FoliageParams);
                var made = new Dictionary<Material, Material>();
                for (int p = 0; p < RockBase; p++)
                {
                    var ms = protos[p].mats;
                    var lod0 = protos[p].lods[0];
                    for (int s = 0; s < ms.Length; s++)
                    {
                        bool leaf = lod0 == null || lod0.subMeshCount < 2 || s == 1;
                        if (ms[s] == null) continue;
                        if (!made.TryGetValue(ms[s], out var fm)) made[ms[s]] = fm = Foliage(foliageBase, ms[s], leaf);
                        ms[s] = fm;
                    }
                }
            }
            else if (foliage) Debug.LogWarning("[Flora] FloraFoliage material missing (Resources): URP Lit kept");

            rp = new RenderParams[ProtoCount * 2 * 3];
            for (int p = 0; p < ProtoCount; p++)
                for (int s = 0; s < 2; s++)
                {
                    var mats = protos[p].mats;
                    if (s >= mats.Length || mats[s] == null) continue;
                    if (!mats[s].enableInstancing) mats[s].enableInstancing = true;
                    for (int l = 0; l < 3; l++)
                        rp[(p * 2 + s) * 3 + l] = new RenderParams(mats[s])
                        {
                            shadowCastingMode = l < shadowLods && !protos[p].noShadow ? ShadowCastingMode.On : ShadowCastingMode.Off,
                            receiveShadows = true,
                            layer = gameObject.layer,
                            worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f),
                        };
                }

            buffers = new Matrix4x4[ProtoCount * 3][];
            counts = new int[ProtoCount * 3];

            // impostors of every palm, tree and bush (slices in proto order: they are the first protos)
            impSlice = new int[ProtoCount];
            for (int p = 0; p < ProtoCount; p++) impSlice[p] = -1;
            if (impostors)
            {
                imp = new FloraImpostors();
                if (imp.Ok)
                {
                    int n = RockBase;   // palms, trees, bushes
                    var meshes = new Mesh[n];
                    var mats = new Material[n][];
                    for (int p = 0; p < n; p++) { meshes[p] = protos[p].lods[0]; mats[p] = protos[p].mats; impSlice[p] = p; }
                    imp.Bake(meshes, mats);
                }
                else { imp.Dispose(); imp = null; }
            }
            if (FarWoods.Asked)
            {
                FarWoods.Bake(p => protos[p].lods[0], p => protos[p].mats, System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Screenshots", "farwoods")));
                Application.Quit();
            }
        }

        FloraImpostors imp;
        int[] impSlice;

        /// <summary>#295: -foliageLit draws the plants with URP Lit as before (for an A/B).</summary>
        static bool foliage => System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-foliageLit") < 0;

        /// <summary>#295, FloraFoliage.shader: x the sun through the leaves, y the forest's shade on the low parts of a plant
        /// (× the terrain's crown cover), z how much the crown's own shade takes of the sun on the leaves, w on the bark.</summary>
        public static readonly Vector4 FoliageParams = new Vector4(0.2f, 0.6f, 0.5f, 0.8f);   // x 0.6 → 0.2 (the user: the near trees glowed against a low sun behind the island) and the leaves turned from the sun 0.2 → 0.05 (the shaders): the near palms' hanging fronds glowed (the user)

        static Material Foliage(Material baseMat, Material src, bool leaf)
        {
            var m = new Material(baseMat) { name = src.name + " (foliage)", hideFlags = HideFlags.DontSave, enableInstancing = true };
            if (src.HasProperty("_BaseMap"))
            {
                m.SetTexture("_BaseMap", src.GetTexture("_BaseMap"));
                m.SetTextureScale("_BaseMap", src.GetTextureScale("_BaseMap"));
                m.SetTextureOffset("_BaseMap", src.GetTextureOffset("_BaseMap"));
            }
            if (src.HasProperty("_BaseColor")) m.SetColor("_BaseColor", src.GetColor("_BaseColor"));
            if (src.HasProperty("_BumpMap") && src.IsKeywordEnabled("_NORMALMAP") && src.GetTexture("_BumpMap") != null)
            {
                m.SetTexture("_BumpMap", src.GetTexture("_BumpMap"));
                m.SetFloat("_BumpScale", src.HasProperty("_BumpScale") ? src.GetFloat("_BumpScale") : 1f);
            }
            else m.SetFloat("_BumpScale", 0f);
            if (src.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", src.GetFloat("_Cutoff"));
            m.SetFloat("_Leaf", leaf ? 1f : 0f);
            m.SetFloat("_Cull", leaf ? 0f : 2f);
            m.SetFloat("_AlphaToMask", leaf && (!src.HasProperty("_AlphaToMask") || src.GetFloat("_AlphaToMask") > 0.5f) ? 1f : 0f);
            m.renderQueue = leaf ? (int)UnityEngine.Rendering.RenderQueue.AlphaTest : (int)UnityEngine.Rendering.RenderQueue.Geometry;
            return m;
        }

        void Update()
        {
            if (data == null || data.items.Length == 0) return;
            var cam = ViewOverride != null ? ViewOverride : Camera.main;
#if UNITY_EDITOR
            if (!Application.isPlaying && UnityEditor.SceneView.lastActiveSceneView != null) cam = UnityEditor.SceneView.lastActiveSceneView.camera;
#endif
            if (cam == null) return;
            using var perf = PerfTimer.Measure("Flora");
            if (protos == null) Build();

            Vector3 cp = cam.transform.position;
            Vector3 cf = cam.transform.forward;
            bool stale = gatheredFor != data || (cp - gatherPos).sqrMagnitude > regatherMove * regatherMove ||
                         Vector3.Angle(cf, gatherFwd) > regatherTurn || Mathf.Abs(cam.fieldOfView - gatherFov) > 1f;
            if (stale)
            {
                gatheredFor = data; gatherPos = cp; gatherFwd = cf; gatherFov = cam.fieldOfView;
                Gather(cam, cp);
            }
            Draw();
            if (nearGrass && !SweepHidden) Grass(cp);
        }

        // ------------------------------------------------------------------ grass near the camera (M19.24, 9.5)

        [Header("Grass near the camera (M19.24)")]
        [Tooltip("Tufts of grass on the grass and the forest floor round the camera (instanced; made per 12 m tile)")]
        public bool nearGrass = true;
        public float grassRadius = 90f;
        [Tooltip("Mean distance between tufts on grass, m (forest floor: sparser, glades denser)")]
        public float grassSpacing = 1.6f;

        const float GrassTile = 12f;
        const int GrassTints = 3;
        struct Tuft { public Vector3 p; public float yaw, tx, tz, scale; public byte tint; }
        readonly Dictionary<long, Tuft[]> grassTiles = new Dictionary<long, Tuft[]>();
        Mesh[] grassMesh;
        RenderParams[] grassRp;
        Matrix4x4[][] grassBuf;
        int[] grassCount;
        Vector3 grassAt = new Vector3(1e9f, 0f, 0f);
        Data grassFor;

        void BuildGrass()
        {
            var baseMat = Resources.Load<Material>("FloraGrassTuft");
            if (baseMat == null) { nearGrass = false; Debug.LogWarning("[Flora] FloraGrassTuft material missing: no grass near the camera"); return; }
            grassMesh = new[] { FloraMeshes.GrassTuft(0, 0), FloraMeshes.GrassTuft(1, 1) };
            // the tufts' colour toward the grass layer's: olive, yellower, darker
            // (texture ≈ 116/123/60, yellow: the first tints 0.85–1.0 left straw-yellow tufts on green ground, 2026-12-10)
            Color[] tints = { new Color(0.62f, 0.78f, 0.62f), new Color(0.74f, 0.8f, 0.55f), new Color(0.55f, 0.72f, 0.58f) };
            grassRp = new RenderParams[GrassTints];
            for (int t = 0; t < GrassTints; t++)
            {
                var m = TintBy(baseMat, tints[t]);
                m.enableInstancing = true;
                grassRp[t] = new RenderParams(m)
                {
                    shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, layer = gameObject.layer,
                    worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f),
                };
            }
            grassBuf = new Matrix4x4[GrassTints * 2][];
            grassCount = new int[GrassTints * 2];
            for (int b = 0; b < grassBuf.Length; b++) grassBuf[b] = new Matrix4x4[1024];
        }

        /// <summary>The tufts of one 12 m tile: a jittered grid, kept where the terrain is grass (all) or forest floor
        /// (a third, more in the glades), gentler than ≈ 35°, 1.5 m over the sea; patchy by a noise ≈ 14 m.</summary>
        Tuft[] MakeTile(int tx, int tz)
        {
            var map = IslandMap.Instance;
            var tufts = new List<Tuft>();
            if (map == null || map.Map == null) return tufts.ToArray();
            Vector3 off = offset;
            float x0 = tx * GrassTile, z0 = tz * GrassTile;
            // a quick test of the tile's middle: deep water or nothing — no tufts
            if (!map.SurfaceAt(new Vector3(x0 + GrassTile * 0.5f, 0f, z0 + GrassTile * 0.5f), out float ym, out _, out _) || ym < -3f)
                return tufts.ToArray();
            var rng = new MapRandom(MapHash.Hash(data.seed ^ 0x6A55UL, (ulong)(uint)tx * 73856093UL ^ (ulong)(uint)tz * 19349663UL));
            int n = Mathf.Max(1, Mathf.RoundToInt(GrassTile / Mathf.Max(0.5f, grassSpacing)));
            float step = GrassTile / n;
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    float x = x0 + (i + rng.Range(0.1f, 0.9f)) * step, z = z0 + (j + rng.Range(0.1f, 0.9f)) * step;
                    var w = new Vector3(x, 0f, z);
                    if (!map.SurfaceAt(w, out float y, out Vector3 nrm, out Biome b)) continue;
                    if (y < 1.5f || nrm.y < 0.82f) continue;
                    float mx = x - off.x, mz = z - off.z;   // map coordinates: the same tufts wherever the battle puts the map
                    float keep = b == Biome.Grass ? 1f : b == Biome.Forest ? 0.25f + 0.6f * Mathf.Clamp01(1f - ForestCover(data.seed, mx, mz)) : 0f;
                    keep *= Mathf.Clamp01(0.55f + 1.6f * Noise2D.Fbm(data.seed + 77, mx / 14f, mz / 14f, 2));
                    keep *= 1f - data.BareAt(mx, mz);   // no grass in a volcano's ash and crater
                    if (keep <= 0f || !rng.Chance(keep)) continue;
                    tufts.Add(new Tuft
                    {
                        p = new Vector3(x, y, z), yaw = rng.Range(0f, 360f), tx = (nrm.z) * 40f, tz = -nrm.x * 40f,
                        scale = rng.Range(0.7f, 1.35f), tint = (byte)rng.Range(0, GrassTints),
                    });
                }
            return tufts.ToArray();
        }

        void Grass(Vector3 cp)
        {
            using var perf = PerfTimer.Measure("Grass");
            if (grassMesh == null) { BuildGrass(); if (!nearGrass) return; }
            if (grassFor != data) { grassTiles.Clear(); grassFor = data; grassAt.x = 1e9f; }
            if ((cp - grassAt).sqrMagnitude > 4f * 4f)
            {
                grassAt = cp;
                System.Array.Clear(grassCount, 0, grassCount.Length);
                float R = grassRadius;
                // the camera high up (over 60 m above the ground under it): no tufts — they could not be seen
                var map = IslandMap.Instance;
                bool low = map != null && map.SurfaceAt(cp, out float gy, out _, out _) ? cp.y - Mathf.Max(gy, 0f) < 60f : cp.y < 60f;
                if (low)
                {
                    int t0x = Mathf.FloorToInt((cp.x - R) / GrassTile), t1x = Mathf.FloorToInt((cp.x + R) / GrassTile);
                    int t0z = Mathf.FloorToInt((cp.z - R) / GrassTile), t1z = Mathf.FloorToInt((cp.z + R) / GrassTile);
                    int made = 0;
                    for (int tz = t0z; tz <= t1z; tz++)
                        for (int tx = t0x; tx <= t1x; tx++)
                        {
                            float cxT = (tx + 0.5f) * GrassTile - cp.x, czT = (tz + 0.5f) * GrassTile - cp.z;
                            if (cxT * cxT + czT * czT > (R + GrassTile) * (R + GrassTile)) continue;
                            long key = ((long)tx << 32) ^ (uint)tz;
                            if (!grassTiles.TryGetValue(key, out var tile))
                            {
                                if (made++ > 40) continue;   // at most 40 new tiles a gather: no hitch; the rest next time
                                grassTiles[key] = tile = MakeTile(tx, tz);
                            }
                            foreach (var t in tile)
                            {
                                float dx = t.p.x - cp.x, dz = t.p.z - cp.z, dd = Mathf.Sqrt(dx * dx + dz * dz);
                                if (dd > R) continue;
                                // shrink into the ground over the last 30 %: no ring popping in
                                float f = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((R - dd) / (R * 0.3f)));
                                int b = (dd < 35f ? 0 : GrassTints) + t.tint;
                                if (grassCount[b] >= grassBuf[b].Length) System.Array.Resize(ref grassBuf[b], grassBuf[b].Length * 2);
                                float sc = t.scale * f;
                                grassBuf[b][grassCount[b]++] = Matrix4x4.TRS(t.p, Quaternion.Euler(t.tx, t.yaw, t.tz), new Vector3(sc, sc, sc));
                            }
                        }
                    if (made > 40) grassAt.x = 1e9f;   // finish the rest next frame
                    // forget tiles far behind (memory)
                    if (grassTiles.Count > 2000) grassTiles.Clear();
                }
            }
            for (int b = 0; b < grassCount.Length; b++)
            {
                int n = grassCount[b];
                if (n == 0) continue;
                var mesh = grassMesh[b < GrassTints ? 0 : 1];
                var r = grassRp[b % GrassTints];
                for (int start = 0; start < n; start += 1023)
                    Graphics.RenderMeshInstanced(r, mesh, 0, grassBuf[b], Mathf.Min(1023, n - start), start);
            }
        }

        /// <summary>Gather for this camera instead of the main one (IslandViewCapture).</summary>
        public static Camera ViewOverride;

        Data gatheredFor;

        /// <summary>The plants of the current map are gathered for the camera (or there are none): nothing pops in.</summary>
        public bool Ready => data == null || data.items.Length == 0 || gatheredFor == data;
        Vector3 gatherPos, gatherFwd;
        float gatherFov;

        /// <summary>What is in view (widened by the re-gather turn) at which level of detail, into the draw buffers.</summary>
        void Gather(Camera cam, Vector3 cp)
        {
            // planes of a view widened by the turn allowed before the next gather, and backed off by the move allowed
            float widen = regatherTurn * 2f + 4f;
            float vfov = Mathf.Min(170f, cam.fieldOfView + widen);
            float hfov = 2f * Mathf.Atan(Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * cam.aspect) * Mathf.Rad2Deg;
            float aspect = Mathf.Tan(Mathf.Min(170f, hfov + widen) * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(vfov * 0.5f * Mathf.Deg2Rad);
            var back = Matrix4x4.Translate(cam.transform.forward * regatherMove);   // the apex a little behind the camera
            var proj = Matrix4x4.Perspective(vfov, aspect, 0.3f, cam.farClipPlane + regatherMove);
            GeometryUtility.CalculateFrustumPlanes(proj * (cam.worldToCameraMatrix * back), planes);
            System.Array.Clear(counts, 0, counts.Length);
            imp?.Begin(cp);
            float far = Mathf.Max(treeLod.z, Mathf.Max(bigRockLod.z, cliffLod.z));
            int cx = data.chunksX;
            int lastChunk = -1;
            Bounds bounds = default;
            float dist = 0f;
            bool visible = false;

            foreach (var run in data.runs)
            {
                int c = run.chunk;
                if (c != lastChunk)
                {
                    lastChunk = c;
                    float minX = data.origin + (c % cx) * ChunkSize + offset.x, minZ = data.origin + (c / cx) * ChunkSize + offset.z;
                    bounds.SetMinMax(new Vector3(minX - 25f, data.chunkMinY[c], minZ - 25f),
                                     new Vector3(minX + ChunkSize + 25f, data.chunkMaxY[c], minZ + ChunkSize + 25f));
                    dist = Mathf.Sqrt(bounds.SqrDistance(cp));
                    visible = dist <= far && GeometryUtility.TestPlanesAABB(planes, bounds);
                }
                if (!visible) continue;
                Vector3 ld = protos[run.proto].lodDist;
                // #137: a chunk near enough to hold more than one level is sorted plant by plant (was: the whole 400 m
                // chunk at the level of its nearest corner — thousands of full trees 400 m away, and a chunk blinking over)
                float impFrom = imp != null && impSlice[run.proto] >= 0 ? (run.proto >= BushBase ? bushImpostorFrom : treeImpostorFrom) : float.MaxValue;
                if (dist < Mathf.Min(ld.z, impFrom))
                {
                    float l1 = ld.y;
                    int sl = impFrom < float.MaxValue ? impSlice[run.proto] : -1;
                    var items = data.items;
                    for (int q = run.start, e = run.start + run.count; q < e; q++)
                    {
                        var it = items[q];
                        float dx = it.x + offset.x - cp.x, dy = it.y - cp.y, dz = it.z + offset.z - cp.z;
                        float d = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (d >= impFrom)
                        {
                            if (d < ld.z && FarKeep(q, d, run.proto, out float grow)) imp.Add(it.x + offset.x, it.y, it.z + offset.z, it.scale * grow, it.yaw, sl);
                            continue;
                        }
                        int lv = d < ld.x ? 0 : d < l1 ? 1 : d < ld.z ? 2 : -1;
                        if (lv < 0) continue;
                        int bi = run.proto * 3 + lv, c0 = counts[bi];
                        var bf = buffers[bi];
                        if (bf == null || bf.Length <= c0)
                        {
                            var bigger = new Matrix4x4[Mathf.Max(1024, Mathf.NextPowerOfTwo(c0 + 1))];
                            if (bf != null) System.Array.Copy(bf, bigger, c0);
                            buffers[bi] = bf = bigger;
                        }
                        bf[c0] = world[q];
                        counts[bi] = c0 + 1;
                    }
                    continue;
                }
                if (imp != null && impSlice[run.proto] >= 0)
                {
                    // M19.14: near meshes (levels 0 and 1) up to the impostor distance, then one quad a plant
                    float from = run.proto >= BushBase ? bushImpostorFrom : treeImpostorFrom;
                    if (dist >= from)
                    {
                        if (dist >= ld.z) continue;
                        int sl = impSlice[run.proto];
                        var items = data.items;
                        for (int q = run.start, e = run.start + run.count; q < e; q++)
                        {
                            var it = items[q];
                            float dx = it.x + offset.x - cp.x, dz = it.z + offset.z - cp.z;
                            if (FarKeep(q, Mathf.Sqrt(dx * dx + dz * dz), run.proto, out float grow))
                                imp.Add(it.x + offset.x, it.y, it.z + offset.z, it.scale * grow, it.yaw, sl);
                        }
                        continue;
                    }
                }
                int lod = dist < ld.x ? 0 : dist < ld.y ? 1 : dist < ld.z ? 2 : -1;
                if (lod < 0) continue;
                int b = run.proto * 3 + lod, n0 = counts[b];
                var buf = buffers[b];
                if (buf == null || buf.Length < n0 + run.count)
                {
                    var bigger = new Matrix4x4[Mathf.Max(1024, Mathf.NextPowerOfTwo(n0 + run.count))];
                    if (buf != null) System.Array.Copy(buf, bigger, n0);
                    buffers[b] = buf = bigger;
                }
                System.Array.Copy(world, run.start, buf, n0, run.count);
                counts[b] = n0 + run.count;
            }
            // the woods going on past the terrain (FarIslands): impostors only, one by one — a few thousand
            if (imp != null && Beyond != null && Core.GameSettings.ForestDensity > 0)
                for (int q = 0; q < Beyond.Length; q++)
                {
                    ref var it = ref Beyond[q];
                    float dx = it.x - cp.x, dy = it.y - cp.y, dz = it.z - cp.z, d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 > treeLod.z * treeLod.z) continue;
                    var at = new Vector3(it.x, it.y + 6f, it.z);
                    bool seen = true;
                    for (int p = 0; p < 4 && seen; p++) seen = planes[p].GetDistanceToPoint(at) > -15f;
                    // set into the ground by its bare trunk: they stand apart, and from afar a trunk is thinner than a pixel —
                    // the crown was left floating in the sky. Thinned without growing: no closed canopy to keep here
                    if (seen && FarKeep(q, Mathf.Sqrt(d2), it.proto, out _))
                        imp.Add(it.x, it.y - BeyondSunk * protos[it.proto].lods[0].bounds.max.y * it.scale, it.z, it.scale, it.yaw, impSlice[it.proto]);
                }
            imp?.Upload();
        }

        /// <summary>Trees past the terrain's edge, scene coordinates (FarIslands); null: none.</summary>
        internal static Instance[] Beyond;
        const float BeyondSunk = 0.4f;   // of the height

        /// <summary>#295, distance thinning (Far Cry 5, Horizon Zero Dawn: far vegetation drawn sparser, each kept plant
        /// bigger so the crowns cover the same ground): a tree impostor beyond <see cref="ThinFrom"/> is kept with the share
        /// ThinFrom / distance (down to <see cref="ThinMin"/>), the kept ones grown by 1 / √share in size (the same crown
        /// area). Which plant stays is fixed by its index: the same ones every frame, no flicker. Bushes are not thinned.</summary>
        static bool FarKeep(int index, float dist, int proto, out float grow)
        {
            grow = 1f;
            if (proto >= BushBase || dist <= ThinFrom) return true;
            float keep = Mathf.Max(ThinMin, ThinFrom / dist);
            uint h = (uint)index * 2654435761u; h ^= h >> 15; h *= 2246822519u; h ^= h >> 13;
            if ((h & 0xFFFF) * (1f / 65536f) >= keep) return false;
            grow = 1f / Mathf.Sqrt(keep);
            return true;
        }
        /// <summary>#295: thinning of far tree impostors starts here, m; at 3 × this distance a third is left (the count
        /// before the forest was made 3 × denser).</summary>
        public const float ThinFrom = 600f, ThinMin = 1f / 3f;

        /// <summary>PerfSweep: the flora (meshes, impostors) or its shadows left out, to measure what they cost.</summary>
        public static bool SweepHidden, SweepImpostorsHidden, SweepNoShadows;

        void Draw()
        {
            if (SweepHidden) return;
            if (!SweepImpostorsHidden) imp?.Draw(gameObject.layer);
            for (int p = 0; p < ProtoCount; p++)
                for (int l = 0; l < 3; l++)
                {
                    int n = counts[p * 3 + l];
                    if (n == 0) continue;
                    var mesh = protos[p].lods[l];
                    for (int s = 0; s < mesh.subMeshCount; s++)
                    {
                        var r = rp[(p * 2 + s) * 3 + l];
                        if (r.material == null) continue;
                        if (SweepNoShadows) r.shadowCastingMode = ShadowCastingMode.Off;
                        for (int start = 0; start < n; start += 1023)
                            Graphics.RenderMeshInstanced(r, mesh, s, buffers[p * 3 + l], Mathf.Min(1023, n - start), start);
                    }
                }
        }
    }
}
