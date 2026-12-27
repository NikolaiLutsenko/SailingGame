using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace SailingGame.MapGen
{
    /// <summary>
    /// How many cores a map being made may take (issue 124, the user: "make the next map in the background on fewer
    /// cores"). The next battle's map is made ahead while the menu, the new battle window and the battle's first seconds
    /// run (M11.7); on every core it starved Unity's own threads and the game hitched for 100–330 ms every ~40 frames.
    /// A map made ahead takes <see cref="Few"/> cores; while someone waits for it (the new battle window shows
    /// "Малюю мапу…", the quick start's screen, a battle taking it) each <see cref="Hurry"/> lets the next loops have every
    /// core again. Every Parallel.For / Invoke of the map's making passes <see cref="Options"/>. MECHANICS.md → M11.7.
    /// </summary>
    public static class MapThreads
    {
        /// <summary>Cores a map made ahead may take: an eighth of the logical ones, at least 2 (32 → 4).</summary>
        public static readonly int Few = Math.Max(2, Environment.ProcessorCount / 8);

        /// <summary>Cores for the land the career's ship is sailing to: a half (on two the next window came too late, #347).</summary>
        public static readonly int Half = Math.Max(2, Environment.ProcessorCount / 2);

        /// <summary>A hurry lasts this long after its last call (s): the waiting window calls it every frame.</summary>
        const double HurrySeconds = 0.5;

        static readonly ParallelOptions all = new ParallelOptions();
        static readonly ParallelOptions few = new ParallelOptions { MaxDegreeOfParallelism = Few };
        static readonly AsyncLocal<ParallelOptions> background = new AsyncLocal<ParallelOptions>();   // null: every core
        static long hurryUntil;

        /// <summary>The options for a loop of the map's making on this thread (flows into its tasks and loops).</summary>
        public static ParallelOptions Options =>
            background.Value == null || (background.Value == few && Stopwatch.GetTimestamp() < Interlocked.Read(ref hurryUntil)) ? all : background.Value;

        /// <summary>The work begun on this thread from now on (its tasks and loops too) is made in the background.</summary>
        public static void InBackground() => background.Value = few;

        /// <summary>The same with options of its own, which no hurry changes; their cores may be changed as it goes.</summary>
        public static void InBackground(ParallelOptions own) => background.Value = own;

        /// <summary>Someone waits for a map: for the next <see cref="HurrySeconds"/> its loops take every core.</summary>
        public static void Hurry() =>
            Interlocked.Exchange(ref hurryUntil, Stopwatch.GetTimestamp() + (long)(HurrySeconds * Stopwatch.Frequency));
    }
}
