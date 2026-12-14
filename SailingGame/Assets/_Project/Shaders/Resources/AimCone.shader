Shader "SailingGame/AimCone"
{
    // The broadside's cone (GunLaying + AimCone on trial, MECHANICS.md M10.8): one see-through lofted surface from the guns to
    // the aim and on to the water. Vertex colour (alpha = how dense the salvo is there); uv0.x = how much a ship's edge may
    // show there (0 near the own ship). Where the surface passes through anything in the depth texture (a ship's hull, sails)
    // a faint light line: the soft-particle test — the fragment close in front of the scene's depth. _SurfaceShare 0 (the deck
    // view, step 4): the surface itself is not drawn, only that line. In Resources: kept in the build (Shader.Find).
    Properties
    {
        _EdgeColor ("Ship Line Colour", Color) = (1, 0.97, 0.9, 0.3)
        _EdgeWidth ("Ship Line Width, px", Float) = 1.2
        _SurfaceShare ("Surface Shown (0 = the ship line only)", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+15" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Cone"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _EdgeColor;
                float _EdgeWidth;
                float _SurfaceShare;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; half4 color : COLOR; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; half4 color : COLOR; float edgeShare : TEXCOORD0; float eyeDepth : TEXCOORD1; };

            Varyings vert(Attributes v)
            {
                Varyings o;
                float3 ws = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(ws);
                o.eyeDepth = -TransformWorldToView(ws).z;
                o.color = v.color;
                o.edgeShare = v.uv.x;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 uv = GetNormalizedScreenSpaceUV(i.positionCS);
                float scene = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
                // ZTest LEqual: the fragment is in front of the scene. The gap to it in metres over how fast that gap changes
                // from pixel to pixel = how many pixels from where the surface meets a ship: a line _EdgeWidth px wide at any
                // distance and angle (user 2026-12-14: a band 0.5 m deep was too thin to see)
                float gap = scene - i.eyeDepth;
                // The change capped (2 cm a metre out + 0.2 m: a surface seen at ~3° still fits): a ship's outline behind the
                // cone jumps the depth by tens of metres and would draw a line there too
                float perPixel = clamp(fwidth(gap), 1e-4, 0.02 * i.eyeDepth + 0.2);
                float edge = saturate(1.0 - gap / (perPixel * max(_EdgeWidth, 0.1))) * i.edgeShare;
                half a = max(i.color.a * _SurfaceShare, _EdgeColor.a * edge);
                half3 rgb = lerp(i.color.rgb, _EdgeColor.rgb, saturate(edge * 2.0 + 1.0 - _SurfaceShare));
                return half4(rgb, a);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
