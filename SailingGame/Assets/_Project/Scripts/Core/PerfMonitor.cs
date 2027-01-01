using SailingGame.UI.Toolkit;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.Core
{
    /// <summary>
    /// Cheap timer for our own systems: <c>using var _ = PerfTimer.Measure("Sails");</c> at the top of a method.
    /// Values (counts, sizes) can be reported with <see cref="SetValue"/>; a state (e.g. the camera's mode) with
    /// <see cref="SetState"/> — the log line shows how much of the time each state held.
    /// </summary>
    public static class PerfTimer
    {
        internal class Section { public long ticks, frameTicks, gcExact, gcHeap; public int calls; }   // frameTicks: this frame's (HitchLog)

        internal static readonly Dictionary<string, Section> sections = new Dictionary<string, Section>();
        internal static readonly Dictionary<string, float> values = new Dictionary<string, float>();
        internal static readonly Dictionary<string, string> states = new Dictionary<string, string>();

        public readonly struct Scope : IDisposable
        {
            readonly Section section;
            readonly long start, gcExact, gcHeap;
            internal Scope(Section s)
            {
                section = s;
                gcExact = gcHeap = 0;
                if (GcMeter.Sections) GcMeter.Now(out gcExact, out gcHeap);
                start = Stopwatch.GetTimestamp();
            }
            public void Dispose()
            {
                if (section == null) return;
                long spent = Stopwatch.GetTimestamp() - start;
                section.ticks += spent;
                section.frameTicks += spent;
                section.calls++;
                if (!GcMeter.Sections) return;
                GcMeter.Now(out long exact, out long heap);
                if (exact > gcExact) section.gcExact += exact - gcExact;
                if (heap > gcHeap) section.gcHeap += heap - gcHeap;
            }
        }

        public static Scope Measure(string name)
        {
            if (!sections.TryGetValue(name, out var s))
            {
                sections[name] = s = new Section();
                HitchLog.Event("first " + name);
            }
            return new Scope(s);
        }

        public static void SetValue(string name, float value) => values[name] = value;

        /// <summary>The state <paramref name="name"/> is now <paramref name="value"/> (set on a change, not per frame).</summary>
        public static void SetState(string name, string value)
        {
            if (states.TryGetValue(name, out var was) && was == value) return;
            states[name] = value;
            HitchLog.Event(name + " " + was + " -> " + value);
        }
    }

    /// <summary>
    /// Performance monitor. F3 shows a small table; every few seconds a summary line goes to Logs/perf.log
    /// in the Unity project, so the numbers can be read without describing them.
    /// Frame time, CPU main / render thread, GPU, draw calls, triangles, garbage, and our own systems.
    /// </summary>
    public class PerfMonitor : MonoBehaviour
    {

        [Tooltip("Seconds between lines in the log file")]
        public float logInterval = 5f;
        [Tooltip("Frames ignored after start (loading spikes)")]
        public float warmupSeconds = 3f;
        public bool showOnStart;

        ProfilerRecorder batches, setPass, triangles, gcAlloc, mainThread;
        readonly List<float> frameMs = new List<float>(2048);
        readonly FrameTiming[] timing = new FrameTiming[1];
        double cpuMain, cpuRender, gpu;
        int timingFrames;
        double batchesSum, setPassSum, trisSum, gcSum, mainSum;
        int statFrames;
        float windowStart;
        bool show;
        string hudText = "";
        string logPath;
        readonly Dictionary<string, double> sectionMs = new Dictionary<string, double>();
        // Frames each state value held in this window, per state
        readonly Dictionary<string, Dictionary<string, int>> stateFrames = new Dictionary<string, Dictionary<string, int>>();
        PerfSweep sweep;

        void OnEnable()
        {
            batches = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
            setPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            triangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
            gcAlloc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            mainThread = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 15);
            show = showOnStart;
            if (!Application.isEditor)
            {
                // Benchmark build: uncapped, so the log shows what the game really costs (not the monitor's refresh rate).
                // The player's own choice comes after the scene (GameSettings), not in the arena and the capture runs
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = -1;
            }
            windowStart = Time.realtimeSinceStartup + warmupSeconds;
            GcMeter.Install();
            OpenLog();
            HitchLog.Write = Append;
            if (!Application.isEditor) MainThreadBreakdown.Install();
            if (!TryGetComponent(out sweep)) sweep = gameObject.AddComponent<PerfSweep>();
        }

        void OnDisable()
        {
            batches.Dispose(); setPass.Dispose(); triangles.Dispose(); gcAlloc.Dispose(); mainThread.Dispose();
            HitchLog.Flush();
            Append("=== stop ===");
            WritePending();   // the game may be closing: not left to the background
        }

        void OpenLog()
        {
            // Editor: <project>/Logs. Build: <folder of the .exe>/Logs (dataPath is <exe>_Data) — never on drive C
            string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs");
            Directory.CreateDirectory(dir);
            logPath = Path.Combine(dir, "perf.log");
            var sb = new StringBuilder();
            sb.Append("=== start ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
              .Append(" | Unity ").Append(Application.unityVersion)
              .Append(" | ").Append(SystemInfo.graphicsDeviceName).Append(" (").Append(SystemInfo.graphicsDeviceType).Append(')')
              .Append(" | CPU ").Append(SystemInfo.processorType)
              .Append(" | ").Append(Screen.width).Append('x').Append(Screen.height)
              .Append(" | quality ").Append(QualitySettings.names[QualitySettings.GetQualityLevel()])
              .Append(" | vsync ").Append(QualitySettings.vSyncCount)
              .Append(" | editor ").Append(Application.isEditor)
              .Append(" ===");
            Append(sb.ToString());
        }

        void Append(string line)
        {
            if (logPath == null) return;
            lock (pending) pending.Append(line).Append('\n');
            System.Threading.ThreadPool.QueueUserWorkItem(_ => WritePending());
        }

        // Written in the background: a slow disk must not be a hitch of its own
        readonly StringBuilder pending = new StringBuilder();
        readonly object writing = new object();

        void WritePending()
        {
            lock (writing)
            {
                string text;
                lock (pending)
                {
                    if (pending.Length == 0) return;
                    text = pending.ToString();
                    pending.Clear();
                }
                try { File.AppendAllText(logPath, text); }
                catch (Exception) { /* a locked file must never break the game */ }
            }
        }

        void Update()
        {
            var kb = Keyboard.current;
            bool ctrl = kb != null && (kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed);
            if (kb != null && kb.f3Key.wasPressedThisFrame && !ctrl) show = !show;   // Ctrl+F3: the sweep (PerfSweep)
            // (Esc opens the game menu, which has "quit": UI/GameMenu. It used to quit the build outright, even from
            // the ship choice window, whose own Esc only closes it)

            FrameTimingManager.CaptureFrameTimings();
            float now = Time.realtimeSinceStartup;
            if (now < windowStart)
            {
                ResetWindow();
                return;
            }

            frameMs.Add(Time.unscaledDeltaTime * 1000f);
            if (FrameTimingManager.GetLatestTimings(1, timing) > 0)
            {
                cpuMain += timing[0].cpuMainThreadFrameTime;
                cpuRender += timing[0].cpuRenderThreadFrameTime;
                gpu += timing[0].gpuFrameTime;
                timingFrames++;
            }
            batchesSum += batches.LastValue;
            setPassSum += setPass.LastValue;
            trisSum += triangles.LastValue;
            gcSum += gcAlloc.LastValue;
            GcMeter.Frame(Time.unscaledDeltaTime * 1000.0);
            mainSum += mainThread.LastValue * 1e-6;
            statFrames++;
            CountStates();

            // During a sweep PerfSweep decides when a line is written
            if (now - windowStart >= logInterval && (sweep == null || !sweep.Holding)) Flush(now, null);
        }

        /// <summary>Starts a fresh measuring window now (PerfSweep).</summary>
        public void RestartWindow()
        {
            windowStart = Time.realtimeSinceStartup;
            ResetWindow();
        }

        /// <summary>Writes the window so far as one line tagged with <paramref name="tag"/> (PerfSweep).</summary>
        public void FlushNow(string tag) => Flush(Time.realtimeSinceStartup, tag);

        /// <summary>The video card's time in the window last written, ms a frame (PerfSweep.FleetLive, #291); 0 = not known.</summary>
        public float LastGpuMs { get; private set; }

        /// <summary>Writes a line as it is.</summary>
        public void Note(string line) => Append(line);

        void CountStates()
        {
            foreach (var kv in PerfTimer.states)
            {
                if (!stateFrames.TryGetValue(kv.Key, out var frames)) stateFrames[kv.Key] = frames = new Dictionary<string, int>();
                frames.TryGetValue(kv.Value, out int count);
                frames[kv.Value] = count + 1;
            }
        }

        /// <summary>A measuring window begins (a sweep step, a log line): averages kept elsewhere start afresh (CloudGpuTimers).</summary>
        public static event Action WindowReset;

        void ResetWindow()
        {
            WindowReset?.Invoke();
            frameMs.Clear();
            cpuMain = cpuRender = gpu = 0; timingFrames = 0;
            batchesSum = setPassSum = trisSum = gcSum = mainSum = 0; statFrames = 0;
            foreach (var s in PerfTimer.sections.Values) { s.ticks = s.gcExact = s.gcHeap = 0; s.calls = 0; }
            GcMeter.Reset();
            MainThreadBreakdown.Reset();
            foreach (var d in stateFrames.Values) d.Clear();
            windowStart = Mathf.Max(windowStart, Time.realtimeSinceStartup);
        }

        void Flush(float now, string tag)
        {
            int n = frameMs.Count;
            if (n == 0) { ResetWindow(); return; }
            frameMs.Sort();
            // 2026-12-09: frames over 250 ms (the window losing focus — the game stops while you take a screenshot —
            // or a map being put in) are counted apart: one 5 s stall in a 5 s window read as "140 fps" while every
            // other frame took 3–4 ms
            double sum = 0;
            int kept = 0, stalls = 0;
            float stallMs = 0f;
            foreach (float f in frameMs)
            {
                if (f > 250f) { stalls++; stallMs += f; continue; }
                sum += f; kept++;
            }
            float avg = kept > 0 ? (float)(sum / kept) : (float)((sum + stallMs) / n);
            float p95 = frameMs[Mathf.Min(n - 1, (int)(n * 0.95f))];
            float max = frameMs[n - 1];
            double tickToMs = 1000.0 / Stopwatch.Frequency;

            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append(DateTime.Now.ToString("HH:mm:ss", ci))
              .Append(tag != null ? " [" + tag + "]" : "")
              .AppendFormat(ci, " fps {0:F0} | frame avg {1:F2} p95 {2:F2} max {3:F2} ms", 1000f / avg, avg, p95, max);
            if (stalls > 0) sb.AppendFormat(ci, " | stalls {0} ({1:F1} s, not in fps)", stalls, stallMs / 1000f);
            LastGpuMs = timingFrames > 0 ? (float)(gpu / timingFrames) : 0f;
            if (timingFrames > 0)
                sb.AppendFormat(ci, " | cpu main {0:F2} render {1:F2} gpu {2:F2} ms",
                    cpuMain / timingFrames, cpuRender / timingFrames, gpu / timingFrames);
            else if (mainSum > 0)
                sb.AppendFormat(ci, " | main thread {0:F2} ms (no GPU timing)", mainSum / statFrames);
            if (statFrames > 0)
            {
                sb.AppendFormat(ci, " | batches {0:F0} setpass {1:F0} tris {2:F0}k", batchesSum / statFrames, setPassSum / statFrames, trisSum / statFrames / 1000.0);
                if (UnityEngine.Debug.isDebugBuild) sb.AppendFormat(ci, " gc {0:F1} KB/frame", gcSum / statFrames / 1024.0);   // a release build does not count it
                GcMeter.Report(sb);
            }

            if (VideoMemory.Read(out int vramUsed, out int vramBudget)) sb.AppendFormat(ci, " | vram {0} of {1} MB", vramUsed, vramBudget);

            sectionMs.Clear();
            if (PerfTimer.sections.Count > 0)
            {
                sb.Append(" | ours");
                foreach (var kv in PerfTimer.sections)
                {
                    double ms = kv.Value.ticks * tickToMs / n;
                    sectionMs[kv.Key] = ms;
                    sb.AppendFormat(ci, " {0} {1:F3}", kv.Key, ms);
                }
                sb.Append(" ms/frame");
            }
            MainThreadBreakdown.Report(sb, n);
            if (PerfTimer.values.Count > 0)
            {
                sb.Append(" |");
                foreach (var kv in PerfTimer.values) sb.AppendFormat(ci, " {0} {1:0.##}", kv.Key, kv.Value);
            }
            foreach (var st in stateFrames)
            {
                if (st.Value.Count == 0) continue;
                sb.Append(" | ").Append(st.Key);
                foreach (var kv in st.Value) sb.AppendFormat(ci, " {0} {1:F0}%", kv.Key, 100f * kv.Value / statFrames);
            }
            var view = Camera.main;   // #291: what the GPU's time depends on — where the camera is and where it looks
            if (view != null)
            {
                Vector3 at = view.transform.position, to = view.transform.eulerAngles;
                sb.AppendFormat(ci, " | cam at {0:F0} {1:F0} {2:F0} yaw {3:F0} pitch {4:F0}", at.x, at.y, at.z, to.y, Mathf.DeltaAngle(0f, to.x));
            }
#if UNITY_EDITOR
            sb.Append(" | scene views ").Append(UnityEditor.SceneView.sceneViews.Count)
              .Append(Application.isFocused ? "" : " | UNFOCUSED");
#endif
            Append(sb.ToString());
            if (GcMeter.Sections) Append(GcMeter.SectionsLine(tag, n));
            hudText = sb.ToString().Replace(" | ", "\n");
            windowStart = now;
            ResetWindow();
        }

        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => show, DrawGui);

        GUIStyle diagnosticsStyle;

        void DrawGui()   // OnGUI, only while there is something to draw (#250)
        {
            if (!show) return;
            diagnosticsStyle ??= UiKitGui.Label(UiTextRole.Caption);
            string text = string.IsNullOrEmpty(hudText) ? "Performance: collecting..." : hudText;
            var size = diagnosticsStyle.CalcSize(new GUIContent(text));
            float top = Mathf.Max(54f, SailingGame.UI.BattleMinimap.Bottom + 6f, SailingGame.UI.BattleSpeed.ButtonsBottom + 6f);
            var box = new Rect(Screen.width - size.x - 12f, top, size.x + 4f, size.y + 4f);
            UiKitGui.HudPanel(box);
            GUI.Label(new Rect(box.x + 2f, box.y + 2f, size.x, size.y), text, diagnosticsStyle);
        }
    }
}
