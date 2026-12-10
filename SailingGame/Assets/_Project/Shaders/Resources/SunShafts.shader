// Sun shafts through the gaps in the clouds (Weather/SunShafts, drawn by Weather/SunShaftsPass after the sea and the smoke,
// before the post-processing). MECHANICS.md M17.8.
//   0 Mean — how much of the clouds' shadow map is gap around each place (~±5 km), 32×32;
//   1 March — half resolution: from the camera to what stands there (or the sea, or the clouds' base); each step's point
//     is carried along the sun down to the sea and reads the clouds' shadow there: lit air glows. A gap counts by how
//     much shade stands round it (1 − mean): a hole in the clouds shines, an open sky makes no milky haze;
//   2 Blur — the 4×4 pattern of the steps' offsets smoothed away, not across edges;
//   3 Composite — added to the picture at full resolution, not across edges, softly capped.
// A shaft lands on the very patch of sunlit sea it belongs to: both read the same map.
Shader "Hidden/SailingGame/SunShafts"
{
    HLSLINCLUDE
    #pragma target 4.5
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
    #include "../WeatherFog.hlsl"

    float4 _CloudLayer;       // x: the clouds' base, m (Weather/WeatherClouds)
    float4 _ShaftParams;      // x: strength (with the sun's height); y: side glow; z: edge sharpness; w: cap
    float _ShaftInside;       // how much of the lit air the camera itself stands in glows
    float _ShaftDepth;        // the most lit haze that counts along a view, m
    TEXTURE2D(_RainMap);      // the rain (Weather/RainEffect): g — heavy, b — how far down it reaches
    float4 _CloudMapRect;     // its square
    float4 _RainOverShafts;   // xy: downwind × the rain's slant; z: its bend; w: heavy rain is drawn
    float4 _ShaftSize;        // xy: half-resolution pixels; zw: 1 / pixels
    TEXTURE2D(_ShaftMeanTex);
    TEXTURE2D(_ShaftTex);     // r: glow; g: distance to the ray's end, m
    SamplerState shaft_linear_clamp_sampler;

    static const float MaxDistance = 20000.0;  // the clouds' shadow map reaches ±20 km
    static const float HazeHeight = 1500.0;    // the haze that glows thins out with the height, m
    static const float HazeFade = 30000.0;     // ... and the glow is lost in it with the distance, m
    static const float GlowPath = 8000.0;      // this much lit haze glows at full strength, m
    #define STEPS 20

    struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

    Varyings Vert(uint id : SV_VertexID)
    {
        Varyings o;
        o.positionCS = GetFullScreenTriangleVertexPosition(id);
        o.uv = GetFullScreenTriangleTexCoord(id);
        return o;
    }

    // How much of a gap a place of the shadow map is, 0..1 (the same thresholds as the gaps' colour, CloudGapTint)
    float SoftGapAt(float2 uv)
    {
        float shade = SAMPLE_TEXTURE2D_LOD(_CloudShadowMap, sampler_CloudShadowMap, uv, 0).r;
        return smoothstep(_WeatherSunGapFrom.x, max(_WeatherSunGapFrom.y, _WeatherSunGapFrom.x + 0.01), shade);
    }

    // How heavy the rain is at a point of the air, 0..1; weak rain counts for none (its place: Rain.shader's FellFrom)
    float HeavyRainAt(float3 p)
    {
        float base = max(_CloudLayer.x, 100.0), down = max(base - max(p.y, 0.0), 0.0);
        float2 from = p.xz + _RainOverShafts.xy * (down * pow(max(down / base, 1e-4), _RainOverShafts.z));
        float2 uv = (from - _CloudMapRect.xy) * _CloudMapRect.z;
        if (any(abs(uv - 0.5) > 0.495)) return 0.0;
        float4 m = SAMPLE_TEXTURE2D_LOD(_RainMap, shaft_linear_clamp_sampler, uv, 1.0);
        float floorAt = 1.0 - m.b - 0.35 * m.b * m.b;
        float fall = smoothstep(floorAt - 0.35, floorAt + 0.35, 1.0 - down / base);   // virga ends above the sea
        return smoothstep(0.02, 0.3, m.g) * fall;
    }

    float Sharpen(float gap) { return saturate((gap - 0.5) * _ShaftParams.z + 0.5); }

    // The shadow map's place that shades a point of the air: carried along the sun down to the sea
    float2 ShadowUV(float3 p)
    {
        float2 slope = _WeatherSunDir.xz / max(_WeatherSunDir.y, 0.05);
        return (p.xz - slope * max(p.y, 0.0) - _CloudShadowRect.xy) * _CloudShadowRect.z;
    }

    float3 ViewDir(float2 uv)
    {
        return normalize(ComputeWorldSpacePosition(uv, 0.001, UNITY_MATRIX_I_VP) - _WorldSpaceCameraPos);
    }

    // Where the ray through a pixel ends: what stands there, the sea, the clouds' base, the shadow map's reach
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
        if (dir.y > 1e-4) t = min(t, max(_CloudLayer.x - _WorldSpaceCameraPos.y, 0.0) / dir.y);
        return t;
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off

        Pass
        {
            Name "Mean"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag

            float4 frag(Varyings i) : SV_Target
            {
                // ±5 km
                float sum = 0.0;
                [loop] for (int y = 0; y < 12; y++)
                    [loop] for (int x = 0; x < 12; x++)
                        sum += Sharpen(SoftGapAt(saturate(i.uv + (float2(x, y) - 5.5) / 5.5 * 5000.0 * _CloudShadowRect.z)));
                return sum / 144.0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "March"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag

            static const float Bayer[16] = { 0, 8, 2, 10,  12, 4, 14, 6,  3, 11, 1, 9,  15, 7, 13, 5 };

            float4 frag(Varyings i) : SV_Target
            {
                float3 dir = ViewDir(i.uv);
                float tEnd = RayEnd(i.uv, dir);
                if (tEnd < 200.0) return float4(0.0, tEnd, 0.0, 0.0);

                float3 sun = _WeatherSunDir.xyz;
                uint2 px = uint2(i.positionCS.xy) & 3u;
                float offset = (Bayer[px.y * 4 + px.x] + 0.5) / 16.0;
                // The shaft the camera stands in does not glow (2026-12-10, the user: inside one the lit air all round
                // veiled half the view): light counts only beyond some shade on the way to it. In the shade there is
                // some at once — a shaft right beside the camera is at full strength
                float seen0 = 1.0 - smoothstep(0.3, 0.9, SoftGapAt(ShadowUV(_WorldSpaceCameraPos)));
                float sum = 0.0, prev = 0.0, shadePath = 0.0, clear = 1.0;
                [loop] for (int k = 0; k < STEPS; k++)
                {
                    // Closer steps near the camera
                    float edge = (k + 1.0) / STEPS;
                    edge = tEnd * edge * sqrt(edge);
                    float dt = edge - prev;
                    float t = prev + dt * offset;
                    prev = edge;
                    float3 p = _WorldSpaceCameraPos + dir * t;
                    // No shafts in heavy rain or behind it (2026-12-10, the user: they shone right through a shower)
                    [branch] if (_RainOverShafts.w > 0.5)
                    {
                        clear *= exp(-HeavyRainAt(p) * dt / 300.0);
                        if (clear < 0.01) break;
                    }
                    float2 uv = ShadowUV(p);
                    float2 out2 = abs(uv - 0.5) * 2.0;   // off the map there is nothing to know: no glow
                    float inside = saturate((0.98 - max(out2.x, out2.y)) * 8.0);
                    if (inside <= 0.0) continue;
                    float mean = SAMPLE_TEXTURE2D_LOD(_ShaftMeanTex, shaft_linear_clamp_sampler, uv, 0).r;
                    float gap = SoftGapAt(uv);
                    shadePath += (1.0 - gap) * dt;
                    float seen = max(seen0, 1.0 - exp(-shadePath / 400.0));   // gradually, over some hundreds of metres
                    sum += Sharpen(gap) * lerp(_ShaftInside, 1.0, seen) * (1.0 - mean) * inside * exp(-max(p.y, 0.0) / HazeHeight - t / HazeFade) * clear * dt;
                }

                // A wide lit stretch seen through kilometres of it whited out the sky: past some depth more lit haze adds
                // no more; a thin shaft, however far, hardly changes (2026-12-10, the user)
                float depth = max(_ShaftDepth, 1.0);
                sum = depth * (1.0 - exp(-sum / depth));

                // Brightest toward the sun (the haze scatters forward), some to the side, next to none away from it
                float c = dot(dir, sun);
                const float g = 0.5;
                float phase = pow(abs((1.0 - g) * (1.0 - g) / (1.0 + g * g - 2.0 * g * c)), 1.5);
                phase += _ShaftParams.y * (0.5 + 0.5 * c);
                return float4(sum / GlowPath * phase, tEnd, 0.0, 0.0);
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
                int2 at = int2(i.positionCS.xy), last = int2(_ShaftSize.xy) - 1;
                float here = LOAD_TEXTURE2D(_ShaftTex, at).g;
                float sum = 0.0, w = 0.0;
                // 4×4: every offset of the pattern once
                [unroll] for (int y = -1; y <= 2; y++)
                    [unroll] for (int x = -1; x <= 2; x++)
                    {
                        float2 s = LOAD_TEXTURE2D(_ShaftTex, clamp(at + int2(x, y), 0, last)).rg;
                        float k = 1.0 / (0.05 + abs(s.g - here) / max(here, 1.0));
                        sum += s.r * k;
                        w += k;
                    }
                return float4(sum / w, here, 0.0, 0.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Composite"
            Blend One One
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag

            half4 frag(Varyings i) : SV_Target
            {
                float end = RayEnd(i.uv, ViewDir(i.uv));
                float2 f = i.uv * _ShaftSize.xy - 0.5;
                int2 at = int2(floor(f)), last = int2(_ShaftSize.xy) - 1;
                f -= floor(f);
                float sum = 0.0, w = 0.0;
                [unroll] for (int k = 0; k < 4; k++)
                {
                    int2 o = int2(k & 1, k >> 1);
                    float2 s = LOAD_TEXTURE2D(_ShaftTex, clamp(at + o, 0, last)).rg;
                    float2 b = lerp(1.0 - f, f, float2(o));
                    float kw = (b.x * b.y + 0.001) / (0.02 + abs(s.g - end) / max(end, 1.0));
                    sum += s.r * kw;
                    w += kw;
                }
                float glow = sum / w;

                // The light of the gaps: the sun's own colour, or an overcast's warm one
                float3 sun = _MainLightColor.rgb * lerp(float3(1, 1, 1), _WeatherSunGap.rgb, _WeatherSunGap.w);
                float3 c = sun * (glow * _ShaftParams.x);
                // Softly capped by its brightest channel, the hue kept: never a white-out
                float m = max(c.r, max(c.g, c.b)), cap = max(_ShaftParams.w, 1e-3);
                c *= m > 1e-5 ? cap * (1.0 - exp(-m / cap)) / m : 0.0;
                return half4(any(isnan(c)) ? float3(0, 0, 0) : c, 0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
