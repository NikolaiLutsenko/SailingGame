using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The visual-check list (MECHANICS.md M11.10) in the lower-right corner: a «Перевірка» button, and over it the list
    /// with its chat, open from the start, sliding down out of sight on a click and back up on the next. Only in a run
    /// with -checklist; otherwise it is never made. Was the battle log's window (M10.3, removed 2026-12-17, #220).
    /// The picked enemy's status panel (ShipDamage, M10.6) stands to the left of <see cref="Occupied"/>, so they never
    /// overlap.
    /// </summary>
    public class CheckListPanel : MonoBehaviour
    {
        [Tooltip("Window width at 1080 p, pixels (scaled with the screen height)")]
        public float width = 500f;

        static Rect panel, buttons, occupied;
        SnapshotEditor snapshots;
        bool open = true;
        float slide = 1f;   // 0 hidden .. 1 in place
        const float SlideTime = 0.25f;
        GUIStyle text, tab;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (!CheckList.Loaded || FindAnyObjectByType<CheckListPanel>() != null) return;
            var go = new GameObject("Check List Panel");
            DontDestroyOnLoad(go);
            go.AddComponent<CheckListPanel>();
        }

        /// <summary>True when the mouse (Input System position: origin at the bottom left) is over the panel.</summary>
        public static bool Blocks(Vector2 mouseScreen)
        {
            var gui = new Vector2(mouseScreen.x, Screen.height - mouseScreen.y);
            return SnapshotEditor.Busy || (panel.width > 0f && panel.Contains(gui)) || (buttons.width > 0f && buttons.Contains(gui)) || RunTimer.Blocks(gui);
        }

        /// <summary>GUI rect the button and the list (where it stands once open) take; empty when there is no check list.</summary>
        public static Rect Occupied => occupied;

        void Awake() => snapshots = gameObject.AddComponent<SnapshotEditor>();

        void OnDisable() => panel = buttons = occupied = default;

        void Update()
        {
            float to = open ? 1f : 0f;
            if (slide != to) slide = Mathf.MoveTowards(slide, to, Time.unscaledDeltaTime / SlideTime);
        }

        void OnGUI()
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.CheckListPanel");   // #250: IMGUI is drawn inside the render pipeline
            if (SnapshotEditor.Busy) return;   // not in the frame, nor over its editor
            float k = Screen.height / 1080f;
            float lh = Mathf.Round(20f * Mathf.Max(k, 0.75f));
            text ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip, padding = new RectOffset(0, 0, 0, 0) };
            tab ??= new GUIStyle(GUI.skin.button) { padding = new RectOffset(4, 4, 1, 1) };
            text.fontSize = tab.fontSize = Mathf.RoundToInt(lh * 0.58f);

            float w = width * k, margin = 12f * k;
            Color keep = GUI.color;

            // The button in the bottom right corner
            float bh = Mathf.Round(lh * 1.3f), bw = 96f * Mathf.Max(k, 0.75f);
            buttons = new Rect(Screen.width - margin - bw, Screen.height - margin - bh, bw, bh);
            GUI.color = new Color(1f, 1f, 1f, open ? 1f : 0.75f);
            if (GUI.Button(buttons, "Перевірка", tab))
            {
                open = !open;
                if (!open) CheckList.Unfocus();
            }
            GUI.color = keep;

            // As tall as it needs, up to 70% of the screen, above the button
            float h = Mathf.Min(CheckList.Height(w - 26f, lh, text.fontSize) + 16f + lh, Screen.height * 0.7f);
            float restY = buttons.yMin - 6f - h;
            var rest = new Rect(Screen.width - w - margin, restY, w, h);
            occupied = open || slide > 0f ? Rect.MinMaxRect(Mathf.Min(rest.xMin, buttons.xMin), rest.yMin, buttons.xMax, buttons.yMax) : buttons;
            if (slide <= 0f) { panel = default; return; }   // closed: nothing laid out or drawn

            // Sliding up from below the screen's edge
            float e01 = 1f - (1f - slide) * (1f - slide) * (1f - slide);   // ease out
            panel = new Rect(rest.x, Mathf.Lerp(Screen.height + 4f, restY, e01), w, h);
            bool hover = panel.Contains(Event.current.mousePosition);
            float a = hover ? 1f : 0.9f;

            GUI.color = new Color(0.05f, 0.06f, 0.08f, 0.8f * a);
            GUI.DrawTexture(panel, HudIcons.White);
            GUI.color = new Color(1f, 1f, 1f, a);
            GUI.Label(new Rect(panel.x + 8f, panel.y + 4f, w - 16f, lh), "ПЕРЕВІРИТИ: " + CheckList.Title, text);
            CheckList.Draw(new Rect(panel.x + 4f, panel.y + 8f + lh, w - 8f, h - 12f - lh), lh, text.fontSize, a, snapshots);
            GUI.color = keep;
        }
    }
}
