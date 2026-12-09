// The clouds (Weather/WeatherClouds): a dome round the camera, inside the far plane; each pixel above the horizon
// marches through the cloud layer (CloudsCommon.hlsl) on a curved Earth. Big steps through clear air, small ones
// inside a cloud. Light: the sun through the cloud toward it (a few steps on the map, several scattering orders),
// the sky's ambient dimmed by the cloud above (dark bases), the far clouds fading into the sky behind them.
Shader "Hidden/SailingGame/Clouds"
{
    SubShader
    {
        // After the sky, before the sea (Transparent-10): the sea at the horizon covers the clouds behind it
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-100" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Clouds"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 4.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../CloudsCommon.hlsl"

            TEXTURECUBE(_WeatherSkyCube);
            SAMPLER(sampler_WeatherSkyCube);
            float _WeatherSkyLook;

            float4 _CloudRay;    // x: farthest cloud, m; y: haze distance, m; z: brightness; w: big step, share of the distance
            float4 _CloudLight;  // x: forward scattering g; y: back g; z: share of back; w: ambient

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                return o;
            }

            static const float EarthR = 6360000.0;

            // The far crossing of a shell at height h from a camera at hc inside it (b = (R + hc) * dir.y): stable form
            float ShellExit(float b, float hc, float h)
            {
                float c = (hc - h) * (2.0 * EarthR + hc + h);   // |o|² − r², without the huge squares
                return -c / (b + sqrt(max(b * b - c, 0.0)));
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

            // Optical depth toward the sun from a point. The first step is the full density (the balls shade their own
            // crevices: the cauliflower reads by its light), the second the towers only, the far two the map alone
            float SunDepth(float3 p, float h, float3 L, float distance)
            {
                float c;
                float3 q0 = p + L * 40.0;
                float od = CloudDensity(q0, h + L.y * 40.0, CloudMapAt(q0.xz), distance, c) * 80.0;
                float3 q1 = p + L * 160.0;
                od += CloudDensity(q1, h + L.y * 160.0, CloudMapAt(q1.xz), distance * 4.0, c) * 160.0;   // towers only
                od += CloudShape(CloudMapAt(p.xz + L.xz * 420.0).x, h + L.y * 420.0) * 300.0;
                od += CloudShape(CloudMapAt(p.xz + L.xz * 900.0).x, h + L.y * 900.0) * 600.0;
                return od * _CloudLayer.z;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float3 cam = _WorldSpaceCameraPos;
                float3 V = normalize(i.positionWS - cam);
                if (V.y < -0.01) discard;                 // below the horizon the layer is never reached

                float hc = cam.y;
                float b = (EarthR + hc) * V.y;
                float tIn = ShellExit(b, hc, _CloudLayer.x);
                float tOut = ShellExit(b, hc, _CloudLayer.x + _CloudLayer.y);
                float tMax = _CloudRay.x;
                if (tIn > tMax) discard;
                tOut = min(tOut, tMax);

                // A fixed jitter per pixel (no frame history yet): grain instead of bands. A plain hash: the
                // interleaved gradient noise before it lay in vertical stripes (2026-12-09)
                uint2 px = uint2(i.positionCS.xy);
                uint hsh = px.x * 1973u + px.y * 9277u + 89173u;
                hsh = (hsh ^ (hsh >> 13)) * 1274126177u;
                hsh ^= hsh >> 16;
                float jitter = (hsh & 0xFFFFu) / 65536.0;

                Light sun = GetMainLight();
                float3 L = sun.direction;
                float3 sunCol = sun.color;
                float cosT = dot(V, L);
                float3 ambTop = SampleSH(float3(0, 1, 0)) * _CloudLight.w;
                float3 ambLow = ambTop * 0.6;   // the base: lit by the sea and the sky round it, not a dark plate

                float reach = CloudReach();
                float T = 1.0, tFirst = -1.0;
                float3 col = 0.0;
                // Steps grow with the distance (a far pixel covers more): fine near, coarse at the horizon
                float big = clamp(tIn * _CloudRay.w, 40.0, 800.0), small = max(big * 0.25, 20.0);
                float t = tIn + big * jitter;
                int fine = 0;
                [loop] for (int s = 0; s < 160; s++)
                {
                    if (t > tOut || T < 0.02) break;
                    big = clamp(t * _CloudRay.w, 40.0, 800.0);
                    small = max(big * 0.25, 20.0);
                    float3 p = cam + V * t;
                    float h = hc + V.y * t + t * t / (2.0 * EarthR);
                    float2 m = CloudMapAt(p.xz);
                    float cov = m.x;
                    float shape = CloudShape(cov + reach, h);   // cheap: could the 3D levels reach here?
                    if (shape <= 0.0)
                    {
                        t += fine > 0 ? small : big;
                        fine = max(fine - 1, 0);
                        continue;
                    }
                    if (fine == 0)
                    {
                        // Hit with a big step: back up and cross the cloud in small ones
                        t = max(tIn, t - big) + small * jitter;
                        fine = 8;
                        continue;
                    }
                    fine = 8;
                    float crevice;
                    float dens = CloudDensity(p, h, m, t, crevice);
                    if (dens > 0.001)
                    {
                        if (tFirst < 0.0) tFirst = t;
                        float sigma = dens * _CloudLayer.z;
                        float od = SunDepth(p, h, L, t);
                        // Several scattering orders: each fainter, reaching deeper, less forward
                        float lit = 0.0, a = 1.0, kd = 1.0, kg = 1.0;
                        [unroll] for (int o = 0; o < 3; o++)
                        {
                            lit += a * exp(-od * kd) * Phase(cosT, kg);
                            a *= 0.5; kd *= 0.35; kg *= 0.5;
                        }
                        float hf = saturate((h - _CloudLayer.x) / _CloudLayer.y);
                        float3 amb = lerp(ambLow, ambTop, hf) * exp(-CloudAbove(cov, h) * _CloudLayer.z * 0.06);
                        amb *= 1.0 - 0.45 * crevice;   // the sky reaches into crevices less
                        float3 S = (sunCol * lit + amb) * sigma;
                        float Ts = exp(-sigma * small);
                        col += T * (S - S * Ts) / max(sigma, 1e-6);
                        T *= Ts;
                    }
                    t += small;
                }
                if (tFirst < 0.0) discard;

                col *= _WeatherSkyLook * _CloudRay.z;
                // Far clouds sink into the sky behind them, and fade out before the end of the march
                float3 sky = SAMPLE_TEXTURECUBE_LOD(_WeatherSkyCube, sampler_WeatherSkyCube, V, 2).rgb;
                float haze = exp(-tFirst / _CloudRay.y);
                float alpha = 1.0 - T;
                col = lerp(sky * alpha, col, haze);
                float edge = saturate((tMax - tFirst) / (0.25 * tMax));
                return half4(col * edge, alpha * edge);
            }
            ENDHLSL
        }
    }
}
