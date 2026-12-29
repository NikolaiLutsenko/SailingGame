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
        [System.NonSerialized] public Vector3 treeLod = new Vector3(100f, 350f, 7000f);   // #295: the full tree to 100 m (was 150: 3 × the trees); z: WoodsFrom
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
            /// <summary>#333: a forest tree's own number 1…255: drawn while the forest density / 3 × 255 reaches it; 0 — always.</summary>
            public byte share;
            /// <summary>#358: how much its place is a ridge, 0…255 (RidgeAt): there the far trees go last, whoever looks from where.</summary>
            public byte ridge;
            /// <summary>What its size and its going with the distance are drawn by: on a battle map its index, in the world its own,
            /// the same in every window that holds it (#347).</summary>
            public uint id;
        }

        /// <summary>What the worker thread prepares: the instances sorted by chunk and prototype.</summary>
        public sealed class Data
        {
            public Instance[] items;
            /// <summary>The plants of a run lie by their dice (KeepDice).</summary>
            public bool byDice;
            /// <summary>Per chunk: [first, end) runs of one prototype each.</summary>
            public List<(int chunk, int proto, int start, int count)> runs = new List<(int, int, int, int)>();
            public int chunksX;
            public float origin;
            public float[] chunkMinY, chunkMaxY;
            public int palms, trees, bushes, rocks, palmGrounds, corals, fringe;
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
            /// <summary>Added to a map point for the patterns (MapData.noiseX).</summary>
            public float noiseX, noiseZ;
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
            /// <summary>The forest biome's trees × this.</summary>
            public float forest;
        }

        /// <summary>#333 (the user: "2 is dense enough, let us keep only it"): of the whole forest a map holds, these trees are
        /// drawn (Instance.share, 1…255): two thirds, ≈ 110–130 a hectare. #351 (the user): three quarters and half of those are
        /// the lower levels (GameSettings.TreeDensity).</summary>
        internal static int TreesDrawn => Core.GameSettings.TreeDensity switch { 1 => 85, 2 => 128, _ => MostDrawn };
        internal const int MostDrawn = 170;

        /// <summary>Always the whole forest; what of it is drawn is chosen at once, in the battle too (GameSettings.Trees).</summary>
        public Settings Capture()
        {
            return new Settings { tree = treeDensity, bush = bushDensity, rock = rockDensity, forest = 1f };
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
            if (map.channel != null) return map.channel;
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
            GridFilter.Extreme(wall, res, 3);
            var high = (float[])h.Clone();
            GridFilter.Extreme(high, res, 3);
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
        /// #333 (the user: "about 40 trees a hectare on a dry island, but in patches, not scattered"): the drier the land, the
        /// higher the noise must be for a wood: thick groves on about a quarter of a dry island, open slopes between them.
        /// The trees, the ground under them and the far islands all ask here.
        /// </summary>
        public static float ForestCover(ulong floraSeed, float x, float z, float moist)
        {
            float n = ForestNoise(floraSeed, x, z);
            float open = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((n + 0.3f - DryOpens * (1f - MapMath.Smoothstep(0.12f, 0.5f, moist))) / 0.12f));
            return MapMoisture.Cover(moist) * open * (1f + 0.45f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((n - 0.1f) / 0.2f)));
        }

        /// <summary>The noise under <see cref="ForestCover"/>. The far islands' models carry it, FarIsland.shader cuts the groves
        /// out of it by the same rule at every pixel (WoodsThick): cut at the vertices, 48 m apart, their edges were lost.</summary>
        public static float ForestNoise(ulong floraSeed, float x, float z)
        {
            ulong s = MapHash.Hash(floraSeed, 4);
            return 0.6f * Noise2D.Fbm(s, x / 320f, z / 320f, 2) + 0.3f * Noise2D.Fbm(s + 1, x / 90f, z / 90f, 2)
                 + 0.1f * Noise2D.Fbm(s + 2, x / 28f, z / 28f, 1);
        }

        const float DryOpens = 0.44f, SteepTo = 1.9f;   // SteepTo: no plant on a slope over ≈ 62°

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
                    return palmOk ? (1f - S(shore, 70f, 170f) * 0.98f) * (1f - S(h, 20f, 45f) * 0.95f) * (sand ? 1.2f : 1f) : 0f;   // #333: a coast belt, not groves deep inland (was 160…320 m)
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

        /// <summary>
        /// #333 (the user: "patches, as in nature: big near-monocultures, small patches, mixing where they meet, the odd
        /// stray"): the patch a spot lies in — warped Voronoi cells ≈ <paramref name="size"/> m across. Returns the cell's
        /// hash; other — the neighbour's across the nearest border, edge — m to that border.
        /// </summary>
        static ulong Patch(ulong seed, float x, float z, float size, float warp, out ulong other, out float edge)
        {
            float f = 1.25f / size;
            float px = (x + warp * Noise2D.Fbm(seed + 1, x * f, z * f, 2)) / size, pz = (z + warp * Noise2D.Fbm(seed + 2, x * f, z * f, 2)) / size;
            int ci = Mathf.FloorToInt(px), cj = Mathf.FloorToInt(pz);
            float d0 = float.MaxValue, d1 = float.MaxValue;
            ulong id = 0; other = 0;
            for (int j = cj - 1; j <= cj + 1; j++)
                for (int i = ci - 1; i <= ci + 1; i++)
                {
                    ulong c = MapHash.Hash(seed, (uint)i, (uint)j);
                    float dx = i + (c & 0xFFFF) / 65536f - px, dz = j + ((c >> 16) & 0xFFFF) / 65536f - pz;
                    float dist = (float)System.Math.Sqrt(dx * dx + dz * dz);
                    if (dist < d0) { d1 = d0; other = id; d0 = dist; id = c; }
                    else if (dist < d1) { d1 = dist; other = c; }
                }
            edge = (d1 - d0) * 0.5f * size;
            return id;
        }

        /// <summary>0…1 from a patch's hash (n — which of its numbers).</summary>
        static float Hash01(ulong id, ulong n) => (MapHash.Hash(id, n) >> 40) / 16777216f;

        /// <summary>The kind that rules a patch where the niches weigh so: one draw per patch (Gumbel: the highest of
        /// log weight + the patch's own number), so all of it agrees until the niches themselves change. −1: none grows.</summary>
        static int Ruler(ulong id, float[] niche)
        {
            int best = -1;
            float top = float.MinValue;
            for (int q = 0; q < KindCount; q++)
            {
                if (niche[q] <= 0.004f) continue;
                float u = Mathf.Clamp(Hash01(id, (ulong)q + 1), 1e-5f, 0.99999f);
                float v = 1.5f * (float)System.Math.Log(niche[q]) - (float)System.Math.Log(-System.Math.Log(u));
                if (v > top) { top = v; best = q; }
            }
            return best;
        }

        /// <summary>Places the plants and rocks of a map (deterministic from its seed).</summary>
        public static Data Scatter(MapData m, Settings s, byte[] rockKind, TerrainDetail detail = null, float[] scree = null, float[] channel = null, float[] volcanoBare = null, WorldTiles.Window kept = null)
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
            GridFilter.Extreme(nearHigh, res, 12);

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
            GridFilter.Extreme(topC, cr, 10);
            float IslandTop(int i, int j) => topC[(j / 4) * cr + i / 4];

            ulong seed = FloraSeed(m);
            ulong sClump = MapHash.Hash(seed, 1);
            ulong sGrove = MapHash.Hash(seed, 2);   // M19.18: palm groves on the beaches
            float nx = m.noiseX, nz = m.noiseZ;   // the patterns lie in the world (#354)
            var d = new Data { seed = seed, noiseX = nx, noiseZ = nz, bare = volcanoBare, bareRes = res, bareOrigin = m.origin, bareCell = cell };
            // 2026-12-10 (PLAN_Perf, the user: "yes"): the rows on all cores. Every cell has its own random numbers
            // (MapHash of the cell) and every row its own list and counts, joined in row order afterwards: the same
            // plants, in the same order, as one thread made them (was ≈ 1.4 s on one core)
            // #333: the wood's border — the forest cells less their glades; m from it, + outside, − inside
            ulong sPatch = MapHash.Hash(seed, 6), sSmall = MapHash.Hash(seed, 7), sFringe = MapHash.Hash(seed, 8);
            var wood = new bool[res * res];
            System.Threading.Tasks.Parallel.For(0, res, SailingGame.MapGen.MapThreads.Options, j =>
            {
                for (int i = 0; i < res; i++)
                {
                    int k = j * res + i;
                    wood[k] = h[k] > 0f && (Biome)m.biome[k] == Biome.Forest && ForestCover(seed, m.WorldX(i) + nx, m.WorldZ(j) + nz, moist != null ? moist[k] : 0.5f) > 0.35f;
                }
            });
            var border = new float[res * res];
            {
                bool anyWood = false, anyOpen = false;
                foreach (bool w in wood) { anyWood |= w; anyOpen |= !w; }
                var toWood = new float[res * res];
                if (anyWood && anyOpen)
                {
                    var near = new int[res * res];
                    DistanceField.Compute(wood, res, toWood, near);
                    var open = new bool[res * res];
                    for (int k = 0; k < open.Length; k++) open[k] = !wood[k];
                    DistanceField.Compute(open, res, border, near);
                    for (int k = 0; k < border.Length; k++) border[k] = (wood[k] ? 0.5f - border[k] : toWood[k] - 0.5f) * cell;
                }
                else for (int k = 0; k < border.Length; k++) border[k] = anyWood ? -1e3f : 1e3f;
            }
            // #333 (the user: no trees on the rocks; close to them few, bushes and open ground instead): m to the nearest rock —
            // a cell of the rock or cliff biome, or a slope over 1.3 (≈ 52°)
            // toTop — to a rock on a top or a crest alone: only there the wood keeps off, up to a rock in a slope it comes close (the user)
            var toRock = new float[res * res];
            var toTop = new float[res * res];
            {
                var bare = new bool[res * res];
                var crest = new bool[res * res];
                bool anyRock = false, anyTop = false;
                for (int j = 1; j < res - 1; j++)
                    for (int i = 1; i < res - 1; i++)
                    {
                        int k = j * res + i;
                        if (h[k] <= 0f) continue;
                        float gx = (h[k + 1] - h[k - 1]) / (2f * cell), gz = (h[k + res] - h[k - res]) / (2f * cell);
                        bare[k] = (Biome)m.biome[k] == Biome.Rock || (Biome)m.biome[k] == Biome.Cliff || gx * gx + gz * gz > 1.3f * 1.3f;
                        anyRock |= bare[k];
                        anyTop |= crest[k] = bare[k] && h[k] - mean[k] > 4f;
                    }
                if (anyRock)
                {
                    DistanceField.Compute(bare, res, toRock, new int[res * res]);
                    for (int k = 0; k < toRock.Length; k++) toRock[k] *= cell;
                }
                else System.Array.Fill(toRock, 1e3f);
                if (anyTop)
                {
                    DistanceField.Compute(crest, res, toTop, new int[res * res]);
                    for (int k = 0; k < toTop.Length; k++) toTop[k] *= cell;
                }
                else System.Array.Fill(toTop, 1e3f);
            }
            float Border(float x, float z)   // between the cells, ragged by ± ≈ 6 m
            {
                float fx = (x - m.origin) / cell, fz = (z - m.origin) / cell;
                int ii = Mathf.Clamp((int)fx, 0, res - 2), jj = Mathf.Clamp((int)fz, 0, res - 2), q = jj * res + ii;
                float tx = Mathf.Clamp01(fx - ii), tz = Mathf.Clamp01(fz - jj);
                float v = (border[q] * (1f - tx) + border[q + 1] * tx) * (1f - tz) + (border[q + res] * (1f - tx) + border[q + res + 1] * tx) * tz;
                return Mathf.Abs(v) > 80f ? v : v + 9f * Noise2D.Fbm(sFringe, (x + nx) / 30f, (z + nz) / 30f, 2);
            }
            var rowItems = new List<Instance>[res];
            var starts = kept != null ? new int[res * WorldTiles.Across] : null;   // where a tile's plants begin in a row, + 1; 0: not made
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
                    if (kept != null)   // #375: the plants of the tiles made before are there; the new ones' go by the cell they grew of
                    {
                        int tile = System.Math.Min(j / WorldTiles.Nodes, WorldTiles.Across - 1) * WorldTiles.Across + System.Math.Min(i / WorldTiles.Nodes, WorldTiles.Across - 1);
                        if (kept.tiles[tile] != null) { i += WorldTiles.Nodes - 1 - i % WorldTiles.Nodes; continue; }
                        if (i == 1 || i % WorldTiles.Nodes == 0 && i / WorldTiles.Nodes < WorldTiles.Across) starts[j * WorldTiles.Across + tile % WorldTiles.Across] = rl.Count + 1;
                    }
                    int k = j * res + i;
                    float hk = h[k];
                    if (hk < -5f) continue;
                    var b = (Biome)m.biome[k];
                    float gx = (h[k + 1] - h[k - 1]) / (2f * cell), gz = (h[k + res] - h[k - res]) / (2f * cell);
                    float slope = (float)System.Math.Sqrt(gx * gx + gz * gz);
                    float shore = toWater[k] * cell;          // m to the water (land cells)
                    float x0 = m.WorldX(i), z0 = m.WorldZ(j);
                    var rng = new MapRandom(MapHash.Hash(seed, m.CellKey(i, j)));
                    int kind = rockKind != null ? rockKind[k] : 0;
                    // clumps: woods and glades, not an even carpet
                    float clump = 0.5f + 0.5f * Noise2D.Fbm(sClump, (x0 + nx) / 140f, (z0 + nz) / 140f, 2);

                    // v18 (GitHub #76, M19.30): nothing on a needle or a pointed top of the rock detail — over the ground
                    // ≈ r round it by more than 0.6 r (≈ 31° down on every side); a stone stood on the tip of one
                    Vector2? Put(int proto, float scale, float sink, float tilt, float peakR = 2.5f) =>
                        PutAt(proto, x0 + rng.Range(-0.5f, 0.5f) * cell, z0 + rng.Range(-0.5f, 0.5f) * cell, scale, sink, tilt, peakR);
                    Vector2? PutAt(int proto, float x, float z, float scale, float sink, float tilt, float peakR = 2.5f, byte share = 0)
                    {
                        if (detail != null && detail.Pointed(x, z, peakR, 0.6f * peakR)) return null;
                        if (OnRock(x, z)) return null;
                        float y = detail != null ? detail.Drawn(x, z) : m.Sample(x, z);
                        rl.Add(new Instance
                        {
                            proto = (ushort)proto, x = x, y = y - sink, z = z, yaw = rng.Range(0f, 360f),
                            tiltX = rng.Range(-tilt, tilt), tiltZ = rng.Range(-tilt, tilt), scale = scale, share = share,
                        });
                        return new Vector2(x, z);
                    }
                    // #371 (the user): nothing grows on the rocks: there the rocks' meshes lie over the ground (RockSkin.Covered)
                    bool OnRock(float px, float pz)
                    {
                        float fx = (px - m.origin) / cell, fz = (pz - m.origin) / cell;
                        int ii = Mathf.Clamp((int)fx, 0, res - 2), jj = Mathf.Clamp((int)fz, 0, res - 2);
                        float tx = Mathf.Clamp01(fx - ii), tz = Mathf.Clamp01(fz - jj);
                        float S(int q) => (Biome)m.biome[q] == Biome.Rock || (Biome)m.biome[q] == Biome.Cliff ? 1f : 0f;
                        int q0 = jj * res + ii;
                        return (S(q0) * (1f - tx) + S(q0 + 1) * tx) * (1f - tz) + (S(q0 + res) * (1f - tx) + S(q0 + res + 1) * tx) * tz > 0.5f;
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
                    float G(float px, float pz) => detail != null ? detail.Drawn(px, pz) : m.Sample(px, pz);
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
                    float setback = landHere ? PalmSetback(seed, x0 + nx, z0 + nz) + 0.5f * cell : 0f;
                    bool sandHere = b == Biome.Sand;
                    float cover = landHere && (b == Biome.Forest || b == Biome.Grass) ? ForestCover(seed, x0 + nx, z0 + nz, mo) * (1f + 0.35f * wet) * (1f - 0.35f * dry) : 1f;
                    bool kindsReady = false;
                    float kindSum = 0f;
                    // #333: which kind a tree at (x, z) is — the ruler of its patch (≈ 270 m; ≈ 15 % of the ground small
                    // patches ≈ 75 m of their own), the neighbour's near the border (even at it, none 20 m off), 4 %
                    // strays of whatever may grow here. patch — the patch's hash (its height)
                    int PickKind(float x, float z, out ulong patch)
                    {
                        if (!kindsReady)
                        {
                            kindsReady = true;
                            for (int q = 0; q < KindCount; q++)
                                kindSum += kindW[q] = Niche(q, shore, hk, rel, wet, dry, slope, sandHere, setback);
                        }
                        patch = Patch(sPatch, x + nx, z + nz, 270f, 80f, out ulong other, out float edge);
                        if (kindSum <= 1e-5f) return -1;
                        if (rng.Chance(0.04f))
                        {
                            float r = rng.Range(0f, kindSum);
                            for (int q = 0; q < KindCount; q++) if (kindW[q] > 0f && (r -= kindW[q]) <= 0f) return q;
                        }
                        ulong small = Patch(sSmall, x + nx, z + nz, 75f, 25f, out _, out float smallEdge);
                        if (Hash01(small, 20) < 0.17f && smallEdge > rng.Range(0f, 8f)) return Ruler(small, kindW);
                        return Ruler(rng.Chance(0.5f * Mathf.Clamp01(1f - edge / 20f)) ? other : patch, kindW);
                    }
                    // a volcano's ash and crater (IslandMap.VolcanoBare): no trees; a few shrubs only on the ash's ragged edge
                    float alive = volcanoBare != null ? 1f - volcanoBare[k] : 1f;
                    // #333: 0 at a rock on a top … 1 from 25 m off it, ragged
                    float offRock = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((toTop[k] - 4f + 14f * Noise2D.Fbm(sFringe + 5, (x0 + nx) / 40f, (z0 + nz) / 40f, 2)) / 25f));
                    void Tree(float chance, bool young = false, bool steep = false)
                    {
                        if (!steep) chance *= Mathf.Lerp(0.15f, 1f, offRock);
                        if (!rng.Chance(chance * s.tree * alive * alive) || !steep && (slope > 1.3f || toRock[k] <= 0f)) return;   // v11: 1.1 → 1.45 with the forest up the steeper mountains   // 2026-12-09 (late night): was 0.9 — forest up the ≈ 40° valley sides
                        float tx = x0 + rng.Range(-0.5f, 0.5f) * cell, tz = z0 + rng.Range(-0.5f, 0.5f) * cell;
                        // the ground right under it, with the rocks' own relief: steeper than ≈ 49° is bare rock. #333: on a slope
                        // it looks for a gentler spot, a ledge — of one try a half was lost at 39–45°, and the slopes stood bare
                        for (int tries = 0, most = slope > 0.5f ? 4 : 1; ; )
                        {
                            const float e = 2.5f;
                            float sx = (G(tx + e, tz) - G(tx - e, tz)) / (2f * e), sz = (G(tx, tz + e) - G(tx, tz - e)) / (2f * e);
                            float limit = steep ? 1.6f : slope > 0.5f ? 1.3f : 1.15f;
                            if (sx * sx + sz * sz <= limit * limit) break;
                            if (++tries >= most) return;
                            tx = x0 + rng.Range(-0.5f, 0.5f) * cell; tz = z0 + rng.Range(-0.5f, 0.5f) * cell;
                        }
                        int kd = PickKind(tx, tz, out ulong patch);
                        if (kd < 0) return;
                        int shape = rng.Range(0, KindShapes(kd));
                        // #333: two trees under one kind (0–3, 4–5): a patch is of one of them
                        if (kd == KBroadleaf) shape = Hash01(patch, 23) < 0.7f ? shape % 4 : 4 + shape % 2;
                        int proto = KindBase(kd) + shape;
                        float sc = kd == KCoconut ? Spread(ref rng, 0.6f, 1.5f) : kd == KBroadleaf ? Spread(ref rng, 0.55f, 1.7f)
                                 : kd == KCloud ? Spread(ref rng, 0.6f, 1.3f) : Spread(ref rng, 0.65f, 1.35f);
                        // #333: every patch its own height, × 0.8…1.2
                        if (!sandHere) sc *= 0.8f + 0.4f * Hash01(patch, 22);
                        // the wood comes down to its border: 0.6 of the height at it, all of it 30 m inside
                        if (b == Biome.Forest) sc *= Mathf.Lerp(0.6f, 1f, Mathf.Clamp01(-Border(tx, tz) / 30f));
                        if (young) sc *= 0.55f;
                        float sink = kd == KPandanus ? 0.3f : kd == KCoconut ? 0.4f : 0.5f;
                        float tilt = kd == KCoconut || kd == KFan || kd == KCasuarina ? 1.5f : kd == KCloud ? 6f : 3f;
                        var put = PutAt(proto, tx, tz, sc, sink, tilt, share: b == Biome.Forest || young ? (byte)rng.Range(1, 256) : (byte)0);
                        if (put == null) return;
                        var at = put.Value;
                        rd.kinds[kd]++;
                        if (kd == KCoconut || kd == KFan) rd.palms++; else rd.trees++;
                        if ((kd == KCoconut || kd == KPandanus) && SandShare(at.x, at.y) > 0.25f) PalmGround(at, sc);
                    }
                    // #333: ferns (2) in the wet, shrubs elsewhere
                    int BushShape()
                    {
                        if (rng.Chance(0.35f * wet)) return 2;   // was 0.75: the drawn ferns stood out dark
                        int v = rng.Range(0, Variants);
                        return v == 2 ? 3 : v;
                    }
                    void Bush(float chance)
                    {
                        if (!rng.Chance(chance * s.bush * alive) || slope > SteepTo) return;   // v11: was 1.2; #333: 1.5
                        if (Put(BushBase + BushShape(), Spread(ref rng, 0.45f, 2f), 0.2f, 6f) != null) rd.bushes++;
                    }
                    // #333 (the user: "I do not like the bare steep slopes"): on 52–62° shrubs and low trees in patches, more in the
                    // folds, few on the ridges; steeper — a bare wall
                    void Steep()
                    {
                        if (slope <= 1.3f || slope > SteepTo || hk < 3f) return;
                        float fold = Mathf.Clamp(0.6f + hollow / 14f, 0.15f, 1.3f), up = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((slope - 1.55f) / (SteepTo - 1.55f)));
                        float here = fold * up * Mathf.Clamp(ForestCover(seed, x0 + nx, z0 + nz, mo), 0.25f, 1.2f);
                        for (int rep = 0; rep < ForestDraws; rep++) Tree(0.45f * here * s.forest, true, true);
                        for (int rep = 0; rep < 4; rep++) Bush(0.6f * here);
                    }
                    // the glades between the groves on a steep slope: shrubs, not bare grass
                    void SlopeGlade(float cover01)
                    {
                        float on = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((slope - 0.55f) / 0.35f)) * Mathf.Clamp01(1f - cover01);
                        if (on > 0.01f) for (int rep = 0; rep < 3; rep++) Bush(0.5f * on * (0.5f + 0.5f * clump));
                    }
                    // #333 (the user: "bushes on the edge of the forest"): the wood's fringe — ≈ 25 m outwards of its
                    // border and 5 m into it, thick and tall at the trees, low and sparse at the grass; gaps ≈ 45 m apart
                    void Fringe(float share)
                    {
                        if (border[k] > 45f || border[k] < -25f || slope > 1.5f) return;
                        for (int n = 0; n < 8; n++)
                        {
                            float x = x0 + rng.Range(-0.5f, 0.5f) * cell, z = z0 + rng.Range(-0.5f, 0.5f) * cell;
                            float e = Border(x, z);
                            if (e < -5f || e > 25f) continue;
                            float far = Mathf.Clamp01(e / 25f);
                            float gap = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((Noise2D.Fbm(sFringe + 3, (x + nx) / 45f, (z + nz) / 45f, 1) + 0.45f) / 0.3f));
                            if (!rng.Chance((1f - far) * gap * share * s.bush * alive)) continue;
                            if (PutAt(BushBase + BushShape(), x, z, Mathf.Lerp(1.9f, 0.6f, far) * rng.Range(0.75f, 1.25f), 0.2f, 6f) != null) { rd.bushes++; rd.fringe++; }
                        }
                    }
                    bool ByRock()
                    {
                        for (int dj = -1; dj <= 1; dj++)
                            for (int di = -1; di <= 1; di++)
                            {
                                var near = (Biome)m.biome[k + dj * res + di];
                                if (near == Biome.Rock || near == Biome.Cliff) return true;
                            }
                        return false;
                    }
                    void Rock(float chance, bool big, float minS, float maxS, float sinkShare)
                    {
                        if (!rng.Chance(chance * s.rock)) return;
                        if (hk > 0f && ByRock()) return;   // #371: the rocks' meshes reach over their border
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
                            float y = detail != null ? detail.Drawn(x, z) : m.Sample(x, z);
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
                        float y = detail != null ? detail.Drawn(x, z) : m.Sample(x, z);
                        // M19.12 (the user's sea stack: blocks stuck on a smooth cone, hanging off its top): the mass's back
                        // (uphill) and both sides must be in the ground — where the ground falls away behind or beside it
                        // (a narrow top, a ridge, a stack) it would hang in the air like a box glued on
                        {
                            float Gh(float px, float pz) => detail != null ? detail.Drawn(px, pz) : m.Sample(px, pz);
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

                    Steep();
                    if (b == Biome.Forest || b == Biome.Grass) SlopeGlade(b == Biome.Forest ? cover : 0.3f * cover);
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
                            // #333: the undergrowth goes to the border; deep in the wood no one sees it from the sea
                            float deep = border[k] < -24f ? 0.4f : 1f;
                            if (offRock < 0.8f) { Bush(0.5f * (1f - offRock)); Bush(0.35f * (1f - offRock)); }   // #333: by the rocks bushes for trees
                            Bush(0.45f * deep); Bush((0.35f * clump + 0.4f * chan) * deep); Bush(0.3f * deep); Bush(0.2f * clump * deep);
                            Fringe(0.8f);
                            Bush(0.45f * Mathf.Clamp01(1f - cover)); Bush(0.45f * Mathf.Clamp01(1f - cover));   // #295: undergrowth fills the glades (was one draw)
                            if (slope > 0.5f) Rock(0.05f, false, 1.2f, 3.5f, 0.35f);
                            if (screeHere > 0.05f) { Rock(0.3f * screeHere, false, 0.8f, 3f, 0.3f); Rock(0.25f * screeHere, false, 0.5f, 1.6f, 0.3f); }
                            break;
                        case Biome.Grass:
                            Tree((0.12f * clump + (shore < 80f ? 0.15f : 0f)) * Mathf.Min(1f, 0.4f + 0.6f * cover));
                            Bush(0.25f + 0.35f * clump); Bush(0.15f * clump); Bush(0.2f + 0.3f * chan);
                            Tree(0.4f * chan * Mathf.Min(1f, cover));
                            Fringe(0.8f);
                            if (border[k] < 20f) Tree(0.3f * s.forest, true);   // #333: young trees before the wood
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
                                float grove = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((Noise2D.Fbm(sGrove, (x0 + nx) / 110f, (z0 + nz) / 110f, 2) + 0.05f) / 0.35f));
                                float tight = 0.35f + 0.65f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((Noise2D.Fbm(sGrove + 1, (x0 + nx) / 25f, (z0 + nz) / 25f, 2) + 0.15f) / 0.4f));
                                float back = Mathf.Clamp01((shore - setback) / 30f);
                                Tree(0.03f + 0.75f * grove * grove * tight * (0.5f + 0.5f * back));
                            }
                            Bush(hk > 0.8f && shore > 18f ? 0.08f : 0f);
                            if (hk > 0.8f && shore > 18f) Fringe(0.35f);
                            // stones on the beach as objects only, in groups (the shingle / slab textures are gone)
                            StoneGroup(hk < 2.5f ? 0.035f : 0.015f, 1.6f);
                            break;
                        case Biome.Rock:
                        case Biome.Cliff:
                            break;   // #371 (the user): no stones, no spires, no plants on the rocks: they are meshes of their own (RockSkin)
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
                if (kept != null)
                    for (int x = 0, row = System.Math.Min(j / WorldTiles.Nodes, WorldTiles.Across - 1) * WorldTiles.Across; x < WorldTiles.Across; x++)
                    {
                        int from = starts[j * WorldTiles.Across + x] - 1, to = rowItems[j].Count;
                        if (from < 0) continue;
                        for (int next = x + 1; next < WorldTiles.Across; next++) if (starts[j * WorldTiles.Across + next] > 0) { to = starts[j * WorldTiles.Across + next] - 1; break; }
                        kept.plants[row + x].AddRange(rowItems[j].GetRange(from, to - from));
                    }
                d.palms += rd.palms; d.trees += rd.trees; d.bushes += rd.bushes; d.rocks += rd.rocks;
                d.palmGrounds += rd.palmGrounds; d.corals += rd.corals; d.fringe += rd.fringe;
                for (int q = 0; q < KindCount; q++) d.kinds[q] += rd.kinds[q];
                d.reefObstacles.AddRange(rd.reefObstacles);
            }

            if (kept != null) WorldTiles.LayPlants(kept, m, list);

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
            if (!m.world) System.Array.Sort(keyed, (p, q) => p.key.CompareTo(q.key));
            else   // by counting: some ten times quicker; on a battle's map a plant's size goes by its number, and that stays as it was
            {
                var to = new int[chunks * ProtoCount + 1];
                foreach (var k in keyed) to[k.key + 1]++;
                for (int k = 1; k < to.Length; k++) to[k] += to[k - 1];
                var sorted = new (int key, Instance inst)[keyed.Length];
                foreach (var k in keyed) sorted[to[k.key]++] = k;
                keyed = sorted;
            }
            d.items = new Instance[keyed.Length];
            for (int n = 0; n < keyed.Length; n++)
            {
                d.items[n] = keyed[n].inst;
                ref var it = ref d.items[n];
                it.id = m.world ? (uint)MapHash.Hash((uint)System.BitConverter.SingleToInt32Bits(it.yaw), it.proto) : (uint)n;   // #375: not by its size, whose last bits are the window's
            }
            // #358: in the order the far ones go (FarKeep), so that a gather looks only at those that are left. Not on a battle's map: there a plant's number is its place
            d.byDice = m.world;
            var dice = m.world ? new float[keyed.Length] : null;
            if (m.world) for (int n = 0; n < keyed.Length; n++) dice[n] = KeepDice(d.items[n].id);
            if (m.world)
                System.Threading.Tasks.Parallel.For(0, (d.items.Length + 4095) / 4096, MapGen.MapThreads.Options, part =>
                {
                    for (int n = part * 4096, end = System.Math.Min(d.items.Length, n + 4096); n < end; n++)
                        if (d.items[n].proto < BushBase) d.items[n].ridge = RidgeAt(m.Sample, d.items[n].x, d.items[n].z);
                });
            for (int n = 0; n < keyed.Length;)
            {
                int key = keyed[n].key, start = n;
                while (n < keyed.Length && keyed[n].key == key) n++;
                if (m.world && key % ProtoCount < RockBase) System.Array.Sort(dice, d.items, start, n - start);
                d.runs.Add((key / ProtoCount, key % ProtoCount, start, n - start));
            }
            return d;
        }

        /// <summary>The land falls away to both sides across the place: 0 by RidgeFrom m or less, 255 by RidgeTo, RidgeWide m off. By the land alone:
        /// by the camera's horizon (it was so) hundreds of trees came and went with every 12 m of her way.</summary>
        internal static byte RidgeAt(System.Func<float, float, float> height, float x, float z)
        {
            const float RidgeWide = 160f, RidgeFrom = 15f, RidgeTo = 40f, Slant = RidgeWide * 0.7071f;
            float most = Mathf.Max(
                Mathf.Max(-Mathf.Max(height(x - RidgeWide, z), height(x + RidgeWide, z)), -Mathf.Max(height(x, z - RidgeWide), height(x, z + RidgeWide))),
                Mathf.Max(-Mathf.Max(height(x - Slant, z - Slant), height(x + Slant, z + Slant)), -Mathf.Max(height(x - Slant, z + Slant), height(x + Slant, z - Slant))));
            return (byte)(255f * Mathf.Clamp01((most + height(x, z) - RidgeFrom) / (RidgeTo - RidgeFrom)));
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
            public bool single;   // #355: a scanned tree: one mesh from the camera to the picture (the user: the jumps between two were seen)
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
            newFrom = 0f;
            PushGrown();
            if (data != null) world = Matrices(data, offset);
        }

        static Matrix4x4[] Matrices(Data data, Vector3 offset)
        {
            var items = data.items;
            var world = new Matrix4x4[items.Length];
            for (int n = 0; n < items.Length; n++)
            {
                ref var it = ref items[n];
                Quaternion q = Quaternion.Euler(it.tiltX, it.yaw, it.tiltZ);
                world[n] = Matrix4x4.TRS(new Vector3(it.x + offset.x, it.y, it.z + offset.z), q, Vector3.one * (it.scale * SizeOf(it.id, it.proto)));
            }
            return world;
        }

        // ---- the window over the career's world moves (IslandMap.Stream.cs, #347)

        /// <summary>What the marks of a window's plants take from the main thread.</summary>
        public struct Look { public float[] high; public bool trees; public int density, drawn; }
        /// <summary>A window's plants made ready on the worker.</summary>
        public sealed class Prepared { public Data data; public Matrix4x4[] world; public bool[] inner; public int density; }

        internal Look LookNow() => new Look { high = protos != null ? Tops() : null, trees = Core.GameSettings.Trees, density = Core.GameSettings.TreeDensity, drawn = TreesDrawn };

        internal static Prepared Prepare(Data d, Vector3 offset, Look by) => d == null ? null : new Prepared
        {
            data = d, world = Matrices(d, offset), density = by.density,
            inner = by.high != null ? Inner(d, by.high, by.trees, by.drawn, out _) : null,
        };

        /// <summary>These plants are shown from now on; those both windows hold stand where they stood.</summary>
        internal void Wear(Prepared p, Vector3 mapOffset)
        {
            var old = data;
            offset = mapOffset;
            data = p?.data;
            world = p?.world;
            newFrom = 0f;
            PushGrown();
            if (old == null) { grassTiles.Clear(); grassAt.x = 1e9f; }
            if (p == null) return;
            grassFor = data;   // its tiles lie in the scene
            if (p.inner != null) { inner = p.inner; innerData = data; innerTrees = p.density; }
            // the hills hide what they hid: the same land about the same zero
            if (old != null && horizon != null && horizon.data == old) horizon.data = data;
            hidingFor = old;
        }
        Data hidingFor;   // a horizon still being made for these plants is good for the present ones

        /// <summary>The trees on the land that has just come rise in a wave from the old edge, over so many s.</summary>
        internal static float GrowFor = 20f;
        const float GrowSoft = 600f, GrowStart = 300f;
        Vector2 newMiddle;
        float newFrom, newHalf, newSpan, grownNow;   // newFrom: since when, s; 0: no new land
        static readonly int WoodsNewId = Shader.PropertyToID("_WoodsNew"), WoodsNewSoftId = Shader.PropertyToID("_WoodsNewSoft");

        /// <param name="middle">of the land that was there before, scene xz; <paramref name="half"/>: half its side, m</param>
        internal void Grow(Vector2 middle, float half)
        {
            newMiddle = middle;
            newHalf = shownHalf = half;
            leaving = Beyond;   // the new window's own strip comes after this
            newSpan = Mathf.Max(Mathf.Abs(offset.x - middle.x), Mathf.Abs(offset.z - middle.y));
            newFrom = Mathf.Max(Time.time, 1e-3f);
            PushGrown();
        }

        void PushGrown()
        {
            float t = newFrom > 0f ? (Time.time - newFrom) / Mathf.Max(GrowFor, 0.01f) : 1f;
            if (t >= 1f) newFrom = 0f;
            if (newFrom <= 0f) leaving = null;
            grownNow = Mathf.Lerp(GrowStart, newSpan + GrowSoft, t);
            Shader.SetGlobalVector(WoodsNewId, newFrom > 0f ? new Vector4(newMiddle.x, newMiddle.y, newHalf, grownNow) : Vector4.zero);
            Shader.SetGlobalFloat(WoodsNewSoftId, 1f / GrowSoft);
        }

        /// <summary>How much of the wood stands at a place of the scene, 0…1 (as WoodsPictured, IslandGround.hlsl).</summary>
        float Grown(float x, float z) => newFrom <= 0f ? 1f
            : Mathf.Clamp01((grownNow - (Mathf.Max(Mathf.Abs(x - newMiddle.x), Mathf.Abs(z - newMiddle.y)) - newHalf)) / GrowSoft);

        // ---- the ship: the far woods come by the distance from her, not from the camera (the user, 2026-12-27)
        const float CameraOff = 600f;   // the camera goes so far from her; farther (a free flight), the place is drawn after it, m
        static CameraControl.ShipCamera follows;
        static float lookedFor;
        Vector2 focus, gatherFocus;

        static Vector2 Focus(Vector3 cam)
        {
            var at = new Vector2(cam.x, cam.z);
            if (follows == null && Time.unscaledTime >= lookedFor) { lookedFor = Time.unscaledTime + 1f; follows = FindFirstObjectByType<CameraControl.ShipCamera>(); }
            if (follows == null || follows.Target == null) return at;
            Vector3 ship = follows.Target.position;
            return at + Vector2.ClampMagnitude(new Vector2(ship.x, ship.z) - at, CameraOff);
        }

        void Awake() => SceneZero.Moved += Carry;
        void OnDestroy() => SceneZero.Moved -= Carry;

        void Carry(Vector3 by)
        {
            offset += by;
            if (leaving != null && leaving != Beyond) leaving.Move(by);
            newMiddle += new Vector2(by.x, by.z);
            windPhase = Mathf.Repeat(windPhase + by.x * windPer.x + by.z * windPer.y, 2f * Mathf.PI);   // the gust goes on through the wood
            if (world != null)
                for (int n = 0; n < world.Length; n++) { world[n].m03 += by.x; world[n].m23 += by.z; }
            grassTiles.Clear();
            grassAt.x = 1e9f;
            if (horizon != null) horizon.at += by;
            horizonTask = null;   // made for the old places: lost
            gatheredFor = null;
        }

        void OnDisable() => FreeMeshes();

        void FreeMeshes()
        {
            gatheredFor = null;   // the lists go with them
            gathering = false;
            imp?.Dispose(); imp = null;
            bushImp?.Dispose(); bushImp = null;
            branches?.Dispose();
            if (Branches == branches) Branches = null;
            branches = null;
            foreach (var m in tinted) if (m != null) DestroyImmediate(m);
            tinted.Clear();
            if (protos == null) return;
            var done = new HashSet<Mesh>();
            foreach (var p in protos)
                if (p != null)
                    foreach (var m in p.lods) if (m != null && done.Add(m)) DestroyImmediate(m);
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

        /// <summary>#351: the asset's own copy, its passes may be switched (LandDepth).</summary>
        readonly Dictionary<Material, Material> owned = new Dictionary<Material, Material>();
        Material Own(Material m)
        {
            if (m == null || !Application.isPlaying) return m;
            if (!owned.TryGetValue(m, out var o)) { owned[m] = o = new Material(m) { hideFlags = HideFlags.DontSave }; tinted.Add(o); }
            return o;
        }

        void Build()
        {
            owned.Clear();
            protos = new Proto[ProtoCount];
            for (int v = 0; v < Variants; v++)
            {
                protos[PalmBase + v] = new Proto { mats = new[] { barkPalm, Tint(leafPalm, v) }, lodDist = treeLod };
                protos[TreeBase + v] = new Proto { mats = new[] { barkTree, Tint(leafTree, v) }, lodDist = treeLod };
                // M19.13: kinds of undergrowth (FloraMeshes.Bush): ferns take the palm's frond texture, the rest the bush's
                Material bm = FloraMeshes.BushIsFern(v) ? Tint(leafPalm, (v + 1) % Variants) : Tint(leafBush, (v + 3) % Variants);
                protos[BushBase + v] = new Proto { mats = new[] { bm }, lodDist = new Vector3(bushLod.x, bushLod.y, BushFar) };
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
                        _ => new[] { barkTree, Tint(leafTree, tv) },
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
                    Mesh near = FloraMeshes.Rock(sh, false, big == 1 ? 1.2f : 0.4f), far = sh == 6 ? FloraMeshes.Rock(sh, true, big == 1 ? 1.2f : 0.4f) : near;
                    var lods = new[] { near, far, far };
                    for (int k = 0; k < RockKinds; k++)
                        protos[RockProto(sh, big == 1, k)] = new Proto
                        {
                            lods = lods,
                            mats = new[] { Own(RockMat(sh, k)) },
                            lodDist = big == 1 ? bigRockLod : smallRockLod,
                        };
                }
            ScannedTrees();   // #333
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
                p.lods[0] = FloraMeshes.Reef(sh, false);
                p.lods[1] = p.lods[2] = FloraMeshes.Reef(sh, true);
                protos[ReefBase + sh] = p;
            }

            // #295 (before the render params are made from the materials): palms, trees and bushes drawn by FloraFoliage.shader (the impostors' light, the clouds' shadow, the
            // land's haze, the crown's shade, the sun through the leaves) — the same textures and colours as the URP Lit
            // materials they were made with
            var foliageBase = Resources.Load<Material>("FloraFoliage");
            if (foliageBase != null && foliage)
            {
                Shader.SetGlobalVector("_FoliageParams", FoliageParams);
                PushTone();
                var made = new Dictionary<(Material source, bool leaf, float flex), Material>();
                for (int p = 0; p < RockBase; p++)
                {
                    var ms = protos[p].mats;
                    var lod0 = protos[p].lods[0];
                    float flex = WindFlex(p);
                    for (int s = 0; s < ms.Length; s++)
                    {
                        bool leaf = lod0 == null || lod0.subMeshCount < 2 || s == 1;
                        if (ms[s] == null) continue;
                        var key = (ms[s], leaf, flex);
                        if (!made.TryGetValue(key, out var fm)) made[key] = fm = Foliage(foliageBase, ms[s], leaf, flex);
                        ms[s] = fm;
                    }
                }
            }
            else if (foliage) Debug.LogWarning("[Flora] FloraFoliage material missing (Resources): URP Lit kept");

            fades = new MaterialPropertyBlock[5];   // trees 0, 1; bushes 0, 1; trees of one mesh
            for (int l = 0; l < 4; l++) { fades[l] = new MaterialPropertyBlock(); fades[l].SetVector("_FloraFade", FadeOf(l & 1, l < 2 ? MidFrom : BushMidFrom)); }
            Vector4 goes = FadeOf(1);
            fades[4] = new MaterialPropertyBlock();
            fades[4].SetVector("_FloraFade", new Vector4(0f, 0f, goes.z, goes.w));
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
                            shadowCastingMode = l < (p < RockBase && shadowLods > 0 ? 2 : shadowLods) && !protos[p].noShadow ? ShadowCastingMode.On : ShadowCastingMode.Off,
                            receiveShadows = true,
                            layer = gameObject.layer,
                            worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f),
                            matProps = impostors && p < RockBase && l < 2 ? fades[protos[p].single ? 4 : p < BushBase ? l : l + 2] : null,
                        };
                }

            buffers = new Matrix4x4[ProtoCount * 3][];
            counts = new int[ProtoCount * 3];
            bareBuffers = new Matrix4x4[ProtoCount * 3][];
            bareCounts = new int[ProtoCount * 3];
            shownBuffers = new Matrix4x4[ProtoCount * 3][];
            shownCounts = new int[ProtoCount * 3];
            shownBare = new Matrix4x4[ProtoCount * 3][];
            shownBareCounts = new int[ProtoCount * 3];

            NoteLeafColours();
            VaryLeaves();
            foreach (var p in protos)
                foreach (var m in p.mats)
                    if (m != null && m.hideFlags != HideFlags.None) Core.LandDepth.Take(m);   // not an asset
            // impostors of every palm, tree and bush (slices in proto order: they are the first protos)
            impSlice = new int[ProtoCount];
            for (int p = 0; p < ProtoCount; p++) impSlice[p] = -1;
            if (impostors) TakePictures();
            Shader.SetGlobalVector("_WoodsGrain", new Vector4(0.52f, 0.1f, 0.44f, 1f));   // WoodsFromAbove.hlsl; the user's numbers
            Shader.SetGlobalVector("_WoodsEdge", new Vector4(1f, 3f, 0.6f, 0.4f));
            Shader.SetGlobalVector("_WoodsHue", new Vector4(1.04f, 1f, 0.98f, 0.18f));
            Shader.SetGlobalVector("_WoodsSide", new Vector4(0.85f, 0.6f, 0.33f, 0f));
            Shader.SetGlobalVector("_WoodsTone", new Vector4(0.97f, 0.97f, 0f, 0f));
            foreach (var p in protos)
                foreach (var m in p.lods)
                    if (m != null && m.isReadable) m.UploadMeshData(true);
        }

        void TakePictures()
        {
            imp = new FloraImpostors(128);
            bushImp = new FloraImpostors(64);
            if (imp.Ok && bushImp.Ok)
            {
                void Bake(FloraImpostors to, int first, int end, System.Func<int, bool> softWood)
                {
                    int n = end - first;
                    var meshes = new Mesh[n];
                    var mats = new Material[n][];
                    for (int k = 0; k < n; k++) { var pr = protos[first + k]; meshes[k] = pr.lods[0]; mats[k] = pr.mats; impSlice[first + k] = k; }
                    to.Bake(meshes, mats, softWood, k => WindFlex(first + k));
                }
                Bake(bushImp, BushBase, RockBase, null);
                Bake(imp, 0, BushBase, p => p >= TreeBase && !IsPalm(p));   // the broadleaves and the pine; palms keep their trunks
                for (int p = 0; p < RockBase; p++) leafBaked[p] = LeafColour(p);
                // #358: the branches of the woods from 5 km
                branches = new FloraImpostors(64);
                var cut = System.Array.ConvertAll(FarBranches.Trees, p => protos[p].lods[0]);
                for (int k = 0; k < cut.Length; k++) cut[k] = FarBranches.Cut(cut[k], k);
                branches.Bake(cut, System.Array.ConvertAll(FarBranches.Trees, p => protos[p].mats), _ => true, _ => 0f);
                for (int k = 0; k < cut.Length; k++) if (cut[k] != null) Destroy(cut[k]);
                Branches = branches;
            }
            else { imp.Dispose(); bushImp.Dispose(); imp = bushImp = null; }
        }

        // ------------------------------------------------------------------ #333: levels that dissolve into one another

        /// <summary>#333: the full mesh to the first, the lighter one to the second, impostors beyond, m, for a tree
        /// of size 1 (one twice as big changes twice as far); half the width of each dissolve.</summary>
        const float MidHalf = 12f, FarHalf = 60f;   // #333: 22 — the line between solid and flat trees was seen
        const float MidFrom = 100f, FarFrom = 200f;   // #333: 150 / 300 cost 7–11 ms more by the shore
        const float BushMidFrom = 60f;   // #351: the lighter bush sooner, it is small
        MaterialPropertyBlock[] fades;
        /// <summary>_FloraFade of a level (0, 1 meshes, 2 impostors): from, 1 / width in; from, 1 / width out.</summary>
        internal static Vector4 FadeOf(int level, float midFrom = MidFrom)
        {
            Vector2 mid = new Vector2(midFrom - MidHalf, 0.5f / MidHalf), far = new Vector2(FarFrom - FarHalf, 0.5f / FarHalf);
            return level == 0 ? new Vector4(0f, 0f, mid.x, mid.y) : level == 1 ? new Vector4(mid.x, mid.y, far.x, far.y) : new Vector4(far.x, far.y, 0f, 0f);
        }

        /// <summary>#333: the trees made of Poly Haven's (CC0) in place of the drawn ones: the broadleaf (two trees, by the
        /// patch) and the umbrella tree; each shape its own stretch, side and tint.</summary>
        void ScannedTrees()
        {
            // tints in linear light, by photographs of real islands (the board in #333): sunlit crowns ≈ sRGB 110/125/80 on the screen;
            // the sun and the tone mapping eat about half of the blue, so it is raised
            Color Lin(float r, float g, float b) => new Color(r, g, b).gamma;
            Material Mat(string name, Material from, Texture map, Texture bump, Color c)
            {
                var m = new Material(from) { name = name, mainTextureScale = Vector2.one };
                m.SetTexture("_BaseMap", map);
                m.SetTexture("_BumpMap", bump);
                if (bump != null) m.EnableKeyword("_NORMALMAP"); else m.DisableKeyword("_NORMALMAP");
                m.SetFloat("_BumpScale", 0.7f);
                m.SetColor("_BaseColor", c);
                tinted.Add(m);
                return m;
            }
            // the user: "the old bushes stand out": a tree's crown without its wood, on the ground, of fewer and bigger twigs
            void Shrub(int v, string name, float wide, float high, Color tint)
            {
                var leaf = Resources.Load<Texture2D>("Trees/" + name + "_leaf");
                var near = FloraMeshes.Shrub(name, wide, high, 2, 1.45f);
                if (leaf == null || near == null || leafTree == null) return;
                var p = protos[BushBase + v];
                p.mats = new[] { Mat(name, leafTree, leaf, Resources.Load<Texture2D>("Trees/" + name + "_normal"), tint) };
                p.lods[0] = near;
                p.lods[1] = p.lods[2] = FloraMeshes.Shrub(name, wide, high, 5, 2.2f);
            }
            void Set(int proto, string name, Vector3 stretch, Color tint)
            {
                var leaf = Resources.Load<Texture2D>("Trees/" + name + "_leaf");
                var mesh = FloraMeshes.Scanned(name, 1, stretch);   // 150 tufts, not 400 (#355): the picture is taken of the same, or a wave runs over the wood
                if (leaf == null || mesh == null || leafTree == null || barkTree == null) { Debug.LogWarning($"[Flora] tree {name} missing (Resources/Trees)"); return; }
                protos[proto] = new Proto
                {
                    mats = new[] { Mat(name, barkTree, Resources.Load<Texture2D>("Trees/" + name + "_bark"), null, Color.white),
                                   Mat(name, leafTree, leaf, Resources.Load<Texture2D>("Trees/" + name + "_normal"), tint) },
                    lodDist = treeLod,
                };
                protos[proto].lods[0] = protos[proto].lods[1] = protos[proto].lods[2] = mesh;
                protos[proto].single = true;
            }
            Set(TreeBase + 0, "tree_small_02", new Vector3(1f, 1f, 1f), Lin(0.64f, 0.76f, 1.01f));   // tints: the scans are lighter and yellower than the island's own green under the game's sun
            Set(TreeBase + 1, "tree_small_02", new Vector3(-1.2f, 0.92f, 1.1f), Lin(0.50f, 0.68f, 0.89f));
            Set(TreeBase + 2, "tree_small_02", new Vector3(0.9f, 1.1f, 1.15f), Lin(0.88f, 0.77f, 0.89f));
            Set(TreeBase + 3, "tree_small_02", new Vector3(-1.3f, 0.85f, 1.25f), Lin(0.42f, 0.61f, 0.99f));
            Set(TreeBase + 4, "island_tree_01", new Vector3(1f, 1f, 1f), Lin(0.42f, 0.70f, 1.12f));
            Set(TreeBase + 5, "island_tree_01", new Vector3(-1.1f, 0.9f, 1f), Lin(0.33f, 0.63f, 1.30f));
            Shrub(0, "tree_small_02", 3.2f, 2.3f, Lin(0.57f, 0.72f, 0.95f));
            Shrub(1, "island_tree_01", 4.2f, 2.5f, Lin(0.40f, 0.68f, 1.16f));
            Shrub(3, "jacaranda_tree", 2.6f, 3.2f, Lin(0.50f, 0.72f, 0.98f));
            Shrub(4, "tree_small_02", 3.8f, 2.0f, Lin(0.52f, 0.68f, 0.95f));
            Shrub(5, "island_tree_02", 4.4f, 1.4f, Lin(0.42f, 0.64f, 1.02f));
            int cl = KindBase(KCloud), cs = KindBase(KCasuarina);
            Set(cl, "island_tree_02", new Vector3(1f, 1f, 1f), Lin(0.44f, 0.66f, 1.00f));
            Set(cl + 1, "island_tree_03", new Vector3(1f, 0.95f, 1f), Lin(0.46f, 0.64f, 0.92f));
            Set(cl + 2, "island_tree_02", new Vector3(-1.15f, 0.9f, 1.05f), Lin(0.38f, 0.62f, 1.04f));
            Set(cs, "pine_tree_01", new Vector3(1f, 1f, 1f), Lin(0.90f, 1.25f, 1.20f));
            Set(cs + 1, "pine_tree_01", new Vector3(-1.1f, 0.9f, 1.05f), Lin(1.00f, 1.25f, 1.10f));
            Set(cs + 2, "pine_tree_01", new Vector3(0.9f, 1.08f, 0.95f), Lin(0.80f, 1.15f, 1.20f));
            int u = KindBase(KUmbrella);
            Set(u, "jacaranda_tree", new Vector3(1f, 1f, 1f), Lin(0.49f, 0.73f, 1.01f));
            Set(u + 1, "jacaranda_tree", new Vector3(-1f, 0.88f, 1.1f), Lin(0.60f, 0.73f, 0.85f));
            Set(u + 2, "jacaranda_tree", new Vector3(0.9f, 1.05f, 0.95f), Lin(0.40f, 0.64f, 1.04f));
        }

        FloraImpostors imp, bushImp;   // the palms' and trees' pictures; the bushes', smaller (#355). Both or none
        FloraImpostors branches;
        internal static FloraImpostors Branches { get; private set; }
        FloraImpostors Pictures(int proto) => proto >= BushBase ? bushImp : imp;
        int[] impSlice;
        bool farBaked;

        // ---- #333 (the user: "trees of one kind are motley from afar, yellow and green"): how far a kind's tints lie from their mean ----
        const float LeafVary = 0.4f;   // 1: the tints as they are set, 0: all of a kind alike
        readonly Vector4[] leafOwn = new Vector4[RockBase], leafMean = new Vector4[RockBase], leafBaked = new Vector4[RockBase];

        Material LeafMat(int p) { var m = protos[p]?.mats; return m == null || m.Length == 0 ? null : m[m.Length - 1]; }

        void NoteLeafColours()
        {
            // a kind: the plants of one leaf picture (linear light)
            var sum = new Dictionary<Texture, Vector4>();
            for (int p = 0; p < RockBase; p++)
            {
                var m = LeafMat(p);
                if (m == null || m.GetTexture("_BaseMap") is not Texture map || map == null) continue;
                Color c = m.GetColor("_BaseColor").linear;
                leafOwn[p] = new Vector4(c.r, c.g, c.b, 1f);
                sum.TryGetValue(map, out Vector4 s);
                sum[map] = s + leafOwn[p];
            }
            for (int p = 0; p < RockBase; p++)
                if (leafOwn[p].w > 0f) { Vector4 s = sum[LeafMat(p).GetTexture("_BaseMap")]; leafMean[p] = s / s.w; }
        }

        static bool IsPalm(int p) => p < BushBase && KindOf(p) is KCoconut or KFan or KPandanus;

        static float WindFlex(int p) => IsPalm(p) ? 1.45f : p >= BushBase ? 0.35f : 1f;
        /// <summary>#333: the palms' and pandans' red, green and blue × over LeafRgb, which is chosen for the
        /// scanned trees. The user's, in the game (2026-12-25).</summary>
        static readonly Vector4 PalmRgb = new Vector4(0.69f, 0.79f, 0.67f, 1f);

        Vector4 LeafColour(int p)
        {
            Vector4 c = Vector4.Lerp(leafMean[p], leafOwn[p], LeafVary);
            return IsPalm(p) ? Vector4.Scale(c, PalmRgb) : c;
        }

        /// <summary>The tints into the meshes' materials; the impostors, baked with others, get the difference.</summary>
        void VaryLeaves()
        {
            for (int p = 0; p < RockBase; p++)
            {
                if (leafOwn[p].w <= 0f) continue;
                var m = LeafMat(p);
                Vector4 c = LeafColour(p), b = leafBaked[p];
                Color g = new Color(c.x, c.y, c.z).gamma;
                g.a = m.GetColor("_BaseColor").a;
                m.SetColor("_BaseColor", g);
                if (b.w <= 0f) continue;
                var tint = new Vector4(c.x / Mathf.Max(b.x, 1e-3f), c.y / Mathf.Max(b.y, 1e-3f), c.z / Mathf.Max(b.z, 1e-3f), 1f);
                Pictures(p)?.Tint(impSlice[p], tint);
                for (int k = 0; k < FarBranches.Kinds; k++) if (FarBranches.Trees[k] == p) branches?.Tint(k, tint);
            }
        }

        /// <summary>#295: -foliageLit draws the plants with URP Lit as before (for an A/B).</summary>
        static bool foliage => System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-foliageLit") < 0;

        /// <summary>#295, FloraFoliage.shader: x the sun through the leaves, y the forest's shade on the low parts of a plant
        /// (× the terrain's crown cover), z how much the crown's own shade takes of the sun on the leaves, w on the bark.</summary>
        public static readonly Vector4 FoliageParams = new Vector4(0.2f, 0.6f, 0.5f, 0.8f);   // x 0.6 → 0.2 (the user: the near trees glowed against a low sun behind the island) and the leaves turned from the sun 0.2 → 0.05 (the shaders): the near palms' hanging fronds glowed (the user)

        /// <summary>#333: the drawn plants' leaves by the same photographs (linear factors): duller, not so yellow.</summary>
        static Color Natural(string texture, Color c)
        {
            Vector3 k = texture.StartsWith("Leaf_Palm") ? new Vector3(1.05f, 0.95f, 2.2f) : texture.StartsWith("Leaf_FanPalm") ? new Vector3(1.1f, 1f, 2.3f)
                      : texture.StartsWith("Leaf_Pandanus") ? new Vector3(0.85f, 0.85f, 1.9f) : texture.StartsWith("Leaf_Bush") ? new Vector3(0.95f, 1f, 1.6f)
                      : texture.StartsWith("Leaf_Casuarina") ? new Vector3(0.85f, 0.95f, 1.4f) : Vector3.one;
            // the user's red (0.9, was 0.6) is chosen for the scanned trees: the drawn plants went orange by it
            k = Vector3.Scale(k, new Vector3(0.68f, 1f, 1f));
            Color l = c.linear;
            var o = new Color(l.r * k.x, l.g * k.y, l.b * k.z).gamma;
            o.a = c.a;
            return o;
        }

        // #333: the looks of the woods, chosen by the user in the game (2026-12-25)
        /// <summary>The spots on the ground for the trees' shadows past the real ones: how dark, to what distance (m).</summary>
        const float SpotDark = 0.8f, SpotEnd = 1000f;
        /// <summary>The green ground's hue toward the crowns' (mint from afar); the bright grass of the open slopes toward dry
        /// olive; the green ground under the crowns into brown litter and earth (IslandTerrain.shader).</summary>
        const float GroundTone = 1f, GrassDull = 0.4f, ForestSoil = 0.4f;
        /// <summary>The open green ground's red, green and blue × (it was greyer and bluer than the crowns: mint).</summary>
        static readonly Vector3 GladeRgb = new Vector3(0.97f, 1.06f, 0.38f);
        /// <summary>The sky's light on the plants ×. The crown's shade is taken from it twice (as baked and by CrownDepth):
        /// a wood behind a hill in the morning, lit by the sky alone, was nearly black. In the sun it is a small part.</summary>
        const float LeafSky = 1.7f;
        /// <summary>The leaves' colour: how much to grey, then red, green and blue ×.</summary>
        static readonly Vector4 LeafTone = new Vector4(0.1f, 0.79f, 0.49f, 0.35f);
        /// <summary>Every tree's size × (not the palms'); the share of giants standing over the wood, their size ×.</summary>
        const float TreeSize = 1.6f, Giants = 0.1f, GiantSize = 1.6f;
        internal static float SizeOf(uint id, int proto) => proto < TreeBase || proto >= BushBase ? 1f : Hash01(id, 333) < Giants ? TreeSize * GiantSize : TreeSize;
        /// <summary>The trees' shadows are gone at ShadowEnd, m; over the last ShadowBlend of it the ground under the crowns
        /// loses GroundDark of the sun in their stead — one share for all (_FloraShade).</summary>
        const float ShadowEnd = 157f, ShadowBlend = 20f, GroundDark = 0.3f;
        /// <summary>The inside and the bottom of the crowns darker (0: as baked); the lower leaves darker, the tops lighter, by
        /// the height in the plant.</summary>
        const float CrownDepth = 0.7f, CrownLow = 0.4f, CrownTop = 0.2f;
        static void PushTone()
        {
            Shader.SetGlobalVector("_FloraTone", LeafTone);
            Shader.SetGlobalFloat("_ForestSoil", ForestSoil);
            Shader.SetGlobalFloat("_LeafSky", LeafSky);
            Shader.SetGlobalFloat("_GrassDull", GrassDull);
            Shader.SetGlobalVector("_GladeTint", GladeRgb);
            Shader.SetGlobalVector("_TreeSpot", new Vector4(SpotDark, SpotEnd, 0f, 0f));
            Shader.SetGlobalFloat("_GroundTone", GroundTone);
            Shader.SetGlobalFloat("_FarWoodTone", GroundTone);
            Shader.SetGlobalFloat("_CrownDepth", CrownDepth);
            Shader.SetGlobalVector("_FloraTops", new Vector4(CrownLow, CrownTop, 0f, 0f));
            Shader.SetGlobalVector("_FloraShade", new Vector4(ShadowEnd - ShadowBlend, 1f / ShadowBlend, 0f, GroundDark));
        }

        static Material Foliage(Material baseMat, Material src, bool leaf, float flex)
        {
            var m = new Material(baseMat) { name = src.name + " (foliage)", hideFlags = HideFlags.DontSave, enableInstancing = true };
            if (src.HasProperty("_BaseMap"))
            {
                m.SetTexture("_BaseMap", src.GetTexture("_BaseMap"));
                m.SetTextureScale("_BaseMap", src.GetTextureScale("_BaseMap"));
                m.SetTextureOffset("_BaseMap", src.GetTextureOffset("_BaseMap"));
            }
            if (src.HasProperty("_BaseColor"))
            {
                Color c = src.GetColor("_BaseColor");
                if (leaf && src.HasProperty("_BaseMap") && src.GetTexture("_BaseMap") is Texture map && map != null) c = Natural(map.name, c);
                m.SetColor("_BaseColor", c);
            }
            if (src.HasProperty("_BumpMap") && src.IsKeywordEnabled("_NORMALMAP") && src.GetTexture("_BumpMap") != null)
            {
                m.SetTexture("_BumpMap", src.GetTexture("_BumpMap"));
                m.SetFloat("_BumpScale", src.HasProperty("_BumpScale") ? src.GetFloat("_BumpScale") : 1f);
            }
            else m.SetFloat("_BumpScale", 0f);
            if (src.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", src.GetFloat("_Cutoff"));
            m.SetFloat("_Leaf", leaf ? 1f : 0f);
            m.SetFloat("_WindFlex", flex);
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
            Shader.SetGlobalVector(ReachId, new Vector4(MidReach, Reach, (MidFrom - MidHalf + FarFrom - FarHalf) * 0.5f, 0f));
            Shader.SetGlobalFloat(WoodsPictureId, Core.GameSettings.Trees ? 0f : 1f);   // IslandTerrain.shader: the woods' picture for the trees
            focus = Focus(cam.transform.position);
            Shader.SetGlobalVector(WoodsFarId, new Vector4(WoodsFull, 1f / PictureGoes, focus.x, focus.y));
            Shader.SetGlobalVector(WoodsSwapId, new Vector4(WoodsFrom, 1f / Mathf.Max(WoodsFrom - WoodsFull, 1f), MapGen.FarLand.FringeWide, WoodsFull));
            bool growing = newFrom > 0f;
            if (growing) PushGrown();
            Shader.SetGlobalFloat(WoodsThinId, 1f - TreesDrawn / (float)MostDrawn);   // the shade and the soil under them
            if (SweepBareLand && !SweepRocks) return;   // not gathered either: its hitches (#342) are not the land's
            if (FarWoods.Asked && !farBaked)
            {
                farBaked = true;
                FarWoods.Bake(p => protos[p].lods[0], p => protos[p].mats, data, IslandMap.Instance.Map, System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Screenshots", "farwoods")));
                Application.Quit();
            }

            Vector3 cp = cam.transform.position;
            Vector3 cf = cam.transform.forward;
            // the list drawn is good for regatherMove and regatherTurn from where it was gathered; the next is begun before that and goes on by a
            // little a frame. Too late for that (the camera thrown round, another window): all of it at once
            float spent = Mathf.Max((cp - shownPos).magnitude / regatherMove, Vector3.Angle(cf, shownFwd) / regatherTurn);
            bool now = gatheredFor != data || gatherTrees != Core.GameSettings.TreeDensity || gatherWoods.x != WoodsFrom || gatherWoods.y != WoodsFull ||
                       spent > 1f || Mathf.Abs(cam.fieldOfView - shownFov) > 1f;
            // the worker's horizon is ready and the camera stands: gather once more, with the hills
            bool next = !gathering && (!hills && horizonTask != null && horizonTask.IsCompleted || (cp - gatherPos).magnitude > 0.6f * regatherMove || Vector3.Angle(cf, gatherFwd) > 0.5f * regatherTurn ||
                        growing && Time.time > gatherAt + GrowStep || (focus - gatherFocus).sqrMagnitude > FocusMove * FocusMove);
            if (now || next || gathering)
            {
                long begun = System.Diagnostics.Stopwatch.GetTimestamp();
                if (now || next)
                {
                    gatherAt = Time.time;
                    gatherFocus = focus;
                    gatherWoods = new Vector2(WoodsFrom, WoodsFull);
                    treeLod.z = WoodsFrom + CameraOff;
                    for (int p = 0; p < BushBase; p++) protos[p].lodDist.z = treeLod.z;
                    gatherTrees = Core.GameSettings.TreeDensity; gatherPos = cp; gatherFwd = cf; gatherFov = cam.fieldOfView;
                    BeginGather(cam, cp);
                }
                bool done = GatherOn(now ? long.MaxValue : begun + (long)((GatherMs + 2f * GatherMs * spent * spent) * 0.001f * System.Diagnostics.Stopwatch.Frequency));
                float ms = (System.Diagnostics.Stopwatch.GetTimestamp() - begun) * 1000f / System.Diagnostics.Stopwatch.Frequency;
                Gathers = (Gathers.count + (done ? 1f : 0f), Gathers.sum + ms, Mathf.Max(Gathers.longest, ms), Gathers.whole + (now ? 1f : 0f));
            }
            PushWind();
            Draw();
            if (nearGrass && !SweepHidden && !SweepBareLand && (SweepParts & Part.Grass) == 0) Grass(cp);
        }

        Vector2 gatherWoods;
        float gatherAt;
        const float GrowStep = 0.5f, FocusMove = 40f;   // s; m
        const float GatherMs = 1.5f;   // a frame; up to three times that when the camera nears the end of what the list drawn is good for
        static readonly int FloraWindId = Shader.PropertyToID("_FloraWind");
        static readonly int FloraWindStateId = Shader.PropertyToID("_FloraWindState");
        static readonly int FloraWindLeanLimitId = Shader.PropertyToID("_FloraWindLeanLimit");
        const float MaxTreeLeanDegrees = 7.125f;
        static readonly float MaxWindLean = Mathf.Tan(MaxTreeLeanDegrees * Mathf.Deg2Rad);
        const float WindLeanPerMetrePerSecond = 0.125f / 14f;
        float windPhase;
        Vector2 windPer;   // the gust's phase per metre

        void PushWind()
        {
            var wind = SailingGame.Wind.WindSystem.Instance;
            float speed = wind != null ? wind.Speed : 0f;
            if (wind != null)
            {
                const float phasePerMetre = 0.18f;
                windPhase = Mathf.Repeat(windPhase + speed * phasePerMetre * Time.deltaTime, 2f * Mathf.PI);
                Vector3 direction = wind.DirectionVector;
                float bearing = wind.baseDirection * Mathf.Deg2Rad;
                windPer = new Vector2(Mathf.Sin(bearing), Mathf.Cos(bearing)) * phasePerMetre;
                Shader.SetGlobalVector(FloraWindId, new Vector4(direction.x, direction.z, windPer.x, windPer.y));
                Shader.SetGlobalFloat(FloraWindLeanLimitId, MaxWindLean);
            }
            float lean = speed > 0.01f ? speed * WindLeanPerMetrePerSecond : 0f;
            Shader.SetGlobalVector(FloraWindStateId, new Vector4(windPhase, lean, 0f, 0f));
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
                Core.LandDepth.Take(m);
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
            var moist = map.Map.Moisture;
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
                    float keep = b == Biome.Grass ? 1f : b == Biome.Forest ? 0.25f + 0.6f * Mathf.Clamp01(1f - ForestCover(data.seed, mx + data.noiseX, mz + data.noiseZ, moist != null ? moist[Mathf.Clamp(Mathf.RoundToInt((mz - map.Map.origin) / map.Map.cellSize), 0, map.Map.resolution - 1) * map.Map.resolution + Mathf.Clamp(Mathf.RoundToInt((mx - map.Map.origin) / map.Map.cellSize), 0, map.Map.resolution - 1)] : 0.5f)) : 0f;
                    keep *= Mathf.Clamp01(0.55f + 1.6f * Noise2D.Fbm(data.seed + 77, (mx + data.noiseX) / 14f, (mz + data.noiseZ) / 14f, 2));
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
        Vector3 shownPos, shownFwd;   // of the gather that is drawn
        float shownFov;
        int gatherTrees;
        static readonly int WoodsPictureId = Shader.PropertyToID("_WoodsPicture"), WoodsThinId = Shader.PropertyToID("_WoodsThin");

        /// <summary>For the measuring (-voyagePast): how many gathers, ms of all, the most in one frame, how many had to be made in one.</summary>
        internal static (float count, float sum, float longest, float whole) Gathers;

        /// <summary>What is in view (widened by the re-gather turn) at which level of detail, into the draw buffers.
        /// It goes over several frames, the last whole one is drawn meanwhile (#358: 7–12 ms in one frame).</summary>
        void BeginGather(Camera cam, Vector3 cp)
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
            System.Array.Clear(bareCounts, 0, bareCounts.Length);
            MarkInner();
            MarkHills(cp);
            imp?.Begin(cp);
            bushImp?.Begin(cp);
            for (int p = 0; p < 4; p++) side[p] = new Vector4(planes[p].normal.x, planes[p].normal.y, planes[p].normal.z, planes[p].distance);
            atRun = atPatch = atStrip = 0;
            jumpGather++;
            stage = 0;
            strip = Beyond;
            gathering = true;
        }

        int atRun, atPatch, atStrip, stage;
        Strip leaving;
        float shownHalf;   // half the side of the land the window shows, m

        // -voyagePast: trees whose share seen changes by more than a quarter from one gather to the next
        internal static bool CountJumps;
        internal static int Jumps, Compared, Thinned;   // Thinned: of those compared, neither whole nor gone
        float[] jumpSeen; int[] jumpAt; Data jumpFor; int jumpGather;
        void Jump(int q, float seen)
        {
            if (jumpFor != data) { jumpFor = data; jumpSeen = new float[data.items.Length]; jumpAt = new int[data.items.Length]; }
            if (jumpAt[q] == jumpGather - 1)
            {
                Compared++;
                if (seen > 0f && seen < 1f) Thinned++;
                if (Mathf.Abs(seen - jumpSeen[q]) > 0.25f) Jumps++;
            }
            jumpSeen[q] = seen; jumpAt[q] = jumpGather;
        }

        Strip strip;
        bool gathering;

        /// <summary>Goes on with the gather till the time (Stopwatch) is out; true: whole, and drawn from now on.</summary>
        bool GatherOn(long until)
        {
            Vector3 cp = gatherPos;
            Light sunLight = RenderSettings.sun;
            Vector3 toSun = sunLight != null ? -sunLight.transform.forward : Vector3.up;
            float castTo = ShadowEnd + regatherMove;
            bool trees = Core.GameSettings.Trees;
            int drawn = TreesDrawn;
            float far = Mathf.Max(treeLod.z, Mathf.Max(bigRockLod.z, cliffLod.z));
            int cx = data.chunksX;
            int lastChunk = -1;
            Bounds bounds = default;
            float dist = 0f;
            bool visible = false, hidden = false;

            for (; stage == 0 && atRun < data.runs.Count; atRun++)
            {
                if (System.Diagnostics.Stopwatch.GetTimestamp() > until) return false;
                var run = data.runs[atRun];
                int c = run.chunk;
                if (c != lastChunk)
                {
                    lastChunk = c;
                    float minX = data.origin + (c % cx) * ChunkSize + offset.x, minZ = data.origin + (c / cx) * ChunkSize + offset.z;
                    bounds.SetMinMax(new Vector3(minX - 25f, data.chunkMinY[c], minZ - 25f),
                                     new Vector3(minX + ChunkSize + 25f, data.chunkMaxY[c] + FloraMeshes.TreeHeight * 1.3f * Mathf.Max(0f, TreeSize * GiantSize - 1f), minZ + ChunkSize + 25f));
                    dist = Mathf.Sqrt(bounds.SqrDistance(cp));
                    visible = dist <= far && GeometryUtility.TestPlanesAABB(planes, bounds);
                    // a whole square behind a hill; not where its shadows may come out
                    hidden = visible && hills && dist > castTo && HillHides(cp, new Vector3(bounds.center.x, bounds.max.y, bounds.center.z), bounds.extents.x * 1.4143f, regatherMove);
                }
                if (!visible || hidden && run.proto < RockBase) continue;
                if (!trees && run.proto < BushBase) continue;
                Vector3 ld = protos[run.proto].lodDist;
                // #137: a chunk near enough to hold more than one level is sorted plant by plant (was: the whole 400 m
                // chunk at the level of its nearest corner — thousands of full trees 400 m away, and a chunk blinking over)
                bool plant = imp != null && impSlice[run.proto] >= 0;
                float spare = regatherMove, impFrom = plant ? FarFrom + FarHalf + spare : float.MaxValue;   // the camera may move so far before the next gather
                if (dist < Mathf.Min(ld.z, impFrom * Reach))
                {
                    float l1 = ld.y;
                    int sl = plant ? impSlice[run.proto] : -1;
                    var pictures = Pictures(run.proto);
                    var items = data.items;
                    Bounds box = protos[run.proto].lods[0].bounds;
                    float boxR = box.extents.magnitude * 1.1f + MaxWindLean * WindFlex(run.proto) * Mathf.Max(0f, box.max.y);
                    float boxY = box.center.y;
                    for (int q = run.start, e = run.start + run.count; q < e; q++)
                    {
                        var it = items[q];
                        if (it.share > drawn) continue;
                        float dx = it.x + offset.x - cp.x, dy = it.y - cp.y, dz = it.z + offset.z - cp.z;
                        float d = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (plant)
                        {
                            // #333: in a dissolve both levels are drawn, the shader shares the pixels between them
                            // a tree twice as big changes twice as far: as many pixels on the screen (the shaders: FloraFade)
                            // #333 (the user): deep in the wood no bush and no trunk is drawn past InnerFrom
                            bool deep = inner[q] && d > InnerFrom * (1f + 0.25f * Hash01(it.id, 334));
                            if (deep && run.proto >= BushBase) continue;
                            float size = it.scale * SizeOf(it.id, run.proto), farBy = Mathf.Clamp(size, 1f, Reach), midBy = Mathf.Clamp(size, 1f, MidReach);
                            float de = d / farBy, dm = d / midBy, spareFar = spare / farBy, spareMid = spare / midBy;   // #355: the spare in the plant's own units: metres × its size sent 32–52 m of meshes already gone
                            // #333: plant by plant against the view (a 400 m chunk with one corner in it was drawn whole)
                            var mid = new Vector3(it.x + offset.x, it.y + boxY * size, it.z + offset.z);
                            float r = boxR * size;
                            if (d < castTo && InView(mid, r, toSun * (3f * r / Mathf.Max(toSun.y, 0.15f))))
                                pictures.AddShadow(it.x + offset.x, it.y, it.z + offset.z, size, it.yaw, sl);
                            if (!InView(mid, r, Vector3.zero) || BehindHill(mid.x, mid.y + r, mid.z, cp)) continue;
                            // the plant's own place in the bands (the shaders: FloraFade): a level all dissolved is not sent at
                            // all, its vertices were paid for nothing. By the hash's wrap a rounding could differ: the whole band
                            float h = Mathf.Repeat((it.x + offset.x) * 0.1370f + (it.z + offset.z) * 0.0713f + SceneZero.LevelPhase, 1f);
                            bool sure = h > 0.01f && h < 0.99f;
                            float inAt = sure ? h * 0.85f : 0f, outAt = sure ? h * 0.85f + 0.15f : 1f;
                            float midAt = (run.proto < BushBase ? MidFrom : BushMidFrom) - MidHalf, farAt = FarFrom - FarHalf;
                            if (de >= farAt + 2f * FarHalf * inAt - spareFar && d < ld.z && FarKeep(it.id, d, it.x + offset.x, it.z + offset.z, run.proto, it.ridge, Grown(it.x + offset.x, it.z + offset.z), out float seen)) pictures.Add(it.x + offset.x, it.y, it.z + offset.z, it.scale * SizeOf(it.id, run.proto), it.yaw, sl, seen);
                            bool one = protos[run.proto].single;
                            if (!one && dm < midAt + 2f * MidHalf * outAt + spareMid) Push(run.proto * 3, q, deep);
                            if ((one || dm >= midAt + 2f * MidHalf * inAt - spareMid) && de < farAt + 2f * FarHalf * outAt + spareFar) Push(run.proto * 3 + 1, q, deep);
                            continue;
                        }
                        // #355: a stone in the wood; a stone or a coral under ≈ 3 px
                        bool stone = run.proto >= RockBase && run.proto < CliffBase;
                        if (stone && inner[q] || (stone || run.proto >= ReefBase) && d > StoneSeen * it.scale) continue;
                        int lv = d < ld.x ? 0 : d < l1 ? 1 : d < ld.z ? 2 : -1;
                        if (lv < 0) continue;
                        Push(run.proto * 3 + lv, q);
                    }
                    continue;
                }
                if (imp != null && impSlice[run.proto] >= 0)
                {
                    // M19.14: near meshes (levels 0 and 1) up to the impostor distance, then one quad a plant
                    if (dist >= impFrom * Reach)
                    {
                        if (dist >= ld.z) continue;
                        int sl = impSlice[run.proto];
                        var items = data.items;
                        bool bush = run.proto >= BushBase && dist > InnerFrom * 1.25f;
                        float tall = protos[run.proto].lods[0].bounds.max.y * 1.05f;
                        // the greatest share of them kept anywhere in the square: those after it in their order are gone
                        float nearX = Mathf.Max(0f, Mathf.Abs(cp.x - bounds.center.x) - bounds.extents.x), nearZ = Mathf.Max(0f, Mathf.Abs(cp.z - bounds.center.z) - bounds.extents.z);
                        float flat = Mathf.Max(1f, Mathf.Sqrt(nearX * nearX + nearZ * nearZ)), most = 1f;
                        if (run.proto >= BushBase) most = Mathf.Clamp01((BushFar - flat) / (BushFar - BushFadeFrom));
                        else
                        {
                            nearX = Mathf.Max(0f, Mathf.Abs(gatherFocus.x - bounds.center.x) - bounds.extents.x); nearZ = Mathf.Max(0f, Mathf.Abs(gatherFocus.y - bounds.center.z) - bounds.extents.z);
                            float left = Mathf.Clamp01((WoodsFrom - Mathf.Sqrt(nearX * nearX + nearZ * nearZ)) / (WoodsFrom - WoodsFull));
                            byte ridge = 0;
                            if (left > 0f && left < 1f) for (int q = run.start; q < run.start + run.count && ridge < 255; q++) if (items[q].ridge > ridge) ridge = items[q].ridge;
                            most = Mathf.Min(1f, Mathf.Max(ThinMin, ThinFrom / flat)) * Left(left, ridge);
                        }
                        if (most <= 0f) continue;
                        bool count = CountJumps && run.proto < BushBase;
                        int e = data.byDice && !count ? KeptEnd(items, run.start, run.count, 1.25f * most + 1e-4f) : run.start + run.count;
                        for (int q = run.start; q < e; q++)
                        {
                            var it = items[q];
                            if (it.share > drawn || bush && inner[q]) continue;
                            float dx = it.x + offset.x - cp.x, dz = it.z + offset.z - cp.z;
                            bool kept = FarKeep(it.id, Mathf.Sqrt(dx * dx + dz * dz), it.x + offset.x, it.z + offset.z, run.proto, it.ridge, Grown(it.x + offset.x, it.z + offset.z), out float seen);
                            if (count) Jump(q, kept ? seen : 0f);
                            if (!kept) continue;
                            float size = it.scale * SizeOf(it.id, run.proto);
                            if (BehindHill(it.x + offset.x, it.y + tall * size, it.z + offset.z, cp)) continue;
                            Pictures(run.proto).Add(it.x + offset.x, it.y, it.z + offset.z, size, it.yaw, sl, seen);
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
            if (stage == 0) stage = 1;
            for (; stage == 1 && atStrip < 2; atStrip++, atPatch = 0)
            {
                // second: those that stood where the window has come (Grow), going as its own come up
                var strip = atStrip == 0 ? this.strip : newFrom > 0f && leaving != this.strip ? leaving : null;
                if (imp == null || strip == null || !trees) continue;
                float side = data.chunksX * ChunkSize * 0.5f, midX = data.origin + side + offset.x, midZ = data.origin + side + offset.z;
                for (; stage == 1 && atPatch < strip.patches.Length; atPatch++)
                {
                    if ((atPatch & 7) == 0 && System.Diagnostics.Stopwatch.GetTimestamp() > until) return false;
                    var patch = strip.patches[atPatch];
                    float offX = patch.x - gatherFocus.x, offZ = patch.z - gatherFocus.y;
                    if (atStrip == 1 && Mathf.Max(Mathf.Abs(patch.x - midX), Mathf.Abs(patch.z - midZ)) > side + Strip.Round) continue;
                    float left = Mathf.Clamp01((WoodsFrom - Mathf.Sqrt(offX * offX + offZ * offZ) + Strip.Round) / (WoodsFrom - WoodsFull));
                    if (left <= 0f) continue;
                    bool any = true;
                    var mid = new Vector3(patch.x, patch.y, patch.z);
                    for (int p = 0; p < 4 && any; p++) any = planes[p].GetDistanceToPoint(mid) > -patch.round;
                    if (!any) continue;
                    float most = 1.25f * Left(left, patch.ridge);   // FarKeep: a dice over it is gone in the whole patch
                for (int q = patch.start; q < patch.start + patch.count; q++)
                {
                    ref var it = ref strip.trees[q];
                    if (KeepDice(it.id) > most) break;   // the rest of the patch have greater ones
                    if (it.share > drawn) continue;
                    float stands = 1f;
                    if (atStrip == 1)
                    {
                        if (Mathf.Max(Mathf.Abs(it.x - midX), Mathf.Abs(it.z - midZ)) > shownHalf) continue;   // the present strip has it
                        stands = 1f - Grown(it.x, it.z);
                    }
                    float dx = it.x - cp.x, dy = it.y - cp.y, dz = it.z - cp.z, d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 > treeLod.z * treeLod.z) continue;
                    var at = new Vector3(it.x, it.y + 6f, it.z);
                    bool seen = true;
                    for (int p = 0; p < 4 && seen; p++) seen = planes[p].GetDistanceToPoint(at) > -15f;
                    // set into the ground by its bare trunk: they stand apart, and from afar a trunk is thinner than a pixel —
                    // the crown was left floating in the sky. Thinned without growing: no closed canopy to keep here
                    if (seen && FarKeep(it.id, Mathf.Sqrt(d2), it.x, it.z, it.proto, it.ridge, stands, out float seenFar))
                        imp.Add(it.x, it.y - BeyondSunk * protos[it.proto].lods[0].bounds.max.y * it.scale * SizeOf(it.id, it.proto), it.z, it.scale * SizeOf(it.id, it.proto), it.yaw, impSlice[it.proto], seenFar);
                }
                }
            }
            if (stage == 1)
            {
                stage = 2;
                imp?.Sort();
                bushImp?.Sort();
                if (System.Diagnostics.Stopwatch.GetTimestamp() > until) return false;
            }
            imp?.Upload();
            bushImp?.Upload();
            (buffers, shownBuffers) = (shownBuffers, buffers);
            (counts, shownCounts) = (shownCounts, counts);
            (bareBuffers, shownBare) = (shownBare, bareBuffers);
            (bareCounts, shownBareCounts) = (shownBareCounts, bareCounts);
            gatheredFor = data;
            shownPos = gatherPos; shownFwd = gatherFwd; shownFov = gatherFov;
            gathering = false;
            strip = null;
            return true;
        }

        /// <summary>Of plants in the order of their dice: the first whose dice is not under this.</summary>
        static int KeptEnd(Instance[] items, int start, int count, float dice)
        {
            int low = start, high = start + count;
            if (dice >= 1f) return high;
            while (low < high)
            {
                int middle = (low + high) >> 1;
                if (KeepDice(items[middle].id) < dice) low = middle + 1; else high = middle;
            }
            return low;
        }

        // ---- #333 (the user): the trees behind a hill ----
        const int Azimuths = 720, MaxRings = 128;
        const float HillFrom = 100f, HillTo = 8000f, RingStep = 16f;
        /// <summary>For each direction round a place and each ring outwards: the highest slope (rise per m) at which the land up
        /// to that ring still hides what lies behind it, from anywhere within HillSpare of the place.</summary>
        sealed class Horizon
        {
            public Vector3 at;
            public Data data;
            public readonly float[] slope = new float[Azimuths * MaxRings];
            public readonly int[] ringOf = new int[(int)(HillTo / RingStep) + 2];   // by distance / RingStep: the last ring well before it; −1: none
            readonly float[] raw = new float[Azimuths];

            // ≈ 70 ms (Mono): on a worker, on the main thread it was a hitch every 20 m of flight (measured, 2026-12-25)
            public void Make(MapGen.MapData map, Vector3 cp, Vector3 offset)
            {
                // the land is taken lower, farther and narrower by the camera's way. The rocks' own relief may lie lower than
                // the map's heights: 8 m more
                float move = HillSpare, eye = cp.y + move + 8f;
                int ring = 0, slot = 0;
                for (float r = HillFrom; r < HillTo && ring < MaxRings; ring++)
                {
                    while (slot < ringOf.Length && slot * RingStep < r + move + 10f) ringOf[slot++] = ring - 1;
                    for (int a = 0; a < Azimuths; a++)
                    {
                        float w = (a + 0.5f) * (2f * Mathf.PI / Azimuths);
                        float up = map.Sample(cp.x - offset.x + Mathf.Cos(w) * r, cp.z - offset.z + Mathf.Sin(w) * r) - eye;
                        raw[a] = up / (up > 0f ? r + move : Mathf.Max(20f, r - move));
                    }
                    int wide = Mathf.CeilToInt(Mathf.Atan(move / r) * (Azimuths / (2f * Mathf.PI))) + 1;
                    int row = ring * Azimuths;
                    for (int a = 0; a < Azimuths; a++)
                    {
                        float low = raw[a];
                        for (int k = 1; k <= wide; k++)
                            low = Mathf.Min(low, Mathf.Min(raw[(a + k) % Azimuths], raw[(a - k + Azimuths) % Azimuths]));
                        slope[row + a] = ring > 0 ? Mathf.Max(low, slope[row + a - Azimuths]) : low;
                    }
                    r += Mathf.Max(RingStep, r * 0.04f);
                }
                while (slot < ringOf.Length) ringOf[slot++] = ring - 1;
            }
        }

        // a gather stands for regatherMove more of the camera's way, and the horizon may be one gather old
        const float HillSpare = 45f;
        Horizon horizon, spareHorizon;
        System.Threading.Tasks.Task<Horizon> horizonTask;
        bool hills;

        /// <summary>Takes the horizon the worker has made and asks for the next. Too far from where it was made, or none yet:
        /// this gather hides nothing.</summary>
        void MarkHills(Vector3 cp)
        {
            var map = IslandMap.Instance != null ? IslandMap.Instance.Map : null;
            hills = false;
            if (horizonTask != null && horizonTask.IsCompleted)
            {
                if (horizonTask.Status == System.Threading.Tasks.TaskStatus.RanToCompletion) 
                {
                    spareHorizon = horizon;
                    horizon = horizonTask.Result;
                    if (horizon.data == hidingFor) horizon.data = data;
                }
                else Debug.LogException(horizonTask.Exception);
                horizonTask = null;
            }
            if (map == null || map.height == null || map.ice != null || !Mathf.Approximately(map.origin, data.origin)) return;
            float off = horizon != null && horizon.data == data ? (cp - horizon.at).magnitude : float.MaxValue;
            hills = off <= HillSpare - regatherMove;
            if (off < 1f || horizonTask != null) return;
            var next = spareHorizon ?? new Horizon();
            spareHorizon = null;
            next.at = cp; next.data = data;
            Vector3 shift = offset;
            horizonTask = System.Threading.Tasks.Task.Run(() => { next.Make(map, cp, shift); return next; });
        }

        /// <summary>The top of a plant (world) lies under the line over the land before it.</summary>
        bool BehindHill(float x, float top, float z, Vector3 cp)
        {
            if (!hills) return false;
            float dx = x - cp.x, dz = z - cp.z, d = Mathf.Sqrt(dx * dx + dz * dz);
            int ring = horizon.ringOf[Mathf.Min(horizon.ringOf.Length - 1, (int)(d / RingStep))];
            if (ring < 0) return false;
            float w = Mathf.Atan2(dz, dx);
            if (w < 0f) w += 2f * Mathf.PI;
            int a = Mathf.Min(Azimuths - 1, (int)(w * (Azimuths / (2f * Mathf.PI))));
            return (top - cp.y) / d < horizon.slope[ring * Azimuths + a];
        }

        /// <summary>#371: another horizon has another mark.</summary>
        internal int HillsMark => horizon != null && horizon.data == data ? horizon.GetHashCode() ^ horizon.at.GetHashCode() : 0;

        /// <summary>#371: a square of rock, <paramref name="half"/> m round <paramref name="top"/> (world), lies under the line over the
        /// land before it, for a camera within <paramref name="spare"/> m of <paramref name="cp"/>.</summary>
        internal bool HillHides(Vector3 cp, Vector3 top, float half, float spare)
        {
            if (horizon == null || horizon.data != data || (cp - horizon.at).magnitude > HillSpare - spare) return false;
            float dx = top.x - cp.x, dz = top.z - cp.z, d = Mathf.Sqrt(dx * dx + dz * dz), near = d - half - spare;
            if (near < HillFrom) return false;
            int ring = horizon.ringOf[Mathf.Min(horizon.ringOf.Length - 1, (int)(near / RingStep))];
            if (ring < 0) return false;
            float up = top.y - cp.y + spare, slope = up / (up > 0f ? near : d + half + spare);
            const float Turn = Azimuths / (2f * Mathf.PI);
            float middle = Mathf.Atan2(dz, dx) * Turn, wide = Mathf.Asin(Mathf.Min(1f, (half + spare) / d)) * Turn;
            for (int a = Mathf.FloorToInt(middle - wide); a <= Mathf.FloorToInt(middle + wide); a++)
                if (slope >= horizon.slope[ring * Azimuths + ((a % Azimuths) + Azimuths) % Azimuths]) return false;
            return true;
        }

        // ---- #333: deep in the wood ----
        Matrix4x4[][] bareBuffers;   // trees drawn without their trunks, as buffers
        int[] bareCounts;
        Matrix4x4[][] shownBuffers, shownBare;   // drawn: the last whole gather; the others are being filled
        int[] shownCounts, shownBareCounts;
        bool[] inner = System.Array.Empty<bool>();
        Data innerData;
        int innerTrees;
        /// <summary>#333: from here, m, the bushes and the trunks deep in the wood are not drawn (a large number: all are).</summary>
        const float InnerFrom = 100f;
        /// <summary>#355: a stone is drawn to this many of its sizes, ≈ 3 px across.</summary>
        const float StoneSeen = 600f;

        /// <summary>Which plants stand deep in the wood: closed crowns 16 m off on all eight sides, and higher than the plant's
        /// trunk (a bush: than all of it). A palm over the wood, a giant, the lower edge of a slope keep theirs.</summary>
        void MarkInner()
        {
            bool trees = Core.GameSettings.Trees;
            int density = Core.GameSettings.TreeDensity, drawn = TreesDrawn;
            if (innerData == data && innerTrees == density) return;
            innerData = data; innerTrees = density;
            var time = System.Diagnostics.Stopwatch.StartNew();
            inner = Inner(data, Tops(), trees, drawn, out int hidden);
            Debug.Log($"[Flora] deep in the wood: {hidden} of {data.palms + data.trees + data.bushes} plants, {time.ElapsedMilliseconds} ms");
        }

        /// <summary>The plants' heights by prototype, m.</summary>
        float[] Tops()
        {
            var high = new float[ProtoCount];
            for (int p = 0; p < RockBase; p++) high[p] = protos[p].lods[0].bounds.max.y;
            return high;
        }

        static bool[] Inner(Data data, float[] high, bool trees, int drawn, out int hidden)
        {
            const float Cell = 8f, Closed = 0.9f;
            const int Off = 2;
            var items = data.items;
            int n = Mathf.CeilToInt(data.chunksX * ChunkSize / Cell) + 1;
            hidden = 0;
            var area = new float[n * n]; var top = new float[n * n];
            int At(in Instance it)
            {
                int x = (int)((it.x - data.origin) / Cell), z = (int)((it.z - data.origin) / Cell);
                return x < 0 || z < 0 || x >= n || z >= n ? -1 : z * n + x;
            }
            for (int q = 0; q < items.Length; q++)
            {
                ref var it = ref items[q];
                int at;
                if (!trees || it.proto >= BushBase || it.share > drawn || (at = At(it)) < 0) continue;
                float s = it.scale * SizeOf(it.id, it.proto), r = CrownRadius(it.proto) * s, a = Mathf.PI * r * r;
                area[at] += a; top[at] += a * (it.y + high[it.proto] * s);
            }
            // over 3 × 3 cells: the mean height of the crowns' tops where they are closed, else nothing
            var roof = new float[n * n];
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    float a = 0f, t = 0f;
                    if (x > 0 && z > 0 && x < n - 1 && z < n - 1)
                        for (int k = -1; k <= 1; k++)
                            for (int i = -1; i <= 1; i++) { int c = (z + k) * n + x + i; a += area[c]; t += top[c]; }
                    roof[z * n + x] = a > Closed * 9f * Cell * Cell ? t / a : float.MinValue;
                }
            var inner = new bool[items.Length];
            for (int q = 0; q < items.Length; q++)
            {
                ref var it = ref items[q];
                inner[q] = false;
                int at;
                if (it.proto >= CliffBase || (at = At(it)) < 0) continue;
                int x = at % n, z = at / n;
                if (x < Off || z < Off || x >= n - Off || z >= n - Off) continue;
                float needs = it.y + high[it.proto] * it.scale * SizeOf(it.id, it.proto) * (it.proto >= BushBase ? 1f : 0.5f);
                // #355 (the user: a stone in the wood is not seen): none under closed crowns, near or far
                if (it.proto >= RockBase) { inner[q] = roof[at] > it.y + it.scale; if (inner[q]) hidden++; continue; }
                bool deep = roof[at] > needs;
                for (int k = -Off; k <= Off && deep; k += Off)
                    for (int i = -Off; i <= Off && deep; i += Off) deep = roof[(z + k) * n + x + i] > needs;
                inner[q] = deep;
                if (deep) hidden++;
            }
            return inner;
        }

        readonly Vector4[] side = new Vector4[4];
        /// <summary>#333: a ball, drawn out against <paramref name="sweep"/> (its shadow falls that way), touches the widened view.</summary>
        bool InView(Vector3 at, float r, Vector3 sweep)
        {
            for (int p = 0; p < 4; p++)
            {
                Vector4 s = side[p];
                float d = s.x * at.x + s.y * at.y + s.z * at.z + s.w;
                float end = d - (s.x * sweep.x + s.y * sweep.y + s.z * sweep.z);
                if (d < -r && end < -r) return false;
            }
            return true;
        }


        /// <summary>One plant into a draw list.</summary>
        void Push(int bi, int q, bool bare = false)
        {
            if (bare) { Push(bareBuffers, bareCounts, bi, q); return; }
            Push(buffers, counts, bi, q);
        }
        void Push(Matrix4x4[][] buffers, int[] counts, int bi, int q)
        {
            int c0 = counts[bi];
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

        /// <summary>Trees past the terrain's edge, scene coordinates (FarIslands); null: none.</summary>
        internal static Strip Beyond;

        /// <summary>#358: those trees by squares of the land and, in each, by their dice (FarKeep): a gather takes from a square only as many
        /// as its distance leaves. The strip is 4 km wide, 115 000 trees by an island: one by one they were for a few thousand.</summary>
        internal sealed class Strip
        {
            const float Side = 256f;
            internal const float Round = 182f;   // half its diagonal
            public struct Patch { public byte ridge; public int start, count; public float x, y, z, round; }
            public readonly Instance[] trees;
            public readonly Patch[] patches;

            /// <param name="middle">the scene's zero in the world: the squares are the world's</param>
            public Strip(System.Collections.Generic.List<Instance> list, Vector2 middle)
            {
                trees = list.ToArray();
                var keys = new long[trees.Length];
                long Square(in Instance t) => ((long)Mathf.FloorToInt((t.x + middle.x) / Side) + 1000000L) * 4000000L + Mathf.FloorToInt((t.z + middle.y) / Side) + 1000000L;
                for (int i = 0; i < keys.Length; i++) keys[i] = Square(trees[i]) * 65536L + (long)(KeepDice(trees[i].id) * 65535f);
                System.Array.Sort(keys, trees);
                var found = new System.Collections.Generic.List<Patch>();
                for (int i = 0, to; i < keys.Length; i = to)
                {
                    long square = keys[i] / 65536L;
                    float low = float.MaxValue, high = float.MinValue;
                    byte ridge = 0;
                    for (to = i; to < keys.Length && keys[to] / 65536L == square; to++) { low = Mathf.Min(low, trees[to].y); high = Mathf.Max(high, trees[to].y); if (trees[to].ridge > ridge) ridge = trees[to].ridge; }
                    float half = (high - low) * 0.5f + 20f;
                    found.Add(new Patch
                    {
                        ridge = ridge, start = i, count = to - i, x = (Mathf.Floor((trees[i].x + middle.x) / Side) + 0.5f) * Side - middle.x, y = (low + high) * 0.5f,
                        z = (Mathf.Floor((trees[i].z + middle.y) / Side) + 0.5f) * Side - middle.y, round = Mathf.Sqrt(Round * Round + half * half),
                    });
                }
                patches = found.ToArray();
            }

            public void Move(Vector3 by)
            {
                for (int i = 0; i < trees.Length; i++) { trees[i].x += by.x; trees[i].z += by.z; }
                for (int i = 0; i < patches.Length; i++) { patches[i].x += by.x; patches[i].z += by.z; }
            }
        }

        /// <summary>The share of the trees left, by how near their end is (1…0): quickly fewer at first, on a ridge late.</summary>
        static float Left(float left, byte ridge) => ridge == 0 ? left * left : Mathf.Lerp(left * left, Mathf.Sqrt(left), ridge * (1f / 255f));

        /// <summary>0…1, the order the far trees go in (FarKeep).</summary>
        static float KeepDice(uint id) => (KeepHash(id) & 0xFFFF) * (1f / 65536f);
        static uint KeepHash(uint id) { uint h = id * 2654435761u; h ^= h >> 15; h *= 2246822519u; return h ^ h >> 13; }

        /// <summary>Can a tree so far past the terrain's edge ever be seen? The ship does not come nearer to the edge than ShipToEdge.</summary>
        internal static bool EverSeen(uint id, float past, byte ridge)
        {
            const float ShipToEdge = 3000f;
            float left = Mathf.Clamp01((WoodsFrom - past - ShipToEdge) / (WoodsFrom - WoodsFull));
            return KeepDice(id) <= 1.25f * Left(left, ridge);
        }

        const float BeyondSunk = 0.4f;   // of the height

        /// <summary>#347 (the user: the wood came up by squares): the first trees stand from WoodsFrom, m from the ship, more and more of them nearer, all
        /// by WoodsFull. The woods' picture lies under them (IslandGround.hlsl, WoodsPictured) and goes only under the full
        /// wood, over the next PictureGoes metres.</summary>
        internal static float WoodsFrom = 8000f, WoodsFull = 4000f;   // #358, the user, 2026-12-29: quickly fewer at first (FarKeep: a square), over the woods' picture with its grain
        const float PictureGoes = 500f;
        static readonly int WoodsFarId = Shader.PropertyToID("_WoodsFar"), WoodsSwapId = Shader.PropertyToID("_WoodsSwap");

        /// <summary>#358, one rule for the trees and the branches in their place (FarBranches; FloraImpostor.shader has the same): by the distance
        /// from the ship the woods change patch by patch — a patch's trees go as its branch comes. x, z: the scene's less SceneZero.Total.</summary>
        internal static float SwapDice(float x, float z)
        {
            const float Patch = 24f;
            uint h = (uint)Mathf.FloorToInt(x / Patch) * 2654435761u ^ (uint)Mathf.FloorToInt(z / Patch) * 2246822519u;
            h ^= h >> 15; h *= 2246822519u; h ^= h >> 13;
            return (h & 0xFFFF) / 65536f;
        }
        /// <summary>How whole a patch's trees are where so great a share of the patches (0…1) still has them; the branch has the rest.</summary>
        static float SwapTrees(float share, float dice) => Mathf.Clamp01((1.25f * share - dice) * 4f);

        /// <summary>#295, distance thinning: a tree beyond <see cref="ThinFrom"/> is kept with the share ThinFrom / distance (down
        /// to <see cref="ThinMin"/>); bushes go by <see cref="BushFar"/>. Which plant stays is fixed by its id: no flicker.
        /// #333 (the user: "as if they grow out of the ground"): nothing changes its size with distance any more — the plant
        /// next to go dissolves where it stands (seen: 1 whole … 0 gone), over a quarter of the share.</summary>
        bool FarKeep(uint index, float dist, float x, float z, int proto, byte ridge, float grown, out float seen)
        {
            seen = 1f;
            uint h = KeepHash(index);
            bool bush = proto >= BushBase;
            if (dist <= (bush ? BushFadeFrom : ThinFrom)) return true;
            float keep;
            if (bush) keep = Mathf.Clamp01((BushFar - dist) / (BushFar - BushFadeFrom));
            else
            {
                float off = Mathf.Sqrt((x - gatherFocus.x) * (x - gatherFocus.x) + (z - gatherFocus.y) * (z - gatherFocus.y));   // from the ship
                keep = Mathf.Max(ThinMin, ThinFrom / dist);
                if (off >= WoodsFrom) return false;
                if (off > WoodsFull)
                {
                    float left = (WoodsFrom - off) / (WoodsFrom - WoodsFull);   // WoodsFromAbove.hlsl (WoodsGone) has the same
                    keep *= Left(left, ridge);
                }
            }
            if (bush) grown = 1f;
            if (keep >= 1f && grown >= 1f) return true;
            if (keep < 1f) seen = Mathf.Clamp01((1.25f * keep - (h & 0xFFFF) * (1f / 65536f)) * 4f);
            // the wave over the new land shows the wood as thick as it is so far off, in an order of its own: the two are not one change
            if (grown < 1f) seen = Mathf.Min(seen, Mathf.Clamp01((1.25f * grown - (h >> 16) * (1f / 65536f)) * 4f));
            return seen > 0f;
        }
        /// <summary>#295: thinning of far tree impostors starts here, m; at 3 × this distance a third is left (the count
        /// before the forest was made 3 × denser).</summary>
        public const float ThinFrom = 1200f, ThinMin = 0.75f;   // #333: was 600 and 1 / 3, with the kept ones grown; the trees are 1.6 × larger now
        /// <summary>#333: a third of the DENSE forest is the least left afar: a sparser one (density 1, 2) is thinned less.</summary>
        /// <summary>#333: bushes go one by one from the first distance to the second, m (all at once at 800 before).</summary>
        const float BushFadeFrom = 500f, BushFar = 1600f;

        /// <summary>PerfSweep: the flora (meshes, impostors) or its shadows left out, to measure what they cost.</summary>
        public static bool SweepHidden, SweepImpostorsHidden, SweepNoShadows;
        /// <summary>#336, the land's bench: no plants, no picture of them; with SweepRocks the stones and cliffs alone.</summary>
        public static bool SweepBareLand, SweepRocks;
        /// <summary>#351: a tree bigger than 1 becomes a picture so many times farther at most (giants are ≈ 2.6; it was 2);
        /// the lighter mesh — MidReach times.</summary>
        const float Reach = 2.6f, MidReach = 2f;
        static readonly int ReachId = Shader.PropertyToID("_FloraReach");
        /// <summary>#351, PerfSweep: the shadows of the plants or of the stones alone left out.</summary>
        public static bool SweepNoPlantShadows, SweepNoStoneShadows;
        /// <summary>PerfSweep: what is drawn now, for perf.log.</summary>
        public string Describe()
        {
            if (protos == null) return "not built";
            var sb = new System.Text.StringBuilder(imp != null ? "trees " + imp.Describe() + "; bushes " + bushImp.Describe() : "no impostors");
            for (int kind = 0; kind < 3; kind++)
                for (int l = 0; l < 3; l++)
                {
                    int n = 0; long verts = 0;
                    for (int p = kind == 0 ? 0 : kind == 1 ? BushBase : RockBase, e = kind == 0 ? BushBase : kind == 1 ? RockBase : ProtoCount; p < e; p++)
                    {
                        int c = shownCounts[p * 3 + l] + shownBareCounts[p * 3 + l];
                        n += c; verts += (long)c * protos[p].lods[l].vertexCount;
                    }
                    if (n > 0) sb.Append($"; {(kind == 0 ? "trees" : kind == 1 ? "bushes" : "stones")} level {l}: {n}, {verts / 1000}k vertices");
                }
            return sb.ToString();
        }

        /// <summary>#351, PerfSweep: parts of the flora left out one by one.</summary>
        [System.Flags] public enum Part { None = 0, NearTrees = 1, MidTrees = 2, Bushes = 4, Stones = 8, Grass = 16 }
        public static Part SweepParts;
        static Part PartOf(int proto, int lod) => proto >= RockBase ? Part.Stones : proto >= BushBase ? Part.Bushes : lod == 0 ? Part.NearTrees : Part.MidTrees;

        /// <summary>#351, PerfSweep: a pass (its LightMode) of the plants' meshes or of the impostors on or off.</summary>
        public void SweepPass(string pass, bool ofImpostors, bool on)
        {
            if (ofImpostors) { imp?.SweepPass(pass, on); bushImp?.SweepPass(pass, on); return; }
            if (protos == null) return;
            for (int p = 0; p < RockBase; p++)
            {
                foreach (var m in protos[p].mats) if (m != null) m.SetShaderPassEnabled(pass, on);
            }
        }

        void Draw()
        {
            if (SweepHidden) return;
            if (!SweepImpostorsHidden && !SweepBareLand) { imp?.Draw(gameObject.layer); bushImp?.Draw(gameObject.layer); }
            if (shadowLods > 0 && !SweepNoShadows && !SweepNoPlantShadows && !SweepBareLand) { imp?.DrawShadows(gameObject.layer); bushImp?.DrawShadows(gameObject.layer); }
            for (int p = SweepBareLand ? RockBase : 0; p < ProtoCount; p++)
                for (int l = 0; l < 3; l++)
                {
                    int n = shownCounts[p * 3 + l], bare = shownBareCounts[p * 3 + l];
                    if (n == 0 && bare == 0 || (SweepParts & PartOf(p, l)) != 0) continue;
                    var mesh = protos[p].lods[l];
                    for (int s = 0; s < mesh.subMeshCount; s++)
                    {
                        var r = rp[(p * 2 + s) * 3 + l];
                        if (r.material == null) continue;
                        if (SweepNoShadows || SweepNoStoneShadows && p >= RockBase || imp != null && impSlice[p] >= 0 || p < RockBase && l == 1 && ShadowEnd < MidFrom - MidHalf) r.shadowCastingMode = ShadowCastingMode.Off;
                        for (int start = 0; start < n; start += 1023)
                            Graphics.RenderMeshInstanced(r, mesh, s, shownBuffers[p * 3 + l], Mathf.Min(1023, n - start), start);
                        if (s == 0 && mesh.subMeshCount > 1) continue;   // the trunk
                        for (int start = 0; start < bare; start += 1023)
                            Graphics.RenderMeshInstanced(r, mesh, s, shownBare[p * 3 + l], Mathf.Min(1023, bare - start), start);
                    }
                }
        }
    }
}
