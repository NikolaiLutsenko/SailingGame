using UnityEngine;

namespace SailingGame.Ocean
{
    /// <summary>
    /// #294: the picked values of the sea's mirror buffer (SeaMirrorPass, OceanMirror.hlsl). Fields, not constants: PerfSweep
    /// measures the price of each one by changing it for a while.
    /// </summary>
    static class SeaMirrorTuning
    {
        static readonly int DetailId = Shader.PropertyToID("_SeaMirrorDetail"), SmokeId = Shader.PropertyToID("_MirrorSmokeLook");
        static readonly int NearIslandModelsId = Shader.PropertyToID("_NearIslandMirrorModels");
        internal static bool NearIslandModels { get; private set; }

        internal static void SetNearIslandModels(bool enabled)
        {
            NearIslandModels = enabled;
            Shader.SetGlobalFloat(NearIslandModelsId, enabled ? 1f : 0f);
        }

        /// <summary>The buffer off: the sea mirrors the sky alone (for a measure).</summary>
        public static bool On = true;
        /// <summary>Steadied by the last frame's buffer.</summary>
        public static bool Steady = true;
        /// <summary>One ray for so many pixels a side.</summary>
        public static int Divisor = 3;
        /// <summary>The buffer's mesh of the sea: every such vertex of the sea's own, each way.</summary>
        public static int MeshStep = 3;
        /// <summary>x: the finest mip of the islands' pyramid looked at, y: steps through it at most, z: steps through a ship.
        /// The user's by eye, 2026-12-22: with 24 steps the island's mirror had gaps, from mip 4 on parts of it went missing.</summary>
        static Vector4 detail = new Vector4(3f, 42f, 4f, 0f);
        /// <summary>x: the smoke's light seen from above (×), w: seen low over the water (×), y: how thick it is (×), z: how calm its normal (0 = every ripple).</summary>
        static readonly Vector4 smoke = new Vector4(1.2f, 1f, 0.3f, 0.8f);   // the user's, 2026-12-22

        public static float Detail(int i) => detail[i];
        public static void SetDetail(int i, float value) { detail[i] = Mathf.Round(value); Push(); }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Start()
        {
            SetNearIslandModels(System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-nearIslandMirrorModels") >= 0);
            Push();
        }

        static void Push()
        {
            Shader.SetGlobalVector(DetailId, detail);
            Shader.SetGlobalVector(SmokeId, smoke);
        }
    }
}
