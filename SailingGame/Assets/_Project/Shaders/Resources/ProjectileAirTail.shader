Shader "SailingGame/ProjectileAirTail"
{
    Properties
    {
        _Opacity ("Opacity", Range(0, 1)) = 0.32
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half _Opacity;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half fog : TEXCOORD1;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.uv = input.uv;
                output.fog = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half across = 1.0h - abs(2.0h * input.uv.x - 1.0h);
                half along = 1.0h - input.uv.y;
                half opacity = _Opacity * smoothstep(0.0h, 0.75h, across) * along * along;
                half3 color = MixFog(half3(0.92h, 0.96h, 1.0h), input.fog);
                return half4(color, opacity);
            }
            ENDHLSL
        }
    }
}
