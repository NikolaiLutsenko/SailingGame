using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace SailingGame.Ship
{
    /// <summary>One vertex of a sail mesh, stream 0: position and normal.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SailVertex
    {
        public float3 position;
        public float3 normal;
    }

    /// <summary>Stream 1: UV0 = metres (along the edge the sail hangs from, away from it), UV1 = the same 0..1.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SailUV
    {
        public float2 metres;
        public float2 unit;
    }

    /// <summary>Everything the job needs to shape one sail this frame (worked out on the main thread).</summary>
    public struct SailFrame
    {
        public int kind;            // ShipSails.SailKind
        public int visible;
        public float3 p0, p1, p2, p3;
        public float w0, w1;
        public float deployed;
        public float depth;         // belly depth scale, m
        public float amount;        // belly with inertia (spring), ~1 = full
        public float footBelly;     // square: how free the foot is
        public float skew;          // square: deepest point moves toward leeward
        public float windAcross;    // square: wind across the yard (local x)
        public float flowSign;      // square: which way the wind crosses the canvas
        public float bowSign;       // square: forward in the yard's frame is (0, 0, bowSign)
        public float leeward;       // fore-and-aft: belly goes to local x = leeward
        public float sideShift;     // square: canvas leans downwind
        // waves running across the canvas
        public float k, travelled, travelled2, phase, time;
        /// <summary>
        /// The second canvas wave: this much shorter than the first (k ×) and this fast relative to it. Its frequency is
        /// then 1.6 × 0.87 = 1.39 of the first: far from 1, so no slow beat (at 0.7 it was 1.12 and the waves faded in and
        /// out where they stood), and not a simple ratio, so the pattern keeps changing as it runs instead of a rigid copy.
        /// </summary>
        public const float SecondK = 1.6f, SecondSpeed = 0.87f;
        public float rippleAmount, flogAmount, slack, hit;
    }

    /// <summary>
    /// Shapes every sail in parallel (one sail per job index): belly, waves, unrolling, then normals from the grid.
    /// Same shapes ShipSails used to build on the main thread, now Burst-compiled.
    /// </summary>
    [BurstCompile(FloatMode = FloatMode.Fast)]
    public struct SailShapeJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<SailFrame> frames;
        public int columns, rows;
        public bool writeUV;

        [NativeDisableParallelForRestriction] public NativeArray<SailVertex> vertices;
        [NativeDisableParallelForRestriction] public NativeArray<SailUV> uvs;
        [NativeDisableParallelForRestriction] public NativeArray<float3> boundsMin, boundsMax;

        const float Pi = math.PI;
        // Square sails: the side edges (leeches) bow out this part of the belly at the middle (cloth, not a rigid frame)
        const float LeechBelly = 0.44f;

        public void Execute(int i)
        {
            var f = frames[i];
            if (f.visible == 0) return;
            int cols1 = columns + 1;
            int n = cols1 * (rows + 1);
            int b = i * n;

            for (int r = 0; r <= rows; r++)
            for (int c = 0; c <= columns; c++)
            {
                float3 p;
                float2 m, u01;
                switch (f.kind)
                {
                    case 0: Square(f, r, c, out p, out m, out u01); break;
                    case 1: Staysail(f, r, c, out p, out m, out u01); break;
                    default: Gaff(f, r, c, out p, out m, out u01); break;
                }
                int idx = b + r * cols1 + c;
                vertices[idx] = new SailVertex { position = p };
                if (writeUV) uvs[idx] = new SailUV { metres = m, unit = u01 };
            }

            // Normals from the grid (central differences); bounds
            float3 mn = new float3(float.MaxValue), mx = new float3(float.MinValue);
            for (int r = 0; r <= rows; r++)
            for (int c = 0; c <= columns; c++)
            {
                int idx = b + r * cols1 + c;
                float3 du = vertices[b + r * cols1 + math.min(c + 1, columns)].position - vertices[b + r * cols1 + math.max(c - 1, 0)].position;
                float3 dv = vertices[b + math.min(r + 1, rows) * cols1 + c].position - vertices[b + math.max(r - 1, 0) * cols1 + c].position;
                float3 nrm = math.cross(du, dv);
                float len2 = math.lengthsq(nrm);
                var v = vertices[idx];
                v.normal = len2 > 1e-12f ? nrm * math.rsqrt(len2) : new float3(0f, 0f, 1f); // pinched corner: any direction, the shader faces it to the camera
                vertices[idx] = v;
                mn = math.min(mn, v.position);
                mx = math.max(mx, v.position);
            }
            boundsMin[i] = mn;
            boundsMax[i] = mx;
        }

        /// <summary>The canvas waves at a distance along the flow: the main one plus a shorter, slower one at half height.</summary>
        static float Wave(in SailFrame f, float x) =>
            (math.sin(f.k * x - f.travelled + f.phase) +
             0.5f * math.sin(SailFrame.SecondK * f.k * x - f.travelled2 + 2.1f * f.phase)) * (1f / 1.5f);

        static float Mod(in SailFrame f, float across) =>
            0.65f + 0.35f * math.sin(f.k * 0.45f * across + 0.9f * f.time + f.phase * 1.3f);

        static float Amp(in SailFrame f, float edge) =>
            f.rippleAmount * (0.4f + 0.6f * edge) * (1f + GustBoost * f.hit) + f.flogAmount * f.slack;

        /// <summary>A gust hitting the belly adds at most this much to the waves (a gust hits every sail at once: more pulsed them all).</summary>
        const float GustBoost = 0.35f;

        void Square(in SailFrame f, int r, int c, out float3 p, out float2 m, out float2 u01)
        {
            float height = math.max(f.p0.y - f.p1.y, 0.1f);
            float v = (float)r / rows;                  // 0 at the yard, 1 at the sail's current foot
            float along = v * f.deployed;               // how far down the full sail this row is
            float3 centre = math.lerp(f.p0, f.p1, along);
            float halfWidth = math.lerp(f.w0, f.w1, along);
            float profile = (math.sin(Pi * v) + f.footBelly * v * v) / (1f + 0.25f * f.footBelly);
            float u = (float)c / columns * 2f - 1f;
            float across = 1f - u * u;
            // The corners stay at the yards (the vertical profile is 0 there); between them the edges bow out too
            float acrossBelly = LeechBelly + (1f - LeechBelly) * across;
            float shape = acrossBelly * (1f + f.skew * u) / (1f + math.abs(f.skew) * 0.25f);
            float belly = f.depth * f.amount * shape * profile;
            float edge = math.max(v, math.abs(u));
            float alongFlow = u * (f.w0 + f.w1) * 0.5f * f.flowSign + along * height * 0.35f;
            float wave = Wave(f, alongFlow) * Mod(f, along * height);
            float wobble = f.depth * wave * Amp(f, edge) * (0.3f + 0.7f * across) * v;
            float lean = math.abs(belly) * f.windAcross * f.sideShift;
            p = centre + new float3(u * halfWidth + lean, 0f, 0f) + new float3(0f, 0f, f.bowSign) * (belly + wobble);
            m = new float2(u * halfWidth, along * height);
            u01 = new float2((u + 1f) * 0.5f, along);
        }

        void Staysail(in SailFrame f, int r, int c, out float3 p, out float2 m, out float2 u01)
        {
            // Hoisted up the stay: the whole triangle grows from the tack
            float luff = math.distance(f.p0, f.p1);
            float foot = math.distance(f.p0, f.p2);
            float t = (float)r / rows;                  // 0 on the stay, 1 at the clew
            float sL = (float)c / columns;              // 0 at the tack, 1 at the head
            p = math.lerp(math.lerp(f.p0, f.p1, sL), f.p2, t);
            float profile = math.sin(Pi * math.lerp(sL, 0.5f, t)) * math.sin(Pi * math.min(t * 0.8f + 0.1f, 1f)) * (1f - t * 0.6f);
            float belly = f.depth * f.amount * profile;
            // The grid closes in on the clew (t = 1), held by the sheet: the waves fade out before it instead of piling
            // into the corner; they are strongest along the free foot and leech in between
            float clew = math.saturate((1f - t) * 2.5f);
            float wobble = f.depth * Wave(f, t * foot) * Mod(f, sL * luff) * Amp(f, t * clew) * math.min(t * 4f, 1f) * clew;
            p += new float3(f.leeward, 0f, 0f) * (belly + wobble);
            p = f.p0 + (p - f.p0) * f.deployed;
            m = new float2(sL * luff, t * foot);
            u01 = new float2(sL, t);
        }

        void Gaff(in SailFrame f, int r, int c, out float3 p, out float2 m, out float2 u01)
        {
            // Opens out from the mast along the gaff and the boom
            float luff = math.distance(f.p0, f.p1);
            float head = math.distance(f.p1, f.p2);
            float v = (float)r / rows;                  // 0 at the gaff, 1 at the boom
            float u = (float)c / columns * f.deployed;  // 0 at the mast, 1 at the leech
            p = math.lerp(math.lerp(f.p1, f.p2, u), math.lerp(f.p0, f.p3, u), v);
            float profile = (math.sin(Pi * u) * 0.75f + u * 0.25f) * math.sin(Pi * math.lerp(0.08f, 0.92f, v));
            float belly = f.depth * f.amount * profile;
            float wobble = f.depth * Wave(f, u * head) * Mod(f, v * luff) * Amp(f, u) * math.min(u * 4f, 1f);
            p += new float3(f.leeward, 0f, 0f) * (belly + wobble);
            m = new float2(u * head, v * luff);
            u01 = new float2(u, v);
        }
    }
}
