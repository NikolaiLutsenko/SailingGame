using System.Collections.Generic;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.Combat
{
    /// <summary>
    /// F11 → "Бій" (#117): about how many hits of a shot at a distance a ship still takes — each part of her hull, her
    /// structure, each mast, the rudder, her men — by the battle's own numbers (ShipDamage.HullHit, RigHit, RudderHit, the
    /// shot's distance laws). Every ball is taken as square on (no glances) and through nothing on its way; the men by the
    /// mean of the throw. MECHANICS.md M17.18.
    /// </summary>
    public static class HitForecast
    {
        public struct Row
        {
            public string name;
            public float left, full;   // hits: from her state now, and of a whole ship; infinite = this shot never does it
            public float share;        // of the balls of a converged broadside that land there; 0 = not reckoned
            public string note;
            public bool facing;        // the side turned to the one she is shot at from
        }

        /// <summary>The rows for <paramref name="d"/>, shot at from <paramref name="from"/> (null: no side is marked, the men by her weaker one).</summary>
        public static void For(ShipDamage d, AmmoType ammo, float dist, Transform from, List<Row> rows)
        {
            rows.Clear();
            if (d == null || ammo == null || !d.TryGetComponent(out ShipHull hull)) return;
            d.TryGetComponent(out ShipHitZones zones);
            float force = ammo.DistanceForce(dist);

            bool port = from != null
                ? (d.transform.InverseTransformPoint(from.position).x - hull.centerX) * hull.bowSign < 0f
                : d.ArmourHP(ShipDamage.HullPart.Port) <= d.ArmourHP(ShipDamage.HullPart.Starboard);
            var side = port ? ShipDamage.HullPart.Port : ShipDamage.HullPart.Starboard;

            float mid = (hull.zMin + hull.zMax) * 0.5f, beam = 2f * hull.HalfWidthAt(mid);
            float rail = zones != null ? zones.RailTopAt(mid) : float.NaN;
            float high = Mathf.Max((float.IsNaN(rail) ? hull.deckY + 1f : rail) - hull.waterlineY, 1f);
            float along = hull.Length * (1f - 2f * ShipDamage.EndLength);

            float broad = Share(ammo, dist, along, high);
            Hull(d, ammo, dist, force, ShipDamage.HullPart.Port, "Лівий борт", broad, rows, true, from != null && port);
            Hull(d, ammo, dist, force, ShipDamage.HullPart.Starboard, "Правий борт", broad, rows, true, from != null && !port);
            Hull(d, ammo, dist, force, ShipDamage.HullPart.Bow, "Ніс", Share(ammo, dist, beam, high), rows, false);
            Hull(d, ammo, dist, force, ShipDamage.HullPart.Stern, "Корма", Share(ammo, dist, beam, high), rows, false);

            int masts = d.MastCount;
            for (int i = 0; i < masts; i++)
            {
                string name = masts == 3 ? (i == 0 ? "Передня щогла" : i == 1 ? "Середня щогла" : "Задня щогла") : $"Щогла {i + 1}";
                float hp = Mathf.Max(d.sectionHP, 1f), health = d.MastHealth(i), rig = ammo.DistanceRig(dist);
                float tall = zones != null && i < zones.Masts.Count ? Mathf.Max(zones.Masts[i].top - hull.deckY, 1f) : 25f;
                float spar = d.RigHit(HitPart.Mast, ammo, rig), sail = d.RigHit(HitPart.Sail, ammo, rig);
                string note = health <= 0f ? "збита" : null;
                rows.Add(new Row { name = name + ": у щоглу", left = Hits(hp * health, spar), full = Hits(hp, spar), note = note,
                                   share = Share(ammo, dist, 2f * (zones != null ? zones.mastRadius : 0.35f), tall) });
                rows.Add(new Row { name = name + ": у вітрило", left = Hits(hp * health, sail), full = Hits(hp, sail), note = note,
                                   share = Share(ammo, dist, 2f * beam, tall) });
            }

            float rudder = d.RudderHit(ammo, force);
            rows.Add(new Row { name = "Стерно", left = Hits(100f * d.RudderHealth, rudder), full = Hits(100f, rudder) });

            float men = MenPerHit(d, ammo, dist, side);
            rows.Add(new Row { name = "Екіпаж до здачі", left = Hits(Mathf.Max(0, d.Crew - d.MinCrew + 1), men), full = Hits(d.crewMax - d.MinCrew + 1, men),
                               share = Share(ammo, dist, along, high) });
        }

        static void Hull(ShipDamage d, AmmoType ammo, float dist, float force, ShipDamage.HullPart p, string name, float share, List<Row> rows, bool isSide, bool facing = false)
        {
            float hp = d.HullHit(ammo, force), speed = ammo.AirSpeedAt(dist), loss = ammo.hullPenetrationSpeed * d.PenetrationFactor(p);
            bool through = speed > loss;
            // Through an end she is raked: more HP by how far it runs along her decks (M3.10)
            if (through && !isSide) hp *= d.RakeHP(d.RakeRun(Mathf.Sqrt(speed * speed - loss * loss)));
            float armourHit = hp * ShipDamage.ArmourDamage, share2 = through ? Mathf.Clamp01(ShipDamage.ThroughShare) : 0f;
            float full = d.ArmourMax(p), left = d.ArmourHP(p);
            string note = through ? "пробиває" : "не пробиває";
            rows.Add(new Row { name = name + ": броня", left = Hits(left, armourHit), full = Hits(full, armourHit), share = share, note = note, facing = facing });
            // To her end through this part: the armour first (a share of each hit goes on into the structure), then all of it
            float gone = d.StructureMax * Mathf.Clamp01(d.brokenUpAt);
            rows.Add(new Row
            {
                name = name + ": до затоплення", share = share, note = note, facing = facing,
                left = ToTheEnd(left, Mathf.Max(d.StructureHP - gone, 0f), hp, armourHit, share2),
                full = ToTheEnd(full, d.StructureMax - gone, hp, armourHit, share2),
            });
        }

        static float ToTheEnd(float armour, float structure, float hp, float armourHit, float through)
        {
            if (structure <= 0f) return 0f;
            if (hp <= 1e-6f) return float.PositiveInfinity;
            float first = armour / armourHit, taken = first * hp * through;
            return taken >= structure ? Mathf.Ceil(structure / (hp * through)) : Mathf.Ceil(first + (structure - taken) / hp);
        }

        static float Hits(float hp, float perHit) =>
            hp <= 0f ? 0f : perHit <= 1e-6f ? float.PositiveInfinity : Mathf.Ceil(hp / perHit - 1e-4f);

        /// <summary>Men a hit kills on the mean: a ball through the side among the guns, a grape pellet over the deck.</summary>
        static float MenPerHit(ShipDamage d, AmmoType ammo, float dist, ShipDamage.HullPart side)
        {
            float scale = ammo.crewKillScale * ammo.DistanceCrew(dist) * ammo.Punch * Core.CombatTune.Get(Core.Knob.CrewKills);
            if (ammo.kind == AmmoKind.Grape)
                return Mean(ammo.crewKillsDeck) * scale * Mathf.Lerp(d.grapeIntact, d.grapeWrecked, d.PartDamage(side));
            bool stuck = ammo.kind == AmmoKind.Round && ammo.AirSpeedAt(dist) <= ammo.hullPenetrationSpeed * d.PenetrationFactor(side);
            return Mean(ammo.crewKillsHull) * scale * (stuck ? d.stuckCrew : 1f);
        }

        static float Mean(Vector2Int range) => 0.5f * (range.x + range.y);

        /// <summary>The share of a converged broadside's balls that land in a box this wide and high, aimed at its middle: the
        /// guns' scatter (M5.6) and the pellets' cone; not the waves, nor the aim's own mistakes.</summary>
        static float Share(AmmoType ammo, float dist, float wide, float high)
        {
            float gun = dist * Mathf.Tan(ammo.SpreadSigmaDeg(dist) * Mathf.Deg2Rad);
            float cone = ammo.pellets > 1 ? dist * Mathf.Tan(0.5f * ammo.PelletCone * Mathf.Deg2Rad) : 0f;
            float sigma = Mathf.Max(Mathf.Sqrt(gun * gun + cone * cone), 0.01f);
            return Within(wide, sigma) * Within(high, sigma);
        }

        /// <summary>A normal scatter within ± size / 2 (Abramowitz and Stegun 7.1.27).</summary>
        static float Within(float size, float sigma)
        {
            float x = size * 0.5f / (sigma * 1.41421356f);
            float q = 1f + x * (0.278393f + x * (0.230389f + x * (0.000972f + x * 0.078108f)));
            q *= q;
            return 1f - 1f / (q * q);
        }
    }
}
