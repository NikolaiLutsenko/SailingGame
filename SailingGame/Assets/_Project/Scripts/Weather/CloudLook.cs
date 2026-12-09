using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// What the clouds of one weather look like (task E2): each Cloudiness level carries one, the snapshot blends them,
    /// WeatherClouds draws them. MECHANICS.md M17.6.
    /// </summary>
    [System.Serializable]
    public struct CloudLook
    {
        [Tooltip("How much of the sky the clouds take, 0..1 (0 = none)")]
        [Range(0f, 1f)] public float coverage;
        [Tooltip("Cloud base above the sea, m")]
        public float baseHeight;
        [Tooltip("The tallest tops above the base, m")]
        public float thickness;
        [Tooltip("Grid of the big clouds, m: one cloud per cell at most (bigger = bigger clouds, further apart)")]
        public float cellSize;
        [Tooltip("How far the towers / towers on towers / billows push the surface out (coverage)")]
        [Range(0f, 1f)] public float towers, smallTowers, billows;
        [Tooltip("Light lost per metre inside a full cloud, 1/m (denser = darker bases)")]
        public float extinction;
        [Tooltip("Clouds this far are ~63% sunk into the sky behind them, m")]
        public float hazeDistance;
        [Tooltip("Cumulonimbus per 80 × 80 km, apart from the coverage (StormCells; F11 → Storms)")]
        [Range(0f, 8f)] public float storms;
        [Tooltip("How big they are: 0 — showers' (radius 1.2–6.5 km, tops to 5 km), 1 — thunderstorms' (8–12 km, to 10 km)")]
        [Range(0f, 1f)] public float stormSize;
        [Tooltip("Anvils per 80 × 80 km, over the biggest cumulonimbus (M17.7)")]
        [Range(0f, 3f)] public float anvils;
        [Tooltip("How much of the sun stays bright despite the coverage (0 — greyed and dimmed as the coverage says, 1 — not " +
                 "at all): squall clouds stand in a bright sun (2026-12-10, the user)")]
        [Range(0f, 1f)] public float sunKeep;

        /// <summary>Growing fair-weather cumulus: the look before E2.</summary>
        public static CloudLook Default => new CloudLook
        {
            coverage = 0.4f, baseHeight = 1750f, thickness = 700f, cellSize = 2200f,
            towers = 0.3f, smallTowers = 0.22f, billows = 0.16f, extinction = 0.02f, hazeDistance = 50000f,
        };

        /// <summary>
        /// How grey the light and the sky are under clouds of this coverage, 0..1: from 0.25 to 0.85, fast at first
        /// (Heavy 0.6 ≈ 0.83, Overcast 0.88 = 1). WeatherSky greys the sun and the sky by it, the resolver drops the
        /// time of day's warm grade under an overcast (MECHANICS.md M17.3).
        /// </summary>
        public static float Greyness(float coverage, float from = 0.25f, float to = 0.85f)
        {
            float g = 1f - Mathf.InverseLerp(from, to, coverage);
            return 1f - g * g;
        }

        /// <summary>This look's greyness: by its coverage, less by what it keeps of the sun.</summary>
        public float Grey(float from = 0.25f, float to = 0.85f) => Greyness(coverage, from, to) * (1f - sunKeep);

        /// <summary>How far the grey has gone from the warm yellow of light under broken clouds to an overcast's cool grey.</summary>
        public static float Overcastness(float greyness) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.85f, 1f, greyness));

        /// <summary>A level without its clouds filled in (all zero) is read as the default look.</summary>
        public bool IsSet => thickness > 0f;

        public static CloudLook Lerp(in CloudLook a, in CloudLook b, float t) => new CloudLook
        {
            coverage = Mathf.Lerp(a.coverage, b.coverage, t),
            baseHeight = Mathf.Lerp(a.baseHeight, b.baseHeight, t),
            thickness = Mathf.Lerp(a.thickness, b.thickness, t),
            cellSize = Mathf.Lerp(a.cellSize, b.cellSize, t),
            towers = Mathf.Lerp(a.towers, b.towers, t),
            smallTowers = Mathf.Lerp(a.smallTowers, b.smallTowers, t),
            billows = Mathf.Lerp(a.billows, b.billows, t),
            extinction = Mathf.Lerp(a.extinction, b.extinction, t),
            hazeDistance = Mathf.Lerp(a.hazeDistance, b.hazeDistance, t),
            storms = Mathf.Lerp(a.storms, b.storms, t),
            stormSize = Mathf.Lerp(a.stormSize, b.stormSize, t),
            anvils = Mathf.Lerp(a.anvils, b.anvils, t),
            sunKeep = Mathf.Lerp(a.sunKeep, b.sunKeep, t),
        };

        public override string ToString() =>
            $"cover {coverage * 100f:F0}% · base {baseHeight:F0} m +{thickness:F0} m · cells {cellSize:F0} m · " +
            $"towers {towers:F2}/{smallTowers:F2}/{billows:F2} · ext {extinction:F3} · haze {hazeDistance / 1000f:F0} km · " +
            $"storms {storms:F1} size {stormSize * 100f:F0}% anvils {anvils:F1} sun kept {sunKeep:F2}";
    }
}
