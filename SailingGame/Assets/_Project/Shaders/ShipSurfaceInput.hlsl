#ifndef SAILINGGAME_SHIP_SURFACE_INPUT_INCLUDED
#define SAILINGGAME_SHIP_SURFACE_INPUT_INCLUDED

// Material inputs of SailingGame/ShipSurface. The names URP's shadow / depth / depth-normals passes expect
// (_BaseMap, _BaseColor, _Cutoff, _BumpMap, _BumpScale) are kept, so those passes are reused as they are.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceInput.hlsl"

CBUFFER_START(UnityPerMaterial)
    float4 _BaseMap_ST;
    float4 _BumpMap_ST;
    half4 _BaseColor;
    half _Cutoff;
    half _BumpScale;
    half _Smoothness;
    half _Metallic;
    half _SmoothnessVariation;
    half _ColorVariation;
    half _GrainStrength;
    // Ambient occlusion baked into a 3D texture around the ship (ShipSurfaceBuilder), sampled at the ship-space
    // position each vertex carries in TEXCOORD2
    float4 _AOVolumeMin;        // xyz, ship space
    float4 _AOVolumeInvSize;    // xyz
    half _AOFlat;               // what the bake gives just off an open flat surface (-> no occlusion)
    half _AOStrength;
    half _AODirt;               // crevices are dirtier (darker albedo)
    // Hull planking at the waterline: wet dark wood, weed below, a little salt above
    half _HullWet;              // 0 = not hull planking
    float _WaterlineY;          // ship space
    half _WetHeight;
    half _WetDarken;
    half _WetSmoothness;
    half4 _WeedColor;
    half _SaltStrength;
    half _Saturation;
    half _Brightness;
    // Detail: a CC0 PBR set (wood, paint, iron, canvas...) laid on in ship space at its real size (triplanar), over the
    // model's own colours: brightness, roughness, crevices and relief of the real material. Any ship, no UVs needed.
    half _DetailSlice;          // slice of _DetailArray; < 0 = none
    half _DetailScale;          // metres per tile
    half _DetailAlbedo;
    half _DetailRough;
    half _DetailAO;
    half _DetailBump;
    // How battered this ship is, 0..1 (1 - hull HP; ShipDamage sets it on the ship's own copies of the materials)
    half _BattleDamage;
CBUFFER_END

TEXTURE3D(_AOVolume); SAMPLER(sampler_AOVolume);
TEXTURE2D_ARRAY(_DetailArray); SAMPLER(sampler_DetailArray);

// ---------------------------------------------------------------- noise (ship space, no textures)
float ShipHash3(float3 p)
{
    p = frac(p * 0.3183099 + 0.1);
    p *= 17.0;
    return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float ShipNoise3(float3 x)
{
    float3 i = floor(x);
    float3 f = frac(x);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(lerp(ShipHash3(i + float3(0, 0, 0)), ShipHash3(i + float3(1, 0, 0)), f.x),
                     lerp(ShipHash3(i + float3(0, 1, 0)), ShipHash3(i + float3(1, 1, 0)), f.x), f.y),
                lerp(lerp(ShipHash3(i + float3(0, 0, 1)), ShipHash3(i + float3(1, 0, 1)), f.x),
                     lerp(ShipHash3(i + float3(0, 1, 1)), ShipHash3(i + float3(1, 1, 1)), f.x), f.y), f.z);
}

// One value per plank-sized cell: planks run along the ship (ship-space Z), ~0.22 m wide, a few metres long
float PlankCell(float3 p)
{
    float3 cell = floor(p * float3(4.5, 4.5, 0.3) + float3(0, 0, floor(p.y * 4.5) * 0.37 + floor(p.x * 4.5) * 0.61));
    return ShipHash3(cell + 0.5);
}

half SampleShipAO(float3 shipPos)
{
    float3 uvw = (shipPos - _AOVolumeMin.xyz) * _AOVolumeInvSize.xyz;
    half vis = SAMPLE_TEXTURE3D_LOD(_AOVolume, sampler_AOVolume, uvw, 0).r;
    // Outside the baked box nothing occludes
    float3 inside = step(0.0, uvw) * step(uvw, 1.0);
    vis = lerp(1.0, vis, inside.x * inside.y * inside.z);
    return saturate(vis / max(_AOFlat, 0.05));
}

/// Detail pack at a ship-space point: R = brightness ratio / 2, G = roughness, B = AO, A = height. Triplanar: the
/// sides take (along, up), the decks (along, across), the ends (across, up): planks run fore and aft, grain up the masts.
half4 SampleShipDetail(float3 shipPos, float3 shipNormal)
{
    float3 w = pow(abs(shipNormal), 4.0);
    w /= max(w.x + w.y + w.z, 1e-4);
    float3 p = shipPos / max(_DetailScale, 0.05);
    // All three always sampled: no branches around implicit-mip sampling
    return w.x * SAMPLE_TEXTURE2D_ARRAY(_DetailArray, sampler_DetailArray, p.zy, _DetailSlice)
         + w.y * SAMPLE_TEXTURE2D_ARRAY(_DetailArray, sampler_DetailArray, p.zx, _DetailSlice)
         + w.z * SAMPLE_TEXTURE2D_ARRAY(_DetailArray, sampler_DetailArray, p.xy, _DetailSlice);
}

/// Lays the detail material on: colour, gloss, crevices. Returns the relief height (metres) for the bump.
float ApplyShipDetail(inout SurfaceData s, float3 shipPos, float3 shipNormal)
{
    // No slice, or a mesh without ship-space normals (TEXCOORD3 = 0): no detail
    if (_DetailSlice < -0.5 || dot(shipNormal, shipNormal) < 0.25) return 0.0;
    half4 d = SampleShipDetail(shipPos, shipNormal);
    s.albedo *= lerp(1.0, d.r * 2.0, _DetailAlbedo);
    s.smoothness = lerp(s.smoothness, saturate(1.0 - d.g) * 0.7, _DetailRough);
    s.occlusion *= lerp(1.0, d.b, _DetailAO);
    s.albedo *= lerp(1.0, d.b, _DetailAO * 0.5);
    s.smoothness = saturate(s.smoothness);
    return d.a * _DetailBump * 0.012;   // relief ~1 cm at full strength
}

/// Fills URP's SurfaceData for a point of the ship. shipPos: ship-space position (TEXCOORD2); viewDist: metres;
/// upWS: world-space normal Y (decks facing up never get the wet band).
void InitializeShipSurfaceData(float2 uv, float3 shipPos, float viewDist, half upWS, out SurfaceData s, out half dirtAO)
{
    s = (SurfaceData)0;
    half4 albedo = SampleAlbedoAlpha(uv, TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap));
    s.albedo = albedo.rgb * _BaseColor.rgb;
    // Paint as it is after sun and salt: less saturated, darker than the texture's fresh colour
    s.albedo = lerp(dot(s.albedo, half3(0.2126, 0.7152, 0.0722)).xxx, s.albedo, _Saturation) * _Brightness;
    s.alpha = 1.0;
    s.metallic = _Metallic;
    s.specular = half3(0, 0, 0);
    s.smoothness = _Smoothness;
#if defined(_NORMALMAP)
    s.normalTS = SampleNormal(uv, TEXTURE2D_ARGS(_BumpMap, sampler_BumpMap), _BumpScale);
#else
    s.normalTS = half3(0, 0, 1);
#endif

    // Each plank a little different: colour and how worn / glossy it is
    float plank = PlankCell(shipPos);
    float plank2 = frac(plank * 7.31);
    s.albedo *= 1.0 + _ColorVariation * (plank - 0.5) * 2.0;
    s.smoothness += _SmoothnessVariation * (plank2 - 0.5) * 2.0;
    // Fine grain along the planks, only up close
    half grainFade = saturate(1.0 - viewDist / 25.0);
    float grain = ShipNoise3(shipPos * float3(38.0, 38.0, 1.2));
    s.albedo *= 1.0 + _GrainStrength * grainFade * (grain - 0.5);
    s.smoothness += _GrainStrength * 0.5 * grainFade * (grain - 0.5);

    // Baked occlusion: dims the sky light; crevices also hold dirt
    half ao = SampleShipAO(shipPos);
    ao = lerp(1.0, ao, _AOStrength);
    dirtAO = ao;
    s.albedo *= lerp(1.0 - _AODirt, 1.0, ao);
    s.occlusion = ao;

    // Battle damage all over the ship, growing as her hull HP falls: grime and soot in big blotches, paint knocked
    // off down to raw splintered wood, dark powder-smoke streaks running up the sides
    half D = _BattleDamage;
    if (D > 0.002)
    {
        float blot = ShipNoise3(shipPos * 0.33 + 3.1) * 0.6 + ShipNoise3(shipPos * 1.4 + 9.7) * 0.3 + ShipNoise3(shipPos * 5.0) * 0.1;
        half grime = smoothstep(1.0 - D * 0.85, 1.2 - D * 0.85, blot);
        s.albedo *= lerp(1.0, 0.3, grime * 0.85);
        s.smoothness *= 1.0 - grime * 0.6;
        // Chipped paint: ragged flakes, longer along the planks; under them pale freshly split wood
        float chipN = ShipNoise3(shipPos * float3(3.0, 7.0, 1.1) + 17.0) * 0.7 + ShipNoise3(shipPos * 14.0) * 0.3;
        half chip = smoothstep(1.0 - D * 0.45, 1.04 - D * 0.45, chipN) * (1.0 - grime * 0.5);
        half3 rawWood = half3(0.46, 0.34, 0.22) * (0.75 + 0.5 * ShipNoise3(shipPos * float3(30.0, 30.0, 1.5)));
        s.albedo = lerp(s.albedo, rawWood, chip);
        s.smoothness = lerp(s.smoothness, 0.05, chip);
        // Powder smoke streaks: dark, running up from the gun ports
        float streak = ShipNoise3(shipPos * float3(2.2, 0.18, 2.2) + 5.0);
        half smoke = smoothstep(0.55, 0.85, streak) * saturate(D * 1.6) * 0.55;
        s.albedo *= 1.0 - smoke;
    }

    // Hull planking near the waterline
    if (_HullWet > 0.5)
    {
        float h = shipPos.y - _WaterlineY;
        float edge = ShipNoise3(shipPos * float3(0.6, 0.6, 0.45)) * 0.7 + ShipNoise3(shipPos * float3(3, 3, 1.5)) * 0.25;
        // Wet: darker, glossier wood, a ragged upper edge (spray reaches higher in places)
        half wet = (1.0 - smoothstep(_WetHeight * 0.35, _WetHeight * (0.8 + edge), h)) * saturate((0.75 - upWS) * 4.0);
        // Weed and slime below the waterline (seen in wave troughs and when heeling)
        half weed = smoothstep(0.15, -0.5, h + (edge - 0.5) * 0.4);
        // Dried salt: faint pale streaks running down above the wet band
        float streak = ShipNoise3(shipPos * float3(9.0, 0.35, 9.0) + float3(0, 0, 0));
        half salt = smoothstep(_WetHeight * 0.9, _WetHeight * 1.4, h) * (1.0 - smoothstep(_WetHeight * 2.2, _WetHeight * 3.5, h))
                  * smoothstep(0.55, 0.85, streak) * _SaltStrength;
        s.albedo = lerp(s.albedo, s.albedo * _WeedColor.rgb * 2.0, weed * 0.85);
        s.albedo *= lerp(1.0, _WetDarken, max(wet, weed));
        s.albedo = lerp(s.albedo, s.albedo * 1.35 + 0.015, salt);   // a slight pale bloom on the wood, never white
        s.smoothness = lerp(s.smoothness, _WetSmoothness, max(wet, weed * 0.8));
    }
    s.smoothness = saturate(s.smoothness);
}

#endif
