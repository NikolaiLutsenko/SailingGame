using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.Ocean;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.Combat
{
    /// <summary>
    /// Player aiming for any ship with <see cref="ShipCannons"/>: the mouse points at the water, the side facing that
    /// point is aimed at that range (each gun lays itself for it when it fires).
    /// Shown: the band on the water where the broadside's balls fall (the spread = the "±"), the aimed line in it,
    /// one dashed flight arc, range and flight time; rings where this ship's balls hit the water.
    /// A side that is reloading is faint; beyond the longest range — red.
    /// Left mouse fires the aimed side (Q / E still fire their own side at its last aim).
    /// Aim and fire go out as orders through <see cref="SailingGame.Ship.ShipHelmControl"/> when the ship has one.
    /// </summary>
    [RequireComponent(typeof(ShipCannons))]
    public class ShipAiming : MonoBehaviour
    {
        public Material overlayMaterial;
        public bool fireWithLeftMouse = true;

        [Header("Look")]
        public Color readyColor = new Color(1f, 0.85f, 0.4f, 1f);
        public Color reloadingColor = new Color(0.75f, 0.8f, 0.85f, 1f);
        public Color outOfRangeColor = new Color(1f, 0.35f, 0.25f, 1f);
        [Range(0f, 1f)] public float fillAlpha = 0.14f;
        [Range(0f, 1f)] public float outlineAlpha = 0.55f;
        [Range(0f, 1f)] public float aimLineAlpha = 0.9f;
        [Range(0f, 1f)] public float arcAlpha = 0.3f;
        [Tooltip("The dashed arc of the middle gun (the per-gun flight lines below show every ball)")]
        public bool showMiddleArc = false;
        [Tooltip("A faint line along each live gun's flight, from the muzzle to where its ball lands")]
        [Range(0f, 1f)] public float gunArcAlpha = 0.26f;
        public float gunArcPixels = 1.6f;
        [Tooltip("How much fainter everything is while the side reloads")]
        [Range(0f, 1f)] public float reloadingFade = 0.45f;
        public float outlinePixels = 1.5f;
        public float aimLinePixels = 2.5f;
        public float arcPixels = 2f;
        [Tooltip("Dash and gap of the flight arc, m")]
        public Vector2 arcDash = new Vector2(6f, 4f);
        [Tooltip("Drawn this high above the water, m")]
        public float heightAboveWater = 0.25f;
        [Tooltip("Each gun's mark is never drawn smaller than this, pixels (radius)")]
        public float markMinPixels = 6f;
        [Tooltip("Locked on an enemy: faint fans on the water showing how far each kind of shot reaches from each side")]
        public bool showRangeFans = true;
        [Range(0f, 1f)] public float fanAlpha = 0.5f;
        [Tooltip("The loaded shot's fill over its ideal band; it fades out towards the ship (none where no gun can " +
                 "fall) and towards the reach (none past it). MECHANICS.md -> M10.2")]
        [Range(0f, 1f)] public float fanIdealAlpha = 0.2f;
        [Tooltip("The ideal band starts at this share of the shot's effective range and ends at it (M5.6)")]
        [Range(0.2f, 1f)] public float idealFrom = 0.6f;
        [Tooltip("Aiming from the deck the fill would tint all the near sea: it is also faded in over this many m " +
                 "from the side")]
        public float deckFillClear = 100f;
        public Color[] fanColors = { new Color(1f, 0.85f, 0.45f, 1f), new Color(0.6f, 0.85f, 1f, 1f), new Color(1f, 0.55f, 0.45f, 1f) };

        [Header("Convergence (MECHANICS.md M5.6)")]
        [Tooltip("The circle where ~86% of the balls land now: drawn round the aim, shrinking as the side converges")]
        public float convergencePixels = 2.4f;
        [Range(0f, 1f)] public float convergenceAlpha = 0.85f;
        [Tooltip("The faint circle the side can still converge to")]
        public float convergedPixels = 1.2f;
        [Range(0f, 1f)] public float convergedAlpha = 0.35f;
        [Tooltip("Not yet converged the circle is this colour; converged, the side's colour")]
        public Color unconvergedColor = new Color(1f, 1f, 1f, 1f);

        [Header("Hits")]
        [Tooltip("A ring on the water where each of this ship's balls hits, for this many seconds")]
        public float hitMarkTime = 2.5f;
        public Vector2 hitMarkRadius = new Vector2(1.5f, 7f);
        public Color hitMarkColor = new Color(1f, 1f, 1f, 0.9f);
        [Tooltip("The rings' strength (alpha × this) and line width, px, of a hit and of a skip (2026-12-11, the user: after a broadside the rings were a bright white tangle)")]
        [Range(0f, 1f)] public float hitMarkStrength = 0.13f;
        public float hitMarkWidth = 1.6f, skipMarkWidth = 1f;
        [Tooltip("The hit rings ride this much higher over the waves (on top of heightAboveWater), m")]
        public float hitMarkLift = 0.3f;

        public bool HasAim { get; private set; }
        public Broadside AimedSide { get; private set; }

        struct HitMark { public Vector3 pos; public float time; public bool skip; }

        ShipCannons cannons;
        SailingGame.Ship.ShipHelmControl helm;
        Mesh zoneMesh, arcMesh, hitMesh;
        Material zoneMaterial, hitMaterial;
        readonly List<Vector3> verts = new List<Vector3>(2048);
        readonly List<Color> colors = new List<Color>(2048);
        readonly List<int> tris = new List<int>(4096);
        readonly List<Vector3> path = new List<Vector3>(256);
        readonly List<Vector3> line = new List<Vector3>(256);
        readonly List<int> sideGuns = new List<int>(32);
        // Each gun's place along the ship, read once a frame for the sort (the comparer read two guns' positions per
        // comparison: hundreds of transform reads a frame)
        float[] alongShip = new float[0];
        System.Comparison<int> byAlong;
        readonly List<HitMark> hits = new List<HitMark>(64);
        Vector3 aimPoint, aimLocal;
        Vector3 labelLeft, labelRight, labelNear;   // far corners of the zone (range / time above them), its near edge (reload below)
        Transform aimTarget;   // the ship under the cursor, if any
        Transform heldShip;    // the ship the aim was on last frame (it holds the aim a little past her edges)
        [Header("Aim on a ship (MECHANICS.md M10.2)")]
        [Tooltip("A ship takes the aim off the water only this far above the mean sea, m")]
        public float takeAbove = 0.3f;
        [Tooltip("The ship aimed at keeps the aim down to this far below the mean sea, m (her waterline rides the waves)")]
        public float holdBelow = 0.8f;
        [Tooltip("...and this far past her outline (bow, stern, sides, mast tops), m")]
        public float holdMargin = 3f;
        AmmoType aimAmmo;      // what the aimed side has loaded
        // The last solution of the flights (reused while nothing moves)
        Vector3 zoneOrigin, zoneAcross, zoneDepth, solvedAim, solvedShipPos;
        Vector2 zoneMin, zoneMax;
        /// <summary>Where a deck's broadside lands: a band from its foremost gun's fall (a) to its aftmost's (b), r = spread.</summary>
        struct DeckMark { public Vector2 a, b; public float r; }
        readonly List<DeckMark> gunMarks = new List<DeckMark>(8);   // per gun deck of the aimed side (zone coordinates: across, depth)
        readonly List<List<Vector3>> gunPaths = new List<List<Vector3>>(8);   // per gun deck: the middle gun's flight (pooled)
        int gunPathCount;
        readonly List<List<int>> decks = new List<List<int>>(8);   // the aimed side's live guns by deck, bow to stern (pooled)
        int deckCount;
        readonly List<float> deckYs = new List<float>(8);
        readonly int[] deckPick = new int[3];
        [Tooltip("Guns this close in height (m, ship space) are on the same deck: one arc and one band each")]
        public float deckGap = 0.9f;
        [Tooltip("Flights worked out again at most this often while the aim or the ship moves, per second")]
        public float solveRateMoving = 20f;
        [Tooltip("...and at least this often when nothing moves (the ship rides the waves), per second")]
        public float solveRateIdle = 5f;
        float[] fanRange = new float[0];   // per kind of shot: its reach from this ship (refreshed now and then)
        float[] fanMin = new float[0];     // ...and the nearest it can fall (the lowest gun at full depression)
        float fanRangeTime = float.NegativeInfinity, fanShow;
        bool zoneFlat;
        float zoneY;
        readonly Vector2[] corners = new Vector2[4];
        float solvedTime = float.NegativeInfinity, solvedShipYaw;
        Broadside solvedSide = Broadside.Other;
        bool solvedOnShip;
        int solvedGuns = -1;
        float[] elevationHint = new float[0];   // per gun: its last elevation (a starting point for the next)
        float aimStop = float.PositiveInfinity;   // aiming at a ship: the flight ends at her side, this far along the line of fire
        readonly RaycastHit[] rayHits = new RaycastHit[16];
        float range, flightTime, maxRange;
        // The spread from the last solution (M5.6): the circle's radius fully converged (degrees, without the grape cone),
        // the grape cone (degrees), and how far short / long one degree of it falls on the water (m)
        float circleDeg, coneDeg, farPerDeg, nearPerDeg;
        float convergence;   // the aimed side's, 0..1
        bool outOfRange;
        Cannon aimReference;   // the middle gun of the aimed side
        float aimElevation, aimYaw;
        SailingGame.UI.Toolkit.HudLabels labels;   // #293: the range, flight time and readiness texts, UI Toolkit
        Camera cam;
        SailingGame.CameraControl.ShipCamera shipCamera;
        TargetSelector selector;
        GunLaying laying;   // on trial (M10.8): aims the player's guns at a point in the third-person views
        Material pulledMaterial;   // GunLaying on: the facing fan, depth-tested (ships hide it), pulled over the waves
        float pixelSize;   // world size of one pixel at 1 m from the camera

        void OnEnable()
        {
            cannons = GetComponent<ShipCannons>();
            helm = GetComponent<SailingGame.Ship.ShipHelmControl>();
            elevationHint = new float[cannons.cannons.Length];
            System.Array.Fill(elevationHint, float.NaN);
            zoneMesh = new Mesh { name = "Aim Zone", indexFormat = IndexFormat.UInt32 };
            arcMesh = new Mesh { name = "Aim Arc", indexFormat = IndexFormat.UInt32 };
            hitMesh = new Mesh { name = "Aim Hits", indexFormat = IndexFormat.UInt32 };
            zoneMesh.MarkDynamic();
            arcMesh.MarkDynamic();
            hitMesh.MarkDynamic();
            if (overlayMaterial != null)
            {
                // The marks on the water are drawn over the waves (a wave crest must not cut the band into patches)
                zoneMaterial = new Material(overlayMaterial) { name = "Aim Zone (over water)" };
                zoneMaterial.SetFloat("_ZTest", (float)CompareFunction.Always);
                zoneMaterial.SetFloat("_HiddenAlpha", 0f);
                // The rings where the balls fall: depth-tested and laid on the waves, so a ship in front hides them
                hitMaterial = new Material(overlayMaterial) { name = "Aim Hits (depth-tested)" };
                hitMaterial.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
                hitMaterial.SetFloat("_HiddenAlpha", 0f);
            }
            CannonballSystem.Impact += OnImpact;
            SailingGame.UI.Toolkit.HudRoot.Late(TickLabels);
        }

        void OnDisable()
        {
            CannonballSystem.Impact -= OnImpact;
            SailingGame.UI.Toolkit.HudRoot.Unlate(TickLabels);
            labels?.Hide();
            if (zoneMesh != null) Destroy(zoneMesh);
            if (arcMesh != null) Destroy(arcMesh);
            if (zoneMaterial != null) Destroy(zoneMaterial);
            if (hitMesh != null) Destroy(hitMesh);
            if (hitMaterial != null) Destroy(hitMaterial);
            if (pulledMaterial != null) Destroy(pulledMaterial);
        }

        void OnImpact(Object owner, Vector3 pos, bool skip)
        {
            if (owner == cannons) hits.Add(new HitMark { pos = pos, time = Time.time, skip = skip });
        }

        void Update()
        {
            HasAim = false;
            cam = Camera.main;
            if (cam == null || cannons == null) return;
            if (SailingGame.CameraControl.ShipCamera.Flying) return;   // free flight: no aim, no fire (M10.4)
            using var perf = PerfTimer.Measure("Aiming");
            pixelSize = 2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height);
            var ocean = OceanFFT.Instance;

            verts.Clear(); colors.Clear(); tris.Clear();
            if (shipCamera == null && cam != null) shipCamera = cam.GetComponent<SailingGame.CameraControl.ShipCamera>();
            if (selector == null) selector = GetComponent<TargetSelector>();
            if (laying == null) laying = GetComponent<GunLaying>();
            bool pointAim = laying != null && laying.isActiveAndEnabled;   // every view, the deck too (step 4)
            if (!pointAim)   // GunLaying (M10.8) aims instead: no aim on the water here, the fans and hit rings stay
                using (PerfTimer.Measure("Aiming.Aim")) Aim(ocean);
            using var fans = PerfTimer.Measure("Aiming.Draw");   // the range fans, arcs, hit marks and their meshes
            // The side facing the enemy: over the waves (crests must not cut it up)
            AddRangeFans(ocean != null ? ocean.SeaLevel : 0f, true);
            if (pointAim && overlayMaterial != null)
            {
                // GunLaying (M10.8): ships hide the fan (the own one too); the waves don't — pulled toward the camera
                if (pulledMaterial == null)
                {
                    pulledMaterial = new Material(overlayMaterial) { name = "Aim Zone (hidden by ships)" };
                    pulledMaterial.SetFloat("_ZTest", (float)CompareFunction.LessEqual);
                    pulledMaterial.SetFloat("_HiddenAlpha", 0f);
                }
                GunLaying.PullToEye(verts, cam.transform.position);
                GunLaying.Soften(colors);
                Draw(zoneMesh, pulledMaterial);
            }
            else Draw(zoneMesh, zoneMaterial);

            // The arc goes into the depth-tested mesh (hidden behind the hull and sails)
            verts.Clear(); colors.Clear(); tris.Clear();
            // The other side: depth-tested, so it never draws over the own hull
            AddRangeFans(ocean != null ? ocean.SeaLevel : 0f, false);
            if (HasAim) AddGunArcs();
            if (HasAim && showMiddleArc) AddArc();
            if (pointAim && pulledMaterial != null)
            {
                // GunLaying: the other side the same way as the facing one (its own material let the hull show it through
                // on one side, user 2026-12-14)
                GunLaying.PullToEye(verts, cam.transform.position);
                GunLaying.Soften(colors);
                Draw(arcMesh, pulledMaterial);
            }
            else Draw(arcMesh, overlayMaterial);

            verts.Clear(); colors.Clear(); tris.Clear();
            AddHitMarks(ocean);
            Draw(hitMesh, hitMaterial);
        }

        void Aim(OceanFFT ocean)
        {
            var mouse = Mouse.current;
            if (mouse == null || cannons.cannons.Length == 0) return;

            // While the camera looks round (wheel button held) the aim stays where it was.
            // Over another ship the aim is the point on her (side, mast) under the cursor, not the water behind her
            float sea = ocean != null ? ocean.SeaLevel : 0f;
            bool orbiting = shipCamera != null ? shipCamera.IsLooking : mouse.middleButton.isPressed;
            if (!orbiting)
            {
                Ray ray = cam.ScreenPointToRay(mouse.position.ReadValue());
                aimTarget = null;
                using var pick = PerfTimer.Measure("Aiming.Pick");   // what is under the cursor
                if (ShipHitZones.All.Count > 1)
                {
                    ShipHitZones.SyncAll();
                    int n = Physics.RaycastNonAlloc(ray, rayHits, 3000f, ~0, QueryTriggerInteraction.Ignore);
                    float nearest = float.MaxValue;
                    for (int i = 0; i < n; i++)
                    {
                        if (rayHits[i].distance >= nearest) continue;
                        if (!ShipHitZones.Lookup(rayHits[i].collider, out var ship, out _, out _)) continue;
                        if (ship.gameObject == gameObject) continue;
                        nearest = rayHits[i].distance;
                        aimPoint = rayHits[i].point;
                        aimTarget = ship.transform;
                    }
                    // Not on her hull or a spar (the sails, the rigging, the gaps between the masts have no collider):
                    // anywhere over a ship, from the waterline to the mast tops, the point is in her centre plane —
                    // at her true distance, at the height under the cursor (chain shot at the sails)
                    if (aimTarget == null)
                    {
                        float bestT = float.MaxValue;
                        foreach (var z in ShipHitZones.All)
                        {
                            if (z.gameObject == gameObject || !z.gameObject.activeInHierarchy) continue;
                            // The ship already aimed at holds the aim a little past her outline: the cursor on her
                            // edge (the ends, the waterline as she rides the waves) doesn't flip it on and off her
                            bool holds = z.transform == heldShip;
                            if (RigPoint(z, ray, out Vector3 p, out float t, holds ? holdMargin : 0f, holds ? holdBelow : 0f) && t < bestT)
                            {
                                bestT = t;
                                aimPoint = p;
                                aimTarget = z.transform;
                            }
                        }
                    }
                }
                if (aimTarget == null)
                {
                    if (ray.direction.y > -1e-4f) return;   // above the horizon
                    aimPoint = ray.origin + ray.direction * ((sea - ray.origin.y) / ray.direction.y);
                }
                else aimLocal = aimTarget.InverseTransformPoint(aimPoint);
            }
            else if (aimTarget != null) aimPoint = aimTarget.TransformPoint(aimLocal);
            // On her or on the water, with a band between (the waves lift and drop her waterline through the mean sea):
            // a new ship takes the aim only clearly above the water, the one aimed at keeps it a little below
            bool held = aimTarget != null && aimTarget == heldShip;
            bool onShip = aimTarget != null && aimPoint.y > sea + (held ? -holdBelow : takeAbove);
            if (onShip) aimPoint.y = Mathf.Max(aimPoint.y, sea + 0.1f);
            heldShip = onShip ? aimTarget : null;

            // Which side faces the point
            Vector3 toAim = aimPoint - transform.position;
            float best = float.NegativeInfinity;
            Broadside side = Broadside.Port;
            for (int s = 0; s < 2; s++)
            {
                Vector3 d = Vector3.zero;
                foreach (var c in cannons.cannons)
                    if ((int)c.side == s && c.pivot != null) d += cannons.FireLine(c);
                if (d.sqrMagnitude < 1e-6f) continue;
                float dot = Vector3.Dot(toAim, d.normalized);
                if (dot > best) { best = dot; side = (Broadside)s; }
            }
            if (float.IsNegativeInfinity(best)) return;

            sideGuns.Clear();
            for (int i = 0; i < cannons.cannons.Length; i++)
                if (cannons.cannons[i].side == side && cannons.cannons[i].pivot != null && cannons.CanFire(i)) sideGuns.Add(i);
            if (sideGuns.Count == 0) return;   // every gun on that side is wrecked
            Vector3 fwd = transform.forward;
            if (alongShip.Length != cannons.cannons.Length) alongShip = new float[cannons.cannons.Length];
            foreach (int i in sideGuns) alongShip[i] = Vector3.Dot(cannons.cannons[i].pivot.position, fwd);
            byAlong ??= (a, b) => alongShip[b].CompareTo(alongShip[a]);
            sideGuns.Sort(byAlong);
            Cannon reference = aimReference = cannons.cannons[sideGuns[sideGuns.Count / 2]];

            // The guns turn toward the point (a few degrees) and rise for its distance
            if (helm != null) helm.AimAt(side, aimPoint, onShip ? aimTarget : null);
            else cannons.SetAimPoint(side, aimPoint, onShip ? aimTarget : null);
            AimedSide = side;
            HasAim = true;
            var ammo = cannons.LoadedAmmo(side);
            float reload = cannons.ReloadRemaining(side);
            Color baseColor = outOfRange ? outOfRangeColor : reload > 0f ? reloadingColor : readyColor;

            // The flights are worked out again only when something moved enough to show (it is the costly part):
            // at most solveRateMoving times a second, and at least solveRateIdle (the ship rides the waves)
            float now = Time.time;
            float yaw = transform.eulerAngles.y;
            bool changed = side != solvedSide || ammo != aimAmmo || onShip != solvedOnShip || sideGuns.Count != solvedGuns;
            bool moved = (aimPoint - solvedAim).sqrMagnitude > 0.09f || (transform.position - solvedShipPos).sqrMagnitude > 0.09f ||
                         Mathf.Abs(Mathf.DeltaAngle(yaw, solvedShipYaw)) > 0.2f;
            if (changed || (moved && now - solvedTime > 1f / Mathf.Max(solveRateMoving, 1f)) || now - solvedTime > 1f / Mathf.Max(solveRateIdle, 0.5f))
            {
                using var solveTimer = PerfTimer.Measure("Aiming.Solve");
                if (changed) System.Array.Fill(elevationHint, float.NaN);
                solvedSide = side; solvedOnShip = onShip; solvedGuns = sideGuns.Count;
                solvedAim = aimPoint; solvedShipPos = transform.position; solvedShipYaw = yaw; solvedTime = now;
                aimAmmo = ammo;
                Solve(reference, ammo, onShip, sea);
                baseColor = outOfRange ? outOfRangeColor : reload > 0f ? reloadingColor : readyColor;
            }
            float fade = reload > 0f ? reloadingFade : 1f;
            zoneFlat = !onShip;
            zoneY = sea + heightAboveWater;
            DrawMarks(baseColor, fade);
            if (fireWithLeftMouse && mouse.leftButton.wasPressedThisFrame && !SailingGame.UI.StatsWindow.IsOpen &&
                !SailingGame.UI.ShipSelectWindow.IsOpen && !SailingGame.AI.BattleManager.PlayerFireHeld && !SailingGame.UI.ActivePause.On && !SailingGame.UI.GameMenu.Blocks(mouse.position.ReadValue()) &&
                !SailingGame.UI.BattleMinimap.Blocks(mouse.position.ReadValue()) && !SailingGame.UI.BattleSpeed.Blocks(mouse.position.ReadValue()) && !SailingGame.UI.CrewOrdersHud.Blocks(mouse.position.ReadValue()) && !SailingGame.UI.CareerVoyage.Blocks(mouse.position.ReadValue()) &&
                !SailingGame.UI.CheckListPanel.Blocks(mouse.position.ReadValue()) && !SailingGame.UI.WeatherOverlay.Blocks(mouse.position.ReadValue()) &&
                !SailingGame.UI.BattleSummaryWindow.Blocks(mouse.position.ReadValue()))
            {
                // Fire at the aim that was on the screen when the button went down: a jerk of the mouse in the same
                // frame doesn't throw the broadside off (from here on ShipCannons holds the aim for the whole ripple)
                Broadside fireSide = side;
                if (shownAim.valid && shownAim.frame == Time.frameCount - 1)
                {
                    fireSide = shownAim.side;
                    Vector3 p = shownAim.target != null ? shownAim.target.TransformPoint(shownAim.point) : shownAim.point;
                    if (helm != null) helm.AimAt(fireSide, p, shownAim.target);
                    else cannons.SetAimPoint(fireSide, p, shownAim.target);
                }
                if (helm != null) helm.Fire(fireSide, true);
                else cannons.Fire(fireSide, true);
            }
            var shipTarget = onShip ? aimTarget : null;
            shownAim = new ShownAim
            {
                valid = true, frame = Time.frameCount, side = side, target = shipTarget,
                point = shipTarget != null ? shipTarget.InverseTransformPoint(aimPoint) : aimPoint,
            };
        }

        struct ShownAim { public bool valid; public int frame; public Broadside side; public Transform target; public Vector3 point; }
        ShownAim shownAim;

        /// <summary>
        /// Does the ray pass through a ship's whole outline (hull and rig: beam × length × waterline..mast tops)?
        /// Then the point where it crosses her centre plane (or the middle of its way through, looking along her).
        /// </summary>
        static bool RigPoint(ShipHitZones ship, Ray ray, out Vector3 point, out float distance, float margin = 0f,
                             float below = 0f)
        {
            point = Vector3.zero;
            distance = 0f;
            var hull = ship.Hull;
            if (hull == null) return false;
            float w = 0f;
            foreach (float hw in hull.halfWidths) w = Mathf.Max(w, hw);
            float top = hull.deckY + 6f;
            foreach (var m in ship.Masts) top = Mathf.Max(top, m.top);
            Vector3 min = new Vector3(hull.centerX - w - 0.5f - margin, hull.waterlineY - 0.5f - below, hull.zMin - margin);
            Vector3 max = new Vector3(hull.centerX + w + 0.5f + margin, top + margin, hull.zMax + margin);
            Transform t = ship.transform;
            Vector3 o = t.InverseTransformPoint(ray.origin), d = t.InverseTransformDirection(ray.direction);
            float tIn = 0f, tOut = float.MaxValue;
            for (int k = 0; k < 3; k++)
            {
                if (Mathf.Abs(d[k]) < 1e-6f)
                {
                    if (o[k] < min[k] || o[k] > max[k]) return false;
                    continue;
                }
                float a = (min[k] - o[k]) / d[k], b = (max[k] - o[k]) / d[k];
                if (a > b) (a, b) = (b, a);
                tIn = Mathf.Max(tIn, a);
                tOut = Mathf.Min(tOut, b);
                if (tIn > tOut) return false;
            }
            float tc = Mathf.Abs(d.x) > 1e-3f ? (hull.centerX - o.x) / d.x : -1f;
            distance = tc >= tIn && tc <= tOut ? tc : 0.5f * (tIn + tOut);
            point = t.TransformPoint(o + d * distance);
            return true;
        }

        /// <summary>The aimed side's live guns (sideGuns, bow to stern) split into decks by their height in the ship.</summary>
        void GroupDecks()
        {
            deckYs.Clear();   // per deck: the height of its first gun
            deckCount = 0;
            foreach (int gi in sideGuns)
            {
                float y = transform.InverseTransformPoint(cannons.cannons[gi].pivot.position).y;
                int d = -1;
                for (int j = 0; j < deckCount; j++)
                    if (Mathf.Abs(deckYs[j] - y) < deckGap) { d = j; break; }
                if (d < 0)
                {
                    if (decks.Count <= deckCount) decks.Add(new List<int>(32));
                    decks[deckCount].Clear();
                    deckYs.Add(y);
                    d = deckCount++;
                }
                decks[d].Add(gi);
            }
        }

        /// <summary>Works out the flights: the middle gun's (range, time, arc) and where every gun's ball lands (the zone).</summary>
        void Solve(Cannon reference, AmmoType ammo, bool onShip, float sea)
        {
            Vector3 muzzle = reference.MuzzlePosition;
            zoneFlatSolve = !onShip;
            int refIndex = System.Array.IndexOf(cannons.cannons, reference);
            cannons.LayFor(reference, ammo, aimPoint, out aimElevation, out aimYaw, elevationHint[refIndex]);
            elevationHint[refIndex] = aimElevation;
            float want = Vector3.Dot(aimPoint - muzzle, cannons.FireLine(reference, aimYaw));
            float topElevation = cannons.ElevationLimits(ammo).y;
            maxRange = cannons.RangeAt(reference, ammo, topElevation, 0f, aimYaw);
            outOfRange = onShip
                ? cannons.HeightAtRange(reference, ammo, topElevation, aimYaw, want) < aimPoint.y - 0.5f
                : want > maxRange + 1f;
            aimStop = onShip ? want : float.PositiveInfinity;

            // Spread, from the reference gun. On the water: up / down spread → short / long, left / right → sideways.
            // On a ship's side: up / down and sideways on a plane across the line of fire
            cannons.Predict(reference, ammo, aimElevation, 0f, aimYaw, out Vector3 hit, out flightTime, null, 0.08f, aimStop);
            range = Vector3.Dot(hit - muzzle, cannons.FireLine(reference, aimYaw));
            // The circle fully converged (2 standard deviations, M5.6); grapeshot: the pellets' cone too. How far short and
            // long it reaches on the water is worked out for it once and scaled as the side converges
            circleDeg = 2f * ammo.SpreadSigmaDeg(Mathf.Max(range, 1f));
            coneDeg = ammo.PelletCone;
            float probe = Mathf.Max(circleDeg + coneDeg, 0.01f);
            if (onShip) farPerDeg = nearPerDeg = 0f;
            else
            {
                farPerDeg = Mathf.Max(0f, cannons.RangeAt(reference, ammo, aimElevation, -probe, aimYaw) - range) / probe;
                nearPerDeg = Mathf.Max(0f, range - cannons.RangeAt(reference, ammo, aimElevation, probe, aimYaw)) / probe;
            }
            Vector3 ext = CircleExtent(cannons.SpreadScale(solvedSide));
            float far = ext.y, near = ext.z, lateral = ext.x;

            // Where each gun's ball falls (or meets the ship), laid the way it will be when it fires; the zone is one
            // rounded rectangle around all of them plus the spread: flat at sea level drawn over the waves, or upright
            // on the target ship's side
            Vector3 v = Vector3.Cross(Vector3.up, cannons.FireLine(reference, aimYaw));   // across
            Vector3 u = onShip ? Vector3.up : cannons.FireLine(reference, aimYaw);       // depth along the shot / up the side
            Vector3 o = onShip ? hit - cannons.FireLine(reference, aimYaw) * 0.3f : new Vector3(hit.x, sea, hit.z);
            float vMin = float.MaxValue, vMax = float.MinValue, uMin = float.MaxValue, uMax = float.MinValue;
            // Each ball's mark: as wide as its spread across (grapeshot: where the pellets go); scaled every frame as it converges
            float spread = lateral;
            gunMarks.Clear();
            gunPathCount = 0;
            GroupDecks();
            for (int d = 0; d < deckCount; d++)
            {
                // Per deck: the foremost and the aftmost gun mark the ends of where its balls fall, the middle one draws the arc
                var deck = decks[d];
                int first = deck[0], last = deck[deck.Count - 1], mid = deck[deck.Count / 2];
                Vector2 a = Vector2.zero, b = Vector2.zero;
                deckPick[0] = first; deckPick[1] = mid; deckPick[2] = last;
                for (int pi = 0; pi < 3; pi++)
                {
                    int gi = deckPick[pi];
                    if (pi > 0 && (gi == first || (pi == 2 && gi == mid))) continue;   // short decks: each gun once
                    var c = cannons.cannons[gi];
                    cannons.LayFor(c, ammo, aimPoint, out float e, out float y, elevationHint[gi]);
                    elevationHint[gi] = e;
                    float stop = onShip ? Vector3.Dot(aimPoint - c.MuzzlePosition, cannons.FireLine(c, y)) : float.PositiveInfinity;
                    List<Vector3> flight = null;
                    if (gi == mid)
                    {
                        if (gunPaths.Count <= gunPathCount) gunPaths.Add(new List<Vector3>(64));
                        flight = gunPaths[gunPathCount++];
                        flight.Clear();
                    }
                    cannons.Predict(c, ammo, e, 0f, y, out Vector3 h, out _, flight, 0.05f, stop);
                    var m = new Vector2(Vector3.Dot(h - o, v), Vector3.Dot(h - o, u));
                    if (gi == first) a = m;
                    if (gi == last) b = m;
                    vMin = Mathf.Min(vMin, m.x); vMax = Mathf.Max(vMax, m.x);
                    uMin = Mathf.Min(uMin, m.y); uMax = Mathf.Max(uMax, m.y);
                }
                gunMarks.Add(new DeckMark { a = a, b = b, r = spread });
            }
            vMin -= lateral; vMax += lateral; uMin -= near; uMax += far;
            zoneOrigin = o; zoneAcross = v; zoneDepth = u;
            zoneMin = new Vector2(vMin, uMin); zoneMax = new Vector2(vMax, uMax);

            // The arc of the middle gun
            path.Clear();
            cannons.Predict(aimReference, ammo, aimElevation, 0f, aimYaw, out _, out _, path, 0.02f, aimStop);
        }

        /// <summary>
        /// The circle where ~86% of the balls land at a spread scale (1 = fully converged), m: x = across, y = long, z = short
        /// (on a ship's side: y, z = up, down).
        /// </summary>
        Vector3 CircleExtent(float scale)
        {
            float deg = circleDeg * scale + coneDeg;
            float across = Mathf.Max(0.3f, range * Mathf.Tan(deg * Mathf.Deg2Rad));
            if (!zoneFlatSolve) return new Vector3(across, across, across);
            return new Vector3(across, Mathf.Max(0.5f, farPerDeg * deg), Mathf.Max(0.5f, nearPerDeg * deg));
        }
        bool zoneFlatSolve;

        /// <summary>The zone on the water (or on the target's side), from the last solution; rebuilt every frame (it faces the camera).</summary>
        Vector3 At(float a, float b)
        {
            Vector3 p = zoneOrigin + zoneAcross * a + zoneDepth * b;
            if (zoneFlat) p.y = zoneY;
            return p;
        }

        /// <summary>Per gun deck, a band from where its first to its last gun's ball lands (or meets the ship), as wide as the spread.</summary>
        void DrawMarks(Color baseColor, float fade)
        {
            const int Steps = 20;
            Vector3 camPos = cam.transform.position;
            float vMin = float.MaxValue, vMax = float.MinValue, uMin = float.MaxValue, uMax = float.MinValue;
            Vector3 now = CircleExtent(cannons.SpreadScale(AimedSide));
            convergence = cannons.Convergence(AimedSide);
            foreach (var g in gunMarks)
            {
                // A band (stadium) from the deck's first fall to its last, as wide as the spread now
                Vector2 mid2 = 0.5f * (g.a + g.b);
                Vector3 c = At(mid2.x, mid2.y);
                float r = Mathf.Max(now.x, markMinPixels * pixelSize * Vector3.Distance(camPos, c));
                Vector2 axis = g.b - g.a;
                Vector2 dir = axis.sqrMagnitude > 1e-6f ? axis.normalized : Vector2.right;
                Vector2 nrm = new Vector2(-dir.y, dir.x);
                line.Clear();
                for (int end = 0; end < 2; end++)
                {
                    Vector2 cen = end == 0 ? g.b : g.a;
                    Vector2 fwd2 = end == 0 ? dir : -dir, side2 = end == 0 ? nrm : -nrm;
                    for (int j = 0; j <= Steps / 2; j++)
                    {
                        float ang = Mathf.PI * j / (Steps / 2);
                        Vector2 q = cen + (side2 * Mathf.Cos(ang) + fwd2 * Mathf.Sin(ang)) * r;
                        line.Add(At(q.x, q.y));
                    }
                }
                int centre = verts.Count;
                verts.Add(c);
                colors.Add(WithAlpha(baseColor, fillAlpha * fade * 1.5f));
                int ring = verts.Count, nr = line.Count;
                foreach (var p in line) { verts.Add(p); colors.Add(WithAlpha(baseColor, fillAlpha * fade * 0.5f)); }
                for (int k = 0; k < nr; k++) { tris.Add(centre); tris.Add(ring + k); tris.Add(ring + (k + 1) % nr); }
                AddRibbon(line, true, outlinePixels * 1.3f, WithAlpha(baseColor, outlineAlpha * 1.4f * fade));
                vMin = Mathf.Min(vMin, Mathf.Min(g.a.x, g.b.x) - r); vMax = Mathf.Max(vMax, Mathf.Max(g.a.x, g.b.x) + r);
                uMin = Mathf.Min(uMin, Mathf.Min(g.a.y, g.b.y) - r); uMax = Mathf.Max(uMax, Mathf.Max(g.a.y, g.b.y) + r);
            }
            if (gunMarks.Count == 0) return;
            // The convergence circle round the aim (M5.6): now, and the faint one it can still close to
            Vector3 best = CircleExtent(1f);
            AddCircle(best, WithAlpha(baseColor, convergedAlpha * fade), convergedPixels);
            Color ringColor = Color.Lerp(unconvergedColor, baseColor, convergence * convergence);
            AddCircle(now, WithAlpha(ringColor, convergenceAlpha * fade), convergencePixels);
            vMin = Mathf.Min(vMin, -now.x); vMax = Mathf.Max(vMax, now.x);
            uMin = Mathf.Min(uMin, -now.z); uMax = Mathf.Max(uMax, now.y);
            labelLeft = At(vMin, uMax);
            labelRight = At(vMax, uMax);
            labelNear = At(0.5f * (vMin + vMax), uMin);
        }

        /// <summary>An ellipse round the aim (zone coordinates 0, 0): x across, y long / up, z short / down.</summary>
        void AddCircle(Vector3 e, Color color, float pixels)
        {
            const int N = 48;
            line.Clear();
            for (int j = 0; j < N; j++)
            {
                float a = j / (float)N * Mathf.PI * 2f, sn = Mathf.Sin(a);
                line.Add(At(Mathf.Cos(a) * e.x, sn * (sn >= 0f ? e.y : e.z)));
            }
            AddRibbon(line, true, pixels, color);
        }

        /// <summary>
        /// Locked on an enemy (TargetSelector.FansOn): from each side, the water its guns can reach — from the foremost to the aftmost live gun,
        /// each turned as far as it goes — out to the reach of every kind of shot (the loaded one a little stronger).
        /// </summary>
        void AddRangeFans(float sea, bool facingPass)
        {
            bool locked = showRangeFans && selector != null && selector.FansOn;
            if (facingPass) fanShow = Mathf.MoveTowards(fanShow, locked ? 1f : 0f, Time.deltaTime * 2f);
            if (fanShow <= 0.001f) return;
            int kinds = cannons.ammoTypes.Length;
            if (fanRange.Length != kinds) { fanRange = new float[kinds]; fanMin = new float[kinds]; fanRangeTime = float.NegativeInfinity; }
            if (facingPass && Time.time - fanRangeTime > 1f)
            {
                fanRangeTime = Time.time;
                // The farthest any live gun reaches: the highest one (the upper deck carries farther than the lower);
                // the nearest: the lowest one at full depression (closer in, under the ship, no gun bears)
                Cannon any = null, low = null;
                for (int i = 0; i < cannons.cannons.Length; i++)
                {
                    var c = cannons.cannons[i];
                    if (c.pivot == null || !cannons.CanFire(i)) continue;
                    if (any == null || c.pivot.position.y > any.pivot.position.y) any = c;
                    if (low == null || c.pivot.position.y < low.pivot.position.y) low = c;
                }
                if (any != null)
                    for (int k = 0; k < kinds; k++)
                    {
                        var a = cannons.Ammo(k);
                        if (a == null) continue;
                        Vector2 lim = cannons.ElevationLimits(a);
                        fanRange[k] = cannons.RangeAt(any, a, lim.y, 0f, 0f);
                        fanMin[k] = Mathf.Max(0f, cannons.RangeAt(low, a, lim.x, 0f, 0f));
                    }
            }
            float y = sea + heightAboveWater + (facingPass ? 0f : 0.4f);
            bool onDeck = shipCamera != null && shipCamera.Mode == SailingGame.CameraControl.CameraMode.Aim;
            Vector3 enemy = selector != null && selector.Current != null ? selector.Current.transform.position : transform.position;
            for (int side = 0; side < 2; side++)
            {
                Cannon fore = null, aft = null;
                float fMax = float.MinValue, fMin = float.MaxValue;
                Vector3 fwd = transform.forward;
                for (int i = 0; i < cannons.cannons.Length; i++)
                {
                    var c = cannons.cannons[i];
                    if ((int)c.side != side || c.pivot == null || !cannons.CanFire(i)) continue;
                    float f = Vector3.Dot(c.pivot.position, fwd);
                    if (f > fMax) { fMax = f; fore = c; }
                    if (f < fMin) { fMin = f; aft = c; }
                }
                if (fore == null) continue;
                bool facing = Vector3.Dot(cannons.FireLine(fore), enemy - fore.MuzzlePosition) > 0f;
                if (facing != facingPass) continue;
                Vector3 p0 = fore.MuzzlePosition, p1 = aft.MuzzlePosition;
                p0.y = p1.y = y;
                Vector3 d0 = cannons.FireLine(fore, cannons.TraverseLimit * Mathf.Sign(Vector3.Dot(Vector3.Cross(Vector3.up, cannons.FireLine(fore)), fwd)));
                Vector3 d1 = cannons.FireLine(aft, -cannons.TraverseLimit * Mathf.Sign(Vector3.Dot(Vector3.Cross(Vector3.up, cannons.FireLine(aft)), fwd)));
                d0.y = d1.y = 0f;
                d0.Normalize(); d1.Normalize();
                int loaded = cannons.LoadedAmmoIndex((Broadside)side);
                for (int k = 0; k < kinds; k++)
                {
                    var ammo = cannons.Ammo(k);
                    if (ammo == null) continue;
                    float R = fanRange[k];
                    if (R <= 1f) continue;
                    Color col = fanColors.Length > 0 ? fanColors[Mathf.Min(k, fanColors.Length - 1)] : Color.white;
                    float strength = (k == loaded ? 1f : 0.55f) * fanShow;
                    // The far edge: from the fore gun's reach round to the aft gun's
                    line.Clear();
                    const int Steps = 16;
                    for (int j = 0; j <= Steps; j++)
                    {
                        float t = j / (float)Steps;
                        Vector3 dir = Vector3.Slerp(d0, d1, t);
                        line.Add(Vector3.Lerp(p0, p1, t) + dir * R);
                    }
                    // GunLaying (M10.8): the fans without the fill, lines only
                    if (k == loaded && (laying == null || !laying.isActiveAndEnabled)) AddFanFill(p0, p1, d0, d1, ammo, fanMin[k], R, col, Steps, onDeck);
                    AddRibbon(line, false, k == loaded ? 3f : 2.2f, WithAlpha(col, fanAlpha * strength));
                }
                // The two straight edges end where the loaded shot ends (they went on to the round shot's reach whatever
                // was loaded, so with grape the cone looked twice as long as it reached; user 2026-12-08). MECHANICS.md -> M10
                float far = loaded >= 0 && loaded < fanRange.Length && fanRange[loaded] > 1f ? fanRange[loaded] : 0f;
                if (far <= 0f) foreach (float r in fanRange) far = Mathf.Max(far, r);
                Color edge = WithAlpha(Color.white, fanAlpha * 0.6f * fanShow);
                // M5.9 (HonestFan, with GunLaying): the outer edges thicker; the inner ones — the fore gun turned aft to its
                // limit, the aft gun forward — thin and dashed: inside them every gun bears (user 2026-12-14)
                bool honest = laying != null && laying.isActiveAndEnabled;
                float edgePx = honest ? HonestOuterPixels : 1.8f;
                line.Clear(); line.Add(p0); line.Add(p0 + d0 * far); AddRibbon(line, false, edgePx, edge);
                line.Clear(); line.Add(p1); line.Add(p1 + d1 * far); AddRibbon(line, false, edgePx, edge);
                if (honest)
                {
                    Vector3 i0 = cannons.FireLine(fore, -cannons.TraverseLimit * Mathf.Sign(Vector3.Dot(Vector3.Cross(Vector3.up, cannons.FireLine(fore)), fwd)));
                    Vector3 i1 = cannons.FireLine(aft, cannons.TraverseLimit * Mathf.Sign(Vector3.Dot(Vector3.Cross(Vector3.up, cannons.FireLine(aft)), fwd)));
                    i0.y = i1.y = 0f;
                    DashedEdge(p0, i0.normalized, far, edge);
                    DashedEdge(p1, i1.normalized, far, edge);
                }
            }
        }

        const float HonestOuterPixels = 2.6f, HonestInnerPixels = 1.1f;   // M5.9: the honest fan's edges, px
        const float HonestDash = 9f, HonestGap = 7f;                      // m: its inner edges' dashes

        /// <summary>M5.9: an inner edge of the honest fan, dashed, from the gun out to <paramref name="far"/>.</summary>
        void DashedEdge(Vector3 from, Vector3 dir, float far, Color color)
        {
            for (float d = 0f; d < far; d += HonestDash + HonestGap)
            {
                line.Clear();
                line.Add(from + dir * d);
                line.Add(from + dir * Mathf.Min(d + HonestDash, far));
                AddRibbon(line, false, HonestInnerPixels, color);
            }
        }

        /// <summary>The ideal band of a shot, m from the side: <see cref="idealFrom"/>..1 of its effective range (M5.6).</summary>
        Vector2 IdealBand(AmmoType ammo, float minR, float R)
        {
            float outer = Mathf.Min(ammo.effectiveShare * ammo.spreadRange, R * 0.95f);
            float inner = Mathf.Clamp(outer * idealFrom, minR, outer);
            return new Vector2(inner, Mathf.Max(outer, inner));
        }

        /// <summary>
        /// How strong the loaded shot's fill is at <paramref name="d"/> m off the side (0..1): none closer than the
        /// guns can fall, rising to full over the ideal band, fading out to its reach, none past it.
        /// </summary>
        float FillProfile(float d, float minR, Vector2 ideal, float R, bool onDeck)
        {
            float a;
            if (d <= minR || d >= R) a = 0f;
            else if (d < ideal.x) a = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(minR, ideal.x, d));
            else if (d <= ideal.y) a = 1f;
            else a = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(ideal.y, R, d));
            // From the deck a fill near the ship tints all the near sea in the narrow view
            if (onDeck) a *= Mathf.Clamp01(d / Mathf.Max(deckFillClear, 1f));
            return a;
        }

        /// <summary>
        /// The loaded shot's fill: clear under the ship and past the reach, strongest over its ideal band
        /// (<see cref="IdealBand"/>), more transparent the farther from it. MECHANICS.md -> M10.2.
        /// </summary>
        void AddFanFill(Vector3 p0, Vector3 p1, Vector3 d0, Vector3 d1, AmmoType ammo, float minR, float R, Color col,
                        int steps, bool onDeck)
        {
            minR = Mathf.Clamp(minR, 0f, R * 0.9f);
            Vector2 ideal = IdealBand(ammo, minR, R);
            // Rows across the fan: 4 between each pair of the profile's knees (minR, ideal in, ideal out, reach)
            const int Sub = 4;
            float[] knees = { minR, ideal.x, ideal.y, R };
            int rows = (knees.Length - 1) * Sub + 1;
            int start = verts.Count;
            for (int j = 0; j <= steps; j++)
            {
                float t = j / (float)steps;
                Vector3 from = Vector3.Lerp(p0, p1, t), dir = Vector3.Slerp(d0, d1, t);
                for (int r = 0; r < rows; r++)
                {
                    int seg = Mathf.Min(r / Sub, knees.Length - 2);
                    float d = Mathf.Lerp(knees[seg], knees[seg + 1], (r - seg * Sub) / (float)Sub);
                    verts.Add(from + dir * d);
                    colors.Add(WithAlpha(col, fanIdealAlpha * fanShow * FillProfile(d, minR, ideal, R, onDeck)));
                }
            }
            for (int j = 0; j < steps; j++)
            {
                int a = start + j * rows, b = a + rows;
                for (int row = 0; row < rows - 1; row++)
                {
                    tris.Add(a + row); tris.Add(b + row); tris.Add(a + row + 1);
                    tris.Add(a + row + 1); tris.Add(b + row); tris.Add(b + row + 1);
                }
            }
        }

        /// <summary>A faint line along each gun deck's flight (its middle gun; the side's colour), fading in from the muzzle.</summary>
        void AddGunArcs()
        {
            float reload = cannons.ReloadRemaining(AimedSide);
            Color baseColor = outOfRange ? outOfRangeColor : reload > 0f ? reloadingColor : readyColor;
            float fade = reload > 0f ? reloadingFade : 1f;
            for (int g = 0; g < gunPathCount; g++)
            {
                var flight = gunPaths[g];
                if (flight.Count < 2) continue;
                // Three pieces, stronger toward the fall: near the ship it would only clutter
                int n = flight.Count;
                for (int part = 0; part < 3; part++)
                {
                    int from = n * part / 3, to = Mathf.Min(n - 1, n * (part + 1) / 3);
                    if (to <= from) continue;
                    line.Clear();
                    for (int i = from; i <= to; i++) line.Add(flight[i]);
                    float strength = part == 0 ? 0.25f : part == 1 ? 0.65f : 1f;
                    AddRibbon(line, false, gunArcPixels, WithAlpha(baseColor, gunArcAlpha * fade * strength));
                }
            }
        }

        /// <summary>One dashed flight arc, from the middle gun of the aimed side, faint near the ship.</summary>
        void AddArc()
        {
            float reload = cannons.ReloadRemaining(AimedSide);
            Color baseColor = outOfRange ? outOfRangeColor : reload > 0f ? reloadingColor : readyColor;
            float fade = reload > 0f ? reloadingFade : 1f;

            // Cut into dashes by length
            float total = 0f;
            for (int i = 1; i < path.Count; i++) total += Vector3.Distance(path[i - 1], path[i]);
            float period = arcDash.x + arcDash.y, run = 0f;
            line.Clear();
            for (int i = 1; i < path.Count; i++)
            {
                Vector3 a = path[i - 1], b = path[i];
                float len = Vector3.Distance(a, b);
                float s = 0f;
                while (s < len)
                {
                    float phase = (run + s) % period;
                    bool on = phase < arcDash.x;
                    float step = Mathf.Min(len - s, (on ? arcDash.x : period) - phase);
                    if (on)
                    {
                        if (line.Count == 0) line.Add(Vector3.Lerp(a, b, s / len));
                        line.Add(Vector3.Lerp(a, b, (s + step) / len));
                        if (phase + step >= arcDash.x - 1e-4f)
                        {
                            float t = (run + s) / Mathf.Max(total, 1f);
                            AddRibbon(line, false, arcPixels, WithAlpha(baseColor, arcAlpha * fade * Mathf.Lerp(0.15f, 1f, t)));
                            line.Clear();
                        }
                    }
                    s += Mathf.Max(step, 1e-3f);
                }
                run += len;
            }
            if (line.Count > 1) AddRibbon(line, false, arcPixels, WithAlpha(baseColor, arcAlpha * fade));
        }

        readonly Vector3[] skyUp = { Vector3.up };
        readonly Color[] skyUpLight = new Color[1];

        /// <summary>
        /// How lit the sea surface is, 0..1: the foam's light in Ocean.shader (ambient from above + the main light ×
        /// (N·L × 0.7 + 0.3), normal up). By day it is well over 1 (sun 2.6) and clamps to 1; under the moon it is a
        /// small share, so the white hit rings darken with the foam instead of glowing on the night sea (#77, M10).
        /// </summary>
        float SeaLight()
        {
            RenderSettings.ambientProbe.Evaluate(skyUp, skyUpLight);
            Color light = skyUpLight[0];
            var sun = RenderSettings.sun;
            if (sun != null && sun.isActiveAndEnabled)
            {
                float nDotL = Mathf.Clamp01(-sun.transform.forward.y);
                light += sun.color.linear * (sun.intensity * (nDotL * 0.7f + 0.3f));
            }
            return Mathf.Clamp01(0.2126f * light.r + 0.7152f * light.g + 0.0722f * light.b);
        }

        void AddHitMarks(OceanFFT ocean)
        {
            if (hits.Count == 0) return;
            float now = Time.time;
            // The rings are unlit overlay: lit here like the foam, so they darken at night (#77); by day unchanged
            float lit = SeaLight();
            Color ringColor = new Color(hitMarkColor.r * lit, hitMarkColor.g * lit, hitMarkColor.b * lit, hitMarkColor.a * hitMarkStrength);
            for (int i = hits.Count - 1; i >= 0; i--)
            {
                float age = (now - hits[i].time) / hitMarkTime;
                if (age >= 1f) { hits.RemoveAt(i); continue; }
                float k = 1f - (1f - age) * (1f - age);   // fast out, then slow
                float radius = Mathf.Lerp(hitMarkRadius.x, hitMarkRadius.y, k) * (hits[i].skip ? 0.6f : 1f);
                line.Clear();
                // The sea under the ring from 5 samples (its middle and 4 sides), a tilted plane between them: a full
                // broadside leaves ~50 rings, and 20 wave samples each cost ~1 ms a frame (#72, 2026-12-11)
                Vector3 c = hits[i].pos;
                float hc = OnWater(c, ocean).y;
                float dx = 0.5f * (OnWater(c + Vector3.right * radius, ocean).y - OnWater(c - Vector3.right * radius, ocean).y);
                float dz = 0.5f * (OnWater(c + Vector3.forward * radius, ocean).y - OnWater(c - Vector3.forward * radius, ocean).y);
                for (int j = 0; j < 20; j++)
                {
                    float a = j / 20f * Mathf.PI * 2f, ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                    Vector3 p = c + new Vector3(ca, 0f, sa) * radius;
                    p.y = hc + ca * dx + sa * dz + hitMarkLift;
                    line.Add(p);
                }
                AddRibbon(line, true, hits[i].skip ? skipMarkWidth : hitMarkWidth, WithAlpha(ringColor, ringColor.a * (1f - age)));
            }
        }

        void Draw(Mesh mesh, Material material)
        {
            mesh.Clear();
            if (verts.Count == 0 || material == null) return;
            mesh.SetVertices(verts);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0, false);
            mesh.RecalculateBounds();
            AimOverlay.Draw(mesh, material, Matrix4x4.identity);   // over the fog (user 2026-12-14)
        }

        void OnDestroy() => labels?.Remove();

        /// <summary>#293: the labels, every frame after the camera; what is not written this frame hides.</summary>
        void TickLabels()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("HUD.ShipAiming");
            if (!HasAim || cam == null) { labels?.Hide(); return; }
            labels ??= new SailingGame.UI.Toolkit.HudLabels(SailingGame.UI.Toolkit.HudLayer.Aim, "Aim labels");
            if (!labels.Ready) return;
            labels.Begin();
            try { DrawLabels(); }
            finally { labels.End(); }
        }

        void DrawLabels()
        {
            Vector3 a = cam.WorldToScreenPoint(labelLeft), b = cam.WorldToScreenPoint(labelRight), n = cam.WorldToScreenPoint(labelNear);
            if (a.z <= 0f || b.z <= 0f) return;
            // GUI space: y down
            float ax = Mathf.Min(a.x, b.x), bx = Mathf.Max(a.x, b.x);
            float top = Screen.height - Mathf.Max(a.y, b.y);
            float mid = 0.5f * (ax + bx);
            if (bx - ax < 150f) { ax = mid - 75f; bx = mid + 75f; }   // a narrow zone: keep the two numbers apart
            Color main = outOfRange ? outOfRangeColor : Color.white;
            if (outOfRange)
                Shadowed(new Rect(mid - 200f, top - 26f, 400f, 24f), $"OUT OF RANGE (max {maxRange:F0} m)", TextAnchor.LowerCenter, main);
            else
            {
                // Range on the left, flight time on the right, above the far edge of the zone
                Shadowed(new Rect(ax, top - 26f, 200f, 24f), $"{range:F0} m", TextAnchor.LowerLeft, main);
                Shadowed(new Rect(bx - 200f, top - 26f, 200f, 24f), $"{flightTime:F1} s", TextAnchor.LowerRight, main);
            }
            // Under the zone: how converged the side is (M5.6), then the reload
            float reload = cannons.ReloadRemaining(AimedSide);
            if (n.z > 0f)
            {
                float y = Screen.height - n.y + 4f;
                Color conv = convergence >= 0.97f ? readyColor : Color.Lerp(unconvergedColor, readyColor, convergence * 0.5f);
                Shadowed(new Rect(n.x - 150f, y, 300f, 24f), $"aim {convergence * 100f:F0}%", TextAnchor.UpperCenter, conv);
                string wont = cannons.FirableCount(AimedSide) == 0 ? cannons.WontFireReason(AimedSide) : null;
                if (wont != null)
                    Shadowed(new Rect(n.x - 200f, y + 20f, 400f, 24f), wont, TextAnchor.UpperCenter, outOfRangeColor);
                else if (reload > 0f)
                    Shadowed(new Rect(n.x - 150f, y + 20f, 300f, 24f), $"reloading {Mathf.Ceil(reload):F0} s", TextAnchor.UpperCenter,
                             new Color(0.85f, 0.88f, 0.92f, 0.95f));
            }
        }

        void Shadowed(Rect r, string text, TextAnchor anchor, Color color) => labels.Text(r, text, color, anchor, 16);

        Vector3 OnWater(Vector3 p, OceanFFT ocean)
        {
            p.y = (ocean != null ? ocean.GetWaterHeight(p, 1) : p.y) + heightAboveWater;
            return p;
        }

        /// <summary>A line of constant on-screen width, facing the camera.</summary>
        void AddRibbon(List<Vector3> pts, bool closed, float pixels, Color color)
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
