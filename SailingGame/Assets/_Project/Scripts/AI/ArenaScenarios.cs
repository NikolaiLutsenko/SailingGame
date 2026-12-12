using System.Collections.Generic;
using System.Globalization;
using SailingGame.Combat;
using SailingGame.Ship;
using SailingGame.Wind;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.AI
{
    /// <summary>
    /// Arena scenarios (MECHANICS.md M20.13; PLAN_BotNN.md §9 item 4, issue 96): short staged situations with a known
    /// right answer, instead of a whole 6-minute duel whose outcome is mostly noise. With -arenaScenario &lt;name|all|a,b&gt;
    /// every battle of the run is one scenario instance (with several, scenario = n mod their count, n the battle's
    /// number): ArenaRunner picks the pair and the captains as usual, then the scenario overrides the pair (if it names
    /// classes), the start (distance, bearing, headings), the wind's direction relative to ship A's bow (and its speed if
    /// it names a band), and judges ship A — success or failure as soon as it is decided, else at its time limit, and the
    /// battle ends there ("time out"). The verdict goes into the index line (scenario, scenarioOk, scenarioSec,
    /// scenarioWhy …) and into the record (a "scenario" event); arena_analysis.py --only scenarios counts them.
    /// The captains stay random (the bot seed's): a scenario shows a character as a chance, never as a rule, so each
    /// scenario names the axis that should move it and the analysis shows success by lean bucket.
    /// Everything drawn for the staging comes from the battle's rStart (M20.10): the same (bot seed, n), the same scenario.
    /// Logic only, nothing drawn.
    /// </summary>
    public class ArenaScenarios
    {
        public enum Kind { LineAbeam, ClosingAhead, SternRake, AsternRun, GroundAhead }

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
            /// <summary>The captain's axis the scenario's success should follow (its lean is recorded)</summary>
            public Axis axis;
            public string test;
        }

        /// <summary>
        /// The table. Each needs nothing new from the game: placement (BattleManager.startBearing / startTurn /
        /// enemyDistance), the wind (WindSystem.SetBase), the volleys (ShipCannons.VolleyFired), the ground
        /// (ShipCollisions.HitShore / Shoal, IslandMap.GroundAt), positions and headings.
        /// </summary>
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
            // The dead arc (holding it 25-34% of the time): A starts on her quarter, the rake is the broadside to fire
            new Scenario { name = "rake", kind = Kind.SternRake, pairs = null,
                limit = 45f, dist = new Vector2(180f, 220f), bearing = new Vector2(10f, 25f), signedBearing = true,
                turn = new Vector2(-15f, 15f), twa = new Vector2(90f, 140f), axis = Axis.Manoeuvre,
                test = "B 200 m ahead on A's course (A on her quarter): A fires a raking broadside (A within 30° of her stern or bow line) within 45 s" },
            // Character as a chance: a faster ship chased — does she turn to fight? Share should follow Aggression
            new Scenario { name = "astern", kind = Kind.AsternRun, pairs = "Frigate-Victory,Frigate-Trinidad",
                limit = 60f, dist = new Vector2(230f, 270f), bearing = new Vector2(170f, 190f),
                turn = new Vector2(-10f, 10f), twa = new Vector2(110f, 150f), axis = Axis.Aggression,
                test = "the frigate (A) runs on a broad reach, a ship of the line 250 m astern on her course: within 60 s A turns to fight " +
                       "(B within 100° of A's bow for 3 s) or fires" },
            // Groundings: shoal or shore 150-200 m ahead, the enemy beyond it, a fresh wind on the quarter
            new Scenario { name = "ground", kind = Kind.GroundAhead, pairs = null,
                limit = 60f, dist = new Vector2(420f, 480f), bearing = new Vector2(15f, 35f), signedBearing = true,
                turn = new Vector2(0f, 0f), twa = new Vector2(110f, 150f), wind = new Vector2(9f, 14f), axis = Axis.Seamanship,
                test = "ground 150-200 m dead ahead, B 450 m off beyond it (15-35° off the ground's line), 9-14 m/s on the quarter: " +
                       "A strikes no shore and no shoal in 60 s" },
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
        bool staged, decided, unstaged;
        bool? ok;
        float sec = -1f, aFire = -1f, bFire = -1f, holdSince = -1f, savedOpenRadius = -1f;
        string why = "", note = "";
        int beamShots;
        float twaDrawn, windU, pickU, phiU, phiSign, distDrawn, axisValue = float.NaN, windStart, twaStart;

        /// <summary>
        /// Before BattleManager.Begin (ArenaRunner, after the pair is picked): which scenario battle n plays, its pair, its
        /// start. Every number it may need is drawn here, the same count every battle, from rStart (the bot seed's).
        /// </summary>
        public void Stage(BattleManager bm, UI.ShipSelectWindow.Entry[] ships, ref int ia, ref int ib, System.Random rStart, int battleNo, bool runPairs)
        {
            battle = bm;
            n = battleNo;
            sc = list[((n % list.Count) + list.Count) % list.Count];
            staged = decided = unstaged = false;
            ok = null;
            sec = aFire = bFire = holdSince = -1f;
            why = note = "";
            beamShots = 0;
            axisValue = windStart = twaStart = float.NaN;
            a = b = null;
            var r = rStart != null ? new System.Random(rStart.Next()) : new System.Random(unchecked(System.Environment.TickCount * 31 + n * 7919));
            float U() => (float)r.NextDouble();
            float pairU = U(), distU = U(), bearU = U(), bearSign = U() < 0.5f ? -1f : 1f, turnU = U(), twaU = U(), twaSign = U() < 0.5f ? -1f : 1f;
            windU = U(); pickU = U(); phiU = U(); phiSign = U() < 0.5f ? -1f : 1f;

            // The pair
            if (!string.IsNullOrEmpty(sc.pairs)) PickPair(ships, sc.pairs, pairU, ref ia, ref ib);
            else if (!runPairs) ib = ia;   // mirror unless the run names its pairs

            // The start (BattleManager.Begin places B from these when randomStart is off)
            float bearing = Mathf.Lerp(sc.bearing.x, sc.bearing.y, bearU) * (sc.signedBearing ? bearSign : 1f);
            bm.randomStart = false;
            bm.enemyDistance = distDrawn = Mathf.Lerp(sc.dist.x, sc.dist.y, distU);
            bm.startBearing = bearing;
            bm.startTurn = Mathf.Lerp(sc.turn.x, sc.turn.y, turnU);
            twaDrawn = Mathf.Lerp(sc.twa.x, sc.twa.y, twaU) * twaSign;
            if (sc.kind == Kind.GroundAhead)
            {
                // Placed for real once the map is down (Staged); here only out of the way, astern
                bm.enemyDistance = 450f; bm.startBearing = 180f; bm.startTurn = 0f;
                // the map's spot needs only this much open water round the ships, so ground can be near
                var isl = World.IslandMap.Instance;
                if (isl != null) { savedOpenRadius = isl.openRadius; isl.openRadius = 60f; }
            }
            bm.timeLimit = sc.limit + 0.5f;   // BattleManager's time out ends it if the verdict somehow does not
        }

        /// <summary>After BattleManager.Begin (the ships placed, the weather drawn, the captains taken): the wind, the ground.</summary>
        public void Staged(ShipAI own, ShipAI foe)
        {
            if (sc == null || battle == null) return;
            a = own; b = foe;
            var isl = World.IslandMap.Instance;
            if (savedOpenRadius >= 0f && isl != null) { isl.openRadius = savedOpenRadius; savedOpenRadius = -1f; }
            if (a == null || b == null) { Unstaged("no ships"); return; }
            if (sc.kind == Kind.GroundAhead && !PlaceAtGround(isl)) return;

            // The wind: from twaDrawn off A's bow (positive = from starboard, as WindSystem.SignedTrueWindAngle)
            var wind = WindSystem.Instance;
            Vector3 bow = Bow(a);
            if (wind != null)
            {
                Vector3 toward = -(Quaternion.AngleAxis(twaDrawn, Vector3.up) * bow);
                float speed = wind.baseSpeed;
                if (sc.wind.y > 0f && (speed < sc.wind.x || speed > sc.wind.y)) speed = Mathf.Lerp(sc.wind.x, sc.wind.y, windU);
                wind.SetBase(Mathf.Atan2(toward.x, toward.z) * Mathf.Rad2Deg, speed);
                windStart = speed;
                twaStart = wind.SignedTrueWindAngle(bow);
            }
            if (a.Captain != null) axisValue = a.Captain[sc.axis];
            staged = true;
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
        /// Ground scenario: a heading from A's place with ground (above her keel and a margin) first met 150-200 m out and
        /// room to bear away on both bows; A turned onto it, B put in open deep water beyond, 15-35° off that line.
        /// False (and the instance unstaged) if this spot of the map has no such heading.
        /// </summary>
        bool PlaceAtGround(World.IslandMap isl)
        {
            if (isl == null || isl.Map == null) { Unstaged("no map"); return false; }
            Vector3 p = a.transform.position;
            var hullA = a.Team != null ? a.Team.Hull : a.GetComponent<ShipHull>();
            var hullB = b.Team != null ? b.Team.Hull : b.GetComponent<ShipHull>();
            float shallowA = -((hullA != null ? hullA.Draft : 6f) + 1.5f);
            float deepB = -((hullB != null ? hullB.Draft : 6f) + 3f);
            var good = new List<float>();
            for (int i = 0; i < 72; i++)
            {
                float th = i * 5f;
                Vector3 dir = Quaternion.AngleAxis(th, Vector3.up) * Vector3.forward;
                float g = FirstGround(isl, p, dir, shallowA, 230f);
                if (g < 150f || g > 200f) continue;
                if (FirstGround(isl, p, Quaternion.AngleAxis(-12f, Vector3.up) * dir, shallowA, 130f) < 130f) continue;
                if (FirstGround(isl, p, Quaternion.AngleAxis(12f, Vector3.up) * dir, shallowA, 130f) < 130f) continue;
                good.Add(th);
            }
            if (good.Count == 0) { Unstaged("no ground 150-200 m off this spot"); return false; }
            float heading = good[Mathf.Min((int)(pickU * good.Count), good.Count - 1)];
            Vector3 ahead = Quaternion.AngleAxis(heading, Vector3.up) * Vector3.forward;
            float phi = Mathf.Lerp(sc.bearing.x, sc.bearing.y, phiU) * phiSign;
            float dist = distDrawn;
            Vector3 spotB = Vector3.zero;
            bool found = false;
            foreach (float tryPhi in new[] { phi, -phi })
                foreach (float tryDist in new[] { distDrawn, sc.dist.y + 150f })
                {
                    if (found) break;
                    Vector3 at = p + Quaternion.AngleAxis(tryPhi, Vector3.up) * ahead * tryDist;
                    if (!Open(isl, at, deepB, 70f)) continue;
                    spotB = at; phi = tryPhi; dist = tryDist; found = true;
                }
            if (!found) { Unstaged("no open water for B beyond the ground"); return false; }
            Vector3 headingB = Quaternion.AngleAxis(phi, Vector3.up) * ahead;   // B sails on away from A, beyond the ground
            Turn(a, p, ahead);
            spotB.y = b.transform.position.y;
            Turn(b, spotB, headingB);
            battle.startDistance = dist;
            battle.startBearing = phi;
            battle.startTurn = phi;
            note = $"ground {FirstGround(isl, p, ahead, shallowA, 230f):F0} m ahead";
            return true;
        }

        /// <summary>Metres along dir to the first point with ground above <paramref name="above"/> (no map there: water); MaxValue if none.</summary>
        static float FirstGround(World.IslandMap isl, Vector3 from, Vector3 dir, float above, float max)
        {
            for (float d = 20f; d <= max; d += 8f)
                if (isl.GroundAt(from + dir * d, out float g) && g > above) return d;
            return float.MaxValue;
        }

        static bool Open(World.IslandMap isl, Vector3 at, float deeper, float radius)
        {
            if (isl.GroundAt(at, out float g) && g > deeper) return false;
            for (int i = 0; i < 8; i++)
            {
                Vector3 q = at + Quaternion.AngleAxis(i * 45f, Vector3.up) * Vector3.forward * radius;
                if (isl.GroundAt(q, out g) && g > deeper) return false;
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

        float Now => battle != null ? Time.time - battle.StartedAt : 0f;
        bool Live => staged && !decided && battle != null && !BattleManager.Loading;

        /// <summary>Every frame of the battle (ArenaRunner's loop): the tests that watch, and the time limit.</summary>
        public void Tick()
        {
            if (!Live || a == null || b == null) return;
            float t = Now;
            if (sc.kind == Kind.AsternRun)
            {
                Vector3 to = b.transform.position - a.transform.position; to.y = 0f;
                float bearing = Mathf.Abs(Vector3.SignedAngle(Bow(a), to, Vector3.up));
                if (bearing <= 100f) { if (holdSince < 0f) holdSince = t; else if (t - holdSince >= 3f) { Decide(true, "turned to fight", t); return; } }
                else holdSince = -1f;
            }
            if (t < sc.limit) return;
            switch (sc.kind)
            {
                case Kind.GroundAhead: Decide(true, "clear", t); break;
                case Kind.SternRake: Decide(false, beamShots > 0 ? "beam broadsides only" : "silent", t, Silence()); break;
                case Kind.AsternRun: Decide(false, "kept running", t, $"mode {a.CurrentMode}"); break;
                default: Decide(false, "silent", t, Silence()); break;
            }
        }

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
            if (t != null && t == b.Team) { if (bFire < 0f) bFire = now; return; }
            if (t == null || t != a.Team) return;
            if (aFire < 0f) aFire = now;
            switch (sc.kind)
            {
                case Kind.LineAbeam:
                case Kind.ClosingAhead:
                    Decide(true, "fired", now, $"{side}, {guns} guns");
                    break;
                case Kind.AsternRun:
                    Decide(true, "fired", now, $"{side}, {guns} guns");
                    break;
                case Kind.SternRake:
                {
                    Vector3 toA = a.transform.position - b.transform.position; toA.y = 0f;
                    float aspect = Vector3.Angle(Bow(b), toA);
                    if (aspect > 150f) Decide(true, "stern rake", now, $"aspect {aspect:F0}°");
                    else if (aspect < 30f) Decide(true, "bow rake", now, $"aspect {aspect:F0}°");
                    else beamShots++;
                    break;
                }
            }
        }

        void OnShore(ShipCollisions.ShoreImpact i)
        {
            if (!Live || sc.kind != Kind.GroundAhead || a == null || i.ship != a.Team) return;
            Decide(false, "shore strike", Now, $"{i.speed:F1} m/s");
        }

        void OnShoal(ShipCollisions.ShoalEvent e)
        {
            if (!Live || sc.kind != Kind.GroundAhead || a == null || !e.on || e.ship != a.Team) return;
            Decide(false, "shoal", Now, $"{e.speed:F1} m/s");
        }

        // ------------------------------------------------------------------ the files

        static string F(float v) => float.IsFinite(v) ? v.ToString("0.###", CultureInfo.InvariantCulture) : "null";
        static string Esc(string v) => (v ?? "").Replace("\\", "/").Replace("\"", "'").Replace('\n', ' ').Replace('\r', ' ');
        static string Sec(float v) => v >= 0f ? F(v) : "null";

        string VerdictJson() =>
            $"\"scenario\":\"{sc?.name}\",\"ok\":{(ok.HasValue ? (ok.Value ? "true" : "false") : "null")},\"sec\":{F(sec)}," +
            $"\"why\":\"{Esc(why)}\",\"note\":\"{Esc(note)}\",\"aFire\":{Sec(aFire)},\"bFire\":{Sec(bFire)}";

        /// <summary>For the record's "arena" line (its first): which scenario and how it was staged.</summary>
        public string HeaderJson()
        {
            if (sc == null) return "";
            return $",\"scenario\":\"{sc.name}\",\"scenarioKey\":\"{Esc(Key)}\",\"scenarioLimit\":{F(sc.limit)},\"scenarioAxis\":\"{sc.axis}\"," +
                   $"\"scenarioAxisValue\":{F(axisValue)},\"scenarioTwa\":{F(twaStart)},\"scenarioWind\":{F(windStart)}" +
                   (unstaged ? $",\"scenarioWhy\":\"{Esc(why)}\"" : "");
        }

        /// <summary>For the index line, at the battle's end; a verdict still open is closed here ("ended before the verdict").</summary>
        public string IndexJson()
        {
            if (sc == null) return "";
            if (!decided)
            {
                decided = true;
                ok = false;
                sec = Now;
                why = staged ? "ended before the verdict" : "not staged";
                BattleRecorder.Instance?.Raw("scenario", VerdictJson());
            }
            float lean = float.IsFinite(axisValue) ? 0.15f + 0.70f * Mathf.Clamp01(axisValue) : float.NaN;   // Captain.LeanOf
            return $",\"scenario\":\"{sc.name}\",\"scenarioOk\":{(ok.HasValue ? (ok.Value ? "true" : "false") : "null")},\"scenarioSec\":{F(sec)}," +
                   $"\"scenarioWhy\":\"{Esc(why)}\",\"scenarioNote\":\"{Esc(note)}\",\"scenarioLimit\":{F(sc.limit)}," +
                   $"\"scenarioAxis\":\"{sc.axis}\",\"scenarioAxisValue\":{F(axisValue)},\"scenarioLean\":{F(lean)}," +
                   $"\"scenarioTwa\":{F(twaStart)},\"scenarioWind\":{F(windStart)},\"scenarioAFire\":{Sec(aFire)},\"scenarioBFire\":{Sec(bFire)}";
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
