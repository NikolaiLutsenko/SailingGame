using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SailingGame.Combat;
using SailingGame.Ship;
using SailingGame.Wind;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.AI
{
    /// <summary>
    /// Arena scenarios (MECHANICS.md M20.13; PLAN_BotNN.md §9 item 4, issues 96, 104): short staged situations, one per
    /// mechanic under test, so a bot fix is judged in a 20-120 s situation instead of a whole battle. With
    /// -arenaScenario &lt;name|all|a,b&gt; every battle of the run is one scenario instance (with several, scenario = n mod
    /// their count, n the battle's number): ArenaRunner picks the pair and the captains as usual, then the scenario
    /// overrides the pair (if it names classes), the start (distance, bearing, headings, way), the wind relative to ship
    /// A's bow, and — only through arena-only setters that the game never calls (ShipDamage.BreakRigForScenario,
    /// ShipDamage.DamageHull, ShipCannons.LoadForScenario, ShipAI.arenaHeading, ShipAI.arenaKite, ShipAI.arenaCircle, ShipAI.arenaGoal,
    /// ShipAI.arenaRam) — damage, loads, an ordered heading, B kiting (keeping her range and firing, "kite") or circling
    /// him ("circle"), and for A only a point to make for ("steer") or a ram plan begun unrolled ("ram"): his logic
    /// past that is untouched.
    /// It watches ship A, writes what it measured ("scenarioM" in the index line, the "scenario" event in the record) and
    /// ends the battle at its own verdict or time limit ("time out"). arena_analysis.py --only scenarios prints a line each.
    /// The bot's logic is never changed by a scenario; the captains stay random (the bot seed's), except an axis a
    /// scenario names (grape: a close fighter). Everything drawn for the staging comes from the battle's rStart (M20.10):
    /// the same (bot seed, n), the same scenario. Logic only, nothing drawn.
    /// </summary>
    public class ArenaScenarios
    {
        public enum Kind { LineAbeam, ClosingAhead, SternRake, AsternRun, GroundAhead, Grape, VolleyTurn, Cripple, Losing, Turn, Kite, Circle, Steer, Ram, Island }

        public sealed class Scenario
        {
            public string name;
            public Kind kind;
            /// <summary>"A-B,C-D" as -arenaPairs, the first name ship A (no side swap); null = the run's -arenaPairs, else mirror</summary>
            public string pairs;
            /// <summary>Battle seconds to the verdict at the latest</summary>
            public float limit;
            /// <summary>Start: distance to B, m; B's bearing off A's bow, degrees (|value| when signed: port or starboard at random);
            /// B's heading from A's; A's true wind angle |twa| (port or starboard tack at random)</summary>
            public Vector2 dist, bearing, turn, twa;
            public bool signedBearing;
            /// <summary>Wind speed forced into this band, m/s (zero: as the weather drew it)</summary>
            public Vector2 wind;
            /// <summary>Way given at second 0 along the bow, m/s (zero: from rest, as before)</summary>
            public Vector2 aSpeed, bSpeed;
            /// <summary>The captain's axis the scenario's success should follow (its lean is recorded)</summary>
            public Axis axis;
            public string test;
        }

        const string Ships = "Victory-Victory,Trinidad-Trinidad,Frigate-Frigate";

        /// <summary>The table (MECHANICS.md M20.13 has every number of it in words).</summary>
        public static readonly Scenario[] Table =
        {
            // Silence in reach (v41: 83% of the time under 350 m with both sides loaded no broadside for 30 s)
            new Scenario { name = "abeam", kind = Kind.LineAbeam, pairs = "Victory-Victory,Trinidad-Trinidad,Victory-Trinidad,Trinidad-Victory",
                limit = 20f, dist = new Vector2(185f, 215f), bearing = new Vector2(85f, 95f), signedBearing = true,
                turn = new Vector2(-5f, 5f), twa = new Vector2(70f, 110f), axis = Axis.FireDiscipline,
                test = "two ships of the line abeam at 200 m on parallel courses, guns loaded: A fires a broadside within 20 s" },
            // A turn onto a firing heading that gives no broadside (37% give one, from 60°+ 28%)
            new Scenario { name = "closing", kind = Kind.ClosingAhead, pairs = null,
                limit = 40f, dist = new Vector2(280f, 320f), bearing = new Vector2(-10f, 10f),
                turn = new Vector2(165f, 195f), twa = new Vector2(60f, 120f), axis = Axis.FireDiscipline,
                test = "B 300 m ahead, both closing: A fires a broadside (either side) within 40 s" },
            // The dead arc (2026-12-12 rework): A astern of her on her keel line, crossing her wake at 45-60°; a 30-45°
            // turn away brings a side to bear while he is still within 30° of her stern line
            new Scenario { name = "rake", kind = Kind.SternRake, pairs = Ships,
                limit = 40f, dist = new Vector2(150f, 200f), bearing = new Vector2(45f, 60f), signedBearing = true,
                turn = new Vector2(-15f, 15f), twa = new Vector2(70f, 130f), wind = new Vector2(6f, 12f),
                aSpeed = new Vector2(4f, 5f), bSpeed = new Vector2(3.5f, 4.5f), axis = Axis.Manoeuvre,
                test = "A 150-200 m astern of B on her keel line (±15°), crossing her wake at 45-60°, both with way: a raking broadside " +
                       "(A within 30° of her stern or bow line) within 40 s" },
            // Character as a chance: a faster ship chased — does she turn to fight? Share should follow Aggression
            new Scenario { name = "astern", kind = Kind.AsternRun, pairs = "Frigate-Victory,Frigate-Trinidad",
                limit = 60f, dist = new Vector2(230f, 270f), bearing = new Vector2(170f, 190f),
                turn = new Vector2(-10f, 10f), twa = new Vector2(110f, 150f), axis = Axis.Aggression,
                test = "the frigate (A) runs on a broad reach, a ship of the line 250 m astern on her course: within 60 s A turns to fight " +
                       "(B within 100° of A's bow for 3 s) or fires" },
            // Groundings (2026-12-12 rework): the spot is searched on the whole map, the ships moved there
            new Scenario { name = "ground", kind = Kind.GroundAhead, pairs = Ships,
                limit = 90f, dist = new Vector2(450f, 550f), bearing = new Vector2(0f, 15f), signedBearing = true,
                turn = new Vector2(0f, 0f), twa = new Vector2(110f, 150f), wind = new Vector2(9f, 14f), axis = Axis.Seamanship,
                test = "run: A at 7-9 m/s, ground 150-250 m ahead on the line to B (450-550 m off in open water); " +
                       "still: A at rest, ground 40-80 m dead ahead, B 300 m off across clear water: A strikes nothing in 90 s" },
            // Grape into the guns close in (M6.4, the grape ahead)
            new Scenario { name = "grape", kind = Kind.Grape, pairs = Ships,
                limit = 90f, dist = new Vector2(140f, 160f), bearing = new Vector2(85f, 95f), signedBearing = true,
                turn = new Vector2(8f, 12f), twa = new Vector2(70f, 110f), wind = new Vector2(5f, 10f),
                aSpeed = new Vector2(4f, 5f), bSpeed = new Vector2(4f, 5f), axis = Axis.CrewTarget,
                test = "beam to beam at 150 m, B converging 8-12°, both with round in both sides, A a close fighter (Range 0-0.2): " +
                       "half or more of A's broadsides within 175 m are grape (90 s)" },
            // A 40-80° turn onto a firing heading (M6.3, the volley latch)
            new Scenario { name = "volleyturn", kind = Kind.VolleyTurn, pairs = Ships,
                limit = 60f, dist = new Vector2(230f, 270f), bearing = new Vector2(130f, 170f), signedBearing = true,
                turn = new Vector2(-10f, 10f), wind = new Vector2(6f, 12f),
                aSpeed = new Vector2(4f, 5f), bSpeed = new Vector2(4f, 5f), axis = Axis.FireDiscipline,
                test = "B 250 m on A's quarter (130-170° off his bow), both sides loaded: a 40-80° turn brings a side to bear; " +
                       "a third of instances with that firing heading 41-48° off the wind: A fires within 60 s" },
            // Her rig broken, chain in his far side (M6.12.8, the rig follow-up)
            new Scenario { name = "cripple", kind = Kind.Cripple, pairs = Ships,
                limit = 120f, dist = new Vector2(230f, 270f), bearing = new Vector2(80f, 100f), signedBearing = true,
                turn = new Vector2(-15f, 15f), twa = new Vector2(60f, 120f), wind = new Vector2(6f, 12f),
                aSpeed = new Vector2(4f, 5f), bSpeed = new Vector2(1.5f, 2.5f), axis = Axis.RigTarget,
                test = "B's rig broken (one mast over the side, the rest at 45%: sail power ~0.3), hull whole, 250 m abeam; A: round in " +
                       "the side toward her, chain in the far side: no chain broadside and 2+ broadsides in 120 s" },
            // Losing, with or without the legs to get away (M6.11.2, the run roll)
            new Scenario { name = "losing", kind = Kind.Losing, pairs = Ships,
                limit = 90f, dist = new Vector2(230f, 270f), bearing = new Vector2(60f, 120f), signedBearing = true,
                turn = new Vector2(-30f, 30f), twa = new Vector2(50f, 150f), wind = new Vector2(6f, 12f),
                aSpeed = new Vector2(4f, 5f), bSpeed = new Vector2(4f, 5f), axis = Axis.Risk,
                test = "A's hull 35%, B's 80%, 250 m; fast: B's rig at 50% (he can get away), slow: A's rig at 75% (he can't): " +
                       "fast — he decides to run within 90 s, slow — he does not" },
            // turnPlanScale: a clean turn against his own turn model
            new Scenario { name = "turn", kind = Kind.Turn, pairs = Ships,
                limit = 60f, dist = new Vector2(1400f, 1600f), bearing = new Vector2(180f, 180f),
                turn = new Vector2(0f, 0f), axis = Axis.Manoeuvre,
                test = "A alone (B passive 1.5 km astern), way 4 / 8 / 11 m/s, ordered through 60° bearing away, 120° luffing up, a tack or a wear: " +
                       "real seconds against his turn model's (LastTurnPlan)" },
            // #133 (the user's battle 2026-12-13): a kiting enemy to windward at 380-450 m out-shoots him with round shot
            new Scenario { name = "kite", kind = Kind.Kite, pairs = Ships,
                limit = 120f, dist = new Vector2(380f, 450f), bearing = new Vector2(35f, 60f), signedBearing = true,
                turn = new Vector2(-10f, 10f), twa = new Vector2(0f, 30f), wind = new Vector2(10f, 14f),
                aSpeed = new Vector2(4f, 6f), bSpeed = new Vector2(4f, 6f), axis = Axis.FireDiscipline,
                test = "B 380-450 m, 35-60° off A's bow and to windward of him (the wind 0-30° further aft than the line to her: A " +
                       "close-hauled to a beam reach, closing), B broadside to the line, both with way; B keeps the range and fires " +
                       "(ShipAI.arenaKite): A fires 2+ broadsides in 120 s" },
            // #152 (the user's battles 2026-12-13/14: the bot 0.46 volleys a minute against his 2.7 — he held 250-410 m,
            // the bot on his beam, firing every reload; the bot sat in Approach 65% of the time). The kite again, nearer
            // and for five minutes: what counts is A's volleys a minute over a whole fight, not the first answer
            new Scenario { name = "player", kind = Kind.Kite, pairs = Ships,
                limit = 300f, dist = new Vector2(280f, 400f), bearing = new Vector2(35f, 60f), signedBearing = true,
                turn = new Vector2(-10f, 10f), twa = new Vector2(0f, 30f), wind = new Vector2(7f, 13f),
                aSpeed = new Vector2(4f, 6f), bSpeed = new Vector2(4f, 6f), axis = Axis.FireDiscipline,
                test = "the kite at 280-400 m for 300 s (B keeps the range, broadside on, and fires: ShipAI.arenaKite): " +
                       "A fires 2+ broadsides; the measure is his volleys a minute against hers" },
            // #133 (the user's battle 2026-12-13): circling, she keeps him on her beam with partial helm; he "never turns enough"
            new Scenario { name = "circle", kind = Kind.Circle, pairs = Ships,
                limit = 90f, dist = new Vector2(250f, 350f), bearing = new Vector2(10f, 30f), signedBearing = true,
                turn = new Vector2(-15f, 15f), twa = new Vector2(45f, 180f), wind = new Vector2(4f, 7f),
                aSpeed = new Vector2(4f, 6f), bSpeed = new Vector2(4f, 6f), axis = Axis.Manoeuvre,
                test = "B 250-350 m on A's beam (10-30° off it, fore or aft), on the opposite course, both with way, light wind 4-7 m/s; " +
                       "B keeps A on her beam at that range with 50-70% helm at most (ShipAI.arenaCircle: they circle), firing as her " +
                       "side bears: A fires within 45 s" },
            // #140 (the audit #139): his own heading choice for a fixed point and his helm — does he under-turn?
            new Scenario { name = "steer", kind = Kind.Steer, pairs = Ships,
                limit = 120f, dist = new Vector2(1400f, 1600f), bearing = new Vector2(180f, 180f),
                turn = new Vector2(0f, 0f), axis = Axis.Manoeuvre,
                test = "A alone (B passive 1.5 km astern), way 4 / 8 / 11 m/s, a point 2.5 km off 30 / 60 / 90 / 120 / 150° off his bow " +
                       "(ShipAI.arenaGoal: his heading choice and helm, all sail), the wind 60°+ off the bow on the other side, never within 55° " +
                       "of the turn: his bow within 5° of the bearing to it within 1.5 × his turn model's time" },
            // #140: a ram appointed (not rolled) on a ship crossing ahead of him — does the stem get there?
            new Scenario { name = "ram", kind = Kind.Ram, pairs = Ships,
                limit = 60f, dist = new Vector2(200f, 320f), bearing = new Vector2(15f, 40f), signedBearing = true,
                turn = new Vector2(0f, 0f), twa = new Vector2(90f, 140f), wind = new Vector2(6f, 10f),
                aSpeed = new Vector2(6f, 9f), bSpeed = new Vector2(3f, 6f), axis = Axis.Aggression,
                test = "B 200-320 m, 15-40° off A's bow, crossing ahead of him (her course 85-95° / 105-120° converging / 60-75° opening " +
                       "across his), passive, 3-6 m/s, helm amidships; A 6-9 m/s, the wind 90-140° off his bow from her side; his ram " +
                       "plan begun at his first rethink (ShipAI.arenaRam): his stem into her within 60 s" },
            // #140: the enemy behind ground — does he get round it, or loop?
            new Scenario { name = "island", kind = Kind.Island, pairs = Ships,
                limit = 240f, dist = new Vector2(500f, 900f), bearing = new Vector2(0f, 0f),
                turn = new Vector2(0f, 0f), twa = new Vector2(60f, 170f), wind = new Vector2(6f, 12f),
                aSpeed = new Vector2(4f, 6f), axis = Axis.Seamanship,
                test = "B stopped (passive) 500-900 m dead ahead of A in open water, ground 200-400 m ahead of A squarely on the line " +
                       "(also 30 m to each side of it); A the ordinary bot at 4-6 m/s: within 400 m of her with a clear line in 240 s, " +
                       "no shore struck" },
        };

        /// <summary>The run's scenarios (null: no -arenaScenario, nothing changes)</summary>
        public static ArenaScenarios Current { get; private set; }

        readonly List<Scenario> list;
        public string Key { get; }

        ArenaScenarios(List<Scenario> list, string key)
        {
            this.list = list;
            Key = key;
            ShipCannons.VolleyFired += OnVolley;
            ShipCollisions.HitShore += OnShore;
            ShipCollisions.Shoal += OnShoal;
            ShipDamage.HitDone += OnHit;
            ShipCollisions.Collided += OnCollided;
            Application.logMessageReceived += OnLog;
        }

        /// <summary>kite: B's balls into A (each ball once, however many parts it went through).</summary>
        void OnHit(ShipDamage ship, CannonballSystem.ShipHit h, int crew, float hp, int guns, int masts)
        {
            if (!Live || (sc.kind != Kind.Kite && sc.kind != Kind.Circle) || a == null || b == null || ship == null || h.exit) return;
            if (TeamOf(ship) != a.Team || !(h.owner is Component oc) || oc == null || TeamOf(oc) != b.Team) return;
            if (h.ball != 0 && kiteHits.Add(((long)h.volley << 32) | (uint)h.ball)) MAdd("bHits");
        }

        /// <summary>-arenaScenario: "all", one name or "a,b"; sets <see cref="Current"/>. Null and an error for an unknown name.</summary>
        public static ArenaScenarios Parse(string spec, out string error)
        {
            error = null;
            var chosen = new List<Scenario>();
            spec = (spec ?? "").Trim();
            if (spec.Length == 0 || spec.Equals("all", System.StringComparison.OrdinalIgnoreCase)) chosen.AddRange(Table);
            else
                foreach (var part in spec.Split(','))
                {
                    string w = part.Trim();
                    var s = System.Array.Find(Table, x => x.name.Equals(w, System.StringComparison.OrdinalIgnoreCase));
                    if (s == null)
                    {
                        var names = new List<string>();
                        foreach (var x in Table) names.Add(x.name);
                        error = $"no scenario \"{w}\" (there are: all, {string.Join(", ", names)})";
                        return null;
                    }
                    if (!chosen.Contains(s)) chosen.Add(s);
                }
            var names2 = new List<string>();
            foreach (var x in chosen) names2.Add(x.name);
            Current = new ArenaScenarios(chosen, string.Join(",", names2));
            Debug.Log($"[Arena] scenarios: {Current.Key} (battle n plays scenario n mod {chosen.Count})");
            return Current;
        }

        // ------------------------------------------------------------------ this battle's instance

        BattleManager battle;
        Scenario sc;
        int n;
        ShipAI a, b;
        bool staged, decided, unstaged, kicked;
        bool? ok;
        float sec = -1f, aFire = -1f, bFire = -1f, holdSince = -1f, savedOpenRadius = -1f, lastT;
        string why = "", note = "", variant = "";
        int beamShots;
        float twaDrawn, windU, pickU, phiU, phiSign, distDrawn, axisValue = float.NaN, windStart, twaStart;
        float aSpeedDrawn, bSpeedDrawn;
        // more draws, the same count every battle: variant, the B rig's mast, the ground search's seed, the axis set, spare
        float varU, mastU, axisU, turnKindU, wayU;
        int searchSeed;
        /// <summary>What the instance measured, in order (index "scenarioM")</summary>
        readonly List<KeyValuePair<string, float>> m = new List<KeyValuePair<string, float>>();
        void M(string key, float v)
        {
            for (int i = 0; i < m.Count; i++) if (m[i].Key == key) { m[i] = new KeyValuePair<string, float>(key, v); return; }
            m.Add(new KeyValuePair<string, float>(key, v));
        }
        float MGet(string key) { foreach (var kv in m) if (kv.Key == key) return kv.Value; return 0f; }
        void MAdd(string key, float v = 1f) => M(key, MGet(key) + v);

        // per-kind state
        string aPrefix;
        int crewB0, crewA0;
        float hullB0, hullA0;
        /// <summary>kite: B's balls that hit A, each once (volley, ball)</summary>
        readonly HashSet<long> kiteHits = new HashSet<long>();
        /// <summary>circle: A's turn onto a firing heading now — its seconds so far, and was a volley fired in it</summary>
        float circleTurn;
        int circleSide = -1, circleVolleysAt;
        static bool IsGrape(AmmoType t) => t != null && t.kind == AmmoKind.Grape;
        float tFirstGrape = -1f, tRun = -1f, tStrike = -1f, groundSince = -1f;
        bool aRoundGround, ordered, sideKnown;
        float headingOrdered, tOrder, planSec = -1f, planDeg, speedAtOrder, turnDeg, h0, firstSign;
        int orderedSign;
        // steer (#140): the point, the side and angle it was off his bow at the order, when he got on its bearing
        Vector3 goalPt;
        int goalSide;
        float tOn = -1f;
        // ram (#140): the plan seen on, when it runs out, its end without contact; the blows; the stem's nearest to her
        bool ramSeen, ramOver;
        float ramUntilSeen, tStem = -1f, tTouch = -1f, stemMin = float.MaxValue;
        string dropWhy;
        // island (#140): the detour side last seen, A's draft line for the clear-line test
        int detourLast;
        float shallowIsl;

        /// <summary>
        /// Before BattleManager.Begin (ArenaRunner, after the pair is picked): which scenario battle n plays, its pair, its
        /// start. Every number it may need is drawn here, the same count every battle, from rStart (the bot seed's).
        /// </summary>
        public void Stage(BattleManager bm, UI.ShipSelectWindow.Entry[] ships, ref int ia, ref int ib, System.Random rStart, int battleNo, bool runPairs)
        {
            battle = bm;
            n = battleNo;
            sc = list[((n % list.Count) + list.Count) % list.Count];
            staged = decided = unstaged = kicked = false;
            ok = null;
            sec = aFire = bFire = holdSince = -1f;
            lastT = 0f;
            why = note = variant = "";
            beamShots = 0;
            axisValue = windStart = twaStart = float.NaN;
            a = b = null;
            m.Clear();
            aPrefix = null;
            tFirstGrape = tRun = tStrike = groundSince = -1f;
            aRoundGround = ordered = sideKnown = false;
            planSec = -1f; planDeg = 0f; firstSign = 0f; orderedSign = 0;
            tOn = -1f; goalSide = 0; goalPt = Vector3.zero;
            ramSeen = ramOver = false; ramUntilSeen = 0f; tStem = tTouch = -1f; stemMin = float.MaxValue; dropWhy = null;
            detourLast = 0; detourOn = false; shallowIsl = -7.5f;
            var r = rStart != null ? new System.Random(rStart.Next()) : new System.Random(unchecked(System.Environment.TickCount * 31 + n * 7919));
            float U() => (float)r.NextDouble();
            float pairU = U(), distU = U(), bearU = U(), bearSign = U() < 0.5f ? -1f : 1f, turnU = U(), twaU = U(), twaSign = U() < 0.5f ? -1f : 1f;
            windU = U(); pickU = U(); phiU = U(); phiSign = U() < 0.5f ? -1f : 1f;
            varU = U(); mastU = U(); axisU = U(); turnKindU = U(); wayU = U();
            float aSpU = U(), bSpU = U(), twaU2 = U();
            searchSeed = r.Next();

            // The pair
            if (!string.IsNullOrEmpty(sc.pairs)) PickPair(ships, sc.pairs, pairU, ref ia, ref ib);
            else if (!runPairs) ib = ia;   // mirror unless the run names its pairs

            // The start (BattleManager.Begin places B from these when randomStart is off)
            float bearing = Mathf.Lerp(sc.bearing.x, sc.bearing.y, bearU) * (sc.signedBearing ? bearSign : 1f);
            float side = sc.signedBearing ? bearSign : 1f;
            bm.randomStart = false;
            bm.enemyDistance = distDrawn = Mathf.Lerp(sc.dist.x, sc.dist.y, distU);
            bm.startBearing = bearing;
            bm.startTurn = Mathf.Lerp(sc.turn.x, sc.turn.y, turnU);
            twaDrawn = Mathf.Lerp(sc.twa.x, sc.twa.y, twaU) * twaSign;
            aSpeedDrawn = sc.aSpeed.y > 0f ? Mathf.Lerp(sc.aSpeed.x, sc.aSpeed.y, aSpU) : 0f;
            bSpeedDrawn = sc.bSpeed.y > 0f ? Mathf.Lerp(sc.bSpeed.x, sc.bSpeed.y, bSpU) : 0f;
            var isl = World.IslandMap.Instance;
            switch (sc.kind)
            {
                case Kind.SternRake:
                    // B on the line A→B, sailing away along it (A on her keel line astern, ±15°)
                    bm.startTurn = bearing + Mathf.Lerp(sc.turn.x, sc.turn.y, turnU);
                    break;
                case Kind.Grape:
                    // B converging: her heading turned toward A
                    bm.startTurn = -side * Mathf.Lerp(sc.turn.x, sc.turn.y, turnU);
                    break;
                case Kind.VolleyTurn:
                {
                    // the turn that brings the side toward her to bear; the wind from the firing heading (positive: from the
                    // side he turns toward): a third 41-48° (by the no-go limit), else 70-110° that side or 130-150° the other
                    turnDeg = Mathf.Abs(bearing) - 90f;
                    bool near = varU < 1f / 3f;
                    float twaF = near ? Mathf.Lerp(41f, 48f, twaU) : (twaU2 < 0.5f ? Mathf.Lerp(70f, 110f, twaU) : -Mathf.Lerp(130f, 150f, twaU));
                    twaDrawn = Mathf.DeltaAngle(0f, side * (twaF + turnDeg));
                    variant = near ? "near no-go" : "clear";
                    M("turnDeg", turnDeg); M("twaFire", twaF);
                    break;
                }
                case Kind.Losing:
                    variant = varU < 0.5f ? "fast" : "slow";
                    break;
                case Kind.Kite:
                    // A closing on her (she 35-60° off his bow, no side bearing yet), the wind 0-30° further aft than the
                    // line to her (B to windward; A close-hauled to a beam reach); B broadside to the line (± 10°), her
                    // heading turned on away from A's course
                    twaDrawn = Mathf.DeltaAngle(0f, bearing + side * Mathf.Lerp(sc.twa.x, sc.twa.y, twaU));
                    bm.startTurn = bearing + side * (90f + Mathf.Lerp(sc.turn.x, sc.turn.y, turnU));
                    break;
                case Kind.Circle:
                    // B 10-30° fore or aft of A's beam (no side of his bears yet), on the opposite course (± 15°): passing,
                    // the line between them turns, she turns with it and they circle; the wind from anywhere but his bow
                    bm.startBearing = side * (90f + (varU < 0.5f ? -1f : 1f) * Mathf.Lerp(sc.bearing.x, sc.bearing.y, bearU));
                    bm.startTurn = 180f + Mathf.Lerp(sc.turn.x, sc.turn.y, turnU);
                    variant = varU < 0.5f ? "fore" : "aft";
                    break;
                case Kind.GroundAhead:
                    variant = varU < 0.5f ? "run" : "still";
                    // Placed for real once the map is down (Staged); here only out of the way, astern
                    bm.enemyDistance = 450f; bm.startBearing = 180f; bm.startTurn = 0f;
                    if (isl != null) { savedOpenRadius = isl.openRadius; isl.openRadius = 60f; }
                    break;
                case Kind.Turn:
                {
                    // 0: 60° bearing away from 70-90°; 1: 120° luffing up from 165-175°; 2: a tack from 48-55° to the same
                    // on the other tack; 3: a wear from 125-140° to the same on the other gybe
                    int kind = Mathf.Min((int)(turnKindU * 4f), 3), way = Mathf.Min((int)(wayU * 3f), 2);
                    float[] ways = { 4f, 8f, 11f };
                    aSpeedDrawn = ways[way];
                    Vector2[] winds = { new Vector2(4f, 6f), new Vector2(8f, 10f), new Vector2(12f, 15f) };
                    windOverride = winds[way];
                    float twa0;
                    switch (kind)
                    {
                        case 0: twa0 = Mathf.Lerp(70f, 90f, twaU); turnDeg = 60f; variant = "60 away"; break;
                        // 2026-12-12: was 120° bearing away from 45-60° — the end near dead downwind, and he took it the
                        // long way (240° through the wind) in 2 of 2 of the smoke run: not a clean turn
                        case 1: twa0 = Mathf.Lerp(165f, 175f, twaU); turnDeg = 120f; variant = "120 up"; break;
                        case 2: twa0 = Mathf.Lerp(48f, 55f, twaU); turnDeg = 2f * twa0; variant = "tack"; break;
                        default: twa0 = Mathf.Lerp(125f, 140f, twaU); turnDeg = 2f * (180f - twa0); variant = "wear"; break;
                    }
                    variant += $" {ways[way]:F0} m/s";
                    twaDrawn = twa0 * twaSign;
                    // signed heading change: bearing away turns the bow from the wind (wind from starboard = positive twa:
                    // to port, negative); a tack turns into it
                    orderedSign = kind == 1 || kind == 2 ? (int)twaSign : -(int)twaSign;
                    M("turnDeg", turnDeg); M("way", ways[way]); M("twa0", twa0);
                    // room to turn: the map's spot wants this much open water round her
                    if (isl != null) { savedOpenRadius = isl.openRadius; isl.openRadius = 450f; }
                    break;
                }
                case Kind.Steer:
                {
                    // the point 30 / 60 / 90 / 120 / 150° off his bow, either side (bearSign); the way as "turn"; the wind
                    // 60° … (300° − the angle) round from the bow on the other side: never within 55° of the bow, the point
                    // or any heading between them (heading choice and helm, not a tack)
                    int ang = Mathf.Min((int)(turnKindU * 5f), 4), way = Mathf.Min((int)(wayU * 3f), 2);
                    float[] ways = { 4f, 8f, 11f };
                    aSpeedDrawn = ways[way];
                    Vector2[] winds = { new Vector2(4f, 6f), new Vector2(8f, 10f), new Vector2(12f, 15f) };
                    windOverride = winds[way];
                    turnDeg = 30f + 30f * ang;
                    goalSide = bearSign > 0f ? 1 : -1;
                    float off = Mathf.Lerp(60f, 300f - turnDeg, twaU);
                    twaDrawn = Mathf.DeltaAngle(0f, -goalSide * off);
                    variant = $"{turnDeg:F0}° {ways[way]:F0} m/s";
                    M("goalDeg", turnDeg); M("way", ways[way]); M("windOff", off);
                    if (isl != null) { savedOpenRadius = isl.openRadius; isl.openRadius = 450f; }
                    break;
                }
                case Kind.Ram:
                {
                    // B crossing ahead of him, from the side she is on to the other: square, converging (her course turned
                    // back toward him) or opening; the wind from her side, 90-140° off his bow (his lead course sailable)
                    float cross = varU < 1f / 3f ? Mathf.Lerp(85f, 95f, turnU) : varU < 2f / 3f ? Mathf.Lerp(105f, 120f, turnU) : Mathf.Lerp(60f, 75f, turnU);
                    variant = varU < 1f / 3f ? "square" : varU < 2f / 3f ? "converging" : "opening";
                    bm.startTurn = -side * cross;
                    twaDrawn = side * Mathf.Lerp(sc.twa.x, sc.twa.y, twaU);
                    M("cross", cross); M("bearing0", Mathf.Abs(bearing));
                    break;
                }
                case Kind.Island:
                    // Placed for real once the map is down (Staged), as "ground"
                    bm.enemyDistance = 450f; bm.startBearing = 180f; bm.startTurn = 0f;
                    if (isl != null) { savedOpenRadius = isl.openRadius; isl.openRadius = 60f; }
                    break;
            }
            if (sc.kind != Kind.Turn && sc.kind != Kind.Steer) windOverride = sc.wind;
            bm.timeLimit = sc.limit + 0.5f;   // BattleManager's time out ends it if the verdict somehow does not
        }

        Vector2 windOverride;

        /// <summary>After the captains are drawn (ArenaRunner), before Begin: an axis the scenario sets on a copy of A's captain.</summary>
        public void Captains(BattleManager bm)
        {
            if (sc == null || bm == null || sc.kind != Kind.Grape) return;
            // grape: a captain who likes it close — his Range axis 0-0.2 (his own range ~130-200 m, M6.12.4)
            var c = bm.ownCaptain != null ? bm.ownCaptain.Clone() : CaptainLibrary.Random(new System.Random(searchSeed), true);
            c[Axis.Range] = 0.2f * axisU;
            bm.ownCaptain = c;
            M("rangeAxis", c[Axis.Range]);
        }

        /// <summary>After BattleManager.Begin (the ships placed, the weather drawn, the captains taken): the wind, the ground, damage, loads.</summary>
        public void Staged(ShipAI own, ShipAI foe)
        {
            if (sc == null || battle == null) return;
            a = own; b = foe;
            var isl = World.IslandMap.Instance;
            if (savedOpenRadius >= 0f && isl != null) { isl.openRadius = savedOpenRadius; savedOpenRadius = -1f; }
            if (a == null || b == null) { Unstaged("no ships"); return; }
            a.arenaHeading = b.arenaHeading = float.NaN;
            a.arenaKite = b.arenaKite = float.NaN;
            a.arenaCircle = b.arenaCircle = float.NaN;
            a.arenaCircleHelm = b.arenaCircleHelm = 1f;
            a.arenaGoal = b.arenaGoal = new Vector3(float.NaN, 0f, 0f);
            a.arenaRam = b.arenaRam = false;
            if (sc.kind == Kind.Kite) b.arenaKite = distDrawn;   // B keeps the range drawn and fires (#133)
            if (sc.kind == Kind.Circle)
            {
                // B circles him at the range drawn with 50-70% helm at most (the user: he never put the helm hard over)
                b.arenaCircle = distDrawn;
                b.arenaCircleHelm = Mathf.Lerp(0.5f, 0.7f, mastU);
                b.arenaCircleSide = 0;
                M("bHelmCap", b.arenaCircleHelm);
            }
            aPrefix = $"[AI] {a.name}: ";
            if (sc.kind == Kind.GroundAhead && !PlaceAtGround(isl)) return;
            if (sc.kind == Kind.Island && !PlaceBehindGround(isl)) return;

            // The wind: from twaDrawn off A's bow (positive = from starboard, as WindSystem.SignedTrueWindAngle)
            var wind = WindSystem.Instance;
            Vector3 bow = Bow(a);
            if (wind != null)
            {
                Vector3 toward = -(Quaternion.AngleAxis(twaDrawn, Vector3.up) * bow);
                float speed = wind.baseSpeed;
                if (windOverride.y > 0f && (speed < windOverride.x || speed > windOverride.y)) speed = Mathf.Lerp(windOverride.x, windOverride.y, windU);
                wind.SetBase(Mathf.Atan2(toward.x, toward.z) * Mathf.Rad2Deg, speed);
                windStart = speed;
                twaStart = wind.SignedTrueWindAngle(bow);
            }

            if (sc.kind == Kind.Turn || sc.kind == Kind.Steer)
            {
                b.passive = true;   // B sails nowhere: the turn is A's alone
                // the wind whose polar speed at her start angle is the way asked (all sail), so the way holds until the order
                var helmA = a.Team != null ? a.Team.Helm : null;
                if (wind != null && helmA != null)
                {
                    float want = aSpeedDrawn, best = 1f, bestErr = float.MaxValue;
                    for (float w = 1f; w <= 25f; w += 0.25f)
                    {
                        float err = Mathf.Abs(helmA.PolarSpeed(Mathf.Abs(twaDrawn), w) - want);
                        if (err < bestErr) { bestErr = err; best = w; }
                    }
                    wind.SetBase(wind.baseDirection, best);
                    windStart = best;
                    M("polarWay", helmA.PolarSpeed(Mathf.Abs(twaDrawn), best));
                }
            }
            if (sc.kind == Kind.Ram || sc.kind == Kind.Island)
            {
                // B: no mind of her own — helm amidships, her sail held (ram: the tier nearest the way drawn at her wind
                // angle, she sails a steady course across his; island: none, she lies stopped)
                b.passive = true;
                bIdleSail0 = b.idleSail;   // the ships are kept from battle to battle: put back at the verdict (RestoreB)
                b.idleSail = 0f;
                var helmB = b.Team != null ? b.Team.Helm : null;
                if (sc.kind == Kind.Ram && wind != null && helmB != null)
                {
                    float full = Mathf.Max(helmB.PolarSpeed(wind.TrueWindAngle(Bow(b)), wind.Speed), 0.1f);
                    float tier = Mathf.Clamp(Mathf.Round(bSpeedDrawn / full * 3f), 1f, 3f) / 3f;
                    b.idleSail = tier;
                    M("bSail", tier); M("bTwa", wind.TrueWindAngle(Bow(b))); M("bPolar", full);
                }
            }
            if (a.Captain != null) axisValue = a.Captain[sc.axis];
            staged = true;
        }

        /// <summary>
        /// Damage and loads, at the battle's first live frame (Kick): ShipDamage makes its masts' sections in Start, a frame
        /// after the ship wakes in Begin — set in Staged they were lost (2026-12-12, first smoke run: sail power stayed 1).
        /// </summary>
        void StageDamage()
        {
            var da = a.Team != null ? a.Team.Damage : a.GetComponent<ShipDamage>();
            var db = b.Team != null ? b.Team.Damage : b.GetComponent<ShipDamage>();
            var ca = a.Team != null && a.Team.Helm != null ? a.Team.Helm.Cannons : a.GetComponent<ShipCannons>();
            Vector3 toB = Flat(b.transform.position - a.transform.position);
            switch (sc.kind)
            {
                case Kind.Cripple:
                    if (db == null || ca == null || db.MastCount == 0) { Unstaged("no damage model or guns"); return; }
                    {
                        int down = Mathf.Min((int)(mastU * db.MastCount), db.MastCount - 1);
                        // the rest at the health that leaves her rig at 0.3 of whole on average (3 masts: 0.45)
                        float rest = db.MastCount > 1 ? Mathf.Clamp01(0.3f * db.MastCount / (db.MastCount - 1)) : 0.3f;
                        db.BreakRigForScenario(rest, down, -toB.normalized * 10f + Vector3.up * 5f);
                        // chain in A's side away from her, round in the side toward her
                        var far = Vector3.Dot(toB, Vector3.Cross(Vector3.up, Bow(a))) > 0f ? Broadside.Port : Broadside.Starboard;
                        ca.LoadForScenario(far, (int)AmmoKind.Chain);
                        M("herSail0", db.SailPower);
                        note = $"mast {down} down, the rest {rest * 100f:F0}%, chain in the {far} side";
                    }
                    break;
                case Kind.Losing:
                    if (da == null || db == null) { Unstaged("no damage model"); return; }
                    da.DamageHull(da.hullHPMax * 0.65f, "arena scenario", false);
                    db.DamageHull(db.hullHPMax * 0.2f, "arena scenario", false);
                    if (variant == "fast") db.BreakRigForScenario(0.5f, -1, Vector3.zero);
                    else da.BreakRigForScenario(0.75f, -1, Vector3.zero);
                    M("ourSail", da.SailPower); M("herSail", db.SailPower);
                    if (a.Captain != null)
                    {
                        var cap = a.Captain;
                        // His leaning to run (ShipAI.RunLean, M6.11.2): 15-85% by max(fear, battle sense) 0.5 → 0.9
                        M("runLean", Captain.LeanOfMix(Mathf.InverseLerp(0.5f, 0.9f, Mathf.Max(cap.Fear, cap.BattleSense))));
                    }
                    break;
            }
            if (sc.kind == Kind.Losing || sc.kind == Kind.Cripple)
            {
                if (da != null) M("ourHull0", da.HullHealth);
                if (db != null) M("herHull0", db.HullHealth);
            }
        }

        void Unstaged(string reason)
        {
            unstaged = decided = true;
            ok = null;
            sec = 0f;
            why = "unstaged: " + reason;
            if (battle != null) battle.timeLimit = 0.001f;
            BattleRecorder.Instance?.Raw("scenario", VerdictJson());
        }

        /// <summary>
        /// Ground scenario: a spot searched on the whole map (up to 800 points from the instance's own seed) — "run": deep
        /// open water for A (60 m round), ground above her keel + 1.5 m first met 150-250 m out on a heading, B 450-550 m
        /// off within 15° of it in open deep water (70 m round) and the straight line to her crossing that ground; "still":
        /// A afloat (her draft + 3 m under her, + 1 m 25 m round), the ground 40-80 m dead ahead, B 280-320 m off 90-150°
        /// either side across clear water. Both ships are moved there (A's bow on the heading, B broadside to the line in
        /// "still", sailing on away from A in "run"). False (and the instance unstaged) if the map has no such place.
        /// </summary>
        bool PlaceAtGround(World.IslandMap isl)
        {
            if (isl == null || isl.Map == null) { Unstaged("no map"); return false; }
            var hullA = a.Team != null ? a.Team.Hull : a.GetComponent<ShipHull>();
            var hullB = b.Team != null ? b.Team.Hull : b.GetComponent<ShipHull>();
            float draftA = hullA != null ? hullA.Draft : 6f, draftB = hullB != null ? hullB.Draft : 6f;
            float shallowA = -(draftA + 1.5f), deepA = -(draftA + 3f), floatA = -(draftA + 1f), deepB = -(draftB + 3f);
            bool still = variant == "still";
            var rs = new System.Random(searchSeed);
            float R() => (float)rs.NextDouble();
            float half = isl.Map.size * 0.5f * 0.85f;
            Vector3 c = isl.Offset;
            for (int tries = 0; tries < 800; tries++)
            {
                Vector3 p = new Vector3(c.x + (R() * 2f - 1f) * half, a.transform.position.y, c.z + (R() * 2f - 1f) * half);
                float th0 = R() * 360f, distB = still ? Mathf.Lerp(280f, 320f, R()) : Mathf.Lerp(sc.dist.x, sc.dist.y, R());
                float phi = (still ? Mathf.Lerp(90f, 150f, R()) : Mathf.Lerp(sc.bearing.x, sc.bearing.y, R())) * (R() < 0.5f ? -1f : 1f);
                if (still ? !Afloat(isl, p, deepA, floatA, 25f) : !Open(isl, p, deepA, 60f)) continue;
                for (int k = 0; k < 36; k++)
                {
                    Vector3 dir = Quaternion.AngleAxis(th0 + k * 10f, Vector3.up) * Vector3.forward;
                    float g = FirstGround(isl, p, dir, shallowA, still ? 100f : 260f, still ? 8f : 20f);
                    if (still ? (g < 40f || g > 80f) : (g < 150f || g > 250f)) continue;
                    foreach (float tryPhi in new[] { phi, -phi })
                    {
                        Vector3 dirB = Quaternion.AngleAxis(tryPhi, Vector3.up) * dir;
                        Vector3 at = p + dirB * distB;
                        if (!Open(isl, at, deepB, 70f)) continue;
                        float gLine = FirstGround(isl, p, dirB, shallowA, distB - 60f, 8f);
                        if (still ? gLine < float.MaxValue : gLine > distB - 60f) continue;   // still: clear water to her; run: ground on the way
                        Turn(a, p, dir);
                        at.y = b.transform.position.y;
                        Turn(b, at, still ? Quaternion.AngleAxis(R() < 0.5f ? 90f : -90f, Vector3.up) * dirB : dirB);
                        M("groundAhead", g); M("distB", distB); M("tries", tries + 1);
                        note = $"ground {g:F0} m ahead, B {distB:F0} m off {tryPhi:F0}°";
                        return true;
                    }
                }
            }
            Unstaged($"no {variant} spot on this map");
            return false;
        }

        /// <summary>
        /// Island scenario (#140): a spot searched on the whole map (up to 800 points from the instance's own seed) — A in
        /// deep open water (60 m round), B 500-900 m off on a heading in deep open water (70 m round), the ground above A's
        /// keel + 1.5 m first met 200-400 m out on the line to her, and on the lines 30 m to either side of it too (a
        /// straight course strikes it, not a corner of it). A's bow on the line, B broadside to it. False (unstaged) if the
        /// map has no such place.
        /// </summary>
        bool PlaceBehindGround(World.IslandMap isl)
        {
            if (isl == null || isl.Map == null) { Unstaged("no map"); return false; }
            var hullA = a.Team != null ? a.Team.Hull : a.GetComponent<ShipHull>();
            var hullB = b.Team != null ? b.Team.Hull : b.GetComponent<ShipHull>();
            float draftA = hullA != null ? hullA.Draft : 6f, draftB = hullB != null ? hullB.Draft : 6f;
            float shallowA = -(draftA + 1.5f), deepA = -(draftA + 3f), deepB = -(draftB + 3f);
            shallowIsl = shallowA;
            var rs = new System.Random(searchSeed);
            float R() => (float)rs.NextDouble();
            float half = isl.Map.size * 0.5f * 0.85f;
            Vector3 c = isl.Offset;
            for (int tries = 0; tries < 800; tries++)
            {
                Vector3 p = new Vector3(c.x + (R() * 2f - 1f) * half, a.transform.position.y, c.z + (R() * 2f - 1f) * half);
                float th0 = R() * 360f, distB = Mathf.Lerp(sc.dist.x, sc.dist.y, R());
                if (!Open(isl, p, deepA, 60f)) continue;
                for (int k = 0; k < 36; k++)
                {
                    Vector3 dir = Quaternion.AngleAxis(th0 + k * 10f, Vector3.up) * Vector3.forward;
                    float g = FirstGround(isl, p, dir, shallowA, 410f, 20f);
                    if (g < 200f || g > 400f) continue;
                    Vector3 at = p + dir * distB;
                    if (!Open(isl, at, deepB, 70f)) continue;
                    Vector3 across = Vector3.Cross(Vector3.up, dir);
                    if (FirstGround(isl, p + across * 30f, dir, shallowA, distB - 70f, 20f) > distB - 70f
                        || FirstGround(isl, p - across * 30f, dir, shallowA, distB - 70f, 20f) > distB - 70f) continue;
                    Turn(a, p, dir);
                    at.y = b.transform.position.y;
                    Turn(b, at, R() < 0.5f ? across : -across);
                    M("groundAhead", g); M("distB", distB); M("tries", tries + 1);
                    note = $"ground {g:F0} m ahead, B {distB:F0} m off";
                    return true;
                }
            }
            Unstaged("no spot with ground between on this map");
            return false;
        }

        /// <summary>Metres along dir to the first point with ground above <paramref name="above"/> (no map there: water); MaxValue if none.</summary>
        static float FirstGround(World.IslandMap isl, Vector3 from, Vector3 dir, float above, float max, float from0 = 20f)
        {
            for (float d = from0; d <= max; d += 8f)
                if (isl.GroundAt(from + dir * d, out float g) && g > above) return d;
            return float.MaxValue;
        }

        static bool Open(World.IslandMap isl, Vector3 at, float deeper, float radius)
        {
            if (!isl.GroundAt(at, out float g) || g > deeper) return false;
            for (int i = 0; i < 8; i++)
            {
                Vector3 q = at + Quaternion.AngleAxis(i * 45f, Vector3.up) * Vector3.forward * radius;
                if (isl.GroundAt(q, out g) && g > deeper) return false;
            }
            return true;
        }

        /// <summary>Deep enough under her and afloat in a ring round her (a ship lying near a shoal).</summary>
        static bool Afloat(World.IslandMap isl, Vector3 at, float under, float ring, float radius)
        {
            if (!isl.GroundAt(at, out float g) || g > under) return false;
            for (int i = 0; i < 8; i++)
            {
                Vector3 q = at + Quaternion.AngleAxis(i * 45f, Vector3.up) * Vector3.forward * radius;
                if (isl.GroundAt(q, out g) && g > ring) return false;
            }
            return true;
        }

        /// <summary>A ship moved and turned so that her bow points along <paramref name="heading"/> (still in the loading pause).</summary>
        static void Turn(ShipAI ship, Vector3 position, Vector3 heading)
        {
            float delta = Vector3.SignedAngle(Bow(ship), heading, Vector3.up);
            var rot = Quaternion.AngleAxis(delta, Vector3.up) * ship.transform.rotation;
            ship.transform.SetPositionAndRotation(position, rot);
            var rb = ship.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.position = position; rb.rotation = rot;
                rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
            }
            var d = ship.GetComponent<ShipDamage>();
            if (d != null) d.SetHome(position, rot);
        }

        static Vector3 Bow(ShipAI ship)
        {
            Vector3 v = ship.Team != null && ship.Team.Helm != null ? ship.Team.Helm.Bow : ship.transform.forward;
            v.y = 0f;
            return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward;
        }

        static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }
        static float HeadingOf(Vector3 v) => Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;

        float Now => battle != null ? Time.time - battle.StartedAt : 0f;
        bool Live => staged && !decided && battle != null && !BattleManager.Loading;
        float Dist => a != null && b != null ? Flat(b.transform.position - a.transform.position).magnitude : 0f;
        /// <summary>Where A is seen from B's bow, 0 = dead ahead of her, 180 = dead astern</summary>
        float Aspect => Vector3.Angle(Bow(b), Flat(a.transform.position - b.transform.position));

        /// <summary>The way given at second 0 (the battle's first live frame): along each bow; what the ships start the measuring with.</summary>
        void Kick(float t)
        {
            kicked = true;
            lastT = t;
            StageDamage();
            if (decided) return;
            // the counts start at 0 (a count never raised is a 0 in the means, not a missing key)
            M("volleys", 0f);
            switch (sc.kind)
            {
                case Kind.Grape: M("nearVolleys", 0f); M("nearGrape", 0f); break;
                case Kind.Cripple: M("chainVolleys", 0f); M("rakeVolleys", 0f); M("deadArcSec", 0f); break;
                case Kind.SternRake: M("deadArcSec", 0f); break;
                case Kind.VolleyTurn: M("drops", 0f); M("commits", 0f); break;
                case Kind.Losing: M("runRolls", 0f); break;
                case Kind.GroundAhead: M("roundGroundSec", 0f); break;
                case Kind.Kite:
                    M("bVolleys", 0f); M("bHits", 0f); M("grapeFarSec", 0f); M("bandSec", 0f); M("nearSec", 0f);
                    M("returnFire", 0f); M("angleOff", 0f); M("grapeBarred", 0f);
                    M("settles", 0f); M("turnBig", 0f); M("broadsideSec", 0f);
                    kiteHits.Clear();
                    break;
                case Kind.Circle:
                    M("bVolleys", 0f); M("bHits", 0f); M("bandSec", 0f); M("turnSec", 0f); M("turnDrySec", 0f);
                    M("outArcSum", 0f); M("helmSum", 0f); M("helmAllSum", 0f); M("bRateSum", 0f); M("bBeamOffSum", 0f); M("bHelmSum", 0f); M("helmFullSec", 0f); M("helmErrSum", 0f); M("planLeadSum", 0f); M("planClock", 0f);
                    M("helmTrack", 0f); M("gaveUp", 0f); M("drops", 0f);
                    kiteHits.Clear();
                    circleTurn = 0f; circleSide = -1; circleVolleysAt = 0;
                    break;
                case Kind.Steer:
                    M("turnSec", 0f); M("helmSum", 0f); M("againstSec", 0f); M("rateSum", 0f); M("lagSum", 0f); M("overshoot", 0f);
                    break;
                case Kind.Ram:
                    M("stemHit", 0f); M("anyTouch", 0f); M("dropped", 0f); M("aimFrozenSec", 0f); M("ramModeSec", 0f); M("planSec", 0f); M("bowGateNotes", 0f);
                    a.arenaRam = true;   // the plan begins at his next rethink, as on a "yes"
                    break;
                case Kind.Island:
                    M("shoreHit", 0f); M("sideFlips", 0f); M("detours", 0f); M("detourSec", 0f); M("roundSec", 0f);
                    break;
            }
            foreach (var (ship, v) in new[] { (a, aSpeedDrawn), (b, bSpeedDrawn) })
                if (v > 0f && ship.TryGetComponent<Rigidbody>(out var rb)) rb.linearVelocity = Bow(ship) * v;
            var da = a.Team != null ? a.Team.Damage : null;
            var db = b.Team != null ? b.Team.Damage : null;
            crewA0 = da != null ? da.Crew : 0;
            crewB0 = db != null ? db.Crew : 0;
            hullB0 = db != null ? db.HullHealth : 1f;
            hullA0 = da != null ? da.HullHealth : 1f;
            h0 = HeadingOf(Bow(a));
            M("dist0", Dist);
            if (sc.kind == Kind.SternRake || sc.kind == Kind.Cripple) M("aspect0", Aspect);
        }

        /// <summary>Every frame of the battle (ArenaRunner's loop): the tests that watch, and the time limit.</summary>
        public void Tick()
        {
            if (!Live || a == null || b == null) return;
            float t = Now;
            if (!kicked) { Kick(t); if (decided) return; }
            float dt = Mathf.Max(t - lastT, 0f);
            lastT = t;
            switch (sc.kind)
            {
                case Kind.Circle: CircleTick(dt); break;
                case Kind.AsternRun:
                {
                    Vector3 to = Flat(b.transform.position - a.transform.position);
                    float bearing = Mathf.Abs(Vector3.SignedAngle(Bow(a), to, Vector3.up));
                    if (bearing <= 100f) { if (holdSince < 0f) holdSince = t; else if (t - holdSince >= 3f) { Decide(true, "turned to fight", t); return; } }
                    else holdSince = -1f;
                    break;
                }
                case Kind.SternRake:
                case Kind.Cripple:
                {
                    float asp = Aspect;
                    if ((asp > 150f || asp < 30f) && Dist < 400f) MAdd("deadArcSec", dt);
                    break;
                }
                case Kind.Losing:
                    if (a.CurrentMode == ShipAI.Mode.Retreat && tRun < 0f)
                    {
                        tRun = t;
                        M("runAt", t);
                        bool want = variant == "fast";
                        Decide(want, "ran", t, $"mode Retreat at {t:F0} s");
                        return;
                    }
                    break;
                case Kind.GroundAhead:
                    if (aRoundGround) MAdd("roundGroundSec", dt);
                    break;
                case Kind.Turn:
                    TurnTick(t);
                    if (decided) return;
                    break;
                case Kind.Steer:
                    SteerTick(t, dt);
                    if (decided) return;
                    break;
                case Kind.Ram:
                    RamTick(t, dt);
                    if (decided) return;
                    break;
                case Kind.Island:
                    IslandTick(t, dt);
                    if (decided) return;
                    break;
                case Kind.Kite:
                {
                    float d = Dist;
                    if (d >= 350f && d <= 480f) MAdd("bandSec", dt);
                    else if (d < 350f) MAdd("nearSec", dt);
                    if (a.CurrentMode == ShipAI.Mode.Broadside) MAdd("broadsideSec", dt);
                    // A's grape in a side while she is beyond 1.3 × his grape's reach (#133; GrapeOutOfReach rejected 2026-12-14, the measure stays)
                    var ca = a.Team != null && a.Team.Helm != null ? a.Team.Helm.Cannons : null;
                    if (ca != null)
                    {
                        var g = ca.Ammo((int)AmmoKind.Grape);
                        bool grape = IsGrape(ca.LoadedAmmo(Broadside.Port)) || IsGrape(ca.LoadedAmmo(Broadside.Starboard));
                        if (grape && g != null && d > ca.Reach(g) * 1.3f) MAdd("grapeFarSec", dt);
                    }
                    break;
                }
            }
            if (t < sc.limit) return;
            Finish(t);
        }

        /// <summary>
        /// The "circle" scenario, every frame: the range band (200-400 m), B's circling (her |turn rate|, how far A is off
        /// her beam), A's helm, and his turns onto a firing heading — seconds, |out of arc| of her (beyond the guns'
        /// traverse), |helm| and the share of it hard over, and the seconds of turns that ended without a volley ("dry").
        /// </summary>
        void CircleTick(float dt)
        {
            float d = Dist;
            if (d >= 200f && d <= 400f) MAdd("bandSec", dt);
            var rbB = b.GetComponent<Rigidbody>();
            if (rbB != null) MAdd("bRateSum", Mathf.Abs(rbB.angularVelocity.y * Mathf.Rad2Deg) * dt);
            var helmB = b.Team != null ? b.Team.Helm : null;
            if (helmB != null) MAdd("bHelmSum", Mathf.Abs(helmB.HelmOrder) * dt);
            Vector3 toA = Flat(a.transform.position - b.transform.position);
            MAdd("bBeamOffSum", Mathf.Abs(Vector3.Angle(Bow(b), toA) - 90f) * dt);
            var helmA = a.Team != null ? a.Team.Helm : null;
            float helmAbs = helmA != null ? Mathf.Abs(helmA.HelmOrder) : 0f;
            MAdd("helmAllSum", helmAbs * dt);
            int side = a.VolleyTurnSide;
            int vols = (int)MGet("volleys");
            if (side != circleSide || vols != circleVolleysAt)
            {
                // a turn ended (side changed or dropped) without a volley in it: dry
                if (circleSide >= 0 && vols == circleVolleysAt) MAdd("turnDrySec", circleTurn);
                circleTurn = 0f; circleSide = side; circleVolleysAt = vols;
            }
            if (side < 0) return;
            circleTurn += dt;
            MAdd("turnSec", dt);
            MAdd("helmSum", helmAbs * dt);
            if (helmAbs >= 0.95f) MAdd("helmFullSec", dt);   // hard over: the turn is all he has, not the helm's lag
            var ca = helmA != null ? helmA.Cannons : null;
            float limit = ca != null ? ca.TraverseLimit : 6f;
            float beam = HeadingOf(Bow(a)) + (side == (int)Broadside.Starboard ? 90f : -90f);
            float off = Mathf.Abs(Mathf.DeltaAngle(beam, HeadingOf(Flat(b.transform.position - a.transform.position))));
            MAdd("outArcSum", Mathf.Max(0f, off - limit) * dt);
            // where the off-arc comes from: his heading short of the firing heading he wants (the helm), and that heading's
            // own lead on the line to her now (the plan)
            MAdd("helmErrSum", Mathf.Abs(Mathf.DeltaAngle(HeadingOf(Bow(a)), a.WantedHeading)) * dt);
            float beamWanted = a.WantedHeading + (side == (int)Broadside.Starboard ? 90f : -90f);
            MAdd("planLeadSum", Mathf.Abs(Mathf.DeltaAngle(beamWanted, HeadingOf(Flat(b.transform.position - a.transform.position)))) * dt);
        }

        /// <summary>The "turn" scenario: 3 s holding her heading with the way given, then the heading ordered; done within 3° of it.</summary>
        void TurnTick(float t)
        {
            float hNow = HeadingOf(Bow(a));
            if (!ordered)
            {
                a.arenaHeading = h0;
                // 3 s at least, then as soon as her way is within 0.5 m/s of the asked (12 s at most)
                float v = a.Team != null && a.Team.Helm != null ? a.Team.Helm.Speed : 0f;
                if (t < 3f || (t < 12f && Mathf.Abs(v - aSpeedDrawn) > 0.5f)) return;
                ordered = true;
                tOrder = t;
                headingOrdered = Mathf.Repeat(h0 + orderedSign * turnDeg, 360f);
                a.arenaHeading = headingOrdered;
                speedAtOrder = a.Team != null && a.Team.Helm != null ? a.Team.Helm.Speed : 0f;
                M("speedAtOrder", speedAtOrder);
                M("staleplan", a.LastTurnPlan);
                return;
            }
            // his model's seconds for this turn: the first plan made after the order for about these degrees (either way round)
            if (planSec < 0f && t > tOrder && a.LastTurnPlan > 0f
                && (Mathf.Abs(a.LastTurnPlanDeg - turnDeg) <= 25f || Mathf.Abs(a.LastTurnPlanDeg - (360f - turnDeg)) <= 25f))
            {
                planSec = a.LastTurnPlan; planDeg = a.LastTurnPlanDeg;
                M("plan", planSec); M("planDeg", planDeg);
            }
            float turned = Mathf.DeltaAngle(h0, hNow);
            if (!sideKnown && Mathf.Abs(turned) > 5f) { sideKnown = true; firstSign = Mathf.Sign(turned); M("longWay", firstSign == orderedSign ? 0f : 1f); }
            if (Mathf.Abs(Mathf.DeltaAngle(hNow, headingOrdered)) <= 3f && t - tOrder > 1f)
            {
                float real = t - tOrder;
                M("real", real);
                if (planSec > 0f) M("ratio", real / planSec);
                a.arenaHeading = float.NaN;
                Decide(true, "turned", t, $"{real:F1} s, plan {(planSec > 0f ? planSec.ToString("F1", CultureInfo.InvariantCulture) : "none")} s");
            }
        }

        /// <summary>
        /// The "steer" scenario (#140): 3 s holding his heading with the way given (as "turn"), then the point set
        /// (ShipAI.arenaGoal) 2.5 km off at the angle drawn; till his bow is within 5° of the bearing to it: the helm (|order|,
        /// against the turn), his real swing over the rate he could make, and how far the heading he wants is from that
        /// bearing; then 5 s more (the overshoot) and the verdict.
        /// </summary>
        void SteerTick(float t, float dt)
        {
            float hNow = HeadingOf(Bow(a));
            var helmA = a.Team != null ? a.Team.Helm : null;
            if (!ordered)
            {
                a.arenaHeading = h0;
                float v = helmA != null ? helmA.Speed : 0f;
                if (t < 3f || (t < 12f && Mathf.Abs(v - aSpeedDrawn) > 0.5f)) return;
                ordered = true;
                tOrder = t;
                a.arenaHeading = float.NaN;
                float hg = hNow + goalSide * turnDeg;
                goalPt = a.transform.position + Quaternion.AngleAxis(hg, Vector3.up) * Vector3.forward * SteerGoalDist;
                a.arenaGoal = goalPt;
                planSec = a.TurnTimeFor(turnDeg);
                M("plan", planSec); M("speedAtOrder", v);
                return;
            }
            float brg = HeadingOf(Flat(goalPt - a.transform.position));
            float err = Mathf.DeltaAngle(hNow, brg);   // + = the point to starboard of his bow
            if (tOn < 0f)
            {
                float turned = Mathf.DeltaAngle(h0, hNow);
                if (!sideKnown && Mathf.Abs(turned) > 5f) { sideKnown = true; M("longWay", Mathf.Sign(turned) == goalSide ? 0f : 1f); }
                if (Mathf.Abs(err) <= 5f)
                {
                    tOn = t;
                    float on = t - tOrder;
                    M("onSec", on);
                    if (planSec > 0f) M("onRatio", on / planSec);
                    return;
                }
                MAdd("turnSec", dt);
                if (helmA != null)
                {
                    MAdd("helmSum", Mathf.Abs(helmA.HelmOrder) * dt);
                    if (helmA.HelmOrder * goalSide < -0.05f) MAdd("againstSec", dt);
                    var rbA = a.GetComponent<Rigidbody>();
                    if (rbA != null) MAdd("rateSum", rbA.angularVelocity.y * Mathf.Rad2Deg * goalSide / Mathf.Max(helmA.TurnRateNow, 0.1f) * dt);
                }
                MAdd("lagSum", Mathf.Abs(Mathf.DeltaAngle(a.WantedHeading, brg)) * dt);
                // #142: wantLag split — the pick with no turn cost off the bearing (wind, way: VMG), and his want off that pick
                if (!float.IsNaN(a.ArenaFreeHeading))
                {
                    MAdd("freeSum", Mathf.Abs(Mathf.DeltaAngle(a.ArenaFreeHeading, brg)) * dt);
                    MAdd("creepSum", Mathf.Abs(Mathf.DeltaAngle(a.WantedHeading, a.ArenaFreeHeading)) * dt);
                }
                return;
            }
            M("overshoot", Mathf.Max(MGet("overshoot"), -err * goalSide));
            if (t - tOn < 5f) return;
            SteerMeans();
            float on2 = tOn - tOrder;
            bool okS = planSec > 0f && on2 <= planSec * 1.5f;
            Decide(okS, okS ? "on the bearing" : "on the bearing, late", t, $"{on2:F1} s, plan {planSec:F1} s");
        }

        /// <summary>steer: the point's distance, m (its bearing hardly moves as he sails)</summary>
        const float SteerGoalDist = 2500f;

        void SteerMeans()
        {
            float ts = MGet("turnSec");
            if (ts < 0.25f) return;
            M("helmMean", MGet("helmSum") / ts);
            M("helmAgainst", MGet("againstSec") / ts);
            M("rateShare", MGet("rateSum") / ts);
            M("wantLag", MGet("lagSum") / ts);
            M("freeLag", MGet("freeSum") / ts);     // #142: the no-turn-cost pick off the bearing
            M("creepLag", MGet("creepSum") / ts);   // #142: his want off that pick (the turn cost's share)
        }

        /// <summary>
        /// The "ram" scenario (#140): the plan's life (ShipAI.RamPlanOn) — seconds in Ram mode, seconds of them with the aim
        /// kept because his look found the ram worth nothing (ShipAI.RamAimFrozen), its end without contact (dropped: when,
        /// why, her bearing off his bow then); the nearest his stem came to her centreline; the blow (OnCollided).
        /// </summary>
        void RamTick(float t, float dt)
        {
            var hullA = a.Team != null ? a.Team.Hull : null;
            var hullB = b.Team != null ? b.Team.Hull : null;
            Vector3 stem = Flat(a.transform.position) + Bow(a) * (hullA != null ? hullA.Length * 0.5f : 25f);
            float halfB = hullB != null ? hullB.Length * 0.5f : 25f;
            Vector3 bc = Flat(b.transform.position), bb = Bow(b);
            float along = Mathf.Clamp(Vector3.Dot(stem - bc, bb), -halfB, halfB);
            stemMin = Mathf.Min(stemMin, (stem - (bc + bb * along)).magnitude);
            var col = ShipCollisions.Instance;
            if (col != null && tTouch < 0f)
                foreach (var tc in col.Touching)
                    if ((tc.a == a.Team && tc.b == b.Team) || (tc.a == b.Team && tc.b == a.Team)) { tTouch = t; M("anyTouch", 1f); M("touchSec", t); break; }
            if (a.RamPlanOn)
            {
                if (!ramSeen) { ramSeen = true; M("planAt", t); }
                ramUntilSeen = a.RamPlanUntil;
                MAdd("planSec", dt);
                if (a.CurrentMode == ShipAI.Mode.Ram)
                {
                    MAdd("ramModeSec", dt);
                    if (a.RamAimFrozen) MAdd("aimFrozenSec", dt);
                }
            }
            else if (ramSeen && !ramOver && tStem < 0f && tTouch < 0f)
            {
                ramOver = true;
                M("dropped", 1f); M("dropSec", t);
                if (dropWhy == null) dropWhy = Time.time >= ramUntilSeen - 0.05f ? "ran out of time" : "cancelled (out of reach or hurt)";
                M("dropOff", Vector3.Angle(Bow(a), Flat(b.transform.position - a.transform.position)));
                M("dropDist", Dist);
                note = string.IsNullOrEmpty(note) ? "dropped: " + dropWhy : note + "; dropped: " + dropWhy;
            }
        }

        void RamEnd(float t)
        {
            if (tStem < 0f && stemMin < float.MaxValue) M("missBy", stemMin);
            M("distEnd", Dist);
        }

        /// <summary>ram: a blow between A and B — the stem (Kind.Ram, A the striker) decides it; any other is a touch.</summary>
        void OnCollided(ShipCollisions.Impact i)
        {
            if (!Live || sc.kind != Kind.Ram || a == null || b == null) return;
            bool pair = (i.striker == a.Team && i.struck == b.Team) || (i.striker == b.Team && i.struck == a.Team);
            if (!pair) return;
            float now = Now;
            if (tTouch < 0f) { tTouch = now; M("touchSec", now); }
            M("anyTouch", 1f);
            if (i.kind == ShipCollisions.Kind.Ram && i.striker == a.Team)
            {
                tStem = now;
                M("stemHit", 1f); M("hitSec", now); M("hitSpeed", i.speed);
                if (ramSeen && !ramOver) M("hitInPlan", 1f);
                RamEnd(now);
                Decide(true, "stem hit", now, $"{i.speed:F1} m/s");
            }
            else note = (string.IsNullOrEmpty(note) ? "" : note + "; ") + $"{i.kind} at {now:F0} s ({i.speed:F1} m/s)";
        }

        /// <summary>
        /// The "island" scenario (#140): within IslandReach m of her with no ground on the line — reached; the side he goes round the
        /// ground (ShipAI.DetourSide) and its changes, the seconds of his heading reasons naming the ground.
        /// </summary>
        void IslandTick(float t, float dt)
        {
            // a detour begins when he starts going round the ground; a flip — the side changed from the last one seen
            // (within a detour or from one detour to the next)
            int side = a.DetourSide;
            if (side != 0)
            {
                MAdd("detourSec", dt);
                if (!detourOn) MAdd("detours");
                if (detourLast != 0 && side != detourLast) MAdd("sideFlips");
                detourLast = side;
            }
            detourOn = side != 0;
            if (aRoundGround) MAdd("roundSec", dt);
            float d = Dist;
            var isl = World.IslandMap.Instance;
            if (d > IslandReach || isl == null) return;
            Vector3 to = Flat(b.transform.position - a.transform.position);
            if (FirstGround(isl, a.transform.position, to / Mathf.Max(d, 1f), shallowIsl, d, 8f) < float.MaxValue) return;
            M("reachSec", t); M("distEnd", d);
            bool okI = MGet("shoreHit") <= 0f;
            Decide(okI, okI ? "reached" : "reached, struck on the way", t);
        }
        bool detourOn;
        /// <summary>island: "reached" within this of her, m, the line clear (300 at first: 20 of 96 stopped at 300-470 m — his
        /// own range — and sank her from there, the battle ending "not reached")</summary>
        const float IslandReach = 400f;
        /// <summary>ram, island: B's own idleSail, put back at the verdict (NaN: not changed)</summary>
        float bIdleSail0 = float.NaN;
        void RestoreB()
        {
            if (b != null && float.IsFinite(bIdleSail0)) b.idleSail = bIdleSail0;
            bIdleSail0 = float.NaN;
        }

        /// <summary>The time limit: each kind's verdict from what it measured.</summary>
        void Finish(float t)
        {
            var db = b.Team != null ? b.Team.Damage : null;
            var da = a.Team != null ? a.Team.Damage : null;
            switch (sc.kind)
            {
                case Kind.GroundAhead:
                    M("distEnd", Dist);
                    Decide(tStrike < 0f, tStrike < 0f ? "clear" : "struck", t);
                    break;
                case Kind.SternRake: Decide(false, beamShots > 0 ? "beam broadsides only" : "silent", t, Silence()); break;
                case Kind.AsternRun: Decide(false, "kept running", t, $"mode {a.CurrentMode}"); break;
                case Kind.Grape:
                {
                    float near = MGet("nearVolleys"), grape = MGet("nearGrape");
                    if (db != null) M("herMenLost", crewB0 - db.Crew);
                    if (da != null) M("ourMenLost", crewA0 - da.Crew);
                    if (near > 0f) M("grapeShare", grape / near);
                    Decide(near > 0f && grape / near >= 0.5f, near > 0f ? (grape / near >= 0.5f ? "grape close in" : "round close in") : "no broadside within 175 m", t);
                    break;
                }
                case Kind.Cripple:
                {
                    if (db != null) M("herHullLost", hullB0 - db.HullHealth);
                    if (db != null) M("herSailEnd", db.SailPower);
                    float vol = MGet("volleys"), chain = MGet("chainVolleys");
                    Decide(chain == 0f && vol >= 2f, chain > 0f ? "chain fired at the broken rig" : vol < 2f ? "fewer than 2 broadsides" : "no chain", t);
                    break;
                }
                case Kind.Losing:
                    Decide(variant == "slow", "fought on", t, $"mode {a.CurrentMode}");
                    break;
                case Kind.Turn:
                    a.arenaHeading = float.NaN;
                    Decide(false, ordered ? "not round in time" : "never ordered", t);
                    break;
                case Kind.Steer:
                    SteerMeans();
                    Decide(false, !ordered ? "never ordered" : tOn >= 0f ? "on the bearing, late" : "never on the bearing", t);
                    break;
                case Kind.Ram:
                    RamEnd(t);
                    Decide(false, tTouch >= 0f ? "touched, not the stem" : ramOver ? "plan ended: " + dropWhy : ramSeen ? "no contact" : "plan never began", t, $"mode {a.CurrentMode}");
                    break;
                case Kind.Island:
                    M("distEnd", Dist);
                    Decide(false, MGet("shoreHit") > 0f ? "struck, not reached" : "not reached", t, $"mode {a.CurrentMode}");
                    break;
                case Kind.Kite:
                {
                    float d = Dist, vol = MGet("volleys");
                    M("distEnd", d);
                    if (t > 1f) M("closing", (MGet("dist0") - d) / t);   // m/s, + = A closed on her
                    if (t > 1f) M("bandShare", MGet("bandSec") / t);
                    if (t > 1f) M("broadsideShare", MGet("broadsideSec") / t);
                    if (aFire >= 0f) M("firstFire", aFire);
                    if (da != null) { M("ourHullLost", hullA0 - da.HullHealth); M("ourMenLost", crewA0 - da.Crew); }
                    Decide(vol >= 2f, vol >= 2f ? "answered her" : vol > 0f ? "one broadside only" : "silent", t, vol < 2f ? Silence() : null);
                    break;
                }
                case Kind.Circle:
                {
                    float vol = MGet("volleys"), turnSec = MGet("turnSec");
                    if (circleSide >= 0 && (int)vol == circleVolleysAt) MAdd("turnDrySec", circleTurn);   // the turn still open: dry
                    circleSide = -1;
                    M("distEnd", Dist);
                    if (t > 1f)
                    {
                        M("bandShare", MGet("bandSec") / t);
                        M("bRate", MGet("bRateSum") / t);
                        M("bBeamOff", MGet("bBeamOffSum") / t);
                        M("bHelm", MGet("bHelmSum") / t);
                        M("helmAll", MGet("helmAllSum") / t);
                    }
                    if (turnSec > 0.5f) { M("outArc", MGet("outArcSum") / turnSec); M("helmTurn", MGet("helmSum") / turnSec); M("helmFull", MGet("helmFullSec") / turnSec);
                                          M("helmErr", MGet("helmErrSum") / turnSec); M("planLead", MGet("planLeadSum") / turnSec); }
                    if (aFire >= 0f) M("firstFire", aFire);
                    if (da != null) { M("ourHullLost", hullA0 - da.HullHealth); M("ourMenLost", crewA0 - da.Crew); }
                    bool okC = aFire >= 0f && aFire <= CircleFireBy;
                    Decide(okC, okC ? "fired" : aFire >= 0f ? "fired late" : "silent", t, okC ? null : Silence());
                    break;
                }
                default: Decide(false, "silent", t, Silence()); break;
            }
        }

        /// <summary>circle: the success — A's first broadside within this, s (the limit 90 s goes on counting)</summary>
        const float CircleFireBy = 45f;

        /// <summary>Why A has not fired, in the game's own words: his mode and each side's reason.</summary>
        string Silence()
        {
            var c = a.GetComponent<ShipCannons>();
            string s = $"mode {a.CurrentMode}";
            if (c != null) s += $"; port: {c.WontFireReason(Broadside.Port)}; stbd: {c.WontFireReason(Broadside.Starboard)}";
            return s;
        }

        void Decide(bool success, string reason, float t, string more = null)
        {
            if (decided) return;
            decided = true;
            ok = success;
            sec = t;
            why = reason;
            if (a != null) { a.arenaHeading = float.NaN; a.arenaGoal = new Vector3(float.NaN, 0f, 0f); a.arenaRam = false; }
            if (b != null) { b.arenaKite = float.NaN; b.arenaCircle = float.NaN; b.arenaCircleHelm = 1f; }
            RestoreB();
            if (sc.kind == Kind.Losing) M("ran", tRun >= 0f ? 1f : 0f);
            if (sc.kind == Kind.VolleyTurn) M("fired", aFire >= 0f ? 1f : 0f);
            if (sc.kind == Kind.GroundAhead) M("struck", tStrike >= 0f ? 1f : 0f);
            if (!string.IsNullOrEmpty(more)) note = string.IsNullOrEmpty(note) ? more : note + "; " + more;
            if (battle != null) battle.timeLimit = 0.001f;   // BattleManager calls time out on its next frame
            BattleRecorder.Instance?.Raw("scenario", VerdictJson());
        }

        static ShipTeam TeamOf(Component c) => c != null ? c.GetComponentInParent<ShipTeam>() : null;

        void OnVolley(ShipCannons cannons, Broadside side, int volley, int guns, AmmoType ammo)
        {
            if (!Live || a == null || b == null) return;
            var t = TeamOf(cannons);
            float now = Now;
            if (t != null && t == b.Team) { if (bFire < 0f) bFire = now; if (sc.kind == Kind.Kite || sc.kind == Kind.Circle) MAdd("bVolleys"); return; }
            if (t == null || t != a.Team) return;
            if (aFire < 0f) aFire = now;
            float d = Dist;
            MAdd("volleys");
            AmmoKind kind = ammo != null ? ammo.kind : AmmoKind.Round;
            switch (sc.kind)
            {
                case Kind.LineAbeam:
                case Kind.ClosingAhead:
                case Kind.AsternRun:
                    Decide(true, "fired", now, $"{side}, {guns} guns");
                    break;
                case Kind.VolleyTurn:
                    M("firstFire", now);
                    Decide(true, "fired", now, $"{side}, {guns} guns");
                    break;
                case Kind.SternRake:
                {
                    float aspect = Aspect;
                    if (aspect > 150f) Decide(true, "stern rake", now, $"aspect {aspect:F0}°");
                    else if (aspect < 30f) Decide(true, "bow rake", now, $"aspect {aspect:F0}°");
                    else beamShots++;
                    break;
                }
                case Kind.Grape:
                    if (d <= 175f)
                    {
                        MAdd("nearVolleys");
                        if (kind == AmmoKind.Grape) MAdd("nearGrape");
                    }
                    if (kind == AmmoKind.Grape && tFirstGrape < 0f) { tFirstGrape = now; M("firstGrape", now); }
                    break;
                case Kind.Cripple:
                {
                    float aspect = Aspect;
                    if (kind == AmmoKind.Chain) MAdd("chainVolleys");
                    if (aspect > 150f || aspect < 30f) MAdd("rakeVolleys");
                    break;
                }
            }
        }

        void OnShore(ShipCollisions.ShoreImpact i)
        {
            if (!Live || (sc.kind != Kind.GroundAhead && sc.kind != Kind.Island) || a == null || i.ship != a.Team) return;
            if (sc.kind == Kind.Island) MAdd("shoreHit");
            if (tStrike < 0f) { tStrike = Now; M("strikeAt", tStrike); note += $"; shore at {i.speed:F1} m/s"; }
        }

        void OnShoal(ShipCollisions.ShoalEvent e)
        {
            if (!Live || (sc.kind != Kind.GroundAhead && sc.kind != Kind.Island) || a == null || !e.on || e.ship != a.Team) return;
            if (sc.kind == Kind.Island) MAdd("shoreHit");
            if (tStrike < 0f) { tStrike = Now; M("strikeAt", tStrike); note += $"; shoal at {e.speed:F1} m/s"; }
        }

        /// <summary>A's own log lines: the volley plan dropped / taken up again, the run rolls, the heading's reason.</summary>
        void OnLog(string text, string stack, LogType type) => Log(text);

        /// <summary>A log line. Headless the arena's QuietLog hands the bots' lines over here (they never reach
        /// Application.logMessageReceived there); with -arenaView they come by OnLog.</summary>
        public void Log(string text)
        {
            if (aPrefix == null || !Live || text == null || !text.StartsWith(aPrefix, System.StringComparison.Ordinal)) return;
            switch (sc.kind)
            {
                case Kind.VolleyTurn:
                    if (aFire >= 0f) return;
                    if (text.Contains("volley plan dropped")) MAdd("drops");
                    else if (text.Contains("decision — heading") && text.Contains("): volley ")) MAdd("commits");
                    break;
                case Kind.Losing:
                    if (text.Contains("runs from a fight")) MAdd("runRolls");
                    break;
                case Kind.Kite:   // #133: how often each fix on trial spoke up in A
                    if (text.Contains(": return fire — ")) MAdd("returnFire");
                    else if (text.Contains(": angle only if firing — ")) MAdd("angleOff");
                    else if (text.Contains(": grape out of reach — she has been")) MAdd("grapeBarred");
                    else if (text.Contains(": settle outgunned — fights from here: ")) MAdd("settles");
                    if (text.Contains("° too big (")) MAdd("turnBig");   // a side's plan refused: the turn onto it too big
                    break;
                case Kind.Circle:   // #133
                    if (text.Contains(": helm track — ")) MAdd("helmTrack");
                    else if (text.Contains(": plan clock — ")) MAdd("planClock");
                    else if (text.Contains("— gave up (")) MAdd("gaveUp");
                    else if (text.Contains("volley plan dropped")) MAdd("drops");
                    break;
                case Kind.Ram:
                    if (text.Contains("drops the ram: going badly")) dropWhy = "going badly";
                    else if (text.Contains("drops the ram: no longer worth it")) dropWhy = "no longer worth it";
                    else if (text.Contains(": no ram: her bow-on in ")) MAdd("bowGateNotes");
                    break;
                case Kind.Island:
                case Kind.GroundAhead:
                    if (text.Contains("decision — heading"))
                    {
                        int k = text.IndexOf("): ", System.StringComparison.Ordinal);
                        aRoundGround = k > 0 && text.IndexOf("ground", k, System.StringComparison.Ordinal) > 0;
                    }
                    break;
            }
        }

        // ------------------------------------------------------------------ the files

        static string F(float v) => float.IsFinite(v) ? v.ToString("0.###", CultureInfo.InvariantCulture) : "null";
        static string Esc(string v) => (v ?? "").Replace("\\", "/").Replace("\"", "'").Replace('\n', ' ').Replace('\r', ' ');
        static string Sec(float v) => v >= 0f ? F(v) : "null";

        string MJson()
        {
            var s = new StringBuilder("{");
            foreach (var kv in m) s.Append(s.Length > 1 ? "," : "").Append('"').Append(kv.Key).Append("\":").Append(F(kv.Value));
            return s.Append('}').ToString();
        }

        string VerdictJson() =>
            $"\"scenario\":\"{sc?.name}\",\"variant\":\"{Esc(variant)}\",\"ok\":{(ok.HasValue ? (ok.Value ? "true" : "false") : "null")},\"sec\":{F(sec)}," +
            $"\"why\":\"{Esc(why)}\",\"note\":\"{Esc(note)}\",\"aFire\":{Sec(aFire)},\"bFire\":{Sec(bFire)},\"m\":{MJson()}";

        /// <summary>For the record's "arena" line (its first): which scenario and how it was staged.</summary>
        public string HeaderJson()
        {
            if (sc == null) return "";
            return $",\"scenario\":\"{sc.name}\",\"scenarioVar\":\"{Esc(variant)}\",\"scenarioKey\":\"{Esc(Key)}\",\"scenarioLimit\":{F(sc.limit)},\"scenarioAxis\":\"{sc.axis}\"," +
                   $"\"scenarioAxisValue\":{F(axisValue)},\"scenarioTwa\":{F(twaStart)},\"scenarioWind\":{F(windStart)}" +
                   (unstaged ? $",\"scenarioWhy\":\"{Esc(why)}\"" : "");
        }

        /// <summary>For the index line, at the battle's end; a verdict still open is closed here ("ended before the verdict").</summary>
        public string IndexJson()
        {
            if (sc == null) return "";
            // The battle ended first (a ship sunk or struck, a ship got away): the verdict and the numbers as at the time
            // limit, the reason marked (2026-12-12: 19 of 96 grape instances ended so and lost their numbers)
            if (!decided && staged && kicked && a != null && b != null && sc.kind != Kind.Turn)
            {
                Finish(Now);
                why = "battle ended first: " + why;
            }
            if (!decided)
            {
                decided = true;
                ok = false;
                sec = Now;
                why = staged ? "ended before the verdict" : "not staged";
                if (a != null) { a.arenaHeading = float.NaN; a.arenaGoal = new Vector3(float.NaN, 0f, 0f); a.arenaRam = false; }
                if (b != null) { b.arenaKite = float.NaN; b.arenaCircle = float.NaN; b.arenaCircleHelm = 1f; }
                RestoreB();
                BattleRecorder.Instance?.Raw("scenario", VerdictJson());
            }
            float lean = float.IsFinite(axisValue) ? 0.15f + 0.70f * Mathf.Clamp01(axisValue) : float.NaN;   // Captain.LeanOf
            return $",\"scenario\":\"{sc.name}\",\"scenarioVar\":\"{Esc(variant)}\",\"scenarioOk\":{(ok.HasValue ? (ok.Value ? "true" : "false") : "null")},\"scenarioSec\":{F(sec)}," +
                   $"\"scenarioWhy\":\"{Esc(why)}\",\"scenarioNote\":\"{Esc(note)}\",\"scenarioLimit\":{F(sc.limit)}," +
                   $"\"scenarioAxis\":\"{sc.axis}\",\"scenarioAxisValue\":{F(axisValue)},\"scenarioLean\":{F(lean)}," +
                   $"\"scenarioTwa\":{F(twaStart)},\"scenarioWind\":{F(windStart)},\"scenarioAFire\":{Sec(aFire)},\"scenarioBFire\":{Sec(bFire)}," +
                   $"\"scenarioM\":{MJson()}";
        }

        // ------------------------------------------------------------------ the pair

        /// <summary>A scenario's pair: one of "A-B,C-D" by u, the first name ship A (sides are not swapped: A is the one judged).</summary>
        static void PickPair(UI.ShipSelectWindow.Entry[] ships, string spec, float u, ref int ia, ref int ib)
        {
            var options = spec.Split(',');
            var pair = options[Mathf.Min((int)(u * options.Length), options.Length - 1)].Split('-');
            if (pair.Length != 2) { Debug.LogWarning($"[Arena] scenario pairs \"{spec}\": a pair is two names with '-'"); return; }
            int x = FindShip(ships, pair[0].Trim()), y = FindShip(ships, pair[1].Trim());
            if (x < 0 || y < 0) { Debug.LogWarning($"[Arena] scenario pairs: no ship called \"{(x < 0 ? pair[0] : pair[1])}\""); return; }
            ia = x; ib = y;
        }

        /// <summary>As ArenaRunner.FindShip: a word of the ship's title, "Frigate" for the frigate.</summary>
        static int FindShip(UI.ShipSelectWindow.Entry[] ships, string word)
        {
            for (int i = 0; i < ships.Length; i++)
            {
                string t = ships[i].title ?? "";
                bool frigate = t.IndexOf("Фрегат", System.StringComparison.OrdinalIgnoreCase) >= 0;
                if (word.Equals("Frigate", System.StringComparison.OrdinalIgnoreCase) ? frigate : t.IndexOf(word, System.StringComparison.OrdinalIgnoreCase) >= 0) return i;
            }
            return -1;
        }
    }
}
