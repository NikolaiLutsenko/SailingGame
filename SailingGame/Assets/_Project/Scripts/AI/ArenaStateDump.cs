using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace SailingGame.AI
{
    /// <summary>
    /// The arena's -arenaStateDump (issue 96, MECHANICS.md M20.12): at the start of battle n, every plain field of every
    /// script on both ships and of the scene's other scripts, one line each, into dumps/dump_n.txt of the copy's
    /// folder. The same battle played first in one copy and later in another must give the same lines: what differs
    /// is state left over from the battles before. Times are written relative to the game clock too (rel), since a
    /// timer set from Time.time differs by the copy's age alone.
    /// </summary>
    public static class ArenaStateDump
    {
        public static void Write(string path, params GameObject[] ships)
        {
            var sb = new StringBuilder(1 << 16);
            float now = Time.time;
            sb.Append("time ").Append(now.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            for (int s = 0; s < ships.Length; s++)
            {
                if (ships[s] == null) continue;
                string tag = "ship" + s;
                foreach (var rb in ships[s].GetComponentsInChildren<Rigidbody>(true))
                    sb.Append(tag).Append(" Rigidbody ").Append(Path(rb.transform, ships[s].transform)).Append(" pos ").Append(V(rb.position)).Append(" rot ").Append(V(rb.rotation.eulerAngles))
                      .Append(" vel ").Append(V(rb.linearVelocity)).Append(" ang ").Append(V(rb.angularVelocity)).Append(" sleeping ").Append(rb.IsSleeping())
                      .Append(" smoothing ").Append(rb.interpolation).Append(" shown at ").Append(V(rb.transform.position)).Append(" turned ").Append(rb.transform.rotation.ToString("R")).Append('\n');
                foreach (var m in ships[s].GetComponentsInChildren<MonoBehaviour>(true))
                    if (m != null) Fields(sb, tag + " " + m.GetType().Name + " " + Path(m.transform, ships[s].transform), m, now);
            }
            foreach (var m in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (m == null || m.GetComponentInParent<SailingGame.Ship.ShipTeam>() != null) continue;
                string ns = m.GetType().Namespace ?? "";
                if (!ns.StartsWith("SailingGame")) continue;
                Fields(sb, "scene " + m.GetType().Name + " " + m.name, m, now);
            }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            var lines = sb.ToString().Split('\n');
            Array.Sort(lines, StringComparer.Ordinal);
            File.WriteAllLines(path, lines);
        }

        static string Path(Transform t, Transform root)
        {
            string p = t.name;
            for (var u = t.parent; u != null && t != root; u = u.parent) { p = u.name + "/" + p; if (u == root) break; }
            return p.Replace(' ', '_');
        }

        static string V(Vector3 v) => F(v.x) + "," + F(v.y) + "," + F(v.z);
        static string F(float f) => f.ToString("R", CultureInfo.InvariantCulture);

        static void Fields(StringBuilder sb, string head, object o, float now)
        {
            for (var t = o.GetType(); t != null && t != typeof(MonoBehaviour) && t != typeof(object); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.IsLiteral) continue;
                    object v;
                    try { v = f.GetValue(f.IsStatic ? null : o); } catch { continue; }
                    string text = Text(v, now, 0);
                    if (text != null) sb.Append(head).Append(' ').Append(f.IsStatic ? "static " : "").Append(f.Name).Append(" = ").Append(text).Append('\n');
                }
        }

        static string Text(object v, float now, int depth)
        {
            switch (v)
            {
                case null: return "null";
                case float x: return F(x) + (Mathf.Abs(x) > 5f && Mathf.Abs(x - now) < 2000f ? " rel " + (x - now).ToString("F2", CultureInfo.InvariantCulture) : "");
                case double d: return d.ToString("R", CultureInfo.InvariantCulture);
                case bool or int or uint or long or ulong or short or byte or sbyte or ushort or char: return Convert.ToString(v, CultureInfo.InvariantCulture);
                case string s: return "\"" + (s.Length > 60 ? s.Substring(0, 60) : s).Replace('\n', ' ') + "\"";
                case Enum e: return e.ToString();
                case Vector2 a: return F(a.x) + "," + F(a.y);
                case Vector3 a: return V(a);
                case Vector4 a: return F(a.x) + "," + F(a.y) + "," + F(a.z) + "," + F(a.w);
                case Quaternion q: return F(q.x) + "," + F(q.y) + "," + F(q.z) + "," + F(q.w);
                case UnityEngine.Object: return null;   // a reference: not state
                case ICollection c when depth == 0:
                {
                    // Plain numbers and the like: the count and a sum of what is inside (the order kept: it may matter)
                    var sb = new StringBuilder("[").Append(c.Count).Append("]");
                    int n = 0; uint h = 2166136261;
                    bool plain = false;
                    foreach (var x in c)
                    {
                        if (x is DictionaryEntry) break;
                        string t = Text(x, now, 1);
                        if (t == null) break;
                        plain = true;
                        if (n++ < 6) sb.Append(' ').Append(t);
                        int cut = t.IndexOf(" rel ", StringComparison.Ordinal);   // a time: hash what is left of it, not the clock
                        string hashed = cut >= 0 ? t.Substring(cut) : t;
                        for (int i = 0; i < hashed.Length; i++) h = (h ^ hashed[i]) * 16777619;
                        if (n > 20000) break;
                    }
                    return plain || c.Count == 0 ? sb.Append(" #").Append(h.ToString("x8")).ToString() : sb.ToString();
                }
                default: return null;
            }
        }
    }
}
