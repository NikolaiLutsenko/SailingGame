// The islands' ground: its surface from the layers, live or baked, and its light. The lit pass and the baking pass of
// IslandTerrain.shader. Include after its HLSLINCLUDE, Lighting.hlsl and WeatherFog.hlsl.
#ifndef SAILINGGAME_ISLAND_GROUND
#define SAILINGGAME_ISLAND_GROUND

TEXTURE2D_ARRAY(_AlbedoArr); SAMPLER(sampler_AlbedoArr);
TEXTURE2D_ARRAY(_NormalArr); SAMPLER(sampler_NormalArr);
TEXTURE2D(_AOTex); SAMPLER(sampler_AOTex);
TEXTURE2D(_TreeSpots);   // #333, global: a spot at every crown (IslandMap.CrownSpots)
float4 _TreeSpot;        // #333, global: x how dark, y to, m
// the sea's water map (IslandMap.FineWater, global): y = signed distance to the shore, m (negative on land)
TEXTURE2D(_IslandMapTex); SAMPLER(sampler_IslandMapTex);
float4 _IslandMapParams;   // xy = world xz of texel (0, 0), z = texels per m, w = texels per side

#define Attributes TerrainAttr

struct Varyings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 positionOS : TEXCOORD1;   // map-local: the textures stay put on the land wherever the map lies
    half3 normalWS    : TEXCOORD2;
    half fogFactor    : TEXCOORD3;
    float2 cut        : SV_ClipDistance0;
};

#include "IslandPBR.hlsl"
#ifndef WOODS_SAMPLER
#define WOODS_SAMPLER sampler_AlbedoArr
#endif
#include "WoodsFromAbove.hlsl"
float _WoodsPicture;       // global: 1 — no trees by the player's settings, their picture instead (IslandMap)
float4 _WoodsNew;          // global: on the land that has just come the picture till its trees are up: xy the middle of the land before, z half its side (0: none has come), w how far past it they are, m
float _WoodsNewSoft;
half WoodsPictured(float2 xzWS)
{
    float2 off = abs(xzWS - _WoodsNew.xy);
    half bare = _WoodsNew.z > 0.0 ? (half)saturate(1.0 - (_WoodsNew.w - (max(off.x, off.y) - _WoodsNew.z)) * _WoodsNewSoft) : 0.0h;
    return max(max((half)_WoodsPicture, bare), (half)smoothstep(0.0, 1.0, saturate((distance(xzWS, _WoodsFar.zw) - _WoodsFar.x) * _WoodsFar.y)));
}
float _WoodsThin;          // global: the share of the trees left out by the player's settings (IslandFlora): the crowns' cover is of them all

// Value noise −1…1 (no texture): bilinear over hashed lattice corners, smooth-stepped
#include "CellHash.hlsl"
float Hash21(float2 cell) { return CellHash(cell) * 2.0 - 1.0; }
float ValueNoise(float2 p)
{
    float2 c = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(Hash21(c), Hash21(c + float2(1, 0)), f.x), lerp(Hash21(c + float2(0, 1)), Hash21(c + float2(1, 1)), f.x), f.y);
}

// The slope of the same noise by its own coordinates
float2 ValueNoiseSlope(float2 p)
{
    float2 c = floor(p), f = frac(p), k = 6.0 * f * (1.0 - f);
    f = f * f * (3.0 - 2.0 * f);
    float a = Hash21(c), b = Hash21(c + float2(1, 0)), d = Hash21(c + float2(0, 1)), e = Hash21(c + float2(1, 1));
    return k * (float2(b - a, d - a) + (a - b - d + e) * f.yx);
}
// The bumps of a wood's crowns seen from afar, two sizes each turned its own way: along the world's axes their rows were
// long stripes under a low sun (the user, 2026-12-27)
float3 CrownBumps(float2 xz)
{
    const float2 a = float2(0.8253, 0.5646), b = float2(0.2924, -0.9563);
    float2 g = ValueNoiseSlope(float2(dot(xz, a), dot(xz, float2(-a.y, a.x))) / 10.3), h = ValueNoiseSlope(float2(dot(xz, b), dot(xz, float2(-b.y, b.x))) / 6.1);
    float2 slope = g.x * a + g.y * float2(-a.y, a.x) + h.x * b + h.y * float2(-b.y, b.x);
    return float3(-slope.x, 0.0, -slope.y) * 0.374;
}

// One variant of a layer's tile: shifted by a random offset and turned by 0/90/180/270° (r). The normal's XY
// is turned back, so the light stays right. Explicit gradients: the layers (and variants) a pixel takes
// differ from its neighbours', so the hardware's own derivatives would be wrong at the seams
#include "IslandLayerAlt.hlsl"
// the pixel's map xz: the second texture's share comes from it in every projection (walls too)
static float2 gAltXZ;
// M19.24: the pixel's map-local height (the foreign rock's beds), how much of a wall it is, and the parallax:
// the view's way across the current projection's uv per metre of relief (× the pom fade)
static float gAltY, gSide;
// #116 (2026-12-13): the foreign rock's share, once a pixel (it was worked out in every layer of every
// projection, up to 9 times: 4 noises each); its inputs are the pixel's, the same in all of them
static float gForeign;
static float2 gParDir;
static float gPom;

void SampleVariant(uint l, float2 uv, float2 dx, float2 dy, float2 off, uint r, out half4 albedo, out half2 nxy)
{
    float2x2 R = r == 0 ? float2x2(1, 0, 0, 1) : r == 1 ? float2x2(0, -1, 1, 0) : r == 2 ? float2x2(-1, 0, 0, -1) : float2x2(0, 1, -1, 0);
    float2 u = mul(R, uv) + off;
    albedo = SAMPLE_TEXTURE2D_ARRAY_GRAD(_AlbedoArr, sampler_AlbedoArr, u, l, mul(R, dx), mul(R, dy));
    half2 n = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NormalArr, sampler_NormalArr, u, l, mul(R, dx), mul(R, dy)).rg * 2.0h - 1.0h;
    nxy = mul(transpose(R), n);
}

// One layer, without a visible repeat (PLAN_TerrainAAA.md 1.4, MECHANICS.md M19.6 "Anti-tiling"):
// - variants (Quilez's "texture repetition", technique 3): a slow noise (≈ 3 tiles) picks, at each place,
//   a pair of random variants of the tile (offset + quarter turn) and blends them — by height, so the seam
//   between variants runs round stones rather than through them;
// - far away the same layer at a 4.3× larger tile is mixed in (up to half from 300 m on): no chequerboard
//   from the air, and its normal fades to 40 %.
void SampleLayer(uint l, float2 xz, float2 dx, float2 dy, float far, float near, out half4 albedo, out half3 normalTS)
{
    float4 st = _LayerST[l];
    float2 uv = xz * st.x, gx = dx * st.x, gy = dy * st.x;
    // M19.24 (PLAN_TerrainAAA 9.1): rock and stony layers close up — offset mapping by the layer's real
    // height (Depth Anything, height_comfy.py): the high parts of the relief shift toward the eye, cracks sink
    [branch] if (gPom > 0.001 && st.w >= 0.8)
    {
        half hh = SAMPLE_TEXTURE2D_ARRAY_GRAD(_AlbedoArr, sampler_AlbedoArr, uv, l, gx, gy).a;
        uv += gParDir * ((hh - 0.5) * _Parallax.x * gPom) * st.x;
    }
    float k = (ValueNoise(uv / 3.1 + l * 7.31) * 0.5 + 0.5) * 6.0;
    float ia = floor(k), f = frac(k);
    float2 ha = float2(Hash21(float2(ia, l)), Hash21(float2(ia + 19.0, l))) * 0.5 + 0.5;
    float2 hb = float2(Hash21(float2(ia + 1.0, l)), Hash21(float2(ia + 20.0, l))) * 0.5 + 0.5;
    uint ra = (uint)(ha.x * 3.999), rb = (uint)(hb.x * 3.999);
    // M19.21: each cell takes the rock's base or second texture (IslandLayerAlt.hlsl)
    float4 alt = _LayerAlt[l];
    float share = alt.x >= 0.0 ? RockAltShare(gAltXZ) : 0.0;
    uint sa = RockAltSlice(l, alt, ia, share), sb = RockAltSlice(l, alt, ia + 1.0, share);
    float3 lt = max(_LayerTint[l].rgb, 1e-3);
    half3 ka = sa != l ? (half3)(_AltTint[sa & 15u].rgb / lt) : half3(1, 1, 1);
    half3 kb = sb != l ? (half3)(_AltTint[sb & 15u].rgb / lt) : half3(1, 1, 1);
    half3 kf = alt.x >= 0.0 ? (half3)(_AltTint[(uint)alt.x & 15u].rgb / lt) : half3(1, 1, 1);
    half4 aa = 0, ab = 0; half2 na = 0, nb = 0;
    float t = BENCH_OFF(4u) ? 0.0 : smoothstep(0.25, 0.75, f);
    [branch] if (t < 0.999) SampleVariant(sa, uv, gx, gy, ha * 37.0, ra, aa, na);
    [branch] if (t > 0.001) SampleVariant(sb, uv, gx, gy, hb * 37.0, rb, ab, nb);
    aa.rgb *= ka;
    ab.rgb *= kb;
    // height-aware: the higher of the two shows through first
    t = saturate(t + (ab.a - aa.a) * 0.6 * saturate(t * (1.0 - t) * 4.0));
    albedo = lerp(aa, ab, t);
    half2 n = lerp(na, nb, t);
    // 2026-12-09 (the user: the undergrowth "is pretty but the pattern shows from afar"): what repeats every
    // tile is its large-scale structure — darker and lighter patches a few metres across. Take it out
    // (the tile minus its own mip-8 copy, ≈ 1/8 tile per texel, plus the layer's mean colour): the small
    // leaves stay and the land's large-scale tone comes from the macro variation, which does not repeat
    float flat = BENCH_OFF(2048u) ? 0.0 : _LayerTint[l].a;
    [branch] if (flat > 0.001)
    {
        float2x2 Ra = ra == 0 ? float2x2(1, 0, 0, 1) : ra == 1 ? float2x2(0, -1, 1, 0) : ra == 2 ? float2x2(-1, 0, 0, -1) : float2x2(0, 1, -1, 0);
        float2x2 Rb = rb == 0 ? float2x2(1, 0, 0, 1) : rb == 1 ? float2x2(0, -1, 1, 0) : rb == 2 ? float2x2(-1, 0, 0, -1) : float2x2(0, 1, -1, 0);
        half3 la = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, mul(Ra, uv) + ha * 37.0, sa, 8).rgb;
        half3 lb = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, mul(Rb, uv) + hb * 37.0, sb, 8).rgb;
        half3 ma = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, float2(0.5, 0.5), sa, 11).rgb;
        half3 mb = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, float2(0.5, 0.5), sb, 11).rgb;
        albedo.rgb = max(0.0h, albedo.rgb + (lerp(ma * ka, mb * kb, t) - lerp(la * ka, lb * kb, t)) * flat);
    }
    [branch] if (far > 0.001)
    {
        float2 uf = uv * 0.2317 + 0.37;
        half3 af = 0;
        [branch] if (share < 0.999) af = SAMPLE_TEXTURE2D_ARRAY_GRAD(_AlbedoArr, sampler_AlbedoArr, uf, l, gx * 0.2317, gy * 0.2317).rgb;
        // M19.21: the far copy takes the second texture by the place's share (rock layers are not flattened)
        [branch] if (share > 0.001)
            af = lerp(af, SAMPLE_TEXTURE2D_ARRAY_GRAD(_AlbedoArr, sampler_AlbedoArr, uf, (uint)alt.x, gx * 0.2317, gy * 0.2317).rgb * kf, share);
        // a flattened layer takes the far copy flattened too (its patches would come back 4.3× larger)
        [branch] if (flat > 0.001)
        {
            half3 lf = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, uf, l, 8).rgb;
            half3 mf = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, float2(0.5, 0.5), l, 11).rgb;
            af = max(0.0h, af + (mf - lf) * flat);
        }
        albedo.rgb = lerp(albedo.rgb, af, far * 0.5);
        n *= 1.0 - 0.6 * far;
        // coarse-grained layers (the pebbly black sand) smoothed far away: their speckle turns to a
        // grainy mess from afar (2026-12-09, the user; MECHANICS.md M19.11)
        float fs = _LayerFar[l].x * far;
        [branch] if (fs > 0.001)
        {
            half3 mean = SAMPLE_TEXTURE2D_ARRAY_LOD(_AlbedoArr, sampler_AlbedoArr, float2(0.5, 0.5), l, 11).rgb;
            albedo.rgb = lerp(albedo.rgb, mean, fs * 0.85);
            n *= 1.0 - fs;
        }
    }
    // close-up detail (PLAN_TerrainAAA 1.6, MECHANICS.md M19.11): the layer's own normal at a 3.7× finer tile,
    // turned, added under ≈ 45 m — the ground keeps a fine grain right under the camera instead of blurring
    [branch] if (near > 0.001)
    {
        float2 ud = mul(float2x2(0.6, -0.8, 0.8, 0.6), uv) * 3.7 + 0.31;
        half2 nd = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NormalArr, sampler_NormalArr, ud, t < 0.5 ? sa : sb, gx * 3.7, gy * 3.7).rg * 2.0h - 1.0h;
        n += mul(float2x2(0.6, 0.8, -0.8, 0.6), nd) * (half)(near * _DetailNormal.x);
    }
    // M19.24 (10.4): beds of another rock in this one, blended by height, tinted halfway to this rock's mean
    uint fl = RockForeignSlice(l);
    [branch] if (fl != 0xFFFFu && _Foreign.x > 0.0)
    {
        float fsh = gForeign;
        [branch] if (fsh > 0.01)
        {
            float2 uf = uv * 1.13 + 0.71;
            half4 fa = SAMPLE_TEXTURE2D_ARRAY_GRAD(_AlbedoArr, sampler_AlbedoArr, uf, fl, gx * 1.13, gy * 1.13);
            half2 fn = SAMPLE_TEXTURE2D_ARRAY_GRAD(_NormalArr, sampler_NormalArr, uf, fl, gx * 1.13, gy * 1.13).rg * 2.0h - 1.0h;
            // its final mean colour halfway (geometric) between the host's and its own: × √(mHost·tFor / (mFor·tHost)),
            // worked out once from the layers' mean colours (IslandMap.ForeignTints)
            fa.rgb *= (half3)_ForeignK[l].rgb;
            float tf = saturate(fsh + (fa.a - albedo.a) * 0.5 * saturate(fsh * (1.0 - fsh) * 4.0));
            albedo = lerp(albedo, fa, tf);
            n = lerp(n, fn, (half)tf);
        }
    }
    albedo.rgb *= _LayerTint[l].rgb;
    half z = sqrt(saturate(1.0h - dot(n, n)));
    normalTS = half3(n * st.y, z);
}

// The three layers at one projection's coordinates, blended by height: albedo, smoothness, tangent normal
void LayersAt(float2 xz, float2 dx, float2 dy, uint i0, uint i1, uint i2, float w0, float w1, float w2, float far, float near,
              out half3 albedo, out half smooth, out half3 nTS)
{
    half4 a0 = 0, a1 = 0, a2 = 0;
    half3 n0 = half3(0, 0, 1), n1 = n0, n2 = n0;
    SampleLayer(i0, xz, dx, dy, far, near, a0, n0);
    SampleLayer(i1, xz, dx, dy, far, near, a1, n1);
    [branch] if (w2 > 0.01)
    {
        half4 ta; half3 tn;
        SampleLayer(i2, xz, dx, dy, far, near, ta, tn);
        a2 = ta; n2 = tn;
    }
    // M19.13 (the user: "the joints of elements that do not match in colour" — bare rock next to green grass
    // read as a cut-out): where rock meets green, the rock takes on the green's colour (moss and soil in its
    // cracks), the more the greener the mix, so the border fades instead of switching
    {
        bool g0 = i0 == 1u || i0 == 2u || i0 == 15u, g1 = i1 == 1u || i1 == 2u || i1 == 15u, g2 = i2 == 1u || i2 == 2u || i2 == 15u;
        float gW = (g0 ? w0 : 0.0) + (g1 ? w1 : 0.0) + (g2 ? w2 : 0.0);
        [branch] if (gW > 0.02 && gW < 0.98)
        {
            half3 gA = ((g0 ? a0.rgb * w0 : 0.0h) + (g1 ? a1.rgb * w1 : 0.0h) + (g2 ? a2.rgb * w2 : 0.0h)) / max(gW, 1e-4);
            // M19.15 (the user: the green on the rocks too dark): 0.65 → 0.3, and toward the green's lighter tone
            half moss = (half)(saturate(gW * 1.8) * 0.3);
            gA = lerp(gA, gA * 1.6h, 0.5h);
            bool r0 = i0 == 3u || i0 == 6u || i0 == 7u, r1 = i1 == 3u || i1 == 6u || i1 == 7u, r2 = i2 == 3u || i2 == 6u || i2 == 7u;
            // multiply-tint: the rock keeps its cracks and grain, its colour goes the green's way
            half3 lumG = max(dot(gA, half3(0.3h, 0.59h, 0.11h)), 0.02h);
            if (r0) a0.rgb = lerp(a0.rgb, gA * (dot(a0.rgb, half3(0.3h, 0.59h, 0.11h)) / lumG), moss);
            if (r1) a1.rgb = lerp(a1.rgb, gA * (dot(a1.rgb, half3(0.3h, 0.59h, 0.11h)) / lumG), moss);
            if (r2) a2.rgb = lerp(a2.rgb, gA * (dot(a2.rgb, half3(0.3h, 0.59h, 0.11h)) / lumG), moss);
        }
    }
    // height blend: the layer standing higher shows through first
    float h0 = w0 + a0.a * _LayerST[i0].w, h1 = w1 + a1.a * _LayerST[i1].w, h2 = w2 + a2.a * _LayerST[i2].w;
    float top = max(h0, max(h1, h2)) - _BlendDepth;
    // a layer with no weight here never shows, however high its stones (saturate(w × 8))
    float b0 = max(h0 - top, 0.0) * saturate(w0 * 8.0);
    float b1 = max(h1 - top, 0.0) * saturate(w1 * 8.0);
    float b2 = max(h2 - top, 0.0) * saturate(w2 * 8.0);
    float bs = max(b0 + b1 + b2, 1e-5);
    b0 /= bs; b1 /= bs; b2 /= bs;
    albedo = a0.rgb * b0 + a1.rgb * b1 + a2.rgb * b2;
    smooth = _LayerST[i0].z * b0 + _LayerST[i1].z * b1 + _LayerST[i2].z * b2;
    nTS = normalize(n0 * b0 + n1 * b1 + n2 * b2);
}

static float3 gPx, gPy;   // the pixel's steps in positionOS

// #336. The baked ground (World/GroundBake): pages of 256², baked when a pixel wants them (GroundNeed) and let go when none
// does. A page: a cube of the land on one of 8 levels (a texel 6 cm … 8 m), seen from above or from one of four sides, so a
// cliff has as many texels a metre as a beach. Where a page lies in the common textures — a hash table by its key.
// Colour + smoothness; occlusion, normal z, how much the wood closes over it from afar, normal x (BC3 keeps the alpha apart)
Texture2D _GroundA, _GroundB; SamplerState sampler_GroundA;
StructuredBuffer<uint2> _GroundPages;   // key + 1 (0: empty), page + when it was baked, 1/64 s, from bit 11
float2 _GroundTall;                      // 1 / the pages' texture, its width and height: 1024 pages or 2048 (GroundBake.Pages)
float _GroundNow;                       // the same clock
float _GroundBusy;                      // 1 while pages come, then down to 0: their edges are soft
float4 _GroundInfo;                     // x on, y the finest texel, m, z every level coarser by, w the pages shown in colours
#define GROUND_LEVELS 8
float4 _GroundFrom[GROUND_LEVELS];       // xy: the map's corner within its first page, m, zw: that page's number: the pages lie in the world (GroundBake.Anchor)
#define GROUND_TOP 4

float GroundTexel(int level) { return _GroundInfo.y * exp2(level); }

// The face's own two axes
float2 GroundPlane(int face, float3 p) { return face == GROUND_TOP ? p.xz : face < 2 ? p.zy : p.xy; }

static float gGroundCoarser = 0.0;   // levels coarser under water, where the ripples bend it
float _GroundAniso;                  // as the textures' own

// The level where a texel is a pixel, a little sharper
float GroundWant(int face)
{
    float lx = length(GroundPlane(face, gPx)), ly = length(GroundPlane(face, gPy));
    float texel = max(max(min(lx, ly), max(lx, ly) / _GroundAniso), 1e-4) * 0.78;
    return clamp(log2(texel / _GroundInfo.y) + _GroundInfo.z + gGroundCoarser, 0.0, GROUND_LEVELS - 1.0);
}

// 0: outside the map
uint GroundKey(int level, int face, float3 p)
{
    float3 c = floor((p + float3(_GroundFrom[level].x, 0.0, _GroundFrom[level].y)) / (GroundTexel(level) * 256.0));
    if (face == GROUND_TOP) c.y = 0.0;
    if (any(p.xz < 0.0) || c.y < 0.0 || c.x > 1023.0 || c.z > 1023.0 || c.y > 62.0) return 0u;
    uint2 lie = ((uint2)c.xz + (uint2)_GroundFrom[level].zw) & 1023u;
    return ((uint)level | ((uint)face << 3) | (lie.x << 6) | (lie.y << 16) | ((uint)c.y << 26)) + 1u;
}

bool GroundPage(int level, int face, float3 p, out float2 uv, out float age)
{
    uv = 0.0; age = 1.0;
    uint key = GroundKey(level, face, p);
    if (key == 0u) return false;
    uint at = (key * 2654435761u) >> 19;   // of 8192
    [loop] for (uint k = 0u; k < 16u; k++)
    {
        uint2 e = _GroundPages[(at + k) & 8191u];
        if (e.x == 0u) return false;
        if (e.x == key)
        {
            float2 q = frac(GroundPlane(face, p + float3(_GroundFrom[level].x, 0.0, _GroundFrom[level].y)) / (GroundTexel(level) * 256.0));
            uint page = e.y & 2047u;
            age = saturate((float)(((uint)_GroundNow - (e.y >> 11)) & 0x1FFFFFu) / 16.0);   // a quarter of a second
            uv = (float2(page & 31u, page >> 5) * 256.0 + 4.0 + q * 248.0) * _GroundTall;
            return true;
        }
    }
    return false;
}

// The land at p by one face: the one level it wants; a page on its way — the next coarser there happens to be. A page has its
// own half-size copy (mip 1), so between two levels nothing of the neighbour is needed. False: none at all
static float gGroundGrown = 1.0;   // under 1: a page just baked with no coarser one of its face; a wall's then comes up out of the top's
bool GroundTap(int face, float3 p, out half4 a, out half4 b, out int shown)
{
    a = b = 0.0h; shown = -1;
    float2 uv = 0.0;
    float age = 1.0;
    int first = (int)GroundWant(face);
    // a wall only by its own level: in a coarser cube another wall may stand before it (GroundOpen); till it comes, the top's
    int last = face == GROUND_TOP ? GROUND_LEVELS - 1 : first;
    [loop] for (int level = first; level <= last; level++)
        if (GroundPage(level, face, p, uv, age)) { shown = level; break; }
    if (shown < 0) return false;
    float2 dx = GroundPlane(face, gPx), dy = GroundPlane(face, gPy);
    float2 s = 0.78 * 248.0 / (GroundTexel(shown) * 256.0) * _GroundTall;   // 0.78 as in GroundWant: mip 1 just where the next level begins
    a = _GroundA.SampleGrad(sampler_GroundA, uv, dx * s, dy * s);
    b = _GroundB.SampleGrad(sampler_GroundA, uv, dx * s, dy * s);
    // toward a neighbour that is not there yet the page goes over into the coarser one, so no square shows its edge
    [branch] if (_GroundBusy > 0.0 && shown < GROUND_LEVELS - 1)
    {
        float cube = GroundTexel(shown) * 256.0;
        float2 q = frac(GroundPlane(face, p) / cube), off = 0.5 - abs(q - 0.5);
        [unroll] for (int k = 0; k < 2; k++)
            [branch] if (off[k] < 0.25)
            {
                float go = (q[k] < 0.5 ? -1.0 : 1.0) * (off[k] + 0.01) * cube, ageBeside;
                float3 beside = p;
                if (k == 1) { if (face == GROUND_TOP) beside.z += go; else beside.y += go; }
                else { if (face < 2) beside.z += go; else beside.x += go; }
                float2 uvBeside;
                if (!GroundPage(shown, face, beside, uvBeside, ageBeside)) ageBeside = 0.0;
                age = min(age, lerp(1.0, lerp(smoothstep(0.0, 0.25, off[k]), 1.0, ageBeside), _GroundBusy));
            }
    }
    // just baked: it comes up out of the coarser one it stands in for, not at once (a turned view blinked page by page)
    [branch] if (age < 1.0 && shown < GROUND_LEVELS - 1)
    {
        int under = -1;
        float ageUnder;
        [loop] for (int next = shown + 1; next < GROUND_LEVELS && face == GROUND_TOP; next++)
            if (GroundPage(next, face, p, uv, ageUnder)) { under = next; break; }
        [branch] if (under > 0)
        {
            s = 0.78 * 248.0 / (GroundTexel(under) * 256.0) * _GroundTall;
            a = lerp(_GroundA.SampleGrad(sampler_GroundA, uv, dx * s, dy * s), a, (half)age);
            b = lerp(_GroundB.SampleGrad(sampler_GroundA, uv, dx * s, dy * s), b, (half)age);
        }
        else gGroundGrown = min(gGroundGrown, age);
    }
    return true;
}

// How much of the ground here is a wall (side), and how much of that looks along x; the faces
void GroundFaces(float3 positionOS, out float3 p, out half side, out half alongX, out int faceX, out int faceZ)
{
    float2 uv = positionOS.xz * _ControlUV.xy, nb = float2(0.0, 0.0);
    [branch] if (_LandNrmOn > 0.5) nb = SAMPLE_TEXTURE2D_LOD(_LandNrm, sampler_LandNrm, uv, 0).rg * 2.0 - 1.0;
    side = (half)smoothstep(0.82, 0.72, sqrt(saturate(1.0 - dot(nb, nb))));
    alongX = (half)smoothstep(0.4, 0.6, abs(nb.x) / max(abs(nb.x) + abs(nb.y), 1e-4));
    faceX = nb.x > 0.0 ? 0 : 1;
    faceZ = nb.y > 0.0 ? 2 : 3;
    p = float3(positionOS.x, TrueHeightOS(positionOS.xz, positionOS.y), positionOS.z);   // the mesh far away is metres off the true shape
}

// 1: nothing stands before the wall at p within its page's cube. A page has only the outermost wall; the one behind it (a gully
// seen from above) is read from the top's
half GroundOpen(int face, float3 p)
{
    float cube = GroundTexel((int)GroundWant(face)) * 256.0;
    float2 way = face == 0 ? float2(1, 0) : face == 1 ? float2(-1, 0) : face == 2 ? float2(0, 1) : float2(0, -1);
    float at = frac(dot(p.xz, abs(way)) / cube);
    float room = (way.x + way.y > 0.0 ? 1.0 - at : at) * cube, high = -1e4;
    [unroll] for (int k = 1; k <= 6; k++) high = max(high, TrueHeightOS(p.xz + way * room * (k * k / 36.0), -1e4));
    return (half)smoothstep(-0.3, 0.0, p.y - high);   // 1 with nothing higher: at the cube's very edge the samples are p itself
}

float3 GroundNormal(float2 xz)
{
    half2 nb = SAMPLE_TEXTURE2D_GRAD(_LandNrm, sampler_LandNrm, xz * _ControlUV.xy, gPx.xz * _ControlUV.xy, gPy.xz * _ControlUV.xy).rg * 2.0h - 1.0h;
    return normalize(float3(nb.x, sqrt(saturate(1.0 - dot(nb, nb))), nb.y));
}

// The trees' picture where there are no trees (_WoodsPicture), as in Land; the weights come from the map again, a page has none.
// green: how much of the ground is not sand
Woods GroundWoods(float2 xz, float2 worldXZ, half cover, half facing, out half green)
{
    float2 at = xz + _LandWorld.xz;
    float2 warp = float2(ValueNoise(at / 45.0), ValueNoise(at / 45.0 + 17.3)) * _BorderWarp.x
                + float2(ValueNoise(at / 11.0 + 5.1), ValueNoise(at / 11.0 + 41.7)) * _BorderWarp.y;
    float2 uv = (xz + warp) * _ControlUV.xy, dx = gPx.xz * _ControlUV.xy, dy = gPy.xz * _ControlUV.xy;
    half4 a = SAMPLE_TEXTURE2D_ARRAY_GRAD(_ControlArr, sampler_ControlArr, uv, 0, dx, dy);
    half4 c = SAMPLE_TEXTURE2D_ARRAY_GRAD(_ControlArr, sampler_ControlArr, uv, 2, dx, dy);
    half4 d = SAMPLE_TEXTURE2D_ARRAY_GRAD(_ControlArr, sampler_ControlArr, uv, 3, dx, dy);
    green = saturate((a.g + a.b + d.a) * 1.5h);
    half stand = saturate(cover * 1.1h);
    Woods woods = WoodsAt(worldXZ, gPx.xz, gPy.xz, half3(stand * green, 0.0h, stand * saturate(a.r + c.b + c.a)), facing);
    woods.covered = saturate(woods.covered * 1.15h);
    return woods;
}

// The user, 2026-12-30: no fine ground under the trees, it is hardly seen there: four times coarser where the wood is thick, but not close by.
// The same for what is asked (GroundNeed) and what is read (GroundBaked). cover: IslandFlora's, thinned as the trees are
float GroundUnderWood(half cover, float way) { return 2.0 * smoothstep(0.4, 0.75, cover) * smoothstep(60.0, 180.0, way); }

// The feedback: the key of one of the pages this pixel reads, by a throw of dice; over a few frames all of them come up
uint GroundNeed(float3 positionOS, float2 pixel, float turn)
{
    float3 p; half side, alongX; int faceX, faceZ;
    GroundFaces(positionOS, p, side, alongX, faceX, faceZ);
    float3 pWS = LandToWorld(p);
    if (SeabedHiddenAt(pWS, 1.0)) return 0u;
    half easy = (half)SeabedEasy(pWS.y);
    gGroundCoarser = easy * 0.7 + GroundUnderWood(SAMPLE_TEXTURE2D_LOD(_AOTex, sampler_AOTex, p.xz * _ControlUV.xy, 0).b * (1.0h - (half)_WoodsThin), distance(pWS, _WorldSpaceCameraPos));
    side *= 1.0h - easy;
    half pictured = WoodsPictured(pWS.xz);
    [branch] if (pictured > 0.97h)   // under the woods' picture no page is read
    {
        half cover = SAMPLE_TEXTURE2D_GRAD(_AOTex, sampler_AOTex, p.xz * _ControlUV.xy, gPx.xz * _ControlUV.xy, gPy.xz * _ControlUV.xy).b, green;
        [branch] if (cover > 0.01h && GroundWoods(p.xz, pWS.xz, cover, (half)saturate(dot(GroundNormal(p.xz), normalize(_WorldSpaceCameraPos - pWS))), green).covered >= 0.97h) return 0u;
    }
    float2 dice = frac(sin(dot(pixel, float2(12.9898, 78.233)) + turn * float2(7.13, 3.71)) * float2(43758.5453, 22578.1459));
    int face = GROUND_TOP;
    if (side > 0.003h && (side > 0.997h || dice.x < 0.5))
    {
        face = alongX > 0.997h || (alongX > 0.003h && dice.y < 0.5) ? faceX : faceZ;
        half open = GroundOpen(face, p);
        if (open < 0.003h || (open < 0.997h && frac(dice.x * 7.0) < 0.5)) face = GROUND_TOP;
    }
    return GroundKey((int)GroundWant(face), face, p);
}

// #351: the wood's own shade on the ground, by the map of its density. It falls away from the sun as far as the crowns are
// high: a low sun lays it over the beach. In the wood as dark as before (GroundDark, chosen by eye);
// outside darker, a number of its own, and from 90-130 m on: a tree stops casting by its own distance (157 m), and the beach
// before it is nearer. 1 lit
half WoodSun(float2 xz, half own, float viewDist)
{
    [branch] if (_WoodsPicture > 0.5) return 1.0h - smoothstep(0.1h, 0.75h, own) * (half)_FloraShade.w;
    float2 off = _MainLightPosition.xz / max(_MainLightPosition.y, 0.12);
    float wide = max(viewDist * 0.002, 5.0 * length(off)) * _ControlUV.x;   // the three reads run into one another
    float2 gx = float2(wide, 0.0), gy = float2(0.0, wide);
    half cover = (SAMPLE_TEXTURE2D_GRAD(_AOTex, sampler_AOTex, (xz + off * 8.0) * _ControlUV.xy, gx, gy).b
                + SAMPLE_TEXTURE2D_GRAD(_AOTex, sampler_AOTex, (xz + off * 18.0) * _ControlUV.xy, gx, gy).b
                + SAMPLE_TEXTURE2D_GRAD(_AOTex, sampler_AOTex, (xz + off * 28.0) * _ControlUV.xy, gx, gy).b) / 3.0h * (1.0h - (half)_WoodsThin);
    half beyond = (half)smoothstep(90.0, 130.0, viewDist) * (1.0h - smoothstep(0.1h, 0.75h, own)), shade = smoothstep(0.1h, 0.75h, cover);
    gWoodCast = 1.0h - shade * beyond * 0.8h;
    return 1.0h - shade * (half)_FloraShade.w * (1.0h - beyond);
}

// bake: the surface alone as it looks from bakeDist m, into bakedA and bakedB (GroundBaked), no light. gPx, gPy: set first
half4 Land(Varyings i, const bool bake, float bakeDist, out half4 bakedA, out half4 bakedB)
{
    bakedA = bakedB = 0.0h;
    // --- the three strongest layers here ---
    // The weights are read a little off the pixel, the offset a warped noise (≈ ±16 m over 45 m, ±5 m over
    // 11 m): the borders between layers run ragged instead of along the smooth contours of the 11 m weight
    // grid (first build of the shader: sharp round blobs)
    // #354: the map's textures are read by the map's own coordinates (positionOS), every pattern by the world's (at)
    float2 pxz = i.positionOS.xz;
    float3 at = i.positionOS + _LandWorld.xyz;
    float2 warp = 0.0;
    [branch] if (!BENCH_OFF(1024u)) warp = float2(ValueNoise(at.xz / 45.0), ValueNoise(at.xz / 45.0 + 17.3)) * _BorderWarp.x
                + float2(ValueNoise(at.xz / 11.0 + 5.1), ValueNoise(at.xz / 11.0 + 41.7)) * _BorderWarp.y;
    float2 cuv = (pxz + warp) * _ControlUV.xy;
    float2 udx = gPx.xz * _ControlUV.xy, udy = gPy.xz * _ControlUV.xy;
    float2 cdx = bake ? udx : ddx(cuv), cdy = bake ? udy : ddy(cuv);
    float w[TERRAIN_MAX_LAYERS];
    [unroll] for (int s = 0; s < TERRAIN_SLICES; s++)
    {
        float4 c = SAMPLE_TEXTURE2D_ARRAY_GRAD(_ControlArr, sampler_ControlArr, cuv, s, cdx, cdy);
        w[4 * s] = c.r; w[4 * s + 1] = c.g; w[4 * s + 2] = c.b; w[4 * s + 3] = c.a;
    }
    // The wet sand at the waterline, from this pixel's own height (2026-12-09, the user: a "chocolate bar" of
    // squares on the wet sand — the band came from the 13.7 m weight texels): white and golden sand turn to
    // the wet layer from _Wet.x m above the sea down to 0.4 m under it; black sand is dark already.
    // M19.12 (the user: "the wet sand only by the water"): and only within _Wet.w m of the shore — low flats
    // inland, under 1.2 m but far from the sea, were wet all over
    // M19.18 (the user: the land flickered while the camera turned, worst at a low sun): the normal from
    // the full heightmap (IslandMap.Normals), not the LOD mesh's vertex normal that jumped with the LOD
    float3 Ng = normalize(i.normalWS);
    [branch] if (_LandNrmOn > 0.5)
    {
        half2 nb = SAMPLE_TEXTURE2D_GRAD(_LandNrm, sampler_LandNrm, i.positionOS.xz * _ControlUV.xy, udx, udy).rg * 2.0h - 1.0h;
        Ng = normalize(float3(nb.x, sqrt(saturate(1.0 - dot(nb, nb))), nb.y));
    }
    float y = i.positionWS.y;
    {
        float2 wuv = ((i.positionWS.xz - _IslandMapParams.xy) * _IslandMapParams.z + 0.5) / max(_IslandMapParams.w, 1.0);
        float shoreDist = _IslandMapParams.w > 0.5 ? SAMPLE_TEXTURE2D_LOD(_IslandMapTex, sampler_IslandMapTex, wuv, 0).y : 0.0;
        float inland = max(0.0, -shoreDist);
        float wet = saturate((_Wet.x - y) / max(_Wet.y, 0.01)) * saturate((y + 0.4) / 0.4) * _Wet.z
                  * saturate(1.0 - (inland - _Wet.w) / max(_Wet.w * 0.6, 1.0));
        float take = (w[0] + w[11]) * wet;
        w[0] *= 1.0 - wet; w[11] *= 1.0 - wet; w[13] += take;
    }
    // M19.15 (CLAUDE.md: no stone textures on the beach or in the surf; the user saw a strip of cobbles at the
    // waterline): the sea floor's pebbles and rock (8, 9) only deeper than 1 m, fully from 2 m — above, they
    // turn to the beach's own sand (the strongest of white, black, golden here)
    {
        float keep = saturate((-y - 1.0) / 1.0);
        float moved = (w[8] + w[9]) * (1.0 - keep);
        w[8] *= keep; w[9] *= keep;
        uint sl = w[10] > w[0] && w[10] >= w[11] ? 10u : (w[11] > w[0] ? 11u : 0u);
        [unroll] for (int q = 0; q < TERRAIN_MAX_LAYERS; q++) w[q] += (uint)q == sl ? moved : 0.0;
    }
    // Walls too steep for sand (M19.12; the user's sea stack, half its wall golden sand): a stack or a cliff
    // narrower than a few 13.7 m weight texels takes the beach's and the sea floor's layers up its sides. On
    // ground steeper than ≈ 40° (fully from ≈ 52°) sand, wet sand and the sea-floor layers turn to the
    // island's rock (AO texture G), under water to the algae-grown rock
    {
        // M19.15 (the user: rock smudges on the beaches): never at the beach — below 0.5 m (the beach's steep berm
        // at the waterline, the surf, the shallows) the soft layers stay, fully rock only from 2.5 m up
        float steep = saturate((0.77 - Ng.y) / 0.16) * saturate((y - 0.5) / 2.0);
        [branch] if (steep > 0.001)
        {
            float kind = SAMPLE_TEXTURE2D_GRAD(_AOTex, sampler_AOTex, i.positionOS.xz * _ControlUV.xy, udx, udy).g;
            uint rockL = (kind < 0.25 ? 3u : (kind < 0.75 ? 6u : 7u));
            float moved = 0.0;
            [unroll] for (int q = 0; q < TERRAIN_MAX_LAYERS; q++)
            {
                bool soft = q == 0 || q == 4 || q == 5 || q == 8 || q == 10 || q == 11 || q == 12 || q == 13 || q == 14;
                float m = soft && (uint)q != rockL ? w[q] * steep : 0.0;
                moved += m; w[q] -= m;
            }
            [unroll] for (int r = 0; r < TERRAIN_MAX_LAYERS; r++) w[r] += (uint)r == rockL ? moved : 0.0;
        }
    }
    // M19.16 (the user: the walls read as smooth slopes with stone objects stuck in; the references: green on
    // every ledge, bare rock only on the steep faces): where the rock's own relief (TerrainDetail ledges and
    // plates) is a bench, flatter than ≈ 37°, the rock gives way to grass and light undergrowth — per pixel,
    // from the terrain's normal; the 13.7 m weight texels cannot hold a 5 m bench. Not every bench (a slow
    // noise) and not at the beach
    {
        float rockW = w[3] + w[6] + w[7];
        [branch] if (rockW > 0.02 && y > 3.0 && !BENCH_OFF(64u))
        {
            float flat = saturate((Ng.y - _Ledge.y) / max(_Ledge.z, 1e-3));
            float patchy = saturate(0.5 + _Ledge.w * ValueNoise(at.xz / 23.0 + 7.7) + 0.35 * ValueNoise(at.xz / 7.0 + 2.3));
            float k = flat * patchy * _Ledge.x;
            float g = rockW * k;
            w[3] *= 1.0 - k; w[6] *= 1.0 - k; w[7] *= 1.0 - k;
            w[1] += g * 0.55; w[15] += g * 0.45;
        }
    }
    uint i0 = 0, i1 = 0, i2 = 0;
    float w0 = -1, w1 = -1, w2 = -1;
    [unroll] for (int l = 0; l < TERRAIN_MAX_LAYERS; l++)
    {
        float v = w[l];
        // branch-free (an if / else-if chain here made fxc emit a read of an unwritten register)
        bool g0 = v > w0, g1 = v > w1, g2 = v > w2;
        w2 = g1 ? w1 : (g2 ? v : w2); i2 = g1 ? i1 : (g2 ? (uint)l : i2);
        w1 = g0 ? w0 : (g1 ? v : w1); i1 = g0 ? i0 : (g1 ? (uint)l : i1);
        w0 = g0 ? v : w0;             i0 = g0 ? (uint)l : i0;
    }
    w1 = max(w1, 0.0); w2 = max(w2, 0.0);
    float viewDist = bake ? bakeDist : distance(i.positionWS, GetCameraPositionWS());
    // 2026-12-10 (PLAN_Perf, the user: "from 600 m"): far away the third layer fades out smoothly over
    // 600–900 m (its share is small and its detail is under a pixel there), and the projections on the walls
    // below sharpen: every pixel then reads 2 layers in 1–2 projections instead of up to 3 in 3
    float farCut = _FarCut.y > _FarCut.x ? smoothstep(_FarCut.x, _FarCut.y, viewDist) : 0.0;
    w2 *= 1.0 - farCut;
    // #116 (2026-12-13): a weak third layer is not read at all — under _FarCut.z of the share it is gone, up to
    // twice that it fades in (no seam). Bench by the island: −2.5 ms; the look the same (the user's check)
    [branch] if (_FarCut.z > 0.0)
    {
        float c = _FarCut.z;
        w2 *= smoothstep(c, 2.0 * c, w2 / max(w0 + w1 + w2, 1e-4));
    }
    if (BENCH_OFF(2u)) w2 = 0.0;
    float sum = max(w0 + w1 + w2, 1e-4);
    w0 /= sum; w1 /= sum; w2 /= sum;

    float2 xz = i.positionOS.xz;
    float far = BENCH_OFF(8u) ? 0.0 : smoothstep(40.0, 300.0, viewDist);
    float near = BENCH_OFF(32u) ? 0.0 : 1.0 - smoothstep(_DetailNormal.y * 0.4, _DetailNormal.y, viewDist);
    float3 N = Ng;

    // Projections (PLAN_TerrainAAA.md 1.5): from above on gentle ground; on steep walls (karst towers, cliffs,
    // MECHANICS.md M19.7) from the side, along x and along z weighted by the wall's facing — a planar map
    // from above smeared the texture down a wall into streaks. Between 41° and 57° both blend
    float side = BENCH_OFF(1u) ? 0.0 : saturate((0.75 - N.y) / 0.2);
    // #116 (2026-12-13): far away the walls from above only — from _FarCut.w / 2 to _FarCut.w m they fade out.
    // −0.6 / −1.8 / −1.5 ms by the shore / mid / far; the walls' white specks far away (#129) go with them
    [branch] if (_FarCut.w > 0.0) side *= 1.0 - smoothstep(_FarCut.w * 0.5, _FarCut.w, viewDist);
    float2 wsXZ = pow(abs(N.xz), 4.0);
    wsXZ /= max(wsXZ.x + wsXZ.y, 1e-5);
    {
        float c = 0.12 * farCut;   // a weight under c goes to 0, the rest stretches: continuous, no pop
        side = saturate((side - c) / (1.0 - 2.0 * c));
        wsXZ = saturate((wsXZ - c) / (1.0 - 2.0 * c));
        wsXZ /= max(wsXZ.x + wsXZ.y, 1e-5);
    }
    float wTop = 1.0 - side, wX = side * wsXZ.x, wZ = side * wsXZ.y;
    // biplanar (#116, 2026-12-13): the weakest of the three projections is taken out, the other two renormalised —
    // at most two projections a pixel, not three. Screenshots the same as triplanar (the user)
    {
        float m = min(wTop, min(wX, wZ));
        wTop -= m; wX -= m; wZ -= m;
        float sw = max(wTop + wX + wZ, 1e-4);
        wTop /= sw; wX /= sw; wZ /= sw;
    }
    half3 albedo = 0, nWS = 0; half smooth = 0;
    // derivatives outside the branches (undefined inside them)
    gAltXZ = at.xz;
    gAltY = at.y;
    gSide = side;
    // the baked AO texture: r AO, g rock kind, b the crowns' cover, a moisture (IslandMap.AmbientOcclusion)
    half4 aoS = SAMPLE_TEXTURE2D_GRAD(_AOTex, sampler_AOTex, xz * _ControlUV.xy, udx, udy);
    aoS.b *= 1.0h - (half)_WoodsThin;
    // The forest density "none" (the user: "a texture where there is no wood, not a bare island"): the crowns' picture
    // where the trees would stand, by the map of their crowns. The ground they hide is not worked out: it is the
    // dearest thing in the frame. The shrubs of the glades are drawn as ever
    float3 V = normalize(GetCameraPositionWS() - i.positionWS);
    float2 woodDx = gPx.xz, woodDy = gPy.xz;
    Woods woods = (Woods)0;
    half woodFacing = (half)saturate(dot(Ng, V));
    half pictured = bake ? 0.0h : WoodsPictured(i.positionWS.xz);
    [branch] if (pictured > 0.004h && aoS.b > 0.01h)
    {
        float all = 1e-4;
        [unroll] for (int a = 0; a < TERRAIN_MAX_LAYERS; a++) all += w[a];
        half green = (half)saturate((w[1] + w[2] + w[15]) / all * 1.5), sandy = (half)saturate((w[0] + w[10] + w[11]) / all);
        half stand = saturate(aoS.b * 1.1h);
        woods = WoodsAt(i.positionWS.xz, woodDx, woodDy, half3(stand * green, 0.0h, stand * sandy), woodFacing);
        woods.covered = saturate(woods.covered * 1.15h) * pictured;
    }
    bool bare = woods.covered < 0.97h;
    if (!bare) nWS = (half3)Ng;   // the pixels beside it take its slope too
    gForeign = 0.0;
    [branch] if (bare && _Foreign.x > 0.0 && (RockForeignSlice(i0) != 0xFFFFu || RockForeignSlice(i1) != 0xFFFFu || RockForeignSlice(i2) != 0xFFFFu))
        gForeign = RockForeignShare(float3(at.x, TrueHeightOS(xz, i.positionOS.y) + _LandWorld.y, at.z)) * _Foreign.x * (0.45 + 0.55 * side);
    gPom = BENCH_OFF(32u) ? 0.0 : 1.0 - smoothstep(_Parallax.y * 0.5, _Parallax.y, viewDist);
    float2 dxT = gPx.xz, dyT = gPy.xz, dxX = gPx.zy, dyX = gPy.zy, dxZ = gPx.xy, dyZ = gPy.xy;
    [branch] if (bare && wTop > 0.02)
    {
        half3 a; half sm; half3 nt;
        gParDir = V.xz / max(dot(V, N), 0.25);
        LayersAt(at.xz, dxT, dyT, i0, i1, i2, w0, w1, w2, far, near, a, sm, nt);
        float3 T = normalize(cross(N, float3(0, 0, 1)));   // u along +x, v along +z
        float3 B = cross(T, N);
        albedo += a * wTop; smooth += sm * wTop; nWS += (T * nt.x + B * nt.y + N * nt.z) * wTop;
    }
    [branch] if (bare && wX > 0.02)   // a wall facing ±x: u along z, v up
    {
        half3 a; half sm; half3 nt;
        gParDir = V.zy / max(abs(V.x), 0.25);
        LayersAt(at.zy, dxX, dyX, i0, i1, i2, w0, w1, w2, far, near, a, sm, nt);
        float3 T = normalize(float3(0, 0, 1) - N * N.z), B = normalize(float3(0, 1, 0) - N * N.y);
        albedo += a * wX; smooth += sm * wX; nWS += (T * nt.x + B * nt.y + N * nt.z) * wX;
    }
    [branch] if (bare && wZ > 0.02)   // a wall facing ±z: u along x, v up
    {
        half3 a; half sm; half3 nt;
        gParDir = V.xy / max(abs(V.z), 0.25);
        LayersAt(at.xy, dxZ, dyZ, i0, i1, i2, w0, w1, w2, far, near, a, sm, nt);
        float3 T = normalize(float3(1, 0, 0) - N * N.x), B = normalize(float3(0, 1, 0) - N * N.y);
        albedo += a * wZ; smooth += sm * wZ; nWS += (T * nt.x + B * nt.y + N * nt.z) * wZ;
    }
    float wAll = max(wTop * (wTop > 0.02) + wX * (wX > 0.02) + wZ * (wZ > 0.02), 1e-4);
    albedo /= wAll; smooth /= wAll;
    // #295: under closed crowns the floor stays dark — the drifts of dry leaves and the dry tint below only
    // in the open (they lit the ground between the trees like a lawn)
    // (× 1.8: the crowns' discs cover ≈ half of a wood at its density — a wood is shade all through, gaps too)
    half crownShade = saturate(aoS.b);   // #295: × 1.8 dropped — at 3 × the trees the crowns cover the ground themselves; the user: «too dark under the trees»
    [branch] if (_WoodsPicture > 0.5) crownShade *= (half)saturate((w[1] + w[2] + w[15]) * 1.5);   // no palms, no shade of theirs on the sand
    half openSky = 1.0h - 0.8h * crownShade;
    // M19.17 (the user: the forest floor "very saturated and too patterned from above"): drifts of dry leaves and
    // bare earth over it, ≈ 6–15 m patches of a brown version of the same texture (its grain stays), so the
    // ferns' tile no longer repeats over whole slopes
    {
        float fs = (i0 == 2u ? w0 : 0.0) + (i1 == 2u ? w1 : 0.0) + (i2 == 2u ? w2 : 0.0);
        [branch] if (fs > 0.02 && _ForestFloor.x > 0.0 && !BENCH_OFF(64u))
        {
            float n = 0.6 * ValueNoise(at.xz / 13.0 + 31.7) + 0.4 * ValueNoise(at.xz / 4.7 + 8.9);
            half lum = dot(albedo, half3(0.3h, 0.59h, 0.11h));
            half3 dry = lum * half3(1.55h, 1.05h, 0.6h);
            albedo = lerp(albedo, dry, (half)(fs * saturate(n * 1.6 + 0.1) * _ForestFloor.x) * openSky);
        }
    }
    // M19.16 (the user: the rock stands out of the green — one flat dark tone): weather streaks down rock walls,
    // lighter and darker bands ≈ 2–6 m wide running down the face ≈ 30 m, as rain stains real cliffs
    {
        float rockShare = ((i0 == 3u || i0 == 6u || i0 == 7u) ? w0 : 0.0) + ((i1 == 3u || i1 == 6u || i1 == 7u) ? w1 : 0.0)
                        + ((i2 == 3u || i2 == 6u || i2 == 7u) ? w2 : 0.0);
        float sk = side * rockShare * _Streaks.x;
        [branch] if (sk > 0.002 && !BENCH_OFF(64u))
        {
            float along = wsXZ.x * at.z + wsXZ.y * at.x;
            float st = 0.65 * ValueNoise(float2(along / 4.5, y / 32.0 + 3.1)) + 0.35 * ValueNoise(float2(along / 1.7 + 9.2, y / 11.0));
            albedo *= (half)(1.0 + sk * st);
        }
    }

    SurfaceData sd = (SurfaceData)0;
    sd.albedo = albedo;
    // macro variation (1.4): two slow noises (≈ 600 m and 170 m) — the land brighter / darker by up to ±20 %
    // and a little drier (warmer) or lusher (cooler) in broad patches, so no two hillsides are the same tone
    [branch] if (!BENCH_OFF(64u))
    {
        float m1 = ValueNoise(at.xz / 600.0 + 3.7), m2 = ValueNoise(at.xz / 170.0 + 11.1), m3 = ValueNoise(at.xz / 420.0 + 23.9);
        sd.albedo *= 1.0 + _MacroVar.x * (0.65 * m1 + 0.35 * m2);
        sd.albedo *= lerp(half3(1, 1, 1), half3(1.07, 1.0, 0.86), saturate(m3) * _MacroVar.y);
        sd.albedo *= lerp(half3(1, 1, 1), half3(0.92, 1.02, 0.95), saturate(-m3) * _MacroVar.y);
    }
    float wSum = 0;
    [unroll] for (int q = 0; q < TERRAIN_MAX_LAYERS; q++) wSum += w[q];
    // Sub-biomes (MECHANICS.md M19.29): the AO texture's alpha is how wet the ground is (IslandMap: the
    // windward side and the cloudy tops wet, the lee dry, each island its own climate, wetter along the
    // river courses). Green ground (grass, forest floor, litter) turns to straw where it is dry and to a
    // dark lush green where it is wet; the border is broken by a 60 m noise so it is not a smooth gradient
    float ecoM = aoS.a;
    [branch] if (!BENCH_OFF(64u)) ecoM += 0.16 * (ValueNoise(at.xz / 60.0 + 41.3) - 0.5) * _Eco.x;
    float ecoDry = saturate((0.5 - ecoM) * 2.4) * _Eco.x, ecoWet = saturate((ecoM - 0.5) * 2.4) * _Eco.x;
    {
        float greenW = saturate((w[1] + w[2] + w[15]) / max(wSum, 1e-4));
        sd.albedo *= lerp(half3(1, 1, 1), half3(1.42, 1.12, 0.6), (half)(ecoDry * greenW) * openSky);
        sd.albedo *= lerp(half3(1, 1, 1), half3(0.74, 0.9, 0.78), (half)(ecoWet * greenW));
        // the hue of the scanned trees' leaves at the same brightness
        sd.albedo = lerp(sd.albedo, dot(sd.albedo, half3(0.2126h, 0.7152h, 0.0722h)) * half3(0.68h, 1.14h, 0.42h), (half)(greenW * _GroundTone));
    }
    // Forest from afar (v11, PLAN_MapGen next step 3, PLAN_TerrainAAA 7.1; MECHANICS.md M19.9): from 250 m out
    // to 900 m the forest floor gives way to a canopy seen from above — dark olive crowns (the references,
    // sRGB ≈ 71/94/55, darker in the gaps), lumpy at ≈ 9 and 3.5 m, lit by their own bumps. The tree models
    // stand there too (IslandFlora.WoodsFrom); this fills the gaps between them, so a wooded hill reads as one
    // mass of crowns instead of trees on a lawn.
    float forestW = saturate((w[2] + w[15]) / max(wSum, 1e-4) * 1.25);
    // M19.29: dry woods are open — no closed canopy over them from afar, and what there is is olive
    float canopyWhole = forestW * (1.0 - side) * _Canopy.x * (1.0 - 0.2 * ecoDry * _Eco.y);   // #333: 0.7 → 0.2, the dry woods are thicker now
    float canopy = bake ? 0.0 : smoothstep(250.0, 900.0, viewDist) * canopyWhole;   // a page keeps the whole of it: GroundCanopy
    if (BENCH_OFF(128u)) canopy = 0.0;
    [branch] if (canopy > 0.001)
    {
        float2 cp = at.xz + 13.7;
        float l1 = ValueNoise(cp / 9.0), l2 = ValueNoise(cp / 3.5 + 5.3);
        float lump = 0.6 * l1 + 0.4 * l2;
        half3 crown = lerp(half3(0.072h, 0.105h, 0.058h), half3(0.045h, 0.070h, 0.025h), (half)_GroundTone) * (half)(0.75 + 0.45 * lump);
        crown *= lerp(half3(1, 1, 1), half3(1.5, 1.22, 0.8), (half)(ecoDry * _Eco.y));
        crown *= lerp(half3(1, 1, 1), half3(0.8, 0.92, 0.88), (half)(ecoWet * _Eco.y));
        sd.albedo = lerp(sd.albedo, crown, canopy);
        smooth = lerp(smooth, 0.04, canopy);
        nWS = normalize(nWS) + (half3)(CrownBumps(cp) * canopy);
    }
    // #333 (the user: "the glades are still mint"; the far islands' picture is the pattern): less blue and red
    sd.albedo *= lerp(half3(1, 1, 1), (half3)_GladeTint.rgb, (half)saturate((w[1] + w[2] + w[15]) / max(wSum, 1e-4)));
    // Baked AO (IslandMap.AmbientOcclusion; PLAN_TerrainAAA 7.4, MECHANICS.md M19.11): valleys and the feet of
    // walls darker, also in the colour, so they read under an overcast sky too
    half ao = aoS.r;
    sd.albedo *= lerp(1.0h, ao, (half)_AOStrength.y);
    sd.smoothness = smooth;
    sd.occlusion = lerp(1.0h, ao, (half)_AOStrength.x);
    // M19.24 (PLAN_TerrainAAA 9.6): under the crowns (AO texture B: their cover, IslandMap.AmbientOcclusion) the
    // sky is hidden — less ambient, a little darker colour, everywhere; the sun in dappled patches (≈ 3 m) only
    // beyond the real shadows' reach (trees cast their own nearer), not where the canopy texture is drawn
    {
        half cover = crownShade * (half)(1.0 - canopy);
        half dull = (half)(saturate(w[1] / max(wSum, 1e-4)) * _GrassDull) * (1.0h - cover);
        sd.albedo = lerp(sd.albedo, dot(sd.albedo, half3(0.2126h, 0.7152h, 0.0722h)) * half3(0.78h, 0.9h, 0.36h), dull);
        sd.occlusion *= 1.0h - cover * (half)_CanopyShade.x;
        // #333 (photographs of Praslin, Dominica): under the crowns litter and earth, not grass — the ground's own
        // light and dark kept, its colour brown
        half soil = cover * (half)(saturate((w[1] + w[2] + w[15]) / max(wSum, 1e-4)) * _ForestSoil);
        sd.albedo = lerp(sd.albedo, dot(sd.albedo, half3(0.2126h, 0.7152h, 0.0722h)) * half3(1.9h, 1.08h, 0.55h), soil);
        sd.albedo *= 1.0h - cover * (half)_CanopyShade.y;
        // (the user: one shadow for the whole wood, by the map of its density, not tree by tree): at every distance,
        // under the far canopy's colour too; a tree's own shadow nearer lies in it
        gSunShade = bake ? 1.0h : WoodSun(xz, crownShade, viewDist);
        // #333 (the user: spots for shadows to ≈ 500 m): where the trees' real shadows end the spots begin. Shifted
        // from the sun by the crown's lower and upper half, so a low sun draws them out
        half spotFade = (half)(_TreeSpot.x * smoothstep(0.0, 1.0, saturate((viewDist - _FloraShade.x) * _FloraShade.y))
                             * (1.0 - smoothstep(_TreeSpot.y * 0.7, _TreeSpot.y, viewDist)) * (_WoodsPicture > 0.5 ? 0.0 : 1.0));
        float2 sdx = udx, sdy = udy;
        if (BENCH_OFF(128u)) spotFade = 0.0h;
        [branch] if (spotFade > 0.01h)
        {
            float2 off = _MainLightPosition.xz / max(_MainLightPosition.y, 0.25);
            half spot = SAMPLE_TEXTURE2D_GRAD(_TreeSpots, sampler_AOTex, (xz + off * 5.0) * _ControlUV.xy, sdx, sdy).r
                      + SAMPLE_TEXTURE2D_GRAD(_TreeSpots, sampler_AOTex, (xz + off * 11.0) * _ControlUV.xy, sdx, sdy).r;
            gSunShade = min(gSunShade, 1.0h - spot * 0.5h * spotFade);   // the darker of the two, not both
        }
    }
    sd.alpha = 1.0h;
    if (bake)
    {
        half3 n = normalize(nWS);
        bakedA = half4(sd.albedo, sd.smoothness);
        bakedB = half4(sd.occlusion, n.z * 0.5h + 0.5h, saturate(canopyWhole), n.x * 0.5h + 0.5h);
        return 0.0h;
    }

    InputData d = (InputData)0;
    d.positionWS = i.positionWS;
    d.positionCS = i.positionCS;
    d.normalWS = normalize(nWS);
    // specular anti-aliasing (as ShipSurface, Kaplanyan & Hoffman 2016): no glittering pebbles far away
    {
        float3 dndx = ddx(d.normalWS), dndy = ddy(d.normalWS);
        float variance = 0.25 * (dot(dndx, dndx) + dot(dndy, dndy));
        float kernel = min(2.0 * variance, 0.18);
        float ar = PerceptualRoughnessToRoughness(1.0 - sd.smoothness);
        sd.smoothness = 1.0 - RoughnessToPerceptualRoughness(sqrt(saturate(ar * ar + kernel)));
    }
    d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
    d.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
    d.fogCoord = InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogFactor);
    d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
    d.bakedGI = SampleSH(d.normalWS);
    d.shadowMask = half4(1, 1, 1, 1);

    half4 color = 0.0h;
    [branch] if (BENCH_OFF(256u))
        color = half4(sd.albedo * (_MainLightColor.rgb * (half)saturate(dot(d.normalWS, _MainLightPosition.xyz)) + d.bakedGI) * sd.occlusion, 1.0h);
    else [branch] if (bare) color = TerrainFragmentPBR(d, sd);
    [branch] if (woods.covered > 0.0h)
    {
        half cloud = min(CloudShadow(i.positionWS), LandShade(i.positionWS));
        half3 wood = WoodsLit(woods, V, woodFacing, _MainLightColor.rgb * CloudGapTint(cloud) * (cloud * WoodsTone(i.positionWS).x), SampleSH((half3)(V * 0.2 + float3(0, 0.87, 0))) * WoodsTone(i.positionWS).y,
                              max(length(abs(woodDx) + abs(woodDy)), 0.01), 1.0h) * WoodsGrain(i.positionWS, gPx, gPy) * WoodsSide(i.positionWS, woodFacing, _MainLightPosition.y);
        color.rgb = lerp(color.rgb, wood, woods.covered);
    }
    color.rgb = LandFog(LandVapour(color.rgb, d.positionWS), d.viewDirectionWS, d.fogCoord);   // M19.18: greyer, thinner haze on the land (WeatherFog.hlsl)
    return half4(color.rgb, 1.0);
}

// The wood seen from afar, over the baked ground: as in Land, by the pixel's own distance (by the page's level the change came in
// steps along the pages, and far too near on ridges seen aslant; baked both ways, the pages were twice as many)
void GroundCanopy(float2 xz, half4 aoS, half canopy, inout SurfaceData sd, out float3 bumps)
{
    float ecoM = aoS.a + 0.16 * (ValueNoise(xz / 60.0 + 41.3) - 0.5) * _Eco.x;
    float ecoDry = saturate((0.5 - ecoM) * 2.4) * _Eco.x, ecoWet = saturate((ecoM - 0.5) * 2.4) * _Eco.x;
    float2 cp = xz + 13.7;
    float lump = 0.6 * ValueNoise(cp / 9.0) + 0.4 * ValueNoise(cp / 3.5 + 5.3);
    half3 crown = lerp(half3(0.072h, 0.105h, 0.058h), half3(0.045h, 0.070h, 0.025h), (half)_GroundTone) * (half)(0.75 + 0.45 * lump);
    crown *= lerp(half3(1, 1, 1), half3(1.5, 1.22, 0.8), (half)(ecoDry * _Eco.y));
    crown *= lerp(half3(1, 1, 1), half3(0.8, 0.92, 0.88), (half)(ecoWet * _Eco.y));
    crown *= (half3)_GladeTint.rgb * lerp(1.0h, aoS.r, (half)_AOStrength.y);
    sd.albedo = lerp(sd.albedo, crown, canopy);
    sd.smoothness = lerp(sd.smoothness, 0.04h, canopy);
    sd.occlusion = lerp(sd.occlusion, lerp(1.0h, aoS.r, (half)_AOStrength.x), canopy);
    bumps = CrownBumps(cp) * canopy;
}

#ifdef _LAND_MELTS
#define FAR_ROCK_SAMPLER sampler_AlbedoArr
#include "FarRock.hlsl"
float4 _FarStones[15];   // the rocks of the far islands by kinds, FarStone's five each (FarIslands)
// #379 (the user, 2026-12-30: between the sea and the cliffs first black, then yellow sand; then: let the far texture that stands for the rocks
// stay till they come). The land as the far model has it there, rock and light (FarIsland.shader, Lit). like: how much; none: 0
half3 LandLikeModel(float3 at, float3 dx, float3 dy, half land, half raised, out half like)
{
    like = (half)LandFormShare(at.xz);
    [branch] if (like < 0.004h || _LandFormAt.w <= 0.0) { like = 0.0h; return 0.0h; }
    float3 n, rock;
    int kind;
    float4 look = LandFormGround(at.xz, n, rock, kind);
    like *= (half)look.a * max(max(land, raised), (half)smoothstep(0.1, 0.4, rock.x));
    [branch] if (like < 0.004h) { like = 0.0h; return 0.0h; }
    FarStone s;
    kind = clamp(kind, 0, 2) * 5;
    s.tint = _FarStones[kind]; s.turn = _FarStones[kind + 1]; s.sides = _FarStones[kind + 2]; s.top = _FarStones[kind + 3]; s.look = _FarStones[kind + 4];
    float3 lie = at + float3(_SceneWorld.x, 0.0, _SceneWorld.z), stone = n, V = normalize(_WorldSpaceCameraPos - at);
    half specks = 1.0h, bare = (half)(rock.x * (1.0 - rock.y));
    half3 ground = (half3)look.rgb;
    [branch] if (bare > 0.01h) ground += RockHere(s, lie, dx, dy, stone, specks) * bare * (half)((0.85 + 0.3 * FarPatch(lie.xz / 210.0 + 7.3)) * _FarRockFace.z);
    [branch] if (rock.x * rock.y > 0.01) specks = lerp(specks, lerp(1.0h, FarSpecks(lie, n, dx, dy), (half)_FarSpecks.y), (half)rock.y);
    specks = lerp(1.0h, specks, (half)rock.x);
    n = normalize(lerp(normalize(n / max(n.y, 0.2) * float3(1.15, 1.0, 1.15)), RockFace(stone, V), bare));
    half cloud = CloudShadow(at);
    half3 sun = _MainLightColor.rgb * CloudGapTint(cloud) * cloud;
    return ground * 0.96h * (sun * specks * (half)saturate(dot(n, _MainLightPosition.xyz)) + SampleSH((half3)n)) * (half)rock.z;
}
#endif

half4 GroundBaked(Varyings i)
{
    float2 xz = i.positionOS.xz, dx = gPx.xz, dy = gPy.xz;
    float3 p; half side, alongX; int faceX, faceZ, shown = -1;
    GroundFaces(i.positionOS, p, side, alongX, faceX, faceZ);
    gLandLift = p.y - i.positionOS.y;
    float3 pWS = LandToWorld(p);
    // the sea's floor raised over the water in the far model's shape (LandFormed) is seen: it was black there (the user, 2026-12-30)
    if (i.positionWS.y > -1.0) pWS.y = max(pWS.y, i.positionWS.y);
    bool hidden = SeabedHiddenAt(pWS, 1.0);
    half easy = (half)SeabedEasy(pWS.y);
    gGroundCoarser = easy * 0.7;
    side *= 1.0h - easy;
    half4 a = 0.0h, b = 0.0h, a2, b2;
    half got = 0.0h;
    // (nested: && works out both its sides in HLSL)
    if (BENCH_OFF(2u)) { side = 0.0h; got = 1.0h; a = half4(0.3h, 0.3h, 0.2h, 0.1h); b = half4(1.0h, 0.5h, 0.0h, 0.5h); }
    half4 aoS = SAMPLE_TEXTURE2D_GRAD(_AOTex, sampler_AOTex, xz * _ControlUV.xy, dx * _ControlUV.xy, dy * _ControlUV.xy);
    aoS.b *= 1.0h - (half)_WoodsThin;
    gGroundCoarser += GroundUnderWood(aoS.b, distance(pWS, _WorldSpaceCameraPos));
    Woods woods = (Woods)0;
    half green = 1.0h, facing = 1.0h;
    float3 V = normalize(GetCameraPositionWS() - i.positionWS), N = float3(0, 1, 0);
    float viewDist = distance(i.positionWS, GetCameraPositionWS());
    half pictured = WoodsPictured(i.positionWS.xz);
    [branch] if (pictured > 0.004h && aoS.b > 0.01h && !hidden)
    {
        N = GroundNormal(xz);
        facing = (half)saturate(dot(N, V));
        woods = GroundWoods(xz, i.positionWS.xz, aoS.b, facing, green);
        woods.covered *= pictured;
        green = lerp(1.0h, green, pictured);
    }
    bool bare = woods.covered < 0.97h;
    if (!bare) { side = 0.0h; got = 1.0h; b = half4(1.0h, (half)N.z * 0.5h + 0.5h, 0.0h, (half)N.x * 0.5h + 0.5h); }
    half kx = side * alongX, kz = side * (1.0h - alongX);
    [branch] if (kx > 0.003h && !BENCH_OFF(1u)) kx *= GroundOpen(faceX, p);
    [branch] if (kz > 0.003h && !BENCH_OFF(1u)) kz *= GroundOpen(faceZ, p);
    [branch] if (kx > 0.003h) { if (GroundTap(faceX, p, a2, b2, shown)) { kx *= (half)gGroundGrown; a += a2 * kx; b += b2 * kx; got += kx; } }
    gGroundGrown = 1.0;
    [branch] if (kz > 0.003h) { if (GroundTap(faceZ, p, a2, b2, shown)) { kz *= (half)gGroundGrown; a += a2 * kz; b += b2 * kz; got += kz; } }
    // from above: the gentle ground, and a wall whose own page is not there yet
    [branch] if (got < 0.997h && !hidden) { if (GroundTap(GROUND_TOP, p, a2, b2, shown)) { half k = 1.0h - got; a += a2 * k; b += b2 * k; } }
    // the check panel: the levels by colours, red a wall without its page
    if (_GroundInfo.w > 0.5)
    {
        half3 c = 0.5h + 0.5h * cos(6.2832h * (shown / 8.0h + half3(0.0h, 0.33h, 0.67h)));
        a.rgb = lerp(a.rgb, side > 0.5h && got < 0.4h ? half3(1.0h, 0.0h, 0.0h) : c * 0.6h, 0.6h);
    }
    half2 n = b.ag * 2.0h - 1.0h;
    SurfaceData sd = (SurfaceData)0;
    sd.albedo = a.rgb;
    sd.smoothness = a.a;
    sd.occlusion = b.r;
    sd.alpha = 1.0h;
    gSunShade = WoodSun(xz, saturate(aoS.b) * green, viewDist);
    float3 bumps = 0.0;
    half canopy = b.b * (half)smoothstep(250.0, 900.0, viewDist) * (1.0h - easy);
    [branch] if (canopy > 0.01h) GroundCanopy(xz + _LandWorld.xz, aoS, canopy, sd, bumps);
    half spotFade = (half)(_TreeSpot.x * smoothstep(0.0, 1.0, saturate((viewDist - _FloraShade.x) * _FloraShade.y))
                         * (1.0 - smoothstep(_TreeSpot.y * 0.7, _TreeSpot.y, viewDist)) * (_WoodsPicture > 0.5 ? 0.0 : 1.0));
    [branch] if (spotFade > 0.01h && easy < 0.997h && !BENCH_OFF(128u))
    {
        float2 off = _MainLightPosition.xz / max(_MainLightPosition.y, 0.25), sdx = dx * _ControlUV.xy, sdy = dy * _ControlUV.xy;
        half spot = SAMPLE_TEXTURE2D_GRAD(_TreeSpots, sampler_AOTex, (xz + off * 5.0) * _ControlUV.xy, sdx, sdy).r
                  + SAMPLE_TEXTURE2D_GRAD(_TreeSpots, sampler_AOTex, (xz + off * 11.0) * _ControlUV.xy, sdx, sdy).r;
        gSunShade = min(gSunShade, 1.0h - spot * 0.5h * spotFade);
    }
    InputData d = (InputData)0;
    d.positionWS = i.positionWS;
    d.positionCS = i.positionCS;
    d.normalWS = normalize(half3(n.x, sqrt(saturate(1.0h - dot(n, n))), n.y) + (half3)bumps);
    {
        float3 dndx = ddx(d.normalWS), dndy = ddy(d.normalWS);   // as below: no glittering far away
        float ar = PerceptualRoughnessToRoughness(1.0 - sd.smoothness);
        sd.smoothness = 1.0 - RoughnessToPerceptualRoughness(sqrt(saturate(ar * ar + min(0.5 * (dot(dndx, dndx) + dot(dndy, dndy)), 0.18))));
    }
    [branch] if (BENCH_OFF(256u)) return half4(sd.albedo * d.normalWS.y, 1.0);
    d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
    d.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
    d.fogCoord = InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogFactor);
    d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
    d.bakedGI = SampleSH(d.normalWS);
    d.shadowMask = half4(1, 1, 1, 1);
    half4 color = 0.0h, plain = 0.0h;
    [branch] if (easy > 0.003h && !hidden)
    {
        half cloud = CloudShadow(d.positionWS);
    #if defined(MAIN_LIGHT_CALCULATE_SHADOWS)
        // the hill's shade does go on under the water: one read, the ripples blur its edge
        [branch] if (!(BEYOND_SHADOW_FAR(d.shadowCoord)))
        {
            half lit = lerp(1.0h, (half)SAMPLE_TEXTURE2D_SHADOW(_MainLightShadowmapTexture, sampler_LinearClampCompare, d.shadowCoord.xyz), (half)_MainLightShadowParams.x);
            cloud = min(cloud, lerp(lit, 1.0h, GetMainLightShadowFade(d.positionWS)));
        }
    #endif
        cloud = min(cloud, LandShade(d.positionWS));
        plain.rgb = sd.albedo * 0.96h * (_MainLightColor.rgb * CloudGapTint(cloud) * (cloud * (half)saturate(dot(d.normalWS, _MainLightPosition.xyz))) + d.bakedGI * sd.occlusion);
    }
    half like = 0.0h;
#ifdef _LAND_MELTS
    // on the sea's floor raised over the water too
    half3 model = LandLikeModel(i.positionWS, gPx, gPy, (half)smoothstep(0.2, 0.6, RockShare(xz)), (half)(saturate((0.6 - LandToWorld(p).y) / 0.6) * saturate(i.positionWS.y / 0.4)), like);
#endif
    [branch] if (easy < 0.997h && !hidden && bare && like < 0.997h) color = TerrainFragmentPBR(d, sd);
    color = lerp(color, plain, easy);
#ifdef _LAND_MELTS
    color.rgb = lerp(color.rgb, model, like);
#endif
    [branch] if (woods.covered > 0.0h)
    {
        half cloud = min(CloudShadow(i.positionWS), LandShade(i.positionWS));
        half3 wood = WoodsLit(woods, V, facing, _MainLightColor.rgb * CloudGapTint(cloud) * (cloud * WoodsTone(i.positionWS).x), SampleSH((half3)(V * 0.2 + float3(0, 0.87, 0))) * WoodsTone(i.positionWS).y,
                              max(length(abs(dx) + abs(dy)), 0.01), 1.0h) * WoodsGrain(i.positionWS, gPx, gPy) * WoodsSide(i.positionWS, facing, _MainLightPosition.y);
        color.rgb = lerp(color.rgb, wood, woods.covered);
    }
    [branch] if (BENCH_OFF(8u)) return half4(color.rgb, 1.0);
    return half4(LandFog(LandVapour(color.rgb, d.positionWS), d.viewDirectionWS, d.fogCoord), 1.0);
}

#endif
