#ifndef SAIL_PATTERN_INCLUDED
#define SAIL_PATTERN_INCLUDED

// Widths in metres: sewn line, fold, grime, and sag below a reef band.
// Strengths: sewn line, fold and grime.
static const float4 VerticalSeamWidths = float4(0.010, 0.083, 0.103, 0.0);
static const float3 VerticalSeamStrength = float3(0.202, 0.459, 0.237);
static const float4 HorizontalSeamWidths = float4(0.034, 0.103, 0.482, 0.403);
static const float3 HorizontalSeamStrength = float3(0.253, 0.574, 0.211);
static const float4 PerimeterSeamWidths = float4(0.050, 0.222, 0.418, 0.0);
static const float3 PerimeterSeamStrength = float3(0.291, 0.852, 0.243);

// Approved canvas optics: transmission, variation, weave AO and forward glow offsets.
static const float4 CanvasLook = float4(-0.30, 0.08, -0.15, -0.84);
// Shadow depth on the reverse, transmission neutralization, reflection reduction, sunlit shadow depth.
static const float4 CanvasOptics = float4(1.30, 0.80, 0.60, 1.50);

// Rounded cross section and its slope, with zero slope at both ends.
float2 ClothFold(float distanceAcross, float width)
{
    float t = saturate(distanceAcross / max(width, 0.001));
    float curve = 4.0 * t * (1.0 - t);
    return float2(curve * curve, 8.0 * curve * (1.0 - 2.0 * t));
}

// Dark sewn line, raised fold, local grime, and shadow on the fold's inner shoulder. Only the fold
// and the dirt vary along the seam. Filtering uses a smooth camera footprint, shared across triangles.
float4 SewnProfile(float offset, float4 widths, float3 strength, float variation, float pixelRadius,
                   float foldStart, float relief)
{
    float halfLine = widths.x * 0.5;
    float paint = saturate((offset + halfLine + pixelRadius) / (2.0 * pixelRadius))
                - saturate((offset - halfLine + pixelRadius) / (2.0 * pixelRadius));
    float foldWidth = widths.y * lerp(0.70, 1.24, variation);
    float resolved = foldWidth / (foldWidth + 2.0 * pixelRadius);
    float2 fold = ClothFold(offset - foldStart * foldWidth, foldWidth)
                * (strength.y * lerp(0.62, 1.24, variation) * resolved);
    float dirt = (1.0 - smoothstep(0.0, widths.z, abs(offset)))
                * lerp(0.48, 1.0, variation) * strength.z;
    return float4(paint * strength.x, fold.x, dirt, saturate(-fold.y * relief));
}

// Overlap the darkening masks without selecting a different contributor at their join.
float4 BlendSewnProfiles(float4 a, float4 b)
{
    float4 combined = a + b - a * b;
    combined.y = a.y + b.y;
    return combined;
}

float SewnThickness(float4 profile)
{
    return 1.0 - (1.0 - profile.x) * (0.80 / (0.80 + profile.y));
}

float4 TriangleHem(float3 edges, float3 altitudes, float2 variation, float pixelRadius, out float rimShade)
{
    float4 hem = 0.0;
    rimShade = 0.0;
    [unroll] for (int edge = 0; edge < 3; edge++)
    {
        float4 widths = PerimeterSeamWidths;
        widths.yz = min(widths.yz, max(0.001, altitudes[edge] * 0.35));
        float4 profile = SewnProfile(edges[edge] - 0.022, widths, PerimeterSeamStrength,
                                     edge == 0 ? variation.y : variation.x, pixelRadius, -0.44, 0.17);
        hem = BlendSewnProfiles(hem, profile);
        rimShade = max(rimShade, 1.0 - smoothstep(0.0, widths.y * 0.32, edges[edge]));
    }
    rimShade *= 0.17 * PerimeterSeamStrength.y;
    return hem;
}

// A triangular reinforcement reaches 90 cm along each edge from its corner.
float CornerPatchInset(float2 n01, float headWeight, bool staysail, bool squareSail)
{
    const float leg = 0.90;
    if (staysail)
    {
        float luff = _SailSize.x, foot = _SailSize.y;
        float leech = length(float2(luff - _SailTriangle.x, _SailTriangle.y));
        float clew = n01.y, head = headWeight, tack = max(0.0, 1.0 - clew - head);
        float3 fromCorner = float3(head * luff + clew * foot, tack * luff + clew * leech,
                                   tack * foot + head * leech);
        return leg - min(fromCorner.x, min(fromCorner.y, fromCorner.z));
    }

    float4 edges = _SailCornerEdges;
    float u = n01.x, v = n01.y;
    float lower = min(u * edges.y + (1.0 - v) * edges.z,
                      (1.0 - u) * edges.y + (1.0 - v) * edges.w);
    if (squareSail) return leg - lower;
    float upper = min(u * edges.x + v * edges.z, (1.0 - u) * edges.x + v * edges.w);
    return leg - min(lower, upper);
}

float BandSag(float offset, float spacing, float variation)
{
    float width = min(HorizontalSeamWidths.w, spacing * 0.9) * lerp(0.78, 1.08, variation);
    float strength = step(0.001, width) * HorizontalSeamStrength.y;
    return ClothFold(offset, width).x * strength * 0.085;
}

struct SailPattern
{
    half3 albedo;
    half stains;
    half sewnThrough;
    half extraCloth;
};

SailPattern EvaluateSailPattern(float2 m, float2 n01, float2 headWeight, bool staysail, bool squareSail,
                                float plain, float pixelRadius)
{
    // --- Canvas colour
    float2 size = _SailSize.xy;
    float2 seamMetres = staysail
        ? float2(size.x * headWeight.x + _SailTriangle.x * n01.y, _SailTriangle.y * n01.y) : m;
    float panel = floor(seamMetres.x / _PanelWidth + 0.5);
    float sailSeed = _SailState.z + _SetSeed;
    float variationAlongPanel = Noise(seamMetres * float2(2.2, 3.4) + sailSeed);
    float panelOffset = (frac(seamMetres.x / _PanelWidth + 0.5) - 0.5) * _PanelWidth;
    float4 panelWidths = VerticalSeamWidths;
    panelWidths.yz = min(panelWidths.yz, _PanelWidth * float2(0.42, 0.49));
    float4 panelProfile = SewnProfile(panelOffset, panelWidths, VerticalSeamStrength,
                                      variationAlongPanel, pixelRadius, -0.30, 0.075);
    // The repeated coordinate wraps halfway between seams, where the profiles have tapered out.
    float panelFade = 1.0 - smoothstep(_PanelWidth * 0.42, _PanelWidth * 0.5, abs(panelOffset));
    float4 seamTone = panelProfile * panelFade;
    float seam = SewnThickness(seamTone) * plain;
    float panelTone = 1.0 + (Hash21(float2(panel, 3.1 + _SetSeed)) - 0.5) * _PanelVar * 2.0 * plain;
    // Cloths the sailmaker replaced: newer canvas, lighter and cooler, hardly stained yet
    float newCloth = step(Hash21(float2(panel * 1.3, sailSeed * 7.7 + 0.5)), _NewCloths) * plain;
    // Sewn-on patches use their own randomly offset layout. Each one fades out inside
    // its placement cell, which can cross a cloth seam.
    float patch2 = 0.0, patchEdge = 0.0, patchTone = 1.0;
    if (_Patches > 0.001)
    {
        const float2 repairTile = float2(0.86, 1.1);
        float2 phase = float2(Hash21(float2(sailSeed, 3.17)), Hash21(float2(sailSeed, 8.52))) * repairTile;
        float2 cell = floor((m + phase) / repairTile);
        float hp = Hash21(cell + sailSeed * 3.3);
        float density = saturate(_Patches * repairTile.x / _PanelWidth);
        if (hp < density)
        {
            float h1 = Hash21(cell * 1.7 + 11.0 + sailSeed);
            float h2 = Hash21(cell * 2.3 + 5.0);
            float2 halfSize = lerp(float2(0.14, 0.17), float2(0.32, 0.41), float2(h1, h2));
            float2 jitter = float2(Hash21(cell * 3.1 + 2.0), Hash21(cell * 2.7 + 9.0)) * 2.0 - 1.0;
            float2 center = (cell + 0.5) * repairTile - phase + jitter * (repairTile * 0.5 - halfSize - 0.03);
            float2 distanceToEdge = halfSize - abs(m - center);
            float inside = min(distanceToEdge.x, distanceToEdge.y);
            patch2 = smoothstep(-0.022, 0.025, inside);
            patchEdge = patch2 * (1.0 - smoothstep(0.006, 0.014, abs(inside - 0.012)));   // stitching
            patchTone = 1.0 + (Hash21(cell * 4.9 + 1.0) - 0.5) * 0.1;
        }
        patch2 *= plain;
        patchEdge *= plain;
    }

    // The corner reinforcement uses the same cloth tint and sewn edge as the repairs.
    float cornerInset = CornerPatchInset(n01, headWeight.x, staysail, squareSail);
    float cornerCloth = smoothstep(-0.022, 0.025, cornerInset) * plain;
    float cornerStitch = cornerCloth * (1.0 - smoothstep(0.006, 0.014, abs(cornerInset - 0.012)));
    patch2 += cornerCloth * (1.0 - patch2);
    patchEdge = max(patchEdge, cornerStitch);
    patchTone = lerp(patchTone, 0.96, cornerCloth);

    // Tabling along the edges
    float2 e01 = min(n01, 1.0 - n01);
    float reef = 0.0, bandSag = 0.0;
    float2 edgeMetres = e01 * size;
    float2 variation = float2(Noise(seamMetres * float2(1.1, 3.2) - sailSeed),
                              Noise(seamMetres * float2(3.2, 1.1) + sailSeed));
    float4 hem;
    float rimShade;
    if (staysail)
    {
        float3 altitudes = _SailTriangle.yzw;
        float3 edgeWeights = float3(n01.y, headWeight.y, 1.0 - n01.y - headWeight.y);
        hem = TriangleHem(saturate(edgeWeights) * altitudes, altitudes, variation, pixelRadius, rimShade);
    }
    else
    {
        float4 sideWidths = PerimeterSeamWidths, endWidths = PerimeterSeamWidths;
        sideWidths.yz = min(sideWidths.yz, size.x * 0.35);
        endWidths.yz = min(endWidths.yz, size.y * 0.35);
        // Evaluate the edges independently. Their rounded profiles meet without switching at the corners.
        const float edgeInset = 0.022;
        float4 side = SewnProfile(edgeMetres.x - edgeInset, sideWidths, PerimeterSeamStrength,
                                  variation.x, pixelRadius, -0.44, 0.17);
        float4 end = SewnProfile(edgeMetres.y - edgeInset, endWidths, PerimeterSeamStrength,
                                 variation.y, pixelRadius, -0.44, 0.17);
        hem = BlendSewnProfiles(side, end);
        float2 hemRim = 1.0 - smoothstep(0.0, float2(sideWidths.y, endWidths.y) * 0.32, edgeMetres);
        rimShade = max(hemRim.x, hemRim.y) * 0.17 * PerimeterSeamStrength.y;
    }
    seamTone = BlendSewnProfiles(seamTone, hem);
    float tabling = SewnThickness(hem) * plain;
    if (squareSail)
    {
        // Place the narrow line at the top of each band, and let the cloth sag below it.
        float2 offsets = m.y - size.y * float2(0.16, 0.32) + 0.05;
        float4 upper = SewnProfile(offsets.x, HorizontalSeamWidths, HorizontalSeamStrength,
                                   variation.y, pixelRadius, 0.0, 0.105);
        float4 lower = SewnProfile(offsets.y, HorizontalSeamWidths, HorizontalSeamStrength,
                                   variation.y, pixelRadius, 0.0, 0.105);
        float4 bands = BlendSewnProfiles(upper, lower);
        seamTone = BlendSewnProfiles(seamTone, bands);
        reef = SewnThickness(bands) * plain;
        bandSag = BandSag(offsets.x, size.y * 0.16, variation.y)
                + BandSag(offsets.y, size.y * 0.16, variation.y);
    }


    half3 albedo = _Color.rgb * panelTone;
    albedo *= lerp(half3(1, 1, 1), half3(1.05, 1.05, 1.065), newCloth);
    albedo *= lerp(half3(1, 1, 1), patchTone * half3(1.0, 0.98, 0.95), patch2) * (1.0 - 0.18 * patchEdge);
    // The set's weathering: big stains, mildew, bleaching; each sail sees its own part of the map
    if (_WeatherStrength > 0.001)
    {
        // Two looks at the map, the second turned 90 degrees at 1.37x the size: no repeat shows on a big sail
        float2 wuv = m / max(_WeatherScale, 0.5) + float2(Hash21(float2(sailSeed, 1.7)), Hash21(float2(sailSeed, 8.3))) * 4.0;
        float2 wuv2 = float2(-wuv.y, wuv.x) * 0.73 + 0.41;
        half3 w = (SAMPLE_TEXTURE2D(_WeatherTex, sampler_WeatherTex, wuv).rgb
                 + SAMPLE_TEXTURE2D(_WeatherTex, sampler_WeatherTex, wuv2).rgb) * 0.7 - 0.7;
        w = max(w, -0.3);   // no stain darker than ~1/3 of the strength: grime, not ink
        half k = _WeatherStrength * (1.0 - 0.7 * newCloth) * (1.0 - 0.5 * patch2) * (0.8 + 0.4 * n01.y) * plain;   // more toward the foot
        // Not everywhere: areas of a few metres are nearly clean, others stained (where water stood, where
        // the sail lay furled wet), with a soft edge between
        float areas = Fbm(m * 0.13 + float2(sailSeed * 5.1, sailSeed * 2.3), 3);
        k *= lerp(1.0, lerp(0.05, 1.7, smoothstep(0.45, 0.62, areas)), _WeatherPatchy);
        albedo *= saturate(1.0 + w * k);
    }
    albedo *= lerp(half3(1, 1, 1), half3(0.72, 0.61, 0.48), seamTone.z * plain);
    albedo *= (1.0 - seamTone.x * plain) * (1.0 - (bandSag + rimShade) * plain);
    float foldShade = 0.18 * seamTone.y / (0.55 + seamTone.y);
    albedo *= (1.0 - foldShade * plain) * (1.0 - 0.12 * seamTone.w * plain);

    float stains = Noise(m * 0.35 + _SailState.z * 13.0) * 0.6 + Noise(m * 1.3) * 0.4;
    float streaks = Noise(float2(m.x * 2.5, m.y * 0.15 + _SailState.z * 5.0));
    float dirt = _Dirt * (0.35 + 0.65 * n01.y) * (stains * 0.16 + streaks * 0.07) * plain;
    albedo *= lerp(half3(1, 1, 1), half3(0.82, 0.76, 0.66), saturate(dirt * 3.0)) * (1.0 - dirt * 0.5);

    SailPattern result;
    result.albedo = albedo;
    result.stains = stains;
    result.sewnThrough = (1.0 - seam) * (1.0 - tabling) * (1.0 - reef);
    result.extraCloth = patch2 * 0.55;
    return result;
}

// The albedo target stores linear colour in [0, 1.25] so light replacement panels can exceed white.
#define SAIL_BAKE_ALBEDO_RANGE 1.25

#endif
