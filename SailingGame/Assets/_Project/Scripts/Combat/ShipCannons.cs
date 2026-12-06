using System;
using System.Collections.Generic;
using SailingGame.Ocean;
using SailingGame.Core;
using SailingGame.Ship;
using UnityEngine;
using Random = UnityEngine.Random;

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
        public float reloadTime = 10f;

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
        [Tooltip("How far the gun runs back, m (stopped by the breeching rope)")]
        public float recoilDistance = 1.1f;
        [Tooltip("Seconds of the run back")]
        public float recoilTime = 0.16f;
        [Tooltip("Seconds the gun stays in before the crew runs it out")]
        public float restTime = 0.7f;
        [Tooltip("Seconds to run the gun out again")]
        public float runOutTime = 2.6f;
        [Tooltip("The muzzle jumps up this many degrees at the shot")]
        public float muzzleJump = 2.5f;

        [Header("Shot")]
        [Tooltip("Muzzle velocity of the ball, m/s")]
        public float muzzleSpeed = 200f;
        [Tooltip("Barrel elevation above the deck, degrees (until aiming sets it per side)")]
        public float elevation = 0.75f;
        [Tooltip("Elevation is held against the horizon (the crew compensates the roll), so aiming can show where balls go. " +
                 "Off = the barrel's angle to the deck, the roll throws the shots up or down")]
        public bool holdElevationToHorizon = true;
        [Tooltip("How far the barrels can be lowered / raised, degrees")]
        public Vector2 elevationLimits = new Vector2(-2f, 6f);
        [Tooltip("Random spread of the shots, degrees: x = left / right, y = up / down " +
                 "(at these flat angles a little up / down moves the fall a lot, so it is kept smaller)")]
        public Vector2 dispersion = new Vector2(0.3f, 0.08f);
        [Tooltip("Each gun can be turned this many degrees left / right toward the target")]
        public float traverseLimit = 6f;

        [Header("Kick on the ship and the water")]
        [Tooltip("Momentum of one shot (ball + powder gas), N·s; a 12-pounder ≈ 1600")]
        public float shotImpulse = 1600f;
        [Tooltip("Sideways push on the ship = real kick × this (bigger values make the ship slide sideways)")]
        public float hullKickScale = 3f;
        [Tooltip("Each shot rolls the ship away from the firing side by this much angular speed, degrees/s " +
                 "(a broadside of 16 guns ≈ a few degrees of heel)")]
        public float heelKick = 1.6f;
        [Tooltip("Writes the peak heel after each broadside to the console")]
        public bool logHeel = true;
        [Tooltip("The blast hits the water this far out from the muzzle (m, along the bore) and sends waves out from there")]
        public float blastReach = 2f;
        [Tooltip("Height of the blast's waves, m")]
        public float blastWaveHeight = 0.5f;
        [Tooltip("Length of the blast's waves, m")]
        public float blastWavelength = 5.2f;
        [Tooltip("0 = waves the same all round, 1 = almost only in the direction of the shot")]
        [Range(0f, 1f)] public float blastWaveBias = 0.75f;

        /// <summary>A gun fired (the moment its charge goes off).</summary>
        public event Action<Cannon> Fired;

        readonly float[] readyAt = new float[2];
        readonly float[] sideElevation = { float.NaN, float.NaN };
        readonly Vector3[] sideAim = { new Vector3(float.NaN, 0f, 0f), new Vector3(float.NaN, 0f, 0f) };

        /// <summary>
        /// Aim a side at a point on the water. Every gun is laid for it by itself the moment it fires: turned toward it
        /// (within <see cref="traverseLimit"/>) and raised for its distance, so how high its muzzle is on the waves
        /// doesn't scatter the shots.
        /// </summary>
        public void SetAimPoint(Broadside side, Vector3 point)
        {
            if (side != Broadside.Other) sideAim[(int)side] = point;
        }

        public bool TryGetAimPoint(Broadside side, out Vector3 point)
        {
            point = side == Broadside.Other ? new Vector3(float.NaN, 0f, 0f) : sideAim[(int)side];
            return !float.IsNaN(point.x);
        }

        /// <summary>How a gun is laid for a point: degrees up and degrees turned (+ = to the right).</summary>
        public void LayFor(Cannon c, Vector3 point, out float elevationDeg, out float yaw)
        {
            Vector3 muzzle = c.MuzzlePosition;
            Vector3 to = point - muzzle;
            to.y = 0f;
            yaw = to.sqrMagnitude > 1e-4f ? Mathf.Clamp(Vector3.SignedAngle(FireLine(c), to, Vector3.up), -traverseLimit, traverseLimit) : 0f;
            float range = Vector3.Dot(point - muzzle, FireLine(c, yaw));
            elevationDeg = ElevationFor(c, range, yaw);
        }

        /// <summary>
        /// Flight of a ball from this gun, fired now, to the mean sea level (the same physics as the real ball).
        /// Optionally fills <paramref name="points"/> with the arc.
        /// </summary>
        public void Predict(Cannon c, float elevationDeg, float pitch, float yaw, out Vector3 hit, out float time,
                            List<Vector3> points = null, float sampleTime = 0.08f)
        {
            const float Step = 0.02f, MaxTime = 12f;
            float sea = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
            float dragK = CannonballSystem.Instance != null ? CannonballSystem.Instance.DragK : 0.00057f;
            Vector3 pos = c.MuzzlePosition;
            Vector3 vel = ShotVelocity(c, elevationDeg, pitch, yaw);
            float t = 0f, nextSample = sampleTime;
            points?.Add(pos);
            while (t < MaxTime)
            {
                Vector3 prev = pos;
                CannonballSystem.Step(ref pos, ref vel, dragK, Step);
                t += Step;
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
        public float RangeAt(Cannon c, float elevationDeg, float pitch = 0f, float yaw = 0f)
        {
            Predict(c, elevationDeg, pitch, yaw, out Vector3 hit, out _);
            return Vector3.Dot(hit - c.MuzzlePosition, FireLine(c, yaw));
        }

        /// <summary>Elevation (within the limits) that drops this gun's ball at a range; range grows with elevation here.</summary>
        public float ElevationFor(Cannon c, float range, float yaw = 0f)
        {
            float lo = elevationLimits.x, hi = elevationLimits.y;
            if (range <= RangeAt(c, lo, 0f, yaw)) return lo;
            if (range >= RangeAt(c, hi, 0f, yaw)) return hi;
            for (int k = 0; k < 12; k++)
            {
                float mid = 0.5f * (lo + hi);
                if (RangeAt(c, mid, 0f, yaw) < range) lo = mid; else hi = mid;
            }
            return 0.5f * (lo + hi);
        }

        /// <summary>Barrel elevation of a side, degrees.</summary>
        public float GetElevation(Broadside side) =>
            side == Broadside.Other || float.IsNaN(sideElevation[(int)side]) ? elevation : sideElevation[(int)side];

        /// <summary>Lay the guns of a side (clamped to the limits).</summary>
        public void SetElevation(Broadside side, float degrees)
        {
            if (side != Broadside.Other) sideElevation[(int)side] = Mathf.Clamp(degrees, elevationLimits.x, elevationLimits.y);
        }

        public Rigidbody Body => body;

        /// <summary>
        /// Velocity of a ball leaving this gun now, at an elevation (degrees) plus an extra pitch / yaw (degrees, for spread):
        /// the same formula a real shot uses, so aiming can predict it.
        /// </summary>
        public Vector3 ShotVelocity(Cannon c, float elevationDeg, float pitch = 0f, float yaw = 0f)
        {
            Vector3 dir;
            if (holdElevationToHorizon)
            {
                // The crew lays the gun against the horizon: the ship's roll / pitch don't change where the ball goes
                Vector3 fwd = c.pivot.forward;
                Vector3 flat = new Vector3(fwd.x, 0f, fwd.z);
                flat = flat.sqrMagnitude > 1e-6f ? flat.normalized : Vector3.forward;
                Vector3 right = Vector3.Cross(Vector3.up, flat);
                dir = Quaternion.AngleAxis(yaw, Vector3.up) * (Quaternion.AngleAxis(-elevationDeg + pitch, right) * flat);
            }
            else
                dir = c.pivot.rotation * (Quaternion.Euler(-elevationDeg + pitch, yaw, 0f) * Vector3.forward);
            // With the gun held to the horizon only the ship's own speed is added, not the swing of the roll
            Vector3 shipVel = body == null ? Vector3.zero : holdElevationToHorizon ? body.linearVelocity : body.GetPointVelocity(c.MuzzlePosition);
            return dir * muzzleSpeed + shipVel;
        }
        readonly int[] count = new int[2];
        float[] fireAt;     // pending shot time, or NaN
        float[] firedAt;    // last shot time
        float[] recoilScale;
        bool[] animating;
        int pending, active;
        float heelWatchUntil, heelStart, heelPeak;
        Broadside heelSide;
        Vector3 heelAxisLocal;   // firing side, in the ship's frame
        float rollRateBefore, kickEnd;
        bool kickLogged;
        Rigidbody body;
        ShipWake wake;

        float CycleTime => recoilTime + restTime + runOutTime;

        void Awake()
        {
            body = GetComponentInParent<Rigidbody>();
            wake = GetComponentInParent<ShipWake>();
            int n = cannons.Length;
            fireAt = new float[n];
            firedAt = new float[n];
            recoilScale = new float[n];
            animating = new bool[n];
            for (int i = 0; i < n; i++)
            {
                fireAt[i] = float.NaN;
                firedAt[i] = float.NegativeInfinity;
                if (cannons[i].side != Broadside.Other) count[(int)cannons[i].side]++;
            }
        }

        public int GunCount(Broadside side) => side == Broadside.Other ? 0 : count[(int)side];

        public float ReloadRemaining(Broadside side) =>
            side == Broadside.Other ? 0f : Mathf.Max(0f, readyAt[(int)side] - Time.time);

        public bool IsReady(Broadside side) => GunCount(side) > 0 && ReloadRemaining(side) <= 0f;

        /// <summary>Fires every gun on one side, if it is loaded. Returns false if it was still reloading.</summary>
        public bool Fire(Broadside side)
        {
            if (!IsReady(side)) return false;
            // Bow to stern (the array is in that order), each gun a little after the previous one
            float now = Time.time;
            float t = Random.Range(0f, 0.05f), last = 0f;
            for (int i = 0; i < cannons.Length; i++)
            {
                if (cannons[i].side != side || cannons[i].pivot == null) continue;
                float delay = t;
                if (Random.value < hangFireChance) delay += Random.Range(hangFireDelay.x, hangFireDelay.y);
                fireAt[i] = now + delay;
                pending++;
                last = Mathf.Max(last, delay);
                t += Mathf.Max(0.02f, rippleInterval + Random.Range(-rippleJitter, rippleJitter));
            }
            readyAt[(int)side] = now + last + reloadTime;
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
            Vector2 spread = Random.insideUnitCircle;
            Vector3 shipVel = body != null ? body.GetPointVelocity(muzzle) : Vector3.zero;
            float elev = GetElevation(c.side), yaw = 0f;
            if (TryGetAimPoint(c.side, out Vector3 aim)) LayFor(c, aim, out elev, out yaw);
            CannonballSystem.Instance?.Launch(muzzle,
                ShotVelocity(c, elev, spread.y * dispersion.y, yaw + spread.x * dispersion.x), this);
            GunSmoke.Instance?.Shot(muzzle, c.Direction, shipVel, c.muzzleRadius);

            // The gun kicks the ship back, and (fired high on the side) rolls it away from the shot.
            // The roll is given directly: the real kick is damped away by the hull before it shows
            if (body != null)
            {
                Vector3 back = new Vector3(-c.Direction.x, 0f, -c.Direction.z).normalized;
                if (shotImpulse > 0f) body.AddForce(back * (shotImpulse * hullKickScale), ForceMode.Impulse);
                if (heelKick > 0f) body.AddTorque(Vector3.Cross(Vector3.up, back) * (heelKick * Mathf.Deg2Rad), ForceMode.VelocityChange);
            }
            // The blast hits the water off the side and sends rings out
            if (wake != null && blastWaveHeight > 0f)
            {
                Vector3 flat = new Vector3(c.Direction.x, 0f, c.Direction.z).normalized;
                wake.AddWaveRing(muzzle + flat * blastReach, flat, blastWaveHeight, blastWavelength, blastWaveBias);
            }

            Fired?.Invoke(c);
        }

        void LateUpdate()
        {
            if (active == 0) return;
            using var _ = PerfTimer.Measure("Cannons");
            float now = Time.time;
            for (int i = 0; i < cannons.Length; i++)
            {
                if (!animating[i]) continue;
                var gun = cannons[i].gun;
                float age = now - firedAt[i];
                if (age >= CycleTime || gun == null)
                {
                    if (gun != null) { gun.localPosition = Vector3.zero; gun.localRotation = Quaternion.identity; }
                    animating[i] = false;
                    active--;
                    continue;
                }
                float back; // 0 = run out (firing position), 1 = fully in
                if (age < recoilTime)
                {
                    float u = age / recoilTime;
                    back = 1f - (1f - u) * (1f - u) * (1f - u);   // fast at first, the rope brakes it
                }
                else if (age < recoilTime + restTime)
                {
                    // The breeching rope snubs it: a small rebound forward, then still
                    float u = (age - recoilTime) / restTime;
                    back = 1f - 0.06f * Mathf.Sin(Mathf.PI * Mathf.Min(1f, u * 3f));
                }
                else
                {
                    float u = (age - recoilTime - restTime) / runOutTime;
                    back = 1f - u * u * (3f - 2f * u);              // hauled out by the tackles
                }
                // The muzzle jumps at the shot and settles back as the gun runs in
                float jump = muzzleJump * recoilScale[i] * (age < 0.03f ? age / 0.03f : Mathf.Exp(-(age - 0.03f) / 0.12f));
                gun.localPosition = new Vector3(0f, 0f, -back * recoilDistance * recoilScale[i]);
                gun.localRotation = Quaternion.Euler(-jump, 0f, 0f);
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
