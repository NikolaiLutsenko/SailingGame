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

        void OnEnable() => Instance = this;
        void OnDisable() { if (Instance == this) Instance = null; }

        /// <summary>
        /// A new battle's weather, applied at once: random inside the database's battle wind limit, except what the
        /// pre-battle screen chose. <paramref name="time"/> — this time of day; <paramref name="state"/> — this state, its
        /// wind anywhere in its whole band (the limit does not apply: the player asked for it) and a cloudiness it allows.
        /// Null = random. MECHANICS.md M17.4.
        /// </summary>
        public bool BeginRandomBattle(TimeOfDay time = null, WeatherState state = null)
        {
            if (database == null) { Debug.LogWarning("[Weather] no WeatherDatabase: the wind is left as it is"); return false; }
            int s = fixedSeed != 0 ? fixedSeed : seeds.Next(1, 1 << 24);   // < 2^24: exact as a float in the battle record
            var rng = new System.Random(s);
            var sel = WeatherResolver.RandomBattle(database, rng, database.battleWindLimit);
            sel.rain = WeatherResolver.PickRain(database, s);
            Vector2 limit = database.battleWindLimit;
            if (state != null)
            {
                sel.state = state;
                sel.cloudiness = WeatherResolver.Pick(state.allowedCloudiness, rng);
                limit = WeatherResolver.NoLimit;
            }
            if (time != null) sel.time = time;
            if (state != null || time != null) sel = WeatherResolver.Validate(database, sel);
            BattleStart = true;
            Set(s, sel, WeatherResolver.Resolve(sel, rng, limit));
            return true;
        }

        /// <summary>An explicit choice (debug overlay, pre-battle screen): fixed by the rules, its whole wind band.</summary>
        /// <param name="keepSun">The overlay's Apply: a sun moved by hand stays where it is if the biome and the time of
        /// day stay (else the time of day's base place)</param>
        public void Apply(WeatherSelection choice, int withSeed, bool keepSun = false)
        {
            if (database == null) return;
            var rng = new System.Random(withSeed);
            var sel = WeatherResolver.Validate(database, choice);
            var snap = WeatherResolver.Resolve(sel, rng, WeatherResolver.NoLimit);
            if (keepSun && selection.state != null && sel.biome == selection.biome && sel.time == selection.time)
                WeatherResolver.SetSun(ref snap, sel, snapshot.solarHour);
            BattleStart = false;
            Set(withSeed, sel, snap);
        }

        /// <summary>Another time of day, the rest kept: the sun goes to its base place (debug overlay).</summary>
        public void SetTime(TimeOfDay time)
        {
            if (selection.state == null || time == null) return;
            selection.time = time;
            WeatherResolver.SetGrade(ref snapshot, selection);
            SetSolarHour(SunPosition.BaseHour(selection.biome, time));
        }

        /// <summary>The sun at another solar hour of this biome's day, the rest kept (debug overlay).</summary>
        public void SetSolarHour(float hour)
        {
            if (selection.state == null) return;
            WeatherResolver.SetSun(ref snapshot, selection, hour);
            BattleStart = false;
            Changed?.Invoke(this);
        }

        void Set(int s, WeatherSelection sel, WeatherSnapshot snap)
        {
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
