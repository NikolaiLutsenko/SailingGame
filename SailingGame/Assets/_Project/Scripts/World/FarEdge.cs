using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>#358: the triangles of a far island along its outline, as the camera sees it (seen ones with a corner at a hidden one), for the noisy pixels over the woods' edge
    /// (FarIsland.shader, the pass Edge). The whole model once more was 130 000 triangles and up to 0.5 ms for a line of pixels.
    /// A worker picks them anew as the camera goes on.</summary>
    sealed class FarEdge
    {
        const float Anew = 0.02f;   // of the way to the shore: the outline goes on by a triangle or so

        readonly Vector3[] at;
        readonly Color32[] cover;
        readonly int[] indices;
        readonly float radius;
        readonly Mesh mesh;
        readonly MeshRenderer renderer;   // a child of the island
        Task<int[]> work;
        Vector3 madeFor = new Vector3(1e9f, 0f, 0f);
        bool some;

        public FarEdge(Vector3[] at, Vector3[] normal, Color32[] cover, List<Vector3> wet, int[] indices, float radius, MeshRenderer renderer)
        {
            (this.at, this.cover, this.indices, this.radius, this.renderer) = (at, cover, indices, radius, renderer);
            mesh = new Mesh { name = "Far island's edge", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, hideFlags = HideFlags.DontSave };
            mesh.vertices = at;
            mesh.normals = normal;
            mesh.colors32 = cover;
            mesh.SetUVs(0, wet);
            float high = 0f;
            foreach (var v in at) high = Mathf.Max(high, v.y);
            mesh.bounds = new Bounds(new Vector3(0f, high * 0.5f, 0f), new Vector3(radius * 3f, high + 200f, radius * 3f));
            renderer.GetComponent<MeshFilter>().sharedMesh = mesh;
            renderer.enabled = false;
        }

        /// <summary>The model's corners.</summary>
        public Vector3[] At => at;
        /// <summary>See FarIslands.Morph.</summary>
        public void Morph(Vector2[] by) => mesh.SetUVs(1, by);
        public MeshRenderer Renderer => renderer;

        /// <summary>Every frame its island is drawn.</summary>
        public void Show(bool on, Vector3 eye)
        {
            Vector3 from = eye - renderer.transform.position;
            float way = Mathf.Sqrt(from.x * from.x + from.z * from.z);
            if (!on || way + radius < IslandFlora.WoodsFull)   // all its trees stand
            {
                if (renderer.enabled) renderer.enabled = false;
                return;
            }
            if (work != null && work.IsCompleted)
            {
                if (work.Status == TaskStatus.RanToCompletion)
                {
                    mesh.SetIndices(work.Result, MeshTopology.Triangles, 0, false);
                    some = work.Result.Length > 0;
                }
                else Debug.LogException(work.Exception);
                work = null;
            }
            if (work == null && (from - madeFor).magnitude > Anew * Mathf.Max(way - radius, 1500f))
            {
                madeFor = from;
                work = Core.IdleCores.Quietly(() => Pick(from));
            }
            if (renderer.enabled != some) renderer.enabled = some;
        }

        int[] Pick(Vector3 eye)
        {
            // by the faces themselves: the corners' smoothed normals look at the eye where the slope behind them is hidden already
            const byte Seen = 1, Hidden = 2;
            var sides = new byte[at.Length];
            var front = new bool[indices.Length / 3];
            for (int t = 0; t < front.Length; t++)
            {
                int a = indices[t * 3], b = indices[t * 3 + 1], c = indices[t * 3 + 2];
                front[t] = Vector3.Dot(Vector3.Cross(at[b] - at[a], at[c] - at[a]), eye - at[a]) > 0f;
                byte side = front[t] ? Seen : Hidden;
                sides[a] |= side; sides[b] |= side; sides[c] |= side;
            }
            const int Bare = 159;   // the shader's Trees(cover) is 0 from here on
            bool Wood(int i) => cover[i].r < Bare && cover[i].g < Bare && cover[i].b < Bare;
            var list = new List<int>(indices.Length / 8);
            for (int t = 0; t < front.Length; t++)
            {
                if (!front[t]) continue;
                int a = indices[t * 3], b = indices[t * 3 + 1], c = indices[t * 3 + 2];
                if (sides[a] != (Seen | Hidden) && sides[b] != (Seen | Hidden) && sides[c] != (Seen | Hidden)) continue;
                if (!Wood(a) && !Wood(b) && !Wood(c)) continue;
                list.Add(a); list.Add(b); list.Add(c);
            }
            return list.ToArray();
        }

        public void Free() => Object.Destroy(mesh);
    }
}
