using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>
    /// A generated map: a square height grid in meters (+ land above the sea, − depth), centered on the world origin.
    /// Cell (i, j) covers x = origin + i·cellSize … , z = origin + j·cellSize …; heights are stored at cell corners.
    /// </summary>
    public sealed class MapData
    {
        /// <summary>
        /// Generator version. Raise it whenever the algorithm changes so that a seed shared as "v1 #1234" still means
        /// the map it meant (old versions are not kept, but the mismatch is visible).
        /// </summary>
        public const int GeneratorVersion = 21;   // v21 (2026-12-30, #379): no beds cut into the sandstone; v20 (2026-12-17, #223): cliffs in stretches by each island's own coast, their height varies along the shore, a beach foot under the mountain, no spires; v19 (2026-12-17, #222): sea stacks only off steep shores, in groups; v18 (2026-12-11, #76): no needles — the grid's single-cell spikes cut (ArchipelagoGenerator.Despike), basalt crests from the 3×3 mean; v16 (2026-12-11): whole catchments, rias, wave-built bars, coast by rock and swell, calderas, Coast / Strait maps

        public int seed;
        public int version = GeneratorVersion;
        public MapStyle style;
        public MapTheme theme;
        public int resolution;          // vertices per side
        public float cellSize;          // m
        public float size;              // m, = (resolution − 1) · cellSize
        public float origin;            // world x and z of vertex (0, 0)
        public float[] height;          // resolution², row-major (index = j · resolution + i)
        public byte[] biome;            // resolution², see Biome
        /// <summary>v14: how deep the scree fill is at each cell, 0…1 over 6 m (Talus); null before v14.</summary>
        public float[] talus;
        /// <summary>#375, in the career's world: the river courses (IslandFlora.ChannelMap) by the whole island's waters, laid into every
        /// window with its ground; null: made from this map.</summary>
        public float[] channel;
        public List<Island> islands = new List<Island>();
        public float generationSeconds;
        /// <summary>The northern map (M21): ice instead of islands; null on an island map.</summary>
        public IceMap ice;
        /// <summary>v16: the direction the map's prevailing swell comes from, rad (world angle): the islands' cliffs face
        /// it, their beaches, wide shallows and reefs lie in its lee.</summary>
        public float windAng;
        /// <summary>Added to a point (m) before the rock detail's noise: a piece of the career world (M22.8) lies there in
        /// the world, so the same rock looks the same on every piece that holds it. 0 on a battle map.</summary>
        public float noiseX, noiseZ;
        /// <summary>#354: a piece of the career world: every pattern (woods, ground, sea floor) is taken by the world's coordinates.</summary>
        public bool world;
        /// <summary>The cell's place on the world's lattice; on a battle map its own.</summary>
        public int NodeX(int i) => world ? (int)Math.Round(noiseX / cellSize) + i - (resolution - 1) / 2 : i;
        public int NodeZ(int j) => world ? (int)Math.Round(noiseZ / cellSize) + j - (resolution - 1) / 2 : j;
        /// <summary>What a cell's random numbers start from: in the world the same in every piece that holds the cell.</summary>
        public ulong CellKey(int i, int j) => world ? (ulong)(uint)NodeX(i) << 32 | (uint)NodeZ(j) : (ulong)(j * resolution + i);
        /// <summary>v16: extra open water wanted round a battle start on this map, m (see <see cref="StartScore"/>).</summary>
        public float startNear = StartNearIslands;
        /// <summary>v16, for the logs: drowned river valleys, sand necks to islets, bars across bays on this map.</summary>
        public int rias, necks, bars;
        /// <summary>#222, for Tools/MapGenPreview (not cached): sea stacks on this map, and how many of them stand off a gentle shore (no land
        /// over ≈ 22 m within ≈ 50 m — a beach, not a cliff).</summary>
        public int seaStacks, seaStacksGentle;
        /// <summary>v16: per cell, the index in <see cref="islands"/> of the island whose land it is; −1 for the sea
        /// floor that no island stamped. Null on the ice.</summary>
        public int[] owner;

        float[] moisture;
        bool moistureMade;
        readonly object moistureLock = new object();
        /// <summary>How wet the land is per cell, 0 dry … 0.5 … 1 wet (<see cref="MapMoisture"/>, M19.29); null on the
        /// ice. Looks only; made on first use.</summary>
        public float[] Moisture
        {
            get
            {
                if (moistureMade) return moisture;
                lock (moistureLock)
                {
                    if (!moistureMade) { moisture = MapMoisture.Compute(this); moistureMade = true; }
                }
                return moisture;
            }
        }

        /// <summary>Battle start: player and enemy positions, m (world x, z), in open deep water; see <see cref="FindStarts"/>.</summary>
        public float playerX, playerZ, enemyX, enemyZ;
        /// <summary>False if no pair met the requirements even after relaxing them (then the starts are a fallback).</summary>
        public bool startsFound;

        public float WorldX(int i) => origin + i * cellSize;
        public float WorldZ(int j) => origin + j * cellSize;

        public float At(int i, int j) => height[j * resolution + i];

        /// <summary>Bilinear height at a world point; outside the map, the nearest edge value.</summary>
        public float Sample(float x, float z)
        {
            float fx = (x - origin) / cellSize, fz = (z - origin) / cellSize;
            fx = Math.Max(0f, Math.Min(resolution - 1.001f, fx));
            fz = Math.Max(0f, Math.Min(resolution - 1.001f, fz));
            int i = (int)fx, j = (int)fz;
            float tx = fx - i, tz = fz - j;
            int k = j * resolution + i;
            float a = height[k], b = height[k + 1], c = height[k + resolution], d = height[k + resolution + 1];
            return (a * (1f - tx) + b * tx) * (1f - tz) + (c * (1f - tx) + d * tx) * tz;
        }

        /// <summary>Water depth at a point, m (0 on land).</summary>
        public float Depth(float x, float z) => Math.Max(0f, -Sample(x, z));

        /// <summary>
        /// Picks the battle start: two points <paramref name="separation"/> m apart, each with water deeper than
        /// <paramref name="minDepth"/> for <paramref name="openRadius"/> m around it and deep water on the line between
        /// them. Prefers points near the map center; islands may stand anywhere, so the center itself may be land.
        /// </summary>
        public void FindStarts(float separation, float openRadius, float minDepth, ulong seed)
        {
            int n = resolution * resolution;
            var shallow = new bool[n];
            for (int k = 0; k < n; k++) shallow[k] = height[k] > -minDepth;
            var open = new float[n];
            var near = new int[n];
            DistanceField.Compute(shallow, resolution, open, near);
            var rng = new MapRandom(seed);

            for (float need = openRadius; need >= openRadius * 0.4f; need *= 0.75f)
            {
                float needCells = need / cellSize;
                // candidates on a coarse grid, nearest to the center first (with a little jitter so it is not always
                // the same side)
                var cand = new List<(float d, int i, int j)>();
                int stepC = Math.Max(1, (int)(40f / cellSize));
                for (int j = 0; j < resolution; j += stepC)
                    for (int i = 0; i < resolution; i += stepC)
                        if (open[j * resolution + i] >= needCells)
                        {
                            float x = WorldX(i), z = WorldZ(j);
                            cand.Add((StartScore(open[j * resolution + i], need, x, z) + rng.Range(0f, 300f), i, j));
                        }
                cand.Sort((a, b) => a.d.CompareTo(b.d));
                int tries = Math.Min(cand.Count, 300);
                for (int c = 0; c < tries; c++)
                {
                    float px = WorldX(cand[c].i), pz = WorldZ(cand[c].j);
                    float a0 = rng.Range(0f, 6.2831853f);
                    for (int t = 0; t < 24; t++)
                    {
                        float ang = a0 + t * 6.2831853f / 24f;
                        float ex = px + (float)Math.Cos(ang) * separation, ez = pz + (float)Math.Sin(ang) * separation;
                        if (!Inside(ex, ez, need)) continue;
                        if (OpenAt(open, ex, ez) < needCells) continue;
                        if (!DeepLine(px, pz, ex, ez, minDepth)) continue;
                        playerX = px; playerZ = pz; enemyX = ex; enemyZ = ez; startsFound = true;
                        return;
                    }
                }
            }
            playerX = 0f; playerZ = 0f; enemyX = separation; enemyZ = 0f; startsFound = false;
        }

        /// <summary>
        /// Where on this map a battle can start whose ships stand at the given offsets from the player (x, z pairs, m,
        /// in world directions): a player point near the center with water deeper than <paramref name="minDepth"/>
        /// for <paramref name="openRadius"/> m around the player and every other ship, and deep water on the line from
        /// the player to each. Relaxes the radius if nothing fits. Returns false (and the center) if nothing does.
        /// </summary>
        public bool FindSpot(float[] offsets, float openRadius, float minDepth, ulong seed, out float spotX, out float spotZ)
        {
            int n = resolution * resolution;
            var shallow = new bool[n];
            for (int k = 0; k < n; k++) shallow[k] = height[k] > -minDepth;
            var open = new float[n];
            DistanceField.Compute(shallow, resolution, open);
            var rng = new MapRandom(seed);
            int ships = offsets != null ? offsets.Length / 2 : 0;
            for (float need = openRadius; need >= openRadius * 0.4f; need *= 0.75f)
            {
                float needCells = need / cellSize;
                var cand = new List<(float d, int i, int j)>();
                int stepC = Math.Max(1, (int)(40f / cellSize));
                for (int j = 0; j < resolution; j += stepC)
                    for (int i = 0; i < resolution; i += stepC)
                        if (open[j * resolution + i] >= needCells)
                        {
                            float x = WorldX(i), z = WorldZ(j);
                            cand.Add((StartScore(open[j * resolution + i], need, x, z) + rng.Range(0f, 300f), i, j));
                        }
                cand.Sort((a, b) => a.d.CompareTo(b.d));
                foreach (var c in cand)
                {
                    float px = WorldX(c.i), pz = WorldZ(c.j);
                    bool ok = true;
                    for (int s = 0; s < ships && ok; s++)
                    {
                        float ex = px + offsets[2 * s], ez = pz + offsets[2 * s + 1];
                        ok = Inside(ex, ez, need) && OpenAt(open, ex, ez) >= needCells && DeepLine(px, pz, ex, ez, minDepth);
                    }
                    if (!ok) continue;
                    spotX = px; spotZ = pz;
                    return true;
                }
            }
            spotX = 0f; spotZ = 0f;
            return false;
        }

        /// <summary>Extra open water wanted beyond the required radius at a battle start, m (v6: near the islands).</summary>
        public const float StartNearIslands = 300f;

        /// <summary>
        /// Lower = better start (v6, user 2026-12-09: "from island to island it takes ages, they are scenery rather
        /// than gameplay"): open water just a little wider than needed — the nearest shallows (and islands) some
        /// 0.5–1 km away rather than the emptiest water on the map; a slight pull toward the center keeps it off the edges.
        /// </summary>
        float StartScore(float openCells, float need, float x, float z)
            => Math.Abs(openCells * cellSize - (need + startNear)) + 0.05f * (float)Math.Sqrt(x * x + z * z);

        bool Inside(float x, float z, float margin)
        {
            float half = size * 0.5f - margin;
            return Math.Abs(x) < half && Math.Abs(z) < half;
        }

        float OpenAt(float[] open, float x, float z)
        {
            int i = (int)Math.Round((x - origin) / cellSize), j = (int)Math.Round((z - origin) / cellSize);
            if (i < 0 || j < 0 || i >= resolution || j >= resolution) return 0f;
            return open[j * resolution + i];
        }

        bool DeepLine(float x0, float z0, float x1, float z1, float minDepth)
        {
            float len = (float)Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0));
            int steps = Math.Max(2, (int)(len / 15f));
            for (int s = 0; s <= steps; s++)
            {
                float t = s / (float)steps;
                if (Sample(x0 + (x1 - x0) * t, z0 + (z1 - z0) * t) > -minDepth) return false;
            }
            return true;
        }
    }
}
