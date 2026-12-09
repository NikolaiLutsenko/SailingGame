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

        /// <summary>Growing fair-weather cumulus: the look before E2.</summary>
        public static CloudLook Default => new CloudLook
        {
            coverage = 0.4f, baseHeight = 1000f, thickness = 700f, cellSize = 2200f,
            towers = 0.3f, smallTowers = 0.22f, billows = 0.16f, extinction = 0.02f, hazeDistance = 50000f,
        };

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
        };

        public override string ToString() =>
            $"cover {coverage * 100f:F0}% · base {baseHeight:F0} m +{thickness:F0} m · cells {cellSize:F0} m · " +
            $"towers {towers:F2}/{smallTowers:F2}/{billows:F2} · ext {extinction:F3} · haze {hazeDistance / 1000f:F0} km";
    }
}
