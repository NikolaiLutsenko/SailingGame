Shader "Hidden/SailingGame/UiKitGlassBlur"
{
    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

        float4 _Gaussian;
        float4 _Offsets;

        half3 Scene(float2 uv)
        {
            return SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv).rgb;
        }

        half4 Downsample(Varyings input) : SV_Target
        {
            float2 texel = abs(_BlitTexture_TexelSize.xy);
            float2 uv = input.texcoord;
            half3 color = Scene(uv + texel * float2(-1, -1))
                        + Scene(uv + texel * float2(-1, 1))
                        + Scene(uv + texel * float2(1, -1))
                        + Scene(uv + texel * float2(1, 1));
            return half4(color * 0.25, 1);
        }

        half4 Blur(float2 uv, float2 axis)
        {
            float2 nearOffset = axis * _Offsets.x;
            float2 farOffset = axis * _Offsets.y;
            half3 color = Scene(uv) * _Gaussian.x;
            color += (Scene(uv - nearOffset) + Scene(uv + nearOffset)) * _Gaussian.y;
            color += (Scene(uv - farOffset) + Scene(uv + farOffset)) * _Gaussian.z;
            return half4(color, 1);
        }

        half4 Horizontal(Varyings input) : SV_Target
        {
            return Blur(input.texcoord, float2(_BlitTexture_TexelSize.x, 0));
        }

        half4 Vertical(Varyings input) : SV_Target
        {
            return Blur(input.texcoord, float2(0, _BlitTexture_TexelSize.y));
        }
        ENDHLSL

        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Downsample
            ENDHLSL
        }

        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Horizontal
            ENDHLSL
        }

        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Vertical
            ENDHLSL
        }
    }
}
