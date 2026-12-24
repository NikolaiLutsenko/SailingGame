using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace SailingGame.UI.Toolkit
{
    /// <summary>
    /// #293. Texts and plain boxes whose number changes from frame to frame (the aim's labels beside its marks, the range
    /// scale's ticks): kept elements of UI Toolkit, handed out in order between <see cref="Begin"/> and <see cref="End"/>;
    /// those not asked for this frame are hidden, not removed. A text keeps its element from frame to frame as long as
    /// the order of what is shown does not change, so most frames only move it.
    /// </summary>
    public sealed class HudLabels
    {
        readonly VisualElement root;
        readonly List<Label> texts = new List<Label>();
        readonly List<VisualElement> boxes = new List<VisualElement>();
        int textsUsed, boxesUsed;

        public HudLabels(HudLayer layer, string name)
        {
            var l = HudRoot.Layer(layer);
            if (l == null) return;
            root = Ui.Box(l, null, name);
            root.style.left = 0f; root.style.top = 0f;
        }

        public bool Ready => root != null;

        public void Begin() { textsUsed = 0; boxesUsed = 0; }

        /// <summary>Hides what was not asked for since <see cref="Begin"/>.</summary>
        public void End()
        {
            for (int i = textsUsed; i < texts.Count; i++) texts[i].Show(false);
            for (int i = boxesUsed; i < boxes.Count; i++) boxes[i].Show(false);
        }

        /// <summary>Hides all of them.</summary>
        public void Hide() { Begin(); End(); }

        /// <summary>A text in <paramref name="r"/> (screen px, y down), with a shadow a pixel off; <paramref name="turn"/> — turned about its middle, deg clockwise.</summary>
        public Label Text(Rect r, string text, Color color, TextAnchor anchor, int size, bool bold = true, Color? shadow = null, float turn = 0f)
        {
            if (root == null) return null;
            Label l;
            if (textsUsed < texts.Count) l = texts[textsUsed];
            else { l = Ui.Text(root, size, bold, anchor); texts.Add(l); }
            textsUsed++;
            l.Show(true);
            l.PlaceMoving(r);   // they follow the marks: moved, not laid out anew
            l.Size(size);
            l.Anchor(anchor);
            var weight = bold ? FontStyle.Bold : FontStyle.Normal;
            if (l.style.unityFontStyleAndWeight.value != weight) l.style.unityFontStyleAndWeight = weight;
            l.Set(text, color);
            l.Shadow(1f, shadow ?? new Color(0f, 0f, 0f, 0.7f));
            if (l.style.rotate.value.angle.value != turn) l.style.rotate = new Rotate(turn);
            return l;
        }

        /// <summary>A plain box (a line struck through a text), its corners rounded by <paramref name="radius"/> px.</summary>
        public void Box(Rect r, Color color, float radius = 0f)
        {
            if (root == null) return;
            VisualElement b;
            if (boxesUsed < boxes.Count) b = boxes[boxesUsed];
            else { b = Ui.Box(root); boxes.Add(b); }
            boxesUsed++;
            b.Show(true);
            b.PlaceMoving(r);
            b.Fill(color);
            b.Round(radius);
        }

        /// <summary>How wide the text is at that size, px (padding included, as the GUI's CalcSize).</summary>
        public float Width(string text, int size, bool bold = true) => Ui.TextWidth(text, size, bold);

        public void Remove() => root?.RemoveFromHierarchy();
    }
}
