Shader "SailingGame/SailCanvas"
{
    // Sailcloth for any ship (driven by ShipSails). One sheet drawn from both sides.
    //  - Canvas look: vertical panels with seams and stitching, tabling along the edges, corner patches,
    //    reef bands (square sails), weave, weather stains that grow toward the foot.
    //  - Light through the cloth: sunlight behind the sail glows through it, warmer, with seams, bands and
    //    edges showing dark (double cloth). Strongest when looking toward the sun.
    //  - Fine shape the mesh is too coarse for, as a normal perturbation: scallops between the robands at the
    //    yard, tension creases from the clews, slack folds, and small wind ripples running across the canvas.
    // UV0 = metres (x along the edge the sail hangs from, y away from it); UV1 = the same 0..1.
    // Per-sail values come from a MaterialPropertyBlock: _SailState, _SailFlow, _SailSize.
    //  - Damage: shot holes where balls went through (_SailHoles, UV metres) with ragged, scorched edges, and general
    //    wear growing with _SailDamage (0..1, from the mast's health): holes, rips along the panels, frayed free edges,
    //    soot. Holes are cut in every pass, so light and shadows go through them.
    Properties
    {
        _Color ("Canvas Colour", Color) = (0.96, 0.93, 0.86, 1)
        _PanelWidth ("Panel Width (m)", Range(0.3, 1.2)) = 0.6
        _SeamDarken ("Seam Darkening", Range(0, 0.5)) = 0.12
        _Dirt ("Weather Stains", Range(0, 1)) = 0.15
        _Translucency ("Light Through The Cloth", Range(0, 1)) = 0.45
        _TransColor ("Colour Of Light Through The Cloth", Color) = (1.0, 0.86, 0.62, 1)
        _ForwardGlow ("Glow Looking Toward The Sun", Range(0, 4)) = 1.0
        _ShadeSide ("Sky Light On The Shaded Side", Range(0, 1)) = 1
        _Wrap ("Soft Light Wrap (cloth)", Range(0, 1)) = 0.6
        _Scatter ("Sunlight Scattered Inside The Cloth", Range(0, 1)) = 0.35
        _ShadowFloor ("Light Left In Shadow (through other sails, sky)", Range(0, 1)) = 0.6
        _ShadowSoftness ("Shadow Edge Softness (m)", Range(0, 2)) = 0.7
        _Sheen ("Cloth Sheen", Range(0, 0.3)) = 0.06
        _Detail ("Wrinkles / Ripples Strength", Range(0, 3)) = 1
        _DetailFade ("Detail Fade Distance (m)", Range(20, 400)) = 160

        [HideInInspector] _SailState ("State", Vector) = (0, 0.25, 0, 1)  // slack, ripple, seed, fill
        [HideInInspector] _SailFlow ("Flow", Vector) = (1, 0, 0, 0)       // wind direction across the canvas (UV metres)
        [HideInInspector] _SailSize ("Size", Vector) = (10, 8, 0, 1)      // width, height (m), kind (0 square), deployed
    }

    HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _Color;
            float _PanelWidth;
            half _SeamDarken;
            half _Dirt;
            half _Translucency;
            half4 _TransColor;
            half _ForwardGlow;
            half _ShadeSide;
            half _Wrap;
            half _Scatter;
            half _ShadowFloor;
            float _ShadowSoftness;
            half _Sheen;
            half _Detail;
            float _DetailFade;
            float4 _SailState;
            float4 _SailFlow;
            float4 _SailSize;
        CBUFFER_END

        // Per sail (property block), outside the material buffer: shot holes and wear
        float4 _SailHoles[16];   // xy = centre (UV metres), z = radius (m), w = stretch (a long rip: chain shot)
        float _SailHoleCount;
        float _SailDamage;

        float Hash21(float2 p)
        {
            p = frac(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return frac(p.x * p.y);
        }

        float Noise(float2 p)
        {
            float2 i = floor(p), f = frac(p);
            float a = Hash21(i), b = Hash21(i + float2(1, 0)), c = Hash21(i + float2(0, 1)), d = Hash21(i + 1);
            float2 u = f * f * (3 - 2 * f);
            return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
        }

        // How far a point of the canvas is from being torn away: < 0 = a hole (cut it), small = the torn edge.
        // m = UV metres, n01 = UV 0..1, size = canvas size (m), seed = per sail
        float CanvasKeep(float2 m, float2 n01, float2 size, float seed)
        {
            float keep = 4.0;
            int count = (int)_SailHoleCount;
            [loop] for (int k = 0; k < 16; k++)
            {
                if (k >= count) break;
                float4 h = _SailHoles[k];
                float2 d = m - h.xy;
                float ang = Hash21(float2(k * 1.7, seed)) * 6.2831853;
                float2 dir = float2(cos(ang), sin(ang));
                float2 q = float2(dot(d, dir) / max(h.w, 1.0), dot(d, float2(-dir.y, dir.x)));
                float r = max(h.z, 0.01);
                float rag = 0.65 + 0.7 * Noise(normalize(q + 1e-5) * 2.3 + float2(k * 7.1, seed)) * (0.7 + 0.3 * Noise(q / r * 3.0));
                keep = min(keep, (length(q) / (r * rag) - 1.0) * r * 4.0);
            }
            float D = _SailDamage;
            if (D > 0.01)
            {
                // Wear: holes and rips (longer along the panels, where the seams give) that grow with the damage
                float field = Noise(m * 0.55 + seed * 11.0) * 0.55 + Noise(float2(m.x * 2.4, m.y * 0.45) + seed * 5.0) * 0.45;
                float t = 1.0 - 0.55 * pow(D, 1.3);
                keep = min(keep, (t - field) * 5.0);
                // The free edges fray and tear away (not the edge it hangs from)
                float edgeD = min(min(n01.x, 1.0 - n01.x) * size.x, (1.0 - n01.y) * size.y);
                float fray = D * D * 3.0 * Noise(m * 1.6 + seed * 3.0);
                keep = min(keep, edgeD + 0.15 * (1.0 - saturate(D * 3.0)) - fray);   // light wear: edges whole, no dark rim
            }
            return keep;
        }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "SailForward"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float2 uv01       : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float4 uv         : TEXCOORD2; // xy metres, zw 0..1
                float fogCoord    : TEXCOORD3;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.uv = float4(v.uv, v.uv01);
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            // Distance (m) to the nearest panel seam
            float SeamDistance(float x)
            {
                return abs(frac(x / _PanelWidth + 0.5) - 0.5) * _PanelWidth;
            }

            // Tension creases running from a free corner toward the middle of the edge the sail hangs from
            float Creases(float2 m, float2 corner01, float2 size)
            {
                float2 corner = corner01 * size;
                float2 target = float2(0.5, 0.0) * size;
                if (_SailSize.z < 0.5) { corner.x -= size.x * 0.5; target.x = 0.0; } // square sails: x is centred
                float2 d = m - corner;
                float2 a = normalize(target - corner + 1e-4);
                float across = dot(d, float2(-a.y, a.x));
                float dist = length(d);
                float fan = 1.0 + dist * 0.25;                                  // creases fan out away from the corner
                float fade = exp(-dist / 2.2) * smoothstep(0.0, 0.5, dist);
                return sin(across / fan * (6.2831853 / 0.32)) * fade;
            }

            // Small-scale shape of the cloth, metres along the normal
            float Height(float2 m, float2 n01, float t)
            {
                float slack = _SailState.x;
                float fill = _SailState.w;
                float2 size = _SailSize.xy;
                float h = 0;

                // Scallops between the robands (the cloth is tied to the yard / stay every ~0.45 m)
                h += 0.025 * (abs(sin(PI * m.x / 0.45)) - 0.64) * exp(-m.y / 0.3);

                // Tension creases from the free corners: crisp when the sail is full
                float tension = lerp(0.3, 1.0, fill) * (1.0 - slack * 0.7);
                h += 0.03 * tension * (Creases(m, float2(0, 1), size) + Creases(m, float2(1, 1), size));

                // A slack sail falls into soft moving folds
                h += slack * 0.10 * sin(m.x * (6.2831853 / 1.6) + 1.7 * t + sin(m.y * 1.3 + t + _SailState.z));

                // Wind ripples running across the canvas (stronger toward the free edges)
                float2 flow = _SailFlow.xy;
                float s = dot(m, flow);
                float c = dot(m, float2(-flow.y, flow.x));
                float edge = saturate(max(n01.y, abs(n01.x * 2.0 - 1.0)));
                float ripple = sin(s * (6.2831853 / 1.1) - t * (6.2831853 * 1.6) + _SailState.z * 7.0)
                             * (0.55 + 0.45 * sin(c * (6.2831853 / 3.5) + t * 0.8 + _SailState.z));
                h += _SailState.y * 0.035 * (0.4 + 0.6 * edge) * ripple;

                // Seams stand a little proud of the panels
                h += 0.003 * (1.0 - smoothstep(0.0, 0.025, SeamDistance(m.x)));
                return h;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 m = i.uv.xy;     // metres
                float2 n01 = i.uv.zw;   // 0..1
                float keep = CanvasKeep(m, n01, _SailSize.xy, _SailState.z);
                clip(keep);
                float t = _Time.y;
                float3 posWS = i.positionWS;
                float3 V = GetWorldSpaceNormalizeViewDir(posWS);
                float dist = distance(_WorldSpaceCameraPos, posWS);

                // Degenerate spots of the sheet (corners pinched to a point) may have no normal: fall back to facing the camera.
                // The side we see is the one facing the camera (SV_IsFrontFace can flip when the camera renders
                // into a flipped target, which made the sunlit side shade like the dark one)
                float3 N = i.normalWS;
                float nn = dot(N, N);
                N = nn > 1e-10 ? N * rsqrt(nn) : V;
                N = dot(N, V) < 0.0 ? -N : N;
                float3 baseN = N;

                // --- Fine shape -> normal (surface gradient, no tangents needed)
                float detail = _Detail * saturate(1.0 - dist / _DetailFade);
                if (detail > 0.001)
                {
                    const float e = 0.03;
                    float h0 = Height(m, n01, t);
                    float dhdu = (Height(m + float2(e, 0), n01, t) - h0) / e * detail;
                    float dhdv = (Height(m + float2(0, e), n01, t) - h0) / e * detail;
                    float3 dp1 = ddx(posWS), dp2 = ddy(posWS);
                    float2 duv1 = ddx(m), duv2 = ddy(m);
                    float3 r1 = cross(dp2, N), r2 = cross(N, dp1);
                    float det = dot(dp1, r1);
                    // Where the sheet is pinched (UV changes but the surface doesn't) the gradient is meaningless: skip it
                    if (abs(det) > 1e-14)
                    {
                        float dHx = dhdu * duv1.x + dhdv * duv1.y;
                        float dHy = dhdu * duv2.x + dhdv * duv2.y;
                        float3 grad = (dHx * r1 + dHy * r2) / det;
                        float g2 = dot(grad, grad);
                        grad *= g2 > 1.0 ? rsqrt(g2) : 1.0;     // never tilt more than 45 degrees
                        float3 n2 = N - grad;
                        float l2 = dot(n2, n2);
                        N = l2 > 1e-8 ? n2 * rsqrt(l2) : N;
                    }
                }

                // --- Canvas colour
                float2 size = _SailSize.xy;
                bool square = _SailSize.z < 0.5;
                float seamD = SeamDistance(m.x);
                float seam = 1.0 - smoothstep(0.004, 0.018, seamD);
                float stitch = 1.0 - smoothstep(0.0015, 0.004, abs(seamD - 0.03));
                float panel = floor(m.x / _PanelWidth + 0.5);
                float panelTone = 1.0 + (Hash21(float2(panel, 3.1)) - 0.5) * 0.06;

                // Tabling along the edges, patches at the free corners (double cloth)
                float2 e01 = min(n01, 1.0 - n01);
                float edgeD = min(e01.x * size.x, e01.y * size.y);
                float tabling = 1.0 - smoothstep(0.10, 0.13, edgeD);
                float patch = 1.0 - smoothstep(0.55, 0.65, min(length((n01 - float2(0, 1)) * size), length((n01 - float2(1, 1)) * size)));
                // Reef bands across square sails
                float reef = 0;
                if (square)
                {
                    float y = m.y;
                    reef = (1.0 - smoothstep(0.05, 0.07, abs(y - size.y * 0.16))) + (1.0 - smoothstep(0.05, 0.07, abs(y - size.y * 0.32)));
                }
                float doubled = saturate(seam + tabling + patch * 0.8 + reef);

                // Weather: soft stains, rain streaks, more toward the foot; fine weave close up
                float stains = Noise(m * 0.35 + _SailState.z * 13.0) * 0.6 + Noise(m * 1.3) * 0.4;
                float streaks = Noise(float2(m.x * 2.5, m.y * 0.15 + _SailState.z * 5.0));
                float dirt = _Dirt * (0.35 + 0.65 * n01.y) * (stains * 0.16 + streaks * 0.07);
                float weave = (Hash21(floor(m * 60.0)) - 0.5) * 0.05 * saturate(1.0 - dist / 25.0);

                half3 albedo = _Color.rgb * panelTone * (1.0 - _SeamDarken * seam - 0.4 * _SeamDarken * stitch) * (1.0 + weave);
                albedo *= 1.0 - 0.04 * doubled;
                albedo *= lerp(half3(1, 1, 1), half3(0.82, 0.76, 0.66), saturate(dirt * 3.0)) * (1.0 - dirt * 0.5);
                // Torn edges are scorched and frayed; a battered sail is grimy with powder smoke
                float rim = 1.0 - smoothstep(0.0, 0.12, keep);
                albedo *= lerp(half3(1, 1, 1), half3(0.32, 0.27, 0.22), rim * (0.6 + 0.4 * Noise(m * 9.0)));
                float soot = _SailDamage * (0.5 + 0.5 * Noise(m * 0.4 + _SailState.z * 2.0));
                albedo *= lerp(half3(1, 1, 1), half3(0.62, 0.58, 0.52), saturate(soot * 0.7));

                // --- Light
                // Shadow: a few taps across the sheet soften the edge (shadows of sails high up have a wide penumbra),
                // and never fully black: other sails let light through and the sky fills the rest
                // Shadows on cloth read as a soft, warm dimming (light scattered through the other sails), not a black cut-out.
                // All samples are lifted toward the sun off the sheet: a curved sail must not shadow itself.
                Light light = GetMainLight();
                half shadow = 1.0;
                #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE)
                {
                    float3 towardSun = light.direction;
                    float3 lifted = posWS + towardSun * 0.5;
                    float3 ta = normalize(cross(towardSun, abs(towardSun.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)));
                    float3 tb = cross(towardSun, ta);
                    float r = _ShadowSoftness;
                    shadow = MainLightRealtimeShadow(TransformWorldToShadowCoord(lifted)) * 2.0;
                    [unroll] for (int k = 0; k < 8; k++)
                    {
                        float ang = k * (PI / 4.0);
                        float3 o = (ta * cos(ang) + tb * sin(ang)) * r;
                        shadow += MainLightRealtimeShadow(TransformWorldToShadowCoord(lifted + o));
                    }
                    shadow /= 10.0;
                }
                #endif
                half3 atten = lerp(_ShadowFloor * _TransColor.rgb, half3(1, 1, 1), shadow) * light.distanceAttenuation;
                // Everything below is continuous in the angle to the sun: a bellied sail turns from facing the sun to
                // facing away across its surface, and any switch there shows as a hard wavy line
                float sideL = dot(baseN, light.direction);
                float NdotL = dot(N, light.direction);
                // Thin cloth: the lit side reflects, the far side receives what gets through
                float thickness = 1.0 + 1.2 * doubled;
                half trans = _Translucency * exp(-(thickness - 1.0) * 1.1);
                // Cloth scatters light: a soft wrap instead of a hard cosine, so the sunlit side reads bright
                float front = saturate((NdotL + _Wrap) / (1.0 + _Wrap));
                front *= smoothstep(0.0, 0.3, front);             // smooth start of the wrap (no kink), full cosine above it
                float back = saturate(-NdotL);
                float toSun = saturate(dot(-V, light.direction));
                float glow = 1.0 + _ForwardGlow * pow(toSun, 6.0);
                // White cloth also scatters sunlight inside the weave: a share of it whatever the angle
                half3 direct = albedo * (front + _Scatter) + albedo * _TransColor.rgb * (back * trans * glow);
                half3 sheen = _Sheen * pow(1.0 - saturate(dot(N, V)), 5.0) * saturate(NdotL);
                half3 color = (direct + sheen) * light.color * atten;

                // Sky light on this side, and a little through the cloth from the other
                // (the side away from the sun sees less sky: the sail's own body and the rig block part of it)
                half shade = lerp(_ShadeSide, 1.0, smoothstep(-0.3, 0.3, sideL));
                half3 ambient = SampleSH(N) * albedo * shade + SampleSH(-N) * albedo * _TransColor.rgb * (trans * 0.3);
                color += ambient;

                color = MixFog(color, i.fogCoord);
                // Never let a bad value reach the bloom (it turns one pixel into a big flash)
                color = any(isnan(color)) || any(isinf(color)) ? half3(0, 0, 0) : clamp(color, 0.0, 64.0);
                return half4(color, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertShadow
            #pragma fragment fragShadow
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct AttributesShadow
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float2 uv01       : TEXCOORD1;
            };

            struct VaryingsShadow
            {
                float4 positionCS : SV_POSITION;
                float4 uv         : TEXCOORD0;
            };

            VaryingsShadow vertShadow(AttributesShadow v)
            {
                VaryingsShadow o;
                o.uv = float4(v.uv, v.uv01);
                float3 p = TransformObjectToWorld(v.positionOS.xyz);
                float3 n = TransformObjectToWorldNormal(v.normalOS);
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    float3 lightDir = normalize(_LightPosition - p);
                #else
                    float3 lightDir = _LightDirection;
                #endif
                // Either side may face the light: bias along the normal that faces it
                n = dot(n, lightDir) < 0 ? -n : n;
                float4 c = TransformWorldToHClip(ApplyShadowBias(p, n, lightDir));
                #if UNITY_REVERSED_Z
                    c.z = min(c.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    c.z = max(c.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                o.positionCS = c;
                return o;
            }

            half4 fragShadow(VaryingsShadow i) : SV_Target
            {
                clip(CanvasKeep(i.uv.xy, i.uv.zw, _SailSize.xy, _SailState.z));
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertDepth
            #pragma fragment fragDepth

            struct VaryingsDepth
            {
                float4 positionCS : SV_POSITION;
                float4 uv         : TEXCOORD0;
            };

            VaryingsDepth vertDepth(float4 positionOS : POSITION, float2 uv : TEXCOORD0, float2 uv01 : TEXCOORD1)
            {
                VaryingsDepth o;
                o.positionCS = TransformObjectToHClip(positionOS.xyz);
                o.uv = float4(uv, uv01);
                return o;
            }

            half fragDepth(VaryingsDepth i) : SV_Target
            {
                clip(CanvasKeep(i.uv.xy, i.uv.zw, _SailSize.xy, _SailState.z));
                return i.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vertDN
            #pragma fragment fragDN
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            struct AttributesDN
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float2 uv01       : TEXCOORD1;
            };

            struct VaryingsDN
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS   : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float4 uv         : TEXCOORD2;
            };

            VaryingsDN vertDN(AttributesDN v)
            {
                VaryingsDN o;
                o.uv = float4(v.uv, v.uv01);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                return o;
            }

            half4 fragDN(VaryingsDN i) : SV_Target
            {
                clip(CanvasKeep(i.uv.xy, i.uv.zw, _SailSize.xy, _SailState.z));
                float3 n = i.normalWS;
                float nn = dot(n, n);
                float3 toCam = GetWorldSpaceNormalizeViewDir(i.positionWS);
                n = nn > 1e-10 ? n * rsqrt(nn) : toCam;
                n = dot(n, toCam) < 0.0 ? -n : n;
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 oct = PackNormalOctQuadEncode(n);
                    half3 packed = PackFloat2To888(saturate(oct * 0.5 + 0.5));
                    return half4(packed, 0);
                #else
                    return half4(n, 0);
                #endif
            }
            ENDHLSL
        }
    }
    FallBack Off
}
