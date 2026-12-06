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
        [Tooltip("+1 if the bow is toward local +Z, -1 if toward -Z")]
        public float bowSign = 1f;

        [Header("Ocean mask")]
        [Tooltip("Hide the ocean surface inside the hull")]
        public bool maskOcean = true;
        [Tooltip("Mask extent along Z (whole hull, including parts above the waterline)")]
        public float maskZMin = -22f, maskZMax = 22f;
        [Tooltip("Water is hidden inside the hull up to this height (local Y), above the bulwarks")]
        public float maskTopY = 6f;
        [Tooltip("Hull half-width per slice (maskZMin..maskZMax) and level (keel, half draft, waterline, deck): index = slice * Levels + level")]
        public float[] maskHalfWidths = new float[Slices * Levels];
        [Header("Wave shelter")]
        [Tooltip("How much short waves are damped inside and downwind of the hull (0 = not at all)")]
        [Range(0f, 1f)] public float shelterStrength = 0.75f;
        [Tooltip("How far downwind the calm zone reaches, meters")]
        public float shelterLength = 70f;
        [Tooltip("The shelter is for a ship at rest: it fades out between these speeds (m/s); under way the trail (ShipTrail) takes over")]
        public Vector2 shelterFadeSpeed = new Vector2(1f, 4f);

        /// <summary>Shelter strength right now (fades out as the ship gets under way).</summary>
        public float EffectiveShelter { get; private set; }
        Rigidbody body;

        [Tooltip("Shrinks the mask so no gap appears along the hull side")]
        public float maskInset = 0.1f;

        public float Length => zMax - zMin;
        public float Draft => waterlineY - keelY;

        static readonly int MatrixId = Shader.PropertyToID("_OceanHullWorldToLocal");
        static readonly int ParamsId = Shader.PropertyToID("_OceanHullParams");
        static readonly int Params2Id = Shader.PropertyToID("_OceanHullParams2");
        static readonly int WidthsId = Shader.PropertyToID("_OceanHullWidths64");
        static readonly int ShipCenterId = Shader.PropertyToID("_OceanShipCenter");
        static readonly int ShipAxisId = Shader.PropertyToID("_OceanShipAxis");
        static readonly int ShipSizeId = Shader.PropertyToID("_OceanShipSize");
        static readonly float[] widthBuffer = new float[Slices * Levels];

        /// <summary>
        /// CPU copy of OceanShelter() in OceanCommon.hlsl: 1 = open water, lower = short waves damped by this hull.
        /// </summary>
        public float ShelterAt(Vector2 xz, Vector3 windDir)
        {
            if (!enabled) return 1f;
            float beam = 0f;
            if (halfWidths != null) foreach (float hw in halfWidths) beam = Mathf.Max(beam, hw * 2f);
            Vector3 c3 = transform.TransformPoint(new Vector3(centerX, waterlineY, (zMin + zMax) * 0.5f));
            var w = new Vector2(windDir.x, windDir.z).normalized;
            var across = new Vector2(-w.y, w.x);
            var rel = xz - new Vector2(c3.x, c3.z);
            float u = Vector2.Dot(rel, w), v = Vector2.Dot(rel, across);
            Vector3 f = transform.forward;
            var ax = new Vector2(f.x, f.z).normalized;
            float s = Mathf.Abs(Vector2.Dot(ax, across)), c = Mathf.Abs(Vector2.Dot(ax, w));
            float halfV = s * Length * 0.5f + c * beam * 0.5f;
            float halfU = c * Length * 0.5f + s * beam * 0.5f;

            float Smooth(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }
            float side = 1f - Smooth(halfV * 0.55f, halfV * 1.15f, Mathf.Abs(v));
            float start = Smooth(-halfU * 0.6f, halfU * 0.1f, u);
            float fade = Mathf.Exp(-Mathf.Max(0f, u - halfU * 0.1f) / Mathf.Max(shelterLength, 1f));
            float spread = 1f - Smooth(halfV * 0.55f + u * 0.15f, halfV * 1.15f + u * 0.3f, Mathf.Abs(v));
            float shelter = Mathf.Max(side, u >= 0f ? spread : 0f) * start * fade;
            return 1f - EffectiveShelter * Mathf.Clamp01(shelter);
        }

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
            Shader.SetGlobalVector(ShipCenterId, Vector4.zero);
        }

        void Push()
        {
            if (maskHalfWidths == null || maskHalfWidths.Length != Slices * Levels) return;
            for (int i = 0; i < widthBuffer.Length; i++) widthBuffer[i] = Mathf.Max(0f, maskHalfWidths[i] - maskInset);
            Shader.SetGlobalMatrix(MatrixId, transform.worldToLocalMatrix);
            Shader.SetGlobalVector(ParamsId, new Vector4(maskZMin, maskZMax, keelY - 1f, maskTopY));
            Shader.SetGlobalVector(Params2Id, new Vector4(maskOcean && enabled ? 1f : 0f, centerX, waterlineY, deckY));
            Shader.SetGlobalFloatArray(WidthsId, widthBuffer);

            float beam = 0f;
            if (halfWidths != null) foreach (float w in halfWidths) beam = Mathf.Max(beam, w * 2f);
            Vector3 c = transform.TransformPoint(new Vector3(centerX, waterlineY, (zMin + zMax) * 0.5f));
            Vector3 f = transform.forward;
            var axis = new Vector2(f.x, f.z);
            axis = axis.sqrMagnitude > 1e-6f ? axis.normalized : Vector2.up;
            Shader.SetGlobalVector(ShipCenterId, new Vector4(c.x, c.z, enabled ? 1f : 0f, 0f));
            Shader.SetGlobalVector(ShipAxisId, new Vector4(axis.x, axis.y, 0f, 0f));
            if (body == null) body = GetComponent<Rigidbody>();
            Vector3 vel = body != null ? body.linearVelocity : Vector3.zero;
            vel.y = 0f;
            float underWay = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(shelterFadeSpeed.x, shelterFadeSpeed.y, vel.magnitude));
            EffectiveShelter = shelterStrength * (1f - underWay);
            Shader.SetGlobalVector(ShipSizeId, new Vector4(Length, beam, EffectiveShelter, shelterLength));
        }
    }
}
