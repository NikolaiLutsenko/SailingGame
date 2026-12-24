using SailingGame.Combat;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// "Налаштування прицілювання" (#154, MECHANICS.md M10.8): opened from the settings, over them (they hide meanwhile;
    /// Esc, passed to the settings, closes this first);
    /// the aiming aids' switches (AimAssist) and three sets. Every change is seen at once. Made by itself.
    /// </summary>
    public class AimSettingsWindow : MonoBehaviour
    {
        public static bool IsOpen => instance != null && instance.open;

        static AimSettingsWindow instance;
        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.97f);
        static readonly Color Gold = new Color(1f, 0.82f, 0.38f);
        static readonly string[] MarkNames = { "Вимк", "По центру", "З упередженням" };
        const float rowH = 34f;

        bool open;
        Vector2 scroll;
        GUIStyle title, label, button, chosen, done, toggle, hint, section;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Make()
        {
            if (instance != null) return;
            var go = new GameObject("Aim Settings Window");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<AimSettingsWindow>();
        }

        public static void Open() { Make(); instance.open = true; }

        public static void Close()
        {
            if (!IsOpen) return;
            instance.open = false;
            PlayerPrefs.Save();
        }

        void Styles()
        {
            if (title != null) return;
            title = new GUIStyle(GUI.skin.label) { fontSize = 24, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            title.normal.textColor = new Color(0.95f, 0.9f, 0.78f);
            label = new GUIStyle(GUI.skin.label) { fontSize = 17, alignment = TextAnchor.MiddleLeft };
            label.normal.textColor = new Color(0.88f, 0.88f, 0.88f);
            button = new GUIStyle(GUI.skin.button) { fontSize = 15 };
            chosen = new GUIStyle(button) { fontStyle = FontStyle.Bold };
            chosen.normal.textColor = chosen.hover.textColor = Gold;
            done = new GUIStyle(GUI.skin.button) { fontSize = 18 };
            toggle = new GUIStyle(GUI.skin.toggle) { fontSize = 17 };
            toggle.normal.textColor = toggle.onNormal.textColor = toggle.hover.textColor = toggle.onHover.textColor = new Color(0.88f, 0.88f, 0.88f);
            hint = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
            hint.normal.textColor = new Color(0.65f, 0.65f, 0.62f);
            section = new GUIStyle(label) { fontStyle = FontStyle.Bold };
            section.normal.textColor = Gold;
        }

        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => open, DrawGui);

        void DrawGui()   // OnGUI, only while there is something to draw (#250)
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.AimSettingsWindow");   // #250: IMGUI is drawn inside the render pipeline
            if (!open) return;
            Styles();
            GUI.depth = -210;

            const float w = 600f, pad = 30f, top = 64f, bottom = 80f, content = 780f;
            float inner = w - 2f * pad;
            float h = Mathf.Min(top + content + bottom, Screen.height - 20f);
            var box = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            var color = GUI.color; GUI.color = Back;
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = color;
            GUI.Label(new Rect(box.x, box.y + 14f, w, 34f), "Налаштування прицілювання", title);
            PadNav.Layer(PadNav.AimSettingsLayer);   // the pad's focus (#155)

            var view = new Rect(box.x, box.y + top, w, h - top - bottom);
            int firstInScroll = PadNav.Count;
            scroll = GUI.BeginScrollView(view, scroll, new Rect(0f, 0f, w - 20f, content));
            float y = 0f;

            // The aim itself (#321): each keeps its own switches below
            GUI.Label(new Rect(pad, y, inner, 28f), "Приціл", section);
            y += 30f;
            float aw = (inner - 6f) / 2f;
            if (PadNav.Button(new Rect(pad, y, aw, rowH), "Аркадний", AimAssist.Arcade ? chosen : button)) AimAssist.Mode = AimAssist.AimMode.Arcade;
            if (PadNav.Button(new Rect(pad + aw + 6f, y, aw, rowH), "Симуляційний (поки V2)", AimAssist.Arcade ? button : chosen)) AimAssist.Mode = AimAssist.AimMode.Sim;
            y += rowH + 4f;
            GUI.Label(new Rect(pad, y, inner, 34f), AimAssist.Arcade
                ? "Навів — стрельнув: висота за снарядом, ПКМ міняє ширину зони (точка / пів борту / борт)."
                : "Висота колесом, ПКМ закріплює зону, протягування задає її форму.", hint);
            y += 40f;

            // The sets
            GUI.Label(new Rect(pad, y, inner, 28f), "Набори", section);
            y += 30f;
            float bw = (inner - 18f) / 4f;
            if (PadNav.Button(new Rect(pad, y, bw, rowH), "Типово", AimAssist.IsDefaults() ? chosen : button)) AimAssist.Defaults();
            if (PadNav.Button(new Rect(pad + bw + 6f, y, bw, rowH), "Усе", AimAssist.IsAll() ? chosen : button)) AimAssist.All();
            if (PadNav.Button(new Rect(pad + 2f * (bw + 6f), y, bw, rowH), "Мінімум", AimAssist.IsMinimum() ? chosen : button)) AimAssist.Minimum();
            if (PadNav.Button(new Rect(pad + 3f * (bw + 6f), y, bw, rowH), "Без випередж.", AimAssist.IsNoLead() ? chosen : button)) AimAssist.NoLead();
            y += rowH + 4f;
            GUI.Label(new Rect(pad, y, inner, 34f), "Без випередження: конус і дуга без відхилення від ходу корабля, шпиль ворога — по його центру.", hint);
            y += 40f;

            GUI.Label(new Rect(pad, y, inner, 28f), "Куди полетить", section);
            y += 30f;
            y = Toggle(pad, y, inner, AimAssist.Cone, "Конус залпу", v => AimAssist.Cone = v);
            y = Toggle(pad, y, inner, AimAssist.ConeLines, "Лінії конуса на воді й по кораблю", v => AimAssist.ConeLines = v);
            y = Toggle(pad, y, inner, AimAssist.HitFill, "Заливка всього, у що влучить залп", v => AimAssist.HitFill = v);
            y = Toggle(pad, y, inner, AimAssist.SingleArc, "Дуга польоту одиночної гармати", v => AimAssist.SingleArc = v);
            y = Toggle(pad, y, inner, AimAssist.Drift, "Відхилення конуса й дуги від ходу корабля", v => AimAssist.Drift = v);
            const float nameW = 200f;
            GUI.Label(new Rect(pad, y, nameW, rowH), "Шпиль ворога", label);
            float mw = (inner - nameW - 12f) / 3f;
            for (int i = 0; i < 3; i++)
                if (PadNav.Button(new Rect(pad + nameW + i * (mw + 6f), y, mw, rowH), MarkNames[i], (int)AimAssist.EnemyMark == i ? chosen : button))
                    AimAssist.EnemyMark = (AimAssist.EnemyMarkMode)i;
            y += rowH + 6f;
            y = Toggle(pad, y, inner, AimAssist.Arrow, "Стрілка на ворога за кадром", v => AimAssist.Arrow = v);

            y += 8f;
            GUI.Label(new Rect(pad, y, inner, 28f), "Дальність і зона", section);
            y += 30f;
            y = Toggle(pad, y, inner, AimAssist.CrossLines, "Лінії перехрестя через віяло", v => AimAssist.CrossLines = v);
            y = Toggle(pad, y, inner, AimAssist.Labels, "Висота й дальність біля прицілу", v => AimAssist.Labels = v);
            y = Toggle(pad, y, inner, AimAssist.DeckScale, "Шкала дальності з палуби", v => AimAssist.DeckScale = v);
            y = Toggle(pad, y, inner, AimAssist.ZoneOutline, "Обрис зони", v => AimAssist.ZoneOutline = v);
            y += 6f;
            GUI.Label(new Rect(pad, y, inner, 40f), "Завжди видно: межі стелі й підлоги, шпиль над прицілом, кільце гармат, блимання.", hint);
            GUI.EndScrollView();
            PadNav.KeepInView(ref scroll, view, firstInScroll);

            if (PadNav.Button(new Rect(box.x + pad, box.yMax - 62f, w - 2f * pad, 44f), Core.PadInput.UsingPad ? "Назад  (○)" : "Назад  (Esc)", done)) Close();
            var ev = Event.current;
            if (ev.type == EventType.MouseDown && box.Contains(ev.mousePosition)) ev.Use();
        }

        float Toggle(float x, float y, float width, bool on, string name, System.Action<bool> set)
        {
            bool now = PadNav.Toggle(new Rect(x, y, width, rowH), on, "  " + name, toggle);
            if (now != on) set(now);
            return y + rowH;
        }
    }
}
