using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// Turns a choice of weather into numbers. Pure functions of the database, the choice and a random source made
    /// from the battle's seed: the same seed and choice always give the same weather.
    /// </summary>
    public static class WeatherResolver
    {
        /// <summary>No limit on the wind: an explicit choice uses the whole band of its state.</summary>
        public static readonly Vector2 NoLimit = new Vector2(0f, float.MaxValue);

        /// <summary>
        /// A random battle's weather: the database's battle biome; a state weighted by how much of its band lies inside
        /// <paramref name="windLimit"/> (so the mean wind is spread evenly over the limit); any time of day; a
        /// cloudiness the state allows.
        /// </summary>
        public static WeatherSelection RandomBattle(WeatherDatabase db, System.Random rng, Vector2 windLimit)
        {
            var biome = db.Biome != null ? db.Biome : First(db.biomes);
            WeatherState state = null;
            if (biome != null)
            {
                float total = 0f;
                foreach (var s in biome.allowedStates) total += Overlap(s, windLimit);
                float pick = (float)rng.NextDouble() * total;
                foreach (var s in biome.allowedStates)
                {
                    float w = Overlap(s, windLimit);
                    if (w <= 0f) continue;
                    state = s;
                    if ((pick -= w) < 0f) break;
                }
                if (state == null)
                    Debug.LogWarning($"[Weather] no state of {biome.name} has wind inside {windLimit.x}–{windLimit.y} m/s");
            }
            var sel = new WeatherSelection { biome = biome, time = PickTime(db, biome, state, rng), state = state };
            if (state != null)
                sel.cloudiness = Pick(System.Array.FindAll(state.allowedCloudiness, c => sel.time == null || sel.time.Allows(c, biome)), rng);
            return Validate(db, sel);
        }

        /// <summary>Any time of day; the kinds of midnight together are as likely as one other time.</summary>
        static TimeOfDay PickTime(WeatherDatabase db, WeatherBiome biome, WeatherState state, System.Random rng)
        {
            bool Can(TimeOfDay t) => t != null && (!t.IsNight || (biome != null && biome.Allows(t) && t.Allows(state, biome)));
            var times = System.Array.FindAll(db.times, t => Can(t) && !t.IsMidnight);
            var midnights = System.Array.FindAll(db.times, t => Can(t) && t.IsMidnight);
            int n = times.Length + (midnights.Length > 0 ? 1 : 0);
            if (n == 0) return null;
            int i = rng.Next(n);
            return i < times.Length ? times[i] : Pick(midnights, rng);
        }

        /// <summary>
        /// A state of the biome that allows <paramref name="clouds"/>, weighted as a random battle's (by how much of its
        /// band lies inside <paramref name="windLimit"/>); if none reaches the limit, any of them (inLimit false).
        /// </summary>
        public static WeatherState StateFor(WeatherBiome biome, Cloudiness clouds, System.Random rng, Vector2 windLimit, out bool inLimit)
        {
            inLimit = false;
            if (biome == null) return null;
            var fit = System.Array.FindAll(biome.allowedStates, s => s != null && s.Allows(clouds));
            float total = 0f;
            foreach (var s in fit) total += Overlap(s, windLimit);
            if (total <= 0f) return Pick(fit, rng);
            inLimit = true;
            float pick = (float)rng.NextDouble() * total;
            WeatherState state = null;
            foreach (var s in fit)
            {
                float w = Overlap(s, windLimit);
                if (w <= 0f) continue;
                state = s;
                if ((pick -= w) < 0f) break;
            }
            return state;
        }

        /// <summary>
        /// The same choice with every rule kept: a missing layer gets a default; a state the biome does not allow becomes
        /// the nearest allowed one (Beaufort); a cloudiness the state does not allow — the nearest allowed level.
        /// Every fix is logged (unless <paramref name="log"/> is false: the overlay asks every frame to warn before Apply).
        /// </summary>
        public static WeatherSelection Validate(WeatherDatabase db, WeatherSelection sel, bool log = true)
        {
            var asked = sel;
            if (sel.biome == null) sel.biome = db.Biome != null ? db.Biome : First(db.biomes);
            if (sel.time == null || (sel.biome != null && !sel.biome.Allows(sel.time))) sel.time = First(db.times);   // a night where there are none
            if (sel.biome != null && !sel.biome.Allows(sel.state))
                sel.state = Nearest(sel.biome.allowedStates, s => s.beaufort, sel.state != null ? sel.state.beaufort : 4);
            if (sel.time != null && !sel.time.Allows(sel.state, sel.biome)) sel.time = First(db.times);   // a storm's clouds: no night
            if (sel.state != null && (!sel.state.Allows(sel.cloudiness) || (sel.time != null && !sel.time.Allows(sel.cloudiness, sel.biome))))
                sel.cloudiness = Nearest(System.Array.FindAll(sel.state.allowedCloudiness, c => sel.time == null || sel.time.Allows(c, sel.biome)), c => c.level, sel.cloudiness != null ? sel.cloudiness.level : 0);
            if (log && !asked.Equals(sel) && asked.biome != null && asked.state != null && asked.cloudiness != null && asked.time != null)
                Debug.LogWarning($"[Weather] not allowed: {asked} → {sel}");
            return sel;
        }

        /// <summary>
        /// The numbers of a (valid) choice: a mean wind somewhere in the state's band (inside the limit), any direction;
        /// the sun where the time of day puts it in this biome (no randomness: the seed does not move the sun).
        /// </summary>
        public static WeatherSnapshot Resolve(WeatherSelection sel, System.Random rng, Vector2 windLimit)
        {
            var s = sel.state;
            if (s == null) return default;
            Vector2 band = Clip(s, windLimit);
            if (band.y < band.x) band = s.windSpeed;   // the limit misses the state (an explicit choice): its own band
            var snap = new WeatherSnapshot
            {
                windDirection = (float)rng.NextDouble() * 360f,
                windSpeed = Mathf.Lerp(band.x, band.y, (float)rng.NextDouble()),
                directionDrift = s.directionDrift,
                driftPeriod = s.driftPeriod,
                gustStrength = s.gustStrength,
                gustPeriod = s.gustPeriod,
                gustVeer = s.gustVeer,
                puffStrength = s.puffStrength,
                puffCoverage = s.puffCoverage,
            };
            SetSun(ref snap, sel, SunPosition.BaseHour(sel.biome, sel.time));
            SetGrade(ref snap, sel);
            SetClouds(ref snap, sel);
            return snap;
        }

        /// <summary>The sun at a solar hour in the choice's biome (its latitude and season); the air of its time of day.</summary>
        public static void SetSun(ref WeatherSnapshot snap, WeatherSelection sel, float hour)
        {
            float lat = sel.biome != null ? sel.biome.latitude : 45f, dec = sel.biome != null ? sel.biome.solarDeclination : 15f;
            SunPosition.FromHour(lat, dec, hour, out snap.sunElevation, out snap.sunAzimuth);
            snap.solarHour = hour;
            snap.byClock = false;
            snap.night = sel.time != null ? sel.time.night : NightLight.None;
            snap.turbidity = sel.time != null ? sel.time.turbidity : 2.5f;
        }

        /// <summary>The sun at any hour of the day and the night, with the dusk between them (M17.19); the air is left as it is.</summary>
        public static void SunByClock(ref WeatherSnapshot snap, WeatherBiome biome, float hour)
        {
            SunPosition.FromHour(biome.latitude, biome.solarDeclination, hour, out snap.sunElevation, out snap.sunAzimuth);
            snap.solarHour = hour;
            snap.byClock = true;
            snap.night = snap.sunElevation > WeatherSnapshot.LightsSwap ? NightLight.None
                : snap.sunElevation < -12f ? NightLight.Moon : hour > 12f ? NightLight.DuskMoon : NightLight.DawnMoon;
        }

        /// <summary>The colour grade: every layer's Post grade summed (WeatherPost keeps the sum within limits).</summary>
        public static void SetGrade(ref WeatherSnapshot snap, WeatherSelection sel)
        {
            snap.grade = Grade(sel.biome, sel.time != null ? sel.time.post : default, sel.state != null ? sel.state.post : default,
                sel.cloudiness != null ? sel.cloudiness.post : default, sel.cloudiness != null ? sel.cloudiness.clouds : default);
        }

        static PostGrade Grade(WeatherBiome biome, PostGrade time, PostGrade state, PostGrade cloudiness, in CloudLook clouds)
        {
            // Under an overcast the hour's warm grade goes (a sunset's warmth on a grey sky read pink, 2026-12-09)
            float keep = clouds.IsSet ? 1f - CloudLook.Overcastness(clouds.Grey()) : 1f;
            time.temperature *= keep; time.tint *= keep; time.saturation *= keep;
            var sum = time + state + cloudiness;
            return biome != null ? biome.post + sum : sum;
        }

        /// <summary>The clouds: the cloudiness level's look (no level, or one not filled in — the default cumulus).</summary>
        public static void SetClouds(ref WeatherSnapshot snap, WeatherSelection sel)
        {
            snap.clouds = sel.cloudiness != null && sel.cloudiness.clouds.IsSet ? sel.cloudiness.clouds : CloudLook.Default;
            if (sel.time != null && sel.time.IsNight && (sel.biome == null || !sel.biome.stormyNights)) { snap.clouds.storms = 0f; snap.clouds.anvils = 0f; }   // a dry night: no far showers either
        }

        /// <summary>
        /// A weather between the fixed ones (the career, M22.11): any wind, clouds between two levels, the sun, the moon and the
        /// air at the hour itself. The selection has the nearest names.
        /// </summary>
        /// <param name="windToward">degrees, as WindSystem</param>
        /// <param name="clouds">between the levels of Cloudiness</param>
        public static WeatherSelection Between(WeatherDatabase db, WeatherBiome biome, float windToward, float windSpeed, float clouds, float hour, out WeatherSnapshot snap)
        {
            var sel = new WeatherSelection { biome = biome };

            // the hour: the nearest time, and the two it lies between (midnight is both the first and the last)
            var times = new System.Collections.Generic.List<TimeOfDay>();
            float At(TimeOfDay t) => SunPosition.BaseHour(biome, t);
            float least = float.MaxValue;
            foreach (var t in db.times)
            {
                if (t == null || t.IsAurora || !biome.Allows(t)) continue;   // no northern lights in the tropics; F11 may still choose them
                times.Add(t);
                float gap = Mathf.Abs(Mathf.DeltaAngle(At(t) * 15f, hour * 15f));
                if (gap < least) { least = gap; sel.time = t; }
            }
            times.Sort((a, b) => At(a).CompareTo(At(b)));

            // the wind: its state, and the next one its speed leans to (whole in the middle of a band)
            System.Array.ForEach(biome.allowedStates, s => { if (sel.state == null || windSpeed >= s.windSpeed.x) sel.state = s; });
            float Middle(WeatherState s) => (s.windSpeed.x + s.windSpeed.y) * 0.5f;
            int at = System.Array.IndexOf(biome.allowedStates, sel.state);
            var toward = biome.allowedStates[Mathf.Clamp(at + (windSpeed > Middle(sel.state) ? 1 : -1), 0, biome.allowedStates.Length - 1)];
            float lean = toward == sel.state ? 0f : Mathf.InverseLerp(Middle(sel.state), Middle(toward), windSpeed);

            sel.cloudiness = Nearest(db.cloudiness, c => c.level, Mathf.RoundToInt(clouds));
            Cloudiness below = Nearest(db.cloudiness, c => c.level, Mathf.FloorToInt(clouds)), above = Nearest(db.cloudiness, c => c.level, Mathf.CeilToInt(clouds));
            float part = clouds - Mathf.Floor(clouds);

            snap = Resolve(sel, new System.Random(0), NoLimit);
            var next = sel;
            next.state = toward;
            snap = WeatherSnapshot.Lerp(snap, Resolve(next, new System.Random(0), NoLimit), lean);
            snap.windDirection = Mathf.Repeat(windToward, 360f);
            snap.windSpeed = windSpeed;
            next = sel;
            next.cloudiness = below;
            SetClouds(ref snap, next);
            var lower = snap.clouds;
            next.cloudiness = above;
            SetClouds(ref snap, next);
            snap.clouds = CloudLook.Lerp(lower, snap.clouds, part);

            int last = times.Count - 1, i = 0;
            while (i <= last && hour > At(times[i])) i++;
            TimeOfDay before = times[i > 0 ? i - 1 : last], after = times[i <= last ? i : 0];
            float past = Mathf.InverseLerp(i > 0 ? At(before) : At(before) - 24f, i <= last ? At(after) : At(after) + 24f, hour);
            SunByClock(ref snap, biome, hour);
            snap.turbidity = Mathf.Lerp(before.turbidity, after.turbidity, past);
            var timePost = PostGrade.Lerp(before.post, after.post, past);
            snap.grade = Grade(biome, timePost, PostGrade.Lerp(sel.state.post, toward.post, lean), PostGrade.Lerp(below.post, above.post, part), snap.clouds);
            return sel;
        }

        static Vector2 Clip(WeatherState s, Vector2 limit) =>
            new Vector2(Mathf.Max(s.windSpeed.x, limit.x), Mathf.Min(s.windSpeed.y, limit.y));

        static float Overlap(WeatherState s, Vector2 limit)
        {
            if (s == null) return 0f;
            Vector2 b = Clip(s, limit);
            return Mathf.Max(0f, b.y - b.x);
        }

        static T First<T>(T[] items) where T : Object
        {
            if (items != null) foreach (var i in items) if (i != null) return i;
            return null;
        }

        public static T Pick<T>(T[] items, System.Random rng) where T : Object
        {
            if (items == null || items.Length == 0) return null;
            return items[rng.Next(items.Length)];
        }

        static T Nearest<T>(T[] items, System.Func<T, int> key, int target) where T : Object
        {
            T best = null;
            int bestGap = int.MaxValue;
            if (items != null)
                foreach (var i in items)
                {
                    if (i == null) continue;
                    int gap = Mathf.Abs(key(i) - target);
                    if (gap < bestGap) { best = i; bestGap = gap; }
                }
            return best;
        }
    }
}
