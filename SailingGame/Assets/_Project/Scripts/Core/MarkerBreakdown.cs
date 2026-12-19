using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.Profiling;
using Unity.Profiling.LowLevel;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;

namespace SailingGame.Core
{
    /// <summary>
    /// #250. A development build only (-capturePerf -markers, IslandViewCapture): every profiler marker of the engine and
    /// the render pipeline timed on the main thread for a few seconds, the dearest written to Logs/markers.txt — what
    /// the main thread's rendering time goes into, without a person at the Profiler window. A release build has no
    /// markers: the file then says so. The times are inclusive (a marker holds its children's), so the list is read by
    /// names, not summed.
    /// </summary>
    public static class MarkerBreakdown
    {
        public static IEnumerator Run(float seconds, int top = 220)
        {
            string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "markers.txt"));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (!Debug.isDebugBuild)
            {
                File.WriteAllText(path, "not a development build: no profiler markers\n");
                yield break;
            }
            // the markers made by now (the pipeline's passes get theirs on their first frame: the battle has been drawn)
            var handles = new List<ProfilerRecorderHandle>();
            ProfilerRecorderHandle.GetAvailable(handles);
            var names = new List<string>();
            var cats = new List<string>();
            var recs = new List<ProfilerRecorder>();
            foreach (var h in handles)
            {
                var d = ProfilerRecorderHandle.GetDescription(h);
                if (d.UnitType != ProfilerMarkerDataUnit.TimeNanoseconds) continue;
                var r = new ProfilerRecorder(h, 1, ProfilerRecorderOptions.SumAllSamplesInFrame | ProfilerRecorderOptions.CollectOnlyOnCurrentThread);   // this (the main) thread only: without the flag every thread is summed
                r.Start();
                recs.Add(r);
                names.Add(d.Name);
                cats.Add(d.Category.Name);
            }
            for (int i = 0; i < 30; i++) yield return null;

            var sum = new double[recs.Count];
            var calls = new long[recs.Count];
            int frames = 0;
            float t0 = Time.realtimeSinceStartup;
            double frameMs = 0;
            while (Time.realtimeSinceStartup - t0 < seconds)
            {
                yield return null;
                for (int i = 0; i < recs.Count; i++)
                {
                    sum[i] += recs[i].LastValue;
                    calls[i] += recs[i].Count > 0 ? recs[i].GetSample(0).Count : 0;
                }
                frameMs += Time.unscaledDeltaTime * 1000.0;
                frames++;
            }
            foreach (var r in recs) r.Dispose();

            var order = new List<int>();
            for (int i = 0; i < sum.Length; i++) if (sum[i] > 0) order.Add(i);
            order.Sort((a, b) => sum[b].CompareTo(sum[a]));
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendFormat(ci, "{0} markers timed, {1} frames, frame {2:F2} ms with the recorders' own cost (main thread, inclusive)\n",
                recs.Count, frames, frameMs / Mathf.Max(1, frames));
            sb.Append("ms/frame\tcalls/frame\tcategory\tmarker\n");
            for (int k = 0; k < order.Count && k < top; k++)
            {
                int i = order[k];
                sb.AppendFormat(ci, "{0:F3}\t{1:F1}\t{2}\t{3}\n", sum[i] / frames / 1e6, calls[i] / (double)frames, cats[i], names[i]);
            }
            File.WriteAllText(path, sb.ToString());
            Debug.Log("[Perf] markers → " + path);
        }
    }
}
