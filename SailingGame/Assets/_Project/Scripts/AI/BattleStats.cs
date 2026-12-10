using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace SailingGame.AI
{
    /// <summary>
    /// Everything the battles on the project have shown, as sections of tables — one computation shown two ways: the
    /// in-game statistics window (UI/StatsWindow, F10) and the editor's HTML report (SailingGame → Battle Report).
    ///
    /// First the balance of the shot (is any of them too strong?): what a broadside of each does — men, hull, masts,
    /// guns, holes below the water — per broadside and per minute of firing (by its own reload: Chain loads 1.5x as long,
    /// Grape 0.7x), by distance; the best at each distance and by how much; and a verdict. Then accuracy, each shot,
    /// where the balls fall, where on her they strike, which situations paid, moves, the battles.
    ///
    /// "Toward enemy defeat" (one number per broadside): men over 88% of her crew (she is beaten at 12% left) + HP over her
    /// hull (beaten at 1%). Masts and flooding count separately (they slow her, sink her), not in it.
    /// </summary>
    public static class BattleStats
    {
        public enum Tone { Plain, You, AI, Good, Bad, Dim, Head }

        public struct Cell
        {
            public string text;
            public Tone tone;
            public float bar;   // 0..1 draws a bar after the text; < 0 none
            public Cell(string text, Tone tone = Tone.Plain, float bar = -1f) { this.text = text; this.tone = tone; this.bar = bar; }
            public static implicit operator Cell(string s) => new Cell(s);
        }

        public class Table
        {
            public string title;
            public string[] headers;
            public readonly List<Cell[]> rows = new List<Cell[]>();
            public void Add(params Cell[] r) => rows.Add(r);
        }

        public class Section
        {
            public string title, note;
            public readonly List<Table> tables = new List<Table>();
            public readonly List<Cell> lines = new List<Cell>();   // verdicts, remarks (before the tables)
        }

        public static readonly string[] Ammo = { "Ядро", "Книпель", "Картеч" };
        static readonly float[] DefaultReload = { 10f, 15f, 7f };   // older records: the base reload x the shot's
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ------------------------------------------------------------------ loading

        /// <summary>
        /// Every battle summary there is: the project's BattleData/battles (in a build: the copy next to the .exe) and
        /// this machine's Logs/battles (battles not yet gathered), each battle once.
        /// </summary>
        public static List<BotKnowledge.BattleSummary> LoadAll()
        {
            string root = Path.GetDirectoryName(Application.dataPath) ?? ".";
            var dirs = new[] { Path.Combine(root, "BattleData", "battles"), Path.Combine(root, "Logs", "battles") };
            var byId = new Dictionary<string, BotKnowledge.BattleSummary>();
            foreach (string dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string f in Directory.GetFiles(dir, "*.summary.json"))
                {
                    try
                    {
                        var b = JsonUtility.FromJson<BotKnowledge.BattleSummary>(File.ReadAllText(f));
                        if (b == null || b.volleys == null) continue;
                        string id = string.IsNullOrEmpty(b.id) ? Path.GetFileName(f) : b.id;
                        // The game's own summary over one made from a record
                        if (!byId.TryGetValue(id, out var had) || (had.converter > 0 && b.converter == 0)) byId[id] = b;
                    }
                    catch (Exception e) { Debug.LogWarning($"[Stats] skipped {Path.GetFileName(f)}: {e.Message}"); }
                }
            }
            return byId.Values.ToList();
        }

        // ------------------------------------------------------------------ measures

        static float CrewMax(BotKnowledge.VolleyRow v) => v.foeCrewMax > 0f ? v.foeCrewMax : 850f;
        static float HullMax(BotKnowledge.VolleyRow v) => v.foeHullMax > 0f ? v.foeHullMax : 3000f;
        /// <summary>Balls of a broadside that hit (round and chain: each once, never more than guns; a raking ball used to count once
        /// per part it struck). Grape: every pellet hit.</summary>
        static int BallsHit(BotKnowledge.VolleyRow v) => v.ammo != 2 && v.gunsFired > 0 ? Mathf.Min(v.aimedHits, v.gunsFired) : v.hits;

        /// <summary>Toward her defeat, share: men over 88% of her crew + HP over 99% of her hull.</summary>
        public static float Defeat(BotKnowledge.VolleyRow v) => v.crew / (0.88f * CrewMax(v)) + v.hp / (0.99f * HullMax(v));

        /// <summary>Seconds this broadside's guns need to load again (older records: the shot's usual reload).</summary>
        static float Reload(BotKnowledge.VolleyRow v) => v.reload > 0.5f ? v.reload : DefaultReload[Mathf.Clamp(v.ammo, 0, 2)];

        /// <summary>Per minute of firing that one side: what it did x 60 / its reload, averaged.</summary>
        static float PerMinute(List<BotKnowledge.VolleyRow> r, Func<BotKnowledge.VolleyRow, float> f) =>
            r.Count == 0 ? 0f : r.Average(v => f(v) * 60f / Reload(v));

        static int Bin(float dist, float step) => Mathf.FloorToInt(Mathf.Min(dist, 1000f) / step) * (int)step;

        static string Num(double v, string f = "F1") => v.ToString(f, Inv);
        static string Pct(float a, float b) => b > 0f ? (100f * a / b).ToString("F0", Inv) + "%" : "—";
        static string Signed(double v, string f = "F0") => (v > 0 ? "+" : v < 0 ? "−" : "") + Math.Abs(v).ToString(f, Inv);
        static Cell Who(bool player) => new Cell(player ? "ти" : "бот", player ? Tone.You : Tone.AI);

        // ------------------------------------------------------------------ Ukrainian names for what the records keep in English
        // (records, BotKnowledge and the bot match moves by their English keys: only what is shown is translated)

        static readonly Dictionary<string, string> MoveNames = new Dictionary<string, string>
        {
            { "hard over", "кермо на борт" }, { "sail in", "прибрати вітрила" }, { "full sail", "усі вітрила" },
            { "repairs", "ремонт" }, { "fight the fire", "гасити пожежу" },
            { "AI: close in", "бот: зближується" }, { "AI: keep the range", "бот: тримає дистанцію" },
            { "AI: fight on", "бот: б'ється далі" }, { "AI: run with few men", "бот: тікає, бо мало людей" }, { "AI: run", "бот: відходить, бо побитий" },
            { "AI: turn away", "бот: відвертає ніс чи корму" }, { "AI: hold on", "бот: тримає курс" },
            { "AI: put off repairs", "бот: відкладає ремонт" }, { "AI: repair under fire", "бот: ремонт під вогнем" },
            { "AI: rake the cripple", "бот: заходить у мертвий сектор скаліченого" },
        };

        static string AmmoKey(string k) => k == "Round" ? "ядро" : k == "Chain" ? "книпель" : k == "Grape" ? "картеч" : k;
        static string AmmoAcc(string k) => k == "Round" ? "ядра" : k == "Chain" ? "книпелі" : k == "Grape" ? "картеч" : k;

        /// <summary>A recorded move ("load Grape", "volley Round 200-300 m", "AI: close in"…) in Ukrainian.</summary>
        public static string MoveUa(string m)
        {
            if (string.IsNullOrEmpty(m)) return "";
            if (MoveNames.TryGetValue(m, out var ua)) return ua;
            if (m.StartsWith("load ")) return "зарядити " + AmmoAcc(m.Substring(5));
            if (m.StartsWith("AI: abort ")) return "бот: кидає план — " + ShipAI.PlanUaOf(m.Substring(10));
            if (m.StartsWith("volley "))
            {
                var p = m.Substring(7).Split(' ');
                if (p.Length >= 2) return $"залп {AmmoKey(p[0])}, {p[1].Replace('-', '–')} м";
            }
            return m;
        }

        static readonly (string en, string ua)[] SpotWords =
        {
            ("below water", "нижче води"), ("waterline", "ватерлінія"), ("upper works", "надбудови"), ("over the deck", "над палубою"),
            ("lower gun deck", "нижня гарматна палуба"), ("middle gun deck", "середня гарматна палуба"),
            ("upper gun deck", "верхня гарматна палуба"), ("gun deck", "гарматна палуба"),
            ("stern post (rudder)", "ахтерштевень (стерно)"), ("bow", "ніс"), ("waist", "середина"), ("stern", "корма"),
            ("fore", "фок"), ("main", "грот"), ("mizzen", "бізань"), ("jigger", "джигер"),
            ("mast", "щогла"), ("yard", "рея"), ("sail", "вітрило"), ("lower", "нижнє"), ("middle", "середнє"), ("upper", "верхнє"),
        };

        /// <summary>A hit spot key ("middle gun deck · waist", "main sail lower", "fore mast"…) in Ukrainian.</summary>
        public static string SpotUa(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            var parts = key.Split(new[] { " · " }, StringSplitOptions.None);
            for (int i = 0; i < parts.Length; i++)
            {
                string x = parts[i];
                // a mast, yard or sail: "<mast> mast" -> "щогла <фок>", "<mast> sail <tier>" -> "вітрило <фок> <нижнє>"
                var w = x.Split(' ');
                if (w.Length >= 2 && (w[1] == "mast" || w[1] == "yard" || w[1] == "sail") && !x.StartsWith("gun deck"))
                {
                    string what = Word(w[1]), mast = Word(w[0]);
                    parts[i] = w.Length >= 3 ? $"{what} {mast}, {Word(w[2])}" : $"{what} {mast}";
                    continue;
                }
                if (x.StartsWith("gun deck ") && int.TryParse(x.Substring(9), out int n)) { parts[i] = $"гарматна палуба {n}"; continue; }
                parts[i] = Word(x);
            }
            return string.Join(" · ", parts);
        }

        static string Word(string en)
        {
            foreach (var (e, u) in SpotWords) if (e == en) return u;
            return en;
        }

        static string ModeUa(string m) => m switch
        {
            "Duel" => "дуель", "OneVsTwo" => "1 проти 2", "TwoVsTwo" => "2 на 2", "TargetPractice" => "стрільби", null => "", _ => m,
        };

        static string LevelUa(string d) => d switch { "Easy" => "легкий", "Normal" => "звичайний", "Hard" => "важкий", null => "?", _ => d };

        static string OutcomeUa(string o) => o switch
        {
            "player won" => "перемога", "player lost" => "поразка", null => "", "" => "", _ => "не закінчено",
        };

        // ------------------------------------------------------------------ the sections

        public static List<Section> Build(List<BotKnowledge.BattleSummary> battles)
        {
            var all = battles.SelectMany(b => b.volleys ?? new List<BotKnowledge.VolleyRow>()).Where(v => v != null).ToList();
            var list = new List<Section>
            {
                Balance(all, battles),
                Overview(battles, all),
                Accuracy(all),
                EachShot(all),
                Falls(all),
                Spots(all),
                Situations(all),
                Moves(battles),
                Positions(battles),
                Battles(battles),
            };
            return list;
        }

        // ---- balance of the shot

        static Section Balance(List<BotKnowledge.VolleyRow> all, List<BotKnowledge.BattleSummary> battles)
        {
            var s = new Section
            {
                title = "Баланс снарядів",
                note = "Чи не задужий якийсь снаряд? Усі залпи всіх кораблів. За хвилину = що зробив залп × 60 / його перезарядка (ядро 10 с, " +
                       "книпель 15 с, картеч 7 с при повному екіпажі). До поразки = люди / 88% екіпажу ворога + HP / 99% корпусу ворога. " +
                       "Щогли й пробоїни нижче води рахуються окремо (вони сповільнюють і топлять корабель).",
            };
            var t = new Table
            {
                title = "Кожен снаряд, усі дистанції",
                headers = new[] { "снаряд", "залпів", "частка", "дистанція", "влуч./гармату", "люди", "HP", "щогли", "нижче води", "до поразки/залп", "до поразки/хв", "щогли/хв" },
            };
            float maxMin = 0f;
            for (int k = 0; k < 3; k++) maxMin = Mathf.Max(maxMin, PerMinute(all.Where(v => v.ammo == k).ToList(), Defeat));
            for (int k = 0; k < 3; k++)
            {
                var r = all.Where(v => v.ammo == k).ToList();
                if (r.Count == 0) { t.Add(Ammo[k], new Cell("—", Tone.Dim)); continue; }
                int fired = r.Sum(v => v.gunsFired);
                float dm = PerMinute(r, Defeat);
                t.Add(Ammo[k], r.Count.ToString(), Pct(r.Count, all.Count), Num(r.Average(v => v.dist), "F0") + " м",
                      fired > 0 ? Num(r.Where(v => v.gunsFired > 0).Sum(BallsHit) / (float)fired, "F2") : "—",
                      Num(r.Average(v => v.crew)), Num(r.Average(v => v.hp), "F0"), Num(r.Average(v => v.masts), "F2"),
                      Num(r.Average(v => v.belowWater), "F1"), Num(r.Average(Defeat) * 100f) + "%",
                      new Cell(Num(dm * 100f) + "%", Tone.Plain, maxMin > 0f ? dm / maxMin : -1f), Num(PerMinute(r, v => v.masts), "F2"));
            }
            s.tables.Add(t);

            // The best at each distance
            var bt = new Table
            {
                title = "До поразки ворога за хвилину, за дистанцією (у дужках — залпів; найкращий зеленим)",
                headers = new[] { "дистанція", "Ядро", "Книпель", "Картеч", "найкращий", "відрив" },
            };
            var winners = new List<(int bin, int k, float lead, bool sure)>();
            foreach (int d in all.Select(v => Bin(v.dist, 100f)).Distinct().OrderBy(x => x))
            {
                var vals = new float[3];
                var n = new int[3];
                for (int k = 0; k < 3; k++)
                {
                    var r = all.Where(v => v.ammo == k && Bin(v.dist, 100f) == d).ToList();
                    n[k] = r.Count;
                    vals[k] = r.Count > 0 ? PerMinute(r, Defeat) : -1f;
                }
                int best = -1, second = -1;
                for (int k = 0; k < 3; k++)
                {
                    if (vals[k] < 0f) continue;
                    if (best < 0 || vals[k] > vals[best]) { second = best; best = k; }
                    else if (second < 0 || vals[k] > vals[second]) second = k;
                }
                var row = new Cell[6];
                row[0] = $"{d}–{d + 100} м";
                for (int k = 0; k < 3; k++)
                    row[k + 1] = vals[k] < 0f ? new Cell("—", Tone.Dim)
                        : new Cell($"{Num(vals[k] * 100f)}% ({n[k]})", k == best ? Tone.Good : n[k] < 8 ? Tone.Dim : Tone.Plain);
                bool sure = best >= 0 && n[best] >= 8 && (second < 0 || n[second] >= 8);
                float lead = best >= 0 && second >= 0 && vals[second] > 0f ? vals[best] / vals[second] : float.PositiveInfinity;
                row[4] = best >= 0 ? new Cell(Ammo[best], sure ? Tone.Good : Tone.Dim) : new Cell("—", Tone.Dim);
                row[5] = second >= 0 ? new Cell($"x{(float.IsInfinity(lead) ? "∞" : Num(lead, "F1"))}", sure ? Tone.Plain : Tone.Dim) : new Cell("один", Tone.Dim);
                bt.Add(row);
                if (best >= 0 && second >= 0) winners.Add((d, best, lead, sure));
            }
            s.tables.Add(bt);

            // Verdict
            var sureOnes = winners.Where(w => w.sure).ToList();
            if (sureOnes.Count == 0)
                s.lines.Add(new Cell("Поки замало залпів для висновку: щоб порівняти снаряди на дистанції, кожному там потрібно 8+ залпів.", Tone.Dim));
            else
            {
                for (int k = 0; k < 3; k++)
                {
                    var won = sureOnes.Where(w => w.k == k).ToList();
                    if (won.Count == 0) continue;
                    float meanLead = won.Where(w => !float.IsInfinity(w.lead)).Select(w => w.lead).DefaultIfEmpty(1f).Average();
                    string where = string.Join(", ", won.Select(w => $"{w.bin}–{w.bin + 100}"));
                    bool dominant = won.Count == sureOnes.Count && sureOnes.Count >= 3 && meanLead >= 1.5f;
                    bool strong = won.Count * 2 > sureOnes.Count && meanLead >= 2f;
                    var tone = dominant || strong ? Tone.Bad : Tone.Plain;
                    string verdict = dominant ? " — СХОЖЕ НА ПЕРЕВАГУ: найкращий скрізь і з великим відривом" : strong ? " — можливо, задужий: найкращий на більшості дистанцій у 2+ рази" : "";
                    s.lines.Add(new Cell($"{Ammo[k]} — найкращий снаряд на {where} м (у середньому в {Num(meanLead, "F1")} раза){verdict}", tone));
                }
                for (int k = 0; k < 3; k++)
                    if (all.Any(v => v.ammo == k) && !sureOnes.Any(w => w.k == k))
                        s.lines.Add(new Cell($"{Ammo[k]} — ніде не найкращий снаряд (за людьми й корпусом) — це нормально, якщо в нього інша робота " +
                                             $"(щогли: {Num(PerMinute(all.Where(v => v.ammo == k).ToList(), v => v.masts), "F2")}/хв).", Tone.Dim));
            }

            // Who wins with what
            var wt = new Table { title = "Твій головний снаряд у бою і чим бій закінчився", headers = new[] { "головний снаряд", "боїв", "перемог", "поразок" } };
            foreach (var g in battles.Where(b => b.volleys != null && b.volleys.Any(v => v.player))
                                     .GroupBy(b => b.volleys.Where(v => v.player).GroupBy(v => v.ammo).OrderByDescending(x => x.Count()).First().Key))
                wt.Add(Ammo[Mathf.Clamp(g.Key, 0, 2)], g.Count().ToString(),
                       new Cell(g.Count(b => b.outcome == "player won").ToString(), Tone.Good), new Cell(g.Count(b => b.outcome == "player lost").ToString(), Tone.Bad));
            s.tables.Add(wt);
            return s;
        }

        // ---- overview

        static Section Overview(List<BotKnowledge.BattleSummary> battles, List<BotKnowledge.VolleyRow> all)
        {
            int won = battles.Count(b => b.outcome == "player won"), lost = battles.Count(b => b.outcome == "player lost");
            var s = new Section { title = "Огляд" };
            s.lines.Add(new Cell($"Боїв: {battles.Count}. Перемог: {won}, поразок: {lost}, не закінчено: {battles.Count - won - lost}"));
            s.lines.Add(new Cell($"Твоїх залпів: {all.Count(v => v.player)}, залпів бота: {all.Count(v => !v.player)} · версія механік {BotKnowledge.MechanicsVersion}", Tone.Dim));
            var t = new Table { title = "За рівнем бота", headers = new[] { "рівень бота", "боїв", "перемог", "поразок" } };
            foreach (var g in battles.GroupBy(b => b.difficulty ?? "?").OrderBy(g => g.Key))
                t.Add(LevelUa(g.Key), g.Count().ToString(), new Cell(g.Count(b => b.outcome == "player won").ToString(), Tone.Good),
                      new Cell(g.Count(b => b.outcome == "player lost").ToString(), Tone.Bad));
            s.tables.Add(t);
            return s;
        }

        // ---- accuracy

        static Section Accuracy(List<BotKnowledge.VolleyRow> all)
        {
            var s = new Section
            {
                title = "Влучність за дистанцією",
                note = "За залп. Влуч./гармату = скільки снарядів влучило у ворога на кожну гармату, що вистрілила (картеч: кожна куля окремо). Для бота: скільки влучань чекала його модель → скільки вийшло.",
            };
            var t = new Table { headers = new[] { "дистанція", "твоїх залпів", "влуч./гармату", "люди", "HP", "залпів бота", "влуч./гармату", "люди", "HP", "бот чекав → вийшло" } };
            foreach (int d in all.Select(v => Bin(v.dist, 100f)).Distinct().OrderBy(x => x))
            {
                var y = all.Where(v => v.player && Bin(v.dist, 100f) == d).ToList();
                var a = all.Where(v => !v.player && Bin(v.dist, 100f) == d).ToList();
                var ae = a.Where(v => v.expected >= 0f).ToList();
                var row = new List<Cell> { $"{d}–{d + 100} м" };
                row.AddRange(Acc(y, Tone.You));
                row.AddRange(Acc(a, Tone.AI));
                row.Add(ae.Count > 0 ? new Cell($"{Num(ae.Sum(v => v.expected), "F0")} → {ae.Sum(v => v.aimedHits)}") : new Cell("—", Tone.Dim));
                t.Add(row.ToArray());
            }
            s.tables.Add(t);
            return s;
        }

        static Cell[] Acc(List<BotKnowledge.VolleyRow> r, Tone tone)
        {
            if (r.Count == 0) return new[] { new Cell("—", Tone.Dim), new Cell(""), new Cell(""), new Cell("") };
            int fired = r.Sum(v => v.gunsFired);
            float hpg = fired > 0 ? r.Where(v => v.gunsFired > 0).Sum(BallsHit) / (float)fired : -1f;
            return new[]
            {
                new Cell(r.Count.ToString(), tone),
                hpg >= 0f ? new Cell(Num(hpg, "F2"), Tone.Plain, Mathf.Clamp01(hpg)) : new Cell($"{Num(r.Average(v => v.hits))}/залп", Tone.Dim),
                new Cell(Num(r.Average(v => v.crew))), new Cell(Num(r.Average(v => v.hp), "F0")),
            };
        }

        // ---- each shot

        static Section EachShot(List<BotKnowledge.VolleyRow> all)
        {
            var s = new Section { title = "Кожен снаряд за дистанцією", note = "За залп: убиті люди, HP корпусу, збиті щогли, збиті гармати, пробоїни нижче води." };
            for (int k = 0; k < 3; k++)
            {
                var kv = all.Where(v => v.ammo == k).ToList();
                if (kv.Count == 0) continue;
                var t = new Table { title = Ammo[k], headers = new[] { "дистанція", "хто", "залпів", "люди", "HP", "щогли", "гармати", "нижче води" } };
                foreach (int d in kv.Select(v => Bin(v.dist, 100f)).Distinct().OrderBy(x => x))
                    foreach (bool p in new[] { true, false })
                    {
                        var r = kv.Where(v => v.player == p && Bin(v.dist, 100f) == d).ToList();
                        if (r.Count == 0) continue;
                        t.Add($"{d}–{d + 100} м", Who(p), r.Count.ToString(), Num(r.Average(v => v.crew)), Num(r.Average(v => v.hp), "F0"),
                              Num(r.Average(v => v.masts), "F2"), Num(r.Average(v => v.guns), "F2"), Num(r.Average(v => v.belowWater), "F1"));
                    }
                s.tables.Add(t);
            }
            return s;
        }

        // ---- where the balls fall

        static Section Falls(List<BotKnowledge.VolleyRow> all)
        {
            var fell = all.Where(v => v.splashes > 0).ToList();
            var s = new Section
            {
                title = "Куди падають снаряди",
                note = "Перший дотик води кожним снарядом відносно того, де тоді був ворог: уздовж лінії вогню (+ переліт, − недоліт), поперек " +
                       "(+ праворуч, − ліворуч, як дивиться навідник); розкид = наскільки широко; смуга = найближчий … найдальший сплеск залпу. " +
                       "Середнє далеко від 0 — стала помилка (дистанція, упередження); великий розкид — випадкова.",
            };
            if (fell.Count == 0) { s.lines.Add(new Cell("Ще не записано (старі бої).", Tone.Dim)); return s; }
            var t = new Table { headers = new[] { "дистанція", "хто", "залпів", "недоліт/переліт", "ліворуч/праворуч", "розкид уздовж", "розкид поперек", "смуга" } };
            foreach (int d in fell.Select(v => Bin(v.dist, 100f)).Distinct().OrderBy(x => x))
                foreach (bool p in new[] { true, false })
                {
                    var r = fell.Where(v => v.player == p && Bin(v.dist, 100f) == d).ToList();
                    if (r.Count == 0) continue;
                    t.Add($"{d}–{d + 100} м", Who(p), r.Count.ToString(), Signed(r.Average(v => v.missLong)) + " м", Signed(r.Average(v => v.missSide)) + " м",
                          Num(r.Average(v => v.spreadLong), "F0") + " м", Num(r.Average(v => v.spreadSide), "F0") + " м",
                          $"{Signed(r.Average(v => v.stripNear))} … {Signed(r.Average(v => v.stripFar))} м");
                }
            s.tables.Add(t);
            return s;
        }

        // ---- where on her

        static Section Spots(List<BotKnowledge.VolleyRow> all)
        {
            var s = new Section { title = "Куди у ворога влучають", note = "Частка всіх влучань за місцем (MECHANICS.md → M3.7) і за снарядом." };
            foreach (bool p in new[] { true, false })
            {
                var spots = SpotCounts(all.Where(v => v.player == p));
                int total = spots.Values.Sum();
                var t = new Table { title = (p ? "Твої влучання" : "Влучання бота") + $" ({total})", headers = new[] { "місце", "влучань", "частка" } };
                if (total == 0) t.Add(new Cell("ще не записано", Tone.Dim));
                foreach (var kv in spots.OrderByDescending(x => x.Value).Take(18))
                    t.Add(SpotUa(kv.Key), kv.Value.ToString(), new Cell(Pct(kv.Value, total), Tone.Plain, kv.Value / (float)total));
                s.tables.Add(t);
            }
            var bt = new Table { title = "За снарядом: висота й довжина корпусу", headers = new[] { "снаряд", "у корпус", "нижче води", "ватерлінія", "нижня палуба", "середня", "верхня", "надбудови", "ніс", "середина", "корма", "стерно", "поздовжні" } };
            for (int k = 0; k < 3; k++)
            {
                var r = all.Where(v => v.ammo == k && v.hullHits > 0).ToList();
                int h = r.Sum(v => v.hullHits);
                if (h == 0) continue;
                bt.Add(Ammo[k], h.ToString(), Pct(r.Sum(v => v.belowWater), h), Pct(r.Sum(v => v.waterline), h), Pct(r.Sum(v => v.gunDeck1), h),
                       Pct(r.Sum(v => v.gunDeck2), h), Pct(r.Sum(v => v.gunDeck3), h), Pct(r.Sum(v => v.upperWorks), h),
                       Pct(r.Sum(v => v.bow), h), Pct(r.Sum(v => v.waist), h), Pct(r.Sum(v => v.stern), h), r.Sum(v => v.rudder).ToString(),
                       Pct(r.Sum(v => v.raked), r.Sum(v => v.hits)));
            }
            if (bt.rows.Count > 0) s.tables.Add(bt);
            return s;
        }

        public static Dictionary<string, int> SpotCounts(IEnumerable<BotKnowledge.VolleyRow> rows)
        {
            var d = new Dictionary<string, int>();
            foreach (var v in rows)
            {
                if (string.IsNullOrEmpty(v.where)) continue;
                foreach (string part in v.where.Split(';'))
                {
                    string x = part.Trim();
                    int sp = x.LastIndexOf(' ');
                    if (sp <= 0 || !int.TryParse(x.Substring(sp + 1), out int n)) continue;
                    string k = x.Substring(0, sp);
                    d[k] = d.TryGetValue(k, out int c) ? c + n : n;
                }
            }
            return d;
        }

        // ---- situations

        static Section Situations(List<BotKnowledge.VolleyRow> all)
        {
            var s = new Section { title = "Які ситуації окупились", note = "За залп: до поразки ворога (%) і влучань на гармату." };
            Situation(s, "Борт ворога до нас", all, v => v.foeSideReload > 2f ? "порожній (перезаряджається)" : "заряджений");
            Situation(s, "Кут ворога до нас (від його носа)", all, v => v.aspect < 35f ? "носом (поздовжній)" : v.aspect > 145f ? "кормою (поздовжній)" : "бортом");
            Situation(s, "Наш крен", all, v => Mathf.Abs(v.heel) < 3f ? "< 3°" : Mathf.Abs(v.heel) < 6f ? "3–6°" : "> 6°");
            Situation(s, "Вітер від нашого носа", all.Where(v => v.wind > 0f).ToList(), v => v.twa < 60f ? "гостро (< 60°)" : v.twa < 120f ? "у бік" : "попутний (> 120°)");
            Situation(s, "Наше кермо", all, v => Mathf.Abs(v.helm) < 0.15f ? "прямо" : Mathf.Abs(v.helm) < 0.6f ? "легкий поворот" : "на борт");
            Situation(s, "Борт був заряджений", all, v => v.loadedFor < 2f ? "< 2 с (одразу)" : v.loadedFor < 10f ? "2–10 с" : "> 10 с");
            return s;
        }

        static void Situation(Section s, string title, List<BotKnowledge.VolleyRow> rows, Func<BotKnowledge.VolleyRow, string> key)
        {
            var t = new Table { title = title, headers = new[] { "", "хто", "залпів", "до поразки", "влуч./гармату" } };
            foreach (var g in rows.GroupBy(key).OrderBy(g => g.Key))
                foreach (bool p in new[] { true, false })
                {
                    var r = g.Where(v => v.player == p).ToList();
                    if (r.Count == 0) continue;
                    int fired = r.Sum(v => v.gunsFired);
                    t.Add(g.Key, Who(p), r.Count.ToString(), Num(r.Average(Defeat) * 100f) + "%",
                          fired > 0 ? Num(r.Where(v => v.gunsFired > 0).Sum(BallsHit) / (float)fired, "F2") : "—");
                }
            s.tables.Add(t);
        }

        // ---- moves

        static Section Moves(List<BotKnowledge.BattleSummary> battles)
        {
            var moves = BotKnowledge.Aggregate(battles).moves;
            var s = new Section
            {
                title = "Маневри",
                note = $"Кожен маневр оцінено обміном за наступні {BotKnowledge.MoveWindow:F0} с: втрати ворога мінус наші (люди / екіпаж + HP / корпус). " +
                       $"Добрий — понад +{BotKnowledge.GoodScore * 100f:F0}%, поганий — нижче −{BotKnowledge.GoodScore * 100f:F0}%. Від цього залежать шанси тактик бота.",
            };
            if (moves.Count == 0) { s.lines.Add(new Cell("Маневрів ще не записано.", Tone.Dim)); return s; }
            var t = new Table { headers = new[] { "маневр", "хто", "разів", "в середньому", "добрих", "поганих" } };
            foreach (var m in moves.OrderByDescending(m => m.Mean))
            {
                var tone = m.Mean > BotKnowledge.GoodScore ? Tone.Good : m.Mean < -BotKnowledge.GoodScore ? Tone.Bad : Tone.Plain;
                t.Add(MoveUa(m.move), Who(m.player), Num(m.count, "F0"), new Cell(Signed(m.Mean * 100f, "F1") + "%", tone), Pct(m.good, m.count), Pct(m.bad, m.count));
            }
            s.tables.Add(t);
            return s;
        }

        // ---- positions

        static Section Positions(List<BotKnowledge.BattleSummary> battles)
        {
            var d = BotKnowledge.Aggregate(battles);
            var s = new Section
            {
                title = "Позиції",
                note = "Як два кораблі стояли один до одного (кожні 2 с для кожного корабля, твого й бота) і чого це було варте: " +
                       $"обмін за наступні {BotKnowledge.MoveWindow:F0} с (втрати ворога мінус наші, люди / екіпаж + HP / корпус). " +
                       "Бот прямує до добрих позицій (MECHANICS.md → M6.6). Лише позиції, які траплялися 10+ разів.",
            };
            var cells = new List<int>();
            for (int c = 0; c < BotKnowledge.PositionCells && c < d.posN.Length; c++) if (d.posN[c] >= 10f) cells.Add(c);
            if (cells.Count == 0) { s.lines.Add(new Cell("Поки замало даних: зіграй кілька боїв.", Tone.Dim)); return s; }
            Table T(string title, IEnumerable<int> list)
            {
                var t = new Table { title = title, headers = new[] { "позиція", "разів", "вартість", "добрих", "поганих" } };
                foreach (int c in list)
                {
                    float mean = d.posSum[c] / d.posN[c];
                    var tone = mean > BotKnowledge.GoodScore ? Tone.Good : mean < -BotKnowledge.GoodScore ? Tone.Bad : Tone.Plain;
                    t.Add(BotKnowledge.CellNameUa(c), Num(d.posN[c], "F0"), new Cell(Signed(mean * 100f, "F1") + "%", tone),
                          Pct(d.posGood[c], d.posN[c]), Pct(d.posBad[c], d.posN[c]));
                }
                return t;
            }
            s.tables.Add(T("Найкращі", cells.OrderByDescending(c => d.posSum[c] / d.posN[c]).Take(15)));
            s.tables.Add(T("Найгірші", cells.OrderBy(c => d.posSum[c] / d.posN[c]).Take(15)));
            return s;
        }

        // ---- battles

        static Section Battles(List<BotKnowledge.BattleSummary> battles)
        {
            var s = new Section { title = "Бої" };
            var t = new Table { headers = new[] { "бій", "вид", "бот", "результат", "тривалість", "вітер", "твоїх залпів", "влучань", "залпів бота", "влучань" } };
            foreach (var b in battles.OrderByDescending(b => b.id))
            {
                var vs = b.volleys ?? new List<BotKnowledge.VolleyRow>();
                var oc = b.outcome == "player won" ? Tone.Good : b.outcome == "player lost" ? Tone.Bad : Tone.Dim;
                t.Add(new Cell(b.id + (b.converter > 0 ? " (із запису)" : "")), ModeUa(b.mode), LevelUa(b.difficulty), new Cell(OutcomeUa(b.outcome), oc),
                      Num(b.duration / 60f) + " хв", Num(b.windSpeed) + " м/с",
                      new Cell(vs.Count(v => v.player).ToString(), Tone.You), vs.Where(v => v.player).Sum(v => v.hits).ToString(),
                      new Cell(vs.Count(v => !v.player).ToString(), Tone.AI), vs.Where(v => !v.player).Sum(v => v.hits).ToString());
            }
            s.tables.Add(t);
            return s;
        }
    }
}
