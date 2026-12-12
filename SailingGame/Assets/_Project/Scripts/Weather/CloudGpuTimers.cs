using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using SailingGame.Core;

namespace SailingGame.Weather
{
    /// <summary>
    /// The GPU time of every pass and map of the clouds, the rain and the sun shafts (issue #58), averaged over the perf
    /// window (PerfMonitor: a sweep step or a log line), into perf.log as "gpu &lt;pass&gt;" values with the sums
    /// "gpu clouds" / "gpu rain" / "gpu shafts" and the window's worst frame of each sum. A pass gets its sampler from
    /// <see cref="Get"/>, by its name; the group is by the name ("Clouds …", "Sun Shafts …", the rest the rain's).
    /// GPU times come only in a development build (elsewhere the values stay 0).
    /// </summary>
    public static class CloudGpuTimers
    {
        // (before the samplers below: static fields are made in this order)
        class Timer { public ProfilingSampler sampler; public int group; public double sum; public float ms; }
        static readonly List<Timer> timers = new List<Timer>();
        static readonly Dictionary<string, ProfilingSampler> byName = new Dictionary<string, ProfilingSampler>();

        public static readonly ProfilingSampler March = Get("Clouds March"), Resolve = Get("Clouds Resolve"),
            Composite = Get("Clouds Composite"), MapNear = Get("Clouds Map Near"), MapFar = Get("Clouds Map Far"),
            Grid = Get("Clouds Grid"), Anvils = Get("Clouds Anvils"), Shadow = Get("Clouds Shadow"), Pano = Get("Clouds Pano"), RainMap = Get("Rain Map");
        static readonly string[] Groups = { "clouds", "rain", "shafts" };
        static readonly double[] groupMax = new double[3];
        static readonly float[] groupNow = new float[3];
        static int frames, lastFrame = -1, spikeLines;
        static float cloudsMean = -1f;   // a slow mean of the clouds' frame time, for the spike log
        static bool hooked, logged;

        public static string Line { get; private set; } = "";

        /// <summary>The sampler of a pass, made once per name (a render-graph pass or a compute dispatch).</summary>
        public static ProfilingSampler Get(string name)
        {
            if (byName.TryGetValue(name, out var s)) return s;
            s = new ProfilingSampler(name) { enableRecording = true };
            byName[name] = s;
            int group = name.StartsWith("Clouds") ? 0 : name.StartsWith("Sun Shafts") ? 2 : 1;
            timers.Add(new Timer { sampler = s, group = group });
            return s;
        }

        static void Reset()
        {
            foreach (var t in timers) t.sum = 0;
            for (int g = 0; g < groupMax.Length; g++) groupMax[g] = 0;
            frames = 0;
        }

        /// <summary>
        /// Issue #58, the peaks: a frame whose clouds cost well over their mean is written to perf.log with every pass's
        /// time and what the maps built (the GPU's times come a few frames late: the built mask is of this frame)
        /// </summary>
        static void Spike(WeatherClouds c)
        {
            float now = groupNow[0];
            if (now <= 0f) return;
            if (cloudsMean < 0f) { cloudsMean = now; return; }
            bool spike = now > Mathf.Max(cloudsMean * 1.3f, cloudsMean + 1.2f);
            cloudsMean = Mathf.Lerp(cloudsMean, now, spike ? 0.005f : 0.05f);   // (a spike moves it little)
            if (!spike || spikeLines >= 400 || HitchLog.Write == null) return;
            spikeLines++;
            var sb = new System.Text.StringBuilder();
            sb.Append(System.FormattableString.Invariant($"[cloud spike] frame {Time.frameCount} clouds {now:F2} ms (mean {cloudsMean:F2}) built {c.BuiltNow}:"));
            foreach (var t in timers)
                if (t.group == 0 && t.ms >= 0.2f) sb.Append(System.FormattableString.Invariant($" {t.sampler.name.Replace("Clouds ", "")} {t.ms:F2}"));
            HitchLog.Write(sb.ToString());
        }

        /// <summary>Once a frame (WeatherClouds.LateUpdate).</summary>
        public static void Tick(WeatherClouds c)
        {
            if (Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            if (!hooked) { hooked = true; PerfMonitor.WindowReset += Reset; }
            frames++;
            for (int g = 0; g < groupNow.Length; g++) groupNow[g] = 0f;
            foreach (var t in timers)
            {
                float ms = t.ms = t.sampler.gpuElapsedTime;
                t.sum += ms;
                groupNow[t.group] += ms;
                PerfTimer.SetValue("gpu " + t.sampler.name, (float)(t.sum / frames));
            }
            var sb = new System.Text.StringBuilder();
            for (int g = 0; g < Groups.Length; g++)
            {
                double avg = 0;
                foreach (var t in timers) if (t.group == g) avg += t.sum / frames;
                if (groupNow[g] > groupMax[g]) groupMax[g] = groupNow[g];
                PerfTimer.SetValue("gpu " + Groups[g], (float)avg);
                PerfTimer.SetValue("gpu " + Groups[g] + " max", (float)groupMax[g]);
                sb.Append(System.FormattableString.Invariant($"{Groups[g]} {avg:F2} (max {groupMax[g]:F2})  "));
            }
            Line = sb.ToString() + "ms";
            Spike(c);

            PerfTimer.SetValue("cloud cover", c.look.coverage);
            PerfTimer.SetValue("storms", c.look.storms);
            PerfTimer.SetValue("storm size", c.look.stormSize);
            PerfTimer.SetValue("anvils", c.look.anvils);
            PerfTimer.SetState("clouds", c.show ? "on" : "off");
            PerfTimer.SetState("cloud motion", c.probeFreeze ? "frozen" : "moving");
            if (!logged)
            {
                logged = true;
                PerfTimer.SetState("gpu recorder", SystemInfo.supportsGpuRecorder ? "yes" : "no");
            }
        }
    }
}
