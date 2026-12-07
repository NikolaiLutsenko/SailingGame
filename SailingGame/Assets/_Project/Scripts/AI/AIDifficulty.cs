using UnityEngine;

namespace SailingGame.AI
{
    /// <summary>
    /// How good an AI captain is. One asset per level (Data/AI/Easy|Normal|Hard); edit the numbers there, no code.
    /// The AI never gets more than the player has: these only make it worse or slower than perfect.
    /// </summary>
    [CreateAssetMenu(menuName = "SailingGame/AI Difficulty", fileName = "AIDifficulty")]
    public class AIDifficulty : ScriptableObject
    {
        [Header("Gunnery")]
        [Tooltip("Aiming mistake, degrees (a new one for every broadside, at 300 m: less close in, more far out): sideways and in range")]
        public float aimError = 0.6f;
        [Tooltip("On average, how much of the target's motion during the flight the AI allows for (1 = right on average; " +
                 "the mistake of each broadside is leadError)")]
        [Range(0f, 1.2f)] public float leadAccuracy = 1f;
        [Tooltip("Mistake in the lead, a share of the target's motion during the flight (a new one for every broadside, standard " +
                 "deviation): Easy 0.3, Normal 0.15, Hard 0.07 — even the best judges the target's speed a little wrong")]
        [Range(0f, 1f)] public float leadError = 0.15f;
        [Tooltip("Seconds the shot must stay good before the AI fires (reaction)")]
        public float reactionTime = 0.7f;
        [Tooltip("Fires only when each ball has at least this chance to hit (from the spread, its own aiming error, distance and the target's angle); " +
                 "also sets the ranges it fights at")]
        [Range(0f, 1f)] public float minCoverage = 0.3f;

        [Header("Tactics")]
        [Tooltip("Seconds between rethinking what to do")]
        public float reassessInterval = 1.5f;
        [Tooltip("How much it wants to rake: cross the target's stern or bow (0 = never tries)")]
        [Range(0f, 1f)] public float seeksRaking = 0.5f;
        [Tooltip("How much it avoids lying broadside to a loaded enemy side while its own guns reload (0 = never)")]
        [Range(0f, 1f)] public float evades = 0.6f;
        [Tooltip("Changes shot for the situation (off = round shot only)")]
        public bool switchesAmmo = true;
        [Tooltip("Runs downwind when badly hurt (and comes back when the pumps have done their work)")]
        public bool retreats = true;

        public static AIDifficulty Create(string level)
        {
            var d = CreateInstance<AIDifficulty>();
            d.name = level;
            switch (level)
            {
                case "Easy":
                    d.aimError = 1.3f; d.leadAccuracy = 0.9f; d.leadError = 0.3f; d.reactionTime = 1.6f; d.minCoverage = 0.15f;
                    d.reassessInterval = 3f; d.seeksRaking = 0f; d.evades = 0f; d.switchesAmmo = false; d.retreats = false;
                    break;
                case "Hard":
                    d.aimError = 0.25f; d.leadAccuracy = 1f; d.leadError = 0.07f; d.reactionTime = 0.25f; d.minCoverage = 0.45f;
                    d.reassessInterval = 0.75f; d.seeksRaking = 1f; d.evades = 1f; d.switchesAmmo = true; d.retreats = true;
                    break;
            }
            return d;
        }
    }
}
