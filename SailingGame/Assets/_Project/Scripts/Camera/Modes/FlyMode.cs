using System;
using UnityEngine;

namespace SailingGame.CameraControl
{
    /// <summary>
    /// Free flight (V; MECHANICS.md M10.4): the camera leaves the ship to look at the world. Right or wheel button held +
    /// mouse: look round; W / S: forward / back along the view, A / D: sideways, Q / E: down / up (level); Shift: ×4,
    /// Ctrl: ×¼; wheel: the cruising speed. Runs on the real clock, so it flies in the pause too. Never goes under the
    /// waves or into the land (the owner keeps it above both).
    /// </summary>
    [Serializable]
    public class FlyMode
    {
        [Tooltip("Cruising speed when flight starts, m/s")]
        public float startSpeed = 60f;
        [Tooltip("The wheel sets the cruising speed within these, m/s")]
        public Vector2 speedRange = new Vector2(5f, 1500f);
        [Tooltip("Each wheel notch changes the speed by this factor (e^x)")]
        public float speedStep = 0.2f;
        [Tooltip("Shift multiplies the speed by this")]
        public float fastFactor = 4f;
        [Tooltip("Ctrl multiplies the speed by this")]
        public float slowFactor = 0.25f;
        [Tooltip("Degrees per pixel of mouse movement while looking")]
        public float lookSensitivity = 0.15f;
        [Tooltip("Seconds the flight takes to reach the speed asked for (and to stop)")]
        public float accelTime = 0.25f;
        [Tooltip("Field of view in flight, degrees")]
        public float fov = 55f;

        float yaw, pitch, speed;
        Vector3 position, velocity;

        /// <summary>The scene's zero has moved.</summary>
        public void Carry(Vector3 by) => position += by;

        /// <summary>Cruising speed now, m/s (for the HUD).</summary>
        public float Speed => speed;

        /// <summary>Starts from where the camera stands and looks now.</summary>
        public void Enter(in CameraPose from)
        {
            position = from.position;
            Vector3 f = from.rotation * Vector3.forward;
            yaw = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
            pitch = Mathf.Asin(Mathf.Clamp(f.y, -1f, 1f)) * Mathf.Rad2Deg;
            if (speed <= 0f) speed = startSpeed;
            velocity = Vector3.zero;
        }

        public CameraPose Tick(in FlyInputFrame input, float dt)
        {
            if (input.look)
            {
                yaw += input.lookDelta.x * lookSensitivity;
                pitch = Mathf.Clamp(pitch + input.lookDelta.y * lookSensitivity, -89f, 89f);
            }
            if (input.speedSteps != 0f) speed = Mathf.Clamp(speed * Mathf.Exp(input.speedSteps * speedStep), speedRange.x, speedRange.y);

            Quaternion rot = Quaternion.Euler(-pitch, yaw, 0f);
            Vector3 wish = rot * new Vector3(input.move.x, 0f, input.move.z) + Vector3.up * input.move.y;
            if (wish.sqrMagnitude > 1f) wish.Normalize();
            float s = speed * (input.fast ? fastFactor : 1f) * (input.slow ? slowFactor : 1f);
            velocity = Vector3.Lerp(velocity, wish * s, 1f - Mathf.Exp(-dt / Mathf.Max(accelTime, 0.01f)));
            position += velocity * dt;
            return new CameraPose(position, rot, fov);
        }

        /// <summary>The owner moved the camera (out of the water or the land): flight goes on from there.</summary>
        public void Correct(Vector3 p)
        {
            if (p.y > position.y && velocity.y < 0f) velocity.y = 0f;
            position = p;
        }
    }
}
