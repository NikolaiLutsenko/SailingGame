using UnityEngine;
using SailingGame.Core;
using UnityEngine.Profiling;

namespace SailingGame.Weather
{
    /// <summary>
    /// TEMPORARY (2026-12-09, the thunderstorm clouds' cost): the GPU time of each clouds pass, averaged, written into the game's perf log
    /// (PerfMonitor) with what was on the sky. Remove once the cost is settled.
    /// </summary>
    public static class CloudGpuTimers
    {
        static readonly string[] Names = { "Clouds March", "Clouds Resolve", "Clouds Composite", "Clouds Map", "Clouds Shadow" };
        static Recorder[] recorders;
        static readonly float[] ms = new float[5];
        static readonly FrameTiming[] frame = new FrameTiming[1];
        static float frameMs;
        static bool logged;

        public static string Line { get; private set; } = "";

        public static void Tick(WeatherClouds c)
        {
            if (recorders == null)
            {
                recorders = new Recorder[Names.Length];
                for (int i = 0; i < Names.Length; i++) { recorders[i] = Recorder.Get(Names[i]); recorders[i].enabled = true; }
            }
            for (int i = 0; i < Names.Length; i++)
                ms[i] = Mathf.Lerp(ms[i], recorders[i].gpuElapsedNanoseconds / 1e6f, 0.1f);
            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, frame) > 0 && frame[0].gpuFrameTime > 0)
                frameMs = Mathf.Lerp(frameMs, (float)frame[0].gpuFrameTime, 0.1f);

            Line = System.FormattableString.Invariant(
                $"march {ms[0]:F2} · resolve {ms[1]:F2} · composite {ms[2]:F2} · map {ms[3]:F2} · shadow {ms[4]:F2} ms");
            // Into the game's perf log (F3, Logs/perf.log): the passes as values, the sky and the probes as states
            for (int i = 0; i < Names.Length; i++) PerfTimer.SetValue("gpu " + Names[i], ms[i]);
            int anvils = 0;
            for (int i = 0; i < c.Cells.Count; i++) if (c.Cells.ShapeOf(i).w > 0f) anvils++;
            PerfTimer.SetValue("cloud cells", c.Cells.Count);
            PerfTimer.SetValue("cloud anvils", anvils);
            PerfTimer.SetValue("cloud cover", c.look.coverage);
            PerfTimer.SetState("clouds", c.show ? "on" : "off");
            PerfTimer.SetState("cloud probes", $"anv{(c.probeAnvils ? 1 : 0)}-tall{(c.probeTallShadow ? 1 : 0)}-bend{(c.probeCellWarp ? 1 : 0)}");
            if (!logged) { logged = true; Debug.Log($"[CloudGpu] gpu recorder supported {SystemInfo.supportsGpuRecorder}"); PerfTimer.SetState("gpu recorder", SystemInfo.supportsGpuRecorder ? "yes" : "no"); }
        }
    }
}
