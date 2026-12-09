using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// Rain clouds (none … thunderstorms): a weather layer of its own, any cloudiness goes with any of them (task E2R,
    /// the user's decision 2026-12-09). Big tall cells over the base clouds. Data/Weather/Rain.
    /// </summary>
    [CreateAssetMenu(menuName = "SailingGame/Weather/Rain", fileName = "Rain")]
    public class Rain : ScriptableObject
    {
        [Tooltip("Name shown to the player")]
        public string displayName;
        [Tooltip("0 none … 2 thunderstorms")]
        [Range(0, 2)] public int level;
        [Tooltip("How often a random battle gets it (the levels' weights are shared out)")]
        [Min(0f)] public float battleWeight = 1f;

        [Header("Cells")]
        [Tooltip("What this level's rain cells look like")]
        public RainLook cells;
    }

    /// <summary>The rain cells of one weather (task E2R): the snapshot blends them, the cells are drawn from them.</summary>
    [System.Serializable]
    public struct RainLook
    {
        [Tooltip("How many cells stand in the clouds' field (±40 km) on average (0 = none)")]
        [Min(0f)] public float count;
        [Tooltip("A cell's radius at its base, m: from … to")]
        public Vector2 radius;
        [Tooltip("How high a grown cell's top stands, m above the sea")]
        [Min(0f)] public float top;
        [Tooltip("A grown cell spreads an anvil at its top, downwind (cumulonimbus): 0 none … 1 full")]
        [Range(0f, 1f)] public float anvil;

        public static RainLook Lerp(in RainLook a, in RainLook b, float t) => new RainLook
        {
            count = Mathf.Lerp(a.count, b.count, t),
            radius = Vector2.Lerp(a.radius, b.radius, t),
            top = Mathf.Lerp(a.top, b.top, t),
            anvil = Mathf.Lerp(a.anvil, b.anvil, t),
        };

        public override string ToString() => count <= 0f ? "none"
            : System.FormattableString.Invariant($"{count:0.#} cells, r {radius.x:F0}–{radius.y:F0} m, top {top:F0} m{(anvil > 0f ? $", anvil {anvil:0.##}" : "")}");
    }
}
