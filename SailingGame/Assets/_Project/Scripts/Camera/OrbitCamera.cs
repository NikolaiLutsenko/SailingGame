using SailingGame.Ocean;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.CameraControl
{
    /// <summary>
    /// Orbit camera around a target (the ship).
    /// Right mouse + drag: orbit. Mouse wheel: zoom. Up / Down arrows: lower / raise the view angle.
    /// Base for the gameplay camera of Stage 1.
    /// </summary>
    public class OrbitCamera : MonoBehaviour
    {
        public Transform target;
        [Tooltip("Point the camera looks at, relative to the target")]
        public Vector3 targetOffset = new Vector3(0f, 6f, 0f);

        [Header("Orbit")]
        public float yaw;
        [Range(-10f, 89f)] public float pitch = 11f;
        [Range(-10f, 89f)] public float minPitch = 2f;
        [Range(-10f, 89f)] public float maxPitch = 80f;
        public float distance = 90f;
        public float minDistance = 15f;
        public float maxDistance = 600f;

        [Header("Input")]
        public float orbitSensitivity = 0.15f;
        public float zoomSensitivity = 0.12f;
        [Tooltip("Degrees per second for the Up / Down arrows")]
        public float pitchKeySpeed = 35f;
        [Tooltip("Higher = snappier")]
        public float smoothing = 10f;

        [Header("Water")]
        [Tooltip("Keep the camera at least this high above the waves")]
        public float minHeightAboveWater = 1.5f;

        float curYaw, curPitch, curDistance;

        void OnEnable()
        {
            curYaw = yaw;
            curPitch = pitch;
            curDistance = distance;
        }

        void LateUpdate()
        {
            ReadInput();
            float t = 1f - Mathf.Exp(-smoothing * Time.unscaledDeltaTime);
            curYaw = Mathf.LerpAngle(curYaw, yaw, t);
            curPitch = Mathf.Lerp(curPitch, pitch, t);
            curDistance = Mathf.Lerp(curDistance, distance, t);
            Place(curYaw, curPitch, curDistance);
        }

        void ReadInput()
        {
            var mouse = Mouse.current;
            var keyboard = Keyboard.current;

            if (mouse != null)
            {
                if (mouse.rightButton.isPressed)
                {
                    Vector2 delta = mouse.delta.ReadValue();
                    yaw += delta.x * orbitSensitivity;
                    pitch -= delta.y * orbitSensitivity;
                }
                float scroll = mouse.scroll.ReadValue().y;
                // Scroll units differ between setups (±1 or ±120 per notch): only the direction matters
                if (Mathf.Abs(scroll) > 0.01f)
                    distance *= Mathf.Exp(-Mathf.Sign(scroll) * zoomSensitivity);
            }

            if (keyboard != null)
            {
                // W / S are the sails now; camera angle moved to the arrow keys
                if (keyboard.upArrowKey.isPressed) pitch -= pitchKeySpeed * Time.unscaledDeltaTime;
                if (keyboard.downArrowKey.isPressed) pitch += pitchKeySpeed * Time.unscaledDeltaTime;
            }

            pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
            distance = Mathf.Clamp(distance, minDistance, maxDistance);
        }

        Vector3 Pivot => (target != null ? target.position : Vector3.zero) + targetOffset;

        void Place(float y, float p, float d)
        {
            Vector3 pivot = Pivot;
            Vector3 pos = pivot + Quaternion.Euler(p, y, 0f) * new Vector3(0f, 0f, -d);

            var ocean = OceanFFT.Instance;
            if (ocean != null)
            {
                float water = ocean.GetWaterHeight(pos) + minHeightAboveWater;
                if (pos.y < water) pos.y = water;
            }

            transform.position = pos;
            transform.rotation = Quaternion.LookRotation(pivot - pos, Vector3.up);
        }

        /// <summary>Places the camera at the configured yaw / pitch / distance without smoothing (also usable in edit mode).</summary>
        public void SnapToConfigured()
        {
            curYaw = yaw;
            curPitch = pitch;
            curDistance = distance;
            Place(yaw, pitch, distance);
        }
    }
}
