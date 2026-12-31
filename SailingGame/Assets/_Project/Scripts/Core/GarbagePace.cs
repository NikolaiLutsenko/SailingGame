using System;
using UnityEngine;
using UnityEngine.Scripting;

namespace SailingGame.Core
{
    /// <summary>
    /// #379 (the user: "there are freezes"): the world is made on the workers with 4–9 MB of garbage a frame; the collector ran up to
    /// 45 times in 5 s and stopped every thread each time. Here it waits till <see cref="Room"/> of garbage has gathered, then
    /// collects by small steps, one a frame. Past <see cref="Most"/> it works as Unity's own.
    /// </summary>
    public sealed class GarbagePace : MonoBehaviour
    {
        const long MB = 1024 * 1024, Room = 1000 * MB, Most = 4000 * MB;
        const ulong StepNs = 2000000;
        long left;   // in use after the last collection
        bool collecting;
        /// <summary>A step stands the threads for about 12 ms whatever it is asked for: it waits for a frame with that much to spare (the user,
        /// 2026-12-30: small freezes were left), but no longer than so many frames.</summary>
        const double StepTakes = 13.0;
        const int WaitAtMost = 15;
        int waited;
        /// <summary>The frame of the last step.</summary>
        internal static int SteppedAt { get; private set; } = -1;
        readonly FrameTiming[] timing = new FrameTiming[1];

        bool Spare()
        {
            if (Application.targetFrameRate <= 0 || ++waited > WaitAtMost) return true;
            if (FrameTimingManager.GetLatestTimings(1, timing) == 0) return true;   // captured by PerfMonitor
            return timing[0].cpuMainThreadFrameTime - timing[0].cpuMainThreadPresentWaitTime < 1000.0 / Application.targetFrameRate - StepTakes;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Start0()
        {
            if (Application.isEditor || Application.isBatchMode || !GarbageCollector.isIncremental) return;
            // the arrays of a window of the world, ≈ 700 MB; on a machine with little memory only a part of them
            MapGen.Reuse.Most = Math.Min(900 * MB, SystemInfo.systemMemorySize * MB / 16);
            var go = new GameObject("~Garbage pace") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<GarbagePace>().left = GC.GetTotalMemory(false);
        }

        void OnDisable() => GarbageCollector.GCMode = GarbageCollector.Mode.Enabled;

        void Update()
        {
            long used = GC.GetTotalMemory(false);
            var mode = used < Most ? GarbageCollector.Mode.Manual : GarbageCollector.Mode.Enabled;
            if (GarbageCollector.GCMode != mode) { GarbageCollector.GCMode = mode; collecting = false; left = Math.Min(left, used); }
            if (mode != GarbageCollector.Mode.Manual) return;
            if (used < left) left = used;   // collected by somebody else
            if (!collecting && used < left + Room) return;
            if (!Spare()) return;
            waited = 0;
            using var perf = PerfTimer.Measure("Garbage");
            SteppedAt = Time.frameCount;
            collecting = GarbageCollector.CollectIncremental(StepNs);
            if (!collecting) left = GC.GetTotalMemory(false);
        }
    }
}
