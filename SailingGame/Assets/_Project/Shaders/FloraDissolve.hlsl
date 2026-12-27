#ifndef FLORA_DISSOLVE_INCLUDED
#define FLORA_DISSOLVE_INCLUDED
// How a plant comes and goes (#333, #347): by tufts of its crown, not by a grid of pixels (the user, 2026-12-27: "half of the
// pixels, every other line"). The tufts are counted on the screen from the plant's foot, the same for its mesh and its picture:
// the two levels never overlap and leave no hole.

// xy: the foot, pixels; z: tufts a pixel
float3 FloraTufts(float3 foot, float size)
{
    float4 cs = TransformWorldToHClip(foot);
    float w = max(cs.w, 0.1);
    float metres = 2.0 * w / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y);   // in a pixel
    return float3((float2(cs.x, -cs.y) / w * 0.5 + 0.5) * _ScreenParams.xy, min(metres / (0.9 * clamp(size, 0.5, 3.0)), 0.4));
}

float FloraTuftHash(float2 p) { p = frac(p * float2(0.1031, 0.1030)); p += dot(p, p.yx + 33.33); return frac((p.x + p.y) * p.x); }

float FloraTuft(float2 p)
{
    float2 c = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(FloraTuftHash(c), FloraTuftHash(c + float2(1, 0)), f.x), lerp(FloraTuftHash(c + float2(0, 1)), FloraTuftHash(c + float2(1, 1)), f.x), f.y);
}

void FloraDissolve(half2 fade, float2 px, float3 tufts)
{
    [branch] if (fade.x < 1.0h || fade.y > 0.0h)
    {
        float2 q = (px - tufts.xy) * tufts.z + 64.0;
        float n = saturate((0.65 * FloraTuft(q) + 0.35 * FloraTuft(float2(q.x + q.y, q.y - q.x) * 1.7 + 19.0) - 0.5) * 1.5 + 0.5);
        // comes in where n < x, goes out where n >= y
        clip(((fade.x >= 1.0h || n < fade.x) && (fade.y <= 0.0h || n >= fade.y)) ? 1.0 : -1.0);
    }
}
#endif
