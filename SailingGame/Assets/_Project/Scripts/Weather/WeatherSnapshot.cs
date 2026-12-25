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

        [Header("Sun and air")]
        [Tooltip("Sun elevation above the horizon, degrees")]
        public float sunElevation;
        [Tooltip("Sun's compass bearing, degrees from north (+Z) clockwise")]
        public float sunAzimuth;
        [Tooltip("Local solar hour the sun stands at (12 = due south)")]
        public float solarHour;
        [Tooltip("Haze of the air (turbidity): 2 clear … 3.5 hazy")]
        public float turbidity;

        [Tooltip("What lights the night; None — the sun")]
        public NightLight night;
        [Tooltip("The moon's phase, in cycles from the full one: −0.25 the first quarter, 0 full (every battle but the career's), 0.25 the last, ±0.5 new")]
        public float moon;

        [Header("Clouds")]
        [Tooltip("The clouds' look: from the cloudiness level (WeatherClouds draws it)")]
        public CloudLook clouds;

        [Header("Colour grade")]
        [Tooltip("The weather's colour grade: the layers' Post grade summed (WeatherPost adds it to the neutral one)")]
        public PostGrade grade;

        /// <summary>The lit share of the moon's disc, 0..1.</summary>
        public float MoonLit => (1f + Mathf.Cos(2f * Mathf.PI * moon)) * 0.5f;

        /// <summary>World direction toward the sun.</summary>
        public Vector3 SunDirection => SunPosition.Direction(sunElevation, sunAzimuth);

        /// <summary>
        /// World direction toward what lights the scene: the sun; at midnight the high moon in the south, or the northern
        /// lights in the north (faint ones — a young moon in the east); in the twilights the low moon, opposite the sun. M17.14.
        /// </summary>
        public Vector3 LightDirection => night switch
        {
            NightLight.None => SunDirection,
            NightLight.Moon => SunPosition.Direction(48f, 165f),
            NightLight.DuskMoon or NightLight.DawnMoon => SunPosition.Direction(8.5f, sunAzimuth + 180f),
            NightLight.FaintAurora => SunPosition.Direction(12.5f, 90f),   // the young moon in the east
            _ => SunPosition.Direction(28f, 3f),
        };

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
            night = t < 0.5f ? a.night : b.night,
            moon = Mathf.LerpAngle(a.moon * 360f, b.moon * 360f, t) / 360f,
            grade = PostGrade.Lerp(a.grade, b.grade, t),
            clouds = CloudLook.Lerp(a.clouds, b.clouds, t),
        };
    }
}
