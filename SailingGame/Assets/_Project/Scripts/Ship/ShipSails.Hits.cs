using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Where the sails are hurt (MECHANICS.md -> M2.11): how many sails of a mast are torn at some damage of it comes from
    /// each sail's own luck, as before; WHICH of them, and which corner, from where the shots have gone in of late — the
    /// quarter of the sail — the heavier the shot the likelier. Not hit in the sails: at random. Looks only.
    /// </summary>
    public partial class ShipSails
    {
        // One score a corner. Square: 0 left head, 1 right head, 2 left clew, 3 right clew; staysail: 0 tack, 1 halyard, 3 clew
        Vector4[] struck;
        int[] hurtLevel;            // 0 whole, 1 a corner, 2 both clews, 3 rags
        SailHurt[] hurtCorner;
        float[] sharedWear;         // the wear the levels were last dealt out at
        int[] mastOf;               // the mast each sail belongs to (ShipDamage); null = every sail for itself
        bool hurtDirty;
        const float StruckFades = 0.6f;     // what is left of the older hits' scores after each new one

        public void SetMasts(int[] mastOfSail) => mastOf = mastOfSail;

        void StartHits()
        {
            int n = sails.Length;
            struck = new Vector4[n];
            hurtLevel = new int[n];
            hurtCorner = new SailHurt[n];
            sharedWear = new float[n];
        }

        /// <summary>A shot went through sail i here (as AddHole); weight: how hard this shot is on sails (round 1, chain 11).</summary>
        public void Strike(int i, Vector2 uv, float weight)
        {
            if (struck == null || i < 0 || i >= struck.Length || SailingGame.Core.Looks.Off) return;
            var s = sails[i];
            int corner = 3;
            if (s.kind == SailKind.Square)
                corner = (uv.y < 0.5f * (s.p0.y - s.p1.y) ? 0 : 2) + (uv.x < 0f ? 0 : 1);
            else if (s.kind == SailKind.Staysail && uv.y < 0.5f * Vector3.Distance(s.p0, s.p2))
                corner = uv.x < 0.5f * Vector3.Distance(s.p0, s.p1) ? 0 : 1;
            for (int k = 0; k < struck.Length; k++) struck[k] *= StruckFades;
            struck[i][corner] += weight;
        }

        /// <summary>
        /// A shot struck yard <paramref name="yard"/> at <paramref name="point"/> (world): it counts as a hit in the upper half
        /// of the sail bent to it, on that side (#93: a hit in a furled sail is a hit in its yard). Looks only.
        /// </summary>
        public void StrikeYard(Transform yard, Vector3 point, float weight)
        {
            if (struck == null || yard == null || yardState == null || SailingGame.Core.Looks.Off) return;
            for (int k = 0; k < yards.Length; k++)
            {
                if (yards[k] != yard || yardState[k].sail < 0) continue;
                int i = yardState[k].sail;
                for (int j = 0; j < struck.Length; j++) struck[j] *= StruckFades;
                struck[i][yard.InverseTransformPoint(point).x < 0f ? 0 : 1] += weight;
                return;
            }
        }

        static float Sum(Vector4 v) => v.x + v.y + v.z + v.w;

        bool SameMast(int i, int j) => i == j || mastOf != null && i < mastOf.Length && j < mastOf.Length && mastOf[i] == mastOf[j];

        bool Last(int i) => wear[i] < LastSailsTill && lastSails != null && lastSails[i];

        void DealHurts()
        {
            if (!hurtDirty || wear == null || SailingGame.Core.Looks.Off) return;
            hurtDirty = false;
            for (int i = 0; i < sails.Length; i++)
            {
                bool first = true;
                for (int j = 0; j < i && first; j++) if (SameMast(i, j)) first = false;
                if (first) DealMast(i);
            }
            ApplyDue();
        }

        // Each sail's own thresholds (its luck): a corner, both clews (square, 60% of them), rags
        float CornerAt(int i) => 0.25f + 0.5f * hurtLuck[i].x;
        float BothAt(int i) => sails[i].kind == SailKind.Square && hurtLuck[i].y > 0.4f ? CornerAt(i) + 0.3f * hurtLuck[i].y : 2f;
        float RagsAt(int i) => hurtLuck[i].x < 0f ? 2f : 0.75f + 0.25f * hurtLuck[i].z;
        int OwnLevel(int i, float w) => w >= RagsAt(i) ? 3 : w >= BothAt(i) ? 2 : w >= CornerAt(i) ? 1 : 0;

        /// <summary>
        /// The sails of the mast sail <paramref name="of"/> is on: as many hurt, and how badly, as their lucks say at this
        /// damage. Furled ones (#93) tear nothing: what would tear their canvas skews their yard, rags keep them furled; the
        /// thresholds passed furled are spent (set again, they show the holes, not the tears).
        /// </summary>
        void DealMast(int of)
        {
            int any = 0, both = 0, torn = 0, hasAny = 0, hasBoth = 0, hasTorn = 0;
            bool mending = false;
            for (int i = 0; i < sails.Length; i++)
            {
                if (!SameMast(of, i) || IsFrozen(i)) continue;
                float w = wear[i];
                if (w < sharedWear[i] - 1e-4f) mending = true;
                sharedWear[i] = w;
                if (w < 0.05f)
                {
                    // Mended: next time it goes another way
                    hurtLuck[i].x = -1f;
                    due[i] = 0;
                    spent[i] = 0f;
                    struck[i] = Vector4.zero;
                    SkewFurled(i, false);
                    continue;
                }
                if (hurtLuck[i].x < 0f) hurtLuck[i] = new Vector4((float)Luck.NextDouble(), (float)Luck.NextDouble(), (float)Luck.NextDouble(), (float)Luck.NextDouble());
                if (w < CornerAt(i)) SkewFurled(i, false);
                if (ShownFurled(i))
                {
                    if (w > spent[i] && w >= CornerAt(i)) SkewFurled(i, true);
                    if (w >= RagsAt(i)) keepFurled[i] = true;
                    spent[i] = Mathf.Max(spent[i], w);
                    due[i] = Mathf.Min(due[i], OwnLevel(i, w));
                    continue;
                }
                spent[i] = Mathf.Min(spent[i], w);
                float at = CornerAt(i);
                if (w >= at && at > spent[i]) any++;
                if (w >= RagsAt(i) && RagsAt(i) > spent[i]) torn++;
                else if (w >= BothAt(i) && BothAt(i) > spent[i]) both++;
                if (due[i] > 0) hasAny++;
                if (due[i] == 2) hasBoth++;
                if (due[i] == 3) hasTorn++;
            }
            if (mending)
            {
                for (; hasTorn > torn && Pick(of, 3, 3, false, out int i); hasTorn--) SetLevel(i, 1);
                for (; hasBoth > both && Pick(of, 2, 2, false, out int i); hasBoth--) SetLevel(i, 1);
                for (; hasAny > any && Pick(of, 1, 1, false, out int i); hasAny--) SetLevel(i, 0);
            }
            for (; hasTorn < torn && Pick(of, 0, 2, true, out int i); hasTorn++)
            {
                if (due[i] == 0) hasAny++;
                if (due[i] == 2) hasBoth--;
                SetLevel(i, 3);
            }
            for (; hasAny < any && Pick(of, 0, 0, false, out int i); hasAny++) SetLevel(i, 1);
            for (; hasBoth < both && Pick(of, 1, 1, true, out int i, true); hasBoth++) SetLevel(i, 2);
        }

        /// <summary>One sail of the mast hurt this much already, the more the shots have struck it of late the likelier.</summary>
        bool Pick(int of, int from, int to, bool notLast, out int sail, bool square = false)
        {
            sail = -1;
            float total = 0f;
            for (int i = 0; i < sails.Length; i++)
            {
                if (!SameMast(of, i) || IsFrozen(i) || ShownFurled(i) || wear[i] < 0.05f || due[i] < from || due[i] > to) continue;
                if (notLast && Last(i) || square && sails[i].kind != SailKind.Square) continue;
                float weight = (0.15f + Sum(struck[i])) * (1 + due[i]);
                total += weight;
                if (Luck.NextDouble() * total <= weight) sail = i;
            }
            return sail >= 0;
        }

        /// <summary>What the damage asks of sail i (it is torn at once, mended in its turn: ShipSails.Shown).</summary>
        void SetLevel(int i, int level)
        {
            if (due[i] == 0 && hurtLevel[i] == 0 && level > 0) hurtCorner[i] = CornerStruck(i);
            due[i] = level;
        }

        void SetHurtLevel(int i, int level) => hurtLevel[i] = level;

        /// <summary>The corner of sail i that goes: the quarter struck; not struck, the sails one over the other on opposite sides mostly.</summary>
        SailHurt CornerStruck(int i)
        {
            var v = struck[i];
            if (sails[i].kind == SailKind.Square)
            {
                bool left = i % 2 == 0;
                // (the yard holds the head better than the sheets hold the clews)
                int k = Draw(0.55f * (v.x + (left ? 0.15f : 0.05f)), 0.55f * (v.y + (left ? 0.05f : 0.15f)), v.z + (left ? 0.15f : 0.05f), v.w + (left ? 0.05f : 0.15f));
                return k == 0 ? SailHurt.LeftHead : k == 1 ? SailHurt.RightHead : k == 2 ? SailHurt.LeftClew : SailHurt.RightClew;
            }
            if (sails[i].kind != SailKind.Staysail) return SailHurt.RightClew;
            int j = Draw(v.x + 0.06f, v.y + 0.06f, 0f, v.w + 0.08f);
            return j == 0 ? SailHurt.Tack : j == 1 ? SailHurt.Halyard : SailHurt.RightClew;
        }

        static int Draw(float a, float b, float c, float d)
        {
            float x = (float)Luck.NextDouble() * (a + b + c + d);
            return x < a ? 0 : x < a + b ? 1 : x < a + b + c ? 2 : 3;
        }

        /// <summary>The yard of this mast that goes, and how: over the sail struck in its upper half, on the side struck.</summary>
        void DrawYard(MastLuck m, int group)
        {
            m.yard = -1;
            float total = 0f;
            for (int k = 0; k < yards.Length; k++)
            {
                var st = yardState[k];
                if (st.group != group || yards[k] == null || st.sail < 0 || frozenYards.Contains(yards[k])) continue;
                float weight = 0.15f + struck[st.sail].x + struck[st.sail].y;
                total += weight;
                if (Luck.NextDouble() * total <= weight) m.yard = k;
            }
            if (m.yard < 0) return;
            var v = struck[yardState[m.yard].sail];
            bool left = Luck.NextDouble() * (v.x + v.y + 0.1f) < v.x + 0.05f, tilt = Luck.NextDouble() < 0.5;
            m.how = tilt ? left ? YardHurt.TiltLeft : YardHurt.TiltRight : left ? YardHurt.TurnLeft : YardHurt.TurnRight;
        }
    }
}
