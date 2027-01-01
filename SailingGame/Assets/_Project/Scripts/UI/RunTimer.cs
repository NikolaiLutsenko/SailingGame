using SailingGame.UI.Toolkit;
using System;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// A test run with a time limit (MECHANICS.md M11.10): -closeAt &lt;file&gt; holds the moment (UTC) the game closes. The
    /// last <see cref="WarnSeconds"/> a window in the middle of the screen counts down and can add time; the new moment
    /// goes back into the file, where lock.ps1's watcher reads it (it closes a game that did not close itself).
    /// </summary>
    public class RunTimer : MonoBehaviour
    {
        const float WarnSeconds = 30f;

        static Rect window;
        string path;
        DateTime closeAt;
        GUIStyle text, button;

        /// <summary>True when the point (GUI coordinates) is over the countdown window.</summary>
        public static bool Blocks(Vector2 gui) => window.width > 0f && window.Contains(gui);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            window = default;
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-closeAt");
            if (i < 0 || i + 1 >= args.Length) return;
            try
            {
                var at = DateTime.Parse(File.ReadAllText(args[i + 1]).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
                var go = new GameObject("Run Timer");
                DontDestroyOnLoad(go);
                var timer = go.AddComponent<RunTimer>();
                timer.path = args[i + 1];
                timer.closeAt = at;
                Application.runInBackground = true;   // the countdown goes on while the player types elsewhere
            }
            catch (Exception e) { Debug.LogWarning($"[RunTimer] {args[i + 1]} not read: {e.Message}"); }
        }

        float Left => (float)(closeAt - DateTime.UtcNow).TotalSeconds;

        bool ShowsGlass() => path != null && Left <= WarnSeconds;
        void OnEnable() => UiKitGlassBackdrop.Register(ShowsGlass);
        void OnDisable() => UiKitGlassBackdrop.Unregister(ShowsGlass);

        void Update()
        {
            if (Left <= 0f) Application.Quit();
        }

        void Extend(int minutes)
        {
            closeAt = closeAt.AddMinutes(minutes);
            try { File.WriteAllText(path, closeAt.ToString("o", CultureInfo.InvariantCulture)); }
            catch (Exception e) { Debug.LogWarning($"[RunTimer] {path} not written: {e.Message}"); }
        }

        void OnGUI()
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.RunTimer");   // #250: IMGUI is drawn inside the render pipeline
            float left = Left;
            if (left > WarnSeconds) { window = default; return; }
            GUI.depth = -200;
            float k = Mathf.Max(Screen.height / 1080f, 0.75f);
            text ??= new GUIStyle(UiKitGui.Label(UiTextRole.Caption)) { alignment = TextAnchor.MiddleCenter };
            button ??= UiKitGui.Button(compact: true);
            text.fontSize = Mathf.RoundToInt(20f * k);
            button.fontSize = Mathf.RoundToInt(15f * k);

            float w = 420f * k, h = 130f * k;
            window = new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h);
            Color keep = GUI.color;
            UiKitGui.GlassPanel(window);
            GUI.color = Color.white;
            GUI.Label(new Rect(window.x, window.y + 14f * k, w, 40f * k), $"Гра закриється через {Mathf.CeilToInt(Mathf.Max(left, 0f))} с", text);
            float bw = 120f * k, bh = 40f * k, gap = 12f * k, x = window.x + (w - 3f * bw - 2f * gap) * 0.5f, y = window.yMax - bh - 18f * k;
            if (GUI.Button(new Rect(x, y, bw, bh), "+2 хв", button)) Extend(2);
            if (GUI.Button(new Rect(x + bw + gap, y, bw, bh), "+5 хв", button)) Extend(5);
            if (GUI.Button(new Rect(x + 2f * (bw + gap), y, bw, bh), "Закрити зараз", button)) Application.Quit();
            GUI.color = keep;
        }
    }
}
