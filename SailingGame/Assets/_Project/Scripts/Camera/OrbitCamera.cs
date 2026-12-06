using SailingGame.Combat;
using SailingGame.Ocean;
using SailingGame.Ship;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.CameraControl
{
    /// <summary>
    /// Gameplay camera around the player's ship. Right mouse + drag: orbit. Mouse wheel: zoom. Up / Down arrows: view angle.
    /// Free: follows the ship's heading softly (the angle you set is kept relative to the ship as it turns).
    /// Lock-on: an enemy held in the middle of the screen (central 65%) for a moment while you aren't orbiting
    ///   becomes the camera's target. The camera then looks at it from behind your ship (a little to the side so your
    ///   hull doesn't cover it), whatever your ship does, and pulls back so both ships stay in frame. A small bracket marks it.
    /// Orbiting more than ~35° away from it releases it: the camera eases back to its default place, close behind-left of
    ///   your ship. The same enemy can be locked again only after it has left the middle of the screen.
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
        [Tooltip("Height of a ship's mast tops above its waterline, m (kept in frame)")]
        public float shipHeight = 30f;
        [Tooltip("Seconds to swing over when the camera locks on or lets go")]
        public float transitionTime = 1.2f;
        public Color markerColor = new Color(1f, 1f, 1f, 0.55f);

        [Header("Shake")]
        [Tooltip("Shake added by each of your guns firing (0..1 scale)")]
        public float shakePerGun = 0.045f;
        [Tooltip("Shake added when a ball hits your ship")]
        public float shakePerHit = 0.35f;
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
        float candidateTime, lockDev, sinceSwitch = 99f, lastOrbitTime = -99f, markerAlpha;

        void OnEnable()
        {
            cam = GetComponent<Camera>();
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
                trauma = Mathf.Min(maxShake, trauma + shakePerHit);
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

            if (locked != null) PlaceLocked(t);
            else Place(curYaw, curPitch, curDistance);
            Shake(dt);
            markerAlpha = Mathf.MoveTowards(markerAlpha, locked != null ? 1f : 0f, dt * 3f);
        }

        // ------------------------------------------------------------------ lock-on

        void TryLock(float dt)
        {
            if (cam == null) return;
            Transform best = null;
            float bestD = float.MaxValue;
            float half = lockZone * 0.5f;
            foreach (var z in ShipHitZones.All)
            {
                if (z.gameObject == targetShip) continue;
                Transform e = z.transform;
                Vector3 v = cam.WorldToViewportPoint(e.position + Vector3.up * (shipHeight * 0.3f));
                bool inZone = v.z > 0f && Mathf.Abs(v.x - 0.5f) < half && Mathf.Abs(v.y - 0.5f) < half;
                if (e == blocked && !inZone) blocked = null;   // it has left the middle: it can be locked again
                if (!inZone || e == blocked || (e.position - target.position).sqrMagnitude > lockRange * lockRange) continue;
                float d = new Vector2(v.x - 0.5f, v.y - 0.5f).sqrMagnitude;
                if (d < bestD) { bestD = d; best = e; }
            }
            bool orbiting = Time.unscaledTime - lastOrbitTime < 0.05f;
            if (best == null || orbiting) { candidate = null; return; }
            if (best != candidate) { candidate = best; candidateTime = 0f; }
            candidateTime += dt;
            if (candidateTime < lockDelay) return;

            locked = best;
            candidate = null;
            // Stay on the side the camera is already on
            float side = Mathf.DeltaAngle(Bearing(target.position, locked.position), curYaw);
            lockDev = side >= 0f ? lockSideAngle : -lockSideAngle;
            sinceSwitch = 0f;
        }

        /// <summary>Lets the target go; after the player turned away, back to the default place behind-left.</summary>
        void Release(bool toDefault)
        {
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
                if (mouse.rightButton.isPressed)
                {
                    Vector2 delta = mouse.delta.ReadValue();
                    if (delta.sqrMagnitude > 0.01f) lastOrbitTime = Time.unscaledTime;
                    if (locked != null)
                    {
                        lockDev += delta.x * orbitSensitivity;
                        if (Mathf.Abs(lockDev) > releaseAngle + lockSideAngle) Release(true);
                    }
                    else relYaw += delta.x * orbitSensitivity;
                    pitch -= delta.y * orbitSensitivity;
                }
                else if (locked != null)
                {
                    // Let go of the button without turning far enough: back to the usual side angle
                    float home = lockDev >= 0f ? lockSideAngle : -lockSideAngle;
                    lockDev = Mathf.Lerp(lockDev, home, 1f - Mathf.Exp(-3f * dt));
                }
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
            transform.rotation = Quaternion.LookRotation(pivot - pos, Vector3.up);
        }

        /// <summary>
        /// Locked on: your ship in the lower-left part of the screen, the enemy a little right of the centre.
        /// Solved directly: the view axis is turned off the enemy by its screen offset, and the camera stands behind
        /// your ship, out to the side and up so your ship falls on its screen spot (a few fixed-point steps).
        /// </summary>
        void PlaceLocked(float t)
        {
            if (cam == null) { Place(curYaw, curPitch, curDistance); return; }
            Vector3 lift = Vector3.up * (shipHeight * 0.2f);
            Vector3 M = target.position + lift, E = locked.position + lift;
            Vector3 F = E - M;
            F.y = 0f;
            float span = F.magnitude;
            if (span < 1f) { Place(curYaw, curPitch, curDistance); return; }
            F /= span;
            Vector3 R = Vector3.Cross(Vector3.up, F);

            float tanV = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad), tanH = tanV * cam.aspect;
            float yawOff = Mathf.Atan((lockScreenEnemy.x - 0.5f) * 2f * tanH);      // the axis is this far left of the enemy
            float pitchOff = Mathf.Atan((lockScreenEnemy.y - 0.5f) * 2f * tanV);    // ... and this far below it
            float aMe = Mathf.Atan((0.5f - lockScreenMe.x) * 2f * tanH);            // your ship this far left of the axis
            float vMe = Mathf.Atan((0.5f - lockScreenMe.y) * 2f * tanV);            // ... and this far below it
            float length = hull != null ? hull.Length : 40f;
            float b = Mathf.Min(length * lockBack * (distance / Mathf.Max(defaultDistance, 1f)), span * 0.6f);

            float r = 0f, h = 10f, axisYaw = 0f, axisDown = 0f;   // axis angles relative to F, radians
            for (int k = 0; k < 4; k++)
            {
                Vector3 C = M - F * b + R * r + Vector3.up * h;
                Vector3 toE = E - C;
                float eYaw = Mathf.Atan2(Vector3.Dot(toE, R), Vector3.Dot(toE, F));
                float eFlat = new Vector2(Vector3.Dot(toE, R), Vector3.Dot(toE, F)).magnitude;
                axisYaw = eYaw - yawOff;
                axisDown = Mathf.Atan2(C.y - E.y, eFlat) + pitchOff;
                r = b * Mathf.Tan(Mathf.Clamp(aMe - axisYaw, -1.2f, 1.2f));
                h = Mathf.Sqrt(b * b + r * r) * Mathf.Tan(Mathf.Clamp(axisDown + vMe, 0.02f, 1.2f));
            }
            Vector3 pos = M - F * b + R * r + Vector3.up * h;
            var ocean = OceanFFT.Instance;
            if (ocean != null) pos.y = Mathf.Max(pos.y, ocean.GetWaterHeight(pos) + minHeightAboveWater);
            Vector3 axis = Quaternion.AngleAxis(axisYaw * Mathf.Rad2Deg, Vector3.up) * F;
            Quaternion rot = Quaternion.LookRotation(axis, Vector3.up) * Quaternion.Euler(axisDown * Mathf.Rad2Deg, 0f, 0f);

            transform.position = Vector3.Lerp(transform.position, pos, t);
            transform.rotation = Quaternion.Slerp(transform.rotation, rot, t);
            // Keep the orbit values in step, so letting go starts from here
            Vector3 pivot = target.position + pivotOffset;
            Vector3 back = transform.position - pivot;
            curDistance = back.magnitude;
            curYaw = Mathf.Atan2(-back.x, -back.z) * Mathf.Rad2Deg;
            curPitch = Mathf.Asin(Mathf.Clamp(back.y / Mathf.Max(curDistance, 0.01f), -1f, 1f)) * Mathf.Rad2Deg;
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

        void OnGUI()
        {
            if (markerAlpha <= 0.01f || cam == null) return;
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
