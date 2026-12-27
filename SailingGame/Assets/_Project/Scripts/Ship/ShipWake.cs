using System.Collections.Generic;
using SailingGame.Ocean;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Ship
{
    /// <summary>
    /// Dynamic waves around the ship: a deep-water wave simulation in the frequency domain (eWave) on a grid that follows the hull.
    /// The hull pushes water away (bow wave, stern trough, rings when it heaves and rolls) and reflects waves.
    /// The ocean shader adds the result on top of the FFT ocean.
    /// </summary>
    [RequireComponent(typeof(ShipHull))]
    public class ShipWake : MonoBehaviour
    {
        public ComputeShader compute;

        [Header("Grid (512 x 512 cells)")]
        [Tooltip("Cell size, meters")]
        public float cellSize = 0.25f;

        [Header("Waves")]
        [Tooltip("How fast the ship's own waves die out, 1/s")]
        public float damping = 0.07f;
        [Tooltip("How strongly the hull pushes the water")]
        public float sourceStrength = 0.9f;
        [Tooltip("Width of the band around the hull where displaced water appears, meters")]
        public float ringWidth = 1.5f;
        [Tooltip("Gravity for the ship's waves = real gravity × this. Ships run faster than real (SailPolar.gameSpeedMultiplier), " +
                 "which would stretch the wake waves (length grows with speed²) far beyond the grid. Use the multiplier squared " +
                 "so the V-shaped wake looks like a real ship's at real speed")]
        public float gravityScale = 1f;
        [Tooltip("Waves this short (m) die at shortWaveDamp per second; shorter ones faster (∝ 1/length²)")]
        public float shortWaveLength = 1.5f;
        [Tooltip("Decay of the short waves, 1/s at shortWaveLength")]
        public float shortWaveDamp = 2f;
        [Tooltip("The stern leaves a weaker hole than the bow pushes (the turbulent wake fills it): 1 = same, 0 = none")]
        [Range(0f, 1f)] public float sternSink = 0.5f;
        [Tooltip("Under way the grid moves astern by up to this much, so more of the wake fits in it, meters")]
        public float lookBehind = 32f;

        [Header("Foam")]
        public float foamLifetime = 4f;
        public float foamAmount = 1f;

        [Header("Debug")]
        [Tooltip("Writes wave statistics to the console every 2 seconds")]
        public bool logStats = false;
        float nextStats;
        bool statsPending;

        const float StepRate = 60f;
        const int resolution = 512; // fixed by the FFT in ShipWake.compute
        const int MaxProbes = 64;
        const int MaxImpulses = 32;
        const float BlastHeightScale = 0.8f;
        const float BlastOverlapCeiling = 1.1f; // relative to the configured single-shot height
        const float BlastOverlapTime = 2f; // seconds
        const float BlastOverlapRange = 3f; // wavelengths

        static readonly int WakeTexId = Shader.PropertyToID("_ShipWakeTex");
        static readonly int WakeParamsId = Shader.PropertyToID("_ShipWakeParams");
        static readonly int WakeTexelId = Shader.PropertyToID("_ShipWakeTexel");

        ShipHull hull;
        Rigidbody body;
        RenderTexture stateA, stateB, hullA, hullB, hullDelta, fieldF, fieldG;
        ComputeBuffer probePosBuffer, probeOutBuffer, impulseBuffer;
        readonly Vector4[] impulses = new Vector4[MaxImpulses * 2];
        readonly Queue<(Vector2 position, float time, float height)> recentBlasts = new(64);
        int impulseCount;
        int kHull, kRows, kCols, kPropagate, kApply, kProbe;
        Vector2Int originCell;
        bool hasOrigin, hullValid;
        float accumulator;
        readonly Vector4[] widthVectors = new Vector4[4];

        Vector2[] probePositions;
        int probeCount;
        readonly Vector2[] probeResults = new Vector2[MaxProbes];
        bool probeReadPending;

        /// <summary>Height (x) and vertical speed (y) of the ship's waves at the probes set with SetProbes (a frame or two late).</summary>
        public Vector2 GetProbe(int i) => i < MaxProbes ? probeResults[i] : Vector2.zero;

        /// <summary>
        /// Starts a ring of waves running out from a muzzle blast: a few crests of
        /// <paramref name="wavelength"/> m and <paramref name="height"/> m that already travel outward (height and water motion
        /// of a real travelling wave). <paramref name="bias"/> 0 = the same all round, 1 = almost only toward
        /// <paramref name="direction"/> (horizontal). Points outside the grid are ignored.
        /// </summary>
        public void AddBlastWave(Vector3 worldPos, Vector3 direction, float height, float wavelength, float bias)
        {
            if (height <= 0f || !isActiveAndEnabled || impulseCount >= MaxImpulses) return;
            var position = new Vector2(worldPos.x, worldPos.z);
            var d = new Vector2(direction.x, direction.z);
            d = d.sqrMagnitude > 1e-6f ? d.normalized : Vector2.right;
            wavelength = Mathf.Max(wavelength, cellSize * 6f);

            // Use the remaining height near this muzzle so a salvo grows along the broadside
            // without stacking full-height crests. The wake itself is outside this budget.
            float now = Time.time;
            while (recentBlasts.Count > 0 && now - recentBlasts.Peek().time >= BlastOverlapTime)
                recentBlasts.Dequeue();
            float range = BlastOverlapRange * wavelength;
            float overlap = 0f;
            foreach (var blast in recentBlasts)
            {
                float distanceWeight = Mathf.Clamp01(1f - (position - blast.position).sqrMagnitude / (range * range));
                float timeWeight = 1f - (now - blast.time) / BlastOverlapTime;
                overlap += blast.height * distanceWeight * distanceWeight * timeWeight;
            }
            height *= BlastHeightScale * Mathf.Clamp01(1f - overlap / (BlastOverlapCeiling * height));
            if (height > 0f) recentBlasts.Enqueue((position, now, height));

            QueueWave(position, d, height, wavelength, bias, calmCenter: true);
        }

        public void AddImpactWave(Vector3 worldPos, Vector3 direction, float height, float wavelength, float bias)
        {
            if (height <= 0f || !isActiveAndEnabled || impulseCount >= MaxImpulses) return;
            var position = new Vector2(worldPos.x, worldPos.z);
            var heading = new Vector2(direction.x, direction.z).normalized;
            QueueWave(position, heading, height, Mathf.Max(wavelength, cellSize * 6f), bias, calmCenter: false);
        }

        void QueueWave(Vector2 position, Vector2 d, float height, float wavelength, float bias, bool calmCenter)
        {
            impulses[impulseCount * 2] = new Vector4(position.x, position.y, d.x, d.y);
            impulses[impulseCount * 2 + 1] = new Vector4(height, wavelength, calmCenter ? 1f : 0f, Mathf.Clamp01(bias));
            impulseCount++;
        }

        public void SetProbes(Vector2[] positions, int count)
        {
            probePositions = positions;
            probeCount = Mathf.Min(count, MaxProbes);
        }

        void OnEnable()
        {
            hull = GetComponent<ShipHull>();
            if (SailingGame.Core.Looks.Off) { enabled = false; return; }   // the arena draws nothing and may run without a graphics card (M20.8)
            if (compute == null)
            {
                Debug.LogWarning($"{name}: ShipWake has no compute shader assigned.", this);
                enabled = false;
                return;
            }
            kHull = compute.FindKernel("HullDepth");
            kRows = compute.FindKernel("FftRows");
            kCols = compute.FindKernel("FftCols");
            kPropagate = compute.FindKernel("Propagate");
            kApply = compute.FindKernel("Apply");
            kProbe = compute.FindKernel("Probe");

            stateA = CreateRT(RenderTextureFormat.ARGBFloat, true);
            stateB = CreateRT(RenderTextureFormat.ARGBFloat, true);
            hullA = CreateRT(RenderTextureFormat.RFloat, false);
            hullB = CreateRT(RenderTextureFormat.RFloat, false);
            hullDelta = CreateRT(RenderTextureFormat.RGFloat, false);
            fieldF = CreateRT(RenderTextureFormat.RGFloat, false);
            fieldG = CreateRT(RenderTextureFormat.RGFloat, false);
            probePosBuffer = new ComputeBuffer(MaxProbes, sizeof(float) * 2);
            probeOutBuffer = new ComputeBuffer(MaxProbes, sizeof(float) * 2);
            impulseBuffer = new ComputeBuffer(MaxImpulses * 2, sizeof(float) * 4);
            impulseCount = 0;
            recentBlasts.Clear();

            hasOrigin = false;
            World.SceneZero.Moved += Carry;
            hullValid = false;
            accumulator = 0f;
        }

        /// <summary>The scene's zero has moved by whole cells: the grid stays under her.</summary>
        void Carry(Vector3 by)
        {
            if (!hasOrigin) return;
            originCell += new Vector2Int(Mathf.RoundToInt(by.x / cellSize), Mathf.RoundToInt(by.z / cellSize));
            Shader.SetGlobalVector(WakeParamsId, new Vector4(originCell.x * cellSize, originCell.y * cellSize, 1f / (resolution * cellSize), 1f));
        }

        void OnDisable()
        {
            World.SceneZero.Moved -= Carry;
            Shader.SetGlobalVector(WakeParamsId, Vector4.zero);
            void Release(ref RenderTexture rt) { if (rt != null) { rt.Release(); Destroy(rt); rt = null; } }
            Release(ref stateA); Release(ref stateB); Release(ref hullA); Release(ref hullB); Release(ref hullDelta);
            Release(ref fieldF); Release(ref fieldG);
            probePosBuffer?.Release(); probePosBuffer = null;
            probeOutBuffer?.Release(); probeOutBuffer = null;
            impulseBuffer?.Release(); impulseBuffer = null;
        }

        RenderTexture CreateRT(RenderTextureFormat format, bool bilinear)
        {
            var rt = new RenderTexture(resolution, resolution, 0, format, RenderTextureReadWrite.Linear)
            {
                enableRandomWrite = true,
                filterMode = bilinear ? FilterMode.Bilinear : FilterMode.Point,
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

        void RequestStats(Vector2 origin)
        {
            nextStats = Time.time + 2f;
            statsPending = true;
            Matrix4x4 toHull = hull.transform.worldToLocalMatrix;
            Vector3 euler = hull.transform.eulerAngles;
            var rb = GetComponent<Rigidbody>();
            Vector3 vel = rb != null ? rb.linearVelocity : Vector3.zero;
            AsyncGPUReadback.Request(stateA, 0, req =>
            {
                statsPending = false;
                if (req.hasError) return;
                var data = req.GetData<Vector4>();
                float maxH = float.MinValue, minH = float.MaxValue, maxFoam = 0f;
                double sum = 0;
                int maxIdx = 0, foamCells = 0;
                for (int i = 0; i < data.Length; i++)
                {
                    float h = data[i].x;
                    sum += h;
                    if (h > maxH) { maxH = h; maxIdx = i; }
                    if (h < minH) minH = h;
                    if (data[i].z > maxFoam) maxFoam = data[i].z;
                    if (data[i].z > 0.3f) foamCells++;
                }
                var wp = new Vector3(origin.x + (maxIdx % resolution + 0.5f) * cellSize, 0f, origin.y + (maxIdx / resolution + 0.5f) * cellSize);
                Vector3 lp = toHull.MultiplyPoint3x4(wp);
                Debug.Log($"[Wake] h max {maxH:F2} at hull-local ({lp.x - hull.centerX:F1}, {lp.z:F1}), min {minH:F2}, mean {sum / data.Length:F3}; " +
                          $"foam max {maxFoam:F2}, foam area {foamCells * cellSize * cellSize:F0} m2; " +
                          $"ship pitch/roll {Mathf.DeltaAngle(0f, euler.x):F1}/{Mathf.DeltaAngle(0f, euler.z):F1} deg, speed {vel.magnitude:F2} m/s (vy {vel.y:F2})");
            });
        }

        void Fft(RenderTexture field, float sign)
        {
            compute.SetFloat("_FftSign", sign);
            compute.SetTexture(kRows, "_Field", field);
            compute.Dispatch(kRows, 1, resolution, 1);
            compute.SetTexture(kCols, "_Field", field);
            compute.Dispatch(kCols, resolution, 1, 1);
        }

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Wake");
            var ocean = OceanFFT.Instance;
            if (ocean == null || ocean.DisplacementTexture == null) return;

            accumulator += Time.deltaTime;
            float rate = StepRate / SailingGame.Core.GameTime.Speed;   // #332: longer steps at a faster game, not more of them (exact at any length)
            int steps = Mathf.FloorToInt(accumulator * rate);
            if (steps <= 0) return;
            accumulator -= steps / rate;
            if (steps > 4) { steps = 4; accumulator = 0f; }
            float dt = 1f / rate;

            // Grid follows the hull, snapped to whole cells
            Vector3 c = hull.transform.TransformPoint(new Vector3(hull.centerX, hull.waterlineY, (hull.zMin + hull.zMax) * 0.5f));
            if (body == null) body = GetComponent<Rigidbody>();
            Vector3 vel = body != null ? body.linearVelocity : Vector3.zero;
            vel.y = 0f;
            float speed = vel.magnitude;
            if (speed > 0.1f) c -= vel / speed * (lookBehind * Mathf.Clamp01(speed / 5f));
            var newOrigin = new Vector2Int(Mathf.RoundToInt(c.x / cellSize) - resolution / 2, Mathf.RoundToInt(c.z / cellSize) - resolution / 2);
            Vector2Int shift = hasOrigin ? newOrigin - originCell : Vector2Int.zero;
            originCell = newOrigin;
            hasOrigin = true;
            var origin = new Vector2(originCell.x * cellSize, originCell.y * cellSize);

            compute.SetInt("_Res", resolution);
            compute.SetFloat("_CellSize", cellSize);
            compute.SetVector("_Origin", origin);
            compute.SetFloat("_Dt", dt);
            compute.SetFloat("_Damping", damping);
            compute.SetFloat("_Gravity", Physics.gravity.magnitude * Mathf.Max(gravityScale, 0.1f));
            compute.SetFloat("_SinkScale", sternSink);
            compute.SetFloat("_ShortWaveDamp", shortWaveDamp);
            compute.SetFloat("_ShortWaveLength", shortWaveLength);
            compute.SetFloat("_FoamSpeedScale", Mathf.Sqrt(Mathf.Max(gravityScale, 0.1f)));
            compute.SetFloat("_SourceScale", sourceStrength / steps);
            compute.SetFloat("_FoamDecay", 1f / Mathf.Max(foamLifetime, 0.1f));
            compute.SetFloat("_FoamGain", foamAmount);
            compute.SetFloat("_RingWidth", ringWidth);
            compute.SetFloat("_HullValid", hullValid ? 1f : 0f);
            compute.SetFloat("_SpongeCells", resolution * 0.06f);

            // --- Hull: how deep it sits in the water at each cell, and the change since the last step
            compute.SetMatrix("_WorldToHull", hull.transform.worldToLocalMatrix);
            compute.SetVector("_HullA", new Vector4(hull.zMin, hull.zMax, hull.keelY, hull.waterlineY));
            compute.SetVector("_HullB", new Vector4(hull.centerX, hull.Draft + 0.5f, hull.bowSign, hull.HalfWidthAt((hull.zMin + hull.zMax) * 0.5f)));
            for (int i = 0; i < 4; i++)
            {
                float W(int s) => hull.halfWidths != null && s < hull.halfWidths.Length ? hull.halfWidths[s] : 0f;
                widthVectors[i] = new Vector4(W(i * 4), W(i * 4 + 1), W(i * 4 + 2), W(i * 4 + 3));
            }
            compute.SetVectorArray("_HullWidths", widthVectors);
            compute.SetVector("_OceanScales", new Vector4(ocean.lengthScales.x, ocean.lengthScales.y, ocean.SeaLevel, 0f));
            compute.SetTexture(kHull, "_OceanDisp", ocean.DisplacementTexture);
            compute.SetInts("_Shift", shift.x, shift.y);
            compute.SetTexture(kHull, "_HullPrev", hullA);
            compute.SetTexture(kHull, "_HullOut", hullB);
            compute.SetTexture(kHull, "_HullDelta", hullDelta);
            int groups = Mathf.CeilToInt(resolution / 8f);
            compute.Dispatch(kHull, groups, groups, 1);
            (hullA, hullB) = (hullB, hullA);
            hullValid = true;

            // --- Wave steps: FFT -> exact propagation -> inverse FFT -> hull source/obstacle
            compute.SetTexture(kApply, "_HullDeltaIn", hullDelta);
            // Blasts: pressed into the water once, on the first step
            if (impulseCount > 0) impulseBuffer.SetData(impulses, 0, 0, impulseCount * 2);
            compute.SetBuffer(kApply, "_Impulses", impulseBuffer);
            for (int s = 0; s < steps; s++)
            {
                compute.SetInts("_Shift", 0, 0);
                Fft(fieldF, -1f);
                compute.SetTexture(kPropagate, "_FieldIn", fieldF);
                compute.SetTexture(kPropagate, "_FieldOut", fieldG);
                compute.Dispatch(kPropagate, groups, groups, 1);
                Fft(fieldG, 1f);

                // the grid shift is applied once, together with the hull change computed above
                if (s == 0) compute.SetInts("_Shift", shift.x, shift.y);
                compute.SetInt("_ImpulseCount", s == 0 ? impulseCount : 0);
                compute.SetTexture(kApply, "_FieldIn", fieldG);
                compute.SetTexture(kApply, "_FieldOut", fieldF);
                compute.SetTexture(kApply, "_StateIn", stateA);
                compute.SetTexture(kApply, "_StateOut", stateB);
                compute.Dispatch(kApply, groups, groups, 1);
                (stateA, stateB) = (stateB, stateA);
            }
            impulseCount = 0;

            Shader.SetGlobalTexture(WakeTexId, stateA);
            Shader.SetGlobalVector(WakeParamsId, new Vector4(origin.x, origin.y, 1f / (resolution * cellSize), 1f));
            Shader.SetGlobalVector(WakeTexelId, new Vector4(cellSize, 0f, 0f, 0f));

            if (logStats && Time.time >= nextStats && !statsPending) RequestStats(origin);

            // --- Probes for the spray
            if (probePositions != null && probeCount > 0 && !probeReadPending)
            {
                probePosBuffer.SetData(probePositions, 0, 0, probeCount);
                compute.SetInts("_Shift", 0, 0);
                compute.SetInt("_ProbeCount", probeCount);
                compute.SetTexture(kProbe, "_StateIn", stateA);
                compute.SetBuffer(kProbe, "_ProbePos", probePosBuffer);
                compute.SetBuffer(kProbe, "_ProbeOut", probeOutBuffer);
                compute.Dispatch(kProbe, 1, 1, 1);
                probeReadPending = true;
                int count = probeCount;
                AsyncGPUReadback.Request(probeOutBuffer, req =>
                {
                    probeReadPending = false;
                    if (req.hasError || probeOutBuffer == null) return;
                    var data = req.GetData<Vector2>();
                    for (int i = 0; i < count && i < data.Length; i++) probeResults[i] = data[i];
                });
            }
        }
    }
}
