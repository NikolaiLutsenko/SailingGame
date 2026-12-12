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
        [Range(0f, 1f)] public float waveRollResponse = 0.4f;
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
            rb.centerOfMass = new Vector3(hull.centerX, hull.waterlineY - centerOfMassBelowWaterline, cz);

            // Inertia from typical radii of gyration of a ship
            float kRoll = 0.35f * beam, kPitch = 0.25f * length, kYaw = 0.27f * length;
            rb.inertiaTensor = new Vector3(mass * kPitch * kPitch, mass * kYaw * kYaw, mass * kRoll * kRoll);
            rb.inertiaTensorRotation = Quaternion.identity;

            pointArea = waterplaneArea / localPoints.Length;
            float stiffness = WaterDensity * Physics.gravity.magnitude * waterplaneArea; // N per m of sinkage
            float criticalDamping = 2f * Mathf.Sqrt(stiffness * mass);
            pointDamping = damping * criticalDamping / localPoints.Length;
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
            if (waterAt == null || waterAt.Length != n) { waterAt = new float[n]; worldAt = new Vector3[n]; }
            for (int i = 0; i < n; i++)
            {
                worldAt[i] = transform.TransformPoint(localPoints[i]);
                waterAt[i] = ocean.GetWaterHeight(worldAt[i], cascadesFelt);
            }
            // Less rolling from waves: across each station, the sides feel partly the station's average water height
            int across = Mathf.Max(1, pointsAcross);
            if (across > 1 && waveRollResponse < 1f)
                for (int s0 = 0; s0 + across <= n; s0 += across)
                {
                    float mean = 0f;
                    for (int j = 0; j < across; j++) mean += waterAt[s0 + j];
                    mean /= across;
                    for (int j = 0; j < across; j++) waterAt[s0 + j] = Mathf.Lerp(mean, waterAt[s0 + j], waveRollResponse);
                }

            float sub = 0f;
            for (int i = 0; i < n; i++) sub += waterAt[i] - worldAt[i].y;
            MeanSubmergence = sub / Mathf.Max(n, 1);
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
                float drag = -pointDamping * vy;
                rb.AddForceAtPosition(new Vector3(0f, buoyancy + drag, 0f), applyAt, ForceMode.Force);
            }

            WavesAlong(g, across);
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
