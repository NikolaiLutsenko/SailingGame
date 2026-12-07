using System;
using UnityEngine;

namespace SailingGame.CameraControl
{
    /// <summary>
    /// Free view: the camera orbits your ship. Wheel button + mouse: round (x) and up / down (y); wheel: distance;
    /// Shift + wheel: where the ship sits across the screen. The angle round is kept relative to the ship's heading,
    /// following her turns a little late.
    /// </summary>
    [Serializable]
    public class FreeMode
    {
        [Tooltip("Point the camera circles, above the ship's origin, m")]
        public Vector3 pivotOffset = new Vector3(0f, 6f, 0f);

        [Header("Start")]
        [Tooltip("Degrees round from astern; + = camera on the port (left) quarter")]
        public float startYaw = 35f;
        public float startPitch = 14f;
        public float startDistance = 70f;

        [Header("Limits")]
        [Range(-10f, 89f)] public float minPitch = 2f;
        [Range(-10f, 89f)] public float maxPitch = 80f;
        public float minDistance = 15f;
        public float maxDistance = 600f;

        [Header("Input")]
        [Tooltip("Degrees per pixel of mouse movement while the wheel button is held")]
        public float lookSensitivity = 0.15f;
        [Tooltip("Each wheel notch changes the distance by this factor (e^x)")]
        public float zoomStep = 0.12f;
        [Tooltip("Each Shift + wheel notch moves the ship this much across the screen (0..1 of its width)")]
        public float shiftStep = 0.08f;
        [Tooltip("Seconds the side shift takes to glide after the wheel (smooth across notches)")]
        public float shiftSmoothTime = 0.4f;

        [Header("Framing")]
        [Tooltip("Where your ship sits on the screen at start (0..1 from the bottom-left)")]
        public Vector2 screenShip = new Vector2(0.62f, 0.45f);
        [Tooltip("Shift + wheel keeps the ship this close to the centre: 0.33 = within a third of the width either way")]
        [Range(0f, 0.45f)] public float maxShift = 0.33f;

        [Header("Feel")]
        [Tooltip("How far behind the ship's heading the camera swings, s")]
        public float headingLag = 1.2f;
        [Tooltip("Higher = the camera follows your input more snappily")]
        public float smoothing = 10f;

        float relYaw, pitch, distance, screenX;
        float heading, headingVel, curYaw, curPitch, curDistance, curScreenX, screenXVel;

        /// <summary>Puts the camera at its start place right away.</summary>
        public void Reset(CameraContext ctx)
        {
            relYaw = startYaw;
            pitch = startPitch;
            distance = startDistance;
            screenX = screenShip.x;
            heading = ctx.Heading;
            headingVel = 0f;
            curYaw = heading + relYaw;
            curPitch = pitch;
            curDistance = distance;
            curScreenX = screenX;
            screenXVel = 0f;
        }

        public CameraPose Tick(CameraContext ctx, in CameraInputFrame input, float dt)
        {
            if (input.look)
            {
                relYaw += input.lookDelta.x * lookSensitivity;
                pitch -= input.lookDelta.y * lookSensitivity;
            }
            if (input.zoom != 0f) distance *= Mathf.Exp(-input.zoom * zoomStep);
            if (input.shift != 0f) screenX += input.shift * shiftStep;
            pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
            distance = Mathf.Clamp(distance, minDistance, maxDistance);
            screenX = Mathf.Clamp(screenX, 0.5f - maxShift, 0.5f + maxShift);

            heading = Mathf.SmoothDampAngle(heading, ctx.Heading, ref headingVel, headingLag, Mathf.Infinity, dt);
            float k = OrbitMath.Smooth(smoothing, dt);
            curYaw = Mathf.LerpAngle(curYaw, heading + relYaw, k);
            curPitch = Mathf.Lerp(curPitch, pitch, k);
            curDistance = Mathf.Lerp(curDistance, distance, k);
            // Glides with its own speed carried over between notches (an exponential step jerked on every notch)
            curScreenX = Mathf.SmoothDamp(curScreenX, screenX, ref screenXVel, shiftSmoothTime, Mathf.Infinity, dt);

            return OrbitMath.Around(ctx.Ship.position + pivotOffset, curYaw, curPitch, curDistance,
                                    new Vector2(curScreenX, screenShip.y), ctx.BaseFov, ctx.Aspect);
        }
    }
}
