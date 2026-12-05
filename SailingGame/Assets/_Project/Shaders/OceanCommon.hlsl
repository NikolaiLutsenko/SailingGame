#ifndef SAILINGGAME_OCEAN_COMMON_INCLUDED
#define SAILINGGAME_OCEAN_COMMON_INCLUDED

// Textures produced by OceanFFT.cs (3 cascades in a Texture2DArray)
TEXTURE2D_ARRAY(_OceanDisplacement);  SAMPLER(sampler_OceanDisplacement);  // Dx, Dy, Dz, turbulence
TEXTURE2D_ARRAY(_OceanDerivatives);   SAMPLER(sampler_OceanDerivatives);   // Dyx, Dyz, Dxx, Dzz
float4 _OceanLengthScales;
float _OceanTime;

// Mip level so the vertex never samples detail finer than the mesh can show.
// Mesh cell size grows roughly linearly with distance (~0.02 * distance for 384 segments).
float OceanVertexLod(float distance, float lengthScale)
{
    float cell = max(distance * 0.018, 0.05);
    float texel = lengthScale / 256.0;
    return max(0.0, log2(cell / texel));
}

float3 OceanSampleDisplacement(float2 xz, float distance)
{
    float3 d = 0;
    d += SAMPLE_TEXTURE2D_ARRAY_LOD(_OceanDisplacement, sampler_OceanDisplacement, xz / _OceanLengthScales.x, 0, OceanVertexLod(distance, _OceanLengthScales.x)).xyz;
    d += SAMPLE_TEXTURE2D_ARRAY_LOD(_OceanDisplacement, sampler_OceanDisplacement, xz / _OceanLengthScales.y, 1, OceanVertexLod(distance, _OceanLengthScales.y)).xyz;
    d += SAMPLE_TEXTURE2D_ARRAY_LOD(_OceanDisplacement, sampler_OceanDisplacement, xz / _OceanLengthScales.z, 2, OceanVertexLod(distance, _OceanLengthScales.z)).xyz;
    return d;
}

float3 OceanDisplacedWorldPos(float3 positionOS, out float2 baseXZ, out float height)
{
    float3 wp = TransformObjectToWorld(positionOS);
    baseXZ = wp.xz;
    float dist = distance(_WorldSpaceCameraPos.xz, wp.xz);
    float3 d = OceanSampleDisplacement(wp.xz, dist);
    height = d.y;
    return wp + d;
}

// Per-pixel normal from the summed slope derivatives (hardware mips handle filtering)
float3 OceanNormal(float2 xz, out float4 turbulence)
{
    float2 uv0 = xz / _OceanLengthScales.x;
    float2 uv1 = xz / _OceanLengthScales.y;
    float2 uv2 = xz / _OceanLengthScales.z;

    float4 der = SAMPLE_TEXTURE2D_ARRAY(_OceanDerivatives, sampler_OceanDerivatives, uv0, 0)
               + SAMPLE_TEXTURE2D_ARRAY(_OceanDerivatives, sampler_OceanDerivatives, uv1, 1)
               + SAMPLE_TEXTURE2D_ARRAY(_OceanDerivatives, sampler_OceanDerivatives, uv2, 2);

    turbulence.x = SAMPLE_TEXTURE2D_ARRAY(_OceanDisplacement, sampler_OceanDisplacement, uv0, 0).w;
    turbulence.y = SAMPLE_TEXTURE2D_ARRAY(_OceanDisplacement, sampler_OceanDisplacement, uv1, 1).w;
    turbulence.z = SAMPLE_TEXTURE2D_ARRAY(_OceanDisplacement, sampler_OceanDisplacement, uv2, 2).w;
    turbulence.w = 0;

    float2 slope = float2(der.x / (1.0 + der.z), der.y / (1.0 + der.w));
    return normalize(float3(-slope.x, 1.0, -slope.y));
}

// Hull mask (set by ShipHull.cs): hides the water surface inside the ship
float4x4 _OceanHullWorldToLocal;
float4 _OceanHullParams;   // zMin, zMax, bottomY, topY (ship local space)
float4 _OceanHullParams2;  // x = enabled, y = centerX, z = waterlineY, w = deckY
float _OceanHullWidths64[64]; // [slice * 4 + level], levels: keel, half draft, waterline, deck

// Hull footprint at deck level, conservative: the narrower of the waterline and deck widths,
// so parts sticking out above the waterline (head rails, channels, galleries) are not included.
float OceanHullWidthAtSlice(int s)
{
    float w2 = _OceanHullWidths64[s * 4 + 2];
    float w3 = _OceanHullWidths64[s * 4 + 3];
    return min(w2, w3);
}

// Water is only hidden ABOVE the deck: below it the hull itself already occludes the water inside.
bool OceanInsideHull(float3 positionWS)
{
    if (_OceanHullParams2.x < 0.5) return false;
    float3 p = mul(_OceanHullWorldToLocal, float4(positionWS, 1.0)).xyz;
    float t = (p.z - _OceanHullParams.x) / max(_OceanHullParams.y - _OceanHullParams.x, 0.01);
    float deckY = _OceanHullParams2.w;
    if (t < 0.0 || t > 1.0 || p.y < deckY - 0.2 || p.y > _OceanHullParams.w) return false;
    float f = t * 15.0;
    int i = min((int)f, 14);
    float halfWidth = min(OceanHullWidthAtSlice(i), OceanHullWidthAtSlice(i + 1)); // no overshoot at the bow/stern
    return abs(p.x - _OceanHullParams2.y) < halfWidth;
}

float OceanHash21(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float OceanValueNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    float a = OceanHash21(i);
    float b = OceanHash21(i + float2(1, 0));
    float c = OceanHash21(i + float2(0, 1));
    float d = OceanHash21(i + float2(1, 1));
    float2 u = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}

#endif
