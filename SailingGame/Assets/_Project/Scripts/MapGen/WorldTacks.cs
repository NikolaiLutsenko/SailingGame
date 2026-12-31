using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>How a ship sails in one wind, over the career map: made from her own sails (Ship/SailLaw).</summary>
    public sealed class ShipWind
    {
        /// <summary>The compass bearing the wind comes from, degrees, and its speed, m/s.</summary>
        public readonly float from, wind;
        /// <summary>Her speed by the angle to the wind, 0…180 degrees, m/s over the map; 0 — she makes no way there.</summary>
        public readonly float[] speed;
        /// <summary>The least from one tack to the next, m: shorter, and she has no way to go about again.</summary>
        public readonly float leg;
        /// <summary>What going about costs her, m of close-hauled sailing.</summary>
        public readonly float loss;
        /// <summary>Clear water she wants round the place she goes about at, m: she runs on, is set down, may miss stays.</summary>
        public readonly float room;
        /// <summary>The angle she beats to windward at, degrees, and what she makes good dead to windward then, m/s.</summary>
        public readonly float beat, up;

        public ShipWind(float from, float wind, float[] speed, float leg, float loss, float room)
        {
            this.from = from; this.wind = wind; this.speed = speed; this.leg = leg; this.loss = loss; this.room = room;
            beat = 89f;
            for (int a = 30; a < 90; a++)
            {
                float made = speed[a] * (float)Math.Cos(a * Math.PI / 180);
                if (made > up) { up = made; beat = a; }
            }
        }

        public ShipWind Roomier(float by) => new ShipWind(from, wind, speed, leg * by, loss, room * by);

        /// <summary>Degrees off the wind of a course over the map, signed: over 0 — the wind on her port side.</summary>
        public float Angle(float dx, float dz)
        {
            double a = Math.Atan2(dx, dz) * 180 / Math.PI - from;
            return (float)(a - 360 * Math.Floor((a + 180) / 360));
        }

        public float Speed(float angle)
        {
            float a = Math.Min(180f, Math.Abs(angle));
            int i = Math.Min(179, (int)a);
            return speed[i] + (speed[i + 1] - speed[i]) * (a - i);
        }

        /// <summary>The best speed made good this way, by tacks if that is quicker.</summary>
        public float Good(float angle)
        {
            float a = Math.Abs(angle), v = Speed(a);
            return a < beat ? Math.Max(v, up / (float)Math.Cos(a * Math.PI / 180)) : v;
        }

        /// <summary>Too near the wind to be sailed straight.</summary>
        public bool Close(float angle) => Math.Abs(angle) < beat && Good(angle) > Speed(angle) * 1.1f;
    }

    /// <summary>What <see cref="WorldTacks.Plan"/> found.</summary>
    public sealed class Tacks
    {
        public struct Point
        {
            public float x, z;
            /// <summary>How far along the course that is, m from its start.</summary>
            public float at;
            /// <summary>Lost by going about before the way to this point, m.</summary>
            public float loss;
            /// <summary>Of a beat to windward, not of the course itself; and how far off the wind it was planned, degrees.</summary>
            public bool tack;
            public float off;
        }
        /// <summary>From where she is (not included) on.</summary>
        public readonly List<Point> track = new List<Point>();
        /// <summary>The track comes to the course's end.</summary>
        public bool whole;
        /// <summary>Further on there is no way in this wind: the track ends where she can wait for another.</summary>
        public bool blocked;
        /// <summary>The narrow place she cannot pass, from shore to shore; found — there is one.</summary>
        public bool gate;
        public float ax, az, bx, bz, gateAt;
        /// <summary>Seconds the track takes at ×1.</summary>
        public float time;
        internal int side;
        public int looked;
        /// <summary>The farthest of the course she could come to before a shut place, m along it.</summary>
        public float far;
    }

    /// <summary>
    /// The career ship's way by the wind (MECHANICS.md M22.7, #386): along the plotted course where she can sail it, in tacks
    /// round it where it lies too near the wind. She needs room to go about as she does up close, so a strait dead to
    /// windward can be too narrow for her. The coasts and her shoals in cells of 50 m round the course; any thread, one at a time.
    /// </summary>
    public sealed class WorldTacks
    {
        const float Cell = 50f;
        /// <summary>So far ahead tacks are planned, m: the wind will be another further on.</summary>
        public const float Ahead = 25000f;
        /// <summary>Her tacks leave the course by this share of what is left to windward, within these, m.</summary>
        const float Aside = 0.2f, AsideLeast = 2000f, AsideMost = 10000f;
        /// <summary>Round where she is she may look this far anyway, and back along the course so far, m.</summary>
        const float Around = 4000f, Back = 8000f;
        const int Most = 700000;

        readonly WorldData world;
        readonly float depth;
        readonly WorldFloor floor;
        readonly int n;      // cells of the whole world a side

        // the window
        int left, bottom, width;
        byte[] shut;
        const byte Land = 1, Opened = 2, Shoal = 3, Room = 4;
        /// <summary>Where the course itself goes over a shoal of hers (a port too shallow for her), she tacks over it this far aside, cells.</summary>
        const int ShoalRoom = 6;

        public WorldTacks(WorldData w, float depth)
        {
            world = w;
            this.depth = depth;
            floor = depth > 0f ? WorldFloor.Of(w) : null;
            n = (int)Math.Ceiling(w.size / Cell);
        }

        int C(float world) => (int)Math.Floor(world / Cell + n * 0.5);

        /// <summary>The cells round these places, unless they are here already.</summary>
        void Window(float x0, float z0, float x1, float z1)
        {
            int l = C(x0), r = C(x1), b = C(z0), t = C(z1);
            if (shut != null && l >= left && b >= bottom && r < left + width && t < bottom + width) return;
            const int More = 60;   // 3 km over: the next plan is by the same place
            width = Math.Max(r - l, t - b) + 1 + 2 * More;
            left = (l + r) / 2 - width / 2;
            bottom = (b + t) / 2 - width / 2;
            shut = new byte[width * width];
            float half = n * 0.5f;
            foreach (var rings in WorldRaster.Lands(world))
            {
                float wx0 = float.MaxValue, wx1 = float.MinValue, wz0 = float.MaxValue, wz1 = float.MinValue;
                foreach (var q in rings)
                    for (int a = 0; a < q.Length; a += 2)
                    {
                        wx0 = Math.Min(wx0, q[a]); wx1 = Math.Max(wx1, q[a]);
                        wz0 = Math.Min(wz0, q[a + 1]); wz1 = Math.Max(wz1, q[a + 1]);
                    }
                if (C(wx1) < left || C(wx0) >= left + width || C(wz1) < bottom || C(wz0) >= bottom + width) continue;
                WorldRaster.Fill(rings, n * Cell, n, shut, 1, left, bottom, width);
                foreach (var q in rings)
                    for (int a = 0; a < q.Length; a += 2)
                    {
                        int c = a + 2 < q.Length ? a + 2 : 0;
                        float ax = q[a] / Cell + half - left, az = q[a + 1] / Cell + half - bottom, bx = q[c] / Cell + half - left, bz = q[c + 1] / Cell + half - bottom;
                        if (Math.Max(ax, bx) < 0 || Math.Min(ax, bx) >= width || Math.Max(az, bz) < 0 || Math.Min(az, bz) >= width) continue;
                        WorldRaster.Walk(ax, az, bx, bz, (x, y, _) =>
                        {
                            if (x >= 0 && y >= 0 && x < width && y < width) shut[y * width + x] = 1;
                            return true;
                        });
                    }
            }
            float by = floor != null ? floor.n / (float)n : 0f;
            for (int y = 0; y < width; y++)
                for (int x = 0; x < width; x++)
                {
                    int wx = x + left, wy = y + bottom;
                    if (wx < 2 || wy < 2 || wx >= n - 2 || wy >= n - 2) { shut[y * width + x] = 1; continue; }   // the map's edge
                    if (floor != null && shut[y * width + x] == 0 && floor.At((wx + 0.5f) * by, (wy + 0.5f) * by, out float water, out _, out _) && water < depth) shut[y * width + x] = Shoal;
                }
        }

        /// <summary>The course itself is open, over a shoal too: there is no other way there.</summary>
        void Open(float x0, float z0, float x1, float z1)
        {
            float half = n * 0.5f;
            WorldRaster.Walk(x0 / Cell + half - left, z0 / Cell + half - bottom, x1 / Cell + half - left, z1 / Cell + half - bottom, (x, y, _) =>
            {
                if (x < 0 || y < 0 || x >= width || y >= width) return true;
                byte was = shut[y * width + x];
                if (was == Land || was == Shoal || was == Room) shut[y * width + x] = Opened;
                if (was != Shoal && was != Room) return true;
                for (int b = Math.Max(0, y - ShoalRoom); b <= Math.Min(width - 1, y + ShoalRoom); b++)
                    for (int a = Math.Max(0, x - ShoalRoom); a <= Math.Min(width - 1, x + ShoalRoom); a++)
                        if (shut[b * width + a] == Shoal && (a - x) * (a - x) + (b - y) * (b - y) <= ShoalRoom * ShoalRoom) shut[b * width + a] = Room;
                return true;
            });
        }

        bool Bar(int x, int y) => x < 0 || y < 0 || x >= width || y >= width || shut[y * width + x] == Land || shut[y * width + x] == Shoal;

        internal bool Water(float x, float z) => !Bar(C(x) - left, C(z) - bottom);

        bool Clear(float x0, float z0, float x1, float z1)
        {
            float half = n * 0.5f;
            double ax = x0 / Cell + half - left, ay = z0 / Cell + half - bottom, bx = x1 / Cell + half - left, by = z1 / Cell + half - bottom;
            int x = (int)Math.Floor(ax), y = (int)Math.Floor(ay), ex = (int)Math.Floor(bx), ey = (int)Math.Floor(by);
            double dx = bx - ax, dy = by - ay;
            int sx = dx > 0 ? 1 : -1, sy = dy > 0 ? 1 : -1;
            double stepX = dx != 0 ? Math.Abs(1 / dx) : double.MaxValue, stepY = dy != 0 ? Math.Abs(1 / dy) : double.MaxValue;
            double nextX = dx != 0 ? (dx > 0 ? x + 1 - ax : ax - x) * stepX : double.MaxValue, nextY = dy != 0 ? (dy > 0 ? y + 1 - ay : ay - y) * stepY : double.MaxValue;
            for (int more = Math.Abs(ex - x) + Math.Abs(ey - y); ; more--)
            {
                if (Bar(x, y)) return false;
                if (more <= 0) return true;
                if (nextX < nextY) { x += sx; nextX += stepX; } else { y += sy; nextY += stepY; }
            }
        }

        /// <summary>No shore or shoal of hers within so many metres.</summary>
        bool Away(float x, float z, float r)
        {
            float cx = x / Cell + n * 0.5f - left, cz = z / Cell + n * 0.5f - bottom, c = r / Cell;
            for (int b = (int)Math.Floor(cz - c); b <= (int)Math.Floor(cz + c); b++)
                for (int a = (int)Math.Floor(cx - c); a <= (int)Math.Floor(cx + c); a++)
                {
                    if (!Bar(a, b)) continue;
                    float dx = Math.Max(0f, Math.Max(a - cx, cx - a - 1f)), dz = Math.Max(0f, Math.Max(b - cz, cz - b - 1f));
                    if (dx * dx + dz * dz < c * c) return false;
                }
            return true;
        }

        /// <summary>Open water all round, this far.</summary>
        bool Roomy(float x, float z, float r)
        {
            for (int k = 0; k < 16; k++)
            {
                double a = k * Math.PI / 8;
                if (!Clear(x, z, x + (float)Math.Sin(a) * r, z + (float)Math.Cos(a) * r)) return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ the course

        /// <summary>How far each point of the course is along it, m.</summary>
        public static float[] Lengths(List<(float x, float z)> way)
        {
            var at = new float[way.Count];
            for (int i = 1; i < way.Count; i++) at[i] = at[i - 1] + Far(way[i].x - way[i - 1].x, way[i].z - way[i - 1].z);
            return at;
        }

        static float Far(float x, float z) => (float)Math.Sqrt(x * x + z * z);

        public static (float x, float z) On(List<(float x, float z)> way, float[] at, float s)
        {
            int i = 1;
            while (i < way.Count - 1 && at[i] < s) i++;
            if (way.Count < 2) return way[0];
            float d = at[i] - at[i - 1], t = d > 0f ? Math.Max(0f, Math.Min(1f, (s - at[i - 1]) / d)) : 1f;
            return (way[i - 1].x + (way[i].x - way[i - 1].x) * t, way[i - 1].z + (way[i].z - way[i - 1].z) * t);
        }

        /// <summary>Her way in this wind from where she is.</summary>
        /// <param name="along">how far along the course she is, m</param>
        /// <param name="stops">the points of the course she is to come to themselves (its end is one always)</param>
        /// <param name="heading">her bow, degrees: she does not go about for nothing</param>
        /// <param name="turn">she was to go about here: putting it off has to be worth it</param>
        public Tacks Plan(List<(float x, float z)> way, float along, float x, float z, float heading, ICollection<int> stops, ShipWind w, bool turn = false)
        {
            var at = Lengths(way);
            var made = new Tacks();
            float started = along, end = at[at.Length - 1];
            dueHere = turn;
            made.side = w.Angle((float)Math.Sin(heading * Math.PI / 180), (float)Math.Cos(heading * Math.PI / 180)) >= 0f ? 1 : -1;
            int i = 0;
            while (i < way.Count && at[i] <= along + 1f) i++;
            if (i == way.Count) i--;
            while (true)
            {
                // straight to the next point, if the wind lets her
                float dx = way[i].x - x, dz = way[i].z - z, d = Far(dx, dz), angle = w.Angle(dx, dz);
                Round(x, z, way[i].x, way[i].z, Around);
                Course(way, at, along - Back, at[i] + 1f);
                Open(x, z, x, z);
                if (d < 1f || !w.Close(angle) && w.Speed(angle) > 0f && Clear(x, z, way[i].x, way[i].z))
                {
                    if (d >= 1f)
                    {
                        Add(made, w, way[i].x, way[i].z, at[i], false, ref x, ref z);
                    }
                    along = at[i];
                    if (i == way.Count - 1) { made.whole = true; return made; }
                    if (along - started > Ahead) return made;
                    i++;
                    continue;
                }
                // in tacks: as far as the course goes on near the wind
                int j = i;
                float upTo = at[i];
                while (j < way.Count - 1 && !stops.Contains(j) && upTo - along < Ahead)
                {
                    float ex = way[j + 1].x - way[j].x, ez = way[j + 1].z - way[j].z;
                    if (!w.Close(w.Angle(ex, ez)) && Far(ex, ez) > 1500f) break;
                    upTo = at[++j];
                }
                bool cut = upTo - along > Ahead;
                if (cut) { upTo = along + Ahead; j = i; while (at[j] < upTo) j++; }
                bool exact = !cut && (j == way.Count - 1 || stops.Contains(j));
                float since = 0f;   // the last place she came to: what is before it is over
                foreach (int s in stops) if (at[s] <= along + 1f) since = Math.Max(since, at[s]);
                if (!Beat(way, at, since, along, upTo, exact, w, made, ref x, ref z, out along)) { made.blocked = true; return made; }
                if (exact && j == way.Count - 1) { made.whole = true; return made; }
                i = j;
                while (i < way.Count - 1 && at[i] <= along + 1f) i++;
                if (exact) i = j + 1;
                if (cut || along - started > Ahead) return made;
            }
        }

        void Add(Tacks made, ShipWind w, float x, float z, float at, bool tack, ref float fromX, ref float fromZ)
        {
            float a = w.Angle(x - fromX, z - fromZ), d = Far(x - fromX, z - fromZ), loss = 0f;
            int side = Math.Abs(a) > 179f ? made.side : a >= 0f ? 1 : -1;
            if (side != made.side) loss = Math.Abs(a) <= 90f ? w.loss : w.loss * 0.4f;
            made.side = side;
            made.track.Add(new Tacks.Point { x = x, z = z, at = at, loss = loss, tack = tack, off = Math.Abs(a) });
            made.time += d / Math.Max(w.Speed(a), 0.5f) + loss / Math.Max(w.Speed(w.beat), 0.5f);
            fromX = x; fromZ = z;
        }

        void Round(float x0, float z0, float x1, float z1, float more) =>
            Window(Math.Min(x0, x1) - more, Math.Min(z0, z1) - more, Math.Max(x0, x1) + more, Math.Max(z0, z1) + more);

        void Course(List<(float x, float z)> way, float[] at, float from, float to)
        {
            for (int i = 1; i < way.Count; i++)
                if (at[i] >= from && at[i - 1] <= to) Open(way[i - 1].x, way[i - 1].z, way[i].x, way[i].z);
        }

        // ------------------------------------------------------------------ the tacks

        struct Node
        {
            public float x, z, cost, at, off;
            public int up;           // the node before
            public int key;
            public sbyte side, run;  // the tack she is on, and how much of the least leg she has sailed on it, of 3
            public bool done;
            public sbyte berth;      // room to go about there: 1 yes, −1 no, 0 not looked at yet
        }

        bool dueHere;
        Node[] nodes = new Node[4096];
        int count;
        readonly Dictionary<int, int> byKey = new Dictionary<int, int>();
        readonly Dictionary<int, (float at, float off, bool round)> places = new Dictionary<int, (float, float, bool)>();
        float[] heapKey = new float[4096];
        int[] heapNode = new int[4096];
        int heaped;

        /// <summary>The quickest tacks from where she is to this place of the course, kept near it. False: there is no way; then
        /// <paramref name="made"/> gets the way to where she can wait, and the narrow place.</summary>
        bool Beat(List<(float x, float z)> way, float[] at, float since, float along, float upTo, bool exact, ShipWind w, Tacks made, ref float x, ref float z, out float came)
        {
            // the course as points at most 2 km apart
            var line = new List<(float x, float z, float at)>();
            int first = 0;
            void Put(float s)
            {
                var p = On(way, at, s);
                line.Add((p.x, p.z, s));
            }
            float s0 = Math.Max(since, along - Back), was = s0;
            Put(s0);
            void Upto(float s)
            {
                int parts = Math.Max(1, (int)Math.Ceiling((s - was) / 2000f));
                for (int k = 1; k <= parts; k++) Put(was + (s - was) * k / parts);
                was = s;
            }
            for (int i = 0; i < way.Count; i++)
            {
                if (at[i] <= s0) continue;
                if (at[i] >= upTo) break;
                if (was < along && at[i] > along) { Upto(along); first = line.Count - 1; }
                Upto(at[i]);
            }
            if (was < along) { Upto(along); first = line.Count - 1; }
            Upto(upTo);
            if (exact) for (int i = way.Count - 1; i > 0; i--) if (at[i] <= upTo) { line[line.Count - 1] = (way[i].x, way[i].z, upTo); break; }
            var goal = line[line.Count - 1];
            float aside = Math.Max(AsideLeast, Math.Min(AsideMost, (upTo - along) * Aside));
            Nearest(line, x, z, out _, out float offNow);

            float wx0 = x - Around, wx1 = x + Around, wz0 = z - Around, wz1 = z + Around;
            foreach (var p in line)
            {
                wx0 = Math.Min(wx0, p.x - aside); wx1 = Math.Max(wx1, p.x + aside);
                wz0 = Math.Min(wz0, p.z - aside); wz1 = Math.Max(wz1, p.z + aside);
            }
            Window(wx0, wz0, wx1, wz1);
            Course(way, at, s0, upTo);
            Open(x, z, x, z);

            // The places she may go about at lie on a grid along her two tacks: every course close to the wind is exact
            float step = w.leg / 3f, beat = w.beat;
            double up = w.from * Math.PI / 180, b = beat * Math.PI / 180;
            float ux = (float)Math.Sin(up + b) * step, uz = (float)Math.Cos(up + b) * step, vx = (float)Math.Sin(up - b) * step, vz = (float)Math.Cos(up - b) * step;
            float det = ux * vz - uz * vx, tack = w.loss / Math.Max(w.Speed(beat), 0.1f);
            float ox = x, oz = z;
            Span<int> mi = stackalloc int[] { 1, 0, -1, 0, 1, -1, -1 }, mj = stackalloc int[] { 0, 1, 0, -1, -1, 1, -1 };
            Span<float> far = stackalloc float[7], turn = stackalloc float[7];
            for (int m = 0; m < 7; m++)
            {
                float mx = mi[m] * ux + mj[m] * vx, mz = mi[m] * uz + mj[m] * vz;
                far[m] = Far(mx, mz);
                turn[m] = m == 6 ? 180f : w.Angle(mx, mz);
            }

            count = 0; heaped = 0;
            byKey.Clear(); places.Clear();
            nodes[count++] = new Node { x = x, z = z, up = -1, key = Key(0, 0), side = (sbyte)made.side, run = 3, at = along, off = offNow };
            byKey[Full(nodes[0].key, made.side, 3)] = 0;
            Push(0f, 0);
            int found = -1;
            while (heaped > 0 && count < Most)
            {
                int k = Pop();
                if (nodes[k].done) continue;
                nodes[k].done = true;
                Node e = nodes[k];
                if (e.key == Goal || !exact && e.at > upTo - 2f * step && Far(e.x - goal.x, e.z - goal.z) < 600f) { found = k; break; }
                bool onLine = (e.key & LineBit) != 0;
                if (!onLine)
                {
                    int i = (e.key >> 13) - 4096, j = (e.key & 8191) - 4096;
                    for (int m = 0; m < 7; m++)
                    {
                        int a = i + mi[m], c = j + mj[m];
                        if (a <= -4096 || c <= -4096 || a >= 4096 || c >= 4096) continue;
                        Go(k, Key(a, c), ox + a * ux + c * vx, oz + a * uz + c * vz, turn[m], far[m]);
                    }
                }
                else
                {
                    // off the course, to the places of the grid about
                    float gx = e.x - ox, gz = e.z - oz;
                    int i = (int)Math.Round((gx * vz - gz * vx) / det), j = (int)Math.Round((ux * gz - uz * gx) / det);
                    for (int a = i - 2; a <= i + 2; a++)
                        for (int c = j - 2; c <= j + 2; c++)
                        {
                            float px = ox + a * ux + c * vx, pz = oz + a * uz + c * vz, d = Far(px - e.x, pz - e.z);
                            if (d < step * 0.5f || Math.Abs(a) >= 4096 || Math.Abs(c) >= 4096) continue;
                            Go(k, Key(a, c), px, pz, w.Angle(px - e.x, pz - e.z), d);
                        }
                }
                // straight to the end, and to the course's next points: a strait she can lie through
                if (!(e.x == goal.x && e.z == goal.z)) Straight(k, goal.x, goal.z, Goal, 15000f);
                int next = onLine ? (e.key & ~LineBit) + 1 : first;
                if (!onLine) while (next < line.Count && line[next].at <= e.at) next++;
                for (int q = next; q < Math.Min(line.Count - 1, next + 2); q++) Straight(k, line[q].x, line[q].z, LineBit | q, 5000f);
            }
            made.looked += count;
            dueHere = false;   // only where she is now
            if (found >= 0)
            {
                came = upTo;   // near enough, where it is no stop: the next of the course is ahead
                Track(found, w, made, ref x, ref z);
                return true;
            }

            // No way. How far she could come, the narrow place there, and where to wait for another wind
            float most = Reached(way, at, along, upTo);
            made.far = most;
            Narrow(way, at, most, made);
            float before = made.gate ? Math.Min(made.gateAt, most + 1f) : most;
            came = along;
            int best = 0;
            foreach (float r in new[] { 600f, 300f })
            {
                best = 0;
                float bestAt = float.MinValue;
                for (int k = 0; k < count; k++)
                {
                    float s = nodes[k].at - 0.5f * nodes[k].off;
                    if (nodes[k].at > before || s <= bestAt || !Roomy(nodes[k].x, nodes[k].z, r)) continue;
                    bestAt = s; best = k;
                }
                if (bestAt == float.MinValue) continue;
                if (nodes[0].at - 0.5f * offNow > bestAt - 1500f && Roomy(x, z, r)) best = 0;   // well enough where she is
                break;
            }
            came = nodes[best].at;
            Track(best, w, made, ref x, ref z);
            return false;

            // clear water round the node, enough to go about in; looked at once
            bool Berth(int k)
            {
                if (nodes[k].berth == 0) nodes[k].berth = (sbyte)(Away(nodes[k].x, nodes[k].z, w.room) ? 1 : -1);
                return nodes[k].berth > 0;
            }

            void Straight(int k, float px, float pz, int key, float within)
            {
                float dx = px - nodes[k].x, dz = pz - nodes[k].z, d = Far(dx, dz);
                if (d > within || d < 1f) return;
                float a = w.Angle(dx, dz);
                if (w.Speed(a) > 0f) Go(k, key, px, pz, a, d);
            }

            void Go(int k, int key, float px, float pz, float angle, float d)
            {
                float v = w.Speed(angle);
                if (v <= 0f) return;
                int side = Math.Abs(angle) > 179f ? nodes[k].side : angle > 0f ? 1 : -1, run = nodes[k].run;
                float cost = nodes[k].cost + d / v;
                if (side != nodes[k].side)
                {
                    bool about = Math.Abs(angle) <= 90f;
                    if (about && (run < 3 || k > 0 && !Berth(k))) return;   // where she is now she may anyway
                    cost += about ? tack : tack * 0.4f;
                    run = 0;
                }
                else if (k == 0 && dueHere) cost += 2f * tack;
                run = Math.Min(3, run + Math.Max(1, (int)(d / step + 0.1f)));
                int full = Full(key, side, run);
                if (!places.TryGetValue(key, out var place))
                {
                    Nearest(line, px, pz, out float s, out float off);
                    if (key == Goal) s = upTo;
                    else if (exact) s = Math.Min(s, Math.Max(since, upTo - 100f));   // abeam of the place is not there yet
                    places[key] = place = (s, off, Far(px - ox, pz - oz) <= Around);
                }
                // Farther from the course than she should be: back to it freely, out of a narrow place if there is no other way
                if (place.off > aside && place.off > nodes[k].off + 1f)
                {
                    if (!place.round) return;
                    cost += 3f * d / v;
                }
                bool known = byKey.TryGetValue(full, out int o);
                if (known && (nodes[o].done || nodes[o].cost <= cost + 1e-3f)) return;
                if (!Clear(nodes[k].x, nodes[k].z, px, pz)) return;
                if (!known)
                {
                    if (count == nodes.Length) Array.Resize(ref nodes, count * 2);
                    byKey[full] = o = count++;
                }
                nodes[o] = new Node { x = px, z = pz, cost = cost, at = place.at, off = place.off, up = k, key = key, side = (sbyte)side, run = (sbyte)run };
                float gx = goal.x - px, gz = goal.z - pz, rest = Far(gx, gz);
                Push(cost + (rest > 1f ? rest / Math.Max(w.Good(w.Angle(gx, gz)), 0.1f) : 0f), o);
            }
        }

        const int LineBit = 1 << 26, Goal = LineBit | 0xFFFF;
        static int Key(int i, int j) => (i + 4096) << 13 | (j + 4096);
        static int Full(int key, int side, int run) => key << 3 | (side > 0 ? 4 : 0) | run;

        static void Nearest(List<(float x, float z, float at)> line, float x, float z, out float at, out float off)
        {
            float best = float.MaxValue;
            at = line[0].at;
            for (int i = 1; i < line.Count; i++)
            {
                var a = line[i - 1];
                var b = line[i];
                float dx = b.x - a.x, dz = b.z - a.z, l = dx * dx + dz * dz, t = l > 0f ? Math.Max(0f, Math.Min(1f, ((x - a.x) * dx + (z - a.z) * dz) / l)) : 0f;
                float ex = x - a.x - dx * t, ez = z - a.z - dz * t, d = ex * ex + ez * ez;
                if (d >= best) continue;
                best = d;
                at = a.at + (b.at - a.at) * t;
            }
            off = (float)Math.Sqrt(best);
        }

        /// <summary>The nodes from her to this one as a track, without the corners that are none.</summary>
        void Track(int k, ShipWind w, Tacks made, ref float x, ref float z)
        {
            var p = new List<Node>();
            for (; k > 0; k = nodes[k].up) p.Add(nodes[k]);
            p.Add(nodes[0]);
            p.Reverse();
            float Cost(Node a, Node b) => Far(b.x - a.x, b.z - a.z) / Math.Max(w.Speed(w.Angle(b.x - a.x, b.z - a.z)), 0.01f);
            for (bool less = true; less;)
            {
                less = false;
                for (int i = 1; i + 1 < p.Count; i++)
                {
                    float a = w.Angle(p[i].x - p[i - 1].x, p[i].z - p[i - 1].z), b = w.Angle(p[i + 1].x - p[i].x, p[i + 1].z - p[i].z);
                    bool same = a * b > 0f || Math.Abs(a) + Math.Abs(b) > 200f;   // never a tack taken out
                    if (!same || Cost(p[i - 1], p[i + 1]) > (Cost(p[i - 1], p[i]) + Cost(p[i], p[i + 1])) * 1.002f + 0.01f || !Clear(p[i - 1].x, p[i - 1].z, p[i + 1].x, p[i + 1].z)) continue;
                    p.RemoveAt(i--);
                    less = true;
                }
            }
            for (int i = 1; i < p.Count; i++) Add(made, w, p[i].x, p[i].z, p[i].at, true, ref x, ref z);
        }

        /// <summary>How far along the course she comes: to the first stretch of it no place she can be at is by. (Not the farthest of
        /// those places: past a cape she may look into the water beyond the strait.)</summary>
        float Reached(List<(float x, float z)> way, float[] at, float along, float upTo)
        {
            const float Square = 300f, Gap = 500f;
            var by = new Dictionary<(int, int), List<int>>();
            for (int k = 0; k < count; k++)
            {
                var c = ((int)Math.Floor(nodes[k].x / Square), (int)Math.Floor(nodes[k].z / Square));
                if (!by.TryGetValue(c, out var l)) by[c] = l = new List<int>();
                if (l.Count < 6) l.Add(k);
            }
            float last = along;
            for (float s = along; s <= upTo && s - last <= Gap; s += 50f)
            {
                var p = On(way, at, s);
                int cx = (int)Math.Floor(p.x / Square), cz = (int)Math.Floor(p.z / Square);
                for (int q = 0; q < 9; q++)
                {
                    if (!by.TryGetValue((cx + q % 3 - 1, cz + q / 3 - 1), out var l)) continue;
                    bool seen = false;
                    foreach (int k in l) if (Clear(nodes[k].x, nodes[k].z, p.x, p.z)) { seen = true; break; }
                    if (!seen) continue;
                    last = s;
                    break;
                }
            }
            return last;
        }

        /// <summary>The narrowest place of the course about there, from shore to shore (a shoal of hers is a shore).</summary>
        void Narrow(List<(float x, float z)> way, float[] at, float about, Tacks made)
        {
            const float Reach = 5000f;
            float best = float.MaxValue, end = at[at.Length - 1];
            for (float s = Math.Max(0f, about - 500f); s <= Math.Min(end, about + 800f); s += 50f)
            {
                var p = On(way, at, s);
                var q = On(way, at, Math.Min(end, s + 60f));
                var o = On(way, at, Math.Max(0f, s - 60f));
                double course = Math.Atan2(q.x - o.x, q.z - o.z);
                for (int t = -2; t <= 2; t++)
                {
                    double a = course + Math.PI / 2 + t * Math.PI / 9;
                    float sx = (float)Math.Sin(a), sz = (float)Math.Cos(a);
                    float r = Shore(p.x, p.z, sx, sz, Reach), l = Shore(p.x, p.z, -sx, -sz, Reach);
                    if (r + l >= best || r >= Reach || l >= Reach) continue;
                    best = r + l;
                    made.gate = true;
                    made.gateAt = s;
                    (made.ax, made.az, made.bx, made.bz) = (p.x + sx * r, p.z + sz * r, p.x - sx * l, p.z - sz * l);
                }
            }
        }

        float Shore(float x, float z, float sx, float sz, float reach)
        {
            for (float d = 0f; d < reach; d += 25f)
            {
                int cx = C(x + sx * d) - left, cy = C(z + sz * d) - bottom;
                if (cx < 0 || cy < 0 || cx >= width || cy >= width) return reach;
                if (Bar(cx, cy)) return d;
            }
            return reach;
        }

        // ------------------------------------------------------------------ the open list

        void Push(float key, int node)
        {
            if (heaped == heapKey.Length) { Array.Resize(ref heapKey, heaped * 2); Array.Resize(ref heapNode, heaped * 2); }
            int i = heaped++;
            while (i > 0)
            {
                int up = (i - 1) / 2;
                if (heapKey[up] <= key) break;
                heapKey[i] = heapKey[up]; heapNode[i] = heapNode[up];
                i = up;
            }
            heapKey[i] = key; heapNode[i] = node;
        }

        int Pop()
        {
            int top = heapNode[0], last = --heaped, n = heapNode[last], i = 0;
            float key = heapKey[last];
            while (true)
            {
                int down = 2 * i + 1;
                if (down >= last) break;
                if (down + 1 < last && heapKey[down + 1] < heapKey[down]) down++;
                if (heapKey[down] >= key) break;
                heapKey[i] = heapKey[down]; heapNode[i] = heapNode[down];
                i = down;
            }
            heapKey[i] = key; heapNode[i] = n;
            return top;
        }
    }
}
