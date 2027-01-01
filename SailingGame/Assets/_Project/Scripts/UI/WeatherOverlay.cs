using SailingGame.AI;
using SailingGame.CameraControl;
using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.UI.Toolkit;
using SailingGame.Weather;
using SailingGame.Wind;
using SailingGame.World;
using UnityEngine;
using UnityEngine.InputSystem;
using HudLabel = UnityEngine.UIElements.Label;

namespace SailingGame.UI
{
    /// <summary>
    /// F11 hosts live developer settings, including the pre-battle weather dials and fine weather controls.
    /// Weather changes still mark the battle record. MECHANICS.md M17.2.
    /// </summary>
    public class WeatherOverlay : MonoBehaviour
    {
        public static bool IsOpen { get; private set; }

        /// <summary>A text field of the window has the keyboard: the ship's keys must not hear the typing.</summary>
        public static bool Typing => (IsOpen && GUIUtility.keyboardControl != 0) || CheckList.Typing || ReplayPlayer.Typing;

        /// <summary>The window on the screen (GUI coordinates, after the scale).</summary>
        static Rect window;

        readonly CombatOverlay combat = new CombatOverlay();
        readonly WeatherDials dials = new WeatherDials();
        WeatherSky sky;
        sealed class SettingsPage
        {
            public readonly string Name;
            public readonly System.Func<float, float, float, float> Draw;
            public readonly float Width;
            public Vector2 Scroll;
            public float Height;

            public SettingsPage(string name, System.Func<float, float, float, float> draw, float width = 894f)
            {
                Name = name;
                Draw = draw;
                Width = width;
            }
        }

        SettingsPage[] pages;
        int selectedPage;
        Vector2 pageListScroll;

        // The sun and the clouds re-bake the sky: applied at most every Step s; the battle's record is marked once
        // nothing has moved for Settle s
        float pendingHour = -1f;
        bool cloudsPending;
        CloudLook pendingLook;
        float lastApply = -10f, lastEdit = -10f;
        string toRecord;
        const float Step = 0.2f, Settle = 0.5f;

        GUIStyle text, bold, title, button, slotButton, lastSlotButton;
        HudLabel diagnosticsHud;
        bool showDiagnostics, showShipDistance;
        float diagnosticsSeconds;
        int diagnosticsFrames;
        const string EmptyDiagnostics = "FPS —   ·   Від камери —";
        bool DiagnosticsVisible => showDiagnostics && !Looks.Off && (!MainMenu.Wanted || CareerScreen.OnMap);

        readonly FrameTiming[] timing = new FrameTiming[1];
        float gpuMs;

        const float SidebarWidth = 150f, Pad = 12f, Lh = 22f, LabelW = 96f, ValueW = 90f;
        /// <summary>The window's width: a page may ask for more than the usual.</summary>
        float Width => pages[selectedPage].Width;
        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.9f), Gold = new Color(1f, 0.85f, 0.45f),
                              Dim = UiTheme.Muted;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<WeatherOverlay>() != null) return;
            var go = new GameObject("Weather Overlay");
            DontDestroyOnLoad(go);
            go.AddComponent<WeatherOverlay>();
        }

        /// <summary>True when the mouse (Input System position: origin at the bottom left) is over the window.</summary>
        public static bool Blocks(Vector2 mouseScreen) =>
            IsOpen && window.Contains(new Vector2(mouseScreen.x, Screen.height - mouseScreen.y));

        void Awake()
        {
            (showDiagnostics, showShipDistance) = QuickStart.Diagnostics;
            worldLoad.Shown = QuickStart.WorldLoadShown;
            GuiPainter.Add(this, () => IsOpen, DrawGui);
            pages = new[]
            {
                new SettingsPage("Збережені сцени", DrawScenes),
                new SettingsPage("Бій", (x, y, width) => combat.Draw(x, y, width, pages[selectedPage].Scroll.y), CombatOverlay.PageWidth),
                new SettingsPage("Кар’єра", DrawCareer),
                new SettingsPage("Погода", DrawWeather),
                new SettingsPage("Хмари", DrawClouds),
                new SettingsPage("Море", DrawSea),
                new SettingsPage("Снаряди", DrawProjectiles),
                new SettingsPage("Тіні", (x, y, width) => CheckList.DrawShadows(x, y, width, Lh, text, button)),
                new SettingsPage("Дев-фічі", DrawDiagnosticsSettings)
            };
        }

        void Update()
        {
            var w = WeatherSystem.Instance;
            var kb = Keyboard.current;
            if (kb != null && kb.f11Key.wasPressedThisFrame)
            {
                if (IsOpen) Close();
                else if ((!MainMenu.Wanted || CareerScreen.OnMap) && !QuickStart.Busy && !ShipSelectWindow.IsOpen && !SettingsWindow.IsOpen && !StatsWindow.IsOpen &&
                         !BattleSummaryWindow.IsOpen && !ReplayPlayer.ListOpen)
                    Open();
            }
            CombatOverlay.Tick();
            if (w == null) return;
            float now = Time.unscaledTime;
            if (now - lastApply >= Step)
            {
                if (pendingHour >= 0f) { w.SetSolarHour(pendingHour, CareerVoyage.Active); pendingHour = -1f; lastApply = now; }
                if (cloudsPending) { w.TuneClouds(pendingLook); cloudsPending = false; lastApply = now; }
            }
            if (toRecord != null && pendingHour < 0f && !cloudsPending && now - lastEdit >= Settle)
            {
                Record(w, toRecord);
                toRecord = null;
            }
        }

        static bool ShowsGlass() => IsOpen;

        void OnEnable()
        {
            UiKitGlassBackdrop.Register(ShowsGlass);
            if (showDiagnostics) HudRoot.Late(UpdateDiagnosticsHud);
            HudRoot.Late(worldLoad.Tick);
        }

        void OnDisable()
        {
            IsOpen = false;
            UiKitGlassBackdrop.Unregister(ShowsGlass);
            HudRoot.Unlate(UpdateDiagnosticsHud);
            HudRoot.Unlate(worldLoad.Tick);
            worldLoad.Hide();
            diagnosticsHud?.Show(false);
        }

        void OnDestroy() => diagnosticsHud?.RemoveFromHierarchy();

        static void Open()
        {
            IsOpen = true;
            GUIUtility.keyboardControl = 0;
        }

        const int CareerPage = 2;
        int DiagnosticsPage => pages.Length - 1;

        float DrawDiagnosticsSettings(float x, float y, float width)
        {
            bool show = UiKitGui.Checkbox(new Rect(x, y, width, Lh), showDiagnostics,
                "Показувати FPS і відстань від камери до точки під курсором");
            y += Lh + 4f;
            bool shipDistance = UiKitGui.Checkbox(new Rect(x, y, width, Lh), showShipDistance,
                "Також показувати відстань від корабля");
            if (show != showDiagnostics || shipDistance != showShipDistance)
                QuickStart.SaveDiagnostics(show, shipDistance);
            showShipDistance = shipDistance;

            if (show != showDiagnostics)
            {
                showDiagnostics = show;
                diagnosticsSeconds = 0f;
                diagnosticsFrames = 0;
                if (show)
                {
                    diagnosticsHud?.Set(EmptyDiagnostics, Color.white);
                    HudRoot.Late(UpdateDiagnosticsHud);
                }
                else
                {
                    HudRoot.Unlate(UpdateDiagnosticsHud);
                    diagnosticsHud?.Show(false);
                }
            }
            y += Lh + 4f;
            bool load = UiKitGui.Checkbox(new Rect(x, y, width, Lh), worldLoad.Shown,
                "Показувати завантаження світу кар'єри: етап, острови, процесор, пам'ять, спайки кадрів");
            if (load != worldLoad.Shown) { worldLoad.Shown = load; QuickStart.WorldLoadShown = load; }
            return y + Lh;
        }

        readonly WorldLoadHud worldLoad = new WorldLoadHud();

        void UpdateDiagnosticsHud()
        {
            bool visible = DiagnosticsVisible;
            diagnosticsHud?.Show(visible);
            if (!visible) return;

            using var perf = PerfTimer.Measure("HUD.DevDiagnostics");
            if (diagnosticsHud == null)
            {
                var layer = HudRoot.Layer(HudLayer.Popups);
                if (layer == null) return;
                diagnosticsHud = Ui.Text(layer, 13, anchor: TextAnchor.MiddleLeft, name: "dev-diagnostics");
                diagnosticsHud.Fill(Back);
                diagnosticsHud.style.paddingLeft = 8f;
                diagnosticsHud.Set(EmptyDiagnostics, Color.white);
            }
            diagnosticsHud.Place(12f, 50f, showShipDistance ? 322f : 192f, 24f); // Below the menu button.

            diagnosticsSeconds += Time.unscaledDeltaTime;
            diagnosticsFrames++;
            if (diagnosticsSeconds < 0.25f) return;

            float fps = diagnosticsFrames / diagnosticsSeconds;
            diagnosticsSeconds = 0f;
            diagnosticsFrames = 0;
            var view = UnityEngine.Camera.main;
            bool hit = TryCursorPoint(view, out Vector3 point);
            string distance = hit ? $"{Vector3.Distance(view.transform.position, point):0} м" : "—";
            string status = $"FPS {fps:0}   ·   Від камери {distance}";
            if (showShipDistance)
            {
                string shipDistance = hit && view.TryGetComponent(out ShipCamera shipCamera) && shipCamera.Target != null
                    ? $"{Vector3.Distance(shipCamera.Target.position, point):0} м" : "—";
                status += $"   ·   Від корабля {shipDistance}";
            }
            diagnosticsHud.Set(status, Color.white);
        }

        static bool TryCursorPoint(UnityEngine.Camera view, out Vector3 point)
        {
            point = default;
            var mouse = Mouse.current;
            if (CareerScreen.OnMap || mouse == null || Cursor.lockState == CursorLockMode.Locked ||
                view == null)
                return false;

            Vector2 screenPoint = mouse.position.ReadValue();
            if (!view.pixelRect.Contains(screenPoint)) return false;

            Ray ray = view.ScreenPointToRay(screenPoint);
            float hitDistance = GroundBake.CursorRayDistance(ray);
            if (hitDistance < 0f) return false;

            point = ray.GetPoint(hitDistance);
            return true;
        }

        /// <summary>The career's ship changed by hand (#362): on the map at once, up close — back on the map.</summary>
        float DrawCareer(float x, float y, float width)
        {
            var career = CareerScreen.OnMap || CareerVoyage.Active ? Career.CareerSaves.Current : null;
            if (career == null)
            {
                Label(new Rect(x, y, width, Lh), "Лише в кар’єрі.", text, Dim);
                return y + Lh;
            }
            Label(new Rect(x, y, width, Lh), CareerScreen.OnMap ? "Корабель (курс скидається, вибір зберігається)" : "Корабель (вибір повертає на мапу й зберігається)", bold, Color.white);
            y += Lh + 4f;
            string chosen = null;
            foreach (var e in ShipCard.All)
            {
                if (e == null) continue;
                var style = e.shipClass == career.ActiveShip.shipClass ? lastSlotButton : slotButton;
                if (PadNav.Button(new Rect(x, y, width, Lh + 4f), $"{e.title}  ·  осадка {e.draft:0.0} м, сідає там, де менше {e.safeDepth:0.0} м", style)) chosen = e.shipClass;
                y += Lh + 8f;
            }
            if (chosen != null && chosen != career.ActiveShip.shipClass) CareerScreen.ChangeShip(chosen);
            return y;
        }

        internal static void Close()
        {
            IsOpen = false;
            GUIUtility.keyboardControl = 0;
        }

        // ------------------------------------------------------------------ drawing

        void DrawGui()
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.WeatherOverlay");   // #250: IMGUI is drawn inside the render pipeline
            if (!IsOpen) return;
            int oldDepth = GUI.depth;
            GUI.depth = -110;
            float k = Mathf.Min(Mathf.Clamp(Screen.height / 1080f, 0.6f, 1.5f), (Screen.width - 32f) / Width);
            if (text == null)
            {
                text = UiKitGui.Label(UiTextRole.Caption, TextAnchor.MiddleLeft);
                text.padding = new RectOffset();
                bold = new GUIStyle(text) { fontStyle = FontStyle.Bold };
                title = new GUIStyle(bold) { fontSize = 16 };
                button = UiKitGui.Button(compact: true);
                slotButton = new GUIStyle(button) { alignment = TextAnchor.MiddleLeft, wordWrap = true };
                lastSlotButton = new GUIStyle(slotButton) { fontStyle = FontStyle.Bold };
                lastSlotButton.normal.textColor = lastSlotButton.hover.textColor = Gold;
            }
            float x0 = 16f, y0 = Mathf.Clamp(Screen.height * 0.08f, 10f, 90f);
            float height = (Screen.height - y0 - 16f) / k;
            window = new Rect(x0, y0, Width * k, height * k);
            var keep = GUI.color;
            var oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(new Vector3(x0, y0, 0f), Quaternion.identity, new Vector3(k, k, 1f));
            UiKitGui.GlassPanel(new Rect(0f, 0f, Width, height));
            Label(new Rect(Pad, Pad, Width - 2f * Pad, Lh), "Дев-налаштування · F11", title, Color.white);

            float top = Pad + Lh + Pad;
            float bodyHeight = height - top - Pad;
            PadNav.Layer(PadNav.DevSettingsLayer);
            DrawPageList(new Rect(Pad, top, SidebarWidth, bodyHeight));

            float contentX = 2f * Pad + SidebarWidth;
            var content = new Rect(contentX, top, Width - contentX - Pad, bodyHeight);
            var page = pages[selectedPage];
            float contentWidth = content.width - 18f; // room for the scrollbar when the page grows
            int first = PadNav.Count;
            page.Scroll = UiKitGui.BeginVerticalScrollView(content, page.Scroll, new Rect(0f, 0f, contentWidth, page.Height));
            page.Height = page.Draw(0f, 0f, contentWidth) + Pad;
            GUI.EndScrollView();
            PadNav.KeepInView(ref page.Scroll, content, first);
            GUI.matrix = oldMatrix;
            GUI.depth = oldDepth;
            GUI.color = keep;
        }

        void DrawPageList(Rect area)
        {
            const float row = Lh + 6f;
            bool onMap = CareerScreen.OnMap;
            if (onMap && selectedPage != DiagnosticsPage) selectedPage = CareerPage;
            float innerWidth = area.width - 16f;
            int first = PadNav.Count;
            pageListScroll = UiKitGui.BeginVerticalScrollView(area, pageListScroll, new Rect(0f, 0f, innerWidth, (onMap ? 2 : pages.Length) * row));
            float y = 0f;
            for (int i = 0; i < pages.Length; i++)
            {
                if (onMap && i != CareerPage && i != DiagnosticsPage) continue;
                if (UiKitGui.MenuButton(new Rect(0f, y, innerWidth, row - 4f), pages[i].Name, button, selected: selectedPage == i) && selectedPage != i)
                {
                    selectedPage = i;
                    GUIUtility.keyboardControl = 0;
                }
                y += row;
            }
            GUI.color = Color.white;
            GUI.EndScrollView();
            PadNav.KeepInView(ref pageListScroll, area, first);
        }

        float DrawScenes(float x, float y, float width)
        {
            bool quick = UiKitGui.Checkbox(new Rect(x, y, width, Lh), QuickStart.Enabled, "Швидкий старт з останньої сцени");
            if (quick != QuickStart.Enabled) QuickStart.Enabled = quick;
            y += Lh + 4f;
            bool record = UiKitGui.Checkbox(new Rect(x, y, width, Lh), QuickStart.Recording,
                $"Зберігати останні бої (до {QuickStart.MaxSlots})");
            if (record != QuickStart.Recording) QuickStart.Recording = record;
            y += Lh + Pad;

            var slots = QuickStart.Slots;
            if (slots.Count == 0)
            {
                Label(new Rect(x, y, width, Lh), "Перший бій, розпочатий у вікні «Новий бій», з’явиться тут.", text, Dim);
                return y + Lh;
            }

            const float actionWidth = 36f, gap = 6f;
            float labelWidth = width - 2f * (actionWidth + gap);
            QuickStart.Slot play = null, pin = null, drop = null;
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                var style = slot.id == QuickStart.LastPlayed ? lastSlotButton : slotButton;
                var label = new GUIContent($"{i + 1}. {slot.label}" + (string.IsNullOrEmpty(slot.when) ? "" : $" · {slot.when}"));
                float rowHeight = Mathf.Max(34f, style.CalcHeight(label, labelWidth));
                if (PadNav.Button(new Rect(x, y, labelWidth, rowHeight), label, style)) play = slot;
                if (PadNav.Button(new Rect(x + labelWidth + gap, y, actionWidth, rowHeight),
                    new GUIContent(slot.pinned ? "★" : "☆", slot.pinned ? "Відкріпити" : "Закріпити"), button)) pin = slot;
                if (PadNav.Button(new Rect(x + width - actionWidth, y, actionWidth, rowHeight),
                    new GUIContent("✕", "Видалити"), button)) drop = slot;
                y += rowHeight + gap;
            }
            if (pin != null) QuickStart.Pin(pin, !pin.pinned);
            if (drop != null) QuickStart.Delete(drop);
            if (play != null && !QuickStart.Busy)
            {
                Close();
                QuickStart.Play(play);
            }
            return y;
        }

        float DrawSea(float x, float y, float width)
        {
            var sea = SeaOverlay.Instance;
            if (sea != null && sea.isActiveAndEnabled) return sea.DrawSettings(x, y, width);
            Label(new Rect(x, y, width, Lh), "No ocean", text, Dim);
            return y + Lh;
        }

        float DrawProjectiles(float x, float y, float width)
        {
            var shots = CannonballSystem.Instance;
            if (shots == null)
            {
                Label(new Rect(x, y, width, Lh), "Снаряди будуть доступні в бою.", text, Dim);
                return y + Lh;
            }

            Section(x, ref y, width, "Видимий розмір");
            shots.RoundVisualSize = ProjectileSlider(x, ref y, width, "Розмір ядер зблизька", shots.RoundVisualSize, 0.2f, 1.5f, "×");
            shots.GrapeVisualSize = ProjectileSlider(x, ref y, width, "Розмір картечі", shots.GrapeVisualSize, 0.2f, 1.5f, "×");
            shots.ChainVisualSize = ProjectileSlider(x, ref y, width, "Розмір книпелів", shots.ChainVisualSize, 0.2f, 1.5f, "×");

            Section(x, ref y, width, "Хвіст і димовий слід");
            shots.TrailLengthScale = ProjectileSlider(x, ref y, width, "Довжина хвоста й сліду", shots.TrailLengthScale, 0.25f, 4f, "×");
            shots.TrailTransparencyPercent = ProjectileSlider(x, ref y, width, "Прозорість диму", shots.TrailTransparencyPercent, 0f, 100f, "%");
            shots.DayAirTailTransparencyPercent = ProjectileSlider(x, ref y, width, "Прозорість хвоста вдень",
                shots.DayAirTailTransparencyPercent, 0f, 100f, "%");
            shots.NightAirTailTransparencyIncrease = ProjectileSlider(x, ref y, width, "Додаткова прозорість уночі",
                shots.NightAirTailTransparencyIncrease, 0f, 100f, " п.п.");
            Label(new Rect(x, y, width, Lh), $"Прозорість хвоста зараз  {shots.AirTailTransparencyPercent:0.#}%", text, Dim);
            return y + Lh;
        }

        float ProjectileSlider(float x, ref float y, float width, string name, float value, float min, float max, string unit)
        {
            const float labelWidth = 225f;
            string shown = unit == "×" ? $"×{value:0.##}" : $"{value:0.#}{unit}";
            Label(new Rect(x, y, labelWidth, Lh), name, text, Dim);
            Label(new Rect(x + width - ValueW, y, ValueW, Lh), shown, text, Color.white);
            var slider = new Rect(x + labelWidth, y + Lh * 0.3f, width - labelWidth - ValueW - 8f, Lh);
            float next = UiKitGui.Slider(slider, value, min, max);
            y += Lh + 2f;
            return next;
        }

        /// <summary>Lays out the weather controls from (x, y) and returns the bottom.</summary>
        float DrawWeather(float x, float y, float width)
        {
            var ws = WeatherSystem.Instance;
            var db = ws != null ? ws.database : null;
            if (ws == null || db == null || ws.Selection.state == null)
            {
                Label(new Rect(x, y, width, Lh), ws == null ? "No WeatherSystem in the scene (rebuild it)" : db == null ? "No WeatherDatabase" : "No weather yet", text, Dim);
                return y + Lh;
            }

            // Now
            var s = ws.Snapshot;
            Label(new Rect(x, y, width, Lh), $"{ws.Selection}   ·   seed {ws.Seed}", bold, Gold);
            y += Lh;
            var wind = WindSystem.Instance;
            if (wind != null)
            {
                bool apart = Mathf.Abs(Mathf.DeltaAngle(wind.baseDirection, s.windDirection)) > 0.5f || Mathf.Abs(wind.baseSpeed - s.windSpeed) > 0.05f;
                Label(new Rect(x, y, width, Lh), System.FormattableString.Invariant(
                          $"live wind {wind.Speed:F1} m/s from {From(wind.Direction):F0}°") + (apart ? "   ·   off the weather (, . keys)" : ""),
                      text, apart ? new Color(1f, 0.6f, 0.5f) : Dim);
                y += Lh;
            }
            Label(new Rect(x, y, width, Lh), System.FormattableString.Invariant(
                      $"{SunPosition.Clock(s.solarHour)}   ·   sun {s.sunElevation:F1}° · bearing {s.sunAzimuth:F0}° ({SunPosition.Compass(s.sunAzimuth)}) · haze {s.turbidity:F1}   ·   post {s.grade.Clamped()}"),
                  text, Dim);
            y += Lh * 1.3f;

            // The career's weather goes by its clock; any change here fixes it, the button lets it go (#328, the user)
            if (CareerVoyage.Active && (ws.Following || ws.Fixed))
            {
                GUI.color = ws.Fixed ? Gold : Color.white;
                if (GUI.Button(new Rect(x, y, width, Lh), ws.Fixed ? "Weather and hour FIXED  —  click: go with the career's clock" : "Weather and hour go with the career's clock  —  click: fix", button))
                {
                    if (ws.Following) ws.Fix(); else CareerVoyage.FreeWeather();
                    pendingHour = -1f;
                    cloudsPending = false;
                }
                GUI.color = Color.white;
                y += Lh * 1.3f;
            }

            // The menu's dials: a click applies at once (time — the sun to its base place; clouds and wind — the
            // weather again with this seed, the wind from where it blows, the clouds blend over their transition)
            var sel = ws.Selection;
            dials.time = sel.time;
            // the battle's own light of the night is shown as chosen
            dials.kind = sel.time == null || !sel.time.IsNight ? (NightLight?)null : sel.time.IsMidnight ? sel.time.night : NightLight.Moon;
            dials.state = sel.state; dials.cloudsChoice = sel.cloudiness;
            // The ring shows the rain or the fog there is
            var rain = RainEffect.Instance;
            var fell = rain != null ? rain.mode : RainMode.None;
            var fog = FogEffect.Instance;
            var lies = fog != null ? fog.level : FogLevel.None;
            if (PrecipitationRules.Rain(dials.precipitation, sel.biome) != fell || PrecipitationRules.Fog(dials.precipitation) != lies)
                dials.precipitation = PrecipitationRules.Of(fell, lies);
            if (fell == RainMode.None && lies == FogLevel.None) dials.FitPrecipitation();   // the weather may have changed outside the dials
            float pw = (width - Pad) * 0.5f;
            var p1 = new Rect(x, y, pw, WeatherDials.PanelHeight);
            var p2 = new Rect(x + pw + Pad, y, pw, WeatherDials.PanelHeight);
            UiKitGui.Fill(p1, UiTheme.PanelSection); UiKitGui.Fill(p2, UiTheme.PanelSection);
            PadNav.Layer(PadNav.NoLayer);   // a debug overlay: its dials stay the mouse's (#155)
            dials.TimeDial(p1, db);
            dials.WeatherDial(p2, db);
            if (dials.Changed)
            {
                dials.Changed = false;
                if (ws.Following) ws.Fix();
                if (rain != null) rain.Put(PrecipitationRules.Rain(dials.precipitation, sel.biome), rain.force);
                if (fog != null) fog.level = PrecipitationRules.Fog(dials.precipitation);
                if (dials.time != sel.time && dials.time != null)
                {
                    pendingHour = -1f;
                    ws.SetTime(dials.time);
                    Record(ws, "time " + dials.time.displayName);
                }
                if (dials.state != sel.state || dials.cloudsChoice != sel.cloudiness)
                {
                    var next = sel;
                    next.time = dials.time != null ? dials.time : sel.time;
                    next.state = dials.state;
                    next.cloudiness = dials.cloudsChoice;
                    ws.Apply(next, ws.Seed, keepSun: true, keepWind: true);
                    cloudsPending = false;
                    Record(ws, "weather");
                }
            }
            y += WeatherDials.PanelHeight + Lh * 0.6f;

            // The rain: one knob for all of it (2026-12-10, the user); which rain — the ring above
            if (rain != null) Tuned(x, ref y, width, "Rain strength", ref rain.strength, 0f, 2f, v => $"{v * 100f:F0}%");

            // The sun, finely: a solar hour between this biome's sunrise and sunset (the sun keeps to its real path)
            Section(x, ref y, width, "SUN");
            if (sel.biome != null && CareerVoyage.Active)
            {
                float shown = pendingHour >= 0f ? pendingHour : s.solarHour;
                float v = Slider(x, ref y, width, "Hour", shown, 0f, 23.99f, SunPosition.Clock(shown));
                if (Mathf.Abs(v - shown) > 1e-3f) { pendingHour = v; Edited("sun"); }
            }
            else if (sel.biome != null && s.night == NightLight.None)
            {
                SunPosition.Daylight(sel.biome.latitude, sel.biome.solarDeclination, out float rise, out float set);
                float shown = pendingHour >= 0f ? pendingHour : s.solarHour;
                float v = Slider(x, ref y, width, "Solar hour", shown, rise + 0.02f, set - 0.02f, SunPosition.Clock(shown));
                if (Mathf.Abs(v - shown) > 1e-4f) { pendingHour = v; Edited("sun"); }
            }

            if (s.night != NightLight.None)   // the night's light: a look only, not recorded
            {
                if (s.night != NightLight.FaintAurora && s.night != NightLight.BrightAurora)
                {
                    float phase = s.moon;
                    if (Tuned(x, ref y, width, "Moon phase", ref phase, -0.5f, 0.5f, v => $"{(v < 0f ? "waxing" : "waning")}, {s.MoonLit * 100f:F0}% lit")) ws.TuneMoon(phase);
                }
                if (sky == null) sky = FindAnyObjectByType<WeatherSky>();
                if (sky != null)
                {
                    if (Tuned(x, ref y, width, "Night light", ref sky.nightLight, 0.25f, 4f, v => $"×{v:F2}")) sky.Refresh();
                    Tuned(x, ref y, width, "Aurora", ref sky.auroraBrightness, 0f, 0.6f, v => $"{v:F2}");
                }
            }

            // The wind: its mean and how restless it is (the state's numbers until the next weather)
            Section(x, ref y, width, "WIND");
            var tune = s;
            bool windMoved = false;
            float from = From(s.windDirection);
            float f2 = Slider(x, ref y, width, "From", from, 0f, 360f, System.FormattableString.Invariant($"{from:F0}° {SunPosition.Compass(from)}"));
            if (Mathf.Abs(f2 - from) > 0.01f) { tune.windDirection = Mathf.Repeat(f2 + 180f, 360f); windMoved = true; }
            windMoved |= Tuned(x, ref y, width, "Speed", ref tune.windSpeed, 0f, 25f, v => $"{v:F1} m/s");
            windMoved |= Tuned(x, ref y, width, "Drift ±", ref tune.directionDrift, 0f, 45f, v => $"{v:F0}°");
            windMoved |= Tuned(x, ref y, width, "Gusts", ref tune.gustStrength, 0f, 0.6f, v => $"{v * 100f:F0}%");
            windMoved |= Tuned(x, ref y, width, "Puffs", ref tune.puffStrength, 0f, 1f, v => $"+{v * 100f:F0}%");
            windMoved |= Tuned(x, ref y, width, "Puff share", ref tune.puffCoverage, 0f, 1f, v => $"{v * 100f:F0}% sea");
            if (windMoved) { ws.TuneWind(tune); Edited("wind"); }
            return y;
        }

        float DrawClouds(float x, float y, float width)
        {
            var ws = WeatherSystem.Instance;
            if (ws == null || ws.Selection.state == null)
            {
                Label(new Rect(x, y, width, Lh), "No weather yet", text, Dim);
                return y + Lh;
            }
            var look = cloudsPending ? pendingLook : ws.Snapshot.clouds;
            bool lookMoved = false;
            lookMoved |= Tuned(x, ref y, width, "Cover", ref look.coverage, 0f, 1f, v => $"{v * 100f:F0}%");
            lookMoved |= Tuned(x, ref y, width, "Storms", ref look.storms, 0f, 8f, v => $"{v:F1} / 80 km");
            lookMoved |= Tuned(x, ref y, width, "Storm size", ref look.stormSize, 0f, 1f, v => $"{v * 100f:F0}%");
            lookMoved |= Tuned(x, ref y, width, "Anvils", ref look.anvils, 0f, 3f, v => $"{v:F1} / 80 km");
            lookMoved |= Tuned(x, ref y, width, "Sun kept", ref look.sunKeep, 0f, 1f, v => $"{v * 100f:F0}%");
            if (lookMoved) { pendingLook = look; cloudsPending = true; Edited("clouds"); }
            var shafts = SunShafts.Instance;   // a look only: the battle's record is not marked
            if (shafts != null) Tuned(x, ref y, width, "Sun shafts", ref shafts.amount, 0f, 3f, v => $"×{v:F2}");
            var c = WeatherClouds.Instance;
            if (c != null)
            {
                Tuned(x, ref y, width, "Life ×", ref c.lifeSpeed, 0f, 40f, v => $"×{v:F0}");
                y = CloudsDebug(c, x, y, width);
            }
            return y;
        }

        /// <summary>
        /// The clouds on / off and frozen, the GPU time to compare (the passes' timers: TEMPORARY, the clouds' round).
        /// </summary>
        float CloudsDebug(WeatherClouds c, float x, float y, float width)
        {
            if (Event.current.type == EventType.Repaint)
            {
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1, timing) > 0 && timing[0].gpuFrameTime > 0)
                    gpuMs = Mathf.Lerp(gpuMs, (float)timing[0].gpuFrameTime, gpuMs > 0f ? 0.05f : 1f);
            }
            y += 4f;
            Label(new Rect(x, y, width, Lh), System.FormattableString.Invariant($"GPU frame {gpuMs:F2} ms   ·   {CloudGpuTimers.Line}"), text, Dim);
            y += Lh + 2f;
            float bw = (width - 4f) / 2f;
            bool Toggle(int i, bool on, string yes, string no)
            {
                GUI.color = on ? Gold : Color.white;
                bool hit = GUI.Button(new Rect(x + i * (bw + 4f), y, bw, Lh), on ? yes : no, button);
                GUI.color = Color.white;
                return hit;
            }
            if (Toggle(0, c.show, "Clouds on", "Clouds off")) c.show = !c.show;
            if (Toggle(1, c.probeFreeze, "Clouds frozen", "Clouds moving")) c.probeFreeze = !c.probeFreeze;
            return y + Lh + 4f;
        }

        void Section(float x, ref float y, float width, string name)
        {
            y += 4f;
            Label(new Rect(x, y, width, Lh), name, bold, Gold);
            y += Lh;
        }

        float Slider(float x, ref float y, float width, string name, float v, float lo, float hi, string shown)
        {
            Label(new Rect(x, y, LabelW, Lh), name, text, Dim);
            Label(new Rect(x + width - ValueW, y, ValueW, Lh), shown, text, Color.white);
            GUI.color = Color.white;
            v = UiKitGui.Slider(new Rect(x + LabelW, y + Lh * 0.3f, width - LabelW - ValueW - 8f, Lh), v, lo, hi, pad: false);
            y += Lh + 2f;
            return v;
        }

        bool Tuned(float x, ref float y, float width, string name, ref float v, float lo, float hi, System.Func<float, string> shown)
        {
            float n = Slider(x, ref y, width, name, v, lo, hi, shown(v));
            if (Mathf.Abs(n - v) < 1e-5f) return false;
            v = n;
            return true;
        }

        void Edited(string what)
        {
            lastEdit = Time.unscaledTime;
            toRecord = toRecord == null || toRecord == what ? what : "tune";
        }

        /// <summary>The log line, and the battle's record marked (weather changed by hand).</summary>
        void Record(WeatherSystem ws, string how)
        {
            var wind = WindSystem.Instance;
            var s = ws.Snapshot;
            Debug.Log(System.FormattableString.Invariant($"[Weather] overlay {how}: {ws.Selection} (seed {ws.Seed})") +
                      (wind != null ? System.FormattableString.Invariant($", wind {wind.baseSpeed:F1} m/s from {From(wind.baseDirection):F0}°") : "") +
                      System.FormattableString.Invariant($", sun {s.sunElevation:F1}° at {s.sunAzimuth:F0}° ({SunPosition.Clock(s.solarHour)} solar), clouds {s.clouds}"));
            BattleRecorder.Instance?.WeatherEdited();
        }

        static void Fill(Rect r, Color c)
        {
            var back = GUI.color; GUI.color = c;
            GUI.DrawTexture(r, HudIcons.White);
            GUI.color = back;
        }

        static void Label(Rect r, string s, GUIStyle style, Color c)
        {
            var previous = GUI.color;
            GUI.color = c;
            GUI.Label(r, s, style);
            GUI.color = previous;
        }

        /// <summary>Where the wind comes FROM (what a sailor says), from the direction it blows toward.</summary>
        static float From(float toward) => Mathf.Repeat(toward + 180f, 360f);
    }

    /// <summary>
    /// F11, "Дев-фічі" (#379, the user): what is being made of the career's world, small, under the FPS; below, the last seconds' frames, a
    /// bar each: red — garbage was collected in it, blue — it brought the next window, grey — neither. The line across is 33 ms.
    /// </summary>
    sealed class WorldLoadHud
    {
        const int W = 300, H = 40;
        const float Top = 78f, Lines = 72f, TopMs = 200f;   // a bar's height by the square root of the time: the small ones are seen too
        static readonly Color32 Clear = new Color32(0, 0, 0, 90), Line = new Color32(255, 255, 255, 70), Usual = new Color32(190, 195, 200, 255),
            Collects = new Color32(255, 80, 60, 255), Brings = new Color32(70, 160, 255, 255);
        public bool Shown;
        UnityEngine.UIElements.VisualElement box;
        HudLabel label;
        UnityEngine.UIElements.Image graph;
        Texture2D bars;
        int at, collections;
        float told, longest;
        long heap, made;

        public void Hide() => box?.Show(false);

        public void Tick()
        {
            if (!Shown || Looks.Off || !IslandMap.Loads(out var s) || CareerScreen.OnMap) { box?.Show(false); return; }
            using var perf = PerfTimer.Measure("HUD.DevDiagnostics");
            if (box == null)
            {
                var layer = HudRoot.Layer(HudLayer.Popups);
                if (layer == null) return;
                box = Ui.Box(layer, new Color(0.05f, 0.06f, 0.08f, 0.8f), "dev-world-load");
                label = Ui.Text(box, 12);
                bars = new Texture2D(W, H, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
                var none = bars.GetRawTextureData<Color32>();
                for (int i = 0; i < none.Length; i++) none[i] = Clear;
                graph = Ui.Picture(box, bars);
                collections = System.GC.CollectionCount(0);
            }
            box.Show(true);
            box.Place(12f, Top, W + 16f, Lines + H + 14f);
            label.Place(8f, 4f, W, Lines);
            graph.Place(8f, Lines + 6f, W, H);

            // the frame that has just ended
            float ms = Time.unscaledDeltaTime * 1000f;
            int n = System.GC.CollectionCount(0);
            bool collected = n != collections || Time.frameCount - GarbagePace.SteppedAt <= 1;
            collections = n;
            var pixels = bars.GetRawTextureData<Color32>();
            int high = Mathf.Clamp(Mathf.RoundToInt(Mathf.Sqrt(ms / TopMs) * H), 1, H), line = Mathf.RoundToInt(Mathf.Sqrt(33.3f / TopMs) * H), next = (at + 1) % W;
            var bar = collected ? Collects : IslandMap.WorkedNow > 1f ? Brings : Usual;
            for (int y = 0; y < H; y++)
            {
                pixels[y * W + at] = y < high ? bar : y == line ? Line : Clear;
                pixels[y * W + next] = Line;   // where it writes now
            }
            at = next;
            bars.Apply(false);

            longest = Mathf.Max(longest, ms);
            long used = System.GC.GetTotalMemory(false);
            if (used > heap) made += used - heap;
            heap = used;
            float since = Time.unscaledTime - told;
            if (since < 0.5f) return;
            string isles = s.all == 0 ? "—" : $"{s.have} з {s.all}{(s.near ? ", робиться ближній" : s.far ? ", робиться дальній" : "")}";
            string left = s.speed > 1f && s.edge > 0f ? $", {s.edge / s.speed:0} с ходу" : "";
            label.Set($"Світ: {s.stage}{(s.took > 0f ? $", {s.took:0} с" : "")}\n" +
                      $"До краю {s.edge:0} м{left}   ·   ядер {IdleCores.Near.MaxDegreeOfParallelism}\n" +
                      $"Острови наперед: {isles}\n" +
                      $"Процесор {IdleCores.Busy() * 100f:0}%   ·   пам'ять {used >> 20} МБ, +{made / since / 1048576f:0} МБ/с\n" +
                      $"Найдовший кадр {longest:0} мс", s.edge < 1000f ? new Color(1f, 0.75f, 0.4f) : Color.white);
            told = Time.unscaledTime;
            longest = 0f;
            made = 0;
        }
    }
}
