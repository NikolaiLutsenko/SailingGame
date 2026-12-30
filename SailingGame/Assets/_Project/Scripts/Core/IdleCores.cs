using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SailingGame.MapGen;
using UnityEngine;

namespace SailingGame.Core
{
    /// <summary>
    /// The cores for work nobody waits for: the far islands of the career's world (#375, MECHANICS.md M22.18). As many as the
    /// frame can spare (the user's): held by the video card, the frame grows by a tenth at most over what the card takes;
    /// held by the processor, by a fifth over what it was without this work.
    ///
    /// The threads have a priority under the usual, so the game's own always go first. How long a frame takes without the work is
    /// measured in short stops of it (<see cref="MapThreads.Idle"/>'s loops wait at their beginning). The work stands
    /// too when nobody calls <see cref="Tick"/>: in a battle, on a loading screen.
    /// </summary>
    public static class IdleCores
    {
        const float Look = 0.25f, Quiet = 0.5f, QuietEvery = 10f, StandFor = 3f;   // s
        const float OverCard = 1.1f, OverProcessor = 1.2f;
        /// <summary>Logical cores no thread of this work ever runs on: the game's own (#379, the user): a quarter of them, at least one.</summary>
        static readonly int Kept = Math.Max(1, Environment.ProcessorCount / 4);
        /// <summary>The most cores for the world being made, whatever the hurry.</summary>
        public static readonly int Most = Math.Max(1, Environment.ProcessorCount - Kept);

        static readonly FrameTiming[] timing = new FrameTiming[1];
        static double frames, card, processor;
        static int count, carded, lastFrame = -1;
        static float since, quietAt = float.NegativeInfinity, stoodAt = float.NegativeInfinity;
        static bool measuring, processorHeld;
        static float quietFrame;   // ms, without the work; 0: not measured
        static float busySum, coreSum;
        static int busyCount;
        static ulong idleWas, allWas;

        /// <summary>Begins a piece of work on these cores.</summary>
        public static Task Run(Action work) => Task.Factory.StartNew(() =>
        {
            MapThreads.InBackground(MapThreads.Idle);
            work();
        }, CancellationToken.None, TaskCreationOptions.None, LowScheduler.One);

        /// <summary>The options of the window of the world being made (#379, the user): as many cores as it needs while the frame does not
        /// feel it, never standing; its threads go after the game's own.</summary>
        public static readonly ParallelOptions Near = new ParallelOptions { MaxDegreeOfParallelism = MapThreads.Half, TaskScheduler = LowScheduler.One };
        /// <summary>Of the islands past the window that lie ahead: a core or two while a window is being made.</summary>
        public static readonly ParallelOptions Ahead = new ParallelOptions { MaxDegreeOfParallelism = MapThreads.Few, TaskScheduler = LowScheduler.One };
        const int NearLeast = 2;
        static float nearSum, freeSum;   // s
        static int nearCount, freeCount;

        static readonly ParallelOptions Behind = new ParallelOptions { MaxDegreeOfParallelism = MapThreads.Few, TaskScheduler = LowScheduler.One };

        /// <summary>Main thread, every frame of a loading screen: what was begun quietly is waited for now, its next loops take every core.</summary>
        public static void Hurry()
        {
            MapThreads.Hurry();
            Behind.TaskScheduler = TaskScheduler.Default;
            Behind.MaxDegreeOfParallelism = -1;
        }

        /// <summary>Main thread. Begins work for later on these threads and a few cores; under the loading screen, where it is waited for, as any other.</summary>
        public static Task<T> Quietly<T>(Func<T> work, ParallelOptions own = null)
        {
            if (AI.BattleManager.Loading) return Task.Run(() => { MapThreads.InBackground(); return work(); });
            own ??= Behind;
            return Task.Factory.StartNew(() => { MapThreads.InBackground(own); return work(); }, CancellationToken.None, TaskCreationOptions.None,
                                         own.TaskScheduler is LowScheduler s ? s : LowScheduler.One);
        }

        /// <summary>The cores of <see cref="Near"/> by the frames: against those with no such work, or the limit of the frame rate.</summary>
        static void TickNear(float now, float dt)
        {
            nearSum += Mathf.Min(dt, 0.25f);   // a long one is felt too
            nearCount++;
            if (nearSum < Look || nearCount < 3) return;
            float frame = nearSum / nearCount * 1000f;
            float usual = Application.targetFrameRate > 0 ? 1000f / Application.targetFrameRate : quietFrame > 0f ? 0f : 33.3f;
            float limit = Mathf.Max(quietFrame, usual) * OverCard, free = FreeCores(ref idleWas, ref allWas);
            int cores = Near.MaxDegreeOfParallelism;
            if (frame > limit) cores = Math.Max(NearLeast, frame > limit * 1.15f ? cores / 2 : cores - 1);
            else if (free > 0.7f) cores = Math.Min(Most, cores + 1);
            Near.MaxDegreeOfParallelism = Math.Max(1, cores);
            nearSum = 0f;
            nearCount = 0;
        }

        static IdleCores() => MapThreads.Idle.TaskScheduler = LowScheduler.One;

        /// <summary>Once a frame while such work may go on. <paramref name="stand"/>: something the player waits for is being made.</summary>
        /// <param name="window">a window is being made (<see cref="Near"/>)</param>
        /// <param name="ahead">an island ahead is (<see cref="Ahead"/>)</param>
        public static void Tick(bool stand, bool working, bool window, bool ahead)
        {
            if (Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            MapThreads.IdleSeen();
            if (Behind.MaxDegreeOfParallelism < 0 && !AI.BattleManager.Loading)
            {
                Behind.MaxDegreeOfParallelism = MapThreads.Few;
                Behind.TaskScheduler = LowScheduler.One;
            }
            float now = Time.unscaledTime, dt = Time.unscaledDeltaTime;
            bool near = window || ahead;
            if (near) TickNear(now, dt);
            else { nearSum = 0f; nearCount = 0; }
            Ahead.MaxDegreeOfParallelism = window ? Math.Min(2, Near.MaxDegreeOfParallelism) : Near.MaxDegreeOfParallelism;
            if (!near && !stand && !working && dt < 0.25f)   // the frame as it is with none of it
            {
                freeSum += dt;
                if (++freeCount >= 30) { quietFrame = freeSum / freeCount * 1000f; freeSum = 0f; freeCount = 0; }
            }
            else { freeSum = 0f; freeCount = 0; }
            if (stand || !working)
            {
                MapThreads.IdleHeld = stand;
                measuring = false;
                Clear(now);
                return;
            }
            if (dt < 0.25f)   // else the game was away
            {
                frames += dt * 1000.0;
                count++;
                if (FrameTimingManager.GetLatestTimings(1, timing) > 0 && timing[0].gpuFrameTime > 0.0)   // captured by PerfMonitor
                {
                    card += timing[0].gpuFrameTime;
                    processor += Math.Max(timing[0].cpuMainThreadFrameTime - timing[0].cpuMainThreadPresentWaitTime, timing[0].cpuRenderThreadFrameTime);
                    carded++;
                }
            }
            if (measuring)
            {
                MapThreads.IdleHeld = true;
                if (!MapThreads.IdleStands) { Clear(now); return; }   // a loop goes on to its end
                if (now - since < Quiet || count < 5) return;
                quietFrame = (float)(frames / count);
                processorHeld = carded > 0 && processor > card;
                measuring = false;
                quietAt = now;
                MapThreads.IdleHeld = false;
                Clear(now);
                return;
            }
            if (now - stoodAt < StandFor) { MapThreads.IdleHeld = true; Clear(now); return; }
            if (now - quietAt > QuietEvery) { measuring = true; Clear(now); return; }
            MapThreads.IdleHeld = false;
            if (now - since < Look || count < 3) return;
            float frame = (float)(frames / count), gpu = carded > 0 ? (float)(card / carded) : 0f;
            float limit = processorHeld ? quietFrame * OverProcessor : Mathf.Max(gpu, quietFrame) * OverCard;
            int cores = MapThreads.Idle.MaxDegreeOfParallelism;
            busySum += frame; coreSum += cores; busyCount++;
            float free = FreeCores(ref idleWas, ref allWas);
            if (frame > limit)
            {
                if (cores > 1) cores = frame > limit * 1.15f ? Math.Max(1, cores / 2) : cores - 1;
                else { stoodAt = now; quietAt = float.NegativeInfinity; }   // even one is too many; then measured anew
            }
            else if (frame < limit * 0.96f && free > 0.7f) cores = Math.Min(Most, cores + 1);
            MapThreads.Idle.MaxDegreeOfParallelism = cores;
            Clear(now);
        }

        static void Clear(float now) { since = now; frames = card = processor = 0.0; count = carded = 0; }

        /// <summary>For the log: how it went since the last call.</summary>
        public static string Report()
        {
            string s = busyCount == 0 ? "no frames counted" : FormattableString.Invariant(
                $"frame {busySum / busyCount:F1} ms, {quietFrame:F1} without it ({(processorHeld ? "the processor" : "the card")} holds it), {coreSum / busyCount:F1} cores");
            busySum = coreSum = 0f;
            busyCount = 0;
            return s;
        }

        static ulong idleTold, allTold;
        /// <summary>How busy the processor has been since the last call, other programs counted, 0 ... 1 (UI.WorldLoadHud).</summary>
        public static float Busy() => Mathf.Clamp01(1f - FreeCores(ref idleTold, ref allTold) / Environment.ProcessorCount);

        /// <summary>The logical cores nobody used since the last call, other programs counted.</summary>
        static float FreeCores(ref ulong idleWas, ref ulong allWas)
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (!GetSystemTimes(out ulong idle, out ulong kernel, out ulong user)) return 1f;
            ulong all = kernel + user, ran = all - allWas, free = idle - idleWas;   // the kernel's time holds the idle one
            (idleWas, allWas) = (idle, all);
            return ran == 0 ? 0f : (float)((double)free / ran * Environment.ProcessorCount);
#else
            return 1f;
#endif
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")]
        static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
#endif

        /// <summary>Threads of a low priority, begun with the first work.</summary>
        sealed class LowScheduler : TaskScheduler
        {
            // One priority for all of them, on the same cores: with the islands' threads under the window's, one that held the memory's lock got no
            // core while a window was made, and the game stood for it, to 3 s (2026-12-30). Which work goes first is said by the number of cores
            public static readonly LowScheduler One = new LowScheduler();
            readonly BlockingCollection<Task> queue = new BlockingCollection<Task>();
            int begun;

            protected override void QueueTask(Task task)
            {
                queue.Add(task);
                if (Interlocked.Exchange(ref begun, 1) != 0) return;
                for (int i = 0; i < Environment.ProcessorCount; i++)
                    new Thread(() => { KeepOff(); foreach (var t in queue.GetConsumingEnumerable()) TryExecuteTask(t); })
                    { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "Idle cores " + i }.Start();
            }

            /// <summary>This thread never runs on the first <see cref="Kept"/> cores.</summary>
            static void KeepOff()
            {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
                int n = Environment.ProcessorCount;
                if (n <= Kept || n >= 64) return;
                SetThreadAffinityMask(GetCurrentThread(), (UIntPtr)(((1UL << n) - 1) & ~((1UL << Kept) - 1)));
#endif
            }

            protected override bool TryExecuteTaskInline(Task task, bool queued) => TryExecuteTask(task);
            protected override IEnumerable<Task> GetScheduledTasks() => queue.ToArray();
            public override int MaximumConcurrencyLevel => Environment.ProcessorCount;
        }
    }
}
