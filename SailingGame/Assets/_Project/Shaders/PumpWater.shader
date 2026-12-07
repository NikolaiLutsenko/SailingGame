Shader "SailingGame/PumpWater"
{
    // Water pumped out through the scuppers: each particle a ragged lump of falling water, its own shape (seed from the
    // StableRandomX stream in TEXCOORD0.z), torn by noise, a clear body with a white aerated rim, lit by sun and sky.
    // Stretched along its velocity the lumps run together into a broken stream; as billboards they make the splash.
    Properties
    {
        _Color ("Water Colour", Color) = (0.62, 0.74, 0.78, 1)
        _FoamColor ("Foam Colour", Color) = (0.95, 0.97, 1, 1)
        _Softness ("Soft Particle Distance (m)", Range(0.01, 2)) = 0.25
        _Breakup ("Noise Breakup", Range(0, 1)) = 0.65
        _Rim ("Aerated Rim", Range(0, 1)) = 0.45
        _BodyAlpha ("Body Opacity", Range(0, 1)) = 0.3
        _ForwardScatter ("Glow Toward The Sun", Range(0, 4)) = 1.5
        _NearFade ("Fade Near The Camera (m)", Range(0, 6)) = 2.5
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "PumpWater"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half4 _FoamColor;
                half _Softness;
                half _Breakup;
                half _Rim;
                half _BodyAlpha;
                half _ForwardScatter;
                half _NearFade;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color       : COLOR;
                float4 uv         : TEXCOORD0; // xy = uv, z = stable random
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color       : COLOR;
                float3 uvSeed     : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float fogCoord    : TEXCOORD2;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.color = v.color;
                o.uvSeed = float3(v.uv.xy, v.uv.z);
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                return o;
            }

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

            half4 frag(Varyings i) : SV_Target
            {
                float seed = i.uvSeed.z;
                float2 p = i.uvSeed.xy * 2.0 - 1.0;
                // Each lump its own turn and outline: the edge pushed in and out round it
                float turn = seed * 6.2831853;
                float2 q = float2(p.x * cos(turn) - p.y * sin(turn), p.x * sin(turn) + p.y * cos(turn));
                float r = length(q);
                float ang = atan2(q.y, q.x);
                float2 o = float2(seed * 37.1, seed * 11.7);
                float edge = 0.55 + 0.25 * Noise(float2(ang * 1.3, 0) + o) + 0.2 * Noise(float2(ang * 3.1, 5) + o);
                float rr = r / edge;
                float shape = 1.0 - smoothstep(0.7, 1.0, rr);
                if (shape <= 0.0) discard;

                // Torn inside: holes and strands
                float2 np = q * 2.2 + o;
                float n = Noise(np) * 0.55 + Noise(np * 2.3 + 3.1) * 0.3 + Noise(np * 5.1 + 7.7) * 0.15;
                float torn = saturate((n - _Breakup * 0.55) * 4.0 + 0.5);

                // Clear body, white where it is churned with air (the rim and the noisy bits)
                float foam = saturate(smoothstep(0.35, 0.95, rr) * _Rim + smoothstep(0.62, 0.85, n) * 0.6);
                float alpha = shape * torn * lerp(_BodyAlpha, 1.0, foam);

                // Soft where it meets the hull and the sea
                float2 screenUV = GetNormalizedScreenSpaceUV(i.positionCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float particleEye = LinearEyeDepth(i.positionCS.z, _ZBufferParams);
                alpha *= saturate((sceneEye - particleEye) / _Softness);
                // Gone near the camera: one flying past the lens would fill half the screen
                alpha *= saturate((particleEye - _NearFade * 0.4) / max(_NearFade * 0.6, 1e-3));

                Light mainLight = GetMainLight();
                half3 ambient = SampleSH(float3(0, 1, 0));
                float3 V = GetWorldSpaceNormalizeViewDir(i.positionWS);
                float cosTheta = dot(-V, mainLight.direction);
                const float g = 0.6;
                float phase = (1.0 - g * g) / pow(max(1.0 + g * g - 2.0 * g * cosTheta, 1e-3), 1.5) * 0.25;
                half3 albedo = lerp(_Color.rgb, _FoamColor.rgb, foam);
                // A glint on the clear water toward the sun
                half glint = pow(saturate(1.0 - abs(rr - 0.5) * 2.0), 6.0) * (1.0 - foam) * 0.6;
                half3 lit = albedo * (ambient * 0.85 + mainLight.color * (0.45 + _ForwardScatter * phase)) + mainLight.color * glint * phase;
                half3 color = MixFog(lit * i.color.rgb, i.fogCoord);
                return half4(color, saturate(alpha * i.color.a));
            }
            ENDHLSL
        }
    }
    FallBack Off
}
