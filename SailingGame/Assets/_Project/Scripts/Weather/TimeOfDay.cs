using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// A night and what lights it (the user, 2026-12-11). Midnight: the high moon or the northern lights, never both. After
    /// sunset (DuskMoon) and before sunrise (DawnMoon): a low yellow moon opposite the twilight. MECHANICS.md M17.14.
    /// </summary>
    public enum NightLight { None, Moon, FaintAurora, BrightAurora, DuskMoon, DawnMoon }

    /// <summary>
    /// A light time of day (dawn … sunset): where the sun stands and how clear the air is. Does not change during a
    /// battle. The sun's exact place comes from the biome's latitude and season (SunPosition). Data/Weather/Times.
    /// </summary>
    [CreateAssetMenu(menuName = "SailingGame/Weather/Time Of Day", fileName = "TimeOfDay")]
    public class TimeOfDay : ScriptableObject
    {
        public enum Side { Morning, Noon, Evening }

        [Tooltip("Name shown to the player")]
        public string displayName;

        [Header("Sun")]
        [Tooltip("Morning: the sun on the east side and rising; Evening: west and setting; Noon: due south, highest")]
        public Side side;
        [Tooltip("Sun elevation, degrees (Morning / Evening); 0 = use the share of the noon elevation below")]
        [Range(0f, 90f)] public float elevation;
        [Tooltip("Sun elevation as a share of the noon one (when elevation is 0): the same moment of the day in every biome")]
        [Range(0f, 1f)] public float noonShare;

        [Header("Night")]
        [Tooltip("A night, and what lights it; None — a light time of day. Nights are only in biomes that have them")]
        public NightLight night;

        /// <summary>The thickest clouds of a night (Cloudiness.level): clear, light, medium.</summary>
        public const int NightClouds = 2;

        public bool IsNight => night != NightLight.None;
        public bool IsAurora => night == NightLight.FaintAurora || night == NightLight.BrightAurora;
        /// <summary>The middle of the night; the other nights are the twilights on its sides.</summary>
        public bool IsMidnight => IsNight && !IsTwilight(night);
        public static bool IsTwilight(NightLight n) => n == NightLight.DuskMoon || n == NightLight.DawnMoon;
        /// <summary>The sun's elevation in the twilight nights, degrees.</summary>
        public const float TwilightSun = -7f;

        /// <summary>These clouds can be at this time in this biome (none chosen — yes).</summary>
        public bool Allows(Cloudiness c, WeatherBiome biome) => !IsNight || (biome != null && biome.stormyNights) || c == null || c.level <= NightClouds;

        /// <summary>This wind has clouds that can be at this time (none chosen — yes).</summary>
        public bool Allows(WeatherState s, WeatherBiome biome) => !IsNight || s == null || System.Array.Exists(s.allowedCloudiness, c => c != null && Allows(c, biome));

        [Header("Air")]
        [Tooltip("Haze (turbidity): 2 — clear morning air, 3.5 — warm, hazy evening")]
        [Range(1.5f, 6f)] public float turbidity = 2.5f;

        [Header("Colour grade")]
        [Tooltip("Added to the colour grade: only a nudge, the sky and the sun already colour the hour")]
        public PostGrade post;
    }
}
