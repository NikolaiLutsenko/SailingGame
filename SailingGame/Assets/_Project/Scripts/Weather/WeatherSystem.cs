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

        public int Seed => seed;
        public WeatherSelection Selection => selection;
        public WeatherSnapshot Snapshot => snapshot;

        static readonly System.Random seeds = new System.Random();

        void OnEnable() => Instance = this;
        void OnDisable() { if (Instance == this) Instance = null; }

        /// <summary>A new random battle's weather (inside the database's battle wind limit), applied at once.</summary>
        public bool BeginRandomBattle()
        {
            if (database == null) { Debug.LogWarning("[Weather] no WeatherDatabase: the wind is left as it is"); return false; }
            int s = fixedSeed != 0 ? fixedSeed : seeds.Next(1, 1 << 24);   // < 2^24: exact as a float in the battle record
            var rng = new System.Random(s);
            var sel = WeatherResolver.RandomBattle(database, rng, database.battleWindLimit);
            Set(s, sel, WeatherResolver.Resolve(sel, rng, database.battleWindLimit));
            return true;
        }

        /// <summary>An explicit choice (debug overlay, pre-battle screen): fixed by the rules, its whole wind band.</summary>
        public void Apply(WeatherSelection choice, int withSeed)
        {
            if (database == null) return;
            var rng = new System.Random(withSeed);
            var sel = WeatherResolver.Validate(database, choice);
            Set(withSeed, sel, WeatherResolver.Resolve(sel, rng, WeatherResolver.NoLimit));
        }

        void Set(int s, WeatherSelection sel, WeatherSnapshot snap)
        {
            seed = s;
            selection = sel;
            snapshot = snap;
            Push();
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
