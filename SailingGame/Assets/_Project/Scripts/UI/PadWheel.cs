using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.Ship;
using SailingGame.UI.Toolkit;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The pad's wheel (#155, the user 2026-12-14, MECHANICS.md M10.9): L1 held — a ring in the middle of the screen, the
    /// three shots at the top (round top-left, chain top, grape top-right), the sides left and right, the crew's jobs at
    /// the bottom (leaks bottom-left, haul her off the ground in the middle, fire bottom-right); the left stick pointed at one carries it out at once, whatever
    /// L1 does after (#177; it was: on letting L1 go, the stick still held there). One a visit: again only after the stick
    /// has been in the middle or on another. A shot: loaded as 1 / 2 / 3 load it (both sides draw); a side: the aim goes
    /// over to it (GunLaying.PadSide); a job: all hands to it, or back if they are on it (G / F). The shot loaded, the side
    /// aimed at and the job on are marked gold; the one under the stick lit. The battle goes on while it is open; the helm
    /// holds, and after it until the stick is back in the middle.
    /// </summary>
    [DefaultExecutionOrder(-50)]   // before PlayerShipInput reads the left stick
    public class PadWheel : MonoBehaviour
    {
        const float StickPick = 0.5f;          // the stick this far out points at a sector …
        const float StickLeave = 0.35f;        // … until it is back within this (no flicker at the edge)
        const float Settle = 0.08f;            // s on a sector before it is carried out: one only swept over on the way is not
        const float RadiusShare = 0.25f;       // the ring's outer radius, a share of the screen's height (270 px on 1080)
        const float Inner = 0.42f;             // the ring's inner radius, a share of the outer

        enum Slot { None = -1, Round, Chain, Grape, Port, Starboard, Fire, Leaks, Refloat }

        // screen angles, clockwise from the top: (from, to); the shots one piece at the top, the jobs one at the bottom
        // (user 2026-12-14: no gaps inside a group), a gap only between the groups (see Sector)
        static readonly (float from, float to, bool gapFrom, bool gapTo)[] Sectors =
        {
            (300f, 340f, true, false), (340f, 20f, false, false), (20f, 60f, false, true),   // round, chain, grape
            (240f, 300f, true, true), (60f, 120f, true, true),                                // port, starboard
            (120f, 160f, true, false), (200f, 240f, false, true), (160f, 200f, false, false), // fire (bottom-right), leaks (bottom-left), haul her off (bottom)
        };

        static float Centre(int i) => Sectors[i].from + Mathf.Repeat(Sectors[i].to - Sectors[i].from, 360f) * 0.5f;

        static PadWheel instance;
        Slot hover = Slot.None;     // under the stick
        Slot waiting = Slot.None;   // pointed at, not carried out yet …
        float since;                // … since then
        Slot done = Slot.None;      // carried out on this visit of the stick (or where it stood when the wheel opened)
        Texture2D[] masks, lines;

        static float Radius => Mathf.Round(Screen.height * RadiusShare);

        /// <summary>The wheel is open: the left stick is its (the helm holds).</summary>
        public static bool IsOpen { get; private set; }

        /// <summary>The left stick does not steer: the wheel is open, or the stick is not back in the middle after it.</summary>
        public static bool HoldsHelm { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Make()
        {
            if (instance != null || Application.isBatchMode) return;
            var go = new GameObject("Pad Wheel");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<PadWheel>();
            if (Application.isEditor) return;   // the editor paints them: at the first opening, not at every Play
            instance.Pictures();
            _ = HudIcons.RoundShot; _ = HudIcons.ChainShot; _ = HudIcons.Grapeshot; _ = HudIcons.Flame; _ = HudIcons.Hammer; _ = HudIcons.Anchor;
            DialArt.Disc();
        }

        void Update()
        {
            var pad = PadInput.AimPad && FindAnyObjectByType<PlayerShipInput>() != null ? PadInput.Pad : null;
            if (pad == null || SailingGame.CameraControl.ShipCamera.Flying)
            {
                IsOpen = HoldsHelm = false;   // menus, the keyboard, out of battle, free flight
                return;
            }
            Vector2 stick = PadInput.Stick(pad.leftStick, 0.2f);
            var l1 = pad.leftShoulder;
            if (l1.wasPressedThisFrame)
            {
                IsOpen = HoldsHelm = true;
                waiting = Slot.None;
                done = Pick(stick, StickPick);   // the stick was steering: where it stands is not a choice
            }
            if (!IsOpen)
            {
                if (stick == Vector2.zero) HoldsHelm = false;
                return;
            }
            Point(Pick(stick, waiting != Slot.None || done != Slot.None ? StickLeave : StickPick));
            if (!l1.isPressed)
            {
                if (waiting != Slot.None) Apply(waiting);   // a quick one: L1 let go before it settled
                waiting = Slot.None;
                IsOpen = false;
            }
        }

        /// <summary>The stick is at this sector now: carried out once it has settled there, or left for the middle.</summary>
        void Point(Slot at)
        {
            bool can = at != Slot.None && Enabled(at);
            hover = can ? at : Slot.None;
            if (at == Slot.None)
            {
                if (waiting != Slot.None) Apply(waiting);   // a flick
                waiting = done = Slot.None;
            }
            else if (!can || at == done) waiting = Slot.None;
            else if (at != waiting)
            {
                waiting = at;
                since = Time.unscaledTime;
            }
            else if (Time.unscaledTime - since >= Settle)
            {
                Apply(at);
                done = at;
                waiting = Slot.None;
            }
        }

        static Slot Pick(Vector2 stick, float from)
        {
            if (stick.magnitude < from) return Slot.None;
            float a = DialArt.AngleOf(new Vector2(stick.x, -stick.y));   // stick up = screen up
            if (a >= 300f && a < 340f) return Slot.Round;
            if (a >= 340f || a < 20f) return Slot.Chain;
            if (a >= 20f && a < 60f) return Slot.Grape;
            if (a >= 60f && a < 120f) return Slot.Starboard;
            if (a >= 120f && a < 160f) return Slot.Fire;
            if (a >= 160f && a < 200f) return Slot.Refloat;
            if (a >= 200f && a < 240f) return Slot.Leaks;
            return Slot.Port;   // 240…300
        }

        /// <summary>
        /// A crew's job can be picked only when there is work (user 2026-12-14): something to mend, a fire that has taken
        /// hold, no other job under way — or it is the job under way and may be called off. Shots and sides always.
        /// </summary>
        static bool Enabled(Slot s)
        {
            var duty = Job(s);
            if (duty == CrewDuty.Normal) return true;
            var player = FindAnyObjectByType<PlayerShipInput>();
            var crew = player != null ? player.GetComponent<ShipCrewOrders>() : null;
            if (crew == null) return false;
            return crew.Duty == duty ? crew.CanCancel : crew.CanStart(duty);
        }

        static CrewDuty Job(Slot s) => s switch
        {
            Slot.Fire => CrewDuty.Fire, Slot.Leaks => CrewDuty.Leaks, Slot.Refloat => CrewDuty.Refloat, _ => CrewDuty.Normal,
        };

        static void Apply(Slot s)
        {
            if (s == Slot.None || !Enabled(s)) return;
            if (s == Slot.Port || s == Slot.Starboard)
            {
                GunLaying.PadSide(s == Slot.Port ? Broadside.Port : Broadside.Starboard);
                return;
            }
            var player = FindAnyObjectByType<PlayerShipInput>();
            if (player == null) return;
            if (Job(s) != CrewDuty.Normal)
            {
                var crew = player.GetComponent<ShipCrewOrders>();
                if (crew != null) crew.Toggle(Job(s));
            }
            else player.PickAmmo((int)s);
        }

        static CrewDuty Duty()
        {
            var player = FindAnyObjectByType<PlayerShipInput>();
            var crew = player != null ? player.GetComponent<ShipCrewOrders>() : null;
            return crew != null ? crew.Duty : CrewDuty.Normal;
        }

        static int LoadedAmmo()
        {
            var player = FindAnyObjectByType<PlayerShipInput>();
            var guns = player != null ? player.GetComponent<ShipCannons>() : null;
            return guns != null ? guns.SelectedAmmoIndex : -1;
        }

        // ------------------------------------------------------------------ drawing

        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => IsOpen, DrawGui);

        void DrawGui()   // OnGUI, only while there is something to draw (#250)
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.PadWheel");   // #250: IMGUI is drawn inside the render pipeline
            if (!IsOpen) return;
            GUI.depth = -150;
            if (Event.current.type != EventType.Repaint) return;
            Pictures();
            var c = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            var box = new Rect(c.x - Radius, c.y - Radius, 2f * Radius, 2f * Radius);
            var old = GUI.color;
            int ammo = LoadedAmmo();
            var side = GunLaying.FireSide;
            var duty = Duty();
            for (int i = 0; i < Sectors.Length; i++)
            {
                var slot = (Slot)i;
                bool chosen = Chosen(i, ammo, side, duty);
                GUI.color = slot == hover ? new Color(0.42f, 0.45f, 0.52f, 0.92f) : new Color(0.06f, 0.07f, 0.09f, 0.72f);
                GUI.DrawTexture(box, masks[i]);
                if (chosen)
                {
                    GUI.color = new Color(1f, 0.8f, 0.35f, 1f);
                    GUI.DrawTexture(box, lines[i]);
                }
            }
            for (int i = 0; i < Sectors.Length; i++)   // the labels over all the sectors (a lit one drawn later hid its neighbour's)
                Label(c, i, Chosen(i, ammo, side, duty), (Slot)i == hover);
            // the stick's direction: a dot inside the ring
            var pad = PadInput.Pad;
            if (pad != null)
            {
                Vector2 s = PadInput.Stick(pad.leftStick, 0.2f);
                var p = c + new Vector2(s.x, -s.y) * Radius * Inner * 0.8f;
                float d = 7f * Scale;
                GUI.color = new Color(1f, 1f, 1f, 0.85f);
                GUI.DrawTexture(new Rect(p.x - d, p.y - d, 2f * d, 2f * d), DialArt.Disc());
            }
            GUI.color = old;
        }

        static bool Chosen(int i, int ammo, Broadside side, CrewDuty duty) => (Slot)i switch
        {
            Slot.Port => side == Broadside.Port,
            Slot.Starboard => side == Broadside.Starboard,
            Slot.Fire => duty == CrewDuty.Fire,
            Slot.Leaks => duty == CrewDuty.Leaks,
            Slot.Refloat => duty == CrewDuty.Refloat,
            _ => i == ammo,
        };

        /// <summary>The labels' and icons' size against the ring drawn at 175 px (the first one).</summary>
        static float Scale => Radius / 175f;

        GUIStyle labelStyle;

        void Label(Vector2 c, int i, bool chosen, bool lit)
        {
            if (labelStyle == null)
                labelStyle = new GUIStyle(UiKitGui.Label(UiTextRole.Caption)) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, wordWrap = true };
            float k = Scale;
            labelStyle.fontSize = Mathf.RoundToInt(15f * k);
            var slot = (Slot)i;
            bool on = Enabled(slot);
            labelStyle.normal.textColor = chosen ? new Color(1f, 0.82f, 0.38f) : !on ? new Color(0.6f, 0.6f, 0.6f, 0.45f)
                                        : lit ? Color.white : new Color(0.82f, 0.82f, 0.8f);
            Vector2 at = c + DialArt.Dir(Centre(i)) * Radius * (Inner + 1f) * 0.5f;
            if (slot == Slot.Port || slot == Slot.Starboard)
            {
                GUI.Label(new Rect(at.x - 50f * k, at.y - 22f * k, 100f * k, 44f * k), slot == Slot.Port ? "◀ Лівий\nборт" : "Правий ▶\nборт", labelStyle);
                return;
            }
            var icon = slot switch
            {
                Slot.Round => HudIcons.RoundShot, Slot.Chain => HudIcons.ChainShot, Slot.Grape => HudIcons.Grapeshot,
                Slot.Fire => HudIcons.Flame, Slot.Refloat => HudIcons.Anchor, _ => HudIcons.Hammer,
            };
            string name = slot switch
            {
                Slot.Round => "Ядра", Slot.Chain => "Книпелі", Slot.Grape => "Картеч", Slot.Fire => "Пожежа", Slot.Refloat => "З мілини", _ => "Ремонт",
            };
            float h = 30f * k, w = icon != null ? h * icon.width / (float)icon.height : h;
            GUI.color = on ? Color.white : UiTheme.DisabledText;
            if (icon != null) GUI.DrawTexture(new Rect(at.x - w / 2f, at.y - h / 2f - 8f * k, w, h), icon);
            GUI.color = Color.white;
            GUI.Label(new Rect(at.x - 50f * k, at.y + 8f * k, 100f * k, 20f * k), name, labelStyle);
        }

        /// <summary>The sectors' pictures (white, tinted when drawn): each one's fill, and its chosen mark along the outer
        /// edge. A build carries them ready (DialArt; painted at the first opening they stopped the game, #177).</summary>
        void Pictures()
        {
            if (masks != null) return;
            masks = new Texture2D[Sectors.Length];
            lines = new Texture2D[Sectors.Length];
            for (int i = 0; i < Sectors.Length; i++)
            {
                var (from, to, gf, gt) = Sectors[i];
                masks[i] = DialArt.WheelSector(from, to, gf, gt, Inner, 1f);
                lines[i] = DialArt.WheelSector(from, to, gf, gt, 0.92f, 1f);
            }
        }

        /// <summary>Asks for every picture the wheel draws (DialArtBaker, before a build).</summary>
        public static void AskPictures()
        {
            foreach (var (from, to, gf, gt) in Sectors)
            {
                DialArt.WheelSector(from, to, gf, gt, Inner, 1f);
                DialArt.WheelSector(from, to, gf, gt, 0.92f, 1f);
            }
            DialArt.Disc();
        }
    }
}
