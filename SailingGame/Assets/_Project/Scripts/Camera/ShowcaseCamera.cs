using UnityEngine;

namespace SailingGame.CameraControl
{
    /// <summary>
    /// The main menu's camera (MECHANICS.md M11.8): one ship, shot after shot, each 25–35 s. The camera never jumps
    /// and never hurries: it follows each shot's place with a speed cap (round her ≤ 2.5°/s, up and down ≤ 2.5 m/s, its
    /// distance ≤ 5% a second, its lens ≤ 1.5°/s), so a far move just takes longer; the next shot starts on the side the
    /// camera already is. The shots: a slow orbit, low alongside, from high above and behind, a chase over the
    /// stern looking ahead, a fly-by from a point she sails past far off, and a long lens from afar. The camera moves
    /// round her (its bearing off her bow, its distance and its height follow, not a straight line between two points),
    /// never nearer than her length, so the camera never passes through her hull or her sails. Never lower than
    /// <see cref="MinHeight"/> above the mean sea, so the waves do not lift it. Everything is measured in her own length
    /// and height; her heave and roll are kept out of the camera. Given to <see cref="ShipCamera.Director"/>; nothing
    /// here reads the player's input.
    /// </summary>
    public sealed class ShowcaseCamera
    {
        enum Kind { Orbit, Low, Aerial, Chase, FlyBy, Tele }

        struct Shot
        {
            public Kind kind;
            public float age, length, side, angle, rate, dist, height;
            public Vector3 fixedAt;   // the fly-by's point in the world
        }

        /// <summary>Where the camera stands round her and what it looks at: what the camera follows.</summary>
        struct Polar
        {
            public float bearing, radius, height, fov;
            public Vector3 look;   // from the anchor
        }

        const float ShotMin = 25f, ShotMax = 35f;
        // the speed caps (and the smoothing times, s) of the camera following a shot
        const float TurnCap = 2.5f, ClimbCap = 2.5f, ReachCap = 0.05f, LookCap = 5f, FovCap = 1.5f, Ease = 5f;

        readonly Transform ship;
        readonly float length, height, centreY;
        Vector3 anchor, anchorVel, bowFlat;
        float restY;
        Shot now;
        Polar cur;
        float vBearing, vLogR, vHeight, vFov;
        Vector3 vLook;
        Kind last = Kind.Tele;
        bool started;
        // her box in her own space (from what is drawn), for keeping her out from under the menu
        Bounds hull;
        float aside, vAside, widen, vWiden;

        /// <summary>The share of the screen's width the menu covers on the left (0..1), set by the menu each frame:
        /// she is kept in the rest of the screen (MECHANICS.md M11.8).</summary>
        public float LeftCover;
        /// <summary>The same on the right: the ship card while it is out (0 when it is in).</summary>
        public float RightCover;

        /// <summary>The lowest the camera goes above the mean sea, m: 10, higher in a strong wind (its waves are higher):
        /// +0.6 m for each m/s over 10 (a hurricane of 30 m/s: 22 m).</summary>
        static float MinHeight
        {
            get
            {
                var wind = SailingGame.Wind.WindSystem.Instance;
                return 10f + (wind != null ? Mathf.Max(0f, wind.Speed - 10f) * 0.6f : 0f);
            }
        }

        /// <summary>The camera keeps at least this far from her middle, flat, m: outside her hull and her yards.</summary>
        float Clearance => length * 1.0f;

        public ShowcaseCamera(Transform ship)
        {
            this.ship = ship;
            // her size from what is drawn: length along the deck, height from the keel to the trucks
            var b = new Bounds(ship.position, Vector3.zero);
            bool any = false;
            foreach (var r in ship.GetComponentsInChildren<Renderer>())
            {
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer || !r.enabled) continue;
                if (!any) { b = r.bounds; any = true; }
                else b.Encapsulate(r.bounds);
            }
            hull = LocalBox(ship);
            length = Mathf.Clamp(any ? Mathf.Max(b.size.x, b.size.z) : 55f, 30f, 90f);
            height = Mathf.Clamp(any ? b.size.y : 50f, 25f, 75f);
            centreY = any ? Mathf.Clamp(b.center.y - ship.position.y, 0f, height * 0.6f) : height * 0.3f;
        }

        /// <summary>The camera's pose this frame (<paramref name="dt"/>: real seconds).</summary>
        public CameraPose Tick(float dt)
        {
            dt = Mathf.Min(dt, 0.1f);
            Vector3 p = ship.position;
            Vector3 f = ship.forward; f.y = 0f;
            if (f.sqrMagnitude < 1e-4f) f = Vector3.forward;
            f.Normalize();
            if (!started)
            {
                started = true;
                anchor = p; bowFlat = f; restY = p.y;
                now = Next(Random.Range(-180f, 180f));
                cur = Pose(ref now, 0f);
            }
            // the anchor follows her calmly: the waves lift and roll her, the camera does not move with it
            anchor = Vector3.SmoothDamp(anchor, p, ref anchorVel, 0.8f, Mathf.Infinity, dt);
            anchor.y = restY;
            bowFlat = Vector3.Slerp(bowFlat, f, 1f - Mathf.Exp(-dt / 3f)).normalized;

            now.age += dt;
            if (now.age >= now.length) now = Next(cur.bearing);
            Follow(Pose(ref now, dt), dt);
            return Build(cur, dt);
        }

        /// <summary>The camera goes towards the shot's place, eased, never faster than the caps.</summary>
        void Follow(in Polar to, float dt)
        {
            cur.bearing = Mathf.SmoothDampAngle(cur.bearing, to.bearing, ref vBearing, Ease, TurnCap, dt);
            cur.radius = Mathf.Exp(Mathf.SmoothDamp(Mathf.Log(Mathf.Max(cur.radius, 1f)), Mathf.Log(Mathf.Max(to.radius, 1f)), ref vLogR, Ease, ReachCap, dt));
            cur.height = Mathf.SmoothDamp(cur.height, to.height, ref vHeight, Ease, ClimbCap, dt);
            cur.look = Vector3.SmoothDamp(cur.look, to.look, ref vLook, Ease, LookCap, dt);
            cur.fov = Mathf.SmoothDamp(cur.fov, to.fov, ref vFov, Ease, FovCap, dt);
        }

        /// <summary>A new shot, not the same kind as the last, on the side of her the camera is now (<paramref name="from"/>:
        /// its bearing off her bow, degrees, + to starboard).</summary>
        Shot Next(float from)
        {
            Kind k;
            do k = (Kind)Random.Range(0, 6); while (k == last);
            // a fly-by needs her under way: from a point she passes in about the shot's time
            var body = ship.GetComponent<Rigidbody>();
            float speed = body != null ? new Vector3(body.linearVelocity.x, 0f, body.linearVelocity.z).magnitude : 0f;
            if (k == Kind.FlyBy && speed < 1.5f) k = last == Kind.Orbit ? Kind.Chase : Kind.Orbit;
            last = k;
            var s = new Shot
            {
                kind = k,
                length = Random.Range(ShotMin, ShotMax),
                side = Mathf.Abs(from) < 10f || Mathf.Abs(from) > 170f ? (Random.value < 0.5f ? -1f : 1f) : Mathf.Sign(from),
                angle = from + Random.Range(-20f, 20f),
                rate = Random.Range(0.8f, 1.6f) * (Random.value < 0.5f ? -1f : 1f),
            };
            switch (k)
            {
                case Kind.Orbit: s.dist = length * Random.Range(2.0f, 2.8f); s.height = height * Random.Range(0.35f, 0.7f); break;
                case Kind.Low:
                    s.angle = s.side * Random.Range(70f, 110f);
                    s.dist = length * Random.Range(1.4f, 1.8f); s.height = MinHeight - restY + Random.Range(0f, 4f);
                    break;
                case Kind.Aerial:
                    s.angle = s.side * Random.Range(120f, 155f);
                    s.dist = length * Random.Range(2.6f, 3.2f); s.height = length * Random.Range(1.0f, 1.3f);
                    break;
                case Kind.Chase:
                    s.angle = s.side * Random.Range(155f, 170f);
                    s.dist = length * Random.Range(1.6f, 2.1f); s.height = height * Random.Range(0.6f, 0.85f);
                    break;
                case Kind.FlyBy:
                {
                    // far to her side, so she crosses the view slowly
                    float ahead = speed * s.length * 0.5f;
                    Vector3 right = Vector3.Cross(Vector3.up, bowFlat);
                    s.fixedAt = anchor + bowFlat * ahead + right * s.side * length * Random.Range(3f, 4f);
                    s.fixedAt.y = Random.Range(MinHeight, MinHeight + height * 0.4f);
                    break;
                }
                case Kind.Tele:
                    s.angle = s.side * Random.Range(60f, 120f);
                    s.dist = length * Random.Range(5f, 6.5f); s.height = height * Random.Range(0.3f, 0.5f);
                    break;
            }
            return s;
        }

        /// <summary>Where the shot stands now (round her) and what it looks at.</summary>
        Polar Pose(ref Shot s, float dt)
        {
            float t = Mathf.Clamp01(s.age / Mathf.Max(s.length, 0.01f));
            Vector3 centre = Vector3.up * centreY;
            Vector3 at, look;
            float fov;
            switch (s.kind)
            {
                case Kind.Low:
                    // beside her, drifting slowly from abaft the beam towards it
                    at = Around(s.angle - s.side * Mathf.Lerp(20f, 0f, t)) * s.dist + Vector3.up * s.height;
                    look = centre + Vector3.up * height * 0.15f;
                    fov = 48f;
                    break;
                case Kind.Aerial:
                    at = Around(s.angle) * s.dist * Mathf.Lerp(1f, 1.08f, t) + Vector3.up * s.height * Mathf.Lerp(1f, 1.1f, t);
                    look = centre + bowFlat * length * 0.6f;
                    fov = 42f;
                    break;
                case Kind.Chase:
                    at = Around(s.angle) * s.dist + Vector3.up * s.height;
                    look = bowFlat * length * 3f + Vector3.up * height * 0.2f;
                    fov = 50f;
                    break;
                case Kind.FlyBy:
                    at = s.fixedAt - anchor;
                    look = centre;
                    fov = 40f;
                    break;
                case Kind.Tele:
                    s.angle += s.rate * 0.3f * dt;
                    at = Around(s.angle) * s.dist + Vector3.up * s.height;
                    look = centre + Vector3.up * height * 0.05f;
                    fov = 24f;
                    break;
                default:   // Orbit
                    s.angle += s.rate * dt;
                    at = Around(s.angle) * s.dist + Vector3.up * s.height;
                    look = centre;
                    fov = 45f;
                    break;
            }
            return new Polar
            {
                bearing = Vector3.SignedAngle(bowFlat, new Vector3(at.x, 0f, at.z), Vector3.up),   // off her bow
                radius = new Vector2(at.x, at.z).magnitude,
                height = at.y,
                look = look,
                fov = fov,
            };
        }

        CameraPose Build(in Polar p, float dt)
        {
            float r = Mathf.Max(p.radius, Clearance);
            Vector3 flat = Around(p.bearing) * r;
            Vector3 at = anchor + flat;
            at.y = Mathf.Max(anchor.y + p.height, MinHeight);   // heights from her rest; the floor from the mean sea
            Vector3 d = anchor + p.look - at;
            if (d.sqrMagnitude < 1f) d = bowFlat;
            var rot = Quaternion.LookRotation(d, Vector3.up);
            float fov = p.fov;
            if (LeftCover > 0.01f) Clear(at, ref rot, ref fov, dt);
            return new CameraPose(at, rot, fov);
        }

        /// <summary>Keeps her out from under the menu: the camera turns left (round the world's up, the horizon stays
        /// level) so what it looks at stands in the middle of the free part of the screen, then a little more or less so
        /// her whole box is inside it (a 3% margin from the menu's edge, 4% from the right, or from the ship card when it
        /// is out: <see cref="RightCover"/>); if she is wider than the
        /// free part, the lens opens (up to +25°). Both eased over ~0.6 s, so the shot never jerks.</summary>
        void Clear(Vector3 at, ref Quaternion rot, ref float fov, float dt)
        {
            float aspect = Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f;
            float tanH = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad) * aspect;
            float left = Mathf.Clamp(2f * (LeftCover + 0.03f) - 1f, -1f, 0.6f);
            float right = Mathf.Max(left + 0.2f, 0.92f - 2f * Mathf.Clamp01(RightCover));
            float aL = Mathf.Atan(left * tanH) * Mathf.Rad2Deg, aR = Mathf.Atan(right * tanH) * Mathf.Rad2Deg;
            // the look point to the middle of the free part
            float target = Mathf.Atan((left + right) * 0.5f * tanH) * Mathf.Rad2Deg;
            // her box seen from the camera turned so: its leftmost and rightmost angles
            var turned = Quaternion.AngleAxis(-target, Vector3.up) * rot;
            var inv = Quaternion.Inverse(turned);
            float lo = float.MaxValue, hi = float.MinValue;
            Vector3 c = hull.center, e = hull.extents;
            for (int i = 0; i < 8; i++)
            {
                var corner = c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
                var v = inv * (ship.TransformPoint(corner) - at);
                if (v.z < 1f) continue;   // behind the lens (the chase stands over her stern)
                float a = Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;
                lo = Mathf.Min(lo, a); hi = Mathf.Max(hi, a);
            }
            float open = 0f;
            if (lo <= hi)
            {
                float span = hi - lo, room = aR - aL;
                // turning further left moves her right on the screen
                if (span > room) { target += (aL + aR) * 0.5f - (lo + hi) * 0.5f; open = Mathf.Min(25f, (span - room) * 1.1f); }
                else if (lo < aL) target += aL - lo;
                else if (hi > aR) target -= hi - aR;
            }
            aside = Mathf.SmoothDampAngle(aside, target, ref vAside, 0.6f, Mathf.Infinity, dt);
            widen = Mathf.SmoothDamp(widen, open, ref vWiden, 0.6f, Mathf.Infinity, dt);
            rot = Quaternion.AngleAxis(-aside, Vector3.up) * rot;
            fov += widen;
        }

        /// <summary>Her box in her own space from her drawn parts (no effects).</summary>
        static Bounds LocalBox(Transform ship)
        {
            var b = new Bounds(Vector3.zero, Vector3.zero);
            bool any = false;
            foreach (var r in ship.GetComponentsInChildren<Renderer>())
            {
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer || !r.enabled) continue;
                var lb = r.localBounds;
                var m = ship.worldToLocalMatrix * r.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    var p = m.MultiplyPoint3x4(lb.center + Vector3.Scale(lb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; }
                    else b.Encapsulate(p);
                }
            }
            if (!any) b = new Bounds(Vector3.up * 15f, new Vector3(12f, 50f, 55f));
            return b;
        }

        /// <summary>A flat direction this many degrees round from her bow (clockwise seen from above).</summary>
        Vector3 Around(float degrees) => Quaternion.AngleAxis(degrees, Vector3.up) * bowFlat;
    }
}
