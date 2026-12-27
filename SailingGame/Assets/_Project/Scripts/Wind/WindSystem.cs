using SailingGame.Ocean;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.Wind
{
    /// <summary>
    /// The single source of wind for the whole game.
    /// Mean wind (direction + speed) slowly drifts; gusts change the speed second to second.
    /// The ocean spectrum follows only the mean wind, and only when it changes noticeably
    /// (rebuilding the spectrum every frame would be expensive and make the waves jump).
    /// </summary>
    [ExecuteAlways]
    [DefaultExecutionOrder(-200)]
    public class WindSystem : MonoBehaviour
    {
        [Header("Mean wind")]
        [Tooltip("Direction the wind blows TOWARD, degrees (0 = +Z, 90 = +X). Same convention as the ocean")]
        [Range(0f, 360f)] public float baseDirection = 30f;
        [Tooltip("Mean wind speed, m/s. ~5 light, ~7 moderate, ~10 fresh breeze, ~20 storm")]
        [Range(0f, 30f)] public float baseSpeed = 7f;

        [Header("Slow drift")]
        [Tooltip("How far the direction wanders from the base, degrees")]
        [Range(0f, 45f)] public float directionDrift = 8f;
        [Tooltip("Typical time of one drift swing, seconds")]
        [Min(10f)] public float driftPeriod = 240f;

        [Header("Gusts")]
        [Tooltip("Gust strength as a fraction of the speed")]
        [Range(0f, 0.6f)] public float gustStrength = 0.2f;
        [Tooltip("Typical length of a gust, seconds")]
        [Min(1f)] public float gustPeriod = 12f;
        [Tooltip("Gusts also veer the wind a little, degrees")]
        [Range(0f, 20f)] public float gustVeer = 4f;

        [Header("Gust puffs")]
        [Tooltip("Local puffs of stronger wind that fly over the water with the wind and hit the sails one after another. " +
                 "Extra wind in a puff, fraction of the speed")]
        [Range(0f, 1f)] public float puffStrength = 0.35f;
        [Tooltip("Size of a puff along the wind, m")]
        public float puffLength = 28f;
        [Tooltip("Size of a puff across the wind, m")]
        public float puffWidth = 40f;
        [Tooltip("How much of the sea is inside a puff at any moment (0..1)")]
        [Range(0f, 1f)] public float puffCoverage = 0.35f;

        [Header("Ocean")]
        [Tooltip("Drive the ocean spectrum from this wind")]
        public bool driveOcean = true;
        [Tooltip("Rebuild the waves only when the mean direction changes by more than this, degrees")]
        [Range(1f, 90f)] public float oceanDirectionThreshold = 20f;
        [Tooltip("Rebuild the waves only when the mean speed changes by more than this, m/s")]
        [Range(0.1f, 10f)] public float oceanSpeedThreshold = 1.5f;

        public static WindSystem Instance { get; private set; }

        /// <summary>Current direction the wind blows toward, degrees (drift + gust veer).</summary>
        public float Direction { get; private set; }
        /// <summary>Current wind speed including gusts, m/s.</summary>
        public float Speed { get; private set; }
        /// <summary>Mean direction (drift only, no gusts), degrees.</summary>
        public float MeanDirection { get; private set; }

        /// <summary>Unit horizontal vector the wind blows toward.</summary>
        public Vector3 DirectionVector => DirToVector(Direction);
        /// <summary>Wind velocity, m/s (horizontal).</summary>
        public Vector3 Velocity => DirectionVector * Speed;

        float seedOffset;

        Vector3 carried;   // by the scene's zero (SceneZero): the puffs stay where they were
        void Carry(Vector3 by) => carried += by;

        void OnEnable()
        {
            World.SceneZero.Moved += Carry;
            Instance = this;
            seedOffset = (GetInstanceID() & 0xFFFF) * 0.137f;
            Evaluate(0f);
            PushToOcean(force: true);
        }

        void OnDisable()
        {
            World.SceneZero.Moved -= Carry;
            if (Instance == this) Instance = null;
        }

        void OnValidate()
        {
            Evaluate(Application.isPlaying ? Time.time - clockZero : 0f);
            PushToOcean(force: true);
        }

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Wind");
            Evaluate(Application.isPlaying ? Time.time - clockZero : 0f);
            PushToOcean(force: false);
        }

        void Evaluate(float t)
        {
            // Perlin noise centred on 0, roughly -1..1
            float N(float x, float y) => (Mathf.PerlinNoise(x, y) - 0.5f) * 2f;

            MeanDirection = baseDirection + N(t / driftPeriod + driftShift, seedOffset) * directionDrift;
            float gust = N(t / gustPeriod + gustShift, seedOffset + 17.3f) * 0.7f + N(t / (gustPeriod * 0.3f) + gustShift / 0.3f, seedOffset + 41.9f) * 0.3f;
            Speed = Mathf.Max(0f, baseSpeed * (1f + gust * gustStrength));
            Direction = Mathf.Repeat(MeanDirection + N(t / gustPeriod + gustShift, seedOffset + 73.1f) * gustVeer, 360f);
        }

        float clockZero;
        // what Move's changes of the periods and the speed have put the courses on by; 0 while the weather stands
        float driftShift, gustShift, puffShift;

        /// <summary>
        /// The mean wind a small step further (the career's weather, M17.19): the drift, the gusts and the puffs go on from
        /// where they are, the waves are rebuilt only past the thresholds.
        /// </summary>
        public void Move(in Weather.WeatherSnapshot to)
        {
            float t = Application.isPlaying ? Time.time - clockZero : 0f;
            driftShift += t / driftPeriod - t / to.driftPeriod;
            gustShift += t / gustPeriod - t / to.gustPeriod;
            puffShift += (to.windSpeed - baseSpeed) * t;
            directionDrift = to.directionDrift;
            driftPeriod = to.driftPeriod;
            gustStrength = to.gustStrength;
            gustPeriod = to.gustPeriod;
            gustVeer = to.gustVeer;
            puffStrength = to.puffStrength;
            puffCoverage = to.puffCoverage;
            baseDirection = Mathf.Repeat(to.windDirection, 360f);
            baseSpeed = Mathf.Max(0f, to.windSpeed);
        }

        /// <summary>
        /// The drift and the gusts start their course from now (M20.10, the arena's weather seed): without it they run on the
        /// game's clock, and the same battle in two copies of the game got another wind course (start 0–8° apart).
        /// </summary>
        /// <remarks>
        /// Also the course's own offset in the noise: from <paramref name="seed"/> (the weather's), else from the object's
        /// name — not the instance id, which Unity gives anew in every run of the player (issue 96: the same battle in two
        /// copies must get the same course, M20.12). Called only with the arena's weather seed; the game keeps the id's.
        /// </remarks>
        public void RestartClock(int seed = 0)
        {
            clockZero = Application.isPlaying ? Time.time : 0f;
            driftShift = gustShift = puffShift = 0f;
            seedOffset = ((seed != 0 ? seed : SailingGame.Core.BattleRng.Key(name)) & 0xFFFF) * 0.137f;
            Evaluate(0f);
        }

        /// <summary>A new mean wind (a new battle): direction it blows toward and speed; the waves are rebuilt for it.</summary>
        public void SetBase(float direction, float speed)
        {
            baseDirection = Mathf.Repeat(direction, 360f);
            baseSpeed = Mathf.Max(0f, speed);
            Evaluate(Application.isPlaying ? Time.time - clockZero : 0f);
            PushToOcean(force: true);
        }

        internal void RefreshOcean() => PushToOcean(force: true);

        /// <summary>The career's sea is this long behind the wind, s of the game.</summary>
        const float SeaFollows = 20f;
        float easedAt;
        internal static bool SweepStill;   // PerfSweep: the sea keeps its waves

        void PushToOcean(bool force)
        {
            if (!driveOcean) return;
            var ocean = OceanFFT.Instance != null ? OceanFFT.Instance : FindAnyObjectByType<OceanFFT>();
            if (ocean == null) return;
            var weather = Weather.WeatherSystem.Instance;
            if (!force && !OceanFFT.CpuSim && weather != null && (weather.Following || weather.Fixed))   // the career: the sea after the wind, smoothly (M8.16)
            {
                float dt = Time.time - easedAt;
                if (dt < 0.1f || SweepStill) return;
                easedAt = Time.time;
                ocean.Ease(Mathf.Repeat(MeanDirection, 360f), Mathf.Max(baseSpeed, 0.5f), baseDirection, 1f - Mathf.Exp(-Mathf.Min(dt, 0.5f) / SeaFollows));
                return;
            }
            float dirDelta = Mathf.Abs(Mathf.DeltaAngle(ocean.windDirection, MeanDirection));
            float speedDelta = Mathf.Abs(ocean.windSpeed - baseSpeed);
            if (force || dirDelta > oceanDirectionThreshold || speedDelta > oceanSpeedThreshold)
                ocean.SetWind(Mathf.Repeat(MeanDirection, 360f), Mathf.Max(baseSpeed, 0.5f), baseDirection);   // the swell keeps to the base (M8.11)
        }

        /// <summary>
        /// Angle between the bow and the direction the wind comes FROM, degrees 0..180
        /// (0 = head to wind, 90 = beam reach, 180 = dead downwind).
        /// </summary>
        public float TrueWindAngle(Vector3 bow)
        {
            bow.y = 0f;
            if (bow.sqrMagnitude < 1e-6f) return 0f;
            return Vector3.Angle(bow, -DirectionVector);
        }

        /// <summary>Same as TrueWindAngle, but signed: positive = wind from starboard (right).</summary>
        public float SignedTrueWindAngle(Vector3 bow)
        {
            bow.y = 0f;
            if (bow.sqrMagnitude < 1e-6f) return 0f;
            return Vector3.SignedAngle(bow, -DirectionVector, Vector3.up);
        }

        /// <summary>
        /// Local wind multiplier at a point (1 = the plain wind, up to 1 + puffStrength inside a puff).
        /// Puffs are a noise pattern carried by the wind, so neighbouring sails feel the same puff a moment apart.
        /// </summary>
        public float GustAt(Vector3 position)
        {
            if (puffStrength <= 0f) return 1f;
            position -= carried;
            // On the wind's own clock (0 in the game, where it is never restarted; the battle's with the arena's weather seed)
            float t = Application.isPlaying ? Time.time - clockZero : 0f;
            Vector3 dir = DirectionVector;
            float along = Vector3.Dot(position, dir) - baseSpeed * t + puffShift;
            float across = position.x * -dir.z + position.z * dir.x;
            float n = Mathf.PerlinNoise(along / Mathf.Max(puffLength, 1f) + seedOffset, across / Mathf.Max(puffWidth, 1f) + 91.7f) * 0.75f
                    + Mathf.PerlinNoise(along / Mathf.Max(puffLength * 0.4f, 1f), across / Mathf.Max(puffWidth * 0.4f, 1f) + seedOffset) * 0.25f;
            // Coverage sets how much of the noise is "inside" a puff; the edge is fairly sharp (a puff arrives as a hit)
            float threshold = Mathf.Lerp(0.72f, 0.38f, puffCoverage);
            float puff = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(threshold, threshold + 0.12f, n));
            return 1f + puffStrength * puff;
        }

        public static Vector3 DirToVector(float degrees)
        {
            float r = degrees * Mathf.Deg2Rad;
            return new Vector3(Mathf.Sin(r), 0f, Mathf.Cos(r));
        }
    }
}
