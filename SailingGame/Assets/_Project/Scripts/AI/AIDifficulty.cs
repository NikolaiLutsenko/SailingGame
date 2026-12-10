using UnityEngine;

namespace SailingGame.AI
{
    /// <summary>
    /// How good an AI captain is. One asset per level (Data/AI/Easy|Normal|Hard); edit the numbers there, no code.
    /// The AI never gets more than the player has: these only make it worse or slower than perfect. The hands (aim,
    /// reaction) and the head (how well he judges a chance, how good it must be); what he wants is his character
    /// (Captain, MECHANICS.md M6.9). No level forbids any action any more (2026-12-08).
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
        [Tooltip("Seconds between rethinking what to do (× his mind 1.6..0.625 and habits: Slow thinker 1.5, Fidgety 0.6)")]
        public float reassessInterval = 1.5f;

        [Header("Judgement (MECHANICS.md M6.9.8): the head, over any captain's character")]
        [Tooltip("His mistake in judging how much an action is worth now (standard deviation, on a 0..1 worth): Easy 0.25, Normal 0.12, Hard 0.05")]
        [Range(0f, 0.5f)] public float judgeError = 0.12f;
        [Tooltip("He only weighs an action whose worth, as he sees it, is at least this (0..1): Easy 0.1 (takes poor chances), Normal 0.2, Hard 0.28. " +
                 "2026-12-10: were 0.25 and 0.4 — the better captain hardly ever acted (a trick or two in a battle); also his guess of the enemy's reload is off by judgeError")]
        [Range(0f, 0.8f)] public float actThreshold = 0.2f;

        public static AIDifficulty Create(string level)
        {
            var d = CreateInstance<AIDifficulty>();
            d.name = level;
            switch (level)
            {
                case "Easy":
                    d.aimError = 1.3f; d.leadAccuracy = 0.9f; d.leadError = 0.3f; d.reactionTime = 1.6f; d.minCoverage = 0.15f;
                    d.reassessInterval = 3f; d.judgeError = 0.25f; d.actThreshold = 0.1f;
                    break;
                case "Hard":
                    d.aimError = 0.25f; d.leadAccuracy = 1f; d.leadError = 0.07f; d.reactionTime = 0.25f; d.minCoverage = 0.45f;
                    d.reassessInterval = 0.75f; d.judgeError = 0.05f; d.actThreshold = 0.28f;
                    break;
            }
            return d;
        }
    }
}
