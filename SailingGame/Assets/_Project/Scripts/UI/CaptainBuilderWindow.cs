using SailingGame.AI;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The captain builder (opened from the ship choice window): the 16 axes as sliders, tricks with their mastery,
    /// habits; on the right how he will fight — the numbers that follow from his axes, his leaning toward every action
    /// and trick, what he is good at and how to beat him. Random fills everything anew (not saved unless you save him).
    /// Save writes his JSON (CaptainLibrary). Made by itself. MECHANICS.md M6.9.9.
    /// </summary>
    public class CaptainBuilderWindow : MonoBehaviour
    {
        public static bool IsOpen => instance != null && instance.open;

        static CaptainBuilderWindow instance;
        bool open;
        Captain work, original;
        System.Action<Captain> onPick;
        Vector2 scrollRight, scrollMid;
        string status = "";
        float statusUntil;
        GUIStyle title, head, small, smallR, text, wrap, button, toggle, value;
        static readonly Color Back = new Color(0.05f, 0.06f, 0.08f, 0.98f);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Make()
        {
            if (instance != null) return;
            var go = new GameObject("CaptainBuilderWindow");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<CaptainBuilderWindow>();
        }

        /// <summary>
        /// Opens the builder on a copy of <paramref name="captain"/> (null: a new even captain). <paramref name="pick"/> is
        /// told the captain to fight when he is saved or sent into battle.
        /// </summary>
        public static void Open(Captain captain, System.Action<Captain> pick)
        {
            Make();
            var w = instance;
            w.original = captain;
            w.work = captain != null ? captain.Clone() : new Captain { name = "Новий капітан" };
            w.onPick = pick;
            w.open = true;
            w.status = "";
            w.scrollRight = w.scrollMid = Vector2.zero;
        }

        /// <summary>Closes it (the ship choice window passes Esc here while it is open).</summary>
        public static void Close() { if (instance != null) instance.open = false; }

        void Styles()
        {
            if (title != null) return;
            title = new GUIStyle(GUI.skin.label) { fontSize = 24, fontStyle = FontStyle.Bold };
            title.normal.textColor = new Color(0.95f, 0.9f, 0.78f);
            head = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold };
            head.normal.textColor = new Color(0.9f, 0.85f, 0.7f);
            text = new GUIStyle(GUI.skin.label) { fontSize = 14 };
            text.normal.textColor = new Color(0.88f, 0.88f, 0.88f);
            value = new GUIStyle(text) { alignment = TextAnchor.MiddleRight, fontStyle = FontStyle.Bold };
            small = new GUIStyle(GUI.skin.label) { fontSize = 12, clipping = TextClipping.Clip };
            small.normal.textColor = new Color(0.65f, 0.65f, 0.62f);
            smallR = new GUIStyle(small) { alignment = TextAnchor.MiddleRight };
            wrap = new GUIStyle(text) { wordWrap = true, fontSize = 13, richText = true };
            button = new GUIStyle(GUI.skin.button) { fontSize = 14 };
            toggle = new GUIStyle(GUI.skin.toggle) { fontSize = 14 };
            toggle.normal.textColor = toggle.onNormal.textColor = new Color(0.88f, 0.88f, 0.88f);
        }

        void Say(string s) { status = s; statusUntil = Time.unscaledTime + 4f; }

        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => open, DrawGui);

        void DrawGui()   // OnGUI, only while there is something to draw (#250)
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.CaptainBuilderWindow");   // #250: IMGUI is drawn inside the render pipeline
            if (!open || work == null) return;
            Styles();
            GUI.depth = -200;
            float w = Mathf.Min(1320f, Screen.width - 30f), h = Mathf.Min(840f, Screen.height - 30f);
            var box = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            var back = GUI.color; GUI.color = Back;
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);   // nothing beneath takes clicks
            GUI.color = back;

            GUI.Label(new Rect(box.x + 20, box.y + 12, 330, 32), "Конструктор капітана", title);
            PadNav.Layer(PadNav.CaptainLayer);   // the pad's focus (#155); the name field stays the keyboard's
            GUI.Label(new Rect(box.x + 360, box.y + 18, 60, 24), "Ім'я:", head);
            work.name = GUI.TextField(new Rect(box.x + 420, box.y + 16, 300, 28), work.name ?? "", 40);
            string where = work.preset ? "готовий капітан гри" : work.saved ? "збережений" : work.generated ? "згенерований, не збережений" : "новий, не збережений";
            GUI.Label(new Rect(box.x + 735, box.y + 20, w - 760, 24), where, small);

            float top = box.y + 60f, bottom = box.yMax - 64f;
            float colA = w * 0.36f, colB = w * 0.30f, colC = w - colA - colB - 60f;
            Axes(new Rect(box.x + 20, top, colA, bottom - top));
            TricksAndHabits(new Rect(box.x + 30 + colA, top, colB, bottom - top));
            Preview(new Rect(box.x + 40 + colA + colB, top, colC, bottom - top));

            // Buttons
            float bx = box.x + 20, by = box.yMax - 50, bw = 150, gap = 8;
            if (PadNav.Button(new Rect(bx, by, bw, 34), "🎲 Випадковий", button))
            {
                work = CaptainLibrary.Random();   // a new captain: «Зберегти» makes a new file, the one you opened stays as it was
                Say($"згенеровано: {work.name} (не збережений)");
            }
            bx += bw + gap;
            if (PadNav.Button(new Rect(bx, by, bw, 34), "Скинути", button))
            {
                work = original != null ? original.Clone() : new Captain { name = "Новий капітан" };
                Say("скинуто");
            }
            bx += bw + gap;
            if (PadNav.Button(new Rect(bx, by, bw, 34), "Зберегти", button))
            {
                if (CaptainLibrary.Save(work, false)) { original = work.Clone(); onPick?.Invoke(CaptainLibrary.Same(work) ?? work); Say($"збережено: {work.name}"); }
                else Say("не вдалося зберегти (див. лог)");
            }
            bx += bw + gap;
            if (PadNav.Button(new Rect(bx, by, bw + 20, 34), "Зберегти як нового", button))
            {
                work.preset = false;
                if (CaptainLibrary.Save(work, true)) { original = work.Clone(); onPick?.Invoke(CaptainLibrary.Same(work) ?? work); Say($"збережено як нового: {work.name}"); }
                else Say("не вдалося зберегти (див. лог)");
            }
            bx += bw + 20 + gap;
            GUI.enabled = work.saved && !work.preset;
            if (PadNav.Button(new Rect(bx, by, bw - 30, 34), "Видалити", button))
            {
                if (CaptainLibrary.Delete(work)) { work.saved = false; work.file = null; onPick?.Invoke(null); Say("видалено"); }
            }
            GUI.enabled = true;
            bx += bw - 30 + gap;
            if (PadNav.Button(new Rect(bx, by, bw + 10, 34), "В бій з ним", button))
            {
                var c = work.Clone();
                if (!c.saved) c.generated = true;
                else c = CaptainLibrary.Same(work) ?? c;
                // changed but not saved: he fights as he is now, unsaved
                if (c.saved && Changed(work, c)) { c = work.Clone(); c.generated = true; c.saved = false; c.file = null; }
                onPick?.Invoke(c);
                open = false;
            }
            bx += bw + 10 + gap;
            if (PadNav.Button(new Rect(box.xMax - 140, by, 120, 34), Core.PadInput.UsingPad ? "Закрити (○)" : "Закрити (Esc)", button)) open = false;

            string tip = Time.unscaledTime < statusUntil ? status : GUI.tooltip;
            GUI.Label(new Rect(box.x + 20, box.yMax - 14 - 2, w - 40, 16), tip, small);
        }

        static bool Changed(Captain a, Captain b)
        {
            if (a.name != b.name) return true;
            for (int i = 0; i < Captain.AxisCount; i++) if (Mathf.Abs(a.axes[i] - b.axes[i]) > 1e-4f) return true;
            for (int i = 0; i < Captain.TrickCount; i++) if (Mathf.Abs(a.tricks[i] - b.tricks[i]) > 1e-4f) return true;
            for (int i = 0; i < Captain.HabitCount; i++) if (a.habits[i] != b.habits[i]) return true;
            return false;
        }

        void Axes(Rect r)
        {
            GUI.Label(new Rect(r.x, r.y, r.width, 24), "Осі характеру (0 … 1)", head);
            float y = r.y + 28f, row = Mathf.Min(38f, (r.height - 28f) / Captain.AxisCount);
            float side = 118f;
            for (int i = 0; i < Captain.AxisCount; i++)
            {
                GUI.Label(new Rect(r.x, y, r.width - 50, 18), new GUIContent(Captain.AxisTitle[i], $"{Captain.AxisTitle[i]}: 0 — {Captain.AxisLow[i]}, 1 — {Captain.AxisHigh[i]}"), text);
                GUI.Label(new Rect(r.xMax - 50, y, 50, 18), work.axes[i].ToString("0.00"), value);
                float sy = y + 18f;
                GUI.Label(new Rect(r.x, sy, side - 6, 16), Captain.AxisLow[i], smallR);
                float v = PadNav.Slider(new Rect(r.x + side, sy + 3, r.width - 2 * side, 14), work.axes[i], 0f, 1f);
                work.axes[i] = Mathf.Round(v * 100f) / 100f;
                GUI.Label(new Rect(r.xMax - side + 6, sy, side - 6, 16), Captain.AxisHigh[i], small);
                y += row;
            }
        }

        void TricksAndHabits(Rect r)
        {
            float inner = 30f + Captain.TrickCount * 32f + 40f + Captain.HabitCount * 24f;
            int firstInScroll = PadNav.Count;
            scrollMid = GUI.BeginScrollView(r, scrollMid, new Rect(0, 0, r.width - 18f, Mathf.Max(inner, r.height - 2f)));
            float wd = r.width - 18f, y = 0f;
            GUI.Label(new Rect(0, y, wd, 24), new GUIContent("Трюки: майстерність (0 — не вчився)",
                      "Кожен капітан може спробувати будь-який трюк. Майстерність — як часто він за нього береться і як добре вгадує момент."), head);
            y += 28f;
            for (int i = 0; i < Captain.TrickCount; i++)
            {
                GUI.Label(new Rect(0, y, wd * 0.6f, 22), new GUIContent(Captain.TrickTitle[i], Captain.TrickNote[i]), text);
                float m = PadNav.Slider(new Rect(wd * 0.63f, y + 5, wd * 0.25f, 14), work.tricks[i], 0f, 1f);
                work.tricks[i] = Mathf.Round(m * 20f) / 20f;
                GUI.Label(new Rect(wd * 0.89f, y + 1, wd * 0.11f, 20), $"{work.tricks[i] * 100f:F0}%", small);
                y += 32f;
            }
            y += 8f;
            GUI.Label(new Rect(0, y, wd, 24), "Звички й примхи (лише поведінка)", head);
            y += 30f;
            for (int i = 0; i < Captain.HabitCount; i++)
            {
                bool has = work.habits[i];
                bool now = PadNav.Toggle(new Rect(0, y, wd, 22), has, new GUIContent(Captain.HabitTitle[i], Captain.HabitNote[i]), toggle);
                if (now != has)
                {
                    work.habits[i] = now;
                    if (now)
                        for (int k = 0; k < Captain.HabitCount; k++)
                            if (k != i && Captain.Clash((Habit)i, (Habit)k)) work.habits[k] = false;
                }
                y += 24f;
            }
            GUI.EndScrollView();
            PadNav.KeepInView(ref scrollMid, r, firstInScroll);
        }

        /// <summary>How he will fight: the numbers from his axes, his leanings, strengths and weaknesses.</summary>
        void Preview(Rect r)
        {
            GUI.Label(new Rect(r.x, r.y, r.width, 24), "Як він воюватиме", head);
            string s = Describe(work, true);
            var rr = new Rect(r.x, r.y + 28f, r.width, r.height - 28f);
            float hh = wrap.CalcHeight(new GUIContent(s), rr.width - 18f);
            scrollRight = GUI.BeginScrollView(rr, scrollRight, new Rect(0, 0, rr.width - 18f, Mathf.Max(hh, rr.height - 2f)));
            GUI.Label(new Rect(0, 0, rr.width - 18f, hh), s, wrap);
            PadNav.StickScroll(ref scrollRight);
            GUI.EndScrollView();
        }

        /// <summary>The whole picture of a captain in words (rich text). <paramref name="numbers"/>: with the leanings and thresholds.</summary>
        public static string Describe(Captain c, bool numbers)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append($"<b>{c.Sketch(4)}</b>\n");
            if (numbers)
            {
                sb.Append($"\n<b>Числа</b>\n");
                sb.Append($"дистанція бою ×{c.RangeScale:F2} · поріг пострілу ×{c.HoldFire:F2}\n");
                sb.Append($"тікає: вода > {c.RetreatFlood * 100f:F0}%, люди < {c.RetreatCrew * 100f:F0}%, рангоут < {c.RetreatRig * 100f:F0}%\n");
                sb.Append($"всі на ремонт з {c.RepairFlood * 100f:F0}% води · здається: вода > {c.StrikeFlood * 100f:F0}%{(c.StrikeCrew > 0f ? $", люди < {c.StrikeCrew * 100f:F0}%" : "")}\n");
                var t = c.AmmoTaste;
                sb.Append($"смак: ядра ×{t.x:F2}, книпелі ×{t.y:F2}, картеч ×{t.z:F2} · свобода вибору {c.AmmoTemperature:F2}\n");
                sb.Append($"поворот під залп до {50f * c.FireTurnScale:F0}° · страх ризику ×{c.RiskDread:F2}\n");
                sb.Append($"думає ×{c.ThinkScale:F2} інтервалу рівня · кидає план при чистій вигідності < {c.PlanHold:F2} через {c.AbortDelay:F1} с, «іде не так» — через {0.3f * c.AbortDelay:F1} с\n");
                sb.Append($"упертість режиму +{c.Hysteresis:F2} · вага поздовжнього ×{c.RakeDrive:F2} (бій бортом 0.75) · вважає себе побитим при корпусі < {c.RetreatHull * 100f:F0}%\n");
                sb.Append($"пам'ять бою: невдалий хід знімає {60f * c.MemoryGain:F0}% схильності, забувається наполовину за {c.MemoryHalfLife:F0} с · " +
                          $"{(c.CounterNeeds == 0 ? "на манеру ворога не відповідає" : $"відповідає на манеру ворога з {c.CounterNeeds}-го разу")}\n");
                sb.Append($"запал: залп на 5% втрат злить на {Mathf.Min(0.5f * c.TemperGain, 1f) * 100f:F0}%, холоне за {c.TemperCool:F0} с · настрій: режими ±{c.ModeMood:F2}, дистанція ±{c.RangeMood * 100f:F0}%\n");
                sb.Append($"вітрил у бою ≥ {c.MinFightSail * 100f:F0}% · помилка в повороті через вітер до ±{c.WindMisjudge * 100f:F0}% · з минулих боїв ±{c.LearnShift * 100f:F0} п.\n");
                sb.Append($"\n<b>Схильності</b> (при середній вигідності — це і є шанс)\n");
                for (int i = 0; i < Captain.ActTitle.Length; i++)
                {
                    float l = c.Lean((Act)i);
                    if (i == (int)Act.KeepsWay || i == (int)Act.ReadsWind) continue;   // a measure now, shown above
                    sb.Append(i == (int)Act.Rake ? $"{Captain.ActTitle[i]}: вага ×{c.RakeDrive:F2}\n" : $"{Captain.ActTitle[i]}: {l * 100f:F0}%\n");
                }
                sb.Append("\n<b>Трюки</b> (береться за нього · майстерність; пробує кожен капітан)\n");
                for (int i = 0; i < Captain.TrickCount; i++)
                    sb.Append($"{Captain.TrickTitle[i]}: {c.Lean((Trick)i) * c.TrickUse((Trick)i) * 100f:F0}% · {c.tricks[i] * 100f:F0}%\n");
            }
            else
            {
                sb.Append($"Вміння: {c.TricksText()}\n");
            }
            sb.Append($"Звички: {c.HabitsText()}\n");
            sb.Append("\n<b>Сильні сторони</b>\n");
            foreach (var x in c.Strengths()) sb.Append("• ").Append(x).Append('\n');
            sb.Append("\n<b>Слабкості — як його бити</b>\n");
            foreach (var x in c.Weaknesses()) sb.Append("• ").Append(x).Append('\n');
            return sb.ToString();
        }
    }
}
