using System;
using System.Collections.Generic;
using SailingGame.Wind;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.Ship
{
    /// <summary>
    /// Sails in three tiers on every mast still standing (W sets the next tier, S takes one in): upper sails, then the
    /// topsails with the fore-and-aft sails, then the courses. Setting sail is quicker than taking it in.
    /// Square sails unroll down from their yards; jibs and staysails are hoisted up their stays; the spanker opens
    /// out from the mast along the gaff. A square sail is set and furled as at sea (MECHANICS.md -> M7.4): the roll on top
    /// of the yard opens and the canvas drops, folded in two in its gear; then the sheets bring the clews down and it
    /// fills. Taking it in, the clews and the foot are hauled up to the yard (the sail folds in two, its bend in festoons) and
    /// it is rolled up on the yard. One mesh and material all the way, the cloth keeps its place in the texture; the model's
    /// furled bundles of square sails are only measured for where the roll lies and hidden. Fore-and-aft bundles (model)
    /// shrink as the canvas comes off them.
    /// Yards are braced round to the wind; every sail bellies out with the wind and flogs when it can't fill.
    /// The rig (yards, bundles, sail corners) is measured from the model by the scene builder (SailRigBuilder).
    /// Positions are in the sail's frame: the yard pivot for square sails, the ship's local space otherwise.
    /// </summary>
    [RequireComponent(typeof(ShipHull))]
    public partial class ShipSails : MonoBehaviour
    {
        public enum SailKind { Square, Staysail, Gaff }

        [Serializable]
        public class Sail
        {
            public string name;
            public SailKind kind;
            [Tooltip("Square: the yard pivot (the sail turns with the yard). Others: empty = the ship")]
            public Transform frame;
            [Tooltip("Square: p0 = head centre, p1 = foot centre. Staysail: p0 = tack, p1 = head, p2 = clew " +
                     "(four-sided: p3 = the foot of its luff on the stay). Gaff: p0 = tack, p1 = throat, p2 = peak, p3 = clew")]
            public Vector3 p0, p1, p2, p3;
            [Tooltip("Staysail: four-sided (MECHANICS.md M2.12): its luff on the stay runs from p3 up to the head p1, the tack p0 " +
                     "hangs below p3 made fast to the mast ahead (tackLead), the clew p2 swings on its sheets")]
            public bool quad;
            [Tooltip("Four-sided staysail: where its tack's rope is made fast (ship space), on the mast ahead")]
            public Vector3 tackLead;
            [Tooltip("Square sail whose yard is not braced (the bowsprit's): where its clews are made fast, -x and +x (ship space); " +
                     "zero: found on the model (SailRopeLeadsBuilder)")]
            public Vector3 clewLeadA, clewLeadB;
            [Tooltip("A bowsprit's square sail: how far back its cloth may swing about the yard before it meets the ship, degrees " +
                     "(SailShapeJob.BackX across × BackR down; from the ship's importer); none: no limit")]
            public float[] backLimit;
            [Tooltip("The half width backLimit's columns span, m")]
            public float backHalf;
            [Tooltip("Staysail: its sheets go down to the sides here (ship-space z); 0: a little aft of the clew")]
            public float sheetZ;
            [Tooltip("1 upper, 2 middle, 3 lower (the sail orders of ShipSails.SetTier); 0: from the rig (EnsureTiers)")]
            public int tier;
            [Tooltip("Square: half-width of the head and of the foot")]
            public float w0, w1;
            [Tooltip("Square: how much the foot bellies out (0 = held straight by the yard below, ~0.8 = free foot)")]
            public float footBelly;
            [Tooltip("The furled canvas (cut out of the model); its local Z runs along the bundle")]
            public Transform furled;
            [Tooltip("Gaff: its mast's axis abreast the tack (mastFoot) and the throat (mastHead), the sail's space; set by " +
                     "the rig builder (VictoryRigBuilder). The heap of a spanker furled in its own canvas lies against it")]
            public bool onMast;
            public Vector3 mastFoot, mastHead;

            /// <summary>Where the foot of its luff is fast: a four-sided staysail's tack rope on the mast ahead, else the tack.</summary>
            public Vector3 FootFast => quad && tackLead != Vector3.zero ? tackLead : p0;

            /// <summary>A four-sided staysail's edges, m: on the stay (p3-p1), the foot (p0-p2), fore (p3-p0) and after (p1-p2).</summary>
            public Vector4 QuadEdges => new Vector4(Vector3.Distance(p3, p1), Vector3.Distance(p0, p2),
                                                    Vector3.Distance(p3, p0), Vector3.Distance(p1, p2));
        }

        [Tooltip("Share of the whole canvas the upper tier (x) and the upper two tiers (y) give, for thrust and the sail " +
                 "orders (AreaAtLevel); zero: as the canvas is. HMS Victory V2 keeps old Victory's (MECHANICS.md M2.12)")]
        public Vector2 tierShares;

        public Sail[] sails = Array.Empty<Sail>();
        [Tooltip("Yard pivots, braced round to the wind")]
        public Transform[] yards = Array.Empty<Transform>();
        public Material canvasMaterial;

        [Header("Control")]
        [Tooltip("Seconds to set one sail (all of a tier come out together)")]
        public float setTime = 6f;
        [Tooltip("Seconds to take one sail in (slower than setting it)")]
        public float furlTime = 9f;
        [Range(0f, 1f)] public float startLevel = 0f;

        [Header("Yards")]
        [Tooltip("Brace angle (degrees) by angle between the bow and where the wind blows TO: 0 = running, 90 = beam, 180 = head wind")]
        public AnimationCurve braceByWind = new AnimationCurve(
            new Keyframe(0f, 0f), new Keyframe(90f, 30f), new Keyframe(125f, 55f), new Keyframe(180f, 58f));
        [Tooltip("How fast the crew braces the yards round, degrees per second")]
        public float braceSpeed = 8f;
        [Tooltip("Speed lost to yards not braced where the wind wants them (MECHANICS.md M7.6): speed × cos(error)^this. " +
                 "10° off — 2%, 20° — 9%, 30° — 19%")]
        public float trimLossPower = 1.5f;

        /// <summary>× braceSpeed: how quick this crew is at the braces (the bot sets it from his Manoeuvre axis; 1 = a player's crew).</summary>
        [NonSerialized] public float BraceSpeedScale = 1f;
        /// <summary>Degrees the yards are left short of where the wind wants them (a sloppy crew; the bot sets it, M7.6).</summary>
        [NonSerialized] public float TrimSlack;
        /// <summary>Share of the speed the yards give as they are braced now: 1 = where the wind wants them (M7.6).</summary>
        public float TrimFactor { get; private set; } = 1f;
        /// <summary>The yards are kept against the wind, to push her astern (#386, X; ShipHelmControl.YardsAback lets them go).</summary>
        [NonSerialized] public bool HoldAback;
        /// <summary>How far the yards are from there, degrees; 180 when they are not kept so.</summary>
        public float HeldOff { get; private set; } = 180f;
        /// <summary>A square on a mast is ordered set.</summary>
        public bool SquaresOrdered
        {
            get
            {
                EnsureTiers();
                for (int i = 0; i < sails.Length; i++) if (sails[i].kind == SailKind.Square && !sprit[i] && Tier >= sailStep[i]) return true;
                return false;
            }
        }
        /// <summary>How far the yards are from where the wind wants them now, degrees (over 90: the wind is on the wrong side).</summary>
        public float BraceOff { get; private set; }

        [Header("Look")]
        [Tooltip("Depth of a square sail's belly in a good wind, fraction of the canvas that is out (grows as the sail unrolls)")]
        public float squareBelly = 0.34f;
        /// <summary>How far the wind bellies a clewed-up square sail out at full wind, share of how far it hangs (M7.4).</summary>
        // 2026-12-12: 0.14 -> 0.28, the user: clewed up it is held by nothing, the wind should press it hard (0.42 tried: still
        // it only looked stuck; it breathes instead, SailShapeJob)
        const float FoldBag = 0.28f;
        [Tooltip("Depth of a fore-and-aft sail's belly, fraction of the luff length")]
        public float foreAftBelly = 0.125f;
        [Tooltip("Jibs and staysails: depth of the belly in a good wind, share of the clew's distance from the stay")]
        [Range(0f, 0.2f)] public float jibBelly = 0.1f;
        [Tooltip("Extra belly running dead downwind (the whole wind presses straight into the canvas), fraction")]
        [Range(0f, 1f)] public float runningBelly = 0.3f;
        [Tooltip("Square sails: how much more they belly in the hardest wind (from 14 m/s; none at 7 m/s), fraction")]
        [Range(0f, 1f)] public float stormBelly = 0.3f;
        [Tooltip("Head to wind the wind presses on the front of the canvas: belly backwards, fraction of a full belly")]
        [Range(0f, 0.5f)] public float backwindBelly = 0.12f;
        [Tooltip("Square sails with the wind from ahead (aback): how far they are pressed back onto the masts, the same measure")]
        [Range(0f, 1f)] public float abackBelly = 0.55f;
        [Tooltip("Square sails: how far the deepest point moves across toward leeward when the wind hits the sail at an angle")]
        [Range(0f, 1f)] public float bellySkew = 0.6f;
        [Tooltip("Square sails: how much the belly is also blown sideways (downwind) when the wind hits the sail at an angle")]
        [Range(0f, 1f)] public float bellySideShift = 0.25f;
        public int columns = 16, rows = 14;
        /// <summary>
        /// Rows of every sail mesh, at least this many: a square sail's cloth folds in two while it is clewed up (the bend
        /// needs rows to be round), and the same rows make its roll on the yard.
        /// </summary>
        public const int MinRows = 24;
        int GridRows => Mathf.Max(rows, MinRows);
        /// <summary>Per square sail: where the roll lies in the yard's frame (from the model's bundle), its full radius, half-length.</summary>
        Vector3[] rollCentre;
        float[] rollRadius, rollHalf;

        [Header("Motion")]
        [Tooltip("Natural frequency of the canvas answering a gust, Hz (the belly fills with a little overshoot)")]
        public float bellySpringHz = 0.9f;
        [Tooltip("0 = rings forever, 1 = no overshoot")]
        [Range(0.05f, 1f)] public float bellyDamping = 0.35f;
        [Tooltip("Each sail breathes a little on its own, fraction of the belly")]
        [Range(0f, 0.3f)] public float bellyFlicker = 0.06f;
        [Tooltip("Length of the waves the wind drives across the canvas, m")]
        public float rippleWavelength = 4f;
        [Tooltip("Height of those waves on a full sail, fraction of the belly depth")]
        [Range(0f, 0.3f)] public float rippleAmount = 0.09f;
        [Tooltip("Above this wind, m/s, the waves on the canvas run no faster (a hard-pressed sail is taut, it does not " +
                 "shiver more)")]
        [Min(1f)] public float rippleWindCap = 12f;
        [Tooltip("Height of the flogging waves on a slack sail, fraction of the belly depth")]
        // Was flogAmount = 0.2 (2026-12-08): edge-on to the wind the canvas thrashed at three times the ripples. Renamed so
        // the scenes drop the old serialized value and take this one.
        [Range(0f, 1f)] public float flogHeight = 0.07f;

        /// <summary>
        /// Sail ordered, in tiers ("floors" of canvas on every mast still standing): 0 = none, 1 = the upper sails
        /// (topgallants, royals), 2 = + the topsails and every fore-and-aft sail (jibs, staysails, spanker),
        /// 3 = + the courses (the big lowest sails).
        /// </summary>
        public int Tier { get; private set; }
        public const int TierCount = 3;
        /// <summary>
        /// The player's ship (#386, M7.4): her orders go by the kind of sail — the fore-and-aft ones, then the upper, the
        /// middle and the lower squares, then the bowsprit's squares; a group she has none of is no step. The others' orders
        /// are the three tiers above.
        /// </summary>
        public bool ByKind { get { EnsureTiers(); return byKind; } }
        /// <summary>The order with every sail set.</summary>
        public int FullTier { get { EnsureTiers(); return fullTier; } }
        /// <summary>Whose orders these are, if not by her input (a replay); the canvas follows the next order.</summary>
        public void OrderByKind(bool on)
        {
            EnsureTiers();
            if (on != byKind) { byKind = on; SortSteps(); }
        }
        /// <summary>Commanded sail level, 0..1 (= Tier / FullTier).</summary>
        public float Level => (float)Tier / Mathf.Max(FullTier, 1);
        /// <summary>Canvas out now by kind, shares of all but the bowsprit's squares: fore-and-aft, the masts' squares, and the
        /// bowsprit's on top of them (ShipHelmControl.DriveByKind).</summary>
        public float ForeAftSet { get; private set; }
        public float SquareSet { get; private set; }
        public float SpritSet { get; private set; }
        /// <summary>Actually set sail, 0..1: the share of the full canvas area out now (each sail follows its tier at the crew's speed). Thrust uses this.</summary>
        public float Deployed { get; private set; }
        /// <summary>Tier each sail belongs to (1 upper, 2 middle, 3 lower), measured from the rig.</summary>
        public int SailTier(int i) { EnsureTiers(); return sailTier[i]; }

        int[] sailTier;
        int[] sailStep;      // the order that sets each sail: its tier, or by kind (SortSteps)
        bool[] sprit;        // a square whose yard is not braced: the bowsprit's
        bool byKind;
        int fullTier = TierCount;
        int cruisingTier = 2;

        void SortSteps()
        {
            int n = sails.Length;
            sailStep = new int[n];
            sprit = new bool[n];
            for (int i = 0; i < n; i++) sprit[i] = sails[i].kind == SailKind.Square && sails[i].frame != null && Array.IndexOf(yards, sails[i].frame) < 0;
            fullTier = TierCount;
            if (byKind)
            {
                float fore = 0f, all = 0f, bow = 0f;
                for (int i = 0; i < n; i++)
                    if (sprit[i]) bow += sailArea[i];
                    else { all += sailArea[i]; if (sails[i].kind != SailKind.Square) fore += sailArea[i]; }
                if (all > 0f) Debug.Log($"[Sails] {name}: fore-and-aft {fore / all * 100f:F0}% of the canvas, the bowsprit's squares +{bow / all * 100f:F0}%");
            }
            if (!byKind) { Array.Copy(sailTier, sailStep, n); return; }
            const int Groups = 5;
            var has = new bool[Groups + 1];
            for (int i = 0; i < n; i++) has[sailStep[i] = sails[i].kind != SailKind.Square ? 1 : sprit[i] ? Groups : 1 + sailTier[i]] = true;
            var step = new int[Groups + 1];
            fullTier = 0;
            for (int g = 1; g <= Groups; g++)
            {
                if (has[g]) step[g] = ++fullTier;
                if (g == 3) cruisingTier = fullTier;   // fore-and-aft, upper and middle squares
            }
            for (int i = 0; i < n; i++) sailStep[i] = step[sailStep[i]];
        }
        float[] sailOut, sailArea, uvOut;

        /// <summary>
        /// Sorts the sails into tiers from the rig itself (any ship): the square sails are grouped by mast (yards stand
        /// over one another, at one spot along the hull) and counted from the bottom: the lowest is the course (tier 3),
        /// the next the topsail (2), everything above (topgallant, royal) the upper tier (1). Fore-and-aft sails: tier 2.
        /// </summary>
        void EnsureTiers()
        {
            if (sailTier != null && sailTier.Length == sails.Length) return;
            int n = sails.Length;
            sailTier = new int[n];
            sailOut = new float[n];
            sailArea = new float[n];
            uvOut = new float[n];
            var pos = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                var sl = sails[i];
                Vector3 c = sl.kind == SailKind.Square ? (sl.p0 + sl.p1) * 0.5f : sl.p1;
                pos[i] = transform.InverseTransformPoint(sl.frame != null ? sl.frame.TransformPoint(c) : transform.TransformPoint(c));
                sailArea[i] = sl.kind switch
                {
                    SailKind.Square => (sl.w0 + sl.w1) * Mathf.Abs(sl.p0.y - sl.p1.y),
                    SailKind.Staysail when sl.quad => 0.5f * Vector3.Cross(sl.p1 - sl.p0, sl.p2 - sl.p3).magnitude,
                    SailKind.Staysail => 0.5f * Vector3.Cross(sl.p1 - sl.p0, sl.p2 - sl.p0).magnitude,
                    _ => 0.5f * Vector3.Cross(sl.p2 - sl.p0, sl.p3 - sl.p1).magnitude,
                };
                sailArea[i] = Mathf.Max(sailArea[i], 0.5f);
                sailTier[i] = 2;
            }
            for (int i = 0; i < n; i++)
            {
                if (sails[i].kind != SailKind.Square) continue;
                int below = 0, above = 0;   // square sails lower / higher on the same mast (within 3 m along the hull)
                for (int j = 0; j < n; j++)
                    if (j != i && sails[j].kind == SailKind.Square && Mathf.Abs(pos[j].z - pos[i].z) < 3f)
                    {
                        if (pos[j].y < pos[i].y) below++;
                        else above++;
                    }
                int k = below + above + 1;
                // The highest is always upper, the lowest always lower (a mast of two: course + topsail), between: middle;
                // on a tall mast (royals) the two highest are upper
                sailTier[i] = k == 1 ? 2 : below == 0 ? 3 : above == 0 ? 1 : (k >= 4 && above == 1) ? 1 : 2;
            }
            for (int i = 0; i < n; i++) if (sails[i].tier >= 1 && sails[i].tier <= TierCount) sailTier[i] = sails[i].tier;
            WeighTiers();
            byKind = TryGetComponent<PlayerShipInput>(out _);
            SortSteps();
            Tier = StartTier;
            // uvOut = -1: the UVs are not written yet. A sail that starts rolled up never changed its amount, so its mesh
            // kept whatever was in memory for UVs and the roll drew black or plain (2026-12-10)
            for (int i = 0; i < n; i++) { sailOut[i] = Tier >= sailStep[i] ? 1f : 0f; uvOut[i] = -1f; }
            UpdateDeployedShare();
        }


        /// <summary>
        /// tierShares set: each sail's area counts as much as gives its tier that share of the whole (thrust, the sail orders,
        /// the canvas held), the sum unchanged. The canvas as drawn is not touched.
        /// </summary>
        void WeighTiers()
        {
            if (tierShares.x <= 0f || tierShares.y <= tierShares.x || tierShares.y >= 1f) return;
            var sum = new float[TierCount + 1];
            float total = 0f;
            for (int i = 0; i < sails.Length; i++) { sum[sailTier[i]] += sailArea[i]; total += sailArea[i]; }
            if (sum[1] <= 0f || sum[2] <= 0f || sum[3] <= 0f) return;
            float[] want = { 0f, tierShares.x, tierShares.y - tierShares.x, 1f - tierShares.y };
            for (int i = 0; i < sails.Length; i++) sailArea[i] *= want[sailTier[i]] * total / sum[sailTier[i]];
        }

        /// <summary>All her canvas by kind: the fore-and-aft and the masts' squares, 1 together, and the bowsprit's squares over that
        /// (what <see cref="ForeAftSet"/>, <see cref="SquareSet"/>, <see cref="SpritSet"/> come to under full sail).</summary>
        public (float foreAft, float square, float sprit) Rig()
        {
            EnsureTiers();
            float fore = 0f, main = 0f, bow = 0f;
            for (int i = 0; i < sails.Length; i++)
                if (sprit[i]) bow += sailArea[i];
                else { main += sailArea[i]; if (sails[i].kind != SailKind.Square) fore += sailArea[i]; }
            return main > 0f ? (fore / main, 1f - fore / main, bow / main) : (0f, 0f, 0f);
        }

        /// <summary>
        /// The share of the full canvas area (what <see cref="Deployed"/> will be) a sail order gives once set: the tier it
        /// rounds to, every sail of that tier and above. Thrust is this share × the polar (ShipHelmControl), so the bot
        /// reckons the speed a tier gives with it (MECHANICS.md M6.7.2).
        /// </summary>
        public float AreaAtLevel(float level)
        {
            if (sails == null || sails.Length == 0) return Mathf.Clamp01(level);
            EnsureTiers();
            int tier = Mathf.Clamp(level > 0.02f ? Mathf.Max(1, Mathf.RoundToInt(Mathf.Clamp01(level) * TierCount)) : 0, 0, TierCount);
            float total = 0f, set = 0f;
            for (int i = 0; i < sails.Length; i++) { total += sailArea[i]; if (tier >= sailTier[i]) set += sailArea[i]; }
            return total > 0f ? set / total : 0f;
        }

        void UpdateDeployedShare()
        {
            float total = 0f, set = 0f, fore = 0f, square = 0f, bow = 0f, main = 0f;
            for (int i = 0; i < sails.Length; i++)
            {
                float area = sailArea[i], out_ = area * sailOut[i];
                total += area; set += out_;
                if (sprit[i]) { bow += out_; continue; }
                main += area;
                if (sails[i].kind == SailKind.Square) square += out_; else fore += out_;
            }
            Deployed = total > 0f ? set / total : 0f;
            float per = main > 0f ? 1f / main : 0f;
            ForeAftSet = fore * per; SquareSet = square * per; SpritSet = bow * per;
        }
        /// <summary>Sail handling takes this many times longer (the crew is busy elsewhere: ShipCrewOrders).</summary>
        public float CrewTimeScale { get; set; } = 1f;
        /// <summary>Current brace angle of the yards, degrees.</summary>
        public float Brace => brace;
        /// <summary>Brace angle the crew is hauling the yards round to, degrees.</summary>
        public float BraceTarget => braceTarget;
        /// <summary>The crew is setting or taking in canvas right now (some sail is unfurling or being furled).</summary>
        public bool Handling { get; private set; }
        /// <summary>While <see cref="Handling"/>: more canvas is coming out than going in.</summary>
        public bool HandlingOut { get; private set; }
        /// <summary>How full the canvas is with wind: 1 drawing, toward 0 luffing (head to wind).</summary>
        public float Fill => fill;

        /// <summary>The canvas of each sail (made at start; empty before).</summary>
        public IReadOnlyList<Renderer> SailRenderers => renderers ?? (IReadOnlyList<Renderer>)Array.Empty<Renderer>();

        ShipHull hull;
        Mesh[] meshes;
        Renderer[] renderers;

        /// <summary>One of the canvases' renderers: a ball's flight is tested against their world boxes (RaycastSails), so
        /// the arena, which switches the ships' renderers off (M20.8), leaves these on.</summary>
        public bool IsSailRenderer(Renderer r) => renderers != null && System.Array.IndexOf(renderers, r) >= 0;
        // Shapes are built by a Burst job (SailShapeJob), scheduled in Update and finished in LateUpdate
        NativeArray<SailVertex> jobVerts;
        NativeArray<SailUV> jobUVs;
        NativeArray<SailFrame> jobFrames;
        NativeArray<Unity.Mathematics.float3> jobMin, jobMax;
        JobHandle shapeJob;
        bool shapeJobPending, shapeJobWritesUV;
        int vertsPerSail;
        float[] dyn, dynVel;          // per sail: belly with inertia (a damped spring)
        float[] puff;                 // per sail: local gust (1 = plain wind)
        float[] flowSigns;            // per square sail: which way the wind crosses it (kept until clearly reversed)
        MaterialPropertyBlock[] blocks;      // #265: one a sail, kept: set again and handed to the renderer only when something in it changed
        PushedState[] pushed;
        Vector4 pendEdges, pendTriangle;     // what the frame function of the sail being pushed has to say (PushShaderState)

        /// <summary>What the last push put in a sail's block: the next push compares to it (#265).</summary>
        struct PushedState
        {
            public bool valid;
            public Vector4 state, flow, size, edges, triangle, bakeSize;
            public float damage, lamps, far, holeCount;
            public Texture bakeColor;
            public Vector4[] holes;
        }
        float windSpeed, targetGustRaw = 1f, run;
        static readonly int SailStateId = Shader.PropertyToID("_SailState");
        static readonly int SailFlowId = Shader.PropertyToID("_SailFlow");
        static readonly int SailSizeId = Shader.PropertyToID("_SailSize");
        static readonly int SailTriangleId = Shader.PropertyToID("_SailTriangle");
        static readonly int SailCornerEdgesId = Shader.PropertyToID("_SailCornerEdges");
        static readonly int SailLampsId = Shader.PropertyToID("_SailLamps");
        static readonly int SailFarId = Shader.PropertyToID("_SailFar");

        /// <summary>
        /// Distances from the camera (m) where the small holes in the sail's shadow fade out (SailCanvas.shader: _SailFar).
        /// optimisation: the sun's shadow there is blurred over 0.3-0.5 m, about the size of the holes.
        /// </summary>
        const float ShadowHolesFadeFrom = 150f, ShadowHolesFadeTo = 200f;
        /// <summary>
        /// Distances from the camera (m) past which her canvas is reshaped every 2nd / every 3rd frame only (2026-12-12,
        /// optimisation: the ship moves smoothly, the cloth is in her own space; its waving is 2-5 Hz, still 20-30
        /// shapes a second). A ship with no canvas drawn (out of every view and shadow pass): every 3rd at any distance
        /// (#250; not skipped: a ball's flight is tested against these meshes).
        /// </summary>
        const float ShapeHalfFrom = 300f, ShapeThirdFrom = 600f;
        float camDist;
        float hurtAt = -1f;
        ShipLanterns lanterns;
        static readonly int SailHolesId = Shader.PropertyToID("_SailHoles");
        static readonly int SailHoleCountId = Shader.PropertyToID("_SailHoleCount");
        static readonly int SailDamageId = Shader.PropertyToID("_SailDamage");

        // ------------------------------------------------------------------ damage (holes and wear, drawn by the canvas shader)

        public const int MaxHolesPerSail = 16;
        Vector4[][] holes;     // per sail: centre (UV metres), radius, stretch
        int[] holeCount, holeNext;
        float[] wear;          // per sail 0..1
        float[] pierced;       // per sail, the worst it has been: its shot holes are not patched at sea, whatever repairs the mast gets

        void EnsureDamageArrays()
        {
            if (holes != null && holes.Length == sails.Length) return;
            holes = new Vector4[sails.Length][];
            for (int i = 0; i < sails.Length; i++) holes[i] = new Vector4[MaxHolesPerSail];
            holeCount = new int[sails.Length];
            holeNext = new int[sails.Length];
            wear = new float[sails.Length];
            pierced = new float[sails.Length];
            hitWear = new float[sails.Length];
            canvasArea = new float[sails.Length];
        }

        float[] hitWear, canvasArea;
        [Tooltip("How fast shot holes batter a sail: its wear grows by this times the share of its canvas shot away")]
        public float hitWearPerArea = 3f;

        /// <summary>A shot hole in a sail: where (canvas UV metres, as <see cref="RaycastSails"/> gives), radius (m), stretch (1 = round, more = a long rip);
        /// <paramref name="wearScale"/>: the canvas it costs × this (AmmoType.HitScale; the hole drawn as it is).</summary>
        public void AddHole(int sail, Vector2 uv, float radius, float stretch = 1f, float wearScale = 1f)
        {
            if (sail < 0 || sail >= sails.Length) return;
            EnsureDamageArrays();
            var list = holes[sail];
            if (holeCount[sail] < MaxHolesPerSail)
            {
                list[holeNext[sail]] = new Vector4(uv.x, uv.y, radius, Mathf.Max(1f, stretch));
                holeNext[sail] = (holeNext[sail] + 1) % MaxHolesPerSail;
                holeCount[sail]++;
            }
            else
            {
                // Full: the shot tears the nearest hole wider (holes run together into big ragged gaps)
                int best = 0;
                float bd = float.MaxValue;
                for (int k = 0; k < MaxHolesPerSail; k++)
                {
                    float d = (new Vector2(list[k].x, list[k].y) - uv).magnitude - list[k].z;
                    if (d < bd) { bd = d; best = k; }
                }
                var h = list[best];
                float r2 = h.z * h.z, n2 = radius * radius;
                Vector2 c = Vector2.Lerp(new Vector2(h.x, h.y), uv, n2 / (r2 + n2) * 0.6f);
                list[best] = new Vector4(c.x, c.y, Mathf.Sqrt(r2 + n2 * 1.6f), Mathf.Max(h.w, stretch));
            }
            float area = canvasArea[sail] > 1f ? canvasArea[sail] : 60f;
            hitWear[sail] = Mathf.Clamp01(hitWear[sail] + hitWearPerArea * Mathf.PI * radius * radius * Mathf.Max(1f, stretch) * wearScale / area);
            pierced[sail] = Mathf.Max(pierced[sail], hitWear[sail]);
        }

        /// <summary>How battered a sail looks, 0..1: holes, rips, frayed edges, soot; it also holds the wind less well.</summary>
        public void SetWear(int sail, float amount)
        {
            if (sail < 0 || sail >= sails.Length) return;
            EnsureDamageArrays();
            wear[sail] = Mathf.Clamp01(amount);
            pierced[sail] = Mathf.Max(pierced[sail], wear[sail]);
            hurtDirty = true;
        }

        /// <summary>
        /// The crew at work on the sails (repairs): the big holes are drawn together by <paramref name="metres"/> of radius
        /// down to small ones, which stay (nobody sews a sail as new in battle); each sail's battering from shot holes
        /// eases by <paramref name="wearShare"/> (0..1), the wind it holds comes back.
        /// </summary>
        public void Mend(float metres, float wearShare)
        {
            if (holes == null) return;
            for (int i = 0; i < sails.Length; i++)
            {
                hitWear[i] = Mathf.Max(0f, hitWear[i] - wearShare);
                for (int k = 0; k < Mathf.Min(holeCount[i], MaxHolesPerSail); k++)
                {
                    var h = holes[i][k];
                    if (h.z > SmallHole) h.z = Mathf.Max(SmallHole, h.z - metres * Mathf.Max(1f, h.w * 0.5f));
                    holes[i][k] = h;
                }
            }
        }

        const float SmallHole = 0.16f;      // m, radius

        /// <summary>
        /// How much of the canvas still holds the wind, 0..1: each sail still aloft (not on a fallen mast — that counts in
        /// the rig) weighed by its area, less its battering from shot holes (a sail shot to rags holds 30%).
        /// </summary>
        public float CanvasHealth
        {
            get
            {
                if (hitWear == null || sailArea == null) return 1f;
                float total = 0f, held = 0f;
                for (int i = 0; i < sails.Length && i < sailArea.Length; i++)
                {
                    if (IsFrozen(i)) continue;
                    total += sailArea[i];
                    held += sailArea[i] * (1f - 0.7f * Mathf.Clamp01(hitWear[i]));
                }
                return total > 0f ? held / total : 1f;
            }
        }

        /// <summary>Shot holes still open in the sails (all sails).</summary>
        public int OpenHoles
        {
            get
            {
                if (holeCount == null) return 0;
                int n = 0;
                foreach (int c in holeCount) n += Mathf.Min(c, MaxHolesPerSail);
                return n;
            }
        }

        /// <summary>Every sail whole again.</summary>
        public void ClearDamage()
        {
            EnsureDamageArrays();
            for (int i = 0; i < sails.Length; i++) { holeCount[i] = holeNext[i] = 0; wear[i] = hitWear[i] = pierced[i] = 0f; }
            ClearShown();
            hurtDirty = true;
        }

        // ------------------------------------------------------------------ torn loose (looks only; MECHANICS.md -> M2.11)

        /// <summary>What a sail has lost: a clew (its sheet or the cloth in the corner), both, or it is in rags on its yard (stay);
        /// square: an upper corner; staysail: the tack (its fore lower corner), the halyard (slid down its stay).</summary>
        public enum SailHurt { None, LeftClew, RightClew, BothClews, Rags, LeftHead, RightHead, Tack, Halyard }

        float[] headLeft, headRight;            // square: the upper corners; staysail: the tack, the halyard (0..1)
        float[] freeLeft, freeRight, rags;      // per sail, how far it has come loose 0..1
        Vector4[] hurtLuck;                     // per sail: at what damage it goes, and which way (x < 0 = not drawn yet)
        static readonly System.Random Luck = new System.Random();

        /// <summary>What sail i has lost now.</summary>
        public SailHurt Hurt(int i)
        {
            if (hurtLevel == null || i < 0 || i >= hurtLevel.Length || SailingGame.Core.Looks.Off) return SailHurt.None;
            if (wear == null) return SailHurt.None;
            if (hurtLevel[i] == 3) return SailHurt.Rags;
            // (the last sails of a mast hold on by at least one lower corner nearly to the end)
            if (hurtLevel[i] == 0 || Last(i) && (tornLeft[i] > 0.3f || tornRight[i] > 0.3f)) return SailHurt.None;
            return hurtLevel[i] == 2 ? SailHurt.BothClews : hurtCorner[i];
        }

        /// <summary>The clew of sail i has come loose: no rope to it any more.</summary>
        public bool ClewLoose(int i, int side)
        {
            if (rags == null) return false;
            bool left = sails[i].kind == SailKind.Square && side < 0;
            return (left ? freeLeft[i] : freeRight[i]) > 0.3f || sails[i].kind == SailKind.Square && (left ? tornLeft[i] : tornRight[i]) > 0.3f;
        }

        /// <summary>Where the wind blows, in the ship's space; its length 0..1 = how hard.</summary>
        public Vector3 Blow => transform.InverseTransformDirection(windWorld) * Mathf.Clamp01(windSpeed / 12f);

        // Sails that went down with their mast (or its part) and are still seen: they lose the wind and hang by their weight
        bool[] wrecked;
        bool[] furledShaped;    // furled right in and already shaped: nothing to redo

        /// <summary>
        /// Her fore-and-aft sails are furled in their own canvas (MECHANICS.md -> M7.4), every ship's: bundles cut out of
        /// the model for them (the frigate's "Furled_Jibs"…, Victory's spanker roll) are hidden. Kept as a switch
        /// </summary>
        bool ownFurlShip;
        float[] limp;           // per sail 0..1
        void Limp(int i, ref SailFrame f)
        {
            float k = Mathf.SmoothStep(0f, 1f, limp[i]);
            Vector3 down = renderers[i].transform.InverseTransformDirection(Vector3.down);
            f.limp = k;
            f.down = down;
            f.blow = renderers[i].transform.InverseTransformDirection(windWorld) * Mathf.Clamp01(windSpeed / 12f);
            if (k > 0.3f) f.mast = 0;   // (the mast does not lie behind it any more)
        }

        void UpdateHurt(float dt)
        {
            DealHurts();
            for (int i = 0; i < sails.Length; i++)
            {
                var h = Hurt(i);
                bool square = sails[i].kind == SailKind.Square;
                bool both = h == SailHurt.BothClews || h == SailHurt.Rags;
                float left = square && (both || h == SailHurt.LeftClew) ? 1f : 0f;
                float right = both || h == SailHurt.RightClew || !square && h == SailHurt.LeftClew ? 1f : 0f;
                float headL = (square ? h == SailHurt.LeftHead : h == SailHurt.Tack && sails[i].kind == SailKind.Staysail) ? 1f : 0f;
                float headR = (square ? h == SailHurt.RightHead : h == SailHurt.Halyard && sails[i].kind == SailKind.Staysail) ? 1f : 0f;
                headLeft[i] = Mathf.MoveTowards(headLeft[i], headL, dt / (headL > 0f ? 0.8f : 1.5f));
                headRight[i] = Mathf.MoveTowards(headRight[i], headR, dt / (headR > 0f ? 0.8f : 1.5f));
                limp[i] = Mathf.MoveTowards(limp[i], wrecked[i] ? 1f : 0f, dt / 1.2f);
                freeLeft[i] = Mathf.MoveTowards(freeLeft[i], left, dt / (left > 0f ? 0.5f : 1.5f));
                freeRight[i] = Mathf.MoveTowards(freeRight[i], right, dt / (right > 0f ? 0.5f : 1.5f));
                rags[i] = Mathf.MoveTowards(rags[i], h == SailHurt.Rags ? 1f : 0f, dt / (h == SailHurt.Rags ? 0.4f : 1.5f));
            }
        }

        // ------------------------------------------------------------------ frozen sails (their mast went over the side)

        bool[] frozen;
        (Transform parent, Vector3 pos, Quaternion rot)[] furledHome;
        readonly System.Collections.Generic.HashSet<Transform> frozenYards = new System.Collections.Generic.HashSet<Transform>();

        public bool IsFrozen(int sail) => frozen != null && sail >= 0 && sail < frozen.Length && frozen[sail];

        const float ReturnBundledSailSeconds = 1.8f;
        bool[] hiddenBeforeRepair;
        float[] bundleReturnEnd;
        int bundlesReturning;

        /// <summary>
        /// Sail i stops where it is: its shape no longer follows the wind (a fallen mast takes it along). A sail not hung
        /// from a yard moves under <paramref name="carrier"/>; <paramref name="hide"/> = it is gone (it was set on a stay).
        /// </summary>
        public void FreezeSail(int i, Transform carrier, bool hide)
        {
            if (frozen == null || i < 0 || i >= sails.Length || frozen[i]) return;
            EndBundleReturn(i);
            frozen[i] = true;
            hiddenBeforeRepair[i] = hide;
            var s = sails[i];
            if (hide)
            {
                renderers[i].enabled = false;
                rendererOn[i] = 0;
                if (s.furled != null) { s.furled.gameObject.SetActive(false); bundleOff[i] = true; }
                return;
            }
            if (carrier == null) return;
            wrecked[i] = true;
            if (s.frame == null) renderers[i].transform.SetParent(carrier, true);
            if (s.furled != null && !s.furled.IsChildOf(carrier)) s.furled.SetParent(carrier, true);
        }

        struct ForeSailRest
        {
            public Vector3 p0, p1, p2, p3, mastFoot, mastHead;
            public int footMast, headMast;
            public float clewAlong, throatAlong;
        }

        ForeSailRest[] leanRest;

        internal void MoveForeSailsWithMasts(ShipMasts rig, int[] headMast, int[] footMast)
        {
            if (headMast == null || footMast == null) return;
            if (leanRest == null)
            {
                leanRest = new ForeSailRest[sails.Length];
                for (int i = 0; i < sails.Length; i++)
                {
                    var s = sails[i];
                    if (s.frame != null || s.kind == SailKind.Square) continue;
                    int head = headMast[i], foot = footMast[i];
                    if (s.kind == SailKind.Gaff) foot = head;
                    else if (foot < 0) foot = rig.ForeSailFootMast(i);
                    var luff = s.p1 - s.p0;
                    float t = Mathf.Clamp01(Vector3.Dot(s.p2 - s.p0, luff) / Mathf.Max(0.001f, luff.sqrMagnitude));
                    float t3 = Mathf.Clamp01(Vector3.Dot(s.p3 - s.p0, luff) / Mathf.Max(0.001f, luff.sqrMagnitude));
                    leanRest[i] = new ForeSailRest
                    {
                        p0 = s.p0, p1 = s.p1, p2 = s.p2, p3 = s.p3,
                        mastFoot = s.mastFoot, mastHead = s.mastHead,
                        headMast = head, footMast = foot, clewAlong = t, throatAlong = t3
                    };
                }
            }

            for (int i = 0; i < sails.Length; i++)
            {
                var s = sails[i];
                if (s.frame != null || s.kind == SailKind.Square) continue;
                var rest = leanRest[i];
                Vector3 foot = rig.MastLeanShift(rest.footMast, rest.p0);
                Vector3 head = rig.MastLeanShift(rest.headMast, rest.p1);
                Vector3 tack = rest.p0 + foot, peak = rest.p1 + head;
                if ((tack - s.p0).sqrMagnitude + (peak - s.p1).sqrMagnitude < 0.0000001f) continue;
                s.p0 = tack;
                s.p1 = peak;
                if (s.kind == SailKind.Gaff)
                {
                    s.p2 = rest.p2 + rig.MastLeanShift(rest.headMast, rest.p2);
                    s.p3 = rest.p3 + rig.MastLeanShift(rest.headMast, rest.p3);
                    s.mastFoot = rest.mastFoot + rig.MastLeanShift(rest.headMast, rest.mastFoot);
                    s.mastHead = rest.mastHead + rig.MastLeanShift(rest.headMast, rest.mastHead);
                }
                else
                {
                    s.p2 = rest.p2 + Vector3.Lerp(foot, head, rest.clewAlong);
                    if (s.quad) s.p3 = rest.p3 + Vector3.Lerp(foot, head, rest.throatAlong);
                }
                if (furledShaped != null) furledShaped[i] = false;
                if (s.furled != null && s.furled.parent == transform && furledHome != null && furledHome[i].parent == transform)
                {
                    s.furled.localPosition = furledHome[i].pos + foot;
                    s.furled.localRotation = Quaternion.FromToRotation(rest.p1 - rest.p0, peak - tack) * furledHome[i].rot;
                }
            }
        }

        /// <summary>A yard that no longer turns with the braces (it went over the side).</summary>
        public void FreezeYard(Transform yard) { if (yard != null) frozenYards.Add(yard); }

        /// <summary>Every sail and yard back in its place and working (repaired).</summary>
        public void Unfreeze()
        {
            frozenYards.Clear();
            if (frozen == null) return;
            for (int i = 0; i < sails.Length; i++)
            {
                EndBundleReturn(i);
                UnfreezeSail(i);
            }
        }

        /// <summary>A yard turns with the braces again (its mast was raised).</summary>
        public void ThawYard(Transform yard) { if (yard != null) frozenYards.Remove(yard); }

        /// <summary>Sail i back in its place and working (its mast was raised).</summary>
        public void UnfreezeSail(int i, bool easeBundledCanvas = false)
        {
            if (frozen == null || i < 0 || i >= sails.Length || !frozen[i]) return;
            bool showBundle = easeBundledCanvas && hiddenBeforeRepair[i] && sails[i].kind != SailKind.Square &&
                Shown(i) <= 0.005f && !SailingGame.Core.Looks.Off;
            frozen[i] = wrecked[i] = hiddenBeforeRepair[i] = false;
            hurtDirty = true;
            var t = renderers[i].transform;
            t.SetParent(sails[i].frame != null ? sails[i].frame : transform, false);
            t.localPosition = Vector3.zero;
            t.localRotation = Quaternion.identity;
            if (showBundle)
            {
                bundleReturnEnd[i] = Time.time + ReturnBundledSailSeconds;
                bundlesReturning++;
                SetBundleReturnPose(i, 0.035f);
            }
            var f = sails[i].furled;
            if (f != null && furledHome[i].parent != null)
            {
                f.SetParent(furledHome[i].parent, false);
                f.localPosition = furledHome[i].pos;
                f.localRotation = furledHome[i].rot;
            }
            if (uvOut != null && i < uvOut.Length) uvOut[i] = -1f;   // rewrite its UVs
        }

        void SetBundleReturnPose(int i, float growth)
        {
            var t = renderers[i].transform;
            t.localScale = Vector3.one * growth;
            t.localPosition = sails[i].p0 * (1f - growth);
        }

        void EndBundleReturn(int i)
        {
            if (bundleReturnEnd == null || bundleReturnEnd[i] <= 0f) return;
            bundleReturnEnd[i] = 0f;
            bundlesReturning--;
            SetBundleReturnPose(i, 1f);
        }

        void UpdateBundledSailReturns()
        {
            if (bundlesReturning == 0) return;
            float now = Time.time;
            for (int i = 0; i < bundleReturnEnd.Length; i++)
            {
                float end = bundleReturnEnd[i];
                if (end <= 0f) continue;
                // The appearance only affects a furled bundle, which is already outside the live sail hit tests.
                if (now >= end || Shown(i) > 0.005f)
                {
                    EndBundleReturn(i);
                    continue;
                }
                float t = Mathf.Clamp01(1f - (end - now) / ReturnBundledSailSeconds);
                SetBundleReturnPose(i, Mathf.Lerp(0.035f, 1f, Mathf.SmoothStep(0f, 1f, t)));
            }
        }

        /// <summary>The look of this ship's canvas (MECHANICS.md -> M2.4); null = the material as it is.</summary>
        public SailSet CurrentSet { get; private set; }
        bool ownMaterial;

        /// <summary>
        /// Dresses the canvas in a sail set: the ship gets her own copy of the canvas material (the scene's one is shared by
        /// every ship). Before Awake it is kept and applied there.
        /// </summary>
        public void ApplySet(SailSet set)
        {
            CurrentSet = set;
            if (set == null || renderers == null) return;
            if (!ownMaterial && canvasMaterial != null)
            {
                canvasMaterial = new Material(canvasMaterial) { name = canvasMaterial.name + " (" + name + ")" };
                ownMaterial = true;
            }
            set.ApplyTo(canvasMaterial, Mathf.Abs(GetInstanceID() % 997) * 0.731f);
            foreach (var r in renderers) if (r != null) r.sharedMaterial = canvasMaterial;
            BakeCanvas();
        }

        /// <summary>How battered a sail is: its mast's damage or its own shot holes, whichever is worse.</summary>
        public float Wear(int i) => wear != null && i < wear.Length ? Mathf.Max(wear[i], hitWear[i]) : 0f;
        float fill = 1f, gust = 1f, leeward = 1f, brace, braceTarget;
        Vector3 windWorld = Vector3.forward; // where the wind blows TO, smoothed (sails react with some lag)

        /// <summary>+1 = full belly forward (wind from behind the canvas), down to -backwindBelly head to wind.</summary>
        float BellyAmount => Mathf.Lerp(-backwindBelly, 1f, fill);

        static bool furlWrinklesSet;

        /// <summary>
        /// The wrinkles of a furled sail, baked once from the frigate model's bundles (Editor/SailWrinkleBaker), for every
        /// sail of every ship: the shader lays them on the canvas rolled up on its yard (MECHANICS.md -> M7.4).
        /// </summary>
        static void SetFurlWrinkles()
        {
            if (furlWrinklesSet || SailingGame.Core.Looks.Off) return;
            furlWrinklesSet = true;
            var tex = Resources.Load<Texture2D>("SailSets/Sailcloth_Furled");
            Shader.SetGlobalFloat("_SailFurlOn", tex != null ? 1f : 0f);
            if (tex != null) Shader.SetGlobalTexture("_SailFurlTex", tex);
            else Debug.LogWarning("[Sails] no Resources/SailSets/Sailcloth_Furled: furled sails without wrinkles (SailingGame → Bake Furled Sail Wrinkles)");
        }

        void Awake()
        {
            hull = GetComponent<ShipHull>();
            SetFurlWrinkles();
            if (canvasMaterial == null)
            {
                var canvas = Shader.Find("SailingGame/SailCanvas");
                canvasMaterial = new Material(canvas != null ? canvas : Shader.Find("Universal Render Pipeline/Lit"));
                if (canvas == null) canvasMaterial.SetFloat("_Cull", 0f);
            }

            // One sheet, drawn from both sides by the canvas shader
            int n = vertsPerSail = (columns + 1) * (GridRows + 1);
            // Every ship (2026-12-12: the frigate too, the user: all alike; her sculpted bundles of the fore-and-aft sails
            // are hidden like Victory's)
            ownFurlShip = true;
            MeasureRolls();
            jobVerts = new NativeArray<SailVertex>(n * sails.Length, Allocator.Persistent);
            jobUVs = new NativeArray<SailUV>(n * sails.Length, Allocator.Persistent);
            jobFrames = new NativeArray<SailFrame>(sails.Length, Allocator.Persistent);
            backAt = new int[sails.Length];
            var back = new List<float>();
            for (int i = 0; i < sails.Length; i++)
            {
                bool has = sails[i].backLimit != null && sails[i].backLimit.Length == SailShapeJob.BackX * SailShapeJob.BackR;
                backAt[i] = has ? back.Count : -1;
                if (has) back.AddRange(sails[i].backLimit);
            }
            jobBack = new NativeArray<float>(Mathf.Max(back.Count, 1), Allocator.Persistent);
            for (int i = 0; i < back.Count; i++) jobBack[i] = back[i];
            jobMin = new NativeArray<Unity.Mathematics.float3>(sails.Length, Allocator.Persistent);
            jobMax = new NativeArray<Unity.Mathematics.float3>(sails.Length, Allocator.Persistent);
            var layout = new[]
            {
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 0),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, 1),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.Float32, 2, 1),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord2, VertexAttributeFormat.Float32, 1, 1),
            };
            dyn = new float[sails.Length];
            dynVel = new float[sails.Length];
            kick = new float[sails.Length];
            ripples = new Vector4[sails.Length * 2];
            rippleDirs = new Vector3[sails.Length * 2];
            puff = new float[sails.Length];
            flowSigns = new float[sails.Length];
            for (int i = 0; i < flowSigns.Length; i++) flowSigns[i] = 1f;
            for (int i = 0; i < puff.Length; i++) puff[i] = 1f;
            blocks = new MaterialPropertyBlock[sails.Length];
            for (int i = 0; i < blocks.Length; i++) blocks[i] = new MaterialPropertyBlock();
            pushed = new PushedState[sails.Length];
            puffAt = new float[sails.Length];
            for (int i = 0; i < puffAt.Length; i++) puffAt[i] = 0.01f * (i % 10) - PuffEvery;   // not all at once
            lastBounds = new Bounds[sails.Length];
            int[] tris = sailTris = BuildTriangles();
            meshes = new Mesh[sails.Length];
            renderers = new Renderer[sails.Length];
            for (int i = 0; i < sails.Length; i++)
            {
                var go = new GameObject("Sail_" + sails[i].name);
                go.transform.SetParent(sails[i].frame != null ? sails[i].frame : transform, false);
                var mesh = new Mesh { name = go.name };
                mesh.MarkDynamic();
                mesh.SetVertexBufferParams(n, layout);
                mesh.SetIndexBufferParams(tris.Length, n > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16);
                if (n > 65535) mesh.SetIndexBufferData(tris, 0, 0, tris.Length, NoChecks);
                else
                {
                    var t16 = new ushort[tris.Length];
                    for (int t = 0; t < tris.Length; t++) t16[t] = (ushort)tris[t];
                    mesh.SetIndexBufferData(t16, 0, 0, t16.Length, NoChecks);
                }
                mesh.SetSubMesh(0, new SubMeshDescriptor(0, tris.Length), NoChecks);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterial = canvasMaterial;
                meshes[i] = mesh;
                renderers[i] = r;
            }
            frozen = new bool[sails.Length];
            hiddenBeforeRepair = new bool[sails.Length];
            bundleReturnEnd = new float[sails.Length];
            freeLeft = new float[sails.Length];
            freeRight = new float[sails.Length];
            rags = new float[sails.Length];
            headLeft = new float[sails.Length];
            headRight = new float[sails.Length];
            limp = new float[sails.Length];
            wrecked = new bool[sails.Length];
            furledShaped = new bool[sails.Length];
            rendererOn = new sbyte[sails.Length];
            for (int i = 0; i < rendererOn.Length; i++) rendererOn[i] = -1;
            bundleOff = new bool[sails.Length];
            hurtLuck = new Vector4[sails.Length];
            for (int i = 0; i < sails.Length; i++) hurtLuck[i].x = -1f;
            furledHome = new (Transform, Vector3, Quaternion)[sails.Length];
            for (int i = 0; i < sails.Length; i++)
                if (sails[i].furled != null) furledHome[i] = (sails[i].furled.parent, sails[i].furled.localPosition, sails[i].furled.localRotation);
            if (CurrentSet != null) ApplySet(CurrentSet);
            sheetLeads = new SailRopeLeads.Corner[sails.Length];
            courseLeads = new CourseRigLead[2 * sails.Length];
            var leads = SailRopeLeads.Of(hull, this);
            if (leads != null)
                foreach (var c in leads.corners)
                {
                    if (c.kind == SailRopeLeads.Kind.Lee) sheetLeads[c.sail] = c;
                    if (c.kind == SailRopeLeads.Kind.Course) courseLeads[CourseLeadIndex(c.sail, c.side)] = new CourseRigLead { lead = c, blend = -1f };
                }
            mastBehind = new SailRopeLeads.Mast[sails.Length];
            if (leads?.masts != null)
                foreach (var m in leads.masts) mastBehind[m.sail] = m;
            StartHits();
            FindYards();
            EnsureTiers();
            StartShown();
            UpdateWind(true);
            for (int i = 0; i < sails.Length; i++) dyn[i] = BellyTarget(i, 0f);
            UpdateVisuals(0f);
            FinishShapes();
            if (GetComponent<ShipSailRopes>() == null) gameObject.AddComponent<ShipSailRopes>();
            if (!SailingGame.Core.Looks.Off && GetComponent<ShipSailCrews>() == null) gameObject.AddComponent<ShipSailCrews>();   // M3.19
        }

        SailRopeLeads.Mast[] mastBehind;        // square sails: the mast behind (null = not known)
        // The bowsprit's square sails, aback: the ropes behind them this far back from the yard (m) and from the foot (× its
        // height), the cloth beside going back this much per metre out (a mast's: 0.6)
        // The bowsprit's square sails, aback: how far a full head wind swings the middle and the corners back about the yard,
        // degrees (as far as what is behind them lets it: Sail.backLimit)
        const float SpritBackMiddle = 35f, SpritBackCorner = 75f;
        const float QuadHardBelly = 0.5f;       // four-sided staysails: belly added in a hard wind, share (M2.12)
        int[] backAt;                           // where each sail's backLimit is in jobBack (-1: none)
        NativeArray<float> jobBack;
        float aback;                            // 0..1: the wind presses the square sails back onto the masts
        SailRopeLeads.Corner[] sheetLeads;      // jibs and staysails: where the sheet leads (null = not known)
        CourseRigLead[] courseLeads;
        const float CourseFootScale = 0.85f, CourseLeadShiftTime = 1.5f;

        struct CourseRigLead
        {
            public SailRopeLeads.Corner lead;
            public float blend;
            public bool tack;
        }

        static int CourseLeadIndex(int sail, int side) => 2 * sail + (side < 0 ? 0 : 1);

        internal Vector3 CourseLead(SailRopeLeads.Corner lead)
        {
            float blend = courseLeads[CourseLeadIndex(lead.sail, lead.side)].blend;
            return Vector3.Lerp(lead.end, lead.other, Mathf.SmoothStep(0f, 1f, blend));
        }

        bool UpdateCourseLead(int index, int side, Transform yard, float dt, out Vector3 point)
        {
            ref var state = ref courseLeads[CourseLeadIndex(index, side)];
            point = Vector3.zero;
            if (state.lead == null) return false;
            float forward = -side * hull.bowSign * Mathf.Sin(brace * Mathf.Deg2Rad);
            state.tack = forward > (state.tack ? 0.3f : 0.4f);
            float goal = state.tack ? 1f : 0f;
            state.blend = state.blend < 0f ? goal : Mathf.MoveTowards(state.blend, goal, dt / CourseLeadShiftTime);
            point = yard.InverseTransformPoint(transform.TransformPoint(CourseLead(state.lead)));
            return true;
        }

        /// <summary>Where a jib's or staysail's sheet leads now: the lee side, over the ship as the sail goes over.</summary>
        public Vector3 SheetLead(SailRopeLeads.Corner c) =>
            Vector3.Lerp(c.other, c.end, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.6f, 0.6f, leeward)));

        /// <summary>The side the wind blows to, -1..1 (ship's local x).</summary>
        public float Leeward => leeward;

        bool AnyCanvasOnScreen()
        {
            for (int i = 0; i < renderers.Length; i++)
                if (renderers[i] != null && renderers[i].isVisible) return true;
            return false;
        }

        internal bool CanvasOnScreen(int i) => renderers != null && renderers[i] != null && renderers[i].isVisible;

        readonly System.Collections.Generic.Dictionary<Transform, Matrix4x4> sailFramePoses =
            new System.Collections.Generic.Dictionary<Transform, Matrix4x4>();

        internal void InvalidateSailFramePoses() => sailFramePoses.Clear();

        internal Matrix4x4 SailFrameToShip(Transform frame)
        {
            if (frame == null) return Matrix4x4.identity;
            if (!sailFramePoses.TryGetValue(frame, out var pose))
                sailFramePoses.Add(frame, pose = transform.worldToLocalMatrix * frame.localToWorldMatrix);
            return pose;
        }

        /// <summary>
        /// Where the canvas of sail i has its lower corner now, in the ship's space (square: side -1 / +1; the others have
        /// one). False: no canvas out, or it went over the side with its mast.
        /// </summary>
        public bool Clew(int i, int side, out Vector3 point)
        {
            point = Vector3.zero;
            if (!jobVerts.IsCreated || IsFrozen(i)) return false;
            FinishShapes();
            if (jobFrames[i].visible == 0) return false;
            int last = i * vertsPerSail + GridRows * (columns + 1);     // the foot's first column
            // (a four-sided staysail's tack, side -1, is the foot's first column too)
            int col = (sails[i].kind == SailKind.Square || sails[i].quad) && side < 0 ? 0 : columns;
            point = SailFrameToShip(sails[i].frame).MultiplyPoint3x4(jobVerts[last + col].position);
            return true;
        }

        const MeshUpdateFlags NoChecks = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds |
                                         MeshUpdateFlags.DontResetBoneBounds;
        // #250: the vertices of a frame: the renderer is not told either (its box changes when mesh.bounds is set, FinishShapes)
        const MeshUpdateFlags NewShape = NoChecks | MeshUpdateFlags.DontNotifyMeshUsers;

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Sails");
            EnsureTiers();
            // Every sail of the tiers ordered comes out (all of a tier together), the others are taken in
            float crew = Mathf.Max(CrewTimeScale, 0.1f);
            float goingOut = 0f, goingIn = 0f;
            for (int i = 0; i < sails.Length; i++)
            {
                if (frozen != null && frozen[i]) continue;
                float target = Tier >= sailStep[i] ? 1f : 0f;
                if (target > sailOut[i]) goingOut += sailArea[i];
                else if (target < sailOut[i]) goingIn += sailArea[i];
                float rate = (target > sailOut[i] ? 1f / Mathf.Max(setTime, 0.1f) : 1f / Mathf.Max(furlTime, 0.1f)) / crew;
                sailOut[i] = Mathf.MoveTowards(sailOut[i], target, rate * Time.deltaTime);
            }
            // #265: the parts of Update, each its own timer in perf.log (nested in "Sails")
            using (SailingGame.Core.PerfTimer.Measure("Sails.Shown"))
            {
                UpdateShown(Time.time, Time.deltaTime, crew);
                UpdateBundledSailReturns();
                if (shown != null && !SailingGame.Core.Looks.Off) ShownHandling(out goingOut, out goingIn);
                Handling = goingOut + goingIn > 0f;
                HandlingOut = goingOut >= goingIn;
                UpdateDeployedShare();
            }
            using (SailingGame.Core.PerfTimer.Measure("Sails.Wind"))
            {
                UpdateWind(windFromScratch);
                windFromScratch = false;
            }
            // #265: whether this frame reshapes the canvas is known now: the ripples and the springs of the belly are read by
            // the shaping only, so they are advanced when it is due, by the time since (the same phase, the same springs)
            // Looks only (the arena's Still has none): the ripples, the springs, the shudder of hits and shots are for what is
            // seen; a ship out of every camera's view keeps the basics that set the canvas's shape and size
            // asked ten times a second, not every frame (a native call for each renderer): the ship comes in view a frame or
            // six late at most, and what depends on it (the springs, the 3rd-frame shaping) is not seen in that time
            if (Still || !shapedOnce) onScreen = true;
            else if (Time.time >= onScreenAt)
            {
                onScreen = AnyCanvasOnScreen();
                onScreenAt = Time.time + 0.08f + 0.01f * (GetInstanceID() & 3);
            }
            CountOffScreen();
            bool due = ShapeDue();
            springDt += Time.deltaTime;
            if (!Still && due)
            {
                using (SailingGame.Core.PerfTimer.Measure("Sails.Springs"))
                {
                    if (onScreen)
                    {
                        AdvanceRipples(springDt);
                        UpdateBellySprings(springDt, Time.time);
                    }
                    else SnapBelly();
                }
            }
            if (due) springDt = 0f;
            using (SailingGame.Core.PerfTimer.Measure("Sails.Yards"))
            {
                TurnYards(Time.deltaTime);
                // The jolt of the yards (a broadside's recoil, hits) shudders the canvas of the player's ship only
                if (!Still && !SailingGame.Core.Looks.Off && IsPlayerShip) SampleYardMotion(Time.time);
                FadeKicks(Time.deltaTime);
            }
            if (!due) return;
            shapedOnce = true;
            ShapeSerial++;
            UpdateVisuals(SailingGame.Core.BattleRng.Time);   // the battle's clock on the arena with the roll seed (M20.12), else Time.time
        }

        float springDt;

        /// <summary>Counts the frames the canvas was shaped in (#265): what follows its corners (the ropes) is worked out again only then.</summary>
        internal int ShapeSerial { get; private set; }

        /// <summary>
        /// Whether the canvas is shaped in this frame. The arena (MECHANICS.md M20.2): every n-th frame only. Balls are still
        /// tested against it (RaycastSails reads these meshes), so it is not skipped — its shape is at most n frames old.
        /// Still (no ripples, no breathing): only while sail is being set or taken in, and once a second besides
        /// (a mast gone, the yards braced round)
        /// </summary>
        bool ShapeDue()
        {
            if (ShapeEvery > 1)
            {
                int every = Still && !Handling ? ShapeEvery * 10 : ShapeEvery;
                // The arena's roll seed (M20.12): the battle's frames and the ship's side, not the instance id — the same
                // frames in battle n of every run
                int phase = SailingGame.Core.BattleRng.On
                    ? SailingGame.Core.BattleRng.Frame + (TryGetComponent<ShipTeam>(out var side) ? side.team : 0)
                    : Time.frameCount + GetInstanceID();
                return !(phase % every != 0 && shapedOnce);
            }
            else
            {
                // Far from the camera: reshaped every 2nd / 3rd frame (ShapeHalfFrom)
                var cam = Camera.main;
                camDist = cam != null ? Vector3.Distance(cam.transform.position, transform.position) : 0f;
                int every = camDist > ShapeThirdFrom ? 3 : camDist > ShapeHalfFrom ? 2 : 1;
                // #250: none of her canvas drawn last frame (no camera's view, no shadow pass): as a far ship's
                if (every < 3 && !onScreen) every = 3;
                return !(every > 1 && (Time.frameCount + GetInstanceID()) % every != 0 && shapedOnce);
            }
        }

        bool shapedOnce;
        // #250: what this script last told sail i's renderer (-1: nothing yet) and whether its bundle was put away — told
        // again only on a change (two or three native calls a sail a frame before). Nothing else switches them
        sbyte[] rendererOn;
        bool[] bundleOff;
        Vector3 frameWind;   // the wind in the frame of the sail whose SailFrame is being made (BaseFrame)
        // perf.log: ships whose canvas is out of every view (their ripples and springs are not worked out), and ships in all
        static int offScreenFrame, offScreenNow, shipsNow;
        void CountOffScreen()
        {
            if (offScreenFrame != Time.frameCount)
            {
                if (offScreenFrame != 0)
                {
                    SailingGame.Core.PerfTimer.SetValue("sailShipsOffScreen", offScreenNow);
                    SailingGame.Core.PerfTimer.SetValue("sailShips", shipsNow);
                }
                offScreenFrame = Time.frameCount; offScreenNow = shipsNow = 0;
            }
            shipsNow++;
            if (!onScreen) offScreenNow++;
        }
        bool onScreen = true;   // some of the canvas was drawn last frame (a camera's view or a shadow pass)

        /// <summary>The ship the player steers: the only one whose canvas shudders from hits and shots (everyone else's is for the looks at a distance).</summary>
        bool IsPlayerShip
        {
            get
            {
                // looked for once a second (the player changes ships rarely), not on each frame of each ship
                if (Time.time >= playerCheckAt) { isPlayer = TryGetComponent<PlayerShipInput>(out _); playerCheckAt = Time.time + 1f; }
                return isPlayer;
            }
        }
        bool isPlayer;
        float playerCheckAt, onScreenAt;
        /// <summary>No ripples and no breathing of the canvas (looks only). Set by the arena, which draws nothing.</summary>
        public static bool Still;

        /// <summary>Shape the canvas every n-th frame only (1 = every frame, the game). Set by the arena, which draws nothing.</summary>
        public static int ShapeEvery = 1;

        void LateUpdate()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Sails");
            FinishShapes();
        }

        /// <summary>Waits for the shape job (it ran alongside the rest of the frame) and hands the meshes to the GPU.</summary>
        void FinishShapes()
        {
            if (!shapeJobPending) return;
            using (SailingGame.Core.PerfTimer.Measure("Sails.Wait")) shapeJob.Complete();   // #250: the job not done yet is run here
            shapeJobPending = false;
            using var perfUpload = SailingGame.Core.PerfTimer.Measure("Sails.Upload");
            int n = vertsPerSail;
            for (int i = 0; i < sails.Length; i++)
            {
                if (jobFrames[i].visible == 0) continue;
                var mesh = meshes[i];
                mesh.SetVertexBufferData(jobVerts, i * n, 0, n, 0, NewShape);
                if (shapeJobWritesUV) mesh.SetVertexBufferData(jobUVs, i * n, 0, n, 1, NewShape);
                Vector3 mn = jobMin[i], mx = jobMax[i];
                // #265: the bounds are handed over when they moved by more than 5 cm (a native call a sail a frame before)
                var box = new Bounds((mn + mx) * 0.5f, mx - mn);
                if ((box.center - lastBounds[i].center).sqrMagnitude > 0.0025f || (box.size - lastBounds[i].size).sqrMagnitude > 0.0025f)
                {
                    mesh.bounds = box;
                    lastBounds[i] = box;
                }
            }
        }

        Vector3 BowLocal => new Vector3(0f, 0f, hull.bowSign);

        void UpdateWind(bool instant)
        {
            var wind = WindSystem.Instance;
            float held = float.NaN;
            float targetFill = 1f, targetBrace = 0f, targetGust = 1f, targetLee = leeward;
            if (wind != null)
            {
                Vector3 bow = transform.TransformDirection(BowLocal);
                bow.y = 0f;
                bow = bow.sqrMagnitude > 1e-4f ? bow.normalized : Vector3.forward;
                float twa = wind.TrueWindAngle(bow);
                // Head to wind the sails can't fill: they go slack and flog
                targetFill = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(36f, 56f, twa));
                float targetAback = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(40f, 18f, twa));
                if (HoldAback) { targetAback = Mathf.Max(targetAback, Mathf.InverseLerp(40f, 10f, HeldOff)); targetFill *= 1f - targetAback; }
                aback = instant ? targetAback : Mathf.Lerp(aback, targetAback, 1f - Mathf.Exp(-Time.deltaTime * 2f));
                targetGust = Mathf.Clamp(wind.Speed / Mathf.Max(wind.baseSpeed, 0.1f), 0.7f, 1.4f) *
                             Mathf.Clamp(wind.baseSpeed / 8f, 0.5f, 1.2f);
                targetGustRaw = targetGust;
                windSpeed = wind.Speed;
                // Running dead downwind the wind presses straight into the canvas: a deeper belly
                float targetRun = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(110f, 180f, twa));
                run = instant ? targetRun : Mathf.Lerp(run, targetRun, 1f - Mathf.Exp(-Time.deltaTime * 1.5f));

                // Where the wind blows TO, in the ship's frame
                Vector3 windTo = transform.InverseTransformDirection(wind.DirectionVector);
                windTo.y = 0f;
                if (windTo.sqrMagnitude > 1e-6f)
                {
                    windTo.Normalize();
                    float off = Vector3.SignedAngle(BowLocal, windTo, Vector3.up);
                    // Head to wind the side the wind comes from flips back and forth with every wave: the crew keeps
                    // the yards and sheets where they are until the wind is clearly on the other side
                    float braceSide = Mathf.Abs(off) > (byKind ? 160f : 150f) && Mathf.Abs(brace) > 1f ? Mathf.Sign(brace) : Mathf.Sign(off);
                    targetBrace = braceSide * braceByWind.Evaluate(Mathf.Abs(off));
                    if (Mathf.Abs(windTo.x) > 0.3f) targetLee = Mathf.Sign(windTo.x);
                    // Halfway between square and edge-on, the other way round: the most push astern the wind can give there
                    if (HoldAback) held = -Mathf.Sign(off) * 0.5f * (180f - Mathf.Abs(off));
                }
            }
            float k = instant ? 1f : 1f - Mathf.Exp(-Time.deltaTime * 2f);
            fill = Mathf.Lerp(fill, targetFill, k);
            gust = Mathf.Lerp(gust, targetGust, k);
            leeward = Mathf.Lerp(leeward, targetLee, instant ? 1f : 1f - Mathf.Exp(-Time.deltaTime * 1.2f));
            if (wind != null) windWorld = instant ? wind.DirectionVector : Vector3.Slerp(windWorld, wind.DirectionVector, k);
            // A sloppy crew leaves the yards short of where the wind wants them (toward square, or off square running)
            float ideal = targetBrace;
            if (TrimSlack > 0f)
                targetBrace = Mathf.Abs(ideal) > TrimSlack ? ideal - Mathf.Sign(ideal) * TrimSlack : ideal + (ideal >= 0f ? TrimSlack : -TrimSlack);
            if (!float.IsNaN(held)) targetBrace = held;
            braceTarget = targetBrace;
            brace = instant ? targetBrace : Mathf.MoveTowardsAngle(brace, targetBrace, braceSpeed * Mathf.Max(BraceSpeedScale, 0.1f) * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.SailWork) * Time.deltaTime);
            HeldOff = float.IsNaN(held) ? 180f : Mathf.Abs(Mathf.DeltaAngle(brace, held));
            BraceOff = Mathf.Abs(Mathf.DeltaAngle(brace, ideal));
            float err = Mathf.Min(BraceOff, 80f);
            // at most 30% lost: the yards swung across the deck after a tack still drive her somewhat (head to wind they don't anyway)
            TrimFactor = wind != null ? Mathf.Max(Mathf.Pow(Mathf.Cos(err * Mathf.Deg2Rad), Mathf.Max(trimLossPower, 0f)), 0.7f) : 1f;
        }

        void UpdateVisuals(float time)
        {
            if (meshes == null) return;
            FinishShapes();
            using var perfFrames = SailingGame.Core.PerfTimer.Measure("Sails.Frames");   // #250: each sail's frame for the shape job, its values for the shader
            EnsureTiers();
            bool uvChanged = false;
            // The time since the last shaping (a far ship is shaped every 2nd / 3rd frame only), so tears go at their pace
            float hurtDt = hurtAt >= 0f ? Mathf.Max(time - hurtAt, 0f) : Time.deltaTime;
            hurtAt = time;
            if (!SailingGame.Core.Looks.Off) UpdateHurt(hurtDt);
            for (int i = 0; i < sails.Length; i++)
            {
                var s = sails[i];
                float d = Shown(i);
                if (frozen[i] && (!wrecked[i] || SailingGame.Core.Looks.Off)) { jobFrames[i] = new SailFrame(); continue; }
                bool square = s.kind == SailKind.Square;
                if (s.furled != null)
                {
                    if (square || ownFurlShip)
                    {
                        if (!bundleOff[i]) { s.furled.gameObject.SetActive(false); bundleOff[i] = true; }   // the canvas rolls up itself
                    }
                    else
                    {
                        bundleOff[i] = false;
                        // The bundle gets thinner as canvas comes off it; gone when the sail is fully set
                        float k = Mathf.Lerp(1f, 0.25f, d);
                        s.furled.localScale = new Vector3(k, k, 1f);
                        s.furled.gameObject.SetActive(d < 0.97f);
                    }
                }
                // A fore-and-aft sail with no bundle in the model is furled in its own canvas: shown furled too (not on the arena)
                bool ownFurl = !square && ownFurlShip;
                bool visible = square || d > 0.005f || (ownFurl && !SailingGame.Core.Looks.Off);
                if (rendererOn[i] != (visible ? 1 : 0)) { renderers[i].enabled = visible; rendererOn[i] = (sbyte)(visible ? 1 : 0); }
                if (!visible) { jobFrames[i] = new SailFrame(); continue; }
                switch (s.kind)
                {
                    case SailKind.Square: jobFrames[i] = SquareFrame(s, d, time, hurtDt, i); break;
                    case SailKind.Staysail: jobFrames[i] = StaysailFrame(s, d, time, i); break;
                    default: jobFrames[i] = GaffFrame(s, d, time, i); break;
                }
                if (ownFurl)
                {
                    var f = jobFrames[i];
                    f.ownFurl = 1;
                    // The cloth over the heap's length: a staysail's (a triangle, half its box) along its stay's foot, the
                    // spanker's (~3/4 of its box) down the whole mast from the gaff to the boom
                    float luff = Vector3.Distance(s.quad ? s.p3 : s.p0, s.p1);
                    f.furlRadius = s.kind == SailKind.Staysail
                        ? FurlRadius((s.quad ? 0.8f : 0.5f) * canvasArea[i] / SailShapeJob.HeapLength(luff))
                        : FurlRadius(0.75f * canvasArea[i] / Mathf.Max(luff, 1f));
                    if (s.onMast) { f.mastShift0 = s.mastFoot - s.p0; f.mastShift1 = s.mastHead - s.p1; }
                    jobFrames[i] = f;
                }
                if (limp[i] > 0f)
                {
                    var f = jobFrames[i];
                    Limp(i, ref f);
                    jobFrames[i] = f;
                }
                // Furled right in, on a mast still standing: its shape does not change (the mesh moves with its yard or
                // stay). Shaped once, it is neither reshaped nor sent to the GPU again until it moves (M7.4)
                bool still = d <= 0f && limp[i] <= 0f && !wrecked[i];
                if (still && furledShaped[i] && uvOut[i] == d)
                {
                    var f = jobFrames[i];
                    f.visible = 0;
                    jobFrames[i] = f;
                }
                furledShaped[i] = still;
            }
            // UVs only change with the amount of sail out. A sail that is not drawn now gets them when it shows
            // (FinishShapes skips it), so it stays "not written"
            for (int i = 0; i < sails.Length; i++)
                if (Shown(i) != uvOut[i] && jobFrames[i].visible != 0) { uvChanged = true; uvOut[i] = Shown(i); }
            shapeJobWritesUV = uvChanged;
            shapeJob = new SailShapeJob
            {
                frames = jobFrames, backLimits = jobBack, columns = columns, rows = GridRows, writeUV = shapeJobWritesUV,
                vertices = jobVerts, uvs = jobUVs, boundsMin = jobMin, boundsMax = jobMax,
            }.Schedule(sails.Length, 1);
            JobHandle.ScheduleBatchedJobs();
            shapeJobPending = true;
        }

        float Slack => 1f - Mathf.Clamp01(fill);

        /// <summary>What the belly of sail i wants to be right now (gust, running, its own small breathing).</summary>
        float BellyTarget(int i, float time)
        {
            float own = (Mathf.PerlinNoise(time * 0.45f, i * 3.7f) - 0.5f) * 2f;
            float local = puff != null && i < puff.Length ? puff[i] : 1f;
            float amount = sails[i].kind == SailKind.Square ? Mathf.Lerp(BellyAmount, -abackBelly, aback) * SkewedWind(i) : BellyAmount;
            return amount * targetGustRaw * local * (1f + runningBelly * run) * (1f + bellyFlicker * own);
        }

        /// <summary>
        /// A ship out of view: the belly is what the wind asks of it at once (no gust of its own, no breathing, no spring), so the
        /// shape and the size of the canvas stay right for the shots and for the moment she comes into view.
        /// </summary>
        void SnapBelly()
        {
            if (dyn == null) return;
            for (int i = 0; i < sails.Length; i++)
            {
                float amount = sails[i].kind == SailKind.Square ? Mathf.Lerp(BellyAmount, -abackBelly, aback) * SkewedWind(i) : BellyAmount;
                dyn[i] = amount * targetGustRaw * (1f + runningBelly * run);
                dynVel[i] = 0f;
            }
        }

        const float PuffEvery = 0.1f;
        float[] puffAt;
        Bounds[] lastBounds;

        /// <summary>The canvas has mass: the belly follows the wind as a damped spring, so a gust fills it with a small snap.</summary>
        void UpdateBellySprings(float dt, float time)
        {
            if (dyn == null || dt <= 0f) return;
            float w = 2f * Mathf.PI * Mathf.Max(bellySpringHz, 0.05f);
            int steps = Mathf.CeilToInt(dt / 0.02f);
            float h = dt / steps;
            var wind = WindSystem.Instance;
            for (int i = 0; i < sails.Length; i++)
            {
                // A puff hits each sail where it is: the fore sails first, then the ones aft. #265: asked ten times a second a
                // sail, not every frame (a puff is metres wide, and the spring below smooths what it brings)
                if (time - puffAt[i] >= PuffEvery)
                {
                    puffAt[i] = time;
                    puff[i] = wind != null && renderers[i] != null ? wind.GustAt(renderers[i].bounds.center) : 1f;
                }
                float target = BellyTarget(i, time);
                for (int k = 0; k < steps; k++)
                {
                    dynVel[i] += (w * w * (target - dyn[i]) - 2f * bellyDamping * w * dynVel[i]) * h;
                    dyn[i] += dynVel[i] * h;
                }
            }
        }

        // Waves the wind drives across the canvas, from the windward edge to the leeward one: a light shiver on a
        // full sail (stronger at the free edges and when a puff hits), wild flogging on a slack one (see SailShapeJob).
        // Two waves: the main one and a shorter, slower one at half its height (one sine looked machine-made).
        float RippleK => 2f * Mathf.PI / Mathf.Max(rippleWavelength, 0.5f);
        float ripplePhase, ripplePhase2, flutterPhase;

        /// <summary>
        /// The waves run along the canvas at about a third of the wind (no faster than rippleWindCap allows). The phase is
        /// summed frame by frame: speed × absolute time made every gust jump the phase, the more the longer the game ran.
        /// </summary>
        void AdvanceRipples(float dt)
        {
            float speed = 1.5f + 0.35f * Mathf.Min(windSpeed, rippleWindCap) + 1.5f * Slack;   // a slack sail flogs faster
            ripplePhase = Mathf.Repeat(ripplePhase + RippleK * speed * dt, 2f * Mathf.PI);
            ripplePhase2 = Mathf.Repeat(ripplePhase2 + RippleK * SailFrame.SecondK * SailFrame.SecondSpeed * speed * dt, 2f * Mathf.PI);
            // The free edges: about once a second in a fresh wind, faster on a slack sail
            float hz = 0.4f + 0.08f * Mathf.Min(windSpeed, rippleWindCap) + 0.6f * Slack;
            flutterPhase = Mathf.Repeat(flutterPhase + 2f * Mathf.PI * hz * dt, 2f * Mathf.PI);
        }

        /// <summary>How hard the belly is moving right now (a gust hitting it, 0..1) or a shot has just jerked it (Kick, up to its strength).</summary>
        float GustHit(int i) => Mathf.Max(Mathf.Min(Mathf.Abs(dynVel[i]) * 3f, 1f), kick != null ? kick[i] : 0f);

        float[] kick;   // per sail: the jerk of a shot through it, fading (looks only)
        const float KickFade = 0.8f;   // s: how long the jerk of a shot through a sail takes to die away (a const: see ShipDamage.ChainSailKick)
        Vector4[] ripples;      // two a sail: the point (UV metres), the time of the shot, its height (m)
        Vector3[] rippleDirs;   // the way the shot flew, the sail mesh's space

        /// <summary>
        /// A shot has torn through sail i at <paramref name="uv"/> (UV metres, as RaycastSails gives), flying <paramref name="velocity"/>:
        /// the canvas ripples harder for KickFade (strength as the hit of a gust, 1 = the hardest) and is dragged along the shot
        /// from the hole, <paramref name="height"/> m at first (#42). Furled: nothing. Looks only.
        /// </summary>
        public void Kick(int i, float strength, float height, Vector2 uv, Vector3 velocity)
        {
            if (kick == null || i < 0 || i >= kick.Length || SailingGame.Core.Looks.Off || !IsPlayerShip) return;
            if (frozen != null && frozen[i]) return;
            float set = Shown(i);
            kick[i] = Mathf.Max(kick[i], strength * set);
            if (height * set <= 0f) return;
            // The older of its two goes
            int a = 2 * i, slot = ripples[a].z <= ripples[a + 1].z ? a : a + 1;
            ripples[slot] = new Vector4(uv.x, uv.y, Time.time, height * set);
            var s = sails[i];
            rippleDirs[slot] = (s.frame != null ? s.frame : transform).InverseTransformDirection(velocity.normalized);   // as blow below
        }

        Vector4 RippleOf(int slot, out Vector3 dir)
        {
            var r = ripples != null ? ripples[slot] : Vector4.zero;
            float age = Time.time - r.z;
            dir = rippleDirs != null ? rippleDirs[slot] : Vector3.zero;
            return r.w > 0f && age < SailShapeJob.RippleLife ? new Vector4(r.x, r.y, age, r.w) : Vector4.zero;
        }

        void FadeKicks(float dt)
        {
            if (kick == null) return;
            float k = Mathf.Exp(-3f * dt / KickFade);   // ~5% left after kickFade
            for (int i = 0; i < kick.Length; i++) kick[i] = kick[i] < 0.01f ? 0f : kick[i] * k;
        }

        /// <summary>The canvas shader's kind of a sail: as SailKind, 3 = a four-sided staysail (SailCanvas.shader).</summary>
        internal static float ShaderKind(Sail s) => s.kind == SailKind.Staysail && s.quad ? 3f : (float)s.kind;

        /// <summary>Per-sail values for the canvas shader: slack, ripple strength, flow direction (in UV metres), size, kind.</summary>
        void PushShaderState(int i, Vector2 flow, float width, float height, float deployed)
        {
            using var perfPush = SailingGame.Core.PerfTimer.Measure("Sails.Push");
            // A torn sail can't hold the wind: it hangs slacker and shivers more
            float wear = Wear(i);
            float slack = Mathf.Max(Slack, wear * 0.6f);
            EnsureDamageArrays();
            canvasArea[i] = width * height;
            flow = flow.sqrMagnitude > 1e-6f ? flow.normalized : Vector2.right;
            // kind; + 4: a fore-and-aft sail furled in its own canvas (the shader lays the furled wrinkles on its heap)
            float kind = ShaderKind(sails[i]) + (sails[i].kind != SailKind.Square && ownFurlShip ? 4f : 0f);
            if (lanterns == null) lanterns = GetComponent<ShipLanterns>();
            float lamps = lanterns != null ? lanterns.LampSlot + 1 : 0f;   // what lights her at night (M17.16)
            float far = Mathf.InverseLerp(ShadowHolesFadeFrom, ShadowHolesFadeTo, camDist);
            var state = new Vector4(slack, 0.25f + 0.75f * slack, i * 0.37f, Mathf.Clamp01(fill));
            var flowV = new Vector4(flow.x, flow.y, rags[i], Mathf.Max(pierced[i], wear));
            var size = new Vector4(width, height, kind, deployed);
            var bake = canvasBakes != null ? canvasBakes[i] : default;
            ref var p = ref pushed[i];
            // #265: the block goes to the renderer only when something in it moved by more than the eye could see. Before, every
            // sail of every ship was set and handed over every frame (the holes' 16 vectors and two textures too)
            bool same = p.valid && p.holeCount == holeCount[i] && p.lamps == lamps && p.bakeColor == bake.color &&
                        Near(p.state, state, 0.002f) && Near(p.flow, flowV, 0.002f) && Near(p.size, size, 0.002f) &&
                        Near(p.edges, pendEdges, 0.002f) && Near(p.triangle, pendTriangle, 0.002f) && Near(p.bakeSize, bake.size, 0.002f) &&
                        Mathf.Abs(p.damage - wear) < 0.002f && Mathf.Abs(p.far - far) < 1f / 128f && SameHoles(ref p, i);
            if (!same)
            {
                var block = blocks[i];
                block.SetVector(SailStateId, state);
                block.SetVectorArray(SailHolesId, holes[i]);
                block.SetFloat(SailHoleCountId, holeCount[i]);
                block.SetFloat(SailDamageId, wear);
                block.SetVector(SailFlowId, flowV);
                block.SetVector(SailSizeId, size);
                block.SetFloat(SailLampsId, lamps);
                block.SetFloat(SailFarId, far);
                block.SetVector(SailCornerEdgesId, pendEdges);
                block.SetVector(SailTriangleId, pendTriangle);
                BindCanvasBake(i);
                renderers[i].SetPropertyBlock(block);
                p.valid = true;
                p.state = state; p.flow = flowV; p.size = size; p.edges = pendEdges; p.triangle = pendTriangle;
                p.damage = wear; p.lamps = lamps; p.far = far; p.holeCount = holeCount[i];
                p.bakeColor = bake.color; p.bakeSize = bake.size;
                p.holes ??= new Vector4[MaxHolesPerSail];
                System.Array.Copy(holes[i], p.holes, MaxHolesPerSail);
            }
            pendEdges = pendTriangle = Vector4.zero;
        }

        static bool Near(Vector4 a, Vector4 b, float eps) =>
            Mathf.Abs(a.x - b.x) <= eps && Mathf.Abs(a.y - b.y) <= eps && Mathf.Abs(a.z - b.z) <= eps && Mathf.Abs(a.w - b.w) <= eps;

        bool SameHoles(ref PushedState p, int i)
        {
            if (p.holes == null) return holeCount[i] == 0;
            var now = holes[i];
            for (int k = 0; k < MaxHolesPerSail; k++)
                if (now[k] != p.holes[k]) return false;
            return true;
        }

        SailFrame BaseFrame(Sail s, float deployed, float time, int index, float depth, float phase)
        {
            frameWind = (s.frame != null ? s.frame : transform).InverseTransformDirection(windWorld);
            return new SailFrame
            {
                kind = (int)s.kind, visible = 1,
                p0 = s.p0, p1 = s.p1, p2 = s.p2, p3 = s.p3, w0 = s.w0, w1 = s.w1,
                deployed = deployed, depth = depth * (1f - 0.45f * Wear(index)), amount = dyn[index],
                bowSign = hull.bowSign, leeward = leeward, sideShift = bellySideShift, flowSign = 1f,
                k = RippleK, travelled = ripplePhase, travelled2 = ripplePhase2, phase = phase, time = time, flutter = flutterPhase,
                rippleAmount = rippleAmount, flogAmount = flogHeight, slack = Mathf.Max(Slack, Mathf.Max(Wear(index) * 0.6f, 0.7f * Mathf.Max(freeLeft[index], freeRight[index]))), hit = GustHit(index),
                freeA = freeLeft[index], freeB = freeRight[index], rags = rags[index], headA = headLeft[index], headB = headRight[index],
                headShare = 0.5f + 0.4f * Mathf.Repeat(index * 0.618f + 0.2f, 1f),
                blow = frameWind * Mathf.Clamp01(windSpeed / 12f),
                rip0 = RippleOf(2 * index, out var d0), ripDir0 = d0, rip1 = RippleOf(2 * index + 1, out var d1), ripDir1 = d1,
            };
        }

        SailFrame SquareFrame(Sail s, float deployed, float time, float dt, int index)
        {
            float height = Mathf.Max(s.p0.y - s.p1.y, 0.1f);
            // The belly grows with the canvas that is out: depth is a fraction of the CURRENT length of the sail
            // Setting: unrolled (0 .. UnrollShare), then the clews come down; the belly comes as the sheets are hauled home
            float roll = SailShapeJob.RollOf(deployed), gather = SailShapeJob.GatherOf(deployed);
            float sheeted = 1f - gather;
            var f = BaseFrame(s, deployed, time, index, squareBelly * height * sheeted * Mathf.Sqrt(sheeted), index * 1.7f);
            // The belly: the cloth bends, it does not stretch. Torn cloth holds less wind
            // (the gust factor in dyn stops growing at ~10 m/s: up to 30% more on top of it by a storm, the user 2026-12-11)
            float storm = 1f + stormBelly * Mathf.InverseLerp(7f, 14f, WindSystem.Instance != null ? WindSystem.Instance.baseSpeed : 0f);
            f.bend = Mathf.Clamp(SailShapeJob.FullBend * dyn[index] * (1f - 0.45f * Wear(index)), -0.9f, 2.1f) * storm * sheeted * Mathf.Sqrt(sheeted);
            f.bend *= 1f - 0.35f * Mathf.Max(f.freeA, f.freeB) - 0.35f * f.freeA * f.freeB;    // a loose clew spills the wind
            // A course (free foot, no yard below) hangs by its clews on long ropes; the others are sheeted to the yardarms below
            bool course = s.footBelly > 0.5f;
            if (course)
            {
                f.w1 *= CourseFootScale;
                if (!SailingGame.Core.Looks.Off)
                {
                    Transform yard = s.frame != null ? s.frame : transform;
                    if (UpdateCourseLead(index, -1, yard, dt, out var left)) { f.p2 = left; f.courseLeads |= 1; }
                    if (UpdateCourseLead(index, 1, yard, dt, out var right)) { f.p3 = right; f.courseLeads |= 2; }
                }
            }
            f.cut = course ? 1f : 1.03f;
            f.sheetPlay = course ? Mathf.Max(1.01f, 0.12f * height) : 0.3f;
            f.roll = roll;
            f.gather = gather;
            f.squareFestoons = SailingGame.Core.Looks.Off ? 0 : 1;
            // Clewed up it still holds the wind, if less than sheeted home (the user 2026-12-12: the wind does not go away)
            f.foldBag = FoldBag * Mathf.Clamp(dyn[index], -0.6f, 1.4f) * storm * (1f - 0.45f * Wear(index)) * (1f - 0.35f * Mathf.Max(f.freeA, f.freeB));
            f.slack *= 1f - 0.7f * aback;       // pressed onto the mast it does not flog
            // Its yard knocked round (M2.11): edge on to the wind it flogs
            f.slack = Mathf.Max(f.slack, 1f - Mathf.Clamp01(Mathf.Abs(SkewedWind(index)) * 2f));
            var mast = mastBehind[index];
            if (mast != null && s.frame != null)
            {
                f.mast = 1;
                // Which way the ship's length lies in the yard's frame (the yard braced round, the mast stays)
                Vector3 ahead = Quaternion.Inverse(s.frame.localRotation) * new Vector3(0f, 0f, hull.bowSign);
                var dir = new Unity.Mathematics.float2(ahead.x, ahead.z);
                f.mastHead = dir * (mast.head - SailShapeJob.MastRadius);
                f.mastFoot = dir * (mast.foot - SailShapeJob.MastRadius);
            }
            else if (s.clewLeadA != Vector3.zero && s.frame != null)
            {
                // The bowsprit's (MECHANICS.md M2.12; the user, #271: their own kind of sail): a wind from ahead lays them
                // back about the yard, the corners much further than the middle, onto what is behind them (SailShapeJob.
                // SpritBack, the limits from the model: Sail.backLimit); their sheets go slack
                Vector3 ahead = Quaternion.Inverse(s.frame.localRotation) * new Vector3(0f, 0f, hull.bowSign);
                Vector3 windHere = frameWind;
                float hard = aback * Mathf.Clamp01(windSpeed / 8f) * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.6f, 1f, deployed));
                f.sprit = 1;
                f.backAt = backAt != null ? backAt[index] : -1;
                f.aftSign = ahead.z >= 0f ? -1f : 1f;
                f.backWind = hard * SpritBackMiddle * Mathf.Deg2Rad;
                f.backCorner = hard * SpritBackCorner * Mathf.Deg2Rad;
                f.backSide = Mathf.Clamp(windHere.x / Mathf.Max(windHere.magnitude, 0.01f), -1f, 1f);
                f.backHalf = s.backHalf > 0f ? s.backHalf : Mathf.Max(s.w0, s.w1);
                f.backLength = height;
            }
            // While the sail comes down its foot hangs free; once fully set the sheets pull it to the yard below
            f.footBelly = Mathf.Lerp(0.8f, s.footBelly, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.85f, 1f, deployed)));
            // Wind across the sail (in the yard's frame): the deepest point moves toward leeward and the canvas leans downwind
            Vector3 windLocal = frameWind;
            f.windAcross = windLocal.x;
            f.skew = Mathf.Clamp(windLocal.x * bellySkew, -0.6f, 0.6f);
            if (Mathf.Abs(windLocal.x) > 0.3f) flowSigns[index] = Mathf.Sign(windLocal.x);
            f.flowSign = flowSigns[index];
            f.rollRadius = rollRadius[index];
            f.rollCentre = rollCentre[index];
            // Both rig builders set w0 to 95% of the yard's half-length. Reach the yardarms with tapered cloth.
            f.rollHalf = f.squareFestoons != 0 ? s.w0 / 0.95f : rollHalf[index];
            ShiftClews(index, ref f);
            float sideLength = Mathf.Sqrt(height * height + (f.w1 - f.w0) * (f.w1 - f.w0));
            pendEdges = new Vector4(2f * f.w0, 2f * f.w1, sideLength, sideLength);
            PushShaderState(index, new Vector2(f.flowSign, 0.35f), 2f * Mathf.Max(f.w0, f.w1), height, deployed);
            SetYardPulses(index, ref f);
            return f;
        }

        SailFrame StaysailFrame(Sail s, float deployed, float time, int index)
        {
            float luff = Vector3.Distance(s.p0, s.p1);
            float foot = Vector3.Distance(s.p0, s.p2);
            // Seen along the stay: the clew hangs at "reach" from it, straight under it at rest (down), and swings round it
            Vector3 stay = (s.p1 - s.p0) / Mathf.Max(luff, 0.1f);
            // Flat cloth coordinates and the three edge distances use the original rig triangle.
            Vector4 flat = FlatStaysail(s, luff, foot);
            Vector3 hub = s.p0 + stay * flat.x;
            float reach = flat.y;
            if (s.quad)
            {
                // Four-sided: the cloth drawn by its own four edges (SailCanvas.shader kind 3), as the bake has it
                Vector4 e = s.QuadEdges;
                pendEdges = e;
                PushShaderState(index, new Vector2(0.25f, 1f), e.x, 0.5f * (e.z + e.w), deployed);
            }
            else
            {
                pendTriangle = flat;
                PushShaderState(index, new Vector2(0.25f, 1f), luff, foot, deployed);
            }
            Vector3 down = (s.p2 - hub) / reach;
            var f = BaseFrame(s, deployed, time, index, 0.25f * reach, index * 2.3f);
            // Four-sided: the clew swings about the line from its fixed tack to the head (the cloth between twists)
            if (s.quad) { f.quad = 1; f.throat = s.p3; }
            // The belly, and the slope at which the cloth comes into the clew because of it
            float belly = jibBelly * Mathf.Clamp(dyn[index], -1f, 1.8f) * (1f - 0.45f * Wear(index)) * leeward;
            float slope = Mathf.Atan(4f * belly);
            // Cloth and sheet pull in one line: the sail swings until the sheet carries on where the cloth leaves off. The
            // more it bellies, the farther out; no wind in it, the sail, the clew and the sheet are in one plane
            float angle = slope;
            var lead = sheetLeads[index];
            if (lead != null)
            {
                Vector3 to = SheetLead(lead) - hub;
                float toSide = to.x, toDown = Vector3.Dot(to, down);
                float sheet = 0f;
                for (int k = 0; k < 5; k++)
                {
                    sheet = Mathf.Atan2(toSide - reach * Mathf.Sin(angle), Mathf.Max(toDown - reach * Mathf.Cos(angle), 0.15f * reach));
                    angle = Mathf.Clamp(0.5f * (angle + sheet + slope), -0.75f, 0.75f);
                }
                // As far out as it goes, the sheet short: it holds the sail flatter
                if (Mathf.Abs(angle) > 0.74f) belly = 0.25f * Mathf.Tan(Mathf.Clamp(angle - sheet, -0.65f, 0.65f));
            }
            if (f.freeB > 0.01f)
            {
                // The sheet gone: it streams from the stay, downwind and down by its weight
                Vector3 blow = Blow;
                float flag = Mathf.Clamp(Mathf.Atan2(2.2f * blow.x, Mathf.Max(1f + 1.5f * Vector3.Dot(blow, down), 0.25f)), -1.3f, 1.3f);
                angle = Mathf.Lerp(angle, flag, f.freeB);
                belly *= 1f - 0.8f * f.freeB;
            }
            float wag = Mathf.Sin(1.9f * time + index) + 0.5f * Mathf.Sin(3.1f * time + index * 2.3f);
            angle += (0.015f + 0.05f * Slack) * wag;
            float sn = Mathf.Sin(angle), cs = Mathf.Cos(angle);
            f.p2 = hub + reach * (sn * Vector3.right + cs * down);
            f.p3 = cs * Vector3.right - sn * down;
            // A four-sided one fills out more in a hard wind (its foot and leech are free, the user in the game, #271): up
            // to QuadHardBelly more from 6 to 14 m/s (M2.12)
            if (s.quad) belly *= 1f + QuadHardBelly * Mathf.InverseLerp(6f, 14f, windSpeed);
            f.w0 = belly * reach;
            if (f.headB > 0.01f)
            {
                // The halyard gone: the head slides down the stay, the cloth bunches under it
                float down01 = Mathf.SmoothStep(0f, 1f, f.headB);
                f.p1 = Vector3.Lerp(s.p1, s.quad ? s.p3 : s.p0, down01 * Mathf.Lerp(0.5f, 0.7f, f.headShare));
                f.p2 = (Vector3)f.p2 + Vector3.down * (0.15f * reach * down01);
                f.slack = Mathf.Max(f.slack, 0.8f * down01);
            }
            return f;
        }

        SailFrame GaffFrame(Sail s, float deployed, float time, int index)
        {
            float luff = Vector3.Distance(s.p0, s.p1);
            float head = Vector3.Distance(s.p1, s.p2);
            pendEdges = new Vector4(head, Vector3.Distance(s.p0, s.p3), luff, Vector3.Distance(s.p2, s.p3));
            PushShaderState(index, new Vector2(1f, 0.15f), head, luff, deployed);
            return BaseFrame(s, deployed, time, index, foreAftBelly * Mathf.Max(luff, head) * deployed, index * 3.1f);
        }

        /// <summary>Sail order as 0..1 (the AI's): rounded to the nearest tier, any canvas asked for gives at least the upper tier.</summary>
        public void SetLevel(float level)
        {
            level = Mathf.Clamp01(level);
            SetTier(level > 0.02f ? Mathf.Max(1, Mathf.RoundToInt(level * FullTier)) : 0);
        }

        /// <summary>Sail order in tiers, 0..FullTier (W adds one, S takes one away).</summary>
        public void SetTier(int tier) => Tier = Mathf.Clamp(tier, 0, FullTier);

        /// <summary>Sail order in tiers with the canvas already there, no crew work (#165: the capture runs' set sails).</summary>
        public void SetNow(int tier)
        {
            EnsureTiers();
            SetTier(tier);
            for (int i = 0; i < sails.Length; i++) { sailOut[i] = Tier >= sailStep[i] ? 1f : 0f; uvOut[i] = -1f; }
            SyncShown();
            UpdateDeployedShare();
        }

        /// <summary>Start the battle already under cruising canvas, with the yards set for this tack.</summary>
        internal void StartUnderWay()
        {
            EnsureTiers();
            ResetRigForBattle();
            SetNow(byKind ? cruisingTier : 2);
            TrimSlack = 0f;
            brace = 0f;   // the previous tack must not influence the initial trim
            UpdateWind(true);
            windFromScratch = false;
            TurnYards(float.PositiveInfinity);
            if (meshes != null)
            {
                SnapBelly();
                UpdateVisuals(SailingGame.Core.BattleRng.Time);
                FinishShapes();
            }
        }

        /// <summary>The tier the ship starts a battle with (<see cref="startLevel"/>).</summary>
        public int StartTier => Mathf.RoundToInt(Mathf.Clamp01(startLevel) * FullTier);

        /// <summary>
        /// A new battle (BattleManager.Begin, #75): the order back to <see cref="StartTier"/> and the canvas already as
        /// it is at the game's start (no crew work carried over from the last battle).
        /// </summary>
        public void ResetToStart()
        {
            SetNow(StartTier);
            ResetRigForBattle();
        }

        void ResetRigForBattle()
        {
            Handling = false;
            HoldAback = false;
            // Nothing of the last battle (issue 96): the canvas is shaped anew, the smoothed wind (fill, brace — up to
            // -30% of the drive) starts from this battle's heading and wind, not from where the last one ended
            shapedOnce = false;
            windFromScratch = true;
            yardSampleTime = float.NegativeInfinity;
            if (yardMotion != null) Array.Clear(yardMotion, 0, yardMotion.Length);
        }
        bool windFromScratch;

        int[] sailTris;
        // Ball tests against the canvas (CannonballSystem, every ball every frame): the sails' vertices and UVs are read
        // from their meshes once a frame, not once per ball (a grape broadside is ~400 pellets: copying every sail's
        // vertices for each of them cost ~1 ms a frame, perf.log 2026-12-08), and a ball far from all of this ship's
        // canvas is turned away by one box test. MECHANICS.md -> M15
        System.Collections.Generic.List<Vector3>[] hitVerts;
        System.Collections.Generic.List<Vector2>[] hitUVs;
        int[] vertsFrame, uvsFrame;
        Bounds allSails;
        int allSailsFrame = -1;
        bool anySail;

        /// <summary>
        /// Shot can hit sail i: it is shown, working and its canvas is out of the roll (a square sail still rolled up or
        /// just unrolling is not a target; fore-and-aft: any canvas out).
        /// </summary>
        bool SailHittable(int i) => renderers[i] != null && renderers[i].enabled && !frozen[i] &&
                                    (sailOut == null || Shown(i) > (sails[i].kind == SailKind.Square ? SailShapeJob.HitShare : 0.005f));

        /// <summary>World box round every set sail of this ship, once a frame.</summary>
        bool SailsBox(out Bounds box)
        {
            if (allSailsFrame != Time.frameCount)
            {
                allSailsFrame = Time.frameCount;
                anySail = false;
                // #250: each sail's own box and whether a ball can meet it are found here once a frame, so that a ball
                // inside the ship's box asks the engine nothing for the sails it does not cross
                if (sailBox == null || sailBox.Length != meshes.Length) { sailBox = new Bounds[meshes.Length]; sailMet = new bool[meshes.Length]; }
                for (int i = 0; i < meshes.Length; i++)
                {
                    if (!(sailMet[i] = SailHittable(i))) continue;
                    Bounds one = renderers[i].bounds;
                    if (!anySail) { allSails = one; anySail = true; }
                    else allSails.Encapsulate(one);
                    one.Expand(0.6f);
                    sailBox[i] = one;
                }
                if (anySail) allSails.Expand(0.6f);
            }
            box = allSails;
            return anySail;
        }

        Bounds[] sailBox;
        bool[] sailMet;

        static bool SegmentHitsBox(Bounds box, Vector3 a, Vector3 b)
        {
            Vector3 d = b - a;
            float len = d.magnitude;
            if (len < 1e-5f) return box.Contains(a);
            return box.IntersectRay(new Ray(a, d / len), out float enter) && enter <= len;
        }

        /// <summary>
        /// #207: how deep the gaff sail's belly is now, m (0 furled; the deepest point is ~0.8 of it, to leeward) — the
        /// ensign keeps its cloth off the spanker by it (ShipPennants.OffSpanker).
        /// </summary>
        public float GaffBellyNow(int i)
        {
            if (dyn == null || sails == null || i < 0 || i >= sails.Length || i >= dyn.Length || sails[i].kind != SailKind.Gaff) return 0f;
            var s = sails[i];
            return Mathf.Abs(foreAftBelly * Mathf.Max(Vector3.Distance(s.p0, s.p1), Vector3.Distance(s.p1, s.p2)) * SeenOut(i) * dyn[i]);
        }

        int[,] cornerVertex;

        /// <summary>
        /// #207: a corner of the gaff sail's canvas (2 = peak, 3 = clew, as <see cref="Sail.p2"/> / p3) where the canvas
        /// has it now, world — for the ensign to hang along the canvas's leech (not the spars': the gaff and the boom reach
        /// past the canvas, and the canvas bellies and twists off the drawn corners). The vertex is the canvas's nearest
        /// to the drawn corner once it is fully set; false while it is not set.
        /// </summary>
        public bool GaffCornerNow(int i, int corner, out Vector3 world)
        {
            world = default;
            if (meshes == null || renderers == null || i < 0 || i >= meshes.Length || renderers[i] == null || !renderers[i].enabled) return false;
            if (sails[i].kind != SailKind.Gaff || (sailOut != null && Shown(i) < 0.99f)) return false;
            var v = SailVerts(i);
            if (v.Count == 0) return false;
            if (cornerVertex == null || cornerVertex.GetLength(0) != meshes.Length)
            {
                cornerVertex = new int[meshes.Length, 4];
                for (int k = 0; k < meshes.Length; k++) for (int c = 0; c < 4; c++) cornerVertex[k, c] = -1;
            }
            int idx = cornerVertex[i, corner];
            if (idx < 0 || idx >= v.Count)
            {
                Vector3 drawn = corner == 0 ? sails[i].p0 : corner == 1 ? sails[i].p1 : corner == 2 ? sails[i].p2 : sails[i].p3;
                float best = float.MaxValue;
                for (int k = 0; k < v.Count; k++)
                {
                    float d = (v[k] - drawn).sqrMagnitude;
                    if (d < best) { best = d; idx = k; }
                }
                cornerVertex[i, corner] = idx;
            }
            world = renderers[i].transform.TransformPoint(v[idx]);
            return true;
        }

        System.Collections.Generic.List<Vector3> SailVerts(int i)
        {
            if (hitVerts == null || hitVerts.Length != meshes.Length)
            {
                hitVerts = new System.Collections.Generic.List<Vector3>[meshes.Length];
                hitUVs = new System.Collections.Generic.List<Vector2>[meshes.Length];
                vertsFrame = new int[meshes.Length];
                uvsFrame = new int[meshes.Length];
                for (int k = 0; k < meshes.Length; k++) { vertsFrame[k] = uvsFrame[k] = -1; }
            }
            if (vertsFrame[i] != Time.frameCount)
            {
                hitVerts[i] ??= new System.Collections.Generic.List<Vector3>(vertsPerSail);
                meshes[i].GetVertices(hitVerts[i]);
                vertsFrame[i] = Time.frameCount;
            }
            return hitVerts[i];
        }

        System.Collections.Generic.List<Vector2> SailUVs(int i)
        {
            SailVerts(i);
            if (uvsFrame[i] != Time.frameCount)
            {
                hitUVs[i] ??= new System.Collections.Generic.List<Vector2>(vertsPerSail);
                meshes[i].GetUVs(0, hitUVs[i]);
                uvsFrame[i] = Time.frameCount;
            }
            return hitUVs[i];
        }


        /// <summary>#250: sail i's box in the world, 0.6 m wider, asked of its renderer once a frame (a native call for every
        /// ball and sail before: the balls all move in one Update, the sails do not move meanwhile).</summary>
        /// <summary>
        /// The first sail a ball's move from <paramref name="a"/> to <paramref name="b"/> (world) goes through, skipping
        /// <paramref name="skipSail"/> (the one it just tore). Point, normal (toward the ball) and UV on that sail.
        /// </summary>
        public bool RaycastSails(Vector3 a, Vector3 b, int skipSail, out int sail, out Vector3 point, out Vector3 normal, out Vector2 uv)
        {
            sail = -1; point = normal = Vector3.zero; uv = Vector2.zero;
            if (meshes == null || sailTris == null) return false;
            if (!SailsBox(out var box) || !SegmentHitsBox(box, a, b)) return false;
            float best = float.MaxValue;
            for (int i = 0; i < meshes.Length; i++)
            {
                // (frozen: a sail lost to a hit earlier in this frame is not met again)
                if (i == skipSail || !sailMet[i] || frozen[i]) continue;
                if (!SegmentHitsBox(sailBox[i], a, b)) continue;
                var t = renderers[i].transform;
                Vector3 la = t.InverseTransformPoint(a), lb = t.InverseTransformPoint(b);
                Vector3 d = lb - la;
                Bounds bounds = meshes[i].bounds;
                bounds.Expand(0.3f);
                if (!bounds.IntersectRay(new Ray(la, d), out float enter) || enter > d.magnitude) continue;
                var verts = SailVerts(i);
                for (int k = 0; k < sailTris.Length; k += 3)
                {
                    Vector3 v0 = verts[sailTris[k]], v1 = verts[sailTris[k + 1]], v2 = verts[sailTris[k + 2]];
                    if (!SegmentTriangle(la, d, v0, v1, v2, out float tt, out float bu, out float bv) || tt >= best) continue;
                    var uvs = SailUVs(i);
                    best = tt;
                    sail = i;
                    Vector3 lp = la + d * tt;
                    point = t.TransformPoint(lp);
                    Vector3 n = Vector3.Cross(v1 - v0, v2 - v0).normalized;
                    if (Vector3.Dot(n, d) > 0f) n = -n;
                    normal = t.TransformDirection(n);
                    uv = uvs.Count > sailTris[k + 2]
                        ? uvs[sailTris[k]] * (1f - bu - bv) + uvs[sailTris[k + 1]] * bu + uvs[sailTris[k + 2]] * bv
                        : Vector2.zero;
                }
            }
            return sail >= 0;
        }

        /// <summary>Möller–Trumbore, both sides; t in 0..1 along the segment.</summary>
        static bool SegmentTriangle(Vector3 o, Vector3 d, Vector3 v0, Vector3 v1, Vector3 v2, out float t, out float u, out float v)
        {
            t = u = v = 0f;
            Vector3 e1 = v1 - v0, e2 = v2 - v0;
            Vector3 p = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, p);
            if (Mathf.Abs(det) < 1e-9f) return false;
            float inv = 1f / det;
            Vector3 s = o - v0;
            u = Vector3.Dot(s, p) * inv;
            if (u < 0f || u > 1f) return false;
            Vector3 q = Vector3.Cross(s, e1);
            v = Vector3.Dot(d, q) * inv;
            if (v < 0f || u + v > 1f) return false;
            t = Vector3.Dot(e2, q) * inv;
            return t >= 0f && t <= 1f;
        }

        /// <summary>
        /// Where each square sail's roll lies: the model's furled bundle (cut out by SailRigBuilder) measured in the yard's
        /// frame: its middle, half its thickness, its length. No bundle: just above the yard, 0.3 m thick.
        /// </summary>
        /// <summary>
        /// How thick a furled sail is (half of it, m), by the cloth per metre of its roll or heap (m²/m): the cloth heaped
        /// takes FurlThickness of room for every m² (MECHANICS.md -> M7.4). A course 12 m deep: 0.62 m.
        /// </summary>
        static float FurlRadius(float clothPerMetre) => Mathf.Clamp(Mathf.Sqrt(Mathf.Max(clothPerMetre, 0f) * FurlThickness / Mathf.PI), 0.12f, 0.9f);
        /// <summary>Room one m² of furled canvas takes across the roll, m (loosely heaped, air between the folds).</summary>
        const float FurlThickness = 0.1f;

        void MeasureRolls()
        {
            int n = sails.Length;
            rollCentre = new Vector3[n];
            rollRadius = new float[n];
            rollHalf = new float[n];
            for (int i = 0; i < n; i++)
            {
                var s = sails[i];
                if (s.kind != SailKind.Square) continue;
                // As thick as its cloth makes it (its depth: the cloth per metre of yard), under the yard, every ship
                // (2026-12-12, the user: too thin; under the yard, up close to it). Tied to it every ~0.5 m, it hugs the
                // yard, wrapped round its underside and fore side
                float r0 = FurlRadius(Mathf.Max(s.p0.y - s.p1.y, 0.1f));
                rollCentre[i] = s.p0 + new Vector3(0f, -0.4f * r0, 0.3f * r0 * hull.bowSign);
                rollRadius[i] = r0;
                rollHalf[i] = s.w0 * 0.85f;
                if (s.furled == null) continue;
                Transform frame = s.frame != null ? s.frame : transform;
                bool any = false;
                var b = new Bounds();
                foreach (var mf in s.furled.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh == null) continue;
                    var mb = mf.sharedMesh.bounds;
                    Matrix4x4 toFrame = frame.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                    for (int k = 0; k < 8; k++)
                    {
                        var corner = mb.center + Vector3.Scale(mb.extents, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
                        var q = toFrame.MultiplyPoint3x4(corner);
                        if (!any) { b = new Bounds(q, Vector3.zero); any = true; }
                        else b.Encapsulate(q);
                    }
                }
                if (!any) continue;
                // The model's bundle gives only how long the roll is
                rollHalf[i] = Mathf.Clamp(b.extents.x * 0.95f, 0.5f, Mathf.Max(s.w0, s.w1) * 1.05f);
            }
        }

        int[] BuildTriangles()
        {
            var tris = new int[columns * GridRows * 6];
            int t = 0;
            for (int r = 0; r < GridRows; r++)
            for (int c = 0; c < columns; c++)
            {
                int a = r * (columns + 1) + c, b = a + 1, d = a + columns + 1, e = d + 1;
                // One side; the canvas shader draws both and flips the normal on the back
                tris[t++] = a; tris[t++] = b; tris[t++] = d;
                tris[t++] = b; tris[t++] = e; tris[t++] = d;
            }
            return tris;
        }

        void OnDestroy()
        {
            shapeJob.Complete();
            ReleaseCanvasBakes();
            if (jobVerts.IsCreated) jobVerts.Dispose();
            if (jobUVs.IsCreated) jobUVs.Dispose();
            if (jobFrames.IsCreated) jobFrames.Dispose();
            if (jobBack.IsCreated) jobBack.Dispose();
            if (jobMin.IsCreated) jobMin.Dispose();
            if (jobMax.IsCreated) jobMax.Dispose();
            if (ownMaterial && canvasMaterial != null) Destroy(canvasMaterial);
            if (meshes == null) return;
            foreach (var m in meshes) if (m != null) Destroy(m);
        }
    }
}
