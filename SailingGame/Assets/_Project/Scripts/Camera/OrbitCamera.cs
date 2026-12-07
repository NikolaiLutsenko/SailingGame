using SailingGame.Combat;
using SailingGame.Ocean;
using SailingGame.Ship;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.CameraControl
{
    /// <summary>
    /// Gameplay camera around the player's ship. Mouse wheel: distance. Up / Down arrows: view angle.
    /// Right mouse button: drag = orbit; a short click = zoom in (narrower view) / back out;
    ///   held — orbit; an enemy kept in the lock zone (central 65%) for 1 s is locked on; locked, dragging the view far
    ///   off the enemy (~35° or out of the zone) lets it go.
    /// Free: follows the ship's heading softly (the angle you set is kept relative to the ship as it turns); the ship
    ///   sits right of the centre, so more sea shows on the left.
    /// Locked: your ship in the lower-left corner, the enemy right of the centre, whatever your ship does; zoomed in,
    ///   the enemy comes up close and only part of your ship shows in the corner. A small bracket marks the enemy.
    /// Shakes a little with your own broadsides and harder when your ship is hit.
    /// </summary>
    public class OrbitCamera : MonoBehaviour
    {
        public Transform target;
        [Tooltip("Point the camera looks at, relative to the target")]
        public Vector3 targetOffset = new Vector3(0f, 6f, 0f);

        [Header("Orbit")]
        [Tooltip("World yaw at start; in Play the camera keeps this angle relative to the ship's heading")]
        public float yaw;
        [Range(-10f, 89f)] public float pitch = 11f;
        [Range(-10f, 89f)] public float minPitch = 2f;
        [Range(-10f, 89f)] public float maxPitch = 80f;
        public float distance = 90f;
        public float minDistance = 15f;
        public float maxDistance = 600f;

        [Header("Default place (after letting a target go)")]
        [Tooltip("Degrees round from astern; + = camera on the port (left) quarter")]
        public float defaultYaw = 35f;
        public float defaultPitch = 14f;
        public float defaultDistance = 70f;

        [Header("Input")]
        public float orbitSensitivity = 0.15f;
        public float zoomSensitivity = 0.12f;
        [Tooltip("Degrees per second for the Up / Down arrows")]
        public float pitchKeySpeed = 35f;
        [Tooltip("Higher = snappier")]
        public float smoothing = 10f;

        [Header("Follow the ship's turns")]
        public bool followHeading = true;
        [Tooltip("How far behind the ship's heading the camera swings, seconds")]
        public float headingLag = 1.2f;

        [Header("Lock-on")]
        [Tooltip("Enemies farther than this (m) are never locked; a locked one this far × 1.5 is let go")]
        public float lockRange = 900f;
        [Tooltip("Part of the screen (centred) the enemy must be in to lock on: 0.45 = middle 45%")]
        [Range(0.05f, 0.8f)] public float lockZone = 0.65f;
        [Tooltip("Seconds the enemy must stay there (without orbiting) to lock on")]
        public float lockDelay = 0.5f;
        [Tooltip("The camera looks this many degrees to the side of the line from your ship to the enemy")]
        public float lockSideAngle = 12f;
        [Tooltip("Orbiting this many degrees away from the enemy lets it go")]
        public float releaseAngle = 35f;
        [Tooltip("Where the camera aims between the ships: 0 = your ship, 1 = the enemy")]
        [Range(0f, 1f)] public float lockPivot = 0.5f;
        [Tooltip("Locked on, the camera stands this much farther back than the closest distance that fits both ships")]
        public float lockDistanceScale = 1.25f;
        [Tooltip("Locked on: where your ship sits on the screen (0..1 from the bottom-left corner)")]
        public Vector2 lockScreenMe = new Vector2(0.25f, 0.27f);
        [Tooltip("Locked on: where the enemy sits on the screen")]
        public Vector2 lockScreenEnemy = new Vector2(0.58f, 0.52f);
        [Tooltip("Locked on: the camera stands this many of your ship's lengths behind her (the mouse wheel scales it)")]
        public float lockBack = 1.0f;
        [Header("Zoom (right mouse click)")]
        [Tooltip("Not locked on: the field of view times this")]
        [Range(0.2f, 1f)] public float zoomFov = 0.42f;
        [Tooltip("Locked and zoomed: the point of your ship kept in the lower corner — on the side facing the enemy, " +
                 "this far forward of the stern, m")]
        public float zoomQuarterFromStern = 4f;
        [Tooltip("... where it sits on the screen when the enemy is to starboard (mirrored when she is to port)")]
        public Vector2 zoomScreenMe = new Vector2(0.14f, 0.16f);
        [Tooltip("... the camera stands at least this far behind that point (across your deck, away from the enemy; " +
                 "farther when it must, to see that point from up high), m")]
        public float zoomBack = 14f;
        [Tooltip("... and at least this high above the deck, m")]
        public float zoomAboveDeck = 20f;
        [Tooltip("Locked and zoomed: where the enemy sits when she is to starboard (mirrored when she is to port)")]
        public Vector2 zoomScreenEnemy = new Vector2(0.68f, 0.55f);
        [Tooltip("Locked and zoomed: the enemy takes about this part of the screen's width")]
        [Range(0.1f, 0.8f)] public float zoomEnemyWidth = 0.4f;
        [Tooltip("Seconds to zoom in / out")]
        public float zoomTime = 0.35f;
        [Header("Right mouse button")]
        [Tooltip("A press shorter than this, without moving the mouse, is a click (zoom in / out), s")]
        public float clickTime = 0.25f;
        [Tooltip("With the right button held, an enemy in the lock zone this long is locked on, s")]
        public float lockHold = 1f;
        [Tooltip("Moving the cursor this many pixels with the button down: not a click (no zoom)")]
        public float dragPixels = 25f;
        [Header("Free camera")]
        [Tooltip("Not locked on: where your ship sits on the screen (0..1 from the bottom-left)")]
        public Vector2 freeScreenShip = new Vector2(0.62f, 0.45f);
        [Tooltip("Height of a ship's mast tops above its waterline, m (kept in frame)")]
        public float shipHeight = 30f;
        [Tooltip("Seconds to swing over when the camera locks on or lets go")]
        public float transitionTime = 1.2f;
        public Color markerColor = new Color(1f, 1f, 1f, 0.55f);

        [Header("Shake")]
        [Tooltip("Shake added by each of your guns firing (0..1 scale)")]
        public float shakePerGun = 0.045f;
        [Tooltip("Shake added when a ball hits your ship")]
        public float shakePerHit = 0.14f;
        [Tooltip("Hits on your ship never shake the camera more than this (a whole broadside hitting home included)")]
        public float maxHitShake = 0.45f;
        public float maxShake = 0.75f;
        [Tooltip("Rotation at full shake, degrees")]
        public float shakeAngle = 1.4f;
        public float shakeFrequency = 16f;
        [Tooltip("Shake fades by this much per second")]
        public float shakeDecay = 1.1f;

        [Header("Water")]
        [Tooltip("Keep the camera at least this high above the waves")]
        public float minHeightAboveWater = 1.5f;

        /// <summary>The enemy the camera is locked on (null = free).</summary>
        public Transform Locked => locked;

        float relYaw, curYaw, curPitch, curDistance;
        float heading, headingVel;
        Vector3 pivotOffset, pivotVel;
        float trauma;
        ShipHull hull;
        ShipCannons cannons;
        GameObject targetShip;
        Camera cam;

        Transform locked, blocked, candidate;
        float zoom, zoomVel, baseFov = -1f;
        bool zoomOn, rmbMoved;
        float rmbDownTime = -1f, lockDrag;
        Vector2 rmbFrom;
        bool RmbHeld, relockAfterRelease;   // let go while the button is held: no new lock until it is released
        /// <summary>The right button is orbiting the camera right now (the aim holds still meanwhile).</summary>
        public bool IsOrbiting { get; private set; }
        float candidateTime, lockDev, sinceSwitch = 99f, lastOrbitTime = -99f, markerAlpha;

        void OnEnable()
        {
            cam = GetComponent<Camera>();
            // A NaN or infinite pixel from any shader would be smeared by the bloom into a white block over half the
            // screen: the camera replaces such pixels before post-processing
            var urp = cam != null ? cam.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>() : null;
            if (urp != null) urp.stopNaN = true;
            if (GetComponent<RigSeeThrough>() == null) gameObject.AddComponent<RigSeeThrough>();
            Bind();
            heading = Heading();
            relYaw = followHeading ? Mathf.DeltaAngle(heading, yaw) : yaw;
            curYaw = yaw;
            curPitch = pitch;
            curDistance = distance;
            pivotOffset = targetOffset;
            CannonballSystem.HitShip += OnHit;
        }

        void OnDisable()
        {
            CannonballSystem.HitShip -= OnHit;
            if (cannons != null) cannons.Fired -= OnFired;
        }

        void Bind()
        {
            if (target == null) return;
            hull = target.GetComponent<ShipHull>();
            var c = target.GetComponent<ShipCannons>();
            if (c != cannons)
            {
                if (cannons != null) cannons.Fired -= OnFired;
                cannons = c;
                if (cannons != null) cannons.Fired += OnFired;
            }
            targetShip = target.gameObject;
        }

        void OnFired(Cannon c) => trauma = Mathf.Min(maxShake, trauma + shakePerGun);

        void OnHit(CannonballSystem.ShipHit h)
        {
            if (h.ship != null && h.ship.gameObject == targetShip && !h.exit)
                trauma = Mathf.Max(trauma, Mathf.Min(maxHitShake, trauma + shakePerHit));
        }

        /// <summary>Compass heading of the ship's bow, degrees.</summary>
        float Heading()
        {
            if (target == null) return 0f;
            Vector3 bow = target.forward * (hull != null ? hull.bowSign : 1f);
            return Mathf.Atan2(bow.x, bow.z) * Mathf.Rad2Deg;
        }

        static float Bearing(Vector3 from, Vector3 to) => Mathf.Atan2(to.x - from.x, to.z - from.z) * Mathf.Rad2Deg;

        void LateUpdate()
        {
            if (target == null) return;
            if (target.gameObject != targetShip) Bind();
            if (cam == null) cam = GetComponent<Camera>();
            float dt = Time.unscaledDeltaTime;
            sinceSwitch += dt;
            ReadInput(dt);
            heading = followHeading ? Mathf.SmoothDampAngle(heading, Heading(), ref headingVel, headingLag, Mathf.Infinity, dt) : 0f;

            if (locked != null && (!locked.gameObject.activeInHierarchy ||
                                   (locked.position - target.position).sqrMagnitude > lockRange * lockRange * 2.25f))
                Release(false);
            if (locked == null) TryLock(dt);

            float wantYaw, wantDistance;
            Vector3 wantPivot;
            if (locked != null)
            {
                Vector3 me = target.position, enemy = locked.position;
                wantYaw = Bearing(me, enemy) + lockDev;
                wantPivot = Vector3.Lerp(Vector3.zero, enemy - me, lockPivot) + targetOffset;
                wantPivot.y = targetOffset.y;
                wantDistance = FitDistance(me + wantPivot, wantYaw, curPitch, enemy) * lockDistanceScale;
            }
            else
            {
                wantYaw = heading + relYaw;
                wantPivot = targetOffset;
                wantDistance = distance;
            }

            // Swings slowly for a while after locking on / letting go, then follows closely
            float rate = Mathf.Lerp(2.5f, smoothing, Mathf.Clamp01(sinceSwitch / transitionTime));
            float t = 1f - Mathf.Exp(-rate * dt);
            curYaw = Mathf.LerpAngle(curYaw, wantYaw, t);
            curPitch = Mathf.Lerp(curPitch, pitch, 1f - Mathf.Exp(-smoothing * dt));
            curDistance = Mathf.Lerp(curDistance, Mathf.Clamp(wantDistance, minDistance, maxDistance), t);
            pivotOffset = Vector3.SmoothDamp(pivotOffset, wantPivot, ref pivotVel, transitionTime * 0.4f, Mathf.Infinity, dt);

            zoom = Mathf.SmoothDamp(zoom, zoomOn ? 1f : 0f, ref zoomVel, Mathf.Max(zoomTime, 0.01f) * 0.5f, Mathf.Infinity, dt);
            if (cam != null)
            {
                if (baseFov < 0f) baseFov = cam.fieldOfView;
                if (locked == null) cam.fieldOfView = baseFov * Mathf.Lerp(1f, zoomFov, zoom);   // locked: set in PlaceLocked
            }
            if (locked != null) PlaceLocked(t);
            else Place(curYaw, curPitch, curDistance);
            Shake(dt);
            markerAlpha = Mathf.MoveTowards(markerAlpha, locked != null ? 1f : 0f, dt * 3f);
        }

        // ------------------------------------------------------------------ lock-on

        /// <summary>Is a ship inside the lock zone (the middle part of the screen)?</summary>
        bool InZone(Transform e)
        {
            if (cam == null || e == null) return false;
            Vector3 v = cam.WorldToViewportPoint(e.position + Vector3.up * (shipHeight * 0.3f));
            float half = lockZone * 0.5f;
            return v.z > 0f && Mathf.Abs(v.x - 0.5f) < half && Mathf.Abs(v.y - 0.5f) < half;
        }

        /// <summary>
        /// With the right button held: the enemy nearest the middle of the screen, inside the lock zone and in range,
        /// is locked on once it has stayed there lockHold seconds (a ring round the cursor fills meanwhile).
        /// </summary>
        void TryLock(float dt)
        {
            Transform best = null;
            if (RmbHeld && !relockAfterRelease && cam != null)
            {
                float bestD = float.MaxValue;
                foreach (var z in ShipHitZones.All)
                {
                    if (z.gameObject == targetShip || !z.gameObject.activeInHierarchy) continue;
                    Transform e = z.transform;
                    if (!InZone(e) || (e.position - target.position).sqrMagnitude > lockRange * lockRange) continue;
                    Vector3 v = cam.WorldToViewportPoint(e.position + Vector3.up * (shipHeight * 0.3f));
                    float d = new Vector2(v.x - 0.5f, v.y - 0.5f).sqrMagnitude;
                    if (d < bestD) { bestD = d; best = e; }
                }
            }
            if (best == null) { candidate = null; candidateTime = 0f; return; }
            if (best != candidate) { candidate = best; candidateTime = 0f; }
            candidateTime += dt;
            if (candidateTime < lockHold) return;

            locked = best;
            candidate = null;
            candidateTime = 0f;
            blocked = null;
            lockDrag = 0f;
            float side = Mathf.DeltaAngle(Bearing(target.position, locked.position), curYaw);
            lockDev = side >= 0f ? lockSideAngle : -lockSideAngle;
            sinceSwitch = 0f;
            Debug.Log($"[Camera] locked on {locked.name} ({Vector3.Distance(target.position, locked.position):F0} m)", this);
        }

        /// <summary>Lets the target go; after the player turned away, back to the default place behind-left.</summary>
        void Release(bool toDefault)
        {
            if (RmbHeld) relockAfterRelease = true;
            lockDrag = 0f;
            blocked = locked;
            locked = null;
            sinceSwitch = 0f;
            if (!toDefault) { relYaw = Mathf.DeltaAngle(heading, curYaw); return; }
            relYaw = defaultYaw;
            pitch = defaultPitch;
            distance = defaultDistance;
        }

        /// <summary>
        /// Smallest distance at which both ships are in frame (hull ends, mast tops) for this pivot, yaw and pitch:
        /// a binary search with the camera's own projection.
        /// </summary>
        float FitDistance(Vector3 pivot, float yawDeg, float pitchDeg, Vector3 enemy)
        {
            if (cam == null) return distance;
            Vector3 me = target.position;
            Vector3 bow = target.forward * (hull != null ? hull.bowSign : 1f);
            float halfLen = hull != null ? hull.Length * 0.6f : 25f;
            Vector3 up = Vector3.up * shipHeight;
            Vector3 eFwd = locked.forward;
            Vector3 p0 = me + bow * halfLen, p1 = me - bow * halfLen, p2 = me + up,
                    p3 = enemy + eFwd * halfLen, p4 = enemy - eFwd * halfLen, p5 = enemy + up;
            Matrix4x4 proj = cam.projectionMatrix;
            Quaternion rot = Quaternion.Euler(pitchDeg, yawDeg, 0f);
            Vector3 back = rot * Vector3.back;

            bool Fits(float d)
            {
                Vector3 pos = pivot + back * d;
                Matrix4x4 vp = proj * Matrix4x4.Inverse(Matrix4x4.TRS(pos, rot, new Vector3(1f, 1f, -1f)));
                return In(vp, p0) && In(vp, p1) && In(vp, p2) && In(vp, p3) && In(vp, p4) && In(vp, p5);
            }

            float lo = Mathf.Max(minDistance, distance * 0.5f), hi = maxDistance;
            if (Fits(lo)) return Mathf.Max(lo, distance);
            if (!Fits(hi)) return hi;
            for (int i = 0; i < 14; i++)
            {
                float mid = (lo + hi) * 0.5f;
                if (Fits(mid)) hi = mid; else lo = mid;
            }
            return hi;
        }

        static bool In(Matrix4x4 vp, Vector3 p)
        {
            Vector4 c = vp * new Vector4(p.x, p.y, p.z, 1f);
            if (c.w <= 0.1f) return false;
            float x = c.x / c.w, y = c.y / c.w;
            return x > -0.88f && x < 0.88f && y > -0.85f && y < 0.82f;
        }

        // ------------------------------------------------------------------ shake, input, placing

        void Shake(float dt)
        {
            if (trauma <= 0f) return;
            float k = trauma * trauma * shakeAngle;
            float time = Time.unscaledTime * shakeFrequency;
            float px = (Mathf.PerlinNoise(time, 0.3f) - 0.5f) * 2f;
            float py = (Mathf.PerlinNoise(1.7f, time) - 0.5f) * 2f;
            float pz = (Mathf.PerlinNoise(time, 5.1f) - 0.5f) * 2f;
            transform.rotation *= Quaternion.Euler(px * k, py * k, pz * k * 0.5f);
            trauma = Mathf.Max(0f, trauma - shakeDecay * dt);
        }

        void ReadInput(float dt)
        {
            var mouse = Mouse.current;
            var keyboard = Keyboard.current;

            if (mouse != null)
            {
                // Right button: a short click (mouse still) = zoom in / out. Held: free camera — it orbits, and an enemy
                // kept in the lock zone for lockHold seconds is locked on (see TryLock); locked — dragging turns the view
                // off the enemy, and far enough (or the enemy out of the zone) lets it go.
                var rmb = mouse.rightButton;
                float now = Time.unscaledTime;
                Vector2 delta = mouse.delta.ReadValue();
                Vector2 cursor = mouse.position.ReadValue();
                if (rmb.wasPressedThisFrame) { rmbDownTime = now; rmbMoved = false; rmbFrom = cursor; }
                IsOrbiting = false;
                RmbHeld = rmb.isPressed && rmbDownTime >= 0f;
                if (RmbHeld)
                {
                    if (!rmbMoved && ((cursor - rmbFrom).magnitude > dragPixels || delta.magnitude > dragPixels * 4f)) rmbMoved = true;
                    if (locked == null)
                    {
                        IsOrbiting = true;
                        lastOrbitTime = now;
                        relYaw += delta.x * orbitSensitivity;
                        pitch -= delta.y * orbitSensitivity;
                    }
                    else
                    {
                        lockDrag += delta.x * orbitSensitivity;
                        pitch -= delta.y * orbitSensitivity;
                        if (Mathf.Abs(lockDrag) > releaseAngle) { Debug.Log($"[Camera] let go of {locked.name}: turned {lockDrag:F0}° away", this); Release(false); }
                        else if (Mathf.Abs(lockDrag) > 3f && !InZone(locked)) { Debug.Log($"[Camera] let go of {locked.name}: out of the lock zone", this); Release(false); }
                    }
                }
                if (rmb.wasReleasedThisFrame && rmbDownTime >= 0f)
                {
                    if (!rmbMoved && now - rmbDownTime <= clickTime) zoomOn = !zoomOn;
                    rmbDownTime = -1f;
                    RmbHeld = false;
                    relockAfterRelease = false;
                }
                // Let go of the button without turning far enough: the view swings back onto the enemy
                if (!RmbHeld) lockDrag = Mathf.Lerp(lockDrag, 0f, 1f - Mathf.Exp(-4f * dt));
                float scroll = mouse.scroll.ReadValue().y;
                // Scroll units differ between setups (±1 or ±120 per notch): only the direction matters
                if (Mathf.Abs(scroll) > 0.01f)
                    distance *= Mathf.Exp(-Mathf.Sign(scroll) * zoomSensitivity);
            }

            if (keyboard != null)
            {
                // W / S are the sails now; camera angle moved to the arrow keys
                if (keyboard.upArrowKey.isPressed) pitch -= pitchKeySpeed * dt;
                if (keyboard.downArrowKey.isPressed) pitch += pitchKeySpeed * dt;
            }

            pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
            distance = Mathf.Clamp(distance, minDistance, maxDistance);
        }

        void Place(float y, float p, float d)
        {
            Vector3 pivot = (target != null ? target.position : Vector3.zero) + pivotOffset;
            Vector3 pos = pivot + Quaternion.Euler(p, y, 0f) * new Vector3(0f, 0f, -d);

            var ocean = OceanFFT.Instance;
            if (ocean != null)
            {
                float water = ocean.GetWaterHeight(pos) + minHeightAboveWater;
                if (pos.y < water) pos.y = water;
            }

            transform.position = pos;
            // The ship off the centre (right of it): the view turns left / up by the matching angles
            float tanV = cam != null ? Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) : 0.4f;
            float tanH = tanV * (cam != null ? cam.aspect : 1.78f);
            float yawOff = Mathf.Atan((freeScreenShip.x - 0.5f) * 2f * tanH) * Mathf.Rad2Deg;
            float pitchOff = Mathf.Atan((freeScreenShip.y - 0.5f) * 2f * tanV) * Mathf.Rad2Deg;
            float free = locked == null ? 1f : 0f;
            // Turned about the world's up and then the camera's own level right axis: the horizon stays level
            Vector3 look = (pivot - pos).normalized;
            float lookYaw = Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg;
            float lookPitch = -Mathf.Asin(Mathf.Clamp(look.y, -1f, 1f)) * Mathf.Rad2Deg;
            Quaternion want = Quaternion.Euler(lookPitch + pitchOff * free, lookYaw - yawOff * free, 0f);
            // Just after letting an enemy go the view swings over instead of jumping
            float swing = Application.isPlaying && sinceSwitch < transitionTime ? 1f - Mathf.Exp(-6f * Time.unscaledDeltaTime) : 1f;
            transform.rotation = Quaternion.Slerp(transform.rotation, want, swing);
        }

        /// <summary>
        /// Locked on: your ship in the lower-left part of the screen, the enemy a little right of the centre.
        /// Zoomed (right click): a low shot along the broadside — from behind one of your guns on the side facing the
        /// enemy, its muzzle in the lower-left corner, the enemy big right of the centre (the view narrows to fit her).
        /// </summary>
        void PlaceLocked(float t)
        {
            if (cam == null) { Place(curYaw, curPitch, curDistance); return; }
            if (baseFov < 0f) baseFov = cam.fieldOfView;
            Vector3 lift = Vector3.up * (shipHeight * 0.2f);
            Vector3 E = locked.position + lift;
            float length = hull != null ? hull.Length : 40f;

            // The usual locked view
            float tanV0 = Mathf.Tan(baseFov * 0.5f * Mathf.Deg2Rad);
            Vector3 M = target.position + lift;
            float span = Vector3.Distance(new Vector3(M.x, 0f, M.z), new Vector3(E.x, 0f, E.z));
            if (span < 1f) { Place(curYaw, curPitch, curDistance); return; }
            float b = Mathf.Min(length * lockBack * (distance / Mathf.Max(defaultDistance, 1f)), span * 0.6f);
            // Mirrored by the side the enemy is on: enemy to starboard — your ship on the left, the enemy on the right;
            // to port — the other way round (it swings over smoothly when she crosses the bow or the stern)
            Vector3 bow = target.forward * (hull != null ? hull.bowSign : 1f);
            bow.y = 0f;
            bow = bow.sqrMagnitude > 1e-4f ? bow.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, bow);
            float across = Vector3.Dot(E - target.position, right);
            if (Mathf.Abs(across) > 0.1f * span) enemySide = Mathf.Sign(across);
            mirror = Mathf.MoveTowards(mirror, enemySide, Time.unscaledDeltaTime * 1.5f);
            Vector2 Mir(Vector2 p) => new Vector2(0.5f + (p.x - 0.5f) * mirror, p.y);
            Frame(M, E, Mir(lockScreenMe), Mir(lockScreenEnemy), b, float.NegativeInfinity, tanV0, out Vector3 pos, out Quaternion rot);
            float fov = baseFov;

            // The zoomed shot: over your own stern toward the enemy — the stern quarter on the side facing her in the
            // lower corner (left when she is to starboard), the enemy big on the other side; high over the deck, and
            // not rolling with the ship (steadier)
            float z = Mathf.SmoothStep(0f, 1f, zoom);
            if (z > 0.001f)
            {
                if (lockedHull == null || lockedHull.transform != locked) lockedHull = locked.GetComponent<ShipHull>();
                float le = lockedHull != null ? lockedHull.Length : length;
                float deck = hull != null ? hull.deckY : 0f;
                float bowSign = hull != null ? hull.bowSign : 1f;
                float sternZ = hull != null ? (bowSign > 0f ? hull.zMin : hull.zMax) : -length * 0.5f;
                float quarterZ = sternZ + bowSign * zoomQuarterFromStern;
                float half = hull != null ? hull.HalfWidthAt(quarterZ) : 4f;
                // Ship-local x of the side facing the enemy (starboard is +x when the bow is +z)
                float sideX = (hull != null ? hull.centerX : 0f) + enemySide * bowSign * half * 0.8f;
                smoothShipY = float.IsNaN(smoothShipY) ? target.position.y : Mathf.Lerp(smoothShipY, target.position.y, 1f - Mathf.Exp(-1.5f * Time.unscaledDeltaTime));
                Vector3 q = target.TransformPoint(new Vector3(sideX, deck + 1f, quarterZ));
                q.y = smoothShipY + deck + 1f;

                // Narrow the view so the enemy takes the asked part of the width (and her masts still fit)
                Vector3 view = E - q;
                float d = Mathf.Max(view.magnitude, 10f);
                Vector3 ef = locked.forward; ef.y = 0f;
                Vector3 vf = view; vf.y = 0f;
                float sin = ef.sqrMagnitude > 1e-4f && vf.sqrMagnitude > 1e-4f ? Mathf.Abs(Vector3.Cross(ef.normalized, vf.normalized).y) : 1f;
                float wide = Mathf.Max(le * sin, le * 0.45f) / d;               // her width, radians
                float tanH = Mathf.Tan(wide * 0.5f / Mathf.Max(zoomEnemyWidth, 0.05f));
                float tanV = Mathf.Max(tanH / Mathf.Max(cam.aspect, 0.1f), shipHeight * 0.85f / (d * 2f * 0.45f));
                float zoomFovDeg = Mathf.Clamp(2f * Mathf.Atan(tanV) * Mathf.Rad2Deg, 6f, baseFov);

                Frame(q, E, Mir(zoomScreenMe), Mir(zoomScreenEnemy), zoomBack, smoothShipY + deck + zoomAboveDeck,
                      Mathf.Tan(zoomFovDeg * 0.5f * Mathf.Deg2Rad), out Vector3 pz, out Quaternion rz, true);
                pos = Vector3.Lerp(pos, pz, z);
                rot = Quaternion.Slerp(rot, rz, z);
                fov = Mathf.Lerp(baseFov, zoomFovDeg, z);
            }
            // Dragging with the right button turns the whole view round your ship, off the enemy
            if (Mathf.Abs(lockDrag) > 0.01f)
            {
                Quaternion q = Quaternion.AngleAxis(lockDrag, Vector3.up);
                pos = target.position + q * (pos - target.position);
                rot = q * rot;
            }
            var ocean = OceanFFT.Instance;
            if (ocean != null) pos.y = Mathf.Max(pos.y, ocean.GetWaterHeight(pos) + minHeightAboveWater);
            cam.fieldOfView = Mathf.Lerp(cam.fieldOfView, fov, t);

            transform.position = Vector3.Lerp(transform.position, pos, t);
            transform.rotation = Quaternion.Slerp(transform.rotation, rot, t);
            // Keep the orbit values in step, so letting go starts from here
            Vector3 pivot = target.position + pivotOffset;
            Vector3 back = transform.position - pivot;
            curDistance = back.magnitude;
            curYaw = Mathf.Atan2(-back.x, -back.z) * Mathf.Rad2Deg;
            curPitch = Mathf.Asin(Mathf.Clamp(back.y / Mathf.Max(curDistance, 0.01f), -1f, 1f)) * Mathf.Rad2Deg;
        }

        ShipHull lockedHull;
        float enemySide = 1f, mirror = 1f, smoothShipY = float.NaN;

        /// <summary>
        /// Puts point M on screen spot sMe and point E on sEnemy (0..1 from the bottom-left), with the camera b metres behind M
        /// (along the line from M to E) and never lower than minY: the view axis is turned off E by its screen offset, then
        /// the camera moves out to the side and up so M lands on its spot (a few fixed-point steps). The horizon stays level.
        /// </summary>
        void Frame(Vector3 M, Vector3 E, Vector2 sMe, Vector2 sEnemy, float b, float minY, float tanV, out Vector3 pos, out Quaternion rot, bool backOff = false)
        {
            Vector3 F = E - M;
            F.y = 0f;
            F = F.sqrMagnitude > 1e-4f ? F.normalized : Vector3.forward;
            Vector3 R = Vector3.Cross(Vector3.up, F);
            float tanH = tanV * cam.aspect;
            float yawOff = Mathf.Atan((sEnemy.x - 0.5f) * 2f * tanH);      // the axis is this far left of E
            float pitchOff = Mathf.Atan((sEnemy.y - 0.5f) * 2f * tanV);    // ... and this far below it
            float aMe = Mathf.Atan((0.5f - sMe.x) * 2f * tanH);            // M this far left of the axis
            float vMe = Mathf.Atan((0.5f - sMe.y) * 2f * tanV);            // ... and this far below it
            float r = 0f, h = 10f, axisYaw = 0f, axisDown = 0f;            // axis angles relative to F, radians
            for (int k = 0; k < 5; k++)
            {
                Vector3 C = M - F * b + R * r + Vector3.up * h;
                Vector3 toE = E - C;
                float eYaw = Mathf.Atan2(Vector3.Dot(toE, R), Vector3.Dot(toE, F));
                float eFlat = new Vector2(Vector3.Dot(toE, R), Vector3.Dot(toE, F)).magnitude;
                axisYaw = eYaw - yawOff;
                axisDown = Mathf.Atan2(C.y - E.y, eFlat) + pitchOff;
                r = b * Mathf.Tan(Mathf.Clamp(aMe - axisYaw, -1.2f, 1.2f));
                float down = Mathf.Clamp(axisDown + vMe, 0.02f, 1.2f);
                h = Mathf.Sqrt(b * b + r * r) * Mathf.Tan(down);
                if (h < minY - M.y)
                {
                    h = minY - M.y;
                    // Held up high: step back until M is seen at its spot again (a long lens over it)
                    if (backOff)
                    {
                        float flat = h / Mathf.Tan(down);
                        b = Mathf.Sqrt(Mathf.Max(flat * flat - r * r, 1f));
                    }
                }
            }
            pos = M - F * b + R * r + Vector3.up * h;
            Vector3 axis = Quaternion.AngleAxis(axisYaw * Mathf.Rad2Deg, Vector3.up) * F;
            rot = Quaternion.LookRotation(axis, Vector3.up) * Quaternion.Euler(axisDown * Mathf.Rad2Deg, 0f, 0f);
        }

        /// <summary>Places the camera at the configured yaw / pitch / distance without smoothing (also usable in edit mode).</summary>
        public void SnapToConfigured()
        {
            curYaw = relYaw = yaw;
            curPitch = pitch;
            curDistance = distance;
            pivotOffset = targetOffset;
            Place(yaw, pitch, distance);
        }

        // ------------------------------------------------------------------ lock marker

        static Texture2D white;

        /// <summary>While the right button is held still: a ring round the cursor fills up until it locks on / lets go.</summary>
        void DrawHoldRing()
        {
            if (Event.current.type != EventType.Repaint || candidate == null || locked != null || Mouse.current == null) return;
            float progress = Mathf.Clamp01(candidateTime / Mathf.Max(lockHold, 0.01f));
            if (progress <= 0f) return;
            Vector2 m = Mouse.current.position.ReadValue();
            m.y = Screen.height - m.y;
            const int Dots = 16;
            const float radius = 16f, size = 3f;
            var old = GUI.color;
            for (int i = 0; i < Dots; i++)
            {
                float a = i / (float)Dots * Mathf.PI * 2f - Mathf.PI * 0.5f;
                bool on = i < Mathf.CeilToInt(progress * Dots);
                GUI.color = on ? new Color(1f, 0.82f, 0.35f, 0.95f) : new Color(1f, 1f, 1f, 0.25f);
                GUI.DrawTexture(new Rect(m.x + Mathf.Cos(a) * radius - size * 0.5f, m.y + Mathf.Sin(a) * radius - size * 0.5f, size, size), Texture2D.whiteTexture);
            }
            GUI.color = old;
        }

        void OnGUI()
        {
            DrawHoldRing();
            if (markerAlpha <= 0.01f || cam == null) return;   // (the hold ring is drawn above)
            var e = locked != null ? locked : blocked;
            if (e == null) return;
            if (white == null) white = Texture2D.whiteTexture;
            // Screen box round the enemy's hull and masts
            float halfLen = hull != null ? hull.Length * 0.5f : 22f;
            Vector3 f = e.forward * halfLen, u = Vector3.up * shipHeight;
            Vector3[] pts = { e.position + f, e.position - f, e.position + f + u * 0.8f, e.position - f + u * 0.8f, e.position + u };
            float xMin = float.MaxValue, xMax = float.MinValue, yMin = float.MaxValue, yMax = float.MinValue;
            foreach (var p in pts)
            {
                Vector3 s = cam.WorldToScreenPoint(p);
                if (s.z <= 0f) return;
                xMin = Mathf.Min(xMin, s.x); xMax = Mathf.Max(xMax, s.x);
                yMin = Mathf.Min(yMin, s.y); yMax = Mathf.Max(yMax, s.y);
            }
            float pad = 10f;
            Rect r = Rect.MinMaxRect(xMin - pad, Screen.height - yMax - pad, xMax + pad, Screen.height - yMin + pad);
            float arm = Mathf.Clamp(Mathf.Min(r.width, r.height) * 0.18f, 8f, 26f), w = 2f;
            var old = GUI.color;
            GUI.color = new Color(markerColor.r, markerColor.g, markerColor.b, markerColor.a * markerAlpha);
            // Four corner brackets
            GUI.DrawTexture(new Rect(r.xMin, r.yMin, arm, w), white); GUI.DrawTexture(new Rect(r.xMin, r.yMin, w, arm), white);
            GUI.DrawTexture(new Rect(r.xMax - arm, r.yMin, arm, w), white); GUI.DrawTexture(new Rect(r.xMax - w, r.yMin, w, arm), white);
            GUI.DrawTexture(new Rect(r.xMin, r.yMax - w, arm, w), white); GUI.DrawTexture(new Rect(r.xMin, r.yMax - arm, w, arm), white);
            GUI.DrawTexture(new Rect(r.xMax - arm, r.yMax - w, arm, w), white); GUI.DrawTexture(new Rect(r.xMax - w, r.yMax - arm, w, arm), white);
            GUI.color = old;
        }
    }
}
