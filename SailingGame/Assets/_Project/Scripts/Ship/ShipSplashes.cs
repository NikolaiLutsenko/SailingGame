using System.Collections.Generic;
using SailingGame.Ocean;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Spray when waves slam into the hull: watches points along the waterline and emits spray
    /// where the water rises fast against the hull (or the hull drops fast into the water).
    /// </summary>
    [RequireComponent(typeof(ShipHull))]
    public class ShipSplashes : MonoBehaviour
    {
        public Material dropletMaterial;
        public Material mistMaterial;

        [Header("Detection")]
        [Range(4, 32)] public int pointsPerSide = 14;
        [Tooltip("Speed (m/s) at which the water must move INTO the hull side to throw spray")]
        public float speedThreshold = 1.0f;
        [Tooltip("Hull falling into the water faster than this (m/s) also throws spray (bow slamming)")]
        public float slamThreshold = 2f;
        [Tooltip("Upward speed (m/s) of the ship's own waves at the hull side that throws spray")]
        public float wakeRiseThreshold = 2.0f;
        [Tooltip("Only points this close to the surface can splash, meters")]
        public float surfaceBand = 1.2f;
        [Tooltip("Minimum time between splashes of one point, seconds")]
        public float cooldown = 0.5f;
        [Tooltip("Weaker hits than this make no spray")]
        public float minImpact = 0.3f;

        [Header("Spray")]
        public float dropletsPerUnitIntensity = 45f;
        public int maxDropletsPerSplash = 140;
        public float upSpeed = 3f;
        public float outSpeed = 2.5f;
        [Tooltip("Droplet thickness, meters (they are stretched along their velocity)")]
        public Vector2 dropletSize = new Vector2(0.04f, 0.12f);
        public Vector2 mistSize = new Vector2(1.5f, 3.5f);
        [Tooltip("Share of the ship's own velocity the mist keeps (otherwise the ship drives through it)")]
        [Range(0f, 1f)] public float inheritShipVelocity = 0.75f;
        [Tooltip("How fast spray slides back along the hull, as a share of the ship's speed")]
        [Range(0f, 1f)] public float sprayDriftAft = 0.35f;

        [Header("Bow wave spray")]
        [Tooltip("Ship speed (m/s) above which the bow throws spray all the time")]
        public float bowSprayMinSpeed = 3f;
        [Tooltip("Droplets per second per side, per m/s above the minimum speed (on average; it comes in gusts)")]
        public float bowSprayRate = 5f;
        [Tooltip("Part of the hull (from the bow) that throws the bow wave")]
        [Range(0.05f, 0.5f)] public float bowSprayZone = 0.2f;

        struct Probe
        {
            public Vector3 local;
            public Vector3 outward;
            public Vector3 lastDisplacement;
            public float lastSplash;
            public float bowness;     // 0 = stern, 1 = bow
            public bool side;
            public bool valid;
        }

        ShipHull hull;
        Rigidbody rb;
        Probe[] probes;
        ShipWake wake;
        Vector2[] probeXZ;
        ParticleSystem droplets, mist;
        // Per side (0 = port / -X, 1 = starboard / +X): how deep the bow is in the water, how fast the water rises
        readonly float[] bowImmersion = new float[2], bowRise = new float[2], bowDebt = new float[2];

        void Awake()
        {
            hull = GetComponent<ShipHull>();
            rb = GetComponent<Rigidbody>();
            wake = GetComponent<ShipWake>();
            BuildProbes();
            // Droplets live in the ship's space: they move with it, and their streaks show only the speed
            // relative to the hull (in world space a 15 m/s ship turns every droplet into a long streak)
            droplets = CreateSystem("Spray Droplets", 4000, 1.0f, 0.95f, dropletMaterial, true);
            mist = CreateSystem("Spray Mist", 1500, 0.15f, 0.14f, mistMaterial, false);
        }

        void BuildProbes()
        {
            var list = new List<Probe>();
            for (int side = -1; side <= 1; side += 2)
            {
                for (int i = 0; i < pointsPerSide; i++)
                {
                    float t = (i + 0.5f) / pointsPerSide;
                    float z = Mathf.Lerp(hull.zMin, hull.zMax, t);
                    float hw = hull.HalfWidthAt(z);
                    if (hw < 0.3f) continue;
                    // Hull normal at the waterline: near the bow the side turns forward
                    float dz = 0.5f;
                    float slope = (hull.HalfWidthAt(z + dz) - hull.HalfWidthAt(z - dz)) / (2f * dz);
                    list.Add(new Probe
                    {
                        local = new Vector3(hull.centerX + side * hw, hull.waterlineY, z),
                        outward = new Vector3(side, 0f, -slope).normalized,
                        bowness = hull.bowSign > 0f ? t : 1f - t,
                        side = true,
                    });
                }
            }
            // bow only: the stern does not meet the waves head-on
            float bowZ = hull.bowSign > 0f ? hull.zMax : hull.zMin;
            list.Add(new Probe { local = new Vector3(hull.centerX, hull.waterlineY, bowZ), outward = new Vector3(0f, 0f, hull.bowSign), bowness = 1f });
            probes = list.ToArray();
            probeXZ = new Vector2[probes.Length];
        }

        ParticleSystem CreateSystem(string systemName, int maxParticles, float gravity, float alpha, Material material, bool stretched)
        {
            var go = new GameObject(systemName);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = stretched ? ParticleSystemSimulationSpace.Local : ParticleSystemSimulationSpace.World;
            main.maxParticles = maxParticles;
            main.gravityModifier = gravity;
            main.startColor = new Color(1f, 1f, 1f, alpha);

            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;

            var sizeOverLife = ps.sizeOverLifetime;
            sizeOverLife.enabled = true;
            sizeOverLife.size = stretched
                ? new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0.4f))     // droplets shrink
                : new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.5f, 1f, 2.2f)); // mist expands

            var colorOverLife = ps.colorOverLifetime;
            colorOverLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.08f), new GradientAlphaKey(0.6f, 0.5f), new GradientAlphaKey(0f, 1f) });
            colorOverLife.color = grad;

            var limit = ps.limitVelocityOverLifetime;
            limit.enabled = true;
            limit.drag = stretched ? 0.25f : 0.5f;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            if (stretched)
            {
                renderer.renderMode = ParticleSystemRenderMode.Stretch;
                renderer.velocityScale = 0.07f;
                renderer.lengthScale = 1.5f;
            }
            else
            {
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
            }
            renderer.sortMode = stretched ? ParticleSystemSortMode.None : ParticleSystemSortMode.Distance;
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
            {
                ParticleSystemVertexStream.Position,
                ParticleSystemVertexStream.Color,
                ParticleSystemVertexStream.UV,
                ParticleSystemVertexStream.StableRandomX,
            });

            ps.Play();
            return ps;
        }

        void FixedUpdate()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Spray");
            var ocean = OceanFFT.Instance;
            if (ocean == null || probes == null) return;
            float dt = Time.fixedDeltaTime;
            float now = Time.time;
            Vector3 windDir = ocean.WindVector;
            bowImmersion[0] = bowImmersion[1] = float.NegativeInfinity;
            bowRise[0] = bowRise[1] = 0f;

            for (int i = 0; i < probes.Length; i++)
            {
                ref Probe p = ref probes[i];
                Vector3 wp = transform.TransformPoint(p.local);
                Vector3 outward = transform.TransformDirection(p.outward);

                // Sample the VISIBLE water just outside the hull (same shelter as the shader)
                Vector3 samplePos = wp + outward * 0.6f;
                float shelter = hull.ShelterAt(new Vector2(samplePos.x, samplePos.z), windDir);
                float water = ocean.GetVisibleWaterHeight(samplePos, shelter, out Vector3 disp);
                probeXZ[i] = new Vector2(samplePos.x, samplePos.z);
                Vector2 dyn = wake != null ? wake.GetProbe(i) : Vector2.zero;
                water += dyn.x;
                if (!p.valid)
                {
                    p.lastDisplacement = disp;
                    p.valid = true;
                    continue;
                }

                // Velocity of the water surface (orbital motion of the wave) relative to the hull
                Vector3 waterVel = (disp - p.lastDisplacement) / dt;
                p.lastDisplacement = disp;
                Vector3 hullVel = rb != null ? rb.GetPointVelocity(wp) : Vector3.zero;
                Vector3 rel = waterVel - hullVel;

                // Water moving INTO the hull side: a wave running along the hull gives no spray
                float into = -Vector3.Dot(new Vector3(rel.x, 0f, rel.z), outward);
                float impact = into > speedThreshold ? (into - speedThreshold) + 0.35f * Mathf.Max(0f, rel.y) : 0f;
                // Water thrown up by the ship's own waves against the hull (bow wave, slamming)
                impact += Mathf.Max(0f, dyn.y - wakeRiseThreshold) * 0.8f;
                // Bow slamming down into a trough (only the forward third of the hull)
                float slam = -hullVel.y - slamThreshold;
                if (slam > 0f && p.bowness > 0.67f) impact += slam;

                if (p.side && p.bowness >= 1f - bowSprayZone)
                {
                    int si = p.local.x > hull.centerX ? 1 : 0;
                    bowImmersion[si] = Mathf.Max(bowImmersion[si], water - wp.y);
                    bowRise[si] = Mathf.Max(bowRise[si], rel.y + dyn.y);
                }

                bool atSurface = Mathf.Abs(water - wp.y) <= surfaceBand;
                if (impact < minImpact || !atSurface || now - p.lastSplash < cooldown) continue;

                p.lastSplash = now;
                Emit(new Vector3(wp.x, water, wp.z), outward, impact, hullVel);
            }
            if (wake != null) wake.SetProbes(probeXZ, probes.Length);
            BowWave(dt);
        }

        int splashCount;
        float splashLogTime;
        float splashIntensity;

        void LateUpdate()
        {
            // Reported to the performance monitor (Logs/perf.log) instead of the console
            SailingGame.Core.PerfTimer.SetValue("drops", droplets.particleCount);
            SailingGame.Core.PerfTimer.SetValue("mist", mist.particleCount);
            if (Time.time < splashLogTime) return;
            SailingGame.Core.PerfTimer.SetValue("splashes/2s", splashCount);
            splashCount = 0;
            splashIntensity = 0f;
            splashLogTime = Time.time + 2f;
        }

        /// <summary>
        /// The bow wave: while the ship moves, the forward part of the hull keeps peeling a low sheet of spray
        /// off its sides. It comes in uneven gusts (more when the bow digs in), from random points along the bow,
        /// in small clumps; each droplet starts just inside the planking so it seems to come off the hull itself.
        /// </summary>
        void BowWave(float dt)
        {
            Vector3 fwd = transform.forward * hull.bowSign;
            Vector3 vel = rb != null ? rb.linearVelocity : Vector3.zero;
            float speed = Vector3.Dot(vel, fwd);
            float excess = speed - bowSprayMinSpeed;
            if (excess <= 0f) { bowDebt[0] = bowDebt[1] = 0f; return; }

            float bowZ = hull.bowSign > 0f ? hull.zMax : hull.zMin;
            float zoneLength = hull.Length * bowSprayZone;
            for (int si = 0; si < 2; si++)
            {
                if (bowImmersion[si] < -surfaceBand) continue; // bow lifted out of the water
                float side = si == 0 ? -1f : 1f;
                float dig = Mathf.Clamp(1f + bowImmersion[si] * 0.8f + Mathf.Max(0f, bowRise[si]) * 0.25f, 0.15f, 3f);
                float noise = Mathf.PerlinNoise(Time.time * 1.3f, si * 7.31f + 0.5f);
                float pulse = noise * noise * 2.2f;
                bowDebt[si] += bowSprayRate * excess * dig * pulse * dt;

                int clumps = 0;
                while (bowDebt[si] >= 1f && clumps < 12)
                {
                    clumps++;
                    int size = Random.Range(1, 7);
                    bowDebt[si] -= size;

                    // Mostly near the stem
                    float t = Random.value;
                    float z = bowZ - hull.bowSign * (0.03f + t * t) * zoneLength;
                    float hw = hull.HalfWidthAt(z);
                    if (hw < 0.15f) continue;
                    float slope = (hull.HalfWidthAt(z + 0.5f) - hull.HalfWidthAt(z - 0.5f));
                    Vector3 n = transform.TransformDirection(new Vector3(side, 0f, -slope));
                    n.y = 0f;
                    n.Normalize();
                    float y = hull.waterlineY + Mathf.Clamp(bowImmersion[si], -0.5f, 1.5f) + Random.Range(-0.2f, 0.3f);
                    Vector3 start = transform.TransformPoint(new Vector3(hull.centerX + side * hw, y, z)) - n * 0.3f;
                    Vector3 aft = Vector3.Cross(Vector3.up, n);
                    if (Vector3.Dot(aft, fwd) > 0f) aft = -aft;

                    float strength = Random.Range(0.4f, 1.3f) * Mathf.Sqrt(dig);
                    Vector3 clumpVel = aft * (speed * Random.Range(0.25f, 0.6f))
                                     + n * (Random.Range(0.8f, 2.2f) * strength)
                                     + Vector3.up * (Random.Range(0.1f, 1.4f) * strength);
                    float life = Random.Range(0.35f, 0.9f);
                    for (int k = 0; k < size; k++)
                        EmitDroplet(start + Random.insideUnitSphere * 0.15f, clumpVel + Random.insideUnitSphere * 0.4f,
                            DropletSize() * 0.8f, life * Random.Range(0.75f, 1.25f));
                }

                // Now and then a faint puff of mist where the bow wave breaks
                if (Random.value < 0.012f * dig * pulse * Mathf.Min(excess, 10f))
                {
                    float z = bowZ - hull.bowSign * Random.Range(0.05f, 0.5f) * zoneLength;
                    Vector3 n = transform.TransformDirection(new Vector3(side, 0f, 0f));
                    Vector3 pos = transform.TransformPoint(new Vector3(hull.centerX + side * hull.HalfWidthAt(z), hull.waterlineY, z));
                    var ep = new ParticleSystem.EmitParams
                    {
                        position = pos + n * 0.5f + Vector3.up * Random.Range(0.2f, 0.8f),
                        velocity = new Vector3(vel.x, 0f, vel.z) * inheritShipVelocity + n * Random.Range(1.5f, 3f) + Vector3.up * Random.Range(0.2f, 0.6f),
                        startSize = Random.Range(mistSize.x, mistSize.y) * 0.7f,
                        startLifetime = Random.Range(1.5f, 2.5f),
                    };
                    mist.Emit(ep, 1);
                }
            }
        }

        /// <summary>Mostly fine droplets, a few big ones.</summary>
        float DropletSize() => Mathf.Lerp(dropletSize.x, dropletSize.y, Random.value * Random.value * Random.value);

        /// <summary>Droplet at a world position with a velocity relative to the hull (the system lives in ship space).</summary>
        void EmitDroplet(Vector3 worldPos, Vector3 relativeVelocity, float size, float lifetime)
        {
            var t = droplets.transform;
            var ep = new ParticleSystem.EmitParams
            {
                position = t.InverseTransformPoint(worldPos),
                velocity = t.InverseTransformDirection(relativeVelocity),
                startSize = size,
                startLifetime = lifetime,
            };
            droplets.Emit(ep, 1);
        }

        void Emit(Vector3 pos, Vector3 outward, float intensity, Vector3 hullVel)
        {
            splashCount++;
            splashIntensity += intensity;
            int count = Mathf.Clamp(Mathf.RoundToInt(intensity * dropletsPerUnitIntensity * Random.Range(0.5f, 1.5f)), 10, maxDropletsPerSplash);
            float power = Mathf.Clamp(intensity, 0.3f, 2f);
            var ep = new ParticleSystem.EmitParams();

            // Droplets: a fan-shaped sheet thrown up and out along the hull, stretched by their speed
            Vector3 along = Vector3.Cross(outward, Vector3.up);
            // Keep part of the ship's speed, or the ship sails through its own spray and it ends up on deck
            Vector3 inherited = new Vector3(hullVel.x, 0f, hullVel.z) * inheritShipVelocity;
            Vector3 fwd = transform.forward * hull.bowSign;
            float shipSpeed = Mathf.Max(0f, Vector3.Dot(hullVel, fwd));
            // Each splash differs: where along the hull, how wide, which way the fan leans
            pos += along * Random.Range(-1.2f, 1.2f);
            float width = Random.Range(0.6f, 2f);
            float lean = Random.Range(-0.6f, 0.6f);
            for (int i = 0; i < count; i++)
            {
                float spreadAlong = Random.Range(-1f, 1f);
                // Starts just inside the planking: the hull hides the first instant, so it comes off the hull itself
                Vector3 position = pos + along * (spreadAlong * width) - outward * 0.25f + Vector3.up * Random.Range(0f, 0.3f);
                float speed = upSpeed * power * Mathf.Lerp(0.4f, 1.3f, Random.value * Random.value);
                // Relative to the hull: up and out, then carried back along the side by the passing water
                Vector3 velocity = Vector3.up * speed
                                 + outward * (outSpeed * Random.Range(0.2f, 1.1f))
                                 + along * ((spreadAlong + lean) * Random.Range(0.3f, 1.5f))
                                 - fwd * (shipSpeed * sprayDriftAft * Random.Range(0.6f, 1.2f))
                                 + Random.insideUnitSphere * 0.5f;
                EmitDroplet(position, velocity, DropletSize(), Random.Range(0.6f, 1.4f));
            }

            // Mist: a few large, faint puffs that linger and drift
            int mistCount = Mathf.Clamp(count / 25, 1, 8);
            for (int i = 0; i < mistCount; i++)
            {
                ep.position = pos + along * Random.Range(-1.5f, 1.5f) + outward * 0.6f + Vector3.up * Random.Range(0.5f, 1.5f * power);
                ep.velocity = Vector3.up * Random.Range(0.5f, 1.5f) * power + outward * Random.Range(1.5f, 3f) + inherited * 0.8f;
                ep.startSize = Random.Range(mistSize.x, mistSize.y);
                ep.startLifetime = Random.Range(2f, 3.5f);
                mist.Emit(ep, 1);
            }
        }
    }
}
