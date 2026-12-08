using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// Where the battle is (temperate, northern): which weather states can happen there.
    /// Data/Weather/Biomes; later tasks add ice, snow.
    /// </summary>
    [CreateAssetMenu(menuName = "SailingGame/Weather/Biome", fileName = "WeatherBiome")]
    public class WeatherBiome : ScriptableObject
    {
        [Tooltip("Name shown to the player")]
        public string displayName;
        [Tooltip("Weather states that can happen here (the north has no hurricanes)")]
        public WeatherState[] allowedStates = new WeatherState[0];

        public bool Allows(WeatherState s) => s != null && System.Array.IndexOf(allowedStates, s) >= 0;
    }
}
