using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.Ship
{
    // TEMPORARY, for Core/SailPerfTest: masts down at once and at rest, without the noise and the splinters
    public partial class ShipMasts
    {
        static bool quiet;

        /// <summary>What is down now: (mast, part; part -1 = all of it).</summary>
        public List<(int mast, int part)> TestDown()
        {
            var list = new List<(int, int)>();
            for (int i = 0; i < masts.Length; i++)
            {
                if (IsDown(i)) { list.Add((i, -1)); continue; }
                for (int k = 0; k < 2; k++) if (IsPartDown(i, k)) list.Add((i, k));
            }
            return list;
        }

        /// <summary>Mast i (part -1) or a part of it lies where it would fall from a shot along <paramref name="angle"/> degrees.</summary>
        public void TestFell(int i, int part, float angle)
        {
            Vector3 shot = transform.rotation * (Quaternion.AngleAxis(angle, Vector3.up) * Vector3.forward) * 30f;
            quiet = true;
            try
            {
                if (part < 0)
                {
                    Fall(i, shot);
                    var st = state[i];
                    if (!st.down) return;
                    for (float a = 0f; a < st.rest; a += 1f)
                        if (HitsShip(masts[i], st, a)) { st.rest = a; break; }
                    st.angle = st.rest;
                    st.landed = st.reported = true;
                    st.landedAt = Time.time - 100f;
                    st.bounce = 0f;
                    return;
                }
                BreakPart(i, part, shot);
                if (!HasPart(i, part) || !parts[i, part].down) return;
                var p = parts[i, part];
                p.angle = p.rest;
                p.landed = true;
                p.pivot.localRotation = Quaternion.AngleAxis(p.angle, p.axis) * p.homeRot;
            }
            finally { quiet = false; }
        }
    }
}
