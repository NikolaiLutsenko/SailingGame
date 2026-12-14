using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.Ocean;
using SailingGame.Ship;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace SailingGame.Combat
{
    /// <summary>
    /// Aiming at a point (on trial: <c>ShipAI.Fix.GunLaying</c>, #114 #127, MECHANICS.md M10.8), the player's ship only.
    /// The mouse gives a bearing and a range on the water (the ray meets the water only, never a ship); the wheel a
    /// height above the sea, 0 .. the tallest mast top of the game's ships. The height is held under what the side's guns
    /// can reach at that range (highest live gun at its top elevation .. lowest at its lowest, the loaded shot).
    /// RMB locks the point in the ship's frame (bearing from her heading, range, height): it turns and moves with her.
    /// Each gun of that broadside is ordered an elevation and a traverse for it (<see cref="ShipCannons.SetOrder"/>) and
    /// fires so until the next lock; at a battle's start every gun is at 0° / 0°.
    /// Third-person views only; from the deck <see cref="ShipAiming"/> aims the old way and its shot becomes the order.
    /// </summary>
    [RequireComponent(typeof(ShipCannons))]
    public class GunLaying : MonoBehaviour
    {
        // Looks and pacing (const: the incremental build caches scene data, M11 build skill)
        const float SolveRateMoving = 20f, SolveRateIdle = 5f;   // the reach under the cursor worked out again, per second
        const float HeightStep = 2f;                             // the wheel's notch, m (user 2026-12-14: was 1 m)
        const float MinOut = 5f;                                // a locked point is at least this far out from the guns, m
        const float CandidatePixels = 5f, LinePixels = 1.35f;   // the vertical line, px (user 2026-12-14: 1.6 too thick, 1.1 too thin)
        const float WaterLift = 0.25f;                           // marks on the water drawn this high, m
        static readonly Color CandidateColor = new Color(1f, 1f, 1f, 0.9f);
        static readonly Color AimLineColor = new Color(0.72f, 0.74f, 0.77f, 0.5f);   // grey: the line from the water up to the point
        static readonly Color CrossLabelColor = new Color(0.92f, 0.95f, 1f, 0.8f);
        static readonly Color CrossColor = new Color(0.92f, 0.95f, 1f, 0.45f);      // the crosshair through the fan
        const float CrossLinePixels = 0.95f;   // the crosshair's lines, px (user 2026-12-14: 1.1 too thick, 0.8 too thin)
        const float TickPixels = 26f;        // the range arc's run-on past the fan's left edge, px (the range label at its end)
        Vector3 rangeTip; float rangeShown; bool hasRangeTip;
        const float FloorDeadband = 0.3f;    // m: a floor this low is not held (no red line for a few cm)
        const float ReachShare = 0.98f;      // the aim waits this far out of the fan's reach when the cursor is past it
        const float FanAlpha = 0.55f;        // the fans' lines this much fainter with the flag on (user 2026-12-14: too bright)
        const float DepthPull = 4f;          // m: marks drawn this much nearer the camera, over the waves but under a ship in front
        const float FallbackReach = 80f;      // outside the fan the crosshair fades out over this many m each way
        static readonly Color LockColor = new Color(0.62f, 0.64f, 0.67f, 0.9f);    // grey: the locked point's ring, not loaded part
        static readonly Color LoadedColor = new Color(1f, 0.86f, 0.15f, 0.95f);    // yellow: the loaded part of the ring / the clock
        static readonly Color ClockBack = new Color(0.55f, 0.57f, 0.6f, 0.45f);    // the clock's not loaded part
        const float CandidateShare = 0.85f;   // the cursor's clock is this share of the ring (so the two don't look alike)
        const float RingPixels = 2.6f, MinMarkPixels = 4f;   // the ring's line; neither mark smaller than this radius, px
        // Pure red. The mesh colour goes to the shader as linear, so 0.04 showed as ~0.22 on screen: pink (user 2026-12-14, twice)
        static readonly Color CeilingColor = new Color(1f, 0f, 0f, 1f);
        const int LabelSize = 12;                                                  // px (user 2026-12-14: 15 was too big)

        /// <summary>The player's ship has it this battle: the camera's keys change (Tab, wheel-button click, Ctrl + wheel).</summary>
        public static bool KeysOn => active != null && active.isActiveAndEnabled;
        static GunLaying active;

        struct Lock { public bool set; public Vector3 local; public float height; public int version; }

        ShipCannons cannons;
        ShipHelmControl helm;
        ShipAiming aiming;
        SailingGame.Ship.ShipHull hull;
        Camera cam;
        SailingGame.CameraControl.ShipCamera shipCamera;
        readonly Lock[] locks = new Lock[2];
        readonly int[] solvedVersion = { -1, -1 }, solvedAmmo = { -1, -1 };
        int lockCounter;
        float setHeight;          // what the wheel set, m above the sea (remembered; the shown point is held under the reach)

        // The point under the cursor
        bool hasCandidate, outOfReach;
        Vector3 candidate;        // on the water, world
        Broadside candSide = Broadside.Other;
        float shownHeight, ceiling;
        Vector3 solvedAt;
        float solvedTime = float.NegativeInfinity;
        int solvedSideAmmo = -1;

        Mesh mesh;
        Material material;
        readonly List<Vector3> verts = new List<Vector3>(512), line = new List<Vector3>(64);
        readonly List<Color> colors = new List<Color>(512);
        readonly List<int> tris = new List<int>(1024);
        float pixelSize;
        GUIStyle labelStyle;

        // ------------------------------------------------------------------ the battle

        /// <summary>A battle starts (BattleManager): on — the player's ship gets it, every gun at 0° / 0°; off — gone.</summary>
        public static void SetUp(ShipCannons playerGuns, bool on)
        {
            if (active != null && (!on || active.cannons != playerGuns)) { active.enabled = false; active = null; }
            if (!on || playerGuns == null)
            {
                if (playerGuns != null && playerGuns.TryGetComponent(out GunLaying old)) old.enabled = false;
                return;
            }
            if (!playerGuns.TryGetComponent(out GunLaying g)) g = playerGuns.gameObject.AddComponent<GunLaying>();
            g.enabled = true;
            active = g;
            g.Begin();
            Debug.Log($"[GunLaying] on for {playerGuns.name} (on trial, M10.8): aim height 0..{MaxAimHeight:F0} m");
        }

        void Awake()
        {
            cannons = GetComponent<ShipCannons>();
            helm = GetComponent<ShipHelmControl>();
            aiming = GetComponent<ShipAiming>();
            hull = GetComponentInChildren<SailingGame.Ship.ShipHull>() ?? GetComponentInParent<SailingGame.Ship.ShipHull>();
        }

        void Begin()
        {
            for (int s = 0; s < 2; s++)
            {
                locks[s] = default;
                solvedVersion[s] = solvedAmmo[s] = -1;
                cannons.ClearAimPoint((Broadside)s);
            }
            for (int i = 0; i < cannons.cannons.Length; i++) cannons.SetOrder(i, 0f, 0f, float.NaN);
            setHeight = 0f;
            hasCandidate = false;
        }

        void OnDisable()
        {
            if (cannons != null) cannons.ClearOrders();
            if (mesh != null) mesh.Clear();
        }

        void OnDestroy()
        {
            if (mesh != null) Destroy(mesh);
            if (material != null) Destroy(material);
        }

        // ------------------------------------------------------------------ the tallest mast of the game

        static float maxAimHeight = -1f;

        /// <summary>
        /// The top of the highest mast of the game's tallest ship, m above her waterline: every ship model is in the scene
        /// (the inactive ones too), measured once — ShipMasts (cut + length along the mast) and the top yards + the mast
        /// above them (ShipHitZones.mastAboveTopYard), whichever is higher.
        /// </summary>
        public static float MaxAimHeight
        {
            get
            {
                if (maxAimHeight >= 0f) return maxAimHeight;
                float best = 0f;
                string who = "-";
                foreach (var hull in FindObjectsByType<ShipHull>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    Transform t = hull.transform;
                    float top = float.NegativeInfinity;
                    foreach (var masts in hull.GetComponentsInChildren<ShipMasts>(true))
                        foreach (var m in masts.masts)
                            if (m != null && m.pivot != null)
                                top = Mathf.Max(top, t.InverseTransformPoint(m.pivot.position + m.pivot.up * m.length).y);
                    var zones = hull.GetComponentInChildren<ShipHitZones>(true);
                    float above = zones != null ? zones.mastAboveTopYard : 2.5f;
                    foreach (var sails in hull.GetComponentsInChildren<ShipSails>(true))
                        if (sails.yards != null)
                            foreach (var y in sails.yards)
                                if (y != null) top = Mathf.Max(top, t.InverseTransformPoint(y.position).y + above);
                    if (float.IsInfinity(top)) continue;
                    float h = (top - hull.waterlineY) * Mathf.Abs(t.lossyScale.y);
                    if (h > best) { best = h; who = hull.name; }
                }
                maxAimHeight = Mathf.Max(1f, Mathf.Floor(best));
                Debug.Log($"[GunLaying] the tallest mast top: {best:F1} m over the water ({who}) — the aim's height limit {maxAimHeight:F0} m");
                return maxAimHeight;
            }
        }

        // ------------------------------------------------------------------ every frame

        void Update()
        {
            hasCandidate = false;
            cam = Camera.main;   // (hadCandidate: kept while the camera looks round)
            if (cam == null || cannons == null) return;
            if (shipCamera == null) shipCamera = cam.GetComponent<SailingGame.CameraControl.ShipCamera>();
            float sea = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;

            // The order goes on whatever the view: re-laid for a new lock or another shot (not mid-broadside), and the
            // locked point is the side's aim (convergence, M5.6, sees it ride with the ship)
            bool onDeck = shipCamera != null && shipCamera.Mode == SailingGame.CameraControl.CameraMode.Aim;
            for (int s = 0; s < 2; s++)
            {
                if (!locks[s].set) continue;
                var side = (Broadside)s;
                if (solvedVersion[s] != locks[s].version || solvedAmmo[s] != cannons.LoadedAmmoIndex(side)) Order(side, sea);
                if (!onDeck) AimAt(side, ToWorld(locks[s], sea));
            }
            if (SailingGame.CameraControl.ShipCamera.Flying || onDeck) return;   // free flight: nothing; the deck: ShipAiming
            using var perf = PerfTimer.Measure("GunLaying");
            var mouse = Mouse.current;
            if (mouse == null) return;
            Vector2 pos = mouse.position.ReadValue();
            bool windows = SailingGame.UI.StatsWindow.IsOpen || SailingGame.UI.ShipSelectWindow.IsOpen;
            bool free = !windows && PointerFree(pos);

            // Wheel without Ctrl / Shift: the height, HeightStep a notch
            var kb = Keyboard.current;
            float sv = mouse.scroll.ReadValue().y;
            if (free && Mathf.Abs(sv) > 0.01f && (kb == null || (!kb.ctrlKey.isPressed && !kb.shiftKey.isPressed)))
                setHeight = Mathf.Clamp(setHeight + Mathf.Sign(sv) * HeightStep, 0f, MaxAimHeight);

            // The point on the water under the cursor (held while the camera looks round: it stays where it was)
            bool looking = shipCamera != null && shipCamera.IsLooking;
            Ray ray = cam.ScreenPointToRay(pos);
            if (looking) hasCandidate = hadCandidate;
            else if (ray.direction.y < -1e-4f)   // not above the horizon
            {
                Vector3 water = ray.origin + ray.direction * ((sea - ray.origin.y) / ray.direction.y);
                candSide = Facing(water);
                // Over the own ship the aim is gone; elsewhere it stays in the zone: past its edge or reach it waits on the
                // edge where the cursor left it (user 2026-12-14)
                hasCandidate = candSide != Broadside.Other && !InOwnHull(water);
                if (hasCandidate)
                {
                    candidate = transform.position + Heading() * ClampToFan(candSide, ToShip(water), fanOuter * ReachShare);
                    candidate.y = sea;
                }
            }
            hadCandidate = hasCandidate;
            if (hasCandidate)
            {
                SolveReach(sea);
                // RMB: lock (in the active pause too: it is an order); LMB: fire the side facing the cursor
                if (free && !looking && mouse.rightButton.wasPressedThisFrame) LockAt(candSide, candidate, shownHeight, sea);
                if (free && !looking && aiming != null && aiming.fireWithLeftMouse && mouse.leftButton.wasPressedThisFrame &&
                    !SailingGame.AI.BattleManager.PlayerFireHeld && !SailingGame.UI.ActivePause.On)
                {
                    if (helm != null) helm.Fire(candSide, true);
                    else cannons.Fire(candSide, true);
                }
            }
            if (!Looks.Off) Draw(sea);
        }

        bool hadCandidate;

        /// <summary>Slides each vertex along its view ray toward the eye by <see cref="DepthPull"/> m (at most half the way):
        /// the same place on screen, nearer in depth — over the waves, still behind a ship in front.</summary>
        public static void PullToEye(List<Vector3> verts, Vector3 eye)
        {
            for (int i = 0; i < verts.Count; i++)
            {
                Vector3 toEye = eye - verts[i];
                float d = toEye.magnitude;
                if (d > 1e-3f) verts[i] += toEye * (Mathf.Min(DepthPull, d * 0.5f) / d);
            }
        }

        /// <summary>The fans' lines fainter (<see cref="FanAlpha"/>) while GunLaying aims.</summary>
        public static void Soften(List<Color> colors)
        {
            for (int i = 0; i < colors.Count; i++) { var c = colors[i]; c.a *= FanAlpha; colors[i] = c; }
        }

        /// <summary>A point on the water inside the own hull's waterline outline (ShipHull: half-widths along the length).</summary>
        bool InOwnHull(Vector3 p)
        {
            if (hull == null) return false;
            Vector3 l = hull.transform.InverseTransformPoint(p);
            return l.z >= hull.zMin && l.z <= hull.zMax && Mathf.Abs(l.x) <= hull.HalfWidthAt(l.z);
        }

        static bool PointerFree(Vector2 p) =>
            !SailingGame.UI.GameMenu.Blocks(p) && !SailingGame.UI.BattleMinimap.Blocks(p) && !SailingGame.UI.CrewOrdersHud.Blocks(p) &&
            !SailingGame.UI.BattleLogPanel.Blocks(p) && !SailingGame.UI.WeatherOverlay.Blocks(p) && !SailingGame.UI.BattleSummaryWindow.Blocks(p);

        void AimAt(Broadside side, Vector3 p)
        {
            if (helm != null) helm.AimAt(side, p);
            else cannons.SetAimPoint(side, p);
        }

        // ------------------------------------------------------------------ the ship's frame (heading only: roll and pitch don't move the point)

        Quaternion Heading()
        {
            Vector3 f = transform.forward;
            f.y = 0f;
            return f.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(f.normalized, Vector3.up) : Quaternion.identity;
        }

        Vector3 ToShip(Vector3 world)
        {
            Vector3 q = Quaternion.Inverse(Heading()) * (world - transform.position);
            q.y = 0f;
            return q;
        }

        Vector3 ToWorld(in Lock l, float sea)
        {
            Vector3 w = transform.position + Heading() * l.local;
            w.y = sea + l.height;
            return w;
        }

        /// <summary>The side whose guns face a point (as ShipAiming picks it).</summary>
        Broadside Facing(Vector3 p)
        {
            Vector3 to = p - transform.position;
            float best = float.NegativeInfinity;
            Broadside side = Broadside.Other;
            for (int s = 0; s < 2; s++)
            {
                Vector3 d = Vector3.zero;
                foreach (var c in cannons.cannons)
                    if ((int)c.side == s && c.pivot != null) d += cannons.FireLine(c);
                if (d.sqrMagnitude < 1e-6f) continue;
                float dot = Vector3.Dot(to, d.normalized);
                if (dot > best) { best = dot; side = (Broadside)s; }
            }
            return side;
        }

        /// <summary>A gun turned toward a point (within its traverse) and how far along its line of fire the point is.</summary>
        void RangeYaw(Cannon c, Vector3 p, out float range, out float yaw)
        {
            Vector3 to = p - c.MuzzlePosition;
            to.y = 0f;
            yaw = to.sqrMagnitude > 1e-4f ? Mathf.Clamp(Vector3.SignedAngle(cannons.FireLine(c), to, Vector3.up), -cannons.traverseLimit, cannons.traverseLimit) : 0f;
            range = Vector3.Dot(p - c.MuzzlePosition, cannons.FireLine(c, yaw));
        }

        /// <summary>The highest and the lowest live gun of a side (null if none can fire).</summary>
        void TopAndLow(Broadside side, out Cannon top, out Cannon low)
        {
            top = low = null;
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null || !cannons.CanFire(i)) continue;
                if (top == null || c.pivot.position.y > top.pivot.position.y) top = c;
                if (low == null || c.pivot.position.y < low.pivot.position.y) low = c;
            }
        }

        // ------------------------------------------------------------------ reach and orders

        /// <summary>
        /// The height the point can have at the cursor's range: the highest live gun at its top elevation (ceiling) and
        /// the lowest at its lowest (floor), the loaded shot; worked out 5–20 times a second, not every frame.
        /// </summary>
        float fanInner, fanOuter, fanTime = float.NegativeInfinity;

        /// <summary>A ball's world height turned into metres over a calm sea: its drop from the muzzle plus the muzzle's own
        /// height over the hull's waterline (no heave, no roll of the moment).</summary>
        float CalmHeight(Cannon c, float worldY)
        {
            if (float.IsInfinity(worldY) || float.IsNaN(worldY)) return worldY;
            Vector3 m = c.MuzzlePosition;
            float muzzleOverWater = hull != null ? hull.transform.InverseTransformPoint(m).y - hull.waterlineY
                                                 : m.y - (OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f);
            return worldY - m.y + muzzleOverWater;
        }

        float floorHeight;   // the lowest the guns reach at the cursor's range, m above the sea (last worked out)

        /// <summary>The set height held between the floor and the ceiling. The same in the frames between two workings-out
        /// (they used to skip the floor, so near the side the point jumped between 0 and the floor every few frames, user
        /// 2026-12-14); a floor under <see cref="FloorDeadband"/> m (the gun's heave on the waves) is not held at all.</summary>
        float ShownHeight()
        {
            if (outOfReach) return 0f;
            float floor = floorHeight > FloorDeadband ? Mathf.Min(floorHeight, ceiling) : 0f;
            return Mathf.Clamp(setHeight, floor, ceiling);
        }

        void SolveReach(float sea)
        {
            float now = Time.unscaledTime;
            int ammoIndex = cannons.LoadedAmmoIndex(candSide) * 2 + (int)candSide;
            bool moved = (candidate - solvedAt).sqrMagnitude > 0.09f;
            if (ammoIndex == solvedSideAmmo && !(moved && now - solvedTime > 1f / SolveRateMoving) && now - solvedTime < 1f / SolveRateIdle)
            {
                shownHeight = ShownHeight();
                return;
            }
            bool newShot = ammoIndex != solvedSideAmmo;
            solvedAt = candidate; solvedTime = now; solvedSideAmmo = ammoIndex;
            TopAndLow(candSide, out var top, out var low);
            if (top == null) { outOfReach = true; ceiling = 0f; shownHeight = 0f; fanOuter = 0f; return; }
            var ammo = cannons.LoadedAmmo(candSide);
            Vector2 lim = cannons.ElevationLimits(ammo);
            using (PerfTimer.Measure("GunLaying.Reach"))
            {
                // The fan's reach (as ShipAiming's fans): the highest live gun at the top elevation .. the lowest at the
                // lowest; refreshed with the shot or once a second
                if (newShot || now - fanTime > 1f)
                {
                    fanTime = now;
                    fanOuter = cannons.RangeAt(top, ammo, lim.y, 0f, 0f);
                    fanInner = Mathf.Clamp(cannons.RangeAt(low, ammo, lim.x, 0f, 0f), 0f, fanOuter * 0.9f);
                }
                RangeYaw(top, candidate, out float r, out float y);
                float hi = cannons.HeightAtRange(top, ammo, lim.y, y, r);
                RangeYaw(low, candidate, out r, out y);
                float lo = cannons.HeightAtRange(low, ammo, lim.x, y, r);
                // Heights over a calm sea: from the muzzle's height over its own waterline, not where the ship's heave has it
                // now (the floor near the side used to jump 0 ↔ 1–2 m with every wave, user 2026-12-14)
                hi = CalmHeight(top, hi);
                lo = CalmHeight(low, lo);
                outOfReach = float.IsInfinity(hi) || float.IsNaN(hi) || hi < 0f;
                ceiling = outOfReach ? 0f : hi;
                floorHeight = float.IsInfinity(lo) || float.IsNaN(lo) ? 0f : Mathf.Max(0f, lo);
                shownHeight = ShownHeight();
            }
        }

        /// <summary>The deck view's shot (ShipAiming, aimed the old way): the point becomes the side's order.</summary>
        public void OrderAt(Broadside side, Vector3 point)
        {
            if (side == Broadside.Other) return;
            float sea = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
            LockAt(side, point, Mathf.Max(0f, point.y - sea), sea);
        }

        /// <summary>Locks a side's point (clamped into its fan) and orders its guns at once, unless a broadside is still going off.</summary>
        void LockAt(Broadside side, Vector3 water, float height, float sea)
        {
            Vector3 local = ClampToFan(side, ToShip(water));
            locks[(int)side] = new Lock { set = true, local = local, height = height, version = ++lockCounter };
            float bearing = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
            Debug.Log($"[GunLaying] {side} locked: bearing {bearing:F0}° from the bow, {new Vector2(local.x, local.z).magnitude:F0} m, height {height:F0} m");
            Order(side, sea);
        }

        /// <summary>
        /// Into the side's fan (its guns from the foremost to the aftmost, each turned up to the traverse limit): along the
        /// side, at that distance out, no farther than the end guns reach; at least <see cref="MinOut"/> out.
        /// </summary>
        Vector3 ClampToFan(Broadside side, Vector3 p, float maxOut = 0f)
        {
            Quaternion inv = Quaternion.Inverse(Heading());
            Vector3 refPos = Vector3.zero, dir = Vector3.zero;
            int n = 0;
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null) continue;
                refPos += ToShip(c.MuzzlePosition);
                dir += inv * cannons.FireLine(c);
                n++;
            }
            if (n == 0) return p;
            refPos /= n;
            dir.y = 0f;
            dir = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.right;
            Vector3 along = Vector3.Cross(Vector3.up, dir);
            float aMin = float.MaxValue, aMax = float.MinValue;
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null) continue;
                float a = Vector3.Dot(ToShip(c.MuzzlePosition) - refPos, along);
                aMin = Mathf.Min(aMin, a); aMax = Mathf.Max(aMax, a);
            }
            float o = Mathf.Max(MinOut, Vector3.Dot(p - refPos, dir));
            if (maxOut > MinOut) o = Mathf.Min(o, maxOut);
            float spread = o * Mathf.Tan(cannons.traverseLimit * Mathf.Deg2Rad);
            float al = Mathf.Clamp(Vector3.Dot(p - refPos, along), aMin - spread, aMax + spread);
            Vector3 q = refPos + dir * o + along * al;
            q.y = 0f;
            return q;
        }

        /// <summary>
        /// The side's guns are told their elevation and traverse for the locked point (each its own: the existing flight
        /// model with drag, the lower arc within the elevation limits; started from its last order). Not while a
        /// broadside of that side is going off: the rest of it fires as ordered.
        /// </summary>
        void Order(Broadside side, float sea)
        {
            int s = (int)side;
            if (cannons.RipplePending(side)) return;
            var ammo = cannons.LoadedAmmo(side);
            bool sameAmmo = solvedAmmo[s] == cannons.LoadedAmmoIndex(side);
            solvedVersion[s] = locks[s].version;
            solvedAmmo[s] = cannons.LoadedAmmoIndex(side);
            Vector3 p = ToWorld(locks[s], sea);
            using var perf = PerfTimer.Measure("GunLaying.Order");
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null) continue;
                float hint = sameAmmo ? LastElev(i) : float.NaN;
                cannons.LayFor(c, ammo, p, out float e, out float y, hint);
                Vector3 to = p - c.MuzzlePosition;
                cannons.SetOrder(i, e, y, new Vector2(to.x, to.z).magnitude);
                SetLastElev(i, e);
            }
        }

        float[] elevs = new float[0];
        float LastElev(int i) => i < elevs.Length ? elevs[i] : float.NaN;
        void SetLastElev(int i, float e)
        {
            if (elevs.Length != cannons.cannons.Length) { elevs = new float[cannons.cannons.Length]; System.Array.Fill(elevs, float.NaN); }
            elevs[i] = e;
        }

        // ------------------------------------------------------------------ looks (none at the arena, M20)

        void Draw(float sea)
        {
            if (aiming == null || aiming.overlayMaterial == null) return;
            if (material == null)
            {
                // Depth-tested: a ship in front hides the aim (user 2026-12-14: "the enemy's hull covers the aim"). The
                // waves don't, because every vertex is pulled toward the camera by DepthPull (see below)
                material = new Material(aiming.overlayMaterial) { name = "GunLaying (hidden by ships)" };
                material.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
                material.SetFloat("_HiddenAlpha", 0f);
                mesh = new Mesh { name = "GunLaying", indexFormat = IndexFormat.UInt32 };
                mesh.MarkDynamic();
            }
            pixelSize = 2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height);
            verts.Clear(); colors.Clear(); tris.Clear();
            hasRangeTip = false;

            // The locked points: a ring as big as the shot's spread there fully converged (M5.6), filling yellow from the
            // top clockwise as the side reloads (grey = not yet), on a thin line down to the water
            for (int s = 0; s < 2; s++)
            {
                if (!locks[s].set) continue;
                Vector3 p = ToWorld(locks[s], sea), w = p;
                w.y = sea + WaterLift;
                Segment(w, p, LinePixels, WithAlpha(AimLineColor, 0.7f));
                float r = SpreadRadius((Broadside)s, Flat(p - transform.position));
                ProgressRing(p, r, Loaded((Broadside)s));
            }

            if (hasCandidate) DrawCandidate(sea);
            mesh.Clear();
            if (verts.Count == 0) return;
            // Each vertex slides along its own view ray toward the camera: the same place on screen, only nearer in depth,
            // so a wave crest in front doesn't cut the lines on the water, while a ship's hull (many metres nearer) still hides them
            PullToEye(verts, cam.transform.position);
            mesh.SetVertices(verts);
            // The shader takes the vertex colour as linear: picked in sRGB, they showed pale (the ring's yellow, user 2026-12-14)
            if (QualitySettings.activeColorSpace == ColorSpace.Linear)
                for (int i = 0; i < colors.Count; i++) colors[i] = colors[i].linear;
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0, false);
            mesh.RecalculateBounds();
            Graphics.RenderMesh(new RenderParams(material) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false },
                mesh, 0, Matrix4x4.identity);
        }

        void DrawCandidate(float sea)
        {
            // The point under the cursor: a cross on the water, a line up to the point at its height; above the reach red
            Vector3 c = candidate;
            c.y = sea + WaterLift;
            Crosshair(c);
            Vector3 shown = candidate;
            shown.y = sea + shownHeight;
            if (!outOfReach && setHeight < shownHeight - 0.05f)
            {
                // Below the floor (close to the side the guns can't go lower than −3°): the part from the set height up to
                // the lowest reachable red, as above the ceiling (user 2026-12-14)
                Vector3 wanted = candidate;
                wanted.y = sea + setHeight;
                if (setHeight > 0.05f) Segment(c, wanted, LinePixels, AimLineColor);
                Segment(setHeight > 0.05f ? wanted : c, shown, LinePixels * 1.3f, CeilingColor);
            }
            else if (shownHeight > 0.05f) Segment(c, shown, LinePixels, AimLineColor);
            if (outOfReach || setHeight > shownHeight + 0.05f)
            {
                Vector3 wanted = candidate;
                wanted.y = sea + Mathf.Max(setHeight, 0.5f);
                Segment(shown, wanted, LinePixels * 1.3f, CeilingColor);
            }
            // The point: a clock of the side's reload (yellow = loaded share), 0.85 of the locked ring at this range
            if (outOfReach) Disc(shown, CandidatePixels, CeilingColor);
            else Clock(shown, CandidateShare * SpreadRadius(candSide, Flat(shown - transform.position)), Loaded(candSide));
        }

        /// <summary>
        /// Thin lines through the cursor's point on the water across the whole fan of its side (shown while an enemy is
        /// picked, ShipAiming.AddRangeFans): along the bearing — the fan's ray through the point from the side itself (user 2026-12-14: not two hulls out) to its
        /// reach — and across — the range arc through the point from fan edge to fan edge. No fan, or the point outside
        /// it: the same two lines fading out over <see cref="FallbackReach"/> m each way.
        /// </summary>
        void Crosshair(Vector3 c)
        {
            hasRangeTip = false;
            if (FanAt(candSide, c.y, out Vector3 p0, out Vector3 p1, out Vector3 d0, out Vector3 d1) && FanParam(c, p0, p1, d0, d1, out float t, out float r) && r <= fanOuter)
            {
                Vector3 from = Vector3.Lerp(p0, p1, t), dir = Vector3.Slerp(d0, d1, t);
                Segment(from, from + dir * fanOuter, CrossLinePixels, CrossColor);
                const int N = 24;
                line.Clear();
                for (int j = 0; j <= N; j++)
                {
                    float u = j / (float)N;
                    line.Add(Vector3.Lerp(p0, p1, u) + Vector3.Slerp(d0, d1, u) * r);
                }
                Ribbon(line, false, CrossLinePixels, CrossColor);
                // Past the fan's left edge (on screen) the arc goes on a little outward, with the range in metres at its
                // end (user 2026-12-14)
                Vector3 e0 = line[0], e1 = line[N];
                bool leftIs0 = cam.WorldToScreenPoint(e0).x <= cam.WorldToScreenPoint(e1).x;
                Vector3 end = leftIs0 ? e0 : e1, inner = leftIs0 ? line[1] : line[N - 1];
                Vector3 outward = end - inner;
                outward.y = 0f;
                if (outward.sqrMagnitude > 1e-6f)
                {
                    Vector3 tip = end + outward.normalized * (TickPixels * pixelSize * Vector3.Distance(cam.transform.position, end));
                    Segment(end, tip, CrossLinePixels, CrossColor);
                    rangeTip = tip; rangeShown = r; hasRangeTip = true;
                }
                return;
            }
            Vector3 along = c - transform.position;
            along.y = 0f;
            along = along.sqrMagnitude > 1e-4f ? along.normalized : transform.forward;
            Vector3 across = Vector3.Cross(Vector3.up, along);
            FadingLine(c, along); FadingLine(c, -along); FadingLine(c, across); FadingLine(c, -across);
        }

        void FadingLine(Vector3 c, Vector3 dir)
        {
            const int K = 8;
            for (int k = 0; k < K; k++)
            {
                float a = k / (float)K, b = (k + 1) / (float)K;
                Segment(c + dir * (a * FallbackReach), c + dir * (b * FallbackReach), CrossLinePixels,
                        WithAlpha(CrossColor, CrossColor.a * (1f - 0.5f * (a + b))));
            }
        }

        /// <summary>The side's fan as ShipAiming draws it (only while it shows: an enemy picked): from the foremost live gun
        /// (p0, its fire line turned to the bow by the traverse limit, d0) to the aftmost (p1, d1), at height y.</summary>
        bool FanAt(Broadside side, float y, out Vector3 p0, out Vector3 p1, out Vector3 d0, out Vector3 d1)
        {
            p0 = p1 = d0 = d1 = Vector3.zero;
            var selector = aiming != null ? aiming.GetComponent<TargetSelector>() : null;
            if (aiming == null || !aiming.showRangeFans || selector == null || selector.Current == null || fanOuter <= 1f) return false;
            Cannon fore = null, aft = null;
            float fMax = float.MinValue, fMin = float.MaxValue;
            Vector3 fwd = transform.forward;
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null || !cannons.CanFire(i)) continue;
                float f = Vector3.Dot(c.pivot.position, fwd);
                if (f > fMax) { fMax = f; fore = c; }
                if (f < fMin) { fMin = f; aft = c; }
            }
            if (fore == null) return false;
            p0 = fore.MuzzlePosition; p1 = aft.MuzzlePosition;
            p0.y = p1.y = y;
            d0 = cannons.FireLine(fore, cannons.traverseLimit * Mathf.Sign(Vector3.Dot(Vector3.Cross(Vector3.up, cannons.FireLine(fore)), fwd)));
            d1 = cannons.FireLine(aft, -cannons.traverseLimit * Mathf.Sign(Vector3.Dot(Vector3.Cross(Vector3.up, cannons.FireLine(aft)), fwd)));
            d0.y = d1.y = 0f;
            d0.Normalize(); d1.Normalize();
            return true;
        }

        /// <summary>Where the point is in the fan: the ray (t, 0 = fore .. 1 = aft) through it and how far out along it (r);
        /// false if it is outside (past the end rays, behind the guns or past the reach).</summary>
        static bool FanParam(Vector3 c, Vector3 p0, Vector3 p1, Vector3 d0, Vector3 d1, out float t, out float r)
        {
            t = r = 0f;
            float F(float u)
            {
                Vector3 d = Vector3.Slerp(d0, d1, u), q = c - Vector3.Lerp(p0, p1, u);
                return d.x * q.z - d.z * q.x;
            }
            float lo = 0f, hi = 1f, flo = F(lo), fhi = F(hi);
            if (flo * fhi > 0f) return false;
            for (int k = 0; k < 18; k++)
            {
                float mid = 0.5f * (lo + hi), fm = F(mid);
                if (fm * flo > 0f) { lo = mid; flo = fm; } else hi = mid;
            }
            t = 0.5f * (lo + hi);
            r = Vector3.Dot(c - Vector3.Lerp(p0, p1, t), Vector3.Slerp(d0, d1, t));
            return r > 0f;
        }

        static float Flat(Vector3 d) => new Vector2(d.x, d.z).magnitude;

        /// <summary>
        /// The shot's spread round a point this far off, fully converged, m (radius): the pale inner circle of the old aim,
        /// ShipAiming.CircleExtent(1) across — 2 σ of the loaded shot at that range (AmmoType.SpreadSigmaDeg) plus the
        /// grape cone (pelletSpread), not under 0.3 m.
        /// </summary>
        float SpreadRadius(Broadside side, float range)
        {
            var ammo = cannons.LoadedAmmo(side);
            if (ammo == null) return 1f;
            float deg = 2f * ammo.SpreadSigmaDeg(Mathf.Max(range, 1f)) + ammo.pelletSpread;
            return Mathf.Max(0.3f, range * Mathf.Tan(deg * Mathf.Deg2Rad));
        }

        /// <summary>The side's guns loaded, 0..1: they load together, so the reload's progress; a side that can't fire — 0.</summary>
        float Loaded(Broadside side) => cannons.FirableCount(side) > 0 ? cannons.ReloadProgress(side) : 0f;

        /// <summary>World radius, but never under <see cref="MinMarkPixels"/> on screen.</summary>
        float AtLeastPixels(Vector3 p, float r) => Mathf.Max(r, MinMarkPixels * pixelSize * Vector3.Distance(cam.transform.position, p));

        /// <summary>Unit direction on a camera-facing circle: 0 = up, clockwise as seen (a clock's hand).</summary>
        Vector3 ClockDir(float t)
        {
            Transform ct = cam.transform;
            float a = t * Mathf.PI * 2f;
            return ct.up * Mathf.Cos(a) + ct.right * Mathf.Sin(a);
        }

        /// <summary>A camera-facing ring of world radius <paramref name="radius"/>: yellow over <paramref name="fill"/> of it, grey the rest.</summary>
        void ProgressRing(Vector3 p, float radius, float fill)
        {
            const int N = 48;
            radius = AtLeastPixels(p, radius);
            int cut = Mathf.RoundToInt(Mathf.Clamp01(fill) * N);
            if (cut > 0)
            {
                line.Clear();
                for (int j = 0; j <= cut; j++) line.Add(p + ClockDir(j / (float)N) * radius);
                Ribbon(line, false, RingPixels, LoadedColor);
            }
            if (cut < N)
            {
                line.Clear();
                for (int j = cut; j <= N; j++) line.Add(p + ClockDir(j / (float)N) * radius);
                Ribbon(line, false, RingPixels, LockColor);
            }
        }

        /// <summary>A camera-facing filled clock: a yellow sector over <paramref name="fill"/> from the top, grey the rest.</summary>
        void Clock(Vector3 p, float radius, float fill)
        {
            const int N = 32;
            radius = AtLeastPixels(p, radius);
            int cut = Mathf.RoundToInt(Mathf.Clamp01(fill) * N);
            // Each slice its own three vertices: one colour, no blending across the yellow / grey edge
            for (int j = 0; j < N; j++)
            {
                Color col = j < cut ? LoadedColor : ClockBack;
                int v = verts.Count;
                verts.Add(p); verts.Add(p + ClockDir(j / (float)N) * radius); verts.Add(p + ClockDir((j + 1) / (float)N) * radius);
                colors.Add(col); colors.Add(col); colors.Add(col);
                tris.Add(v); tris.Add(v + 1); tris.Add(v + 2);
            }
            line.Clear();
            for (int j = 0; j <= N; j++) line.Add(p + ClockDir(j / (float)N) * radius);
            Ribbon(line, false, 1.2f, WithAlpha(CandidateColor, 0.7f));
        }

        void OnGUI()
        {
            if (Looks.Off || cam == null || Event.current.type != EventType.Repaint) return;
            float sea = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
            labelStyle ??= new GUIStyle(GUI.skin.label) { fontSize = LabelSize, fontStyle = FontStyle.Bold };
            // Beside each locked ring: how converged its side is (M5.6) and its reload (user 2026-12-14: by the ring, not the cross)
            for (int s = 0; s < 2; s++)
            {
                if (!locks[s].set) continue;
                Vector3 p = ToWorld(locks[s], sea);
                Vector3 sp = cam.WorldToScreenPoint(p);
                if (sp.z <= 0f) continue;
                var side = (Broadside)s;
                float rPx = Mathf.Max(MinMarkPixels, SpreadRadius(side, Flat(p - transform.position)) / (pixelSize * sp.z));
                float reload = cannons.ReloadRemaining(side);
                string wont = cannons.FirableCount(side) == 0 ? cannons.WontFireReason(side) : null;
                string state = $"aim {cannons.Convergence(side) * 100f:F0}%" + (wont != null ? $" · {wont}" : reload > 0f ? $" · {Mathf.Ceil(reload):F0} s" : "");
                Shadowed(new Rect(sp.x + rPx + 6f, Screen.height - sp.y - 9f, 300f, 20f), state, new Color(0.9f, 0.92f, 0.95f, 0.95f));
            }
            if (!hasCandidate) return;
            Vector3 shown = candidate;
            shown.y = sea + shownHeight;
            Vector3 a = cam.WorldToScreenPoint(shown);
            if (a.z <= 0f) return;
            var at = new Rect(a.x + 10f, Screen.height - a.y - 9f, 300f, 20f);
            if (outOfReach) Shadowed(at, "поза дальністю", CeilingColor);
            else if (Mathf.Abs(setHeight - shownHeight) > 0.05f)
            {
                // Over the ceiling or under the floor: the set height struck through in red, then the height the guns reach ("16 12 м")
                string set = $"{setHeight:F0}";
                float sw = labelStyle.CalcSize(new GUIContent(set)).x;
                Shadowed(at, set, CeilingColor);
                var strike = new Rect(at.x + 2f, at.y + at.height * 0.5f - 1f, sw - 4f, 2f);
                GUI.DrawTexture(new Rect(strike.x + 1f, strike.y + 1f, strike.width, strike.height), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, new Color(0f, 0f, 0f, 0.7f), 0f, 0f);
                GUI.DrawTexture(strike, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, CeilingColor, 0f, 0f);
                Shadowed(new Rect(at.x + sw, at.y, at.width, at.height), $" {shownHeight:F0} м", Color.white);
            }
            else Shadowed(at, $"{shownHeight:F0} м", Color.white);
            // The range at the end of the arc's run-on, left of it
            if (hasRangeTip)
            {
                Vector3 t = cam.WorldToScreenPoint(rangeTip);
                if (t.z > 0f) Shadowed(new Rect(t.x - 304f, Screen.height - t.y - 9f, 300f, 20f), $"{rangeShown:F0} м", CrossLabelColor, TextAnchor.UpperRight);
            }
        }

        void Shadowed(Rect r, string text, Color color, TextAnchor anchor = TextAnchor.UpperLeft)
        {
            labelStyle.alignment = anchor;
            labelStyle.normal.textColor = new Color(0f, 0f, 0f, 0.7f);
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), text, labelStyle);
            labelStyle.normal.textColor = color;
            GUI.Label(r, text, labelStyle);
        }

        void Segment(Vector3 a, Vector3 b, float pixels, Color color)
        {
            line.Clear(); line.Add(a); line.Add(b);
            Ribbon(line, false, pixels, color);
        }

        /// <summary>A filled disc facing the camera (the point itself).</summary>
        void Disc(Vector3 p, float radiusPixels, Color color)
        {
            const int N = 16;
            Transform ct = cam.transform;
            float r = radiusPixels * pixelSize * Vector3.Distance(ct.position, p);
            int centre = verts.Count;
            verts.Add(p); colors.Add(color);
            for (int j = 0; j < N; j++)
            {
                float a = j / (float)N * Mathf.PI * 2f;
                verts.Add(p + (ct.right * Mathf.Cos(a) + ct.up * Mathf.Sin(a)) * r);
                colors.Add(color);
            }
            for (int j = 0; j < N; j++) { tris.Add(centre); tris.Add(centre + 1 + j); tris.Add(centre + 1 + (j + 1) % N); }
        }

        /// <summary>A line of constant on-screen width, facing the camera (as ShipAiming draws).</summary>
        void Ribbon(List<Vector3> pts, bool closed, float pixels, Color color)
        {
            int n = pts.Count;
            if (n < 2) return;
            Vector3 camPos = cam.transform.position;
            int start = verts.Count;
            for (int i = 0; i < n; i++)
            {
                Vector3 p = pts[i];
                Vector3 prev = i > 0 ? pts[i - 1] : closed ? pts[n - 1] : p;
                Vector3 next = i < n - 1 ? pts[i + 1] : closed ? pts[0] : p;
                Vector3 toCam = camPos - p;
                Vector3 side = Vector3.Cross(next - prev, toCam);
                float half = 0.5f * pixels * pixelSize * toCam.magnitude;
                side = side.sqrMagnitude > 1e-10f ? side.normalized * half : Vector3.zero;
                verts.Add(p - side); verts.Add(p + side);
                colors.Add(color); colors.Add(color);
            }
            int segs = closed ? n : n - 1;
            for (int i = 0; i < segs; i++)
            {
                int a = start + i * 2, b = start + ((i + 1) % n) * 2;
                tris.Add(a); tris.Add(b); tris.Add(a + 1);
                tris.Add(a + 1); tris.Add(b); tris.Add(b + 1);
            }
        }

        static Color WithAlpha(Color c, float a) { c.a = a; return c; }
    }
}
