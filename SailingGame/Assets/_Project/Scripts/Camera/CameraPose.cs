using UnityEngine;

namespace SailingGame.CameraControl
{
    /// <summary>Where the camera stands, where it looks and how wide it sees: what every camera mode produces.</summary>
    public struct CameraPose
    {
        public Vector3 position;
        public Quaternion rotation;
        /// <summary>Vertical field of view, degrees.</summary>
        public float fov;

        public CameraPose(Vector3 position, Quaternion rotation, float fov)
        {
            this.position = position;
            this.rotation = rotation;
            this.fov = fov;
        }

        public static CameraPose Lerp(in CameraPose a, in CameraPose b, float t) => new CameraPose(
            Vector3.Lerp(a.position, b.position, t),
            Quaternion.Slerp(a.rotation, b.rotation, t),
            Mathf.Lerp(a.fov, b.fov, t));
    }
}
