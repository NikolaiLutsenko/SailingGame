using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SailingGame.AI
{
    /// <summary>
    /// What the AI knows from every battle played by anyone on the project, not only this session.
    ///
    /// Each battle leaves a short summary (BattleRecorder: Logs/battles/*.summary.json — next to the .exe, or the
    /// project's Logs in the editor). The editor gathers them into the project's BattleData folder (kept in git, so
    /// everyone's battles meet there) and folds them into one matrix, BattleData/BotKnowledge.json (made again, not kept
    /// in git): on every build (copied next to the .exe), when a test scene is created, when Play is pressed.
    ///
    /// The matrix (each cell a sum, so new battles just add):
    /// - accuracy: per difficulty, shot and 50 m of distance — balls the AI's model expected to hit and balls that did;
    /// - per hit: per shot and distance — hits, men killed, hull HP, guns dismounted (any ship's broadsides);
    /// - the player's broadsides: per shot, distance and angle off her bow (30° steps) — how many, hits, men, HP.
    /// Battles played under older mechanics (MechanicsVersion, raised whenever the balance changes, MECHANICS.md) count
    /// a quarter.
    /// </summary>
    public static class BotKnowledge
    {
        /// <summary>Raise by one whenever damage, ammo, accuracy or other balance numbers change (MECHANICS.md).</summary>
        public const int MechanicsVersion = 1;

        public const float Bin = 50f;
        public const int Bins = 14;
        public const int Aspects = 6;
        public const int Kinds = 3;
        public const int Levels = 3;
        public const string FileName = "BotKnowledge.json";

        [Serializable]
        public class VolleyRow
        {
            public bool player;
            public string difficulty;   // the AI's level in this battle
            public int ammo;
            public float dist, aspect, speed, foeSpeed, foeSideReload, loadedFor;
            public float expected = -1f;   // the AI's model (its own broadsides only)
            public int hits, aimedHits, deck, crew, guns, masts;
            public float hp;
        }

        /// <summary>
        /// A move and how it turned out: the exchange over the next MoveWindow seconds — what she lost (men over her crew
        /// plus HP over her hull) minus what we lost, in shares. + = good for whoever made it.
        /// </summary>
        [Serializable]
        public class MoveRow
        {
            public bool player;
            public string move;     // e.g. "sail in", "hard over", "repairs", "load Grape", "volley Round", "AI: close in"
            public float dist, score;
        }

        [Serializable]
        public class BattleSummary
        {
            public int version;
            public string id, mode, difficulty, outcome;
            public float windSpeed, duration;
            public List<VolleyRow> volleys = new List<VolleyRow>();
            public List<MoveRow> moves = new List<MoveRow>();
        }

        /// <summary>One move, everyone's (player or AI) and every battle's: how often, how it went on average, how many went well / badly.</summary>
        [Serializable]
        public class MoveStat
        {
            public string move;
            public bool player;
            public float count, sum, sumSq, good, bad;
            public float Mean => count > 0f ? sum / count : 0f;
        }

        public const float MoveWindow = 20f;
        /// <summary>A move's score above this is "good", below minus this "bad" (shares of her men + hull over 20 s).</summary>
        public const float GoodScore = 0.02f;

        [Serializable]
        public class Data
        {
            public int version, battles, volleys;
            public float[] accExpected = new float[Levels * Kinds * Bins];
            public float[] accGot = new float[Levels * Kinds * Bins];
            public float[] hitSum = new float[Kinds * Bins * 4];                  // hits, crew, hp, guns
            public float[] playerSum = new float[Kinds * Bins * Aspects * 4];     // count, hits, crew, hp
            public List<MoveStat> moves = new List<MoveStat>();

            public MoveStat Move(string move, bool player)
            {
                foreach (var m in moves) if (m.move == move && m.player == player) return m;
                return null;
            }
        }

        static Data loaded;
        static bool tried;

        /// <summary>The matrix (null if there is none yet).</summary>
        public static Data Current
        {
            get
            {
                if (!tried)
                {
                    tried = true;
                    loaded = Load();
                }
                return loaded;
            }
        }

        public static int LevelIndex(string level) => level == "Easy" ? 0 : level == "Hard" ? 2 : 1;
        public static int BinOf(float dist) => Mathf.Clamp(Mathf.FloorToInt(dist / Bin), 0, Bins - 1);
        public static int AspectOf(float aspect) => Mathf.Clamp(Mathf.FloorToInt(aspect / 30f), 0, Aspects - 1);

        /// <summary>Where the matrix is read from: the project's BattleData in the editor, next to the .exe in a build.</summary>
        public static string KnowledgePath =>
            Application.isEditor
                ? Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "BattleData", FileName)
                : Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", FileName);

        static Data Load()
        {
            try
            {
                string path = KnowledgePath;
                if (!File.Exists(path)) { Debug.Log($"[Knowledge] none yet ({path})"); return null; }
                var d = JsonUtility.FromJson<Data>(File.ReadAllText(path));
                if (d != null) Debug.Log($"[Knowledge] loaded: {d.battles} battles, {d.volleys} broadsides (mechanics v{d.version})");
                return d;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Knowledge] cannot read: {e.Message}");
                return null;
            }
        }

        /// <summary>Folds battle summaries into a matrix (older mechanics count a quarter).</summary>
        public static Data Aggregate(IEnumerable<BattleSummary> battles)
        {
            var d = new Data { version = MechanicsVersion };
            foreach (var b in battles)
            {
                if (b == null || b.volleys == null) continue;
                float w = b.version == MechanicsVersion ? 1f : 0.25f;
                d.battles++;
                if (b.moves != null)
                    foreach (var m in b.moves)
                    {
                        if (m == null || string.IsNullOrEmpty(m.move)) continue;
                        var st = d.Move(m.move, m.player);
                        if (st == null) d.moves.Add(st = new MoveStat { move = m.move, player = m.player });
                        st.count += w;
                        st.sum += m.score * w;
                        st.sumSq += m.score * m.score * w;
                        if (m.score > GoodScore) st.good += w;
                        else if (m.score < -GoodScore) st.bad += w;
                    }
                foreach (var v in b.volleys)
                {
                    if (v == null || v.ammo < 0 || v.ammo >= Kinds) continue;
                    d.volleys++;
                    int bin = BinOf(v.dist);
                    if (!v.player && v.expected >= 0f)
                    {
                        int i = (LevelIndex(v.difficulty) * Kinds + v.ammo) * Bins + bin;
                        d.accExpected[i] += v.expected * w;
                        d.accGot[i] += v.aimedHits * w;
                    }
                    int h = (v.ammo * Bins + bin) * 4;
                    d.hitSum[h] += v.hits * w;
                    d.hitSum[h + 1] += v.crew * w;
                    d.hitSum[h + 2] += v.hp * w;
                    d.hitSum[h + 3] += v.guns * w;
                    if (v.player)
                    {
                        int p = ((v.ammo * Bins + bin) * Aspects + AspectOf(v.aspect)) * 4;
                        d.playerSum[p] += w;
                        d.playerSum[p + 1] += v.hits * w;
                        d.playerSum[p + 2] += v.crew * w;
                        d.playerSum[p + 3] += v.hp * w;
                    }
                }
            }
            return d;
        }
    }
}
