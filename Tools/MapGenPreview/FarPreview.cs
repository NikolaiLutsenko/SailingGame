using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SailingGame.MapGen;

namespace MapGenPreview
{
    /// <summary>The far islands (MECHANICS.md M22.10, #307): the horizon as a picture, their shadow, the coarse heights
    /// against the real terrain's, the times.</summary>
    static class FarPreview
    {
        static string Folder => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../Screenshots/MapGen/Far"));

        /// <summary>The horizon's columns between two bearings as text: to look for what is wrong in a place of the game.</summary>
        public static int Columns(int seed, int island, int nodeX, int nodeZ, float x, float z, float from, float to)
        {
            var s = new MapGenSettings();
            var w = WorldGenerator.Generate(seed, new WorldSettings());
            var hole = FarLand.Hole.Of(new WorldPlace(island, nodeX, nodeZ), s);
            var land = new FarLand(w, s);
            land.Gather(hole);
            // the islands along the bearing between the two
            double mid = (from + to) * 0.5 * Math.PI / 180.0;
            foreach (var i in land.Isles)
            {
                double dx = i.x - hole.x - x, dz = i.z - hole.z - z, d = Math.Sqrt(dx * dx + dz * dz);
                if (Math.Cos(Math.Atan2(dx, dz) - mid) < Math.Cos((to - from) * 0.5 * Math.PI / 180.0) && d > i.radius) continue;
                var p = w.islands[i.index];
                Console.WriteLine($"# {p.name} {p.type} {d / 1000:F1} km, radius {p.radius:F0}, peak {p.peak:F0}, rock {i.kind}, {i.From(hole):F0} m from the hole");
            }
            var o = land.Bake(hole.x + x, hole.z + z, 350f, hole, 0.9f, 0.4f, 0f, out _, out _);
            for (int c = (int)((from / 360f + 0.5f) * FarLand.Columns); c < (to / 360f + 0.5f) * FarLand.Columns; c++)
            {
                var line = $"{c} {(c + 0.5f) / FarLand.Columns * 360f - 180f:F2}:";
                for (int r = 0; r < FarLand.Rows; r++)
                {
                    int q = (r * FarLand.Columns + c) * FarLand.Channels;
                    if (o[q] > FarLand.Nothing) line += $"  [{r}] {o[q] * 1000f:F1} at {o[q + 1]:F1} shore {o[q + 3]:F1}";
                }
                Console.WriteLine(line);
            }
            return 0;
        }

        public static int Horizons(int first, int count)
        {
            var s = new MapGenSettings();
            var ws = new WorldSettings();
            Directory.CreateDirectory(Folder);
            for (int seed = first; seed < first + count; seed++)
            {
                var w = WorldGenerator.Generate(seed, ws);
                var p = seed % 2 == 1 ? w.islands.OrderByDescending(q => q.radius).First() : w.islands.OrderBy(q => q.x * q.x + q.z * q.z).First();
                var place = WorldTerrain.PlaceFor(w, p.id, p.x - 9000f, p.z, s);
                var hole = FarLand.Hole.Of(place, s);
                var c = Stopwatch.StartNew();
                var land = new FarLand(w, s);
                land.Gather(hole);
                double make = c.Elapsed.TotalMilliseconds;
                var cut = land.Cut(hole);
                foreach (int n in cut) land.Refine(n, WorldTerrain.MakeIsland(w, n, s), null);
                double sun = 10.0 * Math.PI / 180.0;
                float sx = (float)Math.Cos(sun), sy = (float)Math.Sin(sun);
                land.Bake(hole.x, hole.z, 20f, hole, sx, sy, 0f, out _, out _);
                c.Restart();
                var o = land.Bake(hole.x + 3000f, hole.z - 3000f, 20f, hole, sx, sy, 0f, out float top, out _);
                double bake = c.Elapsed.TotalMilliseconds;
                c.Restart();
                var shade = land.Shade(hole, sx, sy, 0f);
                Console.WriteLine($"seed {seed} at {p.name} ({p.type}, {p.radius * 2f / 1000f:F1} km): {land.Count} islands in {make:F0} ms, cut {cut.Count}, horizon {bake:F0} ms, top {Math.Atan(top) * 57.3:F1}°, shadow {c.Elapsed.TotalMilliseconds:F0} ms");
                foreach (var m in land.Isles.Where(q => !q.Inside(hole) && q.From(hole) < FarLand.ModelReach))
                { m.Model(out var v, out var cov, out _, out var ix); int Share(int c) { long sum = 0; for (int n = c; n < cov.Length; n += 4) sum += cov[n]; return (int)(sum * 400 / 255 / cov.Length); } Console.WriteLine($"   model {w.islands[m.index].type} {(m.real ? "real" : "coarse")} {m.From(hole):F0} m off: {v.Length / 6} vertices, {ix.Length / 3} triangles; rock {Share(0)} %, sand {Share(1)} %, grass {Share(2)} %"); }
                // the horizon in four rows, a pixel = a column across, twice as fine up
                const int wide = FarLand.Columns / 4, high = 170;
                var pic = new Image(wide, high * 4, 150, 180, 205);
                for (int x = 0; x < FarLand.Columns; x++)
                    for (int y = 0; y < high; y++)
                    {
                        float t = (high - 8 - y) * 2f * (float)Math.PI / FarLand.Columns;
                        int px = x % wide, py = x / wide * high + y;
                        if (t < 0f) { pic.Set(px, py, 40, 70, 90); continue; }
                        for (int r = 0; r < FarLand.Rows; r++)
                        {
                            int q = (r * FarLand.Columns + x) * FarLand.Channels;
                            if (o[q] < t) continue;
                            float haze = (float)Math.Exp(-o[q + 1] * 0.056f), lit = 0.35f + 0.9f * o[q + 2], rock = 0.15f;
                            float C(float wood, float stone, float air) => air + ((wood + (stone - wood) * rock) * lit - air) * haze;
                            pic.Set(px, py, C(60, 135, 150), C(85, 125, 180), C(38, 105, 205));
                            break;
                        }
                    }
                pic.Save(Path.Combine(Folder, $"horizon_{seed}.png"));
                var sh = new Image(FarLand.ShadeSize, FarLand.ShadeSize);
                for (int j = 0; j < FarLand.ShadeSize; j++)
                    for (int i = 0; i < FarLand.ShadeSize; i++)
                    { byte b = shade == null ? (byte)255 : shade[(FarLand.ShadeSize - 1 - j) * FarLand.ShadeSize + i]; sh.Set(i, j, b, b, b); }
                sh.Save(Path.Combine(Folder, $"shade_{seed}.png"));

                var all = new FarLand(w, s);
                foreach (var q in w.islands.OrderBy(v => v.radius).Where((_, n) => n % 9 == 4))
                {
                    all.Gather(new FarLand.Hole(q.x, q.z, 1f));
                    float High() { float h = 0f; all.Isles.First(v => v.index == q.id).Model(out var v3, out _, out _, out _); for (int n = 1; n < v3.Length; n += 6) h = Math.Max(h, v3[n]); return h; }
                    float coarse = High();
                    all.Refine(q.id, WorldTerrain.MakeIsland(w, q.id, s), null);
                    Console.WriteLine($"   {q.type} {q.radius * 2f / 1000f:F1} km: top by the passport alone {coarse:F0} m, by the terrain {High():F0} m");
                }
            }
            return 0;
        }
    }
}
