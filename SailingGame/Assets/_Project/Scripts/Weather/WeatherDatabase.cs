using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// Every weather asset in one place (Data/Weather/WeatherDatabase): what the debug overlay and the pre-battle
    /// screen choose from, and the rules for a random battle's weather.
    /// </summary>
    [CreateAssetMenu(menuName = "SailingGame/Weather/Database", fileName = "WeatherDatabase")]
    public class WeatherDatabase : ScriptableObject
    {
        public WeatherBiome[] biomes = new WeatherBiome[0];
        public TimeOfDay[] times = new TimeOfDay[0];
        [Tooltip("Calm … hurricane, weakest first")]
        public WeatherState[] states = new WeatherState[0];
        [Tooltip("Clear … overcast")]
        public Cloudiness[] cloudiness = new Cloudiness[0];
        [Tooltip("None … thunderstorms (task E2R)")]
        public Rain[] rain = new Rain[0];

        [Header("Random battles")]
        [Tooltip("Biome of a random battle")]
        public WeatherBiome battleBiome;
        [Tooltip("Mean wind of a random battle stays inside this, m/s. Temporary: the AI has only fought in 4–11 m/s " +
                 "(its knowledge, M12); task M lifts it together with the strong states")]
        public Vector2 battleWindLimit = new Vector2(4f, 11f);
    }
}
