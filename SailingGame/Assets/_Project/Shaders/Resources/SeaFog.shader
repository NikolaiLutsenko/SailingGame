// The fog lying on the sea (Weather/FogEffect, drawn by Weather/FogPass after the rain and the sun shafts, before the
// post-processing). A layer from the water up to a wavy top; how thick and how high it is — a map of noise (FogEffect):
// zones 1–2 km wide with puffs in them, drifting with the wind. How well a thing is seen goes by the fog it stands in,
// toward the player's ship, not by the camera: raised over the fog the camera sees no more (2026-12-10, the user). MECHANICS.md M17.10.
//   0 March — a quarter of the resolution: through the layer to what stands there (or the sea);
//   1 Blur — the 4×4 pattern of the steps' offsets smoothed away, not across edges;
//   2 Composite — laid over the picture at full resolution; an edge no quarter-size pixel knows (a near rope on a far
//     sky) is marched anew, or the rigging would sink into the fog behind it.
Shader "Hidden/SailingGame/SeaFog"
{
    HLSLINCLUDE
    #pragma target 4.5
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
    #include "../WeatherFog.hlsl"

    TEXTURE2D(_FogMap);       // each spread evenly over 0..1 — r: a zone's thickness; g: its height; b: puffs' thickness; a: theirs of height
    float4 _FogMapAt;         // xy: the map's shift, m; z: 1 / its side, m; w: its texel, m
    float4 _FogLook;          // x: the thickest extinction, 1/m; y, z: the top, m: from … to; w: no fog right by the camera, m
    float4 _FogShape;         // of the map's r: thin fog from x, whole at y; thick from z, whole at w
    float _FogThin;           // thin fog's share of the thickest
    float4 _FogShip;          // xy: the player's ship, m; z: 1 — there is one; w: this much fog before a thing hides it, m
    float _FogEdges;          // 0 — the composite's edges not worked out (to measure them: FogBench)
    float4 _FogSize;          // xy: the march's pixels; zw: 1 / pixels
    TEXTURE2D(_FogTex);       // rgb: the fog's light; a: how much of what lies behind is seen
    TEXTURE2D(_FogEndTex);    // the ray's end, m
    SamplerState fog_trilinear_repeat_sampler;
    SamplerState fog_linear_clamp_sampler;

    static const float MaxDistance = 20000.0;

    struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

    Varyings Vert(uint id : SV_VertexID)
    {
        Varyings o;
        o.positionCS = GetFullScreenTriangleVertexPosition(id);
        o.uv = GetFullScreenTriangleTexCoord(id);
        return o;
    }

    float3 ViewDir(float2 uv)
    {
        return normalize(ComputeWorldSpacePosition(uv, 0.001, UNITY_MATRIX_I_VP) - _WorldSpaceCameraPos);
    }

    // Where the ray through a pixel ends: what stands there, or the sea (not in the depth texture: its mean level)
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
        if (dir.y < -1e-4) t = min(t, max(_WorldSpaceCameraPos.y, 0.0) / -dir.y);
        return t;
    }

    // The fog's thickness at a point, a share of the thickest (no nearer than clear to where it is seen from, t m off);
    // up — how high in the layer, 0..1. dt — the step: the map blurred to it
    float Thickness(float3 p, float dt, float t, out float up)
    {
        float lod = clamp(log2(max(dt * 0.5 / _FogMapAt.w, 1.0)), 0.0, 4.0);
        float4 m = SAMPLE_TEXTURE2D_LOD(_FogMap, fog_trilinear_repeat_sampler, (p.xz + _FogMapAt.xy) * _FogMapAt.z, lod);
        float dens = lerp(_FogThin * smoothstep(_FogShape.x, _FogShape.y, m.r), 1.0, smoothstep(_FogShape.z, _FogShape.w, m.r));
        float top = lerp(_FogLook.y, _FogLook.z, saturate(0.65 * m.g + 0.35 * m.a)) * lerp(0.55, 1.0, dens);
        float f = max(p.y, 0.0) / top;
        up = saturate(f);
        return dens * lerp(0.55, 1.35, m.b) * (1.0 - smoothstep(0.55, 1.0, f)) * smoothstep(0.0, max(_FogLook.w, 1.0), t);
    }

    // The air from the camera to tEnd: what is seen through it; lit — how light the fog is on the way, 1 on average
    float FromCamera(float3 dir, float tEnd, int steps, float offset, out float lit)
    {
        float3 cam = _WorldSpaceCameraPos;
        float high = _FogLook.z, ta = 0.0, tb = tEnd;
        lit = 1.0;
        // Only the stretch inside the layer
        if (cam.y > high) ta = dir.y < -1e-5 ? (cam.y - high) / -dir.y : 1e9;
        else if (dir.y > 1e-5) tb = min(tb, (high - cam.y) / dir.y);
        tb = min(tb, ta + 29.0 / _FogLook.x);   // ten times as far as one sees in the thickest: past it nothing shows
        float T = 1.0;
        [branch] if (tb > ta)
        {
            float sum = 0.0, prev = ta;
            [loop] for (int k = 0; k < steps; k++)
            {
                float e = (k + 1.0) / steps, up;
                e = ta + (tb - ta) * e * sqrt(e);   // closer steps where the ray comes in
                float dt = e - prev, t = prev + dt * offset;
                prev = e;
                float a = 1.0 - exp(-Thickness(cam + dir * t, dt, t, up) * _FogLook.x * dt);
                sum += T * a * lerp(0.85, 1.06, up);   // its top under the sky is lighter
                T *= 1.0 - a;
                if (T < 0.01) break;
            }
            lit = T < 0.999 ? sum / (1.0 - T) : 1.0;
        }
        return T;
    }

    // What is seen of a point from the player's ship, by a lookout at the masthead: he looks over the fog, so only its last
    // stretch before the point counts, at the point's own height — a hull is hidden, mastheads over the fog are not; a ship
    // in a gap is seen over the thick fog between (2026-12-10, the user). Where the camera hangs does not matter
    float FromShip(float3 at, float offset)
    {
        const int N = 5;
        float2 way = _FogShip.xy - at.xz;
        float dist = length(way), dt = min(dist, _FogShip.w) / N, od = 0.0, up;
        way /= max(dist, 0.01);
        [unroll] for (int k = 0; k < N; k++)
        {
            float back = (k + offset) * dt;
            float2 xz = at.xz + way * back;
            od += Thickness(float3(xz.x, at.y, xz.y), dt, dist - back, up) * dt;
        }
        // ... or the fog at the point itself, if there is less of it: a gap by a ship in the fog is seen as a gap, not
        // veiled by the fog she stands in (2026-12-10, the user)
        od = min(od, Thickness(at, dt, dist, up) * dt * N);
        return exp(-od * _FogLook.x);
    }

    // The fog over a pixel: rgb — its light, a — what is seen through it
    float4 Fog(float3 dir, float tEnd, int steps, float offset)
    {
        float lit;
        float T = FromCamera(dir, tEnd, steps, offset, lit);
        float3 at = _WorldSpaceCameraPos + dir * tEnd;
        [branch] if (_FogShip.z > 0.5 && tEnd < MaxDistance - 1.0)
        {
            // The player's own ship: the fog before her thinner, the more so the nearer the camera, and she never quite goes
            float own = 1.0 - smoothstep(70.0, 180.0, distance(at.xz, _FogShip.xy));
            float off = smoothstep(60.0, 400.0, tEnd);
            float weak = pow(max(T, 1e-4), lerp(0.4, 0.9, off));
            T = lerp(T, max(weak, lerp(0.5, 0.2, off)), own);
            [branch] if (at.y < _FogLook.z)
            {
                float seen = FromShip(float3(at.x, max(at.y, 0.0), at.z), offset);
                // The layer looked at from above is not one flat sheet: its puffs and hollows
                float4 m = SAMPLE_TEXTURE2D_LOD(_FogMap, fog_trilinear_repeat_sampler, (at.xz + _FogMapAt.xy) * _FogMapAt.z, 1.0);
                float puff = lerp(0.86, 1.06, saturate(0.5 * m.b + 0.5 * m.a));
                lit = lerp(lit, puff, (1.0 - seen) / max(2.0 - seen - T, 1e-3));
                T = min(T, seen);
            }
        }
        [branch] if (T > 0.999) return float4(0, 0, 0, 1);

        // The horizon's haze it melts into, a little greyed and evened out
        float3 c = WeatherFogColor(-normalize(float3(dir.x, 0.02, dir.z)));
        c = lerp(c, WeatherFogColor(float3(0.0, 1.0, 0.0)), 0.35);
        c = lerp(c, dot(c, float3(0.2126, 0.7152, 0.0722)).xxx, 0.3);
        return float4(c * (lit * (1.0 - T)), T);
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

            struct Out { float4 fog : SV_Target0; float end : SV_Target1; };

            Out frag(Varyings i)
            {
                Out o;
                float3 dir = ViewDir(i.uv);
                o.end = RayEnd(i.uv, dir);
                uint2 px = uint2(i.positionCS.xy) & 3u;
                o.fog = Fog(dir, o.end, 16, (Bayer[px.y * 4 + px.x] + 0.5) / 16.0);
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

            float4 frag(Varyings i) : SV_Target
            {
                int2 at = int2(i.positionCS.xy), last = int2(_FogSize.xy) - 1;
                float here = LOAD_TEXTURE2D(_FogEndTex, at).r;
                float4 sum = 0.0;
                float w = 0.0;
                // 4×4: every offset of the pattern once
                [unroll] for (int y = -1; y <= 2; y++)
                    [unroll] for (int x = -1; x <= 2; x++)
                    {
                        int2 a = clamp(at + int2(x, y), 0, last);
                        // Against the nearer of the two, or the sky by a mast would take in the mast's fog
                        float e = LOAD_TEXTURE2D(_FogEndTex, a).r;
                        float k = 1.0 / (0.05 + abs(e - here) / max(min(e, here), 1.0));
                        sum += LOAD_TEXTURE2D(_FogTex, a) * k;
                        w += k;
                    }
                return sum / w;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Composite"
            Blend One SrcAlpha
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag

            // An edge of something. The picture's pixel there is blended of the two sides (MSAA), the depth knows one of
            // them: a mast's outline under the sky's thin fog stayed dark, and a rope thinner than a pixel, caught by the
            // depth now and then, blinked (2026-12-10). The 3×3 pixels round tell how much of each side there is
            bool Edge(float2 uv, float end, float3 dir, out float nearEnd, out float farEnd, out float nearShare)
            {
                float along = max(dot(dir, -UNITY_MATRIX_V[2].xyz), 0.05), back = MaxDistance;
                if (dir.y < -1e-4) back = min(back, max(_WorldSpaceCameraPos.y, 0.0) / -dir.y);
                // Four gathers, each of the 2×2 pixels round a corner of this one: w (0, 0), z (1, 0), x (0, 1), y (1, 1)
                float2 h = 0.5 * _CameraDepthTexture_TexelSize.xy;
                float4 a = GATHER_RED_TEXTURE2D_X(_CameraDepthTexture, sampler_PointClamp, uv - h);
                float4 b = GATHER_RED_TEXTURE2D_X(_CameraDepthTexture, sampler_PointClamp, uv + float2(h.x, -h.y));
                float4 c = GATHER_RED_TEXTURE2D_X(_CameraDepthTexture, sampler_PointClamp, uv + float2(-h.x, h.y));
                float4 d = GATHER_RED_TEXTURE2D_X(_CameraDepthTexture, sampler_PointClamp, uv + h);
                float4 r1 = float4(a.w, a.z, a.x, b.z), r2 = float4(b.y, c.x, c.y, d.y);
            #if UNITY_REVERSED_Z
                float4 is1 = step(1e-7, r1), is2 = step(1e-7, r2);
            #else
                float4 is1 = step(r1, 1.0 - 1e-7), is2 = step(r2, 1.0 - 1e-7);
            #endif
                float4 e1 = lerp(back, min(back, 1.0 / (_ZBufferParams.z * r1 + _ZBufferParams.w) / along), is1);
                float4 e2 = lerp(back, min(back, 1.0 / (_ZBufferParams.z * r2 + _ZBufferParams.w) / along), is2);
                float4 lo = min(e1, e2), hi = max(e1, e2);
                nearEnd = min(end, min(min(lo.x, lo.y), min(lo.z, lo.w)));
                farEnd = max(end, max(max(hi.x, hi.y), max(hi.z, hi.w)));
                float split = nearEnd * 1.12;
                nearShare = (end < split ? 0.2 : 0.0) + 0.1 * (dot(1.0 - step(split, e1), 1.0) + dot(1.0 - step(split, e2), 1.0));
                return farEnd > nearEnd * 1.25 && nearEnd < MaxDistance * 0.5;
            }

            // The fog before one side of an edge: what is ready if it will do, else marched
            float4 SideFog(float2 uv, float3 dir, float end)
            {
                // The own ship's ropes right by the camera: 3% of fog at most
                float2 xz = _WorldSpaceCameraPos.xz + dir.xz * end;
                if (end < 40.0 && _FogShip.z > 0.5 && distance(xz, _FogShip.xy) < 40.0) return float4(0, 0, 0, 1);
                // A quarter-size pixel close by that stands as far
                int2 at = int2(floor(uv * _FogSize.xy - 0.5)), last = int2(_FogSize.xy) - 1, best = at;
                float off = 1e9;
                [unroll] for (int n = 0; n < 4; n++)
                {
                    int2 q = clamp(at + int2(n & 1, n >> 1), 0, last);
                    float e = LOAD_TEXTURE2D(_FogEndTex, q).r, d = abs(e - end) / max(min(e, end), 1.0);
                    if (d < off) { off = d; best = q; }
                }
                float4 c = 0.0;
                [branch] if (off < 0.1) c = LOAD_TEXTURE2D(_FogTex, best);
                else c = Fog(dir, end, 8, 0.5);
                return c;
            }

            float4 EdgeFog(float2 uv, float3 dir, float end, float nearEnd, float farEnd, float nearShare)
            {
                float4 a = SideFog(uv, dir, nearEnd), b = SideFog(uv, dir, farEnd);
                // The thicker fog of the two sides wins early: dark showing through it is seen, a little more fog is not
                if (a.a < b.a) return lerp(b, a, saturate(nearShare * 2.5));
                // ... but a thing nearer than the fog keeps most of itself, or the own ship's ropes would go
                float k = saturate((1.0 - nearShare) * 2.5);
                return lerp(a, b, end < nearEnd * 1.12 ? 0.4 * k : k);
            }

            float4 frag(Varyings i) : SV_Target
            {
                float4 ends = _FogEndTex.GatherRed(fog_linear_clamp_sampler, i.uv);
                float nearest = min(min(ends.x, ends.y), min(ends.z, ends.w)), farthest = max(max(ends.x, ends.y), max(ends.z, ends.w));
                float3 dir = ViewDir(i.uv);
                float end = RayEnd(i.uv, dir);
                float4 c;
                float nearEnd = end, farEnd = end, nearShare = 0.0;
                bool edge = false;
                [branch] if (_FogEdges > 0.5) edge = Edge(i.uv, end, dir, nearEnd, farEnd, nearShare);
                [branch] if (edge)
                {
                    c = EdgeFog(i.uv, dir, end, nearEnd, farEnd, nearShare);
                }
                // Nearer or farther than all four: marched anew
                else if (end < nearest * 0.85 || end > farthest * 1.2)
                {
                    c = Fog(dir, end, 8, 0.5);
                }
                else if (farthest - nearest < 0.03 * nearest)
                {
                    c = SAMPLE_TEXTURE2D_LOD(_FogTex, fog_linear_clamp_sampler, i.uv, 0);
                }
                else
                {
                    float2 f = i.uv * _FogSize.xy - 0.5;
                    int2 at = int2(floor(f)), last = int2(_FogSize.xy) - 1;
                    f -= floor(f);
                    float4 sum = 0.0;
                    float w = 0.0, off = 1e9;
                    [unroll] for (int n = 0; n < 4; n++)
                    {
                        int2 o = int2(n & 1, n >> 1);
                        int2 a = clamp(at + o, 0, last);
                        float2 b = lerp(1.0 - f, f, float2(o));
                        float e = LOAD_TEXTURE2D(_FogEndTex, a).r, d = abs(e - end) / max(min(e, end), 1.0);
                        float kw = (b.x * b.y + 0.001) / (0.02 + d);
                        off = min(off, d);
                        sum += LOAD_TEXTURE2D(_FogTex, a) * kw;
                        w += kw;
                    }
                    c = sum / w;
                    // Between them, like none of the four: a ship behind the own ship's ropes, the sky behind her
                    [branch] if (off > 0.25) c = Fog(dir, end, 8, 0.5);
                }
                if (c.a > 0.999) discard;
                return any(isnan(c)) ? float4(0, 0, 0, 1) : c;
            }
            ENDHLSL
        }
    }
    Fallback Off
}
