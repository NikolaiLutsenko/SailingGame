using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SailingGame.MapGen;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SailingGame.World
{
    /// <summary>
    /// The career's islands as the battle's map (MECHANICS.md M22.8, #305): a <see cref="WorldPlace"/> made on the worker
    /// from the passports, instead of a map of a seed. Two kinds of files are kept beside the saves, in the form of the
    /// game's map cache (IslandMap.GameCache.cs): the finished square, and each island by itself, which other squares hold
    /// too. Each kind has a limit of its own (<see cref="PlacesLimit"/>, <see cref="IslandsLimit"/>): the files of another
    /// version of the map's code go first, then the ones not used longest.
    /// </summary>
    public partial class IslandMap
    {
        /// <summary>The heights' range in the world's windows, m: one for all, or the same land would have other numbers in each.</summary>
        const float WorldLow = -80f, WorldHigh = 920f;

        public const long PlacesLimit = 3L << 29, IslandsLimit = 1L << 30, TilesLimit = 3L << 30, WoodsLimit = 1L << 29;   // the user's: 6 GB in all. A window ≈ 35 MB, an island ≈ 1 MB (368 in a world), its trees up to 40

        /// <summary>The files' folder, one for all the copies of the game on the machine. First asked on the main thread (StartPlace).</summary>
        static string PlacesDir => placesDir ??= Path.GetFullPath(Path.Combine(Application.persistentDataPath, "Career", "Places"));   // whole: compared with the files' own (PlaceUsed)
        static string placesDir;

        /// <summary>The next battle takes this square of the world: read from the disk or made, in the background.</summary>
        public void StartPlace(WorldData world, WorldPlace place, HarborChannel? channel = null, HarborDistrict district = null)
        {
            if (!Application.isPlaying) return;
            nextOpen = nextIce = false;
            var st = settings;
            int hr = heightmapResolution, ar = alphamapResolution, blur = seabedBlur;
            var fl = Flora;
            IslandFlora.Settings? fs = fl != null && !NoFlora ? fl.Capture() : (IslandFlora.Settings?)null;
            string key = MapKey(st, hr, ar, blur, fs), dir = PlacesDir;
            var p = pendingProgress = new BuildProgress();
            int s = pendingSeed = WorldTerrain.SeedOf(world);
            var ports = !channel.HasValue && district == null ? NearbyPorts(world, place, st) : null;
            pendingGameName = null;
            string file = pendingGameFile = key != null && !channel.HasValue && district == null ? PlaceFile(dir, key, world, place, st, ports) : null;
            pending = file != null ? RunAhead(() => BuildGameCached(file, s, Make, p)) : RunAhead(Make);
            takeNext = true;
            placeNext = place;
            voyageNext = new Voyage { world = world, place = place, st = st, hr = hr, ar = ar, blur = blur, fs = fs, key = key, dir = dir };
            FarIslands.Prepare(world, place, st, pending, i => IslandOf(world, i, st, key, dir), i => HasIsland(world, i, key, dir), WoodsOf(world, st, fs, key, dir));
            Built Make() => BuildPlace(world, place, st, hr, ar, blur, fs, p, key, dir, channel, district, ports);
        }

        /// <summary>The square being made (or made) as the next map; null: the next map is a battle's.</summary>
        public WorldPlace? PlaceNext => pending != null ? placeNext : null;
        WorldPlace? placeNext;
        /// <summary>A square is still being made.</summary>
        public bool PlaceBusy => PlaceNext != null && !pending.IsCompleted;

        /// <summary>The career is left: its square is not the next battle's map. One still being made is finished and lost.</summary>
        public void DropPlace()
        {
            if (PlaceNext == null) return;
            pending = null;
            pendingGameFile = pendingGameName = null;
            pendingProgress = null;
            placeNext = null;
            takeNext = false;
        }

        /// <summary>The square made by <see cref="StartPlace"/> goes in, its middle at the scene's zero. False: it could not be made.</summary>
        public bool ShowPlace()
        {
            OpenSea = false;
            LastSpotFound = true;
            var b = TakeNext();
            takeNext = false;
            placeNext = null;
            if (b == null) return false;
            Apply(b);
            Offset = Vector3.zero;
            PlaceTerrain();
            if (b.harbors != null && b.harbors.Length > 0)
            {
                float mx = b.map.noiseX, mz = b.map.noiseZ;
                var visible = new List<HarborDistrict>();
                foreach (var district in b.harbors)
                {
                    var quay = QuayPreview.PlaceDistrict(this, Land, district, mx, mz);
                    if (quay == null) continue;
                    harborModels.Add(district.portId, quay);
                    harborPlans[district.portId] = district;
                    visible.Add(district);
                }
                if (visible.Count > 0) SetHarborSurf(visible, mx, mz);
            }
            Changed?.Invoke(this);
            return Map != null;
        }

        readonly Dictionary<int, Transform> harborModels = new Dictionary<int, Transform>();

        internal Transform HarborQuay(int id) => harborModels.TryGetValue(id, out var quay) ? quay : null;

        internal HarborDistrict HarborPlan(int id) => harborPlans.TryGetValue(id, out var plan) ? plan : null;

        void ClearHarbors()
        {
            foreach (var quay in harborModels.Values)
                if (quay != null)
                {
                    var group = quay.parent.gameObject;
                    group.SetActive(false);
                    Destroy(group);
                }
            harborModels.Clear();
            harborPlans.Clear();
            ClearHarborSurf();
        }

        /// <summary>The square shown goes: its terrain, plants and textures are let go, the open sea stays (#326).</summary>
        public void ClosePlace()
        {
            if (Map == null) return;
            DestroyTerrain();
            if (mirrorMaxTex != null) DestroyImmediate(mirrorMaxTex);
            mirrorMaxTex = null;
            nav = null;
            fine = null;
            if (Flora != null) Flora.SetData(null);
            PushWater();
            Changed?.Invoke(this);
        }

        /// <summary>Water round a ship put down by <see cref="SeaSpot"/>, m, and how far from the square's rim she is put.</summary>
        const float SeaRoom = 100f, SeaFromRim = 800f, FarSpot = 500f;

        /// <summary>
        /// The nearest place to (<paramref name="x"/>, <paramref name="z"/>), scene m, for a ship of this draught: the
        /// battle's depth and <see cref="SeaRoom"/> round her, with a way out to the open sea. Tight waters: less of both.
        /// </summary>
        public bool SeaSpot(ref float x, ref float z, float draft)
        {
            var m = Map;
            if (m == null) return false;
            x -= Offset.x;
            z -= Offset.z;
            float h = m.size * 0.5f - SeaFromRim;
            x = Mathf.Clamp(x, -h, h);
            z = Mathf.Clamp(z, -h, h);
            int n = m.resolution, rim = Mathf.CeilToInt(SeaFromRim / m.cellSize);
            // the water she can sail in from the open sea at the rim
            var open = new bool[n * n];
            var queue = new Queue<int>();
            float keel = -(draft + 1f);
            void Try(int k) { if (!open[k] && m.height[k] < keel) { open[k] = true; queue.Enqueue(k); } }
            for (int i = 0; i < n; i++) { Try(i); Try((n - 1) * n + i); Try(i * n); Try(i * n + n - 1); }
            while (queue.Count > 0)
            {
                int k = queue.Dequeue(), i = k % n, j = k / n;
                if (i > 0) Try(k - 1);
                if (i < n - 1) Try(k + 1);
                if (j > 0) Try(k - n);
                if (j < n - 1) Try(k + n);
            }
            float found = float.MaxValue, fx = x, fz = z;   // among shoals good water may be far: the tight is taken if much nearer
            foreach (var (depth, room) in new[] { (Mathf.Max(minDepth, draft + 3f), SeaRoom), (draft + 2f, SeaRoom * 0.5f) })
            {
                int r = Mathf.CeilToInt(room / m.cellSize), at = -1;
                float best = float.MaxValue;
                for (int j = rim; j < n - rim; j++)
                    for (int i = rim; i < n - rim; i++)
                    {
                        int k = j * n + i;
                        float dx = m.WorldX(i) - x, dz = m.WorldZ(j) - z, d = dx * dx + dz * dz;
                        if (d >= best || !open[k] || !Clear(i, j, r, -depth)) continue;
                        best = d;
                        at = k;
                    }
                if (at < 0 || best > found * 0.25f) continue;
                found = best;
                fx = m.WorldX(at % n) + Offset.x;
                fz = m.WorldZ(at / n) + Offset.z;
                if (best < FarSpot * FarSpot) break;
            }
            x = fx;
            z = fz;
            return found < float.MaxValue;

            bool Clear(int ci, int cj, int r, float below)
            {
                for (int j = -r; j <= r; j++)
                    for (int i = -r; i <= r; i++)
                        if (i * i + j * j <= r * r && m.height[(cj + j) * n + ci + i] > below) return false;
                return true;
            }
        }

        static Func<int, IslandWoods.Grove> WoodsOf(WorldData world, MapGenSettings st, IslandFlora.Settings? fs, string key, string dir) =>
            fs.HasValue ? i => IslandWoods.Of(world, i, st, fs.Value, WoodsFile(world, i, key, dir), () => IslandOf(world, i, st, key, dir)) : (Func<int, IslandWoods.Grove>)null;

        static Built BuildPlace(WorldData world, WorldPlace place, MapGenSettings st, int hr, int ar, int blur, IslandFlora.Settings? fs,
                                BuildProgress p, string key, string dir, HarborChannel? channel = null, HarborDistrict district = null,
                                List<Port> ports = null, Dictionary<int, HarborDistrict> known = null)
        {
            float done = 0f, all = WorldTerrain.IslandsIn(world, place, st).Count;
            float mx = WorldTerrain.X(place, st), mz = WorldTerrain.Z(place, st);
            var districts = new List<HarborDistrict>();
            // #375: what is kept of it on the disk
            WorldTiles store = null;
            WorldTiles.Window kept = null;
            int tileX = place.nodeX / WorldTerrain.TileNodes - WorldTiles.Across / 2, tileZ = place.nodeZ / WorldTerrain.TileNodes - WorldTiles.Across / 2;
            if (key != null && dir != null && !channel.HasValue && district == null && ports != null && fs.HasValue && UseTiles
                && hr == WorldTiles.Across * WorldTiles.Fine + 1 && ar == WorldTiles.Across * WorldTiles.Soil
                && WorldTerrain.OnTiles(place.nodeX) == place.nodeX && WorldTerrain.OnTiles(place.nodeZ) == place.nodeZ)
            {
                store = WorldTiles.Of(dir, TilesOf(key, world));
                known = known != null ? new Dictionary<int, HarborDistrict>(known) : new Dictionary<int, HarborDistrict>();
            }
            Action<MapData, float[,], float, float> grade = null;
            if (district != null)
                grade = (map, heights, min, span) => district.GradeTerrain(map, heights, min, span, mx, mz);
            else if (ports != null && ports.Count > 0)
                grade = (map, heights, min, span) =>
                {
                    int res = heights.GetLength(0);
                    float step = map.size / (res - 1);
                    float Grid(int i, int j) => min + heights[j, i] * span;
                    float Ground(float x, float z)
                    {
                        float u = (x - map.origin) / step, v = (z - map.origin) / step;
                        int i = Mathf.FloorToInt(u), j = Mathf.FloorToInt(v);
                        return Mathf.Lerp(Mathf.Lerp(Grid(i, j), Grid(i + 1, j), u - i),
                                          Mathf.Lerp(Grid(i, j + 1), Grid(i + 1, j + 1), u - i), v - j);
                    }
                    bool Dug(int z, int x) => kept != null && kept.Has(z, x);
                    bool Safe(HarborDistrict plan) => plan.CanGrade(mx, mz, map.origin, step, res, Grid);
                    float edge = map.origin + map.size - step;
                    float DockGround(float x, float z) => x < map.origin || z < map.origin || x >= edge || z >= edge ? float.PositiveInfinity : Ground(x, z);
                    foreach (var port in ports)
                    {
                        if (known != null && known.TryGetValue(port.id, out var stands))   // built already in the window she comes from
                        {
                            stands.GradeTerrain(map, heights, min, span, mx, mz, Dug);
                            districts.Add(stands);
                            continue;
                        }
                        var plan = HarborPlanner.WantsLarge(world, port) ? HarborPlanner.Fit(map, mx, mz, port, true, Ground, Safe) : null;
                        plan ??= HarborPlanner.Fit(map, mx, mz, port, false, Ground, Safe);
                        plan ??= HarborPlanner.Fit(map, mx, mz, port, false, Ground, Safe, landingOnly: true);
                        if (plan == null) { Debug.Log($"[Harbor] {port.id} {port.name}: no suitable site in this place"); continue; }
                        plan.GradeTerrain(map, heights, min, span, mx, mz, Dug);
                        districts.Add(plan);
                        Debug.Log(FormattableString.Invariant($"[Harbor] {port.id} {port.name}: {plan.piers.Length} structures, minimum {plan.MinimumDepth(mx, mz, map.origin, step, res, Grid):F2} m"));
                    }
                    foreach (var plan in districts)
                        if (known == null || !known.ContainsKey(plan.portId)) plan.timberLayout = HarborDocks.Fit(plan, mx, mz, DockGround);
                };
            // where the window lies, for the rocks' store
            var at = new MapData { seed = WorldTerrain.SeedOf(world), world = true, cellSize = WorldTerrain.Cell(st), resolution = WorldTiles.Across * WorldTiles.Nodes + 1, noiseX = mx, noiseZ = mz };
            at.size = (at.resolution - 1) * at.cellSize;
            at.origin = -at.size * 0.5f;
            if (store != null)
            {
                var t = Stopwatch.StartNew();
                kept = store.Take(tileX, tileZ, at, ports, known, HarborReach);
                Debug.Log($"[Tiles] {kept.had} of the window's 256 tiles read in {t.ElapsedMilliseconds} ms");
            }
            var built = Build(WorldTerrain.SeedOf(world), st, hr, ar, blur, fs, p, () =>
            {
                var map = WorldTerrain.Compose(world, place, st, i =>
                {
                    var island = IslandOf(world, i, st, key, dir);
                    p.value = 0.4f * ++done / all;   // asked for one by one
                    return island;
                });
                if (channel.HasValue)
                {
                    if (channel.Value.TryDredge(map, out float end, out double volume))
                        Debug.Log(FormattableString.Invariant($"[Quay] graded channel to naturally deep water at {end:F0} m, cut {volume:F0} m³"));
                    else
                        Debug.LogError("[Quay] the approach does not reach naturally deep water");
                }
                return map;
            }, grade, fs.HasValue ? () => IslandWoods.Within(WorldTerrain.IslandsIn(world, place, st), mx, mz, WoodsOf(world, st, fs, key, dir)) : (Func<List<IslandFlora.Instance>>)null, kept);
            if (districts.Count > 0) built.harbors = districts.ToArray();
            if (store != null)
            {
                // a harbour not planned here (too near the edge, no site) may dig here yet: those tiles are not finished
                var later = world.ports.FindAll(q => q.island >= 0 && !districts.Exists(d => d.portId == q.id));
                store.Keep(kept, tileX, tileZ, at, built.heights, built.control, ControlRes(built.control), districts, (x0, z0, side) =>
                {
                    foreach (var q in later)
                        if (q.site.x > x0 - HarborReach && q.site.x < x0 + side + HarborReach && q.site.z > z0 - HarborReach && q.site.z < z0 + side + HarborReach) return true;
                    return false;
                });
                WorldTiles.Done(kept);
            }
            return built;
        }

        /// <summary>How far from its port a harbour may dig, m (HarborPlanner looks so far round it).</summary>
        const float HarborReach = 2200f;
        /// <summary>For the checks: off, every window is made whole.</summary>
        internal static bool UseTiles = true;

        /// <summary>The beginning of the names of a world's files of tiles: the code, the settings and all the world is made of.</summary>
        static string TilesOf(string key, WorldData world)
        {
            lock (tilesOfLock)
            {
                if (tilesOf.world == world && tilesOf.key == key) return tilesOf.name;
                var all = new List<int>();
                for (int i = 0; i < world.islands.Count; i++) all.Add(i);
                var where = new StringBuilder(world.floor ?? "");
                foreach (var p in world.ports)
                    if (p.island >= 0) where.Append(FormattableString.Invariant($"|{p.id}:{p.island}:{p.site.x:R},{p.site.z:R}:{HarborPlanner.WantsLarge(world, p)}"));
                tilesOf = (world, key, $"tiles_{CodeTag}_{HashOf(key, world, all, where.ToString()):x16}_");
                return tilesOf.name;
            }
        }
        static readonly object tilesOfLock = new object();
        static (WorldData world, string key, string name) tilesOf;

        static string IslandFile(WorldData world, int index, string key, string dir) =>
            key != null ? Path.Combine(dir, $"island_{CodeTag}_{HashOf(key, world, new List<int> { index }, ""):x16}.map") : null;

        static string WoodsFile(WorldData world, int index, string key, string dir) => IslandFile(world, index, key, dir) is string f ? Path.Combine(dir, "woods_" + Path.GetFileName(f).Substring("island_".Length)) : null;

        static bool HasIsland(WorldData world, int index, string key, string dir) => key != null && File.Exists(IslandFile(world, index, key, dir));

        static MapData IslandAlone(WorldData world, int index, MapGenSettings st, string key, string dir)
        {
            var t = Stopwatch.StartNew();
            string file = IslandFile(world, index, key, dir);
            int seed = WorldTerrain.SeedOf(world);
            if (file != null && File.Exists(file))
            {
                try
                {
                    var read = ReadGameCache(file, seed, false);
                    if (read != null) { PlaceUsed(file); return read.map; }
                }
                catch (Exception e) { Debug.LogWarning($"[Map] {Path.GetFileName(file)}: {e.GetType().Name}: {e.Message}"); }
            }
            var map = WorldTerrain.MakeIsland(world, index, st);
            map.channel = IslandFlora.ChannelMap(map);
            long made = t.ElapsedMilliseconds;
            string wrote = "not stored";
            if (file != null)
                try { wrote = WriteGameCache(file, seed, new Built { map = map }); }
                catch (Exception e) { wrote = $"not written: {e.GetType().Name}: {e.Message}"; }
            Debug.Log($"[Map] island {index} ({world.islands[index].type}, {map.size / 1000f:F1} km grid) made in {made} ms; {wrote}");
            return map;
        }

        static List<Port> NearbyPorts(WorldData world, WorldPlace place, MapGenSettings st)
        {
            float mx = WorldTerrain.X(place, st), mz = WorldTerrain.Z(place, st);
            float limit = st.mapSize * st.worldScale * .5f - 420f;
            return world.ports.FindAll(p => p.island >= 0 && Mathf.Abs(p.site.x - mx) < limit && Mathf.Abs(p.site.z - mz) < limit);
        }

        static string PlaceFile(string dir, string key, WorldData world, WorldPlace place, MapGenSettings st, List<Port> ports)
        {
            var where = new StringBuilder($"{place.island},{place.nodeX},{place.nodeZ}");
            if (!string.IsNullOrEmpty(world.floor)) where.Append(FormattableString.Invariant($"|floor {Fnv(Encoding.UTF8.GetBytes(world.floor), 0, -1):x16}"));
            if (ports.Count > 0) where.Append("|harbor-layout 2");
            foreach (var p in ports)
                where.Append(FormattableString.Invariant($"|{p.id}:{p.island}:{p.site.x:R},{p.site.z:R}:{HarborPlanner.WantsLarge(world, p)}"));
            return Path.Combine(dir, $"place_{CodeTag}_{HashOf(key, world, WorldTerrain.IslandsIn(world, place, st), where.ToString()):x16}.map");
        }

        /// <summary>The islands go in by what they are made of, not by the world's seed: a saved world may come from an older
        /// generator than a new one of the same seed.</summary>
        static ulong HashOf(string key, WorldData world, List<int> islands, string where)
        {
            var sb = new StringBuilder(key);
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            sb.Append('|').Append(world.seed).Append('|').Append(where).Append('|').Append(world.windAng.ToString("R", ci));
            foreach (int i in islands)
            {
                var p = world.islands[i];
                sb.Append('|').Append((int)p.type).Append(',').Append(p.seed).Append(',').Append((int)p.theme).Append(',').Append(p.elaborate);
                foreach (float f in new[] { p.x, p.z, p.radius, p.sizeScale, p.angle, p.windAng }) sb.Append(',').Append(f.ToString("R", ci));
                if (p.foot == null || p.foot.Length == 0) continue;
                sb.Append(',').Append(Convert.ToBase64String(p.foot)).Append(',').Append(p.footWide).Append(',').Append(p.volcano);
                foreach (float f in new[] { p.footX, p.footZ, p.footRough, p.footRadius }) sb.Append(',').Append(f.ToString("R", ci));
            }
            return Fnv(Encoding.UTF8.GetBytes(sb.ToString()), 0, -1);
        }

        /// <summary>A file read now is the last to go.</summary>
        internal static void PlaceUsed(string file)
        {
            if (placesDir == null || Path.GetDirectoryName(file) != placesDir) return;
            try { File.SetLastWriteTimeUtc(file, DateTime.UtcNow); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        /// <summary>The map code's version in a file's name: the files of the others are never read by this copy.</summary>
        static string CodeTag => CodeHash is string code && code.Length >= 8 ? code.Substring(0, 8) : "none";

        static readonly object trimLock = new object();

        internal static void TrimPlaces(string dir)
        {
            TrimPlaces(dir, "place_", PlacesLimit);
            TrimPlaces(dir, "island_", IslandsLimit);
            TrimPlaces(dir, "tiles_", TilesLimit);
            TrimPlaces(dir, "woods_", WoodsLimit);
        }

        /// <summary>Drops files of one kind until they take at most <paramref name="limit"/> bytes: another version's first
        /// (another copy of the game may still play by it, so only when there is no room), then those used longest ago.</summary>
        static int TrimPlaces(string dir, string kind, long limit)
        {
            lock (trimLock)
            {
                var folder = new DirectoryInfo(dir);
                if (!folder.Exists) return 0;
                foreach (var f in folder.GetFiles("*.tmp"))   // of a game that ended while writing
                    if (DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromHours(1)) Drop(f);
                var files = folder.GetFiles(kind + "*.map");
                string own = kind + CodeTag + "_";
                Array.Sort(files, (a, b) =>
                {
                    bool ownA = a.Name.StartsWith(own, StringComparison.Ordinal), ownB = b.Name.StartsWith(own, StringComparison.Ordinal);
                    return ownA != ownB ? (ownA ? -1 : 1) : b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
                });
                long total = 0;
                int dropped = 0;
                foreach (var f in files)
                {
                    total += f.Length;
                    if (total > limit && Drop(f)) { total -= f.Length; dropped++; }
                }
                if (dropped > 0) Debug.Log($"[Map] {kind}: {dropped} files of old versions or not used longest dropped, {total >> 20} MB kept");
                return dropped;
            }
            static bool Drop(FileInfo f)
            {
                try { f.Delete(); return true; }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return false; }
            }
        }

        /// <summary>The same land made in two windows two tiles apart (#375): how much of each layer differs, by the distance to
        /// the nearer rim. Tiles kept on the disk must not depend on the window they were made in.</summary>
        public static string PlaceSeams(int seed, string dir)
        {
            var st = new MapGenSettings();
            var fs = new IslandFlora.Settings { tree = 1f, bush = 1f, rock = 1f, forest = 1f };
            var world = WorldGenerator.Generate(seed, new WorldSettings());
            int island = 0;
            for (int i = 0; i < world.islands.Count; i++) if (world.islands[i].radius > world.islands[island].radius) island = i;
            const int apart = 2;
            var isl = world.islands[island];
            var at = WorldTerrain.PlaceFor(world, island, isl.x, isl.z, st);
            int nodes = (int)Math.Round(st.mapSize / st.cellSize) / 16 * apart;
            Built Make(int by) => BuildPlace(world, new WorldPlace(island, at.nodeX + by, at.nodeZ), st, 4097, 1024, 3, fs, new BuildProgress(), "selftest", dir);
            Built a = Make(0), b = Make(nodes);
            var report = new StringBuilder("the same land in two windows, % that differs 1, 2, 3 and 4 tiles from the rim (the greatest difference):");
            void Grid(string name, int side, int channels, Func<Built, int, int, int, float> get)
            {
                int cells = side & ~1, tile = cells / 16;
                report.Append($"\n  {name}:");
                for (int rim = 1; rim <= 4; rim++)
                {
                    long all = 0, off = 0;
                    float most = 0f;
                    for (int z = rim * tile; z < cells - rim * tile; z++)
                        for (int x = rim * tile; x < cells - (rim + apart) * tile; x++)
                            for (int c = 0; c < channels; c++)
                            {
                                float d = Math.Abs(get(a, c, z, x + apart * tile) - get(b, c, z, x));
                                all++;
                                if (d > 0f) off++;
                                if (d > most) most = d;
                            }
                    report.Append(FormattableString.Invariant($" {100.0 * off / all:F3} ({most:G3})"));
                }
            }
            int res = a.map.resolution, ar = ControlRes(a.control), plane = ar * ar * 4;
            Grid("ground 16 m, m", res, 1, (w, c, z, x) => w.map.height[z * res + x]);
            Grid("biome", res, 1, (w, c, z, x) => w.map.biome[z * res + x]);
            Grid("moisture", res, 1, (w, c, z, x) => w.map.Moisture[z * res + x]);
            Grid("exposure", res, 1, (w, c, z, x) => w.exposure[z * res + x]);
            Grid("heights, m", 4097, 1, (w, c, z, x) => w.heights[z, x] * (w.maxH - w.minH));
            Grid("layers", ar, 16, (w, c, z, x) => w.control[(c >> 2) * plane + (z * ar + x) * 4 + (c & 3)]);
            string[] shade = { "shade", "rock", "crowns' cover", "wetness" };
            for (int q = 0; q < 4; q++) { int of = q; Grid(shade[q], a.aoRes, 1, (w, c, z, x) => w.ao[(z * w.aoRes + x) * 4 + of]); }
            Grid("river courses", res, 1, (w, c, z, x) => IslandFlora.ChannelMap(w.map)[z * res + x]);
            string[] water = { "water: ground", "water: to the shore", "water: floor", "water: tops" };
            for (int q = 0; q < 4; q++) { int of = q; Grid(water[q], a.waterRes, 1, (w, c, z, x) => Mathf.HalfToFloat(w.water[(z * w.waterRes + x) * 4 + of])); }
            Grid("crowns", SpotRes, 1, (w, c, z, x) => w.spots[z * SpotRes + x]);
            report.Append("\n  plants:");
            float half = a.map.size * 0.5f, side = a.map.size / 16f;
            for (int rim = 1; rim <= 4; rim++)
            {
                float room = half - rim * side, mid = (a.map.noiseX + b.map.noiseX) * 0.5f, wide = room - side * apart * 0.5f;
                HashSet<(uint, ushort)> In(Built w)
                {
                    var set = new HashSet<(uint, ushort)>();
                    foreach (var i in w.flora.items)
                        if (Math.Abs(i.x + w.map.noiseX - mid) < wide && Math.Abs(i.z) < room) set.Add((i.id, i.proto));
                    return set;
                }
                var one = In(a);
                int all = one.Count;
                one.SymmetricExceptWith(In(b));
                report.Append(FormattableString.Invariant($" {100.0 * one.Count / Math.Max(1, all):F3} (of {all})"));
            }
            return report.Append(";\n").ToString();
        }

        /// <summary>The check of the tiles: a window made whole, the same one of its tiles, and the next one with and without them.</summary>
        public static string PlaceTiles(int seed, string dir)
        {
            var st = new MapGenSettings();
            var fs = new IslandFlora.Settings { tree = 1f, bush = 1f, rock = 1f, forest = 1f };
            var world = WorldGenerator.Generate(seed, new WorldSettings());
            int island = 0;
            for (int i = 0; i < world.islands.Count; i++) if (world.islands[i].radius > world.islands[island].radius) island = i;
            var port = world.ports.Find(q => q.island == island);   // the window at a harbour of the biggest island
            float px = port != null ? port.site.x : world.islands[island].x, pz = port != null ? port.site.z : world.islands[island].z;
            var at = WorldTerrain.PlaceFor(world, island, px, pz, st);
            RockSkin.Load();
            var report = new StringBuilder($"tiles, the window ({at.nodeX}, {at.nodeZ}):");
            Built Make(string name, int by, bool tiles, bool rocks, HarborDistrict[] stands = null)
            {
                if (!rocks) RockSkin.ForgetAll();
                UseTiles = tiles;
                try
                {
                    var place = new WorldPlace(island, at.nodeX + by * WorldTerrain.TileNodes, at.nodeZ);
                    var known = new Dictionary<int, HarborDistrict>();
                    if (stands != null) foreach (var d in stands) known[d.portId] = d;
                    var t = Stopwatch.StartNew();
                    var b = BuildPlace(world, place, st, 4097, 1024, 3, fs, new BuildProgress(), "selftest", dir, null, null, NearbyPorts(world, place, st), known);
                    report.Append(FormattableString.Invariant($"\n  {name}: {t.Elapsed.TotalSeconds:F1} s, {b.harbors?.Length ?? 0} harbours, {b.flora.items.Length} plants, {b.rocks?.Length ?? 0} rocks; {b.subTimes.Substring(b.subTimes.LastIndexOf("generator ", StringComparison.Ordinal))}"));
                    if (tiles) WorldTiles.Of(dir, TilesOf("selftest", world)).Finish();
                    return b;
                }
                finally { UseTiles = true; }
            }
            void Compare(string name, Built a, Built b)
            {
                float span = a.maxH - a.minH, most = 0f, inner = 0f;
                int heights = 0, big = 0, layers = 0, mostX = 0, mostZ = 0;
                for (int z = 0; z < 4097; z++)
                    for (int x = 0; x < 4097; x++)
                    {
                        float d = Math.Abs(a.heights[z, x] - b.heights[z, x]) * span;
                        if (d > 0f) heights++;
                        if (d > 0.5f) big++;
                        most = Math.Max(most, d);
                        if (d > inner && Math.Min(Math.Min(x, z), 4096 - Math.Max(x, z)) >= 256) { inner = d; mostX = x; mostZ = z; }
                    }
                int worst = 0;
                for (int i = 0; i < a.control.Length; i++) { int d = Math.Abs(a.control[i] - b.control[i]); if (d > 1) layers++; worst = Math.Max(worst, d); }
                var ids = new HashSet<(uint, ushort)>();
                foreach (var i in a.flora.items) ids.Add((i.id, i.proto));
                int all = ids.Count, twice = b.flora.items.Length;
                var other = new HashSet<(uint, ushort)>();
                foreach (var i in b.flora.items) other.Add((i.id, i.proto));
                twice -= other.Count;
                ids.SymmetricExceptWith(other);
                report.Append(FormattableString.Invariant($"\n  {name}: heights {100.0 * heights / (4097.0 * 4097.0):F3} % differ, {big} points by more than 0.5 m, by {most:F3} m at most, off the outer tiles {inner:F3} m at ({mostX}, {mostZ}): {a.heights[mostZ, mostX] * span + a.minH:F1} m; layers {100.0 * layers / a.control.Length:F3} % by more than 1, {worst} at most; plants {100.0 * ids.Count / Math.Max(1, all):F3} % of {all}, {twice} ids twice; corners of rock {Corners(a)} and {Corners(b)}"));
            }
            static long Corners(Built b) { long n = 0; if (b.rocks != null) foreach (var r in b.rocks) n += r.v.Length; return n; }
            var first = Make("made, nothing kept", 0, true, false);
            var again = Make("the same of tiles", 0, true, false);
            Compare("the two", first, again);
            again = null;
            var next = Make("2 tiles on, of tiles", 2, true, true);
            var whole = Make("2 tiles on, made whole with the same harbours", 2, false, false, next.harbors);
            Compare("the two", whole, next);
            long size = 0;
            foreach (var f in new DirectoryInfo(dir).GetFiles("tiles_*.map")) size += f.Length;
            report.Append(FormattableString.Invariant($"\n  on the disk {size / 1048576f:F1} MB"));
            return report.ToString();
        }

        /// <summary>
        /// The editor's check (PlaceCacheCheck): the biggest island's square and a small one's made, written, read back and
        /// compared; the same square again from the islands' files; the limit kept. Main thread.
        /// </summary>
        public static string PlaceSelfTest(int seed, string dir)
        {
            var report = new StringBuilder();
            bool ok = true;
            var st = new MapGenSettings();
            var fs = new IslandFlora.Settings { tree = 1f, bush = 1f, rock = 1f, forest = 1f };
            var world = WorldGenerator.Generate(seed, new WorldSettings());
            int big = 0, small = 0;
            for (int i = 0; i < world.islands.Count; i++)
            {
                if (world.islands[i].radius > world.islands[big].radius) big = i;
                if (Math.Abs(world.islands[i].radius - 1500f) < Math.Abs(world.islands[small].radius - 1500f)) small = i;
            }
            int s = WorldTerrain.SeedOf(world);
            foreach (int island in new[] { small, big })
            {
                var isl = world.islands[island];
                var place = WorldTerrain.PlaceFor(world, island, isl.x, isl.z, st);
                Built Make() => BuildPlace(world, place, st, 4097, 1024, 3, fs, new BuildProgress(), "selftest", dir);
                var t = Stopwatch.StartNew();
                var made = Make();
                report.Append($"{isl.type} of {isl.radius * 2f / 1000f:F1} km, {made.map.islands.Count} islands in the square: made in {t.ElapsedMilliseconds} ms");
                string file = PlaceFile(dir, "selftest", world, place, st, NearbyPorts(world, place, st));
                t.Restart();
                string wrote = WriteGameCache(file, s, made);
                report.Append($", {wrote}");
                t.Restart();
                var read = ReadGameCache(file, s);
                report.Append($", read in {t.ElapsedMilliseconds} ms");
                t.Restart();
                var again = Make();
                report.Append($", made from the islands' files in {t.ElapsedMilliseconds} ms");
                foreach (var f in GameFields)
                {
                    if (f.Name == nameof(Built.seconds) || f.Name == nameof(Built.stages) || f.Name == nameof(Built.subTimes)) continue;
                    if (read == null || !Equal(f.GetValue(made), f.GetValue(read), f.FieldType)) { ok = false; report.Append($", READ DIFFERS: {f.Name}"); }
                    if (!Equal(f.GetValue(made), f.GetValue(again), f.FieldType)) { ok = false; report.Append($", AGAIN DIFFERS: {f.Name}"); }
                }
                report.Append(";\n");
            }
            long Size() { long n = 0; foreach (var f in new DirectoryInfo(dir).GetFiles("place_*.map")) n += f.Length; return n; }
            var oldest = new DirectoryInfo(dir).GetFiles("place_*.map")[0];
            File.SetLastWriteTimeUtc(oldest.FullName, DateTime.UtcNow.AddDays(-1));
            string stale = Path.Combine(dir, "place_00000000_0.map");   // of another version, though the newest: it goes first
            File.WriteAllBytes(stale, new byte[1]);
            long before = Size(), limit = before - 1;
            int gone = TrimPlaces(dir, "place_", limit);
            bool kept = gone == 1 && !File.Exists(stale) && File.Exists(oldest.FullName);
            gone += TrimPlaces(dir, "place_", limit - 2);
            kept &= gone == 2 && !File.Exists(oldest.FullName) && Size() <= limit;
            report.Append($"files {before >> 20} MB, one byte over the limit twice: {gone} dropped, {(kept ? "the old version, then the oldest" : "NOT the old version, then the oldest")}");
            return (ok && kept ? "OK " : "FAILED ") + report;
        }
    }
}
