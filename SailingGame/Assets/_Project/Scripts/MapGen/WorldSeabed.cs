using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using static SailingGame.MapGen.SeabedFields;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The career world's floor (#362), made before anything stands on it: an island arc that shuts an inner sea off,
    /// three plateaus, a drowned isthmus, fields of reefs, the mainland (<see cref="WorldMainland"/>). Heights in m over
    /// a grid of 250 m; lengths here in km. Same seed = same floor.
    /// </summary>
    public sealed class WorldSeabed
    {
        public const int N = 1600;
        /// <summary>Side of a cell and of the world, km.</summary>
        public const float C = 0.25f, Side = N * C;

        /// <summary>Height over the sea, m; row i is y.</summary>
        public float[] height;
        /// <summary>1: the plateau in the inner sea, 2 and 3: those in the ocean, 0: none.</summary>
        public byte[] plateau;
        /// <summary>1: surely the ocean, 2: surely the inner sea, 0: between them.</summary>
        public byte[] zone;
        public byte[] mark;
        /// <summary>Where the wind comes from, a unit vector.</summary>
        public float windX, windY;
        /// <summary>Ports of nobody along the great river, km.</summary>
        public readonly List<(float x, float y)> havens = new List<(float, float)>();
        /// <summary>The middle of the island arc, km, and the way from the mainland out to the ocean, a unit vector.</summary>
        public float arcX, arcY, outX, outY;

        /// <summary>What <see cref="mark"/> says: three places, and what the shore is made of.</summary>
        public const byte Mouth = 1, City = 2, Mine = 3, Marsh = 4, Spit = 5, Land = 6;

        // the bent coordinates and the noises that all the shapes share
        float[] X, Y, n60, n35, n30, n8, n5;

        /// <param name="attempt">another floor for the same seed, when nobody could live on the first</param>
        public static WorldSeabed Make(int seed, int attempt = 0)
        {
            var w = new WorldSeabed();
            ulong root = MapHash.Hash((ulong)(uint)seed, MapStream.Seabed, MapStream.World);
            w.Build(attempt == 0 ? root : MapHash.Hash(root, 0xA77E0000UL + (ulong)attempt));
            w.Turn(seed);
            w.FillLakes();
            w.X = w.Y = w.n60 = w.n35 = w.n30 = w.n8 = w.n5 = null;
            return w;
        }

        void Build(ulong root)
        {
            var r = new MapRandom(MapHash.Hash(root, 1));
            // every noise from its own stream, a few at a time: a short wave takes 32 MB while it is made
            var list = new (float wave, float beta)[]
            {
                (90, 1.9f), (14, 1.5f), (90, 1.9f), (14, 1.5f), (60, 1.9f), (35, 1.9f), (30, 1.9f), (9, 1.3f), (4.5f, 1.2f),
                (70, 1.9f), (120, 1.9f), (45, 1.6f), (45, 1.9f), (14, 1.4f), (150, 1.9f), (26, 1.7f),
            };
            var made = new float[list.Length][];
            int most = MapThreads.Options.MaxDegreeOfParallelism;
            Parallel.For(0, list.Length, new ParallelOptions { MaxDegreeOfParallelism = most < 0 ? 8 : Math.Min(8, most), CancellationToken = MapThreads.Options.CancellationToken },
                k => made[k] = Noise(MapHash.Hash(root, 100, (ulong)k), N, C, list[k].wave, list[k].beta));
            n60 = made[4]; n35 = made[5]; n30 = made[6]; n8 = made[7]; n5 = made[8];
            float[] deep70 = made[9], n120 = made[10], n45 = made[11], bars = made[12], n14 = made[13], n150 = made[14], vale = made[15];
            X = new float[N * N]; Y = new float[N * N];
            Rows(N, i =>
            {
                for (int j = 0, k = i * N; j < N; j++, k++)
                {
                    X[k] = j * C + 11f * made[0][k] + 1.6f * made[1][k];
                    Y[k] = i * C + 11f * made[2][k] + 1.6f * made[3][k];
                }
            });

            float wa = r.Range(0.2f, 1.1f) * r.Sign();     // from the ocean; y grows away from the mainland
            windX = (float)Math.Sin(wa); windY = (float)Math.Cos(wa);
            height = new float[N * N];
            plateau = new byte[N * N]; zone = new byte[N * N];

            // the island arc: a bent ridge; one end is a drowned isthmus, the other a wide strait
            float cx = 200f + r.Range(-35f, 35f), cy = r.Range(30f, 55f), a = r.Range(125f, 160f), b = r.Range(165f, 215f);
            arcX = cx; arcY = cy; outX = 0f; outY = 1f;
            bool swap = r.Chance(0.5f);
            float isthmus = swap ? (float)Math.PI : 0f, open = swap ? 0f : (float)Math.PI;
            var knots = new float[15]; var tops = new float[15];
            for (int k = 0; k < 15; k++) { knots[k] = -0.3f + k * ((float)Math.PI + 0.6f) / 14f; tops[k] = r.Range(-900f, -90f); }
            var D = new float[N * N]; var th = new float[N * N];
            Rows(N, i =>
            {
                for (int k = i * N; k < (i + 1) * N; k++)
                {
                    float px = (X[k] - cx) / a, py = (Y[k] - cy) / b, rr = Hypot(px, py) + 1e-4f;
                    float d = D[k] = (rr - 1f) * rr / (Hypot((X[k] - cx) / (a * a), (Y[k] - cy) / (b * b)) + 1e-6f);
                    float t = th[k] = (float)Math.Atan2(py, px);
                    float crest = Interp(t, knots, tops), shut = Math.Abs(t - isthmus);
                    crest += (-14f - crest) * (1f - Step(0.28f, 0.5f, shut));
                    crest += (-1300f - crest) * (1f - Step(0.2f, 0.4f, Math.Abs(t - open)));
                    float wide = 12f + 13f * (1f - Step(0.25f, 0.6f, shut)), flat = Math.Max(Math.Abs(d) - 0.55f * wide, 0f);
                    float trench = (d - 34f) / 11f, side = flat / (d > 0f ? 8f : 13f);
                    height[k] = Math.Max(-2200f + 260f * deep70[k] - 1100f * Exp(-trench * trench), crest - 2300f * (1f - Exp(-side * side)));
                }
            });

            var fields = Islands(ref r, cx, cy, a, b);
            Plateaus(ref r, cx, cy, b);

            // the mainland with its shelf and the broken reef on the shelf's edge
            var d0 = new float[N * N];                     // no bay reaches the map's back edge
            Rows(N, i => { for (int k = i * N; k < (i + 1) * N; k++) d0[k] = Math.Min(Y[k] - 36f - 11f * n120[k] - 3f * n45[k], i * C - 20f - 2f * n30[k]); });
            var shore = new WorldMainland(MapHash.Hash(root, 2), d0, D, n8, n5, bars, n14, cx, a);
            var W = new float[N * N];
            Rows(N, i =>
            {
                for (int j = 0, k = i * N; j < N; j++, k++)
                {
                    float d = shore.off[k], delta = Hypot(j * C - shore.apex.x, i * C - shore.apex.y) / 45f;
                    if (D[k] > 34f) zone[k] = 1; else if (D[k] < -16f && d > 0f) zone[k] = 2;
                    float w = W[k] = Clamp(20f + 15f * n150[k] + 10f * Exp(-delta * delta), 5f, 55f);
                    if (d < 0f) { height[k] = shore.ground[k]; continue; }
                    float shelf = -3f - 20f * Clamp(d / w, 0f, 1f) - 2300f * Step(0f, 24f, d - w);
                    float edge = w > 11f && n35[k] > -0.55f && n8[k] > -0.7f ? Step(-4.5f, -3f, d - w) * (1f - Step(-1.6f, -0.6f, d - w)) : 0f;
                    if (edge > 0.5f) shelf = n5[k] > 1.9f ? 0.2f : -1.4f;
                    // the valleys that the sea has filled lie deeper than its shelf there
                    height[k] = Math.Max(height[k], shore.ground[k] > -90f && d > 0f ? Clamp(shore.ground[k], -7.5f, -0.8f) : shelf);
                }
            });

            int alone = r.Range(6, 10);                    // lone islands in the ocean
            for (int q = 0; q < alone; q++)
            {
                float x0 = r.Range(15f, 385f), y0 = r.Range(110f, 385f), R = r.Range(1f, 2.4f), turn = r.Range(0f, 3f), along = r.Range(1f, 1.7f), low = r.Range(0.3f, 1.6f);
                if (height[(int)(y0 / C) * N + (int)(x0 / C)] < -1500f) Cone(x0, y0, R, 150f, turn, along, low);
            }

            Reefs(D, th, isthmus, fields, vale);
            shore.Finish(height, W, plateau);
            mark = shore.mark;
            foreach (var p in shore.havens) havens.Add((p.x, p.y));
        }

        /// <summary>A volcano with its shelf: R its radius, H its height, long its length by its width.</summary>
        void Cone(float x0, float y0, float R, float H, float turn, float along, float shelf)
        {
            int k = (int)((R * 6f + 42f) / C), i0 = (int)(y0 / C), j0 = (int)(x0 / C);   // the coordinates are bent by up to some 35 km
            float c = (float)Math.Cos(turn), s = (float)Math.Sin(turn), rough = 0.26f * Math.Min(1f, 6f / R);
            var at = new[] { 0f, 0.55f, 1f, 1f + shelf, 1.6f + shelf, 3.2f + shelf };
            var to = new[] { H, H * 0.35f, 0f, -16f, -350f, -2400f };
            int from = Math.Max(0, i0 - k), end = Math.Min(N, i0 + k), left = Math.Max(0, j0 - k), right = Math.Min(N, j0 + k);
            if (from >= end) return;
            Parallel.For(from, end, MapThreads.Options, i =>
            {
                for (int q = i * N + left; q < i * N + right; q++)
                {
                    float dx = X[q] - x0, dy = Y[q] - y0, u = dx * c + dy * s, v = -dx * s + dy * c;
                    float d = Hypot(u / along, v) / R + rough * n8[q] + 0.12f * n30[q];
                    if (d < at[5]) height[q] = Math.Max(height[q], Interp(d, at, to));
                }
            });
        }

        /// <summary>A gap of the arc overgrown with reefs: its middle's angle, half its length, its depth, its place across, km a radian.</summary>
        struct Field { public float t, half, deep, off, speed; }

        List<Field> Islands(ref MapRandom r, float cx, float cy, float a, float b)
        {
            const float Pi = (float)Math.PI;
            var fields = new List<Field>();
            float first = (float)Math.Asin(Clamp((62f - cy) / b, 0.03f, 0.3f));   // the arc comes up to the shelf at both ends
            (float x, float y, float turn) Along(float t, float off)
            {
                float nx = (float)Math.Cos(t) / a, ny = (float)Math.Sin(t) / b, l = Hypot(nx, ny);
                return (cx + a * (float)Math.Cos(t) + nx / l * off, cy + b * (float)Math.Sin(t) + ny / l * off, (float)Math.Atan2(b * Math.Cos(t), -a * Math.Sin(t)));
            }
            float Speed(float t) => Hypot(a * (float)Math.Sin(t), b * (float)Math.Cos(t));

            var great = new List<float>();                 // the arc's one or two larger islands
            for (int k = r.Range(1, 3); k > 0; k--) great.Add(r.Range(0.6f, Pi - 0.6f));
            great.Sort();
            int wides = 0;
            for (float t = first; t < Pi - first;)         // volcanoes on the crest, in clusters with straits between
            {
                float speed = Speed(t), R = Exp(r.Range(0f, 1.05f)), along = r.Range(1.1f, 1.8f);
                if (great.Count > 0 && t > great[0]) { R = r.Range(4f, 5f); great.RemoveAt(0); }
                t += R * along / speed;
                var p = Along(t, r.Range(-4f, 4f));
                Cone(p.x, p.y, R, 170f * (float)Math.Pow(R, 0.9), p.turn + r.Range(-0.4f, 0.4f), along, r.Range(0.2f, 0.9f));
                for (int k = r.Range(2, 6); k > 0; k--)
                {
                    float q = r.Range(0f, 2f * Pi), far = R * r.Range(1.4f, 2.2f) + 3f;
                    Cone(p.x + (float)Math.Cos(q) * far, p.y + (float)Math.Sin(q) * far, r.Range(0.5f, 1.4f), 90f, r.Range(0f, 3f), r.Range(1f, 1.8f), r.Range(0.4f, 1.4f));
                }
                bool strait = r.Chance(0.26f) || t > 1.7f && wides == 0;
                if (strait) wides++;
                float gap = strait ? r.Range(14f, 23f) : r.Range(4f, 10f);
                if (!strait && r.Chance(0.6f))
                    fields.Add(new Field { t = t + (R * along + gap / 2f) / speed, half = r.Range(9f, 17f), deep = r.Range(9f, 15f), off = r.Range(-3f, 6f), speed = speed });
                t += (R * along + gap) / speed;
            }
            float t0 = r.Range(0.7f, 1.5f);
            for (float t = t0; t < t0 + 0.9f; t += r.Range(8f, 20f) / Speed(t))   // an older, low outer row on a part of it
            {
                var p = Along(t, r.Range(19f, 26f));
                Cone(p.x, p.y, r.Range(1f, 2.7f), 70f, p.turn, r.Range(1f, 1.9f), r.Range(0.8f, 1.9f));
            }
            return fields;
        }

        /// <summary>Flat, shallow, steep-edged, often with a deep canyon let in; reefs and keys on the windward edge.</summary>
        void Plateaus(ref MapRandom r, float cx, float cy, float b)
        {
            for (byte which = 1; which <= 3; which++)
            {
                float x0 = which == 1 ? cx + r.Range(-35f, 35f) : which == 2 ? r.Range(62f, 95f) : r.Range(305f, 338f);
                float y0 = which == 1 ? cy + b * r.Range(0.42f, 0.55f) : r.Range(312f, 340f);
                float size = which == 1 ? r.Range(30f, 42f) : r.Range(38f, 50f), turn = r.Range(0f, (float)Math.PI), thin = r.Range(0.5f, 0.75f);
                float curve = 0.012f * r.Range(-1f, 1f), aside = r.Range(-0.2f, 0.2f) * size;
                bool canyon = r.Chance(0.6f);
                float c = (float)Math.Cos(turn), s = (float)Math.Sin(turn);
                var e = new float[N * N];
                Rows(N, i =>
                {
                    for (int k = i * N; k < (i + 1) * N; k++)
                    {
                        float dx = X[k] - x0, dy = Y[k] - y0, p = dx * c + dy * s, q = -dx * s + dy * c;
                        float v = (1f - Hypot(p / size, q / (size * thin))) * size * 0.8f + 5.5f * n60[k] + 3f * n30[k];
                        if (canyon) v = Math.Min(v, Math.Max(Math.Abs(q - curve * p * p - aside) - Clamp(4f + 0.13f * (p + size * 0.3f), 0f, 9f), -(p + size * 0.25f)));
                        e[k] = v;
                    }
                });
                // the noise may eat a plateau up: it is raised until a nation has room on it
                int least = (int)((which == 1 ? 1700f : 2200f) / (C * C)), had = 0;
                foreach (float v in e) if (v > -1f) had++;
                if (had < least)
                {
                    var sorted = (float[])e.Clone();
                    Array.Sort(sorted);
                    float lift = Math.Min(8f, -1f - sorted[sorted.Length - least]);
                    for (int k = 0; k < e.Length; k++) e[k] += lift;
                }
                byte id = which;
                var ax = new[] { -14f, -4f, 0f, 1.5f, 9f }; var ay = new[] { -2400f, -700f, -26f, -9f, -6f };
                Rows(N, i =>
                {
                    for (int j = 0, k = i * N; j < N; j++, k++)
                    {
                        float v = e[k];
                        if (v < -14f) continue;
                        float gx = e[i * N + Math.Min(N - 1, j + 1)] - e[i * N + Math.Max(0, j - 1)], gy = e[Math.Min(N - 1, i + 1) * N + j] - e[Math.Max(0, i - 1) * N + j];
                        float face = -(gx * windX + gy * windY) / (Hypot(gx, gy) + 1e-6f);
                        float top = Interp(v, ax, ay) - (v > 0f ? 2.2f * n8[k] : 0f);
                        float rim = Step(0.4f, 1.4f, v) * (1f - Step(2.6f, 4.6f, v)) * Step(-0.1f, 0.5f, face);
                        top += (0.45f * n35[k] + 0.85f * n8[k] > 0.55f ? 32f : n8[k] > -0.75f ? 6.5f : 0f) * rim;       // keys, or a broken reef
                        if (v > 5f && 0.6f * n30[k] + 0.9f * n8[k] > 1.75f) top = 6f + 6f * n30[k] + 3f * n8[k];        // low inner islands
                        height[k] = Math.Max(height[k], top);
                        if (v > -1f) plateau[k] = id;
                    }
                });
            }
        }

        /// <summary>Fields of reefs across gaps of the arc and all along the drowned isthmus, with a labyrinth of drowned
        /// valleys; and reefs wherever the ground comes near the surface, thick in the middle, loose at the rim.</summary>
        void Reefs(float[] D, float[] th, float isthmus, List<Field> fields, float[] vale)
        {
            var ax = new[] { 0f, 0.8f, 1f, 1.25f, 1.8f }; var ay = new[] { -5.2f, -6.2f, -12f, -60f, -2400f };
            Rows(N, i =>
            {
                for (int j = 0, k = i * N; j < N; j++, k++)
                {
                    float inside = Math.Max(Math.Abs(th[k] - isthmus) / 0.47f, Math.Abs(D[k]) / 15f);
                    foreach (var f in fields) inside = Math.Min(inside, Hypot((th[k] - f.t) * f.speed / f.half, (D[k] - f.off) / f.deep));
                    inside = Math.Min(inside, 9f) + 0.16f * n30[k] + 0.07f * n8[k];
                    int l = Math.Max(0, j - 1), rgt = Math.Min(N - 1, j + 1), up = Math.Max(0, i - 1), dn = Math.Min(N - 1, i + 1);
                    float gx = (vale[i * N + rgt] - vale[i * N + l]) / ((rgt - l) * C), gy = (vale[dn * N + j] - vale[up * N + j]) / ((dn - up) * C);
                    float off = Math.Abs(vale[k]) / (Hypot(gx, gy) + 0.02f);    // km from a valley's middle
                    float breadth = 0.75f + 0.35f * n30[k], h = height[k];
                    if (inside < 1.8f)
                    {
                        float ground = Interp(inside, ax, ay) - 1.1f * n8[k];
                        if (off < breadth) ground = Math.Min(ground, -9.5f - 2f * (1f - off / Math.Max(breadth, 0.1f)));
                        h = Math.Max(h, ground);
                    }
                    float heart = inside < 0.95f ? off > breadth + 0.25f ? 0.75f : 0f
                                                 : Step(-75f, -28f, h) * (1f - Step(-6f, -3f, h)) * Step(-0.5f, 0.9f, n35[k]);
                    float patch = n5[k] + 0.5f * n8[k] + 1.5f * heart;
                    if (h < -3f && heart > 0.05f && patch > 1.75f) h = patch > 3.7f ? 3f : -1.5f;
                    if (h < 0f && h > -60f) h = Math.Min(h + 1.2f * n5[k], -0.3f);
                    height[k] = h;
                }
            });
        }

        /// <summary>The mainland may lie on any side, and the world may be mirrored.</summary>
        void Turn(int seed)
        {
            bool mirror = (seed & 1) == 0;
            int turns = (seed >> 1) & 3;
            T[] All<T>(T[] src)
            {
                var dst = new T[N * N];
                Rows(N, i =>
                {
                    for (int j = 0; j < N; j++)
                    {
                        int a = i, b = j;
                        for (int q = 0; q < turns; q++) { int t = a; a = b; b = N - 1 - t; }
                        dst[i * N + j] = src[a * N + (mirror ? N - 1 - b : b)];
                    }
                });
                return dst;
            }
            height = All(height); plateau = All(plateau); zone = All(zone); mark = All(mark);
            void Way(ref float x, ref float y)
            {
                if (mirror) x = -x;
                for (int q = 0; q < turns; q++) { float t = x; x = y; y = -t; }
            }
            void Place(ref float x, ref float y)
            {
                if (mirror) x = Side - C - x;
                for (int q = 0; q < turns; q++) { float t = x; x = y; y = Side - C - t; }
            }
            Way(ref windX, ref windY);
            Way(ref outX, ref outY);
            Place(ref arcX, ref arcY);
            for (int k = 0; k < havens.Count; k++)
            {
                var (x, y) = havens[k];
                Place(ref x, ref y);
                havens[k] = (x, y);
            }
        }

        /// <summary>Waters inside the mainland that no ship reaches become land.</summary>
        void FillLakes()
        {
            var land = new bool[N * N];
            for (int k = 0; k < land.Length; k++) land[k] = height[k] > 0f;
            var size = Label(land, N, N, false, out var lab);
            var free = new bool[N * N];
            for (int k = 0; k < free.Length; k++) free[k] = !(land[k] && size[lab[k]] * C * C > 500f);
            Label(free, N, N, false, out var part);
            var edge = new HashSet<int>();
            for (int k = 0; k < N; k++) { edge.Add(part[k]); edge.Add(part[(N - 1) * N + k]); edge.Add(part[k * N]); edge.Add(part[k * N + N - 1]); }
            for (int k = 0; k < free.Length; k++) if (free[k] && !edge.Contains(part[k]) && mark[k] == Land) height[k] = 5f;
        }
    }
}
