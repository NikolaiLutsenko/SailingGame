using UnityEngine;
using UnityEngine.UIElements;

namespace SailingGame.UI.Toolkit
{
    /// <summary>
    /// #293. Making and setting the HUD's elements in the GUI's terms: rectangles in screen px (y down), colours as picked
    /// (sRGB), the GUI's text anchors. The setters write only what changed (UI Toolkit's own setters skip an equal value,
    /// these skip it before a style is touched at all), so calling them every frame costs nothing while nothing changes.
    /// </summary>
    public static class Ui
    {
        // ------------------------------------------------------------------ making

        /// <summary>A plain absolute element (a box, a container), not taking the mouse.</summary>
        public static VisualElement Box(VisualElement parent, Color? fill = null, string name = null)
        {
            var e = new VisualElement { name = name, pickingMode = PickingMode.Ignore };
            e.style.position = Position.Absolute;
            if (fill.HasValue) e.style.backgroundColor = fill.Value;
            parent?.Add(e);
            return e;
        }

        /// <summary>A text, absolute, in the GUI label's ways: no wrap, the label's padding (2, 2, 1, 2), the anchor given.</summary>
        public static Label Text(VisualElement parent, int size, bool bold = false, TextAnchor anchor = TextAnchor.UpperLeft, string name = null)
        {
            var l = new Label { name = name, pickingMode = PickingMode.Ignore };
            var s = l.style;
            s.position = Position.Absolute;
            s.fontSize = size;
            s.unityFontStyleAndWeight = bold ? FontStyle.Bold : FontStyle.Normal;
            s.unityTextAlign = anchor;
            s.whiteSpace = WhiteSpace.NoWrap;
            s.overflow = Overflow.Visible;
            s.paddingLeft = 2f; s.paddingRight = 2f; s.paddingTop = 1f; s.paddingBottom = 2f;
            s.marginLeft = 0f; s.marginRight = 0f; s.marginTop = 0f; s.marginBottom = 0f;
            s.unityFontDefinition = HudRoot.Font;
            parent?.Add(l);
            return l;
        }

        /// <summary>A picture, absolute, tinted, fitted to its rectangle as given.</summary>
        public static Image Picture(VisualElement parent, Texture texture, ScaleMode mode = ScaleMode.StretchToFill, string name = null)
        {
            var i = new Image { name = name, image = texture, scaleMode = mode, pickingMode = PickingMode.Ignore };
            i.style.position = Position.Absolute;
            parent?.Add(i);
            return i;
        }

        /// <summary>The text's own shadow (or none): an offset, px, and its colour.</summary>
        public static void Shadow(this Label l, float offset, Color color)
        {
            var now = l.style.textShadow.value;
            if (offset <= 0f || color.a <= 0f)
            {
                if (now.color.a > 0f) l.style.textShadow = new TextShadow();
                return;
            }
            var want = new TextShadow { offset = new Vector2(offset, offset), blurRadius = 0f, color = color };
            if (now.offset != want.offset || now.color != want.color || now.blurRadius != 0f) l.style.textShadow = want;
        }

        /// <summary>A dark edge all round the text (as the eight copies the GUI drew under it), px.</summary>
        public static void Outline(this Label l, float width, Color color)
        {
            if (l.style.unityTextOutlineWidth.value != width) l.style.unityTextOutlineWidth = width;
            if (l.style.unityTextOutlineColor.value != color) l.style.unityTextOutlineColor = color;
        }

        // ------------------------------------------------------------------ setting

        /// <summary>Place and size, px of the screen (or of the parent), y down.</summary>
        public static void Place(this VisualElement e, Rect r)
        {
            var s = e.style;
            if (s.left.value.value != r.x || s.left.keyword != StyleKeyword.Undefined) s.left = r.x;
            if (s.top.value.value != r.y || s.top.keyword != StyleKeyword.Undefined) s.top = r.y;
            if (s.width.value.value != r.width || s.width.keyword != StyleKeyword.Undefined) s.width = r.width;
            if (s.height.value.value != r.height || s.height.keyword != StyleKeyword.Undefined) s.height = r.height;
        }

        public static void Place(this VisualElement e, float x, float y, float w, float h) => Place(e, new Rect(x, y, w, h));

        /// <summary>
        /// The same for what moves every frame (follows a ship, a mark, the cursor): its size set (laid out only when the
        /// size changes), its place by translate from the corner — moving it needs no new layout.
        /// </summary>
        public static void PlaceMoving(this VisualElement e, Rect r)
        {
            var s = e.style;
            if (s.left.keyword != StyleKeyword.Undefined || s.left.value.value != 0f) s.left = 0f;
            if (s.top.keyword != StyleKeyword.Undefined || s.top.value.value != 0f) s.top = 0f;
            if (s.width.value.value != r.width || s.width.keyword != StyleKeyword.Undefined) s.width = r.width;
            if (s.height.value.value != r.height || s.height.keyword != StyleKeyword.Undefined) s.height = r.height;
            Move(e, r.x, r.y);
        }

        /// <summary>Moved by <paramref name="x"/>, <paramref name="y"/> px from where its layout puts it: no new layout (for what follows a ship or the cursor).</summary>
        public static void Move(this VisualElement e, float x, float y)
        {
            var t = e.style.translate.value;
            if (t.x.value == x && t.y.value == y && e.style.translate.keyword == StyleKeyword.Undefined) return;
            e.style.translate = new Translate(x, y);
        }

        public static void Show(this VisualElement e, bool shown)
        {
            var d = shown ? DisplayStyle.Flex : DisplayStyle.None;
            if (e.style.display.value != d || e.style.display.keyword != StyleKeyword.Undefined) e.style.display = d;
        }

        public static void Fill(this VisualElement e, Color c)
        {
            if (e.style.backgroundColor.value != c || e.style.backgroundColor.keyword != StyleKeyword.Undefined) e.style.backgroundColor = c;
        }

        /// <summary>A frame inside the element's edge, <paramref name="width"/> px (0: none).</summary>
        public static void Frame(this VisualElement e, float width, Color c)
        {
            var s = e.style;
            if (s.borderLeftWidth.value != width) { s.borderLeftWidth = width; s.borderRightWidth = width; s.borderTopWidth = width; s.borderBottomWidth = width; }
            if (s.borderLeftColor.value != c) { s.borderLeftColor = c; s.borderRightColor = c; s.borderTopColor = c; s.borderBottomColor = c; }
        }

        public static void Round(this VisualElement e, float radius)
        {
            var s = e.style;
            if (s.borderTopLeftRadius.value.value == radius) return;
            s.borderTopLeftRadius = radius; s.borderTopRightRadius = radius; s.borderBottomLeftRadius = radius; s.borderBottomRightRadius = radius;
        }

        public static void Set(this Label l, string text, Color color)
        {
            if (l.text != text) l.text = text;
            if (l.style.color.value != color || l.style.color.keyword != StyleKeyword.Undefined) l.style.color = color;
        }

        public static void Size(this Label l, int size)
        {
            if (l.style.fontSize.value.value != size) l.style.fontSize = size;
        }

        public static void Anchor(this Label l, TextAnchor anchor)
        {
            if (l.style.unityTextAlign.value != anchor || l.style.unityTextAlign.keyword != StyleKeyword.Undefined) l.style.unityTextAlign = anchor;
        }

        public static void Tint(this Image i, Color c)
        {
            if (i.tintColor != c) i.tintColor = c;
        }

        public static void Picture(this Image i, Texture t)
        {
            if (i.image != t) i.image = t;
        }

        static Font measureFont;

        /// <summary>
        /// The width a text takes at that size, px, with the label's padding (as the GUI's CalcSize): the advances of its
        /// letters in the GUI's own font (the HUD's font is made from it), so it is known at once, before UI Toolkit has
        /// laid the text out, and outside any OnGUI. Where the width only places neighbours, let a row of elements
        /// (flexDirection Row) lay them out instead.
        /// </summary>
        public static float TextWidth(string text, int size, bool bold)
        {
            if (string.IsNullOrEmpty(text)) return 4f;
            measureFont ??= Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (measureFont == null) return 4f + text.Length * size * 0.55f;
            var style = bold ? FontStyle.Bold : FontStyle.Normal;
            measureFont.RequestCharactersInTexture(text, size, style);
            float w = 0f;
            foreach (char c in text)
                w += measureFont.GetCharacterInfo(c, out CharacterInfo info, size, style) ? info.advance : size * 0.55f;
            return w + 4f;
        }

        /// <summary>A label that takes its place in its parent's row (not absolute), as wide as its text.</summary>
        public static Label InRow(this Label l)
        {
            l.style.position = Position.Relative;
            return l;
        }

        /// <summary>A row: its children side by side, from the left (or packed to the right), their bottoms on one line.</summary>
        public static VisualElement Row(VisualElement parent, bool right = false, string name = null)
        {
            var e = Box(parent, null, name);
            e.style.flexDirection = FlexDirection.Row;
            e.style.justifyContent = right ? Justify.FlexEnd : Justify.FlexStart;
            e.style.alignItems = Align.FlexEnd;
            return e;
        }
    }
}
