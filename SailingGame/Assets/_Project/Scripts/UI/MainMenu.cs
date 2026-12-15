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
    /// The main menu the game starts in (MECHANICS.md M11.8): on the left «В бій» (the new battle window), «Налаштування»
    /// and, at the bottom, «Вихід»; the rest of the screen is the sea. Behind it a small map of its own (a quarter of a
    /// battle map's area), a random biome and weather, and one random ship of the game sailing by herself
    /// (<see cref="ShowcaseHelm"/>) under a camera that changes its shots (<see cref="ShowcaseCamera"/>). No HUD, no
    /// minimap, no battle log, no control of the ship. Esc in the new battle window before the first battle comes back
    /// here; the first battle ends the menu for good.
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
            foreach (var a in System.Environment.GetCommandLineArgs())
                if (a.StartsWith("-arena") || a.StartsWith("-capture")) return;
            Wanted = IsOpen = true;
            IslandMap.HoldFirstMap = true;   // the menu's small map first, the battle's after it
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (!Wanted || instance != null) return;
            var go = new GameObject("Main Menu");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<MainMenu>();
        }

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
            ship = ships[k].player;
            shipStatus = ship.GetComponent<ShipDamage>();
            if (shipStatus != null && shipStatus.showStatus) shipStatus.showStatus = false;   // her bars and «YOUR SHIP»
            else shipStatus = null;
            var hull = ship.GetComponent<ShipHull>();
            Vector3 p = ship.transform.position;
            if (hull != null) p.y = -hull.waterlineY;
            ship.transform.SetPositionAndRotation(p, Quaternion.Euler(0f, Random.Range(0f, 360f), 0f));
            var body = ship.GetComponent<Rigidbody>();
            if (body != null && !body.isKinematic) { body.linearVelocity = Vector3.zero; body.angularVelocity = Vector3.zero; }

            autoHelm = ship.gameObject.AddComponent<ShowcaseHelm>();
            Hide();   // her keys, her aiming and her crew's buttons (made as she wakes)

            shipCamera = window.shipCamera;
            if (shipCamera != null)
            {
                shipCamera.target = ship.transform;
                director = new ShowcaseCamera(ship.transform);
                shipCamera.Director = director.Tick;
            }
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
            Debug.Log($"[Menu] ship: {ships[k].title}");
            return true;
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
            if (RainEffect.Instance != null) RainEffect.Instance.mode = PrecipitationRules.Rain(fall, sel.biome);
            if (FogEffect.Instance != null) FogEffect.Instance.level = PrecipitationRules.Fog(fall);
            Debug.Log($"[Menu] weather: {sel} (seed {ws.Seed}), precipitation {fall}");
        }

        static bool Fits(Precipitation p, WeatherSelection sel) =>
            PrecipitationRules.Allows(p, sel.time) && PrecipitationRules.Allows(p, sel.state) && PrecipitationRules.Allows(p, sel.cloudiness);

        /// <summary>The first battle begins: the ship, the camera, the HUD and the keys go back to the game; the menu is over.</summary>
        void OnBattle(BattleManager.BattleMode mode)
        {
            if (ended) return;
            ended = true;
            IsOpen = false;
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

        static bool HiddenInMenu(MonoBehaviour b)
        {
            if (b is MainMenu || b is ShipSelectWindow || b is SettingsWindow || b is CaptainBuilderWindow || b is ReplayPlayer) return false;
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
            if (ended) return;
            GUI.depth = -60;   // over the HUD; the new battle window and the settings draw over it
            Styles();
            float u = Screen.height / 1080f, w = Screen.width, h = Screen.height;
            if (curtain > 0f)
            {
                var c = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, curtain);
                GUI.DrawTexture(new Rect(0, 0, w, h), Texture2D.whiteTexture);
                GUI.color = new Color(1f, 1f, 1f, curtain);
                if (!live) GUI.Label(new Rect(0, 0, w - 48f * u, h - 40f * u), loadingText, faint);
                GUI.color = c;
            }
            float panel = Mathf.Max(520f * u, w * 0.34f);
            if (director != null) director.LeftCover = Mathf.Clamp01(panel / Mathf.Max(w, 1f));   // she stays out from under it
            if (!IsOpen || ShipSelectWindow.IsOpen || SettingsWindow.IsOpen || ReplayPlayer.ListOpen) return;

            GUI.DrawTexture(new Rect(0, 0, panel, h), shade, ScaleMode.StretchToFill, true);
            float x = 72f * u, bw = panel - x;
            PadNav.Layer(PadNav.MainMenuLayer);   // the pad's focus (#155)
            if (PadNav.Button(new Rect(x, h * 0.2f, bw, 70f * u), "В бій", big)) Fight();
            if (PadNav.Button(new Rect(x, h * 0.2f + 84f * u, bw, 50f * u), "Налаштування", item)) SettingsWindow.Open();
            if (PadNav.Button(new Rect(x, h * 0.2f + 142f * u, bw, 50f * u), "Повтори боїв", item)) ReplayPlayer.OpenList();
            if (PadNav.Button(new Rect(x, h - 120f * u, bw, 50f * u), "Вихід", item)) Quit();
        }

        /// <summary>«В бій»: the new battle window over the sea; the menu's world goes on behind it until the battle begins.</summary>
        void Fight()
        {
            IsOpen = false;
            if (IslandMap.Instance != null) IslandMap.Instance.EnsureNext();
            if (window != null) window.OpenChoice();
        }

        static void Quit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
    }
}
