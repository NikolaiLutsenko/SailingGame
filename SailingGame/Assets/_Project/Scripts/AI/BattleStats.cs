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

        public static readonly string[] Ammo = { "Round", "Chain", "Grape" };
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
        static Cell Who(bool player) => new Cell(player ? "you" : "AI", player ? Tone.You : Tone.AI);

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
                title = "Shot balance",
                note = "Is any shot too strong? Every broadside of anyone. Per minute = what a broadside did x 60 / its reload (Round 10 s, " +
                       "Chain 15 s, Grape 7 s at full crew). Toward defeat = men over 88% of the enemy crew + HP over 99% of the enemy hull. " +
                       "Masts and holes below the water count apart (they slow and sink the ship).",
            };
            var t = new Table
            {
                title = "Each shot, all distances",
                headers = new[] { "shot", "broadsides", "used", "distance", "hits/gun", "men", "HP", "masts", "below water", "defeat/broadside", "defeat/min", "masts/min" },
            };
            float maxMin = 0f;
            for (int k = 0; k < 3; k++) maxMin = Mathf.Max(maxMin, PerMinute(all.Where(v => v.ammo == k).ToList(), Defeat));
            for (int k = 0; k < 3; k++)
            {
                var r = all.Where(v => v.ammo == k).ToList();
                if (r.Count == 0) { t.Add(Ammo[k], new Cell("—", Tone.Dim)); continue; }
                int fired = r.Sum(v => v.gunsFired);
                float dm = PerMinute(r, Defeat);
                t.Add(Ammo[k], r.Count.ToString(), Pct(r.Count, all.Count), Num(r.Average(v => v.dist), "F0") + " m",
                      fired > 0 ? Num(r.Where(v => v.gunsFired > 0).Sum(v => v.hits) / (float)fired, "F2") : "—",
                      Num(r.Average(v => v.crew)), Num(r.Average(v => v.hp), "F0"), Num(r.Average(v => v.masts), "F2"),
                      Num(r.Average(v => v.belowWater), "F1"), Num(r.Average(Defeat) * 100f) + "%",
                      new Cell(Num(dm * 100f) + "%", Tone.Plain, maxMin > 0f ? dm / maxMin : -1f), Num(PerMinute(r, v => v.masts), "F2"));
            }
            s.tables.Add(t);

            // The best at each distance
            var bt = new Table
            {
                title = "Toward enemy defeat per minute, by distance (n = broadsides; best in green)",
                headers = new[] { "distance", "Round", "Chain", "Grape", "best", "lead" },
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
                row[0] = $"{d}–{d + 100} m";
                for (int k = 0; k < 3; k++)
                    row[k + 1] = vals[k] < 0f ? new Cell("—", Tone.Dim)
                        : new Cell($"{Num(vals[k] * 100f)}% ({n[k]})", k == best ? Tone.Good : n[k] < 8 ? Tone.Dim : Tone.Plain);
                bool sure = best >= 0 && n[best] >= 8 && (second < 0 || n[second] >= 8);
                float lead = best >= 0 && second >= 0 && vals[second] > 0f ? vals[best] / vals[second] : float.PositiveInfinity;
                row[4] = best >= 0 ? new Cell(Ammo[best], sure ? Tone.Good : Tone.Dim) : new Cell("—", Tone.Dim);
                row[5] = second >= 0 ? new Cell($"x{(float.IsInfinity(lead) ? "∞" : Num(lead, "F1"))}", sure ? Tone.Plain : Tone.Dim) : new Cell("alone", Tone.Dim);
                bt.Add(row);
                if (best >= 0 && second >= 0) winners.Add((d, best, lead, sure));
            }
            s.tables.Add(bt);

            // Verdict
            var sureOnes = winners.Where(w => w.sure).ToList();
            if (sureOnes.Count == 0)
                s.lines.Add(new Cell("Too few broadsides to judge yet: each shot needs 8+ at a distance to compare there.", Tone.Dim));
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
                    string verdict = dominant ? " — LOOKS DOMINANT: best everywhere, by far" : strong ? " — maybe too strong: best at most distances by x2+" : "";
                    s.lines.Add(new Cell($"{Ammo[k]} is best at {where} m (by x{Num(meanLead, "F1")} on average){verdict}", tone));
                }
                for (int k = 0; k < 3; k++)
                    if (all.Any(v => v.ammo == k) && !sureOnes.Any(w => w.k == k))
                        s.lines.Add(new Cell($"{Ammo[k]} is the best nowhere (by men and hull) — fine if it has another job " +
                                             $"(Chain: masts {Num(PerMinute(all.Where(v => v.ammo == k).ToList(), v => v.masts), "F2")}/min).", Tone.Dim));
            }

            // Who wins with what
            var wt = new Table { title = "Your main shot in a battle and how it went", headers = new[] { "main shot", "battles", "won", "lost" } };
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
            var s = new Section { title = "Overview" };
            s.lines.Add(new Cell($"{battles.Count} battles: you won {won}, lost {lost}, {battles.Count - won - lost} unfinished"));
            s.lines.Add(new Cell($"{all.Count(v => v.player)} broadsides of yours, {all.Count(v => !v.player)} of the AI · mechanics v{BotKnowledge.MechanicsVersion}", Tone.Dim));
            var t = new Table { title = "By the AI's level", headers = new[] { "AI level", "battles", "you won", "you lost" } };
            foreach (var g in battles.GroupBy(b => b.difficulty ?? "?").OrderBy(g => g.Key))
                t.Add(g.Key, g.Count().ToString(), new Cell(g.Count(b => b.outcome == "player won").ToString(), Tone.Good),
                      new Cell(g.Count(b => b.outcome == "player lost").ToString(), Tone.Bad));
            s.tables.Add(t);
            return s;
        }

        // ---- accuracy

        static Section Accuracy(List<BotKnowledge.VolleyRow> all)
        {
            var s = new Section
            {
                title = "Accuracy by distance",
                note = "Per broadside. Hits/gun = balls that struck the enemy per gun fired (grape: each pellet counts). For the AI: what its model expected → what it got.",
            };
            var t = new Table { headers = new[] { "distance", "yours", "hits/gun", "men", "HP", "AI's", "hits/gun", "men", "HP", "AI expected → got" } };
            foreach (int d in all.Select(v => Bin(v.dist, 100f)).Distinct().OrderBy(x => x))
            {
                var y = all.Where(v => v.player && Bin(v.dist, 100f) == d).ToList();
                var a = all.Where(v => !v.player && Bin(v.dist, 100f) == d).ToList();
                var ae = a.Where(v => v.expected >= 0f).ToList();
                var row = new List<Cell> { $"{d}–{d + 100} m" };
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
            float hpg = fired > 0 ? r.Where(v => v.gunsFired > 0).Sum(v => v.hits) / (float)fired : -1f;
            return new[]
            {
                new Cell(r.Count.ToString(), tone),
                hpg >= 0f ? new Cell(Num(hpg, "F2"), Tone.Plain, Mathf.Clamp01(hpg)) : new Cell($"{Num(r.Average(v => v.hits))}/brd", Tone.Dim),
                new Cell(Num(r.Average(v => v.crew))), new Cell(Num(r.Average(v => v.hp), "F0")),
            };
        }

        // ---- each shot

        static Section EachShot(List<BotKnowledge.VolleyRow> all)
        {
            var s = new Section { title = "Each shot by distance", note = "Per broadside: men killed, hull HP, masts brought down, guns dismounted, holes below the water." };
            for (int k = 0; k < 3; k++)
            {
                var kv = all.Where(v => v.ammo == k).ToList();
                if (kv.Count == 0) continue;
                var t = new Table { title = Ammo[k], headers = new[] { "distance", "who", "n", "men", "HP", "masts", "guns", "below water" } };
                foreach (int d in kv.Select(v => Bin(v.dist, 100f)).Distinct().OrderBy(x => x))
                    foreach (bool p in new[] { true, false })
                    {
                        var r = kv.Where(v => v.player == p && Bin(v.dist, 100f) == d).ToList();
                        if (r.Count == 0) continue;
                        t.Add($"{d}–{d + 100} m", Who(p), r.Count.ToString(), Num(r.Average(v => v.crew)), Num(r.Average(v => v.hp), "F0"),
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
                title = "Where the balls fall",
                note = "First touch of the water of each ball, from where the enemy was then: along the line of fire (+ over, − short), across it " +
                       "(+ right, − left as the gunner looks); spread = how wide; strip = nearest … farthest splash of the whole run. " +
                       "A mean far from 0 is a steady mistake (range, lead); a big spread a wild one.",
            };
            if (fell.Count == 0) { s.lines.Add(new Cell("Not recorded yet (older battles).", Tone.Dim)); return s; }
            var t = new Table { headers = new[] { "distance", "who", "n", "short/over", "left/right", "spread along", "spread across", "strip" } };
            foreach (int d in fell.Select(v => Bin(v.dist, 100f)).Distinct().OrderBy(x => x))
                foreach (bool p in new[] { true, false })
                {
                    var r = fell.Where(v => v.player == p && Bin(v.dist, 100f) == d).ToList();
                    if (r.Count == 0) continue;
                    t.Add($"{d}–{d + 100} m", Who(p), r.Count.ToString(), Signed(r.Average(v => v.missLong)) + " m", Signed(r.Average(v => v.missSide)) + " m",
                          Num(r.Average(v => v.spreadLong), "F0") + " m", Num(r.Average(v => v.spreadSide), "F0") + " m",
                          $"{Signed(r.Average(v => v.stripNear))} … {Signed(r.Average(v => v.stripFar))} m");
                }
            s.tables.Add(t);
            return s;
        }

        // ---- where on her

        static Section Spots(List<BotKnowledge.VolleyRow> all)
        {
            var s = new Section { title = "Where on the enemy the balls strike", note = "Share of all hits by spot (MECHANICS.md → M3.7), and by shot." };
            foreach (bool p in new[] { true, false })
            {
                var spots = SpotCounts(all.Where(v => v.player == p));
                int total = spots.Values.Sum();
                var t = new Table { title = (p ? "Your hits" : "The AI's hits") + $" ({total})", headers = new[] { "spot", "hits", "share" } };
                if (total == 0) t.Add(new Cell("not recorded yet", Tone.Dim));
                foreach (var kv in spots.OrderByDescending(x => x.Value).Take(18))
                    t.Add(kv.Key, kv.Value.ToString(), new Cell(Pct(kv.Value, total), Tone.Plain, kv.Value / (float)total));
                s.tables.Add(t);
            }
            var bt = new Table { title = "By shot: hull height and length", headers = new[] { "shot", "hull hits", "below water", "waterline", "lower deck", "middle", "upper", "upper works", "bow", "waist", "stern", "rudder", "raked" } };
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
            var s = new Section { title = "Which situations paid", note = "Per broadside: toward enemy defeat (%), and hits per gun." };
            Situation(s, "Enemy side toward us", all, v => v.foeSideReload > 2f ? "empty (reloading)" : "loaded");
            Situation(s, "Enemy angle to us (off its bow)", all, v => v.aspect < 35f ? "bow on (raking)" : v.aspect > 145f ? "stern on (raking)" : "broadside on");
            Situation(s, "Our heel", all, v => Mathf.Abs(v.heel) < 3f ? "< 3°" : Mathf.Abs(v.heel) < 6f ? "3–6°" : "> 6°");
            Situation(s, "Wind off our bow", all.Where(v => v.wind > 0f).ToList(), v => v.twa < 60f ? "close (< 60°)" : v.twa < 120f ? "abeam" : "running (> 120°)");
            Situation(s, "Our helm", all, v => Mathf.Abs(v.helm) < 0.15f ? "straight" : Mathf.Abs(v.helm) < 0.6f ? "small turn" : "hard over");
            Situation(s, "Side loaded for", all, v => v.loadedFor < 2f ? "< 2 s (at once)" : v.loadedFor < 10f ? "2–10 s" : "> 10 s");
            return s;
        }

        static void Situation(Section s, string title, List<BotKnowledge.VolleyRow> rows, Func<BotKnowledge.VolleyRow, string> key)
        {
            var t = new Table { title = title, headers = new[] { "", "who", "n", "defeat", "hits/gun" } };
            foreach (var g in rows.GroupBy(key).OrderBy(g => g.Key))
                foreach (bool p in new[] { true, false })
                {
                    var r = g.Where(v => v.player == p).ToList();
                    if (r.Count == 0) continue;
                    int fired = r.Sum(v => v.gunsFired);
                    t.Add(g.Key, Who(p), r.Count.ToString(), Num(r.Average(Defeat) * 100f) + "%",
                          fired > 0 ? Num(r.Where(v => v.gunsFired > 0).Sum(v => v.hits) / (float)fired, "F2") : "—");
                }
            s.tables.Add(t);
        }

        // ---- moves

        static Section Moves(List<BotKnowledge.BattleSummary> battles)
        {
            var moves = BotKnowledge.Aggregate(battles).moves;
            var s = new Section
            {
                title = "Moves",
                note = $"Each move scored by the exchange over the next {BotKnowledge.MoveWindow:F0} s: enemy losses minus ours (men over the crew + HP over the hull). " +
                       $"Good above +{BotKnowledge.GoodScore * 100f:F0}%, bad below −{BotKnowledge.GoodScore * 100f:F0}%. The AI's tactic chances follow these.",
            };
            if (moves.Count == 0) { s.lines.Add(new Cell("No moves recorded yet.", Tone.Dim)); return s; }
            var t = new Table { headers = new[] { "move", "who", "n", "mean", "good", "bad" } };
            foreach (var m in moves.OrderByDescending(m => m.Mean))
            {
                var tone = m.Mean > BotKnowledge.GoodScore ? Tone.Good : m.Mean < -BotKnowledge.GoodScore ? Tone.Bad : Tone.Plain;
                t.Add(m.move, Who(m.player), Num(m.count, "F0"), new Cell(Signed(m.Mean * 100f, "F1") + "%", tone), Pct(m.good, m.count), Pct(m.bad, m.count));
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
                title = "Positions",
                note = "Where two ships stood to each other (taken every 2 s for every ship, yours and the AI's) and what it was worth: " +
                       $"the exchange over the next {BotKnowledge.MoveWindow:F0} s (enemy losses minus ours, men over the crew + HP over the hull). " +
                       "The AI steers toward the good ones (MECHANICS.md → M6.6). Only positions seen 10+ times.",
            };
            var cells = new List<int>();
            for (int c = 0; c < BotKnowledge.PositionCells && c < d.posN.Length; c++) if (d.posN[c] >= 10f) cells.Add(c);
            if (cells.Count == 0) { s.lines.Add(new Cell("Not enough yet: play a few battles.", Tone.Dim)); return s; }
            Table T(string title, IEnumerable<int> list)
            {
                var t = new Table { title = title, headers = new[] { "position", "seen", "worth", "good", "bad" } };
                foreach (int c in list)
                {
                    float mean = d.posSum[c] / d.posN[c];
                    var tone = mean > BotKnowledge.GoodScore ? Tone.Good : mean < -BotKnowledge.GoodScore ? Tone.Bad : Tone.Plain;
                    t.Add(BotKnowledge.CellName(c), Num(d.posN[c], "F0"), new Cell(Signed(mean * 100f, "F1") + "%", tone),
                          Pct(d.posGood[c], d.posN[c]), Pct(d.posBad[c], d.posN[c]));
                }
                return t;
            }
            s.tables.Add(T("Best", cells.OrderByDescending(c => d.posSum[c] / d.posN[c]).Take(15)));
            s.tables.Add(T("Worst", cells.OrderBy(c => d.posSum[c] / d.posN[c]).Take(15)));
            return s;
        }

        // ---- battles

        static Section Battles(List<BotKnowledge.BattleSummary> battles)
        {
            var s = new Section { title = "Battles" };
            var t = new Table { headers = new[] { "battle", "mode", "AI", "outcome", "length", "wind", "yours", "hits", "AI's", "hits" } };
            foreach (var b in battles.OrderByDescending(b => b.id))
            {
                var vs = b.volleys ?? new List<BotKnowledge.VolleyRow>();
                var oc = b.outcome == "player won" ? Tone.Good : b.outcome == "player lost" ? Tone.Bad : Tone.Dim;
                t.Add(new Cell(b.id + (b.converter > 0 ? " (from record)" : "")), b.mode ?? "", b.difficulty ?? "", new Cell(b.outcome ?? "", oc),
                      Num(b.duration / 60f) + " min", Num(b.windSpeed) + " m/s",
                      new Cell(vs.Count(v => v.player).ToString(), Tone.You), vs.Where(v => v.player).Sum(v => v.hits).ToString(),
                      new Cell(vs.Count(v => !v.player).ToString(), Tone.AI), vs.Where(v => !v.player).Sum(v => v.hits).ToString());
            }
            s.tables.Add(t);
            return s;
        }
    }
}
