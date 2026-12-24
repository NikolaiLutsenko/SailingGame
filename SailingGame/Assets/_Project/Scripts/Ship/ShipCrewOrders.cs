using SailingGame.Combat;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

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
        /// <summary>All hands to haul her off the ground (M16.7): astern to the deep water, then she turns her side to the shore.</summary>
        Refloat,
    }

    /// <summary>
    /// The crew's duty and what it costs. "All hands" jobs (repairs, fire) are timed: once ordered they can be called off
    /// only after cancelAfter seconds, the time comes from the damage (more holes below the waterline, worse masts, more fires = longer; it scales with the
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
        /// <summary>Guns reload this many times slower while all hands are on one job. 2 since 2026-12-14 (v51, #152, the
        /// user's decision; was 3, the scene field allHandsReloadSlowdown): run sea_clean — a quarter of the reloads at
        /// 300-450 m ran with all hands off the guns and took 41 s against 18; with 2, broadsides a ship-minute 1.48 → 1.55.
        /// A constant, not a field: the scene held 3 for every ship. MECHANICS.md → M4.1</summary>
        public const float AllHandsReloadSlowdown = 2f;
        [Tooltip("Holes are plugged this many times faster (on top of the job's own work)")]
        public float allHandsPlugging = 5f;
        [Tooltip("The pumps move this many times more water")]
        public float allHandsPumping = 4f;

        [Header("Repairs: how long")]
        public float repairBaseTime = 5f;
        [Tooltip("Seconds per hole below the waterline")]
        public float repairPerHole = 2f;
        [Tooltip("Seconds per mast fished from wrecked up to the repair limit (scaled by how much there is to do). A big crew " +
                 "does not make it faster (only so many men aloft), a small one slower. 2026-12-11: 19 s divided by the whole " +
                 "crew (a three-decker fished a mast in ~3 s) → 40 s, crew capped at the reference one (MECHANICS.md M4.2)")]
        public float repairPerMast = 40f;
        [Tooltip("Damaged masts are fished up to this health, and masts shot away are hauled back up with it (a repair at sea)")]
        [Range(0f, 1f)] public float mastRepairTo = 0.7f;
        [Tooltip("Seconds to haul up each mast shot away (one after another, with the animation). A big crew does not make " +
                 "it faster (only so many men on the tackles); a crew below the reference one does it slower")]
        public float repairPerFallenMast = 18f;
        [Tooltip("Repairs, after the holes: the rudder is mended up to this health (MECHANICS.md M3.12)")]
        [Range(0f, 1f)] public float rudderRepairTo = 0.7f;
        [Tooltip("...taking this long from shot away to rudderRepairTo, s, for the reference crew")]
        public float rudderRepairTime = 25f;
        [Tooltip("Not used since 2026-12-15 (#187, M3.8): the hull's armour and structure are not mended in battle")]
        [Range(0f, 1f)] public float zoneRepairTo = 0.3f;
        [Tooltip("...this much zone damage a second, for the reference crew (every zone at once)")]
        public float zoneRepairRate = 0.02f;
        [Tooltip("Repairs: the big shot holes in the sails close by this many metres of radius a second, down to small ones")]
        public float sailMendSpeed = 0.03f;
        [Tooltip("Repairs: seconds for the sails' battering from shot holes to be mended away (full crew)")]
        public float sailMendTime = 30f;
        [Tooltip("Once no hole below the waterline is left and every mast stands, the pumps move this many times more water " +
                 "still (on top of all hands at the pumps)")]
        public float dryPumpBoost = 6f;
        [Tooltip("Repairs end when the water in the hold is down to this share of what the hold can take (0..1)")]
        [Range(0f, 0.3f)] public float repairDoneWater = 0.05f;
        [Tooltip("Pumping at the end of the repairs never takes longer than this, s: with much water in the hold the pumps are " +
                 "manned harder (a time the player can count on, not one that swings with the water)")]
        public float maxPumpTime = 40f;
        [Tooltip("The whole repair job (holes, masts, pumps) this many times faster (2026-12-07: +10%)")]
        public float repairSpeed = 1.1f;
        [Tooltip("During the repairs a part of the hands fights a fire too: its damage is held down by this share and it " +
                 "burns out this many times sooner (x = held down 0..1, y = burns out faster)")]
        public Vector2 repairFireFighting = new Vector2(0.5f, 2f);

        [Header("Calling a job off")]
        [Tooltip("An all-hands job can be called off (the same key or button) only this long after it began, s")]
        public float cancelAfter = 20f;

        [Header("Fire: how long")]
        public float fireBaseTime = 8f;
        [Tooltip("Seconds per fire burning (scaled by its size)")]
        public float firePerFire = 15f;
        [Tooltip("A fire must burn this long before the crew can fight it (they have to see it, rig the pumps and buckets)")]
        public float fireTakeHoldTime = 6f;

        /// <summary>Hauling her off the ground (M16.7, #317), s, with her whole crew aboard; fewer men — longer, at most
        /// maxCrewSlowdown times. By her own full crew, not the reference one: a bigger ship is heavier too.</summary>
        public const float RefloatSeconds = 90f;

        [Tooltip("Repairs and fire fighting are done this many times faster than the times above (2026-12-07: +30%)")]
        public float jobSpeed = 1.3f;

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

        [Header("Where the men fell (MECHANICS.md M4.1)")]
        [Tooltip("Sails are set and taken in this much slower with every sail handler lost (x 1 + this x DeckLoss)")]
        public float sailLossSlow = 1f;
        [Tooltip("She turns this much slower with every sail handler lost (x Lerp(1, 1 - this, DeckLoss))")]
        [Range(0f, 1f)] public float turnLossSlow = 0.15f;
        [Tooltip("Guns reload this much slower with every gunner lost (x 1 + this x GunLoss)")]
        public float gunLossSlow = 0.5f;

        public CrewDuty Duty { get; private set; } = CrewDuty.Normal;
        public bool Busy => Duty != CrewDuty.Normal;
        /// <summary>Length of the job under way, s.</summary>
        public float JobTime { get; private set; }
        /// <summary>Time left of the job under way, s.</summary>
        public float JobLeft { get; private set; }
        public float JobProgress => JobTime > 0f ? Mathf.Clamp01(1f - JobLeft / JobTime) : 0f;
        /// <summary>Repairs: the holes are plugged in this first part of the job, s.</summary>
        public float HolesTime { get; private set; }
        /// <summary>Repairs: then the rudder is mended for this long, s.</summary>
        public float RudderTime { get; private set; }
        /// <summary>Repairs: then the sides shot to pieces are shored up for this long, s.</summary>
        public float ZonesTime { get; private set; }
        /// <summary>Repairs: then the masts are fished and those shot away hauled up, s; then the hold is pumped dry.</summary>
        public float MastsTime { get; private set; }
        /// <summary>Repairs: the last part, pumping the hold dry, is under way.</summary>
        public bool Pumping => Duty == CrewDuty.Leaks && pumpPhase;
        /// <summary>Time since the job began, s.</summary>
        public float JobElapsed { get; private set; }

        float plannedHoles, plannedRudder, plannedZones, plannedFish, plannedRaise;
        int plannedFallen;
        bool pumpPhase;
        float pumpStart, pumpPlanned;
        ShipDamage damage;
        ShipSails sails;
        ShipCannons cannons;
        ShipFire fire;
        ShipHelmControl helm;

        void Awake()
        {
            helm = GetComponent<ShipHelmControl>();
            damage = GetComponent<ShipDamage>();
            sails = GetComponent<ShipSails>();
            cannons = GetComponent<ShipCannons>();
            fire = GetComponent<ShipFire>();
        }

        /// <summary>How long the job would take now, s; 0 = nothing to do.</summary>
        public float EstimateTime(CrewDuty duty)
        {
            float work = 0f;
            if (duty == CrewDuty.Refloat) return helm != null && helm.Aground ? RefloatTime : 0f;
            if (duty == CrewDuty.Leaks && damage != null)
            {
                int holes = damage.UnderwaterHoles;
                float masts = damage.MastRepairNeeded(mastRepairTo);
                int fallen = damage.FallenMasts;
                float zones = 0f;   // 2026-12-15 (#187, M3.8, M4.2): the hull's armour and structure are not mended in battle
                float rudderNeed = Mathf.Max(0f, rudderRepairTo - damage.RudderHealth);
                if (holes == 0 && masts < 0.01f && fallen == 0 && zones < 0.02f && rudderNeed < 0.02f && !damage.PumpsHit &&
                    damage.Flooding <= repairDoneWater) return 0f;
                float speed = Workforce * Mathf.Max(jobSpeed, 0.1f) * Mathf.Max(repairSpeed, 0.1f);
                // #117: the knobs — the holes and the pumps by theirs, the rudder and the masts by the repairs'
                plannedHoles = (repairBaseTime + repairPerHole * holes) / speed / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Pumps);
                speed *= SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Repair);
                plannedRudder = rudderNeed >= 0.02f ? rudderRepairTime * rudderNeed / Mathf.Max(rudderRepairTo, 0.1f) / speed : 0f;
                plannedZones = zones >= 0.02f ? zones / Mathf.Max(ZoneRate, 1e-4f) : 0f;
                plannedFish = masts >= 0.01f ? repairPerMast * masts / Mathf.Max(mastRepairTo, 0.1f) / FishSpeed : 0f;
                plannedFallen = fallen;
                // Masts shot away, one after another; the parts shot away (topmasts, topgallants) go up as their masts are fished
                damage.PartsDown(out float partsTime);
                plannedRaise = fallen * RaiseTime + partsTime;
                // The water now, pumped by all hands (boosted: by then no hole is left), never longer than maxPumpTime
                return plannedHoles + plannedRudder + plannedZones + plannedFish + plannedRaise + PumpTime(WaterToPump, true);
            }
            else if (duty == CrewDuty.Fire && fire != null)
            {
                float size = fire.TotalSize;
                if (fire.Count == 0) return 0f;
                work = fireBaseTime + firePerFire * size;
                // Only so many men fit round a fire with buckets and hoses: more hands help, but far from in proportion
                return work / Mathf.Sqrt(Workforce) / Mathf.Max(jobSpeed, 0.1f) / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.FireFight);
            }
            if (work <= 0f) return 0f;
            return work / Workforce / Mathf.Max(jobSpeed, 0.1f);
        }

        /// <summary>How long hauling her off takes with the men she has now, s.</summary>
        public float RefloatTime => RefloatSeconds / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Refloat) /
            (damage != null ? Mathf.Clamp(damage.Crew / (float)Mathf.Max(1, damage.crewMax), 1f / Mathf.Max(maxCrewSlowdown, 1f), 1f) : 1f);

        public bool CanStart(CrewDuty duty) => !Busy && duty != CrewDuty.Normal && EstimateTime(duty) > 0f &&
                                               (duty != CrewDuty.Fire || FireReadyIn <= 0f);

        /// <summary>Seconds until the fire has taken hold and can be fought (0 = now, or no fire).</summary>
        public float FireReadyIn => fire != null && fire.Count > 0 ? Mathf.Max(0f, fireTakeHoldTime - fire.OldestAge) : 0f;

        /// <summary>The job under way can be called off now (it has run at least cancelAfter seconds).</summary>
        public bool CanCancel => Busy && JobElapsed >= cancelAfter;
        /// <summary>Seconds until the job under way can be called off (0 = now).</summary>
        public float CancelIn => Busy ? Mathf.Max(0f, cancelAfter - JobElapsed) : 0f;

        /// <summary>Call the job off (the same key or button as started it): back to normal duties, what is done stays done.</summary>
        public bool CancelJob()
        {
            if (!CanCancel) return false;
            Debug.Log($"[Crew] {name}: {DutyText(Duty)} — called off after {JobElapsed:F0} s");
            ResetDuty();
            return true;
        }

        /// <summary>The job's key or button: start it, or call it off if it is the one under way.</summary>
        public bool Toggle(CrewDuty duty) => Duty == duty ? CancelJob() : StartJob(duty);

        /// <summary>All hands to a job. Not while another runs, not if there is nothing to do.</summary>
        public bool StartJob(CrewDuty duty)
        {
            if (!CanStart(duty)) return false;
            Duty = duty;
            JobTime = JobLeft = EstimateTime(duty);
            JobElapsed = 0f;
            pumpPhase = false;
            if (duty == CrewDuty.Refloat) helm.BeginRefloat();
            HolesTime = duty == CrewDuty.Leaks ? plannedHoles : 0f;
            RudderTime = duty == CrewDuty.Leaks ? plannedRudder : 0f;
            ZonesTime = duty == CrewDuty.Leaks ? plannedZones : 0f;
            MastsTime = duty == CrewDuty.Leaks ? plannedFish + plannedRaise : 0f;
            Debug.Log($"[Crew] {name}: {DutyText(duty)} — {JobTime:F0} s");
            return true;
        }

        /// <summary>Back to normal duties at once (a new battle, a full repair).</summary>
        public void ResetDuty()
        {
            Duty = CrewDuty.Normal;
            JobTime = JobLeft = JobElapsed = 0f;
            pumpPhase = false;
            if (fire != null) fire.Suppression = 0f;
        }

        /// <summary>Zone damage shored up a second (all hands, every zone at once).</summary>
        float ZoneRate => zoneRepairRate * Workforce * Mathf.Max(repairSpeed, 0.1f);

        /// <summary>Fishing the masts: only so many men aloft — not faster with a big crew, slower with a small one.</summary>
        float FishSpeed => SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Repair) * Mathf.Min(Workforce, 1f) * Mathf.Max(jobSpeed, 0.1f) * Mathf.Max(repairSpeed, 0.1f);

        /// <summary>Seconds to haul up one mast: not faster with a big crew, slower with a small one.</summary>
        float RaiseTime => repairPerFallenMast / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Repair) / Mathf.Min(Workforce, 1f) / Mathf.Max(repairSpeed, 0.1f);

        /// <summary>All hands at the pumps, m³/s (boosted: no hole left and every mast standing).</summary>
        float AllHandsPumps(bool boosted) =>
            (damage != null ? damage.PumpRateNow : 0.3f) * allHandsPumping * Workforce * Mathf.Max(repairSpeed, 0.1f) *
            (boosted ? Mathf.Max(dryPumpBoost, 1f) : 1f);

        /// <summary>Water above the level the repairs stop at, m³.</summary>
        float WaterToPump => damage != null && damage.Flooding > repairDoneWater
            ? damage.WaterVolume * (1f - repairDoneWater / Mathf.Max(damage.Flooding, 1e-4f)) : 0f;

        float PumpTime(float water, bool boosted) =>
            water > 0.01f ? Mathf.Min(water / Mathf.Max(AllHandsPumps(boosted), 1e-3f), MaxPumpTime) : 0f;

        /// <summary>The pumps at the end of the repairs, m³/s: all hands, and harder if that would take longer than maxPumpTime.</summary>
        float FinalPumps => Mathf.Max(AllHandsPumps(Dry), pumpMinRate);
        float pumpMinRate;
        float MaxPumpTime => maxPumpTime / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Pumps);

        /// <summary>Holes and masts done: the pumps get the boost.</summary>
        bool Dry => damage != null && damage.UnderwaterHoles == 0 && damage.FallenMasts == 0 && !damage.RaisingMast;

        public static string DutyText(CrewDuty d) => d switch
        {
            CrewDuty.Leaks => "ALL HANDS TO REPAIRS",
            CrewDuty.Fire => "ALL HANDS TO FIGHT THE FIRE",
            CrewDuty.Refloat => "ALL HANDS TO HAUL HER OFF",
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
        public float TurnFactor => (1f - floodedTurnLoss * Flooding) * (damage != null ? 1f - turnLossSlow * damage.DeckLoss : 1f);
        /// <summary>How fast holes are plugged: all hands in proportion to the men; the carpenters alone (a small gang) slowly,
        /// only with the square root of the hands.</summary>
        public float PluggingFactor => Duty == CrewDuty.Leaks ? allHandsPlugging * Workforce : Mathf.Sqrt(Workforce);
        public float PumpingFactor => Duty != CrewDuty.Leaks ? Workforce
            : pumpPhase ? FinalPumps / Mathf.Max(damage != null ? damage.PumpRateNow : 0.3f, 1e-4f)
            : allHandsPumping * Workforce * Mathf.Max(repairSpeed, 0.1f);

        void Update()
        {
            using var perfTimer = SailingGame.Core.PerfTimer.Measure("CrewOrders");
            if (Busy) Work(Time.deltaTime);
            // Repairs under way and a fire aboard: some of the hands fight it too
            if (Duty == CrewDuty.Leaks && fire != null)
            {
                fire.Suppression = fire.Count > 0 ? Mathf.Clamp01(repairFireFighting.x) : 0f;
                if (fire.Count > 0 && repairFireFighting.y > 1f) fire.BurnFaster(Time.deltaTime * (repairFireFighting.y - 1f));
            }
            bool allHands = Busy;
            float deckLoss = damage != null ? damage.DeckLoss : 0f, gunLoss = damage != null ? damage.GunLoss : 0f;
            float shock = damage != null ? damage.Shock : 0f;   // M4.4: men just lost
            if (sails != null) sails.CrewTimeScale = (allHands ? allHandsSailSlowdown : 1f) * (1f + sailLossSlow * deckLoss) * (1f + shock) / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.SailWork);
            if (cannons != null) cannons.ReloadScale = (allHands ? AllHandsReloadSlowdown : 1f) * (1f + floodedReloadPenalty * Flooding) *
                                                       (1f + gunLossSlow * gunLoss) * (1f + shock);
        }

        /// <summary>
        /// The job goes on. Fire: each step puts out its share, it is out when the time is up. Repairs, in turn: plug the
        /// holes below the waterline; fish the damaged masts and haul up those shot away, one after another; pump the hold
        /// dry — the job ends only when it is dry (holes made meanwhile are plugged by all hands as they come).
        /// </summary>
        void Work(float dt)
        {
            JobElapsed += dt;
            bool done;
            if (Duty == CrewDuty.Leaks && damage != null)
            {
                float t = JobElapsed;
                // 1. Holes
                if (t < HolesTime) damage.PlugUnderwater(damage.UnderwaterHoleArea * dt / Mathf.Max(HolesTime - t + dt, dt));
                else if (t - dt < HolesTime) { damage.PlugAllUnderwater(); damage.RepairPumps(); }
                // 2. The rudder (MECHANICS.md M3.12)
                float rudderEnd = HolesTime + RudderTime;
                if (t >= HolesTime && t - dt < rudderEnd)
                    damage.RepairRudder(rudderRepairTo, t >= rudderEnd ? 1f : rudderRepairTo * dt / Mathf.Max(RudderTime, dt));
                // 3. (the sides were shored up here until 2026-12-15; the hull is not mended in battle now, ZonesTime = 0)
                float shoreEnd = rudderEnd + ZonesTime;
                // 4. Masts: fishing over the whole masts part, a fallen one hauled up whenever none is on its way up
                float mastsEnd = shoreEnd + MastsTime;
                if (t >= shoreEnd && t - dt < mastsEnd)
                {
                    float left = mastsEnd - t + dt;
                    damage.RepairMasts(mastRepairTo, t >= mastsEnd ? 1f : dt / Mathf.Max(left, dt));
                }
                if (t >= shoreEnd && !damage.RaisingMast && damage.FallenMasts > 0) damage.RaiseNextMast(RaiseTime, mastRepairTo);
                if (t >= shoreEnd) damage.RaiseDueParts();   // a topgallant waits for its topmast to stand
                // The sails mended all through the job (the big holes down to small ones)
                if (sails != null)
                {
                    float rate = Mathf.Min(Workforce, 1f) * Mathf.Max(repairSpeed, 0.1f) * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Repair);
                    sails.Mend(sailMendSpeed * rate * dt, rate * dt / Mathf.Max(sailMendTime, 1f));
                }
                // 5. Pump her dry
                bool mastsDone = t >= mastsEnd && !damage.RaisingMast && !damage.RaisingBowsprit && damage.FallenMasts == 0 && !damage.RaisingPart;
                if (!pumpPhase && mastsDone)
                {
                    pumpPhase = true;
                    pumpStart = t;
                    float water = WaterToPump;
                    pumpMinRate = water > 0.01f ? water / Mathf.Max(MaxPumpTime, 1f) : 0f;
                    pumpPlanned = water > 0.01f ? water / FinalPumps : 0f;
                    Debug.Log($"[Crew] {name}: holes and masts done — pumping the hold out ({damage.Flooding * 100f:F0}% water, " +
                              $"down to {repairDoneWater * 100f:F0}%, ~{pumpPlanned:F0} s)");
                }
                if (pumpPhase)
                {
                    // Time left from the water above the stop level and the pumps (steady: new holes are plugged by all hands as they come)
                    JobLeft = WaterToPump / Mathf.Max(FinalPumps, 1e-3f);
                    // Never for ever: if the sea keeps gaining (more holes than the hands can plug), give it up
                    bool stuck = t - pumpStart > 2f * pumpPlanned + 20f;
                    if (stuck) Debug.Log($"[Crew] {name}: the pumps cannot gain on the water — repairs stopped");
                    done = damage.Flooding <= repairDoneWater || stuck;
                    if (done) JobLeft = 0f;
                }
                else
                {
                    JobLeft = Mathf.Max(0f, mastsEnd - t) + (damage.RaisingMast ? RaiseTime * 0.5f : 0f) +
                              damage.FallenMasts * RaiseTime + PumpTime(WaterToPump, true);
                    done = false;
                }
                JobTime = JobElapsed + JobLeft;
            }
            else
            {
                JobLeft = Mathf.Max(0f, JobLeft - dt);
                done = JobLeft <= 0f;
                if (Duty == CrewDuty.Fire && fire != null)
                {
                    fire.Suppression = JobProgress;
                    if (done) fire.ExtinguishAll();
                }
            }
            if (done)
            {
                Debug.Log($"[Crew] {name}: {DutyText(Duty)} — done");
                Duty = CrewDuty.Normal;
                JobTime = 0f;
                pumpPhase = false;
                if (fire != null) fire.Suppression = 0f;
            }
        }
    }
}
