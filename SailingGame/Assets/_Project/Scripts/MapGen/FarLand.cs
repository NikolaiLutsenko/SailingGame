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
        /// <summary>The farthest coast with a model, m. Past 48 km they are wholly under the sea and rise out of it till 40 (FarIsland.shader,
        /// FAR_RISE): at 40 km they came whole in a frame (the user, 2026-12-30).</summary>
        public const float Reach = 50000f;
        /// <summary>An island with its coast this near the terrain has its real ground at once, a farther one when its file is read
        /// (<see cref="ToRefine"/>); the land's map goes as far, m.</summary>
        public const float NearReach = 6000f;
        /// <summary>TEMP (#358, to measure): -farBand: the farther ones as silhouettes, as they were.</summary>
        public static readonly float ModelReach = Array.IndexOf(Environment.GetCommandLineArgs(), "-farBand") >= 0 ? NearReach : Reach;
        /// <summary>Bearings round the horizon, ridges one behind another at a bearing, floats a texel.</summary>
        public const int Columns = 8192, Ridges = 6, Channels = 4;
        public const int Rows = Ridges;
        /// <summary>The shadow's map: texels a side, the side, m.</summary>
        public const int ShadeSize = 512;
        public const float ShadeSide = 60000f;
        /// <summary>A bearing with nothing on it.</summary>
        public const float Nothing = -0.004f;
        const float EarthR = 6360000f;
        /// <summary>Where one layer of the horizon ends and the next begins, m (as FarLayers in FarIslands.hlsl). By distance, not
        /// by turn: a column's third ridge may be 20 km off and its neighbour's 35, and what is between them came out as a comb.</summary>
        static readonly float[] Layers = { 14000f, 18000f, 23000f, 29000f, 36000f };
        static readonly float[] Hollow = { 100f, 320f }, HollowDeep = { 14f, 38f };   // the valleys darkened: the ground round, and how deep under it is whole, m
        const float Crowns = 9f;     // the woods on the ground, m
        const float Broken = 0.5f;   // how deep the saddles of a low top are cut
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
            public float[] ash;   // a volcano's bare ash, 0…1; null: none
            /// <summary>The middle, world m, and the radius.</summary>
            public float x, z, radius;
            internal float x0, z0, cell;
            internal int res;
            internal float[] h;             // m; under 0: water
            internal byte[] rock, sand, grass;   // 0…255, the rest is woods
            internal float[] thick;              // how thick the woods stand, 1 the usual (Thicken)
            internal float[] noise;              // the plants' noise it comes of, about −1…1
            internal byte[] wet;                 // how wet, as MapMoisture: 0 dry … 255
            /// <summary>Its rock, as the terrain takes it (<see cref="RockRelief"/>).</summary>
            public byte kind;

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
                !All && Math.Max(Math.Abs(x - hole.x), Math.Abs(z - hole.z)) + radius < hole.half;

            /// <summary>The side of a block of <see cref="Groves"/>, m; the usual way between two of them.</summary>
            public const float GroveBlock = 800f, GroveStep = 7f;

            /// <summary>The woods as big branches, each for a few trees (#358; World/FarBranches), about the island's middle: x, the
            /// model's surface, z, the size (1: usual) and the slope's normal, x and z, each. In blocks, in each in a random order: any first part of it stands evenly.</summary>
            /// <param name="starts">where each block begins in the list, and its end</param>
            public float[] Groves(out List<int> starts)
            {
                starts = new List<int>();
                var list = new List<float>();
                if (thick == null) { starts.Add(0); return Array.Empty<float>(); }
                int a0 = (int)Math.Floor(x0 / GroveBlock), a1 = (int)Math.Floor((x0 + (res - 1) * cell) / GroveBlock), b0 = (int)Math.Floor(z0 / GroveBlock), b1 = (int)Math.Floor((z0 + (res - 1) * cell) / GroveBlock);
                int across = (int)(GroveBlock / GroveStep);
                float step = GroveBlock / across;
                var block = new List<(uint order, float x, float y, float z, float size)>();
                for (int b = b0; b <= b1; b++)
                    for (int a = a0; a <= a1; a++)
                    {
                        block.Clear();
                        for (int n = 0; n < across * across; n++)
                        {
                            ulong hash = MapHash.Hash(0x358UL, ((ulong)(uint)a << 32) | (uint)b, (ulong)(uint)n);
                            float u = (hash & 0xFFFF) / 65535f, w = ((hash >> 16) & 0xFFFF) / 65535f, c = ((hash >> 32) & 0xFF) / 255f, s = ((hash >> 40) & 0xFF) / 255f;
                            float px = a * GroveBlock + (n % across + u) * step, pz = b * GroveBlock + (n / across + w) * step, top = At(px, pz);
                            if (top < 4f) continue;
                            int q = (int)((pz - z0) / cell + 0.5f) * res + (int)((px - x0) / cell + 0.5f);
                            // rock, sand, meadow and ash have none, a thin wood has few and small ones
                            float woods = 1f - (rock[q] + sand[q] + grass[q]) / 255f;
                            float stands = Math.Min(1f, thick[q]) * MapMath.Smoothstep(0.1f, 0.6f, woods) + 0.3f * grass[q] / 255f;   // lone trees on a meadow
                            if (ash != null) stands *= 1f - ash[q];
                            if (c >= stands) continue;
                            block.Add(((uint)(hash >> 32) * 2654435761u, px - x, top, pz - z, (0.7f + 0.6f * s) * (0.75f + 0.25f * Math.Min(1.4f, thick[q]))));
                        }
                        if (block.Count == 0) continue;
                        block.Sort((p, q) => p.order.CompareTo(q.order));
                        starts.Add(list.Count / 6);
                        foreach (var g in block)
                        {
                            float e = (At(g.x + x + 20f, g.z + z) - At(g.x + x - 20f, g.z + z)) / 40f, n = (At(g.x + x, g.z + z + 20f) - At(g.x + x, g.z + z - 20f)) / 40f, l = MathF.Sqrt(1f + e * e + n * n);
                            list.Add(g.x); list.Add(g.y); list.Add(g.z); list.Add(g.size); list.Add(-e / l); list.Add(-n / l);
                        }
                    }
                starts.Add(list.Count / 6);
                return list.ToArray();
            }

            /// <summary>The whole island as triangles about its middle: x, y, z and normal x, y, z per vertex, its cover
            /// (rock, sand, grass, the light left in the valleys), how wet it is with the highest ground round it, m, and the noise its woods stand by, and the indices.</summary>
            public void Model(out float[] vertices, out byte[] cover, out float[] moist, out int[] indices)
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
                moist = new float[list.Count * 3];
                for (int n = 0; n < list.Count; n++)
                {
                    int k = list[n], i = k % res, j = k / res;
                    float H(int q, int w) => Math.Max(0f, h[Math.Max(0, Math.Min(res - 1, w)) * res + Math.Max(0, Math.Min(res - 1, q))]);
                    float gx = (H(i + 1, j) - H(i - 1, j)) / (2f * cell), gz = (H(i, j + 1) - H(i, j - 1)) / (2f * cell);
                    float up = 1f / (float)Math.Sqrt(1f + gx * gx + gz * gz);
                    int q = n * 6;
                    vertices[q] = x0 + i * cell - x; vertices[q + 1] = h[k]; vertices[q + 2] = z0 + j * cell - z;
                    vertices[q + 3] = -gx * up; vertices[q + 4] = up; vertices[q + 5] = -gz * up;
                    moist[n * 3] = wet[k] / 255f;
                    moist[n * 3 + 2] = (noise != null ? noise[k] : 0f) - (ash != null ? 10f * ash[k] : 0f);   // far below −1: ash, no woods
                    float top = h[k];
                    for (int b = Math.Max(0, j - 3); b <= Math.Min(res - 1, j + 3); b++)
                        for (int a = Math.Max(0, i - 3); a <= Math.Min(res - 1, i + 3); a++) top = Math.Max(top, h[b * res + a]);
                    moist[n * 3 + 1] = top;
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

        /// <summary>The islands not by their real terrain yet that are to have models round this hole, or come soon to have.</summary>
        public List<int> ToModel(Hole hole)
        {
            var list = new List<int>();
            foreach (var i in isles.Values) if (!i.real && i.From(hole) < NearReach + 1500f) list.Add(i.index);
            return list;
        }

        /// <summary>The nearest of the islands not by its real terrain yet that <paramref name="has"/> it; −1: none.</summary>
        public int ToRefine(Hole hole, Func<int, bool> has, HashSet<int> not)
        {
            var list = new List<Isle>();
            foreach (var i in isles.Values) if (!i.real && !not.Contains(i.index) && !i.Inside(hole) && i.From(hole) < Reach) list.Add(i);
            list.Sort((a, b) => a.From(hole).CompareTo(b.From(hole)));
            foreach (var i in list) if (has(i.index)) return i.index;
            return -1;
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
                    // the heads and saddles the terrain cuts into a low top: bare, it is a table against the sky
                    float fx = p.x + (i - r) * cell, fz = p.z + (j - r) * cell;
                    v *= 1f - Broken * MapMath.Smoothstep(12f, 50f, v) * (1f - MapMath.Smoothstep(250f, 500f, v))
                         * MapMath.Saturate(0.5f + 0.9f * Noise2D.Fbm(p.seed + 21, fx / 700f, fz / 700f, 3));
                    isle.h[q] = v;
                }
            for (int j = 1; j < res - 1; j++)
                for (int i = 1; i < res - 1; i++)
                {
                    int q = j * res + i;
                    float v = isle.h[q];
                    if (v <= 0f) continue;
                    float gx = (isle.h[q + 1] - isle.h[q - 1]) / (2f * cell), gz = (isle.h[q + res] - isle.h[q - res]) / (2f * cell);
                    isle.rock[q] = (byte)(255f * MapMath.Smoothstep(0.8f, 1.3f, (float)Math.Sqrt(gx * gx + gz * gz)));
                    isle.sand[q] = (byte)(255f * (1f - MapMath.Smoothstep(2f, 5f, v)) * (1f - cliff[q]));
                    // grass and woods by the terrain's rule (MapBiomes), its places by a noise of the island's own
                    float px = isle.x0 + i * cell, pz = isle.z0 + j * cell;
                    // how wet, as on the terrain, without its slow noise
                    float side2 = Math.Max(-1f, Math.Min(1f, ((px - p.x) * (float)Math.Cos(p.windAng) + (pz - p.z) * (float)Math.Sin(p.windAng)) / (p.radius * 0.6f)));
                    float wet = MapMoisture.At(isl.noiseSeed, isl.exposure, p.peak, v, side2, 0f);
                    float veg = 0.5f + 0.5f * Noise2D.Fbm(p.seed, px / 260f, pz / 260f, 3);
                    isle.grass[q] = (byte)(255f * MapMath.Smoothstep(isl.forest - 0.05f, isl.forest + 0.05f, veg));
                    isle.wet[q] = (byte)(255f * wet);
                }
            for (int q = 0; q < n; q++) isle.h[q] += Crowns * MapMath.Smoothstep(2f, 8f, isle.h[q]) * (1f - isle.rock[q] / 255f);
            return isle;
        }

        /// <summary>The island by its own terrain (<see cref="WorldTerrain.MakeIsland"/>), every third cell: at a hole's rim the
        /// two meet.</summary>
        /// <param name="ash">0…1 per cell of the map: a volcano's bare ash and crater; null: none</param>
        public void Refine(int index, MapData map, float[] ash) => Take(ByLand(index, map, ash));
        /// <summary>The island as another is of its number; not if it is forgotten meanwhile.</summary>
        public void Take(Isle isle) { if (isles.ContainsKey(isle.index)) isles[isle.index] = isle; }

        /// <summary>For Refine, without touching the land (any thread).</summary>
        public Isle ByLand(int index, MapData map, float[] ash)
        {
            const int step = 3;
            var p = world.islands[index];
            int res = (map.resolution - 1) / step + 1;
            float cell = map.cellSize * step, own = WorldTerrain.Cell(s);
            float mx = (float)Math.Round(p.x / own) * own, mz = (float)Math.Round(p.z / own) * own;   // as WorldTerrain lays it
            var isle = New(index, mx + map.origin, mz + map.origin, cell, res);
            isle.real = true;
            var wet = map.Moisture;
            // #333 (the user: "the picture does not respect the rocks"): a steep face is rock whatever grows round it, as the
            // terrain's shader turns it (IslandTerrain: side); up to a slope of 1.9 shrubs and low trees cover a part of it (IslandFlora.Steep)
            var steep = new float[map.resolution * map.resolution];
            Parallel.For(1, map.resolution - 1, MapThreads.Options, j =>
            {
                for (int i = 1; i < map.resolution - 1; i++)
                {
                    int m = j * map.resolution + i;
                    float gx = (map.height[m + 1] - map.height[m - 1]) / (2f * map.cellSize), gz = (map.height[m + map.resolution] - map.height[m - map.resolution]) / (2f * map.cellSize);
                    steep[m] = MapMath.Smoothstep(1f, 1.9f, (float)Math.Sqrt(gx * gx + gz * gz));
                }
            });
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    int q = j * res + i, from = j * step * map.resolution + i * step;
                    float v = map.height[from];
                    var b = (Biome)map.biome[from];
                    if (v > 0f && b == Biome.Forest) v += Crowns;
                    isle.h[q] = v;
                    // the shares of what is on the cells round it, the near ones more: by its own cell alone the edge of a wood
                    // went in steps of 48 m
                    float all = 0f, rocky = 0f, sandy = 0f, grassy = 0f;
                    for (int w = -step; w <= step; w++)
                        for (int u = -step; u <= step; u++)
                        {
                            int mi = i * step + u, mj = j * step + w;
                            if (mi < 0 || mj < 0 || mi >= map.resolution || mj >= map.resolution) continue;
                            int m = mj * map.resolution + mi;
                            if (map.height[m] <= 0f) continue;
                            float share = (step + 1 - Math.Abs(u)) * (step + 1 - Math.Abs(w));
                            var on = (Biome)map.biome[m];
                            all += share;
                            if ((on == Biome.Rock || on == Biome.Cliff) && (steep[m] <= SteepFrom || steep[m] >= 1f)) rocky += share;   // a crest, a wall
                            else
                            {
                                rocky += share * steep[m];
                                share *= 1f - steep[m];
                                if (on == Biome.Grass) grassy += share;
                                else if (on != Biome.Forest && on != Biome.Rock && on != Biome.Cliff) sandy += share;
                            }
                        }
                    if (all <= 0f) { sandy = all = 1f; }   // the sea floor by the shore
                    float burnt = ash != null ? ash[from] : 0f;
                    if (ash != null) (isle.ash ??= new float[res * res])[q] = burnt;
                    isle.rock[q] = (byte)(255f * MapMath.Lerp(rocky / all, 1f, burnt));
                    isle.sand[q] = (byte)(255f * sandy / all * (1f - burnt));
                    isle.grass[q] = (byte)(255f * grassy / all * (1f - burnt));
                    isle.wet[q] = (byte)(255f * (wet != null ? wet[from] : 0.5f));
                }
            return isle;
        }

        /// <summary>How thick the woods of the islands with models stand, 1 the usual: by the terrain's own mask in the hole, so a
        /// glade cut by its edge goes on past it.</summary>
        /// <param name="at">by x, z from the hole's middle and the moisture; many threads</param>
        /// <param name="noiseAt">by x, z: the noise under it (IslandFlora.ForestNoise)</param>
        public void Thicken(Hole hole, Func<float, float, float, float> at, Func<float, float, float> noiseAt)
        {
            foreach (var isle in isles.Values)
            {
                if (isle.noise != null || isle.From(hole) >= ModelReach) continue;   // it stands in the world: once is enough
                var t = new float[isle.res * isle.res]; var noise = new float[isle.res * isle.res];
                Parallel.For(0, isle.res, MapThreads.Options, j =>
                {
                    for (int i = 0; i < isle.res; i++)
                    {
                        int q = j * isle.res + i;
                        if (isle.h[q] <= 0f) continue;
                        float x = isle.x0 + i * isle.cell - hole.x, z = isle.z0 + j * isle.cell - hole.z;
                        t[q] = at(x, z, isle.wet[q] / 255f);
                        noise[q] = noiseAt(x, z);
                    }
                });
                isle.thick = t;
                isle.noise = noise;
            }
        }

        /// <summary>A tree past the hole's rim: world x, z, the ground there, m, and where it grows (0 woods, 1 grass, 2 sand).</summary>
        public struct FringeTree { public float x, z, y, thick; public byte on, ridge; public uint dice; }
        /// <summary>The terrain's own islands get models too, for a comparison with their trees (FarIslands: -voyageFarOver).</summary>
        public static bool All;
        static readonly float SteepFrom = MapMath.Smoothstep(1f, 1.9f, 1.3f);
        internal const float FringeWide = 4000f;   // #358: the window ends 3.7–5 km from the ship, the trees stand to 7–8 (IslandFlora.WoodsFrom)
        const float FringeStep = 8f;

        /// <summary>The terrain's trees going on past its edge, over the models: which of them are drawn goes by the way from the ship, as on the
        /// terrain. None past the strip's end.</summary>
        public List<FringeTree> Fringe(Hole hole)
        {
            var list = new List<FringeTree>();
            foreach (var isle in isles.Values)
            {
                if (isle.From(hole) > FringeWide || isle.Inside(hole)) continue;
                float wide = (isle.res - 1) * isle.cell, reach = hole.half + FringeWide;
                int i0 = (int)Math.Ceiling(Math.Max(isle.x0, hole.x - reach) / FringeStep), i1 = (int)(Math.Min(isle.x0 + wide, hole.x + reach) / FringeStep);
                int j0 = (int)Math.Ceiling(Math.Max(isle.z0, hole.z - reach) / FringeStep), j1 = (int)(Math.Min(isle.z0 + wide, hole.z + reach) / FringeStep);
                for (int j = j0; j < j1; j++)
                    for (int i = i0; i < i1; i++)
                    {
                        float past = Math.Max(Math.Abs(i * FringeStep - hole.x), Math.Abs(j * FringeStep - hole.z)) - hole.half;
                        if (past < 8f || past > FringeWide) continue;
                        ulong hash = MapHash.Hash(0x307UL, ((ulong)(uint)i << 32) | (uint)j);
                        float a = (hash & 0xFFFF) / 65535f, b = ((hash >> 16) & 0xFFFF) / 65535f, c = ((hash >> 32) & 0xFFFF) / 65535f;
                        float keep = Math.Min(1f, (FringeWide - past) / 500f);
                        if (c > keep) continue;
                        float x = (i + a) * FringeStep, z = (j + b) * FringeStep, h = isle.At(x, z);
                        if (h < 1.5f) continue;
                        int q = (int)((z - isle.z0) / isle.cell + 0.5f) * isle.res + (int)((x - isle.x0) / isle.cell + 0.5f);
                        if (isle.rock[q] > 128) continue;
                        byte on = isle.sand[q] > 128 ? (byte)2 : isle.grass[q] > 115 ? (byte)1 : (byte)0;
                        if (c > keep * (on == 0 ? 1f : on == 1 ? 0.25f : 0.1f)) continue;
                        if (on == 0) h -= Crowns * MapMath.Smoothstep(2f, 8f, h);
                        list.Add(new FringeTree { x = x, z = z, y = h, thick = isle.thick != null ? isle.thick[q] : 1f, on = on, dice = (uint)(hash >> 40), ridge = World.IslandFlora.RidgeAt(isle.At, x, z) });
                    }
            }
            return list;
        }

        /// <summary>The map of the land that has models: texels a side, its side, m (about the hole's middle).</summary>
        public const int LandSize = 1024;
        public static float LandSide(Hole hole) => 2f * (hole.half + NearReach);
        /// <summary>The side of the wide map, all the land of the horizon, m.</summary>
        public const float WideSide = 88000f;

        /// <summary>The land round the hole for the sea's mirror and the models' own shadow: height and distance to the nearest
        /// land, m, by rows of z. In the hole only the islands taken from their terrain, the same as it. It stands in the world:
        /// nothing in it depends on the camera.</summary>
        /// <param name="wide">the wide map, made before; null: this is the wide one</param>
        public float[] LandMap(Hole hole, float[] wide, out float highest)
        {
            const int n = LandSize;
            float side = wide != null ? LandSide(hole) : WideSide, texel = side / n, x0 = hole.x - side * 0.5f + texel * 0.5f, z0 = hole.z - side * 0.5f + texel * 0.5f;
            var h = new float[n * n];
            foreach (var isle in isles.Values)
            {
                if (!isle.real && isle.Inside(hole)) continue;
                float across = (isle.res - 1) * isle.cell;
                int i0 = Math.Max(0, (int)((isle.x0 - x0) / texel)), i1 = Math.Min(n - 1, (int)((isle.x0 + across - x0) / texel) + 1);
                int j0 = Math.Max(0, (int)((isle.z0 - z0) / texel)), j1 = Math.Min(n - 1, (int)((isle.z0 + across - z0) / texel) + 1);
                if (i0 > i1 || j0 > j1) continue;
                Parallel.For(j0, j1 + 1, MapThreads.Options, j =>
                {
                    for (int i = i0; i <= i1; i++)
                    {
                        float px = x0 + i * texel, pz = z0 + j * texel;
                        if (!isle.real && hole.Has(px, pz)) continue;
                        h[j * n + i] = Math.Max(h[j * n + i], isle.At(px, pz));
                    }
                });
            }
            var land = new bool[n * n];
            highest = 0f;
            for (int k = 0; k < land.Length; k++) { land[k] = h[k] > 0f; highest = Math.Max(highest, h[k]); }
            var o = new float[n * n * 2];
            var away = new float[n * n];
            if (highest > 0f) DistanceField.Compute(land, n, away, new int[n * n]);
            for (int k = 0; k < land.Length; k++) { o[k * 2] = h[k]; o[k * 2 + 1] = highest > 0f ? away[k] * texel : side; }
            // the nearest land may lie past this map's edge: a ray must not jump over it
            if (wide != null)
            {
                float big = WideSide / n;
                for (int k = 0; k < land.Length; k++)
                {
                    int i = Math.Max(0, Math.Min(n - 1, (int)((x0 + k % n * texel - hole.x) / big + n * 0.5f))), j = Math.Max(0, Math.Min(n - 1, (int)((z0 + k / n * texel - hole.z) / big + n * 0.5f)));
                    // only where that edge is nearer than the land on the map: the wide map's distances are coarse
                    int ki = k % n, kj = k / n;
                    float rim = Math.Min(Math.Min(ki, n - 1 - ki), Math.Min(kj, n - 1 - kj)) * texel;
                    if (o[k * 2 + 1] > rim) o[k * 2 + 1] = Math.Min(o[k * 2 + 1], Math.Max(rim, wide[(j * n + i) * 2 + 1] - 1.5f * big));
                }
            }
            return o;
        }

        /// <summary>Where the fog gathers on land: how far a place lies below the ground 300 m round it, 0 on a ridge, 128 on a
        /// plain, 255 in a valley. The size and place of the near <see cref="LandMap"/>; in the hole by the terrain itself.</summary>
        /// <param name="near">the near land map</param>
        /// <param name="terrain">the terrain's heights, null: none</param>
        public static byte[] Hollows(Hole hole, float[] near, MapData terrain)
        {
            const int n = LandSize, reach = 7;   // two passes of a box: ≈ 300 m round
            float side = LandSide(hole), texel = side / n, low = -side * 0.5f + texel * 0.5f;
            var h = new float[n * n];
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    float x = low + i * texel, z = low + j * texel, high = near[(j * n + i) * 2];
                    if (terrain != null && Math.Abs(x) < hole.half && Math.Abs(z) < hole.half)
                    {
                        int a = (int)((x - terrain.origin) / terrain.cellSize + 0.5f), b = (int)((z - terrain.origin) / terrain.cellSize + 0.5f);
                        if (a >= 0 && b >= 0 && a < terrain.resolution && b < terrain.resolution)
                        {
                            // over the last 300 m to the models' heights (their woods raised by the crowns): no step at the edge
                            float inside = (hole.half - Math.Max(Math.Abs(x), Math.Abs(z))) / 300f, own = terrain.height[b * terrain.resolution + a];
                            high = high > 0f ? high + (own - high) * Math.Min(1f, inside) : own;
                        }
                    }
                    h[j * n + i] = Math.Max(0f, high);
                }
            var mean = (float[])h.Clone();
            var line = new float[n * n];
            for (int pass = 0; pass < 4; pass++)   // along x, along z, twice
            {
                bool across = (pass & 1) == 0;
                var from = mean; var to = line;
                Parallel.For(0, n, MapThreads.Options, r =>
                {
                    int At(int c) => across ? r * n + c : c * n + r;
                    float sum = from[At(0)] * (reach + 1);
                    for (int c = 1; c <= reach; c++) sum += from[At(c)];
                    for (int c = 0; c < n; c++)
                    {
                        to[At(c)] = sum / (2 * reach + 1);
                        sum += from[At(Math.Min(n - 1, c + reach + 1))] - from[At(Math.Max(0, c - reach))];
                    }
                });
                mean = to; line = from;
            }
            var o = new byte[n * n];
            for (int k = 0; k < o.Length; k++) o[k] = (byte)(255f * Math.Max(0f, Math.Min(1f, 0.5f + (mean[k] - h[k]) / 70f)));
            return o;
        }

        /// <summary>
        /// The world's shoals (M22.16) in the near <see cref="LandMap"/>, whose second number the sea and the minimap past the
        /// terrain read as a depth: 2 m at the shore and 5 cm more a metre off it (FarShoal, FarIslands.hlsl).
        /// </summary>
        public void Shoals(Hole hole, float[] near)
        {
            if (!(WorldFloor.Of(world) is WorldFloor floor)) return;
            const int n = LandSize;
            float texel = LandSide(hole) / n, low = (0.5f - n * 0.5f) * texel, cells = floor.n / floor.size, middle = floor.n * 0.5f;
            Parallel.For(0, n, MapThreads.Options, j =>
            {
                for (int i = 0; i < n; i++)
                {
                    int k = (j * n + i) * 2;
                    if (near[k] > 0f || !floor.At((hole.x + low + i * texel) * cells + middle, (hole.z + low + j * texel) * cells + middle, out float depth, out _, out _)) continue;
                    near[k + 1] = Math.Min(near[k + 1], Math.Max(0f, -WorldTerrain.Fading(depth, -50f) - 2f) / 0.05f);
                }
            });
        }

        /// <summary>The levels of a <see cref="LandMap"/> for the mirror's march: the highest ground and the nearest land of the
        /// four below, not their means — a ray read from afar walked through an island's thin top (a tenth of the rays
        /// missed: the pale stripes in the mirror).</summary>
        public static List<float[]> Levels(float[] map)
        {
            var all = new List<float[]> { map };
            for (int k = LandSize / 2; k >= 1; k /= 2)
            {
                var from = all[all.Count - 1];
                var to = new float[k * k * 2];
                for (int j = 0; j < k; j++)
                    for (int i = 0; i < k; i++)
                    {
                        int a = (j * 4 * k + i * 2) * 2, b = a + 2, c = a + 4 * k, d = c + 2, q = (j * k + i) * 2;
                        to[q] = Math.Max(Math.Max(from[a], from[b]), Math.Max(from[c], from[d]));
                        to[q + 1] = Math.Min(Math.Min(from[a + 1], from[b + 1]), Math.Min(from[c + 1], from[d + 1]));
                    }
                all.Add(to);
            }
            return all;
        }

        Isle New(int index, float x0, float z0, float cell, int res)
        {
            var p = world.islands[index];
            return new Isle
            {
                kind = !RockRelief.Rocky(p.type) ? RockRelief.Limestone : p.volcano ? RockRelief.Basalt : RockRelief.Geology((int)(p.seed ^ (p.seed >> 32)), p.theme, 0),
                index = index, x = p.x, z = p.z, radius = p.radius, x0 = x0, z0 = z0, cell = cell, res = res,
                h = new float[res * res], wet = new byte[res * res], rock = new byte[res * res], sand = new byte[res * res], grass = new byte[res * res],
            };
        }

        /// <summary>
        /// The horizon round (<paramref name="ox"/>, <paramref name="oz"/>): <see cref="Rows"/> × <see cref="Columns"/> ×
        /// <see cref="Channels"/> floats; column 0 looks south, then west, north, east. The layers (<see cref="Layers"/>) nearest first: the slope up
        /// to the top (seen from sea level, the Earth's curve taken off), the distance of it, km, how the sun lights the face,
        /// the distance of the shore before it, km. An island that has a model (nearer the hole than <see cref="Reach"/>) is in
        /// the last row only. <paramref name="top"/>, <paramref name="ridgeTop"/>: the highest slope of all and of the ridges.
        /// </summary>
        /// <param name="eye">the camera's height, m: what stands highest against the sky is another place from above than from the sea</param>
        public float[] Bake(float ox, float oz, float eye, Hole hole, float sunX, float sunY, float sunZ, out float top, out float ridgeTop)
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
                const int all = Ridges;
                float high = Nothing;
                Span<float> bestSeen = stackalloc float[Ridges];
                bestSeen.Fill(-10f);
                Span<float> best = stackalloc float[all], at = stackalloc float[all], shore = stackalloc float[all], sumW = stackalloc float[all], sumLit = stackalloc float[all];
                for (int r = 0; r < all; r++) { best[r] = Nothing; at[r] = shore[r] = 20000f; sumW[r] = sumLit[r] = 0f; }
                for (int n = 0; n < near.Length; n++)
                {
                    if (MapMath.AngleDiff(az, mid[n]) > wide[n]) continue;
                    var isle = near[n];
                    float to = (isle.res - 1) * isle.cell, t0 = 0f, t1 = 1e9f;
                    Clip(isle.x0 - ox, isle.x0 + to - ox, dx, ref t0, ref t1);
                    Clip(isle.z0 - oz, isle.z0 + to - oz, dz, ref t0, ref t1);
                    float shoreAt = 0f, step = isle.cell * 0.5f;
                    for (float d = Math.Max(t0, 200f); d < t1; d += step)
                    {
                        float px = ox + dx * d, pz = oz + dz * d, h = isle.At(px, pz);
                        if (h <= 0f || hole.Has(px, pz)) continue;
                        if (shoreAt == 0f) shoreAt = d;   // its first: a bay behind it is no gap in the silhouette
                        float t = (h - d * d / (2f * EarthR)) / d;
                        int layer = 0;
                        while (layer < Ridges - 1 && d > Layers[layer]) layer++;
                        high = Math.Max(high, t);
                        float seen2 = t - eye / d;
                        bool own = !modelled[n] && t > Nothing && seen2 > bestSeen[layer];
                        if (!own) continue;
                        float e = isle.cell, gx = (isle.At(px + e, pz) - isle.At(px - e, pz)) / (2f * e), gz = (isle.At(px, pz + e) - isle.At(px, pz - e)) / (2f * e);
                        float lit = Math.Max(0f, (sunY - gx * sunX - gz * sunZ) / (float)Math.Sqrt(1f + gx * gx + gz * gz));
                        float w = Math.Min(0.003f, seen2 - bestSeen[layer]);
                        bestSeen[layer] = seen2;
                        sumW[layer] += w; sumLit[layer] += w * lit;
                        best[layer] = t; at[layer] = d; shore[layer] = shoreAt;
                    }
                }
                tops[c] = high;
                ridges[c] = Nothing;
                for (int r = 0; r < Ridges; r++) ridges[c] = Math.Max(ridges[c], best[r]);
                for (int r = 0; r < Ridges; r++)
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
