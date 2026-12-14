using System.Collections.Generic;
using SailingGame.AI;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The battle log, a fixed-size window in the lower-right corner. The whole battle is kept and scrolls (wheel or the
    /// bar), newest on top. Two tabs:
    /// - SHORT: every broadside — who fired, the shot (icon), side and guns; once its last ball is done what it did:
    ///   guns dismounted, men killed, holes below the waterline (icons), hull HP, masts; or a miss.
    /// - FULL: the same broadsides with the distance, where the balls struck (hull / below water / sails / spars / deck)
    ///   and, for the AI's, how many hits its model expected; and between them the AI's mind: its character for the
    ///   battle, what it knows from earlier battles, every decision and what it tried, how its accuracy model moved,
    ///   and every move scored (good / bad over the next 20 s, both ships).
    /// 40% see-through; solid while the mouse is over it (a click there does not fire the guns). Cleared when a battle
    /// begins. Made by itself at start.
    /// In a visual-check run (M11.10) a third button and the check list in the log's place, open from the start.
    /// </summary>
    public class BattleLogPanel : MonoBehaviour
    {
        [Tooltip("Window size at 1080 p, pixels (scaled with the screen height)")]
        public Vector2 size = new Vector2(500f, 300f);
        [Tooltip("Opacity while the mouse is not over it (0.6 = 40% see-through)")]
        [Range(0f, 1f)] public float idleOpacity = 0.6f;
        [Tooltip("Entries kept (the oldest go past this)")]
        public int maxEntries = 2000;

        class Volley
        {
            public int id;
            public int ver;          // bumped on every change: the cached text and row height are redone only then
            public string detail;
            public int detailVer = -1;
            public float t, dist, expected = -1f;
            public string shooter;
            public bool player;
            public AmmoKind ammo;
            public Broadside side;
            public int guns;
            public bool landed;
            public int hits, crew, gunsLost, masts, hull, below, sails, spars, deck;
            public int glances, ins, pens, rakes, rakeCrew, rakeGuns;   // MECHANICS.md M3.9, M3.10
            public float suppress;   // seconds added to her reload (M5.7)
            public readonly Dictionary<string, int> where = new Dictionary<string, int>();
            public float hp;
        }

        class Entry
        {
            public float t;
            public Volley volley;   // a broadside, or
            public string text;     // a line about the AI's mind / a move
            public string brief;    // set: shown in Short too, as this one line (a collision)
            public Color color;
            // The row height, measured once per width / tab / change (measuring every row every frame made ~800 KB of garbage)
            public float h = -1f, hWidth;
            public bool hFull;
            public int hVer;
        }

        static Rect panel, buttons;
        // (2026-12-11, the user) closed by default: two buttons in the corner, the log slides up from the bottom of the
        // screen on a click and back down on the next; closed, it is neither laid out nor drawn
        bool open;
        float slide;   // 0 hidden .. 1 in place
        const float SlideTime = 0.25f;
        readonly List<Entry> entries = new List<Entry>();
        readonly Dictionary<int, Volley> byVolley = new Dictionary<int, Volley>();
        float battleStart;
        bool full;
        bool check;   // the check list is shown, not the log (M11.10)
        Vector2 scroll;
        GUIStyle text, title, small, wrap, tab;

        static readonly Color Blue = new Color(0.65f, 0.85f, 1f), Red = new Color(1f, 0.6f, 0.5f), Dmg = new Color(1f, 0.92f, 0.7f),
                              Mind = new Color(0.85f, 0.8f, 1f), Good = new Color(0.55f, 1f, 0.55f), Bad = new Color(1f, 0.5f, 0.45f),
                              Dim = new Color(1f, 1f, 1f, 0.55f);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<BattleLogPanel>() != null) return;
            var go = new GameObject("Battle Log Panel");
            DontDestroyOnLoad(go);
            go.AddComponent<BattleLogPanel>();
        }

        /// <summary>True when the mouse (Input System position: origin at the bottom left) is over the panel.</summary>
        public static bool Blocks(Vector2 mouseScreen)
        {
            var gui = new Vector2(mouseScreen.x, Screen.height - mouseScreen.y);
            return (panel.width > 0f && panel.Contains(gui)) || (buttons.width > 0f && buttons.Contains(gui)) || RunTimer.Blocks(gui);
        }

        void OnEnable()
        {
            ShipCannons.VolleyFired += OnFired;
            ShipDamage.HitDone += OnHit;
            CannonballSystem.VolleyLanded += OnLanded;
            BattleManager.Began += OnBegan;
            BattleRecorder.MoveScored += OnMove;
            ShipAI.Thought += OnThought;
            ShipCollisions.Collided += OnCollided;
            ShipCollisions.HitShore += OnHitShore;
            ShipCollisions.Shoal += OnShoal;
            battleStart = Time.time;
            if (CheckList.Loaded) { open = check = true; slide = 1f; }
        }

        void OnDisable()
        {
            ShipCannons.VolleyFired -= OnFired;
            ShipDamage.HitDone -= OnHit;
            CannonballSystem.VolleyLanded -= OnLanded;
            BattleManager.Began -= OnBegan;
            BattleRecorder.MoveScored -= OnMove;
            ShipAI.Thought -= OnThought;
            ShipCollisions.Collided -= OnCollided;
            ShipCollisions.HitShore -= OnHitShore;
            ShipCollisions.Shoal -= OnShoal;
            panel = buttons = default;
            LogOpen = false;
        }

        /// <summary>The log (not the check list) is open: GunLaying's deck view frees the cursor meanwhile (M10.8).</summary>
        public static bool LogOpen { get; private set; }

        void Update()
        {
            LogOpen = open && !check;
            float to = open ? 1f : 0f;
            if (slide != to) slide = Mathf.MoveTowards(slide, to, Time.unscaledDeltaTime / SlideTime);
        }

        /// <summary>A tab's button: opens the log on that tab, closes it if that tab is already up, else switches.</summary>
        void Toggle(bool wantFull)
        {
            if (open && !check && full == wantFull) { open = false; return; }
            if (full != wantFull) scroll = Vector2.zero;
            check = false;
            CheckList.Unfocus();
            full = wantFull;
            open = true;
        }

        void OnBegan(BattleManager.BattleMode mode)
        {
            entries.Clear();
            byVolley.Clear();
            scroll = Vector2.zero;
            battleStart = Time.time;
        }

        void Add(Entry e)
        {
            entries.Insert(0, e);   // the newest on top
            while (entries.Count > Mathf.Max(maxEntries, 10))
            {
                var old = entries[entries.Count - 1];
                if (old.volley != null) byVolley.Remove(old.volley.id);
                entries.RemoveAt(entries.Count - 1);
            }
        }

        // ------------------------------------------------------------------ broadsides

        void OnFired(ShipCannons who, Broadside side, int volley, int guns, AmmoType ammo)
        {
            if (volley == 0) return;
            var team = who.GetComponent<ShipTeam>();
            var v = new Volley
            {
                id = volley, t = Time.time - battleStart, shooter = who.name, player = who.GetComponent<PlayerShipInput>() != null,
                ammo = ammo != null ? ammo.kind : AmmoKind.Round, side = side, guns = guns, dist = NearestFoe(team, who.transform.position),
            };
            byVolley[volley] = v;
            Add(new Entry { t = v.t, volley = v });
        }

        static float NearestFoe(ShipTeam team, Vector3 from)
        {
            float best = -1f;
            foreach (var s in ShipTeam.All)
            {
                if (s == null || team == null || s.team == team.team || !s.isActiveAndEnabled) continue;
                float d = Vector3.Distance(s.transform.position, from);
                if (best < 0f || d < best) best = d;
            }
            return best;
        }

        void OnHit(ShipDamage ship, CannonballSystem.ShipHit h, int crew, float hp, int guns, int masts)
        {
            if (h.volley == 0 || !byVolley.TryGetValue(h.volley, out var v)) return;
            v.hits++;
            v.crew += crew;
            v.hp += hp;
            v.gunsLost += guns;
            v.masts += masts;
            v.ver++;
            var info = ship.LastHit;
            var loc = info.loc;
            if (h.part == HitPart.Hull && !h.exit)
            {
                if (h.glance) v.glances++; else v.ins++;
                if (info.pen) v.pens++;
                if (info.pen && h.end != 0) { v.rakes++; v.rakeCrew += crew; v.rakeGuns += guns; }
            }
            v.suppress += info.suppress;
            string key = loc.Key(HitLocation.GunDecks(ship.GetComponent<ShipCannons>()).Length, HitLocation.MastCount(ship));
            v.where[key] = v.where.TryGetValue(key, out int n) ? n + 1 : 1;
            switch (h.part)
            {
                case HitPart.Hull:
                    v.hull++;
                    // Below the waterline, from a shot that holes her (round, chain; not grape): water comes in
                    if (loc.level == HitLocation.Level.BelowWater && (h.ammo == null || h.ammo.holeScale > 0f)) v.below++;
                    break;
                case HitPart.Sail: v.sails++; break;
                case HitPart.Deck: v.deck++; break;
                default: v.spars++; break;
            }
        }

        void OnLanded(int volley)
        {
            if (byVolley.TryGetValue(volley, out var v)) { v.landed = true; v.ver++; }
        }

        void LateUpdate()
        {
            // The AI's expectation for its broadside (its own handler may come after ours)
            for (int i = 0; i < entries.Count && i < 20; i++)
            {
                var v = entries[i].volley;
                if (v != null && !v.player && v.expected < 0f && ShipAI.ExpectedByVolley.TryGetValue(v.id, out float e)) { v.expected = e; v.ver++; }
            }
        }

        // ------------------------------------------------------------------ collisions

        /// <summary>Ships ran into each other: in both tabs (short: one line; full: what each lost).</summary>
        void OnCollided(ShipCollisions.Impact i)
        {
            string Who(ShipTeam s) => s == null ? "?" : s.GetComponent<PlayerShipInput>() != null ? "Ти" : s.name;
            string Whom(ShipTeam s) => s == null ? "?" : s.GetComponent<PlayerShipInput>() != null ? "тебе" : s.name;
            string Lost(in ShipDamage.CollisionDamage d)
            {
                var parts = new List<string> { $"−{d.hp:F0} HP" };
                if (d.holes > 0) parts.Add($"{d.holes} пробоїн під водою");
                if (d.crew > 0) parts.Add($"−{d.crew} людей");
                if (d.guns > 0) parts.Add($"−{d.guns} гармат");
                if (d.rig > 0.05f) parts.Add($"фок-щогла −{d.rig:F0}%");
                if (d.mastDown) parts.Add("фок-щогла ВПАЛА");
                return string.Join(", ", parts);
            }
            bool weStruck = i.striker != null && i.striker.GetComponent<PlayerShipInput>() != null;
            bool weWereStruck = i.struck != null && i.struck.GetComponent<PlayerShipInput>() != null;
            bool mine = weStruck || weWereStruck;
            float ours = weStruck ? i.toStriker.hp : i.toStruck.hp, theirs = weStruck ? i.toStruck.hp : i.toStriker.hp;
            string what = i.kind == ShipCollisions.Kind.Ram ? $"{Who(i.striker)} таранить {Whom(i.struck)}"
                        : i.kind == ShipCollisions.Kind.HeadOn ? $"{Who(i.striker)} і {Who(i.struck)}: зіткнення ніс у ніс"
                        : $"{Who(i.striker)} і {Who(i.struck)}: зіткнення бортами";
            Add(new Entry
            {
                t = Time.time - battleStart,
                color = !mine ? Dmg : theirs >= ours ? Blue : Red,
                brief = $"{what} ({i.speed:F1} м/с): {(i.struck != null ? i.struck.name : "?")} −{i.toStruck.hp:F0} HP" +
                        (i.toStruck.holes > 0 ? $", {i.toStruck.holes} пробоїн" : "") + $"; {(i.striker != null ? i.striker.name : "?")} −{i.toStriker.hp:F0} HP",
                text = $"{what}: швидкість зближення {i.speed:F1} м/с, удар {i.energy:F1} МДж. " +
                       $"{(i.struck != null ? i.struck.name : "?")}: {Lost(i.toStruck)}. {(i.striker != null ? i.striker.name : "?")}: {Lost(i.toStriker)}.",
            });
        }

        /// <summary>A ship struck the ground (M16.5): in both tabs.</summary>
        void OnHitShore(ShipCollisions.ShoreImpact i)
        {
            bool mine = i.ship != null && i.ship.GetComponent<PlayerShipInput>() != null;
            string who = mine ? "Ти" : i.ship != null ? i.ship.name : "?";
            string what = i.ice ? "врізався в айсберг" : i.rock ? "врізався в скелі" : "сів на мілину";
            var d = i.damage;
            string lost = $"−{d.hp:F0} HP ({i.share * 100f:F1}% корпусу)" + (d.holes > 0 ? $", {d.holes} пробоїн під водою" : "") +
                          (d.crew > 0 ? $", −{d.crew} людей" : "");
            Add(new Entry
            {
                t = Time.time - battleStart,
                color = mine ? Red : Blue,
                brief = $"{who} {what} ({i.speed:F1} м/с): {lost}",
                text = $"{who} {what}: швидкість у {(i.ice ? "лід" : "берег")} {i.speed:F1} м/с, удар {i.energy:F1} МДж{(i.ice ? "" : $", дно — {i.bottom}")}. {lost}.",
            });
        }

        /// <summary>A big ship on a shoal (M16.6): in both tabs, going on and coming off (with what it cost).</summary>
        void OnShoal(ShipCollisions.ShoalEvent e)
        {
            bool mine = e.ship != null && e.ship.GetComponent<PlayerShipInput>() != null;
            string who = mine ? "Ти" : e.ship != null ? e.ship.name : "?";
            string line = e.on
                ? $"{who} на мілині ({e.speed:F1} м/с): хід і поворот повільніші, кіль треться об дно"
                : $"{who} зійшов з мілини: −{e.hp:F0} HP" + (e.holes > 0 ? $", {e.holes} пробоїн під водою" : "");
            Add(new Entry { t = Time.time - battleStart, color = mine ? Red : Blue, brief = line, text = line + "." });
        }

        // ------------------------------------------------------------------ the AI's mind and the moves

        void OnMove(ShipTeam ship, bool player, string move, float dist, float score, float usual, string verdict)
        {
            string who = player ? "Ти" : ship != null ? ship.name : "?";
            Color c = verdict == "good" ? Good : verdict == "bad" ? Bad : Dim;
            string v = verdict == "good" ? "ВДАЛО" : verdict == "bad" ? "НЕВДАЛО" : "нейтрально";
            Add(new Entry
            {
                t = Time.time - battleStart, color = c,
                text = $"{who}: {MoveUa(move)} ({dist:F0} м) → {score * 100f:+0.0;-0.0}% {v}" +
                       (Mathf.Abs(usual) >= 0.005f ? $" (бій і так ішов {usual * 100f:+0.0;-0.0}%)" : ""),
            });
        }

        /// <summary>The captain's mind, in Ukrainian: character, knowledge, decisions, accuracy, shot worth, plans, position.</summary>
        void OnThought(ShipAI who, string what) =>
            Add(new Entry { t = Time.time - battleStart, color = Mind, text = $"{(who != null ? who.name : "?")}: {what}" });

        /// <summary>A move from the journal, in Ukrainian.</summary>
        static string MoveUa(string move)
        {
            switch (move)
            {
                case "sail in": return "прибрати вітрила";
                case "full sail": return "всі вітрила";
                case "hard over": return "кермо до краю";
                case "repairs": return "всі на ремонт";
                case "fight the fire": return "гасити пожежу";
                case "AI: fight on": return "бот: битися далі";
                case "AI: run with few men": return "бот: тікати, коли мало людей";
                case "AI: run": return "бот: відійти побитим";
                case "AI: close in": return "бот: зближуватись";
                case "AI: keep the range": return "бот: тримати дистанцію";
                case "AI: turn away": return "бот: відвернути";
                case "AI: hold on": return "бот: триматись";
                case "AI: put off repairs": return "бот: відкласти ремонт";
                case "AI: repair under fire": return "бот: ремонт під вогнем";
                case "AI: rake the cripple": return "бот: зайти в мертву зону ворога";
                case "ram": return "таран";
                case "AI: ram": return "бот: таран";
                case "AI: no ram": return "бот: не таранить";
                case "AI: reads the wind": return "бот: зважає на вітер";
                case "AI: ignores the wind": return "бот: не зважає на вітер";
            }
            string Ammo(string a) => a == "Round" ? "ядра" : a == "Chain" ? "книпелі" : a == "Grape" ? "картеч" : a;
            if (move.StartsWith("load ")) return "зарядити " + Ammo(move.Substring(5));
            if (move.StartsWith("volley "))
            {
                var parts = move.Split(' ');
                return parts.Length >= 3 ? $"залп: {Ammo(parts[1])} {parts[2]}" : move;
            }
            return move;
        }

        // ------------------------------------------------------------------ drawing

        void OnGUI()
        {
            float k = Screen.height / 1080f;
            float lh = Mathf.Round(20f * Mathf.Max(k, 0.75f));
            text ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip, padding = new RectOffset(0, 0, 0, 0) };
            title ??= new GUIStyle(text);   // one font and one size for the whole log (2026-12-11, the user)
            small ??= new GUIStyle(text);
            wrap ??= new GUIStyle(text) { wordWrap = true, alignment = TextAnchor.UpperLeft };
            tab ??= new GUIStyle(GUI.skin.button) { padding = new RectOffset(4, 4, 1, 1) };
            text.fontSize = title.fontSize = tab.fontSize = small.fontSize = wrap.fontSize = Mathf.RoundToInt(lh * 0.58f);

            float w = size.x * k, h = size.y * k, margin = 12f * k;
            Color keep = GUI.color;

            // The two buttons in the bottom right corner
            float bh = Mathf.Round(lh * 1.3f), bw1 = 64f * Mathf.Max(k, 0.75f), bw2 = 110f * Mathf.Max(k, 0.75f);
            var rFull = new Rect(Screen.width - margin - bw2, Screen.height - margin - bh, bw2, bh);
            var rShort = new Rect(rFull.x - 6f - bw1, rFull.y, bw1, bh);
            buttons = Rect.MinMaxRect(rShort.xMin, rShort.yMin, rFull.xMax, rFull.yMax);
            if (CheckList.Loaded)
            {
                float bw3 = 96f * Mathf.Max(k, 0.75f);
                var rCheck = new Rect(rShort.x - 6f - bw3, rFull.y, bw3, bh);
                buttons.xMin = rCheck.xMin;
                GUI.color = new Color(1f, 1f, 1f, open && check ? 1f : 0.75f);
                if (GUI.Button(rCheck, "Перевірка", tab))
                {
                    if (open && check) { open = false; CheckList.Unfocus(); }
                    else open = check = true;
                }
            }
            GUI.color = new Color(1f, 1f, 1f, open && !check && !full ? 1f : 0.75f);
            if (GUI.Button(rShort, "Лог", tab)) Toggle(false);
            GUI.color = new Color(1f, 1f, 1f, open && !check && full ? 1f : 0.75f);
            if (GUI.Button(rFull, "Повний лог", tab)) Toggle(true);
            GUI.color = keep;
            if (slide <= 0f) { panel = default; return; }   // closed: nothing laid out or drawn

            // The check list: as tall as it needs, up to 70% of the screen
            if (check) h = Mathf.Min(CheckList.Height(w - 26f, lh, text.fontSize) + 16f + lh, Screen.height * 0.7f);

            // The panel above the buttons, sliding up from below the screen's edge
            float restY = buttons.yMin - 6f - h;
            float e01 = 1f - (1f - slide) * (1f - slide) * (1f - slide);   // ease out
            panel = new Rect(Screen.width - w - margin, Mathf.Lerp(Screen.height + 4f, restY, e01), w, h);
            bool hover = panel.Contains(Event.current.mousePosition);
            float a = hover ? 1f : check ? 0.9f : idleOpacity;

            GUI.color = new Color(0.05f, 0.06f, 0.08f, 0.8f * a);
            GUI.DrawTexture(panel, HudIcons.White);

            // Header: the title of the tab shown
            GUI.color = new Color(1f, 1f, 1f, a);
            GUI.Label(new Rect(panel.x + 8f, panel.y + 4f, w - 16f, lh), check ? "ПЕРЕВІРИТИ: " + CheckList.Title : full ? "ПОВНИЙ ЛОГ БОЮ" : "ЛОГ БОЮ", title);

            var view = new Rect(panel.x + 4f, panel.y + 8f + lh, w - 8f, h - 12f - lh);
            if (check)
            {
                CheckList.Draw(view, lh, text.fontSize, a);
                GUI.color = keep;
                return;
            }

            // The rows: heights first (the scroll view needs the whole height)
            float inner = view.width - 18f;
            float total = 0f;
            foreach (var e in entries) total += RowHeight(e, lh, inner);
            GUI.color = new Color(1f, 1f, 1f, a);
            scroll = GUI.BeginScrollView(view, scroll, new Rect(0f, 0f, inner, Mathf.Max(total, view.height - 2f)));
            float y = 0f;
            foreach (var e in entries)
            {
                float rh = RowHeight(e, lh, inner);
                if (y + rh >= scroll.y && y <= scroll.y + view.height) DrawRow(e, 4f, y, inner, lh, a);
                y += rh;
            }
            GUI.EndScrollView();
            GUI.color = keep;
        }

        static readonly GUIContent measure = new GUIContent();

        float RowHeight(Entry e, float lh, float width)
        {
            if (!full) return e.volley != null || e.brief != null ? lh : 0f;
            int ver = e.volley != null ? e.volley.ver : 0;
            if (e.h >= 0f && e.hFull == full && Mathf.Abs(e.hWidth - width) < 0.5f && e.hVer == ver) return e.h;
            if (e.volley != null)
            {
                measure.text = Detail(e.volley);
                e.h = lh * 0.95f + wrap.CalcHeight(measure, width - lh * 1.6f - 4f) + 4f;
            }
            else
            {
                measure.text = e.text;
                e.h = Mathf.Max(lh, wrap.CalcHeight(measure, width - lh * 1.6f) + 3f);
            }
            e.hFull = full; e.hWidth = width; e.hVer = ver;
            return e.h;
        }

        void DrawRow(Entry e, float x, float y, float width, float lh, float a)
        {
            if (e.volley == null)
            {
                float x0 = x;
                if (!full)
                {
                    if (e.brief == null) return;
                    Label(ref x0, y, lh, $"{e.t:0}s", A(Dim, a), small, lh * 1.6f);
                    GUI.color = A(e.color, a);
                    GUI.Label(new Rect(x + lh * 1.6f, y + 2f, width - lh * 1.6f, lh), e.brief, text);
                    return;
                }
                Label(ref x0, y, lh, $"{e.t:0}s", A(Dim, a), small, lh * 1.6f);
                GUI.color = A(e.color, a);
                GUI.Label(new Rect(x + lh * 1.6f, y + 2f, width - lh * 1.6f, e.h > 0f ? e.h - 1f : lh), e.text, wrap);
                return;
            }

            var v = e.volley;
            Color who = v.player ? Blue : Red;
            Label(ref x, y, lh, $"{v.t:0}s", A(Dim, a), text, lh * 1.6f);
            Label(ref x, y, lh, v.player ? "You" : v.shooter, A(who, a), title, lh * 3.6f);
            Icon(ref x, y, lh, AmmoIcon(v.ammo), new Color(1f, 1f, 1f, a));
            Label(ref x, y, lh, $"{(v.side == Broadside.Port ? "P" : "S")}{v.guns}", A(Dim, a), text, lh * 1.5f);
            if (!v.landed) Label(ref x, y, lh, "…", A(Dim, a), text, lh);
            else if (v.hits == 0) Label(ref x, y, lh, "miss", A(Dim, a), text, lh * 2f);
            else
            {
                Color d = A(Dmg, a);
                if (v.gunsLost > 0) { Icon(ref x, y, lh, HudIcons.Gun, d); Label(ref x, y, lh, $"-{v.gunsLost}", d, text, 0f); }
                if (v.crew > 0) { Icon(ref x, y, lh, HudIcons.Crew, d); Label(ref x, y, lh, $"-{v.crew}", d, text, 0f); }
                if (v.below > 0) { Icon(ref x, y, lh, HudIcons.Leak, new Color(1f, 1f, 1f, a)); Label(ref x, y, lh, $"{v.below}", d, text, 0f); }
                if (v.hp >= 0.5f) Label(ref x, y, lh, $"-{v.hp:F0} HP", d, text, 0f);
                if (v.masts > 0) Label(ref x, y, lh, $"-{v.masts} mast", d, text, 0f);
            }
            if (!full) return;

            // Below: distance, where on her the balls struck, what the AI expected
            float x2 = lh * 1.6f + 4f, y2 = y + lh * 0.9f;
            string detail = Detail(v);
            GUI.color = A(Dim, a);
            GUI.Label(new Rect(x2, y2, width - x2, wrap.CalcHeight(new GUIContent(detail), width - x2) + 2f), detail, wrap);
        }

        string Detail(Volley v)
        {
            if (v.detailVer != v.ver || v.detail == null) { v.detail = BuildDetail(v); v.detailVer = v.ver; }
            return v.detail;
        }

        string BuildDetail(Volley v)
        {
            var sb = new System.Text.StringBuilder();
            if (v.dist > 0f) sb.Append($"{v.dist:F0} m");
            if (v.landed)
            {
                sb.Append($" · {v.hits} hits");
                if (v.hits > 0) sb.Append(": ").Append(BattleRecorder.WhereText(v.where));
            }
            if (v.glances > 0) sb.Append($" · рикошетів {v.glances}");
            if (v.ins > 0) sb.Append($" · пробито борт {v.pens} з {v.ins}");
            if (v.rakes > 0) sb.Append($" · поздовжній ({v.rakes}): {v.rakeCrew} людей, {v.rakeGuns} гармат");
            if (v.suppress >= 0.1f) sb.Append($" · перезарядку збито на {v.suppress:F1} с");
            if (v.expected >= 0f) sb.Append($" · AI expected {v.expected:F1}");
            return sb.ToString();
        }

        static Color A(Color c, float a) => new Color(c.r, c.g, c.b, c.a * a);

        static Texture2D AmmoIcon(AmmoKind k) => k switch
        {
            AmmoKind.Chain => HudIcons.ChainShot,
            AmmoKind.Grape => HudIcons.Grapeshot,
            _ => HudIcons.RoundShot,
        };

        static void Icon(ref float x, float y, float lh, Texture2D icon, Color c)
        {
            float hgt = lh * 0.8f, w = hgt * icon.width / (float)icon.height;
            GUI.color = c;
            GUI.DrawTexture(new Rect(x, y + (lh - hgt) * 0.5f, w, hgt), icon, ScaleMode.ScaleToFit);
            x += w + 3f;
        }

        /// <summary>A label; the next one starts after it (or after minWidth, for columns).</summary>
        static void Label(ref float x, float y, float lh, string s, Color c, GUIStyle style, float minWidth)
        {
            float w = style.CalcSize(new GUIContent(s)).x + 2f;
            GUI.color = c;
            GUI.Label(new Rect(x, y, w, lh), s, style);
            x += Mathf.Max(w + lh * 0.3f, minWidth);
        }
    }
}
