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
        [Tooltip("How strongly the keel resists sideways drift, 1/s")]
        public float lateralDrag = 1.5f;

        Rigidbody rb;
        ShipHull hull;
        ShipSails sails;
        ShipCannons cannons;
        GUIStyle style;
        float targetSpeed;
        float rudder;   // -1 = hard to port (left), +1 = hard to starboard (right)
        float steerInput;

        void Awake()
        {
            rb = GetComponent<Rigidbody>();
            hull = GetComponent<ShipHull>();
            sails = GetComponent<ShipSails>();
            cannons = GetComponent<ShipCannons>();
            if (polar == null) polar = SailPolar.CreateDefault();
        }

        void Update()
        {
            var keyboard = Keyboard.current;
            if (keyboard == null) return;
            steerInput = (keyboard.dKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed ? 1f : 0f);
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
            }
        }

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
            targetSpeed = wind != null ? polar.TargetSpeed(wind.TrueWindAngle(bow), wind.Speed) * SailLevel : 0f;

            // --- Keel: kills sideways drift, so after a turn the ship goes where the bow points
            Vector3 side = Vector3.Cross(Vector3.up, bow);
            float sideSpeed = Vector3.Dot(rb.linearVelocity, side);
            rb.AddForce(-side * (sideSpeed * lateralDrag), ForceMode.Acceleration);

            // --- Rudder: moves gradually; the turn rate grows with the speed through the water
            float rudderStep = Time.fixedDeltaTime / Mathf.Max(rudderTime, 0.05f);
            rudder = Mathf.MoveTowards(rudder, steerInput, rudderStep);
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

        string BroadsideText(Broadside side)
        {
            int guns = cannons.GunCount(side);
            if (guns == 0) return "no guns";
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
