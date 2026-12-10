using System.Collections.Generic;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.Combat
{
    /// <summary>
    /// Where exactly on a ship a ball struck, in the ship's own terms, for the battle record, the battle log and the
    /// AI's knowledge:
    /// - hull: the height (below the waterline / between the waterline and the lowest gun deck / which gun deck, counted
    ///   from the guns' own heights / the upper works above them), bow / waist / stern (the first and last quarter of her
    ///   length), port / starboard, the stern post where the rudder hangs, going in or coming out;
    /// - masts and yards: which mast (fore, main, mizzen, bow first); sails: which mast and which tier;
    /// - over the deck (grape sweeping it);
    /// - raked: the ball came along her length (within 35° of her bow or stern), not across.
    /// Module: the ship part the hit is in once ships have modules (rudder, magazine, pumps…); empty until then —
    /// everything that records hits already carries it.
    /// </summary>
    public struct HitLocation
    {
        public enum Level { None, BelowWater, Boot, GunDeck, UpperWorks, Rig, OverDeck }
        public enum Section { Bow, Waist, Stern }

        public HitPart part;
        public Level level;
        /// <summary>Gun deck, 1 = the lowest (with level GunDeck).</summary>
        public int gunDeck;
        public Section section;
        public bool port, exit, raked, rudder;
        /// <summary>Masts, yards, sails: which mast (0 = the foremost; -1 unknown). Sails: tier 1 upper .. 3 lower.</summary>
        public int mast, tier;
        /// <summary>The ship module hit (empty: ships have no modules yet).</summary>
        public string module;
        /// <summary>The point in the ship's space, m.</summary>
        public Vector3 local;

        // ------------------------------------------------------------------ text

        public static string MastName(int mast, int count)
        {
            if (mast < 0) return "mast";
            if (count == 3) return mast == 0 ? "fore" : mast == 1 ? "main" : "mizzen";
            if (count == 4) return mast == 0 ? "fore" : mast == 1 ? "main" : mast == 2 ? "mizzen" : "jigger";
            if (count == 2) return mast == 0 ? "fore" : "main";
            return $"mast {mast + 1}";
        }

        public static string DeckName(int deck, int decks)
        {
            if (decks <= 1) return "gun deck";
            if (deck == 1) return "lower gun deck";
            if (deck == decks) return "upper gun deck";
            return decks == 3 ? "middle gun deck" : $"gun deck {deck}";
        }

        /// <summary>A short key for counting ("below water · bow", "middle gun deck · waist", "main sail tier 3"…).</summary>
        public string Key(int decks, int masts)
        {
            string s;
            switch (part)
            {
                case HitPart.Hull:
                    s = level == Level.BelowWater ? "below water" : level == Level.Boot ? "waterline" :
                        level == Level.GunDeck ? DeckName(gunDeck, decks) : "upper works";
                    s += " · " + (rudder ? "stern post (rudder)" : section.ToString().ToLowerInvariant());
                    break;
                case HitPart.Mast: s = MastName(mast, masts) + " mast"; break;
                case HitPart.Yard: s = MastName(mast, masts) + " yard"; break;
                case HitPart.Sail: s = MastName(mast, masts) + $" sail {(tier == 3 ? "lower" : tier == 2 ? "middle" : "upper")}"; break;
                case HitPart.Deck: s = "over the deck · " + section.ToString().ToLowerInvariant(); break;
                default: s = part.ToString(); break;
            }
            if (!string.IsNullOrEmpty(module)) s += " [" + module + "]";
            return s;
        }

        // ------------------------------------------------------------------ classifying

        static readonly Dictionary<ShipCannons, float[]> deckCache = new Dictionary<ShipCannons, float[]>();

        /// <summary>Heights of her gun decks in ship space, lowest first (the guns' heights, grouped within 1 m).</summary>
        public static float[] GunDecks(ShipCannons c)
        {
            if (c == null) return System.Array.Empty<float>();
            if (deckCache.TryGetValue(c, out var d)) return d;
            var ys = new List<float>();
            foreach (var g in c.cannons)
                if (g != null && g.pivot != null) ys.Add(c.transform.InverseTransformPoint(g.pivot.position).y);
            ys.Sort();
            var decks = new List<float>();
            var group = new List<float>();
            foreach (float y in ys)
            {
                if (group.Count > 0 && y - group[group.Count - 1] > 1f)
                {
                    decks.Add(Mean(group));
                    group.Clear();
                }
                group.Add(y);
            }
            if (group.Count > 0) decks.Add(Mean(group));
            d = decks.ToArray();
            deckCache[c] = d;
            return d;
        }

        static float Mean(List<float> v) { float s = 0f; foreach (float x in v) s += x; return s / Mathf.Max(v.Count, 1); }

        /// <summary>Where a hit struck the ship (ship = the one hit).</summary>
        public static HitLocation Of(in CannonballSystem.ShipHit h, Transform ship, ShipHull hull, ShipCannons cannons, ShipHitZones zones)
        {
            var loc = new HitLocation { part = h.part, exit = h.exit, mast = -1, module = "" };
            Vector3 p = ship.InverseTransformPoint(h.point);
            loc.local = p;
            float bowSign = hull != null && hull.bowSign < 0f ? -1f : 1f;
            loc.port = (p.x - (hull != null ? hull.centerX : 0f)) * bowSign < 0f;
            float zMin = hull != null ? hull.zMin : -20f, zMax = hull != null ? hull.zMax : 20f, len = Mathf.Max(zMax - zMin, 1f);
            float u = (p.z - zMin) / len;   // 0 stern .. 1 bow
            if (bowSign < 0f) u = 1f - u;
            loc.section = u > 0.75f ? Section.Bow : u < 0.25f ? Section.Stern : Section.Waist;

            Vector3 v = ship.InverseTransformDirection(h.velocity);
            v.y = 0f;
            loc.raked = v.sqrMagnitude > 1e-4f && Mathf.Abs(v.normalized.z) > Mathf.Cos(35f * Mathf.Deg2Rad);

            switch (h.part)
            {
                case HitPart.Hull:
                {
                    float water = hull != null ? hull.waterlineY : -1f, deck = hull != null ? hull.deckY : 0.2f;
                    var decks = GunDecks(cannons);
                    if (p.y < water) loc.level = Level.BelowWater;
                    else if (decks.Length > 0 && p.y < decks[0] - 1f) loc.level = Level.Boot;
                    else if (decks.Length > 0 && p.y <= decks[decks.Length - 1] + 1.2f)
                    {
                        loc.level = Level.GunDeck;
                        int best = 0;
                        for (int i = 1; i < decks.Length; i++)
                            if (Mathf.Abs(p.y - decks[i]) < Mathf.Abs(p.y - decks[best])) best = i;
                        loc.gunDeck = best + 1;
                    }
                    else if (decks.Length == 0 && p.y < deck) loc.level = Level.Boot;
                    else loc.level = Level.UpperWorks;
                    // The stern post: the last 3 m of her, below the upper works, near the middle line
                    float halfBeam = hull != null ? Mathf.Max(hull.HalfWidthAt(p.z), 0.5f) : 3f;
                    loc.rudder = p.z < zMin + 3f && p.y < deck && Mathf.Abs(p.x) < halfBeam * 0.6f;
                    break;
                }
                case HitPart.Mast:
                    loc.level = Level.Rig;
                    loc.mast = h.index;
                    break;
                case HitPart.Yard:
                    loc.level = Level.Rig;
                    loc.mast = zones != null ? zones.YardMast(h.index) : -1;
                    break;
                case HitPart.Sail:
                {
                    loc.level = Level.Rig;
                    var sails = zones != null ? zones.Sails : null;
                    if (sails != null && h.index >= 0 && h.index < sails.sails.Length) loc.tier = sails.SailTier(h.index);
                    loc.mast = zones != null ? zones.NearestMast(p.z) : -1;
                    break;
                }
                case HitPart.Deck:
                    loc.level = Level.OverDeck;
                    break;
            }
            return loc;
        }

        /// <summary>Where a hit struck a ship (from the ShipDamage that took it).</summary>
        public static HitLocation Of(in CannonballSystem.ShipHit h, ShipDamage ship)
        {
            var hz = h.ship != null ? h.ship : ship.GetComponent<ShipHitZones>();
            return Of(h, ship.transform, ship.GetComponent<ShipHull>(), ship.GetComponent<ShipCannons>(), hz);
        }

        public static int MastCount(ShipDamage ship)
        {
            var z = ship != null ? ship.GetComponent<ShipHitZones>() : null;
            return z != null ? z.Masts.Count : 3;
        }
    }
}
