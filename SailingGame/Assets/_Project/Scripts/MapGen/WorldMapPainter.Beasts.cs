using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SailingGame.MapGen
{
    // The engravings in the empty sea of the career's paper map (MECHANICS.md M22.7, #327): the large beasts and wonders by
    // their rules, then the small ones, in little scenes and round the large.
    public static partial class WorldMapPainter
    {
        /// <summary>An engraving to be set in the empty sea (Tools/MapGenPreview/engraving.py makes the file).</summary>
        public sealed class Engraving
        {
            public readonly string name;
            public readonly int width, height;
            readonly byte[] data;   // from 8: row 0 = bottom; 0 = outside, 1…255 = its paper…its ink

            public Engraving(string name, byte[] file)
            {
                this.name = name;
                data = file;
                width = BitConverter.ToInt32(file, 0);
                height = BitConverter.ToInt32(file, 4);
                if (width <= 0 || height <= 0 || file.Length != 8 + (long)width * height) throw new ArgumentException("not an engraving");
            }

            /// <summary>The mean over a square <paramref name="wide"/> px a side round a point.</summary>
            public void At(float x, float y, float wide, out float ink, out float body)
            {
                wide = Math.Max(1f, wide);
                float l = x - wide * 0.5f, r = x + wide * 0.5f, b = y - wide * 0.5f, t = y + wide * 0.5f, sum = 0f, on = 0f;
                for (int j = Math.Max(0, (int)Math.Floor(b)); j < Math.Min(height, t); j++)
                {
                    float high = Math.Min(t, j + 1) - Math.Max(b, j);   // the pixels at the square's edges count by their share in it
                    for (int i = Math.Max(0, (int)Math.Floor(l)); i < Math.Min(width, r); i++)
                    {
                        int v = data[8 + j * width + i];
                        if (v == 0) continue;
                        float share = high * (Math.Min(r, i + 1) - Math.Max(l, i));
                        on += share;
                        sum += (v - 1) * share;
                    }
                }
                ink = sum / (254f * wide * wide);
                body = on / (wide * wide);
            }
        }

        struct Beast
        {
            public Engraving picture;
            public float x, z;      // its middle
            public float k;         // m in a px of the picture
            public float hx, hz;    // half its room, m
            public bool mirrored;
            public string kind;
        }

        /// <summary>A beast's side if it were square, so a long one and a tall one look as large; its longest side at most; the sea
        /// kept clear round it, m.</summary>
        const float BeastSize = 19000f, BeastLongest = 33000f, BeastRoom = 1500f;

        /// <summary>So many on a map at most: every world has its own set.</summary>
        const int BeastsMost = 9;
        /// <summary>Sea kept between any two, and between the middles of two alike, m (the user: no two ships side by side).</summary>
        const float Apart = 6000f, AlikeApart = 70000f;
        /// <summary>Farther from the sheet's middle than this share of its side a face looks inwards.</summary>
        const float Outer = 0.15f;
        /// <summary>The wind stands within this of the sheet's western or eastern side, m.</summary>
        const float WindBand = 14000f;

        /// <summary>What an engraving is like, and where it looks as it is drawn: −1 = left, 1 = right, 0 = nowhere.</summary>
        static (string kind, int looks) Of(string name)
        {
            switch (name)
            {
                case "Dutchman": case "ElmoFire": return ("ship", 1);
                case "Maelstrom": case "Fog": return ("ship", 0);   // with ships in them
                case "Dragon": case "Serpent": return ("scaly", -1);
                case "Hippocamp": return ("scaly", 1);
                case "Whale": return (null, -1);
                case "Comet": return (null, -1);
                case "Mermaid": return (null, 1);
                case "Wind": return ("wind", 1);
                default: return (null, 0);
            }
        }

        /// <summary>
        /// Some of them in the empty sea, by the world's seed; one without room is left out. The wind is always there if it has
        /// room, at a side, and blows inwards; the others by the sides look inwards too, in the middle either way. The best of
        /// a few tries: the one with the most of them.
        /// </summary>
        static List<Beast> Place(WorldData w, Rose rose, Engraving[] engravings)
        {
            var rnd = new Random(w.seed ^ 0x5EA5);
            var order = Array.FindAll(engravings, e => !Small(e.name));
            Shuffle(order);
            int wind = Array.FindIndex(order, e => Of(e.name).kind == "wind");
            if (wind > 0) (order[0], order[wind]) = (order[wind], order[0]);

            var lands = new Lands(w);
            // where each has room among the lands
            float half = w.size * (0.5f - 0.08f);   // off the sheet's worn edge
            var all = new Beast[order.Length];
            var free = new List<(float x, float z)>[order.Length];
            for (int q = 0; q < order.Length; q++)
            {
                var e = order[q];
                float k = Math.Min(BeastSize / (float)Math.Sqrt((float)e.width * e.height), BeastLongest / Math.Max(e.width, e.height));
                float hx = e.width * k * 0.5f + BeastRoom, hz = e.height * k * 0.5f + BeastRoom;
                var kind = Of(e.name).kind;
                all[q] = new Beast { picture = e, k = k, hx = hx, hz = hz, kind = kind };
                free[q] = new List<(float x, float z)>();
                for (float z = -half + hz; z <= half - hz; z += 2000f)
                    for (float x = -half + hx; x <= half - hx; x += 2000f)
                        if ((kind != "wind" || Math.Abs(x) >= half - hx - WindBand) && Free(x, z, hx, hz)) free[q].Add((x, z));
            }

            var best = new List<Beast>();
            var room = new List<(float x, float z)>();
            for (int n = 0; n < 30 && best.Count < Math.Min(BeastsMost, order.Length); n++)
            {
                var to = new List<Beast>();
                for (int q = 0; q < order.Length && to.Count < BeastsMost; q++)
                {
                    var b = all[q];
                    room.Clear();
                    foreach (var p in free[q]) if (Fits(to, b, p.x, p.z)) room.Add(p);
                    if (room.Count == 0) continue;
                    (b.x, b.z) = room[rnd.Next(room.Count)];
                    int looks = Of(b.picture.name).looks;
                    b.mirrored = looks != 0 && Math.Abs(b.x) > w.size * Outer ? looks * b.x > 0f : rnd.Next(2) == 0;
                    to.Add(b);
                }
                if (to.Count > best.Count) best = to;
            }
            Fill(best, engravings, rnd, half, (x, z, hx, hz) => Math.Abs(x) + hx < half && Math.Abs(z) + hz < half && Free(x, z, hx, hz));
            return best;

            void Shuffle(Engraving[] a)
            {
                for (int i = a.Length - 1; i > 0; i--) { int j = rnd.Next(i + 1); (a[i], a[j]) = (a[j], a[i]); }
            }

            bool Fits(List<Beast> to, Beast b, float x, float z)
            {
                foreach (var o in to)
                {
                    if (Math.Abs(o.x - x) < o.hx + b.hx + Apart && Math.Abs(o.z - z) < o.hz + b.hz + Apart) return false;
                    if (b.kind != null && b.kind == o.kind && Dist(o.x - x, o.z - z) < AlikeApart) return false;
                }
                return true;
            }

            bool Free(float x, float z, float hx, float hz)
            {
                if (Off(rose.x, rose.z) < rose.radius) return false;
                return lands.Clear(x, z, hx, hz);
                float Off(float px, float pz) => Dist(Math.Max(0f, Math.Abs(px - x) - hx), Math.Max(0f, Math.Abs(pz - z) - hz));
            }
        }

        /// <summary>Where the lands are, by squares: tens of thousands of places are asked about.</summary>
        sealed class Lands
        {
            const float Square = 5000f;
            readonly int n;
            readonly float half;
            readonly WorldData w;
            readonly List<int>[] isles, rows;          // the islands by squares, the mainland's edges by rows
            readonly List<(float x, float z)>[] coast; // the points of its coast and of its islets
            readonly int[] seen;                       // the last question an island was looked at for
            int asked;

            public Lands(WorldData w)
            {
                this.w = w;
                half = w.size * 0.5f;
                n = (int)Math.Ceiling(w.size / Square);
                isles = new List<int>[n * n]; coast = new List<(float, float)>[n * n]; rows = new List<int>[n];
                seen = new int[w.islands.Count];
                for (int k = 0; k < w.islands.Count; k++)
                {
                    var i = w.islands[k];
                    for (int b = At(i.z - i.radius); b <= At(i.z + i.radius); b++)
                        for (int a = At(i.x - i.radius); a <= At(i.x + i.radius); a++) (isles[b * n + a] ??= new List<int>()).Add(k);
                }
                var m = w.mainland;
                for (int a = 0, p = m.Length - 2; a < m.Length; p = a, a += 2)
                {
                    for (int b = At(Math.Min(m[a + 1], m[p + 1])); b <= At(Math.Max(m[a + 1], m[p + 1])); b++) (rows[b] ??= new List<int>()).Add(a);
                }
                foreach (var r in WorldRaster.Mainland(w))
                    for (int a = 0; a < r.Length; a += 2) (coast[At(r[a + 1]) * n + At(r[a])] ??= new List<(float, float)>()).Add((r[a], r[a + 1]));
            }

            int At(float v) => Math.Max(0, Math.Min(n - 1, (int)((v + half) / Square)));

            /// <summary>No land within this box, nor the mainland's coast near it.</summary>
            public bool Clear(float x, float z, float hx, float hz)
            {
                asked++;
                var m = w.mainland;
                for (int b = At(z - hz - BeastRoom); b <= At(z + hz + BeastRoom); b++)
                    for (int a = At(x - hx - BeastRoom); a <= At(x + hx + BeastRoom); a++)
                    {
                        if (isles[b * n + a] is List<int> near)
                            foreach (int k in near)
                            {
                                if (seen[k] == asked) continue;
                                seen[k] = asked;
                                var i = w.islands[k];
                                if (Off(i.x, i.z) < i.radius) return false;
                            }
                        if (coast[b * n + a] is List<(float x, float z)> points)
                            foreach (var p in points) if (Off(p.x, p.z) < BeastRoom) return false;
                    }
                bool inside = false;
                if (rows[At(z)] is List<int> edges)
                    foreach (int a in edges)
                    {
                        int b = a == 0 ? m.Length - 2 : a - 2;
                        if (m[a + 1] > z != m[b + 1] > z && x < m[a] + (m[b] - m[a]) * (z - m[a + 1]) / (m[b + 1] - m[a + 1])) inside = !inside;
                    }
                return !inside;
                float Off(float px, float pz) => Dist(Math.Max(0f, Math.Abs(px - x) - hx), Math.Max(0f, Math.Abs(pz - z) - hz));
            }
        }

        // ------------------------------------------------------------------ the small ones

        /// <summary>M in a px of a small engraving: they are 3…9 km wide.</summary>
        const float SmallScale = 20f;
        /// <summary>Little scenes on a map at most; the sea kept round one's middle, between two of the same picture, and between
        /// two of the same waves, clouds or gusts, m.</summary>
        const int ScenesMost = 20;
        const float SceneApart = 13000f, SameApart = 45000f, SameAirApart = 20000f;

        static readonly string[] SmallKinds = { "Wave", "Cloud", "Gust" };
        static readonly HashSet<string> SmallOnes = new HashSet<string>
        {
            "Gulls", "Flock", "Albatross", "Tern", "GullPair", "Cormorant", "WhaleTail", "Dolphins", "FlyingFish", "Turtle", "Shark", "WhaleBack",
            "Boat", "Barrel", "BrokenMast", "Bottle", "Raft", "Net",
        };
        static bool Small(string name) => SmallOnes.Contains(name) || Array.Exists(SmallKinds, k => name.StartsWith(k, StringComparison.Ordinal));

        /// <summary>One of the pictures and its middle: in a scene px of the small engravings, with a large one shares of its half-sides.
        /// x is the way the scene looks, y up.</summary>
        readonly struct Part
        {
            public readonly string name;
            public readonly float x, y;
            public Part(string name, float x, float y) { this.name = name; this.x = x; this.y = y; }
        }

        // The scenes are close-knit: waves lie like scales, a cloud hides a part of the one behind it. The first is in front.
        // Waves of one kind only in a scene, the same picture again and again: different ones side by side fall out of the drawing, and so do mirrored ones (#327).

        /// <summary>Those with an animal or a man's trace: each once on a map.</summary>
        static readonly Part[][] Tales =
        {
            new[] { new Part("WhaleTail", 0f, 0f), new Part("WaveCross", -225f, -66f), new Part("WaveCross", 205f, -72f), new Part("WaveCross", -20f, -128f), new Part("Gulls", 190f, 130f) },
            new[] { new Part("WhaleBack", 0f, 0f), new Part("WaveSwell", -190f, -112f), new Part("WaveSwell", 185f, -126f), new Part("GullPair", 215f, 105f) },
            new[] { new Part("Dolphins", 0f, 0f), new Part("WaveCross", -240f, -72f), new Part("WaveCross", 205f, -84f), new Part("WaveCross", -30f, -130f) },
            new[] { new Part("FlyingFish", 0f, 0f), new Part("WaveCross", -225f, -92f), new Part("WaveCross", 130f, -124f), new Part("Tern", 230f, 95f) },
            new[] { new Part("Raft", 0f, 0f), new Part("Shark", -300f, -78f), new Part("WaveCross", 60f, -122f), new Part("WaveCross", 285f, -72f) },
            new[] { new Part("BrokenMast", 0f, 0f), new Part("Barrel", 255f, -92f), new Part("WaveCross", -215f, -98f), new Part("WaveCross", 35f, -146f) },
            new[] { new Part("Boat", 0f, 0f), new Part("Net", -315f, -58f), new Part("WaveSwell", -20f, -108f), new Part("WaveSwell", 300f, -70f), new Part("Gulls", 150f, 140f) },
            new[] { new Part("Turtle", 0f, 0f), new Part("WaveSwell", 205f, -88f), new Part("WaveSwell", -190f, -100f) },
            new[] { new Part("Bottle", 0f, 0f), new Part("WaveCross", 225f, -64f), new Part("WaveCross", -205f, -72f), new Part("WaveCross", 25f, -112f) },
            new[] { new Part("Cormorant", 0f, 0f), new Part("WaveCross", 215f, -88f), new Part("WaveCross", -215f, -82f), new Part("WaveCross", 0f, -134f) },
        };
        /// <summary>The sea, the sky and the birds: again and again.</summary>
        static readonly Part[][] Airs =
        {
            new[] { new Part("WaveCrest", -60f, -62f), new Part("WaveCrest", 150f, 10f), new Part("WaveCrest", -175f, 48f) },
            new[] { new Part("CloudLong", 0f, -35f), new Part("CloudTall", 25f, 42f), new Part("CloudPuff", -140f, 28f) },
            new[] { new Part("CloudRain", 0f, 70f), new Part("CloudPuff", 118f, 122f), new Part("CloudPair", -150f, 112f), new Part("WaveChoppy", 95f, -92f), new Part("WaveChoppy", -120f, -116f) },
            new[] { new Part("GustLong", 0f, 62f), new Part("GustCurl", 120f, -22f), new Part("GustShort", -85f, -72f) },
            new[] { new Part("WaveCurls", -15f, -78f), new Part("WaveCurls", -185f, -8f), new Part("WaveCurls", 175f, -14f), new Part("WaveCurls", 5f, 58f) },
            new[] { new Part("CloudPair", 0f, -30f), new Part("CloudLong", 125f, 28f), new Part("CloudPuff", -75f, 52f) },
            new[] { new Part("GustLeaves", 0f, 0f), new Part("GustTwin", -165f, 78f), new Part("GustShort", -110f, -92f) },
            new[] { new Part("WaveChoppy", -20f, -82f), new Part("WaveChoppy", 165f, -8f), new Part("WaveChoppy", -190f, -2f), new Part("WaveChoppy", -10f, 70f) },
            new[] { new Part("Flock", 0f, 0f), new Part("CloudPuff", 185f, -128f), new Part("CloudLong", 70f, -165f) },
            new[] { new Part("CloudPuff", -70f, -30f), new Part("CloudTall", 45f, 28f), new Part("CloudWisp", -190f, 62f), new Part("Albatross", -40f, -150f) },
            new[] { new Part("WaveSwell", 20f, -62f), new Part("WaveSwell", -205f, -8f), new Part("WaveSwell", 215f, -2f), new Part("WaveSwell", 0f, 52f) },
        };

        /// <summary>What goes with a large one, if there is room: the waves carry on its own, the clouds stand behind it.</summary>
        static Part[] With(string name)
        {
            switch (name)
            {
                case "Wind": return new[] { new Part("GustLong", 0.62f, 0.62f), new Part("GustShort", 0.6f, -0.62f), new Part("GustCurl", 1.12f, -0.12f) };
                case "Whale": return new[] { new Part("WaveCross", -0.55f, -1.04f), new Part("WaveCross", 0.12f, -1.16f), new Part("WaveCross", 0.72f, -1.04f), new Part("Gulls", -0.1f, 0.95f) };
                case "Serpent": return new[] { new Part("WaveSwell", -0.62f, -1.1f), new Part("WaveSwell", -0.05f, -1.28f), new Part("WaveSwell", 0.5f, -1.12f) };
                case "Dutchman": return new[] { new Part("CloudPuff", -1.2f, 0.42f), new Part("CloudLong", -0.95f, 0.3f), new Part("CloudTall", -0.85f, 0.5f) };
                case "ElmoFire": return new[] { new Part("CloudRain", 1.05f, 0.62f), new Part("CloudPair", 0.85f, 0.78f), new Part("WaveCross", -0.6f, -1.02f), new Part("WaveCross", 0.25f, -1.1f) };
                case "Mermaid": return new[] { new Part("WaveCross", -0.6f, -1.02f), new Part("WaveCross", 0.2f, -1.12f), new Part("Dolphins", 1.3f, -0.85f), new Part("WaveCross", 0.98f, -1.14f) };
                case "Dragon": return new[] { new Part("WaveSwell", -0.4f, -1.08f), new Part("WaveSwell", 0.25f, -1.2f), new Part("WaveSwell", 0.85f, -1.06f) };
                case "Hippocamp": return new[] { new Part("WaveCross", -0.95f, -1f), new Part("WaveCross", -0.35f, -1.12f), new Part("WaveCross", 0.3f, -1.1f) };
                case "Maelstrom": return new[] { new Part("BrokenMast", 1.2f, -0.55f), new Part("Barrel", 0.98f, -1.02f), new Part("WaveCross", -0.55f, -1.08f) };
                case "Fog": return new[] { new Part("Albatross", 0.45f, 1.5f), new Part("CloudWisp", -0.5f, 1.35f) };
                default: return Array.Empty<Part>();
            }
        }

        delegate bool Clear(float x, float z, float hx, float hz);

        /// <summary>
        /// The small ones: first those that go with the large, then little scenes, each in the emptiest of a few places, until
        /// there is no emptiness left. The gusts blow as the wind's head does.
        /// </summary>
        static void Fill(List<Beast> to, Engraving[] engravings, Random rnd, float reach, Clear clear)
        {
            var byName = new Dictionary<string, Engraving>();
            foreach (var e in engravings) if (Small(e.name)) byName[e.name] = e;
            if (byName.Count == 0) return;
            bool blowsLeft = false;
            foreach (var b in to) if (b.kind == "wind") blowsLeft = b.mirrored;

            foreach (var big in to.ToArray())
            {
                // x is the way it looks: a beast drawn looking left goes the other way unless mirrored
                bool left = Of(big.picture.name).looks < 0 != big.mirrored;
                float w = big.picture.width * big.k * 0.5f, h = big.picture.height * big.k * 0.5f;
                int others = to.Count;
                var with = new List<Beast>();
                foreach (var p in With(big.picture.name))
                    if (Put(p.name, big.x + (left ? -p.x : p.x) * w, big.z + p.y * h, left, big.picture, others, out var b)) with.Add(b);
                to.AddRange(with);
            }

            var tales = Shuffled(Tales);
            var airs = Shuffled(Airs);
            for (int n = 0; n < ScenesMost; n++)
            {
                var parts = n % 2 == 0 && n / 2 < tales.Length ? tales[n / 2] : airs[n / 2 % airs.Length];
                bool windy = Array.Exists(parts, p => Gust(p.name));
                List<Beast> best = null;
                float far = SceneApart;
                for (int t = 0; t < 80; t++)
                {
                    float x = (float)(rnd.NextDouble() - 0.5) * 2f * reach, z = (float)(rnd.NextDouble() - 0.5) * 2f * reach, room = float.MaxValue;
                    foreach (var o in to) room = Math.Min(room, Dist(Math.Max(0f, Math.Abs(o.x - x) - o.hx), Math.Max(0f, Math.Abs(o.z - z) - o.hz)));
                    if (room <= far) continue;
                    bool left = windy ? blowsLeft : Math.Abs(x) > reach * 0.4f ? x > 0f : rnd.Next(2) == 0;
                    var scene = new List<Beast>();
                    foreach (var p in parts)
                    {
                        if (!Put(p.name, x + (left ? -p.x : p.x) * SmallScale, z + p.y * SmallScale, left, null, to.Count, out var b)) break;
                        scene.Add(b);
                    }
                    if (scene.Count < parts.Length) continue;
                    far = room;
                    best = scene;
                }
                if (best != null) to.AddRange(best);
            }

            // clear of the lands and of the first so many others, but for the one it goes with; its own scene it may touch
            bool Put(string name, float x, float z, bool left, Engraving by, int others, out Beast b)
            {
                b = default;
                if (!byName.TryGetValue(name, out var e)) return false;
                b = new Beast { picture = e, k = SmallScale, hx = e.width * SmallScale * 0.5f + 400f, hz = e.height * SmallScale * 0.5f + 400f, mirrored = Gust(name) ? blowsLeft : left, x = x, z = z };
                if (!clear(x, z, b.hx, b.hz)) return false;
                float same = SmallOnes.Contains(name) ? SameApart : SameAirApart;
                for (int i = 0; i < others; i++)
                {
                    var o = to[i];
                    if (o.picture == by) continue;
                    if (Math.Abs(o.x - x) < o.hx + b.hx && Math.Abs(o.z - z) < o.hz + b.hz) return false;
                    if (o.picture == e && Dist(o.x - x, o.z - z) < same) return false;
                }
                return true;
            }

            bool Gust(string name) => name.StartsWith("Gust", StringComparison.Ordinal);

            Part[][] Shuffled(Part[][] from)
            {
                var a = (Part[][])from.Clone();
                for (int i = a.Length - 1; i > 0; i--) { int j = rnd.Next(i + 1); (a[i], a[j]) = (a[j], a[i]); }
                return a;
            }
        }

        /// <summary>Paler than the coasts; its body hides the lines of the winds and those drawn after it.</summary>
        static void Draw(Sheet s, Beast b)
        {
            var e = b.picture;
            float strong = Small(e.name) ? 0.75f : 0.62f;   // the small are of thin lines
            float px = 1f / (b.k * s.k);   // its px in one of the sheet
            float left = s.At(b.x) - e.width * 0.5f / px, low = s.At(b.z) - e.height * 0.5f / px;
            int x0 = Math.Max(s.left, (int)left), x1 = Math.Min(s.Right, (int)(left + e.width / px) + 2), y0 = Math.Max(s.bottom, (int)low), y1 = Math.Min(s.Top, (int)(low + e.height / px) + 2);
            if (x0 >= x1 || y0 >= y1) return;
            Parallel.For(y0, y1, MapThreads.Options, y =>
            {
                for (int x = x0; x < x1; x++)
                {
                    float u = (x + 0.5f - left) * px;
                    e.At(b.mirrored ? e.width - u : u, (y + 0.5f - low) * px, px, out float ink, out float body);
                    if (s.land[s.Index(x, y)] == 3) continue;   // behind another
                    if (body > 0.5f) s.land[s.Index(x, y)] = 3;
                    s.Ink(x, y, ink * strong);
                }
            });
        }
    }
}
