#ifndef SAILINGGAME_FIRE_COMMON_INCLUDED
#define SAILINGGAME_FIRE_COMMON_INCLUDED

// Colour of light from a glowing body at temperature T (kelvin), 0..1 per channel, max channel = 1
// (fit of the black-body curve: ~1000 K deep red, ~1800 K orange, ~3000 K yellow-white, 6500 K white).
float3 BlackbodyColor(float T)
{
    float t = clamp(T, 500.0, 12000.0) / 100.0;
    float r = t <= 66.0 ? 1.0 : saturate(1.2929 * pow(abs(t - 60.0), -0.1332));
    float g = t <= 66.0 ? saturate(0.3901 * log(t) - 0.6318) : saturate(1.1298 * pow(abs(t - 60.0), -0.0755));
    float b = t >= 66.0 ? 1.0 : (t <= 19.0 ? 0.0 : saturate(0.5432 * log(t - 10.0) - 1.1963));
    // Below ~1000 K the fit keeps too much green: fade it toward deep red
    g *= saturate((T - 600.0) / 900.0);
    return float3(r, g, b);
}

float FireHash(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float FireNoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    float a = FireHash(i), b = FireHash(i + float2(1, 0)), c = FireHash(i + float2(0, 1)), d = FireHash(i + 1);
    float2 u = f * f * (3 - 2 * f);
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}

// 3 octaves, rotated so no grid shows
float FireFbm(float2 p)
{
    const float2x2 rot = float2x2(0.8, -0.6, 0.6, 0.8);
    float s = 0.0, a = 0.5;
    for (int k = 0; k < 3; k++)
    {
        s += FireNoise(p) * a;
        p = mul(rot, p) * 2.03 + 1.7;
        a *= 0.5;
    }
    return s / 0.875;
}

#endif
