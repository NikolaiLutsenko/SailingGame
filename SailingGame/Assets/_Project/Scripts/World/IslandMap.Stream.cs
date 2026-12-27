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
        /// <summary>The heights' range in the world's windows, m: one for all, or the same land would have other numbers in each.</summary>
        const float WorldLow = -80f, WorldHigh = 920f;

        // ---- how far, by the ship. m from the window's middle along an axis: past Start the next window is made, past Swap it is shown
        const float StartAt = 900f, SwapAt = 1300f, TurnedBack = 500f;
        const int LeadTiles = 3;
        /// <summary>To the terrain's edge, m: nearer than this the maker takes every core.</summary>
        const float HurryUnder = 3000f;
        /// <summary>The user (2026-12-26): nearer than this to the edge the frame's limit goes, even if the frames suffer, m.</summary>
        internal static float NoLimitUnder = 2400f;
        /// <summary>A frame's share for bringing the next window, ms; and once there is no time left for it.</summary>
        internal static float FrameLimit = 2f;
        const float LateLimit = 25f;
        /// <summary>For the check panel: off, she comes to the edge and goes to the map, as before.</summary>
        internal static bool Streaming = true;
        /// <summary>Islands with their coast this near the ship have their files made ahead, m.</summary>
        const float WarmWithin = 12000f;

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
            public LandTiles.Sheet sheet;
            public LandSkin.Cloth cloth;
            public float[] zoneLong, zoneShort, navNear, navFar;
            public float waveTop;
            public bool deep;   // the chart with the shoals marked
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
        float retryAt, warmAt;
        Task warming;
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
        static Window Dress(Built b, WorldPlace place, Vector3 offset, ushort[] was, int shiftX, int shiftZ,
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
            w.flora = IslandFlora.Prepare(b.flora, offset, plants);
            _ = b.map.Moisture;
            return w;
        }

        // ------------------------------------------------------------------ showing one

        /// <summary>The first window, under the loading screen: all of it at once.</summary>
        void ShowFirst(Built b)
        {
            var t = Stopwatch.StartNew();
            DestroyTerrain();
            voyage = voyageNext;
            if (voyage == null) { Debug.LogError("[Map] a piece of the world without its voyage"); return; }
            voyage.zeroX = voyage.place.nodeX * (double)WorldTerrain.Cell(voyage.st);
            voyage.zeroZ = voyage.place.nodeZ * (double)WorldTerrain.Cell(voyage.st);
            var w = Dress(b, voyage.place, Vector3.zero, null, 0, 0, SeaNumbers, Flora != null ? Flora.LookNow() : default);
            long dressed = t.ElapsedMilliseconds;
            w.skin = new LandSkin();
            for (var e = w.skin.Fill(w.cloth, true); e.MoveNext();) { }
            LandSkin.DropStrips();   // whole textures: not wanted again
            long filled = t.ElapsedMilliseconds;
            Map = b.map;
            Offset = w.offset;
            skin = w.skin;
            var material = CustomMaterial(b);
            tiles = new LandTiles(transform, material, TileSide(Map), WorldHigh - WorldLow);
            ApplyPixelError();
            w.land = GroundOf(w);
            for (var e = tiles.Bring(w.sheet, w.land.Place); e.MoveNext();) { }
            skin = null;   // Wear puts it on
            Wear(w);
            Debug.Log($"[Map] seed {lastSeed} made in {b.seconds:F2} s (worker), the first window dressed in {dressed} ms, its textures in {filled - dressed} ms, its tiles in {t.ElapsedMilliseconds - filled} ms; stages: {b.stages}");
        }

        LandGround GroundOf(Window w) =>
            new LandGround(tiles, w.fine, w.cloth.samples, w.skin.heights,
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
            hudPlain = b.hudMinimap; hudDeep = b.hudMinimapDeep; hudShowsDeep = w.deep;
            tiles.Show(w.sheet);
            WearTextures();
            if (Flora != null) Flora.Wear(w.flora, w.offset);
            PlaceTerrain();
            old?.Drop();
        }

        // ------------------------------------------------------------------ sailing on

        /// <summary>Tiles to go on by along an axis where she is so far from the middle.</summary>
        static int Steps(float off, float side)
        {
            float a = Mathf.Abs(off);
            int n = a > StartAt ? Mathf.Max(LeadTiles, Mathf.RoundToInt(a / side + 1f)) : Mathf.RoundToInt(a / side);
            return off < 0f ? -n : n;
        }

        /// <summary>Once a frame.</summary>
        void Sail()
        {
            if (voyage == null || skin == null || sailor == null || Map == null) return;
            Vector3 at = sailor.position - Offset;
            float far = Mathf.Max(Mathf.Abs(at.x), Mathf.Abs(at.z)), edge = Map.size * 0.5f - WorldTerrain.RimWidth(voyage.st) - far;
            float side = TileSide(Map);
            Warm();
            if (bringing == null)
            {
                if (!Streaming || far <= StartAt || edge < 0f || FarIslands.Pending || Time.unscaledTime < retryAt) return;
                aheadX = Steps(at.x, side);
                aheadZ = Steps(at.z, side);
                bringing = Bring(aheadX, aheadZ);
            }
            // turned back or aside: in that window she would be nearer to a side than in this one
            else if (!Streaming || Mathf.Max(Mathf.Abs(at.x - aheadX * side), Mathf.Abs(at.z - aheadZ * side)) > Mathf.Max(far, LeadTiles * side - TurnedBack)) { StopBringing(); return; }
            if (edge < HurryUnder) MapThreads.Hurry();
            using var perf = Core.PerfTimer.Measure("World.Stream");
            float limit = edge < NoLimitUnder ? Mathf.Max(LateLimit, FrameLimit) : FrameLimit;
            var t = Stopwatch.StartNew();
            try
            {
                while (bringing.MoveNext())
                    if (bringing.Current == Wait || t.Elapsed.TotalMilliseconds >= limit) return;
                bringing = null;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                StopBringing();
                retryAt = Time.unscaledTime + 30f;
            }
        }

        /// <summary>She has come far enough along to show it, or there is no time to wait.</summary>
        bool Due
        {
            get
            {
                Vector3 at = sailor.position - Offset;
                float far = Mathf.Max(Mathf.Abs(at.x), Mathf.Abs(at.z));
                return far >= SwapAt || Map.size * 0.5f - WorldTerrain.RimWidth(voyage.st) - far < NoLimitUnder;
            }
        }

        /// <summary>The next window from its making to its showing, by short steps.</summary>
        IEnumerator Bring(int tilesX, int tilesZ)
        {
            var clock = Stopwatch.StartNew();
            var v = voyage;
            int nodes = (Map.resolution - 1) / 16;
            int nx = v.place.nodeX + tilesX * nodes, nz = v.place.nodeZ + tilesZ * nodes;
            float cell = WorldTerrain.Cell(v.st);
            int island = WorldTerrain.Nearest(v.world, nx * cell, nz * cell, 100000f);
            var place = new WorldPlace(island >= 0 ? island : v.place.island, nx, nz);
            var offset = v.OffsetOf(place);
            var was = fine;
            var sea = SeaNumbers;
            var plants = Flora != null ? Flora.LookNow() : default;
            var known = new Dictionary<int, HarborDistrict>(harborPlans);
            var making = Task.Run(() =>
            {
                MapThreads.InBackground();
                var b = BuildPlace(v.world, place, v.st, v.hr, v.ar, v.blur, v.fs, new BuildProgress(), v.key, v.dir,
                                   ports: NearbyPorts(v.world, place, v.st), known: known);
                var made = Dress(b, place, offset, was, tilesX, tilesZ, sea, plants);
                b.heights = null;   // big, and not wanted any more
                b.alpha = null;
                return made;
            });
            var far = FarIslands.Ahead(v.world, place, v.st, making, () => making.Result.b.map, i => IslandOf(v.world, i, v.st, v.key, v.dir));
            while (!making.IsCompleted) yield return Wait;
            var w = coming = making.Result;   // a failure is thrown here
            w.far = far;
            long made2 = clock.ElapsedMilliseconds;

            if (hudShowsDeep && w.b.hudMinimapDeep != null) { w.cloth.chart = w.b.hudMinimapDeep; w.deep = true; }
            w.skin = new LandSkin();
            for (var e = w.skin.Fill(w.cloth, false); e.MoveNext();) yield return null;
            w.land = GroundOf(w);
            LandShade.Ahead(w.land);
            for (var e = tiles.Bring(w.sheet, w.land.Place); e.MoveNext();) yield return null;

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
            while (!Due || !LandShade.AheadReady) yield return Wait;
            if (far != null) for (var e = far.Look(); e.MoveNext();) yield return Wait;   // the horizon from where she is now
            while (!LandShade.AheadReady) yield return Wait;
            yield return Wait;   // the change has a frame of its own

            var swap = Stopwatch.StartNew();
            Vector3 before = Offset;
            coming = null;   // it is the shown one from here on
            float half = Map.size * 0.5f - WorldTerrain.RimWidth(v.st), side = TileSide(Map);
            Wear(w);
            v.place = place;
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
            var changed = new List<Rect>();
            for (int k = 0; k < w.sheet.same.Length; k++)
                if (!w.sheet.same[k]) changed.Add(new Rect(k % w.sheet.across * side, k / w.sheet.across * side, side, side));
            GroundBake.Moved(Map.size, Corner, changed);
            LandShade.Moved();
            if (Flora != null) Flora.Grow(new Vector2(before.x, before.z), half);
            far?.Show();
            w.far = null;
            Debug.Log(FormattableString.Invariant($"[Stream] window {tilesX:+0;-0;0}, {tilesZ:+0;-0;0} tiles on: made in {made2} ms, brought in {ready - made2} ms, waited {clock.ElapsedMilliseconds - ready} ms; {changed.Count} tiles changed; shown in {swap.Elapsed.TotalMilliseconds:F1} ms; scene {Offset.x:F0}, {Offset.z:F0}"));
        }

        /// <summary>What was being brought is let go; the worker's part ends by itself and is lost.</summary>
        void StopBringing()
        {
            bringing = null;
            var w = coming;
            coming = null;
            LandShade.Ahead(null);
            tiles?.Forget();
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
            tiles?.Drop();
            tiles = null;
            skin?.Drop();
            skin = null;
            land = null;
            LandSkin.DropStrips();
            harborPlans.Clear();
            warmed.Clear();
            sailor = null;
            voyage = null;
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
            tiles.Carry(by);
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
        readonly HashSet<int> warmed = new HashSet<int>();

        /// <summary>The files of the islands she may come to, one by one, the nearest first: a big one takes half a minute.</summary>
        void Warm()
        {
            if (!Streaming || Time.unscaledTime < warmAt || voyage.key == null || warming != null && !warming.IsCompleted || bringing != null) return;
            warmAt = Time.unscaledTime + 2f;
            var v = voyage;
            float x = (float)(v.zeroX + sailor.position.x), z = (float)(v.zeroZ + sailor.position.z), best = WarmWithin;
            int next = -1;
            for (int i = 0; i < v.world.islands.Count; i++)
            {
                var p = v.world.islands[i];
                float d = Mathf.Sqrt((p.x - x) * (p.x - x) + (p.z - z) * (p.z - z)) - p.radius;
                if (d < best && !warmed.Contains(i)) { best = d; next = i; }
            }
            if (next < 0) return;
            warmed.Add(next);
            warming = Task.Run(() =>
            {
                MapThreads.InBackground();
                if (File.Exists(IslandFile(v.world, next, v.key, v.dir))) return;
                try { IslandOf(v.world, next, v.st, v.key, v.dir); TrimPlaces(v.dir, PlacesLimit); }
                catch (Exception e) { Debug.LogWarning($"[Map] island {next} not made ahead: {e.GetType().Name}: {e.Message}"); }
            });
        }
    }
}
