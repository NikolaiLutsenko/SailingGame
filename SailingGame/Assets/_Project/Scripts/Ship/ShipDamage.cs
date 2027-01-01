using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.Ocean;
using SailingGame.UI.Toolkit;
using UnityEngine;
using UnityEngine.UIElements;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.Ship
{
    /// <summary>
    /// Damage model of a ship (one module for every ship), driven by <see cref="CannonballSystem.HitShip"/>.
    /// - Every part the hit zones know (hull, each mast, yard and sail) has health; for now masts, yards and sails
    ///   only count their damage (breaking and effects on sailing come next).
    /// - Hull: every shot hole is kept in ship space. Water comes in through each hole by Torricelli's law,
    ///   driven by how deep the hole is under the water outside and above the water inside: holes below the waterline
    ///   leak all the time, holes just above it when a wave or the heel puts them under.
    /// - The water in the hold has weight: it settles toward the low side and end (free surface, with a lag),
    ///   and water coming in lands by its hole first, so the damaged side lists and its holes go deeper.
    /// - Pumps take water out at a steady rate (later tied to the crew).
    /// - When the deck goes under (or the ship rolls over) she founders: the hold floods and she goes down.
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(ShipHull))]
    public class ShipDamage : MonoBehaviour
    {
        const float WaterDensity = 1025f;
        const float DischargeCoefficient = 0.6f;

        [Header("Shot holes (12-pounder)")]
        [Tooltip("Radius of the hole where a ball went in, m (the ball is ~0.12 m across; splintered edges make it larger)")]
        public Vector2 entryHoleRadius = new Vector2(0.07f, 0.10f);
        [Tooltip("Radius of the hole where a ball came out (wood torn outward), m")]
        public Vector2 exitHoleRadius = new Vector2(0.11f, 0.17f);
        [Tooltip("A ball stuck in the side plugs most of its hole")]
        [Range(0f, 1f)] public float stuckHoleOpen = 0.3f;
        [Tooltip("A hole below the waterline is this much bigger (and a ball stuck there leaves it fully open): a shot " +
                 "'between wind and water' was the one that sank ships")]
        public float underwaterHoleScale = 2.5f;
        [Tooltip("A new hole this close to an old one makes that one bigger, m")]
        public float mergeDistance = 0.35f;

        [Header("Flooding")]
        [Tooltip("Game-time speed-up of the leaks (a real frigate takes hours to sink from shot holes)")]
        public float leakScale = 3f;
        [Tooltip("Holes below the waterline let the sea in this many times faster (on top of leakScale; water going out is not changed)")]
        public float underwaterLeakBoost = 1.5f;
        [Tooltip("Pumps, m^3 of water per second (game time), worked by the reference crew (ShipCrewOrders.referenceCrew): more men, more water")]
        public float pumpRate = 0.3f;
        [Tooltip("The hull is shot to pieces (the ship sinks) when its HP falls to this share of the full, 0..1")]
        [Range(0f, 0.1f)] public float brokenUpAt = 0.01f;
        [Tooltip("Carpenters plug holes, m² of hole per second for the reference crew (normal duties; the lowest leaking hole first). " +
                 "All hands to the leaks: faster (ShipCrewOrders)")]
        public float plugRate = 0.0006f;
        [Tooltip("On normal duties the carpenters cope with this many holes below the waterline (reference crew; grows with the " +
                 "square root of the hands). With more they cannot keep up and stop gaining on them: all hands to the leaks is needed")]
        public int carpentersCope = 3;
        [Tooltip("Share of the hull's box (length x beam x keel-to-deck) that holds water")]
        [Range(0.3f, 1f)] public float holdCoefficient = 0.62f;
        [Tooltip("How far the water runs to the low side (1 = a free surface across the whole hold)")]
        [Range(0f, 1f)] public float freeSurface = 0.6f;
        [Tooltip("Seconds for the water to settle after the ship tilts")]
        public float sloshTime = 4f;
        [Tooltip("How often the water height outside every hole is measured, s")]
        public float sampleInterval = 0.1f;

        [Header("Sinking")]
        [Tooltip("The ship founders when the deck amidships is this deep under the water (m) for a moment, with the hold this flooded")]
        public float founderDeckDepth = 0.3f;
        [Range(0f, 1f)] public float founderMinFlooding = 0.6f;
        [Tooltip("...or when the ship heels this far, degrees")]
        public float founderHeel = 55f;
        [Tooltip("While foundering the open deck takes water this fast, m^3/s")]
        public float founderFloodRate = 25f;
        [Tooltip("While foundering the ship loses this share of its buoyancy (air escaping, deck under), reached in founderTime")]
        [Range(0f, 1f)] public float founderLostBuoyancy = 0.5f;
        public float founderTime = 15f;
        [Tooltip("A repair in place sets a ship upright when she is heeled or pitched more than this (or foundering), degrees")]
        public float refloatTilt = 25f;
        [Tooltip("Once the deck is this deep, the wreck is gone, m")]
        public float goneDepth = 35f;

        [Header("How strongly the ship is built (1 = a frigate; a first-rate's 60 cm of oak ~1.6)")]
        [Tooltip("Thickness of the sides: a ball loses this many times more speed going through them (more balls stay " +
                 "in the timbers, fewer come out the far side) and the holes are this many times smaller in area")]
        public float hullToughness = 1f;
        [Tooltip("Masts, yards and sails: every hit takes this many times less of a section's 100 HP")]
        public float rigToughness = 1f;

        [Header("Hull strength (HP): her sides' armour by her class, the structure the same for every ship (M3.1, M3.8)")]
        [Tooltip("The measure of her planking by her class: the armour of her sides, bow and stern is a share of it " +
                 "(sideArmour, bowArmour, sternArmour). A frigate ~1000, a first-rate ~3400")]
        public float hullHPMax = 1000f;
        /// <summary>HP of her structure: frames, beams, knees. The same for every ship; at 0 she breaks up and sinks (M3.1).</summary>
        public const float StructureHPAll = 600f;
        [Tooltip("HP a full-speed round shot through the side takes (times AmmoType.hullHPScale), divided by hullToughness; " +
                 "coming out the far side a third. 2026-12-07: 8 -> 11.2 (+40%): a first-rate goes down in ~3-4 broadsides of a first-rate")]
        public float hullHitHP = 16f;
        [Tooltip("HP a fire of ordinary size burns away per second (less as the crew beats it down)")]
        public float fireHPPerSecond = 3f;

        [Header("Fire from hits")]
        [Tooltip("Chance a full-speed round shot through the side above the water sets the ship on fire (burning wad, hot iron " +
                 "in the splinters, a lantern or cartridge hit), times AmmoType.hullDamage")]
        [Range(0f, 0.2f)] public float fireChancePerHit = 0.025f;
        [Tooltip("No new fire from hits while this many already burn")]
        public int maxFiresFromHits = 4;
        [Tooltip("Men a full fire kills per second near it, on average (burns, smoke, men jumping over the side)")]
        public float fireCrewKillsPerSecond = 0.25f;
        [Tooltip("Guns this close to a fire are damaged by it, m")]
        public float fireGunRadius = 4f;
        [Tooltip("Damage per second (of a gun's 100) a full fire does to a gun right next to it")]
        public float fireGunDamagePerSecond = 4f;

        [Header("Battered look")]
        [Tooltip("Every time the hull loses this share of its HP, wreckage is spread somewhere on its sides (not only " +
                 "where the balls struck); the surface shader also grows grime, chipped paint and smoke streaks all over")]
        public float scatterEveryHealth = 0.04f;

        [Header("Crew needed to work the ship")]
        [Tooltip("Below this share of the full crew there are not enough hands to sail and fight the ship: it is lost " +
                 "(a bigger ship needs more men: 12% of a frigate's 250 is 30, of a first-rate's 850 is 102)")]
        [Range(0f, 0.5f)] public float minCrewShare = 0.12f;

        [Header("Part health (a full-speed hit takes this much of 100)")]
        public float hullHitDamage = 1f;
        [Tooltip("Each mast's section (its spar, yards and sails) has sectionHP; these hits take from it")]
        public float mastHitDamage = 25f;
        public float yardHitDamage = 10f;
        public float sailHitDamage = 2.8f;   // 2026-12-07: -30% (chain and grape are multiples of it)
        // Looks only (#42): how hard a sail's ripples jerk (as a gust's hit, 1 = the hardest) and how far the canvas
        // is dragged along the shot (m) when a chain shot / round shot tears through it. Consts, not fields: an incremental build keeps a
        // field's first default in the scene's cached data, so a changed default never reached the game
        public const float ChainSailKick = 1.5f, RoundSailKick = 1f, ChainSailRipple = 3f, RoundSailRipple = 1.5f;
        [Tooltip("HP of each mast's section (spar, yards, sails) against the hits above (2026-12-07: x1.5 = 150; 2026-12-08: +33% = 200, MECHANICS.md M2.1)")]
        public float sectionHP = 220f;   // 2026-12-09: +10% (was 200), MECHANICS.md M2.1
        const float leanAt = 60f, topgallantAt = 70f, topmastAt = 85f;
        const float leanChance = 0.5f, breakTopChance = 0.10f, breakMiddleChance = 0.15f, secondBreakChance = 0.80f;
        [Tooltip("Ship speed with every section at 0 HP (share of full speed); between, speed follows the sections' average")]
        [Range(0f, 1f)] public float speedWithNoRig = 0f;

        [Header("Crew (a simple count until Stage 4)")]
        public int crewMax = 200;
        [Tooltip("Killed by a hit through the side below the gun deck (the hold), min..max. Hits at gun-deck height and " +
                 "shots sweeping the deck kill as the shot type says (AmmoType)")]
        public Vector2Int killedBelowDeck = new Vector2Int(0, 1);
        [Tooltip("Killed by falling wreckage when a mast or yard is hit, min..max")]
        public Vector2Int killedSpar = new Vector2Int(0, 2);
        [Tooltip("Gun crew killed when their gun is wrecked, min..max")]
        public Vector2Int killedWithGun = new Vector2Int(1, 3);

        [Header("Guns")]
        [Tooltip("A shot passing this close to a gun (m) does it full damage; it falls to nothing at gunHitFar")]
        public float gunHitNear = 0.5f;
        public float gunHitFar = 1.2f;
        [Tooltip("Damage (of a gun's 100) a round shot does passing right by it (times AmmoType.gunDamage, ±20%)")]
        public float gunHitDamage = 130f;

        // Hull parts (MECHANICS.md M3.8). Consts, not fields: an incremental build keeps a new field's first default in the
        // scene's cached data, so a tuned default never reached the game (#42)
        /// <summary>Armour HP of each side, of her bow (thinner) and of her stern (the thinnest): shares of hullHPMax.</summary>
        public const float SideArmour = 0.45f, BowArmour = 0.22f, SternArmour = 0.18f;
        /// <summary>Her bow and her stern are each this share of her length; between them the two sides.</summary>
        public const float EndLength = 0.12f;
        /// <summary>
        /// A ball that went through armour still standing: this share of its HP goes on into the structure (one stuck in
        /// the planking or glancing off: none; armour at 0: all of it).
        /// </summary>
        /// <summary>Shot takes this many times its HP off armour (the structure's share is of the shot's own HP).</summary>
        public const float ArmourDamage = 1.2f;   // 2026-12-15 (the user, after playing: damage to the armour a little stronger)
        public const float PenetrationToStructure = 0.08f;   // 2026-12-16 (#198): 0.1 -> 0.08; 2026-12-15: 0.2 -> 0.1 (the user, after playing frigates: the armour should go faster, the structure slower)
        [Header("Hull parts (MECHANICS.md M3.8)")]
        [Tooltip("Armour shot away stops this much less of a ball's speed (x 1 - this x the part's damage)")]
        public float fatiguePenetration = 0.4f;

        /// <summary>
        /// Her stern (transom) and her bow are this thick against her side: a ball in from that end loses this share of
        /// the side's speed loss (M3.9). Consts (see above: a field's tuned default never reached the built scene).
        /// </summary>
        public const float SternToughness = 0.3f, BowToughness = 0.4f;   // 2026-12-16 (#198, the user): 0.4 -> 0.3, 0.7 -> 0.4
        [Header("Angle and penetration (MECHANICS.md M3.9)")]
        [Tooltip("A ball glancing off the side takes this share of the HP of a hit (no men, no guns, no hole, no fire)")]
        public float glanceDamage = 0.25f;
        [Tooltip("A round shot stuck in the side kills this share of the men (splinters only)")]
        public float stuckCrew = 0.25f;

        [Header("Raking fire (MECHANICS.md M3.10)")]
        [Tooltip("A full-speed ball in through her stern or bow runs this far along her decks, m (x its energy left)")]
        public float rakeRunFull = 45f;
        /// <summary>A raking ball runs its full way along the decks from this speed after the planking, m/s (M3.10).</summary>
        public const float RakeFullSpeed = 90f;
        /// <summary>
        /// A ball that runs her whole length takes this much more hull HP (M3.10): ×(1 + RakeHull × run / length). All of
        /// it by the rule of any hit (M3.8): the armour of the end it came in through first, her structure once that is gone.
        /// </summary>
        // 2026-12-16 (#198, the user: "her stern whole and 40% of the structure gone"): 2.5 -> 1.8, and through the end's
        // armour (it went straight into the structure, past the armour, x StructureScale)
        // 2026-12-11: 1.5 -> 2.5 the same day (the user: a rake should clearly beat a broadside)
        public const float RakeHull = 1.8f;
        [Tooltip("Men killed x (1 + this x run / length)...")]
        public float rakeCrew = 3f;      // 2026-12-11 (v30): 2 -> 3 (the user: a rake x3 the men of a broadside)
        [Tooltip("...at most this many times")]
        public float rakeCrewMax = 4f;   // 2026-12-11 (v30): 3 -> 4
        [Tooltip("At most this many guns hit by one raking ball (each next one 25% less)")]
        public int rakeGunsMax = 3;

        [Header("Grape on whole and shattered sides (MECHANICS.md M3.8)")]
        [Tooltip("Men killed by grape x this against a whole side, up to grapeWrecked against one shot to pieces")]
        public float grapeIntact = 0.6f;
        public float grapeWrecked = 1.3f;

        [Header("Powder magazines (MECHANICS.md M3.11)")]
        [Tooltip("A big fire (size 1.5 and more) this close to a magazine (m, across the deck) heats it")]
        public float magazineRadius = 8f;
        [Tooltip("Heat at which the magazine is in danger (everyone is warned, the countdown runs)")]
        public float magazineWarn = 20f;
        [Tooltip("Then this much more heat (≈ seconds of one big fire) and it blows up")]
        public float magazineFuse = 26f;   // 2026-12-15: 20 -> 26 (the user: a ship blowing up a little rarer); the scenes carry it
        [Header("Magazine explosion (MECHANICS.md M3.11)")]
        [Tooltip("Ships within this distance, m, are hurt by the blast (k = 1 - distance / radius)")]
        public float blastRadius = 80f;
        [Tooltip("Hull HP a ship right by the blast loses (x k)")]
        public float blastHP = 600f;
        [Tooltip("Share of her full crew a ship right by the blast loses (x k)")]
        public float blastCrew = 0.15f;

        [Header("Rudder and wheel (MECHANICS.md M3.12)")]
        [Tooltip("Damage (of the rudder's 100) a full-speed round shot does to it (x AmmoType.hullHPScale)")]
        public float rudderHitDamage = 35f;
        [Tooltip("A ball in through her stern that went through hits the tiller under the deck with this chance")]
        [Range(0f, 1f)] public float tillerChance = 0.3f;
        [Tooltip("The rudder shot to pieces jams where it was for this long, s (the helm does nothing)")]
        public float rudderJamTime = 12f;
        [Tooltip("The wheel hit: the helm does nothing for this long, s (the rudder stays where it was)")]
        public float wheelDownTime = 10f;

        [Header("Modules (MECHANICS.md M3.13)")]
        [Tooltip("A ball's path through her passes this close to a module's centre (m) to hit it")]
        public float moduleRadius = 1.5f;
        [Tooltip("The pumps hit: they move this share of the water until mended (with the holes)")]
        [Range(0f, 1f)] public float pumpsHitRate = 0.5f;
        [Tooltip("The galley hit: it starts a fire with this chance")]
        [Range(0f, 1f)] public float galleyFireChance = 0.35f;
        [Tooltip("Grape over the deck by the wheel: one broadside hits it with this chance")]
        [Range(0f, 1f)] public float wheelGrapeChance = 0.25f;
        [Tooltip("A gun wrecked by a hit: its cartridges go off with this chance (at most once per enemy broadside)")]
        [Range(0f, 1f)] public float chargeBlastChance = 0.15f;
        [Tooltip("Men a cartridge going off kills")]
        public Vector2Int chargeBlastKills = new Vector2Int(3, 8);
        [Tooltip("Guns this close to it (m) take chargeBlastGunDamage")]
        public float chargeBlastRadius = 3f;
        public float chargeBlastGunDamage = 60f;

        [Header("Where the men fell (MECHANICS.md M3.4, M4.1)")]
        [Tooltip("Share of the crew on deck and aloft (sail handlers); the rest serve the guns")]
        [Range(0.05f, 0.95f)] public float deckCrewShare = 0.3f;

        [Header("Status bars")]
        public bool showStatus = true;
        public float barHeight = 9f;

        public struct Hole
        {
            public Vector3 local;   // ship space, on the hull side
            public float area;      // m^2
            public float outsideY;  // water height outside, sampled
            public bool wet;        // has had the sea over it (the ship settled or heeled): leaks, so it is on the carpenters' list
        }

        public static readonly List<ShipDamage> All = new List<ShipDamage>();

        public IReadOnlyList<Hole> Holes => holes;
        /// <summary>Water in the hold, m^3.</summary>
        public float WaterVolume { get; private set; }
        /// <summary>Water in the hold as a share of what puts the deck under (1 = deck awash).</summary>
        public float Flooding => reserveVolume > 0f ? WaterVolume / reserveVolume : 0f;
        public int LeakingHoles { get; private set; }
        /// <summary>Net water coming in, m^3/s (negative = pumps winning).</summary>
        public float Inflow { get; private set; }
        /// <summary>Water the pumps throw over the side now, m³/s.</summary>
        public float PumpFlow { get; private set; }
        public bool Foundering { get; private set; }
        /// <summary>The buoyancy she has lost foundering, as a weight, N (0 afloat; ShipBuoyancy's RealSea added mass reads it).</summary>
        public float FounderLoad { get; private set; }
        public float Heel => Mathf.Asin(Mathf.Clamp(transform.right.y, -1f, 1f)) * Mathf.Rad2Deg;
        public int Crew { get; private set; }
        /// <summary>Men killed on deck and aloft (sail handlers): over the deck, the upper works, falling spars (M3.4).</summary>
        public int DeckKilled { get; private set; }
        /// <summary>Men killed on the gun decks and below (gun crews).</summary>
        public int GunKilled { get; private set; }
        /// <summary>0..1: share of the sail handlers lost.</summary>
        public float DeckLoss => Mathf.Clamp01(DeckKilled / Mathf.Max(crewMax * deckCrewShare, 1f));
        /// <summary>0..1: share of the gun crews lost.</summary>
        public float GunLoss => Mathf.Clamp01(GunKilled / Mathf.Max(crewMax * (1f - deckCrewShare), 1f));
        /// <summary>HP of her structure left (0..structureHP): at 0 she breaks up and sinks.</summary>
        public float StructureHP { get; private set; }
        public float StructureMax => StructureHPAll * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Structure);
        public float StructureHealth => Mathf.Clamp01(StructureHP / StructureMax);
        /// <summary>
        /// HP of shot she can still take through her weaker side before she breaks up: her structure and that side's
        /// armour (what the bot and the records reckon her hull by).
        /// </summary>
        public float HullHP => StructureHP <= 0f ? 0f : StructureHP + Mathf.Min(armour[(int)HullPart.Port], armour[(int)HullPart.Starboard]);
        /// <summary>The same of a whole ship.</summary>
        public float HullHPFull => StructureMax + ArmourMax(HullPart.Port);
        /// <summary>0..1: HullHP of HullHPFull (1 = whole, 0 = breaking up).</summary>
        public float HullHealth => Mathf.Clamp01(HullHP / HullHPFull);
        /// <summary>
        /// Everything of her hull still standing, HP: the structure and the armour of every part. Its fall between two
        /// moments is the hull HP she lost (the broadside report, the records; a share of hullHPMax as before).
        /// </summary>
        public float HullPoints
        {
            get { float s = StructureHP; for (int i = 0; i < PartCount; i++) s += armour[i]; return s; }
        }
        /// <summary>Numbers set for a 1000 HP hull (fire, a magazine's blast, a raking ball's run) against her structure.</summary>
        float StructureScale => StructureHPAll / 1000f;
        /// <summary>The fewest men that can still work her.</summary>
        public int MinCrew => Mathf.CeilToInt(crewMax * minCrewShare);
        /// <summary>Too few men left to sail and fight her: she is out of the fight.</summary>
        public bool Unmanned => Crew < MinCrew;
        /// <summary>Out of the fight for good: sinking (water or hull broken) or not enough hands.</summary>
        public bool Defeated => Foundering || Unmanned || !gameObject.activeInHierarchy;
        public int MastCount => sectionDamage.Length;

        // ------------------------------------------------------------------ hull parts (MECHANICS.md M3.8)

        /// <summary>The armoured parts of her hull: two sides, the bow and the stern.</summary>
        public enum HullPart { Port, Starboard, Bow, Stern }
        public const int PartCount = 4;
        readonly float[] armour = new float[PartCount];   // HP left

        public float ArmourMax(HullPart p) =>
            Mathf.Max(hullHPMax * (p == HullPart.Bow ? BowArmour : p == HullPart.Stern ? SternArmour : SideArmour) * ArmourTune(p), 1f);
        static float ArmourTune(HullPart p) => SailingGame.Core.CombatTune.Get(p == HullPart.Bow ? SailingGame.Core.Knob.ArmourBow
            : p == HullPart.Stern ? SailingGame.Core.Knob.ArmourStern : SailingGame.Core.Knob.ArmourSide);

        // #117: a knob of her HP moved in battle — what is left of each part stays the same share of its new full
        readonly float[] fullWas = new float[PartCount + 1];
        void KeepFull()
        {
            for (int i = 0; i < PartCount; i++) fullWas[i] = ArmourMax((HullPart)i);
            fullWas[PartCount] = StructureMax;
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void FollowTheKnobs()
        {
            SailingGame.Core.CombatTune.Changed -= RescaleAll;
            SailingGame.Core.CombatTune.Changed += RescaleAll;
        }
        static void RescaleAll()
        {
            foreach (var d in All)
            {
                if (d == null || d.fullWas[PartCount] <= 0f) continue;
                for (int i = 0; i < PartCount; i++) d.armour[i] *= d.ArmourMax((HullPart)i) / d.fullWas[i];
                d.StructureHP *= d.StructureMax / d.fullWas[PartCount];
                d.KeepFull();
            }
        }
        public float ArmourHP(HullPart p) => armour[(int)p];
        /// <summary>0..1: 1 = whole, 0 = shot away.</summary>
        public float ArmourHealth(HullPart p) => Mathf.Clamp01(armour[(int)p] / ArmourMax(p));
        /// <summary>0..1: 0 = whole, 1 = shot away.</summary>
        public float PartDamage(HullPart p) => 1f - ArmourHealth(p);

        /// <summary>
        /// The part at a point in ship space: her bow and stern are the last endLength of her each (and wherever a ball
        /// came in end-on, <paramref name="end"/> ±1), the rest is the side the point is on.
        /// </summary>
        public HullPart PartAt(Vector3 local, sbyte end = 0)
        {
            float u = (local.z - hull.zMin) / Mathf.Max(hull.Length, 1f);
            if (hull.bowSign < 0f) u = 1f - u;
            if (end > 0 || u > 1f - EndLength) return HullPart.Bow;
            if (end < 0 || u < EndLength) return HullPart.Stern;
            return (local.x - hull.centerX) * hull.bowSign < 0f ? HullPart.Port : HullPart.Starboard;
        }

        // The six zones of the damage model 2.0 (2 sides x bow / waist / stern), kept for the bot and the records: a zone
        // reads the part it lies in
        public const int ZoneCount = 6;
        /// <summary>0..1: how shot away the armour of a zone's part is (index = section x 2 + (port ? 0 : 1)).</summary>
        public float ZoneDamage(int z) => z < 0 || z >= ZoneCount ? 0f :
            PartDamage(z / 2 == (int)HitLocation.Section.Bow ? HullPart.Bow : z / 2 == (int)HitLocation.Section.Stern ? HullPart.Stern :
                       z % 2 == 0 ? HullPart.Port : HullPart.Starboard);
        public static int ZoneIndex(HitLocation loc) => (int)loc.section * 2 + (loc.port ? 0 : 1);
        public static int ZoneIndex(HitLocation.Section section, bool port) => (int)section * 2 + (port ? 0 : 1);
        /// <summary>How shot away a side's armour is, 0..3 (the scale of the three zones it once was).</summary>
        public float SideDamage(bool port) => 3f * PartDamage(port ? HullPart.Port : HullPart.Starboard);
        /// <summary>
        /// How much of a ball's speed her planking takes at a world point, relative to the shot's own figure: her toughness,
        /// the stern and bow thinner, armour shot away weaker (MECHANICS.md M3.9).
        /// </summary>
        public float PenetrationFactor(Vector3 worldPoint, sbyte end)
        {
            float endFactor = end < 0 ? SternToughness : end > 0 ? BowToughness : 1f;
            float worn = 1f - fatiguePenetration * PartDamage(PartAt(transform.InverseTransformPoint(worldPoint), end));
            return Mathf.Max(hullToughness, 0.1f) * endFactor * worn;
        }

        /// <summary>
        /// A part's armour takes <paramref name="hp"/>; <paramref name="through"/> of what it took goes on into the
        /// structure, and all of what it could not take (armour at 0: the structure takes the lot).
        /// </summary>
        void DamagePart(HullPart p, float hp, float through, string why, bool scatter = true)
        {
            if (hp <= 0f || StructureHP <= 0f) return;
            // (took: the share of the shot's own HP the armour stopped; it loses ArmourDamage times that)
            float took = Mathf.Min(armour[(int)p] / ArmourDamage, hp);
            armour[(int)p] = Mathf.Max(0f, armour[(int)p] - took * ArmourDamage);
            if (took > 0f) partHitTime[(int)p] = UnityEngine.Time.unscaledTime;
            if (took > 0f && took >= hp) UpdateBattleLook();
            DamageHull(took * Mathf.Clamp01(through) + (hp - took), why, scatter);
        }

        /// <summary>
        /// Arena scenarios only (AI/ArenaScenarios; nothing in the game calls it): her hull as if shot — the structure and
        /// every part's armour less this share of their full.
        /// </summary>
        public void WearHullForScenario(float share)
        {
            share = Mathf.Clamp01(share);
            for (int i = 0; i < PartCount; i++) armour[i] = Mathf.Max(0f, armour[i] - share * ArmourMax((HullPart)i));
            DamageHull(share * StructureMax, "arena scenario", false);
            UpdateBattleLook();
        }

        // The status panel's flash (looks only): when a part's armour and the structure last took a hit, unscaled time
        readonly float[] partHitTime = { -9f, -9f, -9f, -9f };
        public float PartHitTime(int part) => part >= 0 && part < PartCount ? partHitTime[part] : -9f;
        public float StructureHitTime { get; private set; } = -9f;

        /// <summary>
        /// Captures only (World/HullCapture; nothing in the game calls it): the HP left of her port and starboard armour,
        /// bow, stern and structure, 0..1 of their full.
        /// </summary>
        public void SetHullForScenario(float port, float starboard, float bow, float stern, float structure)
        {
            float[] left = { port, starboard, bow, stern };
            for (int i = 0; i < PartCount; i++)
            {
                armour[i] = Mathf.Clamp01(left[i]) * ArmourMax((HullPart)i);
                partHitTime[i] = UnityEngine.Time.unscaledTime;
            }
            StructureHP = Mathf.Max(Mathf.Clamp01(structure), 0.05f) * StructureMax;
            StructureHitTime = UnityEngine.Time.unscaledTime;
            UpdateBattleLook();
        }

        void ResetHull()
        {
            StructureHP = StructureMax;
            for (int i = 0; i < PartCount; i++) armour[i] = ArmourMax((HullPart)i);
            KeepFull();
        }

        /// <summary>What the last hit did beyond the plain numbers (read in HitDone: the record, the battle log).</summary>
        public struct HitInfo
        {
            public HitLocation loc;
            public int zone;
            public HullPart hullPart; // the armoured part it struck (zone >= 0)
            public float zoneDmg;     // how shot away that part's armour is after the hit, 0..1
            public bool pen;          // hull, going in: went through
            public float run;         // raking: how far it ran along her decks, m
            public float suppress;    // seconds the hit added to her reload (M5.7)
        }
        public HitInfo LastHit { get; private set; }

        // ------------------------------------------------------------------ her throws (issue 96, MECHANICS.md M20.12)
        // Every throw that changes the battle comes from her own stream per kind of event (BattleRng): plain
        // UnityEngine.Random off; on the arena with a roll seed the same event of two runs gets the same number.
        static readonly int RngChance = BattleRng.Key("chance"), RngSize = BattleRng.Key("size"),
                            RngKillCount = BattleRng.Key("kill count"), RngKillRound = BattleRng.Key("kill round"),
                            RngBurn = BattleRng.Key("burnt"), RngBurnDeck = BattleRng.Key("burnt deck"),
                            RngBlastDeck = BattleRng.Key("blast deck"), RngBlastFall = BattleRng.Key("blast fall"),
                            RngWheel = BattleRng.Key("wheel grape"), RngTiller = BattleRng.Key("tiller"),
                            RngBreak = BattleRng.Key("break place"), RngRadius = BattleRng.Key("hole radius"),
                            RngHoleZ = BattleRng.Key("hole z"), RngHoleY = BattleRng.Key("hole y"),
                            RngStoveIn = BattleRng.Key("stove in");
        /// <summary>Her side for BattleRng (ShipTeam.team; 0 without one).</summary>
        int RngShip => team != null || TryGetComponent(out team) ? team.team : 0;

        // ------------------------------------------------------------------ rudder, wheel, modules (MECHANICS.md M3.12, M3.13)

        float rudderHP = 100f, jamUntil = -1f, wheelDownUntil = -1f;
        int wheelGrapeVolley, chargeBlastVolley;
        /// <summary>0..1: the rudder's health.</summary>
        public float RudderHealth => Mathf.Clamp01(rudderHP / 100f);
        /// <summary>The rudder shot to pieces jammed where it was: the helm does nothing.</summary>
        public bool RudderJammed => Time.time < jamUntil;
        /// <summary>The wheel hit: the helm does nothing for a while.</summary>
        public bool WheelDown => Time.time < wheelDownUntil;
        /// <summary>The pumps are hit: they move only pumpsHitRate of the water until mended.</summary>
        public bool PumpsHit { get; private set; }
        /// <summary>The pumps' rate now, m³/s for the reference crew.</summary>
        public float PumpRateNow => pumpRate * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Pumps) * (PumpsHit ? pumpsHitRate : 1f);

        /// <summary>Repairs: the rudder mended up to <paramref name="to"/> (0..1) by <paramref name="amount"/>.</summary>
        public void RepairRudder(float to, float amount)
        {
            if (rudderHP >= to * 100f) return;
            rudderHP = Mathf.Min(to * 100f, rudderHP + amount * 100f);
        }
        /// <summary>Repairs: the pumps mended.</summary>
        public void RepairPumps() => PumpsHit = false;

        void DamageRudder(float amount, string how)
        {
            if (amount <= 0f || rudderHP <= 0f) return;
            rudderHP = Mathf.Max(0f, rudderHP - amount);
            if (rudderHP <= 0f)
            {
                jamUntil = Time.time + rudderJamTime;
                Debug.Log($"[Damage] {name}: the rudder is shot to pieces ({how}) — jammed for {rudderJamTime:F0} s");
            }
        }

        /// <summary>The ship space centre of a module along her: u 0 = stern .. 1 = bow.</summary>
        Vector3 ModuleAt(float u, float y)
        {
            if (hull.bowSign < 0f) u = 1f - u;
            return new Vector3(hull.centerX, y, hull.zMin + u * hull.Length);
        }

        /// <summary>
        /// A ball that went through (M3.13): the wheel, the pumps or the galley near its path inside her. Returns the module
        /// hit ("" = none).
        /// </summary>
        string HitModules(in CannonballSystem.ShipHit h, float run, AmmoType ammo, float energy)
        {
            Vector3 dir = h.velocity.sqrMagnitude > 1e-4f ? h.velocity.normalized : -h.normal;
            Vector3 a = transform.InverseTransformPoint(h.point);
            Vector3 b = a + transform.InverseTransformDirection(dir) * (run > 0f ? run : beam * 1.1f);
            var decks = HitLocation.GunDecks(cannons);
            float topGuns = decks.Length > 0 ? decks[decks.Length - 1] : hull.deckY - 1f;
            if (SegmentDistance(a, b, ModuleAt(0.15f, hull.deckY + 1f), ModuleAt(0.15f, hull.deckY + 1f)) < moduleRadius)
            {
                wheelDownUntil = Time.time + wheelDownTime;
                Debug.Log($"[Damage] {name}: the wheel is hit — the helm is gone for {wheelDownTime:F0} s");
                return "wheel";
            }
            if (SegmentDistance(a, b, ModuleAt(0.5f, hull.waterlineY - 0.5f), ModuleAt(0.5f, hull.waterlineY - 0.5f)) < moduleRadius)
            {
                if (!PumpsHit) Debug.Log($"[Damage] {name}: the pumps are hit — {pumpsHitRate * 100f:F0}% until mended");
                PumpsHit = true;
                return "pumps";
            }
            if (SegmentDistance(a, b, ModuleAt(0.76f, topGuns), ModuleAt(0.76f, topGuns)) < moduleRadius)
            {
                if (fire != null && !Foundering && BattleRng.Value(RngShip, BattleRng.Src.Galley, RngChance) < galleyFireChance)
                {
                    fire.Ignite(transform.TransformPoint(ModuleAt(0.76f, topGuns)), BattleRng.Range(RngShip, BattleRng.Src.Galley, 0.7f, 1f, RngSize));
                    Debug.Log($"[Damage] {name}: the galley is hit — its fire spills");
                }
                return "galley";
            }
            return "";
        }

        /// <summary>A gun's cartridges going off by it (M3.13): men, the guns beside it, a fire. Once per enemy broadside.</summary>
        void ChargeBlast(int gun, int volley)
        {
            if (cannons == null || (volley != 0 && volley == chargeBlastVolley) || BattleRng.Value(RngShip, BattleRng.Src.Blast) >= chargeBlastChance) return;
            chargeBlastVolley = volley;
            var c = cannons.cannons[gun];
            if (c.pivot == null) return;
            Vector3 at = c.pivot.position;
            Kill(chargeBlastKills);
            for (int j = 0; j < cannons.cannons.Length; j++)
            {
                var o = cannons.cannons[j];
                if (j == gun || o.pivot == null || cannons.IsDestroyed(j)) continue;
                if (Vector3.Distance(o.pivot.position, at) > chargeBlastRadius) continue;
                cannons.DamageGun(j, chargeBlastGunDamage);
                if (cannons.IsDestroyed(j)) Kill(killedWithGun);
            }
            if (fire != null && !Foundering && fire.Count < maxFiresFromHits) fire.Ignite(at, 0.8f);
            Debug.Log($"[Damage] {name}: cartridges by a wrecked gun go off");
        }

        // ------------------------------------------------------------------ powder magazines (MECHANICS.md M3.11)

        readonly float[] magazineHeat = new float[2];   // 0 = aft, 1 = forward
        /// <summary>Heat of the hotter magazine (0 = cool).</summary>
        public float MagazineHeat => Mathf.Max(magazineHeat[0], magazineHeat[1]);
        /// <summary>A big fire by a magazine long enough: it will blow up unless the fire is beaten down.</summary>
        public bool MagazineDanger => !Exploded && MagazineHeat >= magazineWarn;
        /// <summary>Seconds left before the magazine blows up (at one big fire's rate), while in danger.</summary>
        public float MagazineCountdown => Mathf.Max(0f, magazineWarn + magazineFuse - MagazineHeat);
        /// <summary>Her magazine blew up.</summary>
        public bool Exploded { get; private set; }
        /// <summary>A magazine blew up: the ship, where (world).</summary>
        public static event System.Action<ShipDamage, Vector3> MagazineExploded;
        float nextHeatLog;

        Vector3 MagazineLocal(int m)
        {
            float u = m == 0 ? 0.2f : 0.8f;
            if (hull.bowSign < 0f) u = 1f - u;
            return new Vector3(hull.centerX, hull.waterlineY - 1f, hull.zMin + u * hull.Length);
        }

        /// <summary>Big fires near a magazine heat it; without them it cools. Past warn + fuse it blows up.</summary>
        void UpdateMagazines(float dt)
        {
            if (Exploded || Foundering || hull == null) return;
            if (!SailingGame.Core.CombatTune.On(SailingGame.Core.Knob.Magazine) || !SailingGame.Core.CombatTune.On(SailingGame.Core.Knob.Harm)) { magazineHeat[0] = magazineHeat[1] = 0f; return; }   // #117: switched off
            bool any = false;
            for (int m = 0; m < 2; m++)
            {
                Vector3 mag = MagazineLocal(m);
                float heat = 0f;
                if (fire != null)
                    for (int i = 0; i < fire.Count; i++)
                    {
                        fire.GetFireLocal(i, out Vector3 at, out float size);
                        if (size < 1.5f) continue;
                        float dx = at.x - mag.x, dz = at.z - mag.z;
                        if (dx * dx + dz * dz <= magazineRadius * magazineRadius) heat += size / 1.5f;
                    }
                magazineHeat[m] = heat > 0f ? magazineHeat[m] + heat * dt : Mathf.Max(0f, magazineHeat[m] - 0.5f * dt);
                any |= magazineHeat[m] > 0f;
            }
            if (any && Time.time >= nextHeatLog)
            {
                nextHeatLog = Time.time + 5f;
                Debug.Log($"[Fire] {name}: magazine heat {MagazineHeat:F0}/{magazineWarn + magazineFuse:F0}");
            }
            if (MagazineHeat >= magazineWarn + magazineFuse)
            {
                int m = magazineHeat[0] >= magazineHeat[1] ? 0 : 1;
                Explode(transform.TransformPoint(MagazineLocal(m)));
            }
        }

        /// <summary>
        /// The magazine blows up (M3.11): she is done — hull gone, most of the men, every mast; every ship near is hurt by
        /// the blast. Fire alone does this: a ball never sets off a magazine.
        /// </summary>
        void Explode(Vector3 at)
        {
            Exploded = true;
            magazineHeat[0] = magazineHeat[1] = 0f;
            Debug.Log($"[Fire] {name}: MAGAZINE EXPLOSION");
            int keep = Mathf.RoundToInt(Crew * 0.1f);
            Take(Crew - keep, BattleRng.Value(RngShip, BattleRng.Src.Crew, RngBlastDeck) < 0.5f);
            StructureHP = 0f;
            UpdateBattleLook();
            if (masts != null)
                for (int i = 0; i < sectionDamage.Length; i++)
                {
                    sectionDamage[i] = 100f;
                    UpdateWear(i);
                    masts.Fall(i, BattleRng.OnUnitSphere(RngShip, BattleRng.Src.Mast, RngBlastFall + i) * 30f + Vector3.up * 10f);
                }
            if (!Foundering) Founder();
            // The blast: every other ship near
            foreach (var other in All.ToArray())
            {
                if (other == null || other == this || other.Defeated) continue;
                float d = Vector3.Distance(other.transform.position, at);
                if (d >= blastRadius) continue;
                float k = 1f - d / Mathf.Max(blastRadius, 1f);
                other.TakeBlast(k, at, name);
            }
            MagazineBlastFx.Spawn(this, at);
            MagazineExploded?.Invoke(this, at);
        }

        /// <summary>Hurt by another ship's magazine blowing up, k 0..1 by distance.</summary>
        void TakeBlast(float k, Vector3 at, string who)
        {
            if (!SailingGame.Core.CombatTune.On(SailingGame.Core.Knob.Harm)) return;
            int crew0 = Crew;
            Take(Mathf.RoundToInt(blastCrew * crewMax * k), true);
            DamageHull(blastHP * StructureScale * k / Mathf.Max(hullToughness, 0.1f), "blast of " + who + "'s magazine");
            if (k > 0.5f && fire != null) { fire.IgniteRandomOnDeck(); fire.IgniteRandomOnDeck(); }
            Debug.Log($"[Fire] {name}: caught by {who}'s blast (k {k:F2}): -{crew0 - Crew} men, hull {HullHealth * 100f:F0}%");
        }
        /// <summary>0..1 health of a mast's section: the mast, its yards and its sails (bow first).</summary>
        public float MastHealth(int mast) => mast >= 0 && mast < sectionDamage.Length ? Mathf.Clamp01(1f - sectionDamage[mast] / 100f) : 1f;
        // ------------------------------------------------------------------ repairs (ShipCrewOrders: "all hands to repairs")

        [Header("Repairs")]
        [Tooltip("Holes up to this high above the waterline count as below it (waves and heel put them under)")]
        public float underwaterMargin = 0.5f;

        /// <summary>A hole that lets water in: below the waterline, or one the sea has reached since (she settled or heeled).</summary>
        bool Underwater(in Hole h) => h.wet || h.local.y <= hull.waterlineY + underwaterMargin;

        /// <summary>Holes below the waterline (still open).</summary>
        public int UnderwaterHoles
        {
            get { int n = 0; foreach (var h in holes) if (Underwater(h)) n++; return n; }
        }

        /// <summary>
        /// Holes at the waterline on one side (port = x left of the centre): those a heel to that side puts under (M7.5).
        /// </summary>
        public int WaterlineHoles(bool port)
        {
            int n = 0;
            foreach (var h in holes)
                if (((h.local.x - hull.centerX) < 0f) == port && h.local.y <= hull.waterlineY + 1.5f) n++;
            return n;
        }

        /// <summary>Open area of the holes below the waterline, m².</summary>
        public float UnderwaterHoleArea
        {
            get { float a = 0f; foreach (var h in holes) if (Underwater(h)) a += h.area; return a; }
        }

        /// <summary>Plugs this much hole area below the waterline, the lowest holes first.</summary>
        public void PlugUnderwater(float area)
        {
            while (area > 0f)
            {
                int best = -1;
                float lowest = float.MaxValue;
                for (int i = 0; i < holes.Count; i++)
                    if (Underwater(holes[i]) && holes[i].local.y < lowest) { lowest = holes[i].local.y; best = i; }
                if (best < 0) return;
                var hl = holes[best];
                float done = Mathf.Min(area, hl.area);
                hl.area -= done;
                area -= done;
                if (hl.area <= 1e-5f) holes.RemoveAt(best);
                else holes[best] = hl;
            }
        }

        public void PlugAllUnderwater()
        {
            for (int i = holes.Count - 1; i >= 0; i--)
                if (Underwater(holes[i])) holes.RemoveAt(i);
        }

        /// <summary>
        /// How much the masts still standing are below <paramref name="toHealth"/>, summed (0 = nothing to fish).
        /// Masts shot away do not count: they cannot be repaired at sea.
        /// </summary>
        public float MastRepairNeeded(float toHealth)
        {
            float sum = masts != null ? masts.BowspritRepairNeeded(toHealth) : 0f;
            for (int i = 0; i < sectionDamage.Length; i++)
                if (sectionDamage[i] < 100f) sum += Mathf.Max(0f, toHealth - MastHealth(i));
            return sum;
        }

        /// <summary>Masts shot away (over the side, or broken higher up and the rest of their sails in rags), not yet being set up again.</summary>
        public int FallenMasts
        {
            get
            {
                int n = 0;
                for (int i = 0; i < sectionDamage.Length; i++)
                    if (sectionDamage[i] >= 100f && masts != null && !masts.IsRaising(i)) n++;
                return n;
            }
        }

        /// <summary>A mast on its way back up.</summary>
        public bool RaisingBowsprit => masts != null && masts.BowspritRaising;

        public bool RaisingMast
        {
            get
            {
                if (masts == null) return false;
                for (int i = 0; i < sectionDamage.Length; i++) if (masts.IsRaising(i)) return true;
                return false;
            }
        }

        float[] raisedHealth;

        /// <summary>Haul the first fallen mast back up over <paramref name="seconds"/>; it stands with <paramref name="health"/>. False if none.</summary>
        public bool RaiseNextMast(float seconds, float health)
        {
            if (masts == null) return false;
            for (int i = 0; i < sectionDamage.Length; i++)
            {
                if (sectionDamage[i] < 100f || masts.IsRaising(i)) continue;
                if (!masts.Raise(i, seconds)) continue;
                raisedHealth ??= new float[sectionDamage.Length];
                raisedHealth[i] = Mathf.Clamp01(health);
                return true;
            }
            return false;
        }

        void OnMastRaised(int i)
        {
            if (i < 0 || i >= sectionDamage.Length) return;
            float h = raisedHealth != null ? raisedHealth[i] : 0.5f;
            sectionDamage[i] = (1f - h) * 100f;
            UpdateWear(i);
            RaiseParts(i);
        }

        /// <summary>
        /// Arena scenarios only (AI/ArenaScenarios, MECHANICS.md M20.13; nothing in the game calls it): her rig as if shot —
        /// every mast's section at <paramref name="health"/>, mast <paramref name="down"/> (−1: none) down as when a
        /// shot takes it at the foot (section 100, ShipMasts.Fall, as the magazine blast does it). Sails wear by it as by
        /// hits; topmasts and topgallants are not broken apart (no BreakPart): SailPower and RigHealth are what it sets.
        /// </summary>
        public void BreakRigForScenario(float health, int down, Vector3 fallDir)
        {
            for (int i = 0; i < sectionDamage.Length; i++)
            {
                sectionDamage[i] = i == down ? 100f : Mathf.Clamp(1f - health, 0f, 0.99f) * 100f;
                UpdateWear(i);
                if (i == down && masts != null) masts.Fall(i, fallDir);
            }
        }

        /// <summary>Fishes the standing masts: takes away this share of what each lacks up to <paramref name="toHealth"/>.</summary>
        public void RepairMasts(float toHealth, float share)
        {
            float target = (1f - toHealth) * 100f;
            masts?.RepairBowsprit(target, share);
            for (int i = 0; i < sectionDamage.Length; i++)
            {
                if (sectionDamage[i] >= 100f || sectionDamage[i] <= target) continue;
                sectionDamage[i] -= (sectionDamage[i] - target) * Mathf.Clamp01(share);
                UpdateWear(i);
                RaiseParts(i);
            }
        }

        /// <summary>Share of full speed the rig can still give (the sections' average).</summary>
        public float SailPower => Mathf.Lerp(speedWithNoRig, 1f, RigHealth);

        /// <summary>The rig as a whole, 0..1: the masts' health averaged (a mast over the side counts 0 until it is up again).</summary>
        public float RigHealth
        {
            get
            {
                if (sectionDamage.Length == 0) return 1f;
                float sum = 0f;
                for (int i = 0; i < sectionDamage.Length; i++) sum += MastHealth(i);
                return sum / sectionDamage.Length;
            }
        }

        Rigidbody rb;
        ShipHull hull;
        ShipHitZones zones;
        SailingGame.Combat.ShipCannons cannons;
        ShipSails sails;
        ShipMasts masts;
        ShipCrewOrders crewOrders;
        static AmmoType defaultAmmo;
        readonly List<Hole> holes = new List<Hole>(128);
        readonly Dictionary<(HitPart, int), float> partDamage = new Dictionary<(HitPart, int), float>();
        float[] sectionDamage = new float[0];
        int[] sailMast = new int[0];
        float length, beam, holdArea, capacity, reserveVolume;
        Vector3 waterCg;    // ship space
        float sampleTimer, deckUnderTime, founderStart, nextDeckWarning;
        float deckRiseAvg, deckRiseSeconds;   // the "sits low" diagnostic (log only): 10 s mean sinkage, m (M3.5)
        ShipBuoyancy floats;
        /// <summary>Metres deeper than she should float for her flooding, 10 s mean (the "sits low" diagnostic; the record's "sink").</summary>
        public float Sinkage => deckRiseAvg;
        Vector3 startPos;
        Quaternion startRot;
        bool startMask;
        GUIStyle style;
        string perfKey;

        void Awake()
        {
            rb = GetComponent<Rigidbody>();
            hull = GetComponent<ShipHull>();
            zones = GetComponent<ShipHitZones>();
            cannons = GetComponent<ShipCannons>();
            masts = GetComponent<ShipMasts>();
            if (masts != null) masts.Raised += OnMastRaised;
            crewOrders = GetComponent<ShipCrewOrders>();
            startPos = transform.position;
            startRot = transform.rotation;
            startMask = hull.maskOcean;
            length = hull.Length;
            beam = 0f;
            foreach (float w in hull.halfWidths) beam = Mathf.Max(beam, w * 2f);
            holdArea = holdCoefficient * length * Mathf.Max(beam, 1f);
            capacity = holdArea * (hull.deckY - hull.keelY);
            // Same waterplane as ShipBuoyancy: what the deck can take before it goes under
            float waterplane = 0.72f * length * Mathf.Max(beam, 1f);
            reserveVolume = waterplane * Mathf.Max(hull.deckY - hull.waterlineY, 0.2f);
            waterCg = new Vector3(hull.centerX, hull.keelY, (hull.zMin + hull.zMax) * 0.5f);
            perfKey = $"{name} water m3";
            // Full crew and hull from the first frame: Start comes a frame late for a ship spawned mid-frame (the ship
            // choice), and with Crew 0 the battle read her as unmanned and scored "player lost" at 0 s (2026-12-08)
            Crew = crewMax;
            ResetHull();
            if (!All.Contains(this)) All.Add(this);
            SailingGame.UI.ShipsHud.Ensure();
        }


        void Start()
        {
            Crew = crewMax;
            ResetHull();
            OwnMaterials();
            nextScatter = 1f - scatterEveryHealth;
            fire = GetComponent<ShipFire>();
            // Sections: one per mast; every sail belongs to the mast it hangs from (staysails and jibs by their head)
            int masts = zones != null ? zones.Masts.Count : 0;
            sectionDamage = new float[masts];
            sails = GetComponent<ShipSails>();
            if (sails == null || masts == 0) return;
            sailMast = new int[sails.sails.Length];
            for (int i = 0; i < sails.sails.Length; i++)
            {
                var s = sails.sails[i];
                Vector3 p = s.kind == ShipSails.SailKind.Square ? (s.p0 + s.p1) * 0.5f : s.p1;
                Vector3 local = transform.InverseTransformPoint(s.frame != null ? s.frame.TransformPoint(p) : transform.TransformPoint(p));
                sailMast[i] = zones.NearestMast(local.z);
            }
            sails.SetMasts(sailMast);
        }

        ShipFire fire;
        bool unmannedHandled;

        /// <summary>A hit through the side above the water may start a fire just inside it, on the gun deck.</summary>
        void TryIgnite(in CannonballSystem.ShipHit h, AmmoType ammo, float energy)
        {
            if (fire == null || Foundering || fire.Count >= maxFiresFromHits) return;
            Vector3 local = transform.InverseTransformPoint(h.point);
            if (local.y < hull.waterlineY + 0.3f) return;
            if (BattleRng.Value(RngShip, BattleRng.Src.Fire, RngChance) > fireChancePerHit * ammo.hullDamage * Mathf.Lerp(0.5f, 1f, energy) * ammo.Punch * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.FireChance)) return;
            // A little inboard of the hole, on the deck it went through
            Vector3 inward = h.velocity.sqrMagnitude > 1e-4f ? h.velocity.normalized : -h.normal;
            if (h.exit) inward = -inward;
            fire.Ignite(h.point + inward * 1.2f, BattleRng.Range(RngShip, BattleRng.Src.Fire, 0.6f, 1f, RngSize));
        }

        // ------------------------------------------------------------------ battered look

        static readonly int BattleDamageId = Shader.PropertyToID("_BattleDamage");
        readonly List<Material> ownMaterials = new List<Material>();
        /// <summary>This ship's own copies of her surface materials (GunThaw).</summary>
        public IReadOnlyList<Material> OwnedMaterials => ownMaterials;
        float nextScatter = 1f, shownDamage = -1f;

        /// <summary>
        /// The ship's surface materials are shared by every ship built from the same model: give this one its own copies,
        /// so her battle damage shows on her alone.
        /// </summary>
        void OwnMaterials()
        {
            var copies = new Dictionary<Material, Material>();
            foreach (var r in GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null || !m.HasProperty(BattleDamageId)) continue;
                    if (!copies.TryGetValue(m, out var c))
                    {
                        c = new Material(m) { name = m.name + " (" + name + ")" };
                        copies[m] = c;
                        ownMaterials.Add(c);
                    }
                    mats[i] = c;
                    changed = true;
                }
                if (changed) r.sharedMaterials = mats;
            }
        }

        static readonly int BattlePartsId = Shader.PropertyToID("_BattleParts"), BattleSpanId = Shader.PropertyToID("_BattleSpan"),
                            BattleEndId = Shader.PropertyToID("_BattleEnd");
        Vector4 shownParts = new Vector4(-1f, -1f, -1f, -1f);

        /// <summary>
        /// Her surface by her damage (ShipSurface shader): each part of the hull as battered as its armour is shot away
        /// (port, starboard, bow, stern), and all of her by her structure.
        /// </summary>
        void UpdateBattleLook()
        {
            float d = 1f - StructureHealth;
            var parts = new Vector4(PartDamage(HullPart.Port), PartDamage(HullPart.Starboard), PartDamage(HullPart.Bow), PartDamage(HullPart.Stern));
            if (Mathf.Abs(d - shownDamage) < 0.005f && (parts - shownParts).sqrMagnitude < 2.5e-5f) return;
            shownDamage = d;
            shownParts = parts;
            var span = new Vector4(hull.zMin, 1f / Mathf.Max(hull.Length, 1f), hull.centerX, hull.bowSign < 0f ? -1f : 1f);
            foreach (var m in ownMaterials)
            {
                if (m == null) continue;
                m.SetFloat(BattleDamageId, d);
                m.SetVector(BattlePartsId, parts);
                m.SetVector(BattleSpanId, span);
                m.SetFloat(BattleEndId, EndLength);
            }
        }

        /// <summary>Wreckage somewhere on its sides, between the waterline and a little above the deck.</summary>
        void ScatterWreckage()
        {
            var fx = HitEffects.Instance;
            if (fx == null || zones == null || Looks.Off) return;   // looks only: the arena skips its rays (M20.2)
            for (int attempt = 0; attempt < 4; attempt++)
            {
                float z = Mathf.Lerp(hull.zMin, hull.zMax, Random.Range(0.08f, 0.92f));
                float y = Random.Range(hull.waterlineY + 0.3f, hull.deckY + 0.8f);
                // (more of it on the side whose armour is more shot away)
                float dPort = PartDamage(HullPart.Port), dStar = PartDamage(HullPart.Starboard);
                bool port = Random.value < (0.25f + dPort) / (0.5f + dPort + dStar);
                float side = port == (hull.bowSign > 0f) ? -1f : 1f;
                Vector3 from = transform.TransformPoint(new Vector3(hull.centerX + side * (hull.HalfWidthAt(z) + 5f), y, z));
                Vector3 dir = transform.TransformDirection(new Vector3(-side, 0f, 0f));
                float best = float.MaxValue;
                RaycastHit hit = default;
                foreach (var h in Physics.RaycastAll(from, dir, 12f, ~0, QueryTriggerInteraction.Ignore))
                    if (h.rigidbody == rb && h.distance < best) { best = h.distance; hit = h; }
                if (best == float.MaxValue) continue;
                fx.ScatterDamage(zones, hit.point, hit.normal);
                return;
            }
        }

        void OnDestroy()
        {
            OnDestroyHud();
            All.Remove(this);
            if (masts != null) masts.Raised -= OnMastRaised;
            foreach (var m in ownMaterials) if (m != null) Destroy(m);
        }

        /// <summary>Takes HP off her structure, past her armour (fire, a blast, a raking ball's run); at 0 her frames give way and she goes down.</summary>
        public void DamageHull(float hp, string why) => DamageHull(hp, why, true);

        /// <summary>
        /// The same; <paramref name="scatter"/> false: no shot wreckage spread over her sides for this loss (a collision
        /// leaves its own mark where it struck, HitEffects.CrushMark), the next spread counts from here.
        /// </summary>
        public void DamageHull(float hp, string why, bool scatter)
        {
            if (hp <= 0f || StructureHP <= 0f) return;
            StructureHP = Mathf.Max(0f, StructureHP - hp);
            if (hp >= 1f) StructureHitTime = UnityEngine.Time.unscaledTime;   // a hit, not a fire's steady burn
            UpdateBattleLook();
            for (int guard = 0; guard < 60 && scatterEveryHealth > 0f && HullHealth < nextScatter; guard++)
            {
                nextScatter -= scatterEveryHealth;
                if (scatter && guard < 6) ScatterWreckage();
            }
            // Nothing left of her but splinters: she goes (not a ship hanging on with a handful of HP)
            if (StructureHP <= StructureMax * Mathf.Clamp01(brokenUpAt)) StructureHP = 0f;
            if (StructureHP <= 0f && !Foundering)
            {
                Debug.Log($"[Damage] {name}: structure HP 0 ({why}): the ship breaks up and sinks");
                Founder();
            }
        }

        void Update()
        {
            UpdateMagazines(Time.deltaTime);
            // Fire eats the timbers, burns the men near it and ruins the guns beside it
            if (fire != null && fire.Count > 0 && SailingGame.Core.CombatTune.On(SailingGame.Core.Knob.Harm))
            {
                float dt = Time.deltaTime, held = 1f - fire.Suppression;
                DamageHull(fireHPPerSecond * StructureScale * fire.TotalSize * held * dt, "burnt out");
                for (int f = 0; f < fire.Count; f++)
                {
                    fire.GetFire(f, out Vector3 at, out float strength);
                    strength *= held;
                    if (strength <= 0.01f) continue;
                    if (BattleRng.Value(RngShip, BattleRng.Src.Crew, RngBurn) < fireCrewKillsPerSecond * strength * dt)
                        Take(1, BattleRng.Value(RngShip, BattleRng.Src.Crew, RngBurnDeck) < 0.5f);
                    if (cannons == null) continue;
                    for (int i = 0; i < cannons.cannons.Length; i++)
                    {
                        var c = cannons.cannons[i];
                        if (c.pivot == null || cannons.IsDestroyed(i)) continue;
                        float d = Vector3.Distance(c.pivot.position, at);
                        if (d > fireGunRadius) continue;
                        cannons.DamageGun(i, fireGunDamagePerSecond * strength * (1f - d / fireGunRadius) * dt);
                        if (cannons.IsDestroyed(i)) Kill(killedWithGun);
                    }
                }
            }
            // Too few hands: the sails come in, the guns fall silent (ShipCannons mans guns by the crew), she drifts
            if (Unmanned && !unmannedHandled)
            {
                unmannedHandled = true;
                if (sails != null) sails.SetTier(0);
                Debug.Log($"[Damage] {name}: only {Crew} men left of {crewMax} (need {MinCrew}): the ship can no longer be worked");
            }
            else if (!Unmanned) unmannedHandled = false;
        }

        void OnEnable()
        {
            CannonballSystem.HitShip += OnHit;
            World.SceneZero.Moved += Carry;
        }
        void Carry(Vector3 by) => startPos += by;
        void OnDisable()
        {
            World.SceneZero.Moved -= Carry;
            CannonballSystem.HitShip -= OnHit;
            view?.root.Show(false);   // ShipsHud updates only the ships at work
            dangerLabel?.Show(false);
            StatusBottom = float.NaN;
        }

        /// <summary>0..1 health of a part (1 = untouched). Index as in <see cref="ShipHitZones"/>.</summary>
        public float PartHealth(HitPart part, int index) =>
            partDamage.TryGetValue((part, index), out float d) ? Mathf.Clamp01(1f - d / 100f) : 1f;

        /// <summary>
        /// What one ball did to a ship: the ship, the hit, men killed, hull HP lost, guns dismounted, masts brought down
        /// (for the broadside report).
        /// </summary>
        public static event System.Action<ShipDamage, CannonballSystem.ShipHit, int, float, int, int> HitDone;

        void OnHit(CannonballSystem.ShipHit h)
        {
            if (zones == null || h.ship != zones) return;
            int crew0 = Crew, guns0 = DestroyedGuns(), masts0 = FallenMasts;
            float hp0 = HullPoints;
            ApplyHit(h);
            HitDone?.Invoke(this, h, crew0 - Crew, hp0 - HullPoints, DestroyedGuns() - guns0, FallenMasts - masts0);
        }

        int DestroyedGuns()
        {
            if (cannons == null) return 0;
            int n = 0;
            for (int i = 0; i < cannons.cannons.Length; i++) if (cannons.IsDestroyed(i)) n++;
            return n;
        }

        // ------------------------------------------------------------------ what one hit takes (the battle and F11's reckoning, #117)

        /// <summary>Hull HP a hit of this shot takes at this force (through the side; armour loses ArmourDamage × it).</summary>
        public float HullHit(AmmoType ammo, float force) => hullHitHP * ammo.hullHPScale * force * ammo.Punch / Mathf.Max(hullToughness, 0.1f);

        /// <summary>Damage to a mast's section (of its sectionHP) from a hit in its spar, a yard or a sail. Chain and grape tear
        /// set canvas and drag the spars with it; through furled sails they mostly fly clear.</summary>
        public float RigHit(HitPart part, AmmoType ammo, float rigForce)
        {
            float dmg = part switch
            {
                HitPart.Mast or HitPart.Bowsprit => mastHitDamage * ammo.mastDamage,
                HitPart.Yard => yardHitDamage * ammo.yardDamage,
                _ => sailHitDamage * ammo.sailDamage,
            } * rigForce * ammo.Punch / Mathf.Max(rigToughness, 0.1f);
            dmg /= SailingGame.Core.CombatTune.Get(part == HitPart.Sail ? SailingGame.Core.Knob.Canvas : SailingGame.Core.Knob.Spars);
            return dmg * Mathf.Lerp(ammo.rigDamageSailsFurled, ammo.rigDamageSailsSet, sails != null ? sails.Deployed : 1f);
        }

        /// <summary>Damage to the rudder (of its 100) from a hit at the stern post.</summary>
        public float RudderHit(AmmoType ammo, float force) =>
            rudderHitDamage * ammo.hullHPScale * force * ammo.Punch / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Rudder);

        /// <summary>The share of a hit's HP that goes on into the structure through armour still standing.</summary>
        public static float ThroughShare => PenetrationToStructure * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Through);

        /// <summary>How far a raking ball runs along her decks, m, from its speed after the planking; and × its hull HP for that run.</summary>
        public float RakeRun(float speedAfter) => Mathf.Min(hull.Length, rakeRunFull * Mathf.Clamp01(speedAfter / RakeFullSpeed));
        public float RakeHP(float run) => 1f + RakeHull * run / Mathf.Max(hull.Length, 1f);

        /// <summary>A side's or an end's hold on a ball's speed, as <see cref="PenetrationFactor"/>, for a part as it is now.</summary>
        public float PenetrationFactor(HullPart p) => Mathf.Max(hullToughness, 0.1f) *
            (p == HullPart.Stern ? SternToughness : p == HullPart.Bow ? BowToughness : 1f) * (1f - fatiguePenetration * PartDamage(p));

        void ApplyHit(CannonballSystem.ShipHit h)
        {
            using var _ = PerfTimer.Measure("Damage");
            if (!SailingGame.Core.CombatTune.On(SailingGame.Core.Knob.Harm))   // #117: "no damage" — the hit is seen and heard, and that is all
            {
                LastHit = new HitInfo { loc = HitLocation.Of(h, transform, hull, cannons, zones), zone = -1 };
                return;
            }
            var ammo = h.ammo != null ? h.ammo : defaultAmmo ??= AmmoType.CreateDefault(AmmoKind.Round);
            // The share of its damage the hit still has: by the distance it flew, less only what it lost going through
            // something on the way (M1.1); men, rig and guns each by its own law (grape v3)
            ammo.HitForces(h.velocity, CannonballSystem.Flown(h), out float force, out float crewForce, out float rigForce, out float gunForce);
            float energy = Mathf.InverseLerp(0.3f, 1f, force);   // the fire's chance and the modules by the same share
            // A spent ball or pellet kills fewer men: the same 0.3..1 of its force as for the hull
            // Every hit ×AmmoType.HitScale (2026-12-13, M1.1): men, hull HP, rig, guns, rudder, leak, fire
            float punch = ammo.Punch;
            float killForce = crewForce * punch;
            // One source of "where it struck" for everything below (MECHANICS.md M3.4)
            var loc = HitLocation.Of(h, transform, hull, cannons, zones);
            var info = new HitInfo { loc = loc, zone = -1 };
            if (h.part == HitPart.Deck)
            {
                // Grape over the deck: the side it came over, by where along her it crossed (MECHANICS.md M3.8)
                float grape = 1f;
                if (ammo.kind == AmmoKind.Grape)
                {
                    Vector3 vl = transform.InverseTransformDirection(h.velocity);
                    loc.port = vl.x * hull.bowSign > 0f;   // flying toward starboard: it came over the port rail
                    info.zone = ZoneIndex(loc);
                    info.hullPart = PartAt(loc.local);
                    if (info.hullPart == HullPart.Port || info.hullPart == HullPart.Starboard) info.hullPart = loc.port ? HullPart.Port : HullPart.Starboard;
                    info.zoneDmg = PartDamage(info.hullPart);
                    grape = Mathf.Lerp(grapeIntact, grapeWrecked, info.zoneDmg);
                }
                Kill(ammo.crewKillsDeck, ammo.crewKillScale * killForce * grape, true);
                // Grape across the deck by the wheel: one roll per broadside (M3.13)
                if (ammo.kind == AmmoKind.Grape && h.volley != wheelGrapeVolley)
                {
                    Vector3 lp = transform.InverseTransformPoint(h.point);
                    float u = (lp.z - hull.zMin) / Mathf.Max(hull.Length, 1f);
                    if (hull.bowSign < 0f) u = 1f - u;
                    if (u >= 0.10f && u <= 0.20f)
                    {
                        wheelGrapeVolley = h.volley;
                        if (BattleRng.Value(RngShip, BattleRng.Src.Module, RngWheel) < wheelGrapeChance)
                        {
                            wheelDownUntil = Time.time + wheelDownTime;
                            loc.module = "wheel";
                            Debug.Log($"[Damage] {name}: grape sweeps the wheel — the helm is gone for {wheelDownTime:F0} s");
                        }
                    }
                }
                // Grape over the deck puts the upper deck's gun crews off their reload (M5.7)
                if (ammo.kind == AmmoKind.Grape && cannons != null)
                {
                    Vector3 at = transform.InverseTransformPoint(h.point);
                    at.y = hull.deckY;
                    info.suppress = cannons.Suppress(Broadside.Port, at, 0.5f) + cannons.Suppress(Broadside.Starboard, at, 0.5f);
                }
                info.loc = loc;
                LastHit = info;
                return;
            }
            float dmg = h.part == HitPart.Hull ? 0f : RigHit(h.part, ammo, rigForce);
            if (h.part != HitPart.Hull)
            {
                var key = (h.part, h.index);
                partDamage.TryGetValue(key, out float old);
                partDamage[key] = old + dmg;
            }

            int mast = h.part switch
            {
                HitPart.Mast => h.index,
                HitPart.Yard => zones.YardMast(h.index),
                HitPart.Sail => h.index >= 0 && h.index < sailMast.Length ? sailMast[h.index] : -1,
                _ => -1,
            };
            if (h.part == HitPart.Sail && sails != null)
            {
                sails.Strike(h.index, h.uv, ammo.sailDamage);
                // The canvas jerks as the shot tears through (#42, looks only): chain hard, round a little, grape not
                bool chain = ammo.kind == AmmoKind.Chain, round = ammo.kind == AmmoKind.Round;
                if (chain || round)
                    sails.Kick(h.index, chain ? ChainSailKick : RoundSailKick, chain ? ChainSailRipple : RoundSailRipple, h.uv, h.velocity);
            }
            // A hit in a yard (and so in its furled sail) picks which yard goes askew (#93, looks only)
            if (h.part == HitPart.Yard && sails != null && zones != null) sails.StrikeYard(zones.YardSource(h.index), h.point, ammo.sailDamage);
            if (mast >= 0 && mast < sectionDamage.Length)
            {
                sectionDamage[mast] = Mathf.Min(sectionDamage[mast] + dmg * 100f / Mathf.Max(sectionHP, 1f), 100f);
                UpdateWear(mast);
                BreakMast(mast, h.velocity);
            }
            if (h.part == HitPart.Bowsprit) masts?.DamageBowsprit(dmg, sectionHP, h.velocity);
            if (h.part == HitPart.Sail && sails != null) sails.AddHole(h.index, h.uv, ammo.sailHoleRadius, ammo.sailHoleStretch, punch / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Canvas));

            if (h.part == HitPart.Hull)
            {
                info.zone = ZoneIndex(loc);
                var part = info.hullPart = PartAt(loc.local, h.end);
                float worn = PartDamage(part);   // how shot away her armour was where it struck
                float hp = HullHit(ammo, force) * (h.exit ? 0.33f : 1f);
                if (h.glance)
                {
                    // Glanced off the side (MECHANICS.md M3.9): a little of her armour, nothing else
                    DamagePart(part, hp * glanceDamage, 0f, "shot to pieces");
                    info.zoneDmg = PartDamage(part);
                    info.loc = loc;
                LastHit = info;
                    return;
                }
                bool entry = !h.exit;
                string why = "shot to pieces";
                info.pen = entry && !h.stopped;
                // Through the side at a gun deck or the upper works the splinters fly among the men; lower, into the hold (M3.4)
                bool among = loc.level == HitLocation.Level.GunDeck || loc.level == HitLocation.Level.UpperWorks;
                Vector2Int k = among ? ammo.crewKillsHull : killedBelowDeck;
                float crew = ammo.crewKillScale * killForce;
                // A round shot stuck in the planking sends only splinters (grape and chain never go through: not counted)
                if (entry && !info.pen && ammo.kind == AmmoKind.Round) crew *= stuckCrew;
                // Raking (M3.10): in through her stern or bow, it runs along her decks
                if (info.pen && h.end != 0)
                {
                    // 2026-12-11 (v27): the run by the speed it kept, in full from RakeFullSpeed 90 m/s (was by its energy
                    // against a muzzle speed of 150: a ball through Victory's stern kept ~65 m/s, ran 8 m of her 69 and
                    // killed ×1.25 — the user raked her from a frigate and "the shot did next to nothing")
                    info.run = RakeRun(h.speedAfter);
                    crew *= Mathf.Min(1f + rakeCrew * info.run / Mathf.Max(hull.Length, 1f), rakeCrewMax);
                    // ...and it wrecks what it meets on the way: so much more HP, taken below as any hit's — by the
                    // armour of that end while it stands (#198; was: straight into her structure, past the armour)
                    hp *= RakeHP(info.run);
                    why = "raked from end to end";
                }
                // Grape (M3.8): a whole side stops most of it, a shattered one lets it among the men
                if (ammo.kind == AmmoKind.Grape) crew *= Mathf.Lerp(grapeIntact, grapeWrecked, worn);
                Kill(h.exit ? new Vector2Int(k.x / 2, k.y / 2) : k, crew, loc.level == HitLocation.Level.UpperWorks);
                if (info.pen) HitGuns(h, ammo, info.run, gunForce);
                // The rudder (M3.12): a ball at the stern post, or one in through her stern at the tiller
                if (entry)
                {
                    float rd = RudderHit(ammo, force);
                    if (loc.rudder) { DamageRudder(rd, "a ball at the stern post"); loc.module = "rudder"; }
                    else if (info.pen && h.end < 0 && BattleRng.Value(RngShip, BattleRng.Src.Module, RngTiller) < tillerChance) { DamageRudder(rd, "the tiller"); loc.module = "tiller"; }
                }
                // Modules (M3.13): only a ball that went through
                if (info.pen && string.IsNullOrEmpty(loc.module))
                {
                    string m = HitModules(h, info.run, ammo, energy);
                    if (m.Length > 0) loc.module = m;
                }
                // A round shot in among the guns of a side reloading puts the crews off (M5.7)
                if (entry && ammo.kind == AmmoKind.Round && among && cannons != null)
                    info.suppress = cannons.Suppress(loc.port ? Broadside.Port : Broadside.Starboard, loc.local, info.pen ? 1f : 0.3f);
                // Her armour there takes it (M3.8): a ball stuck in it does the structure nothing, one that went through
                // (or came out the far side) a share; with the armour gone all of it is the structure's
                DamagePart(part, hp, info.pen || h.exit ? ThroughShare : 0f, why);
                info.zoneDmg = PartDamage(part);
                if (!entry || info.pen) TryIgnite(h, ammo, energy);
                if (ammo.holeScale > 0f) AddHole(h, ammo.holeScale * Mathf.Sqrt(punch));   // the hole's area (the leak) ×punch
            }
            else if (h.part != HitPart.Sail && (h.part is HitPart.Mast or HitPart.Bowsprit ? ammo.mastDamage : ammo.yardDamage) >= 0.5f)
                Kill(killedSpar, punch, true);
            info.loc = loc;
            LastHit = info;
        }

        const int WholeMast = 2;
        static readonly int RngLean = BattleRng.Key("mastLean");
        static readonly int RngSecondBreak = BattleRng.Key("mastSecondBreak");
        int[] breakPlace;
        bool[] leanRolled, finalRolled;

        void BreakMast(int mast, Vector3 shot)
        {
            if (masts == null || masts.IsDown(mast)) return;
            float d = sectionDamage[mast];
            if (d < leanAt) return;

            int place = BreakPlace(mast);
            float threshold = place == ShipMasts.PartTopgallant ? topgallantAt : topmastAt;
            if (!leanRolled[mast])
            {
                leanRolled[mast] = true;
                if (d < (place == WholeMast ? 100f : threshold) &&
                    BattleRng.Value(RngShip, BattleRng.Src.Module, RngLean + mast) < leanChance)
                    masts.Lean(mast, shot);
            }

            if (place != WholeMast && d >= threshold && !masts.IsPartDown(mast, place))
            {
                masts.BreakPart(mast, place, shot);
                Kill(killedSpar, 0.5f, true);
            }

            if (d < 100f || finalRolled[mast]) return;
            finalRolled[mast] = true;
            if (place == WholeMast || BattleRng.Value(RngShip, BattleRng.Src.Module, RngSecondBreak + mast) < secondBreakChance)
                masts.Fall(mast, shot);
            else
                masts.Lean(mast, shot);
        }

        /// <summary>Where this mast breaks: drawn as she is first hurt that far, anew after a repair (M2.10).</summary>
        int BreakPlace(int mast)
        {
            if (breakPlace == null || breakPlace.Length != sectionDamage.Length)
            {
                breakPlace = new int[sectionDamage.Length];
                leanRolled = new bool[sectionDamage.Length];
                finalRolled = new bool[sectionDamage.Length];
                for (int i = 0; i < breakPlace.Length; i++) breakPlace[i] = -1;
            }
            if (breakPlace[mast] < 0)
            {
                float x = BattleRng.Value(RngShip, BattleRng.Src.Module, RngBreak + mast);
                int place = x < breakTopChance ? ShipMasts.PartTopgallant : x < breakTopChance + breakMiddleChance ? ShipMasts.PartTopmast : WholeMast;
                // (a mast without that part breaks at the next one down)
                if (place == ShipMasts.PartTopgallant && !masts.HasPart(mast, place)) place = ShipMasts.PartTopmast;
                if (place == ShipMasts.PartTopmast && !masts.HasPart(mast, place)) place = WholeMast;
                breakPlace[mast] = place;
            }
            return breakPlace[mast];
        }

        /// <summary>Every standing mast: a part whose section is back under its limit is sent up (the topgallant once the topmast stands).</summary>
        public void RaiseDueParts()
        {
            for (int i = 0; i < sectionDamage.Length; i++) RaiseParts(i);
        }

        /// <summary>A topmast or topgallant on its way back up.</summary>
        public bool RaisingPart => masts != null && masts.AnyPartRaising;

        /// <summary>Parts shot away off standing masts, still down or on their way up, and the seconds to send them all up.</summary>
        public int PartsDown(out float secondsLeft)
        {
            secondsLeft = 0f;
            return masts != null ? masts.PartsDown(out secondsLeft) : 0;
        }

        /// <summary>Repairs brought a section back under a part's limit: the part goes back up (M2.2).</summary>
        void RaiseParts(int mast)
        {
            if (masts == null || masts.IsDown(mast)) return;
            float d = sectionDamage[mast];
            if (d < topmastAt && masts.IsPartDown(mast, ShipMasts.PartTopmast)) masts.RaisePart(mast, ShipMasts.PartTopmast);
            if (d < topgallantAt && masts.IsPartDown(mast, ShipMasts.PartTopgallant) && !masts.IsPartDown(mast, ShipMasts.PartTopmast))
                masts.RaisePart(mast, ShipMasts.PartTopgallant);
        }

        /// <summary>The sails of a mast look as battered as the mast's section is hurt.</summary>
        void UpdateWear(int mast)
        {
            if (sectionDamage[mast] < leanAt)
            {
                masts?.ClearLean(mast);
                if (breakPlace != null)
                {
                    breakPlace[mast] = -1;
                    leanRolled[mast] = finalRolled[mast] = false;
                }
            }
            if (sails == null) return;
            float w = 1f - MastHealth(mast);
            for (int i = 0; i < sailMast.Length; i++)
                if (sailMast[i] == mast) sails.SetWear(i, w);
        }

        /// <summary>Men killed at the guns (gun crews).</summary>
        void Kill(Vector2Int range) => Take(BattleRng.Range(RngShip, BattleRng.Src.Crew, range.x, range.y + 1, RngKillCount), false);

        /// <summary>Kills from a shot, times the shot's crewKillScale (a fraction rounds up or down at random); on deck or at the guns.</summary>
        void Kill(Vector2Int range, float scale, bool onDeck = false)
        {
            float n = BattleRng.Range(RngShip, BattleRng.Src.Crew, range.x, range.y + 1, RngKillCount) * scale * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.CrewKills);
            int whole = Mathf.FloorToInt(n);
            if (BattleRng.Value(RngShip, BattleRng.Src.Crew, RngKillRound) < n - whole) whole++;
            Take(whole, onDeck);
        }

        /// <summary>Men lost, counted where they fell (MECHANICS.md M3.4).</summary>
        void Take(int n, bool onDeck)
        {
            n = Mathf.Min(n, Crew);
            if (n <= 0) return;
            Crew -= n;
            if (onDeck) DeckKilled += n; else GunKilled += n;
            recentLosses.Enqueue((Time.time, n));
            recentLost += n;
        }

        // ------------------------------------------------------------------ shock (MECHANICS.md M4.4)
        /// <summary>Men lost in the last ShockWindow seconds slow the reload and the sail work: +ShockPerShare × their share of the full crew, ShockMax at most.</summary>
        public const float ShockWindow = 30f, ShockPerShare = 2.5f, ShockMax = 0.6f;
        readonly Queue<(float t, int n)> recentLosses = new Queue<(float, int)>();
        int recentLost;

        /// <summary>0..ShockMax: how much longer her guns take to load and her sails to handle right now (M4.4).</summary>
        public float Shock
        {
            get
            {
                while (recentLosses.Count > 0 && Time.time - recentLosses.Peek().t > ShockWindow) recentLost -= recentLosses.Dequeue().n;
                // a ship set right again (a new battle) has her men back: nothing to be shaken by
                int lost = Mathf.Min(recentLost, Mathf.RoundToInt(crewMax) - Crew);
                return lost <= 0 ? 0f : ShockFor(lost);
            }
        }
        /// <summary>The shock this many men lost at once would be (for the bot's reckoning).</summary>
        public float ShockFor(float men) => Mathf.Min(ShockPerShare * men / Mathf.Max(crewMax, 1f), ShockMax);

        /// <summary>Guns near the shot's path through the side are knocked off their carriages.</summary>
        /// <summary>A ball hit a gun of any ship: the ship and the gun (world).</summary>
        public static event System.Action<ShipDamage, Vector3> GunHit;

        readonly List<(float along, int gun, float near)> rakeGuns = new List<(float, int, float)>();

        /// <summary>
        /// Guns near the ball's path inside her: across her beam, or along her decks for <paramref name="run"/> m when it
        /// came in through her stern or bow (then at most rakeGunsMax guns, the nearest the entry first, each next 25% less).
        /// </summary>
        void HitGuns(in CannonballSystem.ShipHit h, AmmoType ammo, float run, float gunForce)
        {
            if (cannons == null || ammo.gunDamage <= 0f) return;
            float gunHit = gunHitDamage * ammo.gunDamage * ammo.Punch / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Guns);   // 2026-12-13: every hit ×1.2 (M1.1)
            // Grape (v3, M1.1): × its guns law by the distance (round and chain: × 1)
            if (gunForce != 1f) gunHit *= gunForce;
            Vector3 dir = h.velocity.sqrMagnitude > 1e-4f ? h.velocity.normalized : -h.normal;
            bool raking = run > 0f;
            Vector3 a = h.point, b = h.point + dir * (raking ? run : beam * 1.1f);
            rakeGuns.Clear();
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.pivot == null || cannons.IsDestroyed(i)) continue;
                float d = SegmentDistance(a, b, c.pivot.position, c.MuzzlePosition);
                float near = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(gunHitNear, gunHitFar, d));
                if (near <= 0f) continue;
                if (raking) { rakeGuns.Add((Vector3.Dot(c.pivot.position - a, dir), i, near)); continue; }
                DamageOneGun(i, gunHit * near * BattleRng.Range(RngShip, BattleRng.Src.GunHit, 0.8f, 1.2f), h.volley);
            }
            if (!raking) return;
            rakeGuns.Sort((x, y) => x.along.CompareTo(y.along));
            float k = 1f;
            for (int j = 0; j < rakeGuns.Count && j < Mathf.Max(rakeGunsMax, 0); j++, k *= 0.75f)
                DamageOneGun(rakeGuns[j].gun, gunHit * rakeGuns[j].near * k * BattleRng.Range(RngShip, BattleRng.Src.GunHit, 0.8f, 1.2f), h.volley);
        }

        void DamageOneGun(int i, float damage, int volley)
        {
            var c = cannons.cannons[i];
            cannons.DamageGun(i, damage);
            GunHit?.Invoke(this, c.pivot.position);
            if (cannons.IsDestroyed(i)) { Kill(killedWithGun); ChargeBlast(i, volley); }
        }

        /// <summary>Shortest distance between segments p1-q1 and p2-q2.</summary>
        static float SegmentDistance(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
        {
            Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
            float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
            float s, t;
            if (a < 1e-8f && e < 1e-8f) return r.magnitude;
            if (a < 1e-8f) { s = 0f; t = Mathf.Clamp01(f / e); }
            else
            {
                float c = Vector3.Dot(d1, r);
                if (e < 1e-8f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                else
                {
                    float bb = Vector3.Dot(d1, d2), denom = a * e - bb * bb;
                    s = denom > 1e-8f ? Mathf.Clamp01((bb * f - c * e) / denom) : 0f;
                    t = (bb * s + f) / e;
                    if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                    else if (t > 1f) { t = 1f; s = Mathf.Clamp01((bb - c) / a); }
                }
            }
            return Vector3.Distance(p1 + d1 * s, p2 + d2 * t);
        }

        /// <summary>What a collision did to one ship (for the log, the record and the AI).</summary>
        public struct CollisionDamage
        {
            public float hp;          // hull HP lost
            public int holes;         // new holes below the waterline
            public float holeArea;    // their area, m^2
            public int crew;          // men killed
            public int guns;          // guns dismounted
            public float rig;         // damage to the foremast section, % of it
            public bool mastDown;     // the foremast went over the side
        }

        /// <summary>
        /// A collision with another ship (ShipCollisions, MECHANICS.md M16): the stem or side stove in at
        /// <paramref name="point"/> (world, at the waterline), <paramref name="outward"/> = level, out of this hull.
        /// <paramref name="hp"/> and <paramref name="holeArea"/> are before this hull's toughness; the planking is
        /// broken in pieces of <paramref name="holeEach"/> m^2 spread along the side, just below the water.
        /// <paramref name="rig"/>: section damage (as from shot) to the mast nearest the bow — the bowsprit and the
        /// foremast stays go when the stem strikes.
        /// <paramref name="tough"/> false: hp and holeArea are already this hull's own (the shore, M16.5: a share of hullHPMax).
        /// </summary>
        public CollisionDamage TakeCollision(Vector3 point, Vector3 outward, Vector3 push, float hp, float holeArea, float holeEach,
                                             int maxHoles, float crewKilled, float gunDamage, float gunRadius, float rig, string why,
                                             bool tough = true)
        {
            float toughness = tough ? Mathf.Max(hullToughness, 0.1f) : 1f;
            var r = new CollisionDamage();
            if (Foundering || hull == null || !SailingGame.Core.CombatTune.On(SailingGame.Core.Knob.Harm)) return r;
            int crew0 = Crew, guns0 = DestroyedGuns();
            float hp0 = HullPoints;
            Vector3 local = transform.InverseTransformPoint(point);
            float side = Mathf.Sign(local.x - hull.centerX);
            if (side == 0f) side = 1f;

            // Planking stove in just below the water, in pieces along the side (one hole would be one job for the carpenters)
            float area = holeArea / toughness;
            int n = area > 1e-4f ? Mathf.Clamp(Mathf.CeilToInt(area / Mathf.Max(holeEach, 0.005f)), 1, Mathf.Max(maxHoles, 1)) : 0;
            float seaLevel = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
            for (int i = 0; i < n; i++)
            {
                float z = Mathf.Clamp(local.z + (n > 1 ? Mathf.Lerp(-1f, 1f, i / (float)(n - 1)) * Mathf.Min(0.6f * n, 3f) : 0f) + BattleRng.Range(RngShip, BattleRng.Src.Hole, -0.3f, 0.3f, RngHoleZ),
                                      hull.zMin + 0.5f, hull.zMax - 0.5f);
                float y = hull.waterlineY - BattleRng.Range(RngShip, BattleRng.Src.Hole, 0.2f, 1.4f, RngHoleY);
                var at = new Vector3(hull.centerX + side * hull.HalfWidthAt(z), y, z);
                holes.Add(new Hole { local = at, area = area / n, outsideY = seaLevel });   // apart by > mergeDistance: separate holes
                r.holes++;
            }
            r.holeArea = area;
            if (n > 0) sampleTimer = 0f;

            Kill(new Vector2Int(Mathf.FloorToInt(crewKilled * 0.5f), Mathf.CeilToInt(crewKilled * 1.5f)));

            // Guns by the stove-in side are thrown off their carriages
            if (cannons != null && gunDamage > 0f)
                for (int i = 0; i < cannons.cannons.Length; i++)
                {
                    var c = cannons.cannons[i];
                    if (c.pivot == null || cannons.IsDestroyed(i)) continue;
                    Vector3 g = c.pivot.position - point;
                    g.y *= 0.5f;   // decks above the waterline still feel it
                    float d = g.magnitude;
                    if (d > gunRadius) continue;
                    cannons.DamageGun(i, gunDamage * (1f - d / gunRadius) * BattleRng.Range(RngShip, BattleRng.Src.GunHit, 0.8f, 1.2f, RngStoveIn));
                    GunHit?.Invoke(this, c.pivot.position);
                    if (cannons.IsDestroyed(i)) Kill(killedWithGun);
                }

            // The stem struck: bowsprit and foremast stays
            if (rig > 0f) masts?.DamageBowsprit(rig / Mathf.Max(rigToughness, 0.1f) / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Spars), sectionHP, push);
            if (rig > 0f && zones != null && sectionDamage.Length > 0)
            {
                int mast = zones.NearestMast(hull.bowSign > 0f ? hull.zMax : hull.zMin);
                if (mast >= 0 && mast < sectionDamage.Length && sectionDamage[mast] < 100f)
                {
                    float before = sectionDamage[mast];
                    sectionDamage[mast] = Mathf.Min(before + rig / Mathf.Max(rigToughness, 0.1f) / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Spars) * 100f / Mathf.Max(sectionHP, 1f), 100f);
                    r.rig = sectionDamage[mast] - before;
                    UpdateWear(mast);
                    BreakMast(mast, push);
                    if (sectionDamage[mast] >= 100f && masts != null) r.mastDown = true;
                }
            }

            // The blow as a share of her (hp of hullHPMax, as it was set): the armour where she was struck and her
            // structure each lose that share of their own
            float blow = hp / toughness / Mathf.Max(hullHPMax, 1f);
            var struck = PartAt(local);
            armour[(int)struck] = Mathf.Max(0f, armour[(int)struck] - blow * ArmourMax(struck));
            if (blow > 0f) partHitTime[(int)struck] = UnityEngine.Time.unscaledTime;
            UpdateBattleLook();
            DamageHull(blow * StructureMax, why, false);
            r.hp = hp0 - HullPoints;
            r.crew = crew0 - Crew;
            r.guns = DestroyedGuns() - guns0;
            return r;
        }

        void AddHole(in CannonballSystem.ShipHit h, float scale)
        {
            Vector2 range = h.exit ? exitHoleRadius : entryHoleRadius;
            float r = BattleRng.Range(RngShip, BattleRng.Src.Hole, range.x, range.y, RngRadius) * scale;
            Vector3 local = transform.InverseTransformPoint(h.point);
            bool below = hull != null && local.y < hull.waterlineY;
            float area = Mathf.PI * r * r * (below ? underwaterHoleScale : h.stopped && !h.exit ? stuckHoleOpen : 1f) / Mathf.Max(hullToughness, 0.1f);
            for (int i = 0; i < holes.Count; i++)
            {
                if ((holes[i].local - local).sqrMagnitude > mergeDistance * mergeDistance) continue;
                var m = holes[i];
                m.area += area;
                holes[i] = m;
                return;
            }
            float seaLevel = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
            holes.Add(new Hole { local = local, area = area, outsideY = seaLevel });
            sampleTimer = 0f; // measure the new hole right away
        }

        void FixedUpdate()
        {
            if (WaterVolume <= 0f && holes.Count == 0 && !Foundering) return;
            using var _ = PerfTimer.Measure("Damage");
            var ocean = OceanFFT.Instance;
            float dt = Time.fixedDeltaTime;
            float g = Physics.gravity.magnitude;
            float seaLevel = ocean != null ? ocean.SeaLevel : 0f;

            // Water height outside each hole (sampled a few times a second; high, dry holes are skipped)
            sampleTimer -= dt;
            if (sampleTimer <= 0f && ocean != null)
            {
                sampleTimer = sampleInterval;
                for (int i = 0; i < holes.Count; i++)
                {
                    var hl = holes[i];
                    Vector3 wp = transform.TransformPoint(hl.local);
                    hl.outsideY = wp.y > seaLevel + 4f ? seaLevel : ocean.GetWaterHeight(wp);
                    holes[i] = hl;
                }
            }

            // Inside water: depth in the hold and its surface (horizontal in the world)
            float depth = Mathf.Min(WaterVolume / holdArea, hull.deckY - hull.keelY);
            float insideY = transform.TransformPoint(new Vector3(waterCg.x, hull.keelY + depth, waterCg.z)).y;

            // Leaks: flow through each hole from the higher water to the lower one (#117: the knob is on what comes in)
            float flood = underwaterLeakBoost * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Flood) * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Harm);
            float inflow = 0f, inPositive = 0f;
            int leaking = 0;
            Vector3 inflowAt = Vector3.zero;
            for (int i = 0; i < holes.Count; i++)
            {
                var hl = holes[i];
                if (hl.local.y > hull.deckY && !Foundering) continue; // above the deck: water on deck runs off through the scuppers
                float y = transform.TransformPoint(hl.local).y;
                float hOut = Mathf.Max(hl.outsideY - y, 0f);
                if (hOut > 0f && !hl.wet) { hl.wet = true; holes[i] = hl; }
                float hIn = WaterVolume > 0f ? Mathf.Max(insideY - y, 0f) : 0f;
                float head = hOut - hIn;
                if (Mathf.Abs(head) < 1e-4f) continue;
                float q = Mathf.Sign(head) * DischargeCoefficient * hl.area * Mathf.Sqrt(2f * g * Mathf.Abs(head)) * leakScale;
                if (q > 0f) q *= flood;
                inflow += q;
                if (q > 0f) { leaking++; inPositive += q; inflowAt += hl.local * q; }
            }
            LeakingHoles = leaking;

            float extra = 0f;
            if (Foundering) extra = founderFloodRate;
            float pumps = Foundering || WaterVolume <= 0f ? 0f : PumpRateNow * (crewOrders != null ? crewOrders.PumpingFactor : 1f);
            PumpFlow = Mathf.Min(pumps, WaterVolume / Mathf.Max(dt, 1e-4f) + Mathf.Max(inflow, 0f));
            if (!Foundering) PlugHoles(dt);
            float dV = (inflow + extra - pumps) * dt;
            Inflow = inflow + extra - pumps;

            // Water coming in lands by its holes first
            float added = (inPositive + extra) * dt;
            if (added > 0f && WaterVolume + added > 0f)
            {
                float positiveFlow = inPositive;
                Vector3 landAt = positiveFlow > 1e-6f ? inflowAt / positiveFlow : waterCg;
                if (extra > 0f) landAt = Vector3.Lerp(landAt, waterCg, extra / (positiveFlow + extra));
                float wNew = Mathf.Min(added / (WaterVolume + added), 1f);
                waterCg.x = Mathf.Lerp(waterCg.x, Mathf.Lerp(hull.centerX, landAt.x, 0.6f), wNew);
                waterCg.z = Mathf.Lerp(waterCg.z, landAt.z, wNew);
            }
            WaterVolume = Mathf.Clamp(WaterVolume + dV, 0f, capacity);

            if (WaterVolume > 0f)
            {
                // Free surface: the water runs to the low side and the low end, with a lag
                depth = Mathf.Min(WaterVolume / holdArea, hull.deckY - hull.keelY);
                Vector3 down = transform.InverseTransformDirection(Vector3.down);
                float up = Mathf.Max(-down.y, 0.2f);
                float h = Mathf.Max(depth, 0.3f);
                float eqX = hull.centerX + Mathf.Clamp(freeSurface * beam * beam / (12f * h) * down.x / up, -0.3f * beam, 0.3f * beam);
                float midZ = (hull.zMin + hull.zMax) * 0.5f;
                float eqZ = midZ + Mathf.Clamp(freeSurface * length * length / (12f * h) * down.z / up, -0.3f * length, 0.3f * length);
                float k = 1f - Mathf.Exp(-dt / Mathf.Max(sloshTime, 0.1f));
                waterCg.x = Mathf.Lerp(waterCg.x, eqX, k);
                waterCg.z = Mathf.Lerp(waterCg.z, eqZ, k);
                waterCg.y = hull.keelY + depth * 0.5f;

                rb.AddForceAtPosition(Vector3.down * (WaterDensity * WaterVolume * g), transform.TransformPoint(waterCg), ForceMode.Force);
            }

            // Foundering: the deck amidships goes under, or she rolls over
            Vector3 deckMid = transform.TransformPoint(new Vector3(hull.centerX, hull.deckY, (hull.zMin + hull.zMax) * 0.5f));
            float waterAtDeck = ocean != null ? ocean.GetWaterHeight(deckMid, 1) : seaLevel;
            if (!Foundering)
            {
                bool deckUnder = waterAtDeck - deckMid.y > founderDeckDepth;
                // Only a flooded ship founders: a wave over a dry ship's deck runs off again
                deckUnderTime = deckUnder && Flooding > founderMinFlooding ? deckUnderTime + dt : 0f;
                // Diagnostic only (the log; nothing reads it). A crest over the deck of a dry ship is the case above, not a
                // fault: it fired 70 672 times in ref1 (7 a battle; 64% the frigate «Aleksandr», 1.3 m of freeboard, 27% Ajax,
                // 3.2 m; 94% in Strong to Hurricane). A fault would be a dry ship sitting low. 2026-12-12 (#104, M3.5): measured
                // against the water the hull floats on (ShipBuoyancy.MeanSubmergence: the keel points' mean depth, waves and
                // all), not the still sea — on long waves the deck over the still sea fell with the trough and the line fired on
                // ships floating exactly at their design waterline. Sinkage = that depth − (draft + flooding × freeboard:
                // Flooding is the water over the reserve buoyancy), its 10 s mean; over 0.5 m — the line
                float freeboard = Mathf.Max(hull.deckY - hull.waterlineY, 0.2f);
                floats ??= GetComponent<ShipBuoyancy>();
                if (floats != null)
                {
                    float sink = floats.MeanSubmergence - (hull.Draft + Mathf.Clamp01(Flooding) * freeboard);
                    deckRiseAvg = deckRiseSeconds <= 0f ? sink : Mathf.Lerp(deckRiseAvg, sink, 1f - Mathf.Exp(-dt / 10f));
                    deckRiseSeconds += dt;
                    if (deckRiseSeconds > 20f && Flooding <= founderMinFlooding && deckRiseAvg > 0.5f && Time.time > nextDeckWarning)
                    {
                        nextDeckWarning = Time.time + 30f;
                        Debug.LogWarning($"[Damage] {name}: sits low with a dry-ish hold — {deckRiseAvg:F2} m deeper than she should float " +
                                         $"(10 s mean of the water over her keel points, {floats.MeanSubmergence:F2} m now; draft {hull.Draft:F2} m + " +
                                         $"flooding {Flooding * 100f:F0}% × freeboard {freeboard:F2} m); heel {Heel:F1}°, pitch {transform.eulerAngles.x:F1}°", this);
                    }
                }
                if (deckUnderTime > 1.5f || (Mathf.Abs(Heel) > founderHeel && Flooding > 0.3f)) Founder();
            }
            else
            {
                float t = Mathf.Clamp01((Time.time - founderStart) / Mathf.Max(founderTime, 0.1f));
                FounderLoad = rb.mass * g * founderLostBuoyancy * t;
                rb.AddForce(Vector3.down * FounderLoad, ForceMode.Force);
                if (deckMid.y < seaLevel - goneDepth) gameObject.SetActive(false);
            }

            PerfTimer.SetValue(perfKey, WaterVolume);
        }

        /// <summary>
        /// Carpenters at work: they plug the lowest hole below the deck (it leaks the most), then the next; a plugged hole
        /// stops leaking (its mark on the side stays).
        /// </summary>
        /// <summary>Holes below the waterline the carpenters can plug on their own, on normal duties.</summary>
        public int CarpentersCope => Mathf.Max(1, Mathf.RoundToInt(carpentersCope * Mathf.Sqrt(crewOrders != null ? crewOrders.Workforce : 1f)));
        /// <summary>Too many holes below the waterline for the carpenters alone: only all hands to the leaks will stop them.</summary>
        public bool NeedsAllHands => UnderwaterHoles > CarpentersCope;

        void PlugHoles(float dt)
        {
            // Normal duties: a few holes the carpenters plug by themselves, slowly; more and they are overwhelmed
            if ((crewOrders == null || crewOrders.Duty != CrewDuty.Leaks) && NeedsAllHands) return;
            float work = plugRate * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Pumps) * (crewOrders != null ? crewOrders.PluggingFactor : 1f) * dt;
            while (work > 0f && holes.Count > 0)
            {
                int best = -1;
                float lowest = float.MaxValue;
                for (int i = 0; i < holes.Count; i++)
                    if (holes[i].local.y <= hull.deckY && holes[i].local.y < lowest) { lowest = holes[i].local.y; best = i; }
                if (best < 0) return;
                var hl = holes[best];
                float done = Mathf.Min(work, hl.area);
                hl.area -= done;
                work -= done;
                if (hl.area <= 1e-5f)
                {
                    holes.RemoveAt(best);
                    Debug.Log($"[Damage] {name}: a hole is plugged ({holes.Count} left)");
                }
                else holes[best] = hl;
            }
        }

        void Founder()
        {
            Foundering = true;
            founderStart = Time.time;
            hull.maskOcean = false; // the deck is under: water must show over it
            Debug.Log($"{name} founders: {WaterVolume:F0} m3 of water, {holes.Count} holes, heel {Heel:F0}°", this);
        }

        /// <summary>
        /// Patches every hole, pumps the hold dry and heals every part. With <paramref name="resetPose"/> the ship goes back
        /// where she started. Without it a ship that was going down (foundering, or heeled / pitched more than
        /// <see cref="refloatTilt"/>) is set upright on the water where she is, on her heading (2026-12-08: a new battle
        /// started while the player's frigate was sinking bow first kept her at -70° trim, under the water).
        /// </summary>
        public void Repair(bool resetPose)
        {
            bool sinking = Foundering || Vector3.Angle(transform.up, Vector3.up) > refloatTilt;
            holes.Clear();
            partDamage.Clear();
            System.Array.Clear(sectionDamage, 0, sectionDamage.Length);
            breakPlace = null;
            Crew = crewMax;
            DeckKilled = GunKilled = 0;
            rudderHP = 100f; jamUntil = wheelDownUntil = -1f; PumpsHit = false;
            // Nothing of the last battle carries into the next (issue 96): its broadside ids, the men it cost her lately (Shock)
            wheelGrapeVolley = chargeBlastVolley = 0;
            recentLosses.Clear();
            recentLost = 0;
            if (team != null || TryGetComponent(out team)) ShipCollisions.Instance?.Forget(team);   // her blows' cooldowns, her shoal
            Exploded = false;
            magazineHeat[0] = magazineHeat[1] = 0f;
            ResetHull();
            nextScatter = 1f - scatterEveryHealth;
            UpdateBattleLook();
            if (cannons != null) cannons.RepairGuns();
            if (sails != null) sails.ClearDamage();
            if (masts != null) masts.Restore();
            WaterVolume = 0f;
            Inflow = 0f;
            PumpFlow = 0f;
            if (crewOrders != null) crewOrders.ResetDuty();
            LeakingHoles = 0;
            Foundering = false;
            FounderLoad = 0f;
            deckRiseSeconds = 0f; nextDeckWarning = 0f;   // the "sits low" diagnostic starts again (log only)
            deckUnderTime = 0f;
            waterCg = new Vector3(hull.centerX, hull.keelY, (hull.zMin + hull.zMax) * 0.5f);
            hull.maskOcean = startMask;
            if (zones != null) HitEffects.Instance?.ClearHoles(zones);
            if (fire != null) { fire.ExtinguishAll(); fire.ClearMarks(); fire.ClearSmoke(); }
            bool wasGone = !gameObject.activeSelf;
            if (resetPose || wasGone)
            {
                transform.SetPositionAndRotation(startPos, startRot);
                rb.position = startPos;
                rb.rotation = startRot;
                gameObject.SetActive(true);
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            else if (sinking)
            {
                Vector3 fwd = transform.forward;
                fwd.y = 0f;
                if (fwd.sqrMagnitude < 1e-4f) { fwd = transform.up; fwd.y = 0f; }   // standing on her bow or stern
                if (fwd.sqrMagnitude < 1e-4f) fwd = startRot * Vector3.forward;
                Vector3 pos = transform.position;
                pos.y = startPos.y;
                var rot = Quaternion.LookRotation(fwd.normalized, Vector3.up);
                transform.SetPositionAndRotation(pos, rot);
                rb.position = pos;
                rb.rotation = rot;
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
                Debug.Log($"[Damage] {name}: was going down — set upright on the water where she was", this);
            }
        }

        /// <summary>Where a repair that resets the pose puts the ship back (a new battle sets it).</summary>
        public void SetHome(Vector3 position, Quaternion rotation)
        {
            startPos = position;
            startRot = rotation;
        }

        /// <summary>Repairs every ship: <paramref name="player"/> where she is, the others back at their start. On a voyage only
        /// hers: the scene's own ships wait switched off there, and it brought them to life.</summary>
        public static void RepairAll(ShipDamage player)
        {
            if (SailingGame.UI.CareerVoyage.Active) { player.Repair(false); return; }
            foreach (var d in All.ToArray())
                if (d != null) d.Repair(d != player);
        }

        // ------------------------------------------------------------------ status bars

        static readonly Color BarBack = new Color(0f, 0f, 0f, 0.55f);
        static readonly Color CrewFull = new Color(0.92f, 0.92f, 0.88f), CrewLow = new Color(0.9f, 0.18f, 0.12f);
        static readonly Color WaterColor = new Color(0.25f, 0.55f, 1f), WaterDanger = new Color(0.55f, 0.8f, 1f);
        static readonly Color CanvasColor = new Color(0.9f, 0.82f, 0.64f), CanvasGone = new Color(0.35f, 0.35f, 0.35f, 0.8f);
        string infoText, portText, starboardText;
        static readonly Color GunsOk = new Color(0.95f, 0.93f, 0.88f, 0.95f), GunsLow = new Color(1f, 0.42f, 0.32f, 1f);
        Vector2Int gunsShown = new Vector2Int(-1, -1);
        int infoHoles = -1, infoHeel = int.MinValue, infoHelm = -1;
        bool infoSinking;
        CrewDuty infoDuty;

        /// <summary>GUI y of the bottom of what the status panel drew last (other labels go under it); NaN = not shown.</summary>
        public float StatusBottom { get; private set; } = float.NaN;
        /// <summary>GUI x of the middle of the status panel drawn last (with StatusBottom).</summary>
        public float StatusCenterX { get; private set; }

        static readonly Color TextColor = new Color(1f, 0.95f, 0.84f, 1f);
        // GunLaying's reload indicator in the panel (M10.8), px of a 1440-high screen: the gap between squares, the biggest
        // square (smaller when the deck with the most guns doesn't fit her side on the plan)
        const float RackGap = 2f, RackCell = 8f;
        // The hull's plan (#189): in her own corner 14.1% of the screen's height wide on any screen (203 × 41 px at 1440,
        // 152 × 30 px at 1080), and everything of the panel sized from it; over another ship that much smaller at close
        // range. PanelFade: the whole panel a little see-through
        const float PlanWidthOfScreen = 0.169f, PanelFade = 0.85f;

        Rect panelAt;   // her panel with the name over it, screen px, y down; empty — not shown

        /// <summary>A ship's panel is under this point (mouse px, y up): the aim leaves the cursor to the UI.</summary>
        public static bool PanelBlocks(Vector2 mouseScreen)
        {
            var p = new Vector2(mouseScreen.x, Screen.height - mouseScreen.y);
            foreach (var d in All) if (d != null && d.panelAt.Contains(p)) return true;
            return false;
        }

        /// <summary>Her HUD shows: the ship the camera follows, or the enemy the player has picked (M10.6); allies have none (2026-12-19).</summary>
        public bool InFocus
        {
            get
            {
                if (shipCamera == null && Camera.main != null) Camera.main.TryGetComponent(out shipCamera);
                return shipCamera != null && (shipCamera.Target == transform || shipCamera.PickedEnemy == transform);
            }
        }

        string dangerText;
        int dangerShown;
        bool dangerMine;

        // #250: the panel's bars, plan, rig and squares are one mesh, laid out from the plate's corner and made anew
        // PanelPace times a second (and at once when its size or what is on it changes); its place is set every frame.
        // #293: the mesh is a HudShape of UI Toolkit, the texts and icons elements of the panel's own; nothing of it is
        // drawn by the GUI
        const float PanelPace = 30f;
        float panelNext;
        (float w, int masts, bool rack, bool wet, Broadside fire, int crew) panelOf;

        /// <summary>The elements of her panel (made the first time she is in focus, hidden while she is not).</summary>
        sealed class PanelView
        {
            public VisualElement root, plate, nameRow;
            public HudShape shape;
            public Label name, mark, port, starboard, crew, water, info;
            public Image portGun, portGunShadow, starGun, starGunShadow, crewIcon, crewShadow, drop, dropShadow;
        }
        PanelView view;
        Label dangerLabel;   // the magazine's danger at the top of the screen: made only once it comes

        PanelView View()
        {
            if (view != null) return view;
            var layer = HudRoot.Layer(HudLayer.Ships);
            if (layer == null) return null;
            var v = new PanelView();
            v.root = Ui.Box(layer, null, "Ship panel " + name);
            v.plate = Ui.Box(v.root);
            v.shape = new HudShape(v.root);
            Image Pic(SailingGame.UI.UiIcon icon)
            {
                var image = Ui.Picture(v.root, null);
                SailingGame.UI.HudIcons.SetVector(image, icon, silhouette: true);
                return image;
            }
            v.portGunShadow = Pic(SailingGame.UI.UiIcon.Gun); v.portGun = Pic(SailingGame.UI.UiIcon.Gun);
            v.starGunShadow = Pic(SailingGame.UI.UiIcon.Gun); v.starGun = Pic(SailingGame.UI.UiIcon.Gun);
            foreach (var g in new[] { v.portGunShadow, v.portGun, v.starGunShadow, v.starGun }) g.style.scale = new Scale(new Vector2(-1f, 1f));   // muzzle to the right
            v.crewShadow = Pic(SailingGame.UI.UiIcon.Crew); v.crewIcon = Pic(SailingGame.UI.UiIcon.Crew);
            v.dropShadow = Pic(SailingGame.UI.UiIcon.Drop); v.drop = Pic(SailingGame.UI.UiIcon.Drop);
            // her name and whose she is side by side, as wide as their texts: packed left (hers) or right (the enemy's)
            v.nameRow = Ui.Row(v.root);
            v.name = Ui.Text(v.nameRow, 17, true, TextAnchor.LowerLeft).InRow();
            v.mark = Ui.Text(v.nameRow, 17, true, TextAnchor.LowerLeft).InRow();
            foreach (var l in new[] { v.name, v.mark }) { l.style.paddingLeft = 0f; l.style.paddingRight = 0f; l.style.paddingTop = 0f; l.style.paddingBottom = 0f; }
            v.port = Ui.Text(v.root, 13, true, TextAnchor.MiddleRight);
            v.starboard = Ui.Text(v.root, 13, true, TextAnchor.MiddleRight);
            v.crew = Ui.Text(v.root, 12, true, TextAnchor.MiddleRight);
            v.water = Ui.Text(v.root, 12, true, TextAnchor.MiddleRight);
            v.info = Ui.Text(v.root, 12, false, TextAnchor.UpperCenter);
            return view = v;
        }

        void OnDestroyHud()
        {
            dangerLabel?.RemoveFromHierarchy();
            dangerLabel = null;
            if (view == null) return;
            view.root.RemoveFromHierarchy();
            view = null;
        }

        /// <summary>Her status panel and the danger of her magazine (ShipsHud, every frame after the camera).</summary>
        public void UpdateHud(Camera cam)
        {
            StatusBottom = float.NaN;
            // A magazine in danger: both sides see it, at the top of the screen (M3.11)
            bool danger = showStatus && MagazineDanger;
            if (danger && dangerLabel == null)
            {
                var center = HudRoot.Layer(HudLayer.Center);
                if (center != null) dangerLabel = Ui.Text(center, 20, true, TextAnchor.MiddleCenter);
            }
            dangerLabel?.Show(danger);
            if (danger && dangerLabel != null)
            {
                bool mine = TryGetComponent<PlayerShipInput>(out _);
                int dangerLeft = Mathf.CeilToInt(MagazineCountdown);
                if (dangerText == null || dangerLeft != dangerShown || mine != dangerMine)
                {
                    dangerShown = dangerLeft; dangerMine = mine;
                    dangerText = $"ПОЖЕЖА БІЛЯ ПОРОХОВОГО ПОГРЕБА — {(mine ? "ТВІЙ КОРАБЕЛЬ" : name)}: вибух через {dangerLeft} с";
                }
                float pulse = 0.65f + 0.35f * Mathf.Sin(Time.time * 9f);
                float dangerTop = Mathf.Max(70f, SailingGame.UI.TeamFlagsHud.Bottom + 10f, SailingGame.UI.ActivePause.Bottom + 6f, SailingGame.UI.BattleSpeed.Bottom + 6f);   // under the sides' flags (#221), the pause label (#224) and the speed (#332)
                dangerLabel.Place(Screen.width * 0.5f - 400f, dangerTop + 28f * All.IndexOf(this), 800f, 28f);
                dangerLabel.Set(dangerText, new Color(1f, 0.35f, 0.2f, pulse));
                dangerLabel.Shadow(1f, new Color(0f, 0f, 0f, 0.75f * pulse));
            }
            // Two panels at most (2026-12-19, the user): the ship the camera follows in the lower-left corner, the picked
            // enemy in the lower-right, the same size (#220). #293: a ship's panel is made only once she is in focus
            bool shown = showStatus && cam != null && InFocus;
            if (!shown) { view?.root.Show(false); panelAt = default; return; }
            var v = View();
            if (v == null) return;
            v.root.Show(true);
            bool own = shipCamera.Target == transform, picked = !own;
            // GunLaying (M10.8): the reload indicator replaces the gun icons
            bool rack = cannons != null && SailingGame.Combat.GunLaying.On(cannons);

            // u: the panel's px for a px of a 1440-high screen
            // The own ship's panel and the picked enemy's each have their size in the settings (#193)
            float w = Screen.height * PlanWidthOfScreen * (own ? GameSettings.ShipPanelScale : GameSettings.EnemyPanelScale), u = w / 203f;
            float planH = w * SailingGame.UI.ShipStatusPanel.Aspect;
            // Her guns lie along her sides (#189): port over the plan, starboard under it, the bow guns toward its bow
            float pad = 9f * u, sideGap = cannons != null ? Mathf.Round(5f * u) : 0f;
            float gunGap = Mathf.Max(1f, Mathf.Round(RackGap * u)), gunCell = Mathf.Max(4f, Mathf.Round(RackCell * u));
            float sideX = w * SailingGame.UI.ShipStatusPanel.SideFrom + 4f * u;
            float sideW = w * (SailingGame.UI.ShipStatusPanel.SideTo - SailingGame.UI.ShipStatusPanel.SideFrom) - 8f * u;
            float ih = Mathf.Max(10f, 14f * u);   // the gun icon, when the squares are off
            float rackP = rack ? SailingGame.UI.GunRack.Height(cannons, Broadside.Port, sideW, gunGap, gunCell) : 0f;
            float rackS = rack ? SailingGame.UI.GunRack.Height(cannons, Broadside.Starboard, sideW, gunGap, gunCell) : 0f;
            float sideH = cannons == null ? 0f : rack && Mathf.Max(rackP, rackS) > 0f ? Mathf.Max(rackP, rackS) : ih;
            float block = planH + 2f * (sideH + sideGap);
            // Her rig beside her, a mast for each of hers; her men (and the water in her, once there is any) under it all
            int n = Mathf.Max(1, sectionDamage.Length);
            float rigH = Mathf.Min(block, 66f * u), rigW = rigH * 0.5f * n;
            float countW = cannons != null ? 30f * u : 0f, inner = rigW + 6f * u + countW + w;
            float rowH = Mathf.Max(10f, 14f * u), barH = Mathf.Max(4f, barHeight * 0.8f * u);
            bool wet = Foundering || Flooding > 0.005f;
            float plateW = inner + pad * 2f + 3f * u, plateDry = pad + block + 7f * u + rowH + pad * 0.8f;
            float plateH = plateDry + (wet ? rowH + 2f * u : 0f);
            // The lower-left corner (the picked enemy: the lower-right), the plate's lower edge where the bars' was
            // (water adds a row under it); her name over it (#220). The check list's corner (M11.10) pushes the enemy's left
            float py = Mathf.Round(Screen.height - 66f - plateDry);
            float nameH = Mathf.Round(Mathf.Max(18f, 22f * u));
            float right = Screen.width - 24f;
            var checkList = SailingGame.UI.CheckListPanel.Occupied;
            if (picked && checkList.width > 0f && checkList.yMax > py - nameH) right = Mathf.Min(right, checkList.xMin - 12f);
            float px = Mathf.Round(picked ? right - plateW : 24f);
            float cx = px + plateW * 0.5f;
            // Everything of the panel from here is placed from the plate's corner
            v.root.Place(px, py, plateW, plateH);
            panelAt = new Rect(px, py - nameH, plateW, plateH + nameH);
            v.plate.Place(0f, 0f, plateW, plateH);
            v.plate.Round(7f * u);
            v.plate.Fill(Faded(SailingGame.UI.ShipStatusPanel.PlateColor));
            DrawName(v, new Rect(2f * u, -nameH - 2f * u, plateW - 4f * u, nameH), picked, u);
            float x0 = pad, top = pad, x = x0 + rigW + 6f * u + countW, yHull = top + sideH + sideGap;

            // Her rig (#189): full canvas at first, a mast empties from the top down as its section is shot up
            if (rigShown == null || rigShown.Length != n) rigShown = new float[n];
            for (int i = 0; i < n; i++) rigShown[i] = sectionDamage.Length == 0 ? 1f : MastHealth(i);
            var fire = rack ? SailingGame.Combat.GunLaying.FireSide : Broadside.Other;
            float crew = crewMax > 0 ? Crew / (float)crewMax : 0f, water = Foundering ? 1f : Mathf.Clamp01(Flooding);
            Color crewColor = Color.Lerp(CrewLow, CrewFull, crew);
            float blink = Inflow > 0.3f ? 0.5f + 0.5f * Mathf.Sin(Time.time * 10f) : 0f;
            Color waterNow = Color.Lerp(WaterColor, WaterDanger, blink);
            float numW = 30f * u, barX = x0 + rowH + 4f * u, barW = inner - rowH - 4f * u - numW - 4f * u;
            float yCrew = top + block + 7f * u, yWater = yCrew + rowH + 2f * u;
            var of = (w, n, rack, wet, fire, Crew);
            if (v.shape.Empty || UnityEngine.Time.unscaledTime >= panelNext || !of.Equals(panelOf))
            {
                panelOf = of;
                panelNext = UnityEngine.Time.unscaledTime + 1f / PanelPace;
                var s = v.shape;
                s.Clear();
                s.Fade = PanelFade;
                SailingGame.UI.ShipStatusPanel.DrawRig(s, new Rect(x0, top + (block - rigH) * 0.5f, rigW, rigH), rigShown, CanvasColor, CanvasGone);
                // Her hull (M3.8): the armour of her sides, bow and stern, her structure inside them
                SailingGame.UI.ShipStatusPanel.Draw(s, new Rect(x, yHull, w, planH), this);
                // the side's guns as squares (GunLaying, M10.8: a thin yellow frame round the side LMB would fire)
                if (rack)
                {
                    SailingGame.UI.GunRack.Draw(s, cannons, Broadside.Port, new Rect(x + sideX, top + sideH - rackP, sideW, rackP), gunGap, gunCell, true, fire == Broadside.Port);
                    SailingGame.UI.GunRack.Draw(s, cannons, Broadside.Starboard, new Rect(x + sideX, yHull + planH + sideGap, sideW, rackS), gunGap, gunCell, false, fire == Broadside.Starboard);
                }
                Bar(s, barX, yCrew + (rowH - barH) * 0.5f, barW, barH, crew, crewColor);
                if (wet) Bar(s, barX, yWater + (rowH - barH) * 0.5f, barW, barH, water, waterNow);
                s.Done();
            }

            int fs = Mathf.Clamp(Mathf.RoundToInt(15f * u), 10, 16);
            // Guns that can still fire: the count before each side; a gun icon when the squares are off
            bool guns = cannons != null;
            v.port.Show(guns); v.starboard.Show(guns);
            Icon(v.portGun, v.portGunShadow, default, Color.clear);
            Icon(v.starGun, v.starGunShadow, default, Color.clear);
            if (guns)
            {
                int pa = cannons.AliveCount(Broadside.Port), sa = cannons.AliveCount(Broadside.Starboard);
                int pt = cannons.GunCount(Broadside.Port), st = cannons.GunCount(Broadside.Starboard);
                if (pa != gunsShown.x || sa != gunsShown.y || portText == null)
                {
                    gunsShown = new Vector2Int(pa, sa);
                    portText = pa.ToString();
                    starboardText = sa.ToString();
                }
                float yP = top, yS = yHull + planH + sideGap;
                Color pc = pa * 2 < pt ? GunsLow : GunsOk, scol = sa * 2 < st ? GunsLow : GunsOk;
                if (!rack)
                {
                    Icon(v.portGun, v.portGunShadow, new Rect(x + sideX, yP + (sideH - ih) * 0.5f, ih * 2f, ih), pc);
                    Icon(v.starGun, v.starGunShadow, new Rect(x + sideX, yS + (sideH - ih) * 0.5f, ih * 2f, ih), scol);
                }
                Shadowed(v.port, new Rect(x - 4f * u - 44f, yP + sideH * 0.5f - 11f, 44f, 22f), portText, fs, pc);
                Shadowed(v.starboard, new Rect(x - 4f * u - 44f, yS + sideH * 0.5f - 11f, 44f, 22f), starboardText, fs, scol);
            }

            // Crew: a man to the waist says what the bar is, the men left after it (#189; was: a line under the bars, with
            // the sail handlers and the gunners apart)
            float y = yCrew;
            if (crewText == null || crewShown != Crew) { crewShown = Crew; crewText = Crew.ToString(); }
            Color crewLabel = crew < 0.35f ? Color.Lerp(CrewLow, TextColor, 0.25f) : TextColor;
            Icon(v.crewIcon, v.crewShadow, new Rect(x0, y, rowH, rowH), crewLabel);
            int small = Mathf.Clamp(Mathf.RoundToInt(12f * u), 10, 12);
            Shadowed(v.crew, new Rect(x0 + inner - 60f, y + rowH * 0.5f - 10f, 60f, 20f), crewText, small, crewLabel);
            y = yWater;
            // Water: its row comes once she takes water — a drop, the bar filling as she floods (it blinks while the water
            // comes in fast), the share of her reserve
            v.water.Show(wet);
            if (wet)
            {
                int percent = Mathf.RoundToInt(water * 100f);
                if (waterText == null || waterShown != percent) { waterShown = percent; waterText = percent + "%"; }
                Icon(v.drop, v.dropShadow, new Rect(x0, y, rowH, rowH), waterNow);
                Shadowed(v.water, new Rect(x0 + inner - 60f, y + rowH * 0.5f - 10f, 60f, 20f), waterText, small, WaterDanger);
            }
            else Icon(v.drop, v.dropShadow, default, Color.clear);
            y = plateH + 3f;

            // Small debug line while the balance is tuned
            int heel = Mathf.RoundToInt(Heel);
            var duty = crewOrders != null ? crewOrders.Duty : CrewDuty.Normal;
            int helmState = Mathf.RoundToInt(RudderHealth * 100f) * 8 + (RudderJammed ? 1 : 0) + (WheelDown ? 2 : 0) + (PumpsHit ? 4 : 0);
            // Ports under water (M5.3, M7.5): how many guns of each side can't fire
            int drownP = cannons != null ? cannons.DrownedCount(SailingGame.Combat.Broadside.Port) : 0;
            int drownS = cannons != null ? cannons.DrownedCount(SailingGame.Combat.Broadside.Starboard) : 0;
            helmState += (drownP + drownS) * 100000;
            if (holes.Count != infoHoles || heel != infoHeel || Foundering != infoSinking || duty != infoDuty || helmState != infoHelm)
            {
                infoHoles = holes.Count; infoHeel = heel; infoSinking = Foundering; infoDuty = duty; infoHelm = helmState;
                infoText = (Foundering ? "SINKING   " : "") + (duty == CrewDuty.Leaks ? "ALL HANDS: LEAKS   " : "") + $"holes {infoHoles}   крен {Mathf.Abs(infoHeel)}°" + (infoHeel > 1 ? " на лівий" : infoHeel < -1 ? " на правий" : "") +
                           (drownP + drownS > 0 ? $"   ПОРТИ ПІД ВОДОЮ: {(drownP > 0 ? $"лівий {drownP}" : "")}{(drownP > 0 && drownS > 0 ? ", " : "")}{(drownS > 0 ? $"правий {drownS}" : "")} гармат" : "") +
                           (RudderHealth < 0.995f ? $"   стерно {RudderHealth * 100f:F0}%" : "") + (RudderJammed ? " ЗАКЛИНИЛО" : "") +
                           (WheelDown ? "   штурвал розбито" : "") + (PumpsHit ? "   помпи пошкоджено" : "");
            }
            bool infoShown = holes.Count > 0 || Mathf.Abs(heel) > 2 || Foundering || duty != CrewDuty.Normal || helmState != 800;
            v.info.Show(infoShown);
            if (infoShown)
            {
                Shadowed(v.info, new Rect(plateW * 0.5f - 150f, y, 300f, 20f), infoText, Mathf.Max(11, fs - 2),
                         Foundering ? new Color(1f, 0.5f, 0.4f) : new Color(TextColor.r, TextColor.g, TextColor.b, 0.85f));
                y += 18f;
            }
            StatusBottom = py + y;
            StatusCenterX = cx;
        }

        string shipName;
        static readonly Color OwnMark = new Color(1f, 0.82f, 0.35f), EnemyMark = new Color(1f, 0.45f, 0.35f);

        /// <summary>Her name over her panel and whose she is (#220): «HMS Victory * Ви» on the left, «… * Ворог» on
        /// the right, flush with the panel's outer edge.</summary>
        void DrawName(PanelView v, Rect r, bool enemy, float u)
        {
            shipName ??= SailingGame.UI.ShipCard.NameOf(gameObject);
            string mark = enemy ? "  * Ворог" : "  * Ви";
            int size = Mathf.Clamp(Mathf.RoundToInt(17f * u), 12, 20);
            v.nameRow.Place(r);
            var pack = enemy ? Justify.FlexEnd : Justify.FlexStart;
            if (v.nameRow.style.justifyContent.value != pack) v.nameRow.style.justifyContent = pack;
            Named(v.name, shipName, size, TextColor);
            Named(v.mark, mark, size, enemy ? EnemyMark : OwnMark);
        }

        static void Named(Label l, string text, int size, Color color)
        {
            color.a *= PanelFade;
            l.Size(size);
            l.Set(text, color);
            l.Shadow(1f, new Color(0f, 0f, 0f, 0.75f * color.a));
        }

        /// <summary>Sail handlers left (M3.4).</summary>
        public int DeckCrewLeft => Mathf.Min(Crew, Mathf.Max(0, Mathf.RoundToInt(crewMax * deckCrewShare) - DeckKilled));
        /// <summary>Gunners left.</summary>
        public int GunCrewLeft => Mathf.Max(0, Crew - DeckCrewLeft);

        string crewText, waterText;
        int crewShown = -1, waterShown = -1;
        float[] rigShown;
        SailingGame.CameraControl.ShipCamera shipCamera;
        ShipTeam team;

        static Color Faded(Color c) { c.a *= PanelFade; return c; }

        static void Shadowed(Label l, Rect r, string text, int size, Color color)
        {
            color.a *= PanelFade;
            l.Place(r);
            l.Size(size);
            l.Set(text, color);
            l.Shadow(1f, new Color(0f, 0f, 0f, 0.75f * color.a));
        }

        /// <summary>An icon with a dark shadow a pixel off; <paramref name="color"/> clear hides it.</summary>
        static void Icon(Image icon, Image shadow, Rect r, Color color)
        {
            bool shown = color.a > 0f && r.width > 0f;
            icon.Show(shown); shadow.Show(shown);
            if (!shown) return;
            color.a = 1f;
            shadow.Place(new Rect(r.x + 1f, r.y + 1f, r.width, r.height));
            shadow.Tint(new Color(0f, 0f, 0f, 0.6f * color.a));
            icon.Place(r);
            icon.Tint(color);
        }

        static void Bar(HudShape s, float x, float y, float w, float h, float fill, Color color)
        {
            SailingGame.UI.ShipStatusPanel.Fill(s, x - 1f, y - 1f, w + 2f, h + 2f, BarBack);
            SailingGame.UI.ShipStatusPanel.Fill(s, x, y, w * Mathf.Clamp01(fill), h, color);
        }
    }
}
