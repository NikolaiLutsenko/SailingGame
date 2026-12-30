#ifndef SAILING_CELL_HASH
#define SAILING_CELL_HASH
// 0…1 by a cell's whole numbers, for the noises laid by the world's coordinates. In whole numbers: by frac(p × 0.1031) a cell and its neighbour
// got other numbers for the corner they share, 28…36 % of the corners 170 km from the world's middle, 0.1…0.6 % on a battle map (#379, the user,
// 2026-12-30: squares of grass and sand 11 m wide on the beaches)
float CellHash(float2 cell)
{
    uint2 q = asuint(int2(round(cell)));
    uint h = q.x * 0x9E3779B1u ^ q.y * 0x85EBCA77u;
    h = (h ^ (h >> 15)) * 0x2C1B3C6Du;
    h = (h ^ (h >> 12)) * 0x297A2D39u;
    return (float)((h ^ (h >> 15)) >> 8) / 16777216.0;
}
#endif
