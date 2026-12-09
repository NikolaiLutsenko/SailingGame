using UnityEngine;

namespace SailingGame.Weather
{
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

        [Header("Air")]
        [Tooltip("Haze (turbidity): 2 — clear morning air, 3.5 — warm, hazy evening")]
        [Range(1.5f, 6f)] public float turbidity = 2.5f;

        [Header("Colour grade")]
        [Tooltip("Added to the colour grade: only a nudge, the sky and the sun already colour the hour")]
        public PostGrade post;
    }
}
