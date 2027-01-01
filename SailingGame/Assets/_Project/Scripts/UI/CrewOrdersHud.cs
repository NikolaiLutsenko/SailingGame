using System.Collections.Generic;
using SailingGame.Ship;
using SailingGame.UI.Toolkit;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace SailingGame.UI
{
    /// <summary>
    /// The crew's "all hands" orders as two buttons right of the shot selector: repairs (hammer, R) and fight the fire
    /// (flame, T); a third, haul her off (anchor, Y), only while she is aground. Each shows how long the job would take now; once started it cannot be called off: the button fills up
    /// and counts the seconds down, the other one waits. A button with nothing to do is dimmed; the fire button pulses
    /// red while something burns. Clicks here never fire the guns (<see cref="Blocks"/>).
    /// #293: elements of UI Toolkit; the click is read from the mouse (Input System) over the buttons' rectangles.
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

        struct Button { public CrewDuty duty; public UiIcon icon; public string key, stop, title; }
        Button[] buttons;

        sealed class View { public VisualElement box, fill; public Image icon; public Label title, key, count, under; }
        VisualElement root;
        View[] views;

        void Awake()
        {
            crew = GetComponent<ShipCrewOrders>();
            fire = GetComponent<ShipFire>();
            buttons = new[]
            {
                new Button { duty = CrewDuty.Leaks, icon = UiIcon.Repair, key = "R", stop = "R: stop", title = "REPAIR" },
                new Button { duty = CrewDuty.Fire, icon = UiIcon.Fire, key = "T", stop = "T: stop", title = "FIRE" },
                // only while she is aground (M16.7)
                new Button { duty = CrewDuty.Refloat, icon = UiIcon.Anchor, key = "Y", stop = "Y: stop", title = "HAUL OFF" },
            };
        }

        void OnEnable() => HudRoot.Late(Tick);

        void OnDisable()
        {
            HudRoot.Unlate(Tick);
            Rects.Clear();
            root?.Show(false);
        }

        void OnDestroy() => root?.RemoveFromHierarchy();

        /// <summary>True when the mouse (Input System position: origin at the bottom left) is over one of the buttons.</summary>
        public static bool Blocks(Vector2 mouseScreen)
        {
            var gui = new Vector2(mouseScreen.x, Screen.height - mouseScreen.y);
            foreach (var r in Rects) if (r.Contains(gui)) return true;
            return false;
        }

        void Make()
        {
            var layer = HudRoot.Layer(HudLayer.Bottom);
            if (layer == null) return;
            root = Ui.Box(layer, null, "Crew orders");
            views = new View[buttons.Length];
            var shadow = new Color(0f, 0f, 0f, 0.75f);
            for (int i = 0; i < buttons.Length; i++)
            {
                var v = new View();
                v.box = Ui.Box(root);
                v.fill = Ui.Box(v.box, Fill);
                v.icon = Ui.Picture(v.box, null);
                HudIcons.SetVector(v.icon, buttons[i].icon);
                v.title = Ui.Text(root, 11, true, TextAnchor.MiddleCenter);
                v.key = Ui.Text(v.box, 11, true, TextAnchor.MiddleCenter);
                v.count = Ui.Text(v.box, 20, true, TextAnchor.MiddleCenter);
                v.under = Ui.Text(root, 11, true, TextAnchor.MiddleCenter);
                foreach (var l in new[] { v.title, v.key, v.count, v.under }) l.Shadow(1f, shadow);
                views[i] = v;
            }
        }

        void Tick()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("HUD.CrewOrdersHud");
            if (crew == null) return;
            if (root == null) { Make(); if (root == null) return; }
            root.Show(true);
            const float ammoWidth = 3f * 56f + 2f * 10f;   // AmmoHud's three squares
            float x0 = Screen.width * 0.5f + ammoWidth * 0.5f + gapFromAmmo;
            float y = Screen.height - bottomMargin - size;
            var mouse = Mouse.current;
            Vector2 at = mouse != null ? mouse.position.ReadValue() : new Vector2(-1f, -1f);
            at.y = Screen.height - at.y;
            bool click = mouse != null && mouse.leftButton.wasPressedThisFrame;
            Rects.Clear();

            for (int i = 0; i < buttons.Length; i++)
            {
                var b = buttons[i];
                bool shown = b.duty != CrewDuty.Refloat || crew.Duty == b.duty || crew.EstimateTime(b.duty) > 0f;
                views[i].box.Show(shown); views[i].title.Show(shown); views[i].under.Show(shown);
                if (!shown) continue;
                var r = new Rect(x0 + i * (size + spacing), y, size, size);
                Rects.Add(r);
                bool running = crew.Duty == b.duty;
                bool can = crew.CanStart(b.duty) || (running && crew.CanCancel);
                bool over = r.Contains(at);
                if (click && over && can) { crew.Toggle(b.duty); running = crew.Duty == b.duty; can = crew.CanStart(b.duty) || (running && crew.CanCancel); }
                Draw(views[i], b, r, running, can, over);
            }
        }

        void Draw(View v, Button b, Rect r, bool running, bool can, bool hover)
        {
            v.box.Place(r);
            v.box.Fill(hover && can ? BackHover : Back);
            // Filled from the bottom as the work gets done
            v.fill.Show(running);
            float h = running ? r.height * crew.JobProgress : 0f;
            bool burning = b.duty == CrewDuty.Fire && fire != null && fire.Count > 0 && !running;
            Color frame = running ? activeColor
                        : burning ? Color.Lerp(Alarm, new Color(Alarm.r, Alarm.g, Alarm.b, 0.25f), 0.5f + 0.5f * Mathf.Sin(Time.time * 6f))
                        : can ? new Color(1f, 1f, 1f, 0.5f) : Color.clear;
            float f = frame.a > 0f ? (running ? 2f : 1.5f) : 0f;
            v.box.Frame(f, frame);
            // inside the frame: the element's children are placed from its inner corner
            if (running) v.fill.Place(new Rect(-f, r.height - h - f, r.width, h));

            float pad = size * 0.16f;
            v.icon.Place(new Rect(pad - f, pad - f, r.width - pad * 2f, r.height - pad * 2f));
            v.icon.Tint(can && !running ? Color.white : UiTheme.DisabledText);

            // Title above, key in the corner, time below (or the countdown on the button while it runs)
            v.title.Place(new Rect(r.x - 10f, r.y - 17f, r.width + 20f, 16f));
            v.title.Set(b.title, running ? activeColor : new Color(1f, 1f, 1f, can ? 0.85f : 0.4f));
            v.key.Place(new Rect(2f - f, 1f - f, 16f, 16f));
            v.key.Set(b.key, new Color(1f, 1f, 1f, can ? 0.75f : 0.3f));
            v.count.Show(running);
            var under = new Rect(r.x - 10f, r.yMax + 2f, r.width + 20f, 16f);
            v.under.Place(under);
            if (running)
            {
                v.count.Place(new Rect(-f, -f, r.width, r.height));
                v.count.Set(HudText.Num("", Mathf.CeilToInt(crew.JobLeft)).text, activeColor);
                var stop = crew.CanCancel ? b.stop : HudText.Num("stop in ", Mathf.CeilToInt(crew.CancelIn)).text;
                v.under.Set(stop, new Color(1f, 1f, 1f, crew.CanCancel ? 0.9f : 0.5f));
            }
            else
            {
                float t = crew.EstimateTime(b.duty);
                string time = t > 0f ? HudText.Num("", Mathf.CeilToInt(t), " s").text : "—";
                if (crew.Busy && t > 0f) time = "wait";
                else if (b.duty == CrewDuty.Fire && crew.FireReadyIn > 0f) time = HudText.Num("spreads ", Mathf.CeilToInt(crew.FireReadyIn)).text;
                v.under.Set(time, new Color(1f, 1f, 1f, can ? 0.9f : 0.4f));
            }
            Shade(v.title); Shade(v.key); Shade(v.count); Shade(v.under);
        }

        /// <summary>The text's shadow as dark as the text is clear.</summary>
        static void Shade(Label l) => l.Shadow(1f, new Color(0f, 0f, 0f, 0.75f * l.style.color.value.a));
    }
}
