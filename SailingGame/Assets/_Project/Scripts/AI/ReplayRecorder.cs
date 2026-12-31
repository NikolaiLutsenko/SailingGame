using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SailingGame.Combat;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.UI;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // the battle's clock, as BattleRecorder's (M20.12)

namespace SailingGame.AI
{
    /// <summary>
    /// The detailed record of a battle with a player, for its replay (MECHANICS.md M11.11): Logs/replays/replay_&lt;id&gt;.jsonl,
    /// the id and the clock of the battle's BattleRecorder file. Never in the arena, never while a replay plays. It only reads.
    /// Lines ("e"): head — how to begin the same battle again and its ships; p — a ship's pose and state, 10 a second;
    /// g — a side of a ship's guns, 5 a second: load, shot, the nearest enemy against its sector and reach and, for a bot, why
    /// it does not fire with the numbers (ShipAI.Sight); k — a bot's thought; f — a broadside; r — what it did; end.
    /// Next to it replay_&lt;id&gt;.info.json: what the list of replays shows.
    /// </summary>
    public class ReplayRecorder : MonoBehaviour
    {
        const float PoseEvery = 0.1f, GunsEvery = 0.2f, AfterEnd = 15f;

        public static ReplayRecorder Instance { get; private set; }
        /// <summary>A replay is being loaded or played: the battle begun for its world is not recorded.</summary>
        public static bool Suspended;
        /// <summary>The last battle recorded in this run of the game (null: none).</summary>
        public static string LastId { get; private set; }
        public static string Dir => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs", "replays");

        [System.Serializable]
        public class Info
        {
            public string id, when, label, outcome;
            public float duration;
            public string version;
            /// <summary>The player's own name for the record (empty: none). A named record is not cleaned away (Tools/cleanup.ps1).</summary>
            public string name;
        }

        /// <summary>The battle whose record is being written now (null: none).</summary>
        public static string RecordingId => Instance != null && Instance.file != null ? Instance.id : null;

        public static string InfoPath(string id) => Path.Combine(Dir, $"replay_{id}.info.json");

        /// <summary>Gives a record the player's name (empty: takes it away).</summary>
        public static bool Rename(string id, string name)
        {
            try
            {
                var of = JsonUtility.FromJson<Info>(File.ReadAllText(InfoPath(id)));
                of.name = name;
                File.WriteAllText(InfoPath(id), JsonUtility.ToJson(of));
                // the record still being written keeps its own copy and writes it again at the end
                if (Instance != null && Instance.info != null && Instance.info.id == id) Instance.info.name = name;
                return true;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[Replay] {id} not renamed: {e.Message}");
                return false;
            }
        }

        class Ship
        {
            public ShipTeam team; public ShipCannons guns; public ShipAI ai; public ShipSails sails; public ShipMasts masts;
            public ShipFire fire; public ShipCrewOrders crew; public int role;
        }

        readonly List<Ship> ships = new List<Ship>();
        readonly StringBuilder sb = new StringBuilder(512);
        StreamWriter file;
        BattleManager battle;
        Info info;
        string id;
        float started, nextPose, nextGuns, nextFlush, endedAt, last;
        bool headWritten;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Create()
        {
            Suspended = false;
            LastId = null;
            var go = new GameObject("Replay Recorder");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<ReplayRecorder>();
        }

        void OnEnable()
        {
            ShipCannons.VolleyFired += OnVolley;
            ShipAI.Thought += OnThought;
        }

        void OnDisable()
        {
            ShipCannons.VolleyFired -= OnVolley;
            ShipAI.Thought -= OnThought;
            Close("quit");
        }

        /// <summary>BattleRecorder has begun its file: the same id and clock.</summary>
        public void BeginBattle(BattleManager manager, string battleId, float startedAt)
        {
            Close("new battle");
            if (Suspended || manager == null || string.IsNullOrEmpty(battleId)) return;
            battle = manager;
            id = battleId;
            started = startedAt;
            headWritten = false;
            nextPose = nextGuns = 0f;
            endedAt = -1f;
            last = 0f;
            try
            {
                Directory.CreateDirectory(Dir);
                file = new StreamWriter(Path.Combine(Dir, $"replay_{id}.jsonl"), false, new UTF8Encoding(false));
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[Replay] cannot write the replay: {e.Message}");
                file = null;
            }
        }

        public void Ended(string outcome)
        {
            if (file == null || !headWritten) return;
            endedAt = T;
            info.outcome = outcome;
            Begin("end"); Str("x", outcome); End();
        }

        public void Close(string why)
        {
            if (file == null) return;
            try { file.Dispose(); }
            catch (System.Exception e) { Debug.LogWarning($"[Replay] {e.Message}"); }
            file = null;
            if (!headWritten) return;
            info.duration = last;
            WriteInfo();
            Debug.Log($"[Replay] battle {id} recorded, {last:F0} s ({why})");
        }

        void WriteInfo()
        {
            try { File.WriteAllText(InfoPath(id), JsonUtility.ToJson(info)); }
            catch (System.Exception e) { Debug.LogWarning($"[Replay] {e.Message}"); }
        }

        float T => Time.time - started;

        void WriteHead()
        {
            headWritten = true;
            ships.Clear();
            Add(battle.player, 0);
            // Roles: 0 the player's ship, 1–2 the first two enemies, 3 the first ally (as before #214); a fleet's further
            // ships: 10 + i the enemy number i (from 2), 20 + j the ally number j (from 1)
            for (int i = 0; battle.enemies != null && i < battle.enemies.Length; i++)
                if (battle.enemies[i] != null && battle.enemies[i].gameObject.activeInHierarchy) Add(battle.enemies[i].GetComponent<ShipTeam>(), RoleOfEnemy(i));
            if (battle.ally != null && battle.ally.gameObject.activeInHierarchy) Add(battle.ally.GetComponent<ShipTeam>(), 3);
            for (int j = 0; battle.allies != null && j < battle.allies.Length; j++)
                if (battle.allies[j] != null && battle.allies[j].gameObject.activeInHierarchy) Add(battle.allies[j].GetComponent<ShipTeam>(), RoleOfAlly(j));

            var window = FindFirstObjectByType<ShipSelectWindow>();
            var setup = QuickStart.Capture(battle, window != null ? window.PlayerTitle : "", window != null ? window.EnemyTitle : "", 0, 0);
            if (window != null) window.FillSides(setup);
            var islands = SailingGame.World.IslandMap.Instance;
            info = new Info { id = id, when = System.DateTime.Now.ToString("dd.MM HH:mm"), label = QuickStart.LabelOf(setup), outcome = "", version = BotKnowledge.MechanicsVersion.ToString() };
            LastId = id;
            WriteInfo();
            Begin("head");
            Str("id", id); Str("version", info.version); Str("when", info.when); Str("label", info.label);
            if (islands != null) { Num("mx", islands.Offset.x); Num("mz", islands.Offset.z); }
            sb.Append(",\"setup\":").Append(JsonUtility.ToJson(setup));
            sb.Append(",\"ships\":[");
            for (int i = 0; i < ships.Count; i++)
            {
                var s = ships[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"i\":").Append(i);
                Str("name", s.team.name); Int("role", s.role); Int("team", s.team.team);
                Str("captain", s.ai != null && s.ai.enabled && s.ai.Captain != null ? s.ai.Captain.name : "");
                if (s.team.Damage != null) { Num("hpMax", s.team.Damage.StructureMax);
                    if (s.guns != null) { Int("gp", s.guns.GunCount(Broadside.Port)); Int("gs", s.guns.GunCount(Broadside.Starboard)); } Int("crewMax", s.team.Damage.crewMax); }
                sb.Append('}');
            }
            sb.Append(']');
            End();
        }

        public static int RoleOfEnemy(int i) => i < 2 ? 1 + i : 10 + i;
        public static int RoleOfAlly(int j) => j == 0 ? 3 : 20 + j;

        void Add(ShipTeam t, int role)
        {
            if (t == null) return;
            ships.Add(new Ship
            {
                team = t, role = role, guns = t.GetComponent<ShipCannons>(), ai = t.GetComponent<ShipAI>(), sails = t.GetComponent<ShipSails>(),
                masts = t.GetComponent<ShipMasts>(), fire = t.GetComponent<ShipFire>(), crew = t.GetComponent<ShipCrewOrders>(),
            });
        }

        // After everyone's Update: the poses and the bots' gunnery of this frame
        void LateUpdate()
        {
            if (file == null || battle == null || BattleManager.Loading) return;
            using var perf = SailingGame.Core.PerfTimer.Measure("Replay");
            if (!headWritten) WriteHead();
            float t = T;
            last = t;
            if (endedAt >= 0f && t - endedAt > AfterEnd) { Close("the battle is over"); return; }
            if (t >= nextPose)
            {
                nextPose = t + PoseEvery;
                for (int i = 0; i < ships.Count; i++) Pose(i);
            }
            if (t >= nextGuns)
            {
                nextGuns = t + GunsEvery;
                for (int i = 0; i < ships.Count; i++)
                    if (Here(ships[i]) && ships[i].guns != null) { Side(i, Broadside.Port); Side(i, Broadside.Starboard); }
            }
            if (t >= nextFlush || nextFlush > t + 2f) { nextFlush = t + 1f; file.Flush(); }
        }

        static bool Here(Ship s) => s.team != null && s.team.isActiveAndEnabled;

        void Pose(int i)
        {
            var s = ships[i];
            if (!Here(s)) return;
            var tr = s.team.transform;
            Vector3 p = tr.position, r = tr.eulerAngles;
            var ocean = OceanFFT.Instance;
            var h = s.team.Helm;
            var d = s.team.Damage;
            Begin("p"); Int("s", i);
            Num("x", p.x); Num("y", p.y); Num("z", p.z); Num("w", ocean != null ? ocean.GetWaterHeight(p) : 0f);
            Num("ex", r.x); Num("ey", r.y); Num("ez", r.z);
            if (h != null) { Num("v", h.Speed); Num("h", h.HelmOrder); Num("rd", h.Rudder); }
            if (s.sails != null) Int("st", s.sails.Tier + (s.sails.ByKind ? 10 : 0));   // 10+: the order by kind (#386)
            if (d != null)
            {
                Num("hp", d.StructureHP); Int("cr", d.Crew); Num("fl", d.Flooding); Num("rg", d.SailPower);
                // 2026-12-15 (#187): her hull in parts (armour left 0..1: port, starboard, bow, stern; "av" marks a record that
                // has them), the sail handlers and gunners left, the guns not wrecked a side
                Int("av", 1); Num("a0", d.ArmourHealth(ShipDamage.HullPart.Port)); Num("a1", d.ArmourHealth(ShipDamage.HullPart.Starboard));
                Num("a2", d.ArmourHealth(ShipDamage.HullPart.Bow)); Num("a3", d.ArmourHealth(ShipDamage.HullPart.Stern));
                Int("dc", d.DeckCrewLeft); Int("gc", d.GunCrewLeft);
                if (s.guns != null) { Int("g0", s.guns.AliveCount(Broadside.Port)); Int("g1", s.guns.AliveCount(Broadside.Starboard)); }
            }
            if (s.fire != null && s.fire.Count > 0) Int("fi", s.fire.Count);
            if (s.masts != null)
            {
                int down = 0;
                for (int m = 0; m < s.masts.Count; m++) if (s.masts.IsDown(m)) down |= 1 << m;
                if (down != 0) Int("md", down);
            }
            if (s.crew != null && s.crew.Busy) Str("du", ShipCrewOrders.DutyText(s.crew.Duty));
            if (s.ai != null && s.ai.enabled)
            {
                Str("mo", ShipAI.Ua(s.ai.CurrentMode)); Num("wt", Mathf.Repeat(s.ai.WantedHeading, 360f)); Int("vt", s.ai.VolleyTurnSide + 1);
            }
            End();
        }

        readonly System.Text.StringBuilder mask = new System.Text.StringBuilder();   // "gm": which of the side's guns can fire, if not all

        void Side(int i, Broadside side)
        {
            var s = ships[i];
            var c = s.guns;
            var shot = c.LoadedAmmo(side);
            int loaded = 0, can = 0;
            float load = 0f;
            mask.Length = 0;
            for (int g = 0; g < c.cannons.Length; g++)
            {
                if (c.cannons[g].side != side || c.cannons[g].pivot == null) continue;
                bool fires = c.CanFire(g);
                mask.Append(fires ? '1' : '0');
                if (!fires) continue;
                can++;
                float l = c.PerGun ? c.GunLoad(g) : c.ReloadProgress(side);
                load += l;
                if (l >= 1f) loaded++;
            }
            Begin("g"); Int("s", i); Int("b", (int)side); Int("k", shot != null ? (int)shot.kind : 0);
            Int("gn", can); if (can < mask.Length) Str("gm", mask.ToString()); Int("ld", loaded); Num("pr", can > 0 ? load / can : 0f); Num("rl", c.ReloadRemaining(side));
            Num("bl", c.Bloom(side)); Num("rc", c.Reach(shot));
            var foe = Foe(s.team);
            if (foe != null)
            {
                Vector3 at = foe.transform.position;
                Vector3 to = at - s.team.transform.position; to.y = 0f;
                Num("d", to.magnitude);
                Int("br", c.BearingGuns(side, at, out _));
                Num("ms", OffSector(c, side, at));
            }
            if (s.ai != null && s.ai.enabled)
            {
                var a = s.ai.Sight(side);
                Str("x", a.why ?? "");
                if (a.numbers)
                {
                    Int("nu", 1); Num("ch", a.chance); Num("se", a.settled); Num("nd", a.need); Num("fu", a.full);
                    Num("wb", a.wantBloom); Num("bs", a.bearShare); Num("sn", a.sinA); Num("lo", a.lossOk); Num("ad", a.dist); Num("ar", a.reach);
                    if (a.lastChance) Int("lc", 1);
                }
            }
            End();
        }

        /// <summary>How far the point is out of the side's sector (every gun's traverse together), degrees; 0 = in it.</summary>
        static float OffSector(ShipCannons c, Broadside side, Vector3 point)
        {
            float best = 180f;
            for (int g = 0; g < c.cannons.Length; g++)
            {
                var gun = c.cannons[g];
                if (gun.side != side || gun.pivot == null || !c.CanFire(g)) continue;
                Vector3 to = point - gun.MuzzlePosition; to.y = 0f;
                best = Mathf.Min(best, Vector3.Angle(c.FireLine(gun), to));
            }
            return Mathf.Max(0f, best - c.TraverseLimit);
        }

        static ShipTeam Foe(ShipTeam ship)
        {
            ShipTeam foe = null;
            float best = float.MaxValue;
            foreach (var o in ShipTeam.All)
            {
                if (o == null || o.team == ship.team || !o.isActiveAndEnabled) continue;
                float d = (o.transform.position - ship.transform.position).sqrMagnitude;
                if (d < best) { best = d; foe = o; }
            }
            return foe;
        }

        int IndexOf(Component c)
        {
            for (int i = 0; i < ships.Count; i++) if (ships[i].team != null && ships[i].team.gameObject == c.gameObject) return i;
            return -1;
        }

        void OnThought(ShipAI ai, string text)
        {
            if (file == null || !headWritten) return;
            int i = IndexOf(ai);
            if (i < 0) return;
            Begin("k"); Int("s", i); Str("x", text); End();
        }

        void OnVolley(ShipCannons c, Broadside side, int volley, int guns, AmmoType ammo)
        {
            if (file == null || !headWritten) return;
            int i = IndexOf(c);
            if (i < 0) return;
            Begin("f"); Int("s", i); Int("b", (int)side); Int("k", ammo != null ? (int)ammo.kind : 0); Int("gn", guns); Int("vo", volley);
            if (c.TryGetAimPoint(side, out Vector3 p)) { Int("am", 1); Num("x1", p.x); Num("z1", p.z); }
            End();
        }

        /// <summary>BattleRecorder has counted what a broadside did.</summary>
        public void Result(int volley, int hits, int crew, float hp, int guns, int masts)
        {
            if (file == null || !headWritten) return;
            Begin("r"); Int("vo", volley); Int("hi", hits); Int("cr", crew); Num("hp", hp); Int("gu", guns); Int("ma", masts); End();
        }

        // ------------------------------------------------------------------ JSON

        void Begin(string kind)
        {
            sb.Clear();
            sb.Append("{\"e\":\"").Append(kind).Append("\",\"t\":").Append(T.ToString("0.00", CultureInfo.InvariantCulture));
        }
        void End() { sb.Append('}'); file.WriteLine(sb.ToString()); }
        void Str(string k, string v) =>
            sb.Append(",\"").Append(k).Append("\":\"").Append((v ?? "").Replace("\\", "/").Replace("\"", "'").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ')).Append('"');
        void Num(string k, float v) => sb.Append(",\"").Append(k).Append("\":").Append((float.IsFinite(v) ? v : 0f).ToString("0.###", CultureInfo.InvariantCulture));
        void Int(string k, int v) => sb.Append(",\"").Append(k).Append("\":").Append(v);
    }
}
