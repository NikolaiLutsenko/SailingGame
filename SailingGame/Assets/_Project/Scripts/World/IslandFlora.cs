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
        public Vector3 treeLod = new Vector3(300f, 1200f, 4500f);
        public Vector3 bushLod = new Vector3(150f, 400f, 800f);
        public Vector3 smallRockLod = new Vector3(150f, 500f, 1200f);
        public Vector3 bigRockLod = new Vector3(400f, 1600f, 6000f);
        public Vector3 cliffLod = new Vector3(260f, 1000f, 6000f);
        [Tooltip("Plants beyond this distance, m, are impostors (one quad each, FloraImpostors, M19.14); the last mesh level " +
                 "is no longer drawn")]
        public float treeImpostorFrom = 700f;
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
        public const int PalmBase = 0, TreeBase = PalmBase + Variants, BushBase = TreeBase + Variants;
        /// <summary>Rocks: base + (shape · 2 + big) · RockKinds + kind.</summary>
        public const int RockBase = BushBase + Variants;
        /// <summary>Cliff masses (FloraMeshes.Cliff): base + shape · RockKinds + kind; each kind has its own meshes.</summary>
        public const int CliffBase = RockBase + RockShapes * 2 * RockKinds;
        /// <summary>Ground under palms on the sand and dry fronds lying round them (M19.15).</summary>
        public const int GroundBase = CliffBase + FloraMeshes.CliffShapes * RockKinds;
        public const int FrondBase = GroundBase + FloraMeshes.GroundPatchVariants;
        public const int ProtoCount = FrondBase + FloraMeshes.DryFrondVariants;
        public const float ChunkSize = 400f;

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
            public int palms, trees, bushes, rocks, palmGrounds;
        }

        // ------------------------------------------------------------------ scatter (worker thread: no Unity API)

        /// <summary>Settings copied on the main thread for the worker.</summary>
        public struct Settings
        {
            public float tree, bush, rock;
        }

        public Settings Capture() => new Settings { tree = treeDensity, bush = bushDensity, rock = rockDensity };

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
        /// River courses (MECHANICS.md M19.11 / M19.13), 0…1 per map cell: the area draining through a cell (D8, lowest
        /// neighbour), from 25 cells, fully from 200, blurred ±1 cell. IslandMap darkens the forest floor there, the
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
            var area = new float[n];
            if (order.Count > 0)
            {
                order.Sort((p, q) => h[q].CompareTo(h[p]));   // highest first
                int[] off = { -1, 1, -res, res, -res - 1, -res + 1, res - 1, res + 1 };
                float[] offD = { 1f, 1f, 1f, 1f, 1.414f, 1.414f, 1.414f, 1.414f };
                foreach (int k in order) area[k] += 1f;
                foreach (int k in order)
                {
                    int best = -1; float bestS = 0f;
                    for (int o = 0; o < 8; o++)
                    {
                        float sl = (h[k] - h[k + off[o]]) / offD[o];
                        if (sl > bestS) { bestS = sl; best = k + off[o]; }
                    }
                    if (best >= 0 && h[best] > 0f) area[best] += area[k];
                }
            }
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
            return sc;
        }

        /// <summary>Places the plants and rocks of a map (deterministic from its seed).</summary>
        public static Data Scatter(MapData m, Settings s, byte[] rockKind, TerrainDetail detail = null, float[] scree = null, float[] channel = null)
        {
            int res = m.resolution;
            float cell = m.cellSize;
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

            var list = new List<Instance>(64 * 1024);
            ulong seed = MapHash.Hash((ulong)(uint)m.seed, 0xF10A);
            ulong sClump = MapHash.Hash(seed, 1);
            ulong sGrove = MapHash.Hash(seed, 2);   // M19.18: palm groves on the beaches
            var d = new Data();

            for (int j = 1; j < res - 1; j++)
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

                    Vector2 Put(int proto, float scale, float sink, float tilt)
                    {
                        float x = x0 + rng.Range(-0.5f, 0.5f) * cell, z = z0 + rng.Range(-0.5f, 0.5f) * cell;
                        float y = detail != null ? detail.Height(x, z) : m.Sample(x, z);
                        list.Add(new Instance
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
                        list.Add(new Instance { proto = (ushort)proto, x = px, y = y + lift, z = pz, yaw = yaw, tiltX = tx, tiltZ = tz, scale = scale });
                    }
                    // M19.15 (the user: a palm on the sand "is just on yellow — the eye catches on it; put some texture under
                    // it, not the same one"): a patch of litter, dark earth and roots under it, and 0–3 dry fronds round it
                    void PalmGround(Vector2 at, float palmScale)
                    {
                        d.palmGrounds++;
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
                    bool palmy = shore < 140f || hk < 14f;   // palms by the sea and on the lowlands
                    void Tree(float chance)
                    {
                        if (!rng.Chance(chance * s.tree) || slope > 1.45f) return;   // v11: 1.1 → 1.45 with the forest up the steeper mountains   // 2026-12-09 (late night): was 0.9 — forest up the ≈ 40° valley sides
                        bool palm = rng.Chance(palmy ? 0.75f : 0.1f);
                        if (palm)
                        {
                            float ps = Spread(ref rng, 0.6f, 1.5f);
                            var at = Put(PalmBase + rng.Range(0, Variants), ps, 0.4f, 0f);
                            d.palms++;
                            if (SandShare(at.x, at.y) > 0.25f) PalmGround(at, ps);
                        }
                        else { Put(TreeBase + rng.Range(0, Variants), Spread(ref rng, 0.55f, 1.7f), 0.5f, 3f); d.trees++; }
                    }
                    void Bush(float chance)
                    {
                        if (!rng.Chance(chance * s.bush) || slope > 1.5f) return;   // v11: was 1.2
                        Put(BushBase + rng.Range(0, Variants), Spread(ref rng, 0.45f, 2f), 0.2f, 6f);
                        d.bushes++;
                    }
                    void Rock(float chance, bool big, float minS, float maxS, float sinkShare)
                    {
                        if (!rng.Chance(chance * s.rock)) return;
                        float sc = rng.Range(minS, maxS);
                        Put(RockProto(rng.Range(0, RockShapes), big, kind), sc, sc * sinkShare, 25f);
                        d.rocks++;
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
                            list.Add(new Instance
                            {
                                proto = (ushort)RockProto(shape, sc > 2.5f, BeachRockKind), x = x, y = y - sc * rng.Range(0.2f, 0.45f), z = z,
                                yaw = rng.Range(0f, 360f), tiltX = rng.Range(-tilt, tilt), tiltZ = rng.Range(-tilt, tilt), scale = sc,
                            });
                            d.rocks++;
                        }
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
                        {
                            int rr = Mathf.CeilToInt((sc + 25f) / cell);
                            for (int dj = -rr; dj <= rr; dj++)
                                for (int di = -rr; di <= rr; di++)
                                {
                                    int ii = i + di, jj = j + dj;
                                    if (ii < 0 || jj < 0 || ii >= res || jj >= res || di * di + dj * dj > rr * rr) continue;
                                    if ((Biome)m.biome[jj * res + ii] == Biome.Sand) return;
                                }
                        }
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
                        list.Add(new Instance
                        {
                            proto = (ushort)CliffProto(shape, kind), x = x, y = y - sc * rng.Range(0.25f, 0.45f), z = z, yaw = yaw,
                            tiltX = -rng.Range(0f, 12f), tiltZ = rng.Range(-6f, 6f), scale = sc,
                        });
                        d.rocks++;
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
                            list.Add(new Instance
                            {
                                proto = (ushort)(BushBase + rng.Range(0, Variants)), x = x, y = y - 0.2f, z = z, yaw = rng.Range(0f, 360f),
                                tiltX = rng.Range(-6f, 6f), tiltZ = rng.Range(-6f, 6f), scale = Spread(ref rng, 0.45f, 1.6f),
                            });
                            d.bushes++;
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
                            Tree(0.8f * (0.55f + 0.6f * clump)); Tree(0.45f * (0.55f + 0.6f * clump));
                            Tree(0.55f * (0.4f + 0.6f * clump) + 0.6f * chan); Tree(0.5f * chan);
                            Bush(0.45f); Bush(0.35f * clump + 0.4f * chan); Bush(0.3f); Bush(0.2f * clump);
                            if (slope > 0.5f) Rock(0.05f, false, 1.2f, 3.5f, 0.35f);
                            if (screeHere > 0.05f) { Rock(0.3f * screeHere, false, 0.8f, 3f, 0.3f); Rock(0.25f * screeHere, false, 0.5f, 1.6f, 0.3f); }
                            break;
                        case Biome.Grass:
                            Tree(0.12f * clump + (shore < 80f ? 0.15f : 0f));
                            Bush(0.25f + 0.35f * clump); Bush(0.15f * clump); Bush(0.2f + 0.3f * chan);
                            Tree(0.4f * chan);
                            Rock(0.03f, false, 0.8f, 2.5f, 0.35f);
                            if (screeHere > 0.05f) { Rock(0.35f * screeHere, false, 0.8f, 3f, 0.3f); Rock(0.3f * screeHere, false, 0.5f, 1.6f, 0.3f); }
                            break;
                        case Biome.Sand:
                            // palms on the back of the beach (the references: a fringe of palms over white sand)
                            // M19.18 (the user: the palms on the sand "look the same everywhere — a density with noise"):
                            // groves ≈ 60–150 m (sharp threshold of a slow noise) with tight clumps ≈ 25 m inside, bare
                            // stretches between, the odd lone palm; thicker toward the back of the beach
                            if (hk > 0.6f && shore > 12f)
                            {
                                float grove = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((Noise2D.Fbm(sGrove, x0 / 110f, z0 / 110f, 2) + 0.05f) / 0.35f));
                                float tight = 0.35f + 0.65f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((Noise2D.Fbm(sGrove + 1, x0 / 25f, z0 / 25f, 2) + 0.15f) / 0.4f));
                                float back = Mathf.Clamp01((shore - 12f) / 30f);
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
                            break;
                        default:
                            // brown stones in the surf off any shore, just under the water (2026-12-09)
                            if (hk > -1.8f && toLand[k] * cell < 45f) StoneGroup(0.025f, 1.8f);
                            // in the sea: stacks and boulders off rocky shores (the references: rocks in the surf)
                            if (hk > -4f && toLand[k] * cell < 90f && nearHigh[k] > 35f && (b == Biome.SeabedRock || rng.Chance(0.25f)))
                            {
                                Rock(0.07f, false, 1.5f, 5f, 0.3f);
                                // stacks and reefs of broken rock off the cliffs
                                Cliff(0.012f, 4f, 11f, kind == RockRelief.Basalt ? 2 : kind == RockRelief.Sandstone ? 1 : (rng.Chance(0.5f) ? 2 : 0));
                            }
                            break;
                    }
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
        }

        FloraImpostors imp;
        int[] impSlice;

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
            imp?.Begin();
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
                            imp.Add(it.x + offset.x, it.y, it.z + offset.z, it.scale, it.yaw, sl);
                        }
                        continue;
                    }
                    ld.y = Mathf.Max(ld.y, from);   // level 1 reaches the impostors: level 2 is never drawn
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
            imp?.Upload();
        }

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
