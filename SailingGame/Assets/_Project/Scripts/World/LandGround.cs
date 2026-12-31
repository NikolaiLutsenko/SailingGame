using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// The land as those read it who do not draw it (the baked ground, the hills' shade, the harbours, the grass): a battle's
    /// one Terrain, or the career's grid of heights, drawn by LandCells (#347, #379).
    /// </summary>
    sealed class LandGround
    {
        /// <summary>Unity's Terrain keeps a height as 0…32766 of 65535.</summary>
        public const float HeightUnit = 65535f / 32766f;

        readonly Terrain whole;
        readonly ushort[] fine;
        /// <summary>The career's: what LandCells draws it by.</summary>
        public readonly LandPatches Patches;
        readonly GameObject holder;

        /// <summary>The map's corner and lowest ground in the scene, m; its sides and whole height.</summary>
        public Vector3 Place => holder != null ? holder.transform.position : place;
        public readonly Vector3 Size;
        Vector3 place;
        /// <summary>Samples a side.</summary>
        public readonly int Samples;
        public float Step => Size.x / (Samples - 1);
        public readonly Texture Heights;
        public Material Material;

        public LandGround(Terrain whole)
        {
            this.whole = whole;
            holder = whole.gameObject;
            Size = whole.terrainData.size;
            Samples = whole.terrainData.heightmapResolution;
            Heights = whole.terrainData.heightmapTexture;
            Material = whole.materialTemplate;
        }

        public LandGround(LandPatches patches, ushort[] fine, int samples, Texture heights, Vector3 place, Vector3 size, Material material)
        {
            Patches = patches;
            this.fine = fine;
            this.place = place;
            Size = size;
            Samples = samples;
            Heights = heights;
            Material = material;
        }

        /// <summary>The scene's zero has moved.</summary>
        public void Carry(Vector3 by) => place += by;

        /// <summary>The scene's object the land hangs on; null: the career.</summary>
        public Terrain Whole => whole;
        public bool Active => holder == null || holder.activeInHierarchy;

        public bool Drawn
        {
            get => whole != null ? whole.drawHeightmap : !LandCells.Hidden;
            set { if (whole != null) whole.drawHeightmap = value; else LandCells.Hidden = !value; }
        }

        /// <summary>The land goes into the sun's shadow map (LandShade puts it out).</summary>
        public bool Casts
        {
            get => whole != null ? whole.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off : LandCells.Casts;
            set
            {
                if (whole != null) whole.shadowCastingMode = value ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off;
                else LandCells.Casts = value;
            }
        }

        public float PixelError
        {
            get => whole != null ? whole.heightmapPixelError : LandCells.PixelError;
            set { if (whole != null) whole.heightmapPixelError = value; else LandCells.PixelError = value; }
        }

        /// <summary>A sample's height over the lowest ground, m.</summary>
        public float Sample(int x, int z) => whole != null ? whole.terrainData.GetHeight(x, z)
            : fine[Mathf.Clamp(z, 0, Samples - 1) * Samples + Mathf.Clamp(x, 0, Samples - 1)] * (Size.y / IslandMap.FineMax);

        /// <summary>The height at a place of the scene, m over the sea; past the edge the edge's.</summary>
        public float At(Vector3 world)
        {
            if (whole != null) return whole.SampleHeight(world) + Place.y;
            float u = Mathf.Clamp01((world.x - place.x) / Size.x), v = Mathf.Clamp01((world.z - place.z) / Size.z);
            IslandMap.FineSurface(fine, Samples, Size.x, Size.y, u, v, out float y, out _);
            return y + place.y;
        }

        /// <summary>The surface there; false off the map.</summary>
        public bool Surface(Vector3 world, out float y, out Vector3 normal)
        {
            Vector3 at = Place;
            float u = (world.x - at.x) / Size.x, v = (world.z - at.z) / Size.z;
            y = 0f; normal = Vector3.up;
            if (u < 0f || v < 0f || u > 1f || v > 1f) return false;
            if (whole != null)
            {
                y = whole.SampleHeight(world) + at.y;
                normal = whole.terrainData.GetInterpolatedNormal(u, v);
                return true;
            }
            IslandMap.FineSurface(fine, Samples, Size.x, Size.y, u, v, out y, out normal);
            y += at.y;
            return true;
        }
    }
}
