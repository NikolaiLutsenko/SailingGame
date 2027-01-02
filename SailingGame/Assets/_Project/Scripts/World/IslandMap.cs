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
    public partial class IslandMap : MonoBehaviour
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
        public float openRadius = 320f;   // 2026-12-11: 220 -> 320, the user: start ~100 m further from shore and shoal
        public float minDepth = 12f;

        [Header("Terrain")]
        [Tooltip("Universal Render Pipeline/Terrain/Lit (made by the scene builder)")]
        public Material terrainMaterial;
        [Tooltip("Surface layers made from the ComfyUI textures (scene builder, MECHANICS.md M19.6), in this order: sand, " +
                 "grass, forest canopy, karst limestone, mud, reef, basalt, sandstone. Empty = plain procedural colours")]
        public TerrainLayer[] layerAssets = new TerrainLayer[0];
        public GameObject quayPreviewModel;
        public GameObject stoneQuaySegment, timberPierSegment, harborFittings;
        public GameObject harborTimberBay, harborBoathouse, harborBarrels, harborCrate;
        [Tooltip("Our one-pass terrain shader's material (SailingGame/IslandTerrain, made by IslandArtBuilder; PLAN_TerrainAAA.md " +
                 "step 1). Empty or without its texture arrays = URP Terrain/Lit (terrainMaterial). -terrainLegacy forces the old one")]
        public Material customTerrainMaterial;
        [Tooltip("Height blend depth of the custom shader: smaller = sharper borders where one layer's stones stand above another's")]
        [Range(0.02f, 1f)] public float heightBlendDepth = 0.3f;
        [Tooltip("Custom shader: the layer borders are warped by noise this far, m — over 45 m and over 11 m (ragged, not smooth contours)")]
        public Vector2 borderWarp = new Vector2(16f, 5f);
        [Tooltip("Heightmap: 2^n + 1 samples across the whole map")]
        public int heightmapResolution = 4097;   // M19.17: was 2049 (5.5 m a sample) — 2.7 m, so the rock's ledges and plates fit
        [Tooltip("Surface layer weights: texels across the whole map")]
        public int alphamapResolution = 1024;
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
        LandGround land;
        /// <summary>The islands' ground, whatever draws it; null with none.</summary>
        internal LandGround Land => Map != null && Map.ice == null ? land : null;

        /// <summary>#336, for the check panel: the mesh's error instead of the player's setting, % of the screen's height; 0: none.</summary>
        internal static float MeshErrorTry;
        int meshErrorHeight;

        RockSkin.Shown rockSkin;   // #371
        internal RockSkin.Shown ReflectionRocks => rockSkin;
        public bool RockReady => rockSkin != null && rockSkin.Ready;

        /// <summary>#371: the rocks of a map, or of the career's next window.</summary>
        /// <param name="covered"><see cref="RockSkin.Covered"/>, if the worker has made it</param>
        void WearRocks(Built b, byte[] covered)
        {
            if (rockCover != null) Destroy(rockCover);
            rockCover = null;
            if (b.rocks == null || SailingGame.Core.Looks.Off || !Application.isPlaying) { rockSkin?.Free(); rockSkin = null; return; }
            var map = b.map;
            if (rockSkin == null) rockSkin = new RockSkin.Shown(map, b.rocks); else rockSkin.Wear(map, b.rocks);
            covered ??= RockSkin.Covered(map);
            if (covered == null) return;
            rockCover = new Texture2D(map.resolution, map.resolution, TextureFormat.R8, false, true) { name = "Ground under the rocks", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            rockCover.SetPixelData(covered, 0);
            rockCover.Apply(false, true);
        }
        Texture2D rockCover;
        /// <summary>How far down the ground under the rocks is drawn, m (looks only: ships and balls meet the ground as it was).</summary>
        const float GroundUnderRock = 10f;
        static readonly int RockCoverId = Shader.PropertyToID("_RockCover"), RockUnderId = Shader.PropertyToID("_RockUnder");

        void PushRockCover()
        {
            bool on = rockCover != null && rockSkin != null && rockSkin.Drawn;
            Shader.SetGlobalTexture(RockCoverId, on ? rockCover : Texture2D.blackTexture);
            Shader.SetGlobalVector(RockUnderId, on ? new Vector4(1f / Map.cellSize, 1f / Map.resolution, GroundUnderRock, 0f) : Vector4.zero);
        }

        void Update()
        {
            if (Map != null && Map.ice == null && (voyage != null && land != null || terrain != null && terrain.gameObject.activeInHierarchy)) rockSkin?.Draw(Offset, voyage != null ? gameObject.layer : terrain.gameObject.layer, Flora);
            PushRockCover();
            if (Screen.height != meshErrorHeight) ApplyPixelError();   // the error is a share of the screen
            ThinSpots();
            Sail();
        }

        int spotsDrawn;                 // IslandFlora.TreesDrawn the crowns' spots are made for
        Task<byte[]> spotsTask;
        MapData spotsMap;
        int spotsAsked;

        /// <summary>#351: the player chose another density of the trees: the spots under them are made anew on a worker.</summary>
        void ThinSpots()
        {
            if (spotsTask != null)
            {
                if (!spotsTask.IsCompleted) return;
                if (spotsTask.IsFaulted) Debug.LogException(spotsTask.Exception);
                else if (spotsMap == Map && skin != null && spotsTask.Result != null) skin.PutSpots(spotsTask.Result);
                else if (spotsMap == Map && spotTex != null && spotsTask.Result != null)
                {
                    spotTex.SetPixelData(spotsTask.Result, 0);
                    spotTex.Apply(true, false);
                }
                if (spotsMap == Map) spotsDrawn = spotsAsked;   // a failed one too: not again every frame
                spotsTask = null; spotsMap = null;
            }
            int drawn = IslandFlora.TreesDrawn;
            if (drawn == spotsDrawn || (spotTex == null && skin == null) || Map == null || Flora == null || Flora.Current == null) return;
            var map = Map; var flora = Flora.Current;
            spotsMap = map; spotsAsked = drawn;
            spotsTask = Task.Run(() => CrownSpots(map, flora, drawn));
        }

        /// <summary>The terrain's LOD error by the player's islands detail (M11.7, #86).</summary>
        public void ApplyPixelError()
        {
            meshErrorHeight = Screen.height;
            float error = Screen.height * (MeshErrorTry > 0f ? MeshErrorTry * 0.01f : Core.GameSettings.IslandDetail * 0.001f);
            LandCells.PixelError = error;
            if (terrain != null) terrain.heightmapPixelError = error;
        }
        TerrainData data;
        TerrainLayer[] layers;
        Task<Built> pending;
        int pendingSeed;
        BuildProgress pendingProgress;

        /// <summary>How far the worker is with a map (the pre-battle window's progress bar, M19.16): the stage's name and
        /// 0…1. The shares are the stages' measured times on seed 404 (8.8 s) (Built.stages in the log).</summary>
        sealed class BuildProgress
        {
            public volatile float value;
            public volatile string stage = "Острови й рельєф";
            readonly Stopwatch sw = Stopwatch.StartNew();
            long last;
            readonly System.Text.StringBuilder times = new System.Text.StringBuilder();
            public void Step(string next, float at)
            {
                long now = sw.ElapsedMilliseconds;
                times.Append(stage).Append(' ').Append(now - last).Append(" ms; ");
                last = now;
                stage = next; value = at;
            }
            public string Times => times.ToString();
        }
        /// <summary>The pre-battle window chose the next map: the next battle takes it even if newMapEachBattle is off.</summary>
        bool takeNext;

        /// <summary>Side of the minimap picture made with each map, pixels.</summary>
        public const int MinimapSize = 384;
        /// <summary>Side of the battle HUD's minimap picture (UI/BattleMinimap), pixels: ≈ 14 m a pixel on a 14 km map.</summary>
        public const int HudMinimapSize = 1024;

        /// <summary>The map now in the world as a picture for the battle HUD (north up, row 0 = south); null before the first map.</summary>
        public Texture HudMinimap => skin != null ? skin.chart : hudMinimapTex;
        Texture2D hudMinimapTex;

        /// <summary>What the worker thread prepares: the map and the arrays the Terrain takes.</summary>
        class Built
        {
            public MapData map;
            public HarborDistrict[] harbors;
            public float[,] heights;
            /// <summary>M6.13: the bots' sea chart — the shallowest ground (m) in each navRes² cell of navCell m, from the full heightmap.</summary>
            public float[] nav;
            public ushort[] fine;   // the arena (M20.8): the Terrain's heights as it keeps them, 0…32766, with no Terrain
            public int fineRes;
            public int navRes;
            public float navCell;
            public float[,,] alpha;
            public float minH, maxH;
            public float seconds;
            public string stages = "";   // each stage's time (BuildProgress), for the log
            public string subTimes = "";  // finer: each pass of the generator and of Build, ms (MapGenTimes)
            public int needles;   // v18 (#76): samples of the rock detail cut down (TerrainDetail.Despike)
            public Color32[] minimap;
            public Color32[] hudMinimap;
            /// <summary>Water map for the sea shader, RGBA half per map vertex: ground height (m), distance to land (m),
            /// sea-floor brightness (0…1, blurred), 1.</summary>
            public ushort[] water;
            /// <summary>Texels per side of <see cref="water"/> (the heightmap's: ≈ 6.8 m a texel).</summary>
            public int waterRes;
            /// <summary>Ambient occlusion of the land (hollows, valleys), <see cref="aoRes"/>² bytes; IslandTerrain.shader.</summary>
            public byte[] ao;
            public int aoRes;
            public byte[] spots;   // #333: a spot at every tree's crown (CrownSpots)
            public int spotsDrawn;
            /// <summary>M19.18: the land's normals from the full heightmap, RG8 (x, z; 0.5 = level), <see cref="nrmRes"/>²,
            /// one per heightmap cell; IslandTerrain.shader lights by these, not by the LOD mesh's vertex normals.</summary>
            public byte[] nrm;
            public int nrmRes;
            /// <summary>How open to the sea each map cell is (0 a closed lagoon … 255 open sea), res²; the sea shader's surf.</summary>
            public byte[] exposure;
            public IslandFlora.Data flora;
            /// <summary>#371: the rock's two simple skins of the whole map; the fine one is made near the camera (<see cref="RockSkin"/>).</summary>
            public Rock[] rocks;
            /// <summary>Layer weights for the custom shader: <see cref="ControlSlices"/> RGBA8 slices of ar², 4 layers each.</summary>
            public byte[] control;
            /// <summary>The north (M21.2): the icebergs for the sea's mirror, RG half per texel: top of the ice above the sea (m;
            /// −10 where none), distance to the nearest berg (m). <see cref="IceMirror"/>; null in the arena.</summary>
            public ushort[] iceMirror;
            public int iceMirrorRes;
            /// <summary>The highest tops of the sea's mirror map (#294), every mip after the one before; <see cref="MirrorPyramid"/>.</summary>
            public ushort[] mirrorMax;
        }

        Texture2D waterTex;
        int waterRes;
        Texture2D iceMirrorTex;
        Texture2D mirrorMaxTex;   // #294: of whichever map the battle has, the islands' or the ice's
        static readonly int MirrorMaxTexId = Shader.PropertyToID("_MirrorMaxTex");
        static readonly int MirrorMaxInfoId = Shader.PropertyToID("_MirrorMaxInfo");
        int iceMirrorRes;
        Texture2D aoTex, spotTex;
        Texture2D nrmTex;   // M19.18: the land's normals (Built.nrm)
        Texture2D exposureTex, harborSurfTex;
        static readonly int WaterTexId = Shader.PropertyToID("_IslandMapTex");
        static readonly int WaterParamsId = Shader.PropertyToID("_IslandMapParams");
        static readonly int WaterParams2Id = Shader.PropertyToID("_IslandMapParams2");
        // What the sea mirrors besides the sky (Ocean.shader): the islands' water map or the icebergs' (OceanCommon.hlsl)
        static readonly int MirrorTexId = Shader.PropertyToID("_MirrorMapTex");
        static readonly int MirrorParamsId = Shader.PropertyToID("_MirrorMapParams");
        static readonly int MirrorInfoId = Shader.PropertyToID("_MirrorMapInfo");

        // Surface layers (visual; the gameplay type of each cell is map.biome). Rock comes in three kinds, one per island
        // (IslandFlora.RockKindMap): grey karst limestone, dark basalt, ochre sandstone (the user's references 2026-12-09)
        // Under water also pebbles and algae-grown rock (2026-12-09, the user: "more variety under the water: pebbles,
        // rocks"). 10 layers: the terrain is drawn in three passes of four (was two)
        // 2026-12-09 (night, the user: "different sand textures and options"): five beach layers — black volcanic
        // sand (basalt islands), golden sand (sandstone islands), shingle on exposed headlands, the wet band at the
        // waterline, beachrock slabs (PLAN_TerrainAAA.md section 6, MECHANICS.md M19.6 "Beaches")
        const int LSand = 0, LGrass = 1, LForest = 2, LRock = 3, LMud = 4, LReef = 5, LBasalt = 6, LSandstone = 7,
                  LPebbles = 8, LSeaRock = 9, LSandBlack = 10, LSandGolden = 11, LShingle = 12, LSandWet = 13,
                  LBeachrock = 14, LLitter = 15, LayerCount = 16;
        static readonly int[] RockLayer = { LRock, LBasalt, LSandstone };

        /// <summary>M19.21 (2026-12-10, the user: "more textures for the mountains and rocks, not all the same"): a
        /// second look of each rock, mixed in patches with the first (IslandLayerAlt.hlsl: a slow noise ≈ 230 m decides
        /// how much of it a place takes, the anti-tiling cells pick base or second texture). Slices after the 16
        /// layers in the texture arrays (Editor/IslandArtBuilder); tint — the colour multiplier in place of the base's
        /// (85 % toward the base's mean colour in linear light, the second texture keeps a little of its own).</summary>
        /// M19.23 (later the same day, the user: "more options for the rocks and the grass"): a layer may have several
        /// (consecutive entries); the first is taken more often (60 % of two) — the limestone the user liked most.
        public static readonly (int layer, string tex, Vector3 tint)[] LayerAlts =
        {
            // the rocks had five more: the rocks are meshes of their own now (RockSkin), the ground's rock is seen only at their feet (#379)
            (LGrass, "Ground_Grass2", new Vector3(1.14f, 0.987f, 0.321f)),
            (LGrass, "Ground_Grass3", new Vector3(1.23f, 1.074f, 0.387f)),
        };
        public const int BaseLayerCount = LayerCount;
        /// <summary>The slices <see cref="LayerAlts"/> lie in, by twos (RockAltSlice): of the shingle and the beach rock, which are laid nowhere (M19.11).</summary>
        public static readonly int[] AltSlices = { LShingle, LBeachrock };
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
            SceneZero.Moved += Carry;
            Instance = this;
            OceanFFT.WaveScaleAt = WaveScale;
            SailingGame.Ocean.SeaTune.ZonesChanged += RebakeZones;
            PushWater();
            if (Application.isPlaying && !HoldFirstMap && !SeededOnly && SailingGame.Core.GameSettings.PrepareNextMap) StartNext();
        }

        void OnDisable()
        {
            SceneZero.Moved -= Carry;
            if (Instance == this) Instance = null;
            if (OceanFFT.WaveScaleAt == (System.Func<float, float, Vector2>)WaveScale) { OceanFFT.WaveScaleAt = null; OceanFFT.WaveScaleTop = 1f; }
            SailingGame.Ocean.SeaTune.ZonesChanged -= RebakeZones;
            Shader.SetGlobalVector(WaterParams2Id, Vector4.zero);
            Shader.SetGlobalVector(MirrorInfoId, Vector4.zero);
            if (!Application.isPlaying) DestroyTerrain();   // the edit-mode preview is never saved
        }

        void OnValidate() { if (isActiveAndEnabled) PushWater(); }

        void OnDestroy()
        {
            if (!Application.isPlaying) return;
            StopSailing();
            Destroy(data);
            Destroy(waterTex);
            Destroy(iceMirrorTex);
            Destroy(mirrorMaxTex);
            Destroy(aoTex);
            Destroy(spotTex);
            Destroy(nrmTex);
            Destroy(exposureTex);
            ClearHarborSurf();
            Destroy(hudMinimapTex);
            Destroy(controlTex);
            Destroy(customInstance);
            if (layers != null && layers != layerAssets)
                foreach (var layer in layers)
                {
                    Destroy(layer.diffuseTexture);
                    Destroy(layer);
                }
        }

        // ------------------------------------------------------------------ battle

        /// <summary>
        /// A battle begins: the player stands at <paramref name="player"/>, the other ships (and the dummy) at
        /// <paramref name="others"/>. A new map (or the same one, see <see cref="newMapEachBattle"/>) is placed so
        /// that all of them are in open deep water.
        /// </summary>
        /// <summary>The arena's map seed (M20.10): where on the map the battle is drawn from this; 0 = from the frame count</summary>
        [System.NonSerialized] public ulong spotSeed;
        /// <summary>The last battle found open water for its ships (false: the islands were moved away, open sea).</summary>
        public bool LastSpotFound { get; private set; } = true;

        public bool PrepareBattle(Vector3 player, IList<Vector3> others, bool allowFallback = true)
        {
            OpenSea = nextOpen;
            if (nextOpen)
            {
                LastSpotFound = true;
                Map = null;
                Offset = Vector3.zero;
                lastSeed = 0;
                if (terrain != null) terrain.gameObject.SetActive(false);
                if (Flora != null) Flora.SetData(null);
                PushWater();
                Debug.Log("[Map] open sea: no islands in this battle");
                Changed?.Invoke(this);
                return true;
            }
            if (newMapEachBattle || Map == null || takeNext) Apply(TakeNext());
            takeNext = false;
            if (Map == null) return allowFallback;

            var offsets = new float[(others?.Count ?? 0) * 2];
            for (int i = 0; others != null && i < others.Count; i++)
            {
                offsets[2 * i] = others[i].x - player.x;
                offsets[2 * i + 1] = others[i].z - player.z;
            }
            var t = Stopwatch.StartNew();
            bool found = Spots.FindSpot(offsets, openRadius, minDepth, spotSeed != 0 ? spotSeed : (ulong)(uint)lastSeed * 31UL + (ulong)Time.frameCount,
                                      out float sx, out float sz);
            LastSpotFound = found;
            if (found) Offset = new Vector3(player.x - sx, 0f, player.z - sz);
            else
            {
                if (!allowFallback)
                {
                    Debug.LogWarning($"[Map] seed {lastSeed}: no safe start for all the requested ships");
                    return false;
                }
                // Nowhere fits (very rare): the islands go far away, the battle is in open sea
                Offset = new Vector3(player.x + Map.size * 2f, 0f, player.z);
                Debug.LogWarning($"[Map] seed {lastSeed}: no open water for this battle's ships; islands moved away");
            }
            PlaceTerrain();
            Debug.Log($"[Map] seed {lastSeed}: {Map.theme}, {(Map.ice != null ? $"{Map.ice.iceShare:P0} ice, {Map.ice.bergs.Count} icebergs, {Map.ice.floes.Count} large floes, {Map.ice.passages} passages ({Map.ice.blocked} choked)" : $"{Map.style}, {Map.islands.Count} islands")}; " +
                      $"start spot {(found ? "found" : "NOT found")} in {t.ElapsedMilliseconds} ms");
            Changed?.Invoke(this);
            if (newMapEachBattle && SailingGame.Core.GameSettings.PrepareNextMap)   // off: the new battle window begins it (issue 108)
            {
                if (SeededOnly || SailingGame.Core.Looks.Off) StartNext();   // the arena: at once, its next battle waits for it
                else StartCoroutine(StartNextLater());
            }
            return true;
        }

        /// <summary>A replay (M11.11): the map laid exactly where it was in the recorded battle.</summary>
        public void PlaceAt(Vector3 offset)
        {
            if (Map == null || (offset - Offset).sqrMagnitude < 0.01f) return;
            Offset = offset;
            PlaceTerrain();
            Changed?.Invoke(this);
        }

        /// <summary>Where a battle may start: the map, or on the northern one its icebergs and thick floes (M21.1).</summary>
        MapData Spots => Map.ice != null ? Map.ice.starts : Map;

        float[] nav;
        int navRes;
        float navCell;

        /// <summary>
        /// The bots' sea chart (MECHANICS.md M6.13): the heightmap (≈ 2.5 m) in cells of ≈ 10 m (navTarget), each holding the
        /// shallowest ground in it, its edges included — a strip of shoal a few metres wide is not lost, as it is between
        /// the 16 m map's points. Built on the worker thread with the map.
        /// </summary>
        static void NavChart(Built b, float[,] heights, float minH, float span, float size)
        {
            const float navTarget = 10f;
            int hr = heights.GetLength(0);
            float spacing = size / (hr - 1);
            int step = System.Math.Max(1, (int)System.Math.Round(navTarget / spacing));
            int n = (hr - 1) / step;
            var nav = new float[n * n];
            System.Threading.Tasks.Parallel.For(0, n, SailingGame.MapGen.MapThreads.Options, j =>
            {
                for (int i = 0; i < n; i++)
                {
                    float top = 0f;
                    for (int z = j * step; z <= System.Math.Min(hr - 1, (j + 1) * step); z++)
                        for (int x = i * step; x <= System.Math.Min(hr - 1, (i + 1) * step); x++)
                            if (heights[z, x] > top) top = heights[z, x];
                    nav[j * n + i] = top * span + minH;
                }
            });
            b.nav = nav; b.navRes = n; b.navCell = step * spacing;
        }

        /// <summary>
        /// Only what the battle's rules read (the arena, MECHANICS.md M20.8): the 16 m map and the bots' sea chart. No
        /// Terrain, no textures, no minimaps — nothing of that is in a ship's, a ball's or a bot's reckoning.
        /// </summary>
        public static bool LogicOnly;
        /// <summary>-noEco: no sub-biomes at all (M19.29) — no moisture, so the ground, the trees and the minimap are as
        /// before it; to compare looks and frame time.</summary>
        static readonly bool noEco = MapMoisture.Off = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-noEco") >= 0;

        /// <summary>
        /// The same chart as <see cref="NavChart"/> (the same numbers: the same heights, clamped and scaled the same way),
        /// without keeping the 4097² heightmap: each band of cells works out its own few rows of heights and drops them.
        /// </summary>
        static void NavChartOnly(Built b, TerrainDetail detail, MapData map, int hr, float minH, float span)
        {
            const float navTarget = 10f;
            float size = map.size;
            float spacing = size / (hr - 1);
            int step = System.Math.Max(1, (int)System.Math.Round(navTarget / spacing));
            int n = (hr - 1) / step;
            var nav = new float[n * n];
            var fine = b.fine = new ushort[hr * hr];
            b.fineRes = hr;
            System.Threading.Tasks.Parallel.For(0, n, SailingGame.MapGen.MapThreads.Options, () => new float[(step + 1) * hr], (j, loop, rows) =>
            {
                int z0 = j * step, z1 = System.Math.Min(hr - 1, (j + 1) * step);
                for (int z = z0; z <= z1; z++)
                {
                    float wz = map.origin + z * size / (hr - 1);
                    int o = (z - z0) * hr;
                    for (int x = 0; x < hr; x++)
                    {
                        float v = rows[o + x] = System.Math.Max(0f, System.Math.Min(1f, (detail.Height(map.origin + x * size / (hr - 1), wz) - minH) / span));
                        fine[z * hr + x] = Pack(v);   // a band's last row is the next one's first: the same number written twice
                    }
                }
                for (int i = 0; i < n; i++)
                {
                    float top = 0f;
                    int x1 = System.Math.Min(hr - 1, (i + 1) * step);
                    for (int z = z0; z <= z1; z++)
                    {
                        int o = (z - z0) * hr;
                        for (int x = i * step; x <= x1; x++)
                            if (rows[o + x] > top) top = rows[o + x];
                    }
                    nav[j * n + i] = top * span + minH;
                }
                return rows;
            }, rows => { });
            // rows past the last whole band of chart cells (none with 4097 and 10 m cells)
            for (int z = n * step + 1; z < hr; z++)
            {
                float wz = map.origin + z * size / (hr - 1);
                for (int x = 0; x < hr; x++)
                    fine[z * hr + x] = Pack(System.Math.Max(0f, System.Math.Min(1f, (detail.Height(map.origin + x * size / (hr - 1), wz) - minH) / span)));
            }
            b.nav = nav; b.navRes = n; b.navCell = step * spacing;
        }

        // ------------------------------------------------------------------ the ground without a Terrain (the arena, M20.8)

        /// <summary>Unity's Terrain keeps a height as 0…32766; the arena's grid keeps the same number, so both give the same ground.</summary>
        internal const float FineMax = 32766f;
        static ushort Pack(float height01) => (ushort)(int)(height01 * FineMax + 0.5f);

        ushort[] fine;
        int fineRes;
        float fineBase, fineSpan;

        /// <summary>-arenaMapCheck: the Terrain is made as in the game and the grid is kept beside it, to compare the two.</summary>
        public static bool KeepFine;

        static float FineAt(ushort[] fine, int res, float span, int x, int z)
        {
            int r = res - 1;
            return fine[(z < 0 ? 0 : z > r ? r : z) * res + (x < 0 ? 0 : x > r ? r : x)] * (span / FineMax);
        }

        /// <summary>The ground's normal at a grid point: the Sobel filter over its eight neighbours, as Unity's Terrain works its own out.</summary>
        static Vector3 FineNormal(ushort[] fine, int res, float span, int x, int z, float cell)
        {
            float At(int i, int j) => FineAt(fine, res, span, i, j);
            float dz = -At(x - 1, z - 1) - 2f * At(x, z - 1) - At(x + 1, z - 1) + At(x - 1, z + 1) + 2f * At(x, z + 1) + At(x + 1, z + 1);
            float dx = -At(x - 1, z - 1) - 2f * At(x - 1, z) - At(x - 1, z + 1) + At(x + 1, z - 1) + 2f * At(x + 1, z) + At(x + 1, z + 1);
            return new Vector3(-dx / cell, 8f, -dz / cell).normalized;
        }

        /// <summary>
        /// What Terrain.SampleHeight and TerrainData.GetInterpolatedNormal give, from the grid of heights alone: the
        /// height over the cell's two triangles (split along its x = z diagonal), the normal blended from its four corners.
        /// </summary>
        bool FineSurface(Vector3 world, out float y, out Vector3 normal)
        {
            y = 0f; normal = Vector3.up;
            float size = Map.size;
            float u = (world.x - Offset.x - Map.origin) / size, v = (world.z - Offset.z - Map.origin) / size;
            if (u < 0f || v < 0f || u > 1f || v > 1f) return false;
            FineSurface(fine, fineRes, size, fineSpan, u, v, out y, out normal);
            y += fineBase;
            return true;
        }

        /// <param name="u">0…1 across the grid; the height comes over its lowest</param>
        internal static void FineSurface(ushort[] fine, int res, float size, float span, float u, float v, out float y, out Vector3 normal)
        {
            int r = res - 1;
            float fx = u * r, fz = v * r;
            int x = Mathf.Min((int)fx, r - 1), z = Mathf.Min((int)fz, r - 1);
            float tx = fx - x, tz = fz - z;
            float h00 = FineAt(fine, res, span, x, z), h11 = FineAt(fine, res, span, x + 1, z + 1);
            if (tx > tz) { float h10 = FineAt(fine, res, span, x + 1, z); y = h00 + (h10 - h00) * tx + (h11 - h10) * tz; }
            else { float h01 = FineAt(fine, res, span, x, z + 1); y = h00 + (h11 - h01) * tx + (h01 - h00) * tz; }
            float cell = size / r;
            Vector3 n0 = Vector3.Lerp(FineNormal(fine, res, span, x, z, cell), FineNormal(fine, res, span, x + 1, z, cell), tx);
            Vector3 n1 = Vector3.Lerp(FineNormal(fine, res, span, x, z + 1, cell), FineNormal(fine, res, span, x + 1, z + 1, cell), tx);
            normal = Vector3.Lerp(n0, n1, tz).normalized;
        }

        /// <summary>-arenaMapCheck: the grid's ground against the Terrain's own at random points near the shores (both made from one map).</summary>
        public string CheckFine(int points)
        {
            if (fine == null || terrain == null || terrain.terrainData == null || Map == null) return "no grid or no Terrain to compare";
            var rnd = new System.Random(lastSeed);
            var td = terrain.terrainData;
            Vector3 tp = terrain.transform.position;
            float worstH = 0f, worstN = 0f, sumH = 0f, sumN = 0f;
            int done = 0, shore = 0;
            for (int i = 0; i < points * 40 && done < points; i++)
            {
                var w = new Vector3(tp.x + (float)rnd.NextDouble() * td.size.x, 0f, tp.z + (float)rnd.NextDouble() * td.size.z);
                float ty = terrain.SampleHeight(w) + tp.y;
                if (ty < -12f || ty > 6f) continue;   // where a hull can touch: from the deepest keel to a low shore
                Vector3 tn = td.GetInterpolatedNormal((w.x - tp.x) / td.size.x, (w.z - tp.z) / td.size.z);
                if (!FineSurface(w, out float gy, out Vector3 gn)) continue;
                float dh = Mathf.Abs(gy - ty), dn = Vector3.Angle(gn, tn);
                worstH = Mathf.Max(worstH, dh); worstN = Mathf.Max(worstN, dn); sumH += dh; sumN += dn;
                done++;
                if (Mathf.Abs(ty) < 1f) shore++;
            }
            return $"{done} points between 12 m under water and 6 m above ({shore} at the waterline): height differs by {sumH / Mathf.Max(done, 1) * 100f:F3} cm on average, " +
                   $"{worstH * 100f:F3} cm at most; the normal by {sumN / Mathf.Max(done, 1):F4}° on average, {worstN:F4}° at most";
        }

        /// <summary>Cell size of the bots' sea chart, m (0 when there is none: then NavGroundAt reads the 16 m map).</summary>
        public float NavCell => nav != null ? navCell : 0f;

        /// <summary>
        /// The shallowest ground in the sea-chart cell under a world point, m (negative under water; M6.13). Falls back to
        /// <see cref="GroundAt"/> without a chart; false off the map.
        /// </summary>
        public bool NavGroundAt(Vector3 world, out float ground)
        {
            if (nav == null || Map == null) return GroundAt(world, out ground);
            ground = 0f;
            float fx = (world.x - Offset.x - Map.origin) / navCell, fz = (world.z - Offset.z - Map.origin) / navCell;
            if (fx < 0f || fz < 0f || fx >= navRes || fz >= navRes) return false;
            ground = nav[(int)fz * navRes + (int)fx];
            return true;
        }

        // ---- the chart in blocks (2026-12-11, M6.13.2): "is there any ground near here at all?" in one read.
        // The bot weighs 72 headings four times a second, each along up to 80 points × 3 chart cells — most of them over
        // deep open water. A block is 16 × 16 chart cells (≈ 160 m); navNear holds the shallowest ground in the block and
        // the eight round it, navFar in the 5 × 5 blocks round it.
        const int NavBlock = 16;
        float[] navNear, navFar;
        float[] navBlocksOf;   // the chart these were made from
        int navBlocks;

        void BuildNavBlocks()
        {
            navBlocksOf = nav;
            (navNear, navFar, navBlocks) = NavBlocks(nav, navRes);
        }

        static (float[] near, float[] far, int side) NavBlocks(float[] nav, int navRes)
        {
            int nb = (navRes + NavBlock - 1) / NavBlock;
            var top = new float[nb * nb];
            for (int k = 0; k < top.Length; k++) top[k] = float.NegativeInfinity;
            for (int j = 0; j < navRes; j++)
                for (int i = 0; i < navRes; i++)
                {
                    int b = (j / NavBlock) * nb + i / NavBlock;
                    float g = nav[j * navRes + i];
                    if (g > top[b]) top[b] = g;
                }
            float[] Spread(int pad)
            {
                var o = new float[nb * nb];
                for (int j = 0; j < nb; j++)
                    for (int i = 0; i < nb; i++)
                    {
                        float m = float.NegativeInfinity;
                        for (int y = System.Math.Max(0, j - pad); y <= System.Math.Min(nb - 1, j + pad); y++)
                            for (int x = System.Math.Max(0, i - pad); x <= System.Math.Min(nb - 1, i + pad); x++)
                                if (top[y * nb + x] > m) m = top[y * nb + x];
                        o[j * nb + i] = m;
                    }
                return o;
            }
            return (Spread(1), Spread(2), nb);
        }

        /// <summary>
        /// True: every chart cell within 2 cells of this point holds water deeper than <paramref name="depth"/> — so
        /// <see cref="NavGroundAt"/> there would give ground below -depth, whatever the cell. False: there may be shallower
        /// ground (or the point is off the chart): look cell by cell.
        /// </summary>
        public bool NavDeepNear(Vector3 world, float depth)
        {
            if (nav == null || Map == null) return false;
            if (navBlocksOf != nav) BuildNavBlocks();
            float fx = (world.x - Offset.x - Map.origin) / navCell, fz = (world.z - Offset.z - Map.origin) / navCell;
            if (fx < 0f || fz < 0f || fx >= navRes || fz >= navRes) return false;
            return depth + navNear[((int)fz / NavBlock) * navBlocks + (int)fx / NavBlock] <= 0f;
        }

        /// <summary>
        /// True: every chart cell within 18 cells of this point (on the chart or beside it) holds water deeper than
        /// <paramref name="depth"/>. For a line checked at points no more than 16 cells apart, with 2 cells to either side.
        /// </summary>
        public bool NavDeepFar(Vector3 world, float depth)
        {
            if (nav == null || Map == null) return false;
            if (navBlocksOf != nav) BuildNavBlocks();
            float fx = (world.x - Offset.x - Map.origin) / navCell, fz = (world.z - Offset.z - Map.origin) / navCell;
            float pad = 2f * NavBlock;
            if (fx < -pad || fz < -pad || fx >= navRes + pad || fz >= navRes + pad) return true;   // nothing of the chart within reach
            int i = Mathf.Clamp((int)fx / NavBlock, 0, navBlocks - 1), j = Mathf.Clamp((int)fz / NavBlock, 0, navBlocks - 1);
            if (fx < 0f) i = 0;
            if (fz < 0f) j = 0;
            return depth + navFar[j * navBlocks + i] <= 0f;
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

        /// <summary>
        /// The terrain's own surface at a world point (M19.24, the grass near the camera): its height with the rock detail
        /// (TerrainDetail, not the 16 m map), its normal and the map's biome there. False off the map or with no terrain.
        /// </summary>
        public bool SurfaceAt(Vector3 world, out float y, out Vector3 normal, out Biome biome)
        {
            y = 0f; normal = Vector3.up; biome = Biome.Water;
            if (LogicOnly)
            {
                // the arena (M20.8): the same heights in a plain grid, read the way the Terrain reads its own
                if (fine == null || Map == null || Map.ice != null || !FineSurface(world, out y, out normal)) return false;
                biome = BiomeAt(world);
                return true;
            }
            if (Land == null || !land.Surface(world, out y, out normal)) return false;
            biome = BiomeAt(world);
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
        /// Share of the open sea's wave height at a world point: x — the long waves (cascade 0, the swell; what the hulls
        /// feel), y — the shorter ones. From the sea's zones baked once a map (#164, M8.12; before: from the depth at each
        /// point, M19.5): calm by the shore and in closed water, higher over the shelf where the waves shoal. The sea shader
        /// reads the same zones (_IslandExposureTex .g .b), so the ships float on the waves that are seen.
        /// </summary>
        public Vector2 WaveScale(float x, float z)
        {
            if (Map == null || zoneLong == null) return Vector2.one;
            float fx = (x - Offset.x - Map.origin) / Map.cellSize, fz = (z - Offset.z - Map.origin) / Map.cellSize;
            int res = Map.resolution;
            if (fx < 0f || fz < 0f || fx > res - 1 || fz > res - 1) return Vector2.one;
            fx = Mathf.Min(fx, res - 1.001f); fz = Mathf.Min(fz, res - 1.001f);
            int i = (int)fx, j = (int)fz, k = j * res + i;
            float tx = fx - i, tz = fz - j;
            float Bi(float[] a) => (a[k] * (1f - tx) + a[k + 1] * tx) * (1f - tz) + (a[k + res] * (1f - tx) + a[k + res + 1] * tx) * tz;
            return new Vector2(Bi(zoneLong), Bi(zoneShort));
        }

        // ------------------------------------------------------------------ the sea's zones (#164, MECHANICS.md M8.12)

        float[] zoneLong, zoneShort;
        byte[] zoneExposure;
        static Texture2D openSeaZones;

        /// <summary>The zones of the open sea (no zones baked yet): open, the waves whole, no shoaling foam.</summary>
        static Texture2D OpenSeaZones()
        {
            if (openSeaZones != null) return openSeaZones;
            openSeaZones = new Texture2D(1, 1, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.DontSave, name = "Open Sea Zones" };
            openSeaZones.SetPixelData(new byte[] { 255, 128, 128, 0 }, 0);
            openSeaZones.Apply(false, true);
            return openSeaZones;
        }

        /// <summary>
        /// The sea's zones, once a map (cheap: one texture read where the sea needs it, no depths): per map vertex the long
        /// and the short waves' share and the shoaling foam, from the depth and how open the spot is (M19.13):
        /// - by the shore the waves die out as before (M19.5: 0.3 at the waterline, whole from 15 m, none under 2.5 m);
        /// - closed water (lagoons, an archipelago's inside) × lerp(<see cref="SeaTune.Shelter"/>, 1, openness);
        /// - over the shelf (5–12 m rising, 25–45 m falling) the waves shoal: the long ones × <see cref="SeaTune.ShoalGain"/>,
        ///   the short ones more (× 1 + 0.6, they slow and steepen — the period looks shorter), and break: foam;
        ///   more on an open coast.
        /// Blurred ±2 cells (32 m) for soft edges. Texture RGBA8: r openness (the surf, as before), g long / 2, b short / 2,
        /// a shoaling foam.
        /// </summary>
        static void Zones(MapData map, byte[] exposure, float calmDepth, float shoreScale, float zeroDepth,
                          float[] lng, float[] sht, byte[] rgba)
        {
            int res = map.resolution, n = res * res;
            var foam = new float[n];
            float shelter = SailingGame.Ocean.SeaTune.Shelter, gain = SailingGame.Ocean.SeaTune.ShoalGain,
                  shortBoost = SailingGame.Core.RealSea.ShoalShortBoost;
            for (int k = 0; k < n; k++)
            {
                float d = -map.height[k];
                float e = exposure != null ? exposure[k] / 255f : 1f;
                float calm = Mathf.Lerp(shoreScale, 1f, Mathf.Clamp01(d / calmDepth)) * Mathf.Clamp01(d / zeroDepth);
                float band = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(5f, 12f, d)) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(25f, 45f, d)));
                float open = Mathf.Lerp(0.3f, 1f, e);
                float l = calm * Mathf.Lerp(shelter, 1f, e) * (1f + (gain - 1f) * band * open);
                lng[k] = l;
                sht[k] = l * (1f + shortBoost * band * open);
                foam[k] = band * open;   // where it may break; how much of it does — the shader (_OceanShoalFoam)
            }
            var tmp = new float[n];
            foreach (var a in new[] { lng, sht, foam }) { BoxBlur(a, tmp, res, 2, true); BoxBlur(tmp, a, res, 2, false); }
            for (int k = 0; k < n; k++)
            {
                rgba[k * 4] = exposure != null ? exposure[k] : (byte)255;
                rgba[k * 4 + 1] = (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(lng[k] * 0.5f));
                rgba[k * 4 + 2] = (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(sht[k] * 0.5f));
                rgba[k * 4 + 3] = (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(foam[k]));
            }
        }

        /// <summary>Bakes the zones for the map in use and hands them to the sea (a new map; the F11 sea window's knobs).</summary>
        void RebakeZones()
        {
            if (Map == null || Map.ice != null) { zoneLong = zoneShort = null; OceanFFT.WaveScaleTop = 1f; return; }
            int res = Map.resolution, n = res * res;
            if (zoneLong == null || zoneLong.Length != n) { zoneLong = new float[n]; zoneShort = new float[n]; }
            var rgba = new byte[n * 4];
            var t = System.Diagnostics.Stopwatch.StartNew();
            Zones(Map, zoneExposure, Mathf.Max(waveCalmDepth, 0.01f), waveScaleAtShore, Mathf.Max(waveZeroDepth, 0.01f), zoneLong, zoneShort, rgba);
            float scaleTop = 1f;   // #250: the most the zones raise the waves, for OceanFFT.CrestTop
            for (int i = 0; i < n; i++) scaleTop = Mathf.Max(scaleTop, Mathf.Max(zoneLong[i], zoneShort[i]));
            OceanFFT.WaveScaleTop = scaleTop;
            if (skin != null) { skin.PutZones(rgba); Shader.SetGlobalFloat("_OceanShoalFoam", SailingGame.Ocean.SeaTune.ShoalFoam); return; }
            if (exposureTex == null || exposureTex.width != res)
            {
                if (exposureTex != null) DestroyImmediate(exposureTex);
                exposureTex = new Texture2D(res, res, TextureFormat.RGBA32, false, true)
                {
                    name = "Island Sea Zones", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontSave,
                };
            }
            exposureTex.SetPixelData(rgba, 0);
            exposureTex.Apply(false, false);
            if (!SailingGame.Core.Looks.Off)
                Shader.SetGlobalFloat("_OceanShoalFoam", SailingGame.Ocean.SeaTune.ShoalFoam);
                Debug.Log($"[Map] sea zones (M8.12): {res}² in {t.ElapsedMilliseconds} ms — shelter {SailingGame.Ocean.SeaTune.Shelter:F2}, shoal ×{SailingGame.Ocean.SeaTune.ShoalGain:F2}, foam {SailingGame.Ocean.SeaTune.ShoalFoam:F2}");
            PushWater();
        }

        // ------------------------------------------------------------------ the next map (pre-battle window)

        /// <summary>Seed of the map made (or being made) for the next battle.</summary>
        public int NextSeed => pendingSeed;
        /// <summary>The next battle's map once the worker is done; null while it is being made.</summary>
        public MapData NextMap => pending != null && pending.Status == TaskStatus.RanToCompletion ? pending.Result.map : null;
        /// <summary>The next map's minimap (<see cref="MinimapSize"/>², row 0 = south); null while it is being made.</summary>
        public Color32[] NextMinimap => pending != null && pending.Status == TaskStatus.RanToCompletion ? pending.Result.minimap : null;
        Task<Color32[]> nextMarked;
        Color32[] nextMarkedOf;
        float nextMarkedTo;

        /// <summary>v16: the next map's minimap with the water shallower than <paramref name="depth"/> marked, m; for a moment the
        /// plain one, null while the map is being made.</summary>
        public Color32[] NextMinimapFor(float depth)
        {
            var plain = NextMinimap;
            if (plain == null || depth <= 0f || pending.Result.map == null || pending.Result.map.ice != null) return plain;
            if (nextMarked == null || nextMarkedOf != plain || nextMarkedTo != depth)
            {
                var map = pending.Result.map;
                nextMarkedOf = plain;
                nextMarkedTo = depth;
                nextMarked = Task.Run(() => MapMinimap.Pixels(map, MinimapSize, depth));
            }
            return nextMarked.Status == TaskStatus.RanToCompletion ? nextMarked.Result : plain;
        }
        /// <summary>Making the next map failed (the exception is logged when the battle takes it).</summary>
        public bool NextFailed => pending != null && pending.IsFaulted;
        /// <summary>How far the next map is (0…1) and what is being made now — for the pre-battle window's progress bar.</summary>
        public float NextProgress => pendingProgress != null ? pendingProgress.value : 0f;
        public string NextStage => pendingProgress != null ? pendingProgress.stage : "";

        /// <summary>Makes sure a next map is being made (Play only).</summary>
        public void EnsureNext() => EnsureNext(null);

        /// <summary>The map to begin with when none is asked for (seed, ice): the player's own (UI/MapHistory, #393); null — a random one.</summary>
        public static System.Func<(int seed, bool ice)?> NextDefault;

        /// <param name="ice">the kind wanted; null: any</param>
        void EnsureNext(bool? ice)
        {
            if (!Application.isPlaying || pending != null || SeededOnly || nextOpen) return;
            var own = seed == 0 ? NextDefault?.Invoke() : null;
            if (own.HasValue && (ice == null || ice == own.Value.ice))
            {
                nextIce = own.Value.ice;
                seed = own.Value.seed;
            }
            StartNext();
        }

        const float NextMapDelay = 30f;

        /// <summary>The battle after this one has its map made ahead, but not in this battle's first seconds (#124): the
        /// worker's threads there made the frames uneven. The new battle window opened earlier begins it itself.</summary>
        System.Collections.IEnumerator StartNextLater()
        {
            yield return new WaitForSecondsRealtime(NextMapDelay);
            if (SailingGame.Core.GameSettings.PrepareNextMap) EnsureNext();
        }

        /// <summary>M21.1.1: the open-sea biome is chosen — the next battle has no map (none is made for it).</summary>
        public bool NextOpenSea => nextOpen;
        bool nextOpen;
        /// <summary>The battle now being fought is in the open sea (no map placed for it).</summary>
        public bool OpenSea { get; private set; }

        /// <summary>Open sea or a map for the next battles; back to a map: one is begun if none is ready.</summary>
        public void SetNextOpenSea(bool on)
        {
            if (nextOpen == on) return;
            nextOpen = on;
            if (!on) EnsureNext();
        }

        internal void ChooseNextBiome(bool openSea, bool ice)
        {
            nextOpen = openSea;
            if (openSea) return;
            if (pending != null) { SetNextIce(ice); return; }
            nextIce = ice;
            EnsureNext(ice);
        }

        /// <summary>This very map for the next battle; if it is the one made (or being made) already, it stays.</summary>
        public void ChooseNext(int s, bool ice)
        {
            if (pending != null && !pending.IsFaulted && pendingSeed == s && nextIce == ice) { nextOpen = false; takeNext = true; }
            else StartFirst(s, ice);
        }

        /// <summary>The next battle's map from this seed (0 = a random one); the next battle takes it.</summary>
        public void SetNextSeed(int s)
        {
            if (!Application.isPlaying) return;
            seed = s;
            StartNext();   // a map still being made for the old seed is left to finish and dropped
            takeNext = true;
        }

        /// <summary>The northern biome was chosen in the menu: the next maps are ice, not islands (M21.1).</summary>
        public bool NextIce => nextIce;
        bool nextIce;

        /// <summary>Islands or ice on the next maps; a change makes the next map anew from the same seed.</summary>
        public void SetNextIce(bool on)
        {
            if (nextIce == on || !Application.isPlaying) return;
            nextIce = on;
            SetNextSeed(pendingSeed);
        }

        /// <summary>Rebuilds the prepared island map with the same seed after a change to forest density.</summary>
        internal void RefreshNextForest()
        {
            if (pending == null || nextIce) return;
            seed = pendingSeed;
            StartNext();
        }

        /// <summary>The quick start (M11.9, HoldFirstMap set): the first battle's map from this seed, islands or ice, begun now.</summary>
        public void StartFirst(int s, bool ice)
        {
            if (!Application.isPlaying) return;
            nextOpen = false;
            nextIce = ice;
            seed = s;
            StartNext();
            takeNext = true;
        }

        /// <summary>The next battle takes the map shown in the pre-battle window (even if newMapEachBattle is off).</summary>
        public void UseNext()
        {
            EnsureNext();
            takeNext = true;
        }

        /// <summary>Carry the chosen map build into a fresh scene. The worker produces data only.</summary>
        internal System.Action<IslandMap> NextForNewScene()
        {
            var build = nextOpen ? null : pending;
            var file = nextOpen ? null : pendingGameFile;
            var fileName = nextOpen ? null : pendingGameName;
            var progress = nextOpen ? null : pendingProgress;
            var sailing = voyageNext;
            int mapSeed = nextOpen ? 0 : pendingSeed;
            bool open = nextOpen, ice = !open && nextIce;
            pending = null;
            pendingGameFile = pendingGameName = null;
            pendingProgress = null;
            return map =>
            {
                map.nextOpen = open;
                map.nextIce = ice;
                map.pending = build;
                map.pendingSeed = mapSeed;
                map.pendingProgress = progress;
                map.pendingGameFile = file;
                map.pendingGameName = fileName;
                map.voyageNext = sailing;
                map.takeNext = true;
            };
        }

        Built activeBuild;

        /// <summary>Put the arena's reusable terrain data into a new world with a new placement.</summary>
        internal System.Action<IslandMap> CurrentForNewScene()
        {
            var build = activeBuild;
            if (build == null || OpenSea) return null;
            return map =>
            {
                map.pending = Task.FromResult(build);
                map.pendingSeed = build.map.seed;
                map.nextIce = build.map.ice != null;
                map.takeNext = true;
            };
        }

        // ------------------------------------------------------------------ the main menu's map (MECHANICS.md M11.8)

        /// <summary>
        /// Set before the scene loads when the game starts in the main menu: the first battle's map is not begun with the
        /// scene — the menu's small map is made first (all cores on it), the battle's after it (EnsureNext).
        /// </summary>
        public static bool HoldFirstMap;
        /// <summary>
        /// The arena with a map seed (M20.10): no map is begun without a seed given (<see cref="SetNextSeed"/>). The scene and
        /// the ship choice window each begin a random map when they wake; the arena threw it away for its own, and with the
        /// scene loaded anew before every battle (M20.12) that was a whole map built on every core for nothing, every battle.
        /// </summary>
        public static bool SeededOnly;
        Task<Built> showcase;

        /// <summary>The main menu's map is made (or making it failed): <see cref="PlaceShowcase"/> may take it.</summary>
        public bool ShowcaseReady => showcase != null && showcase.IsCompleted;

        /// <summary>
        /// Starts making the main menu's background map on a worker thread: a random seed, the side × <paramref name="side"/>
        /// of a battle map (0.5 = a quarter of its area) with as many samples a metre; ice for the north. Its own slot: the
        /// next battle's map (<see cref="NextMap"/>) is not touched.
        /// </summary>
        public void StartShowcase(bool ice, float side)
        {
            if (!Application.isPlaying) return;
            int s = Random.Range(1, int.MaxValue);
            var st = settings.Scaled(side);
            var p = new BuildProgress();
            if (ice)
            {
                float size = st.mapSize * st.worldScale;
                showcase = Task.Run(() => BuildIce(s, size, p));
                return;
            }
            int hr = Mathf.Max(513, Mathf.NextPowerOfTwo(Mathf.RoundToInt((heightmapResolution - 1) * side)) + 1);
            int ar = Mathf.Max(256, Mathf.NextPowerOfTwo(Mathf.RoundToInt(alphamapResolution * side)));
            int blur = seabedBlur;
            var fl = Flora;
            IslandFlora.Settings? fs = fl != null && !NoFlora ? fl.Capture() : (IslandFlora.Settings?)null;
            showcase = Task.Run(() => Build(s, st, hr, ar, blur, fs, p));
        }

        /// <summary>
        /// The main menu's map goes in, placed so that <paramref name="ship"/> is in open deep water. The next battle
        /// replaces it (<see cref="PrepareBattle"/> takes the next map). False if it failed or found no open water.
        /// </summary>
        public bool PlaceShowcase(Vector3 ship)
        {
            if (showcase == null) return false;
            Built b;
            try { b = showcase.Result; }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                showcase = null;
                return false;
            }
            showcase = null;
            Apply(b);
            if (Map == null) return false;
            bool found = Spots.FindSpot(null, openRadius, minDepth, (ulong)(uint)lastSeed * 31UL + 7UL, out float sx, out float sz);
            Offset = found ? new Vector3(ship.x - sx, 0f, ship.z - sz) : new Vector3(ship.x + Map.size * 2f, 0f, ship.z);
            PlaceTerrain();
            Debug.Log($"[Map] main menu: seed {lastSeed}, {Map.size / 1000f:F1} km, " +
                      $"{(Map.ice != null ? $"ice, {Map.ice.bergs.Count} icebergs" : $"{Map.theme}, {Map.islands.Count} islands")}, made in {b.seconds:F2} s; " +
                      $"start spot {(found ? "found" : "NOT found")}");
            Changed?.Invoke(this);
            return found;
        }

        // ------------------------------------------------------------------ making maps

        /// <summary>Starts making the next map on a worker thread.</summary>
        void StartNext()
        {
            bool given = seed != 0;   // the arena's map cache takes only maps asked for by seed (IslandMap.Cache.cs)
            placeNext = null;
            pendingSeed = seed != 0 ? seed : Random.Range(1, int.MaxValue);
            seed = 0;   // a seed typed in the inspector is used once
            int s = pendingSeed, hr = heightmapResolution, ar = alphamapResolution;
            var st = settings;
            pendingGameFile = pendingGameName = null;
            if (nextIce)
            {
                var ip = pendingProgress = new BuildProgress();
                float size = st.mapSize * st.worldScale;
                string iceFile = pendingGameFile = GameCachePath(s, true, st, 0, 0, 0, null);   // the test slots' map cache (M11.9); null when off
                pending = iceFile != null ? RunAhead(() => BuildGameCached(iceFile, s, () => BuildIce(s, size, ip), ip))
                                          : RunAhead(() => BuildIce(s, size, ip));
                return;
            }
            int blur = seabedBlur;
            var fl = Flora;
            IslandFlora.Settings? fs = fl != null && !NoFlora ? fl.Capture() : (IslandFlora.Settings?)null;
            var p = pendingProgress = new BuildProgress();
            string cached = given ? CachePath(s, st, hr) : null;   // null outside the arena's map pool (M20.10)
            string gameFile = pendingGameFile = cached == null ? GameCachePath(s, false, st, hr, ar, blur, fs) : null;   // the test slots' (M11.9)
            pending = cached != null ? RunAhead(() => BuildCached(cached, s, st, hr, ar, blur, fs, p))
                    : gameFile != null ? RunAhead(() => BuildGameCached(gameFile, s, () => Build(s, st, hr, ar, blur, fs, p), p))
                                     : RunAhead(() => Build(s, st, hr, ar, blur, fs, p));
        }

        /// <summary>
        /// The next map on a worker, on a few cores (issue 124, MapThreads): it is made ahead while the game runs. Whoever
        /// waits for it calls <see cref="MapThreads.Hurry"/>. The arena keeps every core (its copies wait for each map).
        /// </summary>
        static Task<Built> RunAhead(System.Func<Built> make)
        {
            if (SeededOnly || SailingGame.Core.Looks.Off) return Task.Run(make);
            return Task.Run(() => { MapThreads.InBackground(); return make(); });
        }

        Built TakeNext()
        {
            if (pending == null) StartNext();
            var t = Stopwatch.StartNew();
            // the battle waits for it on this frame: every core until it is done (a hurry lasts half a second)
            while (!pending.IsCompleted)
            {
                MapThreads.Hurry();
                ((System.IAsyncResult)pending).AsyncWaitHandle.WaitOne(100);
            }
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
            SaveTaken(b, pendingSeed);   // the test slots' map cache: only a map a battle is fought on (issue 108)
            return b;
        }

        /// <summary>Worker thread: the northern map (M21.1) — ice, the bots' chart with the icebergs on it, the minimaps. No terrain.</summary>
        static Built BuildIce(int seed, float size, BuildProgress p)
        {
            var t = Stopwatch.StartNew();
            p.stage = "Лід і айсберги";
            var map = IceGenerator.Generate(seed, size);
            var b = new Built { map = map };
            const float cell = 10f;
            int n = (int)(size / cell);
            var chart = new float[n * n];
            for (int k = 0; k < chart.Length; k++) chart[k] = map.height[0];
            foreach (var g in map.ice.bergs)
            {
                float r = g.Radius + cell * 0.7f;
                int i0 = System.Math.Max(0, (int)((g.x - r - map.origin) / cell)), i1 = System.Math.Min(n - 1, (int)((g.x + r - map.origin) / cell));
                int j0 = System.Math.Max(0, (int)((g.z - r - map.origin) / cell)), j1 = System.Math.Min(n - 1, (int)((g.z + r - map.origin) / cell));
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                    {
                        float dx = map.origin + (i + 0.5f) * cell - g.x, dz = map.origin + (j + 0.5f) * cell - g.z;
                        if (dx * dx + dz * dz < r * r) chart[j * n + i] = 2f;   // as land: the bots keep off it
                    }
            }
            // the large floes too (M21.8): she goes by the leads between them
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                    if (chart[j * n + i] < 0f && map.ice.FloeAt(map.origin + (i + 0.5f) * cell, map.origin + (j + 0.5f) * cell, cell * 0.6f)) chart[j * n + i] = 2f;
            if (SailingGame.Core.Looks.Off) map.ice.mask = null;
            b.nav = chart; b.navRes = n; b.navCell = size / n;
            p.Step("Мапа", 0.7f);
            if (!SailingGame.Core.Looks.Off)   // the arena shows no minimaps and no mirror (M20.2)
            {
                b.iceMirror = IceMirror(map, out b.iceMirrorRes);
                b.mirrorMax = MirrorPyramid(b.iceMirror, b.iceMirrorRes, 2, 0);
                b.minimap = MapMinimap.Ice(map, MinimapSize);
                b.hudMinimap = MapMinimap.Ice(map, HudMinimapSize);
            }
            p.Step("", 1f);
            b.seconds = t.ElapsedMilliseconds / 1000f;
            b.stages = p.Times;
            return b;
        }

        /// <summary>Texels a side of the icebergs' mirror map: ≈ 5 m on a battle map (10 km), as fine on a smaller one.</summary>
        const float IceMirrorCell = 5f;

        /// <summary>
        /// The icebergs in the sea's mirror (#65, 2026-12-12): the same march as the islands' (Ocean.shader), over a map of
        /// the ice's top — each berg's shape (BergForge.TopAt) scaled and turned as in the battle — and of the distance to
        /// the nearest berg, which lets the ray jump over open water. Worker thread.
        /// </summary>
        static ushort[] IceMirror(MapData map, out int res)
        {
            var ice = map.ice;
            res = Mathf.Clamp(Mathf.CeilToInt(ice.size / IceMirrorCell) + 1, 64, 2049);
            int n = res * res;
            float cell = ice.size / (res - 1);
            var top = new float[n];
            for (int k = 0; k < n; k++) top[k] = -10f;
            var forms = BergForge.All;
            foreach (var g in ice.bergs)
            {
                var f = forms[g.shape];
                double a = g.yaw * System.Math.PI / 180.0;
                float cos = (float)System.Math.Cos(a), sin = (float)System.Math.Sin(a);
                float r = g.Radius * 1.5f + cell;
                int i0 = Mathf.Max(0, (int)((g.x - r - ice.origin) / cell)), i1 = Mathf.Min(res - 1, (int)((g.x + r - ice.origin) / cell) + 1);
                int j0 = Mathf.Max(0, (int)((g.z - r - ice.origin) / cell)), j1 = Mathf.Min(res - 1, (int)((g.z + r - ice.origin) / cell) + 1);
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                    {
                        // the texel into the shape's unit space: undo the turn (Quaternion.Euler(0, yaw, 0)), then the size
                        float dx = ice.origin + i * cell - g.x, dz = ice.origin + j * cell - g.z;
                        float u = f.TopAt((dx * cos - dz * sin) / g.rx, (dx * sin + dz * cos) / g.rz);
                        if (u >= 0f) top[j * res + i] = Mathf.Max(top[j * res + i], u * g.ry);
                    }
            }
            var site = new bool[n];
            for (int k = 0; k < n; k++) site[k] = top[k] > 0f;
            var dist = new float[n];
            DistanceField.Compute(site, res, dist);
            var px = new ushort[n * 2];
            for (int k = 0; k < n; k++)
            {
                px[2 * k] = FloatToHalf(top[k]);
                px[2 * k + 1] = FloatToHalf(Mathf.Min(dist[k] * cell, 4000f));
            }
            return px;
        }

        /// <summary>
        /// The highest tops for the sea's mirror ray (#294, OceanMirror.hlsl): mip 0 holds a cell between four texels of the
        /// mirror map, its highest corner (the bilinear ground inside is never above it); each next mip the highest of 2×2.
        /// A side is a power of two, the cells past the map at −1000 m. Halves as they are: their bits are put in order, no
        /// conversion. Worker thread.
        /// </summary>
        static ushort[] MirrorPyramid(ushort[] map, int res, int channels, int channel)
        {
            int side = Mathf.NextPowerOfTwo(res - 1), total = 0;
            for (int s = side; s > 0; s >>= 1) total += s * s;
            var px = new ushort[total];
            ushort none = Key(FloatToHalf(-1000f));
            for (int j = 0; j < side; j++)
                for (int i = 0; i < side; i++)
                {
                    ushort top = none;
                    if (i < res - 1 && j < res - 1)
                    {
                        int k = (j * res + i) * channels + channel, up = res * channels;
                        top = Max(Max(Key(map[k]), Key(map[k + channels])), Max(Key(map[k + up]), Key(map[k + up + channels])));
                    }
                    px[j * side + i] = top;
                }
            int from = 0;
            for (int s = side; s > 1; s >>= 1)
            {
                int to = from + s * s, half = s >> 1;
                for (int j = 0; j < half; j++)
                    for (int i = 0; i < half; i++)
                    {
                        int k = from + 2 * j * s + 2 * i;
                        px[to + j * half + i] = Max(Max(px[k], px[k + 1]), Max(px[k + s], px[k + s + 1]));
                    }
                from = to;
            }
            for (int k = 0; k < total; k++) px[k] = (px[k] & 0x8000) != 0 ? (ushort)(px[k] ^ 0x8000) : (ushort)~px[k];
            return px;

            static ushort Key(ushort half) => (half & 0x8000) != 0 ? (ushort)~half : (ushort)(half | 0x8000);   // grows with the value
            static ushort Max(ushort a, ushort b) => a > b ? a : b;
        }

        void SetMirrorMax(Built b)
        {
            DestroyImmediate(mirrorMaxTex);
            mirrorMaxTex = null;
            if (b.mirrorMax == null) return;
            int side = Mathf.NextPowerOfTwo((b.iceMirror != null ? b.iceMirrorRes : b.waterRes) - 1);
            mirrorMaxTex = new Texture2D(side, side, TextureFormat.RHalf, true, true)
            {
                name = "Sea Mirror Tops", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Point,
                hideFlags = HideFlags.DontSave,
            };
            for (int mip = 0, at = 0; mip < mirrorMaxTex.mipmapCount; mip++)
            {
                mirrorMaxTex.SetPixelData(b.mirrorMax, mip, at);
                int s = side >> mip;
                at += s * s;
            }
            mirrorMaxTex.Apply(false, true);
        }

        /// <summary>The northern map instead of the islands: their terrain and plants are put away until an island map.</summary>
        void ApplyIce(Built b)
        {
            Map = b.map;
            OceanFFT.WaveScaleTop = 1f;
            SetMirrorMax(b);
            zoneLong = zoneShort = null;   // no zones in the north: the open sea's waves (× the ice's own, M21.7)
            if (b.iceMirror != null)
            {
                iceMirrorRes = b.iceMirrorRes;
                if (iceMirrorTex == null || iceMirrorTex.width != iceMirrorRes)
                {
                    if (iceMirrorTex != null) DestroyImmediate(iceMirrorTex);
                    iceMirrorTex = new Texture2D(iceMirrorRes, iceMirrorRes, TextureFormat.RGHalf, false, true)
                    {
                        name = "Ice Mirror Map", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                        hideFlags = HideFlags.DontSave,
                    };
                }
                iceMirrorTex.SetPixelData(b.iceMirror, 0);
                iceMirrorTex.Apply(false, false);
            }
            else if (iceMirrorTex != null) { DestroyImmediate(iceMirrorTex); iceMirrorTex = null; }
            lastSeed = b.map.seed;
            nav = b.nav; navRes = b.navRes; navCell = b.navCell;
            if (terrain != null) terrain.gameObject.SetActive(false);
            if (Flora != null) Flora.SetData(null);
            SetHudMinimap(b);
            Debug.Log($"[Map] seed {lastSeed}: ice made in {b.seconds:F2} s (worker); stages: {b.stages}");
        }

        // v16: the battle minimap: plain, or with the shoals the player's ship grounds on marked
        Color32[] hudPlain;
        float hudMarked;   // the depth marked on the one shown, m; 0: none
        Task<Color32[]> marking;
        MapData markingOf;
        float markingTo;

        /// <summary>v16: the battle minimap marks the water shallower than this, m (ShipCollisions.SafeDepth of the player's ship);
        /// 0: none. The picture is made on a worker and comes a moment later. Cheap to call every frame.</summary>
        public void ShowShoals(float depth)
        {
            if (HudMinimap == null || hudPlain == null || Map == null || Map.ice != null) return;
            Color32[] px = null;
            if (marking != null)
            {
                if (!marking.IsCompleted) return;
                if (marking.Status == TaskStatus.RanToCompletion && markingOf == Map && markingTo == depth) px = marking.Result;
                else if (marking.IsFaulted) { Debug.LogException(marking.Exception); hudMarked = depth; }   // not tried again
                marking = null;
                markingOf = null;
            }
            if (depth == hudMarked) return;
            if (depth <= 0f) px = hudPlain;
            if (px == null)
            {
                var map = markingOf = Map;
                markingTo = depth;
                marking = Task.Run(() => { MapThreads.InBackground(); return MapMinimap.Pixels(map, HudMinimapSize, depth); });
                return;
            }
            hudMarked = depth;
            if (skin != null) { skin.PutChart(px); return; }
            hudMinimapTex.SetPixels32(px);
            hudMinimapTex.Apply(true, false);
        }

        void SetHudMinimap(Built b)
        {
            if (b.hudMinimap == null) return;
            hudPlain = b.hudMinimap; hudMarked = 0f;
            if (hudMinimapTex == null)
                hudMinimapTex = new Texture2D(HudMinimapSize, HudMinimapSize, TextureFormat.RGBA32, true)
                {
                    name = "Battle Minimap", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear,
                    anisoLevel = 4, hideFlags = HideFlags.DontSave,
                };
            hudMinimapTex.SetPixels32(b.hudMinimap);
            hudMinimapTex.Apply(true, false);
        }

        /// <summary>Worker thread: the map, then the Terrain's height and layer arrays.</summary>
        /// <summary>Maps without trees, bushes, grass and stones (looks only: ships and shot meet the ground itself).
        /// Set by the arena, which draws nothing (MECHANICS.md M20.2).</summary>
        public static bool NoFlora;

        /// <summary>#382: the trees of a map, whatever is seen of them (IslandWoods).</summary>
        internal static IslandFlora.Instance[] TreesOf(MapData map, IslandFlora.Settings plants)
        {
            ulong seed = (ulong)map.seed;
            var rockKind = IslandFlora.RockKindMap(map);
            BareStackTops(map, seed);
            var d = IslandFlora.Scatter(map, plants, rockKind, new TerrainDetail(map, rockKind), IslandFlora.ScreeMap(map), IslandFlora.ChannelMap(map), VolcanoBare(map, seed));
            return System.Array.FindAll(d.items, it => it.proto < IslandFlora.BushBase);
        }

        static Built Build(int seed, MapGenSettings s, int hr, int ar, int seabedBlur, IslandFlora.Settings? flora, BuildProgress p = null,
                           System.Func<MapData> make = null,
                           System.Action<MapData, float[,], float, float> grade = null,   // make null: a battle map of the seed
                           System.Func<List<IslandFlora.Instance>> trees = null,   // #382, there: the islands' own (IslandWoods)
                           WorldTiles.Window kept = null)   // #375, in the career's world: the tiles made before, and where the new ones' plants go
        {
            var t = Stopwatch.StartNew();
            p ??= new BuildProgress();
            var map = make != null ? make() : ArchipelagoGenerator.Generate(seed, s);
            var b = new Built { map = map };
            MapGenTimes.Mark("generator");
            p.Step("Скелі й деталь рельєфу", 0.43f);
            var rockKind = IslandFlora.RockKindMap(map);
            // finer than the 6-unit grid: cubic spline + rock detail per geology (MECHANICS.md M19.7, PLAN_TerrainAAA §8)
            BareStackTops(map, (ulong)seed);
            MapGenTimes.Mark("rockKind+stacks");
            var detail = new TerrainDetail(map, rockKind);

            MapGenTimes.Mark("detail");
            float minH = float.MaxValue, maxH = float.MinValue;
            foreach (var h in map.height) { if (h < minH) minH = h; if (h > maxH) maxH = h; }
            minH -= 1f; maxH += 20f;   // room for the rock detail over the highest grid point (M19.17: sharp crests and tiers reach ≈ +15 m; at +8 they were clipped flat)
            if (map.world)   // one range for the whole world: the same land gives the same numbers in every window over it (#347)
            {
                if (minH < WorldLow || maxH > WorldHigh) Debug.LogWarning($"[Map] heights {minH:F0}…{maxH:F0} m do not fit the world's {WorldLow}…{WorldHigh} m");
                minH = WorldLow; maxH = WorldHigh;
            }
            b.minH = minH; b.maxH = maxH;
            float span = maxH - minH, size = map.size;

            if (LogicOnly)
            {
                // The arena (M20.8): ships, shot and bots read the 16 m map and the sea chart only. The chart is made
                // from the same heights, band by band, and nothing the eye needs is made at all
                NavChartOnly(b, detail, map, hr, minH, span);
                MapGenTimes.Mark("nav only");
                b.subTimes = MapGenTimes.Report();
                p.Step("Готово", 1f);
                b.stages = p.Times;
                b.seconds = (float)t.Elapsed.TotalSeconds;
                return b;
            }

            // M19.16: rows in parallel (TerrainDetail only reads) — the heaviest loop of the map
            var heights = b.heights = Reuse.Take<float>(hr, hr);
            System.Threading.Tasks.Parallel.For(0, hr, SailingGame.MapGen.MapThreads.Options, z =>
            {
                float wz = map.origin + z * size / (hr - 1);
                for (int x = 0; x < hr; x++)
                {
                    if (kept != null && kept.Has(z, x)) { x += WorldTiles.Fine - 1; continue; }
                    heights[z, x] = System.Math.Max(0f, System.Math.Min(1f, (detail.Height(map.origin + x * size / (hr - 1), wz) - minH) / span));
                }
            });
            if (kept != null) WorldTiles.Lay(kept, heights, minH, span, false);
            MapGenTimes.Mark("fine land");
            grade?.Invoke(map, heights, minH, span);
            MapGenTimes.Mark("harbours");
            // v18 (GitHub #76, MECHANICS.md M19.30): needles of the rock detail — a sample more than one step (≈ 2.5 m,
            // 45° on every side) over all eight neighbours is cut to that. Only above +10 m: the shore and what a hull
            // touches stay the same as the arena's grid (NavChartOnly, CheckFine)
            {
                float stepM = size / (hr - 1);
                b.needles = TerrainDetail.Despike(heights, stepM / span, (10f - minH) / span);
            }
            if (map.world) Round(heights);
            if (kept != null) WorldTiles.Lay(kept, heights, minH, span, true);   // as they were, whatever the needles' cut did at their borders
            detail.Ready(heights, minH, span);
            MapGenTimes.Mark("heights");
            // #371: beside all the rest, which only reads the heights
            var rocks = map.ice != null || SailingGame.Core.Looks.Off ? null
                      : System.Threading.Tasks.Task.Run(() => RockSkin.Make(map, rockKind, heights, minH, span));
            if (KeepFine)
            {
                var packed = b.fine = new ushort[hr * hr];
                b.fineRes = hr;
                for (int z = 0; z < hr; z++) for (int x = 0; x < hr; x++) packed[z * hr + x] = Pack(heights[z, x]);
            }
            NavChart(b, heights, minH, span, size);
            MapGenTimes.Mark("nav");
            // M19.17: the terrain is 4097² (2.7 m) for the rock's sake; the weights, the sea's water map and the AO keep
            // reading a 2049² copy (every second sample) — as fine as before, a quarter of the memory and time
            var coarse = hr > 2049 ? Decimate(heights, (hr - 1) / 2048) : heights;
            MapGenTimes.Mark("coarse");
            p.Step("Ґрунт і пляжі", 0.45f);

            // layer weights: bilinear over the four nearest cells, each cell giving its weight to its biome's layer
            b.alpha = Reuse.Take<float>(ar, ar, LayerCount);
            int res = map.resolution;
            var need = kept?.soil;   // the kept tiles' own weights are laid over at the end
            Parallel.For(0, ar, MapThreads.Options, z =>
            {
                float fz = ((z + 0.5f) / ar * size) / map.cellSize;
                int j = System.Math.Min((int)fz, res - 2);
                float tz = fz - j;
                for (int x = 0; x < ar; x++)
                {
                    if (need != null && !need[(z >> 6) * WorldTiles.Across + (x >> 6)]) { x |= 63; continue; }   // #375
                    float fx = ((x + 0.5f) / ar * size) / map.cellSize;
                    int i = System.Math.Min((int)fx, res - 2);
                    float tx = fx - i;
                    int k = j * res + i;
                    b.alpha[z, x, Layer(map.biome[k], rockKind[k])] += (1f - tx) * (1f - tz);
                    b.alpha[z, x, Layer(map.biome[k + 1], rockKind[k + 1])] += tx * (1f - tz);
                    b.alpha[z, x, Layer(map.biome[k + res], rockKind[k + res])] += (1f - tx) * tz;
                    b.alpha[z, x, Layer(map.biome[k + res + 1], rockKind[k + res + 1])] += tx * tz;
                }
            });
            MapGenTimes.Mark("alpha");
            SandByDepth(b.alpha, coarse, b.minH, b.maxH - b.minH, map, rockKind, (ulong)seed, need);
            MapGenTimes.Mark("sandByDepth");
            GroundPatches(b.alpha, map.origin + map.noiseX, map.origin + map.noiseZ, size, (ulong)seed, need);
            Glades(b.alpha, map, need);
            MapGenTimes.Mark("groundPatches");
            var scree = IslandFlora.ScreeMap(map);
            var channel = IslandFlora.ChannelMap(map);
            MapGenTimes.Mark("scree+channel");
            ErosionLayers(b.alpha, map, rockKind, scree, channel, need);
            MapGenTimes.Mark("erosionLayers");
            VolcanicGround(b.alpha, coarse, b.minH, b.maxH - b.minH, map, (ulong)seed, need);
            MapGenTimes.Mark("volcanic");
            if (kept == null) SoftenSeabed(b.alpha, coarse, b.minH, b.maxH - b.minH, seabedBlur);
            else SoftenTiles(b.alpha, coarse, b.minH, b.maxH - b.minH, seabedBlur, kept);
            MapGenTimes.Mark("softenSeabed");
            SeabedPatches(b.alpha, coarse, b.minH, b.maxH - b.minH, map.origin + map.noiseX, map.origin + map.noiseZ, size, (ulong)seed, need);
            // 2026-12-09 (the user, in capitals: "NEVER put a stone texture in the sand"; CLAUDE.md): no shingle, no
            // beachrock slabs on the beaches any more (BeachKinds is gone); stones on the sand are IslandFlora objects.
            // The wet band at the waterline is drawn by the shader from the pixel's own height (IslandTerrain.shader):
            // from the 13.7 m weight texels it came out as a "chocolate bar" of squares
            MapGenTimes.Mark("seabedPatches");
            p.Step("Ліс і камені", 0.77f);
            var grid = WaterMap(map);
            MapGenTimes.Mark("waterMap");
            if (flora.HasValue) b.flora = IslandFlora.Scatter(map, flora.Value, rockKind, detail, scree, channel, VolcanoBare(map, (ulong)seed), kept, trees?.Invoke());
            MapGenTimes.Mark("flora");
            b.control = PackControl(b.alpha);
            if (kept != null) WorldTiles.LaySoil(kept, b.control, ar);
            MapGenTimes.Mark("packControl");
            AddCanopy(grid, map, b.flora);
            MapGenTimes.Mark("canopy");
            p.Step("Вода, тіні й мінімапа", 0.91f);
            b.spotsDrawn = IslandFlora.TreesDrawn;
            _ = map.Moisture;   // made here, before those that read it run side by side
            // #379: none of them reads what another writes, and one after another they took 3–5 s of a window's 5–10
            System.Threading.Tasks.Parallel.Invoke(MapThreads.Options,
                () =>
                {
                    b.water = FineWater(grid, map, coarse, b.minH, b.maxH - b.minH, out b.waterRes);
                    if (!SailingGame.Core.Looks.Off) b.mirrorMax = MirrorPyramid(b.water, b.waterRes, 4, 3);   // #294
                },
                () => b.ao = AmbientOcclusion(coarse, b.minH, b.maxH - b.minH, map, rockKind, b.flora, channel, out b.aoRes),
                () => b.nrm = Normals(heights, b.maxH - b.minH, map.size, out b.nrmRes),
                () => b.spots = CrownSpots(map, b.flora, b.spotsDrawn),
                () => b.exposure = Exposure(map),
                () =>
                {
                    if (SailingGame.Core.Looks.Off) return;   // the arena shows no minimaps (M20.2)
                    b.minimap = MapMinimap.Pixels(map, MinimapSize);
                    b.hudMinimap = MapMinimap.Pixels(map, HudMinimapSize);
                });
            if (coarse != heights) Reuse.Give(ref coarse);
            MapGenTimes.Mark("water, shade, normals, spots, exposure, minimaps");
            b.rocks = rocks?.GetAwaiter().GetResult();
            MapGenTimes.Mark("rocks");
            b.subTimes = MapGenTimes.Report();
            p.Step("Готово", 1f);
            b.stages = p.Times;
            b.seconds = (float)t.Elapsed.TotalSeconds;
            return b;
        }

        /// <summary>M19.24 (2026-12-10, perf): the colour factor of the beds of another rock in each host layer — their
        /// mean colour taken geometrically halfway to the host's, √(mHost·tFor / (mFor·tHost)) — from the layers' mean
        /// colours (Resources/IslandSliceMeans.txt, IslandArtBuilder.EnsureSliceMeans). Was two reads of the arrays'
        /// last mip in every pixel of those beds. Missing file: factor 1 (the beds keep their own colour).</summary>
        static Vector4[] ForeignTints(Vector4[] tint)
        {
            var k = new Vector4[16];
            for (int l = 0; l < 16; l++) k[l] = Vector4.one;
            var file = Resources.Load<TextAsset>("IslandSliceMeans");
            if (file == null) { Debug.LogWarning("[Islands] IslandSliceMeans missing: beds of another rock untinted"); return k; }
            var means = new List<Vector3>();
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var line in file.text.Split('\n'))
            {
                var t = line.Trim();
                if (t.Length == 0 || t[0] == '#') continue;
                var f = t.Split(' ');
                if (f.Length >= 3) means.Add(new Vector3(float.Parse(f[0], ci), float.Parse(f[1], ci), float.Parse(f[2], ci)));
            }
            for (int l = 0; l < 16 && l < means.Count; l++)
            {
                int fl = l == 3 ? 7 : (l == 6 || l == 7) ? 3 : -1;   // as RockForeignSlice (IslandLayerAlt.hlsl)
                if (fl < 0 || fl >= means.Count) continue;
                Vector3 mh = means[l], mf = means[fl];
                for (int c = 0; c < 3; c++)
                    k[l][c] = Mathf.Sqrt(Mathf.Max(mh[c], 0.02f) * tint[fl][c] / (Mathf.Max(mf[c], 0.02f) * Mathf.Max(tint[l][c], 1e-3f)));
            }
            return k;
        }

        /// <summary>M19.16 (the user: the rocks stand out of the green): the bare rock lighter and warmer than its texture.
        /// Basalt's texture averages sRGB 58/60/63 (a near-black slate) → ≈ 76/78/79, a weathered grey (× 2.0 / 1.8 / 1.5 read rusty, its light veins as marble); limestone
        /// 96/102/97 (greenish) → ≈ 120/116/106. The cliff masses in the sea take the same tint (_IslandLayerTint).</summary>
        /// <summary>M19.17 (the user: the forest floor "very saturated and too patterned from above"): its texture averages sRGB
        /// 23/55/24 — a pure green (saturation ≈ 0.6); real forest floor from above is olive-brown litter. × (1.9, 1.0, 1.2)
        /// on top of the layer's × 1.15 → ≈ 38/59/29, saturation ≈ 0.5.</summary>
        /// <summary>M19.18 (the user: an island far away at sunset "is just yellow, though close up it is green"): the haze
        /// on the land greyed 65 % toward its brightness (x) and 30 % thinner (y) — WeatherFog.hlsl LandFog.</summary>
        static readonly Vector4 LandHaze = new Vector4(0.65f, 0.3f, 0f, 0f);
        static readonly Vector4 ForestFloorTone = new Vector4(1.9f, 1.0f, 1.2f, 1f);
        /// <summary>M19.24 (9.6), #295 (the user's references: the gaps between crowns are shade, not grass): under the
        /// crowns the ambient × (1 − 0.7 cover), the colour × (1 − 0.55 cover) (was 0.45 / 0.12; the user: «a little stronger»), and the sun dappled down
        /// to 15 % from 90–160 m (was 230–300 m: between 150 m, where the trees' own shadows end, and 230 m nothing shaded
        /// the ground under them). Set here, not in the material: a material made earlier keeps its old numbers.</summary>
        static readonly Vector4 CanopyShade = new Vector4(0.45f, 0.25f, 0f, 0f);   // #333: the sun's part (z, w) is IslandFlora's now (_FloraShade)
          // #295: was 0.7 / 0.55 / 0.85 — the user, with 3 × the trees: «too dark under the trees»
        static readonly Vector4 BasaltTone = new Vector4(1.7f, 1.65f, 1.55f, 1f), LimestoneTone = new Vector4(1.6f, 1.35f, 1.2f, 1f);

        /// <summary>Every <paramref name="step"/>-th sample of a heightmap ((n − 1) / step + 1 a side).</summary>
        static float[,] Decimate(float[,] h, int step)
        {
            int n = (h.GetLength(0) - 1) / step + 1;
            var c = Reuse.Take<float>(n, n);
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                    c[z, x] = h[z * step, x * step];
            return c;
        }

        /// <summary>Control slices of the custom terrain shader (IslandTerrain.shader: TERRAIN_SLICES).</summary>
        const int ControlSlices = 4;

        /// <summary>The layer weights as bytes for the custom shader: slice s holds layers 4s…4s+3 in RGBA.</summary>
        static byte[] PackControl(float[,,] alpha)
        {
            int ar = alpha.GetLength(0), layers = alpha.GetLength(2), plane = ar * ar * 4;
            var c = Reuse.Take<byte>(ControlSlices * plane);
            Parallel.For(0, ar, MapThreads.Options, z =>
            {
                for (int x = 0; x < ar; x++)
                {
                    float sum = 0f;
                    for (int l = 0; l < layers; l++) sum += alpha[z, x, l];
                    float inv = sum > 0f ? 255f / sum : 0f;
                    int p = (z * ar + x) * 4;
                    for (int l = 0; l < layers && l < ControlSlices * 4; l++)
                        c[(l >> 2) * plane + p + (l & 3)] = (byte)System.Math.Min(255, (int)(alpha[z, x, l] * inv + 0.5f));
                }
            });
            return c;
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
            // #356: only the layers this map has, side by side in one plain array
            var has = new bool[layers];
            for (int z = 0; z < ar; z++) for (int x = 0; x < ar; x++) for (int l = 0; l < layers; l++) if (alpha[z, x, l] != 0f) has[l] = true;
            var used = new List<int>();
            for (int l = 0; l < layers; l++) if (has[l]) used.Add(l);
            int count = used.Count;
            var layer = used.ToArray();
            var a = new float[ar * ar * count];
            var tmp = new float[a.Length];
            Parallel.For(0, ar, SailingGame.MapGen.MapThreads.Options, z =>
            {
                for (int x = 0, at = z * ar * count; x < ar; x++) for (int q = 0; q < count; q++) a[at++] = alpha[z, x, layer[q]];
            });
            for (int pass = 0; pass < 2; pass++)
            {
                BlurRows(a, tmp, ar, count, radius);
                BlurColumns(tmp, a, ar, count, radius);
            }
            // rows in parallel (PLAN_Perf step 6: 1.3 s on one thread in the game's Mono); the same result
            Parallel.For(0, ar, SailingGame.MapGen.MapThreads.Options, z =>
            {
                for (int x = 0; x < ar; x++)
                {
                    float h = heights[z * (hr - 1) / ar, x * (hr - 1) / ar] * span + minH;
                    float t = Mathf.Clamp01((-h - 1f) / 3f);   // 0 above −1 m … 1 below −4 m
                    if (t <= 0f) continue;
                    float sum = 0f;
                    for (int q = 0, at = (z * ar + x) * count; q < count; q++) { int l = layer[q]; alpha[z, x, l] = Mathf.Lerp(alpha[z, x, l], a[at + q], t); sum += alpha[z, x, l]; }
                    if (sum > 0f) for (int l = 0; l < layers; l++) alpha[z, x, l] /= sum;
                }
            });
        }

        /// <summary><see cref="SoftenSeabed"/> for the tiles to be made alone (#375): each blurred with as much round it as the blur takes.</summary>
        static void SoftenTiles(float[,,] alpha, float[,] heights, float minH, float span, int radius, WorldTiles.Window kept)
        {
            if (radius < 1) return;
            const int side = WorldTiles.Soil;
            int ar = alpha.GetLength(0), layers = alpha.GetLength(2), hr = heights.GetLength(0), rim = 2 * radius, n = side + 2 * rim;
            var soft = new float[kept.tiles.Length][];
            Parallel.For(0, soft.Length, MapThreads.Options, q =>
            {
                if (kept.tiles[q] != null) return;
                int z0 = q / WorldTiles.Across * side, x0 = q % WorldTiles.Across * side;
                bool deep = false;
                for (int z = 0; z < side && !deep; z++)
                    for (int x = 0; x < side && !deep; x++) deep = heights[(z0 + z) * (hr - 1) / ar, (x0 + x) * (hr - 1) / ar] * span + minH < -1f;
                if (!deep) return;
                var o = new float[side * side * layers];
                var a = new float[n * n];
                var tmp = new float[n * n];
                for (int l = 0; l < layers; l++)
                {
                    bool any = false;
                    for (int z = 0; z < n; z++)
                        for (int x = 0; x < n; x++)
                            any |= (a[z * n + x] = alpha[Mathf.Clamp(z0 + z - rim, 0, ar - 1), Mathf.Clamp(x0 + x - rim, 0, ar - 1), l]) != 0f;
                    if (!any) continue;
                    for (int pass = 0; pass < 2; pass++) { BoxBlur(a, tmp, n, radius, true); BoxBlur(tmp, a, n, radius, false); }
                    for (int z = 0; z < side; z++) for (int x = 0; x < side; x++) o[(z * side + x) * layers + l] = a[(z + rim) * n + x + rim];
                }
                soft[q] = o;
            });
            Parallel.For(0, soft.Length, MapThreads.Options, q =>
            {
                if (soft[q] == null) return;
                int z0 = q / WorldTiles.Across * side, x0 = q % WorldTiles.Across * side;
                for (int z = z0; z < z0 + side; z++)
                    for (int x = x0; x < x0 + side; x++)
                    {
                        float h = heights[z * (hr - 1) / ar, x * (hr - 1) / ar] * span + minH, t = Mathf.Clamp01((-h - 1f) / 3f), sum = 0f;
                        if (t <= 0f) continue;
                        int at = ((z - z0) * side + x - x0) * layers;
                        for (int l = 0; l < layers; l++) { alpha[z, x, l] = Mathf.Lerp(alpha[z, x, l], soft[q][at + l], t); sum += alpha[z, x, l]; }
                        if (sum > 0f) for (int l = 0; l < layers; l++) alpha[z, x, l] /= sum;
                    }
            });
        }

        /// <summary>
        /// Dark patches on the shallow sea floor: seagrass and coral rubble (the "mud" layer's texture) in clumps
        /// 30–200 m across over the sand, from 1 m below the waterline down, as in the reference photos (2026-12-09,
        /// the user: "under the water along the shore there is nothing, it looks perfectly smooth and all the same").
        /// MECHANICS.md M19.6.
        /// </summary>
        static void SeabedPatches(float[,,] alpha, float[,] heights, float minH, float span, float originX, float originZ, float size, ulong seed, bool[] need = null)
        {
            int ar = alpha.GetLength(0), layers = alpha.GetLength(2), hr = heights.GetLength(0);
            ulong sWarp = seed * 0x9E3779B97F4A7C15UL + 0x5EA1UL, sPatch = seed * 0xBF58476D1CE4E5B9UL + 0x5EA2UL,
                  sFine = seed * 0x94D049BB133111EBUL + 0x5EA3UL;
            // rows in parallel (PLAN_Perf step 6: 1.0 s on one thread in the game's Mono); the same result
            Parallel.For(0, ar, SailingGame.MapGen.MapThreads.Options, z =>
            {
                float wz = originZ + (z + 0.5f) / ar * size;
                for (int x = 0; x < ar; x++)
                {
                    if (need != null && !need[(z >> 6) * WorldTiles.Across + (x >> 6)]) { x |= 63; continue; }   // #375
                    float h = heights[z * (hr - 1) / ar, x * (hr - 1) / ar] * span + minH;
                    float depth = -h;
                    if (depth < 1f) continue;
                    float wx = originX + (x + 0.5f) / ar * size;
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
            });
            // Pebbles and cobbles in the shallows, 0.3–9 m (thickest at 1–4 m), and outcrops of algae-grown rock in
            // the sand, 2–20 m: smaller clumps (≈ 20–90 m) of their own noise, so the sand, the seagrass, the pebbles
            // and the rock make a patchwork (2026-12-09, the user: "more variety under the water: pebbles, rocks")
            ulong sPeb = seed * 0xD6E8FEB86659FD93UL + 0x5EA4UL, sOut = seed * 0xA0761D6478BD642FUL + 0x5EA5UL;
            Parallel.For(0, ar, SailingGame.MapGen.MapThreads.Options, z =>
            {
                float wz = originZ + (z + 0.5f) / ar * size;
                for (int x = 0; x < ar; x++)
                {
                    if (need != null && !need[(z >> 6) * WorldTiles.Across + (x >> 6)]) { x |= 63; continue; }   // #375
                    float h = heights[z * (hr - 1) / ar, x * (hr - 1) / ar] * span + minH;
                    float depth = -h;
                    if (depth < 1.5f || depth > 20f) continue;
                    float wx = originX + (x + 0.5f) / ar * size;
                    // 2026-12-09 (no stones in the sand or the surf, CLAUDE.md): from 1.5 m down, fully from 2.5 m (was 0.3 / 1 m)
                    float band = Mathf.Clamp01((depth - 1.5f) / 1f) * Mathf.Clamp01((9f - depth) / 5f);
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
            });
        }

        /// <summary>Box blur along the rows, <paramref name="n"/> texels of <paramref name="layers"/> numbers each.</summary>
        static void BlurRows(float[] src, float[] dst, int n, int layers, int r)
        {
            float inv = 1f / (2 * r + 1);
            Parallel.For(0, n, SailingGame.MapGen.MapThreads.Options, () => new float[layers], (z, _, acc) =>
            {
                int row = z * n * layers;
                System.Array.Clear(acc, 0, layers);
                for (int k = -r; k <= r; k++)
                    for (int l = 0, at = row + Mathf.Clamp(k, 0, n - 1) * layers; l < layers; l++) acc[l] += src[at + l];
                for (int p = 0; p < n; p++)
                {
                    int to = row + p * layers, add = row + Mathf.Min(n - 1, p + r + 1) * layers, sub = row + Mathf.Max(0, p - r) * layers;
                    for (int l = 0; l < layers; l++)
                    {
                        dst[to + l] = acc[l] * inv;
                        acc[l] += src[add + l] - src[sub + l];
                    }
                }
                return acc;
            }, _ => { });
        }

        /// <summary>The same down the columns, by strips of them row after row, as they lie in memory.</summary>
        static void BlurColumns(float[] src, float[] dst, int n, int layers, int r)
        {
            const int Strip = 32;
            float inv = 1f / (2 * r + 1);
            Parallel.For(0, (n + Strip - 1) / Strip, SailingGame.MapGen.MapThreads.Options, s =>
            {
                int from = s * Strip * layers, wide = (Mathf.Min(n, (s + 1) * Strip) - s * Strip) * layers, row = n * layers;
                var acc = new float[wide];
                for (int k = -r; k <= r; k++)
                    for (int i = 0, at = Mathf.Clamp(k, 0, n - 1) * row + from; i < wide; i++) acc[i] += src[at + i];
                for (int p = 0; p < n; p++)
                {
                    int to = p * row + from, add = Mathf.Min(n - 1, p + r + 1) * row + from, sub = Mathf.Max(0, p - r) * row + from;
                    for (int i = 0; i < wide; i++)
                    {
                        dst[to + i] = acc[i] * inv;
                        acc[i] += src[add + i] - src[sub + i];
                    }
                }
            });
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
        /// The water map on the map's grid (16 m), 4 floats a vertex: ground height, distance to the nearest land, the
        /// sea-floor brightness (blurred over ~35 m like the sea-floor layers), the top of the land's plants
        /// (<see cref="AddCanopy"/>). <see cref="FineWater"/> makes the sea shader's texture from it.
        /// </summary>
        static float[] WaterMap(MapData map)
        {
            int res = map.resolution, n = res * res;
            var bright = new float[n];
            for (int k = 0; k < n; k++) bright[k] = map.biome[k] < BottomBrightness.Length ? BottomBrightness[map.biome[k]] : 0.45f;
            var tmp = new float[n];
            for (int pass = 0; pass < 2; pass++) { BoxBlur(bright, tmp, res, 3, true); BoxBlur(tmp, bright, res, 3, false); }

            var px = new float[n * 4];
            for (int k = 0; k < n; k++)
            {
                px[4 * k] = map.height[k];
                px[4 * k + 2] = bright[k];
                px[4 * k + 3] = map.height[k];   // the canopy's top, AddCanopy
            }
            return px;
        }

        /// <summary>
        /// The sea shader's water map at the heightmap's resolution (≈ 6.8 m), RGBA half: ground height (the fine
        /// heightmap itself), signed distance to the shore (m; negative on land), sea-floor brightness, top of the
        /// plants. 2026-12-09 (the user's "ladder on the water"): it used to be the 16 m grid, the distance a distance
        /// to whole land cells — the surf bands and the turquoise shallows ran in steps along the grid. Now the
        /// distance is exact to the cell and, right at the shore, comes from the height itself (height ÷ slope: where
        /// the ground crosses the sea level between samples), then is blurred a little; the shoreline is smooth.
        /// </summary>
        static ushort[] FineWater(float[] grid, MapData map, float[,] heights, float minH, float span, out int side)
        {
            using var own = new Reuse.Lot();
            int fr = side = heights.GetLength(0);
            int n = fr * fr, res = map.resolution;
            float fc = map.size / (fr - 1);
            var h = own.Of<float>(n);
            var land = own.Of<bool>(n);
            var sea = own.Of<bool>(n);
            bool anyLand = false, anySea = false;
            Parallel.For(0, fr, MapThreads.Options, z =>
            {
                for (int x = 0; x < fr; x++)
                {
                    int k = z * fr + x;
                    h[k] = heights[z, x] * span + minH;
                    land[k] = h[k] > 0f; sea[k] = !land[k];
                    if (land[k]) anyLand = true; else anySea = true;
                }
            });
            var sd = own.Of<float>(n);
            if (anyLand && anySea)
            {
                var toLand = own.Of<float>(n);
                var toSea = own.Of<float>(n);
                var near = own.Of<int>(n);
                // both fields at once (PLAN_Perf step 6), each with its own nearest-cell array
                var near2 = own.Of<int>(n);
                Parallel.Invoke(SailingGame.MapGen.MapThreads.Options, () => DistanceField.Compute(land, fr, toLand, near), () => DistanceField.Compute(sea, fr, toSea, near2));
                Parallel.For(0, fr, MapThreads.Options, z =>
                {
                    for (int x = 0; x < fr; x++)
                    {
                        int k = z * fr + x;
                        float d = (land[k] ? -(toSea[k] - 0.5f) : toLand[k] - 0.5f) * fc;
                        // right at the shore: where the ground crosses the sea level, from the height and its slope
                        float cells = Mathf.Abs(d) / fc;
                        if (cells < 3f)
                        {
                            int xl = System.Math.Max(0, x - 1), xh = System.Math.Min(fr - 1, x + 1);
                            int zl = System.Math.Max(0, z - 1), zh = System.Math.Min(fr - 1, z + 1);
                            float gx = (h[z * fr + xh] - h[z * fr + xl]) / ((xh - xl) * fc);
                            float gz = (h[zh * fr + x] - h[zl * fr + x]) / ((zh - zl) * fc);
                            float g = Mathf.Sqrt(gx * gx + gz * gz);
                            if (g > 0.004f)
                            {
                                float est = Mathf.Clamp(-h[k] / g, -3f * fc, 3f * fc);
                                d = Mathf.Lerp(est, d, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((cells - 1.5f) / 1.5f)));
                            }
                        }
                        sd[k] = d;
                    }
                });
                var tmp = own.Of<float>(n);
                for (int pass = 0; pass < 2; pass++) { BoxBlur(sd, tmp, fr, 1, true); BoxBlur(tmp, sd, fr, 1, false); }
            }
            else
                for (int k = 0; k < n; k++) sd[k] = anyLand ? -2000f : 2000f;

            var px = Reuse.Take<ushort>(n * 4);
            Parallel.For(0, fr, MapThreads.Options, z =>
            {
                float gzf = z * (float)(res - 1) / (fr - 1);
                int j = System.Math.Min((int)gzf, res - 2);
                float tz = gzf - j;
                for (int x = 0; x < fr; x++)
                {
                    float gxf = x * (float)(res - 1) / (fr - 1);
                    int i = System.Math.Min((int)gxf, res - 2);
                    float tx = gxf - i;
                    int g0 = j * res + i, g1 = g0 + 1, g2 = g0 + res, g3 = g2 + 1;
                    float Lerp4(int c) => (grid[4 * g0 + c] * (1f - tx) + grid[4 * g1 + c] * tx) * (1f - tz)
                                        + (grid[4 * g2 + c] * (1f - tx) + grid[4 * g3 + c] * tx) * tz;
                    int k = z * fr + x;
                    float above = System.Math.Max(0f, Lerp4(3) - System.Math.Max(0f, Lerp4(0)));   // the plants over the ground
                    px[4 * k] = FloatToHalf(h[k]);
                    px[4 * k + 1] = FloatToHalf(Mathf.Clamp(sd[k], -2000f, 2000f));
                    px[4 * k + 2] = FloatToHalf(Lerp4(2));
                    px[4 * k + 3] = FloatToHalf(h[k] > 0f ? h[k] + above : h[k]);
                }
            });
            return px;
        }

        /// <summary>
        /// The water map's 4th channel: the top of what stands on the land (the ground, or the crowns of the plants on
        /// it), m. The sea's mirror walks it, so the woods show in the water and not only the bare hills (2026-12-09,
        /// the user: "our terrain is not reflected, the water shows the sky"). The tallest plant in each cell, then
        /// averaged with the cells round it, so that a lone palm does not stand as a wall but a wood does.
        /// </summary>
        static void AddCanopy(float[] water, MapData map, IslandFlora.Data flora)
        {
            int res = map.resolution, n = res * res;
            var tall = new float[n];   // m above the ground
            if (flora != null)
                for (int q = 0; q < flora.items.Length; q++)
                {
                    var it = flora.items[q];
                    if (it.proto >= IslandFlora.RockBase) continue;
                    float hh = IslandFlora.ProtoHeight(it.proto) * it.scale * IslandFlora.SizeOf(it.id, it.proto);   // #333   // M19.24: every kind its own height
                    int i = Mathf.Clamp(Mathf.RoundToInt((it.x - map.origin) / map.cellSize), 0, res - 1);
                    int j = Mathf.Clamp(Mathf.RoundToInt((it.z - map.origin) / map.cellSize), 0, res - 1);
                    int k = j * res + i;
                    float above = it.y + hh - System.Math.Max(map.height[k], 0f);
                    if (above > tall[k]) tall[k] = above;
                }
            var tmp = new float[n];
            BoxBlur(tall, tmp, res, 1, true);
            BoxBlur(tmp, tall, res, 1, false);
            for (int k = 0; k < n; k++)
                water[4 * k + 3] = map.height[k] > 0f ? map.height[k] + tall[k] : map.height[k];
        }

        /// <summary>
        /// Ambient occlusion of the land, baked from the heightmap (PLAN_TerrainAAA 7.4, PLAN_MapGen next step 5;
        /// MECHANICS.md M19.11): how far each point lies below the mean of the ground round it, at three scales (≈ 40,
        /// 140 and 400 m) — valleys, gullies and the feet of walls are darker even under an overcast sky, ridges stay
        /// lit. Half the heightmap's resolution (≈ 13.7 m), RG8: R the occlusion (255 = open), G the island's rock
        /// (0 limestone, 128 basalt, 255 sandstone) — the shader puts that rock on walls too steep for sand (M19.12).
        /// </summary>
        /// <summary>
        /// M19.18 (the user: "when I turn the camera with the wheel held everything flickers, worst in the evening"): the
        /// terrain was lit by its mesh's vertex normals, and the mesh is the LOD's — when the camera moves the patches
        /// change their LOD, the slopes' normals jump, and under a low sun the light on them flickers (4× the patches since
        /// the 4097 heightmap, M19.17). The normals here are the full heightmap's, one per cell (its centre: the average of
        /// the cell's two edges each way), so the light stays put whatever the LOD; RG8 x and z, 0.5 = level.
        /// </summary>
        static byte[] Normals(float[,] heights, float span, float size, out int n)
        {
            int hr = heights.GetLength(0);
            n = hr - 1;
            int nn = n;
            var o = Reuse.Take<byte>(n * n * 2);
            float k = span / (size / n) * 0.5f;   // height units → rise per metre, halved for the two-edge average
            System.Threading.Tasks.Parallel.For(0, n, SailingGame.MapGen.MapThreads.Options, z =>
            {
                for (int x = 0; x < nn; x++)
                {
                    float h00 = heights[z, x], h10 = heights[z, x + 1], h01 = heights[z + 1, x], h11 = heights[z + 1, x + 1];
                    float dx = (h10 - h00 + h11 - h01) * k, dz = (h01 - h00 + h11 - h10) * k;
                    float inv = 1f / (float)System.Math.Sqrt(dx * dx + dz * dz + 1f);
                    int i = (z * nn + x) * 2;
                    o[i] = (byte)System.Math.Max(0, System.Math.Min(255, (int)System.Math.Round((-dx * inv * 0.5f + 0.5f) * 255f)));
                    o[i + 1] = (byte)System.Math.Max(0, System.Math.Min(255, (int)System.Math.Round((-dz * inv * 0.5f + 0.5f) * 255f)));
                }
            });
            return o;
        }

        const int SpotRes = 4096;

        /// <summary>#333 (the user: "a second, rough cascade of the trees' shadows — spots under them — to 500 m"): from above,
        /// a soft round spot at each crown, ≈ 2.5 m a texel. The ground reads it shifted from the sun, past where the trees
        /// cast real shadows (IslandTerrain.shader).</summary>
        static byte[] CrownSpots(MapData map, IslandFlora.Data flora, int drawn)
        {
            if (flora == null || SailingGame.Core.Looks.Off) return null;
            var o = Reuse.Take<byte>(SpotRes * SpotRes);
            float texel = map.size / SpotRes;
            for (int q = 0; q < flora.items.Length; q++)
            {
                var it = flora.items[q];
                if (it.proto >= IslandFlora.BushBase || it.share > drawn) continue;
                float r = IslandFlora.CrownRadius(it.proto) * it.scale * IslandFlora.SizeOf(it.id, it.proto) / texel;
                float cx = (it.x - map.origin) / texel - 0.5f, cz = (it.z - map.origin) / texel - 0.5f;
                int x0 = Mathf.Max(0, Mathf.CeilToInt(cx - r - 0.5f)), x1 = Mathf.Min(SpotRes - 1, Mathf.FloorToInt(cx + r + 0.5f));
                int z0 = Mathf.Max(0, Mathf.CeilToInt(cz - r - 0.5f)), z1 = Mathf.Min(SpotRes - 1, Mathf.FloorToInt(cz + r + 0.5f));
                for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float d = Mathf.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz));
                        byte v = (byte)(255f * Mathf.Clamp01(r + 0.5f - d));
                        int k = z * SpotRes + x;
                        if (v > o[k]) o[k] = v;
                    }
            }
            return o;
        }

        static byte[] AmbientOcclusion(float[,] heights, float minH, float span, MapData map, byte[] rockKind, IslandFlora.Data flora, float[] channel, out int side)
        {
            using var own = new Reuse.Lot();
            int hr = heights.GetLength(0);
            int n = side = (hr - 1) / 2 + 1;
            int cnt = n * n;
            var h = own.Of<float>(cnt);
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                    h[z * n + x] = System.Math.Max(0f, heights[System.Math.Min(hr - 1, z * 2), System.Math.Min(hr - 1, x * 2)] * span + minH);
            int[] radius = { 3, 10, 30 };
            float[] scale = { 5f, 14f, 35f }, weight = { 0.35f, 0.4f, 0.25f };
            var occ = own.Of<float>(cnt);
            var blur = own.Of<float>(cnt);
            var tmp = own.Of<float>(cnt);
            for (int r = 0; r < radius.Length; r++)
            {
                System.Array.Copy(h, blur, cnt);
                for (int pass = 0; pass < 2; pass++) { BoxBlur(blur, tmp, n, radius[r], true); BoxBlur(tmp, blur, n, radius[r], false); }
                for (int k = 0; k < cnt; k++)
                    occ[k] += weight[r] * Mathf.Clamp01((blur[k] - h[k]) / scale[r]);
            }
            // M19.24 (PLAN_TerrainAAA 9.6 / 4.2; the plan: "the ground under the forest is lit like a glade"): how much
            // of each texel the tree crowns cover — every tree a disc of its crown's radius × its scale, summed, ≤ 1,
            // blurred ±1 texel. B channel; the terrain shader darkens the ambient light under it everywhere and the sun
            // in dappled patches beyond the real shadows' reach
            var cover = own.Of<float>(cnt);
            if (flora != null)
            {
                float texel = map.size / (n - 1);
                for (int q = 0; q < flora.items.Length; q++)
                {
                    var it = flora.items[q];
                    if (it.proto >= IslandFlora.BushBase) continue;
                    float r = IslandFlora.CrownRadius(it.proto) * it.scale * IslandFlora.SizeOf(it.id, it.proto);   // #333
                    float cx = (it.x - map.origin) / texel, cz = (it.z - map.origin) / texel, rt = r / texel;
                    int x0 = Mathf.Max(0, Mathf.FloorToInt(cx - rt)), x1 = Mathf.Min(n - 1, Mathf.CeilToInt(cx + rt));
                    int z0 = Mathf.Max(0, Mathf.FloorToInt(cz - rt)), z1 = Mathf.Min(n - 1, Mathf.CeilToInt(cz + rt));
                    // area-weighted: a crown smaller than a texel adds its share of the texel
                    float share = Mathf.Min(1f, Mathf.PI * r * r / (texel * texel));
                    float sum = 0f;
                    for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++) sum += 1f;
                    float add = share * Mathf.Max(1f, Mathf.PI * rt * rt) / Mathf.Max(1f, sum);
                    for (int z = z0; z <= z1; z++)
                        for (int x = x0; x <= x1; x++) cover[z * n + x] += add;
                }
                for (int k = 0; k < cnt; k++) cover[k] = Mathf.Min(1f, cover[k]);
                BoxBlur(cover, tmp, n, 1, true); BoxBlur(tmp, cover, n, 1, false);
            }
            var o = Reuse.Take<byte>(cnt * 4);
            int res = map.resolution;
            // M19.29: channel A — how wet the ground is (128 = as before): the shader tints the green ground by it.
            // The map's moisture, wetter along the river courses; blended between the map's cells
            var moist = map.Moisture;
            float Wet(float fx, float fz)
            {
                if (moist == null) return 0.5f;
                int i0 = Mathf.Clamp((int)fx, 0, res - 2), j0 = Mathf.Clamp((int)fz, 0, res - 2);
                float tx = Mathf.Clamp01(fx - i0), tz = Mathf.Clamp01(fz - j0);
                float V(int q) => moist[q] + (channel != null ? 0.22f * channel[q] : 0f);
                int q0 = j0 * res + i0;
                return Mathf.Clamp01(Mathf.Lerp(Mathf.Lerp(V(q0), V(q0 + 1), tx), Mathf.Lerp(V(q0 + res), V(q0 + res + 1), tx), tz));
            }
            Parallel.For(0, n, MapThreads.Options, z =>
            {
                for (int x = 0; x < n; x++)
                {
                    int k = z * n + x;
                    o[4 * k] = (byte)Mathf.Clamp(Mathf.RoundToInt(255f * (1f - 0.75f * Mathf.SmoothStep(0f, 1f, occ[k]))), 0, 255);
                    int i = Mathf.Clamp(Mathf.RoundToInt(x * (float)(res - 1) / (n - 1)), 0, res - 1);
                    int j = Mathf.Clamp(Mathf.RoundToInt(z * (float)(res - 1) / (n - 1)), 0, res - 1);
                    byte kind = rockKind[j * res + i];
                    o[4 * k + 1] = kind == RockRelief.Basalt ? (byte)128 : kind == RockRelief.Sandstone ? (byte)255 : (byte)0;
                    o[4 * k + 2] = (byte)Mathf.Clamp(Mathf.RoundToInt(cover[k] * 255f), 0, 255);
                    o[4 * k + 3] = (byte)Mathf.RoundToInt(255f * Wet(x * (float)(res - 1) / (n - 1), z * (float)(res - 1) / (n - 1)));
                }
            });
            return o;
        }

        /// <summary>
        /// Bare tops on stacks and pillars (M19.15; the user: "the pillars with a green top — take it away, do it only very
        /// rarely"): a green cell (grass, forest) that falls away by ≥ 15 m on most sides within ≈ 50 m (≥ 60 % of the
        /// cells round it lower by that much) is a pillar's top and turns to rock — its trees go with it. One pillar in
        /// eight (by a hash of its place, ≈ 100 m patches) keeps its green.
        /// </summary>
        static void BareStackTops(MapData map, ulong seed)
        {
            int res = map.resolution, r = 3;
            var h = map.height;
            var bare = new List<int>();
            for (int j = r; j < res - r; j++)
                for (int i = r; i < res - r; i++)
                {
                    int k = j * res + i;
                    var b = (Biome)map.biome[k];
                    if (b != Biome.Grass && b != Biome.Forest) continue;
                    if (h[k] < 15f) continue;
                    int lower = 0, all = 0;
                    for (int dj = -r; dj <= r; dj++)
                        for (int di = -r; di <= r; di++)
                        {
                            if (di * di + dj * dj > r * r || (di == 0 && dj == 0)) continue;
                            all++;
                            if (h[k + dj * res + di] < h[k] - 15f) lower++;
                        }
                    if (lower < all * 0.6f) continue;
                    ulong hh = MapHash.Hash(seed + 977, (ulong)Mathf.FloorToInt(map.NodeX(i) / 6f) * 73856093UL ^ (ulong)Mathf.FloorToInt(map.NodeZ(j) / 6f) * 19349663UL);
                    if ((hh & 7) == 0) continue;   // one in eight stays green
                    bare.Add(k);
                }
            foreach (int k in bare) map.biome[k] = (byte)Biome.Rock;
        }

        /// <summary>
        /// How open to the waves each spot is (M19.13; the user's lagoon ringed by the same thick double band of surf as the
        /// open coast): the share of water within ≈ 1 km (box blur of the water mask, ±30 cells, twice; 25 % → closed, 52 % → open). The sea shader
        /// scales the surf by it — a closed bay almost calm, a headland in the open sea full.
        /// </summary>
        static byte[] Exposure(MapData map)
        {
            int res = map.resolution, n = res * res;
            var w = new float[n];
            for (int k = 0; k < n; k++) w[k] = map.height[k] <= 0f ? 1f : 0f;
            var tmp = new float[n];
            // ±30 cells twice (≈ 1 km): a straight open coast has ≈ 50–60 % water round it and must count as open (the
            // first try, ±15 cells and 0.5 → 0.9, took the surf off ordinary beaches), a lagoon ≈ 20–35 %
            for (int pass = 0; pass < 2; pass++) { BoxBlur(w, tmp, res, 30, true); BoxBlur(tmp, w, res, 30, false); }
            var o = new byte[n];
            for (int k = 0; k < n; k++)
                o[k] = (byte)Mathf.RoundToInt(255f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((w[k] - 0.25f) / 0.27f)));
            return o;
        }

        /// <summary>
        /// What the rivers and the falls of rock leave (PLAN_MapGen next step 4, PLAN_TerrainAAA 7.3; MECHANICS.md
        /// M19.11), per weight texel from the 16 m grid, bilinear:
        /// - river courses (the area draining through a cell, D8, from ≈ 25 cells): the light forest floor and the grass
        ///   give way to the dark dense forest, so every valley reads as a darker vein from the summit down;
        /// - scree at the foot of the walls (<see cref="IslandFlora.ScreeMap"/>): half the green there turns to the
        ///   island's rock (and IslandFlora strews boulders on it).
        /// </summary>
        static void ErosionLayers(float[,,] alpha, MapData map, byte[] rockKind, float[] scree, float[] channel, bool[] need = null)
        {
            int res = map.resolution;
            int ar = alpha.GetLength(0);
            float size = map.size;
            Parallel.For(0, ar, MapThreads.Options, z =>
            {
                float fz = ((z + 0.5f) / ar * size) / map.cellSize;
                int j = System.Math.Min((int)fz, res - 2);
                float tz = fz - j;
                for (int x = 0; x < ar; x++)
                {
                    if (need != null && !need[(z >> 6) * WorldTiles.Across + (x >> 6)]) { x |= 63; continue; }   // #375
                    float fx = ((x + 0.5f) / ar * size) / map.cellSize;
                    int i = System.Math.Min((int)fx, res - 2);
                    float tx = fx - i;
                    int k = j * res + i;
                    float Bi(float[] a) => (a[k] * (1f - tx) + a[k + 1] * tx) * (1f - tz) + (a[k + res] * (1f - tx) + a[k + res + 1] * tx) * tz;
                    float c = Bi(channel) * 0.85f;
                    if (c > 0.01f)
                    {
                        float m = (alpha[z, x, LLitter] + alpha[z, x, LGrass]) * c;
                        alpha[z, x, LLitter] *= 1f - c;
                        alpha[z, x, LGrass] *= 1f - c;
                        alpha[z, x, LForest] += m;
                    }
                    float s = Bi(scree) * 0.5f;
                    if (s > 0.01f)
                    {
                        float m = (alpha[z, x, LLitter] + alpha[z, x, LGrass] + alpha[z, x, LForest]) * s;
                        alpha[z, x, LLitter] *= 1f - s;
                        alpha[z, x, LGrass] *= 1f - s;
                        alpha[z, x, LForest] *= 1f - s;
                        alpha[z, x, RockLayer[System.Math.Min(rockKind[k], (byte)2)]] += m;
                    }
                }
            });
        }

        static void BoxBlur(float[] src, float[] dst, int n, int r, bool alongX)
        {
            // the lines side by side, the columns by 64 a row at a time (#379): each line's sums in the same order as one by one, the same numbers
            float inv = 1f / (2 * r + 1);
            void Each(int count, System.Action<int> body)
            {
                if (n >= 512) Parallel.For(0, count, MapThreads.Options, body);
                else for (int q = 0; q < count; q++) body(q);   // a tile's own, in a loop that is parallel already
            }
            if (alongX)
                Each(n, line =>
                {
                    int at = line * n;
                    float acc = 0f;
                    for (int k = -r; k <= r; k++) acc += src[at + System.Math.Max(0, System.Math.Min(n - 1, k))];
                    for (int p = 0; p < n; p++)
                    {
                        dst[at + p] = acc * inv;
                        acc += src[at + System.Math.Min(n - 1, p + r + 1)] - src[at + System.Math.Max(0, p - r)];
                    }
                });
            else
                Each((n + 63) / 64, block =>
                {
                    int x0 = block * 64, wide = System.Math.Min(64, n - x0);
                    var acc = new float[wide];
                    for (int k = -r; k <= r; k++)
                    {
                        int row = System.Math.Max(0, System.Math.Min(n - 1, k)) * n + x0;
                        for (int i = 0; i < wide; i++) acc[i] += src[row + i];
                    }
                    for (int p = 0; p < n; p++)
                    {
                        int to = p * n + x0, plus = System.Math.Min(n - 1, p + r + 1) * n + x0, less = System.Math.Max(0, p - r) * n + x0;
                        for (int i = 0; i < wide; i++)
                        {
                            float sum = acc[i];
                            dst[to + i] = sum * inv;
                            acc[i] = sum + (src[plus + i] - src[less + i]);
                        }
                    }
                });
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
            if (l == LRock) return RockLayer[rockKind < RockLayer.Length ? rockKind : 0];
            // the sand by the island's rock: black on basalt, golden on sandstone, white coral sand elsewhere
            if (l == LSand) return rockKind == RockRelief.Basalt ? LSandBlack : rockKind == RockRelief.Sandstone ? LSandGolden : LSand;
            return l;
        }

        /// <summary>
        /// Light patches in the green (2026-12-09, v11; the user: "more kinds of grass — this one everywhere is too dark";
        /// MECHANICS.md M19.9): a light forest floor (grass, small plants, dry leaves) takes up to 75 % of the forest's
        /// share and 55 % of the grass's in patches ≈ 40–250 m across (two noises, a ragged edge), ≈ a third of the green.
        /// </summary>
        static void GroundPatches(float[,,] alpha, float originX, float originZ, float size, ulong seed, bool[] need = null)
        {
            int ar = alpha.GetLength(0);
            ulong sBig = seed * 0x9E3779B97F4A7C15UL + 0x6A7DUL, sFine = seed * 0xBF58476D1CE4E5B9UL + 0x6A7EUL;
            Parallel.For(0, ar, MapThreads.Options, z =>
            {
                float wz = originZ + (z + 0.5f) / ar * size;
                for (int x = 0; x < ar; x++)
                {
                    if (need != null && !need[(z >> 6) * WorldTiles.Across + (x >> 6)]) { x |= 63; continue; }   // #375
                    float green = alpha[z, x, LForest] + alpha[z, x, LGrass];
                    if (green <= 0.01f) continue;
                    float wx = originX + (x + 0.5f) / ar * size;
                    float n = 0.7f * Noise2D.Fbm(sBig, wx / 240f, wz / 240f, 3) + 0.3f * Noise2D.Fbm(sFine, wx / 55f, wz / 55f, 2);
                    float p = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((n - 0.02f) / 0.22f));
                    if (p <= 0f) continue;
                    float f = alpha[z, x, LForest] * 0.75f * p, g = alpha[z, x, LGrass] * 0.55f * p;
                    alpha[z, x, LForest] -= f;
                    alpha[z, x, LGrass] -= g;
                    alpha[z, x, LLitter] += f + g;
                }
            });
        }

        /// <summary>
        /// Glades in the forest (M19.24, PLAN_TerrainAAA 10.3): where the forest's density mask
        /// (<see cref="IslandFlora.ForestCover"/>, the same the trees take) is low, a dry wood's floor turns to grass;
        /// a wet wood's glade keeps its dark forest floor under undergrowth (#295; was grass 60 % and light litter 40 %).
        /// </summary>
        static void Glades(float[,,] alpha, MapData map, bool[] need = null)
        {
            int ar = alpha.GetLength(0);
            ulong fs = IslandFlora.FloraSeed(map);
            float size = map.size;
            var moist = map.Moisture;
            System.Threading.Tasks.Parallel.For(0, ar, SailingGame.MapGen.MapThreads.Options, z =>
            {
                float wz = map.origin + (z + 0.5f) / ar * size;
                for (int x = 0; x < ar; x++)
                {
                    if (need != null && !need[(z >> 6) * WorldTiles.Across + (x >> 6)]) { x |= 63; continue; }   // #375
                    float f = alpha[z, x, LForest];
                    if (f <= 0.01f) continue;
                    float wx = map.origin + (x + 0.5f) / ar * size;
                    // M19.29: the forest is thinner where the land is dry (the same factor thins the trees), and what
                    // opens there is grass, hardly any forest litter
                    float mo = moist != null ? moist[Mathf.Clamp((int)((wz - map.origin) / map.cellSize), 0, map.resolution - 1) * map.resolution
                                                     + Mathf.Clamp((int)((wx - map.origin) / map.cellSize), 0, map.resolution - 1)] : 0.5f;
                    float open = 1f - Mathf.Clamp01(IslandFlora.ForestCover(fs, wx + map.noiseX, wz + map.noiseZ, mo) / 0.85f);
                    if (open <= 0.01f) continue;
                    // #295 (the user: «undergrowth instead of the light grass»): a glade in a wet wood keeps the dark
                    // forest floor under its undergrowth — only 15 % turns to grass (was 60 %, the rest light litter: the
                    // glades read as lawns on every wooded slope); a dry wood still opens to grass (90 %, M19.29)
                    float m = f * open;
                    float toGrass = Mathf.Lerp(0.9f, 0.15f, Mathf.Clamp01(mo * 2f));
                    alpha[z, x, LForest] -= m * toGrass;
                    alpha[z, x, LGrass] += m * toGrass;
                }
            });
        }

        /// <summary>
        /// The island's sand (black on basalt, golden on sandstone) down to 3 m under the water, white coral sand from
        /// 10 m down, a smooth blend between — by the fine heightmap, per texel (MECHANICS.md M19.6 "Beaches").
        /// 2026-12-09, the user's "staircase": the sand kind used to come per 16 m map cell with a hard cut at −6 m,
        /// and the line between golden and white sand followed the grid.
        /// </summary>
        static void SandByDepth(float[,,] alpha, float[,] heights, float minH, float span, MapData map, byte[] rockKind, ulong seed, bool[] need = null)
        {
            int ar = alpha.GetLength(0), hr = heights.GetLength(0), res = map.resolution;
            float size = map.size;
            Parallel.For(0, ar, MapThreads.Options, z =>
            {
                int j = System.Math.Min(res - 1, (int)(((z + 0.5f) / ar * size) / map.cellSize + 0.5f));
                float wz = map.origin + (z + 0.5f) / ar * size;
                for (int x = 0; x < ar; x++)
                {
                    if (need != null && !need[(z >> 6) * WorldTiles.Across + (x >> 6)]) { x |= 63; continue; }   // #375
                    float sand = alpha[z, x, LSand] + alpha[z, x, LSandBlack] + alpha[z, x, LSandGolden];
                    if (sand <= 0f) continue;
                    int i = System.Math.Min(res - 1, (int)(((x + 0.5f) / ar * size) / map.cellSize + 0.5f));
                    byte kind = rockKind[j * res + i];
                    float h = heights[z * (hr - 1) / ar, x * (hr - 1) / ar] * span + minH;
                    float own = kind == RockRelief.Limestone ? 0f : Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((h + 10f) / 7f));
                    alpha[z, x, LSand] = sand * (1f - own);
                    // M19.17 (the user: "forbid the volcanic rock turning into sand — the texture is fine, but somewhere in
                    // the mountains or a crater"): no black sand on the beaches at all; basalt islands' beaches are golden.
                    // The black volcanic ground lies up on the volcanoes (VolcanicGround)
                    alpha[z, x, LSandBlack] = 0f;
                    alpha[z, x, LSandGolden] = kind == RockRelief.Sandstone || kind == RockRelief.Basalt ? sand * own : 0f;
                }
            });
        }

        /// <summary>
        /// 2026-12-10 (the user: "in a volcano's mouth there should be no trees, surely?"): how bare of plants each map
        /// cell of a volcano is, 0…1 — the black ash ground of VolcanicGround (the same formula and noise: where it lies
        /// fully, nothing grows) and the whole crater (Island.LandHeight: inside crater · 0.85 · radius of the cone's
        /// centre; its floor can lie below where the ash starts), fading over a rim 15 % of the crater wide.
        /// Null when the map has no volcano. IslandFlora.Scatter and the grass near the camera read it.
        /// </summary>
        public static float[] VolcanoBare(MapData map, ulong seed)
        {
            int ni = map.islands.Count;
            bool any = false;
            for (int q = 0; q < ni; q++) any |= map.islands[q].crater > 0f;
            if (!any) return null;
            int res = map.resolution;
            var owner = new short[res * res];
            var top = new float[ni];
            Parallel.For(0, res, MapThreads.Options, row =>
            {
              for (int k = row * res; k < (row + 1) * res; k++)
              {
                if (map.height[k] <= 0f) { owner[k] = -1; continue; }
                float x = map.WorldX(k % res), z = map.WorldZ(k / res), best = float.MaxValue;
                short o = -1;
                for (int q = 0; q < ni; q++)
                {
                    var isl = map.islands[q];
                    float dx = x - isl.x, dz = z - isl.z, d = (dx * dx + dz * dz) / Mathf.Max(1f, isl.radius * isl.radius);
                    if (d < best) { best = d; o = (short)q; }
                }
                owner[k] = o;
              }
            });
            for (int k = 0; k < owner.Length; k++) if (owner[k] >= 0 && map.height[k] > top[owner[k]]) top[owner[k]] = map.height[k];
            for (int q = 0; q < ni; q++) if (map.islands[q].top > 0f) top[q] = map.islands[q].top;
            ulong sBig = seed * 0x9E3779B97F4A7C15UL + 0x7A11UL, sFine = seed * 0xC2B2AE3D27D4EB4FUL + 0x7A12UL;
            var bare = new float[res * res];
            System.Threading.Tasks.Parallel.For(0, res, SailingGame.MapGen.MapThreads.Options, j =>
            {
                for (int i = 0; i < res; i++)
                {
                    int k = j * res + i, o = owner[k];
                    if (o < 0) continue;
                    var isl = map.islands[o];
                    if (isl.crater <= 0f) continue;
                    float wx = map.WorldX(i), wz = map.WorldZ(j), h = map.height[k], b = 0f;
                    if (top[o] >= 60f && h >= 40f)
                    {
                        float px = wx + map.noiseX, pz = wz + map.noiseZ, n = 0.7f * Noise2D.Fbm(sBig, px / 90f, pz / 90f, 2) + 0.3f * Noise2D.Fbm(sFine, px / 25f, pz / 25f, 2);
                        b = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((h / top[o] - 0.55f + 0.2f * n) / 0.17f));
                    }
                    float dr = Mathf.Sqrt((wx - isl.x) * (wx - isl.x) + (wz - isl.z) * (wz - isl.z)) / Mathf.Max(isl.radius * 0.85f, 1f);
                    b = Mathf.Max(b, 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((dr - isl.crater) / (0.15f * isl.crater))));
                    bare[k] = b;
                }
            });
            return bare;
        }

        /// <summary>
        /// M19.17: black volcanic ground (ash and cinders — the Sand_Black texture) up on the volcanoes: the crater and the
        /// top of the cone, from ≈ 55 % of the volcano's height (fully from ≈ 72 %), in ragged patches (≈ 90 m and 25 m
        /// noise). It takes over the bare rock and the grass and half the forest; never near the sea (above 40 m), so it
        /// never meets a beach. Steep faces stay rock (the shader turns soft layers on walls to the island's rock).
        /// </summary>
        static void VolcanicGround(float[,,] alpha, float[,] heights, float minH, float span, MapData map, ulong seed, bool[] need = null)
        {
            int ni = map.islands.Count;
            bool any = false;
            for (int q = 0; q < ni; q++) any |= map.islands[q].crater > 0f;
            if (!any) return;
            int res = map.resolution, ar = alpha.GetLength(0), hr = heights.GetLength(0);
            // each cell's island (nearest centre, scaled by the radius, as RockKindMap) and each volcano's top
            var owner = new short[res * res];
            var top = new float[ni];
            Parallel.For(0, res, MapThreads.Options, row =>
            {
              for (int k = row * res; k < (row + 1) * res; k++)
              {
                if (map.height[k] <= 0f) { owner[k] = -1; continue; }
                float x = map.WorldX(k % res), z = map.WorldZ(k / res), best = float.MaxValue;
                short o = -1;
                for (int q = 0; q < ni; q++)
                {
                    var isl = map.islands[q];
                    float dx = x - isl.x, dz = z - isl.z, d = (dx * dx + dz * dz) / Mathf.Max(1f, isl.radius * isl.radius);
                    if (d < best) { best = d; o = (short)q; }
                }
                owner[k] = o;
              }
            });
            for (int k = 0; k < owner.Length; k++) if (owner[k] >= 0 && map.height[k] > top[owner[k]]) top[owner[k]] = map.height[k];
            ulong sBig = seed * 0x9E3779B97F4A7C15UL + 0x7A11UL, sFine = seed * 0xC2B2AE3D27D4EB4FUL + 0x7A12UL;
            Parallel.For(0, ar, MapThreads.Options, z =>
            {
                float wz = map.origin + (z + 0.5f) / ar * map.size;
                int j = System.Math.Min(res - 1, (int)((wz - map.origin) / map.cellSize + 0.5f));
                for (int x = 0; x < ar; x++)
                {
                    if (need != null && !need[(z >> 6) * WorldTiles.Across + (x >> 6)]) { x |= 63; continue; }   // #375
                    float wx = map.origin + (x + 0.5f) / ar * map.size;
                    int i = System.Math.Min(res - 1, (int)((wx - map.origin) / map.cellSize + 0.5f));
                    int o = owner[j * res + i];
                    if (o < 0 || map.islands[o].crater <= 0f || top[o] < 60f) continue;
                    float h = heights[z * (hr - 1) / ar, x * (hr - 1) / ar] * span + minH;
                    if (h < 40f) continue;
                    float rel = h / top[o];
                    float px = wx + map.noiseX, pz = wz + map.noiseZ, n = 0.7f * Noise2D.Fbm(sBig, px / 90f, pz / 90f, 2) + 0.3f * Noise2D.Fbm(sFine, px / 25f, pz / 25f, 2);
                    float a = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((rel - 0.55f + 0.2f * n) / 0.17f));
                    // 2026-12-10: the whole crater too (its floor can lie below where the ash starts), as VolcanoBare
                    var isl = map.islands[o];
                    float dr = Mathf.Sqrt((wx - isl.x) * (wx - isl.x) + (wz - isl.z) * (wz - isl.z)) / Mathf.Max(isl.radius * 0.85f, 1f);
                    a = Mathf.Max(a, 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((dr - isl.crater) / (0.15f * isl.crater)))) * 0.95f;
                    if (a <= 0f) continue;
                    float moved = 0f;
                    for (int l = 0; l < LayerCount; l++)
                    {
                        // (2026-12-10: the forest goes fully too — no trees grow in the ash any more, IslandFlora.Scatter)
                        float share = l == LBasalt || l == LGrass || l == LLitter || l == LForest ? a : 0f;
                        float m = alpha[z, x, l] * share;
                        alpha[z, x, l] -= m; moved += m;
                    }
                    alpha[z, x, LSandBlack] += moved;
                }
            });
        }

        /// <summary>The trees, bushes and rocks (M19.6) on the same object; null = bare islands.</summary>
        IslandFlora Flora => flora != null ? flora : (flora = GetComponent<IslandFlora>());
        IslandFlora flora;

        // ------------------------------------------------------------------ terrain

        void Apply(Built b)
        {
            if (b == null) return;
            ClearHarbors();
            if (SailingGame.AI.ArenaRunner.On) activeBuild = b;
            StopSailing();
            rockSkin?.Free();
            rockSkin = null;
            if (b.map.ice != null) { ApplyIce(b); return; }
            if (b.map.world && UsesTiles()) { ShowFirst(b); return; }
            var t = Stopwatch.StartNew();
            var lap = new System.Text.StringBuilder();
            long lapAt = 0;
            void Lap(string n) { lap.Append($"{n} {t.ElapsedMilliseconds - lapAt}; "); lapAt = t.ElapsedMilliseconds; }
            Map = b.map;
            lastSeed = b.map.seed;
            nav = b.nav; navRes = b.navRes; navCell = b.navCell;   // M6.13: the bots' sea chart (null: they read the 16 m map)
            fine = b.fine; fineRes = b.fineRes; fineBase = b.minH; fineSpan = b.maxH - b.minH;
            if (LogicOnly)
            {
                if (terrain != null) terrain.gameObject.SetActive(false);
                Debug.Log($"[Map] seed {lastSeed} made in {b.seconds:F2} s (worker), rules only: the 16 m map and the sea chart {navRes}² of {navCell:F1} m; stages: {b.stages}");
                return;
            }
            WearRocks(b, null);
            EnsureLayers();
            if (data == null)
            {
                data = new TerrainData { name = "Islands" };
                if (!Application.isPlaying) data.hideFlags = HideFlags.DontSave;
            }
            // the same resolution as the last map: not set again (it reallocates the 4097² heightmap; ~0.1 s of the start).
            // The map's own: the main menu's small map has fewer samples (M11.8)
            int hr = b.heights.GetLength(0);
            if (data.heightmapResolution != hr) data.heightmapResolution = hr;
            data.size = new Vector3(Map.size, b.maxH - b.minH, Map.size);
            Lap("layers+size");
            data.SetHeights(0, 0, b.heights);
            Lap("SetHeights");
            bool custom = UseCustomShader();
            if (custom)
            {
                // The weights live in our control array; the Terrain gets one layer and is drawn in one pass
                data.terrainLayers = new[] { layers[0] };
                data.alphamapResolution = 16;
                var one = new float[16, 16, 1];
                for (int z = 0; z < 16; z++) for (int x = 0; x < 16; x++) one[z, x, 0] = 1f;
                data.SetAlphamaps(0, 0, one);
            }
            else
            {
                data.terrainLayers = layers;
                b.alpha ??= AlphaFromControl(b.control);   // a map from the cache keeps the packed weights only (M11.9)
                data.alphamapResolution = b.alpha.GetLength(0);
                data.SetAlphamaps(0, 0, b.alpha);
            }
            data.baseMapResolution = 1024;
            terrainBaseY = b.minH;

            if (terrain == null)
            {
                var go = new GameObject("Islands Terrain");
                if (!Application.isPlaying) go.hideFlags = HideFlags.DontSave;
                go.transform.SetParent(transform, false);
                terrain = go.AddComponent<Terrain>();
            }
            Lap("alphamaps");
            terrain.gameObject.SetActive(true);   // put away in a battle in the ice
            terrain.terrainData = data;
            Lap("terrainData");
            if (custom) terrain.materialTemplate = CustomMaterial(b);
            else if (terrainMaterial != null) terrain.materialTemplate = terrainMaterial;
            Lap("material");
            ApplyPixelError();
            // Never the far 'basemap' shader: in the build the land beyond its distance (was 2500 m) was not drawn and the
            // trees on it hung in the air (user's screenshot 2026-12-09). The full shader everywhere, the LOD stays.
            terrain.basemapDistance = 100000f;
            // Instanced (M19.19, 2026-12-10: the classic path drew the 4097 terrain in ~880 draw calls, ≈ 0.6 ms a frame,
            // the biggest part in the perf sweep). It was off since 2026-12-09: the instanced terrain's own normal map came
            // out flat in the build; our shader takes its normals from IslandMap.Normals instead (M19.18). Without the
            // custom shader (no _LandNrm) the classic path stays
            terrain.drawInstanced = custom;
            terrain.drawTreesAndFoliage = false;
            terrain.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            land = new LandGround(terrain);

            int res = b.waterRes;
            waterRes = res;
            if (waterTex == null || waterTex.width != res)
            {
                if (waterTex != null) DestroyImmediate(waterTex);
                waterTex = new Texture2D(res, res, TextureFormat.RGBAHalf, false, true)
                {
                    name = "Island Water Map", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.DontSave,
                };
            }
            SetMirrorMax(b);
            waterTex.SetPixelData(b.water, 0);
            waterTex.Apply(false, false);
            zoneExposure = b.exposure;
            RebakeZones();   // #164: openness + the sea's zones in one texture (M8.12)

            Lap("water+exposure");
            SetHudMinimap(b);
            Lap("minimaps");
            if (Flora != null) Flora.SetData(b.flora);
            Lap("flora");
            Debug.Log($"[Map] seed {lastSeed} made in {b.seconds:F2} s (worker), terrain set in {t.ElapsedMilliseconds} ms" +
                      (b.flora != null ? $"; flora {b.flora.items.Length}: palms {b.flora.palms}, trees {b.flora.trees}, bushes {b.flora.bushes} (the wood's fringe {b.flora.fringe}), rocks {b.flora.rocks}, palm grounds {b.flora.palmGrounds}, corals {b.flora.corals} ({b.flora.reefObstacles.Count} obstacles), needles cut {b.needles}; " +
                                         $"kinds coconut/broadleaf/fan/pandanus/umbrella/cloud/casuarina {string.Join("/", b.flora.kinds)}" : "") +
                      $"; stages: {b.stages}");
            if (!string.IsNullOrEmpty(b.subTimes)) Debug.Log($"[Map] passes, ms: {b.subTimes}");
            Debug.Log($"[Map] main thread, ms: {lap}");
        }

        void EnsureLayers() { if (layers == null) layers = UsableAssets() ? layerAssets : MakeLayers(); }

        float terrainBaseY;

        /// <summary>How much each layer's own height wins over its weight in the custom shader's height blend
        /// (layer order as <see cref="LayerCount"/>): stones and rock stand out, sand and mud fill in.</summary>
        static readonly float[] HeightBlend = { 0.35f, 0.6f, 0.6f, 0.9f, 0.6f, 0.8f, 0.9f, 0.7f, 1f, 0.9f,
                                                0.35f, 0.35f, 1f, 0.3f, 0.9f,     // black, golden, shingle, wet, beachrock
                                                0.6f };                           // light forest floor

        /// <summary>How much of each layer's large-scale structure (patches a few metres across, which repeat every
        /// tile) the custom shader takes out (MECHANICS.md M19.6 "Anti-tiling"): the undergrowth and grass, whose patches
        /// read as a pattern from afar (2026-12-09, the user); sand, stones and rock keep theirs.</summary>
        static readonly float[] Flatten = { 0f, 0.7f, 0.9f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0.6f, 0f, 0f, 0f, 0f, 0.7f };

        /// <summary>How much each layer is smoothed far away (its albedo toward its mean colour, its normal flat, from
        /// 40 to 300 m): the pebbly black sand is pretty close up and a speckled mess from afar (2026-12-09, the user).</summary>
        static readonly float[] FarSmooth = { 0f, 0f, 0.6f, 0f, 0f, 0f, 0f, 0f, 0.5f, 0f, 0.85f, 0f, 0.6f, 0f, 0f, 0.3f };   // M19.17: forest floor 0.6, light floor 0.3 — their ferns repeated from the air

        Material customInstance;
        Texture2DArray controlTex;
        static readonly int ControlArrId = Shader.PropertyToID("_ControlArr"), ControlUvId = Shader.PropertyToID("_ControlUV"),
            LayerStId = Shader.PropertyToID("_LayerST"), LayerTintId = Shader.PropertyToID("_LayerTint"),
            BlendDepthId = Shader.PropertyToID("_BlendDepth"), BorderWarpId = Shader.PropertyToID("_BorderWarp"), AlbedoArrId = Shader.PropertyToID("_AlbedoArr");

        /// <summary>The custom one-pass shader is used: its material has the texture arrays, the layers are the
        /// ComfyUI ones and -terrainLegacy is not on the command line.</summary>
        bool UseCustomShader() =>
            customTerrainMaterial != null && customTerrainMaterial.GetTexture(AlbedoArrId) != null && layers == layerAssets
            && System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-terrainLegacy") < 0;

        /// <summary>The runtime copy of the custom material with this map's control array and the layers' settings.</summary>
        Material CustomMaterial(Built b)
        {
            if (customInstance == null)
            {
                customInstance = new Material(customTerrainMaterial) { name = "Islands Terrain (runtime)", hideFlags = HideFlags.DontSave, enableInstancing = true };
                Core.LandDepth.Take(customInstance);
            }
            if (skin == null)
            {
                int ar = b.alpha != null ? b.alpha.GetLength(0) : b.control != null ? ControlRes(b.control) : alphamapResolution;   // the map's own (the menu's is smaller; a cached one has no alpha)
                if (controlTex == null || controlTex.width != ar)
                {
                    if (controlTex != null) DestroyImmediate(controlTex);
                    controlTex = new Texture2DArray(ar, ar, ControlSlices, TextureFormat.RGBA32, true, true)
                    {
                        name = "Islands Terrain Control", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                        hideFlags = HideFlags.DontSave,
                    };
                }
                int plane = ar * ar * 4;
                for (int s = 0; s < ControlSlices; s++) controlTex.SetPixelData(b.control, 0, s, s * plane);
                controlTex.Apply(true, false);
            }

            var st = new Vector4[16];
            var tint = new Vector4[16];
            for (int l = 0; l < layers.Length && l < 16; l++)
            {
                var L = layers[l];
                st[l] = new Vector4(1f / Mathf.Max(0.1f, L.tileSize.x), L.normalScale, L.smoothness, l < HeightBlend.Length ? HeightBlend[l] : 0.6f);
                tint[l] = L.diffuseRemapMax;
                if (l == 3 || l == 6) tint[l] = Vector4.Scale(tint[l], l == 3 ? LimestoneTone : BasaltTone);
                if (l == 2) tint[l] = Vector4.Scale(tint[l], ForestFloorTone);
                tint[l].w = l < Flatten.Length ? Flatten[l] : 0f;
            }
            // M19.21/M19.23: the layers' other textures, if the arrays have them (_LayerAlt x: first slice, −1 none;
            // y: how many); _AltTint: each such slice's tint, by the slice
            var alt = new Vector4[16];
            var altTint = new Vector4[16];
            for (int l = 0; l < 16; l++) alt[l] = new Vector4(-1f, 0f, 0f, 0f);
            if (customInstance.GetTexture(AlbedoArrId) is Texture2DArray arr && arr.depth >= LayerCount
                && System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-noRockAlt") < 0)
                for (int i = 0; i < LayerAlts.Length && i < AltSlices.Length; i++)
                {
                    int l = LayerAlts[i].layer;
                    if (alt[l].x < 0f) alt[l] = new Vector4(AltSlices[i], 1f, 0f, 0f); else alt[l].y += 1f;
                    altTint[AltSlices[i]] = new Vector4(LayerAlts[i].tint.x, LayerAlts[i].tint.y, LayerAlts[i].tint.z, 1f);
                }
            customInstance.SetVectorArray("_LayerAlt", alt);
            customInstance.SetVectorArray("_AltTint", altTint);
            Shader.SetGlobalVectorArray("_IslandLayerAlt", alt);
            Shader.SetGlobalVectorArray("_IslandAltTint", altTint);
            if (skin == null && b.spots != null)
            {
                if (spotTex == null)
                    spotTex = new Texture2D(SpotRes, SpotRes, TextureFormat.R8, true, true) { name = "Tree spots", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.DontSave };
                spotTex.SetPixelData(b.spots, 0);
                spotTex.Apply(true, false);
                spotsDrawn = b.spotsDrawn;
            }
            if (skin == null && b.ao != null)
            {
                if (aoTex == null || aoTex.width != b.aoRes)
                {
                    if (aoTex != null) DestroyImmediate(aoTex);
                    aoTex = new Texture2D(b.aoRes, b.aoRes, TextureFormat.RGBA32, true, true)   // M19.24: B = crowns' cover
                    {
                        name = "Islands Terrain AO", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
                        hideFlags = HideFlags.DontSave,
                    };
                }
                aoTex.SetPixelData(b.ao, 0);
                aoTex.Apply(true, false);
            }
            if (skin == null && b.nrm != null)
            {
                if (nrmTex == null || nrmTex.width != b.nrmRes)
                {
                    if (nrmTex != null) DestroyImmediate(nrmTex);
                    nrmTex = new Texture2D(b.nrmRes, b.nrmRes, TextureFormat.RG16, true, true)
                    {
                        name = "Islands Terrain Normals", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear,
                        anisoLevel = 4, hideFlags = HideFlags.DontSave,
                    };
                }
                nrmTex.SetPixelData(b.nrm, 0);
                nrmTex.Apply(true, false);
            }
            var farSmooth = new Vector4[16];
            for (int l = 0; l < 16; l++) farSmooth[l] = new Vector4(l < FarSmooth.Length ? FarSmooth[l] : 0f, 0f, 0f, 0f);
            customInstance.SetVectorArray("_LayerFar", farSmooth);
            customInstance.SetVector(ControlUvId, new Vector4(1f / Map.size, 1f / Map.size, 0f, 0f));
            // the woods' picture for the forest density "none" (IslandTerrain.shader); switched by IslandFlora with the density
            foreach (string part in new[] { "", "Shape", "Queue" })
                if (Resources.Load<Texture2DArray>("FarWoods" + (part == "" ? "Color" : part)) is { } picture) Shader.SetGlobalTexture("_FarWoods" + part, picture);
            customInstance.SetVectorArray(LayerStId, st);
            customInstance.SetVectorArray(LayerTintId, tint);
            customInstance.SetFloat(BlendDepthId, heightBlendDepth);
            customInstance.SetVector(BorderWarpId, borderWarp);
            // the cliff masses (IslandCliff.shader) read the same textures, tiles and tints: one rock with the terrain
            Shader.SetGlobalTexture("_IslandAlbedoArr", customInstance.GetTexture("_AlbedoArr"));
            Shader.SetGlobalTexture("_IslandNormalArr", customInstance.GetTexture("_NormalArr"));
            Shader.SetGlobalVectorArray("_IslandLayerST", st);
            Shader.SetGlobalVectorArray("_IslandLayerTint", tint);
            var foreign = ForeignTints(tint);
            customInstance.SetVectorArray("_ForeignK", foreign);
            Shader.SetGlobalVectorArray("_IslandForeignK", foreign);
            Shader.SetGlobalVector("_IslandMacroVar", customInstance.GetVector("_MacroVar"));
            Shader.SetGlobalVector("_LandHaze", LandHaze);   // M19.18: WeatherFog.hlsl LandFog
            WearTextures();
            return customInstance;
        }

        /// <summary>The map's own textures into the land's material and to the shaders that read them besides.</summary>
        void WearTextures()
        {
            Texture ao = skin != null ? skin.shade : aoTex, nrm = skin != null ? skin.normals : nrmTex, spots = skin != null ? skin.spots : spotTex;
            customInstance.SetTexture(ControlArrId, skin != null ? skin.control : controlTex);
            if (ao != null)
            {
                customInstance.SetTexture("_AOTex", ao);
                // M19.29: the texture's alpha is the ground's moisture — switch the tint on (0 without the texture)
                customInstance.SetVector("_Eco", new Vector4(noEco ? 0f : 1f, noEco ? 0f : 1f, 0f, 0f));
                customInstance.SetVector("_CanopyShade", CanopyShade);
            }
            if (nrm != null)
            {
                customInstance.SetTexture("_LandNrm", nrm);
                Shader.SetGlobalTexture("_MirrorLandNrm", nrm);   // #294: the islands' shape in the sea's mirror
                customInstance.SetFloat("_LandNrmOn", 1f);
            }
            Shader.SetGlobalTexture("_TreeSpots", spots != null ? spots : Texture2D.blackTexture);
            Shader.SetGlobalTexture("_IslandAOTex", ao != null ? ao : Texture2D.whiteTexture);
            Vector4 aoStr = customInstance.GetVector("_AOStrength");
            Shader.SetGlobalVector("_IslandAOParams", new Vector4(ao != null ? 1f / Map.size : 0f, aoStr.x, aoStr.y, 0f));
        }

        void PlaceTerrain()
        {
            if (Map != null && Map.ice != null) { PushWater(); return; }
            if (land == null || Map == null) return;
            // Unity Terrain can't rotate: the map keeps its axes, only its position follows the battle
            if (land.Whole != null) terrain.transform.position = new Vector3(Offset.x + Map.origin, terrainBaseY, Offset.z + Map.origin);
            Vector3 corner = land.Place;
            Shader.SetGlobalVector("_IslandMapOrigin", corner);   // the land's shaders: the map's coordinates
            // #354: where the patterns are taken from; on a battle map from the map's corner, as ever
            var inWorld = new Vector3(Map.noiseX - Offset.x, 0f, Map.noiseZ - Offset.z);
            Shader.SetGlobalVector("_SceneWorld", Map.world ? new Vector4(inWorld.x, 0f, inWorld.z, 1f) : Vector4.zero);
            Shader.SetGlobalVector("_LandWorld", Map.world ? (Vector4)(corner + inWorld) : Vector4.zero);
            Shader.SetGlobalTexture("_LandHeights", land.Heights);
            Shader.SetGlobalVector("_LandHeightsInfo", new Vector4((land.Samples - 1) / Map.size, 1f / land.Samples, land.Size.y * LandGround.HeightUnit, 0f));
            if (Flora != null && land.Whole != null) Flora.Place(Offset);
            PushWater();
        }

        /// <summary>The water map and where it lies, for the sea shader (OceanCommon.hlsl, OceanIsland*).</summary>
        void PushWater()
        {
            Texture sea = skin != null ? skin.water : waterTex, zones = skin != null ? skin.zones : exposureTex;
            bool on = Map != null && Map.ice == null && sea != null;
            if (on)
            {
                Shader.SetGlobalTexture(WaterTexId, sea);
                Shader.SetGlobalTexture("_IslandExposureTex", zones != null ? zones : OpenSeaZones());
                Shader.SetGlobalVector(WaterParamsId, new Vector4(Offset.x + Map.origin, Offset.z + Map.origin, (waterRes - 1) / Map.size, waterRes));
            }
            Shader.SetGlobalVector(WaterParams2Id, new Vector4(on ? 1f : 0f, Mathf.Max(waveCalmDepth, 0.01f), waveScaleAtShore, Mathf.Max(waveZeroDepth, 0.01f)));
            PushMirror(on);
            PushSeabedCut();
        }

        /// <summary>
        /// What the sea's mirror marches (Ocean.shader, MECHANICS M19.6 / M21.6): the islands' own water map (top of the land
        /// and its plants in .w, distance to the shore in .y), or in the north the icebergs' (.x, .y). Info: x = on,
        /// y = ice (its colour), z = 1 when the top is in .x.
        /// </summary>
        void PushMirror(bool islands)
        {
            bool ice = !islands && Map != null && Map.ice != null && iceMirrorTex != null;
            if (islands || ice)
            {
                Texture tex = !islands ? iceMirrorTex : skin != null ? skin.water : waterTex;
                int res = islands ? waterRes : iceMirrorRes;
                Shader.SetGlobalTexture(MirrorTexId, tex);
                Shader.SetGlobalVector(MirrorParamsId, new Vector4(Offset.x + Map.origin, Offset.z + Map.origin, (res - 1) / Map.size, res));
            }
            Texture highest = skin != null ? skin.tops : mirrorMaxTex;
            bool tops = (islands || ice) && highest != null;
            if (tops) Shader.SetGlobalTexture(MirrorMaxTexId, highest);
            Shader.SetGlobalVector(MirrorMaxInfoId, tops ? new Vector4(1f, highest.mipmapCount - 1, highest.width, 0f) : Vector4.zero);
            Shader.SetGlobalVector(MirrorInfoId, new Vector4(islands || ice ? 1f : 0f, ice ? 1f : 0f, ice ? 1f : 0f, 0f));
        }

        /// <summary>Share of the sea floor's light under which it counts as hidden by the water (M19.26).</summary>
        public const float SeabedHiddenShare = 0.002f;

        /// <summary>
        /// M19.26 (2026-12-10, PLAN_Perf): the terrain does not draw the sea floor the sea hides (IslandTerrain.shader,
        /// SeabedHidden). The length of water that hides it comes from the sea's own material: Ocean.shader fades what is
        /// under it by exp(−path × absorption × 3 / clarity), the clearest channel decides. Off without a sea to hide it
        /// (-captureNoSea), with -noSeabedCut (an A/B), and when the sea's material is not ours.
        /// </summary>
        public static void PushSeabedCut()
        {
            float path = 0f, seaY = 0f;
            var args = System.Environment.GetCommandLineArgs();
            var sea = FindFirstObjectByType<OceanSurface>();
            var seaR = sea != null ? sea.GetComponent<Renderer>() : null;
            var m = seaR != null ? seaR.sharedMaterial : null;
            if (m != null && seaR.enabled && m.HasProperty("_Absorption") && m.HasProperty("_Clarity")
                && System.Array.IndexOf(args, "-noSeabedCut") < 0 && System.Array.IndexOf(args, "-captureNoSea") < 0)
            {
                Color a = m.GetColor("_Absorption");
                float perM = Mathf.Min(a.r, Mathf.Min(a.g, a.b)) * 3f / Mathf.Max(m.GetFloat("_Clarity"), 0.01f);
                if (perM > 1e-4f) path = Mathf.Log(1f / SeabedHiddenShare) / perM;
                seaY = sea.transform.position.y;
            }
            // z = 1: the terrain leaves the hidden floor out (PerfSweep and -captureSeabedAB switch only this off: the
            // picture must stay the same; the sea's own fade, x, stays)
            Shader.SetGlobalVector("_SeabedCut", new Vector4(path, seaY, path > 0f ? 1f : 0f, 0f));
            if (path != lastSeabedCut) Debug.Log($"[Map] sea floor hidden by the sea is not drawn past {path:F0} m of water along the view (0 = off)");
            lastSeabedCut = path;
        }
        static float lastSeabedCut = -1f;

        void DestroyTerrain()
        {
            StopSailing();
            ClearHarbors();
            land = null;
            if (terrain != null) DestroyImmediate(terrain.gameObject);
            if (data != null) DestroyImmediate(data);
            if (waterTex != null) DestroyImmediate(waterTex);
            if (iceMirrorTex != null) DestroyImmediate(iceMirrorTex);
            iceMirrorTex = null;
            if (aoTex != null) DestroyImmediate(aoTex);
            if (nrmTex != null) DestroyImmediate(nrmTex);
            if (exposureTex != null) DestroyImmediate(exposureTex);
            if (spotTex != null) DestroyImmediate(spotTex);
            spotTex = null;
            aoTex = null; nrmTex = null; exposureTex = null;
            if (hudMinimapTex != null) DestroyImmediate(hudMinimapTex);
            if (controlTex != null) DestroyImmediate(controlTex);
            if (customInstance != null) DestroyImmediate(customInstance);
            controlTex = null; customInstance = null;
            terrain = null; data = null; waterTex = null; hudMinimapTex = null;
            Map = null;
            Shader.SetGlobalVector(WaterParams2Id, Vector4.zero);
            Shader.SetGlobalVector(MirrorInfoId, Vector4.zero);
            Shader.SetGlobalVector("_SeabedCut", Vector4.zero);
        }

        sealed class Surf { public byte[] mask; public float x, z, step; public int res; }

        static Surf BakeSurf(IEnumerable<HarborDistrict> districts, float mx, float mz)
        {
            var s = new Surf();
            s.mask = HarborDistrict.BakeSurfMask(districts, mx, mz, out s.x, out s.z, out s.res, out s.step);
            return s;
        }

        internal void SetHarborSurf(IEnumerable<HarborDistrict> districts, float mx, float mz) => PutSurf(BakeSurf(districts, mx, mz), Offset);

        void PutSurf(Surf s, Vector3 off)
        {
            ClearHarborSurf();
            harborSurfTex = new Texture2D(s.res, s.res, TextureFormat.R8, false, true)
            {
                name = "Harbor Surf", hideFlags = HideFlags.DontSave,
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
            };
            harborSurfTex.SetPixelData(s.mask, 0);
            harborSurfTex.Apply(false, true);
            Shader.SetGlobalTexture("_HarborSurfMask", harborSurfTex);
            Shader.SetGlobalVector("_HarborSurfParams", harborSurfAt = new Vector4(s.x + off.x, s.z + off.z, 1f / s.step, s.res));
        }
        Vector4 harborSurfAt;

        void ClearHarborSurf()
        {
            if (harborSurfTex != null) Destroy(harborSurfTex);
            harborSurfTex = null;
            Shader.SetGlobalVector("_HarborSurfParams", Vector4.zero);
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
            colours[LSandBlack] = new Color(0.16f, 0.15f, 0.14f);
            colours[LSandGolden] = new Color(0.78f, 0.62f, 0.38f);
            colours[LShingle] = new Color(0.5f, 0.47f, 0.42f);
            colours[LSandWet] = new Color(0.55f, 0.48f, 0.36f);
            colours[LBeachrock] = new Color(0.45f, 0.44f, 0.4f);
            colours[LLitter] = new Color(0.42f, 0.46f, 0.26f);
            float[] tile = { 9f, 14f, 18f, 12f, 16f, 7f, 12f, 12f, 5f, 12f, 6f, 6f, 5f, 6f, 10f, 8f };
            float[] grain = { 0.08f, 0.14f, 0.16f, 0.2f, 0.12f, 0.22f, 0.2f, 0.2f, 0.25f, 0.22f, 0.1f, 0.08f, 0.25f, 0.06f, 0.2f, 0.15f };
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
                if (Map != null && Spots.FindSpot(null, openRadius, minDepth, 1UL, out float sx, out float sz))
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
