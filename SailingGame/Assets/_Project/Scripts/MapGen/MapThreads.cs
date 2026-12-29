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
        public static ParallelOptions Options
        {
            get
            {
                var own = background.Value;
                if (own == Idle && Volatile.Read(ref wanted) == 0) Stand();
                else if (own == Idle) return halfIdle;
                return own == null || (own == few && Stopwatch.GetTimestamp() < Interlocked.Read(ref hurryUntil)) ? all : own;
            }
        }

        // ---- work nobody waits for (#375): Core.IdleCores sets how many cores it has and when it stands

        /// <summary>The options of such work; the cores are changed as it goes.</summary>
        public static readonly ParallelOptions Idle = new ParallelOptions { MaxDegreeOfParallelism = 1 };
        static readonly ParallelOptions halfIdle = new ParallelOptions { MaxDegreeOfParallelism = Half };
        /// <summary>It is to stand: its next loop waits.</summary>
        public static volatile bool IdleHeld;
        static int standing, wanted;
        static long seen;

        /// <summary>It stands now.</summary>
        public static bool IdleStands => Volatile.Read(ref standing) > 0;
        /// <summary>The frames go on and the cores are watched; without it for a second the work stands.</summary>
        public static void IdleSeen() => Interlocked.Exchange(ref seen, Stopwatch.GetTimestamp());
        /// <summary>Someone waits for what it is making: half the cores, no standing.</summary>
        public static void IdleWanted(bool on) { if (on) Interlocked.Increment(ref wanted); else Interlocked.Decrement(ref wanted); }

        static void Stand()
        {
            bool Must() => Volatile.Read(ref wanted) == 0 && (IdleHeld || Stopwatch.GetTimestamp() - Interlocked.Read(ref seen) > Stopwatch.Frequency);
            if (!Must()) return;
            Interlocked.Increment(ref standing);
            try { while (Must()) Thread.Sleep(10); }
            finally { Interlocked.Decrement(ref standing); }
        }

        /// <summary>The work begun on this thread from now on (its tasks and loops too) is made in the background.</summary>
        public static void InBackground() => background.Value = few;

        /// <summary>The same with options of its own, which no hurry changes; their cores may be changed as it goes.</summary>
        public static void InBackground(ParallelOptions own) => background.Value = own;

        /// <summary>A loop of few long steps, each taken by the next free thread. The cores are counted again at every step: a loop begun
        /// ahead on <see cref="Few"/> takes all of them as soon as someone waits (Parallel.For asks only as it begins).</summary>
        public static void OneByOne(int count, Action<int> step)
        {
            int next = -1, at = 0;
            bool failed = false;
            var helpers = new System.Collections.Generic.List<Task>();
            void Work(bool own)
            {
                try
                {
                    while (!Volatile.Read(ref failed))
                    {
                        var now = Options;
                        now.CancellationToken.ThrowIfCancellationRequested();
                        int cores = now.MaxDegreeOfParallelism > 0 ? now.MaxDegreeOfParallelism : Environment.ProcessorCount;
                        lock (helpers)
                        {
                            if (!own && at >= cores) return;   // fewer now; the loop's own thread stays to the end
                            while (at + 1 < cores && next + 1 + at < count - 1) { at++; helpers.Add(Task.Factory.StartNew(() => Work(false), CancellationToken.None, TaskCreationOptions.DenyChildAttach, now.TaskScheduler ?? TaskScheduler.Default)); }
                        }
                        int q = Interlocked.Increment(ref next);
                        if (q >= count) return;
                        step(q);
                    }
                }
                catch { Volatile.Write(ref failed, true); throw; }
                finally { if (!own) lock (helpers) at--; }
            }
            try { Work(true); }
            finally
            {
                // no helper is added once the steps are out
                for (int k = 0; ; k++)
                {
                    Task t;
                    lock (helpers) { if (k >= helpers.Count) break; t = helpers[k]; }
                    t.Wait();
                }
            }
        }

        /// <summary>Someone waits for a map: for the next <see cref="HurrySeconds"/> its loops take every core.</summary>
        public static void Hurry() =>
            Interlocked.Exchange(ref hurryUntil, Stopwatch.GetTimestamp() + (long)(HurrySeconds * Stopwatch.Frequency));
    }
}
