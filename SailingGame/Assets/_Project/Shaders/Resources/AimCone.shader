Shader "SailingGame/AimCone"
{
    // The broadside's cone (GunLaying + AimCone on trial, MECHANICS.md M10.8): one see-through lofted surface from the guns to
    // the aim and on to the water. Vertex colour (alpha = how dense the salvo is there); uv0.x = how much a ship's edge may
    // show there (0 near the own ship). Where the surface passes through anything in the depth texture (a ship's hull, sails)
    // a faint light line: the soft-particle test — the fragment close in front of the scene's depth. _SurfaceShare 0 (the deck
    // view, step 4): the surface itself is not drawn, only that line. Pass Hit (#321): everything inside the cone filled. In Resources: kept in the build (Shader.Find).
    Properties
    {
        _EdgeColor ("Ship Line Colour", Color) = (1, 0.97, 0.9, 0.3)
        _EdgeWidth ("Ship Line Width, px", Float) = 1.2
        _SurfaceShare ("Surface Shown (0 = the ship line only)", Range(0, 1)) = 1
        _FillColor ("Hit Fill Colour (alpha 0 = off)", Color) = (1, 0.86, 0.15, 0)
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
                half4 _FillColor;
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

        Pass
        {
            // What the broadside hits: the scene's point behind each pixel, tested against the cone's sections (capsules, all
            // across one normal, in the mesh's frame). Drawn on the far wall (the walls are wound inward: Cull Back), so once
            // a pixel and from inside too. It gives the depth of the scene's point, not of the wall: the sea writes depth but
            // is not in the depth texture, so the waves in front and the water over a hull hide the fill
            Name "Hit"
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _EdgeColor;
                float _EdgeWidth;
                float _SurfaceShare;
                half4 _FillColor;
            CBUFFER_END

            #define RINGS 30   // GunLaying.ConeRings
            float4 _HitA[RINGS];   // a section: how far out, its middle across and up, how much it shows
            float4 _HitB[RINGS];   // its half width and half height
            float4 _HitRight, _HitOut;

            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float eyeDepth : TEXCOORD1; };

            Varyings vert(float4 positionOS : POSITION)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(positionOS.xyz);
                o.positionCS = _FillColor.a > 0 ? TransformWorldToHClip(o.positionWS) : float4(0, 0, 0, 1);   // off: nothing to draw
                o.eyeDepth = -TransformWorldToView(o.positionWS).z;
                return o;
            }

            half4 frag(Varyings i, out float depth : SV_Depth) : SV_Target
            {
                float2 uv = GetNormalizedScreenSpaceUV(i.positionCS);
                float scene = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);
                float3 eye = GetCameraPositionWS();
                float3 p = TransformWorldToObject(eye + (i.positionWS - eye) * (scene / i.eyeDepth));
                float s = dot(p, _HitOut.xyz);
                int lo = 0, hi = RINGS - 1;
                bool within = s > _HitA[0].x && s < _HitA[RINGS - 1].x;
                [unroll] for (int k = 0; k < 5; k++)
                {
                    int mid = (lo + hi) / 2;
                    if (_HitA[mid].x <= s) lo = mid; else hi = mid;
                }
                hi = min(lo + 1, RINGS - 1);
                float t = saturate((s - _HitA[lo].x) / max(_HitA[hi].x - _HitA[lo].x, 1e-3));
                float4 a = lerp(_HitA[lo], _HitA[hi], t);
                float2 size = lerp(_HitB[lo].xy, _HitB[hi].xy, t);
                float r = min(size.x, size.y);
                float2 q = abs(float2(dot(p, _HitRight.xyz), p.y) - a.yz) - (size - r);
                float outside = length(max(q, 0)) + min(max(q.x, q.y), 0) - r;   // m, < 0 inside
                float soft = clamp(fwidth(outside), 1e-3, 0.3);
                float alpha = _FillColor.a * a.w * saturate(0.5 - outside / soft);
                if (!within || alpha < 0.002) discard;
                float pulled = scene * 0.997 - 0.05;
                depth = (1.0 / pulled - _ZBufferParams.w) / _ZBufferParams.z;
                return half4(_FillColor.rgb, alpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
