using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.ParticleSystemJobs;

namespace SailingGame.Combat
{
    [RequireComponent(typeof(ParticleSystem))]
    sealed class GunSmokeWindShear : MonoBehaviour
    {
        const float FullSpeedHeight = 30f;
        ParticleSystem system;
        internal Vector3 ExtraWind;
        internal float LocalSeaLevel;

        void Awake() => system = GetComponent<ParticleSystem>();

        void OnParticleUpdateJobScheduled()
        {
            if (ExtraWind.sqrMagnitude == 0f || Time.deltaTime <= 0f) return;
            new DriftJob { Drift = ExtraWind * Time.deltaTime, SeaLevel = LocalSeaLevel }.Schedule(system, 128);
        }

        internal static float HeightFraction(float height) => math.saturate(height / FullSpeedHeight);

        [BurstCompile]
        struct DriftJob : IJobParticleSystemParallelFor
        {
            public Vector3 Drift;
            public float SeaLevel;

            public void Execute(ParticleSystemJobData data, int index)
            {
                var positions = data.positions;
                var x = positions.x;
                var z = positions.z;
                float height = HeightFraction(positions.y[index] - SeaLevel);
                x[index] += Drift.x * height;
                z[index] += Drift.z * height;
            }
        }
    }
}
