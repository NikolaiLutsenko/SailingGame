using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.World
{
    /// <summary>
    /// The edge of an island's woods from 5 km, against the sky or a farther slope (#358, the user: big branches of the real impostors; MECHANICS.md M22.10):
    /// a branch cut out of the game's own trees (<see cref="Cut"/>), photographed and drawn as they are (FloraImpostors), 12–24 m wide, for a
    /// few trees each. Nearer stand the trees themselves, farther is the model's picture of the woods. By blocks: a farther one has fewer, larger ones.
    /// </summary>
    internal sealed class FarBranches
    {
        /// <summary>From where the first come in place of the trees (IslandFlora.SwapDice) and to where at all, m.</summary>
        internal const float From = 4500f, Gone = 20000f;
        internal static bool SweepHidden = true;
        /// <summary>A usual branch's width, m; the share of the places (FarLand.Isle.Groves) that have one.</summary>
        internal static float Wide = 17f, Thick = 0.8f;
        /// <summary>Fewer far away, and as much larger by area, but no more than this: 2.5 made them too big (the user).</summary>
        internal static float Most = 1.3f;
        /// <summary>Only where the slope turns its edge to the eye: the cosine up to which they are whole.</summary>
        internal static float Edge = 0.12f;

        static readonly int InstId = Shader.PropertyToID("_ImpInst"), FirstId = Shader.PropertyToID("_ImpFirst"), FarId = Shader.PropertyToID("_ImpFar"), GrowId = Shader.PropertyToID("_ImpGrow");

        readonly GraphicsBuffer all;
        readonly (int from, int count, Bounds bounds)[] blocks;
        MaterialPropertyBlock[] own;
        FloraImpostors of;

        /// <param name="places">about the island's middle: x, the woods' top, z, the size</param>
        /// <param name="at">the island's middle in the scene</param>
        internal FarBranches(Vector4[] places, Vector2[] slopes, List<int> starts, Vector3 at)
        {
            at -= SceneZero.Total;
            var two = new Vector4[places.Length * 2];
            for (int i = 0; i < places.Length; i++)
            {
                uint dice = (uint)Mathf.FloorToInt(places[i].x * 13f) * 2654435761u ^ (uint)Mathf.FloorToInt(places[i].z * 17f) * 2246822519u;
                dice ^= dice >> 15;
                two[i * 2] = new Vector4(places[i].x, places[i].y, places[i].z, places[i].w);
                two[i * 2 + 1] = new Vector4((dice & 1023) / 1024f * 2f * Mathf.PI + 8f * ((dice >> 10) % Kinds), slopes[i].x, IslandFlora.SwapDice(places[i].x + at.x, places[i].z + at.z), slopes[i].y);
            }
            all = new GraphicsBuffer(GraphicsBuffer.Target.Structured, two.Length, 16);
            all.SetData(two);
            blocks = new (int, int, Bounds)[starts.Count - 1];
            for (int b = 0; b < blocks.Length; b++)
            {
                var box = new Bounds(places[starts[b]], Vector3.zero);
                for (int i = starts[b]; i < starts[b + 1]; i++) box.Encapsulate(places[i]);
                box.Expand(new Vector3(100f, 100f, 100f));
                blocks[b] = (starts[b], starts[b + 1] - starts[b], box);
            }
        }

        /// <param name="at">the island's middle in the scene</param>
        internal void Draw(Vector3 at, Vector3 eye)
        {
            var pictures = IslandFlora.Branches;
            if (SweepHidden || pictures == null || !Core.GameSettings.Trees) return;
            if (of != pictures)
            {
                of = pictures;
                own = new MaterialPropertyBlock[blocks.Length];
                for (int b = 0; b < own.Length; b++)
                {
                    pictures.Wear(own[b] = new MaterialPropertyBlock());
                    own[b].SetBuffer(InstId, all);
                    own[b].SetInteger(FirstId, blocks[b].from);
                }
            }
            for (int b = 0; b < blocks.Length; b++)
            {
                var box = new Bounds(blocks[b].bounds.center + at, blocks[b].bounds.size);
                float way = Mathf.Sqrt(box.SqrDistance(eye));
                if (way > Gone) continue;
                box.min -= new Vector3(0f, 20f, 0f);   // the Earth's curve
                float fewer = Mathf.Clamp(way / 6000f * (way / 6000f), 1f, 6f) * (IslandFlora.MostDrawn / (float)IslandFlora.TreesDrawn);
                float usual = blocks[b].count * Mathf.Min(Thick, 1f);
                int drawn = Mathf.CeilToInt(usual / fewer);
                own[b].SetVector(FarId, new Vector4(at.x, at.y, at.z, Edge));
                own[b].SetFloat(GrowId, Wide * Mathf.Sqrt(Mathf.Clamp(usual / drawn, 1f, Most)));
                pictures.DrawFar(own[b], box, drawn);
            }
        }

        internal void Free() => all.Dispose();

        // ---- the branches

        internal const int Kinds = 6;
        /// <summary>Whose branches: the trees the woods are mostly of (FarWoods).</summary>
        internal static readonly int[] Trees =
        {
            IslandFlora.TreeBase, IslandFlora.TreeBase + 1, IslandFlora.TreeBase + 4, IslandFlora.KindBase(IslandFlora.KUmbrella),
            IslandFlora.KindBase(IslandFlora.KCloud), IslandFlora.KindBase(IslandFlora.KCloud) + 1,
        };

        /// <summary>A branch with its leaves out of a tree's crown, standing on 0 and 1 wide; null: none.</summary>
        internal static Mesh Cut(Mesh tree, int which)
        {
            if (tree == null || !tree.isReadable) { Debug.LogWarning($"[Far] no branch out of {(tree != null ? tree.name : "nothing")}"); return null; }
            var v = tree.vertices;
            var leaves = tree.GetTriangles(tree.subMeshCount - 1);
            var crown = new Bounds(v[leaves[0]], Vector3.zero);
            foreach (int i in leaves) crown.Encapsulate(v[i]);
            float turn = which * 2.4f, reach = 0.5f * Mathf.Min(crown.extents.x, crown.extents.z);
            Vector3 middle = crown.center + new Vector3(Mathf.Sin(turn) * reach, crown.extents.y * 0.25f, Mathf.Cos(turn) * reach);
            var branch = Object.Instantiate(tree);
            branch.name = tree.name + ", a branch";
            branch.hideFlags = HideFlags.DontSave;
            var box = new Bounds();
            int kept = 0;
            for (int s = 0; s < tree.subMeshCount; s++)
            {
                var t = tree.GetTriangles(s);
                var left = new List<int>();
                for (int i = 0; i < t.Length; i += 3)
                {
                    if (((v[t[i]] + v[t[i + 1]] + v[t[i + 2]]) / 3f - middle).sqrMagnitude > reach * reach * 1.2f) continue;
                    for (int k = 0; k < 3; k++)
                    {
                        left.Add(t[i + k]);
                        if (kept++ == 0) box = new Bounds(v[t[i + k]], Vector3.zero); else box.Encapsulate(v[t[i + k]]);
                    }
                }
                branch.SetTriangles(left, s, false);
            }
            if (kept < 60) { Object.Destroy(branch); Debug.LogWarning($"[Far] no leaves for a branch out of {tree.name}"); return null; }
            float scale = 1f / Mathf.Max(box.size.x, box.size.z);
            var foot = new Vector3(box.center.x, box.min.y, box.center.z);
            for (int i = 0; i < v.Length; i++) v[i] = (v[i] - foot) * scale;
            branch.vertices = v;
            branch.bounds = new Bounds(new Vector3(0f, box.size.y * 0.5f * scale, 0f), box.size * scale);
            return branch;
        }
    }
}
