using System;
using SailingGame.MapGen;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>The factions' colours on the career's map and what is painted with them (MECHANICS.md M22.19, #401).</summary>
    static class CareerInk
    {
        static WorldData inksOf;
        static readonly Color[] inks = new Color[6];

        /// <summary>The user's choice (#401), as inks, darker than paints: the Company gold, the New World green, the free havens grey, one
        /// empire red, the other blue. France is always blue; Spain is always red.</summary>
        /// <remarks>Main thread. The red is browner than the course's.</remarks>
        public static Color Of(WorldData world, Faction who)
        {
            if (inksOf != world)
            {
                inksOf = world;
                Nation first = NationOf(world, Faction.FirstEmpire), second = NationOf(world, Faction.SecondEmpire);
                inks[(int)Faction.FirstEmpire] = Empire(first, second);
                inks[(int)Faction.SecondEmpire] = Empire(second, first);
                inks[(int)Faction.NewWorld] = new Color(0.20f, 0.37f, 0.17f);
                inks[(int)Faction.FreeHavens] = new Color(0.20f, 0.20f, 0.20f);
                inks[(int)Faction.Company] = new Color(0.64f, 0.45f, 0.08f);
                inks[(int)Faction.Natives] = new Color(0.43f, 0.31f, 0.20f);
            }
            return inks[(int)who];

            static Color Empire(Nation its, Nation others) => its == Nation.Spain || its == Nation.England && others != Nation.Spain
                ? new Color(0.54f, 0.19f, 0.15f) : new Color(0.17f, 0.32f, 0.56f);
        }

        /// <summary>How hard the pen is pressed there, 0..1: it never draws evenly. <paramref name="along"/> in px.</summary>
        public static float Press(float along, float seed) =>
            Mathf.Clamp01(0.52f + 0.5f * Mathf.PerlinNoise(along * 0.045f, seed) + 0.45f * (Mathf.PerlinNoise(along * 0.31f, seed + 7.3f) - 0.5f));

        /// <summary>Watercolour dries unevenly: about 1, more and less in large blots and small ones. In blots.</summary>
        public static float Blots(float x, float y) =>
            1f + 0.9f * (Mathf.PerlinNoise(x + 31.7f, y + 11.3f) - 0.5f) + 0.5f * (Mathf.PerlinNoise(x * 3.1f + 5.1f, y * 3.1f + 77f) - 0.5f) + 0.3f * (Mathf.PerlinNoise(x * 9.7f, y * 9.7f + 3f) - 0.5f);

        /// <summary>A round blot of watercolour, white: uneven, darker where it dried at its edge.</summary>
        public static Color Blot(float x, float y)
        {
            float r = Mathf.Sqrt(x * x + y * y) + 0.03f * (Mathf.PerlinNoise(x * 3f + 9f, y * 3f + 4f) - 0.5f);
            if (r > 0.99f) return Color.clear;
            return new Color(1f, 1f, 1f, Mathf.Clamp01(0.62f * Blots(x * 1.3f + 4f, y * 1.3f + 4f) + 0.3f * Mathf.SmoothStep(0f, 1f, (r - 0.86f) / 0.12f)));
        }

        public static Nation NationOf(WorldData world, Faction who) => world.ports.Find(p => p.faction == who)?.firstOwner ?? Nation.None;

        /// <summary>A star of so many points; x, y from its middle, in its radii: how far inside its edge, below 0 outside.</summary>
        public static float Star(float x, float y, int points, float waist)
        {
            float step = Mathf.PI / points, a = Mathf.Repeat(Mathf.Atan2(x, y), 2f * step), r = Mathf.Sqrt(x * x + y * y);
            if (a > step) a = 2f * step - a;
            var p = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
            var tip = new Vector2(1f, 0f);
            Vector2 d = (new Vector2(Mathf.Cos(step), Mathf.Sin(step)) * waist - tip).normalized;
            return d.x * (p.y - tip.y) - d.y * (p.x - tip.x);
        }
    }
}
