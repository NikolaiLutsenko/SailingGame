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
        static long[] ticks = new long[0];
        static long last, srpStart, srpTicks;
        static bool installed;

        public static void Install()
        {
            if (installed) return;
            installed = true;
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            var phases = loop.subSystemList;
            if (phases == null) return;
            names.Add("(between frames)");
            for (int p = 0; p < phases.Length; p++)
            {
                var subs = phases[p].subSystemList;
                if (subs == null || subs.Length == 0) continue;
                string phase = phases[p].type != null ? phases[p].type.Name : "?";
                var list = new List<PlayerLoopSystem>(subs.Length * 2 + 1) { Stamp(0) };   // what ran since the last step of the phase before
                foreach (var s in subs)
                {
                    list.Add(s);
                    names.Add(phase + "." + (s.type != null ? s.type.Name : "?"));
                    list.Add(Stamp(names.Count - 1));
                }
                phases[p].subSystemList = list.ToArray();
            }
            ticks = new long[names.Count];
            loop.subSystemList = phases;
            PlayerLoop.SetPlayerLoop(loop);
            last = Stopwatch.GetTimestamp();
            RenderPipelineManager.beginContextRendering += (c, cams) => srpStart = Stopwatch.GetTimestamp();
            RenderPipelineManager.endContextRendering += (c, cams) => srpTicks += Stopwatch.GetTimestamp() - srpStart;
        }

        static PlayerLoopSystem Stamp(int slot) => new PlayerLoopSystem
        {
            type = typeof(MainThreadBreakdown),
            updateDelegate = () =>
            {
                long now = Stopwatch.GetTimestamp();
                ticks[slot] += now - last;
                last = now;
            },
        };

        public static void Reset()
        {
            System.Array.Clear(ticks, 0, ticks.Length);
            srpTicks = 0;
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
