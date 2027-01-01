using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using SailingGame.Career;
using SailingGame.Core;
using SailingGame.MapGen;
using SailingGame.UI.Toolkit;
using SailingGame.World;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace SailingGame.UI
{
    /// <summary>
    /// The main menu's «Кар'єра» (MECHANICS.md M22.6), on UI Toolkit: the five save slots, a new career's name and seed,
    /// and the career itself, its paper map (<see cref="CareerMap"/>). Opened from the main menu, or over an island of the
    /// career (<see cref="CareerVoyage"/>, M22.9), so it lives through the scenes.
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
            Red = new Color(1f, 0.5f, 0.4f);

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

        /// <summary>The island's scene under the map: what is off meanwhile. Empty over the main menu's.</summary>
        readonly List<Behaviour> hidden = new List<Behaviour>();

        internal static void Spawn()
        {
            if (instance != null) return;
            var go = new GameObject("Career");
            DontDestroyOnLoad(go);
            go.AddComponent<CareerScreen>();
        }

        static int Scene => UnityEngine.SceneManagement.SceneManager.GetActiveScene().buildIndex;

        /// <summary>From an island back to the paper map (M22.9): it lies over the island's scene, which stands still.</summary>
        internal static void ShowMap(string say, bool saved)
        {
            var s = instance;
            if (s == null || s.open) return;
            s.open = true;
            s.madeSince = Time.unscaledTime;
            GameTime.Hold(s);
            s.HideScene();
            UnityEngine.Cursor.lockState = CursorLockMode.None;
            UnityEngine.Cursor.visible = !PadInput.UsingPad;
            s.TakeMap();
            s.map.Return(say);
            s.map.NotSaved = !saved;
            s.Go(Page.Map);
        }

        /// <summary>The paper map is up, with nothing over the way to it.</summary>
        internal static bool OnMap => instance != null && instance.open && instance.page == Page.Map && instance.map != null && instance.map.Ready && instance.resuming < 0f;

        /// <summary>F11: another ship for this career. Up close she goes to the map first: the scene has the old one.</summary>
        internal static void ChangeShip(string shipClass)
        {
            var career = CareerSaves.Current;
            if (instance == null || career == null) return;
            career.ActiveShip.shipClass = shipClass;
            if (!instance.open) CareerVoyage.ToMap("");
            CareerVoyage.Unload();
            if (instance.map == null) return;
            instance.map.ShipChanged();
            instance.map.Save();
            Debug.Log($"[Career] F11: the ship is {shipClass}");
        }

        void HideScene()
        {
            WeatherOverlay.Close();
            foreach (var b in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (b.enabled && (MainMenu.HiddenInMenu(b) || b is CameraControl.ShipCamera)) { b.enabled = false; hidden.Add(b); }
        }

        /// <summary>The scene under the map goes, or goes on: what was off comes back on.</summary>
        void Uncover()
        {
            foreach (var b in hidden) if (b != null) b.enabled = true;
            hidden.Clear();
            bare = false;
            GameTime.Release(this);
        }

        /// <summary>Since when the scene under the map is made ready to be shown, s; under 0: it is not.</summary>
        float resuming = -1f;
        const float ResumeAtMost = 3f;

        /// <summary>To the island by the ship: with her still over the terrain loaded, into the scene under the map (#326); or, from a save made at one, straight back there.</summary>
        void ToIsland()
        {
            SceneCover.Set(false);   // a scene is loaded or gone on with
            var career = CareerSaves.Current;
            var islands = IslandMap.Instance;
            if (islands == null || BattleSession.Loading) return;
            if (CareerVoyage.Resume())
            {
                map.Leave();
                resuming = Time.unscaledTime;
                return;
            }
            if (!career.atIsland)
            {
                career.Place = map.PlaceHere();
                map.Leave();
            }
            if (islands.NextFailed || !Equals(islands.PlaceNext, career.Place)) islands.StartPlace(career.world, career.Place);
            if (!BattleSession.StartVoyage(Scene, career, Failed)) return;
            Cover();

            void Failed()
            {
                career.atIsland = false;
                ShowMap("Не вдалося вийти в плавання", true);
            }
        }

        /// <summary>The island is seen instead of the map.</summary>
        void Cover()
        {
            open = false;
            WeatherOverlay.Close();
            slots = null;
            menuOpen = false;
            resuming = -1f;
            Listen(null);
            root.Show(false);
            Uncover();
        }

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

        static int boot;
        /// <summary>The game's first scene is being made for the quick start's career: no menu, no new battle window.</summary>
        internal static bool Booting => boot > 0;
        /// <summary>No main menu and no island under this screen, only the game's bare first scene: it is not to be seen.</summary>
        bool bare;

        /// <summary>Before the first scene: does the quick start (M11.9) go on with a career?</summary>
        internal static bool DecideBoot()
        {
            int slot = QuickStart.CareerLaunch;
            boot = slot <= CareerSaves.Slots ? slot : 0;
            return Booting;
        }

        /// <summary>The quick start: the career the game was closed from, with no main menu made under it.</summary>
        System.Collections.IEnumerator Start()
        {
            if (!Booting) yield break;
            int slot = boot;
            bare = true;
            GameTime.Hold(this);
            Open();
            if (open)
            {
                Debug.Log($"[QuickStart] the career of slot {slot}");
                Continue(slot);
            }
            yield return null;   // the scene's Starts have run
            boot = 0;
            if (!open && bare) Leave();   // no panel to show it on: the main menu
            else if (bare) HideScene();
        }

        void OnDestroy()
        {
            SceneCover.Set(false);
            StopWorld();
            Listen(null);
            CloseMap();
            root?.RemoveFromHierarchy();
            if (instance == this) instance = null;
        }

        void Leave()
        {
            SceneCover.Set(false);
            WeatherOverlay.Close();
            open = false;
            StopWorld();
            slots = null;   // five worlds
            CloseMap();
            Listen(null);
            root.Show(false);
            if (MainMenu.CanReturn) return;
            // over an island's scene, or the bare one of the quick start: the main menu is made anew
            int scene = Scene;
            BattleSession.ToMenu(scene);
            Uncover();
        }

        void CloseMap()
        {
            menuOpen = false;
            map?.Dispose();
            map = null;
            if (IslandMap.Instance != null) IslandMap.Instance.DropPlace();
        }

        /// <summary>The current career's map: the one painted already, kept while she is at an island, or a new one.</summary>
        void TakeMap()
        {
            if (map != null && map.Career != CareerSaves.Current) CloseMap();
            map ??= new CareerMap(CareerSaves.Current);
        }

        void Go(Page to, string say = "")
        {
            page = to;
            message = say;
            asked = 0;
            if (to != Page.New) Listen(null);
            if (to == Page.Slots) StopWorld();
            if (to != Page.Map) unsaved = false;
            Build();
        }

        // ------------------------------------------------------------------ the map's picture ahead of time

        /// <summary>The menu's first seconds are left to the menu.</summary>
        const float AheadAfter = 3f;
        Task<WorldData> lastWorld;   // of the last save, being read
        bool lastDone;
        float menuFor;
        Task<WorldData> aheadWorld;  // the new career's, made while its name is typed
        // the world being made (#362): it takes from seconds to a minute, so it may be hurried and stopped
        ParallelOptions makingCores;
        System.Threading.CancellationTokenSource makingStop;
        volatile int makingTry;
        int aheadSeed;
        bool aheadBegun;

        /// <summary>In the menus the map's picture is painted before it is asked for (<see cref="CareerChartMaker"/>); a battle stops that.</summary>
        void PaintAhead()
        {
            CareerChartMaker.Tidy();
            if (!open && !MainMenu.IsOpen)
            {
                if (CareerChartMaker.Stop()) lastDone = false;   // from the start the next time
                lastWorld = null;
                menuFor = 0f;
                return;
            }
            menuFor += Time.unscaledDeltaTime;
            if (page == Page.New && open)
            {
                if (aheadBegun || aheadWorld == null || aheadWorld.Status != TaskStatus.RanToCompletion) return;
                aheadBegun = true;
                CareerChartMaker.Ahead(aheadWorld.Result);
                return;
            }
            if (open && page != Page.Slots) return;
            if (lastWorld != null)
            {
                if (!lastWorld.IsCompleted) return;
                if (lastWorld.Status == TaskStatus.RanToCompletion && lastWorld.Result != null) CareerChartMaker.Ahead(lastWorld.Result);
                lastWorld = null;
            }
            else if (!lastDone && menuFor > AheadAfter)
            {
                lastDone = true;
                lastWorld = CareerChartMaker.LastWorld();
            }
        }

        // ------------------------------------------------------------------ every frame

        void Update()
        {
            PaintAhead();
            if (!open || resuming >= 0f) return;
            if (SettingsWindow.IsOpen && !MainMenu.IsOpen && PadInput.Cancel()) SettingsWindow.Close();   // else the main menu does
            if (page == Page.Making)
            {
                if (making.IsCompleted) Made();
                return;
            }
            if (SettingsWindow.IsOpen || settingsWere || !PadInput.Cancel()) return;
            if (WeatherOverlay.IsOpen) { WeatherOverlay.Close(); return; }
            if (page == Page.New) Go(Page.Slots);
            else if (page == Page.Map && map.Ready) MapMenu(!menuOpen);
            else if (page == Page.Map) ToMenu();
            else if (asked != 0) Ask(0);
            else Leave();
        }

        void LateUpdate()
        {
            Tick();
            // the scene is not drawn under the map (#331); on the way back it is, before it is seen
            bool covered = open && page == Page.Map && map != null && map.Ready && resuming < 0f;
            SceneCover.Set(covered);
            PerfTimer.SetState("career map", covered ? map.Nearness : "no");
        }

        void Tick()
        {
            if (!open) return;
            if (resuming >= 0f)
            {
                // a frame at least: the plants are gathered as the camera draws
                float waited = Time.unscaledTime - resuming;
                if (waited > 0f && (CareerVoyage.Settled || waited > ResumeAtMost)) Cover();
                return;
            }
            settingsWere = SettingsWindow.IsOpen;
            if (builtFor.x != Screen.width || builtFor.y != Screen.height) Build();
            if (page == Page.Map && (map.TakeReady() || (map.Failed && buttons.Count == 0))) Build();
            bool onMap = page == Page.Map && map.Ready;
            // over the menu's black curtain (the GUI's, drawn over this) while its world is still being made
            root.Fill(UiTheme.AdjustSurface(page == Page.Map ? Dark : UiTheme.Window,
                1f, onMap || bare ? 1f : Mathf.Max(0.72f, MainMenu.Curtain)));
            if (page == Page.Making || (page == Page.Map && !map.Ready && !map.Failed))
                progress.Set((page == Page.Making ? makingTry > 1 ? $"Створюється світ, спроба {makingTry}" : "Створюється світ" : "Розгортається мапа") + new string('.', 1 + (int)((Time.unscaledTime - madeSince) * 2f) % 3), TextColor);
            if (page == Page.New) { Draw(nameField); Draw(seedField); }

            var mouse = Mouse.current;
            Vector2 at = mouse != null ? mouse.position.ReadValue() : new Vector2(-1f, -1f);
            bool byMouse = mouse != null && !PadInput.UsingPad && !settingsWere && !WeatherOverlay.Blocks(at);
            at.y = Screen.height - at.y;
            bool down = byMouse && mouse.leftButton.wasPressedThisFrame, up = byMouse && mouse.leftButton.wasReleasedThisFrame;
            if (down && page == Page.New) typing = nameField.r.Contains(at) ? nameField : seedField.r.Contains(at) ? seedField : null;

            if (onMap)   // after the look at the buttons: a click on one is not for the map
            {
                bool over = false;
                foreach (var b in buttons) over |= b.Shown && b.r.Contains(at);
                map.Tick(at, byMouse && !over, !menuOpen);
                if (map.WantsIsland) { ToIsland(); if (!open || resuming >= 0f) return; }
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
            if (!open || resuming >= 0f) return;
            // after the act: the buttons it made anew get their look in this very frame, or they would blink
            for (int i = 0; i < buttons.Count; i++)
            {
                var b = buttons[i];
                b.box.Show(b.Shown);
                if (!b.Shown) continue;
                bool hot = i == focused || (byMouse && b.r.Contains(at));
                bool lit = b.lit != null && b.lit();
                b.box.Fill(UiTheme.ButtonFill(enabled: true, pressed: pressed == b, hovered: hot));
                b.box.Frame(UiTheme.BorderWidth, lit ? UiTheme.MenuSelectionEdge : Color.clear);
                b.label.Set(b.text != null ? b.text() : b.label.text, b.color);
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
            f.label.Set(hint ? f.empty : f.text + caret, hint ? UiTheme.Muted : UiTheme.Text);
            f.box.Fill(on ? UiTheme.InputFocus : UiTheme.Input);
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
            if (CareerSaves.Continue(slot))
            {
                QuickStart.CareerPlayed = slot;
                if (CareerSaves.Current.atIsland) ToIsland();
                if (open) Go(Page.Map);
                return;
            }
            QuickStart.CareerPlayed = 0;
            slots[slot - 1] = CareerSaves.Read(slot);
            Go(Page.Slots, "Не вдалося відкрити збереження.");
        }

        void NewCareer(int slot)
        {
            newSlot = slot;
            nameField.text = nameField.empty = "Кар'єра " + slot;
            seedField.text = "";
            lastDone = aheadBegun = false;   // the last save's picture, if stopped, after coming back
            int seed = aheadSeed = new System.Random().Next(1, 1000000000);
            aheadWorld = MakeWorld(seed, MapThreads.Half);   // nothing else is made meanwhile, and it is waited for
            Go(Page.New);
            Listen(Keyboard.current);
        }

        Task<WorldData> MakeWorld(int seed, int cores)
        {
            StopWorld();
            var stop = makingStop = new System.Threading.CancellationTokenSource();
            var options = makingCores = new ParallelOptions { MaxDegreeOfParallelism = cores, CancellationToken = stop.Token };
            makingTry = 0;
            return Task.Run(() =>
            {
                MapThreads.InBackground(options);
                return CareerWorld.Make(seed, n => { stop.Token.ThrowIfCancellationRequested(); makingTry = n; });
            }, stop.Token);
        }

        /// <summary>Nobody waits for the world being made any more.</summary>
        void StopWorld()
        {
            makingStop?.Cancel();
            makingStop = null;
            aheadWorld = null;
        }

        void Make()
        {
            int seed = int.TryParse(seedField.text, NumberStyles.None, CultureInfo.InvariantCulture, out int typed)
                ? typed : aheadSeed;
            madeSince = Time.unscaledTime;
            if (seed == aheadSeed && aheadWorld != null) { making = aheadWorld; makingCores.MaxDegreeOfParallelism = MapThreads.Half; }
            else making = MakeWorld(seed, MapThreads.Half);
            aheadWorld = null;
            Go(Page.Making);
        }

        void Made()
        {
            var done = making;
            making = null;
            if (done.Status != TaskStatus.RanToCompletion)
            {
                if (done.Exception != null) Debug.LogException(done.Exception);
                Go(Page.Slots, "Не вдалося створити світ. Спробуй інший сид.");
                return;
            }
            var world = done.Result;
            Debug.Log($"[Career] world of seed {world.seed} made in {world.generationSeconds:F1} s: {world.islands.Count} islands, {world.ports.Count} ports");
            string name = nameField.text.Trim();
            bool begun = CareerSaves.Begin(newSlot, CareerState.New(name.Length > 0 ? name : nameField.empty, world));
            if (begun)
            {
                QuickStart.CareerPlayed = newSlot;
                Go(Page.Map);
            }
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
            if (CareerSaves.Close()) { QuickStart.CareerPlayed = 0; Leave(); return; }
            unsaved = true;
            if (map != null) map.NotSaved = true;
            Build();
        }

        void ToMenuUnsaved()
        {
            CareerSaves.Drop();
            QuickStart.CareerPlayed = 0;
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
            Say(Left, 90f, "Кар'єра", 46, UiTheme.Text, true);
            float y = 190f;
            foreach (var s in slots)
            {
                var box = UiKit.Panel();
                box.style.position = Position.Absolute;
                root.Add(box);
                box.Place(Px(Left, y, Wide, RowH));
                float x = Left + 24f;
                int n = s.number;
                bool good = s.status == SlotStatus.Good;
                string head = good ? s.career.name : s.status == SlotStatus.Empty ? "Порожній слот"
                    : s.status == SlotStatus.Newer ? "Збережено новішою версією гри" : "Збереження пошкоджене";
                Say(x, y + 14f, $"{n}.  {head}", 28, good ? UiTheme.Text : s.status == SlotStatus.Empty ? UiTheme.Muted : UiTheme.Danger, good);
                if (good) Say(x, y + 60f, $"День {s.career.Day}  ·  {ShipName(s.career)}  ·  {Saved(s.career)}", 19, UiTheme.Muted);

                float right = Left + Wide - 24f - 200f, mid = right - 214f, by = y + (RowH - 52f) / 2f;
                if (s.status == SlotStatus.Empty) Button(right, by, 200f, "Почати", UiTheme.Text, () => NewCareer(n));
                else if (asked == n)
                {
                    // «Скасувати» under the mouse and the pad's focus that pressed «Видалити»: a second press deletes nothing
                    void Yes() => Button(mid, by, 200f, "Так, видалити", UiTheme.Danger, () => Delete(n));
                    void No() => Button(right, by, 200f, "Скасувати", UiTheme.Text, () => Ask(0));
                    if (good) { Yes(); No(); } else { No(); Yes(); }
                }
                else
                {
                    if (good) Button(mid, by, 200f, "Продовжити", UiTheme.Text, () => Continue(n));
                    Button(right, by, 200f, "Видалити", UiTheme.Text, () => Ask(n));
                }
                y += RowH + RowGap;
            }
            if (message.Length > 0) Say(Left, y + 6f, message, 20, UiTheme.Danger);
            Button(Left, y + 50f, 300f, "← Головне меню", UiTheme.Text, Leave);
        }

        void BuildNew()
        {
            Say(Left, 90f, "Нова кар'єра", 46, UiTheme.Text, true);
            Input(nameField, "Назва", 210f, 620f);
            Input(seedField, "Сид світу (той самий сид — той самий світ)", 330f, 300f);
            Button(Left, 470f, 300f, "Почати", UiTheme.Text, Make);
            Button(Left, 536f, 300f, "← Назад", UiTheme.Text, () => Go(Page.Slots));
        }

        /// <summary>The paper map (<see cref="CareerMap"/>) and the buttons over it.</summary>
        void BuildMap()
        {
            TakeMap();
            if (!map.Ready)
            {
                progress = Say(Left, 200f, map.Failed ? "Не вдалося намалювати мапу." : "Розгортається мапа.", 30, map.Failed ? Red : TextColor);
                if (map.Failed) Button(Left, 290f, 300f, "← Головне меню", TextColor, ToMenu);
                return;
            }
            map.Build(root, u);
            float y = Screen.height / u - 78f, mid = Screen.width / u * 0.5f;
            Button(28f, y, 170f, "Меню  (Esc)", UiTheme.Text, () => MapMenu(true)).shown = () => !menuOpen;
            var go = Button(mid - 215f, y, 190f, "Пауза", UiTheme.Text, map.PauseOrGo);
            go.shown = () => !menuOpen;
            go.text = () => map.Paused ? "Плисти" : "Пауза";
            for (int i = 0; i < CareerMap.Speeds.Length; i++)
            {
                int which = i;
                var b = Button(mid - 10f + i * 78f, y, 70f, "×" + CareerMap.Speeds[i], UiTheme.Text, () => map.SetSpeed(which));
                b.lit = () => map.Speed == which;
                b.shown = () => !menuOpen;
            }
            var near = Button(mid - 240f, y - 70f, 480f, "", UiTheme.Text, ToIsland);
            near.shown = () => !menuOpen;
            near.text = () => $"{(map.Near < 0 ? "Вийти в плавання" : "Підійти: " + map.NearName)}  ({(PadInput.UsingPad ? "R2" : "N")})";
            Button(mid + 318f, y, 210f, "До корабля  (F)", UiTheme.Text, map.Follow).shown = () => !menuOpen && !map.Following;

            menuShade = Ui.Box(root, UiTheme.ModalShade);
            menuShade.Place(0f, 0f, Screen.width, Screen.height);
            menuShade.Show(menuOpen);
            float at = Screen.height / u * 0.5f - 150f;
            Item("Продовжити", UiTheme.Text, () => MapMenu(false));
            Item("Налаштування", UiTheme.Text, SettingsWindow.Open);
            Item("Вийти в головне меню", UiTheme.Text, ToMenu);
            Item("Вийти з гри", UiTheme.Text, MainMenu.Quit);   // it saves on quitting
            Item("Вийти в меню без збереження", UiTheme.Danger, ToMenuUnsaved).shown = () => menuOpen && unsaved;

            Btn Item(string text, Color color, Action act)
            {
                var b = Button(mid - 190f, at, 380f, text, color, act);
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
            if (page != Page.Map) l.style.unityFontDefinition = UiTheme.Font;
            l.enableRichText = false;   // a career's name is the player's own text
            l.Set(text, color);
            l.Place(Px(x, y, Wide, size * 1.5f));
            return l;
        }

        Btn Button(float x, float y, float w, string text, Color color, Action act)
        {
            var b = new Btn { r = Px(x, y, w, 52f), color = color, act = act, box = Ui.Box(root) };
            b.box.Place(b.r);
            b.label = Ui.Text(b.box, Mathf.RoundToInt(22f * u), false, TextAnchor.MiddleCenter);
            b.label.style.unityFontDefinition = UiTheme.Font;
            b.label.Set(text, color);
            b.label.Place(0f, 0f, b.r.width, b.r.height);
            buttons.Add(b);
            return b;
        }

        void Input(Field f, string title, float y, float w)
        {
            Say(Left, y, title, 19, UiTheme.Muted);
            f.r = Px(Left, y + 32f, w, 50f);
            f.box = Ui.Box(root, UiTheme.Input);
            f.box.Place(f.r);
            f.box.style.overflow = Overflow.Hidden;
            f.label = Ui.Text(f.box, Mathf.RoundToInt(24f * u), false, TextAnchor.MiddleLeft);
            f.label.style.unityFontDefinition = UiTheme.Font;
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
