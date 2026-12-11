// The rain in the air (Weather/RainEffect, drawn by Weather/RainPass after the sea and the smoke, before the sun shafts).
// MECHANICS.md M17.9.
//   0 March — a quarter (or half) of the resolution: from the camera to what stands there (or the sea, or the clouds' base), reading the rain's
//     map (WeatherClouds.compute → Rain): how much of what lies behind is seen, and the rain's own light;
//   1 Blur — the 4×4 pattern of the steps' offsets smoothed away, not across edges; and the rainbow on the rain;
//   2 Composite — picture × what is seen through + the rain's light, at full resolution, not across edges;
//   3 Drops — the falling drops round the camera;
//   4 Tint — the colour of the clouds' bases over the map, remembered from the clouds' picture: the rain takes it;
//   5 Within — one pixel: a — is the camera in heavy rain, followed slowly; rgb — the haze's colour of all sides;
//   6 Composite with the sun shafts — 2 and the shafts' own composite in one (2026-12-10: cheaper, the same picture);
//   7 Snowflakes — instead of the drops (M17.13);
//   8, 9 — 2 and 6 over what stands before the sky (2 and 6 themselves lie on the sky alone).
Shader "Hidden/SailingGame/Rain"
{
    HLSLINCLUDE
    #pragma target 4.5
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
    #include "../DepthEdge.hlsl"
    #include "../WeatherFog.hlsl"
    #include "../SunShaftsLight.hlsl"
    #include "../LightningLight.hlsl"

    TEXTURE2D(_RainMap);      // r: weak; g: heavy, × _RainSigma.y; b: how far down heavy reaches (1 — the sea); a: cloud
    float4 _CloudMapRect;     // the map's square: the clouds' near map's
    float4 _CloudLayer;       // x: the clouds' base, m
    Texture3D<float2> _CloudErosion;   // the clouds' tiling noise: r — Perlin fBm, 4 cells across its tile
    float4 _RainLook;         // x: dark; y: virga; z: fine streaks; w: the clouds' haze distance, m
    float4 _RainSigma;        // x: weak rain's extinction, 1/m; y: the map's full heavy one; z: —
    float4 _RainWind;         // xy: downwind × the mean slant of the fall (m aside per m down); z: straight 0, an arc 1, a sharper one 2
    float4 _RainStreak;       // xy: how far the clouds' air has drifted, m; z: × a streak's width; w: how far rain fell, m
    float4 _RainKinds;        // drawn or not (F11): x weak, y heavy, z weak rain's virga, w the fine streaks
    float4 _RainDropMove;     // xyz: how far the drops have moved, m (within 420); w: 1 / their speed
    float4 _RainDropDir;      // xyz: the way they fall (unit)
    float4x4 _RainCloudVP;    // direction → the clouds' picture (the camera's turn only)
    TEXTURE2D(_RainCloudPicture);   // the clouds as drawn this frame, premultiplied, row 0 at the top
    TEXTURE2D(_RainTint);     // the clouds' bases' colour over the map; a: how well it is known
    TEXTURE2D(_RainTintPast);
    float4 _RainTintRect;     // the past one's square, moved with the air to now
    float4 _RainTintK;        // x: how much a frame's new sight of a base counts; y: how fast an unseen one is forgotten; z: the past one is good; w: pass 5's x
    float4 _RainSize;         // xy: the march's pixels; zw: 1 / pixels
    float4 _RainSteps;        // x: the march's steps (a multiple of 4); y: skip four at a time where it is dry; z: a thunderstorm: denser by the sea; w: none of it further than this, m
    TEXTURE2D(_RainTex);      // rgb: the rain's light; a: how much of what lies behind is seen
    TEXTURE2D(_RainEndTex);   // the ray's end, m (for the march: pass 5's pixel)
    TEXTURE2D(_ShaftTex);     // the sun shafts, half resolution (SunShafts.shader): r: glow; g: their ray's end, m
    float4 _ShaftSize;        // xy: its pixels
    float4 _ShaftParams;      // the shafts' look
    TEXTURE2D(_RainbowTex);   // the rainbow's colours by the cosine from the point opposite the sun: 0.5 … 1 (Weather/Rainbow)
    float4 _Rainbow;          // xyz: away from the sun (unit); w: how bright it is, 0 — none
    float4 _SnowAir;          // x: it snows; y: a blizzard; z: its gusts' strength; w: how many flakes are light snow's
    float4 _FlakeMove[6];     // xyz: how far each stream of flakes has moved, m (within 420): 0–2 light snow's, 3–5 a blizzard's
    float4 _FlakeLook;        // x: × their size; y: × the greatest by the camera; z: × the cubes they fill; w: × their turning
    float4 _FlakeLight;       // x: × opacity; y: × brightness; z: none nearer than this, m
    float4 _FlakeSwirl;       // x: × light snow's sway; y: × a blizzard's eddies; z: their upright part; w: how much of their way in a frame a blizzard's are smeared along
    float4 _FlakeStep[3];     // xyz: that way, m, by the stream
    TEXTURE2D(_FlakeTex);     // four flakes' sprites, 2 × 2; a: opacity (Weather/SnowflakeArt)
    float4 _GustMove;         // xyz: how far the nearer gusts' veils have blown, m (within 110); w: the time, s
    float4 _GustFar;          // xyz: the farther ones (within 330)
    SamplerState rain_trilinear_clamp_sampler;
    SamplerState rain_linear_clamp_sampler;
    SamplerState rain_linear_repeat_sampler;

    static const float MaxDistance = 40000.0;   // the map reaches ±40 km
    static const float MapTexel = 156.0;
    static const float IntoCloud = 200.0;       // the rain goes on this far up into its cloud: its base melts into it, m

    struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

    Varyings Vert(uint id : SV_VertexID)
    {
        Varyings o;
        o.positionCS = GetFullScreenTriangleVertexPosition(id);
        o.uv = GetFullScreenTriangleTexCoord(id);
        return o;
    }

    Varyings VertFar(uint id : SV_VertexID)
    {
        Varyings o = Vert(id);
        o.positionCS = GetFullScreenTriangleVertexPosition(id, UNITY_RAW_FAR_CLIP_VALUE);
        return o;
    }

    float3 ViewDir(float2 uv)
    {
        return normalize(ComputeWorldSpacePosition(uv, 0.001, UNITY_MATRIX_I_VP) - _WorldSpaceCameraPos);
    }

    // Where the ray through a pixel ends: what stands there, the sea, the clouds' base, the map's reach
    float RayEnd(float2 uv, float3 dir)
    {
        float t = MaxDistance;
        float raw = SampleSceneDepth(uv);
    #if UNITY_REVERSED_Z
        bool something = raw > 1e-7;
    #else
        bool something = raw < 1.0 - 1e-7;
    #endif
        if (something)
            t = min(t, LinearEyeDepth(raw, _ZBufferParams) / max(dot(dir, -UNITY_MATRIX_V[2].xyz), 0.05));
        // The sea is not in the depth texture: the mean sea level stands for it
        if (dir.y < -1e-4) t = min(t, max(_WorldSpaceCameraPos.y, 0.0) / -dir.y);
        if (dir.y > 1e-4) t = min(t, max(_CloudLayer.x + IntoCloud - _WorldSpaceCameraPos.y, 0.0) / dir.y);
        return t;
    }

    // The ray's end where nothing stands
    float RayBack(float3 dir)
    {
        float t = MaxDistance;
        if (dir.y < -1e-4) t = min(t, max(_WorldSpaceCameraPos.y, 0.0) / -dir.y);
        if (dir.y > 1e-4) t = min(t, max(_CloudLayer.x + IntoCloud - _WorldSpaceCameraPos.y, 0.0) / dir.y);
        return t;
    }

    // The rain before something so far off: of the four quarter-size pixels round, those that stand as far
    float4 RainBefore(float2 uv, float end)
    {
        float2 f = uv * _RainSize.xy - 0.5;
        int2 at = int2(floor(f)), last = int2(_RainSize.xy) - 1;
        f -= floor(f);
        float4 sum = 0.0;
        float w = 0.0, far = 0.0, off = 1e9;
        [unroll] for (int k = 0; k < 4; k++)
        {
            int2 o = int2(k & 1, k >> 1);
            int2 a = clamp(at + o, 0, last);
            float2 b = lerp(1.0 - f, f, float2(o));
            float e = LOAD_TEXTURE2D(_RainEndTex, a).r, d = abs(e - end) / max(end, 1.0);
            float kw = (b.x * b.y + 0.001) / (0.02 + d);
            sum += LOAD_TEXTURE2D(_RainTex, a) * kw;
            far += min(e, _RainSteps.w) * kw;
            w += kw;
            off = min(off, d);
        }
        float4 c = sum / w;
        // None stands there (a rope between them): by the way's length, as if the rain were even along it. The whole sky's
        // rain lay on such a rope, off and on as the pixels happened to meet it: it blinked (2026-12-11, the user)
        [branch] if (off > 0.2)
        {
            float T = pow(clamp(c.a, 0.001, 1.0), clamp(min(end, _RainSteps.w) / max(far / w, 1.0), 0.0, 4.0));
            c = float4(c.rgb * ((1.0 - T) / max(1.0 - c.a, 0.001)), T);
        }
        return c;
    }

    // Where in its cloud the rain at height h fell from: so far downwind, m. An arc (2026-12-10, the user: virga bends
    // with the wind's gradient): a drop leaves the cloud moving with it, and the lower, the weaker the wind, so it falls
    // behind faster and faster — upright under the cloud, bent more and more toward the sea
    float2 FellFrom(float h, float base)
    {
        float down = max(base - h, 0.0);
        return _RainWind.xy * (down * pow(max(down / base, 1e-4), _RainWind.z));
    }

    float2 MapUV(float2 xz) { return (xz - _CloudMapRect.xy) * _CloudMapRect.z; }

    // The haze's colour along a view, a little greyed; before snow more: it took a low sun's yellow (2026-12-11, the user)
    float3 HazeColor(float3 dir)
    {
        float3 c = WeatherFogColor(-dir);
        return lerp(dot(c, float3(0.2126, 0.7152, 0.0722)).xxx, c, lerp(0.7, 0.3, _SnowAir.x));
    }

    // The rain before the sky: where the quarter-size pixels show no sky (a gap in the rig), the nearest of those further
    // out that do
    float4 RainBeforeSky(float2 uv, float end, float farthest)
    {
        [branch] if (farthest < 0.8 * end)
        {
            int2 at = int2(floor(uv * _RainSize.xy)), last = int2(_RainSize.xy) - 1;
            float4 best = 0.0;
            float w = 0.0;
            [unroll] for (int y = -2; y <= 2; y++)
                [unroll] for (int x = -2; x <= 2; x++)
                {
                    int2 a = clamp(at + int2(x, y), 0, last);
                    float k = LOAD_TEXTURE2D(_RainEndTex, a).r > 0.8 * end ? 1.0 / (1.0 + x * x + y * y) : 0.0;
                    best += LOAD_TEXTURE2D(_RainTex, a) * k;
                    w += k;
                }
            if (w > 0.0) return best / w;
        }
        return RainBefore(uv, end);
    }

    // The rain over the picture (rgb — added, a — how much of the picture stays), with the sun shafts or without. Drawn
    // twice, the hardware's depth test (each of the MSAA's samples its own) telling the sky from what stands before it: a
    // pixel on a rope's edge is part rope, part sky, and one veil for all of it left the bright sky there unveiled — the
    // rig against the sky shimmered with white dots (2026-12-11, the user)
    float4 Composite(float2 uv, const bool shafts, const bool sky)
    {
        // Off the edges the four pixels are one thing: one filtered read, and the ray's end is not needed at all
        float4 ends = _RainEndTex.GatherRed(rain_linear_clamp_sampler, uv);
        float nearest = min(min(ends.x, ends.y), min(ends.z, ends.w)), farthest = max(max(ends.x, ends.y), max(ends.z, ends.w));
        bool flat = farthest - nearest < 0.03 * nearest, shaftFlat = true;
        if (shafts)
        {
            float4 e = _ShaftTex.GatherGreen(rain_linear_clamp_sampler, uv);
            float n = min(min(e.x, e.y), min(e.z, e.w)), m = max(max(e.x, e.y), max(e.z, e.w));
            shaftFlat = m - n < 0.03 * n;
        }
        float4 c = SAMPLE_TEXTURE2D_LOD(_RainTex, rain_linear_clamp_sampler, uv, 0);
        float glow = 0.0;
        if (shafts) glow = SAMPLE_TEXTURE2D_LOD(_ShaftTex, rain_linear_clamp_sampler, uv, 0).r;
        // A thin rope is in no quarter-size pixel: where the rain is seen at all, the full depth is asked too
        bool seen = !flat || c.a < 0.97;
        [branch] if (!flat || !shaftFlat || seen)
        {
            float3 dir = ViewDir(uv);
            float back = RayBack(dir), end = sky ? back : RayEnd(uv, dir);
            if (sky)
            {
                [branch] if (!flat || farthest < 0.8 * back) c = RainBeforeSky(uv, back, farthest);
            }
            else
            {
                float nearEnd = end, farEnd = end, nearShare = 1.0;
                bool edge = false;
                [branch] if (seen) edge = DepthEdge(uv, end, dir, back, nearEnd, farEnd, nearShare);
                // Its depth is the sky's beside it: what is drawn here is the rope
                bool onSky = edge && dir.y > 0.0 && end > 0.95 * back;
                [branch] if (edge && !onSky)
                {
                    // Both sides' rain, by how much of each there is. The depth's own pixel counts the most, but not for
                    // all: which side it meets changes from frame to frame. (One of them the sky: it has its own draw)
                    float k = dir.y > 0.0 && farEnd > 0.95 * back ? 1.0
                            : end < nearEnd * 1.12 ? 0.5 + 0.5 * saturate((nearShare - 0.3) * 2.5) : 0.3 * saturate((nearShare - 0.05) * 4.0);
                    c = RainBefore(uv, nearEnd);
                    [branch] if (k < 1.0) c = lerp(RainBefore(uv, farEnd), c, k);
                }
                else if (onSky || !flat || (seen && end < nearest * 0.8)) c = RainBefore(uv, onSky ? nearEnd : end);
            }
            [branch] if (shafts && !shaftFlat)
            {
                // The shafts' rays end sooner: at the clouds' very base, and 20 km at most (SunShafts.shader)
                float shaftEnd = min(end, 20000.0);
                if (dir.y > 1e-4) shaftEnd = min(shaftEnd, max(_CloudLayer.x - _WorldSpaceCameraPos.y, 0.0) / dir.y);
                float2 sf = uv * _ShaftSize.xy - 0.5;
                int2 sat = int2(floor(sf)), slast = int2(_ShaftSize.xy) - 1;
                sf -= floor(sf);
                float ssum = 0.0, sw = 0.0;
                [unroll] for (int n2 = 0; n2 < 4; n2++)
                {
                    int2 so = int2(n2 & 1, n2 >> 1);
                    float2 v = LOAD_TEXTURE2D(_ShaftTex, clamp(sat + so, 0, slast)).rg;
                    float2 sb = lerp(1.0 - sf, sf, float2(so));
                    float skw = (sb.x * sb.y + 0.001) / (0.02 + abs(v.g - shaftEnd) / max(shaftEnd, 1.0));
                    ssum += v.r * skw;
                    sw += skw;
                }
                glow = ssum / sw;
            }
        }
        float3 light = shafts ? SunShaftsLight(glow, _ShaftParams) : 0.0;
        // Nothing here: nothing to blend
        if (c.a > 0.998 && max(c.r, max(c.g, c.b)) < 0.002 && max(light.r, max(light.g, light.b)) < 0.0005) discard;
        if (any(isnan(c))) c = float4(0, 0, 0, 1);
        if (any(isnan(light))) light = 0.0;
        // Lightning lights the rain up, the more the thicker it is
        [branch] if (_FlashInfo.x > 0.5) light += FlashAlong(_WorldSpaceCameraPos, ViewDir(uv), farthest) * (0.5 * (1.0 - c.a));
        return float4(c.rgb + light, c.a);
    }

    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off

        Pass
        {
            Name "March"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag

            static const float Bayer[16] = { 0, 8, 2, 10,  12, 4, 14, 6,  3, 11, 1, 9,  15, 7, 13, 5 };

            // The streaks' noise at a point of the rain, 0..1 (0.5 on average), in the air of its cloud: it goes with
            // the cloud and falls with the time, and the camera's move changes nothing in it (2026-12-10, the user: read
            // on a circle round the camera it moved with the camera). Long and thin along the fall. Its size goes with
            // the distance in doublings, ~1.1° of the view at any of them
            float StreakNoise(float2 from, float h, float t)
            {
                float level = log2(clamp(t * 0.02, 40.0, 2400.0) / 40.0), i = floor(level);
                float n[2];
                [unroll] for (int k = 0; k < 2; k++)
                {
                    float tile = 160.0 * exp2(i + k) * _RainStreak.z;   // 4 cells of noise
                    float3 u = float3(from.x, (h + _RainStreak.w) / 12.0, from.y) / tile + (i + k) * 0.37;
                    n[k] = _CloudErosion.SampleLevel(rain_linear_repeat_sampler, u, 0).r;
                }
                // Half of each is less uneven than either: stretched back, or the rain thinned and thickened with the
                // distance all the way in
                float mix = level - i;
                return 0.5 + (lerp(n[0], n[1], mix) - 0.5) / sqrt(mix * mix + (1.0 - mix) * (1.0 - mix));
            }

            // Over which place of the map a point of the ray lies, so far along it
            float2 MapPlace(float3 dir, float t, float base)
            {
                float3 p = _WorldSpaceCameraPos + dir * t;
                return p.xz + FellFrom(max(p.y + t * t / 12742000.0, 0.0), base);
            }

            struct Out { float4 rain : SV_Target0; float end : SV_Target1; };

            Out frag(Varyings i)
            {
                Out o;
                float3 dir = ViewDir(i.uv);
                float tEnd = RayEnd(i.uv, dir);
                o.end = tEnd;
                tEnd = min(tEnd, _RainSteps.w);

                uint2 px = uint2(i.positionCS.xy) & 3u;
                float offset = (Bayer[px.y * 4 + px.x] + 0.5) / 16.0;
                float base = max(_CloudLayer.x, 100.0);
                float sharp = 7.0 * _RainLook.z * _RainKinds.w;
                float T = 1.0, prev = 0.0;
                // Each step is lit by itself and covered by the rain before it (2026-12-10, the user: from inside the rain
                // other virgas were dark blobs — one colour and distance for the whole ray let a far one darken the near veil)
                float3 haze = HazeColor(dir), light = 0.0;
                float3 around = LOAD_TEXTURE2D(_RainEndTex, int2(0, 0)).rgb;   // the same of all sides
                const float3 w = float3(0.2126, 0.7152, 0.0722);
                float hazeLum = dot(haze, w);
                float within = LOAD_TEXTURE2D(_RainEndTex, int2(0, 0)).a;   // is the camera itself in heavy rain, 0..1
                int steps = (int)_RainSteps.x;
                [loop] for (int s = 0; s < steps; s += 4)
                {
                // Four steps at a time left out where the map is dry all round them: one read of a coarse level of it,
                // whose texel is no smaller than the place they span. The picture stays the same
                [branch] if (_RainSteps.y > 0.5)
                {
                    float e0 = s / (float)steps, e1 = (s + 4.0) / steps;
                    e0 = tEnd * e0 * sqrt(e0);
                    e1 = tEnd * e1 * sqrt(e1);
                    float2 mid = MapPlace(dir, (e0 + e1) * 0.5, base);
                    float span = max(distance(mid, MapPlace(dir, e0, base)), distance(mid, MapPlace(dir, e1, base))) + (e1 - e0) * 0.2;
                    float lod = ceil(log2(max(2.0 * span / MapTexel, 1.0)));
                    float2 wet = SAMPLE_TEXTURE2D_LOD(_RainMap, rain_trilinear_clamp_sampler, MapUV(mid), min(lod, 9.0)).rg * _RainKinds.xy;
                    if (wet.x + wet.y < 1e-4) { prev = e1; continue; }
                }
                [loop] for (int k = s; k < s + 4; k++)
                {
                    // Closer steps near the camera
                    float edge = (k + 1.0) / steps;
                    edge = tEnd * edge * sqrt(edge);
                    float dt = edge - prev;
                    float t = prev + dt * offset;
                    prev = edge;
                    float3 p = _WorldSpaceCameraPos + dir * t;
                    float h = max(p.y + t * t / 12742000.0, 0.0);   // the clouds sink behind the earth's curve
                    float f = saturate(h / base);
                    float2 from = p.xz + FellFrom(h, base);
                    float2 uv = MapUV(from);
                    float2 out2 = abs(uv - 0.5) * 2.0;
                    float inside = saturate((0.99 - max(out2.x, out2.y)) * 8.0);
                    if (inside <= 0.0) continue;
                    // The map blurred to the step's length (the steps' offsets and the blur after make it 4× finer)
                    float4 m = SAMPLE_TEXTURE2D_LOD(_RainMap, rain_trilinear_clamp_sampler, uv, clamp(log2(max(dt / MapTexel * 0.25, 1.0)), 0.0, 4.0));
                    m.rg *= _RainKinds.xy;
                    if (m.r + m.g < 0.004) continue;

                    // The streaks only from aside: close by they are broad smudges, so inside the rain it is an even veil
                    // (and seen from inside, through it, they blur the more rain there is between)
                    float aside = smoothstep(400.0, 2500.0, t) * lerp(1.0, T, within);
                    // A big mass of rain is no row of contrasty streaks (2026-12-10, the user): where it is heavy for
                    // ~2.5 km round, only a big faint unevenness is left; the fine streaks are a thin virga's
                    float n = 0.5, streak = 1.0;
                    [branch] if (aside * sharp > 0.01)
                    {
                        float big = smoothstep(0.06, 0.3, _RainKinds.y * SAMPLE_TEXTURE2D_LOD(_RainMap, rain_trilinear_clamp_sampler, uv, 4.0).g);
                        n = StreakNoise(from - _RainStreak.xy, h, min(t, 40000.0) * lerp(1.0, 3.0, big));
                        n = lerp(n, 0.5, 0.8 * big);
                        streak = lerp(1.0, exp((n - 0.5) * sharp) * exp(-0.5 * sharp * sharp * 0.017 * pow(1.0 - 0.8 * big, 2.0)), aside);   // (the mean back to 1)
                    }

                    // Heavy. Virga: at a shower's edges it does not reach the sea — each streak ends at its own height —
                    // and thins out on the way
                    float reach = m.b, floorAt = 1.0 - reach - 0.35 * reach * reach + (0.5 - n) * 0.8 * saturate((1.0 - reach) * 3.0);
                    float fall = smoothstep(floorAt - 0.35, floorAt + 0.35, f);   // whole at reach 1, with no step on the way to it
                    fall *= max(lerp(1.0, 0.35 + 0.65 * f, _RainLook.y * (1.0 - reach * reach)), 0.0);
                    float heavy = m.g * _RainSigma.y * fall * streak * (1.0 + 0.8 * _RainSteps.z * (1.0 - f) * (1.0 - f));
                    // Weak: an even haze close by; from aside a faint virga too (the user)
                    float virga = aside * _RainKinds.z;
                    float weak = m.r * _RainSigma.x * lerp(1.0, lerp(1.0, streak, 0.7) * max(lerp(1.0, 0.45 + 1.1 * f, _RainLook.y), 0.0), virga);

                    float part = heavy / max(heavy + weak, 1e-7);
                    // (weak rain only up to the base: over it, between small clouds, it lay as a flat bright sheet)
                    float top = saturate((base + IntoCloud * part - h) / 300.0);
                    float od = max(heavy, weak) * top * inside * dt * exp(-t / _RainLook.w);   // far rain is lost in the haze
                    float a = T * (1.0 - exp(-od));
                    // Up by the cloud of the cloud's colour, down by the sea more of the haze's
                    float own = lerp(lerp(0.15, 0.75, f) * _RainKinds.z, lerp(0.6, 1.0, f), part);
                    // ... and inside the rain: round the camera, and the more the more rain is already on the way
                    float lit = within * max(1.0 - smoothstep(0.0, 5000.0, t), 1.0 - T * T);
                    own *= 1.0 - 0.5 * lit;
                    float4 tint = SAMPLE_TEXTURE2D_LOD(_RainTint, rain_linear_clamp_sampler, uv, 0);
                    float3 cloud = lerp(haze * 0.65, tint.rgb, tint.a);
                    // Rain in a cloud's shade is never brighter than the haze behind it (2026-12-10, the user's
                    // screenshot: bright bands on far weak rain — a cloud's sunlit side taken for its base)
                    cloud *= min(1.0, 0.95 * hazeLum / max(dot(cloud, w), 1e-4)) * (1.0 - _RainLook.x);
                    // Seen from outside, its hazy part stands in the cloud's shade too; inside it is bright all round
                    float shade = lerp(saturate(1.0 - _RainLook.x) * lerp(1.0, 0.7 + 0.2 * _SnowAir.x, part), 1.0, lit);
                    // Heavy rain hides the sun: toward a low one it is not its orange haze, but that of all sides
                    light += a * lerp(lerp(haze, min(haze, around), 0.8 * part) * (0.9 * shade), cloud, own);
                    T *= exp(-od);
                    if (T < 0.03) break;
                }
                if (T < 0.03) break;
                }

                o.rain = float4(light, T);
                return o;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Blur"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag

            float Gap(float shade)
            {
                return smoothstep(_WeatherSunGapFrom.x, max(_WeatherSunGapFrom.y, _WeatherSunGapFrom.x + 0.01), shade);
            }

            // How much of the rain along a view the sun reaches past the clouds, 0..1: only lit rain has a rainbow (M17.12).
            // Four places on the way, the nearer the more the thicker the rain; a shower's own shade does not count (its
            // sunlit front is what one sees), but the sea under it is dark
            float SunlitRain(float3 dir, float end, float seen)
            {
                [branch] if (_CloudShadowRect.w < 0.5) return 1.0;
                float2 slope = _WeatherSunDir.xz / max(_WeatherSunDir.y, 0.06);
                float reach = min(end, 16000.0), sum = 0.0, w = 0.0;
                float fade = pow(max(seen, 0.02), reach / max(end, 1.0) / 4.0), k = 1.0;
                [unroll] for (int n = 0; n < 4; n++)
                {
                    float3 p = _WorldSpaceCameraPos + dir * (reach * (n + 0.5) / 4.0);
                    float2 uv = (p.xz - slope * max(p.y, 0.0) - _CloudShadowRect.xy) * _CloudShadowRect.z;
                    sum += k * Gap(SAMPLE_TEXTURE2D_LOD(_CloudShadowMap, sampler_CloudShadowMap, uv, 1).g);
                    w += k;
                    k *= fade;
                }
                float2 sea = (_WorldSpaceCameraPos.xz + dir.xz * reach - _CloudShadowRect.xy) * _CloudShadowRect.z;
                float shade = Gap(SAMPLE_TEXTURE2D_LOD(_CloudShadowMap, sampler_CloudShadowMap, sea, 1).r);
                return sum / w * lerp(1.0, shade, saturate(-dir.y * 15.0));
            }

            float4 frag(Varyings i) : SV_Target
            {
                int2 at = int2(i.positionCS.xy), last = int2(_RainSize.xy) - 1;
                float here = LOAD_TEXTURE2D(_RainEndTex, at).r;
                float4 sum = 0.0;
                float w = 0.0;
                // 4×4: every offset of the pattern once
                [unroll] for (int y = -1; y <= 2; y++)
                    [unroll] for (int x = -1; x <= 2; x++)
                    {
                        int2 a = clamp(at + int2(x, y), 0, last);
                        float k = 1.0 / (0.05 + abs(LOAD_TEXTURE2D(_RainEndTex, a).r - here) / max(here, 1.0));
                        sum += LOAD_TEXTURE2D(_RainTex, a) * k;
                        w += k;
                    }
                float4 c = sum / w;
                // The rainbow: the sun's light by the angle from the point opposite it, as much as there is rain in the way
                // (M17.12). Here, at a quarter of the resolution, it is all but free
                [branch] if (_Rainbow.w > 0.0)
                {
                    float3 dir = ViewDir(i.uv);
                    float x = dot(dir, _Rainbow.xyz) * 2.0 - 1.0;
                    float3 bow = x > 0.0 ? SAMPLE_TEXTURE2D_LOD(_RainbowTex, rain_linear_clamp_sampler, float2(x, 0.5), 0).rgb : 0.0;
                    [branch] if (max(bow.r, max(bow.g, bow.b)) > 0.004)
                    {
                        float rain = 1.0 - c.a;
                        float3 sun = _MainLightColor.rgb * lerp(float3(1, 1, 1), _WeatherSunGap.rgb, _WeatherSunGap.w);
                        // (not on what stands close by: the little rain before a ship's shaded side may itself be lit)
                        rain *= smoothstep(100.0, 1000.0, here) * SunlitRain(dir, here, 1.0 - rain);
                        c.rgb += bow * sun * (_Rainbow.w * rain);
                    }
                }
                // A blizzard's gusts (M17.13): veils of snow blown past the camera, at two distances, before what stands
                // further; only where the blizzard itself is
                [branch] if (_SnowAir.y * _SnowAir.z > 0.0)
                {
                    float3 cam = _WorldSpaceCameraPos, dir = ViewDir(i.uv);
                    float g = SAMPLE_TEXTURE2D_LOD(_RainMap, rain_trilinear_clamp_sampler, MapUV(cam.xz + FellFrom(max(cam.y, 0.0), max(_CloudLayer.x, 100.0))), 1.0).g;
                    float blow = smoothstep(0.4, 0.9, g) * _SnowAir.z * saturate((_CloudLayer.x - cam.y) / 200.0);
                    float od = 0.0;
                    [unroll] for (int k = 0; k < 2; k++)
                    {
                        float d = k == 0 ? 35.0 : 130.0, tile = k == 0 ? 110.0 : 330.0;
                        float3 u = (cam + dir * d - (k == 0 ? _GustMove.xyz : _GustFar.xyz)) / tile;
                        u.y *= 2.0;
                        float n = _CloudErosion.SampleLevel(rain_linear_repeat_sampler, u, 0).r;
                        od += smoothstep(0.45, 0.8, n) * smoothstep(0.4 * d, 1.2 * d, here) * (k == 0 ? 0.35 : 0.55);
                    }
                    float T = exp(-od * blow);
                    c = float4(HazeColor(dir) * 0.95 * (1.0 - T) + c.rgb * T, c.a * T);
                }
                return c;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Composite"
            ZTest LEqual
            Blend One SrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex VertFar
            #pragma fragment frag

            float4 frag(Varyings i) : SV_Target { return Composite(i.uv, false, true); }
            ENDHLSL
        }

        // The drops round the camera: thin streaks standing in the world (a cube of them wraps round the camera as it
        // moves), falling with the wind; hidden by what stands in front. How many — by the rain's map at the camera
        Pass
        {
            Name "Drops"
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex VertDrop
            #pragma fragment frag

            struct Drop { float4 positionCS : SV_POSITION; float4 color : COLOR; float2 at : TEXCOORD0; };

            float3 Hash(float n)
            {
                float3 p = frac(n * float3(0.1031, 0.1030, 0.0973));
                p += dot(p, p.yzx + 33.33);
                return frac((p.xxy + p.yzz) * p.zyx);
            }

            Drop VertDrop(uint id : SV_VertexID)
            {
                Drop o;
                o.positionCS = float4(0, 0, -10, 1);
                o.color = 0.0;
                o.at = 0.0;
                uint drop = id / 6u, corner = id % 6u;
                float3 cam = _WorldSpaceCameraPos;
                float4 m = SAMPLE_TEXTURE2D_LOD(_RainMap, rain_trilinear_clamp_sampler, MapUV(cam.xz + FellFrom(cam.y, max(_CloudLayer.x, 100.0))), 2.0);
                m.rg *= _RainKinds.xy;
                // Weak rain: finer drops, and more of them than its share of a downpour (2026-12-10, the user: they were
                // too big); heavy: full size
                float big = lerp(0.55, 1.0, smoothstep(0.02, 0.3, m.g));
                float power = max(m.r * 0.32, saturate(0.35 + m.g * 0.65) * smoothstep(0.02, 0.35, m.g));
                float3 r = Hash(drop + 1.0), r2 = Hash(drop + 7919.0);
                if (r2.x >= power || cam.y > _CloudLayer.x) return o;

                // A third each within ±6, ±15 and ±35 m: near ones big, far ones many
                float side = drop % 3u == 0u ? 12.0 : drop % 3u == 1u ? 30.0 : 70.0;
                float3 p = cam + (frac(r + (_RainDropMove.xyz - cam) / side) - 0.5) * side;
                if (p.y < 0.0) return o;
                float3 to = p - cam;
                float dist = length(to), reach = side * 0.5;
                float3 along = _RainDropDir.xyz;
                float3 across = cross(along, to);
                across /= max(length(across), 1e-4);
                // Never thinner than about a pixel: thinner it would flicker, so it fades instead
                float thin = 0.0012 * big, wide = max(thin, dist * 0.0007 * big);
                float len = lerp(0.35, 0.7, r2.y) * big;
                float2 c = float2(corner == 1u || corner == 2u || corner == 4u ? 1.0 : -1.0, corner >= 2u && corner != 3u ? 1.0 : -1.0);
                p += across * (c.x * wide) + along * (c.y * len * 0.5);
                o.positionCS = TransformWorldToHClip(p);
                float fade = saturate((reach - dist) / (reach * 0.4)) * saturate((dist - 0.5 / big) / 1.5);   // (right at the eye even a fine one is a long line)
                o.color = float4(HazeColor(to / max(dist, 1e-3)) * 1.1, fade * lerp(0.2, 0.4, r2.z));
                o.at = c;
                return o;
            }

            float4 frag(Drop i) : SV_Target
            {
                float2 k = 1.0 - i.at * i.at;   // soft to its sides and ends
                return float4(i.color.rgb, i.color.a * k.x * k.y);
            }
            ENDHLSL
        }

        // The colour of the clouds' bases, remembered over the map (2026-12-10, the user: near a virga its colour jumped —
        // looked up on the screen, it was lost once the cloud above left the screen; here it stays, and changes slowly)
        Pass
        {
            Name "Tint"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag

            static const float Side = 64.0;

            float4 frag(Varyings i) : SV_Target
            {
                float2 xz = _CloudMapRect.xy + i.positionCS.xy / Side / _CloudMapRect.z;
                float2 pastUV = (xz - _RainTintRect.xy) * _RainTintRect.z;
                float4 past = 0.0, near = 0.0;
                [branch] if (_RainTintK.z > 0.5 && all(pastUV > 0.0) && all(pastUV < 1.0))
                {
                    past = SAMPLE_TEXTURE2D_LOD(_RainTintPast, rain_linear_clamp_sampler, pastUV, 0);
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        float2 o = k == 0 ? float2(1, 0) : k == 1 ? float2(-1, 0) : k == 2 ? float2(0, 1) : float2(0, -1);
                        float4 s = SAMPLE_TEXTURE2D_LOD(_RainTintPast, rain_linear_clamp_sampler, pastUV + o * 1.5 / Side, 0);
                        near += float4(s.rgb * s.a, s.a);
                    }
                    near = near.a > 1e-3 ? float4(near.rgb / near.a, near.a * 0.25) : 0.0;
                }

                // The base here as the clouds' picture shows it: the darkest of a few heights (its sunlit sides are brighter)
                float3 seen = 0.0;
                float best = 1e9;
                float2 d = xz - _WorldSpaceCameraPos.xz;
                [unroll] for (int y = -1; y <= 2; y++)
                {
                    float3 to = float3(d.x, _CloudLayer.x + y * 100.0 - dot(d, d) / 12742000.0 - _WorldSpaceCameraPos.y, d.y);
                    float4 c = mul(_RainCloudVP, float4(to, 0.0));
                    if (c.w <= 0.0) continue;
                    float2 uv = c.xy / c.w * 0.5 + 0.5;
                #if UNITY_UV_STARTS_AT_TOP
                    uv.y = 1.0 - uv.y;
                #endif
                    if (any(abs(uv - 0.5) > 0.49)) continue;
                    float4 s = SAMPLE_TEXTURE2D_LOD(_RainCloudPicture, rain_linear_clamp_sampler, uv, 0);
                    if (s.a < 0.6) continue;
                    s.rgb /= s.a;
                    float lum = dot(s.rgb, float3(0.2126, 0.7152, 0.0722));
                    if (lum < best) { best = lum; seen = s.rgb; }
                }

                float4 o = past;
                // Unseen or little known: its neighbours'
                o.rgb = past.a > 1e-3 ? lerp(past.rgb, near.rgb, near.a > 1e-3 ? 0.1 : 0.0) : near.rgb;
                o.a = max(past.a, near.a * 0.97) * _RainTintK.y;
                if (best < 1e8)
                {
                    float k = o.a < 0.05 ? 1.0 : _RainTintK.x;
                    o.rgb = lerp(o.rgb, seen, k);
                    o.a = lerp(o.a, 1.0, _RainTintK.x);   // a base just come into sight counts gradually
                }
                return any(isnan(o)) ? float4(0, 0, 0, 0) : o;
            }
            ENDHLSL
        }

        // Is the camera in heavy rain, 0..1: over a kilometre or so and a couple of seconds (2026-12-10, the user: jumps on
        // the way into a virga — a fast camera crossed the old few hundred metres in a blink)
        Pass
        {
            Name "Within"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag

            float4 frag(Varyings i) : SV_Target
            {
                float3 cam = _WorldSpaceCameraPos;
                float2 uv = MapUV(cam.xz + FellFrom(max(cam.y, 0.0), max(_CloudLayer.x, 100.0)));
                float now = smoothstep(0.02, 0.35, _RainKinds.y * SAMPLE_TEXTURE2D_LOD(_RainMap, rain_trilinear_clamp_sampler, uv, 3.0).g);
                float past = LOAD_TEXTURE2D(_RainTintPast, int2(0, 0)).a;
                return float4(HazeColor(float3(0.0, -1.0, 0.0)), _RainTintK.z > 0.5 && past >= 0.0 && past <= 1.0 ? lerp(past, now, _RainTintK.w) : now);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Composite with the sun shafts"
            ZTest LEqual
            Blend One SrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex VertFar
            #pragma fragment frag

            float4 frag(Varyings i) : SV_Target { return Composite(i.uv, true, true); }
            ENDHLSL
        }

        // The snowflakes round the camera (M17.13): ragged sprites, as the drops in cubes that wrap round it. Light snow's
        // sway slowly down; a blizzard's, where it is one, are blown in three streams and swirled
        Pass
        {
            Name "Snowflakes"
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex VertFlake
            #pragma fragment frag

            struct Flake { float4 positionCS : SV_POSITION; half4 color : COLOR; float2 at : TEXCOORD0; };

            float3 Hash(float n)
            {
                float3 p = frac(n * float3(0.1031, 0.1030, 0.0973));
                p += dot(p, p.yzx + 33.33);
                return frac((p.xxy + p.yzz) * p.zyx);
            }

            // The air's eddies, m: neighbours go together, so whirls are seen and not a shiver. p goes with the stream, or a fast
            // one shivered through them; whole waves in the 420 m it wraps at
            float3 Swirl(float3 p, float time)
            {
                // (mostly sideways: up and down it looked heavy)
                return float3(1.0, _FlakeSwirl.z, 1.0) * _FlakeSwirl.y * (1.1 * sin(p.yzx * 0.44880 + time * float3(1.9, 1.5, 2.2))
                     + 0.5 * sin(p.zxy * 1.10704 - time * float3(3.1, 3.7, 2.7) + 1.7));
            }

            Flake VertFlake(uint id : SV_VertexID)
            {
                Flake o;
                o.positionCS = float4(0, 0, -10, 1);
                o.color = 0.0;
                o.at = 0.0;
                uint flake = id / 6u, corner = id % 6u;
                bool storm = flake >= (uint)_SnowAir.w;
                float3 cam = _WorldSpaceCameraPos;
                float base = max(_CloudLayer.x, 100.0);
                float g = SAMPLE_TEXTURE2D_LOD(_RainMap, rain_trilinear_clamp_sampler, MapUV(cam.xz + FellFrom(max(cam.y, 0.0), base)), 1.0).g;
                float power = storm ? smoothstep(0.4, 0.9, g) : smoothstep(0.02, 0.3, g);
                float3 r = Hash(flake + 1.0), r2 = Hash(flake + 7919.0);
                if (r2.x >= power || cam.y > _CloudLayer.x) return o;

                // A third each within ±6, ±15 and ±35 m; the streams apart from that
                uint stream = (flake / 3u) % 3u + (storm ? 3u : 0u);
                float side = flake % 3u == 0u ? 12.0 : flake % 3u == 1u ? 30.0 : 70.0;
                side *= _FlakeLook.z;
                float3 p = cam + (frac(r + (_FlakeMove[stream].xyz - cam) / side) - 0.5) * side;
                if (p.y < 0.0) return o;
                float reach = side * 0.5, fade = saturate((reach - distance(p, cam)) / (reach * 0.4));   // (before the sway: no popping at the cube's side)
                float time = _GustMove.w;
                if (storm) p += Swirl((p - _FlakeMove[stream].xyz) / _FlakeLook.z, time);
                else
                {
                    float2 ph = time * (0.4 + 0.6 * r2.yz) + r.xz * 6.2832;
                    p.xz += sin(ph) * ((0.12 + 0.3 * r2.z) * _FlakeSwirl.x);
                }
                float3 to = p - cam;
                float dist = max(length(to), 1e-3);
                // Near the eye no bigger than so much of the view, never thinner than a pixel: fainter instead
                float size = min(lerp(0.006, 0.012, r.y * r2.y) * _FlakeLook.x, dist * 0.007 * _FlakeLook.y), wide = max(size, dist * 0.0007);
                // Flat to the picture, turning: turned to the eye they were stretched toward the picture's edges
                // (2026-12-11, the user)
                float2 c = float2(corner == 1u || corner == 2u || corner == 4u ? 1.0 : -1.0, corner >= 2u && corner != 3u ? 1.0 : -1.0);
                float sn, co;
                sincos(r.z * 6.2832 + time * (r2.y - 0.5) * (storm ? 6.0 : 1.5) * _FlakeLook.w, sn, co);
                float2 at = float2(c.x * co - c.y * sn, c.x * sn + c.y * co) * wide;
                float alpha = fade * saturate((dist - _FlakeLight.z) / (1.0 + _FlakeLight.z)) * sqrt(size / wide);
                alpha *= saturate((power - r2.x) * 12.0 + 0.1);   // (the map's shimmer does not blink the last ones)
                [branch] if (storm)
                {
                    // Its way across the picture since the last frame, m at its distance: smeared along it, and one that
                    // jumps too far each frame to be followed fades (2026-12-11, the user: some blinked for a frame or two)
                    float3 v = mul((float3x3)UNITY_MATRIX_V, to), d = mul((float3x3)UNITY_MATRIX_V, _FlakeStep[stream - 3u].xyz);
                    float z = max(-v.z, 0.05);
                    float2 way = d.xy + v.xy / z * d.z;
                    float far = length(way);
                    alpha *= 1.0 - smoothstep(0.12, 0.35, far / z);
                    float smear = min(0.5 * _FlakeSwirl.w * far, 0.06 * dist);
                    [branch] if (smear > 0.5 * wide)
                    {
                        float2 along = way / far;
                        at = along * (c.y * (wide + smear)) + float2(along.y, -along.x) * (c.x * wide);
                        alpha *= pow(saturate(wide / (wide + smear)), 0.4);
                    }
                }
                p += UNITY_MATRIX_V[0].xyz * at.x + UNITY_MATRIX_V[1].xyz * at.y;
                o.positionCS = TransformWorldToHClip(p);
                // White: brighter than the haze of all sides, hardly of its colour (2026-12-11, the user: too grey)
                float3 haze = HazeColor(float3(0.0, -1.0, 0.0));
                o.color = half4(lerp(dot(haze, float3(0.2126, 0.7152, 0.0722)).xxx, haze, 0.5) * (1.9 * _FlakeLight.y), saturate(alpha * lerp(0.75, 1.0, r2.z) * _FlakeLight.x));
                o.at = (c * 0.5 + 0.5 + float2(flake % 2u, (flake / 2u) % 2u)) * 0.5;   // one of the four sprites
                return o;
            }

            half4 frag(Flake i) : SV_Target
            {
                return half4(i.color.rgb, i.color.a * SAMPLE_TEXTURE2D(_FlakeTex, rain_trilinear_clamp_sampler, i.at).a);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Composite, what stands before the sky"
            ZTest Greater
            Blend One SrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex VertFar
            #pragma fragment frag

            float4 frag(Varyings i) : SV_Target { return Composite(i.uv, false, false); }
            ENDHLSL
        }

        Pass
        {
            Name "Composite with the sun shafts, what stands before the sky"
            ZTest Greater
            Blend One SrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex VertFar
            #pragma fragment frag

            float4 frag(Varyings i) : SV_Target { return Composite(i.uv, true, false); }
            ENDHLSL
        }
    }
    Fallback Off
}
