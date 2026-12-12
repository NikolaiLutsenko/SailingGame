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
    // The panorama of the far clouds (issue #58): what lies past _CloudPano.x along each way from the camera, round the
    // whole horizon (u: the bearing, from −180°) up to _CloudPano.y radians (v), premultiplied, as the march gives it
    float4 _CloudPano;        // x: its distance, m; y: its top, radians up; w: 1 in use
    float4 _CloudPanoSize;    // xy: texels; zw: 1 / texels
    TEXTURE2D(_CloudPanoTex);
    // ... and how far its clouds are, km (weighted by what they hide; the clear sky: the layer's lower third), for the
    // reprojection (2026-12-12): each slice was marched from where the camera was then, in the air as it lay then
    TEXTURE2D(_CloudPanoDepth);
    float4 _CloudPanoSlices;  // x: texel columns a slice; y: slices
    // per slice: where its march started, moved on with the air since, less where the camera is now, m
    float4 _CloudPanoShift[256];
    SamplerState sampler_cloud_linear_repeat;

    // A way from a slice's origin → its place in the panorama (u wraps round; v kept off the top row's wrap)
    float2 PanoUV(float3 dir)
    {
        float v = asin(clamp(dir.y, -1.0, 1.0)) / _CloudPano.y;
        return float2(atan2(dir.x, dir.z) / 6.2831853 + 0.5, clamp(v, 0.5 * _CloudPanoSize.w, 1.0 - 0.5 * _CloudPanoSize.w));
    }

    float3 PanoShift(float u)
    {
        float col = floor(frac(u) * _CloudPanoSize.x);
        return _CloudPanoShift[(int)min(floor(col / _CloudPanoSlices.x), _CloudPanoSlices.y - 1.0)].xyz;
    }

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

            #include "../CloudsMarch.hlsl"

            struct MarchOut { float4 col : SV_Target0; float depth : SV_Target1; };

            MarchOut Frag(Varyings i)
            {
                MarchOut o;
                // The history pixel this march pixel stands for (with the checkerboard: one of its 2×2)
                float2 mp = floor(i.positionCS.xy);
                float2 hp = _CloudFrame.z > 0.5 ? mp * 2.0 + _CloudFrame.xy : mp;
                float3 V = PixelDir((hp + 0.5) * _CloudHistorySize.zw);
                bool pano = _CloudPano.w > 0.5;
                float Tl, wDepth;
                // The far clouds from the panorama (issue #58): this march goes to its distance, the rest is laid on behind
                o.col = MarchRay(V, hp, 0.0, pano ? _CloudPano.x : 1e9, _CloudFrame.w, o.depth, Tl, wDepth);
            #if !defined(CLOUD_HEAT)
                [branch] if (pano && Tl > 0.003 && V.y > 0.0)
                {
                    // Above the horizon only: a ray below it meets no cloud this side of 100 km (the Earth curves), but
                    // the panorama's bottom row laid clouds into the gap between the sea's far edge and the horizon
                    // (2026-12-12, the user: a strip along the horizon, not in the old build)
                    // Reprojected (2026-12-12, the user: far clouds a little out of place, and the 20 ms redraw on a camera
                    // jump worse than that): a slice is up to a turn old — marched from where the camera was then, the air
                    // drifted on since. Its texel at dirP holds a cloud at S + dirP·d from the camera now (S: the slice's
                    // origin drifted, less the camera); the point along V at that distance from the origin, t = V·S +
                    // √((V·S)² − |S|² + d²), gives the way to look from the origin, normalize(V·t − S). Twice: the
                    // texel found takes its own distance and slice
                    float3 dirP = V;
                    float t = _CloudPano.x;
                    [unroll] for (int k = 0; k < 2; k++)
                    {
                        float2 uvk = PanoUV(dirP);
                        float d = SAMPLE_TEXTURE2D_LOD(_CloudPanoDepth, sampler_cloud_linear_repeat, uvk, 0).r * 1000.0;
                        float3 S = PanoShift(uvk.x);
                        float vs = dot(V, S);
                        t = vs + sqrt(max(vs * vs - dot(S, S) + d * d, 0.0));
                        dirP = normalize(V * t - S);
                    }
                    // the panorama's rows end at its top (no cloud reaches above it); below its horizon the bottom row
                    if (asin(clamp(dirP.y, -1.0, 1.0)) < _CloudPano.y)
                    {
                        float4 p = SAMPLE_TEXTURE2D_LOD(_CloudPanoTex, sampler_cloud_linear_repeat, PanoUV(dirP), 0);
                        o.col.rgb += Tl * p.rgb;
                        o.col.a = 1.0 - Tl * (1.0 - p.a);
                        // its own distance along this ray (was the panorama's): the history finds far clouds by it
                        if (o.depth <= 0.0 && p.a > 0.01) o.depth = max(t, _CloudPano.x) * 0.001;
                    }
                }
            #endif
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

        // ------------------------------------------------------------------ 3: the far clouds' panorama, a slice of it
        // (issue #58): the march from the panorama's distance on
        Pass
        {
            Name "Panorama"
            ZTest Always
            Blend Off

            HLSLPROGRAM
            #pragma vertex VertFull
            #pragma fragment Frag
            #define HEAT(x)
            #include "../CloudsMarch.hlsl"

            struct PanoOut { float4 col : SV_Target0; float depth : SV_Target1; };

            PanoOut Frag(Varyings i)
            {
                PanoOut o;
                float2 px = floor(i.positionCS.xy);
                float az = ((px.x + 0.5) * _CloudPanoSize.z - 0.5) * 6.2831853;
                float el = (px.y + 0.5) * _CloudPanoSize.w * _CloudPano.y;
                float3 V = float3(sin(az) * cos(el), sin(el), cos(az) * cos(el));
                float depth, Tl, wDepth;
                // Each texel marched afresh with a grain that stands still: right in one march (2026-12-12, the user: mixed
                // in by halves, a change of the clouds — the anvils come a few frames later — showed in four turns)
                o.col = MarchRay(V, px, _CloudPano.x, 1e9, 0.0, depth, Tl, wDepth);
                // The distance for the reprojection (2026-12-12): the cloud's, weighted by what it hides; the clear sky
                // and the thin edges lean to the layer's lower third (as the history takes it, Resolve), so the clear
                // texels round a cloud move with it and leave no halo
                float hc = _CloudCam.y;
                float fall = clamp(ShellExit((EarthR + hc) * V.y, hc, _CloudLayer.x + _CloudLayer.y * 0.3), _CloudPano.x, max(_CloudFar.z, _CloudPano.x));
                o.depth = lerp(fall, max(wDepth * 1000.0, _CloudPano.x), saturate(o.col.a * 4.0)) * 0.001;
                return o;
            }
            ENDHLSL
        }
    }
}
