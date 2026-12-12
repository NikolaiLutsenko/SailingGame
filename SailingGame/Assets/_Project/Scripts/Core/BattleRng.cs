using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.Core
{
    /// <summary>
    /// The arena's common random numbers (issue 96, MECHANICS.md M20.12). Off — in the game and in an arena run without
    /// the roll seed — every call here is plain UnityEngine.Random, exactly as before. On (the arena's -arenaRollSeed),
    /// every throw inside a battle is a number worked out from (the battle's seed, the ship, the source, the event), not
    /// the next one of a shared stream: two runs with the same seeds give a ship the same number for the same event
    /// (broadside no. v gun i, the k-th roll of decision X), and one ship doing something else does not shift the
    /// numbers of anything else. The throws are as random between battles as ever.
    /// Ship = her team (0 = side A, 1 = side B on the arena), never an instance id.
    /// </summary>
    public static class BattleRng
    {
        /// <summary>What the number is for. New values at the end only (the value is part of the number's key).</summary>
        public enum Src
        {
            Mood = 1, Decide, Think, Perception, Ammo, Lean, Shore, FireDelay,   // the bot (ShipAI)
            Spread, Ripple, HangFire, Recoil, Pellet,                            // the guns (ShipCannons)
            Ball,                                                                // a ball in flight (CannonballSystem)
            Hit, Crew, Module, GunHit, Hole, Fire, FireSpread, Galley, Blast,    // damage and fire (ShipDamage, ShipFire)
            Collision, Shoal, Mast, Sail, Other
        }

        /// <summary>The battle's throws come from its seed.</summary>
        public static bool On { get; private set; }

        static ulong seed;
        static float start;
        static double startD;   // the battle clock is worked out in doubles: the same in the same battle however long the copy has run
        static double fixedStartD;
        static int frame0;
        static bool clock;      // the battle clock runs (from the first Begin or Rebase on; End leaves it running)
        static readonly Dictionary<ulong, int> counts = new Dictionary<ulong, int>();

        /// <summary>The arena's trial of how far one changed decision carries (-arenaPerturb seconds): the first decision
        /// roll of ship 0 at or after this battle second is turned over (u → 1 − u), once. Negative = none.</summary>
        public static float PerturbAt = -1f;
        static bool perturbed;
        /// <summary>The battle second the trial's roll was turned over at (−1 = not yet, or no trial).</summary>
        public static float PerturbedAt { get; private set; } = -1f;

        /// <summary>A battle begins with its own seed (the arena, before the ships wake).</summary>
        public static void Begin(ulong battleSeed)
        {
            seed = battleSeed;
            Rebase();
            counts.Clear();
            perturbed = false;
            PerturbedAt = -1f;
            On = true;
        }

        /// <summary>
        /// The battle clock starts from zero now. The arena calls it (with the game's clock held) before it loads the scene
        /// anew for the next seeded battle: the scene wakes at battle second 0, as in a copy just started, where Time.time
        /// is 0 until the first battle. A timer set from Time.time at second 425 rounds differently from one set at second
        /// 0, so the same battle drifted by a frame here and there (measured 2026-12-12).
        /// </summary>
        public static void Rebase()
        {
            start = UnityEngine.Time.time;
            startD = UnityEngine.Time.timeAsDouble;
            fixedStartD = UnityEngine.Time.fixedTimeAsDouble;
            frame0 = UnityEngine.Time.frameCount;
            clock = true;
        }

        /// <summary>The battle's throws end; the battle clock keeps running until the next Rebase or Begin.</summary>
        public static void End() { On = false; counts.Clear(); }

        /// <summary>Seconds since the battle began (the arena's roll seed), else Time.time: a clock that is the same in the
        /// same battle of two runs however long the copy has run.</summary>
        public static float Time => clock ? Whole(UnityEngine.Time.timeAsDouble - startD, Quantum) : UnityEngine.Time.time;
        /// <summary>
        /// Seconds of game time in a frame when every frame is the same length (the arena without a picture: the frame is
        /// a whole number of physics steps), else 0. With it the battle clock is a whole number of frames, and the physics
        /// clock a whole number of steps: Unity's own clock is not — after 800 s of play "now − the battle's start" differs
        /// in the last digits from the same moment in a copy just started, and so did the phase of the waves (measured
        /// 2026-12-12: the twins' aim differed in the sixth digit from second 1).
        /// </summary>
        public static double Quantum;
        static float Whole(double t, double q) => q > 0.0 ? (float)(System.Math.Round(t / q) * q) : (float)t;
        /// <summary>Time.deltaTime; with <see cref="Quantum"/> and the battle clock — exactly one frame while the game runs.</summary>
        public static float Delta => clock && Quantum > 0.0 && UnityEngine.Time.deltaTime > 0f && !UnityEngine.Time.inFixedTimeStep ? (float)Quantum : UnityEngine.Time.deltaTime;
        /// <summary>The physics clock the same way (Time.fixedTime off).</summary>
        public static float FixedTime => clock ? Whole(UnityEngine.Time.fixedTimeAsDouble - fixedStartD, Quantum > 0.0 ? UnityEngine.Time.fixedDeltaTime : 0.0) : UnityEngine.Time.fixedTime;
        /// <summary>Frames since the battle began (the roll seed), else Time.frameCount.</summary>
        public static int Frame => clock ? UnityEngine.Time.frameCount - frame0 : UnityEngine.Time.frameCount;
        /// <summary>Time.time at which the battle began (0 when off): Time.time − Epoch is the battle clock.</summary>
        public static float Epoch => On ? start : 0f;

        /// <summary>A name as a key (the same in every run, unlike string.GetHashCode).</summary>
        public static int Key(string s)
        {
            unchecked
            {
                uint h = 2166136261;
                if (s != null) for (int i = 0; i < s.Length; i++) h = (h ^ s[i]) * 16777619;
                return (int)h;
            }
        }

        static ulong Mix(ulong x)
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }

        static ulong Cell(int ship, Src src, int a, int b, int c)
        {
            ulong x = Mix(seed ^ (ulong)(uint)ship * 0xC2B2AE3D27D4EB4FUL);
            x = Mix(x ^ (ulong)(uint)(int)src);
            x = Mix(x ^ (ulong)(uint)a);
            x = Mix(x ^ (ulong)(uint)b * 0x165667B19E3779F9UL);
            return Mix(x ^ (ulong)(uint)c * 0xD6E8FEB86659FD93UL);
        }

        static float Unit(ulong x) => (x >> 40) * (1f / 16777216f);   // [0, 1), 24 bits

        /// <summary>The number of one event named in full (broadside v, gun i, draw c): [0, 1). On only — see Value.</summary>
        public static float At(int ship, Src src, int a, int b = 0, int c = 0) => Unit(Cell(ship, src, a, b, c));

        /// <summary>The next number of this ship's own stream for (source, sub): the k-th call gets the k-th number,
        /// whatever any other stream did meanwhile. Sub — what exactly within the source (Key("weather gauge")).</summary>
        public static float Next(int ship, Src src, int sub = 0)
        {
            ulong cell = Cell(ship, src, sub, 0, 0);
            counts.TryGetValue(cell, out int k);
            counts[cell] = k + 1;
            return Unit(Mix(cell ^ (ulong)(uint)k * 0x9E3779B97F4A7C15UL));
        }

        // ---- What the game calls. Off: UnityEngine.Random, as before.

        /// <summary>[0, 1): Random.value off; on — the next of the stream (ship, source, sub).</summary>
        public static float Value(int ship, Src src, int sub = 0) => On ? Next(ship, src, sub) : Random.value;

        /// <summary>[0, 1) for an event named in full: Random.value off.</summary>
        public static float ValueAt(int ship, Src src, int a, int b = 0, int c = 0) => On ? At(ship, src, a, b, c) : Random.value;

        public static float Range(int ship, Src src, float min, float max, int sub = 0) => On ? min + (max - min) * Next(ship, src, sub) : Random.Range(min, max);

        /// <summary>min inclusive, max exclusive — as Random.Range(int, int).</summary>
        public static int Range(int ship, Src src, int min, int max, int sub = 0)
            => On ? (max <= min ? min : min + Mathf.Min((int)(Next(ship, src, sub) * (max - min)), max - min - 1)) : Random.Range(min, max);

        public static float RangeAt(int ship, Src src, float min, float max, int a, int b = 0, int c = 0)
            => On ? min + (max - min) * At(ship, src, a, b, c) : Random.Range(min, max);

        /// <summary>A standard normal number (Box-Muller, two draws of the stream).</summary>
        public static float Gauss(int ship, Src src, int sub = 0)
        {
            float u1 = Mathf.Max(Value(ship, src, sub), 1e-6f), u2 = Value(ship, src, sub);
            return Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Cos(2f * Mathf.PI * u2);
        }

        public static Vector2 InsideUnitCircle(int ship, Src src, int sub = 0)
        {
            if (!On) return Random.insideUnitCircle;
            float r = Mathf.Sqrt(Next(ship, src, sub)), a = 2f * Mathf.PI * Next(ship, src, sub);
            return new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
        }

        public static Vector3 OnUnitSphere(int ship, Src src, int sub = 0)
        {
            if (!On) return Random.onUnitSphere;
            float z = 2f * Next(ship, src, sub) - 1f, a = 2f * Mathf.PI * Next(ship, src, sub), r = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z));
            return new Vector3(r * Mathf.Cos(a), r * Mathf.Sin(a), z);
        }

        /// <summary>
        /// The roll of one of the bot's decisions (ShipAI.Decide and the other 15-85% rolls): the next number of
        /// (ship, Decide, the decision's name). The same u in two runs, so a change in the chance p flips the decision
        /// only where u falls between the old p and the new one. Carries the arena's perturbation trial (PerturbAt).
        /// </summary>
        public static float Decision(int ship, int sub)
        {
            float u = Value(ship, Src.Decide, sub);
            if (On && PerturbAt >= 0f && !perturbed && ship == 0 && Time >= PerturbAt)
            {
                perturbed = true;
                PerturbedAt = Time;
                u = 1f - u;
            }
            return u;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Quantum = 0.0;
            On = false;
            clock = false;
            PerturbAt = -1f;
            perturbed = false;
            PerturbedAt = -1f;
            counts.Clear();
        }
    }

    /// <summary>
    /// UnityEngine.Time for the battle's logic (issue 96, MECHANICS.md M20.12): the same, except that time and fixedTime
    /// are the battle clock (<see cref="BattleRng.Time"/>) when the arena's roll seed runs — then the same battle has the
    /// same clock, to the last bit, whether the copy has just started (Time.time 0 at the battle's start) or has played
    /// for an hour (a timer set at second 425 rounds differently from one set at second 0, and the twins drifted apart
    /// by a frame here and there). Off (the game, the arena without the roll seed) — exactly UnityEngine.Time.
    /// The logic's files take it in place of UnityEngine.Time with <c>using Time = SailingGame.Core.BattleTime;</c>
    /// inside their namespace; a member missing here is a compile error, not a silent change.
    /// </summary>
    public static class BattleTime
    {
        public static float time => BattleRng.Time;
        public static float fixedTime => BattleRng.FixedTime;
        public static float deltaTime => BattleRng.Delta;
        public static float fixedDeltaTime => UnityEngine.Time.fixedDeltaTime;
        public static float unscaledDeltaTime => UnityEngine.Time.unscaledDeltaTime;
        public static float realtimeSinceStartup => UnityEngine.Time.realtimeSinceStartup;
        public static int frameCount => UnityEngine.Time.frameCount;
    }
}
