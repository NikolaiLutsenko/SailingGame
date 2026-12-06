using SailingGame.Combat;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.Ship
{
    /// <summary>
    /// TEMPORARY test drive (stage 1): the speed comes from the wind, the polar diagram and the sail level.
    /// W / S — sails (ShipSails). A / D — rudder (hold; it returns to centre when released).
    /// Q / E — fire the port / starboard broadside (ShipCannons). , / . — turn the WIND by 15 degrees.
    /// 1 / 2 / 3 — load round shot / chain shot / grapeshot (after the next broadside if the guns are loaded).
    /// R — repair every ship (the target goes back to its anchorage).
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(ShipHull))]
    public class ShipTestPropulsion : MonoBehaviour, IShipSteering
    {
        public float Rudder => rudder;

        public SailPolar polar;
        [Tooltip("Maximum push, m/s^2")]
        public float maxAcceleration = 0.9f;
        [Tooltip(", / . turn the wind by this many degrees")]
        public float windStep = 15f;

        [Header("Rudder")]
        [Tooltip("Turning radius with full rudder, m (~1.5 hull lengths)")]
        public float turnRadius = 60f;
        [Tooltip("Turn rate limit, degrees per second")]
        public float maxTurnRate = 12f;
        [Tooltip("The rudder acts as if the ship moved at least this fast, m/s. Real ships cannot steer without speed; " +
                 "a small minimum keeps the ship from getting stuck head to wind")]
        public float minSteerSpeed = 3f;
        [Tooltip("Seconds to move the rudder from centre to hard over")]
        public float rudderTime = 1.5f;
        [Tooltip("A / D move the helm and it stays where it was left: seconds of holding a key from centre to hard over")]
        public float helmTime = 1.6f;
        [Tooltip("Passing through the centre the helm stops there this long (easy to put it back amidships)")]
        public float helmDetent = 0.35f;
        [Tooltip("Helm this close to the centre counts as amidships")]
        [Range(0f, 0.2f)] public float helmDeadZone = 0.05f;
        [Tooltip("How strongly the keel resists sideways drift, 1/s")]
        public float lateralDrag = 1.5f;

        Rigidbody rb;
        ShipHull hull;
        ShipSails sails;
        ShipCannons cannons;
        ShipDamage damage;
        GUIStyle style;
        float targetSpeed;
        float rudder;   // -1 = hard to port (left), +1 = hard to starboard (right)
        float steerInput;   // the helm as ordered, -1..1: stays where it was left
        float detentLeft;   // seconds the helm still holds at the centre

        void Awake()
        {
            rb = GetComponent<Rigidbody>();
            hull = GetComponent<ShipHull>();
            sails = GetComponent<ShipSails>();
            cannons = GetComponent<ShipCannons>();
            damage = GetComponent<ShipDamage>();
            if (polar == null) polar = SailPolar.CreateDefault();
        }

        void Update()
        {
            var keyboard = Keyboard.current;
            if (keyboard == null) return;
            UpdateHelm(keyboard);
            var wind = WindSystem.Instance;
            if (wind != null)
            {
                if (keyboard.commaKey.wasPressedThisFrame) wind.baseDirection = Mathf.Repeat(wind.baseDirection - windStep, 360f);
                if (keyboard.periodKey.wasPressedThisFrame) wind.baseDirection = Mathf.Repeat(wind.baseDirection + windStep, 360f);
            }
            if (cannons != null)
            {
                if (keyboard.qKey.wasPressedThisFrame) cannons.Fire(Broadside.Port);
                if (keyboard.eKey.wasPressedThisFrame) cannons.Fire(Broadside.Starboard);
                if (keyboard.digit1Key.wasPressedThisFrame) cannons.SelectAmmo((int)AmmoKind.Round);
                if (keyboard.digit2Key.wasPressedThisFrame) cannons.SelectAmmo((int)AmmoKind.Chain);
                if (keyboard.digit3Key.wasPressedThisFrame) cannons.SelectAmmo((int)AmmoKind.Grape);
            }
            if (keyboard.rKey.wasPressedThisFrame) ShipDamage.RepairAll(GetComponent<ShipDamage>());
        }

        /// <summary>
        /// A / D move the helm while held (the longer, the harder over) and it stays there when let go.
        /// On the way back it stops at the centre for a moment, so putting it amidships is easy; holding on goes past.
        /// </summary>
        void UpdateHelm(Keyboard keyboard)
        {
            int dir = (keyboard.dKey.isPressed ? 1 : 0) - (keyboard.aKey.isPressed ? 1 : 0);
            if (dir == 0) { detentLeft = 0f; return; }
            if (Mathf.Abs(steerInput) <= helmDeadZone && detentLeft > 0f)
            {
                detentLeft -= Time.deltaTime;   // held at the centre
                return;
            }
            float next = Mathf.Clamp(steerInput + dir * Time.deltaTime / Mathf.Max(helmTime, 0.05f), -1f, 1f);
            // Crossing the centre from one side: stop there
            if (steerInput * dir < 0f && Mathf.Abs(steerInput) > helmDeadZone && (next * steerInput <= 0f || Mathf.Abs(next) <= helmDeadZone))
            {
                steerInput = 0f;
                detentLeft = helmDetent;
                return;
            }
            steerInput = next;
        }

        /// <summary>Helm order -1..1 with the dead zone at the centre.</summary>
        float HelmOrder => Mathf.Abs(steerInput) <= helmDeadZone ? 0f : steerInput;

        /// <summary>Set sail, 0..1 (no ShipSails component = full sail).</summary>
        float SailLevel => sails != null ? sails.Deployed : 1f;

        Vector3 Bow
        {
            get
            {
                Vector3 bow = transform.forward * hull.bowSign;
                bow.y = 0f;
                return bow.sqrMagnitude > 1e-4f ? bow.normalized : Vector3.forward;
            }
        }

        void FixedUpdate()
        {
            var wind = WindSystem.Instance;
            Vector3 bow = Bow;
            float speed = Vector3.Dot(rb.linearVelocity, bow);
            targetSpeed = wind != null ? polar.TargetSpeed(wind.TrueWindAngle(bow), wind.Speed) * SailLevel * (damage != null ? damage.SailPower : 1f) : 0f;

            // --- Keel: kills sideways drift, so after a turn the ship goes where the bow points
            Vector3 side = Vector3.Cross(Vector3.up, bow);
            float sideSpeed = Vector3.Dot(rb.linearVelocity, side);
            rb.AddForce(-side * (sideSpeed * lateralDrag), ForceMode.Acceleration);

            // --- Rudder: moves gradually; the turn rate grows with the speed through the water
            float rudderStep = Time.fixedDeltaTime / Mathf.Max(rudderTime, 0.05f);
            rudder = Mathf.MoveTowards(rudder, HelmOrder, rudderStep);
            // Constant turning radius: turn rate = speed / radius (faster ship turns faster, same circle)
            float steerSpeed = Mathf.Max(Mathf.Abs(speed), minSteerSpeed);
            float turnRate = Mathf.Min(steerSpeed / Mathf.Max(turnRadius, 1f), maxTurnRate * Mathf.Deg2Rad);
            // Only a ship clearly going astern steers reversed (stopped head to wind it still answers the helm, slowly)
            float desiredYawRate = rudder * turnRate * (speed < -0.5f ? -1f : 1f);
            float yawRate = rb.angularVelocity.y;
            // Feed-forward the water's resistance to turning (angular damping), so the ship really reaches the asked rate
            float yawAccel = Mathf.Clamp((desiredYawRate - yawRate) * 1.5f + desiredYawRate * rb.angularDamping, -0.08f, 0.08f);
            rb.AddTorque(Vector3.up * yawAccel, ForceMode.Acceleration);

            if (targetSpeed <= 0f) return;
            // Thrust = water drag at the target speed (so the ship can actually reach it)
            // + a limited extra push toward the target (a heavy ship gains speed slowly)
            float hold = targetSpeed * rb.linearDamping;
            float extra = Mathf.Clamp((targetSpeed - speed) * 0.5f, -maxAcceleration, maxAcceleration);
            float accel = Mathf.Max(0f, hold + extra);
            rb.AddForce(bow * accel, ForceMode.Acceleration);
        }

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
            float r = rudder * w * 0.5f;
            GUI.color = new Color(1f, 1f, 1f, 0.55f);
            GUI.DrawTexture(new Rect(Mathf.Min(c, c + r), y + 3f, Mathf.Abs(r), h - 6f), white);
            // Helm order: a gold marker
            float o = c + HelmOrder * w * 0.5f;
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
            for (int k = 1; k < 4; k++) GUI.DrawTexture(new Rect(x - 3f, y + h * k / 4f, 3f, 1f), white);
            float o = y + h - Mathf.Clamp01(sails.Level) * h;
            GUI.color = HelmGold;
            GUI.DrawTexture(new Rect(x - 2f, o - 2f, w + 4f, 4f), white);
            GUI.color = old;
        }

        string BroadsideText(Broadside side)
        {
            int guns = cannons.AliveCount(side);
            if (guns == 0) return cannons.GunCount(side) == 0 ? "no guns" : "all guns wrecked";
            float left = cannons.ReloadRemaining(side);
            return left > 0f ? $"({guns}) reloading {left:F1} s" : $"({guns}) READY";
        }

        static string PointOfSail(float twa) =>
            twa < 45f ? "IN IRONS (no-go)" :
            twa < 67f ? "close-hauled" :
            twa < 105f ? "beam reach" :
            twa < 160f ? "broad reach" : "running";

        void OnGUI()
        {
            style ??= new GUIStyle(GUI.skin.label) { fontSize = 18, normal = { textColor = Color.white } };
            float knots = Vector3.Dot(rb.linearVelocity, Bow) * 1.944f;
            GUI.Label(new Rect(16, 12, 900, 30),
                $"W / S — sails: {SailLevel * 100f:F0}%{(sails != null && Mathf.Abs(sails.Level - sails.Deployed) > 0.005f ? $" → {sails.Level * 100f:F0}%" : "")}   " +
                $"speed {knots:F1} kn (target {targetSpeed * 1.944f:F1})", style);
            var wind = WindSystem.Instance;
            if (wind == null)
            {
                GUI.Label(new Rect(16, 38, 900, 30), "No WindSystem in the scene", style);
                return;
            }
            string rudderText = Mathf.Abs(rudder) < 0.02f ? "centre" :
                $"{Mathf.Abs(rudder) * 100f:F0}% {(rudder > 0f ? "right" : "left")}";
            GUI.Label(new Rect(16, 64, 900, 30), $"A / D — rudder: {rudderText}", style);
            DrawHelm();
            DrawSailGauge();
            if (cannons != null)
                GUI.Label(new Rect(16, 90, 900, 30),
                    $"mouse — aim, left click — fire there;  Q / E — fire:   port {BroadsideText(Broadside.Port)}   starboard {BroadsideText(Broadside.Starboard)}", style);

            float signed = wind.SignedTrueWindAngle(Bow);
            float twa = Mathf.Abs(signed);
            GUI.Label(new Rect(16, 38, 900, 30),
                $", / . — turn wind   wind {wind.Speed:F1} m/s from {(signed >= 0f ? "starboard" : "port")} {twa:F0}°   " +
                $"{PointOfSail(twa)}   efficiency {polar.Efficiency(twa) * 100f:F0}%", style);
        }
    }
}
