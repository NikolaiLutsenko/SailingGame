using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.AI
{
    /// <summary>The 16 axes of a captain's character, each 0..1 (MECHANICS.md M6.9.2).</summary>
    public enum Axis
    {
        Aggression, Risk, Range, FireDiscipline, RigTarget, CrewTarget, Manoeuvre, Seamanship,
        Cunning, Nerve, RepairDelay, Predation, Stubbornness, Unpredictability, Learning, Teamwork,
    }

    /// <summary>Tricks: only a captain who has one uses it, with a mastery 0..1 (MECHANICS.md M6.9.6).</summary>
    public enum Trick { Cripple, Feint, Ambush, TacticalRepair, CrossBow, MastHunt, WeatherGauge, HitRepairer, Chase }

    /// <summary>Habits and quirks: behaviour only, never better numbers than the player has (MECHANICS.md M6.9.7).</summary>
    public enum Habit { HatesChain, FearsFire, NeverThroughWind, Vengeful, Hothead, NeverStrikes, StrikesEarly, SparesMen, OpensFar, SlowThinker, Fidgety }

    /// <summary>The actions every captain has, each with a leaning from his axes (MECHANICS.md M6.9.4).</summary>
    public enum Act { Bold, Shy, Ram, Patience, FightsOn, KeepsWay, ReadsWind, ReadsPositions, CopyPlayers, Rake }

    /// <summary>
    /// A captain: a name, 16 axes, tricks with their mastery, habits. Everything the AI does differently follows from
    /// these numbers (leanings, ranges, thresholds, taste in shot); nothing else is set by hand. MECHANICS.md M6.9.
    /// </summary>
    public class Captain
    {
        public const int AxisCount = 16, TrickCount = 9, HabitCount = 11;

        public string name = "Капітан";
        public readonly float[] axes = new float[AxisCount];
        public readonly float[] tricks = new float[TrickCount];    // mastery; 0 = he has not got it
        public readonly bool[] habits = new bool[HabitCount];
        /// <summary>Kept in the game's set (a file), and one of those shipped with the game (cannot be deleted).</summary>
        public bool saved, preset;
        /// <summary>Drawn for this battle only (never saved unless the player saves him).</summary>
        public bool generated;
        public string file;

        public Captain() { for (int i = 0; i < AxisCount; i++) axes[i] = 0.5f; }

        public float this[Axis a] { get => axes[(int)a]; set => axes[(int)a] = Mathf.Clamp01(value); }
        public bool Has(Trick t) => tricks[(int)t] > 0f;
        public float Mastery(Trick t) => tricks[(int)t];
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

        /// <summary>His leaning toward an action every captain has: 15..85%.</summary>
        public float Lean(Act a) => a switch
        {
            Act.Bold => Lean(0.5f * this[Axis.Aggression] + 0.3f * this[Axis.Risk] + 0.2f * Inv(Axis.Range)),
            Act.Shy => Lean(0.4f * Inv(Axis.Risk) + 0.3f * this[Axis.Manoeuvre] + 0.3f * Inv(Axis.Aggression)),
            Act.Ram => Lean(0.55f * this[Axis.Aggression] + 0.25f * this[Axis.Risk] + 0.2f * Inv(Axis.Range)),
            Act.Patience => Lean(0.6f * this[Axis.RepairDelay] + 0.2f * this[Axis.Aggression] + 0.2f * this[Axis.Risk]),
            Act.FightsOn => Lean(0.4f * this[Axis.Risk] + 0.3f * this[Axis.Nerve] + 0.3f * this[Axis.Aggression]),
            Act.KeepsWay => Lean(0.6f * this[Axis.Seamanship] + 0.4f * this[Axis.Manoeuvre]),
            Act.ReadsWind => Lean(this[Axis.Seamanship]),
            Act.ReadsPositions => Lean(0.6f * this[Axis.Cunning] + 0.4f * this[Axis.Learning]),
            Act.CopyPlayers => Lean(this[Axis.Learning]),
            _ => Lean(0.6f * this[Axis.Manoeuvre] + 0.2f * this[Axis.Aggression] + 0.2f * this[Axis.Cunning]),   // Rake
        };

        /// <summary>His leaning toward a trick (if he has it): 15..85%.</summary>
        public float Lean(Trick t) => t switch
        {
            Trick.Cripple => Lean(0.6f * this[Axis.Predation] + 0.4f * this[Axis.Manoeuvre]),
            Trick.Feint => Lean(0.7f * this[Axis.Cunning] + 0.3f * this[Axis.Risk]),
            Trick.Ambush => Lean(0.6f * this[Axis.FireDiscipline] + 0.4f * this[Axis.Cunning]),
            Trick.TacticalRepair => Lean(0.6f * Inv(Axis.Risk) + 0.4f * this[Axis.Cunning]),
            Trick.CrossBow => Lean(0.5f * this[Axis.Aggression] + 0.3f * this[Axis.Manoeuvre] + 0.2f * this[Axis.Risk]),
            Trick.MastHunt => Lean(0.7f * this[Axis.RigTarget] + 0.3f * this[Axis.Predation]),
            Trick.WeatherGauge => Lean(0.7f * this[Axis.Seamanship] + 0.3f * Inv(Axis.Aggression)),
            Trick.HitRepairer => Lean(0.5f * this[Axis.Aggression] + 0.5f * this[Axis.Predation]),
            _ => Lean(0.6f * this[Axis.Predation] + 0.4f * this[Axis.Aggression]),   // Chase
        };

        // ------------------------------------------------------------------ numbers from the axes (M6.9.5)

        /// <summary>× the 'best' range of each shot he fights at: 0.6..1.3.</summary>
        public float RangeScale => 0.6f + 0.7f * this[Axis.Range];
        /// <summary>× his level's minimum hit chance before he fires: 0.85..1.35.</summary>
        public float HoldFire => 0.85f + 0.5f * this[Axis.FireDiscipline];
        public float RetreatFlood => 0.30f + 0.30f * this[Axis.Risk];
        public float RetreatCrew => Has(Habit.SparesMen) ? 0.5f : 0.40f - 0.20f * this[Axis.Risk];
        public float RetreatRig => 0.50f - 0.30f * this[Axis.Risk];
        public float RepairFlood => 0.30f + 0.30f * this[Axis.RepairDelay];
        /// <summary>Added to the mode he is in when he weighs the modes (don't flip-flop): +0.05..+0.25, Fidgety −0.05.</summary>
        public float Hysteresis => Mathf.Max(0.02f, 0.05f + 0.20f * this[Axis.Stubbornness] - (Has(Habit.Fidgety) ? 0.05f : 0f));
        /// <summary>A target already hunted by a ship of ours looks this much further per hunter, m.</summary>
        public float TeamSpread => 80f + 280f * this[Axis.Teamwork];
        /// <summary>× the level's seconds between his rethinks.</summary>
        public float ThinkScale => Has(Habit.SlowThinker) ? 1.5f : Has(Habit.Fidgety) ? 0.6f : 1f;
        public float AmmoTemperature => Mathf.Clamp(0.12f + 0.25f * this[Axis.Unpredictability] - 0.08f * this[Axis.Stubbornness], 0.08f, 0.4f);
        /// <summary>His taste in shot, × the worth of round / chain / grape (2026-12-08: wider, 0.4..1.6 — a captain who
        /// hardly cares for the rig took chain as often as anyone and brought a mast down twice).</summary>
        public Vector3 AmmoTaste => new Vector3(
            0.7f + 0.8f * Inv(Axis.RigTarget) * Inv(Axis.CrewTarget),
            Has(Habit.HatesChain) ? 0f : 0.4f + 1.2f * this[Axis.RigTarget],
            (0.4f + 1.2f * this[Axis.CrewTarget]) * (Has(Habit.SparesMen) ? 0.6f : 1f));
        /// <summary>× ShipAI.maxFireTurn: how far he will swing to bring a loaded side to bear: 0.5..1.5 (25..75° at 50).</summary>
        public float FireTurnScale => 0.5f + 1.0f * this[Axis.Manoeuvre];
        /// <summary>
        /// Degrees a second his limit for a turn onto a firing heading grows once a side has waited loaded 5 s with her in
        /// reach: 1 (calm, holds fire) .. 3 (aggressive, fires at once). MECHANICS.md M6.3, M6.9.5
        /// </summary>
        public float FireTurnGrowth => 2f * (0.5f + 0.5f * this[Axis.Aggression] + 0.5f * Inv(Axis.FireDiscipline));
        /// <summary>× the fire he reckons he takes bow on, running in to ram: 0.3 (reckless, cool) .. 1.1 (careful, jumpy).</summary>
        public float RamDread => 0.3f + 0.8f * (0.6f * Inv(Axis.Risk) + 0.4f * Inv(Axis.Nerve));
        /// <summary>A ram under way is given up when its worth falls under this: 0.1 (stubborn) .. 0.3.</summary>
        public float RamHold => 0.3f - 0.2f * this[Axis.Stubbornness];
        /// <summary>Strikes when the hold is fuller than this (the game's own limit for men stays: MECHANICS.md M3.6).</summary>
        public float StrikeFlood => Has(Habit.NeverStrikes) ? 0.92f : Has(Habit.StrikesEarly) ? 0.70f : 0.85f;
        /// <summary>Strikes with fewer men than this share (0 = only the game's limit).</summary>
        public float StrikeCrew => Has(Habit.StrikesEarly) ? 0.2f : 0f;
        /// <summary>How far the battles on the project may move a leaning: ±0.05..±0.15.</summary>
        public float LearnShift => 0.05f + 0.10f * this[Axis.Learning];

        /// <summary>
        /// How far from converged (ShipCannons.Bloom, 0 = fully) he lets his guns be when he fires (MECHANICS.md M5.6, M6.9.5):
        /// iron nerve 0.05 (waits ~5 s of the 7), none 0.4 (~2.6 s); under fire a jumpy one fires sooner still, up to 0.8.
        /// </summary>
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
            "cunning", "nerve", "repairDelay", "predation", "stubbornness", "unpredictability", "learning", "teamwork",
        };
        public static readonly string[] AxisTitle =
        {
            "Агресивність", "Ризик", "Дистанція", "Вогонь", "Ціль", "Жорстокість", "Маневр", "Морська вправність",
            "Хитрість", "Витримка", "Ремонт", "Хижість", "Упертість", "Непередбачуваність", "Навчання", "Командність",
        };
        public static readonly string[] AxisLow =
        {
            "спокійний", "обачний", "ближній бій", "стріляє одразу", "корпус", "б'є корабель", "стоїть бортом", "сухопутний",
            "прямолінійний", "панікує", "латає одразу", "ігнорує слабкість", "гнучкий", "передбачуваний", "тримається свого", "одинак",
        };
        public static readonly string[] AxisHigh =
        {
            "агресивний", "ризиковий", "далекий бій", "чекає певного влучання", "рангоут", "б'є людей", "постійно в русі", "живе вітром",
            "хитрий", "залізний", "латає потім", "добиває", "упертий", "непередбачуваний", "вчиться", "командний",
        };

        public static readonly string[] TrickKey = { "cripple", "feint", "ambush", "tacticalRepair", "crossBow", "mastHunt", "weatherGauge", "hitRepairer", "chase" };
        public static readonly string[] TrickTitle =
        {
            "Мертва зона калеки", "Фальшивий відступ", "Засідка", "Тактичний ремонт", "Прохід під носом",
            "Полювання на щогли", "Навітряна позиція", "Удар по тому, хто ремонтується", "Переслідування",
        };
        public static readonly string[] TrickNote =
        {
            "ворог не може повертати — стає носом чи кормою до нього, де його гармати не дістають",
            "тікає, а коли ворог женеться носом уперед (його гармати мовчать), різко лягає бортом",
            "не стріляє першим: підпускає й дає найкращий перший залп",
            "перед ремонтом стає кормою до ворога й ремонтується, поки той не може стріляти",
            "ворог іде на нього — перетинає курс перед його носом і б'є поздовжнім залпом",
            "книпелі в найпошкодженішу щоглу, поки не впаде",
            "перед боєм заходить з навітряного боку, навіть ціною часу",
            "борт ворога мовчить довше звичайного (екіпаж зайнятий) — тисне впритул",
            "ворог тікає — женеться, книпелі по рангоуту, щоб не втік",
        };

        public static readonly string[] HabitKey = { "hatesChain", "fearsFire", "neverThroughWind", "vengeful", "hothead", "neverStrikes", "strikesEarly", "sparesMen", "opensFar", "slowThinker", "fidgety" };
        public static readonly string[] HabitTitle =
        {
            "Ненавидить книпелі", "Боїться вогню", "Не повертає через вітер", "Мстивий", "Гарячковий", "Не здається",
            "Здається рано", "Береже людей", "Відкриває бій здалеку", "Повільно думає", "Метушливий",
        };
        public static readonly string[] HabitNote =
        {
            "ніколи не заряджає книпелі",
            "гасить пожежу одразу, не чекає залпу",
            "завжди зважає на вітер і не бере поворот через вітер",
            "збили його щоглу — 60 с б'є книпелями",
            "отримав відчутний залп — 20 с кидається впритул",
            "спускає прапор лише при > 92% води",
            "спускає прапор при < 20% людей або > 70% води",
            "тікає вже при < 50% людей, менше картечі",
            "перший залп — здалеку, навіть з малою ймовірністю",
            "думає в 1.5 раза рідше",
            "думає частіше, але кидається між режимами",
        };
        /// <summary>Pairs that cannot go together.</summary>
        public static bool Clash(Habit a, Habit b) =>
            (a == Habit.NeverStrikes && b == Habit.StrikesEarly) || (a == Habit.StrikesEarly && b == Habit.NeverStrikes) ||
            (a == Habit.SlowThinker && b == Habit.Fidgety) || (a == Habit.Fidgety && b == Habit.SlowThinker);

        public static readonly string[] ActTitle = { "Зблизитись, поки твій борт порожній", "Відвернути від твого зарядженого борту", "Таран", "Відкласти ремонт під вогнем", "Битись з малим екіпажем", "Тримати хід", "Зважати на вітер", "Читати позиції", "Копіювати гравців", "Поздовжній залп" };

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
            for (int i = 0; i < TrickCount; i++) if (tricks[i] > 0f) parts.Add($"{TrickTitle[i]} {tricks[i] * 100f:F0}%");
            return parts.Count > 0 ? string.Join(", ", parts) : "немає";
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
            if (this[Axis.Cunning] >= 0.7f) s.Add("хитрий: обирає позиції, що окупались");
            if (this[Axis.Nerve] >= 0.7f) s.Add("залізні нерви: під вогнем цілиться так само й чекає зведення гармат");
            if (this[Axis.Risk] <= 0.3f) s.Add("береже корабель: рано ремонтується й рано відходить");
            if (this[Axis.Predation] >= 0.7f) s.Add("одразу помічає твою слабкість і добиває");
            if (this[Axis.Learning] >= 0.7f) s.Add("вчиться на минулих боях");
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
            if (Has(Trick.Feint)) w.Add("не женися за ним носом уперед, коли він «тікає»");
            if (Has(Habit.HatesChain)) w.Add("ніколи не б'є книпелями — твій рангоут у безпеці");
            if (Has(Habit.StrikesEarly)) w.Add("здається рано — дотисни");
            if (Has(Habit.SlowThinker)) w.Add("думає повільно — швидка зміна курсу його спантеличує");
            if (Has(Habit.Hothead)) w.Add("після відчутного залпу кидається впритул — будь готовий з другим бортом");
            if (w.Count == 0) w.Add("явних слабкостей немає — шукай їх у бою");
            return w;
        }

        // ------------------------------------------------------------------ the file (MECHANICS.md M6.9.9)

        [System.Serializable]
        public class AxesJson
        {
            public float aggression = 0.5f, risk = 0.5f, range = 0.5f, fireDiscipline = 0.5f, rigTarget = 0.5f, crewTarget = 0.5f,
                manoeuvre = 0.5f, seamanship = 0.5f, cunning = 0.5f, nerve = 0.5f, repairDelay = 0.5f, predation = 0.5f,
                stubbornness = 0.5f, unpredictability = 0.5f, learning = 0.5f, teamwork = 0.5f;
        }

        [System.Serializable]
        public class TricksJson
        {
            public float cripple, feint, ambush, tacticalRepair, crossBow, mastHunt, weatherGauge, hitRepairer, chase;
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
            a.stubbornness = axes[12]; a.unpredictability = axes[13]; a.learning = axes[14]; a.teamwork = axes[15];
            var t = j.tricks;
            t.cripple = tricks[0]; t.feint = tricks[1]; t.ambush = tricks[2]; t.tacticalRepair = tricks[3]; t.crossBow = tricks[4];
            t.mastHunt = tricks[5]; t.weatherGauge = tricks[6]; t.hitRepairer = tricks[7]; t.chase = tricks[8];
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
                          a.cunning, a.nerve, a.repairDelay, a.predation, a.stubbornness, a.unpredictability, a.learning, a.teamwork };
            for (int i = 0; i < AxisCount; i++) c.axes[i] = Mathf.Clamp01(v[i]);
            var t = j.tricks ?? new TricksJson();
            float[] m = { t.cripple, t.feint, t.ambush, t.tacticalRepair, t.crossBow, t.mastHunt, t.weatherGauge, t.hitRepairer, t.chase };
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
