using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Unity.Profiling;
using UnityEngine;

namespace SailingGame.Core
{
    /// <summary>
    /// #250 (MECHANICS.md M15.9). Garbage: what the managed heap grows by a frame, how often it is collected and how long
    /// the frames of a collection were — in any build (the engine's own "GC Allocated In Frame" is there only in a
    /// development build: a release build shows 0 whatever is allocated). With -gcSections also what each of our timers and
    /// each step of the player loop allocates, as "[gc]" lines of perf.log: "exact" — the engine's counter (development
    /// build), "heap" — by the heap's growth, about half of the exact figure (21.5 against 40.8 KB a frame in one battle), so compare it only with itself. It costs time: not for measuring FPS.
    /// </summary>
    public static class GcMeter
    {
        public static bool Sections { get; private set; }
        static ProfilerRecorder counter;

        static long lastUsed, grown;
        static int lastCollections, collections, frames, gcFrames;
        static double gcMs, gcMaxMs;

        public static void Install()
        {
            Sections = Array.IndexOf(Environment.GetCommandLineArgs(), "-gcSections") >= 0;
            if (Sections && Debug.isDebugBuild) counter = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            lastUsed = GC.GetTotalMemory(false);
            lastCollections = GC.CollectionCount(0);
        }

        public static void Now(out long exact, out long heap)
        {
            exact = counter.Valid ? counter.CurrentValue : 0;
            heap = GC.GetTotalMemory(false);
        }

        /// <summary>Once a frame; <paramref name="ms"/> — the frame that has just ended.</summary>
        public static void Frame(double ms)
        {
            long used = GC.GetTotalMemory(false);
            if (used > lastUsed) grown += used - lastUsed;   // less: something was collected in it
            lastUsed = used;
            int now = GC.CollectionCount(0);
            frames++;
            if (now != lastCollections)
            {
                collections += now - lastCollections;
                lastCollections = now;
                gcFrames++;
                gcMs += ms;
                gcMaxMs = Math.Max(gcMaxMs, ms);
            }
        }

        public static void Reset()
        {
            grown = 0; collections = frames = gcFrames = 0; gcMs = gcMaxMs = 0;
        }

        public static void Report(StringBuilder sb)
        {
            if (frames == 0) return;
            var ci = CultureInfo.InvariantCulture;
            sb.AppendFormat(ci, " | heap {0:F0} MB +{1:F1} KB/frame, collections {2}", lastUsed / 1048576.0, grown / 1024.0 / frames, collections);
            if (gcFrames > 0) sb.AppendFormat(ci, " (their frames avg {0:F1} max {1:F1} ms)", gcMs / gcFrames, gcMaxMs);
        }

        /// <summary>The "[gc]" line: KB a frame, the largest first (a timer holds the timers inside it).</summary>
        public static string SectionsLine(string tag, int n)
        {
            var sb = new StringBuilder("[gc] ").Append(tag);
            var rows = new List<(string name, long exact, long heap)>();
            foreach (var kv in PerfTimer.sections) rows.Add((kv.Key, kv.Value.gcExact, kv.Value.gcHeap));
            Rows(sb, " | ours", rows, n);
            rows.Clear();
            MainThreadBreakdown.GcRows(rows);
            Rows(sb, " | steps", rows, n);
            return sb.ToString();
        }

        static void Rows(StringBuilder sb, string head, List<(string name, long exact, long heap)> rows, int n)
        {
            var ci = CultureInfo.InvariantCulture;
            foreach (bool exact in new[] { true, false })
            {
                rows.Sort((a, b) => exact ? b.exact.CompareTo(a.exact) : b.heap.CompareTo(a.heap));
                sb.Append(head).Append(exact ? " exact:" : " heap:");
                for (int i = 0; i < rows.Count && i < 25; i++)
                {
                    double kb = (exact ? rows[i].exact : rows[i].heap) / 1024.0 / n;
                    if (kb < 0.05) break;
                    sb.AppendFormat(ci, " {0} {1:F2}", rows[i].name, kb);
                }
            }
        }
    }
}
