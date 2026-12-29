using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>
    /// A square of the career world big enough for one battle map (MECHANICS.md M22.8). Its center lies on the world's own
    /// 16 m lattice (<see cref="WorldTerrain.Cell"/>), so every island keeps its cells whichever square shows it.
    /// </summary>
    public readonly struct WorldPlace
    {
        /// <summary>The island it was asked for.</summary>
        public readonly int island;
        /// <summary>The center, lattice nodes east and north of the world's middle.</summary>
        public readonly int nodeX, nodeZ;

        public WorldPlace(int island, int nodeX, int nodeZ) { this.island = island; this.nodeX = nodeX; this.nodeZ = nodeZ; }
    }

    /// <summary>
    /// The terrain of the career world by its islands' passports (#305). Each island is made whole and alone, on a grid of
    /// its own, then the pieces that fall into a <see cref="WorldPlace"/> are laid on the world's sea floor. The shallows of
    /// two islands never overlap (WorldGenerator), so the higher ground simply wins. Pure C#, no UnityEngine.
    /// </summary>
    public static class WorldTerrain
    {
        /// <summary>Past the coast's bound circle, generator units: there every shelf is deeper than the open sea floor.</summary>
        const float Skirt = 800f;
        /// <summary>An island longer than this is seen through a square about the ship, not about its middle, m.</summary>
        const float WholeSide = 7000f;
        /// <summary>Such squares stand this far apart, m: a second visit nearby finds the first one's file.</summary>
        const float PlaceStep = 2500f;
        /// <summary>An island comes into a square if its coast is within this of it, m: its shallows show in the water.</summary>
        const float NearCoast = 600f;
        /// <summary>Cells over which land goes under water at the square's rim: past it the sea shader repeats the last texel.</summary>
        internal const int Rim = 10;
        const float RimDepth = 20f;   // m
        /// <summary>#375: the world is kept by tiles of so many cells a side, a sixteenth of a square's; every square lies on them.</summary>
        public const int TileNodes = 39;

        /// <summary>The highest a point of height <paramref name="h"/> may stand at a square's rim, <paramref name="share"/> 0 at its edge … 1 where the rim ends.</summary>
        internal static float Sunk(float h, float share) => h > 0f ? h * share - RimDepth * (1f - share) : -RimDepth * (1f - share);

        /// <summary>A square's middle on the tiles' lattice.</summary>
        public static int OnTiles(int node) => (int)Math.Round(node / (double)TileNodes) * TileNodes;

        /// <summary>Step of the world's lattice, m.</summary>
        public static float Cell(MapGenSettings s) => s.cellSize * s.worldScale;

        /// <summary>The rim of a square where its land goes under water, m.</summary>
        internal static float RimWidth(MapGenSettings s) => (Rim + 1) * Cell(s);

        static int Node(float world, MapGenSettings s) => (int)Math.Round(world / Cell(s));

        static ulong SeabedSeed(WorldData w) => MapHash.Hash((ulong)(uint)w.seed, MapStream.World, 0x5EAUL);

        public static float X(WorldPlace p, MapGenSettings s) => p.nodeX * Cell(s);
        public static float Z(WorldPlace p, MapGenSettings s) => p.nodeZ * Cell(s);

        /// <summary>The square in which a ship at (<paramref name="x"/>, <paramref name="z"/>), world m, sees the island.</summary>
        public static WorldPlace PlaceFor(WorldData w, int island, float x, float z, MapGenSettings s)
        {
            Bounds(w.islands[island], out float x0, out float x1, out float z0, out float z1);
            return new WorldPlace(island, OnTiles(Node(Middle(x0, x1, x), s)), OnTiles(Node(Middle(z0, z1, z), s)));
        }

        /// <summary>The square for a ship far from any island: about her, by the same steps.</summary>
        public static WorldPlace PlaceAtSea(WorldData w, float x, float z, MapGenSettings s) => new WorldPlace(
            Math.Max(0, Nearest(w, x, z, 1e6f)),
            OnTiles(Node((float)Math.Round(x / PlaceStep) * PlaceStep, s)), OnTiles(Node((float)Math.Round(z / PlaceStep) * PlaceStep, s)));

        /// <summary>The island whose coast is nearest to the point; −1: none within <paramref name="within"/> m.</summary>
        public static int Nearest(WorldData w, float x, float z, float within)
        {
            int at = -1;
            double best = (double)within * within;
            for (int k = 0; k < w.islands.Count; k++)
            {
                Bounds(w.islands[k], out float x0, out float x1, out float z0, out float z1);
                double bx = Math.Max(0f, Math.Max(x0 - x, x - x1)), bz = Math.Max(0f, Math.Max(z0 - z, z - z1));
                if (bx * bx + bz * bz >= best || w.islands[k].outline == null) continue;
                foreach (var r in w.islands[k].outline)
                    for (int i = 0; i + 1 < r.Length; i += 2)
                    {
                        int q = (i + 2) % r.Length;
                        double ex = r[q] - r[i], ez = r[q + 1] - r[i + 1], l = ex * ex + ez * ez;
                        double t = l > 0.0 ? Math.Max(0.0, Math.Min(1.0, ((x - r[i]) * ex + (z - r[i + 1]) * ez) / l)) : 0.0;
                        double dx = r[i] + ex * t - x, dz = r[i + 1] + ez * t - z, d = dx * dx + dz * dz;
                        if (d < best) { best = d; at = k; }
                    }
            }
            return at;
        }

        static float Middle(float a, float b, float ship)
        {
            float mid = (a + b) * 0.5f, spare = (b - a - WholeSide) * 0.5f;
            if (spare <= 0f) return mid;
            int most = (int)Math.Ceiling(spare / PlaceStep);
            return mid + PlaceStep * Math.Max(-most, Math.Min(most, (int)Math.Round((ship - mid) / PlaceStep)));
        }

        static void Bounds(IslandPassport p, out float x0, out float x1, out float z0, out float z1)
        {
            x0 = z0 = float.MaxValue; x1 = z1 = float.MinValue;
            if (p.outline != null)
                foreach (var ring in p.outline)
                    for (int i = 0; i + 1 < ring.Length; i += 2)
                    {
                        x0 = Math.Min(x0, ring[i]); x1 = Math.Max(x1, ring[i]);
                        z0 = Math.Min(z0, ring[i + 1]); z1 = Math.Max(z1, ring[i + 1]);
                    }
            if (x0 <= x1) return;
            x0 = p.x - p.radius; x1 = p.x + p.radius; z0 = p.z - p.radius; z1 = p.z + p.radius;
        }

        /// <summary>The islands that lie in the square, by index in the world.</summary>
        public static List<int> IslandsIn(WorldData w, WorldPlace place, MapGenSettings s)
        {
            float cx = X(place, s), cz = Z(place, s), half = s.mapSize * s.worldScale * 0.5f + NearCoast;
            var list = new List<int>();
            for (int i = 0; i < w.islands.Count; i++)
            {
                Bounds(w.islands[i], out float x0, out float x1, out float z0, out float z1);
                if (x1 > cx - half && x0 < cx + half && z1 > cz - half && z0 < cz + half) list.Add(i);
            }
            return list;
        }

        /// <summary>The whole island about its own center (moved onto the lattice, 11 m at most), m.</summary>
        public static MapData MakeIsland(WorldData w, int index, MapGenSettings s)
        {
            var p = w.islands[index];
            var isl = p.CreateIsland();
            isl.home = true;
            isl.homeSeed = (int)(p.seed ^ (p.seed >> 32));
            isl.homeTheme = p.theme;
            float half = Math.Max(isl.BoundRadius + Skirt, isl.HasSubmerged ? isl.SubmergedReach(s.seabedDepth + s.seabedVariation) : 0f);
            var own = s.ForIsland(2f * (float)Math.Ceiling(half / s.cellSize) * s.cellSize, Smallest(p, s));
            var map = ArchipelagoGenerator.GenerateIsland(isl, p.theme, isl.homeSeed, p.windAng, own, SeabedSeed(w),
                                                          Node(p.x, s) * s.cellSize, Node(p.z, s) * s.cellSize);
            // Compose gives all of its land to the one island
            float top = 0f;
            for (int k = 0; k < map.height.Length; k++) if (map.owner[k] >= 0 && map.height[k] > top) top = map.height[k];
            foreach (var made in map.islands) made.top = top;
            return map;
        }

        /// <summary>The smallest piece of land kept, units²: whatever the outline shows has to stay (its grid measures the
        /// areas a little differently, and an island of 30 ha vanished whole).</summary>
        static float Smallest(IslandPassport p, MapGenSettings s)
        {
            float least = s.minIslandArea * s.worldScale * s.worldScale;
            if (p.outline != null)
                foreach (var r in p.outline)
                {
                    double twice = 0.0;   // + for land, − for the water inside it
                    for (int i = 0; i < r.Length; i += 2)
                    {
                        int q = (i + 2) % r.Length;
                        twice += (r[i] - p.x) * (double)(r[q + 1] - p.z) - (r[q] - p.x) * (double)(r[i + 1] - p.z);
                    }
                    if (twice > 0.0) least = Math.Min(least, 0.4f * (float)twice);
                }
            return least / (s.worldScale * s.worldScale);
        }

        /// <summary>
        /// The square's map from its islands' (<see cref="MakeIsland"/>, asked for one by one: a big one takes much memory).
        /// Map coordinates = world − the square's center.
        /// </summary>
        public static MapData Compose(WorldData w, WorldPlace place, MapGenSettings s, Func<int, MapData> island)
        {
            var main = w.islands[place.island];
            int res = (int)Math.Round(s.mapSize / s.cellSize) + 1, mid = (res - 1) / 2, n = res * res;
            var map = new MapData
            {
                seed = SeedOf(w), theme = main.theme, style = MapStyle.MainIsland, windAng = w.windAng,
                resolution = res, cellSize = Cell(s), noiseX = X(place, s), noiseZ = Z(place, s), world = true,
            };
            map.size = (res - 1) * map.cellSize;
            map.origin = -mid * map.cellSize;
            var h = map.height = new float[n];
            var owner = map.owner = new int[n];
            map.talus = new float[n];
            map.channel = new float[n];
            ulong sb = MapHash.Hash(SeabedSeed(w), MapStream.Seabed, 0), sb2 = MapHash.Hash(SeabedSeed(w), MapStream.Seabed, 1);
            System.Threading.Tasks.Parallel.For(0, res, MapThreads.Options, j =>
            {
                float z = (j - mid) * s.cellSize + place.nodeZ * s.cellSize;
                for (int i = 0; i < res; i++)
                {
                    h[j * res + i] = ArchipelagoGenerator.Seabed(s, sb, sb2, (i - mid) * s.cellSize + place.nodeX * s.cellSize, z);
                    owner[j * res + i] = -1;
                }
            });
            map.biome = MapBiomes.Classify(map, owner, null, new bool[n], null, null, null, MapHash.Hash(SeabedSeed(w), MapStream.Biome));

            foreach (int index in IslandsIn(w, place, s))
            {
                var t = island(index);
                var p = w.islands[index];
                int tr = t.resolution, di = Node(p.x, s) - place.nodeX + mid - (tr - 1) / 2, dj = Node(p.z, s) - place.nodeZ + mid - (tr - 1) / 2;
                int own = map.islands.Count;
                for (int j = Math.Max(0, dj); j < Math.Min(res, dj + tr); j++)
                    for (int i = Math.Max(0, di); i < Math.Min(res, di + tr); i++)
                    {
                        int k = j * res + i, q = (j - dj) * tr + i - di;
                        if (t.height[q] <= h[k]) continue;
                        h[k] = t.height[q]; map.biome[k] = t.biome[q]; map.talus[k] = t.talus[q]; map.channel[k] = t.channel != null ? t.channel[q] : 0f;
                        owner[k] = t.owner[q] >= 0 ? own : -1;
                    }
                foreach (var isl in t.islands)
                {
                    isl.x += (Node(p.x, s) - place.nodeX) * map.cellSize;
                    isl.z += (Node(p.z, s) - place.nodeZ) * map.cellSize;
                    map.islands.Add(isl);
                }
                map.rias += t.rias; map.necks += t.necks; map.bars += t.bars;
                map.generationSeconds += t.generationSeconds;
            }
            if (WorldFloor.Of(w) is WorldFloor floor) Shoals(map, floor, SeabedSeed(w));

            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    int edge = Math.Min(Math.Min(i, j), Math.Min(res - 1 - i, res - 1 - j)), k = j * res + i;
                    if (edge >= Rim) continue;
                    float share = edge / (float)Rim, most = Sunk(h[k], share);
                    if (h[k] <= most) continue;
                    if (h[k] >= 0f && most < 0f) { map.biome[k] = (byte)Biome.SeabedRock; owner[k] = -1; }
                    h[k] = most;
                }
            return map;
        }

        /// <summary>By a coast the island's own shelf stays: the floor's cells of 250 m know its bays only roughly, m.</summary>
        const float OwnShelf = 60f, FloorWhole = 280f;
        /// <summary>From here down the world's floor passes into the open sea's own, m.</summary>
        const float FloorFades = 16f;
        /// <summary>A reef that dries on the chart lies this deep: no land without an island, m.</summary>
        const float ReefTop = 0.6f;

        /// <summary>The world's plateaus, banks and reefs rise from the open sea's floor (MECHANICS.md M22.16).</summary>
        static void Shoals(MapData map, WorldFloor floor, ulong seed)
        {
            int res = map.resolution, n = res * res;
            var h = map.height;
            var land = new bool[n];
            bool any = false;
            for (int k = 0; k < n; k++) any |= land[k] = h[k] > 0f;
            var off = new float[n];   // from the nearest coast, cells
            if (any) DistanceField.Compute(land, res, off, new int[n]);
            ulong swell = MapHash.Hash(seed, MapStream.Seabed, 2), heads = MapHash.Hash(seed, MapStream.Seabed, 3);
            var raised = new bool[n];
            var reef = new bool[n];
            float toFloor = floor.n / floor.size, middle = floor.n * 0.5f;
            System.Threading.Tasks.Parallel.For(0, res, MapThreads.Options, j =>
            {
                float z = map.WorldZ(j) + map.noiseZ;
                for (int i = 0; i < res; i++)
                {
                    int k = j * res + i;
                    if (land[k]) continue;
                    float near = any ? Step((off[k] * map.cellSize - OwnShelf) / (FloorWhole - OwnShelf)) : 1f;
                    float x = map.WorldX(i) + map.noiseX;
                    if (near <= 0f || !floor.At(x * toFloor + middle, z * toFloor + middle, out float depth, out _, out _)) continue;
                    // the cells are wide: the ground between them is uneven
                    float rough = Noise2D.Fbm(swell, x / 420f, z / 420f, 3), head = Noise2D.Fbm(heads, x / 150f, z / 150f, 2);
                    // but no shallower than the class of ships the chart gives it: a fairway stays open
                    float open = depth > 8.8f ? 8.8f : depth > 5.9f ? 5.9f : ReefTop;
                    depth = Math.Max(open, depth + Math.Min(2f, 0.3f * depth) * rough);
                    // coral heads, in patches and only where the light reaches
                    float grown = head + Noise2D.Fbm(heads, x / 900f + 37f, z / 900f, 2) - 0.3f - 0.15f * Math.Max(0f, depth - 2f);
                    bool coral = depth < 5f && grown > 0f;
                    if (coral) depth = Math.Max(ReefTop, depth - 2.5f * Math.Min(1f, grown * 4f));
                    float to = h[k] + (Fading(depth, h[k]) - h[k]) * near;
                    if (to <= h[k]) continue;
                    h[k] = to;
                    raised[k] = true;
                    reef[k] = coral;
                    map.talus[k] = 0f;
                    map.owner[k] = -1;
                }
            });
            var ground = MapBiomes.Classify(map, map.owner, null, reef, null, null, null, MapHash.Hash(seed, MapStream.Biome));
            for (int k = 0; k < n; k++) if (raised[k]) map.biome[k] = ground[k];
        }

        /// <summary>The height of the ground at a depth of the world's floor, passing into the open sea's own.</summary>
        internal static float Fading(float depth, float sea) =>
            -depth + (sea + depth) * Step((depth - FloorFades) / (WorldFloor.Deep * WorldFloor.Unit - FloorFades));

        static float Step(float t) { t = Math.Max(0f, Math.Min(1f, t)); return t * t * (3f - 2f * t); }

        /// <summary>The seed of the square's looks (ground patches, plants): one for the whole world.</summary>
        public static int SeedOf(WorldData w)
        {
            int seed = (int)(MapHash.Hash((ulong)(uint)w.seed, MapStream.World, 0x7E44UL) & 0x7FFFFFFF);
            return seed != 0 ? seed : 1;
        }
    }
}
