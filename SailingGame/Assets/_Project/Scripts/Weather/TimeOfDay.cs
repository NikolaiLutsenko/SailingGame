using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// A light time of day (dawn … sunset). Does not change during a battle. Data/Weather/Times;
    /// the sun and light come with task C.
    /// </summary>
    [CreateAssetMenu(menuName = "SailingGame/Weather/Time Of Day", fileName = "TimeOfDay")]
    public class TimeOfDay : ScriptableObject
    {
        [Tooltip("Name shown to the player")]
        public string displayName;
    }
}
