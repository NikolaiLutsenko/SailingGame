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

// M19.24 (PLAN_TerrainAAA 10.4; the user: "a rock can be very big and it catches the eye that they all have one
// texture"): beds and lenses of another, less similar rock inside each rock — limestone with ochre sandstone beds,
// basalt and sandstone with grey limestone ones (tinted halfway to the host rock's mean colour by the caller). The beds
// run along the height (4–9 m thick), tilted and wobbling by slow noises, broken into lenses ≈ 70 m; ≈ a quarter of
// the rock. p: map-local position (terrain object space / cliff p).
uint RockForeignSlice(uint l) { return l == 3u ? 7u : (l == 6u || l == 7u) ? 3u : 0xFFFFu; }

float RockForeignShare(float3 p)
{
    float tilt = ValueNoise(p.xz / 300.0 + 2.1) * 0.35;
    float bed = p.y / 6.5 + dot(p.xz, float2(0.021, -0.013)) * tilt + 0.9 * ValueNoise(p.xz / 45.0 + 4.4);
    float band = ValueNoise(float2(bed, 3.7));
    float lens = ValueNoise(p.xz / 70.0 + p.y / 50.0 + 8.2);
    return smoothstep(0.25, 0.5, band) * smoothstep(-0.25, 0.2, lens);
}

#endif
