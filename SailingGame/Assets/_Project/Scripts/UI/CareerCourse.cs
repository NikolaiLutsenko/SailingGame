using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SailingGame.Career;
using SailingGame.MapGen;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The active ship on her course over the career map (MECHANICS.md M22.7, #386): the course is what the player asked for, the
    /// track is how she sails it in the wind of now, in tacks where it lies too near the wind. A strait the wind has shut she
    /// waits before, in open water; meanwhile up to two ways round it are looked for. Owned by <see cref="CareerMap"/>.
    /// </summary>
    sealed class CareerCourse
    {
        /// <summary>The new track is asked for so far ahead of her, s of real time.</summary>
        const float PlanAhead = 1.2f;
        /// <summary>Her track is shown so far ahead, days: further on the wind is not known. This share of the days still to
        /// sail, within these: a whole day from two days on, half a day from one day down (the user, 2026-12-31).</summary>
        const float Share = 0.5f, Short = 0.5f, Long = 1f;
        /// <summary>The line goes over into its new shape in so long, s.</summary>
        const float Morph = 0.8f;

        readonly CareerState career;
        readonly WorldData world;
        readonly float faster, daySeconds;

        public CareerCourse(CareerState career, float faster, float daySeconds)
        {
            this.career = career; this.faster = faster; this.daySeconds = daySeconds;
            world = career.world;
        }

        // ---- the ship and the wind
        SailLaw law;
        ShipWind wind;
        float nextWind;

        /// <summary>Her sails are known (her model is read); until then she does not sail.</summary>
        public bool Ready => law != null;
        public ShipWind Wind => wind;

        // ---- the course
        /// <summary>Null: none.</summary>
        public List<(float x, float z)> Way { get; private set; }
        float[] at;
        public float Along => on.along;
        public float Total => at[at.Length - 1];
        /// <summary>The first point of the course ahead of her.</summary>
        public int Next { get; private set; }
        public float At(int point) => at[point];
        public (float x, float z) Abeam => WorldTacks.On(Way, at, on.along);

        // ---- the track
        readonly WorldTrack on = new WorldTrack();
        Task<Tacks> planning;
        bool stale;          // what is being planned is not wanted
        CancellationTokenSource seeking;
        Task<List<Detour>> found;
        float soughtFrom;
        WorldTacks tacks, tacksRound;
        /// <summary>The strait ahead is shut by the wind.</summary>
        public bool Blocked => Way != null && on.shut != null;
        /// <summary>She lies before it, waiting.</summary>
        public bool Waiting => Blocked && on.Waiting;
        /// <summary>The ways round it, while she waits.</summary>
        public List<Detour> Detours { get; } = new List<Detour>();
        public bool Seeking => found != null;

        public void ShipChanged()
        {
            Clear();
            law = null; wind = null; tacks = null; tacksRound = null;
        }

        /// <summary>Back from the sea: she may have been changed there.</summary>
        public void Refit()
        {
            law = null; wind = null;
            Drop();
        }

        public void Clear()
        {
            Way = null;
            at = null;
            on.along = 0f;
            Next = 0;
            Drop();
            from.Clear();
            line.Clear();
        }

        /// <summary>The track is made anew from where she is.</summary>
        void Drop()
        {
            on.Drop();
            morphed = float.MinValue;
            stale = planning != null;
            StopSeeking();
        }

        void StopSeeking()
        {
            seeking?.Cancel();
            seeking = null;
            found = null;
            Detours.Clear();
        }

        public void Set(List<(float x, float z)> way)
        {
            Clear();
            Way = way;
            Measure();
        }

        /// <summary>The course goes on: where it ended it does not end any more.</summary>
        public void Append(List<(float x, float z)> more)
        {
            Way.AddRange(more);
            Measure();
            on.Longer();
            stale = planning != null;   // it goes to the old end
        }

        /// <summary>She has come to this point: it begins the course now, what was before it is no more.</summary>
        public void Passed(int point)
        {
            on.Passed(at[point]);
            Way.RemoveRange(0, point);
            Measure();
        }

        public void Cut(int points)
        {
            Way.RemoveRange(points, Way.Count - points);
            Measure();
            on.along = Mathf.Min(on.along, Total);
            Drop();
        }

        /// <summary>Round the strait instead: to this point of the course by another way. Returns by how many points the rest moved.</summary>
        public int Take(Detour round, int upTo)
        {
            var way = new List<(float x, float z)>(round.way);
            int moved = way.Count - 1 - upTo;
            for (int i = upTo + 1; i < Way.Count; i++) way.Add(Way[i]);
            Set(way);
            return moved;
        }

        void Measure()
        {
            at = WorldTacks.Lengths(Way);
            Pass();
        }

        void Pass() { Next = 0; while (Next < Way.Count - 1 && at[Next] <= on.along) Next++; }

        /// <summary>Seconds at ×1 from where she is to a point of the course in the wind of now.</summary>
        public float Time(int from, int to)
        {
            if (wind == null) return 0f;
            float s = 0f;
            var p = from < 0 ? ((float)career.x, (float)career.z) : Way[from];
            for (int i = from < 0 ? Next : from + 1; i <= to; i++)
            {
                s += Detour.Time(Way[i].x - p.Item1, Way[i].z - p.Item2, wind);
                p = Way[i];
            }
            return s;
        }

        // ------------------------------------------------------------------ every frame

        /// <summary>Takes what the workers have made and asks for what is needed next.</summary>
        /// <param name="stops">the points of the course she was told to come to</param>
        /// <param name="port">the first of them is a port's anchorage</param>
        public void Tick(WorldRoute sea, float depth, List<int> stops, bool port, float speed)
        {
            if (law == null)
            {
                law = ShipCard.Find(career.ActiveShip.shipClass)?.Law();
                if (law == null) return;
                nextWind = 0f;
            }
            if (wind == null || UnityEngine.Time.unscaledTime >= nextWind)
            {
                nextWind = UnityEngine.Time.unscaledTime + 0.25f;
                var now = career.Climate;
                if (wind == null || now.windFrom != wind.from || now.windSpeed != wind.wind) wind = law.In(now.windFrom, now.windSpeed, faster);
            }
            if (planning != null && planning.IsCompleted) TakePlan();
            if (found != null && found.IsCompleted)
            {
                if (found.IsFaulted) Debug.LogException(found.Exception);
                else if (found.Status == TaskStatus.RanToCompletion)
                {
                    Detours.AddRange(found.Result);
                    if (on.shut != null) Debug.Log($"[Career] the strait {on.shut.gateAt / 1000f:F1} km along is shut in a wind from {wind.from:F0}°, {wind.wind:F1} m/s; ways round it: {Detours.Count}");
                }
                found = null;
            }
            if (Way == null || sea == null || planning != null) return;

            Place();
            bool waits = Waiting;
            if (on.Needs(wind, Mathf.Max(wind.Speed(wind.beat) * speed * PlanAhead, 100f), (shown + 0.2f) * daySeconds, out var ask))
            {
                var way = new List<(float x, float z)>(Way);
                var to = new List<int>(stops);
                var map = tacks ??= new WorldTacks(world, depth);
                stale = false;
                waited = waits;
                planning = Task.Run(() => map.Plan(way, ask.along, ask.x, ask.z, ask.heading, to, ask.wind, ask.turn));
            }
            else if (waits && seeking == null && on.shut.gate) Seek(sea, depth, stops, port);
        }

        bool waited;         // she lay before a strait when the plan was asked for

        /// <summary>The track is sailed from where the career has her.</summary>
        void Place() { on.x = career.x; on.z = career.z; on.heading = career.heading; }

        void TakePlan()
        {
            var done = planning;
            planning = null;
            if (done.IsFaulted) Debug.LogException(done.Exception);
            if (stale || Way == null) { stale = false; on.Forget(); return; }
            if (done.IsFaulted) { on.Fail(); StopSeeking(); return; }
            bool was = on.shut != null;
            var plan = done.Result;
            if (!on.Take(plan)) return;
            // the line goes over from the shape it has now
            from.Clear();
            from.AddRange(line);
            fromLeg = on.leg;
            morphed = UnityEngine.Time.unscaledTime;
            // she lies before the same strait still: the ways round it stay, unless the wind is quite another
            bool same = waited && plan.blocked && plan.track.Count == 0 && Mathf.Abs(Mathf.DeltaAngle(wind.from, soughtFrom)) < 15f;
            if (!same) StopSeeking();
            if (was && on.shut == null) Debug.Log($"[Career] the strait is open: wind from {wind.from:F0}°, {wind.wind:F1} m/s");
        }

        // ---- the line on the map
        readonly List<(float x, float z)> line = new List<(float x, float z)>(), from = new List<(float x, float z)>();
        int fromLeg;         // the leg the old shape began with
        float morphed = float.MinValue;
        float shown = Short;

        /// <summary>How she sails on from where she is, half a day ahead: the corners. A new track grows out of the old one's shape,
        /// corner by corner; those over come out of its end or go into it.</summary>
        /// <param name="fades">1 — the end is only where half a day is over, 0 — she comes to it for good; between while it nears that</param>
        public List<(float x, float z)> Line(out float fades)
        {
            line.Clear();
            fades = 0f;
            if (Way == null || wind == null) return line;
            float days = Time(-1, Way.Count - 1) / daySeconds;
            shown = Mathf.MoveTowards(shown, Mathf.Clamp(days * Share, Short, Long), 0.5f * UnityEngine.Time.unscaledDeltaTime);   // (another wind, another course)
            float all = shown * daySeconds, over = on.Line(wind, all, line);
            fades = on.whole || on.shut != null ? 1f - Mathf.Clamp01(over / (0.2f * all)) : 1f;
            float t = (UnityEngine.Time.unscaledTime - morphed) / Morph;
            if (t >= 1f) return line;
            t = Mathf.SmoothStep(0f, 1f, t);
            int passed = on.leg - fromLeg, had = from.Count - passed;
            var ship = ((float)career.x, (float)career.z);
            (float x, float z) end = line.Count > 0 ? line[line.Count - 1] : ship;
            while (line.Count < had) line.Add(end);
            for (int i = 0; i < line.Count; i++)
            {
                (float x, float z) a = had <= 0 ? ship : from[passed + Mathf.Min(i, had - 1)], b = line[i];
                line[i] = (a.x + (b.x - a.x) * t, a.z + (b.z - a.z) * t);
            }
            return line;
        }

        void Seek(WorldRoute sea, float depth, List<int> stops, bool port)
        {
            soughtFrom = wind.from;
            seeking = new CancellationTokenSource();
            var stop = seeking.Token;
            float x = (float)career.x, z = (float)career.z, heading = career.heading;
            int end = stops.Count > 0 ? stops[0] : Way.Count - 1;
            // the old course from here to the place she was told to come to
            var old = new List<(float x, float z)> { (x, z) };
            for (int i = Next; i <= end; i++) old.Add(Way[i]);
            var gate = on.shut;
            var w = wind;
            var map = tacksRound ??= new WorldTacks(world, depth);
            found = Task.Run(() => { lock (map) return Detour.Find(sea, map, old, x, z, heading, port, gate, w, stop); });
        }

        /// <summary>Sails for so many seconds; true — she has come to the course's end. The career's time goes with her, and while she waits.</summary>
        public bool Sail(double go)
        {
            if (Way == null || wind == null) return false;
            Place();
            double went = on.Sail(go, wind, 0.5f * faster, out bool come);
            (career.x, career.z, career.heading) = (on.x, on.z, on.heading);
            career.time += went / daySeconds;
            Pass();
            return come;
        }
    }
}
