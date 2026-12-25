using System.Collections.Generic;
using System.IO;
using SailingGame.AI;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Gathers every battle's summary into the project's BattleData/battles (kept in git: everyone's battles meet there)
    /// and folds them into BattleData/BotKnowledge.json, the AI's knowledge (BotKnowledge). Summaries come from the
    /// editor's Logs/battles and from every build's Builds/*/Logs/battles. Runs by itself on every build (the matrix is
    /// copied next to the .exe), when a test scene is created, and when Play is pressed; or SailingGame → Rebuild Bot Knowledge.
    /// </summary>
    [InitializeOnLoad]
    public class BotKnowledgeBuilder : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        public int callbackOrder => 0;

        static BotKnowledgeBuilder()
        {
            EditorApplication.playModeStateChanged += s =>
            {
                // At Play (the AI starts from it) and after it (the battle just played counts at once)
                if (s == PlayModeStateChange.ExitingEditMode || s == PlayModeStateChange.EnteredEditMode) Rebuild(false);
            };
        }

        static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);
        static string DataDir => Path.Combine(ProjectRoot, "BattleData");
        static string BattlesDir => Path.Combine(DataDir, "battles");
        /// <summary>Raise when FromRecord learns to read more: summaries made from records are made again.</summary>
        const int ConverterVersion = 3;

        static string RecordsDir => Path.Combine(DataDir, "records");
        static string KnowledgeFile => Path.Combine(DataDir, BotKnowledge.FileName);

        [MenuItem("SailingGame/Rebuild Bot Knowledge")]
        public static void RebuildMenu() => Rebuild(true);

        /// <summary>Copies new summaries into BattleData/battles, then folds them all into BotKnowledge.json.</summary>
        public static void Rebuild(bool verbose)
        {
            try
            {
                Directory.CreateDirectory(BattlesDir);
                int copied = 0, records = 0;
                foreach (string src in Sources())
                {
                    if (!Directory.Exists(src)) continue;
                    foreach (string f in Directory.GetFiles(src, "*.summary.json"))
                    {
                        string dst = Path.Combine(BattlesDir, Path.GetFileName(f));
                        if (File.Exists(dst) && File.GetLastWriteTimeUtc(dst) >= File.GetLastWriteTimeUtc(f)) continue;
                        File.Copy(f, dst, true);
                        copied++;
                        // Written before positions were kept: take them from its full record
                        string record = f.Substring(0, f.Length - ".summary.json".Length) + ".jsonl";
                        var sum = JsonUtility.FromJson<BotKnowledge.BattleSummary>(File.ReadAllText(dst));
                        if (sum != null && (sum.positions == null || sum.positions.Count == 0) && File.Exists(record))
                        {
                            var fromRecord = FromRecord(record);
                            if (fromRecord != null && fromRecord.positions.Count > 0)
                            {
                                sum.positions = fromRecord.positions;
                                File.WriteAllText(dst, JsonUtility.ToJson(sum));
                            }
                        }
                    }
                    // Every full record, compressed (~15% of its size), into BattleData/records: the whole picture of the
                    // battle (both ships every second, every order, every broadside and what it did, the AI's every thought)
                    foreach (string f in Directory.GetFiles(src, "*.jsonl"))
                    {
                        string gz = Path.Combine(RecordsDir, Path.GetFileName(f) + ".gz");
                        if (File.Exists(gz) && File.GetLastWriteTimeUtc(gz) >= File.GetLastWriteTimeUtc(f)) continue;
                        Directory.CreateDirectory(RecordsDir);
                        using (var input = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (var output = File.Create(gz))
                        using (var zip = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionLevel.Optimal))
                            input.CopyTo(zip);
                        records++;
                    }
                    // Full records with no summary (written before summaries existed, or cut off): made from the record
                    foreach (string f in Directory.GetFiles(src, "*.jsonl"))
                    {
                        string name = Path.GetFileNameWithoutExtension(f) + ".summary.json";
                        if (File.Exists(Path.Combine(src, name))) continue;
                        string dst = Path.Combine(BattlesDir, name);
                        if (File.Exists(dst) && File.GetLastWriteTimeUtc(dst) >= File.GetLastWriteTimeUtc(f) &&
                            BotKnowledge.JsonNum(File.ReadAllText(dst), "converter", 0f) >= ConverterVersion) continue;
                        var b = FromRecord(f);
                        if (b == null || b.volleys.Count == 0) continue;
                        File.WriteAllText(dst, JsonUtility.ToJson(b));
                        copied++;
                    }
                }

                var d = BotKnowledge.Aggregate(LoadSummaries());
                File.WriteAllText(KnowledgeFile, JsonUtility.ToJson(d));
                string msg = $"[Knowledge] {d.battles} battles, {d.volleys} broadsides, {d.moves.Count} kinds of move ({copied} new, {records} records saved) → {KnowledgeFile}";
                if (verbose || copied > 0 || records > 0) Debug.Log(msg);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[Knowledge] cannot rebuild: {e.Message}");
            }
        }

        /// <summary>
        /// A battle summary from a full record (Logs/battles/*.jsonl): each "fire" and its "result" make a broadside row,
        /// each "move" a scored move. The AI's expected hits are only in records that have them ("expected" in the
        /// result); hits that count for its accuracy = hits minus deck sweeps (old records don't tell the exits apart).
        /// </summary>
        static BotKnowledge.BattleSummary FromRecord(string path)
        {
            try
            {
                var b = new BotKnowledge.BattleSummary
                {
                    converter = ConverterVersion,
                    version = BotKnowledge.MechanicsVersion, id = Path.GetFileNameWithoutExtension(path), outcome = "unfinished",
                };
                var fired = new Dictionary<int, BotKnowledge.VolleyRow>();
                var states = new Dictionary<string, List<string>>();
                float last = 0f;
                foreach (string line in File.ReadLines(path))
                {
                    string e = Str(line, "e");
                    if (e == null) continue;
                    last = Mathf.Max(last, Num(line, "t", 0f));
                    switch (e)
                    {
                        case "begin":
                            b.mode = Str(line, "mode");
                            b.difficulty = Str(line, "difficulty");
                            b.windSpeed = Num(line, "windSpeed", 0f);
                            b.windFrom = Num(line, "windFrom", 0f);
                            b.seed = (int)Num(line, "seed", 0f);
                            b.biome = Str(line, "biome");
                            b.timeOfDay = Str(line, "timeOfDay");
                            b.weather = Str(line, "weather");
                            b.cloudiness = Str(line, "cloudiness");
                            b.rain = Str(line, "rain");
                            b.tune = Str(line, "tune");
                            break;
                        case "tune":   // the combat knobs moved in the battle (F11, #117)
                            b.tune = Str(line, "tune");
                            break;
                        case "speed":   // the game's clock made faster or slower (#332)
                            b.topSpeed = Mathf.Max(1f, b.topSpeed, Num(line, "timeSpeed", 1f));
                            break;
                        case "weather":   // changed by hand in the battle (overlay F11)
                            b.weatherEdited = true;
                            break;
                        case "fire":
                        {
                            int id = (int)Num(line, "volley", 0f);
                            if (id == 0) break;
                            fired[id] = new BotKnowledge.VolleyRow
                            {
                                player = Str(line, "player") == "true", difficulty = b.difficulty, ammo = Kind(Str(line, "ammo")),
                                dist = Num(line, "dist", 0f), aspect = Num(line, "aspect", 90f), speed = Num(line, "speed", 0f),
                                foeSpeed = Num(line, "foeSpeed", 0f), foeSideReload = Num(line, "foeSideReload", 0f),
                                loadedFor = Num(line, "loadedFor", 0f), gunsFired = (int)Num(line, "guns", 0f),
                            };
                            BotKnowledge.FillFromFire(fired[id], line, b.windFrom);
                            break;
                        }
                        case "result":
                        {
                            int id = (int)Num(line, "volley", 0f);
                            if (!fired.TryGetValue(id, out var v)) break;
                            fired.Remove(id);
                            v.hits = (int)Num(line, "hits", 0f);
                            v.deck = (int)Num(line, "deckSweeps", 0f);
                            v.aimedHits = Mathf.Max(0, v.hits - v.deck);
                            v.crew = (int)Num(line, "crewKilled", 0f);
                            v.hp = Num(line, "hpLost", 0f);
                            v.guns = (int)Num(line, "gunsLost", 0f);
                            v.masts = (int)Num(line, "mastsDown", 0f);
                            if (!v.player) { v.expected = Num(line, "expected", -1f); v.spread = Num(line, "spread", 0f); }
                            BotKnowledge.FillFromResult(v, line);
                            b.volleys.Add(v);
                            break;
                        }
                        case "state":
                        {
                            string ship = Str(line, "ship");
                            if (ship == null || Str(line, "foe") == null) break;
                            if (!states.TryGetValue(ship, out var l)) states[ship] = l = new List<string>();
                            l.Add(line);
                            break;
                        }
                        case "move":
                            b.moves.Add(new BotKnowledge.MoveRow
                            {
                                player = Str(line, "player") == "true", move = Str(line, "move"),
                                dist = Num(line, "dist", 0f), score = Num(line, "score", 0f),
                            });
                            break;
                        case "end":
                            b.outcome = Str(line, "outcome") ?? "ended";
                            break;
                    }
                }
                b.duration = last;
                PositionsFromStates(b, states);
                return b;
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[Knowledge] cannot read the record {Path.GetFileName(path)}: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// The positions both ships held, every 2 s, from the record's states (each ship's state carries her too), each
        /// scored by the exchange over the next 20 s (crews taken as 850, the hull as shares).
        /// </summary>
        static void PositionsFromStates(BotKnowledge.BattleSummary b, Dictionary<string, List<string>> states)
        {
            var rows = new Dictionary<int, BotKnowledge.PosRow>();
            float wf = b.windFrom * Mathf.Deg2Rad;
            var windTo = -new Vector3(Mathf.Sin(wf), 0f, Mathf.Cos(wf));
            foreach (var list in states.Values)
            {
                float next = -1f;
                int j = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    string s = list[i];
                    float t = Num(s, "t", 0f);
                    if (t < next) continue;
                    next = t + BotKnowledge.PositionInterval;
                    while (j < list.Count && Num(list[j], "t", 0f) < t + BotKnowledge.MoveWindow) j++;
                    if (j >= list.Count) break;
                    string e = list[j];
                    float h = Num(s, "heading", 0f) * Mathf.Deg2Rad, fh = Num(s, "foeHeading", 0f) * Mathf.Deg2Rad;
                    float brg = h + Num(s, "bearing", 0f) * Mathf.Deg2Rad, d = Num(s, "dist", 0f);
                    var me = new Vector3(Num(s, "x", 0f), 0f, Num(s, "z", 0f));
                    var her = me + new Vector3(Mathf.Sin(brg), 0f, Mathf.Cos(brg)) * d;
                    int cell = BotKnowledge.PositionCell(me, new Vector3(Mathf.Sin(h), 0f, Mathf.Cos(h)), her,
                                                         new Vector3(Mathf.Sin(fh), 0f, Mathf.Cos(fh)), windTo);
                    float dealt = (Num(s, "foeCrew", 0f) - Num(e, "foeCrew", 0f)) / 850f + (Num(s, "foeHull", 1f) - Num(e, "foeHull", 1f));
                    float taken = (Num(s, "crew", 0f) - Num(e, "crew", 0f)) / 850f + (Num(s, "hull", 1f) - Num(e, "hull", 1f));
                    float score = dealt - taken;
                    if (!rows.TryGetValue(cell, out var r)) rows[cell] = r = new BotKnowledge.PosRow { cell = cell };
                    r.n++;
                    r.sum += score;
                    if (score > BotKnowledge.GoodScore) r.good++;
                    else if (score < -BotKnowledge.GoodScore) r.bad++;
                }
            }
            b.positions = new List<BotKnowledge.PosRow>(rows.Values);
        }

        static int Kind(string ammo) => ammo == "Chain" ? 1 : ammo == "Grape" ? 2 : 0;

        static string Str(string line, string key) => BotKnowledge.JsonStr(line, key);
        static float Num(string line, string key, float fallback) => BotKnowledge.JsonNum(line, key, fallback);

        /// <summary>Every battle summary in BattleData/battles.</summary>
        public static List<BotKnowledge.BattleSummary> LoadSummaries()
        {
            var battles = new List<BotKnowledge.BattleSummary>();
            if (!Directory.Exists(BattlesDir)) return battles;
            foreach (string f in Directory.GetFiles(BattlesDir, "*.summary.json"))
            {
                try
                {
                    var b = JsonUtility.FromJson<BotKnowledge.BattleSummary>(File.ReadAllText(f));
                    if (b != null) battles.Add(b);
                }
                catch (System.Exception e) { Debug.LogWarning($"[Knowledge] skipped {Path.GetFileName(f)}: {e.Message}"); }
            }
            return battles;
        }

        public static string DataFolder => DataDir;

        static IEnumerable<string> Sources()
        {
            yield return Path.Combine(ProjectRoot, "Logs", "battles");
            string builds = Path.Combine(ProjectRoot, "Builds");
            if (!Directory.Exists(builds)) yield break;
            foreach (string b in Directory.GetDirectories(builds))
                yield return Path.Combine(b, "Logs", "battles");
        }

        public void OnPreprocessBuild(BuildReport report) => Rebuild(true);

        public void OnPostprocessBuild(BuildReport report)
        {
            string exe = report.summary.outputPath;
            string dir = string.IsNullOrEmpty(exe) ? null : Path.GetDirectoryName(exe);
            if (dir == null || !File.Exists(KnowledgeFile)) return;
            File.Copy(KnowledgeFile, Path.Combine(dir, BotKnowledge.FileName), true);
            // Everyone's battle summaries too: the in-game statistics (F10) show them, with the player's own
            string to = Path.Combine(dir, "BattleData", "battles");
            Directory.CreateDirectory(to);
            int n = 0;
            if (Directory.Exists(BattlesDir))
                foreach (string f in Directory.GetFiles(BattlesDir, "*.summary.json")) { File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true); n++; }
            Debug.Log($"[Knowledge] copied next to the build: the matrix and {n} battle summaries ({dir})");
        }
    }
}
