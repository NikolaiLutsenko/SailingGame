using SailingGame.Ocean;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Floats the ship on the FFT ocean: a grid of buoyancy points along the hull bottom.
    /// Each point is pushed up proportionally to how deep it is under the water surface,
    /// and its vertical motion is damped. Gives heave, roll and pitch on the waves.
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(ShipHull))]
    public class ShipBuoyancy : MonoBehaviour
    {
        const float WaterDensity = 1025f;

        [Tooltip("Points along the length")]
        [Range(2, 12)] public int stations = 6;
        [Tooltip("Points across the beam (odd number includes the centerline)")]
        [Range(1, 5)] public int pointsAcross = 3;
        [Tooltip("Fraction of the bounding rectangle covered by the waterplane")]
        [Range(0.4f, 1f)] public float waterplaneCoefficient = 0.72f;

        [Header("Behaviour")]
        [Tooltip("0 = bouncy, 1 = critically damped")]
        [Range(0f, 1f)] public float damping = 0.35f;
        [Tooltip("Horizontal water resistance (keeps the ship from drifting)")]
        public float horizontalDrag = 0.4f;
        public float angularDrag = 0.5f;
        [Tooltip("How many wave cascades the hull feels. 1 = only long waves (> ~15 m): a 40 m hull rides over short chop")]
        [Range(1, 3)] public int cascadesFelt = 1;
        [Tooltip("How much the ship rolls with the waves: 1 = each side feels its own water height, " +
                 "0 = both sides feel the average (no rolling from waves). The ship still rights itself and heels from other pushes")]
        [Range(0f, 1f)] public float waveRollResponse = 0.4f;   // the scene's; in play SeaTune.RollFromWaves (RealSea 0.6, #164)
        [Tooltip("Centre of mass height relative to the waterline (negative = below)")]
        public float centerOfMassBelowWaterline = 1.8f;
        [Tooltip("Each point's push acts at the middle of its submerged column measured along the ship's own up, so when the ship " +
                 "heels the centre of buoyancy moves toward the low side, as in a real hull. Off = straight up from the keel point: " +
                 "the keel swings to the high side and takes the push with it, which in a deep hull (keel far below the centre of " +
                 "mass) eats nearly all the stability and lets the ship lie down in a hard turn")]
        public bool buoyancyFollowsHeel = false;

        [Header("Waves and speed (MECHANICS.md M8.2)")]
        [Tooltip("A wave slope under the hull pushes the ship down it: climbing a wave face slows her, running down it speeds her " +
                 "up. Acceleration = -g × slope of the water along the hull × this (1 = the water pressure of a long wave)")]
        [Range(0f, 2f)] public float waveSlopePush = 1f;
        [Tooltip("The bow buried in a wave above her own waterline brakes her: acceleration = this × metres of water above the " +
                 "bow's waterline × speed ahead (1/(m·s)). Head seas cost speed, a calm sea nothing")]
        public float bowBuryDrag = 0.05f;
        [Tooltip("At most this much braking or pushing from the waves, m/s²")]
        public float maxWaveAcceleration = 2.5f;

        [Header("Debug")]
        public bool drawGizmos = true;

        Rigidbody rb;
        ShipHull hull;
        Vector3[] localPoints;
        float pointArea;      // waterplane area represented by each point
        float pointDamping;   // N per (m/s) per point
        float[] waterAt;      // per point, this step
        Vector3[] worldAt;

        /// <summary>Waves' push along the bow now, m/s² (− = slowing her): wave slope + bow buried in a wave.</summary>
        public float WaveAcceleration { get; private set; }
        /// <summary>Metres of water above the bow's own waterline now (0 = the bow rides clear).</summary>
        public float BowBuried { get; private set; }
        /// <summary>Metres of water over the buoyancy points (at the keel), their mean, unclamped, this step — what she floats
        /// in, waves and all; design draft when she floats as built (read only: the "sits low" diagnostic, ShipDamage, M3.5).</summary>
        public float MeanSubmergence { get; private set; }
        /// <summary>#164 (M8.13): the water's own velocity under her, horizontal, m/s — the long waves' orbital flow, the mean
        /// at her stations' centres along the keel (shorter waves cancel over her length), × SeaTune.WaterFlow. Her drag
        /// (rb.linearDamping, here) and keel and way (ShipHelmControl) work against her speed through it.</summary>
        public Vector3 WaterFlow { get; private set; }
        /// <summary>#164 (M8.14): how fast the water's flow across her turns her, rad/s (+ = to starboard, as Unity's yaw):
        /// the change of the flow across her, bow to stern, per metre along the keel. ShipHelmControl takes a little of it.</summary>
        public float WaterYawRate { get; private set; }

        // The heavy hull (M8.9): added heave mass share Ca / (1 + Ca)
        float liftRest;   // slow mean of the push off the weights she is known to carry, N
        float heaveCritical;   // 2√(k m): critical heave damping without added mass, N·s/m (#164: the share and the added mass live, SeaTune)
        ShipDamage loads;
        ShipMasts wrecks;
        float smoothAlong;    // m: the water is read this far fore and aft of each point too
        // #164 (M8.11): how fast the water rises at each point as she meets it, m/s — the point damping acts on her speed
        // against it, not against the world. Taken over the time between two new fields of the sea (the field changes
        // once a frame, the physics may step more often), then smoothed
        float[] waterRate, waterAnchor;
        float anchorTime = -1f, anchorOceanTime = float.NaN;
        const float WaterRateSmooth = 0.15f, WaterRateMax = 6f;

        /// <summary>Metacentric height of this model, m, after the centre of mass is raised (M8.9; ShipMasts' roll stiffness, the log).</summary>
        public float MetacentricHeight { get; private set; }

        void Awake()
        {
            rb = GetComponent<Rigidbody>();
            hull = GetComponent<ShipHull>();
            Setup();
        }

        void OnValidate()
        {
            if (Application.isPlaying && rb != null) Setup();
        }

        void Setup()
        {
            hull = GetComponent<ShipHull>();
            if (hull.Length < 3f || hull.Draft < 0.3f)
            {
                Debug.LogWarning($"{name}: hull measurement looks wrong (length {hull.Length:F1} m, draft {hull.Draft:F1} m). " +
                                 "Buoyancy disabled, ship frozen.", this);
                rb.isKinematic = true;
                localPoints = null;
                return;
            }
            BuildPoints();

            float length = hull.Length;
            float beam = 0f;
            foreach (float w in hull.halfWidths) beam = Mathf.Max(beam, w * 2f);
            float waterplaneArea = waterplaneCoefficient * length * Mathf.Max(beam, 1f);

            // Mass chosen so the ship floats exactly at its design waterline
            float mass = WaterDensity * waterplaneArea * hull.Draft;
            rb.mass = mass;
            rb.useGravity = true;
            // The arena's roll seed without a picture (M20.12): no smoothing between physics steps — the smoothed pose, which
            // the logic reads in Update, depends on how far the game clock is ahead of the physics clock, and that drifts
            // with the copy's age (the twins' aim differed in the sixth digit)
            rb.interpolation = SailingGame.Core.Looks.Off && SailingGame.Core.BattleRng.Quantum > 0.0 ? RigidbodyInterpolation.None : RigidbodyInterpolation.Interpolate;
            rb.linearDamping = horizontalDrag;
            rb.angularDamping = angularDrag;

            float cz = (hull.zMin + hull.zMax) * 0.5f;
            pointArea = waterplaneArea / localPoints.Length;
            SetupMass(mass, beam, length, cz);
        }

        /// <summary>
        /// Metacentric height of this model, m: the points' own waterplane moment (Σ area × across²) over the displaced
        /// volume, plus how far the centre of mass lies under the points' push (half the draft under the waterline; the
        /// push follows the heel) — less the keel's swing when it does not. As the physics really rights her.
        /// </summary>
        float Metacentric(float comBelow, float waterplaneArea)
        {
            float moment = 0f;
            foreach (var p in localPoints) { float s = p.x - hull.centerX; moment += pointArea * s * s; }
            float bm = moment / Mathf.Max(waterplaneArea * hull.Draft, 1e-3f);
            return bm + (buoyancyFollowsHeel ? comBelow - hull.Draft * 0.5f : comBelow - hull.Draft);
        }

        /// <summary>
        /// The heavy hull (M8.9, since 2026-12-13; was: the centre of mass at the scene's centerOfMassBelowWaterline, roll
        /// gyration 0.35 B, no added mass): the centre of mass halfway up to the waterline (not above a metacentric height
        /// of RealSea.MinMetacentricHeight × beam), roll gyration 0.45 B, the water's added mass (roll inertia +20%, heave
        /// mass and pitch inertia +80%), and the point damping × √1.8, so the damping ratio of heave and pitch stays as it
        /// was (roll's grows). The added heave mass is a force at the centre of mass each step (FixedUpdate); roll and pitch
        /// take it in the inertia tensor.
        /// </summary>
        void SetupMass(float mass, float beam, float length, float cz)
        {
            float waterplaneArea = pointArea * localPoints.Length;
            float below = centerOfMassBelowWaterline * SailingGame.Core.RealSea.CenterOfMassDepth;
            float gmMin = SailingGame.Core.RealSea.MinMetacentricHeight * Mathf.Max(beam, 1f);
            float gm = Metacentric(below, waterplaneArea);
            if (gm < gmMin) below += gmMin - gm;   // GM grows metre for metre with the depth of the centre of mass
            below = Mathf.Min(below, centerOfMassBelowWaterline);
            MetacentricHeight = Metacentric(below, waterplaneArea);
            rb.centerOfMass = new Vector3(hull.centerX, hull.waterlineY - below, cz);

            float addRoll = 1f + SailingGame.Core.RealSea.AddedRoll, addHP = 1f + SailingGame.Core.RealSea.AddedHeavePitch;
            float kRoll = SailingGame.Core.RealSea.RollGyration * beam, kPitch = 0.25f * length, kYaw = 0.27f * length;
            rb.inertiaTensor = new Vector3(mass * kPitch * kPitch * addHP, mass * kYaw * kYaw, mass * kRoll * kRoll * addRoll);
            rb.inertiaTensorRotation = Quaternion.identity;
            liftRest = 0f;
            loads = GetComponent<ShipDamage>();
            wrecks = GetComponent<ShipMasts>();

            float stiffness = WaterDensity * Physics.gravity.magnitude * waterplaneArea;
            heaveCritical = 2f * Mathf.Sqrt(stiffness * mass);
            smoothAlong = length * SailingGame.Core.RealSea.WaterSmoothing * 0.5f;

            float g = Physics.gravity.magnitude;
            float rollK = mass * g * Mathf.Max(MetacentricHeight, 0.01f);
            float pitchMoment = 0f;
            foreach (var p in localPoints) { float z = p.z - cz; pitchMoment += pointArea * z * z; }
            float pitchK = WaterDensity * g * pitchMoment + mass * g * (buoyancyFollowsHeel ? below - hull.Draft * 0.5f : below - hull.Draft);
            float tRoll = 2f * Mathf.PI * Mathf.Sqrt(mass * kRoll * kRoll * addRoll / rollK);
            float tPitch = pitchK > 0f ? 2f * Mathf.PI * Mathf.Sqrt(mass * kPitch * kPitch * addHP / pitchK) : 0f;
            float tHeave = 2f * Mathf.PI * Mathf.Sqrt(mass * (1f + SailingGame.Core.RealSea.AddedHeave) / stiffness);
            if (!SailingGame.Core.Looks.Off) Debug.Log($"[Buoyancy] {name}: M8.9 — centre of mass {below:F2} m under the waterline (scene {centerOfMassBelowWaterline:F2}), " +
                      $"GM {MetacentricHeight:F2} m, periods roll {tRoll:F1} s, pitch {tPitch:F1} s, heave {tHeave:F1} s");
        }

        void BuildPoints()
        {
            int nz = Mathf.Max(2, stations), nx = Mathf.Max(1, pointsAcross);
            localPoints = new Vector3[nz * nx];
            int k = 0;
            for (int i = 0; i < nz; i++)
            {
                float t = (i + 0.5f) / nz;
                float z = Mathf.Lerp(hull.zMin, hull.zMax, t);
                float halfWidth = hull.HalfWidthAt(z);
                for (int j = 0; j < nx; j++)
                {
                    float s = nx == 1 ? 0f : Mathf.Lerp(-1f, 1f, j / (float)(nx - 1));
                    localPoints[k++] = new Vector3(hull.centerX + s * halfWidth * 0.85f, hull.keelY, z);
                }
            }
        }

        void FixedUpdate()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Buoyancy");
            var ocean = OceanFFT.Instance;
            if (ocean == null || localPoints == null) return;

            float g = Physics.gravity.magnitude;
            float maxDepth = hull.deckY - hull.keelY + 2f;
            int n = localPoints.Length;
            if (waterAt == null || waterAt.Length != n) { waterAt = new float[n]; worldAt = new Vector3[n]; waterRate = new float[n]; waterAnchor = new float[n]; anchorTime = -1f; }
            for (int i = 0; i < n; i++)
            {
                worldAt[i] = transform.TransformPoint(localPoints[i]);
                waterAt[i] = ocean.GetWaterHeight(worldAt[i], cascadesFelt);
            }
            // RealSea (M8.9): each point feels the water averaged over ~L/6 along the hull (weights ¼ ½ ¼ at −L/12, 0, +L/12):
            // waves much shorter than that hardly rock her
            if (smoothAlong > 0f)
            {
                Vector3 along = transform.forward;
                along.y = 0f;
                if (along.sqrMagnitude > 1e-4f)
                {
                    along = along.normalized * smoothAlong;
                    for (int i = 0; i < n; i++)
                        waterAt[i] = 0.5f * waterAt[i] + 0.25f * (ocean.GetWaterHeight(worldAt[i] - along, cascadesFelt) +
                                                                  ocean.GetWaterHeight(worldAt[i] + along, cascadesFelt));
                }
            }
            // Less rolling from waves: across each station, the sides feel partly the station's average water height
            int across = Mathf.Max(1, pointsAcross);
            float rollResponse = SeaTune.RollFromWaves;
            if (across > 1 && rollResponse < 1f)
                for (int s0 = 0; s0 + across <= n; s0 += across)
                {
                    float mean = 0f;
                    for (int j = 0; j < across; j++) mean += waterAt[s0 + j];
                    mean /= across;
                    for (int j = 0; j < across; j++) waterAt[s0 + j] = Mathf.Lerp(mean, waterAt[s0 + j], rollResponse);
                }

            WaterRates(ocean.OceanTime, n);
            FlowUnder(ocean, across);

            float sub = 0f;
            for (int i = 0; i < n; i++) sub += waterAt[i] - worldAt[i].y;
            MeanSubmergence = sub / Mathf.Max(n, 1);
            // #164: heave damping and added mass from SeaTune (RealSea 0.45 / 0.4; were the scene's 0.35 and 0.8)
            float addedHeave = Mathf.Max(0f, SeaTune.AddedHeave);
            float heaveAddedShare = addedHeave / (1f + addedHeave);
            pointDamping = SeaTune.HeaveDamping * heaveCritical * Mathf.Sqrt(1f + addedHeave) / n;
            float lift = 0f, wet = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector3 wp = worldAt[i];
                float water = waterAt[i];
                float depth = Mathf.Clamp(water - wp.y, 0f, maxDepth);
                if (depth <= 0f) continue;

                float buoyancy = WaterDensity * g * pointArea * depth;
                // Apply at the centre of the submerged water column, not at the keel:
                // pushing from below the centre of mass would act like an inverted pendulum and capsize the ship.
                Vector3 applyAt = buoyancyFollowsHeel ? wp + transform.up * (depth * 0.5f) : new Vector3(wp.x, wp.y + depth * 0.5f, wp.z);
                float vy = rb.GetPointVelocity(applyAt).y;
                // #164: against her speed through the water rising or falling there (was: against the world — she lagged
                // the wave and hung in the air off its crest)
                float drag = -pointDamping * (vy - SailingGame.Core.RealSea.DampingWaterShare * waterRate[i]);
                rb.AddForceAtPosition(new Vector3(0f, buoyancy + drag, 0f), applyAt, ForceMode.Force);
                lift += buoyancy + drag;
                wet += Mathf.Min(depth, hull.Draft);
            }
            // RealSea (M8.9): the water's added mass in heave, (m + Ca·m)·a = F − W, taken as the share Ca / (1 + Ca) of the
            // water's vertical force off its slow mean turned back at the centre of mass (no torque; no feedback of the
            // acceleration, so stable at any step). Off the weight she carries, known each step — her own, water in the hold
            // (ShipDamage.WaterVolume), lost buoyancy foundering, wrecks over the side (ShipMasts.WreckLoad) — plus a slow mean
            // (RealSea.AddedMassMean s) of whatever else is left, so she floats and settles where she did. 2026-12-13: the
            // reference was the slow mean of the whole push; with water coming in steadily it lagged and the term pulled
            // her down (0.48 m deeper at 0.08 m/s of settling, the "sits low" lines in rs_on)
            if (heaveAddedShare > 0f)
            {
                float carried = rb.mass * g;
                if (loads != null) carried += WaterDensity * g * loads.WaterVolume + loads.FounderLoad;
                if (wrecks != null) carried += wrecks.WreckLoad;
                liftRest += (lift - carried - liftRest) * (1f - Mathf.Exp(-Time.fixedDeltaTime / SailingGame.Core.RealSea.AddedMassMean));
                // #164: the added mass is the water round her wet hull — as she comes out of it, it goes (was: all of it out
                // of the water too, so off a crest she fell at g / 1.8)
                float wetShare = Mathf.Clamp01(wet / Mathf.Max(n * hull.Draft, 1e-3f) / SailingGame.Core.RealSea.AddedMassWetFull);
                rb.AddForceAtPosition(Vector3.up * (-heaveAddedShare * wetShare * (lift - carried - liftRest)), rb.worldCenterOfMass, ForceMode.Force);
            }

            WavesAlong(g, across);
        }

        /// <summary>
        /// #164 (M8.13): the water's flow under her (<see cref="WaterFlow"/>), and her drag made against it: Unity's linear
        /// damping takes d·v off each step, so d·flow is given back — her horizontal drag is d·(v − flow).
        /// </summary>
        void FlowUnder(OceanFFT ocean, int across)
        {
            int n = localPoints.Length, nz = n / across;
            float share = SeaTune.WaterFlow;
            WaterYawRate = 0f;
            if (share <= 0f || nz < 1) { WaterFlow = Vector3.zero; return; }
            Vector3 fwd = transform.forward; fwd.y = 0f;
            fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
            Vector3 sum = Vector3.zero;
            float ms = 0f, mu = 0f, cov = 0f, var = 0f;
            for (int k = 0; k < nz; k++)
            {
                Vector3 c = Vector3.zero;
                for (int j = 0; j < across; j++) c += worldAt[k * across + j];
                c /= across;
                Vector3 w = ocean.GetWaterVelocity(c);
                sum += w;
                // The flow across her against the station's place along her (least squares: its slope is the water's turn)
                float s = Vector3.Dot(c, fwd), u = Vector3.Dot(w, right);
                ms += s; mu += u; cov += s * u; var += s * s;
            }
            if (nz > 1)
            {
                ms /= nz; mu /= nz;
                float v = var / nz - ms * ms;
                if (v > 1f) WaterYawRate = (cov / nz - ms * mu) / v * share;
            }
            sum *= share / nz;
            sum.y = 0f;
            WaterFlow = sum;
            if (sum != Vector3.zero) rb.AddForce(sum * rb.linearDamping, ForceMode.Acceleration);
        }

        /// <summary>
        /// #164: how fast the water rises at each point as she moves through it (m/s), from the heights read at the last new
        /// field of the sea and this one, smoothed over WaterRateSmooth s.
        /// </summary>
        void WaterRates(float oceanTime, int n)
        {
            float now = Time.fixedTime;
            if (anchorTime < 0f || now - anchorTime > 1f)
            {
                for (int i = 0; i < n; i++) { waterAnchor[i] = waterAt[i]; waterRate[i] = 0f; }
                anchorTime = now; anchorOceanTime = oceanTime;
                return;
            }
            if (oceanTime == anchorOceanTime || now <= anchorTime) return;   // the same field: wait for the next one
            float span = now - anchorTime;
            float keep = Mathf.Exp(-span / WaterRateSmooth);
            for (int i = 0; i < n; i++)
            {
                float raw = Mathf.Clamp((waterAt[i] - waterAnchor[i]) / span, -WaterRateMax, WaterRateMax);
                waterRate[i] = raw + (waterRate[i] - raw) * keep;
                waterAnchor[i] = waterAt[i];
            }
            anchorTime = now; anchorOceanTime = oceanTime;
        }

        /// <summary>
        /// The waves act on the speed too (M8.2): the water's slope along the hull pushes her down it (Froude–Krylov: on a
        /// long wave a floating body feels g × slope), and a bow buried in a wave above her waterline brakes her (green water,
        /// slamming). Uses the water heights buoyancy has just sampled (the long waves only).
        /// </summary>
        void WavesAlong(float g, int across)
        {
            int n = localPoints.Length, nz = n / across;
            WaveAcceleration = 0f; BowBuried = 0f;
            if (nz < 2) return;
            float bowSign = hull.bowSign >= 0f ? 1f : -1f;
            Vector3 bow = transform.forward * bowSign;
            bow.y = 0f;
            if (bow.sqrMagnitude < 1e-4f) return;
            bow.Normalize();

            // Slope of the water along the bow: a least-squares line through each station's mean water height
            float ms = 0f, mh = 0f;
            for (int k = 0; k < nz; k++)
            {
                float h = 0f, sAlong = 0f;
                for (int j = 0; j < across; j++) { h += waterAt[k * across + j]; sAlong += Vector3.Dot(worldAt[k * across + j], bow); }
                ms += sAlong / across; mh += h / across;
            }
            ms /= nz; mh /= nz;
            float cov = 0f, var = 0f;
            for (int k = 0; k < nz; k++)
            {
                float h = 0f, sAlong = 0f;
                for (int j = 0; j < across; j++) { h += waterAt[k * across + j]; sAlong += Vector3.Dot(worldAt[k * across + j], bow); }
                float ds = sAlong / across - ms;
                cov += ds * (h / across - mh); var += ds * ds;
            }
            float slope = var > 1e-3f ? Mathf.Clamp(cov / var, -0.5f, 0.5f) : 0f;   // + = the water rises toward the bow
            float accel = -g * slope * waveSlopePush;

            // The bow station: water above her own waterline there
            int bowStation = bowSign > 0f ? nz - 1 : 0;
            float water = 0f, keel = 0f;
            for (int j = 0; j < across; j++) { water += waterAt[bowStation * across + j]; keel += worldAt[bowStation * across + j].y; }
            water /= across; keel /= across;
            BowBuried = Mathf.Max(0f, water - (keel + hull.Draft));
            float ahead = Vector3.Dot(rb.linearVelocity, bow);
            if (ahead > 0f) accel -= bowBuryDrag * BowBuried * ahead;

            WaveAcceleration = Mathf.Clamp(accel, -maxWaveAcceleration, maxWaveAcceleration);
            if (WaveAcceleration != 0f) rb.AddForce(bow * WaveAcceleration, ForceMode.Acceleration);
        }

        void OnDrawGizmosSelected()
        {
            if (!drawGizmos) return;
            if (!Application.isPlaying)
            {
                hull = GetComponent<ShipHull>();
                if (hull == null) return;
                BuildPoints();
            }
            if (localPoints == null) return;
            Gizmos.color = Color.cyan;
            foreach (var lp in localPoints) Gizmos.DrawSphere(transform.TransformPoint(lp), 0.35f);
        }
    }
}
