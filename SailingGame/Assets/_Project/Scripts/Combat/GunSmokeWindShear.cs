using Unity.Burst;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.ParticleSystemJobs;
using SailingGame.Ship;

namespace SailingGame.Combat
{
    [RequireComponent(typeof(ParticleSystem))]
    sealed class GunSmokeWindShear : MonoBehaviour
    {
        const float FullSpeedHeight = 30f;
        internal const float HullApproach = 3.5f;
        ParticleSystem system;
        internal Vector3 ExtraWind;
        internal Vector3 SurfaceWind;
        internal float LocalSeaLevel;
        internal Vector3 Up;
        FixedList512Bytes<Hull> hulls;

        struct Hull
        {
            public float3x4 ToHull;
            public float3 Outward;
            public float4 Bounds;
            public float4 WidthA, WidthB;

            public float Width(int slice) => slice < 4 ? WidthA[slice] : WidthB[slice - 4];
        }

        void Awake() => system = GetComponent<ParticleSystem>();

        internal void ReadHulls()
        {
            hulls.Clear();
            foreach (var hull in ShipHull.ActiveHulls)
            {
                if (hulls.Length == ShipHull.MaxMaskedHulls) break;
                if (hull == null || !hull.isActiveAndEnabled || hull.maskZMax <= hull.maskZMin) continue;
                Matrix4x4 map = hull.transform.worldToLocalMatrix * transform.localToWorldMatrix;
                var sample = new Hull
                {
                    ToHull = new float3x4((Vector3)map.GetColumn(0), (Vector3)map.GetColumn(1),
                        (Vector3)map.GetColumn(2), (Vector3)map.GetColumn(3)),
                    Outward = transform.InverseTransformVector(hull.transform.TransformVector(Vector3.right)),
                    Bounds = new float4(hull.maskZMin, 1f / (hull.maskZMax - hull.maskZMin), hull.PowderHullTop, hull.centerX),
                    WidthA = new float4(hull.PowderHalfWidth(0), hull.PowderHalfWidth(2), hull.PowderHalfWidth(4), hull.PowderHalfWidth(6)),
                    WidthB = new float4(hull.PowderHalfWidth(9), hull.PowderHalfWidth(11), hull.PowderHalfWidth(13), hull.PowderHalfWidth(15)),
                };
                hulls.Add(sample);
            }
        }

        void OnParticleUpdateJobScheduled()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            new DriftJob { Drift = ExtraWind * dt, SurfaceStep = SurfaceWind * dt,
                Up = Up, SeaLevel = LocalSeaLevel, Hulls = hulls, Dt = dt, Elapsed = Time.time }.Schedule(system, 128);
        }

        internal static float HeightFraction(float height) => math.saturate(height / FullSpeedHeight);

        // From the gun deck this adds about 30 m in 15 s, then tapers out above the low plume.
        internal static float RiseSpeed(float height) => 2.14f * (1f - math.smoothstep(28f, 42f, height));

        internal static float HullLift(float wallDistance, float inward, float deckClearance, float along)
        {
            float nearWall = 1f - math.smoothstep(0f, HullApproach, wallDistance);
            float belowDeck = math.smoothstep(0f, 2f, deckClearance);
            float awayFromEnds = math.smoothstep(0f, 0.06f, math.min(along, 1f - along));
            return math.max(inward, 0f) * nearWall * belowDeck * awayFromEnds;
        }

        internal static float HullRecovery(float penetration, float deckClearance, float dt) =>
            math.max(penetration, 0f) * (1f - math.exp(-5f * dt)) * math.smoothstep(0f, 2f, deckClearance);

        internal static float LeeDescent(float across, float width, float windStep, float aboveWater, float aboveDeck, float along, float variation)
        {
            float behindSide = across * math.sign(windStep) - width;
            float wake = math.smoothstep(0.8f, 4f, behindSide) * (1f - math.smoothstep(8f, 18f, behindSide));
            float height = math.smoothstep(0.8f, 3f, aboveWater) * (1f - math.smoothstep(2f, 7f, aboveDeck));
            float ends = math.smoothstep(0f, 0.12f, math.min(along, 1f - along));
            return math.abs(windStep) * wake * height * ends * variation;
        }

        [BurstCompile]
        struct DriftJob : IJobParticleSystemParallelFor
        {
            public float3 Drift, SurfaceStep, Up;
            public float SeaLevel, Dt, Elapsed;
            public FixedList512Bytes<Hull> Hulls;

            public void Execute(ParticleSystemJobData data, int index)
            {
                var positions = data.positions;
                var x = positions.x;
                var y = positions.y;
                var z = positions.z;
                float3 pos = new float3(x[index], y[index], z[index]);
                float height = pos.y - SeaLevel;
                float3 shear = Drift * HeightFraction(height);
                float3 rise = Up * (RiseSpeed(height) * Dt);
                float3 plume = shear + rise;
                float age = data.aliveTimePercent[index];
                float spread = math.smoothstep(0.045f, 0.20f, age) * (1f - math.smoothstep(0.52f, 0.84f, age));
                if (spread > 0f)
                {
                    // Broad cross-currents in the moving air bend groups of billows together.
                    // Different wavelengths and periods make the plume change shape as it drifts.
                    float acrossX = math.sin(pos.z * 0.089f + height * 0.055f + Elapsed * 0.23f);
                    float acrossZ = math.sin(pos.x * 0.071f - height * 0.042f - Elapsed * 0.17f);
                    plume += new float3(acrossX, 0f, acrossZ) * (5.2f * spread * Dt);
                }
                pos += plume;
                var velocities = data.velocities;
                float3 travel = plume + SurfaceStep + Dt * new float3(velocities.x[index], velocities.y[index], velocities.z[index]);
                foreach (var hull in Hulls)
                {
                    float3 current = math.mul(hull.ToHull, new float4(pos, 1f));
                    float along = (current.z - hull.Bounds.x) * hull.Bounds.y;
                    float clearance = hull.Bounds.z - current.y;
                    if (along <= 0f || along >= 1f || clearance <= -7f) continue;
                    float slice = along * 7f;
                    int lo = math.min((int)slice, 6);
                    float width = math.lerp(hull.Width(lo), hull.Width(lo + 1), slice - lo);
                    float across = current.x - hull.Bounds.w;
                    float windAcross = math.mul(hull.ToHull, new float4(shear + SurfaceStep, 0f)).x;
                    float variation = (data.randomSeeds[index] & 255u) * (0.4f / 255f);
                    pos -= Up * LeeDescent(across, width, windAcross, pos.y - SeaLevel, -clearance, along, variation);
                    if (clearance <= 0f) continue;
                    if (math.abs(across) >= width + HullApproach) continue;
                    float acrossTravel = math.mul(hull.ToHull, new float4(travel, 0f)).x;
                    float comingFrom = across - acrossTravel;
                    float side = comingFrom < 0f ? -1f : 1f;
                    float wallDistance = side * across - width;
                    float turn = HullLift(wallDistance, -side * acrossTravel, clearance, along);
                    float recovery = HullRecovery(-wallDistance, clearance, Dt);
                    float acrossCorrection = math.max(turn + recovery, -side * across);
                    pos += hull.Outward * (side * acrossCorrection) + Up * (turn * 1.2f + recovery * 0.65f);
                }
                x[index] = pos.x;
                y[index] = pos.y;
                z[index] = pos.z;
            }
        }
    }
}
