Shader "SailingGame/Pennant"
{
    // A long masthead pennant (Ship/ShipPennants builds and moves the ribbon on the CPU). One sheet drawn from both sides.
    // UV0: x along the pennant 0 (the hoist, at the mast) .. 1 (the tip), y across 0..1, z along the design texture
    // (_BaseMap, ComfyUI: Tools/Textures/generate_pennants.py): its emblem part squeezed onto the first metre or so,
    // the rest stretched along the remaining length (ShipPennants lays it out).
    // The tip is cut into a swallow tail (_Fork of the length); the cloth is bunting: thin, light comes through it.
    // MECHANICS.md -> M18.
    Properties
    {
        _BaseMap ("Design (x along, y across)", 2D) = "white" {}
        _Tint ("Tint", Color) = (1, 1, 1, 1)
        _Fork ("Swallow Tail, share of the length", Range(0, 0.5)) = 0.22
        _Translucency ("Light Through The Cloth", Range(0, 1)) = 0.55
        _Wrap ("Soft Light Wrap", Range(0, 1)) = 0.35
        _ShadowFloor ("Light Left In Shadow", Range(0, 1)) = 0.35
        _Fade ("Faded By Sun And Salt", Range(0, 1)) = 0.15
        _Relief ("Weave And Seams In The Light, m per unit of brightness", Range(0, 0.02)) = 0.004
        _Wrinkle ("Wrinkles And Creases, m (the ensign)", Range(0, 0.1)) = 0
        _Sheen ("Wool Sheen At Grazing Angles (the ensign)", Range(0, 1)) = 0
    }

    HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _Tint;
            half _Fork;
            half _Translucency;
            half _Wrap;
            half _ShadowFloor;
            half _Fade;
            half _Relief;
            half _Wrinkle;
            half _Sheen;
        CBUFFER_END

        float PennantHash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
        float PennantNoise(float2 p)
        {
            float2 i = floor(p), f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            return lerp(lerp(PennantHash(i), PennantHash(i + float2(1, 0)), f.x),
                        lerp(PennantHash(i + float2(0, 1)), PennantHash(i + float2(1, 1)), f.x), f.y);
        }
        // #205: a flag's wrinkles, m: soft creases over the field, sharper puckers by the hoist where it is lashed
        float PennantWrinkle(float2 uv)
        {
            float h = 0.6 * PennantNoise(uv * float2(7.0, 5.0)) + 0.3 * PennantNoise(uv * float2(17.0, 13.0) + 3.1)
                    + 0.1 * PennantNoise(uv * float2(41.0, 31.0) + 7.3);
            float creases = abs(PennantNoise(uv * float2(3.0, 9.0) + 11.0) - 0.5) * 2.0;   // ridges
            float hoist = saturate(1.0 - uv.x / 0.18) * (0.5 + 0.5 * sin(uv.y * 70.0 + PennantNoise(uv * 9.0) * 4.0));
            return h + 0.6 * (1.0 - creases) + 0.8 * hoist;
        }

        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

        // > 0 keeps the pixel: a V cut into the last _Fork of the length, from the tip to the middle line
        float PennantKeep(float2 uv)
        {
            float f = max(_Fork, 1e-3);
            float into = saturate((uv.x - (1.0 - f)) / f);          // 0 where the fork starts, 1 at the tip
            return abs(uv.y - 0.5) - into * 0.5 + 0.002;
        }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "PennantForward"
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
            #include "../WeatherFog.hlsl"
            #include "../LandSky.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float4 uv         : TEXCOORD2;
                float fogCoord    : TEXCOORD3;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.uv = v.uv;
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            float4 _ShipWet;   // x: how wet, 0..1 (Weather/WetSurfaces)

            half4 frag(Varyings i) : SV_Target
            {
                clip(PennantKeep(i.uv.xy));
                float3 posWS = i.positionWS;
                float3 V = GetWorldSpaceNormalizeViewDir(posWS);
                // The side we see faces the camera
                float3 N = i.normalWS;
                float nn = dot(N, N);
                N = nn > 1e-10 ? N * rsqrt(nn) : V;
                N = dot(N, V) < 0.0 ? -N : N;

                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv.zy * _BaseMap_ST.xy + _BaseMap_ST.zw).rgb * _Tint.rgb;
                // #205: the cloth's own relief in the light — the design's brightness as a height (weave, seams, the
                // applique's stitched edge), screen-space surface gradient; fades out far away, where it would only shimmer
                {
                    float h = dot(albedo, half3(0.299, 0.587, 0.114)) * _Relief + PennantWrinkle(i.uv.xy) * _Wrinkle;
                    float3 dpdx = ddx(posWS), dpdy = ddy(posWS);
                    float3 r1 = cross(dpdy, N), r2 = cross(N, dpdx);
                    float det = dot(dpdx, r1);
                    float3 grad = sign(det) * (ddx(h) * r1 + ddy(h) * r2);
                    float far = saturate(1.0 - length(posWS - _WorldSpaceCameraPos) / 120.0);
                    float3 Nb = abs(det) * N - grad * far;
                    float nb = dot(Nb, Nb);
                    N = nb > 1e-20 ? Nb * rsqrt(nb) : N;
                }
                // Bunting fades in the sun and the salt, more toward the tip that flogs in the wind
                half lum = dot(albedo, half3(0.299, 0.587, 0.114));
                albedo = lerp(albedo, lum * half3(1.02, 0.98, 0.9) * 1.1, _Fade * (0.5 + 0.5 * i.uv.x));
                albedo *= 1.0 - 0.35 * _ShipWet.x;

                Light light = GetMainLight(TransformWorldToShadowCoord(posWS));
                half landShade = LandShade(posWS);
                half cloudShade = CloudShadow(posWS);
                half3 sky = LandSkyLight(SampleSH(N), N, landShade);
                light.color *= CloudGapTint(cloudShade);
                half shadow = light.shadowAttenuation * cloudShade;
                half3 atten = lerp(_ShadowFloor, 1.0, shadow) * (light.distanceAttenuation * landShade);   // no sun leaks through a hill
                float NdotL = dot(N, light.direction);
                float front = saturate((NdotL + _Wrap) / (1.0 + _Wrap));
                float back = saturate(-NdotL);
                float toSun = saturate(dot(-V, light.direction));
                // Thin cloth: from behind, the sun glows through it in its own colours
                half3 direct = albedo * front + albedo * sqrt(albedo) * back * _Translucency * (1.0 + 1.5 * pow(toSun, 6.0));
                half3 color = direct * light.color * atten + sky * albedo;
                // #205: wool's soft sheen where the cloth turns away from us (a velvet-like rim, in the cloth's own tint)
                half rim = pow(1.0 - saturate(dot(N, V)), 4.0);
                color += _Sheen * rim * (light.color * atten * front + sky) * lerp(half3(1, 1, 1), albedo, 0.5);

                color = MixFogColor(color, WeatherFogColor(V), i.fogCoord);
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

            struct VaryingsShadow
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
            };

            VaryingsShadow vertShadow(float4 positionOS : POSITION, float3 normalOS : NORMAL, float2 uv : TEXCOORD0)
            {
                VaryingsShadow o;
                o.uv = uv;
                float3 p = TransformObjectToWorld(positionOS.xyz);
                float3 n = TransformObjectToWorldNormal(normalOS);
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    float3 lightDir = normalize(_LightPosition - p);
                #else
                    float3 lightDir = _LightDirection;
                #endif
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
                clip(PennantKeep(i.uv));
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
                float2 uv         : TEXCOORD0;
            };

            VaryingsDepth vertDepth(float4 positionOS : POSITION, float2 uv : TEXCOORD0)
            {
                VaryingsDepth o;
                o.positionCS = TransformObjectToHClip(positionOS.xyz);
                o.uv = uv;
                return o;
            }

            half fragDepth(VaryingsDepth i) : SV_Target
            {
                clip(PennantKeep(i.uv));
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

            struct VaryingsDN
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS   : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float2 uv         : TEXCOORD2;
            };

            VaryingsDN vertDN(float4 positionOS : POSITION, float3 normalOS : NORMAL, float2 uv : TEXCOORD0)
            {
                VaryingsDN o;
                o.uv = uv;
                o.positionWS = TransformObjectToWorld(positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(normalOS);
                return o;
            }

            half4 fragDN(VaryingsDN i) : SV_Target
            {
                clip(PennantKeep(i.uv));
                float3 n = normalize(i.normalWS);
                n = dot(n, GetWorldSpaceNormalizeViewDir(i.positionWS)) < 0.0 ? -n : n;
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 oct = PackNormalOctQuadEncode(n);
                    float2 r = saturate(oct * 0.5 + 0.5);
                    return half4(PackFloat2To888(r), 0.0);
                #else
                    return half4(n, 0.0);
                #endif
            }
            ENDHLSL
        }
    }
}
