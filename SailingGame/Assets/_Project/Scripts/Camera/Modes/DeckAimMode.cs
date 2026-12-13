using System;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.CameraControl
{
    /// <summary>
    /// Aiming from the deck: the camera stands on your ship's centre line at eye height beside her middle mast, and
    /// looks straight out over the side nearer the way the camera faced, a little down, with a narrow field of view
    /// fixed across the screen (wide screens see less height, not more breadth) — that mast's shrouds at one edge of
    /// the frame. It rides the ship's heave in full but only part of her
    /// roll and pitch. Wheel button + mouse: a look within the side, which stays where it is left; pushed on past
    /// the side's edge it turns on round over the deck to the other side's beam (1 s).
    /// A child of the ship named <see cref="AnchorName"/> sets the spot by hand.
    /// </summary>
    [Serializable]
    public class DeckAimMode
    {
        /// <summary>Name of an optional child of the ship that sets the camera's spot (its x is mirrored per side).</summary>
        public const string AnchorName = "DeckCameraAnchor";

        [Header("Place")]
        [Tooltip("Eye height above the deck, m")]
        public float eyeHeight = 2f;
        [Tooltip("The eyes stand at least this far above the top of the side (rail, hammock nettings) beside the " +
                 "spot, m: the side must not hide the water")]
        public float railClearance = 0.8f;
        [Tooltip("The side is checked this far towards the bow and the stern from the spot too, m")]
        public float railSpan = 2f;

        /// <summary>A ship's own correction of the camera's spot (her hull, rails and hammocks are her own).</summary>
        [Serializable]
        public struct ShipSpot
        {
            [Tooltip("The ship's object name contains this (e.g. SantisimaTrinidad)")]
            public string ship;
            [Tooltip("The eyes this much higher than the rule above gives, m (may be negative)")]
            public float raise;
            [Tooltip("...and moved this far towards the bow, m (negative = towards the stern)")]
            public float towardBow;
        }

        [Tooltip("Per ship corrections of the spot, on top of eye height and rail clearance (read when the view is entered)")]
        public ShipSpot[] perShip =
        {
            // User 2026-12-09: after clearing the rail by 0.8 m still at least 1.5 m too low (hammocks fill the view)
            new ShipSpot { ship = "SantisimaTrinidad", raise = 1.5f },
        };
        [Tooltip("The camera is moved on this far towards the bow from where the shrouds put it, m")]
        public float towardBow = 1f;
        [Tooltip("Field of view across the screen, degrees: every screen shape sees the same breadth of sea (the " +
                 "height follows the screen; 35° = 20° high on 16:9)")]
        [Range(15f, 80f)] public float horizontalFov = 35f;
        [Tooltip("Screens wider than 16:9 see the same breadth, so they look closer: the camera steps back across the " +
                 "deck from the side it looks over, this share of the way that keeps the near rail as big as on 16:9 " +
                 "(1 = all of it, 0 = stays on the centre line)")]
        [Range(0f, 1.5f)] public float wideStepBack = 1f;
        [Tooltip("...but never past this share of the deck's half-width beyond the centre line")]
        [Range(0f, 1f)] public float wideStepBackMax = 0.7f;
        [Tooltip("Stepped back off the centre line the camera sees the masts beside it: it moves along the ship until " +
                 "every mast stands at least this far outside the frame's edge, degrees (that much look round before " +
                 "one shows)")]
        [Range(0f, 45f)] public float mastClear = 15f;
        [Tooltip("A mast's radius at eye height for that check, m")]
        public float mastRadius = 0.6f;
        [Tooltip("The nearest mast's shrouds stand this far off the frame's centre, part of the half-width (the " +
                 "camera is put along the ship to get it)")]
        [Range(0.3f, 1f)] public float shroudEdge = 0.85f;
        [Tooltip("The view looks this far below level, degrees")]
        public float lookDown = 3f;
        [Tooltip("How much of the ship's roll and pitch the camera follows (its heave it follows in full)")]
        [Range(0f, 1f)] public float tilt = 0.3f;

        [Header("Look round")]
        [Tooltip("Degrees per pixel of mouse movement while the wheel button is held")]
        public float lookSensitivity = 0.15f;
        [Tooltip("The look turns this far either way from abeam, degrees")]
        public float lookYaw = 60f;
        [Tooltip("Up and down from the base view, degrees (x = down, y = up)")]
        public Vector2 lookPitch = new Vector2(15f, 10f);
        [Tooltip("Past the edge the view still turns on, stiffly, to the bow or stern line: this many degrees of " +
                 "mouse take it there (the rest of the way, 30° at a ±60° look, is 2x stiffer), then it flips")]
        public float flipPush = 60f;
        [Tooltip("Seconds the view takes to settle back to the edge when a push stops short of a flip")]
        public float pushSettleTime = 0.25f;
        [Tooltip("Seconds the flip to the other side takes: the camera turns on round over the deck and crosses it")]
        public float flipTime = 1f;

        [Header("Feel")]
        [Tooltip("Shake here is this many times the free view's (the guns go off right under you)")]
        public float shakeScale = 3f;

        Vector3 spot;           // ship space; x is for the +x side (mirrored for the other)
        float stepBack;         // m across the deck away from the side looked over (wide screens, see wideStepBack)
        float side = 1f;        // +1 = the ship's +x side
        float yaw, pitch;       // yaw within the side, ±lookYaw
        float push, pushVel;    // mouse degrees pushed on past the edge yaw is at (see PushTurn)
        float flipFrom, flipTo, flipT = 1f;   // view yaw across the flip, degrees; progress 0..1

        /// <summary>
        /// Onto the deck: finds the spot and takes the side nearer <paramref name="facing"/> (the way the camera
        /// looked).
        /// </summary>
        public void Enter(CameraContext ctx, Vector3 facing)
        {
            spot = FindSpot(ctx);
            Quaternion frame = Frame(ctx.Ship);
            Vector3 right = frame * Vector3.right;
            side = Vector3.Dot(new Vector3(facing.x, 0f, facing.z), right) >= 0f ? 1f : -1f;
            yaw = pitch = push = pushVel = 0f;
            flipT = 1f;
        }

        public CameraPose Tick(CameraContext ctx, in CameraInputFrame input, float dt)
        {
            if (flipT < 1f) flipT = Mathf.Min(1f, flipT + dt / Mathf.Max(flipTime, 0.01f));
            else if (input.look) Look(input.lookDelta);
            else
            {
                // A push that stopped short of a flip eases back to the edge
                push = Mathf.SmoothDamp(push, 0f, ref pushVel, pushSettleTime, Mathf.Infinity, dt);
            }

            // Read after the input: a flip that starts this frame starts from where the view was
            bool flipping = flipT < 1f;
            // Flipping: the view turns on the way it was pushed and the camera crosses the deck with it
            float s = Mathf.SmoothStep(0f, 1f, flipT);
            float viewYaw = flipping ? Mathf.Lerp(flipFrom, flipTo, s)
                                     : side * 90f + yaw + Mathf.Sign(yaw) * PushTurn(push);
            float across = flipping ? Mathf.Lerp(-side, side, s) : side;

            Transform ship = ctx.Ship;
            Vector3 local = new Vector3(Mirror(ctx, spot.x, across), spot.y, spot.z);
            Vector3 pos = ship.TransformPoint(local);
            Quaternion view = Quaternion.Euler(lookDown + pitch, viewYaw, 0f);
            return new CameraPose(pos, Frame(ship) * view, VerticalFov(ctx.Aspect));
        }

        /// <summary>The camera's vertical field of view that gives <see cref="horizontalFov"/> across this screen.</summary>
        float VerticalFov(float aspect) =>
            2f * Mathf.Atan(Mathf.Tan(horizontalFov * 0.5f * Mathf.Deg2Rad) / Mathf.Max(aspect, 0.1f)) * Mathf.Rad2Deg;

        /// <summary>
        /// The look round within the side. Pushed on past its edge the view still turns, stiffly, on to the bow or
        /// stern line; a long enough push flips to the other side. Turned back, the view comes
        /// back at once, one for one.
        /// </summary>
        void Look(Vector2 delta)
        {
            float d = delta.x * lookSensitivity;
            pushVel = 0f;
            pitch = Mathf.Clamp(pitch - delta.y * lookSensitivity, -lookPitch.y, lookPitch.x);
            float dir = Mathf.Sign(yaw);
            if (push > 0f && d * dir < 0f)
            {
                // Back out of a push: the view turns back by d from where it shows
                float turn = PushTurn(push) - Mathf.Abs(d);
                if (turn > 0f) push = PushFor(turn);
                else { push = 0f; yaw = dir * (lookYaw + turn); }
            }
            else if (push > 0f) push += Mathf.Abs(d);
            else
            {
                yaw += d;
                push = Mathf.Max(0f, Mathf.Abs(yaw) - lookYaw);
                yaw = Mathf.Clamp(yaw, -lookYaw, lookYaw);
            }
            if (push < flipPush) return;
            // Flip: turn on the way it was pushed, round over the deck to the other beam. It lands abeam, a whole
            // look and push short of flipping back, so it can't bounce at the edge
            dir = Mathf.Sign(yaw);
            flipFrom = side * 90f + yaw + dir * PushTurn(push);
            side = -side;
            flipTo = flipFrom + dir * Mathf.Repeat(dir * (side * 90f - flipFrom), 360f);
            flipT = 0f;
            yaw = push = 0f;
        }

        /// <summary>
        /// How far past the edge (deg) a push turns the view: evenly stiff (flipPush of mouse for the room left), so
        /// at the flip it points exactly along the ship.
        /// </summary>
        float PushTurn(float pushed) => PushRoom * Mathf.Clamp01(pushed / Mathf.Max(flipPush, 0.01f));

        /// <summary>The push that turns the view <paramref name="turn"/> past the edge (inverse of PushTurn).</summary>
        float PushFor(float turn) => PushRoom > 0f ? turn / PushRoom * flipPush : 0f;

        /// <summary>Room past the edge to the bow / stern line, degrees.</summary>
        float PushRoom => Mathf.Max(0f, 90f - lookYaw);

        /// <summary>The ship's level heading with part of her roll and pitch.</summary>
        Quaternion Frame(Transform ship)
        {
            Vector3 fwd = ship.forward;
            fwd.y = 0f;
            Quaternion level = fwd.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(fwd) : Quaternion.identity;
            Quaternion lean = Quaternion.Inverse(level) * ship.rotation;
            return level * Quaternion.Slerp(Quaternion.identity, lean, tilt);
        }

        /// <summary>The spot's x put on a side: <paramref name="across"/> +1 / -1 = the +x / -x side, between = crossing.</summary>
        float Mirror(CameraContext ctx, float x, float across)
        {
            float centre = ctx.Hull != null ? ctx.Hull.centerX : 0f;
            return centre + across * (Mathf.Abs(x - centre) - stepBack);
        }

        /// <summary>
        /// The camera's spot in ship space: the anchor if there is one, else on the centre line at eye height, beside
        /// the mast nearest the middle of the hull (towards the middle), just so far from it that the mast's shrouds,
        /// coming down to the rail, stand at one edge of the frame.
        /// </summary>
        Vector3 FindSpot(CameraContext ctx)
        {
            Transform ship = ctx.Ship;
            Transform anchor = ship.Find(AnchorName);
            ShipHull hull = ctx.Hull;
            float zMin = hull != null ? hull.zMin : -20f, zMax = hull != null ? hull.zMax : 20f;
            float mid = (zMin + zMax) * 0.5f;
            // A screen wider than 16:9 shows the same breadth closer up (zoom = aspect / 16:9): stepping back from
            // the rail by that much keeps the rail and the shrouds as big in the frame as on 16:9
            float zoom = Mathf.Max(1f, ctx.Aspect / (16f / 9f));
            float halfMid = hull != null ? hull.HalfWidthAt(mid) : 5f;
            stepBack = Mathf.Min(halfMid * (zoom - 1f) * wideStepBack, halfMid * wideStepBackMax);
            if (anchor != null) return ship.InverseTransformPoint(anchor.position);

            float z = mid;
            float centre = hull != null ? hull.centerX : 0f;
            float deck = hull != null ? hull.deckY : 2f;
            if (ship.TryGetComponent(out ShipHitZones zones) && zones.Masts.Count > 0)
            {
                float mast = zones.Masts[0].z;
                foreach (var m in zones.Masts)
                    if (Mathf.Abs(m.z - mid) < Mathf.Abs(mast - mid)) mast = m.z;
                // The rail at the mast seen shroudEdge of the half-width off the view's centre (from where the camera
                // stands across the deck)
                float half = (hull != null ? hull.HalfWidthAt(mast) : 5f) + stepBack;
                float off = half * Mathf.Tan(horizontalFov * 0.5f * Mathf.Deg2Rad * shroudEdge);
                z = mast + (mid >= mast ? off : -off);
            }
            float bow = hull != null ? hull.bowSign : 1f;
            z += bow * towardBow;
            float zBeforeMasts = z;
            if (zones != null) z = ClearOfMasts(zones, z, mid);
            // The eyes clear the side beside the spot: deckY is one figure per ship (on the frigate it is the gun
            // deck under her gangways), and a high side with hammocks on it fills the whole frame
            float eye = deck + eyeHeight, railTop = float.NaN;
            if (ship.TryGetComponent(out ShipHitZones hz))
                for (float dz = -railSpan; dz <= railSpan + 0.01f; dz += railSpan)
                {
                    float rail = hz.RailTopAt(z + dz);
                    if (float.IsNaN(rail)) continue;
                    railTop = float.IsNaN(railTop) ? rail : Mathf.Max(railTop, rail);
                    eye = Mathf.Max(eye, rail + railClearance);
                }
            float raise = 0f;
            if (perShip != null)
                foreach (var s in perShip)
                    if (!string.IsNullOrEmpty(s.ship) && ship.name.Contains(s.ship))
                    {
                        raise = s.raise;
                        eye += s.raise;
                        z += bow * s.towardBow;
                        break;
                    }
            Debug.Log($"[Camera] deck view on {ship.name}: eyes {eye:F2} m (deck {deck:F2} + {eyeHeight:F1}, rail top " +
                      $"{railTop:F2} + {railClearance:F1}, own raise {raise:+0.0;-0.0;0}), {z:F1} m along, " +
                      $"{stepBack:F1} m back from the side (screen {ctx.Aspect:F2}), moved {z - zBeforeMasts:+0.0;-0.0;0} m " +
                      $"along to keep the masts {mastClear:F0}° outside the frame");
            return new Vector3(centre, eye, z);
        }

        /// <summary>
        /// Stepped back off the centre line, the masts (on it) stand beside the camera, not behind it: moves the spot
        /// along the ship, away from any mast whose trunk comes within <see cref="mastClear"/> of the frame's edge.
        /// </summary>
        float ClearOfMasts(ShipHitZones zones, float z, float mid)
        {
            float dx = stepBack;
            if (dx < 0.01f || zones.Masts.Count == 0) return z;
            float a = Mathf.Min(85f, horizontalFov * 0.5f + mastClear) * Mathf.Deg2Rad;
            // The trunk's edge at angle a off the view's axis: |dz| ≥ dx·tan(a) + r / cos(a)
            float need = dx * Mathf.Tan(a) + mastRadius / Mathf.Cos(a);
            for (int pass = 0; pass < 4; pass++)
            {
                bool moved = false;
                foreach (var m in zones.Masts)
                {
                    float dz = z - m.z;
                    if (Mathf.Abs(dz) >= need - 1e-3f) continue;
                    // Away from the mast on the side the spot already is; right on it, towards the hull's middle
                    float dir = Mathf.Abs(dz) > 1e-3f ? Mathf.Sign(dz) : (mid >= m.z ? 1f : -1f);
                    z = m.z + dir * need;
                    moved = true;
                }
                if (!moved) break;
            }
            return z;
        }
    }
}
