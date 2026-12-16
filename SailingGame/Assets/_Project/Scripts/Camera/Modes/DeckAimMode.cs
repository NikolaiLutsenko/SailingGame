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
            // User 2026-12-09: after clearing the rail by 0.8 m still at least 1.5 m too low (hammocks fill the view).
            new ShipSpot { ship = "SantisimaTrinidad", raise = 1.5f },
        };
        [Tooltip("The camera is moved on this far towards the bow from where the shrouds put it, m")]
        public float towardBow = 1f;
        [Tooltip("Field of view across the screen up to 16:9, degrees: all these screens see the same breadth of sea " +
                 "(the height follows the screen; 35° = 20° high on 16:9)")]
        [Range(15f, 80f)] public float horizontalFov = 35f;
        [Tooltip("The same on an ultrawide 21:9 screen (3440×1440), degrees: 55° = 25° high. Between 16:9 and 21:9 it " +
                 "grows evenly, wider still the height stays as on 21:9")]
        [Range(15f, 100f)] public float ultrawideFov = 55f;
        [Tooltip("Where a wider screen still looks closer than 16:9 (its frame is lower in degrees): the camera steps back across the " +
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
            lagYaw = float.NaN;
            lagVel = 0f;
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
            // Following her turns a little late (user 2026-12-14: without the lag it made one queasy), as the free view does
            float shipYaw = ship.eulerAngles.y;
            lagYaw = float.IsNaN(lagYaw) ? shipYaw : Mathf.SmoothDampAngle(lagYaw, shipYaw, ref lagVel, headingLag, Mathf.Infinity, dt);
            Quaternion frame = Quaternion.Euler(0f, Mathf.DeltaAngle(shipYaw, lagYaw), 0f) * Frame(ship);
            Quaternion view = Quaternion.Euler(lookDown + pitch, viewYaw, 0f);
            return new CameraPose(pos, frame * view, VerticalFov(ctx.Aspect));
        }

        const float Standard = 16f / 9f, Ultrawide = 3440f / 1440f;

        /// <summary>
        /// The field of view across a screen of this shape, degrees (#157): <see cref="horizontalFov"/> up to 16:9, evenly
        /// up to <see cref="ultrawideFov"/> at 21:9, wider still the 21:9 height kept.
        /// </summary>
        float AcrossFov(float aspect)
        {
            if (aspect <= Ultrawide) return Mathf.Lerp(horizontalFov, ultrawideFov, Mathf.InverseLerp(Standard, Ultrawide, aspect));
            return 2f * Mathf.Atan(Mathf.Tan(ultrawideFov * 0.5f * Mathf.Deg2Rad) * aspect / Ultrawide) * Mathf.Rad2Deg;
        }

        float TanHalfHeight(float aspect) => Mathf.Tan(AcrossFov(aspect) * 0.5f * Mathf.Deg2Rad) / Mathf.Max(aspect, 0.1f);

        /// <summary>The camera's vertical field of view that gives <see cref="AcrossFov"/> across this screen.</summary>
        float VerticalFov(float aspect) => 2f * Mathf.Atan(TanHalfHeight(aspect)) * Mathf.Rad2Deg;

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

        /// <summary>Over to a side (+1 the +x one) as a long push flips (the pad's wheel, #155); there already — nothing.</summary>
        public void FlipTo(float to)
        {
            if (flipT < 1f || Mathf.Sign(to) == side) return;
            float dir = yaw >= 0f ? 1f : -1f;   // round the way the view leans
            flipFrom = side * 90f + yaw + Mathf.Sign(yaw) * PushTurn(push);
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
        const float headingLag = 0.6f;   // s the deck view lags behind her turns (the free view: FreeMode.headingLag, 1.2)
        float lagYaw = float.NaN, lagVel;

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
        /// coming down to the rail, stand at one edge of the frame. Then (the anchor and the ship's own correction
        /// included) slid along the deck until every mast's real trunk stands <see cref="mastClear"/> beyond the frame.
        /// </summary>
        Vector3 FindSpot(CameraContext ctx)
        {
            Transform ship = ctx.Ship;
            Transform anchor = ship.Find(AnchorName);
            ShipHull hull = ctx.Hull;
            float zMin = hull != null ? hull.zMin : -20f, zMax = hull != null ? hull.zMax : 20f;
            float mid = (zMin + zMax) * 0.5f;
            // A frame lower (in degrees) than on 16:9 shows everything closer up (zoom): stepping back from the rail by
            // that much keeps the rail and the shrouds as big in the frame as on 16:9. None at the 55° of 21:9
            float zoom = Mathf.Max(1f, TanHalfHeight(Standard) / TanHalfHeight(Mathf.Max(ctx.Aspect, Standard)));
            float halfMid = hull != null ? hull.HalfWidthAt(mid) : 5f;
            stepBack = Mathf.Min(halfMid * (zoom - 1f) * wideStepBack, halfMid * wideStepBackMax);

            float centre = hull != null ? hull.centerX : 0f;
            float deck = hull != null ? hull.deckY : 2f;
            float bow = hull != null ? hull.bowSign : 1f;
            ship.TryGetComponent(out ShipHitZones zones);
            // The masts' real trunks (2026-12-13, #136: the hit zones put a mast at its lowest yard, which hangs 0.9–1.6 m
            // before the trunk, and the camera stood 0.4 m from the real one)
            FindTrunks(ship, zones, deck + eyeHeight);

            Vector3 spot;
            float raise = 0f, shiftBow = 0f;
            if (perShip != null)
                foreach (var s in perShip)
                    if (!string.IsNullOrEmpty(s.ship) && ship.name.Contains(s.ship)) { raise = s.raise; shiftBow = s.towardBow; break; }
            if (anchor != null) spot = ship.InverseTransformPoint(anchor.position);
            else
            {
                float z = mid;
                if (trunks.Count > 0)
                {
                    float mast = trunks[0].y;
                    foreach (var t in trunks)
                        if (Mathf.Abs(t.y - mid) < Mathf.Abs(mast - mid)) mast = t.y;
                    // The rail at the mast seen shroudEdge of the half-width off the view's centre (from where the camera
                    // stands across the deck)
                    float half = (hull != null ? hull.HalfWidthAt(mast) : 5f) + stepBack;
                    float off = half * Mathf.Tan(AcrossFov(ctx.Aspect) * 0.5f * Mathf.Deg2Rad * shroudEdge);
                    z = mast + (mid >= mast ? off : -off);
                }
                z += bow * (towardBow + shiftBow);
                spot = new Vector3(centre, deck + eyeHeight, z);
            }
            float zWanted = spot.z;
            searchZones = zones;
            searchDeck = deck;
            searchRaise = raise;
            searchAnchorY = anchor != null ? spot.y : float.NaN;
            searchCtx = ctx;
            searchSpot = spot;
            FindGuns(ship);
            // The masts and the guns last, after every correction: the spot slides along the deck (its middle part) to
            // the nearest place where every trunk stands mastClear beyond the frame's edge and no gun near by lies in the
            // frame, on either side
            float reach = hull != null ? (zMax - zMin) * 0.3f : 12f;
            spot.z = ClearSpot(ctx, spot, mid - reach, mid + reach);
            if (anchor == null)
            {
                spot.y = EyeAt(spot.z, out float railTop);
                LastReport = $"eyes {spot.y:F2} m (deck {deck:F2} + {eyeHeight:F1}, rail top {railTop:F2} + " +
                             $"{railClearance:F1}, own raise {raise:+0.0;-0.0;0})";
            }
            else LastReport = $"anchor {AnchorName}, eyes {spot.y:F2} m";
            // The report with the trunks at the final eye height
            FindTrunks(ship, zones, spot.y);
            float clear = ClearAngle(ctx, spot, spot.z, out float nearDist, out float nearZ);
            string yardMast = "";
            if (zones != null && zones.Masts.Count > 0 && !float.IsNaN(nearZ))
            {
                float best = zones.Masts[0].z;
                foreach (var m in zones.Masts) if (Mathf.Abs(m.z - nearZ) < Mathf.Abs(best - nearZ)) best = m.z;
                yardMast = $", hit zones put it at {best:F2}";
            }
            LastReport = $"{LastReport}, {spot.z:F1} m along, {stepBack:F1} m back from the side (screen {ctx.Aspect:F2}), " +
                         $"moved {spot.z - zWanted:+0.0;-0.0;0} m along to keep the masts {mastClear:F0}° outside the " +
                         $"frame; nearest trunk ({trunkSource}) at {nearZ:F2} m along{yardMast}: {nearDist:F1} m away, " +
                         $"{clear:F0}° beyond the frame's edge; guns within {GunRange:F0} m reach " +
                         $"{GunIntrusion(ctx, spot, spot.z, spot.y, out int gunCount, out string gunNote) * 100f:F0}% up the " +
                         $"frame, {gunCount} of {guns.Count} above {GunStrip * 100f:F0}%{gunNote}";
            Debug.Log($"[Camera] deck view on {ship.name}: {LastReport}");
            return spot;
        }

        /// <summary>The last spot's report (the log line without the ship's name; the deck-aim capture logs it per shot).</summary>
        public string LastReport { get; private set; } = "";

        // The standing masts' trunks at the eye height being checked: x = across, y = along (ship space)
        readonly System.Collections.Generic.List<Vector2> trunks = new System.Collections.Generic.List<Vector2>();
        string trunkSource = "none";

        /// <summary>
        /// Where each standing mast's trunk passes the height <paramref name="eyeY"/>, ship space: along the mast's own
        /// axis (its pivot's up, the rake with it) from <see cref="ShipMasts"/>; without them the hit zones' masts.
        /// </summary>
        void FindTrunks(Transform ship, ShipHitZones zones, float eyeY)
        {
            trunks.Clear();
            trunkSource = "none";
            if (ship.TryGetComponent(out ShipMasts masts) && masts.masts != null)
                for (int i = 0; i < masts.masts.Length; i++)
                {
                    var m = masts.masts[i];
                    if (m == null || m.pivot == null || masts.IsDown(i)) continue;
                    Vector3 p = ship.InverseTransformPoint(m.pivot.position);
                    Vector3 up = ship.InverseTransformDirection(m.pivot.up);
                    if (up.y < 0f) up = -up;
                    if (up.y > 0.2f) p += up * ((eyeY - p.y) / up.y);
                    trunks.Add(new Vector2(p.x, p.z));
                    trunkSource = "masts";
                }
            if (trunks.Count > 0 || zones == null) return;
            float centre = ship.TryGetComponent(out ShipHull hull) ? hull.centerX : 0f;
            foreach (var m in zones.Masts) trunks.Add(new Vector2(centre, m.z));
            if (trunks.Count > 0) trunkSource = "hit zones";
        }

        /// <summary>
        /// How far (degrees) the nearest trunk's edge stands beyond the frame's edge, the camera at <paramref name="z"/>
        /// looking straight out over either side (the worst of the two; a trunk at or behind the camera's own line is
        /// beside it, the angle measured from the view's axis). Negative = a trunk in the frame; -90 = the eye inside
        /// or touching one.
        /// </summary>
        float ClearAngle(CameraContext ctx, Vector3 spot, float z, out float nearDist, out float nearZ)
        {
            float centre = ctx.Hull != null ? ctx.Hull.centerX : 0f;
            float off = Mathf.Abs(spot.x - centre) - stepBack;   // the eye's distance across from the centre, toward the side looked over
            float worst = 90f;
            nearDist = float.PositiveInfinity;
            nearZ = float.NaN;
            float halfFov = AcrossFov(ctx.Aspect) * 0.5f;
            for (int s = -1; s <= 1; s += 2)
            {
                float camX = centre + s * off;
                foreach (var t in trunks)
                {
                    float fwd = (t.x - camX) * s, lat = Mathf.Abs(t.y - z);
                    float dist = Mathf.Sqrt(fwd * fwd + lat * lat);
                    float a;
                    if (dist < mastRadius + MinMastGap) a = -90f;
                    else a = Mathf.Atan2(lat, fwd) * Mathf.Rad2Deg - Mathf.Asin(Mathf.Min(1f, mastRadius / dist)) * Mathf.Rad2Deg - halfFov;
                    worst = Mathf.Min(worst, a);
                    if (dist < nearDist) { nearDist = dist; nearZ = t.y; }
                }
            }
            return worst;
        }

        /// <summary>The eye keeps at least this far off a trunk's surface, m (the near clip and the eye's own width).</summary>
        const float MinMastGap = 0.4f;

        // What the spot search reads (set by FindSpot)
        ShipHitZones searchZones;
        float searchDeck, searchRaise, searchAnchorY;

        CameraContext searchCtx;
        Vector3 searchSpot;

        /// <summary>
        /// The eyes' height at <paramref name="z"/>: deck + <see cref="eyeHeight"/>, at least <see cref="railClearance"/>
        /// over the side's top within <see cref="railSpan"/> fore and aft (<paramref name="railTop"/>, its highest), plus
        /// the ship's own raise; the anchor's own height if there is one.
        /// </summary>
        float EyeAt(float z, out float railTop)
        {
            railTop = float.NaN;
            if (!float.IsNaN(searchAnchorY)) return searchAnchorY;
            // deckY is one figure per ship (on the frigate it is the gun deck under her gangways), and a high side with
            // hammocks on it fills the whole frame
            float eye = searchDeck + eyeHeight;
            if (searchZones != null)
                for (float dz = -railSpan; dz <= railSpan + 0.01f; dz += railSpan)
                {
                    float rail = searchZones.RailTopAt(z + dz);
                    if (float.IsNaN(rail)) continue;
                    railTop = float.IsNaN(railTop) ? rail : Mathf.Max(railTop, rail);
                    eye = Mathf.Max(eye, rail + railClearance);
                }
            return eye + searchRaise;
        }

        // The guns' barrels, breech to muzzle, ship space
        // The guns' barrels, breech to muzzle, ship space, and the barrel's radius at the breech
        readonly System.Collections.Generic.List<(Vector3 a, Vector3 b, float r)> guns = new System.Collections.Generic.List<(Vector3, Vector3, float)>();

        void FindGuns(Transform ship)
        {
            guns.Clear();
            if (!ship.TryGetComponent(out ShipCannons cannons) || cannons.cannons == null) return;
            foreach (var c in cannons.cannons)
                if (c != null && c.pivot != null)
                    guns.Add((ship.InverseTransformPoint(c.pivot.position), ship.InverseTransformPoint(c.MuzzlePosition),
                              Mathf.Max(0.15f, c.muzzleRadius * 1.6f)));
        }

        /// <summary>A gun this near (m, level) lying in the frame spoils it (2026-12-13, #136: a barrel over the lower middle
        /// of the frigate's frame); farther ones are small.</summary>
        const float GunRange = 15f;
        /// <summary>...and it must stand this far (degrees) outside the frame's side edges.</summary>
        const float GunClear = 3f;
        /// <summary>A gun in the frame no higher than this part of the frame's height above its bottom is let be (a
        /// muzzle's tip beside the side's strip); higher, it spoils the frame.</summary>
        public const float GunStrip = 0.08f;

        /// <summary>
        /// How high the guns within <see cref="GunRange"/> reach into the frame from <paramref name="z"/> at eye height
        /// <paramref name="eye"/>, over either side (the worse of the two): the highest point of a barrel (its top, the
        /// breech to the muzzle) in front of the camera and within the frame across (plus <see cref="GunClear"/>), as a
        /// part of the frame's height above its bottom edge; 0 = none in the frame. <paramref name="count"/> = the guns
        /// reaching above <see cref="GunStrip"/>.
        /// </summary>
        float GunIntrusion(CameraContext ctx, Vector3 spot, float z, float eye, out int count, out string note)
        {
            note = "";
            count = 0;
            if (guns.Count == 0) return 0f;
            ShipHull hull = ctx.Hull;
            float centre = hull != null ? hull.centerX : 0f;
            float off = Mathf.Abs(spot.x - centre) - stepBack;
            float across = Mathf.Tan((AcrossFov(ctx.Aspect) * 0.5f + GunClear) * Mathf.Deg2Rad);
            float tanHalf = Mathf.Tan(VerticalFov(ctx.Aspect) * 0.5f * Mathf.Deg2Rad);
            float worst = 0f;
            for (int s = -1; s <= 1; s += 2)
            {
                float camX = centre + s * off;
                int n = 0;
                foreach (var (a, b, r) in guns)
                {
                    float gunTop = 0f;
                    for (int k = 0; k <= 4; k++)
                    {
                        Vector3 p = Vector3.Lerp(a, b, k / 4f);
                        float fwd = (p.x - camX) * s, lat = Mathf.Abs(p.z - z);
                        if (fwd < 0.3f || fwd * fwd + lat * lat > GunRange * GunRange || lat > fwd * across) continue;
                        // the barrel's top: its angle below level, then where that is on the screen
                        float below = Mathf.Atan((eye - p.y - r) / fwd) * Mathf.Rad2Deg;
                        float ndc = -Mathf.Tan((below - lookDown) * Mathf.Deg2Rad) / tanHalf;   // -1 = the bottom edge
                        gunTop = Mathf.Max(gunTop, Mathf.Clamp01((1f + ndc) * 0.5f));
                    }
                    if (gunTop > GunStrip)
                    {
                        n++;
                        if (gunTop > worst) note = $" (the worst {gunTop * 100f:F0}% of the frame high, at {Vector3.Lerp(a, b, 0.5f).z:F1} m along)";
                    }
                    worst = Mathf.Max(worst, gunTop);
                }
                count = Mathf.Max(count, n);
            }
            return worst;
        }

        /// <summary>
        /// The spot along the ship nearest <paramref name="spot"/>.z, within <paramref name="zLo"/>..<paramref name="zHi"/>,
        /// where every trunk stands at least <see cref="mastClear"/> beyond the frame's edge and no gun near by lies in the
        /// frame, from either side's view; none — the nearest clear of the masts alone; none either — the clearest of
        /// the masts.
        /// </summary>
        float ClearSpot(CameraContext ctx, Vector3 spot, float zLo, float zHi)
        {
            if (trunks.Count == 0 && guns.Count == 0) return spot.z;
            bool Masts(float z) => trunks.Count == 0 || ClearAngle(ctx, spot, z, out _, out _) >= mastClear;
            float Guns(float z) => GunIntrusion(ctx, spot, z, EyeAt(z, out _), out _, out _);
            if (Masts(spot.z) && Guns(spot.z) <= GunStrip) return spot.z;
            // both clear: the nearest; else clear of the masts with the guns reaching least into the frame (the
            // nearest of those); else the clearest of the masts
            float both = float.NaN, leastGun = float.NaN, leastGunH = float.PositiveInfinity;
            float clearest = spot.z, bestClear = float.NegativeInfinity;
            const float Step = 0.05f;
            for (float z = zLo; z <= zHi + 1e-3f; z += Step)
            {
                float gap = Mathf.Abs(z - spot.z);
                float c = trunks.Count == 0 ? 90f : ClearAngle(ctx, spot, z, out _, out _);
                if (c < mastClear)
                {
                    if (c > bestClear) { bestClear = c; clearest = z; }
                    continue;
                }
                float g = Guns(z);
                if (g <= GunStrip)
                {
                    if (float.IsNaN(both) || gap < Mathf.Abs(both - spot.z)) both = z;
                }
                else if (g < leastGunH - 0.005f || (g < leastGunH + 0.005f && gap < Mathf.Abs(leastGun - spot.z)))
                {
                    leastGunH = Mathf.Min(leastGunH, g);
                    leastGun = z;
                }
            }
            return !float.IsNaN(both) ? both : !float.IsNaN(leastGun) ? leastGun : clearest;
        }
    }
}
