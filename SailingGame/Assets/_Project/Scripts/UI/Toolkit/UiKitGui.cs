using System.Runtime.CompilerServices;
using UnityEngine;

namespace SailingGame.UI.Toolkit
{
    /// <summary>Applies the kit's visual styles to screens still using IMGUI input and layout.</summary>
    internal static class UiKitGui
    {
        static Texture2D normal, hover, pressed, disabled;
        static Texture2D input, inputFocus;
        static readonly ConditionalWeakTable<GUIStyle, GUIStyle> DisabledStyles = new();
        static GUIStyle scrollThumbHit;
        static GUIStyle sliderTrack, sliderThumb, checkboxMark, checkboxLabel;

        internal static GUIStyle Label(UiTextRole role, TextAnchor alignment = TextAnchor.UpperLeft,
            UiTone tone = UiTone.Normal, bool wrap = false)
        {
            var style = new GUIStyle
            {
                font = UiTheme.LegacyFont,
                fontSize = UiTheme.FontSize(role),
                fontStyle = role is UiTextRole.Heading or UiTextRole.Title ? FontStyle.Bold : FontStyle.Normal,
                alignment = alignment,
                wordWrap = wrap,
                padding = new RectOffset(2, 2, 1, 2),
            };
            style.normal.textColor = UiTheme.ColorFor(tone);
            return style;
        }

        internal static GUIStyle Button(TextAnchor alignment = TextAnchor.MiddleCenter, bool compact = false,
            UiButtonSurface surface = UiButtonSurface.Filled)
        {
            var style = Label(UiTextRole.Body, alignment);
            int space = Mathf.RoundToInt(UiTheme.Space);
            int x = compact ? UiTheme.CompactControlPaddingX : space;
            int y = compact ? UiTheme.CompactControlPaddingY : space;
            style.padding = new RectOffset(x, x, y, y);
            if (compact) style.fontSize = UiTheme.CompactControlFontSize;
            if (surface == UiButtonSurface.Transparent)
                style.normal.textColor = UiTheme.AdjustSurface(UiTheme.Text, 1f, UiTheme.TransparentButtonOpacity);
            else if (surface == UiButtonSurface.Filled)
            {
                normal ??= SurfaceTexture(UiTheme.Control);
                hover ??= SurfaceTexture(UiTheme.Hover);
                pressed ??= SurfaceTexture(UiTheme.Pressed);
                style.normal.background = normal;
                style.hover.background = style.focused.background = hover;
                style.active.background = pressed;
            }
            style.hover.textColor = style.active.textColor = style.focused.textColor = UiTheme.Text;
            return style;
        }

        internal static GUIStyle TextField(TextAnchor alignment = TextAnchor.MiddleLeft, bool compact = false)
        {
            input ??= InputTexture(UiTheme.Input, UiTheme.InputInset);
            inputFocus ??= InputTexture(UiTheme.InputFocus, UiTheme.InputInset);
            var style = Label(UiTextRole.Body, alignment);
            int x = compact ? UiTheme.CompactControlPaddingX : Mathf.RoundToInt(UiTheme.Space);
            int y = compact ? UiTheme.CompactControlPaddingY : Mathf.RoundToInt(UiTheme.SmallSpace);
            if (compact) style.fontSize = UiTheme.CompactControlFontSize;
            style.padding = new RectOffset(x, x, y, y);
            style.border = new RectOffset(0, 0, Mathf.RoundToInt(UiTheme.BorderWidth), 0);
            style.normal.background = style.hover.background = input;
            style.active.background = style.focused.background = inputFocus;
            style.hover.textColor = style.active.textColor = style.focused.textColor = UiTheme.Text;
            style.clipping = TextClipping.Clip;
            return style;
        }

        static Texture2D InputTexture(Color fill, Color inset)
        {
            var texture = new Texture2D(1, 2, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point,
            };
            texture.SetPixel(0, 0, fill);
            texture.SetPixel(0, 1, inset);
            texture.Apply(false, true);
            return texture;
        }

        internal static bool MenuButton(Rect rect, string label, GUIStyle style, bool selected = false, bool pad = true)
            => MenuButton(rect, new GUIContent(label), style, selected, pad);

        internal static bool GlassButton(Rect rect, GUIContent label, GUIStyle contentStyle, ref float hoverAmount)
        {
            if (Event.current.type == EventType.Repaint)
            {
                float target = GUI.enabled && rect.Contains(Event.current.mousePosition) ? 1f : 0f;
                hoverAmount = Mathf.MoveTowards(hoverAmount, target, Time.unscaledDeltaTime / UiTheme.TransitionSeconds);
                Fill(rect, UiTheme.GlassButtonFill(hoverAmount));
                Frame(rect, UiTheme.GlassButtonEdge(hoverAmount));
            }
            return GUI.Button(rect, label, contentStyle);
        }

        internal static bool MenuButton(Rect rect, GUIContent label, GUIStyle style, bool selected = false, bool pad = true)
        {
            if (!GUI.enabled)
            {
                if (pad) PadNav.Button(rect, GUIContent.none, GUIStyle.none);
                else GUI.Button(rect, GUIContent.none, GUIStyle.none);
                if (Event.current.type == EventType.Repaint)
                {
                    GUI.enabled = true;
                    DisabledStyles.GetValue(style, DisabledStyle).Draw(rect, label, false, false, false, false);
                    GUI.enabled = false;
                    if (selected) SelectionFrame(rect);
                }
                return false;
            }

            bool clicked = pad ? PadNav.Button(rect, label, style) : GUI.Button(rect, label, style);
            if (selected) SelectionFrame(rect);
            return clicked;
        }

        internal static void SelectionFrame(Rect rect) => Frame(rect, UiTheme.MenuSelectionColor(GUI.enabled));

        internal static bool DeleteButton(Rect rect, GUIStyle style, string tooltip = null, bool pad = true)
            => IconButton(rect, HudIcons.Trash, style, tooltip, pad);

        internal static bool IconButton(Rect rect, Texture2D icon, GUIStyle style, string tooltip, bool pad = true, Color? tint = null)
        {
            var label = tooltip == null ? GUIContent.none : new GUIContent("", tooltip);
            bool hit = pad ? MenuButton(rect, label, style) : GUI.Button(rect, label, style);
            if (Event.current.type != EventType.Repaint || icon == null) return hit;

            Color previous = GUI.color;
            GUI.color = GUI.enabled ? tint ?? UiTheme.Text : UiTheme.DisabledText;
            float size = Mathf.Min(UiTheme.IconSize, Mathf.Min(rect.width, rect.height));
            GUI.DrawTexture(new Rect(rect.center.x - size * 0.5f, rect.center.y - size * 0.5f, size, size), icon);
            GUI.color = previous;
            return hit;
        }

        static GUIStyle DisabledStyle(GUIStyle source)
        {
            var style = new GUIStyle(source);
            if (source.normal.background != null)
                style.normal.background = disabled ??= SurfaceTexture(UiTheme.Disabled);
            style.normal.textColor = UiTheme.DisabledText;
            return style;
        }

        static Texture2D SurfaceTexture(Color fill)
        {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point,
            };
            texture.SetPixel(0, 0, fill);
            texture.Apply(false, true);
            return texture;
        }

        internal static void Fill(Rect rect, Color color)
        {
            if (Event.current.type != EventType.Repaint) return;
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        internal static void Frame(Rect rect, Color color) =>
            Edges(rect, UiTheme.BorderWidth, color, color, color);

        internal static void Popup(Rect rect)
            => Fill(rect, UiTheme.AdjustSurface(UiTheme.Control, 1f, 1f));

        internal static float Slider(Rect rect, float value, float min, float max, bool pad = true)
        {
            if (sliderTrack == null)
            {
                sliderTrack = new GUIStyle { fixedHeight = UiTheme.SliderTrackHeight };
                sliderTrack.normal.background = SurfaceTexture(UiTheme.Control);
                sliderThumb = new GUIStyle { fixedWidth = UiTheme.SliderThumbWidth, fixedHeight = UiTheme.SliderThumbHeight };
                sliderThumb.normal.background = SurfaceTexture(UiTheme.ScrollThumb);
                sliderThumb.hover.background = sliderThumb.active.background = SurfaceTexture(UiTheme.Muted);
            }
            return pad ? PadNav.Slider(rect, value, min, max, sliderTrack, sliderThumb)
                : GUI.HorizontalSlider(rect, value, min, max, sliderTrack, sliderThumb);
        }

        internal static bool Checkbox(Rect rect, bool value, string label, bool pad = true)
            => Checkbox(rect, value, new GUIContent(label), pad);

        internal static bool Checkbox(Rect rect, bool value, GUIContent label, bool pad = true)
        {
            var inputLabel = string.IsNullOrEmpty(label.tooltip) ? GUIContent.none : new GUIContent("", label.tooltip);
            bool next = pad ? PadNav.Toggle(rect, value, inputLabel, GUIStyle.none)
                : GUI.Toggle(rect, value, inputLabel, GUIStyle.none);
            if (Event.current.type != EventType.Repaint) return next;

            checkboxLabel ??= new GUIStyle(Label(UiTextRole.Body, TextAnchor.MiddleLeft)) { fontSize = UiTheme.CompactControlFontSize };
            checkboxMark ??= Label(UiTextRole.Caption, TextAnchor.MiddleCenter);
            float size = UiTheme.CheckboxSize;
            var box = new Rect(rect.x + UiTheme.SmallSpace, rect.center.y - size * 0.5f, size, size);
            bool hover = (pad && PadNav.LastFocused) || rect.Contains(Event.current.mousePosition);
            Fill(box, !GUI.enabled ? UiTheme.Disabled : hover ? UiTheme.Hover : UiTheme.Control);
            Color previous = GUI.color;
            if (!GUI.enabled) GUI.color = UiTheme.DisabledText;
            if (next) GUI.Label(box, "✓", checkboxMark);
            float left = box.xMax + UiTheme.SmallSpace;
            GUI.Label(new Rect(left, rect.y, rect.xMax - left, rect.height), label, checkboxLabel);
            GUI.color = previous;
            return next;
        }

        internal static void GlassPanel(Rect rect)
        {
            var backdrop = UiKitGlassBackdrop.Active;
            DrawGlass(rect, backdrop?.Texture, backdrop?.Opacity ?? 0f);
        }

        internal static void Panel(Rect rect) => DrawGlass(rect, null, 0f);

        internal static void HudPanel(Rect rect)
        {
            Fill(rect, UiTheme.Hud);
            Frame(rect, UiTheme.Border);
        }

        static void DrawGlass(Rect rect, Texture backdrop, float backdropOpacity)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (backdrop != null && backdropOpacity > 0f)
            {
                var topLeft = GUI.matrix.MultiplyPoint3x4(new Vector3(rect.xMin, rect.yMin));
                var bottomRight = GUI.matrix.MultiplyPoint3x4(new Vector3(rect.xMax, rect.yMax));
                var uv = new Rect(topLeft.x / Screen.width, 1f - bottomRight.y / Screen.height,
                    (bottomRight.x - topLeft.x) / Screen.width, (bottomRight.y - topLeft.y) / Screen.height);
                Color previous = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, backdropOpacity);
                GUI.DrawTextureWithTexCoords(rect, backdrop, uv);
                GUI.color = previous;
            }
            Fill(rect, UiTheme.Window);
            var top = UiTheme.GlassTopEdge;
            var side = UiTheme.GlassSideEdge;
            var bottom = UiTheme.GlassBottomEdge;
            top.a = side.a = bottom.a = UiTheme.GlassEdgeOpacity;
            Edges(rect, UiTheme.GlassEdgeWidth, top, side, bottom);
        }

        internal static float Scrollbar(Rect view, float scroll, float contentHeight)
        {
            float range = contentHeight - view.height;
            if (range <= 0f) return 0f;
            if (view.height <= 0f) return Mathf.Clamp(scroll, 0f, range);

            var hit = new Rect(view.xMax - UiTheme.ScrollbarWidth, view.y, UiTheme.ScrollbarWidth, view.height);
            float height = ScrollThumbHeight(view.height, contentHeight);
            scrollThumbHit ??= new GUIStyle { fixedWidth = UiTheme.ScrollbarWidth };
            scrollThumbHit.fixedHeight = height;
            scroll = GUI.VerticalSlider(hit, Mathf.Clamp(scroll, 0f, range), 0f, range, GUIStyle.none, scrollThumbHit);
            DrawScrollbar(view, scroll / range, height, hit.Contains(Event.current.mousePosition));
            return scroll;
        }

        /// <summary>Uses the kit's vertical scrollbar with IMGUI's clipping and scroll-wheel input.</summary>
        internal static Vector2 BeginVerticalScrollView(Rect view, Vector2 scroll, Rect content)
        {
            scroll.y = Scrollbar(view, scroll.y, content.height);
            return GUI.BeginScrollView(view, scroll, content, false, false, GUIStyle.none, GUIStyle.none);
        }

        internal static void ScrollHint(Rect view, float scroll, float contentHeight)
        {
            float range = contentHeight - view.height;
            if (range <= 0f) return;
            DrawScrollbar(view, scroll / range, ScrollThumbHeight(view.height, contentHeight), hovered: false);
        }

        static void DrawScrollbar(Rect view, float progress, float height, bool hovered)
        {
            float width = UiTheme.ScrollTrackWidth;
            float inset = UiTheme.BorderWidth;
            var track = new Rect(view.xMax - width, view.y, width, view.height);
            float thumbY = track.y + Mathf.Clamp01(progress) * (track.height - height);
            var thumb = new Rect(track.x + inset, thumbY + inset, width - 2f * inset, Mathf.Max(0f, height - 2f * inset));
            Fill(track, UiTheme.ScrollTrack);
            Fill(thumb, hovered ? UiTheme.Muted : UiTheme.ScrollThumb);
        }

        static float ScrollThumbHeight(float viewHeight, float contentHeight)
            => Mathf.Min(viewHeight, Mathf.Max(UiTheme.ScrollThumbMin, viewHeight * viewHeight / contentHeight));

        static void Edges(Rect rect, float width, Color top, Color side, Color bottom)
        {
            Fill(new Rect(rect.x, rect.y, rect.width, width), top);
            Fill(new Rect(rect.x, rect.yMax - width, rect.width, width), bottom);
            Fill(new Rect(rect.x, rect.y + width, width, rect.height - 2f * width), side);
            Fill(new Rect(rect.xMax - width, rect.y + width, width, rect.height - 2f * width), side);
        }
    }
}
