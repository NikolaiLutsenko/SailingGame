using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace SailingGame.UI.Toolkit
{
    public enum UiTone { Normal, Muted, Accent, Warning, Danger, Success }
    public enum UiTextRole { Caption, Body, Heading, Title }
    public enum UiPanelRole { Window, Hud, Tooltip }
    public enum UiButtonSurface { Filled, Transparent, Glass }

    /// <summary>Shared visual values for game UI. Scene layout and world art belong to their owners.</summary>
    public static class UiTheme
    {
        public static readonly Color Text = new Color32(242, 239, 230, 255);
        public static readonly Color Muted = new Color32(181, 185, 192, 255);
        public static readonly Color Accent = new Color32(255, 219, 38, 255);
        public static readonly Color Warning = new Color32(255, 171, 91, 255);
        public static readonly Color Danger = new Color32(255, 117, 105, 255);
        public static readonly Color Success = new Color32(137, 215, 152, 255);
        public static readonly Color Window = new Color(24f / 255f, 29f / 255f, 36f / 255f, 0.7f);
        internal const float TransparentButtonOpacity = 0.72f;
        internal static readonly Color GlassButton = new Color32(33, 42, 54, 130);
        internal static readonly Color GlassButtonHover = new Color32(58, 73, 91, 192);
        public static readonly Color Hud = new Color32(10, 14, 19, 198);
        public static readonly Color Tooltip = new Color32(15, 18, 23, 250);
        internal static readonly Color PanelSection = AdjustSurface(Window, 1f, 0.45f);
        internal static readonly Color ModalShade = new Color32(10, 14, 19, 153);
        public static readonly Color Border = new Color32(205, 213, 227, 70);
        public static readonly Color GlassTopEdge = new Color32(53, 61, 73, 165);
        public static readonly Color GlassSideEdge = new Color32(35, 41, 50, 155);
        public static readonly Color GlassBottomEdge = new Color32(17, 21, 28, 165);
        internal static readonly Color Control = new Color32(45, 54, 66, 245);
        internal static readonly Color Input = new Color32(19, 25, 34, 255);
        internal static readonly Color InputFocus = new Color32(26, 35, 47, 255);
        internal static readonly Color InputInset = new Color32(10, 14, 20, 255);
        internal static readonly Color SelectionEdge = Color.white;
        internal static readonly Color MenuSelectionEdge = new Color(1f, 0.8f, 0.36f);
        internal static readonly Color Hover = new Color32(59, 71, 87, 250);
        internal static readonly Color Pressed = new Color32(38, 46, 57, 255);
        internal static readonly Color Disabled = new Color32(38, 43, 52, 245);
        internal static readonly Color DisabledText = new Color32(176, 182, 191, 255);
        internal static readonly Color ScrollTrack = new Color32(22, 26, 33, 220);
        internal static readonly Color ScrollThumb = new Color32(117, 127, 142, 255);
        internal static readonly Color DataPlayer = new Color32(158, 209, 255, 255);
        internal static readonly Color DataOpponent = new Color32(255, 156, 138, 255);
        internal static readonly Color DataDivider = new Color32(205, 213, 227, 24);

        public const float BorderWidth = 1f;
        public const float GlassEdgeWidth = 1.25f;
        public const float GlassEdgeOpacity = 0.4f;
        public const float SmallSpace = 4f;
        public const float Space = 8f;
        public const float PanelPadding = 16f;
        public const float SectionSpace = 24f;
        public const float ControlHeight = 38f;
        public const float CompactControlHeight = 28f;
        internal const int CompactControlFontSize = 14;
        internal const int CompactControlPaddingX = 4;
        internal const int CompactControlPaddingY = 2;
        public const float IconSize = 24f;
        public const float TooltipWidth = 248f;
        public const float GlassBlurRadius = 6f;
        public const float TransitionSeconds = 0.12f;
        internal const float ScrollbarWidth = 14f;
        internal const float ScrollTrackWidth = 8f;
        internal const float ScrollThumbMin = 20f;
        internal const int SliderTrackHeight = 4;
        internal const int SliderThumbWidth = 10;
        internal const int SliderThumbHeight = 14;
        internal const int CheckboxSize = 16;

        internal static Color AdjustSurface(Color color, float brightness, float opacity)
        {
            return new Color(Mathf.Clamp01(color.r * brightness), Mathf.Clamp01(color.g * brightness),
                Mathf.Clamp01(color.b * brightness), Mathf.Clamp01(opacity));
        }

        internal static Color MenuSelectionColor(bool enabled) =>
            AdjustSurface(MenuSelectionEdge, 1f, enabled ? 1f : 0.45f);

        internal static Color GlassButtonFill(float hover) => Color.Lerp(GlassButton, GlassButtonHover, hover);
        internal static Color GlassButtonEdge(float hover) => Color.Lerp(Border, Muted, hover * 0.45f);

        internal static Color ButtonFill(bool enabled, bool pressed, bool hovered) =>
            !enabled ? Disabled : pressed ? Pressed : hovered ? Hover : Control;

        internal static readonly Color CartographicScaleLight = new Color(0.8f, 0.7f, 0.5f);
        internal const float CartographicScalePaperOpacity = 0.85f;

        static Font legacyFont;
        static FontAsset sdfFont;
        internal static readonly CartographicFont CareerLandFont = new("GreatVibes-Regular");
        internal static readonly CartographicFont CareerPortFont = new("MarckScript-Regular");

        /// <summary>Uses the same typeface for map labels and measuring their collision bounds.</summary>
        internal sealed class CartographicFont
        {
            readonly string resource;
            Font font;
            StyleFontDefinition style;
            bool loaded;

            internal CartographicFont(string resource) => this.resource = resource;

            void EnsureLoaded()
            {
                if (loaded) return;
                loaded = true;
                font = Resources.Load<Font>("Fonts/" + resource);
                var sdf = font != null ? FontAsset.CreateFontAsset(font) : null;
                if (sdf != null)
                {
                    sdf.hideFlags = HideFlags.DontSave;
                    style = new StyleFontDefinition(FontDefinition.FromSDFFont(sdf));
                }
                else
                {
                    Debug.LogWarning($"[Career] no font {resource}: the map's names in the HUD's");
                    font = null;
                    style = HudRoot.Font;
                }
            }

            internal void Apply(Label label)
            {
                EnsureLoaded();
                label.style.unityFontDefinition = style;
            }

            internal float Width(string text, int size)
            {
                EnsureLoaded();
                if (font == null) return Ui.TextWidth(text, size, false);
                font.RequestCharactersInTexture(text, size);
                float width = 0f;
                foreach (char character in text)
                    width += font.GetCharacterInfo(character, out CharacterInfo glyph, size) ? glyph.advance : size * 0.5f;
                return width;
            }
        }

        public static Font LegacyFont => legacyFont ??= Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        public static StyleFontDefinition Font
        {
            get
            {
                if (sdfFont == null)
                {
                    var legacy = LegacyFont;
                    sdfFont = legacy != null ? FontAsset.CreateFontAsset(legacy) : null;
                    if (sdfFont == null) sdfFont = FontAsset.CreateFontAsset("Arial", "Regular");
                    if (sdfFont != null) sdfFont.hideFlags = HideFlags.DontSave;
                }
                return sdfFont != null ? new StyleFontDefinition(FontDefinition.FromSDFFont(sdfFont))
                    : new StyleFontDefinition(FontDefinition.FromFont(LegacyFont));
            }
        }

        public static Color ColorFor(UiTone tone) => tone switch
        {
            UiTone.Muted => Muted,
            UiTone.Accent => Accent,
            UiTone.Warning => Warning,
            UiTone.Danger => Danger,
            UiTone.Success => Success,
            _ => Text,
        };

        public static int FontSize(UiTextRole role) => role switch
        {
            UiTextRole.Caption => 13,
            UiTextRole.Heading => 20,
            UiTextRole.Title => 30,
            _ => 16,
        };
    }
}
