using System.Collections.Generic;
using SailingGame.Ocean;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.Ship
{
    /// <summary>
    /// Water the pumps bring up, as strong as they work (<see cref="ShipDamage.PumpFlow"/>): the pumps stand by the
    /// mainmast and throw it out through a few dales in the side, a little below the upper deck — from each a thin
    /// spout of clear water jets out clear of the side and arcs down, ragged and broken (lumps stretched along their
    /// fall, flecks thrown off), and splashes white where it comes down on the sea. Each spout runs its own way and
    /// wavers, all of them surge a little with the strokes of the pumps. Shows at a glance that a ship is taking water
    /// and her crew is pumping. Any ship; material from Resources/PumpWater (falls back on the spray droplet material).
    /// </summary>
    [RequireComponent(typeof(ShipDamage), typeof(ShipHull))]
    public class ShipPumpWater : MonoBehaviour
    {
        [Tooltip("Pump dales (spouts) in each side")]
        public int spoutsPerSide = 2;
        [Tooltip("The spouts stand within this part of the length about the middle of the ship")]
        [Range(0f, 1f)] public float spoutSpread = 0.22f;
        [Tooltip("Height of the spouts between the waterline (0) and the upper deck (1)")]
        [Range(0f, 1f)] public float spoutHeight = 0.6f;
        [Tooltip("Pumped flow at which the spouts run full, m³/s")]
        public float fullFlow = 0.3f;

        [Header("Spout")]
        [Tooltip("Lumps of water per second from one spout running full")]
        public float lumpRate = 70f;
        [Tooltip("Thickness of the lumps, m (each stretched along its fall)")]
        public Vector2 lumpSize = new Vector2(0.1f, 0.22f);
        [Tooltip("Speed the water leaves a spout, m/s (weak flow .. full)")]
        public Vector2 spoutSpeed = new Vector2(2f, 4.5f);
        [Tooltip("Flecks thrown off the stream per lump")]
        public float flecksPerLump = 0.6f;
        public Vector2 fleckSize = new Vector2(0.03f, 0.08f);

        [Header("Pump strokes")]
        [Tooltip("Seconds per stroke of the pumps")]
        public float strokePeriod = 1.6f;
        [Tooltip("How much the flow surges with each stroke, 0..1")]
        [Range(0f, 1f)] public float strokeSurge = 0.3f;

        [Header("Splash on the sea")]
        [Tooltip("Splash puffs per lump that comes down")]
        public float splashPerSpoutLump = 0.25f;
        public Vector2 splashPuffSize = new Vector2(0.4f, 0.9f);

        ShipDamage damage;
        ShipHull hull;
        Rigidbody rb;
        ParticleSystem stream, splash;

        struct Spout { public float z, side, strength, phase, carry, lean; }
        Spout[] spouts;

        struct Landing { public float time; public Vector3 pos; public Vector3 vel; }
        readonly List<Landing> landings = new List<Landing>(256);

        void Awake()
        {
            damage = GetComponent<ShipDamage>();
            hull = GetComponent<ShipHull>();
            rb = GetComponent<Rigidbody>();
            var material = Resources.Load<Material>("PumpWater");
            if (material == null)
            {
                var splashes = GetComponent<ShipSplashes>();
                material = splashes != null ? splashes.dropletMaterial : null;
            }
            if (material == null) return;

            stream = CreateSystem("Pump Water", 2500, 1f, material, true);
            splash = CreateSystem("Pump Splash", 600, 0.35f, material, false);

            // Each spout its own: how much it pours, how it wavers, a slight lean along the side
            int n = Mathf.Max(1, spoutsPerSide);
            spouts = new Spout[n * 2];
            var rnd = new System.Random(GetInstanceID());
            float R() => (float)rnd.NextDouble();
            for (int s = 0; s < 2; s++)
                for (int k = 0; k < n; k++)
                    spouts[s * n + k] = new Spout
                    {
                        side = s == 0 ? -1f : 1f,
                        z = ((k + 0.5f) / n - 0.5f + (R() - 0.5f) * 0.4f / n) * spoutSpread,
                        strength = Mathf.Lerp(0.7f, 1.1f, R()),
                        phase = R() * 10f,
                        lean = (R() - 0.5f) * 0.5f,
                    };
        }

        ParticleSystem CreateSystem(string systemName, int maxParticles, float gravity, Material material, bool stretched)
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
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;

            var color = ps.colorOverLifetime;
            color.enabled = true;
            var g = new Gradient();
            if (stretched)
                g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                          new[] { new GradientAlphaKey(0.8f, 0f), new GradientAlphaKey(0.6f, 0.75f), new GradientAlphaKey(0f, 1f) });
            else
                g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                          new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.8f, 0.12f), new GradientAlphaKey(0f, 1f) });
            color.color = g;
            var size = ps.sizeOverLifetime;
            size.enabled = true;
            size.size = stretched
                ? new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.7f), new Keyframe(0.3f, 1f), new Keyframe(1f, 1.25f)))
                : new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.4f), new Keyframe(1f, 1.6f)));
            if (!stretched)
            {
                var rot = ps.rotationOverLifetime;
                rot.enabled = true;
                rot.z = new ParticleSystem.MinMaxCurve(-0.8f, 0.8f);
            }

            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = stretched ? ParticleSystemRenderMode.Stretch : ParticleSystemRenderMode.Billboard;
            r.velocityScale = 0.05f;
            r.lengthScale = 1.3f;
            r.sharedMaterial = material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
            {
                ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color,
                ParticleSystemVertexStream.UV, ParticleSystemVertexStream.StableRandomX,
            });
            ps.Play();
            return ps;
        }

        void Update()
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            if (stream == null) return;
            EmitSplashes();
            float flow = damage.PumpFlow;
            if (flow <= 0.001f)
            {
                for (int i = 0; i < spouts.Length; i++) spouts[i].carry = 0f;
                return;
            }

            float now = Time.time, dt = Time.deltaTime;
            float level = Mathf.Clamp01(flow / Mathf.Max(fullFlow, 1e-3f));
            // The pumps' strokes: a surge, then a slacker spell (port and starboard pumps a little out of step)
            float g = Physics.gravity.magnitude;
            float midZ = (hull.zMin + hull.zMax) * 0.5f, span = hull.zMax - hull.zMin;
            float spoutY = Mathf.Lerp(hull.waterlineY, hull.deckY, spoutHeight);
            var ocean = OceanFFT.Instance;
            var ep = new ParticleSystem.EmitParams();

            for (int i = 0; i < spouts.Length; i++)
            {
                ref var sc = ref spouts[i];
                float stroke = 1f - strokeSurge + strokeSurge * 2f *
                               Mathf.Pow(0.5f + 0.5f * Mathf.Sin((now / Mathf.Max(strokePeriod, 0.2f) + (sc.side > 0f ? 0.37f : 0f)) * Mathf.PI * 2f), 2f);
                // It wavers, and now and then gulps (air in the pump): the stream breaks up
                float waver = 0.55f + 0.8f * Mathf.PerlinNoise(sc.phase, now * 1.3f);
                float gulp = Mathf.PerlinNoise(sc.phase + 7.3f, now * 3.1f) < 0.3f ? 0.25f : 1f;
                float pour = level * sc.strength * stroke * waver * gulp;
                sc.carry += lumpRate * pour * dt;
                int count = Mathf.Min((int)sc.carry, 12);
                sc.carry -= count;
                if (count == 0) continue;

                float z = midZ + span * sc.z;
                float half = hull.HalfWidthAt(z);
                Vector3 local = new Vector3(hull.centerX + sc.side * (half + 0.1f), spoutY, z);
                Vector3 pos = transform.TransformPoint(local);
                Vector3 outward = transform.TransformDirection(new Vector3(sc.side, 0f, sc.lean).normalized);
                Vector3 along = transform.forward;
                Vector3 carrier = rb != null ? rb.GetPointVelocity(pos) : Vector3.zero;
                float speed = Mathf.Lerp(spoutSpeed.x, spoutSpeed.y, Mathf.Clamp01(pour));
                float water = ocean != null ? ocean.GetWaterHeight(pos, 1) : 0f;

                for (int j = 0; j < count; j++)
                {
                    // The lump: out of the spout, in a fairly steady arc (so they run together into a stream)
                    Vector3 v = outward * speed * Random.Range(0.88f, 1.1f) + Vector3.up * Random.Range(-0.2f, 0.4f) +
                                along * Random.Range(-0.15f, 0.15f);
                    Vector3 p = pos + along * Random.Range(-0.06f, 0.06f) + Vector3.up * Random.Range(-0.05f, 0.05f);
                    float h = Mathf.Max(p.y - water, 0.2f);
                    float fall = (v.y + Mathf.Sqrt(v.y * v.y + 2f * g * h)) / g;   // until it meets the sea
                    ep.position = p;
                    ep.velocity = carrier + v;
                    ep.startSize = Random.Range(lumpSize.x, lumpSize.y) * Mathf.Lerp(0.7f, 1f, pour);
                    ep.startLifetime = fall + 0.04f;
                    ep.startColor = new Color(Random.Range(0.9f, 1f), Random.Range(0.93f, 1f), 1f, Random.Range(0.35f, 0.75f));
                    stream.Emit(ep, 1);
                    if (Random.value < splashPerSpoutLump && landings.Count < 400)
                        landings.Add(new Landing { time = now + fall, pos = p + (carrier + v) * fall, vel = carrier });

                    // Flecks thrown off it
                    int flecks = (int)flecksPerLump + (Random.value < flecksPerLump % 1f ? 1 : 0);
                    for (int f = 0; f < flecks; f++)
                    {
                        Vector3 fv = v * Random.Range(0.6f, 1.1f) + Random.insideUnitSphere * 1.2f + Vector3.up * Random.Range(0f, 0.8f);
                        float fh = h + 0.1f;
                        ep.position = p + Random.insideUnitSphere * 0.1f;
                        ep.velocity = carrier + fv;
                        ep.startSize = Random.Range(fleckSize.x, fleckSize.y);
                        ep.startLifetime = (fv.y + Mathf.Sqrt(Mathf.Max(fv.y * fv.y + 2f * g * fh, 0f))) / g;
                        ep.startColor = new Color(1f, 1f, 1f, Random.Range(0.4f, 0.85f));
                        stream.Emit(ep, 1);
                    }
                }
            }
        }

        /// <summary>White splashes where the water comes down on the sea (when it gets there).</summary>
        void EmitSplashes()
        {
            if (splash == null || landings.Count == 0) return;
            float now = Time.time;
            var ocean = OceanFFT.Instance;
            var ep = new ParticleSystem.EmitParams();
            for (int i = landings.Count - 1; i >= 0; i--)
            {
                var l = landings[i];
                if (l.time > now) continue;
                landings.RemoveAt(i);
                Vector3 p = l.pos;
                if (ocean != null) p.y = ocean.GetWaterHeight(p, 1);
                ep.position = p + Vector3.up * 0.15f + Random.insideUnitSphere * 0.2f;
                ep.velocity = l.vel * 0.6f + Vector3.up * Random.Range(0.4f, 1.4f) + Random.insideUnitSphere * 0.5f;
                ep.startSize = Random.Range(splashPuffSize.x, splashPuffSize.y);
                ep.startLifetime = Random.Range(0.6f, 1.2f);
                ep.rotation = Random.Range(0f, 360f);
                ep.startColor = new Color(1f, 1f, 1f, Random.Range(0.35f, 0.65f));
                splash.Emit(ep, 1);
            }
        }
    }
}
