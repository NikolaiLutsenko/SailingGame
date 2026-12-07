Shader "SailingGame/Spray"
{
    // Procedural water spray particle: soft blob broken up by noise, lit by sun + sky,
    // soft-faded where it meets geometry. No texture needed.
    Properties
    {
        _Color ("Color", Color) = (0.92, 0.96, 1, 1)
        _Softness ("Soft Particle Distance (m)", Range(0.01, 3)) = 0.6
        _Breakup ("Noise Breakup", Range(0, 1)) = 0.6
        _EdgeSharpness ("Edge Sharpness (0 soft mist, 1 crisp droplet)", Range(0, 1)) = 0
        _ForwardScatter ("Glow Toward The Sun", Range(0, 4)) = 1.5
        _NearFade ("Fade Near The Camera (m)", Range(0, 6)) = 2.5
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Spray"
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
                half _Softness;
                half _Breakup;
                half _EdgeSharpness;
                half _ForwardScatter;
                half _NearFade;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color       : COLOR;
                float4 uv         : TEXCOORD0; // xy = uv, zw = custom (z = random seed)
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
                float2 p = i.uvSeed.xy * 2.0 - 1.0;
                float r = length(p);
                float soft = saturate(1.0 - r);
                soft *= soft;
                float crisp = 1.0 - smoothstep(0.55, 0.95, r);
                float blob = lerp(soft, crisp, _EdgeSharpness);

                float2 np = i.uvSeed.xy * 4.0 + i.uvSeed.z * 17.0;
                float n = Noise(np) * 0.6 + Noise(np * 2.7) * 0.4;
                float alpha = blob * lerp(1.0, saturate(n * 1.8 - 0.3), _Breakup);

                // soft particles
                float2 screenUV = GetNormalizedScreenSpaceUV(i.positionCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float particleEye = LinearEyeDepth(i.positionCS.z, _ZBufferParams);
                alpha *= saturate((sceneEye - particleEye) / _Softness);
                // Gone near the camera: one flying past the lens would fill half the screen
                alpha *= saturate((particleEye - _NearFade * 0.4) / max(_NearFade * 0.6, 1e-3));

                Light mainLight = GetMainLight();
                half3 ambient = SampleSH(float3(0, 1, 0));
                // Water droplets scatter light strongly forward: they glow when backlit by the sun
                float3 V = GetWorldSpaceNormalizeViewDir(i.positionWS);
                float cosTheta = dot(-V, mainLight.direction);
                const float g = 0.7;
                float phase = (1.0 - g * g) / pow(max(1.0 + g * g - 2.0 * g * cosTheta, 1e-3), 1.5) * 0.25;
                half3 lit = _Color.rgb * (ambient * 0.9 + mainLight.color * (0.5 + _ForwardScatter * phase));
                half3 color = lit * i.color.rgb;
                color = MixFog(color, i.fogCoord);
                return half4(color, saturate(alpha * i.color.a * _Color.a));
            }
            ENDHLSL
        }
    }
    FallBack Off
}
