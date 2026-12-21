using System.Globalization;
using System.Text.RegularExpressions;
using SailingGame.AI;
using SailingGame.Combat;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>What the replay draws: the sectors over the water, the ships' panels, the timeline, the chat, the list.</summary>
    public partial class ReplayPlayer
    {
        bool showOurs = true, showTheirs = true;
        Vector2 listScroll;
        Material glMaterial;
        GUIStyle text, bold, small, button, title, row, tag, nameField, note;
        const string RenameControl = "replayName";
        static readonly Color Back = new Color(0.04f, 0.05f, 0.07f, 0.86f), Mine = new Color(0.45f, 0.75f, 1f), His = new Color(1f, 0.5f, 0.4f),
            Ready = new Color(0.45f, 0.95f, 0.45f), Reloading = new Color(1f, 0.6f, 0.2f), Missed = new Color(1f, 0.85f, 0.2f);
        static readonly string[] AmmoUa = { "ядра", "книпелі", "картеч" };

        void Styles()
        {
            if (text != null) return;
            text = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true };
            bold = new GUIStyle(text) { fontStyle = FontStyle.Bold, wordWrap = false };
            small = new GUIStyle(text) { fontSize = 12 };
            button = new GUIStyle(GUI.skin.button) { fontSize = 14 };
            title = new GUIStyle(GUI.skin.label) { fontSize = 24, fontStyle = FontStyle.Bold };
            row = new GUIStyle(GUI.skin.button) { fontSize = 14, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
            row.padding.left = 10;
            tag = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            note = new GUIStyle(GUI.skin.label) { fontSize = 13, alignment = TextAnchor.MiddleCenter };
            nameField = new GUIStyle(GUI.skin.textField) { fontSize = 14, alignment = TextAnchor.MiddleLeft };
        }

        static void Fill(Rect r, Color c)
        {
            var was = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = was;
        }

        static void Say(Rect r, string s, GUIStyle style, Color c)
        {
            var was = GUI.color;
            GUI.color = c;
            GUI.Label(r, s, style);
            GUI.color = was;
        }

        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => listOpen || live, DrawGui);

        void DrawGui()   // OnGUI, only while there is something to draw (#250)
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.ReplayPlayer");   // #250: IMGUI is drawn inside the render pipeline
            if (!listOpen && !live) return;
            Styles();
            // one layout for a 1080-line screen, scaled
            float u = Screen.height / 1080f;
            var matrix = GUI.matrix;
            GUI.depth = listOpen ? -95 : -40;
            if (live && !ShipSelectWindow.IsOpen && !StatsWindow.IsOpen && !SettingsWindow.IsOpen)
            {
                if (Event.current.type == EventType.Repaint) World();
                GUI.matrix = Matrix4x4.Scale(new Vector3(u, u, 1f));
                if (!GameMenu.IsOpen && !listOpen) Panels(Screen.width / u, 1080f, u);
            }
            GUI.matrix = Matrix4x4.Scale(new Vector3(u, u, 1f));
            if (listOpen) List(Screen.width / u, 1080f);
            GUI.matrix = matrix;
        }

        // ------------------------------------------------------------------ the list

        void List(float sw, float sh)
        {
            float w = Mathf.Min(1100f, sw - 40f), h = 720f;
            var box = new Rect((sw - w) / 2f, (sh - h) / 2f, w, h);
            Fill(box, new Color(Back.r, Back.g, Back.b, 0.97f));
            GUI.Label(new Rect(box.x + 24f, box.y + 14f, 500f, 36f), "Повтори боїв", title);
            GUI.Label(new Rect(box.x + 24f, box.y + 52f, w - 48f, 22f), "Бій, що йшов щойно, відкривається одразу; для старіших гра спершу робить їхню мапу. Записи без назви, старші за 3 дні, прибираються самі.", small);
            var view = new Rect(box.x + 24f, box.y + 84f, w - 48f, h - 160f);
            listScroll = GUI.BeginScrollView(view, listScroll, new Rect(0f, 0f, view.width - 20f, list.Count * 40f));
            string play = null, remove = null;
            var e = Event.current;
            // the name's field: Enter keeps, Esc drops (before the field takes the key)
            if (renaming != null && e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { EndRename(true); e.Use(); }
                else if (e.keyCode == KeyCode.Escape) { EndRename(false); e.Use(); }
            }
            // a row: the brush (the name), the record, the bin; the name being typed: the field, the tick (keep), the cross (drop)
            const float brushW = 44f, delW = 76f, gap = 6f, keepW = 44f, cancelW = 44f;
            float rowW = view.width - 24f, mainW = rowW - brushW - delW - 2f * gap;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                float y = i * 40f;
                var nameR = new Rect(0f, y, brushW, 34f);
                var delR = new Rect(rowW - delW, y, delW, 34f);
                if (renaming == r.id)
                {
                    GUI.SetNextControlName(RenameControl);
                    float fieldW = rowW - keepW - cancelW - 2f * gap;
                    renameText = GUI.TextField(new Rect(0f, y, fieldW, 34f), renameText, 60, nameField);
                    if (focusRename && e.type == EventType.Repaint) { GUI.FocusControl(RenameControl); focusRename = false; }
                    if (renameText.Length == 0) Say(new Rect(10f, y + 6f, fieldW - 10f, 22f), "Назва запису (Enter — зберегти, Esc — скасувати; порожня — без назви)", small, new Color(1f, 1f, 1f, 0.5f));
                    var keepR = new Rect(fieldW + gap, y, keepW, 34f);
                    var dropR = new Rect(fieldW + keepW + 2f * gap, y, cancelW, 34f);
                    if (GUI.Button(keepR, GUIContent.none, button)) EndRename(true);
                    Icon(keepR, tickIcon ??= Drawn(Tick));
                    if (GUI.Button(dropR, GUIContent.none, button)) EndRename(false);
                    Icon(dropR, crossIcon ??= Drawn(Cross));
                    continue;
                }
                string end = r.outcome switch
                {
                    "player won" => "перемога",
                    "player lost" => "поразка",
                    "enemy escaped" => "ворог утік",
                    "player escaped" => "ти втік",
                    _ => "не закінчено",
                };
                string len = r.duration > 0f ? ReplayChat.Clock(r.duration) : "—";
                string named = string.IsNullOrEmpty(r.name) ? "" : $"«{r.name}»   ·   ";
                if (GUI.Button(nameR, GUIContent.none, button)) BeginRename(r);
                Icon(nameR, brushIcon ??= Drawn(Brush));
                if (GUI.Button(new Rect(brushW + gap, y, mainW, 34f), $"{r.when}   {len}   {end}   ·   {named}{r.label}", row)) play = r.id;
                if (Kept(r.id)) Say(delR, r.id == ReplayRecorder.RecordingId ? "пишеться" : "відкрито", note, new Color(1f, 1f, 1f, 0.5f));
                else if (confirmDelete == r.id)
                {
                    // the second click deletes; a click anywhere else takes the question back
                    if (e.type == EventType.MouseDown && !delR.Contains(e.mousePosition)) confirmDelete = null;
                    var was = GUI.color;
                    GUI.color = His;
                    if (GUI.Button(delR, GUIContent.none, button)) remove = r.id;
                    GUI.color = was;
                    Icon(delR, tickIcon ??= Drawn(Tick));
                }
                else
                {
                    if (GUI.Button(delR, GUIContent.none, button)) { ForgetListAsks(); confirmDelete = r.id; }
                    Icon(delR, binIcon ??= Drawn(Bin));
                }
            }
            GUI.EndScrollView();
            if (list.Count == 0) GUI.Label(view, "Записів ще нема: зіграй бій, він запишеться сам.", text);
            int can = 0;
            foreach (var r in list) if (!Kept(r.id)) can++;
            float bx = box.xMax - 174f, by = box.yMax - 58f;
            bool all = false;
            if (confirmAll && can > 0)
            {
                Say(new Rect(box.x + 24f, box.yMax - 52f, w - 560f, 40f), $"Видалити всі записи ({can}), і названі теж? Повернути не вийде.", text, Missed);
                var was = GUI.color;
                GUI.color = His;
                if (GUI.Button(new Rect(bx - 330f, by, 160f, 36f), "Так, видалити", button)) all = true;
                GUI.color = was;
                if (GUI.Button(new Rect(bx - 160f, by, 150f, 36f), "Ні", button)) confirmAll = false;
            }
            else
            {
                Say(new Rect(box.x + 24f, box.yMax - 52f, w - 400f, 40f), message, text, Missed);
                if (can > 0 && GUI.Button(new Rect(bx - 160f, by, 150f, 36f), "Видалити всі", button)) { ForgetListAsks(); confirmAll = true; message = ""; }
            }
            if (GUI.Button(new Rect(bx, by, 150f, 36f), "Закрити (Esc)", button)) CloseList();
            if (remove != null) DeleteOne(remove);
            else if (all) DeleteAll();
            else if (play != null) Play(play);
        }

        // The list's icons, drawn once as lines on a 32-pixel square (x right, y down): a brush to name, a bin to delete, a tick to confirm, a cross to take back.
        Texture2D binIcon, tickIcon, brushIcon, crossIcon;
        static readonly float[] Bin =
        {
            6, 9, 26, 9,   13, 9, 13, 6,   13, 6, 19, 6,   19, 6, 19, 9,          // the lid and its handle
            9, 9, 10.5f, 27,   10.5f, 27, 21.5f, 27,   21.5f, 27, 23, 9,          // the body
            13.5f, 13, 13.5f, 23,   18.5f, 13, 18.5f, 23,                         // the slits
        };
        static readonly float[] Brush =
        {
            27, 6, 17, 16,   25, 4, 15, 14,   25, 4, 27, 6,   15, 14, 17, 16,                              // the handle
            15, 14, 10, 16,   10, 16, 8, 20,   8, 20, 5, 27,   5, 27, 12, 24,   12, 24, 16, 21,   16, 21, 17, 16,   // the hairs
        };
        static readonly float[] Cross = { 9, 9, 23, 23,   23, 9, 9, 23 };
        static readonly float[] Tick = { 7, 17, 13, 24,   13, 24, 25, 9 };

        static Texture2D Drawn(float[] lines)
        {
            const int n = 32;
            const float half = 1.1f;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    var p = new Vector2(x + 0.5f, y + 0.5f);
                    float near = float.MaxValue;
                    for (int k = 0; k + 3 < lines.Length; k += 4)
                    {
                        Vector2 a = new Vector2(lines[k], lines[k + 1]), b = new Vector2(lines[k + 2], lines[k + 3]), ab = b - a;
                        float f = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
                        near = Mathf.Min(near, (p - (a + ab * f)).magnitude);
                    }
                    px[(n - 1 - y) * n + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(half + 0.5f - near));
                }
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }

        static void Icon(Rect button, Texture2D icon)
        {
            const float size = 24f;
            GUI.DrawTexture(new Rect(button.center.x - size / 2f, button.center.y - size / 2f, size, size), icon);
        }

        // ------------------------------------------------------------------ the panels

        void Panel(Rect r, float u)
        {
            Fill(r, Back);
            if (Event.current.type == EventType.Repaint) panels.Add(new Rect(r.x * u, r.y * u, r.width * u, r.height * u));
        }

        /// <summary>A bot's panel is never narrower than this; the bots that do not fit are on further pages (#251).</summary>
        const float BotMinW = 260f;
        int botPage;

        void Panels(float sw, float sh, float u)
        {
            const float gap = 10f, lineH = 104f, panelH = 326f;
            if (Event.current.type == EventType.Repaint) panels.Clear();
            var line = new Rect(gap, sh - lineH - gap, sw - 2f * gap, lineH);
            Panel(line, u);
            TimelineBar(line);
            // the player, the bots, the chat
            float chatW = Mathf.Clamp(sw * 0.3f, 380f, 620f), left = sw - 3f * gap - chatW, y = line.y - gap - panelH;
            int bots = Mathf.Max(1, data.ships.Length - 1);
            float mineW = Mathf.Min(380f, left * 0.34f);
            int shown = Mathf.Clamp(Mathf.FloorToInt((left - mineW) / (BotMinW + gap)), 1, bots), pages = (bots + shown - 1) / shown;
            botPage = Mathf.Clamp(botPage, 0, pages - 1);
            float botW = Mathf.Min(620f, (left - mineW - gap * shown) / shown);
            int from = 1 + botPage * shown, to = Mathf.Min(from + shown, data.ships.Length);   // the bots of this page: from … to − 1
            if (pages > 1)
            {
                var bar = new Rect(gap + mineW + gap, y - gap - 38f, 400f, 38f);
                Panel(bar, u);
                if (GUI.Button(new Rect(bar.x + 4f, bar.y + 4f, 90f, 30f), "Назад", button)) botPage = (botPage + pages - 1) % pages;
                GUI.Label(new Rect(bar.x + 106f, bar.y + 8f, 190f, 22f), $"кораблі {from}–{to - 1} з {bots}", bold);
                if (GUI.Button(new Rect(bar.xMax - 94f, bar.y + 4f, 90f, 30f), "Далі", button)) botPage = (botPage + 1) % pages;
            }
            float x = gap;
            for (int i = 0; i < data.ships.Length; i++)
            {
                if (i > 0 && (i < from || i >= to)) continue;
                var r = new Rect(x, y, i == 0 ? mineW : botW, panelH);
                Panel(r, u);
                ShipPanel(r, i);
                x += r.width + gap;
            }
            var chatR = new Rect(sw - gap - chatW, y, chatW, panelH);
            Panel(chatR, u);
            GUI.Label(new Rect(chatR.x + 12f, chatR.y + 6f, chatW - 24f, 22f), "Чат з Claude", bold);
            if (chat.Draw(new Rect(chatR.x + 12f, chatR.y + 30f, chatW - 24f, panelH - 40f), clock, out float seek)) Pause(true);
            if (seek >= 0f) { Seek(seek); Pause(true); }
        }

        bool Enemy(int ship) => data.ships[ship].head.team != data.ships[0].head.team;

        string Who(int ship) => ship == 0 ? "Ти" : Enemy(ship) ? "Бот" : "Союзник";

        readonly float[] planArmour = new float[4];
        SailingGame.UI.Toolkit.HudShape replayPlan;   // the hull's plan, drawn by the GUI here (#293)

        void ShipPanel(Rect r, int i)
        {
            var s = data.ships[i];
            int k = ReplayData.At(s.poses, clock);
            if (k < 0) return;
            var p = s.poses[k];
            float x = r.x + 12f, w = r.width - 24f, y = r.y + 6f;
            bool bot = s.head.role != 0;
            string name = Who(i);
            if (bot && !string.IsNullOrEmpty(s.head.captain)) name += " · " + s.head.captain;
            if (bot && !string.IsNullOrEmpty(p.mo)) name += " · " + p.mo;
            Say(new Rect(x, y, w, 22f), name, bold, Enemy(i) ? His : Mine);
            y += 22f;
            string state = $"структура {p.hp:F0}/{s.head.hpMax:F0} · люди {p.cr}/{s.head.crewMax} · вода {p.fl * 100f:F0}% · хід {p.v:F1} м/с · вітрила {p.st}/3 · рангоут {p.rg * 100f:F0}%";
            int masts = 0;
            for (int m = p.md; m != 0; m >>= 1) masts += m & 1;
            if (masts > 0) state += $" · щогл збито {masts}";
            if (p.fi > 0) state += $" · пожеж {p.fi}";
            if (!string.IsNullOrEmpty(p.du)) state += $" · {p.du}";
            float h = small.CalcHeight(new GUIContent(state), w);
            GUI.Label(new Rect(x, y, w, h), state, small);
            y += h + 4f;
            // Her hull in parts, her men and her guns at this second (#187; records since 2026-12-15)
            if (p.av != 0)
            {
                float pw = Mathf.Min(200f, w * 0.5f), ph = pw * ShipStatusPanel.Aspect;
                planArmour[0] = p.a0; planArmour[1] = p.a1; planArmour[2] = p.a2; planArmour[3] = p.a3;
                replayPlan ??= new SailingGame.UI.Toolkit.HudShape();
                replayPlan.Clear();
                ShipStatusPanel.Draw(replayPlan, new Rect(0f, 0f, pw, ph), planArmour, s.head.hpMax > 0f ? Mathf.Clamp01(p.hp / s.head.hpMax) : 0f, null, -9f);
                replayPlan.DrawNow(new Vector2(x, y + 2f));
                float tx = x + pw + 12f, tw = w - pw - 12f;
                GUI.Label(new Rect(tx, y, tw, 20f), $"броня: Л {p.a0 * 100f:F0}% · П {p.a1 * 100f:F0}%", small);
                GUI.Label(new Rect(tx, y + 17f, tw, 20f), $"ніс {p.a2 * 100f:F0}% · корма {p.a3 * 100f:F0}%", small);
                GUI.Label(new Rect(tx, y + 34f, tw, 20f), $"матроси {p.dc} · каноніри {p.gc}", small);
                GUI.Label(new Rect(tx, y + 51f, tw, 20f), $"гармати: Л {p.g0}/{s.head.gp} · П {p.g1}/{s.head.gs}", small);
                y += Mathf.Max(ph + 4f, 72f) + 4f;
            }
            for (int b = 0; b < 2; b++) y = SideRow(x, y, w, s, b, bot, p.vt == b + 1);
            if (!bot) return;
            int at = ReplayData.At(s.thoughts, clock);
            if (at < 0 || s.thoughts[at].t > clock) return;
            string thoughts = "";
            for (int n = at; n >= 0 && n > at - 3; n--) thoughts += $"{ReplayChat.Clock(s.thoughts[n].t)}  {s.thoughts[n].x}\n";
            Say(new Rect(x, y, w, Mathf.Max(0f, r.yMax - y - 4f)), thoughts, small, new Color(1f, 1f, 1f, 0.65f));
        }

        ReplayData.Line GunsAt(ReplayData.Ship s, int side)
        {
            int k = ReplayData.At(s.guns[side], clock);
            var g = k < 0 ? null : s.guns[side][k];
            return g == null || Mathf.Abs(g.t - clock) > 1f ? null : g;
        }

        float SideRow(float x, float y, float w, ReplayData.Ship s, int side, bool bot, bool turning)
        {
            var g = GunsAt(s, side);
            if (g == null) return y;
            bool ready = g.gn > 0 && g.ld > 0;
            Color c = g.gn == 0 ? Color.gray : ready ? Ready : Reloading;
            string load = g.gn == 0 ? "нема чим стріляти" : g.ld >= g.gn ? "заряджено" : g.ld > 0 ? $"заряджено {g.ld} з {g.gn}" : $"ще {g.rl:F0} с";
            // a broadside is easily missed on a still frame: the side says so for a few seconds
            foreach (var v in data.volleys)
                if (data.ships[v.fire.s] == s && v.fire.b == side && clock >= v.fire.t && clock - v.fire.t < 6f)
                    load = $"ВИСТРІЛИВ {clock - v.fire.t:F1} с тому (гармат {v.fire.gn}), {load}";
            Fill(new Rect(x, y + 4f, 70f, 12f), new Color(1f, 1f, 1f, 0.15f));
            Fill(new Rect(x, y + 4f, 70f * Mathf.Clamp01(g.pr), 12f), c);
            Say(new Rect(x + 78f, y - 2f, w - 78f, 24f), $"{(side == 0 ? "Лівий" : "Правий")}: {AmmoUa[Mathf.Clamp(g.k, 0, 2)]}, {load}{(turning ? " · повертає на залп" : "")}", bold, c);
            y += 19f;
            string place = g.d <= 0f ? "ворога нема"
                : $"{(bot ? "ціль" : "ворог")} {g.d:F0} м (дістає {g.rc:F0}), " + (g.br > 0 ? $"у секторі: бере гармат {g.br} з {g.gn}" : $"поза сектором на {g.ms:F0}°");
            GUI.Label(new Rect(x, y, w, 22f), place, small);
            y += 18f;
            if (!bot) return y + 4f;
            string why = Why(g.x);
            if (g.gn > 0 && why.Length > 0 && g.x != "reloading")
            {
                float h = text.CalcHeight(new GUIContent(why), w);
                Say(new Rect(x, y, w, h), why, text, ReplayData.CouldFire(g) ? Missed : new Color(0.9f, 0.9f, 0.9f));
                y += h;
            }
            if (g.nu != 0)
            {
                string numbers = $"шанс {g.ch * 100f:F0}% (зведеться — {g.se * 100f:F0}%), треба {g.nd * 100f:F0}% · зведено {(1f - g.bl) * 100f:F0}%, чекає {(1f - g.wb) * 100f:F0}% · " +
                                 $"ядра йдуть у ціль під {Mathf.Asin(Mathf.Clamp01(g.sn)) * Mathf.Rad2Deg:F0}° до кіля" + (g.lc != 0 ? " · останній шанс" : "");
                float h = small.CalcHeight(new GUIContent(numbers), w);
                Say(new Rect(x, y, w, h), numbers, small, new Color(1f, 1f, 1f, 0.7f));
                y += h;
            }
            return y + 4f;
        }

        static readonly Regex Number = new Regex(@"[-+]?\d+([.,]\d+)?");

        /// <summary>The bot's reason (ShipAI.noShot, English as in the log) in plain Ukrainian; an unknown one as it is.</summary>
        static string Why(string why)
        {
            if (string.IsNullOrEmpty(why)) return "";
            var n = Number.Matches(why);
            string N(int i) => i < n.Count ? n[i].Value.TrimStart('+') : "?";
            if (why == "reloading") return "перезаряджається";
            if (why == "redrawing") return "витягає заряд, міняє набій";
            if (why == "fired") return "залп!";
            if (why.StartsWith("far off")) return $"Не стріляє: ціль поза сектором чи дальністю ({N(0)}° від гармат, {N(1)} м)";
            if (why.StartsWith("out of arc")) return "Не стріляє: жодна гармата не бере точку, куди він цілить";
            if (why.StartsWith("out of reach")) return $"Не стріляє: до точки прицілу {N(0)} м, а він стріляє до {N(1)} м";
            if (why.StartsWith("hit chance")) return $"Не стріляє: шанс влучити {N(0)}%, а він хоче {N(1)}%";
            if (why.StartsWith("a friend")) return "Не стріляє: на лінії вогню свій";
            if (why.StartsWith("she is swinging")) return $"Не стріляє: ціль різко повертає ({N(0)}°/с), чекає, поки вирівняється";
            if (why.StartsWith("waiting reaction")) return "Не стріляє: щойно побачив нагоду, час реакції";
            if (why.StartsWith("converging")) return $"Не стріляє: чекає зведення гармат (зведено {N(0)}%, повз піде {N(1)}% влучань, терпить {N(2)}%)";
            if (why.StartsWith("a better shot soon")) return $"Не стріляє: чекає кращого пострілу — {N(0)}% за {N(1)} с (зараз {N(2)}%)";
            if (why.StartsWith("the guns did not")) return "Наказав залп, але гармати його не прийняли";
            if (why.StartsWith("not looking")) return "Не цілиться: цілі нема або він не в бою";
            return why;
        }

        // ------------------------------------------------------------------ the timeline

        bool dragging;

        void TimelineBar(Rect r)
        {
            float x = r.x + 12f, y = r.y + 8f;
            bool B(float w, string s, bool on = false)
            {
                var was = GUI.color;
                if (on) GUI.color = Missed;
                bool hit = GUI.Button(new Rect(x, y, w, 30f), s, button);
                GUI.color = was;
                x += w + 5f;
                return hit;
            }
            if (B(58f, "−10 с")) Seek(clock - 10f);
            if (B(50f, "−1 с")) Seek(clock - 1f);
            if (B(66f, "Назад", !Paused && direction < 0)) { direction = -1; Pause(false); }
            if (B(66f, "Пауза", Paused)) Pause(!Paused);
            if (B(72f, "Вперед", !Paused && direction > 0)) { direction = 1; Pause(false); }
            if (B(50f, "+1 с")) Seek(clock + 1f);
            if (B(58f, "+10 с")) Seek(clock + 10f);
            x += 12f;
            for (int i = 0; i < Speeds.Length; i++)
                if (B(46f, "×" + Speeds[i].ToString("0.##", CultureInfo.InvariantCulture), i == speed)) speed = i;
            x += 12f;
            if (B(30f, "‹")) NextHeld(-1);
            Say(new Rect(x, y + 5f, 186f, 22f), $"Міг, а не стрельнув: {data.held.Count}", text, Missed);
            x += 188f;
            if (B(30f, "›")) NextHeld(1);
            x += 12f;
            if (B(110f, "Мої сектори", showOurs)) showOurs = !showOurs;
            if (B(120f, "Сектори бота", showTheirs)) showTheirs = !showTheirs;
            if (B(120f, watched == 0 ? "Камера: я" : "Камера: бот")) { if (above) Above(false); else Watch(NextActor()); }
            if (B(80f, "Зверху", above)) Above(!above);
            if (GUI.Button(new Rect(r.xMax - 92f, y, 80f, 30f), "Вийти", button))
            {
                var select = FindFirstObjectByType<ShipSelectWindow>();
                if (select != null) select.OpenChoice();
            }

            var bar = new Rect(r.x + 130f, r.y + 50f, r.width - 142f, 42f);
            GUI.Label(new Rect(r.x + 12f, bar.y + 10f, 116f, 22f), $"{ReplayChat.Clock(clock)} / {ReplayChat.Clock(data.length)}", bold);
            Fill(bar, new Color(1f, 1f, 1f, 0.08f));
            float X(float t) => bar.x + bar.width * Mathf.Clamp01(t / data.length);
            if (Event.current.type == EventType.Repaint)
            {
                foreach (var h in data.held) Fill(new Rect(X(h.from), bar.y + 16f, Mathf.Max(3f, X(h.to) - X(h.from)), 10f), new Color(Missed.r, Missed.g, Missed.b, 0.55f));
                foreach (var v in data.volleys)
                {
                    // mine above, the bots' below; tall — a broadside, short — a gun or two; bright — it hit
                    bool foe = Enemy(v.fire.s);
                    Color c = foe ? His : Mine;
                    c.a = v.result != null && v.result.hi > 0 ? 1f : 0.45f;
                    float height = v.fire.gn > 2 ? 15f : 7f;
                    Fill(new Rect(X(v.fire.t) - 1f, foe ? bar.yMax - height : bar.y + 15f - height, 2.5f, height), c);
                }
                if (data.outcomeAt >= 0f) Fill(new Rect(X(data.outcomeAt), bar.y, 2f, bar.height), new Color(1f, 1f, 1f, 0.5f));
                Fill(new Rect(X(clock) - 1.5f, bar.y - 4f, 3f, bar.height + 8f), Color.white);
            }
            var e = Event.current;
            float At() => (e.mousePosition.x - bar.x) / bar.width * data.length;
            if (e.type == EventType.MouseDown && e.button == 0 && bar.Contains(e.mousePosition)) { dragging = true; Seek(At()); e.Use(); }
            else if (dragging && e.type == EventType.MouseDrag) { Seek(At()); e.Use(); }
            else if (e.rawType == EventType.MouseUp) dragging = false;
        }

        // ------------------------------------------------------------------ over the water

        Camera eye;

        /// <summary>A point of the world on the screen (GUI pixels); false behind the camera.</summary>
        bool Screened(Vector3 world, out Vector2 at)
        {
            Vector3 p = eye.WorldToScreenPoint(world);
            at = new Vector2(p.x, Screen.height - p.y);
            return p.z > 0.5f;
        }

        void World()
        {
            eye = Camera.main;
            if (eye == null) return;
            if (glMaterial == null)
            {
                var shader = Shader.Find("Hidden/Internal-Colored");
                if (shader == null) return;
                glMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                glMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                glMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                glMaterial.SetInt("_Cull", 0);
                glMaterial.SetInt("_ZWrite", 0);
                glMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            }
            glMaterial.SetPass(0);
            for (int i = 0; i < actors.Length; i++)
            {
                var a = actors[i];
                if (a == null || !a.team.gameObject.activeSelf || a.guns == null || !(Enemy(i) ? showTheirs : showOurs)) continue;
                for (int b = 0; b < 2; b++) Sector(a, i, b);
            }
            Sight();
            foreach (var v in data.volleys) Shot(v);
            Tags();
        }

        static float Sea => Ocean.OceanFFT.Instance != null ? Ocean.OceanFFT.Instance.SeaLevel + 0.5f : 0.5f;

        struct Fan { public Vector3 muzzle, line; public float reach; }
        readonly System.Collections.Generic.List<Fan> fans = new System.Collections.Generic.List<Fan>();

        /// <summary>Each gun's reach with a shot as a share of the longest (a gun higher over the water throws farther).</summary>
        static float[] Reaches(Actor a, int kind)
        {
            if (a.reach[kind] != null) return a.reach[kind];
            var ammo = a.guns.Ammo(kind);
            var r = new float[a.guns.cannons.Length];
            float most = 1f;
            for (int i = 0; i < r.Length; i++)
                if (a.guns.cannons[i].pivot != null && ammo != null) most = Mathf.Max(most, r[i] = a.guns.RangeAt(a.guns.cannons[i], ammo, a.guns.ElevationLimits(ammo).y));
            for (int i = 0; i < r.Length; i++) r[i] = ammo != null ? r[i] / most : 1f;
            return a.reach[kind] = r;
        }

        /// <summary>
        /// Where a side can hit as the ship lies now: every gun that can fire from its own port, as far as it traverses (M5.9) and
        /// its shot reaches. The fans lie over one another: the denser, the more guns bear there. The edge is the edge of them all;
        /// filled as far as the side is loaded.
        /// </summary>
        void Sector(Actor a, int ship, int side)
        {
            var g = GunsAt(data.ships[ship], side);
            if (g == null || g.gn == 0) return;
            var share = Reaches(a, Mathf.Clamp(g.k, 0, 2));
            fans.Clear();
            int nth = 0;
            for (int i = 0; i < a.guns.cannons.Length; i++)
            {
                var gun = a.guns.cannons[i];
                if ((int)gun.side != side || gun.pivot == null) continue;
                bool fires = string.IsNullOrEmpty(g.gm) || nth >= g.gm.Length || g.gm[nth] == '1';
                nth++;
                if (!fires) continue;
                Vector3 muzzle = gun.MuzzlePosition;
                muzzle.y = Sea;
                fans.Add(new Fan { muzzle = muzzle, line = a.guns.FireLine(gun), reach = g.rc * share[i] });
            }
            if (fans.Count == 0) return;
            // the foremost and the aftmost gun make the edges
            Vector3 ahead = a.team.transform.forward;
            Fan fore = fans[0], aft = fans[0];
            foreach (var f in fans)
            {
                if (Vector3.Dot(f.muzzle, ahead) > Vector3.Dot(fore.muzzle, ahead)) fore = f;
                if (Vector3.Dot(f.muzzle, ahead) < Vector3.Dot(aft.muzzle, ahead)) aft = f;
            }
            float turn = a.guns.TraverseLimit;
            float bow = side == 0 ? turn : -turn;   // the way a gun of this side turns to the bow (port: clockwise)
            Vector3 P(Fan f, float angle, float dist) => f.muzzle + Quaternion.AngleAxis(angle, Vector3.up) * f.line * dist;

            bool could = ReplayData.CouldFire(g);
            Color edge = g.ld > 0 ? Ready : Reloading, fill = edge;
            fill.a = 1f - Mathf.Pow(1f - (could ? 0.4f : 0.22f), 1f / fans.Count);   // all the guns' fans together give this
            edge.a = could ? 0.95f : 0.55f;
            const int arcs = 4, rings = 8;
            float D(float far, int r) => far * (r / (float)rings) * (r / (float)rings);   // finer near the ship, where the camera is
            float loaded = Mathf.Clamp01(g.pr);
            GL.Begin(GL.QUADS);
            GL.Color(fill);
            foreach (var f in fans)
                for (int k = 0; k < arcs; k++)
                {
                    float a0 = Mathf.Lerp(-turn, turn, k / (float)arcs), a1 = Mathf.Lerp(-turn, turn, (k + 1) / (float)arcs);
                    bool was = Screened(P(f, a0, 0f), out var p0) & Screened(P(f, a1, 0f), out var p1);
                    for (int r = 1; r <= rings; r++)
                    {
                        float d = D(f.reach * loaded, r);
                        bool seen = Screened(P(f, a0, d), out var p3) & Screened(P(f, a1, d), out var p2);
                        if (was && seen)
                        {
                            GL.Vertex3(p0.x, p0.y, 0f);
                            GL.Vertex3(p1.x, p1.y, 0f);
                            GL.Vertex3(p2.x, p2.y, 0f);
                            GL.Vertex3(p3.x, p3.y, 0f);
                        }
                        was = seen;
                        p0 = p3;
                        p1 = p2;
                    }
                }
            GL.End();
            void Line(Vector3 from, Vector3 to, float width, Color c)
            {
                Vector3 last = from;
                for (int r = 1; r <= rings; r++) { Vector3 next = Vector3.Lerp(from, to, D(1f, r)); Segment(last, next, c, width); last = next; }
            }
            Line(P(fore, bow, 0f), P(fore, bow, fore.reach), 2f, edge);
            Line(P(aft, -bow, 0f), P(aft, -bow, aft.reach), 2f, edge);
            Line(fore.muzzle, aft.muzzle, 2f, edge);
            // at a distance: the foremost gun's arc, straight along the guns between, the aftmost gun's arc (dist < 0: the reach)
            void Contour(float dist, float width, Color c)
            {
                float df = dist < 0f ? fore.reach : dist, da = dist < 0f ? aft.reach : dist;
                const int steps = 6;
                for (int k = 0; k < steps; k++)
                {
                    float u0 = bow * (1f - k / (float)steps), u1 = bow * (1f - (k + 1) / (float)steps);
                    Segment(P(fore, u0, df), P(fore, u1, df), c, width);
                    Segment(P(aft, -u0, da), P(aft, -u1, da), c, width);
                }
                Segment(P(fore, 0f, df), P(aft, 0f, da), c, width);
            }
            Contour(-1f, 3f, edge);
            var faint = edge;
            faint.a *= 0.45f;
            for (float d = 100f; d < Mathf.Min(fore.reach, aft.reach); d += 100f) Contour(d, 1.5f, faint);
        }

        void Segment(Vector3 a, Vector3 b, Color c, float width)
        {
            if (!Screened(a, out var p) || !Screened(b, out var q)) return;
            Vector2 d = q - p;
            if (d.sqrMagnitude < 1e-4f) return;
            Vector2 side = new Vector2(-d.y, d.x).normalized * (width * 0.5f * Mathf.Max(1f, Screen.height / 1080f));
            GL.Begin(GL.QUADS);
            GL.Color(c);
            GL.Vertex3(p.x + side.x, p.y + side.y, 0f);
            GL.Vertex3(q.x + side.x, q.y + side.y, 0f);
            GL.Vertex3(q.x - side.x, q.y - side.y, 0f);
            GL.Vertex3(p.x - side.x, p.y - side.y, 0f);
            GL.End();
        }

        /// <summary>The line from the player to every ship of the other side.</summary>
        void Sight()
        {
            if (actors[0] == null) return;
            Vector3 from = actors[0].team.transform.position;
            from.y = Sea;
            for (int i = 1; i < actors.Length; i++)
            {
                if (actors[i] == null || !Enemy(i) || !actors[i].team.gameObject.activeSelf) continue;
                Vector3 to = actors[i].team.transform.position;
                to.y = Sea;
                for (int k = 0; k < 24; k += 2) Segment(Vector3.Lerp(from, to, k / 24f), Vector3.Lerp(from, to, (k + 1) / 24f), new Color(1f, 1f, 1f, 0.6f), 2f);
            }
        }

        const float ShotShown = 4f;

        /// <summary>A broadside for a few seconds after it: the line to where it was aimed (not the balls' real flight).</summary>
        void Shot(ReplayData.Volley v)
        {
            float age = clock - v.fire.t;
            if (age < 0f || age > ShotShown || v.fire.am == 0) return;
            var poses = data.ships[v.fire.s].poses;
            int at = ReplayData.At(poses, v.fire.t);
            if (at < 0) return;
            var from = new Vector3(poses[at].x, Sea + 4f, poses[at].z);
            var to = new Vector3(v.fire.x1, Sea, v.fire.z1);
            Color c = Enemy(v.fire.s) ? His : Mine;
            c.a = 1f - age / ShotShown;
            float gone = Mathf.Clamp01(age / 2f), high = Vector3.Distance(from, to) * 0.04f;
            Vector3 P(float f) => Vector3.Lerp(from, to, f) + Vector3.up * (4f * high * f * (1f - f));
            for (int i = 0; i < 16 && i / 16f < gone; i++) Segment(P(i / 16f), P(Mathf.Min((i + 1) / 16f, gone)), c, v.fire.gn > 2 ? 4f : 2f);
        }

        /// <summary>Over the ships: who, and what the last broadside did; on the line between them, how far.</summary>
        void Tags()
        {
            for (int i = 0; i < actors.Length; i++)
            {
                if (actors[i] == null || !actors[i].team.gameObject.activeSelf) continue;
                Vector3 at = actors[i].team.transform.position;
                if (Screened(at + Vector3.up * 48f, out var p))
                {
                    string s = Who(i);
                    foreach (var v in data.volleys)
                        if (v.fire.s == i && v.fire.gn > 2 && clock >= v.fire.t && clock - v.fire.t < 6f)
                            s = $"{Who(i)}: залп, гармат {v.fire.gn}" + (v.result != null && clock >= v.result.t ? $" → влучань {v.result.hi}, людей −{v.result.cr}, корпус −{v.result.hp:F0}" : "");
                    Shadowed(p, s, Enemy(i) ? His : Mine);
                }
                if (i == 0 || !Enemy(i) || actors[0] == null) continue;
                Vector3 me = actors[0].team.transform.position;
                if (Screened(Vector3.Lerp(me, at, 0.5f) + Vector3.up * 6f, out var m)) Shadowed(m, $"{Vector3.Distance(me, at):F0} м", Color.white);
            }
        }

        void Shadowed(Vector2 at, string s, Color c)
        {
            tag.fontSize = Mathf.RoundToInt(16f * Screen.height / 1080f);
            var r = new Rect(at.x - 400f, at.y - 14f, 800f, 28f);
            Say(new Rect(r.x + 1.5f, r.y + 1.5f, r.width, r.height), s, tag, new Color(0f, 0f, 0f, 0.8f));
            Say(r, s, tag, c);
        }
    }
}
