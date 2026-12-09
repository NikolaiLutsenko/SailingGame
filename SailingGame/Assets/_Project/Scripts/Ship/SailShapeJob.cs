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
        // square: the furled roll on the yard (yard frame): its middle, full radius, half its length
        public float3 rollCentre;
        public float rollRadius, rollHalf;
        // square: 1 = rolled up on the yard .. 0 = hanging; 1 = clews and foot hauled up to the yard .. 0 = sheeted home
        public float roll, gather;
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

        /// <summary>Share of a square sail's setting (0..1) spent unrolling it on the yard; the rest lowers the clews.</summary>
        public const float UnrollShare = 0.3f;
        /// <summary>How much of a square sail is still rolled up, by the share set (1 = furled).</summary>
        public static float RollOf(float deployed) => 1f - SmoothStep(math.saturate(deployed / UnrollShare));
        /// <summary>How far its clews and foot are hauled up to the yard, by the share set (1 = up at the yard).</summary>
        public static float GatherOf(float deployed) => 1f - SmoothStep(math.saturate((deployed - UnrollShare) / (1f - UnrollShare)));
        static float SmoothStep(float x) => x * x * (3f - 2f * x);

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

        /// <summary>
        /// A square sail, row r = a fixed line of its cloth (0 = head at the yard, 1 = foot). Three stages blend:
        ///  - set: hangs its full height, bellied by the wind (the belly comes as the clews are sheeted home);
        ///  - gathered (clewlines, buntlines): the clews and foot hauled up toward the yard, the corners first and inward, so
        ///    the canvas hangs in a short bunch, the middle lowest, the slack cloth in folds (4 rows a fold) fore and aft;
        ///  - rolled: that bunch taken up over the yard and rolled into a spiral on top of it, the foot first (the core).
        /// </summary>
        void Square(in SailFrame f, int r, int c, out float3 p, out float2 m, out float2 u01)
        {
            float height = math.max(f.p0.y - f.p1.y, 0.1f);
            float a = (float)r / rows;                  // where in the cloth: 0 head .. 1 foot
            float u = (float)c / columns * 2f - 1f;
            float across = 1f - u * u;
            float g = f.gather;

            // --- hanging (set .. gathered)
            // The corners come up sooner and go in toward the middle of the yard; the middle of the foot hangs lowest
            float gu = math.saturate(g * (1f + 0.35f * math.abs(u)));
            float bunch = math.min(height, 1.6f) * (0.55f + 0.45f * across);       // depth of the clewed-up bunch, m
            float drop = a * math.lerp(height, bunch, gu);
            float halfWidth = math.lerp(f.w0, f.w1, a);
            float halfHere = math.lerp(halfWidth, f.w0 * math.lerp(1f, 0.72f, a), gu);
            float set = 1f - g;
            float profile = (math.sin(Pi * a) + f.footBelly * a * a) / (1f + 0.25f * f.footBelly);
            float acrossBelly = LeechBelly + (1f - LeechBelly) * across;
            float shape = acrossBelly * (1f + f.skew * u) / (1f + math.abs(f.skew) * 0.25f);
            float belly = f.depth * f.amount * shape * profile;
            float edge = math.max(a, math.abs(u));
            float alongFlow = u * (f.w0 + f.w1) * 0.5f * f.flowSign + a * height * 0.35f;
            float wave = Wave(f, alongFlow) * Mod(f, a * height);
            float wobble = f.depth * wave * Amp(f, edge) * (0.3f + 0.7f * across) * a + 0.04f * g * wave * a;   // gathered: a little flap
            float lean = math.abs(belly) * f.windAcross * f.sideShift;
            // Slack cloth between the gathered lines: folds, as deep as the cloth has to spare (a zigzag of 4 rows)
            float ratio = a > 1e-3f ? drop / (a * height) : 1f;
            float fold = 4f * height / rows;
            float pleat = 0.25f * fold * math.sqrt(math.max(1f - ratio * ratio, 0f))
                        * math.sin(Pi * 0.5f * r + 0.9f * math.sin(u * 2.7f + f.phase)) * (0.6f + 0.4f * across);
            float sag = 0.25f * gu * math.sin(Pi * a) * across;                     // the bunch bellies out a little
            float3 hang = new float3(f.p0.x + u * halfHere + lean, f.p0.y - drop, f.p0.z)
                        + new float3(0f, 0f, f.bowSign) * (belly + wobble + pleat + sag);

            // --- rolled up on top of the yard: a spiral of 1.15 turns, the foot at the core, the head out at the yard
            float3 rolled = RollPoint(f, 1f - a, u, r);
            // Rolling up takes the foot first; the head (already at the yard) last
            float w = math.saturate(f.roll * 1.5f - (1f - a) * 0.5f);
            w = w * w * (3f - 2f * w);
            // On its way the cloth goes over the fore side of the yard, not through it
            float3 over = new float3(0f, 0.15f, f.bowSign * (f.rollRadius + 0.35f)) * math.sin(Pi * w) * math.saturate(a * 4f);
            p = math.lerp(hang, rolled, w) + over;
            m = new float2(u * halfWidth, a * height);
            u01 = new float2((u + 1f) * 0.5f, a);
        }

        /// <summary>A point of the roll on the yard: t = 0 core .. 1 the outer turn (meets the yard), u across the sail.</summary>
        static float3 RollPoint(in SailFrame f, float t, float u, int r)
        {
            float bunt = 0.5f + 0.5f * math.sqrt(math.max(1f - u * u, 0f));     // fatter in the middle (the bunt)
            float lump = 1f + 0.09f * math.sin(u * 23f + r * 1.7f) * math.sin(u * 9f - r * 0.6f + 1.3f);
            float rho = f.rollRadius * bunt * lump * (0.3f + 0.7f * t);
            // e1 points from the roll's middle to the yard, e2 across it
            float2 toYard = new float2(f.p0.y - f.rollCentre.y, f.p0.z - f.rollCentre.z);
            float l = math.length(toYard);
            float2 e1 = l > 1e-4f ? toYard / l : new float2(-1f, 0f);
            float2 e2 = new float2(-e1.y, e1.x);
            float th = -(1f - t) * 2f * Pi * 1.15f;
            float2 q = (e1 * math.cos(th) + e2 * math.sin(th)) * rho;
            return new float3(f.p0.x + u * f.rollHalf, f.rollCentre.y + q.x, f.rollCentre.z + q.y);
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
