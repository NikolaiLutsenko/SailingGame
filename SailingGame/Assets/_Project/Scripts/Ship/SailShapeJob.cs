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

    /// <summary>Stream 1: cloth metres, cloth 0..1, and distance to a square sail's nearest roll tie.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SailUV
    {
        public float2 metres;
        public float2 unit;
        public float tieDistance;
    }

    /// <summary>Everything the job needs to shape one sail this frame (worked out on the main thread).</summary>
    public struct SailFrame
    {
        public int kind;            // ShipSails.SailKind
        public int visible;
        public float3 p0, p1, p2, p3;
        public int courseLeads;     // square course: p2 = port-side mesh lead (-x), p3 = starboard-side mesh lead (+x)
        public float w0, w1;        // square: half-widths; staysail: w0 = depth of the belly now, m, along p3
        public float deployed;
        public float depth;         // belly depth scale, m
        public float amount;        // belly with inertia (spring), ~1 = full
        public float footBelly;     // square: how free the foot is
        public float bend;          // square: how far the cloth turns from head to foot in the middle, radians (its belly)
        public float cut;           // square: length of the cloth at the side edges, share of the height it hangs
        public float sheetPlay;     // square: how far a clew can stray from where its sheet holds it, m
        public float burstA, burstB, burstFoot;   // height of the edges' flutter now, m (the job works them out)
        public float flutter;       // phase of the free edges' flutter, radians (0 .. 2 pi)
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
        public float2 yardPulse, yardPulsePrevious;  // age in seconds, signed height in metres
        // square: the furled roll on the yard (yard frame): its middle, full radius, half its length
        public float3 rollCentre;
        public float rollRadius, rollHalf;
        // square: 1 = rolled up on the yard .. 0 = hanging; 1 = clews and foot hauled up to the yard .. 0 = sheeted home
        public float roll, gather;
        // square, clewed up: how far the wind bellies the folded sail out, share of how far it hangs below the yard
        public float foldBag;
        public int squareFestoons;   // visual shape of the roll; the arena keeps its existing shape for hit tests
        // fore-and-aft with no bundle of its own in the model: furled into a heap of its own canvas (1), how thick, m
        public int ownFurl;
        public float furlRadius;
        public float3 mastShift0, mastShift1;   // spanker: from its luff's foot / head to the mast's axis (ShipSails.Sail.mastFoot/mastHead; none: 0)
        // staysail, four-sided (ShipSails.Sail.quad): its luff on the stay runs from throat up to p1; p0 is its tack
        public int quad;
        public float3 throat;
        // square: the mast behind it (yard frame: x, z of its axis at the head and the foot of the sail); 0 = not known
        public int mast;
        public float2 mastHead, mastFoot;
        // the bowsprit's square sails (MECHANICS.md M2.12): laid back by a wind from ahead about their yard (the frame's x axis
        // through its origin) onto what is behind them (SailShapeJob.backLimits from backAt: BackX × BackR degrees), aftSign:
        // which way the stern is along the frame's z; backWind: how far a full head wind takes the middle, backCorner the
        // corners (radians, already × how hard); backSide: the wind across (-1..1, where it blows to); backHalf, backLength
        public int sprit, backAt;
        public float aftSign, backWind, backCorner, backSide, backHalf, backLength;
        // shot away (MECHANICS.md -> M2.11): the clews torn loose, 0..1 (square: A = at -x, B = at +x; the others: B), torn
        // to rags, and where the wind blows (the mesh's space; its length 0..1 = how hard)
        public float freeA, freeB, rags;
        public float3 blow;
        public float bagA, bagB;        // square: the side edges bag out, the yards having come together there, m
        public float3 shiftA, shiftB;   // square: the clews pulled along by the yard below out of its place, m
        // square: the upper corners torn off the yard, 0..1, and how much of the head goes with them (share);
        // staysail: headA = the tack torn off, headB = its halyard gone: slid down the stay
        public float headA, headB, headShare;
        public float limp;          // 0..1: on a mast that fell, hanging by its weight
        public float3 down;         // the way down then (the mesh's space)
        // a shot through the canvas (#42, looks only): ring waves out from where it went in, like a drop into water.
        // x, y = the point (UV metres), z = seconds since, w = height, m (0 = none); dir = the way the shot flew (mesh space)
        public float4 rip0, rip1;
        public float3 ripDir0, ripDir1;
    }

    /// <summary>
    /// Shapes every sail in parallel (one sail per job index): belly, waves, unrolling, then normals from the grid.
    /// Same shapes ShipSails used to build on the main thread, now Burst-compiled.
    /// </summary>
    [BurstCompile(FloatMode = FloatMode.Fast)]
    public struct SailShapeJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<SailFrame> frames;
        /// <summary>The bowsprit's square sails: how far back the cloth may swing about the yard before it meets the ship,
        /// degrees, BackX across (|x| / half width 0..1) × BackR down (distance from the yard / length, 1/BackR..1); made by
        /// the ship's importer (import_victory_v2.py, "back"). Empty if no sail has one.</summary>
        [ReadOnly] public NativeArray<float> backLimits;
        public const int BackX = 7, BackR = 6;
        public int columns, rows;
        public bool writeUV;

        /// <summary>The radius masts are taken to have, m (a little over the real one: the cloth's own thickness of room).</summary>
        public const float MastRadius = 0.35f;

        /// <summary>
        /// Share of a square sail's setting (0..1) spent unrolling it on the yard; the rest lowers the clews. Taking it in
        /// (9 s) that is 4 s of rolling it up on top (0.3 until 2026-12-12: 2.7 s, the user: too quick after a long fold).
        /// </summary>
        public const float UnrollShare = 0.45f;
        /// <summary>
        /// A square sail is a target for shot once this much is set (ShipSails.SailHittable): kept where it was when the
        /// roll took 0.3 of the setting (MECHANICS.md -> M7.4), so the longer roll changes only the look.
        /// </summary>
        public const float HitShare = 0.3f;
        /// <summary>
        /// How much of a square sail is still rolled up, by the share set (1 = furled). Eased only at the furled end: the
        /// roll starts at speed where the fold leaves off, no pause between them.
        /// </summary>
        public static float RollOf(float deployed) => math.cos(0.5f * Pi * math.saturate(deployed / UnrollShare));
        /// <summary>How far its clews and foot are hauled up to the yard, by the share set (1 = up at the yard); eased only at the set end.</summary>
        /// <summary>A staysail furled in its own canvas lies along this share of its stay from the tack (2 m at least).</summary>
        public const float HeapShareOfStay = 0.4f;
        /// <summary>The final share of a staysail's travel spent tucking its loose edge into the heap.</summary>
        const float StaysailTuckShare = 0.055f;
        const float StaysailHeapLengthScale = 1.3f, StaysailHeapThicknessScale = 0.7f;
        /// <summary>Reference heap length along the stay, m, before shaping its proportions.</summary>
        public static float HeapLength(float luff) => math.min(math.max(HeapShareOfStay * luff, 2f), luff);
        /// <summary>The head gets a start along the stay before the sheet takes the clew out across the wind.</summary>
        public static float StaysailClewSpread(float deployed) => deployed * math.smoothstep(0.075f, 0.31f, deployed);
        /// <summary>
        /// A fore-and-aft sail furled in its own canvas, how much of the cloth at q (0..1, the order it comes out in) is
        /// still in the heap when <paramref name="deployed"/> of it is out (SailCanvas.shader: the same).
        /// </summary>
        public static float InHeap(float q, float deployed) => math.smoothstep(deployed - 0.04f, deployed + 0.04f, 0.04f + 0.92f * q);
        public static float GatherOf(float deployed) => 1f - math.sin(0.5f * Pi * math.saturate((deployed - UnrollShare) / (1f - UnrollShare)));

        [NativeDisableParallelForRestriction] public NativeArray<SailVertex> vertices;
        [NativeDisableParallelForRestriction] public NativeArray<SailUV> uvs;
        [NativeDisableParallelForRestriction] public NativeArray<float3> boundsMin, boundsMax;

        const float Pi = math.PI;

        // A shot through the canvas drags it (#42, the user 2026-12-12: pulled, not ring waves): the cloth round the hole
        // goes along the shot in PullTime, lets go and swings back half as far, on a quarter as far, then is still (each
        // swing SwingHalf long). PullRadius: how wide the patch dragged (m, the cloth there moves e^-1 as far as the hole);
        // RippleMax: the most the canvas is moved by two shots together (m)
        public const float PullTime = 0.1f, SwingHalf = 0.3f, PullRadius = 2.5f, RippleMax = 4f;
        /// <summary>A pull is over this long after its shot (s).</summary>
        public const float RippleLife = PullTime + 2.5f * SwingHalf;

        static float3 Ripple(in SailFrame f, float2 m, float2 u01)
        {
            float3 d = Drop(f.rip0, f.ripDir0, m) + Drop(f.rip1, f.ripDir1, m);
            float l = math.length(d);
            if (l > RippleMax) d *= RippleMax / l;
            // Held still at the edges: the yard, the sheets, the stay
            float edge = math.min(math.min(u01.x, 1f - u01.x), math.min(u01.y, 1f - u01.y));
            return d * math.saturate(edge / 0.12f);
        }

        static float3 Drop(float4 r, float3 dir, float2 m)
        {
            if (r.w <= 0f || r.z >= RippleLife) return float3.zero;
            float d2 = math.distancesq(m, r.xy) / (PullRadius * PullRadius);
            if (d2 > 9f) return float3.zero;
            float swing;
            if (r.z < PullTime) { float k = r.z / PullTime; swing = k * k * (3f - 2f * k); }   // dragged along
            else
            {
                float halves = (r.z - PullTime) / SwingHalf;            // 0: let go at full stretch
                swing = math.cos(Pi * halves) * math.exp2(-halves);     // 1, -1/2, 1/4, then 0 at 2.5
            }
            return dir * (r.w * swing * math.exp(-d2));
        }
        // Square sails: the side edges (leeches) bend this much of what the middle does (cloth, not a rigid frame)
        const float LeechBend = 0.55f;
        // How much the side edges flutter (2026-12-11, the user: 40% less)
        const float SideFlutter = 0.6f;
        // How far a course's clews swing, share of its height
        const float CourseSway = 0.025f;
        // The foot is cut in an arc (roach): the cloth is this much shorter in the middle, share of the height. A course's
        // clews hang lower still (Steel 1794: the foot gored to drop the clews)
        const float Roach = 0.05f, CourseRoach = 0.10f;
        // Nothing holds a course's clews out: tack and sheet lead in to the ship's side. They come in by this share of
        // the half-width, the cloth to spare goes into the belly of the foot
        const float CourseDraw = 0.15f;
        /// <summary>The bend of a full sail in a good wind, radians (<see cref="SailFrame.bend"/> at belly 1).</summary>
        public const float FullBend = 1.6f;

        /// <summary>Column c across the sail, 0..1: closer together at the edges, where the cloth flutters.</summary>
        float Across01(int c)
        {
            float x = (float)c / columns;
            return math.lerp(x, 0.5f - 0.5f * math.cos(Pi * x), 0.35f);
        }

        /// <summary>
        /// Flutter of a free edge, m: waves running along it, at least <paramref name="shortest"/> m long (the grid cannot
        /// carry shorter ones). <paramref name="along"/> = metres along the edge, <paramref name="burst"/>: Burst().
        /// </summary>
        static float EdgeFlutter(in SailFrame f, float along, float shortest, float seed, float burst)
        {
            float k = 2f * Pi / math.max(2.4f, shortest);
            return burst * (math.sin(k * along - f.flutter + f.phase + seed)
                          + 0.35f * math.sin(1.7f * k * along - 2f * f.flutter + seed * 2.3f));
        }

        /// <summary>How high an edge flutters now, m: it comes and goes (once per edge, not per vertex).</summary>
        static float Burst(in SailFrame f, float seed)
        {
            float b = 0.55f + 0.45f * math.sin(0.83f * f.time + f.phase * 2.1f + seed) * math.sin(0.31f * f.time + f.phase + seed * 1.7f);
            return (0.10f + 0.06f * f.hit + 0.35f * f.slack) * b * f.deployed;
        }

        public void Execute(int i)
        {
            var f = frames[i];
            if (f.visible == 0) return;
            int cols1 = columns + 1;
            int n = cols1 * (rows + 1);
            int b = i * n;

            f.burstA = Burst(f, 0.7f);
            f.burstB = Burst(f, 3.9f);
            f.burstFoot = Burst(f, 5.3f);
            int bays = f.squareFestoons != 0 && f.roll > 0f
                ? math.min(math.max(1, columns / 2), f.w0 < 8f ? 4 : 5) : 0;
            for (int c = 0; c <= columns; c++)
            {
                var col = f.kind == 0 ? ColumnOf(f, c, bays) : default;
                for (int r = 0; r <= rows; r++)
                {
                    float3 p;
                    float2 m, u01;
                    switch (f.kind)
                    {
                        case 0:
                            Square(f, col, r, out p, out m, out u01);
                            if (f.sprit != 0) p = SpritBack(f, p);
                            break;
                        case 1 when f.quad != 0: Quad(f, r, c, out p, out m, out u01); break;
                        case 1: Staysail(f, r, c, out p, out m, out u01); break;
                        default: Gaff(f, r, c, out p, out m, out u01); break;
                    }
                    if (f.rip0.w > 0f || f.rip1.w > 0f) p += Ripple(f, m, u01);
                    int idx = b + r * cols1 + c;
                    vertices[idx] = new SailVertex { position = p };
                    if (writeUV) uvs[idx] = new SailUV { metres = m, unit = u01, tieDistance = col.tieDistance };
                }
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

        static float YardPulse(float2 pulse, float delay)
        {
            // A finite travelling pulse with zero displacement and slope at either end.
            float phase = math.saturate((pulse.x - delay) / 0.21f);
            float window = 4f * phase * (1f - phase);
            return pulse.y * window * window;
        }

        /// <summary>A gust hitting the belly adds at most this much to the waves (a gust hits every sail at once: more pulsed them all).</summary>
        const float GustBoost = 0.35f;

        /// <summary>
        /// A square sail, row r = a fixed line of its cloth (0 = head at the yard, 1 = foot). Three stages blend:
        ///  - set: cloth of constant length bent by the wind, its foot rising as it bends, the clews held by the sheets
        ///    (MECHANICS.md -> M7.4; the bend comes as the clews are sheeted home);
        ///  - gathered (clewlines, buntlines): the clews and foot hauled up to the yard on its fore side, the corners first
        ///    and inward, so the sail folds in two and the bend hangs in festoons between the lines;
        ///  - rolled: the folded sail taken up over the yard and rolled into a spiral on top of it, the foot first (the core).
        /// </summary>
        void Square(in SailFrame f, in Column col, int r, out float3 p, out float2 m, out float2 u01)
        {
            float height = col.height;
            float a = (float)r / rows;                  // where in the cloth: 0 head .. 1 foot
            float arch = 4f * a * (1f - a);             // 0 at the head and the foot, 1 half way
            float u = col.u, across = col.across, gu = col.gu, g = f.gather;
            float set = 1f - g;

            // --- hanging (set .. gathered)
            float halfWidth = math.lerp(f.w0, f.w1, a);
            float halfHere = math.lerp(halfWidth, f.w0 * math.lerp(1f, GatheredFootWidthShare, a), gu);
            // The arc of the column (ColumnOf), down from the yard and out from it
            math.sincos(col.from - col.turn * a, out float sn, out float cs);
            float pinned = a * col.corner;
            float down = col.perTurn * (col.sinFrom - sn) + col.pull.x * a;
            float arc = col.perTurn * (cs - col.cosFrom);
            float lean = math.abs(arc) * f.windAcross * f.sideShift * (1f - pinned);
            float belly = arc + col.pull.y * a;
            // A course's clews swing on their ropes, the lower part of the sail with them
            down += col.sway.x * a * a;
            belly += col.sway.y * a * a;
            // The side edges are drawn in a little by the belly
            halfHere *= 1f - (0.05f * math.saturate(math.abs(f.bend) / FullBend) * arch + (f.sheetPlay > 1f ? CourseDraw * a : 0f)) * set;
            float edge = math.max(a, math.abs(u));
            float alongFlow = u * (f.w0 + f.w1) * 0.5f * f.flowSign + a * height * 0.35f;
            float wave = Wave(f, alongFlow) * Mod(f, a * height);
            float wobble = f.depth * wave * Amp(f, edge) * (0.5f + 0.5f * across) * a * (1f - pinned) + 0.04f * g * wave * a;   // gathered: a little flap
            if (f.yardPulse.y != 0f || f.yardPulsePrevious.y != 0f)
            {
                float delay = a * math.clamp(height / 24f, 0.20f, 0.48f);
                float pulse = math.clamp(YardPulse(f.yardPulse, delay) + YardPulse(f.yardPulsePrevious, delay), -0.60f, 0.60f);
                float clews = math.smoothstep(0.70f, 1f, a) * math.smoothstep(0.72f, 1f, math.abs(u));
                wobble += pulse * math.smoothstep(0f, 0.16f, a) * (1f - clews) * (1f - 0.15f * a);
            }
            // The free edges flutter: the side edges (the lee one, where the wind leaves the sail, more), and the foot
            float side = SideFlutter * set * col.side * arch;
            if (side > 0.01f) wobble += side * EdgeFlutter(f, a * height, 5f * height / rows, u > 0f ? 0.7f : 3.9f, u > 0f ? f.burstA : f.burstB);
            float foot = 0.8f * set * math.smoothstep(0.75f, 1f, a) * math.saturate(across * 3f);
            if (foot > 0.01f) wobble += foot * EdgeFlutter(f, u * halfWidth * f.flowSign, 9f * halfWidth / columns, 5.3f, f.burstFoot);
            float x = math.lerp(f.p0.x, f.p1.x, a * set) + u * halfHere + lean;
            p = new float3(x, f.p0.y - down, math.lerp(f.p0.z, f.p1.z, a * set) + f.bowSign * (belly + wobble));
            if (gu > 0f)
            {
                // Clewed up (MECHANICS.md -> M7.4): the lines on its fore side haul the foot up to the yard, so the sail
                // folds in two. Down from the yard, round a soft bend, up again in front to the foot; the cloth keeps its
                // length, so where the foot sags between the lines (festoons) the bend hangs lower too
                float hf = math.lerp(height, FootUnderYard + col.foldSag, gu);    // the foot, m below the yard
                float rho = gu * math.clamp(0.06f * height, 0.25f, 0.6f);         // the bend: half the gap between the layers
                float leg = 0.5f * (height + hf + (2f - Pi) * rho) - rho;         // straight down to the bend
                float s = a * height, vy, vz;
                if (s <= leg || rho < 1e-4f) { vy = s; vz = 0f; }
                else if (s <= leg + Pi * rho)
                {
                    math.sincos((s - leg) / rho, out float sb, out float cb);
                    vy = leg + rho * sb;
                    vz = rho * (1f - cb);
                }
                else { vy = 2f * leg + Pi * rho - s; vz = 2f * rho; }
                // The wind stays in it: both layers belly out downwind together (so one never goes through the other), the
                // most at the bend, where the doubled cloth is a bag; and flap a little
                float hang = math.max(leg + rho, 0.1f);
                // and it breathes (the user: a still bag looked stuck): gusts fill and empty it, and a slow wave runs
                // along it downwind, ~10 m long, ~2 m/s, so one end swells while the other slackens
                float gustIn = 0.85f + 0.2f * math.sin(1.1f * f.time + f.phase) + 0.1f * math.sin(2.7f * f.time + 2f * f.phase);
                float runs = math.sin(0.63f * u * halfWidth * f.flowSign - 1.3f * f.time + 1.7f * f.phase);
                float breathe = gustIn * (1f + 0.35f * runs);
                float bag = (f.foldBag * hang * (0.75f + 0.25f * across) * breathe + 0.25f * gu * across) * math.sin(0.5f * Pi * math.saturate(vy / hang));
                // While the lines haul it up (or it is let down) the cloth is slack and flogs (the user): the most halfway,
                // the most at the bend, with the wind; folded up to the yard it is held again
                float slackNow = 4f * gu * (1f - gu);
                if (slackNow > 0.01f)
                {
                    // each sail its own: a beat of its own rate (0.55..1.15 Hz, a steady rate, so it never jumps) over the
                    // ship's flutter, and a slow swell of its own (8..16 s) that has one sail flog while its neighbour
                    // only stirs (the user: all the sails of a mast flogging alike looked strange)
                    float own = math.frac(math.sin(f.phase * 12.9898f + 4.1f) * 43758.547f);
                    float beat = 2f * Pi * (0.55f + 0.6f * own) * f.time;
                    float flap = 0.45f * math.sin(f.flutter - 4f * vy / hang + 1.3f * u + f.phase)
                               + 0.75f * math.sin(beat - 3.3f * vy / hang + (1f + own) * u + 5f * own)
                               + 0.3f * math.sin(1.7f * beat - 7f * vy / hang - 2.6f * u);
                    float swell = 0.6f + 0.4f * math.sin(2f * Pi * f.time / (8f + 8f * own) + 6.3f * own)
                                       * math.sin(2f * Pi * f.time / (5f + 4f * own) + f.phase);
                    float windIn = 0.15f + math.saturate(math.abs(f.foldBag) * 3.6f);
                    wobble += slackNow * windIn * swell * math.min(0.08f * hang, 0.45f) * flap * math.saturate(vy / hang + 0.3f);
                }
                float3 folded = new float3(x, f.p0.y - vy, f.p0.z + f.bowSign * (vz + bag + wobble));
                // The sheeted shape gives way to the fold in the first third of the clewing up
                float w = math.saturate(gu * 3f);
                p = math.lerp(p, folded, w * w * (3f - 2f * w));
            }

            p += math.lerp(f.shiftA, f.shiftB, (u + 1f) * 0.5f) * (a * set);
            int lead = u < 0f ? 1 : 2;
            if ((f.courseLeads & lead) != 0 && set > 0f)
            {
                float3 toward = (lead == 1 ? f.p2 : f.p3) - p;
                float travel = math.min(0.045f * height, 0.16f * math.length(toward));
                p += math.normalizesafe(toward) * (travel * col.corner * a * a * set * set);
            }
            p.z += f.bowSign * math.lerp(f.bagA, f.bagB, (u + 1f) * 0.5f) * arch * set;
            if (f.headA + f.headB > 0.01f && set > 0.01f)
            {
                // An upper corner torn off the yard: that much of the head falls forward over the sail, folding about the
                // line from where the head still holds to the clew
                float v = (u + 1f) * 0.5f, far = f.headShare;
                p = Droop(f, p, f.p0 + new float3((2f * far - 1f) * f.w0, 0f, 0f), f.p1 - new float3(f.w1, 0f, 0f) + f.shiftA,
                          f.p0 - new float3(f.w0, 0f, 0f), 1f - v / far - a, f.headA * set);
                p = Droop(f, p, f.p0 - new float3((2f * far - 1f) * f.w0, 0f, 0f), f.p1 + new float3(f.w1, 0f, 0f) + f.shiftB,
                          f.p0 + new float3(f.w0, 0f, 0f), 1f - (1f - v) / far - a, f.headB * set);
            }
            if (f.freeA + f.freeB > 0.01f && set > 0.01f)
            {
                // Clews torn loose: one — its half of the sail folds about the line from its yardarm to the clew still
                // held; both — the whole sail streams from the yard
                float both = f.freeA * f.freeB, v = (u + 1f) * 0.5f;
                float3 headA = f.p0 - new float3(f.w0, 0f, 0f), headB = f.p0 + new float3(f.w0, 0f, 0f);
                float3 clewA = f.p1 - new float3(f.w1, 0f, 0f), clewB = f.p1 + new float3(f.w1, 0f, 0f);
                p = Flap(f, p, headB, clewA, clewB, math.saturate(v + a - 1f), (f.freeB - both) * set, 1.3f);
                p = Flap(f, p, headA, clewB, clewA, math.saturate(a - v), (f.freeA - both) * set, 4.4f);
                p = Flap(f, p, headA, headB, f.p1, a, both * set, u * (1.2f + 4f * f.rags));
            }

            if (f.limp > 0f) p = math.lerp(p, Hang(f, f.p0 + new float3(u * f.w0, 0f, 0f), new float3(1f, 0f, 0f), a, height, u), f.limp * set);

            if (f.mast != 0)
            {
                // Laid back against the mast by a wind from ahead: the cloth stops at its fore side and drapes from there
                // to both sides (flat for a column's width, so that no edge of the grid cuts through)
                float2 axis = math.lerp(f.mastHead, f.mastFoot, a);
                float beside = math.max(math.abs(p.x - axis.x) - 0.7f * (f.w0 + f.w1) / columns, 0f);
                float front = f.bowSign * axis.y + MastRadius - 0.6f * beside;
                if (f.bowSign * p.z < front) p.z = f.bowSign * front;
            }

            if (f.roll > 0f)
            {
                // --- rolled around the yard: a spiral of 1.15 turns, the foot at the core, the head out at the yard
                float3 rolled = RollPoint(f, 1f - a, col);
                // Rolling up takes the foot first; the head (already at the yard) last
                float w = math.saturate(f.roll * 1.5f - (1f - a) * 0.5f);
                w = w * w * (3f - 2f * w);
                // On its way the cloth goes round in front of the yard, not through it
                float3 over = new float3(0f, 0f, f.bowSign * 0.5f * f.rollRadius) * math.sin(Pi * w) * math.saturate(a * 4f);
                p = math.lerp(p, rolled, w) + over;
            }
            m = new float2(u * halfWidth, a * height);
            u01 = new float2((u + 1f) * 0.5f, a);
        }

        /// <summary>
        /// The part of a sail that has lost its corner flaps about the line a–b that still holds: turned downwind about it,
        /// waves running out to the loose corner. <paramref name="corner"/> = where that corner was; q = 0 at the line .. 1 at it.
        /// </summary>
        static float3 Flap(in SailFrame f, float3 p, float3 a, float3 b, float3 corner, float q, float amount, float seed)
        {
            if (amount < 0.01f || q <= 0f) return p;
            float3 n = math.normalizesafe(b - a), r = p - a;
            float3 lift = math.normalizesafe(math.cross(n, corner - a));
            float downwind = math.dot(lift, f.blow);
            float hard = math.length(f.blow);
            float wave = math.sin(f.flutter - 3f * q + f.phase + seed) + 0.4f * math.sin(2f * f.flutter - 6f * q + seed * 2f);
            float angle = amount * math.smoothstep(0f, 0.6f, q) * (1.25f * downwind + (0.1f + (0.28f + 0.1f * f.rags) * hard) * wave);
            math.sincos(angle, out float sn, out float cs);
            return a + r * cs + math.cross(n, r) * sn + n * (math.dot(n, r) * (1f - cs));
        }

        /// <summary>
        /// The upper corner of a square sail torn off the yard: the cloth above the line a–b sinks toward it and bags out
        /// forward, its loose edge flapping. Only ever moved toward the line and fore and aft, so it cannot go through
        /// itself (folded over it did). q as in Flap.
        /// </summary>
        static float3 Droop(in SailFrame f, float3 p, float3 a, float3 b, float3 corner, float q, float amount)
        {
            if (amount < 0.01f || q <= 0f) return p;
            float2 n = math.normalizesafe(b.xy - a.xy), off = new float2(-n.y, n.x);
            if (math.dot(off, corner.xy - a.xy) < 0f) off = -off;
            float above = math.dot(p.xy - a.xy, off);
            if (above <= 0f) return p;
            float along = math.dot(p.xy - a.xy, n);
            float wave = math.sin(f.flutter - 3f * q + 0.7f * along + f.phase) + 0.4f * math.sin(2f * f.flutter - 6f * q + 1.3f * along);
            p.xy -= off * (above * 0.72f * amount);
            p.z += f.bowSign * above * amount * (0.2f + 0.1f * math.sin(2.1f * along + f.phase) + (0.013f + 0.053f * math.length(f.blow)) * wave);
            return p;
        }

        /// <summary>
        /// Canvas hanging free from its yard on a mast that fell: down from the point of the yard it is bent to, whichever
        /// way the yard lies (on end: along it, held off a little), blown downwind and flapping. t = 0 at the yard .. 1 at the foot.
        /// </summary>
        static float3 Hang(in SailFrame f, float3 from, float3 yard, float t, float height, float u)
        {
            float onEnd = math.dot(f.down, yard);
            float hard = math.length(f.blow);
            // The wind lifts the foot most, and lets it fall and lifts it again
            float gust = 0.75f + 0.25f * math.sin(1.1f * f.time + f.phase) + 0.15f * math.sin(2.7f * f.time + 2f * f.phase);
            float3 dir = math.normalizesafe(f.down + new float3(0f, -0.35f * onEnd * onEnd, 0f) + f.blow * ((0.35f + 0.75f * t) * gust));
            float3 off = math.normalizesafe(math.cross(yard, dir));
            float flap = math.sin(f.flutter - 5f * t + 1.5f * u + f.phase) + 0.45f * math.sin(2f * f.flutter - 9f * t - 3f * u);
            float wave = t * (math.min(0.07f * height, 0.5f) * math.sin(6.5f * u + f.phase) + math.min(0.14f * height, 1.2f) * (0.1f + hard) * flap);
            return from + dir * (t * height) + off * wave;
        }

        /// <summary>What one column of a square sail's cloth has in common from head to foot.</summary>
        struct Column
        {
            public float height, u, across, gu, corner, side;
            public float foldSag, rollU, rollDepth;                // separate profiles for the gathered foot and the roll
            public float heap;
            public float tieDistance;
            public float from, turn, sinFrom, cosFrom, perTurn;     // the arc: slope at the yard, how far it turns, metres per radian
            public float2 pull, sway;                               // at the foot, m (down, out)
        }

        Column ColumnOf(in SailFrame f, int c, int bays)
        {
            Column k;
            k.height = math.max(f.p0.y - f.p1.y, 0.1f);
            k.u = Across01(c) * 2f - 1f;
            k.rollU = k.u;
            k.rollDepth = 0f;
            k.tieDistance = 2f;
            if (bays > 0)
                SquareBay(f, c, bays, k.height, out k.rollU, out k.rollDepth, out k.tieDistance);
            k.foldSag = f.gather > 0f ? GatheredFootSag(f, k.u, k.height) : 0f;
            float u = k.u;
            float across = k.across = 1f - u * u;
            k.corner = u * u * u * u * (1f - (u < 0f ? f.freeA : f.freeB));   // a clew torn loose is held by nothing
            k.side = math.smoothstep(0.7f, 1f, math.abs(u)) * (0.75f + 0.25f * math.sign(u * f.flowSign));
            k.heap = f.roll > 0f && bays == 0 ? HeapAt((u + 1f) * f.w0, f.phase) : 1f;
            // The corners come up sooner and go in toward the middle of the yard; the middle of the foot hangs lowest
            k.gu = math.saturate(f.gather * (1f + 0.35f * math.abs(u)));
            // The cloth does not stretch: going down a column it only turns, evenly (an arc of constant length), so the more
            // it bends the higher its foot comes up. The side edges bend less than the middle
            float turn = f.bend * (LeechBend + (1f - LeechBend) * across) * (1f + f.skew * u) / (1f + math.abs(f.skew) * 0.25f);
            k.turn = turn = math.abs(turn) < 0.01f ? 0.01f : turn;
            bool loose = f.sheetPlay > 1f;                          // a course: its clews hang on ropes
            float tilt = f.footBelly * (f.bend / FullBend) * (loose ? math.lerp(0.06f, 0.5f, across) : 0.25f * across);
            k.from = turn * 0.5f + tilt;
            k.perTurn = k.height * (f.cut - (loose ? CourseRoach : Roach) * across) / turn;
            math.sincos(k.from, out k.sinFrom, out k.cosFrom);
            math.sincos(k.from - turn, out float sinEnd, out float cosEnd);
            // The clews: no farther than sheetPlay from the yardarm below (a course: from where its tack and sheet lead)
            float2 off = new float2(k.height - k.perTurn * (k.sinFrom - sinEnd), -k.perTurn * (cosEnd - k.cosFrom));
            float offLen = math.length(off);
            k.pull = off * (math.max(offLen - f.sheetPlay, 0f) / math.max(offLen, 1e-4f)) * k.corner;
            k.sway = 0f;
            if (loose)
            {
                // Each clew on its own: up and forward together (it rides the arc its ropes allow), more in a gust
                float own = math.lerp(math.sin(1.15f * f.time + f.phase) + 0.5f * math.sin(2.7f * f.time + 1.3f * f.phase),
                                      math.sin(1.3f * f.time + f.phase + 2.2f) + 0.5f * math.sin(2.4f * f.time + f.phase), (u + 1f) * 0.5f);
                float far = k.height * CourseSway * (1f + f.hit) * (0.35f + 0.65f * math.abs(u)) * (1f - f.gather);
                k.sway = new float2(-0.5f, 1f) * (own * far);
            }
            return k;
        }

        /// <summary>
        /// Put columns on the ties and sample each rounded drape on either side of its broadest point.
        /// </summary>
        void SquareBay(in SailFrame f, int c, int bays, float height, out float u, out float depth, out float tieDistance)
        {
            int bay = math.min(c * bays / columns, bays - 1);
            int first = (bay * columns + bays - 1) / bays;
            int end = ((bay + 1) * columns + bays - 1) / bays;
            float sample = (float)(c - first) / (end - first);
            float skew = 0.11f * math.sin(4.47f * bay + f.phase + 0.8f);
            float t = sample + skew * (4f * sample * (1f - sample));

            float lo = BayLine(bay, bays, f.phase), hi = BayLine(bay + 1, bays, f.phase);
            float span = hi - lo;
            u = 2f * math.lerp(lo, hi, t) - 1f;
            // Only the narrow joins between drapes get a gasket.
            float toLeft = bay == 0 ? 1f : t * span;
            float toRight = bay == bays - 1 ? 1f : (1f - t) * span;
            tieDistance = 2f * f.rollHalf * math.min(toLeft, toRight);
            float center = 1f - math.smoothstep(0.32f, 1f, math.abs(u));
            float pinched = math.lerp(0.012f, 0.102f, center);
            float loose = math.lerp(0.125f, 0.20f, 0.5f + 0.5f * math.sin(5.09f * bay + 1.8f * f.phase));
            float drape = math.smoothstep(0f, 0.86f, math.sin(Pi * sample));
            depth = height * (pinched + (loose - 0.102f) * center * drape);
        }

        static float BayLine(int line, int bays, float phase)
        {
            if (line == 0 || line == bays) return (float)line / bays;
            float x = (line + 0.25f * math.sin(3.87f * line + phase)) / bays;
            return x - 0.06f * math.sin(2f * Pi * x);
        }

        static float GatheredFootSag(in SailFrame f, float u, float height)
        {
            float lines = math.clamp(math.round(2f * f.w0 / 6f), 2f, 4f);
            float gap = 2f / (lines + 1f);
            float t = math.frac((u + 1f) / gap);
            float edge = math.abs(2f * t - 1f);
            return math.min(0.3f * gap * f.w0, 0.45f * height) * (0.8f + 0.4f * (1f - u * u)) * (1f - edge * edge);
        }

        /// <summary>How far under the yard a clewed-up sail's foot comes where a line holds it, m.</summary>
        const float FootUnderYard = 0.35f;
        const float GatheredFootWidthShare = 0.72f;

        /// <summary>A point of the roll on the yard: t = 0 core .. 1 the outer turn (meets the yard), u across the sail.</summary>
        static float3 RollPoint(in SailFrame f, float t, in Column col)
        {
            float u = col.rollU;
            float th = -(1f - t) * 2f * Pi * RollTurns;
            math.sincos(th, out float sn, out float cs);
            if (f.squareFestoons != 0)
            {
                // Unroll from the same shape that is visible on the yard. The outer seam hugs the yard and the
                // hanging section is deeper than it is wide, including in the pinches bound by the gaskets.
                float layer = 0.63f + 0.37f * t;
                float depth = col.rollDepth * layer * math.lerp(1f, Lump(u, th, f.phase), 0.18f);
                float down = 0.57f * (1f - cs) * depth;
                float fore = f.bowSign * (0.30f * sn + 0.07f * (1f - cs)) * depth;
                // The foot is already gathered inward when it enters the core. Keep its axial position and let
                // the wider outer cloth wrap around it, all the way to the yardarms at the head.
                float coreX = col.u * (f.w0 * GatheredFootWidthShare);
                float rollX = math.lerp(coreX, u * f.rollHalf, math.smoothstep(0f, 0.72f, t));
                return new float3(f.p0.x + rollX, f.p0.y - down, f.p0.z + fore);
            }
            float bunt = 0.5f + 0.5f * math.sqrt(math.max(1f - u * u, 0f));     // fatter in the middle (the bunt)
            // e1 points from the roll's middle to the yard, e2 across it
            float2 toYard = new float2(f.p0.y - f.rollCentre.y, f.p0.z - f.rollCentre.z);
            float l = math.length(toYard);
            float2 e1 = l > 1e-4f ? toYard / l : new float2(-1f, 0f);
            float2 e2 = new float2(-e1.y, e1.x);
            float2 d = e1 * cs + e2 * sn;                                         // (y, z)
            float lump = Lump(u, th, f.phase);
            // The outer cloth sags down over the fore side under its weight; the side on the yard lies flatter.
            float2 sag = math.normalize(new float2(-0.75f, 0.66f * f.bowSign));
            float hang = math.max(math.dot(d, sag), 0f);
            float shape = (1f + 0.45f * hang * math.sqrt(hang)) * (1f - 0.15f * math.max(math.dot(d, e1), 0f));
            float rho = f.rollRadius * bunt * lump * math.lerp(1f, col.heap, t) * shape * (0.3f + 0.7f * t);
            return new float3(f.p0.x + u * f.rollHalf, f.rollCentre.y + d.x * rho, f.rollCentre.z + d.y * rho);
        }

        /// <summary>Turns of a furled roll from its core to the outside (SailCanvas.shader: ROLL_TURNS).</summary>
        public const float RollTurns = 1.15f;

        /// <summary>
        /// How big the lump of furled cloth is <paramref name="metres"/> along the roll or heap: pinched by a gasket every
        /// 2.4 m, bulging between, each lump a little its own; smooth between (2026-12-12: from one grid line to the next
        /// it made a saw on the spanker's heap, its rows 0.5 m apart).
        /// </summary>
        static float HeapAt(float metres, float phase)
        {
            float s = metres / 1.2f, i = math.floor(s), k = s - i;
            return math.lerp(HeapStep(i, phase), HeapStep(i + 1f, phase), k * k * (3f - 2f * k));
        }

        static float HeapStep(float i, float phase)
        {
            float h = math.frac(math.sin(i * 12.9898f + phase * 78.233f) * 43758.547f);
            return (math.frac(i * 0.5f) < 0.25f ? 0.84f : 1.12f) * (0.88f + 0.24f * h);
        }

        /// <summary>Uneven furled cloth: x along the bundle (-1..1), ang the angle round it (radians, smooth from row to row).</summary>
        static float Lump(float x, float ang, float phase) =>
            1f + 0.14f * math.sin(x * 11f + ang + phase) * math.sin(x * 5.3f - 0.5f * ang + 1.3f)
               + 0.06f * math.sin(x * 23f + 2f * ang) * math.sin(x * 9f - ang + 1.3f);

        /// <summary>
        /// The spanker's heap lies against the back of the mast, with its fuller foot resting on the boom.
        /// v runs from the gaff to the boom; t follows one closed fold, out from its support and back in.
        /// </summary>
        static float3 GaffHeapPoint(in SailFrame f, float3 top, float3 dir, float3 side, float mastLen, float v, float t, float left)
        {
            float along = v * mastLen;
            float3 axis = top + dir * along + side * MastRadius;
            float3 across = math.normalizesafe(math.cross(dir, side));
            const float boomBend = 0.76f;
            if (v > boomBend)
            {
                float3 boom = f.p3 - f.p0;
                float boomLen = math.length(boom);
                float reach = math.min(0.16f * boomLen, 0.13f * mastLen);
                float3 boomDir = math.normalizesafe(boom, side);
                float drop = (1f - boomBend) * mastLen;
                float3 a = top + dir * (boomBend * mastLen) + side * MastRadius;
                float3 b = a + dir * (0.60f * drop);
                float3 end = f.p0 + boomDir * reach;
                float3 c = end - boomDir * (0.52f * reach);
                float s = (v - boomBend) / (1f - boomBend);
                float3 first = math.lerp(math.lerp(a, b, s), math.lerp(b, c, s), s);
                float3 second = math.lerp(math.lerp(b, c, s), math.lerp(c, end, s), s);
                float onBoom = math.smoothstep(0.1f, 0.90f, left) * math.smoothstep(0f, 0.5f, boomLen);
                axis = math.lerp(axis, math.lerp(first, second, s), onBoom);
                float3 tangent = math.normalizesafe(math.lerp(dir, math.normalizesafe(second - first, dir), onBoom), dir);
                side = math.normalizesafe(math.cross(across, tangent), side);
                across = math.normalizesafe(math.cross(tangent, side), across);
            }

            // A gentle bias toward the foot. Keep substantial canvas through the middle, where a staysail is already thin.
            float taper = (0.65f + 0.35f * math.sin(Pi * v)) * math.lerp(0.73f, 1.25f, math.smoothstep(0.12f, 0.86f, v));
            taper *= math.lerp(1f, 0.64f, math.smoothstep(0.91f, 1f, v));
            float radius = f.furlRadius * math.sqrt(math.max(left, 0f)) * taper;
            // Pin both edges to the support. An open spiral leaves a long lip standing away from the mast and boom.
            float angle = 2f * Pi * t;
            math.sincos(angle, out float sn, out float cs);
            float fold = 0.5f * (1f - cs);
            float rho = radius * Lump(v * 2f - 1f, angle, f.phase) * HeapAt(along, f.phase);
            return axis + rho * (side * (1.50f * fold) + across * ((0.69f + 0.14f * fold) * sn));
        }

        static float StaysailHeapAlong(float cloth)
        {
            // Most of the cloth fits in the wide foot. Only the last part reaches up the thin sleeve.
            float square = cloth * cloth;
            float fourth = square * square;
            return 0.17f * cloth + 0.83f * fourth * fourth;
        }

        static float3 StaysailHeapPoint(in SailFrame f, float3 dir, float heapLen, float cloth, float t, float left, float leftRoot, float packed) =>
            StaysailHeapPoint(f, f.p0, dir, heapLen, cloth, t, left, leftRoot, packed);

        static float3 StaysailHeapPoint(in SailFrame f, float3 foot, float3 dir, float heapLen, float cloth, float t, float left, float leftRoot, float packed)
        {
            float3 side = math.normalizesafe(new float3(0f, -1f, 0f) + dir * dir.y, new float3(0f, 0f, -1f));
            float3 across = math.cross(dir, side);
            float k = StaysailHeapAlong(cloth);
            float3 centre = foot + dir * (k * heapLen);

            float lower = (0.46f + 0.54f * math.smoothstep(0f, 0.22f, k)) * (1f - math.smoothstep(0.2f, 0.65f, k));
            float radius = StaysailHeapThicknessScale * f.furlRadius * math.sqrt(leftRoot) * (math.lerp(0.28f, 0.09f, k) + 1.65f * lower);
            // Tuck the ends into the heap. While it is open, leave the section feeding out of the heap broad.
            float lowerEnd = math.sqrt(math.smoothstep(0f, 0.105f, k));
            float upperEnd = math.sqrt(math.saturate((left - cloth) / 0.08f));
            radius *= lowerEnd * math.lerp(1f, upperEnd, packed);
            // Broad pinches in the mesh, with two narrow ropes drawn at their centres (SailCanvas.shader).
            float tie = math.min(math.abs(cloth - 0.44f), math.abs(cloth - 0.69f));
            radius *= 1f - 0.29f * (1f - math.smoothstep(0.006f, 0.105f, tie)) * math.smoothstep(0.02f, 0.11f, left - cloth);
            // The section leaves the stay and folds back to it in one smooth loop. The luff sits on the stay in
            // both shapes, and the free edge is tucked into the same inner crease until that section opens.
            float angle = 2f * Pi * t;
            math.sincos(angle, out float sn, out float cs);
            float fold = 0.5f * (1f - cs);
            float lump = 1f + lower * (0.17f * math.sin(13f * k + 2f * angle + f.phase)
                                     + 0.10f * math.sin(25f * k - 3f * angle));
            float depth = (1.24f - 0.135f * lower) * fold;
            float width = (0.635f + 0.17f * lower + 0.127f * fold) * sn;
            return centre + (radius * lump) * (side * depth + across * width);
        }

        void Staysail(in SailFrame f, int r, int c, out float3 p, out float2 m, out float2 u01)
        {
            // Hoisted up the stay: the whole triangle grows from the tack
            float luff = math.distance(f.p0, f.p1);
            float foot = math.distance(f.p0, f.p2);
            float t = (float)r / rows;                  // 0 on the stay, 1 at the clew
            float sL = Across01(c);                     // 0 at the tack, 1 at the head (the cloth)
            // Furled in its own canvas (MECHANICS.md -> M7.4): hoisting, the head comes up out of the heap first; the
            // cloth out of it makes the triangle (sS: where in it), the rest is still in the heap
            float heapNow = 0f, sS = sL, packed = 0f;
            if (f.ownFurl != 0)
            {
                packed = 1f - math.smoothstep(0f, StaysailTuckShare, f.deployed);
                heapNow = math.lerp(InHeap(1f - sL, f.deployed), 1f, packed);
                sS = f.deployed > 0f ? math.saturate(1f - (1f - sL) / f.deployed) : 0f;
            }
            p = math.lerp(math.lerp(f.p0, f.p1, sS), f.p2, t);
            // From the stay to the clew every thread is the same arc; the edges start flatter. They all come into the clew
            // at one slope, the one the sheet carries on from there (ShipSails.StaysailFrame)
            float belly = f.w0 * 4f * t * (1f - t) * math.lerp(math.lerp(0.25f, 1f, math.sin(Pi * sS)), 1f, t);
            // The grid closes in on the clew (t = 1), held by the sheet: the waves fade out before it instead of piling
            // into the corner; they are strongest along the free foot and leech in between
            float clew = math.lerp(math.saturate((1f - t) * 2.5f), 1f, f.freeB);   // (torn loose it is free to wave)
            float wobble = f.depth * Wave(f, t * foot) * Mod(f, sS * luff) * Amp(f, t * clew) * math.min(t * 4f, 1f) * clew;
            float free = math.smoothstep(0.75f, 1f, math.abs(sS * 2f - 1f)) * math.sin(Pi * t);      // the foot and the leech
            if (free > 0.01f) wobble += SideFlutter * free * EdgeFlutter(f, t * foot, 5f * foot / rows, sS > 0.5f ? 1.1f : 4.2f, sS > 0.5f ? f.burstA : f.burstB);
            // Streaming from the stay like a flag
            if (f.freeB > 0.01f)
                belly += f.freeB * foot * t * (0.03f + 0.09f * math.length(f.blow))
                       * (math.sin(f.flutter - 5f * t + 1.5f * sS + f.phase) + 0.4f * math.sin(2f * f.flutter - 9f * t + (3f + 5f * f.rags) * sS));
            if (f.headB > 0.01f)
                // Slid down the stay: the cloth to spare hangs in folds across it
                wobble += f.headB * math.sin(Pi * t) * 0.05f * foot * (math.sin(17f * sS + f.phase) + 0.6f * math.sin(f.flutter - 4f * t + 5f * sS));
            p += f.p3 * (belly + f.leeward * wobble);
            // The tack torn off: the sail holds by the head and the sheet, the corner flaps
            p = Flap(f, p, f.p1, f.p2, f.p0, (1f - sS) * (1f - t), f.headA, 0.6f);
            if (f.ownFurl != 0)
            {
                // The cloth out of the heap hangs from the stay above it, from the heap's top up (2026-12-12: grown from
                // the tack it came back down through the heap and through itself); the heap below, under the stay, the
                // cloth in it in the order it comes out
                float heapLen = math.min(luff, StaysailHeapLengthScale * HeapLength(luff));
                float left = 1f - f.deployed;
                float3 dir = (f.p1 - f.p0) / math.max(luff, 0.1f);
                float leftRoot = math.sqrt(math.max(left, 0f));
                // The mouth retreats as the heap pays out, but the head is pulled up the stay on its own path.
                float mouth = StaysailHeapAlong(left) * heapLen;
                float head = math.lerp(heapLen, luff, f.deployed);
                float foldedAlong = StaysailHeapAlong(sL) * heapLen;
                float luffAlong = math.lerp(math.min(foldedAlong, mouth), head, sS);
                float luffShift = luffAlong - luff * f.deployed * sS;
                // Start the loose corner beside the broad part of the heap. It moves outward as the sail spreads,
                // with the sheet appearing only when the corner has cleared the bundle (ShipSailRopes).
                float spread = StaysailClewSpread(f.deployed);
                float3 clewStart = dir * (0.23f * heapLen);
                float3 clewShift = clewStart * (1f - spread) + (f.p2 - f.p0) * (spread - f.deployed);
                p = f.p0 + (p - f.p0) * f.deployed + math.lerp(dir * luffShift, clewShift, t);
                if (heapNow > 0f)
                {
                    // Each section peels off from its original position. Clamping the sections that begin to open
                    // to the moving mouth piles them all into one lip and pulls the head down with it.
                    float3 heap = StaysailHeapPoint(f, dir, heapLen, sL, t, left, leftRoot, packed);
                    p = math.lerp(p, heap, heapNow);
                }
            }
            else p = f.p0 + (p - f.p0) * f.deployed;
            m = new float2(sL * luff, t * foot);
            u01 = new float2(sL, t);
        }

        /// <summary>
        /// A four-sided staysail (MECHANICS.md M2.12): rows from the stay (throat .. head) to the foot (tack .. clew), the cloth
        /// from the fore edge to the after one. The tack is fast, the clew swings on its sheet (ShipSails.StaysailFrame), so the
        /// cloth twists from the fore edge, flat over the tack, to the after one, out with the clew. Furled, it goes down its
        /// stay into a heap at the throat, as a jib into its tack.
        /// </summary>
        /// <summary>
        /// A bowsprit's square sail in a wind from ahead (the user, #271: its own kind of sail): every point of the cloth swings
        /// back about the yard, the corners much further than the middle, the windward one further still, but no further than
        /// what is behind it there (the bowsprit's ropes, the ship's head: backLimits, the cloth bending round them).
        /// </summary>
        float3 SpritBack(in SailFrame f, float3 p)
        {
            if (f.backWind <= 0f && f.backCorner <= 0f) return p;
            float a = -p.y, b = f.aftSign * p.z;
            float r = math.sqrt(a * a + b * b);
            if (r < 0.05f) return p;
            float u = math.saturate(math.abs(p.x) / math.max(f.backHalf, 0.1f));
            float windward = math.saturate(1f - f.backSide * math.sign(p.x) * 0.5f);     // the side the wind comes from
            float swing = math.lerp(f.backWind, f.backCorner, u * u) * math.lerp(1f, 1.5f * windward, u);
            float limit = math.radians(BackLimit(f.backAt, u, r / math.max(f.backLength, 0.1f)));
            float now = math.atan2(b, a);
            float to = math.min(now + swing, limit);     // (a belly already further back stops there too)
            return new float3(p.x, -r * math.cos(to), f.aftSign * r * math.sin(to));
        }

        float BackLimit(int at, float u, float v)
        {
            if (at < 0 || at + BackX * BackR > backLimits.Length) return 90f;
            float fx = u * (BackX - 1), fr = math.clamp(v * BackR - 1f, 0f, BackR - 1);
            int x0 = math.min((int)fx, BackX - 2), r0 = math.min((int)fr, BackR - 2);
            float tx = fx - x0, tr = fr - r0;
            float a = math.lerp(backLimits[at + x0 * BackR + r0], backLimits[at + x0 * BackR + r0 + 1], tr);
            float c = math.lerp(backLimits[at + (x0 + 1) * BackR + r0], backLimits[at + (x0 + 1) * BackR + r0 + 1], tr);
            return math.lerp(a, c, tx);
        }

        void Quad(in SailFrame f, int r, int c, out float3 p, out float2 m, out float2 u01)
        {
            float3 throat = f.throat;
            float head = math.distance(throat, f.p1);
            float foot = math.distance(f.p0, f.p2);
            float height = 0.5f * (math.distance(throat, f.p0) + math.distance(f.p1, f.p2));
            float t = (float)r / rows;                  // 0 on the stay, 1 at the foot
            float sL = Across01(c);                     // 0 at the fore edge, 1 at the after one (the cloth)
            float heapNow = 0f, sS = sL, packed = 0f;
            if (f.ownFurl != 0)
            {
                packed = 1f - math.smoothstep(0f, StaysailTuckShare, f.deployed);
                heapNow = math.lerp(InHeap(1f - sL, f.deployed), 1f, packed);
                sS = f.deployed > 0f ? math.saturate(1f - (1f - sL) / f.deployed) : 0f;
            }
            float3 top = math.lerp(throat, f.p1, sS), bottom = math.lerp(f.p0, f.p2, sS);
            p = math.lerp(top, bottom, t);
            // Deepest between the stay and the foot, less by the fore edge; the free foot bellies too, but not at its corners
            float across = math.sin(Pi * sS);
            float belly = f.w0 * (4f * t * (1f - t) * math.lerp(0.25f, 1f, across) + 0.5f * t * t * across);
            // Waves fade out toward the clew (held by its sheet) and the tack (made fast)
            float corner = math.saturate((1f - t) * 2.5f + (1f - math.abs(sS * 2f - 1f)));
            float clew = math.lerp(corner, 1f, f.freeB);
            float wobble = f.depth * Wave(f, t * height) * Mod(f, sS * head) * Amp(f, t * clew) * math.min(t * 4f, 1f) * clew;
            float free = math.max(math.smoothstep(0.75f, 1f, math.abs(sS * 2f - 1f)) * math.sin(Pi * t),
                                  math.smoothstep(0.8f, 1f, t) * across);                  // the fore and after edges, the foot
            if (free > 0.01f) wobble += SideFlutter * free * EdgeFlutter(f, t * height, 5f * height / rows, sS > 0.5f ? 1.1f : 4.2f, sS > 0.5f ? f.burstA : f.burstB);
            if (f.freeB > 0.01f)
                belly += f.freeB * foot * t * sS * (0.03f + 0.09f * math.length(f.blow))
                       * (math.sin(f.flutter - 5f * t + 1.5f * sS + f.phase) + 0.4f * math.sin(2f * f.flutter - 9f * t + (3f + 5f * f.rags) * sS));
            if (f.headB > 0.01f)
                wobble += f.headB * math.sin(Pi * t) * 0.05f * height * (math.sin(17f * sS + f.phase) + 0.6f * math.sin(f.flutter - 4f * t + 5f * sS));
            p += f.p3 * (belly + f.leeward * wobble);
            // The tack torn off: the corner flaps about the line from the throat to the clew
            p = Flap(f, p, throat, f.p2, f.p0, (1f - sS) * t, f.headA, 0.6f);
            if (f.ownFurl != 0)
            {
                float heapLen = math.min(head, StaysailHeapLengthScale * HeapLength(head));
                float left = 1f - f.deployed;
                float3 dir = (f.p1 - throat) / math.max(head, 0.1f);
                float leftRoot = math.sqrt(math.max(left, 0f));
                float mouth = StaysailHeapAlong(left) * heapLen;
                float headAlong = math.lerp(heapLen, head, f.deployed);
                float foldedAlong = StaysailHeapAlong(sL) * heapLen;
                float luffAlong = math.lerp(math.min(foldedAlong, mouth), headAlong, sS);
                float luffShift = luffAlong - head * f.deployed * sS;
                float spread = StaysailClewSpread(f.deployed);
                float3 footStart = dir * (0.23f * heapLen);
                float3 footShift = footStart * (1f - spread) + (bottom - throat) * (spread - f.deployed);
                p = throat + (p - throat) * f.deployed + math.lerp(dir * luffShift, footShift, t);
                if (heapNow > 0f)
                {
                    float3 heap = StaysailHeapPoint(f, throat, dir, heapLen, sL, t, left, leftRoot, packed);
                    p = math.lerp(p, heap, heapNow);
                }
            }
            else p = throat + (p - throat) * f.deployed;
            m = new float2(sL * math.lerp(head, foot, t), t * height);
            u01 = new float2(sL, t);
        }

        void Gaff(in SailFrame f, int r, int c, out float3 p, out float2 m, out float2 u01)
        {
            // Opens out from the mast along the gaff and the boom
            float luff = math.distance(f.p0, f.p1);
            float head = math.distance(f.p1, f.p2);
            float v = (float)r / rows;                  // 0 at the gaff, 1 at the boom
            float q = Across01(c);                      // the cloth: 0 at the mast, 1 at the leech
            // Furled in its own canvas (M7.4): the luff side of the cloth stays in the heap at the mast, the rest comes out
            // of it leech first and is spread (2026-12-12: the leech side was kept in the heap, so the cloth went from the
            // sail's far edge back to the mast in one grid step, its texture drawn out across the whole sail). Otherwise
            // the whole sail squeezes in to the mast
            float left = 1f - f.deployed;
            float heapNow = f.ownFurl != 0 ? InHeap(1f - q, f.deployed) : 0f;
            float u = f.ownFurl != 0 ? math.max(q - left, 0f) : q * f.deployed;   // where it is: 0 at the mast, 1 at the leech
            p = math.lerp(math.lerp(f.p1, f.p2, u), math.lerp(f.p0, f.p3, u), v);
            float profile = (math.sin(Pi * u) * 0.75f + u * 0.25f) * math.sin(Pi * math.lerp(0.08f, 0.92f, v));
            float belly = f.depth * f.amount * profile;
            float wobble = f.depth * Wave(f, u * head) * Mod(f, v * luff) * Amp(f, u) * math.min(u * 4f, 1f);
            float leech = SideFlutter * math.smoothstep(0.7f, 1f, u) * math.sin(Pi * v);
            if (leech > 0.01f) wobble += leech * EdgeFlutter(f, v * luff, 5f * luff / rows, 2.6f, f.burstA);
            p += new float3(f.leeward, 0f, 0f) * (belly + wobble);
            // The clew torn off the boom: the sail folds about the line from the peak to the tack
            p = Flap(f, p, f.p2, f.p0, f.p3, math.saturate(u + v - 1f), f.freeB, 2.2f);
            if (f.limp > 0f) p = math.lerp(p, Hang(f, math.lerp(f.p1, f.p2, u), math.normalizesafe(f.p2 - f.p1), v, luff, u), f.limp);
            if (heapNow > 0f)
            {
                // Brailed in: a heap down the mast's after side, from the gaff to the boom
                // Down the mast's axis (the luff in the model is aft of it), MastRadius off it
                float3 top = f.p1 + f.mastShift1, bottom = f.p0 + f.mastShift0;
                float mastLen = math.max(math.distance(top, bottom), 0.1f);
                float3 dir = (bottom - top) / mastLen;
                float3 aft = f.p2 - f.p1;
                float3 side = math.normalizesafe(aft - dir * math.dot(aft, dir), new float3(0f, 0f, -1f));
                float round = math.saturate(q / math.max(left, 1e-3f));      // the cloth returns to the support at the opening
                p = math.lerp(p, GaffHeapPoint(f, top, dir, side, mastLen, v, round, left), heapNow);
            }
            float mu = f.ownFurl != 0 ? q : u;          // furled in its own canvas the cloth keeps its place in the texture
            // UV in metres both ways (2026-12-12): across, as wide as the gaff at the head, the boom at the foot (by the gaff
            // alone the cloth by the boom was drawn out 1.5-2x and lost its pattern, SailCanvas.shader: plain)
            m = new float2(mu * math.lerp(head, math.distance(f.p0, f.p3), v), v * luff);
            u01 = new float2(mu, v);
        }
    }
}
