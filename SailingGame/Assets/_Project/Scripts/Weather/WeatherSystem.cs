using SailingGame.Wind;
using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// The weather of the battle: the choice, its seed and the snapshot every system reads. For now it only drives
    /// the wind (WindSystem); sky, rain, fog follow in later tasks. Without it WindSystem keeps its inspector values.
    /// </summary>
    [DefaultExecutionOrder(-190)]
    public class WeatherSystem : MonoBehaviour
    {
        public WeatherDatabase database;
        [Tooltip("Debug: every battle uses this seed, so it gets the same weather (0 = a new seed each battle)")]
        public int fixedSeed;

        [Header("Now (read only)")]
        [SerializeField] int seed;
        [SerializeField] WeatherSelection selection;
        [SerializeField] WeatherSnapshot snapshot;

        public static WeatherSystem Instance { get; private set; }

        /// <summary>The weather has changed (a battle, Apply, the time of day or the sun in the overlay): sky, light.</summary>
        public static event System.Action<WeatherSystem> Changed;

        public int Seed => seed;
        public WeatherSelection Selection => selection;
        public WeatherSnapshot Snapshot => snapshot;
        /// <summary>The last change was a new battle's weather (comes at once), not a change in the overlay (may blend).</summary>
        public bool BattleStart { get; private set; }

        static readonly System.Random seeds = new System.Random();

        WeatherDatabase sessionDatabase;

        void OnEnable()
        {
            if (Application.isPlaying && database != null && sessionDatabase == null)
                database = sessionDatabase = Instantiate(database);
            Instance = this;
        }

        void OnDisable() { if (Instance == this) Instance = null; }
        void OnDestroy() { if (sessionDatabase != null) Destroy(sessionDatabase); }

        /// <summary>
        /// A new battle's weather, applied at once: random inside the database's battle wind limit, except what the
        /// pre-battle screen chose. <paramref name="time"/> — this time of day; <paramref name="state"/> — this state, its
        /// wind anywhere in its whole band (the limit does not apply: the player asked for it) and a cloudiness it allows;
        /// <paramref name="clouds"/> — this cloudiness, and (no state chosen) a state that allows it, by the limit as a
        /// random battle's. Null = random. MECHANICS.md M17.4.
        /// </summary>
        /// <param name="withSeed">this seed (the arena's weather seed, M20.10); 0 = <see cref="fixedSeed"/> or a new one</param>
        public bool BeginRandomBattle(TimeOfDay time = null, WeatherState state = null, Cloudiness clouds = null, int withSeed = 0)
        {
            if (database == null) { Debug.LogWarning("[Weather] no WeatherDatabase: the wind is left as it is"); return false; }
            int s = withSeed != 0 ? withSeed : fixedSeed != 0 ? fixedSeed : seeds.Next(1, 1 << 24);   // < 2^24: exact as a float in the battle record
            var rng = new System.Random(s);
            var sel = WeatherResolver.RandomBattle(database, rng, database.battleWindLimit);
            Vector2 limit = database.battleWindLimit;
            if (state != null)
            {
                sel.state = state;
                sel.cloudiness = clouds != null ? clouds : WeatherResolver.Pick(state.allowedCloudiness, rng);
                limit = WeatherResolver.NoLimit;
            }
            else if (clouds != null)
            {
                sel.cloudiness = clouds;
                sel.state = WeatherResolver.StateFor(sel.biome, clouds, rng, limit, out bool inLimit);
                if (!inLimit) limit = WeatherResolver.NoLimit;   // no state with these clouds has wind inside the limit
            }
            if (time != null) sel.time = time;
            if (state != null || time != null || clouds != null) sel = WeatherResolver.Validate(database, sel);
            BattleStart = true;
            if (withSeed != 0 && WindSystem.Instance != null) WindSystem.Instance.RestartClock(s);   // the same wind course too, its own per battle (M20.10)
            Set(s, sel, WeatherResolver.Resolve(sel, rng, limit));
            return true;
        }

        /// <summary>This weather at once, as a battle's (the career, M22.11), and from it on by the career's clock: <see cref="Follow"/>.</summary>
        public void Begin(int withSeed, in WeatherSelection choice, in WeatherSnapshot numbers)
        {
            BattleStart = true;
            Set(withSeed, choice, numbers, true);
        }

        /// <summary>The weather goes by the career's clock (M17.19): the sky, the clouds and the wind follow small steps
        /// smoothly. Changed by hand (F11), it is <see cref="Fixed"/>.</summary>
        public bool Following { get; private set; }
        /// <summary>The career's weather stands as it was set by hand, the map and back too, till it is let go (F11; CareerVoyage.FreeWeather).</summary>
        public bool Fixed { get; private set; }
        /// <summary>The career's weather stands from now on as it is.</summary>
        public void Fix() => ByHand();

        /// <summary>The next small step of the weather that is <see cref="Following"/>.</summary>
        public void Follow(in WeatherSelection choice, in WeatherSnapshot numbers)
        {
            if (!Following) return;
            selection = choice;
            snapshot = numbers;
            BattleStart = false;
            if (WindSystem.Instance != null) WindSystem.Instance.Move(numbers);
            Changed?.Invoke(this);
        }

        /// <summary>Between the steps, every frame: the sun alone, nobody told (WeatherSky looks itself).</summary>
        public void FollowSun(float hour)
        {
            if (Following) WeatherResolver.SunByClock(ref snapshot, selection.biome, hour);
        }

        void ByHand()
        {
            if (Following) { Fixed = true; Debug.Log("[Weather] fixed by hand: it no longer goes by the career's clock"); }
            Following = false;
            BattleStart = false;
        }

        /// <summary>An explicit choice (debug overlay, pre-battle screen): fixed by the rules, its whole wind band.</summary>
        /// <param name="keepSun">The overlay's Apply: a sun moved by hand stays where it is if the biome and the time of
        /// day stay (else the time of day's base place)</param>
        /// <param name="keepWind">F11: the wind goes on from where it blows now; its speed stays in the same state, else the middle of the new one's band</param>
        public void Apply(WeatherSelection choice, int withSeed, bool keepSun = false, bool keepWind = false)
        {
            if (database == null) return;
            var rng = new System.Random(withSeed);
            var sel = WeatherResolver.Validate(database, choice);
            var snap = WeatherResolver.Resolve(sel, rng, WeatherResolver.NoLimit);
            if (keepSun && selection.state != null && sel.biome == selection.biome && sel.time == selection.time)
                WeatherResolver.SetSun(ref snap, sel, snapshot.solarHour);
            if (keepSun) snap.moon = snapshot.moon;
            if (keepWind && selection.state != null)
            {
                snap.windDirection = WindSystem.Instance != null ? WindSystem.Instance.baseDirection : snapshot.windDirection;
                snap.windSpeed = sel.state == selection.state ? snapshot.windSpeed : (sel.state.windSpeed.x + sel.state.windSpeed.y) * 0.5f;
            }
            BattleStart = false;
            Set(withSeed, sel, snap);
        }

        /// <summary>Another time of day, the rest kept: the sun goes to its base place (debug overlay).</summary>
        public void SetTime(TimeOfDay time)
        {
            if (selection.state == null || time == null) return;
            bool other = time.IsNight != (selection.time != null && selection.time.IsNight);
            selection.time = time;
            if (other) WeatherResolver.SetClouds(ref snapshot, selection);   // a night has no storm clouds
            WeatherResolver.SetGrade(ref snapshot, selection);
            WeatherResolver.SetSun(ref snapshot, selection, SunPosition.BaseHour(selection.biome, time));
            ByHand();
            Changed?.Invoke(this);
        }

        /// <summary>The sun at another solar hour of this biome's day, the rest kept (debug overlay).</summary>
        /// <param name="byClock">the career's: the night's hours too</param>
        public void SetSolarHour(float hour, bool byClock = false)
        {
            if (selection.state == null) return;
            if (byClock) WeatherResolver.SunByClock(ref snapshot, selection.biome, hour);
            else WeatherResolver.SetSun(ref snapshot, selection, hour);
            ByHand();
            Changed?.Invoke(this);
        }

        /// <summary>Another phase of the moon (WeatherSnapshot.moon), the rest kept (debug overlay).</summary>
        public void TuneMoon(float phase)
        {
            if (selection.state == null) return;
            snapshot.moon = phase;
            ByHand();
            Instant = true;
            Changed?.Invoke(this);
            Instant = false;
        }

        /// <summary>
        /// The wind's numbers set by hand (F11: direction, speed, drift, gusts, puffs), the rest kept; the wind only, no
        /// sky bake. MECHANICS.md M17.2.
        /// </summary>
        public void TuneWind(in WeatherSnapshot wind)
        {
            if (selection.state == null) return;
            snapshot.windDirection = wind.windDirection;
            snapshot.windSpeed = wind.windSpeed;
            snapshot.directionDrift = wind.directionDrift;
            snapshot.gustStrength = wind.gustStrength;
            snapshot.puffStrength = wind.puffStrength;
            snapshot.puffCoverage = wind.puffCoverage;
            ByHand();
            Push();
        }

        /// <summary>
        /// The clouds' look set by hand (F11: how many of each kind…): at once, no blend; the sky is baked again (its
        /// grey follows the coverage). MECHANICS.md M17.2.
        /// </summary>
        public void TuneClouds(in CloudLook look)
        {
            if (selection.state == null) return;
            snapshot.clouds = look;
            ByHand();
            Instant = true;
            Changed?.Invoke(this);
            Instant = false;
        }

        /// <summary>True while a change by hand is announced: the clouds take it at once, not over their transition.</summary>
        public bool Instant { get; private set; }

        void Set(int s, WeatherSelection sel, WeatherSnapshot snap, bool follows = false)
        {
            if (Following && !follows && !BattleStart) Fixed = true;   // Apply
            Following = follows;
            if (follows || BattleStart) Fixed = false;
            seed = s;
            selection = sel;
            snapshot = snap;
            Push();
            Changed?.Invoke(this);
        }

        void Push()
        {
            var wind = WindSystem.Instance;
            if (wind == null || selection.state == null) return;
            wind.directionDrift = snapshot.directionDrift;
            wind.driftPeriod = snapshot.driftPeriod;
            wind.gustStrength = snapshot.gustStrength;
            wind.gustPeriod = snapshot.gustPeriod;
            wind.gustVeer = snapshot.gustVeer;
            wind.puffStrength = snapshot.puffStrength;
            wind.puffCoverage = snapshot.puffCoverage;
            wind.SetBase(snapshot.windDirection, snapshot.windSpeed);
        }
    }
}
