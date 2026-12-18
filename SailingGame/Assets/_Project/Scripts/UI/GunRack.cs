using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Core;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// GunLaying's reload indicator (MECHANICS.md M10.8, #114 #127): a side's guns as small squares, roughly as their
    /// ports — a row a deck, along her side on the panel's plan (#189): the bow guns toward its bow, the squares as big as
    /// the side's length lets the deck with the most guns be. Loaded — a warm bone colour with
    /// a light outline inside; empty — grey, filling from the bottom up as the side reloads; port under
    /// water — blue; destroyed — red. Each on its own dark edge, so the gaps show and empty slots stay clear. Drawn by the YOUR SHIP panel (ShipDamage).
    /// Single-shot mode (step 6): the gun LMB fires next — a white outline inside its square.
    /// </summary>
    public static class GunRack
    {
        const float DeckTie = 0.5f;   // m: guns this close in height are one deck (as GunLaying's shape)

        static readonly Color LoadedColor = new Color(0.93f, 0.86f, 0.62f, 0.95f);  // calm: was GunLaying's yellow (#189)
        static readonly Color FrameColor = new Color(1f, 0.86f, 0.15f, 0.95f);    // GunLaying.LoadedColor: the fire side's frame
        static readonly Color OutlineColor = new Color(1f, 0.97f, 0.85f, 0.95f);  // the loaded square's outline
        static readonly Color EmptyColor = new Color(0.55f, 0.57f, 0.6f, 0.75f);  // grey: not loaded yet
        static readonly Color WreckColor = new Color(0.92f, 0.2f, 0.14f, 0.95f);  // red: the gun is destroyed
        static readonly Color DrownColor = new Color(0.25f, 0.55f, 1f, 0.95f);    // blue: its port under water, can't fire
        static readonly Color ChosenColor = new Color(1f, 1f, 1f, 1f);           // the picked gun's outline (blinks)
        static readonly Color BackColor = new Color(0f, 0f, 0f, 0.55f);           // the dark back under the squares
        const float FramePad = 3f;                                                // px: the fire side's frame round the array

        struct Slot { public int gun, row; public float u; }   // u: 0 the bow end .. 1 the stern end (left edges' track)

        class Layout
        {
            public int count = -1;
            public readonly List<Slot>[] slots = { new List<Slot>(), new List<Slot>() };
            public readonly int[] rows = new int[2], cols = new int[2];
        }

        static readonly Dictionary<ShipCannons, Layout> layouts = new Dictionary<ShipCannons, Layout>();
        static readonly List<int> buf = new List<int>(64);
        static readonly List<float> ys = new List<float>(64), zs = new List<float>(64);

        /// <summary>A side's square, px, and the gap between squares: as big as lets the deck with the most guns lie along
        /// <paramref name="width"/>, no bigger than <paramref name="maxCell"/>; a crowded deck closes the gap to 1 px.
        /// 0 — no guns on the side.</summary>
        static float Fit(Layout l, int s, float width, float maxCell, ref float gap)
        {
            int cols = l.cols[s];
            if (cols == 0) return 0f;
            float cell = Mathf.Floor(Mathf.Min(maxCell, (width - (cols - 1) * gap) / cols));
            if (cell < 5f && gap > 1f) { gap = 1f; cell = Mathf.Floor(Mathf.Min(maxCell, (width - (cols - 1) * gap) / cols)); }
            return Mathf.Max(2f, cell);
        }

        /// <summary>Height of a side's array laid along <paramref name="width"/>, px: a row a deck and the gaps.</summary>
        public static float Height(ShipCannons guns, Broadside side, float width, float gap, float maxCell)
        {
            if (guns == null || side == Broadside.Other) return 0f;
            var l = Get(guns);
            float cell = Fit(l, (int)side, width, maxCell, ref gap);
            int rows = l.rows[(int)side];
            return cell <= 0f ? 0f : rows * cell + (rows - 1) * gap;
        }

        /// <summary>Draws a side's array along <paramref name="r"/> (its width — her side on the plan, the bow end on the
        /// right; the height from <see cref="Height"/>); <paramref name="upperDeckOnTop"/> — the upper deck's row on top
        /// (the side drawn over the plan), else at the bottom (the side under it); <paramref name="fireSide"/> — a thin
        /// yellow frame round it (the side LMB fires).</summary>
        public static void Draw(ShipCannons guns, Broadside side, Rect r, float gap, float maxCell, bool upperDeckOnTop, bool fireSide)
        {
            if (Looks.Off || guns == null || side == Broadside.Other) return;
            var l = Get(guns);
            int s = (int)side, rows = l.rows[s];
            float cell = Fit(l, s, r.width, maxCell, ref gap);
            if (rows == 0 || cell <= 0f) return;
            float h = rows * cell + (rows - 1) * gap, top = Mathf.Round(r.y), x0 = Mathf.Round(r.x);
            if (fireSide)
            {
                float fx = x0 - FramePad, fy = top - FramePad, fw = Mathf.Round(r.width) + 2f * FramePad, fh = h + 2f * FramePad;
                Fill(fx, fy, fw, 1f, FrameColor);
                Fill(fx, fy + fh - 1f, fw, 1f, FrameColor);
                Fill(fx, fy + 1f, 1f, fh - 2f, FrameColor);
                Fill(fx + fw - 1f, fy + 1f, 1f, fh - 2f, FrameColor);
            }
            // Each gun on the column nearest its place, the columns spread over her side: a row's guns are a column or
            // more apart, so the gaps always show
            int last = Mathf.Max(0, l.cols[s] - 1);
            float step = last > 0 ? (Mathf.Round(r.width) - cell) / last : 0f;
            int chosen = GunLaying.SingleGun;   // the gun LMB fires next
            foreach (var slot in l.slots[s])
            {
                int col = Mathf.FloorToInt(slot.u * last + 0.5f), row = upperDeckOnTop ? slot.row : rows - 1 - slot.row;
                Square(guns, slot.gun, x0 + Mathf.Round((last - col) * step), top + row * (cell + gap), cell, slot.gun == chosen);
            }
            Flush();
        }

        static void Square(ShipCannons guns, int gun, float x, float y, float c, bool chosen = false)
        {
            Fill(x - 1f, y - 1f, c + 2f, c + 2f, BackColor);   // each square its own dark edge: empty slots stay clear
            if (guns.IsDestroyed(gun)) { Fill(x, y, c, c, WreckColor); return; }
            if (guns.IsDrowned(gun)) { Fill(x, y, c, c, DrownColor); return; }
            float load = guns.GunLoad(gun);
            if (load >= 1f)
            {
                // The outline inside the square: the gaps stay. The picked gun (LMB fires it next): a white one, 2 px, blinking
                float edge = chosen && c >= 6f ? 2f : 1f;
                bool lit = chosen && Mathf.Repeat(Time.unscaledTime * 2.5f, 1f) < 0.5f;   // blinks (user 2026-12-14: hard to see)
                Fill(x, y, c, c, lit ? ChosenColor : chosen ? LoadedColor : OutlineColor);
                Fill(x + edge, y + edge, c - 2f * edge, c - 2f * edge, LoadedColor);
                return;
            }
            Fill(x, y, c, c, EmptyColor);
            float f = Mathf.Round(c * Mathf.Clamp01(load));
            Fill(x, y + c - f, c, f, LoadedColor);
        }

        // #250: a side's squares go out as one mesh, not a GUI.DrawTexture each (two or three a gun, some 300 a frame
        // on a ship of the line: 0.4 ms of the main thread in the HUD)
        static readonly List<Vector3> quadPoints = new List<Vector3>(1024);
        static readonly List<Color> quadColors = new List<Color>(1024);
        static readonly List<int> quadCorners = new List<int>(1536);
        static Mesh quadMesh;
        static Material quadMaterial;

        static void Fill(float x, float y, float w, float h, Color c)
        {
            if (w <= 0f || h <= 0f) return;
            c.a *= ShipStatusPanel.Fade;
            // the mesh's colours are taken as linear; the GUI's are picked in sRGB
            if (QualitySettings.activeColorSpace == ColorSpace.Linear) { float a = c.a; c = c.linear; c.a = a; }
            int n = quadPoints.Count;
            quadPoints.Add(new Vector3(x, y, 0f));
            quadPoints.Add(new Vector3(x + w, y, 0f));
            quadPoints.Add(new Vector3(x + w, y + h, 0f));
            quadPoints.Add(new Vector3(x, y + h, 0f));
            for (int k = 0; k < 4; k++) quadColors.Add(c);
            quadCorners.Add(n); quadCorners.Add(n + 1); quadCorners.Add(n + 2);
            quadCorners.Add(n); quadCorners.Add(n + 2); quadCorners.Add(n + 3);
        }

        static void Flush()
        {
            if (quadPoints.Count > 0 && Event.current != null && Event.current.type == EventType.Repaint)
            {
                if (quadMaterial == null)
                {
                    var shader = Shader.Find("UI/Default");
                    if (shader != null) quadMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, mainTexture = Texture2D.whiteTexture };
                }
                if (quadMaterial != null)
                {
                    if (quadMesh == null) { quadMesh = new Mesh { name = "GunRack", hideFlags = HideFlags.HideAndDontSave }; quadMesh.MarkDynamic(); }
                    quadMesh.Clear();
                    quadMesh.SetVertices(quadPoints);
                    quadMesh.SetColors(quadColors);
                    quadMesh.SetTriangles(quadCorners, 0, false);
                    GL.PushMatrix();
                    GL.LoadPixelMatrix(0f, Screen.width, Screen.height, 0f);   // y down, as the GUI
                    quadMaterial.SetPass(0);
                    Graphics.DrawMeshNow(quadMesh, GUI.matrix);
                    GL.PopMatrix();
                }
            }
            quadPoints.Clear(); quadColors.Clear(); quadCorners.Clear();
        }

        /// <summary>The ship's guns laid out once (they don't move on the hull); again if their number changes.</summary>
        static Layout Get(ShipCannons guns)
        {
            if (!layouts.TryGetValue(guns, out var l))
            {
                if (layouts.Count > 8) layouts.Clear();   // ships of past battles
                layouts[guns] = l = new Layout();
            }
            if (l.count == guns.cannons.Length) return l;
            l.count = guns.cannons.Length;
            for (int s = 0; s < 2; s++) Build(guns, (Broadside)s, l);
            return l;
        }

        static void Build(ShipCannons guns, Broadside side, Layout l)
        {
            int s = (int)side;
            var slots = l.slots[s];
            slots.Clear();
            l.rows[s] = l.cols[s] = 0;
            buf.Clear(); ys.Clear(); zs.Clear();
            var t = guns.transform;
            for (int i = 0; i < guns.cannons.Length; i++)
            {
                var c = guns.cannons[i];
                if (c.side != side || c.pivot == null) continue;
                Vector3 m = t.InverseTransformPoint(c.pivot.position);
                buf.Add(i); ys.Add(m.y); zs.Add(m.z);
            }
            int n = buf.Count;
            if (n == 0) return;
            // Decks: by height, a new one past DeckTie m
            var order = new int[n];
            for (int k = 0; k < n; k++) order[k] = k;
            System.Array.Sort(order, (a, b) => ys[a].CompareTo(ys[b]));
            var deck = new int[n];
            int decks = 1;
            for (int k = 0; k < n; k++)
            {
                if (k > 0 && ys[order[k]] - ys[order[k - 1]] > DeckTie) decks++;
                deck[order[k]] = decks - 1;
            }
            float zFore = float.MinValue, zAft = float.MaxValue;
            for (int k = 0; k < n; k++) { zFore = Mathf.Max(zFore, zs[k]); zAft = Mathf.Min(zAft, zs[k]); }
            float span = Mathf.Max(0.01f, zFore - zAft);
            // Each deck its row (the top one first), its guns bow to stern over their own stretch of the hull
            var row = new List<int>(32);
            int cols = 0;
            for (int d = 0; d < decks; d++)
            {
                row.Clear();
                for (int k = 0; k < n; k++) if (deck[k] == d) row.Add(k);
                row.Sort((a, b) => zs[b].CompareTo(zs[a]));
                cols = Mathf.Max(cols, row.Count);
            }
            for (int d = 0; d < decks; d++)
            {
                row.Clear();
                for (int k = 0; k < n; k++) if (deck[k] == d) row.Add(k);
                row.Sort((a, b) => zs[b].CompareTo(zs[a]));
                int m = row.Count;
                float u0 = (zFore - zs[row[0]]) / span, u1 = (zFore - zs[row[m - 1]]) / span;
                // Never closer than a square a gun: a short row with many guns spreads round its middle
                float need = cols > 1 ? (m - 1) / (float)(cols - 1) : 0f;
                if (u1 - u0 < need)
                {
                    float mid = Mathf.Clamp((u0 + u1) * 0.5f, need * 0.5f, 1f - need * 0.5f);
                    u0 = mid - need * 0.5f; u1 = mid + need * 0.5f;
                }
                for (int k = 0; k < m; k++)
                    slots.Add(new Slot { gun = buf[row[k]], row = decks - 1 - d, u = m == 1 ? (u0 + u1) * 0.5f : Mathf.Lerp(u0, u1, k / (float)(m - 1)) });
            }
            l.rows[s] = decks;
            l.cols[s] = cols;
        }
    }
}
