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

            if (h.part == HitPart.Hull && holes && holeMaterial != null && h.ship != null) AddHole(h);
        }

        /// <summary>A burst of splinters (a mast snapping): count pieces flying out around dir, carried along with carrier.</summary>
        public void Splinters(Vector3 pos, Vector3 dir, Vector3 carrier, int count, float spread = 0.9f)
        {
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
            if (!holes.TryGetValue(ship, out var list)) return;
            foreach (var go in list) if (go != null) Destroy(go);
            holes.Remove(ship);
        }

        void AddHole(in CannonballSystem.ShipHit h)
        {
            var root = h.ship.transform;
            if (!holes.TryGetValue(h.ship, out var list)) holes[h.ship] = list = new Queue<GameObject>();
            GameObject go;
            if (list.Count >= maxHolesPerShip) go = list.Dequeue();
            else
            {
                go = new GameObject("Shot Hole");
                go.AddComponent<MeshFilter>().sharedMesh = cube;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterial = holeMaterial;
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;
                go.transform.SetParent(root, false);
            }
            list.Enqueue(go);
            // +Z of the box points into the side; a little spin so no two holes look alike
            Vector3 n = h.normal.sqrMagnitude > 1e-4f ? h.normal.normalized : -h.velocity.normalized;
            Quaternion rot = Quaternion.LookRotation(-n, Mathf.Abs(n.y) > 0.9f ? root.forward : Vector3.up) *
                             Quaternion.AngleAxis(Random.Range(0f, 360f), Vector3.forward);
            Vector2 range = h.exit ? exitHoleSize : entryHoleSize;
            float size = Random.Range(range.x, range.y);
            go.transform.SetPositionAndRotation(h.point, rot);
            // The scale is in ship space; the ship root is unscaled
            go.transform.localScale = new Vector3(size, size, holeDepth);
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
            renderer.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
            {
                ParticleSystemVertexStream.Position,
                ParticleSystemVertexStream.Normal,
                ParticleSystemVertexStream.Color,
                ParticleSystemVertexStream.UV,
            });
            ps.Play();
            return ps;
        }
    }
}
