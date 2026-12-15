using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SailingGame.AI
{
    /// <summary>A recorded battle read back (<see cref="ReplayRecorder"/>, MECHANICS.md M11.11).</summary>
    public class ReplayData
    {
        [System.Serializable]
        public class ShipHead { public int i, role, team, crewMax, gp, gs; public string name, captain; public float hpMax; }

        [System.Serializable]
        public class Head
        {
            public string id, version, when, label;
            public float mx, mz;
            public UI.QuickStart.Battle setup;
            public ShipHead[] ships;
        }

        /// <summary>A pose of a ship; the names are the record's (ReplayRecorder).</summary>
        [System.Serializable]
        public class Pose
        {
            public float t, x, y, z, w, ex, ey, ez, v, h, rd, hp, fl, rg, wt, a0, a1, a2, a3;
            public int s, st, cr, fi, md, vt, av, dc, gc, g0, g1;
            public string du, mo;
            [System.NonSerialized] public float rise;
            [System.NonSerialized] public Quaternion rot;
        }

        /// <summary>Any other line of the file.</summary>
        [System.Serializable]
        public class Line
        {
            public string e, x, gm;
            public float t;
            public int s, b, k;
            // g
            public int gn, ld, br, nu, lc;
            public float pr, rl, bl, rc, d, ms, ch, se, nd, fu, wb, bs, sn, lo, ad, ar;
            // f, r
            public int vo, am, hi, cr, gu, ma;
            public float x1, z1, hp;
        }

        /// <summary>A bot's side was loaded, the enemy in its sector and reach, and it did not fire for a while.</summary>
        public class Held { public int ship, side; public float from, to; }

        public class Volley { public Line fire, result; }

        public class Ship
        {
            public ShipHead head;
            public readonly List<Pose> poses = new List<Pose>();
            public readonly List<Line>[] guns = { new List<Line>(), new List<Line>() };
            public readonly List<Line> thoughts = new List<Line>();
        }

        public const float HeldMin = 2f;

        public Head head;
        public string path, outcome = "";
        public float outcomeAt = -1f, length;
        public Ship[] ships;
        public readonly List<Volley> volleys = new List<Volley>();
        public readonly List<Held> held = new List<Held>();

        public static ReplayData Load(string path)
        {
            var data = new ReplayData { path = path };
            var byId = new Dictionary<int, Volley>();
            // the recorder may still hold the file
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            string text;
            while ((text = reader.ReadLine()) != null)
            {
                if (text.Length < 8 || text[text.Length - 1] != '}') continue;   // cut off as the game was closed
                if (data.head == null)
                {
                    data.head = JsonUtility.FromJson<Head>(text);
                    if (data.head?.ships == null || data.head.ships.Length == 0) throw new IOException("no head line");
                    data.ships = new Ship[data.head.ships.Length];
                    for (int i = 0; i < data.ships.Length; i++) data.ships[i] = new Ship { head = data.head.ships[i] };
                    continue;
                }
                if (text.StartsWith("{\"e\":\"p\"", System.StringComparison.Ordinal))
                {
                    var p = JsonUtility.FromJson<Pose>(text);
                    if (p.s < 0 || p.s >= data.ships.Length) continue;
                    p.rot = Quaternion.Euler(p.ex, p.ey, p.ez);
                    data.length = Mathf.Max(data.length, p.t);
                    data.ships[p.s].poses.Add(p);
                    continue;
                }
                var l = JsonUtility.FromJson<Line>(text);
                if (l.s < 0 || l.s >= data.ships.Length) continue;
                var ship = data.ships[l.s];
                switch (l.e)
                {
                    case "g": if (l.b == 0 || l.b == 1) ship.guns[l.b].Add(l); break;
                    case "k": ship.thoughts.Add(l); break;
                    case "f": var v = new Volley { fire = l }; data.volleys.Add(v); if (l.vo != 0) byId[l.vo] = v; break;
                    case "r": if (byId.TryGetValue(l.vo, out var of)) of.result = l; break;
                    case "end": data.outcome = l.x; data.outcomeAt = l.t; break;
                }
            }
            if (data.head == null) throw new IOException("the file is empty");
            if (data.length <= 0f) throw new IOException("no ships' positions in it");
            foreach (var s in data.ships) Rise(s);
            data.FindHeld();
            return data;
        }

        /// <summary>
        /// Each pose's height over the water without the record's own waves (the mean over ±4 s): the sea of the replay is not
        /// the battle's wave for wave, so a ship rides the waves there are now at this height.
        /// </summary>
        static void Rise(Ship s)
        {
            const float half = 4f;
            int a = 0, b = 0;
            double sum = 0;
            for (int i = 0; i < s.poses.Count; i++)
            {
                float t = s.poses[i].t;
                while (b < s.poses.Count && s.poses[b].t <= t + half) { sum += s.poses[b].y - s.poses[b].w; b++; }
                while (s.poses[a].t < t - half) { sum -= s.poses[a].y - s.poses[a].w; a++; }
                s.poses[i].rise = (float)(sum / (b - a));
            }
        }

        /// <summary>Guns that could fire: loaded, some bear on the enemy, he is in the shot's reach.</summary>
        public static bool CouldFire(Line g) => g != null && g.gn > 0 && g.ld > 0 && g.br > 0 && g.d > 0f && g.d <= g.rc;

        void FindHeld()
        {
            for (int i = 0; i < ships.Length; i++)
            {
                if (ships[i].head.role == 0) continue;
                for (int side = 0; side < 2; side++)
                {
                    float from = -1f, last = 0f;
                    void Finish()
                    {
                        if (from >= 0f && last - from >= HeldMin) held.Add(new Held { ship = i, side = side, from = from, to = last });
                        from = -1f;
                    }
                    foreach (var g in ships[i].guns[side])
                    {
                        if (outcomeAt >= 0f && g.t > outcomeAt) break;
                        if (from >= 0f && g.t - last > 1f) Finish();
                        if (!CouldFire(g)) { Finish(); continue; }
                        if (from < 0f) from = g.t;
                        last = g.t;
                    }
                    Finish();
                }
            }
            held.Sort((p, q) => p.from.CompareTo(q.from));
        }

        /// <summary>The last index with time ≤ t (0 if none), -1 for an empty list.</summary>
        public static int At(List<Pose> list, float t)
        {
            int lo = 0, hi = list.Count - 1;
            if (hi < 0) return -1;
            while (lo < hi) { int m = (lo + hi + 1) / 2; if (list[m].t <= t) lo = m; else hi = m - 1; }
            return lo;
        }

        public static int At(List<Line> list, float t)
        {
            int lo = 0, hi = list.Count - 1;
            if (hi < 0) return -1;
            while (lo < hi) { int m = (lo + hi + 1) / 2; if (list[m].t <= t) lo = m; else hi = m - 1; }
            return lo;
        }
    }
}
