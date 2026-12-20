using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// #250 (MECHANICS.md M15.9). The plain and masked rectangles of the ships' panels as one mesh with one texture,
    /// not a GUI.DrawTexture each. Drawn at once (Flush), or held and kept in a mesh of the caller's (Hold … Keep), which
    /// then only has to be drawn again (Draw) while nothing on it has changed. Only for OnGUI's repaint; y down, as the GUI.
    /// </summary>
    public static class HudMesh
    {
        static readonly List<Vector3> points = new List<Vector3>(1024);
        static readonly List<Vector2> uvs = new List<Vector2>(1024);
        static readonly List<Color> colors = new List<Color>(1024);
        static readonly List<int> corners = new List<int>(1536);
        static Mesh shared;
        static Material material;
        static bool holding;

        /// <summary>A rectangle of <paramref name="color"/> (as picked in sRGB; its alpha times the panel's Fade); <paramref name="uv"/> — its part of the panels' texture.</summary>
        public static void Add(Rect r, Rect uv, Color color)
        {
            if (r.width <= 0f || r.height <= 0f) return;
            float a = color.a * ShipStatusPanel.Fade;
            if (a <= 0f) return;
            // the mesh's colours are taken as linear; the GUI's are picked in sRGB
            if (QualitySettings.activeColorSpace == ColorSpace.Linear) color = color.linear;
            color.a = a;
            int n = points.Count;
            points.Add(new Vector3(r.x, r.y, 0f)); uvs.Add(new Vector2(uv.x, uv.yMax));
            points.Add(new Vector3(r.xMax, r.y, 0f)); uvs.Add(new Vector2(uv.xMax, uv.yMax));
            points.Add(new Vector3(r.xMax, r.yMax, 0f)); uvs.Add(new Vector2(uv.xMax, uv.y));
            points.Add(new Vector3(r.x, r.yMax, 0f)); uvs.Add(new Vector2(uv.x, uv.y));
            for (int k = 0; k < 4; k++) colors.Add(color);
            corners.Add(n); corners.Add(n + 1); corners.Add(n + 2);
            corners.Add(n); corners.Add(n + 2); corners.Add(n + 3);
        }

        /// <summary>A plain rectangle.</summary>
        public static void Fill(float x, float y, float w, float h, Color color) => Add(new Rect(x, y, w, h), ShipStatusPanel.White, color);

        /// <summary>A square of the whole texture given to <see cref="Flush"/>, turned clockwise about its middle, deg; the panels' Fade does not touch it.</summary>
        public static void Turned(Vector2 mid, float side, float heading, Color color)
        {
            float a = color.a;
            if (QualitySettings.activeColorSpace == ColorSpace.Linear) color = color.linear;
            color.a = a;
            float r = heading * Mathf.Deg2Rad, h = side * 0.5f;
            Vector3 x = new Vector3(Mathf.Cos(r), Mathf.Sin(r), 0f) * h, y = new Vector3(-x.y, x.x, 0f), c = mid;   // y down
            int n = points.Count;
            points.Add(c - x - y); uvs.Add(new Vector2(0f, 1f));
            points.Add(c + x - y); uvs.Add(new Vector2(1f, 1f));
            points.Add(c + x + y); uvs.Add(new Vector2(1f, 0f));
            points.Add(c - x + y); uvs.Add(new Vector2(0f, 0f));
            for (int k = 0; k < 4; k++) colors.Add(color);
            corners.Add(n); corners.Add(n + 1); corners.Add(n + 2);
            corners.Add(n); corners.Add(n + 2); corners.Add(n + 3);
        }

        /// <summary>From here on nothing is drawn: it is gathered for <see cref="Keep"/>.</summary>
        public static void Hold() { Clear(); holding = true; }

        /// <summary>What was gathered since <see cref="Hold"/> into <paramref name="mesh"/> (made if null).</summary>
        public static void Keep(ref Mesh mesh)
        {
            holding = false;
            Write(ref mesh);
            Clear();
        }

        /// <summary>Draws what was added (nothing while held), with the panels' texture or <paramref name="texture"/>.</summary>
        public static void Flush(Texture texture = null)
        {
            if (holding) return;
            if (points.Count > 0 && Event.current != null && Event.current.type == EventType.Repaint)
            {
                Write(ref shared);
                Draw(shared, Vector2.zero, texture);
            }
            Clear();
        }

        /// <summary>Draws a kept mesh with its origin at <paramref name="at"/>, px.</summary>
        public static void Draw(Mesh mesh, Vector2 at, Texture texture = null)
        {
            if (mesh == null) return;
            HudBatch.Flush();   // what was added before this is under it
            if (material == null)
            {
                var shader = Shader.Find("UI/Default");
                if (shader == null) return;
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            material.mainTexture = texture != null ? texture : ShipStatusPanel.Atlas;
            GL.PushMatrix();
            GL.LoadPixelMatrix(0f, Screen.width, Screen.height, 0f);   // y down, as the GUI
            material.SetPass(0);
            Graphics.DrawMeshNow(mesh, GUI.matrix * Matrix4x4.Translate(at));
            GL.PopMatrix();
        }

        static void Write(ref Mesh mesh)
        {
            if (mesh == null) { mesh = new Mesh { name = "HudMesh", hideFlags = HideFlags.HideAndDontSave }; mesh.MarkDynamic(); }
            mesh.Clear();
            mesh.SetVertices(points);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(corners, 0, false);
        }

        static void Clear() { points.Clear(); uvs.Clear(); colors.Clear(); corners.Clear(); }
    }
}
