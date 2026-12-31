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
        // MECHANICS.md M8.9: the pivot's height follows the ship's heave over RealSea.CameraHeave s
        float pivotY, pivotYVel;
        bool pivotSet;

        /// <summary>The start height angle (M8.9: RealSea.CameraStartPitch, over the scene's startPitch).</summary>
        static float StartPitch => SailingGame.Core.RealSea.CameraStartPitch;

        static float StartDistance(Transform ship)
        {
            var hull = ship != null ? ship.GetComponentInChildren<SailingGame.Ship.ShipHull>() : null;
            if (hull == null || hull.Length <= 0f) return 140f;
            float length = hull.Length * Mathf.Abs(hull.transform.lossyScale.z);
            return Mathf.Lerp(120f, 160f, Mathf.InverseLerp(35f, 70f, length));
        }

        /// <summary>The point the camera circles: over the ship, its height smoothed (M8.9).</summary>
        Vector3 Pivot(CameraContext ctx, float dt)
        {
            Vector3 p = ctx.Ship.position + pivotOffset;
            if (SailingGame.Core.Looks.Off) return p;
            if (!pivotSet) SnapPivot(ctx);
            if (dt > 0f) pivotY = Mathf.SmoothDamp(pivotY, p.y, ref pivotYVel, SailingGame.Core.RealSea.CameraHeave, Mathf.Infinity, dt);
            p.y = pivotY;
            return p;
        }

        void SnapPivot(CameraContext ctx)
        {
            pivotY = ctx.Ship != null ? ctx.Ship.position.y + pivotOffset.y : 0f;
            pivotYVel = 0f;
            pivotSet = ctx.Ship != null;
        }

        /// <summary>Puts the camera at its start place right away.</summary>
        public void Reset(CameraContext ctx)
        {
            relYaw = startYaw;
            pitch = StartPitch;
            SnapPivot(ctx);
            distance = Mathf.Clamp(StartDistance(ctx.Ship), minDistance, maxDistance);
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

        // The pad's ✕ (#155, M10.9): the distance in steps — near, middle, far, then near again
        static readonly float[] PadSteps = { 40f, 165f, 260f };

        /// <summary>Back from the deck by ✕: the near step.</summary>
        public void PadNear() => distance = PadSteps[0];

        const float SideGlide = 0.45f;   // s, the orbit's swing over to the other side (SmoothDamp time)
        const float SideMin = 25f, SideMax = 155f;   // the camera's look off the bow then, degrees
        float sideGlideUntil, sideVel;

        /// <summary>
        /// The pad's wheel chose a side (#155, user 2026-12-14): the camera swings round to look out on it — the same angle
        /// off the bow mirrored (at least <see cref="SideMin"/>), gliding over <see cref="SideGlide"/> s, the long way
        /// round behind the ship if need be; already looking that way — nothing.
        /// </summary>
        public void LookSide(float side)
        {
            float a = Mathf.DeltaAngle(0f, relYaw);
            if (Mathf.Sign(a) == Mathf.Sign(side) && Mathf.Abs(a) >= SideMin) return;
            relYaw = Mathf.Sign(side) * Mathf.Clamp(Mathf.Abs(a), SideMin, SideMax);
            sideGlideUntil = Time.unscaledTime + SideGlide * 4f;
            sideVel = 0f;
        }

        static float NextStep(float d)
        {
            foreach (float s in PadSteps) if (s > d * 1.1f) return s;
            return PadSteps[0];
        }

        public CameraPose Tick(CameraContext ctx, in CameraInputFrame input, float dt)
        {
            if (input.look)
            {
                relYaw += input.lookDelta.x * lookSensitivity;
                pitch -= input.lookDelta.y * lookSensitivity;
            }
            if (input.zoom != 0f) distance *= Mathf.Exp(-input.zoom * zoomStep);
            if (input.zoomStep) distance = NextStep(distance);
            if (input.shift != 0f && maxShift > 0f)
                ctx.Shift = Mathf.Clamp(ctx.Shift + input.shift * shiftStep / maxShift, -1f, 1f);
            pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
            distance = Mathf.Clamp(distance, minDistance, maxDistance);

            heading = Mathf.SmoothDampAngle(heading, ctx.Heading, ref headingVel, headingLag, Mathf.Infinity, dt);
            float k = OrbitMath.Smooth(smoothing, dt);
            if (Time.unscaledTime < sideGlideUntil)   // swinging over to a side: slower and even, not the input's snap
                curYaw = Mathf.SmoothDampAngle(curYaw, heading + relYaw, ref sideVel, SideGlide, Mathf.Infinity, dt);
            else curYaw = Mathf.LerpAngle(curYaw, heading + relYaw, k);
            curPitch = Mathf.Lerp(curPitch, pitch, k);
            curDistance = Mathf.Lerp(curDistance, distance, k);
            // Glides with its own speed carried over between notches (an exponential step jerked on every notch)
            curScreenX = Mathf.SmoothDamp(curScreenX, ScreenX(ctx), ref screenXVel, shiftSmoothTime, Mathf.Infinity, dt);

            return OrbitMath.Around(Pivot(ctx, dt), curYaw, curPitch, curDistance,
                                    new Vector2(curScreenX, screenShip.y), ctx.BaseFov, ctx.Aspect);
        }
    }
}
