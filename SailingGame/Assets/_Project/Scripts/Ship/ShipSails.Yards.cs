using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Yards knocked out of place (MECHANICS.md -> M2.11): at some damage of a mast one of its yards hangs by one end (its
    /// lift shot away) or stands turned (its brace). Its sail goes with it; the sail above, sheeted to its yardarms, has
    /// its lower corners pulled along. Looks only (the yard is hit where it is seen). Mended, they come back.
    /// </summary>
    public partial class ShipSails
    {
        public enum YardHurt { None, TiltLeft, TiltRight, TurnLeft, TurnRight }

        class YardState
        {
            public int sail = -1;                   // the square sail bent to it
            public int group;                       // the yards of one mast
            public float tilt, turn;                // now, degrees
            public Vector2 luck;                    // how far (0..1), tilt / turn
            public int forced = -1;                 // the F11 panel's (-1 = by the damage)
        }

        class MastLuck { public float z, at = -1f; public int yard = -1; public YardHurt how; }

        const float LowClew = 2.5f;     // m
        const float MaxTurn = 75f;      // degrees: farther it would be along the ship, deep in the shrouds

        // Two, as the lowest is often furled in battle and the one above it comes down with a mast broken half way up
        const float LastSailsTill = 0.95f;      // of her mast's damage
        bool[] lastSails;

        YardState[] yardState;
        readonly List<MastLuck> mastLuck = new List<MastLuck>();
        // Square sails sheeted to a yard below: which, and where its yardarms hold the clews (that yard's space)
        Transform[] below;
        Vector3[] holdLeft, holdRight, shiftLeft, shiftRight;
        float[] tornLeft, tornRight;            // per sail, a clew torn off by its yard or the one below parting from it, 0..1

        void FindYards()
        {
            yardState = new YardState[yards.Length];
            for (int k = 0; k < yards.Length; k++)
            {
                var st = yardState[k] = new YardState { luck = new Vector2((float)Luck.NextDouble(), (float)Luck.NextDouble()) };
                if (yards[k] == null) continue;
                for (int i = 0; i < sails.Length; i++) if (sails[i].kind == SailKind.Square && sails[i].frame == yards[k]) st.sail = i;
                float z = transform.InverseTransformPoint(yards[k].position).z;
                st.group = mastLuck.FindIndex(m => Mathf.Abs(m.z - z) < 2.5f);
                if (st.group < 0) { st.group = mastLuck.Count; mastLuck.Add(new MastLuck { z = z }); }
            }
            int n = sails.Length;
            lastSails = new bool[n];
            float HeightOf(int k) => transform.InverseTransformPoint(yards[k].position).y;
            for (int k = 0; k < yards.Length; k++)
            {
                if (yards[k] == null || yardState[k].sail < 0) continue;
                int lower = 0;
                for (int j = 0; j < yards.Length; j++)
                    if (j != k && yards[j] != null && yardState[j].sail >= 0 && yardState[j].group == yardState[k].group && HeightOf(j) < HeightOf(k)) lower++;
                lastSails[yardState[k].sail] = lower < 2;
            }
            below = new Transform[n];
            holdLeft = new Vector3[n]; holdRight = new Vector3[n]; shiftLeft = new Vector3[n]; shiftRight = new Vector3[n];
            tornLeft = new float[n]; tornRight = new float[n];
            for (int i = 0; i < n; i++)
            {
                var s = sails[i];
                if (s.kind != SailKind.Square || s.frame == null || s.footBelly > 0.5f) continue;
                Vector3 foot = s.frame.TransformPoint(s.p1);
                float best = 4f;
                foreach (var y in yards)
                {
                    if (y == null || y == s.frame) continue;
                    float d = Vector3.Distance(y.position, foot);
                    if (d < best) { best = d; below[i] = y; }
                }
                if (below[i] == null) continue;
                // (as built: both yards square)
                holdLeft[i] = below[i].InverseTransformPoint(s.frame.TransformPoint(s.p1 - new Vector3(s.w1, 0f, 0f)));
                holdRight[i] = below[i].InverseTransformPoint(s.frame.TransformPoint(s.p1 + new Vector3(s.w1, 0f, 0f)));
            }
        }

        /// <summary>What is wrong with yard k now.</summary>
        YardHurt HurtOfYard(int k)
        {
            var st = yardState[k];
            if (SailingGame.Core.Looks.Off) return YardHurt.None;
            if (st.forced >= 0) return (YardHurt)st.forced;
            if (st.sail < 0 || wear == null) return YardHurt.None;
            float w = wear[st.sail];
            var m = mastLuck[st.group];
            if (w < 0.05f) { m.at = -1f; m.yard = -1; return YardHurt.None; }
            // At a damage drawn anew each time she is hurt after a repair
            if (m.at < 0f) m.at = 0.3f + 0.3f * (float)Luck.NextDouble();
            if (w < m.at) { m.yard = -1; return YardHurt.None; }
            if (m.yard < 0) DrawYard(m, st.group);
            return k == m.yard ? m.how : YardHurt.None;
        }

        public YardHurt YardHurtOf(int sail)
        {
            for (int k = 0; yardState != null && k < yardState.Length; k++) if (yardState[k].sail == sail) return HurtOfYard(k);
            return YardHurt.None;
        }

        /// <summary>Debug: the yard of sail i is so, whatever its mast's damage (null = by the damage again).</summary>
        public void ForceYard(int sail, YardHurt? what)
        {
            if (yardState == null) return;
            foreach (var st in yardState) if (st.sail == sail && sail >= 0) st.forced = what.HasValue ? (int)what.Value : -1;
        }

        /// <summary>The yards braced round, each with what is wrong with it.</summary>
        void TurnYards(float dt)
        {
            for (int k = 0; k < yards.Length; k++)
            {
                var y = yards[k];
                if (y == null || frozenYards.Contains(y)) continue;
                var st = yardState[k];
                var h = HurtOfYard(k);
                // (a lower yard hangs less: the deck is close under its sail; 2026-12-11, the user: all ×3)
                bool course = st.sail >= 0 && sails[st.sail].footBelly > 0.5f;
                float tilt = course ? Mathf.Lerp(9f, 21f, st.luck.x) : Mathf.Lerp(18f, 48f, st.luck.x);
                float turn = Mathf.Lerp(30f, 75f, st.luck.y);
                float toTilt = h == YardHurt.TiltLeft ? tilt : h == YardHurt.TiltRight ? -tilt : 0f;
                float toTurn = h == YardHurt.TurnLeft ? -turn : h == YardHurt.TurnRight ? turn : 0f;
                if (Mathf.Abs(brace + toTurn) > MaxTurn) toTurn = -toTurn;      // the other way, where there is room
                st.tilt = Mathf.MoveTowards(st.tilt, toTilt, dt * 30f);
                st.turn = Mathf.MoveTowards(st.turn, toTurn, dt * 30f);
                y.localRotation = st.tilt == 0f && st.turn == 0f ? Quaternion.AngleAxis(brace, Vector3.up)
                                : Quaternion.AngleAxis(Mathf.Clamp(brace + st.turn, -MaxTurn, MaxTurn), Vector3.up) * Quaternion.AngleAxis(st.tilt, Vector3.forward);
            }
        }

        bool OutOfPlace(Transform yard)
        {
            for (int k = 0; k < yards.Length; k++)
                if (yards[k] == yard) return yardState[k].tilt != 0f || yardState[k].turn != 0f;
            return false;
        }

        /// <summary>How far the yard below holds the clews of sail i from where they would be (its own yard's space).</summary>
        void ShiftClews(int i, ref SailFrame f)
        {
            shiftLeft[i] = shiftRight[i] = Vector3.zero;
            tornLeft[i] = tornRight[i] = 0f;
            if (SailingGame.Core.Looks.Off) return;
            var s = sails[i];
            float height = Mathf.Max(s.p0.y - s.p1.y, 0.1f);
            if (below[i] == null && s.frame != null)
            {
                // A course: the clew of the end that hangs is held up, no lower than LowClew under its place
                float drop = s.w1 * Vector3.Dot(s.frame.right, transform.up);       // (right end up, left down: > 0)
                Vector3 up = s.frame.InverseTransformDirection(transform.up) * Mathf.Max(Mathf.Abs(drop) - LowClew, 0f);
                // The end that goes up takes its clew off the rope
                if (drop > 0f) Tear(i, 1f, 1f + 0.5f * drop / height);
                else Tear(i, 1f - 0.5f * drop / height, 1f);
                f.freeA = Mathf.Max(f.freeA, tornLeft[i]);
                f.freeB = Mathf.Max(f.freeB, tornRight[i]);
                if (drop > 0f) f.shiftA = up * (1f - f.freeA);
                else f.shiftB = up * (1f - f.freeB);
                return;
            }
            if (below[i] == null || frozenYards.Contains(below[i]) || !OutOfPlace(below[i]) && !OutOfPlace(s.frame)) return;
            Vector3 left = s.frame.InverseTransformPoint(below[i].TransformPoint(holdLeft[i])) - (s.p1 - new Vector3(s.w1, 0f, 0f));
            Vector3 right = s.frame.InverseTransformPoint(below[i].TransformPoint(holdRight[i])) - (s.p1 + new Vector3(s.w1, 0f, 0f));
            shiftLeft[i] = left;
            shiftRight[i] = right;
            // Cloth does not stretch: pulled too far, a clew tears off the yard; come nearer, it bags
            Vector3 edgeL = s.p1 - s.p0 + new Vector3(s.w0 - s.w1, 0f, 0f), edgeR = s.p1 - s.p0 + new Vector3(s.w1 - s.w0, 0f, 0f);
            float lengthL = (edgeL + left).magnitude / edgeL.magnitude, lengthR = (edgeR + right).magnitude / edgeR.magnitude;
            Tear(i, lengthL, lengthR);
            f.freeA = Mathf.Max(f.freeA, tornLeft[i]);
            f.freeB = Mathf.Max(f.freeB, tornRight[i]);
            f.bagA = 0.45f * Mathf.Max(1f - lengthL, 0f) * height;
            f.bagB = 0.45f * Mathf.Max(1f - lengthR, 0f) * height;
            f.shiftA = left * (1f - f.freeA);
            f.shiftB = right * (1f - f.freeB);
        }

        /// <summary>
        /// Which clews tear off, the side edges of the sail pulled to these lengths (1 = its own). Where the yards come
        /// together the clew holds and the cloth bags; where they part it tears: one side only (the one pulled more), unless
        /// both are pulled very far.
        /// </summary>
        void Tear(int i, float left, float right)
        {
            if (i % 2 == 0) left += 0.02f; else right += 0.02f;     // (alike: one of them)
            float Torn(float length) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1.08f, 1.2f, length));
            float Both(float length) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1.6f, 1.75f, length));
            tornLeft[i] = left >= right ? Torn(left) : Both(left);
            tornRight[i] = right > left ? Torn(right) : Both(right);
        }

        /// <summary>Where the yard below has moved to, for the sheet of sail i led to it (its own yard's space).</summary>
        public Vector3 ClewShift(int i, int side) => shiftLeft == null ? Vector3.zero : side < 0 ? shiftLeft[i] : shiftRight[i];
    }
}
