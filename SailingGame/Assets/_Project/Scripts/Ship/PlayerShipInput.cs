using SailingGame.Combat;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.Ship
{
    /// <summary>
    /// The player's keyboard as orders to <see cref="ShipHelmControl"/> (the mouse aims through <see cref="ShipAiming"/>).
    /// W / S — sail order in 2% steps at the crew's pace. A / D — move the helm; it stays where it was left.
    /// Q / E — fire the port / starboard broadside. 1 / 2 / 3 — load round shot / chain shot / grapeshot
    /// (Shift + 1/2/3 — draw the charge already in the guns and load that kind at once: a whole reload)
    /// (after the next broadside if the guns are loaded). , / . — turn the WIND by 15 degrees (test).
    /// G — all hands to the leaks and pumps (again: back to normal duties).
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
        GUIStyle style, bannerStyle;
        float steerInput;   // the helm as moved with A / D, -1..1: stays where it was left
        float detentLeft;   // seconds the helm still holds at the centre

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
            if (keyboard == null || SailingGame.UI.WeatherOverlay.Typing) return;   // digits typed into the seed are not ammo keys
            if (SailingGame.UI.ShipSelectWindow.IsOpen) return;   // the new battle window: its seed field takes digits, Enter starts the battle
            if (SailingGame.CameraControl.ShipCamera.Flying) return;   // free flight: W A S D Q E fly the camera (M10.4)
            UpdateHelm(keyboard);
            helm.HelmOrder = Mathf.Abs(steerInput) <= helmDeadZone ? 0f : steerInput;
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

        void UpdateHelm(Keyboard keyboard)
        {
            int dir = (keyboard.dKey.isPressed ? 1 : 0) - (keyboard.aKey.isPressed ? 1 : 0);
            if (dir == 0) { detentLeft = 0f; return; }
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

        /// <summary>W / S step the sail order (2%) at the crew's pace, so the sails follow the keys closely.</summary>
        /// <summary>W sets the next tier of sails on every mast still standing, S takes the highest tier set in.</summary>
        void UpdateSails(Keyboard keyboard)
        {
            if (sails == null) return;
            if (keyboard.wKey.wasPressedThisFrame) sails.SetTier(sails.Tier + 1);
            if (keyboard.sKey.wasPressedThisFrame) sails.SetTier(sails.Tier - 1);
        }

        // ------------------------------------------------------------------ HUD

        static readonly Color HelmBack = new Color(0f, 0f, 0f, 0.45f), HelmGold = new Color(1f, 0.82f, 0.35f, 1f);

        /// <summary>Helm indicator above the shot selector: the centre mark, the helm as ordered (gold), the rudder (white).</summary>
        void DrawHelm()
        {
            if (Event.current.type != EventType.Repaint) return;
            const float w = 188f, h = 10f;
            float x = (Screen.width - w) * 0.5f, y = Screen.height - 26f - 56f - 18f - h;
            var white = Texture2D.whiteTexture;
            var old = GUI.color;
            GUI.color = HelmBack;
            GUI.DrawTexture(new Rect(x, y, w, h), white);
            float c = x + w * 0.5f;
            GUI.color = new Color(1f, 1f, 1f, 0.12f);
            float dz = helmDeadZone * w * 0.5f;
            GUI.DrawTexture(new Rect(c - dz, y, dz * 2f, h), white);
            GUI.color = new Color(1f, 1f, 1f, 0.6f);
            GUI.DrawTexture(new Rect(c - 0.5f, y - 3f, 1f, h + 6f), white);
            // Rudder (where it actually is): a white bar from the centre
            float r = helm.Rudder * w * 0.5f;
            GUI.color = new Color(1f, 1f, 1f, 0.55f);
            GUI.DrawTexture(new Rect(Mathf.Min(c, c + r), y + 3f, Mathf.Abs(r), h - 6f), white);
            // Helm order: a gold marker
            float o = c + helm.HelmOrder * w * 0.5f;
            GUI.color = HelmGold;
            GUI.DrawTexture(new Rect(o - 2f, y - 2f, 4f, h + 4f), white);
            GUI.color = old;
        }

        /// <summary>
        /// Sail gauge left of the shot selector, same style as the helm: the sail ordered with W / S (gold mark) and
        /// the canvas actually out (white, from the bottom), quarter marks.
        /// </summary>
        void DrawSailGauge()
        {
            if (sails == null || Event.current.type != EventType.Repaint) return;
            const float w = 10f, h = 56f, selectorHalf = 94f, gap = 16f;
            float x = Screen.width * 0.5f - selectorHalf - gap - w, y = Screen.height - 26f - h;
            var white = Texture2D.whiteTexture;
            var old = GUI.color;
            GUI.color = HelmBack;
            GUI.DrawTexture(new Rect(x, y, w, h), white);
            GUI.color = new Color(1f, 1f, 1f, 0.55f);
            float out_ = Mathf.Clamp01(sails.Deployed) * h;
            GUI.DrawTexture(new Rect(x + 3f, y + h - out_, w - 6f, out_), white);
            GUI.color = new Color(1f, 1f, 1f, 0.35f);
            for (int k = 1; k < ShipSails.TierCount; k++) GUI.DrawTexture(new Rect(x - 3f, y + h * k / ShipSails.TierCount, 3f, 1f), white);
            float o = y + h - Mathf.Clamp01(sails.Level) * h;
            GUI.color = HelmGold;
            GUI.DrawTexture(new Rect(x - 2f, o - 2f, w + 4f, 4f), white);
            GUI.color = old;
        }

        /// <summary>All hands on one job: a banner above the helm indicator; otherwise a hint while she takes water.</summary>
        void DrawDuty()
        {
            if (crew == null || Event.current.type != EventType.Repaint) return;
            bannerStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            float y = Screen.height - 26f - 56f - 18f - 10f - 30f;
            string text;
            Color color;
            if (crew.Busy)
            {
                text = $"{ShipCrewOrders.DutyText(crew.Duty)}   {Mathf.CeilToInt(crew.JobLeft)} s";
                if (crew.Duty == CrewDuty.Leaks && damage != null)
                {
                    float holesLeft = crew.HolesTime - crew.JobElapsed;
                    if (crew.Pumping) text += $"   (pumping the hold dry: {damage.Flooding * 100f:F0}% water)";
                    else if (holesLeft > 0f) text += $"   (holes plugged in {Mathf.CeilToInt(holesLeft)} s, then the sides, the masts, the pumps)";
                    else if (holesLeft + crew.RudderTime > 0f) text += $"   (mending the rudder: {Mathf.CeilToInt(holesLeft + crew.RudderTime)} s, then the sides, the masts, the pumps)";
                    else if (holesLeft + crew.RudderTime + crew.ZonesTime > 0f) text += $"   (shoring up the sides: {Mathf.CeilToInt(holesLeft + crew.RudderTime + crew.ZonesTime)} s, then the masts, the pumps)";
                    else if (damage.RaisingMast || damage.FallenMasts > 0)
                        text += $"   (hauling up the masts: {damage.FallenMasts + (damage.RaisingMast ? 1 : 0)} to go, then the pumps)";
                    else text += "   (fishing the masts, then the pumps)";
                }
                color = new Color(1f, 0.78f, 0.35f, 0.75f + 0.25f * Mathf.Sin(Time.time * 4f));
            }
            else if (damage != null && (damage.LeakingHoles > 0 || damage.Flooding > 0.05f))
            {
                if (damage.NeedsAllHands)
                {
                    text = $"taking water {damage.Flooding * 100f:F0}% — too many holes for the carpenters: order repairs";
                    color = new Color(1f, 0.6f, 0.45f, 0.8f + 0.2f * Mathf.Sin(Time.time * 5f));
                }
                else
                {
                    text = $"taking water {damage.Flooding * 100f:F0}%" + (damage.UnderwaterHoles > 0 ? " — carpenters at the holes" : "");
                    color = new Color(0.75f, 0.88f, 1f, 0.85f);
                }
            }
            else return;
            var r = new Rect(0f, y, Screen.width, 24f);
            bannerStyle.normal.textColor = new Color(0f, 0f, 0f, 0.7f * color.a);
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), text, bannerStyle);
            bannerStyle.normal.textColor = color;
            GUI.Label(r, text, bannerStyle);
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

        void OnGUI()
        {
            style ??= new GUIStyle(GUI.skin.label) { fontSize = 18, normal = { textColor = Color.white } };
            float knots = helm.Speed * 1.944f;
            float set = helm.SailSet;
            GUI.Label(new Rect(16, 12, 900, 30),
                $"W / S — sails: {TierName(sails != null ? sails.Tier : 3)} ({set * 100f:F0}% canvas)   " +
                $"speed {knots:F1} kn (target {helm.TargetSpeed * 1.944f:F1})", style);
            var wind = WindSystem.Instance;
            if (wind == null)
            {
                GUI.Label(new Rect(16, 38, 900, 30), "No WindSystem in the scene", style);
                return;
            }
            float rudder = helm.Rudder;
            string rudderText = Mathf.Abs(rudder) < 0.02f ? "centre" :
                $"{Mathf.Abs(rudder) * 100f:F0}% {(rudder > 0f ? "right" : "left")}";
            GUI.Label(new Rect(16, 64, 900, 30), $"A / D — rudder: {rudderText}", style);
            DrawHelm();
            DrawSailGauge();
            DrawDuty();
            if (cannons != null)
                GUI.Label(new Rect(16, 90, 900, 30),
                    $"mouse — aim, left click — fire there;  Q / E — fire:   port {BroadsideText(Broadside.Port)}   starboard {BroadsideText(Broadside.Starboard)}", style);

            Vector3 bow = helm.Bow;
            float signed = wind.SignedTrueWindAngle(bow);
            float twa = Mathf.Abs(signed);
            GUI.Label(new Rect(16, 38, 900, 30),
                $", / . — turn wind   wind {wind.Speed:F1} m/s from {(signed >= 0f ? "starboard" : "port")} {twa:F0}°   " +
                $"{PointOfSail(twa)}   efficiency {helm.polar.Efficiency(twa) * 100f:F0}%", style);
        }
    }
}
