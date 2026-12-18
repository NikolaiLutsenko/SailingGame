using System.Collections.Generic;
using SailingGame.Ocean;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Spray from waves slamming into the sides or from the bow, stern or keel entering the water at speed (M8.3).
    /// The points also feed ShipWake (its probes), so they are sampled even when nothing splashes.
    /// </summary>
    [RequireComponent(typeof(ShipHull))]
    public class ShipSplashes : MonoBehaviour
    {
        public Material dropletMaterial;
        public Material mistMaterial;

        [Header("Detection")]
        [Range(4, 32)] public int pointsPerSide = 14;
        [Tooltip("Water must stand at least this high above the hull's waterline to throw spray, meters")]
        public float hitRise = 3f;
        [Tooltip("Speed (m/s) at which the water must move INTO the hull side to throw spray")]
        public float hitSpeed = 5f;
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

        struct Probe
        {
            public Vector3 local;
            public Vector3 outward;
            public Vector3 lastDisplacement;
            public float lastDepth;
            public bool valid;
        }

        struct WaterContact
        {
            public Vector3 local;
            public float clearance;
            public float peakClearance;
            public bool armed;
            public bool hasSample;
            public bool covered;
        }

        const float ContactClearance = 0.25f;
        const float ContactSpeed = 2.3f;
        const float ContactCooldown = 0.8f;
        const float ImpactHeightScale = 3f;
        const float FullDiveHeight = 3f;
        const float CoverDepth = 0.45f;
        const float CoverSpeed = 1.2f;
        const float CoverResetDepth = 0.15f;
        const float SideEntryDepth = 0.7f;
        const float SideEntrySpeed = 1.5f;
        const int ActiveImpactDrops = 240;
        const int ActiveImpactMist = 4;
        const float MaxImpactRiseSpeed = 5.2f;

        WaterContact bowContact, sternContact, keelContact;
        Vector3 stemLocal, sternLocal;
        float nextContactSplash;
        float nextSideSplash;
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
            // Droplets live in the ship's space: they move with it, and their streaks show only the speed
            // relative to the hull (in world space a 15 m/s ship turns every droplet into a long streak)
            droplets = CreateSystem("Spray Droplets", 4000, 1.0f, 0.95f, dropletMaterial, true);
            mist = CreateSystem("Spray Mist", 1500, MistGravity, 0.14f, mistMaterial, false);
        }

        // Gravity share of the two systems: droplets fall like water, the mist sinks with them (slowed by the air)
        const float MistGravity = 0.6f;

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
                    });
                }
            }
            // bow only: the stern does not meet the waves head-on
            float bowZ = hull.bowSign > 0f ? hull.zMax : hull.zMin;
            float sternZ = hull.bowSign > 0f ? hull.zMin : hull.zMax;
            stemLocal = new Vector3(hull.centerX, hull.waterlineY, bowZ);
            sternLocal = new Vector3(hull.centerX, hull.waterlineY, sternZ);
            list.Add(new Probe { local = stemLocal, outward = new Vector3(0f, 0f, hull.bowSign) });
            Vector3 contactOffset = new Vector3(0f, -0.15f * hull.Draft, 0f);
            Vector3 forwardInset = new Vector3(0f, 0f, hull.bowSign * 0.06f * hull.Length);
            bowContact.local = stemLocal + contactOffset - forwardInset;
            sternContact.local = sternLocal + contactOffset + forwardInset;
            keelContact.local = new Vector3(hull.centerX, hull.keelY, (hull.zMin + hull.zMax) * 0.5f);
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
                : new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.5f, 1f, 1.6f)); // mist expands

            var colorOverLife = ps.colorOverLifetime;
            colorOverLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                stretched
                    // droplets stay visible until they are back at the water, then vanish into it
                    ? new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.05f), new GradientAlphaKey(1f, 0.85f), new GradientAlphaKey(0f, 1f) }
                    : new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.08f), new GradientAlphaKey(0.6f, 0.5f), new GradientAlphaKey(0f, 1f) });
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

        /// <summary>#253: past this (Looks.ViewDistance) every other physics step, past FarView none — drops of 4–12 cm are not seen there, m.</summary>
        const float HalfRateView = 150f, FarView = 350f;
        int stepsSince;
        bool asleep;

        void FixedUpdate()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Spray");
            var ocean = OceanFFT.Instance;
            if (ocean == null || probes == null) return;
            float view = SailingGame.Core.Looks.ViewDistance(transform.position);
            if (view > FarView)
            {
                if (asleep) return;
                // the last samples are forgotten: coming back in sight must not read as a blow of the sea
                asleep = true;
                stepsSince = 0;
                for (int i = 0; i < probes.Length; i++) probes[i].valid = false;
                bowContact.hasSample = sternContact.hasSample = keelContact.hasSample = false;
                return;
            }
            asleep = false;
            if (++stepsSince < (view > HalfRateView ? 2 : 1)) return;
            float dt = Time.fixedDeltaTime * stepsSince;
            stepsSince = 0;
            float now = Time.time;
            Vector3 windDir = ocean.WindVector;
            float strongestSideImpact = 0f;
            float sideDepth = 0f;
            Vector3 sideSurface = Vector3.zero;
            Vector3 sideOutward = Vector3.zero;
            Vector3 sideVelocity = Vector3.zero;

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
                float ambientDepth = water - wp.y;
                float entrySpeed = (ambientDepth - p.lastDepth) / dt;
                p.lastDepth = ambientDepth;
                Vector2 dyn = wake != null ? wake.GetProbe(i) : Vector2.zero;
                water += dyn.x;
                float depth = water - wp.y;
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

                float into = -Vector3.Dot(new Vector3(rel.x, 0f, rel.z), outward);
                float waveImpact = depth >= hitRise && into >= hitSpeed
                    ? into - hitSpeed + 0.35f * Mathf.Max(0f, rel.y) + 0.5f : 0f;
                // Catch the flank dropping onto the water during roll, even with little horizontal flow.
                float slamImpact = i < probes.Length - 1 && ambientDepth >= SideEntryDepth && entrySpeed >= SideEntrySpeed
                    ? 0.55f + 0.5f * (entrySpeed - SideEntrySpeed) : 0f;
                float impact = Mathf.Max(waveImpact, slamImpact);
                if (impact < minImpact || impact <= strongestSideImpact) continue;

                strongestSideImpact = impact;
                sideDepth = depth;
                sideSurface = new Vector3(samplePos.x, water, samplePos.z);
                sideOutward = Vector3.ProjectOnPlane(outward, Vector3.up).normalized;
                sideVelocity = hullVel;
            }
            if (strongestSideImpact > 0f && now >= nextSideSplash)
            {
                nextSideSplash = now + cooldown;
                float force = Mathf.Clamp01(Mathf.InverseLerp(0.5f, 2.5f, strongestSideImpact)
                    + 0.5f * Mathf.InverseLerp(SideEntryDepth, 2.4f, sideDepth));
                Emit(sideSurface, sideOutward, force, sideVelocity);
            }
            if (wake != null)
            {
                wake.SetProbes(probeXZ, probes.Length);
                if (wake.isActiveAndEnabled && rb != null) CheckWaterContacts(ocean, dt, now);
            }
        }

        float SampleContact(OceanFFT ocean, ref WaterContact contact, float dt, float shortWaves, bool allowCover,
            out Vector3 surface, out float fallHeight, out float depth)
        {
            Vector3 point = transform.TransformPoint(contact.local);
            surface = point;
            surface.y = ocean.GetVisibleWaterHeight(point, shortWaves, out _);
            float clearance = point.y - surface.y;
            if (allowCover)
            {
                float offset = hull.HalfWidthAt(contact.local.z) + 0.45f;
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3 flank = transform.TransformPoint(contact.local + Vector3.right * (side * offset));
                    float water = ocean.GetVisibleWaterHeight(flank, shortWaves, out _);
                    float gap = flank.y - water;
                    if (gap >= clearance) continue;
                    clearance = gap;
                    surface = new Vector3(flank.x, water, flank.z);
                }
            }
            float closingSpeed = contact.hasSample ? (contact.clearance - clearance) / dt : 0f;
            contact.hasSample = true;
            contact.clearance = clearance;

            fallHeight = 0f;
            depth = Mathf.Max(0f, -clearance);
            if (depth < CoverResetDepth) contact.covered = false;
            if (clearance >= ContactClearance) contact.armed = true;
            if (contact.armed) contact.peakClearance = Mathf.Max(contact.peakClearance, clearance);
            bool entered = contact.armed && clearance <= 0f;
            if (entered)
            {
                fallHeight = contact.peakClearance;
                contact.peakClearance = 0f;
                contact.armed = false;
            }
            bool overtaken = allowCover && depth >= CoverDepth && closingSpeed >= CoverSpeed;
            if (contact.covered || !(overtaken || (entered && closingSpeed >= ContactSpeed))) return 0f;
            contact.covered = true;
            return closingSpeed;
        }

        Vector3 CrestNearEnd(OceanFFT ocean, Vector3 end, Vector3 outward, float contactZ, out Vector3 sprayDirection)
        {
            Vector3 side = Vector3.Cross(Vector3.up, outward);
            Vector3 tip = end + outward * 0.65f;
            tip.y = ocean.GetVisibleWaterHeight(tip, 0.7f, out _);
            sprayDirection = outward;
            Vector3 best = tip;
            // Test both cheeks at the same station as the contact, just outside the hull.
            float reach = hull.HalfWidthAt(contactZ) + 0.65f;
            Vector3 station = transform.TransformPoint(new Vector3(hull.centerX, hull.waterlineY, contactZ));
            for (int sign = -1; sign <= 1; sign += 2)
            {
                Vector3 flank = side * sign;
                Vector3 candidate = station + flank * reach;
                candidate.y = ocean.GetVisibleWaterHeight(candidate, 0.7f, out _);
                if (candidate.y <= best.y) continue;
                best = candidate;
                sprayDirection = (outward + flank * 0.75f).normalized;
            }
            return best;
        }

        void CheckWaterContacts(OceanFFT ocean, float dt, float now)
        {
            // Measure clearance against ambient waves, so the ship's own impact ring cannot retrigger spray.
            float bowSpeed = SampleContact(ocean, ref bowContact, dt, 0.7f, true, out Vector3 bowSurface, out float bowFall, out float bowDepth);
            float sternSpeed = SampleContact(ocean, ref sternContact, dt, 0.7f, true, out Vector3 sternSurface, out float sternFall, out float sternDepth);
            float keelSpeed = SampleContact(ocean, ref keelContact, dt, 0.3f, false, out Vector3 keelSurface, out _, out _);
            float endSpeed = Mathf.Max(bowSpeed, sternSpeed);
            float speed = Mathf.Max(endSpeed, keelSpeed);
            if (speed <= 0f || now < nextContactSplash) return;
            nextContactSplash = now + ContactCooldown;

            Vector3 forward = Vector3.ProjectOnPlane(transform.forward * hull.bowSign, Vector3.up).normalized;
            float halfBeam = hull.HalfWidthAt(keelContact.local.z);
            float strength = Mathf.InverseLerp(ContactSpeed, 6f, speed);
            float height = Mathf.Lerp(0.12f, 0.25f, strength) * ImpactHeightScale;
            float wavelength = Mathf.Max(7f, halfBeam * 1.15f);
            if (endSpeed >= keelSpeed)
            {
                bool bow = bowSpeed >= sternSpeed;
                Vector3 outward = bow ? forward : -forward;
                Vector3 surface = bow ? bowSurface : sternSurface;
                wake.AddImpactWave(surface, outward, height, wavelength, 0.45f);

                float fallHeight = bow ? bowFall : sternFall;
                float dive = Mathf.InverseLerp(ContactClearance, FullDiveHeight, fallHeight) * strength;
                float cover = Mathf.InverseLerp(0f, 1.8f, bow ? bowDepth : sternDepth);
                float boost = Mathf.Clamp01(0.45f * strength + 0.45f * cover + 0.45f * dive);
                float contactZ = bow ? bowContact.local.z : sternContact.local.z;
                Vector3 end = transform.TransformPoint(bow ? stemLocal : sternLocal);
                Vector3 edge = CrestNearEnd(ocean, end, outward, contactZ, out Vector3 sprayDirection);
                Emit(edge, sprayDirection, boost, rb.GetPointVelocity(edge));
                return;
            }

            // A keel landing sends spray out from both sides, where it can clear the hull.
            wake.AddImpactWave(keelSurface, forward, height, wavelength, 0f);
            Vector3 right = Vector3.ProjectOnPlane(transform.right, Vector3.up).normalized;
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 outward = right * side;
                Vector3 edge = keelSurface + outward * (halfBeam + 0.3f);
                edge.y = ocean.GetVisibleWaterHeight(edge, 0.3f, out _);
                Emit(edge, outward, strength, rb.GetPointVelocity(edge), share: 0.5f);
            }
        }

        int splashCount;
        float splashLogTime;

        void LateUpdate()
        {
            // Reported to the performance monitor (Logs/perf.log) instead of the console
            SailingGame.Core.PerfTimer.SetValue("drops", droplets.particleCount);
            SailingGame.Core.PerfTimer.SetValue("mist", mist.particleCount);
            if (Time.time < splashLogTime) return;
            SailingGame.Core.PerfTimer.SetValue("splashes/2s", splashCount);
            splashCount = 0;
            splashLogTime = Time.time + 2f;
        }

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

        void Emit(Vector3 pos, Vector3 outward, float force, Vector3 hullVel, float share = 1f)
        {
            float detail = SailingGame.Core.Looks.SplashDetail(pos);
            int cap = Mathf.Min(128, Mathf.Max(0, maxDropletsPerSplash));
            int desired = Mathf.Min(cap, Mathf.RoundToInt(dropletsPerUnitIntensity * Mathf.Lerp(0.9f, 2.8f, force)));
            int count = Mathf.Min(Mathf.RoundToInt(desired * detail * share), ActiveImpactDrops - droplets.particleCount);
            if (count <= 0) return;
            splashCount++;

            // Put most of the energy into the width and density of the sheet.
            Vector3 along = Vector3.Cross(outward, Vector3.up);
            Vector3 inherited = new Vector3(hullVel.x, 0f, hullVel.z) * inheritShipVelocity;
            Vector3 fwd = transform.forward * hull.bowSign;
            float shipSpeed = Mathf.Max(0f, Vector3.Dot(hullVel, fwd));
            float width = Mathf.Lerp(0.45f, 1.45f, force) * Random.Range(0.85f, 1.15f);
            float fanSpeed = Mathf.Lerp(1.3f, 4f, force);
            float maxUp = Mathf.Min(MaxImpactRiseSpeed, upSpeed * Mathf.Lerp(1f, 1.75f, force));
            float lean = Random.Range(-0.2f, 0.2f);
            Vector3 origin = pos + outward * 0.45f;
            for (int i = 0; i < count; i++)
            {
                float spreadAlong = Random.Range(-1f, 1f);
                float sizeRank = Random.value;
                float startHeight = Random.Range(0.12f, 0.36f);
                Vector3 position = origin + along * (spreadAlong * width) + Vector3.up * startHeight;
                float speed = maxUp * Mathf.Lerp(0.35f, 1f, sizeRank * sizeRank);
                Vector3 velocity = Vector3.up * speed
                                 + outward * (outSpeed * Random.Range(0.45f, 1.15f))
                                 + along * ((spreadAlong + lean) * fanSpeed)
                                 - fwd * (shipSpeed * sprayDriftAft * 0.75f);
                float size = sizeRank > 0.9f ? Mathf.Lerp(dropletSize.y, dropletSize.y * 1.25f, (sizeRank - 0.9f) * 10f)
                    : Mathf.Lerp(dropletSize.x, dropletSize.y * 0.75f, sizeRank);
                EmitDroplet(position, velocity, size, FallTime(speed, startHeight + 0.2f, 1f));
            }

            // Soft mist covers more screen pixels than the drops, so keep it close and sparse.
            int mistCount = detail >= 0.75f ? Mathf.Min(Mathf.Min(count / 42, 2), ActiveImpactMist - mist.particleCount) : 0;
            var ep = new ParticleSystem.EmitParams();
            for (int i = 0; i < mistCount; i++)
            {
                ep.position = origin + along * Random.Range(-width, width) + Vector3.up * 0.35f;
                ep.velocity = Vector3.up * 0.65f + outward * 1.8f + inherited * 0.8f;
                ep.startSize = Random.Range(mistSize.x, mistSize.y) * 0.65f;
                ep.startLifetime = 0.65f;
                mist.Emit(ep, 1);
            }
        }

        /// <summary>
        /// Seconds until something thrown up at <paramref name="upSpeed"/> from <paramref name="height"/> meters above
        /// the water falls back to it, under <paramref name="gravityShare"/> of gravity (the air drag slows it a bit).
        /// </summary>
        static float FallTime(float upSpeed, float height, float gravityShare)
        {
            float g = Mathf.Max(0.1f, -Physics.gravity.y * gravityShare);
            float t = (upSpeed + Mathf.Sqrt(upSpeed * upSpeed + 2f * g * Mathf.Max(0f, height))) / g;
            return Mathf.Clamp(t * 1.1f, 0.3f, 3f);
        }
    }
}
