using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using SailingGame.Career;
using SailingGame.Core;
using SailingGame.MapGen;
using SailingGame.UI.Toolkit;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace SailingGame.UI
{
    /// <summary>
    /// The main menu's «Кар'єра» (MECHANICS.md M22.6), on UI Toolkit: the five save slots, a new career's name and seed,
    /// and the career itself, its paper map (<see cref="CareerMap"/>). Lives and dies with the main menu.
    /// The elements are made anew when the page or the screen's size changes; in between only colours and the typed text.
    /// The mouse is read from Mouse.current and the pad through <see cref="PadNav"/>, as everywhere in the game's HUD.
    /// </summary>
    public sealed class CareerScreen : MonoBehaviour
    {
        enum Page { Slots, New, Making, Map }

        static CareerScreen instance;
        public static bool IsOpen => instance != null && instance.open;

        const int NameLength = 40, SeedLength = 9;
        static readonly Color Dark = new Color(0.01f, 0.015f, 0.025f), TextColor = new Color(0.95f, 0.91f, 0.8f),
            Gold = new Color(1f, 0.8f, 0.36f), Dim = new Color(1f, 1f, 1f, 0.6f), Red = new Color(1f, 0.5f, 0.4f);

        sealed class Btn
        {
            public Rect r;
            public VisualElement box;
            public Label label;
            public Color color;
            public bool Shown => shown == null || shown();
            public Action act;
            public Func<bool> shown, lit;   // null: always, never
            public Func<string> text;       // null: as made
            public float back;              // its own dark back over a picture
        }

        sealed class Field
        {
            public Rect r;
            public VisualElement box;
            public Label label;
            public string text = "", empty = "";
            public int max;
            public bool digits;
        }

        bool open;
        Page page;
        VisualElement root;
        Vector2Int builtFor;
        readonly List<Btn> buttons = new List<Btn>();
        Btn pressed;
        CareerSlot[] slots;
        /// <summary>The slot asked about («Видалити?»); 0 = none.</summary>
        int asked;
        int newSlot;
        readonly Field nameField = new Field { max = NameLength }, seedField = new Field { max = SeedLength, digits = true, empty = "випадковий" };
        Field typing;
        Keyboard keyboard;
        string message = "";
        bool unsaved;   // leaving failed to save: offer to leave without it
        Task<WorldData> making;
        float madeSince;
        Label progress;
        CareerMap map;
        bool menuOpen, settingsWere;   // the map's own menu (Esc) over it; the settings were open last frame: their Esc is not ours
        VisualElement menuShade;

        public static void Open()
        {
            if (instance == null || instance.open) return;
            instance.root ??= Ui.Box(HudRoot.Layer(HudLayer.Popups), null, "Career");
            if (instance.root.parent == null) return;   // no UI Toolkit panel
            instance.open = true;
            instance.slots = CareerSaves.ReadAll();
            instance.Go(Page.Slots);
        }

        void Awake() => instance = this;

        void OnDestroy()
        {
            Listen(null);
            CloseMap();
            root?.RemoveFromHierarchy();
            if (instance == this) instance = null;
        }

        void Leave()
        {
            open = false;
            slots = null;   // five worlds
            CloseMap();
            Listen(null);
            root.Show(false);
        }

        void CloseMap()
        {
            menuOpen = false;
            map?.Dispose();
            map = null;
        }

        void Go(Page to, string say = "")
        {
            page = to;
            message = say;
            asked = 0;
            if (to != Page.New) Listen(null);
            if (to != Page.Map) unsaved = false;
            Build();
        }

        // ------------------------------------------------------------------ every frame

        void Update()
        {
            if (!open) return;
            if (page == Page.Making)
            {
                if (making.IsCompleted) Made();
                return;
            }
            if (SettingsWindow.IsOpen || settingsWere || !PadInput.Cancel()) return;
            if (page == Page.New) Go(Page.Slots);
            else if (page == Page.Map && map.Ready) MapMenu(!menuOpen);
            else if (page == Page.Map) ToMenu();
            else if (asked != 0) Ask(0);
            else Leave();
        }

        void LateUpdate()
        {
            if (!open) return;
            settingsWere = SettingsWindow.IsOpen;
            if (builtFor.x != Screen.width || builtFor.y != Screen.height) Build();
            if (page == Page.Map && (map.TakeReady() || (map.Failed && buttons.Count == 0))) Build();
            bool onMap = page == Page.Map && map.Ready;
            // over the menu's black curtain (the GUI's, drawn over this) while its world is still being made
            root.Fill(new Color(Dark.r, Dark.g, Dark.b, onMap ? 1f : Mathf.Max(0.72f, MainMenu.Curtain)));
            if (page == Page.Making || (page == Page.Map && !map.Ready && !map.Failed))
                progress.Set((page == Page.Making ? "Створюється світ" : "Розгортається мапа") + new string('.', 1 + (int)((Time.unscaledTime - madeSince) * 2f) % 3), TextColor);
            if (page == Page.New) { Draw(nameField); Draw(seedField); }

            var mouse = Mouse.current;
            Vector2 at = mouse != null ? mouse.position.ReadValue() : new Vector2(-1f, -1f);
            bool byMouse = mouse != null && !PadInput.UsingPad && !settingsWere;
            at.y = Screen.height - at.y;
            bool down = byMouse && mouse.leftButton.wasPressedThisFrame, up = byMouse && mouse.leftButton.wasReleasedThisFrame;
            if (down && page == Page.New) typing = nameField.r.Contains(at) ? nameField : seedField.r.Contains(at) ? seedField : null;

            if (onMap)   // after the look at the buttons: a click on one is not for the map
            {
                bool over = false;
                foreach (var b in buttons) over |= b.Shown && b.r.Contains(at);
                map.Tick(at, byMouse && !over, !menuOpen);
                menuShade.Show(menuOpen);
            }
            bool padMap = settingsWere || (onMap && !menuOpen);
            PadNav.Layer(padMap ? PadNav.NoLayer : PadNav.CareerLayer + (int)page);   // on the map the pad's buttons are the map's own
            Btn fired = null;
            int focused = -1;
            for (int i = 0; i < buttons.Count; i++)
            {
                var b = buttons[i];
                bool over = byMouse && b.Shown && b.r.Contains(at);
                if (!padMap && b.Shown && PadNav.Element(b.r)) fired = b;
                if (!padMap && b.Shown && PadNav.LastFocused) focused = i;
                if (over && down) pressed = b;
                if (over && up && pressed == b) fired = b;
            }
            if (up) pressed = null;
            fired?.act();
            if (!open) return;
            // after the act: the buttons it made anew get their look in this very frame, or they would blink
            for (int i = 0; i < buttons.Count; i++)
            {
                var b = buttons[i];
                b.box.Show(b.Shown);
                if (!b.Shown) continue;
                bool hot = i == focused || (byMouse && b.r.Contains(at));
                b.box.Fill(b.back > 0f ? new Color(hot ? 0.2f : 0.05f, hot ? 0.14f : 0.035f, hot ? 0.08f : 0.02f, b.back) : new Color(1f, 1f, 1f, hot ? 0.14f : 0.05f));
                b.label.Set(b.text != null ? b.text() : b.label.text, hot || (b.lit != null && b.lit()) ? Gold : b.color);
            }
        }

        // ------------------------------------------------------------------ typing

        void Listen(Keyboard to)
        {
            if (keyboard != null) keyboard.onTextInput -= Type;
            keyboard = to;
            if (keyboard != null) keyboard.onTextInput += Type;
            if (to == null) typing = null;
        }

        void Type(char c)
        {
            if (typing == null) return;
            if (c == '\b')
            {
                if (typing.text.Length > 0) typing.text = typing.text.Substring(0, typing.text.Length - 1);
            }
            else if (c == '\u0016') foreach (char p in GUIUtility.systemCopyBuffer ?? "") Add(p);   // Ctrl+V
            else Add(c);
        }

        void Add(char c)
        {
            if (char.IsControl(c) || typing.text.Length >= typing.max || (typing.digits && (c < '0' || c > '9'))) return;
            typing.text += c;
        }

        void Draw(Field f)
        {
            bool on = typing == f;
            string caret = on && Time.unscaledTime % 1f < 0.5f ? "|" : "";
            bool hint = f.text.Length == 0 && !on;
            f.label.Set(hint ? f.empty : f.text + caret, hint ? Dim : TextColor);
            f.box.Frame(1f, on ? Gold : new Color(1f, 1f, 1f, 0.3f));
        }

        // ------------------------------------------------------------------ what the buttons do

        void Ask(int slot)
        {
            asked = slot;
            message = "";
            Build();
        }

        void Delete(int slot)
        {
            bool done = CareerSaves.Delete(slot);
            slots[slot - 1] = CareerSaves.Read(slot);
            Go(Page.Slots, done ? "" : "Не вдалося видалити збереження.");
        }

        void Continue(int slot)
        {
            if (CareerSaves.Continue(slot)) { Go(Page.Map); return; }
            slots[slot - 1] = CareerSaves.Read(slot);
            Go(Page.Slots, "Не вдалося відкрити збереження.");
        }

        void NewCareer(int slot)
        {
            newSlot = slot;
            nameField.text = nameField.empty = "Кар'єра " + slot;
            seedField.text = "";
            Go(Page.New);
            Listen(Keyboard.current);
        }

        void Make()
        {
            int seed = int.TryParse(seedField.text, NumberStyles.None, CultureInfo.InvariantCulture, out int typed)
                ? typed : new System.Random().Next(1, 1000000000);
            madeSince = Time.unscaledTime;
            making = Task.Run(() => WorldGenerator.Generate(seed, new WorldSettings()));
            Go(Page.Making);
        }

        void Made()
        {
            var done = making;
            making = null;
            if (done.IsFaulted)
            {
                Debug.LogException(done.Exception);
                Go(Page.Slots, "Не вдалося створити світ. Спробуй інший сид.");
                return;
            }
            var world = done.Result;
            Debug.Log($"[Career] world of seed {world.seed} made in {world.generationSeconds:F1} s: {world.islands.Count} islands, {world.ports.Count} ports");
            string name = nameField.text.Trim();
            bool begun = CareerSaves.Begin(newSlot, CareerState.New(name.Length > 0 ? name : nameField.empty, world));
            if (begun) Go(Page.Map);
            else
            {
                slots[newSlot - 1] = CareerSaves.Read(newSlot);
                Go(Page.Slots, "Не вдалося записати збереження.");
            }
        }

        /// <summary>The map's own menu: the map stays as it is under it, the ship waits.</summary>
        void MapMenu(bool on)
        {
            menuOpen = on;
            if (on) map.Save();
        }

        void ToMenu()
        {
            if (CareerSaves.Close()) { Leave(); return; }
            unsaved = true;
            if (map != null) map.NotSaved = true;
            Build();
        }

        void ToMenuUnsaved()
        {
            CareerSaves.Drop();
            Leave();
        }

        // ------------------------------------------------------------------ making the page

        float u;   // px per a pixel of 1080p
        const float Left = 72f, Wide = 1100f, RowH = 104f, RowGap = 14f;

        void Build()
        {
            builtFor = new Vector2Int(Screen.width, Screen.height);
            u = Mathf.Min(Screen.height / 1080f, Screen.width / 1300f);   // a narrow window: all of it smaller
            buttons.Clear();
            pressed = null;
            root.Clear();
            root.Place(0f, 0f, Screen.width, Screen.height);
            root.Show(true);
            switch (page)
            {
                case Page.Slots: BuildSlots(); break;
                case Page.New: BuildNew(); break;
                case Page.Making: progress = Say(Left, 200f, "Створюється світ.", 30, TextColor); break;
                case Page.Map: BuildMap(); break;
            }
        }

        void BuildSlots()
        {
            Say(Left, 90f, "Кар'єра", 46, TextColor, true);
            float y = 190f;
            foreach (var s in slots)
            {
                var box = Ui.Box(root, new Color(Dark.r, Dark.g, Dark.b, 0.7f));
                box.Place(Px(Left, y, Wide, RowH));
                float x = Left + 24f;
                int n = s.number;
                bool good = s.status == SlotStatus.Good;
                string head = good ? s.career.name : s.status == SlotStatus.Empty ? "Порожній слот"
                    : s.status == SlotStatus.Newer ? "Збережено новішою версією гри" : "Збереження пошкоджене";
                Say(x, y + 14f, $"{n}.  {head}", 28, good ? TextColor : s.status == SlotStatus.Empty ? Dim : Red, good);
                if (good) Say(x, y + 60f, $"День {s.career.Day}  ·  {ShipName(s.career)}  ·  {Saved(s.career)}", 19, Dim);

                float right = Left + Wide - 24f - 200f, mid = right - 214f, by = y + (RowH - 52f) / 2f;
                if (s.status == SlotStatus.Empty) Button(right, by, 200f, "Почати", TextColor, () => NewCareer(n));
                else if (asked == n)
                {
                    // «Скасувати» under the mouse and the pad's focus that pressed «Видалити»: a second press deletes nothing
                    void Yes() => Button(mid, by, 200f, "Так, видалити", Red, () => Delete(n));
                    void No() => Button(right, by, 200f, "Скасувати", TextColor, () => Ask(0));
                    if (good) { Yes(); No(); } else { No(); Yes(); }
                }
                else
                {
                    if (good) Button(mid, by, 200f, "Продовжити", TextColor, () => Continue(n));
                    Button(right, by, 200f, "Видалити", TextColor, () => Ask(n));
                }
                y += RowH + RowGap;
            }
            if (message.Length > 0) Say(Left, y + 6f, message, 20, Red);
            Button(Left, y + 50f, 300f, "← Головне меню", TextColor, Leave);
        }

        void BuildNew()
        {
            Say(Left, 90f, "Нова кар'єра", 46, TextColor, true);
            Input(nameField, "Назва", 210f, 620f);
            Input(seedField, "Сид світу (той самий сид — той самий світ)", 330f, 300f);
            Button(Left, 470f, 300f, "Почати", TextColor, Make);
            Button(Left, 536f, 300f, "← Назад", TextColor, () => Go(Page.Slots));
        }

        /// <summary>The paper map (<see cref="CareerMap"/>) and the buttons over it.</summary>
        void BuildMap()
        {
            map ??= new CareerMap(CareerSaves.Current);
            if (!map.Ready)
            {
                progress = Say(Left, 200f, map.Failed ? "Не вдалося намалювати мапу." : "Розгортається мапа.", 30, map.Failed ? Red : TextColor);
                if (map.Failed) Button(Left, 290f, 300f, "← Головне меню", TextColor, ToMenu);
                return;
            }
            map.Build(root, u);
            float y = Screen.height / u - 78f, mid = Screen.width / u * 0.5f;
            Button(28f, y, 170f, "Меню  (Esc)", TextColor, () => MapMenu(true), true).shown = () => !menuOpen;
            var go = Button(mid - 215f, y, 190f, "Пауза", TextColor, map.PauseOrGo, true);
            go.shown = () => !menuOpen;
            go.text = () => map.Paused ? "Плисти" : "Пауза";
            for (int i = 0; i < CareerMap.Speeds.Length; i++)
            {
                int which = i;
                var b = Button(mid - 10f + i * 78f, y, 70f, "×" + CareerMap.Speeds[i], TextColor, () => map.SetSpeed(which), true);
                b.lit = () => map.Speed == which;
                b.shown = () => !menuOpen;
            }
            Button(mid + 318f, y, 210f, "До корабля  (F)", TextColor, map.Follow, true).shown = () => !menuOpen && !map.Following;

            menuShade = Ui.Box(root, new Color(Dark.r, Dark.g, Dark.b, 0.6f));
            menuShade.Place(0f, 0f, Screen.width, Screen.height);
            menuShade.Show(menuOpen);
            float at = Screen.height / u * 0.5f - 150f;
            Item("Продовжити", TextColor, () => MapMenu(false));
            Item("Налаштування", TextColor, SettingsWindow.Open);
            Item("Вийти в головне меню", TextColor, ToMenu);
            Item("Вийти з гри", TextColor, MainMenu.Quit);   // it saves on quitting
            Item("Вийти в меню без збереження", Red, ToMenuUnsaved).shown = () => menuOpen && unsaved;

            Btn Item(string text, Color color, Action act)
            {
                var b = Button(mid - 190f, at, 380f, text, color, act, true);
                b.shown = () => menuOpen;
                at += 64f;
                return b;
            }
        }

        Rect Px(float x, float y, float w, float h) =>
            new Rect(Mathf.Round(x * u), Mathf.Round(y * u), Mathf.Round(w * u), Mathf.Round(h * u));

        Label Say(float x, float y, string text, int size, Color color, bool bold = false)
        {
            var l = Ui.Text(root, Mathf.RoundToInt(size * u), bold);
            l.enableRichText = false;   // a career's name is the player's own text
            l.Set(text, color);
            l.Place(Px(x, y, Wide, size * 1.5f));
            return l;
        }

        Btn Button(float x, float y, float w, string text, Color color, Action act, bool overMap = false)
        {
            var b = new Btn { r = Px(x, y, w, 52f), color = color, act = act, box = Ui.Box(root), back = overMap ? 0.82f : 0f };
            b.box.Place(b.r);
            b.label = Ui.Text(b.box, Mathf.RoundToInt(22f * u), false, TextAnchor.MiddleCenter);
            b.label.Set(text, color);
            b.label.Place(0f, 0f, b.r.width, b.r.height);
            buttons.Add(b);
            return b;
        }

        void Input(Field f, string title, float y, float w)
        {
            Say(Left, y, title, 19, Dim);
            f.r = Px(Left, y + 32f, w, 50f);
            f.box = Ui.Box(root, new Color(0f, 0f, 0f, 0.5f));
            f.box.Place(f.r);
            f.box.style.overflow = Overflow.Hidden;
            f.label = Ui.Text(f.box, Mathf.RoundToInt(24f * u), false, TextAnchor.MiddleLeft);
            f.label.enableRichText = false;
            f.label.Place(10f * u, 0f, f.r.width - 20f * u, f.r.height);
            Draw(f);
        }

        static string ShipName(CareerState c) => ShipCard.NameOf(c.ActiveShip.shipClass) ?? c.ActiveShip.shipClass;

        static string Saved(CareerState c) =>
            DateTime.TryParse(c.savedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)
                ? "збережено " + t.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "";
    }
}
