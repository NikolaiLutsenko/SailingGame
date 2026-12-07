using SailingGame.Combat;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>What the crew is busy with, beyond sailing and fighting. Any ship; the player orders it from the HUD, the AI by itself.</summary>
    public enum CrewDuty
    {
        /// <summary>Normal: a few carpenters plug holes and the pumps run, the rest sail and fight.</summary>
        Normal,
        /// <summary>All hands to repairs: holes below the waterline plugged, damaged masts fished, pumps much faster.</summary>
        Leaks,
        /// <summary>All hands to fight the fire: it dies down and is out when the time is up.</summary>
        Fire,
    }

    /// <summary>
    /// The crew's duty and what it costs. "All hands" jobs (repairs, fire) are timed: once ordered they cannot be called
    /// off, the time comes from the damage (more holes below the waterline, worse masts, more fires = longer; it scales with the
    /// number of hands, see Workforce), the work goes on bit by bit and is done when the time is up. One job at a time. While it lasts the sails
    /// are set and taken in far slower and the guns reload far slower.
    /// Also the debuffs of water in the hold (she is heavy and low): slower, turns slower, slower reload.
    /// Every other system reads its factors from here.
    /// </summary>
    public class ShipCrewOrders : MonoBehaviour
    {
        [Header("All hands on one job")]
        [Tooltip("Sails are set and taken in this many times slower")]
        public float allHandsSailSlowdown = 4f;
        [Tooltip("Guns reload this many times slower")]
        public float allHandsReloadSlowdown = 3f;
        [Tooltip("Holes are plugged this many times faster (on top of the job's own work)")]
        public float allHandsPlugging = 5f;
        [Tooltip("The pumps move this many times more water")]
        public float allHandsPumping = 4f;

        [Header("Repairs: how long")]
        public float repairBaseTime = 5f;
        [Tooltip("Seconds per hole below the waterline")]
        public float repairPerHole = 2f;
        [Tooltip("Seconds per mast fished from wrecked up to the repair limit (scaled by how much there is to do)")]
        public float repairPerMast = 19f;
        [Tooltip("Damaged masts are fished up to this health (a repair at sea, not a new mast); masts shot away stay gone")]
        [Range(0f, 1f)] public float mastRepairTo = 0.6f;

        [Header("Fire: how long")]
        public float fireBaseTime = 8f;
        [Tooltip("Seconds per fire burning (scaled by its size)")]
        public float firePerFire = 15f;
        [Tooltip("A fire must burn this long before the crew can fight it (they have to see it, rig the pumps and buckets)")]
        public float fireTakeHoldTime = 6f;

        [Header("Hands: every ship, by the number of men")]
        [Tooltip("The crew the job times, the pumps and the carpenters above are tuned for (a frigate's). A ship with more " +
                 "men works faster in proportion, one with fewer slower: repairs, pumping and plugging scale with the hands")]
        public int referenceCrew = 200;
        [Tooltip("With few men left a job takes longer, but never more than this many times")]
        public float maxCrewSlowdown = 4f;
        [Tooltip("Never faster than this many times the reference crew (only so many men fit round a pump or a hole)")]
        public float maxCrewSpeedup = 5f;

        [Header("Water in the hold (at a full hold)")]
        [Range(0f, 1f)] public float floodedSpeedLoss = 0.45f;
        [Range(0f, 1f)] public float floodedTurnLoss = 0.35f;
        [Tooltip("Reload this much longer")]
        public float floodedReloadPenalty = 0.6f;

        public CrewDuty Duty { get; private set; } = CrewDuty.Normal;
        public bool Busy => Duty != CrewDuty.Normal;
        /// <summary>Length of the job under way, s.</summary>
        public float JobTime { get; private set; }
        /// <summary>Time left of the job under way, s.</summary>
        public float JobLeft { get; private set; }
        public float JobProgress => JobTime > 0f ? Mathf.Clamp01(1f - JobLeft / JobTime) : 0f;
        /// <summary>Repairs: the holes are plugged in this first part of the job, s; the masts are fished over all of it.</summary>
        public float HolesTime { get; private set; }

        float lastHolesWork;
        ShipDamage damage;
        ShipSails sails;
        ShipCannons cannons;
        ShipFire fire;

        void Awake()
        {
            damage = GetComponent<ShipDamage>();
            sails = GetComponent<ShipSails>();
            cannons = GetComponent<ShipCannons>();
            fire = GetComponent<ShipFire>();
        }

        /// <summary>How long the job would take now, s; 0 = nothing to do.</summary>
        public float EstimateTime(CrewDuty duty)
        {
            float work = 0f;
            if (duty == CrewDuty.Leaks && damage != null)
            {
                int holes = damage.UnderwaterHoles;
                float masts = damage.MastRepairNeeded(mastRepairTo);
                if (holes == 0 && masts < 0.01f) return 0f;
                work = repairBaseTime + repairPerHole * holes + repairPerMast * masts / Mathf.Max(mastRepairTo, 0.1f);
                lastHolesWork = holes > 0 ? repairBaseTime + repairPerHole * holes : 0f;
            }
            else if (duty == CrewDuty.Fire && fire != null)
            {
                float size = fire.TotalSize;
                if (fire.Count == 0) return 0f;
                work = fireBaseTime + firePerFire * size;
                // Only so many men fit round a fire with buckets and hoses: more hands help, but far from in proportion
                return work / Mathf.Sqrt(Workforce);
            }
            if (work <= 0f) return 0f;
            return work / Workforce;
        }

        public bool CanStart(CrewDuty duty) => !Busy && duty != CrewDuty.Normal && EstimateTime(duty) > 0f &&
                                               (duty != CrewDuty.Fire || FireReadyIn <= 0f);

        /// <summary>Seconds until the fire has taken hold and can be fought (0 = now, or no fire).</summary>
        public float FireReadyIn => fire != null && fire.Count > 0 ? Mathf.Max(0f, fireTakeHoldTime - fire.OldestAge) : 0f;

        /// <summary>All hands to a job. Not while another runs, not if there is nothing to do; cannot be called off.</summary>
        public bool StartJob(CrewDuty duty)
        {
            if (!CanStart(duty)) return false;
            Duty = duty;
            JobTime = JobLeft = EstimateTime(duty);
            HolesTime = duty == CrewDuty.Leaks ? lastHolesWork / Workforce : 0f;
            Debug.Log($"[Crew] {name}: {DutyText(duty)} — {JobTime:F0} s");
            return true;
        }

        /// <summary>Back to normal duties at once (a new battle, a full repair).</summary>
        public void ResetDuty()
        {
            Duty = CrewDuty.Normal;
            JobTime = JobLeft = 0f;
            if (fire != null) fire.Suppression = 0f;
        }

        public static string DutyText(CrewDuty d) => d switch
        {
            CrewDuty.Leaks => "ALL HANDS TO REPAIRS",
            CrewDuty.Fire => "ALL HANDS TO FIGHT THE FIRE",
            _ => "normal duties",
        };

        /// <summary>
        /// The hands on the work, relative to the reference crew: 830 men do ~4x what a frigate's 200 do, 100 men half.
        /// Job times, pumps and carpenters all scale with it.
        /// </summary>
        public float Workforce => damage != null
            ? Mathf.Clamp(damage.Crew / (float)Mathf.Max(1, referenceCrew), 1f / Mathf.Max(maxCrewSlowdown, 1f), Mathf.Max(maxCrewSpeedup, 1f))
            : 1f;

        float Flooding => damage != null ? Mathf.Clamp01(damage.Flooding) : 0f;

        /// <summary>Speed multiplier from the water in the hold.</summary>
        public float SpeedFactor => 1f - floodedSpeedLoss * Flooding;
        /// <summary>Turn rate multiplier from the water in the hold.</summary>
        public float TurnFactor => 1f - floodedTurnLoss * Flooding;
        /// <summary>How fast holes are plugged: all hands in proportion to the men; the carpenters alone (a small gang) slowly,
        /// only with the square root of the hands.</summary>
        public float PluggingFactor => Duty == CrewDuty.Leaks ? allHandsPlugging * Workforce : Mathf.Sqrt(Workforce);
        public float PumpingFactor => (Duty == CrewDuty.Leaks ? allHandsPumping : 1f) * Workforce;

        void Update()
        {
            if (Busy) Work(Time.deltaTime);
            bool allHands = Busy;
            if (sails != null) sails.CrewTimeScale = allHands ? allHandsSailSlowdown : 1f;
            if (cannons != null) cannons.ReloadScale = (allHands ? allHandsReloadSlowdown : 1f) * (1f + floodedReloadPenalty * Flooding);
        }

        /// <summary>The job goes on: each step does its share of what is left, so it is all done when the time is up.</summary>
        void Work(float dt)
        {
            float share = JobLeft > dt ? dt / JobLeft : 1f;
            float holesLeft = HolesTime - (JobTime - JobLeft);   // the holes first: the water must stop before the masts
            JobLeft = Mathf.Max(0f, JobLeft - dt);
            bool done = JobLeft <= 0f;
            if (Duty == CrewDuty.Leaks && damage != null)
            {
                if (done || holesLeft <= dt) damage.PlugAllUnderwater();
                else damage.PlugUnderwater(damage.UnderwaterHoleArea * dt / holesLeft);
                damage.RepairMasts(mastRepairTo, done ? 1f : share);
            }
            else if (Duty == CrewDuty.Fire && fire != null)
            {
                fire.Suppression = JobProgress;
                if (done) fire.ExtinguishAll();
            }
            if (done)
            {
                Debug.Log($"[Crew] {name}: {DutyText(Duty)} — done");
                Duty = CrewDuty.Normal;
                JobTime = 0f;
                if (fire != null) fire.Suppression = 0f;
            }
        }
    }
}
