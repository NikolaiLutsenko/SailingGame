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
                c.Restart();
                float top = land.Top(hole.x + 3000f, hole.z - 3000f, hole);
                double bake = c.Elapsed.TotalMilliseconds;
                c.Restart();
                var shade = land.Shade(hole, sx, sy, 0f);
                Console.WriteLine($"seed {seed} at {p.name} ({p.type}, {p.radius * 2f / 1000f:F1} km): {land.Count} islands in {make:F0} ms, cut {cut.Count}, horizon {bake:F0} ms, top {Math.Atan(top) * 57.3:F1}°, shadow {c.Elapsed.TotalMilliseconds:F0} ms");
                foreach (var m in land.Isles.Where(q => !q.Inside(hole) && q.From(hole) < FarLand.Reach))
                { m.Model(out var v, out var cov, out _, out var ix); int Share(int c) { long sum = 0; for (int n = c; n < cov.Length; n += 4) sum += cov[n]; return (int)(sum * 400 / 255 / cov.Length); } Console.WriteLine($"   model {w.islands[m.index].type} {(m.real ? "real" : "coarse")} {m.From(hole):F0} m off: {v.Length / 6} vertices, {ix.Length / 3} triangles; rock {Share(0)} %, sand {Share(1)} %, grass {Share(2)} %"); }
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
