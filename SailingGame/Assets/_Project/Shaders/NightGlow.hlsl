#ifndef SAILINGGAME_NIGHT_GLOW_INCLUDED
#define SAILINGGAME_NIGHT_GLOW_INCLUDED

// Lanterns, gun flashes and fires at night, for the shaders that take no point lights of URP: the sails, the sea, the
// smoke. Filled by Weather/NightGlow; _GlowCount is 0 by day. MECHANICS.md -> M17.16

#define GLOW_MAX 12
float4 _GlowAt[GLOW_MAX];      // xyz: where (world); w: 1 / range², for sails and smoke
float4 _GlowLight[GLOW_MAX];   // rgb: colour × intensity; w: its share on the sea
float4 _GlowMore[GLOW_MAX];    // xy: a gun's flash: the way it points (world xz), 0 = all round; z: its share on the sails
float _GlowCount;

// Each ship's own lanterns, for her own sails
#define SHIP_LAMPS 12
#define SHIP_SLOTS 20
float4 _ShipLampAt[SHIP_LAMPS * SHIP_SLOTS];      // as _GlowAt
float4 _ShipLampLight[SHIP_LAMPS * SHIP_SLOTS];   // rgb
float _ShipLampsOn;

// What of a light reaches a point (near: m² that soften it close by), toLight: normalized
float3 GlowOf(float4 at, float3 light, float3 positionWS, float near, out float3 toLight)
{
    float3 d = at.xyz - positionWS;
    float d2 = max(dot(d, d), 1e-4);
    toLight = d * rsqrt(d2);
    float edge = saturate(1.0 - d2 * at.w);
    return light * (edge * edge / (d2 + near));
}

float3 GlowAt(int k, float3 positionWS, float near, out float3 toLight)
{
    return GlowOf(_GlowAt[k], _GlowLight[k].rgb, positionWS, near, toLight);
}

// A gun's flash lights only the sea on its own side of the hull: past the muzzle, not behind it
float GlowSeaSide(int k, float3 positionWS)
{
    float2 toward = _GlowMore[k].xy;
    return dot(toward, toward) > 0.25 ? smoothstep(-2.5, -1.0, dot(positionWS.xz - _GlowAt[k].xz, toward)) : 1.0;
}

#endif
