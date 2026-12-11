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
        [Min(0.1f)] public float gameSpeedMultiplier = 3.2f;

        [Tooltip("Game rule: a ship always makes some way, even head to wind (fraction of the best speed); real ships stop there")]
        [Range(0f, 1f)] public float upwindMin = 0.3f;
        [Tooltip("... rising to this at 60° off the wind (close-hauled); beyond it the curve above takes over")]
        [Range(0f, 1f)] public float closeHauledMin = 0.45f;
        [Tooltip("Game rule: the sails always pull as if the wind were at least this, m/s (a dead calm would leave the " +
                 "ships standing; the weather's lowest state, Near calm, starts here)")]
        [Min(0f)] public float minDriveWind = 1.5f;

        /// <summary>Fraction of the best speed at a true wind angle: the curve, but never below the game's upwind floor.</summary>
        float Floor(float a) => a < 60f ? Mathf.Lerp(upwindMin, closeHauledMin, Mathf.SmoothStep(0f, 1f, a / 60f)) : 0f;

        /// <summary>Speed the sails give at this share of the wind's pull, m/s: grows with the wind, then levels off near hull speed.</summary>
        float Saturated(float fraction, float windSpeed)
        {
            float raw = fraction * speedToWindRatio * Mathf.Max(windSpeed, minDriveWind);
            return maxSpeed * (float)System.Math.Tanh(raw / maxSpeed) * gameSpeedMultiplier;
        }

        /// <summary>Target speed through the water, m/s, for a true wind angle (degrees, 0..180) and wind speed (m/s).</summary>
        public float TargetSpeed(float trueWindAngle, float windSpeed)
        {
            float a = Mathf.Abs(trueWindAngle);
            // 2026-12-11 (M7.2, the user's decision): the upwind floor is a share of the best speed in THIS wind (after the
            // hull-speed limit). It was a share of the wind's pull before the limit: in 11.5 m/s the limit flattened the
            // top, and "30%" head to wind came out as 7.3 m/s of 16.7 (44%), 9 m/s at 33° — the wind hardly seemed to matter
            return Mathf.Max(Saturated(Mathf.Clamp01(speedByAngle.Evaluate(a)), windSpeed), Floor(a) * Saturated(1f, windSpeed));
        }

        /// <summary>Fraction of the best speed for a true wind angle, 0..1 (in a light wind; a strong one flattens the top).</summary>
        public float Efficiency(float trueWindAngle)
        {
            float a = Mathf.Abs(trueWindAngle);
            return Mathf.Max(Mathf.Clamp01(speedByAngle.Evaluate(a)), Floor(a));
        }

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
