using System.Collections.Generic;
using System.Threading.Tasks;
using SailingGame.MapGen;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>#371: a tile of the islands' rock as a mesh of flat faces: <see cref="RockSkin"/>.</summary>
    public sealed class Rock
    {
        public byte kind, level;
        public int x, z;           // the piece's number in the world (on a battle's map: from its middle): a quarter of the level's tile, as big as the finer level's tile
        public float size;         // its side, m
        public Vector3[] tops;     // from its corner: the piece in squares, xz the middle, y the highest there
        public float square;       // their side, m
        /// <summary>As the mesh keeps it, 20 bytes: the place from the piece's corner; the way to the coarser level's skin, of 32 m; how open the place is.</summary>
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct Corner { public Vector3 at; public short x, y, z, open; }
        public const float Way = 32f;
        public Corner[] v;
        public Vector3 low, high;  // round it, wherever its corners are on that way
        public ushort[] tris;
    }

    /// <summary>
    /// #371. The rock of the land (the generator's Rock and Cliff cells) under one faceted skin, made with the map: the rock's own
    /// big form (limestone: calm planes, basalt: upright blocks, sandstone: beds), the relief of scanned cliffs pressed onto it, then
    /// simplified to big flat faces. Three levels, each made on a grid of its own: the two coarse ones of the whole map with
    /// the map, the fine one by tiles round the camera. The colour is the same scans'
    /// (RockSkin.shader, the same patches as <see cref="Scan"/>). Looks only: ships and balls meet the ground.
    /// Scans: Poly Haven coastal_cliff_01, coastal_cliff_02, rock_face_03 (CC0).
    /// </summary>
    public sealed class RockSkin
    {
        /// <summary>All the forms' size × (the user, 2026-12-29: bigger, for fewer triangles).</summary>
        const float Scale = 1.3f;
        const float Over = 32f * Scale, Under = 1.5f;
        public const int Levels = 3;
        // the skin's grid by the level, m, and the cells of a tile: each tile holds four of the finer level's
        static readonly float[] Steps = { 4.5f, 9f, 13.5f };
        static readonly int[] Sides = { 96, 96, 128 };

        // by the rock: 0 limestone, 1 basalt, 2 sandstone
        static readonly float[] Deep = { 0.35f, 1.1f, 0.3f };       // the scans' relief ×
        static readonly float[] Roll = { 11f, 80f, 3f };            // how the scans' beds lie, degrees
        // Merge: how far off a face may lie, m² (a sum over the faces it takes in), by the rock and the level
        static readonly double[,] Flat = { { 68.0, 500.0, 3000.0 }, { 20.0, 300.0, 2000.0 }, { 68.0, 500.0, 3000.0 } };
        static readonly Color[] Tint = { new Color(0.125f, 0.122f, 0.115f), new Color(0.082f, 0.084f, 0.092f), new Color(0.29f, 0.195f, 0.12f) };   // linear

        public static byte[] Relief;   // RockScanRelief.bytes: 512 × 256

        readonly MapData map;
        readonly float[] heights;
        readonly ushort[] packed;   // or these, IslandMap.Pack
        readonly int samples;
        // where the map lies in the world: its middle, its corner; the first point of the skin's grid and the first tile in it.
        // All forms are counted from the world, so the career's next window has the same rocks
        readonly double midX, midZ, cornerX, cornerZ;
        readonly int gridX, gridZ, tileX, tileZ;
        readonly float minH, span;
        readonly ulong seed;
        readonly byte[] kinds;   // by the map's cells: the rock's kind, 255: no rock
        readonly int level, Cells, across, parts;
        readonly float Step;
        // by Step: the ground; 1 the sea, 2 a small hollow under its level
        float[] land;
        byte[] water;

        RockSkin(MapData map, byte[] rockKind, float[] heights, ushort[] packed, float minH, float span, int level)
        {
            this.map = map; this.heights = heights; this.packed = packed; this.minH = minH; this.span = span;
            samples = Mathf.RoundToInt(Mathf.Sqrt(heights != null ? heights.Length : packed.Length));
            this.level = level; Step = Steps[level]; Cells = Sides[level];
            seed = MapHash.Hash((ulong)(uint)map.seed, 0x371UL);
            (midX, midZ) = Middle(map);
            cornerX = midX + map.origin; cornerZ = midZ + map.origin;
            gridX = (int)System.Math.Ceiling(cornerX / Step); gridZ = (int)System.Math.Ceiling(cornerZ / Step);
            across = Mathf.FloorToInt(map.size / Step);
            tileX = (int)System.Math.Floor(cornerX / TileSize) - 1; tileZ = (int)System.Math.Floor(cornerZ / TileSize) - 1;
            parts = across / Cells + 4;
            kinds = new byte[map.biome.Length];
            Prepare(rockKind);
        }

        /// <summary>The map's middle in the career's world, m; a battle's map is a world of its own.</summary>
        public static (double x, double z) Middle(MapData map) => !map.world ? (0.0, 0.0)
            : (System.Math.Round(map.noiseX / (double)map.cellSize) * map.cellSize, System.Math.Round(map.noiseZ / (double)map.cellSize) * map.cellSize);

        /// <summary>A place all is counted from in small numbers, and where it lies in the map's arrays: whole steps and the rest.</summary>
        readonly struct Frame
        {
            public readonly double x, z;   // in the world
            public readonly int hi, hk, ci, ck;
            public readonly float hx, hz, cx, cz, toHeights, toCells;
            public Frame(RockSkin of, double x, double z)
            {
                this.x = x; this.z = z;
                double side = (of.map.resolution - 1) * (double)of.map.cellSize, h = (of.samples - 1) / side, c = 1.0 / of.map.cellSize;
                toHeights = (float)h; toCells = (float)c;
                Split((x - of.cornerX) * h, out hi, out hx); Split((z - of.cornerZ) * h, out hk, out hz);
                Split((x - of.cornerX) * c, out ci, out cx); Split((z - of.cornerZ) * c, out ck, out cz);
            }
            // rounded, so that it is the same to the last bit from every window
            static void Split(double at, out int whole, out float rest) { at = System.Math.Round(at * 65536.0) / 65536.0; whole = (int)System.Math.Floor(at); rest = (float)(at - whole); }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Load()
        {
            if (Core.Looks.Off) return;
            var file = Resources.Load<TextAsset>("RockScan/RockScanRelief");
            if (file != null) Relief = file.bytes; else Debug.LogWarning("[RockSkin] no RockScanRelief: the rocks stay as the ground has them");
        }

        /// <summary>Any thread: the whole map's rock, but the fine level.</summary>
        public static Rock[] Make(MapData map, byte[] rockKind, float[,] heights, float minH, float span)
        {
            if (Relief == null) return null;
            if (map.world) Forget(map);
            var flat = new float[heights.Length];   // Mono reads a row of one array much quicker than [,] (#356)
            System.Buffer.BlockCopy(heights, 0, flat, 0, flat.Length * sizeof(float));
            var all = new List<Rock>();
            List<Rock> last = null;   // the coarsest first: the finer one goes over into it
            for (int level = Levels - 1; level > 0; level--) all.AddRange(last = new RockSkin(map, rockKind, flat, null, minH, span, level) { coarser = ByPlace(last) }.Everything());
            return all.ToArray();
        }

        /// <summary>Any thread: what makes the fine level's tiles.</summary>
        public static RockSkin Fine(MapData map, byte[] rockKind, ushort[] heights, float minH, float span, Rock[] rocks) =>
            Relief == null ? null : new RockSkin(map, rockKind, null, heights, minH, span, 0) { coarser = ByPlace(System.Array.FindAll(rocks, r => r.level == 1)) };

        // the career: the tiles no edge of a window touches, for the next windows
        static readonly System.Collections.Concurrent.ConcurrentDictionary<(ulong world, int level, int kind, int x, int z), List<Rock>> kept =
            new System.Collections.Concurrent.ConcurrentDictionary<(ulong, int, int, int, int), List<Rock>>();

        static void Forget(MapData map)
        {
            var (x, z) = Middle(map);
            ulong world = MapHash.Hash((ulong)(uint)map.seed, 0x371UL);
            foreach (var key in kept.Keys)
            {
                double size = (double)Steps[key.level] * Sides[key.level];
                if (key.world != world || System.Math.Abs((key.x + 0.5) * size - x) > map.size || System.Math.Abs((key.z + 0.5) * size - z) > map.size) kept.TryRemove(key, out _);
            }
        }

        /// <summary>The window read from its file: its tiles are good for the next ones too.</summary>
        public static void Keep(MapData map, Rock[] rocks)
        {
            if (rocks == null || !map.world) return;
            Forget(map);
            ulong world = MapHash.Hash((ulong)(uint)map.seed, 0x371UL);
            var tiles = new Dictionary<(ulong, int, int, int, int), List<Rock>>();
            foreach (var r in rocks)
            {
                if (!Whole(map, r.level, r.x >> 1, r.z >> 1)) continue;
                var key = (world, (int)r.level, (int)r.kind, r.x >> 1, r.z >> 1);
                if (!tiles.TryGetValue(key, out var list)) tiles[key] = list = new List<Rock>();
                list.Add(r);
            }
            foreach (var t in tiles) kept.TryAdd(t.Key, t.Value);
        }

        /// <summary>All a tile is made of lies in the window, and none of it by the edge, where the land sinks.</summary>
        static bool Whole(MapData map, int level, int x, int z)
        {
            double size = (double)Steps[level] * Sides[level], reach = size * 0.5 + 165.0 * Scale + 20.0 * Steps[level], most = map.size * 0.5 - 12.0 * map.cellSize;
            var (mx, mz) = Middle(map);
            return x * size - reach - mx > -most && (x + 1) * size + reach - mx < most && z * size - reach - mz > -most && (z + 1) * size + reach - mz < most;
        }

        // the coarser level's pieces: each as big as a tile here and at the same numbers
        Dictionary<(int, int, int), List<Rock>> coarser;

        static Dictionary<(int, int, int), List<Rock>> ByPlace(IEnumerable<Rock> rocks)
        {
            if (rocks == null) return null;
            var all = new Dictionary<(int, int, int), List<Rock>>();
            foreach (var r in rocks) { if (!all.TryGetValue((r.kind, r.x, r.z), out var list)) all[(r.kind, r.x, r.z)] = list = new List<Rock>(); list.Add(r); }
            return all;
        }

        /// <summary>For every corner the nearest place on the coarser skin that looks its way: far off the finer skin slides onto it (the
        /// shader), and one takes the other's place unseen. With none near it sinks into the ground.</summary>
        Vector3[] Onto(in Frame f0, Vector3[] v, List<int> tris, int kind, int x, int z)
        {
            var to = (Vector3[])v.Clone();
            if (coarser == null) return to;
            var n = new Vector3[v.Length];
            for (int t = 0; t < tris.Count; t += 3)
            {
                Vector3 c = Vector3.Cross(v[tris[t + 1]] - v[tris[t]], v[tris[t + 2]] - v[tris[t]]);
                for (int e = 0; e < 3; e++) n[tris[t + e]] += c;
            }
            float cell = 2.5f * Step, reach = 0.8661f * cell;
            int Of(float a) => Mathf.FloorToInt(a / cell);
            var faces = new List<(Vector3 a, Vector3 b, Vector3 c, Vector3 n)>();
            var cells = new Dictionary<(int, int, int), List<int>>();
            for (int q = 0; q < 9; q++)
            {
                if (!coarser.TryGetValue((kind, x + q % 3 - 1, z + q / 3 - 1), out var rocks)) continue;
                var from = new Vector3((q % 3 - 1) * TileSize, 0f, (q / 3 - 1) * TileSize);
                foreach (var rock in rocks)
                    for (int t = 0; t < rock.tris.Length; t += 3)
                    {
                        Vector3 a = from + rock.v[rock.tris[t]].at, b = from + rock.v[rock.tris[t + 1]].at, c = from + rock.v[rock.tris[t + 2]].at, face = Vector3.Cross(b - a, c - a).normalized;
                        Vector3 low = Vector3.Min(a, Vector3.Min(b, c)), high = Vector3.Max(a, Vector3.Max(b, c));
                        for (int k = Of(low.z); k <= Of(high.z); k++)
                            for (int j = Of(low.y); j <= Of(high.y); j++)
                                for (int i = Of(low.x); i <= Of(high.x); i++)
                                {
                                    if (Mathf.Abs(Vector3.Dot(new Vector3(i + 0.5f, j + 0.5f, k + 0.5f) * cell - a, face)) > reach) continue;
                                    if (!cells.TryGetValue((i, j, k), out var list)) cells[(i, j, k)] = list = new List<int>();
                                    list.Add(faces.Count);
                                }
                        faces.Add((a, b, c, face));
                    }
            }
            for (int o = 0; o < v.Length; o++)
            {
                if (n[o] == default) continue;
                Vector3 p = v[o];
                int ci = Of(p.x), cj = Of(p.y), ck = Of(p.z);
                float best = 1e9f;
                for (int ring = 1; ring <= 2 && best > 1e8f; ring++)
                    for (int k = -ring; k <= ring; k++)
                        for (int j = -ring; j <= ring; j++)
                            for (int i = -ring; i <= ring; i++)
                            {
                                if (!cells.TryGetValue((ci + i, cj + j, ck + k), out var list)) continue;
                                foreach (int f in list)
                                {
                                    var face = faces[f];
                                    float off = Vector3.Dot(p - face.a, face.n);
                                    if (off * off >= best || Vector3.Dot(face.n, n[o]) <= 0f) continue;
                                    Vector3 at = Nearest(p, face.a, face.b, face.c);
                                    float way = (at - p).sqrMagnitude;
                                    if (way < best) { best = way; to[o] = at; }
                                }
                            }
                if (best > 1e8f) to[o] = new Vector3(p.x, Mathf.Min(p.y, Ground(f0, p.x, p.z) - 3f), p.z);
            }
            return to;
        }

        /// <summary>The nearest place of a triangle (Ericson, Real-Time Collision Detection, 5.1.5).</summary>
        static Vector3 Nearest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a, bp = p - b, cp = p - c;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap), d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp), d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d1 <= 0f && d2 <= 0f) return a;
            if (d3 >= 0f && d4 <= d3) return b;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));
            if (d6 >= 0f && d5 <= d6) return c;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));
            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return b + (c - b) * ((d4 - d3) / (d4 - d3 + d5 - d6));
            float all = 1f / (va + vb + vc);
            return a + ab * (vb * all) + ac * (vc * all);
        }

        // ------------------------------------------------------------------ the shape (worker)

        float Ground(in Frame f, float x, float z)
        {
            int n = samples;
            float fx = x * f.toHeights + f.hx, fz = z * f.toHeights + f.hz;
            int i = (int)fx, j = (int)fz;
            if (fx < i) i--;
            if (fz < j) j--;
            double tx = fx - i, tz = fz - j;
            i += f.hi; j += f.hk;
            if (i < 0) { i = 0; tx = 0.0; } else if (i > n - 2) { i = n - 2; tx = 1.0; }
            if (j < 0) { j = 0; tz = 0.0; } else if (j > n - 2) { j = n - 2; tz = 1.0; }
            int o = j * n + i;
            if (packed != null)
                return (float)(minH + span / IslandMap.FineMax * ((packed[o] * (1.0 - tx) + packed[o + 1] * tx) * (1.0 - tz) + (packed[o + n] * (1.0 - tx) + packed[o + n + 1] * tx) * tz));
            return (float)(minH + span * ((heights[o] * (1.0 - tx) + heights[o + 1] * tx) * (1.0 - tz) + (heights[o + n] * (1.0 - tx) + heights[o + n + 1] * tx) * tz));
        }

        Vector3 Normal(in Frame f, float x, float z, float r) =>
            new Vector3(Ground(f, x - r, z) - Ground(f, x + r, z), 2f * r, Ground(f, x, z - r) - Ground(f, x, z + r)).normalized;

        /// <summary>1 where the generator has rock, 0 off it: its weight texture's own bilinear share.</summary>
        float Rock(in Frame f, float x, float z, int kind)
        {
            int res = map.resolution;
            float fx = x * f.toCells + f.cx, fz = z * f.toCells + f.cz;
            int i = Mathf.FloorToInt(fx), j = Mathf.FloorToInt(fz);
            float tx = fx - i, tz = fz - j;
            i = Mathf.Clamp(i + f.ci, 0, res - 2); j = Mathf.Clamp(j + f.ck, 0, res - 2);
            float At(int k) => kinds[k] == kind ? 1f : 0f;
            int o = j * res + i;
            float share = (At(o) * (1f - tx) + At(o + 1) * tx) * (1f - tz) + (At(o + res) * (1f - tx) + At(o + res + 1) * tx) * tz;
            // the foot of a wall: its cells are sand or sea by the map's 16 m grid, its steep ground is rock to the eye
            if (share < 0.6f)
            {
                float next = 0f;
                for (int b = -1; b <= 2; b++) for (int a = -1; a <= 2; a++) next = Mathf.Max(next, At(Mathf.Clamp(j + b, 0, res - 1) * res + Mathf.Clamp(i + a, 0, res - 1)));
                if (next <= 0f) return 0f;   // no rock near at all
                float steep = 1f / Mathf.Max(0.05f, Normal(f, x, z, 5f).y);   // 1.41 at 45°, 2 at 60°
                share = Mathf.Max(share, 0.6f * next * Mathf.Clamp01((steep - 1.45f) / 0.35f));
            }
            return Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((share - 0.25f) / 0.35f));
        }

        /// <summary>The user's drawing (2026-12-28): not a round slope but steep walls, sharp edges and almost flat tops, step
        /// over step. The rock is upright blocks standing close to each other; each has one flat top, set by the ground at its
        /// uphill side, and flat walls half-way to its neighbours.</summary>
        sealed class Blocks
        {
            const float Size = 27f * Scale, Jitter = 0.38f, Tilt = 0.1f;
            struct Block { public Vector2 at, tilt; public float top, even; public Wall[] walls; }
            struct Wall { public Vector2 n; public float d, back, foot; }
            readonly Block[] blocks;
            readonly int n;
            readonly float x0, z0;

            /// <summary>The blocks stand by the map, not by the part that asks.</summary>
            public Blocks(ulong seed, double fromX, double fromZ, float x0, float z0, float side, System.Func<float, float, float> ground, System.Func<float, float, float> inner)
            {
                int i0 = (int)System.Math.Floor((fromX + x0) / Size) - 3, k0 = (int)System.Math.Floor((fromZ + z0) / Size) - 3;
                this.x0 = (float)(i0 * (double)Size - fromX); this.z0 = (float)(k0 * (double)Size - fromZ);
                n = Mathf.CeilToInt(side / Size) + 7;
                blocks = new Block[n * n];
                for (int k = 0; k < n; k++)
                    for (int i = 0; i < n; i++)
                    {
                        ulong id = MapHash.Hash(seed, (ulong)(uint)(k + k0) << 32 | (uint)(i + i0));
                        var rng = new MapRandom(id);
                        rng.Range(0f, 1f);
                        var c = new Vector2(this.x0 + (i + 0.5f + rng.Range(-Jitter, Jitter)) * Size, this.z0 + (k + 0.5f + rng.Range(-Jitter, Jitter)) * Size);
                        const float r = 9f * Scale;
                        var slope = new Vector2(ground(c.x + r, c.y) - ground(c.x - r, c.y), ground(c.x, c.y + r) - ground(c.x, c.y - r)) / (2f * r);
                        float here = ground(c.x, c.y), own = inner(c.x, c.y), high = here;
                        for (int q = 0; q < 16; q++)
                        {
                            float a = q * Mathf.PI / 4f, far = (q < 8 ? 6f : 12f) * Scale;
                            high = Mathf.Max(high, ground(c.x + Mathf.Cos(a) * far, c.y + Mathf.Sin(a) * far));
                        }
                        high = Mathf.Lerp(here, high, 0.85f) + rng.Range(0f, 4f * Scale);
                        var flat = Vector2.ClampMagnitude(slope * 0.2f, 0.25f) + new Vector2(rng.Range(-Tilt, Tilt), rng.Range(-Tilt, Tilt));
                        blocks[k * n + i] = new Block { at = c, top = Mathf.Lerp(here, high, own), tilt = Vector2.Lerp(slope, flat, own) };
                    }
                var list = new List<Wall>();
                for (int k = 2; k < n - 2; k++)
                    for (int i = 2; i < n - 2; i++)
                    {
                        ref var a = ref blocks[k * n + i];
                        list.Clear();
                        for (int q = 0; q < 25; q++)
                        {
                            if (q == 12) continue;
                            ref var b = ref blocks[(k + q / 5 - 2) * n + i + q % 5 - 2];
                            Vector2 to = (b.at - a.at).normalized;
                            list.Add(new Wall { n = to, d = Vector2.Dot((a.at + b.at) * 0.5f, to), back = Mathf.Clamp((a.top - b.top) * 0.02f, -0.14f, 0.14f), foot = Mathf.Min(a.top, b.top) });
                        }
                        a.walls = list.ToArray();
                        a.even = 1f / Mathf.Sqrt(1f + a.tilt.sqrMagnitude);
                    }
            }

            /// <summary>The blocks near a column, without those that stay further than <paramref name="near"/> m.</summary>
            public sealed class Column { public int count; public readonly int[] block = new int[25], from = new int[26]; public int walls; public readonly float[] at = new float[600], back = new float[600], foot = new float[600]; }

            public void Take(Column c, float x, float z, float near)
            {
                int ci = Mathf.Clamp(Mathf.FloorToInt((x - x0) / Size), 4, n - 5), ck = Mathf.Clamp(Mathf.FloorToInt((z - z0) / Size), 4, n - 5);
                c.count = c.walls = 0;
                for (int k = ck - 2; k <= ck + 2; k++)
                    for (int i = ci - 2; i <= ci + 2; i++)
                    {
                        var walls = blocks[k * n + i].walls;
                        if (walls == null) continue;
                        float least = -1e9f;
                        int first = c.walls;
                        for (int w = 0; w < walls.Length && least <= near; w++)
                        {
                            float at = x * walls[w].n.x + z * walls[w].n.y - walls[w].d, play = Mathf.Abs(walls[w].back) * 25f;
                            least = Mathf.Max(least, at - play);
                            c.at[c.walls] = at; c.back[c.walls] = walls[w].back; c.foot[c.walls++] = walls[w].foot;
                        }
                        if (least > near) { c.walls = first; continue; }
                        // the walls another one is always over
                        int left = first;
                        for (int w = first; w < c.walls; w++)
                            if (c.at[w] + Mathf.Abs(c.back[w]) * 25f >= least) { c.at[left] = c.at[w]; c.back[left] = c.back[w]; c.foot[left++] = c.foot[w]; }
                        c.walls = left;
                        c.block[c.count] = k * n + i; c.from[c.count++] = first; c.from[c.count] = left;
                    }
            }

            /// <summary>Metres to the nearest block, minus inside; <paramref name="far"/> with none near.</summary>
            public float To(Column c, float x, float y, float z, float far)
            {
                float best = far;
                for (int q = 0; q < c.count; q++)
                {
                    ref var b = ref blocks[c.block[q]];
                    float d = (y - b.top - (x - b.at.x) * b.tilt.x - (z - b.at.y) * b.tilt.y) * b.even;
                    for (int w = c.from[q]; w < c.from[q + 1] && d < best; w++)
                    {
                        float up = y - c.foot[w];
                        d = Mathf.Max(d, c.at[w] + c.back[w] * (up < -25f ? -25f : up > 25f ? 25f : up));
                    }
                    if (d < best) best = d;
                }
                return best;
            }
        }

        static float Of(ulong h, int bit) => (h >> bit & 0xFFF) / 4095f;

        /// <summary>Limestone (the user, 2026-12-29: "the faces tend to certain angles between them, long down the slope and
        /// narrow across; less depth, sharper corners"): slabs that run down the wall, all leaning one way. Each has a wide face
        /// turned 20° and a narrow one square to it, so the corners are the same everywhere; across, the slabs break off short.
        /// How far the rock stands out of the hill's planes here, m. <paramref name="side"/>: the wall's direction, in eighths.</summary>
        static float Slabs(Vector3 p, int side, ulong seed)
        {
            // from afar one lean and one width all over read as a pattern (the user): each part of the hill has its own
            ulong part = Part(p, 150f, seed + 61UL);
            float a = side * Mathf.PI / 4f, lean = 0.28f + 0.36f * Of(part, 6), scale = 0.75f + 0.65f * Of(part, 18), much = 0.8f + 0.35f * Of(part, 30);
            // along the wall, leaning: the slabs' long edges go down it off the steepest way
            var along = new Vector3(-Mathf.Sin(a), lean, Mathf.Cos(a)).normalized;
            var down = new Vector3(lean * Mathf.Sin(a), 1f, -lean * Mathf.Cos(a)).normalized;
            float u = Vector3.Dot(p, along), v = Vector3.Dot(p, down);
            u += 1.5f * Mathf.Sin(v / 45f) + side * 31f + 97f * Of(part, 42);
            // two sizes: great steps, and on them slabs
            float Row(float every, float least, ulong salt, float length, float shift)
            {
                // the slabs' edges: a row of points, each moved by its own measure, some left out
                int k = Mathf.FloorToInt(u / every);
                ulong At(int n) => MapHash.Hash(seed + salt, (ulong)(uint)n);
                float Edge(int n) => (n + 0.9f * (Of(At(n), 12) - 0.5f)) * every;
                bool Out(int n) => Of(At(n), 30) < 0.16f;
                if (u < Edge(k)) k--; else if (u >= Edge(k + 1)) k++;
                int first = k, last = k + 1;
                for (int n = 0; n < 1 && Out(first); n++) first--;
                for (int n = 0; n < 1 && Out(last); n++) last++;
                float from = Edge(first), wide = Mathf.Max(least, Edge(last) - from), at = Mathf.Clamp(u - from, 0f, wide);
                const float Turn = 0.364f;   // tan 20°
                float saw = Mathf.Min(Mathf.Min(at * Turn, (wide - at) / Turn), 11f);
                ulong own = MapHash.Hash(seed + salt + 1UL, (ulong)(uint)first);
                int piece = Mathf.FloorToInt(v / (length * (0.5f + 1.3f * Of(own, 34))) + Of(own, 8));
                ulong h = MapHash.Hash(own, (ulong)(uint)piece);
                return saw * (0.8f + 0.3f * Of(h, 40)) + shift * Of(h, 24);
            }
            return 1.5f + much * (Row(38f * scale, 14f, 21UL, 80f, 6f) * 0.85f + Row(17f * scale, 9f, 41UL, 38f, 3.5f) * 0.8f);
        }

        /// <summary>The hill in big parts of about <paramref name="size"/> m with uneven borders: the number of the one here.</summary>
        static ulong Part(Vector3 p, float size, ulong seed)
        {
            p += new Vector3(Mathf.Sin(p.y / 41f + p.z / 59f), Mathf.Sin(p.x / 47f), Mathf.Sin(p.x / 53f + p.y / 61f)) * 12f;
            int bx = Mathf.FloorToInt(p.x / size), by = Mathf.FloorToInt(p.y / size), bz = Mathf.FloorToInt(p.z / size);
            double best = 1e9, tx = p.x / size - bx, ty = p.y / size - by, tz = p.z / size - bz;
            ulong own = 0;
            for (int q = 0; q < 27; q++)
            {
                int o = Nearby[q], dx = o % 3 - 1, dy = o / 3 % 3 - 1, dz = o / 9 - 1;
                // the points of a cell are none nearer than its side
                double gx = dx == 0 ? 0.0 : dx < 0 ? tx : 1.0 - tx, gy = dy == 0 ? 0.0 : dy < 0 ? ty : 1.0 - ty, gz = dz == 0 ? 0.0 : dz < 0 ? tz : 1.0 - tz;
                if (gx * gx + gy * gy + gz * gz >= best) continue;
                ulong h = MapHash.Hash(seed, (ulong)(uint)((bx + dx) * 73856093 ^ (by + dy) * 83492791 ^ (bz + dz) * 19349663));
                gx = dx + (h >> 4 & 0xFFF) / 4095.0 - tx; gy = dy + (h >> 16 & 0xFFF) / 4095.0 - ty; gz = dz + (h >> 28 & 0xFFF) / 4095.0 - tz;
                double to = gx * gx + gy * gy + gz * gz;
                if (to < best) { best = to; own = h; }
            }
            return MapHash.Hash(own, 7UL);
        }

        // the cells round one, itself first, then by the sides, the edges and the corners they share
        static readonly int[] Nearby = { 13, 12, 14, 10, 16, 4, 22, 9, 11, 15, 17, 1, 7, 19, 25, 3, 5, 21, 23, 0, 2, 6, 8, 18, 20, 24, 26 };

        /// <summary>Sandstone: thick level beds with smooth walls, each out by its own measure, and few upright joints.</summary>
        static float Beds(Vector3 p, ulong seed)
        {
            float u = p.y + 0.07f * p.x + 0.04f * p.z + 2f * Mathf.Sin(p.x / 90f + p.z / 120f);
            // beds of any thickness, 6 … 24 m; from afar equal ones read as a pattern
            int bed = Mathf.FloorToInt(u / 15f);
            float Floor(int n) => (n + 0.65f * (Of(MapHash.Hash(seed + 8UL, (ulong)(uint)n), 20) - 0.5f)) * 15f;
            if (u < Floor(bed)) bed--; else if (u >= Floor(bed + 1)) bed++;
            float much = 0.75f + 0.4f * Of(Part(p, 130f, seed + 67UL), 30);
            ulong h = MapHash.Hash(seed + 9UL, (ulong)(uint)bed);
            // a joint runs through three beds
            int pack = Mathf.FloorToInt(bed / 3f);
            float a = 0.6f * (Of(MapHash.Hash(seed + 11UL, (ulong)(uint)pack), 8) - 0.5f), x = p.x * Mathf.Cos(a) + p.z * Mathf.Sin(a), z = p.z * Mathf.Cos(a) - p.x * Mathf.Sin(a);
            x += 5f * Mathf.Sin(z / 37f); z += 5f * Mathf.Sin(x / 41f);
            ulong g = MapHash.Hash(MapHash.Hash(seed + 13UL, (ulong)(uint)pack), (ulong)(uint)(Mathf.FloorToInt(x / 58f) * 73856093 ^ Mathf.FloorToInt(z / 58f) * 19349663));
            float jx = Mathf.Repeat(x, 58f), jz = Mathf.Repeat(z, 58f), joint = Mathf.Min(Mathf.Min(jx, 58f - jx), Mathf.Min(jz, 58f - jz));
            return 2f + much * (8f * Of(h, 12) + 5f * Of(g, 24) - 4f * Mathf.Clamp01(1f - joint / 3.5f));
        }

        void Prepare(byte[] rockKind)
        {
            int res = map.resolution;
            for (int k = 0; k < kinds.Length; k++)
            {
                kinds[k] = 255;
                if ((Biome)map.biome[k] != Biome.Rock && (Biome)map.biome[k] != Biome.Cliff) continue;
                kinds[k] = 0;
                // the cells of the shore belong to no island and have no rock written: the nearest that has one
                bool found = false;
                for (int r = 0; r <= 6 && !found; r++)
                    for (int b = -r; b <= r && !found; b++)
                        for (int a = -r; a <= r && !found; a++)
                        {
                            if (Mathf.Max(Mathf.Abs(a), Mathf.Abs(b)) != r) continue;
                            int at = Mathf.Clamp(k / res + b, 0, res - 1) * res + Mathf.Clamp(k % res + a, 0, res - 1);
                            if (map.owner == null || map.owner[at] >= 0) { kinds[k] = System.Math.Min(rockKind[at], (byte)2); found = true; }
                        }
            }
            Waters();
            wanted = new bool[3][];
            for (int kind = 0; kind < 3; kind++)
            {
                wanted[kind] = new bool[parts * parts];
                float reach = 2f * map.cellSize / Step + 1f;
                for (int k = 0; k < kinds.Length; k++)
                {
                    if (kinds[k] != kind) continue;
                    float i = (float)((cornerX + k % res * (double)map.cellSize) / Step - (double)tileX * Cells), j = (float)((cornerZ + k / res * (double)map.cellSize) / Step - (double)tileZ * Cells);
                    for (int b = Mathf.Max(0, (int)((j - reach) / Cells)); b <= Mathf.Min(parts - 1, (int)((j + reach) / Cells)); b++)
                        for (int a = Mathf.Max(0, (int)((i - reach) / Cells)); a <= Mathf.Min(parts - 1, (int)((i + reach) / Cells)); a++) wanted[kind][b * parts + a] = true;
                }
            }
        }
        bool[][] wanted;   // by the rock: the tiles that may have it
        readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int, int), System.Lazy<Part3>> made = new System.Collections.Concurrent.ConcurrentDictionary<(int, int, int), System.Lazy<Part3>>();

        List<Rock> Everything()
        {
            var jobs = new List<(int kind, int x, int z)>();
            for (int kind = 0; kind < 3; kind++) for (int k = 0; k < parts * parts; k++) if (wanted[kind][k]) jobs.Add((kind, tileX + k % parts, tileZ + k / parts));
            var done = new List<Rock>[jobs.Count];
            if (map.world) for (int q = 0; q < done.Length; q++) if (Whole(map, level, jobs[q].x, jobs[q].z)) kept.TryGetValue((seed, level, jobs[q].kind, jobs[q].x, jobs[q].z), out done[q]);
            // the parts first, each by one core: a tile waits for four of them
            var needed = new HashSet<(int, int, int)>();
            for (int q = 0; q < jobs.Count; q++) for (int e = 0; e < 4; e++) if (done[q] == null) needed.Add((jobs[q].x + e % 2, jobs[q].z + e / 2, jobs[q].kind));
            var list = new List<(int, int, int)>(needed);
            OneByOne(list.Count, q => PartOf(list[q].Item1, list[q].Item2, list[q].Item3));
            OneByOne(jobs.Count, q =>
            {
                if (done[q] != null) return;
                var (kind, x, z) = jobs[q];
                done[q] = Tile(kind, x, z);
                if (map.world && Whole(map, level, x, z)) kept.TryAdd((seed, level, kind, x, z), done[q]);
            });
            var all = new List<Rock>();
            foreach (var d in done) all.AddRange(d);
            return all;
        }

        /// <summary>A loop on the map's threads whose steps are few and unlike (a part of bare sea, a part of cliffs): each thread
        /// takes the next one when it is free, not a row of them (#356).</summary>
        static void OneByOne(int count, System.Action<int> step)
        {
            if (count > 0) Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, count, 1), MapThreads.Options, range => { for (int q = range.Item1; q < range.Item2; q++) step(q); });
        }

        // the parts' volumes, ≈ 7 MB each: one is taken again when its part is done (new ones were 1.7 GB a window). Not by the
        // thread: one that waits for its own loop may begin another part meanwhile
        readonly System.Collections.Concurrent.ConcurrentBag<float[]> volumes = new System.Collections.Concurrent.ConcurrentBag<float[]>();
        readonly System.Collections.Concurrent.ConcurrentBag<int[]> numbers = new System.Collections.Concurrent.ConcurrentBag<int[]>();

        /// <summary>At least so long, with whatever was in it.</summary>
        static T[] Room<T>(System.Collections.Concurrent.ConcurrentBag<T[]> of, int length) =>
            of.TryTake(out var room) && room.Length >= length ? room : new T[length + length / 4];

        Part3 PartOf(int x, int z, int kind) => made.GetOrAdd((x, z, kind), _ => new System.Lazy<Part3>(() => Skin(x, z, kind))).Value;

        /// <summary>The parts far from any tile wanted now are let go.</summary>
        public void Forget(System.Func<Vector2, bool> far)
        {
            float size = Cells * Step;
            foreach (var key in made.Keys) if (far(new Vector2((float)(key.Item1 * (double)size - midX), (float)(key.Item2 * (double)size - midZ)))) made.TryRemove(key, out _);
        }

        public float TileSize => Cells * Step;

        /// <summary>The ground by the skin's steps, the sea and the small hollows at the walls' feet that lie under its level.</summary>
        void Waters()
        {
            int n = across;
            land = new float[n * n]; water = new byte[n * n];
            Parallel.For(0, n, MapThreads.Options, k => { for (int i = 0; i < n; i += 64)
            {
                var f = new Frame(this, (gridX + i) * (double)Step, (gridZ + k) * (double)Step);
                for (int a = i; a < Mathf.Min(n, i + 64); a++) land[k * n + a] = Ground(f, (a - i) * Step, 0f);
            } });
            var next = new Stack<int>();
            var pool = new List<int>();
            void Fill(int from, byte mark)
            {
                if (water[from] != 0 || land[from] >= 0.5f) return;
                water[from] = mark; next.Push(from);
                while (next.Count > 0)
                {
                    int at = next.Pop(), i = at % n, k = at / n;
                    pool.Add(at);
                    for (int e = 0; e < 4; e++)
                    {
                        int a = i + (e == 0 ? 1 : e == 1 ? -1 : 0), b = k + (e == 2 ? 1 : e == 3 ? -1 : 0), o = b * n + a;
                        if (a < 0 || b < 0 || a >= n || b >= n || water[o] != 0 || land[o] >= 0.5f) continue;
                        water[o] = mark; next.Push(o);
                    }
                }
            }
            for (int q = 0; q < n; q++) { Fill(q, 1); Fill((n - 1) * n + q, 1); Fill(q * n, 1); Fill(q * n + n - 1, 1); }
            for (int at = 0; at < land.Length; at++)
            {
                pool.Clear();
                Fill(at, 2);
                if (pool.Count * Step * Step > 740f) foreach (int o in pool) water[o] = 1;   // a lake or a lagoon stays
            }
        }

        /// <summary>A part's skin, its own cells only: the corners are numbered by the map, so the next part has the same ones.</summary>
        sealed class Part3 { public Vector3[] v; public long[] id; public bool[] seam; public float[] open; public List<int> tris; }

        /// <summary>A tile out of the four parts round it: they kept the small faces at their borders, merged here; the tile's own
        /// border runs through the parts' middles, where both sides have the same corners.</summary>
        public List<Rock> Tile(int kind, int x, int z)
        {
            var number = new Dictionary<long, int>();
            var v = new List<Vector3>(); var still = new List<bool>(); var open = new List<float>(); var tris = new List<int>();
            float size = Cells * Step;
            for (int e = 0; e < 4; e++)
            {
                var p = PartOf(x + e % 2, z + e / 2, kind);
                if (p == null) continue;
                var from = new Vector3((e % 2 - 0.5f) * size, 0f, (e / 2 - 0.5f) * size);   // the part's corner from the tile's
                for (int t = 0; t < p.tris.Count; t += 3)
                {
                    Vector3 mid = (p.v[p.tris[t]] + p.v[p.tris[t + 1]] + p.v[p.tris[t + 2]]) / 3f + from;
                    if (mid.x < 0f || mid.z < 0f || mid.x >= size || mid.z >= size) continue;
                    for (int c = 0; c < 3; c++)
                    {
                        int i = p.tris[t + c];
                        if (!number.TryGetValue(p.id[i], out int at)) { number[p.id[i]] = at = v.Count; v.Add(from + p.v[i]); still.Add(!p.seam[i]); open.Add(p.open[i]); }
                        tris.Add(at);
                    }
                }
            }
            var all = new List<Rock>();
            if (tris.Count == 0) return all;
            var where = v.ToArray();
            tris = Merge(where, tris, Flat[kind, level], still.ToArray());
            var onto = Onto(new Frame(this, x * (double)size, z * (double)size), where, tris, kind, x, z);
            // in quarters: what the camera does not see or a hill hides is left out by them
            var quarters = new List<int>[4];
            for (int t = 0; t < tris.Count; t += 3)
            {
                Vector3 mid = (where[tris[t]] + where[tris[t + 1]] + where[tris[t + 2]]) / 3f;
                int qx = Mathf.Clamp(Mathf.FloorToInt(mid.x * 2f / size), 0, 1), qz = Mathf.Clamp(Mathf.FloorToInt(mid.z * 2f / size), 0, 1);
                var list = quarters[qz * 2 + qx] ??= new List<int>();
                for (int e = 0; e < 3; e++) list.Add(tris[t + e]);
            }
            for (int q = 0; q < 4; q++) if (quarters[q] != null) Pack(where, onto, quarters[q], open, kind, 2 * x + q % 2, 2 * z + q / 2, new Vector3(q % 2, 0f, q / 2) * (size * 0.5f), all);
            return all;
        }

        void Pack(Vector3[] where, Vector3[] onto, List<int> tris, List<float> open, int kind, int x, int z, Vector3 corner, List<Rock> all)
        {
            for (int from = 0; from < tris.Count; from += 60000)   // corners by 16 bits
            {
                var place = new Dictionary<int, int>();
                var v = new List<Rock.Corner>(); var o = new List<ushort>();
                var tall = new List<Vector3>();   // the higher of a corner's two places
                Vector3 low = Vector3.positiveInfinity, high = Vector3.negativeInfinity;
                short Bits(float share) => (short)Mathf.Clamp(Mathf.RoundToInt(share * 32767f), -32767, 32767);
                for (int t = from; t < Mathf.Min(tris.Count, from + 60000); t++)
                {
                    int i = tris[t];
                    if (!place.TryGetValue(i, out int at))
                    {
                        place[i] = at = v.Count;
                        Vector3 way = onto[i] - where[i];
                        Vector3 own = where[i] - corner, last = onto[i] - corner;
                        v.Add(new Rock.Corner { at = own, x = Bits(way.x / World.Rock.Way), y = Bits(way.y / World.Rock.Way), z = Bits(way.z / World.Rock.Way), open = Bits(open[i]) });
                        low = Vector3.Min(low, Vector3.Min(own, last)); high = Vector3.Max(high, Vector3.Max(own, last));
                        tall.Add(new Vector3(own.x, Mathf.Max(own.y, last.y), own.z));
                    }
                    o.Add((ushort)at);
                }
                all.Add(new Rock { kind = (byte)kind, level = (byte)level, x = x, z = z, size = Cells * Step / 2f, v = v.ToArray(), low = low, high = high, tris = o.ToArray(), tops = Tops(tall, o, Cells * Step / 8f), square = Cells * Step / 8f });
            }
        }

        static Vector3[] Tops(List<Vector3> v, List<ushort> tris, float square)
        {
            var top = new Dictionary<(int, int), float>();
            for (int t = 0; t < tris.Count; t += 3)
            {
                Vector3 a = v[tris[t]], b = v[tris[t + 1]], c = v[tris[t + 2]];
                float high = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
                int x1 = Mathf.FloorToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) / square), z1 = Mathf.FloorToInt(Mathf.Max(a.z, Mathf.Max(b.z, c.z)) / square);
                for (int k = Mathf.FloorToInt(Mathf.Min(a.z, Mathf.Min(b.z, c.z)) / square); k <= z1; k++)
                    for (int i = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) / square); i <= x1; i++)
                        if (!top.TryGetValue((i, k), out float was) || was < high) top[(i, k)] = high;
            }
            var all = new Vector3[top.Count];
            int o = 0;
            foreach (var e in top) all[o++] = new Vector3((e.Key.Item1 + 0.5f) * square, e.Value, (e.Key.Item2 + 0.5f) * square);
            return all;
        }

        /// <summary>The mean over (2 r + 1)² cells.</summary>
        static float[,] Blur(float[,] of, int r)
        {
            int n = of.GetLength(0);
            var line = new float[n, n]; var all = new float[n, n];
            for (int pass = 0; pass < 2; pass++)
                for (int k = 0; k < n; k++)
                {
                    float sum = 0f;
                    for (int a = -r; a < r; a++) { int o = a < 0 ? 0 : a; sum += pass == 0 ? of[k, o] : line[o, k]; }
                    for (int i = 0; i < n; i++)
                    {
                        int on = Mathf.Min(i + r, n - 1), off = Mathf.Max(i - r, 0);
                        sum += pass == 0 ? of[k, on] : line[on, k];
                        if (pass == 0) line[k, i] = sum / (2 * r + 1); else all[i, k] = sum / (2 * r + 1);
                        sum -= pass == 0 ? of[k, off] : line[off, k];
                    }
                }
            return all;
        }

        Part3 Skin(int px0, int pz0, int kind)
        {
            float s = Step, y0 = -Mathf.Max(6f, s);
            int Cell(float metres) => Mathf.Max(1, Mathf.RoundToInt(metres * Scale / s));
            // the columns of the skin, and round them those the forms look at (the basalt's blocks look far)
            int Margin = kind == 1 ? 5 : 16;   // the sharpening looks far
            int pad = Mathf.CeilToInt((kind == 1 ? 165f : 44f) * Scale / s) + 1, inside = Cells + 2 * Margin + 1, n = inside + 2 * pad;
            int i0 = px0 * Cells - Cells / 2 - Margin - pad, k0 = pz0 * Cells - Cells / 2 - Margin - pad;   // the parts lie half a tile off the tiles
            var f = new Frame(this, (px0 * Cells - Cells / 2) * (double)s, (pz0 * Cells - Cells / 2) * (double)s);   // its corner: the places are from it
            float x0 = (-Margin - pad) * s, z0 = x0, top = 0f;
            int On(int i, int k) => Mathf.Clamp(k + k0 - gridZ, 0, across - 1) * across + Mathf.Clamp(i + i0 - gridX, 0, across - 1);
            var rock = new float[n, n];
            var ground = new float[n, n];
            bool any = false;
            for (int k = 0; k < n; k++)
                for (int i = 0; i < n; i++)
                {
                    rock[k, i] = Rock(f, x0 + i * s, z0 + k * s, kind);
                    ground[k, i] = land[On(i, k)];
                    any |= rock[k, i] > 0f && i >= pad && k >= pad && i < pad + inside && k < pad + inside;
                }
            if (!any) return null;
            // hollows at a wall's foot lie under the sea, and its foam came up in them: rock over them
            var pits = new List<(int k, int i)>();
            for (int k = 3; k < n - 3; k++)
                for (int i = 3; i < n - 3; i++)
                {
                    if (water[On(i, k)] != 2) continue;
                    bool by = false;
                    for (int b = -3; b <= 3; b++) for (int a = -3; a <= 3; a++) by |= rock[k + b, i + a] > 0f;
                    if (by) pits.Add((k, i));
                }
            foreach (var (k, i) in pits)
                for (int b = -1; b <= 1; b++)
                    for (int a = -1; a <= 1; a++)
                        if (water[On(i + a, k + b)] != 1) { rock[k + b, i + a] = 1f; ground[k + b, i + a] = Mathf.Max(ground[k + b, i + a], 0.5f); }
            for (int k = pad; k < pad + inside; k++) for (int i = pad; i < pad + inside; i++) if (rock[k, i] > 0f) top = Mathf.Max(top, ground[k, i]);
            int ny = Mathf.CeilToInt((top + Over + 6f - y0) / s) + 1;
            var d = Room(volumes, inside * inside * ny);
            int At(int i, int j, int k) => ((k - pad) * inside + i - pad) * ny + j;   // column by column, as it is made and read
            int Near = Mathf.Clamp(Mathf.RoundToInt(15f / s), 2, 4);
            // the ground without its small flutes
            var calm = Blur(ground, Cell(7f));

            // the forms sink towards the rock's edge: no pit round a patch of grass, no step at the border
            var inner = Blur(rock, Cell(10.5f));
            for (int k = 0; k < n; k++)
                for (int i = 0; i < n; i++)
                {
                    inner[k, i] = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((inner[k, i] - 0.3f) / 0.4f));
                }
            float Of(float[,] a, float x, float z) => a[Mathf.Clamp(Mathf.RoundToInt((z - z0) / s), 0, n - 1), Mathf.Clamp(Mathf.RoundToInt((x - x0) / s), 0, n - 1)];
            System.Func<float, float, float> slope = (x, z) => Of(calm, x, z), share = (x, z) => Of(inner, x, z);
            var blocks = kind != 1 ? null : new Blocks(seed, f.x, f.z, x0, z0, (n - 1) * s, slope, share);
            // the slope without its bumps: the slabs and beds lie on it
            var planes = Blur(calm, Cell(10.5f));
            // the rock ends at the soil's level (the user: "walls must not climb higher where there is still soil", no fence round
            // a lawn): the lowest soil near by that lies as high as this ground or higher, and from it down at ≈ 55°: "no shelf of rock where it
            // meets the soil"; and pressed to the slope there: nothing at the seam, slowly thicker with the way from it
            var cap = new float[n, n];
            var thick = new float[n, n];
            Parallel.For(pad, pad + inside, MapThreads.Options, k =>
            {
                int far = Cell(35f);
                for (int i = pad; i < pad + inside; i++)
                {
                    if (rock[k, i] <= 0f) continue;
                    float here = ground[k, i], low = 1e6f, near = 1e6f;
                    for (int b = Mathf.Max(0, k - far); b <= Mathf.Min(n - 1, k + far); b++)
                        for (int a = Mathf.Max(0, i - far); a <= Mathf.Min(n - 1, i + far); a++)
                        {
                            float soil = ground[b, a];
                            if (rock[b, a] > 0.3f || soil < 1.5f) continue;
                            float way = Mathf.Sqrt((a - i) * (a - i) + (b - k) * (b - k)) * s;
                            near = Mathf.Min(near, way * way + (soil - here) * (soil - here));
                            if (soil < here - 1.5f) continue;
                            if (way < far * s) low = Mathf.Min(low, soil - 1.45f * Mathf.Min(way - s, 20f * Scale));
                        }
                    thick[k, i] = near > 1e5f ? 1e6f : 0.7f + 0.25f * Mathf.Max(0f, Mathf.Sqrt(near) - s);
                    cap[k, i] = Mathf.Max(low - 0.5f, here + 0.7f);
                }
            });
            // which way the wall looks, over ≈ 50 m, in eighths of a turn
            var facing = new int[n, n];
            if (kind == 0) for (int k = 0; k < n; k++)
                for (int i = 0; i < n; i++)
                {
                    int far = Cell(28f);
                    float gx = calm[k, Mathf.Max(0, i - far)] - calm[k, Mathf.Min(n - 1, i + far)], gz = calm[Mathf.Max(0, k - far), i] - calm[Mathf.Min(n - 1, k + far), i];
                    facing[k, i] = Mathf.RoundToInt(Mathf.Atan2(gz, gx) / (Mathf.PI / 4f)) & 7;
                }
            Parallel.For(pad, pad + inside, MapThreads.Options, k =>
            {
                var column = blocks != null ? new Blocks.Column() : null;
                for (int i = pad; i < pad + inside; i++)
                {
                    float here = ground[k, i];
                    float hx = (ground[k, i + 1] - ground[k, i - 1]) / (2f * s), hz = (ground[k + 1, i] - ground[k - 1, i]) / (2f * s);
                    float level = 1f / Mathf.Sqrt(1f + hx * hx + hz * hz);
                    float px = (planes[k, i + 1] - planes[k, i - 1]) / (2f * s), pz = (planes[k + 1, i] - planes[k - 1, i]) / (2f * s), sheer = 1f / Mathf.Sqrt(1f + px * px + pz * pz);
                    if (blocks != null && rock[k, i] > 0f) blocks.Take(column, x0 + i * s, z0 + k * s, 3f * s);
                    float least = cap[k, i] + 2f * s;
                    for (int j = 0; j < ny; j++)
                    {
                        float y = y0 + j * s, up = (y - here) * level;
                        int at = At(i, j, k);
                        if (rock[k, i] <= 0f) { d[at] = up + Under; continue; }
                        // deep under the ground and high over it: the exact measure is no matter
                        if (y < here - s && rock[k, i] >= 1f) { d[at] = Mathf.Max(up - 3f, -Over); continue; }
                        if (y > least) { d[at] = y - cap[k, i]; continue; }
                        if (up > thick[k, i] + 2f * s) { d[at] = up - thick[k, i]; continue; }
                        // the true way to the ground: the slope's own measure is short over a crest, and bits hung in the air
                        float real = up;
                        if (y > here)
                        {
                            float best = (y - here) * (y - here);
                            for (int b = -Near; b <= Near; b++)
                                for (int a = -Near; a <= Near; a++)
                                {
                                    float way = (a * a + b * b) * s * s;
                                    if (way >= best) continue;
                                    float v = y - ground[k + b, i + a];
                                    if (v > 0f) way += v * v;
                                    if (way < best) best = way;
                                }
                            real = Mathf.Max(up, Mathf.Sqrt(best) - 0.7f * s);
                        }
                        if (real > Over + 6f || real < -Over - 6f) { d[at] = real; continue; }
                        if (real > thick[k, i] + 2f * s) { d[at] = real - thick[k, i]; continue; }
                        float ax = x0 + i * s, az = z0 + k * s;
                        var at3 = new Vector3((float)(f.x + ax), y, (float)(f.z + az));
                        float skin = kind == 1 ? blocks.To(column, ax, y, az, 3f * s) : (y - planes[k, i]) * sheer - 1f - (kind == 2 ? Beds(at3 / Scale, seed) : Slabs(at3 / Scale, facing[k, i], seed)) * Scale * inner[k, i];
                        d[at] = Mathf.Max(Mathf.Min(skin, real - 3f), real - (kind == 1 ? Over : 20f * Scale)) + (1f - rock[k, i]) * (Over + Under);
                        d[at] = Mathf.Max(d[at], Mathf.Max(y - cap[k, i], real - thick[k, i]));
                    }
                    // no big overhangs (the user, 2026-12-28): the rock below comes out with the rock above, 1 m less for every 4.5
                    if (rock[k, i] > 0f) for (int j = ny - 2; j >= 0; j--) d[At(i, j, k)] = Mathf.Min(d[At(i, j, k)], d[At(i, j + 1, k)] + 0.22f * s);
                }
            });

            // surface nets, as the icebergs' (BergForge.Skin): one corner in every cell the skin crosses
            var spots = new List<Vector3>();
            var ids = new List<long>();
            int end = pad + inside;
            var number = Room(numbers, inside * inside * ny);   // read only where an edge is crossed, and there every cell has its corner
            for (int k = pad; k + 1 < end; k++)
                for (int i = pad; i + 1 < end; i++)
                {
                    int c0 = At(i, 0, k), c1 = c0 + ny, c2 = c0 + ny * inside, c3 = c2 + ny;
                    int Signs(int j) => (d[c0 + j] < 0f ? 1 : 0) + (d[c1 + j] < 0f ? 1 : 0) + (d[c2 + j] < 0f ? 1 : 0) + (d[c3 + j] < 0f ? 1 : 0);
                    int over = Signs(0);
                    for (int j = 0; j + 1 < ny; j++)
                    {
                        int here = over;
                        over = Signs(j + 1);
                        if (here == over && (here == 0 || here == 4)) continue;   // all of one side
                        Vector3 sum = default; int m = 0;
                        for (int e = 0; e < 12; e++)
                        {
                            int axis = e / 4, u = e & 1, v = (e >> 1) & 1;
                            int ax = axis == 0 ? 0 : u, ay = axis == 1 ? 0 : axis == 0 ? u : v, az = axis == 2 ? 0 : v;
                            float a = d[At(i + ax, j + ay, k + az)], b = d[At(i + ax + (axis == 0 ? 1 : 0), j + ay + (axis == 1 ? 1 : 0), k + az + (axis == 2 ? 1 : 0))];
                            if (a < 0f == b < 0f) continue;
                            float t = a / (a - b);
                            sum += new Vector3(ax + (axis == 0 ? t : 0f), ay + (axis == 1 ? t : 0f), az + (axis == 2 ? t : 0f));
                            m++;
                        }
                        if (m == 0) continue;
                        number[At(i, j, k)] = spots.Count;
                        ids.Add((((long)(k + k0) + (1 << 20)) << 21 | (long)(i + i0 + (1 << 20))) << 10 | (long)j);
                        spots.Add(new Vector3(x0, y0, z0) + (new Vector3(i, j, k) + sum / m) * s);
                    }
                }
            var tris = new List<int>();
            var mine = new HashSet<(int, int, int)>();   // this part's own faces
            bool own = false;
            void Tri(int a, int b, int c, Vector3 outward)
            {
                Vector3 nn = Vector3.Cross(spots[b] - spots[a], spots[c] - spots[a]);
                if (nn.sqrMagnitude < 1e-8f) return;
                tris.Add(a);
                if (Vector3.Dot(nn, outward) < 0f) { tris.Add(c); tris.Add(b); } else { tris.Add(b); tris.Add(c); }
                if (own) mine.Add((tris[^3], tris[^2], tris[^1]));
            }
            for (int k = pad + 1; k + 1 < end; k++)
                for (int i = pad + 1; i + 1 < end; i++)
                {
                    own = i >= pad + Margin && k >= pad + Margin && i < pad + Margin + Cells && k < pad + Margin + Cells;
                    if (rock[k, i] + rock[k - 1, i] + rock[k, i - 1] + rock[k + 1, i] + rock[k, i + 1] <= 0f) continue;   // all under the ground
                    for (int j = 1; j + 1 < ny; j++)
                        for (int axis = 0; axis < 3; axis++)
                        {
                            float a = d[At(i, j, k)], b = d[At(i + (axis == 0 ? 1 : 0), j + (axis == 1 ? 1 : 0), k + (axis == 2 ? 1 : 0))];
                            if (a < 0f == b < 0f) continue;
                            int q0, q1, q2 = number[At(i, j, k)], q3;
                            if (axis == 0) { q0 = number[At(i, j - 1, k - 1)]; q1 = number[At(i, j, k - 1)]; q3 = number[At(i, j - 1, k)]; }
                            else if (axis == 1) { q0 = number[At(i - 1, j, k - 1)]; q1 = number[At(i, j, k - 1)]; q3 = number[At(i - 1, j, k)]; }
                            else { q0 = number[At(i - 1, j - 1, k)]; q1 = number[At(i, j - 1, k)]; q3 = number[At(i - 1, j, k)]; }
                            var o = new Vector3(axis == 0 ? 1f : 0f, axis == 1 ? 1f : 0f, axis == 2 ? 1f : 0f) * (a < 0f ? 1f : -1f);
                            if ((spots[q0] - spots[q2]).sqrMagnitude < (spots[q1] - spots[q3]).sqrMagnitude) { Tri(q0, q1, q2, o); Tri(q0, q2, q3, o); }
                            else { Tri(q0, q1, q3, o); Tri(q1, q2, q3, o); }
                        }
                }
            var where = spots.ToArray();
            if (kind != 1)
            {
                // what goes on past the margin is not a chip
                var on = new bool[where.Length];
                float x1 = x0 + (pad + 2) * s, x2 = x0 + (end - 3) * s, z1 = z0 + (pad + 2) * s, z2 = z0 + (end - 3) * s;
                for (int i = 0; i < on.Length; i++) on[i] = where[i].x < x1 || where[i].x > x2 || where[i].z < z1 || where[i].z > z2;
                tris = Whole(tris, on, Mathf.Max(12, Mathf.RoundToInt(1800f / (s * s))));
            }
            if (level < 2) Press(f, where, tris, kind);
            var ours = new bool[tris.Count / 3];
            for (int f0 = 0; f0 < ours.Length; f0++) ours[f0] = mine.Contains((tris[f0 * 3], tris[f0 * 3 + 1], tris[f0 * 3 + 2]));
            if (kind != 1) Sharpen(where, tris, ours);
            // the own faces only, and their corners
            var left = new Part3 { tris = new List<int>() };
            var place = new Dictionary<int, int>();
            var from = new List<int>();
            for (int t = 0; t < tris.Count; t += 3)
            {
                if (!ours[t / 3]) continue;
                for (int e = 0; e < 3; e++)
                {
                    if (!place.TryGetValue(tris[t + e], out int o)) { place[tris[t + e]] = o = from.Count; from.Add(tris[t + e]); }
                    left.tris.Add(o);
                }
            }
            numbers.Add(number);
            if (from.Count == 0) { volumes.Add(d); return null; }
            left.v = new Vector3[from.Count]; left.id = new long[from.Count]; left.seam = new bool[from.Count];
            for (int i = 0; i < from.Count; i++)
            {
                left.v[i] = where[from[i]]; left.id[i] = ids[from[i]];
                // near the part's border: free in the second merging
                int ci = Mathf.FloorToInt((spots[from[i]].x - x0) / s) - pad - Margin, ck = Mathf.FloorToInt((spots[from[i]].z - z0) / s) - pad - Margin;
                left.seam[i] = ci < 4 || ck < 4 || ci >= Cells - 4 || ck >= Cells - 4;
            }
            // how open each place is: the way to the next rock, 4 and 11 m out of it
            var way = new Vector3[from.Count];
            for (int t = 0; t < left.tris.Count; t += 3)
            {
                Vector3 c = Vector3.Cross(left.v[left.tris[t + 1]] - left.v[left.tris[t]], left.v[left.tris[t + 2]] - left.v[left.tris[t]]);
                for (int e = 0; e < 3; e++) way[left.tris[t + e]] += c;
            }
            left.open = new float[from.Count];
            float Free(Vector3 p, float far)
            {
                int i = Mathf.Clamp(Mathf.RoundToInt((p.x - x0) / s), pad, end - 1), j = Mathf.RoundToInt((p.y - y0) / s), k = Mathf.Clamp(Mathf.RoundToInt((p.z - z0) / s), pad, end - 1);
                return j >= ny ? 1f : Mathf.Clamp01(d[At(i, Mathf.Max(j, 0), k)] / far);
            }
            for (int i = 0; i < way.Length; i++) { Vector3 to = way[i].normalized; left.open[i] = 0.5f * (Free(left.v[i] + to * 4f, 4f) + Free(left.v[i] + to * 11f, 11f)); }
            volumes.Add(d);
            left.tris = Merge(left.v, left.tris, Flat[kind, level], null);
            var pinned = new bool[from.Count];   // the next part has them too
            for (int i = 0; i < pinned.Length; i++)
            {
                float ci = (spots[from[i]].x - x0) / s - pad - Margin, ck = (spots[from[i]].z - z0) / s - pad - Margin;
                pinned[i] = ci < 1.1f || ck < 1.1f || ci > Cells - 1.1f || ck > Cells - 1.1f;
            }
            Clear(f, left.v, left.tris, kind, 0.55f * s, pinned);
            return left;
        }

        /// <summary>The mesh rounds every edge by its step. Each face takes the direction of the neighbours that look nearly its way
        /// (not of those over an edge), then the corners go back onto their faces' planes: flat faces, sharp edges.
        /// #356: only the faces in <paramref name="ours"/> come out right, the margin round them as far as they look: with every
        /// pass one ring of corners less. Plain numbers, not vectors: Mono makes a call of each vector's sum.</summary>
        static void Sharpen(Vector3[] v, List<int> list, bool[] ours)
        {
            const int Turns = 5, Moves = 12;
            var tris = list.ToArray();
            int faces = tris.Length / 3, count = v.Length;
            // the faces round each corner, one after another
            var first = new int[count + 1];
            foreach (int i in tris) first[i + 1]++;
            for (int i = 0; i < count; i++) first[i + 1] += first[i];
            var around = new int[tris.Length];
            var put = new int[count];
            for (int t = 0; t < tris.Length; t++) { int i = tris[t]; around[first[i] + put[i]++] = t / 3; }
            // the corners and the faces by the ring they lie in round our own
            var corners = new List<int>(count); var plates = new List<int>(faces);
            var cornersTo = new int[Turns + Moves]; var platesTo = new int[Turns + Moves];
            var seen = new bool[count]; var had = new bool[faces];
            for (int f = 0; f < faces; f++) if (ours[f]) for (int e = 0; e < 3; e++) { int i = tris[f * 3 + e]; if (!seen[i]) { seen[i] = true; corners.Add(i); } }
            for (int ring = 0, from = 0; ring < Turns + Moves; ring++)
            {
                int to = corners.Count;
                cornersTo[ring] = to;
                for (; from < to; from++)
                {
                    int i = corners[from];
                    for (int q = first[i]; q < first[i + 1]; q++)
                    {
                        int f = around[q];
                        if (had[f]) continue;
                        had[f] = true; plates.Add(f);
                        for (int e = 0; e < 3; e++) { int o = tris[f * 3 + e]; if (!seen[o]) { seen[o] = true; corners.Add(o); } }
                    }
                }
                platesTo[ring] = plates.Count;
            }
            var n = new Vector3[faces]; var next = new Vector3[faces]; var area = new float[faces];
            Shares(platesTo[Turns + Moves - 1], q =>
            {
                int f = plates[q];
                Vector3 a = v[tris[f * 3]], b = v[tris[f * 3 + 1]], c = v[tris[f * 3 + 2]];
                double ux = b.x - a.x, uy = b.y - a.y, uz = b.z - a.z, wx = c.x - a.x, wy = c.y - a.y, wz = c.z - a.z;
                double x = uy * wz - uz * wy, y = uz * wx - ux * wz, z = ux * wy - uy * wx, l = System.Math.Sqrt(x * x + y * y + z * z);
                area[f] = (float)l;
                n[f] = l > 1e-5 ? new Vector3((float)(x / l), (float)(y / l), (float)(z / l)) : default;
            });
            for (int pass = 0; pass < Turns; pass++)
            {
                Shares(platesTo[Moves + Turns - 2 - pass], q =>
                {
                    int f = plates[q];
                    double x = 0.0, y = 0.0, z = 0.0, mx = n[f].x, my = n[f].y, mz = n[f].z;
                    for (int t = f * 3; t < f * 3 + 3; t++)
                        for (int r = first[tris[t]]; r < first[tris[t] + 1]; r++)
                        {
                            int o = around[r];
                            double ox = n[o].x, oy = n[o].y, oz = n[o].z, dx = ox - mx, dy = oy - my, dz = oz - mz, far = (dx * dx + dy * dy + dz * dz) * AlikeBy;
                            if (far >= AlikeSteps) continue;   // over an edge: less than a millionth
                            int k = (int)far;
                            double by = area[o] * (Alike[k] + (Alike[k + 1] - Alike[k]) * (far - k));
                            x += ox * by; y += oy * by; z += oz * by;
                        }
                    double l = System.Math.Sqrt(x * x + y * y + z * z);
                    next[f] = l > 1e-5 ? new Vector3((float)(x / l), (float)(y / l), (float)(z / l)) : default;
                });
                (n, next) = (next, n);
            }
            var moved = new Vector3[count];
            var level = new float[faces];   // each face's plane
            for (int pass = 0; pass < Moves; pass++)
            {
                Shares(platesTo[Moves - 1 - pass], q =>
                {
                    int f = plates[q];
                    Vector3 a = v[tris[f * 3]], b = v[tris[f * 3 + 1]], c = v[tris[f * 3 + 2]], w = n[f];
                    level[f] = (float)((((double)a.x + b.x + c.x) * w.x + ((double)a.y + b.y + c.y) * w.y + ((double)a.z + b.z + c.z) * w.z) / 3.0);
                });
                int many = cornersTo[Moves - 1 - pass];
                Shares(many, q =>
                {
                    int i = corners[q], from = first[i], to = first[i + 1];
                    double px = v[i].x, py = v[i].y, pz = v[i].z, x = 0.0, y = 0.0, z = 0.0;
                    for (int r = from; r < to; r++)
                    {
                        int f = around[r];
                        double nx = n[f].x, ny = n[f].y, nz = n[f].z, off = level[f] - (nx * px + ny * py + nz * pz);
                        x += nx * off; y += ny * off; z += nz * off;
                    }
                    double by = 1.0 / (to - from);
                    moved[i] = new Vector3((float)(px + x * by), (float)(py + y * by), (float)(pz + z * by));
                });
                for (int q = 0; q < many; q++) v[corners[q]] = moved[corners[q]];
            }
        }

        // how much a neighbour's direction counts by the square of the way between them: exp(−d² / (2 · 0.2²))
        const int AlikeSteps = 1024;
        const double AlikeBy = AlikeSteps / 1.2;
        static readonly double[] Alike = MakeAlike();
        static double[] MakeAlike()
        {
            var all = new double[AlikeSteps + 1];
            for (int k = 0; k <= AlikeSteps; k++) all[k] = System.Math.Exp(-k / AlikeBy / (2.0 * 0.2 * 0.2));
            return all;
        }

        /// <summary>A loop on the map's threads by shares of 4096: most parts are small, and a step costs less than its handing out.</summary>
        static void Shares(int count, System.Action<int> step)
        {
            const int Share = 4096;
            if (count <= Share) { for (int i = 0; i < count; i++) step(i); return; }
            Parallel.For(0, (count + Share - 1) / Share, MapThreads.Options, q => { for (int i = q * Share, to = System.Math.Min(count, i + Share); i < to; i++) step(i); });
        }

        /// <summary>Without the chips that hang in the air by themselves.</summary>
        static List<int> Whole(List<int> tris, bool[] on, int least)
        {
            int count = on.Length;
            var root = new int[count];
            var many = new int[count];
            for (int i = 0; i < count; i++) root[i] = i;
            int Root(int i) { while (root[i] != i) i = root[i] = root[root[i]]; return i; }
            for (int t = 0; t < tris.Count; t += 3) { root[Root(tris[t + 1])] = Root(tris[t]); root[Root(tris[t + 2])] = Root(tris[t]); }
            for (int t = 0; t < tris.Count; t += 3) many[Root(tris[t])]++;
            for (int i = 0; i < count; i++) if (on[i]) many[Root(i)] = 1 << 20;
            var left = new List<int>(tris.Count);
            for (int t = 0; t < tris.Count; t += 3) if (many[Root(tris[t])] >= least) for (int e = 0; e < 3; e++) left.Add(tris[t + e]);
            return left;
        }

        /// <summary>A big face cuts through the ground's bumps: its corners go out a little, each by its share.</summary>
        void Clear(Frame at, Vector3[] v, List<int> tris, int kind, float Most, bool[] pinned)
        {
            var push = new Vector3[v.Length];
            var gone = new Vector3[v.Length];
            var touched = new bool[v.Length];
            for (int pass = 0; pass < 4; pass++)
            {
                System.Array.Clear(push, 0, push.Length);
                var each = new Vector3[tris.Count];
                Shares(tris.Count / 3, f =>
                {
                    int t = f * 3;
                    if (pass > 0 && !touched[tris[t]] && !touched[tris[t + 1]] && !touched[tris[t + 2]]) return;
                    Vector3 a = v[tris[t]], b = v[tris[t + 1]], c = v[tris[t + 2]], face = Vector3.Cross(b - a, c - a).normalized;
                    int m = Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(Mathf.Max((b - a).sqrMagnitude, Mathf.Max((c - b).sqrMagnitude, (a - c).sqrMagnitude))) / Mathf.Max(2.5f, 0.6f * Step)), 1, 16);
                    double fx = face.x, fy = face.y, fz = face.z, one = 1.0 / m;
                    for (int i = 0; i <= m; i++)
                        for (int j = 0; j <= m - i; j++)
                        {
                            double x = i * one, y = j * one, z = 1.0 - x - y, py = a.y * z + b.y * x + c.y * y;
                            if (py < 0.0) continue;
                            float px = (float)(a.x * z + b.x * x + c.x * y), pz = (float)(a.z * z + b.z * x + c.z * y);
                            double over = py - Ground(at, px, pz);
                            if (over > 8.0) continue;
                            // the ground's normal (Normal), its height first: most places end there
                            const float R = 5f;
                            double nx = Ground(at, px - R, pz) - Ground(at, px + R, pz), most = over > 0.5 ? 4.0 * R * R * (4.0 * over * over - 1.0) : 0.0, nz = Ground(at, px, pz - R) - Ground(at, px, pz + R), flat = nx * nx + nz * nz;
                            if (over > 0.5 && flat <= most) continue;   // 0.5 − over · n.y ≤ 0
                            double l = 1.0 / System.Math.Sqrt(flat + 4.0 * R * R), ny = 2.0 * R * l, under = 0.5 - over * ny;
                            nx *= l; nz *= l;
                            if (under <= 0.0 || nx * fx + ny * fy + nz * fz < 0.3 || Rock(at, px, pz, kind) < 0.95f) continue;
                            if (under > Most) under = Most;
                            for (int e = 0; e < 3; e++)
                            {
                                double by = under * (e == 0 ? z : e == 1 ? x : y);
                                if (each[t + e].sqrMagnitude < by * by) each[t + e] = new Vector3((float)(nx * by), (float)(ny * by), (float)(nz * by));
                            }
                        }
                });
                for (int t = 0; t < each.Length; t++) if (push[tris[t]].sqrMagnitude < each[t].sqrMagnitude) push[tris[t]] = each[t];
                for (int i = 0; i < v.Length; i++) { if (pinned[i]) continue; Vector3 all = Vector3.ClampMagnitude(gone[i] + push[i], Most); touched[i] = (all - gone[i]).sqrMagnitude > 1e-6f; v[i] += all - gone[i]; gone[i] = all; }
            }
        }

        /// <summary>The scanned cliffs' relief onto the rock's own form.</summary>
        static void Press(Frame at, Vector3[] v, List<int> tris, int kind)
        {
            var n = new Vector3[v.Length];
            for (int t = 0; t < tris.Count; t += 3)
            {
                Vector3 c = Vector3.Cross(v[tris[t + 1]] - v[tris[t]], v[tris[t + 2]] - v[tris[t]]);
                for (int e = 0; e < 3; e++) n[tris[t + e]] += c;
            }
            // the way out is the same over ≈ 10 m: else the relief tears at each edge of the form
            for (int i = 0; i < n.Length; i++) n[i].Normalize();
            for (int pass = 0; pass < 3; pass++)
            {
                var sum = new Vector3[n.Length];
                for (int t = 0; t < tris.Count; t += 3)
                {
                    Vector3 all = n[tris[t]] + n[tris[t + 1]] + n[tris[t + 2]];
                    for (int e = 0; e < 3; e++) sum[tris[t + e]] += all;
                }
                for (int i = 0; i < n.Length; i++) n[i] = sum[i].normalized;
            }
            int cellX = (int)System.Math.Floor(at.x / 46.0), cellZ = (int)System.Math.Floor(at.z / 46.0);
            float restX = (float)(at.x - cellX * 46.0), restZ = (float)(at.z - cellZ * 46.0);
            Shares(v.Length, i =>
            {
                Vector3 p = v[i];
                float x = Mathf.Abs(n[i].x), z = Mathf.Abs(n[i].z);
                x = x * x * x * x * x + 1e-9f; z = z * z * z * z * z + 1e-9f;
                x /= x + z; z = 1f - x;
                float h = (x > 0.02f ? Scan(p.z + restZ, cellZ, p.y, 1, kind) * x : 0f) + (z > 0.02f ? Scan(p.x + restX, cellX, p.y, 2, kind) * z : 0f);
                v[i] = p + new Vector3(n[i].x, n[i].y * 0.4f, n[i].z).normalized * (Mathf.Max(h, -0.5f) * Deep[kind] * Mathf.Clamp01((p.y + 3f) / 8f));
            });
        }

        static uint Mix(uint h) { h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; return h ^ h >> 15; }

        /// <summary>The scans over a plane, m: overlapping patches ≈ 80 × 34 m, each its own piece of a scan, turned, scaled and
        /// mirrored by its own measure, the higher rock over the lower. RockSkin.shader has the same patches: change both.</summary>
        static float Scan(float u, int cells, float w, uint side, int kind)
        {
            int ci = Mathf.FloorToInt(u / 46f), cj = Mathf.FloorToInt(w / 17f);
            double f1 = -1e9, f2 = -1e9, f3 = -1e9, x1 = 0.0, y1 = 0.0, x2 = 0.0, y2 = 0.0; uint h1 = 0, h2 = 0;
            double[] cos = TurnCos[kind], sin = TurnSin[kind];
            for (int b = -1; b <= 1; b++)
                for (int a = -1; a <= 1; a++)
                {
                    uint h = unchecked(Mix((uint)(ci + cells + a) * 0x9E3779B1u ^ (uint)(cj + b) * 0x85EBCA77u ^ side * 0xC2B2AE3Du));
                    double x = u - (ci + a + 0.15 + 0.7 / 255.0 * (h & 255)) * 46.0, y = w - (cj + b + 0.15 + 0.7 / 255.0 * (h >> 8 & 255)) * 17.0;
                    double c = cos[h >> 16 & 255], s = sin[h >> 16 & 255], by = PatchSize[h >> 24];
                    double px = (x * c + y * s) * by, py = (y * c - x * s) * by, wide = (px < 0.0 ? -px : px) * (1.0 / 40.0), high = (py < 0.0 ? -py : py) * (1.0 / 17.0), f = 1.0 - (wide > high ? wide : high);
                    if (f > f1) { f3 = f2; f2 = f1; x2 = x1; y2 = y1; h2 = h1; f1 = f; x1 = px; y1 = py; h1 = h; }
                    else if (f > f2) { f3 = f2; f2 = f; x2 = px; y2 = py; h2 = h; }
                    else if (f > f3) f3 = f;
                }
            double r1 = Read((float)x1, (float)y1, h1), r2 = Read((float)x2, (float)y2, h2);
            // the second is nothing where a third takes its place: no seam
            double k1 = (f1 - f3) * System.Math.Exp(0.5 * r1), k2 = (f2 - f3) * System.Math.Exp(0.5 * r2);
            k1 *= k1; k1 = k1 * k1 + 1e-12; k2 *= k2; k2 *= k2;
            return (float)((r1 * k1 + r2 * k2) / (k1 + k2));
        }

        // a patch's turn by the rock and its size (÷), each by a byte of its number
        static readonly double[][] TurnCos = Turns(System.Math.Cos), TurnSin = Turns(System.Math.Sin);
        static readonly double[] PatchSize = new double[256];
        static double[][] Turns(System.Func<double, double> of)
        {
            var all = new double[Roll.Length][];
            for (int k = 0; k < all.Length; k++)
            {
                all[k] = new double[256];
                for (int q = 0; q < 256; q++) all[k][q] = of((Roll[k] + 12.0 * (q / 255.0 - 0.5)) * (System.Math.PI / 180.0));
            }
            return all;
        }
        static RockSkin() { for (int q = 0; q < 256; q++) PatchSize[q] = 1.0 / (0.75 + 0.55 * q / 255.0); }

        static float Read(float x, float y, uint h)
        {
            float size = 0.75f + 0.55f * (h >> 24) / 255f;
            h = Mix(h + 0x9E3779B9u);
            bool other = (h & 255) > 158;
            float wide = other ? 368f : 163.6f;
            if ((h >> 8 & 1) != 0) x = -x;
            float u = Mathf.Clamp01((40f + (wide - 80f) * (h >> 16 & 255) / 255f + x) / wide), v = 0.5f + Mathf.Clamp(y / (other ? 41.2f : 40.4f) * 0.82f, -0.48f, 0.48f);
            v = other ? 0.625f + v * 0.2236328f : 0.00390625f + v * 0.4912109f;
            float fx = Mathf.Clamp(u * 512f - 0.5f, 0f, 510.99f), fy = Mathf.Clamp(v * 256f - 0.5f, 0f, 254.99f);
            int i = (int)fx, j = (int)fy, o = j * 512 + i;
            fx -= i; fy -= j;
            return size * 4.4f * (((Relief[o] * (1f - fx) + Relief[o + 1] * fx) * (1f - fy) + (Relief[o + 512] * (1f - fx) + Relief[o + 513] * fx) * fy) / 255f - 0.5f);
        }

        /// <summary>The small triangles into big flat faces, the flattest places first (Garland &amp; Heckbert's quadrics), while
        /// a face stays within <paramref name="most"/>. The outer edge stays, and the corners in <paramref name="still"/>.</summary>
        static List<int> Merge(Vector3[] v, List<int> tris, double most, bool[] still)
        {
            int count = v.Length;
            var q = new double[count * 10];
            var t = tris.ToArray();
            int faces = t.Length / 3;
            var gone = new bool[faces];
            // the faces round a corner: a list through the faces' own corners, so two lists join at once
            var head = new int[count]; var tail = new int[count]; var next = new int[t.Length];
            for (int i = 0; i < count; i++) head[i] = tail[i] = -1;
            for (int f = 0; f < faces; f++)
            {
                Vector3 a = v[t[f * 3]], n = Vector3.Cross(v[t[f * 3 + 1]] - a, v[t[f * 3 + 2]] - a).normalized;
                double x = n.x, y = n.y, z = n.z, w = -Vector3.Dot(n, a);
                for (int e = 0; e < 3; e++)
                {
                    int c = f * 3 + e, i = t[c], o = i * 10;
                    next[c] = -1;
                    if (head[i] < 0) head[i] = c; else next[tail[i]] = c;
                    tail[i] = c;
                    q[o] += x * x; q[o + 1] += x * y; q[o + 2] += x * z; q[o + 3] += x * w; q[o + 4] += y * y; q[o + 5] += y * z; q[o + 6] += y * w; q[o + 7] += z * z; q[o + 8] += z * w; q[o + 9] += w * w;
                }
            }
            var fixedAt = still ?? new bool[count];
            var line = new Heap(t.Length);
            var age = new int[count];
            double Cost(int a, int b, Vector3 p)
            {
                double x = p.x, y = p.y, z = p.z;
                a *= 10; b *= 10;
                return (q[a] + q[b]) * x * x + 2 * (q[a + 1] + q[b + 1]) * x * y + 2 * (q[a + 2] + q[b + 2]) * x * z + 2 * (q[a + 3] + q[b + 3]) * x + (q[a + 4] + q[b + 4]) * y * y
                     + 2 * (q[a + 5] + q[b + 5]) * y * z + 2 * (q[a + 6] + q[b + 6]) * y + (q[a + 7] + q[b + 7]) * z * z + 2 * (q[a + 8] + q[b + 8]) * z + q[a + 9] + q[b + 9];
            }
            void Offer(int a, int b)   // b goes into a
            {
                if (fixedAt[b]) { if (fixedAt[a]) return; (a, b) = (b, a); }
                double c = Cost(a, b, v[a]);
                if (!fixedAt[a]) { double o = Cost(a, b, v[b]); if (o < c) { c = o; (a, b) = (b, a); } }
                c += 1e-4 * (v[a] - v[b]).sqrMagnitude;
                if (c <= most) line.Add(new Heap.Item { cost = c, a = a, b = b, age = age[a] + age[b] });
            }
            // an edge with a face on one side only is the outer one
            for (int c = 0; c < t.Length; c++)
            {
                int a = t[c], b = t[c - c % 3 + (c + 1) % 3], sides = 0;
                for (int o = head[a]; o >= 0; o = next[o]) { int f = o - o % 3; if (t[f] == b || t[f + 1] == b || t[f + 2] == b) sides++; }
                if (sides != 2) fixedAt[a] = fixedAt[b] = true;
            }
            for (int c = 0; c < t.Length; c++) { int a = t[c], b = t[c - c % 3 + (c + 1) % 3]; if (a < b) Offer(a, b); }
            var round = new List<int>();
            while (line.Count > 0)
            {
                var top = line.Take();
                int a = top.a, b = top.b;
                if (age[a] < 0 || age[b] < 0 || age[a] + age[b] != top.age) continue;
                // no triangle may turn over or become a needle
                bool bad = false;
                for (int o = head[b]; o >= 0; o = next[o])
                {
                    int f = o / 3;
                    if (gone[f]) continue;
                    int i0 = t[f * 3], i1 = t[f * 3 + 1], i2 = t[f * 3 + 2];
                    if (i0 == a || i1 == a || i2 == a) continue;
                    Vector3 was = Vector3.Cross(v[i1] - v[i0], v[i2] - v[i0]);
                    Vector3 p0 = i0 == b ? v[a] : v[i0], p1 = i1 == b ? v[a] : v[i1], p2 = i2 == b ? v[a] : v[i2], now = Vector3.Cross(p1 - p0, p2 - p0);
                    float longest = Mathf.Max((p1 - p0).sqrMagnitude, Mathf.Max((p2 - p1).sqrMagnitude, (p0 - p2).sqrMagnitude));
                    if (Vector3.Dot(was.normalized, now.normalized) < 0.5f || now.magnitude < 0.08f * longest) { bad = true; break; }
                }
                if (bad) continue;
                for (int k = 0; k < 10; k++) q[a * 10 + k] += q[b * 10 + k];
                for (int o = head[b]; o >= 0; o = next[o])
                {
                    int f = o - o % 3;
                    if (gone[f / 3]) continue;
                    if (t[f] == a || t[f + 1] == a || t[f + 2] == a) gone[f / 3] = true; else t[o] = a;
                }
                next[tail[a]] = head[b]; tail[a] = tail[b]; head[b] = -1;
                age[a]++; age[b] = -1;
                round.Clear();
                int last = -1;
                for (int o = head[a]; o >= 0; o = next[o])
                {
                    int f = o - o % 3;
                    if (gone[f / 3]) { if (last >= 0) { next[last] = next[o]; if (tail[a] == o) tail[a] = last; } else if (next[o] >= 0) head[a] = next[o]; continue; }
                    last = o;
                    for (int e = 0; e < 3; e++) if (t[f + e] != a && !round.Contains(t[f + e])) round.Add(t[f + e]);
                }
                foreach (int o in round) Offer(a, o);
            }
            var left = new List<int>();
            for (int f = 0; f < faces; f++) if (!gone[f]) for (int e = 0; e < 3; e++) left.Add(t[f * 3 + e]);
            return left;
        }

        /// <summary>The cheapest first.</summary>
        sealed class Heap
        {
            public struct Item { public double cost; public int a, b, age; }
            Item[] all;
            public int Count;
            public Heap(int size) { all = new Item[Mathf.Max(16, size)]; }

            static bool Less(in Item x, in Item y) => x.cost < y.cost || x.cost == y.cost && (x.a < y.a || x.a == y.a && x.b < y.b);

            public void Add(Item x)
            {
                if (Count == all.Length) System.Array.Resize(ref all, Count * 2);
                int i = Count++;
                while (i > 0) { int up = (i - 1) / 2; if (!Less(x, all[up])) break; all[i] = all[up]; i = up; }
                all[i] = x;
            }

            public Item Take()
            {
                Item top = all[0], x = all[--Count];
                int i = 0;
                while (true)
                {
                    int c = 2 * i + 1;
                    if (c >= Count) break;
                    if (c + 1 < Count && Less(all[c + 1], all[c])) c++;
                    if (!Less(all[c], x)) break;
                    all[i] = all[c]; i = c;
                }
                all[i] = x;
                return top;
            }
        }

        // ------------------------------------------------------------------ drawing (main thread)

        /// <summary>The rocks of the shown map.</summary>
        public sealed class Shown
        {
            sealed class Node
            {
                public int kind, level, x, z, waiting;
                public Vector3 at;                // its corner on the map
                public bool gone;
                public readonly List<Rock> of = new List<Rock>();
                public readonly List<Mesh> meshes = new List<Mesh>();
                public Bounds box;
                public readonly List<Vector3> tops = new List<Vector3>();
                public float square;
                public readonly Node[] finer = new Node[4];
                public Task<List<Rock>> making;   // of its fine ones
                public bool done;
                public float grown;               // how far its finer ones have come in after they were made
                public bool behind;               // a hill
                public int asked = -1;
            }

            static readonly int LookId = Shader.PropertyToID("_RockLook"), MorphId = Shader.PropertyToID("_RockMorph"), EyeId = Shader.PropertyToID("_RockEye");
            readonly List<Node> top = new List<Node>(), middle = new List<Node>();
            readonly Queue<(Rock rock, Node node)> coming = new Queue<(Rock, Node)>();
            readonly Material[,] plain = new Material[3, Levels];   // by the rock and the level
            static readonly UnityEngine.Rendering.VertexAttributeDescriptor[] layout =
            {
                new UnityEngine.Rendering.VertexAttributeDescriptor(UnityEngine.Rendering.VertexAttribute.Position, UnityEngine.Rendering.VertexAttributeFormat.Float32, 3),
                new UnityEngine.Rendering.VertexAttributeDescriptor(UnityEngine.Rendering.VertexAttribute.TexCoord0, UnityEngine.Rendering.VertexAttributeFormat.SNorm16, 4),
            };
            readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
            readonly int[] count = new int[Levels];
            readonly List<Node> working = new List<Node>();
            readonly Dictionary<(int, int, int, int), Node> nodes = new Dictionary<(int, int, int, int), Node>();
            Task<RockSkin> maker;
            double midX, midZ;
            readonly Vector4[] sides = new Vector4[4];   // where the scans' patches lie in the world
            static readonly int SidesId = Shader.PropertyToID("_RockSides"), ZeroId = Shader.PropertyToID("_RockZero");
            Vector3 offset, eye, askedAt;
            Vector3 slow;       // the eye the levels are chosen by: it comes after the camera, so a quick flight does not jerk the forms
            float zoom, slowZoom, next;
            int layer, busy, ask;
            bool told, all;
            /// <summary>Everything wanted now is there.</summary>
            public bool Ready => told && all && coming.Count == 0 && busy == 0;

            public Shown(MapData map, Rock[] rocks, System.Func<RockSkin> fine)
            {
                var shader = Resources.Load<Shader>("RockSkin");
                if (shader == null) { Debug.LogWarning("[RockSkin] no RockSkin shader"); return; }
                for (int k = 0; k < 3; k++)
                    for (int l = 0; l < Levels; l++)
                    {
                        var mat = plain[k, l] = new Material(shader) { name = $"Rock skin {k} level {l} (runtime)", hideFlags = HideFlags.DontSave };
                        mat.SetTexture("_Scan", Resources.Load<Texture2D>("RockScan/RockScan"));
                        mat.SetTexture("_Grain", Resources.Load<Texture2D>("RockScan/RockGrain"));
                        mat.SetVector("_RockTint", Tint[k]);
                        mat.SetFloat("_Roll", Roll[k]);
                        Core.LandDepth.Take(mat);
                    }
                Wear(map, rocks, fine);
            }

            /// <summary>The first map, or the career's next window: the pieces that are the same stay as they are, the fine ones too.</summary>
            public void Wear(MapData map, Rock[] rocks, System.Func<RockSkin> fine)
            {
                if (plain[0, 0] == null) return;
                double wasX = midX, wasZ = midZ;
                (midX, midZ) = Middle(map);
                var by = new Vector3((float)(wasX - midX), 0f, (float)(wasZ - midZ));
                slow += by; askedAt += by; ask++;
                var now = new Dictionary<(int, int, int, int), List<Rock>>();
                foreach (var rock in rocks)
                {
                    var key = ((int)rock.kind, (int)rock.level, rock.x, rock.z);
                    if (!now.TryGetValue(key, out var list)) now[key] = list = new List<Rock>();
                    list.Add(rock);
                }
                bool Same(Node node, List<Rock> of)
                {
                    if (of == null || of.Count != node.of.Count) return false;
                    for (int q = 0; q < of.Count; q++) if (!ReferenceEquals(of[q], node.of[q])) return false;
                    return true;
                }
                foreach (var key in new List<(int, int, int, int)>(nodes.Keys))
                {
                    var node = nodes[key];
                    now.TryGetValue(key, out var of);
                    for (int q = 0; q < 4; q++) if (node.level > 1) node.finer[q] = null;   // tied anew below
                    if (Same(node, of)) { Place(node); foreach (var f in node.finer) if (f != null) Place(f); now.Remove(key); continue; }
                    Drop(node);
                    nodes.Remove(key);
                }
                Node At(int kind, int level, int x, int z)
                {
                    if (nodes.TryGetValue((kind, level, x, z), out var node)) return node;
                    nodes[(kind, level, x, z)] = node = new Node { kind = kind, level = level, x = x, z = z };
                    Place(node);
                    return node;
                }
                // the far ones first: they stand for the near ones not there yet
                for (int level = Levels - 1; level > 0; level--)
                    foreach (var e in now) if (e.Key.Item2 == level) foreach (var rock in e.Value) { var node = At(rock.kind, level, rock.x, rock.z); node.of.Add(rock); Take(rock, node); }
                top.Clear(); middle.Clear();
                foreach (var node in new List<Node>(nodes.Values))
                {
                    if (node.level == Levels - 1) { top.Add(node); continue; }
                    middle.Add(node);
                    var up = At(node.kind, node.level + 1, node.x >> 1, node.z >> 1);
                    up.finer[(node.x & 1) + 2 * (node.z & 1)] = node;
                    if (up.of.Count == 0 && !top.Contains(up)) top.Add(up);
                }
                var seen = new HashSet<Node>(top); top.Clear(); top.AddRange(seen);
                maker = Task.Run(fine);
                next = 0f;

                // the patches of the scans, 46 × 17 m, by the shader's three sides: whole ones and the rest; the grain, 13 m
                double X = midX, Z = midZ, U = 0.8 * X + 0.6 * Z, V = 0.8 * Z - 0.6 * X;
                Vector4 Side(double u, double v) => new Vector4((float)(u - System.Math.Floor(u / 46.0) * 46.0), (float)(v - System.Math.Floor(v / 17.0) * 17.0), (float)System.Math.Floor(u / 46.0), (float)System.Math.Floor(v / 17.0));
                float Grain(double u) => (float)(u / 13.0 - System.Math.Floor(u / 13.0));
                sides[0] = Side(Z, 0.0); sides[1] = Side(X, 0.0); sides[2] = Side(U, V);
                sides[3] = new Vector4(Grain(Z), Grain(X), Grain(U), Grain(V));
            }

            void Place(Node node)
            {
                double size = (double)Steps[node.level] * Sides[node.level] * 0.5;
                node.at = new Vector3((float)(node.x * size - midX), 0f, (float)(node.z * size - midZ));
            }

            static Bounds Box(Node node) => new Bounds(node.box.center + node.at, node.box.size);

            void Take(Rock rock, Node node)
            {
                node.waiting++;
                count[rock.level] += rock.tris.Length / 3;
                coming.Enqueue((rock, node));
            }

            static void Drop(Node node)
            {
                if (node == null) return;
                node.gone = true;
                foreach (var m in node.meshes) Object.Destroy(m);
                foreach (var f in node.finer) Drop(f);
            }

            public void Free()
            {
                foreach (var node in top) Drop(node);
                foreach (var node in middle) Drop(node);
                top.Clear(); middle.Clear(); coming.Clear(); nodes.Clear();
                for (int k = 0; k < 3; k++) for (int l = 0; l < Levels; l++) { if (plain[k, l] != null) Object.Destroy(plain[k, l]); plain[k, l] = null; }
            }

            void Upload()
            {
                var t = System.Diagnostics.Stopwatch.StartNew();
                while (coming.Count > 0 && t.Elapsed.TotalMilliseconds < 2.0)
                {
                    var (rock, node) = coming.Dequeue();
                    if (node.gone) continue;
                    var m = new Mesh { name = $"Rock {rock.kind} level {rock.level}", hideFlags = HideFlags.DontSave };
                    m.SetVertexBufferParams(rock.v.Length, layout);
                    m.SetVertexBufferData(rock.v, 0, 0, rock.v.Length);
                    m.SetIndices(rock.tris, MeshTopology.Triangles, 0, false);
                    m.bounds = new Bounds((rock.low + rock.high) * 0.5f, rock.high - rock.low);
                    if (node.meshes.Count == 0) node.box = m.bounds; else node.box.Encapsulate(m.bounds);
                    m.UploadMeshData(true);
                    node.meshes.Add(m); node.tops.AddRange(rock.tops); node.square = rock.square; node.asked = -1;
                    node.waiting--;
                }
                if (coming.Count > 0 || told) return;
                told = true;
                Debug.Log($"[RockSkin] #371 the far rocks are there at {Time.realtimeSinceStartup:0.0} s: {count[1]} + {count[2]} triangles, {middle.Count} + {top.Count} pieces");
            }

            /// <summary>The fine pieces near the camera are made, the nearest first, two tiles at a time; the far ones let go.</summary>
            void Gather()
            {
                for (int w = working.Count - 1; w >= 0; w--)
                {
                    var node = working[w];
                    if (!node.making.IsCompleted) continue;
                    working.RemoveAt(w);
                    busy--;
                    if (node.gone) continue;
                    if (node.making.IsFaulted) Debug.LogException(node.making.Exception);
                    else foreach (var rock in node.making.Result)
                    {
                        ref var f = ref node.finer[(rock.x & 1) + 2 * (rock.z & 1)];
                        if (f == null) { f = new Node { kind = rock.kind, level = 0, x = rock.x, z = rock.z }; Place(f); }
                        Take(rock, f);
                    }
                    node.making = null; node.done = true; node.grown = 0f;
                }
                if (Time.unscaledTime < next || !told || !maker.IsCompleted) return;
                if (maker.IsFaulted) { Debug.LogException(maker.Exception); next = float.MaxValue; return; }
                next = Time.unscaledTime + 0.2f;
                var skin = maker.Result;
                if (skin == null) { next = float.MaxValue; return; }
                float reach = Bench ? 1e6f : Near * 1.08f + 450f;   // made before it is seen
                float Way(Node n) => Mathf.Sqrt(Box(n).SqrDistance(eye)) * Mathf.Min(1f, zoom);
                while (busy < (Bench ? 4 : 2))
                {
                    Node best = null; float least = reach;
                    foreach (var node in middle) { if (node.done || node.making != null || node.meshes.Count == 0) continue; float way = Way(node); if (way < least) { least = way; best = node; } }
                    all = best == null;
                    if (all) break;
                    busy++;
                    int kind = best.kind, x = best.x, z = best.z;
                    bool hurry = Bench;
                    best.making = Task.Run(() => { if (!hurry) MapThreads.InBackground(); return skin.Tile(kind, x, z); });
                    working.Add(best);
                }
                if (Bench) return;
                bool any = false;
                foreach (var node in middle)
                {
                    if (!node.done || Way(node) < 1.5f * reach) continue;
                    bool waits = false;
                    foreach (var f in node.finer) waits |= f != null && f.waiting > 0;
                    if (waits) continue;
                    for (int q = 0; q < 4; q++) { Drop(node.finer[q]); node.finer[q] = null; }
                    node.done = false; any = true;
                }
                if (any) { var at = new Vector2(eye.x, eye.z); float to = 2f * (reach + skin.TileSize); skin.Forget(p => (p - at).sqrMagnitude > to * to); }
            }

            public void Draw(Vector3 offset, int layer, IslandFlora hills)
            {
                if (plain[0, 0] == null) return;
                var cam = Camera.main;
                if (cam == null) return;
                this.offset = offset; this.layer = layer; eye = cam.transform.position - offset;
                zoom = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(30f * Mathf.Deg2Rad);   // a spyglass brings them near
                float follow = slowZoom == 0f || (eye - slow).sqrMagnitude > 2000f * 2000f ? 1f : 1f - Mathf.Exp(-Time.unscaledDeltaTime / Lag);
                slow = Vector3.Lerp(slow, eye, follow); slowZoom = Mathf.Lerp(slowZoom, zoom, follow);
                Gather();
                if (coming.Count > 0 || !told) Upload();
                if (Hidden) return;
                this.hills = HideBehind ? hills : null;
                // what the hills hide is good for a few metres of the camera's way
                int mark = hills != null ? hills.HillsMark : 0;
                if (mark != askedMark || (eye - askedAt).sqrMagnitude > HillStep * HillStep) { askedMark = mark; askedAt = eye; ask++; }
                Shader.SetGlobalVectorArray(SidesId, sides);
                Shader.SetGlobalVector(ZeroId, offset);
                Shader.SetGlobalVector(EyeId, new Vector4(slow.x + offset.x, slow.y + offset.y, slow.z + offset.z, slowZoom));
                for (int k = 0; k < 3; k++) for (int l = 0; l < Levels; l++)
                    {
                        plain[k, l].SetVector(MorphId, Morph(l, 0f));
                        plain[k, l].SetVector(LookId, new Vector4(Look[k].x, Look[k].y, Look[k].z, 0f));
                    }
                foreach (var node in top) Show(node, Levels - 1, 1f);
            }
            const float HillStep = 4f, Lag = 1f, Grow = 4f;   // m, s, s
            IslandFlora hills;
            int askedMark;

            bool BehindHill(Node node)
            {
                if (hills == null) return false;
                if (node.asked == ask) return node.behind;
                node.asked = ask;
                node.behind = true;
                Vector3 cp = askedAt + offset;
                foreach (var t in node.tops) if (!hills.HillHides(cp, t + node.at + offset, node.square * 0.7072f, HillStep)) { node.behind = false; break; }
                return node.behind;
            }

            /// <summary>Where the level begins to slide onto the coarser skin, 1 / over how many m, and how far it is on it in any case. It lies
            /// on it a little before the coarser one takes its place: the corners go somewhat out of its bounds.</summary>
            static Vector4 Morph(int level, float least)
            {
                if (level == Levels - 1) return default;
                float to = level == 0 ? Near : Far;
                return new Vector4(0.35f * to, 1f / (0.61f * to), least, 0f);
            }

            static bool Whole(Node node)
            {
                if (node.level == 1 && !node.done) return false;
                bool any = false;
                foreach (var f in node.finer) { if (f == null) continue; if (f.waiting > 0) return false; any = true; }
                return any;
            }

            /// <summary>The node or its finer ones: where one takes the other's place they are the same (<see cref="Onto"/>).</summary>
            void Show(Node node, int level, float grown)
            {
                if (level > 0 && !Whole(node)) node.grown = 0f;
                else if (level > 0 && (node.meshes.Count == 0 || Mathf.Sqrt(Box(node).SqrDistance(slow)) * slowZoom < (level == 1 ? Near : Far)))
                {
                    // just made: slowly out of the coarser skin
                    node.grown = Mathf.MoveTowards(node.grown, 1f, Time.unscaledDeltaTime / Grow);
                    foreach (var f in node.finer) if (f != null) Show(f, level - 1, level == 1 ? node.grown : 1f);
                    return;
                }
                if (node.meshes.Count == 0) return;
                if (BehindHill(node)) return;
                var rp = new RenderParams(plain[node.kind, level]) { layer = layer, receiveShadows = true, shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                if (grown < 1f) { block.SetVector(MorphId, Morph(level, 1f - Mathf.SmoothStep(0f, 1f, grown))); rp.matProps = block; }
                Submit(node, rp);
            }

            // the camera's frustum leaves pieces out by the bounds
            void Submit(Node node, RenderParams rp)
            {
                rp.worldBounds = new Bounds(node.box.center + node.at + offset, node.box.size);
                var at = Matrix4x4.Translate(node.at + offset);
                foreach (var mesh in node.meshes) Graphics.RenderMesh(rp, mesh, 0, at);
            }
        }

        /// <summary>For the measure: without the new rock.</summary>
        public static bool Hidden;
        /// <summary>The finest skin to so many m, the middle one to so many (the user's, 2026-12-29); what a hill hides is not drawn.</summary>
        public static float Near = 150f, Far = 600f;
        public static bool HideBehind = true;
        /// <summary>By the rock (the user's, 2026-12-29): how dark the hollows are, the contrast of the rock's own colour, all its light. They
        /// stand for the shadow map, which the rocks neither take nor cast into.</summary>
        static readonly Vector3[] Look = { new Vector3(0.7f, 1f, 1f), new Vector3(0.7f, 1f, 0.7f), new Vector3(0.7f, 0.9f, 0.7f) };
        /// <summary>-sweepRock: the measure of its cost.</summary>
        public static bool Bench => System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-sweepRock") >= 0;
    }
}
