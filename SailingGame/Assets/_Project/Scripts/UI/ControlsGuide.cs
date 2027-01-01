using SailingGame.UI.Toolkit;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// Every control of the game in one place (#155, the user 2026-12-14): the keyboard and the mouse as a table, the PS
    /// gamepad as a drawn controller with callouts and a table of the rest. The settings' "Керування" tab draws it.
    /// A change to the controls (a key, a mouse or pad button, an action added or gone) updates this list in the same
    /// work (.claude/rules/controls.md).
    /// </summary>
    public static class ControlsGuide
    {
        public readonly struct Row
        {
            public readonly string keys, what;
            public Row(string keys, string what) { this.keys = keys; this.what = what; }
        }

        public sealed class Group
        {
            public readonly string title;
            public readonly bool dim;   // for tests / not yet there: grey
            public readonly Row[] rows;
            public Group(string title, bool dim, params Row[] rows) { this.title = title; this.dim = dim; this.rows = rows; }
        }

        // ------------------------------------------------------------------ the keyboard and the mouse

        public static readonly Group[] Keyboard =
        {
            new Group("Корабель", false,
                new Row("A / D", "Штурвал: тримаєш — кермо рухається, відпустив — лишається; через центр — із зупинкою"),
                new Row("A / D двічі", "Штурвал одразу до краю; з протилежного борту — спершу в центр"),
                new Row("W / S", "Вітрила: ступінь більше / менше — косі, верхні, середні, нижні прямі, прямі бушприта"),
                new Row("X", "Реї проти вітру (симуляторний хід): прямі женуть корабель назад, стерно тоді діє навпаки. Натисни ще раз, щоб відпустити реї. Вони відпускаються самі, коли задній хід неможливий")),
            new Group("Гармати", false,
                new Row("Миша над морем", "Точка прицілу"),
                new Row("Колесо", "Лише симуляційний приціл: висота точки (крок 2 м); в аркадному висота — за снарядом"),
                new Row("ЛКМ", "Залп активного борту. У режимі одиночних — постріл у перехрестя, затиснути для черги"),
                new Row("E", "Перемкнути ЛКМ між залпом та одиночними пострілами"),
                new Row("Ctrl + колесо", "Аркадний приціл: вгору — ширша зона, вниз — вужча"),
                new Row("ПКМ (клік)", "Симуляційний: закріпити зону борту; ще клік на закріпленому борті — зняти"),
                new Row("ПКМ + протягнути", "Симуляційний: форма зони: вбік — ширша, вгору — вища"),
                new Row("1 / 2 / 3", "Ядра / книпелі / картеч (обидва борти перезаряджаються)")),
            new Group("Приціл на екрані", false,
                new Row("Кільце", "Жовте — заряджені гармати. Сектор вибраної одиночної гармати виступає з кільця"),
                new Row("Конус / дуга", "Конус показує, куди полетять ядра залпу. У режимі одиночних замість конуса видно дугу вибраної гармати"),
                new Row("Червоне", "Біля прицілу — межа стелі чи дальності")),
            new Group("Екіпаж", false,
                new Row("R", "Усі на ремонт; ще раз — відкликати"),
                new Row("T", "Усі гасити пожежу; ще раз — відкликати"),
                new Row("Y", "На мілині: усі знімати корабель; ще раз — відкликати")),
            new Group("Камера", false,
                new Row("Колесо", "Відстань камери (із симуляційним прицілом — Ctrl + колесо)"),
                new Row("Shift + колесо", "Зсунути камеру вбік"),
                new Row("Клік колесом", "Увімкнути або вимкнути огляд мишею. Із симуляційним прицілом — вид з палуби й назад"),
                new Row("ПКМ (клік)", "Вид з палуби й назад з аркадним прицілом"),
                new Row("Затиснути колесо", "Тимчасово обертати камеру мишею до відпускання"),
                new Row("Alt", "На палубі — вільний курсор (миша не водить приціл)"),
                new Row("F", "Взяти у фокус ворога під курсором або зняти фокус"),
                new Row("V", "Вільна камера: увімкнути / вимкнути")),
            new Group("Вільна камера (V)", false,
                new Row("W / A / S / D", "Політ"),
                new Row("Q / E", "Вниз / вгору"),
                new Row("Shift / Ctrl", "Швидше / повільніше"),
                new Row("Колесо", "Швидкість польоту"),
                new Row("ПКМ чи колесо затиснуті", "Дивитись навколо")),
            new Group("Бій і вікна", false,
                new Row("Пробіл", "Активна пауза"),
                new Row("- / =", "Швидкість часу: повільніше / швидше — 0,5×, 1×, 2×, 4×; і біля острова в кар'єрі. Кнопки швидкості й паузи — під мінімапою"),
                new Row("M", "Мінімапа"),
                new Row("Esc", "Меню гри; у вікні — назад, у F11 — закрити панель"),
                new Row("F4", "Вибір кораблів — новий бій"),
                new Row("F10", "Статистика"),
                new Row("Enter", "У вікні «Новий бій» — в бій; у полі назви мапи — зберегти назву (Esc — скасувати)"),
                new Row("ЛКМ + протягнути", "Список мап у вікні «Новий бій»: порядок обраних")),
            new Group("Мапа кар'єри", false,
                new Row("ЛКМ", "Плисти сюди; клік по порту — до його стоянки"),
                new Row("Shift + ЛКМ", "Додати ще одну точку до маршруту"),
                new Row("ЛКМ по синій лінії", "Поки корабель чекає на вітер перед протокою — піти цим обходом"),
                new Row("ПКМ", "Зняти весь маршрут; з Shift — лише останню точку"),
                new Row("ЛКМ + протягнути", "Рухати мапу"),
                new Row("Колесо", "Зум до курсора, з фокусом на кораблі — до корабля"),
                new Row("Пробіл", "Пауза: курс можна прокладати, корабель стоїть; ще раз — плисти"),
                new Row("1 / 2 / 3 / 4", "Швидкість ×1 / ×2 / ×4 / ×8"),
                new Row("F", "Мапа знову тримається корабля"),
                new Row("N / Enter", "Вийти в плавання з будь-якого місця (до берега менш як 3 км — підійти до острова)"),
                new Row("N", "У плаванні — назад на мапу; те саме — значок під мінімапою"),
                new Row("Esc", "Меню мапи: продовжити, налаштування, вийти")),
            new Group("Повтор бою", false,
                new Row("Пробіл", "Пауза / грати"),
                new Row("R", "Змінити напрям: вперед / назад"),
                new Row("↑ / ↓", "Швидкість: ×0.25 … ×8"),
                new Row("← / →", "На 1 с назад / вперед (тримати — мотати); Shift — 10 с, Ctrl — 0.1 с"),
                new Row("Home / End", "На початок / у кінець"),
                new Row("Page Up / Page Down", "Попередній / наступний момент, коли бот міг стрельнути й не стрельнув"),
                new Row("1 / 2", "Сектори вогню: твої / бота"),
                new Row("T", "Вид зверху: обидва кораблі, сектори як на мапі (колесо — масштаб)"),
                new Row("C", "Камера на інший корабель"),
                new Row("Колесо, затиснуте колесо, V", "Відстань, огляд, вільна камера"),
                new Row("Enter", "Питання Claude на цю секунду; Enter ще раз — надіслати"),
                new Row("Enter / Esc", "У списку повторів, у полі назви запису — зберегти / скасувати")),
            new Group("Для тестів", true,
                new Row("Shift + R", "Миттєво полагодити свій корабель"),
                new Row("Alt + T", "Тестова пожежа на своїй палубі; Shift + T — на ворожій; Ctrl + T — загасити всі"),
                new Row(", / .", "Повернути вітер"),
                new Row("F5", "Стрільби з поточними складами. Решта кораблів стоїть на місці"),
                new Row("F9", "Наступна складність усім ботам і бій заново"),
                new Row("F3", "FPS на екрані; Ctrl + F3 — замір продуктивності"),
                new Row("F11", "Збережені сцени й дев-налаштування. У «Дев-фічах» можна ввімкнути FPS і відстань до курсора"),
                new Row("Enter / Shift+Enter", "Чат перевірки: надіслати / новий рядок"),
                new Row("Ctrl+Z / Esc", "Знімок у чаті перевірки: скасувати штрих / закрити без знімка"),
                new Row("F12", "Знімки островів")),
        };

        // ------------------------------------------------------------------ the gamepad: the scheme's callouts

        struct Callout
        {
            public readonly Vector2 at;   // the button on the scheme (scheme units, Scheme × SchemeH)
            public readonly string keys, what;
            public Callout(float x, float y, string keys, string what) { at = new Vector2(x, y); this.keys = keys; this.what = what; }
        }

        // top to bottom on each side, so the lines do not cross
        static readonly Callout[] LeftCallouts =
        {
            new Callout(66f, 7f, "L2", "Тримати: правий стік — камера; ↑ / ↓ — висота прицілу (симуляційний)"),
            new Callout(66f, 22f, "L1", "Тримати — коло, лівий стік вибирає: снаряд, борт, ремонт, мілина, пожежа"),
            new Callout(80f, 45f, "Create", "Мінімапа; тримати — вільна камера"),
            new Callout(112f, 58f, "Тачпад", "Активна пауза"),
            new Callout(58f, 64f, "↑ / ↓", "Вітрила: більше / менше"),
            new Callout(44f, 78f, "← / →", "Снаряд: ядра → книпелі → картеч"),
            new Callout(100f, 118f, "Лівий стік", "Штурвал; натиснути (L3) — кермо прямо"),
        };

        static readonly Callout[] RightCallouts =
        {
            new Callout(194f, 7f, "R2", "Залп бортом, де приціл"),
            new Callout(194f, 22f, "R1", "Постріл однією гарматою"),
            new Callout(180f, 45f, "Options", "Меню гри"),
            new Callout(202f, 60f, "△", "Кар'єра, у плаванні: тримати — на мапу"),
            new Callout(184f, 78f, "□", "—"),
            new Callout(220f, 78f, "○", "Наступний ворог у фокус"),
            new Callout(202f, 96f, "✕", "Камера: 40 / 165 / 260 м; тримати — вид з борту (палуба) і назад"),
            new Callout(160f, 118f, "Правий стік", "Точка прицілу; R3 — ширина зони (симуляційний: закріпити / зняти)"),
        };

        /// <summary>The gamepad's rest, under the scheme.</summary>
        public static readonly Group[] Pad =
        {
            new Group("Бій", false,
                new Row("Лівий стік", "Кермо рухається, поки стік відхилено (що далі — то швидше); відпустив — лишається; через центр — із зупинкою"),
                new Row("← / →", "Снаряд вибирається одразу, борти перезаряджаються через 0.5 с після останнього натиску"),
                new Row("R1 / R2", "Перші 4 с бою й в активній паузі гармати мовчать"),
                new Row("L1 тримати", "Коло відкрите, поки тримаєш: лівим стіком на снаряд (вгорі), борт (ліворуч / праворуч) чи ремонт / зняття з мілини / пожежу (внизу) — спрацьовує одразу, стік можна відпустити. Вибране — золотим; кермо поки стоїть"),
                new Row("Ремонт / пожежа в колі", "Усі на роботу; навести ще раз — назад. Сірі, коли робити нічого (нема пошкоджень чи пожежі) або екіпаж зайнятий іншим"),
                new Row("Борт у колі", "Приціл переходить на той борт на ту саму дальність, камера плавно переїжджає дивитись на нього (з палуби — на той борт)"),
                new Row("Правий стік", "Водить точку прицілу по воді: вбік — вбік на екрані, вгору — далі; з палуби — як миша"),
                new Row("R3", "Аркадний приціл: ширина зони — точка / пів борту / борт. Симуляційний: закріпити зону борту там, де точка; на закріпленому борті — зняти (зона знову йде за точкою)"),
                new Row("L2 + правий стік", "Огляд камерою (точка стоїть)"),
                new Row("L2 + ↑ / ↓", "Симуляційний приціл: висота точки, крок 2 м")),
            new Group("Відчуття (DualSense)", false,
                new Row("R2 тугий", "Поки борт прицілу заряджений: опір росте до 70% ходу й зривається — залп; м'який — залпу нема (стріляє теж на 70%)"),
                new Row("Вібрація", "Попадання по тобі — весь джой, сильніше від більшої шкоди; твої гармати — поштовх у руці борту, що стріляє"),
                new Row("Поштовх", "Борт дозарядився — у руці його боку (лівий борт — ліва); борт прицілу — ще й курок R2 дрижить")),
            new Group("Вільна камера (тримати Create)", false,
                new Row("Лівий стік", "Політ"),
                new Row("Правий стік", "Дивитись навколо"),
                new Row("L2 / R2", "Вниз / вгору"),
                new Row("↑ / ↓", "Швидкість польоту"),
                new Row("L1 / R1", "Повільніше ×¼ / швидше ×4")),
            new Group("Вікна й меню", false,
                new Row("D-pad, лівий стік", "Вибір пункту (підсвічується, як під мишею)"),
                new Row("✕", "Натиснути"),
                new Row("○, Options", "Назад"),
                new Row("L1 / R1", "Вкладки налаштувань"),
                new Row("R2", "«В бій!» у вікні нового бою"),
                new Row("✕ на ▲ / ▼", "Список мап у вікні нового бою: порядок обраних"),
                new Row("← / →", "Повзунок: ±5%"),
                new Row("Правий стік", "Прокрутити текст")),
            new Group("Мапа кар'єри", false,
                new Row("Лівий стік", "Рухати мапу"),
                new Row("Правий стік ↑ / ↓", "Зум до перехрестя, з фокусом на кораблі — до корабля"),
                new Row("✕", "Плисти туди, де перехрестя; з L2 — додати точку до маршруту"),
                new Row("✕ на синій лінії", "Поки корабель чекає на вітер перед протокою — піти цим обходом"),
                new Row("R3", "Зняти весь маршрут; з L2 — лише останню точку"),
                new Row("□", "Пауза / плисти"),
                new Row("L1 / R1", "Повільніше / швидше"),
                new Row("△", "Мапа знову тримається корабля"),
                new Row("R2", "Вийти в плавання з будь-якого місця (до берега менш як 3 км — підійти до острова)"),
                new Row("△ тримати", "У плаванні — назад на мапу"),
                new Row("○, Options", "Меню мапи: продовжити, налаштування, вийти")),
            new Group("Пристрій", false,
                new Row("Будь-яка кнопка", "Гра сама переходить на геймпад (курсор ховається); клавіша чи миша — назад на клавіатуру")),
            new Group("Поки нема", true,
                new Row("Реї проти вітру", "Клавіша X у симуляторному режимі ходу"),
                new Row("Швидкість часу", "Лише клавішами - / ="),
                new Row("Форма зони", "Симуляційний приціл: ширина й висота зони (протягування ПКМ) — лише мишею"),
                new Row("Seed, ім'я", "Поле seed, ім'я капітана й сегменти циферблатів — лише мишею й клавіатурою")),
        };

        // ------------------------------------------------------------------ drawing

        static readonly Color Gold = new Color(0.95f, 0.78f, 0.35f);
        const float KeyW = 190f, GroupGap = 10f, TitleH = 26f, RowGap = 4f;
        const float SchemeW = 260f, SchemeH = 200f, SchemeScale = 1.3f, LabelGap = 18f;

        static GUIStyle titleStyle, dimTitle, keyStyle, dimKey, whatStyle, dimWhat, callout;
        static Texture2D disc;

        static void Styles()
        {
            if (titleStyle != null) return;
            titleStyle = new GUIStyle(UiKitGui.Label(UiTextRole.Caption)) { fontSize = 16, fontStyle = FontStyle.Bold };
            titleStyle.normal.textColor = Gold;
            dimTitle = new GUIStyle(titleStyle);
            dimTitle.normal.textColor = new Color(0.68f, 0.68f, 0.66f);
            keyStyle = new GUIStyle(UiKitGui.Label(UiTextRole.Caption)) { fontSize = 14, fontStyle = FontStyle.Bold, wordWrap = true, richText = true };
            keyStyle.normal.textColor = new Color(0.98f, 0.9f, 0.7f);
            dimKey = new GUIStyle(keyStyle);
            dimKey.normal.textColor = new Color(0.7f, 0.7f, 0.68f);
            whatStyle = new GUIStyle(UiKitGui.Label(UiTextRole.Caption)) { fontSize = 14, wordWrap = true };
            whatStyle.normal.textColor = new Color(0.86f, 0.86f, 0.84f);
            dimWhat = new GUIStyle(whatStyle);
            dimWhat.normal.textColor = new Color(0.66f, 0.66f, 0.64f);
            callout = new GUIStyle(UiKitGui.Label(UiTextRole.Caption)) { fontSize = 13, wordWrap = true, richText = true };
            callout.normal.textColor = new Color(0.86f, 0.86f, 0.84f);
        }

        /// <summary>A soft white disc: ellipses, the sticks, the face buttons.</summary>
        static Texture2D Disc()
        {
            if (disc != null) return disc;
            const int n = 64;
            disc = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = new Vector2(x + 0.5f - n / 2f, y + 0.5f - n / 2f).magnitude;
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(255f * Mathf.Clamp01(n / 2f - d)));
                }
            disc.SetPixels32(px);
            disc.Apply();
            return disc;
        }

        public static float TableHeight(Group[] groups, float width)
        {
            Styles();
            float h = 0f;
            foreach (var g in groups)
            {
                h += TitleH;
                foreach (var r in g.rows) h += RowHeight(r, width) + RowGap;
                h += GroupGap;
            }
            return h;
        }

        static float RowHeight(Row r, float width) =>
            Mathf.Max(keyStyle.CalcHeight(new GUIContent(Glyphs(r.keys)), KeyW - 10f), whatStyle.CalcHeight(new GUIContent(r.what), width - KeyW));

        /// <summary>Groups of "key — what it does" rows; returns the height drawn.</summary>
        public static float Table(Rect at, Group[] groups)
        {
            Styles();
            float y = at.y;
            foreach (var g in groups)
            {
                GUI.Label(new Rect(at.x, y, at.width, TitleH), g.title, g.dim ? dimTitle : titleStyle);
                y += TitleH;
                foreach (var r in g.rows)
                {
                    float h = RowHeight(r, at.width);
                    GUI.Label(new Rect(at.x + 8f, y, KeyW - 10f, h), Glyphs(r.keys), g.dim ? dimKey : keyStyle);
                    GUI.Label(new Rect(at.x + KeyW, y, at.width - KeyW, h), r.what, g.dim ? dimWhat : whatStyle);
                    y += h + RowGap;
                }
                y += GroupGap;
            }
            return y - at.y;
        }

        static string CalloutText(Callout c) => $"<b><color=#F2C75A>{Glyphs(c.keys)}</color></b>  {c.what}";

        /// <summary>○ △ □ are small in the game's font: drawn larger (✕ is fine).</summary>
        static string Glyphs(string keys) =>
            keys.Replace("○", "<size=20>○</size>").Replace("△", "<size=20>△</size>").Replace("□", "<size=20>□</size>");

        static float ColumnHeight(Callout[] side, float labelW)
        {
            float h = 0f;
            foreach (var c in side) h += Mathf.Max(30f, callout.CalcHeight(new GUIContent(CalloutText(c)), labelW)) + 6f;
            return h;
        }

        static float LabelWidth(float width) => (width - SchemeW * SchemeScale) / 2f - LabelGap;

        public static float SchemeHeight(float width)
        {
            Styles();
            float lw = LabelWidth(width);
            return Mathf.Max(SchemeH * SchemeScale + 20f, Mathf.Max(ColumnHeight(LeftCallouts, lw), ColumnHeight(RightCallouts, lw)));
        }

        /// <summary>The PS gamepad drawn, each button's job beside it; returns the height drawn.</summary>
        public static float Scheme(Rect at)
        {
            Styles();
            float h = SchemeHeight(at.width), lw = LabelWidth(at.width), sw = SchemeW * SchemeScale, sh = SchemeH * SchemeScale;
            var o = new Vector2(at.x + (at.width - sw) / 2f, at.y + (h - sh) / 2f);
            Vector2 P(float x, float y) => o + new Vector2(x, y) * SchemeScale;
            Rect R(float x, float y, float w, float hh) => new Rect(P(x, y), new Vector2(w, hh) * SchemeScale);

            var old = GUI.color;
            var tex = Texture2D.whiteTexture;
            var d = Disc();
            Color body = new Color(0.30f, 0.31f, 0.35f), shoulder = new Color(0.45f, 0.46f, 0.5f), dark = new Color(0.15f, 0.15f, 0.17f);

            // shoulders behind the body
            GUI.color = shoulder;
            GUI.DrawTexture(R(38f, 0f, 56f, 16f), d); GUI.DrawTexture(R(166f, 0f, 56f, 16f), d);
            GUI.color = shoulder * 1.15f;
            GUI.DrawTexture(R(34f, 15f, 64f, 14f), d); GUI.DrawTexture(R(162f, 15f, 64f, 14f), d);
            // the body: the middle, the two rounded ends, the grips
            GUI.color = body;
            GUI.DrawTexture(R(40f, 30f, 180f, 90f), tex);
            GUI.DrawTexture(R(10f, 30f, 110f, 110f), d); GUI.DrawTexture(R(140f, 30f, 110f, 110f), d);
            GUI.DrawTexture(R(12f, 80f, 92f, 120f), d); GUI.DrawTexture(R(156f, 80f, 92f, 120f), d);
            // the touchpad, Create, Options
            GUI.color = new Color(0.38f, 0.39f, 0.43f);
            GUI.DrawTexture(R(92f, 36f, 76f, 44f), tex);
            GUI.color = new Color(0.6f, 0.6f, 0.62f);
            GUI.DrawTexture(R(76f, 38f, 8f, 14f), d); GUI.DrawTexture(R(176f, 38f, 8f, 14f), d);
            // the D-pad
            GUI.color = dark;
            GUI.DrawTexture(R(52f, 62f, 12f, 32f), tex); GUI.DrawTexture(R(42f, 72f, 32f, 12f), tex);
            // the sticks
            foreach (float sx in new[] { 100f, 160f })
            {
                GUI.color = dark; GUI.DrawTexture(R(sx - 17f, 101f, 34f, 34f), d);
                GUI.color = new Color(0.32f, 0.33f, 0.36f); GUI.DrawTexture(R(sx - 11f, 107f, 22f, 22f), d);
            }
            // the face buttons in their colours
            Face(R(189f, 49f, 26f, 26f), "△", new Color(0.35f, 0.85f, 0.65f), d);
            Face(R(207f, 65f, 26f, 26f), "○", new Color(0.95f, 0.4f, 0.45f), d);
            Face(R(189f, 81f, 26f, 26f), "✕", new Color(0.5f, 0.65f, 1f), d);
            Face(R(171f, 65f, 26f, 26f), "□", new Color(0.92f, 0.55f, 0.85f), d);

            // the callouts: the left side's labels end at the scheme's left, the right side's start at its right
            Callouts(LeftCallouts, at.x, lw, at.y, h, true, P);
            Callouts(RightCallouts, at.xMax - lw, lw, at.y, h, false, P);
            GUI.color = old;
            return h;
        }

        static GUIStyle faceStyle;

        static void Face(Rect r, string glyph, Color c, Texture2D d)
        {
            GUI.color = new Color(0.13f, 0.13f, 0.15f);
            GUI.DrawTexture(r, d);
            if (faceStyle == null) faceStyle = new GUIStyle(UiKitGui.Label(UiTextRole.Caption)) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, padding = new RectOffset() };
            faceStyle.fontSize = Mathf.RoundToInt(r.height * (glyph == "✕" ? 0.6f : 0.95f));   // ○ △ □ are small in the font
            faceStyle.normal.textColor = c;
            GUI.color = Color.white;
            GUI.Label(r, glyph, faceStyle);
        }

        static void Callouts(Callout[] side, float x, float w, float top, float h, bool left, System.Func<float, float, Vector2> P)
        {
            float total = ColumnHeight(side, w), y = top + (h - total) / 2f;
            foreach (var c in side)
            {
                string text = CalloutText(c);
                float ch = Mathf.Max(30f, callout.CalcHeight(new GUIContent(text), w));
                var style = callout;
                style.alignment = left ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
                GUI.color = Color.white;
                GUI.Label(new Rect(x, y, w, ch), text, style);
                var from = new Vector2(left ? x + w + 4f : x - 4f, y + ch / 2f);
                var to = P(c.at.x, c.at.y);
                GUI.color = new Color(Gold.r, Gold.g, Gold.b, 0.7f);
                Line(from, to, 1.5f);
                GUI.DrawTexture(new Rect(to.x - 3f, to.y - 3f, 6f, 6f), Disc());
                y += ch + 6f;
            }
        }

        static void Line(Vector2 a, Vector2 b, float thick)
        {
            var m = GUI.matrix;
            float angle = Mathf.Atan2(b.y - a.y, b.x - a.x) * Mathf.Rad2Deg;
            GUIUtility.RotateAroundPivot(angle, a);
            GUI.DrawTexture(new Rect(a.x, a.y - thick / 2f, Vector2.Distance(a, b), thick), Texture2D.whiteTexture);
            GUI.matrix = m;
        }
    }
}
