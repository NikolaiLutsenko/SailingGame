using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The islands past the terrain, to the horizon (MECHANICS.md M22.10, #307): coarse heights by their passports, without
    /// erosion or plants, and what is drawn from them — the horizon round a point (<see cref="Bake"/>), a model of the near
    /// ones (<see cref="Isle.Model"/>) and the shadow on the sea (<see cref="Shade"/>). Each island is raised once, in the
    /// world's own coordinates, whatever piece of the world has its terrain: that piece is a <see cref="Hole"/> given to every
    /// drawing, so it may move or grow (streaming) with the islands kept. Pure C#; one thread at a time.
    /// </summary>
    public sealed class FarLand
    {
        /// <summary>The farthest coast shown, m.</summary>
        public const float Reach = 40000f;
        /// <summary>An island with its coast this near the terrain is a model, a farther one is in the horizon only, m.</summary>
        public const float ModelReach = 6000f;
        /// <summary>Bearings round the horizon, ridges one behind another at a bearing, floats a texel.</summary>
        public const int Columns = 8192, Ridges = 6, Channels = 4;
        /// <summary>Rows of the horizon: the ridges and, last, all of them as one for the sea's mirror.</summary>
        public const int Rows = Ridges + 1;
        /// <summary>The shadow's map: texels a side, the side, m.</summary>
        public const int ShadeSize = 512;
        public const float ShadeSide = 60000f;
        /// <summary>A bearing with nothing on it.</summary>
        public const float Nothing = -0.004f;
        const float EarthR = 6360000f;
        /// <summary>Where one layer of the horizon ends and the next begins, m (as FarLayers in FarIslands.hlsl). By distance, not
        /// by turn: a column's third ridge may be 20 km off and its neighbour's 35, and what is between them came out as a comb.</summary>
        static readonly float[] Layers = { 14000f, 18000f, 23000f, 29000f, 36000f };
        const float MirrorFrom = 4000f;   // m
        static readonly float[] Hollow = { 100f, 320f }, HollowDeep = { 14f, 38f };   // the valleys darkened: the ground round, and how deep under it is whole, m
        const float Crowns = 9f;     // the woods on the ground, m
        const float Eroded = 0.8f;   // the heights erosion leaves of a mountain's, against the terrain made whole

        /// <summary>The square of the world, m, where the terrain shows the land.</summary>
        public readonly struct Hole
        {
            public readonly float x, z, half;
            public Hole(float x, float z, float half) { this.x = x; this.z = z; this.half = half; }
            public bool Has(float px, float pz) => Math.Abs(px - x) < half && Math.Abs(pz - z) < half;

            /// <summary>The terrain of a <see cref="WorldPlace"/>, less the rim where it goes under water: the model has it there.</summary>
            public static Hole Of(WorldPlace p, MapGenSettings s) =>
                new Hole(WorldTerrain.X(p, s), WorldTerrain.Z(p, s), s.mapSize * s.worldScale * 0.5f - WorldTerrain.RimWidth(s));
        }

        public sealed class Isle
        {
            public int index;
            /// <summary>By the island's own terrain, not by its passport alone.</summary>
            public bool real;
            /// <summary>The middle, world m, and the radius.</summary>
            public float x, z, radius;
            internal float x0, z0, cell;
            internal int res;
            internal float[] h;             // m; under 0: water
            internal byte[] rock, sand, grass;   // 0…255, the rest is woods

            internal float At(float px, float pz)
            {
                float u = (px - x0) / cell, v = (pz - z0) / cell;
                if (u < 0f || v < 0f) return -1f;
                int i = (int)u, j = (int)v;
                if (i >= res - 1 || j >= res - 1) return -1f;
                float a = u - i, b = v - j;
                int k = j * res + i;
                return (h[k] * (1f - a) + h[k + 1] * a) * (1f - b) + (h[k + res] * (1f - a) + h[k + res + 1] * a) * b;
            }

            /// <summary>From the hole's rim to the nearest of the island's circle, m; 0 if it reaches in.</summary>
            public float From(Hole hole) =>
                Math.Max(0f, Math.Max(Math.Abs(x - hole.x), Math.Abs(z - hole.z)) - radius - hole.half);

            /// <summary>Nothing of it is outside the hole.</summary>
            public bool Inside(Hole hole) =>
                Math.Max(Math.Abs(x - hole.x), Math.Abs(z - hole.z)) + radius < hole.half;

            /// <summary>The whole island as triangles about its middle: x, y, z and normal x, y, z per vertex, its cover
            /// (rock, sand, grass, the light left in the valleys) and the indices.</summary>
            public void Model(out float[] vertices, out byte[] cover, out int[] indices)
            {
                var at = new int[res * res];
                var list = new List<int>();
                var idx = new List<int>();
                int V(int k) { if (at[k] == 0) { list.Add(k); at[k] = list.Count; } return at[k] - 1; }
                for (int j = 0; j < res - 1; j++)
                    for (int i = 0; i < res - 1; i++)
                    {
                        int k = j * res + i;
                        if (h[k] <= 0f && h[k + 1] <= 0f && h[k + res] <= 0f && h[k + res + 1] <= 0f) continue;
                        int a = V(k), b = V(k + 1), c = V(k + res), d = V(k + res + 1);
                        idx.Add(a); idx.Add(c); idx.Add(b);
                        idx.Add(b); idx.Add(c); idx.Add(d);
                    }
                vertices = new float[list.Count * 6];
                cover = new byte[list.Count * 4];
                for (int n = 0; n < list.Count; n++)
                {
                    int k = list[n], i = k % res, j = k / res;
                    float H(int q, int w) => Math.Max(0f, h[Math.Max(0, Math.Min(res - 1, w)) * res + Math.Max(0, Math.Min(res - 1, q))]);
                    float gx = (H(i + 1, j) - H(i - 1, j)) / (2f * cell), gz = (H(i, j + 1) - H(i, j - 1)) / (2f * cell);
                    float up = 1f / (float)Math.Sqrt(1f + gx * gx + gz * gz);
                    int q = n * 6;
                    vertices[q] = x0 + i * cell - x; vertices[q + 1] = h[k]; vertices[q + 2] = z0 + j * cell - z;
                    vertices[q + 3] = -gx * up; vertices[q + 4] = up; vertices[q + 5] = -gz * up;
                    cover[n * 4] = rock[k]; cover[n * 4 + 1] = sand[k]; cover[n * 4 + 2] = grass[k]; 
                    float shut = 0f;   // how far it lies below the ground round it
                    for (int ring = 0; ring < 2; ring++)
                    {
                        int r = Math.Max(1, (int)(Hollow[ring] / cell));
                        float mean = (H(i + r, j) + H(i - r, j) + H(i, j + r) + H(i, j - r)) * 0.25f;
                        shut += Math.Max(0f, Math.Min(1f, (mean - h[k]) / HollowDeep[ring]));
                    }
                    cover[n * 4 + 3] = (byte)(255f * (1f - 0.27f * shut));
                }
                indices = idx.ToArray();
            }
        }

        readonly WorldData world;
        readonly MapGenSettings s;
        readonly float atollIsletArea;
        readonly Dictionary<int, Isle> isles = new Dictionary<int, Isle>();

        public IEnumerable<Isle> Isles => isles.Values;
        public int Count => isles.Count;

        public FarLand(WorldData world, MapGenSettings s)
        {
            this.world = world;
            this.s = s;
            atollIsletArea = new WorldSettings().atollIsletArea;
        }

        /// <summary>Raises the islands within <see cref="Reach"/> of the hole that are not raised yet, forgets those far past it.</summary>
        public void Gather(Hole hole)
        {
            foreach (var gone in new List<Isle>(isles.Values)) if (gone.From(hole) > Reach * 1.5f) isles.Remove(gone.index);
            var want = new List<int>();
            for (int n = 0; n < world.islands.Count; n++)
            {
                var p = world.islands[n];
                float dx = p.x - hole.x, dz = p.z - hole.z;
                if (!isles.ContainsKey(n) && Math.Sqrt(dx * dx + dz * dz) - p.radius < Reach) want.Add(n);
            }
            var made = new Isle[want.Count];
            Parallel.For(0, made.Length, MapThreads.Options, n => made[n] = Raise(want[n]));
            foreach (var isle in made) isles[isle.index] = isle;
        }

        /// <summary>The islands a hole cuts, or whose land lies just past it: they are worth their real terrain (<see cref="Refine"/>).</summary>
        public List<int> Cut(Hole hole)
        {
            var list = new List<int>();
            foreach (var i in isles.Values) if (!i.real && !i.Inside(hole) && i.From(hole) <= 0f) list.Add(i.index);
            return list;
        }

        Isle Raise(int index)
        {
            var p = world.islands[index];
            var isl = p.CreateIsland();
            float k = s.worldScale, side = 2f * isl.BoundRadius * k;
            int res = Math.Max(48, Math.Min(160, (int)(side / 45f)));
            float cell = side / (res - 5), r = (res - 1) * 0.5f;
            int n = res * res;
            var mask = new float[n];
            var cliff = new float[n];
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                    mask[j * res + i] = i < 2 || j < 2 || i >= res - 2 || j >= res - 2 ? -1f
                                      : isl.LandMask((i - r) * cell / k, (j - r) * cell / k, out cliff[j * res + i]);
            IslandOutline.DropSmallLand(mask, res, (p.type == IslandArchetype.Atoll ? atollIsletArea : s.minIslandArea * k * k) / (cell * cell));
            var water = new bool[n];
            for (int q = 0; q < n; q++) water[q] = mask[q] < 0f;
            var inland = new float[n];
            DistanceField.Compute(water, res, inland, new int[n]);
            float most = 0f;
            for (int q = 0; q < n; q++) most = Math.Max(most, inland[q] * cell / k);
            var isle = New(index, p.x - r * cell, p.z - r * cell, cell, res);
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    int q = j * res + i;
                    if (water[q]) { isle.h[q] = -4f; continue; }
                    float v = k * isl.LandHeight((i - r) * cell / k, (j - r) * cell / k, Math.Max(0f, (inland[q] - 0.5f) * cell / k), most, cliff[q]);
                    if (v > s.peakKnee) v = s.peakKnee + (v - s.peakKnee) * s.peakSoften;   // as the terrain (ScaleUp)
                    if (v > 60f) v = 60f + (v - 60f) * Eroded;
                    isle.h[q] = v;
                }
            for (int j = 1; j < res - 1; j++)
                for (int i = 1; i < res - 1; i++)
                {
                    int q = j * res + i;
                    float v = isle.h[q];
                    if (v <= 0f) continue;
                    float gx = (isle.h[q + 1] - isle.h[q - 1]) / (2f * cell), gz = (isle.h[q + res] - isle.h[q - res]) / (2f * cell);
                    isle.rock[q] = (byte)(255f * MapMath.Smoothstep(0.6f, 1.1f, (float)Math.Sqrt(gx * gx + gz * gz)));
                    isle.sand[q] = (byte)(255f * (1f - MapMath.Smoothstep(2f, 5f, v)) * (1f - cliff[q]));
                }
            for (int q = 0; q < n; q++) isle.h[q] += Crowns * MapMath.Smoothstep(2f, 8f, isle.h[q]) * (1f - isle.rock[q] / 255f);
            return isle;
        }

        /// <summary>The island by its own terrain (<see cref="WorldTerrain.MakeIsland"/>), every third cell: at a hole's rim the
        /// two meet.</summary>
        public void Refine(int index, MapData map)
        {
            const int step = 3;
            var p = world.islands[index];
            int res = (map.resolution - 1) / step + 1;
            float cell = map.cellSize * step, own = WorldTerrain.Cell(s);
            float mx = (float)Math.Round(p.x / own) * own, mz = (float)Math.Round(p.z / own) * own;   // as WorldTerrain lays it
            var isle = New(index, mx + map.origin, mz + map.origin, cell, res);
            isle.real = true;
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    int q = j * res + i, from = j * step * map.resolution + i * step;
                    float v = map.height[from];
                    var b = (Biome)map.biome[from];
                    if (v > 0f && b == Biome.Forest) v += Crowns;
                    isle.h[q] = v;
                    if (b == Biome.Rock || b == Biome.Cliff) isle.rock[q] = 255;
                    else if (b == Biome.Grass) isle.grass[q] = 255;
                    else if (b != Biome.Forest) isle.sand[q] = 255;
                }
            isles[index] = isle;
        }

        Isle New(int index, float x0, float z0, float cell, int res)
        {
            var p = world.islands[index];
            return new Isle
            {
                index = index, x = p.x, z = p.z, radius = p.radius, x0 = x0, z0 = z0, cell = cell, res = res,
                h = new float[res * res], rock = new byte[res * res], sand = new byte[res * res], grass = new byte[res * res],
            };
        }

        /// <summary>
        /// The horizon round (<paramref name="ox"/>, <paramref name="oz"/>): <see cref="Rows"/> × <see cref="Columns"/> ×
        /// <see cref="Channels"/> floats; column 0 looks south, then west, north, east. The layers (<see cref="Layers"/>) nearest first: the slope up
        /// to the top (seen from sea level, the Earth's curve taken off), the distance of it, km, how the sun lights the face,
        /// the distance of the shore before it, km. An island that has a model (nearer the hole than <see cref="ModelReach"/>) is in
        /// the last row only. <paramref name="top"/>, <paramref name="ridgeTop"/>: the highest slope of all and of the ridges.
        /// </summary>
        public float[] Bake(float ox, float oz, Hole hole, float sunX, float sunY, float sunZ, out float top, out float ridgeTop)
        {
            var o = new float[Rows * Columns * Channels];
            var seen = new List<Isle>();
            foreach (var i in isles.Values) if (!i.Inside(hole) && i.From(hole) < Reach) seen.Add(i);
            var near = seen.ToArray();
            float Away(Isle i) => (float)Math.Sqrt((i.x - ox) * (i.x - ox) + (i.z - oz) * (i.z - oz));
            Array.Sort(near, (a, b) => (Away(a) - a.radius).CompareTo(Away(b) - b.radius));
            var mid = new float[near.Length];
            var wide = new float[near.Length];
            for (int n = 0; n < near.Length; n++)
            {
                float d = Away(near[n]), r = near[n].radius + near[n].cell;
                mid[n] = (float)Math.Atan2(near[n].x - ox, near[n].z - oz);
                wide[n] = d <= r ? 4f : (float)Math.Asin(r / d);
            }
            var modelled = Array.ConvertAll(near, i => i.From(hole) < ModelReach);
            var tops = new float[Columns];
            var ridges = new float[Columns];
            Parallel.For(0, Columns, MapThreads.Options, c =>
            {
                float az = ((c + 0.5f) / Columns - 0.5f) * 2f * (float)Math.PI, dx = (float)Math.Sin(az), dz = (float)Math.Cos(az);
                // the layers, then the mirror's row
                const int all = Ridges + 1;
                float high = Nothing, score = 0f;
                Span<float> best = stackalloc float[all], at = stackalloc float[all], shore = stackalloc float[all], sumW = stackalloc float[all], sumLit = stackalloc float[all];
                for (int r = 0; r < all; r++) { best[r] = Nothing; at[r] = shore[r] = 20000f; sumW[r] = sumLit[r] = 0f; }
                for (int n = 0; n < near.Length; n++)
                {
                    if (MapMath.AngleDiff(az, mid[n]) > wide[n]) continue;
                    var isle = near[n];
                    float to = (isle.res - 1) * isle.cell, t0 = 0f, t1 = 1e9f;
                    Clip(isle.x0 - ox, isle.x0 + to - ox, dx, ref t0, ref t1);
                    Clip(isle.z0 - oz, isle.z0 + to - oz, dz, ref t0, ref t1);
                    float shoreAt = 0f, land = -1e9f, step = isle.cell * 0.5f;
                    for (float d = Math.Max(t0, 200f); d < t1; d += step)
                    {
                        float px = ox + dx * d, pz = oz + dz * d, h = isle.At(px, pz);
                        if (h <= 0f || hole.Has(px, pz)) continue;
                        if (d - land > isle.cell * 1.5f) shoreAt = d;
                        land = d;
                        float t = (h - d * d / (2f * EarthR)) / d;
                        int layer = 0;
                        while (layer < Ridges - 1 && d > Layers[layer]) layer++;
                        high = Math.Max(high, t);
                        bool own = !modelled[n] && t > best[layer];
                        // the mirror holds one island a column: the highest as the water MirrorFrom before us sees it. By the
                        // height from here a low near one gave way to a far one behind it, and its mirror had holes there
                        float seenFrom = (t - Nothing) * d / Math.Max(d - MirrorFrom, 500f);
                        if (!own && seenFrom <= score) continue;
                        float e = isle.cell, gx = (isle.At(px + e, pz) - isle.At(px - e, pz)) / (2f * e), gz = (isle.At(px, pz + e) - isle.At(px, pz - e)) / (2f * e);
                        float lit = Math.Max(0f, (sunY - gx * sunX - gz * sunZ) / (float)Math.Sqrt(1f + gx * gx + gz * gz));
                        for (int k = 0; k < 2; k++)
                        {
                            int r = k == 0 ? layer : Ridges;
                            if (k == 0 ? !own : seenFrom <= score) continue;
                            float w = k == 0 ? t - best[r] : seenFrom - score;
                            if (k == 1) score = seenFrom;
                            sumW[r] += w; sumLit[r] += w * lit;
                            best[r] = t; at[r] = d; shore[r] = shoreAt;
                        }
                    }
                }
                tops[c] = high;
                ridges[c] = Nothing;
                for (int r = 0; r < Ridges; r++) ridges[c] = Math.Max(ridges[c], best[r]);
                for (int r = 0; r <= Ridges; r++)
                {
                    int q = (r * Columns + c) * Channels;
                    o[q] = best[r]; o[q + 1] = at[r] * 0.001f; o[q + 2] = sumW[r] > 0f ? sumLit[r] / sumW[r] : 0f; o[q + 3] = shore[r] * 0.001f;
                }
            });
            top = ridgeTop = Nothing;
            foreach (float t in tops) top = Math.Max(top, t);
            foreach (float t in ridges) ridgeTop = Math.Max(ridgeTop, t);
            return o;
        }

        public const int CrownsSize = 512;
        const float CrownsSide = 256f;   // m, as in FarIsland.shader

        /// <summary>The woods from above, a tile of <see cref="CrownsSide"/>: r the light (128 = the mean), g, b the crowns'
        /// slope (128 = none), a how dry the crown is. Crowns of 7…14 m as domes, dark between them, in thicker and thinner groups.</summary>
        public static byte[] CrownsTile()
        {
            const int n = CrownsSize, across = 40;
            const float texel = CrownsSide / n, step = (float)n / across;
            var h = new float[n * n];
            var dry = new byte[n * n];
            var rnd = new Random(307);
            for (int cj = 0; cj < across; cj++)
                for (int ci = 0; ci < across; ci++)
                {
                    float x = (ci + (float)rnd.NextDouble()) * step, z = (cj + (float)rnd.NextDouble()) * step;
                    float r = (3.5f + 3.5f * (float)rnd.NextDouble()) / texel, top = 0.55f + 0.45f * (float)rnd.NextDouble();
                    byte tone = (byte)rnd.Next(256);
                    for (int j = (int)(z - r); j <= z + r; j++)
                        for (int i = (int)(x - r); i <= x + r; i++)
                        {
                            float d = ((i - x) * (i - x) + (j - z) * (j - z)) / (r * r);
                            if (d >= 1f) continue;
                            int k = ((j + n) % n) * n + (i + n) % n;
                            float v = top - 0.55f * d;
                            if (v > h[k]) { h[k] = v; dry[k] = tone; }
                        }
                }
            var light = new float[n * n];
            double sum = 0;
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    float u = i * 2f * (float)Math.PI / n, v = j * 2f * (float)Math.PI / n;
                    float group = (float)(Math.Sin(3 * u + 2 * v + 1.3) + Math.Sin(-2 * u + 5 * v + 4.1) + Math.Sin(6 * u - v + 2.2) + Math.Sin(4 * u + 7 * v)) * 0.25f;
                    sum += light[j * n + i] = (0.06f + (float)Math.Pow(h[j * n + i], 1.6)) * (1f + 0.35f * group);
                }
            float mean = (float)(sum / (n * n));
            var o = new byte[n * n * 4];
            byte B(float v) => (byte)Math.Max(0f, Math.Min(255f, v));
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    int k = j * n + i;
                    o[k * 4] = B(128f * light[k] / mean);
                    o[k * 4 + 1] = B(128f + 400f * (h[j * n + (i + n - 1) % n] - h[j * n + (i + 1) % n]));
                    o[k * 4 + 2] = B(128f + 400f * (h[(j + n - 1) % n * n + i] - h[(j + 1) % n * n + i]));
                    o[k * 4 + 3] = dry[k];
                }
            return o;
        }

        public const int Sectors = 64;
        const float SectorNear = 12000f, SeaRound = 3000f;   // as FarInMirror takes it; the sea round the point that finds all it mirrors, m

        /// <summary>0…63 round the horizon, as FarSector in FarIslands.hlsl.</summary>
        static int Sector(float x, float z)
        {
            float p = x / (Math.Abs(x) + Math.Abs(z) + 1e-6f);
            return Math.Min((int)((z < 0f ? (p <= 0f ? -p : 4f - p) : 2f + p) * (Sectors / 4)), Sectors - 1);
        }

        /// <summary>The highest slope the sea may mirror an island at, by sectors of the horizon baked: where there is none
        /// the sea's shader reads nothing.</summary>
        public static float[] Mirrored(float[] baked)
        {
            var o = new float[Sectors];
            for (int n = 0; n < Sectors; n++) o[n] = -1f;
            const double turn = 2.0 * Math.PI / Columns;
            int step = Columns / Sectors / 4;
            for (int c = 0; c < Columns; c++)
            {
                int q = (Ridges * Columns + c) * Channels;
                if (baked[q] <= -0.0035f) continue;
                float d = Math.Max(baked[q + 1] * 1000f, SeaRound);
                // nearer than SectorNear an island is seen aside of where it was baked, farther too
                int wide = (int)(SeaRound * Math.Abs(1f / d - 1f / SectorNear) / turn) + step;
                float v = baked[q] * d / Math.Max(d - SeaRound, d * 0.5f) + 0.008f;
                for (int k = -wide; k < wide + step; k += step)
                {
                    double a = ((c + Math.Min(k, wide) + 0.5) / Columns - 0.5) * 2.0 * Math.PI;
                    int n = Sector((float)Math.Sin(a), (float)Math.Cos(a));
                    if (o[n] < v) o[n] = v;
                }
            }
            return o;
        }

        static void Clip(float a, float b, float d, ref float t0, ref float t1)
        {
            if (Math.Abs(d) < 1e-6f) { if (a > 0f || b < 0f) t1 = -1f; return; }
            float p = a / d, q = b / d;
            t0 = Math.Max(t0, Math.Min(p, q));
            t1 = Math.Min(t1, Math.Max(p, q));
        }

        /// <summary>
        /// How much of the sun reaches the sea, 0…255, <see cref="ShadeSize"/>² over <see cref="ShadeSide"/> m about the
        /// hole's middle (rows by z). All the land casts it, that in the hole too; it is the sea's and the beaches', the land
        /// above them is left lit. Null: no shadow anywhere.
        /// </summary>
        public byte[] Shade(Hole hole, float sunX, float sunY, float sunZ)
        {
            float flat = (float)Math.Sqrt(sunX * sunX + sunZ * sunZ);
            if (isles.Count == 0 || sunY < 0.01f || flat < 0.05f) return null;
            const float texel = ShadeSide / ShadeSize, from = -ShadeSide * 0.5f + texel * 0.5f;
            var h = new float[ShadeSize * ShadeSize];
            float highest = 0f;
            foreach (var isle in isles.Values)
            {
                int Node(float v, float mid) => Math.Max(0, Math.Min(ShadeSize - 1, (int)((v - mid - from) / texel)));
                float side = (isle.res - 1) * isle.cell;
                for (int j = Node(isle.z0, hole.z); j <= Node(isle.z0 + side, hole.z); j++)
                    for (int i = Node(isle.x0, hole.x); i <= Node(isle.x0 + side, hole.x); i++)
                    {
                        float px = hole.x + from + i * texel, pz = hole.z + from + j * texel;
                        float v = isle.At(px, pz);
                        h[j * ShadeSize + i] = Math.Max(h[j * ShadeSize + i], v);
                        highest = Math.Max(highest, v);
                    }
            }
            if (highest <= 0f) return null;
            float fall = texel * sunY / flat, sx = sunX / flat, sz = sunZ / flat;
            int steps = Math.Min(200, (int)(highest / fall) + 1);
            var o = new byte[h.Length];
            Parallel.For(0, ShadeSize, MapThreads.Options, j =>
            {
                for (int i = 0; i < ShadeSize; i++)
                {
                    float dark = 0f, low = 1f - MapMath.Smoothstep(5f, 40f, h[j * ShadeSize + i]);
                    if (low > 0f)
                        for (int n = 1; n <= steps && dark < 1f; n++)
                        {
                            int x = (int)(i + sx * n + 0.5f), z = (int)(j + sz * n + 0.5f);
                            if (x < 0 || z < 0 || x >= ShadeSize || z >= ShadeSize) break;
                            // the sun is half a degree wide: the edge softens with the distance
                            dark = Math.Max(dark, (h[z * ShadeSize + x] - fall * n) / (6f + 0.009f * texel * n));
                        }
                    o[j * ShadeSize + i] = (byte)(255f * (1f - 0.92f * low * Math.Min(1f, dark)));
                }
            });
            return o;
        }
    }
}
