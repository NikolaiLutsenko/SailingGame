using System.Collections.Generic;
using SailingGame.AI;
using SailingGame.CameraControl;
using SailingGame.Combat;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.Wind;
using SailingGame.Weather;
using UnityEngine;

namespace SailingGame.Audio
{
    /// <summary>
    /// All game sound, one object for every ship. Creates itself when a scene starts (if the SoundBank exists), so
    /// scenes need no setup. It listens to what already happens in the game:
    /// - guns (<see cref="ShipCannons.AnyFired"/>): a close blast, blending into a distant rumble far off (a far ship's
    ///   whole broadside as one rolling broadside); then the gun crews running out and reloading, near ships only;
    /// - balls flying past the ear whistle (round shot, grape, chain each its own);
    /// - hits (<see cref="CannonballSystem.HitShip"/>): wood, canvas, rigging, grapeshot, a gun struck; misses: splashes;
    /// - masts going over and landing in the sea, fires lit / out / burning, a ship foundering, victory;
    /// - every ship: sails set or taken in, canvas luffing head to wind, yards braced round, crew hit, crew ordered to a
    ///   job; the player's helm and ammo choice; an anchor let go; the drum when a battle begins;
    /// - beds: open sea, wind by its strength, gulls when it is quiet, water along the player's hull (the hull creaks under repairs).
    /// The ear sits between the camera and what it looks at. A shot is heard a moment after it is seen (sound travels),
    /// scaled down by <see cref="delayScale"/>: the true delay (1.6 s at 550 m) reads as lag in a game.
    /// Sound fades with distance more gently than real life (<see cref="distanceFalloff"/>), so the enemy's battle
    /// (masts, hits half a kilometre off) is heard over the sea. A sound id with no clips yet is skipped silently.
    /// </summary>
    public class GameAudio : MonoBehaviour
    {
        public static GameAudio Instance { get; private set; }

        public SoundBank bank;

        [Header("Volume")]
        [Range(0f, 1f)] public float master = 1f;
        [Range(0f, 1f)] public float sfx = 1f;
        [Range(0f, 1f)] public float ambience = 0.56f;
        [Range(0f, 1f)] public float music = 0.7f;
        [Range(0f, 1f)] public float ui = 1f;

        [Header("Listening point")]
        [Tooltip("0 = at the camera, 1 = at what the camera looks at (the ship). Lower: zooming out makes the ship quieter")]
        [Range(0f, 1f)] public float listenerTowardTarget = 0.4f;

        [Header("Distance")]
        [Tooltip("How fast sound fades with distance beyond a sound's min distance: 1 = real life (1/d), 0.5 = gentler (1/√d)")]
        [Range(0.2f, 1f)] public float distanceFalloff = 0.5f;
        [Tooltip("m/s")]
        public float speedOfSound = 343f;
        [Tooltip("Delay = distance / speed of sound × this. 1 = physical (550 m → 1.6 s), 0 = none")]
        [Range(0f, 1f)] public float delayScale = 0.4f;
        [Tooltip("Never more delay than this, s")]
        public float maxDelay = 0.8f;
        [Tooltip("Guns: only the close blast up to x m, only the distant rumble beyond y m, a blend between")]
        public Vector2 cannonNearFar = new Vector2(120f, 420f);
        [Tooltip("Gun crews (run-out, reload) and other small ship sounds only for ships closer than this, m")]
        public float crewSoundRange = 220f;
        [Tooltip("The yards creak round (yard_brace) only when they are this far (degrees) from where the crew hauls them: a real swing, not following the wind as the ship turns")]
        public float braceSwingStart = 15f;

        [Header("Balls flying past")]
        [Tooltip("A ball passing closer than this to the ear whistles, m")]
        public float whistleRadius = 45f;
        [Tooltip("Start the whistle this long before the ball is closest, s")]
        public float whistleLead = 0.45f;

        [Header("Ambience")]
        [Tooltip("Wind speed (m/s) where the strong wind starts to come in, and where it is full")]
        public Vector2 strongWind = new Vector2(9f, 16f);
        [Tooltip("Player ship speed (m/s) at which water along the hull is full")]
        public float fullWaterSpeed = 6f;
        [Tooltip("Gulls every so often (s) while no gun has fired for 20 s")]
        public Vector2 gullsEvery = new Vector2(25f, 70f);
        [Tooltip("Camera height above the sea (m) where the sea is full, and where it is down to seaHighVolume")]
        public Vector2 seaByHeight = new Vector2(15f, 250f);
        [Range(0f, 1f)] public float seaHighVolume = 0.25f;

        [Header("Weather (MECHANICS.md M17.17)")]
        [Tooltip("Wind (m/s, with its puffs) where the rough sea starts to come in, and where it is full")]
        public Vector2 roughSea = new Vector2(7f, 11f);
        [Tooltip("Wind (m/s) where the storm sea starts to come in, and where it is full")]
        public Vector2 stormSea = new Vector2(11.5f, 15.5f);
        [Tooltip("Wind (m/s) where the gale shrieking in the rigging starts to come in, and where it is full")]
        public Vector2 stormWind = new Vector2(13f, 17f);
        [Tooltip("Heavy rain (share of the rain map round the ear, 0..1) at which the downpour is full")]
        public float fullDownpour = 0.6f;
        [Tooltip("Lightning closer than this (m) cracks; farther it only rumbles")]
        public float thunderCrack = 3000f;
        [Tooltip("Thunder volume at the nearest and the farthest lightning (Lightning.distance)")]
        public Vector2 thunderVolume = new Vector2(1f, 0.35f);
        [Tooltip("Thunder comes this share of the true sound delay after its flash (1 = real: up to 29 s at 10 km, too late to belong to it)")]
        [Range(0f, 1f)] public float thunderDelayShare = 0.15f;
        [Tooltip("And no later than this, s")]
        public float thunderMaxDelay = 4f;
        [Tooltip("How fast loops fade in and out, volume per second")]
        public float loopFade = 1.5f;

        [Min(8)] public int voices = 64;
        [Tooltip("Log a warning when one sound (not guns/hits/splashes) plays more than this many times in 10 s")]
        public int spamWarning = 12;

        class Voice { public AudioSource src; public string id; public double start, busyUntil; }

        class Loop
        {
            public AudioSource src;
            public SoundBank.Entry entry;
            public float target, current;
            public int touched;
        }

        struct Scheduled
        {
            public float at;
            public string id;
            public Transform follow;
            public Vector3 position;
            public float volume, pitch;
        }

        /// <summary>What the sound system remembers about a ship from frame to frame.</summary>
        class ShipState
        {
            public ShipHelmControl helm;
            public ShipCrewOrders orders;
            public int tier = -1, crew = -1, ammo = -1;
            public CrewDuty duty;
            public float rudder;
            public float nextBrace, nextHelm, nextLuff, nextSail, nextOrders;
            public bool braceMoving, handling;
            public int ready = -1;   // bit 0 port, bit 1 starboard loaded (player); -1 = not known yet
            public float lastShot = -99f, broadsideUntil = -99f;
        }

        readonly List<Voice> pool = new List<Voice>();
        readonly Dictionary<(int, string), Loop> loops = new Dictionary<(int, string), Loop>();
        readonly List<(int, string)> deadLoops = new List<(int, string)>();
        readonly List<Scheduled> scheduled = new List<Scheduled>();
        readonly Dictionary<ShipFire, int> fireCounts = new Dictionary<ShipFire, int>();
        readonly HashSet<ShipDamage> foundering = new HashSet<ShipDamage>();
        readonly Dictionary<ShipTeam, ShipState> ships = new Dictionary<ShipTeam, ShipState>();
        readonly Dictionary<ShipCannons, ShipTeam> gunOwners = new Dictionary<ShipCannons, ShipTeam>();
        readonly HashSet<ShipAnchor> anchors = new HashSet<ShipAnchor>();
        readonly HashSet<int> whistled = new HashSet<int>();
        readonly Dictionary<string, (float start, int n)> playCounts = new Dictionary<string, (float, int)>();
        readonly Dictionary<(float, float), AnimationCurve> rolloffs = new Dictionary<(float, float), AnimationCurve>();
        ShipFire[] fires = System.Array.Empty<ShipFire>();
        Transform listener;
        AudioListener ear;
        Camera lastCamera;
        ShipTeam player;
        BattleManager battle;
        int lastOutcome;
        float nextScan, nextGulls, lastGunTime = -99f;
        float rolloffBuiltFor = -1f;
        float nextRainLog;
        Vector2 loggedRain;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (SailingGame.Core.GameSettings.AudioMutedForRun || Instance != null) return;
            var bank = Resources.Load<SoundBank>(SoundBank.ResourcePath);
            if (bank == null)
            {
                Debug.Log("[Audio] No SoundBank yet (SailingGame → Audio → Rebuild Sound Bank): no sound");
                return;
            }
            var go = new GameObject("GameAudio");
            DontDestroyOnLoad(go);
            var a = go.AddComponent<GameAudio>();
            a.bank = bank;
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
            var lgo = new GameObject("Audio Listener");
            lgo.transform.SetParent(transform, false);
            listener = lgo.transform;
            // only one ear: ours (the camera's off at once, not on the first PlaceEar: Unity warns of two listeners)
            foreach (var l in FindObjectsByType<AudioListener>(FindObjectsSortMode.None)) l.enabled = false;
            ear = lgo.AddComponent<AudioListener>();
            for (int i = 0; i < voices; i++) pool.Add(new Voice { src = NewSource("Voice " + i) });
            nextGulls = Random.Range(gullsEvery.x * 0.3f, gullsEvery.y * 0.5f);
        }

        /// <summary>The scene's zero has moved (thunder on its way).</summary>
        void Carry(Vector3 by)
        {
            for (int i = 0; i < scheduled.Count; i++) { var s = scheduled[i]; if (s.position != Vector3.zero) s.position += by; scheduled[i] = s; }
        }

        void OnEnable()
        {
            World.SceneZero.Moved += Carry;
            ShipCannons.AnyFired += OnFired;
            ShipCannons.AnyRunOut += OnRunOut;
            CannonballSystem.HitShip += OnHit;
            CannonballSystem.Impact += OnImpact;
            ShipMasts.MastFell += OnMastFell;
            ShipMasts.MastLanded += OnMastLanded;
            ShipDamage.GunHit += OnGunHit;
            BattleManager.Began += OnBattleBegan;
            ShipCannons.BroadsideOrdered += OnBroadsideOrdered;
            ShipCollisions.Collided += OnCollided;
            ShipCollisions.HitShore += OnHitShore;
            ShipCollisions.Shoal += OnShoal;
            Lightning.Struck += OnThunder;
        }

        void OnDisable()
        {
            World.SceneZero.Moved -= Carry;
            ShipCannons.AnyFired -= OnFired;
            ShipCannons.AnyRunOut -= OnRunOut;
            CannonballSystem.HitShip -= OnHit;
            CannonballSystem.Impact -= OnImpact;
            ShipMasts.MastFell -= OnMastFell;
            ShipMasts.MastLanded -= OnMastLanded;
            ShipDamage.GunHit -= OnGunHit;
            BattleManager.Began -= OnBattleBegan;
            ShipCannons.BroadsideOrdered -= OnBroadsideOrdered;
            ShipCollisions.Collided -= OnCollided;
            ShipCollisions.HitShore -= OnHitShore;
            ShipCollisions.Shoal -= OnShoal;
            Lightning.Struck -= OnThunder;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        AudioSource NewSource(string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var s = go.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.dopplerLevel = 0f;
            return s;
        }

        float Bus(SoundBus b) => b switch
        {
            SoundBus.Ambience => ambience,
            SoundBus.Music => music,
            SoundBus.UI => ui,
            _ => sfx,
        };

        public Vector3 EarPosition => listener != null ? listener.position : Vector3.zero;

        float Distance(Vector3 p) => Vector3.Distance(EarPosition, p);

        /// <summary>
        /// Full volume up to min distance, then (min/d)^falloff, faded out to nothing over the last fifth up to max.
        /// Unity's custom rolloff runs over 0..maxDistance.
        /// </summary>
        void ApplyDistance(AudioSource s, SoundBank.Entry e)
        {
            s.spatialBlend = e.spatialBlend;
            s.minDistance = e.minDistance;
            s.maxDistance = e.maxDistance;
            if (e.spatialBlend <= 0.01f) return;
            if (!Mathf.Approximately(rolloffBuiltFor, distanceFalloff)) { rolloffs.Clear(); rolloffBuiltFor = distanceFalloff; }
            var key = (e.minDistance, e.maxDistance);
            if (!rolloffs.TryGetValue(key, out var curve))
            {
                float min = Mathf.Max(0.1f, e.minDistance), max = Mathf.Max(min * 1.01f, e.maxDistance);
                var keys = new List<Keyframe> { new Keyframe(0f, 1f), new Keyframe(min / max, 1f) };
                const int steps = 16;
                for (int i = 1; i <= steps; i++)
                {
                    float d = min * Mathf.Pow(max / min, i / (float)steps);   // spaced evenly on a log scale
                    float x = d / max;
                    float g = Mathf.Pow(min / d, distanceFalloff) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.8f, 1f, x)));
                    keys.Add(new Keyframe(x, g));
                }
                curve = new AnimationCurve(keys.ToArray());
                for (int i = 0; i < curve.length; i++) curve.SmoothTangents(i, 0f);
                rolloffs[key] = curve;
            }
            s.rolloffMode = AudioRolloffMode.Custom;
            s.SetCustomCurve(AudioSourceCurveType.CustomRolloff, curve);
        }

        // ---------------------------------------------------------------- one-shots

        /// <summary>Plays a variation of <paramref name="id"/> at a point (3D) or, for 2D sounds, anywhere.</summary>
        public void Play(string id, Vector3 position, float volume = 1f, float pitchScale = 1f, float delay = 0f, float muffle = 0f)
        {
            if (bank == null || volume <= 0.001f) return;
            var e = bank.Get(id);
            if (e == null || !e.HasClips) return;
            float now = Time.unscaledTime;
            if (now - e.lastPlayed < e.minInterval) return;

            bool spatial = e.spatialBlend > 0.01f;
            float dist = spatial ? Distance(position) : 0f;
            if (dist > e.maxDistance) return;
            e.lastPlayed = now;
            if (spatial && speedOfSound > 0f) delay += Mathf.Min(maxDelay, dist / speedOfSound * delayScale);

            using var perf = SailingGame.Core.PerfTimer.Measure("Audio.Play");
            var clip = e.Pick();
            var v = TakeVoice(e.id, e.maxVoices);
            var s = v.src;
            s.Stop();
            s.clip = clip;
            s.loop = false;
            s.transform.position = spatial ? position : EarPosition;
            s.volume = e.volume * volume * Bus(e.bus);
            s.pitch = Random.Range(e.pitch.x, e.pitch.y) * pitchScale;
            ApplyDistance(s, e);
            Muffle(s, muffle);
            double start = AudioSettings.dspTime + delay;
            s.PlayScheduled(start);
            v.id = e.id;
            v.start = start;
            v.busyUntil = start + clip.length / Mathf.Max(0.05f, s.pitch);
            CountPlay(e.id);
        }

        /// <summary>Something playing over and over is a bug somewhere (a state flickering): say which sound.</summary>
        void CountPlay(string id)
        {
            if (spamWarning <= 0 || id.StartsWith("cannon_fire") || id.StartsWith("hit_") || id.StartsWith("splash") ||
                id == "ball_whistle" || id == "grape_whizz" || id == "chain_whirr" || id == "cannon_runout" || id == "cannon_reload") return;
            float now = Time.unscaledTime;
            playCounts.TryGetValue(id, out var c);
            if (now - c.start > 10f) c = (now, 0);
            c.n++;
            if (c.n == spamWarning + 1) Debug.LogWarning($"[Audio] {id} played {c.n} times in {now - c.start:F1} s: something keeps triggering it");
            playCounts[id] = c;
        }

        /// <summary>A 2D sound (UI, stingers).</summary>
        public void Play2D(string id, float volume = 1f) => Play(id, EarPosition, volume);

        /// <summary>Plays later (game time), at a transform that may move meanwhile (a gun on a rolling ship).</summary>
        public void PlayLater(float seconds, string id, Transform follow, Vector3 position, float volume = 1f, float pitch = 1f)
        {
            scheduled.Add(new Scheduled { at = Time.time + seconds, id = id, follow = follow, position = position, volume = volume, pitch = pitch });
        }

        void RunScheduled()
        {
            for (int i = scheduled.Count - 1; i >= 0; i--)
            {
                var s = scheduled[i];
                if (Time.time < s.at) continue;
                scheduled.RemoveAt(i);
                if (s.follow == null && s.position == Vector3.zero) continue;   // its gun is gone
                Play(s.id, s.follow != null ? s.follow.position : s.position, s.volume, s.pitch);
            }
        }

        Voice TakeVoice(string id, int maxVoices)
        {
            double now = AudioSettings.dspTime;
            int same = 0;
            Voice oldestSame = null, free = null, oldest = null;
            foreach (var v in pool)
            {
                bool busy = v.busyUntil > now;
                if (busy && v.id == id)
                {
                    same++;
                    if (oldestSame == null || v.start < oldestSame.start) oldestSame = v;
                }
                if (!busy && free == null) free = v;
                if (oldest == null || v.start < oldest.start) oldest = v;
            }
            if (same >= maxVoices && oldestSame != null) return oldestSame;
            return free ?? oldest;
        }

        // ---------------------------------------------------------------- loops

        /// <summary>
        /// Keeps a looping sound going this frame for an owner (one loop per owner and id), fading toward
        /// <paramref name="volume"/>. A loop nobody asks for fades out and stops.
        /// </summary>
        public void SetLoop(Object owner, string id, Vector3 position, float volume) => SetLoop(owner, id, position, volume, id);

        /// <summary>The same, keyed by <paramref name="key"/> but playing <paramref name="sound"/> (one sound in two roles per owner).</summary>
        /// <param name="muffle">what is over this many Hz is lost behind a wall; 0 = nothing is</param>
        void SetLoop(Object owner, string key0, Vector3 position, float volume, string sound, float muffle = 0f)
        {
            if (bank == null) return;
            var key = (owner != null ? owner.GetInstanceID() : 0, key0);
            if (!loops.TryGetValue(key, out var l))
            {
                if (volume <= 0.001f) return;
                var e = bank.Get(sound);
                if (e == null || !e.HasClips) return;
                l = new Loop { src = NewSource("Loop " + sound), entry = e };
                var s = l.src;
                s.clip = e.Pick();
                s.loop = true;
                ApplyDistance(s, e);
                Muffle(s, muffle);
                s.pitch = Random.Range(e.pitch.x, e.pitch.y);
                s.volume = 0f;
                if (s.clip.loadState == AudioDataLoadState.Loaded)
                    s.time = Random.Range(0f, s.clip.length * 0.9f);   // two ships never loop in step
                s.Play();
                loops[key] = l;
            }
            l.target = volume;
            l.touched = Time.frameCount;
            l.src.transform.position = l.entry.spatialBlend > 0.01f ? position : EarPosition;
        }

        /// <summary>A filter only on the sources that need it: the rest cost what they did.</summary>
        static void Muffle(AudioSource s, float over)
        {
            if (!s.TryGetComponent(out AudioLowPassFilter f))
            {
                if (over <= 0f) return;
                f = s.gameObject.AddComponent<AudioLowPassFilter>();
            }
            f.enabled = over > 0f;
            if (over > 0f) f.cutoffFrequency = over;
        }

        void UpdateLoops()
        {
            float step = loopFade * Time.unscaledDeltaTime;
            deadLoops.Clear();
            foreach (var kv in loops)
            {
                var l = kv.Value;
                if (l.touched != Time.frameCount) l.target = 0f;
                l.current = Mathf.MoveTowards(l.current, l.target, step);
                l.src.volume = l.current * l.entry.volume * Bus(l.entry.bus);
                if (l.current <= 0f && l.target <= 0f) deadLoops.Add(kv.Key);
            }
            foreach (var k in deadLoops)
            {
                Destroy(loops[k].src.gameObject);
                loops.Remove(k);
            }
        }

        // ---------------------------------------------------------------- game events

        ShipTeam TeamOf(ShipCannons guns)
        {
            if (!gunOwners.TryGetValue(guns, out var t))
                gunOwners[guns] = t = guns.GetComponentInParent<ShipTeam>();
            return t;
        }

        ShipState StateOf(ShipTeam t)
        {
            if (t == null) return null;
            if (!ships.TryGetValue(t, out var st))
                ships[t] = st = new ShipState { helm = t.Helm, orders = t.GetComponentInParent<ShipCrewOrders>() ?? t.GetComponentInChildren<ShipCrewOrders>() };
            return st;
        }

        void OnFired(ShipCannons guns, Cannon c)
        {
            Vector3 p = c.MuzzlePosition;
            float dist = Distance(p);
            float far = Mathf.InverseLerp(cannonNearFar.x, cannonNearFar.y, dist);
            var st = StateOf(TeamOf(guns));
            float now = Time.time;
            bool newBroadside = st == null || now - st.lastShot > 1.5f;
            if (st != null) st.lastShot = now;
            lastGunTime = now;

            // Far off, a whole broadside is one rolling roar rather than a stack of single shots
            if (st != null && far > 0.6f && newBroadside && guns.GunCount(c.side) >= 4)
            {
                Play("cannon_broadside", p, far);
                st.broadsideUntil = now + 2.5f;
            }
            bool broadsideCovers = st != null && now < st.broadsideUntil && HasClips("cannon_broadside");
            if (far < 0.97f) Play("cannon_fire_close", p, 1f - far * far);
            if (far > 0.03f && !broadsideCovers) Play("cannon_fire_distant", p, Mathf.Sqrt(far));

            if (dist > crewSoundRange || c.pivot == null) return;
            // The crew reloads during the broadside's reload; it hauls the gun out at the end of it (OnRunOut)
            if (newBroadside)
            {
                float start = guns.recoilTime + guns.restTime;
                for (int k = 0; k < 3; k++)
                    PlayLater(start + Random.Range(0f, Mathf.Max(1f, guns.reloadTime * 0.5f)), "cannon_reload", c.pivot, p, 0.8f);
            }
        }

        /// <summary>The crew hauls a gun out again: the last seconds of its reload (M5.1).</summary>
        void OnRunOut(ShipCannons guns, Cannon c)
        {
            if (c.pivot == null || Distance(c.pivot.position) > crewSoundRange) return;
            PlayLater(Random.Range(0f, 0.3f), "cannon_runout", c.pivot, c.pivot.position, 0.8f);
        }

        bool HasClips(string id)
        {
            var e = bank != null ? bank.Get(id) : null;
            return e != null && e.HasClips;
        }

        /// <summary>A spoken order (order_*), or the old wordless crew_orders while it has no takes.</summary>
        string Order(string id) => HasClips(id) ? id : "crew_orders";

        void OnHit(CannonballSystem.ShipHit h)
        {
            float v = h.exit ? 0.45f : 1f;
            bool grape = h.ammo != null && h.ammo.kind == AmmoKind.Grape;
            switch (h.part)
            {
                case HitPart.Hull:
                case HitPart.Deck:
                    Play(grape ? "hit_grape_deck" : "hit_hull", h.point, v);
                    // splinters and planking knocked out of the far side drop into the sea
                    if (h.exit && !grape && Random.value < 0.35f) PlayLater(0.5f, "splash_debris", null, h.point, 0.6f);
                    break;
                case HitPart.Mast:
                    Play(grape ? "hit_grape_deck" : "hit_hull", h.point, v * 0.85f, 0.85f);
                    break;
                case HitPart.Yard:
                    Play("hit_rigging", h.point, v);
                    break;
                case HitPart.Sail:
                    Play("hit_sail", h.point, grape ? 0.5f : v);
                    break;
            }
        }

        void OnBroadsideOrdered(ShipCannons guns, Broadside side)
        {
            var t = TeamOf(guns);
            if (t == null) return;
            if (t == player) Play("captain_fire", t.transform.position + t.transform.up * 3f);
            else if (Distance(t.transform.position) < crewSoundRange) Play("captain_fire", t.transform.position, 0.7f);
        }

        void OnGunHit(ShipDamage ship, Vector3 gun) => Play("hit_gun", gun);

        void OnImpact(Object owner, Vector3 point, bool skipped)
        {
            if (skipped) Play("splash_ball", point, 0.45f, 1.25f);
            else Play("splash_ball", point);
        }

        void OnMastFell(ShipMasts masts, Vector3 foot)
        {
            Play("mast_crack", foot);
            Play("mast_fall", foot, 1f, 1f, 0.7f);
            var st = StateOf(masts.GetComponentInParent<ShipTeam>());
            if (st != null) PlayLater(1.2f, "crew_wounded", masts.transform, foot, 0.8f);
            // Her own mast: the men cry out over the sails (near, as if on her deck). At the ear, not the ship:
            // the ear is ≥ 12 m off the hull (camera ≥ 20 m, ear 0.4 of the way in), past this sound's 10 m reach
            if (player != null && masts.GetComponentInParent<ShipTeam>() == player)
                PlayLater(0.9f, "crew_sail_torn", listener, EarPosition, 1f);
        }

        void OnMastLanded(ShipMasts masts, Vector3 foot) => Play("splash_debris", foot, 1f, 0.8f);

        /// <summary>
        /// Two ships struck (ShipCollisions): a deep crunch of timbers, louder and lower the harder the blow; then the
        /// men crying out and wreckage in the water. Its own sound (ship_collision) once it has takes; until then a
        /// cracking mast and a hull hit, pitched down.
        /// </summary>
        void OnCollided(ShipCollisions.Impact i)
        {
            float v = Mathf.Clamp(0.45f + 0.12f * i.energy, 0.45f, 1.3f);
            float pitch = Mathf.Lerp(1f, 0.75f, Mathf.InverseLerp(1f, 20f, i.energy));
            Vector3 p = i.point + Vector3.up * 2f;
            if (HasClips("ship_collision")) Play("ship_collision", p, v, pitch);
            else
            {
                Play("mast_crack", p, v, pitch * 0.85f);
                Play("hit_hull", p, v, pitch * 0.7f, 0.05f);
            }
            if (i.energy > 2f) PlayLater(0.6f, "splash_debris", null, i.point, Mathf.Min(1f, 0.3f + 0.05f * i.energy));
            if (i.toStruck.crew + i.toStriker.crew > 0) PlayLater(0.9f, "crew_wounded", null, p, 0.8f);
        }

        /// <summary>
        /// A ship struck the ground (M16.5): on rock a crunch of timbers like a ram's, on sand or mud a dull thud; the water
        /// thrown up, and the men crying out if any fell.
        /// </summary>
        void OnHitShore(ShipCollisions.ShoreImpact i)
        {
            float v = Mathf.Clamp(0.4f + 0.08f * i.speed, 0.4f, 1.2f);
            float pitch = Mathf.Lerp(0.95f, 0.7f, Mathf.InverseLerp(1f, 8f, i.speed));
            Vector3 p = i.point + Vector3.up * 2f;
            if (i.rock && HasClips("ship_collision")) Play("ship_collision", p, v, pitch);
            else if (i.rock)
            {
                Play("mast_crack", p, v, pitch * 0.85f);
                Play("hit_hull", p, v, pitch * 0.7f, 0.05f);
            }
            else if (HasClips("ship_aground")) Play("ship_aground", p, v, pitch);
            else Play("hit_hull", p, v, pitch * 0.6f);
            if (i.speed > 3f) PlayLater(0.4f, "splash_debris", null, i.point, Mathf.Min(1f, 0.3f + 0.08f * i.speed));
            if (i.damage.crew > 0) PlayLater(0.9f, "crew_wounded", null, p, 0.8f);
        }

        /// <summary>A big ship runs onto a shoal (M16.6): the keel's thud on the bottom, louder the faster she went.</summary>
        void OnShoal(ShipCollisions.ShoalEvent e)
        {
            var c = ShipCollisions.Instance;
            if (!e.on || c == null || e.speed < c.shoalThudSpeed) return;
            float v = Mathf.Clamp(0.4f + 0.1f * e.speed, 0.4f, 1.1f);
            Vector3 p = e.point + Vector3.up * 2f;
            if (HasClips("ship_aground")) Play("ship_aground", p, v, Mathf.Lerp(1f, 0.8f, Mathf.InverseLerp(2f, 8f, e.speed)));
            else Play("hit_hull", p, v, 0.55f);
        }

        /// <summary>Hulls grinding along each other while they touch (hull_scrape_loop; until it has takes, the creak, harder).</summary>
        void Grinding()
        {
            var c = ShipCollisions.Instance;
            if (c == null) return;
            string id = HasClips("hull_scrape_loop") ? "hull_scrape_loop" : "hull_creak_loop";
            // The keel dragging over a shoal (M16.6): its own grinding (hull_ground_loop), louder with her speed
            string keel = HasClips("hull_ground_loop") ? "hull_ground_loop" : id;
            foreach (var t in c.Touching)
            {
                if (t.a == null) continue;
                if (t.keel) { SetLoop(t.a, keel + "#keel", t.point, Mathf.Clamp01(0.3f + 0.15f * t.slide), keel); continue; }
                float vol = Mathf.Clamp01(0.35f + 0.25f * t.slide);
                SetLoop(t.a, id + "#touch", t.point + Vector3.up * 2f, vol, id);
            }
        }

        void OnBattleBegan(BattleManager.BattleMode mode)
        {
            if (mode == BattleManager.BattleMode.TargetPractice || mode == BattleManager.BattleMode.Voyage) return;
            Play2D("beat_to_quarters");
            if (player != null) PlayLater(1.5f, Order("order_quarters"), player.transform, player.transform.position, 0.8f);
        }

        // ---------------------------------------------------------------- per frame

        void LateUpdate()
        {
            using var perfTimer = SailingGame.Core.PerfTimer.Measure("Audio");
            PlaceEar();
            if (Time.unscaledTime >= nextScan) Scan();
            if (InCabin)   // the scene under the career's map is not heard
            {
                CabinAmbience();
                UpdateLoops();
                AudioListener.volume = master * SailingGame.Core.GameSettings.Loudness;
                return;
            }
            RunScheduled();
            Whistles();
            Ambience();
            Fires();
            Ships();
            Outcome();
            Grinding();
            UpdateLoops();
            AudioListener.volume = master * SailingGame.Core.GameSettings.Loudness;
        }

        void PlaceEar()
        {
            var cam = Camera.main;
            if (cam == null) return;
            if (cam != lastCamera)
            {
                // only one ear: ours
                foreach (var l in FindObjectsByType<AudioListener>(FindObjectsSortMode.None))
                    if (l != ear) l.enabled = false;
                lastCamera = cam;
            }
            Vector3 focus = cam.transform.position;
            var orbit = cam.GetComponent<ShipCamera>();
            if (orbit != null && orbit.target != null) focus = orbit.target.position;
            listener.SetPositionAndRotation(Vector3.Lerp(cam.transform.position, focus, listenerTowardTarget), cam.transform.rotation);
        }

        void Scan()
        {
            nextScan = Time.unscaledTime + 1f;
            fires = FindObjectsByType<ShipFire>(FindObjectsSortMode.None);
            if (battle == null) battle = FindFirstObjectByType<BattleManager>();
            if (player == null || !player.isActiveAndEnabled)
            {
                player = null;
                foreach (var t in ShipTeam.All)
                    if (t != null && t.isActiveAndEnabled && t.team == ShipTeam.PlayerTeam && t.GetComponent<PlayerShipInput>() != null)
                        player = t;
            }
            // An anchor let go (a ship that starts anchored, such as the target dummy)
            foreach (var a in FindObjectsByType<ShipAnchor>(FindObjectsSortMode.None))
                if (a.isActiveAndEnabled && anchors.Add(a)) PlayLater(Random.Range(0.5f, 1.5f), "anchor_drop", a.transform, a.transform.position);
            anchors.RemoveWhere(a => a == null || !a.isActiveAndEnabled);
        }

        void Whistles()
        {
            var balls = CannonballSystem.Instance;
            if (balls == null) return;
            if (whistled.Count > 4096) whistled.Clear();
            // balls passing the player's ship (the ear may be well up toward the camera)
            Vector3 earPos = player != null ? player.transform.position : EarPosition;
            ShipCannons own = player != null && player.Helm != null ? player.Helm.Cannons : null;
            bool round = false, grape = false, chain = false;   // one whistle of each kind per frame (a grape bag is dozens of balls)
            for (int i = 0; i < balls.Count; i++)
            {
                balls.GetBall(i, out int id, out var pos, out var vel, out var ammo, out var owner);
                if (own != null && owner == own) continue;           // our own shots fly away from us
                float v2 = vel.sqrMagnitude;
                if (v2 < 100f || whistled.Contains(id)) continue;
                Vector3 rel = pos - earPos;
                float t = -Vector3.Dot(rel, vel) / v2;               // time until closest to the ear
                if (t <= 0f || t > whistleLead) continue;
                Vector3 closest = pos + vel * t;
                float d = Vector3.Distance(closest, earPos);
                if (d > whistleRadius) continue;
                whistled.Add(id);
                var kind = ammo != null ? ammo.kind : AmmoKind.Round;
                float vol = Mathf.Lerp(1f, 0.35f, d / whistleRadius);
                if (kind == AmmoKind.Grape) { if (!grape) Play("grape_whizz", closest, vol); grape = true; }
                else if (kind == AmmoKind.Chain) { if (!chain) Play("chain_whirr", closest, vol); chain = true; }
                else { if (!round) Play("ball_whistle", closest, vol); round = true; }
            }
        }

        void Ambience()
        {
            float sea = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
            float camHeight = lastCamera != null ? lastCamera.transform.position.y - sea : 0f;
            float seaVol = Mathf.Lerp(1f, seaHighVolume, Mathf.InverseLerp(seaByHeight.x, seaByHeight.y, camHeight));
            var windSys = WindSystem.Instance;
            float mean = windSys != null ? windSys.Speed : 6f;
            // the wind as heard: with the puffs passing the ear, so it swells and eases; the sea by the mean wind (its waves)
            float wind = windSys != null ? mean * windSys.GustAt(EarPosition) : mean;
            var rain = RainEffect.Instance;
            bool snows = rain != null && rain.Snows;

            // The sea in three layers by the wind (M17.17): lapping waves, breaking whitecaps, a storm's crashing breakers
            float rough = Band(roughSea, mean), storm = Band(stormSea, mean);
            SetLoop(this, "sea_loop", EarPosition, seaVol * (1f - 0.7f * rough));
            SetLoop(this, "sea_rough_loop", EarPosition, seaVol * rough * (1f - 0.6f * storm));
            SetLoop(this, "sea_storm_loop", EarPosition, seaVol * storm);

            // The wind in three: a breeze, a gale, a shrieking storm in the rigging (a blizzard shrieks at any wind)
            float strong = Band(strongWind, wind);
            float gale = Band(stormWind, wind);
            if (rain != null && rain.mode == RainMode.Blizzard) gale = Mathf.Max(gale, 0.5f);
            float light = Mathf.Clamp01(wind / Mathf.Max(1f, strongWind.x)) * (1f - strong);
            SetLoop(this, "wind_light_loop", EarPosition, light);
            SetLoop(this, "wind_strong_loop", EarPosition, strong * (1f - 0.5f * gale));
            SetLoop(this, "wind_storm_loop", EarPosition, gale);

            // Rain as much as falls round the ear (the rain map, M17.9): its weak share patters, its heavy share pours.
            // Snow is silent
            Vector2 wet = !snows && rain != null && rain.show && rain.Power > 0f && WeatherClouds.Instance != null
                ? WeatherClouds.Instance.RainAt(EarPosition) : Vector2.zero;
            // F11's rain strength (0–200%) thickens the rain in the air and its drops: the sound with it. Above 100% the weak
            // rain pours too (2026-12-12, the user: switching it in F11 hardly changed the sound)
            float power = rain != null ? rain.Power : 0f;
            float pour = Mathf.SmoothStep(0f, 1f, wet.y * power / Mathf.Max(0.05f, fullDownpour));
            pour = Mathf.Max(pour, Mathf.Clamp01(wet.x) * 0.7f * Mathf.Clamp01(power - 1f));
            float patter = Mathf.Clamp01(wet.x) * Mathf.Min(power, 1f) * (1f - 0.6f * pour);
            SetLoop(this, "rain_light_loop", EarPosition, patter);
            SetLoop(this, "rain_heavy_loop", EarPosition, pour);
            if (Time.unscaledTime > nextRainLog && (Mathf.Abs(patter - loggedRain.x) > 0.1f || Mathf.Abs(pour - loggedRain.y) > 0.1f))
            {
                nextRainLog = Time.unscaledTime + 3f;
                loggedRain = new Vector2(patter, pour);
                Debug.Log($"[Audio] rain at the ear: map weak {wet.x:F2} heavy {wet.y:F2}, {rain?.mode} ×{power:F2} -> patter {patter:F2}, downpour {pour:F2}");
            }

            if (Time.time > nextGulls)
            {
                nextGulls = Time.time + Random.Range(gullsEvery.x, gullsEvery.y);
                // no gulls about in a gale, a downpour or the snow
                if (Time.time - lastGunTime > 20f && strong < 0.5f && pour < 0.3f && !snows) Play2D("gulls", Random.Range(0.5f, 1f));
            }

            if (player == null) return;
            Vector3 at = player.transform.position;
            float speed = player.Body != null ? player.Body.linearVelocity.magnitude : 0f;
            float run = Mathf.SmoothStep(0f, 1f, speed / Mathf.Max(0.1f, fullWaterSpeed));
            SetLoop(player, "hull_water_loop", at, run);
            // (No creaking bed under the player any more: always on, it grated (the user, 2026-12-09). The hull creaks
            // while the crew is at repairs, with their hammers and saws: Ships())
        }

        // ---------------------------------------------------------------- the captain's cabin (the career's map, M22.13)

        /// <summary>The career's weather as it is over the cabin.</summary>
        public struct CabinWeather
        {
            /// <summary>m/s: the mean, and with its puffs.</summary>
            public float wind, gust;
            /// <summary>The rain's weak and heavy share, 0..1.</summary>
            public float patter, pour;
            /// <summary>The water along her side, 0..1.</summary>
            public float way;
        }
        CabinWeather cabin;
        int cabinFrame = -9;
        bool InCabin => Time.frameCount - cabinFrame <= 1;
        /// <summary>What is lost over these, Hz: the sea and the wind behind the side, the rain on the deck overhead.</summary>
        const float BehindSide = 1100f, OnDeck = 2600f;

        /// <summary>To be told every frame while the career's map is open: its weather is heard, not that of the scene under it.</summary>
        public static void Cabin(in CabinWeather weather)
        {
            if (Instance == null) return;
            Instance.cabin = weather;
            Instance.cabinFrame = Time.frameCount;
        }

        public static void CabinThunder(bool near)
        {
            var a = Instance;
            if (a == null) return;
            if (near) a.Play("thunder_close", a.EarPosition, Random.Range(0.6f, 0.8f), 0.95f, Random.Range(0.3f, 1f), OnDeck);
            else a.Play("thunder_far", a.EarPosition, Random.Range(0.35f, 0.55f), 0.9f, Random.Range(1.5f, 3f), BehindSide);
        }

        /// <summary>The same beds as on deck (M17.17), through the planks; the hull itself is near.</summary>
        void CabinAmbience()
        {
            float rough = Band(roughSea, cabin.wind), storm = Band(stormSea, cabin.wind), strong = Band(strongWind, cabin.gust), gale = Band(stormWind, cabin.gust);
            void Outside(string id, float volume, float over) => SetLoop(this, "cabin " + id, EarPosition, volume, id, over);
            Outside("sea_loop", 0.75f * (1f - 0.7f * rough), BehindSide);
            Outside("sea_rough_loop", rough * (1f - 0.6f * storm), BehindSide);
            Outside("sea_storm_loop", storm, BehindSide);
            Outside("wind_light_loop", 0.5f * Mathf.Clamp01(cabin.gust / Mathf.Max(1f, strongWind.x)) * (1f - strong), BehindSide);
            Outside("wind_strong_loop", 0.9f * strong * (1f - 0.5f * gale), BehindSide);
            Outside("wind_storm_loop", gale, BehindSide * 1.4f);
            Outside("rain_light_loop", cabin.patter * (1f - 0.6f * cabin.pour), OnDeck);
            Outside("rain_heavy_loop", cabin.pour, OnDeck);
            Outside("hull_water_loop", 0.45f * cabin.way, OnDeck);
            // The timbers creak now and then, oftener in a sea: a steady creak grates (the user, 2026-12-09, and again 2026-12-24)
            float working = Mathf.InverseLerp(6f, 15f, cabin.wind), swell = Mathf.PerlinNoise(Time.unscaledTime * 0.17f, 3.7f);
            float quiet = Mathf.Lerp(0.74f, 0.58f, working);
            Outside("hull_creak_loop", 0.18f * working * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(quiet, quiet + 0.15f, swell)), OnDeck);

            if (Time.unscaledTime < nextCabinGulls) return;
            bool first = nextCabinGulls <= 0f;
            nextCabinGulls = Time.unscaledTime + Random.Range(gullsEvery.x, gullsEvery.y) * (first ? 0.4f : 1f);
            if (!first && strong < 0.3f && cabin.patter + cabin.pour < 0.2f) Play("gulls", EarPosition, Random.Range(0.35f, 0.7f), 1f, 0f, OnDeck);
        }
        float nextCabinGulls;

        static float Band(Vector2 band, float x) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(band.x, band.y, x));

        /// <summary>
        /// Thunder after a flash, as late as sound takes over its distance (Lightning gives both): close, a crack and a boom;
        /// far, a low roll, quieter and lower the farther. M17.17.
        /// </summary>
        void OnThunder(Lightning.Strike s)
        {
            if (InCabin) return;
            var bolts = Lightning.Instance;
            Vector2 range = bolts != null ? bolts.distance : new Vector2(1500f, 10000f);
            float far = Mathf.InverseLerp(range.x, range.y, s.distance);
            string id = s.distance < thunderCrack ? "thunder_close" : "thunder_far";
            // the true delay is too long to tie the sound to its flash (2026-12-12, the user: the thunder seemed apart from
            // the lightning): a share of it, so a near bolt cracks at once and a far one rolls in a few seconds later
            float delay = Mathf.Min(thunderMaxDelay, s.thunderDelay * thunderDelayShare);
            PlayLater(delay, id, null, s.position, Mathf.Lerp(thunderVolume.x, thunderVolume.y, far), Mathf.Lerp(1f, 0.85f, far));
            Debug.Log($"[Audio] thunder: bolt {s.distance:F0} m away, {id} in {delay:F1} s (true {s.thunderDelay:F1} s)");
        }

        void Fires()
        {
            foreach (var f in fires)
            {
                if (f == null || !f.isActiveAndEnabled) continue;
                int n = f.Count;
                fireCounts.TryGetValue(f, out int was);
                if (n > was)
                {
                    f.GetFire(n - 1, out var p, out _);
                    Play("fire_ignite", p);
                }
                else if (n < was) Play("fire_out", f.transform.position, n == 0 ? 1f : 0.6f);
                fireCounts[f] = n;
                if (n > 0)
                {
                    f.GetFire(0, out var p, out _);
                    SetLoop(f, "fire_loop", p, Mathf.Clamp01(0.45f + 0.3f * f.TotalSize));
                }
            }
        }

        void Ships()
        {
            float dt = Mathf.Max(Time.deltaTime, 1e-4f), now = Time.time;
            bool menu = UI.MainMenu.CanReturn;   // the main menu's ship sailing by herself: no crew calls (issue 132)
            foreach (var t in ShipTeam.All)
            {
                if (t == null || !t.isActiveAndEnabled) continue;
                var dmg = t.Damage;
                Vector3 at = t.transform.position;
                bool near = Distance(at) < crewSoundRange * 2f;
                var st = StateOf(t);

                if (dmg != null)
                {
                    if (dmg.Foundering) { if (foundering.Add(dmg)) Play("ship_sinking", at); }
                    else foundering.Remove(dmg);

                    // men cut down by a hit
                    if (st.crew >= 0 && dmg.Crew <= st.crew - 2) Play("crew_wounded", at, Mathf.Clamp01((st.crew - dmg.Crew) / 10f) * 0.6f + 0.4f);
                    st.crew = dmg.Crew;
                }

                // A beaten ship (sinking, struck, unmanned) makes no more working sounds: the AI may still fiddle with her
                bool beaten = dmg != null && (dmg.Defeated || t.Struck);

                // all hands to a job
                if (st.orders != null)
                {
                    if (!beaten && st.orders.Duty != st.duty && st.orders.Duty is CrewDuty.Leaks or CrewDuty.Fire && now > st.nextOrders)
                    {
                        Play(Order(st.orders.Duty == CrewDuty.Fire ? "order_firefight" : "order_repairs"), at);
                        st.nextOrders = now + 6f;
                    }
                    st.duty = st.orders.Duty;

                    // All hands to repairs: carpenters hammering and sawing below, the timbers creaking as they work
                    bool repairing = !beaten && near && st.orders.Duty == CrewDuty.Leaks;
                    SetLoop(st.orders, "repair_hammer_loop", at, repairing ? 0.9f : 0f);
                    SetLoop(st.orders, "repair_saw_loop", at, repairing ? 0.6f : 0f);
                    SetLoop(st.orders, "hull_creak_loop", at, repairing ? 0.5f : 0f);
                }

                var helm = st.helm;
                if (helm == null || beaten) continue;
                var sails = helm.Sails;
                Vector3 aloft = at + t.transform.up * 15f;
                if (sails != null)
                {
                    // sails set or taken in: while the crew is actually working the canvas (some sail unfurling or
                    // being furled), once when that work starts; the order is called when the player changes the tier
                    if (sails.Handling && !st.handling && now > st.nextSail)
                    {
                        st.nextSail = now + 3f;
                        Play("sail_set", aloft, 1f, sails.HandlingOut ? 1f : 0.9f);
                        if (sails.HandlingOut) PlayLater(2.5f, "sail_fill", t.transform, aloft);
                    }
                    st.handling = sails.Handling;
                    if (t == player && !menu && st.tier >= 0 && sails.Tier != st.tier)
                        PlayLater(0.2f, Order(sails.Tier > st.tier ? "order_make_sail" : "order_shorten_sail"), t.transform, at, 0.8f);
                    st.tier = sails.Tier;

                    // canvas shaking head to wind
                    if (sails.Deployed > 0.25f && sails.Fill < 0.4f && now > st.nextLuff)
                    {
                        Play("sail_luff", aloft, Mathf.Clamp01((0.4f - sails.Fill) / 0.3f) * sails.Deployed);
                        st.nextLuff = now + Random.Range(3f, 5f);
                    }

                    // yards swung round: only a real swing (tacking, wearing, a sharp turn), when the yards are far
                    // from where the crew is hauling them; not the few degrees they follow the wind as the ship turns
                    float left = Mathf.Abs(Mathf.DeltaAngle(sails.Brace, sails.BraceTarget));
                    if (left > braceSwingStart && !st.braceMoving && now > st.nextBrace)
                    {
                        Play("yard_brace", aloft, 0.8f);
                        st.nextBrace = now + 6f;
                    }
                    if (left > braceSwingStart) st.braceMoving = true;
                    else if (left < 2f) st.braceMoving = false;
                }

                if (t == player)
                {
                    // the wheel put over
                    if (Mathf.Abs(helm.Rudder - st.rudder) / dt > 0.3f && now > st.nextHelm)
                    {
                        Play("helm_turn", at, 0.6f);
                        st.nextHelm = now + 1.5f;
                    }
                    st.rudder = helm.Rudder;

                    // another kind of shot chosen (keys 1-3 or the HUD); a side loaded again: the gun captain calls it.
                    // Not under the main menu: its ship sails by herself, nobody commands her (issue 132); the state is
                    // still followed, so the first battle does not open with a call for guns loaded in the menu
                    var guns = helm.Cannons;
                    if (guns != null)
                    {
                        int ready = (guns.IsReady(Broadside.Port) ? 1 : 0) | (guns.IsReady(Broadside.Starboard) ? 2 : 0);
                        if (!menu && st.ready >= 0 && (ready & ~st.ready) != 0) Play("captain_ready", at + t.transform.up * 3f);
                        st.ready = ready;
                        if (!menu && st.ammo >= 0 && guns.SelectedAmmoIndex != st.ammo) Play2D("ui_click");
                        st.ammo = guns.SelectedAmmoIndex;
                    }
                }
            }
        }

        void Outcome()
        {
            int o = battle != null ? battle.Outcome : 0;
            if (o != lastOutcome && o == 1) Play2D("crew_cheer");   // a victory (not when she gets away)
            lastOutcome = o;
        }
    }
}
