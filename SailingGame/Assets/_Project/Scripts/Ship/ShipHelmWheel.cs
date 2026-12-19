using SailingGame.Core;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Turns the steering wheel with the rudder (MECHANICS.md M3.14): hard over to hard over is
    /// <see cref="turnsLockToLock"/> full turns of the wheel, the top of the wheel going the way the ship turns.
    /// Looks only: nothing reads it, and the arena (Looks.Off) leaves it still.
    /// The wheel's own object ("HelmWheel" from build_ship.py) has its origin on the axle, the axle along its local Z;
    /// its simplified copies (HelmWheel_LOD1/_LOD2) hang under it and turn with it.
    /// </summary>
    public class ShipHelmWheel : MonoBehaviour
    {
        [Tooltip("The wheel: origin on the axle, local Z along the axle (serialized: ShipMerge leaves it alone)")]
        public Transform wheel;
        [Tooltip("Full turns of the wheel from hard to port to hard to starboard (real ships ~2-3)")]
        [Range(0.5f, 5f)] public float turnsLockToLock = 2.5f;
        [Tooltip("Seconds the wheel takes to catch up with the rudder (smooths the helmsman's hands)")]
        [Range(0f, 1f)] public float smoothTime = 0.12f;

        IShipSteering steering;
        Quaternion rest;
        float axisSign = 1f;   // +1 if the wheel's local Z points to the bow
        float shown;           // rudder position the wheel shows now, -1..1

        void Awake()
        {
            steering = GetComponent<IShipSteering>();
            if (wheel == null) return;
            rest = wheel.localRotation;
            var hull = GetComponent<ShipHull>();
            Vector3 bow = transform.forward * (hull != null ? hull.bowSign : 1f);
            axisSign = Vector3.Dot(wheel.forward, bow) >= 0f ? 1f : -1f;
            // a man at the wheel (M3.15); he makes his figure only where the game is drawn
            if (GetComponent<ShipHelmsman>() == null) gameObject.AddComponent<ShipHelmsman>();
        }

        void LateUpdate()
        {
            using var perfTimer = SailingGame.Core.PerfTimer.Measure("HelmWheel");
            if (Looks.Off || wheel == null || steering == null) return;
            float target = steering.Rudder;
            shown = smoothTime > 0f ? Mathf.Lerp(shown, target, 1f - Mathf.Exp(-Time.deltaTime / smoothTime)) : target;
            // Half the turns each way from amidships. A negative angle about the bow-pointing axle takes the top of
            // the wheel to starboard (Unity is left-handed)
            float angle = shown * turnsLockToLock * 180f;
            wheel.localRotation = rest * Quaternion.AngleAxis(-angle * axisSign, Vector3.forward);
        }
    }
}
