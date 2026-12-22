using System;
using System.Collections.Generic;
using SailingGame.Ocean;
using SailingGame.Ship;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Combat
{
    /// <summary>Expanding, advected smoke parcels. Nearby parcels share a density cache for rendering.</summary>
    sealed class PowderSmoke : IDisposable
    {
        const int Capacity = 192; // also in PowderSmokeDensity.compute
        const int MaxRegions = 24; // also in PowderSmokeDensity.compute
        const float RegionLength = 18f;
        const float CloseViewRange = 5f;
        struct Parcel
        {
            public Vector3 centre, axis, velocity, extent;
            public float mass, blast, initialBlast, twist, swirl, seed, axialScale;

            public readonly float Peak => mass / (extent.x * extent.y * extent.z);
        }

        sealed class Region
        {
            public ShipHull hull;
            public int section;
            public float side;
            public bool closeView;
            public Vector3 origin, muzzleLocal, forward, right;
            public readonly List<Parcel> parcels = new List<Parcel>(16);

            public Vector3 ToLocalVector(Vector3 v) => new Vector3(Vector3.Dot(v, right), v.y, Vector3.Dot(v, forward));
        }

        struct EmitterLight
        {
            public Vector3 at;
            public Color color;
            public float range;
        }

        readonly List<Region> regions = new List<Region>(MaxRegions);
        readonly List<EmitterLight> lights = new List<EmitterLight>(24);
        readonly List<SpriteMirrorGroup> spriteMirrorGroups = new List<SpriteMirrorGroup>(12);
        ParticleSystem.Particle[] mirrorParticles = Array.Empty<ParticleSystem.Particle>();
        readonly Material material;
        readonly SmokePass pass;
        int lightsFrame = -1;
        int drawFrame = -1;
        int parcelCount;
        uint shotCount;

        sealed class SpriteMirrorGroup
        {
            public ShipHull hull;
            public int side, section;
            public Vector3 origin, first, second;
            public float shapeWeight, opticalWeight;
            // #294: one volley's cloud
            public float startedAt, lastShot;
            public float bodyWeight;   // its particles' areas, however faint: the optical weight over it is their mean opacity
            public int alive;          // its particles still in the air
            public float shown = -1f;  // how much of it the water shows, 0..1; -1: not placed yet
            public float away;         // m from the camera to its edge
            public bool wanted;
            public Vector4 centre, inverseRadius;
        }

        /// <summary>#294: a side silent this long begins a new cloud with its next shot, s; a long rolling fire after the second.</summary>
        const float VolleyPause = 3f, VolleyLongest = 8f;

        public int SpriteMirrorGroupId(ShipHull hull, Vector3 muzzle, Vector3 axis)
        {
            Vector3 local = hull != null ? hull.transform.InverseTransformPoint(muzzle) : muzzle;
            int section = hull != null ? (local.z < (hull.maskZMin + hull.maskZMax) * 0.5f ? -1 : 1)
                : Mathf.FloorToInt(local.z / RegionLength);
            int side = hull != null ? (int)Mathf.Sign(Vector3.Dot(hull.transform.right, axis)) : Mathf.FloorToInt(local.x / RegionLength);
            // #294: a cloud a volley. With one a side for good, the old smoke that had drifted off and the new volley were
            // averaged into one cloud stretched between them, too thin to show (the user: the new shots are not mirrored)
            int free = -1;
            for (int i = 0; i < spriteMirrorGroups.Count; i++)
            {
                var group = spriteMirrorGroups[i];
                float silent = Time.time - group.lastShot;
                if (ReferenceEquals(group.hull, hull) && group.section == section && group.side == side
                    && silent < VolleyPause && Time.time - group.startedAt < VolleyLongest)
                {
                    group.lastShot = Time.time;
                    return i + 1;
                }
                if (free < 0 && group.alive == 0 && silent > VolleyPause) free = i;
            }
            var volley = new SpriteMirrorGroup { hull = hull, section = section, side = side, startedAt = Time.time, lastShot = Time.time };
            if (free >= 0) { spriteMirrorGroups[free] = volley; return free + 1; }
            if (spriteMirrorGroups.Count == ushort.MaxValue) return 0;
            spriteMirrorGroups.Add(volley);
            return spriteMirrorGroups.Count;
        }

        public bool Ready => pass != null;
        public bool HasCloseVolume => drawFrame == Time.frameCount;

        public PowderSmoke()
        {
            var shader = Resources.Load<Shader>("PowderSmoke");
            var compute = Resources.Load<ComputeShader>("PowderSmokeDensity");
            var noise = Resources.Load<Texture3D>("FrostNoise/FrostNoise0");
            if (shader == null || !shader.isSupported || compute == null || noise == null
                || !SystemInfo.supportsComputeShaders || !SystemInfo.supports3DRenderTextures)
            {
                Debug.LogWarning("[PowderSmoke] Density cache unavailable. Using sprite smoke.");
                return;
            }

            material = CoreUtils.CreateEngineMaterial(shader);
            pass = new SmokePass(material, compute, noise);
            RenderPipelineManager.beginCameraRendering += OnCamera;
            Debug.Log("[PowderSmoke] #120 continuous density, no timed phases, half-resolution integration");
        }

        public void Dispose()
        {
            RenderPipelineManager.beginCameraRendering -= OnCamera;
            Shader.SetGlobalInteger(CloudCountId, 0);
            CoreUtils.Destroy(material);
        }

        public void Clear()
        {
            regions.Clear();
            spriteMirrorGroups.Clear();
            lights.Clear();
            parcelCount = 0;
            Shader.SetGlobalInteger(CloudCountId, 0);
            Core.PerfTimer.SetValue("powderVolumes", 0);
            Core.PerfTimer.SetValue("powderDrawn", 0);
            Core.PerfTimer.SetValue("powderMirrorRegions", 0);
        }

        // #294, A4: the clouds for the sea's mirror (OceanMirror.hlsl). The nearest of those this view's water can mirror;
        // the last few places are for the ones fading out
        const int CloudCapacity = 80, CloudsWanted = 68;
        /// <summary>A cloud that joins or leaves them fades over this long, s.</summary>
        const float CloudFade = 0.8f;
        /// <summary>The clouds' radius against the spread's: the smoke is thick nearly to its edge (the user: only its core was mirrored).</summary>
        const float CloudReach = 1.25f;
        /// <summary>The mean opacity of a new cloud's puffs: from it down the mirror thins with them.</summary>
        const float FreshOpacity = 0.7f;
        readonly List<SpriteMirrorGroup> cloudOrder = new List<SpriteMirrorGroup>(64);
        static readonly Comparison<SpriteMirrorGroup> Nearer = (a, b) => a.away.CompareTo(b.away);
        float cloudsAt;
        static readonly int CloudCountId = Shader.PropertyToID("_MirrorCloudCount");
        static readonly int CloudCentresId = Shader.PropertyToID("_MirrorCloudCentres");
        static readonly int CloudRadiiId = Shader.PropertyToID("_MirrorCloudRadii");
        static readonly int CloudMinId = Shader.PropertyToID("_MirrorCloudMin");
        static readonly int CloudMaxId = Shader.PropertyToID("_MirrorCloudMax");
        readonly Vector4[] cloudCentres = new Vector4[CloudCapacity], cloudRadii = new Vector4[CloudCapacity];

        public bool HasMuzzleNear(Vector3 cameraPosition, float distance)
        {
            float radiusSq = distance * distance;
            foreach (var region in regions)
            {
                if (!region.closeView) continue;
                Vector3 muzzle = region.hull != null ? region.hull.transform.TransformPoint(region.muzzleLocal) : region.origin;
                if ((muzzle - cameraPosition).sqrMagnitude < radiusSq) return true;
            }
            return false;
        }

        void ReadSpriteMirrorGroups(ParticleSystem sprites, float seaLevel)
        {
            foreach (var group in spriteMirrorGroups)
            {
                group.shapeWeight = group.opticalWeight = 0f;
                group.alive = 0;
                group.bodyWeight = 0f;
                group.first = group.second = Vector3.zero;
            }
            int active = sprites.particleCount;
            if (mirrorParticles.Length < active) mirrorParticles = new ParticleSystem.Particle[Mathf.NextPowerOfTwo(active)];
            int count = sprites.GetParticles(mirrorParticles);
            Matrix4x4 toWorld = sprites.transform.localToWorldMatrix;
            for (int i = 0; i < count; i++)
            {
                var particle = mirrorParticles[i];
                int groupIndex = (int)(particle.randomSeed >> 16) - 1;
                if ((uint)groupIndex >= (uint)spriteMirrorGroups.Count) continue;
                spriteMirrorGroups[groupIndex].alive++;
                Vector3 position = toWorld.MultiplyPoint3x4(particle.position);
                float age = 1f - particle.remainingLifetime / Mathf.Max(0.001f, particle.startLifetime);
                float opacity = particle.GetCurrentColor(sprites).a / 255f;
                opacity *= Mathf.Pow(1f - Mathf.InverseLerp(0.018f, 1f, age), 2.65f);
                // Match the sprite's lower visibility threshold, with a smooth tail for the silhouette.
                if (opacity <= 0.002f) continue;
                float radius = Mathf.Max(0.1f, particle.GetCurrentSize(sprites) * 0.30f);
                float mature = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.08f, 0.32f, age));
                float shapeRadius = radius * (1f + 0.30f * mature);
                if (position.y + shapeRadius <= seaLevel) continue;
                float opticalWeight = opacity * radius * radius * Smooth((opacity - 0.002f) / 0.006f);
                // Thin outer billows contribute to the cloud's extent without adding brightness.
                float shapeWeight = opticalWeight * Mathf.Lerp(1f, 1f / Mathf.Sqrt(Mathf.Max(0.04f, opacity)), mature);
                var group = spriteMirrorGroups[groupIndex];
                if (group.shapeWeight == 0f) group.origin = position;
                Vector3 offset = position - group.origin;
                group.first += offset * shapeWeight;
                group.second += (Vector3.Scale(offset, offset) + Vector3.one * (shapeRadius * shapeRadius * 0.27f)) * shapeWeight;
                group.shapeWeight += shapeWeight;
                group.opticalWeight += opticalWeight;
                group.bodyWeight += radius * radius;
            }
        }

        /// <summary>
        /// Can this view's water mirror the cloud? The mirrored ray goes on away from the camera, so the cloud lies by the
        /// view's own bearing, however high over the frame it hangs; 30° to spare for the waves, as the ships'.
        /// </summary>
        static bool MayMirror(Camera camera, Vector3 centre, float radius)
        {
            Vector3 f = camera.transform.forward, to = centre - camera.transform.position;
            var ahead = new Vector2(f.x, f.z);
            var flat = new Vector2(to.x, to.z);
            float far = flat.magnitude;
            if (ahead.magnitude < 0.5f || far <= radius * 1.5f) return true;   // steeply down: the sea all round
            float wide = Mathf.Atan(Mathf.Tan(0.5f * camera.fieldOfView * Mathf.Deg2Rad) * camera.aspect / ahead.magnitude) * Mathf.Rad2Deg;
            return Vector2.Angle(flat, ahead) - Mathf.Asin(radius / far) * Mathf.Rad2Deg <= wide + 30f;
        }

        /// <summary>Picks the clouds the water shows, fades them in and out, fills the arrays. Returns how many.</summary>
        int PickClouds(ref Vector3 min, ref Vector3 max)
        {
            var camera = Camera.main;
            float step = Mathf.Min(Time.unscaledTime - cloudsAt, 0.1f) / CloudFade;
            cloudsAt = Time.unscaledTime;
            foreach (var g in cloudOrder)
            {
                Vector3 centre = g.centre;
                var radius = new Vector3(1f / g.inverseRadius.x, 1f / g.inverseRadius.y, 1f / g.inverseRadius.z);
                float widest = Mathf.Max(radius.x, radius.z);
                g.away = camera != null ? (centre - camera.transform.position).magnitude - widest : 0f;
                g.wanted = camera == null || MayMirror(camera, centre, widest);
            }
            cloudOrder.Sort(Nearer);
            int wanted = 0, count = 0;
            foreach (var g in cloudOrder)
            {
                if (g.wanted && ++wanted > CloudsWanted) g.wanted = false;
                float want = g.wanted ? 1f : 0f;
                g.shown = g.shown < 0f ? want : Mathf.MoveTowards(g.shown, want, step);
            }
            for (int leaving = 0; leaving < 2; leaving++)
                foreach (var g in cloudOrder)
                {
                    if (g.wanted == (leaving == 1) || g.shown <= 0f || count == CloudCapacity) continue;
                    cloudCentres[count] = new Vector4(g.centre.x, g.centre.y, g.centre.z, g.centre.w * g.shown);
                    cloudRadii[count++] = g.inverseRadius;
                    Vector3 centre = g.centre, radius = new Vector3(1f / g.inverseRadius.x, 1f / g.inverseRadius.y, 1f / g.inverseRadius.z);
                    min = Vector3.Min(min, centre - radius);
                    max = Vector3.Max(max, centre + radius);
                }
            return count;
        }

        /// <summary>The smoke's clouds for the sea's mirror (OceanMirror.hlsl): each volley's middle and spread, from its live
        /// particles. All of them, however far: thinned by the distance the far ships' clouds lost their mirror (#294).</summary>
        public void PublishMirror(ParticleSystem sprites, float seaLevel, bool enabled)
        {
            cloudOrder.Clear();
            Vector3 min = Vector3.one * float.PositiveInfinity, max = Vector3.one * float.NegativeInfinity;
            if (enabled && sprites != null && sprites.particleCount > 0)
            {
                ReadSpriteMirrorGroups(sprites, seaLevel);
                foreach (var group in spriteMirrorGroups)
                {
                    if (group.opticalWeight < 0.012f) continue;
                    Vector3 mean = group.first / group.shapeWeight;
                    Vector3 variance = group.second / group.shapeWeight - Vector3.Scale(mean, mean);
                    Vector3 radiusWS = new Vector3(Mathf.Sqrt(Mathf.Max(variance.x, 0.04f)), Mathf.Sqrt(Mathf.Max(variance.y, 0.04f)),
                                                  Mathf.Sqrt(Mathf.Max(variance.z, 0.04f))) * 1.9f;
                    Vector3 centre = group.origin + mean;
                    if (centre.y + radiusWS.y <= seaLevel) continue;
                    float strength = Mathf.Min(2.4f, group.opticalWeight * 0.48f / (Mathf.Max(radiusWS.x, radiusWS.z) * radiusWS.y));
                    // thins as its puffs do: their layers add up past the ceiling above for most of a cloud's life, and the
                    // old, half clear smoke was mirrored as solid as the new (the user: 0.2 of it fits the old, 1 the new)
                    strength *= Mathf.Clamp01(group.opticalWeight / Mathf.Max(group.bodyWeight, 1e-4f) / FreshOpacity);
                    group.centre = new Vector4(centre.x, centre.y, centre.z, strength);
                    group.inverseRadius = new Vector4(1f / radiusWS.x, 1f / radiusWS.y, 1f / radiusWS.z, 0f) / CloudReach;
                    group.inverseRadius.w = Mathf.Repeat(group.startedAt * 7.31f + group.section * 3.7f + group.side * 11.9f, 97f);   // its billows' own place in the noise
                    cloudOrder.Add(group);
                }
            }
            int clouds = PickClouds(ref min, ref max);
            Shader.SetGlobalInteger(CloudCountId, clouds);
            Core.PerfTimer.SetValue("powderMirrorRegions", clouds);
            if (clouds == 0) return;
            Shader.SetGlobalVectorArray(CloudCentresId, cloudCentres);
            Shader.SetGlobalVectorArray(CloudRadiiId, cloudRadii);
            Shader.SetGlobalVector(CloudMinId, min);
            Shader.SetGlobalVector(CloudMaxId, max);
        }

        public void Shot(Vector3 muzzle, Vector3 direction, Vector3 shipVelocity, float scale, float length, float frontSpeed,
                         ShipHull hull, bool closeView, float axialScale = 1f)
        {
            if (direction.sqrMagnitude < 0.001f) return;
            Vector3 axis = direction.normalized;
            Agitate(muzzle, axis, length, scale);
            var region = FindRegion(muzzle, axis, hull, closeView);
            if (region == null) return;
            if (parcelCount == Capacity) RemoveThinnest();
            if (!regions.Contains(region)) regions.Add(region);

            float pressure = Mathf.Max(1f, frontSpeed * 0.82f);
            region.parcels.Add(new Parcel
            {
                centre = muzzle + axis * (0.26f * scale),
                axis = axis,
                velocity = shipVelocity * 0.66f,
                extent = new Vector3(0.63f, 0.56f, 0.72f) * scale,
                mass = 26f * scale * scale * scale,
                blast = pressure,
                initialBlast = pressure,
                axialScale = axialScale,
                swirl = 1f,
                seed = (shotCount++ * 0.618034f) % 1f,
            });
            parcelCount++;
        }

        Region FindRegion(Vector3 muzzle, Vector3 axis, ShipHull hull, bool closeView)
        {
            Vector3 flat = Vector3.ProjectOnPlane(axis, Vector3.up).normalized;
            if (flat.sqrMagnitude < 0.5f) flat = Vector3.forward;
            float lateral = hull != null ? Vector3.Dot(hull.transform.right, flat) : 0f;
            float side = Mathf.Abs(lateral) > 0.4f ? Mathf.Sign(lateral) : 0f;
            int section = hull != null ? Mathf.FloorToInt(hull.transform.InverseTransformPoint(muzzle).z / RegionLength) : 0;

            Region closest = null;
            float best = float.PositiveInfinity;
            foreach (var region in regions)
            {
                if (region.hull != hull || region.side != side || region.closeView != closeView
                    || Vector3.Dot(region.forward, flat) < 0.65f) continue;
                float distance = (region.parcels[region.parcels.Count - 1].centre - muzzle).sqrMagnitude;
                if (region.section == section && distance < 625f && region.parcels[0].extent.x < 6.7f) return region;
                if (distance < best) { best = distance; closest = region; }
            }

            if (regions.Count >= MaxRegions) return closest;
            return new Region
            {
                hull = hull, side = side, section = section, origin = muzzle, closeView = closeView,
                muzzleLocal = hull != null ? hull.transform.InverseTransformPoint(muzzle) : Vector3.zero,
                forward = flat, right = Vector3.Cross(Vector3.up, flat),
            };
        }

        void RemoveThinnest()
        {
            int regionIndex = 0, parcelIndex = 0;
            float best = float.PositiveInfinity;
            for (int i = 0; i < regions.Count; i++)
            {
                var parcels = regions[i].parcels;
                for (int j = 0; j < parcels.Count; j++)
                {
                    float optical = OpticalEstimate(parcels[j]);
                    if (optical >= best) continue;
                    best = optical;
                    regionIndex = i;
                    parcelIndex = j;
                }
            }
            var region = regions[regionIndex];
            region.parcels.RemoveAt(parcelIndex);
            if (region.parcels.Count == 0) regions.RemoveAt(regionIndex);
            parcelCount--;
        }

        void Agitate(Vector3 muzzle, Vector3 axis, float length, float scale)
        {
            foreach (var region in regions)
            {
                var parcels = region.parcels;
                for (int i = 0; i < parcels.Count; i++)
                {
                    var parcel = parcels[i];
                    Vector3 offset = parcel.centre - muzzle;
                    float along = Vector3.Dot(offset, axis);
                    float reach = 2.4f * scale + parcel.extent.x * 0.58f;
                    if (along < 0f || along > length + reach) continue;
                    Vector3 outward = offset - axis * Mathf.Min(along, length);
                    float weight = Smooth(1f - outward.magnitude / reach);
                    if (weight <= 0f) continue;
                    parcel.swirl += (1f - Mathf.Min(parcel.swirl, 1f)) * weight * 0.78f;
                    parcel.twist += weight * 0.22f;
                    parcel.velocity += (axis * 1.18f + outward.normalized * 1.22f + Vector3.up * 0.35f) * weight;
                    parcels[i] = parcel;
                }
            }
        }

        public void Advance(Vector3 wind, Vector3 extraWind, float seaLevel, float dt)
        {
            if (parcelCount == 0 || dt <= 0f) return;
            using var timing = Core.PerfTimer.Measure("PowderSmoke");
            float blastDrag = Mathf.Exp(-8.4f * dt);
            float entrain = 1f - Mathf.Exp(-1.65f * dt);
            float swirlDrag = Mathf.Exp(-0.56f * dt);
            float mixing = Mathf.Exp(-0.23f * dt);
            float closeMixing = Mathf.Exp(-0.0325f * dt);
            for (int r = regions.Count - 1; r >= 0; r--)
            {
                var region = regions[r];
                float regionMixing = region.closeView ? closeMixing : mixing;
                // Keep the dispersing close-view parcels longer as their optical depth falls.
                float minOpticalDepth = region.closeView ? 0.00075f : 0.017f;
                for (int i = region.parcels.Count - 1; i >= 0; i--)
                {
                    var p = region.parcels[i];
                    float travel = p.blast * (1f - blastDrag) / 8.4f;
                    float axialTravel = travel * p.axialScale;
                    p.blast *= blastDrag;
                    Vector3 localWind = region.closeView
                        ? wind + extraWind * GunSmokeWindShear.HeightFraction(p.centre.y - seaLevel) : wind;
                    float rise = region.closeView ? GunSmokeWindShear.RiseSpeed(p.centre.y - seaLevel) : 0f;
                    if (!region.closeView) localWind.y += 0.20f + p.swirl * 0.35f;
                    p.velocity = Vector3.Lerp(p.velocity, localWind, entrain);
                    Vector3 step = p.axis * (axialTravel * 0.52f) + (p.velocity + Vector3.up * rise) * dt;
                    p.centre += step;
                    float spread = region.closeView ? 1f + 0.25f * (1f - Mathf.Clamp01(p.swirl)) : 1f;
                    p.extent += new Vector3(travel * 0.163f + dt * spread * 1.62f, travel * 0.132f + dt * 0.72f,
                                            axialTravel * 0.49f + dt * spread * 1.68f);
                    p.twist += travel * 0.56f + p.swirl * dt * 1.9f;
                    p.swirl *= swirlDrag;
                    // Turbulence entrains clear air most strongly while the initial eddies are energetic.
                    p.mass *= regionMixing * Mathf.Exp(-0.70f * p.swirl * dt);
                    p.mass *= DeflectAtHull(region, ref p.centre, step, localWind * dt, seaLevel, p.seed, dt);
                    if (OpticalEstimate(p) < minOpticalDepth)
                    {
                        region.parcels.RemoveAt(i);
                        parcelCount--;
                    }
                    else region.parcels[i] = p;
                }
                if (region.parcels.Count == 0) regions.RemoveAt(r);
            }
            Core.PerfTimer.SetValue("powderVolumes", parcelCount);
            if (parcelCount == 0) Core.PerfTimer.SetValue("powderDrawn", 0);
        }

        static float OpticalEstimate(Parcel p) => p.Peak * Mathf.Max(p.extent.x, Mathf.Max(p.extent.y, p.extent.z));

        static float DeflectAtHull(Region region, ref Vector3 position, Vector3 step, Vector3 windStep, float seaLevel, float seed, float dt)
        {
            var hull = region.hull;
            if (hull == null || !hull.isActiveAndEnabled || region.side == 0f) return 1f;
            Vector3 local = hull.transform.InverseTransformPoint(position);
            float clearance = hull.PowderHullTop - local.y;
            if (clearance <= -7f || local.z <= hull.maskZMin || local.z >= hull.maskZMax) return 1f;
            float along = Mathf.InverseLerp(hull.maskZMin, hull.maskZMax, local.z);
            float slice = along * (ShipHull.Slices - 1);
            int a = Mathf.Min((int)slice, ShipHull.Slices - 2);
            float width = Mathf.Lerp(hull.PowderHalfWidth(a), hull.PowderHalfWidth(a + 1), slice - a);
            float wall = (local.x - hull.centerX) * region.side;
            if (region.closeView)
            {
                float windAcross = hull.transform.InverseTransformVector(windStep).x;
                float down = GunSmokeWindShear.LeeDescent(local.x - hull.centerX, width, windAcross,
                    position.y - seaLevel, -clearance, along, seed * 0.4f);
                position -= Vector3.up * down;
            }
            if (clearance <= 0f) return 1f;
            if (region.closeView && wall < width + GunSmokeWindShear.HullApproach)
            {
                Vector3 lateral = hull.transform.TransformVector(Vector3.right) * region.side;
                float inward = -hull.transform.InverseTransformVector(step).x * region.side;
                float turn = GunSmokeWindShear.HullLift(wall - width, inward, clearance, along);
                float recovery = GunSmokeWindShear.HullRecovery(width - wall, clearance, dt);
                float correction = turn + recovery;
                position += lateral * correction + Vector3.up * (turn * 1.2f + recovery * 0.65f);
                wall += correction;
            }
            float immersion = Smooth((width - wall) / Mathf.Max(0.8f, width * 0.58f));
            float belowDeck = Smooth((hull.PowderHullTop - local.y) / 1.1f);
            return Mathf.Exp(-dt * 9f * immersion * belowDeck);
        }

        static float Smooth(float value)
        {
            float t = Mathf.Clamp01(value);
            return t * t * (3f - 2f * t);
        }

        public void AddLight(Light source, float strength)
        {
            if (parcelCount == 0) return;
            if (lightsFrame != Time.frameCount)
            {
                lights.Clear();
                lightsFrame = Time.frameCount;
            }
            lights.Add(new EmitterLight
            {
                at = source.transform.position,
                color = source.color.linear * (strength * source.intensity),
                range = source.range,
            });
        }

        void OnCamera(ScriptableRenderContext context, Camera camera)
        {
            var gunSmoke = GunSmoke.Instance;
            if (camera == Camera.main && gunSmoke?.HasVolumeDetail == false)
            {
                Core.PerfTimer.SetValue("powderDrawn", 0);
                return;
            }
            if (parcelCount == 0 || Core.Looks.Off || gunSmoke?.ShowPowderSmoke != true
                || camera != Camera.main) return;
            pass.Prepare(camera, regions, lightsFrame == Time.frameCount ? lights : null);
            Core.PerfTimer.SetValue("powderDrawn", pass.Count);
            if (pass.Count > 0)
            {
                drawFrame = Time.frameCount;
                camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(pass);
            }
        }

        sealed class SmokePass : ScriptableRenderPass
        {
            const int Downsample = 2;
            const int GridX = 40, GridY = 24, GridZ = 32; // also in PowderSmokeDensity.compute
            const int HullCount = ShipHull.MaxSmokeHulls;
            static readonly int RectId = Shader.PropertyToID("_PowderRect");
            static readonly int CentreId = Shader.PropertyToID("_PowderCentre");
            static readonly int AxisId = Shader.PropertyToID("_PowderAxis");
            static readonly int GlowId = Shader.PropertyToID("_PowderGlow");
            static readonly int TexId = Shader.PropertyToID("_PowderTex");
            static readonly int SizeId = Shader.PropertyToID("_PowderSize");
            static readonly int HullMatrixId = Shader.PropertyToID("_PowderHullMatrix");
            static readonly int HullBoxId = Shader.PropertyToID("_PowderHullBox");
            static readonly int HullWidthsId = Shader.PropertyToID("_PowderHullWidths");
            static readonly int ExtraId = Shader.PropertyToID("_PowderExtra");
            static readonly int BoundsId = Shader.PropertyToID("_PowderBounds");
            static readonly int DensityId = Shader.PropertyToID("_PowderDensity");
            static readonly int NoiseId = Shader.PropertyToID("_PowderNoise");
            static readonly int ScaleId = Shader.PropertyToID("_PowderAtlasScale");
            static readonly int GridMinId = Shader.PropertyToID("_GridMin");
            static readonly int GridSizeId = Shader.PropertyToID("_GridSize");
            static readonly int ParcelAtId = Shader.PropertyToID("_ParcelAt");
            static readonly int ParcelAxisId = Shader.PropertyToID("_ParcelAxis");
            static readonly int ParcelExtentId = Shader.PropertyToID("_ParcelExtent");
            static readonly int ParcelRollId = Shader.PropertyToID("_ParcelRoll");
            static readonly int DensityTimeId = Shader.PropertyToID("_DensityTime");

            readonly Material material;
            readonly ComputeShader compute;
            readonly int kernel;
            readonly GraphicsFormat gridFormat;
            readonly MaterialPropertyBlock volumes = new MaterialPropertyBlock();
            readonly MaterialPropertyBlock composite = new MaterialPropertyBlock();
            readonly Vector4[] rects = new Vector4[MaxRegions], centres = new Vector4[MaxRegions], axes = new Vector4[MaxRegions],
                glow = new Vector4[MaxRegions], extra = new Vector4[MaxRegions],
                gridMin = new Vector4[MaxRegions], gridSize = new Vector4[MaxRegions];
            readonly Vector4[] parcelAt = new Vector4[Capacity], parcelAxis = new Vector4[Capacity],
                parcelExtent = new Vector4[Capacity], parcelRoll = new Vector4[Capacity];
            readonly Matrix4x4[] hullMatrices = new Matrix4x4[HullCount];
            readonly ShipHull[] hulls = new ShipHull[HullCount];
            readonly Vector4[] hullBoxes = new Vector4[HullCount];
            readonly float[] hullWidths = new float[HullCount * ShipHull.Slices];
            readonly float[] maxHalfWidths = new float[HullCount];
            int hullCount, packed;
            Vector4 bounds;

            public int Count { get; private set; }

            public SmokePass(Material material, ComputeShader compute, Texture3D noise)
            {
                this.material = material;
                this.compute = compute;
                kernel = compute.FindKernel("Density");
                compute.SetTexture(kernel, NoiseId, noise);
                gridFormat = SystemInfo.IsFormatSupported(GraphicsFormat.R16_SFloat, GraphicsFormatUsage.LoadStore)
                    ? GraphicsFormat.R16_SFloat : GraphicsFormat.R32_SFloat;
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing - 1;
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public void Prepare(Camera camera, List<Region> regions, List<EmitterLight> lights)
            {
                Count = packed = 0;
                bounds = new Vector4(1f, 1f, 0f, 0f);
                ReadHulls();
                foreach (var region in regions) PackRegion(camera, region, lights);
                if (Count == 0) return;
                volumes.SetVectorArray(RectId, rects);
                volumes.SetVectorArray(CentreId, centres);
                volumes.SetVectorArray(AxisId, axes);
                volumes.SetVectorArray(GlowId, glow);
                volumes.SetVectorArray(ExtraId, extra);
                volumes.SetMatrixArray(HullMatrixId, hullMatrices);
                volumes.SetVectorArray(HullBoxId, hullBoxes);
                volumes.SetFloatArray(HullWidthsId, hullWidths);
            }

            void PackRegion(Camera camera, Region region, List<EmitterLight> lights)
            {
                int first = packed;
                Vector3 min = Vector3.one * float.PositiveInfinity, max = Vector3.one * float.NegativeInfinity;
                foreach (var p in region.parcels)
                {
                    Vector3 local = region.ToLocalVector(p.centre - region.origin);
                    Vector3 axis = region.ToLocalVector(p.axis);
                    Vector3 upright = Mathf.Abs(axis.y) < 0.95f ? Vector3.up : Vector3.forward;
                    Vector3 right = Vector3.Cross(upright, axis).normalized;
                    Vector3 up = Vector3.Cross(axis, right);
                    Vector3 radius = Abs(right * p.extent.x) + Abs(up * p.extent.y) + Abs(axis * p.extent.z);
                    min = Vector3.Min(min, local - radius);
                    max = Vector3.Max(max, local + radius);
                    float optical = OpticalEstimate(p);
                    float peak = Mathf.Min(12f, p.Peak) * Smooth((optical - 0.017f) / 0.055f);
                    parcelAt[packed] = new Vector4(local.x, local.y, local.z, peak);
                    parcelAxis[packed] = new Vector4(axis.x, axis.y, axis.z, p.seed);
                    parcelExtent[packed] = new Vector4(1f / p.extent.x, 1f / p.extent.y, 1f / p.extent.z, p.blast / p.initialBlast);
                    parcelRoll[packed] = new Vector4(Mathf.Cos(p.twist), Mathf.Sin(p.twist), p.swirl, 0f);
                    packed++;
                }
                Vector3 padding = (max - min) * 0.045f;
                min -= padding;
                max += padding;
                Vector3 size = max - min;
                Vector3 point = (min + max) * 0.5f;
                if (region.closeView)
                {
                    Vector3 cameraLocal = region.ToLocalVector(camera.transform.position - region.origin);
                    Vector3 outside = Vector3.Max(Vector3.zero, Abs(cameraLocal - point) - size * 0.5f);
                    if (outside.sqrMagnitude >= CloseViewRange * CloseViewRange)
                    {
                        packed = first;
                        return;
                    }
                }
                Vector3 centre = region.origin + point.x * region.right + point.y * Vector3.up + point.z * region.forward;
                if (!ScreenRect(camera, centre, region.forward * (size.z * 0.5f), region.right * (size.x * 0.5f),
                                Vector3.up * (size.y * 0.5f), out Vector4 rect))
                {
                    packed = first;
                    return;
                }

                int i = Count++;
                rects[i] = rect;
                bounds = new Vector4(Mathf.Min(bounds.x, rect.x), Mathf.Min(bounds.y, rect.y),
                                     Mathf.Max(bounds.z, rect.z), Mathf.Max(bounds.w, rect.w));
                centres[i] = new Vector4(centre.x, centre.y, centre.z, size.z);
                axes[i] = new Vector4(region.forward.x, 0f, region.forward.z, size.y);
                int nearHull = FindHullNear(centre, size.magnitude * 0.5f, region.hull);
                extra[i] = new Vector4(nearHull, size.x, region.closeView ? CloseViewRange : 0f, 0f);
                gridMin[i] = new Vector4(min.x, min.y, min.z, first);
                gridSize[i] = new Vector4(size.x, size.y, size.z, (region.closeView ? -1 : 1) * (packed - first));
                Vector3 lit = Vector3.zero;
                if (lights != null)
                {
                    foreach (var source in lights)
                    {
                        float distance = (source.at - centre).sqrMagnitude / Mathf.Max(1f, source.range * source.range);
                        float weight = Mathf.Max(0f, 1f - distance);
                        lit += new Vector3(source.color.r, source.color.g, source.color.b) * (weight * weight / (4f + 12f * distance));
                    }
                }
                float side = nearHull >= 0 && hulls[nearHull] == region.hull ? region.side : 0f;
                glow[i] = new Vector4(Mathf.Min(lit.x, 5f), Mathf.Min(lit.y, 5f), Mathf.Min(lit.z, 5f), side);
            }

            static Vector3 Abs(Vector3 p) => new Vector3(Mathf.Abs(p.x), Mathf.Abs(p.y), Mathf.Abs(p.z));

            void ReadHulls()
            {
                hullCount = 0;
                foreach (var hull in ShipHull.ActiveHulls)
                {
                    if (hullCount == HullCount) break;
                    if (hull == null || hull.maskZMax - hull.maskZMin < 0.1f) continue;
                    int h = hullCount++;
                    hulls[h] = hull;
                    hullMatrices[h] = hull.transform.worldToLocalMatrix;
                    hullBoxes[h] = new Vector4(hull.maskZMin, 1f / (hull.maskZMax - hull.maskZMin), hull.PowderHullTop, hull.centerX);
                    maxHalfWidths[h] = 0f;
                    for (int j = 0; j < ShipHull.Slices; j++)
                    {
                        float width = hull.PowderHalfWidth(j);
                        hullWidths[h * ShipHull.Slices + j] = width;
                        maxHalfWidths[h] = Mathf.Max(maxHalfWidths[h], width);
                    }
                }
            }

            int FindHullNear(Vector3 centre, float extent, ShipHull preferred)
            {
                int nearest = -1;
                float best = float.PositiveInfinity;
                for (int h = 0; h < hullCount; h++)
                {
                    Vector3 p = hullMatrices[h].MultiplyPoint3x4(centre);
                    Vector4 box = hullBoxes[h];
                    float beam = Mathf.Abs(p.x - box.w);
                    if (p.y - extent > box.z || p.z + extent < box.x || p.z - extent > box.x + 1f / box.y
                        || beam - extent > maxHalfWidths[h]) continue;
                    if (hulls[h] == preferred) return h;
                    if (beam >= best) continue;
                    best = beam;
                    nearest = h;
                }
                return nearest;
            }

            static bool ScreenRect(Camera camera, Vector3 centre, Vector3 length, Vector3 right, Vector3 up, out Vector4 rect)
            {
                Vector3 forward = camera.transform.forward;
                float depth = Vector3.Dot(forward, centre - camera.transform.position);
                float depthExtent = Mathf.Abs(Vector3.Dot(forward, length))
                    + Mathf.Abs(Vector3.Dot(forward, right)) + Mathf.Abs(Vector3.Dot(forward, up));
                Vector2 min = Vector2.one, max = Vector2.zero;
                rect = default;
                if (depth + depthExtent <= camera.nearClipPlane || depth - depthExtent > camera.farClipPlane) return false;

                Span<Vector3> corners = stackalloc Vector3[8];
                Span<float> depths = stackalloc float[8];
                for (int corner = 0; corner < 8; corner++)
                {
                    var at = centre + ((corner & 1) == 0 ? -length : length)
                        + ((corner & 2) == 0 ? -right : right) + ((corner & 4) == 0 ? -up : up);
                    Vector3 viewport = camera.WorldToViewportPoint(at);
                    corners[corner] = at;
                    depths[corner] = viewport.z;
                    if (viewport.z < camera.nearClipPlane) continue;
                    min = Vector2.Min(min, viewport);
                    max = Vector2.Max(max, viewport);
                }

                if (depth - depthExtent < camera.nearClipPlane)
                {
                    // Clip the twelve edges rather than drawing a full-screen rectangle for every nearby plume.
                    for (int i = 0; i < 8; i++)
                    {
                        for (int bit = 1; bit <= 4; bit <<= 1)
                        {
                            int j = i | bit;
                            if (i == j || (depths[i] >= camera.nearClipPlane) == (depths[j] >= camera.nearClipPlane)) continue;
                            float t = (camera.nearClipPlane - depths[i]) / (depths[j] - depths[i]);
                            Vector2 viewport = camera.WorldToViewportPoint(Vector3.Lerp(corners[i], corners[j], t));
                            min = Vector2.Min(min, viewport);
                            max = Vector2.Max(max, viewport);
                        }
                    }
                }
                rect = new Vector4(Mathf.Clamp01(min.x), Mathf.Clamp01(min.y), Mathf.Clamp01(max.x), Mathf.Clamp01(max.y));
                return rect.x < rect.z && rect.y < rect.w;
            }

            class DensityData
            {
                public SmokePass pass;
                public TextureHandle atlas;
                public int count;
            }

            class PassData
            {
                public Material material;
                public MaterialPropertyBlock props;
                public TextureHandle texture;
                public Vector4 size, bounds;
                public int count;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var resource = frameData.Get<UniversalResourceData>();
                var descriptor = frameData.Get<UniversalCameraData>().cameraTargetDescriptor;
                TextureHandle depth = resource.cameraDepthTexture;
                if (!depth.IsValid() || Count == 0) return;

                var atlas = graph.CreateTexture(new TextureDesc(GridX, GridY)
                {
                    name = "Powder Smoke Density", format = gridFormat, dimension = TextureDimension.Tex3D,
                    slices = GridZ * Count, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
                });
                using (var builder = graph.AddComputePass<DensityData>("Powder Smoke Density", out var data))
                {
                    data.pass = this;
                    data.atlas = atlas;
                    data.count = Count;
                    builder.UseTexture(atlas, AccessFlags.WriteAll);
                    builder.SetRenderFunc((DensityData d, ComputeGraphContext ctx) => d.pass.Stamp(d, ctx));
                }

                int width = Mathf.Max(1, (descriptor.width + Downsample - 1) / Downsample);
                int height = Mathf.Max(1, (descriptor.height + Downsample - 1) / Downsample);
                var density = graph.CreateTexture(new TextureDesc(width, height)
                {
                    name = "Powder Smoke Optical Depth", format = GraphicsFormat.R16G16B16A16_SFloat,
                    filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, clearBuffer = true, clearColor = Color.clear,
                });

                using (var builder = graph.AddRasterRenderPass<PassData>("Powder Smoke Volumes", out var data))
                {
                    data.material = material;
                    data.props = volumes;
                    data.count = Count;
                    data.texture = atlas;
                    builder.UseTexture(atlas);
                    builder.UseTexture(depth);
                    builder.SetRenderAttachment(density, 0, AccessFlags.ReadWrite);
                    builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
                    {
                        d.props.SetTexture(DensityId, d.texture);
                        d.props.SetVector(ScaleId, new Vector4(1f / d.count, 0.5f / GridZ, 0f, 0f));
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, 0, MeshTopology.Triangles, 6, d.count, d.props);
                    });
                }

                using (var builder = graph.AddRasterRenderPass<PassData>("Powder Smoke Composite", out var data))
                {
                    data.material = material;
                    data.props = composite;
                    data.texture = density;
                    data.size = new Vector4(width, height, 1f / width, 1f / height);
                    float dx = 2f / width, dy = 2f / height;
                    data.bounds = new Vector4(Mathf.Max(0f, bounds.x - dx), Mathf.Max(0f, bounds.y - dy),
                                              Mathf.Min(1f, bounds.z + dx), Mathf.Min(1f, bounds.w + dy));
                    builder.UseTexture(depth);
                    builder.UseTexture(density);
                    builder.SetRenderAttachment(resource.activeColorTexture, 0, AccessFlags.ReadWrite);
                    builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
                    {
                        d.props.SetTexture(TexId, d.texture);
                        d.props.SetVector(SizeId, d.size);
                        d.props.SetVector(BoundsId, d.bounds);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, 1, MeshTopology.Triangles, 6, 1, d.props);
                    });
                }
            }

            void Stamp(DensityData data, ComputeGraphContext ctx)
            {
                var cmd = ctx.cmd;
                cmd.SetComputeTextureParam(compute, kernel, DensityId, data.atlas);
                cmd.SetComputeVectorArrayParam(compute, GridMinId, gridMin);
                cmd.SetComputeVectorArrayParam(compute, GridSizeId, gridSize);
                cmd.SetComputeVectorArrayParam(compute, ParcelAtId, parcelAt);
                cmd.SetComputeVectorArrayParam(compute, ParcelAxisId, parcelAxis);
                cmd.SetComputeVectorArrayParam(compute, ParcelExtentId, parcelExtent);
                cmd.SetComputeVectorArrayParam(compute, ParcelRollId, parcelRoll);
                cmd.SetComputeFloatParam(compute, DensityTimeId, Time.time);
                cmd.DispatchCompute(compute, kernel, GridX / 8, GridY / 4, GridZ / 4 * data.count);
            }
        }
    }
}
