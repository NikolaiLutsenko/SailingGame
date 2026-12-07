using System;
using UnityEngine;

namespace SailingGame.CameraControl
{
    /// <summary>
    /// Focus: the same orbit round your ship, but always turned towards the picked enemy — the camera stands behind
    /// and above your ship, looks at her, your ship low in the frame. Wheel: distance; Shift + wheel: the camera
    /// swings round your ship — she goes towards one side edge, the enemy to the other (the shift is shared with the
    /// free view); wheel button + mouse: a look round your ship that swings back onto her when let go (the pitch set
    /// with it stays). The pitch is lowered just as much as needed to keep the enemy's hull in the frame.
    /// </summary>
    [Serializable]
    public class FocusMode
    {
        [Tooltip("Point the camera circles, above your ship's origin, m")]
        public Vector3 pivotOffset = new Vector3(0f, 6f, 0f);

        [Header("Start")]
        [Tooltip("Camera height angle above level at start, degrees")]
        public float startPitch = 20f;
        [Tooltip("Distance from your ship at start, m")]
        public float startDistance = 70f;

        [Header("Limits")]
        [Tooltip("Lowest the camera goes, degrees above level (the fit to keep the enemy in frame may not go lower either)")]
        [Range(0f, 89f)] public float minPitch = 5f;
        [Tooltip("Highest the camera goes, degrees above level")]
        [Range(0f, 89f)] public float maxPitch = 80f;
        [Tooltip("Nearest the wheel brings the camera, m")]
        public float minDistance = 20f;
        [Tooltip("Farthest the wheel takes the camera, m")]
        public float maxDistance = 600f;
        [Tooltip("At a full side step your ship's centre stands this far off the screen's centre, part of the " +
                 "half-width (1 = on the edge, half of it out of the frame): its sails no longer hide the enemy")]
        [Range(0f, 1.5f)] public float sideReach = 0.9f;
        [Tooltip("At a full side step the enemy stands this far off the centre on the other side, part of the " +
                 "half-width: your ship left — the enemy is right, and the other way round")]
        [Range(0f, 1f)] public float enemyReach = 0.5f;

        [Header("Input")]
        [Tooltip("Degrees per pixel of mouse movement while the wheel button is held")]
        public float lookSensitivity = 0.15f;
        [Tooltip("Each wheel notch changes the distance by this factor (e^x)")]
        public float zoomStep = 0.12f;
        [Tooltip("Each Shift + wheel notch moves the side shift by this much (the shared shift, -1..1)")]
        public float shiftStep = 0.25f;
        [Tooltip("Seconds the side step takes to glide after the wheel")]
        public float shiftSmoothTime = 0.4f;

        [Header("Framing")]
        [Tooltip("Where your ship sits on the screen, from the bottom (0..1)")]
        [Range(0.05f, 0.5f)] public float shipScreenY = 0.25f;
        [Tooltip("The enemy's hull is kept at least this far inside the top and bottom edges (0..1 of the height)")]
        [Range(0f, 0.3f)] public float enemyMargin = 0.08f;

        [Header("Feel")]
        [Tooltip("Seconds the view takes to swing back onto the enemy after looking round")]
        public float returnTime = 0.6f;
        [Tooltip("Higher = the camera follows the enemy's bearing and your input more snappily")]
        public float smoothing = 6f;

        const float MaxSwing = 85f;   // degrees: never swing past your ship's beam
        const int SwingIterations = 12;

        float pitch, distance;
        float lookYaw, lookYawVel, curYaw, curPitch, curDistance, curShift, shiftVel;
        bool started;

        /// <summary>Enters focus: the angle is taken as it should be (the camera's blend smooths the switch).</summary>
        public void Enter(CameraContext ctx)
        {
            if (!started)
            {
                pitch = startPitch;
                distance = startDistance;
                started = true;
            }
            lookYaw = lookYawVel = shiftVel = 0f;
            curYaw = Bearing(ctx);
            curPitch = pitch;
            curDistance = distance;
            curShift = -ctx.Shift;
        }

        public CameraPose Tick(CameraContext ctx, in CameraInputFrame input, float dt)
        {
            if (input.look)
            {
                lookYaw += input.lookDelta.x * lookSensitivity;
                pitch -= input.lookDelta.y * lookSensitivity;
            }
            else lookYaw = Mathf.SmoothDampAngle(lookYaw, 0f, ref lookYawVel, returnTime / 3f, Mathf.Infinity, dt);
            if (input.zoom != 0f) distance *= Mathf.Exp(-input.zoom * zoomStep);
            // Same direction as in the free view: wheel away = your ship goes right on the screen
            if (input.shift != 0f) ctx.Shift = Mathf.Clamp(ctx.Shift + input.shift * shiftStep, -1f, 1f);
            pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
            distance = Mathf.Clamp(distance, minDistance, maxDistance);

            float k = OrbitMath.Smooth(smoothing, dt);
            curYaw = Mathf.LerpAngle(curYaw, Bearing(ctx) + lookYaw, k);
            curDistance = Mathf.Lerp(curDistance, distance, k);
            curShift = Mathf.SmoothDamp(curShift, -ctx.Shift, ref shiftVel, shiftSmoothTime, Mathf.Infinity, dt);
            // While looking round the enemy may well be off the frame: no correction then
            float wantPitch = input.look ? pitch : FitPitch(ctx);
            curPitch = Mathf.Lerp(curPitch, wantPitch, k);

            return Place(ctx, curYaw, curPitch, curDistance, curShift);
        }

        static float Bearing(CameraContext ctx)
        {
            Vector3 d = ctx.Target != null ? ctx.Target.transform.position - ctx.Ship.position : ctx.Bow;
            return Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
        }

        Vector3 EnemyPoint(CameraContext ctx, float y)
        {
            var hull = ctx.Target.Hull;
            float x = hull != null ? hull.centerX : 0f, z = hull != null ? (hull.zMin + hull.zMax) * 0.5f : 0f;
            return ctx.Target.transform.TransformPoint(new Vector3(x, y, z));
        }

        /// <summary>
        /// Camera on the orbit, swung round your ship; turned so that your ship and the enemy stand on opposite sides of the
        /// frame, and down just enough to see your ship at <see cref="shipScreenY"/>.
        /// </summary>
        CameraPose Place(CameraContext ctx, float yaw, float pitchDeg, float dist, float side)
        {
            Vector3 me = ctx.Ship.position + pivotOffset;
            float tanV = Mathf.Tan(ctx.BaseFov * 0.5f * Mathf.Deg2Rad), tanH = tanV * ctx.Aspect;
            float sign = side < 0f ? -1f : 1f;
            float shipAngle = Mathf.Atan(Mathf.Abs(side) * sideReach * tanH);
            float enemyAngle = Mathf.Atan(Mathf.Abs(side) * enemyReach * tanH);

            // The camera swings round your ship, keeping its distance, until the two ships are both offsets apart
            // as seen from it. Measured from the enemy's bearing without the look round, so a look turns it all
            // round your ship as one
            float swing = ctx.Target != null ? Swing(ctx, yaw - lookYaw, dist * Mathf.Cos(pitchDeg * Mathf.Deg2Rad),
                                                     sign, shipAngle + enemyAngle) : 0f;
            float orbitYaw = yaw - sign * swing * Mathf.Rad2Deg;
            // Your ship lies straight along the orbit: the view turns off her by her offset
            float viewYaw = orbitYaw + sign * shipAngle * Mathf.Rad2Deg;
            Vector3 pos = me + Quaternion.Euler(pitchDeg, orbitYaw, 0f) * new Vector3(0f, 0f, -dist);

            Vector3 toMe = me - pos;
            float downToMe = Mathf.Atan2(-toMe.y, new Vector2(toMe.x, toMe.z).magnitude) * Mathf.Rad2Deg;
            float viewPitch = downToMe + Mathf.Atan((shipScreenY - 0.5f) * 2f * tanV) * Mathf.Rad2Deg;
            return new CameraPose(pos, Quaternion.Euler(viewPitch, viewYaw, 0f), ctx.BaseFov);
        }

        /// <summary>
        /// How far (rad) the camera swings round your ship, towards <paramref name="sign"/>'s side, for your ship and
        /// the enemy to be <paramref name="want"/> apart as seen from it (a far enemy: about as much; a near one: less).
        /// </summary>
        float Swing(CameraContext ctx, float yaw, float level, float sign, float want)
        {
            if (want < 1e-4f) return 0f;
            // The enemy in the orbit's frame (x right, z ahead, from your ship), mirrored so the swing is to +x
            Vector3 v = Quaternion.Euler(0f, -yaw, 0f) * (ctx.Target.transform.position - ctx.Ship.position);
            Vector2 enemy = new Vector2(v.x * sign, v.z);
            float lo = 0f, hi = MaxSwing * Mathf.Deg2Rad;
            if (Apart(hi, level, enemy) < want) return hi;
            for (int i = 0; i < SwingIterations; i++)
            {
                float mid = (lo + hi) * 0.5f;
                if (Apart(mid, level, enemy) < want) lo = mid; else hi = mid;
            }
            return (lo + hi) * 0.5f;
        }

        /// <summary>Angle (rad) from your ship to the enemy as seen from the camera swung <paramref name="swing"/>.</summary>
        static float Apart(float swing, float level, Vector2 enemy)
        {
            float cx = level * Mathf.Sin(swing), cz = -level * Mathf.Cos(swing);
            return Mathf.DeltaAngle(-swing * Mathf.Rad2Deg,
                                    Mathf.Atan2(enemy.x - cx, enemy.y - cz) * Mathf.Rad2Deg) * Mathf.Deg2Rad;
        }

        /// <summary>
        /// The player's pitch, lowered just enough that the enemy's hull (waterline to deck) is inside the frame.
        /// The player's own setting is not changed.
        /// </summary>
        float FitPitch(CameraContext ctx)
        {
            if (ctx.Target == null || EnemyFits(ctx, pitch)) return pitch;
            float lo = minPitch, hi = pitch;
            if (!EnemyFits(ctx, lo)) return lo;
            for (int i = 0; i < 10; i++)
            {
                float mid = (lo + hi) * 0.5f;
                if (EnemyFits(ctx, mid)) lo = mid; else hi = mid;
            }
            return lo;
        }

        bool EnemyFits(CameraContext ctx, float pitchDeg)
        {
            var pose = Place(ctx, curYaw, pitchDeg, curDistance, curShift);
            float deck = ctx.Target.Hull != null ? ctx.Target.Hull.deckY : 2f;
            return InFrameY(pose, ctx, EnemyPoint(ctx, 0f)) && InFrameY(pose, ctx, EnemyPoint(ctx, deck));
        }

        bool InFrameY(in CameraPose pose, CameraContext ctx, Vector3 p)
        {
            Vector3 v = Quaternion.Inverse(pose.rotation) * (p - pose.position);
            if (v.z <= 0.1f) return false;
            float y = 0.5f + 0.5f * v.y / (v.z * Mathf.Tan(pose.fov * 0.5f * Mathf.Deg2Rad));
            return y > enemyMargin && y < 1f - enemyMargin;
        }
    }
}
