using System;
using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Where the ropes of every ship lead (MECHANICS.md -> M7.4): found on her model in the editor (Editor/SailRopeLeadsBuilder),
    /// so that a rope's end lies on the rail or on a mast; read here at run time. Ship space.
    /// </summary>
    public static class SailRopeLeads
    {
        public const string ResourceName = "SailRopeLeads";

        public enum Kind { Course, Lee, Deck, Yard }

        /// <summary>A rope from a sail's free corner (<see cref="ShipSailRopes"/>).</summary>
        [Serializable]
        public class Corner
        {
            public int sail, side;
            public Kind kind;
            public float radius;
            [Tooltip("Course: the sheet's lead (aft). Lee: on the side of local x +. Yard: on the yard below, in the frame of the sail's own yard")]
            public Vector3 end;
            [Tooltip("Course: the tack's lead (forward). Lee: the same as end on the other side")]
            public Vector3 other;
        }

        /// <summary>A brace that leads elsewhere than in the model (<see cref="ShipYardRopes"/>): the rope object, which rope of it.</summary>
        [Serializable] public class Brace { public string rope; public int index; public Vector3 to; }

        /// <summary>The mast behind a square sail: how far before the yard's pivot its fore side is (negative = behind), at the sail's head and foot, m.</summary>
        [Serializable] public class Mast { public int sail; public float head, foot; }

        /// <summary>The place of a man who works the ropes of a mast's sails (<see cref="ShipSailCrews"/>): the deck under him, where
        /// the rope is made fast before him, and where it goes up from there: a fairlead over his head, then a block at the mast.</summary>
        [Serializable]
        public class Hand
        {
            [Tooltip("Index in ShipMasts.masts")] public int mast;
            [Tooltip("Of the ship, local x")] public int side;
            [Tooltip("The second man of a side: pays out what the first one hauls against")] public bool eases;
            public Vector3 at, pin, fairlead, block;
        }

        [Serializable] public class ShipLeads
        {
            public string key, shipClass, input;
            public Corner[] corners;
            public Brace[] braces;
            public Mast[] masts;
            public Hand[] hands;
        }

        [Serializable] public class File { public List<ShipLeads> ships = new List<ShipLeads>(); }

        static File file;
        static readonly HashSet<string> warned = new HashSet<string>();

        /// <summary>The same for every ship of one model (the objects are named Ally, Enemy1 … in the scenes).</summary>
        public static string KeyOf(ShipHull hull, ShipSails sails) =>
            FormattableString.Invariant($"{sails.sails.Length} sails, hull {hull.zMin:F1}..{hull.zMax:F1}");

        /// <summary>This ship's leads; null = not found yet for her model (menu SailingGame → Find Sail Rope Leads).</summary>
        public static ShipLeads Of(ShipHull hull, ShipSails sails)
        {
            if (hull == null || sails == null) return null;
            if (file == null)
            {
                var text = Resources.Load<TextAsset>(ResourceName);
                file = text != null ? JsonUtility.FromJson<File>(text.text) : new File();
            }
            var entry = file.ships.Find(s => !string.IsNullOrEmpty(s.shipClass) && s.shipClass == hull.shipClass);
            if (entry == null && string.IsNullOrEmpty(hull.ropeLeadsInput))
            {
                string legacyKey = KeyOf(hull, sails);
                return file.ships.Find(s => string.IsNullOrEmpty(s.shipClass) && s.key == legacyKey);
            }
            if (entry != null && !string.IsNullOrEmpty(hull.ropeLeadsInput) && entry.input == hull.ropeLeadsInput)
                return entry;
            if (warned.Add(hull.shipClass))
                Debug.LogWarning($"[RopeLeads] {hull.shipClass}: cached points are missing or stale. Run CreateBatch.");
            return null;
        }
    }
}
