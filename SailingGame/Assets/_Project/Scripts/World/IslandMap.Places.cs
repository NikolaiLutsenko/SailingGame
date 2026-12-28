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
    /// too. Together at most <see cref="PlacesLimit"/>; the ones not used longest go first.
    /// </summary>
    public partial class IslandMap
    {
        public const long PlacesLimit = 2L << 30;   // the user's: 2 GB, about 28 places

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
            string file = pendingGameFile = key != null && !channel.HasValue && district == null ? PlaceFile(dir, key, world, place, st, ports) : null;
            pending = file != null ? RunAhead(() => BuildGameCached(file, s, Make, p)) : RunAhead(Make);
            takeNext = true;
            placeNext = place;
            voyageNext = new Voyage { world = world, place = place, st = st, hr = hr, ar = ar, blur = blur, fs = fs, key = key, dir = dir };
            FarIslands.Prepare(world, place, st, pending, i => IslandOf(world, i, st, key, dir));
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
            pendingGameFile = null;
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

        static Built BuildPlace(WorldData world, WorldPlace place, MapGenSettings st, int hr, int ar, int blur, IslandFlora.Settings? fs,
                                BuildProgress p, string key, string dir, HarborChannel? channel = null, HarborDistrict district = null,
                                List<Port> ports = null, Dictionary<int, HarborDistrict> known = null)
        {
            float done = 0f, all = WorldTerrain.IslandsIn(world, place, st).Count;
            float mx = WorldTerrain.X(place, st), mz = WorldTerrain.Z(place, st);
            var districts = new List<HarborDistrict>();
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
                    bool Safe(HarborDistrict plan) => plan.CanGrade(mx, mz, map.origin, step, res, Grid);
                    foreach (var port in ports)
                    {
                        if (known != null && known.TryGetValue(port.id, out var stands))   // built already in the window she comes from
                        {
                            stands.GradeTerrain(map, heights, min, span, mx, mz);
                            districts.Add(stands);
                            continue;
                        }
                        var plan = HarborPlanner.WantsLarge(world, port) ? HarborPlanner.Fit(map, mx, mz, port, true, Ground, Safe) : null;
                        plan ??= HarborPlanner.Fit(map, mx, mz, port, false, Ground, Safe);
                        plan ??= HarborPlanner.Fit(map, mx, mz, port, false, Ground, Safe, landingOnly: true);
                        if (plan == null) { Debug.Log($"[Harbor] {port.id} {port.name}: no suitable site in this place"); continue; }
                        plan.GradeTerrain(map, heights, min, span, mx, mz);
                        districts.Add(plan);
                        Debug.Log(FormattableString.Invariant($"[Harbor] {port.id} {port.name}: {plan.piers.Length} structures, minimum {plan.MinimumDepth(mx, mz, map.origin, step, res, Grid):F2} m"));
                    }
                };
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
            }, grade);
            if (districts.Count > 0) built.harbors = districts.ToArray();
            return built;
        }

        static string IslandFile(WorldData world, int index, string key, string dir) =>
            key != null ? Path.Combine(dir, $"island_{HashOf(key, world, new List<int> { index }, ""):x16}.map") : null;

        /// <summary>Worker thread: one island from its file, or made and written.</summary>
        static MapData IslandOf(WorldData world, int index, MapGenSettings st, string key, string dir)
        {
            lock (gates.GetOrAdd(index, _ => new object())) return IslandAlone(world, index, st, key, dir);
        }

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
            foreach (var p in ports)
                where.Append(FormattableString.Invariant($"|{p.id}:{p.island}:{p.site.x:R},{p.site.z:R}:{HarborPlanner.WantsLarge(world, p)}"));
            return Path.Combine(dir, $"place_{HashOf(key, world, WorldTerrain.IslandsIn(world, place, st), where.ToString()):x16}.map");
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
        static void PlaceUsed(string file)
        {
            if (placesDir == null || Path.GetDirectoryName(file) != placesDir) return;
            try { File.SetLastWriteTimeUtc(file, DateTime.UtcNow); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        static readonly object trimLock = new object();

        /// <summary>Drops the files used longest ago until the folder holds at most <paramref name="limit"/> bytes.</summary>
        static int TrimPlaces(string dir, long limit)
        {
            lock (trimLock)
            {
                var folder = new DirectoryInfo(dir);
                if (!folder.Exists) return 0;
                foreach (var f in folder.GetFiles("*.tmp"))   // of a game that ended while writing
                    if (DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromHours(1)) Drop(f);
                var files = folder.GetFiles("*.map");
                Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                long total = 0;
                int dropped = 0;
                foreach (var f in files)
                {
                    total += f.Length;
                    if (total > limit && Drop(f)) { total -= f.Length; dropped++; }
                }
                if (dropped > 0) Debug.Log($"[Map] places: {dropped} files not used longest dropped, {total >> 20} MB kept");
                return dropped;
            }
            static bool Drop(FileInfo f)
            {
                try { f.Delete(); return true; }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return false; }
            }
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
            long Size() { long n = 0; foreach (var f in new DirectoryInfo(dir).GetFiles("*.map")) n += f.Length; return n; }
            var oldest = new DirectoryInfo(dir).GetFiles("place_*.map")[0];
            File.SetLastWriteTimeUtc(oldest.FullName, DateTime.UtcNow.AddDays(-1));
            long before = Size(), limit = before - 1;
            int gone = TrimPlaces(dir, limit);
            bool kept = gone == 1 && !File.Exists(oldest.FullName) && Size() <= limit;
            report.Append($"files {before >> 20} MB, one byte over the limit: {gone} dropped, {(kept ? "the oldest" : "NOT the oldest alone")}");
            return (ok && kept ? "OK " : "FAILED ") + report;
        }
    }
}
