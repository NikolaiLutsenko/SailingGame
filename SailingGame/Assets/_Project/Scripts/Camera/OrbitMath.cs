using UnityEngine;

namespace SailingGame.CameraControl
{
    /// <summary>Camera placement shared by the orbiting modes.</summary>
    public static class OrbitMath
    {
        /// <summary>
        /// The camera on an orbit round <paramref name="pivot"/> (yaw / pitch, degrees; distance, m), turned so the pivot
        /// is seen at <paramref name="screen"/> (0..1 from the bottom-left). It turns about the world's up and its own
        /// level right axis only, so the horizon stays level.
        /// </summary>
        public static CameraPose Around(Vector3 pivot, float yaw, float pitch, float distance, Vector2 screen,
                                        float fov, float aspect)
        {
            Vector3 pos = pivot + Quaternion.Euler(pitch, yaw, 0f) * new Vector3(0f, 0f, -distance);
            float tanV = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
            float tanH = tanV * aspect;
            float yawOff = Mathf.Atan((screen.x - 0.5f) * 2f * tanH) * Mathf.Rad2Deg;
            float pitchOff = Mathf.Atan((screen.y - 0.5f) * 2f * tanV) * Mathf.Rad2Deg;
            Vector3 look = (pivot - pos).normalized;
            float lookYaw = Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg;
            float lookPitch = -Mathf.Asin(Mathf.Clamp(look.y, -1f, 1f)) * Mathf.Rad2Deg;
            return new CameraPose(pos, Quaternion.Euler(lookPitch + pitchOff, lookYaw - yawOff, 0f), fov);
        }

        /// <summary>Frame-rate independent smoothing factor for a rate (higher = snappier).</summary>
        public static float Smooth(float rate, float dt) => 1f - Mathf.Exp(-rate * dt);
    }
}
