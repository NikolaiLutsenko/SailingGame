using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// How much of the sky is covered (clear … overcast). Data/Weather/Clouds; the clouds themselves come with task E.
    /// </summary>
    [CreateAssetMenu(menuName = "SailingGame/Weather/Cloudiness", fileName = "Cloudiness")]
    public class Cloudiness : ScriptableObject
    {
        [Tooltip("Name shown to the player")]
        public string displayName;
        [Tooltip("0 clear … 3 overcast: when a choice is not allowed, the nearest level is taken")]
        [Range(0, 3)] public int level;

        [Header("Colour grade")]
        [Tooltip("Added to the colour grade. Zero until the clouds come (task E): a grey picture under a clear sky looks wrong")]
        public PostGrade post;
    }
}
