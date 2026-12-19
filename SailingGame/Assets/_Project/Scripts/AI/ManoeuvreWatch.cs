using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SailingGame.Ship;
using SailingGame.Wind;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.AI
{
    /// <summary>
    /// Finds the manoeuvres in a battle and writes each as one line of the record (BattleRecorder), for every ship, the
    /// player's too. MECHANICS.md M20.4.
    /// - "turn": a turn of <see cref="minTurn"/> degrees or more, from the helm going over to her steadying: how far and
    ///   which way, how long, the speed in / least / out, the sail, the wind angle in and out, whether her bow went
    ///   through the wind (kind "tack"), her stern (kind "wear"), or neither (kind "turn"); "about" = 150° or more.
    /// - "sailcut": the sail order cut by <see cref="sailStep"/> or more and what came of it until it was set again (or
    ///   <see cref="sailCutMax"/> s): how long, the speed lost, and where the enemy was before and after — "passed" when
    ///   she went from abaft our beam to before it (let her go by), "dropped" when from before it to abaft.
    /// Each carries the distance, her bearing off our bow and our angle off her bow at both ends, and the exchange of
    /// damage meanwhile (hers minus ours, as shares — the score of a move, M12).
    /// </summary>
    public class ManoeuvreWatch : MonoBehaviour
    {
        [Tooltip("Seconds of game time between looks")]
        public float interval = 0.25f;
        [Tooltip("A turn begins above this rate, deg/s ...")]
        public float turnStart = 1f;
        [Tooltip("... and ends after this long under turnEnd deg/s (or turning the other way), s")]
        public float turnSettle = 3f;
        public float turnEnd = 0.5f;
        [Tooltip("Turns smaller than this are not written, deg")]
        public float minTurn = 40f;
        [Tooltip("The sail order cut by this much (of the whole canvas) is a manoeuvre")]
        public float sailStep = 0.2f;
        [Tooltip("A sail cut is closed after this long if the sail was never set again, s")]
        public float sailCutMax = 120f;
        /// <summary>#140: a helm order beyond this the other way than the turn is "against the turn"</summary>
        const float HelmAgainstMin = 0.05f;

        /// <summary>A manoeuvre was written: ship, kind ("tack", "wear", "turn", "sailcut"), degrees turned (0 for a sail cut), seconds.</summary>
        public static event System.Action<ShipTeam, string, float, float> Done;
        /// <summary>A sail cut during which the enemy went from abaft the beam to before it (the record's "passed").</summary>
        public static event System.Action<ShipTeam> LetPass;

        struct View { public float dist, bearing, aspect, myMen, myHp, herMen, herHp; public ShipTeam foe; }

        class Track
        {
            public float heading; public bool has;
            // the turn
            public bool turning; public int sign; public float t0, total, stillSince, lastMoveAt, totalAtMove;
            public float speedIn, speedMin, sailIn, sailMin, twaIn, minAbsTwa, helmMax, plan, planDeg;
            public float wantLast; public int wantJumps; public ShipAI ai;   // #104: the bot's wanted heading jumping > 30° in the turn
            public int looks, helmAgainst;   // #140: looks in the turn, and those with the helm ordered against the turn
            public bool throughWind, throughStern; public float lastTwa; public string modeIn; public View viewIn;
            // the sail cut
            public float sailRef; public bool cutting; public float cutT0, cutFrom, cutLow, cutSpeedIn, cutSpeedMin; public string cutMode; public View cutView;
            public float cutClosing;
        }

        readonly Dictionary<ShipTeam, Track> tracks = new Dictionary<ShipTeam, Track>();
        readonly StringBuilder sb = new StringBuilder(256);
        float next;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Create()
        {
            var go = new GameObject("Manoeuvre Watch");
            DontDestroyOnLoad(go);
            go.AddComponent<ManoeuvreWatch>();
        }

        void OnEnable() => BattleManager.Began += OnBegan;
        void OnDisable() => BattleManager.Began -= OnBegan;
        void OnBegan(BattleManager.BattleMode mode) { tracks.Clear(); next = 0f; }

        /// <summary>The battle is over: what is still going on is written as it stands.</summary>
        public static void CloseAll()
        {
            var w = FindFirstObjectByType<ManoeuvreWatch>();
            if (w == null) return;
            foreach (var kv in w.tracks)
            {
                if (kv.Key == null) continue;
                if (kv.Value.turning) w.EndTurn(kv.Key, kv.Value);
                if (kv.Value.cutting) w.EndCut(kv.Key, kv.Value, "battle over");
            }
            w.tracks.Clear();
        }

        void Update()
        {
            using var perfTimer = SailingGame.Core.PerfTimer.Measure("ManoeuvreWatch");
            var rec = BattleRecorder.Instance;
            if (rec == null || !rec.Recording || Time.time < next) return;
            next = Time.time + interval;
            var wind = WindSystem.Instance;
            foreach (var ship in ShipTeam.All)
            {
                if (ship == null || !ship.isActiveAndEnabled || ship.Helm == null) continue;
                if (!tracks.TryGetValue(ship, out var tr)) tracks[ship] = tr = new Track { sailRef = ship.Helm.SailOrder };
                if (!ship.Fighting)
                {
                    if (tr.turning) EndTurn(ship, tr);
                    if (tr.cutting) EndCut(ship, tr, "out of the fight");
                    tr.has = false;
                    continue;
                }
                Look(ship, tr, wind);
            }
        }

        static float SignedTwa(WindSystem wind, Vector3 bow) =>
            wind != null ? Vector3.SignedAngle(bow, -wind.DirectionVector, Vector3.up) : 0f;

        static string ModeOf(ShipTeam ship)
        {
            var ai = ship.GetComponent<ShipAI>();
            return ai != null && ai.enabled ? ai.CurrentMode.ToString() : "player";
        }

        static View See(ShipTeam ship)
        {
            var v = new View();
            float best = float.MaxValue;
            foreach (var o in ShipTeam.All)
            {
                if (o == null || o == ship || o.team == ship.team || !o.isActiveAndEnabled) continue;
                float d = (o.transform.position - ship.transform.position).sqrMagnitude;
                if (d < best) { best = d; v.foe = o; }
            }
            if (v.foe == null) return v;
            Vector3 to = v.foe.transform.position - ship.transform.position;
            to.y = 0f;
            Vector3 bow = ship.Helm.Bow, herBow = v.foe.Helm != null ? v.foe.Helm.Bow : v.foe.transform.forward;
            v.dist = to.magnitude;
            v.bearing = Vector3.SignedAngle(bow, to, Vector3.up);
            v.aspect = Vector3.Angle(herBow, -to);
            if (ship.Damage != null) { v.myMen = ship.Damage.Crew; v.myHp = ship.Damage.HullHP; }
            if (v.foe.Damage != null) { v.herMen = v.foe.Damage.Crew; v.herHp = v.foe.Damage.HullHP; }
            return v;
        }

        void Look(ShipTeam ship, Track tr, WindSystem wind)
        {
            var h = ship.Helm;
            Vector3 bow = h.Bow;
            float heading = Mathf.Atan2(bow.x, bow.z) * Mathf.Rad2Deg;
            float twa = SignedTwa(wind, bow);
            if (!tr.has) { tr.has = true; tr.heading = heading; tr.lastTwa = twa; return; }
            float d = Mathf.DeltaAngle(tr.heading, heading);
            tr.heading = heading;
            float rate = d / Mathf.Max(interval, 0.01f);

            // ---------------- the turn
            if (!tr.turning)
            {
                if (Mathf.Abs(rate) >= turnStart)
                {
                    tr.turning = true; tr.sign = rate > 0f ? 1 : -1; tr.t0 = Time.time - interval; tr.total = d;
                    tr.lastMoveAt = Time.time; tr.totalAtMove = d; tr.stillSince = -1f;
                    tr.speedIn = tr.speedMin = h.Speed; tr.sailIn = tr.sailMin = h.SailSet; tr.twaIn = tr.lastTwa;
                    tr.minAbsTwa = Mathf.Min(Mathf.Abs(tr.lastTwa), Mathf.Abs(twa)); tr.helmMax = Mathf.Abs(h.HelmOrder);
                    tr.throughWind = tr.throughStern = false; tr.modeIn = ModeOf(ship); tr.viewIn = See(ship);
                    var ai = ship.GetComponent<ShipAI>();
                    tr.plan = ai != null ? ai.LastTurnPlan : -1f;   // what the bot's turn model reckoned it would take
                    tr.planDeg = ai != null ? ai.LastTurnPlanDeg : 0f;   // ...and for how many degrees (v41)
                    tr.ai = ai; tr.wantJumps = 0; tr.wantLast = ai != null ? ai.WantedHeading : 0f;
                    tr.looks = 1; tr.helmAgainst = h.HelmOrder * tr.sign < -HelmAgainstMin ? 1 : 0;
                }
            }
            else
            {
                tr.total += d;
                tr.speedMin = Mathf.Min(tr.speedMin, h.Speed);
                tr.sailMin = Mathf.Min(tr.sailMin, h.SailSet);
                tr.minAbsTwa = Mathf.Min(tr.minAbsTwa, Mathf.Abs(twa));
                tr.helmMax = Mathf.Max(tr.helmMax, Mathf.Abs(h.HelmOrder));
                tr.looks++;
                if (h.HelmOrder * tr.sign < -HelmAgainstMin) tr.helmAgainst++;   // #140: the helm held against the turn
                // 2026-12-12 (#104): the record's turn is one swing, which may carry several orders; the plan is the first
                // one's. A jump of the wanted heading over 30° is a new order: "wantJumps" 0 = the turn went where it was planned
                if (tr.ai != null && Mathf.Abs(Mathf.DeltaAngle(tr.wantLast, tr.ai.WantedHeading)) > 30f) { tr.wantJumps++; tr.wantLast = tr.ai.WantedHeading; }
                bool onward = rate * tr.sign >= turnEnd;
                if (onward) { tr.lastMoveAt = Time.time; tr.totalAtMove = tr.total; tr.stillSince = -1f; }
                else if (tr.stillSince < 0f) tr.stillSince = Time.time;
                if (!onward && Time.time - tr.stillSince >= turnSettle) EndTurn(ship, tr);
            }
            if (tr.turning && Mathf.Sign(twa) != Mathf.Sign(tr.lastTwa) && Mathf.Abs(twa - tr.lastTwa) < 180f)
            {
                if (Mathf.Abs(twa) < 90f) tr.throughWind = true;   // her bow went through the wind's eye
            }
            else if (tr.turning && Mathf.Sign(twa) != Mathf.Sign(tr.lastTwa)) tr.throughStern = true;   // ±180: her stern did
            tr.lastTwa = twa;

            // ---------------- the sail cut
            float order = h.SailOrder;
            if (!tr.cutting)
            {
                if (order <= tr.sailRef - sailStep)
                {
                    tr.cutting = true; tr.cutT0 = Time.time; tr.cutFrom = tr.sailRef; tr.cutLow = order;
                    tr.cutSpeedIn = tr.cutSpeedMin = h.Speed; tr.cutMode = ModeOf(ship); tr.cutView = See(ship);
                    var f = tr.cutView.foe;
                    Vector3 rv = f != null ? f.Velocity - ship.Velocity : Vector3.zero; rv.y = 0f;
                    Vector3 to = f != null ? f.transform.position - ship.transform.position : Vector3.forward; to.y = 0f;
                    tr.cutClosing = f != null ? -Vector3.Dot(rv, to.normalized) : 0f;
                }
                else if (order > tr.sailRef) tr.sailRef = order;
                else tr.sailRef = Mathf.MoveTowards(tr.sailRef, order, 0.02f * interval);   // small cuts add up only slowly
            }
            else
            {
                tr.cutLow = Mathf.Min(tr.cutLow, order);
                tr.cutSpeedMin = Mathf.Min(tr.cutSpeedMin, h.Speed);
                if (order >= tr.cutLow + sailStep) EndCut(ship, tr, "set again");
                else if (Time.time - tr.cutT0 >= sailCutMax) EndCut(ship, tr, "kept in");
            }
        }

        void EndTurn(ShipTeam ship, Track tr)
        {
            tr.turning = false;
            float deg = tr.totalAtMove, dur = tr.lastMoveAt - tr.t0;
            if (Mathf.Abs(deg) < minTurn || ship.Helm == null) return;
            var h = ship.Helm;
            var now = See(ship);
            string kind = tr.throughWind ? "tack" : tr.throughStern ? "wear" : "turn";
            sb.Clear();
            S("ship", ship.name); B("player", BattleRecorder.Human(ship)); S("kind", kind); B("about", Mathf.Abs(deg) >= 150f);
            N("deg", deg); N("dur", dur); N("began", BattleRecorder.Instance.Elapsed - (Time.time - tr.t0));
            N("speedIn", tr.speedIn); N("speedMin", tr.speedMin); N("speedOut", h.Speed);
            N("sailIn", tr.sailIn); N("sailMin", tr.sailMin); N("sailOut", h.SailSet);
            N("twaIn", tr.twaIn); N("twaOut", tr.lastTwa); N("twaMin", tr.minAbsTwa); N("helmMax", tr.helmMax);
            if (tr.plan > 0f) { N("plan", tr.plan); N("planDeg", tr.planDeg); N("wantJumps", tr.wantJumps); }
            // #140: the bot's wanted heading still ahead of the bow at the end, along the turn (+ = short of it, - = past it);
            // the share of the turn's looks (to its settling) with the helm ordered against the turn
            if (tr.ai != null && tr.ai.enabled)
                N("wantShort", Mathf.DeltaAngle(Mathf.Atan2(h.Bow.x, h.Bow.z) * Mathf.Rad2Deg, tr.ai.WantedHeading) * tr.sign);
            if (tr.looks > 0) N("helmAgainst", tr.helmAgainst / (float)tr.looks);
            S("modeIn", tr.modeIn); S("modeOut", ModeOf(ship));
            Views(ship, tr.viewIn, now);
            Write(ship, "turn", kind, deg, dur);
        }

        void EndCut(ShipTeam ship, Track tr, string how)
        {
            tr.cutting = false;
            if (ship.Helm == null) return;
            var h = ship.Helm;
            tr.sailRef = h.SailOrder;
            var now = See(ship);
            float dur = Time.time - tr.cutT0;
            // Where she was: before our beam (|bearing| under 90°) or abaft it
            bool wasAbaft = Mathf.Abs(tr.cutView.bearing) > 90f, isAbaft = Mathf.Abs(now.bearing) > 90f;
            sb.Clear();
            S("ship", ship.name); B("player", BattleRecorder.Human(ship)); S("ended", how);
            N("from", tr.cutFrom); N("low", tr.cutLow); N("to", h.SailOrder); N("dur", dur);
            N("began", BattleRecorder.Instance.Elapsed - dur);
            N("speedIn", tr.cutSpeedIn); N("speedMin", tr.cutSpeedMin); N("speedOut", h.Speed); N("closingIn", tr.cutClosing);
            B("passed", wasAbaft && !isAbaft); B("dropped", !wasAbaft && isAbaft);
            if (wasAbaft && !isAbaft) LetPass?.Invoke(ship);
            S("modeIn", tr.cutMode); S("modeOut", ModeOf(ship));
            Views(ship, tr.cutView, now);
            Write(ship, "sailcut", "sailcut", 0f, dur);
        }

        void Views(ShipTeam ship, View a, View b)
        {
            if (a.foe == null) return;
            S("foe", a.foe.name);
            N("distIn", a.dist); N("bearingIn", a.bearing); N("aspectIn", a.aspect);
            if (b.foe == a.foe) { N("distOut", b.dist); N("bearingOut", b.bearing); N("aspectOut", b.aspect); }
            if (ship.Damage != null && a.foe.Damage != null)
                N("exchange", BattleRecorder.Exchange(ship, a.foe, a.myMen, a.myHp, a.herMen, a.herHp));
        }

        void Write(ShipTeam ship, string line, string kind, float deg, float dur)
        {
            BattleRecorder.Instance?.Raw(line, sb.ToString());
            Done?.Invoke(ship, kind, deg, dur);
        }

        void Sep() { if (sb.Length > 0) sb.Append(','); }
        void S(string k, string v) { Sep(); sb.Append('"').Append(k).Append("\":\"").Append((v ?? "").Replace("\\", "/").Replace("\"", "'")).Append('"'); }
        void N(string k, float v) { Sep(); sb.Append('"').Append(k).Append("\":").Append(float.IsFinite(v) ? v.ToString("0.###", CultureInfo.InvariantCulture) : "null"); }
        void B(string k, bool v) { Sep(); sb.Append('"').Append(k).Append("\":").Append(v ? "true" : "false"); }
    }
}
