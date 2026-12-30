using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using SailingGame.MapGen;
using SailingGame.Ocean;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SailingGame.World
{
    /// <summary>
    /// The career's world without loading (MECHANICS.md M22.15, #347). What is shown is a window of 16 × 16 tiles over the
    /// world; when the ship nears its side, the window some tiles further is made on the worker, brought to the card a little
    /// each frame, and put in the old one's place within one frame. The scene's zero stays where it was, and so does everything
    /// both windows hold: tiles, baked ground, plants, harbours, the far islands' models.
    /// </summary>
    public partial class IslandMap
    {
        // ---- the next window is made for where the ship will be once it is ready, and as much again half ahead
        const float Ahead = 1.5f, TurnedBack = 500f;   // TurnedBack: so much worse for her than the present one, m, it is let go
        const int LeastTiles = 2, MostTiles = 8;
        /// <summary>The user (2026-12-30: detailed cells went before I had come to them, on a pause or a turn): so much of the detailed land is
        /// kept on every side of her, m, unless the present window has still less.</summary>
        const float Keep = 2000f;
        const int LetGoEvery = 5;   // frames, a texture of the window left
        /// <summary>The user (2026-12-26): nearer than this to the edge the frame's limit goes, even if the frames suffer, m.</summary>
        internal static float NoLimitUnder = 2400f;
        /// <summary>A frame's share for bringing the next window, ms; and once there is no time left for it.</summary>
        const float FrameLimit = 4f;
        // the user, 2026-12-30: no thresholds, the nearer the edge the harder it works. 25 ms from 2.4 km on gave the card over 200 MB in a frame,
        // and the frame waited for it, 110–145 ms (the stand: 8 of 10 freezes)
        const float LateLimit = 25f;
        const float CalmFrom = 30f, AllBy = 3f;   // s to the edge as she goes: from here on it grows, here it takes all there is
        /// <summary>How near the edge is in time, 0 … 1.</summary>
        float Hurry(float edge) => Mathf.Clamp01((CalmFrom - edge / Mathf.Max(pace.magnitude, 1f)) / (CalmFrom - AllBy));

        sealed class Voyage
        {
            public WorldData world;
            public WorldPlace place;
            public MapGenSettings st;
            public int hr, ar, blur;
            public double zeroX, zeroZ;   // the scene's zero in the world, m
            public IslandFlora.Settings? fs;
            public string key, dir;
            public Vector3 OffsetOf(WorldPlace p) => new Vector3((float)(p.nodeX * (double)WorldTerrain.Cell(st) - zeroX), 0f, (float)(p.nodeZ * (double)WorldTerrain.Cell(st) - zeroZ));
        }
        Voyage voyage, voyageNext;

        /// <summary>A window made and dressed on the worker, not shown yet.</summary>
        sealed class Window
        {
            public WorldPlace place;
            public Vector3 offset;
            public Built b;
            public ushort[] fine;
            public byte[] covered;   // RockSkin.Covered
            public LandTiles.Sheet sheet;
            public bool[] ground;   // by blocks (LandSkin.Differ): the baked ground there is old
            public LandPatches patches;
            public LandSkin.Cloth cloth;
            public float[] zoneLong, zoneShort, navNear, navFar;
            public float waveTop;
            public float marked;   // the chart with the shoals marked
            public int navBlocks;
            public IslandFlora.Prepared flora;
            // main thread
            public LandSkin skin;
            public LandGround land;
            public readonly Dictionary<int, (Transform quay, HarborDistrict plan)> built = new Dictionary<int, (Transform, HarborDistrict)>();
            public FarIslands.Next far;
        }

        LandSkin skin;
        Transform sailor;
        IEnumerator bringing;
        Window coming;
        int aheadX, aheadZ;   // the tiles the window being brought goes on by
        float makes = 20f, since;   // s: from a window's start till it can be shown, by the last ones; when this one was begun
        Vector2 pace;   // the ship's, m a real second
        double paceX, paceZ;
        float risen, slowest;   // since when the shown window's tiles come up; the longest frame since
        /// <summary>The cores for the window being brought: as many as the frame spares; all but the game's own when the edge is near.</summary>
        static readonly ParallelOptions cores = new ParallelOptions { TaskScheduler = Core.IdleCores.Near.TaskScheduler };
        float retryAt;
        float showsIn;   // s from when the window being brought was begun: when it was to be shown
        Task making;     // the worker's part of the last one: let go, it still goes on to its end
        internal static readonly object Wait = new object();   // nothing to do this frame: the worker is not ready
        readonly Dictionary<int, HarborDistrict> harborPlans = new Dictionary<int, HarborDistrict>();

        /// <summary>The square of the world shown now; null: none.</summary>
        internal WorldPlace? PlaceNow => voyage?.place;
        /// <summary>The windows follow this ship.</summary>
        internal void Follow(Transform ship) => sailor = ship;
        /// <summary>The map's corner in the world, m (0 on a battle map): what is laid in the world is counted from there.</summary>
        internal (double x, double z) Corner => Map == null || !Map.world ? (0.0, 0.0) : (Map.NodeX(0) * (double)Map.cellSize, Map.NodeZ(0) * (double)Map.cellSize);

        bool UsesTiles()
        {
            if (LogicOnly || !Application.isPlaying) return false;
            EnsureLayers();
            return UseCustomShader();
        }

        static float TileSide(MapData m) => m.size / 16f;

        // ------------------------------------------------------------------ what the worker prepares

        /// <summary>The sea's numbers of the inspector, for <see cref="Zones"/> on the worker.</summary>
        (float calm, float shore, float zero) SeaNumbers => (Mathf.Max(waveCalmDepth, 0.01f), waveScaleAtShore, Mathf.Max(waveZeroDepth, 0.01f));

        /// <param name="was">the heights shown now; null: none</param>
        /// <param name="plants">what the plants' marks take from the main thread</param>
        /// <param name="shown">what the textures shown now were filled with</param>
        static Window Dress(Built b, WorldPlace place, Vector3 offset, ushort[] was, LandPatches patches, LandSkin.Cloth shown, int shiftX, int shiftZ,
                            (float calm, float shore, float zero) sea, IslandFlora.Look plants)
        {
            int hr = b.heights.GetLength(0), res = b.map.resolution;
            var w = new Window { b = b, place = place, offset = offset, fine = new ushort[hr * hr] };
            var fine = w.fine;
            var heights = b.heights;
            Parallel.For(0, hr, MapThreads.Options, z => { for (int x = 0; x < hr; x++) fine[z * hr + x] = Pack(heights[z, x]); });
            w.sheet = LandTiles.Cut(fine, hr, was, shiftX, shiftZ);
            (w.navNear, w.navFar, w.navBlocks) = NavBlocks(b.nav, b.navRes);
            w.zoneLong = new float[res * res];
            w.zoneShort = new float[res * res];
            var zones = new byte[res * res * 4];
            Zones(b.map, b.exposure, sea.calm, sea.shore, sea.zero, w.zoneLong, w.zoneShort, zones);
            w.waveTop = 1f;
            for (int i = 0; i < w.zoneLong.Length; i++) w.waveTop = Mathf.Max(w.waveTop, Mathf.Max(w.zoneLong[i], w.zoneShort[i]));
            w.cloth = new LandSkin.Cloth
            {
                heights = fine, samples = hr,
                control = b.control, controlSide = ControlRes(b.control), slices = ControlSlices,
                normals = b.nrm, normalsSide = b.nrmRes,
                shade = b.ao, shadeSide = b.aoRes, shadeMips = LandSkin.Halves(b.ao, b.aoRes),
                spots = b.spots, spotsSide = SpotRes,
                water = b.water, waterSide = b.waterRes,
                tops = b.mirrorMax, topsSide = Mathf.NextPowerOfTwo(b.waterRes - 1),
                zones = zones, zonesSide = res,
                chart = b.hudMinimap, chartSide = HudMinimapSize,
            };
            if (shown != null)
            {
                var c = w.cloth;
                int across = w.sheet.across;
                (c.across, c.shiftX, c.shiftZ) = (across, shiftX, shiftZ);
                c.land = Array.ConvertAll(w.sheet.same, q => !q);
                static bool Near(byte p, byte q, int _) => p == q || p - q == 1 || q - p == 1;
                static bool NearHalf(ushort p, ushort q, int channel)
                {
                    if (p == q) return true;
                    float u = Mathf.HalfToFloat(p), v = Mathf.HalfToFloat(q);
                    return Math.Abs(u - v) <= (channel == 2 ? 0.004f : Math.Max(0.02f, 0.002f * Math.Abs(u)));   // 2: the sea floor's brightness, 0 … 1; the rest m
                }
                c.controlNew = LandSkin.Fresh(c.control, shown.control, c.controlSide, 4, ControlSlices, across, shiftX, shiftZ, Near);
                c.shadeNew = LandSkin.Fresh(c.shade, shown.shade, c.shadeSide, 4, 1, across, shiftX, shiftZ, Near);
                c.spotsNew = LandSkin.Fresh(c.spots, shown.spots, c.spotsSide, 1, 1, across, shiftX, shiftZ, Near);
                // the ground baked in the window shown now stays where the land and all it is baked from are the same
                w.ground = new bool[across * LandSkin.Blocks * across * LandSkin.Blocks];
                for (int k = 0; k < w.ground.Length; k++) w.ground[k] = !w.sheet.same[k / (across * LandSkin.Blocks) / LandSkin.Blocks * across + k % (across * LandSkin.Blocks) / LandSkin.Blocks];
                LandSkin.Differ(c.control, shown.control, c.controlSide, ControlSlices, across, shiftX, shiftZ, c.controlNew, -1, w.ground);
                LandSkin.Differ(c.shade, shown.shade, c.shadeSide, 1, across, shiftX, shiftZ, c.shadeNew, 1, w.ground);   // 1: the rock's kind, at sea the nearest island's
                c.waterNew = LandSkin.Fresh(c.water, shown.water, c.waterSide, 4, 1, across, shiftX, shiftZ, NearHalf);
            }
            if (b.rocks != null) w.covered = RockSkin.Covered(b.map);
            w.patches = LandPatches.Make(fine, hr, WorldHigh - WorldLow, w.covered, res, w.sheet, was != null ? patches : null);
            w.flora = IslandFlora.Prepare(b.flora, offset, plants);
            _ = b.map.Moisture;
            return w;
        }

        // ------------------------------------------------------------------ showing one

        /// <summary>The textures are filled: what is not wanted for the next window's comparing goes to it (#379).</summary>
        static void GiveCloth(Window w)
        {
            var (b, c) = (w.b, w.cloth);
            c.normals = Given(c.normals);
            c.own = true;
            c.shadeMips = null; c.tops = null; c.zones = null; c.chart = null;
            b.control = b.nrm = b.ao = b.spots = null; b.water = b.mirrorMax = null;
        }

        /// <summary>The window is not shown any more, the rest too. No worker reads it: the next is begun when the last one has ended.</summary>
        static void GiveRest(LandSkin.Cloth c)
        {
            if (c == null || !c.own) return;
            c.control = Given(c.control);
            c.shade = Given(c.shade);
            c.spots = Given(c.spots);
            c.water = Given(c.water);
        }

        static T[] Given<T>(T[] a) where T : unmanaged { Reuse.Give(ref a); return null; }

        /// <summary>The first window, under the loading screen: all of it at once.</summary>
        void ShowFirst(Built b)
        {
            var t = Stopwatch.StartNew();
            DestroyTerrain();
            voyage = voyageNext;
            if (voyage == null) { Debug.LogError("[Map] a piece of the world without its voyage"); return; }
            voyage.zeroX = voyage.place.nodeX * (double)WorldTerrain.Cell(voyage.st);
            voyage.zeroZ = voyage.place.nodeZ * (double)WorldTerrain.Cell(voyage.st);
            var w = Dress(b, voyage.place, Vector3.zero, null, null, null, 0, 0, SeaNumbers, Flora != null ? Flora.LookNow() : default);
            long dressed = t.ElapsedMilliseconds;
            w.skin = new LandSkin();
            for (var e = w.skin.Fill(w.cloth, true); e.MoveNext();) { }
            LandSkin.DropStrips();   // whole textures: not wanted again
            long filled = t.ElapsedMilliseconds;
            Map = b.map;
            Offset = w.offset;
            RockSkin.Keep(b.map, b.rocks);
            skin = w.skin;
            CustomMaterial(b);
            ApplyPixelError();
            LandCells.Hidden = false;
            w.land = GroundOf(w);
            skin = null;   // Wear puts it on
            Wear(w);
            Debug.Log($"[Map] seed {lastSeed} made in {b.seconds:F2} s (worker), the first window dressed in {dressed} ms, its textures in {filled - dressed} ms; stages: {b.stages}");
        }

        LandGround GroundOf(Window w) =>
            new LandGround(w.patches, w.fine, w.cloth.samples, w.skin.heights,
                           new Vector3(w.offset.x + w.b.map.origin, WorldLow, w.offset.z + w.b.map.origin),
                           new Vector3(w.b.map.size, WorldHigh - WorldLow, w.b.map.size), customInstance);

        /// <summary>The window is shown from now on. Everything in it is ready: only what is read is changed over.</summary>
        void Wear(Window w)
        {
            var b = w.b;
            var old = skin;
            Map = b.map;
            Offset = w.offset;
            lastSeed = b.map.seed;
            nav = navBlocksOf = b.nav; navRes = b.navRes; navCell = b.navCell;
            navNear = w.navNear; navFar = w.navFar; navBlocks = w.navBlocks;
            fine = w.fine; fineRes = w.cloth.samples; fineBase = WorldLow; fineSpan = WorldHigh - WorldLow;
            skin = w.skin;
            land = w.land;
            waterRes = b.waterRes;
            zoneExposure = b.exposure; zoneLong = w.zoneLong; zoneShort = w.zoneShort;
            OceanFFT.WaveScaleTop = w.waveTop;
            Shader.SetGlobalFloat("_OceanShoalFoam", SeaTune.ShoalFoam);
            spotsDrawn = b.spotsDrawn;
            hudPlain = b.hudMinimap; hudMarked = w.marked;
            WearTextures();
            if (Flora != null) Flora.Wear(w.flora, w.offset);
            WearRocks(b, w.covered);
            PushRockCover();
            PlaceTerrain();
            GiveRest(old?.Made);
            old?.Leave();
        }

        // ------------------------------------------------------------------ sailing on

        static float Far(Vector2 p) => Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.y));

        /// <summary>From the present window's middle to the ship, m; and to the middle of the one being brought.</summary>
        Vector2 Here => new Vector2(sailor.position.x - Offset.x, sailor.position.z - Offset.z);
        Vector2 Next => new Vector2(aheadX, aheadZ) * TileSide(Map);

        void Pace()
        {
            double x = voyage.zeroX + sailor.position.x, z = voyage.zeroZ + sailor.position.z;
            float dt = Time.unscaledDeltaTime;
            if (Time.deltaTime > 0f && dt < 0.25f)   // a pause is no stop
            {
                var v = new Vector2((float)(x - paceX), (float)(z - paceZ)) / dt;
                float most = 200f * Mathf.Max(1f, Time.timeScale);   // at ×4 she makes 250, and the old pace was kept: the window came 3 s late (the stand)
                if (v.sqrMagnitude < most * most) pace = Vector2.Lerp(pace, v, 1f - Mathf.Exp(-dt / 2f));   // (else she was put elsewhere)
            }
            (paceX, paceZ) = (x, z);
        }

        /// <summary>Once a frame.</summary>
        void Sail()
        {
            if (voyage == null || skin == null || sailor == null || Map == null) return;
            Pace();
            Settle();
            Vector2 at = Here;
            float edge = Map.size * 0.5f - WorldTerrain.RimWidth(voyage.st) - Far(at);
            Warm();
            if (bringing == null)
            {
                if (Held || edge < 0f || FarIslands.Pending || Time.unscaledTime < retryAt || making != null && !making.IsCompleted) return;
                float shows = makes + MeltTime(edge, makes);   // the land behind goes over to the models first (Next.Go)
                Vector2 then = at + pace * shows, lead = pace * (makes * (Ahead - 1f));
                float most = Map.size * 0.5f - WorldTerrain.RimWidth(voyage.st) - Keep;
                Vector2 to = (then + new Vector2(Mathf.Clamp(lead.x, -most, most), Mathf.Clamp(lead.y, -most, most))) / TileSide(Map);
                aheadX = Mathf.Clamp(Mathf.RoundToInt(to.x), -MostTiles, MostTiles);
                aheadZ = Mathf.Clamp(Mathf.RoundToInt(to.y), -MostTiles, MostTiles);
                if (Mathf.Max(Mathf.Abs(aheadX), Mathf.Abs(aheadZ)) < LeastTiles || Far(then - Next) > Far(then)) return;
                since = Time.unscaledTime;
                showsIn = shows;
                bringing = Bring(aheadX, aheadZ);
            }
            else
            {
                // for the same moment as it was begun for: counted without the change it was let go in the next frame and begun again, dozens of
                // windows were being made at once, 10 GB of them (#379, the user, 2026-12-30: 3 frames a second)
                Vector2 then = at + pace * Mathf.Max(0f, showsIn - (Time.unscaledTime - since));
                if (Held) since += Time.unscaledDeltaTime;
                if (!Held && !going && (Far(then - Next) > Far(then) + TurnedBack || Robs(then)))   // turned back or aside
                {
                    Debug.Log(FormattableString.Invariant($"[Stream] the window {aheadX}, {aheadZ} tiles on let go after {Time.unscaledTime - since:F1} s"));
                    StopBringing();
                    retryAt = Time.unscaledTime + 2f;
                    return;
                }
            }
            float hurry = Hurry(edge);
            cores.MaxDegreeOfParallelism = Mathf.Max(Core.IdleCores.Near.MaxDegreeOfParallelism, Mathf.RoundToInt(Core.IdleCores.Most * Mathf.Sqrt(hurry)));
            using var perf = Core.PerfTimer.Measure("World.Stream");
            float limit = Mathf.Max(FrameLimit, LateLimit * hurry * hurry * hurry * hurry);
            var t = Stopwatch.StartNew();
            try
            {
                while (bringing.MoveNext())
                    if (bringing.Current == Wait || t.Elapsed.TotalMilliseconds >= limit) return;
                bringing = null;
                if (refused)
                {
                    Debug.Log($"[Stream] the window {aheadX}, {aheadZ} tiles on let go: she turned while the land went over");
                    StopBringing();
                    retryAt = Time.unscaledTime + 1f;
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                StopBringing();
                retryAt = Time.unscaledTime + 30f;
            }
            finally { (workedAt, workedFor) = (Time.frameCount, (float)t.Elapsed.TotalMilliseconds); }
        }

        // ---- told on the screen (UI.WorldLoadHud)
        string stage = "";
        static int workedAt = -1;
        static float workedFor;
        /// <summary>The main thread's part of the next window in this frame, ms.</summary>
        internal static float WorkedNow => Time.frameCount - workedAt <= 1 ? workedFor : 0f;
        internal struct LoadState { public string stage; public float took, edge, speed; public int have, all; public bool near, far; }
        /// <summary>What is being made of the world; false: no voyage.</summary>
        internal static bool Loads(out LoadState s)
        {
            s = default;
            var m = Instance;
            if (m == null || m.voyage == null || m.sailor == null || m.Map == null) return false;
            s.stage = m.bringing != null ? m.stage : FarIslands.Pending ? "робляться далекі острови" : "усе завантажено";
            s.took = m.bringing != null ? Time.unscaledTime - m.since : 0f;
            s.edge = m.EdgeOf(m.Here);
            s.speed = m.pace.magnitude;
            var has = m.stored;
            if (has != null) { s.all = has.Length; foreach (bool b in has) if (b) s.have++; }
            s.near = m.warming != null && !m.warming.IsCompleted;
            s.far = m.farther != null && !m.farther.IsCompleted;
            return true;
        }

        /// <summary>The game stands: no window comes or goes, one begun is made ready and waits.</summary>
        static bool Held => Time.timeScale == 0f;
        /// <summary>From there the next window would have less than <see cref="Keep"/> of its land on some side, and less than the present one.</summary>
        bool Robs(Vector2 from) { float left = EdgeOf(from - Next); return left < Keep && left < EdgeOf(from); }
        bool refused;   // Bring gave its window up by itself

        bool going;   // the land behind goes over to the models: the window is not given up any more
        const float RocksWait = 10f;   // s: the old models do not stand longer for them

        /// <summary>The window just shown: its rocks come up, then the textures of the one before go.</summary>
        void Settle()
        {
            if (risen == 0f) return;
            slowest = Mathf.Max(slowest, Time.unscaledDeltaTime);
            // the rocks too: the ground under them is down already, and the island stood without them (the user, 2026-12-30: the shape jumps)
            if (rockSkin != null && !rockSkin.Ready && Time.unscaledTime - risen < RocksWait) { FarIslands.HoldMelt(); return; }
            if (Time.frameCount % LetGoEvery != 0 || LandSkin.LetGo()) return;
            LandSkin.TrimStrips();
            Debug.Log(FormattableString.Invariant($"[Stream] the window's rocks are up and the old textures gone in {Time.unscaledTime - risen:F1} s, memory: heap {UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong() >> 20} of {UnityEngine.Profiling.Profiler.GetMonoHeapSizeLong() >> 20} MB, Unity {UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() >> 20} of {UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong() >> 20} MB, the longest frame {slowest * 1000f:F0} ms"));
            risen = 0f;
        }

        float EdgeOf(Vector2 at) => Map.size * 0.5f - WorldTerrain.RimWidth(voyage.st) - Far(at);
        /// <summary>Nearer to the edge the next window is shown at once; and so far from it she should be when it is, m.</summary>
        const float AtLast = 500f, AtBest = 1200f;
        /// <summary>How long the land may go over to another shape or look, s: MeltFor, but no longer than she has to the edge, less
        /// <paramref name="before"/> s. At ×4 (150 m/s) the window was ready in 10 s and waited 20 more, 3 km, and the voyage ended at the edge
        /// (the user, 2026-12-30).</summary>
        float MeltTime(float edge, float before) => !FarIslands.Shown ? 0f
            : Mathf.Clamp((edge - AtBest) / Mathf.Max(pace.magnitude, 1f) - before, Mathf.Min(3f, FarIslands.MeltFor), FarIslands.MeltFor);

        /// <summary>In it she would be no farther from the middle than in this one, or there is no time to wait.</summary>
        bool Due
        {
            get
            {
                if (Held) return false;
                Vector2 at = Here;
                at += pace * MeltTime(EdgeOf(at), 0f);   // where she is when the land behind has gone over
                float far = Far(at);
                return Far(at - Next) <= far + TileSide(Map) * 0.5f || Map.size * 0.5f - WorldTerrain.RimWidth(voyage.st) - far < NoLimitUnder;
            }
        }

        /// <summary>The frame the present window has been shown from.</summary>
        internal static int WindowShownAt;

        /// <summary>The next window from its making to its showing, by short steps.</summary>
        IEnumerator Bring(int tilesX, int tilesZ)
        {
            var clock = Stopwatch.StartNew();
            stage = "рахується наступна ділянка";
            refused = false;
            var v = voyage;
            int nodes = (Map.resolution - 1) / 16;
            int nx = v.place.nodeX + tilesX * nodes, nz = v.place.nodeZ + tilesZ * nodes;
            float cell = WorldTerrain.Cell(v.st);
            int island = WorldTerrain.Nearest(v.world, nx * cell, nz * cell, 100000f);
            var place = new WorldPlace(island >= 0 ? island : v.place.island, nx, nz);
            var offset = v.OffsetOf(place);
            var was = fine;
            var patches = land.Patches;
            var shown = skin.Made;
            var sea = SeaNumbers;
            var plants = Flora != null ? Flora.LookNow() : default;
            var known = new Dictionary<int, HarborDistrict>(harborPlans);
            var making = Core.IdleCores.Quietly(() =>
            {
                var b = BuildPlace(v.world, place, v.st, v.hr, v.ar, v.blur, v.fs, new BuildProgress(), v.key, v.dir,
                                   ports: NearbyPorts(v.world, place, v.st), known: known);
                var made = Dress(b, place, offset, was, patches, shown, tilesX, tilesZ, sea, plants);
                b.stages += $"Плитки й текстури {clock.ElapsedMilliseconds - b.seconds * 1000f:F0} ms";
                Reuse.Give(ref b.heights);   // big, and not wanted any more
                Reuse.Give(ref b.alpha);
                return made;
            }, cores);
            var far = FarIslands.Ahead(v.world, place, v.st, making, () => making.Result.b.map, i => IslandOf(v.world, i, v.st, v.key, v.dir), i => HasIsland(v.world, i, v.key, v.dir), cores);
            this.making = making;
            while (!making.IsCompleted) yield return Wait;
            var w = coming = making.Result;   // a failure is thrown here
            w.far = far;
            long made2 = clock.ElapsedMilliseconds;
            stage = "ділянка йде у відеокарту";

            if (hudMarked > 0f)
            {
                float depth = hudMarked;
                var chart = Core.IdleCores.Quietly(() => MapMinimap.Pixels(w.b.map, HudMinimapSize, depth), cores);
                while (!chart.IsCompleted) yield return Wait;
                w.cloth.chart = chart.Result;
                w.marked = depth;
            }
            w.skin = new LandSkin();
            for (var e = w.skin.Fill(w.cloth, false, skin); e.MoveNext();) yield return null;
            long filled = clock.ElapsedMilliseconds;
            GiveCloth(w);
            Debug.Log("[Stream] " + Reuse.Report());
            w.land = GroundOf(w);
            LandShade.Ahead(w.land);

            // the harbours not stood yet, hidden; those both windows hold stay as they are
            float zx = (float)v.zeroX, zz = (float)v.zeroZ;
            var plans = new List<HarborDistrict>();
            foreach (var plan in w.b.harbors ?? Array.Empty<HarborDistrict>())
            {
                if (!harborModels.ContainsKey(plan.portId))
                {
                    var quay = QuayPreview.PlaceDistrict(this, w.land, plan, zx, zz);
                    if (quay == null) continue;
                    quay.parent.gameObject.SetActive(false);
                    w.built.Add(plan.portId, (quay, plan));
                    yield return null;
                }
                plans.Add(plan);
            }
            var surf = plans.Count > 0 ? Task.Run(() => BakeSurf(plans, zx, zz)) : null;
            if (far != null) for (var e = far.Bring(); e.MoveNext();) yield return e.Current;
            while (surf != null && !surf.IsCompleted) yield return Wait;
            long ready = clock.ElapsedMilliseconds;
            static int New(bool[] f) => f == null ? -1 : Array.FindAll(f, q => q).Length;
            string brought = $"textures {filled - made2}, harbours and far land {ready - filled}; new tiles of 256: land {New(w.cloth.land)}, soil {New(w.cloth.controlNew)}, shade {New(w.cloth.shadeNew)}, spots {New(w.cloth.spotsNew)}, water {New(w.cloth.waterNew)}";
            makes = Mathf.Clamp(Mathf.Lerp(makes, ready / 1000f, 0.5f), 5f, 60f);
            float toEdge = Map.size * 0.5f - WorldTerrain.RimWidth(v.st);
            stage = "ділянка готова, чекає";
            while (!Due || !LandShade.AheadReady) yield return Wait;
            stage = "земля плавно міняється";
            if (far != null)
            {
                going = true;
                for (var e = far.Go(() => EdgeOf(Here) < AtLast, () => MeltTime(EdgeOf(Here), 0f), left => Robs(Here + pace * left), () => Held); e.MoveNext();) yield return Wait;
                if (far.turned) { refused = true; yield break; }
            }
            if (far != null) for (var e = far.Look(); e.MoveNext();) yield return Wait;   // the horizon from where she is now
            while (!LandShade.AheadReady) yield return Wait;
            while (Held) yield return Wait;
            yield return Wait;   // the change has a frame of its own

            var swap = Stopwatch.StartNew();
            Vector3 before = Offset;
            float edgeWas = toEdge - Far(Here);
            coming = null;   // it is the shown one from here on
            float half = Map.size * 0.5f - WorldTerrain.RimWidth(v.st), side = TileSide(Map);
            Wear(w);
            v.place = place;
            going = false;
            var stay = new HashSet<int>();
            foreach (var plan in plans) stay.Add(plan.portId);
            foreach (int id in new List<int>(harborModels.Keys))
                if (!stay.Contains(id)) { Destroy(harborModels[id].parent.gameObject); harborModels.Remove(id); harborPlans.Remove(id); }
            foreach (var h in w.built)
            {
                h.Value.quay.parent.gameObject.SetActive(true);
                harborModels[h.Key] = h.Value.quay;
                harborPlans[h.Key] = h.Value.plan;
            }
            w.built.Clear();
            ClearHarborSurf();
            if (surf != null) PutSurf(surf.Result, Vector3.zero);
            GroundBake.Moved(Map.size, Corner, w.ground);
            LandShade.Moved();
            if (Flora != null) Flora.Grow(new Vector2(before.x, before.z), half);
            far?.Show(MeltTime(EdgeOf(Here), makes));
            w.far = null;
            // this frame's rocks were handed over before the change (Update), by the old window's zero: with the new one they were all gone for a
            // frame (#358, the user: the land blinked)
            rockSkin?.Draw(Offset, gameObject.layer, Flora);
            PushRockCover();
            (risen, slowest) = (Time.unscaledTime, 0f);
            WindowShownAt = Time.frameCount;
            Debug.Log(FormattableString.Invariant($"[Stream] {DateTime.Now:HH:mm:ss.f} window {tilesX:+0;-0;0}, {tilesZ:+0;-0;0} tiles on: made in {made2} ms, brought in {ready - made2} ms, waited {clock.ElapsedMilliseconds - ready} ms; {Array.FindAll(w.sheet.same, q => !q).Length} tiles changed; shown in {swap.Elapsed.TotalMilliseconds:F1} ms; to the edge {edgeWas:F0} → {toEdge - Far(Here):F0} m at {pace.magnitude:F0} m/s; scene {Offset.x:F0}, {Offset.z:F0}; brought: {brought}; stages: {w.b.stages}"));
        }

        /// <summary>What was being brought is let go; the worker's part ends by itself and is lost.</summary>
        void StopBringing()
        {
            bringing = null;
            going = false;
            var w = coming;
            coming = null;
            LandShade.Ahead(null);
            if (w == null) return;
            w.skin?.Drop();
            foreach (var h in w.built.Values) if (h.quay != null) Destroy(h.quay.parent.gameObject);
            w.far?.Drop();
        }

        /// <summary>The voyage's land goes.</summary>
        void StopSailing()
        {
            if (voyage == null) return;
            StopBringing();
            skin?.Drop();
            skin = null;
            land = null;
            LandSkin.DropStrips();
            harborPlans.Clear();
            sailor = null;
            pace = Vector2.zero;
            makes = 20f;
            risen = 0f;
            voyage = null;
            rockSkin?.Free();
            rockSkin = null;
        }

        // ------------------------------------------------------------------ the scene's zero (SceneZero)

        /// <summary>No window is being brought: all of the land has one place.</summary>
        internal bool MayMove => voyage != null && land != null && bringing == null;

        void Carry(Vector3 by)
        {
            if (voyage == null || land == null) return;
            voyage.zeroX -= by.x;
            voyage.zeroZ -= by.z;
            Offset += by;
            land.Carry(by);
            foreach (var quay in harborModels.Values) if (quay != null) quay.parent.position += by;
            if (harborSurfTex != null)
            {
                harborSurfAt += new Vector4(by.x, by.z, 0f, 0f);
                Shader.SetGlobalVector("_HarborSurfParams", harborSurfAt);
            }
            PlaceTerrain();
        }

        // ------------------------------------------------------------------ the islands ahead

        static readonly ConcurrentDictionary<int, object> gates = new ConcurrentDictionary<int, object>();   // one island is made once, whoever asks
    }
}
