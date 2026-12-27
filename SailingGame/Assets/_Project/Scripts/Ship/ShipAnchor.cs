using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Holds a ship at anchor: a soft spring pulls it back to where it started and back to its heading,
    /// so it rides the waves and heels from hits but doesn't drift or swing away (a target dummy, a ship in harbour).
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public class ShipAnchor : MonoBehaviour
    {
        [Tooltip("Seconds for the ship to swing back to its place (period of the spring)")]
        public float period = 25f;
        [Tooltip("Seconds for the heading to swing back")]
        public float headingPeriod = 30f;
        [Range(0f, 2f)] public float damping = 1f;

        Rigidbody rb;
        Vector3 anchor;
        float heading;

        void Carry(Vector3 by) => anchor += by;   // the scene's zero has moved
        void OnDestroy() => World.SceneZero.Moved -= Carry;

        void Awake()
        {
            World.SceneZero.Moved += Carry;
            rb = GetComponent<Rigidbody>();
            anchor = transform.position;
            heading = transform.eulerAngles.y;
        }

        void FixedUpdate()
        {
            using var perfTimer = SailingGame.Core.PerfTimer.Measure("Anchor");
            float w = 2f * Mathf.PI / Mathf.Max(period, 1f);
            Vector3 off = transform.position - anchor;
            off.y = 0f;
            Vector3 v = rb.linearVelocity;
            v.y = 0f;
            rb.AddForce(-off * (w * w) - v * (2f * damping * w), ForceMode.Acceleration);

            float wh = 2f * Mathf.PI / Mathf.Max(headingPeriod, 1f);
            float err = Mathf.DeltaAngle(heading, transform.eulerAngles.y) * Mathf.Deg2Rad;
            float yawRate = rb.angularVelocity.y;
            rb.AddTorque(Vector3.up * (-err * wh * wh - yawRate * 2f * damping * wh), ForceMode.Acceleration);
        }
    }
}
