using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>What weather is chosen: five layers that the resolver turns into a <see cref="WeatherSnapshot"/>.</summary>
    [System.Serializable]
    public struct WeatherSelection
    {
        public WeatherBiome biome;
        public TimeOfDay time;
        public WeatherState state;
        public Cloudiness cloudiness;
        public Rain rain;

        public override string ToString() =>
            $"{Name(biome)} / {Name(time)} / {Name(state)} / {Name(cloudiness)} / {Name(rain)}";

        static string Name(ScriptableObject o) => o switch
        {
            null => "—",
            WeatherBiome b => b.displayName,
            TimeOfDay t => t.displayName,
            WeatherState s => s.displayName,
            Cloudiness c => c.displayName,
            Rain r => r.displayName,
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

        [Header("Sun and air")]
        [Tooltip("Sun elevation above the horizon, degrees")]
        public float sunElevation;
        [Tooltip("Sun's compass bearing, degrees from north (+Z) clockwise")]
        public float sunAzimuth;
        [Tooltip("Local solar hour the sun stands at (12 = due south)")]
        public float solarHour;
        [Tooltip("Haze of the air (turbidity): 2 clear … 3.5 hazy")]
        public float turbidity;

        [Header("Clouds")]
        [Tooltip("The clouds' look: from the cloudiness level (WeatherClouds draws it)")]
        public CloudLook clouds;
        [Tooltip("The rain cells: from the rain layer (task E2R)")]
        public RainLook rain;

        [Header("Colour grade")]
        [Tooltip("The weather's colour grade: the layers' Post grade summed (WeatherPost adds it to the neutral one)")]
        public PostGrade grade;

        /// <summary>World direction toward the sun.</summary>
        public Vector3 SunDirection => SunPosition.Direction(sunElevation, sunAzimuth);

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
            sunElevation = Mathf.Lerp(a.sunElevation, b.sunElevation, t),
            sunAzimuth = Mathf.Repeat(Mathf.LerpAngle(a.sunAzimuth, b.sunAzimuth, t), 360f),
            solarHour = Mathf.Lerp(a.solarHour, b.solarHour, t),
            turbidity = Mathf.Lerp(a.turbidity, b.turbidity, t),
            grade = PostGrade.Lerp(a.grade, b.grade, t),
            clouds = CloudLook.Lerp(a.clouds, b.clouds, t),
            rain = RainLook.Lerp(a.rain, b.rain, t),
        };
    }
}
