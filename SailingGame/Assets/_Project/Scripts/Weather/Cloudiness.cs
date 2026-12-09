using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// How much of the sky is covered (clear … overcast), and what its clouds look like, the cumulonimbus with them (task E2;
    /// six levels from 2026-12-09). Data/Weather/Clouds.
    /// </summary>
    [CreateAssetMenu(menuName = "SailingGame/Weather/Cloudiness", fileName = "Cloudiness")]
    public class Cloudiness : ScriptableObject
    {
        [Tooltip("Name shown to the player")]
        public string displayName;
        [Tooltip("0 clear … 5 overcast: when a choice is not allowed, the nearest level is taken")]
        [Range(0, 5)] public int level;

        [Header("Clouds")]
        [Tooltip("What this level's clouds look like (WeatherClouds draws them)")]
        public CloudLook clouds = CloudLook.Default;

        [Header("Colour grade")]
        [Tooltip("Added to the colour grade: heavier clouds greyer and flatter")]
        public PostGrade post;
    }
}
