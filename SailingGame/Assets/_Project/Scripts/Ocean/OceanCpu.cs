using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace SailingGame.Ocean
{
    /// <summary>
    /// The sea worked out on the processor, for the arena (MECHANICS.md M20.8): the same waves as OceanFFT.compute makes
    /// on the graphics card — the same spectrum, the same random numbers, the same time evolution — but only what a hull
    /// or a ball can feel: the displacement of the two long-wave cascades (the ripples, cascade 2, are left out), with
    /// no slopes and no foam. Each of these cascades holds waves of at most 43 periods a tile, so a 128² transform gives
    /// exactly the card's 256² field at every second texel.
    ///
    /// The transform runs in a Burst job on a worker thread: at each step the field for the next step's time is started,
    /// and taken when that time comes.
    /// </summary>
    public sealed class OceanCpu : System.IDisposable
    {
        public const int N = 128;
        public const int Cascades = 2;
        const int GpuSize = 256;        // the card's grid: the random numbers are drawn by its cell numbers
        const float G = 9.81f;

        NativeArray<int> start;         // per cascade: where its waves begin in the lists below (Cascades + 1)
        NativeArray<int> cell;
        NativeArray<float4> wave;       // kx / |k|, kz / |k|, omega
        NativeArray<float4> h0;         // xy = h0(k), zw = conj(h0(-k))
        NativeArray<float2> twiddle;
        NativeArray<int> rev;
        NativeArray<float2> a, b, column;
        NativeArray<byte> rowUsed;
        NativeArray<float3> front, back;
        NativeArray<float3> kept0, kept1;   // #164: two earlier copies of cascade 0, for the water's velocity
        JobHandle pending;
        bool hasPending, made;
        float pendingTime;

        /// <summary>The time of the field <see cref="Sample"/> reads (-1 before the first).</summary>
        public float FieldTime { get; private set; } = -1f;

        public int Waves => made ? start[Cascades] : 0;

        public OceanCpu()
        {
            twiddle = new NativeArray<float2>(N / 2, Allocator.Persistent);
            for (int j = 0; j < N / 2; j++) { math.sincos(2f * math.PI * j / N, out float s, out float c); twiddle[j] = new float2(c, s); }
            rev = new NativeArray<int>(N, Allocator.Persistent);
            int bits = (int)math.round(math.log2(N));
            for (int i = 0; i < N; i++)
            {
                int r = 0;
                for (int k = 0; k < bits; k++) if ((i & (1 << k)) != 0) r |= 1 << (bits - 1 - k);
                rev[i] = r;
            }
            a = new NativeArray<float2>(N * N, Allocator.Persistent);
            b = new NativeArray<float2>(N * N, Allocator.Persistent);
            column = new NativeArray<float2>(N, Allocator.Persistent);
            rowUsed = new NativeArray<byte>(N, Allocator.Persistent);
            front = new NativeArray<float3>(Cascades * N * N, Allocator.Persistent);
            back = new NativeArray<float3>(Cascades * N * N, Allocator.Persistent);
            kept0 = new NativeArray<float3>(N * N, Allocator.Persistent);
            kept1 = new NativeArray<float3>(N * N, Allocator.Persistent);
            start = new NativeArray<int>(Cascades + 1, Allocator.Persistent);
        }

        public void Dispose()
        {
            if (hasPending) pending.Complete();
            hasPending = false;
            void D<T>(ref NativeArray<T> x) where T : struct { if (x.IsCreated) x.Dispose(); }
            D(ref start); D(ref cell); D(ref wave); D(ref h0); D(ref twiddle); D(ref rev);
            D(ref a); D(ref b); D(ref column); D(ref rowUsed); D(ref front); D(ref back); D(ref kept0); D(ref kept1);
        }

        // ------------------------------------------------------------------ the spectrum (OceanFFT.compute, InitSpectrum)

        public struct Spectrum
        {
            public Vector3 lengthScales;
            public float cut1, cut2;        // between cascades 0|1 and 1|2, rad/m
            public uint seed;
            public float scale, windAngle, spreadBlend, swell, alpha, peakOmega, gamma, shortWavesFade, depth;
            public Swell longSwell;         // M8.11: the long swell in cascade 0 (norm 0 = none)
        }

        Spectrum sp;

        static uint Pcg(uint v)
        {
            unchecked
            {
                uint state = v * 747796405u + 2891336453u;
                uint word = ((state >> (int)((state >> 28) + 4u)) ^ state) * 277803737u;
                return (word >> 22) ^ word;
            }
        }

        static float Rand01(ref uint s) { s = Pcg(s); return (s & 0x00FFFFFFu) / 16777216f; }

        Vector2 Gaussian(uint x, uint y, uint z)
        {
            uint s;
            unchecked { s = Pcg(x + Pcg(y + Pcg(z + Pcg(sp.seed)))); }
            float u1 = Mathf.Max(Rand01(ref s), 1e-7f);
            float u2 = Rand01(ref s);
            float r = Mathf.Sqrt(-2f * Mathf.Log(u1));
            return new Vector2(r * Mathf.Cos(2f * Mathf.PI * u2), r * Mathf.Sin(2f * Mathf.PI * u2));
        }

        static float Tanh(float x) => (float)System.Math.Tanh(x);
        static float Cosh(float x) => (float)System.Math.Cosh(x);
        float Frequency(float k) => Mathf.Sqrt(G * k * Tanh(Mathf.Min(k * sp.depth, 20f)));

        float FrequencyDerivative(float k)
        {
            float th = Tanh(Mathf.Min(k * sp.depth, 20f)), ch = Cosh(Mathf.Min(k * sp.depth, 20f));
            return G * (sp.depth * k / ch / ch + th) / Frequency(k) / 2f;
        }

        static float NormalisationFactor(float s)
        {
            float s2 = s * s, s3 = s2 * s, s4 = s3 * s;
            if (s < 5f) return -0.000564f * s4 + 0.00776f * s3 - 0.044f * s2 + 0.192f * s + 0.163f;
            return -4.80e-08f * s4 + 1.07e-05f * s3 - 9.53e-04f * s2 + 5.90e-02f * s + 3.93e-01f;
        }

        float DirectionSpectrum(float theta, float omega)
        {
            float rel = theta - sp.windAngle;
            float ratio = omega / sp.peakOmega;
            float power = omega > sp.peakOmega ? 9.77f * Mathf.Pow(Mathf.Abs(ratio), -2.5f) : 6.97f * Mathf.Pow(Mathf.Abs(ratio), 5f);
            float s = power + 16f * Tanh(Mathf.Min(ratio, 20f)) * sp.swell * sp.swell;
            float c = Mathf.Cos(rel);
            float cosine2s = NormalisationFactor(s) * Mathf.Pow(Mathf.Abs(Mathf.Cos(0.5f * rel)), 2f * s);
            return Mathf.Lerp(2f / Mathf.PI * c * c, cosine2s, sp.spreadBlend);
        }

        float Jonswap(float omega)
        {
            float sigma = omega <= sp.peakOmega ? 0.07f : 0.09f;
            float d = omega - sp.peakOmega;
            float r = Mathf.Exp(-d * d / (2f * sigma * sigma * sp.peakOmega * sp.peakOmega));
            float inv = 1f / omega;
            float p = sp.peakOmega / omega;
            float omegaH = omega * Mathf.Sqrt(sp.depth / G);
            float tma = omegaH <= 1f ? 0.5f * omegaH * omegaH : omegaH < 2f ? 1f - 0.5f * (2f - omegaH) * (2f - omegaH) : 1f;
            return sp.scale * tma * sp.alpha * G * G * inv * inv * inv * inv * inv * Mathf.Exp(-1.25f * p * p * p * p) * Mathf.Pow(Mathf.Abs(sp.gamma), r);
        }

        /// <summary>h0(k) of the card's cell (nx, nz) of a cascade; false outside the cascade's band of wave lengths.</summary>
        bool H0K(int c, int nx, int nz, float deltaK, float low, float high, out Vector2 h, out float kx, out float kz, out float kLength, out float omega)
        {
            kx = nx * deltaK; kz = nz * deltaK;
            kLength = Mathf.Sqrt(kx * kx + kz * kz);
            h = Vector2.zero; omega = 0f;
            if (!(kLength <= high && kLength >= low)) return false;
            float angle = Mathf.Atan2(kz, kx);
            omega = Frequency(kLength);
            float spectrum = Jonswap(omega) * DirectionSpectrum(angle, omega) * Mathf.Exp(-sp.shortWavesFade * sp.shortWavesFade * kLength * kLength);
            Vector2 g = Gaussian((uint)(nx + GpuSize / 2), (uint)(nz + GpuSize / 2), (uint)c);
            h = g * Mathf.Sqrt(2f * spectrum * Mathf.Abs(FrequencyDerivative(kLength)) / kLength * deltaK * deltaK);
            // M8.11: the swell — a set amplitude, the Gaussian's phase (as OceanFFT.compute InitSpectrum)
            if (c == 0 && sp.longSwell.norm > 0f)
                h += g / Mathf.Max(g.magnitude, 1e-6f) * Mathf.Sqrt(sp.longSwell.norm * sp.longSwell.Weight(kLength, angle));
            return true;
        }

        /// <summary>A new wind or sea state: the waves' starting amplitudes. The field in the making is dropped.</summary>
        public void Init(Spectrum spectrum)
        {
            if (hasPending) pending.Complete();
            hasPending = false;
            sp = spectrum;
            var cells = new System.Collections.Generic.List<int>(12000);
            var waves = new System.Collections.Generic.List<float4>(12000);
            var amps = new System.Collections.Generic.List<float4>(12000);
            int lost = 0;
            for (int c = 0; c < Cascades; c++)
            {
                start[c] = cells.Count;
                float deltaK = 2f * Mathf.PI / sp.lengthScales[c];
                float low = c == 0 ? 0.0001f : sp.cut1, high = c == 0 ? sp.cut1 : sp.cut2;
                int reach = Mathf.Min(GpuSize / 2, Mathf.CeilToInt(high / deltaK));
                for (int nz = -reach; nz <= reach; nz++)
                    for (int nx = -reach; nx <= reach; nx++)
                    {
                        if (!H0K(c, nx, nz, deltaK, low, high, out Vector2 h, out float kx, out float kz, out float kLength, out float omega)) continue;
                        // finer than the 128² grid can carry (only with other tile sizes than the game's): left out, and said
                        if (Mathf.Abs(nx) >= N / 2 || Mathf.Abs(nz) >= N / 2) { lost++; continue; }
                        H0K(c, -nx, -nz, deltaK, low, high, out Vector2 hm, out _, out _, out _, out _);
                        cells.Add(((nz + N) % N) * N + (nx + N) % N);
                        waves.Add(new float4(kx / kLength, kz / kLength, omega, 0f));
                        amps.Add(new float4(h.x, h.y, hm.x, -hm.y));
                    }
            }
            start[Cascades] = cells.Count;
            if (lost > 0) Debug.LogWarning($"[Ocean] the processor's sea: {lost} short waves do not fit its {N}² grid and are left out");
            if (cell.IsCreated) { cell.Dispose(); wave.Dispose(); h0.Dispose(); }
            cell = new NativeArray<int>(cells.ToArray(), Allocator.Persistent);
            wave = new NativeArray<float4>(waves.ToArray(), Allocator.Persistent);
            h0 = new NativeArray<float4>(amps.ToArray(), Allocator.Persistent);
            made = true;
        }

        // ------------------------------------------------------------------ the field at a time

        [BurstCompile]
        struct FieldJob : IJob
        {
            public float time, lambda;
            [ReadOnly] public NativeArray<int> start, cell, rev;
            [ReadOnly] public NativeArray<float4> wave, h0;
            [ReadOnly] public NativeArray<float2> twiddle;
            public NativeArray<float2> a, b, column;
            public NativeArray<byte> rowUsed;
            [WriteOnly] public NativeArray<float3> result;

            public void Execute()
            {
                for (int c = 0; c < Cascades; c++)
                {
                    for (int i = 0; i < N * N; i++) { a[i] = default; b[i] = default; }
                    for (int i = 0; i < N; i++) rowUsed[i] = 0;
                    // TimeSpectrum: h(k,t) = h0(k) e^{-iwt} + conj(h0(-k)) e^{+iwt}
                    for (int m = start[c]; m < start[c + 1]; m++)
                    {
                        float4 w = wave[m], h0m = h0[m];
                        math.sincos(w.z * time, out float s, out float co);
                        float2 h = new float2(h0m.x * co + h0m.y * s, h0m.y * co - h0m.x * s)
                                 + new float2(h0m.z * co - h0m.w * s, h0m.z * s + h0m.w * co);
                        float2 ih = new float2(-h.y, h.x);
                        float2 dx = ih * w.x, dz = ih * w.y;
                        int at = cell[m];
                        a[at] = new float2(dx.x - dz.y, dx.y + dz.x);   // Dx + i Dz
                        b[at] = h;                                       // Dy
                        rowUsed[at / N] = 1;
                    }
                    for (int y = 0; y < N; y++)
                    {
                        if (rowUsed[y] == 0) continue;   // an empty row stays empty
                        Fft(a, y * N);
                        Fft(b, y * N);
                    }
                    for (int x = 0; x < N; x++)
                    {
                        for (int y = 0; y < N; y++) column[y] = a[y * N + x];
                        Fft(column, 0);
                        for (int y = 0; y < N; y++) a[y * N + x] = column[y];
                        for (int y = 0; y < N; y++) column[y] = b[y * N + x];
                        Fft(column, 0);
                        for (int y = 0; y < N; y++) b[y * N + x] = column[y];
                    }
                    int o = c * N * N;
                    for (int i = 0; i < N * N; i++) result[o + i] = new float3(lambda * a[i].x, b[i].x, lambda * a[i].y);
                }
            }

            /// <summary>Inverse transform (e^{+i}), not normalised — as the shader's.</summary>
            void Fft(NativeArray<float2> d, int o)
            {
                for (int i = 0; i < N; i++)
                {
                    int j = rev[i];
                    if (j > i) { float2 t = d[o + i]; d[o + i] = d[o + j]; d[o + j] = t; }
                }
                for (int len = 2; len <= N; len <<= 1)
                {
                    int half = len >> 1, step = N / len;
                    for (int i = 0; i < N; i += len)
                        for (int k = 0; k < half; k++)
                        {
                            float2 w = twiddle[k * step];
                            float2 u = d[o + i + k], v = d[o + i + k + half];
                            float2 t = new float2(v.x * w.x - v.y * w.y, v.x * w.y + v.y * w.x);
                            d[o + i + k] = u + t;
                            d[o + i + k + half] = u - t;
                        }
                }
            }
        }

        /// <summary>Starts working out the field at this time on a worker thread; <see cref="Take"/> makes it the one read.</summary>
        public void Begin(float time, float lambda)
        {
            if (!made) return;
            if (hasPending) pending.Complete();
            pending = new FieldJob
            {
                time = time, lambda = lambda, start = start, cell = cell, rev = rev, wave = wave, h0 = h0, twiddle = twiddle,
                a = a, b = b, column = column, rowUsed = rowUsed, result = back,
            }.Schedule();
            hasPending = true;
            pendingTime = time;
        }

        /// <summary>The field begun last is now the one <see cref="Sample"/> reads (waits for it if it is not ready).</summary>
        public bool Take()
        {
            if (!hasPending) return false;
            pending.Complete();
            hasPending = false;
            (front, back) = (back, front);
            FieldTime = pendingTime;
            return true;
        }

        /// <summary>
        /// Displacement at (u, v) of a cascade's tile — at the same place of the sea as the card's texture read by
        /// OceanFFT.SampleCascade: its texel 2q is this grid's q, and it lies at u = (2q + 0.5) / 256.
        /// </summary>
        public Vector3 Sample(int c, float u, float v) => Sample(front, c * N * N, u, v);

        /// <summary>#164: copies cascade 0 of the field read now into kept slot 0 or 1.</summary>
        public void Keep(int slot) => NativeArray<float3>.Copy(front, 0, slot == 0 ? kept0 : kept1, 0, N * N);

        /// <summary>Cascade 0's displacement at (u, v) in kept slot 0 or 1 (as <see cref="Sample"/>).</summary>
        public Vector3 SampleKept(int slot, float u, float v) => Sample(slot == 0 ? kept0 : kept1, 0, u, v);

        static Vector3 Sample(NativeArray<float3> field, int o, float u, float v)
        {
            float fx = u * N - 0.25f, fy = v * N - 0.25f;
            int x0 = Mathf.FloorToInt(fx), y0 = Mathf.FloorToInt(fy);
            float tx = fx - x0, ty = fy - y0;
            int ax = x0 & (N - 1), bx = (x0 + 1) & (N - 1), ay = y0 & (N - 1), by = (y0 + 1) & (N - 1);
            float3 p = math.lerp(math.lerp(field[o + ay * N + ax], field[o + ay * N + bx], tx),
                                 math.lerp(field[o + by * N + ax], field[o + by * N + bx], tx), ty);
            return new Vector3(p.x, p.y, p.z);
        }

        /// <summary>The value at a grid point (for the check against the card's field).</summary>
        public Vector3 At(int c, int qx, int qy)
        {
            float3 p = front[c * N * N + qy * N + qx];
            return new Vector3(p.x, p.y, p.z);
        }
    }
}
