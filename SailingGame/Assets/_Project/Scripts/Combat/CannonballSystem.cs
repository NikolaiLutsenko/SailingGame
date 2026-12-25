using System;
using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.Ocean;
using SailingGame.Weather;
using UnityEngine;
using UnityEngine.Rendering;
using Random = UnityEngine.Random;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.Combat
{
    /// <summary>
    /// All cannonballs in flight (one system for every ship): ballistics with gravity and air drag,
    /// the ball drawn in flight (instanced) with a light trail,
    /// water: a flat hit skips (ricochet), a steep one throws up a splash column and the ball is gone.
    /// Ships (ShipHitZones): a ball goes through the hull side and out the other side if it still has the speed,
    /// through sails, through a yard if fast enough; a mast stops it. Every hit is reported by <see cref="HitShip"/>.
    /// </summary>
    public class CannonballSystem : MonoBehaviour
    {
        public static CannonballSystem Instance { get; private set; }

        [Header("Ball")]
        [Tooltip("Ball diameter, m (12-pounder ≈ 0.117)")]
        public float diameter = 0.117f;
        [Tooltip("Ball mass, kg (12-pounder ≈ 5.4)")]
        public float mass = 5.4f;
        [Tooltip("Drag coefficient of a sphere")]
        public float dragCoefficient = 0.47f;
        [Tooltip("Gravity on the balls, times real. A game convention: with it (and a slower ball) shots fly in an arc and " +
                 "come down steeply, so a wave crest doesn't catch a ball long before the aimed point")]
        public float gravityScale = 1.8f;
        [Tooltip("The ball is drawn this many times bigger than it is, so it can be seen from the game camera")]
        public float visualScale = 2.5f;
        [Tooltip("Never drawn smaller than this many pixels, so a ball can be followed from far away")]
        public float minPixels = 5f;
        public float maxLifetime = 10f;

        [Header("Water")]
        [Tooltip("Below this angle to the surface (degrees) a fast ball skips off the water")]
        public float ricochetAngle = 7f;
        public float ricochetMinSpeed = 60f;
        public int maxRicochets = 3;
        [Tooltip("Part of its speed a skipping ball keeps")]
        [Range(0.3f, 1f)] public float ricochetSpeedKept = 0.85f;
        [Tooltip("A ball that goes into the water runs on under it: water drag = air drag times this. A game convention " +
                 "(real water stops it within a metre or so): a round shot keeps enough speed to hole a hull 3–4 m on, " +
                 "so a shot just short of the waterline holes the ship below it")]
        public float underwaterDragScale = 60f;
        [Tooltip("Under water the ball is gone below this speed (m/s) or this deep under the surface (m)")]
        public float underwaterMinSpeed = 25f;
        public float underwaterMaxDepth = 6f;

        [Header("Ships")]
        [Tooltip("Speed a ball loses going through one hull side, m/s (v' = sqrt(v² − this²)); slower balls stick in the side")]
        public float hullPenetrationSpeed = 86f;
        [Tooltip("The same for a yard")]
        public float yardPenetrationSpeed = 60f;
        [Tooltip("Part of its speed a ball keeps after tearing through a sail")]
        [Range(0.5f, 1f)] public float sailSpeedKept = 0.97f;
        [Tooltip("Random turn of a ball coming out of the far side, degrees (it met beams, guns, the deck inside)")]
        public float exitDeflection = 4f;
        [Tooltip("A ball meeting a ship's side (not her stern or bow) flatter than this (cos of the angle to the side's normal; " +
                 "0.375 = 68°) glances off it (MECHANICS.md M3.9)")]
        [Range(0f, 1f)] public float hullRicochetCos = 0.375f;
        [Tooltip("Raking (M3.10): a ball flying within this many degrees of her keel into her last quarter runs along her decks")]
        public float rakeAxisDeg = 30f;
        [Tooltip("Raking: the planking of her rounded end counts as met at least this square (no glance, no doubled wood)")]
        [Range(0f, 1f)] public float rakeCosMin = 0.8f;
        [Tooltip("Part of its speed a ball keeps glancing off a ship's side")]
        [Range(0f, 1f)] public float hullRicochetSpeedKept = 0.5f;

        [Header("Look")]
        public Material ballMaterial;
        public Material trailMaterial;
        public Material splashDropletMaterial;
        public Material splashMistMaterial;
        [Tooltip("A trail puff every this many metres of flight")]
        public float trailSpacing = 3f;

        const float DefaultShotSize = 0.65f;
        const float RoundNearDistance = 50f;
        const float RoundFarDistance = 400f;
        const float RoundFarSizeRatio = 0.4f / 0.7f;
        const float AirTailSeconds = 0.055f;
        const float ChainVisualSpinScale = 0.25f;
        public float RoundVisualSize { get; set; } = 0.7f;
        public float GrapeVisualSize { get; set; } = DefaultShotSize;
        public float ChainVisualSize { get; set; } = DefaultShotSize;
        public float TrailLengthScale { get; set; } = 2.5f;
        public float TrailTransparencyPercent { get; set; } = 40f;

        public float DayAirTailTransparencyPercent { get; set; } = 90f;
        public float NightAirTailTransparencyIncrease { get; set; } = 7f;

        public float AirTailTransparencyPercent => Mathf.Clamp(
            DayAirTailTransparencyPercent + NightAirTailTransparencyIncrease * TailDarkness(), 0f, 100f);

        static float TailDarkness()
        {
            var weather = WeatherSystem.Instance;
            var time = weather != null ? weather.Selection.time : null;
            if (time == null) return 0f;
            if (time.IsMidnight) return 1f;
            // The requested 90% day / 95% evening / 97% night puts twilight five sevenths of the way to night.
            return time.IsNight || time.side == TimeOfDay.Side.Evening ? 5f / 7f : 0f;
        }

        struct Ball
        {
            public Vector3 pos, vel;
            public AmmoType ammo;       // null = the system's own round shot
            public float dragK;
            public float rangeTune;     // #117: the reach's knob when it was fired: its gravity and drag ÷ this
            public bool primary;        // the one pellet of a grapeshot bag that reports where it fell (aim rings)
            public ShipHitZones deckShip;   // the ship whose open deck it already swept
            public bool underwater;
            public Collider cutSpar;        // chain shot: the yard it just cut through (its wide sweep would meet it again)
            public Vector3 plungeAt;        // where it went into the water
            public float plungeAge;         // its age then
            public float age, trailCarry;
            public int ricochets;
            public UnityEngine.Object owner;
            public int id;                  // unique per ball (sound: a ball whistles past once)
            public int volley;              // the broadside it belongs to (0 = none; set to 0 once it no longer counts)
            public GameObject ownerShip;
            // Inside a hull (went in through one side): which, and where it will come out (zone-root local)
            public ShipHitZones insideShip;
            public Collider insideHull;
            public Vector3 exitLocal, exitNormalLocal;
            // The sail it already tore through (a ball can't hit the same canvas twice)
            public ShipHitZones sailShip;
            public int sail;
            // Water touches are reported (Impact) only when the ball is done, and not at all if it hit a ship:
            // a ball that skipped off the water and then hit a ship is a hit, not a miss
            public bool hitShip;
            public ShipHitZones glancedOff;  // the ship it already glanced off (it does not glance off her again)
            public int skips;
            public Vector3 skip0, skip1, skip2;
            // Its identity for the battle's numbers (BattleRng, M20.12): the firing ship's team (-1 = not keyed), her own
            // broadside key, gun x 1024 + pellet; and how many times it has come out of a hull
            public int rngShip, rngBroadside, rngShot, exits;
            public Vector3 origin;          // where it left the muzzle (the flight's length at a hit, M1.1)
        }

        /// <summary>A ball hit a ship.</summary>
        public struct ShipHit
        {
            public UnityEngine.Object owner;
            public ShipHitZones ship;
            public HitPart part;
            public int index;
            public Vector3 point, normal, velocity;
            /// <summary>Sails: where on the canvas (0..1).</summary>
            public Vector2 uv;
            /// <summary>Coming out of the far side of the hull (the normal points out of that side).</summary>
            public bool exit;
            /// <summary>The ball stopped here (stuck in the side, smashed against a mast).</summary>
            public bool stopped;
            /// <summary>What was fired (null = plain round shot).</summary>
            public AmmoType ammo;
            /// <summary>The broadside the ball belongs to (0 = none): see <see cref="VolleyLanded"/>.</summary>
            public int volley;
            /// <summary>The ball's own id: one ball raking along a deck reports several hits, all with the same id.</summary>
            public int ball;
            /// <summary>Hull, going in: cos of the angle between the ball's flight and the side's normal (1 = square on).</summary>
            public float cosI;
            /// <summary>Hull, going in: the ball glanced off the side (ricochet) and flew on (MECHANICS.md M3.9).</summary>
            public bool glance;
            /// <summary>Hull, going in: 0 = through her side, 1 = through her bow, -1 = through her stern (transom).</summary>
            public sbyte end;
            /// <summary>Hull, going in: the ball's speed once through the planking (0 = stuck in it), m/s.</summary>
            public float speedAfter;
            /// <summary>The ball for the battle's numbers (BattleRng, M20.12): the firing ship's team (−1 = not keyed), her
            /// own broadside key, gun x 1024 + pellet. Unlike <see cref="volley"/> and <see cref="ball"/> (counted across
            /// every ship and battle) the same in two runs of the same battle.</summary>
            public int rngShip, rngBroadside, rngShot;
            /// <summary>Where the ball left the muzzle (its flight's length = from here to <see cref="point"/>).</summary>
            public Vector3 origin;
        }

        /// <summary>How far a ball flew to this hit: muzzle to the hit, horizontal, m (the damage by distance, M1.1).</summary>
        public static float Flown(in ShipHit h) => new Vector2(h.point.x - h.origin.x, h.point.z - h.origin.z).magnitude;

        // ------------------------------------------------------------------ broadsides
        // A broadside is done when every gun ordered has fired and no ball of it is still flying (or running on under water)

        class VolleyState { public int gunsToFire, inFlight; public float opened; }
        readonly Dictionary<int, VolleyState> volleys = new Dictionary<int, VolleyState>();
        readonly List<int> volleyDone = new List<int>();
        static int lastVolleyId;

        /// <summary>The arena's seeded battle in a scene loaded anew (M20.12): broadside ids from 1 again, as in a copy just started.</summary>
        public static void ForgetVolleyIds() => lastVolleyId = 0;

        /// <summary>The last ball of a broadside is done (hit or in the sea): its id.</summary>
        public static event Action<int> VolleyLanded;

        /// <summary>
        /// A ball of a broadside touched the water (each skip and where it goes in): volley id, where, its first touch,
        /// its last (it went in: the end of its run on the surface).
        /// </summary>
        public static event Action<int, Vector3, bool, bool> TouchedWater;

        /// <summary>A new broadside of this many guns: its id, to give to <see cref="Launch"/> and <see cref="GunFired"/>.</summary>
        public int OpenVolley(int guns)
        {
            int id = ++lastVolleyId;
            volleys[id] = new VolleyState { gunsToFire = guns, opened = Time.time };
            return id;
        }

        /// <summary>One gun of the broadside has gone off (after its balls were launched).</summary>
        public void GunFired(int volley)
        {
            if (volley == 0 || !volleys.TryGetValue(volley, out var v)) return;
            v.gunsToFire--;
            CheckVolley(volley, v);
        }

        void BallGone(in Ball b)
        {
            if (b.volley == 0 || !volleys.TryGetValue(b.volley, out var v)) return;
            v.inFlight--;
            CheckVolley(b.volley, v);
        }

        /// <summary>
        /// Gone into the sea away from any ship: done for the broadside's report (it may still run on a little under
        /// water, but the report does not wait for a ball sinking slowly).
        /// </summary>
        void BallDoneForVolley(ref Ball b)
        {
            if (b.volley == 0) return;
            BallGone(b);
            b.volley = 0;
        }

        void CheckVolley(int id, VolleyState v)
        {
            if (v.gunsToFire > 0 || v.inFlight > 0) return;
            volleys.Remove(id);
            VolleyLanded?.Invoke(id);
        }

        /// <summary>Within 60 m of any ship's centre (a ball under water there can still hole her below the waterline).</summary>
        static bool NearShip(Vector3 p)
        {
            foreach (var z in ShipHitZones.All)
                if (z != null && (z.transform.position - p).sqrMagnitude < 60f * 60f) return true;
            return false;
        }

        /// <summary>A broadside never finished (a gun that never fired, a ball lost): closed after half a minute.</summary>
        void ExpireVolleys()
        {
            if (volleys.Count == 0) return;
            volleyDone.Clear();
            foreach (var kv in volleys) if (Time.time - kv.Value.opened > 30f) volleyDone.Add(kv.Key);
            foreach (int id in volleyDone) { volleys.Remove(id); VolleyLanded?.Invoke(id); }
        }

        public static event Action<ShipHit> HitShip;

        /// <summary>
        /// A ball that hit no ship touched the water: who fired it, where, and whether it skipped on (true) or went in.
        /// Sent when the ball is done (its skips first), so a ball that ends up hitting a ship sends nothing.
        /// </summary>
        public static event Action<UnityEngine.Object, Vector3, bool> Impact;

        readonly List<Ball> balls = new List<Ball>(256);
        readonly List<Matrix4x4> matrices = new List<Matrix4x4>(256);
        readonly List<Vector3> tailVertices = new List<Vector3>(1024);
        readonly List<Vector2> tailUVs = new List<Vector2>(1024);
        readonly List<int> tailTriangles = new List<int>(1536);
        readonly RaycastHit[] rayHits = new RaycastHit[16];
        Mesh sphere, airTailMesh;
        Material airTailMaterial;
        RenderParams renderParams, airTailRenderParams;
        ParticleSystem trail, splashDrops, splashMist;
        float pixelSize;

        public int Count => balls.Count;

        /// <summary>Air drag: a = k v², k = 0.5 ρ Cd A / m.</summary>
        public float DragK => 0.5f * 1.225f * dragCoefficient * (Mathf.PI * diameter * diameter * 0.25f) / Mathf.Max(mass, 0.01f);

        /// <summary>Gravity the balls fall with.</summary>
        public Vector3 BallGravity => Physics.gravity * gravityScale;
        /// <summary>Ball gravity when there is no system in the scene (the default scale).</summary>
        public static Vector3 DefaultBallGravity => Physics.gravity * 1.8f;

        /// <summary>
        /// One step of a ball's flight (the same physics for real balls and the aiming prediction): half the gravity, the
        /// drag, the other half. The arc hardly depends on the step's length, so a ball lands where it was laid at ×4 too
        /// (#332; was: the end speed over the whole step — a metre low after 1.5 s of flight at steps of 67 ms).
        /// </summary>
        public static void Step(ref Vector3 pos, ref Vector3 vel, float dragK, Vector3 gravity, float dt)
        {
            Vector3 half = gravity * (0.5f * dt);
            vel += half;
            float drag = dragK * vel.magnitude * dt;
            pos += vel * (dt / (1f + 0.5f * drag));
            vel = vel / (1f + drag) + half;
        }

        void OnEnable()
        {
            Instance = this;
            var tmp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            sphere = tmp.GetComponent<MeshFilter>().sharedMesh;
            Destroy(tmp);
            if (ballMaterial == null) ballMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = new Color(0.06f, 0.06f, 0.06f) };
            ballMaterial.enableInstancing = true;
            renderParams = new RenderParams(ballMaterial) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true };

            var airTailShader = Looks.Off ? null : Resources.Load<Shader>("ProjectileAirTail");
            if (airTailShader != null)
            {
                airTailMesh = new Mesh { name = "Projectile Air Tails", indexFormat = IndexFormat.UInt32 };
                airTailMesh.MarkDynamic();
                airTailMaterial = new Material(airTailShader);
                airTailRenderParams = new RenderParams(airTailMaterial)
                {
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false,
                    layer = gameObject.layer
                };
            }

            trail = CreateSystem("Ball Trail", 3000, -0.02f, trailMaterial, false, 0.6f);
            splashDrops = CreateSystem("Ball Splash Drops", 6000, 1f, splashDropletMaterial, true, 1f);
            splashMist = CreateSystem("Ball Splash Mist", 800, 0.12f, splashMistMaterial, false, 1f);
        }

        void OnDisable()
        {
            if (Instance == this) Instance = null;
            if (airTailMesh != null) Destroy(airTailMesh);
            if (airTailMaterial != null) Destroy(airTailMaterial);
            airTailMesh = null;
            airTailMaterial = null;
        }

        readonly List<Matrix4x4> warmMatrix = new List<Matrix4x4>(1);

        /// <summary>Draws one ball at <paramref name="at"/> (FxWarmup: the GPU builds its pipeline state before the first shot).</summary>
        public void WarmUp(Vector3 at)
        {
            if (sphere == null || Looks.Off) return;
            warmMatrix.Clear();
            warmMatrix.Add(Matrix4x4.TRS(at, Quaternion.identity, Vector3.one * 0.2f));
            Graphics.RenderMeshInstanced(renderParams, sphere, 0, warmMatrix);
        }

        /// <summary>A new ball at <paramref name="position"/> with world velocity <paramref name="velocity"/>.
        /// <paramref name="rngShip"/>, <paramref name="rngBroadside"/>, <paramref name="rngShot"/>: who fired it, for the
        /// battle's numbers (BattleRng, M20.12; the firing ship's team, her own broadside key, gun x 1024 + pellet; −1 = none).</summary>
        public void Launch(Vector3 position, Vector3 velocity, UnityEngine.Object owner = null, AmmoType ammo = null, bool primary = true, int volley = 0,
                           int rngShip = -1, int rngBroadside = 0, int rngShot = 0)
        {
            if (volley != 0 && volleys.TryGetValue(volley, out var v)) v.inFlight++;
            else volley = 0;
            balls.Add(new Ball
            {
                pos = position, vel = velocity, owner = owner, ownerShip = (owner as Component)?.gameObject, sail = -1,
                ammo = ammo, dragK = ammo != null ? ammo.DragK : DragK, rangeTune = ammo != null ? ammo.RangeTune : 1f, primary = primary, id = ++lastBallId, volley = volley,
                rngShip = rngShip, rngBroadside = rngBroadside, rngShot = rngShot, origin = position,
            });
        }

        int lastBallId;

        /// <summary>
        /// A new battle (BattleManager.Begin, #75): every ball still flying from the last one is gone, its trail and
        /// splashes with it. Broadsides still open are closed (as an expired one is), so whoever waits on them is told.
        /// </summary>
        public void ClearAll()
        {
            balls.Clear();
            volleyDone.Clear();
            foreach (var kv in volleys) volleyDone.Add(kv.Key);
            foreach (int id in volleyDone) { volleys.Remove(id); VolleyLanded?.Invoke(id); }
            volleyDone.Clear();
            if (trail != null) trail.Clear();
            if (splashDrops != null) splashDrops.Clear();
            if (splashMist != null) splashMist.Clear();
        }

        /// <summary>Ball i in flight (0..<see cref="Count"/>-1): for systems that follow the balls, such as sound.</summary>
        public void GetBall(int i, out int id, out Vector3 position, out Vector3 velocity, out AmmoType ammo, out UnityEngine.Object owner)
        {
            var b = balls[i];
            id = b.id; position = b.pos; velocity = b.vel; ammo = b.ammo; owner = b.owner;
        }

        /// <summary>Chain shot: the direction from one half to the other (spinning about the line of flight).</summary>
        static Vector3 ChainAxis(in Ball b, float spinScale = 1f)
        {
            Vector3 fwd = b.vel.sqrMagnitude > 1e-4f ? b.vel.normalized : Vector3.forward;
            Vector3 across = Vector3.Cross(fwd, Vector3.up);
            if (across.sqrMagnitude < 1e-4f) across = Vector3.right;
            float spin = b.ammo != null ? b.ammo.spinRate : 0f;
            return Quaternion.AngleAxis(b.age * spin * spinScale * 360f, fwd) * across.normalized;
        }

        /// <summary>Speed a ball loses through a ship's side: the shot's own figure times how thick her sides are.</summary>
        float HullLoss(in Ball b, ShipHitZones ship)
        {
            float loss = b.ammo != null ? b.ammo.hullPenetrationSpeed : hullPenetrationSpeed;
            return ship != null && ship.TryGetComponent<SailingGame.Ship.ShipDamage>(out var d) ? loss * Mathf.Max(d.hullToughness, 0.1f) : loss;
        }

        /// <summary>
        /// Going in (MECHANICS.md M3.9): her toughness times how thick she is there (stern and bow thinner, a side shot
        /// to pieces weaker), divided by the cos of the angle it meets her at (a slanting shot goes through more wood).
        /// </summary>
        float HullLossIn(in Ball b, ShipHitZones ship, Vector3 point, sbyte end, float cosI)
        {
            float loss = b.ammo != null ? b.ammo.hullPenetrationSpeed : hullPenetrationSpeed;
            float k = ship != null && ship.TryGetComponent<SailingGame.Ship.ShipDamage>(out var d) ? d.PenetrationFactor(point, end) : 1f;
            return loss * k / Mathf.Max(cosI, 0.5f);
        }
        float YardLoss(in Ball b) => b.ammo != null ? b.ammo.yardPenetrationSpeed : yardPenetrationSpeed;
        float SailKept(in Ball b) => b.ammo != null ? b.ammo.sailSpeedKept : sailSpeedKept;

        /// <summary>A step longer than this (s; a fast game or a slow frame) is looked at closer against land and water (#332).</summary>
        const float LongStep = 0.034f;

        /// <summary>
        /// A long step's end drawn back to where the ball first met land or the sea, to a sixteenth of the step: at 60 ms it
        /// is tens of metres, enough to fly through a ridge or to splash far beyond the place.
        /// </summary>
        static Vector3 FirstTouch(Vector3 from, Vector3 to, SailingGame.World.IslandMap islands, OceanFFT ocean, float waterTop)
        {
            const int Parts = 16;
            for (int k = 1; k < Parts; k++)
            {
                Vector3 p = Vector3.Lerp(from, to, k / (float)Parts);
                if (islands != null && islands.GroundAt(p, out float ground) && ground > 0f && p.y <= ground) return p;
                if (ocean != null && p.y <= waterTop && p.y <= ocean.GetWaterHeight(p, 2)) return p;
            }
            return to;
        }

        void Update()
        {
            if (balls.Count == 0) return;
            using var _ = PerfTimer.Measure("Cannonballs");
            float dt = Time.deltaTime;
            // Air drag: a = k v^2, k = 0.5 rho Cd A / m
            Vector3 gravity = BallGravity;
            var ocean = OceanFFT.Instance;
            float r0 = diameter * 0.5f * visualScale;
            var cam = Camera.main;
            Vector3 camPos = cam != null ? cam.transform.position : Vector3.zero;
            pixelSize = cam != null ? 2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height) : 0f;
            matrices.Clear();
            tailVertices.Clear();
            tailUVs.Clear();
            tailTriangles.Clear();
            float tailOpacity = Looks.Off ? 0f : 1f - AirTailTransparencyPercent / 100f;
            bool drawAirTails = !Looks.Off && airTailMesh != null && cam != null && tailOpacity > 0f;
            bool ships = ShipHitZones.All.Count > 0;
            if (ships) using (PerfTimer.Measure("BallSync")) SyncNearShips(dt);

            ExpireVolleys();
            var islands = SailingGame.World.IslandMap.Instance;
            var ice = SailingGame.World.IceField.Instance;
            // #250: a ball above the sea's highest crest of the moment does not ask the sea for its height (most of a flight)
            float waterTop = ocean != null ? ocean.SeaLevel + ocean.CrestTop(2) : 0f;
            for (int i = balls.Count - 1; i >= 0; i--)
            {
                var b = balls[i];
                Vector3 prev = b.pos;
                if (ships) NearFromSync(b, i, dt);
                // Under water: heavy drag, and it sinks slowly (iron is ~7.6 times as dense as water)
                if (b.underwater) Step(ref b.pos, ref b.vel, b.dragK * b.rangeTune * underwaterDragScale, gravity * 0.87f, dt);
                else Step(ref b.pos, ref b.vel, b.dragK, gravity / b.rangeTune, dt);
                float speed;
                b.age += dt;
                if (ships && !TraceShips(ref b, prev, ocean)) { BallGone(b); balls.RemoveAt(i); continue; }
                if (ships && b.insideHull == null) SweepDecks(ref b, prev);
                if (dt > LongStep && !b.underwater && b.insideHull == null) b.pos = FirstTouch(prev, b.pos, islands, ocean, waterTop);
                float splashScale = b.ammo != null ? b.ammo.splashScale : 1f;

                if (b.underwater)
                {
                    // Near a ship it may still hole her under water — but only in its first moments there
                    if (b.volley != 0 && b.age - b.plungeAge > 1.5f) BallDoneForVolley(ref b);
                    if (b.insideHull == null && (b.vel.magnitude < underwaterMinSpeed || b.pos.y < b.plungeAt.y - underwaterMaxDepth))
                    {
                        ReportWater(b, b.plungeAt);
                        BallGone(b);
                        balls.RemoveAt(i);
                        continue;
                    }
                    balls[i] = b;   // not drawn, no trail
                    continue;
                }
                // Land (the battle's islands, MECHANICS.md M19.2): the ball buries itself in the ground and is gone
                if (b.insideHull == null && islands != null && islands.GroundAt(b.pos, out float ground) && ground > 0f && b.pos.y <= ground)
                {
                    ReportWater(b, null);
                    BallGone(b);
                    balls.RemoveAt(i);
                    continue;
                }
                // An iceberg stops it too, in a burst of ice (M21.4)
                if (b.insideHull == null && ice != null && ice.On && ice.Hit(prev, b.pos, out Vector3 iceAt))
                {
                    Splash(iceAt, b.vel, 0.35f * splashScale);
                    ReportWater(b, null);
                    BallGone(b);
                    balls.RemoveAt(i);
                    continue;
                }
                // #250: the sea's height is asked only for a ball that can meet it (not for one inside a hull)
                float water = 0f;
                if (b.insideHull == null && b.pos.y <= waterTop && b.pos.y <= (water = ocean != null ? ocean.GetWaterHeight(b.pos, 2) : 0f))
                {
                    speed = b.vel.magnitude;
                    float angle = Mathf.Asin(Mathf.Clamp(-b.vel.y / Mathf.Max(speed, 0.01f), -1f, 1f)) * Mathf.Rad2Deg;
                    if (angle < ricochetAngle && speed > ricochetMinSpeed && b.ricochets < maxRicochets)
                    {
                        // Skips: loses a good part of its speed, bounces off at a shallow angle
                        b.ricochets++;
                        b.vel = new Vector3(b.vel.x * ricochetSpeedKept, -b.vel.y * 0.45f, b.vel.z * ricochetSpeedKept);
                        b.pos.y = water + 0.01f;
                        Splash(new Vector3(b.pos.x, water, b.pos.z), b.vel, 0.45f * splashScale);
                        Vector3 at = new Vector3(b.pos.x, water, b.pos.z);
                        if (b.volley != 0) TouchedWater?.Invoke(b.volley, at, b.skips == 0, false);
                        if (b.skips == 0) b.skip0 = at; else if (b.skips == 1) b.skip1 = at; else b.skip2 = at;
                        b.skips++;
                    }
                    else
                    {
                        // Into the water: it runs on under the surface (and can still hole a hull there)
                        Splash(new Vector3(b.pos.x, water, b.pos.z), b.vel, splashScale);
                        b.underwater = true;
                        b.plungeAt = new Vector3(b.pos.x, water, b.pos.z);
                        b.plungeAge = b.age;
                        if (b.volley != 0) TouchedWater?.Invoke(b.volley, b.plungeAt, b.skips == 0, true);
                        if (!NearShip(b.pos)) BallDoneForVolley(ref b);
                        balls[i] = b;
                        continue;
                    }
                }
                if (b.age > maxLifetime * Mathf.Max(b.rangeTune, 1f)) { ReportWater(b, b.underwater ? b.plungeAt : (Vector3?)null); BallGone(b); balls.RemoveAt(i); continue; }

                if (Looks.Off) { balls[i] = b; continue; }

                var am = b.ammo;
                var kind = am != null ? am.kind : AmmoKind.Round;
                float cameraDistance = cam != null ? Vector3.Distance(camPos, b.pos) : 0f;
                float size = kind switch
                {
                    AmmoKind.Grape => GrapeVisualSize,
                    AmmoKind.Chain => ChainVisualSize,
                    _ => RoundVisualSize * Mathf.SmoothStep(1f, RoundFarSizeRatio,
                        Mathf.InverseLerp(RoundNearDistance, RoundFarDistance, cameraDistance))
                };
                float baseR = am != null ? am.diameter * 0.5f * am.visualScale : r0;
                float metresPerPixel = pixelSize * cameraDistance;
                // Keep the tracer readable without enlarging the solid round shot at distance.
                float tailRadius = Mathf.Max(baseR, 0.5f * (am != null ? am.minPixels : minPixels) * metresPerPixel) * size;
                float r = kind == AmmoKind.Round ? baseR * size : tailRadius;
                float referenceRadius = Mathf.Max(r0, 0.5f * minPixels * metresPerPixel) * DefaultShotSize;
                float trailSize = tailRadius / Mathf.Max(referenceRadius, 0.001f);
                EmitTrail(ref b, prev, Mathf.Max(1f, 4f * metresPerPixel / 0.35f), trailSize);
                balls[i] = b;

                speed = b.vel.magnitude;
                Vector3 fwd = speed > 0.01f ? b.vel / speed : Vector3.forward;
                float tailLength = drawAirTails && b.insideHull == null && speed > 0.01f
                    ? speed * Mathf.Min(b.age, AirTailSeconds * TrailLengthScale * trailSize)
                    : 0f;
                if (am != null && am.chainSpan > 0f)
                {
                    // Chain shot: two half-balls on a chain, spinning about the line of flight
                    Vector3 across = ChainAxis(b, ChainVisualSpinScale);
                    float span = Mathf.Max(am.chainSpan * size, r * 3f);
                    Vector3 offset = across * (span * 0.5f);
                    Vector3 first = b.pos + offset;
                    Vector3 second = b.pos - offset;
                    matrices.Add(BallMatrix(first, r * 2f));
                    matrices.Add(BallMatrix(second, r * 2f));
                    matrices.Add(Matrix4x4.TRS(b.pos, Quaternion.LookRotation(across), new Vector3(r * 0.5f, r * 0.5f, span)));
                    if (tailLength > 0f)
                    {
                        AddAirTail(first, fwd, camPos, tailRadius, tailLength);
                        AddAirTail(second, fwd, camPos, tailRadius, tailLength);
                    }
                }
                else
                {
                    matrices.Add(BallMatrix(b.pos, r * 2f));
                    if (tailLength > 0f) AddAirTail(b.pos, fwd, camPos, tailRadius, tailLength);
                }
            }

            if (matrices.Count > 0 && !Looks.Off) Graphics.RenderMeshInstanced(renderParams, sphere, 0, matrices);   // the arena draws nothing (M20.8)
            if (tailVertices.Count > 0) DrawAirTails(cam, tailOpacity);
            PerfTimer.SetValue("balls", balls.Count);
        }

        // ------------------------------------------------------------------ the ships near a ball (#250)

        struct ShipNow { public ShipHitZones zones; public GameObject ship; public Vector3 pos; public float reach; }
        readonly List<ShipNow> shipsNow = new List<ShipNow>(32);
        readonly List<ShipHitZones> near = new List<ShipHitZones>(32);

        /// <summary>-arenaVerify: the ships left out of a ball's move are asked too; any that it would have met is an error.</summary>
        public static bool VerifyNear;
        public static int FarChecks, FarMet;

        // #250: the ships in reach of each ball are found once a frame (here), not again in the ball's own move: for
        // ball i they are shipsNow[nearOf[k]], k from nearEnd[i - 1] to nearEnd[i]; and a ship's zones are moved once
        readonly List<int> nearOf = new List<int>(512), nearEnd = new List<int>(256);
        readonly List<bool> shipSynced = new List<bool>(32);

        /// <summary>A ball drawn at <paramref name="p"/>, <paramref name="size"/> across: Matrix4x4.TRS with no turn, written out (#250).</summary>
        static Matrix4x4 BallMatrix(Vector3 p, float size)
        {
            var m = new Matrix4x4();
            m.m00 = size; m.m11 = size; m.m22 = size; m.m33 = 1f;
            m.m03 = p.x; m.m13 = p.y; m.m23 = p.z;
            return m;
        }

        /// <summary>Where every ship is now; the zones of those a ball may meet this frame are moved there.</summary>
        void SyncNearShips(float dt)
        {
            shipsNow.Clear();
            shipSynced.Clear();
            foreach (var z in ShipHitZones.All)
                if (z != null) { shipsNow.Add(new ShipNow { zones = z, ship = z.gameObject, pos = z.transform.position, reach = z.Reach }); shipSynced.Add(false); }
            nearOf.Clear();
            nearEnd.Clear();
            bool moved = false;
            float fall = BallGravity.magnitude * dt * dt;   // as in FindNear, reckoned once for all the balls
            int count = balls.Count, shipCount = shipsNow.Count;
            for (int i = 0; i < count; i++)
            {
                var b = balls[i];
                float move = b.vel.magnitude * dt + fall + 1f;
                for (int k = 0; k < shipCount; k++)
                {
                    var s = shipsNow[k];
                    float r = s.reach + move;
                    if ((s.pos - b.pos).sqrMagnitude > r * r || ReferenceEquals(s.ship, b.ownerShip)) continue;
                    nearOf.Add(k);
                    // SyncOnce does its work once a frame: a ship already moved this frame is not asked again
                    if (shipSynced[k] || s.zones == null || !s.zones.isActiveAndEnabled) continue;
                    shipSynced[k] = true;
                    moved |= s.zones.SyncOnce();
                }
                nearEnd.Add(nearOf.Count);
            }
            if (moved) Physics.SyncTransforms();
        }

        /// <summary>
        /// #250: <see cref="FindNear"/> for ball i from what <see cref="SyncNearShips"/> found this frame (the ball and
        /// the ships' places are the same as then; a ball removed since was after i). Whether a ship still stands is
        /// asked now, as FindNear does: a hit earlier in this frame may have taken her away.
        /// </summary>
        void NearFromSync(in Ball b, int i, float dt)
        {
            if (i >= nearEnd.Count) { FindNear(b, dt); return; }
            near.Clear();
            for (int k = i > 0 ? nearEnd[i - 1] : 0, end = nearEnd[i]; k < end; k++)
            {
                var z = shipsNow[nearOf[k]].zones;
                if (z != null && z.isActiveAndEnabled) near.Add(z);
            }
        }

        /// <summary>The ships this ball may meet in this frame's move (never the one that fired it), into <see cref="near"/>.</summary>
        void FindNear(in Ball b, float dt)
        {
            near.Clear();
            float move = b.vel.magnitude * dt + BallGravity.magnitude * dt * dt + 1f;   // at most; a ball only loses speed in a hit
            for (int i = 0; i < shipsNow.Count; i++)
            {
                var s = shipsNow[i];
                float r = s.reach + move;
                if ((s.pos - b.pos).sqrMagnitude > r * r || ReferenceEquals(s.ship, b.ownerShip)) continue;
                if (s.zones != null && s.zones.isActiveAndEnabled) near.Add(s.zones);
            }
        }

        void CheckFar(in Ball b, Vector3 from, Vector3 to)
        {
            foreach (var z in ShipHitZones.All)
            {
                if (z.gameObject == b.ownerShip || near.Contains(z)) continue;
                FarChecks++;
                if (!z.CrossesDeck(from, to, out _) && (z.Sails == null || !z.Sails.RaycastSails(from, to, -1, out _, out _, out _, out _))) continue;
                if (++FarMet <= 20) Debug.LogError($"[Balls] a ball at {from} met {z.name}, left out as too far ({Vector3.Distance(from, z.transform.position):F0} m, reach {z.Reach:F0} m)");
            }
        }

        void AddAirTail(Vector3 head, Vector3 forward, Vector3 cameraPosition, float radius, float length)
        {
            Vector3 across = Vector3.Cross(forward, cameraPosition - head).normalized * (0.85f * radius);
            Vector3 tip = head - forward * length;
            Vector3 tipAcross = across * 0.15f;
            int first = tailVertices.Count;
            tailVertices.Add(head - across);
            tailVertices.Add(head + across);
            tailVertices.Add(tip - tipAcross);
            tailVertices.Add(tip + tipAcross);
            tailUVs.Add(new Vector2(0f, 0f));
            tailUVs.Add(new Vector2(1f, 0f));
            tailUVs.Add(new Vector2(0f, 1f));
            tailUVs.Add(new Vector2(1f, 1f));
            tailTriangles.Add(first);
            tailTriangles.Add(first + 1);
            tailTriangles.Add(first + 2);
            tailTriangles.Add(first + 2);
            tailTriangles.Add(first + 1);
            tailTriangles.Add(first + 3);
        }

        void DrawAirTails(Camera cam, float opacity)
        {
            airTailMesh.Clear();
            airTailMesh.SetVertices(tailVertices);
            airTailMesh.SetUVs(0, tailUVs);
            airTailMesh.SetTriangles(tailTriangles, 0);
            airTailMaterial.SetFloat("_Opacity", opacity);
            airTailRenderParams.camera = cam;
            airTailRenderParams.worldBounds = airTailMesh.bounds;
            Graphics.RenderMesh(airTailRenderParams, airTailMesh, 0, Matrix4x4.identity);
        }

        void ReportWater(in Ball b, Vector3? plunge)
        {
            if (b.hitShip || Impact == null || !b.primary) return;
            if (b.skips > 0) Impact(b.owner, b.skip0, true);
            if (b.skips > 1) Impact(b.owner, b.skip1, true);
            if (b.skips > 2) Impact(b.owner, b.skip2, true);
            if (plunge.HasValue) Impact(b.owner, plunge.Value, false);
        }

        /// <summary>
        /// The random turn of a ball coming out of a hull's far side (up to exitDeflection about a random axis). With the
        /// arena's roll seed it is keyed by the ball itself (its ship, broadside, gun and pellet, and which exit this is:
        /// M20.12), not drawn from the shared stream.
        /// </summary>
        Quaternion ExitTurn(ref Ball b)
        {
            int n = b.exits++;
            if (!BattleRng.On || b.rngShip < 0)
                return Quaternion.AngleAxis(Random.Range(-exitDeflection, exitDeflection), Random.onUnitSphere);
            float angle = Mathf.Lerp(-exitDeflection, exitDeflection, BattleRng.At(b.rngShip, BattleRng.Src.Ball, b.rngBroadside, b.rngShot, n * 3));
            float z = 2f * BattleRng.At(b.rngShip, BattleRng.Src.Ball, b.rngBroadside, b.rngShot, n * 3 + 1) - 1f;
            float a = 2f * Mathf.PI * BattleRng.At(b.rngShip, BattleRng.Src.Ball, b.rngBroadside, b.rngShot, n * 3 + 2);
            float r = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z));
            return Quaternion.AngleAxis(angle, new Vector3(r * Mathf.Cos(a), r * Mathf.Sin(a), z));
        }

        static Vector3 Penetrate(Vector3 vel, float loss)
        {
            float s = vel.magnitude;
            if (s <= loss) return Vector3.zero;
            return vel * (Mathf.Sqrt(s * s - loss * loss) / s);
        }

        void Raise(ref Ball b, ShipHitZones ship, HitPart part, int index, Vector3 point, Vector3 normal, Vector3 vel, bool exit, bool stopped, Vector2 uv = default)
            => Raise(ref b, new ShipHit
            {
                ship = ship, part = part, index = index, point = point, normal = normal,
                velocity = vel, uv = uv, exit = exit, stopped = stopped, cosI = 1f,
            });

        void Raise(ref Ball b, ShipHit hit)
        {
            b.hitShip = true;
            using var _ = PerfTimer.Measure("BallHitEvents");   // (inside "Cannonballs": damage, effects, sound, records)
            hit.owner = b.owner; hit.ammo = b.ammo; hit.volley = b.volley; hit.ball = b.id;
            hit.rngShip = b.rngShip; hit.rngBroadside = b.rngBroadside; hit.rngShot = b.rngShot; hit.origin = b.origin;
            HitShip?.Invoke(hit);
        }

        /// <summary>A ball flying low across a ship's open deck (above the rail) sweeps the crew there: reported once per ship.</summary>
        void SweepDecks(ref Ball b, Vector3 from)
        {
            foreach (var z in near)
            {
                if (z == b.deckShip) continue;
                if (!z.CrossesDeck(from, b.pos, out Vector3 point)) continue;
                b.deckShip = z;
                bool hitBefore = b.hitShip;
                Raise(ref b, z, HitPart.Deck, 0, point, Vector3.up, b.vel, false, false);
                b.hitShip = hitBefore;   // a miss that only crossed the deck still shows where it fell
            }
        }

        /// <summary>
        /// Follows the ball's move from <paramref name="from"/> to b.pos through every ship part on the way.
        /// Returns false when the ball has stopped (it is then removed).
        /// </summary>
        bool TraceShips(ref Ball b, Vector3 from, OceanFFT ocean)
        {
            if (VerifyNear) CheckFar(b, from, b.pos);
            if (near.Count == 0 && b.insideHull == null) return true;   // open sea
            Vector3 a = from, end = b.pos;
            for (int guard = 0; guard < 8; guard++)
            {
                Vector3 seg = end - a;
                float len = seg.magnitude;
                if (len < 1e-5f) break;
                Vector3 dir = seg / len;

                // The nearest thing on the way: 0 = a collider (hull, mast, yard), 1 = a sail, 2 = out of the hull
                int kind = -1;
                float best = len;
                RaycastHit hit = default;
                ShipHitZones ship = null;
                HitPart part = HitPart.Hull;
                int index = 0;
                Vector3 sailPoint = default, sailNormal = default;
                Vector2 sailUV = default;

                Vector3 shift = Vector3.zero;   // hit point minus the ball's centre (chain shot: a half or the chain hit, off the centre)
                int n;
                using (PerfTimer.Measure("BallRays")) n = Physics.RaycastNonAlloc(a, dir, rayHits, len, ~0, QueryTriggerInteraction.Ignore);
                for (int k = 0; k < n; k++)
                {
                    var h = rayHits[k];
                    if (h.collider == b.insideHull || h.collider == b.cutSpar || h.distance >= best) continue;
                    if (!ShipHitZones.Lookup(h.collider, out var z, out var p, out int idx) || !z.SyncedNow || z.gameObject == b.ownerShip) continue;
                    kind = 0; best = h.distance; hit = h; ship = z; part = p; index = idx;
                }
                // Chain shot: the whole spinning span meets masts and yards (the hull still by its centre: it sticks there)
                float halfSpan = b.ammo != null ? b.ammo.chainSpan * 0.5f : 0f;
                if (halfSpan > 0f && b.insideHull == null)
                {
                    n = Physics.SphereCastNonAlloc(a, halfSpan, dir, rayHits, len, ~0, QueryTriggerInteraction.Ignore);
                    for (int k = 0; k < n; k++)
                    {
                        var h = rayHits[k];
                        if (h.collider == b.cutSpar || h.distance >= best) continue;
                        if (!ShipHitZones.Lookup(h.collider, out var z, out var p, out int idx) || !z.SyncedNow || z.gameObject == b.ownerShip) continue;
                        if (p != HitPart.Mast && p != HitPart.Yard && p != HitPart.Bowsprit) continue;
                        Vector3 centre = a + dir * h.distance;
                        // Started overlapping: no contact point given; take the nearest point of the spar
                        if (h.distance <= 0f && h.point == Vector3.zero) { h.point = h.collider.ClosestPoint(centre); h.normal = (centre - h.point).normalized; }
                        kind = 0; best = h.distance; hit = h; ship = z; part = p; index = idx; shift = h.point - centre;
                    }
                }
                Vector3 across = halfSpan > 0f ? ChainAxis(b) * halfSpan : Vector3.zero;
                using (PerfTimer.Measure("BallSails"))
                foreach (var z in near)
                {
                    if (z.Sails == null) continue;
                    // A chain shot tears the canvas with both halves and the chain between them
                    for (int r = 0; r < (halfSpan > 0f ? 3 : 1); r++)
                    {
                        Vector3 off = r == 0 ? Vector3.zero : r == 1 ? across : -across;
                        if (!z.Sails.RaycastSails(a + off, a + off + dir * best, z == b.sailShip ? b.sail : -1, out int si, out var sp, out var sn, out var suv)) continue;
                        float d = Vector3.Dot(sp - off - a, dir);
                        if (d >= best) continue;
                        kind = 1; best = d; ship = z; part = HitPart.Sail; index = si; sailPoint = sp; sailNormal = sn; sailUV = suv; shift = off;
                    }
                }
                if (b.insideHull != null)
                {
                    Vector3 exitW = b.insideShip.ZoneRoot.TransformPoint(b.exitLocal);
                    float d = Vector3.Dot(exitW - a, dir);
                    if (d < best) { kind = 2; best = Mathf.Max(d, 0f); shift = Vector3.zero; }
                }
                if (kind < 0) break;

                float before = b.vel.magnitude;
                Vector3 point = a + dir * best;
                switch (kind)
                {
                    case 0 when part == HitPart.Hull:
                    {
                        point = hit.point;
                        // Where it would come out: look back from beyond the hull toward the entry
                        bool through = hit.collider.Raycast(new Ray(point + dir * 40f, -dir), out var back, 40f) &&
                                       back.distance < 40f - 0.05f;
                        Vector3 vin = b.vel;
                        // How it meets her (MECHANICS.md M3.9): the angle to the side, and whether it is her side or an end
                        float cosI = Mathf.Abs(Vector3.Dot(-vin.normalized, hit.normal));
                        Vector3 nLocal = ship.ZoneRoot.InverseTransformDirection(hit.normal);
                        float bowSign = ship.Hull != null ? ship.Hull.bowSign : 1f;
                        sbyte endHit = Mathf.Abs(nLocal.z) > 0.7f ? (sbyte)(nLocal.z * bowSign > 0f ? 1 : -1) : (sbyte)0;
                        // 2026-12-11 (M3.10, v30): flying along her keel (within rakeAxisDeg) into her last quarter it runs
                        // along her decks, whichever way the planking it meets faces. It counted only a surface facing
                        // fore and aft: her ends are rounded, and most balls from right astern met her quarters, glanced off
                        // or went in as a side hit — a volley from astern did less than one into her side (arena run main)
                        if (endHit == 0 && ship.Hull != null)
                        {
                            var ht = ship.Hull.transform;
                            Vector3 dLocal = ht.InverseTransformDirection(vin.normalized);
                            float along = (ht.InverseTransformPoint(point).z - 0.5f * (ship.Hull.zMin + ship.Hull.zMax)) * bowSign;
                            if (Mathf.Abs(dLocal.z) > Mathf.Cos(rakeAxisDeg * Mathf.Deg2Rad) && Mathf.Abs(along) > 0.25f * ship.Hull.Length)
                            {
                                sbyte fromEnd = (sbyte)(dLocal.z * bowSign > 0f ? -1 : 1);   // flying forward: in at the stern
                                if (fromEnd == (along > 0f ? 1 : -1)) { endHit = fromEnd; cosI = Mathf.Max(cosI, rakeCosMin); }
                            }
                        }
                        // Too flat against her side: it glances off and flies on, slower
                        if (endHit == 0 && cosI < hullRicochetCos && !b.underwater && b.glancedOff != ship)
                        {
                            b.glancedOff = ship;
                            b.vel = Vector3.Reflect(vin, hit.normal) * hullRicochetSpeedKept;
                            Raise(ref b, new ShipHit
                            {
                                ship = ship, part = part, index = index, point = point, normal = hit.normal, velocity = vin,
                                cosI = cosI, glance = true, end = 0, speedAfter = b.vel.magnitude,
                            });
                            point += hit.normal * 0.1f;
                            break;
                        }
                        b.vel = Penetrate(b.vel, HullLossIn(b, ship, point, endHit, cosI));
                        bool stuck = b.vel == Vector3.zero || !through;
                        Raise(ref b, new ShipHit
                        {
                            ship = ship, part = part, index = index, point = point, normal = hit.normal, velocity = vin,
                            stopped = stuck, cosI = cosI, end = endHit, speedAfter = stuck ? 0f : b.vel.magnitude,
                        });
                        if (stuck) return false;
                        b.insideShip = ship;
                        b.insideHull = hit.collider;
                        b.exitLocal = ship.ZoneRoot.InverseTransformPoint(back.point);
                        b.exitNormalLocal = ship.ZoneRoot.InverseTransformDirection(back.normal);
                        break;
                    }
                    case 0 when part == HitPart.Mast || part == HitPart.Bowsprit:
                        point = hit.point;
                        Raise(ref b, ship, part, index, point, hit.normal, b.vel, false, true);
                        return false;
                    case 0:
                    {
                        point = hit.point;
                        Vector3 vin = b.vel;
                        b.vel = Penetrate(b.vel, YardLoss(b));
                        Raise(ref b, ship, part, index, point, hit.normal, vin, false, b.vel == Vector3.zero);
                        if (b.vel == Vector3.zero) return false;
                        b.cutSpar = hit.collider;
                        break;
                    }
                    case 1:
                        point = sailPoint;
                        Raise(ref b, ship, HitPart.Sail, index, point, sailNormal, b.vel, false, false, sailUV);
                        b.vel *= SailKept(b);
                        b.sailShip = ship;
                        b.sail = index;
                        break;
                    default:
                    {
                        // Out through the far side, unless it lost its speed inside or that side is under water
                        var s = b.insideShip;
                        Vector3 normal = s.ZoneRoot.TransformDirection(b.exitNormalLocal);
                        float water = ocean != null ? ocean.GetWaterHeight(point, 2) : 0f;
                        b.insideShip = null;
                        b.insideHull = null;
                        Vector3 vin = b.vel;
                        b.vel = point.y < water ? Vector3.zero : Penetrate(b.vel, HullLoss(b, s));
                        if (b.vel == Vector3.zero) return false;   // stays inside the ship
                        b.vel = ExitTurn(ref b) * b.vel;
                        Raise(ref b, s, HitPart.Hull, 0, point, normal, vin, true, false);
                        break;
                    }
                }
                // The rest of this frame's move, at the new speed and heading (from the ball's centre)
                point -= shift;
                float rest = (len - best) * (b.vel.magnitude / Mathf.Max(before, 1e-3f));
                a = point + b.vel.normalized * 0.02f;
                end = a + b.vel.normalized * rest;
                b.pos = end;
            }
            return true;
        }

        void EmitTrail(ref Ball b, Vector3 prev, float grow, float size)
        {
            float scale = b.ammo != null ? b.ammo.trailScale : 1f;
            if (trail == null || trailSpacing <= 0f || scale <= 0f) return;
            float spacing = trailSpacing / scale;
            Vector3 seg = b.pos - prev;
            float segLen = seg.magnitude;
            float d = spacing - b.trailCarry;
            var ep = new ParticleSystem.EmitParams();
            while (d <= segLen)
            {
                ep.position = prev + seg * (d / Mathf.Max(segLen, 1e-4f));
                ep.velocity = Random.insideUnitSphere * 0.3f;
                ep.startSize = Random.Range(0.25f, 0.45f) * grow * size;
                ep.startLifetime = Random.Range(0.6f, 1.1f) * TrailLengthScale * size;
                ep.startColor = new Color(0.85f, 0.85f, 0.85f, 1f - TrailTransparencyPercent / 100f);
                trail.Emit(ep, 1);
                d += spacing;
            }
            b.trailCarry = segLen - (d - spacing);
        }

        /// <summary>Water thrown up by a ball. power 1 = a ball plunging in, less for a skip.</summary>
        public void Splash(Vector3 at, Vector3 ballVel, float power)
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            using var _ = PerfTimer.Measure("BallSplash");
            float detail = Looks.SplashDetail(at);
            Vector3 flat = new Vector3(ballVel.x, 0f, ballVel.z);
            Vector3 fwd = flat.sqrMagnitude > 1e-4f ? flat.normalized : Vector3.forward;
            var ep = new ParticleSystem.EmitParams();
            if (splashDrops != null)
            {
                int n = Mathf.RoundToInt(140 * power * detail);
                for (int i = 0; i < n; i++)
                {
                    // A column: mostly up, leaning a little the way the ball went; a few drops thrown wide
                    Vector2 c = Random.insideUnitCircle;
                    bool wide = Random.value < 0.25f;
                    float up = (wide ? Random.Range(3f, 7f) : Random.Range(7f, 15f)) * Mathf.Sqrt(power);
                    Vector3 side = new Vector3(c.x, 0f, c.y) * (wide ? 4f : 1.6f);
                    ep.position = at + new Vector3(c.x, 0f, c.y) * 0.4f;
                    ep.velocity = Vector3.up * up + side + fwd * Random.Range(0f, 2.5f) * power;
                    ep.startSize = Random.value < 0.8f ? Random.Range(0.1f, 0.22f) : Random.Range(0.25f, 0.5f);
                    ep.startLifetime = Random.Range(1.2f, 2.6f);
                    ep.startColor = Color.white;
                    splashDrops.Emit(ep, 1);
                }
            }
            if (splashMist != null)
            {
                int n = Mathf.RoundToInt(24 * power * detail);
                for (int i = 0; i < n; i++)
                {
                    Vector2 c = Random.insideUnitCircle;
                    ep.position = at + new Vector3(c.x, Random.Range(0f, 5f) * power, c.y) * 0.8f;
                    ep.velocity = Vector3.up * Random.Range(3f, 9f) * power + new Vector3(c.x, 0f, c.y) * 1.5f;
                    ep.startSize = Random.Range(2.5f, 5f) * Mathf.Lerp(0.6f, 1f, power);
                    ep.startLifetime = Random.Range(1.5f, 3f);
                    ep.startColor = new Color(1f, 1f, 1f, 0.5f);
                    splashMist.Emit(ep, 1);
                }
            }
        }

        ParticleSystem CreateSystem(string systemName, int maxParticles, float gravity, Material material, bool stretched, float alpha)
        {
            if (material == null) return null;
            var go = new GameObject(systemName);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = maxParticles;
            main.gravityModifier = gravity;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;

            var sizeOverLife = ps.sizeOverLifetime;
            sizeOverLife.enabled = true;
            sizeOverLife.size = stretched
                ? new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0.5f))
                : new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.6f, 1f, 2.4f));
            var colorOverLife = ps.colorOverLifetime;
            colorOverLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(alpha, 0.06f), new GradientAlphaKey(alpha * 0.6f, 0.5f), new GradientAlphaKey(0f, 1f) });
            colorOverLife.color = grad;
            var limit = ps.limitVelocityOverLifetime;
            limit.enabled = true;
            limit.drag = stretched ? 0.2f : 0.8f;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            if (stretched)
            {
                renderer.velocityScale = 0.06f;
                renderer.lengthScale = 1.5f;
                renderer.sortMode = ParticleSystemSortMode.None;
            }
            else renderer.sortMode = ParticleSystemSortMode.Distance;
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            if (SprayInstanced) InstanceSpray(renderer, material, stretched);
            else BillboardSpray(renderer, stretched);
            ps.Play();
            return ps;
        }

        static void BillboardSpray(ParticleSystemRenderer renderer, bool stretched)
        {
            renderer.enableGPUInstancing = false;
            renderer.renderMode = stretched ? ParticleSystemRenderMode.Stretch : ParticleSystemRenderMode.Billboard;
            renderer.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
            {
                ParticleSystemVertexStream.Position,
                ParticleSystemVertexStream.Color,
                ParticleSystemVertexStream.UV,
                ParticleSystemVertexStream.StableRandomX,
            });
        }

        /// <summary>The trail, the splash drops and the splash mist (the perf run's close-ups of them, PerfSweep.SprayShots).</summary>
        public ParticleSystem[] SpraySystems => new[] { trail, splashDrops, splashMist };

        /// <summary>The same live particles drawn the other way (the perf run's pairs of shots; the game itself: -ballBillboards).</summary>
        public void DrawSprayInstanced(bool instanced)
        {
            var all = SpraySystems;
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == null) continue;
                var renderer = all[i].GetComponent<ParticleSystemRenderer>();
                if (instanced) InstanceSpray(renderer, renderer.sharedMaterial, i == 1);
                else BillboardSpray(renderer, i == 1);
            }
        }

        public static bool SprayIsInstanced => SprayInstanced;

        /// <summary>#250: ball trails and splashes as GPU-instanced quads (-ballBillboards: as billboards, as before, to compare).
        /// A particle is then 68 bytes of instance data instead of four vertices, so the frame's particle vertices stay under
        /// the size past which the driver makes a new video-memory resource every frame (MECHANICS.md M15.9).</summary>
        static readonly bool SprayInstanced = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-ballBillboards") < 0;
        static readonly int StretchId = Shader.PropertyToID("_Stretch");
        static Mesh sprayQuad;

        /// <summary>A particle renderer with a SailingGame/Spray material, set up as Billboard or Stretch → the same picture
        /// by GPU instancing. Stretch is done in the shader from the renderer's velocityScale and lengthScale.</summary>
        public static void InstanceSpray(ParticleSystemRenderer renderer, Material material, bool stretched)
        {
            if (sprayQuad == null)
            {
                sprayQuad = new Mesh { name = "Spray Quad" };
                sprayQuad.SetVertices(new List<Vector3> { new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f) });
                sprayQuad.SetUVs(0, new List<Vector2> { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) });
                sprayQuad.SetTriangles(new[] { 0, 2, 1, 2, 3, 1 }, 0);
                sprayQuad.RecalculateBounds();
            }
            material.enableInstancing = true;
            if (stretched)
            {
                var properties = new MaterialPropertyBlock();
                properties.SetVector(StretchId, new Vector4(renderer.velocityScale, renderer.lengthScale, 0f, 0f));
                renderer.SetPropertyBlock(properties);
            }
            renderer.renderMode = ParticleSystemRenderMode.Mesh;
            renderer.mesh = sprayQuad;
            renderer.alignment = ParticleSystemRenderSpace.View;
            renderer.enableGPUInstancing = true;
            // the instance: transform, then these in order (Spray.shader, SprayInstanceData)
            renderer.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
            {
                ParticleSystemVertexStream.Position,
                ParticleSystemVertexStream.Color,
                ParticleSystemVertexStream.UV,
                ParticleSystemVertexStream.StableRandomX,
                ParticleSystemVertexStream.Velocity,
            });
        }
    }
}
