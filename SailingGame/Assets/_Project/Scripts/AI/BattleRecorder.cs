using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SailingGame.Combat;
using SailingGame.Ship;
using SailingGame.Wind;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.AI
{
    /// <summary>
    /// Writes every battle to its own file, Logs/battles/battle_<time>.jsonl (next to the .exe in a build, the project's
    /// Logs in the editor), one JSON object a line, for working out afterwards what wins: the player's moves as much as the
    /// AI's. Lines ("e" = kind):
    /// - begin: mode, difficulty, wind;
    /// - state: each ship once a second — position, heading, speed, sail, wind angle, helm, hull, crew, water, rig,
    ///   fires, crew job, each side's guns / shot / reload, and the nearest enemy: distance, where she bears, our angle off her bow;
    /// - order: a ship's order changed — helm, sail, shot, crew job (with the same picture of the enemy);
    /// - fire: a broadside — side, shot, guns, and the picture at that moment;
    /// - result: what that broadside did when its last ball was done — hits, crew, HP, guns, masts;
    /// - end: who won, after how long.
    /// Every line carries t (seconds from the start) and ship names; the player's ship has "player": true.
    /// </summary>
    public class BattleRecorder : MonoBehaviour
    {
        public static BattleRecorder Instance { get; private set; }

        [Tooltip("Seconds between state lines")]
        public float stateInterval = 1f;

        /// <summary>
        /// The arena (MECHANICS.md M20): records go into this folder instead of Logs/battles, packed as they are written
        /// (.jsonl.gz), and their summaries are marked "arena" — they stay apart from the battles with players.
        /// </summary>
        public static string ArenaDir;
        /// <summary>This battle's id (the file's stamp), or null when none is being recorded.</summary>
        public string CurrentId => summary != null ? summary.id : null;
        /// <summary>Seconds since this battle began.</summary>
        public float Elapsed => Now - started;
        /// <summary>A record is open: lines can be added.</summary>
        public bool Recording => file != null;
        /// <summary>Is this ship the player's (a human at her helm)?</summary>
        public static bool Human(ShipTeam ship) => ship != null && IsPlayer(ship);

        /// <summary>
        /// A line of another system's into the record (the arena's header, a manoeuvre): <paramref name="fields"/> is JSON
        /// without the braces, e.g. "\"ship\":\"A\",\"deg\":92.5" (may be empty).
        /// </summary>
        public void Raw(string kind, string fields)
        {
            if (file == null) return;
            Begin(kind);
            if (!string.IsNullOrEmpty(fields)) sb.Append(',').Append(fields);
            End();
        }

        class Watch
        {
            public float helm = float.NaN, sail = float.NaN;
            public int ammo = -1;
            public CrewDuty duty = CrewDuty.Normal;
            public float hardOverAt = -99f;   // the helm twitching between ¾ and full counts as one hard over (MECHANICS.md M12)
        }

        class Shot
        {
            public string ship; public bool player; public string side, ammo; public int guns; public float t; public string context;
            public Vector3 from; public ShipTeam foe;
            public int n; public float sumL, sumS, sqL, sqS;   // where the balls first fell: along / across our line of fire to her
            public int nEnd; public float endL, endS;           // where they went in (the end of their run)
            public float minL = float.MaxValue, maxL = float.MinValue, minS = float.MaxValue, maxS = float.MinValue;   // the strip
        }
        class Tally
        {
            public int hits, crew, guns, masts, hull, below, rig, sail, deck, aimed; public float hp;
            public readonly HashSet<int> aimedBalls = new HashSet<int>();   // aimed = balls that hit, each once (a raking ball hits many parts)
            public int boot, upper, bow, waist, stern, rudder, raked, exits;
            public int glances, pens, ends;   // hull, going in: glanced off, went through, in through her stern or bow
            public int[] gunDeck = new int[4];
            public readonly Dictionary<string, int> where = new Dictionary<string, int>();
        }

        // The short summary of the battle for the AI's knowledge (BotKnowledge): one row per broadside
        BotKnowledge.BattleSummary summary;
        readonly Dictionary<int, BotKnowledge.VolleyRow> rows = new Dictionary<int, BotKnowledge.VolleyRow>();
        string summaryPath;
        BotKnowledge.VolleyRow lastRow;

        /// <summary>
        /// How a ship stands at a moment, for a move's score (MECHANICS.md M12, 2026-12-11): her men and hull, and — left
        /// out before — the water in her hold and her rig. A move was judged by men and hull alone, so repairs under
        /// fire, a repair put off, a mast shot away or a ram that only holed her all scored as if nothing had happened.
        /// </summary>
        public struct Stand
        {
            public float men, hp, flood, rig;
            public static Stand Of(ShipDamage d) => new Stand { men = d.Crew, hp = d.HullHP, flood = d.Flooding, rig = d.RigHealth };
            /// <summary>What she has lost since, as a share of her way to defeat: men over her crew + HP over her hull +
            /// the water taken in (pumped out: gained back) + her rig × BotKnowledge.MoveRig.</summary>
            public float LostBy(ShipDamage d) =>
                (men - d.Crew) / Mathf.Max(d.crewMax, 1f) + (hp - d.HullHP) / Mathf.Max(d.hullHPMax, 1f) +
                BotKnowledge.MoveFlood * (Mathf.Clamp01(d.Flooding) - Mathf.Clamp01(flood)) + BotKnowledge.MoveRig * (rig - d.RigHealth);
        }

        // Moves waiting for their outcome: who, what, how both ships stood at that moment, over how long it is judged,
        // and what a second of this battle was costing him anyway (usual; NaN — too early to tell)
        class PendingMove
        {
            public ShipTeam ship, foe; public string move; public bool player; public float t, dist, window, usual; public Stand mine, hers;
            // v39 (2026-12-11): men and hull HP taken by balls of broadsides fired BEFORE the move, landing after it — not
            // the move's doing. Arena run v39_check: 75% of the hull a bot lost in the 20 s after "close in" came from her
            // broadside fired a median of 0.6 s before he decided (he decides when he sees her side has fired)
            public float mineEarlyMen, mineEarlyHp, hersEarlyMen, hersEarlyHp;
        }
        readonly Dictionary<int, float> volleyFiredAt = new Dictionary<int, float>();
        readonly List<PendingMove> moves = new List<PendingMove>();
        // How each ship stood when the battle began and when the first blood was drawn: the battle's own run, against
        // which a move's verdict is given
        readonly Dictionary<ShipTeam, Stand> stoodAtStart = new Dictionary<ShipTeam, Stand>();
        float firstBlood = -1f;

        // Positions held, every BotKnowledge.PositionInterval seconds for every ship, scored after the same 20 s
        class PendingPos { public ShipTeam ship, foe; public int cell; public float t, myMen, myHp, herMen, herHp; }
        readonly List<PendingPos> positions = new List<PendingPos>();
        readonly Dictionary<int, BotKnowledge.PosRow> posRows = new Dictionary<int, BotKnowledge.PosRow>();
        float nextPos;

        void TakePositions()
        {
            var wind = WindSystem.Instance;
            if (wind == null || summary == null) return;
            foreach (var ship in ShipTeam.All)
            {
                if (ship == null || !ship.isActiveAndEnabled || !ship.Fighting || ship.Damage == null) continue;
                var foe = Foe(ship);
                if (foe == null || foe.Damage == null) continue;
                Vector3 bow = ship.Helm != null ? ship.Helm.Bow : ship.transform.forward;
                Vector3 herBow = foe.Helm != null ? foe.Helm.Bow : foe.transform.forward;
                positions.Add(new PendingPos
                {
                    ship = ship, foe = foe, t = Time.time,
                    cell = BotKnowledge.PositionCell(ship.transform.position, bow, foe.transform.position, herBow, wind.DirectionVector),
                    myMen = ship.Damage.Crew, myHp = ship.Damage.HullHP, herMen = foe.Damage.Crew, herHp = foe.Damage.HullHP,
                });
            }
        }

        /// <summary>Damage dealt minus damage taken since, as shares of each one's crew and hull.</summary>
        internal static float Exchange(ShipTeam ship, ShipTeam foe, float myMen, float myHp, float herMen, float herHp)
        {
            var me = ship.Damage;
            var her = foe.Damage;
            float dealt = (herMen - her.Crew) / Mathf.Max(her.crewMax, 1f) + (herHp - her.HullHP) / Mathf.Max(her.hullHPMax, 1f);
            float taken = (myMen - me.Crew) / Mathf.Max(me.crewMax, 1f) + (myHp - me.HullHP) / Mathf.Max(me.hullHPMax, 1f);
            return dealt - taken;
        }

        void ScorePositions(bool all)
        {
            for (int i = positions.Count - 1; i >= 0; i--)
            {
                var p = positions[i];
                float age = Time.time - p.t;
                if (age < BotKnowledge.MoveWindow && !(all && age >= 5f)) { if (all) positions.RemoveAt(i); continue; }
                positions.RemoveAt(i);
                if (p.ship == null || p.foe == null || p.ship.Damage == null || p.foe.Damage == null) continue;
                float score = Exchange(p.ship, p.foe, p.myMen, p.myHp, p.herMen, p.herHp) * Mathf.Min(1f, BotKnowledge.MoveWindow / Mathf.Max(age, 1f));
                if (!posRows.TryGetValue(p.cell, out var r)) posRows[p.cell] = r = new BotKnowledge.PosRow { cell = p.cell };
                r.n++;
                r.sum += score;
                if (score > BotKnowledge.GoodScore) r.good++;
                else if (score < -BotKnowledge.GoodScore) r.bad++;
            }
        }

        /// <summary>
        /// A move made (by the player's orders or the AI's choices): scored after BotKnowledge.MoveWindow seconds by the
        /// exchange of damage since — her losses minus ours (men over the crew, HP over the hull). Anyone can call it.
        /// </summary>
        public static void Move(ShipTeam ship, string move, float window = 0f) => Instance?.AddMove(ship, move, null, default, default, window);

        /// <summary>
        /// A move has been scored: ship, player?, move, distance, score (+ good for whoever made it), what the same time
        /// of this battle was costing him anyway (the battle's run before the move; 0 — too early to tell), verdict.
        /// </summary>
        public static event System.Action<ShipTeam, bool, string, float, float, float, string> MoveScored;

        /// <summary>
        /// A decision of an AI captain, as a line of the record with the whole picture at that moment (2026-12-11, for
        /// learning from the arena: the log line alone had to be parsed, and a decision under his level's threshold left
        /// no trace at all). how: "roll", "probe" (the arena's coin), "veto", "gate" (under the threshold: not rolled).
        /// </summary>
        public static void Decision(ShipTeam ship, string move, string noMove, string how, bool go, float lean, float worth, float seen,
                                    float riskHP, float risk, float seenRisk, float dread, float net, float chance, float window, float mastery)
        {
            var r = Instance;
            if (r == null || r.file == null || ship == null) return;
            r.Begin("decision");
            r.Str("move", move ?? ""); r.Str("noMove", noMove ?? ""); r.Str("how", how); r.Bool("go", go);
            r.Num("lean", lean); r.Num("worth", worth); r.Num("seen", seen);
            r.Num("riskHP", riskHP); r.Num("risk", risk); r.Num("seenRisk", seenRisk); r.Num("dread", dread);
            r.Num("net", net); r.Num("chance", chance); r.Num("window", window > 0f ? window : BotKnowledge.MoveWindow);
            if (mastery >= 0f) r.Num("mastery", mastery);
            r.ShipFields(ship);
            r.Picture(ship);
            r.End();
        }

        void AddMove(ShipTeam ship, string move) => AddMove(ship, move, null, default, default);

        /// <summary>The battle's run up to now for a ship, per second: what she did to her enemy less what it cost her, since the first blood (NaN before 40 s of it).</summary>
        float UsualPerSecond(ShipTeam ship, ShipTeam foe)
        {
            float run = firstBlood >= 0f ? Time.time - firstBlood : 0f;
            if (run < 40f || !stoodAtStart.TryGetValue(ship, out var mine) || !stoodAtStart.TryGetValue(foe, out var hers)) return float.NaN;
            return (hers.LostBy(foe.Damage) - mine.LostBy(ship.Damage)) / run;
        }

        /// <summary>Every ship's stand at the start (the first time it is seen), and the moment the first blood was drawn.</summary>
        void WatchRun()
        {
            foreach (var ship in ShipTeam.All)
            {
                if (ship == null || !ship.isActiveAndEnabled || ship.Damage == null) continue;
                if (!stoodAtStart.TryGetValue(ship, out var st)) stoodAtStart[ship] = st = Stand.Of(ship.Damage);
                if (firstBlood < 0f && Mathf.Abs(st.LostBy(ship.Damage)) > 1e-4f) firstBlood = Time.time;
            }
        }

        /// <summary>
        /// A move, scored from before a collision that already happened: what the blow took from each ship is added
        /// back (the move is judged with the blow itself in it).
        /// </summary>
        void AddMove(ShipTeam ship, string move, ShipTeam other, ShipDamage.CollisionDamage mine, ShipDamage.CollisionDamage hers, float window = 0f)
        {
            if (summary == null || ship == null || ship.Damage == null) return;
            var foe = Foe(ship);
            if (foe == null || foe.Damage == null) return;
            bool back = other != null && foe == other;
            Stand my = Stand.Of(ship.Damage), her = Stand.Of(foe.Damage);
            if (back) { my.men += mine.crew; my.hp += mine.hp; her.men += hers.crew; her.hp += hers.hp; }
            moves.Add(new PendingMove
            {
                ship = ship, foe = foe, move = move, player = IsPlayer(ship), t = Time.time,
                dist = (foe.transform.position - ship.transform.position).magnitude,
                window = window > 0f ? window : BotKnowledge.MoveWindow, usual = UsualPerSecond(ship, foe), mine = my, hers = her,
            });
        }

        /// <summary>
        /// Ships ran into each other: a line in the record; the player's ram is a move of his (judged from before the
        /// blow). The AI's ram is its move already, from when it decided.
        /// </summary>
        void OnCollided(ShipCollisions.Impact i)
        {
            if (file != null)
            {
                Begin("collision");
                Str("kind", i.kind.ToString());
                Str("striker", i.striker != null ? i.striker.name : "?");
                Str("struck", i.struck != null ? i.struck.name : "?");
                Num("speed", i.speed); Num("energy", i.energy);
                Num("struckHp", i.toStruck.hp); Int("struckHoles", i.toStruck.holes); Num("struckHoleArea", i.toStruck.holeArea);
                Int("struckCrew", i.toStruck.crew); Int("struckGuns", i.toStruck.guns);
                Num("strikerHp", i.toStriker.hp); Int("strikerCrew", i.toStriker.crew); Num("strikerRig", i.toStriker.rig);
                Bool("strikerMastDown", i.toStriker.mastDown);
                End();
            }
            if (i.kind == ShipCollisions.Kind.Ram && i.striker != null && IsPlayer(i.striker))
                AddMove(i.striker, "ram", i.struck, i.toStriker, i.toStruck);
        }

        /// <summary>A ship struck the ground (M16.5): a line in the record.</summary>
        void OnHitShore(ShipCollisions.ShoreImpact i)
        {
            if (file == null) return;
            using var perf = SailingGame.Core.PerfTimer.Measure("RecordShore");
            Begin("shore");
            Str("ship", i.ship != null ? i.ship.name : "?");
            Str("bottom", i.bottom.ToString());
            Bool("rock", i.rock); Bool("ice", i.ice);
            Num("speed", i.speed); Num("energy", i.energy); Num("share", i.share);
            Num("hp", i.damage.hp); Int("holes", i.damage.holes); Num("holeArea", i.damage.holeArea); Int("crew", i.damage.crew);
            End();
        }

        /// <summary>A big ship on a shoal (M16.6): on, and off with what it cost her.</summary>
        void OnShoal(ShipCollisions.ShoalEvent e)
        {
            if (file == null) return;
            Begin(e.on ? "shoal_on" : "shoal_off");
            Str("ship", e.ship != null ? e.ship.name : "?");
            Num("speed", e.speed);
            if (e.on) Num("share", e.share);
            else { Num("hp", e.hp); Int("holes", e.holes); }
            End();
        }

        /// <summary>
        /// Moves whose time is up (20 s, or the move's own window; every one with at least 5 s when the battle ends):
        /// scored, logged, kept. The score is the exchange over that time (Stand.LostBy: men, hull, water, rig). The
        /// verdict (2026-12-11) is the score against what the same time of this battle was costing him anyway
        /// (BotKnowledge.VerdictEdge) as well as against zero (GoodScore): in a battle he is losing every move scored
        /// "bad" and in one he is winning every move "good", whatever it did. Too early to tell the battle's run (40 s
        /// from the first blood) — against zero alone.
        /// </summary>
        void ScoreMoves(bool all)
        {
            for (int i = moves.Count - 1; i >= 0; i--)
            {
                var m = moves[i];
                float age = Time.time - m.t;
                if (age < m.window && !(all && age >= 5f)) { if (all) moves.RemoveAt(i); continue; }
                moves.RemoveAt(i);
                if (m.ship == null || m.foe == null || m.ship.Damage == null || m.foe.Damage == null) continue;
                float dealt = m.hers.LostBy(m.foe.Damage), taken = m.mine.LostBy(m.ship.Damage);
                // v39: less what broadsides fired before the move did after it (the water from their holes still counts)
                dealt -= m.hersEarlyMen / Mathf.Max(m.foe.Damage.crewMax, 1f) + m.hersEarlyHp / Mathf.Max(m.foe.Damage.hullHPMax, 1f);
                taken -= m.mineEarlyMen / Mathf.Max(m.ship.Damage.crewMax, 1f) + m.mineEarlyHp / Mathf.Max(m.ship.Damage.hullHPMax, 1f);
                float score = (dealt - taken) * Mathf.Min(1f, m.window / Mathf.Max(age, 1f));
                float usual = float.IsNaN(m.usual) ? 0f : m.usual * Mathf.Min(age, m.window);
                float edge = score - usual;
                // Both: good in itself and better than the battle's run (a move in whose time nothing happened is "even",
                // however the battle goes — arena run "v34_check2": by the run alone, 81% of the moves were good or bad)
                string verdict = score > BotKnowledge.GoodScore && edge > BotKnowledge.VerdictEdge ? "good"
                               : score < -BotKnowledge.GoodScore && edge < -BotKnowledge.VerdictEdge ? "bad" : "even";
                Debug.Log($"[Moves] {m.ship.name}{(m.player ? " (player)" : "")}: {m.move} at {m.dist:F0} m → {score * 100f:+0.0;-0.0}% over {m.window:F0} s " +
                          $"({verdict}; dealt {dealt * 100f:F1}%, took {taken * 100f:F1}%; the battle's run {usual * 100f:+0.0;-0.0}%)");
                MoveScored?.Invoke(m.ship, m.player, m.move, m.dist, score, usual, verdict);
                summary?.moves.Add(new BotKnowledge.MoveRow { player = m.player, move = m.move, dist = m.dist, score = score, window = m.window, usual = usual });
                if (file != null)
                {
                    Begin("move");
                    Str("ship", m.ship.name); Bool("player", m.player); Str("move", m.move); Num("at", m.t - started);
                    Num("dist", m.dist); Num("score", score); Num("window", m.window); Num("usual", usual); Str("verdict", verdict);
                    End();
                }
            }
        }
        readonly Dictionary<ShipTeam, float> lastFired = new Dictionary<ShipTeam, float>();

        StreamWriter file;
        bool packed;
        BattleManager battle;
        float started, nextState, nextFlush;
        bool ended;
        readonly Dictionary<ShipTeam, Watch> watches = new Dictionary<ShipTeam, Watch>();
        readonly Dictionary<int, Shot> shots = new Dictionary<int, Shot>();
        readonly Dictionary<int, Dictionary<ShipDamage, Tally>> tallies = new Dictionary<int, Dictionary<ShipDamage, Tally>>();
        readonly StringBuilder sb = new StringBuilder(512);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Create()
        {
            var go = new GameObject("Battle Recorder");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<BattleRecorder>();
        }

        void OnEnable()
        {
            Application.logMessageReceived += OnLog;
            ShipCannons.VolleyFired += OnVolleyFired;
            ShipDamage.HitDone += OnHitDone;
            ShipDamage.MagazineExploded += OnMagazine;
            CannonballSystem.VolleyLanded += OnVolleyLanded;
            CannonballSystem.TouchedWater += OnTouchedWater;
            ShipCollisions.Collided += OnCollided;
            ShipCollisions.HitShore += OnHitShore;
            ShipCollisions.Shoal += OnShoal;
        }

        void OnDisable()
        {
            Application.logMessageReceived -= OnLog;
            ShipCannons.VolleyFired -= OnVolleyFired;
            ShipDamage.HitDone -= OnHitDone;
            ShipDamage.MagazineExploded -= OnMagazine;
            CannonballSystem.VolleyLanded -= OnVolleyLanded;
            CannonballSystem.TouchedWater -= OnTouchedWater;
            ShipCollisions.Collided -= OnCollided;
            ShipCollisions.HitShore -= OnHitShore;
            ShipCollisions.Shoal -= OnShoal;
            Close("quit");
        }

        /// <summary>A new battle: a new file.</summary>
        public void BeginBattle(BattleManager manager, BattleManager.BattleMode mode, string difficulty)
        {
            Close("new battle");
            battle = manager;
            started = lastSeen = Time.time;   // lastSeen too: the battle clock (M20.12) starts again from 0
            nextState = 0f;
            ended = false;
            watches.Clear();
            shots.Clear();
            tallies.Clear();
            lastFired.Clear();
            volleyFiredAt.Clear();   // the battle before's broadsides (their ids start from 1 again in the arena's seeded battles, M20.12)
            rows.Clear();
            ScoreMoves(true);
            moves.Clear();
            stoodAtStart.Clear();
            firstBlood = -1f;
            positions.Clear();
            posRows.Clear();
            nextPos = 0f;
            summary = null;
            summaryPath = null;
            if (mode == BattleManager.BattleMode.TargetPractice || mode == BattleManager.BattleMode.Voyage || ReplayRecorder.Suspended) return;   // a replay's world is not a battle (M11.11)
            try
            {
                bool arena = !string.IsNullOrEmpty(ArenaDir);
                string dir = arena ? ArenaDir : Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs", "battles");
                Directory.CreateDirectory(dir);
                string stamp = $"{System.DateTime.Now:yyyyMMdd_HHmmss}_{Random.Range(0, 0xFFFF):x4}";   // two players never clash
                string path = Path.Combine(dir, $"battle_{stamp}.jsonl" + (arena ? ".gz" : ""));
                summaryPath = Path.Combine(dir, $"battle_{stamp}.summary.json");
                var w0 = WindSystem.Instance;
                summary = new BotKnowledge.BattleSummary
                {
                    version = BotKnowledge.MechanicsVersion, id = stamp, mode = mode.ToString(), difficulty = difficulty,
                    captains = manager != null ? manager.CaptainsRecord() : "",
                    captainDetails = manager != null ? manager.CaptainDetails() : new List<string>(),
                    windSpeed = w0 != null ? w0.baseSpeed : 0f, outcome = "unfinished",
                    windFrom = w0 != null ? WindFrom(w0) : 0f,
                    topSpeed = 1f, arena = arena, tune = SailingGame.Core.CombatTune.Describe(),
                    // M20.11: the game's fixes on trial (the key's or the settings'), kept out of the AI's knowledge too
                    fixes = !arena && ShipAI.DefaultFixes != ShipAI.Fix.None ? ShipAI.FixNames(ShipAI.DefaultFixes) : "",
                };
                TakeWeather(summary);
                packed = arena;
                file = arena
                    ? new StreamWriter(new System.IO.Compression.GZipStream(File.Create(path), System.IO.Compression.CompressionLevel.Optimal), new UTF8Encoding(false))
                    : new StreamWriter(path, false, new UTF8Encoding(false));
                Debug.Log($"[Record] battle recorded to {path}");
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[Record] cannot write the battle file: {e.Message}");
                file = null;
                return;
            }
            var wind = WindSystem.Instance;
            Begin("begin");
            Str("mode", mode.ToString()); Str("difficulty", difficulty);
            if (manager != null)
            {
                Str("captains", manager.CaptainsRecord());
                Str("captainDetails", "[" + string.Join(",", manager.CaptainDetails()) + "]");
            }
            if (wind != null) { Num("windFrom", Mathf.Repeat(wind.baseDirection + 180f, 360f)); Num("windSpeed", wind.baseSpeed); }
            WeatherFields(summary);
            SunFields();
            var isl = SailingGame.World.IslandMap.Instance;
            if (isl != null && isl.Map != null) { Int("mapSeed", isl.lastSeed); Str("mapTheme", isl.Map.theme.ToString()); }
            Bool("arena", !string.IsNullOrEmpty(ArenaDir));
            if (!string.IsNullOrEmpty(summary.tune)) Str("tune", summary.tune);
            End();
            if (string.IsNullOrEmpty(ArenaDir)) ReplayRecorder.Instance?.BeginBattle(manager, summary.id, started);
        }

        /// <summary>
        /// The combat knobs were moved in the battle (F11, #117): a "tune" event with them all, and the summary is marked for
        /// good — part of the battle was fought by other numbers, even if they are back at x1 by its end.
        /// </summary>
        public void TuneEdited()
        {
            if (file == null || summary == null) return;
            string now = SailingGame.Core.CombatTune.Describe();
            summary.tune = now.Length > 0 ? now : "back to x1";
            Begin("tune");
            Str("tune", summary.tune);
            End();
        }

        /// <summary>The game's speed was changed in the battle (#332): a "speed" event, and the summary keeps the fastest.</summary>
        public void SpeedChanged(float speed)
        {
            if (file == null || summary == null || ended) return;
            summary.topSpeed = Mathf.Max(summary.topSpeed, speed);
            Begin("speed");
            Num("timeSpeed", speed);
            End();
        }

        /// <summary>
        /// The weather was changed by hand in the battle (the debug overlay, F11): a "weather" event with the new weather,
        /// and the summary is marked — such a battle stays out of the AI's knowledge (M12). The summary keeps the weather
        /// the battle began with.
        /// </summary>
        public void WeatherEdited()
        {
            if (file == null || summary == null) return;
            summary.weatherEdited = true;
            var now = new BotKnowledge.BattleSummary();
            TakeWeather(now);
            var wind = WindSystem.Instance;
            Begin("weather");
            if (wind != null) { Num("windFrom", Mathf.Repeat(wind.baseDirection + 180f, 360f)); Num("windSpeed", wind.baseSpeed); }
            WeatherFields(now);
            SunFields();
            End();
        }

        /// <summary>Where the sun stood (from 2026-12-08: the time of day places it; the overlay can move it).</summary>
        void SunFields()
        {
            var weather = SailingGame.Weather.WeatherSystem.Instance;
            if (weather == null || weather.Selection.state == null) return;
            var s = weather.Snapshot;
            Num("sunElevation", s.sunElevation); Num("sunAzimuth", s.sunAzimuth); Num("solarHour", s.solarHour);
        }

        /// <summary>The weather now (seed and the asset names) into a summary.</summary>
        static void TakeWeather(BotKnowledge.BattleSummary into)
        {
            var weather = SailingGame.Weather.WeatherSystem.Instance;
            if (weather == null || weather.Selection.state == null) return;
            var sel = weather.Selection;
            into.seed = weather.Seed;
            into.biome = sel.biome != null ? sel.biome.name : null;
            into.timeOfDay = sel.time != null ? sel.time.name : null;
            into.weather = sel.state.name;
            into.cloudiness = sel.cloudiness != null ? sel.cloudiness.name : null;
            into.rain = SailingGame.Weather.RainEffect.Instance != null ? SailingGame.Weather.RainEffect.Instance.mode.ToString() : null;
        }

        void WeatherFields(BotKnowledge.BattleSummary from)
        {
            if (string.IsNullOrEmpty(from.weather)) return;
            Int("seed", from.seed); Str("biome", from.biome ?? ""); Str("timeOfDay", from.timeOfDay ?? "");
            Str("weather", from.weather); Str("cloudiness", from.cloudiness ?? ""); Str("rain", from.rain ?? "");
        }

        internal void FinishSession()
        {
            if (file != null) Close(battle != null && battle.Outcome != 0 ? battle.OutcomeText : "restarted");
        }

        void Close(string why)
        {
            ScoreMoves(true);
            ScorePositions(true);
            WriteSummary(why);
            ReplayRecorder.Instance?.Close(why);
            if (file == null) return;
            if (!ended)
            {
                Begin("end");
                Str("outcome", why);
                End();
            }
            file.Flush();
            file.Dispose();
            file = null;
        }

        // When Play stops, OnDisable can see Time.time already reset: the last time seen in Update stands for it
        float lastSeen;
        float Now => Mathf.Max(Time.time, lastSeen);

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Record");
            lastSeen = Time.time;
            if (file == null) return;
            float t = Now - started;
            if (!ended && battle != null && battle.Outcome != 0)
            {
                ended = true;
                Begin("end");
                Str("outcome", battle.OutcomeText);
                End();
                if (summary != null) summary.outcome = battle.OutcomeText;
                ReplayRecorder.Instance?.Ended(battle.OutcomeText);
                ScoreMoves(true);
                ScorePositions(true);
                WriteSummary(null);
            }
            foreach (var ship in ShipTeam.All)
            {
                if (ship == null || !ship.isActiveAndEnabled) continue;
                WatchOrders(ship);
            }
            if (!ended)
            {
                WatchRun();
                ScoreMoves(false);
                ScorePositions(false);
                if (Time.time >= nextPos) { nextPos = Time.time + BotKnowledge.PositionInterval; TakePositions(); }
            }
            if (t >= nextState)
            {
                nextState = t + stateInterval;
                foreach (var ship in ShipTeam.All)
                {
                    if (ship == null || !ship.isActiveAndEnabled) continue;
                    Begin("state");
                    ShipFields(ship);
                    SteerFields(ship);
                    Picture(ship);
                    var c = ship.Helm != null ? ship.Helm.Cannons : null;
                    if (c != null) { Aim(ship, c, Broadside.Port, "port"); Aim(ship, c, Broadside.Starboard, "stbd"); }
                    End();
                }
            }
            if (!packed && Time.time >= nextFlush) { nextFlush = Time.time + 1f; file.Flush(); }   // a packed record is flushed once, as it closes
        }

        /// <summary>
        /// Every game log line of the battle goes into the same timeline ("log"): the AI's decisions and the reasons, masts
        /// falling, fires, crew jobs, broadside reports — what the player saw happen and reacted to. [State] lines are
        /// left out (the state lines here say more).
        /// </summary>
        void OnLog(string text, string stack, LogType type) => LogLine(text, type);

        /// <summary>A log line into the record (the arena hands them over itself: it keeps them out of Player.log).</summary>
        public void LogLine(string text, LogType type)
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("RecordLog");
            if (file == null || text == null || text.StartsWith("[State]") || text.StartsWith("[Record]") || text.StartsWith("[Perf")) return;
            Begin("log");
            Str("text", text);
            if (type != LogType.Log) Str("type", type.ToString());
            End();
        }

        // ------------------------------------------------------------------ orders

        void WatchOrders(ShipTeam ship)
        {
            var h = ship.Helm;
            if (h == null) return;
            if (!watches.TryGetValue(ship, out var w)) watches[ship] = w = new Watch();
            var c = h.Cannons;
            var crew = ship.GetComponent<ShipCrewOrders>();
            float helm = Mathf.Round(h.HelmOrder * 4f) / 4f;   // quarter steps: not every twitch of the mouse
            float sail = Mathf.Round(h.SailOrder * 20f) / 20f;
            int ammo = c != null ? c.SelectedAmmoIndex : -1;
            var duty = crew != null ? crew.Duty : CrewDuty.Normal;
            if (!float.IsNaN(w.helm) && helm != w.helm)
            {
                Order(ship, "helm", helm.ToString("0.00", CultureInfo.InvariantCulture));
                if (Mathf.Abs(helm) >= 1f && Mathf.Abs(w.helm) < 1f)
                {
                    // 2026-12-08: a bot's helm going −0.75 ↔ −1 three times in 0.5 s gave three "hard over", each scored
                    if (Time.time - w.hardOverAt > 5f) AddMove(ship, "hard over");
                    w.hardOverAt = Time.time;
                }
            }
            if (!float.IsNaN(w.sail) && sail != w.sail)
            {
                Order(ship, "sail", sail.ToString("0.00", CultureInfo.InvariantCulture));
                if (sail <= 0.5f && w.sail > 0.5f) AddMove(ship, "sail in");
                else if (sail >= 0.9f && w.sail < 0.9f) AddMove(ship, "full sail");
            }
            if (w.ammo >= 0 && ammo != w.ammo && c != null)
            {
                string kind = c.Ammo(ammo) != null ? c.Ammo(ammo).kind.ToString() : ammo.ToString();
                Order(ship, "ammo", kind);
                AddMove(ship, "load " + kind);
            }
            if (duty != w.duty)
            {
                Order(ship, "duty", duty.ToString());
                if (duty == CrewDuty.Leaks) AddMove(ship, "repairs");
                else if (duty == CrewDuty.Fire) AddMove(ship, "fight the fire");
            }
            w.helm = helm; w.sail = sail; w.ammo = ammo; w.duty = duty;
        }

        void Order(ShipTeam ship, string what, string value)
        {
            Begin("order");
            Str("ship", ship.name); Bool("player", IsPlayer(ship));
            Str("order", what); Str("value", value);
            Picture(ship);
            End();
        }

        // ------------------------------------------------------------------ broadsides

        void OnVolleyFired(ShipCannons cannons, Broadside side, int volley, int guns, AmmoType ammo)
        {
            if (volley != 0) { volleyFiredAt[volley] = Time.time; if (volleyFiredAt.Count > 2000) volleyFiredAt.Clear(); }
            if (file == null) return;
            var ship = cannons.GetComponent<ShipTeam>();
            if (ship == null) return;
            {
                // The broadside as a move: by shot and distance (100 m steps), so "Grape from 200-300 m" can be compared
                var foe0 = Foe(ship);
                float d0 = foe0 != null ? (foe0.transform.position - ship.transform.position).magnitude : 0f;
                int step = Mathf.FloorToInt(d0 / 100f) * 100;
                AddMove(ship, $"volley {(ammo != null ? ammo.kind.ToString() : "?")} {step}-{step + 100} m");
            }
            Begin("fire");
            Str("side", side.ToString()); Str("ammo", ammo != null ? ammo.kind.ToString() : "?"); Int("guns", guns); Int("volley", volley);
            Num("loadedFor", cannons.LoadedFor(side));
            Num("elevation", cannons.LaidElevation(side));
            Num("lay", cannons.FiringSpread(side));   // spread x its fully converged one (M5.6)
            if (lastFired.TryGetValue(ship, out float prev)) Num("sinceOurLast", Time.time - prev);
            lastFired[ship] = Time.time;
            ShipFields(ship);
            Picture(ship);
            Aim(ship, cannons, side, "");
            End();
            if (volley != 0 && summary != null)
            {
                var foe = Foe(ship);
                var row = new BotKnowledge.VolleyRow
                {
                    player = IsPlayer(ship), difficulty = LevelOf(ship, summary.difficulty), ammo = ammo != null ? (int)ammo.kind : 0, gunsFired = guns,
                    reload = cannons.ReloadTime * (ammo != null ? ammo.reloadMultiplier : 1f) * Mathf.Max(cannons.ReloadScale, 0.1f),
                    speed = ship.Helm != null ? ship.Helm.Speed : 0f, loadedFor = cannons.LoadedFor(side), lay = cannons.FiringSpread(side),
                };
                if (foe != null)
                {
                    Vector3 to = foe.transform.position - ship.transform.position;
                    to.y = 0f;
                    Vector3 foeBow = foe.Helm != null ? foe.Helm.Bow : foe.transform.forward;
                    row.dist = to.magnitude;
                    row.aspect = Vector3.Angle(foeBow, -to);
                    row.foeSpeed = foe.Helm != null ? foe.Helm.Speed : 0f;
                    if (foe.Damage != null) { row.foeCrewMax = foe.Damage.crewMax; row.foeHullMax = foe.Damage.hullHPMax; }
                    var fc = foe.Helm != null ? foe.Helm.Cannons : null;
                    if (fc != null)
                        row.foeSideReload = fc.ReloadRemaining(Vector3.SignedAngle(foeBow, -to, Vector3.up) >= 0f ? Broadside.Starboard : Broadside.Port);
                }
                rows[volley] = row;
            }
            if (volley != 0 && rows.TryGetValue(volley, out var row0))
                BotKnowledge.FillFromFire(row0, sb.ToString(), summary != null ? summary.windFrom : 0f);
            if (volley != 0) shots[volley] = new Shot
            {
                ship = ship.name, player = IsPlayer(ship), side = side.ToString(), ammo = ammo != null ? ammo.kind.ToString() : "?", guns = guns,
                t = Now - started, from = ship.transform.position, foe = Foe(ship),
            };
        }

        /// <summary>A magazine blew up (M3.11): who, and every ship the blast reached.</summary>
        void OnMagazine(ShipDamage ship, Vector3 at)
        {
            if (file == null || ship == null) return;
            string caught = "";
            foreach (var d in ShipDamage.All)
            {
                if (d == null || d == ship) continue;
                float dist = Vector3.Distance(d.transform.position, at);
                if (dist < ship.blastRadius) caught += (caught.Length > 0 ? "," : "") + $"{d.name}@{dist:F0}m";
            }
            Begin("magazine");
            Str("ship", ship.name); Bool("player", ship.GetComponent<PlayerShipInput>() != null); Str("caught", caught);
            End();
        }

        void OnHitDone(ShipDamage ship, CannonballSystem.ShipHit h, int crew, float hp, int guns, int masts)
        {
            // v39: a ball of a broadside fired before a move is not that move's doing (PendingMove.mineEarly / hersEarly)
            if (h.volley != 0 && ship != null && volleyFiredAt.TryGetValue(h.volley, out float firedAt))
                foreach (var m in moves)
                {
                    if (firedAt >= m.t) continue;
                    if (m.ship != null && m.ship.Damage == ship) { m.mineEarlyMen += crew; m.mineEarlyHp += hp; }
                    else if (m.foe != null && m.foe.Damage == ship) { m.hersEarlyMen += crew; m.hersEarlyHp += hp; }
                }
            if (file == null || h.volley == 0) return;
            if (!tallies.TryGetValue(h.volley, out var map)) tallies[h.volley] = map = new Dictionary<ShipDamage, Tally>();
            if (!map.TryGetValue(ship, out var tl)) map[ship] = tl = new Tally();
            tl.hits++; tl.crew += crew; tl.hp += hp; tl.guns += guns; tl.masts += masts;
            if (!h.exit && h.part != HitPart.Deck && (h.ball == 0 || tl.aimedBalls.Add(h.ball))) tl.aimed++;
            var info = ship.LastHit;
            var loc = info.loc;
            int decks = HitLocation.GunDecks(ship.GetComponent<ShipCannons>()).Length, mastCount = HitLocation.MastCount(ship);
            if (h.part == HitPart.Hull && !h.exit)
            {
                if (h.glance) tl.glances++;
                if (info.pen) tl.pens++;
                if (info.pen && h.end != 0) tl.ends++;
            }
            string key = loc.Key(decks, mastCount);
            tl.where[key] = tl.where.TryGetValue(key, out int n) ? n + 1 : 1;
            if (loc.raked) tl.raked++;
            if (h.exit) tl.exits++;
            switch (h.part)
            {
                case HitPart.Hull:
                    tl.hull++;
                    // Below the water: counted as a hole only from a shot that holes her (not grape)
                    if (loc.level == HitLocation.Level.BelowWater && (h.ammo == null || h.ammo.holeScale > 0f)) tl.below++;
                    else if (loc.level == HitLocation.Level.Boot) tl.boot++;
                    else if (loc.level == HitLocation.Level.GunDeck) tl.gunDeck[Mathf.Clamp(loc.gunDeck - 1, 0, 3)]++;
                    else tl.upper++;
                    if (loc.rudder) tl.rudder++;
                    if (loc.section == HitLocation.Section.Bow) tl.bow++;
                    else if (loc.section == HitLocation.Section.Stern) tl.stern++;
                    else tl.waist++;
                    break;
                case HitPart.Sail: tl.sail++; break;
                case HitPart.Deck: tl.deck++; break;
                default: tl.rig++; break;   // masts and yards
            }

            // Every hit on its own: where, what it did. Not every pellet of grape (hundreds a broadside: their spots are
            // counted in the result's "where") unless it dismounted a gun or brought a mast down
            if (h.ammo != null && h.ammo.pellets > 1 && guns == 0 && masts == 0) return;
            Begin("hit");
            Int("volley", h.volley); Str("ship", ship.name); Str("ammo", h.ammo != null ? h.ammo.kind.ToString() : "Round");
            Str("part", h.part.ToString()); Str("where", key); Str("level", loc.level.ToString()); Int("gunDeck", loc.gunDeck);
            Str("section", loc.section.ToString()); Str("side", loc.port ? "Port" : "Starboard");
            Bool("exit", h.exit); Bool("raked", loc.raked); Bool("rudder", loc.rudder); Bool("stopped", h.stopped);
            Int("mast", loc.mast); Int("tier", loc.tier); Str("module", loc.module);
            Num("lx", loc.local.x); Num("ly", loc.local.y); Num("lz", loc.local.z); Num("speed", h.velocity.magnitude);
            Int("crewKilled", crew); Num("hpLost", hp); Int("gunsLost", guns); Int("mastsDown", masts);
            if (h.part == HitPart.Hull && !h.exit)
            {
                Num("cosI", h.cosI); Bool("glance", h.glance); Int("end", h.end); Bool("pen", info.pen);
                Num("run", info.run);
            }
            if (info.zone >= 0) { Int("zone", info.zone); Num("zoneDmg", info.zoneDmg); }
            End();
        }

        /// <summary>A ball's first touch of the water: where, relative to her now, along and across our line of fire.</summary>
        void OnTouchedWater(int volley, Vector3 at, bool first, bool last)
        {
            if (!shots.TryGetValue(volley, out var s) || s.foe == null) return;
            Vector3 her = s.foe.transform.position;
            Vector3 line = her - s.from; line.y = 0f;
            if (line.sqrMagnitude < 1f) return;
            line.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, line);
            Vector3 off = at - her; off.y = 0f;
            float l = Vector3.Dot(off, line), sd = Vector3.Dot(off, right);
            if (first) { s.n++; s.sumL += l; s.sumS += sd; s.sqL += l * l; s.sqS += sd * sd; }
            if (last) { s.nEnd++; s.endL += l; s.endS += sd; }
            s.minL = Mathf.Min(s.minL, l); s.maxL = Mathf.Max(s.maxL, l);
            s.minS = Mathf.Min(s.minS, sd); s.maxS = Mathf.Max(s.maxS, sd);
        }

        /// <summary>"below water · bow 2; main mast 1; …", most first.</summary>
        public static string WhereText(Dictionary<string, int> where)
        {
            var list = new List<KeyValuePair<string, int>>(where);
            list.Sort((a, b) => b.Value.CompareTo(a.Value));
            var sb0 = new StringBuilder();
            foreach (var kv in list) sb0.Append(sb0.Length > 0 ? "; " : "").Append(kv.Key).Append(' ').Append(kv.Value);
            return sb0.ToString();
        }

        static float WindFrom(WindSystem w) => Mathf.Repeat(w.baseDirection + 180f, 360f);   // as in the "begin" event

        void OnVolleyLanded(int volley)
        {
            if (file == null || !shots.TryGetValue(volley, out var shot)) return;
            shots.Remove(volley);
            tallies.TryGetValue(volley, out var map);
            tallies.Remove(volley);
            Begin("result");
            Str("ship", shot.ship); Bool("player", shot.player); Str("side", shot.side); Str("ammo", shot.ammo);
            Int("guns", shot.guns); Int("volley", volley); Num("fired", shot.t);
            int hits = 0, crew = 0, guns = 0, masts = 0, hullHits = 0, below = 0, rig = 0, sail = 0, deck = 0; float hp = 0f;
            int boot = 0, upper = 0, bow = 0, waist = 0, stern = 0, rudder = 0, raked = 0, exits = 0, glances = 0, pens = 0, ends = 0;
            var gd = new int[4];
            var where = new Dictionary<string, int>();
            string targets = "";
            if (map != null)
                foreach (var kv in map)
                {
                    hits += kv.Value.hits; crew += kv.Value.crew; hp += kv.Value.hp; guns += kv.Value.guns; masts += kv.Value.masts;
                    hullHits += kv.Value.hull; below += kv.Value.below; rig += kv.Value.rig; sail += kv.Value.sail; deck += kv.Value.deck;
                    var t = kv.Value;
                    boot += t.boot; upper += t.upper; bow += t.bow; waist += t.waist; stern += t.stern; rudder += t.rudder;
                    raked += t.raked; exits += t.exits; glances += t.glances; pens += t.pens; ends += t.ends;
                    for (int i = 0; i < 4; i++) gd[i] += t.gunDeck[i];
                    foreach (var w in t.where) where[w.Key] = where.TryGetValue(w.Key, out int c0) ? c0 + w.Value : w.Value;
                    if (kv.Key != null) targets += (targets.Length > 0 ? "," : "") + kv.Key.name;
                }
            int balls = 0;   // each ball once, as the bot counts (hits: every part it went through)
            if (map != null) foreach (var t in map.Values) balls += t.aimed;
            ReplayRecorder.Instance?.Result(volley, balls, crew, hp, guns, masts);
            Int("hits", hits); Int("crewKilled", crew); Num("hpLost", hp); Int("gunsLost", guns); Int("mastsDown", masts);
            Str("targets", targets);
            Int("hullHits", hullHits); Int("belowWater", below); Int("sparHits", rig); Int("sailHits", sail); Int("deckSweeps", deck);
            Int("waterline", boot); Int("gunDeck1", gd[0]); Int("gunDeck2", gd[1]); Int("gunDeck3", gd[2]); Int("upperWorks", upper);
            Int("bow", bow); Int("waist", waist); Int("stern", stern); Int("rudder", rudder); Int("raked", raked); Int("exits", exits);
            Int("glances", glances); Int("pens", pens); Int("rakingHits", ends);
            Str("where", WhereText(where));
            if (rows.TryGetValue(volley, out var row))
            {
                rows.Remove(volley);
                int aimed = 0;
                if (map != null) foreach (var kv in map) aimed += kv.Value.aimed;
                row.hits = hits; row.aimedHits = aimed; row.deck = deck; row.crew = crew; row.hp = hp; row.guns = guns; row.masts = masts;
                if (!row.player && ShipAI.ExpectedByVolley.TryGetValue(volley, out float exp)) { row.expected = exp; Num("expected", exp); }
                if (!row.player) { float sp = ShipAI.SpreadFor(volley); if (sp > 0f) { row.spread = sp; Num("spread", sp); } }
                ShipAI.ExpectedByVolley.Remove(volley);
                summary.volleys.Add(row);
                lastRow = row;
            }
            Num("flight", Now - started - shot.t);
            Int("splashes", shot.n);
            if (shot.n > 0)
            {
                float mL = shot.sumL / shot.n, mS = shot.sumS / shot.n;
                Num("missLong", mL); Num("missSide", mS);
                Num("spreadLong", Mathf.Sqrt(Mathf.Max(0f, shot.sqL / shot.n - mL * mL)));
                Num("spreadSide", Mathf.Sqrt(Mathf.Max(0f, shot.sqS / shot.n - mS * mS)));
                // The strip of splashes, first touch to where they went in: nearest / farthest, leftmost / rightmost
                Num("stripNear", shot.minL); Num("stripFar", shot.maxL); Num("stripLeft", shot.minS); Num("stripRight", shot.maxS);
            }
            if (shot.nEnd > 0) { Int("wentIn", shot.nEnd); Num("endLong", shot.endL / shot.nEnd); Num("endSide", shot.endS / shot.nEnd); }
            End();
            if (lastRow != null) { BotKnowledge.FillFromResult(lastRow, sb.ToString()); lastRow = null; }
        }

        // ------------------------------------------------------------------ the picture

        static bool IsPlayer(ShipTeam ship) => ship.GetComponent<PlayerShipInput>() != null;

        /// <summary>The level of the bot that commands her (in the arena each side has its own), else the battle's.</summary>
        static string LevelOf(ShipTeam ship, string battleLevel)
        {
            var ai = ship.GetComponent<ShipAI>();
            return ai != null && ai.enabled && ai.difficulty != null ? ai.difficulty.name : battleLevel;
        }

        /// <summary>
        /// The "state" line's steering (#140, M20.5): the rudder blade (-1 port … +1 starboard, it lags the helm order),
        /// the real yaw rate, °/s (+ = to starboard; "turnRate" is the rate she could make now) and the bot's wanted heading.
        /// </summary>
        void SteerFields(ShipTeam ship)
        {
            var h = ship.Helm;
            if (h == null) return;
            Num("rudder", h.Rudder);
            var rb = ship.Body;
            if (rb != null) Num("yawRate", rb.angularVelocity.y * Mathf.Rad2Deg);
            var ai = ship.GetComponent<ShipAI>();
            if (ai != null && ai.enabled) Num("want", Mathf.Repeat(ai.WantedHeading, 360f));
        }

        /// <summary>The ship's own state.</summary>
        void ShipFields(ShipTeam ship)
        {
            var h = ship.Helm;
            var d = ship.Damage;
            var wind = WindSystem.Instance;
            Str("ship", ship.name); Bool("player", IsPlayer(ship));
            var p = ship.transform.position;
            Num("x", p.x); Num("z", p.z);
            // Heel (+ = starboard side down) and trim, degrees
            float sign = ship.Hull != null ? ship.Hull.bowSign : 1f;
            Num("heel", -Mathf.Asin(Mathf.Clamp((ship.transform.right * sign).y, -1f, 1f)) * Mathf.Rad2Deg);
            Num("trim", Mathf.Asin(Mathf.Clamp((ship.transform.forward * sign).y, -1f, 1f)) * Mathf.Rad2Deg);
            var floats = ship.GetComponent<ShipBuoyancy>();
            if (floats != null) { Num("waveAccel", floats.WaveAcceleration); Num("bowBuried", floats.BowBuried); }   // M8.2
            if (ship.Damage != null) Num("sink", ship.Damage.Sinkage);   // #104, M3.5: m deeper than her flooding explains (10 s mean)
            if (h != null)
            {
                Num("heading", Mathf.Repeat(Mathf.Atan2(h.Bow.x, h.Bow.z) * Mathf.Rad2Deg, 360f));
                Num("speed", h.Speed); Num("sail", h.SailSet); Num("helm", h.HelmOrder); Num("turnRate", h.TurnRateNow);
                if (wind != null) { Num("twa", wind.TrueWindAngle(h.Bow)); Num("wind", wind.Speed); }
            }
            if (d != null)
            {
                Num("hp", d.HullHP); Num("hull", d.HullHealth); Int("crew", d.Crew); Num("flood", d.Flooding); Num("rig", d.SailPower);
                Int("holes", d.UnderwaterHoles); Int("mastsDown", d.FallenMasts);
            }
            var fire = ship.GetComponent<ShipFire>();
            if (fire != null) Int("fires", fire.Count);
            var crew = ship.GetComponent<ShipCrewOrders>();
            if (crew != null) Str("duty", crew.Duty.ToString());
            var c = h != null ? h.Cannons : null;
            if (c != null)
            {
                Int("portGuns", c.FirableCount(Broadside.Port)); Num("portReload", c.ReloadRemaining(Broadside.Port)); Str("portAmmo", c.LoadedAmmo(Broadside.Port).kind.ToString());
                Int("stbdGuns", c.FirableCount(Broadside.Starboard)); Num("stbdReload", c.ReloadRemaining(Broadside.Starboard)); Str("stbdAmmo", c.LoadedAmmo(Broadside.Starboard).kind.ToString());
            }
            var ai = ship.GetComponent<ShipAI>();
            if (ai != null && ai.enabled) Str("aiMode", ai.CurrentMode.ToString());
        }

        /// <summary>The nearest enemy as seen from this ship: distance, bearing off our bow (+ = starboard), our angle off her bow, her guns toward us.</summary>
        void Picture(ShipTeam ship)
        {
            ShipTeam foe = null;
            float best = float.MaxValue;
            foreach (var o in ShipTeam.All)
            {
                if (o == null || o == ship || o.team == ship.team || !o.isActiveAndEnabled) continue;
                float d = (o.transform.position - ship.transform.position).sqrMagnitude;
                if (d < best) { best = d; foe = o; }
            }
            if (foe == null) return;
            Vector3 to = foe.transform.position - ship.transform.position;
            to.y = 0f;
            Vector3 bow = ship.Helm != null ? ship.Helm.Bow : ship.transform.forward;
            Vector3 foeBow = foe.Helm != null ? foe.Helm.Bow : foe.transform.forward;
            Str("foe", foe.name);
            Num("dist", to.magnitude);
            Num("bearing", Vector3.SignedAngle(bow, to, Vector3.up));
            Num("aspect", Vector3.Angle(foeBow, -to));
            var fc = foe.Helm != null ? foe.Helm.Cannons : null;
            if (fc != null)
            {
                // Her side that faces us
                var facing = Vector3.SignedAngle(foeBow, -to, Vector3.up) >= 0f ? Broadside.Starboard : Broadside.Port;
                Str("foeSideToUs", facing.ToString());
                Num("foeSideReload", fc.ReloadRemaining(facing));
                Int("foeSideGuns", fc.FirableCount(facing));
            }
            if (foe.Damage != null) { Num("foeHull", foe.Damage.HullHealth); Int("foeCrew", foe.Damage.Crew); Num("foeRig", foe.Damage.SailPower); }
            if (foe.Helm != null)
            {
                Num("foeSail", foe.Helm.SailSet); Num("foeSpeed", foe.Helm.Speed);
                Num("foeHeading", Mathf.Repeat(Mathf.Atan2(foeBow.x, foeBow.z) * Mathf.Rad2Deg, 360f));
                Num("foeHelm", foe.Helm.HelmOrder);
            }
            // Closing speed (+ = getting nearer) and how fast she moves across our line of sight, degrees per second
            Vector3 rv = foe.Velocity - ship.Velocity; rv.y = 0f;
            float dist = Mathf.Max(to.magnitude, 1f);
            Num("closing", -Vector3.Dot(rv, to / dist));
            Num("bearingRate", Vector3.Dot(rv, Vector3.Cross(Vector3.up, to / dist)) / dist * Mathf.Rad2Deg);
            if (lastFired.TryGetValue(foe, out float foeLast)) Num("sinceFoeFired", Time.time - foeLast);
            if (fc != null)
            {
                var other = Vector3.SignedAngle(foeBow, -to, Vector3.up) >= 0f ? Broadside.Port : Broadside.Starboard;
                Num("foeOtherSideReload", fc.ReloadRemaining(other));
            }
        }

        /// <summary>
        /// Where a side is aimed (prefix "" for a broadside, "port"/"stbd" in state lines): the range to the aim point and
        /// its bearing off the bow; whether the aim rides on a ship; against the nearest enemy — how far the point is from
        /// her (along her course = the lead, across it, height above her waterline), and where she will really be after
        /// the flight at her present speed (the error of the lead).
        /// </summary>
        void Aim(ShipTeam ship, ShipCannons c, Broadside side, string prefix)
        {
            string P(string k) => prefix.Length == 0 ? k : prefix + char.ToUpperInvariant(k[0]) + k.Substring(1);
            if (!c.TryGetAimPoint(side, out Vector3 aim)) { Bool(P("aimSet"), false); return; }
            Vector3 from = ship.transform.position;
            Vector3 flat = aim - from; flat.y = 0f;
            Vector3 bow = ship.Helm != null ? ship.Helm.Bow : ship.transform.forward;
            Num(P("aimRange"), flat.magnitude);
            Num(P("aimBearing"), Vector3.SignedAngle(bow, flat, Vector3.up));
            var on = c.AimTarget(side);
            Str(P("aimOn"), on != null ? on.name : "water");
            var foe = Foe(ship);
            if (foe == null) return;
            var fh = foe.Hull;
            Vector3 local = foe.transform.InverseTransformPoint(aim);
            float bowSign = fh != null ? fh.bowSign : 1f;
            Num(P("aimAlong"), local.z * bowSign);   // + = toward her bow
            Num(P("aimAcross"), local.x * bowSign);
            if (fh != null) Num(P("aimHeight"), local.y - fh.waterlineY);
            if (prefix.Length > 0) return;
            // Flight time from the table-free estimate: range over the muzzle speed with a little drag
            var ammo = c.LoadedAmmo(side);
            float tof = flat.magnitude / Mathf.Max(ammo != null ? ammo.muzzleSpeed : 150f, 1f) * 1.15f;
            Vector3 there = foe.transform.position + foe.Velocity * tof;
            Vector3 miss = aim - there; miss.y = 0f;
            Vector3 fBow = foe.Helm != null ? foe.Helm.Bow : foe.transform.forward;
            Num("leadErrAlong", Vector3.Dot(miss, fBow));   // + = aimed ahead of where she will be
            Num("leadErrAcross", Vector3.Dot(miss, Vector3.Cross(Vector3.up, fBow)));
            Num("flightEst", tof);
        }

        ShipTeam Foe(ShipTeam ship)
        {
            ShipTeam foe = null;
            float best = float.MaxValue;
            foreach (var o in ShipTeam.All)
            {
                if (o == null || o == ship || o.team == ship.team || !o.isActiveAndEnabled) continue;
                float d = (o.transform.position - ship.transform.position).sqrMagnitude;
                if (d < best) { best = d; foe = o; }
            }
            return foe;
        }

        /// <summary>The battle's short summary for the AI's knowledge, next to the full record (written again as it ends).</summary>
        void WriteSummary(string why)
        {
            if (summary == null || summaryPath == null || summary.volleys.Count == 0) return;
            summary.positions = new List<BotKnowledge.PosRow>(posRows.Values);
            if (why != null && summary.outcome == "unfinished") summary.outcome = why;
            summary.duration = Now - started;
            try { File.WriteAllText(summaryPath, JsonUtility.ToJson(summary)); }
            catch (System.Exception e) { Debug.LogWarning($"[Record] cannot write the summary: {e.Message}"); }
        }

        // ------------------------------------------------------------------ JSON

        void Begin(string kind)
        {
            sb.Clear();
            sb.Append("{\"e\":\"").Append(kind).Append("\",\"t\":").Append((Now - started).ToString("0.00", CultureInfo.InvariantCulture));
        }

        void End()
        {
            if (file == null) return;
            sb.Append('}');
            file.WriteLine(sb.ToString());
        }

        void Str(string k, string v) =>
            sb.Append(",\"").Append(k).Append("\":\"").Append(v.Replace("\\", "/").Replace("\"", "'").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ')).Append('"');
        void Num(string k, float v) => sb.Append(",\"").Append(k).Append("\":").Append(float.IsFinite(v) ? v.ToString("0.###", CultureInfo.InvariantCulture) : "null");
        void Int(string k, int v) => sb.Append(",\"").Append(k).Append("\":").Append(v);
        void Bool(string k, bool v) => sb.Append(",\"").Append(k).Append("\":").Append(v ? "true" : "false");
    }
}
