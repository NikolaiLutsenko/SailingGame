using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The hull of a ship in the status panel (MECHANICS.md M3.8): her plan seen from above, stern on the left, bow on the
    /// right, port the upper side. The armour of each side, of the bow and of the stern is its own piece, coloured by the
    /// HP it has left (green, amber, red; shot away — dark); inside them her structure, a bar that empties toward the stern.
    /// A piece that has just been hit flashes. Drawn by ShipDamage.OnGUI for the player's ship and the picked enemy.
    /// </summary>
    public static class ShipStatusPanel
    {
        /// <summary>Height of the plan for its width.</summary>
        public const float Aspect = 0.34f;

        const int TexW = 256, TexH = 88;
        // The plan, px of the mask: the stern and bow pieces, how thick the sides are, the gap between pieces
        const float SternEnd = 0.12f * TexW, BowStart = 0.80f * TexW, Shell = 17f, Gap = 1.3f;
        // order: port, starboard, bow, stern (ShipDamage.HullPart), then the structure and the whole hull (the backing)
        const int Structure = 4, Whole = 5;
        static Texture2D[] masks;

        static readonly Color Good = new Color(0.42f, 0.82f, 0.30f), Worn = new Color(0.96f, 0.76f, 0.20f),
                              Bad = new Color(0.95f, 0.22f, 0.13f), Gone = new Color(0.27f, 0.07f, 0.05f),
                              Empty = new Color(0.10f, 0.10f, 0.10f, 0.85f), Back = new Color(0f, 0f, 0f, 0.6f),
                              Frame = new Color(0.94f, 0.88f, 0.72f);
        static GUIStyle text;

        /// <summary>Green to amber to red by the HP left, 0..1.</summary>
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
            masks = new Texture2D[6];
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
            for (int m = 0; m < 6; m++)
            {
                masks[m] = new Texture2D(TexW, TexH, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
                masks[m].SetPixels32(px[m]);
                masks[m].Apply(false, true);
            }
        }

        static void Piece(Rect r, int m, Color c, float fill = 1f)
        {
            if (fill <= 0f || c.a <= 0f) return;
            GUI.color = c;
            if (fill >= 1f) GUI.DrawTexture(r, masks[m]);
            else
            {
                // The structure empties toward the stern: only its part between the two end pieces is the bar
                float u0 = SternEnd / TexW, u1 = u0 + (BowStart - SternEnd) / TexW * fill;
                GUI.DrawTextureWithTexCoords(new Rect(r.x, r.y, r.width * u1, r.height), masks[m], new Rect(0f, 0f, u1, 1f));
            }
        }

        static void Number(Rect r, string s, int size, Color c)
        {
            text ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, clipping = TextClipping.Overflow, wordWrap = false };
            text.fontSize = size;
            text.normal.textColor = new Color(0f, 0f, 0f, 0.85f * c.a);
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), s, text);
            text.normal.textColor = c;
            GUI.Label(r, s, text);
        }

        static readonly string[] percent = new string[101];
        static string Percent(float health)
        {
            int p = Mathf.Clamp(Mathf.CeilToInt(health * 100f - 0.001f), 0, 100);
            return percent[p] ??= p.ToString();
        }

        /// <summary>
        /// Her hull's plan in <paramref name="r"/> (height = width × Aspect). <paramref name="numbers"/>: the HP of each
        /// piece written on it (armour in %, the structure in HP) — for a panel big enough to read.
        /// </summary>
        public static void Draw(Rect r, ShipDamage d, bool numbers, ref string structureText, ref int structureShown)
        {
            for (int i = 0; i < ShipDamage.PartCount; i++) { live[i] = d.ArmourHealth((ShipDamage.HullPart)i); liveHit[i] = d.PartHitTime(i); }
            Draw(r, live, d.Foundering && d.StructureHP <= 0f ? 0f : d.StructureHealth, d.StructureHP, liveHit, d.StructureHitTime, numbers, ref structureText, ref structureShown);
        }

        static readonly float[] live = new float[ShipDamage.PartCount], liveHit = new float[ShipDamage.PartCount];

        /// <summary>
        /// The same from plain numbers (the replay): the armour left of port, starboard, bow, stern (0..1), the structure
        /// left (0..1 and HP); <paramref name="hitTime"/> (unscaled, per part; null: no flashes).
        /// </summary>
        public static void Draw(Rect r, float[] armour, float st, float structureHP, float[] hitTime, float structureHit, bool numbers,
                                ref string structureText, ref int structureShown)
        {
            if (masks == null || masks[0] == null) Build();
            var old = GUI.color;
            float now = Time.unscaledTime;
            Piece(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), Whole, Back);

            // Armour: each piece by the HP it has left
            for (int i = 0; i < ShipDamage.PartCount; i++)
            {
                float hp = armour[i];
                Color c = hp <= 0f ? Gone : HealthColor(hp);
                if (hp > 0f && hp < 0.25f) c = Color.Lerp(Gone, c, 0.6f + 0.4f * Mathf.Sin(now * 8f));
                float flash = hitTime != null ? 1f - Mathf.Clamp01((now - hitTime[i]) / 0.45f) : 0f;
                Piece(r, i, Color.Lerp(c, Color.white, flash * 0.8f));
            }
            // Structure: a bar inside her, emptying toward the stern; low — it blinks
            Piece(r, Structure, Empty);
            Color sc = Color.Lerp(HealthColor(st), Frame, 0.25f);
            if (st < 0.25f) sc.a = 0.6f + 0.4f * Mathf.Sin(now * 8f);
            float sflash = 1f - Mathf.Clamp01((now - structureHit) / 0.45f);
            Piece(r, Structure, Color.Lerp(sc, Color.white, sflash * 0.8f), st);

            if (numbers)
            {
                GUI.color = Color.white;   // (the last piece's tint is not the text's)
                float k = r.width / TexW;
                int small = Mathf.Max(10, Mathf.RoundToInt(r.height * 0.17f)), big = Mathf.Max(13, Mathf.RoundToInt(r.height * 0.3f));
                float mid = (SternEnd + BowStart) * 0.5f * k, band = Shell * k;
                Number(new Rect(r.x + mid - 30f, r.y + 2f * k, 60f, band), Percent(armour[(int)ShipDamage.HullPart.Port]), small, Color.white);
                Number(new Rect(r.x + mid - 30f, r.yMax - 2f * k - band, 60f, band), Percent(armour[(int)ShipDamage.HullPart.Starboard]), small, Color.white);
                Number(new Rect(r.x, r.y, SternEnd * k, r.height), Percent(armour[(int)ShipDamage.HullPart.Stern]), small, Color.white);
                Number(new Rect(r.x + BowStart * k, r.y, (TexW - BowStart) * k * 0.62f, r.height), Percent(armour[(int)ShipDamage.HullPart.Bow]), small, Color.white);
                int hpNow = Mathf.CeilToInt(structureHP);
                if (structureText == null || structureShown != hpNow) { structureShown = hpNow; structureText = hpNow.ToString(); }
                Number(new Rect(r.x + mid - 40f, r.y + band, 80f, r.height - band * 2f), structureText, big, Color.white);
            }
            GUI.color = old;
        }
    }
}
