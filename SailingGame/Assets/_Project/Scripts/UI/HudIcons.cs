using System;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// Small HUD icons drawn in code (no image files): a gun, a round shot, a chain shot, grapeshot, a sailor.
    /// Shapes are signed-distance fields, so the edges are smooth at any size they are made at.
    /// </summary>
    public static class HudIcons
    {
        static Texture2D gun, round, chain, grape, white, crew, flame, hammer, leak, drop, trash;

        public static Texture2D White => white != null ? white : white = Texture2D.whiteTexture;

        /// <summary>A gun on its carriage, muzzle to the left (white: tint it with GUI.color).</summary>
        public static Texture2D Gun => gun != null ? gun : gun = Make(64, 32, (x, y) =>
        {
            // Barrel: a tapered tube, breech on the right, muzzle swell on the left
            float barrel = TaperedCapsule(x, y, 54f, 19f, 8f, 19f, 6.5f, 4.5f);
            float swell = Capsule(x, y, 7f, 19f, 10f, 19f, 5.5f);
            float cascabel = Circle(x, y, 57f, 19f, 3f);
            // Carriage (a low block under the barrel) and two trucks (wheels)
            float carriage = Box(x, y, 40f, 12.5f, 14f, 4f, 1.5f);
            float wheel1 = Circle(x, y, 30f, 7f, 5.5f), wheel2 = Circle(x, y, 50f, 7f, 5.5f);
            float d = Min(barrel, swell, cascabel, carriage, wheel1, wheel2);
            return new Color(1f, 1f, 1f, Cover(d));
        });

        /// <summary>A round shot: one dark iron ball.</summary>
        public static Texture2D RoundShot => round != null ? round : round = Make(64, 64, (x, y) => Ball(x, y, 32f, 32f, 17f));

        /// <summary>Chain shot: two half-balls joined by a chain.</summary>
        public static Texture2D ChainShot => chain != null ? chain : chain = Make(64, 64, (x, y) =>
        {
            // Halves: discs cut flat on the inner side, at the ends of a diagonal
            Color a = HalfBall(x, y, 15f, 47f, 11f, new Vector2(1f, -1f));
            Color b = HalfBall(x, y, 49f, 17f, 11f, new Vector2(-1f, 1f));
            // Chain: links along a sagging line between the flat faces
            float links = float.MaxValue;
            for (int i = 0; i <= 5; i++)
            {
                float t = i / 5f;
                float cx = Mathf.Lerp(22f, 42f, t), cy = Mathf.Lerp(40f, 24f, t) - Mathf.Sin(t * Mathf.PI) * 5f;
                links = Mathf.Min(links, Mathf.Abs(Circle(x, y, cx, cy, 2.6f)) - 0.9f);
            }
            Color c = new Color(0.62f, 0.62f, 0.6f, Cover(links));
            return Over(Over(c, a), b);
        });

        /// <summary>Grapeshot: a cluster of small balls.</summary>
        public static Texture2D Grapeshot => grape != null ? grape : grape = Make(64, 64, (x, y) =>
        {
            Color c = Color.clear;
            // Back to front, so the lower balls sit in front
            Vector3[] balls =
            {
                new Vector3(24f, 44f, 8f), new Vector3(40f, 44f, 8f), new Vector3(32f, 36f, 8f),
                new Vector3(18f, 30f, 8f), new Vector3(46f, 30f, 8f), new Vector3(32f, 24f, 8f),
                new Vector3(22f, 16f, 8f), new Vector3(42f, 16f, 8f), new Vector3(32f, 10f, 7f),
            };
            foreach (var b in balls) c = Over(Ball(x, y, b.x, b.y, b.z), c);
            return c;
        });

        /// <summary>A sailor: head and shoulders (white: tint it with GUI.color).</summary>
        public static Texture2D Crew => crew != null ? crew : crew = Make(64, 64, (x, y) =>
        {
            float head = Circle(x, y, 32f, 45f, 10.5f);
            float body = Box(x, y, 32f, 13f, 18f, 14f, 10f);
            body = Mathf.Max(body, -Circle(x, y, 32f, 45f, 14f));   // a thin gap under the head
            return new Color(1f, 1f, 1f, Cover(Mathf.Min(head, body)));
        });

        /// <summary>A flame: an outer orange tongue, a yellow core (for "fight the fire").</summary>
        public static Texture2D Flame => flame != null ? flame : flame = Make(64, 64, (x, y) =>
        {
            // A teardrop: round at the bottom, drawn up to a point, the tip leaning a little
            float outer = Mathf.Min(Circle(x, y, 32f, 22f, 15f), TaperedCapsule(x, y, 32f, 24f, 37f, 58f, 13f, 0.5f));
            outer = Mathf.Min(outer, TaperedCapsule(x, y, 22f, 22f, 17f, 44f, 7f, 0.5f));   // a side tongue
            float inner = Mathf.Min(Circle(x, y, 32f, 19f, 8.5f), TaperedCapsule(x, y, 32f, 20f, 34f, 42f, 7.5f, 0.5f));
            float t = Mathf.Clamp01((y - 8f) / 50f);
            Color o = new Color(1f, Mathf.Lerp(0.42f, 0.2f, t), 0.08f, Cover(outer));
            Color i = new Color(1f, Mathf.Lerp(0.95f, 0.75f, t), 0.45f, Cover(inner));
            return Over(i, o);
        });

        /// <summary>A carpenter's hammer: wooden handle, iron head (for "repairs").</summary>
        public static Texture2D Hammer => hammer != null ? hammer : hammer = Make(64, 64, (x, y) =>
        {
            // Turned 40 degrees: handle from the lower left, head at the upper right
            float a = 40f * Mathf.Deg2Rad, ca = Mathf.Cos(a), sa = Mathf.Sin(a);
            float dx = x - 32f, dy = y - 32f;
            float u = dx * ca + dy * sa, v = -dx * sa + dy * ca;   // u along the handle, v across
            float handle = Box(u, v, -4f, 0f, 22f, 3.6f, 3f);
            float head = Min(Box(u, v, 18f, 0f, 6f, 13f, 1.5f), Box(u, v, 18f, 14f, 4f, 4f, 1f));
            float claw = Box(u, v, 18f, -15f, 3f, 5f, 2.5f);
            Color wood = new Color(0.72f, 0.5f, 0.28f, Cover(handle));
            Color iron = new Color(0.78f, 0.8f, 0.84f, Cover(Mathf.Min(head, claw)));
            return Over(iron, wood);
        });

        static Texture2D anchor;
        /// <summary>An anchor (for "haul her off the ground").</summary>
        public static Texture2D Anchor => anchor != null ? anchor : anchor = Make(64, 64, (x, y) =>
        {
            float ring = Mathf.Abs(Circle(x, y, 32f, 54f, 4.5f)) - 1.7f;
            float shank = Box(x, y, 32f, 29f, 2.6f, 21f, 1f);
            float stock = Box(x, y, 32f, 43f, 11f, 2.2f, 1.5f);
            float arms = Mathf.Max(Mathf.Abs(Circle(x, y, 32f, 28f, 19f)) - 2.6f, y - 25f);
            float flukes = Mathf.Min(Box(x, y, 14f, 25f, 5.5f, 3f, 2f), Box(x, y, 50f, 25f, 5.5f, 3f, 2f));
            return new Color(0.78f, 0.8f, 0.84f, Cover(Min(ring, shank, stock, arms, flukes)));
        });

        /// <summary>A hole below the waterline: a plank side with a dark hole, the sea line across it, water pouring in.</summary>
        public static Texture2D Leak => leak != null ? leak : leak = Make(64, 64, (x, y) =>
        {
            float side = Box(x, y, 32f, 32f, 28f, 26f, 4f);
            Color wood = new Color(0.62f, 0.44f, 0.26f, Cover(side));
            if (Mathf.Repeat(y, 13f) < 1.2f) wood = new Color(0.4f, 0.27f, 0.15f, wood.a);   // plank seams
            Color sea = new Color(0.15f, 0.45f, 0.85f, Cover(side) * (y < 38f ? 0.75f : 0f));
            Color hole = new Color(0.05f, 0.04f, 0.03f, Cover(Circle(x, y, 32f, 24f, 9f)));
            float line = Cover(Mathf.Abs(y - 38f) - 1.3f) * Cover(side);
            Color wave = new Color(0.75f, 0.9f, 1f, line);
            return Over(wave, Over(hole, Over(sea, wood)));
        });

        /// <summary>A drop of water (white: tint it with GUI.color): the water in her hold on the status panel.</summary>
        public static Texture2D Drop => drop != null ? drop : drop = Make(64, 64, (x, y) =>
        {
            float d = float.MaxValue;
            for (int k = 0; k <= 8; k++) { float t = k / 8f; d = Mathf.Min(d, Circle(x, y, 32f, 22f + 34f * t, 16f * (1f - t) + 0.5f)); }
            return new Color(1f, 1f, 1f, Cover(d));
        });

        public static Texture2D Ammo(int kind) => kind switch { 1 => ChainShot, 2 => Grapeshot, _ => RoundShot };

        /// <summary>A dustbin (white: tint it with GUI.color): delete.</summary>
        public static Texture2D Trash => trash != null ? trash : trash = Make(64, 64, (x, y) =>
        {
            float can = Box(x, y, 32f, 25f, 17f, 21f, 4f), lid = Box(x, y, 32f, 51f, 24f, 3f, 2f), grip = Box(x, y, 32f, 57f, 8f, 3f, 2f);
            float ribs = Min(Box(x, y, 24f, 25f, 2f, 14f, 1f), Box(x, y, 32f, 25f, 2f, 14f, 1f), Box(x, y, 40f, 25f, 2f, 14f, 1f));
            return new Color(1f, 1f, 1f, Mathf.Max(Cover(Mathf.Min(lid, grip)), Cover(can) * (1f - Cover(ribs))));
        });

        // ------------------------------------------------------------------ drawing

        static Texture2D Make(int w, int h, Func<float, float, Color> shade)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            var px = new Color[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    px[y * w + x] = shade(x + 0.5f, y + 0.5f);
            tex.SetPixels(px);
            tex.Apply(true, true);
            tex.hideFlags = HideFlags.HideAndDontSave;
            return tex;
        }

        /// <summary>An iron ball, lit from the upper left.</summary>
        static Color Ball(float x, float y, float cx, float cy, float r)
        {
            float d = Circle(x, y, cx, cy, r);
            float a = Cover(d);
            if (a <= 0f) return Color.clear;
            Vector2 n = new Vector2(x - cx, y - cy) / r;
            float z = Mathf.Sqrt(Mathf.Max(0f, 1f - n.sqrMagnitude));
            float light = Mathf.Clamp01(Vector3.Dot(new Vector3(n.x, n.y, z), new Vector3(-0.5f, 0.55f, 0.67f)));
            float g = 0.16f + 0.5f * light + 0.35f * Mathf.Pow(light, 12f);
            // A light rim so the dark ball reads on a dark background
            float rim = Mathf.Clamp01(1f - Mathf.Abs(d + 1f) / 1.2f) * 0.35f;
            g = Mathf.Max(g, rim + 0.25f * (1f - z));
            return new Color(g, g, g * 1.02f, a);
        }

        static Color HalfBall(float x, float y, float cx, float cy, float r, Vector2 inward)
        {
            Color c = Ball(x, y, cx, cy, r);
            // Cut the disc flat on the side facing the chain
            float cut = Vector2.Dot(new Vector2(x - cx, y - cy), inward.normalized) - r * 0.35f;
            c.a *= Cover(cut);
            return c;
        }

        static Color Over(Color top, Color under)
        {
            float a = top.a + under.a * (1f - top.a);
            if (a <= 1e-5f) return Color.clear;
            Color c = (top * top.a + under * under.a * (1f - top.a)) / a;
            c.a = a;
            return c;
        }

        /// <summary>Coverage of a pixel from its signed distance (negative = inside).</summary>
        static float Cover(float d) => Mathf.Clamp01(0.5f - d);
        static float Min(params float[] d) { float m = float.MaxValue; foreach (float v in d) m = Mathf.Min(m, v); return m; }
        static float Circle(float x, float y, float cx, float cy, float r) => Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - r;

        static float Capsule(float x, float y, float ax, float ay, float bx, float by, float r) =>
            TaperedCapsule(x, y, ax, ay, bx, by, r, r);

        static float TaperedCapsule(float x, float y, float ax, float ay, float bx, float by, float ra, float rb)
        {
            Vector2 p = new Vector2(x - ax, y - ay), ab = new Vector2(bx - ax, by - ay);
            float t = Mathf.Clamp01(Vector2.Dot(p, ab) / Mathf.Max(ab.sqrMagnitude, 1e-5f));
            return (p - ab * t).magnitude - Mathf.Lerp(ra, rb, t);
        }

        static float Box(float x, float y, float cx, float cy, float hx, float hy, float round)
        {
            float qx = Mathf.Abs(x - cx) - hx + round, qy = Mathf.Abs(y - cy) - hy + round;
            return new Vector2(Mathf.Max(qx, 0f), Mathf.Max(qy, 0f)).magnitude + Mathf.Min(Mathf.Max(qx, qy), 0f) - round;
        }
    }
}
