using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.Profiling;

namespace SailingGame.AI
{
    /// <summary>
    /// -arenaPerf (MECHANICS.md M20.2): what the engine itself spends a frame on, and what holds a copy's memory.
    /// The game's own timers (Core.PerfTimer) see the scripts only; here a time stamp is put between every two steps of
    /// Unity's player loop (physics, animation, rendering, scripts...), so the whole frame is accounted for — in the
    /// release build too, where the profiler's markers are not available.
    /// </summary>
    public static class ArenaProbe
    {
        static string[] names;
        static long[] ticks;
        static long last;
        static int frame0;

        public static void InstallLoopTimers()
        {
            if (names != null) return;
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            var all = new List<string>();
            var tops = loop.subSystemList;
            for (int t = 0; t < tops.Length; t++)
            {
                var subs = tops[t].subSystemList;
                if (subs == null || subs.Length == 0) continue;
                var list = new List<PlayerLoopSystem>(subs.Length * 2 + 1);
                // what passes between two groups (and between frames) goes to "<group>.before"
                list.Add(Marker(all.Count)); all.Add(tops[t].type.Name + ".before");
                foreach (var s in subs)
                {
                    list.Add(s);
                    list.Add(Marker(all.Count)); all.Add(tops[t].type.Name + "." + (s.type != null ? s.type.Name : "?"));
                }
                tops[t].subSystemList = list.ToArray();
            }
            loop.subSystemList = tops;
            names = all.ToArray();
            ticks = new long[names.Length];
            last = Stopwatch.GetTimestamp();
            frame0 = Time.frameCount;
            PlayerLoop.SetPlayerLoop(loop);
        }

        static PlayerLoopSystem Marker(int index) => new PlayerLoopSystem
        {
            type = typeof(ArenaProbe),
            updateDelegate = () =>
            {
                long now = Stopwatch.GetTimestamp();
                ticks[index] += now - last;
                last = now;
            },
        };

        public static void Reset()
        {
            if (ticks == null) return;
            System.Array.Clear(ticks, 0, ticks.Length);
            frame0 = Time.frameCount;
        }

        /// <summary>The engine's steps that cost the most, ms a frame.</summary>
        public static string LoopLine(int top = 28)
        {
            if (names == null) return "";
            int frames = Mathf.Max(Time.frameCount - frame0, 1);
            var order = new List<int>();
            for (int i = 0; i < names.Length; i++) order.Add(i);
            order.Sort((x, y) => ticks[y].CompareTo(ticks[x]));
            double sum = 0;
            foreach (long v in ticks) sum += v;
            var s = new StringBuilder($"[Arena] loop: {frames} frames, {sum * 1000.0 / Stopwatch.Frequency / frames:F3} ms a frame in all;");
            for (int k = 0; k < Mathf.Min(top, order.Count); k++)
                s.Append($" {names[order[k]]} {ticks[order[k]] * 1000.0 / Stopwatch.Frequency / frames:F3}");
            return s.ToString();
        }

        /// <summary>What holds the memory at this moment: the process, Unity's and Mono's heaps, and the biggest objects by kind.</summary>
        public static string MemoryLine(string when)
        {
            const double MB = 1024.0 * 1024.0;
            var s = new StringBuilder($"[Arena] memory ({when}):");
            try
            {
                using var p = Process.GetCurrentProcess();
                s.Append($" process private {p.PrivateMemorySize64 / MB:F0} MB, working set {p.WorkingSet64 / MB:F0}, peak working set {p.PeakWorkingSet64 / MB:F0};");
            }
            catch (System.Exception) { }
            s.Append($" unity allocated {Profiler.GetTotalAllocatedMemoryLong() / MB:F0}, reserved {Profiler.GetTotalReservedMemoryLong() / MB:F0};" +
                     $" mono heap {Profiler.GetMonoHeapSizeLong() / MB:F0}, used {Profiler.GetMonoUsedSizeLong() / MB:F0};" +
                     $" graphics driver {Profiler.GetAllocatedMemoryForGraphicsDriver() / MB:F0}; textures now {Texture.currentTextureMemory / MB:F0}, at full size {Texture.totalTextureMemory / MB:F0};");
            Kind<Texture>(s, "textures");
            Kind<Mesh>(s, "meshes");
            Kind<TerrainData>(s, "terrain data");
            Kind<AudioClip>(s, "audio clips");
            Kind<AnimationClip>(s, "animation clips");
            Kind<Shader>(s, "shaders");
            Kind<Material>(s, "materials");
            Kind<ComputeShader>(s, "compute shaders");
            return s.ToString();
        }

        static void Kind<T>(StringBuilder s, string title) where T : Object
        {
            var all = Resources.FindObjectsOfTypeAll<T>();
            var sizes = new List<KeyValuePair<long, string>>(all.Length);
            long sum = 0;
            foreach (var o in all)
            {
                long b = Profiler.GetRuntimeMemorySizeLong(o);
                sum += b;
                string size = o is Texture t ? $" {t.width}x{t.height}" : o is Mesh m ? $" {(m.isReadable ? "readable" : "gpu only")}" : "";
                sizes.Add(new KeyValuePair<long, string>(b, $"{o.name} ({o.GetType().Name}{size})"));
            }
            sizes.Sort((x, y) => y.Key.CompareTo(x.Key));
            s.Append($" | {title}: {all.Length}, {sum / 1048576.0:F0} MB");
            for (int i = 0; i < Mathf.Min(8, sizes.Count) && sizes[i].Key > 4 * 1048576; i++)
                s.Append($"{(i == 0 ? " — " : ", ")}{sizes[i].Value} {sizes[i].Key / 1048576.0:F0}");
        }
    }
}
