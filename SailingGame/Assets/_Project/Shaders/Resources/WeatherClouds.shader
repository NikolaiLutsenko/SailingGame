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
    float4 _CloudSunDir, _CloudSunColor, _CloudAmbient;
    float4 _CloudRay;         // x: farthest cloud, m; y: haze distance, m; z: brightness; w: big step, share of the distance
    float4 _CloudLight;       // x: forward scattering g; y: back g; z: share of back; w: ambient
    float _CloudLightEvery;   // the light toward the sun is measured on every n-th step inside a cloud, reused between
    float4 _CloudLod;         // x: near light detail to, m; y: map-only light from, m; z: step inside a cloud, share of
                              // the distance; w: how much darker the crevices are in the sky's light
    float4 _CloudDetailLight; // x: × the optical depth of the near detailed steps toward the sun (the balls' shade);
                              // y: × the second and third scattering orders (they fill the shade in)
    float4 _CloudScreen;      // xy: the camera target's pixels; z: turn our history upside down onto it
    float4 _CloudMotion;      // xyz: how far the air moved since last frame minus how far the camera did, m

    TEXTURE2D(_CloudMarchTex);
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
                return CloudDensity(q, h + L.y * k, CloudMapAtPoint(q, h + L.y * k, distance), detailDistance, c);
            }

            float SunMap(float3 p, float h, float3 L, float k, float distance)
            {
                return CloudShape(CloudMapAtDistance(p.xz + L.xz * k - CloudLeanAt(h + L.y * k), distance), h + L.y * k);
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
                    od += CloudShapeK(CloudMapAtDistance(p.xz + L.xz * k[i] - CloudLeanAt(h + L.y * k[i]), distance), h + L.y * k[i], 1.5) * w[i];
                return od;
            }

            // Tall clouds (rain cells, their anvils' roots) between a point and the sun past the near steps (2.15 km):
            // read where the sun's ray crosses a third and two thirds of the tallest top. A cell shades its own foot
            // and every cloud in its shadow, the base clouds under or beside it too (E2R step 4, 2026-12-09, the user)
            float TallSunDepth(float3 p, float h, float3 L, float distance)
            {
                float tall = _CloudFar.w;
                if (tall <= _CloudLayer.y + 1.0 || _CloudProbe.x < 0.5) return 0.0;
                float ly = max(L.y, 0.05);
                float slab = min(tall * 0.35 / ly, 8000.0);   // the path through each third (a cell is not wider)
                float od = 0.0;
                [unroll] for (int i = 0; i < 2; i++)
                {
                    float hk = _CloudLayer.x + tall * (i == 0 ? 0.35 : 0.7);
                    float k = (hk - h) / ly;
                    if (k < 2150.0 || k > 40000.0) continue;
                    float3 q = p + L * k;
                    od += CloudShapeK(CloudMapAtDistance(q.xz - CloudLeanAt(hk), distance), hk, 1.5) * slab;
                }
                return od;
            }

            // ... for a point of an anvil alone: no near detail steps (the anvil has no small detail), the far map steps,
            // the tall clouds and the anvils
            float SunDepthAnvil(float3 p, float h, float3 L, float d)
            {
                return (SunTail(p, h, L, d) + TallSunDepth(p, h, L, d) + CloudAnvilSunDepth(p, h, L, d)) * _CloudLayer.z;
            }

            // Optical depth toward the sun from a point, by the distance (E1 step 2–3, 2026-12-09):
            //   near — three short steps with every detail (20 / 60 / 130 m): neighbouring towers and billows shade
            //     one another, the crevices between them go dark; then the map;
            //   middle — one full step, one of the towers only, then the map (as E0);
            //   far — the map alone (a pixel there is wider than a tower).
            // Between them the two are blended, so no seam shows.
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
                    float n = (SunFull(p, h, L, 20.0, d, d) * 40.0 + SunFull(p, h, L, 60.0, d, d) * 40.0
                            + SunFull(p, h, L, 130.0, d, d) * 100.0) * _CloudDetailLight.x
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
                return (od + tail + TallSunDepth(p, h, L, d) + CloudAnvilSunDepth(p, h, L, d)) * _CloudLayer.z;
            }

            float4 _RainCellsA[48], _RainCellsB[48];   // the rain cells (x, z, radius, top), (grown, presence, seed, anvil)
            int _RainCellCount;

            // Where the ray leaves the last rain cell it passes (with its anvil): each cell bounded by an upright
            // cylinder, ~2.3 radii (its lobed outline), ~5.5 with an anvil, up to its top. Past the base layer the ray
            // goes on only that far: before, every ray marched up to the tallest top, 10 km, cells or not (2026-12-09,
            // the user: thunderstorms 11 ms)
            float CellsExit(float3 cam, float3 V, float b, float hc)
            {
                float tEnd = 0.0;
                float2 d = V.xz;
                float a = max(dot(d, d), 1e-6);
                for (int i = 0; i < _RainCellCount; i++)
                {
                    float4 A = _RainCellsA[i], B = _RainCellsB[i];
                    float r = A.z * (B.w > 0.0 ? 5.5 : 2.3) + 800.0;
                    float2 o = cam.xz - A.xy;
                    float hb = dot(o, d), c = dot(o, o) - r * r;
                    float disc = hb * hb - a * c;
                    if (disc <= 0.0) continue;
                    float sq = sqrt(disc);
                    float tEnter = (-hb - sq) / a, tLeave = (-hb + sq) / a;
                    if (tLeave <= 0.0) continue;
                    float tTop = ShellExit(b, hc, A.w * 1.05 + 300.0);
                    if (tEnter > tTop) continue;   // over the cell's top by the time it reaches it
                    tEnd = max(tEnd, min(tLeave, tTop));
                }
                return tEnd;
            }

            float4 Frag(Varyings i) : SV_Target
            {
                // The history pixel this march pixel stands for (with the checkerboard: one of its 2×2)
                float2 mp = floor(i.positionCS.xy);
                float2 hp = _CloudFrame.z > 0.5 ? mp * 2.0 + _CloudFrame.xy : mp;
                float3 V = PixelDir((hp + 0.5) * _CloudHistorySize.zw);
                if (V.y < -0.01) return 0.0;                // below the horizon the layer is never reached

                float3 cam = _CloudCam.xyz;
                float hc = cam.y;
                float b = (EarthR + hc) * V.y;
                float tIn = ShellExit(b, hc, _CloudLayer.x - _CloudBase.x - _CloudBase.y);   // the lowest a base hangs
                float tOut = ShellExit(b, hc, _CloudLayer.x + _CloudLayer.y);
                [branch] if (_CloudFar.w > _CloudLayer.y + 1.0)   // rain cells stand taller: as far as the ray meets them
                    tOut = max(tOut, min(CellsExit(cam, V, b, hc), ShellExit(b, hc, _CloudLayer.x + _CloudFar.w)));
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
                float3 ambTop = _CloudAmbient.rgb * _CloudLight.w;
                float3 ambLow = ambTop * 0.6;   // the base: lit by the sea and the sky round it, not a dark plate

                float reach = CloudReach();
                float T = 1.0, tFirst = -1.0;
                float3 col = 0.0;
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
                [loop] for (int s = 0; s < 256; s++)
                {
                    if (t > tOut || T < 0.03) break;
                    // Past the near map the steps grow faster: the very far clouds are a few pixels tall
                    float farK = saturate((t - _CloudRay.x) / _CloudRay.x);
                    big = clamp(t * _CloudRay.w, 40.0, lerp(800.0, 2000.0, farK));
                    small = clamp(t * _CloudLod.z, 12.0, 200.0) * (1.0 + 2.0 * farK);
                    float3 p = cam + V * t;
                    float h = hc + V.y * t + t * t / (2.0 * EarthR);
                    float4 m = CloudMapAtPoint(p, h, t);
                    // (Behind a cloud an anvil already costs nothing: the ray ends once it sees no more, T < 3%. Leaving
                    // the anvils out once T < 35% made it worse, +4 ms: without them the ray no longer ended and went
                    // on to the horizon — taken back, 2026-12-09)
                    float4 an = _CloudAnvilInfo.x > 0.0 ? CloudAnvilAtDistance(p.xz, t) : 0.0;
                    bool coarse = _CloudAnvilInfo.z > 0.5;   // heavy clouds: the anvils only roughly
                    // cheap: could the 3D levels (and a base hanging lower than the average) reach here?
                    float shape = CloudShape(float4(m.x + reach * (1.0 + 0.6 * m.w) + 0.2 * m.w, m.yzw), h + _CloudBase.y * 0.5);
                    float anvilHere = CloudAnvilShape(an, h);
                    if (shape <= 0.0 && anvilHere <= 0.0)
                    {
                        lightAge = 0; lightFresh = true;
                        // Above the base layer with no rain cell under the ray's point, nothing can be there: much
                        // bigger steps (the march goes up to the tallest top now, 2026-12-09: 11 ms)
                        float empty = (h > _CloudLayer.x + _CloudLayer.y + 200.0 && m.w < 0.001 && an.x < 0.001) ? 3.0 : 1.0;
                        t += fine > 0 ? small : big * empty;
                        fine = max(fine - 1, 0);
                        continue;
                    }
                    // Only an anvil here: it is smooth and big, so steps × 3 inside it, and its light without the near
                    // detail steps (crossing a 30 km slab in fine steps with full light was most of the 11 ms)
                    bool anvilOnly = shape <= 0.0;
                    // (an anvil: at least 400 m — a 30 km slab crossed in fine steps cost most of a thunderstorm's 5–9 ms)
                    float stepIn = anvilOnly ? max(small * 3.0, min(400.0 + t * 0.01, 1500.0)) * (coarse ? 2.0 : 1.0) : small;
                    // In a rain cell (its share in the map) the steps ×1.6: a body 10–20 km across, crossed in the base
                    // clouds' fine steps, was most of a thunderstorm's cost
                    stepIn *= 1.0 + 0.6 * saturate(m.w * 2.0);
                    if (fine == 0)
                    {
                        // Hit with a big step: back up and cross the cloud in small ones
                        t = max(tIn, t - big) + small * jitter;
                        fine = 8;
                        continue;
                    }
                    fine = 8;
                    float crevice;
                    float dens = anvilOnly ? 0.0 : CloudDensity(p, h, m, t, crevice);
                    if (anvilOnly) crevice = 0.0;
                    [branch] if (an.x > 0.001) dens = max(dens, coarse ? CloudAnvilSoft(an, h) : CloudAnvilDensity(p, h, an, t));
                    if (dens > 0.001)
                    {
                        if (tFirst < 0.0) tFirst = t;
                        float sigma = dens * _CloudLayer.z;
                        if (lightAge <= 0)
                        {
                            od = anvilOnly ? (coarse ? CloudAnvilSunDepth(p, h, L, t) * _CloudLayer.z : SunDepthAnvil(p, h, L, t))
                                           : SunDepth(p, h, L, t);
                            int every = (int)_CloudLightEvery * (anvilOnly ? 2 : 1);   // an anvil's light changes slowly
                            lightAge = lightFresh ? 1 + (int)(lightShift * every) : every;
                            lightFresh = false;
                        }
                        lightAge--;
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
                        // (capped at 3.5 km of cloud above: a rain cell's base dark and heavy, not black; was 2 km)
                        float3 amb = lerp(ambLow, ambTop, hf) * exp(-min(CloudAbove(m, h), 3500.0) * _CloudLayer.z * 0.06);
                        // Under an anvil the sky's light is shut out too (the clouds under it, the tower's foot)
                        if (an.x > 0.001 && h < an.z) amb *= lerp(1.0, 0.35, saturate(an.x * 3.0));
                        amb *= 1.0 - _CloudLod.w * crevice;   // the sky reaches into crevices less
                        float3 S = (sunCol * lit + amb) * sigma;
                        float Ts = exp(-sigma * stepIn);
                        col += T * (S - S * Ts) / max(sigma, 1e-6);
                        T *= Ts;
                    }
                    else { lightAge = 0; lightFresh = true; }
                    t += stepIn;
                }
                if (tFirst < 0.0) return 0.0;

                col *= _WeatherSkyLook * _CloudRay.z;
                // Far clouds sink into the sky behind them, and fade out before the end of the march
                float3 sky = SAMPLE_TEXTURECUBE_LOD(_WeatherSkyCube, sampler_WeatherSkyCube, V, 2).rgb;
                float haze = exp(-tFirst / _CloudRay.y);
                float alpha = 1.0 - T;
                col = lerp(sky * alpha, col, haze);
                float edge = saturate((tMax - tFirst) / (0.25 * tMax));
                return float4(col * edge, alpha * edge);   // premultiplied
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

                // This frame's neighbourhood: the history is kept inside it (a cloud that moved leaves no ghost)
                float4 lo = now, hi = now;
                [unroll] for (int y = -1; y <= 1; y++)
                [unroll] for (int x = -1; x <= 1; x++)
                {
                    float4 c = March(m + int2(x, y));
                    lo = min(lo, c); hi = max(hi, c);
                }
                float4 pad = (hi - lo) * 0.25 + 0.01;   // a little slack: the grain is not detail
                lo -= pad; hi += pad;

                float2 uv;
                float3 dir = PixelDir((hp + 0.5) * _CloudHistorySize.zw);
                // Where this bit of cloud was last frame: the air moved with the wind (and the camera with the ship).
                // Taken at the lower third of the layer. Without it a cloud moving across the sky was held back by its
                // history and caught up in steps (2026-12-09: jerky with the drift ×4)
                float3 prevDir = dir;
                if (dir.y > 0.0)
                {
                    float hc = _CloudCam.y;
                    float tMid = ShellExit((EarthR + hc) * dir.y, hc, _CloudLayer.x + _CloudLayer.y * 0.3);
                    prevDir = normalize(dir * tMid - _CloudMotion.xyz);
                }
                if (_CloudCam.w > 0.5 && PrevUV(prevDir, uv))
                {
                    float4 past = clamp(SAMPLE_TEXTURE2D_LOD(_CloudHistoryTex, sampler_cloud_linear_clamp, uv, 0), lo, hi);
                    return fresh ? lerp(past, now, checker ? 0.35 : 0.2) : past;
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
                return SAMPLE_TEXTURE2D_LOD(_CloudHistoryTex, sampler_cloud_linear_clamp, uv, 0);
            }
            ENDHLSL
        }

    }
}
