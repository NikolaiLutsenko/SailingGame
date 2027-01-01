using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace SailingGame.UI.Toolkit
{
    public static class UiKit
    {
        internal static void SelectionFrame(VisualElement element, bool shown) =>
            element.Frame(UiTheme.BorderWidth, shown ? UiTheme.SelectionEdge : Color.clear);

        internal static void CartographicLighting(Image layer, Texture texture, Color tint)
        {
            layer.Picture(texture);
            layer.Fill(tint);
        }

        internal static void CartographicScale(HudShape shape, Label label, Rect bar, float scale, float kilometres,
            Color paper, Color ink)
        {
            shape.Fill(bar.x - 14f * scale, bar.y - 34f * scale, bar.width + 28f * scale, 54f * scale,
                UiTheme.AdjustSurface(paper, 1f, UiTheme.CartographicScalePaperOpacity));
            for (int quarter = 0; quarter < 4; quarter++)
                shape.Fill(bar.x + bar.width * quarter / 4f, bar.y, bar.width / 4f, bar.height,
                    quarter % 2 == 0 ? ink : UiTheme.CartographicScaleLight);
            label.Set($"{kilometres:0} км", ink);
            label.Place(bar.x - 20f * scale, bar.y - 30f * scale, bar.width + 40f * scale, 28f * scale);
        }

        public static VisualElement Panel(UiPanelRole role = UiPanelRole.Window)
        {
            var panel = new VisualElement { pickingMode = PickingMode.Ignore };
            panel.style.backgroundColor = role switch
            {
                UiPanelRole.Hud => UiTheme.Hud,
                UiPanelRole.Tooltip => UiTheme.Tooltip,
                _ => UiTheme.Window,
            };
            Padding(panel, role == UiPanelRole.Window ? UiTheme.PanelPadding : UiTheme.Space);
            if (role == UiPanelRole.Window)
            {
                panel.Frame(UiTheme.GlassEdgeWidth, UiTheme.GlassSideEdge);
                ApplyGlassEdge(panel, 1f, UiTheme.GlassEdgeOpacity);
            }
            else panel.Frame(UiTheme.BorderWidth, UiTheme.Border);
            return panel;
        }

        public static Slider Slider(float min, float max, float value)
        {
            var slider = new Slider(min, max) { value = value };
            slider.style.minHeight = UiTheme.CompactControlHeight;
            slider.style.marginLeft = slider.style.marginRight = 0f;
            var track = slider.Q(className: UnityEngine.UIElements.Slider.trackerUssClassName);
            track.style.height = UiTheme.SliderTrackHeight;
            track.style.backgroundImage = StyleKeyword.None;
            track.Fill(UiTheme.Control);
            track.Round(0f);
            var thumb = slider.Q(className: UnityEngine.UIElements.Slider.draggerUssClassName);
            thumb.style.width = UiTheme.SliderThumbWidth;
            thumb.style.height = UiTheme.SliderThumbHeight;
            thumb.style.backgroundImage = StyleKeyword.None;
            thumb.Fill(UiTheme.ScrollThumb);
            thumb.Round(0f);
            return slider;
        }

        public static Toggle Checkbox(string title, bool value)
        {
            var toggle = new Toggle { text = title, value = value };
            toggle.style.unityFontDefinition = UiTheme.Font;
            toggle.style.fontSize = UiTheme.CompactControlFontSize;
            toggle.style.color = UiTheme.Text;
            toggle.style.minHeight = UiTheme.CompactControlHeight;
            var checkmark = toggle.Q(className: Toggle.checkmarkUssClassName);
            checkmark.style.width = UiTheme.CheckboxSize;
            checkmark.style.height = UiTheme.CheckboxSize;
            checkmark.style.unityBackgroundImageTintColor = UiTheme.Text;
            checkmark.Fill(UiTheme.Control);
            checkmark.Round(0f);
            return toggle;
        }

        internal static void ApplyGlassEdge(VisualElement panel, float strength, float opacity)
        {
            var style = panel.style;
            var side = UiTheme.GlassSideEdge;
            var edge = new Color(side.r, side.g, side.b, opacity);
            style.borderLeftColor = style.borderRightColor = edge;
            style.borderTopColor = EdgeColor(side, UiTheme.GlassTopEdge);
            style.borderBottomColor = EdgeColor(side, UiTheme.GlassBottomEdge);

            Color EdgeColor(Color neutral, Color tone)
            {
                var color = Color.LerpUnclamped(neutral, tone, strength);
                return UiTheme.AdjustSurface(color, 1f, opacity);
            }
        }

        public static Label Text(string text, UiTextRole role = UiTextRole.Body, UiTone tone = UiTone.Normal)
        {
            var label = new Label(text) { pickingMode = PickingMode.Ignore };
            label.style.color = UiTheme.ColorFor(tone);
            label.style.unityFontDefinition = UiTheme.Font;
            label.style.fontSize = UiTheme.FontSize(role);
            label.style.unityFontStyleAndWeight = role is UiTextRole.Title or UiTextRole.Heading ? FontStyle.Bold : FontStyle.Normal;
            label.style.whiteSpace = WhiteSpace.Normal;
            Padding(label, 0f);
            label.style.marginLeft = label.style.marginRight = label.style.marginTop = label.style.marginBottom = 0f;
            return label;
        }

        public static Image Icon(UiIcon icon, UiTone? tone = null)
        {
            var image = new Image
            {
                pickingMode = PickingMode.Ignore,
                scaleMode = ScaleMode.ScaleToFit,
                tintColor = tone.HasValue ? UiTheme.ColorFor(tone.Value) : Color.white,
            };
            HudIcons.SetVector(image, icon, silhouette: tone.HasValue);
            image.style.width = image.style.height = UiTheme.IconSize;
            image.style.flexShrink = 0f;
            return image;
        }

        /// <summary>Places the tooltip under its trigger in a relative container. Keep the container clear of clipping edges.</summary>
        public static VisualElement WithTooltip(VisualElement trigger, string description)
        {
            var container = new VisualElement { pickingMode = PickingMode.Ignore };
            container.Add(trigger);
            var tip = Panel(UiPanelRole.Tooltip);
            tip.style.position = Position.Absolute;
            tip.style.left = 0f;
            tip.style.width = UiTheme.TooltipWidth;
            tip.style.top = Length.Percent(100f);
            tip.style.marginTop = UiTheme.SmallSpace;
            tip.Add(Text(description, UiTextRole.Caption));
            container.Add(tip);

            tip.style.visibility = Visibility.Hidden;
            tip.style.opacity = 0f;
            Transition(tip, "opacity");
            bool pointer = false, focus = false;
            void Refresh()
            {
                bool visible = pointer || focus;
                tip.style.visibility = visible ? Visibility.Visible : Visibility.Hidden;
                tip.style.opacity = visible ? 1f : 0f;
            }

            trigger.RegisterCallback<PointerEnterEvent>(_ => { pointer = true; Refresh(); });
            trigger.RegisterCallback<PointerLeaveEvent>(_ => { pointer = false; Refresh(); });
            trigger.RegisterCallback<FocusInEvent>(_ => { focus = true; Refresh(); });
            trigger.RegisterCallback<FocusOutEvent>(_ => { focus = false; Refresh(); });
            return container;
        }

        internal static void Padding(VisualElement element, float amount)
        {
            var style = element.style;
            style.paddingLeft = style.paddingRight = style.paddingTop = style.paddingBottom = amount;
        }

        internal static void Transition(VisualElement element, string property)
        {
            element.style.transitionProperty = new List<StylePropertyName> { new StylePropertyName(property) };
            element.style.transitionDuration = new List<TimeValue> { new TimeValue(UiTheme.TransitionSeconds) };
        }
    }

    public sealed class UiButton : Button
    {
        bool hovered, focused, pointerFocus, pressed, selected;
        readonly VisualElement focusMark;
        readonly bool compact;
        readonly UiButtonSurface surface;
        readonly Image iconPicture;
        float brightness = 1f, opacity = UiTheme.Control.a;

        public UiButton(string title, Action action = null, UiIcon? icon = null, bool compact = false,
            UiButtonSurface surface = UiButtonSurface.Filled) : base(action)
        {
            this.compact = compact;
            this.surface = surface;
            style.unityFontDefinition = UiTheme.Font;
            style.fontSize = compact ? UiTheme.CompactControlFontSize : UiTheme.FontSize(UiTextRole.Body);
            float controlHeight = compact ? UiTheme.CompactControlHeight : UiTheme.ControlHeight;
            style.minHeight = controlHeight;
            style.unityTextAlign = TextAnchor.MiddleCenter;
            style.whiteSpace = WhiteSpace.NoWrap;
            style.flexShrink = 0f;
            style.marginLeft = style.marginRight = style.marginTop = style.marginBottom = 0f;
            style.backgroundImage = StyleKeyword.None;
            UiKit.Padding(this, UiTheme.Space);
            if (compact)
            {
                style.paddingLeft = style.paddingRight = UiTheme.CompactControlPaddingX;
                style.paddingTop = style.paddingBottom = UiTheme.CompactControlPaddingY;
            }
            UiKit.Transition(this, "background-color");
            if (surface == UiButtonSurface.Glass)
                style.transitionProperty = new List<StylePropertyName> { new StylePropertyName("background-color"),
                    new StylePropertyName("border-top-color"), new StylePropertyName("border-right-color"),
                    new StylePropertyName("border-bottom-color"), new StylePropertyName("border-left-color") };
            focusMark = Ui.Box(this, UiTheme.Muted);
            focusMark.style.left = focusMark.style.right = UiTheme.Space;
            focusMark.style.bottom = UiTheme.SmallSpace;
            focusMark.style.height = UiTheme.BorderWidth;
            if (icon.HasValue)
            {
                iconPicture = UiKit.Icon(icon.Value);
                iconPicture.style.position = Position.Absolute;
                iconPicture.style.top = UiTheme.Space;
                iconPicture.style.left = Length.Percent(50f);
                iconPicture.style.translate = new Translate(-UiTheme.IconSize / 2f, 0f);
                Add(iconPicture);
                style.paddingTop = UiTheme.Space + UiTheme.IconSize + UiTheme.SmallSpace;
                style.minHeight = controlHeight + UiTheme.IconSize + UiTheme.SmallSpace;
            }

            RegisterCallback<PointerEnterEvent>(_ => { hovered = true; Refresh(); });
            RegisterCallback<PointerLeaveEvent>(_ => { hovered = false; Refresh(); });
            RegisterCallback<FocusInEvent>(_ => { focused = true; Refresh(); });
            RegisterCallback<FocusOutEvent>(_ => { focused = false; pointerFocus = false; Refresh(); });
            RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                pointerFocus = true;
                SetPressed(true);
            }, TrickleDown.TrickleDown);
            RegisterCallback<PointerUpEvent>(_ => SetPressed(false), TrickleDown.TrickleDown);
            RegisterCallback<PointerCaptureOutEvent>(_ => SetPressed(false));
            SetTitle(title);
            Refresh();
        }

        public void SetTitle(string title)
        {
            text = title;
            int fontSize = compact ? UiTheme.CompactControlFontSize : UiTheme.FontSize(UiTextRole.Body);
            float textWidth = Ui.TextWidth(title, fontSize, false);
            float padding = compact ? 2f * UiTheme.CompactControlPaddingX : 3f * UiTheme.Space;
            style.minWidth = Mathf.Max(UiTheme.IconSize, textWidth) + padding + 4f * UiTheme.BorderWidth;
        }

        public void SetSelected(bool value)
        {
            selected = value;
            Refresh();
        }

        public void SetAvailable(bool available)
        {
            SetEnabled(available);
            if (!available) pressed = false;
            Refresh();
        }

        internal void SetSurface(float brightness, float opacity)
        {
            this.brightness = brightness;
            this.opacity = opacity;
            Refresh();
        }

        void SetPressed(bool value)
        {
            pressed = value;
            Refresh();
        }

        void Refresh()
        {
            bool enabled = enabledInHierarchy;
            var background = UiTheme.ButtonFill(enabled, pressed && hovered, hovered);
            bool transparent = surface == UiButtonSurface.Transparent;
            bool glass = surface == UiButtonSurface.Glass;
            if (glass && enabled) background = pressed && hovered ? UiTheme.Pressed
                : UiTheme.GlassButtonFill(hovered ? 1f : 0f);
            this.Fill(transparent ? Color.clear : UiTheme.AdjustSurface(background, brightness, background.a * opacity / UiTheme.Control.a));
            this.Round(0f);
            this.Frame(UiTheme.BorderWidth, selected ? UiTheme.MenuSelectionColor(enabled)
                : glass ? UiTheme.GlassButtonEdge(enabled && hovered ? 1f : 0f) : Color.clear);
            focusMark.Show(enabled && focused && !pointerFocus && !selected);
            float alpha = transparent && enabled && !hovered && !focused ? UiTheme.TransparentButtonOpacity : 1f;
            style.color = enabled ? UiTheme.AdjustSurface(UiTheme.Text, 1f, alpha) : UiTheme.DisabledText;
            if (transparent && iconPicture != null)
                iconPicture.tintColor = UiTheme.AdjustSurface(Color.white, 1f, alpha);
        }
    }
}
