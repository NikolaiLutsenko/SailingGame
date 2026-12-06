Shader "SailingGame/AimOverlay"
{
    // Aiming marks on the water (fall zone, flight arcs): unlit, vertex colour, transparent.
    // Hidden behind the hull and sails; where it is covered, a faint copy still shows so the arc can be followed.
    Properties
    {
        _HiddenAlpha ("Alpha Where Covered", Range(0, 1)) = 0.15
        [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest ("Depth Test", Float) = 4
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+20" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half _HiddenAlpha;
        CBUFFER_END

        struct Attributes { float4 positionOS : POSITION; half4 color : COLOR; };
        struct Varyings { float4 positionCS : SV_POSITION; half4 color : COLOR; };

        Varyings vert(Attributes v)
        {
            Varyings o;
            o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
            o.color = v.color;
            return o;
        }
        ENDHLSL

        Pass
        {
            Name "Covered"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Greater
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            half4 frag(Varyings i) : SV_Target { return half4(i.color.rgb, i.color.a * _HiddenAlpha); }
            ENDHLSL
        }

        Pass
        {
            Name "Visible"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest [_ZTest]
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            half4 frag(Varyings i) : SV_Target { return i.color; }
            ENDHLSL
        }
    }
    FallBack Off
}
