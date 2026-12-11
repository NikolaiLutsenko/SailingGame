using System.Collections.Generic;
using SailingGame.MapGen;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// The iceberg shapes (MECHANICS.md M21.2), from MapGen/BergForge: their meshes, the waterline outline (ships) and the
    /// test of a ball. Unit size: the waterline reaches 1 from the centre, y = 0 is the sea. The same in every game.
    /// </summary>
    public sealed class BergShape
    {
        /// <summary>The outline at the waterline: it may bend in as well as out.</summary>
        public Vector2[] waterline;
        public float top;           // highest point
        public float volumeAbove;   // above the sea
        /// <summary>From near to far.</summary>
        public readonly Mesh[] lods = new Mesh[BergForge.Lods];
        BergForge forge;

        static BergShape[] all;

        /// <summary>The shapes, made once (main thread: they hold meshes).</summary>
        public static BergShape[] All
        {
            get
            {
                if (all != null) return all;
                var made = new BergShape[IceMap.ShapeCount];
                for (int i = 0; i < made.Length; i++) made[i] = new BergShape(i);
                return all = made;
            }
        }

        BergShape(int index)
        {
            forge = BergForge.All[index];
            top = forge.top;
            volumeAbove = forge.volumeAbove;
            waterline = new Vector2[forge.waterline.Count];
            for (int i = 0; i < waterline.Length; i++) waterline[i] = new Vector2(forge.waterline[i].X, forge.waterline[i].Z);
            if (SailingGame.Core.Looks.Off) return;   // the arena: the meshes are looks only (M20.2)
            for (int i = 0; i < lods.Length; i++) lods[i] = Skin($"Iceberg {index} LOD{i}", forge.corners[i], forge.normals[i]);
        }

        static Mesh Skin(string name, List<System.Numerics.Vector3> corners, List<System.Numerics.Vector3> normals)
        {
            var v = new Vector3[corners.Count];
            var n = new Vector3[corners.Count];
            var t = new int[corners.Count];
            for (int i = 0; i < v.Length; i++)
            {
                var m = normals[i / 3];
                v[i] = new Vector3(corners[i].X, corners[i].Y, corners[i].Z);
                n[i] = new Vector3(m.X, m.Y, m.Z);
                t[i] = i;
            }
            var mesh = new Mesh { name = name, hideFlags = HideFlags.DontSave };
            if (v.Length > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(v);
            mesh.SetNormals(n);
            mesh.SetTriangles(t, 0);
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }

        /// <summary>Does the segment (in unit space) meet the berg; t — where along it, 0..1.</summary>
        public bool Hit(Vector3 a, Vector3 b, out float t)
        {
            t = float.MaxValue;
            if (Mathf.Min(a.y, b.y) > top) return false;
            int steps = Mathf.Clamp(Mathf.CeilToInt((b - a).magnitude / 0.03f), 1, 64);
            for (int i = 0; i <= steps; i++)
            {
                Vector3 p = Vector3.Lerp(a, b, i / (float)steps);
                if (!forge.Inside(p.x, p.y, p.z)) continue;
                t = i / (float)steps;
                return true;
            }
            return false;
        }
    }
}
