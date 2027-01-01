using System.Collections.Generic;
using SailingGame.Core;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The windows' controls on the gamepad (#155, MECHANICS.md M10.9). The IMGUI windows draw their buttons, toggles and
    /// sliders through these calls instead of GUI.*: with the mouse they are the same controls; with the pad one of them
    /// has the focus (lit as under the mouse; a slider underlined in gold) — the D-pad or the left stick moves it to the nearest control that way on the screen,
    /// ✕ presses it, ← / → move a focused slider. Only the top layer takes the pad: each window names its layer
    /// (<see cref="Layer"/>), the highest one that drew a control last frame wins (a window over another, a list over its window).
    /// </summary>
    public static class PadNav
    {
        // Layers, low to high: a window drawn over another has a higher one
        /// <summary>No layer: controls drawn under it are the mouse's only (a debug overlay sharing a window's parts).</summary>
        public const int NoLayer = -1;
        public const int MainMenuLayer = 10, CareerLayer = 11 /* …14: a page each */, GameMenuLayer = 15, ShipSelectLayer = 20, ShipSelectList = 22, SummaryLayer = 25,
            CaptainLayer = 30, StatsLayer = 35, SettingsLayer = 40, AimSettingsLayer = 45, DevSettingsLayer = 50;

        enum Kind { Button, Slider }

        struct Item { public Rect screen; public Kind kind; }

        /// <summary>A window with pad controls was drawn last frame: the battle leaves the pad to it.</summary>
        public static bool Active => activeLayer >= 0;

        static int layer, index;              // the layer drawing now and its next control's number in this event
        static int activeLayer = -1;          // the layer the pad drives (the highest drawn last frame)
        static int drawnMax = -1, drawnFrame = -1;
        static readonly List<Item> items = new List<Item>(), drawing = new List<Item>();
        static readonly Dictionary<int, int> focusOf = new Dictionary<int, int>();
        static int focus;                     // the active layer's focused control
        static Rect focusRect;                // where it was: a changed layout finds the nearest one to it
        static bool press;                    // ✕ this frame: the focused control fires when drawn
        static float sliderMove;              // the focused slider's move this frame, share of its range
        static Rect focusScreen; static bool focusDrawn;   // the focused control's place in this GUI event (KeepInView)

        // Moving the focus: a press moves once, held it repeats
        const float RepeatDelay = 0.35f, RepeatEvery = 0.11f, StickDir = 0.55f;
        const float SliderStep = 0.05f, SliderEvery = 0.06f;   // a slider: 5% of its range a step (the captain's rounds to 5%)
        static Vector2Int heldDir;
        static float nextRepeat;
        static readonly Color FocusColor = new Color(1f, 0.82f, 0.36f, 1f);

        /// <summary>The window's controls from here on belong to this layer (call at the top of its OnGUI, every event).</summary>
        public static void Layer(int which)
        {
            layer = which;
            index = 0;
            focusDrawn = false;
        }

        /// <summary>The control drawn last has the pad's focus (a list that scrolls by itself keeps it in view).</summary>
        public static bool LastFocused { get; private set; }

        /// <summary>A control's number in its layer so far this event: pass it to <see cref="KeepInView"/>.</summary>
        public static int Count => index;

        /// <summary>Once a frame, before the scripts' Update (PadInput): the focus moves, ✕ arms the focused control.</summary>
        internal static void Tick()
        {
            // last frame's drawing becomes the map the focus moves on
            int frame = Time.frameCount;
            if (drawnFrame < frame - 1) { drawnMax = -1; drawing.Clear(); }   // nothing drawn for a frame: no window
            int newLayer = drawnMax;
            if (newLayer != activeLayer)
            {
                if (activeLayer >= 0) focusOf[activeLayer] = focus;
                activeLayer = newLayer;
                focus = activeLayer >= 0 && focusOf.TryGetValue(activeLayer, out int f) ? f : 0;
                focusRect = default;
            }
            items.Clear();
            items.AddRange(drawing);
            drawing.Clear();
            drawnMax = -1;
            press = false;
            sliderMove = 0f;
            if (activeLayer < 0 || items.Count == 0) return;

            if (focus >= items.Count) focus = Nearest(focusRect);
            var pad = PadInput.Pad;
            if (pad == null || !PadInput.UsingPad) { heldDir = Vector2Int.zero; return; }

            Vector2Int dir = Vector2Int.zero;
            if (pad.dpad.up.isPressed) dir.y = 1; else if (pad.dpad.down.isPressed) dir.y = -1;
            if (pad.dpad.left.isPressed) dir.x = -1; else if (pad.dpad.right.isPressed) dir.x = 1;
            if (dir == Vector2Int.zero)
            {
                Vector2 s = pad.leftStick.ReadValue();
                if (Mathf.Abs(s.y) > StickDir && Mathf.Abs(s.y) >= Mathf.Abs(s.x)) dir.y = s.y > 0f ? 1 : -1;
                else if (Mathf.Abs(s.x) > StickDir) dir.x = s.x > 0f ? 1 : -1;
            }

            float now = Time.unscaledTime;
            if (dir == Vector2Int.zero) heldDir = Vector2Int.zero;
            else if (dir != heldDir) { heldDir = dir; nextRepeat = now + RepeatDelay; Step(dir); }
            else if (now >= nextRepeat) { nextRepeat = now + (items[focus].kind == Kind.Slider && dir.x != 0 ? SliderEvery : RepeatEvery); Step(dir); }

            if (PadInput.Take(pad.buttonSouth)) press = true;
        }

        /// <summary>← / → on a slider move it a step; otherwise the focus moves.</summary>
        static void Step(Vector2Int dir)
        {
            if (items[focus].kind == Kind.Slider && dir.x != 0) sliderMove = dir.x * SliderStep;
            else Move(dir);
        }

        /// <summary>The focus to the nearest control that way: the most in line, then the nearest.</summary>
        static void Move(Vector2Int dir)
        {
            Vector2 from = items[focus].screen.center;
            Vector2 d = new Vector2(dir.x, -dir.y);   // the screen's y goes down
            int best = -1;
            float bestScore = float.MaxValue;
            for (int i = 0; i < items.Count; i++)
            {
                if (i == focus) continue;
                Rect r = items[i].screen;
                // the nearest point of the other control, so a wide row and a narrow button still meet
                Vector2 to = new Vector2(Mathf.Clamp(from.x, r.xMin, r.xMax), Mathf.Clamp(from.y, r.yMin, r.yMax));
                Vector2 v = to - from;
                float along = Vector2.Dot(v, d);
                if (along <= 0.5f) continue;
                float across = Mathf.Abs(v.x * d.y - v.y * d.x);
                float score = along + 2.5f * across;
                if (score < bestScore) { bestScore = score; best = i; }
            }
            if (best >= 0) focus = best;
        }

        static int Nearest(Rect r)
        {
            int best = 0;
            float bestD = float.MaxValue;
            for (int i = 0; i < items.Count; i++)
            {
                float d = (items[i].screen.center - r.center).sqrMagnitude;
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        /// <summary>Registers this control; true if it has the pad's focus now.</summary>
        static bool Register(Rect local, Kind kind)
        {
            if (layer < 0) { LastFocused = false; return false; }
            var ev = Event.current;
            bool focused = Register(ToScreen(local), kind, ev.type == EventType.Repaint);
            if (focused && ev.type == EventType.Repaint && kind == Kind.Slider) Underline(local);   // buttons light up as under the mouse
            return focused;
        }

        /// <param name="drawn">the control is on this frame's map the focus moves on (once a frame)</param>
        static bool Register(Rect screen, Kind kind, bool drawn)
        {
            int i = index++;
            if (drawn)
            {
                int frame = Time.frameCount;
                if (drawnFrame != frame) { drawnFrame = frame; }
                if (layer > drawnMax) { drawnMax = layer; drawing.Clear(); }
                if (layer == drawnMax) drawing.Add(new Item { screen = screen, kind = kind });
            }
            bool focused = PadInput.UsingPad && layer == activeLayer && i == focus;
            LastFocused = focused;
            if (focused)
            {
                focusRect = screen;
                focusScreen = screen;
                focusDrawn = true;
            }
            return focused;
        }

        static Rect ToScreen(Rect r)
        {
            Vector2 a = GUIUtility.GUIToScreenPoint(r.min), b = GUIUtility.GUIToScreenPoint(r.max);
            return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        /// <summary>A focused slider: a thin gold line under it (a slider has no hover look of its own to show).</summary>
        static void Underline(Rect r)
        {
            var old = GUI.color;
            GUI.color = FocusColor;
            GUI.DrawTexture(new Rect(r.x, r.yMax + 2f, r.width, 2f), Texture2D.whiteTexture);
            GUI.color = old;
        }

        // IMGUI's own control hints: a focused control drawn by hand takes the same id GUI.Button / GUI.Toggle would,
        // so the controls after it keep theirs (a text field's focus, a held button)
        static readonly int ButtonHint = "Button".GetHashCode(), ToggleHint = "Toggle".GetHashCode();

        /// <summary>The focused control fires now (✕ this frame): once.</summary>
        static bool Fire(bool focused)
        {
            if (!focused || !press) return false;
            press = false;
            return true;
        }

        // ------------------------------------------------------------------ the controls

        /// <summary>A button that is not the GUI's (a UI Toolkit element), px of the screen, y down: call for each once a
        /// frame, in LateUpdate, after <see cref="Layer"/>. True: ✕ pressed it; <see cref="LastFocused"/> — it has the focus.</summary>
        public static bool Element(Rect screen) => Fire(Register(screen, Kind.Button, true));

        public static bool Button(Rect r, string text, GUIStyle style) => Button(r, new GUIContent(text), style);

        public static bool Button(Rect r, GUIContent content, GUIStyle style)
        {
            bool focused = Register(r, Kind.Button);
            bool clicked;
            if (focused && Event.current.type == EventType.Repaint)
            {
                // the focus looks like the mouse over it (the user 2026-12-14: no frame, the hover's light)
                GUIUtility.GetControlID(ButtonHint, FocusType.Passive, r);
                style.Draw(r, content, true, false, false, false);
                clicked = false;
            }
            else clicked = GUI.Button(r, content, style);
            return Fire(focused) || clicked;
        }

        public static bool Toggle(Rect r, bool value, string text, GUIStyle style) => Toggle(r, value, new GUIContent(text), style);

        public static bool Toggle(Rect r, bool value, GUIContent content, GUIStyle style)
        {
            bool focused = Register(r, Kind.Button);
            bool now;
            if (focused && Event.current.type == EventType.Repaint)
            {
                GUIUtility.GetControlID(ToggleHint, FocusType.Passive, r);
                style.Draw(r, content, true, false, value, false);
                now = value;
            }
            else now = GUI.Toggle(r, value, content, style);
            return Fire(focused) ? !value : now;
        }

        /// <summary>
        /// A text-only scroll (no controls in it): the pad's right stick scrolls it, while this layer has the pad.
        /// Call inside the window's OnGUI with its layer set.
        /// </summary>
        public static void StickScroll(ref Vector2 scroll)
        {
            var pad = PadInput.Pad;
            if (pad == null || !PadInput.UsingPad || layer != activeLayer || Event.current.type != EventType.Repaint) return;
            float y = PadInput.Stick(pad.rightStick).y;
            if (y != 0f) scroll.y = Mathf.Max(0f, scroll.y - y * 900f * Time.unscaledDeltaTime);
        }

        public static float Slider(Rect r, float value, float min, float max, GUIStyle track = null, GUIStyle thumb = null)
        {
            bool focused = Register(r, Kind.Slider);
            float now = track == null ? GUI.HorizontalSlider(r, value, min, max)
                : GUI.HorizontalSlider(r, value, min, max, track, thumb);
            if (focused && sliderMove != 0f && Event.current.type == EventType.Repaint)
            {
                now = Mathf.Clamp(value + sliderMove * (max - min), min, max);
                sliderMove = 0f;
            }
            return now;
        }

        /// <summary>
        /// After GUI.EndScrollView: if the focused control is one of this scroll's (registered from
        /// <paramref name="firstIndex"/> on) and out of its view, the scroll moves to show it.
        /// <paramref name="view"/> — the scroll view's rect as passed to BeginScrollView.
        /// </summary>
        public static void KeepInView(ref Vector2 scroll, Rect view, int firstIndex)
        {
            if (!focusDrawn || layer != activeLayer || focus < firstIndex || focus >= index) return;
            Rect v = ToScreen(view);
            float scale = view.height > 0f ? v.height / view.height : 1f;
            const float margin = 8f;
            if (focusScreen.yMax > v.yMax - margin) scroll.y += (focusScreen.yMax - v.yMax + margin) / scale;
            else if (focusScreen.yMin < v.yMin + margin) scroll.y = Mathf.Max(0f, scroll.y - (v.yMin + margin - focusScreen.yMin) / scale);
        }
    }
}
