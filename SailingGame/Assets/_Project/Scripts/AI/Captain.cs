using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.AI
{
    /// <summary>
    /// The 17 axes of a captain's character, each 0..1 (MECHANICS.md M6.9.2). New axes go at the end (saved files keep
    /// their order). 2026-12-10: Teamwork (it only spread the targets) gave its place to Temper; Learning is now his
    /// memory — what he learns in the battle itself as well as from past ones; Unpredictability is variety, not error.
    /// </summary>
    public enum Axis
    {
        Aggression, Risk, Range, FireDiscipline, RigTarget, CrewTarget, Manoeuvre, Seamanship,
        Cunning, Nerve, RepairDelay, Predation, Stubbornness, Unpredictability, Learning, Temper, Mind,
    }

    /// <summary>
    /// Tricks: every captain may try any of them (2026-12-10); his mastery 0..1 is how often he reaches for it and how
    /// well he judges the moment — 0 = never drilled (MECHANICS.md M6.9.6).
    /// </summary>
    public enum Trick { Cripple, Feint, TacticalRepair, CrossBow, MastHunt, WeatherGauge, HitRepairer, Chase }

    /// <summary>Habits and quirks: behaviour only, never better numbers than the player has (MECHANICS.md M6.9.7).</summary>
    // 2026-12-11 (v39, the user): Hothead, OpensFar, SlowThinker, Fidgety removed — the axes Temper, Range, Mind and
    // Unpredictability do that; the habits moved nothing measurable (run arena_121126_2)
    public enum Habit { HatesChain, FearsFire, NeverThroughWind, Vengeful, NeverStrikes, StrikesEarly, SparesMen }

    /// <summary>The actions every captain has, each with a leaning from his axes (MECHANICS.md M6.9.4).</summary>
    public enum Act { Bold, Shy, Ram, Patience, Retreats, KeepsWay, ReadsWind, ReadsPositions, CopyPlayers, Rake }

    /// <summary>
    /// A captain: a name, 17 axes, tricks with their mastery, habits. Everything the AI does differently follows from
    /// these numbers (leanings, ranges, thresholds, taste in shot); nothing else is set by hand. MECHANICS.md M6.9.
    /// </summary>
    public class Captain
    {
        public const int AxisCount = 17, TrickCount = 8, HabitCount = 7;

        public string name = "Капітан";
        public readonly float[] axes = new float[AxisCount];
        public readonly float[] tricks = new float[TrickCount];    // mastery; 0 = never drilled (he may still try it, seldom and badly)
        public readonly bool[] habits = new bool[HabitCount];
        /// <summary>Kept in the game's set (a file), and one of those shipped with the game (cannot be deleted).</summary>
        public bool saved, preset;
        /// <summary>Drawn for this battle only (never saved unless the player saves him).</summary>
        public bool generated;
        public string file;

        public Captain() { for (int i = 0; i < AxisCount; i++) axes[i] = 0.5f; }

        public float this[Axis a] { get => axes[(int)a]; set => axes[(int)a] = Mathf.Clamp01(value); }
        /// <summary>He has drilled it (for the words in the menu; any captain may try any trick).</summary>
        public bool Has(Trick t) => tricks[(int)t] > 0f;
        public float Mastery(Trick t) => tricks[(int)t];
        /// <summary>× his leaning toward a trick: what he never drilled he seldom reaches for, 0.35 .. 1 (a master).</summary>
        public float TrickUse(Trick t) => 0.35f + 0.65f * Mastery(t);
        /// <summary>× his mistake in judging the moment for a trick: 2.5 (never drilled) .. 1 (a master).</summary>
        public float TrickError(Trick t) => 1f + 1.5f * (1f - Mastery(t));
        public bool Has(Habit h) => habits[(int)h];

        public Captain Clone()
        {
            var c = new Captain { name = name, saved = saved, preset = preset, generated = generated, file = file };
            System.Array.Copy(axes, c.axes, AxisCount);
            System.Array.Copy(tricks, c.tricks, TrickCount);
            System.Array.Copy(habits, c.habits, HabitCount);
            return c;
        }

        // ------------------------------------------------------------------ leanings (M6.9.3, M6.9.4, M6.9.6)

        float Inv(Axis a) => 1f - this[a];
        static float Lean(float mix) => 0.15f + 0.70f * Mathf.Clamp01(mix);
        /// <summary>How often he makes the call one axis stands for: 15% (axis 0) … 85% (axis 1). A chance, not a rule (CLAUDE.md).</summary>
        public float LeanOf(Axis a) => Lean(this[a]);
        /// <summary>The same for a call two axes stand for together (their mean).</summary>
        public float LeanOf(Axis a, Axis b) => Lean(0.5f * (this[a] + this[b]));
        /// <summary>The same for a mix of axes (weights summing to 1) the caller makes.</summary>
        public static float LeanOfMix(float mix) => Lean(mix);
        /// <summary>
        /// How long a call he has rolled holds before he rolls it again: base seconds × ThinkScale — a quick mind
        /// (0.625) looks again sooner, a slow one (1.6, Slow thinker ×1.5) holds on longer. Every rolled plan (2026-12-11,
        /// the user: "all such things are tied to clever/dull").
        /// </summary>
        public float RollHold(float seconds) => seconds * ThinkScale;

        /// <summary>One axis in a leaning: its weight, and whether it counts the other way round (1 − axis).</summary>
        public readonly struct Term
        {
            public readonly Axis axis; public readonly float w; public readonly bool inv;
            public Term(Axis axis, float w, bool inv = false) { this.axis = axis; this.w = w; this.inv = inv; }
        }
        static Term T(Axis a, float w) => new Term(a, w);
        static Term N(Axis a, float w) => new Term(a, w, true);

        /// <summary>What a leaning toward an action every captain has is made of (weights sum to 1). MECHANICS.md M6.9.4.</summary>
        public static Term[] Mix(Act a) => a switch
        {
            Act.Bold => new[] { T(Axis.Aggression, 0.5f), T(Axis.Risk, 0.3f), N(Axis.Range, 0.2f) },
            Act.Shy => new[] { N(Axis.Risk, 0.4f), T(Axis.Manoeuvre, 0.3f), N(Axis.Aggression, 0.3f) },
            Act.Ram => new[] { T(Axis.Aggression, 0.55f), T(Axis.Risk, 0.25f), N(Axis.Range, 0.2f) },
            Act.Patience => new[] { T(Axis.RepairDelay, 0.6f), T(Axis.Aggression, 0.2f), T(Axis.Risk, 0.2f) },
            // Shown in his journal's tags; the leaning itself is RetreatLean (the more of fear or of a quick head, not a blend)
            Act.Retreats => new[] { N(Axis.Risk, 0.3f), N(Axis.Nerve, 0.2f), T(Axis.Mind, 0.3f), T(Axis.Cunning, 0.2f) },
            Act.KeepsWay => new[] { T(Axis.Seamanship, 0.6f), T(Axis.Manoeuvre, 0.4f) },
            Act.ReadsWind => new[] { T(Axis.Seamanship, 1f) },
            Act.ReadsPositions => new[] { T(Axis.Cunning, 0.6f), T(Axis.Learning, 0.4f) },
            Act.CopyPlayers => new[] { T(Axis.Learning, 1f) },
            // Rake. 2026-12-11 (v30, the user: tie the rake to manoeuvre and mind, so not every bot circles for it): was
            // 0.6 manoeuvre + 0.2 aggression + 0.2 cunning
            _ => new[] { T(Axis.Manoeuvre, 0.6f), T(Axis.Mind, 0.4f) },
        };

        /// <summary>What a leaning toward a trick is made of (weights sum to 1). MECHANICS.md M6.9.6.</summary>
        public static Term[] Mix(Trick t) => t switch
        {
            Trick.Cripple => new[] { T(Axis.Predation, 0.6f), T(Axis.Manoeuvre, 0.4f) },
            Trick.Feint => new[] { T(Axis.Cunning, 0.7f), T(Axis.Risk, 0.3f) },
            Trick.TacticalRepair => new[] { N(Axis.Risk, 0.6f), T(Axis.Cunning, 0.4f) },
            Trick.CrossBow => new[] { T(Axis.Aggression, 0.5f), T(Axis.Manoeuvre, 0.3f), T(Axis.Risk, 0.2f) },
            Trick.MastHunt => new[] { T(Axis.RigTarget, 0.7f), T(Axis.Predation, 0.3f) },
            Trick.WeatherGauge => new[] { T(Axis.Seamanship, 0.7f), N(Axis.Aggression, 0.3f) },
            Trick.HitRepairer => new[] { T(Axis.Aggression, 0.5f), T(Axis.Predation, 0.5f) },
            _ => new[] { T(Axis.Predation, 0.6f), T(Axis.Aggression, 0.4f) },   // Chase
        };

        float Lean(Term[] mix)
        {
            float m = 0f;
            foreach (var t in mix) m += t.w * (t.inv ? Inv(t.axis) : this[t.axis]);
            return Lean(m);
        }

        /// <summary>His leaning toward an action every captain has: 15..85%.</summary>
        public float Lean(Act a) => a == Act.Retreats ? RetreatLean : Lean(Mix(a));

        /// <summary>0..1: his fear — the same that weighs every risk (RiskDread): 0.6 × (1 − risk) + 0.4 × (1 − nerve).</summary>
        public float Fear => 0.6f * Inv(Axis.Risk) + 0.4f * Inv(Axis.Nerve);
        /// <summary>0..1: how quick a head he has for seeing a fight is lost: 0.6 × mind + 0.4 × cunning.</summary>
        public float BattleSense => 0.6f * this[Axis.Mind] + 0.4f * this[Axis.Cunning];
        /// <summary>
        /// His leaning to run from a fight he sees he is losing (2026-12-11, M6.11.2): only a coward or a quick head —
        /// the more of fear or battle sense, and only what is above 0.7 counts (0.7 → nothing, 0.9 → all):
        /// a brave dullard 15% (and he weighs it only when it is hopeless), a coward or a clever one up to 85%.
        /// </summary>
        public float RetreatLean => Lean(RetreatMind);
        /// <summary>0..1: how much of a coward or a quick head he is — only above 0.7 counts (arena run "check2": from the middle, ¾ of captains qualified and half the ships ran). 0 = he does not think of running unless it is hopeless.</summary>
        public float RetreatMind => Mathf.Clamp01((Mathf.Max(Fear, BattleSense) - 0.7f) / 0.2f);
        /// <summary>How often he weighs running while he is losing, s: 20 (slow) … 8 (quick: he sees it sooner). M6.11.2.</summary>
        public float RetreatEvery => 20f * (1f - 0.6f * this[Axis.Mind]);

        /// <summary>His leaning toward a trick (if he has it): 15..85%.</summary>
        public float Lean(Trick t) => Lean(Mix(t));

        /// <summary>
        /// The tags of his character behind a leaning (MECHANICS.md M6.9.13): each axis of the mix in words ("#агресивний",
        /// "#дуже обачний"), split into those that pushed him toward the action and those that held him back; an axis
        /// pulling less than 0.04 of the mix (near the middle) is left out. Strongest first.
        /// </summary>
        public void Tags(Term[] mix, List<string> forIt, List<string> against)
        {
            var pulls = new List<(float pull, string word)>();
            foreach (var t in mix)
            {
                float x = this[t.axis];
                float pull = t.w * ((t.inv ? 1f - x : x) - 0.5f);
                if (Mathf.Abs(pull) < 0.04f) continue;
                pulls.Add((pull, "#" + AxisTag(t.axis)));
            }
            pulls.Sort((p, q) => Mathf.Abs(q.pull).CompareTo(Mathf.Abs(p.pull)));
            foreach (var p in pulls) (p.pull > 0f ? forIt : against).Add(p.word);
        }

        /// <summary>An axis in words by where it stands: "дуже агресивний", "спокійний".</summary>
        public string AxisTag(Axis a)
        {
            float v = this[a];
            string w = v >= 0.5f ? AxisHigh[(int)a] : AxisLow[(int)a];
            return (v >= 0.8f || v <= 0.2f ? "дуже " : "") + w;
        }

        /// <summary>His dread of risk in words, with the axes behind it: "#обачний #панікує — боїться ризику (×0.95)".</summary>
        public string DreadTags()
        {
            float d = RiskDread;
            string how = d >= 0.85f ? "дуже боїться ризику" : d >= 0.65f ? "боїться ризику" : d >= 0.5f ? "зважає на ризик" : "майже не зважає на ризик";
            return $"#{AxisTag(Axis.Risk)} #{AxisTag(Axis.Nerve)} — {how} (×{d:F2})";
        }

        /// <summary>
        /// × how much a plan may cost before it counts as going badly: his nerve, 0.7 (panics) .. 1.3 (iron). MECHANICS.md M6.10.
        /// </summary>
        public float HurtTolerance => 0.7f + 0.6f * this[Axis.Nerve];

        /// <summary>What he means to do by each action every captain has (for his journal), in the order of Act.</summary>
        public static readonly string[] ActGoal =
        {
            "зблизитись на картеч, поки його борт перезаряджається, і вдарити першим",
            "стати носом чи кормою до його зарядженого борту, поки наш перезаряджається: його залп — у вузьку ціль",
            "врізатись форштевнем у його борт",
            "не знімати людей з гармат на ремонт, поки він поруч (гармати заряджаються втричі повільніше)",
            "вийти з бою, який програє, поки ще може піти",
            "тримати більше вітрил у бою, щоб не втрачати хід",
            "повертати так, щоб не втрачати хід на вітрі",
            "обирати курс до позицій, що окупались у минулих боях",
            "битись з дистанції, найкращої для гравців",
            "зайти з його корми чи носа для поздовжнього залпу",
        };

        // ------------------------------------------------------------------ numbers from the axes (M6.9.5)

        /// <summary>× the 'best' range of each shot he fights at: 0.6..1.3.</summary>
        public float RangeScale => 0.6f + 0.7f * this[Axis.Range];
        /// <summary>× his level's minimum hit chance before he fires: 0.65..1.55 (2026-12-11, v33: was 0.85..1.35 — run
        /// "knipel": the axis moved the volleys 11% and the hits a gun 2%, its win effect within the noise; M6.9.5).</summary>
        public float HoldFire => 0.65f + 0.9f * this[Axis.FireDiscipline];
        /// <summary>× his aim error: one who waits for a sure hit lays his guns with care — ×1.2 (fires at once) … ×0.8 (v33, M6.9.5).</summary>
        public float AimCare => 1.2f - 0.4f * this[Axis.FireDiscipline];
        public float RetreatFlood => 0.30f + 0.30f * this[Axis.Risk];
        public float RetreatCrew => Has(Habit.SparesMen) ? 0.5f : 0.40f - 0.20f * this[Axis.Risk];
        public float RetreatRig => 0.50f - 0.30f * this[Axis.Risk];
        /// <summary>Hull this low (share of HP) and he counts himself hurt: 30% (careful) .. 10% (reckless). 2026-12-10: the hull did not count at all.</summary>
        public float RetreatHull => 0.30f - 0.20f * this[Axis.Risk];
        /// <summary>Water in the hold before he calls all hands to repairs: 18% (mends at once) … 66% (mends later). 2026-12-11
        /// (v33): was 30 … 60% — run "knipel": the axis' win effect was within the noise (M6.9.5).</summary>
        public float RepairFlood => 0.18f + 0.48f * this[Axis.RepairDelay];
        /// <summary>More holes than the carpenters can plug (the water only gains): all hands at this much water, 5…30% (v33: was 8…25%).</summary>
        public float OverwhelmedFlood => 0.05f + 0.25f * this[Axis.RepairDelay];
        /// <summary>Added to the mode he is in when he weighs the modes (don't flip-flop): +0.05..+0.25.</summary>
        public float Hysteresis => 0.05f + 0.20f * this[Axis.Stubbornness];
        /// <summary>× the weight of raking among the modes: 0.49 (stands broadside) .. 1.12 (always after her ends); broadside weighs 0.75.</summary>
        public float RakeDrive => 0.35f + 0.9f * Lean(Act.Rake);
        /// <summary>
        /// His moods (2026-12-10, Unpredictability is variety now, not error): every 30-50 s each mode's weight gets a new
        /// offset of this spread, and the range he fights at a new factor of 1 ± RangeMood.
        /// </summary>
        public float ModeMood => 0.15f * this[Axis.Unpredictability];
        public float RangeMood => 0.12f * this[Axis.Unpredictability];
        /// <summary>A shot that reaches her keeps at least this chance in his draw: 0 (by the book) .. 5%.</summary>
        public float AmmoFloor => 0.05f * this[Axis.Unpredictability];
        /// <summary>× the worth of the shot already in the guns when he draws again (changing costs a broadside): 1.10 .. 1.25.</summary>
        public float AmmoStay => 1.10f + 0.15f * this[Axis.Stubbornness];

        // ---- seamanship and learning as a measure, not a coin (2026-12-10: they were once-a-battle rolls)
        /// <summary>Least sail he keeps lying broadside in a fight: 60% .. 85% (seamanship, manoeuvre).</summary>
        public float MinFightSail => Mathf.Lerp(0.6f, 0.85f, (Lean(Act.KeepsWay) - 0.15f) / 0.7f);
        /// <summary>× how strongly the positions that paid in past battles pull his heading: 0 .. 1 (cunning, memory).</summary>
        public float PositionPull => Mathf.Clamp01((Lean(Act.ReadsPositions) - 0.15f) / 0.7f);
        /// <summary>× how far he moves his range toward the one the players do best from: 0 .. 1 (memory).</summary>
        public float CopyBlend => Mathf.Clamp01((Lean(Act.CopyPlayers) - 0.15f) / 0.7f);
        /// <summary>Spread of his mistake (drawn once a battle) about how long a turn through the wind takes: 0 (lives by the wind) .. ±50%.</summary>
        public float WindMisjudge => 0.5f * Inv(Axis.Seamanship);

        // ---- islands and shoals (MECHANICS.md M6.13, 2026-12-10)
        /// <summary>How far ahead he watches for ground, s of way: 12 (landsman) .. 35 (lives by the wind).</summary>
        public float ShoreSight => 16f + 22f * this[Axis.Seamanship];   // 2026-12-11 (v33): was 12 + 23 (M6.13.4)
        /// <summary>Water he wants under the keel, m: 0.5 .. 3.</summary>
        public float ShoreMargin => 0.5f + 2.5f * this[Axis.Seamanship];
        /// <summary>Chance he misses the shore ahead when it first comes in sight (busy with the fight): 40% .. 0, × his level.</summary>
        public float ShoreLapse => 0.4f * Inv(Axis.Seamanship) * Inv(Axis.Seamanship);
        /// <summary>How long such a lapse lasts, s: 10 .. 3.</summary>
        public float ShoreLapseTime => 3f + 7f * Inv(Axis.Seamanship);
        /// <summary>How well a small ship uses the shoals against a big one (runs where she can't follow): 0.3 .. 1 (seamanship, cunning).</summary>
        public float ShoalCunning => 0.3f + 0.7f * (0.5f * this[Axis.Seamanship] + 0.5f * this[Axis.Cunning]);

        // ---- the short memory of a battle (MECHANICS.md M6.11)
        /// <summary>How much of his leaning one burnt move takes off, 0.15 (repeats his mistakes) .. 0.9; a move that paid gives a third back.</summary>
        public float MemoryGain => 0.15f + 0.75f * this[Axis.Learning];
        /// <summary>Seconds in which a lesson of this battle fades to half: 90 .. 390.</summary>
        public float MemoryHalfLife => 90f + 300f * this[Axis.Learning];
        /// <summary>Times he must see the enemy do a thing before he answers it: 1 (cunning) .. 3; 0 = he never does (cunning under 0.2).</summary>
        public int CounterNeeds => this[Axis.Cunning] < 0.2f ? 0 : this[Axis.Cunning] >= 0.7f ? 1 : this[Axis.Cunning] >= 0.4f ? 2 : 3;

        // ---- temper (2026-12-10, in the place of Teamwork)
        /// <summary>How fast losses anger him: × the share lost (men + hull) × 10; 0.2 (ice) .. 1.6.</summary>
        public float TemperGain => 0.2f + 1.4f * this[Axis.Temper];
        /// <summary>Seconds in which his anger cools to a third: 20 (flexible) .. 45 (stubborn).</summary>
        public float TemperCool => 20f + 25f * this[Axis.Stubbornness];
        /// <summary>× the level's seconds between his rethinks.</summary>
        /// <summary>
        /// × the level's seconds between his rethinks, by his mind: slow 2.4 .. 1 in the middle .. fast 0.625
        /// (2.4^(1 − 2·mind) below the middle, 1.6^(1 − 2·mind) above). 2026-12-11 (v39, the user): a dull mind must
        /// rethink tactics and course slowly and so lose more; was 1.6 .. 0.625, the Slow thinker habit (× 1.5) gone into
        /// the axis. MECHANICS.md M6.9.5.
        /// </summary>
        public float ThinkScale => Mathf.Pow(this[Axis.Mind] < 0.5f ? 2.4f : 1.6f, 1f - 2f * this[Axis.Mind]);
        /// <summary>
        /// Seconds a plan under way must look bad (its worth less the risk he dreads under his hold) before he drops it:
        /// a quick mind 1.5 s, a slow one 6.5 s (4 s in the middle), × his stubbornness 0.7..1.3. MECHANICS.md M6.10.
        /// </summary>
        public float AbortDelay => (1.5f + 5f * Inv(Axis.Mind)) * (0.7f + 0.6f * this[Axis.Stubbornness]);
        /// <summary>A plan whose worth less his dread of its risk falls under this is going wrong: 0.1 (stubborn) .. 0.3. MECHANICS.md M6.10.</summary>
        public float PlanHold => 0.3f - 0.2f * this[Axis.Stubbornness];
        public float AmmoTemperature => Mathf.Clamp(0.12f + 0.25f * this[Axis.Unpredictability] - 0.08f * this[Axis.Stubbornness], 0.08f, 0.4f);
        /// <summary>His taste in shot, × the worth of round / chain / grape (2026-12-08: wider, 0.4..1.6 — a captain who
        /// hardly cares for the rig took chain as often as anyone and brought a mast down twice).</summary>
        public Vector3 AmmoTaste => new Vector3(
            (0.7f + 0.8f * Inv(Axis.RigTarget) * Inv(Axis.CrewTarget)) * Mathf.Lerp(0.8f, 1.2f, this[Axis.Range]),
            Has(Habit.HatesChain) ? 0f : 0.4f + 1.2f * this[Axis.RigTarget],
            (0.4f + 1.2f * this[Axis.CrewTarget]) * (Has(Habit.SparesMen) ? 0.6f : 1f) * Mathf.Lerp(1.5f, 0.6f, this[Axis.Range]));

        /// <summary>
        /// 2026-12-11 (the user: tie grape to the Range axis): how far a close fighter moves the range he wants from
        /// round shot's toward grape's — 0 from the middle of the axis up, 0.7 at its close end.
        /// </summary>
        // v39 (2026-12-11, the user: close fighters come closer): 0.9 at the close end (was 0.7)
        public float GrapeRange => 0.9f * Mathf.Clamp01((0.5f - this[Axis.Range]) / 0.5f);
        /// <summary>0..1: how far toward the edge of his guns' reach a far fighter wants to be (the Range axis above its middle; M6.9.5, v32).</summary>
        /// 2026-12-11 (v33): a square root, not a straight line — run "knipel" (5015 mirror battles): the far third (axis
        /// > 0.67) wanted 337 m in a three-decker, 301 m in the frigate, and fired from 301 / 239 m; the user: "should be
        /// 360-450". Now axis 0.67 → 0.58 of the way, 0.83 → 0.81, 1 → 1.
        public float FarRange => Mathf.Sqrt(Mathf.Clamp01((this[Axis.Range] - 0.5f) / 0.5f));

        /// <summary>
        /// 2026-12-11 (the user): makes use of an enemy hard aground — only a seaman who manoeuvres and thinks
        /// (0.4 seamanship + 0.3 manoeuvre + 0.3 mind): nothing under 0.55, in full from 0.85.
        /// </summary>
        public float AgroundWit => Mathf.InverseLerp(0.55f, 0.85f, 0.4f * this[Axis.Seamanship] + 0.3f * this[Axis.Manoeuvre] + 0.3f * this[Axis.Mind]);
        /// <summary>× ShipAI.maxFireTurn: how far he will swing to bring a loaded side to bear: 0.5..1.5 (25..75° at 50).</summary>
        public float FireTurnScale => 0.5f + 1.0f * this[Axis.Manoeuvre];
        /// <summary>
        /// Degrees a second his limit for a turn onto a firing heading grows once a side has waited loaded 5 s with her in
        /// reach: 1 (calm, holds fire) .. 3 (aggressive, fires at once). MECHANICS.md M6.3, M6.9.5
        /// </summary>
        public float FireTurnGrowth => 2f * (0.5f + 0.5f * this[Axis.Aggression] + 0.5f * Inv(Axis.FireDiscipline));
        /// <summary>
        /// × the risk of every decision (what she may do to us while he does it), taken off its worth: 0.3 (reckless, cool)
        /// .. 1.1 (careful, jumpy). Was the ram's alone (RamDread) until 2026-12-09. MECHANICS.md M6.9.3, M6.10.
        /// </summary>
        public float RiskDread => 0.3f + 0.8f * (0.6f * Inv(Axis.Risk) + 0.4f * Inv(Axis.Nerve));
        /// <summary>Strikes when the hold is fuller than this (the game's own limit for men stays: MECHANICS.md M3.6).</summary>
        public float StrikeFlood => Has(Habit.NeverStrikes) ? 0.92f : Has(Habit.StrikesEarly) ? 0.70f : 0.85f;
        /// <summary>Strikes with fewer men than this share (0 = only the game's limit).</summary>
        public float StrikeCrew => Has(Habit.StrikesEarly) ? 0.2f : 0f;

        // ---- damage model 2.0 (2026-12-10, MECHANICS.md M6.14): each use of the new damage by his axes
        /// <summary>Evading: his bow this far off the line to her, degrees: a fine ship-handler 25, a clumsy one 45.</summary>
        public float EvadeAngle => 45f - 20f * this[Axis.Manoeuvre];
        /// <summary>
        /// How much fresher one of his sides (or more battered one of her sections) must be before he sees it (hull fatigue,
        /// 0..1, M3.8): a sharp mind 0.1, a dull one 0.35.
        /// </summary>
        public float NoticeWear => 0.35f - 0.25f * this[Axis.Mind];
        /// <summary>Her section he aims at by its wear: a sharp mind always, a dull one a third of the time.</summary>
        public float AimWearChance => 0.33f + 0.67f * this[Axis.Mind];
        /// <summary>A side's first broadside (tighter, M5.8): the chance he wants ×0.95..1.25 — disciplined waits, hot-tempered fires.</summary>
        public float FirstBroadsideWait => Mathf.Clamp(1f + 0.25f * this[Axis.FireDiscipline] - 0.1f * this[Axis.Temper], 0.95f, 1.25f);
        /// <summary>Grape at her sail handlers when she is faster: +0..+45% worth by his taste for men (Crew target).</summary>
        public float GrapeAtHandlers => 0.45f * this[Axis.CrewTarget];
        /// <summary>Seconds before all hands to a fire by a magazine (M3.11): 0 (careful, or fears fire) .. 5 (bold and cool).</summary>
        public float MagazineFireDelay => Has(Habit.FearsFire) ? 0f : 5f * this[Axis.Risk] * this[Axis.Nerve];
        /// <summary>Within this of her magazine about to blow he runs, m (the blast reaches 80): careful 130, bold 70.</summary>
        public float BlastFleeRange => 130f - 60f * this[Axis.Risk];
        /// <summary>Weight of keeping his holed side to windward (M7.5): a poor seaman 0.1, a fine one 0.4.</summary>
        public float WindwardHoles => 0.1f + 0.3f * this[Axis.Seamanship];
        /// <summary>Share of his fighting side's ports under water before he takes in sail (M7.5): a fine seaman 15%, a poor one 35%.</summary>
        public float DrownedPortsLimit => 0.35f - 0.2f * this[Axis.Seamanship];
        /// <summary>His rudder this weak with her in reach: mend it first (M3.12): 0.5 (mends at once) .. 0.15 (mends later; v33: was 0.4 .. 0.2).</summary>
        public float RudderRepairAt => 0.5f - 0.35f * this[Axis.RepairDelay];
        /// <summary>How far the battles on the project may move a leaning (when they tell clearly, ShipAI.Learned): ±0.05..±0.15.</summary>
        public float LearnShift => 0.05f + 0.10f * this[Axis.Learning];

        /// <summary>
        /// How far from converged (ShipCannons.Bloom, 0 = fully) he lets his guns be when he fires (MECHANICS.md M5.6, M6.9.5):
        /// iron nerve 0.05 (waits ~5 s of the 7), none 0.4 (~2.6 s); under fire a jumpy one fires sooner still, up to 0.8.
        /// </summary>
        /// <summary>
        /// The share of the hits a converged side would give that he lets go wide to fire now (2026-12-11, the user: "Nerve
        /// 1 means he fires when fewer balls fly past her, not that he always waits for 100%"; MECHANICS.md M6.9.5):
        /// iron nerve 5%, none 40%; under fire a jumpy one up to 80%. Close in, where the spread still lands on her, he
        /// fires at once whatever his nerve.
        /// </summary>
        public float LossWant(bool underFire) =>
            Mathf.Clamp01(0.05f + 0.35f * Inv(Axis.Nerve) + (underFire ? 0.4f * Inv(Axis.Nerve) : 0f));
        public float ConvergeWant(bool underFire) =>
            Mathf.Clamp01(0.05f + 0.35f * Inv(Axis.Nerve) + (underFire ? 0.4f * Inv(Axis.Nerve) : 0f));

        /// <summary>× his aiming mistake: losses (the larger share of hull or men) shake a captain with little nerve; a mast of his own going over, for 10 s more.</summary>
        public float NerveScale(float losses, bool mastJustFell)
        {
            float s = 1f + 0.8f * Inv(Axis.Nerve) * Mathf.Clamp01(losses);
            if (mastJustFell) s *= 1f + 0.5f * Inv(Axis.Nerve);
            return s;
        }

        // ------------------------------------------------------------------ words (Ukrainian, for the menu and the logs)

        public static readonly string[] AxisKey =
        {
            "aggression", "risk", "range", "fireDiscipline", "rigTarget", "crewTarget", "manoeuvre", "seamanship",
            "cunning", "nerve", "repairDelay", "predation", "stubbornness", "unpredictability", "learning", "temper", "mind",
        };
        public static readonly string[] AxisTitle =
        {
            "Агресивність", "Ризик", "Дистанція", "Вогонь", "Ціль", "Жорстокість", "Маневр", "Морська вправність",
            "Хитрість", "Витримка", "Ремонт", "Хижість", "Упертість", "Непередбачуваність", "Пам'ять", "Запальність", "Розум",
        };
        public static readonly string[] AxisLow =
        {
            "спокійний", "обачний", "ближній бій", "стріляє одразу", "корпус", "б'є корабель", "стоїть бортом", "сухопутний",
            "прямолінійний", "панікує", "латає одразу", "ігнорує слабкість", "гнучкий", "передбачуваний", "повторює помилки", "холоднокровний", "повільний розум",
        };
        public static readonly string[] AxisHigh =
        {
            "агресивний", "ризиковий", "далекий бій", "чекає певного влучання", "рангоут", "б'є людей", "постійно в русі", "живе вітром",
            "хитрий", "залізний", "латає потім", "добиває", "упертий", "непередбачуваний", "вчиться на помилках", "запальний", "швидкий розум",
        };

        public static readonly string[] TrickKey = { "cripple", "feint", "tacticalRepair", "crossBow", "mastHunt", "weatherGauge", "hitRepairer", "chase" };
        public static readonly string[] TrickTitle =
        {
            "Мертва зона калеки", "Фальшивий відступ", "Тактичний ремонт", "Прохід під носом",
            "Полювання на щогли", "Навітряна позиція", "Удар по тому, хто ремонтується", "Переслідування",
        };
        public static readonly string[] TrickNote =
        {
            "ворог не може повертати — стає носом чи кормою до нього, де його гармати не дістають",
            "тікає, а коли ворог женеться носом уперед (його гармати мовчать), різко лягає бортом",
            "перед ремонтом стає кормою до ворога й ремонтується, поки той не може стріляти",
            "ворог іде на нього — перетинає курс перед його носом і б'є поздовжнім залпом",
            "книпелі в найпошкодженішу щоглу, поки не впаде",
            "перед боєм заходить з навітряного боку, навіть ціною часу",
            "борт ворога мовчить довше звичайного (екіпаж зайнятий) — тисне впритул",
            "ворог тікає — женеться, книпелі по рангоуту, щоб не втік",
        };

        public static readonly string[] HabitKey = { "hatesChain", "fearsFire", "neverThroughWind", "vengeful", "neverStrikes", "strikesEarly", "sparesMen" };
        public static readonly string[] HabitTitle =
        {
            "Ненавидить книпелі", "Боїться вогню", "Не повертає через вітер", "Мстивий", "Не здається",
            "Здається рано", "Береже людей",
        };
        public static readonly string[] HabitNote =
        {
            "ніколи не заряджає книпелі",
            "гасить пожежу одразу, не чекає залпу",
            "завжди зважає на вітер; через вітер повертає, лише коли за вітром удвічі довше",
            "збили його щоглу — 60 с б'є книпелями",
            "спускає прапор лише при > 92% води",
            "спускає прапор при < 20% людей або > 70% води",
            "тікає вже при < 50% людей, менше картечі",
        };
        /// <summary>Pairs that cannot go together.</summary>
        public static bool Clash(Habit a, Habit b) =>
            (a == Habit.NeverStrikes && b == Habit.StrikesEarly) || (a == Habit.StrikesEarly && b == Habit.NeverStrikes);

        public static readonly string[] ActTitle = { "Зблизитись, поки твій борт порожній", "Відвернути від твого зарядженого борту", "Таран", "Відкласти ремонт під вогнем", "Відступити, коли програє", "Тримати хід (вітрила в бою)", "Чуття вітру", "Читати позиції", "Копіювати гравців", "Поздовжній залп" };

        /// <summary>A word for how far an axis leans: "дуже агресивний", "обачний", "" (middle).</summary>
        public string AxisWord(Axis a)
        {
            float v = this[a];
            if (v >= 0.8f) return "дуже " + AxisHigh[(int)a];
            if (v >= 0.65f) return AxisHigh[(int)a];
            if (v <= 0.2f) return "дуже " + AxisLow[(int)a];
            if (v <= 0.35f) return AxisLow[(int)a];
            return "";
        }

        /// <summary>The 3 axes he leans on most, in words: "дуже агресивний, ризиковий, хитрий".</summary>
        public string Sketch(int count = 3)
        {
            var order = new List<int>();
            for (int i = 0; i < AxisCount; i++) order.Add(i);
            order.Sort((x, y) => Mathf.Abs(axes[y] - 0.5f).CompareTo(Mathf.Abs(axes[x] - 0.5f)));
            var words = new List<string>();
            foreach (int i in order)
            {
                string w = AxisWord((Axis)i);
                if (w.Length > 0) words.Add(w);
                if (words.Count >= count) break;
            }
            return words.Count > 0 ? string.Join(", ", words) : "врівноважений";
        }

        public string TricksText()
        {
            var parts = new List<string>();
            for (int i = 0; i < TrickCount; i++) if (tricks[i] >= 0.3f) parts.Add($"{TrickTitle[i]} {tricks[i] * 100f:F0}%");
            return parts.Count > 0 ? string.Join(", ", parts) : "жодного не відпрацював";
        }

        public string HabitsText()
        {
            var parts = new List<string>();
            for (int i = 0; i < HabitCount; i++) if (habits[i]) parts.Add(HabitTitle[i]);
            return parts.Count > 0 ? string.Join(", ", parts) : "немає";
        }

        /// <summary>What he is good at, from his axes, tricks and habits.</summary>
        public List<string> Strengths()
        {
            var s = new List<string>();
            if (this[Axis.Aggression] >= 0.7f) s.Add("тисне: зближується щоразу, як твій борт порожній");
            if (this[Axis.Range] >= 0.7f) s.Add("б'є здалеку, куди тобі важко дістати");
            if (this[Axis.Range] <= 0.3f) s.Add("впритул дуже небезпечний: картеч і таран");
            if (this[Axis.FireDiscipline] >= 0.7f) s.Add("стріляє рідко, але влучно");
            if (this[Axis.Manoeuvre] >= 0.7f) s.Add("постійно маневрує, шукає твою корму й ніс");
            if (this[Axis.Seamanship] >= 0.7f) s.Add("добре читає вітер, не втрачає хід");
            if (this[Axis.Cunning] >= 0.7f) s.Add("хитрий: з першого разу помічає твою манеру й відповідає на неї");
            if (this[Axis.Nerve] >= 0.7f) s.Add("залізні нерви: під вогнем цілиться так само й чекає зведення гармат");
            if (this[Axis.Risk] <= 0.3f) s.Add("береже корабель: рано ремонтується й рано відходить");
            if (this[Axis.Predation] >= 0.7f) s.Add("одразу помічає твою слабкість і добиває");
            if (this[Axis.Learning] >= 0.7f) s.Add("вчиться на помилках: що раз не вдалося — вдруге в цьому бою майже не пробує");
            if (this[Axis.Temper] <= 0.25f) s.Add("холоднокровний: влучання не збивають його з плану");
            if (this[Axis.Unpredictability] >= 0.7f) s.Add("непередбачуваний: міняє дистанцію й манеру кожні пів хвилини");
            if (this[Axis.Mind] >= 0.7f) s.Add("швидкий розум: часто переглядає план і кидає його, щойно щось іде не так");
            if (Has(Habit.NeverStrikes)) s.Add("не здається до останнього");
            for (int i = 0; i < TrickCount; i++) if (tricks[i] >= 0.6f) s.Add($"вміє: {TrickTitle[i].ToLowerInvariant()}");
            if (s.Count == 0) s.Add("нічим особливо не вирізняється — рівний супротивник");
            return s;
        }

        /// <summary>How to beat him, from his axes, tricks and habits.</summary>
        public List<string> Weaknesses()
        {
            var w = new List<string>();
            if (this[Axis.Aggression] >= 0.7f) w.Add("іде на тебе носом — зустрічай повним бортовим залпом");
            if (this[Axis.Risk] >= 0.7f) w.Add("не береже себе: вода накопичується, тисни, поки він не відремонтувався");
            if (this[Axis.Risk] <= 0.3f) w.Add("тікає рано, кормою до тебе — це позиція для твого поздовжнього залпу");
            if (this[Axis.Manoeuvre] <= 0.3f) w.Add("стоїть бортом на одному місці — заходь з корми чи носа");
            if (this[Axis.Stubbornness] >= 0.7f) w.Add("передбачуваний: майже не міняє снаряд і план");
            if (this[Axis.RigTarget] >= 0.7f) w.Add("ріже такелаж, а твій корпус цілий — вигравай обмін ядрами");
            if (this[Axis.Range] >= 0.7f) w.Add("здалеку влучає мало — зближуйся, і він почне відходити");
            if (this[Axis.Range] <= 0.3f) w.Add("поки він зближується, у тебе кілька вільних залпів");
            if (this[Axis.Nerve] <= 0.3f) w.Add("під вогнем панікує: стріляє, не дочекавшись зведення, а після кількох влучань мажe");
            if (this[Axis.Seamanship] <= 0.3f) w.Add("погано читає вітер: заманюй у поворот через вітер");
            if (this[Axis.FireDiscipline] <= 0.3f) w.Add("стріляє навмання й рано — витримай перший залп і відповідай впритул");
            if (this[Axis.Unpredictability] <= 0.2f) w.Add("діє за шаблоном — за кілька хвилин його видно наскрізь");
            if (this[Axis.Cunning] >= 0.7f) w.Add("якщо не ведешся на його пастки (не женешся), його план розвалюється");
            if (this[Axis.Cunning] < 0.2f) w.Add("прямолінійний: не відповідає на твою манеру — один прийом працює весь бій");
            if (this[Axis.Learning] <= 0.3f) w.Add("повторює помилки: на ту саму приманку ведеться знову й знову");
            if (this[Axis.Temper] >= 0.7f) w.Add("запальний: після болючого залпу лізе ближче й стріляє поспіхом — зустрінь його другим бортом");
            if (Mastery(Trick.Feint) >= 0.5f) w.Add("не женися за ним носом уперед, коли він «тікає»");
            if (Has(Habit.HatesChain)) w.Add("ніколи не б'є книпелями — твій рангоут у безпеці");
            if (Has(Habit.StrikesEarly)) w.Add("здається рано — дотисни");
            if (this[Axis.Mind] <= 0.3f) w.Add("повільний розум: довго тримається плану, що вже не вдається — карай його за це");
            if (w.Count == 0) w.Add("явних слабкостей немає — шукай їх у бою");
            return w;
        }

        // ------------------------------------------------------------------ the file (MECHANICS.md M6.9.9)

        [System.Serializable]
        public class AxesJson
        {
            public float aggression = 0.5f, risk = 0.5f, range = 0.5f, fireDiscipline = 0.5f, rigTarget = 0.5f, crewTarget = 0.5f,
                manoeuvre = 0.5f, seamanship = 0.5f, cunning = 0.5f, nerve = 0.5f, repairDelay = 0.5f, predation = 0.5f,
                stubbornness = 0.5f, unpredictability = 0.5f, learning = 0.5f, temper = 0.5f, mind = 0.5f;
        }

        [System.Serializable]
        public class TricksJson
        {
            public float cripple, feint, tacticalRepair, crossBow, mastHunt, weatherGauge, hitRepairer, chase;
        }

        [System.Serializable]
        public class Json
        {
            public string name;
            public bool preset;
            public AxesJson axes = new AxesJson();
            public TricksJson tricks = new TricksJson();
            public string[] habits = new string[0];
        }

        public Json ToJson()
        {
            var j = new Json { name = name, preset = preset };
            var a = j.axes;
            a.aggression = axes[0]; a.risk = axes[1]; a.range = axes[2]; a.fireDiscipline = axes[3]; a.rigTarget = axes[4]; a.crewTarget = axes[5];
            a.manoeuvre = axes[6]; a.seamanship = axes[7]; a.cunning = axes[8]; a.nerve = axes[9]; a.repairDelay = axes[10]; a.predation = axes[11];
            a.stubbornness = axes[12]; a.unpredictability = axes[13]; a.learning = axes[14]; a.temper = axes[15]; a.mind = axes[16];
            var t = j.tricks;
            t.cripple = tricks[0]; t.feint = tricks[1]; t.tacticalRepair = tricks[2]; t.crossBow = tricks[3];
            t.mastHunt = tricks[4]; t.weatherGauge = tricks[5]; t.hitRepairer = tricks[6]; t.chase = tricks[7];
            var hs = new List<string>();
            for (int i = 0; i < HabitCount; i++) if (habits[i]) hs.Add(HabitKey[i]);
            j.habits = hs.ToArray();
            return j;
        }

        public static Captain FromJson(Json j)
        {
            var c = new Captain { name = string.IsNullOrEmpty(j.name) ? "Капітан" : j.name, preset = j.preset };
            var a = j.axes ?? new AxesJson();
            float[] v = { a.aggression, a.risk, a.range, a.fireDiscipline, a.rigTarget, a.crewTarget, a.manoeuvre, a.seamanship,
                          a.cunning, a.nerve, a.repairDelay, a.predation, a.stubbornness, a.unpredictability, a.learning, a.temper, a.mind };
            for (int i = 0; i < AxisCount; i++) c.axes[i] = Mathf.Clamp01(v[i]);
            var t = j.tricks ?? new TricksJson();
            float[] m = { t.cripple, t.feint, t.tacticalRepair, t.crossBow, t.mastHunt, t.weatherGauge, t.hitRepairer, t.chase };
            for (int i = 0; i < TrickCount; i++) c.tricks[i] = Mathf.Clamp01(m[i]);
            if (j.habits != null)
                foreach (var h in j.habits)
                {
                    int i = System.Array.IndexOf(HabitKey, h);
                    if (i >= 0) c.habits[i] = true;
                }
            return c;
        }

        /// <summary>For the battle record: name, axes, tricks, habits in one line.</summary>
        public string RecordLine() => JsonUtility.ToJson(ToJson());
    }
}
