using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Simplified hull shape of a ship in its local space (measured from the mesh in the editor).
    /// Used by buoyancy and to hide the ocean surface inside the hull.
    /// Local axes: +Y up, ship length along Z, beam along X.
    /// </summary>
    [ExecuteAlways]
    public class ShipHull : MonoBehaviour
    {
        public const int Slices = 16;
        /// <summary>Mask width levels: keel, half draft, waterline, deck.</summary>
        public const int Levels = 4;

        [Tooltip("Hull centerline offset along X (local)")]
        public float centerX;
        [Tooltip("Underwater hull extent along local Z")]
        public float zMin = -20f, zMax = 20f;
        [Tooltip("Lowest point of the keel (local Y)")]
        public float keelY = -4f;
        [Tooltip("Design waterline (local Y)")]
        public float waterlineY = -1f;
        [Tooltip("Main deck height (local Y). Water above this is not hidden")]
        public float deckY = 0.2f;
        [Tooltip("Half-width of the hull at the waterline, per slice from zMin to zMax")]
        public float[] halfWidths = new float[Slices];

        [Header("Ocean mask")]
        [Tooltip("Hide the ocean surface inside the hull")]
        public bool maskOcean = true;
        [Tooltip("Mask extent along Z (whole hull, including parts above the waterline)")]
        public float maskZMin = -22f, maskZMax = 22f;
        [Tooltip("Water is hidden inside the hull up to this height (local Y), above the bulwarks")]
        public float maskTopY = 6f;
        [Tooltip("Hull half-width per slice (maskZMin..maskZMax) and level (keel, half draft, waterline, deck): index = slice * Levels + level")]
        public float[] maskHalfWidths = new float[Slices * Levels];
        [Tooltip("Shrinks the mask so no gap appears along the hull side")]
        public float maskInset = 0.1f;

        public float Length => zMax - zMin;
        public float Draft => waterlineY - keelY;

        static readonly int MatrixId = Shader.PropertyToID("_OceanHullWorldToLocal");
        static readonly int ParamsId = Shader.PropertyToID("_OceanHullParams");
        static readonly int Params2Id = Shader.PropertyToID("_OceanHullParams2");
        static readonly int WidthsId = Shader.PropertyToID("_OceanHullWidths64");
        static readonly float[] widthBuffer = new float[Slices * Levels];

        public float HalfWidthAt(float z)
        {
            if (halfWidths == null || halfWidths.Length != Slices) return 0f;
            float t = Mathf.Clamp01((z - zMin) / Mathf.Max(Length, 0.01f)) * (Slices - 1);
            int i = Mathf.Min((int)t, Slices - 2);
            return Mathf.Lerp(halfWidths[i], halfWidths[i + 1], t - i);
        }

        void OnEnable() => Push();
        void LateUpdate() => Push();

        void OnDisable()
        {
            Shader.SetGlobalVector(Params2Id, Vector4.zero);
        }

        void Push()
        {
            if (maskHalfWidths == null || maskHalfWidths.Length != Slices * Levels) return;
            for (int i = 0; i < widthBuffer.Length; i++) widthBuffer[i] = Mathf.Max(0f, maskHalfWidths[i] - maskInset);
            Shader.SetGlobalMatrix(MatrixId, transform.worldToLocalMatrix);
            Shader.SetGlobalVector(ParamsId, new Vector4(maskZMin, maskZMax, keelY - 1f, maskTopY));
            Shader.SetGlobalVector(Params2Id, new Vector4(maskOcean && enabled ? 1f : 0f, centerX, waterlineY, deckY));
            Shader.SetGlobalFloatArray(WidthsId, widthBuffer);
        }
    }
}
