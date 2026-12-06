Shader "SailingGame/WindStreaks"
{
    // Wind streaks: thin wavy white ribbons that fly with the wind. Each streak is a strip of the shared mesh;
    // its centre, direction, life and wave come from the _Streak arrays (set by WindStreaks.cs).
    // The ribbon always faces the camera, draws in from its tail toward its head, then disappears from the tail.
    Properties
    {
        _Color ("Color", Color) = (1, 1, 1, 1)
        _WaveSpeed ("Wave Speed Along The Streak (rad/s)", Range(0, 20)) = 1.5
        _MinPixelWidth ("Min Width Far Away (m per m of distance)", Range(0, 0.01)) = 0.003
        _NearFade ("Fade Close To Camera (m)", Range(0, 20)) = 6
        _FarFade ("Fade Far Away (m)", Range(20, 300)) = 110
        _Softness ("Soft Fade Into Water (m)", Range(0.01, 3)) = 0.6
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "WindStreaks"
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

            #define MAX_STREAKS 64
            #define TWO_PI 6.2831853

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _WaveSpeed;
                float _MinPixelWidth;
                float _NearFade;
                float _FarFade;
                float _Softness;
            CBUFFER_END

            // A = centre xyz, length;  B = dir.x, dir.z, life 0..1, seed;  C = amplitude, wavelength, width, opacity
            float4 _StreakA[MAX_STREAKS];
            float4 _StreakB[MAX_STREAKS];
            float4 _StreakC[MAX_STREAKS];

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0; // x = 0..1 along the streak, y = -1/+1 across
                float2 uv2        : TEXCOORD1; // x = streak index
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 data       : TEXCOORD0; // x along, y across, z life, w opacity
                float3 positionWS : TEXCOORD1;
                float fogCoord    : TEXCOORD2;
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                int idx = (int)(v.uv2.x + 0.5);
                float4 A = _StreakA[idx];
                float4 B = _StreakB[idx];
                float4 C = _StreakC[idx];

                float x = v.uv.x;
                float len = A.w;
                float s = (x - 0.5) * len;
                float3 dir = normalize(float3(B.x, 0.0, B.y) + 1e-5);
                float3 lat = float3(-dir.z, 0.0, dir.x);
                float3 up = float3(0.0, 1.0, 0.0);

                // A wave runs along the streak; a smaller sideways wave makes it curl a little in 3D
                float k = TWO_PI / max(C.y, 0.1);
                float phase = k * s - _Time.y * _WaveSpeed + B.w * TWO_PI;
                float env = 0.35 + 0.65 * sin(PI * x);
                float amp = C.x * env;
                float3 centre = A.xyz + dir * s
                              + up * (amp * sin(phase))
                              + lat * (amp * 0.3 * sin(phase * 0.7 + 1.3 + B.w * 5.0));
                float3 tangent = normalize(dir
                              + up * (amp * k * cos(phase))
                              + lat * (amp * 0.3 * 0.7 * k * cos(phase * 0.7 + 1.3 + B.w * 5.0)));

                // Face the camera; never thinner than ~2 px far away; tapered at both ends
                float3 toCam = _WorldSpaceCameraPos - centre;
                float dist = length(toCam);
                float3 side = normalize(cross(tangent, toCam / max(dist, 1e-4)));
                float w = max(C.z, dist * _MinPixelWidth) * (0.25 + 0.75 * sin(PI * x));
                w *= C.w > 0.0 ? 1.0 : 0.0; // unused slot: zero-area strip, nothing is rasterised
                float3 pos = centre + side * (v.uv.y * w * 0.5);

                o.positionWS = pos;
                o.positionCS = TransformWorldToHClip(pos);
                o.data = float4(x, v.uv.y, B.z, C.w);
                o.fogCoord = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float x = i.data.x;
                float life = i.data.z;
                // Draw in: the head runs out from the tail; draw out: the tail catches up with the head
                float head = smoothstep(0.0, 0.45, life) * 1.15;
                float tail = smoothstep(0.55, 1.0, life) * 1.15 - 0.15;
                float alpha = smoothstep(tail, tail + 0.15, x) * (1.0 - smoothstep(head - 0.15, head, x));
                // Soft across the width
                alpha *= 1.0 - i.data.y * i.data.y;

                float dist = distance(_WorldSpaceCameraPos, i.positionWS);
                alpha *= smoothstep(_NearFade * 0.5, _NearFade, dist) * (1.0 - smoothstep(_FarFade * 0.6, _FarFade, dist));

                // Soft where it dips into the water
                float2 screenUV = GetNormalizedScreenSpaceUV(i.positionCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float eye = LinearEyeDepth(i.positionCS.z, _ZBufferParams);
                alpha *= saturate((sceneEye - eye) / _Softness);

                Light mainLight = GetMainLight();
                half3 ambient = SampleSH(float3(0, 1, 0));
                half3 color = _Color.rgb * (ambient * 0.8 + mainLight.color * 0.45);
                color = MixFog(color, i.fogCoord);
                return half4(color, saturate(alpha * i.data.w * _Color.a));
            }
            ENDHLSL
        }
    }
    FallBack Off
}
