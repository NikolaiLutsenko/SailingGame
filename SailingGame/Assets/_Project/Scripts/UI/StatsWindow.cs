using System.Collections.Generic;
using SailingGame.AI;
using SailingGame.UI.Toolkit;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.UI
{
    /// <summary>
    /// The statistics of every battle on the project, in the game: F10 opens and closes it (the game pauses while it is
    /// open). Sections on the left (shot balance first), their tables on the right, scrolling. The same numbers as the
    /// editor's Battle Report (AI/BattleStats): this machine's battles plus everyone's shipped with the build.
    /// Made by itself at start.
    /// </summary>
    public class StatsWindow : MonoBehaviour
    {
        public static bool IsOpen { get; private set; }

        List<BattleStats.Section> sections;
        int battles, current;
        Vector2 scroll;
        GUIStyle text, bold, head, note, tab, title;
        readonly Dictionary<BattleStats.Table, float[]> widths = new Dictionary<BattleStats.Table, float[]>();
        int widthsFont;

        static bool ShowsGlass() => IsOpen;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<StatsWindow>() != null) return;
            var go = new GameObject("Stats Window");
            DontDestroyOnLoad(go);
            go.AddComponent<StatsWindow>();
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.f10Key.wasPressedThisFrame) Toggle();
            else if (IsOpen && Core.PadInput.Cancel()) Close();   // Esc, the pad's ○ / Options (#155)
        }

        void OnDisable()
        {
            if (IsOpen) Close();
            UiKitGlassBackdrop.Unregister(ShowsGlass);
        }

        void OnEnable() => UiKitGlassBackdrop.Register(ShowsGlass);

        public void Toggle()
        {
            if (IsOpen) Close();
            else Open();
        }

        void Open()
        {
            Refresh();
            IsOpen = true;
            SailingGame.Core.GameTime.Hold(this);
        }

        void Close()
        {
            IsOpen = false;
            SailingGame.Core.GameTime.Release(this);
        }

        void Refresh()
        {
            var all = BattleStats.LoadAll();
            battles = all.Count;
            sections = BattleStats.Build(all);
            widths.Clear();
            current = Mathf.Clamp(current, 0, Mathf.Max(0, sections.Count - 1));
        }

        // ------------------------------------------------------------------ drawing

        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => IsOpen, DrawGui);

        void DrawGui()   // OnGUI, only while there is something to draw (#250)
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.StatsWindow");   // #250: IMGUI is drawn inside the render pipeline
            if (!IsOpen || sections == null) return;
            GUI.depth = -100;
            float k = Mathf.Max(Screen.height / 1080f, 0.7f);
            float lh = Mathf.Round(22f * k);
            int fs = Mathf.RoundToInt(UiTheme.FontSize(UiTextRole.Caption) * k);
            if (text == null)
            {
                text = UiKitGui.Label(UiTextRole.Caption, TextAnchor.MiddleLeft);
                text.clipping = TextClipping.Overflow;
                text.padding = new RectOffset();
                bold = new GUIStyle(text) { fontStyle = FontStyle.Bold };
                head = new GUIStyle(text) { fontStyle = FontStyle.Bold };
                note = new GUIStyle(text) { wordWrap = true, alignment = TextAnchor.UpperLeft };
                title = new GUIStyle(bold);
                tab = UiKitGui.Button(TextAnchor.MiddleLeft, compact: true);
            }
            text.fontSize = bold.fontSize = head.fontSize = note.fontSize = tab.fontSize = fs;
            title.fontSize = Mathf.RoundToInt(UiTheme.FontSize(UiTextRole.Heading) * k);
            if (widthsFont != fs) { widths.Clear(); widthsFont = fs; }

            var win = new Rect(Screen.width * 0.05f, Screen.height * 0.05f, Screen.width * 0.9f, Screen.height * 0.9f);
            Color keep = GUI.color;
            UiKitGui.GlassPanel(win);
            GUI.color = Color.white;

            PadNav.Layer(PadNav.StatsLayer);   // the pad's focus (#155)
            // Header
            GUI.Label(new Rect(win.x + 16f, win.y + 10f, win.width * 0.6f, lh * 1.3f), $"СТАТИСТИКА БОЇВ  ·  боїв: {battles}", title);
            float bw = 110f * k;
            if (UiKitGui.MenuButton(new Rect(win.xMax - 16f - bw, win.y + 10f, bw, lh), "Закрити (F10)", tab)) { Close(); GUI.color = keep; return; }
            if (UiKitGui.MenuButton(new Rect(win.xMax - 24f - bw * 2f, win.y + 10f, bw, lh), "Оновити", tab)) Refresh();

            // Sections
            float top = win.y + 16f + lh * 1.4f, side = 220f * k;
            for (int i = 0; i < sections.Count; i++)
            {
                var r = new Rect(win.x + 12f, top + i * (lh + 4f), side, lh);
                if (UiKitGui.MenuButton(r, sections[i].title, tab, selected: i == current)) { current = i; scroll = Vector2.zero; }
            }
            GUI.color = Color.white;
            if (battles == 0)
            {
                GUI.Label(new Rect(win.x + side + 40f, top, win.width - side - 60f, lh * 3f), "Боїв ще нема: зіграй бій і відкрий це вікно знову.", note);
                GUI.color = keep;
                return;
            }

            // The section
            var s = sections[Mathf.Clamp(current, 0, sections.Count - 1)];
            var view = new Rect(win.x + side + 30f, top, win.xMax - (win.x + side + 30f) - 12f, win.yMax - top - 12f);
            float inner = view.width - 20f;
            float h = SectionHeight(s, inner, lh);
            scroll = GUI.BeginScrollView(view, scroll, new Rect(0f, 0f, Mathf.Max(inner, ContentWidth(s, lh)), h));
            float y = 0f;
            if (!string.IsNullOrEmpty(s.note))
            {
                float nh = note.CalcHeight(new GUIContent(s.note), inner);
                GUI.color = UiTheme.Muted;
                GUI.Label(new Rect(0f, y, inner, nh), s.note, note);
                y += nh + 8f;
            }
            foreach (var l in s.lines)
            {
                float nh = note.CalcHeight(new GUIContent(l.text), inner);
                GUI.color = ToneColor(l.tone);
                GUI.Label(new Rect(0f, y, inner, nh), l.text, l.tone == BattleStats.Tone.Bad ? bold : note);
                y += nh + 4f;
            }
            foreach (var t in s.tables) y = DrawTable(t, y, lh) + lh * 0.6f;
            PadNav.StickScroll(ref scroll);
            GUI.EndScrollView();
            GUI.color = keep;
        }

        float SectionHeight(BattleStats.Section s, float inner, float lh)
        {
            float h = 0f;
            if (!string.IsNullOrEmpty(s.note)) h += note.CalcHeight(new GUIContent(s.note), inner) + 8f;
            foreach (var l in s.lines) h += note.CalcHeight(new GUIContent(l.text), inner) + 4f;
            foreach (var t in s.tables) h += (t.rows.Count + (t.headers != null ? 1 : 0) + (string.IsNullOrEmpty(t.title) ? 0 : 1)) * lh + lh * 0.6f + 4f;
            return h + lh;
        }

        float ContentWidth(BattleStats.Section s, float lh)
        {
            float w = 0f;
            foreach (var t in s.tables)
            {
                float sum = 0f;
                foreach (float c in Widths(t, lh)) sum += c;
                w = Mathf.Max(w, sum);
            }
            return w;
        }

        float[] Widths(BattleStats.Table t, float lh)
        {
            if (widths.TryGetValue(t, out var w)) return w;
            int cols = t.headers != null ? t.headers.Length : 0;
            foreach (var r in t.rows) cols = Mathf.Max(cols, r.Length);
            w = new float[cols];
            for (int c = 0; c < cols; c++)
            {
                if (t.headers != null && c < t.headers.Length) w[c] = head.CalcSize(new GUIContent(t.headers[c])).x;
                foreach (var r in t.rows)
                    if (c < r.Length) w[c] = Mathf.Max(w[c], text.CalcSize(new GUIContent(r[c].text)).x + (r[c].bar >= 0f ? lh * 3.5f : 0f));
                w[c] += lh * 0.9f;
            }
            widths[t] = w;
            return w;
        }

        float DrawTable(BattleStats.Table t, float y, float lh)
        {
            var w = Widths(t, lh);
            float total = 0f;
            foreach (float c in w) total += c;
            if (!string.IsNullOrEmpty(t.title))
            {
                GUI.color = UiTheme.MenuSelectionEdge;
                GUI.Label(new Rect(0f, y, 2000f, lh), t.title, bold);
                y += lh;
            }
            if (t.headers != null)
            {
                float x = 0f;
                GUI.color = UiTheme.Muted;
                for (int c = 0; c < t.headers.Length && c < w.Length; c++) { GUI.Label(new Rect(x, y, w[c], lh), t.headers[c], head); x += w[c]; }
                y += lh;
            }
            foreach (var r in t.rows)
            {
                UiKitGui.Fill(new Rect(0f, y + lh - UiTheme.BorderWidth, total, UiTheme.BorderWidth), UiTheme.DataDivider);
                float x = 0f;
                for (int c = 0; c < r.Length && c < w.Length; c++)
                {
                    var cell = r[c];
                    GUI.color = ToneColor(cell.tone);
                    GUI.Label(new Rect(x, y, w[c], lh), cell.text, cell.tone == BattleStats.Tone.Bad || cell.tone == BattleStats.Tone.Head ? bold : text);
                    if (cell.bar >= 0f)
                    {
                        float tw = text.CalcSize(new GUIContent(cell.text)).x + 6f;
                        UiKitGui.Fill(new Rect(x + tw, y + lh * 0.35f, Mathf.Clamp01(cell.bar) * lh * 3f, lh * 0.3f),
                            UiTheme.AdjustSurface(UiTheme.DataPlayer, 1f, 0.85f));
                    }
                    x += w[c];
                }
                y += lh;
            }
            return y;
        }

        static Color ToneColor(BattleStats.Tone t) => t switch
        {
            BattleStats.Tone.You => UiTheme.DataPlayer,
            BattleStats.Tone.AI => UiTheme.DataOpponent,
            BattleStats.Tone.Good => UiTheme.Success,
            BattleStats.Tone.Bad => UiTheme.Danger,
            BattleStats.Tone.Dim => UiTheme.Muted,
            BattleStats.Tone.Head => UiTheme.MenuSelectionEdge,
            _ => UiTheme.Text,
        };
    }
}
