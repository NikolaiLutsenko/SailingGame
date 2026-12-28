using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The career world (MECHANICS.md M22): where every island and port is. Made from one seed by
    /// <see cref="CareerWorld"/> (version 1: <see cref="WorldGenerator"/>). World coordinates everywhere: meters, x east, z north, the origin in the middle.
    /// </summary>
    [Serializable]
    public sealed class WorldData
    {
        /// <summary>Raise it when the generator changes: the same seed then means another world.</summary>
        public const int GeneratorVersion = 2;

        public int seed;
        public int version = GeneratorVersion;
        /// <summary>Side of the square, m.</summary>
        public float size;
        /// <summary>Where the trade wind and its swell come from, rad (world angle): one for the whole world.</summary>
        public float windAng;
        public List<IslandPassport> islands = new List<IslandPassport>();
        public List<Archipelago> archipelagos = new List<Archipelago>();
        public List<Port> ports = new List<Port>();
        /// <summary>The mainland's outline (x, z pairs, a closed ring). Only the world's border: no passport, no ports,
        /// no landing (#308).</summary>
        public float[] mainland;
        /// <summary>The mainland's other lines: islets of its delta and spits, water inside it. JsonUtility skips it, as the
        /// islands' coasts.</summary>
        [NonSerialized] public float[][] shores = new float[0][];
        /// <summary>Where a career begins, index in <see cref="ports"/>; −1: a world of version 1.</summary>
        public int startPort = -1;
        /// <summary>Which of the seed's worlds it is (<see cref="WorldPlan.attempt"/>).</summary>
        public int attempt;
        /// <summary>The places worth holding; none in a world of version 1.</summary>
        public List<WorldStrait> straits = new List<WorldStrait>();
        /// <summary>The depths, packed (<see cref="WorldFloor"/>); empty in worlds made before it was kept.</summary>
        public string floor;
        public float generationSeconds;
    }

    /// <summary>
    /// One island of the world: everything the paper map, the terrain and the far silhouette need to agree on. The
    /// island's shape itself is not stored but made again by <see cref="CreateIsland"/>.
    /// </summary>
    [Serializable]
    public sealed class IslandPassport
    {
        public int id;
        public string name;
        public IslandArchetype type;
        /// <summary>Center, world m.</summary>
        public float x, z;
        /// <summary>Radius of a circle about the center that holds the whole coast, m.</summary>
        public float radius;
        /// <summary>Highest point before erosion, m above the sea.</summary>
        public float peak;
        public bool volcano;
        /// <summary>Index in <see cref="WorldData.archipelagos"/>; −1 = a lone island.</summary>
        public int archipelago = -1;
        /// <summary>The coast: closed rings of world x, z pairs. Land counter-clockwise, water inside it (lakes, an
        /// atoll's lagoon) clockwise; land lies on the left of the line. JsonUtility skips it: the save
        /// keeps it apart (Career/CareerSaves).</summary>
        public float[][] outline;
        /// <summary>Places fit for a port, the best first; most stay unused.</summary>
        public PortSite[] sites;

        // what the island is made again from
        public ulong seed;
        public MapTheme theme;
        public float sizeScale;
        /// <summary>Direction of the long axis, rad.</summary>
        public float angle;
        public float windAng;
        /// <summary>Version 2: the land cut out of the sea floor (<see cref="Island.foot"/>), rows of <see cref="footWide"/> cells
        /// of <see cref="FootCell"/> m from south to north; how far inside the coast, 128 = on it, a step = <see cref="FootStep"/> m.
        /// Empty in version 1: the shape is the archetype's own.</summary>
        public byte[] foot;
        public int footWide;
        /// <summary>The first cell's middle from the island's, m; how far the coast's noise moves the shore, m; a circle of the
        /// land's area, m.</summary>
        public float footX, footZ, footRough, footRadius;
        public const float FootCell = 250f, FootStep = 16f;
        static readonly float Scale = new MapGenSettings().worldScale;

        /// <summary>A big island: more bays and peninsulas than an archetype has by itself.</summary>
        public bool elaborate;

        static readonly ThemeProfile[] Themes = ThemeProfile.Defaults();

        /// <summary>
        /// The island as the terrain generator knows it, in generator units (× <see cref="MapGenSettings.worldScale"/> =
        /// m), its center at (0, 0). Ask it about points relative to the center: an atoll's islets come from noise in
        /// absolute coordinates, so an island moved elsewhere would not match its outline.
        /// </summary>
        public Island CreateIsland()
        {
            bool stands = foot != null && foot.Length > 0;
            var isl = Island.Roll(type, 0, seed, Themes[(int)theme], sizeScale, sizeScale, !stands);
            if (stands) { Stand(isl); return isl; }
            float turn = angle - isl.angle;
            isl.angle = angle;
            isl.channelAng += turn;
            isl.formAng += turn;
            isl.windAng = windAng;
            if (elaborate) Elaborate(isl);
            isl.extent = 0f;
            isl.Prepare();
            isl.MeasureExtent();
            return isl;
        }

        /// <summary>The archetype gives its heights, rocks and shoals; the coast is the sea floor's.</summary>
        void Stand(Island isl)
        {
            isl.angle = angle;
            isl.windAng = windAng;
            isl.radius = footRadius / Scale;
            isl.aspect = 1f;
            isl.bend = isl.warp = isl.coast = 0f;
            isl.lobeU = isl.lobeV = isl.lobeR = isl.lobeA = isl.lobeH = new float[0];
            isl.bayU = isl.bayV = isl.bayR = isl.bayA = isl.bayRot = new float[0];
            // a channel or a drowned crater would open a way through that nobody has reckoned with
            isl.channelHalfW = isl.lakeR = isl.calderaR = 0f;
            if (isl.crater > 0f && !volcano) { isl.crater = 0f; isl.exponent = 0.85f; isl.ridgeAmount = 0.55f; isl.massif = 0.4f; }
            if (elaborate) isl.ridgeScale *= 0.45f;
            isl.footWide = footWide;
            isl.footCell = FootCell / Scale; isl.footX = footX / Scale; isl.footZ = footZ / Scale; isl.footRough = footRough / Scale;
            isl.foot = new float[foot.Length];
            float most = 0f;
            for (int k = 0; k < foot.Length; k++)
            {
                isl.foot[k] = (foot[k] - 128) * FootStep / Scale;
                float x = footX + k % footWide * FootCell, z = footZ + k / footWide * FootCell;
                if (foot[k] > 128) most = Math.Max(most, x * x + z * z);
            }
            isl.footReach = ((float)Math.Sqrt(most) + FootCell * 0.75f) / Scale;
            isl.extent = 0f;
            isl.Prepare();
        }

        static void Elaborate(Island isl)
        {
            var r = new MapRandom(MapHash.Hash(isl.noiseSeed, 0xB16UL));
            isl.aspect = r.Range(0.36f, 0.6f);
            isl.bend = r.Range(-0.22f, 0.22f);
            isl.ridgeScale *= 0.45f;   // in radii: a big island has more ridges, not wider ones
            isl.lakeR = 0f;            // in radii too: it would be a 3 km lake
            isl.channelHalfW = 0f;     // and a channel keeps its width: a thread through 10 km of land
            int bays = r.Range(3, 6), had = isl.bayR.Length;
            Array.Resize(ref isl.bayU, had + bays); Array.Resize(ref isl.bayV, had + bays); Array.Resize(ref isl.bayR, had + bays);
            Array.Resize(ref isl.bayA, had + bays); Array.Resize(ref isl.bayRot, had + bays);
            float a0 = r.Range(0f, 6.2831853f);
            for (int i = had; i < had + bays; i++)
            {
                float a = a0 + (i - had + r.Range(-0.3f, 0.3f)) * 6.2831853f / bays, d = r.Range(0.88f, 1.05f);
                isl.bayU[i] = (float)Math.Cos(a) * d;
                isl.bayV[i] = (float)Math.Sin(a) * d * isl.aspect;
                isl.bayR[i] = r.Range(0.09f, 0.2f);
                isl.bayA[i] = r.Range(0.5f, 1.2f);
                isl.bayRot[i] = r.Range(0f, 3.14159f);
            }
        }
    }

    /// <summary>A stretch of coast fit for a port: a low shore, deep water close by, sheltered if possible.</summary>
    [Serializable]
    public struct PortSite
    {
        /// <summary>On the shore, world m.</summary>
        public float x, z;
        /// <summary>The nearest water deep enough for every ship and open to the sea, world m: where a ship stops.</summary>
        public float anchorX, anchorZ;
        /// <summary>How much of the horizon land closes off within 2 km, 0…1 (a straight coast ≈ 0.5).</summary>
        public float shelter;
        public float score;
    }

    [Serializable]
    public sealed class Port
    {
        public int id;
        public string name;
        /// <summary>Id of its island (= index in <see cref="WorldData.islands"/>); −1: on the mainland.</summary>
        public int island;
        public PortSite site;
        /// <summary>Whose it is when a career begins; who holds it later is the career's state, not the world's.</summary>
        public SailingGame.Ship.Nation firstOwner;
        /// <summary>Version 2 (#364): who that is; <see cref="firstOwner"/> is then only the flag and the manner of the names.</summary>
        public Faction faction;
        public PortPlace place;
        /// <summary>The largest ships it takes: 3 all, 2 middling, 1 small; 0: version 1.</summary>
        public int role;
    }

    /// <summary>A place worth holding (<see cref="WorldPlan.Strait"/>), world m.</summary>
    [Serializable]
    public sealed class WorldStrait
    {
        public float x, z;
        public float wide;
        public Guard guard;
        public Faction owner;
        /// <summary>Into the inner sea: which to shut first (1…); 0: another strait.</summary>
        public int rank;
        /// <summary>hidden: no chart shows it at first; gateway: the New World's own; door: a second narrow place on its passage.</summary>
        public bool hidden, gateway, door;
        /// <summary>Forts, x, z pairs.</summary>
        public float[] forts;
    }

    [Serializable]
    public sealed class Archipelago
    {
        public string name;
        public List<int> islands = new List<int>();
    }

    [Serializable]
    public sealed class WorldSettings
    {
        /// <summary>Side of the square, m. The arcs scale with it; the islands do not.</summary>
        public float size = 200000f;
        public int islandsMin = 98, islandsMax = 104;
        public int arcsMin = 2, arcsMax = 3;
        /// <summary>Very big islands: count and length, m.</summary>
        public int hugeMin = 4, hugeMax = 5;
        public float hugeLengthMin = 12000f, hugeLengthMax = 18000f;
        /// <summary>Big islands: count and length, m. Everything else is smaller.</summary>
        public int largeMin = 15, largeMax = 20;
        public float largeLengthMin = 5000f, largeLengthMax = 7000f;
        /// <summary>Islands away from every arc.</summary>
        public int strayMin = 4, strayMax = 7;
        public int portsMin = 28, portsMax = 34;
        /// <summary>Least distance between two ports, m.</summary>
        public float portSpacing = 5000f;
        /// <summary>Deep water left between the shallows of two neighbouring islands, m.</summary>
        public float minPassage = 500f;
        /// <summary>Water a port's anchorage has at least, m (the largest ship draws 7.8 m).</summary>
        public float anchorDepth = 9.5f;
        /// <summary>The smallest islet an atoll keeps, m²: by the terrain's own limit (29 ha) hardly any atoll has land.</summary>
        public float atollIsletArea = 40000f;
        /// <summary>An island with a port is at least this long, m (a smaller one only if there are not enough).</summary>
        public float portIslandLength = 2000f;
        /// <summary>The islands' own scale and smallest area: the terrain generator's.</summary>
        public MapGenSettings terrain = new MapGenSettings();
    }
}
