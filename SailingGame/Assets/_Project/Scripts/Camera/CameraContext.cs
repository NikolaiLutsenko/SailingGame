using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.CameraControl
{
    /// <summary>What every camera mode reads about the camera and the player's ship this frame.</summary>
    public sealed class CameraContext
    {
        public Camera Cam { get; private set; }
        public Transform Ship { get; private set; }
        public ShipHull Hull { get; private set; }
        /// <summary>The picked enemy (null = none).</summary>
        public ShipTeam Target { get; set; }
        /// <summary>
        /// Side shift the player set with Shift + wheel, shared by the modes so the camera doesn't jump across the
        /// battle when they switch: -1..1, + = your ship right of the centre. Each mode maps it to its own reach.
        /// </summary>
        public float Shift { get; set; }
        /// <summary>The camera's own field of view (set on the Camera component), degrees.</summary>
        public float BaseFov { get; private set; } = 40f;

        public void Bind(Camera cam, Transform ship)
        {
            if (cam != Cam) BaseFov = cam != null ? cam.fieldOfView : BaseFov;
            Cam = cam;
            Ship = ship;
            Hull = ship != null ? ship.GetComponent<ShipHull>() : null;
        }

        /// <summary>The ship's bow direction, level (the model's bow may point along -z).</summary>
        public Vector3 Bow
        {
            get
            {
                if (Ship == null) return Vector3.forward;
                Vector3 bow = Ship.forward * (Hull != null ? Hull.bowSign : 1f);
                bow.y = 0f;
                return bow.sqrMagnitude > 1e-6f ? bow.normalized : Vector3.forward;
            }
        }

        /// <summary>Compass heading of the bow, degrees.</summary>
        public float Heading
        {
            get
            {
                Vector3 bow = Bow;
                return Mathf.Atan2(bow.x, bow.z) * Mathf.Rad2Deg;
            }
        }

        public float Aspect => Cam != null ? Cam.aspect : 16f / 9f;
    }
}
