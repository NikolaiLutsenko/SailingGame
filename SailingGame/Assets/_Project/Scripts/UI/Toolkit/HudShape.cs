using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace SailingGame.UI.Toolkit
{
    /// <summary>
    /// #293. A HUD element drawn as a mesh of its own: rectangles (plain or a part of a texture), turned squares,
    /// triangles. Its owner fills it (<see cref="Clear"/>, then the shapes, then <see cref="Done"/>) only when what it
    /// shows has changed: UI Toolkit keeps the mesh and draws it again as it is until then. Coordinates are px of the
    /// element itself, y down; colours as picked (sRGB). Quads that follow one another with the same texture go out as
    /// one piece. The element covers its parent and takes no mouse.
    /// </summary>
    public sealed class HudShape : VisualElement
    {
        struct Run { public Texture texture; public int v0, i0, vn, iN; }

        readonly List<Vector3> points = new List<Vector3>(256);
        readonly List<Vector2> uvs = new List<Vector2>(256);
        readonly List<Color32> colors = new List<Color32>(256);
        readonly List<ushort> corners = new List<ushort>(384);
        readonly List<Run> runs = new List<Run>(8);
        static readonly Rect Whole = new Rect(0f, 0f, 1f, 1f);

        /// <summary>Alpha every colour added is multiplied by (a panel fading as one).</summary>
        public float Fade = 1f;

        public HudShape(VisualElement parent = null, string name = null)
        {
            this.name = name;
            pickingMode = PickingMode.Ignore;
            style.position = Position.Absolute;
            style.left = 0f; style.top = 0f; style.right = 0f; style.bottom = 0f;
            generateVisualContent += Generate;
            parent?.Add(this);
        }

        /// <summary>Nothing drawn: start filling anew.</summary>
        public void Clear()
        {
            points.Clear(); uvs.Clear(); colors.Clear(); corners.Clear(); runs.Clear();
        }

        ulong shownHash;
        bool shownAny;

        /// <summary>Meshes handed to UI Toolkit anew since the game started (all shapes): for the HUD's line in the log.</summary>
        public static int Rebuilt;

        /// <summary>
        /// What was added since <see cref="Clear"/> is what the element shows from now on. Handed to UI Toolkit only if it
        /// differs from what is shown (a hash of every point, colour, uv and texture): a shape filled the same as last
        /// frame costs UI Toolkit nothing.
        /// </summary>
        public void Done()
        {
            ulong h = Hash();
            if (shownAny && h == shownHash) return;
            shownHash = h;
            shownAny = true;
            Rebuilt++;
            MarkDirtyRepaint();
        }

        ulong Hash()
        {
            unchecked
            {
                ulong h = 1469598103934665603UL;
                void Mix(ulong v) { h = (h ^ v) * 1099511628211UL; }
                Mix((ulong)points.Count);
                for (int i = 0; i < points.Count; i++)
                {
                    var p = points[i]; var u = uvs[i]; var c = colors[i];
                    Mix(Bits(p.x)); Mix(Bits(p.y)); Mix(Bits(u.x)); Mix(Bits(u.y));
                    Mix((ulong)c.r | (ulong)c.g << 8 | (ulong)c.b << 16 | (ulong)c.a << 24);
                }
                foreach (var r in runs) Mix((ulong)(r.texture != null ? r.texture.GetInstanceID() : 0) ^ (ulong)r.vn << 32);
                return h;
            }
        }

        static ulong Bits(float f) => (ulong)System.BitConverter.SingleToInt32Bits(f);

        public bool Empty => points.Count == 0;

        Color32 C(Color c) { c.a *= Fade; return c; }

        void Begin(Texture texture, int v, int i)
        {
            if (runs.Count > 0)
            {
                var last = runs[runs.Count - 1];
                if (last.texture == texture && last.vn + v < 60000) return;
            }
            runs.Add(new Run { texture = texture, v0 = points.Count, i0 = corners.Count });
        }

        void End(int v, int i)
        {
            var r = runs[runs.Count - 1];
            r.vn += v; r.iN += i;
            runs[runs.Count - 1] = r;
        }

        /// <summary>A plain rectangle.</summary>
        public void Fill(Rect r, Color c) => Quad(r, null, Whole, c);

        public void Fill(float x, float y, float w, float h, Color c) => Quad(new Rect(x, y, w, h), null, Whole, c);

        /// <summary>A rectangle of the part <paramref name="uv"/> of a texture (as GUI.DrawTextureWithTexCoords; uv y up).</summary>
        public void Quad(Rect r, Texture texture, Rect uv, Color c)
        {
            if (r.width <= 0f || r.height <= 0f) return;
            var col = C(c);
            if (col.a == 0) return;
            Begin(texture, 4, 6);
            int n = points.Count - runs[runs.Count - 1].v0;
            points.Add(new Vector3(r.x, r.y, Vertex.nearZ)); uvs.Add(new Vector2(uv.x, uv.yMax));
            points.Add(new Vector3(r.xMax, r.y, Vertex.nearZ)); uvs.Add(new Vector2(uv.xMax, uv.yMax));
            points.Add(new Vector3(r.xMax, r.yMax, Vertex.nearZ)); uvs.Add(new Vector2(uv.xMax, uv.y));
            points.Add(new Vector3(r.x, r.yMax, Vertex.nearZ)); uvs.Add(new Vector2(uv.x, uv.y));
            for (int k = 0; k < 4; k++) colors.Add(col);
            Tris(n);
            End(4, 6);
        }

        /// <summary>The whole texture in <paramref name="r"/>.</summary>
        public void Quad(Rect r, Texture texture, Color c) => Quad(r, texture, Whole, c);

        /// <summary>A square of the whole texture, its middle at <paramref name="mid"/>, turned clockwise by <paramref name="heading"/>, deg.</summary>
        public void Turned(Vector2 mid, float side, float heading, Texture texture, Color c)
        {
            var col = C(c);
            if (col.a == 0) return;
            float a = heading * Mathf.Deg2Rad, h = side * 0.5f;
            Vector2 x = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * h, y = new Vector2(-x.y, x.x);
            Corners(mid - x - y, mid + x - y, mid + x + y, mid - x + y, texture, col);
        }

        /// <summary>A rectangle w × h of the whole texture, turned about <paramref name="pivot"/> by <paramref name="heading"/> deg clockwise;
        /// <paramref name="part"/> — only this part of the texture, in its shares from the lower left.</summary>
        public void Turned(Rect r, Vector2 pivot, float heading, Texture texture, Color c, Rect? part = null)
        {
            var col = C(c);
            if (col.a == 0) return;
            float a = heading * Mathf.Deg2Rad, cos = Mathf.Cos(a), sin = Mathf.Sin(a);
            Vector2 T(float px, float py) { var d = new Vector2(px, py) - pivot; return pivot + new Vector2(d.x * cos - d.y * sin, d.x * sin + d.y * cos); }
            Corners(T(r.x, r.y), T(r.xMax, r.y), T(r.xMax, r.yMax), T(r.x, r.yMax), texture, col, part);
        }

        void Corners(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Texture texture, Color32 col, Rect? part = null)
        {
            var t = part ?? new Rect(0f, 0f, 1f, 1f);
            Begin(texture, 4, 6);
            int n = points.Count - runs[runs.Count - 1].v0;
            points.Add(new Vector3(a.x, a.y, Vertex.nearZ)); uvs.Add(new Vector2(t.x, t.yMax));
            points.Add(new Vector3(b.x, b.y, Vertex.nearZ)); uvs.Add(new Vector2(t.xMax, t.yMax));
            points.Add(new Vector3(c.x, c.y, Vertex.nearZ)); uvs.Add(new Vector2(t.xMax, t.y));
            points.Add(new Vector3(d.x, d.y, Vertex.nearZ)); uvs.Add(new Vector2(t.x, t.y));
            for (int k = 0; k < 4; k++) colors.Add(col);
            Tris(n);
            End(4, 6);
        }

        /// <summary>
        /// A straight stroke <paramref name="wide"/> px wide with smooth edges at any angle and between pixels: its colour fades out
        /// over the pixel at its edge. For lines that turn or move; what lies on whole pixels is a <see cref="Fill(Rect, Color)"/>.
        /// </summary>
        public void Stroke(Vector2 a, Vector2 b, float wide, Color c)
        {
            float length = (b - a).magnitude;
            if (length < 0.01f || wide <= 0f) return;
            c.a *= Mathf.Min(1f, length) * Mathf.Min(1f, wide);   // thinner than a pixel: fainter, not wider
            var col = C(c);
            if (col.a == 0) return;
            var clear = col;
            clear.a = 0;
            Begin(null, 8, 30);
            int n = points.Count - runs[runs.Count - 1].v0;
            Vector2 mid = (a + b) * 0.5f, along = (b - a) / length, across = new Vector2(-along.y, along.x);
            void Ring(float grow, Color32 tint)
            {
                Vector2 x = along * Mathf.Max(0f, length * 0.5f + grow), y = across * Mathf.Max(0f, wide * 0.5f + grow);
                Add(mid - x - y); Add(mid + x - y); Add(mid + x + y); Add(mid - x + y);
                void Add(Vector2 p) { points.Add(new Vector3(p.x, p.y, Vertex.nearZ)); uvs.Add(Vector2.zero); colors.Add(tint); }
            }
            Ring(0.5f, clear);
            Ring(-0.5f, col);
            Tris(n + 4);
            for (int k = 0; k < 4; k++)
            {
                int o = n + k, p = n + (k + 1) % 4;
                corners.Add((ushort)o); corners.Add((ushort)p); corners.Add((ushort)(p + 4));
                corners.Add((ushort)o); corners.Add((ushort)(p + 4)); corners.Add((ushort)(o + 4));
            }
            End(8, 30);
        }

        /// <summary>A line through many points, smooth at its edges and whole at its corners; <paramref name="press"/>, 0..1, is how hard the
        /// pencil is pressed at each of them.</summary>
        public void Line(IReadOnlyList<Vector2> at, IReadOnlyList<float> press, float wide, Color c)
        {
            int count = at.Count;
            if (count < 2 || count > 15000 || wide <= 0f) return;
            c.a *= Mathf.Min(1f, wide);
            if (C(c).a == 0) return;
            int vn = count * 4, iN = (count - 1) * 18;
            Begin(null, vn, iN);
            int n = points.Count - runs[runs.Count - 1].v0;
            float inner = Mathf.Max(0f, wide * 0.5f - 0.5f), outer = wide * 0.5f + 0.5f;
            for (int k = 0; k < count; k++)
            {
                Vector2 along = (at[Mathf.Min(count - 1, k + 1)] - at[Mathf.Max(0, k - 1)]).normalized, across = new Vector2(-along.y, along.x);
                var tint = c;
                tint.a *= press[k];
                var col = C(tint);
                var clear = col;
                clear.a = 0;
                Add(at[k] - across * outer, clear); Add(at[k] - across * inner, col); Add(at[k] + across * inner, col); Add(at[k] + across * outer, clear);
                if (k == 0) continue;
                for (int r = 0; r < 3; r++)
                {
                    int q = n + (k - 1) * 4 + r;
                    corners.Add((ushort)q); corners.Add((ushort)(q + 4)); corners.Add((ushort)(q + 5));
                    corners.Add((ushort)q); corners.Add((ushort)(q + 5)); corners.Add((ushort)(q + 1));
                }
            }
            End(vn, iN);
            void Add(Vector2 p, Color32 tint) { points.Add(new Vector3(p.x, p.y, Vertex.nearZ)); uvs.Add(Vector2.zero); colors.Add(tint); }
        }

        void Tris(int n)
        {
            corners.Add((ushort)n); corners.Add((ushort)(n + 1)); corners.Add((ushort)(n + 2));
            corners.Add((ushort)n); corners.Add((ushort)(n + 2)); corners.Add((ushort)(n + 3));
        }

        /// <summary>
        /// A grid of points (<paramref name="across"/> × <paramref name="down"/>, column by column: index i * down + j)
        /// with the texture over it (u across, v down from 1 at the top), each point its own colour: a cloth that bends.
        /// </summary>
        public void Grid(IList<Vector2> at, IList<Color> tint, int across, int down, Texture texture, Color c, Vector2 offset, Vector2 grow, Vector2 growAbout)
        {
            int v = across * down;
            if (v > 60000 || at.Count < v) return;
            Begin(texture, v, 0);
            if (runs[runs.Count - 1].vn > 0) runs.Add(new Run { texture = texture, v0 = points.Count, i0 = corners.Count });   // a grid is its own piece
            int i0 = corners.Count;
            for (int i = 0; i < across; i++)
                for (int j = 0; j < down; j++)
                {
                    int k = i * down + j;
                    var p = at[k];
                    p = growAbout + Vector2.Scale(p - growAbout, grow) + offset;
                    points.Add(new Vector3(p.x, p.y, Vertex.nearZ));
                    uvs.Add(new Vector2(i / (float)(across - 1), 1f - j / (float)(down - 1)));
                    Color t = tint != null ? tint[k] * c : c;
                    t.a = c.a;
                    colors.Add(C(t));
                }
            for (int i = 0; i < across - 1; i++)
                for (int j = 0; j < down - 1; j++)
                {
                    int a = i * down + j, b = a + down, cc = b + 1, d = a + 1;
                    corners.Add((ushort)a); corners.Add((ushort)b); corners.Add((ushort)cc);
                    corners.Add((ushort)a); corners.Add((ushort)cc); corners.Add((ushort)d);
                }
            End(v, corners.Count - i0);
        }

        static Material imgui;

        /// <summary>
        /// For what is still drawn by the GUI (the replay, stage 2 of PLAN_UIToolkit.md): what was added, drawn at once in
        /// an OnGUI's repaint with its origin at <paramref name="at"/>, px. The element itself need not be in a panel.
        /// </summary>
        public void DrawNow(Vector2 at)
        {
            if (Event.current == null || Event.current.type != EventType.Repaint || runs.Count == 0) return;
            if (imgui == null)
            {
                var shader = Shader.Find("UI/Default");
                if (shader == null) return;
                imgui = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            GL.PushMatrix();
            GL.LoadPixelMatrix(0f, Screen.width, Screen.height, 0f);   // y down, as the GUI
            GL.MultMatrix(GUI.matrix * Matrix4x4.Translate(at));
            foreach (var run in runs)
            {
                if (run.iN == 0) continue;
                imgui.mainTexture = run.texture != null ? run.texture : Texture2D.whiteTexture;
                imgui.SetPass(0);
                GL.Begin(GL.TRIANGLES);
                for (int k = 0; k < run.iN; k++)
                {
                    int s = run.v0 + corners[run.i0 + k];
                    Color c = colors[s];
                    if (linear) { float a = c.a; c = c.linear; c.a = a; }
                    GL.Color(c);
                    GL.TexCoord(uvs[s]);
                    GL.Vertex(points[s]);
                }
                GL.End();
            }
            GL.PopMatrix();
        }

        void Generate(MeshGenerationContext mgc)
        {
            for (int r = 0; r < runs.Count; r++)
            {
                var run = runs[r];
                if (run.vn == 0 || run.iN == 0) continue;
                var w = mgc.Allocate(run.vn, run.iN, run.texture);
                Rect region = w.uvRegion;
                bool remap = run.texture != null && region != Whole;
                for (int k = 0; k < run.vn; k++)
                {
                    int s = run.v0 + k;
                    Vector2 uv = uvs[s];
                    if (remap) uv = new Vector2(region.x + uv.x * region.width, region.y + uv.y * region.height);
                    w.SetNextVertex(new Vertex { position = points[s], tint = colors[s], uv = uv });
                }
                for (int k = 0; k < run.iN; k++) w.SetNextIndex(corners[run.i0 + k]);
            }
        }
    }
}
