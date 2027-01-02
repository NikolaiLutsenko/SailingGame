using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SailingGame.MapGen;

namespace MapGenPreview
{
    /// <summary>--control: the forts, the straits' entrances and whose waters are whose (MECHANICS.md M22.19, #401), over the paper map.</summary>
    static class PlacesPreview
    {
        static readonly (int r, int g, int b)[] Ink = { (0, 0, 0), (110, 80, 50), (190, 50, 40), (40, 70, 170), (20, 120, 90), (60, 60, 60), (130, 50, 140) };

        public static int Run(int[] seeds)
        {
            string folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../Screenshots/MapGen/Places"));
            Directory.CreateDirectory(folder);
            int bad = 0;
            foreach (int seed in seeds)
            {
                var made = Stopwatch.StartNew();
                var plan = WorldPlan.Make(seed);
                var w = CareerWorld.FromPlan(plan);
                Console.WriteLine($"made in {made.ElapsedMilliseconds} ms, openings {string.Join(" ", plan.straits.Select(q => q.gates.Count))}");
                var t = Stopwatch.StartNew();
                var p = WorldPlaces.Of(w);
                long ms = t.ElapsedMilliseconds;
                const int n = 8192;
                var packed = WorldMapPainter.Chart(w, n, 2048, new WorldMapPainter.Engraving[0], out _);
                var pic = new Image(n, n);
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        var (r, g, b) = Bc1.Read(packed, n, x, y);
                        pic.Set(x, n - 1 - y, r, g, b);
                    }
                float px = n / w.size;
                void Ring(float x, float z, float radius, (int r, int g, int b) c)
                {
                    for (int a = 0; a < 720; a++)
                        pic.Blend((int)((x + radius * MathF.Cos(a * MathF.PI / 360f)) * px + n / 2), (int)(n / 2 - (z + radius * MathF.Sin(a * MathF.PI / 360f)) * px), c.r, c.g, c.b, 1f);
                }
                void Line((float x, float z) a, (float x, float z) b, (int r, int g, int b) c, int wide)
                {
                    float l = MathF.Max(MathF.Abs(a.x - b.x), MathF.Abs(a.z - b.z)) * px + 1f;
                    for (int q = 0; q <= l; q++)
                        for (int d = 0; d < wide * wide; d++)
                            pic.Set((int)((a.x + (b.x - a.x) * q / l) * px + n / 2) + d % wide, (int)(n / 2 - (a.z + (b.z - a.z) * q / l) * px) + d / wide, c.r, c.g, c.b);
                }
                foreach (var (who, line) in p.borders) for (int k = 0; k < line.Count; k++) Line(line[k], line[(k + 1) % line.Count], Ink[who], 4);
                foreach (var s in p.straits)
                {
                    foreach (var b in s.banks) for (int k = 0; k + 1 < b.Count; k++) Line(b[k], b[k + 1], (20, 30, 90), 3);
                    for (int k = 0; k + 1 < s.fairway.Count; k++) Line(s.fairway[k], s.fairway[k + 1], (255, 255, 255), 2);
                    foreach (var m in new[] { s.one, s.other }) for (int d = 0; d < 4; d++) Ring(m.x, m.z, m.radius - d * 40f, Ink[(int)m.owner + 1]);
                    for (int d = 0; d < 5; d++) Ring(s.x, s.z, 300f + 40f * d, s.depth < WorldPlaces.Middling ? (255, 120, 255) : s.depth < WorldPlaces.Deep ? (255, 150, 0) : s.id >= WorldPlaces.Found ? (255, 230, 0) : (255, 0, 0));
                }
                foreach (var q in w.ports)
                {
                    for (int d = 0; d < 5; d++) Ring(q.site.x, q.site.z, 250f + 40f * d, (255, 0, 200));
                    if (p.blockades.TryGetValue(q.id, out var shut))
                        foreach (var e in shut.circles) { for (int d = 0; d < 5; d++) Ring(e.x, e.z, e.radius - d * 40f, (255, 0, 200)); Line((q.site.x, q.site.z), (e.x, e.z), (255, 0, 200), 2); }
                }
                foreach (var f in p.forts) for (int d = 0; d < 144; d++) pic.Set((int)(f.x * px + n / 2) + d % 12 - 6, (int)(n / 2 - f.z * px) + d / 12 - 6, 255, 0, 0);
                // every strait by itself, 30 km
                const int piece = 614, across = 5;
                var sheet = new Image(piece * across, piece * ((p.straits.Count + across - 1) / across));
                for (int k = 0; k < p.straits.Count; k++)
                    for (int y = 0; y < piece - 4; y++)
                        for (int x = 0; x < piece - 4; x++)
                        {
                            int fx = Math.Clamp((int)(p.straits[k].x * px + n / 2) - piece / 2 + x, 0, n - 1), fy = Math.Clamp((int)(n / 2 - p.straits[k].z * px) - piece / 2 + y, 0, n - 1), q = (fy * n + fx) * 3;
                            sheet.Set(k % across * piece + x, k / across * piece + y, pic.Rgb[q], pic.Rgb[q + 1], pic.Rgb[q + 2]);
                        }
                sheet.Save(Path.Combine(folder, $"straits_{seed}.png"));
                var whole = new Image(n / 4, n / 4);
                for (int y = 0; y < whole.H; y++) for (int x = 0; x < whole.W; x++) { int q = (y * 4 * n + x * 4) * 3; whole.Set(x, y, pic.Rgb[q], pic.Rgb[q + 1], pic.Rgb[q + 2]); }
                whole.Save(Path.Combine(folder, $"places_{seed}.png"));

                float Far(float x, float z, float u, float v) => MathF.Sqrt((x - u) * (x - u) + (z - v) * (z - v));
                var faults = new List<string>();
                for (int k = 0; k < w.straits.Count; k++)
                {
                    var s = p.straits[k];
                    float moved = Far(s.x, s.z, w.straits[k].x, w.straits[k].z), apart = Far(s.one.x, s.one.z, s.other.x, s.other.z);
                    float gate = plan.straits[k].gates.Min(g => Far(s.x, s.z, (g.at.j * 2f + 1f) * 250f - w.size / 2f, w.size / 2f - (g.at.i * 2f + 1f) * 250f));
                    if (gate > 1000f) faults.Add($"{s.name}: {gate / 1000f:0.0} km from the plan's opening, {plan.straits[k].gates.Count} of them");
                    if (moved > 6000f) faults.Add($"{s.name}: {moved / 1000f:0.0} km off");
                    if (apart < 0.7f * (s.one.radius + s.other.radius)) faults.Add($"{s.name}: entrances {apart / 1000f:0.0} km apart, circles of {s.one.radius / 1000f:0.0}");
                }
                for (int k = 0, q = 0; k < w.straits.Count; k++)
                    for (int f = 0; f < w.straits[k].forts.Length; f += 2, q++)
                    {
                        float moved = Far(p.forts[q].x, p.forts[q].z, w.straits[k].forts[f], w.straits[k].forts[f + 1]);
                        if (moved > 1000f) faults.Add($"{p.forts[q].name}: {moved / 1000f:0.0} km to the coast");
                    }
                foreach (var q in w.ports)
                    if (p.blockades.TryGetValue(q.id, out var shut))
                        foreach (var e in shut.circles)
                            if (Far(e.x, e.z, q.site.x, q.site.z) - e.radius < 1990f) faults.Add($"{q.name}: blockade {(Far(e.x, e.z, q.site.x, q.site.z) - e.radius) / 1000f:0.0} km off");
                Console.WriteLine($"seed {seed}: blockades by one {p.blockades.Values.Count(b => b.circles.Count == 1)}, two {p.blockades.Values.Count(b => b.circles.Count == 2)}, squadron {p.blockades.Values.Count(b => b.circles.Count == 0)}, unknown {w.ports.Count - p.blockades.Count}, by straits {p.blockades.Values.Count(b => b.straits.Count > 0)}");
                bad += faults.Count;
                Console.WriteLine($"seed {seed}: {ms} ms, {w.straits.Count} straits and {p.straits.Count - w.straits.Count} found (all: {p.straits.Count(s => s.depth >= WorldPlaces.Deep)} deep, {p.straits.Count(s => s.depth < WorldPlaces.Deep && s.depth >= WorldPlaces.Middling)} middling, {p.straits.Count(s => s.depth < WorldPlaces.Middling)} small, {p.straits.Count(s => s.depth < WorldPlaces.Small)} under {WorldPlaces.Small}; of the plan's not deep {p.straits.Take(w.straits.Count).Count(s => s.depth < WorldPlaces.Deep)}), {p.straits.Count(s => s.one.owner != s.other.owner)} held by two, {p.forts.Count} forts, held {100.0 * p.holder.Count(h => h > 0) / p.holder.Length:0} %{string.Concat(faults.Select(f => "\n  " + f))}");
            }
            Console.WriteLine(folder);
            return bad > 0 ? 1 : 0;
        }
    }
}
