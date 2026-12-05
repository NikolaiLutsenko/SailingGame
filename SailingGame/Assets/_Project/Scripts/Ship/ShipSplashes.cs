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
        public float dropletsPerUnitIntensity = 70f;
        public int maxDropletsPerSplash = 260;
        public float upSpeed = 4.5f;
        public float outSpeed = 2.5f;
        [Tooltip("Droplet thickness, meters (they are stretched along their velocity)")]
        public Vector2 dropletSize = new Vector2(0.04f, 0.12f);
        public Vector2 mistSize = new Vector2(1.5f, 3.5f);

        struct Probe
        {
            public Vector3 local;
            public Vector3 outward;
            public Vector3 lastDisplacement;
            public float lastSplash;
            public float bowness;     // 0 = stern, 1 = bow
            public bool valid;
        }

        ShipHull hull;
        Rigidbody rb;
        Probe[] probes;
        ShipWake wake;
        Vector2[] probeXZ;
        ParticleSystem droplets, mist;

        void Awake()
        {
            hull = GetComponent<ShipHull>();
            rb = GetComponent<Rigidbody>();
            wake = GetComponent<ShipWake>();
            BuildProbes();
            droplets = CreateSystem("Spray Droplets", 12000, 1.0f, 0.95f, dropletMaterial, true);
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
                    list.Add(new Probe
                    {
                        local = new Vector3(hull.centerX + side * hw, hull.waterlineY, z),
                        outward = new Vector3(side, 0f, 0f),
                        bowness = hull.bowSign > 0f ? t : 1f - t,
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
            main.simulationSpace = ParticleSystemSimulationSpace.World;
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
            limit.drag = stretched ? 0.25f : 1.5f;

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
            renderer.sortMode = ParticleSystemSortMode.Distance;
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
            var ocean = OceanFFT.Instance;
            if (ocean == null || probes == null) return;
            float dt = Time.fixedDeltaTime;
            float now = Time.time;
            Vector3 windDir = ocean.WindVector;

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

                if (impact < minImpact || Mathf.Abs(water - wp.y) > surfaceBand || now - p.lastSplash < cooldown) continue;

                p.lastSplash = now;
                Emit(new Vector3(samplePos.x, water, samplePos.z), outward, impact);
            }
            if (wake != null) wake.SetProbes(probeXZ, probes.Length);
        }

        int splashCount;
        float splashLogTime;
        float splashIntensity;

        void LateUpdate()
        {
            if (Time.time < splashLogTime) return;
            Debug.Log($"[Spray] {splashCount} splashes in 2 s, total intensity {splashIntensity:F1}");
            splashCount = 0;
            splashIntensity = 0f;
            splashLogTime = Time.time + 2f;
        }

        void Emit(Vector3 pos, Vector3 outward, float intensity)
        {
            splashCount++;
            splashIntensity += intensity;
            int count = Mathf.Clamp(Mathf.RoundToInt(intensity * dropletsPerUnitIntensity), 15, maxDropletsPerSplash);
            float power = Mathf.Clamp(intensity, 0.3f, 3f);
            var ep = new ParticleSystem.EmitParams();

            // Droplets: a fan-shaped sheet thrown up and out along the hull, stretched by their speed
            Vector3 along = Vector3.Cross(outward, Vector3.up);
            for (int i = 0; i < count; i++)
            {
                float spreadAlong = Random.Range(-1f, 1f);
                ep.position = pos + along * (spreadAlong * 1.5f) + outward * 0.25f + Vector3.up * Random.Range(0f, 0.3f);
                float speed = upSpeed * power * Mathf.Lerp(0.4f, 1.3f, Random.value * Random.value);
                ep.velocity = Vector3.up * speed
                            + outward * (outSpeed * Random.Range(0.2f, 1.1f))
                            + along * (spreadAlong * Random.Range(0.3f, 1.5f))
                            + Random.insideUnitSphere * 0.5f;
                ep.startSize = Random.Range(dropletSize.x, dropletSize.y);
                ep.startLifetime = Random.Range(0.7f, 1.4f);
                droplets.Emit(ep, 1);
            }

            // Mist: a few large, faint puffs that linger and drift
            int mistCount = Mathf.Clamp(count / 25, 1, 8);
            for (int i = 0; i < mistCount; i++)
            {
                ep.position = pos + along * Random.Range(-1.5f, 1.5f) + outward * 0.6f + Vector3.up * Random.Range(0.5f, 1.5f * power);
                ep.velocity = Vector3.up * Random.Range(0.5f, 1.5f) * power + outward * Random.Range(0.3f, 1.2f);
                ep.startSize = Random.Range(mistSize.x, mistSize.y);
                ep.startLifetime = Random.Range(2f, 3.5f);
                mist.Emit(ep, 1);
            }
        }
    }
}
