using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.UI.Toolkit;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace SailingGame.Ship
{
    /// <summary>
    /// The player's keyboard as orders to <see cref="ShipHelmControl"/> (the mouse aims through <see cref="ShipAiming"/>).
    /// A / D twice — the helm hard over that way, or amidships first from the other side.
    /// W / S — sail order in 2% steps at the crew's pace. A / D — move the helm; it stays where it was left.
    /// Q / E — fire the port / starboard broadside. 1 / 2 / 3 — load round shot / chain shot / grapeshot
    /// (Shift + 1/2/3 — draw the charge already in the guns and load that kind at once: a whole reload)
    /// (after the next broadside if the guns are loaded). , / . — turn the WIND by 15 degrees (test).
    /// G — all hands to the leaks and pumps (again: back to normal duties).
    /// H — aground: all hands to haul her off (M16.7).
    /// T — TEST: a fire on your deck; Shift+T — on the enemy the camera is locked on; Ctrl+T — put out every fire.
    /// R — repair every ship (the others go back to where they started). Draws the player's HUD.
    /// </summary>
    [RequireComponent(typeof(ShipHelmControl))]
    public class PlayerShipInput : MonoBehaviour
    {
        [Tooltip(", / . turn the wind by this many degrees")]
        public float windStep = 15f;
        [Tooltip("A / D move the helm and it stays where it was left: seconds of holding a key from centre to hard over")]
        public float helmTime = 1.6f;
        [Tooltip("Passing through the centre the helm stops there this long (easy to put it back amidships)")]
        public float helmDetent = 0.35f;
        [Tooltip("Helm this close to the centre counts as amidships")]
        [Range(0f, 0.2f)] public float helmDeadZone = 0.05f;

        ShipHelmControl helm;
        ShipSails sails;
        ShipCannons cannons;
        ShipDamage damage;
        ShipCrewOrders crew;
        HudShape gauges;   // #293: the helm and the sail gauge, a mesh of UI Toolkit
        Label bannerLabel, wayLabel, yardsLabel;
        float noAsternUntil;           // X did nothing: said so till then
        int wayShown = int.MinValue;   // m/s × 10
        float steerInput;   // the helm as moved with A / D, -1..1: stays where it was left
        const float PadHelmDead = 0.25f;   // the left stick moves the helm past this (#155)
        const float PadAmmoSettle = 0.5f;  // s with no D-pad ← / → before the guns draw their charge for the shot chosen
        float ammoRedrawAt;                // when the pad's chosen shot goes in (0: nothing waits)
        /// <summary>R2 fires the broadside here, where the DualSense's trigger gives way (PadHaptics' weapon end zone, 7 of 0..9).</summary>
        public const float R2Fire = 0.7f;
        float r2Was;
        float detentLeft;   // seconds the helm still holds at the centre
        const float DoubleTap = 0.3f;   // s between two presses of A / D that make a double (#386)
        float tapAt = -9f, tapDir, tapFrom;   // the last press: when (real clock), which way, the helm before it
        bool tapHeld;                   // the double's key still down: it moves the helm no more

        void Awake()
        {
            helm = GetComponent<ShipHelmControl>();
            sails = GetComponent<ShipSails>();
            cannons = GetComponent<ShipCannons>();
            damage = GetComponent<ShipDamage>();
            crew = GetComponent<ShipCrewOrders>();
            // The repair / fire buttons belong to the player's ship only (AI copies lose this component)
            if (crew != null && GetComponent<SailingGame.UI.CrewOrdersHud>() == null) gameObject.AddComponent<SailingGame.UI.CrewOrdersHud>();
        }

        void Update()
        {
            var keyboard = Keyboard.current;
            if (SailingGame.UI.WeatherOverlay.Typing) return;   // digits typed into the seed are not ammo keys
            if (SailingGame.UI.ShipSelectWindow.IsOpen) return;   // the new battle window: its seed field takes digits, Enter starts the battle
            if (SailingGame.CameraControl.ShipCamera.Flying) return;   // free flight: W A S D Q E fly the camera (M10.4)
            // the pad (#155, M10.9), unless a window has it (the menu's D-pad and ✕ are its own)
            var pad = PadInput.Pad;
            if (pad != null && SailingGame.UI.PadNav.Active) pad = null;
            UpdateHelm(keyboard, pad);
            helm.HelmOrder = Mathf.Abs(steerInput) <= helmDeadZone ? 0f : steerInput;
            UpdatePad(pad);
            if (keyboard == null) return;
            UpdateSails(keyboard);

            var wind = WindSystem.Instance;
            if (wind != null)
            {
                if (keyboard.commaKey.wasPressedThisFrame) wind.baseDirection = Mathf.Repeat(wind.baseDirection - windStep, 360f);
                if (keyboard.periodKey.wasPressedThisFrame) wind.baseDirection = Mathf.Repeat(wind.baseDirection + windStep, 360f);
            }
            bool held = SailingGame.AI.BattleManager.PlayerFireHeld   // the first seconds of a battle (MECHANICS.md M11.5)
                        || SailingGame.UI.ActivePause.On;                // no broadsides in the active pause (M11.6)
            if (keyboard.qKey.wasPressedThisFrame && !held) helm.Fire(Broadside.Port, true);
            if (keyboard.eKey.wasPressedThisFrame && !held) helm.Fire(Broadside.Starboard, true);
            bool pick = false;
            if (keyboard.digit1Key.wasPressedThisFrame) { helm.SelectAmmo(AmmoKind.Round); pick = true; }
            if (keyboard.digit2Key.wasPressedThisFrame) { helm.SelectAmmo(AmmoKind.Chain); pick = true; }
            if (keyboard.digit3Key.wasPressedThisFrame) { helm.SelectAmmo(AmmoKind.Grape); pick = true; }
            // A side loaded with another kind draws its charge and loads this one now (a whole reload)
            if (pick) { helm.Redraw(Broadside.Port); helm.Redraw(Broadside.Starboard); }
            // G / F: start the job, or call it off (only after ShipCrewOrders.cancelAfter seconds)
            if (keyboard.gKey.wasPressedThisFrame && crew != null) crew.Toggle(CrewDuty.Leaks);
            if (keyboard.fKey.wasPressedThisFrame && crew != null) crew.Toggle(CrewDuty.Fire);
            if (keyboard.hKey.wasPressedThisFrame && crew != null) crew.Toggle(CrewDuty.Refloat);   // only aground (M16.7)
            if (keyboard.rKey.wasPressedThisFrame) ShipDamage.RepairAll(damage);
            if (keyboard.tKey.wasPressedThisFrame) TestFire(keyboard);
        }

        /// <summary>
        /// A / D move the helm while held (the longer, the harder over) and it stays there when let go.
        /// On the way back it stops at the centre for a moment, so putting it amidships is easy; holding on goes past.
        /// </summary>
        void TestFire(Keyboard keyboard)
        {
            if (keyboard.ctrlKey.isPressed)
            {
                foreach (var f in FindObjectsByType<ShipFire>(FindObjectsSortMode.None)) f.ExtinguishAll();
                return;
            }
            ShipFire fire = GetComponent<ShipFire>();
            if (keyboard.shiftKey.isPressed)
            {
                var selector = GetComponent<TargetSelector>();
                var target = selector != null ? selector.Current : null;
                fire = target != null ? target.GetComponentInParent<ShipFire>() : null;
            }
            if (fire != null) fire.IgniteRandomOnDeck();
        }

        /// <summary>The helm order moves on the real clock in the active pause (an order given there, M11.6).</summary>
        static float HelmDt => SailingGame.UI.ActivePause.On ? Time.unscaledDeltaTime : Time.deltaTime;

        /// <summary>A / D twice (#386): from the other side amidships, else hard over that way.</summary>
        bool DoubleTapped(Keyboard keyboard)
        {
            bool right = keyboard.dKey.wasPressedThisFrame, left = keyboard.aKey.wasPressedThisFrame;
            if (right == left) return false;
            float way = right ? 1f : -1f;
            if (way != tapDir || Time.unscaledTime - tapAt > DoubleTap)
            {
                tapAt = Time.unscaledTime; tapDir = way; tapFrom = steerInput;
                tapHeld = false;
                return false;
            }
            tapAt = -9f;   // a third press starts anew
            steerInput = tapFrom * way < -helmDeadZone ? 0f : way;
            detentLeft = 0f;
            tapHeld = true;
            return true;
        }

        void UpdateHelm(Keyboard keyboard, Gamepad pad)
        {
            float dir = keyboard == null ? 0f : (keyboard.dKey.isPressed ? 1 : 0) - (keyboard.aKey.isPressed ? 1 : 0);
            if (keyboard != null && DoubleTapped(keyboard)) return;
            if (dir == 0f) tapHeld = false;
            if (tapHeld) dir = 0f;
            if (pad != null && !SailingGame.UI.PadWheel.HoldsHelm)   // the wheel open: the left stick is its, the helm holds
            {
                if (PadInput.Down(pad.leftStickButton)) { steerInput = 0f; detentLeft = 0f; }   // L3: amidships
                // the left stick across: as A / D, the farther over the faster the helm moves (it stays when let go)
                float x = pad.leftStick.ReadValue().x;
                if (Mathf.Abs(x) > PadHelmDead && dir == 0f) dir = Mathf.Sign(x) * Mathf.InverseLerp(PadHelmDead, 0.95f, Mathf.Abs(x));
            }
            if (dir == 0f) { detentLeft = 0f; return; }
            if (Mathf.Abs(steerInput) <= helmDeadZone && detentLeft > 0f)
            {
                detentLeft -= HelmDt;   // held at the centre
                return;
            }
            float next = Mathf.Clamp(steerInput + dir * HelmDt / Mathf.Max(helmTime, 0.05f), -1f, 1f);
            // Crossing the centre from one side: stop there
            if (steerInput * dir < 0f && Mathf.Abs(steerInput) > helmDeadZone && (next * steerInput <= 0f || Mathf.Abs(next) <= helmDeadZone))
            {
                steerInput = 0f;
                detentLeft = helmDetent;
                return;
            }
            steerInput = next;
        }

        /// <summary>
        /// The pad's battle buttons (#155, M10.9): D-pad ↑ / ↓ — sails; ← / → — the shot, round the three kinds: chosen at
        /// once, the charge drawn (a whole reload, as 1 / 2 / 3) only when no ← / → came for <see cref="PadAmmoSettle"/> s,
        /// so stepping through to grape draws once. L1 is the wheel (PadWheel: shots, sides, all hands to the leaks or the
        /// fire), R1 one gun (GunLaying), R2 the aimed side's broadside; □ and △ are free (user 2026-12-14).
        /// </summary>
        /// <summary>The pad's wheel (#155): a shot picked — loaded as 1 / 2 / 3 load it (both sides draw).</summary>
        public void PickAmmo(int index)
        {
            if (helm == null || index < 0 || index > 2) return;
            helm.SelectAmmo((AmmoKind)index);
            ammoRedrawAt = 0f;
            helm.Redraw(Broadside.Port);
            helm.Redraw(Broadside.Starboard);
        }

        void UpdatePad(Gamepad pad)
        {
            if (ammoRedrawAt > 0f && Time.unscaledTime >= ammoRedrawAt)
            {
                ammoRedrawAt = 0f;
                helm.Redraw(Broadside.Port);
                helm.Redraw(Broadside.Starboard);
            }
            if (pad == null) return;
            if (sails != null && !PadInput.LookHeld)   // L2 held: D-pad up / down is the aim's height (GunLaying)
            {
                if (PadInput.Down(pad.dpad.up)) sails.SetTier(sails.Tier + 1);
                if (PadInput.Down(pad.dpad.down)) sails.SetTier(sails.Tier - 1);
            }
            int step = PadInput.Down(pad.dpad.right) ? 1 : PadInput.Down(pad.dpad.left) ? -1 : 0;
            if (step != 0 && cannons != null)
            {
                const int Kinds = 3;   // round, chain, grape
                int next = ((cannons.SelectedAmmoIndex + step) % Kinds + Kinds) % Kinds;
                helm.SelectAmmo((AmmoKind)next);
                ammoRedrawAt = Time.unscaledTime + PadAmmoSettle;
            }
            // L1 — the wheel (shots, sides, the crew's jobs: PadWheel); R1 — one gun (GunLaying); R2 — the broadside of the
            // side the aim is on (as Q / E there; no aim point — nothing; user 2026-12-14)
            bool held = SailingGame.AI.BattleManager.PlayerFireHeld || SailingGame.UI.ActivePause.On;   // M11.5, M11.6
            var aimSide = SailingGame.Combat.GunLaying.FireSide;
            float r2 = pad.rightTrigger.ReadValue();
            if (r2 >= R2Fire && r2Was < R2Fire && !held && aimSide != Broadside.Other) helm.Fire(aimSide, true);
            r2Was = r2;
        }

        /// <summary>W / S step the sail order (2%) at the crew's pace, so the sails follow the keys closely.</summary>
        /// <summary>W sets the next tier of sails on every mast still standing, S takes the highest tier set in.</summary>
        void UpdateSails(Keyboard keyboard)
        {
            if (sails == null) return;
            if (keyboard.wKey.wasPressedThisFrame) sails.SetTier(sails.Tier + 1);
            if (keyboard.sKey.wasPressedThisFrame) sails.SetTier(sails.Tier - 1);
            if (keyboard.xKey.wasPressedThisFrame && !helm.ToggleYardsAback()) noAsternUntil = Time.unscaledTime + 2f;
        }

        // ------------------------------------------------------------------ HUD

        static readonly Color HelmBack = new Color(0f, 0f, 0f, 0.45f), HelmGold = new Color(1f, 0.82f, 0.35f, 1f);

        /// <summary>Helm indicator above the shot selector: the centre mark, the helm as ordered (gold), the rudder (white).</summary>
        void DrawHelm()
        {
            const float w = 188f, h = 10f;
            float x = (Screen.width - w) * 0.5f, y = Screen.height - 26f - 56f - 18f - h;
            gauges.Fill(new Rect(x, y, w, h), HelmBack);
            float c = x + w * 0.5f;
            float dz = helmDeadZone * w * 0.5f;
            gauges.Fill(new Rect(c - dz, y, dz * 2f, h), new Color(1f, 1f, 1f, 0.12f));
            gauges.Fill(new Rect(c - 0.5f, y - 3f, 1f, h + 6f), new Color(1f, 1f, 1f, 0.6f));
            // Rudder (where it actually is): a white bar from the centre
            float r = helm.Rudder * w * 0.5f;
            gauges.Fill(new Rect(Mathf.Min(c, c + r), y + 3f, Mathf.Abs(r), h - 6f), new Color(1f, 1f, 1f, 0.55f));
            // Helm order: a gold marker
            float o = c + helm.HelmOrder * w * 0.5f;
            gauges.Fill(new Rect(o - 2f, y - 2f, 4f, h + 4f), HelmGold);
        }

        /// <summary>
        /// Sail gauge left of the shot selector, same style as the helm: the sail ordered with W / S (gold mark) and
        /// the canvas actually out (white, from the bottom), quarter marks.
        /// </summary>
        void DrawSailGauge()
        {
            if (sails == null) return;
            const float w = 10f, h = 56f, selectorHalf = 94f, gap = 16f;
            float x = Screen.width * 0.5f - selectorHalf - gap - w, y = Screen.height - 26f - h;
            gauges.Fill(new Rect(x, y, w, h), HelmBack);
            float out_ = Mathf.Clamp01(sails.Deployed) * h;
            gauges.Fill(new Rect(x + 3f, y + h - out_, w - 6f, out_), new Color(1f, 1f, 1f, 0.55f));
            for (int k = 1; k < sails.FullTier; k++) gauges.Fill(new Rect(x - 3f, y + h * k / sails.FullTier, 3f, 1f), new Color(1f, 1f, 1f, 0.35f));
            float o = y + h - Mathf.Clamp01(sails.Level) * h;
            gauges.Fill(new Rect(x - 2f, o - 2f, w + 4f, 4f), HelmGold);
            // Her way (#386): the number changes sign and colour as she goes astern
            int way = Mathf.RoundToInt(helm.Speed * 10f);
            if (way != wayShown)
            {
                wayShown = way;
                wayLabel.text = $"{(way < 0 ? "назад" : "хід")} {Mathf.Abs(way) * 0.1f:0.0}";
                wayLabel.style.color = way < 0 ? new Color(1f, 0.45f, 0.35f) : new Color(1f, 1f, 1f, 0.85f);
            }
            Ui.Place(wayLabel, new Rect(x - 88f, y + h - 20f, 80f, 20f));
            bool refused = !sails.HoldAback && Time.unscaledTime < noAsternUntil;
            yardsLabel.Show(sails.HoldAback || refused);
            if (sails.HoldAback || refused)
            {
                Ui.Set(yardsLabel, refused ? "тут задній хід неможливий" : "реї проти вітру (X)", refused ? new Color(1f, 1f, 1f, 0.85f) : HelmGold);
                Ui.Place(yardsLabel, new Rect(x - 228f, y + h - 40f, 220f, 20f));
            }
        }

        /// <summary>All hands on one job: a banner above the helm indicator; otherwise a hint while she takes water.</summary>
        void DrawDuty()
        {
            bannerLabel.Show(false);
            if (crew == null) return;
            float y = Screen.height - 26f - 56f - 18f - 10f - 30f;
            // The text is made anew only when what it says changes (#250): which: the sentence, left and n: its numbers
            int which, left = 0, n = 0;
            Color color;
            if (crew.Busy)
            {
                left = Mathf.CeilToInt(crew.JobLeft);
                which = 10 * (int)crew.Duty;
                if (crew.Duty == CrewDuty.Leaks && damage != null)
                {
                    float holes = crew.HolesTime - crew.JobElapsed, rudder = holes + crew.RudderTime, sides = rudder + crew.ZonesTime;
                    if (crew.Pumping) { which += 1; n = Percent(damage.Flooding); }
                    else if (holes > 0f) { which += 2; n = Mathf.CeilToInt(holes); }
                    else if (rudder > 0f) { which += 3; n = Mathf.CeilToInt(rudder); }
                    else if (sides > 0f) { which += 4; n = Mathf.CeilToInt(sides); }
                    else if (damage.RaisingMast || damage.FallenMasts > 0) { which += 5; n = damage.FallenMasts + (damage.RaisingMast ? 1 : 0); }
                    else which += 6;
                }
                else if (crew.Duty == CrewDuty.Refloat) which += helm.RefloatTurning ? 8 : 7;
                color = new Color(1f, 0.78f, 0.35f, 0.75f + 0.25f * Mathf.Sin(Time.time * 4f));
            }
            else if (helm.Aground && (damage == null || !damage.NeedsAllHands))
            {
                which = -4;
                color = new Color(1f, 0.78f, 0.35f, 0.9f);
            }
            else if (damage != null && (damage.LeakingHoles > 0 || damage.Flooding > 0.05f))
            {
                n = Percent(damage.Flooding);
                if (damage.NeedsAllHands)
                {
                    which = -1;
                    color = new Color(1f, 0.6f, 0.45f, 0.8f + 0.2f * Mathf.Sin(Time.time * 5f));
                }
                else
                {
                    which = damage.UnderwaterHoles > 0 ? -2 : -3;
                    color = new Color(0.75f, 0.88f, 1f, 0.85f);
                }
            }
            else return;
            if (banner == null || bannerOf != (which, left, n)) { bannerOf = (which, left, n); banner = DutyBanner(which, left, n); }
            bannerLabel.Show(true);
            bannerLabel.Place(new Rect(0f, y, Screen.width, 24f));
            bannerLabel.Set(banner, color);
            bannerLabel.Shadow(1f, new Color(0f, 0f, 0f, 0.7f * color.a));
        }

        string banner;
        (int which, int left, int n) bannerOf;

        static int Percent(float share) => (int)System.Math.Round(share * 100f, System.MidpointRounding.AwayFromZero);

        string DutyBanner(int which, int left, int n)
        {
            if (which == -1) return $"taking water {n}% — too many holes for the carpenters: order repairs";
            if (which == -4) return "aground — order all hands to haul her off (H)";
            if (which < 0) return $"taking water {n}%" + (which == -2 ? " — carpenters at the holes" : "");
            string text = $"{ShipCrewOrders.DutyText((CrewDuty)(which / 10))}   {left} s";
            return text + (which % 10) switch
            {
                1 => $"   (pumping the hold dry: {n}% water)",
                2 => $"   (holes plugged in {n} s, then the sides, the masts, the pumps)",
                3 => $"   (mending the rudder: {n} s, then the sides, the masts, the pumps)",
                4 => $"   (shoring up the sides: {n} s, then the masts, the pumps)",
                5 => $"   (hauling up the masts: {n} to go, then the pumps)",
                6 => "   (fishing the masts, then the pumps)",
                7 => "   (off to deep water, then her side to the shore)",
                8 => "   (turning her side to the shore)",
                _ => "",
            };
        }

        string BroadsideText(Broadside side)
        {
            int whole = cannons.AliveCount(side), guns = cannons.MannedCount(side);
            if (whole == 0) return cannons.GunCount(side) == 0 ? "no guns" : "all guns wrecked";
            if (guns == 0) return "no men for the guns";
            if (cannons.FirableCount(side) == 0) return $"({guns}) PORTS UNDER WATER";
            string n = guns < whole ? $"{guns}/{whole} manned" : $"{guns}";
            float left = cannons.ReloadRemaining(side);
            return left > 0f ? $"({n}) reloading {left:F1} s" : $"({n}) READY";
        }

        static string PointOfSail(float twa) =>
            twa < 45f ? "IN IRONS (no-go)" :
            twa < 67f ? "close-hauled" :
            twa < 105f ? "beam reach" :
            twa < 160f ? "broad reach" : "running";

        static string TierName(int tier) => tier switch
        {
            0 => "none",
            1 => "upper",
            2 => "upper + middle",
            _ => "all (upper + middle + lower)",
        };

        void OnEnable() => HudRoot.Late(TickHud);

        void OnDisable()
        {
            HudRoot.Unlate(TickHud);
            if (gauges != null) { gauges.Show(false); bannerLabel.Show(false); wayLabel.Show(false); yardsLabel.Show(false); }
        }

        void OnDestroy() { gauges?.RemoveFromHierarchy(); bannerLabel?.RemoveFromHierarchy(); wayLabel?.RemoveFromHierarchy(); yardsLabel?.RemoveFromHierarchy(); }

        void TickHud()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("HUD.PlayerShipInput");
            // (2026-12-11, the user: «з лівого верхнього кута прибрати всі написи білим — вони все псують») the white
            // help lines (sails, speed, wind, rudder, keys) are gone; the helm, the sail gauge and the duty stay
            if (gauges == null)
            {
                var layer = HudRoot.Layer(HudLayer.Bottom);
                if (layer == null) return;
                gauges = new HudShape(layer, "Helm and sails");
                bannerLabel = Ui.Text(layer, 16, true, TextAnchor.MiddleCenter);
                wayLabel = Ui.Text(layer, 14, true, TextAnchor.MiddleRight);
                yardsLabel = Ui.Text(layer, 14, true, TextAnchor.MiddleRight);
            }
            bool shown = WindSystem.Instance != null;
            gauges.Show(shown);
            wayLabel.Show(shown && sails != null);
            if (!shown || sails == null) yardsLabel.Show(false);
            if (!shown) { bannerLabel.Show(false); return; }
            gauges.Clear();
            DrawHelm();
            DrawSailGauge();
            gauges.Done();
            DrawDuty();
        }
    }
}
