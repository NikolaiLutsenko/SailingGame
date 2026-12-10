// The lightning's light (Weather/Lightning, set every frame): on the clouds, in the rain, in the sea's mirror.
// Plain HLSL: no URP includes. MECHANICS.md M17.11.
#ifndef SAILINGGAME_LIGHTNING_LIGHT
#define SAILINGGAME_LIGHTNING_LIGHT

float4 _FlashAt[4];    // xyz: the top of its bolt; w: its light now × the clouds' brightness
float4 _FlashLow;      // each flash: its bolt's lowest point, m: 0 — down to the sea; its own height — along under the clouds
float4 _FlashNear, _FlashFar;   // rgb: the light's colour right by it and far off (by the sun's height)
float4 _FlashInfo;     // x: how many; y: the bolts' streak on the sea

// By the distance from the lightning (2026-12-10, the user): violet by it, where the air itself glows;
// yellow far off; both whiter by day
float3 FlashColor(float r)
{
    return lerp(_FlashNear.rgb, _FlashFar.rgb, smoothstep(1500.0, 9000.0, r));
}

// Its light r m off: a bright heart, and a wide dim glow (the cloud scatters it far)
float3 FlashAtDistance(float r, float power)
{
    return FlashColor(r) * (power * (exp(-r / 1500.0) + 0.2 * exp(-r / 6000.0)));
}

// The light of all the flashes at a point
float3 FlashLight(float3 p)
{
    float3 sum = 0.0;
    int n = (int)_FlashInfo.x;
    [loop] for (int i = 0; i < n; i++)
    {
        float4 f = _FlashAt[i];
        float y = clamp(p.y, _FlashLow[i], f.y);   // the nearest point of its bolt
        sum += FlashAtDistance(length(p - float3(f.x, y, f.z)), f.w);
    }
    return sum;
}

// ... in the air along a ray (the rain): where it passes a flash the nearest, up to its end
float3 FlashAlong(float3 eye, float3 dir, float end)
{
    float3 sum = 0.0;
    int n = (int)_FlashInfo.x;
    [loop] for (int i = 0; i < n; i++)
    {
        float4 f = _FlashAt[i];
        float2 to = f.xz - eye.xz;
        float t = dot(to, dir.xz) / max(dot(dir.xz, dir.xz), 1e-4);
        float3 p = eye + dir * clamp(t, 0.0, end);
        float y = clamp(p.y, _FlashLow[i], f.y);
        sum += FlashAtDistance(length(p - float3(f.x, y, f.z)), f.w) * exp(-length(to) / 25000.0);
    }
    return sum;
}

// A bolt itself in the sea's mirror: how near the mirrored ray passes it
float3 FlashStreak(float3 pos, float3 R)
{
    float3 sum = 0.0;
    int n = (int)_FlashInfo.x;
    [loop] for (int i = 0; i < n; i++)
    {
        float4 f = _FlashAt[i];
        if (_FlashLow[i] > 0.0) continue;   // only the upright ones
        float2 to = f.xz - pos.xz;
        float t = dot(to, R.xz) / max(dot(R.xz, R.xz), 1e-4);
        float y = pos.y + R.y * t;
        if (t <= 0.0 || y > f.y) continue;
        float off = length(to - R.xz * t) / (40.0 + 0.02 * t);
        sum += float3(0.85, 0.8, 1.0) * (f.w * _FlashInfo.y * exp(-off * off) * exp(-t / 12000.0));
    }
    return sum;
}

#endif
