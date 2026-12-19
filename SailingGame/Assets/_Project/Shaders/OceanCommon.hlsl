#ifndef SAILINGGAME_OCEAN_COMMON_INCLUDED
#define SAILINGGAME_OCEAN_COMMON_INCLUDED

// Textures produced by OceanFFT.cs (3 cascades in a Texture2DArray)
TEXTURE2D_ARRAY(_OceanDisplacement);  SAMPLER(sampler_OceanDisplacement);  // Dx, Dy, Dz, turbulence
TEXTURE2D_ARRAY(_OceanDerivatives);   SAMPLER(sampler_OceanDerivatives);   // Dyx, Dyz, Dxx, Dzz
// #118: the pixel's reads of the waves' maps with the sea's own anisotropic filtering (GameSettings.SeaAniso sets one
// keyword): an inline sampler state, so the quality's forced level of every other texture does not reach it.
// No keyword (another shader, the editor before play): the textures' own samplers, as before
#if defined(OCEAN_ANISO_1)
    SAMPLER(ocean_trilinear_repeat);
    #define OCEAN_WAVES_SAMPLER ocean_trilinear_repeat
#elif defined(OCEAN_ANISO_2)
    SAMPLER(ocean_trilinear_repeat_aniso2);
    #define OCEAN_WAVES_SAMPLER ocean_trilinear_repeat_aniso2
#elif defined(OCEAN_ANISO_4)
    SAMPLER(ocean_trilinear_repeat_aniso4);
    #define OCEAN_WAVES_SAMPLER ocean_trilinear_repeat_aniso4
#elif defined(OCEAN_ANISO_8)
    SAMPLER(ocean_trilinear_repeat_aniso8);
    #define OCEAN_WAVES_SAMPLER ocean_trilinear_repeat_aniso8
#elif defined(OCEAN_ANISO_16)
    SAMPLER(ocean_trilinear_repeat_aniso16);
    #define OCEAN_WAVES_SAMPLER ocean_trilinear_repeat_aniso16
#endif
#ifndef OCEAN_WAVES_SAMPLER
    #define OCEAN_WAVES_SAMPLER sampler_OceanDerivatives
#endif
float _OceanRippleReach;      // #118 (GameSettings.RippleReach): the ripples' normals this far from the camera, m; 0 = everywhere
float4 _OceanLengthScales;
float _OceanRippleCut;       // 2026-12-10: share of the smallest cascade (12 m) taken out of the normal (OceanFFT.rippleNormal)
float _OceanTime;
float4 _OceanWindDir;       // xy = direction the waves travel toward (world x, z), z = wind speed, m/s

// Battle map under the sea (set by World/IslandMap.cs, MECHANICS.md M19.5), one texel per map vertex:
// x = ground height (m, + land, − depth), y = distance to the nearest land (m), z = sea-floor brightness (0…1),
// w = top of what stands there: the ground, or the crowns of the plants on it (m; IslandMap.AddCanopy)
TEXTURE2D(_IslandMapTex); SAMPLER(sampler_IslandMapTex);
float4 _IslandMapParams;   // xy = world xz of texel (0, 0), z = 1 / cell size, w = texels per side
float4 _IslandMapParams2;  // x = enabled, y = depth where the waves are full (m), z = wave share at the shore, w = depth below which they die out (m)

// Open sea (no map, or outside it): very deep, far from land
float3 OceanIslandSample(float2 xz)
{
    if (_IslandMapParams2.x < 0.5) return float3(-1000.0, 2000.0, 0.5);
    float2 uv = ((xz - _IslandMapParams.xy) * _IslandMapParams.z + 0.5) / _IslandMapParams.w;
    if (any(uv < 0.0) || any(uv > 1.0)) return float3(-1000.0, 2000.0, 0.5);
    return SAMPLE_TEXTURE2D_LOD(_IslandMapTex, sampler_IslandMapTex, uv, 0).xyz;
}

// What the sea mirrors besides the sky (World/IslandMap.PushMirror): the islands' water map above (top in .w, distance
// to the shore in .y) or, in the north, the icebergs' (top in .x, distance to the nearest berg in .y; #65, M21.6)
TEXTURE2D(_MirrorMapTex); SAMPLER(sampler_MirrorMapTex);
float4 _MirrorMapParams;   // as _IslandMapParams
float4 _MirrorMapInfo;     // x = on, y = ice (its colour), z = 1: the top is in .x, not .w

// The mirror map's texel as it is (#169: the ground .x under the crowns .w, for the islands' colour in the mirror)
float4 MirrorMapRaw(float2 xz)
{
    float2 uv = ((xz - _MirrorMapParams.xy) * _MirrorMapParams.z + 0.5) / _MirrorMapParams.w;
    return SAMPLE_TEXTURE2D_LOD(_MirrorMapTex, sampler_MirrorMapTex, saturate(uv), 0);
}

// What the island is where the mirrored ray meets it (#169, the "shape" level): the crowns of a wood, sand by the water,
// rock on a steep slope, else grass; the icebergs their ice. Not lit
half3 OceanMirrorLandAlbedo(float3 q, half3 iceColor)
{
    if (_MirrorMapInfo.y > 0.5) return iceColor;
    float4 m = MirrorMapRaw(q.xz);
    if (q.y > m.x + 1.0 && m.w > m.x + 2.0) return half3(0.05h, 0.085h, 0.04h);   // in the crowns
    float e = 1.0 / max(_MirrorMapParams.z, 1e-3);
    float gx = MirrorMapRaw(q.xz + float2(e, 0.0)).x - MirrorMapRaw(q.xz - float2(e, 0.0)).x;
    float gz = MirrorMapRaw(q.xz + float2(0.0, e)).x - MirrorMapRaw(q.xz - float2(0.0, e)).x;
    float slope = length(float2(gx, gz)) / (2.0 * e);
    if (slope > 0.8) return half3(0.22h, 0.21h, 0.19h);
    if (m.x < 3.0) return half3(0.42h, 0.38h, 0.29h);
    return half3(0.10h, 0.15h, 0.06h);
}

// The mirror map at a point: x = top (m), y = distance to it (m); onMap = false past its edge (open sea from there on)
float2 MirrorMapAt(float2 xz, out bool onMap)
{
    float2 uv = ((xz - _MirrorMapParams.xy) * _MirrorMapParams.z + 0.5) / _MirrorMapParams.w;
    onMap = all(uv >= 0.0) && all(uv <= 1.0);
    float4 m = SAMPLE_TEXTURE2D_LOD(_MirrorMapTex, sampler_MirrorMapTex, uv, 0);
    return float2(_MirrorMapInfo.z > 0.5 ? m.x : m.w, m.y);
}

// The sea's zones, baked once a map (IslandMap.Zones; #164, MECHANICS.md M8.12; was openness alone, M19.13):
// x — how open to the sea, 0 (closed lagoon) … 1 (open sea); y — the long waves' share (cascade 0, the swell);
// z — the shorter ones' (they shoal more over the shelf); w — the shoaling foam. Open sea: (1, 1, 1, 0)
TEXTURE2D(_IslandExposureTex); SAMPLER(sampler_IslandExposureTex);
float4 OceanZones(float2 xz)
{
    if (_IslandMapParams2.x < 0.5) return float4(1.0, 1.0, 1.0, 0.0);
    float2 uv = ((xz - _IslandMapParams.xy) * _IslandMapParams.z + 0.5) / _IslandMapParams.w;
    if (any(uv < 0.0) || any(uv > 1.0)) return float4(1.0, 1.0, 1.0, 0.0);
    float4 z = SAMPLE_TEXTURE2D_LOD(_IslandExposureTex, sampler_IslandExposureTex, uv, 0);
    return float4(z.r, z.g * 2.0, z.b * 2.0, z.a);
}
float OceanIslandExposure(float2 xz) { return OceanZones(xz).x; }

// Share of the open sea's wave height over this ground (same formula as IslandMap.WaveScale on the CPU)
float OceanIslandWaveScale(float ground)
{
    if (_IslandMapParams2.x < 0.5) return 1.0;
    return lerp(_IslandMapParams2.z, 1.0, saturate(-ground / max(_IslandMapParams2.y, 0.01)))
         * saturate(-ground / max(_IslandMapParams2.w, 0.01));
}

// Ship trail along its path (set by ShipTrail.cs): x = calm, y = foam
TEXTURE2D(_ShipTrailTex); SAMPLER(sampler_ShipTrailTex);
float4 _ShipTrailParams; // xy = grid origin (world xz), z = 1 / grid size, w = enabled
float _ShipTrailCalm;    // how much short waves are damped in the trail

float2 OceanTrailSample(float2 xz)
{
    if (_ShipTrailParams.w < 0.5) return 0;
    float2 uv = (xz - _ShipTrailParams.xy) * _ShipTrailParams.z;
    float2 e = min(uv, 1.0 - uv);
    float fade = saturate(min(e.x, e.y) / 0.05); // fades out toward the grid edge
    if (fade <= 0.0) return 0;
    return saturate(SAMPLE_TEXTURE2D_LOD(_ShipTrailTex, sampler_ShipTrailTex, uv, 0).xy) * fade;
}

// Hull shelter (set by ShipHull.cs): short waves are damped inside and downwind of the hull
float4 _OceanShipCenter;    // xy = hull centre (world x, z), z = enabled
float4 _OceanShipAxis;      // xy = ship forward (world x, z)
float4 _OceanShipSize;      // x = length, y = beam, z = shelter strength, w = shelter length (m)

// 1 = open water, lower = sheltered by the hull
float OceanHullShelter(float2 xz)
{
    if (_OceanShipCenter.z < 0.5) return 1.0;
    float2 w = _OceanWindDir.xy;
    float2 across = float2(-w.y, w.x);
    float2 rel = xz - _OceanShipCenter.xy;
    float u = dot(rel, w);       // downwind distance from the hull centre
    float v = dot(rel, across);  // sideways distance

    float2 ax = _OceanShipAxis.xy;
    float s = abs(dot(ax, across));
    float c = abs(dot(ax, w));
    float halfV = s * _OceanShipSize.x * 0.5 + c * _OceanShipSize.y * 0.5; // hull width seen by the waves
    float halfU = c * _OceanShipSize.x * 0.5 + s * _OceanShipSize.y * 0.5; // hull depth along the waves

    float side = 1.0 - smoothstep(halfV * 0.55, halfV * 1.15, abs(v));
    float start = smoothstep(-halfU * 0.6, halfU * 0.1, u);                // ramps up across the hull
    float fade = exp(-max(0.0, u - halfU * 0.1) / max(_OceanShipSize.w, 1.0)); // calm zone fades downwind
    // shadow widens slowly behind the ship (diffraction)
    float spread = 1.0 - smoothstep(halfV * 0.55 + u * 0.15, halfV * 1.15 + u * 0.3, abs(v));
    float shelter = max(side, spread * step(0.0, u)) * start * fade;
    return 1.0 - _OceanShipSize.z * saturate(shelter);
}

// 1 = open water, lower = calm: the hull's shelter (ship at rest) and the trail it leaves along its path
float OceanShelter(float2 xz)
{
    return min(OceanHullShelter(xz), 1.0 - _ShipTrailCalm * OceanTrailSample(xz).x);
}

// Dynamic waves around the ship (set by ShipWake.cs): x = height, z = foam, w = blast calm
TEXTURE2D(_ShipWakeTex); SAMPLER(sampler_ShipWakeTex);
float4 _ShipWakeParams;  // xy = grid origin (world xz), z = 1 / grid size, w = enabled
float4 _ShipWakeTexel;   // x = cell size (m)

float4 OceanWakeSample(float2 xz)
{
    if (_ShipWakeParams.w < 0.5) return 0;
    float2 uv = (xz - _ShipWakeParams.xy) * _ShipWakeParams.z;
    float2 e = min(uv, 1.0 - uv);
    float fade = saturate(min(e.x, e.y) / 0.08); // fades out toward the grid edge
    if (fade <= 0.0) return 0;
    return SAMPLE_TEXTURE2D_LOD(_ShipWakeTex, sampler_ShipWakeTex, uv, 0) * fade;
}

// Ship wave height smoothed to the ocean mesh's cell size: crests shorter than a triangle would otherwise
// break into sharp facets (the mesh can only show what its vertices sample)
float OceanWakeHeightForMesh(float2 xz, float cell, float h)
{
    if (cell <= _ShipWakeTexel.x * 1.5) return h;
    float r = cell * 0.5;
    float sum = h * 2.0
              + OceanWakeSample(xz + float2(r, 0)).x + OceanWakeSample(xz - float2(r, 0)).x
              + OceanWakeSample(xz + float2(0, r)).x + OceanWakeSample(xz - float2(0, r)).x;
    return sum / 6.0;
}

float _OceanNoSkip;   // M8.5 (PerfSweep "oceanSkips"): 1 = no pixel skips anything, to compare
float2 OceanWakeSlope(float2 xz)
{
    if (_ShipWakeParams.w < 0.5) return 0;
    float e = max(_ShipWakeTexel.x, 0.05);
    // M8.5: off the wake's grid by more than the step all four taps are 0 (each fades to 0 at the grid's edge):
    // most of the sea does not take them
    float2 uv = (xz - _ShipWakeParams.xy) * _ShipWakeParams.z;
    float2 edge = min(uv, 1.0 - uv);
    float2 slope = 0.0;
    [branch] if (_OceanNoSkip > 0.5 || min(edge.x, edge.y) > -e * _ShipWakeParams.z)
    {
        float hx = OceanWakeSample(xz + float2(e, 0)).x - OceanWakeSample(xz - float2(e, 0)).x;
        float hz = OceanWakeSample(xz + float2(0, e)).x - OceanWakeSample(xz - float2(0, e)).x;
        slope = float2(hx, hz) / (2.0 * e);
    }
    return slope;
}

// Hull masks (set by ShipHull.cs): hide the water surface inside every ship (up to OCEAN_MAX_HULLS)
#define OCEAN_MAX_HULLS 20   // ShipHull.MaxMaskedHulls
float4x4 _OceanHullsWorldToLocal[OCEAN_MAX_HULLS];
float4 _OceanHullsParams[OCEAN_MAX_HULLS];   // zMin, zMax, bottomY, topY (ship local space)
float4 _OceanHullsParams2[OCEAN_MAX_HULLS];  // x = enabled, y = centerX, z = waterlineY, w = deckY
float4 _OceanHullsParams3[OCEAN_MAX_HULLS];  // xy = the hull shell's z range: the over-deck mask stops there
// per hull 16 slices x 8 levels: [slice * 8 + level], levels: keel, half draft, waterline, deck, then the hull shell
// above the deck at deck + 0, 1, 2, 3 m (ShipHull.Levels; MECHANICS.md M8.7)
#define OCEAN_HULL_LEVELS 8
#define OCEAN_HULL_STRIDE (16 * OCEAN_HULL_LEVELS)
float _OceanHullsWidths[OCEAN_MAX_HULLS * OCEAN_HULL_STRIDE];

// --- Bow wave and the foam along the sides of a moving ship (every ship; MECHANICS.md M8.3)
float4 _OceanHullsBow[OCEAN_MAX_HULLS];   // xy = stem at the waterline (world x, z), zw = forward (world x, z)
float4 _OceanHullsWave[OCEAN_MAX_HULLS];  // x = crest height (m), y = speed (0..1 of the full bow wave), z = stem (local z), w = hull length (m)

// Which hulls are near a point of the sea, a bit each: a 32 x 32 grid over the fleet, made once a frame (ShipHull.PushGrid).
// A cell holds every hull whose box of OceanNearHulls touches it, and all of a hull's own work is inside that box: the
// loops below go over these hulls only, none for most of the sea (20 hulls in every pixel several times over before)
#define OCEAN_HULL_GRID 32   // ShipHull.GridCells
float4 _OceanHullGrid[OCEAN_HULL_GRID * OCEAN_HULL_GRID / 4];
float4 _OceanHullGridAt;     // xy = the corner (world x, z), zw = cells in a metre
uint OceanHullsAt(float2 xz)
{
    float2 c = (xz - _OceanHullGridAt.xy) * _OceanHullGridAt.zw;
    if (any(c < 0.0) || any(c >= OCEAN_HULL_GRID)) return 0;
    uint i = (uint)c.y * OCEAN_HULL_GRID + (uint)c.x;
    return (uint)(_OceanHullGrid[i >> 2][i & 3] + 0.5);
}

// #118: is the point near any hull at all — one box per hull round all the hull's own work: bow wave and side foam
// (OceanHullSide: -8 m ahead .. length + 8 aft, 35 m off), hits on the sides, the water mask (-12 .. +12, 22 m). The
// margins are wider still: the callers ask with the undisplaced point or the displaced one (the waves shift it a few m).
// False for most of the sea: everything about the ships is skipped there with one cheap loop
bool OceanNearHulls(float2 xz)
{
    [loop] for (uint m = OceanHullsAt(xz); m != 0; m &= m - 1)
    {
        int h = (int)firstbitlow(m);
        float4 bow = _OceanHullsBow[h];
        float2 rel = xz - bow.xy;
        float aft = -dot(rel, bow.zw);
        if (aft > -18.0 && aft < _OceanHullsWave[h].w + 18.0 && abs(dot(rel, float2(bow.w, -bow.z))) < 42.0) return true;
    }
    return false;
}

// Where a point of the sea is by a hull: m aft of the stem (< 0: ahead of it), m off the side (0 inside),
// and the way the side faces (world x, z). False: far from this hull
bool OceanHullSide(int h, float2 xz, out float aft, out float off, out float2 outward)
{
    float4 bow = _OceanHullsBow[h];
    float4 wave = _OceanHullsWave[h];
    float2 right = float2(bow.w, -bow.z);
    float2 rel = xz - bow.xy;
    float lat = dot(rel, right);
    aft = -dot(rel, bow.zw);
    off = 0.0;
    outward = right;
    if (aft < -8.0 || aft > wave.w + 8.0 || abs(lat) > 35.0) return false;

    // The hull's width at the waterline (the slices run along the ship's local z; the bow may face either way)
    float4 prm = _OceanHullsParams[h];
    float stemToAft = wave.z > 0.5 * (prm.x + prm.y) ? -1.0 : 1.0;
    float len = max(prm.y - prm.x, 0.01);
    float f = saturate((wave.z + stemToAft * max(aft, 0.0) - prm.x) / len) * 15.0;
    int i = min((int)f, 14);
    float w0 = _OceanHullsWidths[h * OCEAN_HULL_STRIDE + i * OCEAN_HULL_LEVELS + 2];
    float w1 = _OceanHullsWidths[h * OCEAN_HULL_STRIDE + (i + 1) * OCEAN_HULL_LEVELS + 2];
    float hw = lerp(w0, w1, f - i) * saturate(aft / 1.5);         // the stem itself is sharp
    off = max(abs(lat) - hw, 0.0);
    float widening = stemToAft * (w1 - w0) * 15.0 / len;          // per metre aft: the bow's sides face forward
    outward = normalize((lat < 0.0 ? -right : right) + bow.zw * widening);
    return true;
}

// Sea waves breaking on the ships' sides, 0..1: where the water climbs the side above its waterline, most on the side
// that faces the waves. A swell the ship rides climbs nothing; the sea's own height is asked too, so a ship sunk deeper
// by its leaks has no constant ring in a calm. height — the surface above the mean sea, m
float OceanHullHit(float2 xz, float3 posWS, float height)
{
    float hit = 0.0;
    [loop] for (uint m = OceanHullsAt(xz); m != 0; m &= m - 1)
    {
        int h = (int)firstbitlow(m);
        float aft, off;
        float2 outward;
        if (!OceanHullSide(h, xz, aft, off, outward)) continue;
        float up = mul(_OceanHullsWorldToLocal[h], float4(posWS, 1.0)).y - _OceanHullsParams2[h].z;
        float climb = smoothstep(0.1, 1.0, min(up, height * 1.5));
        float facing = lerp(0.3, 1.0, saturate(0.5 - dot(outward, _OceanWindDir.xy)));
        float ends = saturate((aft + 2.0) / 2.0) * saturate((_OceanHullsWave[h].w + 3.0 - aft) / 3.0);
        // The higher it climbs, the farther off the side the broken water spreads
        hit = max(hit, climb * facing * ends * exp(-off / (0.7 + 2.0 * climb)));
    }
    return hit;
}

// x = height (m), y = foam of the bow wave, z = foam along the sides
float3 OceanHullWave(float2 xz)
{
    float3 sum = 0.0;
    [loop] for (uint m = OceanHullsAt(xz); m != 0; m &= m - 1)
    {
        int h = (int)firstbitlow(m);
        float4 wave = _OceanHullsWave[h];
        float speed = wave.y;
        if (speed < 0.02) continue;
        float aft, off;
        float2 outward;
        if (!OceanHullSide(h, xz, aft, off, outward)) continue;

        // The crest: piled up round the stem, then peeling off the sides in a V, wider and lower
        float back = max(aft, 0.0);
        float ahead = max(-aft, 0.0) / 3.2;
        float width = 2.0 + 0.1 * back;
        float across = (off - 0.2 * back) / width;
        float crest = exp(-across * across - ahead * ahead) * exp(-back / (0.28 * wave.w));
        sum.x += wave.x * crest;
        sum.y += speed * saturate(crest * 1.3);

        // The sides: a narrow strip of churned water, thickest by the bow, a little more under the stern
        float along = saturate(aft / 2.0) * saturate((wave.w + 2.0 - aft) / 4.0);
        float t = back / wave.w;
        sum.z += speed * along * exp(-off / 0.8) * (0.2 + 0.6 * exp(-t * 4.0) + 0.2 * t * t);
    }
    return sum;
}

// For the mesh: gone where its cells are too coarse to show the crest (it would jitter as the ship moves)
float OceanHullWaveHeightForMesh(float2 xz, float cell)
{
    float fade = saturate((3.0 - cell) / 2.0);
    return fade > 0.0 ? OceanHullWave(xz).x * fade : 0.0;
}

float2 OceanHullWaveSlope(float2 xz)
{
    float fade = saturate((500.0 - distance(_WorldSpaceCameraPos.xz, xz)) / 250.0);
    if (fade <= 0.0 || !OceanNearHulls(xz)) return 0;   // #118: three bow waves (each a loop over the hulls) only near one
    const float e = 0.3;
    float h0 = OceanHullWave(xz).x;
    return float2(OceanHullWave(xz + float2(e, 0)).x - h0, OceanHullWave(xz + float2(0, e)).x - h0) / e * fade;
}

// Mip level so the vertex never samples detail finer than the mesh can show.
// Mesh cell size grows roughly linearly with distance (~0.02 * distance for 384 segments).
float _OceanVertexCellFactor; // set by OceanSurface.cs (= 2*pi / segments)

float4 _OceanRadialStretch; // OceanSurface.cs: x from (m), y to (m), z the ring step's factor there (2026-12-10)

// The mesh cell's longer side at this distance: past x the rings step out up to z times farther apart
float OceanMeshCell(float distance)
{
    float st = _OceanRadialStretch.z > 1.0 ? 1.0 + (_OceanRadialStretch.z - 1.0) * smoothstep(_OceanRadialStretch.x, _OceanRadialStretch.y, distance) : 1.0;
    return max(distance * max(_OceanVertexCellFactor, 0.001) * st, 0.05);
}

float OceanVertexLod(float distance, float lengthScale)
{
    float cell = OceanMeshCell(distance);
    float texel = lengthScale / 256.0;
    return max(0.0, log2(cell / texel));
}

// windH: the shorter waves' height alone (cascades 1, 2) — the wind's chop over the long waves' base: the crests' foam
// and glow sit on it, not on the swell (#164, the user: the effects read the whole height, not the wind waves' over the swell)
float3 OceanSampleDisplacement(float2 xz, float distance, out float windH)
{
    // Long swell (cascade 0) passes under the ship; shorter waves are sheltered by the hull
    float shelter = OceanShelter(xz);
    float3 d = SAMPLE_TEXTURE2D_ARRAY_LOD(_OceanDisplacement, sampler_OceanDisplacement, xz / _OceanLengthScales.x, 0, OceanVertexLod(distance, _OceanLengthScales.x)).xyz;
    float3 shortWaves = SAMPLE_TEXTURE2D_ARRAY_LOD(_OceanDisplacement, sampler_OceanDisplacement, xz / _OceanLengthScales.y, 1, OceanVertexLod(distance, _OceanLengthScales.y)).xyz
                      + SAMPLE_TEXTURE2D_ARRAY_LOD(_OceanDisplacement, sampler_OceanDisplacement, xz / _OceanLengthScales.z, 2, OceanVertexLod(distance, _OceanLengthScales.z)).xyz;
    // The map's sea zones (M8.12): calm by the shore and in closed water, higher over the shelf, the short waves more
    // (the CPU heights do the same: OceanFFT.WaveScaleAt)
    float4 zone = OceanZones(xz);
    float4 wake = OceanWakeSample(xz);
    shortWaves *= shelter * zone.z * (1.0 - wake.w);
    windH = shortWaves.y;
    d = d * zone.y + shortWaves;
    float cell = OceanMeshCell(distance);   // the rings step out farther away (OceanSurface, 2026-12-10)
    d.y += OceanWakeHeightForMesh(xz, cell, wake.x) + OceanHullWaveHeightForMesh(xz, cell);
    return d;
}
float3 OceanSampleDisplacement(float2 xz, float distance) { float windH; return OceanSampleDisplacement(xz, distance, windH); }

float3 OceanDisplacedWorldPos(float3 positionOS, out float2 baseXZ, out float height, out float windH)
{
    float3 wp = TransformObjectToWorld(positionOS);
    baseXZ = wp.xz;
    float dist = distance(_WorldSpaceCameraPos.xz, wp.xz);
    float3 d = OceanSampleDisplacement(wp.xz, dist, windH);
    height = d.y;
    return wp + d;
}
float3 OceanDisplacedWorldPos(float3 positionOS, out float2 baseXZ, out float height)
{
    float windH;
    return OceanDisplacedWorldPos(positionOS, baseXZ, height, windH);
}

// The sea reaches the horizon, far past the camera's far plane: there its depth is pinned just in front of that plane
// instead of being clipped away (OceanSurface.horizonRadius). Take the fog from the z before this
float4 OceanPinToFarPlane(float4 positionCS)
{
#if UNITY_REVERSED_Z
    positionCS.z = max(positionCS.z, 1e-7 * positionCS.w);
#else
    positionCS.z = min(positionCS.z, (1.0 - 1e-6) * positionCS.w);
#endif
    return positionCS;
}

// Per-pixel normal from the summed slope derivatives (hardware mips handle filtering)
// turbulenceReach (#118): the turbulence (for the crests' foam only) is read only nearer than this to the camera, m;
// past it 1 — the foam that needs it has faded out there anyway (Ocean.shader passes its foam's reach)
float3 OceanNormal(float2 xz, out float4 turbulence, float turbulenceReach, float shortWaveScale)
{
    float2 uv0 = xz / _OceanLengthScales.x;
    float2 uv1 = xz / _OceanLengthScales.y;
    float2 uv2 = xz / _OceanLengthScales.z;

    float shelter = OceanShelter(xz);
    // keep a little ripple even in the calmest spot
    float rippleShelter = lerp(0.35, 1.0, shelter);
    // The map's sea zones (M8.12): lower by the shore and in closed water (and so less steep), higher and steeper over
    // the shelf; the wind still ruffles the water everywhere
    float4 zone = OceanZones(xz);
    float shoal = min(zone.z, 1.0);
    float camDist = distance(_WorldSpaceCameraPos.xz, xz);
    float windWeight = shelter * zone.z * shortWaveScale;
    float4 der = SAMPLE_TEXTURE2D_ARRAY(_OceanDerivatives, OCEAN_WAVES_SAMPLER, uv0, 0) * zone.y
               + SAMPLE_TEXTURE2D_ARRAY(_OceanDerivatives, OCEAN_WAVES_SAMPLER, uv1, 1) * windWeight;
    // #118: the ripples (12 m) fade out over the last third of their reach and are not read past it
    float rippleWeight = rippleShelter * max(shoal, 0.6) * (1.0 - _OceanRippleCut) * shortWaveScale;
    if (_OceanRippleReach > 0.0) rippleWeight *= saturate((_OceanRippleReach - camDist) / (0.35 * _OceanRippleReach));
    float2 dx2 = ddx(uv2), dy2 = ddy(uv2);
    [branch] if (rippleWeight > 0.0)
        der += SAMPLE_TEXTURE2D_ARRAY_GRAD(_OceanDerivatives, OCEAN_WAVES_SAMPLER, uv2, 2, dx2, dy2) * rippleWeight;

    // (the ripples' turbulence, .z, was read too and used nowhere: 1 now)
    // The texture's level from the gradients outside the branch: a branch cannot take them itself
    float2 dx0 = ddx(uv0), dy0 = ddy(uv0), dx1 = ddx(uv1), dy1 = ddy(uv1);
    turbulence = float4(1.0, 1.0, 1.0, shelter);
    [branch] if (camDist < turbulenceReach)
    {
        turbulence.x = lerp(1.0, SAMPLE_TEXTURE2D_ARRAY_GRAD(_OceanDisplacement, OCEAN_WAVES_SAMPLER, uv0, 0, dx0, dy0).w, shoal);
        turbulence.y = lerp(1.0, SAMPLE_TEXTURE2D_ARRAY_GRAD(_OceanDisplacement, OCEAN_WAVES_SAMPLER, uv1, 1, dx1, dy1).w, shelter * shoal * shortWaveScale);
    }

    float2 slope = float2(der.x / (1.0 + der.z), der.y / (1.0 + der.w)) + OceanWakeSlope(xz) + OceanHullWaveSlope(xz);
    return normalize(float3(-slope.x, 1.0, -slope.y));
}

float3 OceanNormal(float2 xz, out float4 turbulence) { return OceanNormal(xz, turbulence, 1e9, 1.0 - OceanWakeSample(xz).w); }

// Hull masks: hide the water surface inside every ship (arrays above)

// Hull footprint at deck level, conservative: the narrower of the waterline and deck widths,
// so parts sticking out above the waterline (head rails, channels, galleries) are not included.
float OceanHullWidthAtSlice(int h, int s)
{
    float w2 = _OceanHullsWidths[h * OCEAN_HULL_STRIDE + s * OCEAN_HULL_LEVELS + 2];
    float w3 = _OceanHullsWidths[h * OCEAN_HULL_STRIDE + s * OCEAN_HULL_LEVELS + 3];
    return min(w2, w3);
}

// Over the deck (up = metres above deckY): the hull shell's width at that height, the narrower of the level there
// and the one above it, so a stern or bow that is wide above a narrow waterline is covered (the deck there stays dry) and the
// mask still never pokes out of a side that leans in (tumblehome)
float OceanHullWidthAboveDeck(int h, int s, float up)
{
    int k = min((int)(up + 0.5), 2);   // level k is the band deck + k +-0.5 m
    int b = h * OCEAN_HULL_STRIDE + s * OCEAN_HULL_LEVELS + 4 + k;
    return min(_OceanHullsWidths[b], _OceanHullsWidths[b + 1]);
}

// Water is hidden from the waterline up. Below the waterline the hull itself occludes the water inside.
// Between the waterline and the deck the gun ports are open holes, so water inside must be hidden there too;
// that band uses an extra inset so the mask never pokes out of the hull side (no "hole" in the sea).
#define OCEAN_GUNDECK_INSET 0.3
bool OceanInsideOneHull(int h, float3 positionWS)
{
    if (_OceanHullsParams2[h].x < 0.5) return false;
    float4 prm = _OceanHullsParams[h];
    float4 prm2 = _OceanHullsParams2[h];
    float3 p = mul(_OceanHullsWorldToLocal[h], float4(positionWS, 1.0)).xyz;
    float t = (p.z - prm.x) / max(prm.y - prm.x, 0.01);
    if (t < 0.0 || t > 1.0 || p.y < prm2.z || p.y > prm.w) return false;
    float f = t * 15.0;
    int i = min((int)f, 14);
    float halfWidth = min(OceanHullWidthAtSlice(h, i), OceanHullWidthAtSlice(h, i + 1)); // no overshoot at the bow/stern
    if (p.y >= prm2.w)
    {
        float4 prm3 = _OceanHullsParams3[h];
        if (p.z < prm3.x || p.z > prm3.y) return false;
        float up = p.y - prm2.w;
        halfWidth = min(OceanHullWidthAboveDeck(h, i, up), OceanHullWidthAboveDeck(h, i + 1, up));
    }
    else if (p.y < prm2.w - 0.2) halfWidth -= OCEAN_GUNDECK_INSET;
    return abs(p.x - prm2.y) < halfWidth;
}

bool OceanInsideHull(float3 positionWS)
{
    [loop] for (uint m = OceanHullsAt(positionWS.xz); m != 0; m &= m - 1)
    {
        int h = (int)firstbitlow(m);
        // #118: a box round the hull first (stem and heading as the bow wave's, OceanHullSide), the matrix only in it.
        // Wide margins: the stern's galleries hang past the waterline's length, a beam is at most ~16 m, a heeled hull leans out by its height
        float4 bow = _OceanHullsBow[h];
        float2 rel = positionWS.xz - bow.xy;
        float aft = -dot(rel, bow.zw);
        if (aft < -12.0 || aft > _OceanHullsWave[h].w + 12.0 || abs(dot(rel, float2(bow.w, -bow.z))) > 22.0) continue;
        if (OceanInsideOneHull(h, positionWS)) return true;
    }
    return false;
}

// --- The ships in the sea's mirror (#165, Ship/ShipMirror.cs; per masked hull h, the ship's local space)
#define OCEAN_MIRROR_MASTS 4
float4 _OceanMirrorBoxMin[OCEAN_MAX_HULLS];   // xyz: the box round the hull, rig and bowsprit; w: standing masts
float4 _OceanMirrorBoxMax[OCEAN_MAX_HULLS];   // w: how much of SSR she has in SSR mode (the ships nearest to the camera), 0 = her shape alone
float4 _OceanMirrorRound[OCEAN_MAX_HULLS];    // xy: the box's middle (world x, z), z: the radius² round it
float4 _OceanMirrorMast[OCEAN_MAX_HULLS * OCEAN_MIRROR_MASTS];       // x, z, foot y, top y
float4 _OceanMirrorSail[OCEAN_MAX_HULLS * OCEAN_MIRROR_MASTS];       // the set square sails: bottom y, top y, half-width there
float4 _OceanMirrorSailDepth[OCEAN_MAX_HULLS * OCEAN_MIRROR_MASTS];  // x: half-depth fore and aft (bracing, belly)
float _OceanMirrorHulls;  // a bit for each hull that can be in the mirror of this view at all (ShipMirror.InView)
float _OceanShipMirror;   // 0 off, 1 shape, 2 SSR (GameSettings.ShipMirror)
float _OceanIslandMirror; // the islands' (and icebergs'), the same levels (#169, GameSettings.IslandMirror)
float _OceanShipMirrorCalm;    // how far toward up the mirror of the ships and the islands takes the sea's normal (GameSettings.ShipMirrorCalm)
float _OceanShipMirrorBoost;   // × their Fresnel (GameSettings.ShipMirrorBoost)

// The ray's span inside an axis box (t0 < t1 when it goes through)
float2 OceanRayBox(float3 o, float3 invD, float3 lo, float3 hi)
{
    float3 a = (lo - o) * invD, b = (hi - o) * invD;
    float3 n = min(a, b), f = max(a, b);
    return float2(max(max(n.x, n.y), max(n.z, 0.0)), min(min(f.x, f.y), f.z));
}

// The broadside's existing parcels supply a few low-frequency smoke shapes for the water mirror.
#define POWDER_MIRROR_CAPACITY 12
int _PowderMirrorCount;
int _PowderSmokeMirrorMode; // 0 off, 1 silhouette, 2 screen-space with silhouette fallback
int _PowderScreenSmokeEnabled;
int _GunSmokeOptimization; // SmokeOptimization in GunSmoke.cs
#define GUN_SMOKE_LOCAL_REFLECTION 1
#define GUN_SMOKE_SPRITE_LIGHTING 2
#define GUN_SMOKE_COMPOSITE_FAST_PATH 128
#define GUN_SMOKE_LOW_DETAIL 256
#define GUN_SMOKE_DISTANCE_LOD 512
float2 _GunSmokeLodRangeSq;
half4 _PowderSmokeLowTint;
half2 _PowderSmokeLowLight;

half3 GunSmokeLowDiffuse(half3 sky, half3 sun)
{
    half luminance = dot(sun, half3(0.2126h, 0.7152h, 0.0722h));
    return _PowderSmokeLowTint.rgb * (max(sky, 0.0h) * _PowderSmokeLowLight.x + luminance * _PowderSmokeLowLight.y);
}

float GunSmokeDistanceLod(float3 positionWS)
{
    float3 offset = positionWS - _WorldSpaceCameraPos;
    return smoothstep(_GunSmokeLodRangeSq.x, _GunSmokeLodRangeSq.y, dot(offset, offset));
}
TEXTURE2D(_PowderScreenSmoke); SAMPLER(sampler_PowderScreenSmoke);
float4 _PowderMirrorCentres[POWDER_MIRROR_CAPACITY];
float4 _PowderMirrorRadii[POWDER_MIRROR_CAPACITY];
float4 _PowderMirrorReceivers[POWDER_MIRROR_CAPACITY];
float4 _PowderMirrorWater;
float3 _PowderMirrorMin, _PowderMirrorMax;

float OceanMirrorPowder(float3 origin, float3 ray, float stop, out float sampleDistance, out float reflectionFade)
{
    sampleDistance = 0.0;
    reflectionFade = 1.0;
    bool localReflection = (_GunSmokeOptimization & GUN_SMOKE_LOCAL_REFLECTION) != 0;
    if (localReflection && (any(origin.xz < _PowderMirrorWater.xy) || any(origin.xz > _PowderMirrorWater.zw))) return 0.0;
    float3 inverseRay = lerp(-1.0, 1.0, step(0.0, ray)) / max(abs(ray), 1e-5);
    float2 span = OceanRayBox(origin, inverseRay, _PowderMirrorMin, _PowderMirrorMax);
    span.y = min(span.y, stop);
    if (span.y <= span.x) return 0.0;

    float optical = 0.0, unfadedOptical = 0.0;
    [loop] for (int i = 0; i < min(_PowderMirrorCount, POWDER_MIRROR_CAPACITY); i++)
    {
        float fade = 1.0;
        if (localReflection)
        {
            float4 receiver = _PowderMirrorReceivers[i];
            float2 delta = origin.xz - receiver.xy;
            float distanceSq = dot(delta, delta);
            if (distanceSq >= receiver.w) continue;
            fade = 1.0 - smoothstep(receiver.z, receiver.w, distanceSq);
        }
        float4 cloud = _PowderMirrorCentres[i];
        float3 scale = _PowderMirrorRadii[i].xyz;
        float3 q = (origin - cloud.xyz) * scale, d = ray * scale;
        float a = dot(d, d);
        float closest = -dot(q, d) / max(a, 1e-8);
        float3 at = q + d * closest;
        float radial = 1.0 - dot(at, at);
        if (radial <= 0.0) continue;
        float reach = sqrt(radial / max(a, 1e-8));
        float start = max(span.x, closest - reach), end = min(span.y, closest + reach);
        float unfaded = cloud.w * radial * radial * saturate((end - start) / max(2.0 * reach, 1e-3));
        float weight = fade * unfaded;
        unfadedOptical += unfaded;
        optical += weight;
        sampleDistance += weight * (0.5 * (start + end));
    }
    sampleDistance /= max(optical, 1e-4);
    if (localReflection) reflectionFade = saturate(optical / max(unfadedOptical, 1e-4));
    return 1.0 - exp2(-optical);
}

half4 OceanScreenPowder(float3 positionWS)
{
    float4 clip = TransformWorldToHClip(positionWS);
    if (clip.w <= 0.0) return 0.0h;
    float2 uv = ComputeScreenPos(clip).xy / clip.w;
    if (any(uv <= 0.0) || any(uv >= 1.0)) return 0.0h;
    half4 smoke = SAMPLE_TEXTURE2D_LOD(_PowderScreenSmoke, sampler_PowderScreenSmoke, uv, 0);
    float2 edge = saturate(min(uv, 1.0 - uv) / 0.06);
    return half4(smoke.rgb / max(smoke.a, 0.001h), smoke.a * (half)(edge.x * edge.y));
}

// Inside the hull's shape: from the waterline to the bulwark over the deck, the mask's widths
bool OceanMirrorInHull(int h, float3 p)
{
    float4 prm = _OceanHullsParams[h], prm2 = _OceanHullsParams2[h];
    float t = (p.z - prm.x) / max(prm.y - prm.x, 0.01);
    if (t < 0.0 || t > 1.0 || p.y < prm2.z - 0.3 || p.y > prm2.w + 1.3) return false;   // 1.3: ShipMirror.Bulwark
    int i = min((int)(t * 15.0), 14);
    float wl = lerp(_OceanHullsWidths[h * OCEAN_HULL_STRIDE + i * OCEAN_HULL_LEVELS + 2],
                    _OceanHullsWidths[h * OCEAN_HULL_STRIDE + (i + 1) * OCEAN_HULL_LEVELS + 2], frac(t * 15.0));
    float wd = lerp(_OceanHullsWidths[h * OCEAN_HULL_STRIDE + i * OCEAN_HULL_LEVELS + 3],
                    _OceanHullsWidths[h * OCEAN_HULL_STRIDE + (i + 1) * OCEAN_HULL_LEVELS + 3], frac(t * 15.0));
    float w = p.y < prm2.w ? lerp(wl, wd, saturate((p.y - prm2.z) / max(prm2.w - prm2.z, 0.1))) : wd;
    return abs(p.x - prm2.y) < w + 0.1;
}

// Is any ship's box on the reflected ray (from pos along R): the nearest span (t0, t1) and its hull, -1 none
int OceanMirrorShipBox(float3 pos, float3 R, out float2 span)
{
    span = float2(1e9, -1.0);
    int best = -1;
    [loop] for (uint m = (uint)(_OceanMirrorHulls + 0.5); m != 0; m &= m - 1)
    {
        int h = (int)firstbitlow(m);
        if (_OceanHullsParams2[h].x < 0.5 || _OceanMirrorBoxMax[h].y <= _OceanMirrorBoxMin[h].y) continue;
        // a fleet of 20: the ray passes by most ships' circle on the sea, no matrix for those
        float2 to = _OceanMirrorRound[h].xy - pos.xz;
        float r2 = _OceanMirrorRound[h].z, side = to.x * R.z - to.y * R.x;
        if (side * side > r2 * dot(R.xz, R.xz) || (dot(to, R.xz) < 0.0 && dot(to, to) > r2)) continue;
        float4x4 M = _OceanHullsWorldToLocal[h];
        float3 o = mul(M, float4(pos, 1.0)).xyz, d = mul((float3x3)M, R);
        float2 s = OceanRayBox(o, 1.0 / (d + 1e-6), _OceanMirrorBoxMin[h].xyz, _OceanMirrorBoxMax[h].xyz);
        if (s.x < s.y && s.x < span.x) { span = s; best = h; }
    }
    return best;
}

// The shape of ship h on the ray: the nearest of the hull, a mast or its sails. t of the hit (-1 none), what it is:
// 0 hull, 1 mast, 2 sail
float OceanMirrorShape(int h, float3 pos, float3 R, float2 span, out int what)
{
    what = -1;
    float4x4 M = _OceanHullsWorldToLocal[h];
    float3 o = mul(M, float4(pos, 1.0)).xyz, d = mul((float3x3)M, R);
    float3 invD = 1.0 / (d + 1e-6);
    float best = 1e9;
    // the hull: its box, then 10 points through it (the mask's widths taper it to the stem and the stern)
    float4 prm = _OceanHullsParams[h], prm2 = _OceanHullsParams2[h];
    float beam = _OceanMirrorBoxMax[h].x - prm2.y;
    float2 hs = OceanRayBox(o, invD, float3(prm2.y - beam, prm2.z - 0.3, prm.x), float3(prm2.y + beam, prm2.w + 1.3, prm.y));
    [branch] if (hs.x < hs.y)
    {
        [loop] for (int k = 0; k < 10; k++)
        {
            float t = lerp(hs.x, hs.y, (k + 0.5) / 10.0);
            if (OceanMirrorInHull(h, o + d * t)) { best = t; what = 0; break; }
        }
    }
    int masts = min((int)_OceanMirrorBoxMin[h].w, OCEAN_MIRROR_MASTS);
    for (int m = 0; m < masts; m++)
    {
        int k = h * OCEAN_MIRROR_MASTS + m;
        float4 ma = _OceanMirrorMast[k];
        // the mast: a pole 0.45 m round (in plan, the circle the ray goes by)
        float2 oc = o.xz - ma.xy, dd = d.xz;
        float A = dot(dd, dd), B = dot(oc, dd), C = dot(oc, oc) - 0.45 * 0.45;
        float disc = B * B - A * C;
        if (disc > 0.0 && A > 1e-6)
        {
            float t = (-B - sqrt(disc)) / A;
            float y = o.y + d.y * t;
            if (t > 0.0 && t < best && y > ma.z && y < ma.w) { best = t; what = 1; }
        }
        // the sails: a box round the trapezoid, then the trapezoid's width where the ray is in it
        float4 sa = _OceanMirrorSail[k];
        if (sa.y > sa.x)
        {
            float hw = max(sa.z, sa.w), dz = _OceanMirrorSailDepth[k].x;
            float2 ss = OceanRayBox(o, invD, float3(ma.x - hw, sa.x, ma.y - dz), float3(ma.x + hw, sa.y, ma.y + dz));
            if (ss.x < ss.y && ss.x < best)
            {
                [unroll] for (int q = 0; q < 3; q++)
                {
                    float t = lerp(ss.x, ss.y, q * 0.5);
                    float3 p = o + d * t;
                    float w = lerp(sa.z, sa.w, saturate((p.y - sa.x) / (sa.y - sa.x)));
                    if (abs(p.x - ma.x) < w) { if (t < best) { best = t; what = 2; } break; }
                }
            }
        }
    }
    return what >= 0 ? best : -1.0;   // the local space is the world's scale: t in m along R
}

// #118: the lattice's random values from a 256² texture (OceanFFT.FoamNoise, one texel a cell, bilinear): one read
// instead of four hashes. The smooth curve goes into where it is read, so the bilinear blend is the same smoothstep
// blend. Repeats every 256 cells (≥ 400 m of foam), the octaves' rotations hide it
TEXTURE2D(_OceanFoamNoiseTex); SAMPLER(sampler_OceanFoamNoiseTex);
float OceanValueNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    return SAMPLE_TEXTURE2D_LOD(_OceanFoamNoiseTex, sampler_OceanFoamNoiseTex, (i + u + 0.5) * (1.0 / 256.0), 0).r;
}

// Foam breakup noise: octaves rotated against each other, so the square grid of value noise never shows
float OceanFoamNoise(float2 p)
{
    const float2x2 r1 = float2x2(0.799, -0.602, 0.602, 0.799);   // 37 degrees
    const float2x2 r2 = float2x2(0.485, 0.875, -0.875, 0.485);   // -61 degrees
    return OceanValueNoise(mul(r1, p)) * 0.55
         + OceanValueNoise(mul(r2, p) * 2.3 + 17.1) * 0.3
         + OceanValueNoise(mul(r1, mul(r2, p)) * 5.1 + 41.3) * 0.15;
}


#endif
