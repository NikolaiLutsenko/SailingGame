using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SailingGame.Career;
using SailingGame.MapGen;
using SailingGame.World;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>Caches the small overview of the career map and prepares it ahead while the menu is open.</summary>
    static class CareerChartMaker
    {
        public const int Size = 1024;

        sealed class Job
        {
            public WorldData world;
            public Task<(byte[] packed, WorldMapPainter.Rose rose, string file, bool cached)> task;
            public Task<string> file;
            public CancellationTokenSource stop;
            public ParallelOptions cores;
        }
        static Job job;

        /// <summary>What every picture needs, made once on a worker: the engravings, and their hash with the code's for the files' names.</summary>
        public sealed class Shared
        {
            public WorldMapPainter.Engraving[] engravings;
            public ulong hash;
            public string folder;   // null: no hash of the code, nothing is kept

            public string FileOf(WorldData w) => folder == null ? null : CareerChartFile.PathFor(folder, w, Size, hash);
        }
        static Task<Shared> files;

        public static Task<Shared> Files
        {
            get
            {
                if (files != null) return files;
                var assets = Resources.LoadAll<TextAsset>("CareerChart");
                Array.Sort(assets, (a, b) => string.CompareOrdinal(a.name, b.name));
                var bytes = Array.ConvertAll(assets, a => a.bytes);
                var names = Array.ConvertAll(assets, a => a.name);
                foreach (var a in assets) Resources.UnloadAsset(a);
                string code = IslandMap.CodeHash, folder = code != null ? Path.Combine(Application.persistentDataPath, "Career", "Charts") : null;
                return files = Task.Run(() => new Shared
                {
                    engravings = Array.ConvertAll(names, n => new WorldMapPainter.Engraving(n, bytes[Array.IndexOf(names, n)])),
                    hash = CareerChartFile.Hash(code, bytes),
                    folder = folder,
                });
            }
        }

        /// <summary>The picture is painted for a map that is open: not to be stopped.</summary>
        public static bool Wanted { get; private set; }

        /// <summary>The overview, from its file or painted into it. A map asks for it.</summary>
        public static Task<(byte[] packed, WorldMapPainter.Rose rose, string file, bool cached)> Want(WorldData world, out Task<string> cacheFile)
        {
            var j = Begin(world);
            Wanted = true;
            j.cores.MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2);
            cacheFile = j.file;
            return j.task;
        }

        /// <summary>The map is closed or has its picture. One still being painted goes on quietly.</summary>
        public static void Release(WorldData world)
        {
            if (job == null || !Same(job.world, world)) return;
            Wanted = false;
            job.cores.MaxDegreeOfParallelism = MapThreads.Few;
            if (job.task.IsCompleted) job = null;
        }

        /// <summary>Paints it before it is asked for.</summary>
        public static void Ahead(WorldData world)
        {
            if (!Wanted) Begin(world);
        }

        /// <summary>Lets go of a finished picture nobody has asked for: it is in its file.</summary>
        public static void Tidy()
        {
            if (!Wanted && job != null && job.task.IsCompleted) job = null;
        }

        /// <summary>Stops one painted ahead. True: there was one, not done.</summary>
        public static bool Stop()
        {
            if (Wanted || job == null) return false;
            bool was = !job.task.IsCompleted;
            job.stop.Cancel();
            job = null;
            return was;
        }

        /// <summary>A save read twice is the same world in two objects.</summary>
        static bool Same(WorldData a, WorldData b)
        {
            if (a == b) return true;
            if (a.seed != b.seed || a.size != b.size || a.islands.Count != b.islands.Count) return false;
            for (int i = 0; i < a.islands.Count; i++)
                if (a.islands[i].x != b.islands[i].x || a.islands[i].z != b.islands[i].z || a.islands[i].radius != b.islands[i].radius) return false;
            return true;
        }

        static Job Begin(WorldData world)
        {
            if (job != null && Same(job.world, world) && !job.task.IsFaulted && !job.task.IsCanceled) return job;
            job?.stop.Cancel();
            var shared = Files;
            var stop = new CancellationTokenSource();
            var cores = new ParallelOptions { MaxDegreeOfParallelism = MapThreads.Few, CancellationToken = stop.Token };
            var key = Task.Run(async () => (await shared).FileOf(world), stop.Token);
            return job = new Job
            {
                world = world, stop = stop, cores = cores, file = key,
                task = Task.Run(async () =>
                {
                    string file = await key;
                    MapThreads.InBackground(cores);
                    var s = shared.Result;
                    var kept = CareerChartFile.Read(file, Size, out var rose);
                    if (kept != null) return (kept, rose, file, true);
                    var t = System.Diagnostics.Stopwatch.StartNew();
                    var made = WorldMapPainter.Chart(world, Size, Size / 2, s.engravings, out rose);
                    CareerChartFile.Write(file, made, rose);
                    Debug.Log($"[Career] overview for seed {world.seed} painted and cached in {t.Elapsed.TotalMilliseconds:F0} ms");
                    return (made, rose, file, false);
                }, stop.Token),
            };
        }

        /// <summary>The world of the career saved last; null: none, or its picture is there. Read on a worker: a save is megabytes.</summary>
        public static Task<WorldData> LastWorld()
        {
            var paths = new string[CareerSaves.Slots];
            for (int i = 0; i < paths.Length; i++) paths[i] = CareerSaves.PathOf(i + 1);
            var shared = Files;
            return Task.Run(() =>
            {
                int last = -1;
                DateTime when = default;
                for (int i = 0; i < paths.Length; i++)
                    if (File.Exists(paths[i]) && File.GetLastWriteTimeUtc(paths[i]) is var t && t > when) { when = t; last = i; }
                if (last < 0) return null;
                var world = CareerSaves.Read(last + 1).career?.world;
                string file = world != null ? shared.Result.FileOf(world) : null;
                return file == null || File.Exists(file) ? null : world;
            });
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            job?.stop.Cancel();
            job = null;
            files = null;
            Wanted = false;
        }
    }
}
