// The sea among the ice (World/IceRenderer, MECHANICS.md M21.6): dirty slush and little bits of ice between the floes, and
// far off the floes themselves, as a picture (the same floes as the slabs near the camera). Drawn by IceSlush.shader.
#ifndef ICE_ON_SEA_INCLUDED
#define ICE_ON_SEA_INCLUDED

#define ICE_SLUSH half3(0.60h, 0.68h, 0.72h)
#define ICE_LIGHT half3(0.92h, 0.94h, 0.96h)     // the lightest and the darkest floe, as IceFloes.shader
#define ICE_DARK half3(0.74h, 0.81h, 0.86h)
#define ICE_BIT_LIGHT half3(0.84h, 0.87h, 0.90h)   // the bits between them: greyer (2027-01-02, the user)
#define ICE_BIT_DARK half3(0.46h, 0.52h, 0.57h)
#define ICE_FOOT half3(0.42h, 0.80h, 0.85h)      // a floe's side, as _Foot of IceFloes.shader
#define ICE_PICTURE 1024.0   // texels a side of the pictures: World/IceRenderer.SpriteRes
#define ICE_WHOLE 0.95h      // covers so much: nothing of the sea is seen
float _IceSpriteTile;           // m
TEXTURE2D(_IceSpriteTex); SAMPLER(sampler_IceSpriteTex);
TEXTURE2D(_IceScatterTex);      // the same for the larger ones: floes of all sizes scattered, no rows
TEXTURE2D(_IceSpriteMiddles);   // the way from a texel to its floe's middle, 128 +- 127 = 24 m
TEXTURE2D(_IceScatterMiddles);
#include "IceThick.hlsl"
#include "IceMask.hlsl"
#include "IcePushed.hlsl"
TEXTURE2D(_IceLaneTex);
float4 _IceLaneRect;        // xy: the first texel; z: a texel, m; w: texels per side (0: none yet)
float _IceSlabReach;

// The picture's floes at uv by the ice's thickness: x — how much of one is here, y — its shade, z — its edge;
// far off, where the picture blurs, their share of the sea
float3 Pictured(Texture2D picture, float2 uv, float2 dx, float2 dy, float thick, out float blurred)
{
    float4 t = SAMPLE_TEXTURE2D_GRAD(picture, sampler_IceSpriteTex, uv, dx, dy);
    // seen flat along the sea a pixel is long and narrow: the sampler's 8 x anisotropy keeps it sharp
    float a = dot(dx, dx), b = dot(dy, dy);
    float texels = max(min(a, b), max(a, b) / 64.0) * 1024.0 * 1024.0;
    blurred = saturate((0.5 * log2(max(texels, 1e-6)) - 2.0) / 2.5);
    // its edge is a slope 3 texels wide: a pixel wide on the screen, however near
    float there = saturate((t.r - 0.5) / clamp(sqrt(texels) / 3.0, 0.02, 1.0) + 0.5) * smoothstep(-0.04, 0.04, thick * 1.08 - t.g);
    return float3(lerp(there, thick * 0.62, blurred), lerp(t.b, 0.5, blurred), lerp(t.a, 0.6, blurred));
}

// A ship's lane at a place: x — open water, y — ice pressed white
float2 Lane(float2 xz)
{
    float2 uv = (xz / _IceLaneRect.z - _IceLaneRect.xy) / _IceLaneRect.w;
    return any(uv <= 0.0) || any(uv >= 1.0) ? 0.0 : SAMPLE_TEXTURE2D_LOD(_IceLaneTex, sampler_LinearClamp, uv, 0).rg;
}

// The same at the middle of the picture's floe that is here: a floe is taken or left whole. The two layers of bits lie with uv's axes turned
float2 WayToMiddle(Texture2D middles, float2 uv)
{
    return (middles.Load(int3(frac(uv) * ICE_PICTURE, 0)).rg * 255.0 - 128.0) * (24.0 / 127.0);
}
float2 LaneOfFloe(Texture2D middles, float2 uv, float2 scale, float2 xz)
{
    return Lane(xz + (WayToMiddle(middles, uv) / scale).yx);
}

// 0: the floe is under the sea, 1: it floats. Each comes up in its own time
float Risen(float lane, float shade)
{
    float own = abs(frac(shade * 3.0) * 2.0 - 1.0);
    return saturate((lerp(0.3, 0.65, own) - lane) / 0.3);
}

// Its colour, a: how much of the sea it covers. xz: the place before the waves moved it; sheet: IceMaskDepth there;
// look: how it lies for the light, x: how much of it is a floe, flatter than the slush; y: how much is the side a floe
// turns to the camera; zw: which way that side faces (world xz), or on top how the floe is tipped
half4 IceOnSea(float2 xz, float sheet, out half4 look)
{
    look = 0.0h;
    float2 tile = xz / _IceSpriteTile, tx = ddx(tile), ty = ddy(tile);
    float thick = IceThick(xz);
    [branch] if (thick < 0.012) return 0.0h;
    float dist = distance(_WorldSpaceCameraPos.xz, xz), blurred;

    // a ship's lane: open water at once behind her, its edge the pieces' own, each whole; then they come up in it one
    // by one, dark at first. And white where her sides have crushed and pressed the ice
    float2 laneAt = abs((xz / _IceLaneRect.z - _IceLaneRect.xy) / max(_IceLaneRect.w, 1.0) - 0.5), l = 0.0;
    bool byShip = _IceLaneRect.w > 0.5 && max(laneAt.x, laneAt.y) < 0.5;
    float bitsUp = 1.0;
    if (byShip) l = Lane(xz);
    float open = smoothstep(0.0, 0.55, l.x);

    // more ice between the floes: pieces half their size, and little ones. Too small to see one by one far off, they
    // still hide the sea there: else it mirrored like open water beyond them (2027-01-02, the user)
    float2 share = 0.62 * saturate(thick * float2(1.7, 1.4));
    // (weaker than their true share, and none where the ice is thin: at full it lay as a white fog with soft edges)
    float thin = 0.6 * smoothstep(0.05, 0.4, thick);
    float3 all_ = float3(lerp(share.x, share.y, share.y) * (1.0 - open) * thin, 0.5, 0.6), bits = all_;
    UNITY_BRANCH
    if (dist < 800.0)
    {
        bits = Pictured(_IceScatterTex, tile.yx * 5.37 + 0.31, tx.yx * 5.37, ty.yx * 5.37, saturate(thick * 1.7), blurred);
        bits.x *= lerp(1.0, thin, blurred);
        const float2 half_ = float2(2.71, -2.71);
        float3 pieces = Pictured(_IceScatterTex, tile.yx * half_ + 0.57, tx.yx * half_, ty.yx * half_, saturate(thick * 1.4), blurred);
        pieces.x *= lerp(1.0, thin, blurred);
        UNITY_BRANCH
        if (byShip)
        {
            l = LaneOfFloe(_IceScatterMiddles, tile.yx * half_ + 0.57, half_, xz);
            bitsUp = Risen(LaneOfFloe(_IceScatterMiddles, tile.yx * 5.37 + 0.31, 5.37, xz).x, bits.y);
            float up = Risen(l.x, pieces.y);
            bits.x *= smoothstep(0.0, 0.4, bitsUp);
            pieces.x *= smoothstep(0.0, 0.4, up);
            bitsUp = lerp(bitsUp, up, pieces.x);
        }
        bits = lerp(bits, pieces, pieces.x);
        bits = lerp(bits, all_, smoothstep(500.0, 800.0, dist));
    }

    // the floes; where they blur, ever larger ones (else the far sea is plain grey). The slabs stand on their
    // own pictures: drawn only where those end
    float3 floe = 0.0;
    half foot = 0.0h;       // the lower part of its side, turquoise
    float2 way = 0.0;       // from here to its floe's middle, m
    UNITY_BRANCH
    if (dist > _IceSlabReach * 0.6)
    {
        floe = Pictured(_IceSpriteTex, tile, tx, ty, thick, blurred);
        UNITY_BRANCH
        if (blurred < 1.0) way = WayToMiddle(_IceSpriteMiddles, tile);
        if (byShip)
        {
            // those the ships have pushed: gone from their places, and drawn where they lie now
            float2 middle = xz + way;
            int2 cell = (int2)floor(middle / _IcePushRect.z), over;
            // nor are there any where a large floe lay before a ship moved it
            floe.x *= any(IcePushed(cell) != 0.0) || IceMaskRestDepth(sampler_LinearClamp, middle) > -1.5 ? 0.0 : 1.0;
            if (IceOver(xz, over))
            {
                float2 at = xz - IcePushed(over), atTile = at / _IceSpriteTile;
                float own;
                float3 moved = Pictured(_IceSpriteTex, atTile, tx, ty, IceThick(at), own);
                float2 ownWay = WayToMiddle(_IceSpriteMiddles, atTile);
                if (any((int2)floor((at + ownWay) / _IcePushRect.z) != over)) moved.x = 0.0;
                floe = lerp(floe, moved, moved.x);
                if (moved.x > 0.5) way = ownWay;
            }
        }
        // The slabs have a side that catches the low sun and the moon, and lie each a little its own way; the same here, or
        // they end at a line in the dark hours (2027-01-02, the user). As wide as a side of that height is seen from here
        UNITY_BRANCH
        if (blurred < 1.0)
        {
            float reach = length(way);
            float2 outward = -way / max(reach, 0.01), to = (_WorldSpaceCameraPos.xz - xz) / max(dist, 1.0);
            float wide = min((0.3 + dist * 0.0006) * dist / max(abs(_WorldSpaceCameraPos.y), 1.0), 1.6);
            wide = max(wide, 0.7 * sqrt(max(min(dot(tx, tx), dot(ty, ty)), 1e-12)) * _IceSpriteTile);      // no thinner than a pixel
            float toEdge = reach * (1.0 / max(floe.z, 0.05) - 1.0);
            float side = smoothstep(wide, wide * 0.4, toEdge) * saturate(dot(outward, to) * 1.6) * (1.0 - blurred);
            float2 tipped = (frac(floe.y * float2(7.3, 13.7)) - 0.5) * 0.22 * (1.0 - blurred);
            look.y = (half)side;
            foot = (half)(side * smoothstep(wide * 0.75, wide * 0.2, toEdge));
            look.zw = (half2)lerp(tipped, outward, side);
        }
        UNITY_BRANCH
        if (blurred > 0.0)
        {
            const float2x2 turn = float2x2(0.8, 0.6, -0.6, 0.8) / 5.3;
            float2 uv = mul(turn, tile), ux = mul(turn, tx), uy = mul(turn, ty);
            float most, whole;
            float3 larger = Pictured(_IceScatterTex, uv, ux, uy, thick, most);
            float3 largest = Pictured(_IceScatterTex, mul(turn, uv), mul(turn, ux), mul(turn, uy), thick, whole);
            floe = lerp(floe, lerp(larger, largest, most), blurred);
        }
        floe.x *= lerp(1.0, 1.0 - smoothstep(0.0, 0.55, l.x), blurred);     // blurred, no floe is its own: open water in the lane
        floe.x *= smoothstep(_IceSlabReach * 0.6, _IceSlabReach * 0.8, dist);
    }

    half slush = 0.35h * smoothstep(0.04, 0.5, thick) * (1.0 - smoothstep(0.0, 0.55, l.x)) * smoothstep(-0.5, -5.0, sheet);   // clear beside a large floe: its foot shows
    half3 albedo = ICE_SLUSH;
    const half3 sunk = half3(0.06, 0.20, 0.25);      // ice seen through the sea
    albedo = lerp(albedo, lerp(sunk, lerp(ICE_BIT_DARK, ICE_BIT_LIGHT, bits.y) * (1.0 - 0.1 * smoothstep(0.55, 0.95, bits.z)), smoothstep(0.15, 1.0, bitsUp)), bits.x * 0.9);
    albedo = lerp(albedo, lerp(ICE_DARK, ICE_LIGHT, floe.y) * (1.0 - 0.1 * smoothstep(0.55, 0.95, floe.z)), floe.x);
    look.yzw *= (half)floe.x;
    albedo = lerp(albedo, ICE_FOOT, foot * (half)floe.x);
    half alpha = max(slush, max(bits.x * 0.97, floe.x));

    half pressed = l.y * smoothstep(0.1, 0.4, thick) * (0.3 + 0.7 * bits.x);
    albedo = lerp(albedo, half3(0.82, 0.87, 0.90) * (0.85 + 0.15 * bits.y), pressed);
    alpha = max(alpha, pressed * 0.92);
    look.x = (half)floe.x;
    return half4(albedo, saturate(alpha / ICE_WHOLE));
}

// Lit as URP would a dull white thing (smoothness 0.12, a floe's side 0.35), what IceFloes.shader does to the slabs
half3 IceOnSeaLit(half3 albedo, half4 look, float3 N, float3 V, float3 L, half3 sun)
{
    // a low sun or moon lit the tipped floes and their sides more than the slabs': less of both the lower it stands
    // (2027-01-02, the user: evening and night)
    half low = (half)(1.0 - smoothstep(0.15, 0.5, L.y));
    look.zw *= lerp(1.0h - 0.45h * low, 1.0h, look.y);
    sun *= 1.0h - 0.3h * low * look.y;
    float3 up = lerp(float3(0.0, 1.0, 0.0), N, 0.35 * (1.0 - 0.7 * look.x));
    half3 n = (half3)normalize(float3(up.x + look.z, up.y * (1.0 - 0.75 * look.y), up.z + look.w));
    half3 sky = SampleSH(n);
    half edge = (half)(1.0 - saturate(dot(n, V)));
    edge *= edge;
    // the sun's or the moon's own shine: URP's DirectBRDFSpecular
    half rough = 1.0h - lerp(0.12h, 0.35h, look.y);
    rough *= rough;
    float3 H = normalize(L + V);
    float nh = saturate(dot(n, H)), lh = saturate(dot(L, H)), r2 = rough * rough, d = nh * nh * (r2 - 1.0) + 1.00001;
    half shine = (half)(0.04 * r2 / (d * d * max(0.1, lh * lh) * (rough * 4.0 + 2.0)));
    return sky * (albedo * 0.96h + 0.025h + 0.075h * edge * edge) + sun * (half)saturate(dot(n, L)) * (albedo * 0.96h + shine);
}

// Lanterns, gun flashes and fires on it at night, as on the sea (NightGlow.hlsl, M17.16)
half3 IceGlow(float3 posWS, float3 N)
{
    half3 sum = 0.0h;
    [loop] for (int k = 0; k < (int)_GlowCount; k++)
    {
        float3 d = _GlowAt[k].xyz - posWS;
        float d2 = dot(d, d);
        sum += (half3)(_GlowLight[k].rgb * (_GlowLight[k].w * GlowSeaSide(k, posWS) / (d2 + 9.0) * saturate(dot(N, d) * rsqrt(max(d2, 1e-4)))));
    }
    return sum;
}
#endif
