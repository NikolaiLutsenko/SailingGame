using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The career world as an old sea chart (MECHANICS.md M22.7): worn paper, brown ink coasts, contour lines and washes of
    /// ink for the heights, woods as a flat wash, dotted shoals, the lines of the winds from the weather dial's place, a frame.
    /// Every size of the picture that the zoom shows is painted by itself (#327): the farther, the simpler the coasts and the
    /// heavier the pen for them. Names, ports and the ship are drawn over it live. Pure numbers, any thread.
    /// </summary>
    public static partial class WorldMapPainter
    {
        /// <summary>How far from the mainland's coast its colours reach. All sizes here are for a sheet of 4096 px; a finer one takes them × <see cref="Sheet.pen"/>.</summary>
        const int Reach = 20;
        const int Noise = 1024;
        /// <summary>The frame's width, share of the side.</summary>
        const float Margin = 0.0145f;

        /// <summary>The place kept in the sea for the weather dial (UI/CareerDial, M22.12): its middle, world m, and its radius, m.</summary>
        public struct Rose { public float x, z, radius; }

        sealed class Sheet
        {
            public int n;                  // px a side of the whole chart
            public int left, bottom, size; // raster window in those pixels
            public int Right => left + size;
            public int Top => bottom + size;
            public int Index(int x, int y) => (y - bottom) * size + x - left;
            public float k;                // world m → px
            public float pen;              // px of this sheet in one of a sheet of 4096
            public Hand hand;
            public byte[] noise;           // Noise × Noise, for a sheet of 4096
            public byte[] rgb, land, dist; // land: 1 = an island, 2 = the mainland; dist: from the mainland's coast × 8 / pen, 255 = far
            public float At(float world) => world * k + n * 0.5f;

            public void Blend(int x, int y, float r, float g, float b, float a)
            {
                if (x < left || y < bottom || x >= Right || y >= Top || a <= 0f) return;
                if (a > 1f) a = 1f;
                int q = Index(x, y) * 3;
                rgb[q] = (byte)(rgb[q] + (r - rgb[q]) * a);
                rgb[q + 1] = (byte)(rgb[q + 1] + (g - rgb[q + 1]) * a);
                rgb[q + 2] = (byte)(rgb[q + 2] + (b - rgb[q + 2]) * a);
            }

            public void Ink(int x, int y, float a) => Blend(x, y, 74f, 47f, 27f, a);

            /// <summary>A stroke of the pen, smooth at its edges.</summary>
            public void Line(float x0, float y0, float x1, float y1, float width, float a, bool seaOnly = false)
            {
                float r = width * 0.5f * pen, dx = x1 - x0, dy = y1 - y0, len2 = dx * dx + dy * dy;
                int steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy))));
                bool steep = Math.Abs(dy) > Math.Abs(dx);
                int across = (int)Math.Ceiling(r * 1.5f + 1f);
                int from = (int)Math.Floor((steep ? Math.Min(y0, y1) : Math.Min(x0, x1)) - r - 1f), to = from + steps + 2 * across + 1;
                for (int m = Math.Max(from, steep ? bottom : left); m <= to && m < (steep ? Top : Right); m++)
                {
                    float t = steep ? (m - y0) / (dy == 0f ? 1f : dy) : (m - x0) / (dx == 0f ? 1f : dx);
                    t = t < 0f ? 0f : t > 1f ? 1f : t;
                    int mid = (int)Math.Round(steep ? x0 + dx * t : y0 + dy * t);
                    for (int c = mid - across; c <= mid + across; c++)
                    {
                        int px = steep ? c : m, py = steep ? m : c;
                        if (px < left || py < bottom || px >= Right || py >= Top || (seaOnly && land[Index(px, py)] != 0)) continue;
                        float s = len2 > 0f ? ((px - x0) * dx + (py - y0) * dy) / len2 : 0f;
                        s = s < 0f ? 0f : s > 1f ? 1f : s;
                        float ex = px - x0 - dx * s, ey = py - y0 - dy * s;
                        float d = r + 0.5f - (float)Math.Sqrt(ex * ex + ey * ey);
                        if (d > 0f) Ink(px, py, a * Math.Min(1f, d));
                    }
                }
            }
        }

        /// <summary>How a sheet n × n is drawn: widths in its own px.</summary>
        readonly struct Hand
        {
            public readonly float coast, line, step;   // the coast's pen, the contours', m between them (0: none)
            public readonly bool shoalLine, dots;
            Hand(float coast, float line, float step, bool shoalLine, bool dots) { this.coast = coast; this.line = line; this.step = step; this.shoalLine = shoalLine; this.dots = dots; }
            public static Hand For(int n) => n >= 8192 ? new Hand(1.3f, 0.9f, 100f, true, true) : n >= 4096 ? new Hand(1.45f, 1f, 100f, true, false)
                                           : n >= 2048 ? new Hand(1.6f, 0.9f, 200f, false, false) : n >= 1024 ? new Hand(1.8f, 0.8f, 400f, false, false) : new Hand(1.55f, 0.7f, 0f, false, false);
        }
        /// <summary>Smaller sheets are only this one made smaller.</summary>
        const int Smallest = 512;
        /// <summary>The line round the shoals, m deep.</summary>
        const float ShoalLine = 6f;

        /// <summary>The chart packed with all its sizes (<see cref="Bc1"/>), row 0 = south (as Unity's textures).</summary>
        /// <param name="n">the largest, px a side</param>
        /// <param name="relief">the islands' heights are taken for a sheet of this size, n or less: a rough one is sooner made</param>
        public static byte[] Chart(WorldData w, int n, int relief, Engraving[] engravings, out Rose rose)
        {
            var place = rose = FindRose(w);
            var beasts = Place(w, rose, engravings);
            var noise = MakeNoise(MapHash.Hash((ulong)(uint)w.seed, 0x9A9E5UL));
            var main = new Mainland(w, Math.Min(n, 2048));
            var isles = WorldRelief.Raise(w, relief);
            var floor = WorldFloor.Of(w);
            for (int m = relief; m < n; m *= 2) isles = Each(isles, p => p.Twice());
            return Bc1.Pack(m =>
            {
                if (m < Smallest) return null;
                if (m < n) isles = Each(isles, p => p.Half());
                while (floor != null && floor.n > 1.5f * m) floor = floor.Half();
                return Paint(w, m, place, noise, main, isles, beasts, floor);
            }, n);
        }

        static WorldRelief.Patch[] Each(WorldRelief.Patch[] all, Func<WorldRelief.Patch, WorldRelief.Patch> make)
        {
            var to = new WorldRelief.Patch[all.Length];
            Parallel.For(0, all.Length, MapThreads.Options, i => to[i] = make(all[i]));
            return to;
        }

        static byte[] Paint(WorldData w, int n, Rose rose, byte[] noise, Mainland main, WorldRelief.Patch[] isles, List<Beast> beasts, WorldFloor floor,
            int left = 0, int bottom = 0, int size = 0, int[] nearby = null, Func<Mainland> getMainland = null)
        {
            if (size == 0) size = n;
            var s = new Sheet
            {
                n = n, left = left, bottom = bottom, size = size, pen = n / 4096f, k = n / w.size,
                hand = Hand.For(n), noise = noise, rgb = new byte[size * size * 3], land = new byte[size * size], dist = new byte[size * size],
            };
            var rings = WorldRaster.Mainland(w);
            WorldRaster.Fill(rings, w.size, n, s.land, 2, left, bottom, size);
            if (getMainland != null && Array.IndexOf(s.land, (byte)2) >= 0) main = getMainland();
            Coasts(rings, s);
            Colours(s, main);
            if (floor != null) Washes(w, s, floor, nearby);
            if (nearby == null) Parallel.For(0, isles.Length, MapThreads.Options, i => Isle(s, isles[i], floor));
            else foreach (var island in isles) Isle(s, island, floor);   // the washes of close islands can overlap
            if (floor != null) Rest(s, floor);
            foreach (var b in beasts) Draw(s, b);
            DrawWinds(s, rose);   // not over the beasts
            Frame(s);
            Wear(s, w.seed);
            return s.rgb;
        }

        /// <summary>Shared source data for tiles of the same chart. Used serially on workers.</summary>
        public sealed class Tiles
        {
            readonly WorldData world;
            readonly Rose rose;
            readonly byte[] noise;
            Mainland mainland;
            readonly List<Beast> beasts;
            readonly WorldFloor floor;
            readonly WorldRelief.Source[] islands;
            readonly Dictionary<(int level, int island), WorldRelief.Patch> relief = new Dictionary<(int, int), WorldRelief.Patch>();
            readonly Queue<(int level, int island)> raised = new Queue<(int, int)>();
            long reliefBytes;
            const long ReliefBudget = 64L * 1024 * 1024;

            public Tiles(WorldData world, Engraving[] engravings, Rose rose)
            {
                this.world = world;
                this.rose = rose;
                beasts = Place(world, rose, engravings);
                noise = MakeNoise(MapHash.Hash((ulong)(uint)world.seed, 0x9A9E5UL));
                floor = WorldFloor.Of(world);
                islands = new WorldRelief.Source[world.islands.Count];
                var terrain = new WorldSettings().terrain;
                Parallel.For(0, islands.Length, MapThreads.Options, i => islands[i] = new WorldRelief.Source(world.islands[i], terrain));
            }

            public byte[] PaintTile(int level, int left, int bottom, int size)
            {
                var patches = new List<WorldRelief.Patch>();
                var nearby = new List<int>();
                for (int i = 0; i < islands.Length; i++)
                {
                    var island = islands[i];
                    var area = island.Area(world.size, level);
                    if (area.x >= left + size || area.y >= bottom + size || area.x + area.side <= left || area.y + area.side <= bottom) continue;
                    nearby.Add(i);
                    var key = (level, i);
                    if (!relief.TryGetValue(key, out var patch))
                    {
                        patch = island.Raise(world.size, level, area);
                        long bytes = 16L * patch.res * patch.res;
                        if (bytes <= ReliefBudget)
                        {
                            while (reliefBytes + bytes > ReliefBudget)
                            {
                                var old = raised.Dequeue();
                                var evicted = relief[old];
                                reliefBytes -= 16L * evicted.res * evicted.res;
                                relief.Remove(old);
                            }
                            relief.Add(key, patch);
                            raised.Enqueue(key);
                            reliefBytes += bytes;
                        }
                    }
                    patches.Add(patch);
                }
                return Bc1.PackBase(Paint(world, level, rose, noise, mainland, patches.ToArray(), beasts, floor, left, bottom, size,
                    nearby.ToArray(), () => mainland ??= new Mainland(world)), size);
            }
        }

        /// <summary>Distance to the mainland's coast for the pixels near it.</summary>
        static void Coasts(float[][] rings, Sheet s)
        {
            float reach = Reach * s.pen, unit = 8f / s.pen;
            const int strips = 32;
            Parallel.For(0, strips, MapThreads.Options, q =>
            {
                int top = s.bottom + s.size * q / strips, end = s.bottom + s.size * (q + 1) / strips;
                for (int i = s.Index(s.left, top); i < s.Index(s.left, end); i++) s.dist[i] = 255;
                foreach (var r in rings)
                        for (int a = 0; a < r.Length; a += 2)
                        {
                            int b = a + 2 < r.Length ? a + 2 : 0;
                            float y0 = s.At(r[a + 1]) - 0.5f, y1 = s.At(r[b + 1]) - 0.5f;
                            int ya = Math.Max(top, (int)(Math.Min(y0, y1) - reach)), yb = Math.Min(end - 1, (int)(Math.Max(y0, y1) + reach));
                            if (ya > yb) continue;
                            float x0 = s.At(r[a]) - 0.5f, x1 = s.At(r[b]) - 0.5f, dx = x1 - x0, dy = y1 - y0, len2 = Math.Max(1e-6f, dx * dx + dy * dy);
                            int xa = Math.Max(s.left, (int)(Math.Min(x0, x1) - reach)), xb = Math.Min(s.Right - 1, (int)(Math.Max(x0, x1) + reach));
                            for (int y = ya; y <= yb; y++)
                                for (int x = xa; x <= xb; x++)
                                {
                                    float t = ((x - x0) * dx + (y - y0) * dy) / len2;
                                    t = t < 0f ? 0f : t > 1f ? 1f : t;
                                    float ex = x - x0 - dx * t, ey = y - y0 - dy * t, d2 = ex * ex + ey * ey;
                                    if (d2 >= reach * reach) continue;
                                    byte d = (byte)((float)Math.Sqrt(d2) * unit);
                                    int at = s.Index(x, y);
                                    if (d < s.dist[at]) s.dist[at] = d;
                                }
                        }
            });
        }

        /// <summary>Smooth noise that repeats, 0…255.</summary>
        static byte[] MakeNoise(ulong seed)
        {
            var t = new byte[Noise * Noise];
            var knots = new float[9][];   // the values between which it goes, by the cell's power of two
            for (int p = 3; p <= 8; p++)
            {
                int m = Noise >> p;
                knots[p] = new float[m * m];
                for (int k = 0; k < knots[p].Length; k++) knots[p][k] = (MapHash.Hash(seed ^ (ulong)(1 << p), (ulong)k) >> 40) / 16777216f;
            }
            Parallel.For(0, Noise, MapThreads.Options, y =>
            {
                for (int x = 0; x < Noise; x++)
                {
                    float v = 0f, amp = 0.5f;
                    for (int p = 8; p >= 3; p--, amp *= 0.6f) v += amp * Value(x, y, 1 << p, knots[p]);
                    t[y * Noise + x] = (byte)Math.Max(0f, Math.Min(255f, v * 210f));
                }
            });
            return t;

            float Value(int x, int y, int cell, float[] knot)
            {
                int m = Noise / cell, i = x / cell, j = y / cell;
                float u = (x % cell) / (float)cell, v = (y % cell) / (float)cell;
                u = u * u * (3f - 2f * u); v = v * v * (3f - 2f * v);
                int l = i % m, r = (i + 1) % m, a = j % m * m, b = (j + 1) % m * m;
                float p = knot[a + l] + (knot[a + r] - knot[a + l]) * u, q = knot[b + l] + (knot[b + r] - knot[b + l]) * u;
                return p + (q - p) * v;
            }
        }

        static void Colours(Sheet s, Mainland main)
        {
            int n = s.n, margin = (int)(n * Margin);
            var noise = s.noise;
            float rough = 0.035f * Math.Min(1f, s.pen);   // a small sheet has the paper's grain evened out
            Parallel.For(s.bottom, s.Top, MapThreads.Options, y =>
            {
                int v = (int)(y / s.pen);   // the paper as on a sheet of 4096
                uint row = (uint)y * 2654435761u + 12345u;
                for (int x = s.left; x < s.Right; x++)
                {
                    int i = s.Index(x, y), h = (int)(x / s.pen);
                    uint grain = (row ^ ((uint)x * 2246822519u)) * 3266489917u;
                    float fine = noise[(v & Noise - 1) * Noise + (h & Noise - 1)] / 255f - 0.5f;
                    float wide = noise[((v >> 2) + 311 & Noise - 1) * Noise + ((h >> 2) + 97 & Noise - 1)] / 255f - 0.5f;
                    float light = 1f + fine * 0.10f + wide * 0.22f + ((grain >> 24) / 255f - 0.5f) * rough;
                    // darker and browner to the sheet's edges
                    float edge = Math.Min(Math.Min(x, n - 1 - x), Math.Min(y, n - 1 - y)) / (n * 0.06f) + wide * 0.8f;
                    float worn = edge < 1f ? (1f - Math.Max(0f, edge)) * 0.3f : 0f;
                    // outside the frame bare paper: the mainland goes on past it
                    bool sheet = x >= margin && y >= margin && x < n - margin && y < n - margin, land = s.land[i] != 0;
                    bool near = sheet && s.dist[i] != 255;
                    float d = near ? s.dist[i] / 8f : 1000f;   // px of a sheet of 4096
                    Tint c;
                    if (!sheet) c = Ground;
                    else if (land)
                    {
                        c = Ground;
                        main.At((x + 0.5f) / n, (y + 0.5f) / n, 1f / n, out float high, out float steep, out float wood);
                        OnLand(ref c, s, h, v, high, steep, wood, 1f, near ? MapMath.Saturate((d * s.pen - s.hand.coast) * 0.5f) : 1f);
                    }
                    else
                    {
                        c = Sea;
                        c.To(Shoal, MapMath.Saturate(1f - d / 13f) * 0.55f);
                        c.To(Pen, MapMath.Saturate(1f - d / 6f) * 0.13f);
                    }
                    light *= 1f - worn;
                    c.r *= light; c.g *= light * (1f - worn * 0.25f); c.b *= light * (1f - worn * 0.6f);
                    if (near) c.To(Pen, MapMath.Saturate(s.hand.coast * 0.5f + 0.5f - d * s.pen) * 0.95f);
                    int q = i * 3;
                    s.rgb[q] = B(c.r); s.rgb[q + 1] = B(c.g); s.rgb[q + 2] = B(c.b);
                }
            });
        }

        struct Tint
        {
            public float r, g, b;
            public Tint(float r, float g, float b) { this.r = r; this.g = g; this.b = b; }
            public void To(Tint c, float a) { r += (c.r - r) * a; g += (c.g - g) * a; b += (c.b - b) * a; }
        }
        static readonly Tint Pen = new Tint(74f, 47f, 27f), Sea = new Tint(208f, 196f, 160f), Ground = new Tint(236f, 216f, 172f),
                             Wood = new Tint(126f, 124f, 78f), Shoal = new Tint(168f, 188f, 164f);

        /// <summary>What lies on the land: the woods as one flat wash, darker along its edge; the heights, each step one more wash
        /// of ink, with contour lines.</summary>
        /// <param name="steep">how fast the height goes, m a pixel</param>
        /// <param name="on">how much of the pixel is land</param>
        /// <param name="lines">how much of the contour lines is seen: none by the coast</param>
        static void OnLand(ref Tint c, Sheet s, int h, int v, float high, float steep, float wood, float on, float lines)
        {
            float blot = s.noise[((v << 1) + 53 & Noise - 1) * Noise + ((h << 1) + 611 & Noise - 1)] / 255f - 0.5f;
            float woods = MapMath.Saturate((wood - 0.42f) / 0.14f), rim = MapMath.Saturate(1f - Math.Abs(wood - 0.47f) / 0.07f);
            c.To(Wood, MapMath.Saturate(woods * (0.40f + 0.35f * blot) + rim * 0.12f) * on);
            for (float l = 200f; l < 900f && high > l - 5f; l += 150f) c.To(Pen, MapMath.Saturate((high - l) / 9f + 0.5f) * 0.115f * on);
            float step = s.hand.step;
            if (step <= 0f || lines <= 0f) return;
            int which = (int)(high / step + 0.5f);
            if (which == 0) return;
            bool main = (which & 1) == 0;
            float away = Math.Abs(high - which * step) / Math.Max(steep, step * 0.004f);
            c.To(Pen, MapMath.Saturate(s.hand.line * (main ? 1.25f : 0.8f) * 0.5f + 0.5f - away) * (main ? 0.62f : 0.42f) * lines * on);
        }

        /// <summary>The mainland's heights and woods. Only the world's edge, it has no passport (M22.1): these are made up, from
        /// how far the sea is and noise.</summary>
        sealed class Mainland
        {
            const int Coarse = 512;
            readonly int res;
            readonly float[] high, wood;

            public Mainland(WorldData w, int resolution = 2048)
            {
                res = resolution;
                high = new float[res * res];
                wood = new float[res * res];
                var cells = new byte[Coarse * Coarse];
                WorldRaster.Fill(WorldRaster.Mainland(w), w.size, Coarse, cells, 1);
                var water = new bool[cells.Length];
                for (int q = 0; q < cells.Length; q++) water[q] = cells[q] == 0;
                var inland = new float[cells.Length];
                DistanceField.Compute(water, Coarse, inland, new int[cells.Length]);
                float cell = w.size / Coarse;
                ulong seed = MapHash.Hash((ulong)(uint)w.seed, 0x3A1DUL);
                Parallel.For(0, res, MapThreads.Options, j =>
                {
                    for (int i = 0; i < res; i++)
                    {
                        float u = (i + 0.5f) / res, v = (j + 0.5f) / res, d = Sample(inland, Coarse, u, v) * cell;
                        if (d <= 0f || d > 1e6f) continue;
                        float x = u * w.size, z = v * w.size;
                        float hills = 0.55f + 0.7f * Noise2D.Fbm(seed, x / 16000f, z / 16000f, 4);
                        high[j * res + i] = Math.Max(0f, 900f * (1f - (float)Math.Exp(-d / 9000f)) * hills) * MapMath.Smoothstep(0f, 1500f, d);
                        wood[j * res + i] = MapMath.Smoothstep(-0.12f, 0.12f, Noise2D.Fbm(seed + 1, x / 14000f, z / 14000f, 3) + 0.3f) * MapMath.Smoothstep(200f, 700f, d);
                    }
                });
            }

            /// <summary>At a share of the side from the south-western corner; <paramref name="px"/> — a pixel of the sheet, a share too.</summary>
            public void At(float u, float v, float px, out float h, out float steep, out float woods)
            {
                h = Sample(high, res, u, v);
                woods = Sample(wood, res, u, v);
                float gx = Sample(high, res, u + px, v) - h, gy = Sample(high, res, u, v + px) - h;
                steep = (float)Math.Sqrt(gx * gx + gy * gy);
            }

            static float Sample(float[] a, int res, float u, float v)
            {
                float x = Math.Max(0f, Math.Min(res - 1.001f, u * res - 0.5f)), y = Math.Max(0f, Math.Min(res - 1.001f, v * res - 0.5f));
                int i = (int)x, j = (int)y, q = j * res + i;
                x -= i; y -= j;
                return (a[q] * (1f - x) + a[q + 1] * x) * (1f - y) + (a[q + res] * (1f - x) + a[q + res + 1] * x) * y;
            }
        }

        // ------------------------------------------------------------------ an island

        /// <summary>The depths as washes of colour, one a class of ships (M22.16; the user, 2026-12-28): m, down to here, and the wash.</summary>
        static readonly (float to, Tint wash)[] Depths =
        {
            (2f, new Tint(234f, 212f, 156f)),      // boats
            (4.6f, new Tint(182f, 204f, 160f)),    // and small craft
            (5.8f, new Tint(138f, 190f, 172f)),    // Pandora
            (8.1f, new Tint(110f, 164f, 170f)),    // Leopard
            (20f, new Tint(118f, 150f, 156f)),     // every ship
            (float.MaxValue, new Tint(148f, 160f, 150f)),
        };
        /// <summary>A pixel under an island's outline: still bare paper, the island's drawing says how much of it is water.</summary>
        const byte Bare = 4;

        /// <summary>The wash over the paper at a pixel.</summary>
        static Tint Wash(WorldFloor floor, int n, int x, int y)
        {
            float cell = floor.n / (float)n;   // of the floor in a px
            if (!floor.At((x + 0.5f) * cell, (y + 0.5f) * cell, out float depth, out float gx, out float gy)) return Depths[Depths.Length - 1].wash;
            float px = Math.Max(0.02f, (float)Math.Sqrt(gx * gx + gy * gy) * cell);
            var c = Depths[0].wash;
            for (int k = 0; k + 1 < Depths.Length; k++) c.To(Depths[k + 1].wash, MapMath.Saturate((depth - Depths[k].to) / px + 0.5f));
            return c;
        }

        static void Lay(ref Tint c, Tint wash) { c.r *= wash.r / Sea.r; c.g *= wash.g / Sea.g; c.b *= wash.b / Sea.b; }

        /// <summary>The sea by its depths, before the islands.</summary>
        static void Washes(WorldData w, Sheet s, WorldFloor floor, int[] nearby)
        {
            int n = s.n, margin = (int)(n * Margin);
            int count = nearby?.Length ?? w.islands.Count;
            for (int i = 0; i < count; i++)
                WorldRaster.Fill(w.islands[nearby == null ? i : nearby[i]].outline, w.size, n, s.land, Bare, s.left, s.bottom, s.size);
            int bottom = Math.Max(margin, s.bottom), top = Math.Min(n - margin, s.Top);
            int left = Math.Max(margin, s.left), right = Math.Min(n - margin, s.Right);
            if (bottom >= top || left >= right) return;
            Parallel.For(bottom, top, MapThreads.Options, y =>
            {
                for (int x = left; x < right; x++)
                    if (s.land[s.Index(x, y)] == 0) Wash(s, floor, x, y);
            });
        }

        static void Wash(Sheet s, WorldFloor floor, int x, int y)
        {
            int q = s.Index(x, y) * 3;
            var c = new Tint(s.rgb[q], s.rgb[q + 1], s.rgb[q + 2]);
            Lay(ref c, Wash(floor, s.n, x, y));
            s.rgb[q] = B(c.r); s.rgb[q + 1] = B(c.g); s.rgb[q + 2] = B(c.b);
        }

        /// <summary>What no island has drawn of its outline is water too.</summary>
        static void Rest(Sheet s, WorldFloor floor) => Parallel.For(s.bottom, s.Top, MapThreads.Options, y =>
        {
            for (int x = s.left; x < s.Right; x++)
            {
                int i = s.Index(x, y);
                if (s.land[i] != Bare) continue;
                Wash(s, floor, x, y);
                s.land[i] = 0;
            }
        });

        /// <summary>Shallow water: greener, a broken line round the shoals, dots where next to nothing floats.</summary>
        /// <param name="d">the sea's height, m</param>
        /// <param name="steep">m a px</param>
        /// <param name="on">share of land here</param>
        static void Shallow(ref Tint c, Sheet s, int x, int y, int h, int v, float d, float steep, float edge, float on)
        {
            float blot = s.noise[(v + 211 & Noise - 1) * Noise + (h + 401 & Noise - 1)] / 255f - 0.5f;
            c.To(Shoal, MapMath.Saturate((11f + d) / 8f) * (0.55f + 0.35f * blot) * (1f - on) * edge);
            if (on >= 0.02f || !s.hand.shoalLine) return;
            float away = Math.Abs(d + ShoalLine) / Math.Max(0.02f, steep);
            if ((x + 2 * y) / 5 % 2 == 0) c.To(Pen, MapMath.Saturate(s.hand.line * 0.5f + 0.5f - away) * 0.6f * edge);
            if (s.hand.dots && d > -4.2f && Dot(x, y)) c.To(Pen, 0.5f);
        }

        /// <param name="floor">null: the world keeps none, the island's own shoals are drawn</param>
        static void Isle(Sheet s, WorldRelief.Patch p, WorldFloor floor)
        {
            bool shoals = floor == null;
            int n = s.n, margin = (int)(n * Margin);
            float own = n / 8192f;   // the softness is in metres, down to what a pixel can show
            int originalSize = p.res;
            int halo = 10 + (int)Math.Ceiling(12.5f * own);
            if (s.size < n) p = p.Window(s.left, s.bottom, s.Right, s.Top, halo);
            int res = p.res;
            var land = WorldRelief.Blur(p.land, res, Math.Max(0.8f, Math.Min(1f, 0.7f + own)));
            var high = WorldRelief.Blur(p.high, res, Math.Max(0.8f, 1.5f * own));
            var wood = WorldRelief.Blur(p.wood, res, Math.Max(0.7f, 3.2f * own));
            var deep = WorldRelief.Blur(p.deep, res, Math.Max(0.7f, 1.2f * own));
            var round = WorldRelief.Blur(p.land, res, Math.Max(0.8f, 5f * own));
            // an island smaller than the pen stays a dot
            if (res == originalSize && (s.size == n || originalSize <= 128))
            {
                float most = 0f;
                for (int q = 0; q < land.Length; q++) most = Math.Max(most, land[q]);
                if (most < 0.7f && most > 0.01f) for (int q = 0; q < land.Length; q++) land[q] *= 0.7f / most;
            }

            for (int j = Math.Max(1, s.bottom - p.y0); j < Math.Min(res - 1, s.Top - p.y0); j++)
            {
                int y = p.y0 + j;
                if (y < margin || y >= n - margin) continue;
                int v = (int)(y / s.pen);
                for (int i = Math.Max(1, s.left - p.x0); i < Math.Min(res - 1, s.Right - p.x0); i++)
                {
                    int x = p.x0 + i, q = j * res + i;
                    if (x < margin || x >= n - margin || s.land[s.Index(x, y)] == 2) continue;
                    float f = land[q], d = deep[q];
                    if (f <= 0f && (d < -11f || !shoals) && round[q] <= 0.003f) continue;
                    int h = (int)(x / s.pen), at = s.Index(x, y) * 3;
                    float on = MapMath.Saturate((f - 0.42f) / 0.16f);
                    var c = new Tint(s.rgb[at], s.rgb[at + 1], s.rgb[at + 2]);
                    var paper = c;
                    if (!shoals && (on > 0f || s.land[s.Index(x, y)] == Bare))
                    {
                        // the land goes on the paper, the wash only on the water beside it
                        var wash = Wash(floor, n, x, y);
                        if (s.land[s.Index(x, y)] == Bare) { Lay(ref c, wash); s.land[s.Index(x, y)] = 0; }
                        else paper = new Tint(c.r * Sea.r / wash.r, c.g * Sea.g / wash.g, c.b * Sea.b / wash.b);
                    }
                    if (on < 1f)
                    {
                        float edge = MapMath.Saturate((Math.Min(Math.Min(i, res - 1 - i), Math.Min(j, res - 1 - j)) - 1) / 8f);   // a shoal wider than the patch fades out
                        if (shoals)
                        {
                            float gx = (deep[q + 1] - deep[q - 1]) * 0.5f, gy = (deep[q + res] - deep[q - res]) * 0.5f;
                            Shallow(ref c, s, x, y, h, v, d, (float)Math.Sqrt(gx * gx + gy * gy), edge, on);
                        }
                        c.To(Pen, round[q] * (1f - on) * 0.16f);
                    }
                    if (on > 0f)
                    {
                        // the ground on the same paper: its light and stains stay
                        if (shoals) paper = c;
                        c.To(new Tint(paper.r * Ground.r / Sea.r, paper.g * Ground.g / Sea.g, paper.b * Ground.b / Sea.b), on);
                        float gx = (high[q + 1] - high[q - 1]) * 0.5f, gy = (high[q + res] - high[q - res]) * 0.5f;
                        OnLand(ref c, s, h, v, high[q], (float)Math.Sqrt(gx * gx + gy * gy), wood[q], on, MapMath.Saturate((f - 0.75f) / 0.2f));
                        if (on > 0.5f) s.land[s.Index(x, y)] = 1;
                    }
                    if (Math.Abs(f - 0.5f) < 0.45f)
                    {
                        float gx = (land[q + 1] - land[q - 1]) * 0.5f, gy = (land[q + res] - land[q - res]) * 0.5f;
                        float away = Math.Abs(f - 0.5f) / Math.Max(0.03f, (float)Math.Sqrt(gx * gx + gy * gy));
                        c.To(Pen, MapMath.Saturate(s.hand.coast * 0.5f + 0.5f - away) * 0.95f);
                    }
                    s.rgb[at] = B(c.r); s.rgb[at + 1] = B(c.g); s.rgb[at + 2] = B(c.b);
                }
            }
        }

        /// <summary>The shoals are dotted: one pixel in every square of 6, anywhere in it.</summary>
        static bool Dot(int x, int y)
        {
            ulong a = MapHash.Hash((ulong)(x / 6), (ulong)(y / 6));
            return x % 6 == (int)(a % 6) && y % 6 == (int)(a / 6 % 6);
        }

        static byte B(float v) => (byte)(v < 0f ? 0f : v > 255f ? 255f : v);

        // ------------------------------------------------------------------ the rose and the frame

        /// <summary>The dial's radius to the tips of its compass points, share of the sheet's side (the user, 2026-12-24).</summary>
        const float DialRadius = 0.108f;

        /// <summary>Where the sea is widest.</summary>
        static Rose FindRose(WorldData w)
        {
            var best = new Rose();
            float half = w.size * 0.5f;
            for (int j = 1; j < 50; j++)
                for (int i = 1; i < 50; i++)
                {
                    float x = (i / 50f - 0.5f) * w.size, z = (j / 50f - 0.5f) * w.size;
                    float room = Math.Min(half - Math.Abs(x), half - Math.Abs(z)) - w.size * 0.03f;
                    foreach (var isl in w.islands) room = Math.Min(room, Dist(isl.x - x, isl.z - z) - isl.radius);
                    for (int a = 0; a < w.mainland.Length && room > best.radius; a += 2) room = Math.Min(room, Dist(w.mainland[a] - x, w.mainland[a + 1] - z));
                    if (room > best.radius && !Inside(w.mainland, x, z)) best = new Rose { x = x, z = z, radius = room };
                }
            best.radius = Math.Min(best.radius * 0.94f, w.size * DialRadius);
            return best;
        }

        static float Dist(float x, float z) => (float)Math.Sqrt(x * x + z * z);

        static bool Inside(float[] ring, float x, float z)
        {
            bool inside = false;
            for (int a = 0, b = ring.Length - 2; a < ring.Length; b = a, a += 2)
                if (ring[a + 1] > z != ring[b + 1] > z && x < ring[a] + (ring[b] - ring[a]) * (z - ring[a + 1]) / (ring[b + 1] - ring[a + 1])) inside = !inside;
            return inside;
        }

        static void DrawWinds(Sheet s, Rose rose)
        {
            float cx = s.At(rose.x), cy = s.At(rose.z), R = rose.radius * s.k;
            if (R < 12f * s.pen) return;
            for (int q = 0; q < 32; q++)   // the lines of the winds over the whole sea
            {
                double a = q * Math.PI / 16;
                float dx = (float)Math.Sin(a), dy = (float)Math.Cos(a);
                s.Line(cx + dx * R, cy + dy * R, cx + dx * s.n * 1.5f, cy + dy * s.n * 1.5f, 1.4f, q % 4 == 0 ? 0.24f : 0.13f, true);
            }
        }

        static void Frame(Sheet s)
        {
            int n = s.n;
            float a = n * 0.008f, b = n * 0.0125f, c = n * Margin;
            foreach (var (at, width) in new[] { (a, 3f), (b, 2f), (c, 1.4f) })
            {
                float e = n - 1 - at;
                Side(at, at, e, at, width); Side(at, e, e, e, width); Side(at, at, at, e, width); Side(e, at, e, e, width);
            }
            float step = (n - 2 * a) / 40f;   // every 5 km another colour, as the degrees of a chart
            for (int q = 0; q < 40; q += 2)
            {
                int from = (int)(a + q * step), to = (int)Math.Ceiling(a + (q + 1) * step);
                Band(from, to, (int)a, (int)b, false);
                Band(from, to, n - (int)b, n - (int)a, false);
                Band(from, to, (int)a, (int)b, true);
                Band(from, to, n - (int)b, n - (int)a, true);
            }

            void Band(int from, int to, int low, int high, bool upright)
            {
                for (int t = Math.Max(from, upright ? s.bottom : s.left); t < Math.Min(to, upright ? s.Top : s.Right); t++)
                    for (int d = Math.Max(low, upright ? s.left : s.bottom); d < Math.Min(high, upright ? s.Right : s.Top); d++)
                        s.Ink(upright ? d : t, upright ? t : d, 0.7f);
            }

            void Side(float x0, float y0, float x1, float y1, float width) => s.Line(x0, y0, x1, y1, width, 0.85f);
        }
    }
}
