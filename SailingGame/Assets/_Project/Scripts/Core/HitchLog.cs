using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using SailingGame.Combat;
using SailingGame.Ship;
using SailingGame.Weather;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.Core
{
    /// <summary>
    /// Every frame over 100 ms as its own "[hitch]" line in perf.log: where that frame's time went, the render thread
    /// and the GPU around it, video memory, the camera's turn and what happened just before (PerfMonitor's summary of
    /// 5 s showed that there were stalls of 0.5–3 s in battle, not why). A frame here is one turn of the player loop,
    /// measured by MainThreadBreakdown's stamps, so the stall and its cause are in the same line. Builds only.
    /// MECHANICS.md → M15.7.
    /// </summary>
    public static class HitchLog
    {
        const double MinMs = 100;
        /// <summary>Frames a hitch waits before it is written: Unity knows the GPU's time some frames late.</summary>
        const int WaitFrames = 8;
        const int MaxLines = 1000;
        const double EventSeconds = 3, CameraSeconds = 1;

        /// <summary>Takes a finished line (PerfMonitor).</summary>
        public static Action<string> Write;

        class Hitch { public int frame; public string head, tail; public bool focus; }

        static readonly List<Hitch> waiting = new List<Hitch>();
        static readonly FrameTiming[] timing = new FrameTiming[WaitFrames + 6];
        static readonly double toMs = 1000.0 / Stopwatch.Frequency;
        static bool installed;
        static long frameStart, vramAt;
        static int frame, lines, collections;
        static int focusFrame = -10;
        static int vramUsed, vramBudget;

        // ------------------------------------------------------------------ events

        struct Happening { public long at; public string what; }
        static readonly Happening[] events = new Happening[24];
        static int eventCount;

        /// <summary>Something that may cost a hitch happened (main thread); the lines show the last few seconds of these.</summary>
        public static void Event(string what) => Event(what, Stopwatch.GetTimestamp());

        static void Event(string what, long at)
        {
            if (!installed) return;
            // the same thing over and over (a broadside's hits) takes one place
            int i = eventCount > 0 ? (eventCount - 1) % events.Length : 0;
            if (eventCount == 0 || events[i].what != what) i = eventCount++ % events.Length;
            events[i] = new Happening { at = at, what = what };
        }

        // ------------------------------------------------------------------ frames

        /// <summary>Starts watching (MainThreadBreakdown.Install).</summary>
        public static void Install(long now)
        {
            if (installed || Application.isBatchMode) return;
            installed = true;
            frameStart = now;
            collections = GC.CollectionCount(0);
            Application.focusChanged += OnFocus;
            Application.logMessageReceived += OnLog;
            ShipCannons.VolleyFired += (s, side, id, guns, ammo) => Event("broadside");
            CannonballSystem.HitShip += h => Event("ball hits a ship");
            ShipMasts.MastFell += (m, at) => Event("mast falls");
            Lightning.Struck += s => Event("lightning");
        }

        static void OnFocus(bool focused)
        {
            focusFrame = frame;
            foreach (var h in waiting) if (h.frame >= frame - 1) h.focus = true;
            Event(focused ? "window gets the focus" : "window loses the focus");
        }

        static void OnLog(string text, string stack, LogType type)
        {
            int end = text.IndexOf('\n');
            if (end < 0) end = text.Length;
            Event(text.Substring(0, Mathf.Min(end, 70)));
        }

        /// <summary>A turn of the player loop is over (MainThreadBreakdown, builds only).</summary>
        public static void FrameEnded(long now)
        {
            if (!installed) return;
            long start = frameStart;
            double ms = (now - start) * toMs;
            frameStart = now;
            Inputs(start);
            WatchCamera(now);
            int gc = GC.CollectionCount(0);
            if (ms >= MinMs && lines < MaxLines) { lines++; Take(ms, start, now, gc - collections); }
            collections = gc;
            foreach (var s in PerfTimer.sections.Values) s.frameTicks = 0;
            if ((now - vramAt) * toMs > 1000) { vramAt = now; VideoMemory.Read(out vramUsed, out vramBudget); }
            frame++;
            while (waiting.Count > 0 && frame - waiting[0].frame >= WaitFrames) WriteFirst();
        }

        /// <summary>Writes the hitches still waiting (the game closes).</summary>
        public static void Flush()
        {
            while (waiting.Count > 0) WriteFirst();
        }

        static void Take(double ms, long start, long now, int gc)
        {
            var ci = CultureInfo.InvariantCulture;
            var h = new Hitch { frame = frame, focus = focusFrame >= frame - 1 || !Application.isFocused };
            string state = UI.ShipSelectWindow.IsOpen ? "ship choice" : UI.MainMenu.IsOpen ? "main menu" : AI.BattleManager.Loading ? "loading"
                : Time.timeScale == 0f ? "paused" : "battle";
            h.head = string.Format(ci, "{0:HH:mm:ss.fff} [hitch] {1:F0} ms, frame {2}, {3}", DateTime.Now, ms, frame, state);

            var sb = new StringBuilder();
            MainThreadBreakdown.ReportFrame(sb);
            sb.Append(" | ours");
            foreach (var kv in PerfTimer.sections)
            {
                double own = kv.Value.frameTicks * toMs;
                if (own >= 3) sb.AppendFormat(ci, " {0} {1:F0}", kv.Key, own);
            }
            if (gc > 0) sb.Append(" | gc ").Append(gc);
            int wasUsed = vramUsed;
            vramAt = now;
            if (VideoMemory.Read(out vramUsed, out vramBudget))
                sb.Append(" | vram ").Append(wasUsed).Append(" -> ").Append(vramUsed).Append(" of ").Append(vramBudget).Append(" MB");
            CameraTurn(start, out float degrees, out float metres);
            sb.AppendFormat(ci, " | camera in the {0:F0} s before: {1:F0}° {2:F0} m", CameraSeconds, degrees, metres);
            sb.Append(" | before:");
            for (int k = Mathf.Max(0, eventCount - events.Length); k < eventCount; k++)
            {
                var e = events[k % events.Length];
                // seconds from the hitch's start: below zero = before it, above = inside it
                double at = (e.at - start) * toMs / 1000;
                if (at >= -EventSeconds) sb.AppendFormat(ci, " {0:+0.00;-0.00;0.00}s {1};", at, e.what);
            }
            h.tail = sb.ToString();
            waiting.Add(h);
        }

        static void WriteFirst()
        {
            var h = waiting[0];
            waiting.RemoveAt(0);
            // The longest of the frames around: Unity does not say which of them is the hitch itself
            double render = 0, gpu = 0, present = 0;
            uint n = FrameTimingManager.GetLatestTimings((uint)timing.Length, timing);
            for (int i = 0; i < n; i++)
            {
                render = Math.Max(render, timing[i].cpuRenderThreadFrameTime);
                gpu = Math.Max(gpu, timing[i].gpuFrameTime);
                present = Math.Max(present, timing[i].cpuMainThreadPresentWaitTime);
            }
            Write?.Invoke(h.head + (h.focus ? ", FOCUS CHANGE (Alt-Tab)" : "")
                + string.Format(CultureInfo.InvariantCulture, " | longest of {0} frames around: render thread {1:F0} gpu {2:F0} present wait {3:F0}", n, render, gpu, present)
                + h.tail);
        }

        // ------------------------------------------------------------------ what the player did

        static void Inputs(long at)
        {
            var mouse = Mouse.current;
            if (mouse != null)
            {
                if (mouse.leftButton.wasPressedThisFrame) Event("left click", at);
                if (mouse.rightButton.wasPressedThisFrame) Event("right click", at);
            }
            var kb = Keyboard.current;
            if (kb == null) return;
            var keys = kb.allKeys;
            for (int i = 0; i < keys.Count; i++)
                if (keys[i] != null && keys[i].wasPressedThisFrame) Event("key " + keys[i].keyCode, at);
        }

        // The camera's path, summed up: degrees turned and metres moved up to each frame
        struct View { public long at; public float degrees, metres; }
        static readonly View[] views = new View[256];
        static int viewCount;
        static Vector3 lastForward, lastPosition;

        static void WatchCamera(long now)
        {
            var cam = Camera.main;
            if (cam == null) return;
            var t = cam.transform;
            var v = viewCount > 0 ? views[(viewCount - 1) % views.Length] : default;
            if (viewCount > 0)
            {
                v.degrees += Vector3.Angle(lastForward, t.forward);
                v.metres += Vector3.Distance(lastPosition, t.position);
            }
            v.at = now;
            lastForward = t.forward;
            lastPosition = t.position;
            views[viewCount++ % views.Length] = v;
        }

        /// <summary>How far the camera turned and moved from CameraSeconds before <paramref name="start"/> to now.</summary>
        static void CameraTurn(long start, out float degrees, out float metres)
        {
            degrees = metres = 0f;
            if (viewCount == 0) return;
            var last = views[(viewCount - 1) % views.Length];
            long from = start - (long)(CameraSeconds * Stopwatch.Frequency);
            for (int k = Mathf.Max(0, viewCount - views.Length); k < viewCount; k++)
            {
                var v = views[k % views.Length];
                if (v.at < from) continue;
                degrees = last.degrees - v.degrees;
                metres = last.metres - v.metres;
                return;
            }
        }
    }
}
