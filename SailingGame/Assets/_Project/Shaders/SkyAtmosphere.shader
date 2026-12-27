// The skybox: the sky baked by Weather/WeatherSky into a cubemap (Hidden/SailingGame/SkyBake) plus the sun's disc,
// drawn here only — the cubemap also lights the scene (ambient, reflections) and a disc in it would be a second sun.
// Everything comes from globals, so the material asset never changes at runtime.
Shader "SailingGame/Sky"
{
    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off ZWrite Off
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            #include "NightSky.hlsl"

            TEXTURECUBE(_WeatherSkyCube);
            SAMPLER(sampler_WeatherSkyCube);
            float4 _WeatherDiscDir;     // xyz: toward the disc: the sun's, under the horizon too, or the moon's
            float4 _WeatherSunDisc;     // rgb: the disc's radiance; w: its angular radius as a sine
            float4x4 _StarTurn;         // from the world to the stars' own sky: it turns round the pole with the hours
            float4 _MoonLight;          // xyz: toward the sun as the moon has it: right, up, to us — the phase; w: the light of its dark side

            struct A { float4 vertex : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 pos : SV_POSITION; float3 dir : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };

            V Vert(A v)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = TransformObjectToHClip(v.vertex.xyz);
                o.dir = v.vertex.xyz;
                return o;
            }

            float3 Hash3(float3 p)
            {
                p = frac(p * float3(0.1031, 0.1030, 0.0973));
                p += dot(p, p.yxz + 33.33);
                return frac((p.xxy + p.yxx) * p.zyx);
            }

            // One star or none in each cell of a cube round the camera; at least a pixel wide, so they do not flicker
            float3 Stars(float3 d, float pixel)
            {
                float3 a = abs(d);
                float top = max(a.x, max(a.y, a.z));
                float3 f = a.x == top ? float3(d.yz / d.x, d.x > 0.0 ? 1.0 : 2.0) : a.y == top ? float3(d.xz / d.y, d.y > 0.0 ? 3.0 : 4.0)
                                                                                 : float3(d.xy / d.z, d.z > 0.0 ? 5.0 : 6.0);
                const float N = 55.0;   // cells to half a face
                float2 cell = floor(f.xy * N);
                float3 h = Hash3(float3(cell + 64.0, f.z * 17.0)), h2 = Hash3(float3(cell.yx + 131.0, f.z * 29.0));
                float2 off = (f.xy * N - cell - (0.2 + 0.6 * h.xy)) / (N * dot(f.xy, f.xy) * 0.3 + N);   // ≈ radians
                float r = length(off) / max(pixel, 0.0004);   // in pixels
                float bright = 0.06 + 1.8 * pow(h.z, 16.0) + 0.3 * h.z * h.z * h.z;
                float twinkle = 0.85 + 0.15 * sin(_Time.y * (1.5 + 3.0 * h2.x) + h2.y * 6.28);
                float3 hue = lerp(float3(1.0, 0.88, 0.75), float3(0.78, 0.88, 1.0), h2.z);
                return step(0.45, h2.x) * bright * twinkle * exp(-r * r * 2.8) * hue;
            }

            float Noise(float2 p)
            {
                float2 i = floor(p), f = p - i;
                f = f * f * (3.0 - 2.0 * f);
                #define H(o) frac(sin(dot(i + o, float2(127.1, 311.7))) * 43758.5453)
                return lerp(lerp(H(float2(0, 0)), H(float2(1, 0)), f.x), lerp(H(float2(0, 1)), H(float2(1, 1)), f.x), f.y);
                #undef H
            }
            float Rough(float2 p) { return Noise(p) * 0.55 + Noise(p * 2.3 + 7.0) * 0.3 + Noise(p * 5.1 + 13.0) * 0.15; }

            // The moon's near side: its seas and the bright craters where they are, lit by the sun from its side (M17.14)
            float MoonFace(float2 m)
            {
                const float4 Seas[10] =   // the middle, half its size
                {
                    float4(-0.25, 0.52, 0.33, 0.31), float4(0.27, 0.46, 0.20, 0.18), float4(0.45, 0.14, 0.26, 0.20), float4(0.82, 0.29, 0.09, 0.13), float4(0.74, -0.08, 0.13, 0.20),
                    float4(0.54, -0.27, 0.11, 0.10), float4(-0.68, 0.16, 0.24, 0.46), float4(-0.58, -0.41, 0.12, 0.12), float4(-0.24, -0.31, 0.25, 0.18), float4(-0.02, 0.80, 0.42, 0.06),
                };
                const float4 Craters[4] =   // the middle, its size, its rays'
                {
                    float4(-0.14, -0.68, 0.10, 0.35), float4(-0.33, 0.17, 0.07, 0.22), float4(-0.60, 0.14, 0.04, 0.12), float4(-0.66, 0.40, 0.04, 0.10),
                };
                float2 shore = m + 0.26 * (float2(Rough(m * 4.0 + 20.0), Rough(m * 4.0 + 50.0)) - 0.5);
                float land = 1.0;
                [unroll] for (int i = 0; i < 10; i++) land *= 1.0 - smoothstep(1.3, 0.6, length((shore - Seas[i].xy) / Seas[i].zw));
                float face = 0.96 + 0.14 * (Rough(m * 9.0 + 80.0) - 0.5) - (1.0 - land) * (0.40 + 0.16 * (Rough(m * 7.0 + 5.0) - 0.5));
                [unroll] for (int k = 0; k < 4; k++)
                {
                    float2 q = m - Craters[k].xy;
                    float at = dot(q, q);
                    face += 0.22 * exp(-at / (Craters[k].z * Craters[k].z)) + 0.10 * exp(-at / (Craters[k].w * Craters[k].w));
                }
                // Dust, not a smooth ball: a full moon is as bright at its edge as in the middle, it darkens only to the night's line
                float toUs = sqrt(saturate(1.0 - dot(m, m))), toSun = saturate(dot(float3(m, toUs), _MoonLight.xyz));
                return face * (min(2.0 * toSun / (toSun + toUs + 0.05), 1.1) + _MoonLight.w);
            }

            half4 Frag(V i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float3 c = SAMPLE_TEXTURECUBE_LOD(_WeatherSkyCube, sampler_WeatherSkyCube, d, 0).rgb;
                float4 night = _NightSky;
                float pixel = max(length(ddx(d)), length(ddy(d)));
                // The disc: the sun's, by night the moon's; m — a place on it, right and up, 1 at its edge
                float3 sun = _WeatherDiscDir.xyz;
                float r = max(_WeatherSunDisc.w, 1e-5);
                float s = dot(d, sun) > 0.0 ? length(cross(d, sun)) / r : 2.0;   // 0 at the centre, 1 at the edge
                float2 m = float2(dot(d, normalize(float3(sun.z, 0.0, -sun.x))), (d.y - sun.y) / max(length(sun.xz), 1e-3)) / r;
                float edge = 1.0 - smoothstep(night.w > 0.0 ? 1.0 - clamp(2.0 * pixel / r, 0.01, 0.2) : 0.92, 1.0, s);
                [branch] if (night.y > 0.0)
                {
                    c += Stars(mul((float3x3)_StarTurn, d), pixel) * (night.y * smoothstep(0.02, 0.3, d.y)
                                            * (night.w > 0.0 ? 1.0 - edge : 1.0));   // none through the moon, its dark side too
                    [branch] if (night.x > 0.0 && d.y > 0.0) c += AuroraLight(d, 0);
                    // The dark blue has few steps on the screen: a grain of about one of them hides them, no more
                    float3 grain = Hash3(float3(i.pos.xy, 7.0));
                    c = max(c + (grain.x + grain.y - 1.0) * 0.0006, 0.0);
                }
                [branch] if (s < 1.0)   // darker to the limb, the sun's
                {
                    float limb = 1.0 - 0.6 * (1.0 - sqrt(saturate(1.0 - s * s)));
                    [branch] if (night.w > 0.0) limb = MoonFace(m);
                    c += _WeatherSunDisc.rgb * limb * edge;
                }
                return half4(c, 1.0);
            }
            ENDHLSL
        }
    }
}
