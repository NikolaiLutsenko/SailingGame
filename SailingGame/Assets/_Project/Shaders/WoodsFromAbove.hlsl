// The woods as a picture on the ground: the game's plants photographed from above (World/FarWoods), lit as the trees
// themselves. On the islands past the terrain (FarIsland.shader, MECHANICS.md M22.10) and on the terrain where the player has
// no trees (IslandTerrain.shader). Include after Lighting.hlsl, with WOODS_SAMPLER a repeating trilinear one.
#ifndef SAILINGGAME_WOODS_FROM_ABOVE
#define SAILINGGAME_WOODS_FROM_ABOVE

TEXTURE2D_ARRAY(_FarWoods);        // thick woods, trees far apart, palms: colour × cover, cover
TEXTURE2D_ARRAY(_FarWoodsShape);   // normal x, z, height and the crown's own shade, × cover
TEXTURE2D_ARRAY(_FarWoodsQueue);   // 1 the plant drawn first … 0 the last, or none
// the leaves' colour and light as FloraImpostor.shader has them (IslandFlora.PushTone)
float4 _FloraTone;
float _LeafSky, _CrownDepth;
float4 _FoliageParams;   // IslandFlora (x: the sun through the leaves)
#define WOODS_LIGHT 1.6h   // the user's knob, 2026-12-24

// The sun on the side of a ball that is seen: c — the cosine between the ways to the eye and to the sun. A crown afar
half BallSun(float c)
{
    float a = acos(clamp(c, -1.0, 1.0));
    return (half)(0.2122 * (sin(a) + (PI - a) * c));
}

half WoodsLeftFar(half cover, half share) { return saturate((1.0h - pow(max(1.0h - cover, 0.004h), share)) / max(cover, 0.004h)); }

// How much of a tile's plants is left when so many of them stand: whole crowns close to, their cover afar
half WoodsLeft(half queue, half cover, half share, half coarse)
{
    half near = smoothstep(-0.08h, 0.0h, queue - (1.0h - share)) * saturate(share * 12.0h);
    return lerp(near, WoodsLeftFar(cover, share), coarse);
}

struct Woods
{
    half3 leaves;    // colour × the crown's own shade
    half shade;      // that shade
    half covered;    // of the ground, as seen from here
    half shut;       // the ground's sun taken by the crown towards it
    half2 bend;      // the leaves' normal, x and z
};

// grow — the share of each tile's plants that stands here; dx, dy — of xz; facing — the cosine between the ground and the eye
float4 _SceneWorld;   // #354, global: the scene's zero in the career world, m, w 1; a battle map: 0

Woods WoodsAt(float2 xz, float2 dx, float2 dy, half3 grow, half facing)
{
    float2 p = (xz + _SceneWorld.xz) / 256.0;
    dx /= 256.0; dy /= 256.0;
    float px = max(length(abs(dx) + abs(dy)) * 256.0, 0.01);
    float flat = max(length(_MainLightPosition.xz), 1e-3), rise = _MainLightPosition.y / flat;
    float2 sunward = _MainLightPosition.xz / flat * (5.0 / 256.0);
    half coarse = (half)saturate(px / 3.0 - 0.5);
    // seen aslant, the crowns before a gap hide it: a ball shades 1 / cos as much ground as from above
    half aslant = 1.0h / max(facing, 0.15h) - 1.0h;
    half4 plants = 0.0h, shape = 0.0h;
    half beyond = 0.0h;
    [unroll] for (int s = 0; s < 3; s++)
        [branch] if (grow[s] > 0.004h)
        {
            half4 at = SAMPLE_TEXTURE2D_ARRAY_GRAD(_FarWoods, WOODS_SAMPLER, p, s, dx, dy);
            half4 form = SAMPLE_TEXTURE2D_ARRAY_GRAD(_FarWoodsShape, WOODS_SAMPLER, p, s, dx, dy);
            half queue = 0.0h;
            [branch] if (coarse < 1.0h) queue = SAMPLE_TEXTURE2D_ARRAY_GRAD(_FarWoodsQueue, WOODS_SAMPLER, p, s, dx, dy).r;
            half left = WoodsLeft(queue, at.a, grow[s], coarse);
            half4 round = SAMPLE_TEXTURE2D_ARRAY_LOD(_FarWoods, WOODS_SAMPLER, p, s, 5), roundForm = SAMPLE_TEXTURE2D_ARRAY_LOD(_FarWoodsShape, WOODS_SAMPLER, p, s, 5);
            half stand = round.a * WoodsLeftFar(round.a, grow[s]);
            half before = (1.0h - saturate(at.a * left)) * (1.0h - pow(max(1.0h - stand, 0.004h), aslant)) / max(round.a, 0.02h);
            plants += at * left + round * before;
            shape += form * left + roundForm * before;
            beyond += SAMPLE_TEXTURE2D_ARRAY_GRAD(_FarWoodsShape, WOODS_SAMPLER, p + sunward, s, dx, dy).b * left + roundForm.b * before;
        }
    Woods o;
    o.covered = min(plants.a, 1.0h);
    half4 crowns = half4(plants.rgb, shape.a) / max(plants.a, 0.02h);
    o.shade = clamp(crowns.a, 0.2h, 1.0h);
    o.leaves = lerp(crowns.rgb, dot(crowns.rgb, half3(0.2126h, 0.7152h, 0.0722h)).xxx, (half)_FloraTone.x) * (half3)_FloraTone.yzw;
    o.leaves *= pow(o.shade, (half)_CrownDepth) * 0.96h;
    // the crown 5 m towards the sun over this one: its shade; finer than a pixel — the mean of it
    o.shut = (half)saturate(((beyond - shape.b) * 40.0 - 5.0 * rise) / 5.0);
    o.shut = lerp(o.shut, (half)saturate(0.55 - 0.3 * rise) * o.covered, (half)saturate(px / 8.0 - 0.4));
    o.bend = (half2)((shape.rg / max(plants.a, 0.05h) - 0.5) * 2.0);
    return o;
}

// #333 (the user: "the light as near the trees' own as can be"): a crown is seen from its side, not from above as the tile: the
// sun on a ball by where the eye and the sun stand, the tile's leaves light and dark about that. V — to the eye; sunC — the sun
// that comes here; sky — the sky's light by (V.x × 0.2, 0.87 + V.y × 0.2, V.z × 0.2); px — m a pixel; hill — the hill's own shade
half3 WoodsLit(Woods o, float3 V, half facing, half3 sunC, half3 sky, float px, half hill)
{
    float3 L = _MainLightPosition.xyz;
    float2 bend = o.bend;
    half above = 0.284h * BallSun(L.y) + 0.79h * (half)max(L.y, 0.0), leaf = (half)saturate(dot(normalize(float3(bend.x, sqrt(saturate(1.0 - dot(bend, bend))) + 0.05, bend.y)), L));
    // the leaves' normals look mostly up (0.8 of 1, Resources/Trees), not out of a ball. The numbers are a fit to a wood of
    // the game's own trees seen and lit from all sides (error 0.023), with _FloraTops at 0.4 and 0.2
    half facingSun = (half)dot(V, L), high = (half)max(L.y, 0.0);
    half lit = 0.013h + 0.284h * BallSun(facingSun) + (0.897h - 0.106h * facing) * high * (1.0h + 0.25h * min(facingSun, 0.0h));
    lit *= lerp(clamp(leaf / max(above, 0.08h), 0.0h, 2.0h), 1.0h, (half)saturate(px / 6.0 - 0.3));
    half onSun = lerp(1.0h, o.shade, (half)_FoliageParams.z) / o.shade * hill;
    half3 wood = o.leaves * (sunC * (lit * onSun) + sky * ((half)_LeafSky * (1.106h - 0.093h * facing)));
    half toSun = (half)saturate(dot(-V, L));
    wood += o.leaves * sunC * half3(1.0h, 1.05h, 0.55h) * ((half)_FoliageParams.x * toSun * toSun * toSun * toSun * 0.8h * onSun * (0.3h + 0.7h * o.shade));
    return wood * WOODS_LIGHT;
}
#endif
