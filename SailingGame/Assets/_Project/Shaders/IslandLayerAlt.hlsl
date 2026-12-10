// M19.21 (2026-12-10, the user: "more textures for the mountains and rocks, not all the same"): each rock layer has a
// second texture (IslandMap.LayerAlts: slices after the 16 layers). A slow noise decides how much of it a place takes;
// the terrain's anti-tiling cells (≈ 3 tiles) each take the base or the second texture by that share, and the seams
// between cells are blended by height — whole cliffs lean to one look, with patches of the other.
// Include after Hash21 / ValueNoise. alt = _LayerAlt[l] (terrain) or _IslandLayerAlt[l] (cliff masses):
// x = first slice (−1: none), y = how many (M19.23); each slice's tint in _AltTint / _IslandAltTint [slice − 16].
#ifndef ISLAND_LAYER_ALT_INCLUDED
#define ISLAND_LAYER_ALT_INCLUDED

// how much of the second texture this place takes, 0…1 (≈ 230 m and ≈ 75 m noise)
float RockAltShare(float2 xz)
{
    float n = 0.65 * ValueNoise(xz / 230.0 + 41.3) + 0.35 * ValueNoise(xz / 75.0 + 17.9);
    return saturate(n * 1.8 + 0.5);
}

// the slice one anti-tiling cell takes. M19.23: alt.y other textures in a row from alt.x; with two, the first 60 %
uint RockAltSlice(uint l, float4 alt, float cell, float share)
{
    if (alt.x < 0.0 || Hash21(float2(cell + 53.0, l + 11.0)) * 0.5 + 0.5 >= share) return l;
    float pick = Hash21(float2(cell + 71.0, l + 29.0)) * 0.5 + 0.5;
    uint k = alt.y > 1.5 ? (pick < 0.6 ? 0u : 1u + (uint)min(alt.y - 2.0, floor((pick - 0.6) / 0.4 * (alt.y - 1.0)))) : 0u;
    return (uint)alt.x + k;
}


#endif
