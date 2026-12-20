using System.Collections.Generic;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The crew's "all hands" orders as two buttons right of the shot selector: repairs (hammer, G) and fight the fire
    /// (flame, F). Each shows how long the job would take now; once started it cannot be called off: the button fills up
    /// and counts the seconds down, the other one waits. A button with nothing to do is dimmed; the fire button pulses
    /// red while something burns. Clicks here never fire the guns (<see cref="Blocks"/>).
    /// </summary>
    [RequireComponent(typeof(ShipCrewOrders))]
    public class CrewOrdersHud : MonoBehaviour
    {
        public float size = 56f;
        public float spacing = 10f;
        public float bottomMargin = 26f;
        [Tooltip("Gap between the shot selector (3 squares, centred) and these buttons")]
        public float gapFromAmmo = 34f;
        public Color activeColor = new Color(1f, 0.78f, 0.35f, 1f);

        static readonly Color Back = new Color(0f, 0f, 0f, 0.45f), BackHover = new Color(0.12f, 0.1f, 0.06f, 0.65f);
        static readonly Color Fill = new Color(0.55f, 0.38f, 0.1f, 0.7f);
        static readonly Color Alarm = new Color(1f, 0.25f, 0.15f, 1f);
        static readonly List<Rect> Rects = new List<Rect>();

        ShipCrewOrders crew;
        ShipFire fire;
        GUIStyle small, big;

        struct Button { public CrewDuty duty; public Texture2D icon; public string key, stop, title; }
        Button[] buttons;

        void Awake()
        {
            crew = GetComponent<ShipCrewOrders>();
            fire = GetComponent<ShipFire>();
            buttons = new[]
            {
                new Button { duty = CrewDuty.Leaks, icon = HudIcons.Hammer, key = "G", stop = "G: stop", title = "REPAIR" },
                new Button { duty = CrewDuty.Fire, icon = HudIcons.Flame, key = "F", stop = "F: stop", title = "FIRE" },
            };
        }

        void OnDisable() => Rects.Clear();

        /// <summary>True when the mouse (Input System position: origin at the bottom left) is over one of the buttons.</summary>
        public static bool Blocks(Vector2 mouseScreen)
        {
            var gui = new Vector2(mouseScreen.x, Screen.height - mouseScreen.y);
            foreach (var r in Rects) if (r.Contains(gui)) return true;
            return false;
        }

        void OnGUI()
        {
            using var hud = SailingGame.UI.HudBatch.Scope();
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.CrewOrdersHud");   // #250: IMGUI is drawn inside the render pipeline
            if (crew == null) return;
            small ??= new GUIStyle(GUI.skin.label) { fontSize = 11, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            big ??= new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            const float ammoWidth = 3f * 56f + 2f * 10f;   // AmmoHud's three squares
            float x0 = Screen.width * 0.5f + ammoWidth * 0.5f + gapFromAmmo;
            float y = Screen.height - bottomMargin - size;
            var e = Event.current;
            if (e.type == EventType.Repaint) Rects.Clear();

            for (int i = 0; i < buttons.Length; i++)
            {
                var b = buttons[i];
                var r = new Rect(x0 + i * (size + spacing), y, size, size);
                if (e.type == EventType.Repaint) Rects.Add(r);
                bool running = crew.Duty == b.duty;
                bool can = crew.CanStart(b.duty) || (running && crew.CanCancel);
                if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
                {
                    if (can) crew.Toggle(b.duty);
                    e.Use();
                    continue;
                }
                if (e.type != EventType.Repaint) continue;
                Draw(b, r, running, can, r.Contains(e.mousePosition));
            }
        }

        void Draw(Button b, Rect r, bool running, bool can, bool hover)
        {
            var white = HudIcons.White;
            var old = GUI.color;
            GUI.color = hover && can ? BackHover : Back;
            SailingGame.UI.HudBatch.Texture(r, white);
            if (running)
            {
                // Filled from the bottom as the work gets done
                float h = r.height * crew.JobProgress;
                GUI.color = Fill;
                SailingGame.UI.HudBatch.Texture(new Rect(r.x, r.yMax - h, r.width, h), white);
            }
            bool burning = b.duty == CrewDuty.Fire && fire != null && fire.Count > 0 && !running;
            Color frame = running ? activeColor
                        : burning ? Color.Lerp(Alarm, new Color(Alarm.r, Alarm.g, Alarm.b, 0.25f), 0.5f + 0.5f * Mathf.Sin(Time.time * 6f))
                        : can ? new Color(1f, 1f, 1f, 0.5f) : Color.clear;
            if (frame.a > 0f) Frame(r, frame, running ? 2f : 1.5f);

            float pad = size * 0.16f;
            GUI.color = new Color(1f, 1f, 1f, running ? 0.35f : can ? 1f : 0.3f);
            SailingGame.UI.HudBatch.Texture(new Rect(r.x + pad, r.y + pad, r.width - pad * 2f, r.height - pad * 2f), b.icon);

            // Title above, key in the corner, time below (or the countdown on the button while it runs)
            Label(new Rect(r.x - 10f, r.y - 17f, r.width + 20f, 16f), HudText.Of(b.title), small,
                  running ? activeColor : new Color(1f, 1f, 1f, can ? 0.85f : 0.4f));
            Label(new Rect(r.x + 2f, r.y + 1f, 16f, 16f), HudText.Of(b.key), small, new Color(1f, 1f, 1f, can ? 0.75f : 0.3f));
            if (running)
            {
                Label(r, HudText.Num("", Mathf.CeilToInt(crew.JobLeft)), big, activeColor);
                var stop = crew.CanCancel ? HudText.Of(b.stop) : HudText.Num("stop in ", Mathf.CeilToInt(crew.CancelIn));
                Label(new Rect(r.x - 10f, r.yMax + 2f, r.width + 20f, 16f), stop, small, new Color(1f, 1f, 1f, crew.CanCancel ? 0.9f : 0.5f));
            }
            else
            {
                float t = crew.EstimateTime(b.duty);
                var time = t > 0f ? HudText.Num("", Mathf.CeilToInt(t), " s") : HudText.Of("—");
                if (crew.Busy && t > 0f) time = HudText.Of("wait");
                else if (b.duty == CrewDuty.Fire && crew.FireReadyIn > 0f) time = HudText.Num("spreads ", Mathf.CeilToInt(crew.FireReadyIn));
                Label(new Rect(r.x - 10f, r.yMax + 2f, r.width + 20f, 16f), time, small, new Color(1f, 1f, 1f, can ? 0.9f : 0.4f));
            }
            GUI.color = old;
        }

        static void Frame(Rect r, Color c, float f)
        {
            var white = HudIcons.White;
            GUI.color = c;
            SailingGame.UI.HudBatch.Texture(new Rect(r.x, r.y, r.width, f), white);
            SailingGame.UI.HudBatch.Texture(new Rect(r.x, r.yMax - f, r.width, f), white);
            SailingGame.UI.HudBatch.Texture(new Rect(r.x, r.y, f, r.height), white);
            SailingGame.UI.HudBatch.Texture(new Rect(r.xMax - f, r.y, f, r.height), white);
        }

        static void Label(Rect r, GUIContent text, GUIStyle style, Color color)
        {
            GUI.color = Color.white;
            style.normal.textColor = new Color(0f, 0f, 0f, 0.75f * color.a);
            SailingGame.UI.HudBatch.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), text, style);
            style.normal.textColor = color;
            SailingGame.UI.HudBatch.Label(r, text, style);
        }
    }
}
