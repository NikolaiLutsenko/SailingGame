using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Reads the profiler's files of a live run (PerfSweep.FleetLive, -profileRaw) without the Profiler window:
    /// -executeMethod SailingGame.EditorTools.ProfileReport.Batch -profileDir &lt;folder of *.raw&gt;. Writes there
    /// threads.tsv (each thread, busy and waiting), frames.tsv (each frame: who waits for whom), tree.tsv (markers by path) and self.tsv (markers by their own time),
    /// per file and over all ("ALL"), ms a frame. Threads of a group with numbers (Job.Worker 0…) are summed.
    /// </summary>
    public static class ProfileReport
    {
        class Cost { public double total, self; public long calls; }

        class Book
        {
            public int frames;
            public double frameMs;
            public readonly Dictionary<string, Cost> tree = new Dictionary<string, Cost>(), flat = new Dictionary<string, Cost>();
            public readonly Dictionary<string, HashSet<ulong>> threads = new Dictionary<string, HashSet<ulong>>();
            public readonly List<string> frameRows = new List<string>();

            public static void Add(Dictionary<string, Cost> to, string key, double total, double self, long calls)
            {
                if (!to.TryGetValue(key, out var c)) to[key] = c = new Cost();
                c.total += total; c.self += self; c.calls += calls;
            }

            public void Add(Book b)
            {
                frames += b.frames; frameMs += b.frameMs;
                foreach (var kv in b.tree) Add(tree, kv.Key, kv.Value.total, kv.Value.self, kv.Value.calls);
                foreach (var kv in b.flat) Add(flat, kv.Key, kv.Value.total, kv.Value.self, kv.Value.calls);
                foreach (var kv in b.threads)
                {
                    if (!threads.TryGetValue(kv.Key, out var ids)) threads[kv.Key] = ids = new HashSet<ulong>();
                    ids.UnionWith(kv.Value);
                }
            }
        }

        /// <summary>A thread standing still, not working.</summary>
        static bool Waits(string marker) =>
            marker == "Idle" || marker.StartsWith("Semaphore.", StringComparison.Ordinal) || marker.StartsWith("WaitFor", StringComparison.Ordinal) ||
            marker.Contains(".WaitFor") || marker.Contains("WaitForJobGroupID") || marker.StartsWith("Gfx.Wait", StringComparison.Ordinal);

        public static void Batch()
        {
            try
            {
                var args = Environment.GetCommandLineArgs();
                string dir = args[Array.IndexOf(args, "-profileDir") + 1];
                var all = new Book();
                var books = new List<(string name, Book book)>();
                foreach (var file in Directory.GetFiles(dir, "*.raw").OrderBy(f => f, StringComparer.Ordinal))
                {
                    ProfilerDriver.ClearAllFrames();
                    if (!ProfilerDriver.LoadProfile(file, false)) { Debug.LogError("[ProfileReport] not read: " + file); continue; }
                    var b = Read();
                    Debug.Log($"[ProfileReport] {Path.GetFileName(file)}: {b.frames} frames, {b.frameMs / Math.Max(1, b.frames):F2} ms");
                    if (b.frames == 0) continue;
                    books.Add((Path.GetFileNameWithoutExtension(file), b));
                    all.Add(b);
                }
                books.Insert(0, ("ALL", all));
                Write(dir, books);
                UnityEditor.EditorApplication.Exit(all.frames > 0 ? 0 : 1);
            }
            catch (Exception e) { Debug.LogException(e); UnityEditor.EditorApplication.Exit(1); }
        }

        /// <summary>Markers of frames.tsv: who waits for whom in each frame (start from the frame's start, time, calls).</summary>
        static readonly string[] Watched =
        {
            "Main Thread\tDXGI.WaitOnSwapChain", "Main Thread\tPostLateUpdate.FinishFrameRendering",
            "Render Thread\tGfx.WaitForGfxCommandsFromMainThread", "Render Thread\tGfx.PresentFrame",
            "D3D12 Task/Worker\tGfxTask_Execute", "D3D12 Task/Worker\tGfxTask_Present", "D3D12 Task/Worker\tGfxDeviceD3D12.Swap",
        };
        class Seen { public double start = -1, end, sum; public int calls; }
        static readonly Dictionary<string, Seen> seen = new Dictionary<string, Seen>();

        static Book Read()
        {
            var b = new Book();
            names.Clear();   // the markers' numbers are the file's own
            // the first and the last frame are cut by the recording's start and end
            for (int f = ProfilerDriver.firstFrameIndex + 1; f < ProfilerDriver.lastFrameIndex; f++)
            {
                if (f < 1) continue;
                seen.Clear();
                foreach (var w in Watched) seen[w] = new Seen();
                double frameStart = 0, frameMs = 0, gpuMs = 0;
                for (int t = 0; ; t++)
                {
                    using var view = ProfilerDriver.GetRawFrameDataView(f, t);
                    if (view == null || !view.valid) break;
                    if (t == 0) { b.frames++; b.frameMs += view.frameTimeMs; frameStart = view.frameStartTimeMs; frameMs = view.frameTimeMs; gpuMs = view.frameGpuTimeMs; }
                    string thread = (string.IsNullOrEmpty(view.threadGroupName) ? "" : view.threadGroupName + "/") + view.threadName.TrimEnd(' ', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
                    if (!b.threads.TryGetValue(thread, out var ids)) b.threads[thread] = ids = new HashSet<ulong>();
                    ids.Add(view.threadId);
                    int i = 0;
                    while (i < view.sampleCount) i = Walk(b, view, i, thread, "", new HashSet<string>());
                }
                var row = new StringBuilder();
                row.AppendFormat(CultureInfo.InvariantCulture, "{0}\t{1:F3}\t{2:F3}\t{3:F3}", f, frameStart, frameMs, gpuMs);
                foreach (var w in Watched)
                {
                    var s = seen[w];
                    row.AppendFormat(CultureInfo.InvariantCulture, "\t{0:F3}\t{1:F3}\t{2:F3}\t{3}", s.start < 0 ? 0 : s.start - frameStart, s.start < 0 ? 0 : s.end - frameStart, s.sum, s.calls);
                }
                b.frameRows.Add(row.ToString());
            }
            return b;
        }

        static readonly Dictionary<int, string> names = new Dictionary<int, string>();

        static int Walk(Book b, RawFrameDataView view, int i, string thread, string path, HashSet<string> above)
        {
            int marker = view.GetSampleMarkerId(i);
            if (!names.TryGetValue(marker, out string name)) names[marker] = name = view.GetSampleName(i) ?? "(unnamed)";
            string here = path.Length == 0 ? name : path + " > " + name;
            double total = view.GetSampleTimeMs(i), inside = 0;
            bool first = above.Add(name);
            if (seen.TryGetValue(thread + "\t" + name, out var watch))
            {
                double at = view.GetSampleStartTimeMs(i);
                if (watch.start < 0) watch.start = at;
                watch.end = at + total; watch.sum += total; watch.calls++;
            }
            int next = i + 1;
            for (int c = view.GetSampleChildrenCount(i); c > 0; c--)
            {
                inside += view.GetSampleTimeMs(next);
                next = Walk(b, view, next, thread, here, above);
            }
            if (first) above.Remove(name);
            Book.Add(b.tree, thread + "\t" + here, total, total - inside, 1);
            Book.Add(b.flat, thread + "\t" + name, first ? total : 0, total - inside, 1);   // inside itself: its time is counted once
            return next;
        }

        static void Write(string dir, List<(string name, Book book)> books)
        {
            var ci = CultureInfo.InvariantCulture;
            StringBuilder threads = new StringBuilder("file\tthread\tcount\tbusy ms\twaiting ms\tframe ms\tframes\n"),
                tree = new StringBuilder("file\tthread\tpath\ttotal ms\tself ms\tcalls\n"), flat = new StringBuilder("file\tthread\tmarker\ttotal ms\tself ms\tcalls\n");
            foreach (var (name, b) in books)
            {
                foreach (var th in b.threads.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    double busy = 0, idle = 0;
                    foreach (var kv in b.flat)
                    {
                        int tab = kv.Key.IndexOf('\t');
                        if (tab != th.Length || !kv.Key.StartsWith(th, StringComparison.Ordinal)) continue;
                        if (Waits(kv.Key.Substring(tab + 1))) idle += kv.Value.self; else busy += kv.Value.self;
                    }
                    threads.AppendFormat(ci, "{0}\t{1}\t{2}\t{3:F3}\t{4:F3}\t{5:F3}\t{6}\n", name, th, b.threads[th].Count, busy / b.frames, idle / b.frames, b.frameMs / b.frames, b.frames);
                }
                void Rows(StringBuilder sb, Dictionary<string, Cost> from, Func<Cost, double> by)
                {
                    foreach (var kv in from.Where(k => k.Value.total / b.frames >= 0.005).OrderByDescending(k => by(k.Value)))
                        sb.AppendFormat(ci, "{0}\t{1}\t{2:F4}\t{3:F4}\t{4:F1}\n", name, kv.Key, kv.Value.total / b.frames, kv.Value.self / b.frames, kv.Value.calls / (double)b.frames);
                }
                Rows(tree, b.tree, c => c.total);
                Rows(flat, b.flat, c => c.self);
            }
            var frames = new StringBuilder("file\tframe\tstart ms\tframe ms\tgpu ms");
            foreach (var w in Watched)
            {
                string n = w.Replace('\t', ':');
                frames.Append('\t').Append(n).Append(" first start\t").Append(n).Append(" last end\t").Append(n).Append(" ms\t").Append(n).Append(" calls");
            }
            frames.Append('\n');
            foreach (var (name, b) in books)
                foreach (var row in b.frameRows) frames.Append(name).Append('\t').Append(row).Append('\n');
            File.WriteAllText(Path.Combine(dir, "frames.tsv"), frames.ToString());
            File.WriteAllText(Path.Combine(dir, "threads.tsv"), threads.ToString());
            File.WriteAllText(Path.Combine(dir, "tree.tsv"), tree.ToString());
            File.WriteAllText(Path.Combine(dir, "self.tsv"), flat.ToString());
        }
    }
}
