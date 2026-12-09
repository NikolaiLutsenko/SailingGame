using UnityEngine;
using UnityEngine.Rendering;
using SailingGame.Core;

namespace SailingGame.Weather
{
    /// <summary>
    /// TEMPORARY (2026-12-09, rain clouds round 2): the GPU time of each clouds pass, averaged, written into the game's
    /// perf log (PerfMonitor) with what was on the sky. The samplers are made here, before the first frame, and handed to
    /// the passes (a Recorder looked up by name before its sampler exists stays empty). GPU times come only in a
    /// development build. Remove once the rain clouds' cost is settled.
    /// </summary>
    public static class CloudGpuTimers
    {
        public static readonly ProfilingSampler March = Make("Clouds March"), Resolve = Make("Clouds Resolve"),
            Composite = Make("Clouds Composite"), Map = Make("Clouds Map"), Shadow = Make("Clouds Shadow");
        static readonly ProfilingSampler[] All = { March, Resolve, Composite, Map, Shadow };
        static readonly float[] ms = new float[5];
        static bool logged;

        public static string Line { get; private set; } = "";

        static ProfilingSampler Make(string name) => new ProfilingSampler(name) { enableRecording = true };

        public static void Tick(WeatherClouds c)
        {
            for (int i = 0; i < All.Length; i++)
                ms[i] = Mathf.Lerp(ms[i], All[i].gpuElapsedTime, 0.1f);

            Line = System.FormattableString.Invariant(
                $"march {ms[0]:F2} · resolve {ms[1]:F2} · composite {ms[2]:F2} · map {ms[3]:F2} · shadow {ms[4]:F2} ms");
            // Into the game's perf log (F3, Logs/perf.log): the passes as values, the sky as states
            for (int i = 0; i < All.Length; i++) PerfTimer.SetValue("gpu " + All[i].name, ms[i]);
            PerfTimer.SetValue("cloud cover", c.look.coverage);
            PerfTimer.SetValue("storms", c.stormCount);
            PerfTimer.SetValue("storm size", c.stormSize);
            PerfTimer.SetValue("anvils", c.anvilCount);
            PerfTimer.SetState("clouds", c.show ? "on" : "off");
            PerfTimer.SetState("cloud maps", c.probeMapFrozen ? "frozen" : "live");
            PerfTimer.SetState("far map", c.probeFarWhole ? "whole" : "slices");
            PerfTimer.SetState("storm detail", c.probeStormFine ? "fine" : "coarse");
            PerfTimer.SetState("cloud motion", c.probeFreeze ? "frozen" : "moving");
            if (!logged)
            {
                logged = true;
                PerfTimer.SetState("gpu recorder", SystemInfo.supportsGpuRecorder ? "yes" : "no");
            }
        }
    }
}
