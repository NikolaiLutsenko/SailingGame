Shader "SailingGame/ShipLamp"
{
    // Halo of a ship's lantern at night (Ship/ShipLanterns): a soft warm spot facing the camera, added to the picture.
    // Every halo of every ship is one draw (Ship/LanternInstancer, Graphics.RenderPrimitives): no mesh, two triangles a halo.
    // Far off it never gets smaller than _MinPixels, and the recognition lights never closer than _MinStepPixels, so
    // whose ship it is can be told at any range. MECHANICS.md -> M17.15.
    // A lantern behind something (a deck, a mast, a sail) has no halo: its middle is looked up in the depth texture, else
    // the part of the halo past the edge of the deck shone on its own.
    Properties
    {
        _Color ("Colour (linear)", Vector) = (1, 0.46, 0.14, 1)
        _Step ("Step Of The Recognition Lights (m)", Float) = 1.3
        _MinPixels ("Smallest Radius (px)", Float) = 3
        _MinStepPixels ("Smallest Step (px)", Float) = 7
        _Halo ("Halo", Range(0, 1)) = 0.22
        _Core ("Core", Range(0, 10)) = 3
    }

    SubShader
    {
        // After the sea (Transparent-10), before the smoke: smoke hides the lanterns
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-5" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ShipLamp"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Color;
                float _Step;
                float _MinPixels;
                float _MinStepPixels;
                float _Halo;
                float _Core;
            CBUFFER_END

            struct Halo
            {
                float3 at;          // world
                float radius, strength, seed;
                float step;         // the place in the column, in steps
                float size;         // of the lantern, m
            };
            StructuredBuffer<Halo> _Halos;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float strength    : TEXCOORD1;
                float fogFactor   : TEXCOORD2;
            };

            Varyings vert(uint vertex : SV_VertexID, uint instance : SV_InstanceID)
            {
                Varyings o;
                Halo h = _Halos[instance];
                // Two triangles: 0 1 2, 2 1 3
                uint corner = vertex < 3 ? vertex : (vertex == 3 ? 2 : vertex == 4 ? 1 : 3);
                float2 xy = float2(corner & 1 ? 1.0 : -1.0, corner & 2 ? 1.0 : -1.0);
                float3 c = h.at;
                float3 toCam = _WorldSpaceCameraPos - c;
                float dist = max(length(toCam), 0.01);
                float metresPerPixel = 2.0 * dist / max(abs(UNITY_MATRIX_P._m11) * _ScreenParams.y, 1.0);

                float3 camRight = UNITY_MATRIX_V[0].xyz;
                float3 camUp = UNITY_MATRIX_V[1].xyz;
                // The column stands on its lanterns; far off it is drawn out, to stay readable
                c.y += h.step * max(0.0, _MinStepPixels * metresPerPixel - _Step);

                float radius = max(h.radius, _MinPixels * metresPerPixel);
                o.strength = h.strength * sqrt(h.radius / radius);
                float t = _Time.y, seed = h.seed;
                o.strength *= 0.88 + 0.08 * sin(t * 5.3 + seed * 3.1) + 0.06 * sin(t * 13.7 + seed * 7.7);

                // Out of its own cage
                float size = h.size;
                c += normalize(_WorldSpaceCameraPos - c) * min(size * 0.8 + 0.08, dist * 0.5);
                // How much of the lantern is in sight: five points of it against the depth of the opaque scene
                float eye = -TransformWorldToView(c).z;
                float seen = 0.0;
                [unroll] for (int k = 0; k < 5; k++)
                {
                    float2 at = k == 0 ? float2(0, 0) : k == 1 ? float2(1, 0) : k == 2 ? float2(-1, 0) : k == 3 ? float2(0, 1) : float2(0, -1);
                    float4 cs = TransformWorldToHClip(c + (camRight * at.x + camUp * at.y) * (size * 0.4 + metresPerPixel));
                    float2 uv = cs.xy / max(cs.w, 1e-4) * 0.5 + 0.5;
                    #if UNITY_UV_STARTS_AT_TOP
                    uv.y = 1.0 - uv.y;
                    #endif
                    float depth = SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_PointClamp, saturate(uv), 0).r;
                    seen += step(eye, LinearEyeDepth(depth, _ZBufferParams));
                }
                o.strength *= seen * 0.2;
                float3 p = c + (camRight * xy.x + camUp * xy.y) * radius;
                o.positionCS = TransformWorldToHClip(p);
                o.uv = xy;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float d2 = dot(i.uv, i.uv);
                float edge = saturate(1.0 - d2);
                float glow = _Halo * edge * edge * edge * edge + _Core * exp(-d2 * 55.0) * edge;
                float3 color = _Color.rgb * (glow * i.strength * ComputeFogIntensity(i.fogFactor));
                return half4(color, 0.0);
            }
            ENDHLSL
        }
    }
}
