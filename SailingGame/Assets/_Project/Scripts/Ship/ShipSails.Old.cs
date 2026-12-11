using System;
using Unity.Jobs;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// TEMPORARY, for the sails' performance test (Core/SailPerfTest): the sails as they were before 2026-12-11 (commit
    /// 2da3401^ — stretched cloth, no ropes, round holes, frozen on a fallen mast) next to the ones there are now, and a
    /// way to set any damage and take it back. Delete together with OldSailShapeJob, SailCanvasOld.shader and SailPerfTest.
    /// </summary>
    public partial class ShipSails
    {
        public static bool OldLook { get; private set; }
        int oldFrames;
        Material oldMaterial;

        public static void SetOldLook(bool on)
        {
            OldLook = on;
            foreach (var s in FindObjectsByType<ShipSails>(FindObjectsSortMode.None)) s.ApplyLook();
        }

        void ApplyLook()
        {
            FinishShapes();
            oldFrames = 0;
            if (OldLook && oldMaterial == null)
            {
                var shader = Resources.Load<Shader>("SailCanvasOld");
                if (shader != null) oldMaterial = new Material(canvasMaterial) { shader = shader };
            }
            for (int i = 0; i < sails.Length; i++)
            {
                renderers[i].sharedMaterial = OldLook && oldMaterial != null ? oldMaterial : canvasMaterial;
                uvOut[i] = -1f;
                if (OldLook) headLeft[i] = headRight[i] = freeLeft[i] = freeRight[i] = rags[i] = limp[i] = 0f;
            }
        }

        SailFrame OldFrame(Sail s, float deployed, float time, int index)
        {
            if (s.kind == SailKind.Gaff) return GaffFrame(s, deployed, time, index);
            if (s.kind == SailKind.Staysail)
            {
                float luff = Vector3.Distance(s.p0, s.p1), foot = Vector3.Distance(s.p0, s.p2);
                PushShaderState(index, new Vector2(0.25f, 1f), luff, foot, deployed);
                return BaseFrame(s, deployed, time, index, foreAftBelly * luff, index * 2.3f);
            }
            float height = Mathf.Max(s.p0.y - s.p1.y, 0.1f);
            float roll = SailShapeJob.RollOf(deployed), gather = SailShapeJob.GatherOf(deployed);
            float sheeted = 1f - gather;
            var f = BaseFrame(s, deployed, time, index, squareBelly * height * sheeted * Mathf.Sqrt(sheeted), index * 1.7f);
            f.roll = roll;
            f.gather = gather;
            f.footBelly = Mathf.Lerp(0.8f, s.footBelly, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.85f, 1f, deployed)));
            Vector3 windLocal = (s.frame != null ? s.frame : transform).InverseTransformDirection(windWorld);
            f.windAcross = windLocal.x;
            f.skew = Mathf.Clamp(windLocal.x * bellySkew, -0.6f, 0.6f);
            if (Mathf.Abs(windLocal.x) > 0.3f) flowSigns[index] = Mathf.Sign(windLocal.x);
            f.flowSign = flowSigns[index];
            f.rollRadius = rollRadius[index];
            f.rollCentre = rollCentre[index];
            f.rollHalf = rollHalf[index];
            PushShaderState(index, new Vector2(f.flowSign, 0.35f), 2f * Mathf.Max(s.w0, s.w1), height, deployed);
            return f;
        }

        /// <summary>The shape job on this thread alone, ms (all the sails of this ship): what its workers spend on a frame.</summary>
        public double BenchShapes(int times)
        {
            FinishShapes();
            if (!jobFrames.IsCreated) return 0;
            double best = double.MaxValue;      // the quickest: the others were interrupted
            var watch = new System.Diagnostics.Stopwatch();
            for (int k = 0; k < times; k++)
            {
                watch.Restart();
                if (OldLook)
                    new OldSailShapeJob
                    {
                        frames = jobFrames, columns = columns, rows = GridRows, writeUV = false,
                        vertices = jobVerts, uvs = jobUVs, boundsMin = jobMin, boundsMax = jobMax,
                    }.Run(sails.Length);
                else
                    new SailShapeJob
                    {
                        frames = jobFrames, columns = columns, rows = GridRows, writeUV = false,
                        vertices = jobVerts, uvs = jobUVs, boundsMin = jobMin, boundsMax = jobMax,
                    }.Run(sails.Length);
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            }
            return best;
        }

        // ------------------------------------------------------------------ the test's damage, and back

        class Kept
        {
            public float[] sailOut, wear, hitWear, pierced;
            public Vector4[][] holes;
            public int[] holeCount, holeNext, forced;
        }

        Kept kept;

        public void TestBegin()
        {
            EnsureTiers();
            EnsureDamageArrays();
            kept = new Kept
            {
                sailOut = (float[])sailOut.Clone(), wear = (float[])wear.Clone(), hitWear = (float[])hitWear.Clone(), pierced = (float[])pierced.Clone(),
                holes = Array.ConvertAll(holes, h => (Vector4[])h.Clone()), holeCount = (int[])holeCount.Clone(),
                holeNext = (int[])holeNext.Clone(), forced = (int[])hurtForced.Clone(),
            };
            for (int i = 0; i < sails.Length; i++) sailOut[i] = 1f;
        }

        public void TestEnd()
        {
            if (kept == null) return;
            sailOut = kept.sailOut; wear = kept.wear; hitWear = kept.hitWear; pierced = kept.pierced; holes = kept.holes;
            holeCount = kept.holeCount; holeNext = kept.holeNext; hurtForced = kept.forced;
            kept = null;
        }

        /// <summary>The same damage every time: 0 none, 1 light, 2 middling, 3 heavy.</summary>
        public void TestDamage(int level)
        {
            for (int i = 0; i < sails.Length; i++)
            {
                pierced[i] = wear[i] = hitWear[i] = new[] { 0f, 0.3f, 0.6f, 1f }[level];
                holeCount[i] = holeNext[i] = 0;
                var hurt = level switch
                {
                    1 => i % 3 == 0 ? (i % 2 == 0 ? SailHurt.LeftClew : SailHurt.RightClew) : SailHurt.None,
                    2 => sails[i].kind == SailKind.Square ? new[] { SailHurt.LeftClew, SailHurt.RightHead, SailHurt.BothClews, SailHurt.LeftHead }[i % 4]
                       : new[] { SailHurt.RightClew, SailHurt.Tack, SailHurt.Halyard }[i % 3],
                    3 => i % 2 == 0 ? SailHurt.Rags : SailHurt.BothClews,
                    _ => SailHurt.None,
                };
                hurtForced[i] = (int)hurt;
                var s = sails[i];
                float w = s.kind == SailKind.Square ? Mathf.Max(s.w0, s.w1) * 2f : Vector3.Distance(s.p0, s.p1);
                float h = s.kind == SailKind.Square ? s.p0.y - s.p1.y : Vector3.Distance(s.p0, s.p2);
                int n = new[] { 0, 2, 6, 14 }[level];
                for (int k = 0; k < n; k++)
                {
                    float x = Mathf.Repeat(0.37f + k * 0.618f + i * 0.13f, 1f) * 0.8f + 0.1f, y = Mathf.Repeat(0.21f + k * 0.414f + i * 0.29f, 1f) * 0.8f + 0.1f;
                    bool chain = k % 4 == 3;
                    holes[i][k] = new Vector4((s.kind == SailKind.Square ? x - 0.5f : x) * w, y * h, chain ? 0.6f : 0.35f, chain ? 3.5f : 1f);
                }
                holeCount[i] = holeNext[i] = n;
            }
        }
    }
}
