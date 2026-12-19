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
    half _ShadowSkyKeep;        // share of the sky reflection a fully metallic surface keeps in the sun's shadow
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
    half _MastRime;             // how much clear-weather rime reaches the shaded side of a mast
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
    // ...and each part of her hull by its own armour (M3.8): x port, y starboard, z bow, w stern, 0..1 shot away;
    // _BattleSpan: zMin, 1 / length, centre x, bow sign (ship space); _BattleEnd: the bow's and the stern's share of her length
    half4 _BattleParts;
    float4 _BattleSpan;
    half _BattleEnd;
    // Planking laid out in ship space (decks fore and aft across X, sides and ends stacked up in Y): dark caulked seams,
    // staggered butt joints, each plank its own shade and hue
    half _SeamStrength;
    half _PlankWidth;           // m
    half _PlankLength;          // m between butt joints
    half _HueVariation;
    // Everyday wear (not battle damage): paint chipped to the wood, worn paths on the decks, grime running down the sides
    half _Wear;
    half _Puddles;              // standing water on the decks: dark, glossy patches
    half _Algae;                // green slime and weed at the waterline, barnacles below (hull planking only)
    // Lit from inside at night (glass, gun ports; Ship/ShipLanterns): rgb, linear; w: how uneven it is (some panes dark)
    half4 _Glow;
    // Guns that have fired thaw the frost round them (Ship/GunThaw): the gun line's |x|, the top guns' y, the first gun's z,
    // 7 / the guns' length; and how thawed eight stretches fore and aft are on the -x side (M) and the +x side (P), 0..1
    float4 _GunThaw;
    float4 _GunThawM0, _GunThawM1, _GunThawP0, _GunThawP1;
CBUFFER_END

float4 _ShipWet;                // x: how wet the weather has made her, 0..1; y: how hard it rains (Weather/WetSurfaces)
float4 _ShipFrost;              // share of the area under rime: x on what faces up, y on the rest; z blizzard; w the rest too (Weather/WetSurfaces)

static half gShipPuddle;        // this pixel's puddle (0..1): ApplyShipDetail flattens the relief under water
static half gShipSeam;          // this pixel's seam (0..1): sunk into the relief (height map), so it catches shadow

TEXTURE3D(_AOVolume); SAMPLER(sampler_AOVolume);
TEXTURE2D(_MaskMap);                                  // with _SHIP_MASKMAP: R metallic, G smoothness (_BaseMap's sampler)
TEXTURE3D(_FrostNoise); SAMPLER(sampler_FrostNoise);   // ShipNoise3 baked, tiling every 16 cells (Weather/WetSurfaces, M14.8)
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
    half keep = 1.0 - gShipPuddle;
    float seamDepth = -gShipSeam * 0.006 * keep;   // caulked seams ~6 mm down
    if (_DetailSlice < -0.5 || dot(shipNormal, shipNormal) < 0.25) return seamDepth;
    half4 d = SampleShipDetail(shipPos, shipNormal);
    s.albedo *= lerp(1.0, d.r * 2.0, _DetailAlbedo);
    s.smoothness = lerp(s.smoothness, saturate(1.0 - d.g) * 0.7, _DetailRough);
    s.occlusion *= lerp(1.0, d.b, _DetailAO);
    s.albedo *= lerp(1.0, d.b, _DetailAO * 0.5);
    s.smoothness = saturate(s.smoothness);
    return d.a * _DetailBump * 0.012 * keep + seamDepth;   // relief ~1 cm at full strength (none under a puddle)
}

/// Fills URP's SurfaceData for a point of the ship. shipPos: ship-space position (TEXCOORD2); viewDist: metres;
/// upWS: world-space normal Y (decks facing up never get the wet band).
void InitializeShipSurfaceData(float2 uv, float3 shipPos, float3 shipNormal, float viewDist, half upWS, out SurfaceData s, out half dirtAO)
{
    gShipPuddle = 0.0; gShipSeam = 0.0;
    s = (SurfaceData)0;
    half4 albedo = SampleAlbedoAlpha(uv, TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap));
    s.albedo = albedo.rgb * _BaseColor.rgb;
    // Paint as it is after sun and salt: less saturated, darker than the texture's fresh colour
    s.albedo = lerp(dot(s.albedo, half3(0.2126, 0.7152, 0.0722)).xxx, s.albedo, _Saturation) * _Brightness;
    s.alpha = 1.0;
    s.metallic = _Metallic;
    s.specular = half3(0, 0, 0);
    s.smoothness = _Smoothness;
#if defined(_SHIP_MASKMAP)
    half2 mask = SAMPLE_TEXTURE2D(_MaskMap, sampler_BaseMap, uv).rg;
    s.metallic *= mask.r;
    s.smoothness *= mask.g;
#endif
#if defined(_NORMALMAP)
    s.normalTS = SampleNormal(uv, TEXTURE2D_ARGS(_BumpMap, sampler_BumpMap), _BumpScale);
#else
    s.normalTS = half3(0, 0, 1);
#endif

    // The plank this point is on: a deck plank (normal up) runs fore and aft and is counted across X; a side or an end
    // plank is counted up in Y (ends run athwartships). Butt joints staggered from row to row.
    bool hasN = dot(shipNormal, shipNormal) > 0.25;
    half isDeck = hasN ? step(0.6, abs(shipNormal.y)) : 0.0;
    half isEnd = hasN ? step(0.75, abs(shipNormal.z)) * (1.0 - isDeck) : 0.0;
    float W = max(_PlankWidth, 0.05), L = max(_PlankLength, 1.0);
    float across = lerp(shipPos.y, shipPos.x, isDeck);
    float row = floor(across / W);
    float along = lerp(shipPos.z, shipPos.x, isEnd) + ShipHash3(float3(row, isDeck, 7.0)) * L;
    float col = floor(along / L);
    float plank = _SeamStrength > 0.001 ? ShipHash3(float3(row, col, isDeck + 3.0) + 0.5) : PlankCell(shipPos);
    float plank2 = frac(plank * 7.31), plank3 = frac(plank * 13.7);
    s.albedo *= 1.0 + _ColorVariation * (plank - 0.5) * 2.0;
    s.albedo *= 1.0 + _HueVariation * (plank3 - 0.5) * 2.0 * half3(1.0, 0.1, -1.0);   // warmer / greyer planks
    s.smoothness += _SmoothnessVariation * (plank2 - 0.5) * 2.0;
    // Seams: dark caulking (oakum and pitch) and the shadow down between two planks, fading out with distance
    if (_SeamStrength > 0.001)
    {
        float fa = frac(across / W), fb = frac(along / L);
        float dA = min(fa, 1.0 - fa) * W, dB = min(fb, 1.0 - fb) * L;
        float aaA = fwidth(across) + 1e-4, aaB = fwidth(along) + 1e-4;
        half seam = 1.0 - smoothstep(0.004, 0.006 + aaA, dA);
        half butt = 1.0 - smoothstep(0.003, 0.005 + aaB, dB);
        half sm = max(seam, butt * 0.8) * _SeamStrength * saturate(1.0 - viewDist / 80.0);
        s.albedo *= 1.0 - sm * 0.7;
        s.smoothness *= 1.0 - sm * 0.6;
        s.occlusion = 1.0 - sm * 0.45;     // multiplied with the AO below
        gShipSeam = sm;
    }
    // Fine grain along the planks, only up close
    half grainFade = saturate(1.0 - viewDist / 25.0);
    // Noise is dear (~80 operations): here and below it is counted only where it shows; the picture is the same
    [branch] if (grainFade > 0.0)
    {
        float grain = ShipNoise3(shipPos * float3(38.0, 38.0, 1.2));
        s.albedo *= 1.0 + _GrainStrength * grainFade * (grain - 0.5);
        s.smoothness += _GrainStrength * 0.5 * grainFade * (grain - 0.5);
    }

    // Baked occlusion: dims the sky light; crevices also hold dirt
    half ao = SampleShipAO(shipPos);
    ao = lerp(1.0, ao, _AOStrength);
    dirtAO = ao;
    s.albedo *= lerp(1.0 - _AODirt, 1.0, ao);
    s.occlusion = (_SeamStrength > 0.001 ? s.occlusion : 1.0) * ao;

    // Everyday wear: paint knocked off to bare wood in small flakes (more where hands and feet go: low down and in
    // the crevices' edges), light worn paths on the decks, dark grime running down the sides
    if (_Wear > 0.001)
    {
        [branch] if (isDeck < 0.5)
        {
            float wn = ShipNoise3(shipPos * float3(2.6, 6.5, 1.3) + 31.0) * 0.62 + ShipNoise3(shipPos * 19.0 + 4.0) * 0.38;
            half chip = smoothstep(1.0 - _Wear * 0.3, 1.025 - _Wear * 0.3, wn);
            [branch] if (chip > 0.0)
            {
                half3 bare = half3(0.42, 0.31, 0.2) * (0.75 + 0.5 * ShipNoise3(shipPos * float3(30.0, 30.0, 1.5)));
                bare = lerp(bare, s.albedo * 0.45, _Metallic);                           // on metal: dark worn spots
                s.albedo = lerp(s.albedo, bare, chip);
                s.smoothness = lerp(s.smoothness, 0.06, chip);
            }
            float drip = ShipNoise3(shipPos * float3(4.5, 0.22, 4.5) + 2.0) * 0.8 + ShipNoise3(shipPos * 11.0) * 0.2;
            s.albedo *= 1.0 - _Wear * 0.3 * smoothstep(0.58, 0.88, drip);   // grime streaks
        }
        [branch] if (isDeck > 0.5)
        {
            float path = ShipNoise3(float3(shipPos.x * 0.7, 0.0, shipPos.z * 0.45) + 11.0);
            s.albedo *= 1.0 + _Wear * 0.22 * smoothstep(0.5, 0.8, path);       // scrubbed, sun-bleached
        }
        s.albedo *= 1.0 - _Wear * 0.25 * (1.0 - ao);                                      // dirt in the corners
    }
    // Puddles on the decks: dark wet wood, mirror-like water, a damp rim
    if (_Puddles > 0.001 && hasN && shipNormal.y > 0.8)
    {
        float pn = ShipNoise3(float3(shipPos.x * 0.9, 0.0, shipPos.z * 0.55) + 5.0) * 0.7 + ShipNoise3(shipPos * 3.3 + 1.0) * 0.3;
        float t = 1.0 - min(_Puddles + 0.4 * _ShipWet.y, 0.9) * 0.45;   // more of them in the rain
        half water = smoothstep(t, t + 0.02, pn);
        half damp = smoothstep(t - 0.09, t, pn) * (1.0 - water);
        s.albedo *= lerp(1.0, 0.55, max(water, damp * 0.6));
        s.smoothness = lerp(s.smoothness, 0.95, water);
        s.smoothness = lerp(s.smoothness, 0.5, damp * 0.7);
        s.normalTS = normalize(lerp(s.normalTS, half3(0, 0, 1), water));
        gShipPuddle = water;
    }

    // Battle damage all over the ship, growing as her hull HP falls: grime and soot in big blotches, paint knocked
    // off down to raw splintered wood, dark powder-smoke streaks running up the sides
    half D = _BattleDamage * 0.5;
    if (_BattleSpan.y > 0.0)
    {
        // The part this point is in: the two ends of her, between them the side it is on (a soft seam between parts)
        float u = (shipPos.z - _BattleSpan.x) * _BattleSpan.y;
        u = _BattleSpan.w < 0.0 ? 1.0 - u : u;
        half part = lerp(_BattleParts.x, _BattleParts.y, smoothstep(-0.8, 0.8, (shipPos.x - _BattleSpan.z) * _BattleSpan.w));
        part = lerp(_BattleParts.w, part, smoothstep(_BattleEnd - 0.03, _BattleEnd + 0.03, u));
        part = lerp(part, _BattleParts.z, smoothstep(1.0 - _BattleEnd - 0.03, 1.0 - _BattleEnd + 0.03, u));
        D = saturate(D + part * 0.75);
    }
    else D = _BattleDamage;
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
    float h = shipPos.y - _WaterlineY;
    // Above the salt's top nothing of it shows (the slime ends at 0.75 m)
    [branch] if (_HullWet > 0.5 && h < max(_WetHeight * 3.5, 0.75))
    {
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
        // Green slime and weed in a ragged band at the waterline, strands hanging down, barnacles lower down
        [branch] if (_Algae > 0.001 && h < 0.75)
        {
            float strands = ShipNoise3(shipPos * float3(7.0, 0.5, 7.0) + 13.0);
            half band = smoothstep(0.3, -0.05, h + (strands - 0.5) * 0.6 + (edge - 0.5) * 0.3) * smoothstep(-1.6, -0.4, h);
            half3 slime = lerp(half3(0.1, 0.16, 0.06), half3(0.3, 0.34, 0.12), ShipNoise3(shipPos * 4.0 + 2.0));
            half a = band * _Algae * (0.55 + 0.45 * strands);
            s.albedo = lerp(s.albedo, slime, a);
            s.smoothness = lerp(s.smoothness, 0.62, a);
            half barn = step(0.8, ShipNoise3(shipPos * 26.0)) * smoothstep(-0.1, -0.5, h) * _Algae;
            s.albedo = lerp(s.albedo, half3(0.55, 0.53, 0.48), barn * 0.8);
            s.smoothness = lerp(s.smoothness, 0.1, barn);
        }
    }
    s.smoothness = saturate(s.smoothness);
}

/// Wet by rain or fog (MECHANICS.md M14.7): all of it darker (metal less); metal and the decks glossier, the rest hardly,
/// rope and cloth not at all (all of it glossy looked like plastic, 2026-12-10, the user). It must stay cheap: no noise.
void ApplyShipWet(inout SurfaceData s, half upWS)
{
    [branch] if (_ShipWet.x > 0.001)
    {
        half deck = step(0.001, _Puddles) * saturate(upWS * 5.0 - 3.75);
        half gloss = lerp(0.22 + 0.33 * deck, 0.6, saturate(_Metallic * 5.0 - 0.5)) * step(_DetailSlice, 4.5);   // 5, 6: cloth, rope
        s.albedo *= 1.0 - _ShipWet.x * (0.48 - 0.36 * _Metallic);
        s.smoothness += _ShipWet.x * max(gloss - s.smoothness, 0.0);
    }
}

/// The frost's noise: ShipNoise3 baked into a 3D texture (EditorTools/FrostNoiseBaker), one sample instead of ~80 operations.
/// p in noise cells, as for ShipNoise3.
float FrostNoise(float3 p)
{
    return SAMPLE_TEXTURE3D_LOD(_FrostNoise, sampler_FrostNoise, p * (1.0 / 16.0), 0).r;
}

/// Frost and ice in the north (MECHANICS.md M14.8): rime, a thin film the surface shows through, in big patches (three
/// octaves: ~20, ~5 and ~1.4 m); long stretches of the ropes rimed (one ~7 m noise), in a blizzard iced. _ShipFrost: x —
/// the share of the area on what faces up and of the ropes' length; y — on the rest; z — blizzard (ice on the ropes);
/// w — 1: the rest too (snow, blizzard), 0: only what faces up. Guns just fired thaw it (_GunThaw).
void ApplyShipFrost(inout SurfaceData s, half upWS, float3 shipPos, float viewDist)
{
    [branch] if (_ShipFrost.x > 0.001)
    {
        half rope = step(5.5, _DetailSlice) * step(_DetailScale, 0.35);   // Rope: Hessian, the finest scale
        half c = rope > 0.5 ? _ShipFrost.x : lerp(_ShipFrost.y, _ShipFrost.x, saturate(upWS * 2.5 - 1.0))
                          * max(max(_ShipFrost.w, _MastRime), smoothstep(0.1, 0.5, upWS));   // soft: thin round spars
                                                                                              // rolling made a sharp line crawl
        // Hull planking: none under water or in the wet spray band above it (M14.3)
        c *= _HullWet > 0.5 ? smoothstep(_WetHeight, _WetHeight + 0.5, shipPos.y - _WaterlineY) : 1.0;
        // Guns that have fired thaw it round them (Ship/GunThaw): eight stretches fore and aft, blended; softly from 1.5 m
        // inside the gun line outwards and up to 1-2 m over the top guns, fading 3 m past the end guns
        [branch] if (_GunThaw.w > 0.0)
        {
            float u = (shipPos.z - _GunThaw.z) * _GunThaw.w;
            float uc = clamp(u, 0.0, 7.0);
            float4 w0 = saturate(1.0 - abs(uc - float4(0, 1, 2, 3))), w1 = saturate(1.0 - abs(uc - float4(4, 5, 6, 7)));
            half heat = shipPos.x < 0.0 ? dot(_GunThawM0, w0) + dot(_GunThawM1, w1) : dot(_GunThawP0, w0) + dot(_GunThawP1, w1);
            heat *= saturate(1.0 - abs(u - uc) / (3.0 * _GunThaw.w))
                  * smoothstep(_GunThaw.x - 1.5, _GunThaw.x - 0.3, abs(shipPos.x))
                  * (1.0 - smoothstep(_GunThaw.y + 1.0, _GunThaw.y + 2.0, shipPos.y));
            c *= 1.0 - heat;
        }
        [branch] if (c > 0.005)
        {
            float n, fine, k;
            [branch] if (rope > 0.5)
            {
                n = FrostNoise(shipPos * 0.15 + 41.0);                     // along the ropes ~7 m
                fine = 0.5; k = 0.52;
            }
            else
            {
                fine = FrostNoise(shipPos * 0.7 + 3.0);
                n = FrostNoise(shipPos * 0.05 + 41.0) * 0.5 + FrostNoise(shipPos * 0.18 + 17.0) * 0.3 + fine * 0.2;
                k = 0.31;
            }
            // Value noise lies about 0.5 (sigma 0.114 mixed, 0.185 alone; checked by sampling: 20…60%): the threshold over which
            // lies that share of the area
            float t = 0.5 + (0.5 - c) * k;
            // The edge widens with distance (~a pixel's worth of noise), else it crawls on thin spars far off
            float e = 0.05 + viewDist * 0.0006;
            half cover = smoothstep(t - e, t + e, n) * saturate(c * 10.0);
            half a = cover * lerp(0.25 + 0.3 * fine, 0.7, rope);           // rime, not a layer of snow; denser on thin ropes
            s.albedo = lerp(s.albedo, half3(0.78, 0.82, 0.87), a);
            s.smoothness = lerp(s.smoothness, 0.2, cover * 0.7);
            s.metallic *= 1.0 - a;
            half glaze = rope * cover * _ShipFrost.z;                      // a blizzard glazes those stretches in ice
            s.albedo = lerp(s.albedo, half3(0.6, 0.66, 0.72), glaze * 0.4);
            s.smoothness = lerp(s.smoothness, 0.6, glaze);
        }
    }
}

#endif
