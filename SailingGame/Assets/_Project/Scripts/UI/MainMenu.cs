using System.Collections;
using System.Collections.Generic;
using SailingGame.AI;
using SailingGame.CameraControl;
using SailingGame.Combat;
using SailingGame.Ship;
using SailingGame.Weather;
using SailingGame.World;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.UI
{
    /// <summary>
    /// The main menu the game starts in (MECHANICS.md M11.8): on the left «В бій» (the new battle window), «Кар'єра» (<see cref="CareerScreen"/>), «Налаштування»
    /// and, at the bottom, «Вихід»; the rest of the screen is the sea. Behind it a small map of its own (a quarter of a
    /// battle map's area), a random biome and weather, and one random ship of the game sailing by herself
    /// (<see cref="ShowcaseHelm"/>) under a camera that changes its shots (<see cref="ShowcaseCamera"/>). No HUD, no
    /// minimap, no battle log, no control of the ship. Esc in the new battle window before the first battle comes back
    /// here; the first battle ends the menu for good.
    /// At the bottom right a tile for every ship of the game, the one on the menu's sea marked: a click puts another in
    /// her place (behind a short dark veil) and makes her «Твій корабель» of the new battle window. At the top right a
    /// tab (three lines): a click slides the ship's card out — her name, year, tonnage, speed, turn, guns and crew
    /// (<see cref="ShipCard"/>) — another click slides it back.
    /// -captureMenu: the menu shot by itself (closed, the card out, every ship in turn) into Screenshots/menu, then quit.
    /// The arena and the capture runs (-arena…, -capture…) skip it: nothing of it is made, the window opens as before.
    /// </summary>
    public class MainMenu : MonoBehaviour
    {
        /// <summary>The game starts in the main menu (not the arena, not a capture run). Decided before the scene loads.</summary>
        public static bool Wanted { get; private set; }
        /// <summary>The menu's buttons are up.</summary>
        public static bool IsOpen { get; private set; }
        /// <summary>The menu's black curtain is fully drawn (its world is still being made): FxWarmup draws behind it.</summary>
        public static bool Covered => instance != null && instance.curtain >= 0.999f;

        /// <summary>How black the menu's curtain is, 0…1.</summary>
        internal static float Curtain => instance != null ? instance.curtain : 0f;

        /// <summary>The menu's map: this share of a battle map's side (0.5 = a quarter of its area; the user: 20–30%).</summary>
        const float MapSide = 0.5f;
        const float CurtainFade = 1.6f, ShowMinSeconds = 1f, ShowMaxSeconds = 12f, MapMaxSeconds = 90f;

        static MainMenu instance;

        ShipSelectWindow window;
        ShipTeam ship;
        ShipCamera shipCamera;
        ShowcaseCamera director;
        ShowcaseHelm autoHelm;
        ShipDamage shipStatus;   // her status HUD, switched off in the menu (null: it was off anyway)
        readonly List<Behaviour> hidden = new List<Behaviour>();
        float curtain = 1f, nextHide;
        bool live, ended;
        string loadingText = "Завантаження…";

        GUIStyle big, item, faint;
        Texture2D shade;

        // the ships' tiles and the card
        const float VeilIn = 0.3f, VeilHold = 0.45f, VeilOut = 0.6f, CardSlide = 0.35f;
        // (the user 2026-12-16: the tiles and the card's text smaller — 92 → 68 px, the card × 0.8)
        const float CardW = 336f, CardScale = 0.8f, TileSize = 68f, TileGap = 8f, Edge = 44f;
        static readonly Color Dark = new Color(0.01f, 0.015f, 0.025f);
        ShipCard[] cards;
        /// <summary>The ship on the menu's sea (her number in the new battle window's list).</summary>
        int shown = -1;
        bool swapping, cardOpen;
        float veil, cardT;
        float maxTons, maxKnots, maxTurn, maxGuns, maxCrew;
        GUIStyle tileName, tileText, cardNation, cardName, cardYear, cardLabel, cardValue, cardNote;
        static bool Shots => System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureMenu") >= 0;
        static readonly Color Text = new Color(0.95f, 0.91f, 0.8f), Gold = new Color(1f, 0.8f, 0.36f);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Decide()
        {
            Wanted = IsOpen = false;
            instance = null;
            IslandMap.HoldFirstMap = false;
            if (Application.isBatchMode) return;
            // the saved battle's map at once, no menu (M11.9) — also a capture run's -slot: no random map made for nothing
            if (QuickStart.Active) { IslandMap.HoldFirstMap = true; return; }
            // the career the game was closed from: the menu is made when it is left for it (#334)
            if (CareerScreen.DecideBoot()) { IslandMap.HoldFirstMap = true; return; }
            bool shots = Shots;   // -captureMenu: the menu itself is what is shot
            foreach (var a in System.Environment.GetCommandLineArgs())
                if (a.StartsWith("-arena") || (a.StartsWith("-capture") && !shots)) return;
            Wanted = IsOpen = true;
            IslandMap.HoldFirstMap = true;   // the menu's small map first, the battle's after it
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        internal static void Create()
        {
            if (CareerScreen.Booting) CareerScreen.Spawn();
            if (!Wanted || instance != null) return;
            var go = new GameObject("Main Menu");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<MainMenu>();
            CareerScreen.Spawn();
        }

        /// <summary>The main menu once more, after the career's islands: called before the scene is loaded, <see cref="Create"/> after.</summary>
        internal static void WantAgain() => Wanted = IsOpen = true;

        /// <summary>The new battle window's Esc / «Головне меню» before the first battle: back to the menu.</summary>
        public static bool CanReturn => instance != null && !instance.ended;

        public static void Return()
        {
            if (!CanReturn) return;
            IsOpen = true;
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
        }

        void Start()
        {
            BattleManager.Began += OnBattle;
            StartCoroutine(Setup());
        }

        void OnDestroy()
        {
            BattleManager.Began -= OnBattle;
            if (instance == this) instance = null;
        }

        IEnumerator Setup()
        {
            while (WorldSceneLoader.Pending) yield return null;
            yield return null;   // the window's Start has run (it stays closed: Wanted)
            window = FindFirstObjectByType<ShipSelectWindow>();
            var islands = IslandMap.Instance;
            if (window == null || window.ships.Length == 0)
            {
                Debug.LogWarning("[Menu] no ship choice window with ships in the scene: no main menu");
                Abandon();
                yield break;
            }
            Hide();

            // the biome, then the map for it (ice in the north, M21.1) and the weather
            var db = WeatherSystem.Instance != null ? WeatherSystem.Instance.database : null;
            WeatherBiome biome = null;
            if (db != null)
            {
                var all = System.Array.FindAll(db.biomes, b => b != null && !b.openSea);   // the menu shows land (M21.1.1)
                if (all.Length > 0) biome = all[Random.Range(0, all.Length)];
            }
            bool ice = biome != null && biome.name == "Northern";
            if (islands != null) islands.StartShowcase(ice, MapSide);
            if (!ShowShip()) { Abandon(); yield break; }
            RollWeather(db, biome);

            // the map (made on the worker), then a moment for the plants and the first frames, under the curtain
            float since = Time.realtimeSinceStartup;
            while (islands != null && !islands.ShowcaseReady && Time.realtimeSinceStartup - since < MapMaxSeconds) yield return null;
            if (islands != null && islands.ShowcaseReady) islands.PlaceShowcase(ship.transform.position);
            float placed = Time.realtimeSinceStartup;
            int frames = 0;
            var flora = islands != null ? islands.GetComponent<IslandFlora>() : null;
            while (Time.realtimeSinceStartup - placed < ShowMaxSeconds)
            {
                yield return null;
                frames++;
                if (Time.realtimeSinceStartup - placed >= ShowMinSeconds && frames >= 30 && (flora == null || flora.Ready) && Time.unscaledDeltaTime < 0.05f) break;
            }
            Debug.Log($"[Menu] world ready in {Time.realtimeSinceStartup - since:F1} s");
            live = true;
            if (islands != null && Core.GameSettings.PrepareNextMap) islands.EnsureNext();   // the first battle's map, while the menu shows (issue 108)
            if (Shots) StartCoroutine(TakeShots());
        }

        /// <summary>No menu after all: the new battle window, as the game started before the menu.</summary>
        void Abandon()
        {
            Wanted = IsOpen = false;
            ended = true;
            Restore();
            if (IslandMap.Instance != null) IslandMap.Instance.EnsureNext();
            if (window != null) window.OpenChoice();
            Destroy(gameObject);
        }

        /// <summary>One random ship of the game on the menu's sea, sailing by herself under the menu's camera.</summary>
        bool ShowShip()
        {
            var ships = window.ships;
            var can = new List<int>();
            for (int i = 0; i < ships.Length; i++) if (ships[i] != null && ships[i].player != null) can.Add(i);
            if (can.Count == 0) return false;
            int k = can[Random.Range(0, can.Count)];
            for (int i = 0; i < ships.Length; i++)
            {
                if (ships[i] == null) continue;
                if (ships[i].player != null) ships[i].player.gameObject.SetActive(i == k);
                // nobody else on the menu's sea: the bots' copies and the target dummy (the battle sets them again)
                if (ships[i].enemy1 != null) ships[i].enemy1.gameObject.SetActive(false);
                if (ships[i].enemy2 != null) ships[i].enemy2.gameObject.SetActive(false);
                if (ships[i].ally != null) ships[i].ally.gameObject.SetActive(false);
            }
            if (window.battle != null && window.battle.dummy != null) window.battle.dummy.SetActive(false);
            cards = new ShipCard[ships.Length];
            for (int i = 0; i < ships.Length; i++)
            {
                if (ships[i] == null || ships[i].player == null) continue;
                var c = cards[i] = ShipCard.Of(ships[i]);
                maxTons = Mathf.Max(maxTons, c.tons); maxKnots = Mathf.Max(maxKnots, c.knots); maxTurn = Mathf.Max(maxTurn, c.turn);
                maxGuns = Mathf.Max(maxGuns, c.guns); maxCrew = Mathf.Max(maxCrew, c.crew);
            }
            Vector3 bow = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f) * Vector3.forward;
            Put(k, ships[k].player.transform.position, bow, Vector3.zero);
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
            return true;
        }

        /// <summary>This ship onto the menu's sea, here, her bow this way, sailing by herself under the menu's camera.</summary>
        void Put(int k, Vector3 p, Vector3 bow, Vector3 velocity)
        {
            shown = k;
            ship = window.ships[k].player;
            ship.gameObject.SetActive(true);
            shipStatus = ship.GetComponent<ShipDamage>();
            if (shipStatus != null && shipStatus.showStatus) shipStatus.showStatus = false;   // her bars and «YOUR SHIP»
            else shipStatus = null;
            var hull = ship.GetComponent<ShipHull>();
            if (hull != null) p.y = -hull.waterlineY;
            ship.transform.SetPositionAndRotation(p, Quaternion.LookRotation(bow * (hull != null ? hull.bowSign : 1f), Vector3.up));
            var body = ship.GetComponent<Rigidbody>();
            if (body != null && !body.isKinematic) { body.linearVelocity = velocity; body.angularVelocity = Vector3.zero; }

            autoHelm = ship.gameObject.AddComponent<ShowcaseHelm>();
            Hide();   // her keys, her aiming and her crew's buttons (made as she wakes)

            shipCamera = window.shipCamera;
            if (shipCamera != null)
            {
                shipCamera.target = ship.transform;
                director = new ShowcaseCamera(ship.transform);
                shipCamera.Director = director.Tick;
            }
            Debug.Log($"[Menu] ship: {window.ships[k].title}");
        }

        /// <summary>
        /// A tile's click: another ship in the place of the one on the menu's sea — where she was, on her heading and
        /// with her way — behind a short dark veil (the swap and the camera's new shot are not seen). She is «Твій
        /// корабель» of the new battle window from now on.
        /// </summary>
        IEnumerator Swap(int k)
        {
            swapping = true;
            while (veil < 1f) { veil = Mathf.Min(1f, veil + Mathf.Min(Time.unscaledDeltaTime, 0.05f) / VeilIn); yield return null; }
            var old = ship;
            Vector3 p = old.transform.position;
            var oldHull = old.GetComponent<ShipHull>();
            Vector3 bow = old.transform.forward * (oldHull != null ? oldHull.bowSign : 1f);
            bow.y = 0f;
            bow = bow.sqrMagnitude > 1e-4f ? bow.normalized : Vector3.forward;
            var oldBody = old.GetComponent<Rigidbody>();
            Vector3 way = oldBody != null && !oldBody.isKinematic ? oldBody.linearVelocity : Vector3.zero;
            way.y = 0f;
            // the old one back as the battle expects her
            if (autoHelm != null) Destroy(autoHelm);
            if (shipStatus != null) shipStatus.showStatus = true;
            var oldDamage = old.GetComponent<ShipDamage>();
            if (oldDamage != null) oldDamage.Repair(false);
            old.gameObject.SetActive(false);
            Put(k, p, bow, way);
            window.playerIndex = k;

            float until = Time.realtimeSinceStartup + VeilHold;
            for (int frames = 0; frames < 5 || Time.realtimeSinceStartup < until; frames++)
            {
                yield return null;
                // her canvas already set as her helm ordered it: she is not seen making sail from bare poles
                if (frames == 2 && ship != null && ship.TryGetComponent(out ShipSails sails)) sails.SetNow(sails.Tier);
            }
            while (veil > 0f) { veil = Mathf.Max(0f, veil - Mathf.Min(Time.unscaledDeltaTime, 0.05f) / VeilOut); yield return null; }
            swapping = false;
        }

        /// <summary>-captureMenu: the menu as it opens, the card out, every other ship in turn, the card in; then quit.</summary>
        IEnumerator TakeShots()
        {
            string dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Screenshots", "menu"));
            System.IO.Directory.CreateDirectory(dir);
            IEnumerator Shot(string name, float after)
            {
                float until = Time.realtimeSinceStartup + after;
                while (Time.realtimeSinceStartup < until || swapping) yield return null;
                ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(dir, name + ".png"));
                yield return null;
                yield return null;
            }
            while (curtain > 0f) yield return null;
            yield return Shot("1_menu", 3f);
            cardOpen = true;
            yield return Shot("2_card_half", CardSlide * 0.5f);
            yield return Shot("3_card", 6f);
            int n = 4;
            for (int i = 0; i < cards.Length; i++)
            {
                if (cards[i] == null || i == shown) continue;
                StartCoroutine(Swap(i));
                yield return Shot($"{n++}_ship_{i}_veil", VeilIn * 0.6f);
                yield return Shot($"{n++}_ship_{i}", 7f);
            }
            cardOpen = false;
            yield return Shot($"{n}_card_in", 6f);
            Debug.Log("[Menu] shots → " + dir);
            Application.Quit();
        }

        /// <summary>A random battle's weather in this biome, and precipitation that goes with it (by the battle dice's chances).</summary>
        static void RollWeather(WeatherDatabase db, WeatherBiome biome)
        {
            var ws = WeatherSystem.Instance;
            if (ws == null || db == null) return;
            var keep = db.chosenBiome;
            db.chosenBiome = biome;   // only for this roll: the new battle window keeps its own choice
            ws.BeginRandomBattle();
            db.chosenBiome = keep;
            var sel = ws.Selection;
            Precipitation fall = Precipitation.None;
            float total = 0f;
            var all = (Precipitation[])System.Enum.GetValues(typeof(Precipitation));
            foreach (var p in all) if (Fits(p, sel)) total += WeatherDice.Weight(p, sel.state);
            float pick = Random.value * total;
            foreach (var p in all)
            {
                if (!Fits(p, sel)) continue;
                pick -= WeatherDice.Weight(p, sel.state);
                if (pick <= 0f) { fall = p; break; }
            }
            if (RainEffect.Instance != null) { RainEffect.Instance.mode = PrecipitationRules.Rain(fall, sel.biome); RainEffect.Instance.force = 1f; }
            if (FogEffect.Instance != null) { FogEffect.Instance.level = PrecipitationRules.Fog(fall); FogEffect.Instance.force = 1f; }
            Debug.Log($"[Menu] weather: {sel} (seed {ws.Seed}), precipitation {fall}");
        }

        static bool Fits(Precipitation p, WeatherSelection sel) =>
            PrecipitationRules.Allows(p, sel.time, sel.biome) && PrecipitationRules.Allows(p, sel.state) && PrecipitationRules.Allows(p, sel.cloudiness);

        /// <summary>The first battle begins: the ship, the camera, the HUD and the keys go back to the game; the menu is over.</summary>
        internal static void LeaveForBattle()
        {
            if (instance != null) instance.CloseForBattle();
        }

        void OnBattle(BattleManager.BattleMode mode) => CloseForBattle();

        void CloseForBattle()
        {
            if (ended) return;
            ended = true;
            IsOpen = false;
            Wanted = false;
            if (shipCamera != null) shipCamera.Director = null;
            if (autoHelm != null) Destroy(autoHelm);
            // (her sails and shot go back to the battle's start in BattleManager.Begin, as for every new battle: #75)
            if (ship != null && ship.gameObject.activeInHierarchy)
            {
                var damage = ship.GetComponent<ShipDamage>();
                if (damage != null) damage.Repair(false);   // a scrape on a shoal in the menu is not taken into the battle
            }
            if (shipStatus != null) shipStatus.showStatus = true;
            Restore();
            Destroy(gameObject);
        }

        // ------------------------------------------------------------------ the battle's HUD off meanwhile

        /// <summary>Switches off the battle's windows and HUD, the player's keys and aim, the battle's own hints.</summary>
        void Hide()
        {
            nextHide = Time.unscaledTime + 1f;
            foreach (var b in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (b == null || !b.enabled || !HiddenInMenu(b)) continue;
                b.enabled = false;
                hidden.Add(b);
            }
        }

        internal static bool HiddenInMenu(MonoBehaviour b)
        {
            if (b is MainMenu || b is CareerScreen || b is ShipSelectWindow || b is SettingsWindow || b is CaptainBuilderWindow || b is ReplayPlayer || b is WeatherOverlay) return false;
            return b.GetType().Namespace == "SailingGame.UI" || b is PlayerShipInput || b is ShipAiming || b is BattleManager;
        }

        void Restore()
        {
            foreach (var b in hidden) if (b != null) b.enabled = true;
            hidden.Clear();
        }

        // ------------------------------------------------------------------ input and drawing

        void Update()
        {
            if (ended) return;
            if (!ShipSelectWindow.IsOpen && Time.unscaledTime >= nextHide) Hide();   // anything made since (the window keeps them hidden too)
            if (IsOpen && SettingsWindow.IsOpen && Core.PadInput.Cancel()) SettingsWindow.Close();   // Esc, the pad's ○ / Options
            if (live) curtain = Mathf.Max(0f, curtain - Time.unscaledDeltaTime / CurtainFade);
            cardT = Mathf.MoveTowards(cardT, cardOpen ? 1f : 0f, Mathf.Min(Time.unscaledDeltaTime, 0.05f) / CardSlide);
        }

        void Styles()
        {
            float u = Screen.height / 1080f;
            if (big != null && Mathf.Approximately(big.fontSize, Mathf.Round(46f * u))) return;
            big = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(46f * u), fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
            big.normal.textColor = Text;
            big.hover.textColor = Gold;
            big.active.textColor = Gold;
            item = new GUIStyle(big) { fontSize = Mathf.RoundToInt(30f * u), fontStyle = FontStyle.Normal };
            var clear = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            clear.SetPixel(0, 0, new Color(0f, 0f, 0f, 0f));
            clear.Apply();
            foreach (var st in new[] { big, item })
                st.normal.background = st.hover.background = st.active.background = st.focused.background = clear;   // (hover colours a label only with a background)
            faint = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(18f * u), alignment = TextAnchor.LowerRight };
            faint.normal.textColor = new Color(1f, 1f, 1f, 0.55f);
            var dim = new Color(1f, 1f, 1f, 0.6f);
            tileName = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(15f * u), alignment = TextAnchor.MiddleRight };
            tileName.normal.textColor = Text;
            tileText = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(11f * u), alignment = TextAnchor.MiddleCenter, wordWrap = true };
            tileText.normal.textColor = Text;
            cardNation = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(11.5f * u), alignment = TextAnchor.MiddleLeft };
            cardNation.normal.textColor = dim;
            cardName = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(25f * u), fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperLeft, wordWrap = true };
            cardName.normal.textColor = Text;
            cardYear = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(16f * u), alignment = TextAnchor.MiddleLeft };
            cardYear.normal.textColor = Gold;
            cardLabel = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(14f * u), alignment = TextAnchor.MiddleLeft };
            cardLabel.normal.textColor = dim;
            cardValue = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(16f * u), fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight };
            cardValue.normal.textColor = Text;
            cardNote = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(12.5f * u), alignment = TextAnchor.UpperLeft, wordWrap = true };
            cardNote.normal.textColor = dim;
            if (shade == null)
            {
                // dark on the left (0.9 over the buttons' half), clear by the panel's right side
                shade = new Texture2D(256, 1, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                for (int x = 0; x < 256; x++)
                {
                    float t = Mathf.InverseLerp(0.4f, 1f, x / 255f);
                    shade.SetPixel(x, 0, new Color(0.01f, 0.015f, 0.025f, 0.9f * (1f - Mathf.SmoothStep(0f, 1f, t))));
                }
                shade.Apply();
            }
        }

        void OnGUI()
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.MainMenu");   // #250: IMGUI is drawn inside the render pipeline
            if (ended) return;
            GUI.depth = -60;   // over the HUD; the new battle window and the settings draw over it
            Styles();
            float u = Screen.height / 1080f, w = Screen.width, h = Screen.height;
            if (curtain > 0f && !CareerScreen.IsOpen)   // the GUI is drawn over the career's screen, which has the curtain in its own back
            {
                var c = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, curtain);
                GUI.DrawTexture(new Rect(0, 0, w, h), Texture2D.whiteTexture);
                GUI.color = new Color(1f, 1f, 1f, curtain);
                if (!live) GUI.Label(new Rect(0, 0, w - 48f * u, h - 40f * u), loadingText, faint);
                GUI.color = c;
            }
            if (veil > 0f)   // a ship is being put in another's place
            {
                var c = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, Mathf.SmoothStep(0f, 1f, veil));
                GUI.DrawTexture(new Rect(0, 0, w, h), Texture2D.whiteTexture);
                GUI.color = c;
            }
            float panel = Mathf.Max(520f * u, w * 0.34f);
            bool menu = IsOpen && !CareerScreen.IsOpen && !ShipSelectWindow.IsOpen && !SettingsWindow.IsOpen && !ReplayPlayer.ListOpen;
            float slide = Mathf.SmoothStep(0f, 1f, cardT);
            if (director != null)
            {
                director.LeftCover = Mathf.Clamp01(panel / Mathf.Max(w, 1f));   // she stays out from under it
                director.RightCover = menu ? Mathf.Clamp01(slide * CardW * u / Mathf.Max(w, 1f)) : 0f;   // nor under her card
            }
            if (!menu) return;

            GUI.DrawTexture(new Rect(0, 0, panel, h), shade, ScaleMode.StretchToFill, true);
            float x = 72f * u, bw = panel - x;
            PadNav.Layer(PadNav.MainMenuLayer);   // the pad's focus (#155)
            if (PadNav.Button(new Rect(x, h * 0.2f, bw, 70f * u), "В бій", big)) Fight();
            if (PadNav.Button(new Rect(x, h * 0.2f + 84f * u, bw, 50f * u), "Кар'єра", item)) CareerScreen.Open();
            if (PadNav.Button(new Rect(x, h * 0.2f + 142f * u, bw, 50f * u), "Налаштування", item)) SettingsWindow.Open();
            if (PadNav.Button(new Rect(x, h * 0.2f + 200f * u, bw, 50f * u), "Повтори боїв", item)) ReplayPlayer.OpenList();
            if (PadNav.Button(new Rect(x, h - 120f * u, bw, 50f * u), "Вихід", item)) Quit();
            if (cards == null || shown < 0) return;
            Card(u, w, slide);
            Tiles(u, w, h);
        }

        // ------------------------------------------------------------------ the ships' tiles and the card

        static void Fill(Rect r, Color c)
        {
            var back = GUI.color; GUI.color = c;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = back;
        }

        static void Frame(Rect r, Color c, float t)
        {
            Fill(new Rect(r.x, r.y, r.width, t), c);
            Fill(new Rect(r.x, r.yMax - t, r.width, t), c);
            Fill(new Rect(r.x, r.y + t, t, r.height - 2f * t), c);
            Fill(new Rect(r.xMax - t, r.y + t, t, r.height - 2f * t), c);
        }

        /// <summary>A control with no look of its own (drawn by hand around it): clicked, and under the mouse or the pad's focus.</summary>
        static bool Hot(Rect r, out bool hot)
        {
            bool click = PadNav.Button(r, GUIContent.none, GUIStyle.none);
            hot = PadNav.LastFocused || r.Contains(Event.current.mousePosition);
            return click;
        }

        /// <summary>A square tile for every ship, at the bottom right; the one on the menu's sea in a gold frame.</summary>
        void Tiles(float u, float w, float h)
        {
            int n = 0;
            foreach (var c in cards) if (c != null) n++;
            // whole pixels: a frame on a half pixel is drawn as a second, faint line beside it
            float tile = Mathf.Round(TileSize * u), gap = Mathf.Round(TileGap * u);
            float x = Mathf.Round(w - Edge * u - (n * tile + (n - 1) * gap)), y = Mathf.Round(h - Edge * u - tile);
            int named = shown;
            for (int i = 0; i < cards.Length; i++)
            {
                if (cards[i] == null) continue;
                var r = new Rect(x, y, tile, tile);
                x += tile + gap;
                bool click = Hot(r, out bool hot);
                bool on = i == shown;
                Fill(r, new Color(Dark.r, Dark.g, Dark.b, hot ? 0.9f : on ? 0.82f : 0.7f));
                float inset = Mathf.Round(4f * u);
                var inner = new Rect(r.x + inset, r.y + inset, r.width - 2f * inset, r.height - 2f * inset);
                if (cards[i].icon != null)
                {
                    var back = GUI.color;
                    GUI.color = new Color(1f, 1f, 1f, on || hot ? 1f : 0.7f);
                    GUI.DrawTexture(inner, cards[i].icon, ScaleMode.ScaleToFit, true);
                    GUI.color = back;
                }
                else GUI.Label(inner, cards[i].name, tileText);
                if (on) Frame(r, Gold, Mathf.Max(2f, Mathf.Round(2f * u)));
                else Frame(r, new Color(1f, 1f, 1f, hot ? 0.5f : 0.14f), 1f);
                if (hot) named = i;
                if (click && !on && !swapping) StartCoroutine(Swap(i));
            }
            // the name of the one under the mouse, or of the one on the sea
            string year = string.IsNullOrEmpty(cards[named].year) ? "" : "  ·  " + cards[named].year;
            var at = new Rect(w - Edge * u - 700f * u, y - 30f * u, 700f * u, 24f * u);
            float off = Mathf.Max(1f, 1.5f * u);
            tileName.normal.textColor = new Color(0f, 0f, 0f, 0.75f);   // a shadow: the sea behind may be bright
            GUI.Label(new Rect(at.x + off, at.y + off, at.width, at.height), cards[named].name + year, tileName);
            tileName.normal.textColor = named == shown ? Text : Gold;
            GUI.Label(at, cards[named].name + year, tileName);
        }

        /// <summary>The tab at the top right (three lines) and, sliding out from the right behind it, the card of the ship on the menu's sea.</summary>
        void Card(float u, float w, float slide)
        {
            float pw = Mathf.Round(CardW * u), top = Mathf.Round(Edge * u);
            u *= CardScale;   // everything inside the card and its tab
            float tab = Mathf.Round(52f * u);
            float px = Mathf.Round(w - slide * pw);
            var tr = new Rect(px - tab, top, tab, tab);
            bool click = Hot(tr, out bool hot);
            Fill(tr, new Color(Dark.r, Dark.g, Dark.b, hot ? 0.85f : 0.6f));
            Color line = hot || cardOpen ? Gold : Text;
            float lw = 24f * u, lh = Mathf.Max(2f, 3f * u), step = 8f * u;
            for (int j = -1; j <= 1; j++) Fill(new Rect(tr.center.x - lw * 0.5f, tr.center.y + j * step - lh * 0.5f, lw, lh), line);
            if (click) cardOpen = !cardOpen;
            if (slide <= 0.001f || cards[shown] == null) return;

            var c = cards[shown];
            var rows = new List<(string label, string value, float share)>();
            if (c.tons > 0f) rows.Add(("Тоннаж", (c.tonsRough ? "≈ " : "") + Thousands(c.tons) + " т", c.tons / Mathf.Max(maxTons, 1f)));
            if (c.knots > 0f) rows.Add(("Швидкість", $"до {c.knots:0.0} вуз.", c.knots / Mathf.Max(maxKnots, 0.01f)));
            if (c.turn > 0f) rows.Add(("Поворот", $"{c.turn:0.0} °/с", c.turn / Mathf.Max(maxTurn, 0.01f)));
            rows.Add(("Гармати", c.guns.ToString(), c.guns / Mathf.Max(maxGuns, 1f)));
            rows.Add(("Екіпаж", Thousands(c.crew), c.crew / Mathf.Max(maxCrew, 1f)));

            float pad = 28f * u, cw = pw - 2f * pad, rowH = 50f * u;
            float nameH = cardName.CalcHeight(new GUIContent(c.name), cw);
            bool hasYear = !string.IsNullOrEmpty(c.year), hasNote = !string.IsNullOrEmpty(c.note);
            float noteH = hasNote ? cardNote.CalcHeight(new GUIContent(c.note), cw) : 0f;
            float ph = pad + 24f * u + nameH + (hasYear ? 32f * u : 0f) + 24f * u + rows.Count * rowH + (hasNote ? 10f * u + noteH : 0f) + pad;

            Fill(new Rect(px, top, pw, ph), new Color(Dark.r, Dark.g, Dark.b, 0.78f));
            Fill(new Rect(px, top, Mathf.Max(2f, 2f * u), ph), new Color(Gold.r, Gold.g, Gold.b, 0.85f));
            float x = px + pad, y = top + pad;
            GUI.Label(new Rect(x, y, cw, 20f * u), (c.nation ?? "").ToUpperInvariant(), cardNation);
            y += 24f * u;
            GUI.Label(new Rect(x, y, cw, nameH), c.name, cardName);
            y += nameH;
            if (hasYear)
            {
                GUI.Label(new Rect(x, y + 2f * u, cw, 28f * u), c.year + " рік", cardYear);
                y += 32f * u;
            }
            y += 12f * u;
            Fill(new Rect(x, y, cw, Mathf.Max(1f, u)), new Color(Gold.r, Gold.g, Gold.b, 0.35f));
            y += 12f * u;
            foreach (var (label, value, share) in rows)
            {
                var r = new Rect(x, y, cw, 30f * u);
                GUI.Label(r, label, cardLabel);
                GUI.Label(r, value, cardValue);
                var bar = new Rect(x, y + 34f * u, cw, Mathf.Max(2f, 3f * u));
                Fill(bar, new Color(1f, 1f, 1f, 0.1f));
                Fill(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(share), bar.height), new Color(Gold.r, Gold.g, Gold.b, 0.85f));
                y += rowH;
            }
            if (hasNote) GUI.Label(new Rect(x, y + 10f * u, cw, noteH), c.note, cardNote);
        }

        static string Thousands(float v) =>
            Mathf.RoundToInt(v).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture).Replace(',', ' ');

        /// <summary>«В бій»: the new battle window over the sea; the menu's world goes on behind it until the battle begins.</summary>
        void Fight()
        {
            IsOpen = false;
            if (IslandMap.Instance != null) IslandMap.Instance.EnsureNext();
            if (window != null) window.OpenChoice();
        }

        internal static void Quit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
    }
}
