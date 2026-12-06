using UnityEngine;

namespace SailingGame.Wind
{
    /// <summary>
    /// Polar diagram of a ship: how fast it sails depending on the angle to the true wind.
    /// Shape is realistic for a square-rigger, but the "no-go" zone is a bit narrower than real
    /// (~48 degrees instead of ~65) so beating upwind is not frustrating.
    /// </summary>
    [CreateAssetMenu(menuName = "SailingGame/Sail Polar", fileName = "SailPolar")]
    public class SailPolar : ScriptableObject
    {
        [Tooltip("X: angle between the bow and the direction the wind comes FROM, degrees (0 = head to wind, 180 = dead downwind).\n" +
                 "Y: fraction of the best speed (0..1)")]
        public AnimationCurve speedByAngle = DefaultCurve();

        [Tooltip("Best boat speed as a fraction of the wind speed, before the speed limit kicks in")]
        [Range(0.1f, 1f)] public float speedToWindRatio = 0.7f;

        [Tooltip("Practical speed limit, m/s. Theoretical hull speed of a 39.6 m waterline is ~15 kn; a flat-bottomed " +
                 "archipelago frigate sailed worse, so 6 m/s (11.7 kn)")]
        [Min(0.5f)] public float maxSpeed = 6f;

        [Tooltip("Game speed multiplier on top of the realistic speeds above (realistic speeds feel too slow in a game)")]
        [Min(0.1f)] public float gameSpeedMultiplier = 2.5f;

        /// <summary>Target speed through the water, m/s, for a true wind angle (degrees, 0..180) and wind speed (m/s).</summary>
        public float TargetSpeed(float trueWindAngle, float windSpeed)
        {
            float fraction = Mathf.Clamp01(speedByAngle.Evaluate(Mathf.Abs(trueWindAngle)));
            // Smooth saturation instead of a hard clamp: speed grows with the wind, then levels off near hull speed
            float raw = fraction * speedToWindRatio * Mathf.Max(windSpeed, 0f);
            return maxSpeed * (float)System.Math.Tanh(raw / maxSpeed) * gameSpeedMultiplier;
        }

        /// <summary>Fraction of the best speed for a true wind angle, 0..1.</summary>
        public float Efficiency(float trueWindAngle) => Mathf.Clamp01(speedByAngle.Evaluate(Mathf.Abs(trueWindAngle)));

        public static AnimationCurve DefaultCurve()
        {
            var curve = new AnimationCurve(
                new Keyframe(0f, 0f),
                new Keyframe(42f, 0f),     // no-go zone: sails flog
                new Keyframe(50f, 0.2f),
                new Keyframe(60f, 0.5f),   // close-hauled
                new Keyframe(75f, 0.72f),
                new Keyframe(90f, 0.86f),  // beam reach
                new Keyframe(110f, 0.97f),
                new Keyframe(130f, 1f),    // broad reach: fastest for square sails
                new Keyframe(155f, 0.93f),
                new Keyframe(180f, 0.85f)  // running: rear sails blanket the front ones
            );
            for (int i = 0; i < curve.length; i++) curve.SmoothTangents(i, 0f);
            return curve;
        }

        public static SailPolar CreateDefault()
        {
            var polar = CreateInstance<SailPolar>();
            polar.name = "SailPolar (default)";
            return polar;
        }
    }
}
