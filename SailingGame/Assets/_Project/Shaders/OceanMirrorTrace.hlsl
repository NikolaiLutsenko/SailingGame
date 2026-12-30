#ifndef SAILINGGAME_OCEAN_MIRROR_TRACE_INCLUDED
#define SAILINGGAME_OCEAN_MIRROR_TRACE_INCLUDED
#include "LandMelt.hlsl"

// What the sea mirrors besides the sky, traced from a point of its surface: used by the sea's pixel and by the mirror
// buffer's pass (Ocean.shader, #294), and the sea's reading of that buffer. Needs URP's Lighting, the scene's depth and
// colour, WeatherFog.hlsl

// #118: the scene's colour read at mip 0, usable inside a branch (SampleSceneColor takes gradients)
half3 OceanSceneColorLod(float2 uv)
{
    uv = ClampAndScaleUVForBilinear(UnityStereoTransformScreenSpaceTex(uv), _CameraOpaqueTexture_TexelSize.xy);
    return SAMPLE_TEXTURE2D_X_LOD(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, uv, 0).rgb;
}

// How much calmer the normal of the sky's reflection and the Fresnel is this far away (M19.18, Ocean.shader)
float OceanFarCalm(float dist) { return saturate((dist - 120.0) / 1400.0) * 0.55; }

// A2: under 4% of Fresnel (the sea seen steeply from above) nothing is traced; it fades in, no edge
half OceanMirrorSeen(half mirFresnel) { return smoothstep(0.035h, 0.045h, mirFresnel); }

// The smoke's: the ships' boost of the Fresnel goes at low angles, there it made the far smoke solid (the user)
half OceanSmokeFresnel(float fresnel) { return (half)saturate(fresnel * lerp(_OceanShipMirrorBoost, 1.0, saturate(fresnel))); }

// A mirror (its colour × how much it covers) over the sea's colour
half3 OceanLayMirror(half3 color, half3 underwater, half4 mirror, half fresnel)
{
    return color * (1.0h - mirror.a) + underwater * ((1.0h - fresnel) * mirror.a) + mirror.rgb * fresnel;
}

int _SeaMirrorOn, _SeaMirrorDivisor;
float4 _SeaMirrorRay0, _SeaMirrorRayX, _SeaMirrorRayY;   // the view ray at one metre of depth: 0 + X·u + Y·v (screen uv)

// #294, C1: a ship in the frame stands before the land that is mirrored: the nearest land to the side of her instead (the
// same forest or rock), not the shape's flat colour, which drew her outline into the mirror. a: found
half4 OceanMirrorLandBeside(float2 uv, float eye, float seaY)
{
    [loop] for (int n = 0; n < 8; n++)
    {
        float2 to = uv + float2((n & 1 ? -0.02 : 0.02) * (1 << (n >> 1)) * 1.25, 0.0);
        if (to.x < 0.01 || to.x > 0.99) continue;
        float2 pix = to * _ScaledScreenParams.xy;
        float there = LinearEyeDepth(LoadSceneDepth(uint2(pix)), _ZBufferParams);
        if (there < 0.5 * eye || there > 1.5 * eye || there > _ProjectionParams.z * 0.9) continue;
        float3 p = _WorldSpaceCameraPos + (_SeaMirrorRay0.xyz + _SeaMirrorRayX.xyz * to.x + _SeaMirrorRayY.xyz * to.y) * there;
        bool on;
        float2 m = MirrorMapAt(p.xz, on);
        if (!on || m.y >= 10.0 || p.y < seaY || p.y > max(m.x, 0.0) + 15.0) continue;
        // not on its edge: the half-size colour has the ship's or the sky's there
        float l = LinearEyeDepth(LoadSceneDepth(uint2(pix - float2(3.0, 0.0))), _ZBufferParams), r = LinearEyeDepth(LoadSceneDepth(uint2(pix + float2(3.0, 0.0))), _ZBufferParams);
        if (min(l, r) < 0.5 * eye || max(l, r) > _ProjectionParams.z * 0.9) continue;
        return half4(OceanSceneColorLod(to), 1.0h);
    }
    return 0.0h;
}

// What is round this place of the frame (2 pixels off): the half-size colour is mixed with it there. x: how much of it is the
// sky, 0..1; y: 1 when something stands well before eye (a pale rim along the sails)
float2 OceanFrameRound(float2 uv, float eye)
{
    float2 by = 0.0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float2 o = float2(k == 0 ? 2.0 : k == 1 ? -2.0 : 0.0, k == 2 ? 2.0 : k == 3 ? -2.0 : 0.0);
        float2 pix = clamp(uv * _ScaledScreenParams.xy + o, 0.0, _ScaledScreenParams.xy - 1.0);
        float there = LinearEyeDepth(LoadSceneDepth(uint2(pix)), _ZBufferParams);
        by.x += there > _ProjectionParams.z * 0.9 ? 0.25 : 0.0;
        by.y = max(by.y, there < 0.6 * eye ? 1.0 : 0.0);
    }
    return by;
}

// #294: the islands' shape lit as the land itself: its own normals and shade (the terrain's maps), the sun's side and the
// other, the crowns' lumps. Only where the frame cannot tell (past its edge, behind a ship)
Texture2D<float2> _MirrorLandNrm;     // IslandMap: the land's normals, xz
Texture2D<float4> _IslandAOTex;       // r: shade in the hollows, a: how wet the ground is
float4 _IslandAOParams;               // x: 1 / the map's size
float4 _SeaMirrorSide;                // the sky's light from the sides (SeaMirrorPass)

// The haze on a shape over the whole way, the camera to the water and on to it: the sea's own fog is not laid on the mirror
// (Ocean.shader), the frame's colours have theirs already. land: greyer and thinner, as LandFog (WeatherFog.hlsl)
half3 OceanMirrorHaze(half3 color, float3 Rm, float way, bool land)
{
#if defined(FOG_EXP)
    half k = exp2(-unity_FogParams.x * way);   // as URP's ComputeFogIntensity
#elif defined(FOG_EXP2)
    half k = exp2(-unity_FogParams.x * unity_FogParams.x * way * way);
#else
    half k = 1.0h;
#endif
    half3 fogC = WeatherFogColor(-Rm);
    if (land)
    {
        fogC = lerp(fogC, dot(fogC, half3(0.2126h, 0.7152h, 0.0722h)).xxx, (half)_LandHaze.x);
        k = lerp(k, 1.0h, (half)_LandHaze.y);
    }
    return lerp(fogC, color, k);
}

half3 OceanMirrorLand(float3 q, half3 skyUp, half3 skySide, half3 sun, float3 L, half3 iceColor)
{
    if (_MirrorMapInfo.y > 0.5) return iceColor * (skyUp + sun * (0.3h + 0.5h * (half)saturate(L.y)));
    float4 m = MirrorMapRaw(q.xz);
    float2 uv = saturate((q.xz - _MirrorMapParams.xy) * _IslandAOParams.x);
    float4 ground = _IslandAOTex.SampleLevel(sampler_MirrorMapTex, uv, 1);
    float2 nb = _MirrorLandNrm.SampleLevel(sampler_MirrorMapTex, uv, 2) * 2.0 - 1.0;
    float3 n = float3(nb.x, sqrt(saturate(1.0 - dot(nb, nb))), nb.y);
    // lumps of two sizes, from two sides by the height: by the plan alone they ran in stripes down a steep slope
    float2 fx = float2(q.x, q.y * 1.3), fz = float2(q.z, q.y * 1.3 + 57.0);
    float lump = 0.5 * (OceanValueNoise(fx * 0.05) + OceanValueNoise(fz * 0.05));
    float leaf = saturate(0.5 + 0.8 * (OceanValueNoise(fx * 0.22) + OceanValueNoise(fz * 0.22) - 1.0));
    half dry = (half)saturate((0.5 - ground.a) * 2.2);
    half3 bare = lerp(half3(0.075h, 0.105h, 0.030h), half3(0.17h, 0.155h, 0.065h), dry);   // grass
    bare = lerp(half3(0.42h, 0.36h, 0.25h), bare, (half)smoothstep(2.0, 4.5, m.x + lump));       // sand by the water
    bare = lerp(bare, half3(0.20h, 0.185h, 0.155h), (half)smoothstep(0.14, 0.30, 1.0 - n.y + (leaf - 0.5) * 0.08));   // rock on a steep slope
    half crown = (half)smoothstep(1.0, 5.0, m.w - m.x);
    half3 wood = lerp(half3(0.043h, 0.069h, 0.024h), half3(0.081h, 0.098h, 0.036h), saturate(dry + (half)(lump - 0.5) * 0.5h));
    half3 albedo = lerp(bare, wood, crown) * (half)lerp(0.65, 1.35, leaf);
    n = normalize(n + float3(leaf - 0.5, 0.0, lump - 0.5) * (1.1 * crown + 0.15));
    half lit = (half)saturate(dot(n, L)) * lerp(1.0h, 0.7h, crown);
    half open = (half)ground.r * lerp(1.0h, 0.6h, crown);
    return albedo * (lerp(skySide, skyUp, (half)saturate(n.y)) * open + sun * lit);
}

#define MIRROR_NEAR float2(800.0, 1200.0)   // m from the camera: the land mirrored by the rays alone, by the models alone
float _NearIslandMirrorModels;
void OceanTraceScene(float3 posWS, float3 Rm, float dist, half mirSeen, half3 mirLight, half3 skyUp, half3 sun, float3 L,
                     out float isleT, out half3 isleCol, out half isleMix, out float shipT, out half3 shipCol, out half shipMix)
{
    isleT = shipT = 1e9;   // how far the island in the mirror is (a ship before it hides it), and the ship
    isleCol = shipCol = 0.0h;
    isleMix = shipMix = 0.0h;

    // #169 (2026-12-14): the levels of GameSettings.IslandMirror, as the ships': shape — the march's hit coloured
    // by what is there (OceanMirrorLand, #294; four flat colours before); SSR — that hit point looked up on the
    // screen, and where the depth there is the same point, the island's own colour from the frame
    bool flips = _FarInfo.w > 0.5;
    [branch] if ((!flips || _NearIslandMirrorModels < 0.5) && mirSeen > 0.0h && _OceanIslandMirror > 0.5 && _MirrorMapInfo.x > 0.5 && _MirrorMaxInfo.x > 0.5 && Rm.y < 0.3 && dist < 6000.0)
    {
        // #379 (the user, 2026-12-30: a near island's mirror is simple at the frame's edge, no haze, rain or shadows; and it blinked as the window
        // moved): in the career the islands' models upside down (FarFlipped) have all the land but the nearest, whose trees the model lacks
        float hitT = flips && dist > MIRROR_NEAR.y ? -1.0 : MirrorTraceLand(posWS, Rm, flips ? 2.0 * MIRROR_NEAR.y : 15000.0);   // to the map's edge: at 2650 m the career's mountains lost their tops in the mirror (#358)
        float near = flips && hitT > 0.0 ? 1.0 - smoothstep(MIRROR_NEAR.x, MIRROR_NEAR.y, distance(posWS.xz + Rm.xz * hitT, _WorldSpaceCameraPos.xz)) : 1.0;
        [branch] if (hitT > 0.0 && near > 0.0)
        {
            float3 qh = posWS + Rm * hitT;
            half known = 0.0h, there = 1.0h;   // of the mirror here: how much the frame shows, and how much there is at all
            half3 seenCol = 0.0h;
            [branch] if (_OceanIslandMirror > 1.5)
            {
                float4 cs = TransformWorldToHClip(qh);
                float2 uv = ComputeScreenPos(cs).xy / cs.w;
                [branch] if (cs.w > 0.0 && all(uv > 0.0) && all(uv < 1.0))
                {
                    float2 toEdge = saturate(min(uv, 1.0 - uv) / 0.06);
                    half edge = (half)(toEdge.x * toEdge.y);
                    float sceneEye = LinearEyeDepth(LoadSceneDepth(uint2(uv * _ScaledScreenParams.xy)), _ZBufferParams);
                    // any land the frame has there, a farther slope too: the coarse map says a crown where the frame looks between
                    // the trees, and the shape's colour lay in spots all over the wood (#294). Land: within 10 m of the shore, no
                    // higher than its top + 15 m (#207: not a ship's flag)
                    float3 seenWS = _WorldSpaceCameraPos + (qh - _WorldSpaceCameraPos) * (sceneEye / cs.w);
                    bool seenOn;
                    float2 sm = MirrorMapAt(seenWS.xz, seenOn);
                    bool isLand = seenOn && sm.y < 10.0 && seenWS.y < max(sm.x, 0.0) + 15.0;
                    float2 about = OceanFrameRound(uv, cs.w);
                    [branch] if (isLand && about.y == 0.0)
                    {
                        // on its edge the sky beside is let through: the outline is the trees' own
                        known = edge * (half)(1.0 - about.x);
                        there = 1.0h - edge * (half)about.x;
                        seenCol = OceanSceneColorLod(uv);
                    }
                    else if (sceneEye > cs.w + 6.0 + 0.04 * cs.w) there = 1.0h - edge;   // the frame looks through this place: nothing stands there
                    else
                    {
                        half4 beside = OceanMirrorLandBeside(uv, cs.w, posWS.y);
                        known = edge * beside.a;
                        seenCol = beside.rgb;
                    }
                }
            }
            half3 land = seenCol;
            [branch] if (there - known > 0.01h)
            {
                half3 shape = OceanMirrorLand(qh, skyUp, (half3)_SeaMirrorSide.rgb, sun * CloudShadow(qh), L, _IceReflectColor.rgb);
                shape = OceanMirrorHaze(shape, Rm, dist + hitT, true);
                land = lerp(shape, seenCol, known / there);
            }
            isleCol = land * _ReflectionStrength;
            there *= (half)near;
            isleMix = mirSeen * there;
            if (there > 0.05h) isleT = hitT;
        }
    }

    // The ships in the mirror (#165, GameSettings.ShipMirror; Ship/ShipMirror): only where the reflected ray goes
    // through a ship's box. Shape: her hull, masts and set sails traced as simple solids, lit flat. SSR: the
    // ray walks that span over the screen's depth and takes the colour of what it meets there — the ship as
    // she is drawn — and the shape where she is off the screen or the walk finds nothing. The waves bend R,
    // so the picture breaks up on them as a real ship's does
    // Their own calmer normal (2026-12-14, the user: "barely a silhouette, no detail of the ship"): with the
    // full one every ripple sent each pixel's ray its own way and the ship broke into specks. Towards up by
    // _OceanShipMirrorCalm, the swell still bends her into a wavy but whole picture; its Fresnel from the same
    [branch] if (mirSeen > 0.0h && _OceanShipMirror > 0.5 && _OceanMirrorHulls > 0.5 && dist < 2500.0)
    {
        // #294, C1: a ray past the nearest ship's hull and sails goes on to the ship behind her (up to three)
        uint looked = 0;
        half cover = 0.0h;
        half3 sum = 0.0h;
        [loop] for (int nth = 0; nth < 3; nth++)
        {
            float2 span;
            int sh = OceanMirrorShipBox(posWS, Rm, looked, span);
            if (sh < 0 || span.x >= isleT) break;
            looked |= 1u << (uint)sh;
            half3 shipSeen = 0.0h;
            half shipA = 0.0h;
            // SSR for the ships nearest to the camera, the shape for the rest; between the two it fades (ShipMirror.Rank)
            half ssr = _OceanShipMirror > 1.5 ? (half)_OceanMirrorBoxMax[sh].w : 0.0h;
            [branch] if (ssr > 0.0h)
            {
                // SSR: some steps through the box (_SeaMirrorDetail.z; 20 before #294), then 5 halvings; a hit is a point just behind the depth there
                float t0 = max(span.x, 0.05), t1 = min(span.y, t0 + 400.0);
                int steps = (int)_SeaMirrorDetail.z;
                float dt = (t1 - t0) / steps, tPrev = t0, hitT = -1.0;
                float2 hitUV = 0.0;
                MirrorScreenRay onScreen = MirrorToScreen(posWS, Rm);
                [loop] for (int st = 1; st <= steps; st++)
                {
                    float t = t0 + dt * st;
                    float3 sp = MirrorOnScreen(onScreen, t);
                    float2 uv = sp.xy / sp.z;
                    if (sp.z <= 0.0 || any(uv < 0.0) || any(uv > 1.0)) break;
                    float sceneEye = LinearEyeDepth(LoadSceneDepth(uint2(uv * _ScaledScreenParams.xy)), _ZBufferParams);
                    if (sp.z > sceneEye && sp.z - sceneEye < max(1.5, dt * 1.5)) { hitT = t; break; }
                    tPrev = t;
                }
                [branch] if (hitT > 0.0)
                {
                    [unroll] for (int b = 0; b < 5; b++)
                    {
                        float tm = 0.5 * (tPrev + hitT);
                        float3 sp = MirrorOnScreen(onScreen, tm);
                        float2 uv = sp.xy / sp.z;
                        float sceneEye = LinearEyeDepth(LoadSceneDepth(uint2(saturate(uv) * _ScaledScreenParams.xy)), _ZBufferParams);
                        if (sp.z > sceneEye) hitT = tm; else tPrev = tm;
                    }
                    float3 sp = MirrorOnScreen(onScreen, hitT);
                    hitUV = sp.xy / sp.z;
                    // #207: a real hit touches the surface. The walk also stops where the ray passes a few metres
                    // BEHIND something thin in front (the ensign, a pennant, a rope): after the halvings the gap is
                    // still that far, and the mountains' mirror took the flag's colour. Such a "hit" is none
                    float gapEye = sp.z - LinearEyeDepth(LoadSceneDepth(uint2(saturate(hitUV) * _ScaledScreenParams.xy)), _ZBufferParams);
                    if (gapEye > max(0.75, dt * 0.15)) hitT = -1.0;
                }
                [branch] if (hitT > 0.0)
                {
                    // fades out by the screen's edges, where the walk could no longer see her
                    float2 edge = saturate(min(hitUV, 1.0 - hitUV) / 0.06);
                    // and on a rope or a mast's edge with the sky round it: the scene's colour is at half size and
                    // took the sky there — orange specks round the rigging at sunset (2026-12-14); the shape then
                    float2 about = OceanFrameRound(hitUV, MirrorOnScreen(onScreen, hitT).z);
                    float skyBy = max(about.x, about.y);
                    shipA = (half)(edge.x * edge.y * (1.0 - skyBy)) * ssr;
                    shipSeen = OceanSceneColorLod(hitUV);
                    if (shipA > 0.05h) shipT = hitT;
                }
            }
            // The shape only where SSR has not the whole answer: traced for every pixel before, and thrown away
            int what = -1;
            float shapeT = -1.0;
            [branch] if (shipA < 0.999h) shapeT = OceanMirrorShape(sh, posWS, Rm, span, what);
            [branch] if (shapeT > 0.0)
            {
                // the shape lit flat: the sky's light and the sun's on her; the sails the canvas' colour. Not by
                // this point's shadow: the ship's own shadow on the sea lies right where her mirror is, and the
                // mirrored sails came out black (2026-12-14)
                // #266 (the user: the black too deep, the sails too bright): set by the SSR picture of the same ships —
                // the canvas has its own shade there and the hull its light strakes, the flat shape has neither
                half3 albedo = what == 2 ? half3(0.37h, 0.35h, 0.30h) : what == 1 ? half3(0.10h, 0.075h, 0.05h) : half3(0.12h, 0.10h, 0.085h);
                half3 lit = albedo * mirLight;
                lit = OceanMirrorHaze(lit, Rm, dist + shapeT, false);
                half keep = 1.0h;
                // #176: SSR — where the shape's point is on the screen, the frame knows better than the shape (one wide
                // trapezoid a mast: white bands round every sail in the mirror). The ship there: her own colour;
                // the sky, the sea or land far behind: no sail there, nothing drawn. Off the screen: the shape as it is
                [branch] if (ssr > 0.0h)
                {
                    float3 q = posWS + Rm * shapeT;
                    float4 cs = TransformWorldToHClip(q);
                    float4 sp = ComputeScreenPos(cs);
                    float2 uv = sp.xy / sp.w;
                    [branch] if (cs.w > 0.0 && all(uv > 0.0) && all(uv < 1.0))
                    {
                        float2 edge = saturate(min(uv, 1.0 - uv) / 0.06);
                        half on = (half)(edge.x * edge.y) * ssr;
                        float sceneEye = LinearEyeDepth(LoadSceneDepth(uint2(uv * _ScaledScreenParams.xy)), _ZBufferParams);
                        // the height of what the frame has there: under the sea it is the bottom, not the ship
                        float sceneY = _WorldSpaceCameraPos.y + (q.y - _WorldSpaceCameraPos.y) * sceneEye / cs.w;
                        // the sails' box reaches ahead of the canvas by the bracing (ShipMirror's depth): more slack
                        bool gap = sceneEye > cs.w + (what == 2 ? 15.0 : 4.0) || sceneY < posWS.y - 1.0;
                        float2 about = OceanFrameRound(uv, cs.w);   // by the sky, as above: the half-size colour took it
                        float skyBy = about.x;
                        // #294, C1: something else stands before her in the frame (our own sail, in its shade): not her colour
                        [branch] if (!gap)
                        {
                            float3 seenAt = _WorldSpaceCameraPos + (q - _WorldSpaceCameraPos) * (sceneEye / cs.w);
                            float3 hers = mul(_OceanHullsWorldToLocal[sh], float4(seenAt, 1.0)).xyz;
                            if (any(hers < _OceanMirrorBoxMin[sh].xyz - 1.5) || any(hers > _OceanMirrorBoxMax[sh].xyz + 1.5)) on = 0.0h;
                        }
                        if (!gap && about.y > 0.0) on = 0.0h;
                        keep = gap ? 1.0h - on : 1.0h - on * (half)skyBy;
                        if (!gap) lit = lerp(lit, OceanSceneColorLod(uv), on);
                    }
                }
                half rest = (1.0h - shipA) * keep;
                if (rest > 0.05h) shipT = min(shipT, shapeT);
                shipSeen = (shipSeen * shipA + lit * rest) / max(shipA + rest, 1e-3h);
                shipA += rest;
            }
            sum += shipSeen * (shipA * (1.0h - cover));
            cover += shipA * (1.0h - cover);
            if (cover > 0.95h) break;
        }
        shipCol = sum / max(cover, 1e-3h) * _ReflectionStrength;
        shipMix = cover * 0.88h * mirSeen;   // #266: a little of the sea through every ship's mirror, by SSR too
        // the sea only, not the island behind her: that one showed through her dark side (#294)
        isleMix *= (1.0h - cover) / (1.0h - shipMix);
    }
}

// The smoke's clouds: colour × cover, and how far they are. By a normal that keeps more of the waves than the ships' (the
// smoke has no outline to lose), calmer far away as the sky's
half4 OceanTraceSmoke(float3 posWS, float3 N, float3 V, float dist, half mirSeen, half3 sky, half3 sun, float3 L, float stop, out float away)
{
    const float end = 1600.0;
    away = 0.0;
    half4 smoke = 0.0h;
    [branch] if (mirSeen > 0.0h && _MirrorCloudCount > 0 && _PowderSmokeMirrorMode > 0 && dist < end)
    {
        float3 Rs = reflect(-V, normalize(lerp(N, float3(0.0, 1.0, 0.0), max(_MirrorSmokeLook.z, OceanFarCalm(dist)))));
        Rs.y = abs(Rs.y);
        smoke = MirrorClouds(posWS, Rs, min(2500.0, stop), sky, sun, L, away);
        // its light by the view's angle to the sea: 1.2 from above, 0.8 low over the water (the user, 2026-12-22)
        smoke.rgb *= (half)lerp(_MirrorSmokeLook.w, _MirrorSmokeLook.x, smoothstep(0.08, 0.45, V.y));
        // the haze on the way to it, as the islands' and the ships'
#if defined(FOG_EXP)
        smoke.rgb = lerp(WeatherFogColor(-Rs), smoke.rgb, exp2(-unity_FogParams.x * away));
#elif defined(FOG_EXP2)
        smoke.rgb = lerp(WeatherFogColor(-Rs), smoke.rgb, exp2(-unity_FogParams.x * unity_FogParams.x * away * away));
#endif
        smoke.a *= mirSeen * (half)(1.0 - smoothstep(1200.0, end, dist));
        smoke.rgb *= _ReflectionStrength * smoke.a;
    }
    return smoke;
}

// --- The mirror buffer (Ocean/SeaMirrorPass.cs)
Texture2D<float4> _SeaMirrorScene, _SeaMirrorSmoke, _SeaMirrorWhere;
// The steadying pass's word on each texel: xy: the mean normal's xz round it, z: how far the farthest thing mirrored round
// it is (0: none), w: 0 the sky alone, +1 islands or ships, +2 smoke, −1 no sea here
Texture2D<float4> _SeaMirrorHint;
SamplerState sea_buffer_linear_clamp_sampler;

// The ray texel at traced (where: its record in _SeaMirrorWhere): from which point of the sea, and which way
void OceanMirrorRay(float2 uv, float4 where, out float3 from, out float3 R)
{
    float3 ray = _SeaMirrorRay0.xyz + _SeaMirrorRayX.xyz * uv.x + _SeaMirrorRayY.xyz * uv.y;
    from = _WorldSpaceCameraPos + ray * where.w;
    R = reflect(normalize(ray), float3(where.y, sqrt(saturate(1.0 - dot(where.yz, where.yz))), where.z));
    R.y = abs(R.y);
}

float2 OceanScreenUV(float3 p)
{
    float4 cs = TransformWorldToHClip(p);
    return ComputeScreenPos(cs).xy / max(cs.w, 1e-3);
}

// One texel of the islands and ships into the sum: by its nearness (near) and by the angle between this pixel's own ray and
// the way from here to what the texel's ray met
void OceanMirrorAdd(int2 at, float near, int2 size, float3 posWS, float3 Rh, inout float4 sum, inout float total)
{
    at = clamp(at, 0, size - 1);
    float4 v = _SeaMirrorWhere[at];
    float3 from, R;
    OceanMirrorRay((at + 0.5) / size, v, from, R);
    float3 off = normalize(from + R * (v.x > 0.0 ? v.x : 2000.0) - posWS) - Rh;   // the sky: far away
    float e = dot(off, off) + 4e-4, w = v.x >= 0.0 ? near / (e * e) : 0.0;
    sum += _SeaMirrorScene[at] * w;
    total += w;
}

// What this pixel of the sea mirrors, from the buffer. One that mirrors only the sky takes one read (the hint). Of the four
// texels round it those count whose ray met what this pixel's own ray would meet: by nearness alone a crest that mirrors
// the island took the sky of the troughs beside it
void OceanReadMirror(float2 pixel, float3 posWS, float3 V, float3 Nm, out half4 scene, out half4 smoke)
{
    scene = smoke = 0.0h;
    float2 place = pixel / _SeaMirrorDivisor;
    float3 Rh = reflect(-V, Nm);
    Rh.y = abs(Rh.y);
    int2 size;
    _SeaMirrorHint.GetDimensions(size.x, size.y);
    float4 hint = _SeaMirrorHint[clamp(int2(place), 0, size - 1)];
    [branch] if (hint.w == 0.0) return;
    [branch] if (hint.z > 0.0)
    {
        // The texels' rays went by the waves of their size; this pixel's own ripple turns it a little further. The mirrored
        // thing shows as if it lay under the water, t along the ray turned down: where that point moves on the screen between
        // the two normals, there the buffer is read. Never on a sail or a hull: there is no sea, the sky showed along them
        float3 down = float3(1.0, -1.0, 1.0) * hint.z;
        float3 Rl = reflect(-V, float3(hint.x, sqrt(saturate(1.0 - dot(hint.xy, hint.xy))), hint.y));
        Rl.y = abs(Rl.y);
        float2 by = clamp(OceanScreenUV(posWS + Rh * down) - OceanScreenUV(posWS + Rl * down), -0.03, 0.03) * size;
        [loop] for (int n = 0; n < 3; n++)
        {
            float4 there = _SeaMirrorHint[clamp(int2(place + by), 0, size - 1)];
            if (there.w >= 0.0) { place += by; hint = there; break; }
            by *= 0.5;
        }
    }
    [branch] if (hint.w >= 1.5 || hint.w < 0.0)   // the smoke has no fine edges to lose: one smooth read
        smoke = (half4)_SeaMirrorSmoke.SampleLevel(sea_buffer_linear_clamp_sampler, place / size, 0);
    [branch] if (hint.w != 2.0 && hint.w != 0.0)
    {
        float4 sum = 0.0;
        float total = 0.0;
        float2 corner = floor(place - 0.5), f = place - 0.5 - corner;
        [unroll] for (int k = 0; k < 4; k++)
        {
            float2 o = float2(k & 1, k >> 1), n = lerp(1.0 - f, f, o);
            OceanMirrorAdd(int2(corner + o), n.x * n.y + 0.02, size, posWS, Rh, sum, total);
        }
        if (total > 0.0) scene = (half4)(sum / total);
    }
}

#endif
