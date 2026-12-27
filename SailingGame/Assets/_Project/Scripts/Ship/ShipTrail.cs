using SailingGame.Ocean;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// The ship's trail along its path: a world-aligned map (~500 m) that the stern paints calm water and foam into.
    /// The trail slowly widens and fades, and curves wherever the ship turned. The ocean shader reads it:
    /// short waves are damped in the trail and foam is drawn over it.
    /// </summary>
    [RequireComponent(typeof(ShipHull))]
    public class ShipTrail : MonoBehaviour
    {
        public ComputeShader compute;

        [Header("Grid")]
        [Tooltip("Cells per side")]
        public int resolution = 1024;
        [Tooltip("Cell size, m")]
        public float cellSize = 0.5f;
        [Tooltip("How far ahead of the trail the grid is centred, so most of it lies astern, m")]
        public float lookBehind = 128f;

        [Header("Trail")]
        [Tooltip("Seconds for the calm water to fade (to ~37%)")]
        public float calmLifetime = 30f;
        [Tooltip("Seconds for the foam to fade (to ~37%)")]
        public float foamLifetime = 5f;
        [Tooltip("How fast the trail spreads sideways, m²/s")]
        public float spread = 1.5f;
        [Tooltip("Ship speed (m/s) at which the trail is fully calm")]
        public float calmFullSpeed = 4f;
        [Tooltip("Ship speed range (m/s): foam starts at x, full at y")]
        public Vector2 foamSpeed = new Vector2(1.5f, 9f);
        [Range(0f, 1f)] public float foamAmount = 0.15f;
        [Tooltip("Part of the hull length, from the stern, that paints the trail")]
        [Range(0.1f, 1f)] public float sternZone = 0.35f;
        [Tooltip("How much short waves are damped in the trail (0 = not at all)")]
        [Range(0f, 1f)] public float calmStrength = 0.6f;

        static readonly int TrailTexId = Shader.PropertyToID("_ShipTrailTex");
        static readonly int TrailParamsId = Shader.PropertyToID("_ShipTrailParams");
        static readonly int TrailCalmId = Shader.PropertyToID("_ShipTrailCalm");

        ShipHull hull;
        Rigidbody body;
        RenderTexture a, b;
        int kernel;
        Vector2Int originCell;
        bool hasOrigin;
        readonly Vector4[] widths = new Vector4[4];

        void OnEnable()
        {
            hull = GetComponent<ShipHull>();
            body = GetComponent<Rigidbody>();
            if (SailingGame.Core.Looks.Off) { enabled = false; return; }   // the arena draws nothing and may run without a graphics card (M20.8)
            if (compute == null)
            {
                Debug.LogWarning($"{name}: ShipTrail has no compute shader assigned.", this);
                enabled = false;
                return;
            }
            kernel = compute.FindKernel("Step");
            a = CreateRT();
            b = CreateRT();
            hasOrigin = false;
            World.SceneZero.Moved += Carry;
        }

        /// <summary>The scene's zero has moved by whole cells: the grid stays under her.</summary>
        void Carry(Vector3 by)
        {
            if (!hasOrigin) return;
            originCell += new Vector2Int(Mathf.RoundToInt(by.x / cellSize), Mathf.RoundToInt(by.z / cellSize));
            Shader.SetGlobalVector(TrailParamsId, new Vector4(originCell.x * cellSize, originCell.y * cellSize, 1f / (resolution * cellSize), 1f));
        }

        void OnDisable()
        {
            World.SceneZero.Moved -= Carry;
            Shader.SetGlobalVector(TrailParamsId, Vector4.zero);
            if (a != null) { a.Release(); Destroy(a); a = null; }
            if (b != null) { b.Release(); Destroy(b); b = null; }
        }

        RenderTexture CreateRT()
        {
            var rt = new RenderTexture(resolution, resolution, 0, RenderTextureFormat.RGFloat, RenderTextureReadWrite.Linear)
            {
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
            };
            rt.Create();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            GL.Clear(false, true, Color.clear);
            RenderTexture.active = prev;
            return rt;
        }

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Trail");
            float dt = Time.deltaTime;
            if (dt <= 0f || a == null) return;
            float seaLevel = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;

            Vector3 vel = body != null ? body.linearVelocity : Vector3.zero;
            vel.y = 0f;
            float speed = vel.magnitude;

            // Grid centred a bit astern of the ship (that's where the trail is), snapped to whole cells
            Vector3 c = hull.transform.TransformPoint(new Vector3(hull.centerX, hull.waterlineY, (hull.zMin + hull.zMax) * 0.5f));
            if (speed > 0.1f) c -= vel / speed * (lookBehind * Mathf.Clamp01(speed / 5f));
            var newOrigin = new Vector2Int(Mathf.RoundToInt(c.x / cellSize) - resolution / 2, Mathf.RoundToInt(c.z / cellSize) - resolution / 2);
            Vector2Int shift = hasOrigin ? newOrigin - originCell : Vector2Int.zero;
            originCell = newOrigin;
            hasOrigin = true;
            var origin = new Vector2(originCell.x * cellSize, originCell.y * cellSize);

            float maxHalf = 0f;
            for (int i = 0; i < 4; i++)
            {
                float W(int s) => hull.halfWidths != null && s < hull.halfWidths.Length ? hull.halfWidths[s] : 0f;
                widths[i] = new Vector4(W(i * 4), W(i * 4 + 1), W(i * 4 + 2), W(i * 4 + 3));
                maxHalf = Mathf.Max(maxHalf, widths[i].x, widths[i].y, widths[i].z, widths[i].w);
            }

            float calm = Mathf.Clamp01(speed / Mathf.Max(calmFullSpeed, 0.1f));
            float foam = foamAmount * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(foamSpeed.x, foamSpeed.y, speed));

            compute.SetInt("_Res", resolution);
            compute.SetInts("_Shift", shift.x, shift.y);
            compute.SetVector("_Origin", origin);
            compute.SetFloat("_CellSize", cellSize);
            compute.SetFloat("_SeaLevel", seaLevel);
            compute.SetFloat("_CalmDecay", dt / Mathf.Max(calmLifetime, 0.1f));
            compute.SetFloat("_FoamDecay", dt / Mathf.Max(foamLifetime, 0.1f));
            compute.SetFloat("_Diffusion", Mathf.Min(spread * dt / (cellSize * cellSize), 0.24f));
            compute.SetMatrix("_WorldToHull", hull.transform.worldToLocalMatrix);
            compute.SetVector("_Hull", new Vector4(hull.zMin, hull.zMax, hull.centerX, hull.bowSign));
            compute.SetVectorArray("_HullWidths", widths);
            compute.SetVector("_Stamp", new Vector4(calm, foam, maxHalf * 0.4f, sternZone));
            compute.SetTexture(kernel, "_Prev", a);
            compute.SetTexture(kernel, "_Out", b);
            int groups = Mathf.CeilToInt(resolution / 8f);
            compute.Dispatch(kernel, groups, groups, 1);
            (a, b) = (b, a);

            Shader.SetGlobalTexture(TrailTexId, a);
            Shader.SetGlobalVector(TrailParamsId, new Vector4(origin.x, origin.y, 1f / (resolution * cellSize), 1f));
            Shader.SetGlobalFloat(TrailCalmId, calmStrength);
        }
    }
}
