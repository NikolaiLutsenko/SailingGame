using SailingGame.Wind;
using SailingGame.World;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// The main menu's ship sails by herself (MECHANICS.md M11.8): from one point of deep water on the menu's map to the
    /// next (0.7–1.8 km off, round its middle), not against the wind: the points are picked so she reaches or runs to
    /// them (80° or more off the wind), and she holds at least 80° off it; looking up to 420 m ahead along the bots' sea
    /// chart she turns off any heading that runs onto ground or off the map — only then, if nothing else is clear, as
    /// close as 50° to the wind. Sails by the wind: all of them up to 12 m/s, fewer above. Takes the place of the
    /// player's keys (<see cref="PlayerShipInput"/> is off meanwhile); removed when the menu closes.
    /// </summary>
    [RequireComponent(typeof(ShipHelmControl))]
    public class ShowcaseHelm : MonoBehaviour
    {
        const float Reach = 80f, NoGo = 50f, LookAhead = 420f, ProbeStep = 60f, Think = 0.25f;

        ShipHelmControl helm;
        ShipSails sails;
        float need;           // water under her this deep at least, m
        Vector3 waypoint;
        bool hasWaypoint;
        float pickAt, thinkAt, course;

        void OnEnable()
        {
            helm = GetComponent<ShipHelmControl>();
            helm.ShowcaseSailing = true;
            sails = GetComponent<ShipSails>();
            var hull = GetComponent<ShipHull>();
            need = Mathf.Max(8f, (hull != null ? hull.Draft : 6f) + 4f);
            hasWaypoint = false;
            thinkAt = 0f;
            course = Heading(transform.forward);
        }

        void OnDisable()
        {
            if (helm == null) return;
            helm.ShowcaseSailing = false;
            helm.HelmOrder = 0f;
        }

        void Update()
        {
            if (helm == null) return;
            var wind = WindSystem.Instance;
            if (sails != null)
            {
                float w = wind != null ? wind.Speed : 7f;
                int tier = w < 12f ? sails.FullTier : w < 18f ? sails.FullTier - 1 : 1;
                if (sails.Tier != tier) sails.SetTier(tier);
            }
            if (Time.time >= thinkAt)
            {
                thinkAt = Time.time + Think;
                course = Decide(wind);
            }
            Vector3 bow = helm.Bow; bow.y = 0f;
            float err = Mathf.DeltaAngle(Heading(bow), course);
            helm.HelmOrder = Mathf.Clamp(err / 35f, -1f, 1f);
        }

        /// <summary>The heading to hold now, degrees.</summary>
        float Decide(WindSystem wind)
        {
            var map = IslandMap.Instance;
            Vector3 p = transform.position;
            if (!hasWaypoint || Time.time >= pickAt || Flat(waypoint - p).magnitude < 180f) PickWaypoint(map, wind);
            float want = Heading(Flat(waypoint - p));
            float from = wind != null ? Heading(-wind.DirectionVector) : 0f;   // where the wind comes from
            // not against the wind: the reach on the nearer side
            if (Mathf.Abs(Mathf.DeltaAngle(want, from)) < Reach)
            {
                float a = from + Reach, b = from - Reach;
                want = Mathf.Abs(Mathf.DeltaAngle(want, a)) < Mathf.Abs(Mathf.DeltaAngle(want, b)) ? a : b;
            }
            // the first clear heading, nearest the one wanted, either side: off the wind first, closer only if nothing else
            foreach (float limit in new[] { Reach, NoGo })
                for (int k = 0; k <= 12; k++)
                {
                    for (int sgn = 1; sgn >= -1; sgn -= 2)
                    {
                        float h = want + sgn * k * 15f;
                        if (Mathf.Abs(Mathf.DeltaAngle(h, from)) < limit - 0.5f) continue;
                        if (Clear(map, p, h)) return Mathf.Repeat(h, 360f);
                        if (k == 0) break;
                    }
                }
            return Mathf.Repeat(want + 90f, 360f);   // nothing clear: turn away hard and look again
        }

        /// <summary>The line ahead on this heading has deep water and stays on the map.</summary>
        bool Clear(IslandMap map, Vector3 p, float heading)
        {
            if (map == null || map.Map == null) return true;
            Vector3 dir = Quaternion.AngleAxis(heading, Vector3.up) * Vector3.forward;
            for (float d = ProbeStep; d <= LookAhead; d += ProbeStep)
            {
                Vector3 q = p + dir * d;
                if (map.NavDeepNear(q, need)) continue;
                if (!map.NavGroundAt(q, out float ground) || ground > -need) return false;
            }
            return true;
        }

        /// <summary>A new point of deep water round the map's middle, 0.7–1.8 km off, reachable on a sailing course if possible.</summary>
        void PickWaypoint(IslandMap map, WindSystem wind)
        {
            Vector3 p = transform.position;
            Vector3 centre = map != null && map.Map != null ? map.Offset : p;
            float radius = map != null && map.Map != null ? map.Map.size * 0.32f : 1500f;
            float from = wind != null ? Heading(-wind.DirectionVector) : 0f;
            Vector3 best = centre;
            float bestScore = float.MinValue;
            for (int i = 0; i < 40; i++)
            {
                Vector2 r = Random.insideUnitCircle * radius;
                Vector3 q = centre + new Vector3(r.x, 0f, r.y);
                float dist = Flat(q - p).magnitude;
                if (dist < 700f || dist > 1800f) continue;
                if (map != null && map.Map != null && !map.NavDeepNear(q, need)) continue;
                float off = Mathf.Abs(Mathf.DeltaAngle(Heading(Flat(q - p)), from));
                float score = (off >= Reach ? 1f : 0f) + Random.value * 0.5f;
                if (score > bestScore) { bestScore = score; best = q; }
            }
            waypoint = best;
            hasWaypoint = true;
            // no point off the wind found: look again soon (she meanwhile reaches the nearer way)
            pickAt = Time.time + (bestScore >= 1f ? Random.Range(120f, 200f) : 30f);
        }

        static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        /// <summary>Compass heading of a flat direction, degrees (0 = +Z, clockwise seen from above).</summary>
        static float Heading(Vector3 v) => Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;
    }
}
