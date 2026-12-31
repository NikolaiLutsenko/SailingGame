using System;
using System.Collections.Generic;
using SailingGame.Ocean;
using SailingGame.Core;
using SailingGame.Ship;
using UnityEngine;
using Random = UnityEngine.Random;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.Combat
{
    /// <summary>Which side of the ship a gun points to.</summary>
    public enum Broadside { Port = 0, Starboard = 1, Other = 2 }

    /// <summary>One gun of a ship, set up by the rig builder from the model (works for any ship).</summary>
    [Serializable]
    public class Cannon
    {
        public string name;
        [Tooltip("At the breech, on the bore axis; local +Z points out of the muzzle, local +Y up")]
        public Transform pivot;
        [Tooltip("Barrel + carriage (child of the pivot): this is what recoils")]
        public Transform gun;
        [Tooltip("Breech to muzzle along the bore, m")]
        public float length;
        [Tooltip("Outer radius of the barrel at the muzzle, m")]
        public float muzzleRadius;
        public Broadside side;

        public Vector3 MuzzlePosition => pivot.TransformPoint(0f, 0f, length);
        public Vector3 Direction => pivot.forward;
    }

    /// <summary>
    /// The ship's guns: broadsides per side, reload, the ripple of a broadside (guns go off one after another,
    /// not all at once), recoil and run-out. Each shot launches a ball (<see cref="CannonballSystem"/>);
    /// other effects (smoke, flash) listen to <see cref="Fired"/>. Input lives elsewhere (player / AI) and calls <see cref="Fire"/>.
    /// </summary>
    public class ShipCannons : MonoBehaviour
    {
        public Cannon[] cannons = Array.Empty<Cannon>();
        [Tooltip("Seconds to reload a broadside after its last gun fired")]
        public float reloadTime = 12.5f;   // 2026-12-13 (the user: reload 25% slower): 10 -> 12.5 (MECHANICS.md M5.1)
        /// <summary><see cref="reloadTime"/> with the reload's knob (#117): what everyone reckons with.</summary>
        public float ReloadTime => reloadTime / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Reload);

        [Header("Broadside ripple")]
        [Tooltip("Average time between one gun and the next, s")]
        public float rippleInterval = 0.04f;
        [Tooltip("Random +- on each interval, s")]
        public float rippleJitter = 0.015f;
        [Tooltip("Chance that a gun hangs fire (the charge catches late)")]
        [Range(0f, 1f)] public float hangFireChance = 0.07f;
        [Tooltip("Extra delay of a gun that hangs fire, s")]
        public Vector2 hangFireDelay = new Vector2(0.08f, 0.22f);

        [Header("Recoil")]
        [Tooltip("How far the gun runs back, m (stopped by the breeching rope); more for a long gun: see RunIn")]
        public float recoilDistance = 1.1f;
        [Tooltip("Seconds of the run back")]
        public float recoilTime = 0.16f;
        [Tooltip("Seconds the breeching rope takes to still the gun after its run back")]
        public float restTime = 0.7f;
        [Tooltip("Seconds to run the gun out again: the last of its reload")]
        public float runOutTime = 2.6f;
        [Tooltip("The muzzle jumps up this many degrees at the shot")]
        public float muzzleJump = 2.5f;

        [Header("Shot")]
        [Tooltip("Round shot, chain shot, grapeshot (keys 1 / 2 / 3 for the player). Speed, spread and range come from these")]
        public AmmoType[] ammoTypes = new AmmoType[3];
        [Tooltip("Barrel elevation above the deck, degrees (until aiming sets it per side)")]
        public float elevation = 0.75f;
        [Tooltip("Elevation is held against the horizon (the crew compensates the roll), so aiming can show where balls go. " +
                 "Off = the barrel's angle to the deck, the roll throws the shots up or down")]
        public bool holdElevationToHorizon = true;
        [Tooltip("How far the barrels can be lowered / raised, degrees (each shot type may raise them less)")]
        public Vector2 elevationLimits = new Vector2(-3f, 15f);
        /// <summary>M5.9 (the honest fan, accepted 2026-12-14, v49): each gun can be turned this many degrees left / right
        /// toward the target — real broadside guns trained some 10–20° either way, limited by the port. Was the field
        /// traverseLimit, 6°. A gun that can't bear on the side's aim point (past its traverse) holds its fire and stays
        /// loaded.</summary>
        public const float HonestTraverse = 12f;
        /// <summary>The traverse in force.</summary>
        public float TraverseLimit => HonestTraverse;
        public const float BearSlack = 0.5f;   // °: a gun bears up to TraverseLimit + this

        /// <summary>The gun can turn onto the point (its bearing within ±TraverseLimit, + a hair): M5.9.</summary>
        public bool Bears(Cannon c, Vector3 point, float slack = BearSlack) => Bears(c.MuzzlePosition, FireLine(c), point, slack);

        bool Bears(Vector3 muzzle, Vector3 fireLine, Vector3 point, float slack)
        {
            Vector3 to = point - muzzle;
            to.y = 0f;
            return to.sqrMagnitude > 1e-4f && Mathf.Abs(Vector3.SignedAngle(fireLine, to, Vector3.up)) <= TraverseLimit + slack;
        }

        Vector3[] scanMuzzle, scanLine;
        int scanCount;

        /// <summary>#255: the side's guns that can fire now, where they stand and point, read once for many
        /// <see cref="BearingScanned"/> questions in a row (the bot's gunnery asks up to nine a frame).</summary>
        public void ScanSide(Broadside side)
        {
            scanCount = 0;
            if (side == Broadside.Other || cannons == null) return;
            ReadPose();
            if (scanMuzzle == null || scanMuzzle.Length < cannons.Length) { scanMuzzle = new Vector3[cannons.Length]; scanLine = new Vector3[cannons.Length]; }
            for (int i = 0; i < cannons.Length; i++)
            {
                if (cannons[i].side != side || !homes[i].there || !CanFire(i)) continue;
                scanMuzzle[scanCount] = pose.MultiplyPoint3x4(homes[i].muzzle);
                scanLine[scanCount++] = LineNow(i);
            }
        }

        // ---- #250: the guns stand fast in the ship (only the barrel, a child of the pivot, recoils), so where each is and
        // points is asked of the engine once, in her own space; after that one read of the ship a frame serves them all

        struct GunHome { public bool there; public Vector3 muzzle, forward; public float along; }
        GunHome[] homes;
        Cannon[] homesOf;
        Matrix4x4 pose;
        Quaternion poseTurn;
        int poseFrame = -1;
        Vector3 portLines, starboardLines;

        void ReadPose()
        {
            if (homesOf != cannons || homes.Length != cannons.Length)
            {
                homesOf = cannons;
                homes = new GunHome[cannons.Length];
                for (int i = 0; i < homes.Length; i++)
                {
                    var c = cannons[i];
                    if (c.pivot == null) continue;
                    homes[i] = new GunHome
                    {
                        there = true, muzzle = transform.InverseTransformPoint(c.MuzzlePosition),
                        forward = Quaternion.Inverse(transform.rotation) * c.pivot.forward,
                        along = transform.InverseTransformPoint(c.pivot.position).z,
                    };
                }
                poseFrame = -1;
            }
            if (poseFrame == UnityEngine.Time.frameCount) return;
            poseFrame = UnityEngine.Time.frameCount;
            pose = transform.localToWorldMatrix;
            poseTurn = transform.rotation;
            portLines = starboardLines = Vector3.zero;
            for (int i = 0; i < homes.Length; i++)
            {
                if (!homes[i].there) continue;
                if (cannons[i].side == Broadside.Port) portLines += LineNow(i);
                else if (cannons[i].side == Broadside.Starboard) starboardLines += LineNow(i);
            }
        }

        /// <summary><see cref="FireLine"/> of gun i, by the last ReadPose.</summary>
        Vector3 LineNow(int i)
        {
            Vector3 f = poseTurn * homes[i].forward;
            f.y = 0f;
            return f.sqrMagnitude > 1e-8f ? f.normalized : Vector3.forward;
        }

        /// <summary>The side whose guns point most toward a point (in Update only: her place is read once a frame).</summary>
        public Broadside SideFacing(Vector3 point)
        {
            ReadPose();
            Vector3 to = point - pose.GetPosition();
            return Vector3.Dot(to, portLines) > Vector3.Dot(to, starboardLines) ? Broadside.Port : Broadside.Starboard;
        }

        /// <summary>The gun of a side that can fire nearest the middle of those that can; null if none.</summary>
        public Cannon MiddleGun(Broadside side)
        {
            ReadPose();
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < homes.Length; i++)
            {
                if (cannons[i].side != side || !homes[i].there || !CanFire(i)) continue;
                lo = Mathf.Min(lo, homes[i].along); hi = Mathf.Max(hi, homes[i].along);
            }
            if (lo > hi) return null;
            float mid = 0.5f * (lo + hi), bestD = float.MaxValue;
            Cannon best = null;
            for (int i = 0; i < homes.Length; i++)
            {
                if (cannons[i].side != side || !homes[i].there || !CanFire(i)) continue;
                float d = Mathf.Abs(homes[i].along - mid);
                if (d < bestD) { bestD = d; best = cannons[i]; }
            }
            return best;
        }

        /// <summary><see cref="BearingGuns"/> for the side of the last <see cref="ScanSide"/>, as it stood then.</summary>
        public int BearingScanned(Vector3 point, out int firable, float slack = BearSlack)
        {
            int n = 0;
            firable = scanCount;
            for (int i = 0; i < scanCount; i++) if (Bears(scanMuzzle[i], scanLine[i], point, slack)) n++;
            return n;
        }

        /// <summary>Guns of the side that can fire now and of them those that bear on the point (M5.9).</summary>
        public int BearingGuns(Broadside side, Vector3 point, out int firable, float slack = BearSlack)
        {
            int n = 0;
            firable = 0;
            if (side == Broadside.Other || cannons == null) return 0;
            for (int i = 0; i < cannons.Length; i++)
            {
                if (cannons[i].side != side || !CanFire(i)) continue;
                firable++;
                if (Bears(cannons[i], point, slack)) n++;
            }
            return n;
        }

        bool[] holds;   // M5.9: this broadside's guns that can't bear and hold their fire

        [Header("Rendering")]
        [Tooltip("Draw all the guns of a kind in one go (GPU instancing): a gun deck is one draw call per material, not one per gun. " +
                 "The guns still move, recoil and get knocked askew as before")]
        public bool instancedGuns = true;

        /// <summary>A gun's simple mesh for a distance (made by Editor/GunLodBuilder, drawn by CannonInstancer; M15.12).</summary>
        [System.Serializable]
        public class FarGun
        {
            public Mesh full, far;
            [Tooltip("Per submesh of far: the material slot of the full gun it is drawn with")]
            public int[] slots;
        }
        [HideInInspector] public FarGun[] farGuns;

        [Header("Kick on the ship and the water")]
        [Tooltip("Momentum of one shot (ball + powder gas), N·s; a 12-pounder ≈ 1600")]
        public float shotImpulse = 1600f;
        [Tooltip("Sideways push on the ship = real kick × this (bigger values make the ship slide sideways)")]
        public float hullKickScale = 3f;
        [Tooltip("Each shot rolls the ship away from the firing side by this much angular speed, degrees/s " +
                 "(a broadside of 16 guns ≈ a few degrees of heel)")]
        public float heelKick = 1.6f;
        [Tooltip("A broadside of more guns than this heels the ship no more than this many would " +
                 "(a three-decker's 50 guns don't roll the ship five times as far: it is that much heavier and stiffer)")]
        public int heelKickBroadside = 16;
        [Tooltip("Writes the peak heel after each broadside to the console")]
        public bool logHeel = true;
        [Tooltip("The blast hits the water this far out from the muzzle (m, along the bore) and sends waves out from there")]
        public float blastReach = 2f;
        [Tooltip("Base height of the blast's waves before overlap attenuation, m")]
        public float blastWaveHeight = 0.5f;
        [Tooltip("Length of the blast's waves, m")]
        public float blastWavelength = 5.2f;
        [Tooltip("0 = waves the same all round, 1 = almost only in the direction of the shot")]
        [Range(0f, 1f)] public float blastWaveBias = 0.75f;

        /// <summary>A gun fired (the moment its charge goes off).</summary>
        public event Action<Cannon> Fired;
        /// <summary>Any ship's gun fired (for systems that serve every ship, such as sound).</summary>
        public static event Action<ShipCannons, Cannon> AnyFired;
        /// <summary>Any ship ordered a broadside (it was loaded): sent before its first gun goes off.</summary>
        public static event Action<ShipCannons, Broadside> BroadsideOrdered;
        /// <summary>A broadside went: the ship, the side, its id (CannonballSystem), guns firing, the shot.</summary>
        public static event Action<ShipCannons, Broadside, int, int, AmmoType> VolleyFired;
        /// <summary>Reload time multiplier: the crew busy elsewhere, water in the hold (ShipCrewOrders). It slows the reload only
        /// while it holds: a change rescales what is left of a reload under way (2026-12-08: a charge drawn one second before
        /// "all hands" ended kept its ×3 for the whole 30 s). MECHANICS.md → M1.2</summary>
        public float ReloadScale
        {
            get => reloadScale;
            set
            {
                float tune = SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Reload);   // #117: moved under way, it rescales the rest too
                float was = Mathf.Max(reloadScale, 0.1f) / reloadTune, now = Mathf.Max(value, 0.1f) / tune;
                reloadScale = value;
                reloadTune = tune;
                if (Mathf.Approximately(was, now)) return;
                float t = Time.time;
                for (int s = 0; s < 2; s++)
                {
                    // Not before the reload has begun (the guns of a broadside still going off)
                    float from = Mathf.Max(t, reloadStart[s]);
                    if (readyAt[s] > from) readyAt[s] = from + (readyAt[s] - from) * (now / was);
                }
            }
        }
        float reloadScale = 1f, reloadTune = 1f;

        [Header("Reload knocked back by hits (MECHANICS.md M5.7)")]
        [Tooltip("A hit this close along the side (m) to a gun of the side reloading...")]
        public float suppressRadius = 4f;
        [Tooltip("...and this close in height (the same deck), m, puts its crew off their work")]
        public float suppressDeck = 1.2f;
        [Tooltip("Share of the reload added if every firable gun of the side were hit so")]
        public float suppressK = 1f;
        [Tooltip("At most this share of one reload added by hits")]
        public float suppressCap = 0.4f;
        readonly float[] suppressed = new float[2];
        readonly float[] suppressedAt = { -10f, -10f };

        [Header("First broadside (MECHANICS.md M5.8)")]
        [Tooltip("A side's first broadside of the battle (loaded with care, not in haste) spreads this much")]
        public float firstBroadsideSpread = 0.85f;
        readonly bool[] firstBroadside = { true, true };
        /// <summary>A side has not fired since the battle began (or the last full repair).</summary>
        public bool FirstBroadside(Broadside side) => side != Broadside.Other && firstBroadside[(int)side];

        /// <summary>Any ship's reload was knocked back by a hit: the ship, the side, seconds added, guns hit, guns of the side.</summary>
        public static event Action<ShipCannons, Broadside, float, int, int> Suppressed;
        /// <summary>Seconds since a side's reload was last knocked back (the HUD flashes it).</summary>
        public float SinceSuppressed(Broadside side) => side == Broadside.Other ? 99f : Time.time - suppressedAt[(int)side];
        /// <summary>Seconds hits added to the reload under way.</summary>
        public float SuppressedSeconds(Broadside side) => side == Broadside.Other ? 0f : suppressed[(int)side];

        /// <summary>
        /// A hit near the guns of a side while it reloads (MECHANICS.md M5.7): the crews duck, drag the wounded clear,
        /// clear the wreckage — the side is ready later. <paramref name="localPoint"/> in ship space, strength 0..1.
        /// Returns the seconds added.
        /// </summary>
        public float Suppress(Broadside side, Vector3 localPoint, float strength)
        {
            if (side == Broadside.Other || destroyed == null || ReloadRemaining(side) <= 0f) return 0f;
            int s = (int)side;
            int N = FirableCount(side);
            if (N <= 0) return 0f;
            int n = 0;
            for (int i = 0; i < cannons.Length; i++)
            {
                var c = cannons[i];
                if (c.side != side || c.pivot == null || destroyed[i] || !IsManned(i)) continue;
                Vector3 g = transform.InverseTransformPoint(c.pivot.position);
                if (Mathf.Abs(g.z - localPoint.z) <= suppressRadius && Mathf.Abs(g.y - localPoint.y) <= suppressDeck) n++;
            }
            if (n == 0) return 0f;
            float delay = ReloadTime * suppressK * Mathf.Clamp01(strength) * n / N;
            float cap = suppressCap * ReloadSeconds(LoadedAmmo(side));
            delay = Mathf.Min(delay, Mathf.Max(0f, cap - suppressed[s]));
            if (delay <= 0.01f) return 0f;
            readyAt[s] += delay;
            if (PerGun && singleReady != null)   // each gun still reloading by itself is knocked back as much
                for (int i = 0; i < cannons.Length; i++)
                    if (cannons[i].side == side && Time.time < singleReady[i]) singleReady[i] += delay;
            suppressed[s] += delay;
            suppressedAt[s] = Time.time;
            Debug.Log($"[Guns] {name}: suppressed {side} +{delay:F1} s ({n} of {N} guns)");
            Suppressed?.Invoke(this, side, delay, n, N);
            return delay;
        }

        [Header("Gun crews")]
        [Tooltip("Share of the full crew (ShipDamage.crewMax) that still mans every gun of a side (the two sides share their " +
                 "crews; the rest sail the ship). Below it guns fall silent in proportion, the light upper-deck ones first")]
        [Range(0.1f, 1f)] public float crewToManAllGuns = 0.75f;

        readonly float[] readyAt = new float[2];
        // When each side's reload began (its last gun fired, or the charge was drawn)
        readonly float[] reloadStart = new float[2];
        [Tooltip("For this long after a broadside the crews have not rammed the new charge home yet: choosing another shot " +
                 "changes what goes in without starting the reload again (the reload takes that shot's time from its start), s")]
        public float freeSwitchWindow = 3f;

        /// <summary>The selected shot can still go into this reloading side without starting again.</summary>
        public bool CanSwitchFree(Broadside side) =>
            side != Broadside.Other && Time.time < readyAt[(int)side] && Time.time - reloadStart[(int)side] <= freeSwitchWindow;

        float ReloadSeconds(AmmoType a) => ReloadTime * (a != null ? a.reloadMultiplier : 1f) * Mathf.Max(ReloadScale, 0.1f);
        readonly float[] sideElevation = { float.NaN, float.NaN };
        readonly Vector3[] sideAim = { new Vector3(float.NaN, 0f, 0f), new Vector3(float.NaN, 0f, 0f) };
        readonly Transform[] sideAimTarget = new Transform[2];
        // The aim taken when a broadside was ordered: every gun of that broadside fires at it, wherever the aim goes meanwhile
        readonly Vector3[] firingAim = { new Vector3(float.NaN, 0f, 0f), new Vector3(float.NaN, 0f, 0f) };
        readonly Transform[] firingAimTarget = new Transform[2];
        readonly int[] firingPending = new int[2];

        /// <summary>
        /// Aim a side at a point on the water. Every gun is laid for it by itself the moment it fires: turned toward it
        /// (within <see cref="TraverseLimit"/>) and raised for its distance, so how high its muzzle is on the waves
        /// doesn't scatter the shots.
        /// </summary>
        public void SetAimPoint(Broadside side, Vector3 point, Transform target = null)
        {
            if (side == Broadside.Other) return;
            // A point on a ship is kept in that ship's space, so the ripple of the broadside follows her
            sideAimTarget[(int)side] = target;
            sideAim[(int)side] = target != null ? target.InverseTransformPoint(point) : point;
        }

        /// <summary>The side has no aim point (it converges as the ship turns, M5.6).</summary>
        public void ClearAimPoint(Broadside side)
        {
            if (side == Broadside.Other) return;
            sideAim[(int)side] = new Vector3(float.NaN, 0f, 0f);
            sideAimTarget[(int)side] = null;
        }

        // GunLaying (#114 #127, on trial, the player's ship only; MECHANICS.md M10.8): each gun fires as it was ordered —
        // elevation and traverse — not laid for an aim point by itself. null = not used (the bot; the flag off)
        float[] orderElev, orderYaw, orderDist;

        /// <summary>GunLaying: gun <paramref name="gun"/> fires at this elevation and traverse, degrees; <paramref name="distance"/>
        /// (m, NaN = its fall at that elevation) sets its spread (M5.6).</summary>
        public void SetOrder(int gun, float elevationDeg, float yaw, float distance)
        {
            if (orderElev == null || orderElev.Length != cannons.Length)
            {
                orderElev = new float[cannons.Length];
                orderYaw = new float[cannons.Length];
                orderDist = new float[cannons.Length];
                Array.Fill(orderElev, float.NaN);
            }
            orderElev[gun] = elevationDeg;
            orderYaw[gun] = yaw;
            orderDist[gun] = distance;
        }

        /// <summary>GunLaying: gun <paramref name="gun"/>'s order (false — none: it lays itself).</summary>
        public bool TryGetOrder(int gun, out float elevationDeg, out float yaw, out float distance)
        {
            elevationDeg = yaw = distance = float.NaN;
            if (orderElev == null || gun < 0 || gun >= orderElev.Length || float.IsNaN(orderElev[gun])) return false;
            elevationDeg = orderElev[gun]; yaw = orderYaw[gun]; distance = orderDist[gun];
            return true;
        }

        /// <summary>GunLaying off: the guns lay themselves for the aim point again.</summary>
        public void ClearOrders() => orderElev = orderYaw = orderDist = null;

        /// <summary>GunLaying: how far the aim moves from one point to another as the ship sees it, degrees — the swing measure
        /// of the convergence (bearing + elevation + the distance's share × <see cref="rangeRateDegrees"/>, M5.6).</summary>
        public float LayChange(Vector3 from, Vector3 to)
        {
            Vector3 Lay(Vector3 p)
            {
                Vector3 d = p - transform.position;
                float flat = new Vector2(d.x, d.z).magnitude;
                return new Vector3(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, Mathf.Atan2(d.y, Mathf.Max(flat, 1f)) * Mathf.Rad2Deg, flat);
            }
            Vector3 a = Lay(from), b = Lay(to);
            return Mathf.Abs(Mathf.DeltaAngle(a.x, b.x)) + Mathf.Abs(b.y - a.y) + Mathf.Abs(b.z - a.z) / Mathf.Max(a.z, 20f) * rangeRateDegrees;
        }

        /// <summary>GunLaying: the side's crews re-lay as if its aim jerked this many degrees at once (a new shape of the
        /// convergence round the same aim point, M10.8): one frame's swing, then it spreads and converges as for any jerk.</summary>
        public void Jerk(Broadside side, float degrees)
        {
            if (side != Broadside.Other && degrees > 0f) pendingJerk[(int)side] += degrees;
        }

        readonly float[] pendingJerk = new float[2];

        /// <summary>How far a side's reload has got, 0..1 (1 = loaded; 0 while its broadside is still going off). The side's
        /// guns load together (one reload per side), so this is also the share of them loaded.</summary>
        public float ReloadProgress(Broadside side)
        {
            if (side == Broadside.Other) return 1f;
            float now = Time.time, ready = readyAt[(int)side], start = reloadStart[(int)side];
            if (now >= ready) return 1f;
            float span = ready - start;
            return float.IsInfinity(span) || span <= 1e-4f ? 0f : Mathf.Clamp01((now - start) / span);
        }

        /// <summary>GunLaying's reload indicator (M10.8): how loaded gun <paramref name="gun"/> is, 0..1 (1 = loaded). A gun that
        /// went off in the side's last broadside (or a side whose charge was drawn) is empty at once and fills with the side's
        /// reload (<see cref="ReloadProgress"/>); a gun still to go off in a broadside, or one that didn't fire in it, is loaded.</summary>
        public float GunLoad(int gun)
        {
            if (fireAt == null || gun < 0 || gun >= cannons.Length) return 0f;
            var side = cannons[gun].side;
            if (side == Broadside.Other) return 1f;
            int s = (int)side;
            if (!float.IsNaN(fireAt[gun])) return 1f;
            float load = Time.time >= readyAt[s] ? 1f
                       : drawn[s] || (firedAt[gun] >= orderedAt[s] && !SingleLast(gun)) ? ReloadProgress(side) : 1f;
            // Its own reload after a single shot (step 6): never more loaded than that
            if (singleReady != null && Time.time < singleReady[gun])
            {
                float span = singleReady[gun] - singleStart[gun];
                load = Mathf.Min(load, span > 1e-4f ? Mathf.Clamp01((Time.time - singleStart[gun]) / span) : 0f);
            }
            return load;
        }

        // ------------------------------------------------------------------ single shots (GunLaying step 6, M10.8)
        // The player's ship only, with GunLaying: one gun fires at its own point of the zone; it reloads by itself (the
        // side's other guns keep their load and their orders); its spread is the side's convergence (M5.6).
        // PerGun (GunLaying, user 2026-12-14): every gun reloads by itself — a broadside fires the guns loaded now, as soon
        // as one is, and each of them reloads from its own shot (the side's reload time); the bot keeps the side's reload.

        /// <summary>The player's guns with GunLaying (M10.8): each gun reloads by itself and a broadside fires those loaded.</summary>
        [System.NonSerialized] public bool PerGun;

        void EnsureGunReload()
        {
            int n = cannons.Length;
            if (singleReady != null && singleReady.Length == n) return;
            singleReady = new float[n]; singleStart = new float[n]; singleLast = new bool[n];
            Array.Fill(singleReady, float.NegativeInfinity);
        }

        /// <summary>Gun i is out of a broadside: reloading by itself (a single, or with PerGun its own shot).</summary>
        bool Unloaded(int i) => PerGun ? GunLoad(i) < 1f : SingleReloading(i);

        /// <summary>PerGun: a broadside can go — the side is not mid-ripple and a gun that can fire is loaded.</summary>
        public bool AnyLoaded(Broadside side)
        {
            if (side == Broadside.Other || fireAt == null || RipplePending(side)) return false;
            for (int i = 0; i < cannons.Length; i++)
                if (cannons[i].side == side && cannons[i].pivot != null && CanFire(i) && GunLoad(i) >= 1f) return true;
            return false;
        }

        // The picked gun's lay (user 2026-12-14): the single shots' gun is laid on the crosshair, not on its point of the
        // zone. Picked, it starts as converged as its side, jerked by how far it turns from its point of the zone to the
        // crosshair (LayChange); then the crosshair's swing spreads it and it converges as a side does (M5.6)
        bool singleAimOn, singleHasLay;
        Broadside singleAimSide = Broadside.Port;
        Vector3 singleAim, singleLay;
        float singleSwing, singleBloom = 1f, singleJerk;

        /// <summary>A gun is picked for single shots on this side: its lay starts from the side's, jerked by <paramref name="degrees"/>.</summary>
        public void PickSingle(Broadside side, float degrees)
        {
            if (side == Broadside.Other) return;
            singleAimSide = side;
            singleBloom = Bloom(side);
            singleSwing = swingRate[(int)side];
            singleJerk = Mathf.Max(degrees, 0f);
            singleHasLay = false;
            singleAimOn = true;
        }

        /// <summary>The picked gun's aim this frame (the crosshair point, world).</summary>
        public void SetSingleAim(Vector3 point) => singleAim = point;

        /// <summary>No gun picked.</summary>
        public void ClearSingleAim() { singleAimOn = singleHasLay = false; singleJerk = 0f; }

        /// <summary>The picked gun's spread now, × the fully converged spread.</summary>
        public float SingleSpreadScale => singleAimOn ? SpreadScaleAt(singleBloom) : SpreadScale(singleAimSide);

        /// <summary>How converged the picked gun is, 0..1.</summary>
        public float SingleConvergence => singleAimOn ? 1f - singleBloom : Convergence(singleAimSide);

        void UpdateSingleConvergence(float dt, float yaw, float roll, float k)
        {
            if (!singleAimOn) return;
            Vector3 to = singleAim - transform.position;
            float flat = new Vector2(to.x, to.z).magnitude;
            var lay = new Vector3(Mathf.DeltaAngle(yaw, Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg), Mathf.Atan2(to.y, Mathf.Max(flat, 1f)) * Mathf.Rad2Deg, flat);
            float raw = 0f;
            if (singleHasLay)
                raw = (Mathf.Abs(Mathf.DeltaAngle(singleLay.x, lay.x)) + Mathf.Abs(lay.y - singleLay.y) +
                       Mathf.Abs(lay.z - singleLay.z) / Mathf.Max(singleLay.z, 20f) * rangeRateDegrees) / dt;
            singleLay = lay;
            singleHasLay = true;
            raw += singleJerk / dt;
            singleJerk = 0f;
            singleSwing = Mathf.Lerp(singleSwing, raw, k);
            float b = Mathf.Clamp01(singleBloom + BloomGrowth(singleSwing + roll * rollRateWeight) * dt);
            float r = Mathf.Sqrt(b) - dt / ConvergeSeconds(singleAimSide);
            singleBloom = r > 0f ? r * r : 0f;
        }

        /// <summary>A broadside can go now: the side loaded (with PerGun: any gun loaded).</summary>
        public bool CanBroadside(Broadside side) => PerGun ? AnyLoaded(side) : IsReady(side);

        float[] singleReady, singleStart;   // per gun: its own reload after a single (null: none this battle)
        bool[] singleLast;                  // per gun: its last shot was a single (not the side's last broadside)
        bool singleFiring;                  // Shoot is firing a single: its lay and spread below, not the order's
        float singleE, singleY, singleD, singleS;

        /// <summary>True while <see cref="VolleyFired"/> is raised for a single gun (a bot does not take it for a broadside).</summary>
        public bool SingleShot { get; private set; }

        bool SingleLast(int gun) => singleLast != null && singleLast[gun];

        /// <summary>Gun <paramref name="gun"/> is still reloading after a single shot.</summary>
        public bool SingleReloading(int gun) => singleReady != null && Time.time < singleReady[gun];

        /// <summary>Gun <paramref name="gun"/> can fire a single now: it can fire, is loaded, and its side is not mid-broadside.</summary>
        public bool SingleReady(int gun) =>
            fireAt != null && gun >= 0 && gun < cannons.Length && cannons[gun].side != Broadside.Other && cannons[gun].pivot != null &&
            CanFire(gun) && float.IsNaN(fireAt[gun]) && !RipplePending(cannons[gun].side) && GunLoad(gun) >= 1f;

        /// <summary>
        /// Fires one gun at this elevation and traverse (degrees); <paramref name="distance"/> (m) and <paramref name="spreadScale"/>
        /// (× the fully converged spread) set its spread. Only that gun reloads (the side's reload time of the shot in it).
        /// </summary>
        public bool FireSingle(int gun, float elevationDeg, float yaw, float distance, float spreadScale)
        {
            if (!SingleReady(gun)) return false;
            int n = cannons.Length;
            EnsureGunReload();
            var side = cannons[gun].side;
            int s = (int)side;
            float now = Time.time;
            var ammo = Ammo(loadedAmmo[s]);
            shotAmmo[gun] = loadedAmmo[s];
            shotKey[gun] = RngBroadside(side);
            int volley = CannonballSystem.Instance != null ? CannonballSystem.Instance.OpenVolley(1) : 0;
            shotVolley[gun] = volley;
            SingleShot = true;
            try { VolleyFired?.Invoke(this, side, volley, 1, ammo); }
            finally { SingleShot = false; }
            singleLast[gun] = true;
            singleStart[gun] = now;
            singleReady[gun] = now + ReloadSeconds(ammo);
            singleE = elevationDeg; singleY = yaw; singleD = distance; singleS = Mathf.Max(spreadScale, 1f);
            singleFiring = true;
            try { Shoot(gun, now); }
            finally { singleFiring = false; }
            return true;
        }


        // The reload indicator: when each side's last broadside was ordered (+inf: none this battle), its charge drawn since
        readonly float[] orderedAt = { float.PositiveInfinity, float.PositiveInfinity };
        readonly bool[] drawn = new bool[2];

        /// <summary>The first gun of a broadside goes off up to this long after the order, s (random, M5.1).</summary>
        const float RippleStartMax = 0.05f;

        /// <summary>GunLaying (M10.8, the ripple shift): the mean time after the order at which the
        /// <paramref name="order"/>-th gun of a broadside (0 = the foremost that fires; bow to stern) goes off, s — the means
        /// of the random start, intervals and hang-fires of <see cref="Fire"/>, nothing drawn.</summary>
        public float MeanRippleDelay(int order) =>
            0.5f * RippleStartMax + order * Mathf.Max(0.02f, rippleInterval) + hangFireChance * 0.5f * (hangFireDelay.x + hangFireDelay.y);

        /// <summary>GunLaying (M10.8, the cone): the shot gun <paramref name="gun"/> fired (or fires) last.</summary>
        public int ShotAmmoIndex(int gun) => shotAmmo != null && gun >= 0 && gun < shotAmmo.Length ? shotAmmo[gun] : selectedAmmo;

        /// <summary>Guns of a broadside of this side have not gone off yet.</summary>
        public bool RipplePending(Broadside side) => side != Broadside.Other && firingPending[(int)side] > 0;

        /// <summary>The ship (or other transform) a side's aim rides with, null = a point on the water.</summary>
        public Transform AimTarget(Broadside side) => side == Broadside.Other ? null : sideAimTarget[(int)side];

        /// <summary>How long a side has been loaded and waiting, s (0 while reloading).</summary>
        public float LoadedFor(Broadside side) => side == Broadside.Other ? 0f : Mathf.Max(0f, Time.time - readyAt[(int)side]);

        public bool TryGetAimPoint(Broadside side, out Vector3 point)
        {
            point = side == Broadside.Other ? new Vector3(float.NaN, 0f, 0f) : sideAim[(int)side];
            if (float.IsNaN(point.x)) return false;
            var target = sideAimTarget[(int)side];
            if (target != null) point = target.TransformPoint(point);
            return true;
        }

        /// <summary>The aim locked when the broadside now going off was ordered (the live aim if none is).</summary>
        bool TryGetFiringAim(Broadside side, out Vector3 point)
        {
            if (side == Broadside.Other || firingPending[(int)side] <= 0) return TryGetAimPoint(side, out point);
            point = firingAim[(int)side];
            if (float.IsNaN(point.x)) return false;
            var target = firingAimTarget[(int)side];
            if (target != null) point = target.TransformPoint(point);
            return true;
        }

        // ------------------------------------------------------------------ convergence (MECHANICS.md M5.6)
        // Each side's guns are laid by their crews: after the aim moves, the ship turns or rolls, or the side fires, the
        // broadside spreads wide (up to unconvergedSpread x) and closes in to the shot's own spread over convergeTime.
        // "Bloom" 0 = converged, 1 = not at all; it closes as (1 - t / convergeTime)^2 (quick at first, then slower).

        [Header("Convergence (MECHANICS.md M5.6)")]
        [Tooltip("Seconds for a side to converge from not at all to fully, with a full gun crew")]
        public float convergeTime = 7f;
        [Tooltip("Spread of a side not converged at all, x its fully converged spread")]
        public float unconvergedSpread = 4f;
        [Tooltip("The side spreads wider gradually while the aim swings (as the ship sees it: her own turn counts), the faster " +
                 "the swing the faster it grows: bloom a second = bloomGrowth x ((rate - bloomRateAllowed) / (bloomReferenceRate - " +
                 "bloomRateAllowed))^bloomRateExponent, at most maxBloomGrowth. Rate in degrees a second")]
        public float bloomGrowth = 0.2f;
        public float bloomReferenceRate = 6f;
        [Tooltip("Swing the crews follow without losing the lay, degrees a second (a slowly crossing target, the own ship drifting)")]
        public float bloomRateAllowed = 1.5f;
        public float bloomRateExponent = 1.5f;
        [Tooltip("The side never spreads faster than this a second (even a flick of the aim takes a while to throw it wide)")]
        public float maxBloomGrowth = 0.7f;
        [Tooltip("The aimed distance changing by a share a second counts as a swing of this many degrees a second")]
        public float rangeRateDegrees = 40f;
        [Tooltip("The ship's roll rate counts as a swing times this (the crews follow the roll)")]
        public float rollRateWeight = 0.5f;
        [Tooltip("The swing rate is smoothed over this long (the camera riding the waves makes a point on the water far off tremble), s")]
        public float layJitterSmoothing = 0.3f;
        [Tooltip("With no gunners missing x1; every share of a side's guns unmanned adds this x to the time")]
        public float shortCrewSlowdown = 1f;

        readonly float[] bloom = { 1f, 1f };
        readonly float[] firingSpread = { 1f, 1f };
        readonly Vector3[] lastLay = new Vector3[2];   // per side: bearing from the bow, elevation (degrees), distance (m) of its aim
        readonly bool[] hasLay = new bool[2];
        readonly float[] swingRate = new float[2];   // per side: smoothed swing of its aim, degrees a second
        float lastShipYaw = float.NaN;
        readonly float[] reach = new float[3];
        float reachTime = float.NegativeInfinity;

        /// <summary>How far a side is from converged: 0 = fully, 1 = not at all.</summary>
        public float Bloom(Broadside side) => side == Broadside.Other ? 1f : bloom[(int)side];
        /// <summary>How converged a side is, 0..1 (1 = fully).</summary>
        public float Convergence(Broadside side) => 1f - Bloom(side);
        /// <summary>A side's spread now, x its fully converged spread (1..unconvergedSpread).</summary>
        public float SpreadScale(Broadside side) => SpreadScaleAt(Bloom(side));
        public float SpreadScaleAt(float b) => 1f + (Mathf.Max(unconvergedSpread * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Unconverged), 1f) - 1f) * Mathf.Clamp01(b);
        /// <summary>The spread scale the broadside now going off (or the last one) was ordered with.</summary>
        public float FiringSpread(Broadside side) => side == Broadside.Other ? 1f : firingSpread[(int)side];
        /// <summary>Seconds for a side to converge from one bloom to another, now (its gun crew as it is), nothing disturbing it.</summary>
        public float SecondsToConverge(Broadside side, float from, float to) =>
            Mathf.Max(0f, ConvergeSeconds(side) * (Mathf.Sqrt(Mathf.Clamp01(from)) - Mathf.Sqrt(Mathf.Clamp01(to))));
        /// <summary>How fast a side spreads at this swing of its aim (degrees a second): bloom a second.</summary>
        public float BloomGrowth(float rate)
        {
            float x = (rate - bloomRateAllowed * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.AimFreeRate)) / Mathf.Max(bloomReferenceRate - bloomRateAllowed, 0.1f);
            return x <= 0f ? 0f : Mathf.Min(bloomGrowth * Mathf.Pow(x, bloomRateExponent), maxBloomGrowth) *
                                   SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.AimLoss);
        }

        /// <summary>A side's bloom after this many seconds with nothing disturbing it.</summary>
        public float BloomIn(Broadside side, float seconds)
        {
            float r = Mathf.Sqrt(Bloom(side)) - Mathf.Max(seconds, 0f) / ConvergeSeconds(side);
            return r > 0f ? r * r : 0f;
        }

        /// <summary>
        /// A side's bloom after the ship turns this many degrees at this rate (degrees a second), from its bloom now: it
        /// spreads by the swing and converges meanwhile (MECHANICS.md M5.6). For the AI's plans.
        /// </summary>
        public float BloomAfterTurn(Broadside side, float degrees, float rate)
        {
            float b = Bloom(side), T = ConvergeSeconds(side);
            rate = Mathf.Max(rate, 0.1f);
            float time = Mathf.Abs(degrees) / rate, g = BloomGrowth(rate);
            int n = Mathf.Clamp(Mathf.CeilToInt(time / 0.25f), 1, 80);
            float dt = time / n;
            for (int i = 0; i < n; i++)
            {
                b = Mathf.Clamp01(b + g * dt);
                float r = Mathf.Sqrt(b) - dt / T;
                b = r > 0f ? r * r : 0f;
            }
            return b;
        }

        float ConvergeSeconds(Broadside side)
        {
            float share = count[(int)side] > 0 ? (float)MannedCount(side) / count[(int)side] : 1f;
            return Mathf.Max(convergeTime * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.ConvergeTime), 0.1f) * (1f + shortCrewSlowdown * (1f - Mathf.Clamp01(share)));
        }

        /// <summary>
        /// This ship's reach with a shot, m: its highest gun at the shot's top elevation (as the range fans show it).
        /// </summary>
        public float Reach(AmmoType ammo)
        {
            if (ammo == null) return 400f;
            int k = Mathf.Clamp((int)ammo.kind, 0, reach.Length - 1);
            if (Time.time - reachTime > 5f || reach[k] <= 0f)
            {
                reachTime = Time.time;
                Cannon top = null;
                foreach (var c in cannons)
                    if (c.pivot != null && (top == null || c.pivot.position.y > top.pivot.position.y)) top = c;
                for (int i = 0; i < reach.Length; i++)
                {
                    var a = Ammo(i);
                    reach[i] = top != null && a != null ? Mathf.Max(RangeAt(top, a, ElevationLimits(a).y, 0f, 0f), 50f) : 400f;
                }
            }
            return reach[k];
        }

        void UpdateConvergence(float dt)
        {
            if (dt <= 0f) return;
            float yaw = transform.eulerAngles.y;
            float turned = float.IsNaN(lastShipYaw) ? 0f : Mathf.Abs(Mathf.DeltaAngle(lastShipYaw, yaw));
            lastShipYaw = yaw;
            float roll = body != null ? Mathf.Abs(Vector3.Dot(body.angularVelocity, transform.forward)) * Mathf.Rad2Deg : 0f;
            float k = 1f - Mathf.Exp(-dt / Mathf.Max(layJitterSmoothing, 1e-3f));
            for (int s = 0; s < 2; s++)
            {
                // How fast the aim swings as the ship sees it (bearing from the bow and height, degrees a second; the
                // distance changing counts too), smoothed: a trembling point on the water is no swing
                float raw = turned / dt;   // no aim: the guns swing with the ship
                if (TryGetAimPoint((Broadside)s, out Vector3 p))
                {
                    Vector3 to = p - transform.position;
                    float flat = new Vector2(to.x, to.z).magnitude;
                    var lay = new Vector3(Mathf.DeltaAngle(yaw, Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg),
                                          Mathf.Atan2(to.y, Mathf.Max(flat, 1f)) * Mathf.Rad2Deg, flat);
                    if (hasLay[s])
                    {
                        var was = lastLay[s];
                        raw = (Mathf.Abs(Mathf.DeltaAngle(was.x, lay.x)) + Mathf.Abs(lay.y - was.y) +
                               Mathf.Abs(lay.z - was.z) / Mathf.Max(was.z, 20f) * rangeRateDegrees) / dt;
                    }
                    else raw = 0f;
                    lastLay[s] = lay;
                    hasLay[s] = true;
                }
                raw += pendingJerk[s] / dt;   // GunLaying: a new shape of the lock (Jerk); 0 otherwise
                pendingJerk[s] = 0f;
                swingRate[s] = Mathf.Lerp(swingRate[s], raw, k);
                // Spreads gradually, the faster the swing the faster; converges all the while: d(b)/dt = -2 sqrt(b) / T
                float b = Mathf.Clamp01(bloom[s] + BloomGrowth(swingRate[s] + roll * rollRateWeight) * dt);
                float r = Mathf.Sqrt(b) - dt / ConvergeSeconds((Broadside)s);
                bloom[s] = r > 0f ? r * r : 0f;
            }
            UpdateSingleConvergence(dt, yaw, roll, k);
        }

        /// <summary>How fast a side's aim swings now, degrees a second (smoothed).</summary>
        public float SwingRate(Broadside side) => side == Broadside.Other ? 0f : swingRate[(int)side];

        /// <summary>A normal scatter of gun <paramref name="gun"/> in this ship's broadside <paramref name="broadside"/>
        /// (RngBroadside): with the arena's roll seed the same numbers for the same shot in every run (M20.12).</summary>
        static Vector2 Gauss2(float clamp, int ship, int broadside, int gun)
        {
            float u = Mathf.Max(BattleRng.ValueAt(ship, BattleRng.Src.Spread, broadside, gun, 0), 1e-6f);
            float v = BattleRng.ValueAt(ship, BattleRng.Src.Spread, broadside, gun, 1);
            float m = Mathf.Min(Mathf.Sqrt(-2f * Mathf.Log(u)), clamp);
            return new Vector2(Mathf.Cos(2f * Mathf.PI * v), Mathf.Sin(2f * Mathf.PI * v)) * m;
        }

        /// <summary>Where pellet <paramref name="pellet"/> of gun <paramref name="gun"/> goes in its cone: a point in the
        /// unit circle (Random.insideUnitCircle; with the roll seed keyed by the shot, M20.12).</summary>
        static Vector2 PelletCone(int ship, int broadside, int gun, int pellet)
        {
            if (!BattleRng.On) return Random.insideUnitCircle;
            float r = Mathf.Sqrt(BattleRng.At(ship, BattleRng.Src.Pellet, broadside, gun, pellet * 2));
            float a = 2f * Mathf.PI * BattleRng.At(ship, BattleRng.Src.Pellet, broadside, gun, pellet * 2 + 1);
            return new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
        }

        // ------------------------------------------------------------------ the battle's numbers (M20.12)
        // With the arena's roll seed (BattleRng.On) a gun's throws are keyed by this ship's own broadside: her n-th broadside
        // of the battle on a side, never the shared volley id (that one counts the other ship's broadsides too)

        ShipTeam rngTeam;
        readonly int[] rngBroadsides = new int[2];   // broadsides fired per side in this battle
        float rngEpoch = float.NaN;                   // the BattleRng battle they are counted for
        int[] shotKey;                                // per gun: the broadside key it is firing in (RngBroadside)

        /// <summary>The ship's number for BattleRng: her team (0 = side A, 1 = side B on the arena).</summary>
        int RngShip
        {
            get
            {
                if (rngTeam == null) rngTeam = GetComponentInParent<ShipTeam>();
                return rngTeam != null ? rngTeam.team : 0;
            }
        }

        /// <summary>The key of the broadside a side is ordering now: (its count in this battle) x 2 + side.</summary>
        int RngBroadside(Broadside side)
        {
            if (rngEpoch != BattleRng.Epoch) { rngEpoch = BattleRng.Epoch; rngBroadsides[0] = rngBroadsides[1] = 0; }
            int s = side == Broadside.Starboard ? 1 : 0;
            return rngBroadsides[s]++ * 2 + s;
        }

        // ------------------------------------------------------------------ ammo

        int selectedAmmo;
        readonly int[] loadedAmmo = new int[2];

        public AmmoType Ammo(int index) => ammoTypes[Mathf.Clamp(index, 0, ammoTypes.Length - 1)];
        public int SelectedAmmoIndex => selectedAmmo;
        public AmmoType SelectedAmmo => Ammo(selectedAmmo);

        /// <summary>
        /// Choose the shot to load. A side within freeSwitchWindow of its broadside takes the new kind into this reload (its
        /// time becomes the new shot's, counted from the reload's start); any other side keeps what is in (or going into)
        /// its guns and loads the new kind after its next broadside — or now, from scratch, with <see cref="Redraw"/>.
        /// </summary>
        public void SelectAmmo(int index)
        {
            selectedAmmo = Mathf.Clamp(index, 0, ammoTypes.Length - 1);
            for (int s = 0; s < 2; s++)
            {
                if (!CanSwitchFree((Broadside)s) || loadedAmmo[s] == selectedAmmo) continue;
                loadedAmmo[s] = selectedAmmo;
                readyAt[s] = reloadStart[s] + ReloadSeconds(SelectedAmmo);
            }
        }

        /// <summary>
        /// A new battle (BattleManager.Begin, #75): round shot selected and in both sides' guns again, whatever the last
        /// battle ended with (selecting alone leaves a loaded side's old shot in until its next broadside).
        /// </summary>
        public void ResetAmmo()
        {
            selectedAmmo = 0;   // AmmoKind.Round
            loadedAmmo[0] = loadedAmmo[1] = 0;
        }

        /// <summary>
        /// Arena scenarios only (AI/ArenaScenarios, MECHANICS.md M20.13; nothing in the game calls it): a side loaded with
        /// this shot and ready now, as <see cref="ResetForBattle"/> leaves it with round shot. The selected shot is not touched.
        /// </summary>
        public void LoadForScenario(Broadside side, int ammoIndex)
        {
            if (side == Broadside.Other) return;
            int s = (int)side;
            loadedAmmo[s] = Mathf.Clamp(ammoIndex, 0, ammoTypes.Length - 1);
            readyAt[s] = Time.time;
            drawn[s] = false;
            reloadStart[s] = float.NegativeInfinity;
        }

        /// <summary>
        /// A new battle (#102; M11 "a new battle starts clean"): round shot in both sides, both loaded and ready now, nothing
        /// left of the last battle's firing — its reload (in ≈ 20% of arena battles a side was still reloading at second 0,
        /// 12 s on average, up to 50), the knock-back by hits, an order queued, guns of a broadside not gone off yet; the next
        /// broadside is again the battle's first (M5.8); "loaded and waiting" (LoadedFor, the bot's patience) counts from now.
        /// </summary>
        public void ResetForBattle()
        {
            ResetAmmo();
            float now = Time.time;
            for (int s = 0; s < 2; s++)
            {
                readyAt[s] = now;
                reloadStart[s] = float.NegativeInfinity;   // no free switch of shot: nothing was fired
                suppressed[s] = 0f;
                suppressedAt[s] = -10f;
                queuedUntil[s] = -1f;
                orderedAt[s] = float.PositiveInfinity;
                drawn[s] = false;
                firingPending[s] = 0;
                firstBroadside[s] = true;
                bloom[s] = 1f;
            }
            if (fireAt != null)
                for (int i = 0; i < fireAt.Length; i++)
                    if (!float.IsNaN(fireAt[i])) { fireAt[i] = float.NaN; pending--; }
            if (pending < 0) pending = 0;
            singleReady = singleStart = null;
            singleLast = null;
            ClearSingleAim();
        }

        /// <summary>What a side's guns hold (while reloading: what they are being loaded with).</summary>
        public int LoadedAmmoIndex(Broadside side) => side == Broadside.Other ? selectedAmmo : loadedAmmo[(int)side];

        public AmmoType LoadedAmmo(Broadside side) => Ammo(LoadedAmmoIndex(side));

        /// <summary>Barrel elevation limits for a shot type, degrees: the shot's own top elevation, above the carriages'
        /// limit (its reach comes from raising the guns, M1.1).</summary>
        public Vector2 ElevationLimits(AmmoType ammo) => new Vector2(elevationLimits.x, ammo.MaxElevation);

        void EnsureAmmo()
        {
            if (ammoTypes == null || ammoTypes.Length < 3) System.Array.Resize(ref ammoTypes, 3);
            for (int k = 0; k < 3; k++)
                if (ammoTypes[k] == null) ammoTypes[k] = AmmoType.CreateDefault((AmmoKind)k);
        }

        // ------------------------------------------------------------------ laying and ballistics
        // Every method has a form for the shot a side has loaded and one for a given shot type.

        /// <summary>How a gun is laid for a point: degrees up and degrees turned (+ = to the right).</summary>
        public void LayFor(Cannon c, Vector3 point, out float elevationDeg, out float yaw) =>
            LayFor(c, LoadedAmmo(c.side), point, out elevationDeg, out yaw);

        public void LayFor(Cannon c, AmmoType ammo, Vector3 point, out float elevationDeg, out float yaw, float hint = float.NaN) =>
            Lay(ReadGun(c), ammo, point, out elevationDeg, out yaw, out _, hint);

        public void LaySingleFor(Cannon c, AmmoType ammo, Vector3 point, out float elevationDeg, out float yaw, float hint = float.NaN) =>
            Lay(ReadGun(c, singleShot: true), ammo, point, out elevationDeg, out yaw, out _, hint);

        /// <summary>Where a gun stands, points and moves now: read once for all the flights reckoned from it (#250).</summary>
        public struct GunNow
        {
            public Vector3 muzzle, shipVelocity, gravity;
            public float sea;
            internal Vector3 line, flat, right;
            internal Quaternion rotation;
            internal bool toHorizon;

            /// <summary><see cref="ShipCannons.FireLine"/>.</summary>
            public Vector3 FireLine(float yaw) => yaw == 0f ? line : Quaternion.AngleAxis(yaw, Vector3.up) * line;

            /// <summary><see cref="ShotDirection"/> with no pitch.</summary>
            internal Vector3 Direction(float elevationDeg, float yaw) => toHorizon
                ? Quaternion.AngleAxis(yaw, Vector3.up) * (Quaternion.AngleAxis(-elevationDeg, right) * flat)
                : rotation * (Quaternion.Euler(-elevationDeg, yaw, 0f) * Vector3.forward);
        }

        public GunNow ReadGun(Cannon c, bool singleShot = false)
        {
            Vector3 muzzle = c.MuzzlePosition, fwd = c.pivot.forward;
            var flat = new Vector3(fwd.x, 0f, fwd.z);
            float long2 = flat.sqrMagnitude;
            var g = new GunNow
            {
                muzzle = muzzle, gravity = BallGravity, rotation = c.pivot.rotation, toHorizon = holdElevationToHorizon,
                sea = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f,
                shipVelocity = MuzzleVelocity(muzzle, singleShot),
                line = long2 > 1e-8f ? flat.normalized : Vector3.forward,
                flat = long2 > 1e-6f ? flat.normalized : Vector3.forward,
            };
            g.right = Vector3.Cross(Vector3.up, g.flat);
            return g;
        }

        /// <summary>A ball's flight to a plane across the line of fire: its height there, and where and when it comes down
        /// (on that plane, or in the sea before it) — what <see cref="HeightAtRange"/> and <see cref="Predict"/> give.</summary>
        public struct BallFlight { public float height, time; public Vector3 hit; }

        /// <summary><see cref="LayFor"/> for a gun already read, with the flight of the ball so laid.</summary>
        public void Lay(in GunNow g, AmmoType ammo, Vector3 point, out float elevationDeg, out float yaw, out BallFlight flight, float hint = float.NaN)
        {
            Vector3 to = point - g.muzzle;
            to.y = 0f;
            yaw = to.sqrMagnitude > 1e-4f ? Mathf.Clamp(Vector3.SignedAngle(g.line, to, Vector3.up), -TraverseLimit, TraverseLimit) : 0f;
            float range = Vector3.Dot(point - g.muzzle, g.FireLine(yaw));
            elevationDeg = ElevationToHit(g, ammo, range, point.y, yaw, hint, out flight);
        }

        /// <summary>The flight, in the steps of CannonballSystem.Step (written out: this is most of what the bots' gunnery costs).</summary>
        static float Fly(in GunNow g, AmmoType ammo, float elevationDeg, float yaw, float range, out BallFlight f)
        {
            const float Step = 0.02f, MaxTime = 12f;
            float dragK = ammo.DragK, sea = g.sea;
            Vector3 vel = g.Direction(elevationDeg, yaw) * ammo.muzzleSpeed + g.shipVelocity, line = g.FireLine(yaw);
            float mx = g.muzzle.x, my = g.muzzle.y, mz = g.muzzle.z, x = mx, y = my, z = mz;
            float vx = vel.x, vy = vel.y, vz = vel.z, pull = 1f / ammo.RangeTune, gx = g.gravity.x * pull, gy = g.gravity.y * pull, gz = g.gravity.z * pull;
            float lx = line.x, ly = line.y, lz = line.z, along = 0f, t = 0f;
            bool down = false;
            f = default;
            while (t < MaxTime)
            {
                float px = x, py = y, pz = z, prevAlong = along;
                float drag = dragK * (float)Math.Sqrt(vx * vx + vy * vy + vz * vz);
                vx += (gx - vx * drag) * Step; vy += (gy - vy * drag) * Step; vz += (gz - vz * drag) * Step;
                x += vx * Step; y += vy * Step; z += vz * Step;
                t += Step;
                along = (x - mx) * lx + (y - my) * ly + (z - mz) * lz;
                if (!down && y <= sea)
                {
                    down = true;
                    float s = (py - sea) / Mathf.Max(py - y, 1e-5f);
                    f.hit = Vector3.Lerp(new Vector3(px, py, pz), new Vector3(x, y, z), s);
                    f.time = t - Step * (1f - s);
                }
                if (along < range) continue;
                float k = (range - prevAlong) / Mathf.Max(along - prevAlong, 1e-5f);
                f.height = Mathf.Lerp(py, y, k);
                if (!down)
                {
                    f.hit = Vector3.Lerp(new Vector3(px, py, pz), new Vector3(x, y, z), k);
                    f.time = t - Step * (1f - k);
                }
                return f.height;
            }
            f.height = float.NegativeInfinity;
            if (!down) { f.hit = new Vector3(x, y, z); f.time = t; }
            return f.height;
        }

        /// <summary>
        /// Elevation (within the limits) that brings this gun's ball to <paramref name="height"/> (world Y) when it has
        /// flown <paramref name="range"/> m along the line of fire: a point on the water or on a ship's side.
        /// </summary>
        public float ElevationToHit(Cannon c, float range, float height, float yaw = 0f) =>
            ElevationToHit(c, LoadedAmmo(c.side), range, height, yaw);

        public float ElevationToHit(Cannon c, AmmoType ammo, float range, float height, float yaw = 0f, float hint = float.NaN) =>
            ElevationToHit(ReadGun(c), ammo, range, height, yaw, hint, out _);

        /// <summary>...and the flight at that elevation.</summary>
        float ElevationToHit(in GunNow g, AmmoType ammo, float range, float height, float yaw, float hint, out BallFlight flight)
        {
            Vector2 lim = ElevationLimits(ammo);
            float lo = lim.x, hi = lim.y;
            // Starting from a nearby answer (last frame's): a few secant steps instead of a full bisection
            if (!float.IsNaN(hint))
            {
                const float Tolerance = 0.02f;   // m of height at the target
                float e0 = Mathf.Clamp(hint, lo, hi), f0 = Fly(g, ammo, e0, yaw, range, out flight) - height;
                if (Mathf.Abs(f0) < Tolerance) return e0;
                float e1 = Mathf.Clamp(e0 + (f0 > 0f ? -0.15f : 0.15f), lo, hi), f1 = Fly(g, ammo, e1, yaw, range, out flight) - height;
                for (int k = 0; k < 4 && Mathf.Abs(f1) >= Tolerance; k++)
                {
                    float den = f1 - f0;
                    if (Mathf.Abs(den) < 1e-5f || float.IsInfinity(den) || float.IsNaN(den)) break;
                    float e2 = Mathf.Clamp(e1 - f1 * (e1 - e0) / den, lo, hi);
                    e0 = e1; f0 = f1;
                    e1 = e2; f1 = Fly(g, ammo, e2, yaw, range, out flight) - height;
                }
                if (Mathf.Abs(f1) < Tolerance) return e1;
            }
            if (Fly(g, ammo, lo, yaw, range, out flight) >= height) return lo;
            if (Fly(g, ammo, hi, yaw, range, out flight) <= height) return hi;
            for (int k = 0; k < 12; k++)
            {
                float mid = 0.5f * (lo + hi);
                if (Fly(g, ammo, mid, yaw, range, out _) < height) lo = mid; else hi = mid;
            }
            float e = 0.5f * (lo + hi);
            Fly(g, ammo, e, yaw, range, out flight);
            return e;
        }

        /// <summary>Height (world Y) of this gun's ball when it has flown <paramref name="range"/> m along the line of fire.</summary>
        public float HeightAtRange(Cannon c, float elevationDeg, float yaw, float range) =>
            HeightAtRange(c, LoadedAmmo(c.side), elevationDeg, yaw, range);

        public float HeightAtRange(Cannon c, AmmoType ammo, float elevationDeg, float yaw, float range)
        {
            const float Step = 0.02f, MaxTime = 12f;
            float dragK = ammo.DragK;
            Vector3 g = BallGravity / ammo.RangeTune;
            Vector3 muzzle = c.MuzzlePosition, pos = muzzle;
            Vector3 vel = ShotVelocity(c, ammo, elevationDeg, 0f, yaw);
            Vector3 line = FireLine(c, yaw);
            float along = 0f;
            for (float t = 0f; t < MaxTime; t += Step)
            {
                Vector3 prev = pos;
                float prevAlong = along;
                CannonballSystem.Step(ref pos, ref vel, dragK, g, Step);
                along = Vector3.Dot(pos - muzzle, line);
                if (along >= range)
                {
                    float f = (range - prevAlong) / Mathf.Max(along - prevAlong, 1e-5f);
                    return Mathf.Lerp(prev.y, pos.y, f);
                }
            }
            return float.NegativeInfinity;
        }

        static Vector3 BallGravity => CannonballSystem.Instance != null ? CannonballSystem.Instance.BallGravity : CannonballSystem.DefaultBallGravity;

        /// <summary>
        /// Flight of a ball from this gun, fired now, to the mean sea level (the same physics as the real ball),
        /// or to a plane across the line of fire <paramref name="stopRange"/> m out (a ship's side).
        /// Optionally fills <paramref name="points"/> with the arc.
        /// </summary>
        public void Predict(Cannon c, float elevationDeg, float pitch, float yaw, out Vector3 hit, out float time,
                            List<Vector3> points = null, float sampleTime = 0.08f, float stopRange = float.PositiveInfinity) =>
            Predict(c, LoadedAmmo(c.side), elevationDeg, pitch, yaw, out hit, out time, points, sampleTime, stopRange);

        public void Predict(Cannon c, AmmoType ammo, float elevationDeg, float pitch, float yaw, out Vector3 hit, out float time,
                            List<Vector3> points = null, float sampleTime = 0.08f, float stopRange = float.PositiveInfinity,
                            bool singleShot = false)
        {
            const float Step = 0.02f, MaxTime = 12f;
            float sea = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
            float dragK = ammo.DragK;
            Vector3 g = BallGravity / ammo.RangeTune;
            Vector3 pos = c.MuzzlePosition, muzzle = pos;
            Vector3 vel = ShotVelocity(c, ammo, elevationDeg, pitch, yaw, singleShot);
            Vector3 line = FireLine(c, yaw);
            float t = 0f, nextSample = sampleTime;
            points?.Add(pos);
            while (t < MaxTime)
            {
                Vector3 prev = pos;
                CannonballSystem.Step(ref pos, ref vel, dragK, g, Step);
                t += Step;
                float along = Vector3.Dot(pos - muzzle, line);
                if (along >= stopRange && pos.y > sea)
                {
                    float prevAlong = Vector3.Dot(prev - muzzle, line);
                    float f = (stopRange - prevAlong) / Mathf.Max(along - prevAlong, 1e-5f);
                    hit = Vector3.Lerp(prev, pos, f);
                    time = t - Step * (1f - f);
                    points?.Add(hit);
                    return;
                }
                if (pos.y <= sea)
                {
                    float f = (prev.y - sea) / Mathf.Max(prev.y - pos.y, 1e-5f);
                    hit = Vector3.Lerp(prev, pos, f);
                    time = t - Step * (1f - f);
                    points?.Add(hit);
                    return;
                }
                if (points != null && t >= nextSample) { points.Add(pos); nextSample += sampleTime; }
            }
            hit = pos;
            time = t;
        }

        /// <summary>Horizontal line of fire of a gun (unit), turned by <paramref name="yaw"/> degrees.</summary>
        public Vector3 FireLine(Cannon c, float yaw = 0f)
        {
            Vector3 f = c.pivot.forward;
            f.y = 0f;
            f = f.sqrMagnitude > 1e-8f ? f.normalized : Vector3.forward;
            return yaw == 0f ? f : Quaternion.AngleAxis(yaw, Vector3.up) * f;
        }

        /// <summary>How far (m, along the line of fire) a ball from this gun falls at an elevation.</summary>
        public float RangeAt(Cannon c, float elevationDeg, float pitch = 0f, float yaw = 0f) =>
            RangeAt(c, LoadedAmmo(c.side), elevationDeg, pitch, yaw);

        public float RangeAt(Cannon c, AmmoType ammo, float elevationDeg, float pitch = 0f, float yaw = 0f)
        {
            Predict(c, ammo, elevationDeg, pitch, yaw, out Vector3 hit, out _);
            return Vector3.Dot(hit - c.MuzzlePosition, FireLine(c, yaw));
        }

        /// <summary>Barrel elevation of a side, degrees.</summary>
        /// <summary>The elevation the guns of a side are laid at for its aim (each gun lays itself as it fires), mean, degrees.</summary>
        public float LaidElevation(Broadside side)
        {
            if (side == Broadside.Other || !TryGetAimPoint(side, out Vector3 aim)) return GetElevation(side);
            float sum = 0f;
            int n = 0;
            for (int i = 0; i < cannons.Length; i++)
            {
                if (cannons[i].side != side || cannons[i].pivot == null || destroyed[i]) continue;
                LayFor(cannons[i], LoadedAmmo(side), aim, out float e, out _);
                sum += e;
                n++;
            }
            return n > 0 ? sum / n : GetElevation(side);
        }

        public float GetElevation(Broadside side) =>
            side == Broadside.Other || float.IsNaN(sideElevation[(int)side]) ? elevation : sideElevation[(int)side];

        /// <summary>Lay the guns of a side (clamped to the limits).</summary>
        public void SetElevation(Broadside side, float degrees)
        {
            if (side != Broadside.Other) sideElevation[(int)side] = Mathf.Clamp(degrees, elevationLimits.x, elevationLimits.y);
        }

        public Rigidbody Body => body;

        /// <summary>
        /// Velocity of a shot leaving this gun now, at an elevation (degrees) plus an extra pitch / yaw (degrees, for spread):
        /// the same formula a real shot uses, so aiming can predict it.
        /// </summary>
        Vector3 MuzzleVelocity(Vector3 muzzle, bool singleShot)
        {
            if (body == null) return Vector3.zero;
            if (!holdElevationToHorizon) return body.GetPointVelocity(muzzle);
            // Levelled singles still inherit the muzzle's horizontal speed from the ship's turn.
            Vector3 velocity = body.linearVelocity;
            if (singleShot)
                velocity += Vector3.Cross(Vector3.up * body.angularVelocity.y, muzzle - body.worldCenterOfMass);
            return velocity;
        }

        public Vector3 ShotVelocity(Cannon c, AmmoType ammo, float elevationDeg, float pitch = 0f, float yaw = 0f,
                                    bool singleShot = false) =>
            ShotDirection(c, elevationDeg, pitch, yaw) * ammo.muzzleSpeed + MuzzleVelocity(c.MuzzlePosition, singleShot);

        Vector3 ShotDirection(Cannon c, float elevationDeg, float pitch, float yaw)
        {
            if (holdElevationToHorizon)
            {
                // The crew lays the gun against the horizon: the ship's roll / pitch don't change where the ball goes
                Vector3 fwd = c.pivot.forward;
                Vector3 flat = new Vector3(fwd.x, 0f, fwd.z);
                flat = flat.sqrMagnitude > 1e-6f ? flat.normalized : Vector3.forward;
                Vector3 right = Vector3.Cross(Vector3.up, flat);
                return Quaternion.AngleAxis(yaw, Vector3.up) * (Quaternion.AngleAxis(-elevationDeg + pitch, right) * flat);
            }
            return c.pivot.rotation * (Quaternion.Euler(-elevationDeg + pitch, yaw, 0f) * Vector3.forward);
        }

        // ------------------------------------------------------------------ wrecked guns

        bool[] destroyed;
        float[] gunHealth;   // 100 = whole
        readonly int[] alive = new int[2];

        /// <summary>0..100 health of a gun.</summary>
        public float GunHealth(int gun) => gunHealth != null && gun >= 0 && gun < gunHealth.Length ? gunHealth[gun] : 0f;

        /// <summary>Takes health from a gun; at 0 it is wrecked.</summary>
        public void DamageGun(int i, float amount)
        {
            if (gunHealth == null || i < 0 || i >= gunHealth.Length || destroyed[i]) return;
            gunHealth[i] -= amount;
            if (gunHealth[i] <= 0f) DestroyGun(i);
        }

        public bool IsDestroyed(int gun) => destroyed != null && gun >= 0 && gun < destroyed.Length && destroyed[gun];
        /// <summary>Guns on a side that can still fire.</summary>
        public int AliveCount(Broadside side) => side == Broadside.Other ? 0 : alive[(int)side];

        /// <summary>A gun is knocked off its carriage: it won't fire again until repaired.</summary>
        public void DestroyGun(int i)
        {
            if (destroyed == null || i < 0 || i >= cannons.Length || destroyed[i]) return;
            destroyed[i] = true;
            gunHealth[i] = 0f;
            var c = cannons[i];
            if (c.side != Broadside.Other) alive[(int)c.side]--;
            if (!float.IsNaN(fireAt[i]))
            {
                fireAt[i] = float.NaN;
                pending--;
                if (c.side != Broadside.Other && firingPending[(int)c.side] > 0) firingPending[(int)c.side]--;
            }
            if (animating[i]) { animating[i] = false; active--; }
            if (gunBack != null) { gunBack[i] = 0f; haulingOut[i] = false; }
            if (c.gun != null)
            {
                // Thrown askew, the muzzle dropped, shoved back from the port
                // (offsets in the pivot's frame: X across, Y up, Z out of the muzzle)
                c.gun.localRotation = Quaternion.Euler(Random.Range(8f, 22f), Random.Range(-35f, 35f), Random.Range(-25f, 25f)) * restRot[i];
                c.gun.localPosition = restPos[i] + new Vector3(Random.Range(-0.3f, 0.3f), -0.25f, -Random.Range(0.4f, 1.1f));
            }
        }

        /// <summary>Every gun back on its carriage.</summary>
        public void RepairGuns()
        {
            firstBroadside[0] = firstBroadside[1] = true;
            suppressed[0] = suppressed[1] = 0f;
            if (destroyed == null) return;
            alive[0] = alive[1] = 0;
            for (int i = 0; i < cannons.Length; i++)
            {
                destroyed[i] = false;
                gunHealth[i] = 100f;
                if (cannons[i].gun != null && !animating[i]) { cannons[i].gun.localPosition = restPos[i]; cannons[i].gun.localRotation = restRot[i]; }
                if (cannons[i].side != Broadside.Other) alive[(int)cannons[i].side]++;
            }
        }

        // ------------------------------------------------------------------ gun crews

        bool[] manned;
        int[] manOrder;               // guns by priority: lowest deck (heaviest) first
        readonly int[] mannedCount = new int[2];
        ShipDamage crewSource;

        /// <summary>Whether a gun has a crew now (an unmanned gun does not fire).</summary>
        public bool IsManned(int gun) => manned == null || (gun >= 0 && gun < manned.Length && manned[gun]);
        /// <summary>Guns on a side that can fire now: whole and with a crew.</summary>
        public int MannedCount(Broadside side) => side == Broadside.Other ? 0 : manned == null ? alive[(int)side] : mannedCount[(int)side];
        /// <summary>A gun that can fire: not wrecked, manned, its port above the sea.</summary>
        public bool CanFire(int gun) => !IsDestroyed(gun) && IsManned(gun) && !IsDrowned(gun);

        // ------------------------------------------------------------------ ports under water

        [Header("Ports under water")]
        [Tooltip("A gun whose port has been under the sea this long on average (s) does not fire (the ship has settled or " +
                 "heels hard); a single wave over it does not count")]
        public float portUnderwaterTime = 1f;
        [Tooltip("The port counts as under water this far below the surface, m")]
        public float portMargin = 0.1f;

        float[] wetness;
        bool[] drowned;
        readonly int[] firableCount = new int[2];
        float wetCheckAt, portsLoggedAt;
        readonly int[] loggedDrowned = new int[2], drownedNow = new int[2];

        /// <summary>The gun's port is under the sea (for about a second): it cannot fire.</summary>
        /// <summary>Guns of a side whose ports are under water now (M5.3, M7.5).</summary>
        public int DrownedCount(Broadside side) => side == Broadside.Other ? 0 : loggedDrowned[(int)side];
        public bool IsDrowned(int gun) => drowned != null && gun >= 0 && gun < drowned.Length && drowned[gun];
        /// <summary>Guns on a side that can fire now: whole, manned, ports above the sea.</summary>
        public int FirableCount(Broadside side) => side == Broadside.Other ? 0 : manned == null ? alive[(int)side] : firableCount[(int)side];

        /// <summary>Ten times a second: is each port under the sea? Averaged over portUnderwaterTime.</summary>
        void UpdatePorts()
        {
            const float Step = 0.1f;
            if (Time.time < wetCheckAt) return;
            float dt = wetCheckAt > 0f ? Mathf.Min(Time.time - wetCheckAt + Step, 0.5f) : Step;
            wetCheckAt = Time.time + Step;
            if (wetness == null || wetness.Length != cannons.Length) { wetness = new float[cannons.Length]; drowned = new bool[cannons.Length]; }
            var ocean = OceanFFT.Instance;
            float sea = ocean != null ? ocean.SeaLevel : 0f;
            float k = 1f - Mathf.Exp(-dt / Mathf.Max(portUnderwaterTime, 0.05f));
            drownedNow[0] = drownedNow[1] = 0;
            for (int i = 0; i < cannons.Length; i++)
            {
                var c = cannons[i];
                if (c.pivot == null) continue;
                Vector3 p = c.pivot.position;
                bool under = p.y < sea + 5f && ocean != null && p.y < ocean.GetWaterHeight(p, 1) - portMargin;
                wetness[i] += ((under ? 1f : 0f) - wetness[i]) * k;
                drowned[i] = drowned[i] ? wetness[i] > 0.4f : wetness[i] > 0.6f;
                if (drowned[i] && c.side != Broadside.Other) drownedNow[(int)c.side]++;
            }
            // Per side, at most every 2 s (and always when a side's last one comes out, or its first goes under)
            bool changed = drownedNow[0] != loggedDrowned[0] || drownedNow[1] != loggedDrowned[1];
            bool edge = (drownedNow[0] == 0) != (loggedDrowned[0] == 0) || (drownedNow[1] == 0) != (loggedDrowned[1] == 0);
            if (changed && (edge || Time.time - portsLoggedAt >= 2f))
            {
                Debug.Log($"[Cannons] {name}: gun ports under water — Port {drownedNow[0]}/{count[0]}, Starboard {drownedNow[1]}/{count[1]}");
                loggedDrowned[0] = drownedNow[0];
                loggedDrowned[1] = drownedNow[1];
                portsLoggedAt = Time.time;
            }
        }

        /// <summary>
        /// Crews to the guns: the full crew mans them all (down to crewToManAllGuns of it); with fewer men the guns of a
        /// side are manned in proportion, heaviest (lowest deck) first; a wrecked gun's crew goes to the next one.
        /// </summary>
        void UpdateManning()
        {
            if (manned == null) return;
            float share = 1f;
            if (crewSource != null && crewSource.crewMax > 0)
                share = Mathf.Clamp01(crewSource.Crew / (crewSource.crewMax * Mathf.Max(crewToManAllGuns, 0.01f)));
            for (int s = 0; s < 2; s++)
            {
                int want = Mathf.CeilToInt(count[s] * share - 1e-4f), got = 0;
                foreach (int i in manOrder)
                {
                    if ((int)cannons[i].side != s) continue;
                    bool m = got < want && !destroyed[i] && cannons[i].pivot != null;
                    manned[i] = m;
                    if (m) got++;
                }
                mannedCount[s] = got;
                int ok = 0;
                foreach (int i in manOrder)
                    if ((int)cannons[i].side == s && manned[i] && !IsDrowned(i)) ok++;
                firableCount[s] = ok;
            }
        }

        readonly int[] count = new int[2];
        float[] fireAt;     // pending shot time, or NaN
        float[] firedAt;    // last shot time
        float[] recoilScale;
        int[] shotAmmo;     // the shot each gun is firing
        int[] shotVolley;   // the broadside each gun is firing in (CannonballSystem's id)
        bool[] animating;
        // Each gun's pose on its pivot at rest, as built (a model's gun may sit turned on its pivot: the rig builders
        // keep its world pose). Recoil, the muzzle's jump, dismounting and repair work from it; writing identity
        // instead turned such guns 90 degrees along the side after their first shot (bug 2026-12-08)
        Vector3[] restPos;
        float[] restBack;
        const string GeneratedGun = "AleksandrCannon";   // the generator's gun meshes, full and lite (build_ship.py)
        public const float GeneratedMuzzleOut = 0.85f;   // m: where the generator puts the muzzle, beyond the port's outer plane
        public const float SideThick = 0.35f;            // m: the side's thickness (the hull's solidify in build_ship.py)
        public const float CarriageFront = 0.641f;       // of the barrel's length from the breech: the front of the carriage (measured on the mesh)

        /// <summary>Metres gun i's place run out stands inboard of where the model has it.</summary>
        public float RestBack(int gun) => cannons != null && gun >= 0 && gun < cannons.Length ? RestBackOf(cannons[gun]) : 0f;

        public static float RestBackOf(Cannon c)
        {
            var mf = c != null && c.gun != null ? c.gun.GetComponentInChildren<MeshFilter>(true) : null;
            if (mf == null || mf.sharedMesh == null || !mf.sharedMesh.name.Contains(GeneratedGun)) return 0f;
            return Mathf.Max(0f, GeneratedMuzzleOut + SideThick + 0.03f - (1f - CarriageFront) * c.length);
        }
        Quaternion[] restRot;
        int pending, active;
        float heelWatchUntil, heelStart, heelPeak;
        Broadside heelSide;
        Vector3 heelAxisLocal;   // firing side, in the ship's frame
        float rollRateBefore, kickEnd;
        bool kickLogged;
        Rigidbody body;
        ShipHull smokeHull;
        ShipWake wake;

        int[] gunsOnSide;
        int GunsOnSide(Broadside side)
        {
            if (gunsOnSide == null)
            {
                gunsOnSide = new int[3];
                foreach (var g in cannons) if (g != null) gunsOnSide[(int)g.side]++;
            }
            return gunsOnSide[(int)side];
        }

        void Awake()
        {
            if (instancedGuns && GetComponent<CannonInstancer>() == null) gameObject.AddComponent<CannonInstancer>();
            if (!Looks.Off && GetComponent<GunThaw>() == null) gameObject.AddComponent<GunThaw>();   // M14.8
            if (!Looks.Off && GetComponent<ShipGunCrews>() == null) gameObject.AddComponent<ShipGunCrews>();   // M3.17
            body = GetComponentInParent<Rigidbody>();
            smokeHull = GetComponentInParent<ShipHull>();
            wake = GetComponentInParent<ShipWake>();
            int n = cannons.Length;
            fireAt = new float[n];
            firedAt = new float[n];
            recoilScale = new float[n];
            animating = new bool[n];
            destroyed = new bool[n];
            restPos = new Vector3[n];
            restRot = new Quaternion[n];
            for (int i = 0; i < n; i++)
            {
                var g = cannons[i].gun;
                restPos[i] = g != null ? g.localPosition : Vector3.zero;
                restRot[i] = g != null ? g.localRotation : Quaternion.identity;
            }
            restBack = new float[n];
            for (int i = 0; i < n; i++)
            {
                // M5.1: the generator stands every gun with its muzzle 0.85 m out of the port, whatever its length, so a short
                // gun's carriage and trucks hung outside the hull. Run out, the carriage stops against the inside of the side.
                var g = cannons[i].gun;
                restBack[i] = RestBackOf(cannons[i]);
                if (restBack[i] <= 0f) continue;
                restPos[i] += new Vector3(0f, 0f, -restBack[i]);   // the gun's parent looks out of the port, as for the recoil
                g.localPosition = restPos[i];
            }
            gunHealth = new float[n];
            for (int i = 0; i < n; i++) gunHealth[i] = 100f;
            shotAmmo = new int[n];
            shotVolley = new int[n];
            shotKey = new int[n];
            manned = new bool[n];
            crewSource = GetComponentInParent<ShipDamage>();
            var shipT = body != null ? body.transform : transform;
            manOrder = new int[n];
            for (int i = 0; i < n; i++) manOrder[i] = i;
            System.Array.Sort(manOrder, (a, b) =>
            {
                float ya = cannons[a].pivot != null ? shipT.InverseTransformPoint(cannons[a].pivot.position).y : 0f;
                float yb = cannons[b].pivot != null ? shipT.InverseTransformPoint(cannons[b].pivot.position).y : 0f;
                return ya.CompareTo(yb);
            });
            EnsureAmmo();
            for (int i = 0; i < n; i++)
            {
                fireAt[i] = float.NaN;
                firedAt[i] = float.NegativeInfinity;
                if (cannons[i].side != Broadside.Other) { count[(int)cannons[i].side]++; alive[(int)cannons[i].side]++; }
            }
            ResetForBattle();
        }

        public int GunCount(Broadside side) => side == Broadside.Other ? 0 : count[(int)side];

        public float ReloadRemaining(Broadside side) =>
            side == Broadside.Other ? 0f : Mathf.Max(0f, readyAt[(int)side] - Time.time);

        public bool IsReady(Broadside side) => FirableCount(side) > 0 && ReloadRemaining(side) <= 0f;

        /// <summary>
        /// Draw the charge: a side loaded (or loading) with another kind of shot than the one selected is unloaded and
        /// loaded again with the selected kind — a whole reload from now. False if it already has the selected kind.
        /// </summary>
        public bool Redraw(Broadside side)
        {
            if (side == Broadside.Other || loadedAmmo[(int)side] == selectedAmmo) return false;
            int was = loadedAmmo[(int)side];
            loadedAmmo[(int)side] = selectedAmmo;
            reloadStart[(int)side] = Time.time;
            readyAt[(int)side] = Time.time + ReloadSeconds(SelectedAmmo);
            drawn[(int)side] = true;
            // The whole side unloads: a gun's own reload after a single goes into the side's
            if (singleReady != null)
                for (int i = 0; i < cannons.Length; i++)
                    if (cannons[i].side == side) { singleReady[i] = float.NegativeInfinity; singleLast[i] = false; }
            Debug.Log($"[Cannons] {name}: {side} — draws the {Ammo(was).kind}, loads {SelectedAmmo.kind} ({ReloadRemaining(side):F0} s)");
            return true;
        }

        [Tooltip("A player's order to fire this close to the end of the reload is kept and carried out the moment the side is " +
                 "loaded, s (2026-12-09: the sight read \"reloading 0 s\" for the last half second and a click then did nothing)")]
        public float fireQueueWindow = 0.6f;
        readonly float[] queuedUntil = { -1f, -1f };

        /// <summary>Why a side would not fire now (for the player's log and HUD), or null if it would.</summary>
        public string WontFireReason(Broadside side)
        {
            if (side == Broadside.Other) return "no side";
            if (GunCount(side) == 0) return "no guns";
            if (AliveCount(side) == 0) return "all guns wrecked";
            if (MannedCount(side) == 0) return "no men for the guns";
            if (FirableCount(side) == 0) return $"gun ports under water ({MannedCount(side)} manned guns)";
            float left = ReloadRemaining(side);
            return left > 0f ? $"reloading {left:F1} s" : null;
        }

        /// <summary>
        /// Fires every gun on one side, if it is loaded. Returns false if it was still reloading. With
        /// <paramref name="queue"/> (the player's orders) an order given less than fireQueueWindow before the end of the reload
        /// is kept and fires the moment the side is loaded; any other refusal is logged with its reason.
        /// </summary>
        public bool Fire(Broadside side, bool queue = false)
        {
            if (!CanBroadside(side))
            {
                if (!queue || side == Broadside.Other) return false;
                if (FirableCount(side) > 0 && ReloadRemaining(side) <= fireQueueWindow)
                    queuedUntil[(int)side] = Time.time + fireQueueWindow + 0.1f;
                else
                    Debug.Log($"[Cannons] {name}: {side} won't fire — {WontFireReason(side)}");
                return false;
            }
            // M5.9 (HonestFan): guns that can't bear on the aim point hold their fire (and stay loaded); the GunLaying
            // orders (the player's zone) are each gun's own point, laid within its traverse — they always fire
            if (holds == null || holds.Length != cannons.Length) holds = new bool[cannons.Length];
            System.Array.Clear(holds, 0, holds.Length);
            if (side != Broadside.Other && TryGetAimPoint(side, out Vector3 bearOn))
            {
                int bearing = 0, held = 0;
                for (int i = 0; i < cannons.Length; i++)
                {
                    if (cannons[i].side != side || cannons[i].pivot == null || destroyed[i] || !manned[i] || IsDrowned(i) || Unloaded(i)) continue;
                    if (orderElev != null && !float.IsNaN(orderElev[i])) { bearing++; continue; }
                    if (Bears(cannons[i], bearOn)) bearing++;
                    else { holds[i] = true; held++; }
                }
                if (bearing == 0)
                {
                    Debug.Log($"[Cannons] {name}: {side} won't fire — no gun bears on the aim (M5.9)");
                    return false;
                }
                if (held > 0) Debug.Log($"[Cannons] {name}: {side} — {held} gun(s) can't bear and hold their fire (M5.9)");
            }
            if (side != Broadside.Other) queuedUntil[(int)side] = -1f;
            int guns = 0;
            for (int i = 0; i < cannons.Length; i++)
                if (cannons[i].side == side && cannons[i].pivot != null && !destroyed[i] && manned[i] && !IsDrowned(i) && !Unloaded(i) && !holds[i]) guns++;
            if (guns == 0)   // GunLaying (M10.8): every loaded gun went off singly and is reloading by itself (or holds, M5.9)
            {
                Debug.Log($"[Cannons] {name}: {side} won't fire — its guns are reloading after single shots");
                return false;
            }
            BroadsideOrdered?.Invoke(this, side);
            // The guns are laid now: the aim is locked for this broadside
            firingAim[(int)side] = sideAim[(int)side];
            firingAimTarget[(int)side] = sideAimTarget[(int)side];
            firingPending[(int)side] = 0;
            // The spread is the one it was ordered at; the guns, run out again, have to be laid afresh (M5.6)
            firingSpread[(int)side] = SpreadScale(side) * (firstBroadside[(int)side] ? firstBroadsideSpread : 1f);
            firstBroadside[(int)side] = false;
            suppressed[(int)side] = 0f;
            bloom[(int)side] = 1f;
            // Bow to stern (the array is in that order), each gun a little after the previous one
            float now = Time.time;
            orderedAt[(int)side] = now;
            drawn[(int)side] = false;
            int loaded = LoadedAmmoIndex(side);   // what is in the guns now; the reload takes the selected kind
            int ship = RngShip, key = RngBroadside(side);   // this ship's own broadside: the key of its throws (M20.12)
            float t = BattleRng.RangeAt(ship, BattleRng.Src.Ripple, 0f, RippleStartMax, key, -1), last = 0f;
            int volley = CannonballSystem.Instance != null ? CannonballSystem.Instance.OpenVolley(guns) : 0;
            VolleyFired?.Invoke(this, side, volley, guns, Ammo(LoadedAmmoIndex(side)));
            for (int i = 0; i < cannons.Length; i++)
            {
                if (cannons[i].side != side || cannons[i].pivot == null || destroyed[i] || !manned[i] || IsDrowned(i) || Unloaded(i) || holds[i]) continue;
                shotAmmo[i] = loaded;
                shotVolley[i] = volley;
                shotKey[i] = key;
                float delay = t;
                if (BattleRng.ValueAt(ship, BattleRng.Src.HangFire, key, i, 0) < hangFireChance)
                    delay += BattleRng.RangeAt(ship, BattleRng.Src.HangFire, hangFireDelay.x, hangFireDelay.y, key, i, 1);
                fireAt[i] = now + delay;
                if (PerGun) { EnsureGunReload(); singleStart[i] = now + delay; singleReady[i] = now + delay + ReloadSeconds(SelectedAmmo); singleLast[i] = false; }
                pending++;
                firingPending[(int)side]++;
                last = Mathf.Max(last, delay);
                t += Mathf.Max(0.02f, rippleInterval + BattleRng.RangeAt(ship, BattleRng.Src.Ripple, -rippleJitter, rippleJitter, key, i));
            }
            reloadStart[(int)side] = now + last;
            readyAt[(int)side] = now + last + ReloadSeconds(SelectedAmmo);
            loadedAmmo[(int)side] = selectedAmmo;   // the reload takes the selected kind
            if (logHeel && body != null)
            {
                heelWatchUntil = now + last + 4f;
                heelAxisLocal = Vector3.zero;
                foreach (var c in cannons)
                    if (c.side == side && c.pivot != null) heelAxisLocal += body.transform.InverseTransformDirection(c.Direction);
                heelAxisLocal.y = 0f;
                heelAxisLocal.Normalize();
                heelStart = Roll();
                heelPeak = 0f;
                heelSide = side;
                rollRateBefore = RollRate();
                kickEnd = now + last + 0.05f;
                kickLogged = false;
            }
            return true;
        }

        /// <summary>How far the firing side is raised, degrees (+ = heeled away from the shot, as expected).</summary>
        float Roll()
        {
            Vector3 side = body.transform.TransformDirection(heelAxisLocal);
            return Mathf.Asin(Mathf.Clamp(side.y, -1f, 1f)) * Mathf.Rad2Deg;
        }

        /// <summary>Roll speed, degrees/s: + = the firing side is rising.</summary>
        float RollRate()
        {
            Vector3 side = body.transform.TransformDirection(heelAxisLocal);
            // Lifting the firing side = rotating about (side x up)
            Vector3 axis = Vector3.Cross(side, Vector3.up).normalized;
            return Vector3.Dot(body.angularVelocity, axis) * Mathf.Rad2Deg;
        }

        void Update()
        {
            UpdateConvergence(Time.deltaTime);
            UpdatePorts();
            UpdateManning();
            for (int s = 0; s < 2; s++)
            {
                if (queuedUntil[s] < 0f) continue;
                if (Time.time > queuedUntil[s]) { queuedUntil[s] = -1f; continue; }
                if (CanBroadside((Broadside)s)) Fire((Broadside)s);
            }
            if (heelWatchUntil > 0f && body != null)
            {
                if (!kickLogged && Time.time >= kickEnd)
                {
                    kickLogged = true;
                    float delta = RollRate() - rollRateBefore;
                    Debug.Log($"[Cannons] {heelSide} broadside: roll speed changed by {delta:+0.0;-0.0}°/s " +
                              $"({(delta >= 0f ? "firing side rising = heel AWAY from the shot, correct" : "firing side SINKING = wrong way")})");
                }
                float d = Roll() - heelStart;
                if (Mathf.Abs(d) > Mathf.Abs(heelPeak)) heelPeak = d;
                if (Time.time > heelWatchUntil)
                {
                    heelWatchUntil = 0f;
                    Debug.Log($"[Cannons] {heelSide} broadside: biggest roll in 4 s {Mathf.Abs(heelPeak):F1}° " +
                              $"{(heelPeak >= 0f ? "away from the shot" : "toward the shot")} (includes rolling on the waves)");
                }
            }
            if (pending == 0) return;
            using var _ = PerfTimer.Measure("Cannons");
            float now = Time.time;
            for (int i = 0; i < cannons.Length; i++)
            {
                if (float.IsNaN(fireAt[i]) || fireAt[i] > now) continue;
                fireAt[i] = float.NaN;
                pending--;
                Shoot(i, now);
            }
        }

        void Shoot(int i, float now)
        {
            var c = cannons[i];
            firedAt[i] = now;
            recoilScale[i] = Random.Range(0.85f, 1.1f);
            if (!animating[i]) { animating[i] = true; active++; }

            // The ball: along the bore (the ship's roll moves it), raised by the elevation, a little spread,
            // plus the ship's own velocity at the muzzle
            Vector3 muzzle = c.MuzzlePosition;
            var ammo = Ammo(shotAmmo[i]);
            Vector3 shipVel = body != null ? body.GetPointVelocity(muzzle) : Vector3.zero;
            float elev = GetElevation(c.side), yaw = 0f;
            bool aimed = TryGetFiringAim(c.side, out Vector3 aim);
            bool single = singleFiring;   // GunLaying step 6: a single shot, its own lay and spread
            bool ordered = !single && orderElev != null && !float.IsNaN(orderElev[i]);   // GunLaying (M10.8): as ordered
            if (single) { elev = singleE; yaw = singleY; }
            else if (ordered) { elev = orderElev[i]; yaw = orderYaw[i]; }
            else if (aimed) LayFor(c, ammo, aim, out elev, out yaw);
            if (!single && c.side != Broadside.Other && firingPending[(int)c.side] > 0) firingPending[(int)c.side]--;
            if (!single && singleLast != null) singleLast[i] = false;
            // The spread (M5.6): the shot's own at this distance x how converged the side was when ordered; a normal
            // scatter (most balls near the aim, a few far out), cut at 2.5 standard deviations
            float dist = single ? singleD
                : ordered
                ? (float.IsNaN(orderDist[i]) ? RangeAt(c, ammo, elev, 0f, yaw) : orderDist[i])
                : aimed
                ? new Vector2(aim.x - muzzle.x, aim.z - muzzle.z).magnitude
                : RangeAt(c, ammo, elev, 0f, yaw);
            float sigma = ammo.SpreadSigmaDeg(dist) * (single ? singleS : FiringSpread(c.side));
            int ship = RngShip, key = shotKey[i];
            Vector2 spread = Gauss2(2.5f, ship, key, i) * sigma;
            float pitch = spread.y, turn = yaw + spread.x;
            // Grapeshot: the bag bursts at the muzzle, the pellets spread in a cone
            for (int p = 0; p < ammo.pellets; p++)
            {
                Vector2 cone = p == 0 && ammo.pellets == 1 ? Vector2.zero : PelletCone(ship, key, i, p) * ammo.PelletCone;
                CannonballSystem.Instance?.Launch(muzzle, ShotVelocity(c, ammo, elev, pitch + cone.y, turn + cone.x, single), this, ammo, p == 0, shotVolley[i],
                                                  ship, key, i * 1024 + p);
            }
            CannonballSystem.Instance?.GunFired(shotVolley[i]);
            GunSmoke.Instance?.Shot(muzzle, ShotDirection(c, elev, 0f, yaw), shipVel, c.muzzleRadius, smokeHull);
            shotVolley[i] = 0;

            // The gun kicks the ship back, and (fired high on the side) rolls it away from the shot.
            // The roll is given directly: the real kick is damped away by the hull before it shows
            if (body != null)
            {
                Vector3 back = new Vector3(-c.Direction.x, 0f, -c.Direction.z).normalized;
                if (shotImpulse > 0f) body.AddForce(back * (shotImpulse * hullKickScale), ForceMode.Impulse);
                if (heelKick > 0f)
                {
                    float share = Mathf.Min(1f, heelKickBroadside / (float)Mathf.Max(1, GunsOnSide(c.side)));
                    // M8.9: × RealSea.HeelKick — her longer roll period turned the same kick into twice the heel
                    float kick = heelKick * SailingGame.Core.RealSea.HeelKick;
                    body.AddTorque(Vector3.Cross(Vector3.up, back) * (kick * share * Mathf.Deg2Rad), ForceMode.VelocityChange);
                }
            }
            // The blast hits the water off the side and sends rings out
            if (wake != null && blastWaveHeight > 0f)
            {
                Vector3 flat = new Vector3(c.Direction.x, 0f, c.Direction.z).normalized;
                wake.AddBlastWave(muzzle + flat * blastReach, flat, blastWaveHeight, blastWavelength, blastWaveBias);
            }

            Fired?.Invoke(c);
            AnyFired?.Invoke(this, c);
        }

        // ------------------------------------------------------------------ the gun's cycle, as it is shown (M5.1, M3.17)
        // After the shot the gun stays in, where the breeching rope stopped it, while it is sponged and loaded; its crew
        // hauls it out on the side tackles in the last runOutTime seconds of its reload, in Heaves pulls. Looks only: the
        // ball leaves from the pivot, hits on guns are counted from the pivot (until 2026-12-18 the gun ran out by itself
        // restTime after the shot)

        /// <summary>Pulls on the side tackles that run a gun out.</summary>
        public const int Heaves = 3;
        const float HeaveShare = 0.7f;   // of a pull the gun moves; the rest the men take a new hold

        /// <summary>A gun was fired and its crew starts to haul it out (sounds).</summary>
        public static event Action<ShipCannons, Cannon> AnyRunOut;

        /// <summary>How far in the gun is while it is run out, 1..0, for u = 0..1 of the run-out: a step to each pull.</summary>
        public static float RunOutCurve(float u)
        {
            float x = Mathf.Clamp01(u) * Heaves, k = Mathf.Min(Mathf.Floor(x), Heaves - 1);
            return 1f - (k + Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((x - k) / HeaveShare))) / Heaves;
        }

        /// <summary>How far in a gun is (0 = run out, 1 = fully in), `age` seconds after its shot and `left` seconds before it
        /// is loaded again.</summary>
        public float BackAt(float age, float left)
        {
            float back;
            if (age < recoilTime)
            {
                float u = age / Mathf.Max(recoilTime, 1e-4f);
                back = 1f - (1f - u) * (1f - u) * (1f - u);   // fast at first, the rope brakes it
            }
            else
            {
                // The breeching rope snubs it: a small rebound forward, then still
                float u = (age - recoilTime) / Mathf.Max(restTime, 1e-4f);
                back = u < 1f / 3f ? 1f - 0.06f * Mathf.Sin(Mathf.PI * u * 3f) : 1f;
            }
            if (left < runOutTime) back = Mathf.Min(back, RunOutCurve(1f - left / Mathf.Max(runOutTime, 1e-4f)));
            return back;
        }

        /// <summary>Seconds since gun i went off (infinity: it has not fired yet).</summary>
        public float SinceShot(int gun) => firedAt == null || gun < 0 || gun >= firedAt.Length ? float.PositiveInfinity : Time.time - firedAt[gun];

        /// <summary>Seconds until gun i goes off in the broadside that is ordered (NaN: no order).</summary>
        public float FiresIn(int gun) => fireAt == null || gun < 0 || gun >= fireAt.Length || float.IsNaN(fireAt[gun]) ? float.NaN : fireAt[gun] - Time.time;

        /// <summary>Seconds until gun i is loaded again (0: loaded; infinity: nobody loads it).</summary>
        /// <summary>Seconds a gun's crew has it run out before the side is loaded: every gun its own, so that a deck of guns
        /// does not come out as one (the user, 2026-12-18: "they all move alike, like robots").</summary>
        public float RunOutEarly(int gun) => RunOutEarlyMost * Mathf.Repeat(Mathf.Sin(gun * 12.9898f + 4.1f) * 43758.547f, 1f);
        public const float RunOutEarlyMost = 2.4f;

        /// <summary>LoadLeft as the gun's own crew has it: done RunOutEarly sooner.</summary>
        public float CrewLeft(int gun) { float left = LoadLeft(gun); return left <= 0f ? 0f : Mathf.Max(0f, left - RunOutEarly(gun)); }

        public float LoadLeft(int gun)
        {
            if (fireAt == null || gun < 0 || gun >= cannons.Length) return 0f;
            var side = cannons[gun].side;
            if (side == Broadside.Other || !float.IsNaN(fireAt[gun])) return 0f;
            int s = (int)side;
            float now = Time.time, left = 0f;
            if (now < readyAt[s] && (drawn[s] || (firedAt[gun] >= orderedAt[s] && !SingleLast(gun)))) left = readyAt[s] - now;
            if (singleReady != null && now < singleReady[gun]) left = Mathf.Max(left, singleReady[gun] - now);
            return left;
        }

        /// <summary>Metres a gun stands in after its shot: far enough for the muzzle to come inside the side, where it can be
        /// sponged and loaded (run out, the carriage's front stands against the side's inner face).</summary>
        public float RunIn(int gun) => Mathf.Max(recoilDistance, (1f - CarriageFront) * cannons[gun].length + MuzzleInside);
        const float MuzzleInside = 0.3f;   // m the muzzle stands inside the side's inner face with the gun run in

        float RunInOf(int gun) => RunIn(gun) * Mathf.Lerp(1f, recoilScale[gun], 0.3f);   // the breeching rope stops them all at much the same place

        /// <summary>Metres gun i stands in from its place in the port now.</summary>
        public float BackMetres(int gun) => gunBack != null && gun >= 0 && gun < gunBack.Length ? gunBack[gun] * RunInOf(gun) : 0f;

        float[] gunBack;
        Looks.FarPace recoilPace;
        bool[] haulingOut;

        void LateUpdate()
        {
            if (active == 0 || Looks.Off) return;   // the arena draws nothing (M20.2): its guns stand still
            // #250: far off the guns are moved every second or third frame (by the time since the shot, so nothing is owed)
            if (!recoilPace.Due(transform.position, GetInstanceID())) return;
            using var _ = PerfTimer.Measure("Cannons");
            float now = Time.time;
            if (gunBack == null || gunBack.Length != cannons.Length) { gunBack = new float[cannons.Length]; haulingOut = new bool[cannons.Length]; }
            for (int i = 0; i < cannons.Length; i++)
            {
                if (!animating[i]) continue;
                var gun = cannons[i].gun;
                float age = now - firedAt[i], left = CrewLeft(i);
                if (gun == null || (age >= recoilTime && left <= 0f))
                {
                    if (gun != null) { gun.localPosition = restPos[i]; gun.localRotation = restRot[i]; }
                    animating[i] = false; gunBack[i] = 0f; haulingOut[i] = false;
                    active--;
                    continue;
                }
                float back = gunBack[i] = BackAt(age, left);   // 0 = run out (firing position), 1 = fully in
                bool hauling = age >= recoilTime && left < runOutTime;
                if (hauling && !haulingOut[i]) AnyRunOut?.Invoke(this, cannons[i]);
                haulingOut[i] = hauling;
                // The muzzle jumps at the shot and settles back as the gun runs in
                float jump = age > 1f ? 0f : muzzleJump * recoilScale[i] * (age < 0.03f ? age / 0.03f : Mathf.Exp(-(age - 0.03f) / 0.12f));
                // Back along the bore and the muzzle up, about the pivot's axes (the bore is the pivot's Z)
                gun.localPosition = restPos[i] + new Vector3(0f, 0f, -back * RunInOf(i));
                gun.localRotation = Quaternion.Euler(-jump, 0f, 0f) * restRot[i];
            }
        }

        void OnDrawGizmosSelected()
        {
            if (cannons == null) return;
            foreach (var c in cannons)
            {
                if (c.pivot == null) continue;
                Gizmos.color = c.side == Broadside.Port ? Color.red : c.side == Broadside.Starboard ? Color.green : Color.yellow;
                Vector3 muzzle = c.MuzzlePosition;
                Gizmos.DrawLine(c.pivot.position, muzzle);
                Gizmos.DrawWireSphere(muzzle, c.muzzleRadius);
                Gizmos.DrawLine(muzzle, muzzle + c.Direction * 3f);
            }
        }
    }
}
