using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>What weather is chosen: four layers that the resolver turns into a <see cref="WeatherSnapshot"/>.</summary>
    [System.Serializable]
    public struct WeatherSelection
    {
        public WeatherBiome biome;
        public TimeOfDay time;
        public WeatherState state;
        public Cloudiness cloudiness;

        public override string ToString() =>
            $"{Name(biome)} / {Name(time)} / {Name(state)} / {Name(cloudiness)}";

        static string Name(ScriptableObject o) => o switch
        {
            null => "—",
            WeatherBiome b => b.displayName,
            TimeOfDay t => t.displayName,
            WeatherState s => s.displayName,
            Cloudiness c => c.displayName,
            _ => o.name,
        };
    }

    /// <summary>
    /// The weather as plain numbers: what every system reads, nothing decides on its own. A smooth change of weather is
    /// <see cref="Lerp"/> between two snapshots. A new field needs its line in Lerp.
    /// </summary>
    [System.Serializable]
    public struct WeatherSnapshot
    {
        [Header("Wind")]
        [Tooltip("Direction the wind blows TOWARD, degrees (as WindSystem)")]
        public float windDirection;
        [Tooltip("Mean wind speed, m/s")]
        public float windSpeed;
        public float directionDrift, driftPeriod;
        public float gustStrength, gustPeriod, gustVeer;
        public float puffStrength, puffCoverage;

        public static WeatherSnapshot Lerp(in WeatherSnapshot a, in WeatherSnapshot b, float t) => new WeatherSnapshot
        {
            windDirection = Mathf.Repeat(Mathf.LerpAngle(a.windDirection, b.windDirection, t), 360f),
            windSpeed = Mathf.Lerp(a.windSpeed, b.windSpeed, t),
            directionDrift = Mathf.Lerp(a.directionDrift, b.directionDrift, t),
            driftPeriod = Mathf.Lerp(a.driftPeriod, b.driftPeriod, t),
            gustStrength = Mathf.Lerp(a.gustStrength, b.gustStrength, t),
            gustPeriod = Mathf.Lerp(a.gustPeriod, b.gustPeriod, t),
            gustVeer = Mathf.Lerp(a.gustVeer, b.gustVeer, t),
            puffStrength = Mathf.Lerp(a.puffStrength, b.puffStrength, t),
            puffCoverage = Mathf.Lerp(a.puffCoverage, b.puffCoverage, t),
        };
    }
}
