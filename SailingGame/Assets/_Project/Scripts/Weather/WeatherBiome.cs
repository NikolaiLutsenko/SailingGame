using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// Where the battle is (temperate, northern): a real sea, its latitude and season (the sun), and which weather
    /// states can happen there. Data/Weather/Biomes; and whether it snows.
    /// </summary>
    [CreateAssetMenu(menuName = "SailingGame/Weather/Biome", fileName = "WeatherBiome")]
    public class WeatherBiome : ScriptableObject
    {
        [Tooltip("Name shown to the player")]
        public string displayName;
        [Tooltip("The real sea this stands for (1780s)")]
        public string place;
        [Tooltip("Weather states that can happen here (the north has no hurricanes)")]
        public WeatherState[] allowedStates = new WeatherState[0];

        [Tooltip("No map at all: the battle is in the open sea, only the sea and the weather (M21.1.1)")]
        public bool openSea;

        [Header("Sun")]
        [Tooltip("Latitude, degrees north")]
        [Range(0f, 80f)] public float latitude = 45f;
        [Tooltip("The season: the sun's declination, degrees (+15 — mid-May)")]
        [Range(-23.44f, 23.44f)] public float solarDeclination = 15f;

        [Tooltip("Nights can be here, with the northern lights (M17.14)")]
        public bool nights;
        /// <summary>Any wind, clouds and rain by night too (the career, M22.11); else a night is dry, under thin clouds. Set by
        /// code, not in the asset.</summary>
        [System.NonSerialized] public bool stormyNights;

        [Header("Precipitation")]
        [Tooltip("Snow instead of heavy rain, a blizzard instead of a thunderstorm (M17.13)")]
        public bool snow;

        [Header("Colour grade")]
        [Tooltip("Added to the colour grade: the north a little colder")]
        public PostGrade post;

        public bool Allows(TimeOfDay t) => t != null && (nights || !t.IsNight);

        public bool Allows(WeatherState s) => s != null && System.Array.IndexOf(allowedStates, s) >= 0;
    }
}
