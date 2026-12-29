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
        /// <summary>A career begins in the morning: the first island is seen by daylight.</summary>
        const double StartHour = 8.0;
        /// <summary>Days from one new moon to the next, and the moon's age when a career begins: a young crescent (the user, 2026-12-25).</summary>
        const double MoonDays = 29.0, StartMoon = 2.0;

        public string name;
        /// <summary>Where the player is, world m (<see cref="WorldData"/>).</summary>
        public double x, z;
        /// <summary>Game time since the career began, days with a fraction: 1.5 = noon of the second day.</summary>
        public double time;
        public List<CareerShip> ships = new List<CareerShip>();
        /// <summary>Index in <see cref="ships"/>.</summary>
        public int activeShip;
        /// <summary>Her bow, degrees clockwise from north.</summary>
        public float heading;

        // ---- up close at an island (M22.9), else on the paper map. The career is gone on with where it was left
        public bool atIsland;
        /// <summary>The square of the world she sails in (<see cref="WorldPlace"/>).</summary>
        public int placeIsland, placeX, placeZ;
        /// <summary>Tiers of sail set, and her way along the bow, m/s.</summary>
        public int sails;
        public float speed;

        /// <summary>When it was last saved, UTC, ISO 8601.</summary>
        public string savedAt;
        public WorldData world;

        /// <summary>The day as the player counts it, from 1.</summary>
        public int Day => (int)Math.Floor(time) + 1;
        /// <summary>Hour of that day, 0…24.</summary>
        public double Hour => (time - Math.Floor(time)) * 24.0;
        /// <summary>The moon's phase now, in cycles from the full one, −0.5..0.5 (WeatherSnapshot.moon).</summary>
        public float Moon => (float)((time + StartMoon) / MoonDays - Math.Floor((time + StartMoon) / MoonDays) - 0.5);
        /// <summary>The moon's whole age this night, 0 (new)…28: one from noon to noon, for the map's pictures.</summary>
        public int MoonAge => (int)((Math.Floor(time + 0.5) + StartMoon) % MoonDays);
        /// <summary>The weather now, one for the whole world.</summary>
        public CareerClimate Climate => CareerClimate.At(world.seed, world.windAng, time);
        public CareerShip ActiveShip => ships[activeShip];
        public WorldPlace Place
        {
            get => new WorldPlace(placeIsland, WorldTerrain.OnTiles(placeX), WorldTerrain.OnTiles(placeZ));   // a save from before the tiles (#375) lies off them
            set { placeIsland = value.island; placeX = value.nodeX; placeZ = value.nodeZ; }
        }

        /// <summary>A new career: the Dutch ship at anchor off the First Empire's best port of the outer plateau (a world of version 1:
        /// off the port nearest to its middle).</summary>
        public static CareerState New(string name, WorldData world)
        {
            var c = new CareerState { name = name, world = world, time = StartHour / 24.0 };
            c.ships.Add(new CareerShip { shipClass = CareerShip.First });
            if (world.startPort >= 0)
            {
                c.x = world.ports[world.startPort].site.anchorX;
                c.z = world.ports[world.startPort].site.anchorZ;
                return c;
            }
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
