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

        [Tooltip("The sun goes by the clock (the career, M17.19): dusk, night and dawn come by its height, with everything between")]
        public bool byClock;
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

        /// <summary>By the clock: the sun this far under the horizon gives its place as the scene's light to the moon, degrees
        /// (neither gives any then).</summary>
        public const float LightsSwap = -3f;
        static float Square(float x) => x * x;
        /// <summary>Toward the sun as the day's sky has it: never under the horizon.</summary>
        public Vector3 DaySun => SunPosition.Direction(Mathf.Max(sunElevation, 0f), sunAzimuth);
        static float Smooth(float from, float to, float x) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(from, to, x));
        /// <summary>How far the day's sky has gone over to the night's, 0..1: fast at first. The day's stays the sunset's then (<see cref="DaySun"/>):
        /// one that went on darkening under the horizon was darker than the night before the night's came (2026-12-27, the user).</summary>
        public float NightShare => byClock ? 1f - Square(1f - Mathf.InverseLerp(0f, TimeOfDay.TwilightSun, sunElevation)) : night != NightLight.None ? 1f : 0f;
        /// <summary>From the twilight's look, 0, to midnight's, 1.</summary>
        public float MoonHigh => byClock ? Smooth(TimeOfDay.TwilightSun, -18f, sunElevation) : TimeOfDay.IsTwilight(night) ? 0f : 1f;
        /// <summary>The moon's light and disc as the dusk brings them out, 0..1.</summary>
        public float MoonShine => byClock ? Smooth(LightsSwap, TimeOfDay.TwilightSun, sunElevation) : 1f;
        /// <summary>The stars, 0..1.</summary>
        public float StarShine => byClock ? Smooth(-4f, -14f, sunElevation) : 1f;

        /// <summary>World direction toward the sun.</summary>
        public Vector3 SunDirection => SunPosition.Direction(sunElevation, sunAzimuth);

        /// <summary>
        /// World direction toward what lights the scene: the sun; at midnight the high moon in the south, or the northern
        /// lights in the north (faint ones — a young moon in the east); in the twilights the low moon, opposite the sun. M17.14.
        /// </summary>
        public Vector3 LightDirection => byClock ? (night == NightLight.None ? SunDirection : MoonByClock) : night switch
        {
            NightLight.None => SunDirection,
            NightLight.Moon => SunPosition.Direction(48f, 165f),
            NightLight.DuskMoon or NightLight.DawnMoon => SunPosition.Direction(8.5f, sunAzimuth + 180f),
            NightLight.FaintAurora => SunPosition.Direction(12.5f, 90f),   // the young moon in the east
            _ => SunPosition.Direction(28f, 3f),
        };

        /// <summary>Opposite the sun: up in the east after sunset, highest at midnight, down in the west by dawn (any phase: a night
        /// is to have its moon).</summary>
        Vector3 MoonByClock
        {
            get
            {
                float deep = -sunElevation;
                return SunPosition.Direction(deep < 7f ? deep + 1.5f : Mathf.Lerp(8.5f, 48f, Mathf.InverseLerp(7f, 55f, deep)), sunAzimuth + 180f);
            }
        }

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
            byClock = t < 0.5f ? a.byClock : b.byClock,
            moon = Mathf.LerpAngle(a.moon * 360f, b.moon * 360f, t) / 360f,
            grade = PostGrade.Lerp(a.grade, b.grade, t),
            clouds = CloudLook.Lerp(a.clouds, b.clouds, t),
        };
    }
}
