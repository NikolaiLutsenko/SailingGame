using System;
using System.Collections.Generic;
using SailingGame.MapGen;

namespace SailingGame.Career
{
    /// <summary>
    /// Everything a career is (MECHANICS.md M22.5), apart from any scene: a battle reloads the scene, this stays.
    /// Its public fields are what goes to the save file, so a changed meaning needs a new <see cref="CareerSaves.Format"/>.
    /// </summary>
    [Serializable]
    public sealed class CareerState
    {
        public string name;
        /// <summary>Where the player is, world m (<see cref="WorldData"/>).</summary>
        public double x, z;
        /// <summary>Game time since the career began, days with a fraction: 1.5 = noon of the second day.</summary>
        public double time;
        public List<CareerShip> ships = new List<CareerShip>();
        /// <summary>Index in <see cref="ships"/>.</summary>
        public int activeShip;
        /// <summary>When it was last saved, UTC, ISO 8601.</summary>
        public string savedAt;
        public WorldData world;

        /// <summary>The day as the player counts it, from 1.</summary>
        public int Day => (int)Math.Floor(time) + 1;
        /// <summary>Hour of that day, 0…24.</summary>
        public double Hour => (time - Math.Floor(time)) * 24.0;
        public CareerShip ActiveShip => ships[activeShip];

        /// <summary>A new career: the Dutch ship at anchor off the port nearest to the middle of the world.</summary>
        public static CareerState New(string name, WorldData world)
        {
            var c = new CareerState { name = name, world = world };
            c.ships.Add(new CareerShip { shipClass = CareerShip.First });
            float best = float.MaxValue;
            foreach (var p in world.ports)
            {
                float d = p.site.anchorX * p.site.anchorX + p.site.anchorZ * p.site.anchorZ;
                if (d >= best) continue;
                best = d;
                c.x = p.site.anchorX;
                c.z = p.site.anchorZ;
            }
            return c;
        }
    }

    /// <summary>One ship the player owns.</summary>
    [Serializable]
    public sealed class CareerShip
    {
        public const string First = "DutchShip";
        /// <summary>ShipHull.shipClass.</summary>
        public string shipClass;
    }
}
