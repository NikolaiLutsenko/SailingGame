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

        [Header("Random battles")]
        [Tooltip("Biome of a random battle")]
        public WeatherBiome battleBiome;
        /// <summary>The biome chosen in the pre-battle window (not saved in the asset); null — <see cref="battleBiome"/>.</summary>
        [System.NonSerialized] public WeatherBiome chosenBiome;
        /// <summary>The next battle's biome.</summary>
        public WeatherBiome Biome => chosenBiome != null ? chosenBiome : battleBiome;
        [Tooltip("Mean wind of a random battle stays inside this, m/s (0–100: no limit, the user 2026-12-10; was 4–11, " +
                 "where the AI has fought, M12)")]
        public Vector2 battleWindLimit = new Vector2(0f, 100f);
    }
}
