using System;
using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// #250 (MECHANICS.md M15.9). The battle HUD's texts and pictures as one mesh, drawn in a few calls, not a call of
    /// the engine's GUI for each: a GUI.Label built its text anew and was a draw call of its own every frame (an
    /// outlined number — nine of them). Here a text's glyphs are laid out once and kept (by text, size and style), a
    /// frame only copies them to where they stand; what follows one another with the same texture is one draw.
    /// The calls stand where GUI.Label and GUI.DrawTexture stood, in an OnGUI's repaint, and take the same rectangles
    /// and styles; GUI.color tints them as it did. <see cref="Flush"/> draws what was added, in the order it was added:
    /// at the end of the OnGUI, and before anything the GUI itself draws over or under it.
    /// -hudImgui: everything through the engine's GUI as before, to compare.
    /// Not done here: cutting a letter in two at the rectangle's edge, rich text, GUI.BeginGroup (flush and draw those with the GUI).
    /// </summary>
    public static class HudBatch
    {
        public static bool Imgui = Array.IndexOf(Environment.GetCommandLineArgs(), "-hudImgui") >= 0;

        struct Run { public Texture texture; public bool text; public int from; }

        readonly struct Key : IEquatable<Key>
        {
            readonly string text; readonly int size; readonly FontStyle style; readonly float wrap;
            public Key(string text, int size, FontStyle style, float wrap) { this.text = text; this.size = size; this.style = style; this.wrap = wrap; }
            public bool Equals(Key k) => size == k.size && style == k.style && wrap == k.wrap && text == k.text;
            public override bool Equals(object o) => o is Key k && Equals(k);
            public override int GetHashCode() => ((text.GetHashCode() * 397 ^ size) * 397 ^ (int)style) * 397 ^ wrap.GetHashCode();
        }

        /// <summary>A text laid out from its upper-left corner: its glyphs' corners and where each line begins.</summary>
        sealed class Laid
        {
            public Vector2[] at;        // 4 a glyph: upper-left, upper-right, lower-right, lower-left; x from the line's start
            public Vector2[] uv;
            public int[] lineFrom;      // the first glyph of each line
            public float[] lineWidth;
            public float width, height;
        }

        const int Most = 3000;
        static readonly Dictionary<Key, Laid> laid = new Dictionary<Key, Laid>();
        static readonly List<Vector3> points = new List<Vector3>(4096);
        static readonly List<Vector2> uvs = new List<Vector2>(4096);
        static readonly List<Color> colors = new List<Color>(4096);
        static readonly List<int> corners = new List<int>(6144);
        static readonly List<int> part = new List<int>(1024);
        static readonly List<Run> runs = new List<Run>(32);
        static readonly Rect Whole = new Rect(0f, 0f, 1f, 1f);
        static Mesh mesh;
        static Material pictures;
        static Font font;
        static bool listening, linear;

        static Font Font
        {
            get
            {
                if (font != null) return font;
                font = GUI.skin != null && GUI.skin.font != null ? GUI.skin.font : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
                if (!listening) { listening = true; Font.textureRebuilt += f => { if (f == font) laid.Clear(); }; }
                return font;
            }
        }

        static bool Repaint => Event.current != null && Event.current.type == EventType.Repaint;

        /// <summary>As GUI.DrawTexture(r, texture): stretched over the rectangle, tinted by GUI.color.</summary>
        public static void Texture(Rect r, Texture texture) => Texture(r, texture, Whole);

        /// <summary>The part <paramref name="uv"/> of a texture (as GUI.DrawTextureWithTexCoords).</summary>
        public static void Texture(Rect r, Texture texture, Rect uv)
        {
            if (Imgui) { GUI.DrawTextureWithTexCoords(r, texture, uv); return; }
            if (texture == null || !Repaint || r.width <= 0f || r.height <= 0f) return;
            Color c = GUI.color;
            if (c.a <= 0f) return;
            Begin(texture, false);
            Matrix();
            _ = Font;   // the colour space
            if (linear) { float a = c.a; c = c.linear; c.a = a; }
            Quad(new Vector2(r.x, r.y), new Vector2(r.xMax, r.y), new Vector2(r.xMax, r.yMax), new Vector2(r.x, r.yMax),
                 new Vector2(uv.x, uv.yMax), new Vector2(uv.xMax, uv.yMax), new Vector2(uv.xMax, uv.y), new Vector2(uv.x, uv.y), c);
        }

        /// <summary>As GUI.Label(r, text, style), in the style's colour times GUI.color.</summary>
        public static void Label(Rect r, GUIContent text, GUIStyle style)
        {
            if (Imgui) { GUI.Label(r, text, style); return; }
            if (text == null || !Repaint) return;
            Label(r, text.text, style);
        }

        public static void Label(Rect r, string text, GUIStyle style)
        {
            if (Imgui) { GUI.Label(r, text, style); return; }
            if (string.IsNullOrEmpty(text) || !Repaint) return;
            Color c = style.normal.textColor * GUI.color * GUI.contentColor;
            if (c.a <= 0f) return;
            var f = style.font != null ? style.font : Font;
            if (f != Font) { Flush(); GUI.Label(r, text, style); return; }   // another font: the GUI's own way
            int size = style.fontSize > 0 ? style.fontSize : f.fontSize;
            var pad = style.padding;
            float x0 = r.x + pad.left, y0 = r.y + pad.top, w = r.width - pad.horizontal, h = r.height - pad.vertical;
            var l = Lay(f, text, size, style.fontStyle, style.wordWrap ? Mathf.Max(1f, w) : 0f);
            Begin(f.material.mainTexture, true);
            Matrix();
            if (linear) { float a = c.a; c = c.linear; c.a = a; }
            var anchor = style.alignment;
            int row = (int)anchor / 3, col = (int)anchor % 3;   // TextAnchor: upper, middle, lower × left, centre, right
            float top = Mathf.Round(row == 0 ? y0 : row == 1 ? y0 + (h - l.height) * 0.5f : y0 + h - l.height);
            // the GUI cuts a label at its rectangle (a long line of captains shows its first row): rows and letters wholly
            // outside are left out
            bool clip = style.clipping == TextClipping.Clip;
            float lineH = l.height / l.lineFrom.Length;
            for (int line = 0; line < l.lineFrom.Length; line++)
            {
                if (clip && (top + (line + 0.5f) * lineH >= r.yMax || top + (line + 0.5f) * lineH <= r.y)) continue;
                float lw = l.lineWidth[line];
                float left = Mathf.Round(col == 0 ? x0 : col == 1 ? x0 + (w - lw) * 0.5f : x0 + w - lw);
                int to = line + 1 < l.lineFrom.Length ? l.lineFrom[line + 1] : l.at.Length / 4;
                for (int g = l.lineFrom[line]; g < to; g++)
                {
                    int k = g * 4;
                    if (clip && (left + l.at[k + 1].x <= r.x || left + l.at[k].x >= r.xMax)) continue;
                    var o = new Vector2(left, top);
                    Quad(o + l.at[k], o + l.at[k + 1], o + l.at[k + 2], o + l.at[k + 3], l.uv[k], l.uv[k + 1], l.uv[k + 2], l.uv[k + 3], c);
                }
            }
        }

        /// <summary>The size of a text of one line in a style (as GUIStyle.CalcSize without the padding).</summary>
        public static Vector2 Size(string text, GUIStyle style)
        {
            var f = style.font != null ? style.font : Font;
            var l = Lay(f, text ?? "", style.fontSize > 0 ? style.fontSize : f.fontSize, style.fontStyle, 0f);
            return new Vector2(l.width, l.height);
        }

        static Laid Lay(Font f, string text, int size, FontStyle style, float wrap)
        {
            var key = new Key(text, size, style, wrap);
            if (laid.TryGetValue(key, out var l)) return l;
            if (laid.Count >= Most) laid.Clear();
            f.RequestCharactersInTexture(text, size, style);
            // the request may have rebuilt the atlas and emptied the store: the text is laid out after it
            float scale = f.fontSize > 0 ? size / (float)f.fontSize : 1f;
            float lineH = Mathf.Round(f.lineHeight * scale), ascent = Mathf.Round(f.ascent * scale);
            var at = new List<Vector2>(text.Length * 4);
            var uv = new List<Vector2>(text.Length * 4);
            var from = new List<int> { 0 };
            var widths = new List<float>();
            float pen = 0f, y = 0f, wordStartPen = 0f;
            int wordStartGlyph = 0, lineStartGlyph = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\n')
                {
                    widths.Add(pen); pen = 0f; y += lineH;
                    from.Add(at.Count / 4); lineStartGlyph = wordStartGlyph = at.Count / 4; wordStartPen = 0f;
                    continue;
                }
                if (!f.GetCharacterInfo(ch, out CharacterInfo info, size, style)) continue;
                if (ch == ' ') { pen += info.advance; wordStartGlyph = at.Count / 4; wordStartPen = pen; continue; }
                if (wrap > 0f && pen + info.advance > wrap && wordStartGlyph > lineStartGlyph)
                {
                    // the word begun goes to the next line
                    widths.Add(Mathf.Max(0f, wordStartPen - SpaceOf(f, size, style)));
                    y += lineH;
                    for (int k = wordStartGlyph * 4; k < at.Count; k++) at[k] = new Vector2(at[k].x - wordStartPen, at[k].y + lineH);
                    pen -= wordStartPen;
                    from.Add(wordStartGlyph); lineStartGlyph = wordStartGlyph; wordStartPen = 0f;
                }
                float baseline = y + ascent;
                at.Add(new Vector2(pen + info.minX, baseline - info.maxY)); uv.Add(info.uvTopLeft);
                at.Add(new Vector2(pen + info.maxX, baseline - info.maxY)); uv.Add(info.uvTopRight);
                at.Add(new Vector2(pen + info.maxX, baseline - info.minY)); uv.Add(info.uvBottomRight);
                at.Add(new Vector2(pen + info.minX, baseline - info.minY)); uv.Add(info.uvBottomLeft);
                pen += info.advance;
            }
            widths.Add(pen);
            float width = 0f;
            foreach (float lw in widths) width = Mathf.Max(width, lw);
            l = new Laid { at = at.ToArray(), uv = uv.ToArray(), lineFrom = from.ToArray(), lineWidth = widths.ToArray(), width = width, height = y + lineH };
            // a rebuild during the request has emptied the store: this text's own glyphs are of the new atlas
            laid[key] = l;
            return l;
        }

        static float SpaceOf(Font f, int size, FontStyle style) => f.GetCharacterInfo(' ', out CharacterInfo info, size, style) ? info.advance : 0f;

        static void Begin(Texture texture, bool text)
        {
            if (runs.Count > 0)
            {
                var last = runs[runs.Count - 1];
                if (last.texture == texture && last.text == text) return;
            }
            runs.Add(new Run { texture = texture, text = text, from = corners.Count });
        }

        static Matrix4x4 turned;
        static bool isTurned;

        /// <summary>GUI.matrix (a picture turned by GUIUtility.RotateAroundPivot) is taken as each thing is added.</summary>
        static void Matrix()
        {
            turned = GUI.matrix;
            isTurned = !turned.isIdentity;
        }

        static void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud, Color color)
        {
            int n = points.Count;
            if (isTurned) { a = turned.MultiplyPoint3x4(a); b = turned.MultiplyPoint3x4(b); c = turned.MultiplyPoint3x4(c); d = turned.MultiplyPoint3x4(d); }
            points.Add(a); points.Add(b); points.Add(c); points.Add(d);
            uvs.Add(ua); uvs.Add(ub); uvs.Add(uc); uvs.Add(ud);
            colors.Add(color); colors.Add(color); colors.Add(color); colors.Add(color);
            corners.Add(n); corners.Add(n + 1); corners.Add(n + 2);
            corners.Add(n); corners.Add(n + 2); corners.Add(n + 3);
        }

        /// <summary>At the top of an OnGUI ("using var hud = HudBatch.Scope();"): what it adds is drawn as it ends, by any way out.</summary>
        public static Flusher Scope() => default;

        public readonly struct Flusher : IDisposable { public void Dispose() => Flush(); }

        /// <summary>As GUI.DrawTexture(r, texture, ScaleMode.ScaleToFit): whole, in the rectangle's middle, its shape kept.</summary>
        public static void Fit(Rect r, Texture texture)
        {
            if (texture == null || r.width <= 0f || r.height <= 0f) return;
            float shape = texture.width / (float)Mathf.Max(1, texture.height);
            if (r.width / r.height > shape) { float w = r.height * shape; r = new Rect(r.x + (r.width - w) * 0.5f, r.y, w, r.height); }
            else { float h = r.width / shape; r = new Rect(r.x, r.y + (r.height - h) * 0.5f, r.width, h); }
            Texture(r, texture, Whole);
        }

        /// <summary>Draws what was added since the last time, in its order.</summary>
        public static void Flush()
        {
            if (runs.Count == 0) return;
            if (Repaint)
            {
                if (mesh == null) { mesh = new Mesh { name = "HudBatch", hideFlags = HideFlags.HideAndDontSave }; mesh.MarkDynamic(); }
                mesh.Clear();
                mesh.SetVertices(points);
                mesh.SetUVs(0, uvs);
                mesh.SetColors(colors);
                mesh.subMeshCount = runs.Count;
                for (int i = 0; i < runs.Count; i++)
                {
                    int to = i + 1 < runs.Count ? runs[i + 1].from : corners.Count;
                    part.Clear();
                    for (int k = runs[i].from; k < to; k++) part.Add(corners[k]);
                    mesh.SetTriangles(part, i, false);
                }
                if (pictures == null)
                {
                    var shader = Shader.Find("UI/Default");
                    if (shader != null) pictures = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                }
                GL.PushMatrix();
                GL.LoadPixelMatrix(0f, Screen.width, Screen.height, 0f);   // y down, as the GUI
                for (int i = 0; i < runs.Count; i++)
                {
                    Material m;
                    if (runs[i].text) m = Font.material;
                    else { m = pictures; if (m != null) m.mainTexture = runs[i].texture; }
                    if (m == null || !m.SetPass(0)) continue;
                    Graphics.DrawMeshNow(mesh, Matrix4x4.identity, i);
                }
                GL.PopMatrix();
            }
            points.Clear(); uvs.Clear(); colors.Clear(); corners.Clear(); runs.Clear();
        }
    }
}
