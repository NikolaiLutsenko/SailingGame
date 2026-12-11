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
            float4 _WeatherSunDir;      // xyz: toward the sun
            float4 _WeatherSunDisc;     // rgb: the disc's radiance; w: its angular radius as a sine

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

            half4 Frag(V i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float3 c = SAMPLE_TEXTURECUBE_LOD(_WeatherSkyCube, sampler_WeatherSkyCube, d, 0).rgb;
                float4 night = _NightSky;
                float pixel = max(length(ddx(d)), length(ddy(d)));
                [branch] if (night.y > 0.0)
                {
                    c += Stars(d, pixel) * (night.y * smoothstep(0.02, 0.3, d.y));
                    [branch] if (night.x > 0.0 && d.y > 0.0) c += AuroraLight(d, 0);
                    // The dark blue has few steps on the screen: a grain of about one of them hides them, no more
                    float3 grain = Hash3(float3(i.pos.xy, 7.0));
                    c = max(c + (grain.x + grain.y - 1.0) * 0.0006, 0.0);
                }
                // The disc: soft edge, darker limb
                float3 sun = _WeatherSunDir.xyz;
                float r = max(_WeatherSunDisc.w, 1e-5);
                float s = length(cross(d, sun)) / r;   // 0 at the centre, 1 at the edge
                if (dot(d, sun) > 0.0 && s < 1.0)
                {
                    float limb = 1.0 - 0.6 * (1.0 - sqrt(saturate(1.0 - s * s)));
                    [branch] if (night.w > 0.0)   // the moon's seas
                    {
                        float2 m = float2(dot(d, normalize(float3(sun.z, 0.0, -sun.x))), d.y - sun.y) / r;
                        limb = 1.0 - 0.45 * smoothstep(0.6, 0.1, length(m - float2(-0.25, 0.3)) * 1.3) - 0.35 * smoothstep(0.45, 0.1, length(m - float2(0.3, 0.05)))
                             - 0.3 * smoothstep(0.4, 0.1, length(m - float2(-0.1, -0.35)));
                    }
                    [branch] if (night.w > 1.5)   // a young moon, lit from the north below the horizon
                    {
                        float2 m = float2(dot(d, normalize(float3(sun.z, 0.0, -sun.x))), d.y - sun.y) / r;
                        float2 toLight = normalize(float2(-0.8, -0.6));
                        float u = dot(m, toLight), v = dot(m, float2(-toLight.y, toLight.x));
                        float lit = u - 0.3 * sqrt(saturate(1.0 - v * v));
                        float soft = max(fwidth(u), 0.03);
                        limb *= 0.03 + 0.97 * smoothstep(-soft, soft, lit);
                    }
                    c += _WeatherSunDisc.rgb * limb * (1.0 - smoothstep(0.92, 1.0, s));   // a crisp edge
                }
                return half4(c, 1.0);
            }
            ENDHLSL
        }
    }
}
