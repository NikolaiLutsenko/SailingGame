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
        [Tooltip("Aiming mistake, degrees (a new one for every broadside): sideways and in range")]
        public float aimError = 0.6f;
        [Tooltip("How much of the target's motion during the flight the AI allows for (1 = exactly)")]
        [Range(0f, 1.2f)] public float leadAccuracy = 0.85f;
        [Tooltip("Seconds the shot must stay good before the AI fires (reaction)")]
        public float reactionTime = 0.7f;
        [Tooltip("Fires only when the broadside's spread covers at least this much of the target (0..1)")]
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
                    d.aimError = 1.3f; d.leadAccuracy = 0.5f; d.reactionTime = 1.6f; d.minCoverage = 0.15f;
                    d.reassessInterval = 3f; d.seeksRaking = 0f; d.evades = 0f; d.switchesAmmo = false; d.retreats = false;
                    break;
                case "Hard":
                    d.aimError = 0.25f; d.leadAccuracy = 1f; d.reactionTime = 0.25f; d.minCoverage = 0.45f;
                    d.reassessInterval = 0.75f; d.seeksRaking = 1f; d.evades = 1f; d.switchesAmmo = true; d.retreats = true;
                    break;
            }
            return d;
        }
    }
}
