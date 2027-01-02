using System.Collections.Generic;
using SailingGame.MapGen;
using SailingGame.Ocean;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// The battle's ice (MECHANICS.md M21), from the northern map: where the icebergs stand (for ships, balls and the
    /// drawing, <see cref="IceRenderer"/>) and how thick the floes lie. One object, made when a scene starts; nothing on it
    /// in a battle among islands.
    /// </summary>
    public class IceField : MonoBehaviour
    {
        public static IceField Instance { get; private set; }

        public struct Berg
        {
            public BergShape shape;
            public int shapeIndex;
            public Vector2 centre;      // world x, z
            public float radius;        // of the outline
            public Vector2[] outline;   // the waterline, world x, z
            public float mass;          // kg
            public Matrix4x4 toWorld, toUnit;
            public float yaw;           // degrees, as it was made
        }

        public readonly List<Berg> Bergs = new List<Berg>();

        /// <summary>A large flat floe (M21.8): she cannot sail through it; a ball flies over it.</summary>
        public struct Floe
        {
            public Vector2 centre;      // world x, z
            public float radius;
            public Vector2[] outline;   // world x, z
            public float mass;          // kg
            public bool field;          // a whole field: it never gives way
        }

        public readonly List<Floe> Floes = new List<Floe>();
        /// <summary>The map the ice is on; null without ice.</summary>
        public IceMap Map { get; private set; }
        /// <summary>World x, z of the map's corner.</summary>
        public Vector2 Corner { get; private set; }
        public float Sea { get; private set; }
        public bool On => Map != null;
        /// <summary>The ice of a new battle (or none any more).</summary>
        public event System.Action Changed;

        /// <summary>The open sea the wind has among the ice to raise waves over, share of the ocean's (the waves are √ of it as high).</summary>
        const float WindRoom = 0.36f;
        const float Cell = 80f;
        const float IceDensity = 900f, SeaDensity = 1025f;   // kg/m³
        readonly Dictionary<(int, int), List<int>> grid = new Dictionary<(int, int), List<int>>();
        readonly Dictionary<(int, int), List<int>> floeGrid = new Dictionary<(int, int), List<int>>();
        readonly List<int> near = new List<int>();
        /// <summary>How thick the ice of a field and of a middling floe is taken to be, m.</summary>
        const float FieldThick = 2.6f, FloeThick = 1.8f;
        float highest;

        void Awake()
        {
            Instance = this;
            IslandMap.Changed += Take;
            var map = IslandMap.Instance;
            if (map != null && map.Map != null) Take(map);   // a battle already begun
        }

        void OnDestroy()
        {
            IslandMap.Changed -= Take;
            if (Instance == this) Instance = null;
        }

        void Take(IslandMap map)
        {
            bool had = On;
            Map = map.Map != null ? map.Map.ice : null;
            Bergs.Clear();
            grid.Clear();
            Floes.Clear();
            floeGrid.Clear();
            highest = 0f;
            Drifts.Clear();
            loose.Clear();
            if (OceanFFT.Instance != null) OceanFFT.Instance.SetFetchShare(On ? WindRoom : 1f);
            if (Map != null)
            {
                Sea = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
                Corner = new Vector2(map.Offset.x + Map.origin, map.Offset.z + Map.origin);
                var shapes = BergShape.All;
                foreach (var g in Map.bergs) Place(g, shapes[g.shape], map.Offset);
                foreach (var f in Map.floes) Place(f, map.Offset);
            }
            if (On || had) Changed?.Invoke();
        }

        void Place(in IceMap.Berg g, BergShape shape, Vector3 offset)
        {
            var size = new Vector3(g.rx, g.ry, g.rz);
            var at = Matrix4x4.TRS(new Vector3(g.x + offset.x, Sea, g.z + offset.z), Quaternion.Euler(0f, g.yaw, 0f), size);
            var b = new Berg
            {
                shape = shape, shapeIndex = g.shape, yaw = g.yaw, toWorld = at, toUnit = at.inverse,
                centre = new Vector2(g.x + offset.x, g.z + offset.z), outline = new Vector2[shape.waterline.Length],
                // the sea carries what is above it by the rest below
                mass = IceDensity * shape.volumeAbove * size.x * size.y * size.z * SeaDensity / (SeaDensity - IceDensity),
            };
            for (int i = 0; i < b.outline.Length; i++)
            {
                Vector3 w = at.MultiplyPoint3x4(new Vector3(shape.waterline[i].x, 0f, shape.waterline[i].y));
                b.outline[i] = new Vector2(w.x, w.z);
                b.radius = Mathf.Max(b.radius, (b.outline[i] - b.centre).magnitude);
            }
            highest = Mathf.Max(highest, Sea + shape.top * size.y);

            File(grid, Bergs.Count, b.centre, Mathf.Max(g.Radius * 1.1f, b.radius));
            Bergs.Add(b);
        }

        void Place(in IceMap.Floe f, Vector3 offset)
        {
            var b = new Floe
            {
                centre = new Vector2(f.x + offset.x, f.z + offset.z), radius = f.radius, outline = new Vector2[f.count],
                field = f.field, mass = f.area * (f.field ? FieldThick : FloeThick) * IceDensity,
            };
            for (int i = 0; i < f.count; i++)
                b.outline[i] = b.centre + new Vector2(Map.outlines[2 * (f.first + i)], Map.outlines[2 * (f.first + i) + 1]);
            File(floeGrid, Floes.Count, b.centre, f.radius);
            Floes.Add(b);
        }

        /// <summary>Into every cell it reaches: a spot needs only its own cell looked up.</summary>
        static void File(Dictionary<(int, int), List<int>> cells, int index, Vector2 centre, float r)
        {
            for (int j = Index(centre.y - r); j <= Index(centre.y + r); j++)
                for (int i = Index(centre.x - r); i <= Index(centre.x + r); i++)
                {
                    if (!cells.TryGetValue((i, j), out var list)) cells[(i, j)] = list = new List<int>();
                    list.Add(index);
                }
        }

        // ------------------------------------------------------------------ ice that gives way (M21.9)

        /// <summary>An iceberg wider than this stands like a rock, m.</summary>
        public const float LooseBerg = 30f;

        /// <summary>All that has been struck in this battle, moving or at rest again.</summary>
        public readonly List<IceDrift> Drifts = new List<IceDrift>();
        readonly Dictionary<int, IceDrift> loose = new Dictionary<int, IceDrift>();

        /// <summary>The iceberg or floe as a thing that gives way; null: it is too large, and stands.</summary>
        public IceDrift Loose(bool berg, int k)
        {
            int key = berg ? k : ~k;
            if (loose.TryGetValue(key, out var d)) return d;
            if (berg)
            {
                var b = Bergs[k];
                if (b.shapeIndex >= IceMap.OrdinaryShapes || b.radius > LooseBerg) return null;
                d = new IceDrift(true, k, b.centre, b.radius, b.mass, b.outline);
            }
            else
            {
                var f = Floes[k];
                if (f.field) return null;
                d = new IceDrift(false, k, f.centre, f.radius, f.mass, f.outline);
            }
            d.cells = Cells(d.centre, d.radius * 1.3f);     // no less than it was filed by
            loose[key] = d;
            Drifts.Add(d);
            return d;
        }

        /// <summary>The ice that moves goes on by one physics step.</summary>
        public void Step(float dt)
        {
            foreach (var d in Drifts)
            {
                if (!d.Awake) continue;
                d.Step(dt, FloesAt(new Vector3(d.centre.x, 0f, d.centre.y)));
                Settle(d);
            }
        }

        /// <summary>Its outline, place in the grid and, of an iceberg, its shape for the balls, where it is now.</summary>
        public void Settle(IceDrift d)
        {
            if (d.berg)
            {
                var b = Bergs[d.index];
                b.centre = d.centre;
                d.Outline(b.outline);
                b.toWorld = At(b, d.centre, d.yaw, Vector2.zero);
                b.toUnit = b.toWorld.inverse;
                Bergs[d.index] = b;
            }
            else
            {
                var f = Floes[d.index];
                f.centre = d.centre;
                d.Outline(f.outline);
                Floes[d.index] = f;
            }
            var now = Cells(d.centre, d.radius);
            if (now.Equals(d.cells)) return;
            var grid_ = d.berg ? grid : floeGrid;
            for (int j = d.cells.yMin; j <= d.cells.yMax; j++)
                for (int i = d.cells.xMin; i <= d.cells.xMax; i++)
                    if (grid_.TryGetValue((i, j), out var list)) list.Remove(d.index);
            d.cells = now;
            File(grid_, d.index, d.centre, d.radius);
        }

        /// <summary>An iceberg's matrix at a place, turned by yaw (rad) from how it was made, its top leaning.</summary>
        public Matrix4x4 At(in Berg b, Vector2 centre, float yaw, Vector2 lean)
        {
            var m = b.toWorld;
            var size = new Vector3(((Vector3)m.GetColumn(0)).magnitude, ((Vector3)m.GetColumn(1)).magnitude, ((Vector3)m.GetColumn(2)).magnitude);
            // the outline turns x toward z, Unity's yaw z toward x
            var turn = Quaternion.FromToRotation(Vector3.up, new Vector3(lean.x, 1f, lean.y)) * Quaternion.Euler(0f, b.yaw - yaw * Mathf.Rad2Deg, 0f);
            return Matrix4x4.TRS(new Vector3(centre.x, Sea, centre.y), turn, size);
        }

        static RectInt Cells(Vector2 c, float r)
        {
            int x = Index(c.x - r), y = Index(c.y - r);
            return new RectInt(x, y, Index(c.x + r) - x, Index(c.y + r) - y);
        }

        static int Index(float v) => Mathf.FloorToInt(v / Cell);

        /// <summary>The icebergs that may be within <paramref name="reach"/> of a spot (the list is used again by the next call).</summary>
        public List<int> Near(Vector2 at, float reach) => Near(grid, at, reach);

        /// <summary>The same for the large floes (the same list again).</summary>
        public List<int> NearFloes(Vector2 at, float reach) => Near(floeGrid, at, reach);

        List<int> Near(Dictionary<(int, int), List<int>> cells, Vector2 at, float reach)
        {
            near.Clear();
            for (int j = Index(at.y - reach); j <= Index(at.y + reach); j++)
                for (int i = Index(at.x - reach); i <= Index(at.x + reach); i++)
                    if (cells.TryGetValue((i, j), out var list))
                        foreach (int k in list)
                            if (!near.Contains(k)) near.Add(k);
            return near;
        }

        /// <summary>How thick the floes lie here, 0 (open water) … 1; past the map's edge they lie everywhere. As IceThick.hlsl.</summary>
        public float FloesAt(Vector3 world)
        {
            if (Map == null) return 0f;
            float x = (world.x - Corner.x) / Map.cell - 0.5f, z = (world.z - Corner.y) / Map.cell - 0.5f;
            int i = Mathf.FloorToInt(x), j = Mathf.FloorToInt(z);
            int Mirrored(int k)
            {
                int m = k % (2 * Map.res);
                if (m < 0) m += 2 * Map.res;
                return m < Map.res ? m : 2 * Map.res - 1 - m;
            }
            float At(int a, int b) => Map.density[Mirrored(b) * Map.res + Mirrored(a)] / 255f;
            float thick = Mathf.Lerp(Mathf.Lerp(At(i, j), At(i + 1, j), x - i), Mathf.Lerp(At(i, j + 1), At(i + 1, j + 1), x - i), z - j);
            float dx = world.x - Corner.x, dz = world.z - Corner.y;
            float past = Mathf.Max(Mathf.Max(-dx, dx - Map.size), Mathf.Max(-dz, dz - Map.size));
            return Mathf.Lerp(thick, 0.55f + 0.4f * thick, Mathf.SmoothStep(0f, 1f, past / 500f));
        }

        /// <summary>Does a ball flying from a to b strike an iceberg; where.</summary>
        public bool Hit(Vector3 a, Vector3 b, out Vector3 at)
        {
            at = b;
            if (Mathf.Min(a.y, b.y) > highest) return false;
            var from = (Index(a.x), Index(a.z));
            var to = (Index(b.x), Index(b.z));
            float best = Search(from, a, b);
            if (to != from) best = Mathf.Min(best, Search(to, a, b));
            if (best > 1f) return false;
            at = Vector3.Lerp(a, b, best);
            return true;
        }

        float Search((int, int) cell, Vector3 a, Vector3 b)
        {
            float best = float.MaxValue;
            if (grid.TryGetValue(cell, out var list))
                foreach (int k in list)
                {
                    var g = Bergs[k];
                    if (g.shape.Hit(g.toUnit.MultiplyPoint3x4(a), g.toUnit.MultiplyPoint3x4(b), out float t)) best = Mathf.Min(best, t);
                }
            return best;
        }
    }
}
