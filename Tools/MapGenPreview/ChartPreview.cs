using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SailingGame.MapGen;

namespace MapGenPreview
{
    /// <summary>The career's paper map (MECHANICS.md M22.7, #304): its picture, and the ways by sea checked against the coasts.</summary>
    static class ChartPreview
    {
        static string Folder => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../Screenshots/MapGen/Chart"));

        static readonly WorldMapPainter.Engraving[] Engravings = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "../../../../../SailingGame/Assets/_Project/Art/CareerDial/Resources/CareerChart"), "*.bytes")
            .OrderBy(f => f, StringComparer.Ordinal).Select(f => new WorldMapPainter.Engraving(Path.GetFileNameWithoutExtension(f), File.ReadAllBytes(f))).ToArray();

        /// <summary>The chart as a whole and a piece of it in its own pixels.</summary>
        public static int Charts(int first, int count)
        {
            for (int seed = first; seed < first + count; seed++)
            {
                var w = WorldGenerator.Generate(seed, new WorldSettings());
                var t = Stopwatch.StartNew();
                const int n = 8192;
                foreach (var (size, relief) in new[] { (2048, 1024), (2048, 1024) })
                {
                    t.Restart();
                    WorldMapPainter.Chart(w, size, relief, Engravings, out _);
                    Console.WriteLine($"seed {seed}: {size} by {relief} in {t.ElapsedMilliseconds} ms");
                }
                t.Restart();
                var packed = WorldMapPainter.Chart(w, n, n, Engravings, out var rose);   // as the game shows it
                Console.WriteLine($"  the fine one in {t.ElapsedMilliseconds} ms, {packed.Length >> 20} MB, rose {rose.radius / 1000f:F1} km");
                // every size by itself, as the zoom shows them
                for (int m = n, at = 0; m >= 1024; at += m * m / 2, m /= 2)
                {
                    var level = new byte[m * m / 2];
                    Array.Copy(packed, at, level, 0, level.Length);
                    var size = new Image(m, m);
                    for (int y = 0; y < m; y++)
                        for (int x = 0; x < m; x++) { var (r, g, b) = Bc1.Read(level, m, x, m - 1 - y); size.Set(x, y, r, g, b); }
                    size.Save(Path.Combine(Folder, $"chart_{seed}_{m}.png"));
                }
                var big = w.islands.OrderByDescending(i => i.radius).First();
                int cx = (int)((big.x / w.size + 0.5f) * n), cy = (int)((big.z / w.size + 0.5f) * n);
                var near = new Image(1200, 800);
                for (int y = 0; y < 800; y++)
                    for (int x = 0; x < 1200; x++)
                    {
                        int px = Math.Clamp(cx - 600 + x, 0, n - 1), py = Math.Clamp(cy + 400 - y, 0, n - 1);
                        var (r, g, b) = Bc1.Read(packed, n, px, py);
                        near.Set(x, y, r, g, b);
                    }
                near.Save(Path.Combine(Folder, $"chart_{seed}_near.png"));
            }
            Console.WriteLine(Folder);
            return 0;
        }

        /// <summary>Between all the ports, and from random points to random points: no way may touch a coast.</summary>
        public static int Routes(int first, int count)
        {
            int bad = 0;
            var lines = new string[count];
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 5 }, q =>
            {
                var w = WorldGenerator.Generate(first + q, new WorldSettings());
                var t = Stopwatch.StartNew();
                var route = new WorldRoute(w);
                long made = t.ElapsedMilliseconds;
                var coast = new Coast(w);
                int ways = 0, none = 0, crossed = 0;
                double slowest = 0, sum = 0, bends = 0;
                var legs = new List<double>();
                void Try(float x0, float z0, float x1, float z1, bool port, out double length)
                {
                    t.Restart();
                    var way = route.Find(x0, z0, x1, z1);
                    double ms = t.Elapsed.TotalMilliseconds;
                    slowest = Math.Max(slowest, ms); sum += ms; ways++;
                    length = 0;
                    if (way == null) { none++; return; }
                    bends += way.Count - 2;
                    // a port's own anchorage must be reached itself, not some place near it
                    if (port && (way[0] != (x0, z0) || way[^1] != (x1, z1))) none++;
                    bool hit = false;
                    for (int i = 1; i < way.Count; i++)
                    {
                        length += Math.Sqrt(Math.Pow(way[i].x - way[i - 1].x, 2) + Math.Pow(way[i].z - way[i - 1].z, 2));
                        hit |= coast.Crosses(way[i - 1], way[i]);
                    }
                    if (hit) crossed++;
                }
                foreach (var a in w.ports)
                {
                    double nearest = double.MaxValue;
                    foreach (var b in w.ports)
                    {
                        if (a == b) continue;
                        Try(a.site.anchorX, a.site.anchorZ, b.site.anchorX, b.site.anchorZ, true, out double l);
                        nearest = Math.Min(nearest, l);
                    }
                    legs.Add(nearest);
                }
                var r = new Random(first + q);
                float Any() => (r.NextSingle() - 0.5f) * w.size;
                for (int i = 0; i < 200; i++) Try(Any(), Any(), Any(), Any(), false, out _);
                legs.Sort();
                if (none + crossed > 0) System.Threading.Interlocked.Increment(ref bad);
                lines[q] = $"seed {w.seed}: grid {made} ms, {ways} ways, {sum / ways:F0} ms each, slowest {slowest:F0}, {bends / ways:F1} bends; nearest port {legs[0] / 1000:F1}/{legs[legs.Count / 2] / 1000:F1}/{legs[^1] / 1000:F1} km (min/median/max); no way {none}, crossed land {crossed}{(none + crossed > 0 ? "   <-- BAD" : "")}";
            });
            foreach (var l in lines) Console.WriteLine(l);
            Console.WriteLine($"{bad} of {count} bad");
            return bad == 0 ? 0 : 1;
        }

        /// <summary>The coasts' own lines, not the routes' grid, by squares of 1 km.</summary>
        sealed class Coast
        {
            readonly Dictionary<(int, int), List<(float, float, float, float)>> at = new();

            public Coast(WorldData w)
            {
                foreach (var r in w.islands.SelectMany(i => i.outline).Append(w.mainland))
                    for (int a = 0; a < r.Length; a += 2)
                    {
                        int b = (a + 2) % r.Length;
                        var s = (r[a], r[a + 1], r[b], r[b + 1]);
                        foreach (var c in Squares(s.Item1, s.Item2, s.Item3, s.Item4))
                        {
                            if (!at.TryGetValue(c, out var l)) at[c] = l = new();
                            l.Add(s);
                        }
                    }
            }

            static IEnumerable<(int, int)> Squares(float x0, float y0, float x1, float y1)
            {
                int steps = 1 + (int)(MathF.Max(MathF.Abs(x1 - x0), MathF.Abs(y1 - y0)) / 400f);
                var seen = new HashSet<(int, int)>();
                for (int i = 0; i <= steps; i++)
                {
                    int cx = (int)MathF.Floor((x0 + (x1 - x0) * i / steps) / 1000f), cy = (int)MathF.Floor((y0 + (y1 - y0) * i / steps) / 1000f);
                    for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++) if (seen.Add((cx + a, cy + b))) yield return (cx + a, cy + b);
                }
            }

            public bool Crosses((float x, float z) p, (float x, float z) q)
            {
                static double Side(double ax, double ay, double bx, double by, double cx, double cy) => (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
                foreach (var c in Squares(p.x, p.z, q.x, q.z))
                    if (at.TryGetValue(c, out var l))
                        foreach (var (x0, y0, x1, y1) in l)
                            if (Side(p.x, p.z, q.x, q.z, x0, y0) * Side(p.x, p.z, q.x, q.z, x1, y1) < 0 && Side(x0, y0, x1, y1, p.x, p.z) * Side(x0, y0, x1, y1, q.x, q.z) < 0) return true;
                return false;
            }
        }
    }
}
