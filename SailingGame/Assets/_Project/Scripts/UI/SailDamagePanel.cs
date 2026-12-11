using SailingGame.AI;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// TEMPORARY debug (issue #41), beside the F11 window: a ship, a sail of hers and what it has lost — to look at every
    /// damage of every sail; the masts and their parts shot away and sent back up. Looks only, but a mast by hand or holes
    /// are real to the battle, so it is marked (BattleRecorder.WeatherEdited).
    /// </summary>
    public static class SailDamagePanel
    {
        const float Lh = 20f, Gap = 3f;
        static ShipSails ship;
        static int sail = -1;       // -1 = every sail
        static ShipSails[] ships = System.Array.Empty<ShipSails>();
        static float foundAt = -10f;
        static GUIStyle small, label;
        static readonly Color Gold = new Color(1f, 0.85f, 0.45f), Hurt = new Color(1f, 0.6f, 0.5f);
        static readonly (string name, ShipSails.SailHurt? hurt)[] Choices =
        {
            ("By damage", null), ("Whole", ShipSails.SailHurt.None), ("Left clew", ShipSails.SailHurt.LeftClew),
            ("Right clew", ShipSails.SailHurt.RightClew), ("Both clews", ShipSails.SailHurt.BothClews), ("Rags", ShipSails.SailHurt.Rags),
            ("Left head", ShipSails.SailHurt.LeftHead), ("Right head", ShipSails.SailHurt.RightHead),
            ("Tack (jib)", ShipSails.SailHurt.Tack), ("Halyard (jib)", ShipSails.SailHurt.Halyard),
        };
        static readonly (string name, ShipSails.YardHurt? hurt)[] YardChoices =
        {
            ("Yard by damage", null), ("Yard whole", ShipSails.YardHurt.None), ("Yard tilts left", ShipSails.YardHurt.TiltLeft),
            ("Yard tilts right", ShipSails.YardHurt.TiltRight), ("Yard turned left", ShipSails.YardHurt.TurnLeft), ("Yard turned right", ShipSails.YardHurt.TurnRight),
        };

        /// <summary>Lays the panel out from (x, y); returns the bottom.</summary>
        public static float Draw(float x, float y, float width)
        {
            small ??= new GUIStyle(GUI.skin.button) { fontSize = 11, padding = new RectOffset(3, 3, 1, 1), clipping = TextClipping.Clip };
            label ??= new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold, padding = new RectOffset(0, 0, 0, 0) };
            if (Event.current.type == EventType.Layout && Time.unscaledTime - foundAt > 1f)
            {
                foundAt = Time.unscaledTime;
                ships = Object.FindObjectsByType<ShipSails>(FindObjectsSortMode.None);
                if (ship == null || System.Array.IndexOf(ships, ship) < 0)
                {
                    sail = -1;
                    var own = Object.FindAnyObjectByType<PlayerShipInput>();
                    ship = own != null ? own.GetComponent<ShipSails>() : null;
                    if (ship == null && ships.Length > 0) ship = ships[0];
                }
            }
            Head(x, ref y, width, "SAIL DAMAGE (debug)");
            if (ship == null) { GUI.Label(new Rect(x, y, width, Lh), "No ships"); return y + Lh; }

            int n = 0;
            float x0 = x;
            bool Button(string text, int columns, Color c)
            {
                float w = (width - (columns - 1) * Gap) / columns;
                GUI.color = c;
                bool hit = GUI.Button(new Rect(x0 + n % columns * (w + Gap), y + n / columns * (Lh + Gap), w, Lh), text, small);
                GUI.color = Color.white;
                n++;
                return hit;
            }
            void EndRows(int columns) { y += (n + columns - 1) / columns * (Lh + Gap) + Gap; n = 0; }

            foreach (var s in ships)
                if (s != null && Button(s.name, 3, s == ship ? Gold : Color.white)) { ship = s; sail = -1; }
            EndRows(3);
            if (Button("Performance test of the sails (~3 min)", 1, Color.white)) { WeatherOverlay.Close(); SailingGame.Core.SailPerfTest.Begin(); }
            EndRows(1);

            Head(x, ref y, width, "1. Sail");
            if (sail >= ship.sails.Length) sail = -1;
            if (Button("ALL", 4, sail < 0 ? Gold : Color.white)) sail = -1;
            for (int i = 0; i < ship.sails.Length; i++)
                if (Button(ship.sails[i].name, 4, i == sail ? Gold : ship.Hurt(i) != ShipSails.SailHurt.None ? Hurt : Color.white)) sail = i;
            EndRows(4);

            Head(x, ref y, width, "2. Damage" + (sail >= 0 ? ": " + ship.sails[sail].name : ": all sails"));
            foreach (var (name, hurt) in Choices)
            {
                bool on = sail >= 0 && ship.ForcedHurt(sail) == hurt;
                if (!Button(name, 4, on ? Gold : Color.white)) continue;
                for (int i = 0; i < ship.sails.Length; i++) if (sail < 0 || sail == i) ship.ForceHurt(i, hurt);
            }
            for (int kind = 0; kind < 2; kind++)
                if (Button(kind == 0 ? "+3 shot holes" : "+1 chain rip", 4, Color.white))
                {
                    for (int i = 0; i < ship.sails.Length; i++)
                        if (sail < 0 || sail == i)
                            for (int k = 0; k < (kind == 0 ? 3 : 1); k++) Hole(i, kind == 1);
                    BattleRecorder.Instance?.WeatherEdited();
                }
            if (Button("Mend all sails", 4, Color.white)) ship.ClearDamage();
            if (Button("Hear: sail torn", 4, Color.white)) SailingGame.Audio.GameAudio.Instance?.Play2D("crew_sail_torn");
            EndRows(4);

            Head(x, ref y, width, "3. The yard it hangs from");
            foreach (var (name, hurt) in YardChoices)
                if (Button(name, 4, sail >= 0 && hurt != null && hurt != ShipSails.YardHurt.None && ship.YardHurtOf(sail) == hurt ? Gold : Color.white))
                    for (int i = 0; i < ship.sails.Length; i++) if (sail < 0 || sail == i) ship.ForceYard(i, hurt);
            EndRows(4);

            var masts = ship.GetComponent<ShipMasts>();
            if (masts == null) return y;
            Head(x, ref y, width, "Masts");
            for (int i = 0; i < masts.Count; i++)
            {
                string m = masts.masts[i].name;
                Vector3 shot = Quaternion.AngleAxis(Random.Range(0f, 360f), Vector3.up) * Vector3.forward * 30f;   // from any side
                bool acted = false;
                if (Button(m + " topgallant", 4, masts.IsPartDown(i, ShipMasts.PartTopgallant) ? Hurt : Color.white)) { masts.BreakPart(i, ShipMasts.PartTopgallant, shot); acted = true; }
                if (Button(m + " topmast", 4, masts.IsPartDown(i, ShipMasts.PartTopmast) ? Hurt : Color.white)) { masts.BreakPart(i, ShipMasts.PartTopmast, shot); acted = true; }
                if (Button(m + " falls", 4, masts.IsDown(i) ? Hurt : Color.white)) { masts.Fall(i, shot); acted = true; }
                if (Button(m + " back up", 4, Color.white))
                {
                    if (masts.IsDown(i)) masts.Raise(i, 3f);
                    else if (masts.IsPartDown(i, ShipMasts.PartTopmast)) masts.RaisePart(i, ShipMasts.PartTopmast);
                    else masts.RaisePart(i, ShipMasts.PartTopgallant);
                    acted = true;
                }
                if (acted) BattleRecorder.Instance?.WeatherEdited();
            }
            EndRows(4);
            return y;
        }

        /// <summary>A shot hole anywhere in sail i.</summary>
        static void Hole(int i, bool chain)
        {
            var s = ship.sails[i];
            Vector2 at;
            float R() => Random.Range(0.1f, 0.9f);
            switch (s.kind)
            {
                case ShipSails.SailKind.Square:
                    float a = R();
                    at = new Vector2((R() * 2f - 1f) * Mathf.Lerp(s.w0, s.w1, a), a * (s.p0.y - s.p1.y));
                    break;
                case ShipSails.SailKind.Staysail: at = new Vector2(R() * Vector3.Distance(s.p0, s.p1), R() * Vector3.Distance(s.p0, s.p2)); break;
                default: at = new Vector2(R() * Vector3.Distance(s.p1, s.p2), R() * Vector3.Distance(s.p0, s.p1)); break;
            }
            ship.AddHole(i, at, chain ? 0.6f : 0.35f, chain ? 3.5f : 1f);
        }

        static void Head(float x, ref float y, float width, string text)
        {
            GUI.color = Gold;
            GUI.Label(new Rect(x, y, width, Lh), text, label);
            GUI.color = Color.white;
            y += Lh + 1f;
        }
    }
}
