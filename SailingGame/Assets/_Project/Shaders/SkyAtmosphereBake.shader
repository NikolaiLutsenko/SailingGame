// The sky, baked once per weather change (Weather/WeatherSky): sunlight scattered in the air — Rayleigh (the blue, the
// red sunsets) and Mie (haze, the glow around the sun), through ozone (it takes the yellow out of low sunlight: pink
// and blue twilight, not yellow) — seen from the sea surface. Light scattered more than once is approximated: every
// bit of air is also lit evenly by the sky's own mean light (_SkyMultiple), which keeps the sky away from the sun
// blue-grey instead of black. The Mie glow is softly capped (_SkyMieCap): near a low sun it would cover a quarter of
// the sky, far brighter than the disc.
// _Face 0..5: a face of the sky cubemap (D3D layout); _Face 6: a small latitude-longitude map for the ambient light and
// the fog colour, its alpha = the direction's height (0 down … 1 up) so the reader can tell its rows apart.
// The same model, in C#: WeatherSky.Transmittance (the sun's colour) — keep the constants in step.
Shader "Hidden/SailingGame/SkyBake"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 4.5
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

            float4 _SkySunDir;      // xyz: toward the sun
            float _SkyMie;          // haze: Mie density scale (turbidity - 1) / 1.5
            float _SkyExposure;     // sky radiance → scene units
            float3 _SkyMultiple;    // mean sky light (per unit sun) lighting the air: the multiple scattering
            float _SkyMieOn;        // 0: Rayleigh only (the pre-pass that measures _SkyMultiple)
            float _SkyMieCap;       // the Mie glow, scene units, softly capped near this
            float _SkyScale;        // what is drawn: 1 for the light map; the cubemap (skybox, reflections) dimmer
            int _SkyFace;
            float _SkyGrey;         // under thick clouds the sky's colours turn grey (WeatherSky, 0 clear … 1 overcast)
            float3 _SkyGreyTint;    // ... toward this: warm yellow under broken clouds, a cool grey under an overcast

            float4 _SkyNight;       // x: how far it is night (M17.14), 0..1; y: how much of a twilight's night, 0..1
            float4 _SkyMoonDir;     // xyz: toward the moon
            float3 _NightZenith, _NightHorizon, _NightTwilight, _NightGlow, _NightAurora, _NightWarm, _NightSunDir;

            static const float R = 6360e3, RA = 6420e3, HR = 8000.0, HM = 1200.0, CAM = 10.0;
            static const float3 BR = float3(5.802e-6, 13.558e-6, 33.1e-6);
            static const float BM = 21e-6, MIE_EXT = 1.11, G = 0.76;
            static const float3 BO = float3(0.650e-6, 1.881e-6, 0.085e-6);   // ozone absorption, a layer 10-40 km
            static const int VIEW_STEPS = 32, LIGHT_STEPS = 8;

            struct V { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            V Vert(uint id : SV_VertexID)
            {
                float2 uv = float2((id << 1) & 2, id & 2);
                V o;
                o.pos = float4(uv * 2.0 - 1.0, 0.0, 1.0);
                // uv.y = 0 at the top row of the target
            #if UNITY_UV_STARTS_AT_TOP
                o.uv = float2(uv.x, 1.0 - uv.y);
            #else
                o.uv = uv;
            #endif
                return o;
            }

            float RayExit(float3 p, float3 d, float radius)
            {
                float b = dot(p, d), c = dot(p, p) - radius * radius, disc = b * b - c;
                return disc < 0.0 ? -1.0 : -b + sqrt(disc);
            }

            bool HitsGround(float3 p, float3 d)
            {
                float b = dot(p, d), c = dot(p, p) - R * R, disc = b * b - c;
                return disc >= 0.0 && (-b - sqrt(disc)) > 0.0;
            }

            float3 Density(float h) { return float3(exp(-h / HR), exp(-h / HM), max(0.0, 1.0 - abs(h - 25e3) / 15e3)); }

            float3 Extinction(float3 od, float bm) { return BR * od.x + bm * MIE_EXT * od.y + BO * od.z; }

            // Optical depth (Rayleigh, Mie, ozone) from p along d to tmax; steps bunched near the start (dense low air)
            float3 Optical(float3 p, float3 d, int steps, float tmax)
            {
                float3 od = 0.0;
                float prev = 0.0;
                [loop] for (int i = 0; i < steps; i++)
                {
                    float f = (i + 1.0) / steps, t = tmax * f * f;
                    float tm = (prev + t) * 0.5, ds = t - prev;
                    prev = t;
                    od += Density(length(p + d * tm) - R) * ds;
                }
                return od;
            }

            float3 Scatter(float3 d, float3 sun)
            {
                float3 p = float3(0.0, R + CAM, 0.0);
                float tmax = RayExit(p, d, RA);
                float mu = dot(d, sun);
                float pr = 3.0 / (16.0 * PI) * (1.0 + mu * mu);
                float pm = 3.0 / (8.0 * PI) * (1.0 - G * G) * (1.0 + mu * mu) / ((2.0 + G * G) * pow(abs(1.0 + G * G - 2.0 * G * mu), 1.5));
                float bm = BM * _SkyMie;
                float3 sr = 0.0, sm = 0.0, ms = 0.0;
                float3 od = 0.0;
                float prev = 0.0;
                [loop] for (int i = 0; i < VIEW_STEPS; i++)
                {
                    float f = (i + 1.0) / VIEW_STEPS, t = tmax * f * f;
                    float tm = (prev + t) * 0.5, ds = t - prev;
                    prev = t;
                    float3 q = p + d * tm;
                    float3 dens = Density(length(q) - R) * ds;
                    od += dens * 0.5;
                    ms += (BR * dens.x + bm * dens.y) * exp(-Extinction(od, bm));
                    if (!HitsGround(q, sun))
                    {
                        float3 tr = exp(-Extinction(od + Optical(q, sun, LIGHT_STEPS, RayExit(q, sun, RA)), bm));
                        sr += dens.x * tr;
                        sm += dens.y * tr;
                    }
                    od += dens * 0.5;
                }
                float3 lumW = float3(0.2126, 0.7152, 0.0722);
                float3 mie = sm * bm * pm * _SkyExposure * _SkyMieOn;
                mie /= 1.0 + dot(mie, lumW) / _SkyMieCap;
                // A low sun lights the far side's low sky yellow-green and in a light band (single scattering keeps the
                // sun's colour and brightness); the real one is grey turning blue upward: there (away from a sun below
                // ~20°, the lowest ~30° of the sky) its light is greyed and dimmed to 40%, the blue above shows through
                float3 ray = sr * BR * pr;
                float grey = (1.0 - smoothstep(-0.6, 0.5, mu)) * (1.0 - smoothstep(0.0, 0.5, d.y))
                           * (1.0 - smoothstep(0.17, 0.4, sun.y));
                ray = lerp(ray, dot(ray, lumW).xxx * 0.4, grey);
                return (ray + ms * _SkyMultiple) * _SkyExposure + mie;
            }

            // The sky seen along d; below the horizon the horizon itself, darker downward (no ground, the sea is drawn)
            float3 Sky(float3 d, float3 sun)
            {
                if (d.y >= 0.0) return Scatter(d, sun);
                float3 h = normalize(float3(d.x, 0.001, d.z));
                return Scatter(h, sun) * (0.4 + 0.6 * saturate(1.0 + d.y * 4.0));
            }

            // The night sky's own light, without the stars and the lights themselves (SkyAtmosphere.shader draws them)
            float3 NightSky(float3 d, float3 moon)
            {
                float down = d.y < 0.0 ? 0.4 + 0.6 * saturate(1.0 + d.y * 4.0) : 1.0;
                d = normalize(float3(d.x, max(d.y, 0.001), d.z));
                float north = d.z / max(length(d.xz), 1e-3) * 0.5 + 0.5;   // 1 to the north
                float mu = saturate(dot(d, moon));
                float3 c = lerp(_NightHorizon, _NightZenith, pow(abs(d.y), 0.45));
                // The sun is not far under the horizon: a faint light in the north at midnight, a light sky with a warm band
                // low in it after sunset and before sunrise
                float side = saturate(dot(d.xz, _NightSunDir.xz) / max(length(d.xz), 1e-3) * 0.5 + 0.5);
                float dusk = _SkyNight.y;
                c += _NightTwilight * (exp(-d.y * lerp(8.0, 3.5, dusk)) * pow(abs(side), lerp(4.0, 2.5, dusk)));
                c += _NightWarm * (exp(-d.y * 13.0) * pow(abs(side), 7.0));
                c += _NightGlow * (0.22 * pow(mu, 8.0) + 0.6 * pow(mu, 160.0));
                c += _NightAurora * (smoothstep(0.0, 0.3, d.y) * (1.0 - 0.7 * smoothstep(0.7, 1.0, d.y)) * lerp(0.15, 1.0, north));
                return c * down;
            }

            float3 FaceDir(int face, float2 uv)
            {
                float s = uv.x * 2.0 - 1.0, t = uv.y * 2.0 - 1.0;
                float3 d;
                if (face == 0) d = float3(1.0, -t, -s);
                else if (face == 1) d = float3(-1.0, -t, s);
                else if (face == 2) d = float3(s, 1.0, t);
                else if (face == 3) d = float3(s, -1.0, -t);
                else if (face == 4) d = float3(s, -t, 1.0);
                else d = float3(-s, -t, -1.0);
                return normalize(d);
            }

            float4 Frag(V i) : SV_Target
            {
                float3 sun = normalize(_SkySunDir.xyz);
                float3 d;
                if (_SkyFace < 6) d = FaceDir(_SkyFace, i.uv);
                else
                {
                    // Latitude-longitude: u = bearing from north (+Z) clockwise, v = 0 straight up … 1 straight down
                    float az = i.uv.x * 2.0 * PI, el = (0.5 - i.uv.y) * PI;
                    d = float3(cos(el) * sin(az), sin(el), cos(el) * cos(az));
                }
                float3 c = 0.0;
                [branch] if (_SkyNight.x < 1.0) c = Sky(d, sun);
                [branch] if (_SkyNight.x > 0.0) c = lerp(c, NightSky(d, normalize(_SkyMoonDir.xyz)), _SkyNight.x);
                // Under thick clouds: a grey glow, no red or yellow (2026-12-09, the user); the brightness kept
                float3 tint = _SkyGreyTint / max(dot(_SkyGreyTint, float3(0.2126, 0.7152, 0.0722)), 1e-3);   // same brightness
                c = lerp(c, dot(c, float3(0.2126, 0.7152, 0.0722)) * tint, _SkyGrey);
                return float4(c * _SkyScale, d.y * 0.5 + 0.5);
            }
            ENDHLSL
        }

        // 1: the sky shown between two baked ones, a face at a time (WeatherSky, the career's moving sun)
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 4.5
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

            TextureCube _SkyWas, _SkyNext;
            SamplerState sampler_point_clamp;
            float _SkyMix;
            int _SkyFace;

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

            float4 Frag(V i) : SV_Target
            {
                float s = i.uv.x * 2.0 - 1.0, t = i.uv.y * 2.0 - 1.0;   // as FaceDir above
                float3 d = _SkyFace == 0 ? float3(1.0, -t, -s) : _SkyFace == 1 ? float3(-1.0, -t, s) : _SkyFace == 2 ? float3(s, 1.0, t)
                         : _SkyFace == 3 ? float3(s, -1.0, -t) : _SkyFace == 4 ? float3(s, -t, 1.0) : float3(-s, -t, -1.0);
                return lerp(_SkyWas.SampleLevel(sampler_point_clamp, d, 0), _SkyNext.SampleLevel(sampler_point_clamp, d, 0), _SkyMix);
            }
            ENDHLSL
        }
    }
}
