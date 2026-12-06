using SailingGame.Ocean;
using UnityEngine;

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

        void OnEnable()
        {
            Instance = this;
            seedOffset = (GetInstanceID() & 0xFFFF) * 0.137f;
            Evaluate(0f);
            PushToOcean(force: true);
        }

        void OnDisable()
        {
            if (Instance == this) Instance = null;
        }

        void OnValidate()
        {
            Evaluate(Application.isPlaying ? Time.time : 0f);
            PushToOcean(force: true);
        }

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Wind");
            Evaluate(Application.isPlaying ? Time.time : 0f);
            PushToOcean(force: false);
        }

        void Evaluate(float t)
        {
            // Perlin noise centred on 0, roughly -1..1
            float N(float x, float y) => (Mathf.PerlinNoise(x, y) - 0.5f) * 2f;

            MeanDirection = baseDirection + N(t / driftPeriod, seedOffset) * directionDrift;
            float gust = N(t / gustPeriod, seedOffset + 17.3f) * 0.7f + N(t / (gustPeriod * 0.3f), seedOffset + 41.9f) * 0.3f;
            Speed = Mathf.Max(0f, baseSpeed * (1f + gust * gustStrength));
            Direction = Mathf.Repeat(MeanDirection + N(t / gustPeriod, seedOffset + 73.1f) * gustVeer, 360f);
        }

        void PushToOcean(bool force)
        {
            if (!driveOcean) return;
            var ocean = OceanFFT.Instance != null ? OceanFFT.Instance : FindAnyObjectByType<OceanFFT>();
            if (ocean == null) return;
            float dirDelta = Mathf.Abs(Mathf.DeltaAngle(ocean.windDirection, MeanDirection));
            float speedDelta = Mathf.Abs(ocean.windSpeed - baseSpeed);
            if (force || dirDelta > oceanDirectionThreshold || speedDelta > oceanSpeedThreshold)
                ocean.SetWind(Mathf.Repeat(MeanDirection, 360f), Mathf.Max(baseSpeed, 0.5f));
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

        public static Vector3 DirToVector(float degrees)
        {
            float r = degrees * Mathf.Deg2Rad;
            return new Vector3(Mathf.Sin(r), 0f, Mathf.Cos(r));
        }
    }
}
