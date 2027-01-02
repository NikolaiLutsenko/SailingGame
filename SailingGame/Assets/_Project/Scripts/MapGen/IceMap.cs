using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>The northern map's ice (MECHANICS.md M21): how thick the floes lie everywhere and where the icebergs stand.</summary>
    public sealed class IceMap
    {
        /// <summary>Iceberg shapes (BergForge): the ordinary ones, then the giants'.</summary>
        public const int OrdinaryShapes = BergForge.Ordinary, ShapeCount = BergForge.Count;

        public struct Berg
        {
            public float x, z;          // map coordinates, m
            public float yaw;           // degrees
            public float rx, ry, rz;    // scale of the unit shape (waterline radius 1), m
            public int shape;
            public float Radius => Math.Max(rx, rz);
        }

        /// <summary>A large floe, flat and solid (M21.8): its outline is count points of <see cref="outlines"/> from first.</summary>
        public struct Floe
        {
            public float x, z;          // map coordinates of its middle, m
            public float radius, area;  // m to the farthest point; m²
            public float high;          // its top over the sea, m
            public float shade;         // its own, 0 … 1
            public bool field;          // a whole field, hundreds of metres; else a middling one
            public int first, count;
            /// <summary>The giant iceberg frozen into it: its number in <see cref="bergs"/> + 1; 0 — none.</summary>
            public int berg;
        }

        public int res;                 // texels per side of density
        public float size, cell, origin;
        /// <summary>Floes, 0 (open water) … 255 (packed), res², row 0 = south; texel centres at origin + (i + 0.5) · cell.</summary>
        public byte[] density;
        public List<Berg> bergs = new List<Berg>();
        public List<Floe> floes = new List<Floe>();
        /// <summary>x, z of the floes' outline points from their middles, m; anticlockwise (x to z).</summary>
        public float[] outlines = new float[0];

        /// <summary>
        /// How deep inside the nearest large floe each texel is, m (&lt; 0: outside), 128 + 6 × it in a byte; true within 12 m
        /// of an edge, farther ± 21. MaskSide², row 0 = south, texel centres at origin + (i + 0.5) · size / MaskSide.
        /// The drawing, the starts, the bots' chart and the minimaps read it. Null in the arena once the chart is made.
        /// </summary>
        public byte[] mask;
        public const int MaskSide = 2048;

        /// <summary>Is there a large floe here, or nearer than <paramref name="near"/> m (up to 12)?</summary>
        public bool FloeAt(float x, float z, float near)
        {
            int i = (int)((x - origin) / size * MaskSide), j = (int)((z - origin) / size * MaskSide);
            return x >= origin && z >= origin && i < MaskSide && j < MaskSide && mask[j * MaskSide + i] > 128f - 6f * near;
        }

        /// <summary>Each floe's rows filled, then the distances along its edges only: a polygon asked at every texel took seconds in Mono.</summary>
        internal void MakeMask()
        {
            const int Side = MaskSide, Strip = 64;
            var all = new byte[Side * Side];
            System.Threading.Tasks.Parallel.For(0, Side / Strip, MapThreads.Options, () => new MaskStamp(), (strip, _, stamp) =>
            {
                stamp.Over(all, strip * Strip * Side, Side, 0, strip * Strip, Side, Strip, size / Side);
                foreach (var f in floes) stamp.Put(f.x - origin, f.z - origin, f.radius, outlines, f.first, f.count);
                return stamp;
            }, _ => { });
            mask = all;
        }

        /// <summary>Puts floes into a rectangle of the mask; each thread its own.</summary>
        public sealed class MaskStamp
        {
            const float Band = 12f, Unset = 1e9f;
            float[] near = new float[0];
            readonly float[] cuts = new float[64];
            byte[] to;
            int start, stride, left, low, wide, high;
            float step;

            /// <param name="start">the rectangle's first texel in to</param>
            /// <param name="left">its first texel in the whole mask, and low the same up it</param>
            public void Over(byte[] to, int start, int stride, int left, int low, int wide, int high, float step)
            {
                this.to = to; this.start = start; this.stride = stride; this.left = left; this.low = low; this.wide = wide; this.high = high; this.step = step;
            }

            /// <param name="cx">the floe's middle from the mask's corner, m; its outline is from that middle</param>
            public void Put(float cx, float cz, float radius, float[] line, int first, int count)
            {
                float r = radius + Band;
                int j0 = Math.Max(low, (int)((cz - r) / step)), j1 = Math.Min(low + high - 1, (int)((cz + r) / step));
                if (j0 > j1) return;
                int i0 = Math.Max(left, (int)((cx - r) / step)), i1 = Math.Min(left + wide - 1, (int)((cx + r) / step));
                int w = i1 - i0 + 1, n = w * (j1 - j0 + 1);
                if (w <= 0) return;
                if (near.Length < n) near = new float[n];
                for (int k = 0; k < n; k++) near[k] = Unset;
                // from the floe's middle to the box's first texel
                float ox = (i0 + 0.5f) * step - cx, oz = (j0 + 0.5f) * step - cz;
                int last = first + count - 1;
                for (int e = first, p = last; e <= last; p = e++)
                {
                    float ax = line[2 * p], az = line[2 * p + 1], ex = line[2 * e] - ax, ez = line[2 * e + 1] - az;
                    float over = 1f / Math.Max(ex * ex + ez * ez, 1e-9f);
                    int u0 = Math.Max(0, (int)((Math.Min(ax, ax + ex) - Band - ox) / step)), u1 = Math.Min(w - 1, (int)((Math.Max(ax, ax + ex) + Band - ox) / step));
                    int v0 = Math.Max(0, (int)((Math.Min(az, az + ez) - Band - oz) / step)), v1 = Math.Min(j1 - j0, (int)((Math.Max(az, az + ez) + Band - oz) / step));
                    for (int v = v0; v <= v1; v++)
                        for (int u = u0; u <= u1; u++)
                        {
                            float x = ox + u * step - ax, z = oz + v * step - az, t = (x * ex + z * ez) * over;
                            if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                            x -= ex * t; z -= ez * t;
                            float d = x * x + z * z;
                            if (d < near[v * w + u]) near[v * w + u] = d;
                        }
                }
                for (int v = 0; v <= j1 - j0; v++)
                {
                    float z = oz + v * step;
                    int c = 0;
                    for (int e = first, p = last; e <= last; p = e++)
                    {
                        float az = line[2 * p + 1], bz = line[2 * e + 1];
                        if (az > z != bz > z && c < cuts.Length) cuts[c++] = line[2 * p] + (line[2 * e] - line[2 * p]) * (z - az) / (bz - az);
                    }
                    Array.Sort(cuts, 0, c);
                    int past = 0, row = start + (j0 + v - low) * stride + i0 - left;
                    for (int u = 0; u < w; u++)
                    {
                        float x = ox + u * step, d2 = near[v * w + u];
                        while (past < c && cuts[past] < x) past++;
                        bool inside = (past & 1) == 1;
                        if (!inside && d2 > Band * Band) continue;
                        float d = d2 > Band * Band ? 21f : (float)Math.Sqrt(d2);
                        byte b = (byte)Math.Max(0f, Math.Min(255f, 128f + 6f * (inside ? d : -d)));
                        if (b > to[row + u]) to[row + u] = b;
                    }
                }
            }
        }

        /// <summary>The same map as obstacles only (heights: 0 — ice, deep elsewhere): where a battle may start (MapData.FindSpot).</summary>
        public MapData starts;
        public float iceShare;          // of the map, for the menu
        public int basins, passages, blocked;
    }

    /// <summary>
    /// The northern map (MECHANICS.md M21.1; the user 2026-12-11): ice over 40–50% of it, open basins 1–3 km across of
    /// uneven outline, joined by passages of uneven width, some of them choked with floes. Pure C#, worker thread.
    /// </summary>
    public static class IceGenerator
    {
        const float Deep = -60f;        // no sea floor to speak of
        const ulong Stream = 101;

        struct Basin { public float x, z, r, cos, sin, squash; }

        public static MapData Generate(int seed, float size)
        {
            _ = BergForge.All;      // made here, off the main thread
            ulong s = MapHash.Hash((ulong)(uint)seed, Stream);
            var rng = new MapRandom(s);
            var ice = new IceMap { res = 640, size = size, cell = size / 640f, origin = -size * 0.5f };
            int res = ice.res, n = res * res;
            float half = size * 0.5f;

            // ---- the basins: a jittered grid, some left out
            var basins = new List<Basin>();
            const float step = 2150f;
            int cols = Math.Max(2, (int)(size / step));
            float pitch = size / cols;
            for (int j = 0; j < cols; j++)
                for (int i = 0; i < cols; i++)
                {
                    if (rng.Chance(0.07f)) continue;
                    float a = rng.Range(0f, 3.14159f);
                    basins.Add(new Basin
                    {
                        x = -half + (i + 0.5f + (j % 2 == 0 ? -0.15f : 0.15f)) * pitch + rng.Range(-0.2f, 0.2f) * pitch,
                        z = -half + (j + 0.5f) * pitch + rng.Range(-0.2f, 0.2f) * pitch,
                        r = rng.Range(480f, 1250f), cos = (float)Math.Cos(a), sin = (float)Math.Sin(a), squash = rng.Range(0.65f, 1f),
                    });
                }
            ice.basins = basins.Count;

            // how far into the ice a spot is, m (< 0: open water)
            var into = new float[n];
            System.Threading.Tasks.Parallel.For(0, res, SailingGame.MapGen.MapThreads.Options, j =>
            {
                float z = ice.origin + (j + 0.5f) * ice.cell;
                for (int i = 0; i < res; i++)
                {
                    float x = ice.origin + (i + 0.5f) * ice.cell;
                    float wx = x + 450f * Noise2D.Fbm(s + 11, x / 1300f, z / 1300f, 2);
                    float wz = z + 450f * Noise2D.Fbm(s + 12, x / 1300f, z / 1300f, 2);
                    float best = float.MaxValue;
                    foreach (var b in basins)
                    {
                        float dx = wx - b.x, dz = wz - b.z;
                        float u = dx * b.cos + dz * b.sin, v = (dz * b.cos - dx * b.sin) / b.squash;
                        best = Math.Min(best, (float)Math.Sqrt(u * u + v * v) - b.r);
                    }
                    best += 180f * Noise2D.Fbm(s + 13, x / 420f, z / 420f, 2) + 30f * Noise2D.Fbm(s + 14, x / 110f, z / 110f, 2);
                    into[j * res + i] = best;
                }
            });
            // the share of ice: 40–50% after the passages and the closed edge (together they add ≈ 9%)
            float target = rng.Range(0.40f, 0.50f) - 0.09f;
            var sorted = (float[])into.Clone();
            Array.Sort(sorted);
            float cut = sorted[Math.Min(n - 1, Math.Max(0, (int)((1f - target) * n)))];
            System.Threading.Tasks.Parallel.For(0, res, SailingGame.MapGen.MapThreads.Options, j =>
            {
                float z = ice.origin + (j + 0.5f) * ice.cell;
                for (int i = 0; i < res; i++)
                {
                    float x = ice.origin + (i + 0.5f) * ice.cell;
                    // past the map all is ice (IceField.FloesAt): the open water ends before its edge, winding far in and
                    // out and round the corners, so that the square does not show
                    float square = Math.Max(Math.Abs(x), Math.Abs(z)), round = Round(x, z, half);
                    float edge = Math.Max(square - half + 130f, round - half + 520f +
                        1000f * Noise2D.Fbm(s + 17, x / 1500f, z / 1500f, 2) + 200f * Noise2D.Fbm(s + 15, x / 450f, z / 450f, 3));
                    into[j * res + i] = Math.Max(into[j * res + i] - cut, edge);
                }
            });

            // ---- the passages
            var way = new float[n];     // m outside the nearest passage (< 0: in it)
            var fill = new float[n];    // floes in it
            for (int k = 0; k < n; k++) way[k] = float.MaxValue;
            var gates = new List<(float x, float z, float nx, float nz, float w)>();   // along the passages: bergs stand at their sides
            foreach (var (a, b, main) in Links(basins, ref rng))
            {
                ice.passages++;
                bool choked = rng.Chance(main ? 0.25f : 0.5f);
                if (choked) ice.blocked++;
                Passage(ice, into, way, fill, gates, basins[a], basins[b], choked, ref rng, s + 1000 + (ulong)ice.passages);
            }

            // ---- the floes
            ice.density = new byte[n];
            int iceCells = 0;
            for (int j = 0; j < res; j++)
            {
                float z = ice.origin + (j + 0.5f) * ice.cell;
                for (int i = 0; i < res; i++)
                {
                    int k = j * res + i;
                    float x = ice.origin + (i + 0.5f) * ice.cell;
                    // ragged edge: a few floes adrift outside it, packed 130 m in, thinner and thicker in patches
                    float d = Smooth(-70f, 130f, into[k]) * (0.82f + 0.3f * Noise2D.Fbm(s + 16, x / 170f, z / 170f, 2));
                    // here close together, there with water between them (#402)
                    d *= 0.5f + 0.5f * Smooth(-0.35f, 0.3f, Noise2D.Simplex(s + 18, x / 260f, z / 260f));
                    if (way[k] < 25f)
                    {
                        float inWay = 1f - Smooth(-20f, 25f, way[k]);
                        d += (Math.Min(d, fill[k]) - d) * inWay;
                    }
                    d = Math.Max(0f, Math.Min(1f, d));
                    ice.density[k] = (byte)(d * 255f);
                    if (into[k] > 0f && way[k] > 0f) iceCells++;
                }
            }
            ice.iceShare = iceCells / (float)n;

            Bergs(ice, into, way, gates, ref rng);
            FloeBreaker.Break(ice, into, way, MapHash.Hash(s, 402UL));
            ice.MakeMask();
            ice.starts = Starts(ice);

            return new MapData
            {
                seed = seed, theme = MapTheme.Ice, ice = ice,
                resolution = 2, cellSize = size, size = size, origin = -half,
                height = new[] { Deep, Deep, Deep, Deep }, biome = new byte[4],
            };
        }

        /// <summary>How far from the map's middle, as by a square of this half-side with its corners rounded off, m.</summary>
        internal static float Round(float x, float z, float half)
        {
            float u = x / half, v = z / half;
            return half * (float)Math.Sqrt(Math.Sqrt(u * u * u * u + v * v * v * v));
        }

        internal static float Smooth(float a, float b, float x)
        {
            float t = Math.Max(0f, Math.Min(1f, (x - a) / (b - a)));
            return t * t * (3f - 2f * t);
        }

        /// <summary>Which basins are joined: the shortest net that reaches them all (main), and half of the other near pairs.</summary>
        static List<(int a, int b, bool main)> Links(List<Basin> basins, ref MapRandom rng)
        {
            var links = new List<(int, int, bool)>();
            int n = basins.Count;
            float D(int a, int b) { float x = basins[a].x - basins[b].x, z = basins[a].z - basins[b].z; return (float)Math.Sqrt(x * x + z * z); }
            var joined = new HashSet<(int, int)>();
            var inNet = new bool[n];
            if (n > 0) inNet[0] = true;
            for (int c = 1; c < n; c++)
            {
                int ba = -1, bb = -1;
                float bd = float.MaxValue;
                for (int a = 0; a < n; a++)
                    for (int b = 0; b < n; b++)
                        if (inNet[a] && !inNet[b] && D(a, b) < bd) { bd = D(a, b); ba = a; bb = b; }
                inNet[bb] = true;
                links.Add((ba, bb, true));
                joined.Add((Math.Min(ba, bb), Math.Max(ba, bb)));
            }
            for (int a = 0; a < n; a++)
                for (int b = a + 1; b < n; b++)
                    if (D(a, b) < 3000f && !joined.Contains((a, b)) && rng.Chance(0.45f)) links.Add((a, b, false));
            return links;
        }

        static void Passage(IceMap ice, float[] into, float[] way, float[] fill, List<(float, float, float, float, float)> gates,
                            in Basin a, in Basin b, bool choked, ref MapRandom rng, ulong seed)
        {
            float dx = b.x - a.x, dz = b.z - a.z, len = (float)Math.Sqrt(dx * dx + dz * dz);
            if (len < 1f) return;
            float nx = -dz / len, nz = dx / len;
            float bend = rng.Range(-0.22f, 0.22f) * len, twist = rng.Range(-0.1f, 0.1f) * len;
            float width = rng.Range(55f, 130f);             // half-width, m
            float plug = choked ? rng.Range(0.5f, 0.95f) : 0f, loose = rng.Range(0f, 0.12f);
            int steps = Math.Max(8, (int)(len / 45f));
            for (int k = 0; k <= steps; k++)
            {
                float t = k / (float)steps;
                float off = bend * (float)Math.Sin(t * Math.PI) + twist * (float)Math.Sin(t * 2f * Math.PI) + 60f * Noise2D.Simplex(seed, t * len / 600f, 0.5f);
                float x = a.x + dx * t + nx * off, z = a.z + dz * t + nz * off;
                float w = Math.Max(45f, width * (1f + 0.55f * Noise2D.Fbm(seed + 1, t * len / 450f, 3.3f, 2)));
                float f = loose + plug * Smooth(0.2f, 0.4f, t) * Smooth(0.8f, 0.6f, t);
                gates.Add((x, z, nx, nz, w));
                float reach = w + 60f;
                int i0 = Math.Max(0, (int)((x - reach - ice.origin) / ice.cell)), i1 = Math.Min(ice.res - 1, (int)((x + reach - ice.origin) / ice.cell));
                int j0 = Math.Max(0, (int)((z - reach - ice.origin) / ice.cell)), j1 = Math.Min(ice.res - 1, (int)((z + reach - ice.origin) / ice.cell));
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                    {
                        float cx = ice.origin + (i + 0.5f) * ice.cell, cz = ice.origin + (j + 0.5f) * ice.cell;
                        float d = (float)Math.Sqrt((cx - x) * (cx - x) + (cz - z) * (cz - z)) - w
                                + 22f * Noise2D.Simplex(seed + 2, cx / 90f, cz / 90f);
                        int c = j * ice.res + i;
                        if (d >= way[c]) continue;
                        way[c] = d;
                        fill[c] = f;
                    }
            }
        }

        // ------------------------------------------------------------------ icebergs

        static void Bergs(IceMap ice, float[] into, float[] way, List<(float x, float z, float nx, float nz, float w)> gates, ref MapRandom rng)
        {
            float half = ice.size * 0.5f;
            int At(float x, float z)
            {
                int i = (int)((x - ice.origin) / ice.cell), j = (int)((z - ice.origin) / ice.cell);
                return i < 0 || j < 0 || i >= ice.res || j >= ice.res ? -1 : j * ice.res + i;
            }
            var grid = new Dictionary<(int, int), List<int>>();
            const float G = 230f;       // ≥ two radii and the gap
            (int, int) Cell(float x, float z) => ((int)Math.Floor(x / G), (int)Math.Floor(z / G));

            // there are none past the map: ever fewer toward its edge, unevenly, and none in the corners
            ulong fade = rng.NextULong();
            bool Edge(float x, float z, ref MapRandom g) =>
                g.NextFloat() < Smooth(-1150f, -150f, Round(x, z, half) - half + 450f * Noise2D.Fbm(fade, x / 1100f, z / 1100f, 2));

            int giants = 0;             // the first of the list, not in the grid: far larger than its cells

            bool Room(float x, float z, float r, float gap)
            {
                for (int k = 0; k < giants; k++)
                {
                    var o = ice.bergs[k];
                    float need = r + o.Radius + gap;
                    if ((o.x - x) * (o.x - x) + (o.z - z) * (o.z - z) < need * need) return false;
                }
                var (ci, cj) = Cell(x, z);
                for (int j = cj - 1; j <= cj + 1; j++)
                    for (int i = ci - 1; i <= ci + 1; i++)
                        if (grid.TryGetValue((i, j), out var list))
                            foreach (int k in list)
                            {
                                var o = ice.bergs[k];
                                float need = r + o.Radius + gap;
                                if ((o.x - x) * (o.x - x) + (o.z - z) * (o.z - z) < need * need) return false;
                            }
                return true;
            }

            bool Put(float x, float z, float r, float gap, ref MapRandom g)
            {
                int c = At(x, z);
                if (c < 0 || Math.Abs(x) > half - 60f || Math.Abs(z) > half - 60f) return false;
                if (way[c] < r + 15f && into[c] > -200f) return false;   // a passage stays open
                if (!Room(x, z, r, gap) || Edge(x, z, ref g)) return false;
                float tall = g.Range(0.8f, 1.2f);
                var b = new IceMap.Berg
                {
                    x = x, z = z, yaw = g.Range(0f, 360f), shape = g.Range(0, IceMap.OrdinaryShapes),
                    rx = r, rz = r * g.Range(0.75f, 1f), ry = r * tall,
                };
                var key = Cell(x, z);
                if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<int>();
                list.Add(ice.bergs.Count);
                ice.bergs.Add(b);
                // bits fallen off a big one: right beside it, the same obstacle to a ship
                if (r > 12f)
                    for (int k = g.Range(0, 4); k > 0; k--)
                    {
                        float a = g.Range(0f, 6.2831853f), br = g.Range(2.5f, 5f), d = r + br + g.Range(3f, 16f);
                        float bx = x + (float)Math.Cos(a) * d, bz = z + (float)Math.Sin(a) * d;
                        int bc = At(bx, bz);
                        if (bc < 0 || way[bc] < br + 5f || !Room(bx, bz, br, 1f)) continue;
                        var bk = Cell(bx, bz);
                        if (!grid.TryGetValue(bk, out var bl)) grid[bk] = bl = new List<int>();
                        bl.Add(ice.bergs.Count);
                        ice.bergs.Add(new IceMap.Berg { x = bx, z = bz, yaw = g.Range(0f, 360f), shape = g.Range(0, IceMap.OrdinaryShapes), rx = br, ry = br, rz = br * g.Range(0.75f, 1f) });
                    }
                return true;
            }

            float Size(ref MapRandom g, float small) => 4f + 50f * (float)Math.Pow(g.NextFloat(), small);

            // the giants: in the ice and in the open water, where ships can go round them
            int most = (int)(rng.Range(70, 101) * ice.size * ice.size / 1.02e8f);
            for (int tries = 0; tries < 12000 && giants < most; tries++)
            {
                float x = rng.Range(-half, half), z = rng.Range(-half, half);
                float r = 60f + 170f * (float)Math.Pow(rng.NextFloat(), 2.2);
                int c = At(x, z);
                if (c < 0 || Round(x, z, half) > half - r - 250f) continue;
                bool open = into[c] < 0f;
                if (open && (into[c] > -r - 130f || !rng.Chance(0.35f))) continue;
                if (!Room(x, z, r, 260f) || Edge(x, z, ref rng)) continue;
                bool clear = true;
                int wide = (int)((r + 30f) / ice.cell) + 1, ci = c % ice.res, cj = c / ice.res;
                for (int j = Math.Max(0, cj - wide); j <= Math.Min(ice.res - 1, cj + wide) && clear; j++)
                    for (int i = Math.Max(0, ci - wide); i <= Math.Min(ice.res - 1, ci + wide) && clear; i++)
                    {
                        if ((i - ci) * (i - ci) + (j - cj) * (j - cj) > wide * wide) continue;
                        int k = j * ice.res + i;
                        clear = way[k] > 10f || into[k] < -150f;        // a passage stays open
                    }
                if (!clear) continue;
                ice.bergs.Add(new IceMap.Berg
                {
                    x = x, z = z, yaw = rng.Range(0f, 360f), shape = rng.Range(IceMap.OrdinaryShapes, IceMap.ShapeCount),
                    // the larger, the flatter
                    rx = r, rz = r * rng.Range(0.85f, 1f), ry = 70f * (float)Math.Pow(r / 70f, 0.4) * rng.Range(0.85f, 1.2f),
                });
                giants++;
            }
            // what has broken off them
            for (int k = 0; k < giants; k++)
                for (int bits = rng.Range(2, 8); bits > 0; bits--)
                {
                    var o = ice.bergs[k];
                    float a = rng.Range(0f, 6.2831853f), r = 4f + 10f * rng.NextFloat() * rng.NextFloat(), d = o.Radius + r + rng.Range(6f, 90f);
                    Put(o.x + (float)Math.Cos(a) * d, o.z + (float)Math.Sin(a) * d, r, 4f, ref rng);
                }
            // at the sides of the passages, where they run through the ice
            foreach (var p in gates)
                for (int side = -1; side <= 1; side += 2)
                {
                    if (!rng.Chance(0.22f)) continue;
                    float r = 8f + 34f * (float)Math.Pow(rng.NextFloat(), 1.5);
                    float d = p.w + r + rng.Range(30f, 80f);
                    float x = p.x + p.nx * d * side, z = p.z + p.nz * d * side;
                    int c = At(x, z);
                    if (c >= 0 && into[c] > 0f) Put(x, z, r, 40f, ref rng);
                }
            // here in heaps, there one by one (a slow noise): most in the ice, some in the open water
            ulong heaps = rng.NextULong();
            int left = (int)(2600f * ice.size * ice.size / 1.0e8f);
            for (int tries = 0; tries < 60000 && left > 0; tries++)
            {
                float x = rng.Range(-half, half), z = rng.Range(-half, half);
                int c = At(x, z);
                if (c < 0) continue;
                float heap = Smooth(0.16f, 0.34f, Noise2D.Fbm(heaps, x / 620f, z / 620f, 3));
                float alone = into[c] > -80f ? 0.012f : 0.003f, packed = into[c] > 0f ? 1f : into[c] > -80f ? 0.6f : 0.08f;
                if (!rng.Chance(alone + (packed - alone) * heap)) continue;
                float r = Size(ref rng, heap > 0.5f ? 2f : 1.6f);
                if (into[c] < -80f) r = Math.Max(r, 9f);
                if (Put(x, z, r, 110f + (4f - 110f) * heap, ref rng)) left--;
            }
        }

        static MapData Starts(IceMap ice)
        {
            const float cell = 20f;
            int res = (int)(ice.size / cell) + 1;
            var m = new MapData { resolution = res, cellSize = ice.size / (res - 1), size = ice.size, origin = ice.origin, height = new float[res * res] };
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    int x = Math.Min(ice.res - 1, i * ice.res / res), z = Math.Min(ice.res - 1, j * ice.res / res);
                    m.height[j * res + i] = ice.density[z * ice.res + x] > 70 ? 0f : Deep;
                }
            foreach (var b in ice.bergs)
            {
                float r = b.Radius + cell;
                int i0 = Math.Max(0, (int)((b.x - r - m.origin) / m.cellSize)), i1 = Math.Min(res - 1, (int)((b.x + r - m.origin) / m.cellSize) + 1);
                int j0 = Math.Max(0, (int)((b.z - r - m.origin) / m.cellSize)), j1 = Math.Min(res - 1, (int)((b.z + r - m.origin) / m.cellSize) + 1);
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++) m.height[j * res + i] = 0f;
            }
            // a middling floe may lie in thin ice
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                    if (ice.FloeAt(m.origin + i * m.cellSize, m.origin + j * m.cellSize, 12f)) m.height[j * res + i] = 0f;
            return m;
        }
    }
}
