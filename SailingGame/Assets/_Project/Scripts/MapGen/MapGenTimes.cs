using System.Collections.Generic;
using System.Diagnostics;
using System.Text;

namespace SailingGame.MapGen
{
    /// <summary>
    /// Where the map's making spends its time (PLAN_Perf step 6): named marks on the thread that makes the map. Cheap
    /// (a stopwatch read per mark), always on; IslandMap logs them with the [Map] line, MapGenPreview --time prints them.
    /// </summary>
    public static class MapGenTimes
    {
        [System.ThreadStatic] static List<(string, double)> marks;
        [System.ThreadStatic] static Stopwatch watch;

        public static void Begin()
        {
            marks = new List<(string, double)>();
            watch = Stopwatch.StartNew();
        }

        /// <summary>The time since the last mark, under this name.</summary>
        public static void Mark(string name)
        {
            if (watch == null) return;
            marks.Add((name, watch.Elapsed.TotalMilliseconds));
            watch.Restart();
        }

        public static string Report()
        {
            if (marks == null) return "";
            var sb = new StringBuilder();
            foreach (var (n, ms) in marks) sb.Append($"{n} {ms:F0}; ");
            return sb.ToString();
        }
    }
}
