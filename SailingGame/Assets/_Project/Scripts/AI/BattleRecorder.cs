using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SailingGame.Combat;
using SailingGame.Ship;
using SailingGame.Wind;
using UnityEngine;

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

        class Watch
        {
            public float helm = float.NaN, sail = float.NaN;
            public int ammo = -1;
            public CrewDuty duty = CrewDuty.Normal;
        }

        class Shot { public string ship; public bool player; public string side, ammo; public int guns; public float t; public string context; }
        class Tally { public int hits, crew, guns, masts, hull, below, rig, sail, deck, aimed; public float hp; }

        // The short summary of the battle for the AI's knowledge (BotKnowledge): one row per broadside
        BotKnowledge.BattleSummary summary;
        readonly Dictionary<int, BotKnowledge.VolleyRow> rows = new Dictionary<int, BotKnowledge.VolleyRow>();
        string summaryPath;

        // Moves waiting for their outcome: who, what, and both ships' men and hull at that moment
        class PendingMove { public ShipTeam ship, foe; public string move; public bool player; public float t, dist, myMen, myHp, herMen, herHp; }
        readonly List<PendingMove> moves = new List<PendingMove>();

        /// <summary>
        /// A move made (by the player's orders or the AI's choices): scored after BotKnowledge.MoveWindow seconds by the
        /// exchange of damage since — her losses minus ours (men over the crew, HP over the hull). Anyone can call it.
        /// </summary>
        public static void Move(ShipTeam ship, string move) => Instance?.AddMove(ship, move);

        /// <summary>A move has been scored: ship, player?, move, distance, score (+ good for whoever made it), verdict.</summary>
        public static event System.Action<ShipTeam, bool, string, float, float, string> MoveScored;

        void AddMove(ShipTeam ship, string move)
        {
            if (summary == null || ship == null || ship.Damage == null) return;
            var foe = Foe(ship);
            if (foe == null || foe.Damage == null) return;
            moves.Add(new PendingMove
            {
                ship = ship, foe = foe, move = move, player = IsPlayer(ship), t = Time.time,
                dist = (foe.transform.position - ship.transform.position).magnitude,
                myMen = ship.Damage.Crew, myHp = ship.Damage.HullHP, herMen = foe.Damage.Crew, herHp = foe.Damage.HullHP,
            });
        }

        /// <summary>Moves whose 20 s are up (or every one with at least 5 s, when the battle ends): scored, logged, kept.</summary>
        void ScoreMoves(bool all)
        {
            for (int i = moves.Count - 1; i >= 0; i--)
            {
                var m = moves[i];
                float age = Time.time - m.t;
                if (age < BotKnowledge.MoveWindow && !(all && age >= 5f)) { if (all) moves.RemoveAt(i); continue; }
                moves.RemoveAt(i);
                if (m.ship == null || m.foe == null || m.ship.Damage == null || m.foe.Damage == null) continue;
                var me = m.ship.Damage;
                var her = m.foe.Damage;
                float dealt = (m.herMen - her.Crew) / Mathf.Max(her.crewMax, 1f) + (m.herHp - her.HullHP) / Mathf.Max(her.hullHPMax, 1f);
                float taken = (m.myMen - me.Crew) / Mathf.Max(me.crewMax, 1f) + (m.myHp - me.HullHP) / Mathf.Max(me.hullHPMax, 1f);
                float score = (dealt - taken) * Mathf.Min(1f, BotKnowledge.MoveWindow / Mathf.Max(age, 1f));
                string verdict = score > BotKnowledge.GoodScore ? "good" : score < -BotKnowledge.GoodScore ? "bad" : "even";
                Debug.Log($"[Moves] {m.ship.name}{(m.player ? " (player)" : "")}: {m.move} at {m.dist:F0} m → {score * 100f:+0.0;-0.0}% ({verdict}; " +
                          $"dealt {dealt * 100f:F1}%, took {taken * 100f:F1}%)");
                MoveScored?.Invoke(m.ship, m.player, m.move, m.dist, score, verdict);
                summary?.moves.Add(new BotKnowledge.MoveRow { player = m.player, move = m.move, dist = m.dist, score = score });
                if (file != null)
                {
                    Begin("move");
                    Str("ship", m.ship.name); Bool("player", m.player); Str("move", m.move); Num("at", m.t - started);
                    Num("dist", m.dist); Num("score", score); Str("verdict", verdict);
                    End();
                }
            }
        }
        readonly Dictionary<ShipTeam, float> lastFired = new Dictionary<ShipTeam, float>();

        StreamWriter file;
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
            CannonballSystem.VolleyLanded += OnVolleyLanded;
        }

        void OnDisable()
        {
            Application.logMessageReceived -= OnLog;
            ShipCannons.VolleyFired -= OnVolleyFired;
            ShipDamage.HitDone -= OnHitDone;
            CannonballSystem.VolleyLanded -= OnVolleyLanded;
            Close("quit");
        }

        /// <summary>A new battle: a new file.</summary>
        public void BeginBattle(BattleManager manager, BattleManager.BattleMode mode, string difficulty)
        {
            Close("new battle");
            battle = manager;
            started = Time.time;
            nextState = 0f;
            ended = false;
            watches.Clear();
            shots.Clear();
            tallies.Clear();
            lastFired.Clear();
            rows.Clear();
            ScoreMoves(true);
            moves.Clear();
            summary = null;
            summaryPath = null;
            if (mode == BattleManager.BattleMode.TargetPractice) return;
            try
            {
                string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs", "battles");
                Directory.CreateDirectory(dir);
                string stamp = $"{System.DateTime.Now:yyyyMMdd_HHmmss}_{Random.Range(0, 0xFFFF):x4}";   // two players never clash
                string path = Path.Combine(dir, $"battle_{stamp}.jsonl");
                summaryPath = Path.Combine(dir, $"battle_{stamp}.summary.json");
                var w0 = WindSystem.Instance;
                summary = new BotKnowledge.BattleSummary
                {
                    version = BotKnowledge.MechanicsVersion, id = stamp, mode = mode.ToString(), difficulty = difficulty,
                    windSpeed = w0 != null ? w0.baseSpeed : 0f, outcome = "unfinished",
                };
                file = new StreamWriter(path, false, new UTF8Encoding(false));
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
            if (wind != null) { Num("windFrom", Mathf.Repeat(wind.baseDirection + 180f, 360f)); Num("windSpeed", wind.baseSpeed); }
            End();
        }

        void Close(string why)
        {
            ScoreMoves(true);
            WriteSummary(why);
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

        void Update()
        {
            if (file == null) return;
            float t = Time.time - started;
            if (!ended && battle != null && battle.Outcome != 0)
            {
                ended = true;
                Begin("end");
                Str("outcome", battle.Outcome > 0 ? "player won" : "player lost");
                End();
                if (summary != null) summary.outcome = battle.Outcome > 0 ? "player won" : "player lost";
                ScoreMoves(true);
                WriteSummary(null);
            }
            foreach (var ship in ShipTeam.All)
            {
                if (ship == null || !ship.isActiveAndEnabled) continue;
                WatchOrders(ship);
            }
            if (!ended) ScoreMoves(false);
            if (t >= nextState)
            {
                nextState = t + stateInterval;
                foreach (var ship in ShipTeam.All)
                {
                    if (ship == null || !ship.isActiveAndEnabled) continue;
                    Begin("state");
                    ShipFields(ship);
                    Picture(ship);
                    var c = ship.Helm != null ? ship.Helm.Cannons : null;
                    if (c != null) { Aim(ship, c, Broadside.Port, "port"); Aim(ship, c, Broadside.Starboard, "stbd"); }
                    End();
                }
            }
            if (Time.time >= nextFlush) { nextFlush = Time.time + 1f; file.Flush(); }
        }

        /// <summary>
        /// Every game log line of the battle goes into the same timeline ("log"): the AI's decisions and the reasons, masts
        /// falling, fires, crew jobs, broadside reports — what the player saw happen and reacted to. [State] lines are
        /// left out (the state lines here say more).
        /// </summary>
        void OnLog(string text, string stack, LogType type)
        {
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
                if (Mathf.Abs(helm) >= 1f && Mathf.Abs(w.helm) < 1f) AddMove(ship, "hard over");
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
            Num("elevation", cannons.GetElevation(side));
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
                    player = IsPlayer(ship), difficulty = summary.difficulty, ammo = ammo != null ? (int)ammo.kind : 0,
                    speed = ship.Helm != null ? ship.Helm.Speed : 0f, loadedFor = cannons.LoadedFor(side),
                };
                if (foe != null)
                {
                    Vector3 to = foe.transform.position - ship.transform.position;
                    to.y = 0f;
                    Vector3 foeBow = foe.Helm != null ? foe.Helm.Bow : foe.transform.forward;
                    row.dist = to.magnitude;
                    row.aspect = Vector3.Angle(foeBow, -to);
                    row.foeSpeed = foe.Helm != null ? foe.Helm.Speed : 0f;
                    var fc = foe.Helm != null ? foe.Helm.Cannons : null;
                    if (fc != null)
                        row.foeSideReload = fc.ReloadRemaining(Vector3.SignedAngle(foeBow, -to, Vector3.up) >= 0f ? Broadside.Starboard : Broadside.Port);
                }
                rows[volley] = row;
            }
            if (volley != 0) shots[volley] = new Shot { ship = ship.name, player = IsPlayer(ship), side = side.ToString(), ammo = ammo != null ? ammo.kind.ToString() : "?", guns = guns, t = Time.time - started };
        }

        void OnHitDone(ShipDamage ship, CannonballSystem.ShipHit h, int crew, float hp, int guns, int masts)
        {
            if (file == null || h.volley == 0) return;
            if (!tallies.TryGetValue(h.volley, out var map)) tallies[h.volley] = map = new Dictionary<ShipDamage, Tally>();
            if (!map.TryGetValue(ship, out var tl)) map[ship] = tl = new Tally();
            tl.hits++; tl.crew += crew; tl.hp += hp; tl.guns += guns; tl.masts += masts;
            if (!h.exit && h.part != HitPart.Deck) tl.aimed++;
            switch (h.part)
            {
                case HitPart.Hull:
                    tl.hull++;
                    var hull = ship.GetComponent<ShipHull>();
                    if (hull != null && ship.transform.InverseTransformPoint(h.point).y < hull.waterlineY) tl.below++;
                    break;
                case HitPart.Sail: tl.sail++; break;
                case HitPart.Deck: tl.deck++; break;
                default: tl.rig++; break;   // masts and yards
            }
        }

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
            string targets = "";
            if (map != null)
                foreach (var kv in map)
                {
                    hits += kv.Value.hits; crew += kv.Value.crew; hp += kv.Value.hp; guns += kv.Value.guns; masts += kv.Value.masts;
                    hullHits += kv.Value.hull; below += kv.Value.below; rig += kv.Value.rig; sail += kv.Value.sail; deck += kv.Value.deck;
                    if (kv.Key != null) targets += (targets.Length > 0 ? "," : "") + kv.Key.name;
                }
            Int("hits", hits); Int("crewKilled", crew); Num("hpLost", hp); Int("gunsLost", guns); Int("mastsDown", masts);
            Str("targets", targets);
            Int("hullHits", hullHits); Int("belowWater", below); Int("sparHits", rig); Int("sailHits", sail); Int("deckSweeps", deck);
            if (rows.TryGetValue(volley, out var row))
            {
                rows.Remove(volley);
                int aimed = 0;
                if (map != null) foreach (var kv in map) aimed += kv.Value.aimed;
                row.hits = hits; row.aimedHits = aimed; row.deck = deck; row.crew = crew; row.hp = hp; row.guns = guns; row.masts = masts;
                if (!row.player && ShipAI.ExpectedByVolley.TryGetValue(volley, out float exp)) { row.expected = exp; Num("expected", exp); }
                ShipAI.ExpectedByVolley.Remove(volley);
                summary.volleys.Add(row);
            }
            Num("flight", Time.time - started - shot.t);
            End();
        }

        // ------------------------------------------------------------------ the picture

        static bool IsPlayer(ShipTeam ship) => ship.GetComponent<PlayerShipInput>() != null;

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
            if (why != null && summary.outcome == "unfinished") summary.outcome = why;
            summary.duration = Time.time - started;
            try { File.WriteAllText(summaryPath, JsonUtility.ToJson(summary)); }
            catch (System.Exception e) { Debug.LogWarning($"[Record] cannot write the summary: {e.Message}"); }
        }

        // ------------------------------------------------------------------ JSON

        void Begin(string kind)
        {
            sb.Clear();
            sb.Append("{\"e\":\"").Append(kind).Append("\",\"t\":").Append((Time.time - started).ToString("0.00", CultureInfo.InvariantCulture));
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
