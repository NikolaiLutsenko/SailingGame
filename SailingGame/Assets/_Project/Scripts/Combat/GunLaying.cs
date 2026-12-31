using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.Ocean;
using SailingGame.Ship;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using HudText = SailingGame.UI.HudText;

namespace SailingGame.Combat
{
    /// <summary>
    /// Aiming at a point (on trial: <c>ShipAI.Fix.GunLaying</c>, #114 #127, MECHANICS.md M10.8), the player's ship only.
    /// The mouse gives a bearing and a range on the water (the ray meets the water only, never a ship); the wheel a
    /// height above the sea, 0 .. the tallest mast top of the game's ships. The height is held under what the side's guns
    /// can reach at that range (highest live gun at its top elevation .. lowest at its lowest, the loaded shot).
    /// RMB locks the point in the ship's frame (bearing from her heading, range, height): it turns and moves with her.
    /// The side converges on its kept shape on that point (W both ways along the target, H up; an RMB drag sets a new one),
    /// widened where its guns can't turn that far: each gun of that broadside is ordered an elevation and a traverse for its own point of it
    /// (<see cref="ShipCannons.SetOrder"/>) and fires so until the next lock; at a battle's start every gun is at 0°,
    /// turned to its point of the base shape (a horizontal line half the side's gun span long).
    /// Third person: the point under the cursor. The deck view (step 4): the cursor hidden and locked, the mouse moves the
    /// point itself (bearing round the eye, range), a range scale beside it; the cone shows only its lines from there.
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
        // The shape of the convergence (step 2): RMB press → drag → let go = a line from the pressed point
        const float DragSlop = 10f;     // px: the cursor moved less than this from the press — a click; each of W, H under it stays 0
        const float DeckTie = 0.5f;     // m: guns this close in height are one deck
        const float MinSize = 0.25f;    // m: a W or H under this is none
        const float LongPress = 0.4f;   // s: RMB held this long without a drag — the smallest zone (a point) there (user 2026-12-14)
        bool longApplied;               // this press already made the point shape
        const float ShapePixels = 0.9f; // the locked zone's outline, px
        static readonly Color ZoneLineColor = new Color(0.72f, 0.74f, 0.77f, 0.6f);   // grey: the locked zone's outline
        static readonly Color ZoneFillColor = new Color(0.72f, 0.74f, 0.77f, 0.16f);  // the cursor's zone, filled, no outline

        /// <summary>The player's ship uses point aiming in this battle.</summary>
        public static bool KeysOn => active != null && active.isActiveAndEnabled;
        static GunLaying active;

        /// <summary>GunLaying is on for these guns this battle (the player's ship): her HUD shows the reload indicator.</summary>
        public static bool On(ShipCannons guns) => guns != null && KeysOn && active.cannons == guns;

        /// <summary>The side LMB would fire now (the one the aim point is on, third person or deck); Other — no aim point.</summary>
        public static Broadside FireSide =>
            KeysOn && active.hasCandidate && !SailingGame.CameraControl.ShipCamera.Flying ? active.candSide : Broadside.Other;

        /// <summary>The gun LMB fires next (-1: none).</summary>
        public static int SingleGun => KeysOn ? active.singleGun : -1;

        /// <summary>
        /// The pad's wheel (#155): the aim over to <paramref name="side"/> — the point mirrored across the ship, at the
        /// same range (on the deck the view turns over too); none yet — abeam there.
        /// </summary>
        public static void PadSide(Broadside side)
        {
            if (!KeysOn || side == Broadside.Other) return;
            active.ToSide(side);
        }

        void ToSide(Broadside side)
        {
            float sign = side == Broadside.Starboard ? 1f : -1f;
            bool onDeck = shipCamera != null && shipCamera.Mode == SailingGame.CameraControl.CameraMode.Aim;
            if (onDeck)
            {
                if (hasDeckPoint) deckPoint.x = sign * Mathf.Abs(deckPoint.x);
                shipCamera.DeckSide(sign);
            }
            else
            {
                if (!hasPadPoint)
                {
                    padPoint = hadCandidate ? ToShip(candidate) : new Vector3(PadSeed, 0f, 0f);
                    hasPadPoint = true;
                }
                padPoint.x = sign * Mathf.Abs(padPoint.x);
                if (shipCamera != null) shipCamera.FreeSide(sign);   // the camera swings round to look out on it
            }
            Debug.Log($"[GunLaying] pad: the aim over to {side}");
        }

        /// <summary>The side the aim is on is loaded (the pad's R2, its broadside, is stiff then, PadHaptics, #155).</summary>
        public static bool BroadsideArmed => FireSide is var side && side != Broadside.Other &&
                                             active.cannons.FirableCount(side) > 0 && active.cannons.ReloadProgress(side) >= 1f &&
                                             !SailingGame.AI.BattleManager.PlayerFireHeld && !SailingGame.UI.ActivePause.On &&
                                          !SailingGame.CameraControl.ShipCamera.Flying;

        // ------------------------------------------------------------------ single shots (LMB, M10.8)
        int singleGun = -1;
        // A side's lock pinned by an RMB click (user 2026-12-14); not pinned, it follows the crosshair (FollowCrosshair)
        readonly bool[] pinned = new bool[2];
        bool pressUnpins;   // this RMB press came on a pinned side: a click unpins it
        Broadside singleSide = Broadside.Other;
        Vector3 singlePoint;                     // the crosshair point the gun is picked for, world
        float singlePickTime = float.NegativeInfinity;
        const int SingleTries = 6;               // the best few by the cheap estimate checked exactly for reach
        float[] sYaw = new float[0], sRange = new float[0], sScore = new float[0], sElev = new float[0];
        System.Comparison<int> byScore;

        /// <summary>A side's lock in the ship's frame (heading only): the aim point c (x, z on the water, y = height over the
        /// sea) and the shape the guns converge on round it (W both ways along the target, H up from c; zero — the point).</summary>
        struct Lock { public bool set; public Vector3 c; public Vector2 shape; public int version; }

        // The RMB gesture: the press locked the aim point; dragged past DragSlop, the release sets the side's new shape
        bool pressing, dragShown;
        float pressTime;
        Broadside dragSide;
        Vector2 pressCursor;
        Vector3 pressPoint;   // ship frame, y = height over the sea
        float endSolveTime = float.NegativeInfinity;
        float[] placeX = new float[0], placeY = new float[0], zoneX = new float[0], zoneY = new float[0], effX = new float[0], effY = new float[0], keyH = new float[0], keyF = new float[0];
        System.Comparison<int> byHeight, byDeckThenFore, byFore;   // made once: no garbage a frame
        int[] deckOf = new int[0], rowOf = new int[0];
        readonly List<int> ranked = new List<int>(64);

        ShipCannons cannons;
        ShipHelmControl helm;
        ShipAiming aiming;
        SailingGame.Ship.ShipHull hull;
        Camera cam;
        SailingGame.CameraControl.ShipCamera shipCamera;
        readonly Lock[] locks = new Lock[2];
        readonly Vector3[] lockMark = new Vector3[2];   // where each lock's ring was drawn (its zone's centre)
        readonly int[] solvedVersion = { -1, -1 }, solvedAmmo = { -1, -1 };

        float YawRate()
        {
            if (body == null) body = GetComponentInParent<Rigidbody>();
            return body == null ? 0f : body.angularVelocity.y * Mathf.Rad2Deg;
        }
        Rigidbody body;

        /// <summary>The ship's velocity in her own (heading) frame: what the guns' lay depends on (the ball takes it).</summary>
        Vector3 LocalVelocity()
        {
            if (body == null) body = GetComponentInParent<Rigidbody>();
            return body == null ? Vector3.zero : Quaternion.Inverse(Heading()) * body.linearVelocity;
        }
        int lockCounter;
        float setHeight;          // what the wheel set, m above the sea (remembered; the shown point is held under the reach)

        // The point under the cursor
        bool hasCandidate, outOfReach;
        Vector3 candidate;        // on the water, world
        Broadside candSide = Broadside.Other;
        bool cursorInFan = true;   // the cursor over a side's fan (hysteresis as the system cursor's); off it a lock not pinned is hidden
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
        SailingGame.UI.Toolkit.HudLabels labels;   // #293: the texts beside the marks, UI Toolkit

        // ------------------------------------------------------------------ the arcade aim (#321)

        // Point and shoot: nothing pinned, the guns always follow the aim; its height comes with the shot, RMB steps the
        // zone's width. Out of the fan (over the sky too) the aim waits on the nearest edge and still fires
        const float ArcadeRound = 3f, ArcadeGrape = 4f, ArcadeChain = 15f;   // m over the sea (user 2026-12-24)
        const float ArcadeFar = 5000f;        // m: the cursor at or over the horizon points this far out
        const float ArcadeEdge = 0.3f;        // deg: kept this far inside the traverse limit, so the end guns still bear
        static readonly string[] WidthNames = { "a point", "half the side", "the whole side" };
        static int arcadeWidth = 1;           // 0 a point, 1 half the side's gun span, 2 all of it; kept between battles
        AimAssist.AimMode modeNow;

        static bool Arcade => AimAssist.Arcade;

        static float ArcadeHeight(AmmoType ammo) => ammo == null ? ArcadeRound
            : ammo.kind == AmmoKind.Chain ? ArcadeChain : ammo.kind == AmmoKind.Grape ? ArcadeGrape : ArcadeRound;

        // Close in the guns fire parallel, deck over deck: each laid on its own height, all met at one and crossed past it (user
        // 2026-12-24). m from the ship to the aim: parallel up to ParallelFull, converged on the aim's height from ParallelEnd
        const float ParallelFull = 100f, ParallelEnd = 200f;
        float[] levelY = new float[0];

        static float ParallelShare(float range) => Arcade ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(ParallelFull, ParallelEnd, range)) : 0f;

        // Closer still round shot and grape go level, straight abeam, each gun at its own height (user 2026-12-24: over the last
        // metres a small difference in height is a steep angle, they fired at the sky); chain goes on aiming up at the masts
        const float LevelFull = 50f, LevelStart = 100f;

        static float LevelShare(AmmoType ammo, float range) => Arcade && ammo != null && ammo.kind != AmmoKind.Chain
            ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(LevelFull, LevelStart, range)) : 0f;

        /// <summary>The aim's height with the level fire in it: toward where the middle gun's ball, fired level, is there.</summary>
        float LevelOff(Broadside side, Vector3 water, float height)
        {
            var ammo = cannons.LoadedAmmo(side);
            float share = LevelShare(ammo, Flat(water - transform.position));
            int i = share > 0f ? MiddleGunIndex(side) : -1;
            if (i < 0) return height;
            var mid = cannons.cannons[i];
            RangeYaw(mid, water, out float r, out float yaw);
            float at = CalmHeight(mid, cannons.HeightAtRange(mid, ammo, 0f, yaw, Mathf.Max(r, 0f)));
            return float.IsInfinity(at) || float.IsNaN(at) ? height : Mathf.Lerp(height, Mathf.Max(at, 0.3f), share);
        }

        /// <summary>How far over the aim's height each firing gun of the side is laid (<see cref="levelY"/>), for an aim point in
        /// the ship's frame: its muzzle's height off the side's mean one, by <see cref="ParallelShare"/>; none under the sea.</summary>
        void Levels(Broadside side, Vector3 c)
        {
            int len = cannons.cannons.Length;
            if (levelY.Length != len) levelY = new float[len];
            System.Array.Clear(levelY, 0, len);
            float share = ParallelShare(Flat(c));
            if (share <= 0f) return;
            float sum = 0f, low = float.MaxValue;
            int n = 0;
            for (int i = 0; i < len; i++)
            {
                var g = cannons.cannons[i];
                if (g.side != side || g.pivot == null || !cannons.CanFire(i)) continue;
                levelY[i] = CalmHeight(g, g.MuzzlePosition.y);
                sum += levelY[i]; low = Mathf.Min(low, levelY[i]); n++;
            }
            if (n == 0) return;
            float mean = sum / n, lift = Mathf.Max(0f, 0.3f - (c.y + (low - mean) * share));   // all raised together: still parallel
            for (int i = 0; i < len; i++)
            {
                var g = cannons.cannons[i];
                if (g.side != side || g.pivot == null || !cannons.CanFire(i)) continue;
                levelY[i] = (levelY[i] - mean) * share + lift;
            }
        }

        // The width picked, under the ring: a dot, a dash, a longer dash, round-ended (user 2026-12-24: the zone's own width
        // changes with the place in the fan, so it does not tell). px
        const float WidthMarkSize = 4f, WidthMarkGap = 8f;
        static readonly float[] WidthMarkLength = { 4f, 11f, 21f };

        void WidthMark(float x, float y)
        {
            float w = WidthMarkLength[arcadeWidth], h = WidthMarkSize;
            var r = new Rect(Mathf.Round(x - 0.5f * w), Mathf.Round(y), w, h);
            labels.Box(new Rect(r.x - 1f, r.y - 1f, w + 2f, h + 2f), new Color(0f, 0f, 0f, 0.55f), 0.5f * h + 1f);
            labels.Box(r, WidthMarkColor, 0.5f * h);
        }

        /// <summary>The height asked for; the arcade aim's own is never shown as missed (the player did not set it).</summary>
        float WantedHeight => Arcade ? shownHeight : setHeight;

        /// <summary>The sides' shapes as the mode has them, the locks laid anew with them.</summary>
        void ResetShapes(float sea)
        {
            for (int s = 0; s < 2; s++)
            {
                var side = (Broadside)s;
                shapes[s] = Arcade ? BaseShape(side) * arcadeWidth : BaseShape(side);   // the base: half the span across
                if (locks[s].set) Commit(side, BuildLock(side, locks[s].c, shapes[s], sea), sea, true);
            }
        }

        /// <summary>The aim switched in the settings: nothing pinned or half drawn is left of the other one.</summary>
        void SwitchMode(float sea)
        {
            modeNow = AimAssist.Mode;
            pressing = dragShown = false;
            pinned[0] = pinned[1] = false;
            setHeight = 0f;
            solvedTime = float.NegativeInfinity;
            ResetShapes(sea);
            Debug.Log($"[GunLaying] the aim: {modeNow}");
        }

        void SetWidth(int width, float sea)
        {
            if (width == arcadeWidth) return;
            arcadeWidth = width;
            ResetShapes(sea);
            Debug.Log($"[GunLaying] the zone's width: {WidthNames[arcadeWidth]}");
        }

        /// <summary>Where the cursor points on the flat sea. The arcade aim: at or over the horizon too, far out that way.</summary>
        bool CursorWater(Vector2 pos, float sea, out Vector3 water)
        {
            Ray ray = cam.ScreenPointToRay(pos);
            bool down = ray.direction.y < -1e-4f;
            water = down ? ray.origin + ray.direction * ((sea - ray.origin.y) / ray.direction.y) : Vector3.zero;
            if (!Arcade) return down;
            if (down && Flat(water - ray.origin) <= ArcadeFar) return true;
            Vector3 flat = new Vector3(ray.direction.x, 0f, ray.direction.z);
            if (flat.sqrMagnitude < 1e-6f) return false;
            water = ray.origin + flat.normalized * ArcadeFar;
            water.y = sea;
            return true;
        }

        /// <summary>The aim held in the side's fan and its reach.</summary>
        Vector3 HoldInFan(Broadside side, Vector3 p) => ClampToFan(side, p, fanOuter * ReachShare, Arcade);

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
            g.cannons.PerGun = true;   // each gun reloads by itself, a broadside fires those loaded (user 2026-12-14)
            g.Begin();
            Debug.Log($"[GunLaying] on for {playerGuns.name} (M10.8): aim height 0..{MaxAimHeight:F0} m, the broadside's cone on");
        }

        void OnEnable() => SailingGame.UI.Toolkit.HudRoot.Late(TickLabels);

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
                wasFiring[s] = false;
                coneHoldUntil[s] = float.NegativeInfinity;
                cannons.ClearAimPoint((Broadside)s);
            }
            // Every gun at 0°; each side's guns turned to its base shape (a horizontal line half its gun span long)
            EnsureArrays();
            for (int i = 0; i < cannons.cannons.Length; i++) cannons.SetOrder(i, 0f, 0f, float.NaN);
            float sea = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
            LayBase(Broadside.Port, sea);
            LayBase(Broadside.Starboard, sea);
            setHeight = 0f;
            modeNow = AimAssist.Mode;
            ResetShapes(sea);
            hasCandidate = hadCandidate = hasDeckPoint = false;
            wasExternalLooking = holdAfterOrbit = false;
            pressing = dragShown = false;
            singleFire = false;
            nextAuto = float.PositiveInfinity;
            singleGun = -1;
            pinned[0] = pinned[1] = false;
            cannons.ClearSingleAim();
        }

        void OnDisable()
        {
            SailingGame.UI.Toolkit.HudRoot.Unlate(TickLabels);
            labels?.Hide();
            singleGun = -1;
            if (cannons != null) { cannons.ClearOrders(); cannons.PerGun = false; }
            if (mesh != null) mesh.Clear();
            if (cursorHidden) { Cursor.visible = true; cursorHidden = false; }   // never left hidden after the battle
            if (deckLocked) { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; deckLocked = false; }   // nor locked
            deckView = false;
            for (int s = 0; s < 3; s++) coneShown[s] = false;
        }

        /// <summary>Focus lost (Alt+Tab): the deck view's cursor let go; it is locked again in Update once back (deck, no Alt).</summary>
        void OnApplicationFocus(bool focus)
        {
            if (!focus && deckLocked) { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; deckLocked = false; }
        }

        void OnDestroy()
        {
            labels?.Remove();
            if (mesh != null) Destroy(mesh);
            if (material != null) Destroy(material);
            for (int s = 0; s < 3; s++) if (coneMesh[s] != null) Destroy(coneMesh[s]);
            if (coneMaterial != null) Destroy(coneMaterial);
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
                foreach (var e in UI.ShipCard.All)
                    if (e.mastTop > best) { best = e.mastTop; who = e.title; }
                maxAimHeight = Mathf.Max(1f, Mathf.Floor(best));
                Debug.Log($"[GunLaying] the tallest mast top: {best:F1} m over the water ({who}) — the aim's height limit {maxAimHeight:F0} m");
                return maxAimHeight;
            }
        }

        /// <summary>Her tallest mast top over the water, m.</summary>
        public static float MastTop(ShipHull hull)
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
            return float.IsInfinity(top) ? 0f : (top - hull.waterlineY) * Mathf.Abs(t.lossyScale.y);
        }

        // ------------------------------------------------------------------ every frame

        void Update()
        {
            hasCandidate = false;
            cam = Camera.main;
            if (cam == null || cannons == null) return;
            if (shipCamera == null) shipCamera = cam.GetComponent<SailingGame.CameraControl.ShipCamera>();
            float sea = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;

            // The order goes on whatever the view: re-laid for a new lock or another shot (not mid-broadside), and the
            // locked point is the side's aim (convergence, M5.6, sees it ride with the ship)
            bool onDeck = shipCamera != null && shipCamera.Mode == SailingGame.CameraControl.CameraMode.Aim;
            bool looking = shipCamera != null && shipCamera.IsLooking;
            EnsureArrays();
            if (modeNow != AimAssist.Mode) SwitchMode(sea);
            // The cone stays until the broadside's last ball is down: when the last gun has fired, its flight to the water
            // (its order, no spread) from now
            if (coneOn)
                for (int s = 0; s < 2; s++)
                {
                    bool firing = cannons.RipplePending((Broadside)s);
                    if (wasFiring[s] && !firing) coneHoldUntil[s] = Time.time + LastFlight((Broadside)s);
                    wasFiring[s] = firing;
                }
            for (int s = 0; s < 2; s++)
            {
                if (!locks[s].set) continue;
                var side = (Broadside)s;
                // The arcade aim: another shot loaded — its height, on the side not aimed at now too
                if (Arcade && solvedAmmo[s] != cannons.LoadedAmmoIndex(side) &&
                    World(new Vector3(locks[s].c.x, 0f, locks[s].c.z), sea) is var under && Limits(side, under, out float lowest, out float highest))
                {
                    locks[s].c.y = LevelOff(side, under, HoldHeight(ArcadeHeight(cannons.LoadedAmmo(side)), lowest, highest));
                    locks[s].version = ++lockCounter;
                }
                if (solvedVersion[s] != locks[s].version || solvedAmmo[s] != cannons.LoadedAmmoIndex(side)) Order(side, sea);
                AimAt(side, LockCentre(locks[s], sea));
                UpdateLanding(side, sea);   // the locked centre (not the fitted / shifted zone's)
            }
            if (SailingGame.CameraControl.ShipCamera.Flying)   // free flight: nothing
            {
                pressing = dragShown = false;   // a drag cut off by the view: the pressed point stays locked
                HideCursor(false);
                DeckLock(false);
                deckView = false;
                wasExternalLooking = holdAfterOrbit = false;
                return;
            }
            using var perf = PerfTimer.Measure("GunLaying");
            var mouse = Mouse.current;
            if (mouse == null) { HideCursor(false); DeckLock(false); return; }
            Vector2 pos = mouse.position.ReadValue();
            bool windows = SailingGame.UI.StatsWindow.IsOpen || SailingGame.UI.ShipSelectWindow.IsOpen;
            // The pad (#155, M10.9): the right stick moves the point as the mouse would (L2 held: the camera looks, the point
            // stays), L2 + D-pad up / down — the height, R3 — pin / unpin, R2 — one gun (held: one after another)
            var gp = SailingGame.Core.PadInput.AimPad ? SailingGame.Core.PadInput.Pad : null;
            bool padLook = gp != null && SailingGame.Core.PadInput.LookHeld;
            Vector2 padStick = gp != null && !padLook ? SailingGame.Core.PadInput.Stick(gp.rightStick, PadDead) : Vector2.zero;
            if (gp == null || onDeck) hasPadPoint = false;   // the pad's point starts from the aim the mouse or the deck left
            if (onDeck != deckView)
            {
                // The view switched: a drag cut off, the pressed point stays locked. Onto the deck the point
                // starts where the cursor's was; off it the OS cursor comes back over the point and aims from there
                pressing = dragShown = false;
                if (onDeck)
                {
                    hasDeckPoint = hadCandidate;
                    if (hadCandidate) deckPoint = ToShip(candidate);
                    deckCursor = Vector2.zero;
                }
                else
                {
                    DeckLock(false);
                    if (hadCandidate)
                    {
                        Vector3 sp = cam.WorldToScreenPoint(candidate);
                        if (sp.z > 0f && sp.x >= 0f && sp.y >= 0f && sp.x < Screen.width && sp.y < Screen.height)
                        {
                            pos = sp;
                            mouse.WarpCursorPosition(pos);
                        }
                    }
                }
                deckView = onDeck;
            }
            bool externalMouse = !onDeck && gp == null && !windows && !WindowOpen() && Application.isFocused &&
                                 Keyboard.current?.altKey.isPressed != true;
            ResumeExternalAim(mouse, externalMouse, looking, ref pos, sea);
            bool free;
            Vector2 deckDelta = Vector2.zero;
            if (onDeck)
            {
                // The deck (step 4): the OS cursor hidden and locked, the mouse moves the point itself; freed over any
                // window, the menu, the pause and the battle's end (the point then stays where it is)
                // Alt held (either): the cursor free for the UI (minimap, log, HUD, windows), the aim still; out of focus too
                bool alt = Keyboard.current != null && Keyboard.current.altKey.isPressed;
                bool held = windows || DeckHeld() || alt || !Application.isFocused;
                HideCursor(false);
                DeckLock(!held);
                free = !held;
                // The frames right after the cursor got locked carry its jump to the screen's centre: skipped
                if (deckLocked && deckSettle <= 0) deckDelta = mouse.delta.ReadValue();
                else if (deckSettle > 0) deckSettle--;
                // the pad: the stick as the mouse's pixels (squared: fine near the centre)
                if (gp != null) deckDelta += padStick * padStick.magnitude * PadDeckPixels * Time.unscaledDeltaTime;
                deckCursor += deckDelta;
                cursorInFan = true;   // from the deck the point is the cursor, always in a fan
                pos = deckCursor;   // the RMB gesture's pixels: the mouse's moves summed
            }
            else if (gp != null)
            {
                free = !windows && !DeckHeld();
                cursorInFan = true;   // the point is the pad's, always in a fan
                HideCursor(false);    // (PadCursor hides the OS cursor while the pad is in use)
            }
            else
            {
                free = !windows && !WindowOpen() && PointerFree(pos);
                // The system cursor hidden while RMB is held and inside a side's fan (the aim marks are the cursor); shown over
                // the UI, outside the fans and out of battle (user 2026-12-14). Hysteresis at the fan's edge: hidden once the
                // whole cross of CursorEdgePixels round the cursor is in, shown once none of it is
                if (!looking)
                {
                    using (PerfTimer.Measure("GunLaying.Fan")) cursorInFan = cursorHidden ? InFanAny(pos, sea) : InFanAll(pos, sea);
                    HideCursor(free && ((pressing && mouse.rightButton.isPressed) || cursorInFan));
                }
            }

            // Ctrl + wheel steps the arcade width; in simulation, the bare wheel sets height.
            var kb = Keyboard.current;
            if (kb != null && kb.eKey.wasPressedThisFrame && !windows && !WindowOpen() &&
                !SailingGame.UI.WeatherOverlay.Typing && !SailingGame.UI.CheckList.Typing)
            {
                singleFire = !singleFire;
                nextAuto = float.PositiveInfinity;
            }
            float sv = mouse.scroll.ReadValue().y;
            if (free && Mathf.Abs(sv) > 0.01f && (kb == null || !kb.shiftKey.isPressed))
            {
                bool ctrl = kb != null && kb.ctrlKey.isPressed;
                if (Arcade && ctrl)
                    SetWidth(Mathf.Clamp(arcadeWidth + (sv > 0f ? 1 : -1), 0, WidthNames.Length - 1), sea);
                else if (!Arcade && !ctrl)
                    setHeight = Mathf.Clamp(setHeight + Mathf.Sign(sv) * HeightStep, 0f, MaxAimHeight);
            }
            if (!Arcade && free && padLook)   // the pad: L2 + D-pad up / down, a notch each
            {
                if (SailingGame.Core.PadInput.Take(gp.dpad.up)) setHeight = Mathf.Clamp(setHeight + HeightStep, 0f, MaxAimHeight);
                if (SailingGame.Core.PadInput.Take(gp.dpad.down)) setHeight = Mathf.Clamp(setHeight - HeightStep, 0f, MaxAimHeight);
            }

            if (onDeck)
            {
                // Freeze before the camera's first frame of a wheel-button hold.
                looking |= mouse.middleButton.isPressed;
                bool move = free && !looking && !(pressing && mouse.rightButton.isPressed);
                hasCandidate = DeckPoint(move ? deckDelta : Vector2.zero, !looking, sea);
            }
            else if (looking || holdAfterOrbit)
            {
                hasCandidate = hadCandidate;
                if (hasCandidate) candidate = World(HoldInFan(candSide, orbitAnchor), sea);
            }
            else if (gp != null) hasCandidate = PadPoint(free ? padStick : Vector2.zero, sea);
            else if (CursorWater(pos, sea, out Vector3 water))
            {
                candSide = Facing(water);
                // Over the own ship the aim is gone; elsewhere it stays in the zone: past its edge or reach it waits on the
                // edge where the cursor left it (user 2026-12-14)
                hasCandidate = candSide != Broadside.Other && (Arcade || !InOwnHull(water));
                if (hasCandidate)
                {
                    candidate = transform.position + Heading() * HoldInFan(candSide, ToShip(water));
                    candidate.y = sea;
                }
            }
            // Over the UI the cursor is the UI's: no aim, though a fan lies under it (user 2026-12-24)
            if (!free && !onDeck && gp == null && !looking) hasCandidate = false;
            hadCandidate = hasCandidate;
            if (hasCandidate)
            {
                if (onDeck || (!looking && !holdAfterOrbit)) orbitAnchor = ToShip(candidate);
                if (Arcade) setHeight = ArcadeHeight(cannons.LoadedAmmo(candSide));
                SolveReach(sea);
                if (Arcade && free && !looking && gp != null && SailingGame.Core.PadInput.Take(gp.rightStickButton))
                    SetWidth((arcadeWidth + 1) % WidthNames.Length, sea);
                // RMB press: lock (pin) the point (in the active pause too: it is an order) — a click ends there, and a click
                // on a pinned side unpins it (its zone follows the crosshair again); dragged, the release sets the side's new
                // shape (below), pinned.
                if (!Arcade && free && !looking && mouse.rightButton.wasPressedThisFrame)
                {
                    pressUnpins = pinned[(int)candSide];
                    pinned[(int)candSide] = true;
                    pressTime = Time.unscaledTime;
                    LockAt(candSide, candidate, shownHeight, sea);
                    pressing = true; dragShown = false; longApplied = false;
                    dragSide = candSide;
                    pressCursor = pos;
                    pressPoint = locks[(int)candSide].c;
                    endSolveTime = float.NegativeInfinity;
                }
                // the pad's R3: a click of RMB — pin the point here; on a pinned side, unpin it
                if (!Arcade && gp != null && free && !looking && !pressing && SailingGame.Core.PadInput.Take(gp.rightStickButton))
                {
                    bool unpin = pinned[(int)candSide];
                    pinned[(int)candSide] = true;
                    LockAt(candSide, candidate, shownHeight, sea);
                    if (unpin)
                    {
                        pinned[(int)candSide] = false;
                        Debug.Log($"[GunLaying] {candSide} unpinned (pad): the zone follows the crosshair");
                    }
                }
                if (!pinned[(int)candSide]) FollowCrosshair(sea);
                if (singleFire || gp != null) PickSingle(sea);
                else DropSingle();
                bool canFire = free && !looking && aiming != null && aiming.fireWithLeftMouse &&
                               !SailingGame.AI.BattleManager.PlayerFireHeld && !SailingGame.UI.ActivePause.On;
                bool r1Now = gp != null && gp.rightShoulder.wasPressedThisFrame;   // the pad's R1: one gun a press, no run (#155)
                if (canFire && r1Now) FireSingle();
                if (canFire && mouse.leftButton.wasPressedThisFrame)
                {
                    if (singleFire) { FireSingle(); nextAuto = Time.time + AutoHold; }
                    else cannons.Fire(candSide, true);
                }
                else if (canFire && singleFire && mouse.leftButton.isPressed && Time.time >= nextAuto)
                {
                    FireSingle();
                    nextAuto = Time.time + Random.Range(AutoGap.x, AutoGap.y);
                }
            }
            else DropSingle();
            if (!mouse.leftButton.isPressed) nextAuto = float.PositiveInfinity;
            if (pressing) Drag(mouse, pos, looking, sea);
            if (!Looks.Off)
                using (PerfTimer.Measure("GunLaying.Draw")) Draw(sea);   // #250: the aim's marks, rebuilt every frame
        }

        bool hadCandidate;
        Vector3 orbitAnchor;   // the last aim in ship coordinates, held on the same side while the camera looks round
        bool wasExternalLooking, holdAfterOrbit;
        Vector2 resumeFrom, resumeAt;

        void ResumeExternalAim(Mouse mouse, bool externalMouse, bool looking, ref Vector2 pos, float sea)
        {
            bool ended = externalMouse && wasExternalLooking && !looking && hadCandidate;
            wasExternalLooking = externalMouse && looking;
            if (!externalMouse || looking) holdAfterOrbit = false;
            if (ended)
            {
                Vector3 point = World(HoldInFan(candSide, orbitAnchor), sea);
                resumeFrom = pos;
                resumeAt = AimCursorOnScreen(point);
                mouse.WarpCursorPosition(resumeAt);
                holdAfterOrbit = true;
            }
            if (!holdAfterOrbit) return;

            // Input System may still report the old position until it processes the warp. Neither position is mouse input.
            if ((pos - resumeAt).sqrMagnitude <= 2f) resumeFrom = resumeAt;
            else if ((pos - resumeFrom).sqrMagnitude > 2f) { holdAfterOrbit = false; return; }
            pos = resumeAt;
        }

        Vector2 AimCursorOnScreen(Vector3 point)
        {
            Vector3 screen = cam.WorldToScreenPoint(point);
            Rect bounds = cam.pixelRect;
            if (screen.z <= 0.001f)
            {
                Vector3 view = cam.transform.InverseTransformPoint(point);
                Vector2 direction = new Vector2(view.x / cam.aspect, view.y);
                float edge = Mathf.Max(Mathf.Abs(direction.x), Mathf.Abs(direction.y));
                if (edge < 0.001f) direction = Vector2.down;
                else direction /= edge;
                screen = bounds.center + Vector2.Scale(direction, bounds.size * 0.5f);
            }
            return new Vector2(Mathf.Clamp(screen.x, bounds.xMin, bounds.xMax - 1f),
                               Mathf.Clamp(screen.y, bounds.yMin, bounds.yMax - 1f));
        }

        // ------------------------------------------------------------------ the pad's aim (#155, M10.9)
        const float PadDead = 0.15f;          // the right stick's dead zone
        const float PadDeckPixels = 900f;     // from the deck: px of "mouse" a second at full stick
        const float PadMoveBase = 25f;        // third person: m/s at full stick on a near point … (60 crossed the screen in a second)
        const float PadMoveShare = 0.35f;     // … plus this share of the point's distance from the camera, a second
        const float PadSeed = 250f;           // the first point: abeam, m out, on the side the camera looks over
        Vector3 padPoint;                     // ship frame, flat
        bool hasPadPoint;

        /// <summary>
        /// Third person, the pad: the point moves on the water across the screen — the stick right moves it right on the
        /// screen, up moves it away — faster the further it is; it does not leave the screen and waits on the fan's edge.
        /// </summary>
        bool PadPoint(Vector2 stick, float sea)
        {
            if (!hasPadPoint)
            {
                if (hadCandidate) padPoint = ToShip(candidate);
                else
                {
                    Vector3 f0 = cam.transform.forward;
                    padPoint = new Vector3(Vector3.Dot(f0, Heading() * Vector3.right) >= 0f ? PadSeed : -PadSeed, 0f, 0f);
                }
                hasPadPoint = true;
            }
            if (stick != Vector2.zero)
            {
                Vector3 w = World(padPoint, sea);
                Vector3 r = cam.transform.right, f = cam.transform.forward;
                r.y = 0f; f.y = 0f;
                if (r.sqrMagnitude > 1e-6f && f.sqrMagnitude > 1e-6f)
                {
                    r.Normalize(); f.Normalize();
                    Vector3 eye = cam.transform.position; eye.y = sea;
                    float speed = PadMoveBase + PadMoveShare * Vector3.Distance(eye, w);
                    Vector2 s = stick * stick.magnitude;   // fine near the centre
                    Vector3 next = w + (r * s.x + f * s.y) * speed * Time.unscaledDeltaTime;
                    // kept on the screen (a move that would take it off is refused; one already off may come back)
                    if (OnScreen(next) || !OnScreen(w)) padPoint = ToShip(next);
                }
            }
            padPoint.y = 0f;
            Vector3 world = World(padPoint, sea);
            candSide = Facing(world);
            if (candSide == Broadside.Other || (!Arcade && InOwnHull(world))) return false;
            padPoint = HoldInFan(candSide, padPoint);
            candidate = World(padPoint, sea);
            return true;
        }

        bool OnScreen(Vector3 world)
        {
            Vector3 v = cam.WorldToViewportPoint(world);
            return v.z > 0f && v.x > 0.03f && v.x < 0.97f && v.y > 0.03f && v.y < 0.97f;
        }

        // Single-shot mode, LMB held (user 2026-12-14): the first gun on the press, the next after AutoHold s, then every
        // AutoGap s (random: an even beat looks wrong)
        const float AutoHold = 0.3f;
        static readonly Vector2 AutoGap = new Vector2(0.067f, 0.333f);   // user 2026-12-14: 0.1–0.5 too slow by half
        bool singleFire;
        float nextAuto = float.PositiveInfinity;
        float followTime = float.NegativeInfinity;

        /// <summary>
        /// Not pinned (user 2026-12-14): the side's zone follows the crosshair — locked anew where it is (its shape
        /// kept) up to <see cref="SolveRateMoving"/> times a second, so its guns are ordered there and its convergence (M5.6)
        /// sees the moves as any move of the aim. Not while an RMB press / drag is making a shape (the gestures as ever).
        /// </summary>
        /// <summary>A side's lock drawn: pinned, or following the crosshair while the cursor is over that side's fan (user
        /// 2026-12-14: the aim not pinned hidden once the mouse leaves the fan).</summary>
        bool Shown(int s) => pinned[s] || ((cursorInFan || Arcade) && hasCandidate && (int)candSide == s) || (pressing && s == (int)dragSide);

        void FollowCrosshair(float sea)
        {
            if (!hasCandidate || outOfReach || pressing) return;
            float now = Time.unscaledTime;
            if (now - followTime < 1f / SolveRateMoving) return;
            int s = (int)candSide;
            Vector3 centre = ClampToFan(candSide, ToShip(candidate));
            centre.y = shownHeight;
            if (locks[s].set && (locks[s].c - centre).sqrMagnitude < 0.09f && Mathf.Abs(locks[s].shape.x - shapes[s].x) < 0.01f) return;
            followTime = now;
            Commit(candSide, BuildLock(candSide, centre, shapes[s], sea), sea, true);
        }

        // ------------------------------------------------------------------ single shots (LMB, M10.8)

        /// <summary>
        /// The crosshair point (the cursor's / deck point at its height) is the single shots' aim (its moves bloom the picked
        /// gun's lay, ShipCannons.SetSingleAim). The picked gun is kept as long as it reaches the point (user 2026-12-14: no
        /// re-laying gun after gun); it fired or can't reach, the next is picked: among the loaded live guns of the
        /// crosshair's side that reach the point (within the traverse and the elevation limits), the one whose needed angles
        /// are nearest its zero — least |traverse| + |elevation|; its lay starts jerked by how far it turns from its point of
        /// the zone to the crosshair (ShipCannons.PickSingle). Checked up to <see cref="SolveRateMoving"/> times a second.
        /// The other guns keep their zone orders.
        /// </summary>
        void PickSingle(float sea)
        {
            Vector3 P = candidate;
            P.y = sea + shownHeight;
            singlePoint = P;
            cannons.SetSingleAim(P);
            float now = Time.unscaledTime;
            bool valid = singleGun >= 0 && singleSide == candSide && cannons.SingleReady(singleGun);
            if (valid && now - singlePickTime < 1f / SolveRateMoving) return;
            singlePickTime = now;
            int len = cannons.cannons.Length;
            if (sYaw.Length != len) { sYaw = new float[len]; sRange = new float[len]; sScore = new float[len]; sElev = new float[len]; System.Array.Fill(sElev, float.NaN); }
            if (valid && Reaches(singleGun, P)) return;   // kept
            using var perf = PerfTimer.Measure("GunLaying.Single");
            var ammo = cannons.LoadedAmmo(candSide);
            float T = cannons.TraverseLimit;
            ranked.Clear();
            int best = -1, nearest = -1;
            float nearestDistance = float.PositiveInfinity;
            for (int i = 0; i < len; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != candSide || !cannons.SingleReady(i)) continue;
                Vector3 m = c.MuzzlePosition, to = P - m;
                if (to.sqrMagnitude < nearestDistance)
                {
                    nearest = i;
                    nearestDistance = to.sqrMagnitude;
                }
                to.y = 0f;
                if (to.sqrMagnitude < 1f) continue;
                float yaw = Vector3.SignedAngle(cannons.FireLine(c), to, Vector3.up);
                if (Mathf.Abs(yaw) > T) continue;   // past its traverse
                float range = Vector3.Dot(P - m, cannons.FireLine(c, yaw));
                if (range < 1f) continue;
                sYaw[i] = yaw; sRange[i] = range;
                ranked.Add(i);
                if (best < 0 || Mathf.Abs(yaw) < Mathf.Abs(sYaw[best])) best = i;
            }
            if (best < 0)
            {
                SelectSingle(nearest, P, sea);
                return;
            }
            // One exact elevation (the least turned gun); the others by the angle to the point from their muzzles
            var bc = cannons.cannons[best];
            float eRef = cannons.ElevationToHit(bc, ammo, sRange[best], P.y, sYaw[best], sElev[best]);
            float gRef = Mathf.Atan2(P.y - bc.MuzzlePosition.y, sRange[best]) * Mathf.Rad2Deg;
            foreach (int i in ranked)
            {
                float e = eRef + Mathf.Atan2(P.y - cannons.cannons[i].MuzzlePosition.y, sRange[i]) * Mathf.Rad2Deg - gRef;
                sElev[i] = i == best ? eRef : e;
                sScore[i] = Mathf.Abs(sYaw[i]) + Mathf.Abs(sElev[i]);
            }
            byScore ??= (a, b) => sScore[a].CompareTo(sScore[b]);
            ranked.Sort(byScore);
            // The best few checked exactly: within the elevation limits, the ball really gets to the point's height
            for (int k = 0; k < ranked.Count && k < SingleTries; k++)
            {
                int i = ranked[k];
                var c = cannons.cannons[i];
                float e = i == best ? eRef : cannons.ElevationToHit(c, ammo, sRange[i], P.y, sYaw[i], sElev[i]);
                if (Mathf.Abs(cannons.HeightAtRange(c, ammo, e, sYaw[i], sRange[i]) - P.y) > 0.5f) continue;
                sElev[i] = e;
                SelectSingle(i, P, sea);
                return;
            }
            SelectSingle(nearest, P, sea);
        }

        void SelectSingle(int gun, Vector3 point, float sea)
        {
            if (gun < 0) { DropSingle(); return; }
            if (gun == singleGun && candSide == singleSide) return;
            singleGun = gun;
            singleSide = candSide;
            // Its lay starts from its point of the zone, jerked by the turn to the crosshair.
            float jerk = 0f;
            var l = locks[(int)candSide];
            if (l.set)
            {
                Places(candSide, l.shape, effX, effY);
                jerk = cannons.LayChange(ShapePoint(candSide, l.c, Frame(candSide), l.shape.x * effX[gun], l.shape.y * effY[gun], sea), point);
            }
            cannons.PickSingle(candSide, jerk);
        }

        void DropSingle()
        {
            if (singleGun >= 0) cannons.ClearSingleAim();
            singleGun = -1;
        }

        /// <summary>Gun i still reaches point P: within its traverse, and its ball gets to P's height there.</summary>
        bool Reaches(int i, Vector3 P)
        {
            var c = cannons.cannons[i];
            Vector3 to = P - c.MuzzlePosition;
            to.y = 0f;
            if (to.sqrMagnitude < 1f) return false;
            float yaw = Vector3.SignedAngle(cannons.FireLine(c), to, Vector3.up);
            if (Mathf.Abs(yaw) > cannons.TraverseLimit) return false;
            float range = Vector3.Dot(P - c.MuzzlePosition, cannons.FireLine(c, yaw));
            if (range < 1f) return false;
            var ammo = cannons.LoadedAmmo(c.side);
            float e = cannons.ElevationToHit(c, ammo, range, P.y, yaw, sElev[i]);
            if (Mathf.Abs(cannons.HeightAtRange(c, ammo, e, yaw, range) - P.y) > 0.5f) return false;
            sElev[i] = e;
            return true;
        }

        /// <summary>LMB: the picked gun laid as close to the crosshair as its limits allow, fired with the single
        /// lay's spread (ShipCannons.FireSingle: only that gun reloads); the next gun is picked at once.</summary>
        void FireSingle()
        {
            if (singleGun < 0 || !cannons.SingleReady(singleGun))
            {
                return;
            }
            var c = cannons.cannons[singleGun];
            cannons.LaySingleFor(c, cannons.LoadedAmmo(c.side), singlePoint, out float e, out float yaw, sElev[singleGun]);
            Vector3 to = singlePoint - c.MuzzlePosition;
            float dist = new Vector2(to.x, to.z).magnitude;
            if (cannons.FireSingle(singleGun, e, yaw, dist, cannons.SingleSpreadScale))
                Debug.Log($"[GunLaying] single shot: gun {singleGun} ({c.name}), {e:F1}° up, {yaw:F1}° turned, {dist:F0} m, " +
                          $"lay {cannons.SingleConvergence * 100f:F0}%");
            DropSingle();
            singlePickTime = float.NegativeInfinity;
        }

        // ------------------------------------------------------------------ the system cursor (user 2026-12-14)

        const float CursorEdgePixels = 6f;   // the hysteresis at a fan's edge, px each way
        bool cursorHidden;                   // we hid the OS cursor (only what we hid we show again)

        /// <summary>Hides / shows the OS cursor — never while the camera looks round (it locks and hides it itself).</summary>
        void HideCursor(bool hide)
        {
            if (shipCamera != null && shipCamera.IsLooking) return;
            if (hide) { Cursor.visible = false; cursorHidden = true; }   // every frame: a look's end shows it again
            else if (cursorHidden) { Cursor.visible = true; cursorHidden = false; }
        }

        static readonly Vector2[] CursorCross = { Vector2.zero, new Vector2(1f, 0f), new Vector2(-1f, 0f), new Vector2(0f, 1f), new Vector2(0f, -1f) };

        bool InFanAll(Vector2 pos, float sea)
        {
            foreach (var o in CursorCross) if (!InFan(pos + o * CursorEdgePixels, sea)) return false;
            return true;
        }

        bool InFanAny(Vector2 pos, float sea)
        {
            foreach (var o in CursorCross) if (InFan(pos + o * CursorEdgePixels, sea)) return true;
            return false;
        }

        /// <summary>The water under this screen point is in a side's fan (its live guns, ±traverse, out to the shot's reach), not over the own hull.</summary>
        bool InFan(Vector2 screen, float sea)
        {
            if (cam == null) return false;
            Ray ray = cam.ScreenPointToRay(screen);
            if (ray.direction.y >= -1e-4f) return false;
            Vector3 water = ray.origin + ray.direction * ((sea - ray.origin.y) / ray.direction.y);
            var side = Facing(water);
            if (side == Broadside.Other || InOwnHull(water)) return false;
            return FanGeom(side, sea, out Vector3 p0, out Vector3 p1, out Vector3 d0, out Vector3 d1) &&
                   FanParam(water, p0, p1, d0, d1, out _, out float r) && r <= cannons.Reach(cannons.LoadedAmmo(side));
        }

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

        internal static bool PointerFree(Vector2 p) =>
            !SailingGame.UI.GameMenu.Blocks(p) && !SailingGame.UI.BattleMinimap.Blocks(p) && !SailingGame.UI.BattleSpeed.Blocks(p) && !SailingGame.UI.CrewOrdersHud.Blocks(p) && !SailingGame.UI.CareerVoyage.Blocks(p) &&
            !SailingGame.UI.CheckListPanel.Blocks(p) && !SailingGame.UI.AmmoHud.Blocks(p) && !ShipDamage.PanelBlocks(p) && !SailingGame.UI.WeatherOverlay.Blocks(p) && !SailingGame.UI.BattleSummaryWindow.Blocks(p);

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

        /// <summary>A point of the ship's frame (y = height over the sea) in the world.</summary>
        Vector3 World(Vector3 local, float sea)
        {
            Vector3 w = transform.position + Heading() * new Vector3(local.x, 0f, local.z);
            w.y = sea + local.y;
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
            yaw = to.sqrMagnitude > 1e-4f ? Mathf.Clamp(Vector3.SignedAngle(cannons.FireLine(c), to, Vector3.up), -cannons.TraverseLimit, cannons.TraverseLimit) : 0f;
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
            float h = HoldHeight(setHeight, floorHeight, ceiling);
            return Arcade ? LevelOff(candSide, candidate, h) : h;
        }

        static float HoldHeight(float h, float floor, float ceil) =>
            Mathf.Clamp(h, floor > FloorDeadband ? Mathf.Min(floor, ceil) : 0f, ceil);

        /// <summary>How high and how low the side's guns reach over a point on the water, m over a calm sea (the highest live
        /// gun at its top elevation, the lowest at its lowest, the loaded shot); false — out of reach.</summary>
        bool Limits(Broadside side, Vector3 water, out float floor, out float ceil)
        {
            floor = ceil = 0f;
            TopAndLow(side, out var top, out var low);
            if (top == null) return false;
            var ammo = cannons.LoadedAmmo(side);
            Vector2 lim = cannons.ElevationLimits(ammo);
            RangeYaw(top, water, out float r, out float y);
            float hi = cannons.HeightAtRange(top, ammo, lim.y, y, r);
            RangeYaw(low, water, out r, out y);
            float lo = cannons.HeightAtRange(low, ammo, lim.x, y, r);
            // Heights over a calm sea: from the muzzle's height over its own waterline, not where the ship's heave has it
            // now (the floor near the side used to jump 0 ↔ 1–2 m with every wave, user 2026-12-14)
            hi = CalmHeight(top, hi);
            lo = CalmHeight(low, lo);
            // Fired parallel, the aim is where the middle of the side lands: no lower than its guns can go
            float share = ParallelShare(Flat(water - transform.position));
            int middle = share > 0f ? MiddleGunIndex(side) : -1;
            if (middle >= 0)
            {
                var mid = cannons.cannons[middle];
                RangeYaw(mid, water, out r, out y);
                float at = CalmHeight(mid, cannons.HeightAtRange(mid, ammo, lim.x, y, r));
                if (!float.IsInfinity(at) && !float.IsNaN(at)) lo = Mathf.Max(lo, Mathf.Lerp(lo, at, share));
            }
            if (float.IsInfinity(hi) || float.IsNaN(hi) || hi < 0f) return false;
            ceil = hi;
            floor = float.IsInfinity(lo) || float.IsNaN(lo) ? 0f : Mathf.Max(0f, lo);
            return true;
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
                outOfReach = !Limits(candSide, candidate, out floorHeight, out ceiling);
                shownHeight = ShownHeight();
            }
        }

        // ------------------------------------------------------------------ the deck view (step 4)

        // The mouse drives the point itself (no cursor): sideways turns its bearing round the eye (degrees a pixel, like a
        // look), up / down its range (metres a pixel at any range); the wheel its height as in third person
        const float DeckYawPerPixel = 0.035f;   // deg of bearing a pixel of mouse sideways (user 2026-12-14: 0.06 too quick)
        // m of range a pixel of mouse up / down: between metres and an angle — finer near, quicker far (user 2026-12-14:
        // a flat 0.5 m/px was too quick in the first 100–150 m): 0.27 m/px at 100 m, 0.57 at 300 m, 1.02 at 600 m
        const float DeckRangeBase = 0.12f, DeckRangeShare = 0.0015f;
        const float DeckSeed = 200f;            // m out along the view when its centre is over the horizon
        bool deckView;                          // the deck view was on last frame
        bool hasDeckPoint, deckLocked;
        int deckSettle;                         // frames the mouse's move is skipped after the cursor got locked (its jump to the centre)
        Vector3 deckPoint;                      // the point on the water, ship frame (flat): it rides with her
        Vector2 deckCursor;                     // the mouse's moves summed, px: the RMB gesture's "cursor"

        /// <summary>The deck view frees the cursor (and stops aiming) over these: the menu, any window, the active pause, the
        /// battle's summary (the check list does not).</summary>
        static bool DeckHeld() => WindowOpen() || SailingGame.UI.WeatherOverlay.IsOpen || SailingGame.UI.ActivePause.On;

        internal static bool WindowOpen() =>
            SailingGame.UI.GameMenu.IsOpen || SailingGame.UI.SettingsWindow.IsOpen || SailingGame.UI.CaptainBuilderWindow.IsOpen ||
            SailingGame.UI.MainMenu.IsOpen || SailingGame.UI.CareerScreen.IsOpen || SailingGame.UI.BattleSummaryWindow.IsOpen ||
            SailingGame.UI.SnapshotEditor.Busy;

        /// <summary>The deck view's OS cursor: hidden and locked (on) or back as it was (off, only if we locked it). Not while
        /// the camera looks round: it holds the cursor itself, and lets it go when done (then it is locked again here).</summary>
        void DeckLock(bool on)
        {
            if (shipCamera != null && shipCamera.IsLooking) return;
            if (on)
            {
                if (Cursor.lockState != CursorLockMode.Locked) { Cursor.lockState = CursorLockMode.Locked; deckSettle = 2; }
                Cursor.visible = false;
                deckLocked = true;
            }
            else if (deckLocked)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                deckLocked = false;
            }
        }

        /// <summary>
        /// The deck view's point: moved by the mouse (<paramref name="delta"/>, px) round the eye — bearing and range — and
        /// held in the side's fan (it waits on the edge). None yet, or (<paramref name="reseed"/>, not while looking round)
        /// on the side the camera doesn't look over: it starts where the view's centre meets the water.
        /// </summary>
        bool DeckPoint(Vector2 delta, bool reseed, float sea)
        {
            Vector3 eyeW = cam.transform.position, fwd = cam.transform.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-6f) return false;
            fwd.Normalize();
            Broadside look = Facing(eyeW + fwd * 100f);
            if (look == Broadside.Other) return false;
            Vector3 eye = ToShip(eyeW);
            // Re-seeded on the other side only with the view settled over it (within 60° of abeam), not mid-flip over the bow
            bool settled = Mathf.Abs(Vector3.Dot(fwd, Heading() * Vector3.right)) > 0.5f;
            if (!hasDeckPoint || (reseed && settled && Facing(World(deckPoint, sea)) != look))
            {
                Ray ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
                Vector3 water = ray.direction.y < -1e-3f ? ray.origin + ray.direction * ((sea - ray.origin.y) / ray.direction.y) : eyeW + fwd * DeckSeed;
                deckPoint = ToShip(water);
                hasDeckPoint = true;
            }
            else if (delta != Vector2.zero)
            {
                Vector3 v = deckPoint - eye;
                v.y = 0f;
                float d = v.magnitude;
                if (d < 1f) { v = Quaternion.Inverse(Heading()) * fwd; d = 1f; }
                else v /= d;
                v = Quaternion.AngleAxis(delta.x * DeckYawPerPixel, Vector3.up) * v;   // right: clockwise from above
                deckPoint = eye + v * Mathf.Max(MinOut, d + delta.y * (DeckRangeBase + DeckRangeShare * d));
            }
            deckPoint.y = 0f;
            candSide = Facing(World(deckPoint, sea));
            if (candSide == Broadside.Other) return false;
            deckPoint = HoldInFan(candSide, deckPoint);   // kept clamped: it waits on the edge
            candidate = World(deckPoint, sea);
            return true;
        }

        // ------------------------------------------------------------------ the shape of the convergence (step 2)

        /// <summary>Each side's shape, kept until a drag sets another: x = W, half the width along the target (both ways),
        /// y = H, the height up from the aim point (never below it), m; zero = a point. At a battle's start W = a quarter of
        /// the side's gun span (a horizontal line half the span long), H = 0.</summary>
        readonly Vector2[] shapes = new Vector2[2];

        /// <summary>The side's shape now: the one being dragged, else the kept one.</summary>
        Vector2 CurrentShape(Broadside side) => pressing && dragShown && side == dragSide ? dragShape : shapes[(int)side];

        /// <summary>The side's frame on the water (ship frame, flat): the mean muzzle, the line of fire, along (to the bow).</summary>
        struct SideFrame { public bool ok; public Vector3 refPos, dir, along; public float gMin, gMax; }

        SideFrame Frame(Broadside side)
        {
            var f = new SideFrame();
            Quaternion inv = Quaternion.Inverse(Heading());
            Vector3 dir = Vector3.zero;
            int n = 0;
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null) continue;
                f.refPos += ToShip(c.MuzzlePosition);
                dir += inv * cannons.FireLine(c);
                n++;
            }
            if (n == 0) return f;
            f.ok = true;
            f.refPos /= n;
            dir.y = 0f;
            f.dir = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.right;
            f.along = Vector3.Cross(Vector3.up, f.dir);
            if (f.along.z < 0f) f.along = -f.along;
            f.gMin = float.MaxValue; f.gMax = float.MinValue;
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null) continue;
                float g = Vector3.Dot(ToShip(c.MuzzlePosition) - f.refPos, f.along);
                f.gMin = Mathf.Min(f.gMin, g); f.gMax = Mathf.Max(f.gMax, g);
            }
            return f;
        }

        /// <summary>
        /// Each live gun's place on the side's shape: x −1 (stern end) .. +1 (bow end), y 0 (the aim point) .. 1 (the top);
        /// the rest at the aim point. Guns within <see cref="DeckTie"/> m of height are one deck. A width only: all by position
        /// along the hull, the foremost at the bow end. A height only: by height, the lowest deck at the point and the highest
        /// at the top (fore to aft within a deck). Both: each deck a row (lowest at the point, highest at the top; a ship with
        /// one deck — two rows, every other gun), across its row by position. Evenly spread.
        /// </summary>
        void Places(Broadside side, Vector2 shape, float[] px, float[] py)
        {
            int len = cannons.cannons.Length;
            for (int i = 0; i < len; i++) px[i] = py[i] = 0f;
            ranked.Clear();
            for (int i = 0; i < len; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null || !cannons.CanFire(i)) continue;
                Vector3 m = transform.InverseTransformPoint(c.MuzzlePosition);   // the hull's own frame: no roll noise
                keyH[i] = m.y; keyF[i] = m.z;
                ranked.Add(i);
            }
            int n = ranked.Count;
            bool wide = shape.x > MinSize, tall = shape.y > MinSize;
            if (n == 0 || (!wide && !tall)) return;
            byHeight ??= (i, j) => keyH[i].CompareTo(keyH[j]);
            byDeckThenFore ??= (i, j) => deckOf[i] != deckOf[j] ? deckOf[i].CompareTo(deckOf[j]) : keyF[j].CompareTo(keyF[i]);
            byFore ??= (i, j) => keyF[j].CompareTo(keyF[i]);
            ranked.Sort(byHeight);
            int decks = 1;
            for (int k = 0; k < n; k++)
            {
                if (k > 0 && keyH[ranked[k]] - keyH[ranked[k - 1]] > DeckTie) decks++;
                deckOf[ranked[k]] = decks - 1;
            }
            if (tall && !wide)
            {
                ranked.Sort(byDeckThenFore);
                for (int k = 0; k < n; k++) py[ranked[k]] = n == 1 ? 0f : k / (float)(n - 1);
                return;
            }
            ranked.Sort(byFore);   // the foremost first
            int rows = !tall ? 1 : decks >= 2 ? decks : 2;
            for (int k = 0; k < n; k++) rowOf[ranked[k]] = !tall ? 0 : decks >= 2 ? deckOf[ranked[k]] : k % 2;
            for (int r = 0; r < rows; r++)
            {
                int m = 0, k = 0;
                foreach (int i in ranked) if (rowOf[i] == r) m++;
                foreach (int i in ranked)
                {
                    if (rowOf[i] != r) continue;
                    px[i] = m == 1 ? 0f : 1f - 2f * k / (m - 1);
                    py[i] = rows > 1 ? r / (float)(rows - 1) : 0f;
                    k++;
                }
            }
        }

        /// <summary>Gun <paramref name="i"/>'s own point of a lock (ship frame, y = height over the sea).</summary>
        static Vector3 GunPoint(in Lock l, in SideFrame f, float px, float py) =>
            l.c + f.along * (l.shape.x * px) + Vector3.up * (l.shape.y * py);

        /// <summary>The zone the side's shots really go to (marks' plane, see <see cref="Face"/>): x along the plane, y up, m
        /// off the aim point P; centre — the box's middle in the world (the ring, the label and the side's aim for convergence).</summary>
        struct Box { public Vector3 P, centre; public float x0, x1, y0, y1; }

        // #250: a locked zone's box as drawn — its size along the ship taken from all the side's guns ZonePace times a
        // second (and at once when the lock or its shape changes), not every frame (0.25 ms a frame on a ship of the
        // line). The size is in the ship's own frame, so between two takes the zone still rides with the ship each frame
        const float ZonePace = 20f;
        struct PacedBox { public bool set; public Vector3 c; public Vector2 shape; public float at, x0, x1, y0, y1; }
        readonly PacedBox[] pacedBoxes = new PacedBox[4];   // side × (as aimed, where the balls land)

        Box ZoneBoxPaced(Broadside side, Vector3 c, Vector2 shape, float sea, bool ripple)
        {
            int k = (int)side * 2 + (ripple ? 1 : 0);
            if (k < 0 || k >= pacedBoxes.Length) return ZoneBox(side, c, shape, sea, ripple);
            float now = Time.unscaledTime;
            var e = pacedBoxes[k];
            if (e.set && e.c == c && e.shape == shape && now - e.at < 1f / ZonePace && now >= e.at)
            {
                var b = new Box { P = World(c, sea), x0 = e.x0, x1 = e.x1, y0 = e.y0, y1 = e.y1 };
                Face(side, b.P);
                b.centre = Bend(b.P, 0.5f * (b.x0 + b.x1)) + Vector3.up * (0.5f * (b.y0 + b.y1));
                return b;
            }
            var full = ZoneBox(side, c, shape, sea, ripple);
            pacedBoxes[k] = new PacedBox { set = true, c = c, shape = shape, at = now, x0 = full.x0, x1 = full.x1, y0 = full.y0, y1 = full.y1 };
            return full;
        }

        struct EasedBox { public int frame; public float x0, x1, y0, y1; }
        readonly EasedBox[] easedBoxes = new EasedBox[4];   // side × (as aimed, where the balls land)

        /// <summary>The arcade aim's box: its size, taken <see cref="ZonePace"/> times a second, eased every frame (#321: the
        /// fill jumped with it). Not drawn last frame — as it is.</summary>
        Box Eased(Box b, int k)
        {
            var e = easedBoxes[k];
            if (e.frame == Time.frameCount - 1)
            {
                b.x0 = Mathf.Lerp(e.x0, b.x0, Ease); b.x1 = Mathf.Lerp(e.x1, b.x1, Ease);
                b.y0 = Mathf.Lerp(e.y0, b.y0, Ease); b.y1 = Mathf.Lerp(e.y1, b.y1, Ease);
            }
            easedBoxes[k] = new EasedBox { frame = Time.frameCount, x0 = b.x0, x1 = b.x1, y0 = b.y0, y1 = b.y1 };
            return b;
        }

        /// <summary>A side's box carried to another aim point near its own (ship frame), its size kept.</summary>
        Box Moved(Box b, Broadside side, Vector3 c, float sea)
        {
            b.P = World(c, sea);
            Face(side, b.P);
            b.centre = Bend(b.P, 0.5f * (b.x0 + b.x1)) + Vector3.up * (0.5f * (b.y0 + b.y1));
            return b;
        }

        /// <summary>
        /// The zone of a lock (aim point c, ship frame, and its shape): each live gun's own point of the shape, turned no more
        /// than ±traverseLimit off its line of fire (as LayFor lays it), so inside the fan; the box round all of them, held
        /// so that, padded by the spread, it stays inside the fan's edges. Cheap (no ballistics): every frame.
        /// <paramref name="ripple"/> (the locked zone as drawn, step 3): each gun's point moved where the ship's motion carries
        /// it by the time that gun goes off in the broadside (<see cref="RippleShift"/>).
        /// </summary>
        Box ZoneBox(Broadside side, Vector3 c, Vector2 shape, float sea, bool ripple = false)
        {
            var b = new Box { P = World(c, sea) };
            b.centre = b.P;
            Face(side, b.P);
            var f = Frame(side);
            if (!f.ok) return b;
            Places(side, shape, effX, effY);
            Levels(side, c);
            float T = cannons.TraverseLimit;
            bool any = false;
            int order = 0;   // the gun's place in the broadside's ripple (bow to stern, the guns that fire)
            b.x0 = b.y0 = float.MaxValue; b.x1 = b.y1 = float.MinValue;
            float s0 = float.MaxValue, s1 = float.MinValue;   // the box where the balls land (ripple): along x, shifted
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var g = cannons.cannons[i];
                if (g.side != side || g.pivot == null || !cannons.CanFire(i)) continue;
                Vector3 p = ShapePoint(side, c, f, shape.x * effX[i], shape.y * effY[i] + levelY[i], sea);
                Vector3 m = g.MuzzlePosition, to = p - m;
                to.y = 0f;
                float yaw = to.sqrMagnitude > 1e-4f ? Mathf.Clamp(Vector3.SignedAngle(cannons.FireLine(g), to, Vector3.up), -T, T) : 0f;
                Vector3 dir = cannons.FireLine(g, yaw);
                Vector3 q = m + dir * Vector3.Dot(p - m, dir), qs = q;
                if (ripple && AimAssist.Drift) qs += RippleShift(q, cannons.MeanRippleDelay(order)) + landOff[(int)side];   // #154: the drift can be off
                order++;
                Face(side, b.P);   // ShapePoint turned it to the gun's point
                float x = AlongX(b.P, q), xs = AlongX(b.P, qs), y = p.y - b.P.y;
                b.x0 = Mathf.Min(b.x0, x); b.x1 = Mathf.Max(b.x1, x);
                s0 = Mathf.Min(s0, xs); s1 = Mathf.Max(s1, xs);
                b.y0 = Mathf.Min(b.y0, y); b.y1 = Mathf.Max(b.y1, y);
                any = true;
            }
            if (!any) { b.x0 = b.x1 = b.y0 = b.y1 = 0f; return b; }
            // The whole capsule (the box padded by the spread) inside the fan: the box shortened / shifted off its edges,
            // never cut (user 2026-12-14: a round end cut flat at the edge). Only where the guns are aimed: the drift is added
            // after it, so the cone leaves the fan as the balls do (#158: it stopped at the edge)
            float d0x = s0 - b.x0, d1x = s1 - b.x1;
            if (FanGeom(side, b.P.y, out Vector3 p0, out Vector3 p1, out Vector3 d0, out Vector3 d1))
            {
                Vector3 n = Beam(b.P);
                float e0, e1;
                if (PivotOf(side, out Vector3 O))   // the honest fan: its edges are rays from the pivot — their arc off P
                {
                    Vector3 a = b.P - O;
                    a.y = 0f;
                    e0 = Vector3.SignedAngle(a, d0, Vector3.up) * Mathf.Deg2Rad * a.magnitude;
                    e1 = Vector3.SignedAngle(a, d1, Vector3.up) * Mathf.Deg2Rad * a.magnitude;
                }
                else { e0 = EdgeX(p0, d0, b.P, n); e1 = EdgeX(p1, d1, b.P, n); }
                if (!float.IsNaN(e0) && !float.IsNaN(e1))
                {
                    Vector3 mid0 = Bend(b.P, 0.5f * (b.x0 + b.x1));
                    float r = SpreadRadius(side, Flat(mid0 - transform.position));
                    float lo = Mathf.Min(e0, e1) + r, hi = Mathf.Max(e0, e1) - r;
                    if (lo > hi) b.x0 = b.x1 = 0.5f * (lo + hi);
                    else { b.x0 = Mathf.Clamp(b.x0, lo, hi); b.x1 = Mathf.Clamp(b.x1, lo, hi); }
                }
            }
            b.x0 += d0x; b.x1 += d1x;
            b.centre = Bend(b.P, 0.5f * (b.x0 + b.x1)) + Vector3.up * (0.5f * (b.y0 + b.y1));
            return b;
        }

        /// <summary>
        /// The ripple shift (step 3): the side's guns go off bow to stern, each at its mean time after the order
        /// (<see cref="ShipCannons.MeanRippleDelay"/>: no random draw); its point is fixed in the ship's frame and the ball
        /// keeps the ship's speed, so it lands where the ship's motion has carried the point by then: (her horizontal velocity
        /// + yaw rate × the point's arm from her centre of mass) × that time, the speed and the turn as now. Flat, world.
        /// </summary>
        Vector3 RippleShift(Vector3 point, float t)
        {
            var body = cannons.Body;
            if (body == null || t <= 0f) return Vector3.zero;
            Vector3 v = body.linearVelocity;
            float w = body.angularVelocity.y;
            Vector3 r = point - body.worldCenterOfMass;
            return new Vector3(v.x + w * r.z, 0f, v.z - w * r.x) * t;
        }

        /// <summary>The base shape of a side: a horizontal line half its gun span long (W = a quarter of the span), H = 0.</summary>
        Vector2 BaseShape(Broadside side)
        {
            var f = Frame(side);
            return f.ok ? new Vector2(0.25f * (f.gMax - f.gMin), 0f) : Vector2.zero;
        }

        /// <summary>A lock of the shape on an aim point (ship frame, y = its height); its top held under the ceiling there.</summary>
        Lock BuildLock(Broadside side, Vector3 centre, Vector2 shape, float sea)
        {
            var l = new Lock { set = true, c = centre, shape = shape };
            if (shape.y > 0f && Limits(side, World(new Vector3(centre.x, 0f, centre.z), sea), out _, out float ceil))
                l.shape.y = Mathf.Clamp(ceil - centre.y, 0f, shape.y);
            return l;
        }

        /// <summary>A click: the point (in the fan) locked with the side's kept shape and its guns ordered.</summary>
        void LockAt(Broadside side, Vector3 water, float height, float sea)
        {
            Vector3 centre = ClampToFan(side, ToShip(water));
            centre.y = height;
            Commit(side, BuildLock(side, centre, shapes[(int)side], sea), sea);
        }

        /// <summary>
        /// The lock goes in and the guns are ordered. Convergence (M5.6): the side's aim point is the centre of the lock's
        /// zone, fed every frame, so its move jerks the side as any jerk of the aim does; on top of that, a change of the shape
        /// jerks it by how far the guns' own points moved beyond the centre's move: the mean over the live guns of each gun's
        /// point's move (as the ship sees it, ShipCannons.LayChange) minus the centre's, if more (a point → a point: nothing extra).
        /// </summary>
        void Commit(Broadside side, Lock neu, float sea, bool quiet = false)
        {
            int s = (int)side;
            var old = locks[s];
            neu.version = ++lockCounter;
            float extra = 0f;
            if (old.set)
            {
                var f = Frame(side);
                Places(side, old.shape, placeX, placeY);
                Places(side, neu.shape, zoneX, zoneY);
                float sum = 0f;
                int n = 0;
                for (int i = 0; i < cannons.cannons.Length; i++)
                {
                    var c = cannons.cannons[i];
                    if (c.side != side || c.pivot == null || !cannons.CanFire(i)) continue;
                    sum += cannons.LayChange(ShapePoint(side, old.c, f, old.shape.x * placeX[i], old.shape.y * placeY[i], sea), ShapePoint(side, neu.c, f, neu.shape.x * zoneX[i], neu.shape.y * zoneY[i], sea));
                    n++;
                }
                if (n > 0) extra = sum / n - cannons.LayChange(LockCentre(old, sea), LockCentre(neu, sea));
                cannons.Jerk(side, extra);
            }
            locks[s] = neu;
            float bearing = Mathf.Atan2(neu.c.x, neu.c.z) * Mathf.Rad2Deg;
            if (!quiet) Debug.Log($"[GunLaying] {side} locked: bearing {bearing:F0}° from the bow, {new Vector2(neu.c.x, neu.c.z).magnitude:F0} m, height {neu.c.y:F0} m" +
                      (neu.shape != Vector2.zero ? $", shape {2f * neu.shape.x:F0} m wide × {neu.shape.y:F0} m up" : "") +
                      (extra > 0.05f ? $", shape jerk {extra:F1}°" : ""));
            Order(side, sea);
        }

        /// <summary>
        /// The locked centre (user 2026-12-14, step 3): the locked point raised by half the shape's height — where the ring and
        /// the label stand and the side's aim for convergence (M5.6). Never moved by the ripple shift or by fitting the zone
        /// into the fan (those move only the outline and the cone), even if it then lies outside the drawn zone or the fan.
        /// </summary>
        Vector3 LockCentre(in Lock l, float sea) => World(l.c + Vector3.up * (0.5f * l.shape.y), sea);

        /// <summary>The per-gun work arrays sized to the guns.</summary>
        void EnsureArrays()
        {
            int len = cannons.cannons.Length;
            if (placeX.Length == len) return;
            placeX = new float[len]; placeY = new float[len]; zoneX = new float[len]; zoneY = new float[len]; effX = new float[len]; effY = new float[len];
            keyH = new float[len]; keyF = new float[len]; deckOf = new int[len]; rowOf = new int[len];
        }

        /// <summary>
        /// The battle's start: every side's guns at 0° and each turned to its own point of the base shape (a horizontal line
        /// half the side's gun span long) at the range a 0° shot falls, its middle abreast of the middle of the guns; no lock
        /// shown until the first click.
        /// </summary>
        void LayBase(Broadside side, float sea)
        {
            int s = (int)side;
            var f = Frame(side);
            shapes[s] = BaseShape(side);
            if (!f.ok) return;
            var ammo = cannons.LoadedAmmo(side);
            float o = 0f;
            int n = 0;
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null) continue;
                o += Vector3.Dot(ToShip(c.MuzzlePosition) - f.refPos, f.dir) + cannons.RangeAt(c, ammo, 0f, 0f, 0f);
                n++;
            }
            var l = new Lock { c = f.refPos + f.dir * Mathf.Max(o / n, MinOut) + f.along * (0.5f * (f.gMin + f.gMax)), shape = shapes[s] };
            l.c.y = 0f;
            Places(side, l.shape, placeX, placeY);
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null) continue;
                RangeYaw(c, ShapePoint(side, l.c, f, l.shape.x * placeX[i], l.shape.y * placeY[i], sea), out _, out float yaw);
                cannons.SetOrder(i, 0f, yaw, float.NaN);
            }
        }

        // ------------------------------------------------------------------ the RMB drag: a new shape

        /// <summary>
        /// RMB held after the press (which locked the aim point): the cursor's move from the press, in metres at the point's
        /// distance from the camera, sets the shape — sideways → W (both ways at once), up → H (down: none). Each under
        /// <see cref="DragSlop"/> px — that one stays 0; the whole move under it when let go — a click (the shape kept), or,
        /// after a drag, back to the point shape. Let go: the side's new shape round the pressed point.
        /// </summary>
        void Drag(Mouse mouse, Vector2 pos, bool looking, float sea)
        {
            Vector2 d = pos - pressCursor;
            if (d.magnitude >= DragSlop) dragShown = true;
            // Held without a drag: the smallest zone — the point shape — at the pressed point, kept as the side's shape
            if (!dragShown && !longApplied && mouse.rightButton.isPressed && Time.unscaledTime - pressTime >= LongPress)
            {
                longApplied = true;
                int ls = (int)dragSide;
                shapes[ls] = Vector2.zero;
                Commit(dragSide, BuildLock(dragSide, pressPoint, Vector2.zero, sea), sea);
            }
            if (dragShown && !looking) dragShape = ShapeFrom(d, sea);
            if (mouse.rightButton.isPressed)
            {
                if (dragShown && Time.unscaledTime - endSolveTime > 1f / SolveRateMoving)
                {
                    endSolveTime = Time.unscaledTime;
                    dragPreview = BuildLock(dragSide, pressPoint, dragShape, sea);
                }
                return;
            }
            pressing = false;
            if (!dragShown && longApplied) return;   // a long press: done, not a click (no double click from it)
            if (!dragShown)   // a click: the press locked the point with the kept shape; on a pinned side — unpinned
            {
                if (pressUnpins)
                {
                    pinned[(int)dragSide] = false;
                    Debug.Log($"[GunLaying] {dragSide} unpinned: the zone follows the crosshair");
                }
                return;
            }
            dragShown = false;
            int s = (int)dragSide;
            shapes[s] = dragShape;
            Commit(dragSide, BuildLock(dragSide, pressPoint, shapes[s], sea), sea);
        }

        Vector2 dragShape;
        Lock dragPreview;

        /// <summary>The shape from the cursor's move on screen (see <see cref="Drag"/>): W not wider than the side's fan there,
        /// H not over the aim's height range.</summary>
        Vector2 ShapeFrom(Vector2 d, float sea)
        {
            if (d.magnitude < DragSlop || cam == null) return Vector2.zero;
            Vector3 P = World(pressPoint, sea);
            float metres = 2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height) * Vector3.Distance(cam.transform.position, P);
            float w = Mathf.Abs(d.x) >= DragSlop ? Mathf.Abs(d.x) * metres : 0f;
            float h = d.y >= DragSlop ? d.y * metres : 0f;
            var f = Frame(dragSide);
            float o = f.ok ? Mathf.Max(Vector3.Dot(new Vector3(pressPoint.x, 0f, pressPoint.z) - f.refPos, f.dir), MinOut) : MinOut;
            float halfFan = f.ok ? 0.5f * (f.gMax - f.gMin) + o * Mathf.Tan(cannons.TraverseLimit * Mathf.Deg2Rad) : w;
            return new Vector2(Mathf.Min(w, halfFan), Mathf.Min(h, MaxAimHeight));
        }

        /// <summary>
        /// Into the side's fan (its guns from the foremost to the aftmost, each turned up to the traverse limit): along the
        /// side, at that distance out, no farther than the end guns reach; at least <see cref="MinOut"/> out.
        /// <paramref name="radial"/> (the arcade aim): past the reach the bearing is kept, and the fan's far corners are held
        /// where every gun of the side still reaches, so the aim on the edge fires.
        /// </summary>
        Vector3 ClampToFan(Broadside side, Vector3 p, float maxOut = 0f, bool radial = false)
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
            float o = Mathf.Max(MinOut, Vector3.Dot(p - refPos, dir)), x = Vector3.Dot(p - refPos, along);
            float limit = cannons.TraverseLimit;
            bool held = maxOut > MinOut;
            if (radial)
            {
                limit = Mathf.Max(limit - ArcadeEdge, 0f);
                // A gun at the other end sees the edge farther along its line, by its share of the span
                if (held) maxOut = Mathf.Max(MinOut, Mathf.Min(maxOut, maxOut / ReachShare - (aMax - aMin) * Mathf.Sin(limit * Mathf.Deg2Rad) - 2f));
                if (held && o > maxOut) x *= maxOut / o;
            }
            if (held) o = Mathf.Min(o, maxOut);
            float spread = o * Mathf.Tan(limit * Mathf.Deg2Rad);
            // The arcade aim: seen from the middle of the side within the guns' traverse. Up to the end guns' own edges, an aim
            // close in stood off the ship's end and the cone ran along her side, where no gun turns (user 2026-12-24)
            if (radial) aMin = aMax = 0f;
            float al = Mathf.Clamp(x, aMin - spread, aMax + spread);
            if (radial && held)
            {
                float end = Mathf.Clamp(al, aMin, aMax), past = al - end, dist = Mathf.Sqrt(o * o + past * past);
                if (dist > maxOut) { o *= maxOut / dist; al = end + past * maxOut / dist; }
            }
            Vector3 q = refPos + dir * o + along * al;
            q.y = 0f;
            return q;
        }

        /// <summary>
        /// The side's guns are told their elevation and traverse for their points of the locked shape (each its own: the existing flight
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
            using var perf = PerfTimer.Measure("GunLaying.Order");
            // Each gun to its own point of the shape (a point: all to it); one that can't reach it within its traverse is
            // laid at the limit toward it (LayFor clamps): the zone the shots really go to (ZoneBox)
            var l = locks[s];
            var f = Frame(side);
            Places(side, l.shape, placeX, placeY);
            Levels(side, l.c);
            float level = LevelShare(ammo, Flat(l.c));
            // No allowance for the drift (user 2026-12-14): the guns fire where they are laid; the cone shows where the
            // ship's way then carries the balls (UpdateLanding), the zone stays where they are aimed
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null) continue;
                Vector3 p = ShapePoint(side, l.c, f, l.shape.x * placeX[i], l.shape.y * placeY[i] + levelY[i], sea);
                float hint = sameAmmo ? LastElev(i) : float.NaN;
                cannons.LayFor(c, ammo, p, out float e, out float y, hint);
                SetLastElev(i, e);
                e = Mathf.Lerp(e, 0f, level);
                Vector3 to = p - c.MuzzlePosition;
                cannons.SetOrder(i, e, y, new Vector2(to.x, to.z).magnitude);
            }
        }

        readonly Vector3[] landOff = new Vector3[2];   // where the middle gun's ball lands now off its point of the zone (flat)
        readonly Vector3[] landNew = new Vector3[2];   // as last reckoned; the arcade aim's landOff eases to it
        readonly float[] landAt = { -1f, -1f };
        const float EaseTime = 0.08f;                  // s
        static float Ease => 1f - Mathf.Exp(-Time.unscaledDeltaTime / EaseTime);
        const float LandRate = 10f;                    // a second

        /// <summary>
        /// Where a side's shots really land now (user 2026-12-14: the zone must move as they do): its middle gun's ball,
        /// fired now on its order, off that gun's point of the zone — whatever the lay missed since it was made (her way
        /// and turn changed, a limit). Added to the drawn zone and cone with the ripple shift.
        /// </summary>
        void UpdateLanding(Broadside side, float sea)
        {
            int s = (int)side;
            var l = locks[s];
            if (!l.set || !AimAssist.Drift) { landOff[s] = landNew[s] = Vector3.zero; return; }
            // The arcade aim: eased to the last reckoning every frame — taken as reckoned, ten times a second, the fill jumped (#321)
            if (Arcade) landOff[s] = Vector3.Lerp(landOff[s], landNew[s], Ease);
            if (Time.unscaledTime - landAt[s] < 1f / LandRate) return;
            landAt[s] = Time.unscaledTime;
            int i = MiddleGunIndex(side);
            if (i < 0 || !cannons.TryGetOrder(i, out float e, out float yaw, out _)) { landOff[s] = Vector3.zero; return; }
            var c = cannons.cannons[i];
            Places(side, l.shape, zoneX, zoneY);
            Levels(side, l.c);
            Vector3 P = ShapePoint(side, l.c, Frame(side), l.shape.x * zoneX[i], l.shape.y * zoneY[i] + levelY[i], sea);
            var ammo = cannons.LoadedAmmo(side);
            if (Arcade)   // laid on the point now: the order is up to 50 ms old, and with the mouse moving its lag showed as drift
            {
                cannons.LayFor(c, ammo, P, out e, out yaw, e);
                e = Mathf.Lerp(e, 0f, LevelShare(ammo, Flat(l.c)));
            }
            Vector3 line = cannons.FireLine(c, yaw);
            float range = Vector3.Dot(P - c.MuzzlePosition, line);
            if (range < 1f) { landOff[s] = Vector3.zero; return; }
            cannons.Predict(c, ammo, e, 0f, yaw, out Vector3 hit, out _, null, 0.08f, range);
            Vector3 d = hit - P;
            d.y = 0f;
            landNew[s] = d;
            if (!Arcade) landOff[s] = d;
        }

        /// <summary>The live gun of the side nearest the middle of its guns (null: none).</summary>
        int MiddleGunIndex(Broadside side)
        {
            Vector3 sum = Vector3.zero;
            int n = 0;
            foreach (var c in cannons.cannons) if (c.side == side && c.pivot != null) { sum += c.MuzzlePosition; n++; }
            if (n == 0) return -1;
            sum /= n;
            int best = -1;
            float bd = float.MaxValue;
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null || !cannons.CanFire(i)) continue;
                float d = (c.MuzzlePosition - sum).sqrMagnitude;
                if (d < bd) { bd = d; best = i; }
            }
            return best;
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
            bool showSingleAim = singleFire && !SailingGame.Core.PadInput.UsingPad;
            bool showCone = coneOn && !showSingleAim;

            // The locks: in the centre of the zone where the side's shots go a ring as big as the shot's spread there fully
            // converged (M5.6), filling yellow from the top clockwise as the side reloads (grey = not yet), on a thin line
            // down to the water; round it a thin grey outline of the zone. While dragging, that side's lock shows the new shape
            using (PerfTimer.Measure("GunLaying.Draw.Locks"))   // #250: what of the marks costs the 0.5 ms a frame
            for (int s = 0; s < 2; s++)
            {
                if (!locks[s].set || !Shown(s)) continue;
                var side = (Broadside)s;
                var l = pressing && dragShown && side == dragSide ? dragPreview : locks[s];
                if (!l.set) l = locks[s];
                // The zone: where the guns are aimed (user 2026-12-14); the cone: where the balls land — the ripple shift and the
                // ship's way carrying them (UpdateLanding) — but not while a new zone is being stretched
                bool stretching = pressing && dragShown && side == dragSide;
                var box = ZoneBoxPaced(side, l.c, l.shape, sea, false);
                Box lands = !showCone || stretching ? box : ZoneBoxPaced(side, l.c, l.shape, sea, true);
                // Following the crosshair: drawn at it every frame. The guns are laid there only 20 times a second, and between
                // two layings the lock rode with the ship and jumped back: the aim trembled (#321)
                if (!pinned[s] && !pressing && side == candSide && hasCandidate && !outOfReach)
                {
                    l.c = ToShip(candidate);
                    l.c.y = shownHeight;
                    if (Arcade) { box = Eased(box, s * 2); lands = Eased(lands, s * 2 + 1); }
                    box = Moved(box, side, l.c, sea);
                    lands = Moved(lands, side, l.c, sea);
                }
                Vector3 p = LockCentre(l, sea), w = p;   // the ring and the label stay where it was locked (user 2026-12-14)
                lockMark[s] = p;
                if (showCone) Cone(side, lands, sea);
                w.y = sea + WaterLift;
                Segment(w, p, LinePixels, WithAlpha(AimLineColor, 0.7f));
                float r = AtLeastPixels(p, SpreadRadius(side, Flat(p - transform.position)));
                if (AimAssist.ZoneOutline) ZoneOutline(side, box, r, false);
                if (!Arcade) SetShape(side, l, box, r);
                Face(side, p);
                GunRing(p, r, side);
                Spike(p, r);
                if (!pinned[s] && side == candSide && hasCandidate) MarkCross(p, r);   // following the crosshair: it is the mark
            }

            if (showCone)
                using (PerfTimer.Measure("GunLaying.Draw.Cones"))
                for (int s = 0; s < 2; s++)
                {
                    if (!locks[s].set || !Shown(s) || !ConeTime((Broadside)s) || (pressing && s == (int)dragSide)) coneShown[s] = false;   // no lock, reloading, a new aim being made: no cone
                    if (coneShown[s]) DrawCone(s, sea);
                }
            // The picked gun's flight to the crosshair, a thin arc (user 2026-12-14), from any view
            using (PerfTimer.Measure("GunLaying.Draw.Aim"))
            {
                if ((showSingleAim || AimAssist.SingleArc) && singleGun >= 0 && hasCandidate && !dragShown)
                    SingleArc();
                LeadSpike(sea);
                if (hasCandidate && !dragShown) DrawCandidate(sea);
            }   // stretching a zone: the cursor's aim hidden (user 2026-12-14)
            scaleLabels.Clear();
            if (deckView && hasCandidate && !dragShown && AimAssist.DeckScale) RangeScale(sea);
            using var meshPerf = PerfTimer.Measure("GunLaying.Draw.Mesh");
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
            AimOverlay.Draw(mesh, material, Matrix4x4.identity);   // over the fog
        }

        // ------------------------------------------------------------------ the broadside's cone (step 3, ShipAI.Fix.AimCone)

        const int ConeRings = 30, ConeQuarter = 7;   // slices from the guns to the water; points a quarter of the section (28 round)
        const float ConeRebuild = 0.05f;              // s: rebuilt at most 20 times a second, and only when it changed
        // Alpha ∝ 1 / the section's area: the fully converged zone's section ConeAlphaRef, held in ConeAlphaMin .. ConeAlphaMax
        const float ConeAlphaRef = 0.07f, ConeAlphaMin = 0.012f, ConeAlphaMax = 0.11f;
        const float ConeClear = 100f, ConeFade = 60f; // m from the guns: nothing up to ConeClear, full ConeFade m later
        const float ArcadeBefore = 100f, ArcadeFade = 20f;   // the arcade aim: shown from this far before the aim, full ArcadeFade m later
        float nearFrom = ConeClear, nearFade = ConeFade;
        // The arcade aim close in: the cone and its fill fade out over FarFade m past the aim (user 2026-12-24)
        const float FarFade = 100f, FarFadeFull = 100f, FarFadeStart = 150f;
        float farFrom, farShare;
        const float ConeSafety = 1.5f;                // a safety end only: this × the shot's reach (never met in play)
        static readonly Color ConeColor = new Color(0.86f, 0.9f, 0.97f, 1f);
        // Its outline on the sea, as thin and faint as the ship line of the shader (user 2026-12-14: was 1 px, 0.5 — thicker
        // and brighter): alpha where as wide as the converged zone; wider cone — fainter, not under ConeWaterMin of it
        static readonly Color ConeWaterColor = new Color(1f, 0.97f, 0.9f, 0.3f);
        const float ConeWaterPixels = 0.6f, ConeWaterMin = 0.15f;

        static readonly Color ConeEdgeColor = new Color(1f, 0.97f, 0.9f, 0.3f);   // the shader's ship line (its default)
        static readonly int EdgeColorId = Shader.PropertyToID("_EdgeColor"), SurfaceShareId = Shader.PropertyToID("_SurfaceShare"),
            FillColorId = Shader.PropertyToID("_FillColor"), HitAId = Shader.PropertyToID("_HitA"), HitBId = Shader.PropertyToID("_HitB"),
            HitRightId = Shader.PropertyToID("_HitRight"), HitOutId = Shader.PropertyToID("_HitOut");
        static readonly Color ConeGrey = new Color(0.66f, 0.68f, 0.72f, 1f);       // the side can't fire now (#321)
        const float ArcadeEdgeAlpha = 0.6f, FillReady = 0.24f, FillGrey = 0.2f;    // the outline on a ship; the fill, ready / not
        readonly Vector4[][] hitA = new Vector4[3][], hitB = new Vector4[3][];
        readonly MaterialPropertyBlock[] coneProps = new MaterialPropertyBlock[3];   // one a cone: drawn later (AimOverlay)

        /// <summary>The cone shows from the side being loaded through its whole broadside, until its last gun has fired;
        /// the arcade aim's always (grey while the side can't fire, #321).</summary>
        bool ConeTime(Broadside side) => Arcade || cannons.CanBroadside(side) || Firing(side);

        /// <summary>The side's broadside is going off or its balls are still in the air (approximately, <see cref="LastFlight"/>).</summary>
        bool Firing(Broadside side) => cannons.RipplePending(side) || Time.time < coneHoldUntil[(int)side];

        readonly bool[] wasFiring = new bool[2];
        readonly float[] coneHoldUntil = { float.NegativeInfinity, float.NegativeInfinity };

        /// <summary>
        /// The broadside's last ball in the air, s from its gun's shot (an approximation, not the real balls): the aftmost
        /// firing gun of the side (the ripple goes bow to stern), its order (no spread) flown to the water with the shot it
        /// fired (Predict). A ball that hits something earlier — the cone stays a little longer.
        /// </summary>
        float LastFlight(Broadside side)
        {
            for (int i = cannons.cannons.Length - 1; i >= 0; i--)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null || !cannons.CanFire(i) || !cannons.TryGetOrder(i, out float e, out float y, out _)) continue;
                cannons.Predict(c, cannons.Ammo(cannons.ShotAmmoIndex(i)), e, 0f, y, out _, out float time);
                return time;
            }
            return 0f;
        }

        static bool coneOn => AimAssist.Cone || AimAssist.ConeLines || AimAssist.HitFill;   // the broadside's cone: its surface or its lines (#154)
        Material coneMaterial;
        bool coneNoShader;
        readonly Mesh[] coneMesh = new Mesh[3];   // port, starboard, the single gun (step 6)
        readonly bool[] coneShown = new bool[3];
        readonly float[] coneBuilt = { float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity }, coneElev = { float.NaN, float.NaN, float.NaN };
        readonly int[] coneKey = new int[3];
        readonly float[] conePad = new float[3];
        int arcSeg = 1;   // the arc's piece last asked for: the next is near it
        readonly List<Vector4>[] coneWater = { new List<Vector4>(32), new List<Vector4>(32), new List<Vector4>(32) };   // its outline on the sea, ship frame; w = alpha (< 0: none)
        const int ConeVerts = ConeRings * ConeQuarter * 4 + 2;
        readonly List<Vector3> coneArc = new List<Vector3>(128);
        readonly Vector3[] coneV = new Vector3[ConeVerts];
        readonly Color[] coneC = new Color[ConeVerts];
        readonly Vector2[] coneUV = new Vector2[ConeVerts];
        readonly List<float> arcAlong = new List<float>(128), arcH = new List<float>(128), arcLat = new List<float>(128);
        readonly float[] ringD = new float[ConeRings], ringA = new float[ConeRings];

        /// <summary>The ship frame the cone is kept in: her position on the mean sea, heading only.</summary>
        Matrix4x4 ConeFrame(float sea)
        {
            Vector3 o = transform.position;
            o.y = sea;
            return Matrix4x4.TRS(o, Heading(), Vector3.one);
        }

        /// <summary>
        /// A side's cone: shown while the side has a lock and is loaded; rebuilt (≤ 20 Hz) when its zone (ripple-shifted),
        /// spread, shot or live guns changed — kept in the ship's frame, so her moving needs no rebuild.
        /// </summary>
        void Cone(Broadside side, in Box b, float sea)
        {
            int s = (int)side;
            // No cone while that side's new aim is being made (RMB held), none while reloading (user 2026-12-14)
            if (Looks.Off || !ConeTime(side) || (pressing && side == dragSide)) { coneShown[s] = false; return; }
            if (!ConeReady(s, side.ToString())) return;
            Vector3 lc = Quaternion.Inverse(Heading()) * (b.centre - transform.position);
            // The spread now; during the broadside the one it was fired at (the firing reset the convergence)
            float pad = SpreadRadius(side, Flat(b.centre - transform.position)) *
                        ((Arcade ? cannons.RipplePending(side) : Firing(side)) ? cannons.FiringSpread(side) : cannons.SpreadScale(side));
            int key = System.HashCode.Combine(Mathf.RoundToInt(lc.x * 10f), Mathf.RoundToInt((b.centre.y - sea) * 10f), Mathf.RoundToInt(lc.z * 10f),
                                              Mathf.RoundToInt((b.x1 - b.x0) * 10f), Mathf.RoundToInt((b.y1 - b.y0) * 10f), Mathf.RoundToInt(pad * 20f),
                                              System.HashCode.Combine(cannons.LoadedAmmoIndex(side), cannons.FirableCount(side),
                                                  Mathf.RoundToInt(LocalVelocity().z * 4f), Mathf.RoundToInt(YawRate() * 4f), AimAssist.Drift, Arcade));   // her way bends it (#154: if shown)
            float now = Time.unscaledTime;
            if (!Arcade && coneShown[s] && (key == coneKey[s] || now - coneBuilt[s] < ConeRebuild)) return;
            if (Arcade && coneShown[s]) pad = Mathf.Lerp(conePad[s], pad, Ease);
            conePad[s] = pad;
            // The arcade aim's any frame: its fill lies on the ship aimed at, where a step shows — but not for a move too small to see
            if (Arcade && !ConeMoved(s, key, lc, b, pad, sea) && coneShown[s]) return;
            using var perf = PerfTimer.Measure("GunLaying.Cone");
            coneShown[s] = BuildCone(s, side, b, pad, sea);
            coneKey[s] = key;
            coneBuilt[s] = now;
        }

        const int ConeInputs = 14;
        readonly float[][] coneFrom = { new float[ConeInputs], new float[ConeInputs] };   // what the arcade cone was last built from
        readonly int[] coneFromKey = new int[2];
        readonly float[] coneNow = new float[ConeInputs];

        /// <summary>Something the arcade cone is built from has moved since: by 1–2 cm, a hundredth of a degree of her roll.</summary>
        bool ConeMoved(int s, int key, Vector3 lc, in Box b, float pad, float sea)
        {
            var q = Quaternion.Inverse(Heading()) * transform.rotation;
            var v = LocalVelocity();
            var n = coneNow;
            n[0] = lc.x; n[1] = b.centre.y - sea; n[2] = lc.z; n[3] = b.x0; n[4] = b.x1; n[5] = b.y0; n[6] = b.y1; n[7] = pad;
            n[8] = transform.position.y - sea; n[9] = landOff[s].x; n[10] = landOff[s].z;
            n[11] = v.x; n[12] = v.z; n[13] = YawRate();
            var was = coneFrom[s];
            // q: her roll and pitch, as sines of the half angle — 1e-4 is a hundredth of a degree, 2 mm at a gun 10 m off
            bool moved = key != coneFromKey[s] || Mathf.Abs(q.x - coneTilt[s].x) > 1e-4f || Mathf.Abs(q.z - coneTilt[s].y) > 1e-4f;
            for (int i = 0; i < ConeInputs && !moved; i++) moved = Mathf.Abs(n[i] - was[i]) > (i == 7 ? 0.005f : 0.015f);
            if (!moved) return false;
            System.Array.Copy(n, was, ConeInputs);
            coneFromKey[s] = key;
            coneTilt[s] = new Vector2(q.x, q.z);
            return true;
        }

        readonly Vector2[] coneTilt = new Vector2[2];

        /// <summary>The cone's material (once) and mesh slot <paramref name="s"/>; false — no shader.</summary>
        bool ConeReady(int s, string what)
        {
            if (coneMaterial == null)
            {
                if (coneNoShader) return false;
                var shader = Shader.Find("SailingGame/AimCone");
                if (shader == null) { coneNoShader = true; Debug.LogError("[GunLaying] the shader SailingGame/AimCone is missing: no broadside's cone"); return false; }
                coneMaterial = new Material(shader) { name = "GunLaying cone" };
            }
            if (coneMesh[s] == null) { coneMesh[s] = new Mesh { name = "GunLaying cone " + what }; coneMesh[s].MarkDynamic(); }
            return true;
        }

        /// <summary>
        /// One lofted surface: from the side's gun line (foremost to aftmost live gun, at the guns' height) along the mean
        /// arc (the middle gun laid for the zone's centre) to the zone — its section there the zone padded by the spread now
        /// (fully converged: the locked capsule itself) — and on, widening as the spread does, until its top is under the
        /// water. Each section a capsule in the marks' plane; alpha ∝ 1 / its area, none near the own ship.
        /// </summary>
        bool BuildCone(int s, Broadside side, in Box b, float pad, float sea, int only = -1)
        {
            Cannon fore = null, aft = null;
            float fMax = float.MinValue, fMin = float.MaxValue, hLo = float.MaxValue, hHi = float.MinValue;
            Vector3 fwd = Heading() * Vector3.forward;
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null || !cannons.CanFire(i) || (only >= 0 && i != only)) continue;
                float f = Vector3.Dot(c.MuzzlePosition, fwd), h = CalmHeight(c, c.MuzzlePosition.y);
                if (f > fMax) { fMax = f; fore = c; }
                if (f < fMin) { fMin = f; aft = c; }
                hLo = Mathf.Min(hLo, h); hHi = Mathf.Max(hHi, h);
            }
            if (fore == null) return false;
            Vector3 G = 0.5f * (fore.MuzzlePosition + aft.MuzzlePosition);
            float Gh = 0.5f * (hLo + hHi);   // the gun line's height over a calm sea
            Cannon mid = null;
            float best = float.MaxValue;
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null || !cannons.CanFire(i) || (only >= 0 && i != only)) continue;
                float d = Mathf.Abs(Vector3.Dot(c.MuzzlePosition - G, fwd));
                if (d < best) { best = d; mid = c; }
            }
            Face(side, b.P);
            Vector3 right = faceRight;
            Vector3 C = b.centre;
            float D = Flat(C - G);
            if (D < 1f) return false;
            nearFrom = Arcade ? Mathf.Max(D - ArcadeBefore, MinOut) : ConeClear;
            nearFade = Arcade ? ArcadeFade : ConeFade;
            farFrom = D;
            farShare = Arcade ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(FarFadeFull, FarFadeStart, D)) : 0f;
            float gx = 0.5f * Mathf.Abs(Vector3.Dot(fore.MuzzlePosition - aft.MuzzlePosition, right)), gy = 0.5f * (hHi - hLo);
            float bx = 0.5f * (b.x1 - b.x0), by = 0.5f * (b.y1 - b.y0);
            float rFull = SpreadRadius(side, Flat(C - transform.position));
            float Ch = C.y - sea;

            // The mean arc: the middle gun laid for the centre, its flight (height over the sea by the distance along its line)
            var ammo = cannons.LoadedAmmo(side);
            cannons.LayFor(mid, ammo, C - (s < 2 ? landOff[s] : Vector3.zero), out float e, out float yaw, coneElev[s]);   // the gun laid at the zone, its ball carried to C
            coneElev[s] = e;
            if (s < 2) e = Mathf.Lerp(e, 0f, LevelShare(ammo, Flat(C - transform.position)));   // as the guns are ordered (Order)
            coneArc.Clear(); arcAlong.Clear(); arcH.Clear(); arcLat.Clear(); arcSeg = 1;
            cannons.Predict(mid, ammo, e, 0f, yaw, out _, out _, coneArc, 0.05f);
            Vector3 m = mid.MuzzlePosition, line = cannons.FireLine(mid, yaw), across = Vector3.Cross(Vector3.up, line);
            foreach (var p in coneArc) { arcAlong.Add(Vector3.Dot(p - m, line)); arcH.Add(p.y - sea); arcLat.Add(Vector3.Dot(p - m, across)); }
            if (arcAlong.Count < 2) return false;
            float Dg = Mathf.Max(1f, Vector3.Dot(C - m, line));
            float h0 = ArcAt(0f), h1 = ArcAt(Dg);
            float l0 = ArcAt(0f, arcLat), l1 = ArcAt(Dg, arcLat);

            // Where it ends: always at the water — its top under it (user 2026-12-14: was cut at 2.5 × D, in the air when the
            // aim was close). Its height stops growing where its centre goes under (its width doesn't), so the top gets there
            // too; a safety end far past the shot's reach
            float dMax = Mathf.Max(ConeSafety * cannons.Reach(ammo), 2f * D);
            // Past the zone the centre is the arc moved by (Ch - h1), the half height constant once the centre is under: both
            // ends straight from the arc's pieces (was 2 × 400 steps, #325)
            float dWater = Mathf.Min(dMax, ArcUnder(Dg, h1 - Ch) * D / Dg);
            float uWater = dWater / D;
            float dEnd = Mathf.Min(dMax, ArcUnder(Dg, h1 - Ch - HalfH(dWater)) * D / Dg);
            // Only the part that shows is built (#325: the rest cost the graphics card as much, across the screen from the guns on)
            float dFrom = Mathf.Max(nearFrom, 0f), dTo = farShare >= 0.999f ? Mathf.Min(dEnd, D + FarFade) : dEnd;
            if (dTo - dFrom < 1f) return false;
            // A ring at the zone itself, if it shows
            bool zoneIn = dFrom < D - 0.5f && dTo > D + 0.5f;
            int before = zoneIn ? Mathf.Clamp(Mathf.RoundToInt((ConeRings - 1) * (D - dFrom) / (dTo - dFrom)), 6, ConeRings - 7) : ConeRings - 1;
            float dMid = zoneIn ? D : dTo;
            for (int i = 0; i < ConeRings; i++)
                ringD[i] = i <= before ? Mathf.Lerp(dFrom, dMid, i / (float)before) : Mathf.Lerp(dMid, dTo, (i - before) / (float)(ConeRings - 1 - before));

            // The rings, in the ship's frame (position on the mean sea, heading only)
            Matrix4x4 toShip = ConeFrame(sea).inverse;
            float aRef = bx + rFull, bRef = by + rFull, rRef = Mathf.Min(aRef, bRef);
            float areaRef = Mathf.Max(4f * aRef * bRef - (4f - Mathf.PI) * rRef * rRef, 1e-3f);
            const int M = 4 * ConeQuarter;
            int vert = 0;
            Color col = QualitySettings.activeColorSpace == ColorSpace.Linear ? ConeColor.linear : ConeColor;   // the shader takes it as linear
            // The sections for the fill (the shader's pass Hit): all in planes across the same normal, the ship's frame
            var ringsA = hitA[s] ??= new Vector4[ConeRings];
            var ringsB = hitB[s] ??= new Vector4[ConeRings];
            Vector3 rightS = toShip.MultiplyVector(right), outS = Vector3.Cross(rightS, Vector3.up);
            Vector3 Gf = new Vector3(G.x, 0f, G.z), Cf = new Vector3(C.x, 0f, C.z);
            for (int i = 0; i < ConeRings; i++)
            {
                float d = ringD[i], u = d / D, w = Mathf.Min(u, 1f);
                float a = Mathf.Lerp(gx, bx, w) + pad * u, bb = HalfH(d), R = Mathf.Min(a, bb);
                ringA[i] = a;
                Vector3 centre = Gf + (Cf - Gf) * u;
                // Bent as the ball's flight is (user 2026-12-14): the ship's way it keeps carries it sideways — the mean arc's
                // swing off its chord, the ends where they are
                if (AimAssist.Drift) centre += across * (ArcAt(u * Dg, arcLat) - Mathf.Lerp(l0, l1, Mathf.Min(u, 1f)));
                centre.y = sea + Centre(d);
                float area = 4f * a * bb - (4f - Mathf.PI) * R * R;
                float near = Near(d);
                Vector3 cs = toShip.MultiplyPoint3x4(centre);
                ringsA[i] = new Vector4(Vector3.Dot(cs, outS), Vector3.Dot(cs, rightS), cs.y, near);
                ringsB[i] = new Vector4(a, bb, 0f, 0f);
                float sizeX = Mathf.Max(a - R, 0f), sizeY = Mathf.Max(bb - R, 0f);
                float alpha = Mathf.Clamp(ConeAlphaRef * areaRef / Mathf.Max(area, 1e-3f), ConeAlphaMin, ConeAlphaMax) * near;
                col.a = alpha;
                var shown = new Vector2(near, 0f);
                for (int q = 0; q < 4; q++)
                {
                    float sx = q == 0 || q == 3 ? 1f : -1f, sy = q < 2 ? 1f : -1f;
                    for (int j = 0; j < ConeQuarter; j++, vert++)
                    {
                        Vector2 dir = ConeCircle[q * ConeQuarter + j];
                        coneV[vert] = cs + rightS * (sx * sizeX + R * dir.x) + Vector3.up * (sy * sizeY + R * dir.y);
                        coneC[vert] = col;
                        coneUV[vert] = shown;
                    }
                }
            }
            // Closed at both ends: the fill is drawn on the far wall, so every line of sight has to meet one
            for (int cap = 0; cap < 2; cap++, vert++)
            {
                int first = cap == 0 ? 0 : (ConeRings - 1) * M;
                coneV[vert] = 0.5f * (coneV[first] + coneV[first + M / 2]);
                coneC[vert] = coneC[first];
                coneUV[vert] = coneUV[first];
            }
            var block = coneProps[s] ??= new MaterialPropertyBlock();
            block.SetVectorArray(HitAId, ringsA);
            block.SetVectorArray(HitBId, ringsB);
            block.SetVector(HitRightId, rightS);
            block.SetVector(HitOutId, outS);
            var mesh = coneMesh[s];
            mesh.SetVertices(coneV);
            mesh.SetColors(coneC);
            mesh.SetUVs(0, coneUV);
            if (mesh.GetIndexCount(0) == 0)   // the same triangles always
            {
                mesh.SetTriangles(ConeTriangles(), 0, false);
                mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 20000f);   // AimOverlay culls nothing
            }

            // Its outline on the sea: where each lengthwise line of the surface first goes under the mean sea level
            var water = coneWater[s];
            water.Clear();
            for (int j = 0; j < M; j++)
            {
                Vector4 hit = new Vector4(0f, 0f, 0f, -1f);
                for (int i = 1; i < ConeRings; i++)
                {
                    Vector3 p0 = coneV[(i - 1) * M + j], p1 = coneV[i * M + j];
                    if (p0.y <= 0f || p1.y > 0f) continue;
                    float f = p0.y / (p0.y - p1.y);
                    Vector3 p = Vector3.Lerp(p0, p1, f);
                    float a = Mathf.Lerp(ringA[i - 1], ringA[i], f), d = Mathf.Lerp(ringD[i - 1], ringD[i], f);
                    hit = new Vector4(p.x, 0f, p.z, ConeWaterColor.a * Mathf.Clamp(aRef / Mathf.Max(a, 1e-3f), ConeWaterMin, 1f) * Near(d));
                    break;
                }
                water.Add(hit);
            }
            return true;

            // Height of the arc's centre over the sea d m out from the gun line toward the zone: the middle gun's flight,
            // pinned to the gun line's height at the guns and the zone's centre at the zone; past it the flight on
            float Centre(float d)
            {
                float u = d / D, w = Mathf.Min(u, 1f);
                return ArcAt(u * Dg) + (1f - w) * (Gh - h0) + w * (Ch - h1);
            }
            float HalfH(float d)
            {
                float u = d / D;
                return Mathf.Lerp(gy, by, Mathf.Min(u, 1f)) + pad * Mathf.Min(u, uWater);
            }
        }

        static readonly Vector2[] ConeCircle = MakeCircle();   // round a section, a quarter at a time, both ends of each in it

        static Vector2[] MakeCircle()
        {
            var to = new Vector2[4 * ConeQuarter];
            for (int i = 0; i < to.Length; i++)
            {
                float th = (i / ConeQuarter + i % ConeQuarter / (float)(ConeQuarter - 1)) * 0.5f * Mathf.PI;
                to[i] = new Vector2(Mathf.Cos(th), Mathf.Sin(th));
            }
            return to;
        }

        /// <summary>The walls between the sections, wound inward, and the two ends round their middles.</summary>
        static int[] ConeTriangles()
        {
            const int M = 4 * ConeQuarter;
            var t = new int[(ConeRings - 1) * M * 6 + 2 * M * 3];
            int n = 0;
            for (int i = 1; i < ConeRings; i++)
            {
                int r0 = (i - 1) * M, r1 = i * M;
                for (int j = 0; j < M; j++)
                {
                    int j1 = (j + 1) % M;
                    t[n++] = r0 + j; t[n++] = r1 + j; t[n++] = r0 + j1;
                    t[n++] = r0 + j1; t[n++] = r1 + j; t[n++] = r1 + j1;
                }
            }
            for (int cap = 0; cap < 2; cap++)
            {
                int first = cap == 0 ? 0 : (ConeRings - 1) * M, middle = ConeRings * M + cap;
                for (int j = 0; j < M; j++)
                {
                    int j1 = first + (j + 1) % M;
                    t[n++] = middle; t[n++] = cap == 0 ? first + j : j1; t[n++] = cap == 0 ? j1 : first + j;
                }
            }
            return t;
        }

        /// <summary>How far along the arc, from <paramref name="from"/> on, it first goes under a height (past its end by its last slope).</summary>
        float ArcUnder(float from, float level)
        {
            int n = arcAlong.Count;
            float a = from, h = ArcAt(from);
            if (h < level) return from;
            for (int k = 1; k < n; k++)
            {
                if (arcAlong[k] <= a) continue;
                float h1 = arcH[k];
                if (h1 < level) return a + (arcAlong[k] - a) * (h - level) / (h - h1);
                a = arcAlong[k]; h = h1;
            }
            float slope = (arcH[n - 1] - arcH[n - 2]) / Mathf.Max(arcAlong[n - 1] - arcAlong[n - 2], 1e-4f);
            return slope < -1e-5f ? a + (level - h) / slope : float.PositiveInfinity;
        }

        /// <summary>The cone's arc: height over the sea at a distance along the middle gun's line (the flight's last slope past its end).</summary>
        float ArcAt(float along) => ArcAt(along, arcH);

        float ArcAt(float along, List<float> of)
        {
            int n = arcAlong.Count;
            int k = Mathf.Clamp(arcSeg, 1, n - 1);
            while (k > 1 && arcAlong[k - 1] >= along) k--;
            while (k < n - 1 && arcAlong[k] < along) k++;
            arcSeg = k;
            float a0 = arcAlong[k - 1], a1 = arcAlong[k];
            float f = (along - a0) / Mathf.Max(a1 - a0, 1e-4f);
            return Mathf.LerpUnclamped(of[k - 1], of[k], Mathf.Max(f, 0f));
        }

        /// <summary>0 up to <see cref="nearFrom"/> m out from the guns, smoothly 1 over the next <see cref="nearFade"/> m; past a
        /// close arcade aim smoothly 0 again.</summary>
        float Near(float d)
        {
            float t = Mathf.Clamp01((d - nearFrom) / nearFade);
            return t * t * (3f - 2f * t) * (1f - farShare * Mathf.SmoothStep(0f, 1f, (d - farFrom) / FarFade));
        }

        readonly float[] fillShare = { 1f, 1f };

        /// <summary>How bright the arcade fill is: the shot dense — full; the widest zone halves it, the guns not converged
        /// halve it again (user 2026-12-24).</summary>
        float FillShare(int s)
        {
            if (!Arcade || s > 1) return 1f;
            var side = (Broadside)s;
            float scale = cannons.RipplePending(side) ? cannons.FiringSpread(side) : cannons.SpreadScale(side);
            float loose = Mathf.InverseLerp(1f, Mathf.Max(cannons.SpreadScaleAt(1f), 1.001f), scale);
            float width = arcadeWidth / (float)(WidthNames.Length - 1);
            fillShare[s] = Mathf.Lerp(fillShare[s], (1f - 0.5f * width) * (1f - 0.5f * loose), Ease);
            return fillShare[s];
        }

        /// <summary>The side's cone as last built (it rides with the ship) and its outline on the sea (in the aim's mesh).</summary>
        void DrawCone(int s, float sea)
        {
            if (coneMaterial == null || coneMesh[s] == null) return;
            Matrix4x4 frame = ConeFrame(sea);
            // The ship line yellow (the ring's loaded colour, as faint) while the side is ready to fire; light during the
            // broadside (user 2026-12-14)
            var props = coneProps[s] ??= new MaterialPropertyBlock();
            bool ready = cannons.CanBroadside((Broadside)s);
            Color state = ready ? LoadedColor : ConeGrey;
            Color edge = Arcade ? state : ready ? LoadedColor : ConeEdgeColor;
            edge.a = Arcade ? ArcadeEdgeAlpha : ConeEdgeColor.a;
            Color onWater = Arcade ? state : ConeWaterColor;
            props.SetColor(FillColorId, WithAlpha(state, !AimAssist.HitFill ? 0f : (ready ? FillReady : FillGrey) * FillShare(s)));
            // From the deck the surface itself is not drawn, only where it cuts a ship (and its line on the water, below)
            props.SetFloat(SurfaceShareId, deckView || !AimAssist.Cone ? 0f : 1f);
            if (!AimAssist.ConeLines) edge.a = 0f;   // #154: the line where it cuts a ship off with the water's
            props.SetColor(EdgeColorId, edge);
            AimOverlay.Draw(coneMesh[s], coneMaterial, frame, props);
            var water = coneWater[s];
            int n = AimAssist.ConeLines ? water.Count : 0;
            for (int j = 0; j < n; j++)
            {
                Vector4 a = water[j], b = water[(j + 1) % n];
                if (a.w <= 0.003f || b.w <= 0.003f) continue;
                Vector3 pa = frame.MultiplyPoint3x4(new Vector3(a.x, WaterLift, a.z)), pb = frame.MultiplyPoint3x4(new Vector3(b.x, WaterLift, b.z));
                Segment(pa, pb, ConeWaterPixels, WithAlpha(onWater, Mathf.Min(a.w, b.w)));
            }
        }

        void DrawCandidate(float sea)
        {
            // The point under the cursor: a cross on the water, a line up to the point at its height; above the reach red
            Vector3 c = candidate;
            c.y = sea + WaterLift;
            Crosshair(c);
            Vector3 shown = candidate;
            shown.y = sea + shownHeight;
            if (!outOfReach && WantedHeight < shownHeight - 0.05f)
            {
                // Below the floor (close to the side the guns can't go lower than −3°): the part from the set height up to
                // the lowest reachable red, as above the ceiling (user 2026-12-14)
                Vector3 wanted = candidate;
                wanted.y = sea + WantedHeight;
                if (WantedHeight > 0.05f) Segment(c, wanted, LinePixels, AimLineColor);
                Segment(WantedHeight > 0.05f ? wanted : c, shown, LinePixels * 1.3f, CeilingColor);
            }
            else if (shownHeight > 0.05f) Segment(c, shown, LinePixels, AimLineColor);
            if (outOfReach || WantedHeight > shownHeight + 0.05f)
            {
                Vector3 wanted = candidate;
                wanted.y = sea + Mathf.Max(WantedHeight, 0.5f);
                Segment(shown, wanted, LinePixels * 1.3f, CeilingColor);
            }
            // The point: a clock of the side's reload (yellow = loaded share), 0.85 of the locked ring at this range
            if (outOfReach)
            {
                if (singleGun >= 0)
                {
                    Face(candSide, shown);
                    float radius = AtLeastPixels(shown, 0f);
                    MarkCross(shown, radius);
                    GunRing(shown, radius, candSide);
                }
                else Disc(shown, CandidatePixels, CeilingColor);
            }
            else
            {
                // Round the clock, filled and faint without an outline: the zone where the side's shots would
                // go here (its shape now — the dragged one while dragging — as its guns can turn)
                Vector3 local = ToShip(candidate);
                local.y = shownHeight;
                Vector2 shape = CurrentShape(candSide);
                shape.y = Mathf.Clamp(ceiling - shownHeight, 0f, shape.y);
                var box = ZoneBox(candSide, local, shape, sea);   // every frame: it follows the cursor smoothly
                float r = SpreadRadius(candSide, Flat(box.centre - transform.position));
                // From the deck only the clock: the filled zone hid half the narrow view (user 2026-12-14)
                // Not pinned: the side's lock follows the crosshair and is the mark (its thin outline and ring)
                if (!pinned[(int)candSide] && locks[(int)candSide].set) return;
                if (!deckView && AimAssist.ZoneOutline) ZoneOutline(candSide, box, AtLeastPixels(box.centre, r), true);
                // At the crosshair's point (what a press would lock): a thin cross and the ring of the side's guns, the same
                // from the deck and from behind (user 2026-12-14: the filled clock hid the view from the deck)
                Face(candSide, box.P);
                float rr = AtLeastPixels(box.P, CandidateShare * r);
                MarkCross(box.P, rr);
                GunRing(box.P, rr, candSide);
                Spike(box.P, rr);
            }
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
            if (!AimAssist.CrossLines) return;   // #154
            if (FanAt(candSide, c.y, out Vector3 p0, out Vector3 p1, out Vector3 d0, out Vector3 d1) && FanParam(c, p0, p1, d0, d1, out float t, out float r) && r <= fanOuter)
            {
                Vector3 from = Vector3.Lerp(p0, p1, t), dir = Vector3.Slerp(d0, d1, t);
                Segment(from, from + dir * fanOuter, CrossLinePixels, CrossColor);
                const int N = 24;
                line.Clear();
                bool round = PivotOf(candSide, out Vector3 O);   // the honest fan: an arc round its pivot through the point
                float rho = Flat(c - O);
                for (int j = 0; j <= N; j++)
                {
                    float u = j / (float)N;
                    if (round) { Vector3 q = O + Vector3.Slerp(d0, d1, u) * rho; q.y = c.y; line.Add(q); }
                    else line.Add(Vector3.Lerp(p0, p1, u) + Vector3.Slerp(d0, d1, u) * r);
                }
                Ribbon(line, false, CrossLinePixels, CrossColor);
                // Past the fan's left edge (on screen) the arc goes on a little outward, with the range in metres at its
                // end (user 2026-12-14)
                Vector3 e0 = line[0], e1 = line[N];
                bool leftIs0 = cam.WorldToScreenPoint(e0).x <= cam.WorldToScreenPoint(e1).x;
                Vector3 end = leftIs0 ? e0 : e1, inner = leftIs0 ? line[1] : line[N - 1];
                Vector3 outward = end - inner;
                outward.y = 0f;
                if (!deckView && outward.sqrMagnitude > 1e-6f)   // from the deck the range scale says it
                {
                    Vector3 tip = end + outward.normalized * (TickPixels * pixelSize * Vector3.Distance(cam.transform.position, end));
                    Segment(end, tip, CrossLinePixels, CrossColor);
                    rangeTip = tip; rangeShown = r; hasRangeTip = true;
                }
                return;
            }
            Vector3 along = Beam(c);   // abeam; the across line parallel to the hull's long axis (user 2026-12-14)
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

        // The deck view's range scale (step 4): from the deck the water runs at a grazing angle, so the range is hard to judge
        const float ScaleStep = 50f, ScaleLabelStep = 100f;        // m: a tick every 50, labelled every 100
        const float ScaleTickPixels = 5f, ScaleMajorPixels = 9f;   // the ticks' length, px
        const float ScaleMarkPixels = 16f;                         // the point's range mark, px
        const float ScaleMargin = 48f;                             // px: kept this far inside the screen's left edge
        static readonly Color ScaleColor = new Color(0.92f, 0.95f, 1f, 0.32f);
        static readonly Color ScaleLabelColor = new Color(0.92f, 0.95f, 1f, 0.55f);
        readonly List<Vector4> scaleLabels = new List<Vector4>(16);   // xyz the tick's tip, w the range (< 0: the point's mark)

        /// <summary>
        /// The deck view's range scale: along the side's fan edge on the left of the screen (or, past the screen's edge, the
        /// fan's ray just inside it), ticks every <see cref="ScaleStep"/> m from the gun line to the fan's reach, every
        /// <see cref="ScaleLabelStep"/> m longer and labelled, and a longer mark at the point's range (labelled too). Ranges as
        /// the crosshair's: along the fan's ray from the gun line. Faint, as the crosshair.
        /// </summary>
        void RangeScale(float sea)
        {
            float y = sea + WaterLift;
            if (fanOuter <= 1f || !FanGeom(candSide, y, out Vector3 p0, out Vector3 p1, out Vector3 d0, out Vector3 d1)) return;
            Vector3 c = candidate;
            c.y = y;
            if (!FanParam(c, p0, p1, d0, d1, out float tp, out float rp))
            {
                tp = 0.5f;
                rp = Flat(c - 0.5f * (p0 + p1));
            }
            float Sx(float t)
            {
                Vector3 q = cam.WorldToScreenPoint(Vector3.Lerp(p0, p1, t) + Vector3.Slerp(d0, d1, t) * rp);
                return q.z > 0f ? q.x : float.NegativeInfinity;
            }
            float te = Sx(0f) <= Sx(1f) ? 0f : 1f;   // the fan's left edge on screen
            if (Sx(te) < ScaleMargin)
            {
                // Off the screen: the fan's ray that stands ScaleMargin px in (never past the point's own)
                float lo = te, hi = tp;
                if (Sx(hi) < ScaleMargin) lo = hi;
                else
                    for (int k = 0; k < 16; k++)
                    {
                        float mid = 0.5f * (lo + hi);
                        if (Sx(mid) < ScaleMargin) lo = mid; else hi = mid;
                    }
                te = hi;
            }
            Vector3 from = Vector3.Lerp(p0, p1, te), dir = Vector3.Slerp(d0, d1, te);
            Vector3 eye = cam.transform.position;
            Vector3 mark = from + dir * rp;
            Vector3 left = Vector3.Cross(Vector3.up, dir).normalized;   // across the ray, on the water: toward the screen's left
            if (cam.WorldToScreenPoint(mark + left).x > cam.WorldToScreenPoint(mark).x) left = -left;
            Segment(from + dir * ScaleStep, from + dir * fanOuter, CrossLinePixels, ScaleColor);
            for (float r = ScaleStep; r <= fanOuter + 0.01f; r += ScaleStep)
            {
                Vector3 q = from + dir * r;
                bool major = Mathf.RoundToInt(r / ScaleStep) % Mathf.RoundToInt(ScaleLabelStep / ScaleStep) == 0;
                Vector3 tip = q + left * ((major ? ScaleMajorPixels : ScaleTickPixels) * pixelSize * Vector3.Distance(eye, q));
                Segment(q, tip, CrossLinePixels, ScaleColor);
                if (major) scaleLabels.Add(new Vector4(tip.x, tip.y, tip.z, r));
            }
            Vector3 markTip = mark + left * (ScaleMarkPixels * pixelSize * Vector3.Distance(eye, mark));
            Segment(mark, markTip, CrossLinePixels * 1.6f, CrossLabelColor);
            scaleLabels.Add(new Vector4(markTip.x, markTip.y, markTip.z, -Mathf.Max(rp, 0.01f)));
        }

        /// <summary>The side's fan as ShipAiming draws it (only while it shows: TargetSelector.FansOn): from the foremost live gun
        /// (p0, its fire line turned to the bow by the traverse limit, d0) to the aftmost (p1, d1), at height y.</summary>
        bool FanAt(Broadside side, float y, out Vector3 p0, out Vector3 p1, out Vector3 d0, out Vector3 d1)
        {
            p0 = p1 = d0 = d1 = Vector3.zero;
            var selector = aiming != null ? aiming.GetComponent<TargetSelector>() : null;
            if (aiming == null || !aiming.showRangeFans || selector == null || !selector.FansOn || fanOuter <= 1f) return false;
            return FanGeom(side, y, out p0, out p1, out d0, out d1);
        }

        /// <summary>The side's fan whether it shows or not: the foremost live gun (p0) with its fire line turned to the bow by
        /// the traverse limit (d0), the aftmost (p1, d1), at height y.</summary>
        bool FanGeom(Broadside side, float y, out Vector3 p0, out Vector3 p1, out Vector3 d0, out Vector3 d1)
        {
            p0 = p1 = d0 = d1 = Vector3.zero;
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
            d0 = cannons.FireLine(fore, cannons.TraverseLimit * Mathf.Sign(Vector3.Dot(Vector3.Cross(Vector3.up, cannons.FireLine(fore)), fwd)));
            d1 = cannons.FireLine(aft, -cannons.TraverseLimit * Mathf.Sign(Vector3.Dot(Vector3.Cross(Vector3.up, cannons.FireLine(aft)), fwd)));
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
            float deg = 2f * ammo.SpreadSigmaDeg(Mathf.Max(range, 1f)) + ammo.PelletCone;
            return Mathf.Max(0.3f, range * Mathf.Tan(deg * Mathf.Deg2Rad));
        }

        /// <summary>The side's guns loaded, 0..1: they load together, so the reload's progress; a side that can't fire — 0.</summary>
        float Loaded(Broadside side) => cannons.FirableCount(side) > 0 ? cannons.ReloadProgress(side) : 0f;

        /// <summary>World radius, but never under <see cref="MinMarkPixels"/> on screen.</summary>
        float AtLeastPixels(Vector3 p, float r) => Mathf.Max(r, MinMarkPixels * pixelSize * Vector3.Distance(cam.transform.position, p));

        // The plane the aim marks lie in (user 2026-12-14): vertical, along the ship's fore-aft axis (heading only) through
        // the point — the fan's ±6° tilt doesn't turn it; right as seen from the ship looking out at that side
        Vector3 faceRight = Vector3.right;

        /// <summary>Sets the marks' plane for a point: vertical, parallel to the ship's long axis.</summary>
        void Face(Broadside side, Vector3 p)
        {
            faceSide = side;
            faceRight = Vector3.Cross(Vector3.up, PivotOf(side, out Vector3 O) ? Radial(O, p) : Beam(p));
        }

        Broadside faceSide;

        // ------------------------------------------------------------------ the honest fan (M5.9, ShipCannons.HonestFan)

        readonly Vector3[] pivots = new Vector3[2];
        readonly bool[] pivotOk = new bool[2];
        readonly int[] pivotFrame = { -1, -1 };

        /// <summary>
        /// The honest fan's pivot (flat, y 0): where its outer edges (the fore gun turned forward to its limit, the aft gun
        /// aft) meet, extended in behind the guns. The crosshair's arc, the zone and its guns' points go round it (user
        /// 2026-12-14). False without HonestFan or when the edges don't meet behind the guns.
        /// </summary>
        bool PivotOf(Broadside side, out Vector3 O)
        {
            O = Vector3.zero;
            if (side == Broadside.Other) return false;
            int s = (int)side;
            if (pivotFrame[s] != Time.frameCount)
            {
                pivotFrame[s] = Time.frameCount;
                pivotOk[s] = false;
                if (FanGeom(side, 0f, out Vector3 p0, out Vector3 p1, out Vector3 d0, out Vector3 d1))
                {
                    float den = d0.x * d1.z - d0.z * d1.x;
                    Vector3 w = p1 - p0;
                    float t = Mathf.Abs(den) > 1e-5f ? (w.x * d1.z - w.z * d1.x) / den : 0f;
                    if (t < -1f) { pivots[s] = p0 + d0 * t; pivots[s].y = 0f; pivotOk[s] = true; }
                }
            }
            O = pivots[s];
            return pivotOk[s];
        }

        /// <summary>Flat unit direction from the pivot out through p.</summary>
        static Vector3 Radial(Vector3 O, Vector3 p)
        {
            Vector3 r = p - O;
            r.y = 0f;
            return r.sqrMagnitude > 1e-6f ? r.normalized : Vector3.forward;
        }

        /// <summary>The point x m along the marks' plane off P (<see cref="Face"/>): straight along faceRight, or with the honest
        /// fan round its pivot (an arc of x m at P's radius). The height kept.</summary>
        Vector3 Bend(Vector3 P, float x)
        {
            if (!PivotOf(faceSide, out Vector3 O)) return P + faceRight * x;
            Vector3 r = P - O;
            r.y = 0f;
            float rho = r.magnitude;
            if (rho < 1f) return P + faceRight * x;
            Vector3 q = O + Quaternion.AngleAxis(x / rho * Mathf.Rad2Deg, Vector3.up) * r;
            q.y = P.y;
            return q;
        }

        /// <summary>Where q is along the marks' plane off P (the inverse of <see cref="Bend"/>): its arc at P's radius round the
        /// pivot, or straight along faceRight.</summary>
        float AlongX(Vector3 P, Vector3 q)
        {
            if (!PivotOf(faceSide, out Vector3 O)) return Vector3.Dot(q - P, faceRight);
            Vector3 a = P - O, b = q - O;
            a.y = b.y = 0f;
            return Vector3.SignedAngle(a, b, Vector3.up) * Mathf.Deg2Rad * a.magnitude;
        }

        /// <summary>A gun's own point of a shape, world: the aim point c (ship frame) moved x along the side's frame and y up —
        /// along the ship's axis, or with the honest fan along the arc round its pivot.</summary>
        Vector3 ShapePoint(Broadside side, Vector3 c, in SideFrame f, float x, float y, float sea)
        {
            if (!PivotOf(side, out _)) return World(c + f.along * x + Vector3.up * y, sea);
            Vector3 P = World(c + Vector3.up * y, sea);
            Face(side, P);
            float sgn = Vector3.Dot(Heading() * f.along, faceRight) >= 0f ? 1f : -1f;
            return Bend(P, x * sgn);
        }

        /// <summary>Flat, abeam: from the ship's long axis out toward the side the point is on.</summary>
        Vector3 Beam(Vector3 p)
        {
            Vector3 r = Heading() * Vector3.right;
            return Vector3.Dot(p - transform.position, r) >= 0f ? r : -r;
        }

        /// <summary>Unit direction on a circle in the marks' plane (<see cref="Face"/>): 0 = up, clockwise as seen from the ship.</summary>
        Vector3 ClockDir(float t)
        {
            float a = t * Mathf.PI * 2f;
            return Vector3.up * Mathf.Cos(a) + faceRight * Mathf.Sin(a);
        }

        /// <summary>A ring in the marks' plane (<see cref="Face"/>) of world radius <paramref name="radius"/>: yellow over <paramref name="fill"/> of it, grey the rest.</summary>
        void ProgressRing(Vector3 p, float radius, float fill)
        {
            const int N = 48;
            radius = AtLeastPixels(p, radius);
            int cut = Mathf.RoundToInt(Mathf.Clamp01(fill) * N);
            Arc(p, radius, 0, cut, N, RingPixels, LoadedColor);
            Arc(p, radius, cut, N, N, RingPixels, LockColor);
        }

        /// <summary>The ring's steps <paramref name="from"/> .. <paramref name="to"/> of <paramref name="n"/>, from the top clockwise.</summary>
        void Arc(Vector3 p, float radius, int from, int to, int n, float pixels, Color color)
        {
            if (to <= from) return;
            line.Clear();
            for (int j = from; j <= to; j++) line.Add(p + ClockDir(j / (float)n) * radius);
            Ribbon(line, false, pixels, color);
        }

        /// <summary>
        /// A zone (<see cref="ZoneBox"/>) in the marks' plane: the box where the shots go padded by <paramref name="r"/> — the
        /// spread at full convergence — all round, drawn as a capsule over it (the longer axis ends in full half-circles of
        /// half the shorter side; as wide as tall — a circle), always whole (ZoneBox keeps it inside the fan). Filled faint
        /// (the cursor) or a thin grey outline (a lock); a lone point — nothing (its ring / clock shows it).
        /// </summary>
        void ZoneOutline(Broadside side, in Box b, float r, bool filled)
        {
            if (b.x1 - b.x0 < MinSize && b.y1 - b.y0 < MinSize) return;
            Face(side, b.P);
            float x0 = b.x0 - r, x1 = b.x1 + r, y0 = b.y0 - r, y1 = b.y1 + r;
            float w = x1 - x0, ht = y1 - y0, R = 0.5f * Mathf.Min(w, ht);
            Vector2 A, B;
            if (w >= ht) { float y = 0.5f * (y0 + y1); A = new Vector2(x0 + R, y); B = new Vector2(x1 - R, y); }
            else { float x = 0.5f * (x0 + x1); A = new Vector2(x, y0 + R); B = new Vector2(x, y1 - R); }
            float a0 = (B - A).sqrMagnitude > 1e-8f ? Mathf.Atan2(B.y - A.y, B.x - A.x) : 0f;
            line.Clear();
            const int Half = 24;
            for (int e = 0; e < 2; e++)   // the end round B (from −90° to +90° off the spine), then round A
            {
                Vector2 c = e == 0 ? B : A;
                float start = a0 - 0.5f * Mathf.PI + e * Mathf.PI;
                for (int j = 0; j <= Half; j++)
                {
                    float a = start + Mathf.PI * j / Half;
                    Vector2 q = c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * R;
                    line.Add(Bend(b.P, q.x) + Vector3.up * q.y);
                }
            }
            if (!filled) { Ribbon(line, true, ShapePixels, ZoneLineColor); return; }
            Vector3 mid = Vector3.zero;
            for (int i = 0; i < line.Count; i++) mid += line[i];
            mid /= line.Count;
            int c0 = verts.Count;
            verts.Add(mid); colors.Add(ZoneFillColor);
            for (int i = 0; i < line.Count; i++) { verts.Add(line[i]); colors.Add(ZoneFillColor); }
            for (int i = 0; i < line.Count; i++) { tris.Add(c0); tris.Add(c0 + 1 + i); tris.Add(c0 + 1 + (i + 1) % line.Count); }
        }

        const float GhostDash = 5f, GhostGap = 4f;   // the set shape's dashed outline, px
        const float GhostMinPixels = 7f;           // the set shape never drawn smaller than this radius / half-size on screen, px
        const int GhostFewDashes = 6;              // a small one: this many dashes round it, as long as the gaps
        static readonly Color GhostColor = new Color(0.72f, 0.74f, 0.77f, 0.5f);

        /// <summary>
        /// The minimum shown (user 2026-12-14): when the drawn zone — where the shots really go, widened by the guns' ±6°
        /// and the ripple shift — is not the shape the player set, the set shape (W both ways, H up from the point, padded by
        /// the same spread) is drawn inside as a thin dashed "ghost", as the struck-through set height under the ceiling.
        /// At its real size but never under <see cref="GhostMinPixels"/> px from its middle each way (a point: a small dashed
        /// circle, 6 dashes round). The same within ~1.5 px — nothing. Also while dragging (the outline stops at the minimum).
        /// </summary>
        void SetShape(Broadside side, in Lock l, in Box b, float r)
        {
            float px = pixelSize * Vector3.Distance(cam.transform.position, b.P);
            float tol = Mathf.Max(1.5f * px, 0.1f);
            float gx0 = -l.shape.x, gx1 = l.shape.x, gy0 = 0f, gy1 = l.shape.y;
            if (Mathf.Abs(b.x0 - gx0) < tol && Mathf.Abs(b.x1 - gx1) < tol && Mathf.Abs(b.y0 - gy0) < tol && Mathf.Abs(b.y1 - gy1) < tol) return;
            Face(side, b.P);
            // At its real size, but never under GhostMinPixels each way from its middle (a point: a small dashed circle)
            // Per axis: where the set size is the real one, exactly the outline's (same box, same padding); only an axis that
            // differs gets the on-screen minimum (user 2026-12-14: a zone of the least height had a taller ghost)
            bool sameX = Mathf.Abs(b.x0 - gx0) < tol && Mathf.Abs(b.x1 - gx1) < tol, sameY = Mathf.Abs(b.y0 - gy0) < tol && Mathf.Abs(b.y1 - gy1) < tol;
            float x0 = (sameX ? b.x0 : gx0) - r, x1 = (sameX ? b.x1 : gx1) + r, y0 = (sameY ? b.y0 : gy0) - r, y1 = (sameY ? b.y1 : gy1) + r;
            float m = GhostMinPixels * px;
            if (!sameX && x1 - x0 < 2f * m) { float c = 0.5f * (x0 + x1); x0 = c - m; x1 = c + m; }
            if (!sameY && y1 - y0 < 2f * m) { float c = 0.5f * (y0 + y1); y0 = c - m; y1 = c + m; }
            Capsule(b.P, x0, x1, y0, y1);
            Dashed(line, px, GhostColor);
        }

        /// <summary>The closed capsule over a box in the marks' plane (see <see cref="ZoneOutline"/>) into <see cref="line"/>.</summary>
        void Capsule(Vector3 P, float x0, float x1, float y0, float y1)
        {
            float w = x1 - x0, ht = y1 - y0, R = 0.5f * Mathf.Min(w, ht);
            Vector2 A, B;
            if (w >= ht) { float y = 0.5f * (y0 + y1); A = new Vector2(x0 + R, y); B = new Vector2(x1 - R, y); }
            else { float x = 0.5f * (x0 + x1); A = new Vector2(x, y0 + R); B = new Vector2(x, y1 - R); }
            float a0 = (B - A).sqrMagnitude > 1e-8f ? Mathf.Atan2(B.y - A.y, B.x - A.x) : 0f;
            line.Clear();
            const int Half = 24;
            for (int e = 0; e < 2; e++)
            {
                Vector2 c = e == 0 ? B : A;
                float start = a0 - 0.5f * Mathf.PI + e * Mathf.PI;
                for (int j = 0; j <= Half; j++)
                {
                    float a = start + Mathf.PI * j / Half;
                    Vector2 q = c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * R;
                    line.Add(Bend(P, q.x) + Vector3.up * q.y);
                }
            }
        }

        readonly List<Vector3> dashPts = new List<Vector3>(256);

        /// <summary>A closed loop as dashes of <see cref="GhostDash"/> px with <see cref="GhostGap"/> px gaps (at the loop's distance: <paramref name="px"/> m a pixel).</summary>
        void Dashed(List<Vector3> loop, float px, Color color)
        {
            dashPts.Clear();
            dashPts.AddRange(loop);
            int n = dashPts.Count;
            float dash = GhostDash * px, gap = GhostGap * px, phase = 0f;   // phase: metres into the current dash + gap
            float perimeter = 0f;
            for (int i = 0; i < n; i++) perimeter += Vector3.Distance(dashPts[i], dashPts[(i + 1) % n]);
            if (perimeter < GhostFewDashes * (dash + gap)) dash = gap = perimeter / (2f * GhostFewDashes);   // small: 6 dashes round
            for (int i = 0; i < n; i++)
            {
                Vector3 a = dashPts[i], b = dashPts[(i + 1) % n];
                float len = Vector3.Distance(a, b), t = 0f;
                while (t < len)
                {
                    bool on = phase < dash;
                    float left = on ? dash - phase : dash + gap - phase;
                    float step = Mathf.Min(left, len - t);
                    if (on) Segment(Vector3.Lerp(a, b, t / len), Vector3.Lerp(a, b, (t + step) / len), ShapePixels, color);
                    t += step;
                    phase += step;
                    if (phase >= dash + gap - 1e-5f) phase = 0f;
                }
            }
        }

        /// <summary>Where a fan edge ray (flat) crosses the plane through P with normal n: x along faceRight off P (NaN — never).</summary>
        float EdgeX(Vector3 from, Vector3 dir, Vector3 P, Vector3 n)
        {
            from.y = P.y;
            float den = Vector3.Dot(dir, n);
            if (Mathf.Abs(den) < 1e-4f) return float.NaN;
            float t = Vector3.Dot(P - from, n) / den;
            return t <= 0f ? float.NaN : Vector3.Dot(from + dir * t - P, faceRight);
        }

        // The ring of the side's guns (user 2026-12-14, for the cursor's mark and the lock's ring alike)
        const float GunRingPixels = 4f;            // thick: a small yellow piece on the grey must show
        const float SelectedSectorOffsetPixels = 5f;
        const float SelectedSectorWidthPixels = 6f;
        const float SectorGapDeg = 3f;             // between two sectors
        const float SpikeHeight = 20f, SpikeBasePixels = 2.4f;   // the spike over the mark: m up, px at its foot
        static readonly Color RingEmpty = new Color(0.5f, 0.52f, 0.56f, 0.8f);
        static readonly Color RingWreck = new Color(0.92f, 0.2f, 0.14f, 0.9f);
        static readonly Color RingDrown = new Color(0.25f, 0.55f, 1f, 0.9f);
        static readonly Color SpikeColor = new Color(0.62f, 0.64f, 0.67f, 0.75f);


        // Each gun's sector on the ring, kept per side, and the side's count of sectors
        readonly int[][] ringK = new int[2][];
        readonly int[] ringS = new int[2];

        /// <summary>
        /// The guns' sectors (user 2026-12-14): the guns go round the ring clockwise — the upper decks' over its top stern →
        /// bow, the lower decks' under it bow → stern (one deck: its guns by turns over and under, both still stern → bow).
        /// One gun a sector up to <see cref="MaxSectors"/>; more, they go in equal groups of g (the fewest that make no more
        /// sectors), the rest of the division a sector of its own at the top centre. All sectors equally wide, the first one
        /// centred at 12 o'clock.
        /// </summary>
        void RingLayout(Broadside side)
        {
            int s = (int)side, n = cannons.cannons.Length;
            if (ringK[s] != null && ringK[s].Length == n) return;
            ringK[s] = new int[n];
            var guns = new List<int>();
            float yMin = float.MaxValue, yMax = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                ringK[s][i] = -1;
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null) continue;
                guns.Add(i);
                float y = transform.InverseTransformPoint(c.pivot.position).y;
                yMin = Mathf.Min(yMin, y); yMax = Mathf.Max(yMax, y);
            }
            ringS[s] = 0;
            int N = guns.Count;
            if (N == 0) return;
            guns.Sort((a, b) => transform.InverseTransformPoint(cannons.cannons[a].pivot.position).z
                                 .CompareTo(transform.InverseTransformPoint(cannons.cannons[b].pivot.position).z));
            bool oneDeck = yMax - yMin < 0.5f;
            var upper = new List<int>();
            var lower = new List<int>();
            for (int r = 0; r < N; r++)
            {
                int i = guns[r];
                bool up = oneDeck ? r % 2 == 0 : transform.InverseTransformPoint(cannons.cannons[i].pivot.position).y >= 0.5f * (yMin + yMax);
                (up ? upper : lower).Add(i);
            }
            lower.Reverse();   // clockwise: under the ring bow → stern
            var seq = new List<int>(upper);
            seq.AddRange(lower);
            int g = (N + MaxSectors - 1) / MaxSectors, rest = N % g, full = N / g;
            int S = full + (rest > 0 ? 1 : 0);
            ringS[s] = S;
            // The first sector (the rest, or else a full one) round the upper run's middle, the others on clockwise
            int first = rest > 0 ? rest : g;
            int start = ((upper.Count - first) / 2 % N + N) % N;
            for (int q = 0, k = 0, inK = 0; q < N; q++)
            {
                ringK[s][seq[(start + q) % N]] = k;
                if (++inK >= (k == 0 ? first : g)) { k++; inK = 0; }
            }
        }

        const int MaxSectors = 24;   // the ring's sectors at most (user 2026-12-14)
        readonly float[] secLoad = new float[MaxSectors];
        readonly int[] secGuns = new int[MaxSectors], secWreck = new int[MaxSectors], secDrown = new int[MaxSectors];
        readonly bool[] secChosen = new bool[MaxSectors];

        /// <summary>
        /// The ring of the side's guns (user 2026-12-14): round the mark, sectors standing roughly where the guns are
        /// (<see cref="RingLayout"/>) — the bow end on the side the bow is on screen. Each sector yellow over the share of its
        /// guns loaded, grey the rest (reloading); all wrecked — red, ports under water — blue. The whole sector
        /// containing the picked gun moves outward, including its reloading portion.
        /// </summary>
        void GunRing(Vector3 p, float radius, Broadside side)
        {
            if (side == Broadside.Other) return;
            RingLayout(side);
            int s = (int)side, S = ringS[s];
            if (S == 0) return;
            System.Array.Clear(secLoad, 0, secLoad.Length); System.Array.Clear(secGuns, 0, secGuns.Length);
            System.Array.Clear(secWreck, 0, secWreck.Length); System.Array.Clear(secDrown, 0, secDrown.Length);
            System.Array.Clear(secChosen, 0, secChosen.Length);
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                int k = ringK[s][i];
                if (k < 0) continue;
                secGuns[k]++;
                if (cannons.IsDestroyed(i)) { secWreck[k]++; continue; }
                if (cannons.IsDrowned(i)) { secDrown[k]++; continue; }
                if (cannons.GunLoad(i) >= 1f) secLoad[k] += 1f;
                if (i == singleGun && side == singleSide) secChosen[k] = true;
            }
            // Laid out with the bow at 3 o'clock; the bow on screen's left: mirrored
            bool bowRight = Vector3.Dot(transform.forward, cam.transform.right) >= 0f;
            float selectedOffset = SelectedSectorOffsetPixels * pixelSize * Vector3.Distance(cam.transform.position, p);
            float g = SectorGapDeg / 360f;
            for (int k = 0; k < S; k++)
            {
                if (secGuns[k] == 0) continue;
                float t0 = (k - 0.5f) / S, t1 = (k + 0.5f) / S;
                if (!bowRight) { float t = -t1; t1 = -t0; t0 = t; }
                t0 += g; t1 -= g;
                int live = secGuns[k] - secWreck[k] - secDrown[k];
                Color back = live > 0 ? RingEmpty : secWreck[k] >= secDrown[k] ? RingWreck : RingDrown;
                float share = live > 0 ? secLoad[k] / secGuns[k] : 0f;
                float tm = t0 + (t1 - t0) * share;
                bool selected = secChosen[k];
                float sectorRadius = selected ? radius + selectedOffset : radius;
                float width = selected ? SelectedSectorWidthPixels : GunRingPixels;
                RingArc(p, sectorRadius, t0, tm, LoadedColor, width);
                RingArc(p, sectorRadius, tm, t1, back, width);
            }
        }

        // ------------------------------------------------------------------ the picked gun's flight and the lead spike

        readonly List<Vector3> arcPts = new List<Vector3>();
        readonly List<Vector3> arcLocal = new List<Vector3>();   // the flight as last worked out, the ship's flat frame
        const float ArcPace = 20f, ArcMove = 0.2f;
        int arcKey;
        Vector3 arcAim;
        float arcAt = float.NegativeInfinity;
        const float ArcPixels = 1.1f;

        /// <summary>The picked gun's flight to the water at its actual limited lay and current muzzle velocity.</summary>
        void SingleArc()
        {
            var c = cannons.cannons[singleGun];
            var ammo = cannons.LoadedAmmo(c.side);
            // #250: the flight is worked out again when the crosshair moved (ArcMove m in the ship's frame), the gun, its
            // shot or the drift's setting changed, and ArcPace times a second anyway — not every frame (0.15 ms); kept in
            // the ship's flat frame (her place and heading, not her roll: a roll would swing the far end), so the line
            // rides and turns with her in between
            Vector3 origin = transform.position;
            Quaternion heading = Heading(), toShip = Quaternion.Inverse(heading);
            Vector3 local = toShip * (singlePoint - origin);
            float now = Time.unscaledTime;
            int key = System.HashCode.Combine(singleGun, cannons.LoadedAmmoIndex(c.side), AimAssist.Drift, sElev[singleGun]);
            if (key != arcKey || (local - arcAim).sqrMagnitude > ArcMove * ArcMove || now - arcAt >= 1f / ArcPace || now < arcAt)
            {
                arcKey = key; arcAim = local; arcAt = now;
                cannons.LaySingleFor(c, ammo, singlePoint, out float e, out float yaw, sElev[singleGun]);
                arcPts.Clear();
                cannons.Predict(c, ammo, e, 0f, yaw, out _, out float tEnd, arcPts, 0.05f, singleShot: true);
                // Without the drift (#154): each point less the ship's way carried over its time (sampled every 0.05 s, the last at the end)
                if (!AimAssist.Drift)
                    for (int j = 1; j < arcPts.Count; j++)
                        arcPts[j] -= RippleShift(arcPts[j], j == arcPts.Count - 1 ? tEnd : j * 0.05f);
                arcLocal.Clear();
                for (int j = 0; j < arcPts.Count; j++) arcLocal.Add(toShip * (arcPts[j] - origin));
            }
            else
            {
                arcPts.Clear();
                for (int j = 0; j < arcLocal.Count; j++) arcPts.Add(origin + heading * arcLocal[j]);
            }
            if (arcPts.Count > 1) Ribbon(arcPts, false, ArcPixels, WithAlpha(CandidateColor, 0.6f));
        }

        // The lead (user 2026-12-14): where the enemy in focus will be when a ball fired now gets to it
        const float LeadHeight = 50f, LeadBasePixels = 2.6f;
        static readonly Color LeadColor = new Color(0.95f, 0.18f, 0.12f, 0.9f);   // user 2026-12-14: the pale one looked pink
        bool hasLead, hasFocus;
        Vector3 focusPoint;
        Vector3 leadPoint;
        float leadRange, leadAt = float.NegativeInfinity;
        Vector3 leadOffset;   // the lead point from the enemy's centre, worked out LeadRate a second

        void LeadSpike(float sea)
        {
            hasLead = hasFocus = false;
            var selector = aiming != null ? aiming.GetComponent<TargetSelector>() : null;
            var enemy = selector != null ? selector.Current : null;
            if (enemy == null) return;
            Vector3 e = enemy.transform.position;
            e.y = sea;
            hasFocus = true;
            focusPoint = e;
            var mode = AimAssist.EnemyMark;   // #154: off, on her centre, or with the lead
            if (mode == AimAssist.EnemyMarkMode.Off) return;
            float now = Time.unscaledTime;
            if (mode == AimAssist.EnemyMarkMode.Centre) { leadOffset = Vector3.zero; leadAt = float.NegativeInfinity; }
            else if (now - leadAt > 0.1f)
            {
                leadAt = now;
                if (!LeadOf(enemy, e, sea, out leadOffset)) { leadOffset = new Vector3(float.NaN, 0f, 0f); return; }
            }
            if (float.IsNaN(leadOffset.x)) return;
            leadPoint = e + leadOffset;
            leadRange = Flat(leadPoint - transform.position);
            hasLead = true;
            const int N = 8;
            for (int j = 0; j < N; j++)
            {
                float a = j / (float)N, b = (j + 1) / (float)N;
                Segment(leadPoint + Vector3.up * (a * LeadHeight), leadPoint + Vector3.up * (b * LeadHeight),
                        Mathf.Lerp(LeadBasePixels, 0.3f, (a + b) * 0.5f), LeadColor);
            }
        }

        /// <summary>The enemy's move over a ball's flight to it from the side facing it (its middle gun laid there; twice,
        /// the second time to where it will be). False past the side's reach.</summary>
        bool LeadOf(ShipTeam enemy, Vector3 e, float sea, out Vector3 offset)
        {
            offset = Vector3.zero;
            var side = Facing(e);
            if (side == Broadside.Other) return false;
            var rb = enemy.GetComponent<Rigidbody>() ?? enemy.GetComponentInParent<Rigidbody>();
            Vector3 v = rb != null ? rb.linearVelocity : Vector3.zero;
            v.y = 0f;
            var ammo = cannons.LoadedAmmo(side);
            Cannon mid = null;
            float best = float.MaxValue;
            foreach (var c in cannons.cannons)
            {
                if (c.side != side || c.pivot == null) continue;
                Vector3 to = e - c.MuzzlePosition;
                to.y = 0f;
                float yaw = Mathf.Abs(Vector3.SignedAngle(cannons.FireLine(c), to, Vector3.up));
                if (yaw < best) { best = yaw; mid = c; }
            }
            if (mid == null) return false;
            Vector3 p = e;
            for (int k = 0; k < 2; k++)
            {
                if (Flat(p - mid.MuzzlePosition) > cannons.Reach(ammo)) return false;
                cannons.LayFor(mid, ammo, p, out float el, out float yaw);
                Vector3 to = p - mid.MuzzlePosition;
                to.y = 0f;
                cannons.Predict(mid, ammo, el, 0f, yaw, out _, out float t, null, 0.08f, Vector3.Dot(p - mid.MuzzlePosition, cannons.FireLine(mid, yaw)));
                p = e + v * t;
            }
            offset = p - e;
            return true;
        }

        const int BigSize = 18, ArrowSize = 30;   // px: the lead's range and the arrow (user 2026-12-14: 12 too small)

        void Big(Rect r, GUIContent text, Color color, TextAnchor anchor = TextAnchor.UpperLeft, int size = BigSize, float turn = 0f) =>
            labels.Text(r, text.text, color, anchor, size, true, null, turn);

        void FocusLabel()
        {
            Vector3 a = cam.WorldToScreenPoint(hasLead ? leadPoint : focusPoint), b = cam.WorldToScreenPoint((hasLead ? leadPoint : focusPoint) + Vector3.up * LeadHeight);
            const float Edge = 36f;
            bool seen = a.z > 0f && b.z > 0f && Mathf.Max(a.x, b.x) > 0f && Mathf.Min(a.x, b.x) < Screen.width &&
                        Mathf.Max(a.y, b.y) > 0f && Mathf.Min(a.y, b.y) < Screen.height;
            if (seen && hasLead)
            {
                // If the spike misses the central 80% of the screen, use its nearest visible end.
                float visibleBottom = Mathf.Max(Mathf.Min(a.y, b.y), 0f);
                float visibleTop = Mathf.Min(Mathf.Max(a.y, b.y), Screen.height);
                float edgeBand = Screen.height * 0.1f;
                float lo = Mathf.Clamp(edgeBand, visibleBottom, visibleTop);
                float hi = Mathf.Clamp(Screen.height - edgeBand, visibleBottom, visibleTop);
                float y = Mathf.Clamp(Mathf.Lerp(a.y, b.y, 0.6f), lo, hi);
                float t = Mathf.Abs(b.y - a.y) > 1f ? (y - a.y) / (b.y - a.y) : 0f;
                float x = Mathf.Lerp(a.x, b.x, t);
                if (Arcade && !AimAssist.Labels) return;   // #321: the ranges off with the other labels
                Big(new Rect(x + 8f, Screen.height - y - 13f, 160f, 26f), HudText.Num("", leadRange, " м"), LeadColor);
                return;
            }
            if (seen || !AimAssist.Arrow) return;
            // Off the screen: from the screen's centre toward it (behind the camera: mirrored), on the edge
            Vector3 f = cam.WorldToScreenPoint(focusPoint);
            Vector2 c = new Vector2(Screen.width, Screen.height) * 0.5f, d = new Vector2(f.x, f.y) - c;
            if (f.z < 0f) d = -d;
            if (d.sqrMagnitude < 1f) d = Vector2.down;
            float k = Mathf.Min((c.x - Edge) / Mathf.Max(Mathf.Abs(d.x), 1e-3f), (c.y - Edge) / Mathf.Max(Mathf.Abs(d.y), 1e-3f));
            Vector2 at = c + d * k;
            Vector2 gui = new Vector2(at.x, Screen.height - at.y);
            float angle = Mathf.Atan2(-d.y, d.x) * Mathf.Rad2Deg;
            Big(new Rect(gui.x - 20f, gui.y - 18f, 40f, 36f), HudText.Of("►"), LeadColor, TextAnchor.MiddleCenter, ArrowSize, angle);   // turned about its middle
            Vector2 lab = gui - new Vector2(d.x, -d.y).normalized * 48f;
            Big(new Rect(lab.x - 70f, lab.y - 13f, 140f, 26f), HudText.Num("", Flat(focusPoint - transform.position), " м"), LeadColor, TextAnchor.MiddleCenter);
        }

        static readonly Color WidthMarkColor = new Color(0.95f, 0.95f, 0.97f, 0.95f);

        void RingArc(Vector3 p, float radius, float t0, float t1, Color color, float width = GunRingPixels)
        {
            if (t1 - t0 < 1e-4f) return;
            int n = Mathf.Max(2, Mathf.CeilToInt((t1 - t0) * 64f));
            line.Clear();
            for (int j = 0; j <= n; j++) line.Add(p + ClockDir(Mathf.Lerp(t0, t1, j / (float)n)) * radius);
            Ribbon(line, false, width, color);
        }

        /// <summary>A thin cross in the marks' plane inside the ring (user 2026-12-14: the crosshair, see-through).</summary>
        void MarkCross(Vector3 p, float radius)
        {
            float a = 0.7f * radius;
            Segment(p - faceRight * a, p + faceRight * a, CrossLinePixels, WithAlpha(CandidateColor, 0.7f));
            Segment(p - Vector3.up * a, p + Vector3.up * a, CrossLinePixels, WithAlpha(CandidateColor, 0.7f));
        }

        /// <summary>A sharp grey spike up from the ring's top, <see cref="SpikeHeight"/> m (user 2026-12-14: something of the
        /// aim shows over a ship in front; ships still hide what they cover).</summary>
        void Spike(Vector3 p, float radius)
        {
            Vector3 foot = p + Vector3.up * radius;
            const int N = 6;
            for (int j = 0; j < N; j++)
            {
                float a = j / (float)N, b = (j + 1) / (float)N;
                Segment(foot + Vector3.up * (a * SpikeHeight), foot + Vector3.up * (b * SpikeHeight),
                        Mathf.Lerp(SpikeBasePixels, 0.3f, (a + b) * 0.5f), SpikeColor);
            }
        }


        /// <summary>A filled clock in the marks' plane (<see cref="Face"/>): a yellow sector over <paramref name="fill"/> from the top, grey the rest.</summary>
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

        /// <summary>#293: the labels, every frame after the camera; what is not written this frame hides.</summary>
        void TickLabels()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("HUD.GunLaying");
            if (Looks.Off || cam == null) { labels?.Hide(); return; }
            labels ??= new SailingGame.UI.Toolkit.HudLabels(SailingGame.UI.Toolkit.HudLayer.Aim, "Gun laying labels");
            if (!labels.Ready) return;
            labels.Begin();
            try { DrawLabels(); }
            finally { labels.End(); }
        }

        void DrawLabels()
        {
            float sea = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
            // Beside each locked ring: how converged its side is (M5.6) and its reload (user 2026-12-14: by the ring, not the cross)
            for (int s = 0; s < 2; s++)
            {
                if (!locks[s].set || !Shown(s)) continue;
                Vector3 p = lockMark[s];   // the zone's centre, as drawn
                Vector3 sp = cam.WorldToScreenPoint(p);
                if (sp.z <= 0f) continue;
                var side = (Broadside)s;
                float rPx = Mathf.Max(MinMarkPixels, SpreadRadius(side, Flat(p - transform.position)) / (pixelSize * sp.z));
                if (Arcade) WidthMark(sp.x, Screen.height - sp.y + rPx + WidthMarkGap);
                float reload = cannons.ReloadRemaining(side);
                string wont = cannons.FirableCount(side) == 0 ? cannons.WontFireReason(side) : null;
                // Left of the ring: the convergence and reload, right-aligned.
                var info = new Color(0.9f, 0.92f, 0.95f, 0.95f);
                float lx = sp.x - rPx - 308f, cy = Screen.height - sp.y;
                Shadowed(new Rect(lx, cy - 18f, 300f, 18f), HudText.Num("aim ", cannons.Convergence(side) * 100f, "%"), info, TextAnchor.MiddleRight);
                var under = wont != null ? HudText.Of(wont) : reload > 0f ? HudText.Num("", Mathf.CeilToInt(reload), " s") : null;
                if (under != null) Shadowed(new Rect(lx, cy, 300f, 18f), under, info, TextAnchor.MiddleRight);
            }
            // The lead's range over everything (the spike itself hides behind ships): beside the spike, on its part in view
            // (user 2026-12-14); the enemy in focus off the screen — an arrow at the edge toward it, with its range
            if (hasFocus) FocusLabel();
            if (!hasCandidate || dragShown) return;
            Vector3 shown = candidate;
            shown.y = sea + shownHeight;
            Vector3 a = cam.WorldToScreenPoint(shown);
            if (a.z <= 0f) return;
            // Right of the ring, clear of it (user 2026-12-14: the height and the range lay over the mark)
            float ringPx = Mathf.Max(MinMarkPixels, SpreadRadius(candSide, Flat(shown - transform.position)) / (pixelSize * a.z));
            var at = new Rect(a.x + ringPx + 8f, Screen.height - a.y - 17f, 300f, 20f);   // right of the ring; the range under it
            if (outOfReach) Shadowed(at, HudText.Of("поза дальністю"), CeilingColor);
            else if (Mathf.Abs(WantedHeight - shownHeight) > 0.05f)
            {
                // Over the ceiling or under the floor: the set height struck through in red, then the height the guns reach ("16 12 м")
                var set = HudText.Num("", setHeight);
                float sw = labels.Width(set.text, LabelSize);
                Shadowed(at, set, CeilingColor);
                var strike = new Rect(at.x + 2f, at.y + at.height * 0.5f - 1f, sw - 4f, 2f);
                labels.Box(new Rect(strike.x + 1f, strike.y + 1f, strike.width, strike.height), new Color(0f, 0f, 0f, 0.7f));
                labels.Box(strike, CeilingColor);
                Shadowed(new Rect(at.x + sw, at.y, at.width, at.height), HudText.Num(" ", shownHeight, " м"), Color.white);
            }
            else if (AimAssist.Labels) Shadowed(at, HudText.Num("", shownHeight, " м"), Color.white);
            // The range by the crosshair's mark, under its height (user 2026-12-14: at the arc's end it went unseen)
            if (!outOfReach && AimAssist.Labels)
                Shadowed(new Rect(at.x, at.y + 15f, 300f, 20f), HudText.Num("", hasRangeTip ? rangeShown : Flat(candidate - transform.position), " м"), CrossLabelColor);
            // The deck view's range scale: the point's range by its mark, the ticks' ranges where they don't crowd it or each other
            if (scaleLabels.Count > 0)
            {
                const float Gap = 13f;   // px between two labels' lines
                float markY = float.NaN, lastY = float.NaN;
                foreach (var l in scaleLabels)
                {
                    if (l.w >= 0f) continue;
                    Vector3 m = cam.WorldToScreenPoint(new Vector3(l.x, l.y, l.z));
                    if (m.z <= 0f) continue;
                    markY = Screen.height - m.y;
                    Shadowed(new Rect(m.x - 304f, markY - 9f, 300f, 20f), HudText.Num("", -l.w, " м"), CrossLabelColor, TextAnchor.UpperRight);
                }
                foreach (var l in scaleLabels)
                {
                    if (l.w < 0f) continue;
                    Vector3 m = cam.WorldToScreenPoint(new Vector3(l.x, l.y, l.z));
                    float gy = Screen.height - m.y;
                    if (m.z <= 0f || Mathf.Abs(gy - markY) < Gap || Mathf.Abs(gy - lastY) < Gap) continue;
                    Shadowed(new Rect(m.x - 303f, gy - 9f, 300f, 20f), HudText.Num("", l.w), ScaleLabelColor, TextAnchor.UpperRight);
                    lastY = gy;
                }
            }
        }

        void Shadowed(Rect r, GUIContent text, Color color, TextAnchor anchor = TextAnchor.UpperLeft) =>
            labels.Text(r, text.text, color, anchor, LabelSize);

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
