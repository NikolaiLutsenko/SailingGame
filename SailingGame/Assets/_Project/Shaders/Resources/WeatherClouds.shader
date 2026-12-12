// The clouds (Weather/WeatherClouds, drawn by Weather/CloudsRenderPass before the transparents), task E1:
//   0 March — at half resolution, and with the checkerboard only one pixel of each 2×2 a frame (the march texture is a
//     quarter of the history): each marches through the cloud layer (CloudsCommon.hlsl) on a curved Earth; big steps
//     through clear air, small ones inside a cloud; the steps' offset changes every frame, so the history averages
//     the grain away;
//   1 Resolve — the history: last frame's clouds found again by direction (the clouds are kilometres away: the camera's
//     move does not matter, only its turn), kept within this frame's neighbours (no ghosts), the new sample mixed in;
//   2 Composite — the history laid over the sky at full resolution, only where nothing stands in front (depth test at
//     the far plane: masts cut it pixel-sharp).
// Light: the sun through the cloud toward it (several scattering orders), the sky's ambient dimmed by the cloud above
// (dark bases) and in crevices, the far clouds sinking into the sky behind them.
Shader "Hidden/SailingGame/Clouds"
{
    HLSLINCLUDE
    #pragma target 4.5
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "../CloudsCommon.hlsl"

    TEXTURECUBE(_WeatherSkyCube);
    SAMPLER(sampler_WeatherSkyCube);
    float _WeatherSkyLook;

    float4x4 _CloudInvVP;     // clip → direction (the camera's turn only, no move)
    float4x4 _CloudPrevVP;    // last frame's: direction → clip
    float4 _CloudHistorySize; // xy: pixels; zw: 1 / pixels
    float4 _CloudMarchSize;   // xy: pixels; zw: 1 / pixels
    float4 _CloudFrame;       // xy: the 2×2 pixel marched this frame; z: checkerboard on; w: this frame's step offset 0..1
    float4 _CloudCam;         // xyz: camera position; w: history valid
    float _CloudTurn;         // M19.18: the camera's turn since last frame, degrees
    float4 _CloudSunDir, _CloudSunColor, _CloudAmbient;
    float4 _CloudRay;         // x: farthest cloud, m; y: haze distance, m; z: brightness; w: big step, share of the distance
    float4 _CloudLight;       // x: forward scattering g; y: back g; z: share of back; w: ambient
    float _CloudLightEvery;   // the light toward the sun is measured on every n-th step inside a cloud, reused between
    float _CloudLightSimple;  // 1: the lighter light toward the sun everywhere (in the snow, under a grey dim sun)
    float _CloudThinStep;     // issue #58: × the step inside a cloud where it is thin (density 0 → this, 0.3 and up → 1)
    float _CloudThinEmpty;    // 1: only where the density is 0 (the 3D levels' reach round a cloud, nothing found there)
    float _CloudHeat;         // CLOUD_HEAT: 1 steps, 2 density samples, 3 light measured, 4 why the ray ended (issue #58)
    float4 _CloudLod;         // x: near light detail to, m; y: map-only light from, m; z: step inside a cloud, share of
                              // the distance; w: how much darker the crevices are in the sky's light
    float4 _CloudDetailLight; // x: × the optical depth of the near detailed steps toward the sun (the balls' shade);
                              // y: × the second and third scattering orders (they fill the shade in);
                              // z: the near light's detailed steps toward the sun (3 or 2)
    float4 _CloudScreen;      // xy: the camera target's pixels; z: turn our history upside down onto it
    float4 _CloudMotion;      // xyz: how far the air moved since last frame minus how far the camera did, m

    TEXTURE2D(_CloudMarchTex);
    TEXTURE2D(_CloudMarchDepth);   // the march's first hit, km (0: no cloud)
    TEXTURE2D(_CloudHistoryTex);
    SamplerState sampler_cloud_linear_clamp;

    struct Varyings { float4 positionCS : SV_POSITION; };

    Varyings VertFull(uint id : SV_VertexID)
    {
        Varyings o;
        float2 p = float2((id << 1) & 2, id & 2);
        o.positionCS = float4(p * 2.0 - 1.0, UNITY_NEAR_CLIP_VALUE, 1.0);
        return o;
    }

    // A pixel of our own textures (row 0 at the top) → its direction, and back
    float3 PixelDir(float2 uv)
    {
    #if UNITY_UV_STARTS_AT_TOP
        float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    #else
        float2 ndc = uv * 2.0 - 1.0;
    #endif
        float4 w = mul(_CloudInvVP, float4(ndc, 0.5, 1.0));
        return normalize(w.xyz / w.w);
    }

    static const float EarthR = 6360000.0;

    // The far crossing of a shell at height h from a camera at hc inside it (b = (R + hc) * dir.y): stable form
    float ShellExit(float b, float hc, float h)
    {
        float c = (hc - h) * (2.0 * EarthR + hc + h);   // |o|² − r², without the huge squares
        return -c / (b + sqrt(max(b * b - c, 0.0)));
    }

    bool PrevUV(float3 dir, out float2 uv)
    {
        float4 c = mul(_CloudPrevVP, float4(dir, 1.0));
        uv = 0.0;
        if (c.w <= 1e-4) return false;
        float2 ndc = c.xy / c.w;
    #if UNITY_UV_STARTS_AT_TOP
        uv = float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
    #else
        uv = ndc * 0.5 + 0.5;
    #endif
        return all(uv > 0.0) && all(uv < 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off
        Cull Off

        // ------------------------------------------------------------------ 0: march
        Pass
        {
            Name "March"
            ZTest Always
            Blend Off

            HLSLPROGRAM
            #pragma vertex VertFull
            #pragma fragment Frag
            // The heat map (WeatherClouds.heat, issue #58): counters only in this variant, the game's march unchanged
            #pragma multi_compile_local _ CLOUD_HEAT
            #if defined(CLOUD_HEAT)
                #define HEAT(x) x
            #else
                #define HEAT(x)
            #endif

            float3 HeatRamp(float x)   // blue, cyan, green, yellow, red
            {
                x = saturate(x);
                return saturate(float3(1.5 - abs(4.0 * x - 3.0), 1.5 - abs(4.0 * x - 2.0), 1.5 - abs(4.0 * x - 1.0)));
            }

            // Henyey-Greenstein, × 4π (isotropic = 1)
            float HG(float cosT, float g)
            {
                float g2 = g * g;
                return (1.0 - g2) / pow(max(1.0 + g2 - 2.0 * g * cosT, 1e-4), 1.5);
            }

            float Phase(float cosT, float k)
            {
                return lerp(HG(cosT, _CloudLight.x * k), HG(cosT, _CloudLight.y * k), _CloudLight.z);
            }

            float SunFull(float3 p, float h, float3 L, float k, float distance, float detailDistance)
            {
                float c;
                float3 q = p + L * k;
                return CloudDensity(q, h + L.y * k, CloudMapAtDistance(q.xz, distance), detailDistance, c);
            }

            float SunMap(float3 p, float h, float3 L, float k, float distance)
            {
                return CloudShape(CloudMapAtDistance(p.xz + L.xz * k, distance), h + L.y * k);
            }

            // The far light samples see a neighbouring cloud softly (sharpness 1.5, not the edge's 4) and in four steps,
            // not two: a cloud crossing a sample switched the light in a step (2026-12-09; moving the samples every
            // frame made grain per pixel, a whole cloud's light shake per frame)
            float SunTail(float3 p, float h, float3 L, float distance)
            {
                float od = 0.0;
                // ... and on to 2.6 km: a low sun crosses a whole cloud sideways, 1 km of it let the light through
                // the backs of big clouds (2026-12-09, the user: clouds against a low sun glowed, not dark)
                const float k[6] = { 330.0, 520.0, 760.0, 1050.0, 1500.0, 2150.0 };
                const float w[6] = { 200.0, 220.0, 260.0, 320.0, 450.0, 650.0 };
                [unroll] for (int i = 0; i < 6; i++)
                    od += CloudShapeK(CloudMapAtDistance(p.xz + L.xz * k[i], distance), h + L.y * k[i], 1.5) * w[i];
                return od;
            }

            // Optical depth toward the sun from a point, by the distance (E1 step 2–3, 2026-12-09):
            //   near — three short steps with every detail (20 / 60 / 130 m): neighbouring towers and billows shade
            //     one another, the crevices between them go dark; then the map;
            //   middle — one full step, one of the towers only, then the map (as E0);
            //   far — the map alone (a pixel there is wider than a tower).
            // Between them the two are blended, so no seam shows.
            // Against the sun (within ~41° of it) a cloud is a dark silhouette with glowing edges: its balls' own shade
            // hardly shows there — near, one detailed step (130 m) instead of three (2026-12-09: dawn against the sun
            // through 40% cover, the dearest view, ~0.5 ms less; the user saw no difference)
            float SunDepthLite(float3 p, float h, float3 L, float distance)
            {
                float wNear = 1.0 - smoothstep(_CloudLod.x * 0.65, _CloudLod.x, distance);
                float n1 = 0.0, rest = 0.0;
                [branch] if (wNear > 0.0)
                    n1 = SunFull(p, h, L, 130.0, distance, distance) * 180.0 * _CloudDetailLight.x + SunMap(p, h, L, 240.0, distance) * 140.0;
                [branch] if (wNear < 1.0)
                    rest = SunMap(p, h, L, 40.0, distance) * 80.0 + SunMap(p, h, L, 160.0, distance) * 160.0;
                return (wNear * n1 + (1.0 - wNear) * rest + SunTail(p, h, L, distance)) * _CloudLayer.z;
            }

            float SunDepth(float3 p, float h, float3 L, float distance)
            {
                float wNear = 1.0 - smoothstep(_CloudLod.x * 0.65, _CloudLod.x, distance);
                float wFar = smoothstep(_CloudLod.y, _CloudLod.y * 1.3, distance);
                float d = distance;
                float tail = SunTail(p, h, L, d);
                float od = 0.0;
                [branch] if (wNear > 0.0)
                {
                    // The detailed steps count a little heavier: the balls' own shade (2026-12-09: × 3 made the
                    // clouds grey and dirty; with a softer surface a milder one shapes them instead)
                    // ... or two (issue #58, 2a): the 20 and 60 m steps as one at 40 m
                    float n0 = 0.0;
                    [branch] if (_CloudDetailLight.z > 2.5)
                        n0 = SunFull(p, h, L, 20.0, d, d) * 40.0 + SunFull(p, h, L, 60.0, d, d) * 40.0;
                    else
                        n0 = SunFull(p, h, L, 40.0, d, d) * 80.0;
                    float n = (n0 + SunFull(p, h, L, 130.0, d, d) * 100.0) * _CloudDetailLight.x
                            + SunMap(p, h, L, 240.0, d) * 140.0;
                    od += wNear * n;
                }
                [branch] if (wNear < 1.0 && wFar < 1.0)
                {
                    float m = SunFull(p, h, L, 40.0, d, d) * 80.0
                            + SunFull(p, h, L, 160.0, d, d * 4.0) * 160.0;   // towers only
                    od += (1.0 - wNear) * (1.0 - wFar) * m;
                }
                [branch] if (wFar > 0.0)
                    od += (1.0 - wNear) * wFar * (SunMap(p, h, L, 40.0, d) * 80.0 + SunMap(p, h, L, 160.0, d) * 160.0);
                return (od + tail) * _CloudLayer.z;
            }

            // A tower's shade on its anvil (step 2, 2026-12-09, the user: dawns matter): the map's clouds (only a
            // cumulonimbus reaches up there) along the way to the sun, out to 9 km — a low sun crosses the tower
            // sideways; a high one is above it after the first sample
            float TowerOverAnvil(float3 p, float h, float3 L, float distance)
            {
                const float k[5] = { 600.0, 1500.0, 3000.0, 5500.0, 9000.0 };
                const float w[5] = { 700.0, 1200.0, 2000.0, 3000.0, 4000.0 };
                float od = 0.0;
                [branch] if (h + L.y * k[0] < _CloudLayer.x + _CloudStorm.x)
                {
                    [unroll] for (int i = 0; i < 5; i++)
                        od += CloudShapeK(CloudMapAtDistance(p.xz + L.xz * k[i], distance), h + L.y * k[i], 1.5) * w[i];
                }
                return od;
            }

            float4 MarchPixel(Varyings i, out float depth)
            {
                depth = 0.0;
                // The history pixel this march pixel stands for (with the checkerboard: one of its 2×2)
                float2 mp = floor(i.positionCS.xy);
                float2 hp = _CloudFrame.z > 0.5 ? mp * 2.0 + _CloudFrame.xy : mp;
                float3 V = PixelDir((hp + 0.5) * _CloudHistorySize.zw);
                if (V.y < -0.01) return 0.0;                // below the horizon the layer is never reached

                float3 cam = _CloudCam.xyz;
                float hc = cam.y;
                float b = (EarthR + hc) * V.y;
                float tIn = ShellExit(b, hc, _CloudLayer.x - _CloudBase.x - _CloudBase.y);   // the lowest a base hangs
                float tOut = ShellExit(b, hc, _CloudLayer.x + _CloudStorm.x);   // the tallest top (a cumulonimbus's)
                float tMax = _CloudFar.z;   // past the near map (_CloudRay.x) the far one goes on to the horizon
                if (tIn > tMax) return 0.0;
                tOut = min(tOut, tMax);

                // The steps' offset: a hash per pixel, moved on every frame (the history averages it)
                uint2 px = uint2(hp);
                uint hsh = px.x * 1973u + px.y * 9277u + 89173u;
                hsh = (hsh ^ (hsh >> 13)) * 1274126177u;
                hsh ^= hsh >> 16;
                float jitter = frac((hsh & 0xFFFFu) / 65536.0 + _CloudFrame.w);

                float3 L = _CloudSunDir.xyz;
                float3 sunCol = _CloudSunColor.rgb;
                float cosT = dot(V, L);
                bool lightAgainst = cosT > 0.75 || _CloudLightSimple > 0.5;   // within ~41° of the sun: the lighter light
                float3 ambTop = _CloudAmbient.rgb * _CloudLight.w;
                float3 ambLow = ambTop * 0.6;   // the base: lit by the sea and the sky round it, not a dark plate

                float T = 1.0, tFirst = -1.0;
                float3 col = 0.0;
                // The sky behind, for the haze: each step sinks into it by its own distance (2026-12-09, the user: by the
                // first hit's alone, a far anvil seen through a near cloud's thin edge kept its own darker colour — a
                // dark rim round near clouds wherever an anvil stood behind them)
                float3 sky = SAMPLE_TEXTURECUBE_LOD(_WeatherSkyCube, sampler_WeatherSkyCube, V, 2).rgb;
                float skyScale = 1.0 / max(_WeatherSkyLook * _CloudRay.z, 1e-6);   // col is scaled by this at the end
                // Steps grow with the distance (a far pixel covers more): fine near, coarse at the horizon
                // Inside a cloud the step follows the distance too, finer than before near (12 m at 2 km, was 20):
                // the billows of the near clouds show
                float big = clamp(tIn * _CloudRay.w, 40.0, 800.0), small = clamp(tIn * _CloudLod.z, 12.0, 200.0);
                float t = tIn + big * jitter;
                int fine = 0;
                // The light toward the sun (the dearest part: up to 3 detailed and 7 map samples) changes slowly along
                // the ray: measured on every n-th step in a cloud and reused between (2026-12-09: 4–5 ms on thick cloud);
                // out of a cloud it is measured afresh
                float od = 0.0;
                int lightAge = 0;
                bool lightFresh = true;   // the first light in a cloud: the reuse run starts at a random point
                // (per pixel, moved every frame): with the same alignment everywhere the reuse showed as a faint grain
                float lightShift = frac(jitter * 7.31 + 0.37);
                float layerTop = _CloudLayer.x + _CloudLayer.y, lastBig = big;
                HEAT(int nSteps = 0; int nDens = 0; int nLight = 0; int why = 3;)   // why: 0 through, 1 opaque, 2 haze, 3 out of steps
                [loop] for (int s = 0; s < 256; s++)
                {
                    if (t > tOut || T < 0.03) { HEAT(why = T < 0.03 ? 1 : 0;) break; }
                    // ... or once what is left to see is sunk in the haze: the clouds further on are the sky's colour
                    // already (2026-12-09, with the light above ~0.3–0.5 ms less at dawn against the sun)
                    if (T * exp(-t / _CloudRay.y) < 0.03) { HEAT(why = 2;) break; }
                    HEAT(nSteps++;)
                    // Past the near map the steps grow faster: the very far clouds are a few pixels tall
                    float farK = saturate((t - _CloudRay.x) / _CloudRay.x);
                    big = clamp(t * _CloudRay.w, 40.0, lerp(800.0, 2000.0, farK));
                    small = clamp(t * _CloudLod.z, 12.0, 200.0) * (1.0 + 2.0 * farK);
                    float3 p = cam + V * t;
                    float h = hc + V.y * t + t * t / (2.0 * EarthR);
                    float4 m = CloudMapAtDistance(p.xz, t);
                    // cheap: could the 3D levels (and a base hanging lower than the average — a tall cloud's up to
                    // ~270 m lower in its lumps) reach here?
                    float low = _CloudBase.y * 0.5 + 300.0 * (1.0 - CloudTallK(m));
                    float shape = CloudShape(float4(m.x + CloudReachAt(m), m.yzw), h + low);
                    // ... or an anvil (its map read only up where anvils hang)
                    float4 an = 0.0;
                    [branch] if (_CloudAnvilInfo.x > 0.0 && h > _CloudAnvilInfo.y) an = CloudAnvilAt(p.xz);
                    bool anvilNear = CloudAnvilNear(an, h);
                    if (shape <= 0.0 && !anvilNear)
                    {
                        lightAge = 0; lightFresh = true;
                        // The march's ceiling is the tallest cumulonimbus's top, for every ray: above the base layer and
                        // off any cumulonimbus only one can be up there (≥ 1.2 km wide), so the clear air there goes in
                        // steps of ≥ 1 km (2026-12-09: one cumulonimbus anywhere made every ray climb to 10 km in
                        // 40–800 m steps)
                        lastBig = (h > layerTop && m.w <= 0.0 && m.z >= 0.99 && an.x <= 0.0) ? max(big, 1000.0) : big;
                        t += fine > 0 ? small : lastBig;
                        fine = max(fine - 1, 0);
                        continue;
                    }
                    if (fine == 0)
                    {
                        // Hit with a big step: back up and cross the cloud in small ones
                        t = max(tIn, t - lastBig) + small * jitter;
                        fine = 8;
                        continue;
                    }
                    fine = 8;
                    float crevice = 0.0;
                    float dens = shape > 0.0 ? CloudDensity(p, h, m, t, crevice) : 0.0;
                    HEAT(if (shape > 0.0) nDens++;)
                    // The anvil: where it is denser than the tower it is the anvil's point — its own light and steps
                    float anvilDens = 0.0;
                    [branch] if (anvilNear)   // its root only down to the tower's top here (300 m into it)
                        anvilDens = CloudAnvilDensity(p, h, an, _CloudLayer.x + CloudTopShare(m.x) * CloudHeight(m) - 300.0);
                    bool anvilPt = anvilDens > dens;
                    dens = max(dens, anvilDens);
                    // Only an anvil here: it is smooth and big, so long steps in it (the first round: a 30 km slab
                    // crossed in fine steps cost most of a thunderstorm's 5–9 ms)
                    float stepIn = shape <= 0.0 ? max(small * 3.0, min(400.0 + t * 0.01, 1500.0)) : small;
                    // ... each step its own length (× 0.5–1.5, moved every frame; the history averages it): steps of one
                    // length set the anvil's lumpy underside at the same heights in every pixel — copies of one outline
                    // stacked up (2026-12-09, the user's screenshot); and half as long on its surface
                    if (shape <= 0.0)
                        stepIn *= (0.5 + frac(jitter + s * 0.618034)) * (anvilDens > 0.3 ? 1.0 : 0.5);
                    // Thin cloud (issue #58: the haze and edges took 60–90 density samples a pixel, the solid ~10–20):
                    // longer steps where the density is low — each its own length (× 0.5–1.5 of the lengthening, moved
                    // every frame; the history averages it): one length for all drew horizontal lines on the clouds
                    float thinW = _CloudThinEmpty > 0.5 ? (dens > 0.001 ? 0.0 : 1.0) : 1.0 - saturate(dens / 0.3);
                    float thinK = 1.0 + (_CloudThinStep - 1.0) * thinW * (0.5 + frac(jitter * 3.17 + s * 0.618034));
                    // ... up to 100 m a step: far, where the step is 90–200 m already, a longer one skipped through the
                    // thin clouds at 15–40 km — they sparkled and striped (2026-12-12, the user)
                    thinK = min(thinK, max(100.0 / small, 1.0));
                    // ... and not on a cumulonimbus (its share in the map, as its coarse noise): its steps are long deep in
                    // it already, even ×1.2 striped it faintly (the user). An anvil's steps (stepIn) are not lengthened
                    thinK = lerp(thinK, 1.0, saturate(m.w * 5.0) * _CloudStorm.z);
                    if (dens > 0.001)
                    {
                        if (tFirst < 0.0) tFirst = t;
                        float sigma = dens * _CloudLayer.z;
                        if (anvilPt)
                        {
                            // The anvil's light: through itself and the tower; measured afresh after it
                            od = (CloudAnvilSunDepth(p, h, L) + TowerOverAnvil(p, h, L, t)) * _CloudLayer.z;
                            HEAT(nLight++;)
                            lightAge = 0; lightFresh = true;
                        }
                        else if (lightAge <= 0)
                        {
                            [branch] if (lightAgainst) od = SunDepthLite(p, h, L, t); else od = SunDepth(p, h, L, t);   // (HLSL's ?: runs both)
                            od += CloudAnvilOver(p.xz, h, L) * _CloudLayer.z;   // an anvil above
                            HEAT(nLight++;)
                            lightAge = lightFresh ? 1 + (int)(lightShift * _CloudLightEvery) : (int)_CloudLightEvery;
                            lightFresh = false;
                        }
                        if (!anvilPt) lightAge--;
                        // Several scattering orders: each fainter, reaching deeper, less forward
                        // Looking toward the sun the deep orders fade faster and reach less deep: a thick cloud against
                        // the sun is a dark silhouette, only its thin edges glow (2026-12-09, the user)
                        float back = smoothstep(0.2, 0.95, cosT);
                        float kdStep = lerp(0.35, 0.6, back), aStep = lerp(0.5, 0.3, back);
                        float lit = 0.0, a = 1.0, kd = 1.0, kg = 1.0;
                        [unroll] for (int o = 0; o < 3; o++)
                        {
                            lit += a * exp(-od * kd) * Phase(cosT, kg);
                            a *= aStep * (o == 0 ? _CloudDetailLight.y : 1.0); kd *= kdStep; kg *= 0.5;
                        }
                        float hf = saturate((h - _CloudLayer.x) / CloudHeight(m));
                        float3 amb = lerp(ambLow, ambTop, hf) * exp(-CloudAbove(m, h) * _CloudLayer.z * 0.06);
                        if (anvilPt)   // the anvil: its underside lit by the sky below, its top by the sky above
                            amb = lerp(ambLow, ambTop, saturate((h - an.z) / max(an.y - an.z, 1.0)))
                                * exp(-max(an.y - h, 0.0) * 0.7 * _CloudLayer.z * 0.06);
                        amb *= 1.0 - _CloudLod.w * crevice;   // the sky reaches into crevices less
                        float3 S = (sunCol * lit + amb) * sigma;
                        float Ts = exp(-sigma * (shape <= 0.0 ? stepIn : small * thinK));
                        float haze = exp(-t / _CloudRay.y);
                        col += T * lerp(sky * skyScale * (1.0 - Ts), (S - S * Ts) / max(sigma, 1e-6), haze);
                        T *= Ts;
                    }
                    else { lightAge = 0; lightFresh = true; }
                    // A tall cloud's finest detail is its lumps, not billows: longer steps in it (× up to 2.5), only deep
                    // inside, where the density is full (2026-12-09: on its surface they cut it into terraces, twice —
                    // with a softer edge too, as horizontal lines)
                    t += shape <= 0.0 ? stepIn : small * thinK * (1.0 + 1.8 * (1.0 - CloudTallK(m)) * saturate((dens - 0.6) * 2.5));
                }
            #if defined(CLOUD_HEAT)
                {
                    float3 c = _CloudHeat < 1.5 ? HeatRamp(nSteps / 256.0)
                             : _CloudHeat < 2.5 ? HeatRamp(nDens / 128.0)
                             : _CloudHeat < 3.5 ? HeatRamp(nLight / 48.0)
                             : why == 1 ? float3(1, 0.1, 0.1) : why == 2 ? float3(0.1, 1, 0.1) : why == 0 ? float3(0.1, 0.2, 1) : float3(1, 1, 1);
                    depth = max(tFirst, 0.0) * 0.001;
                    // as bright as the sky here, so it reads at any time of day
                    return float4(c * max(dot(sky, float3(0.3, 0.5, 0.2)), 0.05) * 1.5 * _WeatherSkyLook * _CloudRay.z, 1.0);
                }
            #endif
                if (tFirst < 0.0) return 0.0;

                col *= _WeatherSkyLook * _CloudRay.z;
                // Far clouds sink into the sky behind them (step by step, above), and fade out before the end of the march
                float alpha = 1.0 - T;
                float edge = saturate((tMax - tFirst) / (0.25 * tMax));
                depth = tFirst * 0.001;
                return float4(col * edge, alpha * edge);   // premultiplied
            }

            struct MarchOut { float4 col : SV_Target0; float depth : SV_Target1; };

            MarchOut Frag(Varyings i)
            {
                MarchOut o;
                o.col = MarchPixel(i, o.depth);
                return o;
            }
            ENDHLSL
        }

        // ------------------------------------------------------------------ 1: resolve into the history
        Pass
        {
            Name "Resolve"
            ZTest Always
            Blend Off

            HLSLPROGRAM
            #pragma vertex VertFull
            #pragma fragment Frag

            float4 March(int2 m)
            {
                m = clamp(m, int2(0, 0), int2(_CloudMarchSize.xy) - 1);
                return LOAD_TEXTURE2D(_CloudMarchTex, m);
            }

            float4 Frag(Varyings i) : SV_Target
            {
                float2 hp = floor(i.positionCS.xy);
                bool checker = _CloudFrame.z > 0.5;
                int2 m = checker ? int2(floor(hp * 0.5)) : int2(hp);
                bool fresh = !checker || all(abs(fmod(hp, 2.0) - _CloudFrame.xy) < 0.5);
                float4 now = March(m);

                // This frame's neighbourhood: the history is kept inside it (a cloud that moved leaves no ghost). The
                // opacity and the colour apart — the colour as it is, not premultiplied: clamped channel by channel, an
                // edge's opacity was pulled up with its colour left as it was — a rim darker than both the cloud and the
                // sky, against the light (2026-12-09, the user's screenshots)
                float aLo = now.a, aHi = now.a;
                float3 cLo = 1e6, cHi = -1e6;
                [unroll] for (int y = -1; y <= 1; y++)
                [unroll] for (int x = -1; x <= 1; x++)
                {
                    float4 c = March(m + int2(x, y));
                    aLo = min(aLo, c.a); aHi = max(aHi, c.a);
                    if (c.a > 0.02) { float3 u = c.rgb / c.a; cLo = min(cLo, u); cHi = max(cHi, u); }
                }
                float aPad = (aHi - aLo) * 0.25 + 0.01;   // a little slack: the grain is not detail
                float3 cPad = max(cHi - cLo, 0.0) * 0.25 + 0.01;
                aLo -= aPad; aHi += aPad; cLo -= cPad; cHi += cPad;

                float2 uv;
                float3 dir = PixelDir((hp + 0.5) * _CloudHistorySize.zw);
                // Where this bit of cloud was last frame: the air moved with the wind (and the camera with the ship).
                // Without it a cloud moving across the sky was held back by its history and caught up in steps
                // (2026-12-09: jerky with the drift ×4). At the march's first hit this frame; with no cloud there, at
                // the lower third of the layer (was always there: on a cumulonimbus, 3–10 km up, the history missed —
                // grain, and noise balls catching up over a few frames as the air drifted, the user, 2026-12-09)
                float3 prevDir = dir;
                if (dir.y > 0.0)
                {
                    float hc = _CloudCam.y;
                    float tHit = LOAD_TEXTURE2D(_CloudMarchDepth, clamp(m, int2(0, 0), int2(_CloudMarchSize.xy) - 1)).r * 1000.0;
                    float tMid = tHit > 0.0 ? tHit : ShellExit((EarthR + hc) * dir.y, hc, _CloudLayer.x + _CloudLayer.y * 0.3);
                    prevDir = normalize(dir * tMid - _CloudMotion.xyz);
                }
                if (_CloudCam.w > 0.5 && PrevUV(prevDir, uv))
                {
                    float4 h = SAMPLE_TEXTURE2D_LOD(_CloudHistoryTex, sampler_cloud_linear_clamp, uv, 0);
                    float a = clamp(h.a, aLo, aHi);
                    // its colour: its own where it had any, else this frame's
                    float3 u = h.a > 0.02 ? h.rgb / h.a : (now.a > 0.02 ? now.rgb / now.a : 0.0);
                    if (cHi.x >= cLo.x) u = clamp(u, cLo, cHi);   // (no cloud round it: no colour to keep it in)
                    float4 past = float4(u * a, a);
                    // The new frame's share 0.1 (was 0.35 with the checkerboard, 0.2 without — 2026-12-09, the user: grain
                    // on the cumulonimbus; of the suspects only more history took it away); on edges (the opacity round
                    // it differs) up to 0.35: there the history lags the most
                    float share = lerp(0.1, 0.35, saturate((aHi - aLo - 0.1) * 2.0));
                    // M19.18: while the camera turns the history lags behind the view: up to 0.6 of the new frame as the
                    // turn nears 0.5° a frame (past it the history starts afresh, CloudsRenderPass), the pixels not marched
                    // this frame leaning toward its smooth samples
                    float turnK = saturate(_CloudTurn / 0.5);
                    share = max(share, 0.6 * turnK);
                    if (!fresh && turnK > 0.01)
                    {
                        float2 mf = checker ? (hp - _CloudFrame.xy) * 0.5 : hp;
                        float4 smooth = SAMPLE_TEXTURE2D_LOD(_CloudMarchTex, sampler_cloud_linear_clamp, (mf + 0.5) * _CloudMarchSize.zw, 0);
                        return lerp(past, smooth, 0.45 * turnK);
                    }
                    return fresh ? lerp(past, now, share) : past;
                }
                if (fresh) return now;
                // Nothing to go on (sky just turned into view): this frame's samples blended smoothly, not the nearest
                // one — the nearest showed as 2×2 blocks with the checkerboard's straight edges on a quick turn (2026-12-09).
                // A march texel stands at the history pixel 2m + this frame's cell
                float2 mf = checker ? (hp - _CloudFrame.xy) * 0.5 : hp;
                return SAMPLE_TEXTURE2D_LOD(_CloudMarchTex, sampler_cloud_linear_clamp, (mf + 0.5) * _CloudMarchSize.zw, 0);
            }
            ENDHLSL
        }

        // ------------------------------------------------------------------ 2: composite over the sky
        Pass
        {
            Name "Composite"
            ZTest LEqual
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex VertFar
            #pragma fragment Frag

            Varyings VertFar(uint id : SV_VertexID)
            {
                Varyings o = VertFull(id);
                o.positionCS.z = UNITY_RAW_FAR_CLIP_VALUE;   // passes only where nothing was drawn: the sky
                return o;
            }

            float4 Frag(Varyings i) : SV_Target
            {
                // Which way up the camera's target lies against our history: found in the game, not by the theory
                // (2026-12-09, D3D12 + intermediate texture: the clouds showed only turned the other way from
                // IsCameraProjectionMatrixFlipped; otherwise they lay upside down under the sea)
                float2 uv = i.positionCS.xy / _CloudScreen.xy;
                if (_CloudScreen.z > 0.5) uv.y = 1.0 - uv.y;
                float4 c = SAMPLE_TEXTURE2D_LOD(_CloudHistoryTex, sampler_cloud_linear_clamp, uv, 0);
                // The lightning's light is laid on here, not marched: in the history a flash would smear over many frames,
                // and between the flashes it costs nothing. The clouds' face is all it knows (the march's first hit)
                [branch] if (_FlashInfo.x > 0.5 && c.a > 0.01)
                {
                    float3 V = PixelDir(uv);
                    float4 near = _CloudMarchDepth.GatherRed(sampler_cloud_linear_clamp, uv) * 1000.0;
                    float4 hit = near > 1.0;
                    float hits = dot(hit, 1.0);
                    float hc = _CloudCam.y;
                    float t = hits > 0.5 ? dot(near, hit) / hits : ShellExit((EarthR + hc) * V.y, hc, _CloudLayer.x);
                    float3 p = _CloudCam.xyz + V * t;
                    p.y += t * t / (2.0 * EarthR);
                    // The clouds' own light and shade stays on it: brighter bulges, darker crevices
                    float lum = dot(c.rgb, float3(0.2126, 0.7152, 0.0722)) / c.a;
                    float even = dot(_CloudAmbient.rgb, float3(0.2126, 0.7152, 0.0722)) * _CloudLight.w * _WeatherSkyLook * _CloudRay.z;
                    float relief = clamp(lum / max(even, 1e-4), 0.4, 1.5);
                    c.rgb += FlashLight(p) * (c.a * relief * exp(-t / _CloudRay.y));
                }
                return c;
            }
            ENDHLSL
        }

    }
}
