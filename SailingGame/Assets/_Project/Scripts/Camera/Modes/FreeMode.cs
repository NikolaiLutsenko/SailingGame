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
        [Tooltip("Camera height angle above level at start, degrees")]
        public float startPitch = 14f;
        [Tooltip("Distance from your ship at start, m")]
        public float startDistance = 70f;

        [Header("Limits")]
        [Tooltip("Lowest the camera goes, degrees above level")]
        [Range(-10f, 89f)] public float minPitch = 2f;
        [Tooltip("Highest the camera goes, degrees above level")]
        [Range(-10f, 89f)] public float maxPitch = 80f;
        [Tooltip("Nearest the wheel brings the camera, m")]
        public float minDistance = 15f;
        [Tooltip("Farthest the wheel takes the camera, m")]
        public float maxDistance = 600f;

        [Header("Input")]
        [Tooltip("Degrees per pixel of mouse movement while the wheel button is held")]
        public float lookSensitivity = 0.15f;
        [Tooltip("Each wheel notch changes the distance by this factor (e^x)")]
        public float zoomStep = 0.12f;
        [Tooltip("Each Shift + wheel notch moves the ship this much across the screen (0..1 of its width); the " +
                 "shift is shared with focus")]
        public float shiftStep = 0.08f;
        [Tooltip("Seconds the side shift takes to glide after the wheel (smooth across notches)")]
        public float shiftSmoothTime = 0.4f;

        [Header("Framing")]
        [Tooltip("Where your ship sits on the screen at start (0..1 from the bottom-left); x also sets the shared " +
                 "side shift")]
        public Vector2 screenShip = new Vector2(0.62f, 0.45f);
        [Tooltip("Shift + wheel keeps the ship this close to the centre: 0.33 = within a third of the width either way")]
        [Range(0f, 0.45f)] public float maxShift = 0.33f;

        [Header("Feel")]
        [Tooltip("How far behind the ship's heading the camera swings, s")]
        public float headingLag = 1.2f;
        [Tooltip("Higher = the camera follows your input more snappily")]
        public float smoothing = 10f;

        float relYaw, pitch, distance;
        float heading, headingVel, curYaw, curPitch, curDistance, curScreenX, screenXVel;
        // RealSea on trial (MECHANICS.md M8.9): the pivot's height follows the ship's heave over RealSea.CameraHeave s
        float pivotY, pivotYVel;
        bool realSeaSeen;

        /// <summary>The start height angle: startPitch, or RealSea's while that fix is on (M8.9).</summary>
        float StartPitch => SailingGame.Core.RealSea.On ? SailingGame.Core.RealSea.CameraStartPitch : startPitch;
        static bool SmoothHeave => SailingGame.Core.RealSea.On && !SailingGame.Core.Looks.Off;

        /// <summary>The point the camera circles: over the ship, its height smoothed with RealSea on.</summary>
        Vector3 Pivot(CameraContext ctx, float dt)
        {
            Vector3 p = ctx.Ship.position + pivotOffset;
            if (!SmoothHeave) return p;
            if (dt > 0f) pivotY = Mathf.SmoothDamp(pivotY, p.y, ref pivotYVel, SailingGame.Core.RealSea.CameraHeave, Mathf.Infinity, dt);
            p.y = pivotY;
            return p;
        }

        void SnapPivot(CameraContext ctx)
        {
            pivotY = ctx.Ship != null ? ctx.Ship.position.y + pivotOffset.y : 0f;
            pivotYVel = 0f;
            realSeaSeen = SailingGame.Core.RealSea.On;
        }

        /// <summary>Puts the camera at its start place right away.</summary>
        public void Reset(CameraContext ctx)
        {
            relYaw = startYaw;
            pitch = StartPitch;
            SnapPivot(ctx);
            distance = startDistance;
            ctx.Shift = maxShift > 0f ? Mathf.Clamp((screenShip.x - 0.5f) / maxShift, -1f, 1f) : 0f;
            heading = ctx.Heading;
            headingVel = 0f;
            curYaw = heading + relYaw;
            curPitch = pitch;
            curDistance = distance;
            curScreenX = ScreenX(ctx);
            screenXVel = 0f;
        }

        /// <summary>Back from another mode: the player's angle and distance stay (the shift is shared); only the following restarts.</summary>
        public void Resume(CameraContext ctx)
        {
            SnapPivot(ctx);
            heading = ctx.Heading;
            headingVel = 0f;
            curYaw = heading + relYaw;
            curPitch = pitch;
            curDistance = distance;
            curScreenX = ScreenX(ctx);
            screenXVel = 0f;
        }

        float ScreenX(CameraContext ctx) => 0.5f + ctx.Shift * maxShift;

        public CameraPose Tick(CameraContext ctx, in CameraInputFrame input, float dt)
        {
            // RealSea switched at a battle's start (M8.9): its start height angle once; the player turns it as he likes after
            if (realSeaSeen != SailingGame.Core.RealSea.On)
            {
                SnapPivot(ctx);
                pitch = StartPitch;
            }
            if (input.look)
            {
                relYaw += input.lookDelta.x * lookSensitivity;
                pitch -= input.lookDelta.y * lookSensitivity;
            }
            if (input.zoom != 0f) distance *= Mathf.Exp(-input.zoom * zoomStep);
            if (input.shift != 0f && maxShift > 0f)
                ctx.Shift = Mathf.Clamp(ctx.Shift + input.shift * shiftStep / maxShift, -1f, 1f);
            pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
            distance = Mathf.Clamp(distance, minDistance, maxDistance);

            heading = Mathf.SmoothDampAngle(heading, ctx.Heading, ref headingVel, headingLag, Mathf.Infinity, dt);
            float k = OrbitMath.Smooth(smoothing, dt);
            curYaw = Mathf.LerpAngle(curYaw, heading + relYaw, k);
            curPitch = Mathf.Lerp(curPitch, pitch, k);
            curDistance = Mathf.Lerp(curDistance, distance, k);
            // Glides with its own speed carried over between notches (an exponential step jerked on every notch)
            curScreenX = Mathf.SmoothDamp(curScreenX, ScreenX(ctx), ref screenXVel, shiftSmoothTime, Mathf.Infinity, dt);

            return OrbitMath.Around(Pivot(ctx, dt), curYaw, curPitch, curDistance,
                                    new Vector2(curScreenX, screenShip.y), ctx.BaseFov, ctx.Aspect);
        }
    }
}
