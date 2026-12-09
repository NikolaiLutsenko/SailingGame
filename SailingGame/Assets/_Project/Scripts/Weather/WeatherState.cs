using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// A state of the weather (Calm … Hurricane): how strong and how restless the wind is, and what sky it allows.
    /// One asset per state in Data/Weather/States; edit the numbers there, no code. Later tasks add waves, rain, fog.
    /// </summary>
    [CreateAssetMenu(menuName = "SailingGame/Weather/State", fileName = "WeatherState")]
    public class WeatherState : ScriptableObject
    {
        [Tooltip("Name shown to the player")]
        public string displayName;
        [Tooltip("Beaufort number the state is named after")]
        [Range(0, 12)] public int beaufort;

        [Header("Wind")]
        [Tooltip("Mean wind speed of the state, m/s (bands follow on from each other)")]
        public Vector2 windSpeed = new Vector2(6.5f, 12f);
        [Tooltip("How far the direction wanders from the mean, degrees")]
        [Range(0f, 45f)] public float directionDrift = 8f;
        [Tooltip("Typical time of one drift swing, s")]
        [Min(10f)] public float driftPeriod = 240f;
        [Tooltip("Gust strength, fraction of the speed")]
        [Range(0f, 0.6f)] public float gustStrength = 0.2f;
        [Tooltip("Typical length of a gust, s")]
        [Min(1f)] public float gustPeriod = 12f;
        [Tooltip("Gusts veer the wind this much, degrees")]
        [Range(0f, 20f)] public float gustVeer = 4f;
        [Tooltip("Extra wind inside a local puff, fraction of the speed")]
        [Range(0f, 1f)] public float puffStrength = 0.35f;
        [Tooltip("How much of the sea is inside a puff at any moment (0..1)")]
        [Range(0f, 1f)] public float puffCoverage = 0.35f;

        [Header("Sky")]
        [Tooltip("Cloudiness this state allows (a hurricane needs heavy cloud)")]
        public Cloudiness[] allowedCloudiness = new Cloudiness[0];

        [Header("Colour grade")]
        [Tooltip("Added to the colour grade: a storm colder and duller")]
        public PostGrade post;

        public bool Allows(Cloudiness c) => c != null && System.Array.IndexOf(allowedCloudiness, c) >= 0;
    }
}
