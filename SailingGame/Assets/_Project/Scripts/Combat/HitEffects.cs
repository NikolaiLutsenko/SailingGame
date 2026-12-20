using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.Ocean;
using UnityEngine;
using UnityEngine.Rendering;
using Random = UnityEngine.Random;

namespace SailingGame.Combat
{
    /// <summary>
    /// What a hit looks like (one system for every ship), driven by <see cref="CannonballSystem.HitShip"/>:
    /// - wood (hull, mast, yard): a burst of splinters (little tumbling shards, most thrown on along the ball's path,
    ///   some back out of the hole) and a puff of brown dust; the hull keeps a shot hole (a projected decal) that moves with the ship;
    /// - a ball coming out of the far side throws a bigger spray of splinters outward and leaves a bigger, rougher hole;
    /// - sails: a small puff of canvas dust (holes in the canvas come with damage, Stage 3).
    /// </summary>
    public class HitEffects : MonoBehaviour
    {
        public static HitEffects Instance { get; private set; }

        [Header("Splinters")]
        public Material splinterMaterial;
        public int splintersPerHit = 70;
        [Tooltip("Splinter length range, m")]
        public Vector2 splinterLength = new Vector2(0.08f, 0.7f);
        public Vector2 splinterSpeed = new Vector2(6f, 30f);

        [Header("Dust")]
        public float dustSize = 1.1f;
        public int dustPuffs = 5;

        [Header("Shot holes")]
        public Material holeMaterial;
        [Tooltip("Size of the marked area around a hole where the ball went in / came out, m")]
        public Vector2 entryHoleSize = new Vector2(0.55f, 0.75f);
        public Vector2 exitHoleSize = new Vector2(0.9f, 1.3f);
        [Tooltip("Depth of the box the hole is projected through, m (must cover the gap between hit zone and real hull)")]
        public float holeDepth = 1.4f;
        [Tooltip("Holes kept per ship; the oldest goes first")]
        public int maxHolesPerShip = 160;

        [Header("Battered look")]
        [Tooltip("Grape and musket balls: small splintered pocks in the planking (share of the pellets that leave one)")]
        [Range(0f, 1f)] public float pockChance = 0.6f;
        public Vector2 pockSize = new Vector2(0.12f, 0.22f);
        public int maxPocksPerShip = 400;
        [Tooltip("Where shot holes crowd together the planking between them is smashed: a big torn, sooty patch")]
        public float smashedRadius = 1.4f;
        public int holesToSmash = 2;
        public Vector2 smashedSize = new Vector2(1.6f, 2.6f);
        public int maxSmashedPerShip = 40;
        [Tooltip("Below this hull health the wreck smokes from its shot holes (more and thicker the worse it is)")]
        [Range(0f, 1f)] public float smokeBelowHealth = 0.6f;

        [Header("Readable at a distance (a broadside of 40 balls)")]
        [Tooltip("Planks and chunks torn out of the side per hull hit (big, dark, heavy: seen from far away)")]
        public Vector2Int chunksPerHit = new Vector2Int(3, 6);
        public Vector2 chunkLength = new Vector2(0.4f, 1.3f);
        [Tooltip("Flash size at the hit, times the muzzle fireball's")]
        public float impactFlash = 1f;
        public int impactSparks = 10;
        [Tooltip("Hits on one ship within this time count as one volley: the small stuff thins out, the big stuff stays")]
        public float volleyWindow = 0.5f;

        ParticleSystem splinters;
        Mesh cube;
        readonly Dictionary<ShipHitZones, Queue<GameObject>> holes = new Dictionary<ShipHitZones, Queue<GameObject>>();
        readonly Dictionary<ShipHitZones, (float time, float count)> volley = new Dictionary<ShipHitZones, (float, float)>();

        /// <summary>How many hits this ship took in the last moment (decays), this one included.</summary>
        float VolleyCount(ShipHitZones ship)
        {
            if (ship == null) return 1f;
            volley.TryGetValue(ship, out var v);
            float n = v.count * Mathf.Exp(-(Time.time - v.time) / Mathf.Max(volleyWindow, 0.05f)) + 1f;
            volley[ship] = (Time.time, n);
            return n;
        }

        void OnEnable()
        {
            Instance = this;
            var tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube = tmp.GetComponent<MeshFilter>().sharedMesh;
            Destroy(tmp);
            if (splinters == null) splinters = CreateSplinters();
            CannonballSystem.HitShip += OnHit;
        }

        void OnDisable()
        {
            CannonballSystem.HitShip -= OnHit;
            if (Instance == this) Instance = null;
        }

        void OnHit(CannonballSystem.ShipHit h)
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            using var _ = PerfTimer.Measure("HitFX");
            Vector3 carrier = h.ship != null && h.ship.Body != null ? h.ship.Body.GetPointVelocity(h.point) : Vector3.zero;
            Vector3 ballDir = h.velocity.sqrMagnitude > 1e-4f ? h.velocity.normalized : -h.normal;
            float speedK = Mathf.Clamp01(h.velocity.magnitude / 150f);
            float splinterScale = h.ammo != null ? h.ammo.splinterScale : 1f;
            bool holes = h.ammo == null || h.ammo.holeScale > 0f;

            if (h.part == HitPart.Deck) return;   // the crew on deck: no wood hit
            // In a broadside the splinters of 40 hits would only blur into a haze (and fill the particle budget):
            // fewer each, the flash, chunks and dust (what reads from afar) stay
            float thin = h.part == HitPart.Sail ? 1f : 1f / Mathf.Sqrt(VolleyCount(h.ship));
            if (h.part == HitPart.Sail)
            {
                GunSmoke.Instance?.Dust(h.point, ballDir, carrier, dustSize * 0.45f, 2, 0.85f);
                return;
            }

            // Splinters: on entry most fly on inside (the real killers on a gun deck), a third bursts back out of the hole;
            // out the far side they all fly outward with the ball
            int count = Mathf.RoundToInt(splintersPerHit * splinterScale * thin * (h.exit ? 1.4f : 1f) * Mathf.Lerp(0.5f, 1f, speedK) * (h.part == HitPart.Hull ? 1f : 0.6f));
            Vector3 outward = h.normal;
            for (int i = 0; i < count; i++)
            {
                bool back = !h.exit && Random.value < 0.35f;
                Vector3 main = back ? Vector3.Reflect(ballDir, outward) : ballDir;
                Vector3 d = (main + Random.insideUnitSphere * (back ? 0.9f : 0.6f) + Vector3.up * 0.25f).normalized;
                float speed = Random.Range(splinterSpeed.x, splinterSpeed.y) * Mathf.Lerp(0.5f, 1f, speedK) * (back ? 0.6f : 1f);
                EmitSplinter(h.point + outward * 0.05f, d * speed + carrier);
            }

            // Chunks: whole bits of plank and frame knocked out, tumbling slowly and splashing in the sea
            if (holes && splinterScale >= 0.5f)
            {
                int chunks = Random.Range(chunksPerHit.x, chunksPerHit.y + 1) * (h.part == HitPart.Hull ? 1 : 0) + (h.exit ? 2 : 0);
                Vector3 throwDir = h.exit ? ballDir : outward;
                for (int i = 0; i < chunks; i++)
                {
                    Vector3 d = (throwDir + Random.insideUnitSphere * 0.7f + Vector3.up * 0.5f).normalized;
                    EmitChunk(h.point + outward * 0.1f, d * Random.Range(4f, 12f) * Mathf.Lerp(0.6f, 1f, speedK) + carrier);
                }
            }

            // The hit itself: a hot flash and sparks (iron into oak), then the dust and powder smoke of the shattered wood
            var smoke = GunSmoke.Instance;
            if (smoke != null && holes && h.part != HitPart.Sail)
                smoke.Impact(h.point, h.exit ? ballDir : outward, carrier, impactFlash * (h.part == HitPart.Hull ? 1f : 0.6f) * Mathf.Lerp(0.6f, 1f, speedK),
                             Mathf.RoundToInt(impactSparks * thin * 2f));
            float dust = dustSize * 1.5f * (h.exit ? 1.3f : 1f) * (h.part == HitPart.Hull ? 1f : 0.7f) * (holes ? 1f : 0.35f);
            smoke?.Dust(h.point + outward * 0.3f, h.exit ? ballDir : outward, carrier, dust, holes ? dustPuffs : 1, 0.35f);

            MakeDecalMaterials();
            if (h.part == HitPart.Hull && holes && holeMaterial != null && h.ship != null) AddHole(h);
            // Grape and musket balls: no hole through the side, but the planking is pocked and splintered
            if (h.part == HitPart.Hull && !holes && pockMaterial != null && h.ship != null && Random.value < pockChance)
                AddDecal(h, pocks, maxPocksPerShip, pockMaterial, Random.Range(pockSize.x, pockSize.y), 0.6f, "Shot Pock");
        }

        /// <summary>A burst of splinters (a mast snapping): count pieces flying out around dir, carried along with carrier.</summary>
        public void Splinters(Vector3 pos, Vector3 dir, Vector3 carrier, int count, float spread = 0.9f)
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            for (int i = 0; i < count; i++)
            {
                Vector3 d = (dir + Random.insideUnitSphere * spread + Vector3.up * 0.3f).normalized;
                EmitSplinter(pos + Random.insideUnitSphere * 0.3f, d * Random.Range(splinterSpeed.x, splinterSpeed.y) * 0.6f + carrier);
            }
        }

        void EmitSplinter(Vector3 pos, Vector3 vel)
        {
            float len = Mathf.Lerp(splinterLength.x, splinterLength.y, Random.value * Random.value);
            float thick = Mathf.Clamp(len * Random.Range(0.08f, 0.2f), 0.012f, 0.07f);
            var ep = new ParticleSystem.EmitParams
            {
                position = pos,
                velocity = vel,
                startSize3D = new Vector3(thick, thick * Random.Range(0.4f, 1f), len),
                rotation3D = new Vector3(Random.Range(0f, 360f), Random.Range(0f, 360f), Random.Range(0f, 360f)),
                angularVelocity3D = Random.insideUnitSphere * 900f,
                startLifetime = Random.Range(2.5f, 4f),
                // Freshly split wood is pale; painted / weathered outer planks are darker
                startColor = Color.Lerp(new Color(0.36f, 0.26f, 0.17f), new Color(0.78f, 0.64f, 0.46f), Random.value),
            };
            splinters.Emit(ep, 1);
        }

        /// <summary>A chunk of the side: a plank end or a bit of frame, painted on one face, heavy and slow to spin.</summary>
        void EmitChunk(Vector3 pos, Vector3 vel)
        {
            float len = Random.Range(chunkLength.x, chunkLength.y);
            var ep = new ParticleSystem.EmitParams
            {
                position = pos,
                velocity = vel,
                startSize3D = new Vector3(len * Random.Range(0.15f, 0.3f), len * Random.Range(0.05f, 0.1f), len),
                rotation3D = new Vector3(Random.Range(0f, 360f), Random.Range(0f, 360f), Random.Range(0f, 360f)),
                angularVelocity3D = Random.insideUnitSphere * 300f,
                startLifetime = Random.Range(4f, 6f),
                // Hull paint (black, ochre) or dark weathered oak
                startColor = Random.value < 0.5f ? new Color(0.09f, 0.08f, 0.07f)
                           : Random.value < 0.5f ? new Color(0.62f, 0.45f, 0.18f) : new Color(0.3f, 0.22f, 0.15f),
            };
            splinters.Emit(ep, 1);
        }

        /// <summary>Removes every shot hole from a ship (repaired).</summary>
        public void ClearHoles(ShipHitZones ship)
        {
            foreach (var dict in new[] { holes, pocks, smashed, crushed })
            {
                if (!dict.TryGetValue(ship, out var list)) continue;
                foreach (var go in list) if (go != null) { decalSeed.Remove(go); Destroy(go); }
                decalBatches.Remove(list);
                dict.Remove(ship);
            }
        }

        readonly Dictionary<ShipHitZones, Queue<GameObject>> pocks = new Dictionary<ShipHitZones, Queue<GameObject>>();
        readonly Dictionary<ShipHitZones, Queue<GameObject>> smashed = new Dictionary<ShipHitZones, Queue<GameObject>>();
        readonly Dictionary<ShipHitZones, Queue<GameObject>> crushed = new Dictionary<ShipHitZones, Queue<GameObject>>();
        Material pockMaterial, smashedMaterial, crushedMaterial;
        [Tooltip("Collision marks (stove-in, scraped planking) kept per ship")]
        public int maxCrushedPerShip = 16;

        /// <summary>
        /// Where a ship struck another (ShipCollisions): not a shot hole but planking stove in and split along the grain —
        /// a long patch lying along the side (<paramref name="length"/> × <paramref name="height"/>, m, level, no spin),
        /// pale fresh-split wood with a narrow dark gap, no powder soot. A scrape (sides grinding) is a long low strip.
        /// </summary>
        public void CrushMark(ShipHitZones ship, Vector3 point, Vector3 normal, float length, float height)
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            if (ship == null || holeMaterial == null) return;
            MakeDecalMaterials();
            var h = new CannonballSystem.ShipHit { ship = ship, point = point, normal = normal, velocity = -normal };
            var go = AddDecal(h, crushed, maxCrushedPerShip, crushedMaterial, 1f, 1.6f, "Crushed Planking", false);
            go.transform.localScale = new Vector3(Mathf.Max(length, 0.3f), Mathf.Max(height, 0.2f), 1.6f);
        }

        /// <summary>
        /// Draws each mark on a hull once at <paramref name="at"/> (FxWarmup, behind the ship choice window): the GPU
        /// builds their pipeline states then, not at the first hit of the battle.
        /// </summary>
        public void WarmUp(Vector3 at, Camera cam)
        {
            if (cube == null) return;
            if (holeMaterial != null) MakeDecalMaterials();
            decalSeeds[0] = 0.5f;
            warmProps ??= new MaterialPropertyBlock();
            warmProps.SetFloatArray(SeedId, decalSeeds);
            decalMatrices[0] = Matrix4x4.TRS(at, Quaternion.identity, Vector3.one * 0.3f);
            foreach (var m in new[] { holeDrawMaterial, smashedMaterial, pockMaterial, crushedMaterial })
                if (m != null)
                    Graphics.RenderMeshInstanced(new RenderParams(m) { camera = cam, shadowCastingMode = ShadowCastingMode.Off, matProps = warmProps },
                                                 cube, 0, decalMatrices, 1);
        }

        /// <summary>The shot-hole decal in two more looks: a small pock (grape), a big smashed patch (holes run together).</summary>
        void MakeDecalMaterials()
        {
            if (holeMaterial == null || pockMaterial != null) return;
            // The scene's hole material is an asset: drawn instanced from a copy, the asset itself stays as it is
            holeDrawMaterial = new Material(holeMaterial) { name = holeMaterial.name + " (instanced)", enableInstancing = true };
            pockMaterial = new Material(holeMaterial) { name = "Shot Pock", enableInstancing = true };
            pockMaterial.SetFloat("_HoleRadius", 0.1f);
            pockMaterial.SetFloat("_TornWidth", 0.14f);
            pockMaterial.SetFloat("_SpikeLength", 0.25f);
            pockMaterial.SetFloat("_SootAmount", 0.3f);
            smashedMaterial = new Material(holeMaterial) { name = "Smashed Planking", enableInstancing = true };
            smashedMaterial.SetFloat("_HoleRadius", 0.09f);
            smashedMaterial.SetFloat("_TornWidth", 0.42f);
            smashedMaterial.SetFloat("_SpikeLength", 0.9f);
            smashedMaterial.SetFloat("_SootAmount", 1f);
            // Layers, bottom to top: smashed planking, pocks, shot holes (the hole material's own queue, Transparent-60).
            // Each kind in its own queue, so where they overlap the order never changes with the view
            smashedMaterial.renderQueue = holeMaterial.renderQueue - 2;
            // A collision: split pale wood, a thin dark gap, no soot (no powder) — lies under the shot marks
            crushedMaterial = new Material(holeMaterial) { name = "Crushed Planking", enableInstancing = true };
            crushedMaterial.SetFloat("_HoleRadius", 0.05f);
            crushedMaterial.SetFloat("_TornWidth", 0.36f);
            crushedMaterial.SetFloat("_SpikeLength", 0.3f);
            crushedMaterial.SetFloat("_SootAmount", 0.05f);
            crushedMaterial.renderQueue = holeMaterial.renderQueue - 3;
            pockMaterial.renderQueue = holeMaterial.renderQueue - 1;
        }

        void AddHole(in CannonballSystem.ShipHit h)
        {
            MakeDecalMaterials();
            Vector2 range = h.exit ? exitHoleSize : entryHoleSize;
            var go = AddDecal(h, holes, maxHolesPerShip, holeDrawMaterial, Random.Range(range.x, range.y), holeDepth, "Shot Hole");
            // Holes crowding together: the planking between them gives way
            if (!holes.TryGetValue(h.ship, out var list) || smashedMaterial == null) return;
            Vector3 local = go.transform.localPosition;
            int near = 0;
            foreach (var other in list)
                if (other != go && (other.transform.localPosition - local).sqrMagnitude < smashedRadius * smashedRadius) near++;
            if (near < holesToSmash) return;
            if (smashed.TryGetValue(h.ship, out var done))
                foreach (var s in done)
                    if ((s.transform.localPosition - local).sqrMagnitude < smashedRadius * smashedRadius * 0.5f) return;
            AddDecal(h, smashed, maxSmashedPerShip, smashedMaterial, Random.Range(smashedSize.x, smashedSize.y), holeDepth * 1.2f, "Smashed Planking");
        }

        /// <summary>
        /// Wreckage spread over a ship as her hull HP falls (ShipDamage), not only where the balls struck: a smashed patch
        /// of planking with pocks round it, at a point on her side (world) facing out along normal.
        /// </summary>
        public void ScatterDamage(ShipHitZones ship, Vector3 point, Vector3 normal)
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            if (ship == null || holeMaterial == null) return;
            MakeDecalMaterials();
            var h = new CannonballSystem.ShipHit { ship = ship, point = point, normal = normal, velocity = -normal };
            AddDecal(h, smashed, maxSmashedPerShip, smashedMaterial, Random.Range(smashedSize.x, smashedSize.y), holeDepth * 1.2f, "Smashed Planking");
            Vector3 t1 = Vector3.Cross(normal, Vector3.up);
            if (t1.sqrMagnitude < 1e-4f) t1 = Vector3.Cross(normal, Vector3.forward);
            t1.Normalize();
            Vector3 t2 = Vector3.Cross(normal, t1);
            int n = Random.Range(3, 7);
            for (int i = 0; i < n; i++)
            {
                Vector2 o = Random.insideUnitCircle * 1.6f;
                h.point = point + t1 * o.x + t2 * o.y;
                AddDecal(h, pocks, maxPocksPerShip, pockMaterial, Random.Range(pockSize.x, pockSize.y) * 1.3f, 1.2f, "Shot Pock");
            }
        }

        static readonly int SeedId = Shader.PropertyToID("_Seed");
        static int decalPriority;

        // ------------------------------------------------------------------ marks drawn instanced
        // Each mark used to be a renderer of its own with its own drawing priority: one draw call and one SetPass each,
        // up to ~600 per ship, so a battered ship cost the frame more with every hit (perf.log 2026-12-09: SetPass
        // 310 → 460 within a battle). Now the marks of one kind on one ship are one instanced draw. The order of the
        // instances is the queue's (oldest first), so a newer mark still lies on top; the kinds keep their own queues.
        // The GameObjects stay as the marks' places (moved with the ship, read for smoke and smashed planking).

        const int MaxInstances = 1023;

        /// <summary>The marks of one kind on one ship. They never move on the ship: their ship-space matrices and seeds
        /// are gathered once per change (dirty), each frame only the ship's own matrix is applied.</summary>
        class DecalBatch
        {
            public Material material;
            public Transform root;
            public readonly MaterialPropertyBlock props = new MaterialPropertyBlock();
            public readonly Matrix4x4[] local = new Matrix4x4[MaxInstances];
            public readonly float[] seeds = new float[MaxInstances];
            public int count;
            public Bounds localBounds;
            public bool dirty = true;
            // #250: the marks in the world as they were drawn the last time; far off they are put on the hull again
            // every second or third frame only (Looks.FarPace), drawn every frame
            public Matrix4x4[] world;
            public int worldCount = -1;
            public Bounds worldBounds;
            public SailingGame.Core.Looks.FarPace pace;
        }

        readonly Dictionary<GameObject, float> decalSeed = new Dictionary<GameObject, float>();
        readonly Dictionary<Queue<GameObject>, DecalBatch> decalBatches = new Dictionary<Queue<GameObject>, DecalBatch>();
        readonly Matrix4x4[] decalMatrices = new Matrix4x4[MaxInstances];
        readonly float[] decalSeeds = new float[MaxInstances];
        readonly List<Queue<GameObject>> deadQueues = new List<Queue<GameObject>>();
        MaterialPropertyBlock warmProps;
        Material holeDrawMaterial;

        /// <summary>The performance sweep (Core/PerfSweep) turns the marks' drawing off for a few seconds.</summary>
        public static bool SweepHidden;

        void LateUpdate()
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            using var _ = PerfTimer.Measure("HullMarks");
            deadQueues.Clear();
            foreach (var kv in decalBatches)
            {
                var b = kv.Value;
                if (b.root == null) { deadQueues.Add(kv.Key); continue; }   // the ship is gone
                bool gathered = b.dirty;
                if (b.dirty) Gather(kv.Key, b);
                if (SweepHidden || b.count == 0 || b.material == null || !b.root.gameObject.activeInHierarchy) continue;
                if (b.pace.Due(b.root.position, b.root.GetInstanceID()) || gathered || b.worldCount != b.count)
                {
                    if (b.world == null || b.world.Length < b.count) b.world = new Matrix4x4[Mathf.Min(MaxInstances, Mathf.NextPowerOfTwo(b.count))];
                    Matrix4x4 m = b.root.localToWorldMatrix;   // the ship root is unscaled
                    for (int i = 0; i < b.count; i++) b.world[i] = m * b.local[i];
                    b.worldCount = b.count;
                    b.worldBounds = new Bounds(m.MultiplyPoint3x4(b.localBounds.center), Vector3.one * (2f * b.localBounds.extents.magnitude));
                }
                var rp = new RenderParams(b.material)
                {
                    worldBounds = b.worldBounds,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false,
                    lightProbeUsage = LightProbeUsage.Off,
                    matProps = b.props,
                };
                Graphics.RenderMeshInstanced(rp, cube, 0, b.world, b.count);
            }
            foreach (var q in deadQueues) decalBatches.Remove(q);
        }

        /// <summary>The batch's marks in ship space, in the queue's order (oldest first, the newest drawn on top).</summary>
        void Gather(Queue<GameObject> queue, DecalBatch b)
        {
            b.dirty = false;
            int n = 0;
            foreach (var go in queue)
            {
                if (go == null || n >= MaxInstances) continue;
                var t = go.transform;
                b.local[n] = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale);
                b.seeds[n] = decalSeed.TryGetValue(go, out float seed) ? seed : 0.5f;
                if (n == 0) b.localBounds = new Bounds(t.localPosition, Vector3.zero);
                else b.localBounds.Encapsulate(t.localPosition);
                n++;
            }
            b.count = n;
            b.localBounds.Expand(6f);   // the marks' own size (a smashed patch is up to 2.6 m, a scrape longer)
            b.props.SetFloatArray(SeedId, b.seeds);
        }

        /// <summary>Drawing order for marks on hulls (shot holes, smashed planking, burn marks): each new one above the rest.</summary>
        public static int NextDecalPriority()
        {
            if (++decalPriority > 1000000) decalPriority = 1;
            return decalPriority;
        }

        GameObject AddDecal(in CannonballSystem.ShipHit h, Dictionary<ShipHitZones, Queue<GameObject>> dict, int max,
                            Material material, float size, float depth, string label, bool spin = true)
        {
            var root = h.ship.transform;
            if (!dict.TryGetValue(h.ship, out var list)) dict[h.ship] = list = new Queue<GameObject>();
            GameObject go;
            if (list.Count >= max) go = list.Dequeue();
            else
            {
                go = new GameObject(label);   // only a place: drawn instanced by LateUpdate
                go.transform.SetParent(root, false);
            }
            list.Enqueue(go);
            if (!decalBatches.TryGetValue(list, out var batch)) decalBatches[list] = batch = new DecalBatch();
            batch.material = material;
            batch.root = root;
            batch.dirty = true;   // gathered in LateUpdate, after the caller placed the mark (CrushMark scales it)
            // Its own pattern (the shader must not seed it by world position: the ship moves, the pattern would boil);
            // its place in the drawing order is its place in the queue: newer marks on top
            decalSeed[go] = Random.value;
            // +Z of the box points into the side; a little spin so no two look alike
            Vector3 n = h.normal.sqrMagnitude > 1e-4f ? h.normal.normalized : -h.velocity.normalized;
            Quaternion rot = Quaternion.LookRotation(-n, Mathf.Abs(n.y) > 0.9f ? root.forward : Vector3.up) *
                             Quaternion.AngleAxis(spin ? Random.Range(0f, 360f) : 0f, Vector3.forward);
            go.transform.SetPositionAndRotation(h.point, rot);
            // The scale is in ship space; the ship root is unscaled
            go.transform.localScale = new Vector3(size, size, depth);
            return go;
        }

        // ------------------------------------------------------------------ a battered ship smokes

        readonly Dictionary<ShipHitZones, (SailingGame.Ship.ShipDamage damage, float next)> smokers =
            new Dictionary<ShipHitZones, (SailingGame.Ship.ShipDamage, float)>();
        readonly List<ShipHitZones> smokerKeys = new List<ShipHitZones>();

        void Update()
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            var smoke = GunSmoke.Instance;
            if (smoke == null || holes.Count == 0) return;
            smokerKeys.Clear();
            smokerKeys.AddRange(holes.Keys);
            foreach (var ship in smokerKeys)
            {
                if (ship == null || !ship.gameObject.activeInHierarchy || !holes.TryGetValue(ship, out var list) || list.Count == 0) continue;
                if (!smokers.TryGetValue(ship, out var st)) st = (ship.GetComponent<SailingGame.Ship.ShipDamage>(), 0f);
                if (st.damage == null) continue;
                float hurt = Mathf.InverseLerp(smokeBelowHealth, 0f, st.damage.HullHealth);
                if (hurt <= 0f || Time.time < st.next) { smokers[ship] = st; continue; }
                st.next = Time.time + Mathf.Lerp(0.9f, 0.15f, hurt) * Random.Range(0.7f, 1.3f);
                smokers[ship] = st;
                // From one of her shot holes, drifting off the side
                int pick = Random.Range(0, list.Count), k = 0;
                foreach (var go in list)
                {
                    if (k++ != pick || go == null) continue;
                    Vector3 outward = -go.transform.forward;
                    Vector3 carrier = ship.Body != null ? ship.Body.GetPointVelocity(go.transform.position) : Vector3.zero;
                    smoke.Dust(go.transform.position + outward * 0.4f, outward + Vector3.up * 0.6f, carrier,
                               dustSize * Mathf.Lerp(1f, 2.2f, hurt), 1, 0.7f);
                    break;
                }
            }
        }

        ParticleSystem CreateSplinters()
        {
            if (splinterMaterial == null) return null;
            var go = new GameObject("Splinters");
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 6000;
            main.gravityModifier = 1f;
            main.startRotation3D = true;
            main.startSize3D = true;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;
            var rot = ps.rotationOverLifetime;
            rot.enabled = true;
            rot.separateAxes = true;
            var limit = ps.limitVelocityOverLifetime;
            limit.enabled = true;
            limit.drag = 0.6f;   // light shards: the air slows them
            limit.multiplyDragByParticleSize = false;
            limit.multiplyDragByParticleVelocity = false;
            // They vanish where they meet the sea (a plane at sea level; on deck they fall out of sight)
            var collision = ps.collision;
            collision.enabled = true;
            collision.type = ParticleSystemCollisionType.Planes;
            var plane = new GameObject("Sea Plane").transform;
            plane.SetParent(go.transform, false);
            float sea = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
            plane.position = new Vector3(0f, sea, 0f);
            collision.SetPlane(0, plane);
            collision.lifetimeLoss = 1f;
            collision.bounce = 0f;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Mesh;
            renderer.mesh = cube;
            renderer.alignment = ParticleSystemRenderSpace.World;
            renderer.sharedMaterial = splinterMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.On;
            renderer.receiveShadows = true;
            // GPU-instanced mesh particles: the per-instance buffer must match the shader's DefaultParticleInstanceData
            // (transform, color, animFrame). Without AnimFrame the stride is 52 bytes vs the shader's 56: every instance
            // reads a shifted transform and shards turn into hundred-metre streaks far from the hit
            renderer.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
            {
                ParticleSystemVertexStream.Position,
                ParticleSystemVertexStream.Normal,
                ParticleSystemVertexStream.Color,
                ParticleSystemVertexStream.UV,
                ParticleSystemVertexStream.AnimFrame,
            });
            ps.Play();
            return ps;
        }
    }
}
