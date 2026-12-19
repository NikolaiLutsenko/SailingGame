using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>Anything that steers the ship (player input, AI) exposes the helm through this.</summary>
    public interface IShipSteering
    {
        /// <summary>Rudder position: -1 = hard to port (turn left), +1 = hard to starboard (turn right).</summary>
        float Rudder { get; }
    }

    /// <summary>
    /// Turns the rudder blade with the helm. The pivot sits on the hinge line with its local Y along the hinge
    /// (set up by the rig builder for each model), so any ship only needs the pivot.
    /// </summary>
    public class ShipRudder : MonoBehaviour
    {
        [Tooltip("Rudder pivot: on the hinge, local Y along the hinge")]
        public Transform pivot;
        [Tooltip("Blade angle at hard over, degrees")]
        [Range(5f, 45f)] public float maxAngle = 30f;

        IShipSteering steering;
        Quaternion rest;

        void Awake()
        {
            steering = GetComponent<IShipSteering>();
            if (pivot != null) rest = pivot.localRotation;
        }

        void LateUpdate()
        {
            using var perfTimer = SailingGame.Core.PerfTimer.Measure("Rudder");
            if (pivot == null || steering == null) return;
            // Turning to starboard swings the trailing edge to starboard
            pivot.localRotation = rest * Quaternion.AngleAxis(-steering.Rudder * maxAngle, Vector3.up);
        }
    }
}
