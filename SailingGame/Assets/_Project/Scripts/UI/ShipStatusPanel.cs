using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The hull of a ship in the status panel (MECHANICS.md M3.8): her plan seen from above, stern on the left, bow on the
    /// right, port the upper side. The armour of each side, of the bow and of the stern is its own piece, and inside them
    /// her structure. Every piece is a bar: coloured by the HP it has left (green, amber, red) and as full as that HP — the
    /// sides and the structure empty toward the stern, the bow and the stern toward the hull; shot away — dark. No numbers
    /// (#189). A whole piece is a calm bone colour: colour comes with damage. A piece that has just been hit flashes.
    /// Beside the plan her rig (DrawRig), under all of it a dark plate (Plate); everything of the panel is drawn through
    /// the shape's Fade, so the whole of it is a little see-through. Drawn into a HudShape (UI Toolkit, #293) by ShipDamage's panel
    /// for the player's ship and the picked enemy, and by the replay through HudShape.DrawNow.
    /// </summary>
    public static class ShipStatusPanel
    {
        /// <summary>Height of the plan for its width.</summary>
        public const float Aspect = 0.2f;

        /// <summary>Her sides on the plan, of its width: from the stern piece to the bow piece (her guns go along them).</summary>
        public const float SideFrom = 0.12f, SideTo = 0.80f;
        // #250: the masks in one texture, so a whole panel is one draw: the six masks of the plan one over
        // another, the mast, a white patch; each with its edge pixels repeated round it
        const int AtlasEdge = 2, AtlasW = TexW + 2 * AtlasEdge, MaskH = TexH + 2 * AtlasEdge;
        const int MastY = 6 * MaskH, WhiteY = MastY + MastH + 2 * AtlasEdge, AtlasH = WhiteY + 8;
        static Texture2D atlas;
        /// <summary>The panels' texture.</summary>
        public static Texture2D Atlas { get { if (atlas == null) Build(); return atlas; } }
        /// <summary>The middle of its white patch.</summary>
        public static readonly Rect White = new Rect(4f / AtlasW, (WhiteY + 4f) / AtlasH, 0f, 0f);

        /// <summary>A part (0..1) of the picture w × h px at row y of the atlas.</summary>
        static Rect Part(int y, int w, int h, float u0, float v0, float u1, float v1) =>
            Rect.MinMaxRect((AtlasEdge + u0 * w) / AtlasW, (y + AtlasEdge + v0 * h) / AtlasH, (AtlasEdge + u1 * w) / AtlasW, (y + AtlasEdge + v1 * h) / AtlasH);

        static void Put(Color32[] to, int y, Color32[] px, int w, int h)
        {
            for (int j = -AtlasEdge; j < h + AtlasEdge; j++)
                for (int i = -AtlasEdge; i < w + AtlasEdge; i++)
                    to[(y + AtlasEdge + j) * AtlasW + AtlasEdge + i] = px[Mathf.Clamp(j, 0, h - 1) * w + Mathf.Clamp(i, 0, w - 1)];
        }

        const int TexW = 256, TexH = 88;
        // The plan, px of the mask: the stern and bow pieces, how thick the sides are, the gap between pieces
        const float SternEnd = SideFrom * TexW, BowStart = SideTo * TexW, Shell = 17f, Gap = 1.3f;
        // order: port, starboard, bow, stern (ShipDamage.HullPart), then the structure and the whole hull (the backing)
        const int Structure = 4, Whole = 5;

        static readonly Color Good = new Color(0.80f, 0.77f, 0.68f), Worn = new Color(0.96f, 0.76f, 0.20f),
                              Bad = new Color(0.95f, 0.22f, 0.13f), Gone = new Color(0.27f, 0.07f, 0.05f),
                              Empty = new Color(0.10f, 0.10f, 0.10f, 0.85f), Back = new Color(0f, 0f, 0f, 0.6f),
                              Frame = new Color(0.94f, 0.88f, 0.72f);

        /// <summary>Calm bone while whole, then amber to red by the HP left, 0..1 (was green while whole; #189).</summary>
        public static Color HealthColor(float health) =>
            health >= 0.55f ? Color.Lerp(Worn, Good, Mathf.InverseLerp(0.55f, 0.9f, health)) : Color.Lerp(Bad, Worn, Mathf.InverseLerp(0.15f, 0.55f, health));

        /// <summary>Half the hull's breadth at u (0 = stern .. 1 = bow), 0..1.</summary>
        static float HalfBreadth(float u)
        {
            if (u < 0f || u > 1f) return 0f;
            if (u < 0.18f) return Mathf.Lerp(0.74f, 1f, Mathf.SmoothStep(0f, 1f, u / 0.18f));
            if (u < 0.6f) return 1f;
            return Mathf.Pow(Mathf.Max(Mathf.Cos((u - 0.6f) / 0.4f * Mathf.PI * 0.5f), 0f), 0.75f);
        }

        /// <summary>The piece at a point of the mask: 0..3 armour, 4 structure, -1 outside or in a gap.</summary>
        static int PieceAt(float x, float y)
        {
            float half = HalfBreadth(x / TexW) * (TexH * 0.5f - 2f);
            float edge = half - Mathf.Abs(y - TexH * 0.5f);   // px inside the hull's outline
            if (edge < 0f) return -1;
            if (Mathf.Abs(x - SternEnd) < Gap || Mathf.Abs(x - BowStart) < Gap) return -1;
            if (x < SternEnd) return (int)ShipDamage.HullPart.Stern;
            if (x > BowStart) return (int)ShipDamage.HullPart.Bow;
            if (Mathf.Abs(edge - Shell) < Gap) return -1;
            if (edge > Shell) return Structure;
            return y > TexH * 0.5f ? (int)ShipDamage.HullPart.Port : (int)ShipDamage.HullPart.Starboard;   // texture y runs up: port is the upper side
        }

        static void Build()
        {
            var px = new Color32[6][];
            for (int m = 0; m < 6; m++) px[m] = new Color32[TexW * TexH];
            const int S = 3;   // samples a side for smooth edges
            var count = new int[6];
            for (int y = 0; y < TexH; y++)
                for (int x = 0; x < TexW; x++)
                {
                    System.Array.Clear(count, 0, 6);
                    for (int sy = 0; sy < S; sy++)
                        for (int sx = 0; sx < S; sx++)
                        {
                            float fx = x + (sx + 0.5f) / S, fy = y + (sy + 0.5f) / S;
                            int p = PieceAt(fx, fy);
                            if (p >= 0) count[p]++;
                            if (HalfBreadth(fx / TexW) * (TexH * 0.5f - 2f) - Mathf.Abs(fy - TexH * 0.5f) > -1.6f && fx > 0.5f && fx < TexW - 0.5f) count[Whole]++;
                        }
                    for (int m = 0; m < 6; m++)
                        px[m][y * TexW + x] = new Color32(255, 255, 255, (byte)(255 * count[m] / (S * S)));
                }
            var all = new Color32[AtlasW * AtlasH];
            for (int k = WhiteY * AtlasW; k < all.Length; k++) all[k] = new Color32(255, 255, 255, 255);
            for (int m = 0; m < 6; m++) Put(all, m * MaskH, px[m], TexW, TexH);
            Put(all, MastY, MastPixels(), MastW, MastH);
            atlas = new Texture2D(AtlasW, AtlasH, TextureFormat.RGBA32, false) { name = "Ship panels", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            atlas.SetPixels32(all);
            atlas.Apply(false, true);
        }

        /// <summary>Piece <paramref name="m"/> as full as <paramref name="fill"/> (0..1).</summary>
        static void Piece(SailingGame.UI.Toolkit.HudShape to, Rect r, int m, Color c, float fill = 1f)
        {
            if (fill <= 0f || c.a <= 0f) return;
            if (fill >= 1f) { to.Quad(r, Atlas, Part(m * MaskH, TexW, TexH, 0f, 0f, 1f, 1f), c); return; }
            // What is left of it, as a span of the mask: the bow keeps its part by the hull, so does the stern; the sides and
            // the structure keep their after part
            float s = SternEnd / TexW, b = BowStart / TexW, u0, u1;
            if (m == (int)ShipDamage.HullPart.Bow) { u0 = b; u1 = b + (1f - b) * fill; }
            else if (m == (int)ShipDamage.HullPart.Stern) { u0 = s - s * fill; u1 = s; }
            else { u0 = s; u1 = s + (b - s) * fill; }
            to.Quad(new Rect(r.x + r.width * u0, r.y, r.width * (u1 - u0), r.height), Atlas, Part(m * MaskH, TexW, TexH, u0, 0f, u1, 1f), c);
        }

        /// <summary>
        /// Her hull's plan in <paramref name="r"/> (height = width × Aspect).
        /// </summary>
        public static void Draw(SailingGame.UI.Toolkit.HudShape to, Rect r, ShipDamage d)
        {
            for (int i = 0; i < ShipDamage.PartCount; i++) { live[i] = d.ArmourHealth((ShipDamage.HullPart)i); liveHit[i] = d.PartHitTime(i); }
            Draw(to, r, live, d.Foundering && d.StructureHP <= 0f ? 0f : d.StructureHealth, liveHit, d.StructureHitTime);
        }

        // A mast under sail, seen from abeam, her bow to the right like the plan's: the mask, px (y up) — the pole and three
        // square sails edge-on, each bellying forward of the pole and smaller than the one under it
        const int MastW = 40, MastH = 64;
        const float PoleX = 10f;

        static bool InSail(float dx, float y, float y0, float y1, float belly)
        {
            if (y < y0 || y > y1) return false;
            float curve = Mathf.Sin(Mathf.PI * (y - y0) / (y1 - y0));
            return dx > -2.5f + 0.3f * belly * curve && dx < 3.5f + belly * Mathf.Pow(curve, 0.6f);
        }

        static bool InMast(float x, float y)
        {
            float dx = x - PoleX;
            return Mathf.Abs(dx) < 1.2f                 // the pole
                || InSail(dx, y, 5f, 24f, 22f)          // course
                || InSail(dx, y, 27f, 44f, 17.5f)       // topsail
                || InSail(dx, y, 47f, 60f, 12.5f);       // topgallant
        }

        static Color32[] MastPixels()
        {
            var px = new Color32[MastW * MastH];
            const int S = 3;
            for (int y = 0; y < MastH; y++)
                for (int x = 0; x < MastW; x++)
                {
                    int count = 0;
                    for (int sy = 0; sy < S; sy++)
                        for (int sx = 0; sx < S; sx++)
                            if (InMast(x + (sx + 0.5f) / S, y + (sy + 0.5f) / S)) count++;
                    px[y * MastW + x] = new Color32(255, 255, 255, (byte)(255 * count / (S * S)));
                }
            return px;
        }

        /// <summary>
        /// Her rig beside the plan (#189): in <paramref name="r"/> a mast under sail for each entry of
        /// <paramref name="health"/> (0..1, the foremast first — it stands toward the bow, on the right), all on the lower
        /// edge. Each is a bar: full canvas while whole, emptying from the top down; gone — grey.
        /// </summary>
        public static void DrawRig(SailingGame.UI.Toolkit.HudShape to, Rect r, float[] health, Color canvas, Color gone)
        {
            Rect whole = Part(MastY, MastW, MastH, 0f, 0f, 1f, 1f);
            int n = health.Length;
            float step = r.width / n;
            for (int i = 0; i < n; i++)
            {
                float t = n > 1 ? i / (float)(n - 1) : 0.4f;
                float mh = r.height * (1f - 0.22f * Mathf.Abs(t - 0.4f) / 0.6f);     // the main the tallest, the mizzen the shortest
                float mw = Mathf.Min(mh * MastW / MastH, step * 1.05f);
                var m = new Rect(r.xMax - step * (i + 1) + (step - mw) * 0.5f, r.yMax - mh, mw, mh);
                float hp = Mathf.Clamp01(health[i]);
                to.Quad(new Rect(m.x + 1f, m.y + 1f, m.width, m.height), Atlas, whole, Back);
                to.Quad(m, Atlas, whole, hp <= 0f ? gone : Empty);
                if (hp > 0f) to.Quad(new Rect(m.x, m.y + m.height * (1f - hp), m.width, m.height * hp), Atlas, Part(MastY, MastW, MastH, 0f, 0f, 1f, hp), canvas);
            }
        }

        /// <summary>The dark plate under the whole panel (a rounded box of its own): it reads over any sea, and holds its pieces together.</summary>
        public static readonly Color PlateColor = new Color(0.02f, 0.04f, 0.055f, 0.47f);

        /// <summary>A plain rectangle in the panels' texture (its white patch), so it goes out with the masks in one piece.</summary>
        public static void Fill(SailingGame.UI.Toolkit.HudShape to, float x, float y, float w, float h, Color c) => to.Quad(new Rect(x, y, w, h), Atlas, White, c);

        static readonly float[] live = new float[ShipDamage.PartCount], liveHit = new float[ShipDamage.PartCount];

        /// <summary>
        /// The same from plain numbers (the replay): the armour left of port, starboard, bow, stern (0..1), the structure
        /// left (0..1); <paramref name="hitTime"/> (unscaled, per part; null: no flashes).
        /// </summary>
        public static void Draw(SailingGame.UI.Toolkit.HudShape to, Rect r, float[] armour, float st, float[] hitTime, float structureHit)
        {
            float now = Time.unscaledTime;
            Piece(to, new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), Whole, Back);

            // Armour: each piece a bar, as full as the HP it has left and coloured by it; shot away — dark
            for (int i = 0; i < ShipDamage.PartCount; i++)
            {
                float hp = Mathf.Clamp01(armour[i]);
                Color c = HealthColor(hp);
                if (hp < 0.25f) c = Color.Lerp(Gone, c, 0.6f + 0.4f * Mathf.Sin(now * 8f));
                float flash = hitTime != null ? 1f - Mathf.Clamp01((now - hitTime[i]) / 0.45f) : 0f;
                Piece(to, r, i, Color.Lerp(hp <= 0f ? Gone : Empty, Color.white, flash * 0.5f));
                Piece(to, r, i, Color.Lerp(c, Color.white, flash * 0.8f), hp);
            }
            // Structure: a bar inside her, emptying toward the stern; low — it blinks
            Piece(to, r, Structure, Empty);
            Color sc = Color.Lerp(HealthColor(st), Frame, 0.25f);
            if (st < 0.25f) sc.a = 0.6f + 0.4f * Mathf.Sin(now * 8f);
            float sflash = 1f - Mathf.Clamp01((now - structureHit) / 0.45f);
            Piece(to, r, Structure, Color.Lerp(sc, Color.white, sflash * 0.8f), st);
        }
    }
}
