using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using UnityEngine.LowLevel;
using UnityEngine.Rendering;

namespace SailingGame.Core
{
    /// <summary>
    /// Where the main thread's frame goes, by Unity's own steps (2026-12-10, PLAN_Perf: in a real battle the main
    /// thread took 2–4.7 ms against 1.6 ms in the paused sweep, and our own timers explained 0.3–0.7 ms of it).
    /// The engine's profiler markers are not there in a release build, so a time stamp is put after every step of
    /// the player loop (physics, scripts' Update / FixedUpdate / LateUpdate, particles, animation, rendering …):
    /// the time since the stamp before goes to the step between them. Rendering's script part (the render
    /// pipeline: culling, building the passes) is timed inside its step. PerfMonitor writes the largest to
    /// perf.log as "main: …". Builds only: the editor keeps a changed player loop after the game stops.
    /// </summary>
    public static class MainThreadBreakdown
    {
        static readonly List<string> names = new List<string>();
        static long[] ticks = new long[0], frameTicks = new long[0];   // the window's, this frame's
        static long[] gcExact = new long[0], gcHeap = new long[0];   // GcMeter
        static long lastExact, lastHeap;
        static long last, srpStart, srpTicks, srpFrameTicks;
        static bool installed;

        public static void Install()
        {
            if (installed) return;
            installed = true;
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            var phases = loop.subSystemList;
            if (phases == null) return;
            names.Add("(between frames)");
            bool first = true;
            for (int p = 0; p < phases.Length; p++)
            {
                var subs = phases[p].subSystemList;
                if (subs == null || subs.Length == 0) continue;
                string phase = phases[p].type != null ? phases[p].type.Name : "?";
                var list = new List<PlayerLoopSystem>(subs.Length * 2 + 1) { Stamp(0, first) };   // what ran since the last step of the phase before
                first = false;
                foreach (var s in subs)
                {
                    list.Add(s);
                    names.Add(phase + "." + (s.type != null ? s.type.Name : "?"));
                    list.Add(Stamp(names.Count - 1));
                }
                phases[p].subSystemList = list.ToArray();
            }
            ticks = new long[names.Count];
            frameTicks = new long[names.Count];
            gcExact = new long[names.Count];
            gcHeap = new long[names.Count];
            loop.subSystemList = phases;
            PlayerLoop.SetPlayerLoop(loop);
            last = Stopwatch.GetTimestamp();
            HitchLog.Install(last);
            RenderPipelineManager.beginContextRendering += (c, cams) => srpStart = Stopwatch.GetTimestamp();
            RenderPipelineManager.endContextRendering += (c, cams) =>
            {
                long spent = Stopwatch.GetTimestamp() - srpStart;
                srpTicks += spent;
                srpFrameTicks += spent;
            };
        }

        /// <param name="frameEnds">The first stamp of the loop: the frame before ends here</param>
        static PlayerLoopSystem Stamp(int slot, bool frameEnds = false) => new PlayerLoopSystem
        {
            type = typeof(MainThreadBreakdown),
            updateDelegate = () =>
            {
                long now = Stopwatch.GetTimestamp();
                ticks[slot] += now - last;
                frameTicks[slot] += now - last;
                last = now;
                if (GcMeter.Sections)
                {
                    GcMeter.Now(out long exact, out long heap);
                    if (exact > lastExact) gcExact[slot] += exact - lastExact;   // less: the counter began a new frame
                    if (heap > lastHeap) gcHeap[slot] += heap - lastHeap;
                    lastExact = exact; lastHeap = heap;
                }
                if (!frameEnds) return;
                HitchLog.FrameEnded(now);
                System.Array.Clear(frameTicks, 0, frameTicks.Length);
                srpFrameTicks = 0;
            },
        };

        public static void Reset()
        {
            System.Array.Clear(ticks, 0, ticks.Length);
            System.Array.Clear(gcExact, 0, gcExact.Length);
            System.Array.Clear(gcHeap, 0, gcHeap.Length);
            srpTicks = 0;
        }

        internal static void GcRows(List<(string name, long exact, long heap)> rows)
        {
            for (int i = 0; i < gcExact.Length; i++) rows.Add((names[i], gcExact[i], gcHeap[i]));
        }

        /// <summary>Appends " | main: step ms …" — this frame's steps of 3 ms and more, the longest first (HitchLog).</summary>
        public static void ReportFrame(StringBuilder sb)
        {
            double toMs = 1000.0 / Stopwatch.Frequency;
            var order = new List<int>();
            for (int i = 0; i < frameTicks.Length; i++) if (frameTicks[i] * toMs >= 3) order.Add(i);
            order.Sort((a, b) => frameTicks[b].CompareTo(frameTicks[a]));
            var ci = CultureInfo.InvariantCulture;
            sb.Append(" | main:");
            foreach (int i in order)
            {
                sb.AppendFormat(ci, " {0} {1:F0}", names[i], frameTicks[i] * toMs);
                if (names[i].EndsWith(".FinishFrameRendering", System.StringComparison.Ordinal))
                    sb.AppendFormat(ci, " (render pipeline {0:F0})", srpFrameTicks * toMs);
            }
        }

        /// <summary>Appends " | main: step ms …" — the <paramref name="top"/> largest steps, ms a frame.</summary>
        public static void Report(StringBuilder sb, int frames, int top = 12)
        {
            if (!installed || frames <= 0 || ticks.Length == 0) return;
            double toMs = 1000.0 / Stopwatch.Frequency / frames;
            var order = new List<int>(ticks.Length);
            for (int i = 0; i < ticks.Length; i++) if (ticks[i] * toMs >= 0.01) order.Add(i);
            order.Sort((a, b) => ticks[b].CompareTo(ticks[a]));
            if (order.Count == 0) return;
            var ci = CultureInfo.InvariantCulture;
            sb.Append(" | main:");
            double rest = 0;
            for (int k = 0; k < order.Count; k++)
            {
                int i = order[k];
                if (k >= top) { rest += ticks[i] * toMs; continue; }
                sb.AppendFormat(ci, " {0} {1:F2}", names[i], ticks[i] * toMs);
                if (names[i].EndsWith(".FinishFrameRendering", System.StringComparison.Ordinal))
                    sb.AppendFormat(ci, " (render pipeline {0:F2})", srpTicks * toMs);
            }
            if (rest > 0) sb.AppendFormat(ci, " rest {0:F2}", rest);
            sb.Append(" ms/frame");
        }
    }
}
