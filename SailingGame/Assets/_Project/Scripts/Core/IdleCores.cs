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
    /// The threads have the lowest priority, so the game's own always go first. How long a frame takes without the work is
    /// measured in short stops of it (<see cref="MapThreads.Idle"/>'s loops wait at their beginning). The work stands
    /// too when nobody calls <see cref="Tick"/>: in a battle, on a loading screen.
    /// </summary>
    public static class IdleCores
    {
        const float Look = 0.25f, Quiet = 0.5f, QuietEvery = 10f, StandFor = 3f;   // s
        const float OverCard = 1.1f, OverProcessor = 1.2f;
        static readonly int Most = Math.Max(1, Environment.ProcessorCount - 2);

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

        /// <summary>Threads the game's own go before; for what is waited for soon, on as many cores as it is given.</summary>
        public static TaskScheduler Low => LowScheduler.One;

        static IdleCores() => MapThreads.Idle.TaskScheduler = LowScheduler.One;

        /// <summary>Once a frame while such work may go on. <paramref name="stand"/>: something the player waits for is being made.</summary>
        public static void Tick(bool stand, bool working)
        {
            if (Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            MapThreads.IdleSeen();
            float now = Time.unscaledTime, dt = Time.unscaledDeltaTime;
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
            float free = FreeCores();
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

        /// <summary>The logical cores nobody used since the last call, other programs counted.</summary>
        static float FreeCores()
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
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
#endif

        /// <summary>Threads of the lowest priority, begun with the first work.</summary>
        sealed class LowScheduler : TaskScheduler
        {
            public static readonly LowScheduler One = new LowScheduler();
            readonly BlockingCollection<Task> queue = new BlockingCollection<Task>();
            int begun;

            protected override void QueueTask(Task task)
            {
                queue.Add(task);
                if (Interlocked.Exchange(ref begun, 1) != 0) return;
                for (int i = 0; i < Environment.ProcessorCount; i++)
                    new Thread(() => { foreach (var t in queue.GetConsumingEnumerable()) TryExecuteTask(t); })
                    { IsBackground = true, Priority = System.Threading.ThreadPriority.Lowest, Name = "Idle cores " + i }.Start();
            }

            protected override bool TryExecuteTaskInline(Task task, bool queued) => TryExecuteTask(task);
            protected override IEnumerable<Task> GetScheduledTasks() => queue.ToArray();
            public override int MaximumConcurrencyLevel => Environment.ProcessorCount;
        }
    }
}
