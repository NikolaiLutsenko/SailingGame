using SailingGame.Combat;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>What the crew is busy with, beyond sailing and fighting. Any ship; the player orders it with keys, the AI by itself.</summary>
    public enum CrewDuty
    {
        /// <summary>Normal: a few carpenters plug holes and the pumps run, the rest sail and fight.</summary>
        Normal,
        /// <summary>All hands to the leaks and pumps: plugging and pumping much faster, sails and guns barely manned.</summary>
        Leaks,
        /// <summary>All hands to fight a fire (used by the fire system).</summary>
        Fire,
    }

    /// <summary>
    /// The crew's duty and what it costs: with all hands on one job the sails are set and taken in far slower and the guns
    /// reload far slower. Also the debuffs of water in the hold (she is heavy and low): slower, turns slower, slower reload
    /// (wet decks, men at the pumps). Every other system reads its factors from here.
    /// </summary>
    public class ShipCrewOrders : MonoBehaviour
    {
        [Header("All hands on one job")]
        [Tooltip("Sails are set and taken in this many times slower")]
        public float allHandsSailSlowdown = 4f;
        [Tooltip("Guns reload this many times slower")]
        public float allHandsReloadSlowdown = 3f;
        [Tooltip("Holes are plugged this many times faster")]
        public float allHandsPlugging = 5f;
        [Tooltip("The pumps move this many times more water")]
        public float allHandsPumping = 3f;

        [Header("Water in the hold (at a full hold)")]
        [Range(0f, 1f)] public float floodedSpeedLoss = 0.45f;
        [Range(0f, 1f)] public float floodedTurnLoss = 0.35f;
        [Tooltip("Reload this much longer")]
        public float floodedReloadPenalty = 0.6f;

        public CrewDuty Duty { get; private set; } = CrewDuty.Normal;

        ShipDamage damage;
        ShipSails sails;
        ShipCannons cannons;

        void Awake()
        {
            damage = GetComponent<ShipDamage>();
            sails = GetComponent<ShipSails>();
            cannons = GetComponent<ShipCannons>();
        }

        /// <summary>Give an order (the same one again = back to normal duties).</summary>
        public void Order(CrewDuty duty)
        {
            if (duty == Duty) duty = CrewDuty.Normal;
            if (duty == Duty) return;
            Duty = duty;
            Debug.Log($"[Crew] {name}: {DutyText(duty)}");
        }

        public void ResetDuty() => Duty = CrewDuty.Normal;

        public static string DutyText(CrewDuty d) => d switch
        {
            CrewDuty.Leaks => "ALL HANDS TO THE LEAKS AND PUMPS",
            CrewDuty.Fire => "ALL HANDS TO FIGHT THE FIRE",
            _ => "normal duties",
        };

        /// <summary>Share of the crew left, made into how well the work goes (60% of the crew still does it all).</summary>
        public float CrewFactor => damage != null && damage.crewMax > 0 ? Mathf.Clamp01(damage.Crew / (damage.crewMax * 0.6f)) : 1f;

        float Flooding => damage != null ? Mathf.Clamp01(damage.Flooding) : 0f;

        /// <summary>Speed multiplier from the water in the hold.</summary>
        public float SpeedFactor => 1f - floodedSpeedLoss * Flooding;
        /// <summary>Turn rate multiplier from the water in the hold.</summary>
        public float TurnFactor => 1f - floodedTurnLoss * Flooding;
        public float PluggingFactor => (Duty == CrewDuty.Leaks ? allHandsPlugging : 1f) * CrewFactor;
        public float PumpingFactor => (Duty == CrewDuty.Leaks ? allHandsPumping : 1f) * CrewFactor;

        void Update()
        {
            bool allHands = Duty != CrewDuty.Normal;
            if (sails != null) sails.CrewTimeScale = allHands ? allHandsSailSlowdown : 1f;
            if (cannons != null) cannons.ReloadScale = (allHands ? allHandsReloadSlowdown : 1f) * (1f + floodedReloadPenalty * Flooding);
        }
    }
}
