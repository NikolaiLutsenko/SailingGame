// The northern lights, drawn into a map of the northern sky (Shaders/NightSky.hlsl → AuroraUV) that the skybox shows and
// the sea mirrors: the cost does not depend on the screen. MECHANICS.md M17.14.
// After Lawlor & Genetti, "Interactive Volume Rendering Aurora on the GPU" (2011): the curtains' footprint seen from above
// times how the light falls off with height. Here the footprint is polar (bearing × distance), so a pixel of the map
// only walks up one column of it.
Shader "Hidden/SailingGame/Aurora"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
        #include "../AuroraMap.hlsl"

        float4 _AuroraParams;   // x: time, s; y: brightness; z: how much of the curtains is lit, 0…1

        // The footprint's distances, km (its rows are even in the logarithm)
        static const float R0 = 140.0, R1 = 1200.0, LOG_R = 2.14844;   // ln(R1 / R0)
        static const float ROWS = 192.0;

        struct V { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

        V Vert(uint id : SV_VertexID)
        {
            float2 uv = float2((id << 1) & 2, id & 2);
            V o;
            o.pos = float4(uv * 2.0 - 1.0, 0.0, 1.0);
        #if UNITY_UV_STARTS_AT_TOP
            o.uv = float2(uv.x, 1.0 - uv.y);
        #else
            o.uv = uv;
        #endif
            return o;
        }
        ENDHLSL

        Pass   // 0: the footprint. r: light per row, g: × its height of falling off, km, b: of the bright surges
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            float Hash(float n)
            {
                n = frac(n * 0.1031);
                n *= n + 33.33;
                return frac(n * (n + n));
            }

            float Noise(float x)
            {
                float i = floor(x), f = x - i;
                return lerp(Hash(i), Hash(i + 1.0), f * f * f * (f * (f * 6.0 - 15.0) + 10.0));
            }

            // How far north each curtain stands, km; its brightness; its half thickness, km
            static const float3 Curtain[5] = { float3(215, 1.0, 3.6), float3(285, 0.75, 4.2), float3(375, 0.6, 5.2), float3(560, 0.6, 7.0), float3(850, 0.55, 10.0) };

            float4 Frag(V i) : SV_Target
            {
                float az = (i.uv.x * 2.0 - 1.0) * AURORA_AZ, r = R0 * exp(LOG_R * i.uv.y), t = _AuroraParams.x, lit = _AuroraParams.z;
                float x = sin(az) * r, z = cos(az) * r;   // km east, north
                float3 sum = 0.0;
                [unroll] for (int b = 0; b < 5; b++)
                {
                    float ph = b * 2.7;
                    // The plane bent twice over: the straight line becomes folds, some lying over themselves
                    float qx = x + 26.0 * sin(z * 0.030 + t * 0.045 + ph) + 10.0 * sin(z * 0.075 - t * 0.06 + x * 0.02 + ph * 2.0);
                    float qz = z + 24.0 * sin(x * 0.0145 - t * 0.04 + ph) + 17.0 * sin(qx * 0.037 + t * 0.055 + ph * 3.0) + 9.0 * sin(qx * 0.083 - t * 0.09 + ph);
                    float f = qz - Curtain[b].x + qx * qx / (Curtain[b].x * 10.0);   // and the arc bends to the horizon east and west
                    f /= Curtain[b].z * (f < 0.0 ? 0.8 : 1.6);
                    float dens = exp(-f * f);
                    // Rays: long and short together; never a fine grain
                    // (the finest are lost on the far curtains: the map's pixels are wider there)
                    float2 near = saturate((float2(1000.0, 500.0) - Curtain[b].x) / float2(400.0, 200.0));
                    float rays = 0.36 * Noise(qx * 0.030 - t * 0.07 + ph * 9.0) + 0.30 * Noise(qx * 0.085 + t * 0.12 + ph * 17.0)
                               + 0.20 * lerp(0.5, Noise(qx * 0.23 - t * 0.20 + ph * 31.0), near.x) + 0.14 * lerp(0.5, Noise(qx * 0.55 + t * 0.30 + ph * 31.0), near.y);
                    rays = smoothstep(0.2, 0.8, rays);
                    float patches = smoothstep(0.62 - 0.45 * lit, 0.95 - 0.25 * lit,
                                               0.8 * Noise(qx * 0.0065 + t * 0.015 + ph * 5.0) + 0.2 * Noise(qx * 0.02 - t * 0.03 + ph));
                    // Bright surges run along the curtain
                    float u = qx * 0.0038 - t * 0.03 + ph * 3.0, s = (frac(u) - 0.5) / 0.1;
                    float surge = exp(-s * s) * step(0.3, Hash(floor(u) + 57.0));
                    float power = Curtain[b].y * patches * dens * (0.18 + 1.25 * pow(abs(rays), 1.4)) * (1.0 + 2.2 * surge) / Curtain[b].z;
                    sum += power * float3(1.0, 9.0 + 30.0 * rays * rays + 12.0 * surge, surge * rays);
                }
                return float4(sum * (r * LOG_R / ROWS), 1.0);
            }
            ENDHLSL
        }

        Pass   // 1: the sky
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            TEXTURE2D(_AuroraFoot);
            SAMPLER(sampler_AuroraFoot);

            float4 Frag(V i) : SV_Target
            {
                float el = i.uv.y * AURORA_EL, tanE = tan(el);
                // The Earth curves away under the far curtains: they come down to the horizon
                // The rows whose column of sky the ray crosses between 80 and 330 km up
                float2 reach = 6371.0 * (sqrt(tanE * tanE + float2(80.0, 330.0) * (2.0 / 6371.0)) - tanE);
                float from = max(log(reach.x / R0) / LOG_R, 0.0), to = min(log(reach.y / R0) / LOG_R, 1.0);
                [branch] if (from >= to) return 0.0;
                float3 c = 0.0;
                int first = (int)floor(from * ROWS), last = (int)ceil(to * ROWS);
                [loop] for (int row = first; row < last; row++)
                {
                    float v = (row + 0.5) / ROWS;
                    float3 foot = SAMPLE_TEXTURE2D_LOD(_AuroraFoot, sampler_AuroraFoot, float2(i.uv.x, v), 0).rgb;
                    if (foot.r < 1e-5) continue;
                    float fall = max(foot.g / foot.r, 8.0);
                    float r = R0 * exp(LOG_R * v), a = r * tanE + r * r / 12742.0 - 100.0, up = max(a, 0.0);   // km over the lower edge
                    float edge = 1.0 / (1.0 + exp(-a / 2.2));   // a sharp lower edge
                    float high = smoothstep(28.0, 85.0, a);
                    float green = foot.r * edge * (0.62 * exp(-up / fall) + 0.75 * exp(-up / 6.5)) * (1.0 - high);
                    float violet = foot.r * edge * exp(-up / (fall * 1.25)) * high;
                    float rim = (a + 0.5) / 3.0;
                    float halo = foot.r * exp(a < 0.0 ? a / 14.0 : -a / 30.0);
                    c += green * float3(0.09, 1.0, 0.36) + violet * float3(0.275, 0.065, 0.40)
                       + foot.b * exp(-rim * rim) * float3(0.68, 0.16, 0.44) + halo * float3(0.0054, 0.063, 0.036);
                }
                // Dimmer through the thick low air; gone to the zenith and at the map's sides
                float side = 1.0 - abs(i.uv.x * 2.0 - 1.0);
                c *= lerp(0.4, 1.0, smoothstep(0.0, 0.13, sin(el))) * (1.0 - smoothstep(0.72, 0.98, i.uv.y)) * smoothstep(0.0, 0.2, side);
                return float4(c * _AuroraParams.y, 1.0);
            }
            ENDHLSL
        }
    }
}
