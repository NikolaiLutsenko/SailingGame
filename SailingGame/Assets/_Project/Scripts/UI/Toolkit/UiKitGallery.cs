using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace SailingGame.UI.Toolkit
{
    /// <summary>Isolated review scene. The same components are used at every backdrop and scale.</summary>
    public sealed class UiKitGallery : MonoBehaviour
    {
        public const string ScenePath = "Assets/_Project/Scenes/Generated/UiKit.unity";

        public Camera previewCamera;
        public Shader glassBlurShader;
        PanelSettings settings;
        ThemeStyleSheet theme;
        PanelTextSettings textSettings;
        UiKitGalleryBackdrop sea;
        VisualElement viewport;
        ScrollView content;
        VisualElement statusPanel;
        readonly List<VisualElement> glassPanels = new List<VisualElement>();
        readonly List<VisualElement> iconTiles = new List<VisualElement>();
        int backdrop;
        int keyboardBlockedThrough = -1;
        int scalePercent = 100;
        const int MinScale = 60, MaxScale = 140, ScaleStep = 10;
        static readonly string[] Backdrops = { "Море", "Небо", "Відблиски" };

        internal enum Tuning { PanelBrightness, PanelOpacity, ButtonBrightness, ButtonOpacity, EdgeStrength, EdgeOpacity, IconFrames }
        readonly Dictionary<Tuning, float> tuning = new Dictionary<Tuning, float>
        {
            [Tuning.PanelBrightness] = 1f,
            [Tuning.PanelOpacity] = UiTheme.Window.a,
            [Tuning.ButtonBrightness] = 1f,
            [Tuning.ButtonOpacity] = UiTheme.Control.a,
            [Tuning.EdgeStrength] = 1f,
            [Tuning.EdgeOpacity] = UiTheme.GlassEdgeOpacity,
            [Tuning.IconFrames] = 0f,
        };
        static UiKitGallery active;

        internal static float? ReadTuning(Tuning setting) => active != null ? active.tuning[setting] : (float?)null;

        internal static void SetTuning(Tuning setting, float value)
        {
            if (active == null) return;
            active.tuning[setting] = value;
            active.ApplyTuning();
        }

        internal static bool IsRequested { get; } = Array.IndexOf(Environment.GetCommandLineArgs(), "-uiKit") >= 0;
        internal static bool IsActive => IsRequested || SceneManager.GetActiveScene().path == ScenePath;

        void Start()
        {
            UnityEngine.Cursor.visible = true;
            UnityEngine.Cursor.lockState = CursorLockMode.None;
            var asset = Resources.Load<PanelSettings>("HudPanel");
            settings = asset != null ? Instantiate(asset) : ScriptableObject.CreateInstance<PanelSettings>();
            settings.scaleMode = PanelScaleMode.ConstantPixelSize;
            settings.clearColor = false;
            settings.clearDepthStencil = false;
            theme = ScriptableObject.CreateInstance<ThemeStyleSheet>();
            textSettings = ScriptableObject.CreateInstance<PanelTextSettings>();
            settings.themeStyleSheet = theme;
            settings.textSettings = textSettings;
            var document = gameObject.AddComponent<UIDocument>();
            document.panelSettings = settings;

            var root = document.rootVisualElement;
            viewport = root;
            root.pickingMode = PickingMode.Ignore;
            root.style.width = Length.Percent(100f);
            root.style.height = Length.Percent(100f);
            root.style.alignItems = Align.FlexStart;
            UiKit.Padding(root, UiTheme.SectionSpace);
            root.RegisterCallback<KeyDownEvent>(IgnoreWhileTyping, TrickleDown.TrickleDown);
            root.RegisterCallback<NavigationSubmitEvent>(IgnoreWhileTyping, TrickleDown.TrickleDown);
            root.RegisterCallback<NavigationMoveEvent>(IgnoreWhileTyping, TrickleDown.TrickleDown);
            root.RegisterCallback<NavigationCancelEvent>(IgnoreWhileTyping, TrickleDown.TrickleDown);
            sea = new UiKitGalleryBackdrop(previewCamera, glassBlurShader, root, settings);

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            content = scroll;
            scroll.style.width = 575f;
            scroll.style.maxWidth = Length.Percent(100f);
            scroll.style.flexShrink = 1f;
            root.Add(scroll);

            var controls = UiKit.Panel();
            var title = UiKit.Text("UI-кіт", UiTextRole.Title);
            controls.Add(title);
            var options = Row();
            controls.Add(options);
            var background = new UiButton(Backdrops[backdrop]);
            background.clicked += () =>
            {
                backdrop = (backdrop + 1) % Backdrops.Length;
                background.SetTitle(Backdrops[backdrop]);
                ApplyBackdrop();
            };
            Add(options, background);
            Add(options, new UiButton("Закрити", () =>
            {
#if UNITY_EDITOR
                UnityEditor.EditorApplication.isPlaying = false;
#else
                Application.Quit();
#endif
            }, surface: UiButtonSurface.Glass));
            if (sea.CanBlur)
            {
                var glass = Row();
                controls.Add(glass);
                var edge = new UiButton("Тонкий край");
                var blurredEdge = new UiButton("Край і розмиття");
                edge.clicked += () => SelectGlass(false);
                blurredEdge.clicked += () => SelectGlass(true);
                Add(glass, edge);
                Add(glass, blurredEdge);
                SelectGlass(false);

                void SelectGlass(bool blur)
                {
                    sea.SetBlur(blur);
                    edge.SetSelected(!blur);
                    blurredEdge.SetSelected(blur);
                }
            }
            var scaleControls = Row();
            scaleControls.style.alignItems = Align.Center;
            controls.Add(scaleControls);
            var smaller = new UiButton("−", compact: true);
            var larger = new UiButton("+", compact: true);
            var scaleLabel = UiKit.Text("");
            scaleLabel.style.minWidth = 125f;
            smaller.clicked += () => ChangeScale(-ScaleStep);
            larger.clicked += () => ChangeScale(ScaleStep);
            Add(scaleControls, smaller);
            Add(scaleControls, scaleLabel);
            Add(scaleControls, larger);
            AddWindow(controls, 0f);

            var status = UiKit.Panel(UiPanelRole.Hud);
            statusPanel = status;
            status.style.marginTop = UiTheme.Space;
            status.Add(UiKit.Text("Стан корабля", UiTextRole.Heading));
            AddStatus(status, UiIcon.Anchor, "На якорі", UiTone.Normal);
            AddStatus(status, UiIcon.Repair, "Такелаж справний", UiTone.Success);
            AddStatus(status, UiIcon.Leak, "Пробоїна · 2", UiTone.Warning);
            AddStatus(status, UiIcon.Fire, "Пожежа · потрібен екіпаж", UiTone.Danger);
            scroll.Add(status);

            var actions = UiKit.Panel();
            actions.Add(UiKit.Text("Боєприпаси", UiTextRole.Heading));
            var ammo = Row();
            actions.Add(ammo);
            UiButton current = null;
            var selection = UiKit.Text("", UiTextRole.Caption, UiTone.Accent);
            AddAmmo(UiIcon.RoundShot, "Ядра");
            AddAmmo(UiIcon.ChainShot, "Кніпелі");
            AddAmmo(UiIcon.Grapeshot, "Картеч");
            actions.Add(selection);
            var orders = Row();
            actions.Add(orders);
            var unavailable = new UiButton("Команда зайнята");
            unavailable.SetAvailable(false);
            Add(orders, unavailable);
            var repair = new UiButton("Ремонт", () => selection.text = "Наказ віддано · ремонт");
            Add(orders, UiKit.WithTooltip(repair, "Спрямувати команду на усунення пробоїн."));
            orders.style.marginBottom = 56f;
            actions.Add(UiKit.Text("Tab — фокус · Enter — вибір · наведіть на «Ремонт» для підказки.",
                UiTextRole.Caption, UiTone.Muted));
            AddWindow(actions, UiTheme.Space);

            var catalog = UiKit.Panel();
            catalog.Add(UiKit.Text("Іконки", UiTextRole.Heading));
            catalog.Add(UiKit.Text("Деталізована · силует", UiTextRole.Caption, UiTone.Muted));
            var icons = Row();
            catalog.Add(icons);
            AddIcon(UiIcon.Gun, "Гармата");
            AddIcon(UiIcon.RoundShot, "Ядра");
            AddIcon(UiIcon.ChainShot, "Кніпелі");
            AddIcon(UiIcon.Grapeshot, "Картеч");
            AddIcon(UiIcon.Crew, "Екіпаж");
            AddIcon(UiIcon.Fire, "Пожежа");
            AddIcon(UiIcon.Repair, "Ремонт");
            AddIcon(UiIcon.Anchor, "Якір");
            AddIcon(UiIcon.Leak, "Пробоїна");
            AddIcon(UiIcon.Drop, "Вода");
            AddIcon(UiIcon.Delete, "Видалити");
            AddWindow(catalog, UiTheme.Space);

            var dev = UiKit.Panel();
            dev.Add(UiKit.Text("Дев-панель", UiTextRole.Heading));
            dev.Add(UiKit.Text("Яскравість панелей", UiTextRole.Caption));
            var brightness = UiKit.Slider(0.5f, 3f, tuning[Tuning.PanelBrightness]);
            brightness.RegisterValueChangedCallback(evt => SetTuning(Tuning.PanelBrightness, evt.newValue));
            dev.Add(brightness);
            var frames = UiKit.Checkbox("Рамки іконок", tuning[Tuning.IconFrames] >= 0.5f);
            frames.RegisterValueChangedCallback(evt => SetTuning(Tuning.IconFrames, evt.newValue ? 1f : 0f));
            dev.Add(frames);
            AddWindow(dev, UiTheme.Space);

            ApplyBackdrop();
            ChangeScale(0);
            active = this;
            ApplyTuning();
            Debug.Log("[UI kit] Review scene ready");

            void AddWindow(VisualElement panel, float margin)
            {
                var window = new VisualElement { pickingMode = PickingMode.Ignore };
                window.style.marginTop = margin;
                sea.AddWindow(window);
                window.Add(panel);
                scroll.Add(window);
                glassPanels.Add(panel);
            }

            void ChangeScale(int delta)
            {
                scalePercent = Mathf.Clamp(scalePercent + delta, MinScale, MaxScale);
                settings.scale = scalePercent / 100f;
                sea.Update(settings.scale);
                scaleLabel.text = $"Масштаб {scalePercent}%";
                smaller.SetAvailable(scalePercent > MinScale);
                larger.SetAvailable(scalePercent < MaxScale);
            }

            void AddIcon(UiIcon icon, string name)
            {
                var cell = UiKit.Panel(UiPanelRole.Hud);
                cell.style.width = 92f;
                cell.style.alignItems = Align.Center;
                var variants = new VisualElement { pickingMode = PickingMode.Ignore };
                variants.style.flexDirection = FlexDirection.Row;
                variants.style.marginBottom = UiTheme.SmallSpace;
                var detail = UiKit.Icon(icon);
                detail.style.marginRight = UiTheme.Space;
                variants.Add(detail);
                variants.Add(UiKit.Icon(icon, UiTone.Normal));
                cell.Add(variants);
                var caption = UiKit.Text(name, UiTextRole.Caption);
                caption.style.whiteSpace = WhiteSpace.NoWrap;
                cell.Add(caption);
                Add(icons, cell);
                iconTiles.Add(cell);
            }

            void AddAmmo(UiIcon icon, string name)
            {
                var button = new UiButton(name, icon: icon);
                button.clicked += () => Select(button, name);
                Add(ammo, button);
                if (current == null) Select(button, name);
            }

            void Select(UiButton button, string name)
            {
                current?.SetSelected(false);
                current = button;
                current.SetSelected(true);
                selection.text = "Вибрано · " + name;
            }
        }

        void ApplyBackdrop()
        {
            if (previewCamera == null) return;
            previewCamera.transform.rotation = Quaternion.Euler(backdrop == 0 ? 26f : backdrop == 1 ? -16f : 8f, 0f, 0f);
            previewCamera.backgroundColor = backdrop == 2 ? new Color(0.89f, 0.91f, 0.94f)
                : new Color(0.49f, 0.65f, 0.81f);
        }

        void Update()
        {
            if (content == null) return;
            var mouse = Mouse.current;
            bool checkListClick = mouse != null && mouse.leftButton.wasPressedThisFrame &&
                CheckListPanel.Blocks(mouse.position.ReadValue());
            if (CheckList.Typing || checkListClick) keyboardBlockedThrough = Time.frameCount + 1;
            bool block = GalleryKeyboardBlocked;
            if (block) viewport.focusController?.focusedElement?.Blur();
            if (content.enabledSelf == block) content.SetEnabled(!block);
        }

        void LateUpdate() => sea?.Update(settings.scale);

        void ApplyTuning()
        {
            float brightness = tuning[Tuning.PanelBrightness];
            float opacity = tuning[Tuning.PanelOpacity];
            foreach (var panel in glassPanels)
            {
                panel.Fill(UiTheme.AdjustSurface(UiTheme.Window, brightness, opacity));
                UiKit.ApplyGlassEdge(panel, tuning[Tuning.EdgeStrength], tuning[Tuning.EdgeOpacity]);
            }
            var hudFill = UiTheme.AdjustSurface(UiTheme.Hud, brightness, UiTheme.Hud.a * opacity / UiTheme.Window.a);
            statusPanel.Fill(hudFill);
            foreach (var tile in iconTiles)
            {
                tile.Fill(hudFill);
                tile.Frame(UiTheme.BorderWidth, tuning[Tuning.IconFrames] > 0.5f ? UiTheme.Border : Color.clear);
            }
            viewport.Query<UiButton>().ForEach(button => button.SetSurface(tuning[Tuning.ButtonBrightness], tuning[Tuning.ButtonOpacity]));
        }

        bool GalleryKeyboardBlocked => CheckList.Typing || Time.frameCount <= keyboardBlockedThrough;

        void IgnoreWhileTyping(EventBase evt)
        {
            if (GalleryKeyboardBlocked) evt.StopImmediatePropagation();
        }

        static VisualElement Row()
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.style.flexDirection = FlexDirection.Row;
            row.style.flexWrap = Wrap.Wrap;
            row.style.marginTop = UiTheme.Space;
            return row;
        }

        static void Add(VisualElement row, VisualElement item)
        {
            item.style.marginRight = UiTheme.Space;
            item.style.marginBottom = UiTheme.SmallSpace;
            row.Add(item);
        }

        static void AddStatus(VisualElement panel, UiIcon icon, string text, UiTone tone)
        {
            var row = Row();
            row.style.alignItems = Align.Center;
            row.style.flexWrap = Wrap.NoWrap;
            var picture = UiKit.Icon(icon);
            picture.style.marginRight = UiTheme.Space;
            row.Add(picture);
            var label = UiKit.Text(text, UiTextRole.Body, tone);
            label.style.flexBasis = 0f;
            label.style.flexGrow = 1f;
            row.Add(label);
            panel.Add(row);
        }

        void OnDestroy()
        {
            if (active == this) active = null;
            sea?.Dispose();
            if (settings != null) Destroy(settings);
            if (theme != null) Destroy(theme);
            if (textSettings != null) Destroy(textSettings);
        }
    }
}
