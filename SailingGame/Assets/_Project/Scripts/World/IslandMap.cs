using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using SailingGame.MapGen;
using SailingGame.Ocean;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SailingGame.World
{
    /// <summary>
    /// The battle's islands (PLAN_MapGen.md, step 2). Every battle gets a new map from a seed (user decision
    /// 2026-12-09): <see cref="ArchipelagoGenerator"/> makes it on a worker thread while the previous battle is on, and
    /// <see cref="PrepareBattle"/> puts it in the world so that the player and every other ship of the new battle stand
    /// in open deep water (<see cref="MapData.FindSpot"/>). The ships are not moved: the map is placed around them.
    /// Land and sea floor are one Unity Terrain (the sea floor shows through the water); its surface layers come from
    /// the map's biomes. No TerrainCollider: ships don't use Unity contacts (ShipCollisions) and cannonballs test the
    /// height (<see cref="GroundAt"/>); grounding is step 4.
    /// </summary>
    [ExecuteAlways]
    public class IslandMap : MonoBehaviour
    {
        public static IslandMap Instance { get; private set; }

        [Header("Map")]
        [Tooltip("A new map for every battle (else the same map stays, placed anew around the ships)")]
        public bool newMapEachBattle = true;
        [Tooltip("Seed of the next map; 0 = random. After a map is made it shows that map's seed in lastSeed")]
        public int seed;
        [Tooltip("Seed of the map now in the world (to see it again: put it into seed)")]
        public int lastSeed;
        public MapGenSettings settings = new MapGenSettings();

        [Header("Battle start")]
        [Tooltip("Open water deeper than minDepth around each ship at the start, m")]
        public float openRadius = 220f;
        public float minDepth = 12f;

        [Header("Terrain")]
        [Tooltip("Universal Render Pipeline/Terrain/Lit (made by the scene builder)")]
        public Material terrainMaterial;
        [Tooltip("Surface layers made from the ComfyUI textures (scene builder, MECHANICS.md M19.6), in this order: sand, " +
                 "grass, forest canopy, karst limestone, mud, reef, basalt, sandstone. Empty = plain procedural colours")]
        public TerrainLayer[] layerAssets = new TerrainLayer[0];
        [Tooltip("Heightmap: 2^n + 1 samples across the whole map")]
        public int heightmapResolution = 1025;
        [Tooltip("Surface layer weights: texels across the whole map")]
        public int alphamapResolution = 1024;
        [Tooltip("Terrain LOD error in pixels: more = cheaper, coarser far away")]
        public float pixelError = 4f;
        [Tooltip("Sea-floor layers blend this many texels each way under water (soft sand → mud, no hard edge seen through the water)")]
        public int seabedBlur = 3;

        [Header("Water over the map (MECHANICS.md M19.5)")]
        [Tooltip("Waves are full height where the water is at least this deep, m; shallower they shrink toward the shore")]
        public float waveCalmDepth = 15f;
        [Tooltip("Wave height at the shoreline (and over land) as a share of the open sea's")]
        [Range(0f, 1f)] public float waveScaleAtShore = 0.3f;
        [Tooltip("Shallower than this the waves die out to nothing at the waterline, m: a wave trough no longer lays bare " +
                 "coral heads and banks just under the surface (user 2026-12-09)")]
        public float waveZeroDepth = 2.5f;

        /// <summary>The map now in the world (null before the first).</summary>
        public MapData Map { get; private set; }
        /// <summary>World position of the map's center (map coordinates + Offset = world).</summary>
        public Vector3 Offset { get; private set; }

        /// <summary>A new map was put in the world.</summary>
        public static event System.Action<IslandMap> Changed;

        Terrain terrain;
        TerrainData data;
        TerrainLayer[] layers;
        Task<Built> pending;
        int pendingSeed;
        /// <summary>The pre-battle window chose the next map: the next battle takes it even if newMapEachBattle is off.</summary>
        bool takeNext;

        /// <summary>Side of the minimap picture made with each map, pixels.</summary>
        public const int MinimapSize = 384;
        /// <summary>Side of the battle HUD's minimap picture (UI/BattleMinimap), pixels: ≈ 14 m a pixel on a 14 km map.</summary>
        public const int HudMinimapSize = 1024;

        /// <summary>The map now in the world as a picture for the battle HUD (north up, row 0 = south); null before the first map.</summary>
        public Texture2D HudMinimap => hudMinimapTex;
        Texture2D hudMinimapTex;

        /// <summary>What the worker thread prepares: the map and the arrays the Terrain takes.</summary>
        class Built
        {
            public MapData map;
            public float[,] heights;
            public float[,,] alpha;
            public float minH, maxH;
            public float seconds;
            public Color32[] minimap;
            public Color32[] hudMinimap;
            /// <summary>Water map for the sea shader, RGBA half per map vertex: ground height (m), distance to land (m),
            /// sea-floor brightness (0…1, blurred), 1.</summary>
            public ushort[] water;
            public IslandFlora.Data flora;
        }

        Texture2D waterTex;
        static readonly int WaterTexId = Shader.PropertyToID("_IslandMapTex");
        static readonly int WaterParamsId = Shader.PropertyToID("_IslandMapParams");
        static readonly int WaterParams2Id = Shader.PropertyToID("_IslandMapParams2");

        // Surface layers (visual; the gameplay type of each cell is map.biome). Rock comes in three kinds, one per island
        // (IslandFlora.RockKindMap): grey karst limestone, dark basalt, ochre sandstone (the user's references 2026-12-09)
        // Under water also pebbles and algae-grown rock (2026-12-09, the user: "more variety under the water: pebbles,
        // rocks"). 10 layers: the terrain is drawn in three passes of four (was two)
        const int LSand = 0, LGrass = 1, LForest = 2, LRock = 3, LMud = 4, LReef = 5, LBasalt = 6, LSandstone = 7,
                  LPebbles = 8, LSeaRock = 9, LayerCount = 10;
        static readonly int[] RockLayer = { LRock, LBasalt, LSandstone };
        static readonly int[] BiomeLayer =
        {
            LMud,    // Water (fallback)
            LReef,   // Reef
            LSand,   // Sand
            LGrass,  // Grass
            LForest, // Forest (trees come in step 5)
            LRock,   // Rock
            LRock,   // Cliff
            LSand,   // SeabedSand
            LMud,    // SeabedMud
            LSeaRock, // SeabedRock (rock under water is grown over with algae)
        };

        void OnEnable()
        {
            Instance = this;
            OceanFFT.WaveScaleAt = WaveScale;
            PushWater();
            if (Application.isPlaying) StartNext();
        }

        void OnDisable()
        {
            if (Instance == this) Instance = null;
            if (OceanFFT.WaveScaleAt == (System.Func<float, float, float>)WaveScale) OceanFFT.WaveScaleAt = null;
            Shader.SetGlobalVector(WaterParams2Id, Vector4.zero);
            if (!Application.isPlaying) DestroyTerrain();   // the edit-mode preview is never saved
        }

        void OnValidate() { if (isActiveAndEnabled) PushWater(); }

        // ------------------------------------------------------------------ battle

        /// <summary>
        /// A battle begins: the player stands at <paramref name="player"/>, the other ships (and the dummy) at
        /// <paramref name="others"/>. A new map (or the same one, see <see cref="newMapEachBattle"/>) is placed so
        /// that all of them are in open deep water.
        /// </summary>
        public void PrepareBattle(Vector3 player, IList<Vector3> others)
        {
            if (newMapEachBattle || Map == null || takeNext) Apply(TakeNext());
            takeNext = false;
            if (Map == null) return;

            var offsets = new float[(others?.Count ?? 0) * 2];
            for (int i = 0; others != null && i < others.Count; i++)
            {
                offsets[2 * i] = others[i].x - player.x;
                offsets[2 * i + 1] = others[i].z - player.z;
            }
            var t = Stopwatch.StartNew();
            bool found = Map.FindSpot(offsets, openRadius, minDepth, (ulong)(uint)lastSeed * 31UL + (ulong)Time.frameCount,
                                      out float sx, out float sz);
            if (found) Offset = new Vector3(player.x - sx, 0f, player.z - sz);
            else
            {
                // Nowhere fits (very rare): the islands go far away, the battle is in open sea
                Offset = new Vector3(player.x + Map.size * 2f, 0f, player.z);
                Debug.LogWarning($"[Map] seed {lastSeed}: no open water for this battle's ships; islands moved away");
            }
            PlaceTerrain();
            Debug.Log($"[Map] seed {lastSeed}: {Map.theme}, {Map.style}, {Map.islands.Count} islands; " +
                      $"start spot {(found ? "found" : "NOT found")} in {t.ElapsedMilliseconds} ms");
            Changed?.Invoke(this);
            if (newMapEachBattle) StartNext();
        }

        /// <summary>Ground height at a world point, m (negative under water); false where there is no map.</summary>
        public bool GroundAt(Vector3 world, out float ground)
        {
            ground = 0f;
            if (Map == null) return false;
            float x = world.x - Offset.x, z = world.z - Offset.z, half = Map.size * 0.5f;
            if (x < -half || x > half || z < -half || z > half) return false;
            ground = Map.Sample(x, z);
            return true;
        }

        /// <summary>Surface type at a world point (Biome.Water where there is no map).</summary>
        public Biome BiomeAt(Vector3 world)
        {
            if (Map == null || Map.biome == null) return Biome.Water;
            float fx = (world.x - Offset.x - Map.origin) / Map.cellSize, fz = (world.z - Offset.z - Map.origin) / Map.cellSize;
            int i = Mathf.RoundToInt(fx), j = Mathf.RoundToInt(fz);
            if (i < 0 || j < 0 || i >= Map.resolution || j >= Map.resolution) return Biome.Water;
            return (Biome)Map.biome[j * Map.resolution + i];
        }

        /// <summary>
        /// Share of the open sea's wave height at a world point (M19.5): 1 in water deeper than
        /// <see cref="waveCalmDepth"/>, down to <see cref="waveScaleAtShore"/> at the shoreline and over land. The sea
        /// shader does the same from the water map, so the ships float on the waves that are seen.
        /// </summary>
        public float WaveScale(float x, float z)
        {
            if (Map == null) return 1f;
            float mx = x - Offset.x, mz = z - Offset.z, half = Map.size * 0.5f;
            if (mx < -half || mx > half || mz < -half || mz > half) return 1f;
            float depth = -Map.Sample(mx, mz);
            return Mathf.Lerp(waveScaleAtShore, 1f, Mathf.Clamp01(depth / Mathf.Max(waveCalmDepth, 0.01f)))
                 * Mathf.Clamp01(depth / Mathf.Max(waveZeroDepth, 0.01f));
        }

        // ------------------------------------------------------------------ the next map (pre-battle window)

        /// <summary>Seed of the map made (or being made) for the next battle.</summary>
        public int NextSeed => pendingSeed;
        /// <summary>The next battle's map once the worker is done; null while it is being made.</summary>
        public MapData NextMap => pending != null && pending.Status == TaskStatus.RanToCompletion ? pending.Result.map : null;
        /// <summary>The next map's minimap (<see cref="MinimapSize"/>², row 0 = south); null while it is being made.</summary>
        public Color32[] NextMinimap => pending != null && pending.Status == TaskStatus.RanToCompletion ? pending.Result.minimap : null;
        /// <summary>Making the next map failed (the exception is logged when the battle takes it).</summary>
        public bool NextFailed => pending != null && pending.IsFaulted;

        /// <summary>Makes sure a next map is being made (Play only).</summary>
        public void EnsureNext()
        {
            if (Application.isPlaying && pending == null) StartNext();
        }

        /// <summary>The next battle's map from this seed (0 = a random one); the next battle takes it.</summary>
        public void SetNextSeed(int s)
        {
            if (!Application.isPlaying) return;
            seed = s;
            StartNext();   // a map still being made for the old seed is left to finish and dropped
            takeNext = true;
        }

        /// <summary>The next battle takes the map shown in the pre-battle window (even if newMapEachBattle is off).</summary>
        public void UseNext()
        {
            EnsureNext();
            takeNext = true;
        }

        // ------------------------------------------------------------------ making maps

        /// <summary>Starts making the next map on a worker thread.</summary>
        void StartNext()
        {
            pendingSeed = seed != 0 ? seed : Random.Range(1, int.MaxValue);
            seed = 0;   // a seed typed in the inspector is used once
            int s = pendingSeed, hr = heightmapResolution, ar = alphamapResolution;
            var st = settings;
            int blur = seabedBlur;
            var fl = Flora;
            IslandFlora.Settings? fs = fl != null ? fl.Capture() : (IslandFlora.Settings?)null;
            pending = Task.Run(() => Build(s, st, hr, ar, blur, fs));
        }

        Built TakeNext()
        {
            if (pending == null) StartNext();
            var t = Stopwatch.StartNew();
            Built b;
            try { b = pending.Result; }   // usually long done; on the first battle it may wait a moment
            catch (System.Exception e)
            {
                Debug.LogException(e);
                pending = null;
                return null;
            }
            pending = null;
            if (t.ElapsedMilliseconds > 50) Debug.Log($"[Map] waited {t.ElapsedMilliseconds} ms for the map");
            return b;
        }

        /// <summary>Worker thread: the map, then the Terrain's height and layer arrays.</summary>
        static Built Build(int seed, MapGenSettings s, int hr, int ar, int seabedBlur, IslandFlora.Settings? flora)
        {
            var t = Stopwatch.StartNew();
            var map = ArchipelagoGenerator.Generate(seed, s);
            var b = new Built { map = map };
            var rockKind = IslandFlora.RockKindMap(map);

            float minH = float.MaxValue, maxH = float.MinValue;
            foreach (var h in map.height) { if (h < minH) minH = h; if (h > maxH) maxH = h; }
            minH -= 1f; maxH += 1f;
            b.minH = minH; b.maxH = maxH;
            float span = maxH - minH, size = map.size;

            b.heights = new float[hr, hr];
            for (int z = 0; z < hr; z++)
            {
                float wz = map.origin + z * size / (hr - 1);
                for (int x = 0; x < hr; x++)
                    b.heights[z, x] = (map.Sample(map.origin + x * size / (hr - 1), wz) - minH) / span;
            }

            // layer weights: bilinear over the four nearest cells, each cell giving its weight to its biome's layer
            b.alpha = new float[ar, ar, LayerCount];
            int res = map.resolution;
            for (int z = 0; z < ar; z++)
            {
                float fz = ((z + 0.5f) / ar * size) / map.cellSize;
                int j = System.Math.Min((int)fz, res - 2);
                float tz = fz - j;
                for (int x = 0; x < ar; x++)
                {
                    float fx = ((x + 0.5f) / ar * size) / map.cellSize;
                    int i = System.Math.Min((int)fx, res - 2);
                    float tx = fx - i;
                    int k = j * res + i;
                    b.alpha[z, x, Layer(map.biome[k], rockKind[k])] += (1f - tx) * (1f - tz);
                    b.alpha[z, x, Layer(map.biome[k + 1], rockKind[k + 1])] += tx * (1f - tz);
                    b.alpha[z, x, Layer(map.biome[k + res], rockKind[k + res])] += (1f - tx) * tz;
                    b.alpha[z, x, Layer(map.biome[k + res + 1], rockKind[k + res + 1])] += tx * tz;
                }
            }
            SoftenSeabed(b.alpha, b.heights, b.minH, b.maxH - b.minH, seabedBlur);
            SeabedPatches(b.alpha, b.heights, b.minH, b.maxH - b.minH, map.origin, size, (ulong)seed);
            b.water = WaterMap(map);
            b.minimap = MapMinimap.Pixels(map, MinimapSize);
            b.hudMinimap = MapMinimap.Pixels(map, HudMinimapSize);
            if (flora.HasValue) b.flora = IslandFlora.Scatter(map, flora.Value, rockKind);
            AddCanopy(b.water, map, b.flora);
            b.seconds = (float)t.Elapsed.TotalSeconds;
            return b;
        }

        /// <summary>
        /// Under water the sea-floor layers blend over ~<paramref name="radius"/> texels each way (≈ 35 m at 6 m texels):
        /// a sharp sand → mud line read through the water as a hard edge between shallows and deep (2026-12-09, the user).
        /// Land texels and the first metre below the waterline keep their own weights (beaches stay crisp).
        /// </summary>
        static void SoftenSeabed(float[,,] alpha, float[,] heights, float minH, float span, int radius)
        {
            int ar = alpha.GetLength(0), layers = alpha.GetLength(2), hr = heights.GetLength(0);
            if (radius < 1) return;
            var a = new float[ar, ar, layers];
            var tmp = new float[ar, ar, layers];
            System.Array.Copy(alpha, a, alpha.Length);
            for (int pass = 0; pass < 2; pass++)
            {
                BlurAxis(a, tmp, radius, true);
                BlurAxis(tmp, a, radius, false);
            }
            for (int z = 0; z < ar; z++)
                for (int x = 0; x < ar; x++)
                {
                    float h = heights[z * (hr - 1) / ar, x * (hr - 1) / ar] * span + minH;
                    float t = Mathf.Clamp01((-h - 1f) / 3f);   // 0 above −1 m … 1 below −4 m
                    if (t <= 0f) continue;
                    float sum = 0f;
                    for (int l = 0; l < layers; l++) { alpha[z, x, l] = Mathf.Lerp(alpha[z, x, l], a[z, x, l], t); sum += alpha[z, x, l]; }
                    if (sum > 0f) for (int l = 0; l < layers; l++) alpha[z, x, l] /= sum;
                }
        }

        /// <summary>
        /// Dark patches on the shallow sea floor: seagrass and coral rubble (the "mud" layer's texture) in clumps
        /// 30–200 m across over the sand, from 1 m below the waterline down, as in the reference photos (2026-12-09,
        /// the user: "under the water along the shore there is nothing, it looks perfectly smooth and all the same").
        /// MECHANICS.md M19.6.
        /// </summary>
        static void SeabedPatches(float[,,] alpha, float[,] heights, float minH, float span, float origin, float size, ulong seed)
        {
            int ar = alpha.GetLength(0), layers = alpha.GetLength(2), hr = heights.GetLength(0);
            ulong sWarp = seed * 0x9E3779B97F4A7C15UL + 0x5EA1UL, sPatch = seed * 0xBF58476D1CE4E5B9UL + 0x5EA2UL,
                  sFine = seed * 0x94D049BB133111EBUL + 0x5EA3UL;
            for (int z = 0; z < ar; z++)
            {
                float wz = origin + (z + 0.5f) / ar * size;
                for (int x = 0; x < ar; x++)
                {
                    float h = heights[z * (hr - 1) / ar, x * (hr - 1) / ar] * span + minH;
                    float depth = -h;
                    if (depth < 1f) continue;
                    float wx = origin + (x + 0.5f) / ar * size;
                    // warped clumps with ragged edges; fewer right by the beach, more from ~4 m down
                    float qx = Noise2D.Fbm(sWarp, wx / 260f, wz / 260f, 2) * 90f;
                    float qz = Noise2D.Fbm(sWarp + 7UL, wx / 260f, wz / 260f, 2) * 90f;
                    float n = Noise2D.Fbm(sPatch, (wx + qx) / 150f, (wz + qz) / 150f, 4) + 0.35f * Noise2D.Fbm(sFine, wx / 28f, wz / 28f, 2);
                    float near = Mathf.Clamp01((depth - 1f) / 3f);
                    float amount = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((n + 0.05f - 0.25f * (1f - near)) / 0.22f)) * near * 0.9f;
                    if (amount <= 0f) continue;
                    for (int l = 0; l < layers; l++) alpha[z, x, l] *= 1f - amount;
                    alpha[z, x, LMud] += amount;
                }
            }
            // Pebbles and cobbles in the shallows, 0.3–9 m (thickest at 1–4 m), and outcrops of algae-grown rock in
            // the sand, 2–20 m: smaller clumps (≈ 20–90 m) of their own noise, so the sand, the seagrass, the pebbles
            // and the rock make a patchwork (2026-12-09, the user: "more variety under the water: pebbles, rocks")
            ulong sPeb = seed * 0xD6E8FEB86659FD93UL + 0x5EA4UL, sOut = seed * 0xA0761D6478BD642FUL + 0x5EA5UL;
            for (int z = 0; z < ar; z++)
            {
                float wz = origin + (z + 0.5f) / ar * size;
                for (int x = 0; x < ar; x++)
                {
                    float h = heights[z * (hr - 1) / ar, x * (hr - 1) / ar] * span + minH;
                    float depth = -h;
                    if (depth < 0.3f || depth > 20f) continue;
                    float wx = origin + (x + 0.5f) / ar * size;
                    float band = Mathf.Clamp01((depth - 0.3f) / 0.7f) * Mathf.Clamp01((9f - depth) / 5f);
                    float np = Noise2D.Fbm(sPeb, wx / 70f, wz / 70f, 3) + 0.3f * Noise2D.Fbm(sFine + 3UL, wx / 14f, wz / 14f, 2);
                    float peb = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((np - 0.12f) / 0.2f)) * band * 0.95f;
                    float bandR = Mathf.Clamp01((depth - 2f) / 2f);
                    float no = Noise2D.Fbm(sOut, wx / 45f, wz / 45f, 3) + 0.35f * Noise2D.Fbm(sFine + 5UL, wx / 9f, wz / 9f, 2);
                    float outc = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((no - 0.38f) / 0.14f)) * bandR * 0.95f;
                    if (peb > 0f)
                    {
                        for (int l = 0; l < layers; l++) alpha[z, x, l] *= 1f - peb;
                        alpha[z, x, LPebbles] += peb;
                    }
                    if (outc > 0f)
                    {
                        for (int l = 0; l < layers; l++) alpha[z, x, l] *= 1f - outc;
                        alpha[z, x, LSeaRock] += outc;
                    }
                }
            }
        }

        /// <summary>Box blur of every layer along one axis (z = rows when <paramref name="alongX"/> is false).</summary>
        static void BlurAxis(float[,,] src, float[,,] dst, int r, bool alongX)
        {
            int n = src.GetLength(0), layers = src.GetLength(2);
            float inv = 1f / (2 * r + 1);
            for (int line = 0; line < n; line++)
                for (int l = 0; l < layers; l++)
                {
                    float acc = 0f;
                    for (int k = -r; k <= r; k++) acc += alongX ? src[line, Mathf.Clamp(k, 0, n - 1), l] : src[Mathf.Clamp(k, 0, n - 1), line, l];
                    for (int p = 0; p < n; p++)
                    {
                        if (alongX) dst[line, p, l] = acc * inv; else dst[p, line, l] = acc * inv;
                        int add = Mathf.Min(n - 1, p + r + 1), sub = Mathf.Max(0, p - r);
                        acc += (alongX ? src[line, add, l] : src[add, line, l]) - (alongX ? src[line, sub, l] : src[sub, line, l]);
                    }
                }
        }

        /// <summary>Sea-floor brightness by biome: how much light the bottom sends back up through shallow water.</summary>
        static readonly float[] BottomBrightness =
        {
            0.45f, // Water
            0.8f,  // Reef
            1f,    // Sand
            0.5f, 0.5f, 0.5f, 0.5f,   // Grass, Forest, Rock, Cliff (land: under the terrain)
            1f,    // SeabedSand
            0.45f, // SeabedMud
            0.55f, // SeabedRock
        };

        /// <summary>
        /// The water map the sea shader reads (step 3): per map vertex the ground height, the distance to the nearest
        /// land (surf lines run along it) and the sea-floor brightness, blurred over ~35 m like the sea-floor layers.
        /// </summary>
        static ushort[] WaterMap(MapData map)
        {
            int res = map.resolution, n = res * res;
            var land = new bool[n];
            bool anyLand = false;
            for (int k = 0; k < n; k++) if (map.height[k] > 0f) { land[k] = true; anyLand = true; }
            var dist = new float[n];
            if (anyLand) DistanceField.Compute(land, res, dist, new int[n]);

            var bright = new float[n];
            for (int k = 0; k < n; k++) bright[k] = map.biome[k] < BottomBrightness.Length ? BottomBrightness[map.biome[k]] : 0.45f;
            var tmp = new float[n];
            for (int pass = 0; pass < 2; pass++) { BoxBlur(bright, tmp, res, 3, true); BoxBlur(tmp, bright, res, 3, false); }

            var px = new ushort[n * 4];
            for (int k = 0; k < n; k++)
            {
                px[4 * k] = FloatToHalf(map.height[k]);
                px[4 * k + 1] = FloatToHalf(anyLand ? System.Math.Min(dist[k] * map.cellSize, 2000f) : 2000f);
                px[4 * k + 2] = FloatToHalf(bright[k]);
                px[4 * k + 3] = FloatToHalf(map.height[k]);   // the canopy's top, AddCanopy
            }
            return px;
        }

        /// <summary>
        /// The water map's 4th channel: the top of what stands on the land (the ground, or the crowns of the plants on
        /// it), m. The sea's mirror walks it, so the woods show in the water and not only the bare hills (2026-12-09,
        /// the user: "our terrain is not reflected, the water shows the sky"). The tallest plant in each cell, then
        /// averaged with the cells round it, so that a lone palm does not stand as a wall but a wood does.
        /// </summary>
        static void AddCanopy(ushort[] water, MapData map, IslandFlora.Data flora)
        {
            int res = map.resolution, n = res * res;
            var tall = new float[n];   // m above the ground
            if (flora != null)
                foreach (var it in flora.items)
                {
                    float h = it.proto < IslandFlora.TreeBase ? FloraMeshes.PalmHeight
                            : it.proto < IslandFlora.BushBase ? FloraMeshes.TreeHeight
                            : it.proto < IslandFlora.RockBase ? FloraMeshes.BushHeight : 0.6f;
                    h *= it.scale;
                    int i = Mathf.Clamp(Mathf.RoundToInt((it.x - map.origin) / map.cellSize), 0, res - 1);
                    int j = Mathf.Clamp(Mathf.RoundToInt((it.z - map.origin) / map.cellSize), 0, res - 1);
                    int k = j * res + i;
                    float above = it.y + h - System.Math.Max(map.height[k], 0f);
                    if (above > tall[k]) tall[k] = above;
                }
            var tmp = new float[n];
            BoxBlur(tall, tmp, res, 1, true);
            BoxBlur(tmp, tall, res, 1, false);
            for (int k = 0; k < n; k++)
                water[4 * k + 3] = FloatToHalf(map.height[k] > 0f ? map.height[k] + tall[k] : map.height[k]);
        }

        static void BoxBlur(float[] src, float[] dst, int n, int r, bool alongX)
        {
            float inv = 1f / (2 * r + 1);
            for (int line = 0; line < n; line++)
            {
                float acc = 0f;
                for (int k = -r; k <= r; k++) acc += src[Idx(line, Mathf.Clamp(k, 0, n - 1))];
                for (int p = 0; p < n; p++)
                {
                    dst[Idx(line, p)] = acc * inv;
                    acc += src[Idx(line, Mathf.Min(n - 1, p + r + 1))] - src[Idx(line, Mathf.Max(0, p - r))];
                }
            }
            int Idx(int line, int p) => alongX ? line * n + p : p * n + line;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
        struct FloatBits
        {
            [System.Runtime.InteropServices.FieldOffset(0)] public float f;
            [System.Runtime.InteropServices.FieldOffset(0)] public uint u;
        }

        /// <summary>float → IEEE half on the worker thread (no Unity API there); tiny values become 0, huge ones the max.</summary>
        static ushort FloatToHalf(float f)
        {
            uint u = new FloatBits { f = f }.u;
            uint sign = (u >> 16) & 0x8000u;
            int exp = (int)((u >> 23) & 0xFF) - 127 + 15;
            if (exp <= 0) return (ushort)sign;
            if (exp >= 31) return (ushort)(sign | 0x7BFFu);
            uint h = (sign | ((uint)exp << 10)) + (((u & 0x7FFFFFu) + 0x1000u) >> 13);   // rounding may carry into the exponent
            return (ushort)System.Math.Min(h, sign | 0x7BFFu);
        }

        static int Layer(byte biome, byte rockKind)
        {
            int l = biome < BiomeLayer.Length ? BiomeLayer[biome] : LMud;
            return l == LRock ? RockLayer[rockKind < RockLayer.Length ? rockKind : 0] : l;
        }

        /// <summary>The trees, bushes and rocks (M19.6) on the same object; null = bare islands.</summary>
        IslandFlora Flora => flora != null ? flora : (flora = GetComponent<IslandFlora>());
        IslandFlora flora;

        // ------------------------------------------------------------------ terrain

        void Apply(Built b)
        {
            if (b == null) return;
            var t = Stopwatch.StartNew();
            Map = b.map;
            lastSeed = b.map.seed;
            if (layers == null) layers = UsableAssets() ? layerAssets : MakeLayers();
            if (data == null)
            {
                data = new TerrainData { name = "Islands" };
                if (!Application.isPlaying) data.hideFlags = HideFlags.DontSave;
            }
            data.heightmapResolution = heightmapResolution;
            data.size = new Vector3(Map.size, b.maxH - b.minH, Map.size);
            data.SetHeights(0, 0, b.heights);
            data.terrainLayers = layers;
            data.alphamapResolution = alphamapResolution;
            data.SetAlphamaps(0, 0, b.alpha);
            data.baseMapResolution = 1024;
            terrainBaseY = b.minH;

            if (terrain == null)
            {
                var go = new GameObject("Islands Terrain");
                if (!Application.isPlaying) go.hideFlags = HideFlags.DontSave;
                go.transform.SetParent(transform, false);
                terrain = go.AddComponent<Terrain>();
            }
            terrain.terrainData = data;
            if (terrainMaterial != null) terrain.materialTemplate = terrainMaterial;
            terrain.heightmapPixelError = pixelError;
            // Never the far 'basemap' shader: in the build the land beyond its distance (was 2500 m) was not drawn and the
            // trees on it hung in the air (user's screenshot 2026-12-09). The full shader everywhere, the LOD stays.
            terrain.basemapDistance = 100000f;
            // Not instanced: the instanced terrain takes its normals from a normal-map texture that came out flat in
            // the build — every slope was lit as level ground, the sunny and the shaded side of a hill the same colour,
            // and the flat shore glowed like haze (2026-12-09, the user; seen side by side with -captureNoInstancing).
            // The classic path has the mesh's own normals
            terrain.drawInstanced = false;
            terrain.drawTreesAndFoliage = false;
            terrain.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;

            int res = Map.resolution;
            if (waterTex == null || waterTex.width != res)
            {
                if (waterTex != null) DestroyImmediate(waterTex);
                waterTex = new Texture2D(res, res, TextureFormat.RGBAHalf, false, true)
                {
                    name = "Island Water Map", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontSave,
                };
            }
            waterTex.SetPixelData(b.water, 0);
            waterTex.Apply(false, false);

            if (b.hudMinimap != null)
            {
                if (hudMinimapTex == null)
                    hudMinimapTex = new Texture2D(HudMinimapSize, HudMinimapSize, TextureFormat.RGBA32, true)
                    {
                        name = "Battle Minimap", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear,
                        anisoLevel = 4, hideFlags = HideFlags.DontSave,
                    };
                hudMinimapTex.SetPixels32(b.hudMinimap);
                hudMinimapTex.Apply(true, false);
            }
            if (Flora != null) Flora.SetData(b.flora);
            Debug.Log($"[Map] seed {lastSeed} made in {b.seconds:F2} s (worker), terrain set in {t.ElapsedMilliseconds} ms" +
                      (b.flora != null ? $"; flora {b.flora.items.Length}: palms {b.flora.palms}, trees {b.flora.trees}, bushes {b.flora.bushes}, rocks {b.flora.rocks}" : ""));
        }

        float terrainBaseY;

        void PlaceTerrain()
        {
            if (terrain == null || Map == null) return;
            // Unity Terrain can't rotate: the map keeps its axes, only its position follows the battle
            terrain.transform.position = new Vector3(Offset.x + Map.origin, terrainBaseY, Offset.z + Map.origin);
            if (Flora != null) Flora.Place(Offset);
            PushWater();
        }

        /// <summary>The water map and where it lies, for the sea shader (OceanCommon.hlsl, OceanIsland*).</summary>
        void PushWater()
        {
            bool on = Map != null && waterTex != null;
            if (on)
            {
                Shader.SetGlobalTexture(WaterTexId, waterTex);
                Shader.SetGlobalVector(WaterParamsId, new Vector4(Offset.x + Map.origin, Offset.z + Map.origin, 1f / Map.cellSize, Map.resolution));
            }
            Shader.SetGlobalVector(WaterParams2Id, new Vector4(on ? 1f : 0f, Mathf.Max(waveCalmDepth, 0.01f), waveScaleAtShore, Mathf.Max(waveZeroDepth, 0.01f)));
        }

        void DestroyTerrain()
        {
            if (terrain != null) DestroyImmediate(terrain.gameObject);
            if (data != null) DestroyImmediate(data);
            if (waterTex != null) DestroyImmediate(waterTex);
            if (hudMinimapTex != null) DestroyImmediate(hudMinimapTex);
            terrain = null; data = null; waterTex = null; hudMinimapTex = null;
            Map = null;
            Shader.SetGlobalVector(WaterParams2Id, Vector4.zero);
        }

        bool UsableAssets()
        {
            if (layerAssets == null || layerAssets.Length != LayerCount) return false;
            foreach (var l in layerAssets) if (l == null) return false;
            return true;
        }

        /// <summary>Plain procedural layers when the ComfyUI ones are missing: a colour with soft noise.</summary>
        static TerrainLayer[] MakeLayers()
        {
            var colours = new Color[LayerCount];
            colours[LSand] = new Color(0.80f, 0.74f, 0.56f);
            colours[LGrass] = new Color(0.40f, 0.48f, 0.24f);
            colours[LForest] = new Color(0.16f, 0.27f, 0.12f);
            colours[LRock] = new Color(0.44f, 0.41f, 0.37f);
            colours[LMud] = new Color(0.32f, 0.29f, 0.21f);
            colours[LReef] = new Color(0.74f, 0.56f, 0.46f);
            colours[LBasalt] = new Color(0.22f, 0.21f, 0.2f);
            colours[LSandstone] = new Color(0.62f, 0.47f, 0.32f);
            colours[LPebbles] = new Color(0.52f, 0.48f, 0.40f);
            colours[LSeaRock] = new Color(0.27f, 0.27f, 0.22f);
            float[] tile = { 9f, 14f, 18f, 12f, 16f, 7f, 12f, 12f, 5f, 12f };
            float[] grain = { 0.08f, 0.14f, 0.16f, 0.2f, 0.12f, 0.22f, 0.2f, 0.2f, 0.25f, 0.22f };
            var result = new TerrainLayer[LayerCount];
            for (int l = 0; l < LayerCount; l++)
            {
                var tex = NoiseTexture(colours[l], grain[l], 1000 + l);
                result[l] = new TerrainLayer
                {
                    name = "Layer" + l,
                    diffuseTexture = tex,
                    tileSize = new Vector2(tile[l], tile[l]),
                    smoothness = l == LSand || l == LMud ? 0.15f : 0.05f,
                    smoothnessSource = TerrainLayerSmoothnessSource.Constant,   // not the albedo alpha (see IslandArtBuilder)
                    metallic = 0f,
                    hideFlags = HideFlags.DontSave,
                };
            }
            return result;
        }

        static Texture2D NoiseTexture(Color c, float grain, int seed)
        {
            const int N = 128;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.DontSave };
            var px = new Color32[N * N];
            ulong s = (ulong)seed;
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    // tileable: noise on a torus of 4 cells, plus fine grain
                    float n = 0.6f * Noise2D.Fbm(s, Mathf.Cos(x * 2f * Mathf.PI / N) * 1.3f + Mathf.Sin(y * 2f * Mathf.PI / N) * 0.7f,
                                                  Mathf.Sin(x * 2f * Mathf.PI / N) * 1.3f + Mathf.Cos(y * 2f * Mathf.PI / N) * 0.7f, 3)
                            + 0.4f * ((MapHash.Hash(s, (ulong)(y * N + x)) & 0xFFFF) / 65535f - 0.5f);
                    float m = 1f + grain * n * 2f;
                    px[y * N + x] = new Color(c.r * m, c.g * m, c.b * m, 0.1f);
                }
            tex.SetPixels32(px);
            tex.Apply(true, false);
            return tex;
        }

        // ------------------------------------------------------------------ inspector

        /// <summary>
        /// Inspector button: in Play — a new map around the player's ship (or the same seed if one is typed in);
        /// in edit mode — a preview map at this object's position (not saved with the scene).
        /// </summary>
        public void Regenerate(Vector3 around)
        {
            if (Application.isPlaying)
            {
                if (pending == null || seed != 0) StartNext();
                Apply(TakeNext());
                if (Map != null && Map.FindSpot(null, openRadius, minDepth, 1UL, out float sx, out float sz))
                    Offset = new Vector3(around.x - sx, 0f, around.z - sz);
                PlaceTerrain();
                Changed?.Invoke(this);
                StartNext();
                return;
            }
            int s = seed != 0 ? seed : Random.Range(1, int.MaxValue);
            Apply(Build(s, settings, heightmapResolution, alphamapResolution, seabedBlur, Flora != null ? Flora.Capture() : (IslandFlora.Settings?)null));
            Offset = new Vector3(around.x, 0f, around.z);
            PlaceTerrain();
        }
    }
}
