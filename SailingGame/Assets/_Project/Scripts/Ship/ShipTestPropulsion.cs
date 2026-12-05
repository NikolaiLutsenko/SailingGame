using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.Ship
{
    /// <summary>
    /// TEMPORARY test drive: press T (in the Game view) to start / stop moving forward,
    /// to see the bow wave and the wake. Real sailing comes in stage 1.
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(ShipHull))]
    public class ShipTestPropulsion : MonoBehaviour
    {
        [Tooltip("Target speed, m/s (2 m/s is about 4 knots)")]
        public float targetSpeed = 2f;
        [Tooltip("Maximum push, m/s^2")]
        public float maxAcceleration = 0.6f;

        Rigidbody rb;
        ShipHull hull;
        bool running;
        GUIStyle style;

        void Awake()
        {
            rb = GetComponent<Rigidbody>();
            hull = GetComponent<ShipHull>();
        }

        void Update()
        {
            var keyboard = Keyboard.current;
            if (keyboard != null && keyboard.tKey.wasPressedThisFrame)
            {
                running = !running;
                Debug.Log($"[Test drive] {(running ? "ON" : "OFF")}");
            }
        }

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
            if (!running) return;
            Vector3 bow = Bow;
            float speed = Vector3.Dot(rb.linearVelocity, bow);
            // Hold the target speed against the water drag
            float accel = Mathf.Clamp((targetSpeed - speed) * 0.8f + targetSpeed * rb.linearDamping, 0f, maxAcceleration);
            rb.AddForce(bow * accel, ForceMode.Acceleration);
        }

        void OnGUI()
        {
            style ??= new GUIStyle(GUI.skin.label) { fontSize = 18, normal = { textColor = Color.white } };
            float knots = Vector3.Dot(rb.linearVelocity, Bow) * 1.944f;
            GUI.Label(new Rect(16, 12, 600, 30),
                $"T — test drive: {(running ? "ON" : "OFF")}   speed {knots:F1} kn", style);
        }
    }
}
