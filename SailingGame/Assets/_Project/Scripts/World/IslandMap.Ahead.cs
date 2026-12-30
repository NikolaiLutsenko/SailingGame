using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SailingGame.Core;
using SailingGame.MapGen;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SailingGame.World
{
    /// <summary>
    /// The islands' files made ahead (#375, MECHANICS.md M22.18). Those near the ship on half the cores, as her windows are; all the
    /// others of the world on the cores the frame can spare (<see cref="IdleCores"/>), the nearest first.
    /// </summary>
    public partial class IslandMap
    {
        /// <summary>Islands with their coast this near the ship are hers next, m.</summary>
        const float WarmWithin = 12000f;
        const float CourseFor = 300f, CourseMost = 20000f, CourseCost = 0.35f;   // her way ahead: s, m; a metre along it counts as so much of one aside

        static ParallelOptions nearCores => IdleCores.Ahead;
        float warmAt;
        Task warming, farther;
        WorldData aheadOf;
        string aheadKey;
        bool[] wooded;   // those whose trees have been seen to
        volatile bool[] stored;   // the islands that have a file, or cannot; null: being looked at

        /// <summary>On the career's map, once a frame: no window is there, all the islands are far ones.</summary>
        internal void AheadOnMap(WorldData world, float x, float z)
        {
            if (voyage != null) return;   // Warm does it
            if (aheadOf != world || aheadKey == null) aheadKey = MapKey(settings, heightmapResolution, alphamapResolution, seabedBlur, Flora != null && !NoFlora ? Flora.Capture() : (IslandFlora.Settings?)null);
            MakeAhead(world, settings, aheadKey, PlacesDir, x, z, PlaceBusy, 0f, null);
        }

        /// <summary>The far islands as with a window round this place of the world, or this one: for the stand (IslandStandCapture).</summary>
        internal FarIslands.Next FarFrom(Vector3? at)
        {
            var v = voyage;
            var place = at is Vector3 p ? WorldTerrain.PlaceAtSea(v.world, p.x, p.z, v.st) : v.place;
            var shown = Map;
            return FarIslands.Ahead(v.world, place, v.st, Task.CompletedTask, () => shown, i => IslandOf(v.world, i, v.st, v.key, v.dir), i => HasIsland(v.world, i, v.key, v.dir), WoodsOf(v.world, v.st, v.fs, v.key, v.dir), nearCores);
        }

        /// <summary>On a voyage, once a frame.</summary>
        void Warm()
        {
            if (voyage.key == null) return;
            var v = voyage;
            MakeAhead(v.world, v.st, v.key, v.dir, (float)(v.zeroX + sailor.position.x), (float)(v.zeroZ + sailor.position.z), bringing != null, WarmWithin, v.fs, Vector2.ClampMagnitude(pace * CourseFor, CourseMost));
        }

        /// <summary>Worker: the map of a square made by <see cref="StartPlace"/>.</summary>
        internal static MapData MapOf(Task made) => (made as Task<Built>)?.Result?.map;

        void MakeAhead(WorldData world, MapGenSettings st, string key, string dir, float x, float z, bool busy, float near, IslandFlora.Settings? plants, Vector2 course = default)
        {
            if (key == null) return;
            bool hers = warming != null && !warming.IsCompleted, theirs = farther != null && !farther.IsCompleted;
            bool loading = AI.BattleManager.Loading;   // the player waits for the islands in sight (#379): the others stand
            IdleCores.Tick(busy || hers || loading, theirs, !loading && busy, !loading && hers);
            if (loading) return;
            if (Time.unscaledTime < warmAt) return;
            warmAt = Time.unscaledTime + 0.5f;
            if (aheadOf != world || aheadKey != key)
            {
                if (theirs) return;
                aheadOf = world;
                aheadKey = key;
                stored = null;
                wooded = new bool[world.islands.Count];
                farther = IdleCores.Run(() =>
                {
                    var has = new bool[world.islands.Count];
                    int n = 0;
                    for (int i = 0; i < has.Length; i++) if (has[i] = File.Exists(IslandFile(world, i, key, dir))) n++;
                    Debug.Log($"[Ahead] {n} of the world's {has.Length} islands have their files");
                    stored = has;
                });
                return;
            }
            var done = stored;
            if (done == null) return;
            int next = -1, left = 0;
            float best = float.MaxValue;
            for (int i = 0; i < done.Length; i++)
            {
                if (done[i] && (wooded[i] || plants == null)) continue;
                if (!done[i]) left++;
                var p = world.islands[i];
                // from her way ahead, the sooner she is there the nearer (#358: at 60 m/s those abeam were made first and those ahead came as rough models)
                var off = new Vector2(p.x - x, p.z - z);
                float along = course.sqrMagnitude > 1f ? Mathf.Clamp01(Vector2.Dot(off, course) / course.sqrMagnitude) : 0f;
                float d = (off - course * along).magnitude + CourseCost * along * course.magnitude - p.radius;
                if (done[i] && d >= near) continue;   // the farther ones' trees are not wanted yet
                if (d < best) { best = d; next = i; }
            }
            if (next < 0) return;
            if (best < near)
            {
                if (hers) return;
                done[next] = wooded[next] = true;
                warming = IdleCores.Quietly(() =>
                {
                    Make(next);
                    if (plants != null && !File.Exists(WoodsFile(world, next, key, dir))) { WoodsOf(world, st, plants, key, dir)(next); TrimPlaces(dir); }
                    return true;
                }, nearCores);
            }
            else if (!hers && !theirs && !busy)
            {
                done[next] = true;
                farther = IdleCores.Run(() =>
                {
                    var t = System.Diagnostics.Stopwatch.StartNew();
                    Make(next);
                    Debug.Log($"[Ahead] island {next} ready in {t.Elapsed.TotalSeconds:F1} s, {left - 1} left; {IdleCores.Report()}");
                });
            }
            void Make(int i)
            {
                if (File.Exists(IslandFile(world, i, key, dir))) return;   // another copy of the game, or a window
                try { IslandOf(world, i, st, key, dir); TrimPlaces(dir); }
                catch (Exception e) { Debug.LogWarning($"[Map] island {i} not made ahead: {e.GetType().Name}: {e.Message}"); }
            }
        }

        /// <summary>Worker thread: one island from its file, or made and written. One being made in no hurry gets the cores now.</summary>
        static MapData IslandOf(WorldData world, int index, MapGenSettings st, string key, string dir)
        {
            object gate = gates.GetOrAdd(index, _ => new object());
            if (!Monitor.TryEnter(gate))
            {
                MapThreads.IdleWanted(true);
                try { Monitor.Enter(gate); }
                finally { MapThreads.IdleWanted(false); }
            }
            try { return IslandAlone(world, index, st, key, dir); }
            finally { Monitor.Exit(gate); }
        }
    }
}
